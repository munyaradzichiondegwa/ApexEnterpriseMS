using System.Text.Json;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record FrameworkAccountingPolicyRule(
    Guid RuleId, Guid CompanyId, string FrameworkCode, string JurisdictionCode, string StandardEdition, int Version,
    string TopicCode, string StandardReference, DateTime EffectiveFrom, DateTime? EffectiveTo,
    string RecognitionPolicy, string MeasurementPolicy, string PresentationPolicy,
    string DisclosureTemplateJson, string PolicyRationale, string SourceUrl,
    bool IsLocalOverride, string? LocalAuthority, string? LocalInstrumentReference,
    string? LocalPronouncementReference, string Status, Guid CreatedBy, DateTime CreatedAt,
    Guid? ReviewedBy, DateTime? ReviewedAt, Guid? ApprovedBy, DateTime? ApprovedAt, DateTime? PublishedAt,
    string? ExecutableTreatmentCode = null, string? TreatmentParametersJson = null);

public sealed record FrameworkAccountingPolicyDraftRequest(
    string FrameworkCode, string JurisdictionCode, string StandardEdition,
    string TopicCode, string StandardReference, int Version,
    DateTime EffectiveFrom, DateTime? EffectiveTo,
    string RecognitionPolicy, string MeasurementPolicy, string PresentationPolicy,
    string DisclosureTemplateJson, string PolicyRationale, string SourceUrl,
    bool IsLocalOverride = false, string? LocalAuthority = null,
    string? LocalInstrumentReference = null, string? LocalPronouncementReference = null,
    string? ExecutableTreatmentCode = null, string? TreatmentParametersJson = null);

public sealed record FrameworkAccountingExecutionRequest(
    string JurisdictionCode, string FrameworkCode, string TopicCode, DateTime AsOfDate,
    FrameworkAccountingEngineInput Input);

public sealed record FrameworkRequirementCoverage(
    string TopicCode, string TopicName, string StandardReference, string Status,
    FrameworkAccountingPolicyRule? EffectiveRule);

public sealed record FrameworkPolicyCoverage(
    string FrameworkCode, string JurisdictionCode, DateTime AsOfDate,
    bool PolicyConfigurationComplete, bool RecognitionMeasurementEngineComplete,
    bool PresentationEngineComplete, bool DisclosureTemplateEngineComplete,
    bool CoverageComplete, IReadOnlyList<FrameworkRequirementCoverage> Requirements,
    string ComplianceBoundary, bool IndependentAccountingValidationComplete = false);

public sealed record GroupCompanyPolicyStatus(
    Guid CompanyId, string Status, int? Version, string? StandardEdition,
    string? StandardReference, bool IsLocalOverride, string? LocalPronouncementReference)
{
    public string? JurisdictionCode { get; init; }
    public string? FrameworkCode { get; init; }
}

public sealed record GroupPolicyTopicConsistency(
    string TopicCode, string TopicName, bool Complete, bool Consistent,
    IReadOnlyList<GroupCompanyPolicyStatus> Companies)
{
    public string ComparisonBasis { get; init; } = "Same framework and jurisdiction policy comparison";
}

public sealed record GroupAccountingPolicyConsistencyReport(
    Guid RootCompanyId, string FrameworkCode, string JurisdictionCode, DateTime AsOfDate,
    int CompanyCount, bool PolicyConfigurationComplete, bool PoliciesConsistent,
    IReadOnlyList<GroupPolicyTopicConsistency> Topics,
    string ComplianceBoundary)
{
    public IReadOnlyList<GroupPolicyDifferenceCase> DifferenceCases { get; init; } =
        Array.Empty<GroupPolicyDifferenceCase>();
    public IReadOnlyList<string> UngovernedDifferenceTopics { get; init; } = Array.Empty<string>();
}

public sealed record GroupPolicyDifferenceDraftRequest(
    string FrameworkCode, string JurisdictionCode, DateTime AsOfDate, string TopicCode,
    string DifferenceSummary, string AccountingAssessment, string RemediationAction,
    Guid RemediationOwnerId, DateTime RemediationDueDate, IReadOnlyList<string> EvidenceReferences);

public sealed record GroupPolicyDifferenceCase(
    Guid CaseId, Guid RootCompanyId, string FrameworkCode, string JurisdictionCode,
    DateTime AsOfDate, string TopicCode, string DifferenceSummary, string AccountingAssessment,
    string RemediationAction, Guid RemediationOwnerId, DateTime RemediationDueDate,
    IReadOnlyList<string> EvidenceReferences, string Status, Guid CreatedBy, DateTime CreatedAt,
    Guid? ReviewedBy, DateTime? ReviewedAt, Guid? ApprovedBy, DateTime? ApprovedAt,
    Guid? ResolvedBy, DateTime? ResolvedAt, IReadOnlyList<string> ResolutionEvidence);

