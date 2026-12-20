namespace ApexERP.Application.Services;

public static class ScheduleLedgerReconciliation
{
    public static void ValidateMappings(IReadOnlyList<ScheduleLedgerMapping>? mappings,
        IReadOnlyList<(string Caption, decimal Amount)> amounts)
    {
        if (mappings == null || mappings.Count != amounts.Count || amounts.Count == 0 ||
            mappings.Any(m => m == null || string.IsNullOrWhiteSpace(m.Caption) ||
                m.AccountIds == null || m.AccountIds.Count == 0 || m.AccountIds.Any(id => id == Guid.Empty)) ||
            mappings.Select(m => m.Caption).Distinct(StringComparer.Ordinal).Count() != mappings.Count ||
            amounts.Select(a => a.Caption).Distinct(StringComparer.Ordinal).Count() != amounts.Count)
            throw new InvalidOperationException("Explicit, unique ledger mappings are required for every closing schedule balance.");
        var ids = mappings.SelectMany(m => m.AccountIds).ToArray();
        if (ids.Distinct().Count() != ids.Length ||
            amounts.Any(a => !mappings.Any(m => m.Caption == a.Caption)))
            throw new InvalidOperationException("Ledger mappings overlap or do not match the schedule captions.");
    }

    public static void RequireBalances(IReadOnlyList<ScheduleLedgerMapping> mappings,
        IReadOnlyList<(string Caption, decimal Amount)> amounts,
        IReadOnlyDictionary<Guid, (decimal Debit, decimal Credit)> balances)
    {
        ValidateMappings(mappings, amounts);
        foreach (var amount in amounts)
        {
            var mapping = mappings.Single(m => m.Caption == amount.Caption);
            var ledger = mapping.AccountIds.Where(balances.ContainsKey).Sum(id =>
                mapping.CreditBalance ? balances[id].Credit - balances[id].Debit :
                    balances[id].Debit - balances[id].Credit);
            if (Math.Abs(ledger - amount.Amount) > 0.01m)
                throw new InvalidOperationException($"Ledger mismatch for {amount.Caption}: schedule {amount.Amount}, posted ledger {ledger}.");
        }
    }
}
