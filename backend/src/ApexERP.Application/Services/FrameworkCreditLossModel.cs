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

public static class FrameworkCreditLossModel
{
    public static bool IsSupported(string framework, string topic, string code) =>
        topic == "financial-instruments" && ((framework, code) switch
        {
            ("US_GAAP", "us-gaap.credit-loss.cecl-lifetime") => true,
            ("IFRS_FOR_SME", "sme.credit-loss.objective-evidence-incurred") => true,
            ("IPSAS_ACCRUAL", "ipsas.credit-loss.general") => true,
            _ => false
        });

    public static string MethodFor(string framework) => framework switch
    {
        "US_GAAP" => "cecl-lifetime",
        "IFRS_FOR_SME" => "objective-evidence-incurred",
        "IPSAS_ACCRUAL" => "ipsas41-general",
        _ => throw new InvalidOperationException("Unsupported credit-loss framework.")
    };

    public static void RequirePostedPopulationMatch(IReadOnlyList<CreditLossExposure> assessed,
        IReadOnlyList<EclReceivable> posted)
    {
        if (assessed == null || posted == null || assessed.Count != posted.Count ||
            assessed.Select(x => x.SourceId).Distinct(StringComparer.Ordinal).Count() != assessed.Count ||
            posted.Select(x => x.SourceId).Distinct(StringComparer.Ordinal).Count() != posted.Count)
            throw new InvalidOperationException("Credit-loss assessment must cover the complete posted AR population.");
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
            ("US_GAAP", "cecl-lifetime") => true,
            ("IFRS_FOR_SME", "objective-evidence-incurred") => true,
            ("IPSAS_ACCRUAL", "ipsas41-general") => true,
            _ => false
        };
        if (!supported) throw new InvalidOperationException("Unsupported framework credit-loss method.");
        if (exposures.Any(x => x == null || string.IsNullOrWhiteSpace(x.SourceId) ||
            string.IsNullOrWhiteSpace(x.MeasurementEvidence) || string.IsNullOrWhiteSpace(x.Currency) ||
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
