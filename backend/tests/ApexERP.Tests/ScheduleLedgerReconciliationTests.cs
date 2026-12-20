using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class ScheduleLedgerReconciliationTests
{
    [Fact]
    public void Reconciles_debit_and_credit_balances_without_netting_across_captions()
    {
        var asset = Guid.NewGuid(); var liability = Guid.NewGuid();
        var mappings = new[] {
            new ScheduleLedgerMapping("Asset", new[] { asset }, false),
            new ScheduleLedgerMapping("Liability", new[] { liability }, true)
        };
        var amounts = new (string Caption, decimal Amount)[] { ("Asset", 90), ("Liability", 70) };
        var balances = new Dictionary<Guid, (decimal Debit, decimal Credit)> {
            [asset] = (100, 10), [liability] = (20, 90)
        };
        ScheduleLedgerReconciliation.RequireBalances(mappings, amounts, balances);
        Assert.Throws<InvalidOperationException>(() => ScheduleLedgerReconciliation.RequireBalances(
            mappings, new (string, decimal)[] { ("Asset", 91), ("Liability", 70) }, balances));
    }

    [Fact]
    public void Rejects_missing_overlapping_and_unmatched_mappings()
    {
        var id = Guid.NewGuid();
        var amounts = new (string Caption, decimal Amount)[] { ("A", 0), ("B", 0) };
        Assert.Throws<InvalidOperationException>(() => ScheduleLedgerReconciliation.ValidateMappings(null, amounts));
        Assert.Throws<InvalidOperationException>(() => ScheduleLedgerReconciliation.ValidateMappings(new[] {
            new ScheduleLedgerMapping("A", new[] { id }, false),
            new ScheduleLedgerMapping("B", new[] { id }, true) }, amounts));
        Assert.Throws<InvalidOperationException>(() => ScheduleLedgerReconciliation.ValidateMappings(new[] {
            new ScheduleLedgerMapping("A", new[] { id }, false),
            new ScheduleLedgerMapping("C", new[] { Guid.NewGuid() }, true) }, amounts));
    }
}
