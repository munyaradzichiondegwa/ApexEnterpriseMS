using ApexERP.Domain.Common;
using System.Text.Json;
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

public sealed record Ifrs18AccountMapping(Guid AccountId, string AccountCode, string AccountName,
    string AccountType, string? Category);
public sealed record Ifrs18PresentationLine(string Category, decimal Amount);
public sealed record Ifrs18ProfitOrLossPresentation(
    Guid CompanyId, DateTime PeriodStart, DateTime PeriodEnd, string Currency,
    IReadOnlyList<Ifrs18PresentationLine> Categories,
    decimal OperatingProfitOrLoss,
    decimal ProfitOrLossBeforeFinancingAndIncomeTaxes,
    decimal ProfitOrLossBeforeIncomeTaxes,
    decimal ProfitOrLossFromContinuingOperations,
    decimal DiscontinuedOperations,
    decimal ProfitOrLoss,
    int TotalProfitAndLossAccounts, int MappedProfitAndLossAccounts,
    IReadOnlyList<Ifrs18AccountMapping> UnmappedAccounts,
    bool MappingComplete, string Status);

/// <summary>
/// Company-scoped account classification and category aggregation foundation for IFRS 18.
/// It uses posted GL activity in functional currency. Unmapped accounts are surfaced and the
/// presentation is explicitly marked incomplete; no category is inferred from account names.
/// </summary>
public sealed class Ifrs18PresentationService
{
    private const string SettingsKey = "reporting.ifrs18.presentation-account-mappings.v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    public Ifrs18PresentationService(ApexErpDbContext db, AuditService audit)
    { _db = db; _audit = audit; }

    public async Task<IReadOnlyList<Ifrs18AccountMapping>> GetMappingsAsync(Guid companyId, CancellationToken ct = default)
    {
        var accounts = await GetProfitAndLossAccounts(companyId, ct);
        var saved = await ReadMappings(companyId, ct);
        return accounts.OrderBy(a => a.Code).Select(a => new Ifrs18AccountMapping(
            a.Id, a.Code, a.Name, a.Type.ToString(),
            saved.TryGetValue(a.Id, out var category) ? category : null)).ToArray();
    }

    public async Task<IReadOnlyList<Ifrs18AccountMapping>> SaveMappingsAsync(
        Guid companyId, Guid actorId, IReadOnlyDictionary<Guid, string> mappings, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty || mappings == null || mappings.Count == 0 || mappings.Count > 2000)
            throw new InvalidOperationException("A company, actor and between 1 and 2,000 account mappings are required.");
        if (mappings.Any(x => x.Key == Guid.Empty || !Ifrs18PresentationCategories.All.Contains(x.Value)))
            throw new InvalidOperationException("Every account must have a valid IFRS 18 presentation category.");

