using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class ZimbabweDswtApPaymentReconciliationValidatorTests
{
    private static ZimbabweDswtApPaymentEvidence Valid(
        decimal amount = 100m,
        string currency = "USD",
        string supplier = "Foreign Cloud Ltd",
        bool hasBank = true,
        string? bankCurrency = "USD",
        bool posted = true) =>
        new(amount, currency, supplier, hasBank, bankCurrency, posted);

    [Fact]
    public void Accepts_gross_ap_payment_and_does_not_compare_to_supplier_net_remittance()
    {
        ZimbabweDswtApPaymentReconciliationValidator.EnsureValid(
            100m, "USD", "Foreign Cloud Ltd", Valid());
    }

    [Fact]
    public void Rejects_net_supplier_remittance_as_the_ap_settlement_amount()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtApPaymentReconciliationValidator.EnsureValid(
                100m, "USD", "Foreign Cloud Ltd", Valid(amount: 84.50m)));
        Assert.Contains("gross payment", error.Message);
    }

    [Fact]
    public void Rejects_currency_mismatch()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtApPaymentReconciliationValidator.EnsureValid(
                100m, "USD", "Foreign Cloud Ltd", Valid(currency: "ZWL")));
    }

    [Fact]
    public void Rejects_supplier_mismatch()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtApPaymentReconciliationValidator.EnsureValid(
                100m, "USD", "Foreign Cloud Ltd", Valid(supplier: "Different Supplier")));
    }

    [Fact]
    public void Requires_originating_bank_account()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtApPaymentReconciliationValidator.EnsureValid(
                100m, "USD", "Foreign Cloud Ltd", Valid(hasBank: false)));
    }

    [Fact]
    public void Requires_bank_account_currency_to_match_payment()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtApPaymentReconciliationValidator.EnsureValid(
                100m, "USD", "Foreign Cloud Ltd", Valid(bankCurrency: "ZWL")));
    }

    [Fact]
    public void Requires_posted_gl_journal()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtApPaymentReconciliationValidator.EnsureValid(
                100m, "USD", "Foreign Cloud Ltd", Valid(posted: false)));
    }
}


public sealed class ZimbabweTaxpayerTinValidatorTests
{
    [Theory]
    [InlineData("1234567890")]
    [InlineData("TIN-123456")]
    [InlineData(" ZW/123 456 ")]
    [InlineData("AB12-CD/34")]
    [InlineData("TIN.123")]
    public void Accepts_non_blank_tin_values_without_assuming_an_undocumented_format(string tin)
    {
        Assert.True(ZimbabweTaxpayerTinValidator.IsValid(tin));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Rejects_missing_tin_values(string? tin)
    {
        Assert.False(ZimbabweTaxpayerTinValidator.IsValid(tin));
    }

    [Fact]
    public void Rejects_tin_longer_than_forty_characters()
    {
        Assert.False(ZimbabweTaxpayerTinValidator.IsValid(new string('A', 41)));
    }

    [Fact]
    public void Accepts_tin_at_maximum_length()
    {
        Assert.True(ZimbabweTaxpayerTinValidator.IsValid(new string('A', 40)));
    }

    [Fact]
    public void Rejects_control_characters()
    {
        Assert.False(ZimbabweTaxpayerTinValidator.IsValid("TIN\n123"));
    }
}

public sealed class ZimbabweDswtRemittanceValidatorTests
{
    private static ZimbabweDswtMonthlyReturnSummary Summary(decimal tax = 15.50m, int count = 1) =>
        new("TIN-123", "Example Company", 2026, 11, "USD",
            100m, 100m, tax, 84.50m, 0m, tax, count);

    private static ZimbabweDswtFiling Filing(
        ZimbabweDswtFilingStatus status = ZimbabweDswtFilingStatus.PaymentConfirmed,
        decimal paymentAmount = 15.50m,
        string paymentReference = "ZIMRA-PAY-001",
        string paymentEvidence = "BANK-EVIDENCE-001")
    {
        var summary = Summary();
        var payload = System.Text.Json.JsonSerializer.Serialize(summary);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        return new ZimbabweDswtFiling
        {
            TaxYear = 2026,
            TaxPeriod = 11,
            ReturnVersion = 1,
            TaxpayerTin = summary.TaxpayerTin,
            TaxpayerName = summary.TaxpayerName,
            Currency = "USD",
            TaxableIncome = summary.TaxableIncome,
            TaxAmount = summary.CalculatedTaxAmount,
            PaymentCount = summary.PaymentCount,
            PayloadJson = payload,
            PayloadSha256 = hash,
            IdempotencyKey = "idempotency",
            Status = status,
            PaymentConfirmedAt = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc),
            PaymentReference = paymentReference,
            PaymentAmount = paymentAmount,
            PaymentCurrency = "USD",
            PaymentEvidenceReference = paymentEvidence
        };
    }

    [Fact]
    public void Accepts_full_monthly_liability_with_payment_confirmed_filing_and_matching_evidence()
    {
        ZimbabweDswtRemittanceValidator.EnsureValid(
            Filing(), Summary(), new DateTime(2026, 12, 15, 11, 0, 0, DateTimeKind.Utc),
            "BANK-EVIDENCE-001");
    }

    [Fact]
    public void Rejects_remittance_without_payment_confirmed_filing()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtRemittanceValidator.EnsureValid(
                Filing(status: ZimbabweDswtFilingStatus.Acknowledged), Summary(),
                new DateTime(2026, 12, 15, 11, 0, 0, DateTimeKind.Utc), "BANK-EVIDENCE-001"));
        Assert.Contains("payment-confirmed", error.Message);
    }

    [Fact]
    public void Rejects_partial_or_mismatched_monthly_tax_payment()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtRemittanceValidator.EnsureValid(
                Filing(paymentAmount: 10m), Summary(),
                new DateTime(2026, 12, 15, 11, 0, 0, DateTimeKind.Utc), "BANK-EVIDENCE-001"));
        Assert.Contains("full current monthly", error.Message);
    }

    [Fact]
    public void Rejects_unrelated_remittance_evidence_reference()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtRemittanceValidator.EnsureValid(
                Filing(), Summary(), new DateTime(2026, 12, 15, 11, 0, 0, DateTimeKind.Utc),
                "UNRELATED-REFERENCE"));
        Assert.Contains("evidence reference", error.Message);
    }

    [Fact]
    public void Rejects_changed_register_after_return_snapshot_was_paid()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtRemittanceValidator.EnsureValid(
                Filing(), Summary(count: 2),
                new DateTime(2026, 12, 15, 11, 0, 0, DateTimeKind.Utc), "BANK-EVIDENCE-001"));
        Assert.Contains("snapshot", error.Message);
    }

    [Fact]
    public void Rejects_tampered_filing_payload()
    {
        var filing = Filing();
        filing.PayloadJson += " ";
        var error = Assert.Throws<InvalidOperationException>(() =>
            ZimbabweDswtRemittanceValidator.EnsureValid(
                filing, Summary(), new DateTime(2026, 12, 15, 11, 0, 0, DateTimeKind.Utc),
                "BANK-EVIDENCE-001"));
        Assert.Contains("SHA-256", error.Message);
    }
}
