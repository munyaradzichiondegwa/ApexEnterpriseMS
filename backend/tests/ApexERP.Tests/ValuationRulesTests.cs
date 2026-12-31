using ApexERP.Domain.Controls;
using Xunit;

namespace ApexERP.Tests;

public sealed class ValuationRulesTests
{
    [Theory]
    [InlineData("SUP-001/2026", "sup1/2026")]
    [InlineData("000-INV-0007", "INV7")]
    public void Supplier_invoice_normalization_ignores_punctuation_case_and_numeric_leading_zeroes(
        string first, string second)
    {
        Assert.Equal(
            ValuationRules.NormaliseInvoiceNo(first),
            ValuationRules.NormaliseInvoiceNo(second));
    }

    [Fact]
    public void Supplier_invoice_normalization_preserves_internal_zero_segments_and_rejects_all_zero_identifiers()
    {
        Assert.NotEqual(
            ValuationRules.NormaliseInvoiceNo("A000B"),
            ValuationRules.NormaliseInvoiceNo("AB"));
        Assert.Equal(string.Empty, ValuationRules.NormaliseInvoiceNo("000"));
    }
    [Theory]
    [InlineData(10d, 5d, 3d, 1d, 30d)]
    [InlineData(10d, 5d, 1d, 2d, 50d)]
    [InlineData(10d, 5d, 0d, 9d, 50d)]
    public void IAS2_NRV_write_down_uses_non_negative_NRV_and_never_exceeds_carrying_cost(
        double quantity, double unitCost, double sellingPrice, double costsToSell, double expectedWriteDown)
    {
        var result = ValuationRules.NrvWriteDown(
            (decimal)quantity, (decimal)unitCost, (decimal)sellingPrice, (decimal)costsToSell);

        Assert.Equal(Math.Max(0m, (decimal)sellingPrice - (decimal)costsToSell), result.NrvPerUnit);
        Assert.Equal((decimal)expectedWriteDown, result.WriteDown);
        Assert.InRange(result.WriteDown, 0m, (decimal)quantity * (decimal)unitCost);
    }

    [Fact]
    public void IAS2_NRV_write_down_uses_six_decimal_ledger_precision()
    {
        var result = ValuationRules.NrvWriteDown(3m, 1m, 0.9999995m, 0m);
        Assert.Equal(0.000002m, result.WriteDown);
    }

    [Theory]
    [InlineData(-1d, 1d, 1d, 0d)]
    [InlineData(1d, -1d, 1d, 0d)]
    [InlineData(1d, 1d, -1d, 0d)]
    [InlineData(1d, 1d, 1d, -1d)]
    public void IAS2_NRV_write_down_rejects_negative_inputs(
        double quantity, double unitCost, double sellingPrice, double costsToSell)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ValuationRules.NrvWriteDown((decimal)quantity, (decimal)unitCost,
                (decimal)sellingPrice, (decimal)costsToSell));
    }

    [Fact]
    public void Amount_date_duplicate_heuristic_does_not_compare_raw_amounts_across_currencies()
    {
        var date = new DateTime(2026, 12, 20);

        Assert.True(ValuationRules.LikelyDuplicate(
            "SUP-100", 100m, "USD", date, "SUP-101", 100m, "usd", date));
        Assert.False(ValuationRules.LikelyDuplicate(
            "SUP-100", 100m, "USD", date, "SUP-101", 100m, "ZWG", date));
        Assert.True(ValuationRules.LikelyDuplicate(
            "SUP-100", 100m, "USD", date, "sup100", 900m, "ZWG", date));
    }

}