        return await _db.InTransactionAsync(async token =>
        {
            var accounts = await GetProfitAndLossAccounts(companyId, token);
            var validIds = accounts.Select(a => a.Id).ToHashSet();
            if (mappings.Keys.Any(id => !validIds.Contains(id)))
                throw new InvalidOperationException("Mappings may only reference income and expense accounts belonging to the selected company.");

            var setting = await _db.CompanySettings.FirstOrDefaultAsync(
                x => x.CompanyId == companyId && x.Key == SettingsKey, token);
            var current = setting == null ? new Dictionary<Guid, string>() : Deserialize(setting.Value);
            foreach (var mapping in mappings) current[mapping.Key] = mapping.Value;
            var json = JsonSerializer.Serialize(current, JsonOptions);
            if (setting == null)
                _db.CompanySettings.Add(new CompanySetting { CompanyId = companyId, Key = SettingsKey, Value = json });
            else setting.Value = json;

            _audit.Record(companyId, actorId, "Reporting.IFRS18.PresentationMappings.Saved", "Reporting",
                nameof(CompanySetting), Guid.Empty, null,
                new { UpdatedAccountCount = mappings.Count, Categories = mappings.Values.Distinct().OrderBy(x => x).ToArray() });
            await _db.SaveChangesAsync(token);
            return accounts.OrderBy(a => a.Code).Select(a => new Ifrs18AccountMapping(
                a.Id, a.Code, a.Name, a.Type.ToString(),
                current.TryGetValue(a.Id, out var category) ? category : null)).ToArray();
        }, ct);
    }

    public async Task<Ifrs18ProfitOrLossPresentation> GetPresentationAsync(
        Guid companyId, DateTime from, DateTime to, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || from == default || to == default || to.Date < from.Date ||
            (to.Date - from.Date).TotalDays > 3660)
            throw new InvalidOperationException("A valid reporting period of no more than ten years is required.");
        var company = await _db.Companies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == companyId, ct)
            ?? throw new InvalidOperationException("Company not found in the selected tenant context.");
        var accounts = await GetProfitAndLossAccounts(companyId, ct);
        var saved = await ReadMappings(companyId, ct);
        var start = ReportingDates.StartInclusive(from);
        var end = ReportingDates.EndExclusive(to);
        var ids = accounts.Select(x => x.Id).ToArray();
        var movements = await _db.JournalLines.AsNoTracking()
            .Where(l => ids.Contains(l.GlAccountId) && l.JournalEntry!.CompanyId == companyId &&
                (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
                l.JournalEntry.EntryDate >= start && l.JournalEntry.EntryDate < end)
            .GroupBy(l => l.GlAccountId)
            .Select(g => new { AccountId = g.Key, Debit = g.Sum(x => x.BaseDebit), Credit = g.Sum(x => x.BaseCredit) })
            .ToListAsync(ct);
        var movementByAccount = movements.ToDictionary(x => x.AccountId, x => x);
        var categoryTotals = Ifrs18PresentationCategories.All.ToDictionary(x => x, _ => 0m);
        foreach (var account in accounts)
        {
            if (!saved.TryGetValue(account.Id, out var category)) continue;
            movementByAccount.TryGetValue(account.Id, out var movement);
            var debit = movement?.Debit ?? 0m;
            var credit = movement?.Credit ?? 0m;
            var contribution = account.Type == GlAccountType.Income ? credit - debit : credit - debit;
            categoryTotals[category] += contribution;
        }

        var unmapped = accounts.Where(x => !saved.ContainsKey(x.Id)).OrderBy(x => x.Code)
            .Select(x => new Ifrs18AccountMapping(x.Id, x.Code, x.Name, x.Type.ToString(), null)).ToArray();
        decimal Sum(params string[] categories) => categories.Sum(x => categoryTotals[x]);
        var operating = Sum(Ifrs18PresentationCategories.Operating);
        var beforeFinancingAndTax = Sum(Ifrs18PresentationCategories.Operating, Ifrs18PresentationCategories.Investing);
        var beforeTax = Sum(Ifrs18PresentationCategories.Operating, Ifrs18PresentationCategories.Investing, Ifrs18PresentationCategories.Financing);
        var continuing = beforeTax + Sum(Ifrs18PresentationCategories.IncomeTax);
        var discontinued = Sum(Ifrs18PresentationCategories.DiscontinuedOperations);
        var profitOrLoss = continuing + discontinued;
        var complete = unmapped.Length == 0;
        return new Ifrs18ProfitOrLossPresentation(companyId, from.Date, to.Date, company.FunctionalCurrency,
            categoryTotals.OrderBy(x => x.Key).Select(x => new Ifrs18PresentationLine(x.Key, x.Value)).ToArray(),
            operating, beforeFinancingAndTax, beforeTax, continuing, discontinued, profitOrLoss,
            accounts.Count, accounts.Count - unmapped.Length, unmapped, complete,
            complete ? "Mapped; accounting-policy and framework validation still required" : "Incomplete; classify every income and expense account");
    }

    private async Task<List<GlAccount>> GetProfitAndLossAccounts(Guid companyId, CancellationToken ct) =>
        await _db.GlAccounts.AsNoTracking().Where(a => a.CompanyId == companyId &&
            (a.Type == GlAccountType.Income || a.Type == GlAccountType.Expense)).ToListAsync(ct);

    private async Task<Dictionary<Guid, string>> ReadMappings(Guid companyId, CancellationToken ct)
    {
        var setting = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Key == SettingsKey, ct);
        var mappings = setting == null ? new Dictionary<Guid, string>() : Deserialize(setting.Value);
        return mappings.Where(x => Ifrs18PresentationCategories.All.Contains(x.Value))
            .ToDictionary(x => x.Key, x => x.Value);
    }

    private static Dictionary<Guid, string> Deserialize(string value) =>
        JsonSerializer.Deserialize<Dictionary<Guid, string>>(value, JsonOptions)
        ?? throw new InvalidOperationException("Stored IFRS 18 account mappings are invalid.");
}
