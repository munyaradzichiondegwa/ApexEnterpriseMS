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
    string ComplianceBoundary);

/// <summary>
/// Effective-dated, maker-checker accounting-policy configuration for framework-specific
/// recognition, measurement, presentation and disclosure. It stores entity-approved policy
/// decisions and disclosure schemas, never copyrighted standards text or pre-certified answers.
/// Zimbabwe PAAB local pronouncements are a separate higher-precedence policy layer and do not
/// silently change the selected accounting framework.
/// </summary>
public sealed class FrameworkAccountingRuleService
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
                ("ifrs18-transition", "IFRS 18 first-application transition and comparative restatement"),
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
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
    string ComplianceBoundary);

/// <summary>
/// Effective-dated, maker-checker accounting-policy configuration for framework-specific
/// recognition, measurement, presentation and disclosure. It stores entity-approved policy
/// decisions and disclosure schemas, never copyrighted standards text or pre-certified answers.
/// Zimbabwe PAAB local pronouncements are a separate higher-precedence policy layer and do not
/// silently change the selected accounting framework.
/// </summary>
public sealed class FrameworkAccountingRuleService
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
                ("ifrs18-transition", "IFRS 18 first-application transition and comparative restatement"),
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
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
    string ComplianceBoundary);

/// <summary>
/// Effective-dated, maker-checker accounting-policy configuration for framework-specific
/// recognition, measurement, presentation and disclosure. It stores entity-approved policy
/// decisions and disclosure schemas, never copyrighted standards text or pre-certified answers.
/// Zimbabwe PAAB local pronouncements are a separate higher-precedence policy layer and do not
/// silently change the selected accounting framework.
/// </summary>
public sealed class FrameworkAccountingRuleService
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
                ("ifrs18-transition", "IFRS 18 first-application transition and comparative restatement"),
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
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
    string ComplianceBoundary);

/// <summary>
/// Effective-dated, maker-checker accounting-policy configuration for framework-specific
/// recognition, measurement, presentation and disclosure. It stores entity-approved policy
/// decisions and disclosure schemas, never copyrighted standards text or pre-certified answers.
/// Zimbabwe PAAB local pronouncements are a separate higher-precedence policy layer and do not
/// silently change the selected accounting framework.
/// </summary>
public sealed class FrameworkAccountingRuleService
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
                ("ifrs18-transition", "IFRS 18 first-application transition and comparative restatement"),
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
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
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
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
    string ComplianceBoundary);

/// <summary>
/// Effective-dated, maker-checker accounting-policy configuration for framework-specific
/// recognition, measurement, presentation and disclosure. It stores entity-approved policy
/// decisions and disclosure schemas, never copyrighted standards text or pre-certified answers.
/// Zimbabwe PAAB local pronouncements are a separate higher-precedence policy layer and do not
/// silently change the selected accounting framework.
/// </summary>
public sealed class FrameworkAccountingRuleService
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
                ("ifrs18-transition", "IFRS 18 first-application transition and comparative restatement"),
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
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
    string ComplianceBoundary);

/// <summary>
/// Effective-dated, maker-checker accounting-policy configuration for framework-specific
/// recognition, measurement, presentation and disclosure. It stores entity-approved policy
/// decisions and disclosure schemas, never copyrighted standards text or pre-certified answers.
/// Zimbabwe PAAB local pronouncements are a separate higher-precedence policy layer and do not
/// silently change the selected accounting framework.
/// </summary>
public sealed class FrameworkAccountingRuleService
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
                ("ifrs18-transition", "IFRS 18 first-application transition and comparative restatement"),
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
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
    string ComplianceBoundary);

/// <summary>
/// Effective-dated, maker-checker accounting-policy configuration for framework-specific
/// recognition, measurement, presentation and disclosure. It stores entity-approved policy
/// decisions and disclosure schemas, never copyrighted standards text or pre-certified answers.
/// Zimbabwe PAAB local pronouncements are a separate higher-precedence policy layer and do not
/// silently change the selected accounting framework.
/// </summary>
public sealed class FrameworkAccountingRuleService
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
                ("ifrs18-transition", "IFRS 18 first-application transition and comparative restatement"),
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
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
    string ComplianceBoundary);

/// <summary>
/// Effective-dated, maker-checker accounting-policy configuration for framework-specific
/// recognition, measurement, presentation and disclosure. It stores entity-approved policy
/// decisions and disclosure schemas, never copyrighted standards text or pre-certified answers.
/// Zimbabwe PAAB local pronouncements are a separate higher-precedence policy layer and do not
/// silently change the selected accounting framework.
/// </summary>
public sealed class FrameworkAccountingRuleService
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
                ("ifrs18-transition", "IFRS 18 first-application transition and comparative restatement"),
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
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
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("notes-disclosures", "Complete framework-specific notes and disclosure requirements"),
                ("accounting-policies-estimates-errors", "Accounting policies, estimates and errors"),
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
                ("notes-disclosures", "Complete IPSAS notes and disclosure requirements"),
                ("public-sector-statements", "IPSAS public-sector statement set, service performance and budget accountability"),
                ("accounting-policies-estimates-errors", "Accounting policies, changes in estimates and errors"),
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
            if (!FrameworkAccountingTreatmentEngine.IsSupported(framework, topic, request.ExecutableTreatmentCode))
                throw new InvalidOperationException("The executable treatment code is not supported for this framework/topic. Select a registered framework-specific engine treatment.");
            if (string.IsNullOrWhiteSpace(request.TreatmentParametersJson))
                throw new InvalidOperationException("Executable treatments require a valid treatment-parameter JSON object.");
            try
            {
                using var parameters = JsonDocument.Parse(request.TreatmentParametersJson);
                if (parameters.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("Treatment parameters must be a JSON object.");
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
                    selected.ExecutableTreatmentCode != null
                        ? "Executable topic treatment configured — independent accounting validation pending"
                        : "Policy configured — executable accounting treatment not yet linked",
                selected));
        }
        var policyConfigurationComplete = coverage.All(x => x.EffectiveRule != null);
        // A published narrative policy is not proof that an executable recognition/measurement,
        // presentation or disclosure engine has been implemented and independently validated.
        // Keep the release gate closed until each topic is linked to verified engine behaviour.
        return new FrameworkPolicyCoverage(normalizedFramework, normalizedJurisdiction, asOf,
            policyConfigurationComplete, false, false, false, false, coverage,
            normalizedJurisdiction == "ZW"
                ? "The selected accounting framework is separate from Zimbabwe's PAAB adoption register. Under SI 137 of 2026, a local PAAB Gazette pronouncement takes precedence over an inconsistent international standard to the extent of the inconsistency. No local override is inferred without its own approved policy record."
                : "Policy configuration is not an accounting engine. Recognition, measurement, presentation and disclosure implementations remain subject to exact-topic testing and independent accounting review; no compliance certification is implied.");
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
        ("US_GAAP", "government-grants-transfers") => "FASB ASC Topics 832 and 958-605, as applicable",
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
        _ => "Confirm applicable current edition in the authoritative standard-setter source"
    };
}
