using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record NettingProposal(Guid CompanyAId, Guid CompanyBId, decimal GrossAToB, decimal GrossBToA,
        decimal NetAmount, Guid PayerCompanyId, List<Guid> TransactionIds, string Currency);

    /// <summary>
    /// PRD Module 2 (GL including Inter-Company): when Company A invoices Company B (a fellow
    /// group entity), automatically creates a mirror AP invoice in Company B, links both sides via
    /// IntercompanyTransaction, and supports periodic netting batches that settle multiple open
    /// inter-entity balances in one atomic transaction. All cross-company reads/writes here use
    /// IgnoreQueryFilters() deliberately -- this service's whole job is to act across tenant
    /// boundaries within a single group, which the per-request tenant filter would otherwise block.
    /// </summary>
    public class InterCompanyService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;
        private readonly ExceptionQueueService _exceptions;

        public InterCompanyService(ApexErpDbContext db, GlPostingService gl, ExceptionQueueService exceptions)
        {
            _db = db;
            _gl = gl;
            _exceptions = exceptions;
        }

        /// <summary>
        /// Outcome of trying to mirror an invoice into the counterparty's books. Status is one of
        /// NotApplicable (customer is not a group company), Completed, or Failed (an exception item was raised and
        /// can be retried from the exception queue). Callers must surface a Failed status to the user.
        /// </summary>
        public record MirrorOutcome(string Status, Guid? TransactionId, Guid? ExceptionId, string? Message);

        /// <summary>Call immediately after ArService.PostInvoiceAsync when the invoice's customer is
        /// LinkedCompanyId-flagged. Creates the mirror AP invoice in the counterparty entity and logs
        /// the IntercompanyTransaction. Must complete within 5 seconds per the PRD's NFR.
        /// All-or-nothing and idempotent: the mirror invoice, its journal and the link row commit together or not
        /// at all, and calling it again for an invoice that is already mirrored returns the existing link
        /// instead of creating a duplicate (audit finding 8).</summary>
        public Task<IntercompanyTransaction> CreateMirrorPostingAsync(Guid fromCompanyId, Guid arInvoiceId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                using var crossTenant = _db.CrossTenantScope();
                var invoice = await _db.ArInvoices.IgnoreQueryFilters().Include(i => i.Lines).Include(i => i.Customer)
                    .FirstOrDefaultAsync(i => i.Id == arInvoiceId && i.CompanyId == fromCompanyId, token)
                    ?? throw new InvalidOperationException("Source AR invoice not found.");
                var toCompanyId = invoice.Customer?.LinkedCompanyId
                    ?? throw new InvalidOperationException("Customer is not linked to a group company -- not an inter-company transaction.");
                if (toCompanyId == fromCompanyId)
                    throw new InvalidOperationException("An inter-company mirror must target a different legal company.");

                // Lock both legal entities in deterministic order before reading target currency or posting.
                foreach (var companyId in new[] { fromCompanyId, toCompanyId }.OrderBy(x => x))
                    await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.TryAcquireTransactionLockAsync($"icmirror:{arInvoiceId:N}", token);
                var already = await _db.IntercompanyTransactions.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(t => t.FromCompanyId == fromCompanyId && t.SourceArInvoiceId == arInvoiceId, token);
                if (already != null) return already;

                await _db.Entry(invoice).ReloadAsync(token);
                await _db.Entry(invoice).Reference(x => x.Customer).LoadAsync(token);
                if (invoice.Status != InvoiceStatus.Posted || !invoice.JournalEntryId.HasValue ||
                    invoice.Customer?.LinkedCompanyId != toCompanyId)
                    throw new InvalidOperationException("Only the exact posted source AR invoice and unchanged linked customer may be mirrored.");

                await EnsureSameActiveTenantPairAsync(fromCompanyId, toCompanyId, token);

                var rule = await _db.InterCompanyRules.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(r => r.CompanyId == fromCompanyId &&
                        r.FromCompanyId == fromCompanyId && r.ToCompanyId == toCompanyId && r.IsActive, token)
                    ?? throw new InvalidOperationException("No active inter-company rule configured for this entity pair. Configure one under Group > Inter-Company Rules first.");

                var mirrorSupplier = await _db.Suppliers.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(s => s.CompanyId == toCompanyId && s.LinkedCompanyId == fromCompanyId, token)
                    ?? throw new InvalidOperationException("Target company has no Supplier record linked back to the sending company. Create one first.");
                if (!mirrorSupplier.IsActive)
                    throw new InvalidOperationException("The linked inter-company supplier is inactive.");
                if (!mirrorSupplier.ApAccountId.HasValue)
                    throw new InvalidOperationException("The linked inter-company supplier must have an explicit AP control account; the expense account cannot be reused as the payable control.");

                var targetCompany = await _db.Companies.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(x => x.Id == toCompanyId && x.IsActive, token)
                    ?? throw new InvalidOperationException("Target company is not active.");
                var targetFunctionalCurrency = targetCompany.FunctionalCurrency.Trim().ToUpperInvariant();
                var mirrorExchangeRate = await FxSettlementPosting.RateAsync(
                    _db, toCompanyId, invoice.Currency, targetFunctionalCurrency, invoice.InvoiceDate, token);
                var supplierApAccount = await _db.GlAccounts.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
                    x.Id == (mirrorSupplier.ApAccountId ?? Guid.Empty) && x.CompanyId == toCompanyId &&
                    x.IsActive && x.IsPostable && x.Type == GlAccountType.Liability && x.Currency == targetFunctionalCurrency, token)
                    ?? throw new InvalidOperationException("The linked inter-company supplier AP account must be an active, postable same-company liability.");
                var receiverExpenseAccount = await _db.GlAccounts.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
                    x.Id == rule.DefaultReceiverApAccountId && x.CompanyId == toCompanyId &&
                    x.IsActive && x.IsPostable && (x.Type == GlAccountType.Expense || x.Type == GlAccountType.Asset), token)
                    ?? throw new InvalidOperationException("The receiver's inter-company debit account must be an active, postable same-company expense or asset account.");

                var mirrorLines = invoice.Lines.Select(l => new ApInvoiceLine
                {
                    Description = $"Inter-company mirror: {l.Description}",
                    Quantity = l.Quantity,
                    UnitCost = l.UnitPrice,
                    LineSubtotal = l.LineSubtotal,
                    LineVat = 0m,
                    LineTotal = l.LineSubtotal,
                    GlAccountId = receiverExpenseAccount.Id
                }).ToList();

                var prefix = $"ICO-{DateTime.UtcNow:yyyy}-";
                await _db.TryAcquireTransactionLockAsync($"docno:{toCompanyId:N}:{prefix}", token);
                var count = await _db.ApInvoices.IgnoreQueryFilters()
                    .CountAsync(i => i.CompanyId == toCompanyId && i.InvoiceNo.StartsWith(prefix), token);
                var mirrorInvoice = new ApInvoice
                {
                    CompanyId = toCompanyId, InvoiceNo = $"{prefix}{(count + 1):D5}",
                    SupplierId = mirrorSupplier.Id, InvoiceDate = invoice.InvoiceDate, DueDate = invoice.DueDate,
                    Currency = invoice.Currency, ExchangeRate = mirrorExchangeRate,
                    Subtotal = invoice.Subtotal, VatAmount = 0m, Total = invoice.Subtotal,
                    Outstanding = invoice.Subtotal, Status = InvoiceStatus.Draft,
                    IsIntercompanyMirror = true, Lines = mirrorLines
                };
                _db.ApInvoices.Add(mirrorInvoice);

                var glLines = new List<GlLineRequest>
                {
                    new(receiverExpenseAccount.Id, mirrorInvoice.Subtotal, 0m, mirrorInvoice.Currency,
                        mirrorExchangeRate, null, "Inter-company mirror expense/clearing"),
                    new(supplierApAccount.Id, 0m, mirrorInvoice.Subtotal, mirrorInvoice.Currency,
                        mirrorExchangeRate, null, $"AP: {mirrorInvoice.InvoiceNo}")
                };
                var je = await _gl.PostAsync(toCompanyId, invoice.InvoiceDate, JournalSource.AP,
                    $"Inter-company mirror of {invoice.InvoiceNo}", mirrorInvoice.InvoiceNo, glLines, token);
                mirrorInvoice.JournalEntryId = je.Id;
                mirrorInvoice.Status = InvoiceStatus.Posted;

                var transaction = new IntercompanyTransaction
                {
                    CompanyId = fromCompanyId, FromCompanyId = fromCompanyId, ToCompanyId = toCompanyId,
                    TransactionDate = invoice.InvoiceDate, Description = $"Mirror of {invoice.InvoiceNo}",
                    Amount = invoice.Subtotal, Currency = invoice.Currency, Status = IntercompanyStatus.Matched,
                    SourceArInvoiceId = invoice.Id, SourceJournalEntryId = invoice.JournalEntryId,
                    MirrorApInvoiceId = mirrorInvoice.Id, MirrorJournalEntryId = je.Id
                };
                _db.IntercompanyTransactions.Add(transaction);
                await _db.SaveChangesAsync(token);
                return transaction;
            }, ct);
        }

        /// <summary>
        /// Mirrors an already-posted AR invoice WITHOUT letting a failure disappear. The local invoice stays posted;
        /// if the counterparty side cannot be posted (closed period, missing rule or supplier link, ...) that attempt
        /// is rolled back as a unit (savepoint), an exception item is raised for follow-up, and the caller receives a
        /// Failed outcome to show the user. Safe to call again (retry): an existing mirror is returned as Completed and
        /// any open exception for it is closed.
        /// </summary>
        public async Task<MirrorOutcome> TryMirrorAsync(Guid fromCompanyId, Guid arInvoiceId, Guid? userId, CancellationToken ct = default)
        {
            ArInvoice invoice;
            // The source invoice lookup is the only preliminary read that may need the explicit
            // cross-company RLS scope. CreateMirrorPostingAsync opens its own scope for the target
            // company; exception resolution and the rest of this method stay in caller scope.
            using (_db.CrossTenantScope())
            {
                invoice = await _db.ArInvoices.IgnoreQueryFilters().Include(i => i.Customer)
                    .FirstOrDefaultAsync(i => i.Id == arInvoiceId && i.CompanyId == fromCompanyId, ct)
                    ?? throw new InvalidOperationException("Source AR invoice not found.");
            }

            if (invoice.Customer?.LinkedCompanyId == null)
                return new MirrorOutcome("NotApplicable", null, null, null);

            // Remember what is already tracked so a failed attempt can be discarded from the change tracker.
            var trackedBefore = _db.ChangeTracker.Entries().Select(e => e.Entity)
                .ToHashSet<object>(ReferenceEqualityComparer.Instance);

            try
            {
                var transaction = await RunIsolatedAsync(token => CreateMirrorPostingAsync(fromCompanyId, arInvoiceId, token), ct);

                await _exceptions.ResolveForSourceAsync(fromCompanyId, ExceptionCategory.InterCompanyMirror, nameof(ArInvoice),
                    arInvoiceId, userId, "Inter-company mirror posted successfully.", ct);
                await _db.SaveChangesAsync(ct);
                return new MirrorOutcome("Completed", transaction.Id, null, null);
            }
            catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException)
            {
                foreach (var entry in _db.ChangeTracker.Entries().ToList())
                    if (!trackedBefore.Contains(entry.Entity)) entry.State = EntityState.Detached;

                var message = ex is DbUpdateException ? "Database error while posting the mirror: " + ex.GetBaseException().Message : ex.Message;
                var item = await _exceptions.RaiseAsync(fromCompanyId, ExceptionCategory.InterCompanyMirror, nameof(ArInvoice),
                    arInvoiceId, message, userId, ct);
                await _db.SaveChangesAsync(ct);
                return new MirrorOutcome("Failed", null, item.Id, message);
            }
        }

        /// <summary>
        /// Runs <paramref name="attempt"/> so that, if it throws, everything it wrote is undone while the work done
        /// earlier in the same request (the posted invoice) is kept: a savepoint inside the request transaction, or its
        /// own transaction when none is open.
        /// </summary>
        private async Task<T> RunIsolatedAsync<T>(Func<CancellationToken, Task<T>> attempt, CancellationToken ct)
        {
            var ambient = _db.Database.CurrentTransaction;
            if (ambient == null || !ambient.SupportsSavepoints)
                return await _db.InTransactionAsync(attempt, ct);

            const string savepoint = "intercompany_mirror";
            await ambient.CreateSavepointAsync(savepoint, ct);
            try
            {
                var result = await attempt(ct);
                await ambient.ReleaseSavepointAsync(savepoint, ct);
                return result;
            }
            catch
            {
                await ambient.RollbackToSavepointAsync(savepoint, ct);
                throw;
            }
        }

        /// <summary>Inter-company reconciliation report: every transaction between any two group
        /// entities with its matching status, for verification before running eliminations.</summary>
        public async Task<List<IntercompanyTransaction>> GetReconciliationReportAsync(Guid companyId, CancellationToken ct = default)
        {
            using var crossTenant = _db.CrossTenantScope();   // reads other companies on purpose (row-level security allows it only here)
            return await _db.IntercompanyTransactions.IgnoreQueryFilters()
                .Where(t => t.FromCompanyId == companyId || t.ToCompanyId == companyId)
                .OrderByDescending(t => t.TransactionDate)
                .ToListAsync(ct);
        }

        /// <summary>Computes the net open balance between two entities without posting anything --
        /// review this before calling ExecuteNettingAsync.</summary>
        public async Task<NettingProposal> ProposeNettingAsync(Guid companyAId, Guid companyBId, CancellationToken ct = default)
        {
            if (companyAId == Guid.Empty || companyBId == Guid.Empty || companyAId == companyBId)
                throw new InvalidOperationException("Netting requires two distinct companies.");
            using var crossTenant = _db.CrossTenantScope();   // reads other companies on purpose (row-level security allows it only here)
            await EnsureSameActiveTenantPairAsync(companyAId, companyBId, ct);
            var open = await _db.IntercompanyTransactions.IgnoreQueryFilters()
                .Where(t => t.Status == IntercompanyStatus.Matched &&
                            ((t.FromCompanyId == companyAId && t.ToCompanyId == companyBId) ||
                             (t.FromCompanyId == companyBId && t.ToCompanyId == companyAId)))
                .ToListAsync(ct);
            if (open.Any(t => t.Amount <= 0m || !t.SourceArInvoiceId.HasValue ||
                !t.SourceJournalEntryId.HasValue || !t.MirrorApInvoiceId.HasValue ||
                !t.MirrorJournalEntryId.HasValue))
                throw new InvalidOperationException("Only fully source-linked inter-company transactions with posted source and mirror evidence can be netted.");
            var sourceInvoiceIds = open.Select(t => t.SourceArInvoiceId!.Value).Distinct().ToArray();
            var mirrorInvoiceIds = open.Select(t => t.MirrorApInvoiceId!.Value).Distinct().ToArray();
            if (sourceInvoiceIds.Length != open.Count || mirrorInvoiceIds.Length != open.Count)
                throw new InvalidOperationException("An invoice can participate in only one matched inter-company netting item.");
            var sourceEvidence = await _db.ArInvoices.IgnoreQueryFilters().Where(x =>
                sourceInvoiceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id,
                    x => new { x.CompanyId, x.JournalEntryId, x.Status }, ct);
            var mirrorEvidence = await _db.ApInvoices.IgnoreQueryFilters().Where(x =>
                mirrorInvoiceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id,
                    x => new { x.CompanyId, x.JournalEntryId, x.Status }, ct);
            if (sourceEvidence.Count != open.Count || mirrorEvidence.Count != open.Count)
                throw new InvalidOperationException("An inter-company source or mirror invoice is missing from the matched population.");
            foreach (var transaction in open)
            {
                var source = sourceEvidence[transaction.SourceArInvoiceId!.Value];
                var mirror = mirrorEvidence[transaction.MirrorApInvoiceId!.Value];
                if (source.CompanyId != transaction.FromCompanyId || source.Status != InvoiceStatus.Posted ||
                    source.JournalEntryId != transaction.SourceJournalEntryId ||
                    mirror.CompanyId != transaction.ToCompanyId || mirror.Status != InvoiceStatus.Posted ||
                    mirror.JournalEntryId != transaction.MirrorJournalEntryId)
                    throw new InvalidOperationException("Inter-company netting source and mirror invoices must remain posted and retain their exact linked journal identities.");
            }
            var journalIds = open.SelectMany(t => new[] { t.SourceJournalEntryId!.Value, t.MirrorJournalEntryId!.Value }).Distinct().ToArray();
            var postedJournalCount = await _db.JournalEntries.IgnoreQueryFilters().CountAsync(x =>
                journalIds.Contains(x.Id) && x.Status == JournalStatus.Posted, ct);
            if (postedJournalCount != journalIds.Length)
                throw new InvalidOperationException("Both source and mirror journals must remain posted before inter-company netting.");
            var currencies = open.Select(t => (t.Currency ?? string.Empty).Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (currencies.Length > 1)
                throw new InvalidOperationException("Inter-company netting cannot aggregate different transaction currencies; settle each currency separately.");
            var currency = currencies.SingleOrDefault() ?? string.Empty;
            if (currency.Length > 0 && (currency.Length != 3 || currency.Any(ch => ch < 'A' || ch > 'Z')))
                throw new InvalidOperationException("Inter-company netting contains an invalid transaction currency.");
            var aToB = open.Where(t => t.FromCompanyId == companyAId).Sum(t => t.Amount);
            var bToA = open.Where(t => t.FromCompanyId == companyBId).Sum(t => t.Amount);
            var net = Math.Abs(aToB - bToA);
            var payer = aToB > bToA ? companyBId : companyAId;
            return new NettingProposal(companyAId, companyBId, aToB, bToA, net, payer,
                open.Select(t => t.Id).ToList(), currency);
        }

        /// <summary>Posts a single settlement journal in each entity for the net amount, atomically,
        /// and marks all included transactions Settled. In the payer entity: Dr the inter-company
        /// control account (clearing the payable), Cr the bank/clearing account (cash out). In the
        /// payee entity: Dr the bank/clearing account (cash in), Cr the inter-company control
        /// account (clearing the receivable).</summary>
        public Task<NettingBatch> ExecuteNettingAsync(Guid companyAId, Guid companyBId, DateTime settlementDate,
            Guid companyABankAccountId, Guid companyBBankAccountId, CancellationToken ct = default)
        {
            if (companyAId == Guid.Empty || companyBId == Guid.Empty || companyAId == companyBId ||
                settlementDate == default || companyABankAccountId == Guid.Empty || companyBBankAccountId == Guid.Empty)
                throw new InvalidOperationException("Two distinct companies, a settlement date and both bank accounts are required.");

            return _db.InTransactionAsync(async token =>
            {
                using var crossTenant = _db.CrossTenantScope();
                var companyIds = new[] { companyAId, companyBId }.OrderBy(x => x).ToArray();
                // Deterministic lock ordering prevents reciprocal A-to-B / B-to-A netting deadlocks.
                foreach (var companyId in companyIds)
                    await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"intercompany-netting:{companyIds[0]:N}:{companyIds[1]:N}", token);

                var proposal = await ProposeNettingAsync(companyAId, companyBId, token);
                if (proposal.NetAmount <= 0m || string.IsNullOrWhiteSpace(proposal.Currency))
                    throw new InvalidOperationException("No open inter-company balance to net between these entities.");
                var companies = await _db.Companies.IgnoreQueryFilters().Where(x =>
                    x.Id == companyAId || x.Id == companyBId).ToDictionaryAsync(x => x.Id, token);
                if (companies.Count != 2)
                    throw new InvalidOperationException("Both inter-company entities must exist and be accessible.");
                var currencyA = companies[companyAId].FunctionalCurrency.Trim().ToUpperInvariant();
                var currencyB = companies[companyBId].FunctionalCurrency.Trim().ToUpperInvariant();
                if (!string.Equals(currencyA, currencyB, StringComparison.Ordinal) ||
                    !string.Equals(currencyA, proposal.Currency, StringComparison.Ordinal))
                    throw new InvalidOperationException("Netting currently requires both entities and all included inter-company transactions to use the same functional currency. Cross-currency netting requires an approved settlement FX workflow.");

                var payerCompanyId = proposal.PayerCompanyId;
                var payeeCompanyId = payerCompanyId == companyAId ? companyBId : companyAId;
                var payerBankAccountId = payerCompanyId == companyAId ? companyABankAccountId : companyBBankAccountId;
                var payeeBankAccountId = payeeCompanyId == companyAId ? companyABankAccountId : companyBBankAccountId;

                // The payer's AP control comes from the rule where the payee is sender and
                // payer is receiver; the payee's AR control comes from the reverse direction.
                var payeeReceivableRule = await _db.InterCompanyRules.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(r => r.CompanyId == payeeCompanyId &&
                        r.FromCompanyId == payeeCompanyId && r.ToCompanyId == payerCompanyId && r.IsActive, token)
                    ?? throw new InvalidOperationException($"No active inter-company rule configured for {payeeCompanyId} -> {payerCompanyId}.");
                var payerReciprocalRuleExists = await _db.InterCompanyRules.IgnoreQueryFilters().AnyAsync(r =>
                    r.CompanyId == payerCompanyId && r.FromCompanyId == payerCompanyId &&
                    r.ToCompanyId == payeeCompanyId && r.IsActive, token);
                if (!payerReciprocalRuleExists)
                    throw new InvalidOperationException($"No active inter-company rule configured for {payerCompanyId} -> {payeeCompanyId}.");

                var payerBank = await _db.GlAccounts.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
                    x.Id == payerBankAccountId && x.CompanyId == payerCompanyId && x.IsActive && x.IsPostable &&
                    x.Type == GlAccountType.Asset && x.IsBankAccount && x.Currency == proposal.Currency, token)
                    ?? throw new InvalidOperationException("The payer settlement account must be an active, postable bank asset in the payer company.");
                var payeeBank = await _db.GlAccounts.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
                    x.Id == payeeBankAccountId && x.CompanyId == payeeCompanyId && x.IsActive && x.IsPostable &&
                    x.Type == GlAccountType.Asset && x.IsBankAccount && x.Currency == proposal.Currency, token)
                    ?? throw new InvalidOperationException("The payee settlement account must be an active, postable bank asset in the payee company.");
                var payerSupplier = await _db.Suppliers.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
                    x.CompanyId == payerCompanyId && x.LinkedCompanyId == payeeCompanyId, token)
                    ?? throw new InvalidOperationException("The payer company must have a linked supplier record for the payee before netting.");
                if (!payerSupplier.ApAccountId.HasValue)
                    throw new InvalidOperationException("The payer's linked supplier must have an explicit AP control account before netting.");
                var payerControl = await _db.GlAccounts.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
                    x.Id == (payerSupplier.ApAccountId ?? Guid.Empty) && x.CompanyId == payerCompanyId &&
                    x.IsActive && x.IsPostable && x.Type == GlAccountType.Liability && x.Currency == proposal.Currency, token)
                    ?? throw new InvalidOperationException("The payer linked-supplier AP control must be an active, postable same-company liability account.");
                var payeeControl = await _db.GlAccounts.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
                    x.Id == payeeReceivableRule.DefaultSenderArAccountId && x.CompanyId == payeeCompanyId &&
                    x.IsActive && x.IsPostable && x.Type == GlAccountType.Asset && x.Currency == proposal.Currency, token)
                    ?? throw new InvalidOperationException("The payee inter-company AR control must be an active, postable same-company asset account.");

                var payerJe = await _gl.PostAsync(payerCompanyId, settlementDate, JournalSource.AP,
                    "Inter-company netting settlement (payer)", $"NET-{settlementDate:yyyyMMdd}",
                    new[]
                    {
                        new GlLineRequest(payerControl.Id, proposal.NetAmount, 0m, proposal.Currency, 1m, null, "Clear inter-company payable"),
                        new GlLineRequest(payerBank.Id, 0m, proposal.NetAmount, proposal.Currency, 1m, null, "Cash paid in settlement")
                    }, token);

                var payeeJe = await _gl.PostAsync(payeeCompanyId, settlementDate, JournalSource.AR,
                    "Inter-company netting settlement (payee)", $"NET-{settlementDate:yyyyMMdd}",
                    new[]
                    {
                        new GlLineRequest(payeeBank.Id, proposal.NetAmount, 0m, proposal.Currency, 1m, null, "Cash received in settlement"),
                        new GlLineRequest(payeeControl.Id, 0m, proposal.NetAmount, proposal.Currency, 1m, null, "Clear inter-company receivable")
                    }, token);

                var batch = new NettingBatch
                {
                    CompanyId = companyAId, CompanyAId = companyAId, CompanyBId = companyBId,
                    BatchDate = settlementDate, NetAmount = proposal.NetAmount, PayerCompanyId = payerCompanyId,
                    SettlementJournalEntryIdPayer = payerJe.Id, SettlementJournalEntryIdPayee = payeeJe.Id
                };
                _db.NettingBatches.Add(batch);
                var transactions = await _db.IntercompanyTransactions.IgnoreQueryFilters()
                    .Where(t => proposal.TransactionIds.Contains(t.Id) && t.Status == IntercompanyStatus.Matched)
                    .ToListAsync(token);
                if (transactions.Count != proposal.TransactionIds.Count)
                    throw new InvalidOperationException("The open inter-company population changed during netting; retry from a fresh proposal.");
                foreach (var transaction in transactions)
                {
                    transaction.Status = IntercompanyStatus.Settled;
                    transaction.NettingBatchId = batch.Id;
                }
                await _db.SaveChangesAsync(token);
                return batch;
            }, ct);
        }
        private async Task EnsureSameActiveTenantPairAsync(Guid companyAId, Guid companyBId, CancellationToken ct)
        {
            var companies = await _db.Companies.IgnoreQueryFilters().Where(c =>
                c.Id == companyAId || c.Id == companyBId)
                .Select(c => new { c.Id, c.TenantId, c.IsActive, TenantActive = c.Tenant != null && c.Tenant.IsActive })
                .ToListAsync(ct);
            if (companies.Count != 2 || companies.Any(c => !c.IsActive || !c.TenantActive || !c.TenantId.HasValue) ||
                companies.Select(c => c.TenantId).Distinct().Count() != 1)
                throw new InvalidOperationException("Inter-company operations require two active legal entities belonging to the same active customer organisation.");
        }

    }
}
