using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ZimbabweElectronicCommerceTaxRegisterTests
{
    [PostgresFact]
    public async Task Foreign_operator_ecot_return_tracks_representative_filing_and_early_payment_separately()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "ECOT Operator Representative",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var register = new ZimbabweElectronicCommerceTaxRegisterService(ctx, audit);
        var filings = new ZimbabweElectronicCommerceFilingWorkflowService(ctx, register, audit);

        var operatorProfile = await register.CreateOperatorAsync(companyId,
            new ZimbabweEcotOperatorRequest(
                "Foreign Digital Platform Ltd", "GB", "ECOT-OP-001",
                ZimbabweDigitalOperatorKind.ElectronicCommerceOperator, "Companies registry extract and domicile evidence"));

        var revenue = await register.RecordRevenueAsync(companyId, operatorProfile.Id,
            new ZimbabweEcotRevenueRequest(
                "INV-ECOT-001", new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
                "Zimbabwe Customer Ltd", "ZW", 1000m, "USD", false, null, "Invoice INV-ECOT-001"));
        Assert.Equal(1000m, revenue.TaxableGrossRevenue);
        Assert.Equal(0.05m, revenue.TaxRate);
        Assert.Equal(50m, revenue.TaxLiability);

        var revenueToReverse = await register.RecordRevenueAsync(companyId, operatorProfile.Id,
            new ZimbabweEcotRevenueRequest(
                "INV-ECOT-DUPLICATE", new DateTime(2026, 1, 16, 0, 0, 0, DateTimeKind.Utc),
                "Zimbabwe Customer Ltd", "ZW", 100m, "USD", false, null, "Duplicate invoice evidence"));
        var reversal = await register.ReverseRevenueAsync(companyId, operatorProfile.Id, revenueToReverse.Id,
            new ZimbabweEcotRevenueReversalRequest(
                "REV-INV-ECOT-DUPLICATE", "Duplicate revenue record", "Approved reversal memo"));
        Assert.Equal(ZimbabweEcotRevenueStatus.Reversed, reversal.Status);

        await register.RecordRepresentativeAppointmentAsync(companyId, operatorProfile.Id,
            new ZimbabweEcotRepresentativeAppointmentRequest(
                "Resident Representative", "TIN-REP-001", "ZW",
                new DateTime(2026, 1, 20, 0, 0, 0, DateTimeKind.Utc),
                "APPT-001", "Signed appointment APPT-001",
                new DateTime(2026, 1, 20, 0, 0, 0, DateTimeKind.Utc),
                "ZIMRA-NOTICE-001", "ZIMRA notification receipt ZIMRA-NOTICE-001"));

        var summary = await register.GenerateQuarterlySummaryAsync(companyId, operatorProfile.Id, 2026, 1);
        Assert.Empty(summary.PreparationBlockers);
        Assert.Equal(1, summary.RevenueCount);
        Assert.Equal(1000m, summary.GrossRevenue);
        Assert.Equal(50m, summary.TaxAmount);
        Assert.Equal(new DateTime(2026, 3, 25), summary.PaymentDueDate.Date);
        Assert.Equal(new DateTime(2026, 4, 5), summary.ReturnDueDate.Date);

        var filing = await filings.PrepareAsync(companyId, operatorProfile.Id,
            new ZimbabweEcotFilingPreparationRequest(2026, 1, 1));

        // ECOT payment is due before the later statutory return date, so payment is an
        // independently recorded event and must not force the filing into Submitted/Acknowledged.
        var paid = await filings.ConfirmPaymentAsync(companyId, filing.Id,
            new ZimbabweEcotFilingPaymentRequest(
                new DateTime(2026, 3, 25, 0, 0, 0, DateTimeKind.Utc),
                "ZIMRA-PAY-001", 50m, "USD", "ZIMRA payment receipt ZIMRA-PAY-001"));
        Assert.Equal(ZimbabweEcotFilingStatus.Prepared, paid.Status);
        Assert.NotNull(paid.PaymentConfirmedAt);

        var submitted = await filings.MarkSubmittedAsync(companyId, filing.Id,
            new ZimbabweEcotFilingSubmissionRequest(
                new DateTime(2026, 4, 5, 0, 0, 0, DateTimeKind.Utc),
                "TaRMS-ECOT-001", "TaRMS submission receipt TaRMS-ECOT-001"));
        Assert.Equal(ZimbabweEcotFilingStatus.Submitted, submitted.Status);

        var acknowledged = await filings.RecordAcknowledgementAsync(companyId, filing.Id,
            new ZimbabweEcotFilingAcknowledgementRequest(
                new DateTime(2026, 4, 6, 0, 0, 0, DateTimeKind.Utc),
                true, "TaRMS-ACK-001", "TaRMS acknowledgement TaRMS-ACK-001"));
        Assert.Equal(ZimbabweEcotFilingStatus.Acknowledged, acknowledged.Status);
        Assert.NotNull(acknowledged.PaymentConfirmedAt);
        Assert.Equal(50m, acknowledged.PaymentAmount);
    }

    [PostgresFact]
    public async Task December_2025_revenue_in_2026_q1_is_blocked_for_legacy_threshold_assessment()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "ECOT Legacy Review",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var register = new ZimbabweElectronicCommerceTaxRegisterService(ctx, new AuditService(ctx));
        var operatorProfile = await register.CreateOperatorAsync(companyId,
            new ZimbabweEcotOperatorRequest(
                "Foreign Media Platform Ltd", "ZA", "ECOT-OP-002",
                ZimbabweDigitalOperatorKind.SatelliteBroadcastingService, "Foreign operator registration evidence"));
        var record = await register.RecordRevenueAsync(companyId, operatorProfile.Id,
            new ZimbabweEcotRevenueRequest(
                "INV-LEGACY-001", new DateTime(2025, 12, 15, 0, 0, 0, DateTimeKind.Utc),
                "Zimbabwe Subscriber", "ZW", 200000m, "USD", false, null, "Legacy invoice evidence"));

        Assert.True(record.RequiresLegacyThresholdReview);
        Assert.Equal(0m, record.TaxLiability);
        Assert.Equal(2026, record.TaxYear);
        Assert.Equal(1, record.TaxQuarter);

        var summary = await register.GenerateQuarterlySummaryAsync(companyId, operatorProfile.Id, 2026, 1);
        Assert.Equal(1, summary.LegacyReviewCount);
        Assert.Equal(200000m, summary.LegacyRevenuePendingReview);
        Assert.Contains(summary.PreparationBlockers, x => x.Contains("2025", StringComparison.Ordinal));
    }
}
