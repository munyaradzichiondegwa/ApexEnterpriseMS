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
}