/// <summary>
/// Effective-dated, maker-checker accounting-policy configuration for framework-specific
/// recognition, measurement, presentation and disclosure. It stores entity-approved policy
/// decisions and disclosure schemas, never copyrighted standards text or pre-certified answers.
/// Zimbabwe PAAB local pronouncements are a separate higher-precedence policy layer and do not
/// silently change the selected accounting framework.
/// </summary>
public sealed partial class FrameworkAccountingRuleService
{
    private const string KeyPrefix = "reporting.accounting-policy-rule.v1:";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    private static readonly IReadOnlyDictionary<string, (string Code, string Name)[]> Requirements =
        new Dictionary<string, (string, string)[]>(StringComparer.Ordinal)
        {
            ["IFRS"] =
            [
                ("presentation", "Financial statement presentation and subtotals"),
                ("notes-disclosures", "Framework-specific notes and disclosure schedules"),
                ("ifrs18-transition", "IFRS 18 transition and comparative restatement"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
                ("first-time-adoption", "First-time adoption of IFRS Accounting Standards"),
                ("cash-flows", "Cash flow statements"),
                ("revenue", "Revenue from contracts with customers"),
                ("financial-instruments", "Financial instruments and expected credit losses"),
                ("inventory", "Inventories"),
                ("ppe", "Property, plant and equipment"),
                ("intangible-assets", "Intangible assets"),
                ("investment-property", "Investment property"),
                ("impairment", "Impairment of non-financial assets"),
                ("leases", "Leases"),
                ("employee-benefits", "Employee benefits"),
                ("provisions", "Provisions, contingencies and commitments"),
                ("income-tax", "Income taxes"),
                ("business-combinations", "Business combinations"),
                ("consolidation", "Consolidated and separate financial statements"),
                ("foreign-currency", "Foreign currency and translation"),
                ("related-parties", "Related party disclosures"),
                ("segments", "Operating segments"),
                ("agriculture", "Agriculture and biological assets"),
                ("government-grants-transfers", "Government grants and transfer income"),
                ("fair-value", "Fair value measurement"),
                ("subsequent-events", "Events after the reporting period"),
                ("borrowing-costs", "Borrowing costs"),
                ("associates-joint-ventures", "Associates and joint ventures"),
                ("share-based-payments", "Share-based payment arrangements"),
                ("held-for-sale-discontinued-operations", "Non-current assets held for sale and discontinued operations"),
                ("insurance-contracts", "Insurance contracts"),
                ("earnings-per-share", "Earnings per share"),
                ("interim-financial-reporting", "Interim financial reporting"),
                ("hyperinflation", "Financial reporting in hyperinflationary economies"),
                ("exploration-evaluation", "Exploration for and evaluation of mineral resources"),
                ("social-benefits", "Social benefit obligations and transfers")
            ],
            ["IFRS_FOR_SME"] =
            [
                ("presentation", "Financial statement presentation"),
                ("notes-disclosures", "IFRS for SMEs presentation and disclosure schedules"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
                ("first-time-adoption", "First-time adoption of IFRS for SMEs"),
                ("third-edition-transition", "Transition from the 2015 second edition to the 2025 third edition, including the 2026 consolidation exception"),
                ("cash-flows", "Statement of cash flows"),
                ("revenue", "Revenue"),
                ("financial-instruments", "Financial instruments"),
                ("inventory", "Inventories"),
                ("ppe", "Property, plant and equipment"),
                ("intangible-assets", "Intangible assets other than goodwill"),
                ("investment-property", "Investment property"),
                ("impairment", "Impairment of assets"),
                ("leases", "Leases"),
                ("employee-benefits", "Employee benefits"),
                ("provisions", "Provisions and contingencies"),
                ("income-tax", "Income taxes"),
                ("business-combinations", "Business combinations and goodwill"),
                ("consolidation", "Consolidated and separate financial statements"),
                ("foreign-currency", "Foreign currency"),
                ("related-parties", "Related party disclosures"),
                ("agriculture", "Specialised activities — agriculture"),
                ("government-grants-transfers", "Government grants"),
                ("fair-value", "Fair value measurement"),
                ("subsequent-events", "Events after the reporting period"),
                ("borrowing-costs", "Borrowing costs"),
                ("associates-joint-ventures", "Investments in associates and joint ventures"),
                ("specialised", "Other specialised activities and transition"),
                ("share-based-payments", "Share-based payment arrangements"),
                ("held-for-sale-discontinued-operations", "Disposals and impairment of long-lived assets"),
                ("insurance-contracts", "Insurance contracts — assess entity eligibility and applicable requirements"),
                ("earnings-per-share", "Earnings per share — no standalone SME section"),
                ("interim-financial-reporting", "Interim reporting — apply legal or regulatory requirements"),
                ("hyperinflation", "Financial reporting in hyperinflationary economies"),
                ("exploration-evaluation", "Extractive activities"),
                ("social-benefits", "Social benefits and employee benefit obligations")
            ],
            ["US_GAAP"] =
            [
                ("presentation", "Financial statement presentation"),
                ("notes-disclosures", "US GAAP presentation and disclosure schedules"),
                ("accounting-policies-estimates-errors", "Accounting changes and error corrections"),
                ("cash-flows", "Statement of cash flows"),
                ("revenue", "Revenue recognition"),
                ("financial-instruments", "Credit losses and financial instruments"),
                ("inventory", "Inventory"),
                ("ppe", "Property, plant and equipment"),
                ("intangible-assets", "Goodwill and other intangible assets"),
                ("investment-property", "Real estate and investment property"),
                ("impairment", "Long-lived asset impairment"),
                ("leases", "Leases"),
                ("employee-benefits", "Compensation and employee benefits"),
                ("provisions", "Contingencies"),
                ("income-tax", "Income taxes"),
                ("business-combinations", "Business combinations"),
                ("consolidation", "Consolidation"),
                ("foreign-currency", "Foreign currency matters"),
                ("related-parties", "Related parties"),
                ("segments", "Segment reporting"),
                ("agriculture", "Agriculture"),
                ("government-grants-transfers", "Government assistance and not-for-profit contributions"),
                ("fair-value", "Fair value measurement"),
                ("subsequent-events", "Subsequent events"),
                ("borrowing-costs", "Capitalised interest"),
                ("associates-joint-ventures", "Investments in equity method investees"),
                ("share-based-payments", "Share-based payment arrangements"),
                ("held-for-sale-discontinued-operations", "Non-current assets held for sale and discontinued operations"),
                ("insurance-contracts", "Insurance contracts"),
                ("earnings-per-share", "Earnings per share"),
                ("interim-financial-reporting", "Interim financial reporting"),
                ("hyperinflation", "Foreign currency translation in highly inflationary economies"),
                ("exploration-evaluation", "Extractive activities"),
                ("social-benefits", "Social benefit obligations and transfers")
            ],
            ["IPSAS_ACCRUAL"] =
            [
                ("presentation", "Financial statement presentation"),
                ("public-sector-statements", "IPSAS public-sector financial statements and budget accountability"),
                ("notes-disclosures", "IPSAS public-sector notes and disclosure schedules"),
                ("accounting-policies-estimates-errors", "Accounting policies, changes in estimates and errors"),
                ("first-time-adoption", "First-time adoption of accrual IPSAS"),
                ("cash-flows", "Cash flow statements"),
                ("revenue", "Revenue from exchange and non-exchange transactions"),
                ("financial-instruments", "Financial instruments"),
                ("inventory", "Inventories"),
                ("ppe", "Property, plant and equipment"),
                ("intangible-assets", "Intangible assets"),
                ("investment-property", "Investment property"),
                ("impairment", "Impairment of cash-generating and non-cash-generating assets"),
                ("leases", "Leases"),
                ("employee-benefits", "Employee benefits"),
                ("provisions", "Provisions and contingencies"),
                ("income-tax", "Corporate income-tax equivalence assessment"),
                ("business-combinations", "Public sector combinations"),
                ("consolidation", "Consolidated financial statements"),
                ("foreign-currency", "Foreign currency"),
                ("related-parties", "Related party disclosures"),
                ("segments", "Segment reporting"),
                ("agriculture", "Agriculture"),
                ("government-grants-transfers", "Transfer expenses and grants"),
                ("fair-value", "Measurement and fair value"),
                ("subsequent-events", "Events after the reporting period"),
                ("borrowing-costs", "Borrowing costs"),
                ("associates-joint-ventures", "Associates and joint arrangements"),
                ("budget-comparison", "Budget information"),
                ("non-exchange-revenue", "Revenue from non-exchange transactions"),
                ("service-concessions", "Service concession arrangements"),
                ("heritage-assets", "Heritage assets"),
                ("share-based-payments", "Share-based remuneration — no dedicated IPSAS"),
                ("held-for-sale-discontinued-operations", "Disposals and impairment — no direct IFRS 5 equivalent"),
                ("insurance-contracts", "Insurance contracts — no dedicated IPSAS insurance standard"),
                ("earnings-per-share", "Earnings per share — not a dedicated IPSAS requirement"),
                ("interim-financial-reporting", "Interim financial reporting — jurisdictional requirement"),
                ("hyperinflation", "Financial reporting in hyperinflationary economies"),
                ("exploration-evaluation", "Extractive activities — no dedicated IPSAS equivalent"),
                ("social-benefits", "Social benefits")
            ],
            ["IPSAS_CASH"] =
            [
                ("cash-basis-recognition", "Cash receipts and payments recognition"),
                ("cash-flows", "Cash flow presentation"),
                ("controlled-entities", "Controlled entities"),
                ("third-party-payments", "Third-party payments"),
                ("disclosures", "Cash-basis disclosures")
            ]
        };

    public FrameworkAccountingRuleService(ApexErpDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<FrameworkAccountingPolicyRule> CreateDraftAsync(
        Guid companyId, Guid actorId, FrameworkAccountingPolicyDraftRequest request, CancellationToken ct = default)
    {
        var framework = NormalizeFramework(request.FrameworkCode);
        var jurisdiction = NormalizeJurisdiction(request.JurisdictionCode);
        var topic = NormalizeTopic(request.TopicCode);
        if (companyId == Guid.Empty || actorId == Guid.Empty) throw new InvalidOperationException("A company and preparer are required.");
        if (!Requirements.ContainsKey(framework) || Requirements[framework].All(x => x.Code != topic))
            throw new InvalidOperationException("The framework/topic combination is not in the controlled reporting requirement catalogue.");
        if (request.Version < 1 || string.IsNullOrWhiteSpace(request.StandardEdition) ||
            string.IsNullOrWhiteSpace(request.StandardReference) || request.EffectiveFrom == default ||
            (request.EffectiveTo.HasValue && request.EffectiveTo.Value.Date < request.EffectiveFrom.Date))
            throw new InvalidOperationException("A valid standard edition, reference, version and effective period are required.");
        if (new[] { request.RecognitionPolicy, request.MeasurementPolicy, request.PresentationPolicy, request.PolicyRationale }
            .Any(x => string.IsNullOrWhiteSpace(x) || x.Trim().Length < 12))
            throw new InvalidOperationException("Recognition, measurement, presentation and policy rationale must each be documented in sufficient detail.");
        if (string.IsNullOrWhiteSpace(request.SourceUrl) ||
            !Uri.TryCreate(request.SourceUrl, UriKind.Absolute, out var sourceUri) ||
            sourceUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("An official HTTPS source reference is required.");
        if (request.ExecutableTreatmentCode != null)
        {
            if (!FrameworkAccountingTreatmentEngine.IsSupported(framework, topic, request.ExecutableTreatmentCode) &&
                !FrameworkAccountingAdvancedEngine.IsSupported(framework, topic, request.ExecutableTreatmentCode) &&
                !FrameworkSourceScheduleEngine.IsSupported(framework, topic, request.ExecutableTreatmentCode) &&
                !FrameworkCreditLossModel.IsSupported(framework, topic, request.ExecutableTreatmentCode))
                throw new InvalidOperationException("The executable treatment code is not supported for this framework/topic. Select a registered framework-specific engine treatment.");
            if (string.IsNullOrWhiteSpace(request.TreatmentParametersJson))
                throw new InvalidOperationException("Executable treatments require a valid treatment-parameter JSON object.");
            try
            {
                using var parameters = JsonDocument.Parse(request.TreatmentParametersJson);
                if (parameters.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("Treatment parameters must be a JSON object.");
                if (FrameworkCreditLossModel.IsSupported(framework, topic, request.ExecutableTreatmentCode))
                {
                    if (!parameters.RootElement.TryGetProperty("method", out var method) ||
                        method.ValueKind != JsonValueKind.String || method.GetString() != FrameworkCreditLossModel.MethodFor(framework, request.ExecutableTreatmentCode))
                        throw new InvalidOperationException("Credit-loss policy parameters must specify the registered framework method.");
                }
                if (FrameworkSourceScheduleEngine.IsEclProvisionMatrixSupported(
                    framework, topic, request.ExecutableTreatmentCode))
                {
                    try
                    {
                        var eclParameters = JsonSerializer.Deserialize<EclPolicyTreatmentParameters>(
                            request.TreatmentParametersJson, JsonOptions);
                        if (eclParameters?.Scenarios == null)
                            throw new InvalidOperationException("IFRS 9 ECL treatment parameters require a scenarios array.");
                        FrameworkSourceScheduleEngine.ValidateEclPolicyScenarios(eclParameters.Scenarios);
                    }
                    catch (JsonException)
                    {
                        throw new InvalidOperationException("IFRS 9 ECL treatment parameters must contain a valid scenarios array.");
                    }
                }
                if (topic is "first-time-adoption" or "third-edition-transition")
                {
                    if (!parameters.RootElement.TryGetProperty("requiredTransitionRequirementCodes", out var transitionCodes) ||
                        transitionCodes.ValueKind != JsonValueKind.Array)
                        throw new InvalidOperationException("First-time-adoption policies require a versioned requiredTransitionRequirementCodes matrix.");
                    var codes = transitionCodes.EnumerateArray().Select(value => value.GetString() ?? "")
                        .Where(value => value.Length > 0).ToArray();
                    if (codes.Length == 0 || codes.Distinct(StringComparer.Ordinal).Count() != codes.Length)
                        throw new InvalidOperationException("The first-time-adoption transition matrix must contain unique, non-empty requirement and exemption codes.");
                    if (topic == "third-edition-transition")
                    {
                        var mandatorySmeCodes = new[]
                        {
                            "opening-ppe", "opening-provision", "comparative-benefits",
                            "sme-third-edition-section-9-control", "sme-third-edition-section-11-financial-instruments",
                            "sme-third-edition-section-12-fair-value", "sme-third-edition-section-19-business-combinations",
                            "sme-third-edition-section-23-revenue", "sme-third-edition-section-24-government-grants",
                            "sme-third-edition-section-28-employee-benefits", "sme-third-edition-section-30-foreign-currency",
                            "sme-third-edition-section-35-transition", "sme-third-edition-2026-consolidation-exception",
                            "sme-third-edition-disclosure-completeness"
                        };
                        if (mandatorySmeCodes.Except(codes, StringComparer.Ordinal).Any())
                            throw new InvalidOperationException("SME third-edition transition policies must include every mandatory amended-section and consolidation-exception assessment code.");
                    }
                }
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("Treatment parameters must be valid JSON.");
            }
        }
        else if (request.TreatmentParametersJson != null)
            throw new InvalidOperationException("Treatment parameters cannot be supplied without an executable treatment code.");
        try
        {
            using var disclosure = JsonDocument.Parse(request.DisclosureTemplateJson);
            if (disclosure.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                throw new InvalidOperationException("The disclosure template must be a JSON object or array.");
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The disclosure template must be valid JSON.");
        }

        if (request.IsLocalOverride)
        {
            if (jurisdiction != "ZW" || framework == "US_GAAP" ||
                !string.Equals(request.LocalAuthority, "PAAB", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(request.LocalInstrumentReference?.Trim(), "SI 137 of 2026", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(request.LocalPronouncementReference) ||
                !(sourceUri.Host.Equals("paab.org.zw", StringComparison.OrdinalIgnoreCase) ||
                  sourceUri.Host.EndsWith(".paab.org.zw", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("A Zimbabwe local override requires a PAAB source, SI 137 of 2026, an exact local-pronouncement reference and a framework within the prescribed IFRS/IFRS for SMEs/IPSAS accounting families.");
        }
        else if (request.LocalAuthority != null || request.LocalInstrumentReference != null || request.LocalPronouncementReference != null)
            throw new InvalidOperationException("Local PAAB authority fields are allowed only on an explicitly marked Zimbabwe local override.");

        var key = Key(jurisdiction, framework, topic, request.Version);
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"reporting-policy:{companyId:N}:{jurisdiction}:{framework}:{topic}", token);
            if (await _db.CompanySettings.AnyAsync(x => x.CompanyId == companyId && x.Key == key, token))
                throw new InvalidOperationException("This framework policy topic version already exists.");
            var rule = new FrameworkAccountingPolicyRule(
                Guid.NewGuid(), companyId, framework, jurisdiction, request.StandardEdition.Trim(), request.Version,
                topic, request.StandardReference.Trim(), request.EffectiveFrom.Date, request.EffectiveTo?.Date,
                request.RecognitionPolicy.Trim(), request.MeasurementPolicy.Trim(), request.PresentationPolicy.Trim(),
                request.DisclosureTemplateJson, request.PolicyRationale.Trim(), sourceUri.AbsoluteUri,
                request.IsLocalOverride, request.IsLocalOverride ? "PAAB" : null,
                request.LocalInstrumentReference?.Trim(), request.LocalPronouncementReference?.Trim(),
                "Draft", actorId, DateTime.UtcNow, null, null, null, null, null,
                request.ExecutableTreatmentCode?.Trim(), request.TreatmentParametersJson);
            _db.CompanySettings.Add(new CompanySetting { CompanyId = companyId, Key = key, Value = JsonSerializer.Serialize(rule, JsonOptions) });
            _audit.Record(companyId, actorId, "FrameworkAccountingPolicy.DraftCreated", "Reporting",
                nameof(FrameworkAccountingPolicyRule), rule.RuleId, null,
                new { rule.FrameworkCode, rule.JurisdictionCode, rule.TopicCode, rule.StandardReference, rule.Version, rule.IsLocalOverride });
            await _db.SaveChangesAsync(token);
            return rule;
        }, ct);
    }

    public async Task<FrameworkAccountingPolicyRule> ReviewAsync(
        Guid companyId, string jurisdiction, string framework, string topic, int version, Guid reviewerId, CancellationToken ct = default) =>
        await ChangeAsync(companyId, jurisdiction, framework, topic, version, reviewerId, "Draft", "Reviewed",
            (x, actor) => x with { Status = "Reviewed", ReviewedBy = actor, ReviewedAt = DateTime.UtcNow },
            "FrameworkAccountingPolicy.Reviewed", ct);

    public async Task<FrameworkAccountingPolicyRule> ApproveAsync(
        Guid companyId, string jurisdiction, string framework, string topic, int version, Guid approverId, CancellationToken ct = default) =>
        await ChangeAsync(companyId, jurisdiction, framework, topic, version, approverId, "Reviewed", "Approved",
            (x, actor) => x with { Status = "Approved", ApprovedBy = actor, ApprovedAt = DateTime.UtcNow },
            "FrameworkAccountingPolicy.Approved", ct);

    public async Task<FrameworkAccountingPolicyRule> PublishAsync(
        Guid companyId, string jurisdiction, string framework, string topic, int version, Guid publisherId, CancellationToken ct = default)
    {
        var normalizedJurisdiction = NormalizeJurisdiction(jurisdiction);
        var normalizedFramework = NormalizeFramework(framework);
        var normalizedTopic = NormalizeTopic(topic);
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"reporting-policy:{companyId:N}:{normalizedJurisdiction}:{normalizedFramework}:{normalizedTopic}", token);
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == Key(normalizedJurisdiction, normalizedFramework, normalizedTopic, version), token)
                ?? throw new InvalidOperationException("Framework accounting policy version not found.");
            var rule = Deserialize(setting.Value);
            if (rule.Status != "Approved" || !rule.ApprovedBy.HasValue)
                throw new InvalidOperationException("Only an independently approved accounting policy can be published.");
            if (publisherId == rule.CreatedBy || publisherId == rule.ReviewedBy || publisherId == rule.ApprovedBy)
                throw new InvalidOperationException("The policy preparer, reviewer and approver cannot publish the policy.");
            var existing = await ListCoreAsync(companyId, normalizedJurisdiction, normalizedFramework, normalizedTopic, token);
            if (existing.Any(x => x.RuleId != rule.RuleId && x.Status == "Published" &&
                x.IsLocalOverride == rule.IsLocalOverride &&
                RangesOverlap(rule.EffectiveFrom, rule.EffectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                throw new InvalidOperationException("A published policy already covers an overlapping effective date range for this topic and precedence layer.");
            var published = rule with { Status = "Published", PublishedAt = DateTime.UtcNow };
            setting.Value = JsonSerializer.Serialize(published, JsonOptions);
            _audit.Record(companyId, publisherId, "FrameworkAccountingPolicy.Published", "Reporting",
                nameof(FrameworkAccountingPolicyRule), rule.RuleId, new { rule.Status },
                new { published.FrameworkCode, published.JurisdictionCode, published.TopicCode, published.Version,
                    published.StandardReference, published.IsLocalOverride, published.LocalPronouncementReference });
            await _db.SaveChangesAsync(token);
            return published;
        }, ct);
    }

    public async Task<IReadOnlyList<FrameworkAccountingPolicyRule>> ListGroupEntityPoliciesAsync(
        Guid rootCompanyId, Guid entityCompanyId, string jurisdiction, string framework,
        string? topicCode = null, CancellationToken ct = default)
    {
        if (rootCompanyId == Guid.Empty || entityCompanyId == Guid.Empty)
            throw new InvalidOperationException("A root company and group entity are required.");
        var scope = new GroupScopeService(_db);
        var parentMap = await scope.LoadParentMapAsync(ct);
        var groupIds = GroupGraph.Descendants(parentMap, rootCompanyId);
        groupIds.Add(rootCompanyId);
        if (!groupIds.Contains(entityCompanyId))
            throw new InvalidOperationException("The requested policy entity is outside the root company's active tenant group.");
        var j = NormalizeJurisdiction(jurisdiction);
        var f = NormalizeFramework(framework);
        var topic = string.IsNullOrWhiteSpace(topicCode) ? null : NormalizeTopic(topicCode);
        var prefix = $"{KeyPrefix}{j}:{f}:";
        using (_db.CrossTenantScope())
        {
            var rootTenantId = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == rootCompanyId).Select(x => x.TenantId).SingleOrDefaultAsync(ct);
            var entityTenantId = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == entityCompanyId).Select(x => x.TenantId).SingleOrDefaultAsync(ct);
            if (!rootTenantId.HasValue || rootTenantId != entityTenantId)
                throw new InvalidOperationException("Group policy access cannot cross customer-organisation tenant boundaries.");
            var rows = await _db.CompanySettings.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == entityCompanyId && x.Key.StartsWith(prefix))
                .Select(x => x.Value).ToListAsync(ct);
            return rows.Select(Deserialize).Where(x => topic == null || x.TopicCode == topic)
                .OrderBy(x => x.TopicCode, StringComparer.Ordinal).ThenBy(x => x.Version).ToArray();
        }
    }

    public async Task<IReadOnlyList<FrameworkAccountingPolicyRule>> ListAsync(
        Guid companyId, string jurisdiction, string framework, string? topicCode = null, CancellationToken ct = default)
    {
        var rules = await ListCoreAsync(companyId, NormalizeJurisdiction(jurisdiction),
            NormalizeFramework(framework), string.IsNullOrWhiteSpace(topicCode) ? null : NormalizeTopic(topicCode), ct);
        return rules.OrderBy(x => x.TopicCode, StringComparer.Ordinal).ThenBy(x => x.Version).ToArray();
    }

    public async Task<FrameworkPolicyCoverage> GetCoverageAsync(
        Guid companyId, string jurisdiction, string framework, DateTime asOfDate, CancellationToken ct = default)
    {
        var normalizedJurisdiction = NormalizeJurisdiction(jurisdiction);
        var normalizedFramework = NormalizeFramework(framework);
        if (!Requirements.TryGetValue(normalizedFramework, out var requirements))
            throw new InvalidOperationException("The selected framework is not supported by the controlled coverage catalogue.");
        var rules = await ListCoreAsync(companyId, normalizedJurisdiction, normalizedFramework, null, ct);
        var asOf = asOfDate.Date;
        var coverage = new List<FrameworkRequirementCoverage>();
        foreach (var requirement in requirements)
        {
            var effective = rules.Where(x => x.TopicCode == requirement.Code && x.Status == "Published" &&
                    x.EffectiveFrom.Date <= asOf && (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= asOf))
                .OrderByDescending(x => x.IsLocalOverride).ThenByDescending(x => x.EffectiveFrom)
                .ThenByDescending(x => x.Version).ToList();
            var selected = effective.FirstOrDefault();
            coverage.Add(new FrameworkRequirementCoverage(requirement.Code, requirement.Name,
                selected?.StandardReference ?? StandardReference(normalizedFramework, requirement.Code),
                selected == null ? "Policy configuration required" :
                    selected.ExecutableTreatmentCode != null &&
                    (!FrameworkAccountingTreatmentEngine.IsSupported(normalizedFramework, requirement.Code, selected.ExecutableTreatmentCode) &&
                     !FrameworkAccountingAdvancedEngine.IsSupported(normalizedFramework, requirement.Code, selected.ExecutableTreatmentCode) &&
                     !FrameworkSourceScheduleEngine.IsSupported(normalizedFramework, requirement.Code, selected.ExecutableTreatmentCode) &&
                     !FrameworkCreditLossModel.IsSupported(normalizedFramework, requirement.Code, selected.ExecutableTreatmentCode))
                        ? "Policy configured — executable accounting treatment is not registered" :
                    selected.ExecutableTreatmentCode != null && !HasCompleteDisclosureTemplate(selected.DisclosureTemplateJson)
                        ? "Executable treatment configured — disclosure template incomplete"
                        : selected.ExecutableTreatmentCode != null
                            ? "Executable topic treatment configured — independent accounting validation pending"
                            : "Policy configured — executable accounting treatment not yet linked",
                selected));
        }
        var policyConfigurationComplete = coverage.All(x => x.EffectiveRule != null);
        bool HasExecutableRule(FrameworkRequirementCoverage requirement) =>
            requirement.EffectiveRule?.ExecutableTreatmentCode is { } code &&
            (FrameworkAccountingTreatmentEngine.IsSupported(normalizedFramework, requirement.TopicCode, code) ||
             FrameworkAccountingAdvancedEngine.IsSupported(normalizedFramework, requirement.TopicCode, code) ||
             FrameworkSourceScheduleEngine.IsSupported(normalizedFramework, requirement.TopicCode, code) ||
             FrameworkCreditLossModel.IsSupported(normalizedFramework, requirement.TopicCode, code));
        var presentationTopics = new HashSet<string>(StringComparer.Ordinal) { "presentation" };
        if (normalizedFramework == "IFRS") presentationTopics.Add("ifrs18-transition");
        if (normalizedFramework == "IPSAS_ACCRUAL") presentationTopics.Add("public-sector-statements");
        if (normalizedFramework == "IPSAS_CASH") presentationTopics.Add("cash-flows");
        var disclosureTopics = new HashSet<string>(StringComparer.Ordinal) { "notes-disclosures" };
        switch (normalizedFramework)
        {
            case "IFRS":
            case "IFRS_FOR_SME":
                disclosureTopics.UnionWith(new[]
                {
                    "accounting-policies-estimates-errors", "first-time-adoption", "revenue",
                    "financial-instruments", "inventory", "ppe", "intangible-assets",
                    "investment-property", "impairment", "leases", "employee-benefits", "provisions",
                    "income-tax", "business-combinations", "consolidation", "foreign-currency",
                    "related-parties", "agriculture", "government-grants-transfers", "fair-value",
                    "subsequent-events", "borrowing-costs", "associates-joint-ventures",
                    "share-based-payments", "held-for-sale-discontinued-operations",
                    "insurance-contracts", "interim-financial-reporting", "hyperinflation",
                    "exploration-evaluation", "social-benefits", "cash-flows"
                });
                if (normalizedFramework == "IFRS")
                    disclosureTopics.UnionWith(new[] { "ifrs18-transition", "segments", "earnings-per-share" });
                else
                    disclosureTopics.UnionWith(new[] { "third-edition-transition", "specialised" });
                break;
            case "US_GAAP":
                disclosureTopics.UnionWith(new[]
                {
                    "accounting-policies-estimates-errors", "revenue", "financial-instruments",
                    "inventory", "ppe", "intangible-assets", "investment-property", "impairment",
                    "leases", "employee-benefits", "provisions", "income-tax", "business-combinations",
                    "consolidation", "foreign-currency", "related-parties", "segments", "agriculture",
                    "government-grants-transfers", "fair-value", "subsequent-events", "borrowing-costs",
                    "associates-joint-ventures", "share-based-payments",
                    "held-for-sale-discontinued-operations", "insurance-contracts", "earnings-per-share",
                    "interim-financial-reporting", "hyperinflation", "exploration-evaluation",
                    "social-benefits", "cash-flows"
                });
                break;
            case "IPSAS_ACCRUAL":
                disclosureTopics.UnionWith(new[]
                {
                    "accounting-policies-estimates-errors", "first-time-adoption", "revenue",
                    "financial-instruments", "inventory", "ppe", "intangible-assets",
                    "investment-property", "impairment", "leases", "employee-benefits", "provisions",
                    "income-tax", "business-combinations", "consolidation", "foreign-currency",
                    "related-parties", "segments", "agriculture", "government-grants-transfers",
                    "fair-value", "subsequent-events", "borrowing-costs", "associates-joint-ventures",
                    "budget-comparison", "non-exchange-revenue", "service-concessions", "heritage-assets",
                    "social-benefits", "hyperinflation", "exploration-evaluation", "cash-flows",
                    "share-based-payments", "held-for-sale-discontinued-operations",
                    "insurance-contracts", "earnings-per-share", "interim-financial-reporting"
                });
                break;
            case "IPSAS_CASH":
                disclosureTopics.UnionWith(new[] { "disclosures", "controlled-entities", "third-party-payments" });
                break;
        }
        var nonRecognitionTopics = new HashSet<string>(presentationTopics, StringComparer.Ordinal);
        nonRecognitionTopics.UnionWith(new[]
        {
            "notes-disclosures", "disclosures", "controlled-entities", "third-party-payments",
            "first-time-adoption", "third-edition-transition", "accounting-policies-estimates-errors",
            "budget-comparison"
        });
        var recognitionRequirements = coverage.Where(item => !nonRecognitionTopics.Contains(item.TopicCode)).ToArray();
        var presentationRequirements = coverage.Where(item => presentationTopics.Contains(item.TopicCode)).ToArray();
        var disclosureRequirements = coverage.Where(item => disclosureTopics.Contains(item.TopicCode)).ToArray();
        var recognitionMeasurementEngineComplete = recognitionRequirements.Length > 0 &&
            recognitionRequirements.All(HasExecutableRule);
        var presentationEngineComplete = presentationRequirements.Length > 0 &&
            presentationRequirements.All(HasExecutableRule);
        var disclosureTemplateEngineComplete = disclosureRequirements.Length > 0 &&
            disclosureRequirements.All(requirement => HasExecutableRule(requirement) &&
                requirement.EffectiveRule != null &&
                HasCompleteDisclosureTemplate(requirement.EffectiveRule.DisclosureTemplateJson));
        const bool independentAccountingValidationComplete = false;
        var coverageComplete = policyConfigurationComplete && recognitionMeasurementEngineComplete &&
            presentationEngineComplete && disclosureTemplateEngineComplete && independentAccountingValidationComplete;
        return new FrameworkPolicyCoverage(normalizedFramework, normalizedJurisdiction, asOf,
            policyConfigurationComplete, recognitionMeasurementEngineComplete, presentationEngineComplete,
            disclosureTemplateEngineComplete, coverageComplete, coverage,
            normalizedJurisdiction == "ZW"
                ? "The selected accounting framework is separate from Zimbabwe's PAAB adoption register. Under SI 137 of 2026, a local PAAB Gazette pronouncement takes precedence over an inconsistent international standard to the extent of the inconsistency. No local override is inferred without its own approved policy record."
                : "Policy configuration and registered engines are not independent accounting validation. No statutory or framework-compliance certification is implied.",
            independentAccountingValidationComplete);
    }

    private static bool HasCompleteDisclosureTemplate(string? templateJson)
    {
        if (string.IsNullOrWhiteSpace(templateJson)) return false;
        try
        {
            using var document = JsonDocument.Parse(templateJson);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
                return root.GetArrayLength() > 0 && root.EnumerateArray().All(item =>
                    item.ValueKind == JsonValueKind.Object &&
                    item.EnumerateObject().Any(property => !string.IsNullOrWhiteSpace(property.Name)));
            if (root.ValueKind != JsonValueKind.Object) return false;

            // A syntactically valid empty object is not a disclosure schedule. Require at
            // least one explicit schedule/field/section collection so coverage reflects
            // a usable disclosure specification rather than JSON parseability alone.
            foreach (var key in new[] { "requiredSchedules", "requiredFields", "sections", "disclosureItems" })
            {
                if (!root.TryGetProperty(key, out var entries) || entries.ValueKind != JsonValueKind.Array ||
                    entries.GetArrayLength() == 0) continue;
                var validEntries = entries.EnumerateArray().All(entry =>
                    entry.ValueKind == JsonValueKind.String
                        ? !string.IsNullOrWhiteSpace(entry.GetString())
                        : entry.ValueKind == JsonValueKind.Object &&
                          entry.EnumerateObject().Any(property => !string.IsNullOrWhiteSpace(property.Name)));
                if (validEntries) return true;
            }
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public async Task<FrameworkAccountingExecutionResult> ExecuteAsync(
        Guid companyId, string jurisdiction, string framework, string topic, DateTime asOfDate,
        FrameworkAccountingEngineInput input, CancellationToken ct = default)
    {
        var j = NormalizeJurisdiction(jurisdiction);
        var f = NormalizeFramework(framework);
        var t = NormalizeTopic(topic);
        var rules = await ListCoreAsync(companyId, j, f, t, ct);
        var rule = rules.Where(x => x.Status == "Published" &&
                x.EffectiveFrom.Date <= asOfDate.Date &&
                (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= asOfDate.Date))
            .OrderByDescending(x => x.IsLocalOverride)
            .ThenByDescending(x => x.EffectiveFrom)
            .ThenByDescending(x => x.Version)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("No published, effective framework accounting policy exists for this company, framework, jurisdiction, topic and date.");
        if (string.IsNullOrWhiteSpace(rule.ExecutableTreatmentCode))
            throw new InvalidOperationException("The published policy is narrative-only. Link and approve a supported executable treatment before running the accounting engine.");
        return FrameworkAccountingTreatmentEngine.Execute(rule, asOfDate.Date, input);
    }

    public async Task<FrameworkAdvancedAccountingResult> ExecuteAdvancedAsync(
        Guid companyId, string jurisdiction, string framework, string topic, DateTime asOfDate,
        object input, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new InvalidOperationException("A company is required.");
        var j = NormalizeJurisdiction(jurisdiction);
        var f = NormalizeFramework(framework);
        var t = NormalizeTopic(topic);
        var rules = await ListCoreAsync(companyId, j, f, t, ct);
        var rule = rules.Where(x => x.Status == "Published" &&
                x.EffectiveFrom.Date <= asOfDate.Date &&
                (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= asOfDate.Date))
            .OrderByDescending(x => x.IsLocalOverride)
            .ThenByDescending(x => x.EffectiveFrom)
            .ThenByDescending(x => x.Version)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("No published, effective advanced accounting policy exists for this company, framework, jurisdiction, topic and date.");
        if (!FrameworkAccountingAdvancedEngine.IsSupported(f, t, rule.ExecutableTreatmentCode ?? ""))
            throw new InvalidOperationException("The published policy does not reference a registered advanced framework treatment.");
        return FrameworkAccountingAdvancedEngine.Execute(rule, asOfDate.Date, input);
    }


    /// <summary>
    /// Compares the effective, published accounting-policy decisions across the root company
    /// and its active subsidiaries. This is a group consistency control, not an automatic
    /// policy override: missing or divergent subsidiary policies remain visible exceptions.
    /// </summary>
    public async Task<GroupAccountingPolicyConsistencyReport> GetGroupPolicyConsistencyAsync(
        Guid rootCompanyId, string jurisdiction, string framework, DateTime asOfDate,
        CancellationToken ct = default)
    {
        if (rootCompanyId == Guid.Empty) throw new InvalidOperationException("A root company is required.");
        var normalizedJurisdiction = NormalizeJurisdiction(jurisdiction);
        var normalizedFramework = NormalizeFramework(framework);
        if (!Requirements.TryGetValue(normalizedFramework, out var rootRequirements))
            throw new InvalidOperationException("The selected framework is not supported by the controlled group policy catalogue.");

        var scope = new GroupScopeService(_db);
        var parentMap = await scope.LoadParentMapAsync(ct);
        if (!parentMap.ContainsKey(rootCompanyId))
            throw new InvalidOperationException("The root company is outside the caller's active tenant group.");
        var companyIds = GroupGraph.Descendants(parentMap, rootCompanyId);
        companyIds.Add(rootCompanyId);

        // Resolve each legal entity against its own tenant-jurisdiction record. The root
        // framework remains the requested group presentation basis; subsidiary local
        // frameworks/jurisdictions are retained as distinct policy layers and never overwritten.
        var rootTenantId = await _db.Companies.AsNoTracking()
            .Where(x => x.Id == rootCompanyId)
            .Select(x => x.TenantId)
            .SingleOrDefaultAsync(ct);
        Dictionary<Guid, (string Jurisdiction, string Framework)> companyConfigurations;
        List<FrameworkAccountingPolicyRule> rules;
        using (_db.CrossTenantScope())
        {
            var jurisdictionRows = rootTenantId.HasValue
                ? await _db.TenantJurisdictions.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.TenantId == rootTenantId.Value && x.CompanyId.HasValue &&
                        companyIds.Contains(x.CompanyId.Value))
                    .OrderByDescending(x => x.IsPrimary).ThenBy(x => x.CountryCode)
                    .ToListAsync(ct)
                : new List<TenantJurisdiction>();

            var verifiedRows = jurisdictionRows
                .Where(x => string.Equals(x.ConfigurationStatus, "Verified", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var configured = verifiedRows
                .GroupBy(x => x.CompanyId!.Value)
                .ToDictionary(group => group.Key, group =>
                {
                    var primaryProfiles = group.Where(x => x.IsPrimary).ToArray();
                    var selected = primaryProfiles.Length == 1
                        ? primaryProfiles[0]
                        : primaryProfiles.Length == 0 && group.Count() == 1
                            ? group.Single()
                            : null;
                    if (selected == null)
                        return (Jurisdiction: string.Empty, Framework: string.Empty);

                    var companyJurisdiction = NormalizeJurisdiction(selected.CountryCode);
                    var companyFramework = NormalizeFramework(selected.ReportingFramework);
                    if (!Requirements.ContainsKey(companyFramework))
                        throw new InvalidOperationException(
                            $"Company {selected.CompanyId} has an unsupported configured reporting framework.");
                    return (Jurisdiction: companyJurisdiction, Framework: companyFramework);
                });

            // Legacy inheritance is permitted only when the tenant has no jurisdiction
            // profiles at all. Unverified or ambiguous profiles must never fall back to
            // the parent's framework or jurisdiction.
            var hasAnyJurisdictionProfile = jurisdictionRows.Count > 0;
            companyConfigurations = companyIds.ToDictionary(id => id, id =>
                configured.TryGetValue(id, out var selected)
                    ? selected
                    : hasAnyJurisdictionProfile
                        ? (string.Empty, string.Empty)
                        : (normalizedJurisdiction, normalizedFramework));

            var rows = await _db.CompanySettings.IgnoreQueryFilters().AsNoTracking()
                .Where(x => companyIds.Contains(x.CompanyId) && x.Key.StartsWith(KeyPrefix))
                .ToListAsync(ct);
            rules = rows.Select(x => Deserialize(x.Value)).ToList();
        }

        var asOf = asOfDate.Date;
        var groupRequirements = companyConfigurations.Values
            .Where(x => !string.IsNullOrWhiteSpace(x.Framework))
            .SelectMany(x => Requirements[x.Framework])
            .Concat(rootRequirements)
            .GroupBy(x => x.Code, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToArray();

        var topics = new List<GroupPolicyTopicConsistency>();
        foreach (var requirement in groupRequirements)
        {
            var companyRules = companyIds.OrderBy(id => id).Select(companyId =>
            {
                var configuration = companyConfigurations[companyId];
                if (string.IsNullOrWhiteSpace(configuration.Jurisdiction) ||
                    string.IsNullOrWhiteSpace(configuration.Framework))
                    return (CompanyId: companyId, Rule: (FrameworkAccountingPolicyRule?)null,
                        Status: "Company jurisdiction/framework configuration required");

                if (!Requirements[configuration.Framework].Any(x => x.Code == requirement.Code))
                    return (CompanyId: companyId, Rule: (FrameworkAccountingPolicyRule?)null,
                        Status: "Topic is not applicable in the company's configured framework catalogue");

                var candidates = rules.Where(rule => rule.CompanyId == companyId &&
                        rule.JurisdictionCode == configuration.Jurisdiction &&
                        rule.FrameworkCode == configuration.Framework &&
                        rule.TopicCode == requirement.Code && rule.Status == "Published" &&
                        rule.EffectiveFrom.Date <= asOf &&
                        (!rule.EffectiveTo.HasValue || rule.EffectiveTo.Value.Date >= asOf))
                    .ToArray();
                var winningLayer = candidates.Any(rule => rule.IsLocalOverride);
                var winningCandidates = candidates.Where(rule => rule.IsLocalOverride == winningLayer).ToArray();
                if (winningCandidates.Length > 1)
                    return (CompanyId: companyId, Rule: (FrameworkAccountingPolicyRule?)null,
                        Status: "Ambiguous overlapping published policies");
                var effective = winningCandidates.SingleOrDefault();
                return (CompanyId: companyId, Rule: effective,
                    Status: effective == null ? "Policy configuration required" : "Configured");
            }).ToArray();

            var configuredRules = companyRules.Where(item => item.Rule != null)
                .Select(item => item.Rule!).ToArray();
            var signatures = configuredRules.Select(rule => JsonSerializer.Serialize(new
            {
                rule.FrameworkCode, rule.StandardEdition, rule.StandardReference,
                rule.RecognitionPolicy, rule.MeasurementPolicy, rule.PresentationPolicy,
                rule.DisclosureTemplateJson, rule.IsLocalOverride, rule.LocalAuthority,
                rule.LocalInstrumentReference, rule.LocalPronouncementReference,
                rule.ExecutableTreatmentCode, rule.TreatmentParametersJson
            }, JsonOptions)).Distinct(StringComparer.Ordinal).Count();
            var notApplicableStatus = "Topic is not applicable in the company's configured framework catalogue";
            // A framework-exclusive topic is not a missing policy for companies using a
            // different framework. It is, however, not comparable across those entities:
            // the report must preserve that boundary rather than manufacture equivalence.
            var complete = companyRules.All(item => item.Rule != null || item.Status == notApplicableStatus);
            var hasNonApplicableEntities = companyRules.Any(item => item.Status == notApplicableStatus);
            var applicableFrameworks = companyConfigurations.Values
                .Where(configuration => !string.IsNullOrWhiteSpace(configuration.Framework) &&
                    Requirements[configuration.Framework].Any(x => x.Code == requirement.Code))
                .Select(configuration => configuration.Framework)
                .Distinct(StringComparer.Ordinal).ToArray();
            var consistent = complete && signatures == 1 && !hasNonApplicableEntities;
            var comparisonBasis = applicableFrameworks.Length > 1
                ? "Topic is present in multiple reporting frameworks; framework-specific policy differences require group accountant assessment and no equivalence is assumed"
                : hasNonApplicableEntities
                    ? "Framework-specific topic; companies using other configured frameworks are not applicable and no cross-framework equivalence is assumed"
                    : ConfiguredJurisdictionCount(companyConfigurations) > 1
                        ? "Same reporting framework across jurisdictions; effective local overlays and policy choices are compared"
                        : "Same reporting framework and jurisdiction policy comparison";
            var companyStatuses = companyRules.Select(item =>
            {
                var configuration = companyConfigurations[item.CompanyId];
                var status = item.Rule is null
                    ? item.Status
                    : consistent
                        ? "Aligned"
                        : "Policy difference requires group accountant assessment";
                return new GroupCompanyPolicyStatus(item.CompanyId, status,
                    item.Rule?.Version, item.Rule?.StandardEdition, item.Rule?.StandardReference,
                    item.Rule?.IsLocalOverride ?? false, item.Rule?.LocalPronouncementReference)
                {
                    JurisdictionCode = string.IsNullOrWhiteSpace(configuration.Jurisdiction)
                        ? null : configuration.Jurisdiction,
                    FrameworkCode = string.IsNullOrWhiteSpace(configuration.Framework)
                        ? null : configuration.Framework
                };
            }).ToArray();
            topics.Add(new GroupPolicyTopicConsistency(requirement.Code, requirement.Name,
                complete, consistent, companyStatuses) { ComparisonBasis = comparisonBasis });
        }

        var allConfigured = companyConfigurations.Values.All(x =>
            !string.IsNullOrWhiteSpace(x.Jurisdiction) && !string.IsNullOrWhiteSpace(x.Framework));
        var configuredFrameworks = companyConfigurations.Values.Where(x =>
            !string.IsNullOrWhiteSpace(x.Framework)).Select(x => x.Framework)
            .Distinct(StringComparer.Ordinal).ToArray();
        var configuredJurisdictions = companyConfigurations.Values.Where(x =>
            !string.IsNullOrWhiteSpace(x.Jurisdiction)).Select(x => x.Jurisdiction)
            .Distinct(StringComparer.Ordinal).ToArray();
        var crossJurisdiction = configuredJurisdictions.Length > 1;
        var crossFramework = configuredFrameworks.Length > 1;
        var policyComplete = allConfigured && topics.All(topic => topic.Complete);
        var policyConsistent = policyComplete && topics.All(topic => topic.Consistent);
        var boundary = "Each legal entity is assessed using its own effective tenant-jurisdiction and reporting-framework configuration. The requested root framework is the group presentation basis; local framework differences and local pronouncements are not overridden or treated as equivalent, and no parent policy is imposed on a subsidiary. Missing jurisdiction configuration, unsupported topic equivalence, divergent policy choices and local overrides require documented group-accountant assessment and independent approval. This control does not certify compliance.";
        if (crossJurisdiction || crossFramework)
            boundary += $" This group spans {configuredJurisdictions.Length} jurisdiction(s) and {configuredFrameworks.Length} reporting framework(s); local policy alignment is not assumed.";
        if (!allConfigured)
            boundary += " One or more group companies lack an authoritative jurisdiction/framework profile; the group policy assessment is incomplete.";

        var differenceCases = await ListGroupPolicyDifferenceCasesAsync(rootCompanyId, ct);
        var relevantCases = differenceCases.Where(x => x.FrameworkCode == normalizedFramework &&
            x.JurisdictionCode == normalizedJurisdiction && x.AsOfDate.Date == asOf).ToArray();
        var approvedTopics = relevantCases.Where(x => x.Status is "Approved" or "Resolved")
            .Select(x => x.TopicCode).ToHashSet(StringComparer.Ordinal);
        var ungovernedDifferences = topics.Where(x => x.Complete && !x.Consistent &&
                !x.ComparisonBasis.StartsWith("Framework-specific topic;", StringComparison.Ordinal) &&
                !approvedTopics.Contains(x.TopicCode))
            .Select(x => x.TopicCode).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        return new GroupAccountingPolicyConsistencyReport(rootCompanyId, normalizedFramework,
            normalizedJurisdiction, asOf, companyIds.Count, policyComplete, policyConsistent,
            topics, boundary)
        {
            DifferenceCases = relevantCases,
            UngovernedDifferenceTopics = ungovernedDifferences
        };
    }

    private static int ConfiguredJurisdictionCount(
        IReadOnlyDictionary<Guid, (string Jurisdiction, string Framework)> configurations) =>
        configurations.Values.Where(x => !string.IsNullOrWhiteSpace(x.Jurisdiction))
            .Select(x => x.Jurisdiction).Distinct(StringComparer.Ordinal).Count();

    public async Task<IReadOnlyList<GroupPolicyDifferenceCase>> ListGroupPolicyDifferenceCasesAsync(
        Guid rootCompanyId, CancellationToken ct = default)
    {
        var prefix = GroupPolicyDifferenceKeyPrefix(rootCompanyId);
        return (await _db.CompanySettings.AsNoTracking()
                .Where(x => x.CompanyId == rootCompanyId && x.Key.StartsWith(prefix))
                .Select(x => x.Value).ToListAsync(ct))
            .Select(value => JsonSerializer.Deserialize<GroupPolicyDifferenceCase>(value, JsonOptions))
            .Where(value => value != null).Cast<GroupPolicyDifferenceCase>()
            .OrderBy(x => x.RemediationDueDate).ThenBy(x => x.TopicCode, StringComparer.Ordinal).ToArray();
    }

    public async Task<GroupPolicyDifferenceCase> CreateGroupPolicyDifferenceCaseAsync(
        Guid rootCompanyId, Guid actorId, GroupPolicyDifferenceDraftRequest request, CancellationToken ct = default)
    {
        if (rootCompanyId == Guid.Empty || actorId == Guid.Empty || request.RemediationOwnerId == Guid.Empty)
            throw new InvalidOperationException("A root company, preparer and remediation owner are required.");
        if (request.RemediationOwnerId == actorId)
            throw new InvalidOperationException("The case preparer cannot also be the assigned remediation owner.");
        var framework = NormalizeFramework(request.FrameworkCode);
        var jurisdiction = NormalizeJurisdiction(request.JurisdictionCode);
        var topic = NormalizeTopic(request.TopicCode);
        var report = await GetGroupPolicyConsistencyAsync(rootCompanyId, jurisdiction, framework, request.AsOfDate, ct);
        var topicStatus = report.Topics.SingleOrDefault(x => x.TopicCode == topic)
            ?? throw new InvalidOperationException("The topic is not in the controlled group framework catalogue.");
        if (!topicStatus.Complete)
            throw new InvalidOperationException("Missing company policies or jurisdiction/framework profiles must be completed before a policy-difference case can be approved.");
        if (topicStatus.Consistent)
            throw new InvalidOperationException("A policy-difference case cannot be opened for a topic already assessed as consistent.");
        if (topicStatus.ComparisonBasis.StartsWith("Framework-specific topic;", StringComparison.Ordinal))
            throw new InvalidOperationException("A framework-exclusive topic is not a cross-framework policy difference; retain its not-applicable status and assess its group-presentation consequences separately.");
        if (string.IsNullOrWhiteSpace(request.DifferenceSummary) || request.DifferenceSummary.Trim().Length < 20 ||
            string.IsNullOrWhiteSpace(request.AccountingAssessment) || request.AccountingAssessment.Trim().Length < 30 ||
            string.IsNullOrWhiteSpace(request.RemediationAction) || request.RemediationAction.Trim().Length < 20 ||
            request.RemediationDueDate.Date < DateTime.UtcNow.Date)
            throw new InvalidOperationException("A substantive difference, accounting assessment, dated remediation action and future due date are required.");
        var evidence = (request.EvidenceReferences ?? Array.Empty<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (evidence.Length == 0 || evidence.Any(x => x.Length > 500))
            throw new InvalidOperationException("At least one bounded source or working-paper evidence reference is required.");
        var item = new GroupPolicyDifferenceCase(Guid.NewGuid(), rootCompanyId, framework, jurisdiction,
            request.AsOfDate.Date, topic, request.DifferenceSummary.Trim(), request.AccountingAssessment.Trim(),
            request.RemediationAction.Trim(), request.RemediationOwnerId, request.RemediationDueDate.Date,
            evidence, "Draft", actorId, DateTime.UtcNow, null, null, null, null, null, null,
            Array.Empty<string>());
        var key = GroupPolicyDifferenceKeyPrefix(rootCompanyId) + item.CaseId.ToString("N");
        await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync(
                $"group-policy-difference-topic:{rootCompanyId:N}:{framework}:{jurisdiction}:{topic}:{request.AsOfDate:yyyyMMdd}", token);
            var latestReport = await GetGroupPolicyConsistencyAsync(
                rootCompanyId, jurisdiction, framework, request.AsOfDate, token);
            var latestTopic = latestReport.Topics.SingleOrDefault(x => x.TopicCode == topic);
            if (latestTopic == null || !latestTopic.Complete || latestTopic.Consistent ||
                latestTopic.ComparisonBasis.StartsWith("Framework-specific topic;", StringComparison.Ordinal))
                throw new InvalidOperationException("The underlying policy difference changed before the case was committed; refresh the group policy assessment.");
            var existingJson = await _db.CompanySettings.AsNoTracking()
                .Where(x => x.CompanyId == rootCompanyId &&
                    x.Key.StartsWith(GroupPolicyDifferenceKeyPrefix(rootCompanyId)))
                .Select(x => x.Value).ToListAsync(token);
            var duplicateActiveCase = existingJson.Select(value =>
                    JsonSerializer.Deserialize<GroupPolicyDifferenceCase>(value, JsonOptions))
                .Any(existing => existing != null && existing.FrameworkCode == framework &&
                    existing.JurisdictionCode == jurisdiction && existing.TopicCode == topic &&
                    existing.AsOfDate.Date == request.AsOfDate.Date && existing.Status != "Resolved");
            if (duplicateActiveCase)
                throw new InvalidOperationException("An unresolved or approved group policy-difference case already exists for this topic and reporting date.");
            await _db.AcquireTransactionLockAsync($"group-policy-difference:{rootCompanyId:N}:{item.CaseId:N}", token);
            _db.CompanySettings.Add(new CompanySetting { CompanyId = rootCompanyId, Key = key,
                Value = JsonSerializer.Serialize(item, JsonOptions) });
            _audit.Record(rootCompanyId, actorId, "GroupPolicyDifference.DraftCreated", "Reporting",
                nameof(GroupPolicyDifferenceCase), item.CaseId, null,
                new { item.TopicCode, item.FrameworkCode, item.JurisdictionCode, item.RemediationOwnerId, item.RemediationDueDate });
            await _db.SaveChangesAsync(token);
        }, ct);
        return item;
    }

    public Task<GroupPolicyDifferenceCase> ReviewGroupPolicyDifferenceCaseAsync(
        Guid rootCompanyId, Guid caseId, Guid reviewerId, CancellationToken ct = default) =>
        ChangeGroupPolicyDifferenceCaseAsync(rootCompanyId, caseId, reviewerId, "Draft", "Reviewed",
            item => item with { Status = "Reviewed", ReviewedBy = reviewerId, ReviewedAt = DateTime.UtcNow },
            "GroupPolicyDifference.Reviewed", ct);

    public Task<GroupPolicyDifferenceCase> ApproveGroupPolicyDifferenceCaseAsync(
        Guid rootCompanyId, Guid caseId, Guid approverId, CancellationToken ct = default) =>
        ChangeGroupPolicyDifferenceCaseAsync(rootCompanyId, caseId, approverId, "Reviewed", "Approved",
            item => item with { Status = "Approved", ApprovedBy = approverId, ApprovedAt = DateTime.UtcNow },
            "GroupPolicyDifference.Approved", ct);

    public Task<GroupPolicyDifferenceCase> ReturnGroupPolicyDifferenceCaseForRemediationAsync(
        Guid rootCompanyId, Guid caseId, Guid reviewerId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 20)
            throw new InvalidOperationException("A substantive remediation-return reason is required.");
        return ReturnForRemediationCoreAsync(rootCompanyId, caseId, reviewerId, reason.Trim(), ct);
    }

    private async Task<GroupPolicyDifferenceCase> ReturnForRemediationCoreAsync(
        Guid rootCompanyId, Guid caseId, Guid reviewerId, string reason, CancellationToken ct)
    {
        var current = (await ListGroupPolicyDifferenceCasesAsync(rootCompanyId, ct))
            .SingleOrDefault(x => x.CaseId == caseId)
            ?? throw new InvalidOperationException("Group policy-difference case not found.");
        if (current.Status is not ("Draft" or "Reviewed"))
            throw new InvalidOperationException("Only a Draft or Reviewed policy-difference case can be returned for remediation.");
        return await ChangeGroupPolicyDifferenceCaseAsync(rootCompanyId, caseId, reviewerId,
            current.Status, "RemediationRequired",
            item => item with { Status = "RemediationRequired",
                AccountingAssessment = item.AccountingAssessment + " | Review return: " + reason,
                ReviewedBy = reviewerId, ReviewedAt = DateTime.UtcNow },
            "GroupPolicyDifference.ReturnedForRemediation", ct);
    }

    public async Task<GroupPolicyDifferenceCase> ResubmitGroupPolicyDifferenceCaseAsync(
        Guid rootCompanyId, Guid caseId, Guid remediationOwnerId, string revisedAssessment,
        string revisedAction, IReadOnlyList<string> remediationEvidence, DateTime revisedDueDate,
        CancellationToken ct = default)
    {
        var evidence = (remediationEvidence ?? Array.Empty<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (string.IsNullOrWhiteSpace(revisedAssessment) || revisedAssessment.Trim().Length < 30 ||
            string.IsNullOrWhiteSpace(revisedAction) || revisedAction.Trim().Length < 20 ||
            evidence.Length == 0 || revisedDueDate.Date < DateTime.UtcNow.Date)
            throw new InvalidOperationException("A revised assessment, remediation action, evidence and future due date are required.");
        return await ChangeGroupPolicyDifferenceCaseAsync(rootCompanyId, caseId, remediationOwnerId,
            "RemediationRequired", "Draft",
            item =>
            {
                if (remediationOwnerId != item.RemediationOwnerId)
                    throw new InvalidOperationException("Only the assigned remediation owner may resubmit this case.");
                return item with { Status = "Draft", AccountingAssessment = revisedAssessment.Trim(),
                    RemediationAction = revisedAction.Trim(), EvidenceReferences = evidence,
                    RemediationDueDate = revisedDueDate.Date, ReviewedBy = null, ReviewedAt = null,
                    ApprovedBy = null, ApprovedAt = null, ResolvedBy = null, ResolvedAt = null,
                    ResolutionEvidence = Array.Empty<string>() };
            }, "GroupPolicyDifference.RemediationResubmitted", ct);
    }

    public async Task<GroupPolicyDifferenceCase> ResolveGroupPolicyDifferenceCaseAsync(
        Guid rootCompanyId, Guid caseId, Guid resolverId, IReadOnlyList<string> resolutionEvidence,
        CancellationToken ct = default)
    {
        var evidence = (resolutionEvidence ?? Array.Empty<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (evidence.Length == 0)
            throw new InvalidOperationException("Resolution requires at least one source-backed remediation evidence reference.");
        var cases = await ListGroupPolicyDifferenceCasesAsync(rootCompanyId, ct);
        var item = cases.SingleOrDefault(x => x.CaseId == caseId)
            ?? throw new InvalidOperationException("Group policy-difference case not found.");
        var report = await GetGroupPolicyConsistencyAsync(rootCompanyId, item.JurisdictionCode,
            item.FrameworkCode, item.AsOfDate, ct);
        var topic = report.Topics.SingleOrDefault(x => x.TopicCode == item.TopicCode);
        if (topic == null || !topic.Consistent)
            throw new InvalidOperationException("The underlying entity policies are still different or incomplete; attach remediation evidence and resolve the underlying policies before closing this case.");
        var policyCompanyIds = topic.Companies.Select(x => x.CompanyId).Distinct().OrderBy(x => x).ToArray();
        return await ChangeGroupPolicyDifferenceCaseAsync(rootCompanyId, caseId, resolverId, "Approved", "Resolved",
            item => item with { Status = "Resolved", ResolvedBy = resolverId,
                ResolvedAt = DateTime.UtcNow, ResolutionEvidence = evidence },
            "GroupPolicyDifference.Resolved", ct,
            async (current, token) =>
            {
                // Use the same advisory-lock key as entity policy transitions. Lock every
                // compared company in stable order so a policy cannot change between the
                // consistency recheck and case closure.
                foreach (var companyId in policyCompanyIds)
                    await _db.AcquireTransactionLockAsync(
                        $"reporting-policy:{companyId:N}:{current.JurisdictionCode}:{current.FrameworkCode}:{current.TopicCode}", token);
                var latest = await GetGroupPolicyConsistencyAsync(rootCompanyId, current.JurisdictionCode,
                    current.FrameworkCode, current.AsOfDate, token);
                var latestTopic = latest.Topics.SingleOrDefault(x => x.TopicCode == current.TopicCode);
                var latestCompanyIds = latestTopic?.Companies.Select(x => x.CompanyId).Distinct().OrderBy(x => x).ToArray()
                    ?? Array.Empty<Guid>();
                if (latestTopic == null || !latestTopic.Consistent ||
                    !policyCompanyIds.SequenceEqual(latestCompanyIds))
                    throw new InvalidOperationException("The underlying entity policies or group membership changed before case closure; refresh the group assessment and resolve every compared entity policy before closing this case.");
            });
    }

    private async Task<GroupPolicyDifferenceCase> ChangeGroupPolicyDifferenceCaseAsync(
        Guid rootCompanyId, Guid caseId, Guid actorId, string expectedStatus, string nextStatus,
        Func<GroupPolicyDifferenceCase, GroupPolicyDifferenceCase> change, string auditEvent,
        CancellationToken ct,
        Func<GroupPolicyDifferenceCase, CancellationToken, Task>? validateBeforeCommit = null)
    {
        if (rootCompanyId == Guid.Empty || caseId == Guid.Empty || actorId == Guid.Empty)
            throw new InvalidOperationException("A root company, case and actor are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"group-policy-difference:{rootCompanyId:N}:{caseId:N}", token);
            var key = GroupPolicyDifferenceKeyPrefix(rootCompanyId) + caseId.ToString("N");
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                x.CompanyId == rootCompanyId && x.Key == key, token)
                ?? throw new InvalidOperationException("Group policy-difference case not found in the root company scope.");
            var item = JsonSerializer.Deserialize<GroupPolicyDifferenceCase>(setting.Value, JsonOptions)
                ?? throw new InvalidOperationException("Group policy-difference case data is invalid.");
            if (validateBeforeCommit != null)
                await validateBeforeCommit(item, token);
            if (item.Status != expectedStatus)
                throw new InvalidOperationException($"Only a {expectedStatus} case can move to {nextStatus}.");
            if (actorId == item.CreatedBy ||
                (nextStatus != "RemediationRequired" && actorId == item.ReviewedBy) ||
                actorId == item.ApprovedBy ||
                (nextStatus != "Draft" && actorId == item.RemediationOwnerId))
                throw new InvalidOperationException("The preparer, reviewer and approver must be different people.");
            var updated = change(item);
            setting.Value = JsonSerializer.Serialize(updated, JsonOptions);
            _audit.Record(rootCompanyId, actorId, auditEvent, "Reporting",
                nameof(GroupPolicyDifferenceCase), item.CaseId, new { item.Status },
                new { updated.Status, updated.TopicCode, updated.RemediationOwnerId, updated.RemediationDueDate });
            await _db.SaveChangesAsync(token);
            return updated;
        }, ct);
    }

    private static string GroupPolicyDifferenceKeyPrefix(Guid rootCompanyId) =>
        $"reporting.group-policy-difference.v1:{rootCompanyId:N}:";

    public async Task<object> GetZimbabweAdoptionRegisterAsync(Guid companyId, CancellationToken ct = default)
    {
        var rows = await _db.CompanySettings.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.Key.StartsWith($"{KeyPrefix}ZW:"))
            .ToListAsync(ct);
        var localOverrides = rows.Select(x => Deserialize(x.Value)).Where(x => x.IsLocalOverride)
            .OrderBy(x => x.FrameworkCode, StringComparer.Ordinal).ThenBy(x => x.TopicCode, StringComparer.Ordinal)
            .ThenBy(x => x.EffectiveFrom).ToArray();
        return new
        {
            jurisdictionCode = "ZW",
            authority = "Public Accountants and Auditors Board (PAAB)",
            instrument = "Public Accountants and Auditors (Prescription of International Standards) Regulations, 2026",
            instrumentReference = "Statutory Instrument 137 of 2026",
            sourceUrl = "https://paab.org.zw/wp-content/uploads/2026/09/SI-137-OF-2026.pdf",
            prescribedStandardSettingBodies = new[]
            {
                new { code = "IASB", scope = "IFRS Accounting Standards and IFRS for SMEs Accounting Standard" },
                new { code = "ISSB", scope = "IFRS Sustainability Disclosure Standards" },
                new { code = "IPSASB", scope = "International Public Sector Accounting Standards" },
                new { code = "IAESB", scope = "International Education Standards" },
                new { code = "IAASB", scope = "International Standards on Auditing and assurance pronouncements" },
                new { code = "IESBA", scope = "International Code of Ethics and Independence Standards" }
            },
            localPronouncementPrecedence = "A local PAAB pronouncement issued by Government Gazette notice takes precedence over an inconsistent international standard to the extent of the inconsistency.",
            configuredLocalOverrides = localOverrides,
            registerStatus = "Instrument metadata and configured PAAB overrides only; entity applicability, current Gazette notices and the effective local pronouncement must be independently verified."
        };
    }

    private async Task<FrameworkAccountingPolicyRule> ChangeAsync(
        Guid companyId, string jurisdiction, string framework, string topic, int version, Guid actor,
        string expected, string next, Func<FrameworkAccountingPolicyRule, Guid, FrameworkAccountingPolicyRule> change,
        string auditEvent, CancellationToken ct)
    {
        var j = NormalizeJurisdiction(jurisdiction); var f = NormalizeFramework(framework); var t = NormalizeTopic(topic);
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"reporting-policy:{companyId:N}:{j}:{f}:{t}", token);
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == Key(j, f, t, version), token)
                ?? throw new InvalidOperationException("Framework accounting policy version not found.");
            var rule = Deserialize(setting.Value);
            if (rule.Status != expected) throw new InvalidOperationException($"Only a {expected} policy can move to {next}.");
            if (next == "Reviewed" && rule.CreatedBy == actor)
                throw new InvalidOperationException("The policy preparer cannot review their own policy.");
            if (next == "Approved" && (rule.CreatedBy == actor || rule.ReviewedBy == actor))
                throw new InvalidOperationException("The policy preparer and reviewer cannot approve the policy.");
            var changed = change(rule, actor);
            setting.Value = JsonSerializer.Serialize(changed, JsonOptions);
            _audit.Record(companyId, actor, auditEvent, "Reporting", nameof(FrameworkAccountingPolicyRule),
                rule.RuleId, new { rule.Status }, new { changed.Status, changed.TopicCode, changed.Version });
            await _db.SaveChangesAsync(token);
            return changed;
        }, ct);
    }

    private async Task<List<FrameworkAccountingPolicyRule>> ListCoreAsync(
        Guid companyId, string jurisdiction, string framework, string? topic, CancellationToken ct)
    {
        var prefix = $"{KeyPrefix}{jurisdiction}:{framework}:";
        var rows = await _db.CompanySettings.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.Key.StartsWith(prefix)).ToListAsync(ct);
        var rules = rows.Select(x => Deserialize(x.Value));
        return rules.Where(x => topic == null || x.TopicCode == topic).ToList();
    }

