using System.Diagnostics;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record GlLineRequest(Guid GlAccountId, decimal Debit, decimal Credit, string Currency,
        decimal ExchangeRate, Guid? CostCentreId = null, string? Narrative = null, Guid? FundCentreId = null, Guid? GrantId = null, Guid? TaxCodeId = null, Guid? ProjectId = null);

    /// <summary>Settings for the manual-journal controls (bound from configuration "Controls:JournalApproval").</summary>
    public sealed class JournalControlOptions
    {
        /// <summary>
        /// Segregation of duties. When false (the default) the person who prepared a manual journal cannot
        /// approve it. Set true only for single-user development or very small entities, and accept the
        /// reduced control.
        /// </summary>
        public bool AllowSelfApproval { get; set; }
    }

    /// <summary>
    /// The single place in the system that ever writes to journal_entries / journal_lines.
    /// Every sub-ledger (AR, AP, Payroll, Inventory, Fixed Assets, Bank, Manufacturing) calls
    /// this to auto-post to the GL, satisfying the PRD's "GL auto-posting >= 98%" success metric
    /// and the "sub-10-second auto-posting" strategic goal (Section 1.1 / 1.2).
    ///
    /// Integrity guarantees (repository audit findings 4-7, design document "atomic ledger posting"):
    ///   * every public operation runs inside one database transaction (joining the request's transaction);
    ///   * journal numbers are allocated under a transaction-scoped lock, with a unique index as backstop;
    ///   * a journal can be reversed at most once, atomically, and the reversal keeps every dimension tag
    ///     (cost centre, fund centre, grant) of the original;
    ///   * exchange rates must be positive, currencies valid, lines single-sided and the entry balanced;
    ///   * posting and period closing are serialised so a period cannot close mid-posting;
    ///   * account running balances are updated with atomic SQL increments (no lost updates);
    ///   * manual journals follow Draft -> Submitted -> Approved -> Posted with segregation of duties.
    /// </summary>
    public class GlPostingService
    {
        private readonly ApexErpDbContext _db;
        private readonly AuditService _audit;
        private readonly JournalControlOptions _controls;

        public GlPostingService(ApexErpDbContext db, AuditService audit, JournalControlOptions controls)
        {
            _db = db;
            _audit = audit;
            _controls = controls;
        }

        // =============================================================================================
        // System postings (AR, AP, payroll, inventory...) -- posted immediately
        // =============================================================================================

        /// <summary>
        /// Validates that debits == credits (in base/functional currency) and that the target
        /// accounting period is open, then persists the journal, updates GL account running
        /// balances, and returns the posted JournalEntry. Throws InvalidOperationException on
        /// any imbalance -- the system must never allow an unbalanced entry to post.
        /// </summary>
        public Task<JournalEntry> PostAsync(
            Guid companyId,
            DateTime entryDate,
            JournalSource source,
            string? description,
            string? reference,
            IEnumerable<GlLineRequest> lines,
            CancellationToken ct = default,
            Guid? postedBy = null)
        {
            // Preserve the authenticated request actor for every source-module posting, even
            // when a legacy service call does not pass postedBy explicitly.
            postedBy ??= _db.CurrentUserId;
            var lineList = lines.ToList();
            return _db.InTransactionAsync(
                token => PostCoreAsync(companyId, entryDate, source, description, reference, lineList,
                    postedBy, reversalOfId: null, allowInactiveAccounts: false, token),
                ct);
        }

        private async Task<JournalEntry> PostCoreAsync(
            Guid companyId, DateTime entryDate, JournalSource source, string? description, string? reference,
            IReadOnlyCollection<GlLineRequest> lines, Guid? postedBy, Guid? reversalOfId, bool allowInactiveAccounts,
            CancellationToken ct)
        {
            // Serialize posting against account-level cash-flow classification changes.
            // Acquire in stable account-id order so multi-line journals cannot deadlock.
            foreach (var accountId in lines.Select(line => line.GlAccountId)
                .Where(id => id != Guid.Empty).Distinct().OrderBy(id => id))
                await _db.AcquireTransactionLockAsync(
                    $"gl-account-cash-flow:{companyId:N}:{accountId:N}", ct);

            await EnsureFiscalYearOpenForPostingAsync(companyId, entryDate, source, reference, ct);
            if (reversalOfId == null) lines = await ApplyFxControlsAsync(companyId, entryDate, lines, ct);
            var validated = JournalValidator.ValidateLines(lines, allowZeroLines: true);
            var projectLines = validated.Where(x => x.Source.ProjectId.HasValue).ToList();
            if (projectLines.Count > 0)
            {
                var projectIds = projectLines.Select(x => x.Source.ProjectId!.Value).Distinct().ToList();
                var projects = await _db.Projects.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && projectIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);
                foreach (var line in projectLines)
                {
                    var project = projects.GetValueOrDefault(line.Source.ProjectId!.Value)
                        ?? throw new InvalidOperationException("A journal line project must belong to the posting company.");
                    if (entryDate.Date < project.StartDate.Date ||
                        (project.EndDate.HasValue && entryDate.Date > project.EndDate.Value.Date))
                        throw new InvalidOperationException($"Project {project.ProjectNo} is not active on the journal entry date.");
                    if (project.GrantId.HasValue && line.Source.GrantId != project.GrantId)
                        throw new InvalidOperationException($"Project {project.ProjectNo} requires its linked grant dimension on the journal line.");
                    if (project.CostCentreId.HasValue && line.Source.CostCentreId != project.CostCentreId)
                        throw new InvalidOperationException($"Project {project.ProjectNo} requires its configured cost-centre dimension on the journal line.");
                }
            }

            await ValidatePostingDimensionsAsync(companyId, entryDate, validated,
                allowHistoricalDimensions: reversalOfId.HasValue, ct);

            // Lock order: fiscal year -> period -> journal number. Posting and year-end close share this order.
            var period = await GetPeriodUnderLockAsync(companyId, entryDate, ct);
            EnsurePeriodOpen(period);

            var accounts = await LoadPostableAccountsAsync(companyId, validated.Select(v => v.Source.GlAccountId), allowInactiveAccounts, ct, reversalOfId == null ? source : null);

            var entryNo = await NextEntryNoAsync(companyId, entryDate, "JE", ct);

            var journal = new JournalEntry
            {
                CompanyId = companyId,
                EntryNo = entryNo,
                Description = description,
                EntryDate = entryDate,
                PeriodId = period.Id,
                Source = source,
                Reference = reference,
                Status = JournalStatus.Posted,
                ReversalOfId = reversalOfId,
                CreatedBy = postedBy,
                Lines = validated.Select(ToJournalLine).ToList()
            };

            _db.JournalEntries.Add(journal);
            await ApplyBalancesAsync(companyId, accounts, journal.Lines, ct);

            _audit.Record(companyId, postedBy, reversalOfId == null ? "Journal.Posted" : "Journal.ReversalPosted", "GL",
                nameof(JournalEntry), journal.Id, before: null,
                after: AuditPayload(journal.Status, journal.EntryNo, reversalOfId == null ? null : $"reverses {reversalOfId}"));

            await _db.SaveChangesAsync(ct);
            return journal;
        }

        /// <summary>
        /// Enforces company ownership and lifecycle validity for every accounting dimension at the
        /// ledger boundary. Source modules still perform their richer business validations; this
        /// shared check prevents manual journals and future posting paths from bypassing them.
        /// Reversals retain historical dimensions even when a cost centre, fund centre, grant or
        /// tax code has since been closed or expired, but those references must still belong here.
        /// </summary>
        private async Task ValidatePostingDimensionsAsync(
            Guid companyId, DateTime entryDate, IReadOnlyCollection<ValidatedLine> lines,
            bool allowHistoricalDimensions, CancellationToken ct)
        {
            var costCentreIds = lines.Where(x => x.Source.CostCentreId.HasValue)
                .Select(x => x.Source.CostCentreId!.Value).Distinct().ToList();
            if (costCentreIds.Count > 0)
            {
                var costCentres = await _db.CostCentres.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && costCentreIds.Contains(x.Id))
                    .ToListAsync(ct);
                if (costCentres.Count != costCentreIds.Count)
                    throw new InvalidOperationException("Every journal cost centre must belong to the posting company.");
                if (!allowHistoricalDimensions && costCentres.Any(x => !x.IsActive))
                    throw new InvalidOperationException("A journal cannot post to an inactive cost centre.");
            }

            var fundCentreIds = lines.Where(x => x.Source.FundCentreId.HasValue)
                .Select(x => x.Source.FundCentreId!.Value).Distinct().ToList();
            if (fundCentreIds.Count > 0)
            {
                var fundCentres = await _db.FundCentres.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && fundCentreIds.Contains(x.Id))
                    .ToListAsync(ct);
                if (fundCentres.Count != fundCentreIds.Count)
                    throw new InvalidOperationException("Every journal fund centre must belong to the posting company.");
                if (!allowHistoricalDimensions && fundCentres.Any(x => x.IsClosed))
                    throw new InvalidOperationException("A journal cannot post to a closed fund centre.");
            }

            var grantIds = lines.Where(x => x.Source.GrantId.HasValue)
                .Select(x => x.Source.GrantId!.Value).Distinct().ToList();
            if (grantIds.Count > 0)
            {
                var grants = await _db.Grants.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && grantIds.Contains(x.Id))
                    .ToListAsync(ct);
                if (grants.Count != grantIds.Count)
                    throw new InvalidOperationException("Every journal grant must belong to the posting company.");
                if (!allowHistoricalDimensions && grants.Any(x =>
                    x.Status != GrantStatus.Active || entryDate.Date < x.StartDate.Date ||
                    entryDate.Date > x.EndDate.Date))
                    throw new InvalidOperationException("A journal cannot post outside an active grant's approved date range.");
            }

            var taxCodeIds = lines.Where(x => x.Source.TaxCodeId.HasValue)
                .Select(x => x.Source.TaxCodeId!.Value).Distinct().ToList();
            if (taxCodeIds.Count > 0)
            {
                var taxCodes = await _db.TaxCodes.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && taxCodeIds.Contains(x.Id))
                    .ToListAsync(ct);
                if (taxCodes.Count != taxCodeIds.Count)
                    throw new InvalidOperationException("Every journal tax code must belong to the posting company.");
                if (!allowHistoricalDimensions && taxCodes.Any(x =>
                    !x.IsActive || entryDate.Date < x.EffectiveFrom.Date ||
                    (x.EffectiveTo.HasValue && entryDate.Date > x.EffectiveTo.Value.Date)))
                    throw new InvalidOperationException("A journal cannot post with an inactive or out-of-period tax code.");
            }
        }

        // =============================================================================================
        // Reversal (finding 4: atomic; finding 6: keeps dimension tags)
        // =============================================================================================

        /// <summary>
        /// Reverses a posted journal entry with an equal-and-opposite entry (period-end corrections,
        /// cancellations). All-or-nothing: the reversal journal, the balance updates, the link to the
        /// original and the original's Reversed status commit together or not at all. A journal can be
        /// reversed only once.
        /// </summary>
        public Task<JournalEntry> ReverseAsync(Guid companyId, Guid journalEntryId, DateTime reversalDate, string reason,
            CancellationToken ct = default, Guid? userId = null)
        {
            userId ??= _db.CurrentUserId;
            if (string.IsNullOrWhiteSpace(reason))
                throw new InvalidOperationException("A reason is required to reverse a journal entry.");

            return _db.InTransactionAsync(async token =>
            {
                // Global order: company accounting configuration before any journal/document lock.
                // This also protects direct GL reversal calls, not only subledger wrappers.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                // Serialise concurrent attempts to reverse the same journal.
                await _db.AcquireTransactionLockAsync($"journal:{journalEntryId:N}", token);

                var original = await LoadJournalAsync(companyId, journalEntryId, includeLines: true, token);

                if (original.Source == JournalSource.FxRevaluation)
                {
                    var allocatedInvoiceIds = original.Lines
                        .Where(line => line.Narrative != null)
                        .Select(line =>
                        {
                            const string marker = "ApexERP-FX-INV:";
                            var start = line.Narrative!.IndexOf(marker, StringComparison.Ordinal);
                            if (start < 0) return (Guid?)null;
                            var value = line.Narrative.Substring(start + marker.Length).Split(';')[0].Trim();
                            return Guid.TryParseExact(value, "N", out var id) ? id : (Guid?)null;
                        })
                        .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
                    var settlementNarratives = allocatedInvoiceIds.SelectMany(id => new[]
                    {
                        "AR settlement invoice " + id.ToString("N"),
                        "AP settlement invoice " + id.ToString("N")
                    }).ToArray();
                    if (settlementNarratives.Length > 0 && await _db.JournalLines.AnyAsync(line =>
                        line.JournalEntry!.CompanyId == companyId &&
                        line.JournalEntry.Status == JournalStatus.Posted &&
                        line.JournalEntry.EntryDate >= original.EntryDate &&
                        settlementNarratives.Contains(line.Narrative!), token))
                        throw new InvalidOperationException("An FX revaluation allocation already consumed by a posted AR/AP settlement cannot be reversed until the consuming settlements are reversed.");
                }

                if (original.Status == JournalStatus.Reversed)
                    throw new InvalidOperationException($"Journal entry {original.EntryNo} has already been reversed.");
                if (original.Status != JournalStatus.Posted)
                    throw new InvalidOperationException("Only posted journal entries can be reversed.");

                // Inventory valuation postings change cost layers and/or physical quantities as well
                // as the GL. A journal-only reversal would leave those source ledgers unchanged.
                // NRV reversals must be reassessed against remaining stock; write-off recoveries must
                // be evidenced by a physical count and a posted stock-restoration movement.
                var inventoryValuation = await _db.InventoryNrvAssessments.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.JournalEntryId == original.Id && x.Status == "Posted", token);
                if (inventoryValuation != null)
                {
                    var message = string.Equals(inventoryValuation.Kind, "WriteOff", StringComparison.OrdinalIgnoreCase)
                        ? "An inventory write-off cannot be reversed through a GL-only journal reversal. Verify recovered stock through a controlled physical inventory count and post the resulting inventory adjustment so quantity, location, traceability and valuation evidence are restored together."
                        : "An inventory NRV or obsolescence posting cannot be reversed through a GL-only journal reversal. Reassess the remaining stock under IAS 2 and post a source-aware valuation adjustment so cost layers and carrying values remain aligned.";
                    throw new InvalidOperationException(message);
                }
                if (await (from asset in _db.FixedAssets
                    join line in _db.JournalLines on asset.AcquisitionJournalLineId equals (Guid?)line.Id
                    where asset.CompanyId == companyId && line.JournalEntryId == original.Id
                    select asset.Id).AnyAsync(token))
                    throw new InvalidOperationException("A journal supporting a fixed-asset acquisition cannot be reversed through the standard workflow.");
                if (original.Source == JournalSource.YearEnd)
                    throw new InvalidOperationException("A fiscal-year closing journal cannot be reversed through the standard journal workflow. A controlled fiscal-year reopening process is required.");

                // Belt and braces for data written before the unique index existed.
                var alreadyReversed = await _db.JournalEntries.IgnoreQueryFilters()
                    .AnyAsync(j => j.CompanyId == companyId && j.ReversalOfId == original.Id, token);
                if (alreadyReversed)
                    throw new InvalidOperationException($"Journal entry {original.EntryNo} already has a reversal.");

                if (reversalDate.Date < original.EntryDate.Date)
                    throw new InvalidOperationException("The reversal date cannot be earlier than the original entry date.");

                // Equal and opposite -- INCLUDING every dimension tag, so cost-centre, fund-centre and grant
                // reports are neutralised exactly as the original was recorded.
                var reversedLines = original.Lines.Select(l => new GlLineRequest(
                    l.GlAccountId, l.Credit, l.Debit, l.Currency, l.ExchangeRate,
                    l.CostCentreId,
                    l.Narrative != null && l.Narrative.Contains("ApexERP-FX-INV:", StringComparison.Ordinal)
                        ? l.Narrative
                        : l.Narrative != null
                            ? $"Reversal: {l.Narrative}; reason: {reason}"
                            : $"Reversal: {reason}",
                    l.FundCentreId, l.GrantId, l.TaxCodeId, l.ProjectId)).ToList();

                var reversal = await PostCoreAsync(companyId, reversalDate, original.Source,
                    $"Reversal of {original.EntryNo}: {reason}", original.Reference, reversedLines,
                    userId, reversalOfId: original.Id, allowInactiveAccounts: true, token);

                original.Status = JournalStatus.Reversed;
                _audit.Record(companyId, userId, "Journal.Reversed", "GL", nameof(JournalEntry), original.Id,
                    before: new { status = JournalStatus.Posted.ToString() },
                    after: AuditPayload(JournalStatus.Reversed, original.EntryNo, $"reason: {reason}; reversal {reversal.EntryNo}"));
                await _db.SaveChangesAsync(token);

                return reversal;
            }, ct);
        }

        // =============================================================================================
        // Manual journal lifecycle: Draft -> Submitted -> Approved -> Posted
        // =============================================================================================

        /// <summary>Creates a Draft manual journal. Nothing touches the ledger or account balances yet.</summary>
        public Task<JournalEntry> CreateDraftAsync(Guid companyId, Guid userId, DateTime entryDate, string? description,
            string? reference, IEnumerable<GlLineRequest> lines, CancellationToken ct = default)
        {
            var lineList = lines.ToList();
            return _db.InTransactionAsync(async token =>
            {
                await EnsureFiscalYearOpenForPostingAsync(companyId, entryDate, JournalSource.Manual, reference, token);
                lineList = (await ApplyFxControlsAsync(companyId, entryDate, lineList, token)).ToList();
                var validated = JournalValidator.ValidateLines(lineList, allowZeroLines: false);

                var period = await GetPeriodUnderLockAsync(companyId, entryDate, token);
                EnsurePeriodOpen(period);
                await LoadPostableAccountsAsync(companyId, validated.Select(v => v.Source.GlAccountId), allowInactiveAccounts: false, token, JournalSource.Manual);

                var draftNo = await NextEntryNoAsync(companyId, entryDate, "DR", token);

                var draft = new JournalEntry
                {
                    CompanyId = companyId,
                    EntryNo = draftNo,
                    Description = description,
                    EntryDate = entryDate,
                    PeriodId = period.Id,
                    Source = JournalSource.Manual,
                    Reference = reference,
                    Status = JournalStatus.Draft,
                    CreatedBy = userId,
                    Lines = validated.Select(ToJournalLine).ToList()
                };
                _db.JournalEntries.Add(draft);

                _audit.Record(companyId, userId, "Journal.DraftCreated", "GL", nameof(JournalEntry), draft.Id,
                    before: null, after: AuditPayload(draft.Status, draft.EntryNo, null));
                await _db.SaveChangesAsync(token);
                return draft;
            }, ct);
        }

        public Task<JournalEntry> SubmitAsync(Guid companyId, Guid userId, Guid journalId, CancellationToken ct = default) =>
            TransitionAsync(companyId, journalId, JournalStatus.Submitted, userId, "Journal.Submitted", note: null, guard: null, ct);

        public Task<JournalEntry> ApproveAsync(Guid companyId, Guid approverId, Guid journalId, string? comment, CancellationToken ct = default) =>
            TransitionAsync(companyId, journalId, JournalStatus.Approved, approverId, "Journal.Approved", comment,
                entry => JournalWorkflow.EnsureSeparationOfDuties(entry.CreatedBy, approverId, _controls.AllowSelfApproval), ct);

        public Task<JournalEntry> RejectAsync(Guid companyId, Guid approverId, Guid journalId, string reason, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(reason))
                throw new InvalidOperationException("A reason is required to reject a journal entry.");
            return TransitionAsync(companyId, journalId, JournalStatus.Rejected, approverId, "Journal.Rejected", reason, guard: null, ct);
        }

        public Task<JournalEntry> CancelAsync(Guid companyId, Guid userId, Guid journalId, string? reason, CancellationToken ct = default) =>
            TransitionAsync(companyId, journalId, JournalStatus.Cancelled, userId, "Journal.Cancelled", reason, guard: null, ct);

        private Task<JournalEntry> TransitionAsync(Guid companyId, Guid journalId, JournalStatus target, Guid userId,
            string action, string? note, Action<JournalEntry>? guard, CancellationToken ct)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"journal:{journalId:N}", token);
                var entry = await LoadJournalAsync(companyId, journalId, includeLines: false, token);

                if (entry.Status == target) return entry;                       // repeated request: idempotent no-op
                if (entry.Source != JournalSource.Manual)
                    throw new InvalidOperationException("Only manual journals follow the approval workflow.");

                JournalWorkflow.EnsureTransition(entry.Status, target);
                guard?.Invoke(entry);

                var before = entry.Status;
                entry.Status = target;
                entry.UpdatedBy = userId;

                _audit.Record(companyId, userId, action, "GL", nameof(JournalEntry), entry.Id,
                    before: new { status = before.ToString() }, after: AuditPayload(target, entry.EntryNo, note));
                await _db.SaveChangesAsync(token);
                return entry;
            }, ct);
        }

        /// <summary>
        /// Posts an Approved manual journal to the ledger. Totals are re-validated from the persisted lines
        /// (never from anything the browser sent), the period must still be open, the final JE number is
        /// allocated, and balances are updated -- all in one transaction. Posting twice is a no-op.
        /// </summary>
        public Task<JournalEntry> PostApprovedAsync(Guid companyId, Guid userId, Guid journalId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                // Keep the same lock order as all source-module posting and reversal workflows.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"journal:{journalId:N}", token);
                var entry = await LoadJournalAsync(companyId, journalId, includeLines: true, token);

                if (entry.Status == JournalStatus.Posted) return entry;         // repeated request: idempotent no-op
                JournalWorkflow.EnsureTransition(entry.Status, JournalStatus.Posted);   // only Approved -> Posted

                await EnsureFiscalYearOpenForPostingAsync(companyId, entry.EntryDate, entry.Source, entry.Reference, token);
                var persisted = entry.Lines.Select(l => new GlLineRequest(l.GlAccountId, l.Debit, l.Credit, l.Currency,
                    l.ExchangeRate, l.CostCentreId, l.Narrative, l.FundCentreId, l.GrantId)).ToList();
                JournalValidator.ValidateLines(persisted, allowZeroLines: false);

                var period = await GetPeriodUnderLockAsync(companyId, entry.EntryDate, token);
                EnsurePeriodOpen(period);
                var accounts = await LoadPostableAccountsAsync(companyId, persisted.Select(p => p.GlAccountId), allowInactiveAccounts: false, token, JournalSource.Manual);

                var before = entry.Status;
                entry.EntryNo = await NextEntryNoAsync(companyId, entry.EntryDate, "JE", token);
                entry.PeriodId = period.Id;
                entry.Status = JournalStatus.Posted;
                entry.UpdatedBy = userId;

                await ApplyBalancesAsync(companyId, accounts, entry.Lines, token);

                _audit.Record(companyId, userId, "Journal.Posted", "GL", nameof(JournalEntry), entry.Id,
                    before: new { status = before.ToString() }, after: AuditPayload(JournalStatus.Posted, entry.EntryNo, null));
                await _db.SaveChangesAsync(token);
                return entry;
            }, ct);
        }

        /// <summary>Immutable audit history (who did what, when) for one journal, oldest first.</summary>
        public async Task<List<AuditLogEntry>> GetJournalHistoryAsync(Guid companyId, Guid journalId, CancellationToken ct = default)
        {
            return await _db.AuditLogs.IgnoreQueryFilters()
                .Where(a => a.CompanyId == companyId && a.EntityType == nameof(JournalEntry) && a.EntityId == journalId)
                .OrderBy(a => a.Timestamp)
                .ToListAsync(ct);
        }

        // =============================================================================================
        // Accounting periods
        // =============================================================================================

        /// <summary>
        /// Closes a period. Serialised against posting with the same lock, so no journal can slip into a period
        /// that is closing; refuses while journals are still Draft/Submitted/Approved in the period.
        /// Closing an already-closed period is a no-op.
        /// </summary>
        public Task<AccountingPeriod> ClosePeriodAsync(Guid companyId, Guid periodId, Guid userId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                var period = await LockPeriodByIdAsync(companyId, periodId, token);
                if (period.Status != PeriodStatus.Open) return period;

                var pending = await _db.JournalEntries.IgnoreQueryFilters().CountAsync(j =>
                    j.CompanyId == companyId && j.PeriodId == period.Id &&
                    (j.Status == JournalStatus.Draft || j.Status == JournalStatus.Submitted || j.Status == JournalStatus.Approved), token);
                if (pending > 0)
                    throw new InvalidOperationException(
                        $"Period {period.Year}-{period.PeriodNo:D2} still has {pending} unposted journal(s). Post, reject or cancel them before closing.");

                period.Status = PeriodStatus.Closed;
                period.ClosedBy = userId;
                period.ClosedAt = DateTime.UtcNow;

                _audit.Record(companyId, userId, "Period.Closed", "GL", nameof(AccountingPeriod), period.Id,
                    before: new { status = PeriodStatus.Open.ToString() },
                    after: new { status = PeriodStatus.Closed.ToString(), period = $"{period.Year}-{period.PeriodNo:D2}", correlationId = CorrelationId() });
                await _db.SaveChangesAsync(token);
                return period;
            }, ct);
        }

        /// <summary>
        /// Permanently locks a closed period against reopening. The close remains reversible until this explicit,
        /// reasoned and audited finalisation step is performed.
        /// </summary>
        public Task<AccountingPeriod> LockPeriodAsync(Guid companyId, Guid periodId, Guid userId, string reason, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(reason))
                throw new InvalidOperationException("A reason is required to lock a period.");

            return _db.InTransactionAsync(async token =>
            {
                var period = await LockPeriodByIdAsync(companyId, periodId, token);
                if (period.Status == PeriodStatus.Locked) return period;
                if (period.Status != PeriodStatus.Closed)
                    throw new InvalidOperationException("Only a closed period can be permanently locked.");

                var pending = await _db.JournalEntries.IgnoreQueryFilters().CountAsync(j =>
                    j.CompanyId == companyId && j.PeriodId == period.Id &&
                    (j.Status == JournalStatus.Draft || j.Status == JournalStatus.Submitted || j.Status == JournalStatus.Approved), token);
                if (pending > 0)
                    throw new InvalidOperationException("A period with unposted journals cannot be locked.");

                period.Status = PeriodStatus.Locked;
                _audit.Record(companyId, userId, "Period.Locked", "GL", nameof(AccountingPeriod), period.Id,
                    before: new { status = PeriodStatus.Closed.ToString() },
                    after: new { status = PeriodStatus.Locked.ToString(), period = $"{period.Year}-{period.PeriodNo:D2}", reason = reason.Trim(), correlationId = CorrelationId() });
                await _db.SaveChangesAsync(token);
                return period;
            }, ct);
        }

        /// <summary>Controlled re-opening of a Closed (not Locked) period. A reason is mandatory and audited.</summary>
        public Task<AccountingPeriod> ReopenPeriodAsync(Guid companyId, Guid periodId, Guid userId, string reason, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(reason))
                throw new InvalidOperationException("A reason is required to reopen a period.");

            return _db.InTransactionAsync(async token =>
            {
                var periodMeta = await _db.AccountingPeriods.IgnoreQueryFilters().Where(p => p.Id == periodId && p.CompanyId == companyId)
                    .Select(p => new { p.EndDate }).FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("Accounting period not found.");
                var startMonth = await _db.Companies.IgnoreQueryFilters().Where(c => c.Id == companyId)
                    .Select(c => c.FiscalYearStartMonth).FirstOrDefaultAsync(token);
                if (startMonth == 0) startMonth = 1;
                var fiscalStart = FiscalCalendar.FiscalYearStart(periodMeta.EndDate, startMonth);
                await _db.AcquireTransactionLockAsync($"fiscal-year-close:{companyId:N}:{fiscalStart:yyyyMMdd}", token);
                var period = await LockPeriodByIdAsync(companyId, periodId, token);
                if (period.Status == PeriodStatus.Open) return period;
                if (period.Status == PeriodStatus.Locked)
                    throw new InvalidOperationException("A locked period cannot be reopened.");
                if (await IsFiscalYearClosedAsync(companyId, period.EndDate, token))
                    throw new InvalidOperationException("A period in a completed fiscal year cannot be reopened through the monthly workflow. A controlled fiscal-year reopening process is required.");

                period.Status = PeriodStatus.Open;
                period.ClosedBy = null;
                period.ClosedAt = null;

                _audit.Record(companyId, userId, "Period.Reopened", "GL", nameof(AccountingPeriod), period.Id,
                    before: new { status = PeriodStatus.Closed.ToString() },
                    after: new { status = PeriodStatus.Open.ToString(), period = $"{period.Year}-{period.PeriodNo:D2}", reason, correlationId = CorrelationId() });
                await _db.SaveChangesAsync(token);
                return period;
            }, ct);
        }

        private async Task<AccountingPeriod> LockPeriodByIdAsync(Guid companyId, Guid periodId, CancellationToken ct)
        {
            var meta = await _db.AccountingPeriods.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.Id == periodId && p.CompanyId == companyId)
                .Select(p => new { p.Year, p.PeriodNo })
                .FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("Accounting period not found.");

            await _db.AcquireTransactionLockAsync(JournalNumbering.PeriodLockKey(companyId, meta.Year, meta.PeriodNo), ct);

            // Re-read after the lock is held so the status is current.
            return await _db.AccountingPeriods.IgnoreQueryFilters()
                .FirstAsync(p => p.Id == periodId && p.CompanyId == companyId, ct);
        }

        // =============================================================================================
        // Helpers
        // =============================================================================================

        private static JournalLine ToJournalLine(ValidatedLine v) => new()
        {
            GlAccountId = v.Source.GlAccountId,
            Debit = v.Debit,
            Credit = v.Credit,
            Currency = v.Currency,
            ExchangeRate = v.Source.ExchangeRate,
            BaseDebit = v.BaseDebit,
            BaseCredit = v.BaseCredit,
            CostCentreId = v.Source.CostCentreId,
            Narrative = v.Source.Narrative,
            FundCentreId = v.Source.FundCentreId,
            GrantId = v.Source.GrantId,
            TaxCodeId = v.Source.TaxCodeId,
            ProjectId = v.Source.ProjectId
        };

        private async Task EnsureFiscalYearOpenForPostingAsync(Guid companyId, DateTime entryDate, JournalSource source, string? reference, CancellationToken ct)
        {
            if (_db.CurrentCompanyId.HasValue && _db.CurrentCompanyId.Value != companyId && !_db.AllowCrossTenant)
                throw new UnauthorizedAccessException("Ledger posting must use the authenticated company context or an explicit, signed cross-company workflow scope.");
            // Lock before reading currency/fiscal-year settings so a concurrent configuration update
            // cannot pass its no-postings check while this journal is being assembled.
            await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, ct);
            var startMonth = await _db.Companies.IgnoreQueryFilters().Where(c => c.Id == companyId)
                .Select(c => c.FiscalYearStartMonth).FirstOrDefaultAsync(ct);
            if (startMonth == 0) startMonth = 1; // Company defaults to January for legacy records.
            if (startMonth is < 1 or > 12) throw new InvalidOperationException("The company fiscal-year start month is invalid.");
            var fiscalStart = FiscalCalendar.FiscalYearStart(entryDate, startMonth);
            var fiscalEnd = fiscalStart.AddYears(1).AddDays(-1);
            var closeReference = $"FY-CLOSE:{fiscalStart:yyyyMMdd}:{fiscalEnd:yyyyMMdd}";
            await _db.AcquireTransactionLockAsync($"fiscal-year-close:{companyId:N}:{fiscalStart:yyyyMMdd}", ct);

            if (source == JournalSource.YearEnd)
            {
                if (!string.Equals(reference, closeReference, StringComparison.Ordinal))
                    throw new InvalidOperationException("A YearEnd journal must use the controlled fiscal-year close reference.");
                var duplicate = await _db.JournalEntries.IgnoreQueryFilters().AnyAsync(j => j.CompanyId == companyId &&
                    j.Source == JournalSource.YearEnd && j.Reference == closeReference, ct);
                if (duplicate) throw new InvalidOperationException("A fiscal-year closing journal already exists for this year.");
                return;
            }

            if (await IsFiscalYearClosedAsync(companyId, entryDate, ct))
                throw new InvalidOperationException($"Fiscal year {fiscalStart:yyyy-MM-dd} to {fiscalEnd:yyyy-MM-dd} has completed its year-end close. No further journals may be posted to that year.");
        }

        private async Task<bool> IsFiscalYearClosedAsync(Guid companyId, DateTime date, CancellationToken ct)
        {
            var startMonth = await _db.Companies.IgnoreQueryFilters().Where(c => c.Id == companyId)
                .Select(c => c.FiscalYearStartMonth).FirstOrDefaultAsync(ct);
            if (startMonth == 0) startMonth = 1;
            if (startMonth is < 1 or > 12) throw new InvalidOperationException("The company fiscal-year start month is invalid.");
            var fiscalStart = FiscalCalendar.FiscalYearStart(date, startMonth);
            var fiscalEnd = fiscalStart.AddYears(1).AddDays(-1);
            var reference = $"FY-CLOSE:{fiscalStart:yyyyMMdd}:{fiscalEnd:yyyyMMdd}";
            if (await _db.JournalEntries.IgnoreQueryFilters().AnyAsync(j => j.CompanyId == companyId && j.Source == JournalSource.YearEnd &&
                j.Reference == reference && j.Status == JournalStatus.Posted, ct)) return true;
            var finalPeriodId = await _db.AccountingPeriods.IgnoreQueryFilters().Where(p => p.CompanyId == companyId &&
                p.Year == fiscalEnd.Year && p.PeriodNo == fiscalEnd.Month).Select(p => p.Id).FirstOrDefaultAsync(ct);
            return finalPeriodId != Guid.Empty && await _db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.CompanyId == companyId &&
                a.Action == "FiscalYear.CloseNoPnlActivity" && a.EntityId == finalPeriodId, ct);
        }

        private static void EnsurePeriodOpen(AccountingPeriod period)
        {
            if (period.Status != PeriodStatus.Open)
                throw new InvalidOperationException(
                    $"Accounting period {period.Year}-{period.PeriodNo:D2} is {period.Status} and cannot accept new postings.");
        }

        private async Task<JournalEntry> LoadJournalAsync(Guid companyId, Guid journalId, bool includeLines, CancellationToken ct)
        {
            var query = _db.JournalEntries.IgnoreQueryFilters().Where(j => j.Id == journalId && j.CompanyId == companyId);
            if (includeLines) query = query.Include(j => j.Lines);
            return await query.FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException("Journal entry not found.");
        }

        /// <summary>
        /// GL-004. Off unless the company configures it (settings gl.fx.*):
        ///   gl.fx.rateTolerancePct   - a foreign-currency line's rate must be within this % of the effective
        ///                              direct or inverse rate to the company's functional currency.
        ///   gl.fx.rateMaxAgeDays     - maximum age of the effective quote (default 7 days).
        ///   gl.fx.roundingAccountId - a small functional-currency imbalance caused by rounding is posted here.
        /// </summary>
        private async Task<IReadOnlyCollection<GlLineRequest>> ApplyFxControlsAsync(Guid companyId, DateTime entryDate, IReadOnlyCollection<GlLineRequest> lines, CancellationToken ct)
        {
            var settings = await _db.CompanySettings.Where(x => x.CompanyId == companyId && x.Key.StartsWith("gl.fx.")).ToDictionaryAsync(x => x.Key, x => x.Value, ct);
            if (settings.Count == 0) return lines;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var functionalCurrency = await _db.Companies.IgnoreQueryFilters()
                .Where(c => c.Id == companyId)
                .Select(c => c.FunctionalCurrency).SingleAsync(ct);
            functionalCurrency = functionalCurrency?.Trim().ToUpperInvariant() ?? string.Empty;
            if (JournalValidator.NormaliseCurrency(functionalCurrency) is null)
                throw new InvalidOperationException("The company's functional currency is not a valid three-letter currency code.");
            var list = lines.ToList();

            if (settings.TryGetValue("gl.fx.rateTolerancePct", out var tolText))
            {
                if (!decimal.TryParse(tolText, System.Globalization.NumberStyles.Number, inv, out var tolerance) ||
                    tolerance < 0m)
                    throw new InvalidOperationException("The configured FX rate tolerance must be a valid non-negative percentage.");

                var maxAge = 7;
                if (settings.TryGetValue("gl.fx.rateMaxAgeDays", out var ageText) &&
                    (!int.TryParse(ageText, System.Globalization.NumberStyles.Integer, inv, out maxAge) || maxAge < 0))
                    throw new InvalidOperationException("The configured FX rate maximum age must be a valid non-negative whole number of days.");

                foreach (var cur in list.Select(l => JournalValidator.NormaliseCurrency(l.Currency))
                    .Where(c => c != null && c != functionalCurrency).Distinct().ToList())
                {
                    var rateStart = entryDate.Date.AddDays(-maxAge);
                    var rateEnd = entryDate.Date.AddDays(1);
                    var rates = await _db.ExchangeRates.Where(r => r.CompanyId == companyId &&
                        r.RateDate >= rateStart && r.RateDate < rateEnd && r.Rate > 0m &&
                        ((r.FromCurrency.ToUpper() == cur && r.ToCurrency.ToUpper() == functionalCurrency) ||
                         (r.FromCurrency.ToUpper() == functionalCurrency && r.ToCurrency.ToUpper() == cur)))
                        .ToListAsync(ct);
                    var selected = ExchangeRateResolver.SelectEffectiveRate(
                        rates.Where(r => r.FromCurrency.Equals(cur, StringComparison.OrdinalIgnoreCase)),
                        rates.Where(r => r.FromCurrency.Equals(functionalCurrency, StringComparison.OrdinalIgnoreCase)),
                        entryDate)
                        ?? throw new InvalidOperationException($"No {cur}/{functionalCurrency} exchange rate is on file within {maxAge} days of {entryDate:yyyy-MM-dd}. Record the rate first.");
                    var effectiveRate = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                    foreach (var line in list.Where(x => JournalValidator.NormaliseCurrency(x.Currency) == cur))
                    {
                        var deviation = Math.Abs(line.ExchangeRate - effectiveRate) / effectiveRate * 100m;
                        if (deviation > tolerance)
                            throw new InvalidOperationException($"The {cur} rate {line.ExchangeRate} differs from the functional-currency rate on file ({effectiveRate} on {selected.Rate.RateDate:yyyy-MM-dd}) by {deviation:0.##}%, more than the {tolerance}% allowed.");
                    }
                }
            }

            if (settings.TryGetValue("gl.fx.roundingAccountId", out var accText))
            {
                if (!Guid.TryParse(accText, out var roundingAccountId) || roundingAccountId == Guid.Empty)
                    throw new InvalidOperationException("The configured FX rounding account identifier is invalid.");

                var roundingTolerance = 0.05m;
                if (settings.TryGetValue("gl.fx.roundingTolerance", out var rtText) &&
                    (!decimal.TryParse(rtText, System.Globalization.NumberStyles.Number, inv, out roundingTolerance) ||
                     roundingTolerance < 0m))
                    throw new InvalidOperationException("The configured FX rounding tolerance must be a valid non-negative amount.");

                var roundingAccount = await _db.GlAccounts.AsNoTracking().FirstOrDefaultAsync(account =>
                    account.CompanyId == companyId && account.Id == roundingAccountId, ct)
                    ?? throw new InvalidOperationException("The configured FX rounding account does not belong to this company.");
                if (!roundingAccount.IsActive || !roundingAccount.IsPostable ||
                    roundingAccount.Type is not (GlAccountType.Income or GlAccountType.Expense))
                    throw new InvalidOperationException("The FX rounding account must be active, postable and classified as Income or Expense.");

                var diff = list.Sum(l => JournalValidator.Round(l.Debit * l.ExchangeRate)) - list.Sum(l => JournalValidator.Round(l.Credit * l.ExchangeRate));
                if (diff != 0m && Math.Abs(diff) <= roundingTolerance)
                    list.Add(diff > 0m
                        ? new GlLineRequest(roundingAccountId, 0m, diff, functionalCurrency, 1m, null, "FX rounding difference")
                        : new GlLineRequest(roundingAccountId, -diff, 0m, functionalCurrency, 1m, null, "FX rounding difference"));
            }
            return list;
        }

        /// <summary>
        /// Takes the period lock, then returns the period, creating it on first use. The period is read without
        /// tracking so its status is always current for the check that follows.
        /// </summary>
        private async Task<AccountingPeriod> GetPeriodUnderLockAsync(Guid companyId, DateTime date, CancellationToken ct)
        {
            await _db.AcquireTransactionLockAsync(JournalNumbering.PeriodLockKey(companyId, date.Year, date.Month), ct);

            var existing = await _db.AccountingPeriods.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(p => p.CompanyId == companyId && p.Year == date.Year && p.PeriodNo == date.Month, ct);
            if (existing != null) return existing;

            var start = new DateTime(date.Year, date.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var period = new AccountingPeriod
            {
                CompanyId = companyId,
                Year = date.Year,
                PeriodNo = date.Month,
                StartDate = start,
                EndDate = start.AddMonths(1).AddDays(-1),
                Status = PeriodStatus.Open
            };
            _db.AccountingPeriods.Add(period);
            await _db.SaveChangesAsync(ct);
            return period;
        }

        private async Task<Dictionary<Guid, GlAccount>> LoadPostableAccountsAsync(Guid companyId, IEnumerable<Guid> accountIds,
            bool allowInactiveAccounts, CancellationToken ct, JournalSource? source = null)
        {
            var ids = accountIds.Distinct().ToList();
            var accounts = await _db.GlAccounts.IgnoreQueryFilters().AsNoTracking()
                .Where(a => ids.Contains(a.Id) && a.CompanyId == companyId)
                .ToDictionaryAsync(a => a.Id, ct);

            foreach (var id in ids)
            {
                if (!accounts.TryGetValue(id, out var account))
                    throw new InvalidOperationException($"GL account {id} not found.");
                if (!allowInactiveAccounts && !account.IsActive)
                    throw new InvalidOperationException($"GL account {account.Code} - {account.Name} is inactive and cannot be posted to.");

                // GL-002: header accounts take no postings, and an account may be limited to certain kinds of transaction.
                // Reversals pass no source so a later restriction can never block correcting history.
                if (source != null)
                {
                    if (!account.IsPostable)
                        throw new InvalidOperationException($"GL account {account.Code} - {account.Name} is a header account and cannot be posted to.");
                    if (!string.IsNullOrWhiteSpace(account.AllowedSourcesCsv) &&
                        !account.AllowedSourcesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(source.Value.ToString(), StringComparer.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"GL account {account.Code} - {account.Name} does not accept {source} postings (allowed: {account.AllowedSourcesCsv}).");
                }
            }
            return accounts;
        }

        /// <summary>
        /// Allocates the next journal number for the month. The number lock is held until the surrounding
        /// transaction ends, so two concurrent postings can never read the same "last number"; the unique
        /// (CompanyId, EntryNo) index remains as a final safeguard.
        /// </summary>
        private async Task<string> NextEntryNoAsync(Guid companyId, DateTime date, string kind, CancellationToken ct)
        {
            var prefix = JournalNumbering.Prefix(kind, date);
            await _db.AcquireTransactionLockAsync(JournalNumbering.NumberLockKey(companyId, prefix), ct);

            // Highest existing number for the prefix (shorter strings sort first, so order by length then value).
            var last = await _db.JournalEntries.IgnoreQueryFilters()
                .Where(j => j.CompanyId == companyId && j.EntryNo.StartsWith(prefix))
                .OrderByDescending(j => j.EntryNo.Length)
                .ThenByDescending(j => j.EntryNo)
                .Select(j => j.EntryNo)
                .FirstOrDefaultAsync(ct);

            return JournalNumbering.Format(prefix, JournalNumbering.NextSequence(last, prefix));
        }

        /// <summary>
        /// Updates running account balances with atomic SQL increments (not read-modify-write), in a fixed
        /// account order so concurrent postings that touch the same accounts cannot deadlock.
        /// (Asset/Expense: debit increases; Liability/Equity/Income: credit increases.)
        /// </summary>
        private async Task ApplyBalancesAsync(Guid companyId, IDictionary<Guid, GlAccount> accounts,
            IEnumerable<JournalLine> lines, CancellationToken ct)
        {
            var deltas = new SortedDictionary<Guid, decimal>();
            foreach (var line in lines)
            {
                var account = accounts[line.GlAccountId];
                var net = IsDebitNormal(account.Type)
                    ? line.BaseDebit - line.BaseCredit
                    : line.BaseCredit - line.BaseDebit;
                deltas[line.GlAccountId] = (deltas.TryGetValue(line.GlAccountId, out var running) ? running : 0m) + net;
            }

            foreach (var item in deltas)
            {
                var accountId = item.Key;
                var delta = item.Value;
                if (delta == 0m) continue;

                await _db.GlAccounts.IgnoreQueryFilters()
                    .Where(a => a.Id == accountId && a.CompanyId == companyId)
                    .ExecuteUpdateAsync(set => set.SetProperty(a => a.CurrentBalance, a => a.CurrentBalance + delta), ct);
            }
        }

        private static bool IsDebitNormal(GlAccountType type) =>
            type is GlAccountType.Asset or GlAccountType.Expense;

        private static string? CorrelationId() => Activity.Current?.TraceId.ToString();

        private static object AuditPayload(JournalStatus status, string entryNo, string? note) =>
            new { status = status.ToString(), entryNo, note, correlationId = CorrelationId() };
    }
}
