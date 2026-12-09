using System.Text.Json;
using System.Text.RegularExpressions;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record ManagementPerformanceMeasureAdjustment(
    string Description, decimal Amount, decimal TaxEffect, decimal NonControllingInterestEffect);

public sealed record ManagementPerformanceMeasureDocument(
    string MeasureName, string Description, string ManagementUse, string ExternalCommunication,
    string ComparableSubtotal, decimal ComparableSubtotalAmount, string Currency,
    DateTime PeriodStart, DateTime PeriodEnd,
    IReadOnlyList<ManagementPerformanceMeasureAdjustment> Reconciliation,
    decimal MeasureAmount, string Status, Guid CreatedBy, DateTime CreatedAt,
    Guid? ApprovedBy, DateTime? ApprovedAt)
{
    public decimal ReconciledAmount => ComparableSubtotalAmount + Reconciliation.Sum(x => x.Amount);
}

/// <summary>
/// Controlled register for IFRS 18 management-defined performance measures (MPMs).
/// It records management's measure, its most directly comparable IFRS subtotal and a
/// quantified reconciliation. It does not calculate IFRS subtotals or assert compliance.
/// </summary>
public sealed class ManagementPerformanceMeasureService
{
    private const string Prefix = "reporting.ifrs18.mpm:";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> Comparators = new(StringComparer.Ordinal)
    {
        "OperatingProfitOrLoss",
        "ProfitOrLossBeforeFinancingAndIncomeTaxes",
        "ProfitOrLoss"
    };

    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    public ManagementPerformanceMeasureService(ApexErpDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<ManagementPerformanceMeasureDocument> CreateDraftAsync(
        Guid companyId, string measureName, string description, string managementUse,
        string externalCommunication, string comparableSubtotal, decimal comparableSubtotalAmount,
        string currency, DateTime periodStart, DateTime periodEnd,
        IReadOnlyList<ManagementPerformanceMeasureAdjustment> reconciliation,
        decimal measureAmount, Guid actorId, CancellationToken ct = default)
    {
        Validate(companyId, actorId, measureName, description, managementUse, externalCommunication,
            comparableSubtotal, currency, periodStart, periodEnd, reconciliation, comparableSubtotalAmount, measureAmount);

        return await _db.InTransactionAsync(async token =>
        {
            var key = Key(measureName, periodStart, periodEnd);
            await _db.AcquireTransactionLockAsync($"ifrs18-mpm:{companyId:N}:{key}", token);
            if (await _db.CompanySettings.AnyAsync(x => x.CompanyId == companyId && x.Key == key, token))
                throw new InvalidOperationException("A management performance measure with this name and period already exists.");

            var document = new ManagementPerformanceMeasureDocument(
                measureName.Trim(), description.Trim(), managementUse.Trim(), externalCommunication.Trim(),
                comparableSubtotal, comparableSubtotalAmount, currency.Trim().ToUpperInvariant(),
                periodStart.Date, periodEnd.Date, reconciliation.ToArray(), measureAmount,
                "Draft", actorId, DateTime.UtcNow, null, null);
            _db.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId,
                Key = key,
                Value = JsonSerializer.Serialize(document, JsonOptions)
            });
            _audit.Record(companyId, actorId, "Reporting.IFRS18.MPM.DraftCreated", "Reporting",
                nameof(ManagementPerformanceMeasureDocument), Guid.Empty, null,
                new { document.MeasureName, document.PeriodStart, document.PeriodEnd, document.ComparableSubtotal });
            await _db.SaveChangesAsync(token);
            return document;
        }, ct);
    }

    public async Task<IReadOnlyList<ManagementPerformanceMeasureDocument>> ListAsync(
        Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || periodStart == default || periodEnd.Date < periodStart.Date)
            throw new InvalidOperationException("A company and valid reporting period are required.");
        var prefix = $"{Prefix}{periodStart:yyyyMMdd}:{periodEnd:yyyyMMdd}:";
        var settings = await _db.CompanySettings
            .Where(x => x.CompanyId == companyId && x.Key.StartsWith(prefix))
            .OrderBy(x => x.Key)
            .ToListAsync(ct);
        return settings.Select(x => JsonSerializer.Deserialize<ManagementPerformanceMeasureDocument>(x.Value, JsonOptions)
                ?? throw new InvalidOperationException("A stored management performance measure is invalid."))
            .ToArray();
    }

    public async Task<ManagementPerformanceMeasureDocument> ApproveAsync(
        Guid companyId, string measureName, DateTime periodStart, DateTime periodEnd,
        Guid approverId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || approverId == Guid.Empty)
            throw new InvalidOperationException("A company and approver are required.");
        return await _db.InTransactionAsync(async token =>
        {
            var key = Key(measureName, periodStart, periodEnd);
            await _db.AcquireTransactionLockAsync($"ifrs18-mpm:{companyId:N}:{key}", token);
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(
                x => x.CompanyId == companyId && x.Key == key, token)
                ?? throw new InvalidOperationException("Management performance measure not found.");
            var document = JsonSerializer.Deserialize<ManagementPerformanceMeasureDocument>(setting.Value, JsonOptions)
                ?? throw new InvalidOperationException("Stored management performance measure is invalid.");
            if (document.Status != "Draft")
                throw new InvalidOperationException("Only a draft management performance measure can be approved.");
            if (document.CreatedBy == approverId)
                throw new InvalidOperationException("The preparer cannot approve their own management performance measure.");
            var approved = document with { Status = "Approved", ApprovedBy = approverId, ApprovedAt = DateTime.UtcNow };
            setting.Value = JsonSerializer.Serialize(approved, JsonOptions);
            _audit.Record(companyId, approverId, "Reporting.IFRS18.MPM.Approved", "Reporting",
                nameof(ManagementPerformanceMeasureDocument), Guid.Empty, new { document.Status },
                new { approved.Status, approved.MeasureName, approved.PeriodStart, approved.PeriodEnd });
            await _db.SaveChangesAsync(token);
            return approved;
        }, ct);
    }

    private static void Validate(Guid companyId, Guid actorId, string measureName, string description,
        string managementUse, string externalCommunication, string comparableSubtotal, string currency,
        DateTime periodStart, DateTime periodEnd,
        IReadOnlyList<ManagementPerformanceMeasureAdjustment> reconciliation,
        decimal comparableSubtotalAmount, decimal measureAmount)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty)
            throw new InvalidOperationException("A company and preparer are required.");
        if (string.IsNullOrWhiteSpace(measureName) || measureName.Length > 120 ||
            !Regex.IsMatch(measureName, @"^[A-Za-z0-9][A-Za-z0-9 &()/_-]{1,119}$"))
            throw new InvalidOperationException("Measure name must be 2–120 safe characters.");
        if (string.IsNullOrWhiteSpace(description) || description.Length > 2000 ||
            string.IsNullOrWhiteSpace(managementUse) || managementUse.Length > 1000)
            throw new InvalidOperationException("A concise description and explanation of management use are required.");
        if (string.IsNullOrWhiteSpace(externalCommunication) || externalCommunication.Length > 1000)
            throw new InvalidOperationException("Identify where the measure is communicated outside the financial statements.");
        if (!Comparators.Contains(comparableSubtotal))
            throw new InvalidOperationException("Select a supported most directly comparable IFRS subtotal.");
        if (!Regex.IsMatch(currency ?? "", @"^[A-Za-z]{3}$"))
            throw new InvalidOperationException("A three-letter presentation currency is required.");
        if (periodStart == default || periodEnd == default || periodEnd.Date < periodStart.Date ||
            (periodEnd.Date - periodStart.Date).TotalDays > 3660)
            throw new InvalidOperationException("A valid reporting period of no more than ten years is required.");
        if (reconciliation == null || reconciliation.Count == 0 || reconciliation.Count > 100)
            throw new InvalidOperationException("At least one and no more than 100 quantified reconciliation items are required.");
        if (reconciliation.Any(x => string.IsNullOrWhiteSpace(x.Description) || x.Description.Length > 500))
            throw new InvalidOperationException("Every reconciliation item requires a description of no more than 500 characters.");
        var reconciled = comparableSubtotalAmount + reconciliation.Sum(x => x.Amount);
        if (Math.Abs(reconciled - measureAmount) > 0.01m)
            throw new InvalidOperationException("The comparable IFRS subtotal plus quantified reconciling items must equal the management performance measure.");
    }

    private static string Key(string measureName, DateTime periodStart, DateTime periodEnd)
    {
        if (periodStart == default || periodEnd == default || periodEnd.Date < periodStart.Date ||
            string.IsNullOrWhiteSpace(measureName))
            throw new InvalidOperationException("A measure name and valid reporting period are required.");
        var slug = Regex.Replace(measureName.Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (slug.Length is < 2 or > 120) throw new InvalidOperationException("Measure name is invalid.");
        return $"{Prefix}{periodStart:yyyyMMdd}:{periodEnd:yyyyMMdd}:{slug}";
    }
}
