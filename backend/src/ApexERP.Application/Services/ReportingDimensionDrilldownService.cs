using ApexERP.Domain.Common;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record ReportingDimensionDrilldownRow(
    DateTime Month, Guid AccountId, string AccountCode, string AccountName,
    string JournalSource, string Currency, decimal Debit, decimal Credit, decimal Net,
    int JournalCount, int LineCount)
{
    public IReadOnlyList<Guid> SourceJournalIds { get; init; } = Array.Empty<Guid>();
}

public sealed record ReportingDimensionDrilldownResult(
    Guid CompanyId, string DimensionType, Guid DimensionId, DateTime PeriodStart, DateTime PeriodEnd,
    string FunctionalCurrency, decimal TotalDebit, decimal TotalCredit, decimal TotalNet,
    IReadOnlyList<ReportingDimensionDrilldownRow> Rows);

/// <summary>
/// Company-scoped, posted-ledger drill-down for branch, cost centre, segment, project, fund-centre and grant
/// dimensions. It returns the journal/account evidence behind a reporting dimension; it does
/// not substitute for a source-subledger reconciliation or infer missing dimension allocations.
/// </summary>
public sealed class ReportingDimensionDrilldownService
{
    private readonly ApexErpDbContext _db;

    public ReportingDimensionDrilldownService(ApexErpDbContext db) => _db = db;

    public async Task<ReportingDimensionDrilldownResult> GetAsync(
        Guid companyId, string dimensionType, Guid dimensionId,
        DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || dimensionId == Guid.Empty ||
            periodStart == default || periodEnd == default || periodStart.Date > periodEnd.Date ||
            (periodEnd.Date - periodStart.Date).TotalDays > 3660)
            throw new ArgumentException("A company, dimension, and valid reporting period of no more than ten years are required.");

        if (string.IsNullOrWhiteSpace(dimensionType))
            throw new ArgumentException("A supported reporting dimension type is required.", nameof(dimensionType));
        if (_db.CurrentCompanyId.HasValue && _db.CurrentCompanyId.Value != companyId)
            throw new InvalidOperationException("Dimension reporting is restricted to the authenticated legal company.");

        var kind = dimensionType.Trim().ToLowerInvariant();
        var costCentreIds = new List<Guid>();
        switch (kind)
        {
            case "cost-centre":
                if (!await _db.CostCentres.AnyAsync(x => x.Id == dimensionId && x.CompanyId == companyId, ct))
                    throw new InvalidOperationException("The cost centre was not found in the authenticated company.");
                costCentreIds.Add(dimensionId);
                break;
            case "segment":
                if (!await _db.Segments.AnyAsync(x => x.Id == dimensionId && x.CompanyId == companyId, ct))
                    throw new InvalidOperationException("The segment was not found in the authenticated company.");
                costCentreIds = await _db.CostCentres.Where(x => x.CompanyId == companyId && x.SegmentId == dimensionId)
                    .Select(x => x.Id).ToListAsync(ct);
                break;
            case "branch":
                if (!await _db.OrganisationalBranches.AnyAsync(x => x.Id == dimensionId && x.CompanyId == companyId, ct))
                    throw new InvalidOperationException("The branch was not found in the authenticated company.");
                costCentreIds = await _db.CostCentres.Where(x => x.CompanyId == companyId && x.BranchId == dimensionId)
                    .Select(x => x.Id).ToListAsync(ct);
                break;
            case "fund-centre":
                if (!await _db.FundCentres.AnyAsync(x => x.Id == dimensionId && x.CompanyId == companyId, ct))
                    throw new InvalidOperationException("The fund centre was not found in the authenticated company.");
                break;
            case "project":
                if (!await _db.Projects.AnyAsync(x => x.Id == dimensionId && x.CompanyId == companyId, ct))
                    throw new InvalidOperationException("The project was not found in the authenticated company.");
                break;
            case "grant":
                if (!await _db.Grants.AnyAsync(x => x.Id == dimensionId && x.CompanyId == companyId, ct))
                    throw new InvalidOperationException("The grant was not found in the authenticated company.");
                break;
            default:
                throw new ArgumentException("Dimension type must be branch, cost-centre, segment, project, fund-centre or grant.");
        }

