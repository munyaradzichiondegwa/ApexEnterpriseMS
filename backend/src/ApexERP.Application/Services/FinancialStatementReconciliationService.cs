using ApexERP.Domain.Common;
using ApexERP.Application.Services;

namespace ApexERP.Application.Services;

public sealed record ReportingReconciliationCheck(
    string Code,
    string Description,
    decimal Difference,
    bool Passed,
    string Evidence);

public sealed record FinancialStatementReconciliationResult(
    bool IsReconciled,
    IReadOnlyList<ReportingReconciliationCheck> Checks);

/// <summary>
/// Cross-casts the published statement schedules against their ledger-derived source totals.
/// A failed check is surfaced as an exception to report issuance; values are never silently
/// adjusted to force a statement to balance.
/// </summary>
public static class FinancialStatementReconciliationService
{
    public static FinancialStatementReconciliationResult Evaluate(
        IReadOnlyList<TrialBalanceLine> trialBalance,
        BalanceSheetResult balanceSheet,
        IncomeStatementResult incomeStatement,
        StatementOfChangesInEquityResult equity,
        CashFlowStatementResult cashFlow)
    {
        var checks = new List<ReportingReconciliationCheck>();

        Add("TB-001", "Trial balance debits equal credits",
            Sum(trialBalance.Sum(x => x.Debit) - trialBalance.Sum(x => x.Credit)),
            "Posted and reversed journal-line balances at the reporting date.");

        var statementPeriodsMatch = equity.PeriodStart.Date == cashFlow.PeriodStart.Date &&
            equity.PeriodEnd.Date == cashFlow.PeriodEnd.Date &&
            equity.PeriodStart.Date <= equity.PeriodEnd.Date &&
            cashFlow.PeriodStart.Date <= cashFlow.PeriodEnd.Date;
        checks.Add(new ReportingReconciliationCheck(
            "PER-001", "Cash-flow and changes-in-equity reporting periods agree",
            statementPeriodsMatch ? 0m : 1m, statementPeriodsMatch,
            statementPeriodsMatch
                ? "Both movement statements cover the same valid reporting period."
                : "The cash-flow and changes-in-equity statements have different or invalid reporting-period boundaries."));

        Add("BS-001", "Statement of financial position assets cross-cast",
            Sum(balanceSheet.TotalAssets - balanceSheet.Assets.Sum(x => x.Debit - x.Credit)),
            "Presented asset lines equal the statement total.");
        Add("BS-002", "Statement of financial position liabilities cross-cast",
            Sum(balanceSheet.TotalLiabilities - balanceSheet.Liabilities.Sum(x => x.Credit - x.Debit)),
            "Presented liability lines equal the statement total.");
        Add("BS-003", "Statement of financial position equity cross-cast",
            Sum(balanceSheet.TotalEquity - balanceSheet.Equity.Sum(x => x.Credit - x.Debit)),
            "Presented equity lines, including unclosed earnings, equal the statement total.");
        Add("BS-004", "Accounting equation",
            Sum(balanceSheet.TotalAssets - balanceSheet.TotalLiabilities - balanceSheet.TotalEquity),
            "Assets equal liabilities plus equity.");

        var expectedBalanceSheetLines = trialBalance
            .Where(x => x.Type is GlAccountType.Asset or GlAccountType.Liability or GlAccountType.Equity)
            .Where(x => x.Debit != 0m || x.Credit != 0m)
            .GroupBy(x => x.Code, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.Ordinal);
        var presentedBalanceSheetLines = balanceSheet.Assets.Where(x => x.Debit != 0m || x.Credit != 0m)
            .Select(x => (Line: x, Section: GlAccountType.Asset))
            .Concat(balanceSheet.Liabilities.Where(x => x.Debit != 0m || x.Credit != 0m)
                .Select(x => (Line: x, Section: GlAccountType.Liability)))
            .Concat(balanceSheet.Equity.Where(x => x.Debit != 0m || x.Credit != 0m)
                .Select(x => (Line: x, Section: GlAccountType.Equity)))
            .GroupBy(x => x.Line.Code, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.Ordinal);
        var balanceSheetCodes = expectedBalanceSheetLines.Keys.Union(
            presentedBalanceSheetLines.Keys, StringComparer.Ordinal);
        var accountLineMismatches = balanceSheetCodes.Count(code =>
        {
            if (!expectedBalanceSheetLines.TryGetValue(code, out var expected) ||
                !presentedBalanceSheetLines.TryGetValue(code, out var presented) ||
                expected.Count != 1 || presented.Count != 1)
                return true;
            var source = expected[0];
            var output = presented[0];
            return source.Type != output.Section || source.Type != output.Line.Type ||
                Math.Abs(source.Debit - output.Line.Debit) > 0.000001m ||
                Math.Abs(source.Credit - output.Line.Credit) > 0.000001m;
        });
        checks.Add(new ReportingReconciliationCheck(
            "BS-005", "Balance-sheet account lines agree to the trial balance",
            accountLineMismatches, accountLineMismatches == 0,
            accountLineMismatches == 0
                ? "Every non-zero asset, liability and equity GL account appears exactly once in its correct statement section with its ledger balance."
                : $"{accountLineMismatches} GL account line(s) are missing, duplicated, misclassified or differ from their trial-balance balances."));

        Add("PL-001", "Income statement income lines cross-cast",
            Sum(incomeStatement.TotalIncome - incomeStatement.IncomeLines.Sum(x => x.Credit - x.Debit)),
            "Income statement lines equal total income.");
        Add("PL-002", "Income statement expense lines cross-cast",
            Sum(incomeStatement.TotalExpense - incomeStatement.ExpenseLines.Sum(x => x.Debit - x.Credit)),
            "Expense statement lines equal total expenses.");
        Add("PL-003", "Net profit or loss calculation",
            Sum(incomeStatement.NetProfit - incomeStatement.TotalIncome + incomeStatement.TotalExpense),
            "Net profit or loss equals income less expenses.");
        Add("OCI-001", "Other comprehensive income cross-cast",
            Sum(incomeStatement.TotalOci - incomeStatement.OciLines.Sum(x => x.Amount)),
            "OCI lines equal total other comprehensive income.");
        Add("OCI-002", "Total comprehensive income calculation",
            Sum(incomeStatement.TotalComprehensiveIncome - incomeStatement.NetProfit - incomeStatement.TotalOci),
            "Total comprehensive income equals net profit or loss plus OCI.");

        Add("EQ-001", "Statement of changes in equity account cross-cast",
            Sum(equity.TotalClosing - equity.Accounts.Sum(x => x.ClosingBalance)),
            "Closing balances across all presented equity accounts equal the statement total.");
        Add("EQ-002", "Statement of changes in equity agrees to financial position",
            Sum(equity.TotalClosing - balanceSheet.TotalEquity),
            "Statement of changes in equity closing balance equals balance-sheet equity.");

        Add("CF-001", "Operating cash-flow detail cross-cast",
            Sum(cashFlow.NetCashFromOperating - cashFlow.OperatingProfitStartingPoint - cashFlow.OperatingAdjustments.Sum(x => x.Amount)),
            $"{cashFlow.OperatingProfitStartingPointLabel} plus disclosed operating adjustments equals net operating cash flow.");
        Add("CF-002", "Investing cash-flow detail cross-cast",
            Sum(cashFlow.NetCashFromInvesting - cashFlow.InvestingActivities.Sum(x => x.Amount)),
            "Investing cash-flow lines equal the investing subtotal.");
        Add("CF-003", "Financing cash-flow detail cross-cast",
            Sum(cashFlow.NetCashFromFinancing - cashFlow.FinancingActivities.Sum(x => x.Amount)),
            "Financing cash-flow lines equal the financing subtotal.");
        Add("CF-004", "Net movement in cash cross-cast",
            Sum(cashFlow.NetIncreaseInCash - cashFlow.NetCashFromOperating - cashFlow.NetCashFromInvesting
                - cashFlow.NetCashFromFinancing - cashFlow.FxEffectOnCash),
            "Operating, investing, financing and FX effects equal the net movement in cash.");
        Add("CF-005", "Cash-flow statement agrees to cash-equivalent ledger balances",
            Sum(cashFlow.ReconciliationDifference),
            "Opening cash plus net movement in cash equals closing cash and cash equivalents.");

        var exceptionCount = cashFlow.ClassificationExceptions.Count;
        checks.Add(new ReportingReconciliationCheck(
            "CF-006", "Cash-flow classification exceptions",
            exceptionCount, exceptionCount == 0,
            exceptionCount == 0 ? "No unclassified cash-flow movements were identified."
                : string.Join(" | ", cashFlow.ClassificationExceptions)));

        return new FinancialStatementReconciliationResult(checks.All(x => x.Passed), checks);

        void Add(string code, string description, decimal difference, string evidence)
        {
            var passed = difference == 0m;
            checks.Add(new ReportingReconciliationCheck(code, description, difference, passed, evidence));
        }
    }

    private static decimal Sum(decimal value) => Math.Round(value, 6, MidpointRounding.AwayFromZero);
}
