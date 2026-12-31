using ApexERP.Domain.Common;

namespace ApexERP.Application.Services;

internal sealed record CashFlowActivityAllocationResult(
    bool IsValid,
    decimal Difference,
    IReadOnlyDictionary<CashFlowCategory, decimal> Amounts,
    string? Exception);

/// <summary>
/// Allocates one balanced journal's cash movement across its explicit IAS 7 counterpart
/// categories. A single journal may legitimately contain operating, investing and financing
/// components; unclassified counterpart lines or an out-of-balance allocation fail closed.
/// </summary>
internal static class CashFlowActivityAllocationService
{
    internal static CashFlowActivityAllocationResult Resolve(
        IEnumerable<(CashFlowCategory? Category, decimal Debit, decimal Credit)> counterpartLines,
        decimal cashMovement)
    {
        var lines = counterpartLines.ToList();
        if (lines.Count == 0)
            return new(false, cashMovement, new Dictionary<CashFlowCategory, decimal>(),
                "The cash journal has no counterpart lines to support an activity allocation.");

        if (lines.Any(x => x.Category is not
            (CashFlowCategory.Operating or CashFlowCategory.Investing or CashFlowCategory.Financing)))
            return new(false, cashMovement, new Dictionary<CashFlowCategory, decimal>(),
                "At least one cash-journal counterpart has no explicit operating, investing or financing classification.");

        var amounts = lines.GroupBy(x => x.Category!.Value)
            .ToDictionary(group => group.Key,
                group => group.Sum(line => line.Credit - line.Debit));
        var difference = Math.Round(amounts.Values.Sum() - cashMovement, 6,
            MidpointRounding.AwayFromZero);
        if (difference != 0m)
            return new(false, difference, amounts,
                "Classified counterpart amounts do not reconcile to the journal's net cash movement.");

        return new(true, 0m, amounts, null);
    }
}