    private static string Key(string jurisdiction, string framework, string topic, int version) =>
        $"{KeyPrefix}{jurisdiction}:{framework}:{topic}:{version:D4}";

    private static FrameworkAccountingPolicyRule Deserialize(string value) =>
        JsonSerializer.Deserialize<FrameworkAccountingPolicyRule>(value, JsonOptions)
        ?? throw new InvalidOperationException("A stored framework accounting policy is empty or invalid.");

    private static string NormalizeFramework(string value)
    {
        var normalized = value.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_');
        return normalized switch { "IFRS_FOR_SMES" => "IFRS_FOR_SME", "USGAAP" => "US_GAAP", "IPSAS" => "IPSAS_ACCRUAL", _ => normalized };
    }

    private static string NormalizeJurisdiction(string value)
    {
        var normalized = value.Trim().ToUpperInvariant();
        if (normalized.Length != 2 || normalized.Any(x => !char.IsAsciiLetter(x)))
            throw new InvalidOperationException("Jurisdiction must be an ISO alpha-2 country code.");
        return normalized;
    }

    private static string NormalizeTopic(string value)
    {
        var normalized = value.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
        if (normalized.Length is < 2 or > 64 || normalized.Any(x => !(char.IsAsciiLetterOrDigit(x) || x == '-')))
            throw new InvalidOperationException("Topic code must contain only letters, digits and hyphens.");
        return normalized;
    }

