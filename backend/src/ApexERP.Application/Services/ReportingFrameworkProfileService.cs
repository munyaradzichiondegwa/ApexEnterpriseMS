using System.Text.Json;
using System.Text.RegularExpressions;
using ApexERP.Domain.Entities;
using ApexERP.Domain.Common;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record ReportingFrameworkStandardReference(
    string Code, string Title, DateTime? IssuedOn, DateTime EffectiveFrom, DateTime? EffectiveTo, string SourceUrl);

public sealed record ReportingFrameworkSource(
    string Authority, string Title, string Url, DateTime? PublishedOn, DateTime EffectiveFrom);

public sealed record ReportingFrameworkProfileDocument(
    string FrameworkCode, string FrameworkName, string JurisdictionCode, int Version,
    string StandardSetEdition, DateTime EffectiveFrom, DateTime? EffectiveTo,
    string AccountingBasis, string CoverageStatus, string LicensingStatus,
    IReadOnlyList<ReportingFrameworkStandardReference> Standards,
    IReadOnlyList<ReportingFrameworkSource> Sources,
    string Status, Guid CreatedBy, DateTime CreatedAt, Guid? ReviewedBy, DateTime? ReviewedAt,
    Guid? ApprovedBy, DateTime? ApprovedAt, DateTime? PublishedAt);

