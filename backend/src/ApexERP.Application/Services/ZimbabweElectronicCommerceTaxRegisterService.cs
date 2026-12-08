using System.Text;
using System.Text.Json;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record ZimbabweEcotOperatorRequest(
    string OperatorLegalName,
    string DomicileCountryCode,
    string? OperatorTin,
    ZimbabweDigitalOperatorKind OperatorKind,
    string OperatorIdentityEvidenceReference);

public sealed record ZimbabweEcotRepresentativeAppointmentRequest(
    string RepresentativeName,
    string RepresentativeTin,
    string RepresentativeCountryCode,
    DateTime AppointedAt,
    string AppointmentReference,
    string AppointmentEvidenceReference,
    DateTime NotifiedToZimraAt,
    string ZimraNotificationReference,
    string ZimraNotificationEvidenceReference);

public sealed record ZimbabweEcotRevenueRequest(
    string SourceReference,
    DateTime RevenueDate,
    string CustomerName,
    string CustomerCountryCode,
    decimal GrossRevenue,
    string Currency,
    bool ExcludedByIncomeTaxActSection12,
    string? ExclusionLegalReference,
    string EvidenceReference);

public sealed record ZimbabweEcotQuarterlySummary(
    Guid OperatorId,
    string OperatorLegalName,
    string OperatorTin,
    string RepresentativeName,
    string RepresentativeTin,
    int TaxYear,
    int Quarter,
    DateTime PeriodStartInclusive,
    DateTime PeriodEndExclusive,
    DateTime ReturnDueDate,
    DateTime PaymentDueDate,
    string Currency,
    decimal GrossRevenue,
    decimal TaxableGrossRevenue,
    decimal ExcludedRevenue,
    decimal LegacyRevenuePendingReview,
    decimal TaxAmount,
    int RevenueCount,
    int TaxableRecordCount,
    int ExcludedRecordCount,
    int LegacyReviewCount,
    IReadOnlyList<string> PreparationBlockers,
    IReadOnlyList<ZimbabweElectronicCommerceRevenueRecord> Records);

public sealed record ZimbabweEcotRevenueReversalRequest(
    string ReversalSourceReference, string Reason, string EvidenceReference);
public sealed record ZimbabweEcotFilingPreparationRequest(int TaxYear, int Quarter, int ReturnVersion);
public sealed record ZimbabweEcotFilingSubmissionRequest(DateTime SubmittedAt, string SubmissionReference, string EvidenceReference);
public sealed record ZimbabweEcotFilingAcknowledgementRequest(DateTime AcknowledgedAt, bool Accepted, string AcknowledgementReference, string EvidenceReference);
public sealed record ZimbabweEcotFilingPaymentRequest(DateTime PaidAt, string PaymentReference, decimal Amount, string Currency, string EvidenceReference);

