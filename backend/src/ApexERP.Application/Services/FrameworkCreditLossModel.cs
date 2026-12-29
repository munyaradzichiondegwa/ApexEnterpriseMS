namespace ApexERP.Application.Services;

// Measurement inputs must come from an independently approved, framework-specific policy
// and reconciled source population. This calculator does not authenticate approvals.
public sealed record CreditLossExposure(string SourceId, string Currency, decimal GrossCarryingAmount,
    bool ObjectiveImpairmentEvidence, bool SignificantCreditRiskIncrease,
    decimal TwelveMonthLoss, decimal LifetimeLoss, decimal IncurredLoss,
    string MeasurementEvidence);
public sealed record CreditLossModelPolicy(Guid ApprovedPolicyId, string Framework,
    string Method, string ApprovalEvidence);
public sealed record CreditLossModelLine(string SourceId, decimal GrossCarryingAmount,
    decimal Allowance, string Basis);
public sealed record CreditLossModelResult(string Framework, string Method,
    IReadOnlyList<CreditLossModelLine> Lines, decimal GrossCarryingAmount, decimal Allowance);

public sealed record CreditLossAllowanceRollForwardResult(
    decimal OpeningAllowance, decimal ImpairmentCharge, decimal WriteOffs, decimal Recoveries,
    decimal ForeignExchangeMovement, decimal CalculatedClosingAllowance, decimal ClosingAllowanceDifference);

public static class FrameworkCreditLossModel
{
    public static CreditLossAllowanceRollForwardResult ReconcileAllowanceRollForward(
        CreditLossAllowanceRollForward? rollForward, decimal measuredClosingAllowance,
        IReadOnlyList<string> sourceEvidenceReferences)
    {
        if (rollForward == null || sourceEvidenceReferences == null ||
            rollForward.OpeningAllowance < 0m || rollForward.WriteOffs < 0m ||
            rollForward.Recoveries < 0m || rollForward.ClosingAllowanceReported < 0m ||
            string.IsNullOrWhiteSpace(rollForward.EvidenceReference) ||
            !sourceEvidenceReferences.Contains(rollForward.EvidenceReference, StringComparer.Ordinal))
            throw new InvalidOperationException("ECL requires a non-negative, source-evidenced allowance roll-forward.");
        // Recoveries are amounts credited back to the allowance. Write-offs reduce the allowance.
        // The impairment charge is the balancing period movement and must agree to posted GL lines.
        var impairmentCharge = rollForward.ClosingAllowanceReported - rollForward.OpeningAllowance +
            rollForward.WriteOffs - rollForward.Recoveries - rollForward.ForeignExchangeMovement;
        var calculatedClosing = rollForward.OpeningAllowance + impairmentCharge -
            rollForward.WriteOffs + rollForward.Recoveries + rollForward.ForeignExchangeMovement;
        var difference = measuredClosingAllowance - rollForward.ClosingAllowanceReported;
        if (Math.Abs(calculatedClosing - rollForward.ClosingAllowanceReported) > 0.01m ||
            Math.Abs(difference) > 0.01m)
            throw new InvalidOperationException("ECL closing allowance does not agree to the measured exposure population and allowance roll-forward.");
        return new CreditLossAllowanceRollForwardResult(rollForward.OpeningAllowance, impairmentCharge,
            rollForward.WriteOffs, rollForward.Recoveries, rollForward.ForeignExchangeMovement,
            calculatedClosing, difference);
    }

    public static bool IsSupported(string framework, string topic, string code) =>
        topic == "financial-instruments" && ((framework, code) switch
        {
            ("IFRS", "ifrs9.credit-loss.general") => true,
            ("IFRS", "ifrs9.credit-loss.simplified-lifetime") => true,
            ("US_GAAP", "us-gaap.credit-loss.cecl-lifetime") => true,
            ("IFRS_FOR_SME", "sme.credit-loss.objective-evidence-incurred") => true,
            ("IPSAS_ACCRUAL", "ipsas.credit-loss.general") => true,
            _ => false
        });

    public static string FrameworkForMethod(string method) => method switch
    {
        "ifrs9-general" or "ifrs9-simplified-lifetime" => "IFRS",
        "cecl-lifetime" => "US_GAAP",
        "objective-evidence-incurred" => "IFRS_FOR_SME",
        "ipsas41-general" => "IPSAS_ACCRUAL",
        _ => throw new InvalidOperationException("Unsupported framework credit-loss method.")
    };

    public static string MethodFor(string framework, string treatmentCode) =>
        (framework, treatmentCode) switch
        {
            ("IFRS", "ifrs9.credit-loss.general") => "ifrs9-general",
            ("IFRS", "ifrs9.credit-loss.simplified-lifetime") => "ifrs9-simplified-lifetime",
            _ => MethodFor(framework)
        };

