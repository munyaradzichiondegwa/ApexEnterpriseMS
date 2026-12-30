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