/// <summary>
/// Company-scoped operator-level 5% ECOT register. The non-resident operator remains the
/// statutory taxpayer; this service does not create customer surcharges or DSWT deductions.
/// </summary>
public sealed class ZimbabweElectronicCommerceTaxRegisterService
{
    private static readonly DateTime EffectiveFrom = new(2026, 1, 1);
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    public ZimbabweElectronicCommerceTaxRegisterService(ApexErpDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<ZimbabweElectronicCommerceOperator> CreateOperatorAsync(
        Guid companyId, ZimbabweEcotOperatorRequest request, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("A company is required.", nameof(companyId));
        var name = Required(request.OperatorLegalName, "The foreign operator's legal name is required.");
        var country = CountryCode(request.DomicileCountryCode, "The operator domicile country code is invalid.");
        if (country == "ZW")
            throw new InvalidOperationException("ECOT operator profiles are for operators domiciled outside Zimbabwe.");
        if (request.OperatorKind == ZimbabweDigitalOperatorKind.Other)
            throw new InvalidOperationException("Only foreign electronic-commerce operators and satellite broadcasting services fall within this ECOT register.");
        var operatorTin = Required(request.OperatorTin, "The foreign operator's ZIMRA TIN is required.");
        var operatorEvidence = Required(request.OperatorIdentityEvidenceReference,
            "Documentary evidence of the foreign operator's legal identity and domicile is required.");
        if (operatorTin.Length > 40)
            throw new ArgumentException("The operator TIN cannot exceed 40 characters.", nameof(request));

        var duplicate = await _db.ZimbabweElectronicCommerceOperators.AnyAsync(x =>
            x.CompanyId == companyId && x.OperatorLegalName == name &&
            x.DomicileCountryCode == country, ct);
        if (duplicate)
            throw new InvalidOperationException("This foreign operator already has a profile in the company.");

        var operatorProfile = new ZimbabweElectronicCommerceOperator
        {
            CompanyId = companyId,
            OperatorLegalName = name,
            DomicileCountryCode = country,
            OperatorTin = operatorTin,
            OperatorIdentityEvidenceReference = operatorEvidence,
            OperatorKind = request.OperatorKind,
            Status = ZimbabweEcotOperatorStatus.Draft,
            CreatedBy = _db.CurrentUserId
        };
        _db.ZimbabweElectronicCommerceOperators.Add(operatorProfile);
        _audit.Record(companyId, _db.CurrentUserId, "ZimbabweEcot.OperatorCreated", "Tax",
            nameof(ZimbabweElectronicCommerceOperator), operatorProfile.Id, null,
            new { operatorProfile.OperatorLegalName, operatorProfile.DomicileCountryCode,
                operatorProfile.OperatorKind, operatorProfile.OperatorTin,
                operatorProfile.OperatorIdentityEvidenceReference, StatutoryTaxpayer = "Foreign operator" });
        await _db.SaveChangesAsync(ct);
        return operatorProfile;
    }

    public async Task<ZimbabweElectronicCommerceOperator> RecordRepresentativeAppointmentAsync(
        Guid companyId, Guid operatorId, ZimbabweEcotRepresentativeAppointmentRequest request,
        CancellationToken ct = default)
    {
        var item = await FindOperatorAsync(companyId, operatorId, ct);
        if (item.Status is ZimbabweEcotOperatorStatus.Closed or ZimbabweEcotOperatorStatus.Suspended)
            throw new InvalidOperationException("A closed or suspended operator profile cannot be activated.");
        var appointedAt = DateTime.SpecifyKind(request.AppointedAt, DateTimeKind.Utc);
        var notifiedAt = DateTime.SpecifyKind(request.NotifiedToZimraAt, DateTimeKind.Utc);
        var representative = Required(request.RepresentativeName, "A Zimbabwe-resident representative taxpayer is required.");
        var tin = Required(request.RepresentativeTin, "The representative taxpayer's TIN is required.");
        var country = CountryCode(request.RepresentativeCountryCode, "The representative country code is invalid.");
        if (country != "ZW")
            throw new InvalidOperationException("Income Tax Act section 12A requires the representative taxpayer to be domiciled in Zimbabwe.");
        if (request.AppointedAt == default || request.NotifiedToZimraAt == default ||
            notifiedAt < appointedAt)
            throw new ArgumentException("The appointment and subsequent written ZIMRA notification dates are required.");
        var appointmentRef = Required(request.AppointmentReference, "The representative appointment reference is required.");
        var appointmentEvidence = Required(request.AppointmentEvidenceReference, "Evidence of appointment is required.");
        var notificationRef = Required(request.ZimraNotificationReference, "The written ZIMRA notification reference is required.");
        var notificationEvidence = Required(request.ZimraNotificationEvidenceReference, "Evidence of written ZIMRA notification is required.");
        if (item.FirstQualifyingRevenueDate.HasValue &&
            appointedAt.Date > item.FirstQualifyingRevenueDate.Value.Date.AddDays(30))
            throw new InvalidOperationException("The appointment date is more than 30 days after the first qualifying revenue date. Record the late appointment through a separately reviewed tax-compliance exception; do not mark the operator compliant.");

        var before = new
        {
            item.ResidentRepresentativeName, item.ResidentRepresentativeTin, item.RepresentativeCountryCode,
            item.RepresentativeAppointedAt, item.AppointmentReference, item.AppointmentEvidenceReference,
            item.ZimraNotifiedAt, item.ZimraNotificationReference, item.ZimraNotificationEvidenceReference, item.Status
        };
        item.ResidentRepresentativeName = representative;
        item.ResidentRepresentativeTin = tin;
        item.RepresentativeCountryCode = country;
        item.RepresentativeAppointedAt = appointedAt;
        item.AppointmentReference = appointmentRef;
        item.AppointmentEvidenceReference = appointmentEvidence;
        item.ZimraNotifiedAt = notifiedAt;
        item.ZimraNotificationReference = notificationRef;
        item.ZimraNotificationEvidenceReference = notificationEvidence;
        item.Status = ZimbabweEcotOperatorStatus.Active;
        _audit.Record(companyId, _db.CurrentUserId, "ZimbabweEcot.RepresentativeAppointed", "Tax",
            nameof(ZimbabweElectronicCommerceOperator), item.Id, before,
            new { item.ResidentRepresentativeName, item.ResidentRepresentativeTin, item.RepresentativeCountryCode,
                item.RepresentativeAppointedAt, item.AppointmentReference, item.AppointmentEvidenceReference,
                item.ZimraNotifiedAt, item.ZimraNotificationReference, item.ZimraNotificationEvidenceReference, item.Status });
        await _db.SaveChangesAsync(ct);
        return item;
    }

    public async Task<ZimbabweElectronicCommerceRevenueRecord> RecordRevenueAsync(
        Guid companyId, Guid operatorId, ZimbabweEcotRevenueRequest request,
        CancellationToken ct = default)
    {
        var item = await FindOperatorAsync(companyId, operatorId, ct);
        if (item.Status is ZimbabweEcotOperatorStatus.Closed or ZimbabweEcotOperatorStatus.Suspended)
            throw new InvalidOperationException("Revenue cannot be recorded against a closed or suspended operator profile.");
        var revenueDate = DateTime.SpecifyKind(request.RevenueDate.Date, DateTimeKind.Utc);
        var sourceReference = Required(request.SourceReference, "The source invoice or revenue reference is required.");
        var customer = Required(request.CustomerName, "The customer name is required.");
        var evidence = Required(request.EvidenceReference, "Source revenue evidence is required.");
        var customerCountry = CountryCode(request.CustomerCountryCode, "The customer country code is invalid.");
        if (request.RevenueDate == default || revenueDate.Date > DateTime.UtcNow.Date)
            throw new ArgumentException("A valid revenue date no later than today is required.", nameof(request));
        if (revenueDate.Date < new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc))
            throw new InvalidOperationException("Revenue before 1 December 2025 belongs to a prior statutory reporting cycle and requires a separately reviewed legacy assessment.");
        if (request.GrossRevenue <= 0m)
            throw new ArgumentOutOfRangeException(nameof(request.GrossRevenue), "Gross revenue must be positive.");
        if (!string.Equals(request.Currency?.Trim(), "USD", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("ECOT revenue is accepted in USD only until an approved and evidenced ZIMRA-compliant conversion policy is implemented.");
        if (request.ExcludedByIncomeTaxActSection12 && string.IsNullOrWhiteSpace(request.ExclusionLegalReference))
            throw new InvalidOperationException("A legal reference is required for a section 12 exclusion.");

        var duplicate = await _db.ZimbabweElectronicCommerceRevenueRecords.AnyAsync(x =>
            x.CompanyId == companyId && x.OperatorId == operatorId && x.SourceReference == sourceReference, ct);
        if (duplicate)
            throw new InvalidOperationException("This source revenue reference has already been recorded for the operator.");

        var customerResident = customerCountry == "ZW";
        var taxRequest = new ZimbabweElectronicCommerceTaxRequest(
            request.GrossRevenue, "USD", item.OperatorKind, true, customerResident,
            request.ExcludedByIncomeTaxActSection12);
        var evaluated = ZimbabweElectronicCommerceTaxEvaluator.Evaluate(taxRequest, revenueDate);
        var (taxYear, quarter) = GetTaxPeriod(revenueDate.Date);
        var legacyReview = revenueDate.Date < EffectiveFrom &&
            customerResident && !request.ExcludedByIncomeTaxActSection12 &&
            item.OperatorKind != ZimbabweDigitalOperatorKind.Other;
        var treatmentReason = legacyReview
            ? "Pre-2026 qualifying revenue requires a separately reviewed 2025 annual threshold assessment; no 2026 no-threshold calculation has been applied."
            : !customerResident
                ? "The customer is not resident in Zimbabwe; this revenue is outside the customer-residency scope."
                : request.ExcludedByIncomeTaxActSection12
                    ? "The revenue is excluded under the cited Income Tax Act section 12 basis."
                    : evaluated.Reason;
        var record = new ZimbabweElectronicCommerceRevenueRecord
        {
            CompanyId = companyId,
            OperatorId = item.Id,
            SourceReference = sourceReference,
            RevenueDate = revenueDate,
            CustomerName = customer,
            CustomerCountryCode = customerCountry,
            Currency = "USD",
            GrossRevenue = request.GrossRevenue,
            TaxableGrossRevenue = evaluated.Taxable ? evaluated.TaxableGrossRevenue : 0m,
            TaxRate = evaluated.Taxable ? evaluated.TaxRate : 0m,
            TaxLiability = evaluated.Taxable ? evaluated.TaxLiability : 0m,
            CustomerResidentInZimbabwe = customerResident,
            ExcludedByIncomeTaxActSection12 = request.ExcludedByIncomeTaxActSection12,
            ExclusionLegalReference = request.ExcludedByIncomeTaxActSection12 ? request.ExclusionLegalReference!.Trim() : null,
            RequiresLegacyThresholdReview = legacyReview,
            TaxTreatmentReason = treatmentReason,
            EvidenceReference = evidence,
            TaxYear = taxYear,
            TaxQuarter = quarter,
            Status = ZimbabweEcotRevenueStatus.Recorded,
            CreatedBy = _db.CurrentUserId
        };
        _db.ZimbabweElectronicCommerceRevenueRecords.Add(record);
        if (legacyReview)
            _audit.Record(companyId, _db.CurrentUserId, "ZimbabweEcot.LegacyThresholdReviewRequired", "Tax",
                nameof(ZimbabweElectronicCommerceRevenueRecord), record.Id, null,
                new { record.OperatorId, record.SourceReference, record.RevenueDate, record.GrossRevenue,
                    LegacyThreshold = 500000m, record.TaxTreatmentReason });
        else
            _audit.Record(companyId, _db.CurrentUserId, "ZimbabweEcot.RevenueRecorded", "Tax",
                nameof(ZimbabweElectronicCommerceRevenueRecord), record.Id, null,
                new { record.OperatorId, record.SourceReference, record.RevenueDate, record.GrossRevenue,
                    record.TaxableGrossRevenue, record.TaxRate, record.TaxLiability, record.TaxTreatmentReason });
        if (legacyReview && (!item.FirstQualifyingRevenueDate.HasValue ||
            revenueDate.Date < item.FirstQualifyingRevenueDate.Value.Date))
            item.FirstQualifyingRevenueDate = revenueDate.Date;
        else if (evaluated.Taxable && (!item.FirstQualifyingRevenueDate.HasValue ||
            revenueDate.Date < item.FirstQualifyingRevenueDate.Value.Date))
            item.FirstQualifyingRevenueDate = revenueDate.Date;
        await _db.SaveChangesAsync(ct);
        return record;
    }

    public async Task<ZimbabweElectronicCommerceRevenueRecord> ReverseRevenueAsync(
        Guid companyId, Guid operatorId, Guid revenueRecordId,
        ZimbabweEcotRevenueReversalRequest request, CancellationToken ct = default)
    {
        _ = await FindOperatorAsync(companyId, operatorId, ct);
        var original = await _db.ZimbabweElectronicCommerceRevenueRecords.FirstOrDefaultAsync(x =>
            x.Id == revenueRecordId && x.CompanyId == companyId && x.OperatorId == operatorId &&
            x.Status == ZimbabweEcotRevenueStatus.Recorded, ct)
            ?? throw new InvalidOperationException("Only an active revenue record belonging to this operator can be reversed.");
        var reversalReference = Required(request.ReversalSourceReference, "A unique reversal source reference is required.");
        var reason = Required(request.Reason, "A reason is required for the revenue reversal.");
        var evidence = Required(request.EvidenceReference, "Evidence supporting the reversal is required.");
        if (await _db.ZimbabweElectronicCommerceRevenueRecords.AnyAsync(x =>
            x.CompanyId == companyId && x.ReversalOfId == original.Id, ct))
            throw new InvalidOperationException("This ECOT revenue record already has a reversal.");
        if (await _db.ZimbabweElectronicCommerceRevenueRecords.AnyAsync(x =>
            x.CompanyId == companyId && x.OperatorId == operatorId &&
            x.SourceReference == reversalReference, ct))
            throw new InvalidOperationException("The reversal source reference has already been recorded.");

        var reversal = new ZimbabweElectronicCommerceRevenueRecord
        {
            CompanyId = companyId, OperatorId = operatorId,
            SourceReference = reversalReference, RevenueDate = original.RevenueDate,
            CustomerName = original.CustomerName, CustomerCountryCode = original.CustomerCountryCode,
            Currency = original.Currency, GrossRevenue = original.GrossRevenue,
            TaxableGrossRevenue = original.TaxableGrossRevenue, TaxRate = original.TaxRate,
            TaxLiability = original.TaxLiability,
            CustomerResidentInZimbabwe = original.CustomerResidentInZimbabwe,
            ExcludedByIncomeTaxActSection12 = original.ExcludedByIncomeTaxActSection12,
            ExclusionLegalReference = original.ExclusionLegalReference,
            RequiresLegacyThresholdReview = original.RequiresLegacyThresholdReview,
            TaxTreatmentReason = $"Reversal of {original.SourceReference}: {reason}",
            EvidenceReference = evidence, TaxYear = original.TaxYear, TaxQuarter = original.TaxQuarter,
            Status = ZimbabweEcotRevenueStatus.Reversed, ReversalOfId = original.Id,
            ReversalReason = reason, CreatedBy = _db.CurrentUserId
        };
        _db.ZimbabweElectronicCommerceRevenueRecords.Add(reversal);
        _audit.Record(companyId, _db.CurrentUserId, "ZimbabweEcot.RevenueReversed", "Tax",
            nameof(ZimbabweElectronicCommerceRevenueRecord), reversal.Id, null,
            new { OriginalRevenueRecordId = original.Id, OriginalSourceReference = original.SourceReference,
                ReversalSourceReference = reversal.SourceReference, reversal.ReversalReason,
                reversal.EvidenceReference, original.TaxYear, original.TaxQuarter });
        await _db.SaveChangesAsync(ct);
        return reversal;
    }

    public async Task<ZimbabweEcotQuarterlySummary> GenerateQuarterlySummaryAsync(
        Guid companyId, Guid operatorId, int taxYear, int quarter, CancellationToken ct = default)
    {
        var item = await FindOperatorAsync(companyId, operatorId, ct);
        var period = ZimbabweElectronicCommerceTaxCalendar.GetPeriod(taxYear, quarter);
        var reversedOriginalIds = await _db.ZimbabweElectronicCommerceRevenueRecords.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.OperatorId == operatorId &&
                x.Status == ZimbabweEcotRevenueStatus.Reversed && x.ReversalOfId.HasValue)
            .Select(x => x.ReversalOfId!.Value).ToListAsync(ct);
        var records = await _db.ZimbabweElectronicCommerceRevenueRecords.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.OperatorId == operatorId &&
                x.TaxYear == taxYear && x.TaxQuarter == quarter &&
                x.Status == ZimbabweEcotRevenueStatus.Recorded && !reversedOriginalIds.Contains(x.Id))
            .OrderBy(x => x.RevenueDate).ThenBy(x => x.SourceReference).ToListAsync(ct);
        var legacy = records.Where(x => x.RequiresLegacyThresholdReview).ToList();
        var taxable = records.Where(x => !x.RequiresLegacyThresholdReview && x.TaxLiability > 0m).ToList();
        var excluded = records.Where(x => !x.RequiresLegacyThresholdReview && x.TaxLiability == 0m).ToList();
        var blockers = new List<string>();
        if (item.Status != ZimbabweEcotOperatorStatus.Active)
            blockers.Add("The foreign operator profile is not active.");
        if (string.IsNullOrWhiteSpace(item.OperatorTin))
            blockers.Add("The foreign operator's ZIMRA TIN has not been recorded.");
        if (string.IsNullOrWhiteSpace(item.ResidentRepresentativeName) ||
            string.IsNullOrWhiteSpace(item.ResidentRepresentativeTin) ||
            item.RepresentativeCountryCode != "ZW" ||
            !item.RepresentativeAppointedAt.HasValue ||
            string.IsNullOrWhiteSpace(item.AppointmentEvidenceReference) ||
            !item.ZimraNotifiedAt.HasValue ||
            string.IsNullOrWhiteSpace(item.ZimraNotificationEvidenceReference))
            blockers.Add("The Zimbabwe-resident representative appointment and written ZIMRA notification evidence are incomplete.");
        if (legacy.Count > 0)
            blockers.Add("Pre-2026 revenue in this quarter requires a separately reviewed 2025 US$500,000 threshold assessment; it cannot be included automatically in the 2026 no-threshold return.");

        return new ZimbabweEcotQuarterlySummary(
            item.Id, item.OperatorLegalName, item.OperatorTin ?? string.Empty,
            item.ResidentRepresentativeName ?? string.Empty, item.ResidentRepresentativeTin ?? string.Empty,
            taxYear, quarter, DateTime.SpecifyKind(period.PeriodStartInclusive, DateTimeKind.Utc),
            DateTime.SpecifyKind(period.PeriodEndExclusive, DateTimeKind.Utc),
            DateTime.SpecifyKind(period.ReturnDueDate, DateTimeKind.Utc),
            DateTime.SpecifyKind(period.PaymentDueDate, DateTimeKind.Utc), "USD",
            records.Sum(x => x.GrossRevenue), taxable.Sum(x => x.TaxableGrossRevenue),
            excluded.Sum(x => x.GrossRevenue), legacy.Sum(x => x.GrossRevenue),
            taxable.Sum(x => x.TaxLiability), records.Count, taxable.Count, excluded.Count, legacy.Count,
            blockers, records);
    }

