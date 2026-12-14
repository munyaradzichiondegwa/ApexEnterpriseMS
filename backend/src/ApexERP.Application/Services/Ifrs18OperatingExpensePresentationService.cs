using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public static class Ifrs18ExpensePresentationBasis
{
    public const string Nature = "Nature";
    public const string Function = "Function";
    public const string Mixed = "Mixed";
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
        { Nature, Function, Mixed };
}

public static class Ifrs18ExpenseNatureCategories
{
    public const string EmployeeBenefits = "EmployeeBenefits";
    public const string DepreciationAmortisation = "DepreciationAmortisation";
    public const string Impairment = "Impairment";
    public const string InventoryWriteDown = "InventoryWriteDown";
    public const string Other = "Other";
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
        { EmployeeBenefits, DepreciationAmortisation, Impairment, InventoryWriteDown, Other };
}

public sealed record Ifrs18ExpenseAllocation(string NatureCategory, string? FunctionLine);
public sealed record Ifrs18OperatingExpensePolicyRecord(
    Guid Id, string Basis, DateTime EffectiveFrom, DateTime? EffectiveTo, string Rationale,
    string Status, Guid PreparedBy, DateTime PreparedAt, Guid? ApprovedBy, DateTime? ApprovedAt);
public sealed record Ifrs18OperatingExpenseMappingRecord(
    Guid Id, Guid AccountId, string Basis, string NatureCategory, string? FunctionLine,
    DateTime EffectiveFrom, DateTime? EffectiveTo, string Rationale, string Status,
    Guid PreparedBy, DateTime PreparedAt, Guid? ApprovedBy, DateTime? ApprovedAt);
public sealed record Ifrs18ExpensePresentationLine(string Line, decimal Amount);
public sealed record Ifrs18NatureDisclosure(string Nature, decimal Amount);
public sealed record Ifrs18NatureFunctionReconciliation(string Nature, string PresentationLine, decimal Amount);
public sealed record Ifrs18ExpenseComparativeLineAdjustment(string Line, decimal OriginallyReported, decimal Restated, decimal Movement);
public sealed record Ifrs18ExpenseDisclosureSnapshot(
    Guid SnapshotId, Guid CompanyId, Guid CreatedBy, DateTime CreatedAtUtc,
    Ifrs18ExpenseComparativeBridge ComparativeBridge,
    Ifrs18ProfitOrLossComparativeBridge ProfitOrLossComparativeBridge,
    string SnapshotHash);
public sealed record Ifrs18ExpenseComparativeBridge(
    Guid CompanyId, DateTime ComparativePeriodStart, DateTime ComparativePeriodEnd,
    DateTime CurrentPeriodStart, DateTime CurrentPeriodEnd,
    Ifrs18OperatingExpensePresentation OriginallyReported,
    Ifrs18OperatingExpensePresentation RestatedUnderCurrentPolicy,
    IReadOnlyList<Ifrs18ExpenseComparativeLineAdjustment> LineAdjustments,
    string SourceFingerprint, DateTime GeneratedAtUtc, bool Complete, string Status)
{
    public bool BusinessActivityAssessmentChanged { get; init; }
    public Ifrs18OperatingExpensePresentation? CurrentAssessmentComparativeAnalysis { get; init; }
}
public sealed record Ifrs18OperatingExpensePresentation(
    Guid CompanyId, DateTime PeriodStart, DateTime PeriodEnd, string Currency, string Basis,
    decimal OperatingExpenseTotal, IReadOnlyList<Ifrs18ExpensePresentationLine> PresentationLines,
    IReadOnlyList<Ifrs18NatureDisclosure> NatureDisclosures,
    IReadOnlyList<Ifrs18NatureFunctionReconciliation> NatureFunctionReconciliation,
    IReadOnlyList<string> UnmappedAccounts, decimal PresentationDifference,
    decimal NatureDisclosureDifference, bool MappingComplete, bool Reconciled, string Status,
    string SourceFingerprint);

/// <summary>
/// Effective-dated, company-scoped operating-expense presentation allocations. The existing
/// IFRS 18 five-category register remains the primary category authority. This register only
/// allocates expenses already approved as Operating, and never infers classifications.
/// </summary>
public sealed class Ifrs18OperatingExpensePresentationService
{
    private const string SettingsKey = "reporting.ifrs18.operating-expense-presentation.v1";
    private const string PolicySettingsKey = "reporting.ifrs18.operating-expense-policy.v1";
    private const string SnapshotSettingsPrefix = "reporting.ifrs18.expense-disclosure-snapshot.v1.";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;
    private readonly Ifrs18PresentationService _classification;

    public Ifrs18OperatingExpensePresentationService(
        ApexErpDbContext db, AuditService audit, Ifrs18PresentationService classification)
    { _db = db; _audit = audit; _classification = classification; }

