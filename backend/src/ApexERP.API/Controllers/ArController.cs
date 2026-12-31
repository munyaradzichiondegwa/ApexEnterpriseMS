using ApexERP.Application.Security;
using ApexERP.API.Authorization;
using ApexERP.API.Common;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record CreateArInvoiceRequest(Guid CustomerId, DateTime InvoiceDate, string Currency, decimal ExchangeRate,
        List<ArInvoiceLineRequest> Lines, Guid VatControlAccountId, Guid? GrantId, Guid? FundCentreId = null);
    public record PostArInvoiceRequest(Guid ArControlAccountId, Guid VatOutputAccountId, bool FiscaliseWithFdms = false);
    public record ReverseArInvoiceRequest(DateTime ReversalDate, string Reason);
    public record SettlementComponentRequest(Guid InvoiceId, Guid? InvoiceLineId, Guid? TaxComponentId, decimal AmountApplied);
    public record ArReceiptRequest(Guid CustomerId, DateTime ReceiptDate, string Currency, decimal Amount,
        PaymentMethod Method, string? Reference, Guid BankGlAccountId, Guid ArControlAccountId, Dictionary<Guid, decimal> Allocations,
        IReadOnlyCollection<SettlementComponentRequest>? ComponentAllocations = null);
    public record CreateReturnCreditNoteRequest(Guid CustomerReturnId, IReadOnlyCollection<CustomerReturnCreditInput> Lines,
        Guid ArControlAccountId, Guid? VatOutputAccountId, string Reason);

    public record CreateCustomerRequest(string Code, string Name, string? Email, string? Phone, string? Currency, decimal CreditLimit, Guid? ArAccountId, string? VatNo,
        int PaymentTermsDays, string? Tin = null, string? LegalName = null, string? FiscalAddress = null);

    [Route("api/v1/ar")]
    public class ArController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly ArService _ar;
        private readonly FdmsService _fdms;
        private readonly ReceivablesControlService _credit;
        private readonly InterCompanyService _interCompany;

        public ArController(ApexErpDbContext db, ArService ar, FdmsService fdms, InterCompanyService interCompany, ReceivablesControlService credit)
        {
            _db = db;
            _ar = ar;
            _fdms = fdms;
            _interCompany = interCompany;
            _credit = credit;
        }

        [HttpGet("customers")]
        public async Task<IActionResult> GetCustomers() => Ok(await _db.Customers.Where(c => c.CompanyId == CompanyId).ToListAsync());

        [HttpPost("customers")]
        public async Task<IActionResult> CreateCustomer(CreateCustomerRequest r, CancellationToken ct)
        {
            // A request model, not the entity: the client cannot set the id, tenant or inter-company link.
            if (string.IsNullOrWhiteSpace(r.Code) || string.IsNullOrWhiteSpace(r.Name))
                return BadRequest(new { error = "A customer code and name are required." });
            if (r.CreditLimit < 0)
                return BadRequest(new { error = "The credit limit cannot be negative." });

            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                var companyCurrency = await _db.Companies.Where(x => x.Id == CompanyId)
                    .Select(x => x.FunctionalCurrency).SingleOrDefaultAsync(token);
                var currency = JournalValidator.NormaliseCurrency(
                    string.IsNullOrWhiteSpace(r.Currency) ? companyCurrency : r.Currency);
                if (currency == null)
                    return BadRequest(new { error = "A valid customer or company functional currency is required." });
                if (r.PaymentTermsDays < 0)
                    return BadRequest(new { error = "Customer payment terms cannot be negative." });
                if (await _db.Customers.AnyAsync(x => x.CompanyId == CompanyId && x.Code == r.Code.Trim(), token))
                    return Conflict(new { error = $"Customer code {r.Code.Trim()} already exists." });

                var customer = new Customer
                {
                    CompanyId = CompanyId, Code = r.Code.Trim(), Name = r.Name.Trim(),
                    Email = r.Email, Phone = r.Phone, Currency = currency,
                    CreditLimit = r.CreditLimit, ArAccountId = r.ArAccountId, VatNo = r.VatNo,
                    PaymentTermsDays = r.PaymentTermsDays, Tin = r.Tin, LegalName = r.LegalName,
                    FiscalAddress = r.FiscalAddress, CreatedBy = UserId
                };
                _db.Customers.Add(customer);
                await _db.SaveChangesAsync(token);
                return Ok(customer);
            }, ct);
        }

        /// <summary>Without <c>page</c> the latest 200 invoices come back as before; with <c>page</c> (and optional <c>pageSize</c>, max 200) the response is paged.</summary>
        [HttpGet("invoices")]
        public async Task<IActionResult> GetInvoices([FromQuery] int? page, [FromQuery] int pageSize = 50)
        {
            var q = _db.ArInvoices.Include(i => i.Lines).Include(i => i.Customer).Where(i => i.CompanyId == CompanyId).OrderByDescending(i => i.InvoiceDate).ThenBy(i => i.Id);
            return page == null ? Ok(await q.Take(200).ToListAsync()) : Ok(await q.ToPagedAsync(page, pageSize));
        }

        [HttpGet("invoices/{id:guid}/settlement-components")]
        public async Task<IActionResult> GetSettlementComponents(Guid id, CancellationToken ct)
        {
            var invoice = await _db.ArInvoices.Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.CompanyId == CompanyId && x.Id == id, ct);
            if (invoice == null) return NotFound(new { error = "Invoice not found." });

            var taxes = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == CompanyId &&
                x.InvoiceKind == "AR" && x.InvoiceId == id && x.TaxType == TaxType.VAT).ToListAsync(ct);
            var prior = await _db.SettlementComponentAllocations.Where(x => x.CompanyId == CompanyId &&
                x.SettlementKind == "AR" && x.InvoiceId == id).ToListAsync(ct);

            return Ok(new
            {
                invoiceId = id,
                invoice.VatAmount,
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
        public async Task<IActionResult> CreateInvoice(CreateArInvoiceRequest req)
        {
            try
            {
                var invoice = await _ar.CreateInvoiceAsync(CompanyId, req.CustomerId, req.InvoiceDate, req.Currency,
                    req.ExchangeRate, req.Lines, req.VatControlAccountId, req.GrantId, fundCentreId: req.FundCentreId);
                return Ok(invoice);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Posts the invoice to the GL. If the customer is linked to another group company,
        /// automatically creates the mirror AP invoice there (PRD Module 2); the response's interCompany.status is
        /// NotApplicable, Completed or Failed (a Failed mirror is queued as an exception and can be retried). If FiscaliseWithFdms is
        /// set, also queues real ECDSA signing + QR generation for ZIMRA fiscalisation (Module 9) --
        /// see FdmsService for exactly what's real vs. placeholder in that step.</summary>
        [HttpPost("invoices/{id}/post")]
        [HasPermission(Permissions.ArInvoicesPost)]
        public async Task<IActionResult> PostInvoice(Guid id, PostArInvoiceRequest req)
        {
            try
            {
                // Credit control (spec 17): the sale may not take the customer over their limit unless an approved override covers it.
                var draft = await _db.ArInvoices.FirstOrDefaultAsync(i => i.Id == id && i.CompanyId == CompanyId);
                if (draft != null && draft.Status == InvoiceStatus.Draft)
                    await _credit.EnsureWithinCreditLimitAsync(CompanyId, draft.CustomerId, draft.Total * draft.ExchangeRate);

                var invoice = await _ar.PostInvoiceAsync(CompanyId, id, req.ArControlAccountId, req.VatOutputAccountId);

                // A failed inter-company mirror is NEVER swallowed: the local invoice stays posted, an exception item
                // is raised for follow-up/retry (Controls > Exceptions), and the response says so explicitly.
                var interCompany = await _interCompany.TryMirrorAsync(CompanyId, invoice.Id, UserId);

                if (req.FiscaliseWithFdms)
                    await _fdms.FiscaliseInvoiceAsync(CompanyId, invoice.Id);

                return Ok(new { invoice, interCompany });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("invoices/{id}/reverse")]
        [HasPermission(Permissions.GlJournalsReverse)]
        public async Task<IActionResult> ReverseInvoice(Guid id, ReverseArInvoiceRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _ar.ReverseInvoiceAsync(CompanyId, id, req.ReversalDate, req.Reason, UserId, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
            catch (DbUpdateException) { return Conflict(new { error = "AR invoice reversal conflicted with a receipt, credit note or ledger change. Refresh and retry." }); }
        }

        [HttpPost("receipts")]
        public async Task<IActionResult> CreateReceipt(ArReceiptRequest req)
        {
            try
            {
                var receipt = await _ar.ReceiveAndAllocateAsync(CompanyId, req.CustomerId, req.ReceiptDate, req.Currency,
                    req.Amount, req.Method, req.Reference, req.BankGlAccountId, req.ArControlAccountId, req.Allocations,
                    componentAllocations: req.ComponentAllocations?.Select(x => new SettlementComponentInput(
                        x.InvoiceId, x.InvoiceLineId, x.TaxComponentId, x.AmountApplied)).ToArray());
                return Ok(receipt);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("receipts")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetReceipts([FromQuery] int? year, CancellationToken ct)
        {
            var query = _db.ArReceipts.Where(x => x.CompanyId == CompanyId);
            if (year.HasValue) query = query.Where(x => x.ReceiptDate.Year == year.Value);
            return Ok(await query.OrderByDescending(x => x.ReceiptDate).Take(500).ToListAsync(ct));
        }

        [HttpGet("credit-notes")]
        [HasPermission(Permissions.ArRead)]
        public async Task<IActionResult> GetCreditNotes(CancellationToken ct) =>
            Ok(await _db.ArCreditNotes.Where(x => x.CompanyId == CompanyId)
                .OrderByDescending(x => x.CreatedAt).Take(200).ToListAsync(ct));

        [HttpGet("credit-notes/{id:guid}/lines")]
        [HasPermission(Permissions.ArRead)]
        public async Task<IActionResult> GetCreditNoteLines(Guid id, CancellationToken ct)
        {
            if (!await _db.ArCreditNotes.AnyAsync(x => x.Id == id && x.CompanyId == CompanyId, ct))
                return NotFound(new { error = "Credit note not found." });
            return Ok(await _db.ArCreditNoteLines.Where(x => x.CompanyId == CompanyId && x.ArCreditNoteId == id)
                .OrderBy(x => x.ArInvoiceLineId).ToListAsync(ct));
        }

        [HttpPost("credit-notes/from-customer-return")]
        public async Task<IActionResult> CreateReturnCreditNote(CreateReturnCreditNoteRequest req, CancellationToken ct)
        {
            try
            {
                var note = await _credit.CreateCreditNoteFromReturnAsync(CompanyId, req.CustomerReturnId,
                    req.Lines, req.ArControlAccountId, req.VatOutputAccountId, req.Reason, UserId, ct);
                var lines = await _db.ArCreditNoteLines.Where(x => x.CompanyId == CompanyId && x.ArCreditNoteId == note.Id)
                    .OrderBy(x => x.ArInvoiceLineId).ToListAsync(ct);
                return Ok(new { creditNote = note, lines });
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
            catch (DbUpdateException) { return Conflict(new { error = "Credit note source or invoice settlement changed concurrently. Refresh and retry." }); }
        }

        [HttpPost("credit-notes/{id:guid}/approve")]
        [HasPermission(Permissions.ControlsApprove)]
        public async Task<IActionResult> ApproveCreditNote(Guid id, CancellationToken ct)
        {
            try
            {
                var note = await _credit.ApproveCreditNoteAsync(CompanyId, id, UserId, ct);
                var lines = await _db.ArCreditNoteLines.Where(x => x.CompanyId == CompanyId && x.ArCreditNoteId == note.Id)
                    .OrderBy(x => x.ArInvoiceLineId).ToListAsync(ct);
                return Ok(new { creditNote = note, lines });
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
            catch (DbUpdateException) { return Conflict(new { error = "Credit note approval state or invoice settlement changed concurrently. Refresh and retry." }); }
        }

        [HttpPost("credit-notes/{id:guid}/post")]
        [HasPermission(Permissions.ArInvoicesPost)]
        public async Task<IActionResult> PostCreditNote(Guid id, CancellationToken ct)
        {
            try
            {
                var note = await _credit.PostCreditNoteAsync(CompanyId, id, UserId, ct);
                var lines = await _db.ArCreditNoteLines.Where(x => x.CompanyId == CompanyId && x.ArCreditNoteId == note.Id)
                    .OrderBy(x => x.ArInvoiceLineId).ToListAsync(ct);
                return Ok(new { creditNote = note, lines });
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
            catch (DbUpdateException) { return Conflict(new { error = "Credit note posting conflicted with a source or invoice settlement change. Refresh and retry." }); }
        }

        [HttpGet("ageing")]
        public async Task<IActionResult> GetAgeing([FromQuery] DateTime? asOf)
        {
            var result = await _ar.GetAgeingAsync(CompanyId, asOf ?? DateTime.UtcNow);
            return Ok(result.Select(r => new { r.CustomerId, r.CustomerName, r.Current, r.Days30, r.Days60, r.Days90Plus, r.Total }));
        }
    }
}