    public async Task<string> GenerateQuarterlyCsvAsync(
        Guid companyId, Guid operatorId, int taxYear, int quarter, CancellationToken ct = default)
    {
        var summary = await GenerateQuarterlySummaryAsync(companyId, operatorId, taxYear, quarter, ct);
        var csv = new StringBuilder();
        csv.AppendLine("Operator,OperatorTIN,TaxYear,Quarter,SourceReference,RevenueDate,Customer,CustomerCountry,Currency,GrossRevenue,TaxableGrossRevenue,TaxRate,TaxLiability,LegacyThresholdReview,EvidenceReference");
        foreach (var row in summary.Records)
        {
            csv.AppendLine(string.Join(",", new[]
            {
                Csv(summary.OperatorLegalName), Csv(summary.OperatorTin), summary.TaxYear.ToString(),
                summary.Quarter.ToString(), Csv(row.SourceReference), row.RevenueDate.ToString("yyyy-MM-dd"),
                Csv(row.CustomerName), Csv(row.CustomerCountryCode), Csv(row.Currency),
                row.GrossRevenue.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                row.TaxableGrossRevenue.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                row.TaxRate.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture),
                row.TaxLiability.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                row.RequiresLegacyThresholdReview.ToString(), Csv(row.EvidenceReference)
            }));
        }
        return csv.ToString();
    }

    public async Task<ZimbabweElectronicCommerceOperator?> GetOperatorAsync(
        Guid companyId, Guid operatorId, CancellationToken ct = default) =>
        await _db.ZimbabweElectronicCommerceOperators.AsNoTracking()
            .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == operatorId, ct);

    private async Task<ZimbabweElectronicCommerceOperator> FindOperatorAsync(
        Guid companyId, Guid operatorId, CancellationToken ct) =>
        await _db.ZimbabweElectronicCommerceOperators.FirstOrDefaultAsync(
            x => x.CompanyId == companyId && x.Id == operatorId, ct)
        ?? throw new InvalidOperationException("The foreign operator profile was not found in this company.");

    private static (int TaxYear, int Quarter) GetTaxPeriod(DateTime revenueDate)
    {
        var quarter = revenueDate.Month switch
        {
            12 or 1 or 2 => 1,
            3 or 4 or 5 => 2,
            6 or 7 or 8 => 3,
            _ => 4
        };
        var taxYear = revenueDate.Month == 12 ? revenueDate.Year + 1 : revenueDate.Year;
        return (taxYear, quarter);
    }

    private static string Required(string? value, string message)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException(message);
        return value.Trim();
    }

    private static string CountryCode(string? value, string message)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length != 2 ||
            value.Trim().Any(c => !char.IsAsciiLetter(c)))
            throw new ArgumentException(message);
        return value.Trim().ToUpperInvariant();
    }

    private static string Csv(string value) =>
        "\"" + (value ?? string.Empty).Replace("\"", "\"\"") + "\"";
}