    public async Task<IReadOnlyList<Ifrs18OperatingExpensePolicyRecord>> GetPoliciesAsync(
        Guid companyId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new InvalidOperationException("A company is required.");
        return await ReadPolicies(companyId, ct);
    }

    public async Task<Ifrs18OperatingExpensePolicyRecord> CreatePolicyDraftAsync(
        Guid companyId, Guid actorId, string basis, DateTime effectiveFrom,
        DateTime? effectiveTo, string rationale, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty ||
            !Ifrs18ExpensePresentationBasis.All.Contains(basis))
            throw new InvalidOperationException("A company, preparer and valid Nature, Function or Mixed policy basis are required.");
        if (effectiveFrom == default || (effectiveTo.HasValue && effectiveTo.Value.Date < effectiveFrom.Date))
            throw new InvalidOperationException("A valid policy effective period is required.");
        if (string.IsNullOrWhiteSpace(rationale) || rationale.Trim().Length < 20 || rationale.Length > 2000)
            throw new InvalidOperationException("Provide a documented policy rationale of 20 to 2,000 characters.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ifrs18-expense-presentation:{companyId:N}", token);
            if (!await _db.Companies.AnyAsync(x => x.Id == companyId, token))
                throw new InvalidOperationException("Company not found in the selected tenant context.");
            var records = await ReadPolicies(companyId, token);
            if (records.Any(x => x.Status is "Draft" or "Approved" &&
                DatesOverlap(effectiveFrom, effectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                throw new InvalidOperationException("An existing IFRS 18 operating-expense policy draft or approved policy overlaps the proposed effective period.");
            var created = new Ifrs18OperatingExpensePolicyRecord(Guid.NewGuid(), basis,
                effectiveFrom.Date, effectiveTo?.Date, rationale.Trim(), "Draft", actorId,
                DateTime.UtcNow, null, null);
            records.Add(created);
            await SavePolicies(companyId, actorId, records,
                "Reporting.IFRS18.OperatingExpensePolicy.DraftCreated",
                new { created.Id, created.Basis, created.EffectiveFrom, created.EffectiveTo });
            return created;
        }, ct);
    }

    public async Task<Ifrs18OperatingExpensePolicyRecord> ApprovePolicyDraftAsync(
        Guid companyId, Guid policyId, Guid approverId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || policyId == Guid.Empty || approverId == Guid.Empty)
            throw new InvalidOperationException("A company, policy and approver are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ifrs18-expense-presentation:{companyId:N}", token);
            var records = await ReadPolicies(companyId, token);
            var index = records.FindIndex(x => x.Id == policyId);
            if (index < 0) throw new InvalidOperationException("Operating-expense policy draft not found in the selected company.");
            var draft = records[index];
            if (draft.Status != "Draft")
                throw new InvalidOperationException("Only a draft operating-expense policy can be approved.");
            if (draft.PreparedBy == approverId)
                throw new InvalidOperationException("The policy preparer cannot approve their own policy.");
            if (records.Any(x => x.Id != policyId && x.Status == "Approved" &&
                DatesOverlap(draft.EffectiveFrom, draft.EffectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                throw new InvalidOperationException("The proposed policy approval overlaps another approved operating-expense policy.");
            var approved = draft with { Status = "Approved", ApprovedBy = approverId, ApprovedAt = DateTime.UtcNow };
            records[index] = approved;
            await SavePolicies(companyId, approverId, records,
                "Reporting.IFRS18.OperatingExpensePolicy.Approved",
                new { approved.Id, approved.Basis, approved.EffectiveFrom, approved.EffectiveTo });
            return approved;
        }, ct);
    }

    public async Task<IReadOnlyList<Ifrs18OperatingExpenseMappingRecord>> GetMappingsAsync(
        Guid companyId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new InvalidOperationException("A company is required.");
        return await ReadMappings(companyId, ct);
    }

    public async Task<IReadOnlyList<Ifrs18OperatingExpenseMappingRecord>> CreateDraftsAsync(
        Guid companyId, Guid actorId, string basis,
        IReadOnlyDictionary<Guid, Ifrs18ExpenseAllocation> allocations,
        DateTime effectiveFrom, DateTime? effectiveTo, string rationale,
        CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty || !Ifrs18ExpensePresentationBasis.All.Contains(basis))
            throw new InvalidOperationException("A company, preparer and valid Nature, Function or Mixed presentation basis are required.");
        if (allocations == null || allocations.Count == 0 || allocations.Count > 2000 ||
            allocations.Any(x => x.Key == Guid.Empty || x.Value == null ||
                !Ifrs18ExpenseNatureCategories.All.Contains(x.Value.NatureCategory) ||
                (x.Value.FunctionLine != null && (string.IsNullOrWhiteSpace(x.Value.FunctionLine) ||
                    x.Value.FunctionLine.Trim().Length > 120))))
            throw new InvalidOperationException("Provide valid nature classifications and optional function lines for 1 to 2,000 expense accounts.");
        if (basis == Ifrs18ExpensePresentationBasis.Function &&
            allocations.Values.Any(x => string.IsNullOrWhiteSpace(x.FunctionLine)))
            throw new InvalidOperationException("Function presentation requires a function line for every allocated operating-expense account.");
        if (effectiveFrom == default || (effectiveTo.HasValue && effectiveTo.Value.Date < effectiveFrom.Date))
            throw new InvalidOperationException("A valid effective period is required.");
        if (string.IsNullOrWhiteSpace(rationale) || rationale.Trim().Length < 10 || rationale.Length > 2000)
            throw new InvalidOperationException("Provide an accounting-policy rationale of 10 to 2,000 characters.");

        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ifrs18-expense-presentation:{companyId:N}", token);
            if (!await _db.Companies.AnyAsync(x => x.Id == companyId, token))
                throw new InvalidOperationException("Company not found in the selected tenant context.");