    public static string MethodFor(string framework) => framework switch
    {
        "IFRS" => "ifrs9-general",
        "US_GAAP" => "cecl-lifetime",
        "IFRS_FOR_SME" => "objective-evidence-incurred",
        "IPSAS_ACCRUAL" => "ipsas41-general",
        _ => throw new InvalidOperationException("Unsupported credit-loss framework.")
    };

    public static void RequirePostedPopulationMatch(IReadOnlyList<CreditLossExposure> assessed,
        IReadOnlyList<EclReceivable> posted)
    {
        if (assessed == null || posted == null || assessed.Count != posted.Count ||
            assessed.Any(x => x == null || string.IsNullOrWhiteSpace(x.SourceId) ||
                string.IsNullOrWhiteSpace(x.Currency) || x.GrossCarryingAmount < 0m) ||
            posted.Any(x => x == null || string.IsNullOrWhiteSpace(x.SourceId) ||
                string.IsNullOrWhiteSpace(x.CustomerReference) || x.Exposure < 0m) ||
            assessed.Select(x => x.SourceId.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != assessed.Count ||
            posted.Select(x => x.SourceId.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != posted.Count)
            throw new InvalidOperationException("Credit-loss assessment must contain valid unique source rows and cover the complete posted AR population.");
        var byId = posted.ToDictionary(x => x.SourceId, StringComparer.Ordinal);
        foreach (var line in assessed)
            if (!byId.TryGetValue(line.SourceId, out var source) || line.GrossCarryingAmount != source.Exposure)
                throw new InvalidOperationException("Credit-loss exposure does not match the posted AR source population.");
    }

    // SME editions and IPSAS elections must be explicitly selected in the approved policy.
    // No IFRS 9 provision matrix is silently applied to another framework.
    public static CreditLossModelResult Calculate(CreditLossModelPolicy policy,
        IReadOnlyList<CreditLossExposure> exposures)
    {
        if (policy == null || policy.ApprovedPolicyId == Guid.Empty ||
            string.IsNullOrWhiteSpace(policy.ApprovalEvidence) || exposures == null)
            throw new InvalidOperationException("Approved policy and source population are required.");
        bool supported = (policy.Framework, policy.Method) switch
        {
            ("IFRS", "ifrs9-general") => true,
            ("IFRS", "ifrs9-simplified-lifetime") => true,
            ("US_GAAP", "cecl-lifetime") => true,
            ("IFRS_FOR_SME", "objective-evidence-incurred") => true,
            ("IPSAS_ACCRUAL", "ipsas41-general") => true,
            _ => false
        };
        if (!supported) throw new InvalidOperationException("Unsupported framework credit-loss method.");
        if (exposures.Any(x => x == null || string.IsNullOrWhiteSpace(x.SourceId) ||
            string.IsNullOrWhiteSpace(x.MeasurementEvidence) || string.IsNullOrWhiteSpace(x.Currency) ||
            x.Currency.Trim().Length != 3 || x.Currency.Trim().Any(c =>
                !(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z')) ||
            x.GrossCarryingAmount < 0 || x.TwelveMonthLoss < 0 || x.LifetimeLoss < 0 || x.IncurredLoss < 0 ||
            x.TwelveMonthLoss > x.GrossCarryingAmount || x.LifetimeLoss > x.GrossCarryingAmount ||
            x.IncurredLoss > x.GrossCarryingAmount) ||
            exposures.Select(x => x.SourceId.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != exposures.Count ||
            exposures.Select(x => x.Currency.Trim().ToUpperInvariant()).Distinct().Count() > 1)
            throw new InvalidOperationException("Unique, evidenced, single-currency exposures with bounded losses are required.");
        var lines = exposures.Select(x =>
        {
            var (loss, basis) = policy.Method switch
            {
                "ifrs9-general" => x.SignificantCreditRiskIncrease || x.ObjectiveImpairmentEvidence
                    ? (x.LifetimeLoss, "lifetime") : (x.TwelveMonthLoss, "12-month"),
                "ifrs9-simplified-lifetime" => (x.LifetimeLoss, "lifetime-simplified-approach"),
                "cecl-lifetime" => (x.LifetimeLoss, "lifetime"),
                "objective-evidence-incurred" => x.ObjectiveImpairmentEvidence
                    ? (x.IncurredLoss, "incurred") : (0m, "no-objective-evidence"),
                "ipsas41-general" => x.SignificantCreditRiskIncrease || x.ObjectiveImpairmentEvidence
                    ? (x.LifetimeLoss, "lifetime") : (x.TwelveMonthLoss, "12-month"),
                _ => throw new InvalidOperationException("Unsupported method.")
            };
            return new CreditLossModelLine(x.SourceId, x.GrossCarryingAmount,
                Math.Round(loss, 2, MidpointRounding.ToEven), basis);
        }).ToArray();
        return new CreditLossModelResult(policy.Framework, policy.Method, lines,
            lines.Sum(x => x.GrossCarryingAmount), lines.Sum(x => x.Allowance));
    }
}
