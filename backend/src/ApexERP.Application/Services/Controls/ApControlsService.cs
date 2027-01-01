using ApexERP.Domain.Common;
using ApexERP.Domain.Controls;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    /// <summary>Three-way match of purchase order, goods received and supplier invoice (spec 16).</summary>
    public class ApMatchService
    {
        private readonly ApexErpDbContext _db;
        private readonly SettingsService _settings;
        private readonly AuditService _audit;
        private readonly GovernanceService _gov;

        public ApMatchService(ApexErpDbContext db, SettingsService settings, AuditService audit, GovernanceService gov)
        { _db = db; _settings = settings; _audit = audit; _gov = gov; }

        public async Task<MatchResult> EvaluateAsync(Guid companyId, ApInvoice invoice, CancellationToken ct = default)
        {
            if (invoice.PurchaseOrderId == null)
                return new MatchResult(MatchOutcome.Matched, Array.Empty<MatchIssue>());

            var po = await _db.PurchaseOrders.FirstOrDefaultAsync(p =>
                p.Id == invoice.PurchaseOrderId && p.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Purchase order not found.");
            var poLines = await _db.PurchaseOrderLines.Where(l => l.PurchaseOrderId == po.Id).ToListAsync(ct);
            var invoiceLines = invoice.Lines ?? new List<ApInvoiceLine>();
            var otherInvoices = await _db.ApInvoices.Include(i => i.Lines)
                .Where(i => i.CompanyId == companyId && i.PurchaseOrderId == po.Id &&
                    i.Id != invoice.Id && i.Status != InvoiceStatus.Cancelled &&
                    i.Status != InvoiceStatus.Draft)
                .ToListAsync(ct);

            var issues = new List<MatchIssue>();
            // Revalidate the contractual currency and counterparty at posting/override,
            // not only when the draft was captured.
            var supplier = await _db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s =>
                s.CompanyId == companyId && s.Id == invoice.SupplierId, ct);
            if (supplier == null || supplier.ProcurementVendorId != po.VendorId)
                issues.Add(new MatchIssue(po.Id.ToString(), "The invoice supplier no longer matches the purchase-order vendor."));
            if (string.IsNullOrWhiteSpace(po.Currency) ||
                !string.Equals(invoice.Currency, po.Currency, StringComparison.OrdinalIgnoreCase))
                issues.Add(new MatchIssue(po.Id.ToString(), "The invoice currency no longer matches the purchase-order currency."));
            if (po.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial or PurchaseOrderStatus.Fulfilled))
                issues.Add(new MatchIssue(po.Id.ToString(), "The purchase order is no longer eligible for invoice matching."));
            var allInvoiceLines = new List<(ApInvoiceLine Line, string InvoiceNo, bool Current)>();
            allInvoiceLines.AddRange(invoiceLines.Select(x => (x, invoice.InvoiceNo, true)));
            allInvoiceLines.AddRange(otherInvoices.SelectMany(i =>
                (i.Lines ?? new List<ApInvoiceLine>()).Select(x => (x, i.InvoiceNo, false))));

            var assigned = new Dictionary<Guid, List<(ApInvoiceLine Line, string InvoiceNo, bool Current)>>();
            foreach (var entry in allInvoiceLines)
            {
                var line = entry.Line;
                if (!line.InventoryItemId.HasValue)
                {
                    issues.Add(new MatchIssue(line.Id.ToString(), $"Invoice {entry.InvoiceNo} contains a line without an inventory item; it cannot be matched to a purchase-order line."));
                    continue;
                }

                PurchaseOrderLine? poLine = null;
                if (line.PurchaseOrderLineId.HasValue)
                {
                    poLine = poLines.SingleOrDefault(x => x.Id == line.PurchaseOrderLineId.Value);
                    if (poLine == null)
                        issues.Add(new MatchIssue(line.PurchaseOrderLineId.Value.ToString(),
                            $"Invoice {entry.InvoiceNo} references a purchase-order line that does not belong to the linked purchase order."));
                }
                else
                {
                    var candidates = poLines.Where(x => x.InventoryItemId == line.InventoryItemId.Value).ToList();
                    if (candidates.Count == 1)
                        poLine = candidates[0]; // unambiguous legacy invoice line
                    else if (entry.Current)
                        issues.Add(new MatchIssue(line.InventoryItemId.Value.ToString(),
                            candidates.Count == 0
                                ? $"Invoice {entry.InvoiceNo} item is not on the purchase order."
                                : $"Invoice {entry.InvoiceNo} must identify the exact purchase-order line because this item appears on multiple PO lines."));
                    else
                        issues.Add(new MatchIssue(line.InventoryItemId.Value.ToString(),
                            $"Prior invoice {entry.InvoiceNo} has no recoverable PO-line attribution for an item appearing on multiple PO lines."));
                }

                if (poLine == null) continue;
                if (poLine.InventoryItemId != line.InventoryItemId.Value)
                {
                    issues.Add(new MatchIssue(poLine.Id.ToString(),
                        $"Invoice {entry.InvoiceNo} line item does not match its referenced purchase-order line."));
                    continue;
                }
                if (!assigned.TryGetValue(poLine.Id, out var bucket))
                    assigned[poLine.Id] = bucket = new List<(ApInvoiceLine, string, bool)>();
                bucket.Add(entry);
            }

            var qtyTolerance = await _settings.GetDecimalAsync(companyId,
                SettingsService.ThreeWayQtyTolerancePct, 0m, ct);
            var priceTolerance = await _settings.GetDecimalAsync(companyId,
                SettingsService.ThreeWayPriceTolerancePct, 0m, ct);
            var quantityLines = new List<MatchLine>();

            foreach (var (poLineId, entries) in assigned)
            {
                var poLine = poLines.Single(x => x.Id == poLineId);
                var invoicedQuantity = entries.Sum(x => x.Line.Quantity);
                // Quantity is accumulated per PO line, but every supplier invoice line is
                // price-tested independently so different PO prices cannot average each other out.
                quantityLines.Add(new MatchLine(poLine.Id.ToString(), poLine.QuantityOrdered,
                    poLine.QuantityReceived, invoicedQuantity, poLine.UnitCost, poLine.UnitCost));

                foreach (var entry in entries.Where(x => x.Current))
                {
                    var priceResult = ThreeWayMatch.Evaluate(new[]
                    {
                        new MatchLine(poLine.Id.ToString(), 0m, 0m, 0m,
                            poLine.UnitCost, entry.Line.UnitCost)
                    }, 0m, priceTolerance);
                    foreach (var issue in priceResult.Issues)
                        issues.Add(new MatchIssue(poLine.Id.ToString(),
                            $"Invoice {entry.InvoiceNo}: {issue.Message}"));
                }
            }

            var quantityResult = ThreeWayMatch.Evaluate(quantityLines, qtyTolerance, 0m);
            issues.AddRange(quantityResult.Issues);
            if (issues.Count > 0)
                return new MatchResult(MatchOutcome.Discrepancy, issues);

            var outcome = quantityResult.Outcome;
            // Price checks are independent per invoice line. Tolerance-only differences are
            // represented by an outcome even when no blocking issue was produced.
            var anyPriceWithinTolerance = assigned.Any(pair =>
            {
                var poLine = poLines.Single(x => x.Id == pair.Key);
                return pair.Value.Any(entry => entry.Current && entry.Line.UnitCost != poLine.UnitCost);
            });
            if (anyPriceWithinTolerance && outcome == MatchOutcome.Matched)
                outcome = MatchOutcome.WithinTolerance;
            return new MatchResult(outcome, Array.Empty<MatchIssue>());
        }

        /// <summary>Runs the match and stores the outcome on the invoice. Called when an invoice is posted and on demand.</summary>
        public async Task<MatchResult> EvaluateAndStoreAsync(Guid companyId, ApInvoice invoice, CancellationToken ct = default)
        {
            var result = await EvaluateAsync(companyId, invoice, ct);
            if (invoice.PurchaseOrderId == null) return result;

            var currentNotes = result.Issues.Count == 0
                ? null
                : string.Join(" | ", result.Issues.Select(i => i.Message));
            if (invoice.MatchStatus == "Overridden")
            {
                // An override applies only to the exact discrepancy reviewed. If the PO,
                // receipts or invoice changed after approval, invalidate it and block posting.
                var marker = " | Override: ";
                var markerAt = invoice.MatchNotes?.IndexOf(marker, StringComparison.Ordinal) ?? -1;
                var approvedNotes = markerAt >= 0 ? invoice.MatchNotes![..markerAt] : null;
                if (result.Outcome == MatchOutcome.Discrepancy &&
                    string.Equals(approvedNotes, currentNotes, StringComparison.Ordinal))
                    return result;

                invoice.MatchStatus = result.Outcome == MatchOutcome.Discrepancy
                    ? "Discrepancy"
                    : result.Outcome == MatchOutcome.WithinTolerance ? "WithinTolerance" : "Matched";
                invoice.MatchOverriddenBy = null;
                invoice.MatchNotes = currentNotes;
                return result;
            }

            invoice.MatchStatus = result.Outcome == MatchOutcome.Matched
                ? "Matched"
                : result.Outcome == MatchOutcome.WithinTolerance ? "WithinTolerance" : "Discrepancy";
            invoice.MatchNotes = currentNotes;
            return result;
        }

        /// <summary>A person with authority may release a discrepancy for payment. The reason and the person are recorded.</summary>
        public Task<ApInvoice> OverrideAsync(Guid companyId, Guid invoiceId, Guid approver,
            string reason, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(reason))
                throw new InvalidOperationException("A reason is required to override a matching discrepancy.");

            return _db.InTransactionAsync(async token =>
            {
                var target = await _db.ApInvoices.AsNoTracking()
                    .Where(i => i.Id == invoiceId && i.CompanyId == companyId)
                    .Select(i => new { i.PurchaseOrderId })
                    .FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("Invoice not found.");

                await _db.AcquireTransactionLockAsync($"ap-match:invoice:{companyId:N}:{invoiceId:N}", token);
                if (target.PurchaseOrderId.HasValue)
                    await _db.AcquireTransactionLockAsync(
                        $"purchase-order:{companyId:N}:{target.PurchaseOrderId.Value:N}", token);

                // Keep a database row lock as the final serialization guard. This protects
                // the state transition even if a caller enters with an ambient transaction
                // whose advisory-lock lifecycle is managed outside this service.
                var lockedInvoiceIds = await _db.Database.SqlQuery<Guid>($"""
                    SELECT "Id" AS "Value"
                    FROM public."ApInvoices"
                    WHERE "Id" = {invoiceId} AND "CompanyId" = {companyId}
                    FOR UPDATE
                    """).ToListAsync(token);
                if (lockedInvoiceIds.Count != 1)
                    throw new InvalidOperationException("Invoice not found.");

                // Claim the discrepancy with a conditional write before loading review state.
                // PostgreSQL serializes competing UPDATEs on the invoice row; after the first
                // transaction commits, every later reviewer affects zero rows and must fail.
                var initialClaim = await _db.ApInvoices
                    .Where(i => i.Id == invoiceId && i.CompanyId == companyId &&
                                i.Status == InvoiceStatus.Draft && i.MatchStatus == "Discrepancy")
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(i => i.MatchStatus, "OverridePending"), token);
                if (initialClaim != 1)
                    throw new InvalidOperationException("The matching discrepancy has already been overridden or is no longer eligible.");

                var inv = await _db.ApInvoices.Include(i => i.Lines).FirstOrDefaultAsync(i =>
                    i.Id == invoiceId && i.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Invoice not found.");
                await _db.Entry(inv).ReloadAsync(token);
                _db.Entry(inv).Collection(x => x.Lines).IsLoaded = false;
                await _db.Entry(inv).Collection(x => x.Lines).LoadAsync(token);
                if (inv.Status != InvoiceStatus.Draft || inv.MatchStatus != "OverridePending")
                    throw new InvalidOperationException("The invoice is no longer eligible for discrepancy override.");

                var currentMatch = await EvaluateAsync(companyId, inv, token);
                var currentNotes = currentMatch.Issues.Count == 0
                    ? null
                    : string.Join(" | ", currentMatch.Issues.Select(x => x.Message));
                if (currentMatch.Outcome != MatchOutcome.Discrepancy ||
                    !string.Equals(inv.MatchNotes, currentNotes, StringComparison.Ordinal))
                {
                    inv.MatchStatus = currentMatch.Outcome == MatchOutcome.Discrepancy
                        ? "Discrepancy"
                        : currentMatch.Outcome == MatchOutcome.WithinTolerance ? "WithinTolerance" : "Matched";
                    inv.MatchNotes = currentNotes;
                    inv.MatchOverriddenBy = null;
                    await _db.SaveChangesAsync(token);
                    return inv; // the evidence changed; require a fresh review before override
                }

                var decision = await _gov.CheckApprovalAuthorityAsync(
                    companyId, approver, "MatchOverride", inv.Total, inv.CreatedBy, token);
                if (!decision.Allowed)
                    throw new InvalidOperationException(decision.Reason ?? "Not authorised.");

                var overrideNotes = (inv.MatchNotes ?? string.Empty) + " | Override: " + reason.Trim();

                // The conditional database update is the authoritative single-winner gate.
                // Advisory/row locks serialize normal callers; this predicate also protects
                // against alternate entry points and stale tracked entities.
                var claimed = await _db.ApInvoices
                    .Where(i => i.Id == invoiceId && i.CompanyId == companyId &&
                                i.Status == InvoiceStatus.Draft && i.MatchStatus == "OverridePending")
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(i => i.MatchStatus, "Overridden")
                        .SetProperty(i => i.MatchOverriddenBy, (Guid?)approver)
                        .SetProperty(i => i.MatchNotes, overrideNotes), token);
                if (claimed != 1)
                    throw new InvalidOperationException(
                        "The matching discrepancy has already been overridden or is no longer eligible.");

                inv.MatchStatus = "Overridden";
                inv.MatchOverriddenBy = approver;
                inv.MatchNotes = overrideNotes;
                _audit.Record(companyId, approver, "ApInvoice.MatchOverridden", "AP",
                    nameof(ApInvoice), inv.Id, null, new { reason = reason.Trim() });
                await _db.SaveChangesAsync(token);
                return inv;
            }, ct);
        }
    }

    public sealed record StatementLine(string Reference, decimal Amount);

    /// <summary>Payment runs, independent payment authorisation, supplier bank-detail control and statement reconciliation (spec 16).</summary>
    public class ApControlsService
    {
        private readonly ApexErpDbContext _db;
        private readonly ApService _ap;
        private readonly GovernanceService _gov;
        private readonly SettingsService _settings;
        private readonly AuditService _audit;

        public ApControlsService(ApexErpDbContext db, ApService ap, GovernanceService gov, SettingsService settings, AuditService audit)
        { _db = db; _ap = ap; _gov = gov; _settings = settings; _audit = audit; }

        /// <summary>Checks applied to every payment, direct or in a run: supplier hold, pending bank change, unresolved match discrepancy, balance.</summary>
        public async Task ValidatePaymentAsync(Guid companyId, Guid supplierId, IReadOnlyDictionary<Guid, decimal> allocations, CancellationToken ct = default)
        {
            var supplier = await _db.Suppliers.FirstOrDefaultAsync(s => s.Id == supplierId && s.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Supplier not found.");
            if (!supplier.IsActive) throw new InvalidOperationException($"{supplier.Name} is inactive.");
            if (supplier.PaymentHold) throw new InvalidOperationException($"Payments to {supplier.Name} are on hold while a bank-detail change is verified.");
            var ids = allocations.Keys.ToList();
            var invoices = await _db.ApInvoices.Where(i => i.CompanyId == companyId && ids.Contains(i.Id)).ToListAsync(ct);
            foreach (var (id, amount) in allocations)
            {
                var inv = invoices.FirstOrDefault(i => i.Id == id) ?? throw new InvalidOperationException("Invoice not found.");
                if (inv.SupplierId != supplierId) throw new InvalidOperationException($"Invoice {inv.InvoiceNo} belongs to a different supplier.");
                if (inv.Status is InvoiceStatus.Draft or InvoiceStatus.Cancelled) throw new InvalidOperationException($"Invoice {inv.InvoiceNo} is not payable.");
                if (inv.PurchaseOrderId.HasValue && inv.MatchStatus is not ("Matched" or "WithinTolerance" or "Overridden"))
                    throw new InvalidOperationException($"Invoice {inv.InvoiceNo} has an unresolved or in-progress matching decision: {inv.MatchStatus}. {inv.MatchNotes}");
                if (inv.PurchaseOrderId.HasValue)
                    await ProcurementPaymentMilestoneGuard.EnsureInvoiceCertifiedAsync(
                        _db, companyId, inv.PurchaseOrderId.Value, inv.Id, inv.Total, ct);
                if (amount <= 0 || amount > inv.Outstanding) throw new InvalidOperationException($"Invalid amount for invoice {inv.InvoiceNo}.");
            }
        }

        // ---- payment runs ----
        public async Task<ApPaymentRun> CreateRunAsync(Guid companyId, DateTime date, string currency, Guid bankGlAccountId, Guid apControlAccountId,
            IReadOnlyList<(Guid InvoiceId, decimal Amount)> items, Guid userId, CancellationToken ct = default)
        {
            if (items.Count == 0) throw new InvalidOperationException("Select at least one invoice.");
            var ids = items.Select(i => i.InvoiceId).ToList();
            if (ids.Distinct().Count() != ids.Count) throw new InvalidOperationException("An invoice can appear only once in a run.");
            var invoices = await _db.ApInvoices.Include(i => i.Lines).Where(i => i.CompanyId == companyId && ids.Contains(i.Id)).ToListAsync(ct);
            if (invoices.Count != ids.Count) throw new InvalidOperationException("One or more invoices were not found.");
            if (invoices.Any(i => i.Currency != currency)) throw new InvalidOperationException($"Every invoice in the run must be in {currency}.");
            foreach (var item in items)
            {
                var invoice = invoices.Single(i => i.Id == item.InvoiceId);
                if (invoice.VatAmount != 0m || invoice.WhtAmount != 0m)
                    throw new InvalidOperationException($"Tax-bearing invoice {invoice.InvoiceNo} requires explicit settlement-component allocation and cannot be placed in a payment run. Use a direct payment with component evidence.");
                if (item.Amount < invoice.Outstanding && invoice.Lines.Count > 1)
                    throw new InvalidOperationException($"Partial payment-run allocation for multi-line invoice {invoice.InvoiceNo} requires explicit settlement-component allocation. Use a direct payment with component evidence.");
            }
            var alreadyInRun = await _db.ApPaymentRunItems.Where(i => ids.Contains(i.ApInvoiceId)).Join(_db.ApPaymentRuns.Where(r => r.Status == "Draft" || r.Status == "Authorised"), i => i.ApPaymentRunId, r => r.Id, (i, r) => i.ApInvoiceId).ToListAsync(ct);
            if (alreadyInRun.Count > 0) throw new InvalidOperationException("Some invoices are already in an open payment run.");

            foreach (var g in items.GroupBy(i => invoices.First(v => v.Id == i.InvoiceId).SupplierId))
                await ValidatePaymentAsync(companyId, g.Key, g.ToDictionary(x => x.InvoiceId, x => x.Amount), ct);

            var count = await _db.ApPaymentRuns.IgnoreQueryFilters().CountAsync(r => r.CompanyId == companyId, ct);
            var run = new ApPaymentRun
            {
                CompanyId = companyId, RunNo = $"RUN-{DateTime.UtcNow:yyyy}-{count + 1:D4}", PaymentDate = date.Date, Currency = currency, BankGlAccountId = bankGlAccountId,
                ApControlAccountId = apControlAccountId, TotalAmount = items.Sum(i => i.Amount), PreparedBy = userId, CreatedBy = userId
            };
            foreach (var i in items) run.Items.Add(new ApPaymentRunItem { SupplierId = invoices.First(v => v.Id == i.InvoiceId).SupplierId, ApInvoiceId = i.InvoiceId, Amount = i.Amount });
            _db.ApPaymentRuns.Add(run);
            _audit.Record(companyId, userId, "PaymentRun.Created", "AP", nameof(ApPaymentRun), run.Id, null, new { run.RunNo, run.TotalAmount });
            await _db.SaveChangesAsync(ct); return run;
        }

        public async Task<ApPaymentRun> AuthoriseRunAsync(Guid companyId, Guid runId, Guid approver, CancellationToken ct = default)
        {
            var run = await LoadRun(companyId, runId, ct);
            if (run.Status != "Draft") throw new InvalidOperationException("Only draft runs can be authorised.");
            var d = await _gov.CheckApprovalAuthorityAsync(companyId, approver, SettingsService.PaymentRunAuthorityEntityType, run.TotalAmount, run.PreparedBy, ct);
            if (!d.Allowed) throw new InvalidOperationException(d.Reason ?? "Not authorised.");
            run.Status = "Authorised"; run.AuthorisedBy = approver; run.AuthorisedAt = DateTime.UtcNow;
            _audit.Record(companyId, approver, "PaymentRun.Authorised", "AP", nameof(ApPaymentRun), run.Id, null, new { run.RunNo, run.TotalAmount });
            await _db.SaveChangesAsync(ct); return run;
        }

        public Task<ApPaymentRun> ReleaseRunAsync(Guid companyId, Guid runId, Guid releasedBy, CancellationToken ct = default) =>
            _db.InTransactionAsync(async token =>
            {
                var run = await LoadRun(companyId, runId, token);
                if (run.Status != "Authorised") throw new InvalidOperationException("A run must be authorised before it can be released.");
                if (run.AuthorisedBy == run.PreparedBy) throw new InvalidOperationException("The run was prepared and authorised by the same person.");
                foreach (var g in run.Items.GroupBy(i => i.SupplierId))
                {
                    var alloc = g.ToDictionary(x => x.ApInvoiceId, x => x.Amount);
                    await ValidatePaymentAsync(companyId, g.Key, alloc, token);      // re-check at release: things change between authorise and release
                    var payment = await _ap.PayAndAllocateAsync(companyId, g.Key, run.PaymentDate, run.Currency, alloc.Values.Sum(), PaymentMethod.BankTransfer,
                        run.BankGlAccountId, run.ApControlAccountId, alloc, token);
                    payment.PreparedBy = run.PreparedBy; payment.AuthorisedBy = run.AuthorisedBy; payment.AuthorisedAt = run.AuthorisedAt; payment.PaymentRunId = run.Id;
                    foreach (var item in g) item.ApPaymentId = payment.Id;
                }
                run.Status = "Released";
                _audit.Record(companyId, releasedBy, "PaymentRun.Released", "AP", nameof(ApPaymentRun), run.Id, null, new { run.RunNo, run.TotalAmount });
                await _db.SaveChangesAsync(token); return run;
            }, ct);

        public async Task CancelRunAsync(Guid companyId, Guid runId, Guid userId, CancellationToken ct = default)
        {
            var run = await LoadRun(companyId, runId, ct);
            if (run.Status is "Released" or "Cancelled") throw new InvalidOperationException("This run can no longer be cancelled.");
            run.Status = "Cancelled";
            _audit.Record(companyId, userId, "PaymentRun.Cancelled", "AP", nameof(ApPaymentRun), run.Id, null, new { run.RunNo });
            await _db.SaveChangesAsync(ct);
        }

        public Task<List<ApPaymentRun>> ListRunsAsync(Guid companyId, CancellationToken ct = default) =>
            _db.ApPaymentRuns.Include(r => r.Items).Where(r => r.CompanyId == companyId).OrderByDescending(r => r.CreatedAt).Take(200).ToListAsync(ct);

        private async Task<ApPaymentRun> LoadRun(Guid companyId, Guid id, CancellationToken ct) =>
            await _db.ApPaymentRuns.Include(r => r.Items).FirstOrDefaultAsync(r => r.Id == id && r.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Payment run not found.");

        // ---- supplier bank-detail change control ----
        public Task<SupplierBankChange> RequestBankChangeAsync(Guid companyId, Guid supplierId, string bankName, string accountNo, string? branch, Guid userId, CancellationToken ct = default)
        {
            if (userId == Guid.Empty || string.IsNullOrWhiteSpace(bankName) || string.IsNullOrWhiteSpace(accountNo))
                throw new InvalidOperationException("An authenticated requester, bank name and account number are required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"ap-supplier-bank:{companyId:N}:{supplierId:N}", token);
                var s = await _db.Suppliers.FirstOrDefaultAsync(x => x.Id == supplierId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Supplier not found.");
                await _db.Entry(s).ReloadAsync(token);
                if (await _db.SupplierBankChanges.AnyAsync(c => c.CompanyId == companyId && c.SupplierId == supplierId && c.Status == "Pending", token))
                    throw new InvalidOperationException("A change is already awaiting verification for this supplier.");
                if (s.PaymentHold)
                    throw new InvalidOperationException("The supplier is already on payment hold; resolve the existing hold before requesting a bank change.");
                var c = new SupplierBankChange { CompanyId = companyId, SupplierId = supplierId, NewBankName = bankName.Trim(), NewBankAccountNo = accountNo.Trim(), NewBankBranch = branch, RequestedBy = userId, CreatedBy = userId };
                s.PaymentHold = true;
                _db.SupplierBankChanges.Add(c);
                _audit.Record(companyId, userId, "SupplierBank.ChangeRequested", "AP", nameof(Supplier), s.Id, new { s.BankName, MaskedAccount = Mask(s.BankAccountNo) }, new { bankName, MaskedAccount = Mask(accountNo) });
                await _db.SaveChangesAsync(token);
                return c;
            }, ct);
        }

        public Task<SupplierBankChange> VerifyBankChangeAsync(Guid companyId, Guid changeId, Guid verifier, string note, bool approve, CancellationToken ct = default)
        {
            if (verifier == Guid.Empty || string.IsNullOrWhiteSpace(note))
                throw new InvalidOperationException("An authenticated verifier and verification note are required.");
            return _db.InTransactionAsync(async token =>
            {
                var supplierId = await _db.SupplierBankChanges.AsNoTracking()
                    .Where(x => x.Id == changeId && x.CompanyId == companyId)
                    .Select(x => (Guid?)x.SupplierId).FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("Change request not found.");
                await _db.AcquireTransactionLockAsync($"ap-supplier-bank:{companyId:N}:{supplierId:N}", token);
                var c = await _db.SupplierBankChanges.FirstOrDefaultAsync(x => x.Id == changeId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Change request not found.");
                await _db.Entry(c).ReloadAsync(token);
                if (c.Status != "Pending") throw new InvalidOperationException("This request has already been decided.");
                if (c.RequestedBy == verifier) throw new InvalidOperationException("The person who requested the change cannot verify it.");
                var s = await _db.Suppliers.FirstAsync(x => x.Id == c.SupplierId && x.CompanyId == companyId, token);
                await _db.Entry(s).ReloadAsync(token);
                c.VerifiedBy = verifier; c.VerificationNote = note.Trim(); c.Status = approve ? "Verified" : "Rejected";
                if (approve) { s.BankName = c.NewBankName; s.BankAccountNo = c.NewBankAccountNo; s.BankBranch = c.NewBankBranch; }
                s.PaymentHold = false;
                _audit.Record(companyId, verifier, approve ? "SupplierBank.ChangeVerified" : "SupplierBank.ChangeRejected", "AP", nameof(Supplier), s.Id, null, new { note });
                await _db.SaveChangesAsync(token);
                return c;
            }, ct);
        }

        public Task<List<SupplierBankChange>> ListBankChangesAsync(Guid companyId, CancellationToken ct = default) =>
            _db.SupplierBankChanges.Where(c => c.CompanyId == companyId).OrderByDescending(c => c.CreatedAt).Take(200).ToListAsync(ct);

        private static string Mask(string? s) => string.IsNullOrEmpty(s) ? "" : new string('*', Math.Max(0, s.Length - 4)) + s[^Math.Min(4, s.Length)..];

        // ---- supplier statement reconciliation ----
        public async Task<object> ReconcileStatementAsync(Guid companyId, Guid supplierId, IReadOnlyList<StatementLine> statement, DateTime asOf, CancellationToken ct = default)
        {
            // Statement amounts are in company functional currency, consistent with AP ageing.
            // Reconstruct from dated source journals, payments and credit applications, not today's balance.
            var documents = new List<(string Number, string? SupplierNumber, decimal Amount)>();
            await _ap.GetAgeingAsync(companyId, asOf, ct, supplierId,
                (number, supplierNumber, amount) => documents.Add((number, supplierNumber, amount)));
            var matched = new List<object>(); var onlyOnStatement = new List<object>();
            var used = new HashSet<int>();
            foreach (var line in statement)
            {
                var key = ValuationRules.NormaliseInvoiceNo(line.Reference);
                var candidates = documents.Select((document, index) => (document, index))
                    .Where(x => !used.Contains(x.index) && !string.IsNullOrEmpty(key) &&
                        (ValuationRules.NormaliseInvoiceNo(x.document.Number) == key ||
                         (!string.IsNullOrWhiteSpace(x.document.SupplierNumber) &&
                          ValuationRules.NormaliseInvoiceNo(x.document.SupplierNumber) == key))).ToList();
                if (candidates.Count > 1)
                    throw new InvalidOperationException("Ambiguous supplier statement reference: " + line.Reference);
                if (candidates.Count == 0) { onlyOnStatement.Add(new { line.Reference, line.Amount }); continue; }
                var match = candidates[0]; used.Add(match.index);
                matched.Add(new { line.Reference, StatementAmount = line.Amount, LedgerAmount = match.document.Amount,
                    Difference = line.Amount - match.document.Amount, InvoiceNo = match.document.Number });
            }
            var onlyInLedger = documents.Where((_, index) => !used.Contains(index))
                .Select(d => new { InvoiceNo = d.Number, SupplierInvoiceNo = d.SupplierNumber, Outstanding = d.Amount }).ToList();
            var statementTotal = statement.Sum(s => s.Amount); var ledgerTotal = documents.Sum(d => d.Amount);
            return new { AsOf = asOf.Date, StatementTotal = statementTotal, LedgerTotal = ledgerTotal, Difference = statementTotal - ledgerTotal, Matched = matched, OnlyOnStatement = onlyOnStatement, OnlyInLedger = onlyInLedger };
        }

        /// <summary>Withholding tax withheld in a period per supplier: the schedule behind each withholding certificate and the return to ZIMRA.</summary>
        public async Task<List<object>> WithholdingScheduleAsync(Guid companyId, DateTime from, DateTime to, CancellationToken ct = default) =>
            (await _db.ApInvoices.Include(i => i.Supplier).Where(i => i.CompanyId == companyId && i.WhtAmount > 0 && i.Status != InvoiceStatus.Draft && i.Status != InvoiceStatus.Cancelled && i.InvoiceDate >= from && i.InvoiceDate <= to).ToListAsync(ct))
                .GroupBy(i => i.SupplierId).Select(g => (object)new { SupplierId = g.Key, Supplier = g.First().Supplier?.Name, TaxableAmount = g.Sum(i => i.Subtotal), WithheldAmount = g.Sum(i => i.WhtAmount), Invoices = g.Select(i => i.InvoiceNo).ToList() }).ToList();
    }
}
