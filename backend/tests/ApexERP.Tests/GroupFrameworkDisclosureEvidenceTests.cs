using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class GroupFrameworkDisclosureEvidenceTests
{
    [Fact]
    public void Financial_instrument_disclosure_counts_real_ageing_rows_without_claiming_ECL_or_risk_completeness()
    {
        var receivables = new List<(Guid CustomerId, string CustomerName, decimal Current,
            decimal Days30, decimal Days60, decimal Days90Plus, decimal Total)>
        {
            (Guid.NewGuid(), "Customer A", 100m, 20m, 0m, 0m, 120m)
        };
        var payables = new List<(Guid SupplierId, string SupplierName, decimal Current,
            decimal Days30, decimal Days60, decimal Days90Plus, decimal Total)>
        {
            (Guid.NewGuid(), "Supplier A", 60m, 10m, 5m, 0m, 75m)
        };
        var notes = new NotesToFinancialStatementsResult(
            "Accrual basis", [], [], receivables, payables, [], [], [], []);

        var evidence = Resolve(notes, "IFRS-7-9-FINANCIAL-INSTRUMENTS");

        Assert.Equal(2, evidence.Count);
        Assert.Contains("1 receivables-ageing row(s)", evidence.Status, StringComparison.Ordinal);
        Assert.Contains("1 payables-ageing row(s)", evidence.Status, StringComparison.Ordinal);
        Assert.Contains("not an expected-credit-loss model", evidence.Status, StringComparison.Ordinal);
        Assert.Contains("does not establish instrument classification", evidence.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void Lease_tax_and_actuarial_disclosures_do_not_inherit_unrelated_GL_or_payroll_evidence()
    {
        var notes = new NotesToFinancialStatementsResult(
            "Accrual basis", [], [], new List<(Guid, string, decimal, decimal, decimal, decimal, decimal)>(),
            new List<(Guid, string, decimal, decimal, decimal, decimal, decimal)>(), [], [], [], []);

        var lease = Resolve(notes, "IFRS-16-LEASES");
        var tax = Resolve(notes, "IAS-12-INCOME-TAX");
        var benefits = Resolve(notes, "IAS-19-EMPLOYEE-BENEFITS");

        Assert.Equal(0, lease.Count);
        Assert.Contains("lease liability", lease.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, tax.Count);
        Assert.Contains("temporary-difference", tax.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, benefits.Count);
        Assert.Contains("actuarial valuation", benefits.Status, StringComparison.OrdinalIgnoreCase);
    }

    private static (int Count, string Status) Resolve(NotesToFinancialStatementsResult notes, string code)
    {
        var method = typeof(GroupFinancialStatementPackService).GetMethod(
            "ResolveEntityDisclosureEvidence",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        var result = method!.Invoke(null, new object[] { notes, code });
        Assert.NotNull(result);
        var resultType = result!.GetType();
        return (
            (int)resultType.GetField("Item1")!.GetValue(result)!,
            (string)resultType.GetField("Item2")!.GetValue(result)!
        );
    }
}
