using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public static class Ifrs18PresentationCategories
{
    public const string Operating = "Operating";
    public const string Investing = "Investing";
    public const string Financing = "Financing";
    public const string IncomeTax = "IncomeTax";
    public const string DiscontinuedOperations = "DiscontinuedOperations";
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    { Operating, Investing, Financing, IncomeTax, DiscontinuedOperations };
}

public sealed record Ifrs18AccountMapping(
    Guid AccountId, string AccountCode, string AccountName, string AccountType,
    Guid? MappingId, string? Category, DateTime? EffectiveFrom, DateTime? EffectiveTo,
    string? Rationale, string? MappingStatus, Guid? PreparedBy, Guid? ApprovedBy, DateTime? ApprovedAt,
    Guid? BusinessActivityProfileId = null);

public sealed record Ifrs18PresentationMappingRecord(
    Guid Id, Guid AccountId, string Category, DateTime EffectiveFrom, DateTime? EffectiveTo,
    string Rationale, string Status, Guid PreparedBy, DateTime PreparedAt,
    Guid? ApprovedBy, DateTime? ApprovedAt, Guid? BusinessActivityProfileId = null);

public sealed record Ifrs18BusinessActivityProfileRecord(
    Guid Id,
    bool InvestsInAssetsAsMainBusinessActivity,
    bool ProvidesFinancingToCustomersAsMainBusinessActivity,
    string InvestmentActivityRationale,
    IReadOnlyList<string> InvestmentActivityEvidenceReferences,
    string FinancingActivityRationale,
    IReadOnlyList<string> FinancingActivityEvidenceReferences,
    DateTime EffectiveFrom,
    DateTime? EffectiveTo,
    string Status,
    Guid PreparedBy,
    DateTime PreparedAt,
    Guid? ApprovedBy,
    DateTime? ApprovedAt,
    string? InterestPaidCashFlowCategory = null,
    string? InterestReceivedCashFlowCategory = null,
    string? DividendsReceivedCashFlowCategory = null);

public sealed record Ias7CashFlowPolicyRecord(
    Guid Id, string InterestPaidCategory, string InterestReceivedCategory,
    string DividendsReceivedCategory, string DividendsPaidCategory,
    DateTime EffectiveFrom, DateTime? EffectiveTo, string Rationale,
    IReadOnlyList<string> EvidenceReferences, string Status, Guid PreparedBy,
    DateTime PreparedAt, Guid? ApprovedBy, DateTime? ApprovedAt);

public sealed record Ifrs18PresentationLine(string Category, decimal Amount);
public sealed record Ifrs18AccountPresentationLine(
    Guid AccountId, string AccountCode, string AccountName, string Category, decimal Amount,
    Guid? BusinessActivityProfileId = null);
public sealed record Ifrs18ProfitOrLossComparativeLineAdjustment(
    string Category, decimal OriginallyReported, decimal Restated, decimal Movement);
public sealed record Ifrs18ProfitOrLossComparativeAccountLineAdjustment(
    Guid AccountId, string AccountCode, string AccountName,
    string? OriginallyReportedCategory, string? RestatedCategory,
    decimal OriginallyReported, decimal Restated, decimal Movement);
public sealed record Ifrs18BusinessActivityAssessmentChangeDisclosure(
    DateTime EffectiveFrom,
    Ifrs18BusinessActivityProfileRecord PreviousAssessment,
    Ifrs18BusinessActivityProfileRecord CurrentAssessment,
    IReadOnlyList<Ifrs18ProfitOrLossComparativeAccountLineAdjustment> PriorPeriodAffectedItems,
    Ifrs18ProfitOrLossPresentation? CurrentPeriodBeforeChange,
    Ifrs18ProfitOrLossPresentation CurrentPeriodAfterChange,
    bool Complete,
    string Status);

public sealed record Ifrs18ProfitOrLossComparativeBridge(
    Guid CompanyId, DateTime ComparativePeriodStart, DateTime ComparativePeriodEnd,
    DateTime CurrentPeriodStart, DateTime CurrentPeriodEnd,
    Ifrs18ProfitOrLossPresentation OriginallyReported,
    Ifrs18ProfitOrLossPresentation RestatedUnderCurrentPolicy,
    IReadOnlyList<Ifrs18ProfitOrLossComparativeLineAdjustment> CategoryAdjustments,
    IReadOnlyList<Ifrs18ProfitOrLossComparativeAccountLineAdjustment> AccountLineAdjustments,
    string SourceFingerprint, DateTime GeneratedAtUtc, bool Complete, string Status)
{
    // When the main-business-activity assessment changes, this is a disclosure analysis only.
    // The comparative statement remains OriginallyReported under IFRS 18 paragraph B41.
    public Ifrs18ProfitOrLossPresentation? CurrentAssessmentComparativeAnalysis { get; init; }
    public Ifrs18BusinessActivityAssessmentChangeDisclosure? BusinessActivityAssessmentChange { get; init; }
    public bool ComparativeMustRemainAsReported { get; init; }
}
public sealed record Ifrs18ProfitOrLossPresentation(
    Guid CompanyId, DateTime PeriodStart, DateTime PeriodEnd, string Currency,
    IReadOnlyList<Ifrs18PresentationLine> Categories,
    IReadOnlyList<Ifrs18AccountPresentationLine> AccountLines,
    decimal OperatingProfitOrLoss,
    decimal ProfitOrLossBeforeFinancingAndIncomeTaxes,
    decimal ProfitOrLossBeforeIncomeTaxes,
    decimal ProfitOrLossFromContinuingOperations,
    decimal DiscontinuedOperations,
    decimal ProfitOrLoss,
    int TotalProfitAndLossAccounts, int MappedProfitAndLossAccounts,
    IReadOnlyList<Ifrs18AccountMapping> UnmappedAccounts,
    bool MappingComplete, string Status,
    Ifrs18BusinessActivityProfileRecord? BusinessActivityProfile,
    string BusinessActivityProfileStatus,
    string SourceFingerprint)
{
    public IReadOnlyList<Ifrs18ProfitOrLossPresentation> Segments { get; init; } = Array.Empty<Ifrs18ProfitOrLossPresentation>();
    public IReadOnlyList<Ifrs18BusinessActivityProfileRecord> BusinessActivityProfiles { get; init; } = Array.Empty<Ifrs18BusinessActivityProfileRecord>();
}

/// <summary>
/// Company-scoped, effective-dated IFRS 18 account classification register. Classification
/// proposals are drafts until approved by a different user. A statement only uses an approved
/// mapping that covers its entire reporting period; no account-name inference is performed.
/// </summary>
public sealed class Ifrs18PresentationService
{
    private const string SettingsKey = "reporting.ifrs18.presentation-account-mappings.v2";
    private const string LegacySettingsKey = "reporting.ifrs18.presentation-account-mappings.v1";
    private const string BusinessActivitySettingsKey = "reporting.ifrs18.business-activities.v1";
    private const string Ias7CashFlowPolicySettingsKey = "reporting.ias7.cash-flow-policies.v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    public Ifrs18PresentationService(ApexErpDbContext db, AuditService audit)
    { _db = db; _audit = audit; }

