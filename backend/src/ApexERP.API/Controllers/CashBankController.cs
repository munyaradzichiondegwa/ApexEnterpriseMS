using ApexERP.Application.Services;
using ApexERP.Application.Security;
using ApexERP.API.Authorization;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record ImportBankLineRequest(DateTime TransactionDate, string Description, decimal Debit, decimal Credit, string? Reference);

    [Route("api/v1/cashbank")]
    public class CashBankController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;

        public CashBankController(ApexErpDbContext db, GlPostingService gl) => _db = db;

        [HttpGet("accounts")]
        [HasPermission(Permissions.CashBankRead)]
        public async Task<IActionResult> GetAccounts(CancellationToken ct)
        {
            var accounts = await _db.BankAccounts.AsNoTracking().Where(b => b.CompanyId == CompanyId)
                .OrderBy(b => b.Name).ToListAsync(ct);
            var balances = await (
                from bank in _db.BankAccounts.AsNoTracking()
                join account in _db.GlAccounts.AsNoTracking() on bank.GlAccountId equals account.Id
                join line in _db.JournalLines.AsNoTracking() on account.Id equals line.GlAccountId
                join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where bank.CompanyId == CompanyId && account.CompanyId == CompanyId &&
                    journal.CompanyId == CompanyId &&
                    line.Currency.ToUpper() == bank.Currency.ToUpper() &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                group line by bank.Id into movementGroup
                select new
                {
                    BankAccountId = movementGroup.Key,
                    Balance = movementGroup.Sum(line => line.Debit - line.Credit)
                }).ToDictionaryAsync(x => x.BankAccountId, x => x.Balance, ct);

            // CurrentBalance is a ledger-derived read model, not a separately maintained
            // mutable balance that can drift when AP, AR, dividend, petty-cash or asset
            // disposal workflows post or reverse their source journals.
            foreach (var account in accounts)
                account.CurrentBalance = balances.TryGetValue(account.Id, out var balance) ? balance : 0m;

            return Ok(accounts);
        }

        [HttpGet("eligible-gl-accounts")]
        [HasPermission(Permissions.CashBankWrite)]
        public async Task<IActionResult> GetEligibleBankGlAccounts(CancellationToken ct) =>
            Ok(await _db.GlAccounts.AsNoTracking().Where(a => a.CompanyId == CompanyId && a.IsActive &&
                    a.IsPostable && a.Type == GlAccountType.Asset && a.IsBankAccount &&
                    !_db.BankAccounts.Any(b => b.CompanyId == CompanyId && b.GlAccountId == a.Id))
                .OrderBy(a => a.Code)
                .Select(a => new { a.Id, a.Code, a.Name, a.Currency })
                .ToListAsync(ct));

        [HttpPost("accounts")]
        [HasPermission(Permissions.CashBankWrite)]
        public async Task<IActionResult> CreateAccount([FromBody] BankAccount b)
        {
            if (string.IsNullOrWhiteSpace(b.Name) || string.IsNullOrWhiteSpace(b.AccountNo) ||
                string.IsNullOrWhiteSpace(b.BankName))
                return BadRequest(new { error = "Bank account name, account number and bank name are required." });
            var currency = (b.Currency ?? string.Empty).Trim().ToUpperInvariant();
            if (currency.Length != 3 || currency.Any(ch => ch < 'A' || ch > 'Z'))
                return BadRequest(new { error = "Bank account currency must be a valid three-letter ISO currency code." });

            await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId);
            var glAccount = await _db.GlAccounts.FirstOrDefaultAsync(x =>
                x.CompanyId == CompanyId && x.Id == b.GlAccountId);
            if (glAccount == null) return BadRequest(new { error = "The bank account must map to an existing GL account in the active company." });
            if (!glAccount.IsActive || !glAccount.IsPostable || glAccount.Type != GlAccountType.Asset || !glAccount.IsBankAccount)
                return BadRequest(new { error = "A registered bank/cash account must map to an active, postable, bank-designated Asset GL account." });
            if (!string.Equals(glAccount.Currency.Trim(), currency, StringComparison.OrdinalIgnoreCase))
                return BadRequest(new { error = "The bank account currency must match its mapped GL account currency." });
            if (await _db.BankAccounts.AnyAsync(x =>
                x.CompanyId == CompanyId && x.GlAccountId == b.GlAccountId))
                return Conflict(new { error = "This GL bank account is already mapped to a registered bank/cash account. Use one bank register record per GL account." });

            b.CompanyId = CompanyId;
            b.Name = b.Name.Trim();
            b.AccountNo = b.AccountNo.Trim();
            b.BankName = b.BankName.Trim();
            b.Currency = currency;
            _db.BankAccounts.Add(b);
            await _db.SaveChangesAsync();
            return Ok(b);
        }

        [HttpGet("accounts/{bankAccountId}/transactions")]
        [HasPermission(Permissions.CashBankRead)]
        public async Task<IActionResult> GetTransactions(Guid bankAccountId) =>
            Ok(await _db.BankTransactions.Where(t => t.CompanyId == CompanyId && t.BankAccountId == bankAccountId)
                .OrderByDescending(t => t.TransactionDate).ToListAsync());

        /// <summary>
        /// Retired legacy ingestion path. It created unjournaled BankTransaction rows and
        /// auto-certified matches using date/amount heuristics, bypassing independent
        /// statement authentication, one-to-one evidence matching and completeness certification.
        /// </summary>
        [HttpPost("accounts/{bankAccountId}/import")]
        [HasPermission(Permissions.CashBankWrite)]
        public IActionResult ImportStatementLines(Guid bankAccountId, List<ImportBankLineRequest> lines) =>
            StatusCode(410, new
            {
                error = "Legacy statement ingestion is disabled. Use the authenticated /api/v1/bank-statements import, authentication, matching and independent completeness-certification workflow."
            });

        /// <summary>Retired because direct reconciliation bypasses authenticated statement evidence.</summary>
        [HttpPost("transactions/{id}/reconcile")]
        [HasPermission(Permissions.ControlsBankRecCertify)]
        public IActionResult ManualReconcile(Guid id) =>
            StatusCode(410, new
            {
                error = "Direct manual reconciliation is disabled. Match an independently authenticated bank statement row and complete independent statement certification."
            });
    }
}