/// <summary>Manual, evidence-backed quarterly ECOT filing workflow. No direct TaRMS API call is made.</summary>
public sealed class ZimbabweElectronicCommerceFilingWorkflowService
{
    private readonly ApexErpDbContext _db;
    private readonly ZimbabweElectronicCommerceTaxRegisterService _register;
    private readonly AuditService _audit;

    public ZimbabweElectronicCommerceFilingWorkflowService(
        ApexErpDbContext db, ZimbabweElectronicCommerceTaxRegisterService register, AuditService audit)
    {
        _db = db;
        _register = register;
        _audit = audit;
    }

    public Task<ZimbabweElectronicCommerceFiling> PrepareAsync(
        Guid companyId, Guid operatorId, ZimbabweEcotFilingPreparationRequest request,
        CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("A company is required.", nameof(companyId));
        if (request.ReturnVersion < 1) throw new ArgumentOutOfRangeException(nameof(request.ReturnVersion));
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync(
                $"ecot-filing:{companyId:N}:{operatorId:N}:{request.TaxYear}:{request.Quarter}:{request.ReturnVersion}", token);
            var summary = await _register.GenerateQuarterlySummaryAsync(
                companyId, operatorId, request.TaxYear, request.Quarter, token);
            if (summary.PreparationBlockers.Count > 0)
                throw new InvalidOperationException("The ECOT return cannot be prepared: " + string.Join(" ", summary.PreparationBlockers));
            var payload = JsonSerializer.Serialize(summary);
            var payloadHash = Sha256(payload);
            var idempotencyKey = Sha256(
                $"{companyId:N}|{operatorId:N}|{request.TaxYear}|{request.Quarter}|{request.ReturnVersion}|{payloadHash}");
            var existing = await _db.ZimbabweElectronicCommerceFilings.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.OperatorId == operatorId &&
                x.TaxYear == request.TaxYear && x.TaxQuarter == request.Quarter &&
                x.ReturnVersion == request.ReturnVersion, token);
            if (existing != null)
            {
                if (existing.PayloadSha256 != payloadHash)
                    throw new InvalidOperationException("This ECOT return version already has a different immutable snapshot. Prepare a new version after reviewing the source register.");
                return existing;
            }
            var filing = new ZimbabweElectronicCommerceFiling
            {
                CompanyId = companyId, OperatorId = operatorId,
                TaxYear = summary.TaxYear, TaxQuarter = summary.Quarter,
                ReturnVersion = request.ReturnVersion,
                OperatorLegalName = summary.OperatorLegalName, OperatorTin = summary.OperatorTin,
                RepresentativeName = summary.RepresentativeName, RepresentativeTin = summary.RepresentativeTin,
                Currency = summary.Currency, PeriodStartInclusive = summary.PeriodStartInclusive,
                PeriodEndExclusive = summary.PeriodEndExclusive, ReturnDueDate = summary.ReturnDueDate,
                PaymentDueDate = summary.PaymentDueDate, GrossRevenue = summary.GrossRevenue,
                TaxableGrossRevenue = summary.TaxableGrossRevenue, ExcludedRevenue = summary.ExcludedRevenue,
                LegacyRevenuePendingReview = summary.LegacyRevenuePendingReview, TaxAmount = summary.TaxAmount,
                RevenueCount = summary.RevenueCount, TaxableRecordCount = summary.TaxableRecordCount,
                ExcludedRecordCount = summary.ExcludedRecordCount, LegacyReviewCount = summary.LegacyReviewCount,
                PayloadJson = payload, PayloadSha256 = payloadHash, IdempotencyKey = idempotencyKey,
                Status = ZimbabweEcotFilingStatus.Prepared, SubmissionChannel = "ManualTaRMS",
                CreatedBy = _db.CurrentUserId
            };
            _db.ZimbabweElectronicCommerceFilings.Add(filing);
            _audit.Record(companyId, _db.CurrentUserId, "ZimbabweEcot.FilingPrepared", "Tax",
                nameof(ZimbabweElectronicCommerceFiling), filing.Id, null,
                new { filing.OperatorId, filing.TaxYear, filing.TaxQuarter, filing.ReturnVersion,
                    filing.PayloadSha256, filing.IdempotencyKey });
            await _db.SaveChangesAsync(token);
            return filing;
        }, ct);
    }

    public Task<ZimbabweElectronicCommerceFiling> MarkSubmittedAsync(
        Guid companyId, Guid filingId, ZimbabweEcotFilingSubmissionRequest request, CancellationToken ct = default)
    {
        if (request.SubmittedAt == default || string.IsNullOrWhiteSpace(request.SubmissionReference) ||
            string.IsNullOrWhiteSpace(request.EvidenceReference))
            throw new ArgumentException("A submission date, TaRMS reference and evidence reference are required.");
        return TransitionAsync(companyId, filingId, async (filing, token) =>
        {
            if (filing.Status != ZimbabweEcotFilingStatus.Prepared)
                throw new InvalidOperationException("Only a prepared ECOT filing can be marked as submitted.");
            if (request.SubmittedAt.Date < filing.PeriodEndExclusive.Date)
                throw new InvalidOperationException("The quarterly ECOT return cannot be submitted before its revenue period has closed.");
            var reference = request.SubmissionReference.Trim();
            if (await _db.ZimbabweElectronicCommerceFilings.AnyAsync(x =>
                x.CompanyId == companyId && x.Id != filingId && x.SubmissionReference == reference, token))
                throw new InvalidOperationException("The TaRMS submission reference is already recorded for this company.");
            filing.SubmittedAt = DateTime.SpecifyKind(request.SubmittedAt, DateTimeKind.Utc);
            filing.SubmittedBy = _db.CurrentUserId;
            filing.SubmissionReference = reference;
            filing.SubmissionEvidenceReference = request.EvidenceReference.Trim();
            filing.Status = ZimbabweEcotFilingStatus.Submitted;
            _audit.Record(companyId, _db.CurrentUserId, "ZimbabweEcot.FilingSubmittedManually", "Tax",
                nameof(ZimbabweElectronicCommerceFiling), filing.Id, null,
                new { filing.SubmittedAt, filing.SubmissionReference, filing.SubmissionEvidenceReference });
        }, ct);
    }

    public Task<ZimbabweElectronicCommerceFiling> RecordAcknowledgementAsync(
        Guid companyId, Guid filingId, ZimbabweEcotFilingAcknowledgementRequest request, CancellationToken ct = default)
    {
        if (request.AcknowledgedAt == default || string.IsNullOrWhiteSpace(request.AcknowledgementReference) ||
            string.IsNullOrWhiteSpace(request.EvidenceReference))
            throw new ArgumentException("An acknowledgement date, reference and evidence reference are required.");
        return TransitionAsync(companyId, filingId, (filing, token) =>
        {
            if (filing.Status != ZimbabweEcotFilingStatus.Submitted)
                throw new InvalidOperationException("Only a manually submitted ECOT filing can receive a TaRMS acknowledgement.");
            if (filing.SubmittedAt.HasValue && request.AcknowledgedAt < filing.SubmittedAt.Value)
                throw new InvalidOperationException("The acknowledgement cannot precede submission.");
            filing.AcknowledgedAt = DateTime.SpecifyKind(request.AcknowledgedAt, DateTimeKind.Utc);
            filing.AcknowledgementReference = request.AcknowledgementReference.Trim();
            filing.AcknowledgementEvidenceReference = request.EvidenceReference.Trim();
            filing.Status = request.Accepted ? ZimbabweEcotFilingStatus.Acknowledged : ZimbabweEcotFilingStatus.Rejected;
            _audit.Record(companyId, _db.CurrentUserId,
                request.Accepted ? "ZimbabweEcot.FilingAcknowledged" : "ZimbabweEcot.FilingRejected", "Tax",
                nameof(ZimbabweElectronicCommerceFiling), filing.Id, null,
                new { filing.AcknowledgedAt, request.Accepted, filing.AcknowledgementReference,
                    filing.AcknowledgementEvidenceReference });
            return Task.CompletedTask;
        }, ct);
    }

    public Task<ZimbabweElectronicCommerceFiling> ConfirmPaymentAsync(
        Guid companyId, Guid filingId, ZimbabweEcotFilingPaymentRequest request, CancellationToken ct = default)
    {
        if (request.PaidAt == default || string.IsNullOrWhiteSpace(request.PaymentReference) ||
            string.IsNullOrWhiteSpace(request.EvidenceReference))
            throw new ArgumentException("A payment date, ZIMRA payment reference and evidence reference are required.");
        var paymentCurrency = request.Currency?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(paymentCurrency))
            throw new ArgumentException("A payment currency is required.");
        return TransitionAsync(companyId, filingId, (filing, token) =>
        {
            if (filing.Status == ZimbabweEcotFilingStatus.Rejected || filing.PaymentConfirmedAt.HasValue)
                throw new InvalidOperationException("Payment cannot be recorded for a rejected return or confirmed twice.");
            if (filing.TaxAmount <= 0m || request.Amount <= 0m || request.Amount != filing.TaxAmount)
                throw new InvalidOperationException("The evidenced payment amount must exactly equal the ECOT return tax amount.");
            if (!string.Equals(request.Currency?.Trim(), filing.Currency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The payment currency must match the ECOT return currency.");
            var paidAt = DateTime.SpecifyKind(request.PaidAt, DateTimeKind.Utc);
            if (paidAt.Date < filing.PeriodEndExclusive.Date)
                throw new InvalidOperationException("ECOT payment cannot be confirmed before the quarterly revenue period has closed. Payment may precede the return's later statutory filing deadline.");
            if (filing.AcknowledgedAt.HasValue && paidAt < filing.AcknowledgedAt.Value)
                throw new InvalidOperationException("The payment date cannot precede the TaRMS acknowledgement when acknowledgement has already occurred.");
            filing.PaymentConfirmedAt = paidAt;
            filing.PaymentReference = request.PaymentReference.Trim();
            filing.PaymentAmount = request.Amount;
            filing.PaymentCurrency = paymentCurrency;
            filing.PaymentEvidenceReference = request.EvidenceReference.Trim();
            // Section 12A payment dates precede the statutory return due dates. Payment is
            // therefore an independently evidenced event and does not advance filing status.
            _audit.Record(companyId, _db.CurrentUserId, "ZimbabweEcot.FilingPaymentConfirmed", "Tax",
                nameof(ZimbabweElectronicCommerceFiling), filing.Id, null,
                new { filing.PaymentConfirmedAt, filing.PaymentReference, filing.PaymentAmount,
                    filing.PaymentCurrency, filing.PaymentEvidenceReference });
            return Task.CompletedTask;
        }, ct);
    }

    public Task<ZimbabweElectronicCommerceFiling?> GetAsync(
        Guid companyId, Guid filingId, CancellationToken ct = default) =>
        _db.ZimbabweElectronicCommerceFilings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == filingId, ct);

    private Task<ZimbabweElectronicCommerceFiling> TransitionAsync(
        Guid companyId, Guid filingId,
        Func<ZimbabweElectronicCommerceFiling, CancellationToken, Task> transition,
        CancellationToken ct) =>
        _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"ecot-filing-transition:{companyId:N}:{filingId:N}", token);
            var filing = await _db.ZimbabweElectronicCommerceFilings.FirstOrDefaultAsync(
                x => x.CompanyId == companyId && x.Id == filingId, token)
                ?? throw new InvalidOperationException("ECOT filing was not found in this company.");
            await transition(filing, token);
            await _db.SaveChangesAsync(token);
            return filing;
        }, ct);

    private static string Sha256(string value) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
