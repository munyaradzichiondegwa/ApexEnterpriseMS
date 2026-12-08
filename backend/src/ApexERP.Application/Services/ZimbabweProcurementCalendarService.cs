using System.Text.Json;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record ZimbabwePublicHoliday(DateOnly Date, string Name, string SourceReference);

public sealed class ZimbabweProcurementHolidayCalendar
{
    public int Year { get; set; }
    public int Version { get; set; }
    public string Status { get; set; } = "Draft";
    public string SourceReference { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public bool CompletenessAttested { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public List<ZimbabwePublicHoliday> Holidays { get; set; } = new();
}

public sealed record ZimbabweProcurementCalendarVersion(int Year, int Version);
public sealed record ZimbabweProcurementDeadline(DateOnly MinimumClosingDate, int MinimumWorkingDays,
    IReadOnlyList<ZimbabweProcurementCalendarVersion> CalendarVersions);

public static class ZimbabweProcurementWorkingDayCalculator
{
    public static DateOnly AddWorkingDays(DateOnly triggeringDate, int workingDays,
        IReadOnlyDictionary<int, IReadOnlyCollection<DateOnly>> holidaysByYear)
    {
        if (workingDays < 1) throw new ArgumentOutOfRangeException(nameof(workingDays));
        var date = triggeringDate;
        var remaining = workingDays;
        while (remaining > 0)
        {
            date = date.AddDays(1); // Interpretation Act [Chapter 1:01], section 33(2).
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            if (!holidaysByYear.TryGetValue(date.Year, out var holidays))
                throw new InvalidOperationException($"No complete public-holiday calendar is available for {date.Year}.");
            if (holidays.Contains(date)) continue;
            remaining--;
        }
        return date;
    }
}

/// <summary>
/// Versioned, maker-checker-controlled Zimbabwe holiday calendars. Calendars are stored as
/// immutable versioned CompanySettings documents to avoid introducing a parallel calendar table.
/// An approved version is never edited; corrections require a higher version.
/// </summary>
public sealed class ZimbabweProcurementCalendarService
{
    public const string CalendarKeyPrefix = "procurement.calendar.zw:";
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    public ZimbabweProcurementCalendarService(ApexErpDbContext db, AuditService? audit = null)
    {
        _db = db;
        _audit = audit ?? new AuditService(db);
    }

    public async Task<ZimbabweProcurementHolidayCalendar> CreateDraftAsync(Guid companyId, int year, int version,
        string sourceReference, string sourceUrl, bool completenessAttested,
        IReadOnlyCollection<ZimbabwePublicHoliday> holidays, Guid actorId, CancellationToken ct = default)
    {
        if (year is < 2020 or > 2100) throw new InvalidOperationException("Calendar year must be between 2020 and 2100.");
        if (version < 1) throw new InvalidOperationException("Calendar version must be positive.");
        if (string.IsNullOrWhiteSpace(sourceReference)) throw new InvalidOperationException("A Gazette or statutory source reference is required.");
        if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var sourceUri) || sourceUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("The calendar source must be an HTTPS URL.");
        if (!completenessAttested) throw new InvalidOperationException("The calendar creator must attest that all applicable national public holidays for the year have been included.");
        if (holidays == null || holidays.Count == 0 || holidays.Count > 60)
            throw new InvalidOperationException("A calendar must contain between 1 and 60 sourced holiday dates.");
        if (holidays.Any(h => h.Date.Year != year || string.IsNullOrWhiteSpace(h.Name) || string.IsNullOrWhiteSpace(h.SourceReference)))
            throw new InvalidOperationException("Every holiday must have a date within the calendar year, a name and a source reference.");
        if (holidays.Select(h => h.Date).Distinct().Count() != holidays.Count)
            throw new InvalidOperationException("Duplicate public-holiday dates are not permitted.");

        var key = GetKey(year, version);
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-calendar:{companyId:N}:{year}", token);
            if (await _db.CompanySettings.AnyAsync(x => x.CompanyId == companyId && x.Key == key, token))
                throw new InvalidOperationException("That calendar version already exists. Create a higher version instead.");
            var calendar = new ZimbabweProcurementHolidayCalendar
            {
                Year = year, Version = version, SourceReference = sourceReference.Trim(),
                SourceUrl = sourceUrl, CompletenessAttested = true, CreatedBy = actorId,
                CreatedAt = DateTime.UtcNow, Holidays = holidays.OrderBy(x => x.Date).ToList()
            };
            var setting = new CompanySetting
            {
                CompanyId = companyId, Key = key, Value = JsonSerializer.Serialize(calendar), CreatedBy = actorId
            };
            _db.CompanySettings.Add(setting);
            _audit.Record(companyId, actorId, "ProcurementCalendar.DraftCreated", "PublicSector",
                nameof(CompanySetting), setting.Id, null,
                new { calendar.Year, calendar.Version, calendar.SourceReference, HolidayCount = calendar.Holidays.Count });
            await _db.SaveChangesAsync(token);
            return calendar;
        }, ct);
    }

    /// <summary>Creates the sourced 2026 calendar draft. A different authorised user must approve it.</summary>
    public Task<ZimbabweProcurementHolidayCalendar> Create2026DraftAsync(Guid companyId, Guid actorId, CancellationToken ct = default)
    {
        const string gn = "General Notice 1361 of 2025";
        const string si = "S.I. 148 of 2026 (https://veritaszim.net/node/8080)";
        var holidays = new[]
        {
            new ZimbabwePublicHoliday(new DateOnly(2026, 1, 1), "New Year's Day", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 2, 21), "National Youth Day", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 4, 3), "Good Friday", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 4, 4), "Easter Saturday", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 4, 5), "Easter Sunday", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 4, 6), "Easter Monday", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 4, 18), "Independence Day", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 5, 1), "Workers' Day", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 5, 25), "Africa Day", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 8, 10), "Heroes' Day", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 8, 11), "Defence Forces National Day", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 9, 15), "Munhumutapa Day", si),
            new ZimbabwePublicHoliday(new DateOnly(2026, 12, 22), "National Unity Day", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 12, 25), "Christmas Day", gn),
            new ZimbabwePublicHoliday(new DateOnly(2026, 12, 26), "Boxing Day", gn)
        };
        return CreateDraftAsync(companyId, 2026, 1, $"{gn}; {si}",
            "https://zimlii.org/akn/zw/act/si/2025/74/eng%402025-07-18/source.pdf",
            true, holidays, actorId, ct);
    }

    public async Task<ZimbabweProcurementHolidayCalendar> ApproveAsync(Guid companyId, int year, int version,
        Guid actorId, CancellationToken ct = default)
    {
        var key = GetKey(year, version);
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-calendar:{companyId:N}:{year}", token);
            var row = await _db.CompanySettings.FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Key == key, token)
                ?? throw new InvalidOperationException("Procurement calendar draft not found.");
            var calendar = JsonSerializer.Deserialize<ZimbabweProcurementHolidayCalendar>(row.Value)
                ?? throw new InvalidOperationException("Procurement calendar document is invalid.");
            if (calendar.Status != "Draft") throw new InvalidOperationException("Only a draft calendar can be approved.");
            if (calendar.CreatedBy == actorId) throw new InvalidOperationException("The calendar creator cannot approve their own calendar.");
            if (!calendar.CompletenessAttested || calendar.Holidays.Count == 0)
                throw new InvalidOperationException("The calendar is not complete and cannot be approved.");
            calendar.Status = "Approved";
            calendar.ApprovedBy = actorId;
            calendar.ApprovedAt = DateTime.UtcNow;
            row.Value = JsonSerializer.Serialize(calendar);
            row.UpdatedBy = actorId;
            row.UpdatedAt = calendar.ApprovedAt;
            _audit.Record(companyId, actorId, "ProcurementCalendar.Approved", "PublicSector",
                nameof(CompanySetting), row.Id, new { Status = "Draft" },
                new { calendar.Year, calendar.Version, calendar.Status, calendar.CreatedBy, calendar.ApprovedBy, calendar.ApprovedAt });
            await _db.SaveChangesAsync(token);
            return calendar;
        }, ct);
    }

    public async Task<IReadOnlyList<ZimbabweProcurementHolidayCalendar>> ListAsync(Guid companyId, CancellationToken ct = default)
    {
        var rows = await _db.CompanySettings.Where(x => x.CompanyId == companyId && x.Key.StartsWith(CalendarKeyPrefix))
            .OrderBy(x => x.Key).ToListAsync(ct);
        return rows.Select(x => JsonSerializer.Deserialize<ZimbabweProcurementHolidayCalendar>(x.Value))
            .Where(x => x != null).Cast<ZimbabweProcurementHolidayCalendar>().ToList();
    }

    public async Task<ZimbabweProcurementDeadline> CalculateCompetitiveBiddingDeadlineAsync(Guid companyId,
        DateOnly gazettePublicationDate, string procurementScope, CancellationToken ct = default)
    {
        var requiredDays = procurementScope switch
        {
            "NationalOnly" => 20,
            "NationalAndInternational" => 40,
            _ => throw new InvalidOperationException("Procurement scope must be NationalOnly or NationalAndInternational.")
        };
        return await CalculateMinimumPeriodAsync(companyId, gazettePublicationDate, requiredDays, ct);
    }

    public Task<ZimbabweProcurementDeadline> CalculatePrequalificationDeadlineAsync(Guid companyId,
        DateOnly gazettePublicationDate, CancellationToken ct = default) =>
        CalculateMinimumPeriodAsync(companyId, gazettePublicationDate, 15, ct);

    /// <summary>Calculates a method-specific minimum period against the latest approved company calendars.</summary>
    public Task<ZimbabweProcurementDeadline> CalculateMethodSpecificDeadlineAsync(Guid companyId,
        DateOnly gazettePublicationDate, int minimumWorkingDays, CancellationToken ct = default)
    {
        if (minimumWorkingDays is < 1 or > 365)
            throw new InvalidOperationException("A procurement method must specify between 1 and 365 minimum working days.");
        return CalculateMinimumPeriodAsync(companyId, gazettePublicationDate, minimumWorkingDays, ct);
    }

    private async Task<ZimbabweProcurementDeadline> CalculateMinimumPeriodAsync(Guid companyId,
        DateOnly triggeringDate, int requiredDays, CancellationToken ct)
    {
        var calendars = await GetLatestApprovedCalendarsAsync(companyId, ct);
        var holidaysByYear = calendars.ToDictionary(
            x => x.Key,
            x => (IReadOnlyCollection<DateOnly>)x.Value.Holidays.Select(h => h.Date).ToHashSet());
        DateOnly minimumClosingDate;
        try
        {
            minimumClosingDate = ZimbabweProcurementWorkingDayCalculator.AddWorkingDays(
                triggeringDate, requiredDays, holidaysByYear);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException($"Deadline calculation is blocked: {ex.Message}", ex);
        }

        var usedYears = new HashSet<int>();
        for (var date = triggeringDate.AddDays(1); date <= minimumClosingDate; date = date.AddDays(1))
            if (date.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
                usedYears.Add(date.Year);
        var usedVersions = usedYears.OrderBy(year => year)
            .Select(year => new ZimbabweProcurementCalendarVersion(year, calendars[year].Version))
            .ToList();
        return new ZimbabweProcurementDeadline(minimumClosingDate, requiredDays, usedVersions);
    }

    /// <summary>Calculates a statutory working-day period using the latest approved,
    /// versioned Zimbabwe holiday calendars and returns the exact versions used.</summary>
    public Task<ZimbabweProcurementDeadline> CalculateWorkingDayDeadlineAsync(Guid companyId,
        DateOnly triggeringDate, int requiredWorkingDays, CancellationToken ct = default)
    {
        if (requiredWorkingDays < 1)
            throw new InvalidOperationException("The statutory working-day period must be positive.");
        return CalculateMinimumPeriodAsync(companyId, triggeringDate, requiredWorkingDays, ct);
    }

    public async Task EnsureWorkingClosingDateAsync(Guid companyId, DateOnly closingDate, CancellationToken ct = default)
    {
        if (closingDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            throw new InvalidOperationException("The bid closing date must be a working day.");
        var calendars = await GetLatestApprovedCalendarsAsync(companyId, ct);
        if (!calendars.TryGetValue(closingDate.Year, out var calendar))
            throw new InvalidOperationException($"No approved, complete Zimbabwe public-holiday calendar is available for {closingDate.Year}; deadline validation is blocked.");
        if (calendar.Holidays.Any(h => h.Date == closingDate))
            throw new InvalidOperationException("The bid closing date falls on a Zimbabwe public holiday.");
    }

    private async Task<Dictionary<int, ZimbabweProcurementHolidayCalendar>> GetLatestApprovedCalendarsAsync(Guid companyId, CancellationToken ct)
    {
        var rows = await _db.CompanySettings.Where(x => x.CompanyId == companyId && x.Key.StartsWith(CalendarKeyPrefix)).ToListAsync(ct);
        return rows.Select(x => JsonSerializer.Deserialize<ZimbabweProcurementHolidayCalendar>(x.Value))
            .Where(x => x != null && x.Status == "Approved" && x.CompletenessAttested)
            .Cast<ZimbabweProcurementHolidayCalendar>()
            .GroupBy(x => x.Year).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Version).First());
    }

    private static string GetKey(int year, int version) => $"{CalendarKeyPrefix}{year}:{version:D4}";
}
