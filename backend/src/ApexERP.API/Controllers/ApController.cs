using ApexERP.Application.Security;
using ApexERP.API.Authorization;
using ApexERP.API.Common;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ApexERP.API.Controllers
{
    public record CreateApInvoiceRequest(Guid SupplierId, DateTime InvoiceDate, string Currency, decimal ExchangeRate,
        List<ApInvoiceLineRequest> Lines, Guid? FundCentreId, Guid? GrantId, Guid? CommitmentId,
        string? SupplierInvoiceNo = null, Guid? PurchaseOrderId = null);
    public record CreateSupplierRequest(string Code, string Name, string? Email, string? Phone, string? Currency, Guid? ApAccountId, string? VatNo,
        int PaymentTermsDays, bool WhtApplicable, decimal WhtRate, string? BankName = null, string? BankAccountNo = null, string? BankBranch = null);
    public record LinkSupplierProcurementVendorRequest(Guid VendorId, string Reason, string EvidenceReference);
    public record PostApInvoiceRequest(Guid ApControlAccountId, Guid VatInputAccountId, Guid WhtPayableAccountId);
    public record ReverseApInvoiceRequest(DateTime ReversalDate, string Reason);
    public record ReverseApPaymentRequest(DateTime ReversalDate, string Reason, string? BankReference = null);
    public record CreateSupplierCreditNotesRequest(DateTime CreditNoteDate);
    public record ApplySupplierCreditRequest(Guid TargetInvoiceId, decimal Amount, DateTime ApplicationDate);
    public record ReverseSupplierCreditRequest(DateTime ReversalDate, string Reason);
    public record ApPaymentRequest(Guid SupplierId, DateTime PaymentDate, string Currency, decimal Amount,
        PaymentMethod Method, Guid BankGlAccountId, Guid ApControlAccountId, Dictionary<Guid, decimal> Allocations,
        IReadOnlyCollection<SettlementComponentRequest>? ComponentAllocations = null,
        string? BankReference = null);

    public record CreateSupplierFinanceArrangementRequest(string ArrangementReference, string FinanceProviderName,
        string TermsAndConditions, string? SecurityAndGuarantees, DateTime EffectiveFrom, DateTime? EffectiveTo = null);
    public record LinkSupplierFinanceLiabilityRequest(Guid ApInvoiceId, DateTime EntityPaymentDueDate,
        string StatementOfFinancialPositionLineItem, string? EvidenceReference = null);
    public record RecordSupplierFinanceProviderPaymentRequest(decimal Amount, DateTime PaymentDate,
        string ProviderReference, string? EvidenceReference = null);

    [Route("api/v1/ap")]
    public class ApController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly ApService _ap;
        private readonly GrantService _grants;
        private readonly PublicSectorService _publicSector;

        private readonly ApControlsService _controls;
        private readonly SettingsService _settings;
        private readonly AuditService _audit;

        public ApController(ApexErpDbContext db, ApService ap, GrantService grants, PublicSectorService publicSector, ApControlsService controls, SettingsService settings, AuditService audit)
        {
            _db = db;
            _ap = ap;
            _grants = grants;
            _publicSector = publicSector;
            _controls = controls;
            _settings = settings;
            _audit = audit;
        }

        [HttpGet("supplier-finance/arrangements")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetSupplierFinanceArrangements(CancellationToken ct)
        {
            var arrangements = await _db.SupplierFinanceArrangements
                .Where(x => x.CompanyId == CompanyId)
                .OrderBy(x => x.ArrangementReference).ToListAsync(ct);
            var ids = arrangements.Select(x => x.Id).ToArray();
            var liabilities = ids.Length == 0 ? new List<SupplierFinanceLiability>() :
                await _db.SupplierFinanceLiabilities.Where(x => x.CompanyId == CompanyId && ids.Contains(x.ArrangementId))
                    .OrderBy(x => x.CreatedAt).ToListAsync(ct);
            var liabilityIds = liabilities.Select(x => x.Id).ToArray();
            var payments = liabilityIds.Length == 0 ? new List<SupplierFinanceProviderPayment>() :
                await _db.SupplierFinanceProviderPayments.Where(x => x.CompanyId == CompanyId &&
                    liabilityIds.Contains(x.SupplierFinanceLiabilityId)).OrderBy(x => x.PaymentDate).ToListAsync(ct);
            return Ok(arrangements.Select(a => new
            {
                a.Id, a.ArrangementReference, a.FinanceProviderName, a.TermsAndConditions,
                a.SecurityAndGuarantees, a.EffectiveFrom, a.EffectiveTo, a.IsActive,
                liabilities = liabilities.Where(l => l.ArrangementId == a.Id).Select(l => new
                {
                    l.Id, l.ApInvoiceId, l.EntityPaymentDueDate, l.StatementOfFinancialPositionLineItem,
                    l.EvidenceReference,
                    providerPayments = payments.Where(p => p.SupplierFinanceLiabilityId == l.Id)
                        .Select(p => new { p.Id, p.Amount, p.PaymentDate, p.ProviderReference, p.EvidenceReference })
                })
            }));
        }

        [HttpPost("supplier-finance/arrangements")]
        [HasPermission(Permissions.ApInvoicesPost)]
        public async Task<IActionResult> CreateSupplierFinanceArrangement(
            CreateSupplierFinanceArrangementRequest request, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(request.ArrangementReference) ||
                string.IsNullOrWhiteSpace(request.FinanceProviderName) ||
                string.IsNullOrWhiteSpace(request.TermsAndConditions) ||
                request.EffectiveFrom == default ||
                (request.EffectiveTo.HasValue && request.EffectiveTo.Value.Date < request.EffectiveFrom.Date))
                return BadRequest(new { error = "Arrangement reference, finance provider, terms and a valid effective date range are required." });

            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                if (await _db.SupplierFinanceArrangements.AnyAsync(x => x.CompanyId == CompanyId &&
                    x.ArrangementReference == request.ArrangementReference.Trim(), token))
                    return Conflict(new { error = "An arrangement with this reference already exists for the company." });
                var arrangement = new SupplierFinanceArrangement
                {
                    CompanyId = CompanyId,
                    ArrangementReference = request.ArrangementReference.Trim(),
                    FinanceProviderName = request.FinanceProviderName.Trim(),
                    TermsAndConditions = request.TermsAndConditions.Trim(),
                    SecurityAndGuarantees = string.IsNullOrWhiteSpace(request.SecurityAndGuarantees)
                        ? null : request.SecurityAndGuarantees.Trim(),
                    EffectiveFrom = request.EffectiveFrom,
                    EffectiveTo = request.EffectiveTo,
                    IsActive = true,
                    CreatedBy = UserId
                };
                _db.SupplierFinanceArrangements.Add(arrangement);
                await _db.SaveChangesAsync(token);
                return Ok(new { arrangement.Id, arrangement.ArrangementReference });
            }, ct);
        }

        [HttpPost("supplier-finance/arrangements/{arrangementId:guid}/liabilities")]
        [HasPermission(Permissions.ApInvoicesPost)]
        public async Task<IActionResult> LinkSupplierFinanceLiability(
            Guid arrangementId, LinkSupplierFinanceLiabilityRequest request, CancellationToken ct)
        {
            if (request.ApInvoiceId == Guid.Empty || request.EntityPaymentDueDate == default ||
                string.IsNullOrWhiteSpace(request.StatementOfFinancialPositionLineItem))
                return BadRequest(new { error = "A posted AP invoice, entity payment due date and statement-of-financial-position line item are required." });

            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                // Serialize liability linking against AP invoice reversal using the same lock
                // order as ReverseInvoiceAsync: company configuration, invoice reversal, settlement.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"ap-invoice-reversal:{CompanyId:N}:{request.ApInvoiceId:N}", token);
                await _db.AcquireTransactionLockAsync(
                    $"ap-settlement:{CompanyId:N}:{request.ApInvoiceId:N}", token);
                var arrangement = await _db.SupplierFinanceArrangements.FirstOrDefaultAsync(x =>
                    x.Id == arrangementId && x.CompanyId == CompanyId && x.IsActive, token);
                if (arrangement == null) return NotFound(new { error = "Active supplier-finance arrangement not found." });
                var invoice = await _db.ApInvoices.FirstOrDefaultAsync(x =>
                    x.Id == request.ApInvoiceId && x.CompanyId == CompanyId, token);
                if (invoice == null) return NotFound(new { error = "AP invoice not found in this company." });
                if (!invoice.JournalEntryId.HasValue ||
                    invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial) ||
                    invoice.Outstanding <= 0m)
                    return Conflict(new { error = "Only an unpaid or partially unpaid AP invoice with a positive supplier-payable balance and posted source journal can be linked to a supplier-finance arrangement." });
                var sourceJournal = await _db.JournalEntries.FirstOrDefaultAsync(x =>
                    x.Id == invoice.JournalEntryId.Value && x.CompanyId == CompanyId, token);
                if (sourceJournal == null || sourceJournal.Source != JournalSource.AP ||
                    sourceJournal.Status != JournalStatus.Posted || sourceJournal.Reference != invoice.InvoiceNo ||
                    sourceJournal.ReversalOfId.HasValue || sourceJournal.EntryDate.Date != invoice.InvoiceDate.Date ||
                    await _db.JournalEntries.AnyAsync(x => x.CompanyId == CompanyId &&
                        x.ReversalOfId == sourceJournal.Id, token))
                    return Conflict(new { error = "The invoice does not have a valid posted AP source journal with no direct reversal sibling." });
                if (invoice.InvoiceDate.Date < arrangement.EffectiveFrom.Date ||
                    (arrangement.EffectiveTo.HasValue && invoice.InvoiceDate.Date > arrangement.EffectiveTo.Value.Date))
                    return Conflict(new { error = "The invoice date falls outside the arrangement's effective period." });
                if (request.EntityPaymentDueDate.Date < invoice.DueDate.Date)
                    return BadRequest(new { error = "The entity payment due date must be on or after the supplier invoice due date for this supplier-finance arrangement." });
                if (await _db.SupplierFinanceLiabilities.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.ApInvoiceId == invoice.Id, token))
                    return Conflict(new { error = "This AP invoice is already linked to a supplier-finance arrangement." });
                var liability = new SupplierFinanceLiability
                {
                    CompanyId = CompanyId, ArrangementId = arrangement.Id, ApInvoiceId = invoice.Id,
                    EntityPaymentDueDate = request.EntityPaymentDueDate,
                    StatementOfFinancialPositionLineItem = request.StatementOfFinancialPositionLineItem.Trim(),
                    EvidenceReference = string.IsNullOrWhiteSpace(request.EvidenceReference) ? null : request.EvidenceReference.Trim(),
                    CreatedBy = UserId
                };
                _db.SupplierFinanceLiabilities.Add(liability);
                await _db.SaveChangesAsync(token);
                return Ok(new { liability.Id, liability.ArrangementId, liability.ApInvoiceId });
            }, ct);
        }

        [HttpPost("supplier-finance/liabilities/{liabilityId:guid}/provider-payments")]
        [HasPermission(Permissions.ApInvoicesPost)]
        public async Task<IActionResult> RecordSupplierFinanceProviderPayment(
            Guid liabilityId, RecordSupplierFinanceProviderPaymentRequest request, CancellationToken ct)
        {
            if (request.Amount <= 0m || request.PaymentDate == default ||
                string.IsNullOrWhiteSpace(request.ProviderReference) ||
                string.IsNullOrWhiteSpace(request.EvidenceReference))
                return BadRequest(new { error = "A positive amount, payment date, provider reference and provider-settlement evidence reference are required." });
            if (request.PaymentDate.Date > DateTime.UtcNow.Date)
                return BadRequest(new { error = "A supplier-finance provider payment must record an actual payment date and cannot be future-dated." });
            try
            {
                return await _db.InTransactionAsync<IActionResult>(async token =>
                {
                    // Use the shared accounting lock and AP invoice locks so provider settlements
                    // serialize with direct AP payments, invoice reversals and liability linking.
                    await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                    var linkedInvoiceId = await _db.SupplierFinanceLiabilities
                        .Where(x => x.Id == liabilityId && x.CompanyId == CompanyId)
                        .Select(x => (Guid?)x.ApInvoiceId).SingleOrDefaultAsync(token);
                    if (!linkedInvoiceId.HasValue)
                        return NotFound(new { error = "Supplier-finance liability not found." });
                    await _db.AcquireTransactionLockAsync(
                        $"ap-invoice-reversal:{CompanyId:N}:{linkedInvoiceId.Value:N}", token);
                    await _db.AcquireTransactionLockAsync(
                        $"ap-settlement:{CompanyId:N}:{linkedInvoiceId.Value:N}", token);
                    await _db.AcquireTransactionLockAsync(
                        $"supplier-finance-liability:{CompanyId:N}:{liabilityId:N}", token);
                    var liability = await _db.SupplierFinanceLiabilities.FirstOrDefaultAsync(x =>
                        x.Id == liabilityId && x.CompanyId == CompanyId, token);
                    if (liability == null || liability.ApInvoiceId != linkedInvoiceId.Value)
                        return Conflict(new { error = "Supplier-finance liability changed while the settlement was being prepared." });
                    var invoice = await _db.ApInvoices.FirstOrDefaultAsync(x =>
                        x.Id == liability.ApInvoiceId && x.CompanyId == CompanyId, token);
                    if (invoice == null) return Conflict(new { error = "The linked AP invoice is no longer available in this company." });
                    if (!invoice.JournalEntryId.HasValue ||
                        invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial) ||
                        invoice.Outstanding <= 0m)
                        return Conflict(new { error = "Provider payments require a posted AP invoice with a positive remaining supplier-payable balance." });
                    var sourceJournal = await _db.JournalEntries.FirstOrDefaultAsync(x =>
                        x.Id == invoice.JournalEntryId.Value && x.CompanyId == CompanyId, token);
                    if (sourceJournal == null || sourceJournal.Source != JournalSource.AP ||
                        sourceJournal.Status != JournalStatus.Posted || sourceJournal.ReversalOfId.HasValue ||
                        sourceJournal.Reference != invoice.InvoiceNo ||
                        sourceJournal.EntryDate.Date != invoice.InvoiceDate.Date ||
                        await _db.JournalEntries.AnyAsync(x => x.CompanyId == CompanyId &&
                            x.ReversalOfId == sourceJournal.Id, token))
                        return Conflict(new { error = "Provider payments require the exact original AP journal to remain posted and unreversed." });
                    var arrangement = await _db.SupplierFinanceArrangements.FirstOrDefaultAsync(x =>
                        x.Id == liability.ArrangementId && x.CompanyId == CompanyId, token);
                    if (arrangement == null || invoice.InvoiceDate.Date < arrangement.EffectiveFrom.Date ||
                        (arrangement.EffectiveTo.HasValue && invoice.InvoiceDate.Date > arrangement.EffectiveTo.Value.Date))
                        return Conflict(new { error = "The linked invoice must belong to the same-company arrangement's effective period." });
                    if (SupplierFinanceDisclosureEvidence.PaymentPredatesInvoiceOrArrangement(
                        request.PaymentDate, invoice.InvoiceDate, arrangement.EffectiveFrom))
                        return BadRequest(new { error = "Provider payment date cannot precede the supplier invoice or arrangement." });
                    var existing = await _db.SupplierFinanceProviderPayments.Where(x =>
                        x.CompanyId == CompanyId && x.SupplierFinanceLiabilityId == liability.Id).ToListAsync(token);
                    if (existing.Any(x => x.ProviderReference.Equals(request.ProviderReference.Trim(), StringComparison.OrdinalIgnoreCase)))
                        return Conflict(new { error = "This provider payment reference has already been recorded for the liability." });
                    // invoice.Outstanding is the current AP subledger residual after direct
                    // payments and approved credit applications. Provider events are separate,
                    // so include prior provider payments to prevent settling the same residual twice.
                    var supplierPayable = invoice.Outstanding;
                    if (existing.Sum(x => x.Amount) + request.Amount > supplierPayable + 0.000001m)
                        return BadRequest(new { error = "Cumulative provider payments cannot exceed the remaining supplier-payable balance after direct settlements and approved credits." });
                    var payment = new SupplierFinanceProviderPayment
                    {
                        CompanyId = CompanyId, SupplierFinanceLiabilityId = liability.Id,
                        Amount = request.Amount, PaymentDate = request.PaymentDate,
                        ProviderReference = request.ProviderReference.Trim(),
                        EvidenceReference = string.IsNullOrWhiteSpace(request.EvidenceReference) ? null : request.EvidenceReference.Trim(),
                        CreatedBy = UserId
                    };
                    _db.SupplierFinanceProviderPayments.Add(payment);
                    await _db.SaveChangesAsync(token);
                    return Ok(new { payment.Id, payment.SupplierFinanceLiabilityId, payment.Amount, payment.PaymentDate });
                }, ct);
            }
            catch (DbUpdateException exception) when (
                exception.GetBaseException() is PostgresException postgres &&
                postgres.SqlState == "23505" &&
                postgres.ConstraintName == "UX_SupplierFinanceProviderPayments_Company_Liability_Ref_CI")
            {
                return Conflict(new { error = "This provider payment reference has already been recorded for the liability." });
            }
            catch (DbUpdateException exception) when (
                exception.GetBaseException() is PostgresException postgres &&
                postgres.SqlState == "P0001" &&
                postgres.MessageText.Contains("Cumulative provider payments cannot exceed", StringComparison.Ordinal))
            {
                return BadRequest(new { error = "Cumulative provider payments cannot exceed the invoice supplier-payable amount after withholding tax." });
            }
        }

        [HttpGet("supplier-finance/disclosures")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetSupplierFinanceDisclosures(
            [FromQuery] DateTime periodStart, [FromQuery] DateTime periodEnd, CancellationToken ct)
        {
            if (periodStart == default || periodEnd == default || periodStart.Date > periodEnd.Date)
                return BadRequest(new { error = "A valid supplier-finance reporting period is required." });

            var rows = await (from liability in _db.SupplierFinanceLiabilities
                join arrangement in _db.SupplierFinanceArrangements on liability.ArrangementId equals arrangement.Id
                join invoice in _db.ApInvoices on liability.ApInvoiceId equals invoice.Id
                where liability.CompanyId == CompanyId && arrangement.CompanyId == CompanyId && invoice.CompanyId == CompanyId
                select new { Liability = liability, Arrangement = arrangement, Invoice = invoice }).ToListAsync(ct);
            var companyCurrency = await _db.Companies.Where(x => x.Id == CompanyId)
                .Select(x => x.FunctionalCurrency).SingleAsync(ct);
            var invoiceNos = rows.Select(x => x.Invoice.InvoiceNo).ToArray();

            async Task<Dictionary<string, decimal>> GetOutstandingAtAsync(DateTime date)
            {
                var amounts = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                await _ap.GetAgeingAsync(CompanyId, date, ct, onDocument: (invoiceNo, _, amount) =>
                    amounts[invoiceNo] = amount);
                return amounts;
            }

            var openingDate = periodStart.Date.AddDays(-1);
            var opening = await GetOutstandingAtAsync(openingDate);
            var closing = await GetOutstandingAtAsync(periodEnd.Date);
            var liabilityIds = rows.Select(x => x.Liability.Id).ToArray();
            var providerPayments = liabilityIds.Length == 0 ? new List<SupplierFinanceProviderPayment>() :
                await _db.SupplierFinanceProviderPayments.Where(x => x.CompanyId == CompanyId &&
                    liabilityIds.Contains(x.SupplierFinanceLiabilityId) &&
                    x.PaymentDate.Date <= periodEnd.Date).ToListAsync(ct);
            var unlinkedInvoices = await _db.ApInvoices.Where(x => x.CompanyId == CompanyId &&
                !invoiceNos.Contains(x.InvoiceNo) && x.InvoiceDate.Date <= periodEnd.Date &&
                (x.Status == InvoiceStatus.Posted || x.Status == InvoiceStatus.Partial || x.Status == InvoiceStatus.Paid))
                .Select(x => new { x.InvoiceDate, x.DueDate, x.InvoiceNo }).ToListAsync(ct);
            var comparableDays = unlinkedInvoices.Where(x => closing.ContainsKey(x.InvoiceNo))
                .Select(x => (x.DueDate.Date - x.InvoiceDate.Date).Days).ToArray();

            // Ageing is expressed in functional currency, whereas provider payments
            // are recorded in invoice currency. Do not compare unlike units or
            // silently cap a foreign amount against a functional carrying amount.
            // Until dated provider-payment FX evidence is available, fail closed.
            if (rows.Any(x => !string.Equals(x.Invoice.Currency, companyCurrency, StringComparison.OrdinalIgnoreCase) &&
                providerPayments.Any(p => p.SupplierFinanceLiabilityId == x.Liability.Id)))
                return Conflict(new { error = "Supplier-finance disclosures require functional-currency provider-payment evidence for foreign-currency invoices." });

            if (rows.GroupBy(x => x.Invoice.InvoiceNo, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                return Conflict(new { error = "Supplier-finance disclosures require unique invoice references within the company." });

            var result = rows.GroupBy(x => x.Arrangement.Id).Select(group =>
            {
                var first = group.First();
                var linkedDays = group.Select(x =>
                    (x.Liability.EntityPaymentDueDate.Date - x.Invoice.InvoiceDate.Date).Days).ToArray();
                var openingCarrying = group.Sum(x => opening.GetValueOrDefault(x.Invoice.InvoiceNo));
                var closingCarrying = group.Sum(x => closing.GetValueOrDefault(x.Invoice.InvoiceNo));
                // A provider may pay only part of an invoice. Never report the entire
                // outstanding invoice as provider-paid merely because one payment exists.
                decimal ProviderPaidAt(DateTime date, Dictionary<string, decimal> balances) =>
                    group.Sum(x => Math.Min(
                        Math.Max(0m, balances.GetValueOrDefault(x.Invoice.InvoiceNo)),
                        providerPayments.Where(p => p.SupplierFinanceLiabilityId == x.Liability.Id &&
                            p.PaymentDate.Date <= date.Date).Sum(p => p.Amount)));
                var paidAtOpening = ProviderPaidAt(openingDate, opening);
                var paidAtClosing = ProviderPaidAt(periodEnd.Date, closing);
                return new
                {
                    first.Arrangement.Id, first.Arrangement.ArrangementReference, first.Arrangement.FinanceProviderName,
                    first.Arrangement.TermsAndConditions, first.Arrangement.SecurityAndGuarantees,
                    OpeningCarryingAmount = openingCarrying,
                    ClosingCarryingAmount = closingCarrying,
                    OpeningAmountForWhichSupplierAlreadyPaid = paidAtOpening,
                    ClosingAmountForWhichSupplierAlreadyPaid = paidAtClosing,
                    StatementOfFinancialPositionLineItems = group.Select(x => x.Liability.StatementOfFinancialPositionLineItem)
                        .Distinct().OrderBy(x => x).ToArray(),
                    ArrangementPaymentDueDays = new { Minimum = linkedDays.Min(), Maximum = linkedDays.Max() },
                    ComparableTradePayableDueDays = comparableDays.Length == 0 ? null :
                        new { Minimum = comparableDays.Min(), Maximum = comparableDays.Max() },
                    Liabilities = group.Select(x => new
                    {
                        x.Invoice.Id, x.Invoice.InvoiceNo, x.Invoice.SupplierId, x.Invoice.Currency,
                        x.Invoice.InvoiceDate, SupplierInvoiceDueDate = x.Invoice.DueDate,
                        x.Liability.EntityPaymentDueDate,
                        OpeningCarryingAmount = opening.GetValueOrDefault(x.Invoice.InvoiceNo),
                        ClosingCarryingAmount = closing.GetValueOrDefault(x.Invoice.InvoiceNo),
                        ProviderPayments = providerPayments.Where(p => p.SupplierFinanceLiabilityId == x.Liability.Id)
                            .OrderBy(p => p.PaymentDate).Select(p => new
                            {
                                p.Amount, p.PaymentDate, p.ProviderReference, p.EvidenceReference
                            })
                    }).ToArray()
                };
            }).ToArray();

            return Ok(new
            {
                PeriodStart = periodStart.Date, PeriodEnd = periodEnd.Date,
                FunctionalCurrency = companyCurrency,
                MeasurementBasis = "AP ageing reconstructed from posted AP source journals, dated settlements and supplier-credit applications; provider-paid liability amounts use the same reporting-date carrying values.",
                Arrangements = result,
                ComparableTradePayableDueDays = comparableDays.Length == 0 ? null :
                    new { Minimum = comparableDays.Min(), Maximum = comparableDays.Max() }
            });
        }

        [HttpGet("suppliers")]
        public async Task<IActionResult> GetSuppliers(CancellationToken ct)
        {
            var suppliers = await _db.Suppliers.Where(s => s.CompanyId == CompanyId)
                .OrderBy(s => s.Name).ToListAsync(ct);
            var vendorIds = suppliers.Where(s => s.ProcurementVendorId.HasValue)
                .Select(s => s.ProcurementVendorId!.Value).Distinct().ToArray();
            var vendors = vendorIds.Length == 0
                ? new Dictionary<Guid, (Guid Id, string Code, string Name)>()
                : await _db.Vendors.Where(v => v.CompanyId == CompanyId && vendorIds.Contains(v.Id))
                    .Select(v => new { v.Id, v.Code, v.Name })
                    .ToDictionaryAsync(v => v.Id, v => (v.Id, v.Code, v.Name), ct);
            return Ok(suppliers.Select(s => new
            {
                s.Id, s.CompanyId, s.Code, s.Name, s.Email, s.Phone, s.Currency, s.ApAccountId,
                s.VatNo, s.PaymentTermsDays, s.WhtApplicable, s.WhtRate, s.IsActive,
                // Supplier bank coordinates are intentionally excluded from the general AP register.
                // Payment execution and verified bank-change workflows read them server-side.
                s.PaymentHold, s.LinkedCompanyId,
                s.ProcurementVendorId, s.ProcurementVendorLinkedAtUtc, s.ProcurementVendorLinkedBy,
                s.ProcurementVendorLinkReason, s.ProcurementVendorLinkEvidenceReference,
                s.CreatedAt, s.UpdatedAt, s.CreatedBy, s.UpdatedBy,
                procurementVendor = s.ProcurementVendorId.HasValue && vendors.TryGetValue(s.ProcurementVendorId.Value, out var vendor)
                    ? new { id = vendor.Id, code = vendor.Code, name = vendor.Name }
                    : null
            }));
        }

        [HttpPost("suppliers")]
        public async Task<IActionResult> CreateSupplier(CreateSupplierRequest r, CancellationToken ct)
        {
            // A request model, not the entity: the client cannot set the id, tenant or payment hold.
            if (string.IsNullOrWhiteSpace(r.Code) || string.IsNullOrWhiteSpace(r.Name))
                return BadRequest(new { error = "A supplier code and name are required." });
            if (r.WhtRate < 0 || r.WhtRate > 1)
                return BadRequest(new { error = "The withholding rate must be between 0 and 1 (for example 0.10 for 10%)." });

            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                var companyCurrency = await _db.Companies.Where(x => x.Id == CompanyId)
                    .Select(x => x.FunctionalCurrency).SingleOrDefaultAsync(token);
                var currency = JournalValidator.NormaliseCurrency(
                    string.IsNullOrWhiteSpace(r.Currency) ? companyCurrency : r.Currency);
                if (currency == null)
                    return BadRequest(new { error = "A valid supplier or company functional currency is required." });
                if (r.PaymentTermsDays < 0)
                    return BadRequest(new { error = "Supplier payment terms cannot be negative." });
                if (await _db.Suppliers.AnyAsync(x => x.CompanyId == CompanyId && x.Code == r.Code.Trim(), token))
                    return Conflict(new { error = $"Supplier code {r.Code.Trim()} already exists." });

                var supplier = new Supplier
                {
                    CompanyId = CompanyId, Code = r.Code.Trim(), Name = r.Name.Trim(),
                    Email = r.Email, Phone = r.Phone, Currency = currency,
                    ApAccountId = r.ApAccountId, VatNo = r.VatNo, PaymentTermsDays = r.PaymentTermsDays,
                    WhtApplicable = r.WhtApplicable, WhtRate = r.WhtRate,
                    BankName = r.BankName, BankAccountNo = r.BankAccountNo, BankBranch = r.BankBranch,
                    CreatedBy = UserId
                };
                _db.Suppliers.Add(supplier);
                await _db.SaveChangesAsync(token);
                // Do not serialize the Supplier entity: it contains raw bank coordinates.
                return Ok(new
                {
                    supplier.Id, supplier.CompanyId, supplier.Code, supplier.Name, supplier.Email, supplier.Phone,
                    supplier.Currency, supplier.ApAccountId, supplier.VatNo, supplier.PaymentTermsDays,
                    supplier.WhtApplicable, supplier.WhtRate, supplier.IsActive, supplier.PaymentHold,
                    supplier.LinkedCompanyId, supplier.CreatedAt, supplier.UpdatedAt, supplier.CreatedBy, supplier.UpdatedBy
                });
            }, ct);
        }

        [HttpGet("suppliers/procurement-vendor-candidates")]
        public async Task<IActionResult> GetProcurementVendorCandidates(CancellationToken ct)
        {
            var candidates = await _db.Vendors
                .Where(v => v.CompanyId == CompanyId && !_db.Suppliers.Any(s =>
                    s.CompanyId == CompanyId && s.ProcurementVendorId == v.Id))
                .OrderBy(v => v.Name)
                .Select(v => new { v.Id, v.Code, v.Name, v.IsApproved, v.IsBlacklisted })
                .ToListAsync(ct);
            return Ok(candidates);
        }

        [HttpPost("suppliers/{id:guid}/procurement-vendor-link")]
        [HasPermission("ap.write")]
        public async Task<IActionResult> LinkSupplierToProcurementVendor(Guid id,
            LinkSupplierProcurementVendorRequest request, CancellationToken ct)
        {
            if (request.VendorId == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason) ||
                request.Reason.Trim().Length < 20 || request.Reason.Trim().Length > 1000 ||
                string.IsNullOrWhiteSpace(request.EvidenceReference) ||
                request.EvidenceReference.Trim().Length < 3 || request.EvidenceReference.Trim().Length > 200)
                return BadRequest(new { error = "A vendor, a reason of 20–1000 characters and an evidence reference of 3–200 characters are required." });

            var supplier = await _db.Suppliers.FirstOrDefaultAsync(x => x.CompanyId == CompanyId && x.Id == id, ct);
            if (supplier == null) return NotFound(new { error = "Supplier not found in this company." });
            if (supplier.ProcurementVendorId.HasValue)
            {
                if (supplier.ProcurementVendorId.Value == request.VendorId)
                    return Ok(new { supplier.Id, supplier.ProcurementVendorId, supplier.ProcurementVendorLinkedAtUtc, alreadyLinked = true });
                return Conflict(new { error = "This supplier already has an immutable procurement vendor crosswalk." });
            }

            var vendor = await _db.Vendors.FirstOrDefaultAsync(x => x.CompanyId == CompanyId && x.Id == request.VendorId, ct);
            if (vendor == null) return BadRequest(new { error = "The selected procurement vendor does not belong to this company." });
            if (await _db.Suppliers.AnyAsync(x => x.CompanyId == CompanyId && x.ProcurementVendorId == vendor.Id, ct))
                return Conflict(new { error = "The selected procurement vendor is already linked to another AP supplier." });

            var linkedAt = DateTime.UtcNow;
            var reason = request.Reason.Trim();
            var evidence = request.EvidenceReference.Trim();
            supplier.ProcurementVendorId = vendor.Id;
            supplier.ProcurementVendorLinkedAtUtc = linkedAt;
            supplier.ProcurementVendorLinkedBy = UserId;
            supplier.ProcurementVendorLinkReason = reason;
            supplier.ProcurementVendorLinkEvidenceReference = evidence;
            _audit.Record(CompanyId, UserId, "LINK", "AP", "SupplierProcurementVendorCrosswalk", supplier.Id,
                null, new { supplierId = supplier.Id, supplierCode = supplier.Code, supplierName = supplier.Name,
                    vendorId = vendor.Id, vendorCode = vendor.Code, vendorName = vendor.Name,
                    linkedAt, linkedBy = UserId, reason, evidence });
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                return Conflict(new { error = "The procurement vendor was linked concurrently or the crosswalk failed a database integrity rule. Refresh and verify the supplier before retrying." });
            }
            return Ok(new { supplier.Id, supplier.ProcurementVendorId, supplier.ProcurementVendorLinkedAtUtc, alreadyLinked = false });
        }

        /// <summary>Without <c>page</c> the latest 200 invoices come back as before; with <c>page</c> (and optional <c>pageSize</c>, max 200) the response is paged.</summary>
        [HttpGet("invoices")]
        public async Task<IActionResult> GetInvoices([FromQuery] int? page, [FromQuery] int pageSize = 50)
        {
            var q = _db.ApInvoices.Include(i => i.Lines).Include(i => i.Supplier).Where(i => i.CompanyId == CompanyId).OrderByDescending(i => i.InvoiceDate).ThenBy(i => i.Id);
            return page == null ? Ok(await q.Take(200).ToListAsync()) : Ok(await q.ToPagedAsync(page, pageSize));
        }

        /// <summary>Creates a draft AP invoice. If GrantId is supplied and that grant enforces
        /// restrictions, each line's spend is checked against its GL-account budget before the
        /// invoice is created -- a genuinely-over-budget grant expenditure is rejected outright.</summary>
        [HttpGet("invoices/{id:guid}/settlement-components")]
        public async Task<IActionResult> GetSettlementComponents(Guid id, CancellationToken ct)
        {
            var invoice = await _db.ApInvoices.Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.CompanyId == CompanyId && x.Id == id, ct);
            if (invoice == null) return NotFound(new { error = "Invoice not found." });

            var taxes = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == CompanyId &&
                x.InvoiceKind == "AP" && x.InvoiceId == id && x.TaxType == TaxType.VAT).ToListAsync(ct);
            var prior = await _db.SettlementComponentAllocations.Where(x => x.CompanyId == CompanyId &&
                x.SettlementKind == "AP" && x.InvoiceId == id).ToListAsync(ct);

            return Ok(new
            {
                invoiceId = id,
                invoice.VatAmount,
                invoice.WhtAmount,
                lines = invoice.Lines.Select(line => new
                {
                    id = line.Id, description = line.Description, amount = line.LineSubtotal,
                    allocated = prior.Where(x => x.InvoiceLineId == line.Id).Sum(x => x.AmountApplied),
                    remaining = line.LineSubtotal - prior.Where(x => x.InvoiceLineId == line.Id).Sum(x => x.AmountApplied)
                }),
                taxComponents = taxes.Select(tax => new
                {
                    id = tax.Id, taxType = tax.TaxType.ToString(), amount = tax.Amount,
                    allocated = prior.Where(x => x.TaxComponentId == tax.Id).Sum(x => x.AmountApplied),
                    remaining = tax.Amount - prior.Where(x => x.TaxComponentId == tax.Id).Sum(x => x.AmountApplied)
                })
            });
        }

        [HttpPost("invoices")]
        public async Task<IActionResult> CreateInvoice(CreateApInvoiceRequest req)
        {
            try
            {
                if (req.GrantId.HasValue)
                {
                    foreach (var line in req.Lines)
                    {
                        var lineAmount = line.Quantity * line.UnitCost;
                        if (await _grants.WouldExceedBudgetAsync(CompanyId, req.GrantId.Value, line.GlAccountId, lineAmount))
                            return BadRequest(new { error = $"Posting {lineAmount:N2} to this account would exceed the grant's approved budget for that line." });
                    }
                }

                var invoice = await _ap.CreateInvoiceAsync(CompanyId, req.SupplierId, req.InvoiceDate, req.Currency, req.ExchangeRate,
                    req.Lines, req.FundCentreId, req.GrantId, req.CommitmentId, default, req.SupplierInvoiceNo, req.PurchaseOrderId);
                return Ok(invoice);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("invoices/{id}/post")]
        [HasPermission(Permissions.ApInvoicesPost)]
        public async Task<IActionResult> PostInvoice(Guid id, PostApInvoiceRequest req)
        {
            try
            {
                var invoice = await _ap.PostInvoiceAsync(CompanyId, id, req.ApControlAccountId, req.VatInputAccountId, req.WhtPayableAccountId);

                // A three-way-match block is a committed review result, not a failed
                // transaction: preserve it and return a conflict while the invoice stays Draft.
                if (invoice.Status == InvoiceStatus.Draft && invoice.MatchStatus == "Discrepancy")
                    return Conflict(new
                    {
                        error = "Three-way match discrepancy must be reviewed before this invoice can be posted.",
                        invoiceId = invoice.Id,
                        matchStatus = invoice.MatchStatus,
                        matchNotes = invoice.MatchNotes,
                        paymentAllowed = false
                    });

                // Commitment realisation is already performed atomically inside ApService.PostInvoiceAsync.
                return Ok(invoice);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("invoices/{id:guid}/reverse")]
        [HasPermission(Permissions.GlJournalsReverse)]
        public async Task<IActionResult> ReverseInvoice(Guid id, ReverseApInvoiceRequest request, CancellationToken ct)
        {
            try { return Ok(await _ap.ReverseInvoiceAsync(CompanyId, id, request.ReversalDate, request.Reason, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("payments")]
        [HasPermission(Permissions.ApPaymentsCreate)]
        public async Task<IActionResult> CreatePayment(ApPaymentRequest req)
        {
            try
            {
                // Supplier hold, pending bank change and unresolved three-way-match discrepancies stop a payment (spec 16).
                await _controls.ValidatePaymentAsync(CompanyId, req.SupplierId, req.Allocations);

                // Above the configured limit a payment must go through a payment run so a second person authorises it.
                var limit = await _settings.GetDecimalAsync(CompanyId, "ap.directPayment.maxAmount", decimal.MaxValue);
                if (req.Amount > limit)
                    return BadRequest(new { error = $"Payments above {limit:N2} must be made through a payment run, authorised by a second person." });

                var payment = await _ap.PayAndAllocateAsync(CompanyId, req.SupplierId, req.PaymentDate, req.Currency,
                    req.Amount, req.Method, req.BankGlAccountId, req.ApControlAccountId, req.Allocations,
                    componentAllocations: req.ComponentAllocations?.Select(x => new SettlementComponentInput(
                        x.InvoiceId, x.InvoiceLineId, x.TaxComponentId, x.AmountApplied)).ToArray(),
                    bankReference: req.BankReference);
                payment.PreparedBy = UserId;
                await _db.SaveChangesAsync();
                return Ok(payment);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("payments")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetPayments([FromQuery] int? year, CancellationToken ct)
        {
            var query = _db.ApPayments.Where(x => x.CompanyId == CompanyId);
            if (year.HasValue) query = query.Where(x => x.PaymentDate.Year == year.Value);
            return Ok(await query.OrderByDescending(x => x.PaymentDate).Take(500)
                .Select(payment => new
                {
                    payment.Id,
                    payment.CompanyId,
                    payment.PaymentNo,
                    payment.SupplierId,
                    payment.PaymentDate,
                    payment.Currency,
                    payment.Amount,
                    payment.PaymentMethod,
                    payment.JournalEntryId,
                    payment.BankAccountId,
                    payment.BankReference,
                    payment.PreparedBy,
                    payment.AuthorisedBy,
                    payment.AuthorisedAt,
                    payment.PaymentRunId,
                    payment.WithholdingCertificateNo,
                    CanReverse = payment.JournalEntryId.HasValue &&
                        _db.JournalEntries.Any(j => j.CompanyId == CompanyId &&
                            j.Id == payment.JournalEntryId.Value && j.Status == JournalStatus.Posted) &&
                        !_db.JournalEntries.Any(j => j.CompanyId == CompanyId &&
                            j.ReversalOfId == payment.JournalEntryId.Value)
                }).ToListAsync(ct));
        }

        [HttpPost("payments/{id:guid}/reverse")]
        [HasPermission(Permissions.GlJournalsReverse)]
        public async Task<IActionResult> ReversePayment(Guid id, ReverseApPaymentRequest request, CancellationToken ct)
        {
            try
            {
                var payment = await _db.ApPayments.FirstOrDefaultAsync(x =>
                    x.CompanyId == CompanyId && x.Id == id, ct);
                if (payment == null) return NotFound(new { error = "AP payment not found." });
                var reversal = await _ap.ReversePaymentAsync(
                    CompanyId, id, request.ReversalDate, request.Reason, UserId, ct, request.BankReference);
                _audit.Record(CompanyId, UserId, "ApPayment.Reversed", "Finance",
                    nameof(ApPayment), payment.Id,
                    new { payment.PaymentNo, payment.JournalEntryId },
                    new { ReversalJournalEntryId = reversal.Id, ReversalDate = reversal.EntryDate,
                        Reason = request.Reason, BankReference = request.BankReference });
                await _db.SaveChangesAsync(ct);
                return Ok(new
                {
                    payment.Id, payment.PaymentNo, payment.JournalEntryId,
                    ReversalJournalEntryId = reversal.Id,
                    ReversalDate = reversal.EntryDate,
                    ReversalStatus = reversal.Status.ToString(),
                    ReversalReason = reversal.Description
                });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }


        [HttpGet("supplier-credit-notes")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetSupplierCreditNotes(CancellationToken ct)
        {
            var notes = await _db.ApSupplierCreditNotes.Include(x => x.Lines)
                .Where(x => x.CompanyId == CompanyId)
                .OrderByDescending(x => x.CreditNoteDate).ThenBy(x => x.CreditNoteNo)
                .Take(500).ToListAsync(ct);
            return Ok(notes);
        }

        [HttpGet("supplier-credit-notes/{id:guid}/applications")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetSupplierCreditApplications(Guid id, CancellationToken ct)
        {
            var noteExists = await _db.ApSupplierCreditNotes.AnyAsync(x =>
                x.CompanyId == CompanyId && x.Id == id, ct);
            if (!noteExists) return NotFound(new { error = "Supplier credit note not found." });
            var applications = await (
                from application in _db.ApSupplierCreditApplications
                join invoice in _db.ApInvoices on application.ApInvoiceId equals invoice.Id
                where application.CompanyId == CompanyId && application.ApSupplierCreditNoteId == id &&
                    invoice.CompanyId == CompanyId
                orderby application.ApplicationDate, application.Id
                select new
                {
                    application.Id, application.ApSupplierCreditNoteId, application.ApInvoiceId,
                    invoice.InvoiceNo, application.AppliedAmount, application.ApplicationDate,
                    application.ReversedAtUtc, application.ReversedBy, application.ReversalReason
                }).ToListAsync(ct);
            return Ok(applications);
        }

        [HttpPost("supplier-returns/{id:guid}/credit-notes")]
        [HasPermission(Permissions.ApInvoicesPost)]
        public async Task<IActionResult> CreateSupplierCreditNotes(Guid id, CreateSupplierCreditNotesRequest request, CancellationToken ct)
        {
            try
            {
                var notes = await _ap.CreateSupplierCreditNotesFromReturnAsync(CompanyId, id, request.CreditNoteDate, ct);
                return Ok(notes);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("supplier-credit-notes/{id:guid}/post")]
        [HasPermission(Permissions.ApInvoicesPost)]
        public async Task<IActionResult> PostSupplierCreditNote(Guid id, CancellationToken ct)
        {
            try { return Ok(await _ap.PostSupplierCreditNoteAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("supplier-credit-notes/{id:guid}/apply")]
        [HasPermission(Permissions.ApPaymentsCreate)]
        public async Task<IActionResult> ApplySupplierCredit(Guid id, ApplySupplierCreditRequest request, CancellationToken ct)
        {
            try
            {
                return Ok(await _ap.ApplySupplierCreditAsync(CompanyId, id, request.TargetInvoiceId,
                    request.Amount, request.ApplicationDate, UserId, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("supplier-credit-applications/{id:guid}/reverse")]
        [HasPermission(Permissions.GlJournalsReverse)]
        public async Task<IActionResult> ReverseSupplierCreditApplication(Guid id, ReverseSupplierCreditRequest request, CancellationToken ct)
        {
            try
            {
                return Ok(await _ap.ReverseSupplierCreditApplicationAsync(CompanyId, id,
                    request.ReversalDate, UserId, request.Reason, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("supplier-credit-notes/{id:guid}/reverse")]
        [HasPermission(Permissions.GlJournalsReverse)]
        public async Task<IActionResult> ReverseSupplierCreditNote(Guid id, ReverseSupplierCreditRequest request, CancellationToken ct)
        {
            try
            {
                return Ok(await _ap.ReverseSupplierCreditNoteAsync(CompanyId, id,
                    request.ReversalDate, UserId, request.Reason, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("ageing")]
        public async Task<IActionResult> GetAgeing([FromQuery] DateTime? asOf)
        {
            var result = await _ap.GetAgeingAsync(CompanyId, asOf ?? DateTime.UtcNow);
            return Ok(result.Select(r => new { r.SupplierId, r.SupplierName, r.Current, r.Days30, r.Days60, r.Days90Plus, r.Total }));
        }
    }
}
