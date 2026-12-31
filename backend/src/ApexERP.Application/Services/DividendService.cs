using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    /// <summary>Declares and pays dividends, posting the correct double entry at each stage and
    /// feeding both the Statement of Changes in Equity and the Statement of Cash Flows.</summary>
    public class DividendService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;
        private readonly AuditService _audit;

        public DividendService(ApexErpDbContext db, GlPostingService gl, AuditService audit)
        {
            _db = db;
            _gl = gl;
            _audit = audit;
        }

        /// <summary>Dr Retained Earnings, Cr Dividends Payable -- recognises the liability at declaration.</summary>
        public Task<DividendDeclaration> DeclareAsync(Guid companyId, DateTime declarationDate, decimal amount,
            string? currency, Guid retainedEarningsAccountId, Guid dividendsPayableAccountId, CancellationToken ct = default,
            DividendRecipientClassification recipientClassification = DividendRecipientClassification.Unclassified,
            Guid? recipientCompanyId = null)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await ValidateRecipientAsync(companyId, recipientClassification, recipientCompanyId, token);
                if (declarationDate == default || amount <= 0m)
                    throw new ArgumentException("A valid declaration date and positive amount are required; currency defaults to the company functional currency.");
                var functionalCurrency = JournalValidator.NormaliseCurrency(await _db.Companies
                    .Where(x => x.Id == companyId).Select(x => x.FunctionalCurrency).SingleOrDefaultAsync(token))
                    ?? throw new InvalidOperationException("A valid company functional currency is required for dividend declaration.");
                var normalisedCurrency = JournalValidator.NormaliseCurrency(
                    string.IsNullOrWhiteSpace(currency) ? functionalCurrency : currency)
                    ?? throw new ArgumentException("A valid three-letter dividend currency is required.");
                var declarationRate = await ScheduleFunctionalCurrencyRate.ResolveAsync(
                    _db, companyId, normalisedCurrency, declarationDate, token);
                var je = await _gl.PostAsync(companyId, declarationDate, JournalSource.Manual, "Dividend declaration", null,
                    new[]
                    {
                        new GlLineRequest(retainedEarningsAccountId, amount, 0m, normalisedCurrency, declarationRate, null, "Dividend declared"),
                        new GlLineRequest(dividendsPayableAccountId, 0m, amount, normalisedCurrency, declarationRate, null, "Dividends payable to shareholders")
                    }, token);

                var declaration = new DividendDeclaration
                {
                    CompanyId = companyId, DeclarationDate = declarationDate, Amount = amount,
                    Currency = normalisedCurrency, RecipientClassification = recipientClassification,
                    RecipientCompanyId = recipientCompanyId, DeclarationJournalEntryId = je.Id
                };
                _db.DividendDeclarations.Add(declaration);
                _audit.Record(companyId, _db.CurrentUserId, "Dividend declared", "Equity",
                    nameof(DividendDeclaration), declaration.Id, null, new
                    {
                        declaration.DeclarationDate, declaration.Amount, declaration.Currency,
                        declaration.RecipientClassification, declaration.RecipientCompanyId,
                        declaration.DeclarationJournalEntryId
                    });
                await _db.SaveChangesAsync(token);
                return declaration;
            }, ct);
        }

        public Task<DividendDeclaration> ClassifyRecipientAsync(Guid companyId, Guid dividendDeclarationId,
            DividendRecipientClassification recipientClassification, Guid? recipientCompanyId,
            CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"dividend-declaration:{companyId:N}:{dividendDeclarationId:N}", token);
                var declaration = await _db.DividendDeclarations.FirstOrDefaultAsync(
                    d => d.Id == dividendDeclarationId && d.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Dividend declaration not found.");
                if (declaration.IsPaid)
                    throw new InvalidOperationException("A paid dividend recipient classification is immutable; use a controlled disclosure correction.");
                await ValidateRecipientAsync(companyId, recipientClassification, recipientCompanyId, token);
                var before = new { declaration.RecipientClassification, declaration.RecipientCompanyId };
                declaration.RecipientClassification = recipientClassification;
                declaration.RecipientCompanyId = recipientCompanyId;
                _audit.Record(companyId, _db.CurrentUserId, "Dividend recipient classified", "Equity",
                    nameof(DividendDeclaration), declaration.Id, before,
                    new { declaration.RecipientClassification, declaration.RecipientCompanyId });
                await _db.SaveChangesAsync(token);
                return declaration;
            }, ct);
        }

        private async Task ValidateRecipientAsync(Guid companyId, DividendRecipientClassification classification,
            Guid? recipientCompanyId, CancellationToken ct)
        {
            if (!Enum.IsDefined(classification))
                throw new ArgumentOutOfRangeException(nameof(classification), "Unknown dividend recipient classification.");
            if (classification == DividendRecipientClassification.IntraGroupCompany)
            {
                if (!recipientCompanyId.HasValue || recipientCompanyId.Value == companyId ||
                    !await _db.Companies.AnyAsync(c => c.Id == recipientCompanyId.Value, ct))
                    throw new InvalidOperationException("An intra-group dividend must identify a different company in the same tenant.");
            }
            else if (recipientCompanyId.HasValue)
                throw new InvalidOperationException("A recipient company is only valid for an intra-group dividend.");
        }

        /// <summary>Dr Dividends Payable, Cr Bank -- settles the declared dividend in cash.</summary>
        public Task<DividendDeclaration> PayAsync(Guid companyId, Guid dividendDeclarationId, DateTime paymentDate,
            Guid dividendsPayableAccountId, Guid bankAccountId, CancellationToken ct = default)
        {
            if (paymentDate == default)
                throw new InvalidOperationException("A valid dividend payment date is required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"dividend-declaration:{companyId:N}:{dividendDeclarationId:N}", token);
                var declaration = await _db.DividendDeclarations.FirstOrDefaultAsync(
                    d => d.Id == dividendDeclarationId && d.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Dividend declaration not found.");
                if (declaration.IsPaid) throw new InvalidOperationException("This dividend has already been paid.");
                if (paymentDate.Date < declaration.DeclarationDate.Date)
                    throw new InvalidOperationException("Dividend payment date cannot precede the declaration date.");
                if (!declaration.DeclarationJournalEntryId.HasValue)
                    throw new InvalidOperationException("The dividend has no source declaration journal and cannot be paid.");

                var declarationJournal = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == declaration.DeclarationJournalEntryId.Value, token);
                if (declarationJournal == null || declarationJournal.Source != JournalSource.Manual ||
                    declarationJournal.Status != JournalStatus.Posted || declarationJournal.ReversalOfId.HasValue ||
                    declarationJournal.EntryDate.Date != declaration.DeclarationDate.Date ||
                    declarationJournal.Lines.Count != 2 ||
                    declarationJournal.Lines.Sum(x => x.Debit) != declarationJournal.Lines.Sum(x => x.Credit) ||
                    declarationJournal.Lines.Sum(x => x.Debit) != declaration.Amount ||
                    declarationJournal.Lines.Any(x => !string.Equals(x.Currency, declaration.Currency, StringComparison.OrdinalIgnoreCase)) ||
                    declarationJournal.Lines.Count(x => x.GlAccountId == dividendsPayableAccountId &&
                        x.Debit == 0m && x.Credit == declaration.Amount) != 1 ||
                    declarationJournal.Lines.Sum(x => x.BaseDebit) != declarationJournal.Lines.Sum(x => x.BaseCredit))
                    throw new InvalidOperationException("Dividend payment requires the exact posted, unreversed, functionally balanced source declaration journal and its original dividends-payable account.");
                if (await _db.JournalEntries.AsNoTracking().AnyAsync(x =>
                    x.CompanyId == companyId && x.ReversalOfId == declarationJournal.Id, token))
                    throw new InvalidOperationException("A dividend declaration with a reversal record cannot be paid.");

                // A dividend cash movement must enter the same registered bank/cashbook population
                // consumed by statement matching, reconciliation and cash-basis reporting.
                // The company accounting-configuration lock also serialises this lookup against
                // creation of a second BankAccount mapping for the same GL account.
                // The public API contract supplies BankAccountId (the register record ID).
                // Accept the former GL-account-ID shape only as a compatibility fallback;
                // resolve both forms to one exact register record before posting.
                var bankAccount = await _db.BankAccounts.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == bankAccountId, token);
                if (bankAccount == null)
                {
                    var legacyMappings = await _db.BankAccounts.Where(x =>
                        x.CompanyId == companyId && x.GlAccountId == bankAccountId)
                        .OrderBy(x => x.Id).Take(2).ToListAsync(token);
                    if (legacyMappings.Count == 1) bankAccount = legacyMappings[0];
                }
                if (bankAccount == null)
                    throw new InvalidOperationException("Dividend payment requires a registered bank account in the active company.");

                var bankMappings = await _db.BankAccounts.Where(x =>
                    x.CompanyId == companyId && x.GlAccountId == bankAccount.GlAccountId)
                    .OrderBy(x => x.Id).Take(2).ToListAsync(token);
                if (bankMappings.Count != 1 || bankMappings[0].Id != bankAccount.Id)
                    throw new InvalidOperationException("Dividend payment requires exactly one registered bank account mapped to the selected bank GL account.");

                var bankGlAccount = await _db.GlAccounts.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == bankAccount.GlAccountId, token);
                if (bankGlAccount == null || !bankGlAccount.IsActive ||
                    bankGlAccount.Type != GlAccountType.Asset || !bankGlAccount.IsBankAccount)
                    throw new InvalidOperationException("Dividend settlement requires an active bank-designated Asset GL account.");
                if (!string.Equals(bankAccount.Currency, bankGlAccount.Currency, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(bankAccount.Currency, declaration.Currency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The selected bank account, mapped GL account and dividend currencies must match.");

                var payableLine = declarationJournal.Lines.Single(x =>
                    x.GlAccountId == dividendsPayableAccountId && x.Debit == 0m && x.Credit == declaration.Amount);
                if (payableLine.ExchangeRate <= 0m ||
                    Math.Abs(payableLine.BaseCredit - JournalValidator.Round(declaration.Amount * payableLine.ExchangeRate)) > 0.01m)
                    throw new InvalidOperationException("The original dividend payable carrying amount does not reconcile to its declaration-date exchange rate.");

                var functionalCurrency = JournalValidator.NormaliseCurrency(await _db.Companies
                    .Where(x => x.Id == companyId).Select(x => x.FunctionalCurrency).SingleOrDefaultAsync(token))
                    ?? throw new InvalidOperationException("A valid company functional currency is required for dividend settlement.");
                var settlementRate = await ScheduleFunctionalCurrencyRate.ResolveAsync(
                    _db, companyId, declaration.Currency, paymentDate, token);
                var settlement = RealisedFxSettlement.Calculate(declaration.Amount, payableLine.BaseCredit,
                    declaration.Amount, settlementRate, receivable: false);
                var paymentLines = new List<GlLineRequest>
                {
                    new(dividendsPayableAccountId, declaration.Amount, 0m, declaration.Currency,
                        payableLine.ExchangeRate, null, "Dividends payable settled at original carrying rate"),
                    new(bankGlAccount.Id, 0m, declaration.Amount, declaration.Currency,
                        settlementRate, null, "Cash paid to shareholders at settlement-date rate")
                };
                if (settlement.Gain > 0m)
                {
                    var gainAccountId = await FxSettlementPosting.AccountAsync(_db, companyId, true, token);
                    paymentLines.Add(new GlLineRequest(gainAccountId, 0m, settlement.Gain,
                        functionalCurrency, 1m, null, "Realised FX gain on dividend settlement"));
                }
                else if (settlement.Gain < 0m)
                {
                    var lossAccountId = await FxSettlementPosting.AccountAsync(_db, companyId, false, token);
                    paymentLines.Add(new GlLineRequest(lossAccountId, -settlement.Gain, 0m,
                        functionalCurrency, 1m, null, "Realised FX loss on dividend settlement"));
                }

                var beforePayment = new
                {
                    declaration.IsPaid,
                    declaration.PaymentDate,
                    declaration.PaymentJournalEntryId
                };
                var paymentReference = $"DIV-{declaration.Id:N}";
                var je = await _gl.PostAsync(companyId, paymentDate, JournalSource.Bank, "Dividend payment",
                    paymentReference, paymentLines, token);
                declaration.IsPaid = true;
                declaration.PaymentDate = paymentDate;
                declaration.PaymentJournalEntryId = je.Id;
                _db.BankTransactions.Add(new BankTransaction
                {
                    CompanyId = companyId,
                    BankAccountId = bankAccount.Id,
                    TransactionDate = paymentDate,
                    Description = $"Dividend payment {declaration.Id:D}",
                    Debit = declaration.Amount,
                    Credit = 0m,
                    Reference = paymentReference,
                    IsReconciled = false,
                    JournalEntryId = je.Id
                });
                _audit.Record(companyId, _db.CurrentUserId, "Dividend.Paid", "Equity",
                    nameof(DividendDeclaration), declaration.Id, beforePayment,
                    new { IsPaid = true, PaymentDate = paymentDate, PaymentJournalEntryId = je.Id,
                        BankAccountId = bankAccount.Id, BankTransactionReference = paymentReference,
                        SettlementRate = settlementRate, FunctionalCarryingReleased = settlement.CarryingReleased,
                        CashFunctionalAmount = settlement.CashBase, RealisedFxGain = settlement.Gain });
                await _db.SaveChangesAsync(token);
                return declaration;
            }, ct);
        }
    }
}
