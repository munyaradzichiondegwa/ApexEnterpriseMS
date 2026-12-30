using System.Text.Json;
using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class FrameworkCreditLossRegisterTests
{
    [Theory]
    [InlineData("IFRS", "ifrs9.credit-loss.general", "ifrs9-general", 30)]
    [InlineData("IFRS", "ifrs9.credit-loss.simplified-lifetime", "ifrs9-simplified-lifetime", 30)]
    [InlineData("US_GAAP", "us-gaap.credit-loss.cecl-lifetime", "cecl-lifetime", 30)]
    [InlineData("IFRS_FOR_SME", "sme.credit-loss.objective-evidence-incurred", "objective-evidence-incurred", 10)]
    [InlineData("IPSAS_ACCRUAL", "ipsas.credit-loss.general", "ipsas41-general", 30)]
    public void Published_register_executes_only_its_framework_treatment(string framework, string code, string method, int expected)
    {
        var company = Guid.NewGuid();
        var policyId = Guid.NewGuid();
        var start = new DateTime(2026, 1, 1);
        var end = new DateTime(2026, 12, 31);
        var basis = new SourceScheduleBasis(policyId, "USD", new[] { "AR ageing", "ECL rollforward" }, "Reviewed loss measurement")
        {
            LedgerMappings = new[]
            {
                new ScheduleLedgerMapping($"Credit loss allowance ({framework}/{method})",
                    new[] { Guid.NewGuid() }, true)
            },
            MovementRateEvidence = new[]
            {
                new ScheduleMovementRateEvidence("Credit loss impairment charge", start, expected, "ECL rollforward")
            },
            MovementLedgerMappings = new[]
            {
                new ScheduleMovementLedgerMapping("Credit loss impairment charge",
                    new[] { Guid.NewGuid() }, true, 1) { JournalLineIds = new[] { Guid.NewGuid() } }
            }
        };
        var input = new CreditLossRegisterInput(basis, method, "Approved methodology",
            new[] { new CreditLossExposure("invoice-1", "USD", 100, true, true, 5, 30, 10, "AR ageing") })
        {
            RollForward = new CreditLossAllowanceRollForward(0m, 0m, 0m, 0m, expected, "ECL rollforward")
        };
        var draft = new SourceRegisterDraft(framework, "ZW", "financial-instruments", policyId, start, end,
            "credit-loss", "AR ageing", "GL reconciliation", JsonSerializer.SerializeToElement(input));
        var register = new FrameworkSourceRegister(Guid.NewGuid(), company, draft, "Published", Guid.NewGuid(),
            start, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), end);
        var policy = new FrameworkAccountingPolicyRule(policyId, company, framework, "ZW", "2026", 1,
            "financial-instruments", "reference", start, end, "", "", "", "", "", "", false, null, null, null,
            "Published", Guid.NewGuid(), start, Guid.NewGuid(), start, Guid.NewGuid(), start, start, code);
        Assert.True(FrameworkCreditLossModel.IsSupported(framework, "financial-instruments", code));
        var result = Assert.IsType<CreditLossModelResult>(
            FrameworkAccountingRuleService.ExecutePublishedRegister(register, policy, company, start, end));
        Assert.Equal((decimal)expected, result.Allowance);
        Assert.Throws<InvalidOperationException>(() => FrameworkAccountingRuleService.ExecutePublishedRegister(
            register, policy with { ExecutableTreatmentCode = "wrong" }, company, start, end));
        Assert.Throws<InvalidOperationException>(() => FrameworkAccountingRuleService.ExecutePublishedRegister(
            register with { PublishedBy = register.CreatedBy }, policy, company, start, end));
        var mismatchedMethod = input with { Method = method + "-wrong" };
        var mismatchedRegister = register with
        {
            Draft = draft with { Payload = JsonSerializer.SerializeToElement(mismatchedMethod) }
        };
        Assert.Throws<InvalidOperationException>(() => FrameworkAccountingRuleService.ExecutePublishedRegister(
            mismatchedRegister, policy, company, start, end));
        var unlinkedEvidence = input with
        {
            Exposures = new[] { input.Exposures[0] with { MeasurementEvidence = "UNLINKED-ASSESSMENT" } }
        };
        var unlinkedRegister = register with
        {
            Draft = draft with { Payload = JsonSerializer.SerializeToElement(unlinkedEvidence) }
        };
        Assert.Throws<InvalidOperationException>(() => FrameworkAccountingRuleService.ExecutePublishedRegister(
            unlinkedRegister, policy, company, start, end));
    }

    [Fact]
    public void Published_credit_loss_register_accepts_an_evidenced_nil_receivable_population()
    {
        var company = Guid.NewGuid();
        var policyId = Guid.NewGuid();
        var start = new DateTime(2026, 1, 1);
        var end = new DateTime(2026, 12, 31);
        var basis = new SourceScheduleBasis(policyId, "USD", new[] { "AR-POPULATION-2026", "ECL-ROLLFORWARD-2026" },
            "Approved zero-exposure assessment")
        {
            LedgerMappings = new[]
            {
                new ScheduleLedgerMapping("Credit loss allowance (IFRS/ifrs9-general)",
                    new[] { Guid.NewGuid() }, true)
            }
        };
        var input = new CreditLossRegisterInput(basis, "ifrs9-general", "Approved methodology",
            Array.Empty<CreditLossExposure>())
        {
            RollForward = new CreditLossAllowanceRollForward(0m, 0m, 0m, 0m, 0m, "ECL-ROLLFORWARD-2026"),
            NoExposurePopulationConfirmed = true,
            NoExposurePopulationEvidenceReference = "AR-POPULATION-2026"
        };
        var draft = new SourceRegisterDraft("IFRS", "ZW", "financial-instruments", policyId,
            start, end, "credit-loss", "AR-POPULATION-2026", "GL-ECL-2026",
            JsonSerializer.SerializeToElement(input));
        var register = new FrameworkSourceRegister(Guid.NewGuid(), company, draft, "Published", Guid.NewGuid(),
            start, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), end);
        var policy = new FrameworkAccountingPolicyRule(policyId, company, "IFRS", "ZW", "2026", 1,
            "financial-instruments", "reference", start, end, "", "", "", "", "", "", false, null, null, null,
            "Published", Guid.NewGuid(), start, Guid.NewGuid(), start, Guid.NewGuid(), start, start,
            "ifrs9.credit-loss.general");

        var result = Assert.IsType<CreditLossModelResult>(
            FrameworkAccountingRuleService.ExecutePublishedRegister(register, policy, company, start, end));
        Assert.Empty(result.Lines);
        Assert.Equal(0m, result.GrossCarryingAmount);
        Assert.Equal(0m, result.Allowance);

        var missingNilEvidence = input with { NoExposurePopulationEvidenceReference = "UNLINKED-NIL-POPULATION" };
        var invalidRegister = register with
        {
            Draft = draft with { Payload = JsonSerializer.SerializeToElement(missingNilEvidence) }
        };
        Assert.Throws<InvalidOperationException>(() => FrameworkAccountingRuleService.ExecutePublishedRegister(
            invalidRegister, policy, company, start, end));
    }

    [Fact]
    public void Assessment_must_match_every_posted_receivable_and_amount()
    {
        var assessed = new[] { new CreditLossExposure("invoice-1", "USD", 100, true, false, 5, 30, 10, "evidence") };
        var posted = new[] { new EclReceivable("invoice-1", "customer", 0, 100) };
        FrameworkCreditLossModel.RequirePostedPopulationMatch(assessed, posted);
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.RequirePostedPopulationMatch(assessed,
            new[] { posted[0] with { Exposure = 99 } }));
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.RequirePostedPopulationMatch(assessed,
            new[] { posted[0] with { SourceId = "other" } }));
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.RequirePostedPopulationMatch(assessed,
            Array.Empty<EclReceivable>()));
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.RequirePostedPopulationMatch(
            new CreditLossExposure[] { null! }, posted));
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.RequirePostedPopulationMatch(
            assessed, new EclReceivable[] { null! }));
    }

    [Fact]
    public void Credit_loss_measurements_require_iso_currency_codes()
    {
        var policy = new CreditLossModelPolicy(Guid.NewGuid(), "IFRS", "ifrs9-general", "APPROVED-POLICY");
        var exposure = new CreditLossExposure("invoice-1", "USDX", 100m, false, false,
            5m, 30m, 10m, "AR-AGEING");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkCreditLossModel.Calculate(policy, new[] { exposure }));
    }
}