/// <summary>
/// Versioned metadata and effective-date register for accounting frameworks. It stores standard
/// identifiers and official references, not copyrighted standard text or taxonomy content.
/// Publication means a framework configuration is selected for reporting; it never certifies
/// compliance. Coverage and licensing status remain explicit and visible to report consumers.
/// </summary>
public sealed class ReportingFrameworkProfileService
{
    private const string KeyPrefix = "reporting.framework:";
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    public ReportingFrameworkProfileService(ApexErpDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public Task<ReportingFrameworkProfileDocument> CreateDraftAsync(
        Guid companyId, string frameworkCode, string frameworkName, string jurisdictionCode,
        int version, string standardSetEdition, DateTime effectiveFrom, DateTime? effectiveTo,
        string accountingBasis, string coverageStatus, string licensingStatus,
        IReadOnlyList<ReportingFrameworkStandardReference> standards,
        IReadOnlyList<ReportingFrameworkSource> sources, Guid actorId, CancellationToken ct = default)
    {
        var framework = NormalizeFrameworkCode(frameworkCode);
        var jurisdiction = NormalizeJurisdictionCode(jurisdictionCode);
        if (framework is "GASB" or "US_GAAP_GASB" or "US_GOVERNMENTAL_GAAP")
            throw new InvalidOperationException("GASB requires fund-level modified-accrual reporting and government-wide accrual reporting; the current company-level Accrual/Cash selector cannot represent that basis safely.");
        if (companyId == Guid.Empty || actorId == Guid.Empty) throw new InvalidOperationException("A company and preparer are required.");
        if (string.IsNullOrWhiteSpace(frameworkName)) throw new InvalidOperationException("Framework name is required.");
        if (version < 1) throw new InvalidOperationException("Framework profile version must be a positive integer.");
        if (string.IsNullOrWhiteSpace(standardSetEdition)) throw new InvalidOperationException("A standard-set edition or cut-off date is required.");
        if (effectiveFrom == default) throw new InvalidOperationException("Framework effective-from date is required.");
        if (effectiveTo.HasValue && effectiveTo.Value.Date < effectiveFrom.Date)
            throw new InvalidOperationException("Effective-to date cannot be earlier than effective-from date.");
        if (!new[] { "Accrual", "Cash" }.Contains(accountingBasis, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Accounting basis must be Accrual or Cash.");
        if (framework == "IPSAS_CASH" && !string.Equals(accountingBasis, "Cash", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The IPSAS cash-basis profile must use the Cash accounting basis.");
        if ((framework == "IFRS" || framework == "IFRS_FOR_SME" || framework == "US_GAAP" ||
             framework == "UK_GAAP_FRS102" || framework == "IPSAS_ACCRUAL") &&
            !string.Equals(accountingBasis, "Accrual", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("This reporting framework profile requires the Accrual accounting basis.");
        if (string.Equals(coverageStatus, "complete", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Framework coverage cannot be self-declared complete. Complete status requires an independently validated standards-to-requirements assessment and recorded acceptance evidence; profile metadata alone is not an accounting engine.");
        if (!new[] { "baseline-only", "partial" }.Contains(coverageStatus, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Coverage status must be baseline-only or partial until independent completeness validation is recorded.");
        if (!new[] { "not-assessed", "pending", "licensed", "not-required" }.Contains(licensingStatus, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Licensing status must be not-assessed, pending, licensed or not-required.");
        ValidateStandards(standards);
        ValidateSources(sources);

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"reporting-framework:{companyId:N}:{jurisdiction}:{framework}", token);
            var key = Key(jurisdiction, framework, version);
            if (await _db.CompanySettings.AnyAsync(s => s.CompanyId == companyId && s.Key == key, token))
                throw new InvalidOperationException($"Framework profile {framework} version {version} already exists for {jurisdiction}.");

            var document = new ReportingFrameworkProfileDocument(
                framework, frameworkName.Trim(), jurisdiction, version, standardSetEdition.Trim(),
                effectiveFrom.Date, effectiveTo?.Date, NormalizeAccountingBasis(accountingBasis),
                coverageStatus.ToLowerInvariant(), licensingStatus.ToLowerInvariant(),
                standards, sources, "Draft", actorId, DateTime.UtcNow, null, null, null, null, null);

            _db.CompanySettings.Add(new CompanySetting { CompanyId = companyId, Key = key, Value = JsonSerializer.Serialize(document) });
            _audit.Record(companyId, actorId, "ReportingFramework.DraftCreated", "Reporting", nameof(ReportingFrameworkProfileDocument),
                Guid.Empty, null, new { framework, jurisdiction, version, standardSetEdition, effectiveFrom, effectiveTo, coverageStatus });
            await _db.SaveChangesAsync(token);
            return document;
        }, ct);
    }

    public async Task<IReadOnlyList<ReportingFrameworkProfileDocument>> ListAsync(
        Guid companyId, string? jurisdictionCode = null, string? frameworkCode = null, CancellationToken ct = default)
    {
        var documents = await ListCoreAsync(companyId, ct);
        var jurisdiction = string.IsNullOrWhiteSpace(jurisdictionCode) ? null : NormalizeJurisdictionCode(jurisdictionCode);
        var framework = string.IsNullOrWhiteSpace(frameworkCode) ? null : NormalizeFrameworkCode(frameworkCode);
        return documents
            .Where(x => jurisdiction == null || x.JurisdictionCode == jurisdiction)
            .Where(x => framework == null || x.FrameworkCode == framework)
            .OrderBy(x => x.JurisdictionCode).ThenBy(x => x.FrameworkCode).ThenByDescending(x => x.Version)
            .ToList();
    }

    public async Task<ReportingFrameworkProfileDocument?> GetEffectiveAsync(
        Guid companyId, string jurisdictionCode, string frameworkCode, DateTime asOfDate, CancellationToken ct = default)
    {
        var jurisdiction = NormalizeJurisdictionCode(jurisdictionCode);
        var framework = NormalizeFrameworkCode(frameworkCode);
        var asOf = asOfDate.Date;
        var documents = await ListCoreAsync(companyId, ct);
        return documents
            .Where(x => x.JurisdictionCode == jurisdiction && x.FrameworkCode == framework && x.Status == "Published")
            .Where(x => x.EffectiveFrom.Date <= asOf && (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= asOf))
            .OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.Version)
            .FirstOrDefault();
    }

    /// <summary>
    /// Returns only standard references effective on the requested reporting date. The
    /// profile's own effective period is checked first, then each standard's effective period.
    /// </summary>
    public async Task<IReadOnlyList<ReportingFrameworkStandardReference>> GetEffectiveStandardsAsync(
        Guid companyId, string jurisdictionCode, string frameworkCode, DateTime asOfDate, CancellationToken ct = default)
    {
        var profile = await GetEffectiveAsync(companyId, jurisdictionCode, frameworkCode, asOfDate, ct);
        if (profile == null) return Array.Empty<ReportingFrameworkStandardReference>();
        var asOf = asOfDate.Date;
        return profile.Standards
            .Where(x => x.EffectiveFrom.Date <= asOf &&
                (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= asOf))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToArray();
    }

    public Task<ReportingFrameworkProfileDocument> ReviewAsync(
        Guid companyId, string jurisdictionCode, string frameworkCode, int version, Guid reviewerId, CancellationToken ct = default) =>
        ChangeAsync(companyId, jurisdictionCode, frameworkCode, version, reviewerId, "Draft", "Reviewed",
            (document, actor) => document with { Status = "Reviewed", ReviewedBy = actor, ReviewedAt = DateTime.UtcNow },
            "ReportingFramework.Reviewed", ct);

    public Task<ReportingFrameworkProfileDocument> ApproveAsync(
        Guid companyId, string jurisdictionCode, string frameworkCode, int version, Guid approverId, CancellationToken ct = default) =>
        ChangeAsync(companyId, jurisdictionCode, frameworkCode, version, approverId, "Reviewed", "Approved",
            (document, actor) => document with { Status = "Approved", ApprovedBy = actor, ApprovedAt = DateTime.UtcNow },
            "ReportingFramework.Approved", ct);

    public async Task<ReportingFrameworkProfileDocument> PublishAsync(
        Guid companyId, string jurisdictionCode, string frameworkCode, int version, Guid publisherId, CancellationToken ct = default)
    {
        var jurisdictionCodeNormalized = NormalizeJurisdictionCode(jurisdictionCode);
        var frameworkCodeNormalized = NormalizeFrameworkCode(frameworkCode);
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"reporting-framework:{companyId:N}:{jurisdictionCodeNormalized}:{frameworkCodeNormalized}", token);
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(
                s => s.CompanyId == companyId && s.Key == Key(jurisdictionCodeNormalized, frameworkCodeNormalized, version), token)
                ?? throw new InvalidOperationException("Reporting framework profile not found.");
            var document = Deserialize(setting.Value);
            if (document.Status != "Approved" || !document.ApprovedBy.HasValue)
                throw new InvalidOperationException("Only an independently approved framework profile can be published.");
            var today = DateTime.UtcNow.Date;
            if (document.EffectiveFrom.Date > today)
                throw new InvalidOperationException("A future-dated framework profile may be prepared and approved now, but can only be published on or after its effective-from date.");
            if (document.EffectiveTo.HasValue && document.EffectiveTo.Value.Date < today)
                throw new InvalidOperationException("An expired framework profile cannot be published.");
            if (publisherId == document.CreatedBy || publisherId == document.ReviewedBy || publisherId == document.ApprovedBy)
                throw new InvalidOperationException("The preparer, reviewer and approver cannot publish the framework profile.");

            var existing = await ListCoreAsync(companyId, token);
            var conflicts = existing.Where(x => x.JurisdictionCode == jurisdictionCodeNormalized
                && x.FrameworkCode == frameworkCodeNormalized && x.Version != version && x.Status == "Published"
                && RangesOverlap(document.EffectiveFrom, document.EffectiveTo, x.EffectiveFrom, x.EffectiveTo));
            if (conflicts.Any())
                throw new InvalidOperationException("A published version already covers part of this framework's effective date range.");

            var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, token)
                ?? throw new InvalidOperationException("The reporting company was not found in the current tenant.");
            if (!company.TenantId.HasValue)
                throw new InvalidOperationException("The reporting company has no authoritative tenant assignment; framework selection cannot be published.");

            var jurisdiction = await _db.TenantJurisdictions.FirstOrDefaultAsync(
                x => x.TenantId == company.TenantId.Value && x.CompanyId == companyId && x.CountryCode == jurisdictionCodeNormalized, token)
                ?? throw new InvalidOperationException("Create and verify the company's jurisdiction profile before publishing an accounting framework.");
            jurisdiction.ReportingFramework = frameworkCodeNormalized;
            jurisdiction.ConfigurationStatus = "Configured";
            company.AccountingBasis = string.Equals(document.AccountingBasis, "Cash", StringComparison.OrdinalIgnoreCase)
                ? AccountingBasis.Cash
                : AccountingBasis.Accrual;

            var published = document with { Status = "Published", PublishedAt = DateTime.UtcNow };
            setting.Value = JsonSerializer.Serialize(published);
            _audit.Record(companyId, publisherId, "ReportingFramework.Published", "Reporting", nameof(ReportingFrameworkProfileDocument),
                Guid.Empty, new { document.Status }, new
                {
                    published.FrameworkCode, published.JurisdictionCode, published.Version,
                    published.StandardSetEdition, published.EffectiveFrom, published.EffectiveTo,
                    published.CoverageStatus, published.LicensingStatus,
                    complianceClaim = "Not certified"
                });
            await _db.SaveChangesAsync(token);
            return published;
        }, ct);
    }

    private Task<ReportingFrameworkProfileDocument> ChangeAsync(
        Guid companyId, string jurisdictionCode, string frameworkCode, int version, Guid actorId,
        string expectedStatus, string nextStatus,
        Func<ReportingFrameworkProfileDocument, Guid, ReportingFrameworkProfileDocument> change,
        string auditEvent, CancellationToken ct)
    {
        var jurisdiction = NormalizeJurisdictionCode(jurisdictionCode);
        var framework = NormalizeFrameworkCode(frameworkCode);
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"reporting-framework:{companyId:N}:{jurisdiction}:{framework}", token);
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(
                s => s.CompanyId == companyId && s.Key == Key(jurisdiction, framework, version), token)
                ?? throw new InvalidOperationException("Reporting framework profile not found.");
            var document = Deserialize(setting.Value);
            if (document.Status != expectedStatus)
                throw new InvalidOperationException($"Only a {expectedStatus} framework profile can move to {nextStatus}.");
            if (expectedStatus == "Draft" && document.CreatedBy == actorId)
                throw new InvalidOperationException("The profile preparer cannot review their own framework profile.");
            if (expectedStatus == "Reviewed" && (document.CreatedBy == actorId || document.ReviewedBy == actorId))
                throw new InvalidOperationException("The preparer and reviewer cannot approve the framework profile.");
            var changed = change(document, actorId);
            setting.Value = JsonSerializer.Serialize(changed);
            _audit.Record(companyId, actorId, auditEvent, "Reporting", nameof(ReportingFrameworkProfileDocument),
                Guid.Empty, new { document.FrameworkCode, document.Version, document.Status }, new { changed.FrameworkCode, changed.Version, changed.Status });
            await _db.SaveChangesAsync(token);
            return changed;
        }, ct);
    }

    private async Task<List<ReportingFrameworkProfileDocument>> ListCoreAsync(Guid companyId, CancellationToken ct)
    {
        var settings = await _db.CompanySettings
            .Where(s => s.CompanyId == companyId && s.Key.StartsWith(KeyPrefix))
            .ToListAsync(ct);
        return settings.Select(s => Deserialize(s.Value)).ToList();
    }

    private static ReportingFrameworkProfileDocument Deserialize(string value)
    {
        try { return JsonSerializer.Deserialize<ReportingFrameworkProfileDocument>(value) ?? throw new InvalidOperationException("Stored framework profile is empty."); }
        catch (JsonException) { throw new InvalidOperationException("Stored framework profile is invalid JSON; it cannot be used for reporting."); }
    }

    private static void ValidateStandards(IReadOnlyList<ReportingFrameworkStandardReference> standards)
    {
        if (standards == null || standards.Count == 0)
            throw new InvalidOperationException("At least one standard identifier and effective date is required.");
        foreach (var standard in standards)
        {
            if (string.IsNullOrWhiteSpace(standard.Code) || string.IsNullOrWhiteSpace(standard.Title) || standard.EffectiveFrom == default)
                throw new InvalidOperationException("Each standard reference requires a code, title and effective-from date.");
            ValidateHttpsUrl(standard.SourceUrl, "standard reference");
            if (standard.EffectiveTo.HasValue && standard.EffectiveTo.Value.Date < standard.EffectiveFrom.Date)
                throw new InvalidOperationException($"Standard {standard.Code} has an invalid effective date range.");
        }
    }

    private static void ValidateSources(IReadOnlyList<ReportingFrameworkSource> sources)
    {
        if (sources == null || sources.Count == 0)
            throw new InvalidOperationException("At least one authoritative framework source is required.");
        foreach (var source in sources)
        {
            if (string.IsNullOrWhiteSpace(source.Authority) || string.IsNullOrWhiteSpace(source.Title) || source.EffectiveFrom == default)
                throw new InvalidOperationException("Each framework source requires an authority, title and effective-from date.");
            ValidateHttpsUrl(source.Url, "framework source");
        }
    }

    private static void ValidateHttpsUrl(string value, string kind)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException($"Every {kind} URL must be an absolute HTTPS URL.");
    }

    private static string NormalizeFrameworkCode(string value)
    {
        var raw = (value ?? "").Trim().ToUpperInvariant();
        var code = Regex.Replace(raw, "[^A-Z0-9]+", "_").Trim('_');
        if (code == "IFRS_FOR_SMES") code = "IFRS_FOR_SME";
        if (code == "UK_GAAP_FRS_102") code = "UK_GAAP_FRS102";
        if (code == "IFRS_FULL") code = "IFRS";
        if (!Regex.IsMatch(code, "^[A-Z][A-Z0-9_]{1,31}$"))
            throw new InvalidOperationException("Framework code must contain 2–32 uppercase letters, numbers or underscores.");
        return code;
    }

    private static string NormalizeJurisdictionCode(string value)
    {
        var code = (value ?? "").Trim().ToUpperInvariant();
        if (!Regex.IsMatch(code, "^[A-Z]{2,3}$")) throw new InvalidOperationException("Jurisdiction code must be a two- or three-letter code.");
        return code;
    }

    private static string NormalizeAccountingBasis(string value) =>
        string.Equals(value, "Cash", StringComparison.OrdinalIgnoreCase) ? "Cash" : "Accrual";

    private static string Key(string jurisdiction, string framework, int version) =>
        $"{KeyPrefix}{jurisdiction}:{framework}:{version:D4}";

    private static bool RangesOverlap(DateTime aStart, DateTime? aEnd, DateTime bStart, DateTime? bEnd) =>
        (!aEnd.HasValue || bStart.Date <= aEnd.Value.Date) &&
        (!bEnd.HasValue || aStart.Date <= bEnd.Value.Date);
}