            var accounts = await _db.GlAccounts.AsNoTracking().Where(x =>
                x.CompanyId == companyId && x.Type == GlAccountType.Expense).ToListAsync(token);
            var accountById = accounts.ToDictionary(x => x.Id);
            if (allocations.Keys.Any(id => !accountById.ContainsKey(id)))
                throw new InvalidOperationException("Expense allocations may only reference expense accounts belonging to the selected company.");

            var policies = await ReadPolicies(companyId, token);
            var coveringPolicy = policies.SingleOrDefault(x => x.Status == "Approved" && x.Basis == basis &&
                x.EffectiveFrom.Date <= effectiveFrom.Date &&
                (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= (effectiveTo ?? effectiveFrom).Date));
            if (coveringPolicy == null || (!effectiveTo.HasValue && coveringPolicy.EffectiveTo.HasValue))
                throw new InvalidOperationException("An independently approved company operating-expense policy with the same basis must cover the entire allocation period; open-ended allocations require an open-ended policy.");
            var primary = await _classification.GetMappingsAsync(companyId, effectiveFrom, token);
            foreach (var id in allocations.Keys)
            {
                var classification = primary.SingleOrDefault(x => x.AccountId == id);
                if (classification?.Category != Ifrs18PresentationCategories.Operating ||
                    classification.MappingStatus != "Approved" || !classification.EffectiveFrom.HasValue ||
                    classification.EffectiveFrom.Value.Date > effectiveFrom.Date ||
                    (classification.EffectiveTo.HasValue && classification.EffectiveTo.Value.Date < (effectiveTo ?? effectiveFrom).Date))
                    throw new InvalidOperationException($"Expense account {accountById[id].Code} must have an independently approved Operating category mapping covering the entire proposed period before nature/function allocation.");
            }

            var records = await ReadMappings(companyId, token);
            if (effectiveTo == null && allocations.Keys.Any(id =>
                primary.Single(x => x.AccountId == id).EffectiveTo.HasValue))
                throw new InvalidOperationException("An open-ended expense allocation requires an open-ended approved primary Operating classification.");
            if (records.Any(x => x.Status is "Draft" or "Approved" && x.Basis != basis &&
                DatesOverlap(effectiveFrom, effectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                throw new InvalidOperationException("A company cannot use different operating-expense presentation bases over overlapping effective periods.");
            foreach (var id in allocations.Keys)
                if (records.Any(x => x.AccountId == id && x.Status is "Draft" or "Approved" &&
                    DatesOverlap(effectiveFrom, effectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                    throw new InvalidOperationException($"An existing expense presentation draft or approved mapping overlaps account {id}.");

            var created = allocations.Select(x => new Ifrs18OperatingExpenseMappingRecord(
                Guid.NewGuid(), x.Key, basis, x.Value.NatureCategory, NormalizeFunction(x.Value.FunctionLine),
                effectiveFrom.Date, effectiveTo?.Date, rationale.Trim(), "Draft", actorId, DateTime.UtcNow, null, null)).ToArray();
            records.AddRange(created);
            await Save(companyId, actorId, records, "Reporting.IFRS18.OperatingExpenseMappings.DraftsCreated",
                new { Basis = basis, CreatedCount = created.Length, EffectiveFrom = effectiveFrom.Date, EffectiveTo = effectiveTo?.Date });
            return created;
        }, ct);
    }

    public async Task<Ifrs18OperatingExpenseMappingRecord> ApproveDraftAsync(
        Guid companyId, Guid mappingId, Guid approverId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || mappingId == Guid.Empty || approverId == Guid.Empty)
            throw new InvalidOperationException("A company, mapping and approver are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ifrs18-expense-presentation:{companyId:N}", token);
            var records = await ReadMappings(companyId, token);
            var index = records.FindIndex(x => x.Id == mappingId);
            if (index < 0) throw new InvalidOperationException("Operating-expense presentation draft not found in the selected company.");
            var draft = records[index];
            if (draft.Status != "Draft") throw new InvalidOperationException("Only a draft operating-expense presentation mapping can be approved.");
            if (draft.PreparedBy == approverId) throw new InvalidOperationException("The preparer cannot approve their own expense presentation mapping.");
            if (records.Any(x => x.Id != mappingId && x.AccountId == draft.AccountId && x.Status == "Approved" &&
                DatesOverlap(draft.EffectiveFrom, draft.EffectiveTo, x.EffectiveFrom, x.EffectiveTo)))
                throw new InvalidOperationException("The proposed approval overlaps another approved expense presentation mapping.");
            var approved = draft with { Status = "Approved", ApprovedBy = approverId, ApprovedAt = DateTime.UtcNow };
            records[index] = approved;
            await Save(companyId, approverId, records, "Reporting.IFRS18.OperatingExpenseMapping.Approved",
                new { approved.Id, approved.AccountId, approved.Basis, approved.NatureCategory, approved.FunctionLine,
                    approved.EffectiveFrom, approved.EffectiveTo });
            return approved;
        }, ct);
    }