    /// <summary>
    /// Returns the company's effective-dated IFRS 18 main-business-activity declarations.
    /// Draft declarations are visible for governance but are never used in a statement.
    /// </summary>
    public async Task<IReadOnlyList<Ifrs18BusinessActivityProfileRecord>> GetBusinessActivityProfilesAsync(
        Guid companyId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new InvalidOperationException("A company is required.");
        return await ReadBusinessActivityProfiles(companyId, ct);
    }

    /// <summary>Returns the company's draft and approved effective-dated IAS 7 cash-flow policies.</summary>
    public async Task<IReadOnlyList<Ias7CashFlowPolicyRecord>> GetIas7CashFlowPoliciesAsync(Guid companyId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new InvalidOperationException("A company is required.");
        return await ReadIas7CashFlowPolicies(companyId, ct);
    }

    public async Task<Ias7CashFlowPolicyRecord> CreateIas7CashFlowPolicyDraftAsync(
        Guid companyId, Guid actorId, string interestPaidCategory, string interestReceivedCategory,
        string dividendsReceivedCategory, string dividendsPaidCategory, DateTime effectiveFrom,
        DateTime? effectiveTo, string rationale, IReadOnlyList<string>? evidenceReferences,
        CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty)
            throw new InvalidOperationException("A company and preparer are required.");
        if (effectiveFrom == default || (effectiveTo.HasValue && effectiveTo.Value.Date < effectiveFrom.Date))
            throw new InvalidOperationException("A valid effective-from date and optional effective-to date are required.");
        if (string.IsNullOrWhiteSpace(rationale) || rationale.Trim().Length < 10 || rationale.Trim().Length > 2000)
            throw new InvalidOperationException("Provide an IAS 7 cash-flow policy rationale of 10 to 2,000 characters.");
        var evidence = NormalizeEvidence(evidenceReferences);
        if (evidence.Count == 0 || evidence.Count > 20 || evidence.Any(x => x.Length > 250))
            throw new InvalidOperationException("Provide between 1 and 20 IAS 7 policy evidence references, each no longer than 250 characters.");
        var interestPaid = NormalizeIas7PolicyCategory(interestPaidCategory, "Operating", "Financing");
        var interestReceived = NormalizeIas7PolicyCategory(interestReceivedCategory, "Operating", "Investing");
        var dividendsReceived = NormalizeIas7PolicyCategory(dividendsReceivedCategory, "Operating", "Investing");
        var dividendsPaid = NormalizeIas7PolicyCategory(dividendsPaidCategory, "Operating", "Financing");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ias7-cash-flow-policy:{companyId:N}", token);
            if (!await _db.Companies.AnyAsync(x => x.Id == companyId, token))
                throw new InvalidOperationException("Company not found in the selected tenant context.");
            var records = await ReadIas7CashFlowPolicies(companyId, token);
            if (records.Any(x => x.Status is "Draft" or "Approved" &&
                DatesOverlap(effectiveFrom, effectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                throw new InvalidOperationException("An existing IAS 7 cash-flow policy draft or approved policy overlaps the proposed effective period.");
            var created = new Ias7CashFlowPolicyRecord(Guid.NewGuid(), interestPaid, interestReceived,
                dividendsReceived, dividendsPaid, effectiveFrom.Date, effectiveTo?.Date, rationale.Trim(),
                evidence, "Draft", actorId, DateTime.UtcNow, null, null);
            records.Add(created);
            await SaveIas7CashFlowPolicies(companyId, actorId, records, "Reporting.IAS7.CashFlowPolicy.DraftCreated",
                new { created.Id, created.InterestPaidCategory, created.InterestReceivedCategory,
                    created.DividendsReceivedCategory, created.DividendsPaidCategory, created.EffectiveFrom,
                    created.EffectiveTo, created.Rationale, created.EvidenceReferences });
            return created;
        }, ct);
    }

    public async Task<Ias7CashFlowPolicyRecord> ApproveIas7CashFlowPolicyDraftAsync(
        Guid companyId, Guid policyId, Guid approverId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || policyId == Guid.Empty || approverId == Guid.Empty)
            throw new InvalidOperationException("A company, policy and approver are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ias7-cash-flow-policy:{companyId:N}", token);
            var records = await ReadIas7CashFlowPolicies(companyId, token);
            var index = records.FindIndex(x => x.Id == policyId);
            if (index < 0) throw new InvalidOperationException("IAS 7 cash-flow policy draft not found in the selected company.");
            var draft = records[index];
            if (draft.Status != "Draft") throw new InvalidOperationException("Only a draft IAS 7 cash-flow policy can be approved.");
            if (draft.PreparedBy == approverId) throw new InvalidOperationException("The IAS 7 policy preparer cannot approve their own policy.");
            if (records.Any(x => x.Id != policyId && x.Status == "Approved" &&
                DatesOverlap(draft.EffectiveFrom, draft.EffectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                throw new InvalidOperationException("The proposed approval overlaps another approved IAS 7 cash-flow policy.");
            var approved = draft with { Status = "Approved", ApprovedBy = approverId, ApprovedAt = DateTime.UtcNow };
            records[index] = approved;
            await SaveIas7CashFlowPolicies(companyId, approverId, records, "Reporting.IAS7.CashFlowPolicy.Approved",
                new { approved.Id, approved.InterestPaidCategory, approved.InterestReceivedCategory,
                    approved.DividendsReceivedCategory, approved.DividendsPaidCategory, approved.EffectiveFrom, approved.EffectiveTo });
            return approved;
        }, ct);
    }

