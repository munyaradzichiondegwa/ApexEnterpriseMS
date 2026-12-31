using ApexERP.API.Authorization;
using ApexERP.API.Common;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record CreateGlAccountRequest(string Code, string Name, GlAccountType Type, string? SubType, Guid? ParentId, string? Currency, bool IsBankAccount, bool IsControlAccount, bool IsMonetary = false, CashFlowCategory CashFlowCategory = CashFlowCategory.NotApplicable);
    public record SetAccountMonetaryRequest(bool IsMonetary);
    public record SetAccountCashFlowCategoryRequest(CashFlowCategory CashFlowCategory);
    public record SetAccountActiveRequest(bool IsActive);
    public record SetPostingRulesRequest(bool IsPostable, string? AllowedSources);
    public record CreateJournalLineRequest(Guid GlAccountId, decimal Debit, decimal Credit, string Currency, decimal ExchangeRate, Guid? CostCentreId, string? Narrative,
        Guid? FundCentreId = null, Guid? GrantId = null);
    public record CreateJournalRequest(DateTime EntryDate, string? Description, string? Reference, List<CreateJournalLineRequest> Lines);
    public record JournalCommentRequest(string? Comment);
    public record JournalReasonRequest(string? Reason);
    public record RetainedEarningsAccountRequest(Guid AccountId);
    public record FiscalYearDateRequest(DateTime AsOfDate);
    public record FiscalYearCloseRequest(DateTime FiscalYearEnd);

    [Route("api/v1/gl")]
    public class GlController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;
        private readonly PeriodCloseService _close;
        private readonly GovernanceService _gov;
        private readonly AuditService _audit;
        private readonly FiscalYearCloseService _fiscalYearClose;

        public GlController(ApexErpDbContext db, GlPostingService gl, PeriodCloseService close,
            GovernanceService gov, AuditService audit, FiscalYearCloseService fiscalYearClose)
        {
            _db = db;
            _gl = gl;
            _close = close;
            _gov = gov;
            _audit = audit;
            _fiscalYearClose = fiscalYearClose;
        }

        // ---------------------------------------------------------------------------------------------
        // Chart of accounts
        // ---------------------------------------------------------------------------------------------

        [HttpGet("accounts")]
        [HasPermission(Permissions.GlAccountsRead)]
        public async Task<IActionResult> GetAccounts() =>
            Ok(await _db.GlAccounts.Where(a => a.CompanyId == CompanyId).OrderBy(a => a.Code).ToListAsync());

        [HttpPost("accounts")]
        [HasPermission(Permissions.GlAccountsManage)]
        public async Task<IActionResult> CreateAccount(CreateGlAccountRequest req, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(req.Code) || string.IsNullOrWhiteSpace(req.Name))
                return BadRequest(new { error = "An account code and name are required." });
            if (!Enum.IsDefined(typeof(GlAccountType), req.Type))
                return BadRequest(new { error = "Select a valid chart-of-accounts type." });
            if (req.IsBankAccount && req.Type != GlAccountType.Asset)
                return BadRequest(new { error = "A bank-designated GL account must be an Asset account." });
            if (!Enum.IsDefined(typeof(CashFlowCategory), req.CashFlowCategory))
                return BadRequest(new { error = "Select a valid cash-flow classification." });
            if (req.IsBankAccount && req.CashFlowCategory is not (CashFlowCategory.NotApplicable or CashFlowCategory.CashAndCashEquivalents))
                return BadRequest(new { error = "Bank accounts must be classified as cash and cash equivalents." });
            if (req.CashFlowCategory == CashFlowCategory.CashAndCashEquivalents && req.Type != GlAccountType.Asset)
                return BadRequest(new { error = "Cash and cash-equivalent accounts must be assets." });
            if (req.CashFlowCategory == CashFlowCategory.InterestPaid && req.Type != GlAccountType.Expense)
                return BadRequest(new { error = "Interest paid must be mapped to an expense account." });
            if (req.CashFlowCategory == CashFlowCategory.InterestReceived && req.Type != GlAccountType.Income)
                return BadRequest(new { error = "Interest received must be mapped to an income account." });
            if (req.CashFlowCategory == CashFlowCategory.DividendsReceived && req.Type != GlAccountType.Income)
                return BadRequest(new { error = "Dividends received must be mapped to an income account." });
            if (req.CashFlowCategory == CashFlowCategory.DividendsPaid && req.Type is not (GlAccountType.Equity or GlAccountType.Expense))
                return BadRequest(new { error = "Dividends paid must be mapped to an equity or expense account." });
            if (req.CashFlowCategory == CashFlowCategory.CapitalisedInterestPaid && req.Type != GlAccountType.Liability)
                return BadRequest(new { error = "Capitalised interest paid must be mapped to a dedicated liability account." });

            var code = req.Code.Trim();
            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync($"gl-account-code:{CompanyId:N}:{code.ToUpperInvariant()}", token);
                var companyCurrency = await _db.Companies.Where(x => x.Id == CompanyId)
                    .Select(x => x.FunctionalCurrency).SingleOrDefaultAsync(token);
                var currency = JournalValidator.NormaliseCurrency(
                    string.IsNullOrWhiteSpace(req.Currency) ? companyCurrency : req.Currency);
                if (currency == null)
                    return BadRequest(new { error = "Account currency must be a valid three-letter company-functional or explicitly selected currency code." });

                if (await _db.GlAccounts.AnyAsync(a => a.CompanyId == CompanyId && a.Code == code, token))
                    return Conflict(new { error = $"Account code {code} already exists." });
                if (req.ParentId.HasValue)
                {
                    var parent = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                        a.Id == req.ParentId.Value && a.CompanyId == CompanyId, token);
                    if (parent == null) return BadRequest(new { error = "The parent account must belong to the selected company." });
                    if (parent.Type != req.Type) return BadRequest(new { error = "A child account must use the same account type as its parent." });
                    if (!parent.IsActive || parent.IsPostable) return BadRequest(new { error = "A child account must be grouped beneath an active, non-postable header account." });
                }

                var account = new GlAccount
                {
                    CompanyId = CompanyId, Code = code, Name = req.Name.Trim(), Type = req.Type,
                    SubType = req.SubType, ParentId = req.ParentId, Currency = currency,
                    IsBankAccount = req.IsBankAccount, IsControlAccount = req.IsControlAccount,
                    IsMonetary = req.IsMonetary,
                    CashFlowCategory = req.IsBankAccount ? CashFlowCategory.CashAndCashEquivalents : req.CashFlowCategory
                };
                _db.GlAccounts.Add(account);
                await _db.SaveChangesAsync(token);
                return CreatedAtAction(nameof(GetAccounts), new { id = account.Id }, account);
            }, ct);
        }

        /// <summary>Deactivate (or reactivate) an account. A deactivated account accepts no NEW postings, but its
        /// historical activity still appears in the trial balance and statements.</summary>
        [HttpPut("accounts/{id}/cash-flow-category")]
        [HasPermission(Permissions.GlAccountsManage)]
        public async Task<IActionResult> SetAccountCashFlowCategory(Guid id, SetAccountCashFlowCategoryRequest req, CancellationToken ct)
        {
            if (!Enum.IsDefined(typeof(CashFlowCategory), req.CashFlowCategory))
                return BadRequest(new { error = "Select a valid cash-flow classification." });

            try
            {
                return await _db.InTransactionAsync<IActionResult>(async token =>
                {
                    await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                    await _db.AcquireTransactionLockAsync($"gl-account-settings:{CompanyId:N}:{id:N}", token);
                    var account = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                        a.Id == id && a.CompanyId == CompanyId, token);
                    if (account == null) return NotFound();

                    var category = account.IsBankAccount
                        ? CashFlowCategory.CashAndCashEquivalents : req.CashFlowCategory;
                    if (category == CashFlowCategory.CashAndCashEquivalents && account.Type != GlAccountType.Asset)
                        return BadRequest(new { error = "Cash and cash-equivalent accounts must be assets." });
                    if (category == CashFlowCategory.InterestPaid && account.Type != GlAccountType.Expense)
                        return BadRequest(new { error = "Interest paid must be mapped to an expense account." });
                    if (category == CashFlowCategory.InterestReceived && account.Type != GlAccountType.Income)
                        return BadRequest(new { error = "Interest received must be mapped to an income account." });
                    if (category == CashFlowCategory.DividendsReceived && account.Type != GlAccountType.Income)
                        return BadRequest(new { error = "Dividends received must be mapped to an income account." });
                    if (category == CashFlowCategory.DividendsPaid && account.Type is not (GlAccountType.Equity or GlAccountType.Expense))
                        return BadRequest(new { error = "Dividends paid must be mapped to an equity or expense account." });
                    if (category == CashFlowCategory.CapitalisedInterestPaid && account.Type != GlAccountType.Liability)
                        return BadRequest(new { error = "Capitalised interest paid must be mapped to a dedicated liability account." });

                    var hasPostedHistory = await (from line in _db.JournalLines
                        join entry in _db.JournalEntries on line.JournalEntryId equals entry.Id
                        where line.GlAccountId == id && entry.CompanyId == CompanyId &&
                            (entry.Status == JournalStatus.Posted || entry.Status == JournalStatus.Reversed)
                        select line.Id).AnyAsync(token);
                    if (hasPostedHistory)
                        return Conflict(new { error = "Cash-flow classification is immutable after posted activity; this endpoint cannot overwrite historical classification." });

                    var before = account.CashFlowCategory;
                    account.CashFlowCategory = category;
                    _audit.Record(CompanyId, UserId, "GlAccount.CashFlowCategoryChanged", "GlAccount",
                        nameof(GlAccount), account.Id,
                        new { CashFlowCategory = before }, new { CashFlowCategory = category });
                    await _db.SaveChangesAsync(token);
                    return Ok(account);
                }, ct);
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        [HttpPut("accounts/{id}/monetary")]
        [HasPermission(Permissions.GlAccountsManage)]
        public async Task<IActionResult> SetAccountMonetary(Guid id, SetAccountMonetaryRequest req, CancellationToken ct)
        {
            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync($"gl-account-settings:{CompanyId:N}:{id:N}", token);
                var account = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                    a.Id == id && a.CompanyId == CompanyId, token);
                if (account == null) return NotFound();
                if (req.IsMonetary && account.Type is not (GlAccountType.Asset or GlAccountType.Liability))
                    return BadRequest(new { error = "Only balance-sheet asset or liability accounts can be classified as monetary items." });
                if (account.IsMonetary == req.IsMonetary) return Ok(account);

                var hasPostedHistory = await (from line in _db.JournalLines
                    join entry in _db.JournalEntries on line.JournalEntryId equals entry.Id
                    where line.GlAccountId == id && entry.CompanyId == CompanyId &&
                        (entry.Status == JournalStatus.Posted || entry.Status == JournalStatus.Reversed)
                    select line.Id).AnyAsync(token);
                if (hasPostedHistory)
                    return Conflict(new { error = "Monetary-item classification is immutable after posted activity; this endpoint cannot overwrite historical IAS 21 FX treatment." });

                var before = account.IsMonetary;
                account.IsMonetary = req.IsMonetary;
                _audit.Record(CompanyId, UserId, "GlAccount.MonetaryClassificationChanged", "GlAccount",
                    nameof(GlAccount), account.Id,
                    new { IsMonetary = before }, new { IsMonetary = account.IsMonetary });
                await _db.SaveChangesAsync(token);
                return Ok(account);
            }, ct);
        }

        [HttpPut("accounts/{id}/active")]
        [HasPermission(Permissions.GlAccountsManage)]
        public async Task<IActionResult> SetAccountActive(Guid id, SetAccountActiveRequest req, CancellationToken ct)
        {
            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync($"gl-account-settings:{CompanyId:N}:{id:N}", token);
                var account = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                    a.Id == id && a.CompanyId == CompanyId, token);
                if (account == null) return NotFound();
                if (!req.IsActive && await _db.CompanySettings.AnyAsync(s =>
                    s.CompanyId == CompanyId && s.Key == FiscalYearCloseService.RetainedEarningsAccountSetting &&
                    s.Value == id.ToString(), token))
                    return BadRequest(new { error = "The configured retained-earnings account cannot be deactivated until a different active Equity account is configured." });
                if (!req.IsActive && await _db.GlAccounts.AnyAsync(a =>
                    a.CompanyId == CompanyId && a.ParentId == id && a.IsActive, token))
                    return BadRequest(new { error = "An account with active child accounts cannot be deactivated. Reassign or deactivate its children first." });
                if (account.IsActive == req.IsActive) return Ok(account);

                var before = account.IsActive;
                account.IsActive = req.IsActive;
                _audit.Record(CompanyId, UserId, "GlAccount.ActiveStatusChanged", "GlAccount",
                    nameof(GlAccount), account.Id,
                    new { IsActive = before }, new { IsActive = account.IsActive });
                await _db.SaveChangesAsync(token);
                return Ok(account);
            }, ct);
        }

        // ---------------------------------------------------------------------------------------------
        // Dimensions
        // ---------------------------------------------------------------------------------------------

        [HttpGet("cost-centres")]
        public async Task<IActionResult> GetCostCentres() =>
            Ok(await _db.CostCentres.Where(c => c.CompanyId == CompanyId).ToListAsync());

        [HttpPost("cost-centres")]
        [HasPermission(Permissions.GlStructureManage)]
        public async Task<IActionResult> CreateCostCentre([FromBody] CostCentre req)
        {
            req.Id = Guid.NewGuid();            // never accept a client-supplied key
            req.CompanyId = CompanyId;
            _db.CostCentres.Add(req);
            await _db.SaveChangesAsync();
            return Ok(req);
        }

        /// <summary>IFRS 8 operating segments -- assign a cost centre's SegmentId to roll its
        /// transactions into segment reporting (see Notes to the Financial Statements).</summary>
        [HttpGet("segments")]
        public async Task<IActionResult> GetSegments() => Ok(await _db.Segments.Where(s => s.CompanyId == CompanyId).ToListAsync());

        [HttpPost("segments")]
        [HasPermission(Permissions.GlStructureManage)]
        public async Task<IActionResult> CreateSegment([FromBody] Segment req)
        {
            req.Id = Guid.NewGuid();
            req.CompanyId = CompanyId;
            _db.Segments.Add(req);
            await _db.SaveChangesAsync();
            return Ok(req);
        }

        // ---------------------------------------------------------------------------------------------
        // Accounting periods
        // ---------------------------------------------------------------------------------------------

        [HttpGet("periods")]
        public async Task<IActionResult> GetPeriods() =>
            Ok(await _db.AccountingPeriods.Where(p => p.CompanyId == CompanyId).OrderByDescending(p => p.Year).ThenBy(p => p.PeriodNo).ToListAsync());

        [HttpGet("fiscal-year/retained-earnings-account")]
        [HasPermission(Permissions.GlAccountsRead)]
        public async Task<IActionResult> GetRetainedEarningsAccount() =>
            Ok(await _fiscalYearClose.GetRetainedEarningsAccountAsync(CompanyId));

        [HttpPut("fiscal-year/retained-earnings-account")]
        [HasPermission(Permissions.GlAccountsManage)]
        public Task<IActionResult> ConfigureRetainedEarningsAccount(RetainedEarningsAccountRequest req) =>
            Run(async () => Ok(await _fiscalYearClose.ConfigureRetainedEarningsAccountAsync(CompanyId, UserId, req.AccountId)));

        /// <summary>Creates missing monthly period rows for the company fiscal year; it does not close or lock any period.</summary>
        [HttpPost("fiscal-year/periods/ensure")]
        [HasPermission(Permissions.AccountingPeriodClose)]
        public Task<IActionResult> EnsureFiscalYearPeriods(FiscalYearDateRequest req) =>
            Run(async () => Ok(await _fiscalYearClose.EnsureFiscalYearPeriodsAsync(CompanyId, UserId, req.AsOfDate)));

        /// <summary>Posts the configured retained-earnings transfer into the final open month. The final month is closed separately.</summary>
        [HttpPost("fiscal-year/close")]
        [HasPermission(Permissions.AccountingPeriodClose)]
        public Task<IActionResult> CloseFiscalYear(FiscalYearCloseRequest req) =>
            Run(async () => Ok(await _fiscalYearClose.CloseFiscalYearAsync(CompanyId, UserId, req.FiscalYearEnd)));

        [HttpGet("fiscal-year/opening-balances")]
        [HasPermission(Permissions.GlAccountsRead)]
        public Task<IActionResult> GetFiscalYearOpeningBalances([FromQuery] DateTime asOfDate) =>
            Run(async () => Ok(await _fiscalYearClose.GetOpeningBalanceContinuityAsync(CompanyId, asOfDate)));

        /// <summary>Closes a period. Refused while the period still holds unposted (draft / submitted / approved)
        /// journals; serialised against posting so nothing can slip in while it closes.</summary>
        [HttpPost("periods/{id}/close")]
        [HasPermission(Permissions.AccountingPeriodClose)]
        public Task<IActionResult> ClosePeriod(Guid id) =>
            Run(async () =>
            {
                // Once a close checklist exists (or the company requires one) every task must be done or waived with a reason.
                await _close.AssertReadyAsync(CompanyId, id);
                return Ok(await _gl.ClosePeriodAsync(CompanyId, id, UserId));
            });

        /// <summary>Finalises a closed period so it cannot be reopened; a reason is mandatory and audited.</summary>
        [HttpPost("periods/{id}/lock")]
        [HasPermission(Permissions.AccountingPeriodClose)]
        public Task<IActionResult> LockPeriod(Guid id, JournalReasonRequest req) =>
            Run(async () =>
            {
                await _close.AssertReadyAsync(CompanyId, id);
                return Ok(await _gl.LockPeriodAsync(CompanyId, id, UserId, req.Reason ?? string.Empty));
            });

        /// <summary>Controlled re-opening of a closed period. A reason is mandatory and is audited.</summary>
        [HttpPost("periods/{id}/reopen")]
        [HasPermission(Permissions.AccountingPeriodReopen)]
        public Task<IActionResult> ReopenPeriod(Guid id, JournalReasonRequest req) =>
            Run(async () => Ok(await _gl.ReopenPeriodAsync(CompanyId, id, UserId, req.Reason ?? string.Empty)));

        // ---------------------------------------------------------------------------------------------
        // Journals
        // ---------------------------------------------------------------------------------------------

        [HttpGet("journal-entries")]
        [HasPermission(Permissions.GlJournalsRead)]
        public async Task<IActionResult> GetJournalEntries([FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] JournalStatus? status,
            [FromQuery] int? page = null, [FromQuery] int pageSize = 50)
        {
            var q = _db.JournalEntries.Include(j => j.Lines).Where(j => j.CompanyId == CompanyId);
            if (from.HasValue) q = q.Where(j => j.EntryDate >= from.Value);
            if (to.HasValue) q = q.Where(j => j.EntryDate <= to.Value);
            if (status.HasValue) q = q.Where(j => j.Status == status.Value);
            var ordered = q.OrderByDescending(j => j.EntryDate).ThenBy(j => j.EntryNo);
            return page == null ? Ok(await ordered.Take(200).ToListAsync()) : Ok(await ordered.ToPagedAsync(page, pageSize));
        }

        [HttpGet("journal-entries/{id}")]
        [HasPermission(Permissions.GlJournalsRead)]
        public async Task<IActionResult> GetJournalEntry(Guid id)
        {
            var entry = await _db.JournalEntries.Include(j => j.Lines).FirstOrDefaultAsync(j => j.Id == id && j.CompanyId == CompanyId);
            return entry == null ? NotFound() : Ok(entry);
        }

        /// <summary>Who did what to this journal and when (immutable audit trail), oldest first.</summary>
        [HttpGet("journal-entries/{id}/history")]
        [HasPermission(Permissions.GlJournalsRead)]
        public async Task<IActionResult> GetJournalHistory(Guid id) =>
            Ok(await _gl.GetJournalHistoryAsync(CompanyId, id));

        /// <summary>
        /// Creates a manual journal as a DRAFT. Nothing reaches the ledger until it has been submitted, approved by
        /// someone other than its preparer, and posted (Draft -> Submitted -> Approved -> Posted). Balance, exchange
        /// rate, currency and period are validated now so mistakes are caught early.
        /// </summary>
        [HttpPost("journal-entries")]
        [HasPermission(Permissions.GlJournalsCreate)]
        public Task<IActionResult> CreateJournalEntry(CreateJournalRequest req) =>
            Run(async () =>
            {
                var lines = (req.Lines ?? new()).Select(l => new GlLineRequest(l.GlAccountId, l.Debit, l.Credit, l.Currency,
                    l.ExchangeRate, l.CostCentreId, l.Narrative, l.FundCentreId, l.GrantId));
                var draft = await _gl.CreateDraftAsync(CompanyId, UserId, req.EntryDate, req.Description, req.Reference, lines);
                return Ok(draft);
            });

        [HttpPost("journal-entries/{id}/submit")]
        [HasPermission(Permissions.GlJournalsCreate)]
        public Task<IActionResult> SubmitJournalEntry(Guid id) =>
            Run(async () => Ok(await _gl.SubmitAsync(CompanyId, UserId, id)));

        [HttpPost("journal-entries/{id}/approve")]
        [HasPermission(Permissions.GlJournalsApprove)]
        public Task<IActionResult> ApproveJournalEntry(Guid id, JournalCommentRequest? req) =>
            Run(async () =>
            {
                // Delegation of authority (spec 8): the approver's role (or a delegation to them) must cover the journal's value.
                var entry = await _db.JournalEntries.Include(j => j.Lines).FirstOrDefaultAsync(j => j.Id == id && j.CompanyId == CompanyId);
                if (entry != null)
                {
                    var decision = await _gov.CheckApprovalAuthorityAsync(CompanyId, UserId, "JournalEntry", entry.Lines.Sum(l => l.BaseDebit), entry.CreatedBy);
                    if (!decision.Allowed) return StatusCode(StatusCodes.Status403Forbidden, new { error = decision.Reason });
                }
                return Ok(await _gl.ApproveAsync(CompanyId, UserId, id, req?.Comment));
            });

        /// <summary>Sets whether an account accepts postings and which kinds of transaction may post to it (spec GL-002). Body: IsPostable, AllowedSources e.g. "AR,Manual" (empty = all).</summary>
        [HttpPut("accounts/{id}/posting-rules")]
        [HasPermission(Permissions.GlAccountsManage)]
        public Task<IActionResult> SetPostingRules(Guid id, SetPostingRulesRequest req) =>
            Run(async () =>
            {
                var account = await _db.GlAccounts.FirstOrDefaultAsync(a => a.Id == id && a.CompanyId == CompanyId);
                if (account == null) return NotFound();
                if (!req.IsPostable && await _db.CompanySettings.AnyAsync(s => s.CompanyId == CompanyId && s.Key == FiscalYearCloseService.RetainedEarningsAccountSetting && s.Value == id.ToString()))
                    return BadRequest(new { error = "The configured retained-earnings account must remain postable." });
                if (req.IsPostable && await _db.GlAccounts.AnyAsync(a => a.CompanyId == CompanyId && a.ParentId == id))
                    return BadRequest(new { error = "A chart-of-accounts header with child accounts cannot accept direct postings. Move or remove its children first." });
                var sources = (req.AllowedSources ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                var bad = sources.Where(x => !Enum.TryParse<JournalSource>(x, true, out _)).ToList();
                if (bad.Count > 0) return BadRequest(new { error = "Unknown source(s): " + string.Join(", ", bad) + ". Valid: " + string.Join(", ", Enum.GetNames<JournalSource>()) });
                account.IsPostable = req.IsPostable;
                account.AllowedSourcesCsv = sources.Count == 0 ? null : string.Join(",", sources.Select(x => Enum.Parse<JournalSource>(x, true).ToString()));
                await _db.SaveChangesAsync();
                return Ok(account);
            });

    public record SetExchangeRateRequest(string FromCurrency, string ToCurrency, DateTime RateDate,
        decimal Rate, bool IsManualOverride = false, string RateSource = "Manual entry",
        string? SourceReference = null);

        [HttpGet("fx-rates")]
        [HasPermission(Permissions.GlAccountsRead)]
        public async Task<IActionResult> GetExchangeRates([FromQuery] string? fromCurrency = null,
            [FromQuery] string? toCurrency = null, [FromQuery] DateTime? fromDate = null,
            [FromQuery] DateTime? toDate = null)
        {
            var query = _db.ExchangeRates.Where(r => r.CompanyId == CompanyId);
            if (!string.IsNullOrWhiteSpace(fromCurrency))
                query = query.Where(r => r.FromCurrency == fromCurrency.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(toCurrency))
                query = query.Where(r => r.ToCurrency == toCurrency.Trim().ToUpperInvariant());
            if (fromDate.HasValue)
            {
                var fromUtc = DateTime.SpecifyKind(fromDate.Value.Date, DateTimeKind.Utc);
                query = query.Where(r => r.RateDate >= fromUtc);
            }
            if (toDate.HasValue)
            {
                var toUtcExclusive = DateTime.SpecifyKind(toDate.Value.Date.AddDays(1), DateTimeKind.Utc);
                query = query.Where(r => r.RateDate < toUtcExclusive);
            }
            return Ok(await query.OrderByDescending(r => r.RateDate)
                .ThenBy(r => r.FromCurrency).ThenBy(r => r.ToCurrency).ToListAsync());
        }

        [HttpPost("fx-rates")]
        [HasPermission(Permissions.GlAccountsManage)]
        public Task<IActionResult> SetExchangeRate([FromBody] SetExchangeRateRequest request) =>
            Run(async () =>
            {
                if (string.IsNullOrWhiteSpace(request.FromCurrency) || string.IsNullOrWhiteSpace(request.ToCurrency) ||
                    request.RateDate == default || request.Rate <= 0m || string.IsNullOrWhiteSpace(request.RateSource) ||
                    request.RateSource.Trim().Length > 100 || (request.SourceReference?.Trim().Length ?? 0) > 500)
                    return BadRequest(new { error = "Currency codes, a rate date, a positive exchange rate, a rate source (max 100 characters) and a source reference (max 500 characters) are required." });
                var from = request.FromCurrency.Trim().ToUpperInvariant();
                var to = request.ToCurrency.Trim().ToUpperInvariant();
                if (from.Length != 3 || to.Length != 3 || from == to)
                    return BadRequest(new { error = "Provide two different three-letter currency codes." });
                var rateDate = DateTime.SpecifyKind(request.RateDate.Date, DateTimeKind.Utc);
                await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"fx-rate:{CompanyId:N}:{from}:{to}:{rateDate:yyyyMMdd}", token);
                    var existing = await _db.ExchangeRates.FirstOrDefaultAsync(r => r.CompanyId == CompanyId &&
                        r.FromCurrency == from && r.ToCurrency == to && r.RateDate == rateDate, token);
                    var before = existing == null ? null : new { existing.FromCurrency, existing.ToCurrency,
                        existing.RateDate, existing.Rate, existing.IsManualOverride,
                        existing.RateSource, existing.SourceReference, existing.ApprovedBy, existing.ApprovedAt };
                    if (existing == null)
                    {
                        existing = new ExchangeRate { CompanyId = CompanyId, FromCurrency = from,
                            ToCurrency = to, RateDate = rateDate, Rate = request.Rate,
                            IsManualOverride = request.IsManualOverride,
                            RateSource = request.RateSource.Trim(),
                            SourceReference = string.IsNullOrWhiteSpace(request.SourceReference) ? null : request.SourceReference.Trim(),
                            CreatedBy = UserId };
                        _db.ExchangeRates.Add(existing);
                    }
                    else
                    {
                        existing.Rate = request.Rate;
                        existing.IsManualOverride = request.IsManualOverride;
                        existing.RateSource = request.RateSource.Trim();
                        existing.SourceReference = string.IsNullOrWhiteSpace(request.SourceReference) ? null : request.SourceReference.Trim();
                        existing.CreatedBy = UserId;
                        existing.UpdatedBy = UserId;
                        existing.ApprovedBy = null;
                        existing.ApprovedAt = null;
                    }
                    _audit.Record(CompanyId, UserId, "FxRate.Upserted", "GL", nameof(ExchangeRate), existing.Id,
                        before, new { existing.FromCurrency, existing.ToCurrency, existing.RateDate,
                            existing.Rate, existing.IsManualOverride, existing.RateSource, existing.SourceReference,
                            existing.ApprovedBy, existing.ApprovedAt });
                    await _db.SaveChangesAsync(token);
                });
                return Ok(await _db.ExchangeRates.FirstAsync(r => r.CompanyId == CompanyId &&
                    r.FromCurrency == from && r.ToCurrency == to && r.RateDate == rateDate));
            });

        [HttpPost("fx-rates/{id}/approve")]
        [HasPermission(Permissions.GlAccountsManage)]
        public Task<IActionResult> ApproveExchangeRate(Guid id) =>
            Run(async () =>
            {
                var rate = await _db.ExchangeRates.AsNoTracking().FirstOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId);
                if (rate == null) return NotFound(new { error = "Exchange rate not found." });
                if (string.IsNullOrWhiteSpace(rate.RateSource) ||
                    string.Equals(rate.RateSource.Trim(), "Unspecified", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(rate.SourceReference))
                    return BadRequest(new { error = "An exchange rate requires a named source and source-document reference before approval." });
                if (!rate.CreatedBy.HasValue)
                    return BadRequest(new { error = "The exchange-rate preparer is not recorded; re-enter the rate before approval." });
                if (rate.CreatedBy == UserId)
                    return BadRequest(new { error = "The exchange-rate preparer cannot approve their own rate." });
                if (rate.ApprovedBy.HasValue || rate.ApprovedAt.HasValue)
                    return Conflict(new { error = "This exchange rate is already approved. Amend it to create a new approval cycle." });

                await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"fx-rate:{CompanyId:N}:{rate.FromCurrency}:{rate.ToCurrency}:{rate.RateDate:yyyyMMdd}", token);
                    var current = await _db.ExchangeRates.FirstOrDefaultAsync(x =>
                        x.Id == id && x.CompanyId == CompanyId, token)
                        ?? throw new InvalidOperationException("Exchange rate not found.");
                    if (current.Rate <= 0m || current.RateDate == default ||
                        current.FromCurrency.Trim().Length != 3 || current.ToCurrency.Trim().Length != 3 ||
                        string.Equals(current.FromCurrency, current.ToCurrency, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The exchange rate's amount, date or currency pair is invalid; re-enter the rate before approval.");
                    if (string.IsNullOrWhiteSpace(current.RateSource) ||
                        string.Equals(current.RateSource.Trim(), "Unspecified", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The exchange rate requires a named source before approval.");
                    if (string.IsNullOrWhiteSpace(current.SourceReference))
                        throw new InvalidOperationException("The exchange rate requires its source-document reference before approval.");
                    if (!current.CreatedBy.HasValue)
                        throw new InvalidOperationException("The exchange-rate preparer is not recorded; re-enter the rate before approval.");
                    if (current.CreatedBy == UserId)
                        throw new InvalidOperationException("The exchange-rate preparer cannot approve their own rate.");
                    if (current.ApprovedBy.HasValue || current.ApprovedAt.HasValue)
                        throw new InvalidOperationException("This exchange rate has already been approved.");
                    current.ApprovedBy = UserId;
                    current.ApprovedAt = DateTime.UtcNow;
                    current.UpdatedBy = UserId;
                    current.UpdatedAt = DateTime.UtcNow;
                    _audit.Record(CompanyId, UserId, "FxRate.Approved", "GL", nameof(ExchangeRate), current.Id,
                        new { ApprovedBy = (Guid?)null, ApprovedAt = (DateTime?)null },
                        new { current.ApprovedBy, current.ApprovedAt, current.Rate, current.RateSource, current.SourceReference });
                    await _db.SaveChangesAsync(token);
                });
                return Ok(await _db.ExchangeRates.FirstAsync(x => x.Id == id && x.CompanyId == CompanyId));
            });

        [HttpPost("journal-entries/{id}/reject")]
        [HasPermission(Permissions.GlJournalsApprove)]
        public Task<IActionResult> RejectJournalEntry(Guid id, JournalReasonRequest req) =>
            Run(async () => Ok(await _gl.RejectAsync(CompanyId, UserId, id, req.Reason ?? string.Empty)));

        /// <summary>Posts an approved journal to the ledger (atomic; allocates the final JE number).</summary>
        [HttpPost("journal-entries/{id}/post")]
        [HasPermission(Permissions.GlJournalsPost)]
        public Task<IActionResult> PostJournalEntry(Guid id) =>
            Run(async () => Ok(await _gl.PostApprovedAsync(CompanyId, UserId, id)));

        [HttpPost("journal-entries/{id}/cancel")]
        [HasPermission(Permissions.GlJournalsCreate)]
        public Task<IActionResult> CancelJournalEntry(Guid id, JournalReasonRequest? req) =>
            Run(async () => Ok(await _gl.CancelAsync(CompanyId, UserId, id, req?.Reason)));

        /// <summary>Reverses a posted journal with an equal-and-opposite entry (once only). Body: the reason as a JSON string.</summary>
        [HttpPost("journal-entries/{id}/reverse")]
        [HasPermission(Permissions.GlJournalsReverse)]
        public Task<IActionResult> ReverseJournalEntry(Guid id, [FromBody] string reason) =>
            Run(async () => Ok(await _gl.ReverseAsync(CompanyId, id, DateTime.UtcNow, reason, userId: UserId)));

        /// <summary>Business-rule violations come back as 400 with the message; the request transaction rolls back.</summary>
        private static async Task<IActionResult> Run(Func<Task<IActionResult>> action)
        {
            try
            {
                return await action();
            }
            catch (InvalidOperationException ex)
            {
                return new BadRequestObjectResult(new { error = ex.Message });
            }
        }
    }
}
