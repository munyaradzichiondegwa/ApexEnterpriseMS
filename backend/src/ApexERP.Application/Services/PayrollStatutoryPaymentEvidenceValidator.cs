using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record PayrollStatutoryPaymentEvidenceValidationResult(
    bool IsValid, string? Error, Guid? JournalEntryId, Guid? StatementLineId);

/// <summary>
/// Validates payroll statutory payment evidence against the exact posted payroll liability,
/// a posted liability-clearing journal, a reconciled bank transaction and a certified,
/// independently authenticated bank-statement row. Audit references alone are not payment proof.
/// </summary>
public static class PayrollStatutoryPaymentEvidenceValidator
{
    private const decimal Tolerance = 0.005m;

    public static bool PayrollJournalMatchesRun(PayrollRun run, JournalEntry journal)
    {
        var expected = new Dictionary<string, (decimal Debit, decimal Credit)>(StringComparer.Ordinal)
        {
            ["Gross salaries expense"] = (run.Lines.Sum(x => x.GrossPay), 0m),
            ["NSSA employer contribution expense"] = (run.Lines.Sum(x => x.NssaEmployer), 0m),
            ["PAYE payable to ZIMRA"] = (0m, run.Lines.Sum(x => x.Paye)),
            ["NSSA payable (employee + employer)"] = (0m, run.Lines.Sum(x => x.NssaEmployee + x.NssaEmployer)),
            ["AIDS Levy payable"] = (0m, run.Lines.Sum(x => x.AidsLevy)),
            ["Net salaries payable to employees"] = (0m, run.Lines.Sum(x => x.NetPay))
        };
        var actual = journal.Lines.GroupBy(x => x.Narrative ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => (Debit: x.Sum(y => y.Debit), Credit: x.Sum(y => y.Credit)), StringComparer.Ordinal);
        if (actual.Keys.Any(x => !expected.ContainsKey(x))) return false;
        foreach (var (narrative, amounts) in expected)
        {
            var observed = actual.GetValueOrDefault(narrative);
            if (Math.Abs(observed.Debit - amounts.Debit) > Tolerance ||
                Math.Abs(observed.Credit - amounts.Credit) > Tolerance)
                return false;
        }
        return journal.Lines.All(line =>
            string.Equals(line.Currency, run.Currency, StringComparison.OrdinalIgnoreCase) &&
            line.ExchangeRate > 0m &&
            Math.Abs(line.BaseDebit - line.Debit * line.ExchangeRate) <= Tolerance &&
            Math.Abs(line.BaseCredit - line.Credit * line.ExchangeRate) <= Tolerance) &&
            journal.Lines.Select(x => x.ExchangeRate).Distinct().Count() <= 1;
    }

