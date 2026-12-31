using ApexERP.Application.Security;
using ApexERP.API.Authorization;
using ApexERP.API.Services;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace ApexERP.API.Controllers
{
    public sealed record CreateManagementPerformanceMeasureRequest(
        string MeasureName, string Description, string ManagementUse, string ExternalCommunication,
        string ComparableSubtotal, decimal ComparableSubtotalAmount, string Currency,
        DateTime PeriodStart, DateTime PeriodEnd,
        IReadOnlyList<ManagementPerformanceMeasureAdjustment> Reconciliation, decimal MeasureAmount);

    public sealed record SaveIfrs18PresentationMappingsRequest(
        IReadOnlyDictionary<Guid, string> Mappings, DateTime EffectiveFrom, DateTime? EffectiveTo,
        string Rationale, Guid? BusinessActivityProfileId = null);
    public sealed record ApproveIfrs18PresentationMappingRequest(Guid MappingId);
    public sealed record SaveIfrs18BusinessActivityProfileRequest(
        bool? InvestsInAssetsAsMainBusinessActivity,
        bool? ProvidesFinancingToCustomersAsMainBusinessActivity,
        string InvestmentActivityRationale,
        IReadOnlyList<string> InvestmentActivityEvidenceReferences,
        string FinancingActivityRationale,
        IReadOnlyList<string> FinancingActivityEvidenceReferences,
        DateTime EffectiveFrom,
        DateTime? EffectiveTo,
        string? InterestPaidCashFlowCategory = null,
        string? InterestReceivedCashFlowCategory = null,
        string? DividendsReceivedCashFlowCategory = null);
    public sealed record ApproveIfrs18BusinessActivityProfileRequest(Guid ProfileId);
    public sealed record SaveIas7CashFlowPolicyRequest(
        string InterestPaidCategory, string InterestReceivedCategory,
        string DividendsReceivedCategory, string DividendsPaidCategory,
        DateTime EffectiveFrom, DateTime? EffectiveTo, string Rationale,
        IReadOnlyList<string> EvidenceReferences);
    public sealed record ApproveIas7CashFlowPolicyRequest(Guid PolicyId);
    public sealed record SaveIfrs18OperatingExpenseMappingsRequest(
        string Basis, IReadOnlyDictionary<Guid, Ifrs18ExpenseAllocation> Allocations,
        DateTime EffectiveFrom, DateTime? EffectiveTo, string Rationale);
    public sealed record ApproveIfrs18OperatingExpenseMappingRequest(Guid MappingId);
    public sealed record SaveIfrs18OperatingExpensePolicyRequest(
        string Basis, DateTime EffectiveFrom, DateTime? EffectiveTo, string Rationale);
    public sealed record ApproveIfrs18OperatingExpensePolicyRequest(Guid PolicyId);
    public sealed record CreateIfrs18ExpenseDisclosureSnapshotRequest(DateTime CompareFrom, DateTime CompareTo, DateTime CurrentFrom, DateTime CurrentTo);
    public sealed record CreateFinancialStatementSnapshotRequest(DateTime From, DateTime To);
    public sealed record ReportIssuanceDecisionRequest(string Note);
    public sealed record ReturnGroupPolicyDifferenceRequest(string Reason);
    public sealed record ResubmitGroupPolicyDifferenceRequest(
        string RevisedAssessment, string RevisedAction, IReadOnlyList<string> RemediationEvidence,
        DateTime RevisedDueDate);
    public sealed record ResolveGroupPolicyDifferenceRequest(IReadOnlyList<string> ResolutionEvidence);
    public sealed record CalculateIfrs9EclScheduleRequest(string JurisdictionCode, string FrameworkCode, DateTime AsOfDate);


    public sealed record ApproveManagementPerformanceMeasureRequest(
        string MeasureName, DateTime PeriodStart, DateTime PeriodEnd);

    [Route("api/v1/reports")]
    public class ReportingController : ApiControllerBase
    {
        private readonly ReportingService _reports;
        private readonly StatementOfChangesInEquityService _equity;
        private readonly CashFlowStatementService _cashFlow;
        private readonly NotesToFinancialStatementsService _notes;
        private readonly ApexErpDbContext _db;
        private readonly OperationalReportingService _operational;
        private readonly ReportingFrameworkProfileService _frameworkProfiles;
        private readonly ReconciliationService _reconciliation;
        private readonly ManagementPerformanceMeasureService _managementPerformanceMeasures;
        private readonly Ifrs18PresentationService _ifrs18Presentation;
        private readonly Ifrs18OperatingExpensePresentationService _ifrs18ExpensePresentation;
        private readonly FinancialStatementSnapshotService _statementSnapshots;
        private readonly ReportIssuanceService _reportIssuance;
        private readonly ReportingDimensionDrilldownService _dimensionDrilldown;
        private readonly FrameworkAccountingRuleService _frameworkAccountingRules;
        private readonly BudgetPerformanceReportingService _budgetPerformance;
        private readonly ManagementScenarioAnalysisService _scenarioAnalysis;

        public ReportingController(ReportingService reports, StatementOfChangesInEquityService equity,
            CashFlowStatementService cashFlow, NotesToFinancialStatementsService notes,
            OperationalReportingService operational, ReportingFrameworkProfileService frameworkProfiles,
            ReconciliationService reconciliation, ManagementPerformanceMeasureService managementPerformanceMeasures,
            Ifrs18PresentationService ifrs18Presentation,
            Ifrs18OperatingExpensePresentationService ifrs18ExpensePresentation,
            FinancialStatementSnapshotService statementSnapshots, ReportIssuanceService reportIssuance,
            ReportingDimensionDrilldownService dimensionDrilldown,
            FrameworkAccountingRuleService frameworkAccountingRules,
            BudgetPerformanceReportingService budgetPerformance,
            ManagementScenarioAnalysisService scenarioAnalysis, ApexErpDbContext db)
        {
            _reports = reports;
            _equity = equity;
            _cashFlow = cashFlow;
            _notes = notes;
            _operational = operational;
            _frameworkProfiles = frameworkProfiles;
            _reconciliation = reconciliation;
            _managementPerformanceMeasures = managementPerformanceMeasures;
            _ifrs18Presentation = ifrs18Presentation;
            _ifrs18ExpensePresentation = ifrs18ExpensePresentation;
            _statementSnapshots = statementSnapshots;
            _reportIssuance = reportIssuance;
            _dimensionDrilldown = dimensionDrilldown;
            _frameworkAccountingRules = frameworkAccountingRules;
            _budgetPerformance = budgetPerformance;
            _scenarioAnalysis = scenarioAnalysis;
            _db = db;
        }


        /// <summary>Lists company income/expense accounts and their explicit IFRS 18 presentation classifications.</summary>
        [HttpGet("ifrs18/presentation-mappings")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIfrs18PresentationMappings([FromQuery] DateTime? asOf, CancellationToken ct) =>
            Ok(await _ifrs18Presentation.GetMappingsAsync(CompanyId, asOf, ct));

        /// <summary>Updates explicit IFRS 18 account classifications and optionally links the mapping set to an approved main-business-activity assessment; no account category is inferred.</summary>
        [HttpPut("ifrs18/presentation-mappings")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> SaveIfrs18PresentationMappings(
            [FromBody] SaveIfrs18PresentationMappingsRequest request, CancellationToken ct)
        {
            var result = await _ifrs18Presentation.CreateDraftsAsync(CompanyId, UserId, request.Mappings,
                request.EffectiveFrom, request.EffectiveTo, request.Rationale, ct, request.BusinessActivityProfileId);
            return Ok(result);
        }

        /// <summary>Independently approves a prepared IFRS 18 account classification.</summary>
        [HttpPost("ifrs18/presentation-mappings/approve")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> ApproveIfrs18PresentationMapping(
            [FromBody] ApproveIfrs18PresentationMappingRequest request, CancellationToken ct) =>
            Ok(await _ifrs18Presentation.ApproveDraftAsync(CompanyId, request.MappingId, UserId, ct));

        /// <summary>Lists effective-dated main-business-activity declarations and their governance status.</summary>
        [HttpGet("ifrs18/business-activities")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIfrs18BusinessActivityProfiles(CancellationToken ct) =>
            Ok(await _ifrs18Presentation.GetBusinessActivityProfilesAsync(CompanyId, ct));

        /// <summary>Creates a draft declaration of the entity's IFRS 18 main business activities; affirmative declarations require evidence references.</summary>
        [HttpPut("ifrs18/business-activities")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> SaveIfrs18BusinessActivityProfile(
            [FromBody] SaveIfrs18BusinessActivityProfileRequest request, CancellationToken ct)
        {
            if (!request.InvestsInAssetsAsMainBusinessActivity.HasValue ||
                !request.ProvidesFinancingToCustomersAsMainBusinessActivity.HasValue)
                return BadRequest(new { error = "Explicit yes/no declarations are required for both main-business-activity assessments." });

            var result = await _ifrs18Presentation.CreateBusinessActivityDraftAsync(
                CompanyId, UserId,
                request.InvestsInAssetsAsMainBusinessActivity.Value,
                request.ProvidesFinancingToCustomersAsMainBusinessActivity.Value,
                request.InvestmentActivityRationale, request.InvestmentActivityEvidenceReferences,
                request.FinancingActivityRationale, request.FinancingActivityEvidenceReferences,
                request.EffectiveFrom, request.EffectiveTo, ct,
                request.InterestPaidCashFlowCategory,
                request.InterestReceivedCashFlowCategory,
                request.DividendsReceivedCashFlowCategory);
            return Ok(result);
        }

        /// <summary>Independently approves a prepared IFRS 18 main-business-activity declaration.</summary>
        [HttpPost("ifrs18/business-activities/approve")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> ApproveIfrs18BusinessActivityProfile(
            [FromBody] ApproveIfrs18BusinessActivityProfileRequest request, CancellationToken ct) =>
            Ok(await _ifrs18Presentation.ApproveBusinessActivityDraftAsync(CompanyId, request.ProfileId, UserId, ct));

        [HttpGet("ias7/cash-flow-policies")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIas7CashFlowPolicies(CancellationToken ct) =>
            Ok(await _ifrs18Presentation.GetIas7CashFlowPoliciesAsync(CompanyId, ct));

        [HttpPost("ias7/cash-flow-policies")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> CreateIas7CashFlowPolicy(
            [FromBody] SaveIas7CashFlowPolicyRequest request, CancellationToken ct)
        {
            var policy = await _ifrs18Presentation.CreateIas7CashFlowPolicyDraftAsync(
                CompanyId, UserId, request.InterestPaidCategory, request.InterestReceivedCategory,
                request.DividendsReceivedCategory, request.DividendsPaidCategory,
                request.EffectiveFrom, request.EffectiveTo, request.Rationale, request.EvidenceReferences, ct);
            return Ok(policy);
        }

        [HttpPost("ias7/cash-flow-policies/approve")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> ApproveIas7CashFlowPolicy(
            [FromBody] ApproveIas7CashFlowPolicyRequest request, CancellationToken ct) =>
            Ok(await _ifrs18Presentation.ApproveIas7CashFlowPolicyDraftAsync(
                CompanyId, request.PolicyId, UserId, ct));

        /// <summary>Returns IFRS 18 category totals and required subtotal calculations for posted GL activity.</summary>
        [HttpGet("ifrs18/profit-or-loss-presentation")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIfrs18ProfitOrLossPresentation(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            if (!IsValidPeriod(from, to))
                return BadRequest(new { error = "A valid from/to date range of no more than ten years is required." });
            return Ok(await _ifrs18Presentation.GetPresentationAsync(CompanyId, from, to, ct));
        }

        /// <summary>Lists the separately governed company-level IFRS 18 operating-expense presentation policies.</summary>
        [HttpGet("ifrs18/operating-expense-policies")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIfrs18OperatingExpensePolicies(CancellationToken ct) =>
            Ok(await _ifrs18ExpensePresentation.GetPoliciesAsync(CompanyId, ct));

        /// <summary>Seals a complete, reconciled IFRS 18 comparative disclosure with a verifiable SHA-256 integrity hash.</summary>
        [HttpPost("ifrs18/operating-expense-disclosure-snapshots")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> CreateIfrs18OperatingExpenseDisclosureSnapshot(
            [FromBody] CreateIfrs18ExpenseDisclosureSnapshotRequest request, CancellationToken ct)
        {
            if (!IsValidPeriod(request.CompareFrom, request.CompareTo) ||
                !IsValidPeriod(request.CurrentFrom, request.CurrentTo))
                return BadRequest(new { error = "Both comparative and current periods must be valid date ranges." });
            return Ok(await _ifrs18ExpensePresentation.CreateComparativeDisclosureSnapshotAsync(
                CompanyId, UserId, request.CompareFrom, request.CompareTo,
                request.CurrentFrom, request.CurrentTo, ct));
        }

        /// <summary>Lists the latest company-scoped sealed IFRS 18 comparative disclosure snapshots and verifies their integrity.</summary>
        [HttpGet("ifrs18/operating-expense-disclosure-snapshots")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> ListIfrs18OperatingExpenseDisclosureSnapshots(
            [FromQuery] int take = 25, CancellationToken ct = default)
        {
            return Ok(await _ifrs18ExpensePresentation.GetComparativeDisclosureSnapshotsAsync(
                CompanyId, take, ct));
        }

        /// <summary>Retrieves a previously sealed IFRS 18 disclosure snapshot and verifies its integrity.</summary>
        [HttpGet("ifrs18/operating-expense-disclosure-snapshots/{snapshotHash}")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIfrs18OperatingExpenseDisclosureSnapshot(
            string snapshotHash, CancellationToken ct)
        {
            var snapshot = await _ifrs18ExpensePresentation.GetComparativeDisclosureSnapshotAsync(
                CompanyId, snapshotHash, ct);
            return snapshot == null ? NotFound() : Ok(snapshot);
        }

        /// <summary>Creates a company-level operating-expense presentation policy draft.</summary>
        [HttpPut("ifrs18/operating-expense-policies")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> SaveIfrs18OperatingExpensePolicy(
            [FromBody] SaveIfrs18OperatingExpensePolicyRequest request, CancellationToken ct) =>
            Ok(await _ifrs18ExpensePresentation.CreatePolicyDraftAsync(CompanyId, UserId,
                request.Basis, request.EffectiveFrom, request.EffectiveTo, request.Rationale, ct));

        /// <summary>Independently approves the company-level operating-expense presentation policy.</summary>
        [HttpPost("ifrs18/operating-expense-policies/approve")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> ApproveIfrs18OperatingExpensePolicy(
            [FromBody] ApproveIfrs18OperatingExpensePolicyRequest request, CancellationToken ct) =>
            Ok(await _ifrs18ExpensePresentation.ApprovePolicyDraftAsync(CompanyId, request.PolicyId, UserId, ct));

        /// <summary>Re-presents comparative operating expenses using the independently approved policy and allocations effective in the current period, retaining the original presentation and a source fingerprint.</summary>
        [HttpGet("ifrs18/operating-expense-comparative-bridge")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIfrs18OperatingExpenseComparativeBridge(
            [FromQuery] DateTime compareFrom, [FromQuery] DateTime compareTo,
            [FromQuery] DateTime currentFrom, [FromQuery] DateTime currentTo, CancellationToken ct)
        {
            if (!IsValidPeriod(compareFrom, compareTo) || !IsValidPeriod(currentFrom, currentTo))
                return BadRequest(new { error = "Both comparative and current policy periods must be valid date ranges." });
            return Ok(await _ifrs18ExpensePresentation.GetComparativeBridgeAsync(
                CompanyId, compareFrom, compareTo, currentFrom, currentTo, ct));
        }

        /// <summary>Returns the IFRS 18 comparative bridge; main-business-activity assessment changes are applied prospectively with paragraph B41 disclosure and no prior-period restatement.</summary>
        [HttpGet("ifrs18/profit-or-loss-comparative-bridge")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIfrs18ProfitOrLossComparativeBridge(
            [FromQuery] DateTime compareFrom, [FromQuery] DateTime compareTo,
            [FromQuery] DateTime currentFrom, [FromQuery] DateTime currentTo, CancellationToken ct)
        {
            if (!IsValidPeriod(compareFrom, compareTo) || !IsValidPeriod(currentFrom, currentTo))
                return BadRequest(new { error = "Both comparative and current periods must be valid date ranges." });
            return Ok(await _ifrs18Presentation.GetComparativeBridgeAsync(
                CompanyId, compareFrom, compareTo, currentFrom, currentTo, ct));
        }

        /// <summary>Lists governed nature/function allocations for operating-expense accounts.</summary>
        [HttpGet("ifrs18/operating-expense-mappings")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIfrs18OperatingExpenseMappings(CancellationToken ct) =>
            Ok(await _ifrs18ExpensePresentation.GetMappingsAsync(CompanyId, ct));

        /// <summary>Creates effective-dated draft nature/function allocations; only approved Operating-category expense accounts are eligible.</summary>
        [HttpPut("ifrs18/operating-expense-mappings")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> SaveIfrs18OperatingExpenseMappings(
            [FromBody] SaveIfrs18OperatingExpenseMappingsRequest request, CancellationToken ct)
        {
            var result = await _ifrs18ExpensePresentation.CreateDraftsAsync(CompanyId, UserId,
                request.Basis, request.Allocations, request.EffectiveFrom, request.EffectiveTo, request.Rationale, ct);
            return Ok(result);
        }

        /// <summary>Independently approves a prepared nature/function expense allocation.</summary>
        [HttpPost("ifrs18/operating-expense-mappings/approve")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> ApproveIfrs18OperatingExpenseMapping(
            [FromBody] ApproveIfrs18OperatingExpenseMappingRequest request, CancellationToken ct) =>
            Ok(await _ifrs18ExpensePresentation.ApproveDraftAsync(CompanyId, request.MappingId, UserId, ct));

        /// <summary>Returns ledger-derived operating-expense presentation and reconciled nature disclosures.</summary>
        [HttpGet("ifrs18/operating-expense-presentation")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIfrs18OperatingExpensePresentation(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            if (!IsValidPeriod(from, to))
                return BadRequest(new { error = "A valid from/to date range of no more than ten years is required." });
            return Ok(await _ifrs18ExpensePresentation.GetPresentationAsync(CompanyId, from, to, ct));
        }

        /// <summary>Lists IFRS 18 management-defined performance measures for an explicitly selected period.</summary>
        [HttpGet("ifrs18/management-performance-measures")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetManagementPerformanceMeasures(
            [FromQuery] DateTime periodStart, [FromQuery] DateTime periodEnd, CancellationToken ct)
        {
            if (!IsValidPeriod(periodStart, periodEnd))
                return BadRequest(new { error = "A valid reporting period is required." });
            return Ok(await _managementPerformanceMeasures.ListAsync(CompanyId, periodStart, periodEnd, ct));
        }

        /// <summary>Prepares an MPM reconciliation; preparation is distinct from independent approval.</summary>
        [HttpPost("ifrs18/management-performance-measures")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> CreateManagementPerformanceMeasure(
            [FromBody] CreateManagementPerformanceMeasureRequest request, CancellationToken ct)
        {
            var document = await _managementPerformanceMeasures.CreateDraftAsync(
                CompanyId, request.MeasureName, request.Description, request.ManagementUse,
                request.ExternalCommunication, request.ComparableSubtotal, request.ComparableSubtotalAmount,
                request.Currency, request.PeriodStart, request.PeriodEnd, request.Reconciliation,
                request.MeasureAmount, UserId, ct);
            return CreatedAtAction(nameof(GetManagementPerformanceMeasures),
                new { periodStart = request.PeriodStart, periodEnd = request.PeriodEnd }, document);
        }

        /// <summary>Approves an MPM reconciliation prepared by a different user.</summary>
        [HttpPost("ifrs18/management-performance-measures/approve")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> ApproveManagementPerformanceMeasure(
            [FromBody] ApproveManagementPerformanceMeasureRequest request, CancellationToken ct)
        {
            var document = await _managementPerformanceMeasures.ApproveAsync(
                CompanyId, request.MeasureName, request.PeriodStart, request.PeriodEnd, UserId, ct);
            return Ok(document);
        }

        /// <summary>
        /// Effective reporting identity for the selected legal entity. Framework is resolved from
        /// the company's explicit jurisdiction configuration; absence is reported, never silently
        /// defaulted to IFRS.
        /// </summary>
        [HttpGet("context")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetReportingContext([FromQuery] DateTime? asOf, CancellationToken ct)
        {
            var context = await BuildReportingContextAsync(asOf?.Date ?? DateTime.UtcNow.Date, ct);
            return context == null
                ? NotFound(new { error = "The selected reporting company was not found in the current tenant." })
                : Ok(context);
        }

        /// <summary>
        /// Resolves the accounting framework and its effective standards at the report's
        /// reporting date. This is deliberately period-end based: a 2026 comparative must not
        /// inherit a 2027 standard merely because the report is generated in 2027.
        /// </summary>
        private async Task<object?> BuildReportingContextAsync(DateTime asOfDate, CancellationToken ct)
        {
            var company = await _db.Companies.FirstOrDefaultAsync(x => x.Id == CompanyId, ct);
            if (company == null) return null;

            var jurisdiction = company.TenantId.HasValue
                ? await _db.TenantJurisdictions
                    .Where(x => x.CompanyId == company.Id && x.TenantId == company.TenantId.Value)
                    .OrderByDescending(x => x.IsPrimary)
                    .ThenBy(x => x.CountryCode)
                    .FirstOrDefaultAsync(ct)
                : null;

            ReportingFrameworkProfileDocument? effectiveFrameworkProfile = null;
            var frameworkProfileResolutionStatus = jurisdiction == null
                ? "Jurisdiction not configured"
                : "No effective published framework profile";
            if (jurisdiction != null && !string.IsNullOrWhiteSpace(jurisdiction.CountryCode) &&
                !string.IsNullOrWhiteSpace(jurisdiction.ReportingFramework))
            {
                try
                {
                    effectiveFrameworkProfile = await _frameworkProfiles.GetEffectiveAsync(company.Id,
                        jurisdiction.CountryCode, jurisdiction.ReportingFramework, asOfDate, ct);
                    if (effectiveFrameworkProfile != null) frameworkProfileResolutionStatus = "Effective profile found";
                }
                catch (InvalidOperationException)
                {
                    frameworkProfileResolutionStatus = "Framework profile resolution failed; configuration requires review";
                }
            }

            var effectiveStandards = jurisdiction != null && !string.IsNullOrWhiteSpace(jurisdiction.ReportingFramework)
                ? await _frameworkProfiles.GetEffectiveStandardsAsync(company.Id, jurisdiction.CountryCode,
                    jurisdiction.ReportingFramework, asOfDate, ct)
                : Array.Empty<ReportingFrameworkStandardReference>();
            FrameworkPolicyCoverage? accountingPolicyCoverage = null;
            if (jurisdiction != null && !string.IsNullOrWhiteSpace(jurisdiction.CountryCode) &&
                !string.IsNullOrWhiteSpace(jurisdiction.ReportingFramework))
            {
                try
                {
                    accountingPolicyCoverage = await _frameworkAccountingRules.GetCoverageAsync(company.Id,
                        jurisdiction.CountryCode, jurisdiction.ReportingFramework, asOfDate, ct);
                }
                catch (InvalidOperationException)
                {
                    // Unsupported or incomplete framework selection remains visible as missing coverage.
                }
            }

            return new
            {
                companyId = company.Id,
                companyName = company.Name,
                tenantId = company.TenantId,
                reportingDate = asOfDate.Date,
                jurisdictionCode = jurisdiction?.CountryCode,
                reportingFramework = string.IsNullOrWhiteSpace(jurisdiction?.ReportingFramework)
                    ? "Not configured"
                    : jurisdiction.ReportingFramework,
                frameworkConfigurationStatus = jurisdiction?.ConfigurationStatus ?? "Not configured",
                frameworkProfileResolutionStatus,
                frameworkProfileVersion = effectiveFrameworkProfile?.Version,
                standardSetEdition = effectiveFrameworkProfile?.StandardSetEdition ?? "Not versioned",
                frameworkCoverageStatus = effectiveFrameworkProfile?.CoverageStatus ?? "not-versioned",
                frameworkLicensingStatus = effectiveFrameworkProfile?.LicensingStatus ?? "not-assessed",
                effectiveStandards,
                accountingPolicyCoverage,
                frameworkComplianceStatus = "Not certified",
                functionalCurrency = company.FunctionalCurrency,
                baseCurrency = company.BaseCurrency,
                fiscalYearStartMonth = company.FiscalYearStartMonth,
                accountingBasis = company.AccountingBasis.ToString(),
                isPublicSectorEntity = company.IsPublicSectorEntity,
                isNgoEntity = company.IsNgoEntity,
                generatedAtUtc = DateTime.UtcNow
            };
        }

        /// <summary>Company-scoped operational KPIs across inventory, assets, procurement, payroll, grants, projects, manufacturing and treasury.</summary>
        /// <summary>Shows record availability and required reconciliation work across reporting source modules.</summary>
        [HttpGet("data-coverage")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetDataCoverage(CancellationToken ct) =>
            Ok(await _operational.GetDataCoverageAsync(CompanyId, ct));

        [HttpGet("operational-summary")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetOperationalSummary(CancellationToken ct) =>
            Ok(await _operational.GetSummaryAsync(CompanyId, ct));

        /// <summary>
        /// Period-bound management performance from posted/reversed GL activity.
        /// Comparative windows must have equal duration; amounts are in the selected
        /// company's functional currency and exclude year-end transfer journals.
        /// </summary>
        [HttpGet("management-performance")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetManagementPerformance(
            [FromQuery] DateTime from, [FromQuery] DateTime to,
            [FromQuery] DateTime compareFrom, [FromQuery] DateTime compareTo,
            CancellationToken ct)
        {
            if (!IsValidPeriod(from, to) || !IsValidPeriod(compareFrom, compareTo))
                return BadRequest(new { error = "Current and comparative periods must both be valid." });
            return Ok(await _operational.GetManagementPerformanceAsync(
                CompanyId, from, to, compareFrom, compareTo, ct));
        }

        /// <summary>
        /// Composes management KPIs, posted-ledger actuals, comparative performance,
        /// assumption-driven scenarios and (when requested) the approved public-sector
        /// budget into one company-scoped reporting response. Budget figures are never
        /// inferred from actuals; the public-sector schedule is included only for an
        /// explicitly selected fiscal year.
        /// </summary>
        [HttpPost("management-dashboard")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetManagementDashboard(
            [FromQuery] DateTime from, [FromQuery] DateTime to,
            [FromQuery] DateTime compareFrom, [FromQuery] DateTime compareTo,
            [FromQuery] int? publicSectorFinancialYear,
            [FromQuery] Guid? grantId, [FromQuery] Guid? projectId,
            [FromBody] ManagementScenarioAnalysisRequest scenarioRequest,
            CancellationToken ct)
        {
            if (!IsValidPeriod(from, to) || !IsValidPeriod(compareFrom, compareTo))
                return BadRequest(new { error = "Current and comparative periods must both be valid." });
            if (scenarioRequest == null || scenarioRequest.AsOfDate == default ||
                scenarioRequest.AsOfDate.Date != to.Date)
                return BadRequest(new { error = "The scenario as-of date must match the management dashboard reporting-period end date." });
            if (publicSectorFinancialYear.HasValue &&
                (publicSectorFinancialYear.Value < 1900 || publicSectorFinancialYear.Value > 2200))
                return BadRequest(new { error = "The public-sector financial year is outside the supported range." });
            if (grantId == Guid.Empty || projectId == Guid.Empty)
                return BadRequest(new { error = "Grant and project selectors must be valid non-empty identifiers." });
            if ((grantId.HasValue && scenarioRequest.GrantId.HasValue && grantId != scenarioRequest.GrantId) ||
                (projectId.HasValue && scenarioRequest.ProjectId.HasValue && projectId != scenarioRequest.ProjectId))
                return BadRequest(new { error = "Dashboard scope selectors must match the scenario request scope." });
            if (grantId.HasValue && projectId.HasValue &&
                !scenarioRequest.GrantId.HasValue && !scenarioRequest.ProjectId.HasValue &&
                !scenarioRequest.FundCentreId.HasValue)
                return BadRequest(new { error = "Grant and project budgets may be reported together only when the scenario baseline has one explicit primary scope." });

            try
            {
                var performance = await _operational.GetManagementPerformanceAsync(
                    CompanyId, from, to, compareFrom, compareTo, ct);
                var operationalKpis = await _operational.GetSummaryAsync(CompanyId, ct);
                var dataCoverage = await _operational.GetDataCoverageAsync(CompanyId, ct);
                var selectedGrantId = grantId ?? scenarioRequest.GrantId;
                var selectedProjectId = projectId ?? scenarioRequest.ProjectId;

                // Budget selectors are independent reporting populations. They may be
                // requested together, but the scenario baseline itself must use at most
                // one primary ledger dimension. Preserve an explicit scenario scope from
                // the body; infer a grant/project scenario scope only when exactly one
                // such budget was selected and no primary scope was supplied.
                var hasExplicitScenarioPrimaryScope = scenarioRequest.GrantId.HasValue ||
                    scenarioRequest.ProjectId.HasValue || scenarioRequest.FundCentreId.HasValue;
                var hasSingleGrantOrProjectBudget =
                    (grantId.HasValue ? 1 : 0) + (projectId.HasValue ? 1 : 0) == 1;
                var inferBudgetScenarioScope = !hasExplicitScenarioPrimaryScope &&
                    hasSingleGrantOrProjectBudget;
                var scopedScenarioRequest = scenarioRequest with
                {
                    GrantId = scenarioRequest.GrantId ??
                        (inferBudgetScenarioScope ? selectedGrantId : null),
                    ProjectId = scenarioRequest.ProjectId ??
                        (inferBudgetScenarioScope ? selectedProjectId : null)
                };
                var scenarios = await _scenarioAnalysis.RunAsync(CompanyId, scopedScenarioRequest, ct);
                var approvedPublicSectorBudget = publicSectorFinancialYear.HasValue
                    ? await _budgetPerformance.GetPublicSectorAsync(
                        CompanyId, publicSectorFinancialYear.Value, scopedScenarioRequest.FundCentreId, ct)
                    : null;
                var approvedGrantBudget = selectedGrantId.HasValue
                    ? await _budgetPerformance.GetGrantPeriodAsync(CompanyId, selectedGrantId.Value, from, to, ct,
                        scopedScenarioRequest.CostCentreId)
                    : null;
                var approvedGrantForecastBudget = selectedGrantId.HasValue
                    ? await _budgetPerformance.GetGrantPeriodAsync(CompanyId, selectedGrantId.Value,
                        scenarios.ForecastStart, scenarios.ForecastStart.AddMonths(scenarios.HorizonMonths).AddDays(-1), ct,
                        scopedScenarioRequest.CostCentreId)
                    : null;
                var projectGlBridge = selectedProjectId.HasValue
                    ? await _budgetPerformance.GetProjectGlBridgeAsync(CompanyId, selectedProjectId.Value, ct)
                    : null;
                var scenarioGrantBudgetComparison = approvedGrantForecastBudget == null ? null :
                    new
                    {
                        Scope = "grant",
                        PeriodStart = scenarios.ForecastStart,
                        PeriodEnd = scenarios.ForecastStart.AddMonths(scenarios.HorizonMonths).AddDays(-1),
                        BudgetScheduleComparable = approvedGrantForecastBudget.Comparable,
                        ScenarioActualsAreGrantScoped = scenarios.ActualsScope == "grant",
                        IsComparable = approvedGrantForecastBudget.Comparable && scenarios.ActualsScope == "grant" &&
                            scenarios.Scenarios.Count > 0 &&
                            scenarios.Scenarios.All(s => ManagementBudgetComparison.HasCompleteAccountCoverage(
                                approvedGrantForecastBudget.Lines, s.AccountProjections)),
                        Basis = "Approved periodised grant budget is matched to grant-scoped scenario projections by GL account. Budget and variance use debit-positive ledger signs; projected forecast is shown in account-normal signs. Cost-centre budget lines are aggregated only within the selected grant; no project, public-sector or company-wide amounts are substituted. Account comparisons are withheld when the budget schedule is not period-comparable.",
                        Scenarios = approvedGrantForecastBudget.Comparable && scenarios.ActualsScope == "grant"
                            ? scenarios.Scenarios.Select(scenario =>
                        {
                            return new
                            {
                                scenario.Name,
                                Accounts = ManagementBudgetComparison.Compare(
                                    approvedGrantForecastBudget.Lines, scenario.AccountProjections)
                            };
                        }).ToList() : null
                    };
                // Keep each approved scope independent: a public-sector vote, grant award and
                // project budget are separate control populations and must never be added
                // together or substituted for one another in the management dashboard.
                var scenarioPublicSectorBudgetAlignment = approvedPublicSectorBudget == null ? null : new
                {
                    Scope = "public-sector",
                    BudgetPeriodStart = approvedPublicSectorBudget.PeriodStart,
                    BudgetPeriodEnd = approvedPublicSectorBudget.PeriodEnd,
                    ForecastPeriodStart = scenarios.ForecastStart,
                    ForecastPeriodEnd = scenarios.ForecastStart.AddMonths(scenarios.HorizonMonths).AddDays(-1),
                    ScenarioActualsAreFundCentreScoped = scenarios.ActualsScope == "fund-centre",
                    IsPeriodAligned = approvedPublicSectorBudget.PeriodStart == scenarios.ForecastStart.Date &&
                        approvedPublicSectorBudget.PeriodEnd?.Date == scenarios.ForecastStart.AddMonths(scenarios.HorizonMonths).AddDays(-1).Date,
                    // The budget is a fiscal-year fund-centre population. A narrower cost-centre
                    // scenario cannot be compared with that population without a matching budget slice.
                    IsComparable = ManagementBudgetComparison.IsAlignedPublicSectorScope(approvedPublicSectorBudget, scenarios, scopedScenarioRequest) &&
                        scenarios.Scenarios.Count > 0 &&
                        scenarios.Scenarios.All(s => ManagementBudgetComparison.HasCompleteAccountCoverage(
                            approvedPublicSectorBudget.Lines, s.AccountProjections)),
                    Scenarios = ManagementBudgetComparison.IsAlignedPublicSectorScope(approvedPublicSectorBudget, scenarios, scopedScenarioRequest)
                        ? scenarios.Scenarios.Select(s => new
                        {
                            s.Name,
                            Accounts = ManagementBudgetComparison.Compare(approvedPublicSectorBudget.Lines, s.AccountProjections)
                        }).ToList() : null,
                    Basis = "Approved fiscal-year fund-centre budgets are compared with fund-centre scenario projections only for the complete aligned fiscal year. Account variances use debit-positive ledger signs; forecasts use account-normal signs. Missing account populations remain null; no annual budget is prorated or company-wide forecast substituted."
                };
                var budgetBases = new[]
                {
                    approvedPublicSectorBudget?.BasisNote,
                    approvedGrantBudget?.BasisNote,
                    approvedGrantForecastBudget?.BasisNote,
                    projectGlBridge?.BasisNote
                }.Where(x => !string.IsNullOrWhiteSpace(x)).Cast<string>().ToArray();
                return Ok(new
                {
                    CompanyId,
                    Performance = performance,
                    OperationalKpis = operationalKpis,
                    DataCoverage = dataCoverage,
                    ScenarioAnalysis = scenarios,
                    ApprovedPublicSectorBudget = approvedPublicSectorBudget,
                    ApprovedGrantBudget = approvedGrantBudget,
                    ApprovedGrantForecastBudget = approvedGrantForecastBudget,
                    ScenarioGrantBudgetComparison = scenarioGrantBudgetComparison,
                    ScenarioPublicSectorBudgetAlignment = scenarioPublicSectorBudgetAlignment,
                    ProjectGlBridge = projectGlBridge,
                    Drilldown = new
                    {
                        Endpoint = "/api/reports/dimensions/{dimensionType}/{dimensionId}?from={from}&to={to}",
                        SupportedDimensions = new[] { "branch", "cost-centre", "segment", "project", "fund-centre", "grant" }
                    },
                    BudgetBases = budgetBases,
                    BudgetBasis = budgetBases.Length == 0
                        ? "No approved budget scope was requested; no budget is inferred. Project GL cost and billable value remain separate measures."
                        : string.Join(" | ", budgetBases)
                });
            }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        /// <summary>
        /// Company-scoped short-term cash forecast sourced from outstanding AR/AP due dates and
        /// current bank balances. It is deliberately labelled as a limited operational forecast:
        /// payroll, tax and other unscheduled cash flows are not included by the underlying model.
        /// </summary>
        [HttpGet("cash-forecast")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetCashForecast([FromQuery] DateTime? asOf, [FromQuery] int weeks = 13, CancellationToken ct = default)
        {
            if (weeks < 1 || weeks > 26)
                return BadRequest(new { error = "Forecast horizon must be between 1 and 26 weeks." });
            var forecast = await _reconciliation.ForecastAsync(CompanyId, asOf?.Date ?? DateTime.UtcNow.Date, weeks, ct);
            return Ok(forecast);
        }

        [HttpGet("trial-balance")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetTrialBalance([FromQuery] DateTime? asOf)
        {
            var lines = await _reports.GetTrialBalanceAsync(CompanyId, asOf ?? DateTime.UtcNow);
            var totalDebit = lines.Sum(l => l.Debit);
            var totalCredit = lines.Sum(l => l.Credit);
            var difference = Math.Round(totalDebit - totalCredit, 6);
            return Ok(new { asOfDate = asOf ?? DateTime.UtcNow, lines, totalDebit, totalCredit, difference, isBalanced = difference == 0m });
        }

        /// <summary>Control checks for the books (trial balance, accounting equation, unbalanced journals, journals
        /// waiting for approval). Every difference should be zero; anything else needs investigation.</summary>
        [HttpGet("integrity-check")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIntegrityCheck([FromQuery] DateTime? asOf) =>
            Ok(await _reports.GetIntegrityCheckAsync(CompanyId, asOf ?? DateTime.UtcNow));

        /// <summary>Necessary Financial Report #2: Statement of Profit or Loss and Other Comprehensive Income.</summary>
        [HttpGet("income-statement")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetIncomeStatement([FromQuery] DateTime from, [FromQuery] DateTime to)
        {
            if (!IsValidPeriod(from, to))
                return BadRequest(new { error = "A valid from/to date range of no more than ten years is required." });
            var result = await _reports.GetIncomeStatementAsync(CompanyId, from, to);
            return Ok(result);
        }

        /// <summary>Necessary Financial Report #1: Statement of Financial Position.</summary>
        [HttpGet("balance-sheet")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetBalanceSheet([FromQuery] DateTime? asOf)
        {
            var result = await _reports.GetBalanceSheetAsync(CompanyId, asOf ?? DateTime.UtcNow);
            return Ok(result);
        }

        /// <summary>Necessary Financial Report #3: Statement of Changes in Equity.</summary>
        [HttpGet("statement-of-changes-in-equity")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetStatementOfChangesInEquity([FromQuery] DateTime from, [FromQuery] DateTime to)
        {
            if (!IsValidPeriod(from, to))
                return BadRequest(new { error = "A valid from/to date range of no more than ten years is required." });
            var result = await _equity.GetStatementAsync(CompanyId, from, to);
            return Ok(result);
        }

        /// <summary>Necessary Financial Report #4: Statement of Cash Flows (indirect method).</summary>
        [HttpGet("cash-flow-statement")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetCashFlowStatement(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            if (!IsValidPeriod(from, to))
                return BadRequest(new { error = "A valid from/to date range of no more than ten years is required." });
            var (reportingFrameworkCode, requireIfrs18Profile) =
                await ResolveCashFlowFrameworkAsync(from, ct);
            var ifrs18Presentation = requireIfrs18Profile
                ? await _ifrs18Presentation.GetPresentationAsync(CompanyId, from, to, ct)
                : null;
            var usesIas7PolicyChoices = reportingFrameworkCode is "IFRS" or "IFRS_FOR_SME" or "IPSAS_ACCRUAL" or "IPSAS_CASH";
            var ias7Policies = usesIas7PolicyChoices && !requireIfrs18Profile
                ? await _ifrs18Presentation.GetIas7CashFlowPoliciesAsync(CompanyId, ct)
                : Array.Empty<Ias7CashFlowPolicyRecord>();
            var result = await _cashFlow.GetStatementAsync(
                CompanyId, from, to, ct, ifrs18Presentation, requireIfrs18Profile, ias7Policies,
                reportingFrameworkCode,
                requireIncomeTaxCashFlowEvidence: reportingFrameworkCode is "IFRS" or "IFRS_FOR_SME" or "US_GAAP" or "IPSAS_ACCRUAL");
            return Ok(result);
        }

        /// <summary>Necessary Financial Report #5: Notes to the Financial Statements.</summary>
        [HttpGet("notes")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetNotes([FromQuery] DateTime from, [FromQuery] DateTime to)
        {
            if (!IsValidPeriod(from, to))
                return BadRequest(new { error = "A valid from/to date range of no more than ten years is required." });
            var result = await _notes.GetNotesAsync(CompanyId, from, to);
            return Ok(result);
        }

        [HttpPost("notes/disclosures")]
        [HasPermission(Permissions.ReportsDisclosuresManage)]
        public async Task<IActionResult> AddDisclosureNote([FromBody] FinancialStatementNote note)
        {
            note.CompanyId = CompanyId;
            _db.FinancialStatementNotes.Add(note);
            await _db.SaveChangesAsync();
            return Ok(note);
        }

        /// <summary>Monthly financial trend computed from posted ledger entries for the selected company.</summary>
        [HttpGet("financial-trend")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetFinancialTrend([FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            if (from == default || to == default || from.Date > to.Date)
                return BadRequest(new { error = "A valid from/to date range is required." });
            if ((to.Date - from.Date).TotalDays > 3660)
                return BadRequest(new { error = "Financial trend ranges cannot exceed ten years." });
            return Ok(await _reports.GetFinancialTrendAsync(CompanyId, from, to, ct));
        }

        [HttpGet("zimbabwe-adoption-register")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetZimbabweAdoptionRegister(CancellationToken ct) =>
            Ok(await _frameworkAccountingRules.GetZimbabweAdoptionRegisterAsync(CompanyId, ct));

        [HttpPost("scenario-analysis")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> RunManagementScenarioAnalysis(
            [FromBody] ManagementScenarioAnalysisRequest request, CancellationToken ct)
        {
            try { return Ok(await _scenarioAnalysis.RunAsync(CompanyId, request, ct)); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("budget-performance/public-sector")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetPublicSectorBudgetPerformance(
            [FromQuery] int financialYear, [FromQuery] Guid? fundCentreId, CancellationToken ct)
        {
            try { return Ok(await _budgetPerformance.GetPublicSectorAsync(CompanyId, financialYear, fundCentreId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("budget-performance/grants/{grantId:guid}")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetGrantBudgetPerformance(Guid grantId, CancellationToken ct)
        {
            try { return Ok(await _budgetPerformance.GetGrantAsync(CompanyId, grantId, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("budget-performance/grants/{grantId:guid}/period")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetGrantPeriodBudgetPerformance(
            Guid grantId, [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            try { return Ok(await _budgetPerformance.GetGrantPeriodAsync(CompanyId, grantId, from, to, ct)); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("budget-performance/projects/{projectId:guid}")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetProjectBudgetPerformance(Guid projectId, CancellationToken ct)
        {
            try { return Ok(await _budgetPerformance.GetProjectAsync(CompanyId, projectId, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("budget-performance/projects/{projectId:guid}/gl-bridge")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetProjectGlBridge(Guid projectId, CancellationToken ct)
        {
            try { return Ok(await _budgetPerformance.GetProjectGlBridgeAsync(CompanyId, projectId, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("framework-accounting-policies")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> ListFrameworkAccountingPolicies(
            [FromQuery] string jurisdictionCode, [FromQuery] string frameworkCode,
            [FromQuery] string? topicCode, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.ListAsync(CompanyId, jurisdictionCode, frameworkCode, topicCode, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("framework-accounting-policies/coverage")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetFrameworkAccountingPolicyCoverage(
            [FromQuery] string jurisdictionCode, [FromQuery] string frameworkCode,
            [FromQuery] DateTime asOfDate, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.GetCoverageAsync(CompanyId, jurisdictionCode, frameworkCode, asOfDate, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Compares effective published accounting policies across the root company and its active subsidiaries without overwriting subsidiary decisions.</summary>
        [HttpGet("group/accounting-policy-consistency")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> GetGroupAccountingPolicyConsistency(
            [FromQuery] string jurisdictionCode, [FromQuery] string frameworkCode,
            [FromQuery] DateTime asOfDate, CancellationToken ct)
        {
            try
            {
                return Ok(await _frameworkAccountingRules.GetGroupPolicyConsistencyAsync(
                    CompanyId, jurisdictionCode, frameworkCode, asOfDate, ct));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpGet("group/accounting-policy-differences")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> ListGroupAccountingPolicyDifferences(CancellationToken ct) =>
            Ok(await _frameworkAccountingRules.ListGroupPolicyDifferenceCasesAsync(CompanyId, ct));

        [HttpPost("group/accounting-policy-differences")]
        [HasPermission(Permissions.ReportsAccountingPoliciesManage)]
        public async Task<IActionResult> CreateGroupAccountingPolicyDifference(
            [FromBody] GroupPolicyDifferenceDraftRequest request, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.CreateGroupPolicyDifferenceCaseAsync(CompanyId, UserId, request, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("group/accounting-policy-differences/{caseId:guid}/review")]
        [HasPermission(Permissions.ReportsAccountingPoliciesReview)]
        public async Task<IActionResult> ReviewGroupAccountingPolicyDifference(Guid caseId, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.ReviewGroupPolicyDifferenceCaseAsync(CompanyId, caseId, UserId, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("group/accounting-policy-differences/{caseId:guid}/return-for-remediation")]
        [HasPermission(Permissions.ReportsAccountingPoliciesReview)]
        public async Task<IActionResult> ReturnGroupAccountingPolicyDifference(
            Guid caseId, [FromBody] ReturnGroupPolicyDifferenceRequest request, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.ReturnGroupPolicyDifferenceCaseForRemediationAsync(
                CompanyId, caseId, UserId, request.Reason, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("group/accounting-policy-differences/{caseId:guid}/resubmit")]
        [HasPermission(Permissions.ReportsAccountingPoliciesManage)]
        public async Task<IActionResult> ResubmitGroupAccountingPolicyDifference(
            Guid caseId, [FromBody] ResubmitGroupPolicyDifferenceRequest request, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.ResubmitGroupPolicyDifferenceCaseAsync(
                CompanyId, caseId, UserId, request.RevisedAssessment, request.RevisedAction,
                request.RemediationEvidence, request.RevisedDueDate, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("group/accounting-policy-differences/{caseId:guid}/approve")]
        [HasPermission(Permissions.ReportsAccountingPoliciesApprove)]
        public async Task<IActionResult> ApproveGroupAccountingPolicyDifference(Guid caseId, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.ApproveGroupPolicyDifferenceCaseAsync(CompanyId, caseId, UserId, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("group/accounting-policy-differences/{caseId:guid}/resolve")]
        [HasPermission(Permissions.ReportsAccountingPoliciesApprove)]
        public async Task<IActionResult> ResolveGroupAccountingPolicyDifference(
            Guid caseId, [FromBody] ResolveGroupPolicyDifferenceRequest request, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.ResolveGroupPolicyDifferenceCaseAsync(
                CompanyId, caseId, UserId, request.ResolutionEvidence, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("framework-source-schedules/ifrs9-ecl")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> CalculateIfrs9ExpectedCreditLossSchedule(
            [FromBody] CalculateIfrs9EclScheduleRequest request, CancellationToken ct)
        {
            if (!string.Equals(request.FrameworkCode, "IFRS", StringComparison.OrdinalIgnoreCase))
                return BadRequest(new { error = "The IFRS 9 simplified-approach provision matrix is available only for entities configured under IFRS; other frameworks require their own approved credit-loss method." });
            try
            {
                var entityProfiles = await _db.TenantJurisdictions.AsNoTracking()
                    .Where(x => x.CompanyId == CompanyId).ToListAsync(ct);
                var verifiedProfiles = entityProfiles.Where(x =>
                    string.Equals(x.ConfigurationStatus, "Verified", StringComparison.OrdinalIgnoreCase)).ToArray();
                var primaryProfiles = verifiedProfiles.Where(x => x.IsPrimary).ToArray();
                var selectedProfile = primaryProfiles.Length == 1 ? primaryProfiles[0] :
                    primaryProfiles.Length == 0 && verifiedProfiles.Length == 1 ? verifiedProfiles[0] : null;
                if (selectedProfile == null ||
                    !string.Equals(selectedProfile.CountryCode, request.JurisdictionCode, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(selectedProfile.ReportingFramework, request.FrameworkCode, StringComparison.OrdinalIgnoreCase))
                    return Conflict(new { error = "The IFRS 9 ECL schedule requires one verified, unambiguous entity jurisdiction/framework profile matching the request." });
                var policies = await _frameworkAccountingRules.ListAsync(
                    CompanyId, request.JurisdictionCode, request.FrameworkCode, "financial-instruments", ct);
                var policy = policies.Where(x => x.Status == "Published" && x.ApprovedBy.HasValue &&
                        x.ApprovedAt.HasValue && x.PublishedAt.HasValue &&
                        x.EffectiveFrom.Date <= request.AsOfDate.Date &&
                        (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= request.AsOfDate.Date) &&
                        FrameworkSourceScheduleEngine.IsSupported(x.FrameworkCode, "financial-instruments",
                            x.ExecutableTreatmentCode ?? string.Empty))
                    .OrderByDescending(x => x.IsLocalOverride).ThenByDescending(x => x.EffectiveFrom)
                    .ThenByDescending(x => x.Version).FirstOrDefault();
                if (policy == null || string.IsNullOrWhiteSpace(policy.TreatmentParametersJson))
                    return Conflict(new { error = "No published, approved and effective IFRS 9 ECL policy with a versioned provision-matrix scenario set is configured." });
                var parameters = JsonSerializer.Deserialize<EclPolicyTreatmentParameters>(
                    policy.TreatmentParametersJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                if (parameters?.Scenarios == null)
                    return Conflict(new { error = "The approved ECL policy does not contain a valid scenario matrix." });
                var result = await _notes.CalculateReceivableExpectedCreditLossAsync(
                    CompanyId, policy.RuleId, request.AsOfDate, parameters.Scenarios, ct);
                return Ok(new
                {
                    policy.RuleId, policy.Version, policy.StandardReference, policy.EffectiveFrom,
                    policy.EffectiveTo, asOfDate = request.AsOfDate.Date, result.GrossExposure,
                    result.Scenarios, result.WeightedExpectedCreditLoss, result.CoveragePercent,
                    result.MeasurementBasis, sourceEvidence = result.SourceEvidenceReferences
                });
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
            catch (JsonException) { return Conflict(new { error = "The approved ECL treatment parameters are malformed." }); }
        }

        [HttpPost("framework-accounting-policies/execute")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> ExecuteFrameworkAccountingTreatment(
            [FromBody] FrameworkAccountingExecutionRequest request, CancellationToken ct)
        {
            try
            {
                return Ok(await _frameworkAccountingRules.ExecuteAsync(CompanyId,
                    request.JurisdictionCode, request.FrameworkCode, request.TopicCode,
                    request.AsOfDate, request.Input, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("framework-accounting-policies")]
        [HasPermission(Permissions.ReportsAccountingPoliciesManage)]
        public async Task<IActionResult> CreateFrameworkAccountingPolicy(
            [FromBody] FrameworkAccountingPolicyDraftRequest request, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.CreateDraftAsync(CompanyId, UserId, request, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("framework-accounting-policies/{jurisdiction}/{framework}/{topic}/{version:int}/review")]
        [HasPermission(Permissions.ReportsAccountingPoliciesReview)]
        public async Task<IActionResult> ReviewFrameworkAccountingPolicy(
            string jurisdiction, string framework, string topic, int version, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.ReviewAsync(CompanyId, jurisdiction, framework, topic, version, UserId, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("framework-accounting-policies/{jurisdiction}/{framework}/{topic}/{version:int}/approve")]
        [HasPermission(Permissions.ReportsAccountingPoliciesApprove)]
        public async Task<IActionResult> ApproveFrameworkAccountingPolicy(
            string jurisdiction, string framework, string topic, int version, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.ApproveAsync(CompanyId, jurisdiction, framework, topic, version, UserId, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("framework-accounting-policies/{jurisdiction}/{framework}/{topic}/{version:int}/publish")]
        [HasPermission(Permissions.ReportsAccountingPoliciesPublish)]
        public async Task<IActionResult> PublishFrameworkAccountingPolicy(
            string jurisdiction, string framework, string topic, int version, CancellationToken ct)
        {
            try { return Ok(await _frameworkAccountingRules.PublishAsync(CompanyId, jurisdiction, framework, topic, version, UserId, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("dimensions/{dimensionType}/{dimensionId:guid}")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetDimensionDrilldown(
            string dimensionType, Guid dimensionId, [FromQuery] DateTime from,
            [FromQuery] DateTime to, CancellationToken ct)
        {
            try
            {
                return Ok(await _dimensionDrilldown.GetAsync(CompanyId, dimensionType, dimensionId, from, to, ct));
            }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        /// <summary>Seals the full company-scoped statement pack as immutable, hash-verifiable report evidence.</summary>
        [HttpPost("full-statement-snapshots")]
        [HasPermission(Permissions.ReportsExport)]
        public async Task<IActionResult> CreateFullStatementSnapshot(
            [FromBody] CreateFinancialStatementSnapshotRequest request, CancellationToken ct)
        {
            if (!IsValidPeriod(request.From, request.To))
                return BadRequest(new { error = "A valid from/to date range of no more than ten years is required." });

            var pack = await BuildStatementPackAsync(request.From, request.To, ct);
            var reportingContext = await BuildReportingContextAsync(request.To.Date, ct);
            var reportJson = JsonSerializer.Serialize(new
            {
                periodStart = request.From.Date,
                periodEnd = request.To.Date,
                reportingContext,
                statementPack = pack,
                reconciliation = pack.Reconciliation,
                issueStatus = StatementPackIssueStatus(pack)
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var snapshot = await _statementSnapshots.CreateAsync(
                CompanyId, UserId, request.From, request.To, reportJson, ct);
            var issuance = await _reportIssuance.PrepareAsync(CompanyId, "company", snapshot.SnapshotHash, UserId, ct);
            using var document = JsonDocument.Parse(snapshot.ReportJson);
            return Ok(new
            {
                snapshotId = snapshot.SnapshotId,
                companyId = snapshot.CompanyId,
                createdAtUtc = snapshot.CreatedAtUtc,
                periodStart = snapshot.PeriodStart,
                periodEnd = snapshot.PeriodEnd,
                snapshotHash = snapshot.SnapshotHash,
                issuance,
                issueStatus = StatementPackIssueStatus(pack),
                report = document.RootElement.Clone()
            });
        }

        /// <summary>Lists immutable financial statement snapshots for the authenticated company.</summary>
        [HttpGet("full-statement-snapshots")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> ListFullStatementSnapshots(
            [FromQuery] int take = 25, CancellationToken ct = default)
        {
            var snapshots = await _statementSnapshots.ListAsync(CompanyId, take, ct);
            return Ok(snapshots.Select(x => new
            {
                x.SnapshotId, x.CompanyId, x.CreatedBy, x.CreatedAtUtc,
                x.PeriodStart, x.PeriodEnd, x.SnapshotHash
            }));
        }

        /// <summary>Retrieves a sealed full statement pack and verifies its SHA-256 integrity.</summary>
        [HttpGet("full-statement-snapshots/{snapshotHash}")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetFullStatementSnapshot(string snapshotHash, CancellationToken ct)
        {
            var snapshot = await _statementSnapshots.GetAsync(CompanyId, snapshotHash, ct);
            if (snapshot == null) return NotFound();
            using var document = JsonDocument.Parse(snapshot.ReportJson);
            var issueStatus = document.RootElement.TryGetProperty("issueStatus", out var storedIssueStatus)
                ? storedIssueStatus.GetString()
                : null;
            return Ok(new
            {
                snapshot.SnapshotId, snapshot.CompanyId, snapshot.CreatedBy, snapshot.CreatedAtUtc,
                snapshot.PeriodStart, snapshot.PeriodEnd, snapshot.SnapshotHash,
                issueStatus,
                report = document.RootElement.Clone()
            });
        }

        [HttpGet("full-statement-snapshots/{snapshotHash}/issuance")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetFullStatementSnapshotIssuance(string snapshotHash, CancellationToken ct)
        {
            try { return Ok(await _reportIssuance.GetAsync(CompanyId, "company", snapshotHash, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("full-statement-snapshots/{snapshotHash}/issuance/review")]
        [HasPermission(Permissions.ReportsIssuanceReview)]
        public async Task<IActionResult> ReviewFullStatementSnapshot(string snapshotHash, [FromBody] ReportIssuanceDecisionRequest request, CancellationToken ct)
        {
            try { return Ok(await _reportIssuance.ReviewAsync(CompanyId, "company", snapshotHash, UserId, request.Note, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("full-statement-snapshots/{snapshotHash}/issuance/approve")]
        [HasPermission(Permissions.ReportsIssuanceApprove)]
        public async Task<IActionResult> ApproveFullStatementSnapshot(string snapshotHash, [FromBody] ReportIssuanceDecisionRequest request, CancellationToken ct)
        {
            try { return Ok(await _reportIssuance.ApproveAsync(CompanyId, "company", snapshotHash, UserId, request.Note, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("full-statement-snapshots/{snapshotHash}/issuance/publish")]
        [HasPermission(Permissions.ReportsIssuancePublish)]
        public async Task<IActionResult> PublishFullStatementSnapshot(string snapshotHash, [FromBody] ReportIssuanceDecisionRequest request, CancellationToken ct)
        {
            try { return Ok(await _reportIssuance.PublishAsync(CompanyId, "company", snapshotHash, UserId, request.Note, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        /// <summary>Full financial statement pack for a selected reporting period.</summary>
        [HttpGet("full-statement-pack")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetFullStatementPack([FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            if (!IsValidPeriod(from, to))
                return BadRequest(new { error = "A valid from/to date range of no more than ten years is required." });
            var pack = await BuildStatementPackAsync(from, to, ct);
            var reportingContext = await BuildReportingContextAsync(to.Date, ct);
            return Ok(new
            {
                periodStart = from.Date,
                periodEnd = to.Date,
                generatedAtUtc = DateTime.UtcNow,
                issueStatus = StatementPackIssueStatus(pack),
                reportingContext,
                balanceSheet = pack.BalanceSheet,
                incomeStatement = pack.IncomeStatement,
                statementOfChangesInEquity = pack.StatementOfChangesInEquity,
                cashFlowStatement = pack.CashFlowStatement,
                notes = pack.Notes,
                managementPerformanceMeasures = pack.ManagementPerformanceMeasures,
                ifrs18ProfitOrLossPresentation = pack.Ifrs18ProfitOrLossPresentation,
                ifrs18OperatingExpensePresentation = pack.Ifrs18OperatingExpensePresentation,
                reconciliation = pack.Reconciliation
            });
        }

        /// <summary>
        /// Current and explicitly selected comparative periods. No prior-period dates are
        /// guessed: callers must supply both ranges so non-calendar fiscal years are handled safely.
        /// </summary>
        [HttpGet("comparative-statement-pack")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetComparativeStatementPack(
            [FromQuery] DateTime from, [FromQuery] DateTime to,
            [FromQuery] DateTime compareFrom, [FromQuery] DateTime compareTo,
            CancellationToken ct)
        {
            if (!IsValidPeriod(from, to) || !IsValidPeriod(compareFrom, compareTo))
                return BadRequest(new { error = "Both current and comparative periods must be valid date ranges of no more than ten years." });

            var current = await BuildStatementPackAsync(from, to, ct);
            var comparative = await BuildStatementPackAsync(compareFrom, compareTo, ct);
            var currentReportingContext = await BuildReportingContextAsync(to.Date, ct);
            var comparativeReportingContext = await BuildReportingContextAsync(compareTo.Date, ct);
            var ifrs18OperatingExpenseComparativeBridge = await _ifrs18ExpensePresentation.GetComparativeBridgeAsync(
                CompanyId, compareFrom, compareTo, from, to, ct);
            var ifrs18ProfitOrLossComparativeBridge = await _ifrs18Presentation.GetComparativeBridgeAsync(
                CompanyId, compareFrom, compareTo, from, to, ct);
            return Ok(new
            {
                generatedAtUtc = DateTime.UtcNow,
                currentPeriod = new { from = from.Date, to = to.Date },
                comparativePeriod = new { from = compareFrom.Date, to = compareTo.Date },
                currentReportingContext,
                comparativeReportingContext,
                ifrs18OperatingExpenseComparativeBridge,
                ifrs18ProfitOrLossComparativeBridge,
                currentReconciliation = current.Reconciliation,
                comparativeReconciliation = comparative.Reconciliation,
                current,
                comparative
            });
        }

        /// <summary>Exports current and selected comparative statements, including the IFRS 18 reclassification bridge, as an Office Open XML workbook.</summary>
        [HttpGet("comparative-statement-pack.xlsx")]
        [HasPermission(Permissions.ReportsExport)]
        public async Task<IActionResult> ExportComparativeStatementPackXlsx(
            [FromQuery] DateTime from, [FromQuery] DateTime to,
            [FromQuery] DateTime compareFrom, [FromQuery] DateTime compareTo,
            [FromQuery] string? snapshotHash, CancellationToken ct)
        {
            if (!IsValidPeriod(from, to) || !IsValidPeriod(compareFrom, compareTo))
                return BadRequest(new { error = "Both current and comparative periods must be valid date ranges." });
            var current = await BuildStatementPackAsync(from, to, ct);
            var comparative = await BuildStatementPackAsync(compareFrom, compareTo, ct);
            var savedSnapshot = string.IsNullOrWhiteSpace(snapshotHash) ? null :
                await _ifrs18ExpensePresentation.GetComparativeDisclosureSnapshotAsync(CompanyId, snapshotHash, ct);
            if (!string.IsNullOrWhiteSpace(snapshotHash) && savedSnapshot == null) return NotFound();
            if (savedSnapshot != null &&
                (savedSnapshot.ComparativeBridge.ComparativePeriodStart != compareFrom.Date ||
                 savedSnapshot.ComparativeBridge.ComparativePeriodEnd != compareTo.Date ||
                 savedSnapshot.ComparativeBridge.CurrentPeriodStart != from.Date ||
                 savedSnapshot.ComparativeBridge.CurrentPeriodEnd != to.Date))
                return BadRequest(new { error = "The sealed IFRS 18 snapshot periods do not match the requested comparative export periods." });
            var bridge = savedSnapshot?.ComparativeBridge ?? await _ifrs18ExpensePresentation.GetComparativeBridgeAsync(
                CompanyId, compareFrom, compareTo, from, to, ct);
            var profitOrLossBridge = savedSnapshot?.ProfitOrLossComparativeBridge ??
                await _ifrs18Presentation.GetComparativeBridgeAsync(
                    CompanyId, compareFrom, compareTo, from, to, ct);
            var profitOrLossAnalysis = profitOrLossBridge.CurrentAssessmentComparativeAnalysis ??
                profitOrLossBridge.RestatedUnderCurrentPolicy;
            var expenseAnalysis = bridge.CurrentAssessmentComparativeAnalysis ?? bridge.RestatedUnderCurrentPolicy;
            var sheets = new List<ReportingExportSheet>
            {
                ToSheet("Current Position", current.BalanceSheet),
                ToSheet("Current Profit Loss", current.IncomeStatement),
                ToSheet("Current Equity", current.StatementOfChangesInEquity),
                ToSheet("Current Cash Flows", current.CashFlowStatement),
                ToSheet("Current Notes", current.Notes),
                ToSheet("Current IFRS18 MPMs", current.ManagementPerformanceMeasures),
                ToSheet("Current IFRS18 P&L", current.Ifrs18ProfitOrLossPresentation),
                ToSheet("Current IFRS18 Expenses", current.Ifrs18OperatingExpensePresentation),
                ToSheet("Current Reconciliation", current.Reconciliation),
                ToSheet("Comparative Position", comparative.BalanceSheet),
                ToSheet("Comparative Profit Loss", comparative.IncomeStatement),
                ToSheet("Comparative Equity", comparative.StatementOfChangesInEquity),
                ToSheet("Comparative Cash Flows", comparative.CashFlowStatement),
                ToSheet("Comparative Notes", comparative.Notes),
                ToSheet("Comparative IFRS18 MPMs", comparative.ManagementPerformanceMeasures),
                ToSheet("Comparative IFRS18 P&L", comparative.Ifrs18ProfitOrLossPresentation),
                ToSheet("Comparative IFRS18 Expenses", comparative.Ifrs18OperatingExpensePresentation),
                ToSheet("Comparative Reconciliation", comparative.Reconciliation),
                ToSheet("Original IFRS18 P&L", profitOrLossBridge.OriginallyReported),
                ToSheet(profitOrLossBridge.ComparativeMustRemainAsReported ? "IFRS18 Assessment Impact" : "Restated IFRS18 P&L", profitOrLossAnalysis),
                ToSheet("IFRS18 Category Reclassification", profitOrLossBridge.CategoryAdjustments),
                ToSheet("IFRS18 Account Line Reclassification", profitOrLossBridge.AccountLineAdjustments),
                ToSheet("IFRS18 B41 Disclosure", (object?)profitOrLossBridge.BusinessActivityAssessmentChange ?? new { status = "No assessment change" }),
                ToSheet("Original IFRS18 Expenses", bridge.OriginallyReported),
                ToSheet(bridge.ComparativeMustRemainAsReported ? "IFRS18 Expense Impact" : "Restated IFRS18 Expenses", expenseAnalysis),
                ToSheet("IFRS18 Reclassification", bridge.LineAdjustments),
                ToSheet("Report Metadata", new { currentPeriodStart = from.Date, currentPeriodEnd = to.Date,
                    comparativePeriodStart = compareFrom.Date, comparativePeriodEnd = compareTo.Date,
                    expenseBridgeComplete = bridge.Complete, expenseBridgeStatus = bridge.Status,
                    expenseBridgeFingerprint = bridge.SourceFingerprint,
                    expenseComparativeMustRemainAsReported = bridge.ComparativeMustRemainAsReported,
                    profitOrLossBridgeComplete = profitOrLossBridge.Complete,
                    profitOrLossBridgeStatus = profitOrLossBridge.Status,
                    profitOrLossBridgeFingerprint = profitOrLossBridge.SourceFingerprint,
                    businessActivityAssessmentChange = profitOrLossBridge.BusinessActivityAssessmentChange,
                    currentReconciliation = current.Reconciliation,
                    comparativeReconciliation = comparative.Reconciliation,
                    generatedAtUtc = DateTime.UtcNow })
            };
            var bytes = ReportingDocumentExportService.CreateXlsx(sheets);
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"ApexERP-Comparative-Financial-Statements-{to:yyyyMMdd}.xlsx");
        }

        /// <summary>Exports current and selected comparative statements, including the IFRS 18 reclassification bridge, as PDF.</summary>
        [HttpGet("comparative-statement-pack.pdf")]
        [HasPermission(Permissions.ReportsExport)]
        public async Task<IActionResult> ExportComparativeStatementPackPdf(
            [FromQuery] DateTime from, [FromQuery] DateTime to,
            [FromQuery] DateTime compareFrom, [FromQuery] DateTime compareTo,
            [FromQuery] string? snapshotHash, CancellationToken ct)
        {
            if (!IsValidPeriod(from, to) || !IsValidPeriod(compareFrom, compareTo))
                return BadRequest(new { error = "Both current and comparative periods must be valid date ranges." });
            var current = await BuildStatementPackAsync(from, to, ct);
            var comparative = await BuildStatementPackAsync(compareFrom, compareTo, ct);
            var savedSnapshot = string.IsNullOrWhiteSpace(snapshotHash) ? null :
                await _ifrs18ExpensePresentation.GetComparativeDisclosureSnapshotAsync(CompanyId, snapshotHash, ct);
            if (!string.IsNullOrWhiteSpace(snapshotHash) && savedSnapshot == null) return NotFound();
            if (savedSnapshot != null &&
                (savedSnapshot.ComparativeBridge.ComparativePeriodStart != compareFrom.Date ||
                 savedSnapshot.ComparativeBridge.ComparativePeriodEnd != compareTo.Date ||
                 savedSnapshot.ComparativeBridge.CurrentPeriodStart != from.Date ||
                 savedSnapshot.ComparativeBridge.CurrentPeriodEnd != to.Date))
                return BadRequest(new { error = "The sealed IFRS 18 snapshot periods do not match the requested comparative export periods." });
            var bridge = savedSnapshot?.ComparativeBridge ?? await _ifrs18ExpensePresentation.GetComparativeBridgeAsync(
                CompanyId, compareFrom, compareTo, from, to, ct);
            var profitOrLossBridge = savedSnapshot?.ProfitOrLossComparativeBridge ??
                await _ifrs18Presentation.GetComparativeBridgeAsync(
                    CompanyId, compareFrom, compareTo, from, to, ct);
            var profitOrLossAnalysis = profitOrLossBridge.CurrentAssessmentComparativeAnalysis ??
                profitOrLossBridge.RestatedUnderCurrentPolicy;
            var expenseAnalysis = bridge.CurrentAssessmentComparativeAnalysis ?? bridge.RestatedUnderCurrentPolicy;
            var sections = new (string Name, object Data)[]
            {
                ("Current Financial Position", current.BalanceSheet),
                ("Current Profit or Loss", current.IncomeStatement),
                ("Current Changes in Equity", current.StatementOfChangesInEquity),
                ("Current Cash Flows", current.CashFlowStatement),
                ("Current Notes", current.Notes),
                ("Current IFRS 18 Management Performance Measures", current.ManagementPerformanceMeasures),
                ("Current IFRS 18 Profit or Loss", current.Ifrs18ProfitOrLossPresentation),
                ("Current IFRS 18 Operating Expenses", current.Ifrs18OperatingExpensePresentation),
                ("Current Statement Reconciliation", current.Reconciliation),
                ("Comparative Financial Position", comparative.BalanceSheet),
                ("Comparative Profit or Loss", comparative.IncomeStatement),
                ("Comparative Changes in Equity", comparative.StatementOfChangesInEquity),
                ("Comparative Cash Flows", comparative.CashFlowStatement),
                ("Comparative Notes", comparative.Notes),
                ("Comparative IFRS 18 Management Performance Measures", comparative.ManagementPerformanceMeasures),
                ("Comparative IFRS 18 Profit or Loss", comparative.Ifrs18ProfitOrLossPresentation),
                ("Comparative IFRS 18 Operating Expenses", comparative.Ifrs18OperatingExpensePresentation),
                ("Comparative Statement Reconciliation", comparative.Reconciliation),
                ("Originally Reported IFRS 18 Profit or Loss", profitOrLossBridge.OriginallyReported),
                (profitOrLossBridge.ComparativeMustRemainAsReported ? "IFRS 18 Assessment Impact" : "Restated IFRS 18 Profit or Loss", profitOrLossAnalysis),
                ("IFRS 18 Category Reclassification", profitOrLossBridge.CategoryAdjustments),
                ("IFRS 18 Account Line Reclassification", profitOrLossBridge.AccountLineAdjustments),
                ("IFRS 18 Business Activity Change Disclosure", profitOrLossBridge.BusinessActivityAssessmentChange ?? (object)"No assessment change"),
                ("IFRS 18 Profit or Loss Bridge Metadata", new { profitOrLossBridge.Complete, profitOrLossBridge.Status, profitOrLossBridge.SourceFingerprint }),
                ("Originally Reported IFRS 18 Expenses", bridge.OriginallyReported),
                (bridge.ComparativeMustRemainAsReported ? "IFRS 18 Expense Assessment Impact" : "Restated IFRS 18 Expenses", expenseAnalysis),
                ("IFRS 18 Comparative Reclassification", bridge.LineAdjustments),
                ("Comparative Reclassification Metadata", new { bridge.Complete, bridge.Status, bridge.SourceFingerprint,
                    currentPeriodStart = from.Date, currentPeriodEnd = to.Date,
                    comparativePeriodStart = compareFrom.Date, comparativePeriodEnd = compareTo.Date })
            };
            var lines = new List<(string Field, string Value)>();
            foreach (var (name, data) in sections)
            {
                lines.Add((name, ""));
                foreach (var row in ReportingDocumentExportService.Flatten(
                    System.Text.Json.JsonSerializer.SerializeToElement(data)))
                    lines.Add((row.Field, row.Value));
            }
            var bytes = ReportingDocumentExportService.CreatePdf(
                $"ApexERP Comparative Financial Statements | {from:yyyy-MM-dd} to {to:yyyy-MM-dd}", lines);
            return File(bytes, "application/pdf",
                $"ApexERP-Comparative-Financial-Statements-{to:yyyyMMdd}.pdf");
        }

        /// <summary>Exports the selected company-scoped financial statement pack as a genuine Office Open XML workbook.</summary>
        [HttpGet("full-statement-pack.xlsx")]
        [HasPermission(Permissions.ReportsExport)]
        public async Task<IActionResult> ExportFullStatementPackXlsx(
            [FromQuery] DateTime from, [FromQuery] DateTime to,
            [FromQuery] string? snapshotHash, CancellationToken ct)
        {
            if (!IsValidPeriod(from, to))
                return BadRequest(new { error = "A valid from/to date range of no more than ten years is required." });
            var source = await ResolveFullStatementExportSourceAsync(from, to, snapshotHash, ct);
            if (source.Error != null) return source.Error;
            var pack = source.Pack!;
            var context = source.Context!;
            var generatedAtUtc = source.Snapshot?.CreatedAtUtc ?? DateTime.UtcNow;
            var sheets = new List<ReportingExportSheet>
            {
                ToSheet("Financial Position", pack.BalanceSheet),
                ToSheet("Profit or Loss", pack.IncomeStatement),
                ToSheet("Changes in Equity", pack.StatementOfChangesInEquity),
                ToSheet("Cash Flows", pack.CashFlowStatement),
                ToSheet("Notes", pack.Notes),
                ToSheet("IFRS 18 MPMs", pack.ManagementPerformanceMeasures),
                ToSheet("IFRS 18 Profit or Loss", pack.Ifrs18ProfitOrLossPresentation),
                ToSheet("IFRS 18 Operating Expenses", pack.Ifrs18OperatingExpensePresentation),
                ToSheet("Statement Reconciliation", pack.Reconciliation),
                ToSheet("Report Metadata", new { periodStart = from.Date, periodEnd = to.Date, generatedAtUtc, issueStatus = StatementPackIssueStatus(pack), snapshotHash = source.Snapshot?.SnapshotHash, reportingContext = context })
            };
            var bytes = ReportingDocumentExportService.CreateXlsx(sheets);
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"ApexERP-Financial-Statements-{to:yyyyMMdd}.xlsx");
        }

        /// <summary>Exports the same company-scoped financial statement pack as a readable PDF document.</summary>
        [HttpGet("full-statement-pack.pdf")]
        [HasPermission(Permissions.ReportsExport)]
        public async Task<IActionResult> ExportFullStatementPackPdf(
            [FromQuery] DateTime from, [FromQuery] DateTime to,
            [FromQuery] string? snapshotHash, CancellationToken ct)
        {
            if (!IsValidPeriod(from, to))
                return BadRequest(new { error = "A valid from/to date range of no more than ten years is required." });
            var source = await ResolveFullStatementExportSourceAsync(from, to, snapshotHash, ct);
            if (source.Error != null) return source.Error;
            var pack = source.Pack!;
            var context = source.Context!;
            var generatedAtUtc = source.Snapshot?.CreatedAtUtc ?? DateTime.UtcNow;
            var sections = new[]
            {
                ("Financial Position", (object)pack.BalanceSheet),
                ("Profit or Loss", pack.IncomeStatement),
                ("Changes in Equity", pack.StatementOfChangesInEquity),
                ("Cash Flows", pack.CashFlowStatement),
                ("Notes", pack.Notes),
                ("IFRS 18 MPMs", pack.ManagementPerformanceMeasures),
                ("IFRS 18 Profit or Loss", pack.Ifrs18ProfitOrLossPresentation),
                ("IFRS 18 Operating Expenses", pack.Ifrs18OperatingExpensePresentation),
                ("Statement Reconciliation", pack.Reconciliation),
                ("Issue Status", StatementPackIssueStatus(pack)),
                ("Report Metadata", new { periodStart = from.Date, periodEnd = to.Date, generatedAtUtc, issueStatus = StatementPackIssueStatus(pack), snapshotHash = source.Snapshot?.SnapshotHash, reportingContext = context })
            };
            var lines = new List<(string Field, string Value)>();
            foreach (var (name, data) in sections)
            {
                lines.Add((name, ""));
                foreach (var row in ReportingDocumentExportService.Flatten(System.Text.Json.JsonSerializer.SerializeToElement(data)))
                    lines.Add((row.Field, row.Value));
            }
            var bytes = ReportingDocumentExportService.CreatePdf(
                $"ApexERP Financial Statements | {from:yyyy-MM-dd} to {to:yyyy-MM-dd}", lines, generatedAtUtc);
            return File(bytes, "application/pdf", $"ApexERP-Financial-Statements-{to:yyyyMMdd}.pdf");
        }

        private static ReportingExportSheet ToSheet<T>(string name, T data) =>
            new(name, ReportingDocumentExportService.Flatten(System.Text.Json.JsonSerializer.SerializeToElement(data)));

        private async Task<(StatementPack? Pack, object? Context, FinancialStatementReportSnapshot? Snapshot, IActionResult? Error)> ResolveFullStatementExportSourceAsync(
            DateTime from, DateTime to, string? snapshotHash, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(snapshotHash))
                return (await BuildStatementPackAsync(from, to, ct),
                    await BuildReportingContextAsync(to.Date, ct), null, null);

            var snapshot = await _statementSnapshots.GetAsync(CompanyId, snapshotHash, ct);
            if (snapshot == null) return (null, null, null, NotFound());
            if (snapshot.PeriodStart != from.Date || snapshot.PeriodEnd != to.Date)
                return (null, null, snapshot, BadRequest(new { error = "The sealed report snapshot periods do not match the requested export period." }));

            using var document = JsonDocument.Parse(snapshot.ReportJson);
            var statementPack = document.RootElement.GetProperty("statementPack");
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var pack = new StatementPack(
                statementPack.GetProperty("balanceSheet").Deserialize<BalanceSheetResult>(options)
                    ?? throw new InvalidOperationException("The sealed balance-sheet payload is invalid."),
                statementPack.GetProperty("incomeStatement").Deserialize<IncomeStatementResult>(options)
                    ?? throw new InvalidOperationException("The sealed income-statement payload is invalid."),
                statementPack.GetProperty("statementOfChangesInEquity").Deserialize<StatementOfChangesInEquityResult>(options)
                    ?? throw new InvalidOperationException("The sealed equity-statement payload is invalid."),
                statementPack.GetProperty("cashFlowStatement").Deserialize<CashFlowStatementResult>(options)
                    ?? throw new InvalidOperationException("The sealed cash-flow payload is invalid."),
                statementPack.GetProperty("notes").Deserialize<NotesToFinancialStatementsResult>(options)
                    ?? throw new InvalidOperationException("The sealed notes payload is invalid."),
                statementPack.GetProperty("managementPerformanceMeasures").Deserialize<IReadOnlyList<ManagementPerformanceMeasureDocument>>(options)
                    ?? throw new InvalidOperationException("The sealed management-measure payload is invalid."),
                statementPack.GetProperty("ifrs18ProfitOrLossPresentation").Deserialize<Ifrs18ProfitOrLossPresentation>(options)
                    ?? throw new InvalidOperationException("The sealed IFRS 18 profit-or-loss payload is invalid."),
                statementPack.GetProperty("ifrs18OperatingExpensePresentation").Deserialize<Ifrs18OperatingExpensePresentation>(options)
                    ?? throw new InvalidOperationException("The sealed IFRS 18 expense payload is invalid."),
                statementPack.GetProperty("reconciliation").Deserialize<FinancialStatementReconciliationResult>(options)
                    ?? throw new InvalidOperationException("The sealed reconciliation payload is invalid."));
            var context = document.RootElement.GetProperty("reportingContext").Clone();
            return (pack, context, snapshot, null);
        }

        private async Task<(string? FrameworkCode, bool UsesIfrs18)> ResolveCashFlowFrameworkAsync(
            DateTime from, CancellationToken ct)
        {
            // Resolve framework identity independently from IFRS 18 applicability. A US GAAP
            // report must not inherit IAS 7 elections merely because IFRS 18 is not applicable.
            var jurisdiction = await _db.TenantJurisdictions
                .Where(x => x.CompanyId == CompanyId)
                .OrderByDescending(x => x.IsPrimary)
                .ThenBy(x => x.CountryCode)
                .Select(x => new { x.CountryCode, x.ReportingFramework })
                .FirstOrDefaultAsync(ct);
            var frameworkCode = string.IsNullOrWhiteSpace(jurisdiction?.ReportingFramework)
                ? null
                : jurisdiction.ReportingFramework.Trim().ToUpperInvariant();
            if (frameworkCode != "IFRS") return (frameworkCode, false);
            if (from.Date >= new DateTime(2027, 1, 1)) return (frameworkCode, true);

            // Early application is permitted only when the published, effective-dated
            // framework profile explicitly includes IFRS 18 for this period.
            if (string.IsNullOrWhiteSpace(jurisdiction!.CountryCode)) return (frameworkCode, false);
            var effectiveStandards = await _frameworkProfiles.GetEffectiveStandardsAsync(
                CompanyId, jurisdiction.CountryCode, "IFRS", from.Date, ct);
            return (frameworkCode, effectiveStandards.Any(x =>
                string.Equals(x.Code.Replace(" ", string.Empty), "IFRS18", StringComparison.OrdinalIgnoreCase)));
        }

        private async Task<StatementPack> BuildStatementPackAsync(DateTime from, DateTime to, CancellationToken ct)
        {
            var balanceSheet = await _reports.GetBalanceSheetAsync(CompanyId, to, ct);
            var incomeStatement = await _reports.GetIncomeStatementAsync(CompanyId, from, to, ct);
            var equity = await _equity.GetStatementAsync(CompanyId, from, to, ct);
            var notes = await _notes.GetNotesAsync(CompanyId, from, to, ct);
            var managementPerformanceMeasures = await _managementPerformanceMeasures.ListAsync(CompanyId, from, to, ct);
            var ifrs18ProfitOrLossPresentation = await _ifrs18Presentation.GetPresentationAsync(CompanyId, from, to, ct);
            var (reportingFrameworkCode, usesIfrs18CashFlowStart) =
                await ResolveCashFlowFrameworkAsync(from, ct);
            var usesIas7PolicyChoices = reportingFrameworkCode is "IFRS" or "IFRS_FOR_SME" or "IPSAS_ACCRUAL" or "IPSAS_CASH";
            var ias7Policies = usesIas7PolicyChoices && !usesIfrs18CashFlowStart
                ? await _ifrs18Presentation.GetIas7CashFlowPoliciesAsync(CompanyId, ct)
                : Array.Empty<Ias7CashFlowPolicyRecord>();
            var cashFlow = await _cashFlow.GetStatementAsync(CompanyId, from, to, ct,
                usesIfrs18CashFlowStart ? ifrs18ProfitOrLossPresentation : null,
                usesIfrs18CashFlowStart, ias7Policies, reportingFrameworkCode,
                requireIncomeTaxCashFlowEvidence: reportingFrameworkCode is "IFRS" or "IFRS_FOR_SME" or "US_GAAP" or "IPSAS_ACCRUAL");
            var ifrs18OperatingExpensePresentation = await _ifrs18ExpensePresentation.GetPresentationAsync(CompanyId, from, to, ct);
            var trialBalance = await _reports.GetTrialBalanceAsync(CompanyId, to, ct);
            var reconciliation = FinancialStatementReconciliationService.Evaluate(
                trialBalance, balanceSheet, incomeStatement, equity, cashFlow);
            return new StatementPack(balanceSheet, incomeStatement, equity, cashFlow, notes, managementPerformanceMeasures,
                ifrs18ProfitOrLossPresentation, ifrs18OperatingExpensePresentation, reconciliation);
        }

        private static string StatementPackIssueStatus(StatementPack pack) =>
            pack.Reconciliation.IsReconciled
                ? "RECONCILED — subject to approval"
                : "DRAFT — reconciliation exceptions require review";

        private sealed record StatementPack(
            BalanceSheetResult BalanceSheet,
            IncomeStatementResult IncomeStatement,
            StatementOfChangesInEquityResult StatementOfChangesInEquity,
            CashFlowStatementResult CashFlowStatement,
            NotesToFinancialStatementsResult Notes,
            IReadOnlyList<ManagementPerformanceMeasureDocument> ManagementPerformanceMeasures,
            Ifrs18ProfitOrLossPresentation Ifrs18ProfitOrLossPresentation,
            Ifrs18OperatingExpensePresentation Ifrs18OperatingExpensePresentation,
            FinancialStatementReconciliationResult Reconciliation);

        private static bool IsValidPeriod(DateTime from, DateTime to) =>
            from != default && to != default && from.Date <= to.Date &&
            (to.Date - from.Date).TotalDays <= 3660;
    }
}