        var endExclusive = ReportingDates.EndExclusive(periodEnd);
        var companyAccountIds = await _db.GlAccounts.Where(x => x.CompanyId == companyId)
            .Select(x => x.Id).ToListAsync(ct);
        var movementAccountIds = await _db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntry!.CompanyId == companyId &&
                (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed) &&
                line.JournalEntry.Source != JournalSource.YearEnd &&
                line.JournalEntry.EntryDate >= ReportingDates.StartInclusive(periodStart) &&
                line.JournalEntry.EntryDate < endExclusive)
            .Select(line => line.GlAccountId).Distinct().ToListAsync(ct);
        var allowedAccountIds = companyAccountIds.ToHashSet();
        if (movementAccountIds.Any(id => !allowedAccountIds.Contains(id)))
            throw new InvalidOperationException("Dimensional reporting found posted ledger account references outside the company's chart of accounts; the report is blocked.");

        var lines = from line in _db.JournalLines.AsNoTracking()
                    join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                    join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
                    where journal.CompanyId == companyId && account.CompanyId == companyId &&
                        (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                        journal.Source != JournalSource.YearEnd &&
                        journal.EntryDate >= ReportingDates.StartInclusive(periodStart) && journal.EntryDate < endExclusive
                    select new { line, journal, account };

        lines = kind switch
        {
            "cost-centre" or "segment" or "branch" => lines.Where(x => x.line.CostCentreId.HasValue && costCentreIds.Contains(x.line.CostCentreId.Value)),
            "fund-centre" => lines.Where(x => x.line.FundCentreId == dimensionId),
            "project" => lines.Where(x => x.line.ProjectId == dimensionId),
            "grant" => lines.Where(x => x.line.GrantId == dimensionId),
            _ => lines
        };

        var groupedRows = await lines
            .GroupBy(x => new
            {
                x.journal.EntryDate.Year,
                x.journal.EntryDate.Month,
                x.account.Id,
                x.account.Code,
                x.account.Name,
                x.journal.Source,
                x.line.Currency
            })
            .Select(g => new
            {
                g.Key.Year, g.Key.Month, g.Key.Id, g.Key.Code, g.Key.Name,
                g.Key.Source, g.Key.Currency,
                Debit = g.Sum(x => x.line.BaseDebit),
                Credit = g.Sum(x => x.line.BaseCredit),
                Net = g.Sum(x => x.line.BaseDebit - x.line.BaseCredit),
                JournalCount = g.Select(x => x.journal.Id).Distinct().Count(),
                LineCount = g.Count()
            }).ToListAsync(ct);
        // Return the exact journal identities behind each monthly/account/source/currency
        // aggregate so reviewers can navigate from a dimensional KPI to its ledger evidence.
        var sourceLinks = await lines.Select(x => new
        {
            x.journal.EntryDate.Year, x.journal.EntryDate.Month, AccountId = x.account.Id,
            Source = x.journal.Source, x.line.Currency, JournalId = x.journal.Id
        }).Distinct().ToListAsync(ct);
        var sourceIdsByRow = sourceLinks.GroupBy(x =>
                (x.Year, x.Month, x.AccountId, x.Source, x.Currency))
            .ToDictionary(x => x.Key,
                x => (IReadOnlyList<Guid>)x.Select(y => y.JournalId).Distinct().OrderBy(y => y).ToList());
        var rows = groupedRows.Select(x => new ReportingDimensionDrilldownRow(
                new DateTime(x.Year, x.Month, 1), x.Id, x.Code, x.Name, x.Source.ToString(),
                x.Currency, x.Debit, x.Credit, x.Net, x.JournalCount, x.LineCount)
            {
                SourceJournalIds = sourceIdsByRow.GetValueOrDefault(
                    (x.Year, x.Month, x.Id, x.Source, x.Currency), Array.Empty<Guid>())
            })
            .OrderBy(x => x.Month).ThenBy(x => x.AccountCode).ThenBy(x => x.JournalSource).ToList();

        var company = await _db.Companies.AsNoTracking().FirstAsync(x => x.Id == companyId, ct);
        return new ReportingDimensionDrilldownResult(companyId, kind, dimensionId, periodStart.Date, periodEnd.Date,
            company.FunctionalCurrency, rows.Sum(x => x.Debit), rows.Sum(x => x.Credit),
            rows.Sum(x => x.Net), rows);
    }
}
