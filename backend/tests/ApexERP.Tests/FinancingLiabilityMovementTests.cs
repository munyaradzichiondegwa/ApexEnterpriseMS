using ApexERP.Domain.Common;
using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public class FinancingLiabilityMovementTests
{
    [Fact]
    public void Offsetting_non_cash_movements_still_require_explanation()
    {
        var movement = new FinancingLiabilityMovementLine(
            "2100", "Borrowings", 100m, 0m, 0m, 0m, 100m, 0m,
            new[] { "Journal A", "Journal B" });
        Assert.True(movement.IsReconciled);
        Assert.True(movement.RequiresOtherChangeExplanation);
    }

    [Fact]
    public void No_non_cash_source_movements_require_no_other_change_explanation()
    {
        var movement = new FinancingLiabilityMovementLine(
            "2100", "Borrowings", 100m, 0m, 0m, 0m, 100m, 0m,
            System.Array.Empty<string>());
        Assert.False(movement.RequiresOtherChangeExplanation);
    }

    [Fact]
    public void Mixed_classified_cash_journal_allocates_financing_liability_without_unallocated_flag()
    {
        var cash = System.Guid.NewGuid();
        var loan = System.Guid.NewGuid();
        var expense = System.Guid.NewGuid();
        var allocated = FinancingJournalEvidence.ResolveAllocatedFinancingLiabilityAccounts(
            new[]
            {
                (cash, CashFlowCategory.NotApplicable, 100m, 0m),
                (loan, CashFlowCategory.Financing, 0m, 90m),
                (expense, CashFlowCategory.Operating, 0m, 10m)
            }, new System.Collections.Generic.HashSet<System.Guid> { cash });

        Assert.Contains(loan, allocated);
        Assert.DoesNotContain(expense, allocated);
    }

    [Fact]
    public void Mixed_cash_journal_with_unclassified_counterpart_is_not_allocated()
    {
        var cash = System.Guid.NewGuid();
        var loan = System.Guid.NewGuid();
        var unknown = System.Guid.NewGuid();
        var allocated = FinancingJournalEvidence.ResolveAllocatedFinancingLiabilityAccounts(
            new[]
            {
                (cash, CashFlowCategory.NotApplicable, 100m, 0m),
                (loan, CashFlowCategory.Financing, 0m, 90m),
                (unknown, CashFlowCategory.NotApplicable, 0m, 10m)
            }, new System.Collections.Generic.HashSet<System.Guid> { cash });

        Assert.Empty(allocated);
    }

    [Fact]
    public void Unallocated_financing_movement_blocks_reconciliation_even_without_ambiguous_cash_reference()
    {
        var movement = new FinancingLiabilityMovementLine(
            "2100", "Borrowings", 100m, 0m, 0m, 0m, 100m, 0m,
            System.Array.Empty<string>())
        {
            UnallocatedChanges = 15m
        };

        Assert.False(movement.IsReconciled);
    }

    [Fact]
    public void Mixed_cash_journal_blocks_reconciliation_even_when_totals_balance()
    {
        var movement = new FinancingLiabilityMovementLine(
            "2100", "Borrowings", 100m, 0m, 0m, -20m, 80m, 0m,
            System.Array.Empty<string>())
        {
            UnallocatedChanges = -20m,
            AmbiguousCashSourceReferences = new[] { "J-001" }
        };
        Assert.False(movement.IsReconciled);
        Assert.False(movement.RequiresOtherChangeExplanation);
        Assert.Equal(-20m, movement.UnallocatedChanges);
    }

}
