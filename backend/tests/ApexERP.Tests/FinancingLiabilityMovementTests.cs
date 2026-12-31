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
