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
    public record RegisterBankTransactionFromJournalRequest(Guid JournalEntryId, string BankReference);

    [Route("api/v1/cashbank")]
    public class CashBankController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly AuditService? _audit;

        public CashBankController(ApexErpDbContext db, GlPostingService gl, AuditService? audit = null)
        {
            _db = db;
            _audit = audit ?? new AuditService(db);
        }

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
        public async Task<IActionResult> CreateAccount([FromBody] BankAccount b, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(b.Name) || string.IsNullOrWhiteSpace(b.AccountNo) ||
                string.IsNullOrWhiteSpace(b.BankName))
                return BadRequest(new { error = "Bank account name, account number and bank name are required." });
            var currency = (b.Currency ?? string.Empty).Trim().ToUpperInvariant();
            if (currency.Length != 3 || currency.Any(ch => ch < 'A' || ch > 'Z'))
                return BadRequest(new { error = "Bank account currency must be a valid three-letter ISO currency code." });

            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"bank-account-gl:{CompanyId:N}:{b.GlAccountId:N}", token);
                var glAccount = await _db.GlAccounts.FirstOrDefaultAsync(x =>
                    x.CompanyId == CompanyId && x.Id == b.GlAccountId, token);
                if (glAccount == null)
                    return BadRequest(new { error = "The bank account must map to an existing GL account in the active company." });
                if (!glAccount.IsActive || !glAccount.IsPostable || glAccount.Type != GlAccountType.Asset || !glAccount.IsBankAccount)
                    return BadRequest(new { error = "A registered bank/cash account must map to an active, postable, bank-designated Asset GL account." });
                if (!string.Equals(glAccount.Currency.Trim(), currency, StringComparison.OrdinalIgnoreCase))
                    return BadRequest(new { error = "The bank account currency must match its mapped GL account currency." });
                if (await _db.BankAccounts.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.GlAccountId == b.GlAccountId, token))
                    return Conflict(new { error = "This GL bank account is already mapped to a registered bank/cash account. Use one bank register record per GL account." });

                b.CompanyId = CompanyId;
                b.Name = b.Name.Trim();
                b.AccountNo = b.AccountNo.Trim();
                b.BankName = b.BankName.Trim();
                b.Currency = currency;
                _db.BankAccounts.Add(b);
                await _db.SaveChangesAsync(token);
                return Ok(b);
            }, ct);
        }

        [HttpGet("accounts/{bankAccountId}/transactions")]
        [HasPermission(Permissions.CashBankRead)]
        public async Task<IActionResult> GetTransactions(Guid bankAccountId) =>
            Ok(await _db.BankTransactions.Where(t => t.CompanyId == CompanyId && t.BankAccountId == bankAccountId)
                .OrderByDescending(t => t.TransactionDate).ToListAsync());

        [HttpGet("accounts/{bankAccountId}/eligible-journals")]
        [HasPermission(Permissions.CashBankWrite)]
        public async Task<IActionResult> GetEligibleBankJournals(Guid bankAccountId, CancellationToken ct)
        {
            var account = await _db.BankAccounts.AsNoTracking().FirstOrDefaultAsync(x =>
                x.CompanyId == CompanyId && x.Id == bankAccountId, ct);
            if (account == null) return NotFound();
            var glAccount = await _db.GlAccounts.AsNoTracking().FirstOrDefaultAsync(x =>
                x.CompanyId == CompanyId && x.Id == account.GlAccountId, ct);
            if (glAccount == null || !glAccount.IsActive || !glAccount.IsPostable ||
                glAccount.Type != GlAccountType.Asset || !glAccount.IsBankAccount ||
                !string.Equals(glAccount.Currency, account.Currency, StringComparison.OrdinalIgnoreCase))
                return Conflict(new { error = "The registered bank account no longer maps to an eligible bank-designated Asset GL account." });

            var candidateJournalIds = await (
                from line in _db.JournalLines.AsNoTracking()
                join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where journal.CompanyId == CompanyId && journal.Status == JournalStatus.Posted &&
                    !journal.ReversalOfId.HasValue &&
                    (journal.Source == JournalSource.Manual || journal.Source == JournalSource.Bank) &&
                    journal.EntryDate.Date <= DateTime.UtcNow.Date &&
                    line.GlAccountId == account.GlAccountId &&
                    line.Currency.ToUpper() == account.Currency.ToUpper()
                group line by line.JournalEntryId into bankLines
                where bankLines.Count() == 1
                select bankLines.Key
            ).ToListAsync(ct);

            var candidates = await (
                from journal in _db.JournalEntries.AsNoTracking()
                join line in _db.JournalLines.AsNoTracking() on journal.Id equals line.JournalEntryId
                where journal.CompanyId == CompanyId && candidateJournalIds.Contains(journal.Id) &&
                    line.GlAccountId == account.GlAccountId &&
                    ((line.Debit > 0m && line.Credit == 0m) || (line.Credit > 0m && line.Debit == 0m)) &&
                    !_db.BankTransactions.Any(x => x.CompanyId == CompanyId &&
                        x.BankAccountId == bankAccountId && x.JournalEntryId == journal.Id)
                orderby journal.EntryDate descending, journal.EntryNo descending
                select new
                {
                    JournalEntryId = journal.Id, journal.EntryNo, journal.Reference,
                    journal.Description, journal.EntryDate, Currency = line.Currency,
                    BankDebit = line.Credit, BankCredit = line.Debit
                }).ToListAsync(ct);
            return Ok(candidates);
        }

        [HttpPost("accounts/{bankAccountId}/transactions")]
        [HasPermission(Permissions.CashBankWrite)]
        public async Task<IActionResult> RegisterTransactionFromJournal(
            Guid bankAccountId, [FromBody] RegisterBankTransactionFromJournalRequest request,
            CancellationToken ct)
        {
            if (request.JournalEntryId == Guid.Empty || string.IsNullOrWhiteSpace(request.BankReference) ||
                request.BankReference.Trim().Length > 200)
                return BadRequest(new { error = "A posted journal and the exact bank-statement reference are required." });
            try
            {
                var transaction = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                    await _db.AcquireTransactionLockAsync(
                        $"bank-register-journal:{CompanyId:N}:{bankAccountId:N}:{request.JournalEntryId:N}", token);

                    var account = await _db.BankAccounts.SingleOrDefaultAsync(x =>
                        x.CompanyId == CompanyId && x.Id == bankAccountId, token)
                        ?? throw new InvalidOperationException("The bank account does not exist in the active company.");
                    var glAccount = await _db.GlAccounts.SingleOrDefaultAsync(x =>
                        x.CompanyId == CompanyId && x.Id == account.GlAccountId, token)
                        ?? throw new InvalidOperationException("The registered bank account's GL mapping is missing.");
                    if (!glAccount.IsActive || !glAccount.IsPostable || glAccount.Type != GlAccountType.Asset ||
                        !glAccount.IsBankAccount ||
                        !string.Equals(glAccount.Currency, account.Currency, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The registered bank account must map to an active, postable, bank-designated Asset GL account with matching currency.");

                    var journal = await _db.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x =>
                        x.CompanyId == CompanyId && x.Id == request.JournalEntryId, token)
                        ?? throw new InvalidOperationException("The selected journal does not exist in the active company.");
                    if (journal.Status != JournalStatus.Posted || journal.ReversalOfId.HasValue ||
                        (journal.Source != JournalSource.Manual && journal.Source != JournalSource.Bank) ||
                        journal.EntryDate.Date > DateTime.UtcNow.Date)
                        throw new InvalidOperationException("Only a current, posted, unreversed Manual or Bank journal can be registered as a bank movement.");

                    var bankLines = journal.Lines.Where(x => x.GlAccountId == account.GlAccountId).ToList();
                    if (bankLines.Count != 1)
                        throw new InvalidOperationException("The journal must contain exactly one movement on the selected bank GL account.");
                    var bankLine = bankLines[0];
                    if (bankLine.Debit < 0m || bankLine.Credit < 0m ||
                        (bankLine.Debit > 0m && bankLine.Credit > 0m) ||
                        (bankLine.Debit == 0m && bankLine.Credit == 0m) ||
                        !string.Equals(bankLine.Currency, account.Currency, StringComparison.OrdinalIgnoreCase) ||
                        bankLine.ExchangeRate <= 0m ||
                        Math.Abs(bankLine.BaseDebit - bankLine.Debit * bankLine.ExchangeRate) > 0.005m ||
                        Math.Abs(bankLine.BaseCredit - bankLine.Credit * bankLine.ExchangeRate) > 0.005m)
                        throw new InvalidOperationException("The selected journal's bank GL movement must be a valid single-sided amount in the registered bank currency.");

                    if (journal.Lines.Count < 2 ||
                        Math.Abs(journal.Lines.Sum(x => x.BaseDebit) - journal.Lines.Sum(x => x.BaseCredit)) > 0.005m ||
                        journal.Lines.Any(x => x.Debit < 0m || x.Credit < 0m ||
                            (x.Debit > 0m && x.Credit > 0m) ||
                            (x.BaseDebit > 0m && x.BaseCredit > 0m) ||
                            x.ExchangeRate <= 0m ||
                            Math.Abs(x.BaseDebit - x.Debit * x.ExchangeRate) > 0.005m ||
                            Math.Abs(x.BaseCredit - x.Credit * x.ExchangeRate) > 0.005m))
                        throw new InvalidOperationException("The selected journal is not a balanced, line-valid posted journal.");

                    if (await _db.BankTransactions.AnyAsync(x =>
                        x.CompanyId == CompanyId && x.BankAccountId == bankAccountId &&
                        x.JournalEntryId == journal.Id, token))
                        throw new InvalidOperationException("This posted journal already has a bank-register transaction for the selected account.");

                    var bankTransaction = new BankTransaction
                    {
                        Id = Guid.NewGuid(), CompanyId = CompanyId, BankAccountId = bankAccountId,
                        TransactionDate = journal.EntryDate,
                        Description = string.IsNullOrWhiteSpace(journal.Description)
                            ? (journal.Reference ?? journal.EntryNo) : journal.Description,
                        // BankTransaction uses bank-statement signs: a GL credit is a bank debit/outflow,
                        // and a GL debit is a bank credit/inflow.
                        Debit = bankLine.Credit, Credit = bankLine.Debit,
                        Reference = request.BankReference.Trim(), IsReconciled = false,
                        JournalEntryId = journal.Id
                    };
                    _db.BankTransactions.Add(bankTransaction);
                    _audit?.Record(CompanyId, UserId, "BankTransaction.RegisteredFromJournal", "Banking",
                        nameof(BankTransaction), bankTransaction.Id, null,
                        new { bankTransaction.BankAccountId, bankTransaction.JournalEntryId,
                            bankTransaction.TransactionDate, bankTransaction.Debit,
                            bankTransaction.Credit, bankTransaction.Reference });
                    await _db.SaveChangesAsync(token);
                    return bankTransaction;
                }, ct);
                return Ok(transaction);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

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
