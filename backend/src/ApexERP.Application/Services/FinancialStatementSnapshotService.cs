using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record FinancialStatementReportSnapshot(
    Guid SnapshotId,
    Guid CompanyId,
    Guid CreatedBy,
    DateTime CreatedAtUtc,
    DateTime PeriodStart,
    DateTime PeriodEnd,
    string ReportJson,
    string SnapshotHash);

/// <summary>
/// Seals company-scoped financial statement pack payloads as immutable, hash-verifiable evidence.
/// The JSON payload is retained exactly as issued so later exports can reproduce the same schedules.
/// </summary>
public sealed class FinancialStatementSnapshotService
{
    private const string SnapshotSettingsPrefix = "reporting.financial-statement-snapshot.v1.";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    public FinancialStatementSnapshotService(ApexErpDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<FinancialStatementReportSnapshot> CreateAsync(
        Guid companyId, Guid actorId, DateTime periodStart, DateTime periodEnd,
        string reportJson, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty ||
            periodStart == default || periodEnd == default || periodEnd.Date < periodStart.Date ||
            (periodEnd.Date - periodStart.Date).TotalDays > 3660 ||
            string.IsNullOrWhiteSpace(reportJson))
            throw new InvalidOperationException("A valid company, authenticated preparer, reporting period and report payload are required.");

        using var parsedReport = JsonDocument.Parse(reportJson);
        var snapshot = new FinancialStatementReportSnapshot(
            Guid.NewGuid(), companyId, actorId, DateTime.UtcNow,
            periodStart.Date, periodEnd.Date, reportJson, string.Empty);
        var hash = Hash(snapshot);
        snapshot = snapshot with { SnapshotHash = hash };
        var key = SnapshotSettingsPrefix + hash;
        var json = JsonSerializer.Serialize(snapshot, JsonOptions);

        var existing = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == key, ct);
        if (existing != null)
        {
            if (!string.Equals(existing.Value, json, StringComparison.Ordinal))
                throw new InvalidOperationException("An immutable financial statement snapshot key already exists with different content.");
            return snapshot;
        }

        _db.CompanySettings.Add(new CompanySetting { CompanyId = companyId, Key = key, Value = json });
        _audit.Record(companyId, actorId, "FINANCIAL_STATEMENT_SNAPSHOT_SEALED",
            "Reporting", nameof(CompanySetting), snapshot.SnapshotId, null,
            new { snapshot.SnapshotHash, snapshot.PeriodStart, snapshot.PeriodEnd });
        await _db.SaveChangesAsync(ct);
        return snapshot;
    }

    public async Task<IReadOnlyList<FinancialStatementReportSnapshot>> ListAsync(
        Guid companyId, int take = 25, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new InvalidOperationException("A company is required.");
        take = Math.Clamp(take, 1, 100);
        var settings = await _db.CompanySettings.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.Key.StartsWith(SnapshotSettingsPrefix))
            .OrderByDescending(x => x.CreatedAt)
            .Take(take)
            .ToListAsync(ct);

        var snapshots = new List<FinancialStatementReportSnapshot>(settings.Count);
        foreach (var setting in settings)
        {
            var snapshot = DeserializeAndVerify(setting.Value, companyId);
            if (!string.Equals(setting.Key, SnapshotSettingsPrefix + snapshot.SnapshotHash, StringComparison.Ordinal))
                throw new InvalidOperationException("A stored financial statement snapshot failed its key-integrity check.");
            snapshots.Add(snapshot);
        }
        return snapshots;
    }

    public async Task<FinancialStatementReportSnapshot?> GetAsync(
        Guid companyId, string snapshotHash, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || string.IsNullOrWhiteSpace(snapshotHash) ||
            snapshotHash.Length != 64 || snapshotHash.Any(x => !Uri.IsHexDigit(x)))
            throw new InvalidOperationException("A valid company and SHA-256 snapshot hash are required.");

        var normalizedHash = snapshotHash.ToLowerInvariant();
        var setting = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == SnapshotSettingsPrefix + normalizedHash, ct);
        if (setting == null) return null;
        var snapshot = DeserializeAndVerify(setting.Value, companyId);
        if (!string.Equals(snapshot.SnapshotHash, normalizedHash, StringComparison.Ordinal))
            throw new InvalidOperationException("A stored financial statement snapshot failed its key-integrity check.");
        return snapshot;
    }

    private static FinancialStatementReportSnapshot DeserializeAndVerify(string json, Guid companyId)
    {
        var snapshot = JsonSerializer.Deserialize<FinancialStatementReportSnapshot>(json, JsonOptions)
            ?? throw new InvalidOperationException("A stored financial statement snapshot is invalid.");
        if (snapshot.CompanyId != companyId ||
            !string.Equals(Hash(snapshot), snapshot.SnapshotHash, StringComparison.Ordinal))
            throw new InvalidOperationException("A stored financial statement snapshot failed its integrity or company-scope check.");
        using var parsedReport = JsonDocument.Parse(snapshot.ReportJson);
        return snapshot;
    }

    private static string Hash(FinancialStatementReportSnapshot snapshot)
    {
        var payload = JsonSerializer.Serialize(new
        {
            snapshot.SnapshotId,
            snapshot.CompanyId,
            snapshot.CreatedBy,
            snapshot.CreatedAtUtc,
            snapshot.PeriodStart,
            snapshot.PeriodEnd,
            snapshot.ReportJson
        }, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }
}