    private static bool RangesOverlap(DateTime fromA, DateTime? toA, DateTime fromB, DateTime? toB) =>
        (!toA.HasValue || fromB.Date <= toA.Value.Date) &&
        (!toB.HasValue || fromA.Date <= toB.Value.Date);

    private static string StandardReference(string framework, string topic) => (framework, topic) switch
    {
        ("IFRS", "presentation") => "IAS 1 / IFRS 18 (effective 2027)",
        ("IFRS", "cash-flows") => "IAS 7",
        ("IFRS", "consolidation") => "IFRS 10",
        ("IFRS", "revenue") => "IFRS 15",
        ("IFRS", "leases") => "IFRS 16",
        ("IFRS", "financial-instruments") => "IFRS 9",
        ("IFRS", "inventory") => "IAS 2",
        ("IFRS", "ppe") => "IAS 16",
        ("IFRS", "impairment") => "IAS 36",
        ("IFRS", "provisions") => "IAS 37",
        ("IFRS", "income-tax") => "IAS 12",
        ("IFRS", "employee-benefits") => "IAS 19",
        ("IFRS", "foreign-currency") => "IAS 21",
        ("IFRS", "related-parties") => "IAS 24",
        ("IFRS", "segments") => "IFRS 8",
        ("IFRS", "subsequent-events") => "IAS 10",
        ("IFRS", "fair-value") => "IFRS 13",
        ("IFRS", "agriculture") => "IAS 41",
        ("IFRS_FOR_SME", "presentation") => "IFRS for SMEs 2025, Sections 3–8",
        ("IFRS_FOR_SME", "cash-flows") => "IFRS for SMEs 2025, Section 7",
        ("IFRS_FOR_SME", "consolidation") => "IFRS for SMEs 2025, Section 9 and November 2026 consolidation-exception amendments (effective 2027)",
        ("IFRS_FOR_SME", "financial-instruments") => "IFRS for SMEs 2025, Sections 11–12",
        ("IFRS_FOR_SME", "fair-value") => "IFRS for SMEs 2025, Section 12",
        ("IFRS_FOR_SME", "inventory") => "IFRS for SMEs 2025, Section 13",
        ("IFRS_FOR_SME", "ppe") => "IFRS for SMEs 2025, Section 17",
        ("IFRS_FOR_SME", "leases") => "IFRS for SMEs 2025, Section 20",
        ("IFRS_FOR_SME", "revenue") => "IFRS for SMEs 2025, Section 23",
        ("IFRS_FOR_SME", "employee-benefits") => "IFRS for SMEs 2025, Section 28",
        ("IFRS_FOR_SME", "income-tax") => "IFRS for SMEs 2025, Section 29",
        ("IFRS_FOR_SME", "foreign-currency") => "IFRS for SMEs 2025, Section 30",
        ("US_GAAP", "presentation") => "FASB ASC Topic 205",
        ("US_GAAP", "cash-flows") => "FASB ASC Topic 230",
        ("US_GAAP", "consolidation") => "FASB ASC Topic 810",
        ("US_GAAP", "revenue") => "FASB ASC Topic 606",
        ("US_GAAP", "leases") => "FASB ASC Topic 842",
        ("US_GAAP", "financial-instruments") => "FASB ASC Topic 326",
        ("US_GAAP", "inventory") => "FASB ASC Topic 330",
        ("US_GAAP", "ppe") => "FASB ASC Topic 360",
        ("US_GAAP", "income-tax") => "FASB ASC Topic 740",
        ("US_GAAP", "employee-benefits") => "FASB ASC Topic 715",
        ("US_GAAP", "foreign-currency") => "FASB ASC Topic 830",
        ("US_GAAP", "related-parties") => "FASB ASC Topic 850",
        ("US_GAAP", "segments") => "FASB ASC Topic 280",
        ("US_GAAP", "subsequent-events") => "FASB ASC Topic 855",
        ("US_GAAP", "fair-value") => "FASB ASC Topic 820",
        ("IPSAS_ACCRUAL", "presentation") => "IPSAS 1",
        ("IPSAS_ACCRUAL", "cash-flows") => "IPSAS 2",
        ("IPSAS_ACCRUAL", "consolidation") => "IPSAS 35",
        ("IPSAS_ACCRUAL", "revenue") => "IPSAS 47",
        ("IPSAS_ACCRUAL", "leases") => "IPSAS 43",
        ("IPSAS_ACCRUAL", "financial-instruments") => "IPSAS 41",
        ("IPSAS_ACCRUAL", "inventory") => "IPSAS 12",
        ("IPSAS_ACCRUAL", "ppe") => "IPSAS 45",
        ("IPSAS_ACCRUAL", "impairment") => "IPSAS 21 / IPSAS 26",
        ("IPSAS_ACCRUAL", "provisions") => "IPSAS 19",
        ("IPSAS_ACCRUAL", "employee-benefits") => "IPSAS 39",
        ("IPSAS_ACCRUAL", "foreign-currency") => "IPSAS 4",
        ("IPSAS_ACCRUAL", "related-parties") => "IPSAS 20",
        ("IPSAS_ACCRUAL", "segments") => "IPSAS 18",
        ("IPSAS_ACCRUAL", "budget-comparison") => "IPSAS 24",
        ("IPSAS_ACCRUAL", "non-exchange-revenue") => "IPSAS 47",
        ("IPSAS_ACCRUAL", "service-concessions") => "IPSAS 32",
        ("IPSAS_ACCRUAL", "heritage-assets") => "IPSAS 45 / IPSAS 46",
        ("IPSAS_CASH", "cash-basis-recognition") => "Cash Basis IPSAS",
        ("IPSAS_CASH", "cash-flows") => "Cash Basis IPSAS",
        ("IPSAS_CASH", "controlled-entities") => "Cash Basis IPSAS",
        ("IPSAS_CASH", "third-party-payments") => "Cash Basis IPSAS",
        ("IPSAS_CASH", "disclosures") => "Cash Basis IPSAS",
        ("IFRS", "accounting-policies-estimates-errors") => "IAS 8",
        ("IFRS", "intangible-assets") => "IAS 38",
        ("IFRS", "investment-property") => "IAS 40",
        ("IFRS", "business-combinations") => "IFRS 3",
        ("IFRS", "government-grants-transfers") => "IAS 20",
        ("IFRS", "borrowing-costs") => "IAS 23",
        ("IFRS", "associates-joint-ventures") => "IAS 28 / IFRS 11 / IFRS 12",
        ("IFRS_FOR_SME", "accounting-policies-estimates-errors") => "IFRS for SMEs 2025, Section 10",
        ("IFRS_FOR_SME", "intangible-assets") => "IFRS for SMEs 2025, Section 18",
        ("IFRS_FOR_SME", "investment-property") => "IFRS for SMEs 2025, Section 16",
        ("IFRS_FOR_SME", "business-combinations") => "IFRS for SMEs 2025, Section 19",
        ("IFRS_FOR_SME", "government-grants-transfers") => "IFRS for SMEs 2025, Section 24",
        ("IFRS_FOR_SME", "borrowing-costs") => "IFRS for SMEs 2025, Section 25",
        ("IFRS_FOR_SME", "associates-joint-ventures") => "IFRS for SMEs 2025, Section 14",
        ("US_GAAP", "accounting-policies-estimates-errors") => "FASB ASC Topic 250",
        ("US_GAAP", "intangible-assets") => "FASB ASC Topic 350",
        ("US_GAAP", "investment-property") => "FASB ASC Topic 970",
        ("US_GAAP", "business-combinations") => "FASB ASC Topic 805",
        ("US_GAAP", "government-grants-transfers") => "FASB ASC Topic 832 (ASU 2025-10) for business entities; ASC 958-605 for not-for-profit contributions",
        ("US_GAAP", "borrowing-costs") => "FASB ASC Topic 835-20",
        ("US_GAAP", "associates-joint-ventures") => "FASB ASC Topics 323 and 810",
        ("IPSAS_ACCRUAL", "accounting-policies-estimates-errors") => "IPSAS 3",
        ("IPSAS_ACCRUAL", "intangible-assets") => "IPSAS 31",
        ("IPSAS_ACCRUAL", "investment-property") => "IPSAS 16 / IPSAS 46",
        ("IPSAS_ACCRUAL", "business-combinations") => "IPSAS 40",
        ("IPSAS_ACCRUAL", "borrowing-costs") => "IPSAS 5",
        ("IPSAS_ACCRUAL", "associates-joint-ventures") => "IPSAS 36 / IPSAS 37 / IPSAS 38",
        ("IFRS_FOR_SME", "agriculture") => "IFRS for SMEs 2025, Section 34",
        ("IFRS_FOR_SME", "specialised") => "IFRS for SMEs 2025, Sections 34 and 35",
        ("US_GAAP", "agriculture") => "FASB ASC Topic 905",
        ("IPSAS_ACCRUAL", "income-tax") => "No direct corporate income-tax equivalent; assess tax revenue under IPSAS 47 and local law",
        ("IPSAS_ACCRUAL", "government-grants-transfers") => "IPSAS 47 / IPSAS 48; assess transition from IPSAS 23 by effective date",
        ("IPSAS_ACCRUAL", "subsequent-events") => "IPSAS 14",
        ("IFRS", "share-based-payments") => "IFRS 2",
        ("IFRS", "held-for-sale-discontinued-operations") => "IFRS 5",
        ("IFRS", "insurance-contracts") => "IFRS 17",
        ("IFRS", "earnings-per-share") => "IAS 33",
        ("IFRS", "interim-financial-reporting") => "IAS 34",
        ("IFRS", "hyperinflation") => "IAS 29",
        ("IFRS", "exploration-evaluation") => "IFRS 6",
        ("IFRS", "social-benefits") => "IAS 19 / IAS 37; assess the substance of the scheme and applicable legal obligations",
        ("IFRS_FOR_SME", "share-based-payments") => "IFRS for SMEs 2025, Section 26",
        ("IFRS_FOR_SME", "held-for-sale-discontinued-operations") => "IFRS for SMEs 2025, Sections 17 and 27; no separate IFRS 5 classification model",
        ("IFRS_FOR_SME", "insurance-contracts") => "No standalone insurance-contract section; confirm entity eligibility and applicable full-IFRS requirements",
        ("IFRS_FOR_SME", "earnings-per-share") => "No standalone earnings-per-share section; assess legal and regulatory requirements",
        ("IFRS_FOR_SME", "interim-financial-reporting") => "No standalone interim-reporting section; assess legal and regulatory requirements",
        ("IFRS_FOR_SME", "hyperinflation") => "IFRS for SMEs 2025, Section 31",
        ("IFRS_FOR_SME", "exploration-evaluation") => "IFRS for SMEs 2025, Section 34 (specialised activities)",
        ("IFRS_FOR_SME", "social-benefits") => "IFRS for SMEs 2025, Sections 28 and 21; no separate social-benefits standard",
        ("US_GAAP", "share-based-payments") => "FASB ASC Topic 718",
        ("US_GAAP", "held-for-sale-discontinued-operations") => "FASB ASC Topics 360-10 and 205-20",
        ("US_GAAP", "insurance-contracts") => "FASB ASC Topic 944",
        ("US_GAAP", "earnings-per-share") => "FASB ASC Topic 260",
        ("US_GAAP", "interim-financial-reporting") => "FASB ASC Topic 270",
        ("US_GAAP", "hyperinflation") => "FASB ASC Topic 830-10-45",
        ("US_GAAP", "exploration-evaluation") => "FASB ASC Topics 932 (oil and gas) and 930 (mining)",
        ("US_GAAP", "social-benefits") => "FASB ASC Topics 712 and 958, as applicable to the benefit arrangement and entity",
        ("IPSAS_ACCRUAL", "share-based-payments") => "No dedicated IPSAS; assess employee-benefit and remuneration obligations under IPSAS 39 and local law",
        ("IPSAS_ACCRUAL", "held-for-sale-discontinued-operations") => "No direct IFRS 5 equivalent; assess presentation and asset measurement under IPSAS 1, 45 and 46",
        ("IPSAS_ACCRUAL", "insurance-contracts") => "No dedicated IPSAS insurance-contract standard; assess financial instruments, revenue and contractual obligations under IPSAS 41 and 47",
        ("IPSAS_ACCRUAL", "earnings-per-share") => "No dedicated IPSAS earnings-per-share requirement; assess jurisdictional reporting requirements",
        ("IPSAS_ACCRUAL", "interim-financial-reporting") => "No dedicated IPSAS interim-reporting standard; assess jurisdictional reporting requirements",
        ("IPSAS_ACCRUAL", "hyperinflation") => "IPSAS 10",
        ("IPSAS_ACCRUAL", "exploration-evaluation") => "No dedicated IPSAS extractive-activities standard; assess IPSAS 45 and 46 and sector requirements",
        ("IPSAS_ACCRUAL", "social-benefits") => "IPSAS 42",
        ("IFRS", "ifrs18-transition") => "IFRS 18, Appendix C transition requirements and related amendments",
        ("IFRS", "first-time-adoption") => "IFRS 1",
        ("IFRS_FOR_SME", "first-time-adoption") => "IFRS for SMEs 2025, Section 35",
        ("IFRS_FOR_SME", "third-edition-transition") => "IFRS for SMEs 2025, Appendix A transition requirements and Section 23; November 2026 Consolidation Exception amendment",
        ("IPSAS_ACCRUAL", "first-time-adoption") => "IPSAS 33",
        ("IFRS", "notes-disclosures") => "IFRS Accounting Standards topic-specific presentation and disclosure requirements",
        ("IFRS_FOR_SME", "notes-disclosures") => "IFRS for SMEs 2025, Sections 3–8 and topic-specific disclosure requirements",
        ("US_GAAP", "notes-disclosures") => "FASB ASC Topic 235 and applicable topic-specific disclosure requirements",
        ("IPSAS_ACCRUAL", "notes-disclosures") => "IPSAS 1 and topic-specific IPSAS disclosure requirements",
        ("IPSAS_ACCRUAL", "public-sector-statements") => "IPSAS 1, IPSAS 2, IPSAS 24 and applicable public-sector topic standards",
        _ => "Confirm applicable current edition in the authoritative standard-setter source"
    };
}