    public static async Task<PayrollStatutoryPaymentEvidenceValidationResult> ValidateAsync(
        ApexErpDbContext db, Guid companyId, Guid filingId, IReadOnlyCollection<Guid> payrollRunIds,
        string currency, string agency, decimal amount, DateTime paidAt, string paymentReference,
        Guid bankTransactionId, CancellationToken ct = default)
    {
        static PayrollStatutoryPaymentEvidenceValidationResult Invalid(string message) =>
            new(false, message, null, null);

        if (companyId == Guid.Empty || filingId == Guid.Empty || bankTransactionId == Guid.Empty ||
            amount <= 0m || paidAt == default || string.IsNullOrWhiteSpace(paymentReference) ||
            string.IsNullOrWhiteSpace(currency) || currency.Trim().Length != 3 ||
            (agency != "ZIMRA" && agency != "NSSA") ||
            payrollRunIds.Count == 0 || payrollRunIds.Distinct().Count() != payrollRunIds.Count)
            return Invalid("The statutory payment evidence identifiers, agency, currency or amount are invalid.");

        var runs = await db.PayrollRuns.AsNoTracking().Include(x => x.Lines)
            .Where(x => x.CompanyId == companyId && payrollRunIds.Contains(x.Id))
            .ToListAsync(ct);
        if (runs.Count != payrollRunIds.Count || runs.Any(x =>
            x.Status != PayrollRunStatus.Posted || !x.JournalEntryId.HasValue ||
            !string.Equals(x.Currency, currency, StringComparison.OrdinalIgnoreCase)))
            return Invalid("The payment does not resolve to the exact same-company posted payroll runs and currency in the filing snapshot.");

        var sourceJournalIds = runs.Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
        if (sourceJournalIds.Length != runs.Count)
            return Invalid("The statutory filing has duplicate or missing payroll source-journal identities.");
        var sourceJournals = await db.JournalEntries.AsNoTracking().Include(x => x.Lines)
            .Where(x => x.CompanyId == companyId && sourceJournalIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        if (sourceJournals.Count != sourceJournalIds.Length)
            return Invalid("A statutory filing payroll source journal is missing from the active company.");
        if (sourceJournals.Values.Any(x => x.ReversalOfId.HasValue) ||
            await db.JournalEntries.AsNoTracking().AnyAsync(x =>
                x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                sourceJournalIds.Contains(x.ReversalOfId.Value), ct))
            return Invalid("A payroll liability source journal has a direct reversal sibling and cannot support statutory payment evidence.");
        foreach (var run in runs)
        {
            var journal = sourceJournals[run.JournalEntryId!.Value];
            var expectedReference = $"PAYROLL-{run.PeriodYear}{run.PeriodMonth:D2}-{run.Currency}";
            if (journal.Source != JournalSource.Payroll || journal.Status != JournalStatus.Posted ||
                journal.ReversalOfId.HasValue ||
                journal.EntryDate.Year != run.PeriodYear || journal.EntryDate.Month != run.PeriodMonth ||
                !string.Equals(journal.Reference, expectedReference, StringComparison.Ordinal) ||
                !PayrollJournalMatchesRun(run, journal))
                return Invalid("A payroll liability source journal does not exactly match its posted payroll run.");
        }

        var liabilityNarratives = agency == "ZIMRA"
            ? new[] { "PAYE payable to ZIMRA", "AIDS Levy payable" }
            : new[] { "NSSA payable (employee + employer)" };
        var sourceTaxLines = sourceJournals.Values.SelectMany(x => x.Lines)
            .Where(x => x.Credit > 0m && liabilityNarratives.Contains(x.Narrative ?? string.Empty, StringComparer.Ordinal))
            .ToList();
        var liabilityAccountIds = sourceTaxLines.Select(x => x.GlAccountId).Distinct().ToArray();
        if (liabilityAccountIds.Length == 0)
            return Invalid($"The {agency} filing has no posted payroll liability control-account lines to clear.");
        var liabilityAccounts = await db.GlAccounts.AsNoTracking()
            .Where(x => x.CompanyId == companyId && liabilityAccountIds.Contains(x.Id))
            .ToListAsync(ct);
        if (liabilityAccounts.Count != liabilityAccountIds.Length ||
            liabilityAccounts.Any(x => !x.IsActive || !x.IsPostable || x.Type != GlAccountType.Liability))
            return Invalid("A payroll statutory control account is no longer an active, postable same-company liability account.");

        var bankTransaction = await db.BankTransactions.AsNoTracking().FirstOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Id == bankTransactionId, ct);
        if (bankTransaction == null || !bankTransaction.IsReconciled ||
            !bankTransaction.MatchedStatementLineHash.HasValue ||
            !bankTransaction.JournalEntryId.HasValue ||
            bankTransaction.Debit != amount || bankTransaction.Credit != 0m ||
            bankTransaction.TransactionDate.Date != paidAt.Date ||
            !string.Equals(bankTransaction.Reference?.Trim(), paymentReference.Trim(), StringComparison.Ordinal))
            return Invalid("The selected bank transaction must be the exact reconciled bank outflow, date and payment reference.");

        var bankAccount = await db.BankAccounts.AsNoTracking().FirstOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Id == bankTransaction.BankAccountId, ct);
        if (bankAccount == null ||
            !string.Equals(bankAccount.Currency, currency, StringComparison.OrdinalIgnoreCase))
            return Invalid("The bank account must belong to the filing company and use the statutory return currency.");
        var bankGl = await db.GlAccounts.AsNoTracking().FirstOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Id == bankAccount.GlAccountId, ct);
        if (bankGl == null || !bankGl.IsActive || !bankGl.IsPostable ||
            bankGl.Type != GlAccountType.Asset || !bankGl.IsBankAccount ||
            !string.Equals(bankGl.Currency, bankAccount.Currency, StringComparison.OrdinalIgnoreCase))
            return Invalid("The bank transaction does not map to an active, postable bank-designated Asset GL account.");

        var statementLine = await db.BankStatementImportedTransactions.AsNoTracking().FirstOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Id == bankTransaction.MatchedStatementLineHash.Value &&
            x.BankAccountId == bankAccount.Id && x.MatchedBankTransactionId == bankTransaction.Id &&
            x.Status == BankStatementImportedTransactionStatus.Matched, ct);
        if (statementLine == null || statementLine.TransactionDate.Date != paidAt.Date ||
            statementLine.Debit != amount || statementLine.Credit != 0m ||
            !string.Equals(statementLine.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(statementLine.Reference?.Trim(), paymentReference.Trim(), StringComparison.Ordinal))
            return Invalid("The bank transaction has no exact matched statement row for this statutory payment.");

        var batch = await db.BankStatementImportBatches.AsNoTracking().FirstOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Id == statementLine.ImportBatchId &&
            x.BankAccountId == bankAccount.Id && x.Status == BankStatementImportStatus.Certified, ct);
        if (batch == null || batch.AuthenticationMethod == BankStatementOriginAuthenticationMethod.UnverifiedUpload ||
            !batch.AuthenticatedBy.HasValue || !batch.AuthenticatedAt.HasValue ||
            !batch.CompletenessCertifiedBy.HasValue || !batch.CompletenessCertifiedAt.HasValue ||
            !statementLine.MatchedBy.HasValue || !statementLine.MatchedAt.HasValue ||
            string.IsNullOrWhiteSpace(batch.AuthenticationEvidenceReference) ||
            paidAt < batch.PeriodStart || paidAt >= batch.PeriodEnd)
            return Invalid("The source bank statement must be independently authenticated and completeness-certified for the payment date.");

        var paymentJournal = await db.JournalEntries.AsNoTracking().Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.CompanyId == companyId &&
                x.Id == bankTransaction.JournalEntryId.Value, ct);
        var expectedPaymentReference = $"PAYROLL-STATUTORY:{filingId:N}:{agency}";
        if (paymentJournal == null || paymentJournal.Status != JournalStatus.Posted ||
            paymentJournal.ReversalOfId.HasValue ||
            paymentJournal.Source is not (JournalSource.Bank or JournalSource.Manual) ||
            paymentJournal.EntryDate.Date != paidAt.Date ||
            !string.Equals(paymentJournal.Reference, expectedPaymentReference, StringComparison.Ordinal))
            return Invalid("The bank movement must link to a posted bank/manual journal carrying the exact statutory filing and agency reference.");
        if (await db.JournalEntries.AsNoTracking().AnyAsync(x =>
            x.CompanyId == companyId && x.ReversalOfId == paymentJournal.Id, ct))
            return Invalid("The statutory payment journal has a reversal record and cannot support a completed statutory payment.");

        var bankLines = paymentJournal.Lines.Where(x => x.GlAccountId == bankAccount.GlAccountId).ToList();
        var taxLines = paymentJournal.Lines.Where(x => liabilityAccountIds.Contains(x.GlAccountId)).ToList();
        if (bankLines.Count != 1 || bankLines[0].Debit != 0m || bankLines[0].Credit != amount ||
            !string.Equals(bankLines[0].Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            bankLines[0].BaseDebit != 0m || bankLines[0].ExchangeRate <= 0m ||
            Math.Abs(bankLines[0].BaseCredit - bankLines[0].Credit * bankLines[0].ExchangeRate) > Tolerance ||
            taxLines.Count == 0 || paymentJournal.Lines.Count != taxLines.Count + 1 ||
            taxLines.Any(x => x.Debit <= 0m || x.Credit != 0m || x.BaseCredit != 0m ||
                !string.Equals(x.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
                x.ExchangeRate != bankLines[0].ExchangeRate ||
                Math.Abs(x.BaseDebit - x.Debit * x.ExchangeRate) > Tolerance) ||
            Math.Abs(taxLines.Sum(x => x.Debit) - amount) > Tolerance ||
            Math.Abs(taxLines.Sum(x => x.BaseDebit) - bankLines[0].BaseCredit) > Tolerance ||
            Math.Abs(paymentJournal.Lines.Sum(x => x.Debit) - paymentJournal.Lines.Sum(x => x.Credit)) > Tolerance ||
            Math.Abs(paymentJournal.Lines.Sum(x => x.BaseDebit) - paymentJournal.Lines.Sum(x => x.BaseCredit)) > Tolerance ||
            paymentJournal.Lines.Any(x => x.Debit < 0m || x.Credit < 0m ||
                (x.Debit > 0m && x.Credit > 0m) || (x.BaseDebit > 0m && x.BaseCredit > 0m)))
            return Invalid("The posted statutory payment journal must debit only the filing's exact payroll tax-control accounts and credit the registered bank GL for the reconciled amount.");

        return new(true, null, paymentJournal.Id, statementLine.Id);
    }
}
