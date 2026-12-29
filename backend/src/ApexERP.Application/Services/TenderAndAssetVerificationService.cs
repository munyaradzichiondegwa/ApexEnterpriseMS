using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace ApexERP.Application.Services
{
    /// <summary>
    /// PPDPA-compliant e-tendering (PRD Module 16). Bid timestamping, late-rejection and
    /// weighted evaluation scoring are server-enforced. Public supplier self-registration and
    /// tender-specific invited-bid submission are exposed through the separate vendor portal.
    /// </summary>
    public sealed record TenderProcurementScheduleDocument(
        string ProcurementScope, DateOnly GazettePublicationDate, int MinimumWorkingDays,
        DateOnly MinimumClosingDate, DateOnly ProposedClosingDate, DateTimeOffset ProposedClosingDateTime,
        DateTimeOffset ScheduledOpeningDateTime, string ScheduledOpeningLocation,
        string BiddingDocumentsOpeningClauseReference,
        IReadOnlyList<ZimbabweProcurementCalendarVersion> CalendarVersions, string RegulationReference,
        DateTime RecordedAt, Guid RecordedBy,
        string? ProcurementCategory = null, decimal? EstimatedPrice = null, string? EstimateCurrency = null,
        decimal? EstimateToUsdRate = null, decimal? EstimatedPriceUsd = null,
        bool? EstimateNetOfTaxesAndDuties = null, bool? EstimateIncludesOptionsAndRenewals = null,
        bool? EstimateIncludesAllLots = null, bool? EstimateNoThresholdAvoidanceAttested = null,
        string? EstimateBasisEvidenceReference = null, string? FxRateSourceReference = null,
        DateOnly? FxRateEffectiveDate = null, decimal? EvaluationCommitteeThresholdUsd = null,
        bool? RequiresEvaluationCommittee = null, string? ThresholdSourceReference = null,
        bool IsLegacyBackfill = false, string? BackfillSourceEvidenceReference = null,
        string? BackfillIdempotencyKey = null);

    public sealed record TenderBidOpeningWitness(string FullName, string AppointmentEvidenceReference);
    public sealed record TenderBidOpeningAttendee(string BidderName, string RepresentativeName,
        string IdentityParticulars, bool AttendanceRegisterSigned, string SignatureEvidenceReference);
    public sealed record TenderBidOpeningEntryRequest(Guid BidId, decimal ReadOutAmount, string Currency,
        string? DiscountsOrAlternatives, bool BidSecurityProvided, string? BidSecurityForm,
        string? BidSecurityCurrency, decimal? BidSecurityAmount, int CopiesSubmitted,
        IReadOnlyList<string> EssentialSupportingDocuments, string? OtherParticulars,
        string? IntegrityEvidenceReference, bool BidderNameAndPriceReadAloud, bool SealedAndIntactConfirmed);
    public sealed record TenderBidOpeningEntry(Guid BidId, Guid VendorId, string VendorName, DateTime SubmittedAt,
        decimal ReadOutAmount, string Currency, string? DiscountsOrAlternatives, bool BidSecurityProvided,
        string? BidSecurityForm, string? BidSecurityCurrency, decimal? BidSecurityAmount,
        int CopiesSubmitted, IReadOnlyList<string> EssentialSupportingDocuments, string? OtherParticulars,
        string? IntegrityEvidenceReference, bool BidderNameAndPriceReadAloud, bool SealedAndIntactConfirmed);
    public sealed record TenderBidOpeningRequest(DateTimeOffset OpenedAt, string OpeningLocation,
        string BiddingDocumentsOpeningClauseReference, string OpeningMethod, string? AuthorityProcedureReference,
        string OpeningOfficerName, IReadOnlyList<TenderBidOpeningWitness> Witnesses,
        IReadOnlyList<TenderBidOpeningAttendee> Attendees, IReadOnlyList<TenderBidOpeningEntryRequest> BidEntries,
        string Minutes, string MinutesEvidenceReference, bool PublicOpeningConfirmed,
        bool NoDisqualificationDecisionMade, bool MinutesAvailableOnRequest);
    public sealed record TenderBidOpeningDocument(Guid TenderNoticeId, DateTimeOffset OpenedAt,
        string OpeningLocation, string BiddingDocumentsOpeningClauseReference, string OpeningMethod,
        string? AuthorityProcedureReference, string OpeningOfficerName, Guid OpeningOfficerUserId,
        IReadOnlyList<TenderBidOpeningWitness> Witnesses, IReadOnlyList<TenderBidOpeningAttendee> Attendees,
        IReadOnlyList<TenderBidOpeningEntry> BidEntries, string Minutes, string MinutesEvidenceReference,
        bool PublicOpeningConfirmed, bool NoDisqualificationDecisionMade, bool MinutesAvailableOnRequest,
        DateTime RecordedAt, Guid RecordedBy);
    public sealed record TenderOpeningPreparationBid(Guid BidId, Guid VendorId, string VendorName,
        decimal PriceAmount, DateTime SubmittedAt);
    public sealed record TenderOpeningPreparation(Guid TenderNoticeId, DateTimeOffset ScheduledOpeningDateTime,
        string OpeningLocation, string BiddingDocumentsOpeningClauseReference,
        IReadOnlyList<TenderOpeningPreparationBid> Bids);
    public sealed record TenderListItem(Guid Id, string TenderNo, string Title, DateTime SubmissionDeadline,
        TenderStatus Status, int? BidCount, bool OpeningRecorded, DateTimeOffset? ScheduledOpeningDateTime);

    public sealed record TenderAwardApprovalDecision(
        Guid ApprovalId, int Tier, Guid ApproverId, bool Approved, string? Comments, DateTime DecidedAt);

    public sealed record TenderAwardApprovalWorkflowHistory(
        Guid WorkflowId, WorkflowStatus Status, Guid SubmittedBy, decimal Amount,
        DateTime SubmittedAt, string? Notes, IReadOnlyList<TenderAwardApprovalDecision> Decisions);


    public class TenderService
    {
        private readonly ApexErpDbContext _db;
        private readonly ApprovalChainService _approvalChains;
        private readonly AuditService _audit;
        private readonly ZimbabweProcurementCalendarService _procurementCalendar;
        private readonly ProcurementLifecycleService _procurementLifecycle;
        private readonly Func<DateTime> _utcNow;

        public TenderService(ApexErpDbContext db, ApprovalChainService approvalChains, AuditService? audit = null,
            ZimbabweProcurementCalendarService? procurementCalendar = null,
            ProcurementLifecycleService? procurementLifecycle = null, Func<DateTime>? utcNow = null)
        {
            _db = db;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _approvalChains = approvalChains;
            _audit = audit ?? new AuditService(db);
            _procurementCalendar = procurementCalendar ?? new ZimbabweProcurementCalendarService(db, _audit);
            _procurementLifecycle = procurementLifecycle ?? new ProcurementLifecycleService(db, _procurementCalendar, _audit);
        }

        /// <summary>
        /// Creates a regulated competitive tender using the Gazette publication date and the
        /// latest approved holiday-calendar versions. The existing unregulated method remains
        /// for legacy test/data migration paths; the public API uses this guarded method.
        /// </summary>
        public Task<TenderNotice> CreateRegulatedTenderAsync(Guid companyId, string title, string? specifications,
            DateOnly gazettePublicationDate, string procurementScope, DateTimeOffset proposedClosingDateTime,
            DateTimeOffset scheduledOpeningDateTime, string scheduledOpeningLocation,
            string biddingDocumentsOpeningClauseReference, string procurementCategory,
            decimal estimatedPrice, string estimateCurrency, decimal estimateToUsdRate,
            bool estimateNetOfTaxesAndDuties, bool estimateIncludesOptionsAndRenewals,
            bool estimateIncludesAllLots, bool estimateNoThresholdAvoidanceAttested,
            string estimateBasisEvidenceReference, string? fxRateSourceReference,
            DateOnly? fxRateEffectiveDate, Guid actorId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                var todayInZimbabwe = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
                if (gazettePublicationDate > todayInZimbabwe)
                    throw new InvalidOperationException("The Gazette publication date cannot be in the future.");
                if (proposedClosingDateTime.UtcDateTime <= _utcNow())
                    throw new InvalidOperationException("A new tender must have a future submission deadline.");
                var calculation = await _procurementCalendar.CalculateCompetitiveBiddingDeadlineAsync(
                    companyId, gazettePublicationDate, procurementScope, token);
                var closingDate = DateOnly.FromDateTime(proposedClosingDateTime.DateTime);
                if (closingDate < calculation.MinimumClosingDate)
                    throw new InvalidOperationException($"The proposed closing date is too early. Regulation 19 requires at least {calculation.MinimumWorkingDays} working days; the minimum closing date is {calculation.MinimumClosingDate:yyyy-MM-dd}.");
                await _procurementCalendar.EnsureWorkingClosingDateAsync(companyId, closingDate, token);
                if (proposedClosingDateTime.Offset != TimeSpan.FromHours(2))
                    throw new InvalidOperationException("The closing time must be supplied in Zimbabwe standard time (UTC+02:00).");
                if (scheduledOpeningDateTime.Offset != TimeSpan.FromHours(2))
                    throw new InvalidOperationException("The public opening time must be supplied in Zimbabwe standard time (UTC+02:00).");
                if (scheduledOpeningDateTime < proposedClosingDateTime)
                    throw new InvalidOperationException("The scheduled public opening cannot be earlier than the bid submission deadline.");
                if (string.IsNullOrWhiteSpace(scheduledOpeningLocation) || string.IsNullOrWhiteSpace(biddingDocumentsOpeningClauseReference))
                    throw new InvalidOperationException("The public opening place and the bidding-document clause specifying the opening arrangements are required.");

                var category = procurementCategory?.Trim();
                var thresholdUsd = category switch
                {
                    "ConstructionWorks" => 20_000m,
                    "Goods" => 10_000m,
                    "ConsultancyServices" or "NonConsultancyServices" => 5_000m,
                    _ => throw new InvalidOperationException("Select a supported procurement category for statutory evaluation routing.")
                };
                var currency = estimateCurrency?.Trim().ToUpperInvariant();
                if (estimatedPrice <= 0 || string.IsNullOrWhiteSpace(currency) ||
                    currency.Length != 3 || currency.Any(ch => ch < 'A' || ch > 'Z') ||
                    estimateToUsdRate <= 0 || !estimateNetOfTaxesAndDuties ||
                    !estimateIncludesOptionsAndRenewals || !estimateIncludesAllLots ||
                    !estimateNoThresholdAvoidanceAttested ||
                    string.IsNullOrWhiteSpace(estimateBasisEvidenceReference))
                    throw new InvalidOperationException("Provide a positive procurement estimate, ISO currency, USD conversion rate, net-of-tax/duty confirmation, full options/renewals and all-lots confirmation, a no-threshold-avoidance attestation and estimate evidence.");
                if (currency == "USD")
                {
                    if (estimateToUsdRate != 1m || !string.IsNullOrWhiteSpace(fxRateSourceReference) || fxRateEffectiveDate.HasValue)
                        throw new InvalidOperationException("A USD estimate must use a 1:1 conversion and must not carry foreign-exchange evidence.");
                }
                else if (string.IsNullOrWhiteSpace(fxRateSourceReference) || !fxRateEffectiveDate.HasValue ||
                    fxRateEffectiveDate.Value > todayInZimbabwe)
                {
                    throw new InvalidOperationException("A non-USD estimate requires an evidenced USD conversion rate and an effective date that is not in the future.");
                }
                var estimatedPriceUsd = decimal.Round(estimatedPrice * estimateToUsdRate, 2, MidpointRounding.AwayFromZero);
                var requiresEvaluationCommittee = estimatedPriceUsd >= thresholdUsd;
                const string thresholdSource = "S.I. 5 of 2018 as amended by S.I. 219 of 2020, regulation 10(2) and (7)-(9); PRAZ Zimbabwe Procurement Guidelines, Module 6 (issued 29 May 2019)";
                
                var prefix = $"TND-{DateTime.UtcNow:yyyy}-";
                await _db.AcquireTransactionLockAsync($"docno:{companyId:N}:{prefix}", token);
                var count = await _db.TenderNotices.IgnoreQueryFilters()
                    .CountAsync(t => t.CompanyId == companyId && t.TenderNo.StartsWith(prefix), token);
                var tender = new TenderNotice
                {
                    CompanyId = companyId, TenderNo = $"{prefix}{(count + 1):D5}",
                    Title = title, Specifications = specifications,
                    SubmissionDeadline = proposedClosingDateTime.UtcDateTime, Status = TenderStatus.Open
                };
                var schedule = new TenderProcurementScheduleDocument(
                    procurementScope, gazettePublicationDate, calculation.MinimumWorkingDays,
                    calculation.MinimumClosingDate, closingDate, proposedClosingDateTime,
                    scheduledOpeningDateTime, scheduledOpeningLocation.Trim(), biddingDocumentsOpeningClauseReference.Trim(),
                    calculation.CalendarVersions, "S.I. 5 of 2018, regulation 19(1); PPDPA Act ss.39 and 46; Interpretation Act s.33",
                    DateTime.UtcNow, actorId, category, estimatedPrice, currency, estimateToUsdRate,
                    estimatedPriceUsd, estimateNetOfTaxesAndDuties, estimateIncludesOptionsAndRenewals,
                    estimateIncludesAllLots, estimateNoThresholdAvoidanceAttested,
                    estimateBasisEvidenceReference.Trim(), fxRateSourceReference?.Trim(), fxRateEffectiveDate,
                    thresholdUsd, requiresEvaluationCommittee, thresholdSource);
                _db.TenderNotices.Add(tender);
                _db.CompanySettings.Add(new CompanySetting
                {
                    CompanyId = companyId, Key = $"procurement.tender.schedule:{tender.Id:N}",
                    Value = JsonSerializer.Serialize(schedule), CreatedBy = actorId
                });
                _audit.Record(companyId, actorId, "Tender.CreatedWithStatutoryDeadline", "PublicSector",
                    nameof(TenderNotice), tender.Id, null,
                    new { tender.TenderNo, tender.Title, tender.SubmissionDeadline, Schedule = schedule });
                await _db.SaveChangesAsync(token);
                return tender;
            }, ct);
        }

        public async Task<TenderProcurementScheduleDocument?> GetProcurementScheduleAsync(Guid companyId,
            Guid tenderNoticeId, CancellationToken ct = default)
        {
            var row = await _db.CompanySettings.FirstOrDefaultAsync(x => x.CompanyId == companyId &&
                x.Key == $"procurement.tender.schedule:{tenderNoticeId:N}", ct);
            return row == null ? null : JsonSerializer.Deserialize<TenderProcurementScheduleDocument>(row.Value);
        }

        /// <summary>
        /// Backfills the original, published procurement schedule for a legacy tender. This records
        /// source-backed historical facts; it never derives an opening date or estimate from current
        /// vendor/tender master data. Evaluation remains blocked until this record is complete.
        /// </summary>
        public Task<TenderProcurementScheduleDocument> BackfillLegacyTenderScheduleAsync(
            Guid companyId, Guid tenderNoticeId, DateOnly gazettePublicationDate, string procurementScope,
            DateTimeOffset proposedClosingDateTime, DateTimeOffset scheduledOpeningDateTime,
            string scheduledOpeningLocation, string biddingDocumentsOpeningClauseReference,
            string procurementCategory, decimal estimatedPrice, string estimateCurrency,
            decimal estimateToUsdRate, bool estimateNetOfTaxesAndDuties,
            bool estimateIncludesOptionsAndRenewals, bool estimateIncludesAllLots,
            bool estimateNoThresholdAvoidanceAttested, string estimateBasisEvidenceReference,
            string? fxRateSourceReference, DateOnly? fxRateEffectiveDate,
            string publishedScheduleEvidenceReference, Guid actorId, string idempotencyKey,
            CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || tenderNoticeId == Guid.Empty || actorId == Guid.Empty ||
                string.IsNullOrWhiteSpace(publishedScheduleEvidenceReference) ||
                string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(procurementScope) ||
                string.IsNullOrWhiteSpace(scheduledOpeningLocation) ||
                string.IsNullOrWhiteSpace(biddingDocumentsOpeningClauseReference) ||
                string.IsNullOrWhiteSpace(procurementCategory) || string.IsNullOrWhiteSpace(estimateCurrency) ||
                string.IsNullOrWhiteSpace(estimateBasisEvidenceReference))
                throw new InvalidOperationException("The tender, original published schedule evidence, procurement scope/category, estimate evidence, actor and idempotency key are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"tender-schedule-backfill:{companyId:N}:{tenderNoticeId:N}", token);
                var tender = await _db.TenderNotices.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                    ?? throw new InvalidOperationException("Tender notice not found.");
                if (tender.Status != TenderStatus.Open)
                    throw new InvalidOperationException("Only a tender that has not entered evaluation can receive a legacy schedule backfill.");
                if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                    throw new InvalidOperationException("The backfill actor must be an active user of the procuring company.");

                var key = $"procurement.tender.schedule:{tenderNoticeId:N}";
                var existing = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Key == key, token);
                if (existing != null)
                {
                    var prior = JsonSerializer.Deserialize<TenderProcurementScheduleDocument>(existing.Value)
                        ?? throw new InvalidOperationException("The existing procurement schedule is invalid.");
                    if (prior.IsLegacyBackfill && prior.BackfillIdempotencyKey == idempotencyKey.Trim() &&
                        prior.BackfillSourceEvidenceReference == publishedScheduleEvidenceReference.Trim() &&
                        prior.RecordedBy == actorId &&
                        prior.GazettePublicationDate == gazettePublicationDate &&
                        prior.ProcurementScope == procurementScope &&
                        prior.ProposedClosingDateTime == proposedClosingDateTime &&
                        prior.ScheduledOpeningDateTime == scheduledOpeningDateTime &&
                        prior.ScheduledOpeningLocation == scheduledOpeningLocation.Trim() &&
                        prior.BiddingDocumentsOpeningClauseReference == biddingDocumentsOpeningClauseReference.Trim() &&
                        prior.ProcurementCategory == procurementCategory.Trim() &&
                        prior.EstimatedPrice == estimatedPrice &&
                        prior.EstimateCurrency == estimateCurrency.Trim().ToUpperInvariant() &&
                        prior.EstimateToUsdRate == estimateToUsdRate &&
                        prior.EstimateNetOfTaxesAndDuties == estimateNetOfTaxesAndDuties &&
                        prior.EstimateIncludesOptionsAndRenewals == estimateIncludesOptionsAndRenewals &&
                        prior.EstimateIncludesAllLots == estimateIncludesAllLots &&
                        prior.EstimateNoThresholdAvoidanceAttested == estimateNoThresholdAvoidanceAttested &&
                        prior.EstimateBasisEvidenceReference == estimateBasisEvidenceReference.Trim() &&
                        prior.FxRateSourceReference == fxRateSourceReference?.Trim() &&
                        prior.FxRateEffectiveDate == fxRateEffectiveDate)
                        return prior;
                    throw new InvalidOperationException("A procurement schedule already exists. Existing published arrangements cannot be overwritten or silently backfilled.");
                }

                if (proposedClosingDateTime.Offset != TimeSpan.FromHours(2) ||
                    scheduledOpeningDateTime.Offset != TimeSpan.FromHours(2) ||
                    proposedClosingDateTime.UtcDateTime != tender.SubmissionDeadline ||
                    scheduledOpeningDateTime < proposedClosingDateTime ||
                    string.IsNullOrWhiteSpace(scheduledOpeningLocation) ||
                    string.IsNullOrWhiteSpace(biddingDocumentsOpeningClauseReference))
                    throw new InvalidOperationException("Backfill dates must match the tender's stored closing instant, use Zimbabwe time, and preserve the published opening place and clause.");

                var calculation = await _procurementCalendar.CalculateCompetitiveBiddingDeadlineAsync(
                    companyId, gazettePublicationDate, procurementScope, token);
                var closingDate = DateOnly.FromDateTime(proposedClosingDateTime.DateTime);
                if (closingDate < calculation.MinimumClosingDate)
                    throw new InvalidOperationException("The historical closing date is shorter than the statutory minimum under the approved calendar versions; manual legal review is required.");
                await _procurementCalendar.EnsureWorkingClosingDateAsync(companyId, closingDate, token);

                var category = procurementCategory?.Trim();
                var thresholdUsd = category switch
                {
                    "ConstructionWorks" => 20_000m,
                    "Goods" => 10_000m,
                    "ConsultancyServices" or "NonConsultancyServices" => 5_000m,
                    _ => throw new InvalidOperationException("Select a supported procurement category for statutory evaluation routing.")
                };
                var currency = estimateCurrency?.Trim().ToUpperInvariant();
                if (estimatedPrice <= 0 || string.IsNullOrWhiteSpace(currency) ||
                    currency.Length != 3 || currency.Any(ch => ch < 'A' || ch > 'Z') ||
                    estimateToUsdRate <= 0 || !estimateNetOfTaxesAndDuties ||
                    !estimateIncludesOptionsAndRenewals || !estimateIncludesAllLots ||
                    !estimateNoThresholdAvoidanceAttested || string.IsNullOrWhiteSpace(estimateBasisEvidenceReference))
                    throw new InvalidOperationException("A source-backed positive estimate, ISO currency, FX basis and all statutory estimate attestations are required.");
                if (currency == "USD")
                {
                    if (estimateToUsdRate != 1m || !string.IsNullOrWhiteSpace(fxRateSourceReference) || fxRateEffectiveDate.HasValue)
                        throw new InvalidOperationException("A USD estimate must use a 1:1 conversion without foreign-exchange evidence.");
                }
                else if (string.IsNullOrWhiteSpace(fxRateSourceReference) || !fxRateEffectiveDate.HasValue ||
                    fxRateEffectiveDate.Value > DateOnly.FromDateTime(proposedClosingDateTime.DateTime))
                    throw new InvalidOperationException("A non-USD historical estimate requires its contemporaneous FX source and effective date no later than closing.");

                var estimatedPriceUsd = decimal.Round(estimatedPrice * estimateToUsdRate, 2, MidpointRounding.AwayFromZero);
                var schedule = new TenderProcurementScheduleDocument(
                    procurementScope, gazettePublicationDate, calculation.MinimumWorkingDays,
                    calculation.MinimumClosingDate, closingDate, proposedClosingDateTime,
                    scheduledOpeningDateTime, scheduledOpeningLocation.Trim(),
                    biddingDocumentsOpeningClauseReference.Trim(), calculation.CalendarVersions,
                    "Legacy backfill: S.I. 5 of 2018 regulation 19; PPDPA Act ss.39 and 46; Interpretation Act s.33",
                    DateTime.UtcNow, actorId, category, estimatedPrice, currency, estimateToUsdRate,
                    estimatedPriceUsd, estimateNetOfTaxesAndDuties, estimateIncludesOptionsAndRenewals,
                    estimateIncludesAllLots, estimateNoThresholdAvoidanceAttested,
                    estimateBasisEvidenceReference.Trim(), fxRateSourceReference?.Trim(), fxRateEffectiveDate,
                    thresholdUsd, estimatedPriceUsd >= thresholdUsd,
                    "S.I. 5 of 2018 regulation 10(2) and (7); PRAZ Procurement Manual, Module 6",
                    true, publishedScheduleEvidenceReference.Trim(), idempotencyKey.Trim());
                _db.CompanySettings.Add(new CompanySetting
                {
                    CompanyId = companyId, Key = key, Value = JsonSerializer.Serialize(schedule), CreatedBy = actorId
                });
                _audit.Record(companyId, actorId, "Tender.LegacyProcurementScheduleBackfilled", "PublicSector",
                    nameof(TenderNotice), tender.Id, null,
                    new { tender.TenderNo, PublishedScheduleEvidenceReference = publishedScheduleEvidenceReference.Trim(),
                        schedule.GazettePublicationDate, schedule.ProposedClosingDateTime,
                        schedule.ScheduledOpeningDateTime, schedule.EstimatedPriceUsd,
                        schedule.RequiresEvaluationCommittee, schedule.CalendarVersions });
                await _db.SaveChangesAsync(token);
                return schedule;
            }, ct);
        }

        public async Task<TenderNotice> CreateTenderAsync(Guid companyId, string title, string? specifications, DateTime submissionDeadline, CancellationToken ct = default)
        {
            var prefix = $"TND-{DateTime.UtcNow:yyyy}-";
            // Serialise concurrent number generation (the lock lasts until the request's transaction ends).
            await _db.TryAcquireTransactionLockAsync($"docno:{companyId:N}:{prefix}", ct);
            var count = await _db.TenderNotices.IgnoreQueryFilters().CountAsync(t => t.CompanyId == companyId && t.TenderNo.StartsWith(prefix), ct);
            var tender = new TenderNotice
            {
                CompanyId = companyId,
                TenderNo = $"{prefix}{(count + 1):D5}",
                Title = title,
                Specifications = specifications,
                SubmissionDeadline = submissionDeadline,
                Status = TenderStatus.Open
            };
            _db.TenderNotices.Add(tender);
            _audit.Record(companyId, _db.CurrentUserId, "Tender.Created", "PublicSector",
                nameof(TenderNotice), tender.Id, null,
                new { tender.TenderNo, tender.Title, tender.SubmissionDeadline, tender.Status });
            await _db.SaveChangesAsync(ct);
            return tender;
        }

        /// <summary>Submits a bid. Late bids are rejected automatically by comparing the server's
        /// own clock against the tender's deadline -- not a manual review step.</summary>
        public Task<TenderBid> SubmitBidAsync(Guid companyId, Guid tenderNoticeId, Guid vendorId, decimal priceAmount, CancellationToken ct = default, string? submissionEvidenceJson = null)
        {
            if (priceAmount <= 0) throw new InvalidOperationException("A bid price must be greater than zero.");

            // Serialise bid submission with deadline closure/evaluation and with another submission
            // from the same vendor. This makes the open-state/deadline check authoritative under load.
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"tender-submission:{companyId:N}:{tenderNoticeId:N}", token);
                var tender = await _db.TenderNotices.FirstOrDefaultAsync(t => t.Id == tenderNoticeId && t.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Tender notice not found.");
                if (tender.Status != TenderStatus.Open)
                    throw new InvalidOperationException("Bids can only be submitted while the tender is open.");
                await EnsureProcurementMethodDocumentSelectedAsync(companyId, tenderNoticeId, token);

                var vendor = await _db.Vendors.FirstOrDefaultAsync(v => v.Id == vendorId && v.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Vendor is not registered in this company.");
                EnsureVendorEligible(vendor);

                var prequalificationRequired = await _db.ProcurementLifecycleEvents.AnyAsync(x =>
                    x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId &&
                    x.EventType == "PrequalificationNoticeIssued", token);
                if (prequalificationRequired)
                {
                    var prequalification = await _procurementLifecycle.GetPrequalificationRegisterAsync(
                        companyId, tenderNoticeId, token);
                    if (!prequalification.Applications.Any(x =>
                        x.VendorId == vendorId && x.Status == "Prequalified"))
                        throw new InvalidOperationException("This tender requires a completed, accepted prequalification application before a vendor may submit a bid.");
                }

                if (await _db.TenderBids.AnyAsync(b => b.CompanyId == companyId &&
                    b.TenderNoticeId == tenderNoticeId && b.VendorId == vendorId, token))
                    throw new InvalidOperationException("This vendor has already submitted a bid for this tender.");

                var now = _utcNow();
                var bid = new TenderBid
                {
                    CompanyId = companyId,
                    TenderNoticeId = tenderNoticeId,
                    VendorId = vendorId,
                    PriceAmount = priceAmount,
                    Notes = submissionEvidenceJson,
                    SubmittedAt = now,
                    IsLateRejected = now > tender.SubmissionDeadline
                };
                _db.TenderBids.Add(bid);
                _audit.Record(companyId, _db.CurrentUserId, "Tender.BidSubmitted", "PublicSector",
                    nameof(TenderBid), bid.Id, null,
                    new { bid.TenderNoticeId, bid.VendorId, bid.PriceAmount, bid.SubmittedAt, bid.IsLateRejected });
                await _db.SaveChangesAsync(token);
                return bid;
            }, ct);
        }

        private async Task EnsureProcurementMethodDocumentSelectedAsync(
            Guid companyId, Guid tenderNoticeId, CancellationToken ct)
        {
            var catalogueValues = await _db.CompanySettings.AsNoTracking()
                .Where(x => x.CompanyId == companyId &&
                    x.Key.StartsWith("procurement.method.catalogue:"))
                .Select(x => x.Value).ToListAsync(ct);
            var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var approvedCatalogueExists = false;
            foreach (var value in catalogueValues)
            {
                ProcurementMethodDocumentVersion? version;
                try { version = JsonSerializer.Deserialize<ProcurementMethodDocumentVersion>(value, jsonOptions); }
                catch (JsonException)
                {
                    throw new InvalidOperationException("A procurement method catalogue record is corrupt; bid receipt is blocked pending administrator review.");
                }
                if (version?.Status == "Approved") approvedCatalogueExists = true;
            }
            if (!approvedCatalogueExists) return;

            var selectedKey = $"procurement.tender.method:{tenderNoticeId:N}";
            var selectedRow = await _db.CompanySettings.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == selectedKey, ct);
            if (selectedRow == null)
                throw new InvalidOperationException("This company has an approved procurement-method catalogue. Select an approved, effective method and standard bidding-document version before bid receipt or evaluation.");

            ProcurementMethodDocumentVersion selected;
            try
            {
                selected = JsonSerializer.Deserialize<ProcurementMethodDocumentVersion>(
                    selectedRow.Value, jsonOptions)
                    ?? throw new JsonException("Empty procurement method selection.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The tender's procurement method selection is invalid; bid receipt is blocked pending correction.");
            }

            var catalogueKey = $"procurement.method.catalogue:{selected.MethodCode}:{selected.Version:D6}";
            var catalogueRow = await _db.CompanySettings.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == catalogueKey, ct);
            if (catalogueRow == null)
                throw new InvalidOperationException("The tender's selected procurement method/document version no longer exists in the approved company catalogue.");
            ProcurementMethodDocumentVersion current;
            try
            {
                current = JsonSerializer.Deserialize<ProcurementMethodDocumentVersion>(
                    catalogueRow.Value, jsonOptions)
                    ?? throw new JsonException("Empty procurement method version.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The selected procurement method/document catalogue record is invalid.");
            }

            var schedule = await GetProcurementScheduleAsync(companyId, tenderNoticeId, ct)
                ?? throw new InvalidOperationException("A source-backed procurement schedule is required to validate the selected method/document effective date.");
            var procurementDate = schedule.GazettePublicationDate;
            if (current.Status != "Approved" || selected.Status != "Approved" ||
                current.MethodCode != selected.MethodCode || current.Version != selected.Version ||
                current.StandardDocumentSha256 != selected.StandardDocumentSha256 ||
                current.EffectiveFrom > procurementDate ||
                (current.EffectiveTo.HasValue && current.EffectiveTo.Value < procurementDate))
                throw new InvalidOperationException("The selected procurement method/document is not the current approved version effective on the Gazette publication date.");

            // The method catalogue can impose a longer period than the statutory competitive
            // minimum, never a shorter one. Recalculate against the latest approved holiday
            // calendars at bid receipt and evaluation so a stale schedule cannot bypass it.
            var requiredWorkingDays = Math.Max(schedule.MinimumWorkingDays, current.MinimumWorkingDays);
            var methodDeadline = await _procurementCalendar.CalculateMethodSpecificDeadlineAsync(
                companyId, schedule.GazettePublicationDate, requiredWorkingDays, ct);
            if (schedule.ProposedClosingDate < methodDeadline.MinimumClosingDate)
                throw new InvalidOperationException($"The tender closing date does not satisfy the selected procurement method's {requiredWorkingDays}-working-day minimum. The earliest permitted date is {methodDeadline.MinimumClosingDate:yyyy-MM-dd}.");
        }

        private static void EnsureVendorEligible(Vendor vendor)
        {
            if (!vendor.IsApproved)
                throw new InvalidOperationException("Only an approved vendor may participate in a public-sector tender.");
            if (vendor.IsBlacklisted)
                throw new InvalidOperationException("A blacklisted vendor is not eligible to bid or receive an award.");
            var today = DateTime.UtcNow.Date;
            if (!vendor.TaxClearanceValidTo.HasValue || vendor.TaxClearanceValidTo.Value.Date < today)
                throw new InvalidOperationException("The vendor must hold a valid tax-clearance certificate through the tender date.");
            if (!vendor.RegistrationValidTo.HasValue || vendor.RegistrationValidTo.Value.Date < today)
                throw new InvalidOperationException("The vendor's company registration must be valid through the tender date.");
        }

        private const string BidOpeningKeyPrefix = "procurement.tender.opening:";

        public async Task<IReadOnlyList<TenderListItem>> GetTenderListAsync(Guid companyId, CancellationToken ct = default)
        {
            var tenders = await _db.TenderNotices.Where(t => t.CompanyId == companyId)
                .OrderByDescending(t => t.CreatedAt).ToListAsync(ct);
            var settings = await _db.CompanySettings.Where(x => x.CompanyId == companyId &&
                (x.Key.StartsWith(BidOpeningKeyPrefix) || x.Key.StartsWith("procurement.tender.schedule:")))
                .ToListAsync(ct);
            var openings = settings.Where(x => x.Key.StartsWith(BidOpeningKeyPrefix))
                .Select(x => JsonSerializer.Deserialize<TenderBidOpeningDocument>(x.Value))
                .Where(x => x != null).Cast<TenderBidOpeningDocument>()
                .ToDictionary(x => x.TenderNoticeId);
            var schedules = new Dictionary<Guid, TenderProcurementScheduleDocument>();
            const string schedulePrefix = "procurement.tender.schedule:";
            foreach (var row in settings.Where(x => x.Key.StartsWith(schedulePrefix)))
            {
                if (Guid.TryParseExact(row.Key[schedulePrefix.Length..], "N", out var tenderId))
                {
                    var schedule = JsonSerializer.Deserialize<TenderProcurementScheduleDocument>(row.Value);
                    if (schedule != null) schedules[tenderId] = schedule;
                }
            }
            var result = new List<TenderListItem>();
            foreach (var tender in tenders)
            {
                openings.TryGetValue(tender.Id, out var opening);
                schedules.TryGetValue(tender.Id, out var schedule);
                result.Add(new TenderListItem(tender.Id, tender.TenderNo, tender.Title,
                    tender.SubmissionDeadline, tender.Status, opening?.BidEntries.Count,
                    opening != null, schedule?.ScheduledOpeningDateTime));
            }
            return result;
        }

        /// <summary>
        /// Returns bid identities and read-out values only to an authorised opening officer after
        /// both the bid deadline and the opening time stated in the bidding documents.
        /// Every access is audited; no bid contents are returned by the ordinary tender list.
        /// </summary>
        public async Task<TenderOpeningPreparation> GetOpeningPreparationAsync(Guid companyId,
            Guid tenderNoticeId, Guid actorId, CancellationToken ct = default)
        {
            var tender = await _db.TenderNotices.FirstOrDefaultAsync(t => t.Id == tenderNoticeId && t.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Tender notice not found.");
            if (tender.Status != TenderStatus.Open)
                throw new InvalidOperationException("Opening preparation is available only before evaluation begins.");
            if (await _db.CompanySettings.AnyAsync(x => x.CompanyId == companyId &&
                x.Key == $"{BidOpeningKeyPrefix}{tenderNoticeId:N}", ct))
                throw new InvalidOperationException("The public bid-opening record has already been finalised.");
            if (DateTime.UtcNow < tender.SubmissionDeadline)
                throw new InvalidOperationException("Bid contents remain sealed until the submission deadline has passed.");
            var schedule = await GetProcurementScheduleAsync(companyId, tenderNoticeId, ct)
                ?? throw new InvalidOperationException("The tender has no recorded bidding-document opening schedule.");
            if (DateTimeOffset.UtcNow < schedule.ScheduledOpeningDateTime.ToUniversalTime())
                throw new InvalidOperationException("Bid contents remain sealed until the public opening time specified in the bidding documents.");

            var bids = await _db.TenderBids.Where(b => b.CompanyId == companyId &&
                b.TenderNoticeId == tenderNoticeId && !b.IsLateRejected && b.SubmittedAt <= tender.SubmissionDeadline)
                .OrderBy(b => b.SubmittedAt).ToListAsync(ct);
            var vendorIds = bids.Select(b => b.VendorId).Distinct().ToList();
            var vendors = await _db.Vendors.Where(v => v.CompanyId == companyId && vendorIds.Contains(v.Id))
                .ToDictionaryAsync(v => v.Id, v => v.Name, ct);
            if (vendors.Count != vendorIds.Count)
                throw new InvalidOperationException("A bidder record is missing; opening preparation requires administrator review.");

            _audit.Record(companyId, actorId, "Tender.BidOpeningPreparationAccessed", "PublicSector",
                nameof(TenderNotice), tender.Id, null,
                new { tender.TenderNo, BidCount = bids.Count, schedule.ScheduledOpeningDateTime });
            await _db.SaveChangesAsync(ct);
            return new TenderOpeningPreparation(tender.Id, schedule.ScheduledOpeningDateTime,
                schedule.ScheduledOpeningLocation, schedule.BiddingDocumentsOpeningClauseReference,
                bids.Select(b => new TenderOpeningPreparationBid(b.Id, b.VendorId, vendors[b.VendorId],
                    b.PriceAmount, b.SubmittedAt)).ToList());
        }

        public async Task<TenderBidOpeningDocument?> GetPublicBidOpeningAsync(Guid companyId,
            Guid tenderNoticeId, CancellationToken ct = default)
        {
            var row = await _db.CompanySettings.FirstOrDefaultAsync(x => x.CompanyId == companyId &&
                x.Key == $"{BidOpeningKeyPrefix}{tenderNoticeId:N}", ct);
            return row == null ? null : JsonSerializer.Deserialize<TenderBidOpeningDocument>(row.Value);
        }

        /// <summary>
        /// Records the public opening as an immutable procurement record. It reconciles every
        /// timely bid to the stored submission, captures statutory read-out particulars and
        /// requires witness appointment, attendee identity/signature evidence and minutes.
        /// </summary>
        public Task<TenderBidOpeningDocument> RecordPublicBidOpeningAsync(Guid companyId,
            Guid tenderNoticeId, TenderBidOpeningRequest request, Guid actorId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"tender-submission:{companyId:N}:{tenderNoticeId:N}", token);
                var tender = await _db.TenderNotices.FirstOrDefaultAsync(t => t.Id == tenderNoticeId && t.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Tender notice not found.");
                if (tender.Status != TenderStatus.Open)
                    throw new InvalidOperationException("A public opening can only be recorded once while the tender is open.");
                if (DateTime.UtcNow < tender.SubmissionDeadline)
                    throw new InvalidOperationException("Bids cannot be opened before the submission deadline.");
                var schedule = await GetProcurementScheduleAsync(companyId, tenderNoticeId, token)
                    ?? throw new InvalidOperationException("The tender has no recorded bidding-document opening schedule.");
                if (request.OpenedAt.Offset != TimeSpan.FromHours(2))
                    throw new InvalidOperationException("The actual opening time must be recorded in Zimbabwe standard time (UTC+02:00).");
                if (request.OpenedAt.UtcDateTime < tender.SubmissionDeadline ||
                    request.OpenedAt < schedule.ScheduledOpeningDateTime ||
                    request.OpenedAt.UtcDateTime > DateTime.UtcNow)
                    throw new InvalidOperationException("The actual opening must occur at or after the deadline and scheduled public opening time, and cannot be in the future.");
                if (!string.Equals(request.OpeningLocation?.Trim(), schedule.ScheduledOpeningLocation, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(request.BiddingDocumentsOpeningClauseReference?.Trim(), schedule.BiddingDocumentsOpeningClauseReference, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The recorded opening place and bidding-document clause must match the published opening arrangements.");
                if (request.OpeningMethod is not ("Physical" or "Electronic"))
                    throw new InvalidOperationException("Opening method must be Physical or Electronic.");
                if (request.OpeningMethod == "Electronic" && string.IsNullOrWhiteSpace(request.AuthorityProcedureReference))
                    throw new InvalidOperationException("Electronic bid opening requires the applicable PRAZ/Authority procedure reference. This application does not itself certify e-GP compliance.");
                if (string.IsNullOrWhiteSpace(request.OpeningOfficerName) ||
                    request.Witnesses == null || request.Witnesses.Count == 0 ||
                    request.Witnesses.Any(w => string.IsNullOrWhiteSpace(w.FullName) || string.IsNullOrWhiteSpace(w.AppointmentEvidenceReference)))
                    throw new InvalidOperationException("The opening officer and at least one accounting-officer-appointed witness with appointment evidence are required.");
                if (request.Attendees == null || request.Attendees.Any(a =>
                    string.IsNullOrWhiteSpace(a.BidderName) || string.IsNullOrWhiteSpace(a.RepresentativeName) ||
                    string.IsNullOrWhiteSpace(a.IdentityParticulars) || !a.AttendanceRegisterSigned ||
                    string.IsNullOrWhiteSpace(a.SignatureEvidenceReference)))
                    throw new InvalidOperationException("Every bidder representative present must have identity particulars, a signed attendance-register entry and signature evidence.");
                if (!request.PublicOpeningConfirmed || !request.NoDisqualificationDecisionMade || !request.MinutesAvailableOnRequest)
                    throw new InvalidOperationException("Confirm the public opening, no disqualification decision at opening, and availability of minutes to bidders on request.");
                if (string.IsNullOrWhiteSpace(request.Minutes) || string.IsNullOrWhiteSpace(request.MinutesEvidenceReference))
                    throw new InvalidOperationException("Accurate opening minutes and their retained evidence reference are required.");

                var timelyBids = await _db.TenderBids.Where(b => b.CompanyId == companyId &&
                    b.TenderNoticeId == tenderNoticeId && !b.IsLateRejected && b.SubmittedAt <= tender.SubmissionDeadline)
                    .ToListAsync(token);
                if (request.BidEntries == null || request.BidEntries.Count != timelyBids.Count ||
                    request.BidEntries.Select(x => x.BidId).Distinct().Count() != request.BidEntries.Count ||
                    !request.BidEntries.Select(x => x.BidId).ToHashSet().SetEquals(timelyBids.Select(x => x.Id)))
                    throw new InvalidOperationException("The opening register must account for every timely bid exactly once; late bids must not be opened.");

                // Bid prices are ranked and weighted as monetary values. Until an independently
                // approved, date-specific FX conversion workflow exists, every bid must use the
                // currency declared in the approved procurement estimate. Never compare unlike
                // currencies or silently assume an exchange rate.
                var estimateCurrency = schedule.EstimateCurrency?.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(estimateCurrency) ||
                    request.BidEntries.Any(x => !string.Equals(
                        x.Currency?.Trim(), estimateCurrency, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(
                        "Every bid currency must match the approved tender estimate currency. Multi-currency bids require an independently approved, date-specific FX conversion workflow, which is not configured.");

                var vendorIds = timelyBids.Select(b => b.VendorId).Distinct().ToList();
                var vendors = await _db.Vendors.Where(v => v.CompanyId == companyId && vendorIds.Contains(v.Id))
                    .ToDictionaryAsync(v => v.Id, v => v.Name, token);
                if (vendors.Count != vendorIds.Count)
                    throw new InvalidOperationException("A bidder record is missing; the opening cannot be finalised.");

                var entries = new List<TenderBidOpeningEntry>();
                foreach (var submitted in request.BidEntries)
                {
                    var bid = timelyBids.Single(x => x.Id == submitted.BidId);
                    if (submitted.ReadOutAmount != bid.PriceAmount)
                        throw new InvalidOperationException($"The read-out amount for bidder {vendors[bid.VendorId]} does not match the submitted bid record.");
                    if (string.IsNullOrWhiteSpace(submitted.Currency) || submitted.Currency.Length != 3 ||
                        submitted.Currency.Any(ch => ch < 'A' || ch > 'Z'))
                        throw new InvalidOperationException("Each bid currency must be a three-letter uppercase currency code.");
                    if (submitted.CopiesSubmitted < 1 || !submitted.BidderNameAndPriceReadAloud)
                        throw new InvalidOperationException("Each bid must be read aloud and have its copy count recorded.");
                    if (request.OpeningMethod == "Physical" && !submitted.SealedAndIntactConfirmed)
                        throw new InvalidOperationException("Every physical bid package must be confirmed sealed and intact before opening.");
                    if (request.OpeningMethod == "Electronic" && string.IsNullOrWhiteSpace(submitted.IntegrityEvidenceReference))
                        throw new InvalidOperationException("Electronic bids require a recorded integrity-verification evidence reference.");
                    if (submitted.BidSecurityProvided &&
                        (string.IsNullOrWhiteSpace(submitted.BidSecurityForm) ||
                         string.IsNullOrWhiteSpace(submitted.BidSecurityCurrency) ||
                         submitted.BidSecurityCurrency.Trim().Length != 3 ||
                         submitted.BidSecurityCurrency.Trim().Any(ch => ch < 'A' || ch > 'Z') ||
                         !submitted.BidSecurityAmount.HasValue || submitted.BidSecurityAmount.Value <= 0))
                        throw new InvalidOperationException("When bid security is provided, its form, three-letter uppercase currency code and positive amount must be recorded.");
                    if (!submitted.BidSecurityProvided &&
                        (submitted.BidSecurityForm != null || submitted.BidSecurityCurrency != null || submitted.BidSecurityAmount.HasValue))
                        throw new InvalidOperationException("Bid-security details cannot be supplied when the bid is recorded as having no bid security.");
                    if (submitted.EssentialSupportingDocuments == null ||
                        submitted.EssentialSupportingDocuments.Any(string.IsNullOrWhiteSpace))
                        throw new InvalidOperationException("Essential supporting document particulars must be supplied as a valid list.");
                    entries.Add(new TenderBidOpeningEntry(bid.Id, bid.VendorId, vendors[bid.VendorId], bid.SubmittedAt,
                        bid.PriceAmount, submitted.Currency, submitted.DiscountsOrAlternatives,
                        submitted.BidSecurityProvided, submitted.BidSecurityForm, submitted.BidSecurityCurrency,
                        submitted.BidSecurityAmount, submitted.CopiesSubmitted,
                        submitted.EssentialSupportingDocuments, submitted.OtherParticulars,
                        submitted.IntegrityEvidenceReference, submitted.BidderNameAndPriceReadAloud, submitted.SealedAndIntactConfirmed));
                }

                var key = $"{BidOpeningKeyPrefix}{tenderNoticeId:N}";
                if (await _db.CompanySettings.AnyAsync(x => x.CompanyId == companyId && x.Key == key, token))
                    throw new InvalidOperationException("A public bid-opening record already exists and cannot be replaced.");
                var record = new TenderBidOpeningDocument(tenderNoticeId, request.OpenedAt,
                    schedule.ScheduledOpeningLocation, schedule.BiddingDocumentsOpeningClauseReference,
                    request.OpeningMethod, request.AuthorityProcedureReference, request.OpeningOfficerName,
                    actorId, request.Witnesses, request.Attendees, entries, request.Minutes,
                    request.MinutesEvidenceReference, request.PublicOpeningConfirmed,
                    request.NoDisqualificationDecisionMade, request.MinutesAvailableOnRequest,
                    DateTime.UtcNow, actorId);
                var setting = new CompanySetting
                {
                    CompanyId = companyId, Key = key, Value = JsonSerializer.Serialize(record), CreatedBy = actorId
                };
                _db.CompanySettings.Add(setting);
                _audit.Record(companyId, actorId, "Tender.PublicBidOpeningRecorded", "PublicSector",
                    nameof(TenderNotice), tender.Id, null,
                    new { setting.Id, record.OpenedAt, record.OpeningLocation, BidCount = entries.Count,
                        WitnessCount = record.Witnesses.Count, AttendeeCount = record.Attendees.Count,
                        record.OpeningMethod, record.MinutesEvidenceReference });
                await _db.SaveChangesAsync(token);
                return record;
            }, ct);
        }

        /// <summary>Moves an expired open tender into evaluation. The server clock is authoritative.</summary>
        public Task<TenderNotice> BeginEvaluationAsync(Guid companyId, Guid tenderNoticeId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                // Uses the same lock as SubmitBidAsync: no bid can pass the open-state check
                // concurrently with the tender moving into evaluation.
                await _db.AcquireTransactionLockAsync($"tender-submission:{companyId:N}:{tenderNoticeId:N}", token);
                var tender = await _db.TenderNotices.FirstOrDefaultAsync(t => t.Id == tenderNoticeId && t.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Tender notice not found.");
                if (tender.Status != TenderStatus.Open)
                    throw new InvalidOperationException("Only an open tender can enter evaluation.");
                await EnsureProcurementMethodDocumentSelectedAsync(companyId, tenderNoticeId, token);
                if (DateTime.UtcNow <= tender.SubmissionDeadline)
                    throw new InvalidOperationException("Tender evaluation cannot begin before the submission deadline.");
                if (!await _db.CompanySettings.AnyAsync(x => x.CompanyId == companyId &&
                    x.Key == $"{BidOpeningKeyPrefix}{tenderNoticeId:N}", token))
                    throw new InvalidOperationException("A complete public bid-opening record under PPDPA Act section 46 and regulation 27 must be recorded before evaluation begins.");

                var schedule = await GetProcurementScheduleAsync(companyId, tenderNoticeId, token)
                    ?? throw new InvalidOperationException("The tender has no recorded procurement estimate and evaluation-threshold assessment.");
                if (!schedule.EstimatedPriceUsd.HasValue || !schedule.EvaluationCommitteeThresholdUsd.HasValue ||
                    schedule.RequiresEvaluationCommittee == null)
                    throw new InvalidOperationException("Legacy or incomplete procurement estimates must be backfilled and evidenced before evaluation can begin.");
                var lifecycleEvents = await _procurementLifecycle.GetEventsAsync(companyId, tenderNoticeId, token);
                if (schedule.RequiresEvaluationCommittee.Value)
                {
                    if (!await _procurementLifecycle.IsEvaluationCommitteeValidAsync(companyId, tenderNoticeId, token))
                        throw new InvalidOperationException("This procurement exceeds the evaluation-committee threshold; a current, non-conflicted section 18 committee appointment with valid composition is required before evaluation.");
                }
                else if (!lifecycleEvents.Any(x => x.EventType == "ProcurementPmuEvaluationRouteRecorded"))
                {
                    throw new InvalidOperationException("This procurement is below the committee threshold; record the authorised PMU evaluation route before evaluation.");
                }

                var previousStatus = tender.Status;
                tender.Status = TenderStatus.Evaluation;
                _audit.Record(companyId, _db.CurrentUserId, "Tender.EvaluationStarted", "PublicSector",
                    nameof(TenderNotice), tender.Id, new { Status = previousStatus },
                    new { tender.Status, StartedAt = DateTime.UtcNow });
                await _db.SaveChangesAsync(token);
                return tender;
            }, ct);
        }

        /// <summary>Scores a bid on price/technical/local-content criteria (weights configurable per
        /// call) and rolls them into a total score for the evaluation matrix.</summary>
        private sealed record TenderEvaluationWeights(decimal Price, decimal Technical, decimal LocalContent);

        /// <summary>
        /// Reconciles the immutable public-opening register against all timely bid records and the
        /// approved estimate currency. Re-run before scoring, award submission and final award so
        /// later register tampering cannot change the financial basis after evaluation.
        /// Multi-currency evaluation remains disabled until an approved FX conversion adapter exists.
        /// </summary>
        private async Task EnsureBidOpeningCurrencyIntegrityAsync(
            Guid companyId, Guid tenderNoticeId, CancellationToken ct)
        {
            var opening = await GetPublicBidOpeningAsync(companyId, tenderNoticeId, ct);
            // Historical PMU/direct-evaluation records use an empty JSON object as the
            // explicit "no public opening register" sentinel. Do not treat that as a real register.
            if (opening == null || (opening.TenderNoticeId == Guid.Empty && opening.BidEntries == null))
                return;
            var schedule = await GetProcurementScheduleAsync(companyId, tenderNoticeId, ct)
                ?? throw new InvalidOperationException("The tender's approved estimate is unavailable; bid currency cannot be verified.");
            var estimateCurrency = schedule.EstimateCurrency?.Trim().ToUpperInvariant();
            var tender = await _db.TenderNotices.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, ct)
                ?? throw new InvalidOperationException("Tender notice not found.");
            var eligibleBids = await _db.TenderBids.AsNoTracking().Where(x =>
                x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId &&
                !x.IsLateRejected && x.SubmittedAt <= tender.SubmissionDeadline).ToListAsync(ct);
            var bidsById = eligibleBids.ToDictionary(x => x.Id);
            if (opening.TenderNoticeId != tenderNoticeId ||
                string.IsNullOrWhiteSpace(estimateCurrency) || opening.BidEntries == null ||
                opening.BidEntries.Count != eligibleBids.Count ||
                opening.BidEntries.Select(x => x.BidId).Distinct().Count() != opening.BidEntries.Count ||
                !opening.BidEntries.Select(x => x.BidId).ToHashSet().SetEquals(eligibleBids.Select(x => x.Id)) ||
                opening.BidEntries.Any(x => !bidsById.TryGetValue(x.BidId, out var bid) ||
                    x.VendorId != bid.VendorId || x.ReadOutAmount != bid.PriceAmount ||
                    !string.Equals(x.Currency?.Trim(), estimateCurrency, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(
                    "Bid progression is blocked because the public opening register does not reconcile every eligible bid and amount in the approved tender estimate currency. An independently approved FX conversion workflow is required.");
        }

        /// <summary>
        /// Scores every bid against one immutable weighting matrix per tender. The first valid
        /// scoring operation locks the weights; subsequent bids must use exactly the same matrix.
        /// </summary>
        public Task<TenderBid> ScoreBidAsync(Guid companyId, Guid bidId, decimal priceScore, decimal technicalScore,
            decimal localContentScore, decimal priceWeight, decimal technicalWeight, decimal localContentWeight, CancellationToken ct = default)
        {
            if (priceScore is < 0 or > 100 || technicalScore is < 0 or > 100 || localContentScore is < 0 or > 100)
                throw new InvalidOperationException("Each evaluation score must be between 0 and 100.");
            if (priceWeight < 0 || technicalWeight < 0 || localContentWeight < 0 ||
                Math.Abs(priceWeight + technicalWeight + localContentWeight - 1m) > 0.0001m)
                throw new InvalidOperationException("Evaluation weights must be non-negative and total exactly 100%.");

            return _db.InTransactionAsync(async token =>
            {
                var bid = await _db.TenderBids.FirstOrDefaultAsync(b => b.Id == bidId && b.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Bid not found.");
                if (bid.IsLateRejected) throw new InvalidOperationException("This bid was submitted after the deadline and cannot be scored.");
                var tender = await _db.TenderNotices.FirstOrDefaultAsync(t => t.Id == bid.TenderNoticeId && t.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Tender notice not found.");
                var schedule = await GetProcurementScheduleAsync(companyId, tender.Id, token)
                    ?? throw new InvalidOperationException("The tender has no procurement evaluation route.");
                await EnsureBidOpeningCurrencyIntegrityAsync(companyId, tender.Id, token);
                if (!schedule.EstimatedPriceUsd.HasValue || !schedule.EvaluationCommitteeThresholdUsd.HasValue ||
                    schedule.RequiresEvaluationCommittee == null)
                    throw new InvalidOperationException("Legacy or incomplete procurement estimates must be backfilled and evidenced before bid scoring.");
                if (schedule.RequiresEvaluationCommittee == true &&
                    !await _procurementLifecycle.IsEvaluationCommitteeVotingMemberAsync(companyId, tender.Id, _db.CurrentUserId ?? Guid.Empty, token))
                    throw new InvalidOperationException("Only a non-conflicted voting member of the appointed section 18 evaluation committee may score bids.");
                if (schedule.RequiresEvaluationCommittee == false &&
                    !await _procurementLifecycle.IsPmuEvaluationOfficerAsync(companyId, tender.Id, _db.CurrentUserId ?? Guid.Empty, token))
                    throw new InvalidOperationException("Only the recorded PMU evaluation officer may score bids on the below-threshold PMU route.");
                if (tender.Status != TenderStatus.Evaluation)
                    throw new InvalidOperationException("A tender must be in evaluation before bids can be scored.");

                await _db.AcquireTransactionLockAsync($"tender-evaluation-weights:{companyId:N}:{tender.Id:N}", token);
                var settingKey = $"tender.evaluation.weights:{tender.Id:N}";
                var setting = await _db.CompanySettings.FirstOrDefaultAsync(s => s.CompanyId == companyId && s.Key == settingKey, token);
                var requested = new TenderEvaluationWeights(priceWeight, technicalWeight, localContentWeight);
                if (setting == null)
                {
                    _db.CompanySettings.Add(new CompanySetting
                    {
                        CompanyId = companyId,
                        Key = settingKey,
                        Value = JsonSerializer.Serialize(requested)
                    });
                }
                else
                {
                    TenderEvaluationWeights? locked;
                    try { locked = JsonSerializer.Deserialize<TenderEvaluationWeights>(setting.Value); }
                    catch (JsonException) { throw new InvalidOperationException("The tender's locked evaluation weights are invalid; administrator review is required."); }
                    if (locked == null || locked != requested)
                        throw new InvalidOperationException("Evaluation weights are locked by the first scored bid and cannot be changed for this tender.");
                }

                var previousScores = new { bid.PriceScore, bid.TechnicalScore, bid.LocalContentScore, bid.TotalScore };
                bid.PriceScore = priceScore;
                bid.TechnicalScore = technicalScore;
                bid.LocalContentScore = localContentScore;
                bid.TotalScore = (priceScore * priceWeight) + (technicalScore * technicalWeight) + (localContentScore * localContentWeight);
                _audit.Record(companyId, _db.CurrentUserId, "Tender.BidScored", "PublicSector",
                    nameof(TenderBid), bid.Id, previousScores,
                    new { bid.PriceScore, bid.TechnicalScore, bid.LocalContentScore, bid.TotalScore,
                        PriceWeight = priceWeight, TechnicalWeight = technicalWeight, LocalContentWeight = localContentWeight });
                await _db.SaveChangesAsync(token);
                return bid;
            }, ct);
        }

        /// <summary>Submits the proposed winning bid to the configured multi-tier approval chain.
        /// The approval references the immutable bid ID, so a different vendor/bid cannot be substituted later.</summary>
        /// <summary>
        /// Award approval must be supported by a tender-scoped, independently accepted
        /// evaluation report in the immutable Section 69 file register. A later unreviewed,
        /// rejected or disposed revision invalidates the report until the latest revision is accepted.
        /// </summary>
        private async Task EnsureAcceptedEvaluationReportAsync(Guid companyId, Guid tenderNoticeId,
            CancellationToken ct)
        {
            var reports = await _procurementLifecycle.GetProcurementFileRegisterAsync(
                companyId, tenderNoticeId, ct);
            var evaluationReports = reports
                .Where(x => string.Equals(x.DocumentType, "EvaluationReport", StringComparison.Ordinal))
                .GroupBy(x => x.DocumentReference, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(x => x.VersionNumber).First())
                .ToList();
            if (evaluationReports.Count == 0 ||
                evaluationReports.Any(x => x.Status != "Accepted" || x.Disposed || x.UnderLegalHold))
                throw new InvalidOperationException(
                    "Award approval requires a current, independently accepted, retained and non-held EvaluationReport in the tender's Section 69 procurement file register.");
            foreach (var report in evaluationReports)
            {
                var attestationStatus = await _procurementLifecycle.GetEvaluationReportAttestationStatusAsync(
                    companyId, tenderNoticeId, report.ProposalEventId, report.Sha256, ct);
                if (!attestationStatus.Accepted || !attestationStatus.SnapshotCurrent)
                    throw new InvalidOperationException(
                        "Award approval requires a current, independently accepted structured evaluation-report attestation. " +
                        (attestationStatus.FailureReason ?? "The attestation is not accepted or current."));
            }
        }

        public Task<WorkflowRequest> SubmitAwardForApprovalAsync(Guid companyId, Guid tenderNoticeId,
            Guid winningVendorId, Guid submittedBy, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                // A single tender may have only one live approval request for a given winning bid.
                // The transaction-scoped lock closes the duplicate-submit race across API workers.
                await _db.AcquireTransactionLockAsync(
                    $"tender-award-submission:{companyId:N}:{tenderNoticeId:N}", token);
                var tender = await _db.TenderNotices.FirstOrDefaultAsync(t =>
                    t.Id == tenderNoticeId && t.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Tender notice not found.");
                if (tender.Status != TenderStatus.Evaluation)
                    throw new InvalidOperationException("Only a tender under evaluation can be submitted for award approval.");
                await EnsureBidOpeningCurrencyIntegrityAsync(companyId, tenderNoticeId, token);
                await EnsureAcceptedEvaluationReportAsync(companyId, tenderNoticeId, token);

                var eligibleBids = await _db.TenderBids.Where(b => b.CompanyId == companyId &&
                    b.TenderNoticeId == tenderNoticeId && !b.IsLateRejected).ToListAsync(token);
                if (eligibleBids.Count == 0 || eligibleBids.Any(b => b.TotalScore <= 0))
                    throw new InvalidOperationException("Every eligible bid must be scored before award approval.");
                var selected = eligibleBids.FirstOrDefault(b => b.VendorId == winningVendorId)
                    ?? throw new InvalidOperationException("The selected vendor has no eligible bid for this tender.");
                var highest = eligibleBids.OrderByDescending(b => b.TotalScore).ThenBy(b => b.PriceAmount)
                    .ThenBy(b => b.SubmittedAt).First();
                if (selected.Id != highest.Id)
                    throw new InvalidOperationException("Only the highest-scoring eligible bid can be submitted for award approval.");
                var vendor = await _db.Vendors.FirstOrDefaultAsync(v =>
                    v.Id == winningVendorId && v.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The selected vendor is not registered in this company.");
                EnsureVendorEligible(vendor);

                var existing = await _db.WorkflowRequests
                    .Where(w => w.CompanyId == companyId && w.RequestType == "TenderAward" &&
                        w.ReferenceTable == "TenderBid" && w.ReferenceId == selected.Id &&
                        w.Amount == selected.PriceAmount && w.FundCentreId == null &&
                        (w.Status == WorkflowStatus.Pending || w.Status == WorkflowStatus.Approved))
                    .OrderByDescending(w => w.CreatedAt)
                    .FirstOrDefaultAsync(token);
                if (existing != null)
                    return existing;

                var rejectedPrior = await _db.WorkflowRequests.AnyAsync(w =>
                    w.CompanyId == companyId && w.RequestType == "TenderAward" &&
                    w.ReferenceTable == "TenderBid" && w.ReferenceId == selected.Id &&
                    w.Amount == selected.PriceAmount && w.FundCentreId == null &&
                    w.Status == WorkflowStatus.Rejected, token);
                if (rejectedPrior)
                    throw new InvalidOperationException("A prior award submission was rejected. Resubmit it through the explicit rejected-award resubmission process so the previous decision and corrective rationale remain linked.");

                return await _approvalChains.SubmitForApprovalAsync(companyId, "TenderAward", selected.Id,
                    "TenderBid", submittedBy, selected.PriceAmount, null,
                    $"Approve award of tender {tender.TenderNo} to vendor {winningVendorId}.", token);
            }, ct);
        }

        /// <summary>
        /// Creates a new approval request for the same still-ranked winning bid after a prior
        /// rejection. The rejected request and its approval decisions remain unchanged; the new
        /// request explicitly links back to the rejected workflow and records the corrective rationale.
        /// </summary>
        public Task<WorkflowRequest> ResubmitRejectedAwardForApprovalAsync(
            Guid companyId, Guid tenderNoticeId, Guid winningVendorId, Guid rejectedWorkflowId,
            Guid submittedBy, string resubmissionReason, CancellationToken ct = default)
        {
            if (rejectedWorkflowId == Guid.Empty || string.IsNullOrWhiteSpace(resubmissionReason))
                throw new InvalidOperationException("The rejected workflow and a substantive corrective resubmission reason are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync(
                    $"tender-award-submission:{companyId:N}:{tenderNoticeId:N}", token);
                var tender = await _db.TenderNotices.FirstOrDefaultAsync(t =>
                    t.Id == tenderNoticeId && t.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Tender notice not found.");
                if (tender.Status != TenderStatus.Evaluation)
                    throw new InvalidOperationException("Only a tender under evaluation can be resubmitted for award approval.");
                await EnsureBidOpeningCurrencyIntegrityAsync(companyId, tenderNoticeId, token);
                await EnsureAcceptedEvaluationReportAsync(companyId, tenderNoticeId, token);

                var rejected = await _db.WorkflowRequests.Include(w => w.Approvals)
                    .FirstOrDefaultAsync(w => w.CompanyId == companyId && w.Id == rejectedWorkflowId &&
                        w.RequestType == "TenderAward" && w.ReferenceTable == "TenderBid" &&
                        w.Status == WorkflowStatus.Rejected, token)
                    ?? throw new InvalidOperationException("The referenced award workflow is not a rejected tender-award request in this company.");
                if (rejected.Approvals.Count == 0 || !rejected.Approvals.Any(a => !a.Approved))
                    throw new InvalidOperationException("The referenced rejected award workflow has no immutable rejection decision.");
                var selected = await _db.TenderBids.FirstOrDefaultAsync(b =>
                    b.CompanyId == companyId && b.TenderNoticeId == tenderNoticeId &&
                    b.Id == rejected.ReferenceId && b.VendorId == winningVendorId && !b.IsLateRejected, token)
                    ?? throw new InvalidOperationException("The rejected workflow does not reference this tender's eligible bid and selected vendor.");
                if (selected.PriceAmount != rejected.Amount)
                    throw new InvalidOperationException("The rejected workflow amount no longer matches the bid.");
                var eligibleBids = await _db.TenderBids.Where(b => b.CompanyId == companyId &&
                    b.TenderNoticeId == tenderNoticeId && !b.IsLateRejected).ToListAsync(token);
                if (eligibleBids.Count == 0 || eligibleBids.Any(b => b.TotalScore <= 0))
                    throw new InvalidOperationException("Every eligible bid must be scored before award approval can be resubmitted.");
                var highest = eligibleBids.OrderByDescending(b => b.TotalScore).ThenBy(b => b.PriceAmount)
                    .ThenBy(b => b.SubmittedAt).First();
                if (highest.Id != selected.Id)
                    throw new InvalidOperationException("The previously rejected bid is no longer the highest-scoring eligible bid and cannot be resubmitted for award.");
                var vendor = await _db.Vendors.FirstOrDefaultAsync(v =>
                    v.Id == winningVendorId && v.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The selected vendor is not registered in this company.");
                EnsureVendorEligible(vendor);

                var resubmissionNotes = $"Resubmission of rejected workflow {rejected.Id:D}. Reason: {resubmissionReason.Trim()}";
                var latestLive = await _db.WorkflowRequests
                    .Where(w => w.CompanyId == companyId && w.RequestType == "TenderAward" &&
                        w.ReferenceTable == "TenderBid" && w.ReferenceId == selected.Id &&
                        w.Amount == selected.PriceAmount && w.FundCentreId == null &&
                        (w.Status == WorkflowStatus.Pending || w.Status == WorkflowStatus.Approved))
                    .OrderByDescending(w => w.CreatedAt).FirstOrDefaultAsync(token);
                if (latestLive != null)
                {
                    if (latestLive.Notes == resubmissionNotes)
                        return latestLive;
                    throw new InvalidOperationException("A live award approval request already exists for this bid.");
                }

                var workflow = await _approvalChains.SubmitForApprovalAsync(companyId, "TenderAward",
                    selected.Id, "TenderBid", submittedBy, selected.PriceAmount, null, resubmissionNotes, token);
                _audit?.Record(companyId, submittedBy, "Tender.AwardResubmittedForApproval", "PublicSector",
                    nameof(TenderBid), selected.Id, new { RejectedWorkflowId = rejected.Id },
                    new { ResubmittedWorkflowId = workflow.Id, ResubmissionReason = resubmissionReason.Trim() });
                await _db.SaveChangesAsync(token);
                return workflow;
            }, ct);
        }

        /// <summary>Returns the immutable approval decisions for every award workflow
        /// associated with bids on this tender. Rejected attempts remain visible after resubmission.</summary>
        public async Task<IReadOnlyList<TenderAwardApprovalWorkflowHistory>> GetAwardApprovalHistoryAsync(
            Guid companyId, Guid tenderNoticeId, CancellationToken ct = default)
        {
            if (!await _db.TenderNotices.AnyAsync(x => x.CompanyId == companyId && x.Id == tenderNoticeId, ct))
                throw new InvalidOperationException("Tender notice not found.");

            var bidIds = await _db.TenderBids
                .Where(x => x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId)
                .Select(x => x.Id).ToListAsync(ct);
            if (bidIds.Count == 0) return Array.Empty<TenderAwardApprovalWorkflowHistory>();

            var workflows = await _db.WorkflowRequests
                .Include(x => x.Approvals)
                .Where(x => x.CompanyId == companyId && x.RequestType == "TenderAward" &&
                    x.ReferenceTable == "TenderBid" && bidIds.Contains(x.ReferenceId))
                .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
                .ToListAsync(ct);

            return workflows.Select(workflow => new TenderAwardApprovalWorkflowHistory(
                workflow.Id, workflow.Status, workflow.SubmittedBy, workflow.Amount,
                workflow.CreatedAt, workflow.Notes,
                workflow.Approvals.OrderBy(x => x.Tier).ThenBy(x => x.DecidedAt).ThenBy(x => x.Id)
                    .Select(decision => new TenderAwardApprovalDecision(
                        decision.Id, decision.Tier, decision.ApproverId, decision.Approved,
                        decision.Comments, decision.DecidedAt)).ToList()))
                .ToList();
        }

        public async Task<TenderNotice> AwardAsync(Guid companyId, Guid tenderNoticeId, Guid winningVendorId, string justification, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(justification))
                throw new InvalidOperationException("An award justification is required.");

            // Serialise finalisation for this tender. Without a transaction-scoped lock,
            // two independently approved bids could both pass the Evaluation-state check
            // and race to overwrite the awarded vendor.
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"tender-award:{companyId:N}:{tenderNoticeId:N}", token);
                var tender = await _db.TenderNotices.FirstOrDefaultAsync(t => t.Id == tenderNoticeId && t.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Tender notice not found.");
                if (tender.Status != TenderStatus.Evaluation)
                    throw new InvalidOperationException("Only a tender under evaluation can be awarded.");
                await EnsureBidOpeningCurrencyIntegrityAsync(companyId, tenderNoticeId, token);
                await EnsureAcceptedEvaluationReportAsync(companyId, tenderNoticeId, token);

                var winningBid = await _db.TenderBids.FirstOrDefaultAsync(b => b.CompanyId == companyId &&
                    b.TenderNoticeId == tenderNoticeId && b.VendorId == winningVendorId && !b.IsLateRejected, token)
                    ?? throw new InvalidOperationException("The selected vendor has no eligible bid for this tender.");
                var approvedWorkflow = await _db.WorkflowRequests.Include(w => w.Approvals)
                    .FirstOrDefaultAsync(w => w.CompanyId == companyId && w.RequestType == "TenderAward" &&
                        w.ReferenceTable == "TenderBid" && w.ReferenceId == winningBid.Id &&
                        w.Amount == winningBid.PriceAmount && w.FundCentreId == null &&
                        w.Status == WorkflowStatus.Approved && w.ApprovalChainId != null, token);
                if (approvedWorkflow == null || approvedWorkflow.Approvals.Count == 0 ||
                    approvedWorkflow.Approvals.Any(a => !a.Approved))
                    throw new InvalidOperationException("The selected bid must receive independent approval through the configured tender-award approval chain before award.");

                var winningVendor = await _db.Vendors.FirstOrDefaultAsync(v => v.Id == winningVendorId && v.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The selected vendor is no longer registered in this company.");
                EnsureVendorEligible(winningVendor);
                var eligibleBids = await _db.TenderBids
                    .Where(b => b.CompanyId == companyId && b.TenderNoticeId == tenderNoticeId && !b.IsLateRejected)
                    .ToListAsync(token);
                if (eligibleBids.Count == 0 || eligibleBids.Any(b => b.TotalScore <= 0))
                    throw new InvalidOperationException("Every eligible bid must be scored before the tender can be awarded.");
                var highestRankedBid = eligibleBids.OrderByDescending(b => b.TotalScore)
                    .ThenBy(b => b.PriceAmount).ThenBy(b => b.SubmittedAt).First();
                if (highestRankedBid.Id != winningBid.Id)
                    throw new InvalidOperationException("The award must go to the highest-scoring eligible bid (lowest price breaks a score tie).");

                var beforeAward = new { tender.Status, tender.AwardedVendorId, tender.AwardJustification };
                tender.Status = TenderStatus.Awarded;
                tender.AwardedVendorId = winningVendorId;
                tender.AwardJustification = justification;

                // Capture the actual award decision in the immutable lifecycle register
                // in this same transaction; it is the section 68 one-month deadline anchor.
                var awardActorId = _db.CurrentUserId ?? throw new InvalidOperationException("An authenticated award actor is required to finalise a procurement award.");
                await _procurementLifecycle.RecordTenderAwardFinalisedAsync(companyId, tenderNoticeId,
                    winningBid.Id, winningVendorId, approvedWorkflow.Id, justification, awardActorId, token);

                _audit.Record(companyId, _db.CurrentUserId, "Tender.Awarded", "PublicSector",
                    nameof(TenderNotice), tender.Id, beforeAward,
                    new { tender.Status, tender.AwardedVendorId, tender.AwardJustification,
                        WinningBidId = winningBid.Id, WinningBidAmount = winningBid.PriceAmount,
                        ApprovalWorkflowId = approvedWorkflow.Id });
                await _db.SaveChangesAsync(token);
                return tender;
            }, ct);
        }
    }

    /// <summary>
    /// Physical asset verification (barcode/RFID) for audits (PRD Module 16). The hardware
    /// scan itself (camera/RFID reader integration) is outside what this environment can build;
    /// the verification workflow, register-matching logic, and audit trail are real -- "ScannedTagValue"
    /// is whatever string a barcode scanner, RFID reader, or manual entry produces.
    /// </summary>
    public class AssetVerificationService
    {
        private readonly ApexErpDbContext _db;

        public AssetVerificationService(ApexErpDbContext db)
        {
            _db = db;
        }

        public Task<AssetVerificationBatch> StartBatchAsync(Guid companyId, string? location,
            Guid performedBy, CancellationToken ct = default)
        {
            if (performedBy == Guid.Empty)
                throw new InvalidOperationException("An authenticated asset-verification operator is required.");
            if (location != null && location.Trim().Length > 200)
                throw new InvalidOperationException("The verification location cannot exceed 200 characters.");

            return _db.InTransactionAsync(async token =>
            {
                var prefix = $"AVB-{DateTime.UtcNow:yyyy}-";
                await _db.AcquireTransactionLockAsync($"docno:{companyId:N}:{prefix}", token);
                var count = await _db.AssetVerificationBatches.IgnoreQueryFilters()
                    .CountAsync(batch => batch.CompanyId == companyId && batch.BatchNo.StartsWith(prefix), token);
                var batch = new AssetVerificationBatch
                {
                    CompanyId = companyId,
                    BatchNo = $"{prefix}{(count + 1):D5}",
                    VerificationDate = DateTime.UtcNow,
                    Location = string.IsNullOrWhiteSpace(location) ? null : location.Trim(),
                    PerformedBy = performedBy
                };
                _db.AssetVerificationBatches.Add(batch);
                new AuditService(_db).Record(companyId, performedBy, "AssetVerificationBatch.Started",
                    "FixedAssets", nameof(AssetVerificationBatch), batch.Id,
                    before: null, after: new { batch.BatchNo, batch.Location, batch.VerificationDate });
                await _db.SaveChangesAsync(token);
                return batch;
            }, ct);
        }

        /// <summary>Matches a scanned tag against the company asset register. Unknown tags are explicitly Unregistered.</summary>
        public Task<AssetVerificationScan> RecordScanAsync(Guid companyId, Guid batchId,
            string scannedTagValue, string? observedConditionNotes, CancellationToken ct = default,
            Guid? scannedBy = null)
        {
            if (string.IsNullOrWhiteSpace(scannedTagValue) || scannedTagValue.Trim().Length > 256)
                throw new InvalidOperationException("A scanned asset tag is required and must not exceed 256 characters.");
            if (!string.IsNullOrWhiteSpace(observedConditionNotes) && observedConditionNotes.Trim().Length > 1000)
                throw new InvalidOperationException("Asset condition notes cannot exceed 1,000 characters.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"asset-verification-batch:{companyId:N}:{batchId:N}", token);
                var batch = await _db.AssetVerificationBatches
                    .SingleOrDefaultAsync(x => x.Id == batchId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Verification batch not found.");
                var isCompleted = batch.IsComplete || await _db.AuditLogs.AnyAsync(a =>
                    a.CompanyId == companyId && a.EntityType == nameof(AssetVerificationBatch) &&
                    a.EntityId == batchId && a.Action == "AssetVerificationBatch.Completed", token);
                if (isCompleted)
                    throw new InvalidOperationException("A completed asset-verification batch is immutable; start a new batch for additional scans.");

                var tag = scannedTagValue.Trim();
                var canonicalTag = tag.ToUpperInvariant();
                if (await _db.AssetVerificationScans.AnyAsync(x =>
                    x.AssetVerificationBatchId == batchId && x.ScannedTagValue.ToUpper() == canonicalTag, token))
                    throw new InvalidOperationException("This asset tag has already been recorded in the verification batch.");

                var asset = await _db.FixedAssets.FirstOrDefaultAsync(a =>
                    a.CompanyId == companyId && a.AssetTagValue != null &&
                    a.AssetTagValue.ToUpper() == canonicalTag, token);
                var scan = new AssetVerificationScan
                {
                    AssetVerificationBatchId = batchId,
                    FixedAssetId = asset?.Id,
                    ScannedTagValue = tag,
                    ConditionNotes = string.IsNullOrWhiteSpace(observedConditionNotes) ? null : observedConditionNotes.Trim(),
                    Result = asset == null
                        ? AssetVerificationResult.Unregistered
                        : (!string.IsNullOrWhiteSpace(observedConditionNotes)
                            ? AssetVerificationResult.ConditionChanged : AssetVerificationResult.Found)
                };
                _db.AssetVerificationScans.Add(scan);
                new AuditService(_db).Record(companyId, scannedBy, "AssetVerificationScan.Recorded",
                    "FixedAssets", nameof(AssetVerificationScan), scan.Id,
                    before: null, after: new { batchId, scan.FixedAssetId, scan.ScannedTagValue,
                        scan.Result, scan.ConditionNotes });
                await _db.SaveChangesAsync(token);
                return scan;
            }, ct);
        }

        /// <summary>Closes the batch and records every active, tagged asset not found during scanning as Missing.</summary>
        public Task<AssetVerificationBatch> CompleteBatchAsync(Guid companyId, Guid batchId,
            CancellationToken ct = default, Guid? completedBy = null)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"asset-verification-batch:{companyId:N}:{batchId:N}", token);
                var batch = await _db.AssetVerificationBatches.Include(b => b.Scans)
                    .FirstOrDefaultAsync(b => b.Id == batchId && b.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Verification batch not found.");
                var alreadyCompleted = batch.IsComplete || await _db.AuditLogs.AnyAsync(a =>
                    a.CompanyId == companyId && a.EntityType == nameof(AssetVerificationBatch) &&
                    a.EntityId == batchId && a.Action == "AssetVerificationBatch.Completed", token);
                if (alreadyCompleted)
                {
                    batch.IsComplete = true;
                    return batch;
                }

                var scannedAssetIds = batch.Scans.Where(s => s.FixedAssetId.HasValue &&
                    s.Result != AssetVerificationResult.Unregistered)
                    .Select(s => s.FixedAssetId!.Value).ToHashSet();
                var allTaggedAssets = await _db.FixedAssets
                    .Where(a => a.CompanyId == companyId && a.Status == AssetStatus.Active &&
                        a.AssetTagValue != null && a.AssetTagValue != "")
                    .ToListAsync(token);

                var existingScans = batch.Scans.ToList();
                var missingScans = new List<AssetVerificationScan>();
                foreach (var asset in allTaggedAssets.Where(a => !scannedAssetIds.Contains(a.Id)))
                {
                    var missingScan = new AssetVerificationScan
                    {
                        AssetVerificationBatchId = batch.Id,
                        FixedAssetId = asset.Id,
                        ScannedTagValue = asset.AssetTagValue!,
                        Result = AssetVerificationResult.Missing
                    };
                    _db.AssetVerificationScans.Add(missingScan);
                    missingScans.Add(missingScan);
                }

                await _db.SaveChangesAsync(token);
                var finalScans = existingScans.Concat(missingScans).ToList();
                new AuditService(_db).Record(companyId, completedBy, "AssetVerificationBatch.Completed",
                    "FixedAssets", nameof(AssetVerificationBatch), batch.Id,
                    before: new { IsComplete = false },
                    after: new { IsComplete = true, ScanCount = finalScans.Count,
                        MissingCount = finalScans.Count(s => s.Result == AssetVerificationResult.Missing),
                        UnregisteredCount = finalScans.Count(s => s.Result == AssetVerificationResult.Unregistered) });
                await _db.SaveChangesAsync(token);
                batch.Scans = finalScans;
                batch.IsComplete = true;
                return batch;
            }, ct);
        }
    }
}
