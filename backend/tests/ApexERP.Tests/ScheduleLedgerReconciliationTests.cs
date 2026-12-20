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
    [Fact]
    public void Fair_value_hierarchy_maps_asset_and_liability_positions_to_separate_normal_balance_accounts()
    {
        var levelTwoAsset = Guid.NewGuid();
        var levelTwoLiability = Guid.NewGuid();
        var levelThreeAsset = Guid.NewGuid();
        var mappings = new[]
        {
            new ScheduleLedgerMapping("Fair value hierarchy level 1 assets", new[] { Guid.NewGuid() }, false),
            new ScheduleLedgerMapping("Fair value hierarchy level 1 liabilities", new[] { Guid.NewGuid() }, true),
            new ScheduleLedgerMapping("Fair value hierarchy level 2 assets", new[] { levelTwoAsset }, false),
            new ScheduleLedgerMapping("Fair value hierarchy level 2 liabilities", new[] { levelTwoLiability }, true),
            new ScheduleLedgerMapping("Fair value hierarchy level 3 assets", new[] { levelThreeAsset }, false),
            new ScheduleLedgerMapping("Fair value hierarchy level 3 liabilities", new[] { Guid.NewGuid() }, true)
        };
        var amounts = new (string Caption, decimal Amount)[]
        {
            ("Fair value hierarchy level 1 assets", 0m),
            ("Fair value hierarchy level 1 liabilities", 0m),
            ("Fair value hierarchy level 2 assets", 30m),
            ("Fair value hierarchy level 2 liabilities", 10m),
            ("Fair value hierarchy level 3 assets", 20m),
            ("Fair value hierarchy level 3 liabilities", 0m)
        };
        var balances = new Dictionary<Guid, (decimal Debit, decimal Credit)>
        {
            [levelTwoAsset] = (30m, 0m),
            [levelTwoLiability] = (0m, 10m),
            [levelThreeAsset] = (20m, 0m)
        };

        ScheduleLedgerReconciliation.RequireBalances(mappings, amounts, balances);
    }

}