    public async Task<Ifrs18BusinessActivityProfileRecord> CreateBusinessActivityDraftAsync(
        Guid companyId, Guid actorId,
        bool investsInAssetsAsMainBusinessActivity,
        bool providesFinancingToCustomersAsMainBusinessActivity,
        string investmentActivityRationale, IReadOnlyList<string>? investmentActivityEvidenceReferences,
        string financingActivityRationale, IReadOnlyList<string>? financingActivityEvidenceReferences,
        DateTime effectiveFrom, DateTime? effectiveTo, CancellationToken ct = default,
        string? interestPaidCashFlowCategory = null,
        string? interestReceivedCashFlowCategory = null,
        string? dividendsReceivedCashFlowCategory = null)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty)
            throw new InvalidOperationException("A company and preparer are required.");
        if (effectiveFrom == default || (effectiveTo.HasValue && effectiveTo.Value.Date < effectiveFrom.Date))
            throw new InvalidOperationException("A valid effective-from date and optional effective-to date are required.");
        ValidateBusinessActivityEvidence(investmentActivityRationale, investmentActivityEvidenceReferences,
            investsInAssetsAsMainBusinessActivity, "investment");
        ValidateBusinessActivityEvidence(financingActivityRationale, financingActivityEvidenceReferences,
            providesFinancingToCustomersAsMainBusinessActivity, "customer financing");
        var cashFlowPolicyChoices = new[]
        {
            interestPaidCashFlowCategory, interestReceivedCashFlowCategory, dividendsReceivedCashFlowCategory
        };
        if (cashFlowPolicyChoices.Any(value => !string.IsNullOrWhiteSpace(value) &&
                value is not (Ifrs18PresentationCategories.Operating or Ifrs18PresentationCategories.Investing or Ifrs18PresentationCategories.Financing)))
            throw new InvalidOperationException("IAS 7 cash-flow policy choices must be Operating, Investing or Financing.");
        if (!investsInAssetsAsMainBusinessActivity && !providesFinancingToCustomersAsMainBusinessActivity &&
            cashFlowPolicyChoices.Any(value => !string.IsNullOrWhiteSpace(value)))
            throw new InvalidOperationException("Cash-flow policy choices are only applicable when the entity has a specified main business activity.");

        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ifrs18-business-activity:{companyId:N}", token);
            if (!await _db.Companies.AnyAsync(x => x.Id == companyId, token))
                throw new InvalidOperationException("Company not found in the selected tenant context.");
            var records = await ReadBusinessActivityProfiles(companyId, token);
            if (records.Any(x => x.Status is "Draft" or "Approved" &&
                DatesOverlap(effectiveFrom, effectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                throw new InvalidOperationException("An existing IFRS 18 business-activity draft or approved profile overlaps the proposed effective period.");

            var created = new Ifrs18BusinessActivityProfileRecord(
                Guid.NewGuid(), investsInAssetsAsMainBusinessActivity, providesFinancingToCustomersAsMainBusinessActivity,
                investmentActivityRationale.Trim(), NormalizeEvidence(investmentActivityEvidenceReferences),
                financingActivityRationale.Trim(), NormalizeEvidence(financingActivityEvidenceReferences),
                effectiveFrom.Date, effectiveTo?.Date, "Draft", actorId, DateTime.UtcNow, null, null,
                NormalizeCashFlowPolicyCategory(interestPaidCashFlowCategory),
                NormalizeCashFlowPolicyCategory(interestReceivedCashFlowCategory),
                NormalizeCashFlowPolicyCategory(dividendsReceivedCashFlowCategory));
            records.Add(created);
            await SaveBusinessActivityProfiles(companyId, actorId, records,
                "Reporting.IFRS18.BusinessActivityProfile.DraftCreated",
                new { created.Id, created.InvestsInAssetsAsMainBusinessActivity, created.ProvidesFinancingToCustomersAsMainBusinessActivity,
                    created.InterestPaidCashFlowCategory, created.InterestReceivedCashFlowCategory,
                    created.DividendsReceivedCashFlowCategory, created.EffectiveFrom, created.EffectiveTo });
            return created;
        }, ct);
    }

    public async Task<Ifrs18BusinessActivityProfileRecord> ApproveBusinessActivityDraftAsync(
        Guid companyId, Guid profileId, Guid approverId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || profileId == Guid.Empty || approverId == Guid.Empty)
            throw new InvalidOperationException("A company, profile and approver are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ifrs18-business-activity:{companyId:N}", token);
            var records = await ReadBusinessActivityProfiles(companyId, token);
            var index = records.FindIndex(x => x.Id == profileId);
            if (index < 0) throw new InvalidOperationException("IFRS 18 business-activity draft not found in the selected company.");
            var draft = records[index];
            if (draft.Status != "Draft")
                throw new InvalidOperationException("Only a draft IFRS 18 business-activity profile can be approved.");
            if (draft.PreparedBy == approverId)
                throw new InvalidOperationException("The business-activity profile preparer cannot approve their own declaration.");
            if (records.Any(x => x.Id != profileId && x.Status == "Approved" &&
                DatesOverlap(draft.EffectiveFrom, draft.EffectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                throw new InvalidOperationException("The proposed approval overlaps another approved IFRS 18 business-activity profile.");

            var approved = draft with { Status = "Approved", ApprovedBy = approverId, ApprovedAt = DateTime.UtcNow };
            records[index] = approved;
            await SaveBusinessActivityProfiles(companyId, approverId, records,
                "Reporting.IFRS18.BusinessActivityProfile.Approved",
                new { approved.Id, approved.InvestsInAssetsAsMainBusinessActivity, approved.ProvidesFinancingToCustomersAsMainBusinessActivity, approved.EffectiveFrom, approved.EffectiveTo });
            return approved;
        }, ct);
    }

    public async Task<IReadOnlyList<Ifrs18AccountMapping>> GetMappingsAsync(
        Guid companyId, DateTime? asOf = null, CancellationToken ct = default)
    {
        var accounts = await GetProfitAndLossAccounts(companyId, ct);
        var records = await ReadMappings(companyId, ct);
        var date = (asOf ?? DateTime.UtcNow).Date;
        return accounts.OrderBy(a => a.Code).Select(account =>
        {
            var mapping = records.Where(x => x.AccountId == account.Id &&
                    x.EffectiveFrom.Date <= date && (x.EffectiveTo == null || x.EffectiveTo.Value.Date >= date))
                .OrderByDescending(x => x.EffectiveFrom).FirstOrDefault();
            return ToAccountMapping(account, mapping);
        }).ToArray();
    }

    public async Task<IReadOnlyList<Ifrs18PresentationMappingRecord>> CreateDraftsAsync(
        Guid companyId, Guid actorId, IReadOnlyDictionary<Guid, string> mappings,
        DateTime effectiveFrom, DateTime? effectiveTo, string rationale,
        CancellationToken ct = default, Guid? businessActivityProfileId = null)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty || mappings == null ||
            mappings.Count == 0 || mappings.Count > 2000)
            throw new InvalidOperationException("A company, preparer and between 1 and 2,000 account mappings are required.");
        if (mappings.Any(x => x.Key == Guid.Empty || !Ifrs18PresentationCategories.All.Contains(x.Value)))
            throw new InvalidOperationException("Every account must have a valid IFRS 18 presentation category.");
        if (effectiveFrom == default || (effectiveTo.HasValue && effectiveTo.Value.Date < effectiveFrom.Date))
            throw new InvalidOperationException("A valid effective-from date and optional effective-to date are required.");
        if (string.IsNullOrWhiteSpace(rationale) || rationale.Trim().Length < 10 || rationale.Length > 2000)
            throw new InvalidOperationException("Provide an accounting-policy rationale of 10 to 2,000 characters.");

        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ifrs18-mapping:{companyId:N}", token);
            var accounts = await GetProfitAndLossAccounts(companyId, token);
            var validIds = accounts.Select(a => a.Id).ToHashSet();
            if (mappings.Keys.Any(id => !validIds.Contains(id)))
                throw new InvalidOperationException("Mappings may only reference income and expense accounts belonging to the selected company.");

            var records = await ReadMappings(companyId, token);
            if (businessActivityProfileId.HasValue)
            {
                var profile = (await ReadBusinessActivityProfiles(companyId, token))
                    .SingleOrDefault(x => x.Id == businessActivityProfileId.Value && x.Status == "Approved");
                var profileCoversMapping = profile is not null &&
                    profile.EffectiveFrom.Date <= effectiveFrom.Date &&
                    (!profile.EffectiveTo.HasValue ||
                     (effectiveTo.HasValue && profile.EffectiveTo.Value.Date >= effectiveTo.Value.Date));
                if (!profileCoversMapping)
                    throw new InvalidOperationException("A linked main-business-activity profile must be approved and cover the complete mapping effective period.");
            }
            foreach (var item in mappings)
            {
                var overlaps = records.Any(existing => existing.AccountId == item.Key &&
                    existing.Status is "Draft" or "Approved" &&
                    DatesOverlap(effectiveFrom, effectiveTo, existing.EffectiveFrom, existing.EffectiveTo));
                if (overlaps)
                    throw new InvalidOperationException($"An existing draft or approved mapping overlaps the proposed effective period for account {item.Key}.");
            }

            var created = mappings.Select(item => new Ifrs18PresentationMappingRecord(
                Guid.NewGuid(), item.Key, item.Value, effectiveFrom.Date, effectiveTo?.Date,
                rationale.Trim(), "Draft", actorId, DateTime.UtcNow, null, null, businessActivityProfileId)).ToArray();
            records.AddRange(created);
            await SaveMappings(companyId, actorId, records, "Reporting.IFRS18.PresentationMappings.DraftsCreated",
                new { CreatedCount = created.Length, EffectiveFrom = effectiveFrom.Date, EffectiveTo = effectiveTo?.Date, BusinessActivityProfileId = businessActivityProfileId });
            return created;
        }, ct);
    }

    public async Task<Ifrs18PresentationMappingRecord> ApproveDraftAsync(
        Guid companyId, Guid mappingId, Guid approverId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || mappingId == Guid.Empty || approverId == Guid.Empty)
            throw new InvalidOperationException("A company, mapping and approver are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ifrs18-mapping:{companyId:N}", token);
            var records = await ReadMappings(companyId, token);
            var index = records.FindIndex(x => x.Id == mappingId);
            if (index < 0) throw new InvalidOperationException("IFRS 18 mapping draft not found in the selected company.");
            var draft = records[index];
            if (draft.Status != "Draft")
                throw new InvalidOperationException("Only a draft IFRS 18 mapping can be approved.");
            if (draft.PreparedBy == approverId)
                throw new InvalidOperationException("The mapping preparer cannot approve their own classification.");
            if (records.Any(x => x.Id != mappingId && x.AccountId == draft.AccountId && x.Status == "Approved" &&
                DatesOverlap(draft.EffectiveFrom, draft.EffectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                throw new InvalidOperationException("The proposed approval overlaps another approved classification for this account.");

            var approved = draft with { Status = "Approved", ApprovedBy = approverId, ApprovedAt = DateTime.UtcNow };
            records[index] = approved;
            await SaveMappings(companyId, approverId, records, "Reporting.IFRS18.PresentationMapping.Approved",
                new { approved.Id, approved.AccountId, approved.Category, approved.EffectiveFrom, approved.EffectiveTo });
            return approved;
        }, ct);
    }

    public async Task<Ifrs18ProfitOrLossPresentation> GetPresentationAsync(
        Guid companyId, DateTime from, DateTime to, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || from == default || to == default || to.Date < from.Date ||
            (to.Date - from.Date).TotalDays > 3660)
            throw new InvalidOperationException("A valid reporting period of no more than ten years is required.");

        var mappings = await ReadMappings(companyId, ct);
        var profiles = await ReadBusinessActivityProfiles(companyId, ct);
        var start = from.Date;
        var endExclusive = to.Date.AddDays(1);
        var boundaries = new SortedSet<DateTime> { start, endExclusive };
        foreach (var mapping in mappings.Where(x => x.Status == "Approved"))
        {
            if (mapping.EffectiveFrom.Date > start && mapping.EffectiveFrom.Date < endExclusive)
                boundaries.Add(mapping.EffectiveFrom.Date);
            if (mapping.EffectiveTo.HasValue && mapping.EffectiveTo.Value.Date >= start &&
                mapping.EffectiveTo.Value.Date < to.Date)
                boundaries.Add(mapping.EffectiveTo.Value.Date.AddDays(1));
        }
        foreach (var profile in profiles.Where(x => x.Status == "Approved"))
        {
            if (profile.EffectiveFrom.Date > start && profile.EffectiveFrom.Date < endExclusive)
                boundaries.Add(profile.EffectiveFrom.Date);
            if (profile.EffectiveTo.HasValue && profile.EffectiveTo.Value.Date >= start &&
                profile.EffectiveTo.Value.Date < to.Date)
                boundaries.Add(profile.EffectiveTo.Value.Date.AddDays(1));
        }

        var points = boundaries.ToArray();
        var segments = new List<Ifrs18ProfitOrLossPresentation>(Math.Max(1, points.Length - 1));
        for (var index = 0; index < points.Length - 1; index++)
        {
            var segmentFrom = points[index];
            var segmentTo = points[index + 1].AddDays(-1);
            if (segmentFrom > segmentTo) continue;
            segments.Add(await GetPresentationCoreAsync(companyId, segmentFrom, segmentTo,
                segmentFrom, segmentTo, ct));
        }
        if (segments.Count == 0)
            throw new InvalidOperationException("The selected reporting period could not be divided into effective-dated presentation segments.");

        var effectiveProfiles = segments.Where(x => x.BusinessActivityProfile is not null)
            .Select(x => x.BusinessActivityProfile!).DistinctBy(x => x.Id)
            .OrderBy(x => x.EffectiveFrom).ToArray();
        var allSegmentsHaveProfiles = segments.All(x => x.BusinessActivityProfile is not null);
        var oneProfileCoversAllSegments = effectiveProfiles.Length == 1 && allSegmentsHaveProfiles;
        if (segments.Count == 1)
            return segments[0] with
            {
                Segments = segments,
                BusinessActivityProfiles = effectiveProfiles
            };

        var categoryTotals = Ifrs18PresentationCategories.All.ToDictionary(x => x, _ => 0m, StringComparer.Ordinal);
        foreach (var segment in segments)
            foreach (var line in segment.Categories)
                categoryTotals[line.Category] += line.Amount;

        var accountLines = segments.SelectMany(x => x.AccountLines)
            .GroupBy(x => (x.AccountId, x.Category, x.BusinessActivityProfileId))
            .Select(group =>
            {
                var first = group.First();
                return new Ifrs18AccountPresentationLine(first.AccountId, first.AccountCode,
                    first.AccountName, first.Category, group.Sum(x => x.Amount), first.BusinessActivityProfileId);
            })
            .OrderBy(x => x.AccountCode, StringComparer.Ordinal)
            .ThenBy(x => x.Category, StringComparer.Ordinal)
            .ToArray();
        var unmapped = segments.SelectMany(x => x.UnmappedAccounts)
            .GroupBy(x => x.AccountId).Select(x => x.OrderBy(y => y.EffectiveFrom).First())
            .OrderBy(x => x.AccountCode, StringComparer.Ordinal).ToArray();
        var totalAccounts = segments.Max(x => x.TotalProfitAndLossAccounts);
        var complete = segments.All(x => x.MappingComplete);
        decimal Sum(params string[] categories) => categories.Sum(x => categoryTotals[x]);
        var operating = Sum(Ifrs18PresentationCategories.Operating);
        var beforeFinancingAndTax = Sum(Ifrs18PresentationCategories.Operating, Ifrs18PresentationCategories.Investing);
        var beforeTax = Sum(Ifrs18PresentationCategories.Operating, Ifrs18PresentationCategories.Investing, Ifrs18PresentationCategories.Financing);
        var continuing = beforeTax + Sum(Ifrs18PresentationCategories.IncomeTax);
        var discontinued = Sum(Ifrs18PresentationCategories.DiscontinuedOperations);
        var profitOrLoss = continuing + discontinued;
        var fingerprintPayload = JsonSerializer.Serialize(new
        {
            CompanyId = companyId, From = start, To = to.Date,
            Segments = segments.Select(x => new { x.PeriodStart, x.PeriodEnd, x.SourceFingerprint })
        }, JsonOptions);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintPayload))).ToLowerInvariant();
        return new Ifrs18ProfitOrLossPresentation(companyId, start, to.Date, segments[0].Currency,
            categoryTotals.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => new Ifrs18PresentationLine(x.Key, x.Value)).ToArray(),
            accountLines, operating, beforeFinancingAndTax, beforeTax, continuing, discontinued, profitOrLoss,
            totalAccounts, Math.Max(0, totalAccounts - unmapped.Length), unmapped, complete,
            complete
                ? "The reporting period is calculated from posted GL activity using the approved effective-dated classifications applicable to each segment."
                : "Incomplete; one or more effective-dated segments lack approved classifications covering every income and expense account.",
            oneProfileCoversAllSegments ? effectiveProfiles[0] : null,
            effectiveProfiles.Length == 0
                ? "No independently approved main-business-activity profile covers the reporting period; entity-specific IFRS 18 classification judgement must be documented."
                : !allSegmentsHaveProfiles
                    ? "Approved main-business-activity profile coverage is incomplete across the reporting segments; the missing segments require entity assessment evidence."
                    : effectiveProfiles.Length > 1
                        ? "Multiple independently approved main-business-activity profiles apply during this reporting period; each segment uses its effective assessment."
                        : "An independently approved main-business-activity profile covers the reporting period; it is contextual evidence and does not automatically classify accounts.",
            fingerprint)
        {
            Segments = segments,
            BusinessActivityProfiles = effectiveProfiles
        };
    }

    public async Task<Ifrs18ProfitOrLossComparativeBridge> GetComparativeBridgeAsync(
        Guid companyId, DateTime comparativeFrom, DateTime comparativeTo,
        DateTime currentFrom, DateTime currentTo, CancellationToken ct = default)
    {
        var original = await GetPresentationAsync(companyId, comparativeFrom, comparativeTo, ct);
        var profiles = await ReadBusinessActivityProfiles(companyId, ct);
        var currentProfile = profiles.Where(x => x.Status == "Approved" &&
                x.EffectiveFrom.Date <= currentTo.Date &&
                (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= currentTo.Date))
            .OrderByDescending(x => x.EffectiveFrom).FirstOrDefault();

        var comparativeHasMultipleAssessments = original.BusinessActivityProfiles.Count > 1;
        var incompletePriorProfileCoverage = original.BusinessActivityProfiles.Count > 0 && original.BusinessActivityProfile is null;
        var previousProfile = original.BusinessActivityProfile;
        var profilesInCurrentPeriod = profiles.Where(x => x.Status == "Approved" &&
                x.EffectiveFrom.Date <= currentTo.Date &&
                (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= currentFrom.Date))
            .OrderBy(x => x.EffectiveFrom).ToArray();
        var currentPeriodAssessmentOutcomeChanged = profilesInCurrentPeriod
            .Zip(profilesInCurrentPeriod.Skip(1), (before, after) =>
                before.InvestsInAssetsAsMainBusinessActivity != after.InvestsInAssetsAsMainBusinessActivity ||
                before.ProvidesFinancingToCustomersAsMainBusinessActivity != after.ProvidesFinancingToCustomersAsMainBusinessActivity)
            .Any(x => x);
        var assessmentChanged = previousProfile is not null && currentProfile is not null &&
            (currentPeriodAssessmentOutcomeChanged ||
             previousProfile.InvestsInAssetsAsMainBusinessActivity != currentProfile.InvestsInAssetsAsMainBusinessActivity ||
             previousProfile.ProvidesFinancingToCustomersAsMainBusinessActivity != currentProfile.ProvidesFinancingToCustomersAsMainBusinessActivity);
        var incompleteCurrentProfileCoverage = currentProfile is null && profilesInCurrentPeriod.Length > 0;
        var missingPriorAssessment = previousProfile is null && original.BusinessActivityProfiles.Count == 0 && currentProfile is not null;
        var preserveComparativeAsReported = assessmentChanged || comparativeHasMultipleAssessments ||
            incompletePriorProfileCoverage || incompleteCurrentProfileCoverage || missingPriorAssessment;
        var currentMappingFrom = assessmentChanged ? currentProfile!.EffectiveFrom.Date : currentFrom.Date;
        var currentMappingTo = assessmentChanged ? currentProfile!.EffectiveTo?.Date ?? currentTo.Date : currentTo.Date;
        var currentAssessmentAnalysis = await GetPresentationCoreAsync(companyId,
            comparativeFrom, comparativeTo, currentMappingFrom, currentMappingTo, ct);

        Ifrs18BusinessActivityAssessmentChangeDisclosure? changeDisclosure = null;
        if (assessmentChanged)
        {
            var currentAssessment = currentProfile!;
            var priorAssessment = previousProfile!;
            var effectiveFrom = currentAssessment.EffectiveFrom.Date;
            var previousAssessmentEndsImmediatelyBeforeChange =
                priorAssessment.EffectiveTo.HasValue &&
                priorAssessment.EffectiveTo.Value.Date == effectiveFrom.AddDays(-1);
            var previousAssessmentCoversCurrentPeriodStart =
                priorAssessment.EffectiveFrom.Date <= currentFrom.Date;

            Ifrs18ProfitOrLossPresentation? beforeChange = null;
            if (effectiveFrom > currentFrom.Date && previousAssessmentEndsImmediatelyBeforeChange &&
                previousAssessmentCoversCurrentPeriodStart)
            {
                beforeChange = await GetPresentationCoreAsync(companyId,
                    currentFrom, effectiveFrom.AddDays(-1),
                    priorAssessment.EffectiveFrom.Date, priorAssessment.EffectiveTo!.Value.Date, ct);
            }

            var afterStart = effectiveFrom > currentFrom.Date ? effectiveFrom : currentFrom.Date;
            var afterChange = await GetPresentationCoreAsync(companyId,
                afterStart, currentTo,
                currentAssessment.EffectiveFrom.Date, currentAssessment.EffectiveTo?.Date ?? currentTo.Date, ct);

            var originalLines = original.AccountLines.GroupBy(x => x.AccountId)
                .ToDictionary(g => g.Key, g => g.ToArray());
            var analysisLines = currentAssessmentAnalysis.AccountLines.GroupBy(x => x.AccountId)
                .ToDictionary(g => g.Key, g => g.ToArray());
            var changedAccountIds = originalLines.Keys.Union(analysisLines.Keys)
                .Where(accountId =>
                {
                    var beforeCategories = (originalLines.GetValueOrDefault(accountId) ?? Array.Empty<Ifrs18AccountPresentationLine>())
                        .Select(x => x.Category).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal);
                    var afterCategories = (analysisLines.GetValueOrDefault(accountId) ?? Array.Empty<Ifrs18AccountPresentationLine>())
                        .Select(x => x.Category).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal);
                    return !beforeCategories.SequenceEqual(afterCategories, StringComparer.Ordinal);
                }).ToArray();
            var attributedAccountIds = changedAccountIds.Where(accountId =>
                originalLines.GetValueOrDefault(accountId)?.Any(x => x.BusinessActivityProfileId == priorAssessment.Id) == true &&
                analysisLines.GetValueOrDefault(accountId)?.Any(x => x.BusinessActivityProfileId == currentAssessment.Id) == true)
                .ToArray();
            var attributionComplete = changedAccountIds.Length == attributedAccountIds.Length;
            var affectedItems = attributedAccountIds.Select(accountId =>
                {
                    var before = originalLines[accountId].Where(x => x.BusinessActivityProfileId == priorAssessment.Id).ToArray();
                    var after = analysisLines[accountId].Where(x => x.BusinessActivityProfileId == currentAssessment.Id).ToArray();
                    var beforeCategories = before.Select(x => x.Category).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
                    var afterCategories = after.Select(x => x.Category).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
                    var beforeAmount = before.Sum(x => x.Amount);
                    var afterAmount = after.Sum(x => x.Amount);
                    var first = before.First();
                    return new Ifrs18ProfitOrLossComparativeAccountLineAdjustment(
                        accountId, first.AccountCode, first.AccountName,
                        string.Join(" / ", beforeCategories), string.Join(" / ", afterCategories),
                        beforeAmount, afterAmount, afterAmount - beforeAmount);
                })
                .OrderBy(x => x.AccountCode, StringComparer.Ordinal)
                .ToArray();

            var complete = previousAssessmentEndsImmediatelyBeforeChange &&
                (effectiveFrom <= currentFrom.Date || previousAssessmentCoversCurrentPeriodStart) &&
                attributionComplete && original.MappingComplete && currentAssessmentAnalysis.MappingComplete &&
                afterChange.MappingComplete &&
                (effectiveFrom <= currentFrom.Date || beforeChange?.MappingComplete == true);
            changeDisclosure = new Ifrs18BusinessActivityAssessmentChangeDisclosure(
                effectiveFrom, priorAssessment, currentAssessment, affectedItems,
                beforeChange, afterChange, complete,
                complete
                    ? "The main-business-activity assessment changed. The change is applied prospectively from its effective date; the comparative statement remains as originally reported. This disclosure shows current-period amounts before and after the change and prior-period items whose classifications differ under the new assessment."
                    : "The main-business-activity assessment changed, but the paragraph B41 disclosure is incomplete. The previous assessment must run through the day before the change, approved mappings must cover the comparative period and each current-period segment, and every affected account reclassification must be explicitly linked to the previous and current approved activity profiles.");
        }

        var originalCategories = original.Categories.ToDictionary(x => x.Category, x => x.Amount, StringComparer.Ordinal);
        var analysisCategories = currentAssessmentAnalysis.Categories.ToDictionary(x => x.Category, x => x.Amount, StringComparer.Ordinal);
        var adjustments = Ifrs18PresentationCategories.All.OrderBy(x => x, StringComparer.Ordinal)
            .Select(category => new Ifrs18ProfitOrLossComparativeLineAdjustment(category,
                originalCategories.GetValueOrDefault(category), analysisCategories.GetValueOrDefault(category),
                analysisCategories.GetValueOrDefault(category) - originalCategories.GetValueOrDefault(category)))
            .ToArray();
        var originalAccountLines = original.AccountLines.GroupBy(x => x.AccountId)
            .ToDictionary(g => g.Key, g => g.ToArray());
        var analysisAccountLines = currentAssessmentAnalysis.AccountLines.GroupBy(x => x.AccountId)
            .ToDictionary(g => g.Key, g => g.ToArray());
        var accountLineAdjustments = originalAccountLines.Keys.Union(analysisAccountLines.Keys)
            .OrderBy(x => originalAccountLines.GetValueOrDefault(x)?.FirstOrDefault()?.AccountCode ??
                analysisAccountLines.GetValueOrDefault(x)?.FirstOrDefault()?.AccountCode, StringComparer.Ordinal)
            .Select(accountId =>
            {
                var originalLines = originalAccountLines.GetValueOrDefault(accountId) ?? Array.Empty<Ifrs18AccountPresentationLine>();
                var analysisLines = analysisAccountLines.GetValueOrDefault(accountId) ?? Array.Empty<Ifrs18AccountPresentationLine>();
                var originalLine = originalLines.FirstOrDefault();
                var analysisLine = analysisLines.FirstOrDefault();
                var originallyReported = originalLines.Sum(x => x.Amount);
                var analysisAmount = analysisLines.Sum(x => x.Amount);
                var originalCategories = originalLines.Select(x => x.Category).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal);
                var analysisCategories = analysisLines.Select(x => x.Category).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal);
                return new Ifrs18ProfitOrLossComparativeAccountLineAdjustment(
                    accountId, originalLine?.AccountCode ?? analysisLine!.AccountCode,
                    originalLine?.AccountName ?? analysisLine!.AccountName,
                    originalCategories.Any() ? string.Join(" / ", originalCategories) : null,
                    analysisCategories.Any() ? string.Join(" / ", analysisCategories) : null,
                    originallyReported, analysisAmount, analysisAmount - originallyReported);
            }).ToArray();
        var payload = JsonSerializer.Serialize(new
        {
            CompanyId = companyId, comparativeFrom = comparativeFrom.Date, comparativeTo = comparativeTo.Date,
            currentFrom = currentFrom.Date, currentTo = currentTo.Date,
            OriginalSourceFingerprint = original.SourceFingerprint,
            CurrentAssessmentAnalysisFingerprint = currentAssessmentAnalysis.SourceFingerprint,
            ChangeDisclosure = changeDisclosure
        }, JsonOptions);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        var completeBridge = original.MappingComplete && currentAssessmentAnalysis.MappingComplete &&
            !comparativeHasMultipleAssessments && !incompletePriorProfileCoverage &&
            !incompleteCurrentProfileCoverage && !missingPriorAssessment && (changeDisclosure?.Complete ?? true);
        var comparativePresentation = preserveComparativeAsReported ? original : currentAssessmentAnalysis;
        var status = assessmentChanged
            ? changeDisclosure!.Status
            : missingPriorAssessment
                ? "The current period has an approved main-business-activity assessment but the comparative period has no approved assessment. The comparative is preserved as originally reported; do not issue a single-policy reclassification until the prior-period assessment is evidenced."
                : incompleteCurrentProfileCoverage
                    ? "The current reporting period has no approved main-business-activity profile covering its end date. The comparative is preserved as originally reported and the assessment-change disclosure remains incomplete."
                    : comparativeHasMultipleAssessments
                        ? "The comparative period contains multiple approved main-business-activity assessments. Its effective-dated, segmented presentation is preserved as originally reported; a single-policy comparative reclassification is not issued."
                        : incompletePriorProfileCoverage
                        ? "The comparative period has incomplete main-business-activity profile coverage. Its original presentation is preserved; a single-policy comparative reclassification is not issued."
                        : completeBridge
                    ? "Comparative profit-or-loss amounts have been recalculated from the same posted GL population using the current period's approved category mappings."
                    : "Comparative reclassification is incomplete: approved category mappings must cover every income and expense account in both reporting-policy periods.";
        return new Ifrs18ProfitOrLossComparativeBridge(companyId, comparativeFrom.Date, comparativeTo.Date,
            currentFrom.Date, currentTo.Date, original, comparativePresentation, adjustments, accountLineAdjustments,
            fingerprint, DateTime.UtcNow, completeBridge, status)
        {
            CurrentAssessmentComparativeAnalysis = preserveComparativeAsReported ? currentAssessmentAnalysis : null,
            BusinessActivityAssessmentChange = changeDisclosure,
            ComparativeMustRemainAsReported = preserveComparativeAsReported
        };
    }

    private async Task<Ifrs18ProfitOrLossPresentation> GetPresentationCoreAsync(
        Guid companyId, DateTime from, DateTime to, DateTime mappingFrom, DateTime mappingTo,
        CancellationToken ct)
    {
        if (companyId == Guid.Empty || from == default || to == default || to.Date < from.Date ||
            (to.Date - from.Date).TotalDays > 3660 || mappingFrom == default || mappingTo == default ||
            mappingTo.Date < mappingFrom.Date || (mappingTo.Date - mappingFrom.Date).TotalDays > 3660)
            throw new InvalidOperationException("A valid reporting period of no more than ten years is required.");
        var company = await _db.Companies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == companyId, ct)
            ?? throw new InvalidOperationException("Company not found in the selected tenant context.");
        var accounts = await GetProfitAndLossAccounts(companyId, ct);
        var records = await ReadMappings(companyId, ct);
        var applicable = records.Where(x => x.Status == "Approved" &&
            x.EffectiveFrom.Date <= mappingFrom.Date && (x.EffectiveTo == null || x.EffectiveTo.Value.Date >= mappingTo.Date))
            .GroupBy(x => x.AccountId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.EffectiveFrom).First());
        var businessActivityProfile = (await ReadBusinessActivityProfiles(companyId, ct))
            .Where(x => x.Status == "Approved" && x.EffectiveFrom.Date <= mappingFrom.Date &&
                (x.EffectiveTo == null || x.EffectiveTo.Value.Date >= mappingTo.Date))
            .OrderByDescending(x => x.EffectiveFrom).FirstOrDefault();
        var profileMismatchedAccountIds = applicable
            .Where(x => x.Value.BusinessActivityProfileId.HasValue &&
                x.Value.BusinessActivityProfileId != businessActivityProfile?.Id)
            .Select(x => x.Key).ToHashSet();
        var validApplicable = applicable.Where(x => !profileMismatchedAccountIds.Contains(x.Key))
            .ToDictionary(x => x.Key, x => x.Value);
        var start = ReportingDates.StartInclusive(from);
        var end = ReportingDates.EndExclusive(to);
        var ids = accounts.Select(x => x.Id).ToArray();
        var movements = await _db.JournalLines.AsNoTracking()
            .Where(l => ids.Contains(l.GlAccountId) && l.JournalEntry!.CompanyId == companyId &&
                (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
                l.JournalEntry.Source != JournalSource.YearEnd &&
                l.JournalEntry.EntryDate >= start && l.JournalEntry.EntryDate < end)
            .GroupBy(l => l.GlAccountId)
            .Select(g => new { AccountId = g.Key, Debit = g.Sum(x => x.BaseDebit), Credit = g.Sum(x => x.BaseCredit) })
            .ToListAsync(ct);
        var sourceRows = await _db.JournalLines.AsNoTracking()
            .Where(l => ids.Contains(l.GlAccountId) && l.JournalEntry!.CompanyId == companyId &&
                (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
                l.JournalEntry.Source != JournalSource.YearEnd &&
                l.JournalEntry.EntryDate >= start && l.JournalEntry.EntryDate < end)
            .OrderBy(l => l.JournalEntry!.EntryDate).ThenBy(l => l.JournalEntryId).ThenBy(l => l.Id)
            .Select(l => new
            {
                LineId = l.Id, l.JournalEntryId, l.GlAccountId, EntryDate = l.JournalEntry!.EntryDate,
                EntryNo = l.JournalEntry.EntryNo, l.JournalEntry.Source, l.JournalEntry.Status,
                l.JournalEntry.Reference, l.BaseDebit, l.BaseCredit
            }).ToListAsync(ct);
        var movementByAccount = movements.ToDictionary(x => x.AccountId, x => x);
        var accountLines = accounts.Where(x => validApplicable.ContainsKey(x.Id)).OrderBy(x => x.Code)
            .Select(account =>
            {
                movementByAccount.TryGetValue(account.Id, out var movement);
                var debit = movement?.Debit ?? 0m;
                var credit = movement?.Credit ?? 0m;
                var mapping = validApplicable[account.Id];
                return new Ifrs18AccountPresentationLine(account.Id, account.Code, account.Name,
                    mapping.Category, credit - debit, mapping.BusinessActivityProfileId);
            }).ToArray();
        var categoryTotals = Ifrs18PresentationCategories.All.ToDictionary(x => x, _ => 0m);
        foreach (var line in accountLines)
            categoryTotals[line.Category] += line.Amount;

        var unmapped = accounts.Where(x => !validApplicable.ContainsKey(x.Id)).OrderBy(x => x.Code)
            .Select(x => ToAccountMapping(x, records.Where(m => m.AccountId == x.Id)
                .OrderByDescending(m => m.EffectiveFrom).FirstOrDefault())).ToArray();
        decimal Sum(params string[] categories) => categories.Sum(x => categoryTotals[x]);
        var operating = Sum(Ifrs18PresentationCategories.Operating);
        var beforeFinancingAndTax = Sum(Ifrs18PresentationCategories.Operating, Ifrs18PresentationCategories.Investing);
        var beforeTax = Sum(Ifrs18PresentationCategories.Operating, Ifrs18PresentationCategories.Investing, Ifrs18PresentationCategories.Financing);
        var continuing = beforeTax + Sum(Ifrs18PresentationCategories.IncomeTax);
        var discontinued = Sum(Ifrs18PresentationCategories.DiscontinuedOperations);
        var profitOrLoss = continuing + discontinued;
        var complete = unmapped.Length == 0;
        var fingerprintPayload = JsonSerializer.Serialize(new
        {
            CompanyId = companyId, from = from.Date, to = to.Date,
            mappingFrom = mappingFrom.Date, mappingTo = mappingTo.Date,
            ApprovedMappings = applicable.Values.OrderBy(x => x.AccountId),
            BusinessActivityProfile = businessActivityProfile,
            PostedLedgerLines = sourceRows
        }, JsonOptions);
        var sourceFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintPayload))).ToLowerInvariant();
        return new Ifrs18ProfitOrLossPresentation(companyId, from.Date, to.Date, company.FunctionalCurrency,
            categoryTotals.OrderBy(x => x.Key).Select(x => new Ifrs18PresentationLine(x.Key, x.Value)).ToArray(),
            accountLines, operating, beforeFinancingAndTax, beforeTax, continuing, discontinued, profitOrLoss,
            accounts.Count, accounts.Count - unmapped.Length, unmapped, complete,
            complete
                ? "Approved mappings cover the reporting period; accounting-policy and framework validation still required."
                : profileMismatchedAccountIds.Count > 0
                    ? "Incomplete; one or more approved account mappings reference a business-activity profile that does not cover the effective-dated segment."
                    : "Incomplete; approved classifications must cover the entire reporting period for every income and expense account.",
            businessActivityProfile,
            businessActivityProfile == null
                ? "No independently approved main-business-activity profile covers the entire reporting period; entity-specific IFRS 18 classification judgement must be documented."
                : "An independently approved main-business-activity profile covers the entire reporting period; it is contextual evidence and does not automatically classify accounts.",
            sourceFingerprint);
    }

    private async Task<List<Ias7CashFlowPolicyRecord>> ReadIas7CashFlowPolicies(Guid companyId, CancellationToken ct)
    {
        // Group reporting reads each member's independently approved policy while
        // retaining the explicit company predicate and the caller's RLS scope.
        var settings = _db.AllowCrossTenant
            ? _db.CompanySettings.IgnoreQueryFilters()
            : _db.CompanySettings.AsQueryable();
        var setting = await settings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == Ias7CashFlowPolicySettingsKey, ct);
        if (setting == null) return new List<Ias7CashFlowPolicyRecord>();
        return JsonSerializer.Deserialize<List<Ias7CashFlowPolicyRecord>>(setting.Value, JsonOptions)
            ?? throw new InvalidOperationException("Stored IAS 7 cash-flow policy register is invalid.");
    }

    private async Task SaveIas7CashFlowPolicies(Guid companyId, Guid actorId,
        IReadOnlyList<Ias7CashFlowPolicyRecord> records, string eventName, object details)
    {
        var setting = await _db.CompanySettings.FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == Ias7CashFlowPolicySettingsKey);
        var json = JsonSerializer.Serialize(records, JsonOptions);
        if (setting == null) _db.CompanySettings.Add(new CompanySetting {
            CompanyId = companyId, Key = Ias7CashFlowPolicySettingsKey, Value = json });
        else setting.Value = json;
        _audit.Record(companyId, actorId, eventName, "Reporting", nameof(CompanySetting), Guid.Empty, null, details);
        await _db.SaveChangesAsync();
    }

    private static string NormalizeIas7PolicyCategory(string? value, params string[] allowed)
    {
        var normalized = value?.Trim();
        var match = allowed.FirstOrDefault(candidate => string.Equals(candidate, normalized, StringComparison.OrdinalIgnoreCase));
        return match ?? throw new InvalidOperationException($"IAS 7 cash-flow category must be one of: {string.Join(", ", allowed)}.");
    }

    private async Task<List<Ifrs18BusinessActivityProfileRecord>> ReadBusinessActivityProfiles(
        Guid companyId, CancellationToken ct)
    {
        var setting = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == BusinessActivitySettingsKey, ct);
        if (setting == null) return new List<Ifrs18BusinessActivityProfileRecord>();
        return JsonSerializer.Deserialize<List<Ifrs18BusinessActivityProfileRecord>>(setting.Value, JsonOptions)
            ?? throw new InvalidOperationException("Stored IFRS 18 business-activity register is invalid.");
    }

    private async Task SaveBusinessActivityProfiles(Guid companyId, Guid actorId,
        IReadOnlyList<Ifrs18BusinessActivityProfileRecord> records, string eventName, object details)
    {
        var setting = await _db.CompanySettings.FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == BusinessActivitySettingsKey);
        var json = JsonSerializer.Serialize(records, JsonOptions);
        if (setting == null)
            _db.CompanySettings.Add(new CompanySetting { CompanyId = companyId, Key = BusinessActivitySettingsKey, Value = json });
        else setting.Value = json;
        _audit.Record(companyId, actorId, eventName, "Reporting", nameof(CompanySetting), Guid.Empty, null, details);
        await _db.SaveChangesAsync();
    }

    private static string? NormalizeCashFlowPolicyCategory(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void ValidateBusinessActivityEvidence(
        string rationale, IReadOnlyList<string>? evidenceReferences, bool affirmative, string activityName)
    {
        if (string.IsNullOrWhiteSpace(rationale) || rationale.Trim().Length < 10 || rationale.Length > 2000)
            throw new InvalidOperationException($"Provide a {activityName} business-activity rationale of 10 to 2,000 characters.");
        var evidence = NormalizeEvidence(evidenceReferences);
        if (affirmative && evidence.Count == 0)
            throw new InvalidOperationException($"At least one evidence reference is required when declaring {activityName} as a main business activity.");
        if (evidence.Count > 20 || evidence.Any(x => x.Length > 250))
            throw new InvalidOperationException("Provide no more than 20 evidence references, each no longer than 250 characters.");
    }

    private static IReadOnlyList<string> NormalizeEvidence(IReadOnlyList<string>? references) =>
        (references ?? Array.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToArray();

    private async Task<List<GlAccount>> GetProfitAndLossAccounts(Guid companyId, CancellationToken ct) =>
        await _db.GlAccounts.AsNoTracking().Where(a => a.CompanyId == companyId &&
            (a.Type == GlAccountType.Income || a.Type == GlAccountType.Expense)).ToListAsync(ct);

    private async Task<List<Ifrs18PresentationMappingRecord>> ReadMappings(Guid companyId, CancellationToken ct)
    {
        var setting = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == SettingsKey, ct);
        if (setting != null)
            return JsonSerializer.Deserialize<List<Ifrs18PresentationMappingRecord>>(setting.Value, JsonOptions)
                ?? throw new InvalidOperationException("Stored IFRS 18 mapping register is invalid.");

        // Legacy unapproved values are retained as review-required records, never used by statements.
        var legacy = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == LegacySettingsKey, ct);
        if (legacy == null) return new List<Ifrs18PresentationMappingRecord>();
        using var document = JsonDocument.Parse(legacy.Value);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return new List<Ifrs18PresentationMappingRecord>();
        return document.RootElement.EnumerateObject().Select(property =>
        {
            if (!Guid.TryParse(property.Name, out var accountId) || !Ifrs18PresentationCategories.All.Contains(property.Value.GetString() ?? ""))
                return null;
            return new Ifrs18PresentationMappingRecord(Guid.Empty, accountId, property.Value.GetString()!,
                DateTime.MinValue, null, "Legacy mapping retained for review; re-submit with rationale and independent approval.",
                "ReviewRequired", Guid.Empty, DateTime.MinValue, null, null);
        }).Where(x => x != null).Cast<Ifrs18PresentationMappingRecord>().ToList();
    }

    private async Task SaveMappings(Guid companyId, Guid actorId,
        IReadOnlyList<Ifrs18PresentationMappingRecord> records, string eventName, object details)
    {
        var setting = await _db.CompanySettings.FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == SettingsKey);
        var json = JsonSerializer.Serialize(records, JsonOptions);
        if (setting == null)
            _db.CompanySettings.Add(new CompanySetting { CompanyId = companyId, Key = SettingsKey, Value = json });
        else setting.Value = json;
        _audit.Record(companyId, actorId, eventName, "Reporting", nameof(CompanySetting), Guid.Empty, null, details);
        await _db.SaveChangesAsync();
    }

    private static Ifrs18AccountMapping ToAccountMapping(GlAccount account, Ifrs18PresentationMappingRecord? mapping) =>
        new(account.Id, account.Code, account.Name, account.Type.ToString(),
            mapping?.Id == Guid.Empty ? null : mapping?.Id, mapping?.Category,
            mapping?.EffectiveFrom == DateTime.MinValue ? null : mapping?.EffectiveFrom,
            mapping?.EffectiveTo, mapping?.Rationale, mapping?.Status,
            mapping?.PreparedBy == Guid.Empty ? null : mapping?.PreparedBy,
            mapping?.ApprovedBy, mapping?.ApprovedAt, mapping?.BusinessActivityProfileId);

    private static bool DatesOverlap(DateTime aStart, DateTime? aEnd, DateTime bStart, DateTime? bEnd) =>
        (!aEnd.HasValue || bStart.Date <= aEnd.Value.Date) &&
        (!bEnd.HasValue || aStart.Date <= bEnd.Value.Date);
}