    public Task<Ifrs18OperatingExpensePresentation> GetPresentationAsync(
        Guid companyId, DateTime from, DateTime to, CancellationToken ct = default) =>
        GetPresentationCoreAsync(companyId, from, to, from, to, ct);

    public async Task<Ifrs18ExpenseComparativeBridge> GetComparativeBridgeAsync(
        Guid companyId, DateTime comparativeFrom, DateTime comparativeTo,
        DateTime currentFrom, DateTime currentTo, CancellationToken ct = default)
    {
        var profitOrLossBridge = await _classification.GetComparativeBridgeAsync(
            companyId, comparativeFrom, comparativeTo, currentFrom, currentTo, ct);
        var original = await GetPresentationAsync(companyId, comparativeFrom, comparativeTo, ct);
        var currentAssessmentAnalysis = await GetPresentationCoreAsync(companyId, comparativeFrom, comparativeTo,
            currentFrom, currentTo, ct);
        var assessmentChanged = profitOrLossBridge.BusinessActivityAssessmentChange is not null;

        var originalLines = original.PresentationLines.ToDictionary(x => x.Line, x => x.Amount, StringComparer.Ordinal);
        var analysisLines = currentAssessmentAnalysis.PresentationLines.ToDictionary(x => x.Line, x => x.Amount, StringComparer.Ordinal);
        var adjustments = originalLines.Keys.Union(analysisLines.Keys, StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(line => new Ifrs18ExpenseComparativeLineAdjustment(line,
                originalLines.GetValueOrDefault(line), analysisLines.GetValueOrDefault(line),
                analysisLines.GetValueOrDefault(line) - originalLines.GetValueOrDefault(line)))
            .ToArray();
        var fingerprintPayload = JsonSerializer.Serialize(new
        {
            CompanyId = companyId, comparativeFrom = comparativeFrom.Date, comparativeTo = comparativeTo.Date,
            currentFrom = currentFrom.Date, currentTo = currentTo.Date,
            OriginalSourceFingerprint = original.SourceFingerprint,
            CurrentAssessmentAnalysisFingerprint = currentAssessmentAnalysis.SourceFingerprint,
            BusinessActivityAssessmentChanged = assessmentChanged,
            ProfitOrLossBridgeFingerprint = profitOrLossBridge.SourceFingerprint
        }, JsonOptions);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintPayload))).ToLowerInvariant();
        var complete = original.MappingComplete && original.Reconciled &&
            currentAssessmentAnalysis.MappingComplete && currentAssessmentAnalysis.Reconciled &&
            profitOrLossBridge.Complete;
        var comparativePresentation = assessmentChanged ? original : currentAssessmentAnalysis;
        var status = assessmentChanged
            ? complete
                ? "The main-business-activity assessment changed. The comparative operating-expense presentation remains as originally reported under IFRS 18 paragraph B41. The current-assessment comparison is disclosure analysis only, not a retrospective restatement."
                : "The main-business-activity assessment changed, but the comparative operating-expense disclosure analysis is incomplete. The original comparative presentation is preserved and must not be restated."
            : complete
                ? "Comparative amounts have been recalculated from the same posted GL population using the independently approved policy and allocations effective in the current period. The original presentation is retained alongside the restated comparative."
                : "Comparative reclassification is incomplete: both the originally reported period and the current-period policy/allocation set must be complete and reconciled.";
        return new Ifrs18ExpenseComparativeBridge(companyId, comparativeFrom.Date, comparativeTo.Date,
            currentFrom.Date, currentTo.Date, original, comparativePresentation, adjustments, fingerprint,
            DateTime.UtcNow, complete, status)
        {
            BusinessActivityAssessmentChanged = assessmentChanged,
            CurrentAssessmentComparativeAnalysis = assessmentChanged ? currentAssessmentAnalysis : null
        };
    }

    public async Task<Ifrs18ExpenseDisclosureSnapshot> CreateComparativeDisclosureSnapshotAsync(
        Guid companyId, Guid actorId, DateTime comparativeFrom, DateTime comparativeTo,
        DateTime currentFrom, DateTime currentTo, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty)
            throw new InvalidOperationException("A company and authenticated preparer are required to seal a disclosure snapshot.");
        var bridge = await GetComparativeBridgeAsync(companyId, comparativeFrom, comparativeTo,
            currentFrom, currentTo, ct);
        var profitOrLossBridge = await _classification.GetComparativeBridgeAsync(
            companyId, comparativeFrom, comparativeTo, currentFrom, currentTo, ct);
        var expenseAssessmentAnalysisReconciled = !bridge.BusinessActivityAssessmentChanged ||
            (bridge.CurrentAssessmentComparativeAnalysis is { } expenseAnalysis && expenseAnalysis.Reconciled);
        var businessActivityChange = profitOrLossBridge.BusinessActivityAssessmentChange;
        var businessActivityChangeReconciled = businessActivityChange is null ||
            (profitOrLossBridge.CurrentAssessmentComparativeAnalysis is { } currentAssessmentAnalysis &&
             IsProfitOrLossReconciled(currentAssessmentAnalysis) &&
             IsProfitOrLossReconciled(businessActivityChange.CurrentPeriodAfterChange) &&
             (businessActivityChange.CurrentPeriodBeforeChange is null ||
              IsProfitOrLossReconciled(businessActivityChange.CurrentPeriodBeforeChange)));
        if (!bridge.Complete || !bridge.OriginallyReported.Reconciled ||
            !bridge.RestatedUnderCurrentPolicy.Reconciled || !expenseAssessmentAnalysisReconciled ||
            !profitOrLossBridge.Complete ||
            !IsProfitOrLossReconciled(profitOrLossBridge.OriginallyReported) ||
            !IsProfitOrLossReconciled(profitOrLossBridge.RestatedUnderCurrentPolicy) ||
            !businessActivityChangeReconciled)
            throw new InvalidOperationException("An incomplete or unreconciled IFRS 18 comparative or prospective business-activity change disclosure cannot be sealed as a disclosure snapshot.");
        var snapshot = new Ifrs18ExpenseDisclosureSnapshot(Guid.NewGuid(), companyId, actorId,
            DateTime.UtcNow, bridge, profitOrLossBridge, string.Empty);
        var payload = SnapshotPayload(snapshot);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        snapshot = snapshot with { SnapshotHash = hash };
        var key = SnapshotSettingsPrefix + hash;
        var existing = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == key, ct);
        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        if (existing != null)
        {
            if (!string.Equals(existing.Value, json, StringComparison.Ordinal))
                throw new InvalidOperationException("An immutable IFRS 18 snapshot key already exists with different content.");
            return snapshot;
        }
        _db.CompanySettings.Add(new CompanySetting { CompanyId = companyId, Key = key, Value = json });
        _audit.Record(companyId, actorId, "IFRS18_EXPENSE_DISCLOSURE_SNAPSHOT_SEALED",
            "Reporting", nameof(CompanySetting), snapshot.SnapshotId, null,
            new { snapshot.SnapshotHash, snapshot.ComparativeBridge.ComparativePeriodStart,
                snapshot.ComparativeBridge.ComparativePeriodEnd, snapshot.ComparativeBridge.CurrentPeriodStart,
                snapshot.ComparativeBridge.CurrentPeriodEnd });
        await _db.SaveChangesAsync(ct);
        return snapshot;
    }

    public async Task<IReadOnlyList<Ifrs18ExpenseDisclosureSnapshot>> GetComparativeDisclosureSnapshotsAsync(
        Guid companyId, int take = 25, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new InvalidOperationException("A company is required.");
        take = Math.Clamp(take, 1, 100);
        var settings = await _db.CompanySettings.AsNoTracking().Where(x =>
            x.CompanyId == companyId && x.Key.StartsWith(SnapshotSettingsPrefix))
            .OrderByDescending(x => x.CreatedAt).Take(take).ToListAsync(ct);
        var snapshots = new List<Ifrs18ExpenseDisclosureSnapshot>(settings.Count);
        foreach (var setting in settings)
        {
            var snapshot = JsonSerializer.Deserialize<Ifrs18ExpenseDisclosureSnapshot>(setting.Value, JsonOptions)
                ?? throw new InvalidOperationException("A stored IFRS 18 disclosure snapshot is invalid.");
            var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SnapshotPayload(snapshot))))
                .ToLowerInvariant();
            if (snapshot.CompanyId != companyId ||
                !string.Equals(expected, snapshot.SnapshotHash, StringComparison.Ordinal) ||
                !string.Equals(setting.Key, SnapshotSettingsPrefix + snapshot.SnapshotHash, StringComparison.Ordinal))
                throw new InvalidOperationException("A stored IFRS 18 disclosure snapshot failed its integrity or company-scope check.");
            snapshots.Add(snapshot);
        }
        return snapshots;
    }

    public async Task<Ifrs18ExpenseDisclosureSnapshot?> GetComparativeDisclosureSnapshotAsync(
        Guid companyId, string snapshotHash, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || string.IsNullOrWhiteSpace(snapshotHash) || snapshotHash.Length != 64 ||
            snapshotHash.Any(x => !Uri.IsHexDigit(x)))
            throw new InvalidOperationException("A valid company and SHA-256 snapshot hash are required.");
        var setting = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == SnapshotSettingsPrefix + snapshotHash.ToLowerInvariant(), ct);
        if (setting == null) return null;
        var snapshot = JsonSerializer.Deserialize<Ifrs18ExpenseDisclosureSnapshot>(setting.Value, JsonOptions)
            ?? throw new InvalidOperationException("The stored IFRS 18 disclosure snapshot is invalid.");
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SnapshotPayload(snapshot))))
            .ToLowerInvariant();
        if (!string.Equals(expected, snapshot.SnapshotHash, StringComparison.Ordinal) ||
            !string.Equals(snapshot.SnapshotHash, snapshotHash, StringComparison.OrdinalIgnoreCase) ||
            snapshot.CompanyId != companyId)
            throw new InvalidOperationException("The stored IFRS 18 disclosure snapshot failed its integrity check.");
        return snapshot;
    }

    private static bool IsProfitOrLossReconciled(Ifrs18ProfitOrLossPresentation presentation)
    {
        var categories = presentation.Categories.ToDictionary(x => x.Category, x => x.Amount, StringComparer.Ordinal);
        decimal Amount(string category) => categories.GetValueOrDefault(category);
        var categoryTotal = categories.Values.Sum();
        var accountLineTotal = presentation.AccountLines.Sum(x => x.Amount);
        return presentation.MappingComplete &&
            presentation.OperatingProfitOrLoss == Amount(Ifrs18PresentationCategories.Operating) &&
            presentation.ProfitOrLossBeforeFinancingAndIncomeTaxes ==
                Amount(Ifrs18PresentationCategories.Operating) + Amount(Ifrs18PresentationCategories.Investing) &&
            presentation.ProfitOrLossBeforeIncomeTaxes ==
                Amount(Ifrs18PresentationCategories.Operating) + Amount(Ifrs18PresentationCategories.Investing) +
                Amount(Ifrs18PresentationCategories.Financing) &&
            presentation.ProfitOrLossFromContinuingOperations ==
                presentation.ProfitOrLossBeforeIncomeTaxes + Amount(Ifrs18PresentationCategories.IncomeTax) &&
            presentation.ProfitOrLoss ==
                presentation.ProfitOrLossFromContinuingOperations + Amount(Ifrs18PresentationCategories.DiscontinuedOperations) &&
            presentation.ProfitOrLoss == categoryTotal &&
            presentation.ProfitOrLoss == accountLineTotal;
    }

    private static string SnapshotPayload(Ifrs18ExpenseDisclosureSnapshot snapshot) =>
        JsonSerializer.Serialize(new
        {
            snapshot.SnapshotId, snapshot.CompanyId, snapshot.CreatedBy, snapshot.CreatedAtUtc,
            snapshot.ComparativeBridge, snapshot.ProfitOrLossComparativeBridge
        }, JsonOptions);

    private async Task<Ifrs18OperatingExpensePresentation> GetPresentationCoreAsync(
        Guid companyId, DateTime from, DateTime to, DateTime mappingFrom, DateTime mappingTo,
        CancellationToken ct)
    {
        if (companyId == Guid.Empty || from == default || to == default || to.Date < from.Date ||
            (to.Date - from.Date).TotalDays > 3660 || mappingFrom == default || mappingTo == default ||
            mappingTo.Date < mappingFrom.Date || (mappingTo.Date - mappingFrom.Date).TotalDays > 3660)
            throw new InvalidOperationException("A valid reporting period of no more than ten years is required.");
        var company = await _db.Companies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == companyId, ct)
            ?? throw new InvalidOperationException("Company not found in the selected tenant context.");
        var expenseAccounts = await _db.GlAccounts.AsNoTracking().Where(x =>
            x.CompanyId == companyId && x.Type == GlAccountType.Expense).ToListAsync(ct);
        var primary = await _classification.GetMappingsAsync(companyId, mappingFrom, ct);
        var primaryById = primary.ToDictionary(x => x.AccountId);
        bool HasPeriodClassification(GlAccount account) =>
            primaryById.TryGetValue(account.Id, out var m) && m.MappingStatus == "Approved" &&
            m.EffectiveFrom.HasValue && m.EffectiveFrom.Value.Date <= mappingFrom.Date &&
            (!m.EffectiveTo.HasValue || m.EffectiveTo.Value.Date >= mappingTo.Date);
        var unclassifiedExpenses = expenseAccounts.Where(x => !HasPeriodClassification(x))
            .Select(x => $"{x.Code} — {x.Name} (missing approved primary IFRS 18 category)").ToList();
        var operatingAccounts = expenseAccounts.Where(x => HasPeriodClassification(x) &&
            primaryById[x.Id].Category == Ifrs18PresentationCategories.Operating).ToArray();

        var policies = await ReadPolicies(companyId, ct);
        var policy = policies.SingleOrDefault(x => x.Status == "Approved" &&
            x.EffectiveFrom.Date <= mappingFrom.Date &&
            (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= mappingTo.Date));
        var records = await ReadMappings(companyId, ct);
        var applicable = records.Where(x => x.Status == "Approved" && x.EffectiveFrom.Date <= mappingFrom.Date &&
            (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= mappingTo.Date))
            .GroupBy(x => x.AccountId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.EffectiveFrom).First());
        var start = ReportingDates.StartInclusive(from);
        var end = ReportingDates.EndExclusive(to);
        var ids = operatingAccounts.Select(x => x.Id).ToArray();
        var sourceRows = ids.Length == 0 ? new List<object>() :
            (await _db.JournalLines.AsNoTracking().Where(l => ids.Contains(l.GlAccountId) &&
                l.JournalEntry!.CompanyId == companyId &&
                (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
                l.JournalEntry.EntryDate >= start && l.JournalEntry.EntryDate < end)
            .OrderBy(l => l.JournalEntry!.EntryDate).ThenBy(l => l.JournalEntryId).ThenBy(l => l.Id)
            .Select(l => new
            {
                LineId = l.Id, l.JournalEntryId, l.GlAccountId, EntryDate = l.JournalEntry!.EntryDate,
                EntryNo = l.JournalEntry.EntryNo, l.JournalEntry.Source, l.JournalEntry.Status,
                l.JournalEntry.Reference, l.BaseDebit, l.BaseCredit
            }).ToListAsync(ct)).Cast<object>().ToList();
        var movementRows = ids.Length == 0 ? new List<(Guid AccountId, decimal Debit, decimal Credit)>() :
            (await _db.JournalLines.AsNoTracking().Where(l => ids.Contains(l.GlAccountId) &&
                l.JournalEntry!.CompanyId == companyId &&
                (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
                l.JournalEntry.EntryDate >= start && l.JournalEntry.EntryDate < end)
            .GroupBy(l => l.GlAccountId)
            .Select(g => new { AccountId = g.Key, Debit = g.Sum(x => x.BaseDebit), Credit = g.Sum(x => x.BaseCredit) })
            .ToListAsync(ct)).Select(x => (x.AccountId, x.Debit, x.Credit)).ToList();
        var movementById = movementRows.ToDictionary(x => x.AccountId, x => x.Debit - x.Credit);
        var sourceFingerprintPayload = JsonSerializer.Serialize(new
        {
            CompanyId = companyId, from = from.Date, to = to.Date, mappingFrom = mappingFrom.Date, mappingTo = mappingTo.Date,
            PrimaryClassifications = primary, Policy = policy, Allocations = applicable.Values.OrderBy(x => x.AccountId),
            PostedLedgerLines = sourceRows
        }, JsonOptions);
        var sourceFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sourceFingerprintPayload))).ToLowerInvariant();
        var unmapped = new List<string>(unclassifiedExpenses);
        if (policy == null) unmapped.Add("Missing independently approved company-level operating-expense presentation policy covering the reporting period.");
        var lines = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var natures = Ifrs18ExpenseNatureCategories.All.ToDictionary(x => x, _ => 0m);
        var natureFunction = new Dictionary<(string Nature, string Line), decimal>();
        decimal total = 0m;
        string? basis = null;
        foreach (var account in operatingAccounts)
        {
            if (!applicable.TryGetValue(account.Id, out var allocation))
            { unmapped.Add($"{account.Code} — {account.Name}"); continue; }
            if (policy == null || policy.Basis != allocation.Basis)
            { unmapped.Add($"{account.Code} — missing or inconsistent approved company presentation policy"); continue; }
            if (basis != null && basis != allocation.Basis)
            { unmapped.Add($"{account.Code} — inconsistent presentation basis"); continue; }
            basis ??= allocation.Basis;
            var amount = movementById.GetValueOrDefault(account.Id);
            total += amount;
            natures[allocation.NatureCategory] += amount;
            var line = allocation.Basis == Ifrs18ExpensePresentationBasis.Nature || string.IsNullOrWhiteSpace(allocation.FunctionLine)
                ? allocation.NatureCategory : allocation.FunctionLine!;
            lines[line] = lines.GetValueOrDefault(line) + amount;
            var reconciliationLine = allocation.Basis == Ifrs18ExpensePresentationBasis.Nature
                ? allocation.NatureCategory : line;
            var matrixKey = (allocation.NatureCategory, reconciliationLine);
            natureFunction[matrixKey] = natureFunction.GetValueOrDefault(matrixKey) + amount;
        }

        var presentationTotal = lines.Values.Sum();
        var natureTotal = natures.Values.Sum();
        var presentationDifference = total - presentationTotal;
        var natureDifference = total - natureTotal;
        var mappingComplete = policy != null && unmapped.Count == 0 && operatingAccounts.All(x => applicable.ContainsKey(x.Id));
        var reconciled = mappingComplete && presentationDifference == 0m && natureDifference == 0m;
        var disclosures = natures.OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => new Ifrs18NatureDisclosure(x.Key, x.Value)).ToArray();
        var reconciliation = natureFunction.OrderBy(x => x.Key.Nature, StringComparer.Ordinal)
            .ThenBy(x => x.Key.Line, StringComparer.Ordinal)
            .Select(x => new Ifrs18NatureFunctionReconciliation(x.Key.Nature, x.Key.Line, x.Value)).ToArray();
        var natureLineDifference = natures.Sum(n => n.Value -
            reconciliation.Where(x => x.Nature == n.Key).Sum(x => x.Amount));
        reconciled = reconciled && natureLineDifference == 0m;
        return new Ifrs18OperatingExpensePresentation(companyId, from.Date, to.Date, company.FunctionalCurrency,
            policy?.Basis ?? "Unconfigured", total,
            lines.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => new Ifrs18ExpensePresentationLine(x.Key, x.Value)).ToArray(),
            disclosures, reconciliation, unmapped.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
            presentationDifference, natureDifference, mappingComplete, reconciled,
            !mappingComplete ? "Incomplete: approved primary Operating classifications and effective-dated nature/function allocations are required for every operating-expense account."
                : !reconciled ? "Failed reconciliation: presentation lines and nature disclosures must reconcile to posted operating-expense ledger balances."
                : "Ledger-derived expense presentation reconciles. Accounting policy selection and independent financial-statement review remain required.", sourceFingerprint);
    }

    private async Task<List<Ifrs18OperatingExpensePolicyRecord>> ReadPolicies(Guid companyId, CancellationToken ct)
    {
        var setting = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == PolicySettingsKey, ct);
        if (setting == null) return new();
        return JsonSerializer.Deserialize<List<Ifrs18OperatingExpensePolicyRecord>>(setting.Value, JsonOptions)
            ?? throw new InvalidOperationException("Stored IFRS 18 operating-expense policy register is invalid.");
    }

    private async Task SavePolicies(Guid companyId, Guid actorId,
        IReadOnlyList<Ifrs18OperatingExpensePolicyRecord> records, string eventName, object details)
    {
        var setting = await _db.CompanySettings.FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == PolicySettingsKey);
        var json = JsonSerializer.Serialize(records, JsonOptions);
        if (setting == null) _db.CompanySettings.Add(new CompanySetting { CompanyId = companyId, Key = PolicySettingsKey, Value = json });
        else setting.Value = json;
        _audit.Record(companyId, actorId, eventName, "Reporting", nameof(CompanySetting), Guid.Empty, null, details);
        await _db.SaveChangesAsync();
    }

    private async Task<List<Ifrs18OperatingExpenseMappingRecord>> ReadMappings(Guid companyId, CancellationToken ct)
    {
        var setting = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == SettingsKey, ct);
        if (setting == null) return new();
        return JsonSerializer.Deserialize<List<Ifrs18OperatingExpenseMappingRecord>>(setting.Value, JsonOptions)
            ?? throw new InvalidOperationException("Stored IFRS 18 operating-expense presentation register is invalid.");
    }

    private async Task Save(Guid companyId, Guid actorId,
        IReadOnlyList<Ifrs18OperatingExpenseMappingRecord> records, string eventName, object details)
    {
        var setting = await _db.CompanySettings.FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Key == SettingsKey);
        var json = JsonSerializer.Serialize(records, JsonOptions);
        if (setting == null) _db.CompanySettings.Add(new CompanySetting { CompanyId = companyId, Key = SettingsKey, Value = json });
        else setting.Value = json;
        _audit.Record(companyId, actorId, eventName, "Reporting", nameof(CompanySetting), Guid.Empty, null, details);
        await _db.SaveChangesAsync();
    }

    private static string? NormalizeFunction(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool DatesOverlap(DateTime aStart, DateTime? aEnd, DateTime bStart, DateTime? bEnd) =>
        (!aEnd.HasValue || bStart.Date <= aEnd.Value.Date) &&
        (!bEnd.HasValue || aStart.Date <= bEnd.Value.Date);
}
