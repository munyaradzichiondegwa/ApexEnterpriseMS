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

    [Fact]
    public void Unconverted_foreign_currency_payment_does_not_suppress_functional_currency_payments_in_the_same_line_item()
    {
        var amount = SupplierFinanceDisclosureEvidence.SumFunctionalCurrencyProviderPayments(
            "USD",
            new[]
            {
                (InvoiceCurrency: "USD", Amount: 125m),
                (InvoiceCurrency: "ZWL", Amount: 25m),
                (InvoiceCurrency: "usd", Amount: 50m)
            });

        Assert.Equal(175m, amount);
    }

    [Fact]
    public void Foreign_currency_provider_payments_are_withheld_from_functional_currency_totals()
    {
        Assert.Equal(0m, SupplierFinanceDisclosureEvidence.SumFunctionalCurrencyProviderPayments(
            "USD", new[] { (InvoiceCurrency: "ZWL", Amount: 25m) }));
    }

    [Fact]
    public void Provider_payment_must_not_predate_invoice_or_arrangement()
    {
        var invoice = new System.DateTime(2026, 5, 10);
        var arrangement = new System.DateTime(2026, 6, 1);
        Assert.True(SupplierFinanceDisclosureEvidence.PaymentPredatesInvoiceOrArrangement(
            new System.DateTime(2026, 5, 9), invoice, arrangement));
        Assert.True(SupplierFinanceDisclosureEvidence.PaymentPredatesInvoiceOrArrangement(
            new System.DateTime(2026, 5, 31), invoice, arrangement));
        Assert.True(SupplierFinanceDisclosureEvidence.PaymentPredatesInvoiceOrArrangement(
            new System.DateTime(2026, 6, 1), new System.DateTime(2026, 6, 2), arrangement));
        Assert.False(SupplierFinanceDisclosureEvidence.PaymentPredatesInvoiceOrArrangement(
            new System.DateTime(2026, 6, 1), invoice, arrangement));
    }

    [Fact]
    public void Comparable_payment_due_dates_exclude_unrelated_suppliers()
    {
        var supplierA = System.Guid.NewGuid();
        var supplierB = System.Guid.NewGuid();
        var supplierC = System.Guid.NewGuid();
        var dates = SupplierFinanceDisclosureEvidence.ComparableSupplierDueDates(
            new[]
            {
                (SupplierId: supplierA, DueDate: new System.DateTime(2026, 3, 10)),
                (SupplierId: supplierB, DueDate: new System.DateTime(2026, 3, 20)),
                (SupplierId: supplierC, DueDate: new System.DateTime(2026, 3, 30))
            },
            new[] { supplierA, supplierB });

        Assert.Equal(2, dates.Count);
        Assert.Contains(new System.DateTime(2026, 3, 10), dates);
        Assert.Contains(new System.DateTime(2026, 3, 20), dates);
        Assert.DoesNotContain(new System.DateTime(2026, 3, 30), dates);
    }
}
