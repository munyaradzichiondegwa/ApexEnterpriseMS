using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record GroupFinancialStatementReportSnapshot(
    Guid SnapshotId,
    Guid RootCompanyId,
    Guid CreatedBy,
    DateTime CreatedAtUtc,
    DateTime PeriodStart,
    DateTime PeriodEnd,
    IReadOnlyList<Guid> GroupCompanyIds,
    string ReportJson,
    string SnapshotHash);

/// <summary>
/// Persists immutable, hash-verifiable group statement-pack evidence under the root company.
/// The member-company scope is frozen with the payload so later group restructuring cannot
/// silently change the meaning of an already-issued report.
/// </summary>
public sealed class GroupFinancialStatementSnapshotService
{
    private const string SnapshotSettingsPrefix = "reporting.group-financial-statement-snapshot.v1.";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    public GroupFinancialStatementSnapshotService(ApexErpDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<GroupFinancialStatementReportSnapshot> CreateAsync(
        Guid rootCompanyId, Guid actorId, DateTime periodStart, DateTime periodEnd,
        IEnumerable<Guid> groupCompanyIds, string reportJson, CancellationToken ct = default)
    {
        var members = (groupCompanyIds ?? Array.Empty<Guid>()).Where(x => x != Guid.Empty)
            .Distinct().OrderBy(x => x).ToArray();
        if (rootCompanyId == Guid.Empty || actorId == Guid.Empty ||
            periodStart == default || periodEnd == default || periodEnd.Date < periodStart.Date ||
            (periodEnd.Date - periodStart.Date).TotalDays > 3660 ||
            members.Length == 0 || !members.Contains(rootCompanyId) ||
            string.IsNullOrWhiteSpace(reportJson))
            throw new InvalidOperationException("A valid root company, preparer, reporting period, group scope and report payload are required.");

        using var parsedReport = JsonDocument.Parse(reportJson);
        var snapshot = new GroupFinancialStatementReportSnapshot(
            Guid.NewGuid(), rootCompanyId, actorId, DateTime.UtcNow,
            periodStart.Date, periodEnd.Date, members, reportJson, string.Empty);
        snapshot = snapshot with { SnapshotHash = Hash(snapshot) };
        var key = SnapshotSettingsPrefix + snapshot.SnapshotHash;
        var json = JsonSerializer.Serialize(snapshot, JsonOptions);

        var existing = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == rootCompanyId && x.Key == key, ct);
        if (existing != null)
        {
            var stored = DeserializeAndVerify(existing.Value, rootCompanyId);
            if (!string.Equals(existing.Value, json, StringComparison.Ordinal))
                throw new InvalidOperationException("An immutable group statement snapshot key already exists with different content.");
            return stored;
        }

        _db.CompanySettings.Add(new CompanySetting { CompanyId = rootCompanyId, Key = key, Value = json });
        _audit.Record(rootCompanyId, actorId, "GROUP_FINANCIAL_STATEMENT_SNAPSHOT_SEALED",
            "Group", nameof(CompanySetting), snapshot.SnapshotId, null,
            new { snapshot.SnapshotHash, snapshot.PeriodStart, snapshot.PeriodEnd, snapshot.GroupCompanyIds });
        await _db.SaveChangesAsync(ct);
        return snapshot;
    }

    public async Task<IReadOnlyList<GroupFinancialStatementReportSnapshot>> ListAsync(
        Guid rootCompanyId, int take = 25, CancellationToken ct = default)
    {
        if (rootCompanyId == Guid.Empty) throw new InvalidOperationException("A root company is required.");
        take = Math.Clamp(take, 1, 100);
        var rows = await _db.CompanySettings.AsNoTracking()
            .Where(x => x.CompanyId == rootCompanyId && x.Key.StartsWith(SnapshotSettingsPrefix))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Key)
            .Take(take).ToListAsync(ct);
        var snapshots = rows.Select(x => DeserializeAndVerify(x.Value, rootCompanyId)).ToList();
        if (rows.Where((row, index) => row.Key != SnapshotSettingsPrefix + snapshots[index].SnapshotHash).Any())
            throw new InvalidOperationException("A stored group statement snapshot failed its key-integrity check.");
        return snapshots;
    }

    public async Task<GroupFinancialStatementReportSnapshot?> GetAsync(
        Guid rootCompanyId, string snapshotHash, CancellationToken ct = default)
    {
        if (rootCompanyId == Guid.Empty || string.IsNullOrWhiteSpace(snapshotHash) ||
            snapshotHash.Length != 64 || snapshotHash.Any(x => !Uri.IsHexDigit(x)))
            throw new InvalidOperationException("A valid root company and SHA-256 snapshot hash are required.");
        var normalizedHash = snapshotHash.ToLowerInvariant();
        var row = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == rootCompanyId && x.Key == SnapshotSettingsPrefix + normalizedHash, ct);
        if (row == null) return null;
        var snapshot = DeserializeAndVerify(row.Value, rootCompanyId);
        if (!string.Equals(snapshot.SnapshotHash, normalizedHash, StringComparison.Ordinal))
            throw new InvalidOperationException("A stored group statement snapshot failed its key-integrity check.");
        return snapshot;
    }

    private static GroupFinancialStatementReportSnapshot DeserializeAndVerify(string json, Guid rootCompanyId)
    {
        var snapshot = JsonSerializer.Deserialize<GroupFinancialStatementReportSnapshot>(json, JsonOptions)
            ?? throw new InvalidOperationException("A stored group statement snapshot is invalid.");
        if (snapshot.RootCompanyId != rootCompanyId || snapshot.GroupCompanyIds == null ||
            !snapshot.GroupCompanyIds.Contains(rootCompanyId) ||
            !string.Equals(Hash(snapshot), snapshot.SnapshotHash, StringComparison.Ordinal))
            throw new InvalidOperationException("A stored group statement snapshot failed its integrity or root-company scope check.");
        using var parsedReport = JsonDocument.Parse(snapshot.ReportJson);
        return snapshot;
    }

    private static string Hash(GroupFinancialStatementReportSnapshot snapshot)
    {
        var payload = JsonSerializer.Serialize(new
        {
            snapshot.SnapshotId,
            snapshot.RootCompanyId,
            snapshot.CreatedBy,
            snapshot.CreatedAtUtc,
            snapshot.PeriodStart,
            snapshot.PeriodEnd,
            GroupCompanyIds = snapshot.GroupCompanyIds.OrderBy(x => x).ToArray(),
            snapshot.ReportJson
        }, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }
}
