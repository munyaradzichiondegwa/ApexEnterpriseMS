using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public class SupplierFinanceDisclosureEvidenceTests
{
    [Fact]
    public void Functional_currency_provider_payments_are_eligible_for_aggregation()
    {
        Assert.False(SupplierFinanceDisclosureEvidence.HasUnconvertedForeignCurrencyProviderPayments(
            "USD",
            new[] { (InvoiceCurrency: "USD", Amount: 125m), (InvoiceCurrency: "usd", Amount: 25m) }));
    }

    [Fact]
    public void Foreign_currency_provider_payments_require_conversion_evidence()
    {
        Assert.True(SupplierFinanceDisclosureEvidence.HasUnconvertedForeignCurrencyProviderPayments(
            "USD",
            new[] { (InvoiceCurrency: "USD", Amount: 125m), (InvoiceCurrency: "ZWL", Amount: 25m) }));
    }

    [Fact]
    public void Zero_value_foreign_currency_rows_do_not_create_false_conversion_exceptions()
    {
        Assert.False(SupplierFinanceDisclosureEvidence.HasUnconvertedForeignCurrencyProviderPayments(
            "USD",
            new[] { (InvoiceCurrency: "ZWL", Amount: 0m) }));
    }

    [Fact]
    public void Missing_functional_currency_is_rejected()
    {
        Assert.Throws<System.ArgumentException>(() =>
            SupplierFinanceDisclosureEvidence.HasUnconvertedForeignCurrencyProviderPayments(
                " ",
                System.Array.Empty<(string InvoiceCurrency, decimal Amount)>()));
    }
}
