using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReportingReconciliationTests
{
    private static (List<TrialBalanceLine> TrialBalance, BalanceSheetResult BalanceSheet,
        IncomeStatementResult Income, StatementOfChangesInEquityResult Equity, CashFlowStatementResult CashFlow) BalancedPack()
    {
        var trialBalance = new List<TrialBalanceLine>
        {
            new("1000", "Cash", GlAccountType.Asset, 100m, 0m),
            new("2000", "Payables", GlAccountType.Liability, 0m, 40m),
            new("3000", "Retained Earnings", GlAccountType.Equity, 0m, 60m)
        };
        var balanceSheet = new BalanceSheetResult(100m, 40m, 60m,
            new() { trialBalance[0] }, new() { trialBalance[1] }, new() { trialBalance[2] });
        var income = new IncomeStatementResult(50m, 30m, 20m,
            new() { new("4000", "Revenue", GlAccountType.Income, 0m, 50m) },
            new() { new("5000", "Expense", GlAccountType.Expense, 30m, 0m) },
            new(), 0m, 20m);
        var equity = new StatementOfChangesInEquityResult(
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
            new() { new("Retained Earnings", 40m, 20m, 0m, 0m, 0m, 0m, 60m) }, 40m, 60m);
        var cashFlow = new CashFlowStatementResult(
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
            20m, new() { new("Depreciation", 5m) }, 25m,
            new() { new("Equipment", -10m) }, -10m,
            new() { new("Loan proceeds", 5m) }, 5m,
            20m, 30m, 50m, 0m);
        return (trialBalance, balanceSheet, income, equity, cashFlow);
    }

    [Fact]
    public void Evaluate_AllStatementsReconcile_WhenSchedulesCrossCastToLedger()
    {
        var pack = BalancedPack();

        var result = FinancialStatementReconciliationService.Evaluate(
            pack.TrialBalance, pack.BalanceSheet, pack.Income, pack.Equity, pack.CashFlow);

        Assert.True(result.IsReconciled);
        Assert.All(result.Checks, check => Assert.True(check.Passed, check.Code + ": " + check.Evidence));
    }

    [Fact]
    public void Evaluate_ReportsEveryFailedControl_WithoutChangingStatementValues()
    {
        var pack = BalancedPack();
        var incorrectBalanceSheet = pack.BalanceSheet with { TotalAssets = 101m };
        var incorrectCashFlow = pack.CashFlow with { ReconciliationDifference = 1m };
        var incorrectIncome = pack.Income with { NetProfit = 21m };

        var result = FinancialStatementReconciliationService.Evaluate(
            pack.TrialBalance, incorrectBalanceSheet, incorrectIncome, pack.Equity, incorrectCashFlow);

        Assert.False(result.IsReconciled);
        Assert.Contains(result.Checks, check => check.Code == "BS-001" && !check.Passed);
        Assert.Contains(result.Checks, check => check.Code == "BS-004" && !check.Passed);
        Assert.Contains(result.Checks, check => check.Code == "PL-003" && !check.Passed);
        Assert.Contains(result.Checks, check => check.Code == "CF-005" && !check.Passed);
        Assert.Equal(101m, incorrectBalanceSheet.TotalAssets);
        Assert.Equal(21m, incorrectIncome.NetProfit);
    }

    [Fact]
    public void Evaluate_FailsClosed_WhenCashFlowClassificationExceptionsRemain()
    {
        var pack = BalancedPack();
        var cashFlow = pack.CashFlow with
        {
            ClassificationExceptions = new() { "Journal J-1 has no cash-flow category." }
        };

        var result = FinancialStatementReconciliationService.Evaluate(
            pack.TrialBalance, pack.BalanceSheet, pack.Income, pack.Equity, cashFlow);

        Assert.False(result.IsReconciled);
        Assert.Contains(result.Checks, check => check.Code == "CF-006" && !check.Passed);
    }

    [Fact]
    public void Evaluate_FailsWhenMovementStatementsUseDifferentReportingPeriods()
    {
        var pack = BalancedPack();
        var mismatchedCashFlow = pack.CashFlow with
        {
            PeriodStart = new DateTime(2026, 1, 2)
        };

        var result = FinancialStatementReconciliationService.Evaluate(
            pack.TrialBalance, pack.BalanceSheet, pack.Income, pack.Equity, mismatchedCashFlow);

        Assert.False(result.IsReconciled);
        Assert.Contains(result.Checks, check => check.Code == "PER-001" && !check.Passed);
    }

    [Fact]
    public void Evaluate_UsesTheEffectiveIfrs18OperatingProfitStartingSubtotal()
    {
        var pack = BalancedPack();
        var cashFlow = pack.CashFlow with
        {
            OperatingProfitStartingPoint = 15m,
            OperatingProfitStartingPointLabel = "IFRS 18 operating profit or loss",
            OperatingAdjustments = new() { new("Income-tax expense add-back", 10m) }
        };

        var result = FinancialStatementReconciliationService.Evaluate(
            pack.TrialBalance, pack.BalanceSheet, pack.Income, pack.Equity, cashFlow);

        var operatingCheck = Assert.Single(result.Checks.Where(check => check.Code == "CF-001"));
        Assert.True(operatingCheck.Passed);
        Assert.Equal(0m, operatingCheck.Difference);
        Assert.Contains("IFRS 18 operating profit or loss", operatingCheck.Evidence);
    }

    [Fact]
    public void Evaluate_DoesNotRequireZeroBalanceAccountsOnThePresentedBalanceSheet()
    {
        var pack = BalancedPack();
        pack.TrialBalance.Add(new("1010", "Unused bank account", GlAccountType.Asset, 0m, 0m));
        pack.BalanceSheet = pack.BalanceSheet with
        {
            Assets = pack.BalanceSheet.Assets.Concat(new[]
            {
                new TrialBalanceLine("1010", "Unused bank account", GlAccountType.Asset, 0m, 0m)
            }).ToList()
        };

        var result = FinancialStatementReconciliationService.Evaluate(
            pack.TrialBalance, pack.BalanceSheet, pack.Income, pack.Equity, pack.CashFlow);

        Assert.True(result.Checks.Single(check => check.Code == "BS-005").Passed);
    }

    [Fact]
    public void Evaluate_Fails_WhenBalanceSheetOmitsAndSubstitutesLedgerAccountsEvenIfTotalsStillMatch()
    {
        var pack = BalancedPack();
        var substitutedAssets = pack.BalanceSheet with
        {
            Assets = new()
            {
                new TrialBalanceLine("1000", "Cash", GlAccountType.Asset, 99m, 0m),
                new TrialBalanceLine("9999", "Unmapped asset", GlAccountType.Asset, 1m, 0m)
            }
        };

        var result = FinancialStatementReconciliationService.Evaluate(
            pack.TrialBalance, substitutedAssets, pack.Income, pack.Equity, pack.CashFlow);

        Assert.Equal(100m, substitutedAssets.TotalAssets);
        Assert.Contains(result.Checks, check => check.Code == "BS-005" && !check.Passed);
        Assert.False(result.IsReconciled);
    }

    [Fact]
    public void Evaluate_Fails_WhenMovementStatementsUseDifferentReportingPeriods()
    {
        var pack = BalancedPack();
        var cashFlow = pack.CashFlow with
        {
            PeriodStart = new DateTime(2026, 2, 1)
        };

        var result = FinancialStatementReconciliationService.Evaluate(
            pack.TrialBalance, pack.BalanceSheet, pack.Income, pack.Equity, cashFlow);

        Assert.Contains(result.Checks, check => check.Code == "PER-001" && !check.Passed);
        Assert.False(result.IsReconciled);
    }
}
