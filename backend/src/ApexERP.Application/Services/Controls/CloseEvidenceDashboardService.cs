using System.Security.Cryptography;
using System.IO.Compression;
using System.Text;
using ApexERP.Domain.Common;
using ApexERP.Domain.Controls;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    /// <summary>Period-close checklist (spec 24.2 D). Automatic tasks are evaluated from live data; manual tasks need a named person.</summary>
    public class PeriodCloseService
    {
        private readonly ApexErpDbContext _db;
        private readonly SettingsService _settings;
        private readonly AuditService _audit;
        private readonly ApService _ap;

        public PeriodCloseService(ApexErpDbContext db, SettingsService settings, AuditService audit, ApService? ap = null)
        {
            _db = db; _settings = settings; _audit = audit;
            _ap = ap ?? new ApService(db, new GlPostingService(db, audit, new JournalControlOptions()));
        }

        private static readonly (string Code, string Description, bool Auto)[] Standard =
        {
            ("NO_DRAFT_JOURNALS", "No draft or submitted journals remain in the period", true),
            ("JOURNAL_PERIOD_ALIGNMENT", "Journal dates and assigned accounting periods agree", true),
            ("SUBLEDGERS_RECONCILED", "All subledger and control areas reconciled to the GL (no unexplained differences)", true),
            ("BANK_RECS_CERTIFIED", "Every bank account has a certified reconciliation dated exactly on period end", true),
            ("BANK_STATEMENTS_RESOLVED", "Every imported bank statement overlapping the period is authenticated and completeness-certified or formally rejected", true),
            ("SUPPLIER_CREDIT_NOTES_POSTED", "Supplier credit notes and applications have exact AP journals and controlled reversal chains", true),
            ("FX_REVALUATION_COMPLETE", "Foreign-currency monetary balances are revalued at the period-end rate with no missing rates or unposted adjustments", true),
            ("SCHEDULES_POSTED", "Accrual, prepayment and revenue schedules due in the period are posted", true),
            ("NO_CRITICAL_EXCEPTIONS", "No open critical control exceptions", true),
            ("TRIAL_BALANCE_BALANCES", "Trial balance debits equal credits", true),
            ("DEPRECIATION_REVIEWED", "Depreciation for the period has been run and reviewed", false),
            ("MANAGER_CERTIFICATION", "Finance manager certifies the period is complete and accurate", false),
        };

        public async Task<List<PeriodCloseTask>> EnsureChecklistAsync(Guid companyId, Guid periodId, CancellationToken ct = default)
        {
            // Serialize initialization across requests before reading the existing tasks.
            // The transaction ends before evaluation, which can also be invoked independently.
            {
            await using var transaction = await _db.Database.BeginTransactionAsync(ct);
            await _db.AcquireTransactionLockAsync("period-close-checklist:" + companyId.ToString("N") + ":" + periodId.ToString("N"), ct);
            var period = await _db.AccountingPeriods.FirstOrDefaultAsync(p => p.Id == periodId && p.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Period not found.");
            var existing = await _db.PeriodCloseTasks.Where(t => t.CompanyId == companyId && t.PeriodId == periodId).ToListAsync(ct);
            var nextSortOrder = existing.Count == 0 ? 0 : existing.Max(t => t.SortOrder);
            var addedStandardTasks = false;
            foreach (var (code, desc, auto) in Standard)
            {
                if (existing.Any(t => t.Code == code)) continue;
                _db.PeriodCloseTasks.Add(new PeriodCloseTask { CompanyId = companyId, PeriodId = periodId, Code = code, Description = desc, IsAutomatic = auto, SortOrder = ++nextSortOrder });
                addedStandardTasks = true;
            }
            if (addedStandardTasks)
            {
                await _db.SaveChangesAsync(ct);
                existing = await _db.PeriodCloseTasks.Where(t => t.CompanyId == companyId && t.PeriodId == periodId).ToListAsync(ct);
            }
            var fiscalYearStartMonth = await _db.Companies.Where(c => c.Id == companyId).Select(c => c.FiscalYearStartMonth).FirstOrDefaultAsync(ct);
            var fiscalEnd = FiscalCalendar.FiscalYearStart(period.EndDate, fiscalYearStartMonth).AddYears(1).AddDays(-1);
            if (period.EndDate.Date == fiscalEnd.Date && !existing.Any(t => t.Code == "YEAR_END_CLOSE_JOURNAL"))
                _db.PeriodCloseTasks.Add(new PeriodCloseTask { CompanyId = companyId, PeriodId = periodId, Code = "YEAR_END_CLOSE_JOURNAL",
                    Description = "Fiscal-year income and expense balances transferred to the configured retained-earnings account", IsAutomatic = true, SortOrder = existing.Count + 1 });
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            }
            return await EvaluateAsync(companyId, periodId, ct);
        }

        public async Task<List<PeriodCloseTask>> EvaluateAsync(Guid companyId, Guid periodId, CancellationToken ct = default)
        {
            var period = await _db.AccountingPeriods.FirstAsync(p => p.Id == periodId && p.CompanyId == companyId, ct);
            var tasks = await _db.PeriodCloseTasks.Where(t => t.CompanyId == companyId && t.PeriodId == periodId).OrderBy(t => t.SortOrder).ToListAsync(ct);
            foreach (var t in tasks.Where(t => t.IsAutomatic))
            {
                var (ok, note) = await CheckAsync(companyId, period, t.Code, ct);
                t.Status = ok ? "Done" : "Blocked"; t.Note = note;
                if (ok) { t.CompletedAt ??= DateTime.UtcNow; } else { t.CompletedAt = null; }
            }
            // A manager's certification is no longer valid when a live control
            // becomes blocked. Require a new certification after remediation.
            if (tasks.Any(t => t.IsAutomatic && t.Status != "Done"))
            {
                var certification = tasks.FirstOrDefault(t => t.Code == "MANAGER_CERTIFICATION");
                if (certification != null && certification.Status == "Done")
                {
                    certification.Status = "Open";
                    certification.CompletedBy = null;
                    certification.CompletedAt = null;
                    certification.Note = "Certification invalidated by an outstanding automatic control.";
                }
            }
            await _db.SaveChangesAsync(ct);
            return tasks;
        }

        private async Task<(bool, string)> CheckAsync(Guid companyId, AccountingPeriod p, string code, CancellationToken ct)
        {
            switch (code)
            {
                case "NO_DRAFT_JOURNALS":
                {
                    var start = p.StartDate.Date;
                    var end = p.EndDate.Date.AddDays(1);
                    var n = await _db.JournalEntries.CountAsync(j => j.CompanyId == companyId && (j.PeriodId == p.Id || (j.EntryDate >= start && j.EntryDate < end)) && (j.Status == JournalStatus.Draft || j.Status == JournalStatus.Submitted || j.Status == JournalStatus.Approved), ct);
                    return (n == 0, n == 0 ? "None outstanding." : $"{n} journal(s) are not yet posted or cancelled.");
                }
                case "JOURNAL_PERIOD_ALIGNMENT":
                {
                    var start = p.StartDate.Date;
                    var end = p.EndDate.Date.AddDays(1);
                    var mismatches = await _db.JournalEntries.AsNoTracking()
                        .Where(j => j.CompanyId == companyId &&
                            ((j.PeriodId == p.Id && (j.EntryDate < start || j.EntryDate >= end)) ||
                             (j.PeriodId != p.Id && j.EntryDate >= start && j.EntryDate < end)))
                        .Select(j => j.EntryNo).ToListAsync(ct);
                    return (mismatches.Count == 0, mismatches.Count == 0 ? "All journal dates align with the assigned period." :
                        $"{mismatches.Count} journal(s) have inconsistent period assignments: {string.Join(", ", mismatches.Take(10))}.");
                }
                case "SUBLEDGERS_RECONCILED":
                {
                    var bad = new List<string>();
                    foreach (var area in ReconciliationService.Areas)
                    {
                        // A reconciliation for a later date is not evidence for this period end.
                        var latest = await _db.ReconciliationRuns
                            .Where(r => r.CompanyId == companyId && r.Area == area && r.AsOfDate == p.EndDate.Date)
                            .OrderByDescending(r => r.CreatedAt)
                            .FirstOrDefaultAsync(ct);
                        if (latest == null)
                            bad.Add($"{area}: no reconciliation run exists for {p.EndDate:yyyy-MM-dd}");
                        else if (latest.Status != "SignedOff" || latest.SignedOffBy == null || latest.SignedOffAt == null || latest.SignedOffBy == latest.RunBy)
                            bad.Add($"{area}: independent reviewer sign-off is outstanding (status: {latest.Status})");
                    }
                    return (bad.Count == 0, bad.Count == 0 ? "All areas reconciled and independently signed off." : string.Join("; ", bad));
                }
                case "BANK_RECS_CERTIFIED":
                {
                    var banks = await _db.BankAccounts.Where(b => b.CompanyId == companyId).Select(b => b.Id).ToListAsync(ct);
                    var missing = 0;
                    foreach (var b in banks)
                        if (!await _db.BankReconciliations.AnyAsync(r => r.CompanyId == companyId && r.BankAccountId == b && r.Status == "Certified" && r.StatementDate == p.EndDate.Date, ct)) missing++;
                    return (missing == 0, missing == 0 ? "All bank accounts certified." : $"{missing} bank account(s) lack a certified reconciliation.");
                }
                case "BANK_STATEMENTS_RESOLVED":
                {
                    var endExclusive = ReportingDates.EndExclusive(p.EndDate);
                    var unresolved = await _db.BankStatementImportBatches.CountAsync(x =>
                        x.CompanyId == companyId && x.PeriodStart < endExclusive &&
                        x.PeriodEnd > p.StartDate &&
                        (x.Status == BankStatementImportStatus.PendingAuthentication ||
                         x.Status == BankStatementImportStatus.Authenticated), ct);
                    return (unresolved == 0, unresolved == 0
                        ? "No overlapping statement import is awaiting authentication or completeness certification."
                        : $"{unresolved} bank statement import batch(es) remain unauthenticated or uncertified.");
                }
                case "SUPPLIER_CREDIT_NOTES_POSTED":
                {
                    var endExclusive = ReportingDates.EndExclusive(p.EndDate);
                    var drafts = await _db.ApSupplierCreditNotes.CountAsync(x =>
                        x.CompanyId == companyId && x.CreditNoteDate < endExclusive &&
                        x.Status == ApSupplierCreditNoteStatus.Draft, ct);
                    if (drafts > 0)
                        return (false, $"{drafts} supplier credit note(s) dated on or before period end remain Draft.");
                    var postedNotes = await _db.ApSupplierCreditNotes
                        .Where(x => x.CompanyId == companyId && x.CreditNoteDate < endExclusive &&
                            x.Status == ApSupplierCreditNoteStatus.Posted)
                        .Select(x => new { x.Id, x.CreditNoteNo, x.CreditNoteDate, x.Currency,
                            x.ExchangeRate, x.SupplierCreditAmount, x.ApControlAccountId, x.JournalEntryId })
                        .ToListAsync(ct);
                    foreach (var note in postedNotes)
                    {
                        if (!note.JournalEntryId.HasValue)
                            return (false, $"Supplier credit note {note.CreditNoteNo} has no posted source journal.");
                        var journal = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                            x.CompanyId == companyId && x.Id == note.JournalEntryId.Value, ct);
                        var apControlLines = journal?.Lines.Where(x =>
                            x.GlAccountId == note.ApControlAccountId &&
                            x.Narrative == "Supplier credit " + note.CreditNoteNo).ToList() ?? new List<JournalLine>();
                        if (journal == null || journal.Source != JournalSource.AP ||
                            journal.Reference != note.CreditNoteNo ||
                            journal.EntryDate.Date != note.CreditNoteDate.Date ||
                            journal.Status != JournalStatus.Posted || journal.ReversalOfId.HasValue ||
                            journal.Lines.Count < 2 || apControlLines.Count != 1 ||
                            apControlLines[0].Debit != note.SupplierCreditAmount || apControlLines[0].Credit != 0m ||
                            journal.Lines.Any(line => !string.Equals(line.Currency, note.Currency, StringComparison.OrdinalIgnoreCase) ||
                                Math.Abs(line.ExchangeRate - note.ExchangeRate) > 0.0000001m ||
                                Math.Abs(line.BaseDebit - Math.Round(line.Debit * line.ExchangeRate, 6, MidpointRounding.AwayFromZero)) > 0.01m ||
                                Math.Abs(line.BaseCredit - Math.Round(line.Credit * line.ExchangeRate, 6, MidpointRounding.AwayFromZero)) > 0.01m) ||
                            Math.Abs(journal.Lines.Sum(line => line.BaseDebit) -
                                journal.Lines.Sum(line => line.BaseCredit)) > 0.01m ||
                            await _db.JournalEntries.AnyAsync(x => x.CompanyId == companyId &&
                                x.ReversalOfId == journal.Id, ct))
                            return (false, $"Supplier credit note {note.CreditNoteNo} does not have its exact posted, balanced AP source journal.");
                    }
                    var reversedNotes = await _db.ApSupplierCreditNotes
                        .Where(x => x.CompanyId == companyId && x.CreditNoteDate < endExclusive &&
                            x.Status == ApSupplierCreditNoteStatus.Reversed)
                        .Select(x => new { x.CreditNoteNo, x.CreditNoteDate, x.Currency, x.ExchangeRate,
                            x.SupplierCreditAmount, x.ApControlAccountId, x.JournalEntryId,
                            x.ReversalJournalEntryId, x.ReversedAtUtc })
                        .ToListAsync(ct);
                    foreach (var note in reversedNotes)
                    {
                        if (!note.JournalEntryId.HasValue || !note.ReversalJournalEntryId.HasValue ||
                            !note.ReversedAtUtc.HasValue)
                            return (false, $"Reversed supplier credit note {note.CreditNoteNo} has incomplete reversal evidence.");
                        var original = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x =>
                            x.CompanyId == companyId && x.Id == note.JournalEntryId.Value, ct);
                        var reversalSiblings = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                            .Where(x => x.CompanyId == companyId && x.ReversalOfId == note.JournalEntryId.Value)
                            .ToListAsync(ct);
                        var reversal = reversalSiblings.Count == 1 ? reversalSiblings[0] : null;
                        var apControlLines = original?.Lines.Where(x =>
                            x.GlAccountId == note.ApControlAccountId &&
                            x.Narrative == "Supplier credit " + note.CreditNoteNo).ToList() ?? new List<JournalLine>();
                        if (original == null || reversalSiblings.Count != 1 || reversal == null ||
                            reversal.Id != note.ReversalJournalEntryId.Value || original.Source != JournalSource.AP ||
                            original.Reference != note.CreditNoteNo ||
                            original.EntryDate.Date != note.CreditNoteDate.Date ||
                            original.Status != JournalStatus.Reversed || original.ReversalOfId.HasValue ||
                            apControlLines.Count != 1 || apControlLines[0].Debit != note.SupplierCreditAmount ||
                            apControlLines[0].Credit != 0m ||
                            original.Lines.Any(line => !string.Equals(line.Currency, note.Currency, StringComparison.OrdinalIgnoreCase) ||
                                Math.Abs(line.ExchangeRate - note.ExchangeRate) > 0.0000001m ||
                                Math.Abs(line.BaseDebit - Math.Round(line.Debit * line.ExchangeRate, 6, MidpointRounding.AwayFromZero)) > 0.01m ||
                                Math.Abs(line.BaseCredit - Math.Round(line.Credit * line.ExchangeRate, 6, MidpointRounding.AwayFromZero)) > 0.01m) ||
                            Math.Abs(original.Lines.Sum(line => line.BaseDebit) -
                                original.Lines.Sum(line => line.BaseCredit)) > 0.01m ||
                            reversal.Source != JournalSource.AP || reversal.Reference != note.CreditNoteNo ||
                            reversal.Status != JournalStatus.Posted || reversal.ReversalOfId != original.Id ||
                            reversal.EntryDate.Date != note.ReversedAtUtc.Value.Date ||
                            reversal.EntryDate.Date < note.CreditNoteDate.Date ||
                            !JournalReversesExactly(original, reversal))
                            return (false, $"Reversed supplier credit note {note.CreditNoteNo} does not have its exact posted AP reversal journal.");
                    }
                    try
                    {
                        await _ap.ValidateSupplierCreditApplicationEvidenceAsync(companyId, p.EndDate, ct: ct);
                    }
                    catch (InvalidOperationException ex)
                    {
                        return (false, ex.Message);
                    }
                    return (true, "Supplier credit notes and applications have exact AP settlement journals and verified reversal chains.");
                }
                case "FX_REVALUATION_COMPLETE":
                {
                    try
                    {
                        var fx = new FxRevaluationService(_db,
                            new GlPostingService(_db, _audit, new JournalControlOptions()));
                        var preview = await fx.PreviewAsync(companyId, p.EndDate, ct);
                        if (preview.MissingRates.Count > 0)
                            return (false, "Missing period-end exchange rates: " + string.Join(", ", preview.MissingRates) + ".");
                        if (preview.Lines.Count > 0)
                            return (false, $"{preview.Lines.Count} foreign-currency monetary account/currency balance(s) still require revaluation; net adjustment {preview.NetAdjustment:N2} {preview.FunctionalCurrency}.");
                        return (true, "All foreign-currency monetary balances are carried at the period-end rate; no further adjustment is required.");
                    }
                    catch (InvalidOperationException ex)
                    {
                        return (false, "FX revaluation preview could not be validated: " + ex.Message);
                    }
                }
                case "SCHEDULES_POSTED":
                {
                    var acc = await _db.AccrualSchedules.CountAsync(a => a.CompanyId == companyId && a.Status == "Approved" && a.AccrualDate <= p.EndDate, ct);
                    var pre = await _db.PrepaymentSchedules.Where(s => s.CompanyId == companyId && s.Status == "Active").SelectMany(s => s.Lines).CountAsync(l => l.JournalEntryId == null && l.PeriodStart <= p.EndDate, ct);
                    var rev = await _db.RevenueContracts.Where(c => c.CompanyId == companyId && c.Status == "Active").SelectMany(c => c.Obligations).SelectMany(o => o.Schedule).CountAsync(l => l.JournalEntryId == null && l.PeriodStart <= p.EndDate, ct);
                    var total = acc + pre + rev;
                    return (total == 0, total == 0 ? "All due schedules posted." : $"{acc} accrual(s), {pre} prepayment line(s), {rev} revenue line(s) are due but not posted.");
                }
                case "YEAR_END_CLOSE_JOURNAL":
                {
                    var startMonth = await _db.Companies.Where(c => c.Id == companyId).Select(c => c.FiscalYearStartMonth).FirstOrDefaultAsync(ct);
                    var fiscalStart = FiscalCalendar.FiscalYearStart(p.EndDate, startMonth);
                    var fiscalEnd = fiscalStart.AddYears(1).AddDays(-1);
                    if (p.EndDate.Date != fiscalEnd.Date) return (true, "Not a fiscal-year-end period.");
                    var reference = $"FY-CLOSE:{fiscalStart:yyyyMMdd}:{fiscalEnd:yyyyMMdd}";
                    var posted = await _db.JournalEntries.AnyAsync(j => j.CompanyId == companyId && j.PeriodId == p.Id &&
                        j.Source == JournalSource.YearEnd && j.Reference == reference && j.Status == JournalStatus.Posted, ct);
                    if (posted) return (true, "Year-end closing journal is posted.");
                    var noActivity = await _db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.CompanyId == companyId &&
                        a.Action == "FiscalYear.CloseNoPnlActivity" && a.EntityId == p.Id, ct);
                    return noActivity ? (true, "No income or expense activity; zero-balance year-end close was audited.")
                        : (false, "The fiscal-year closing journal has not been posted. Configure retained earnings and complete the year-end transfer.");
                }
                case "NO_CRITICAL_EXCEPTIONS":
                {
                    var n = await _db.ControlExceptions.CountAsync(e => e.CompanyId == companyId && e.Severity == "Critical" && e.Status != "CLOSED", ct);
                    return (n == 0, n == 0 ? "None open." : $"{n} critical exception(s) are open.");
                }
                case "TRIAL_BALANCE_BALANCES":
                {
                    var t = await _db.JournalEntries.Where(j => j.CompanyId == companyId && (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed) && j.EntryDate < ReportingDates.EndExclusive(p.EndDate))
                        .SelectMany(j => j.Lines).GroupBy(_ => 1).Select(g => new { D = g.Sum(l => l.BaseDebit), C = g.Sum(l => l.BaseCredit) }).FirstOrDefaultAsync(ct);
                    var diff = t == null ? 0m : t.D - t.C;
                    return (diff == 0m, diff == 0m ? "In balance." : $"Out of balance by {diff:N2}.");
                }
                default: return (false, "Unknown automatic task.");
            }
        }

        private static bool JournalReversesExactly(JournalEntry original, JournalEntry reversal) =>
            ReconciliationService.JournalReversesExactly(original, reversal);

        public async Task<PeriodCloseTask> CompleteManualAsync(Guid companyId, Guid taskId, Guid userId, string note, bool canCertify = false, CancellationToken ct = default)
        {
            var t = await _db.PeriodCloseTasks.FirstOrDefaultAsync(x => x.Id == taskId && x.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Task not found.");
            if (t.IsAutomatic) throw new InvalidOperationException("Automatic tasks are completed by the system when their condition is met.");
            if (string.IsNullOrWhiteSpace(note)) throw new InvalidOperationException("A note is required.");
            if (t.Code == "MANAGER_CERTIFICATION")
            {
                if (!canCertify) throw new InvalidOperationException("Only a person with period-certification authority can certify the period.");
                // Never certify against stale cached task statuses or a partial legacy checklist.
                await EnsureChecklistAsync(companyId, t.PeriodId, ct);
                var others = await _db.PeriodCloseTasks.Where(x => x.CompanyId == companyId && x.PeriodId == t.PeriodId && x.Id != t.Id && x.Status != "Done" && x.Status != "Waived").CountAsync(ct);
                if (others > 0) throw new InvalidOperationException("Certification is the last step: other tasks are still open.");
            }
            t.Status = "Done"; t.CompletedBy = userId; t.CompletedAt = DateTime.UtcNow; t.Note = note;
            _audit.Record(companyId, userId, "PeriodClose.TaskCompleted", "GL", nameof(PeriodCloseTask), t.Id, null, new { t.Code, note });
            await _db.SaveChangesAsync(ct); return t;
        }

        public async Task<PeriodCloseTask> WaiveAsync(Guid companyId, Guid taskId, Guid userId, string reason, CancellationToken ct = default)
        {
            var t = await _db.PeriodCloseTasks.FirstOrDefaultAsync(x => x.Id == taskId && x.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Task not found.");
            if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 15) throw new InvalidOperationException("A waiver needs a documented reason (at least 15 characters).");
            if (t.IsAutomatic || t.Code is "MANAGER_CERTIFICATION" or "TRIAL_BALANCE_BALANCES" or "NO_DRAFT_JOURNALS" or "SUBLEDGERS_RECONCILED" or "BANK_RECS_CERTIFIED" or "BANK_STATEMENTS_RESOLVED" or "SUPPLIER_CREDIT_NOTES_POSTED" or "FX_REVALUATION_COMPLETE" or "NO_CRITICAL_EXCEPTIONS" or "YEAR_END_CLOSE_JOURNAL")
                throw new InvalidOperationException("This task protects core ledger, reconciliation or control integrity and cannot be waived.");
            t.Status = "Waived"; t.CompletedBy = userId; t.CompletedAt = DateTime.UtcNow; t.Note = "Waived: " + reason.Trim();
            _audit.Record(companyId, userId, "PeriodClose.TaskWaived", "GL", nameof(PeriodCloseTask), t.Id, null, new { t.Code, reason });
            await _db.SaveChangesAsync(ct); return t;
        }

        /// <summary>Throws if a checklist exists (or is required) and not every task is Done or Waived. Called before a period is closed.</summary>
        public async Task AssertReadyAsync(Guid companyId, Guid periodId, CancellationToken ct = default)
        {
            var required = await _settings.GetBoolAsync(companyId, "period.close.requireChecklist", false, ct);
            // The legacy setting may request stricter checklist handling, but it can no longer disable the core close controls.
            var period = await _db.AccountingPeriods.FirstOrDefaultAsync(p => p.CompanyId == companyId && p.Id == periodId, ct)
                ?? throw new InvalidOperationException("Period not found.");
            var tasks = await EnsureChecklistAsync(companyId, periodId, ct);
            var open = tasks.Where(t => t.Status is not ("Done" or "Waived")).ToList();
            if (open.Count > 0)
            {
                var requirement = required ? "The required period-close checklist is incomplete: " : "The mandatory period-close controls are incomplete: ";
                throw new InvalidOperationException(requirement + string.Join("; ", open.Select(t => $"{t.Description} ({t.Note ?? t.Status})")));
            }
        }

        public Task<List<PeriodCloseTask>> GetAsync(Guid companyId, Guid periodId, CancellationToken ct = default) =>
            _db.PeriodCloseTasks.Where(t => t.CompanyId == companyId && t.PeriodId == periodId).OrderBy(t => t.SortOrder).ToListAsync(ct);
    }

    /// <summary>Supporting documents with tamper detection, plus statement-to-source drill-down (spec 12.3, 13.4).</summary>
    public sealed class EvidenceDisposedException : InvalidOperationException
    {
        public EvidenceDisposedException(string message) : base(message) { }
    }

    public class EvidenceService
    {
        private readonly ApexErpDbContext _db;
        private readonly AuditService _audit;
        public const int MaxBytes = 5 * 1024 * 1024;
        private static readonly HashSet<string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "application/pdf", "image/png", "image/jpeg", "text/csv", "text/plain",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
        };
        private static readonly HashSet<string> AllowedEntities = new(StringComparer.OrdinalIgnoreCase)
        {
            nameof(JournalEntry), nameof(ApInvoice), nameof(ArInvoice), nameof(ApPayment), nameof(ApPaymentRun), nameof(ControlException), nameof(ReconciliationRun),
            nameof(BankReconciliation), nameof(ImpairmentAssessment), nameof(InventoryNrvAssessment), nameof(AccrualSchedule), nameof(PrepaymentSchedule), nameof(RevenueContract),
            nameof(ArCreditNote), nameof(SupplierBankChange), nameof(PeriodCloseTask), nameof(PettyCashVoucher),
            nameof(TenderNotice), "PayrollStatutoryReturn"
        };

        public EvidenceService(ApexErpDbContext db, AuditService audit) { _db = db; _audit = audit; }

        private static void ValidateVendorUpload(string fileName, string contentType, byte[] content)
        {
            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            var expectedType = extension switch
            {
                ".pdf" => "application/pdf",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".csv" => "text/csv",
                ".txt" => "text/plain",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                _ => throw new InvalidOperationException("Unsupported bid document extension.")
            };
            if (!string.Equals(expectedType, contentType, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The file extension and declared content type do not match.");

            static bool StartsWith(byte[] value, params byte[] signature) =>
                value.Length >= signature.Length && value.AsSpan(0, signature.Length).SequenceEqual(signature);

            switch (extension)
            {
                case ".pdf":
                    if (!StartsWith(content, 0x25, 0x50, 0x44, 0x46, 0x2D))
                        throw new InvalidOperationException("The uploaded file does not contain a PDF signature.");
                    break;
                case ".png":
                    if (!StartsWith(content, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))
                        throw new InvalidOperationException("The uploaded file does not contain a PNG signature.");
                    break;
                case ".jpg":
                case ".jpeg":
                    if (!StartsWith(content, 0xFF, 0xD8, 0xFF))
                        throw new InvalidOperationException("The uploaded file does not contain a JPEG signature.");
                    break;
                case ".csv":
                case ".txt":
                    try
                    {
                        var text = new UTF8Encoding(false, true).GetString(content);
                        if (text.Contains('\0'))
                            throw new InvalidOperationException("Text bid documents cannot contain binary null bytes.");
                    }
                    catch (DecoderFallbackException)
                    {
                        throw new InvalidOperationException("Text bid documents must be valid UTF-8.");
                    }
                    break;
                case ".xlsx":
                case ".docx":
                    try
                    {
                        using var archive = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
                        var hasContentTypes = archive.GetEntry("[Content_Types].xml") != null;
                        var requiredPart = extension == ".xlsx" ? "xl/workbook.xml" : "word/document.xml";
                        if (!hasContentTypes || archive.GetEntry(requiredPart) == null)
                            throw new InvalidOperationException("The uploaded Office document is missing required Open XML package parts.");
                    }
                    catch (InvalidDataException)
                    {
                        throw new InvalidOperationException("The uploaded Office document is not a valid ZIP/Open XML package.");
                    }
                    break;
            }
        }

        private void AssertCompanyContext(Guid companyId)
        {
            if (companyId == Guid.Empty || _db.CurrentCompanyId != companyId)
                throw new UnauthorizedAccessException("Evidence operations must use the authenticated company context.");
        }

        private async Task<bool> TargetExistsInCompanyAsync(Guid companyId, string entityType, Guid entityId, CancellationToken ct)
        {
            // The allow-list is also an explicit map: never accept an arbitrary entity name or
            // create evidence links to a record owned by a different company.
            return entityType.ToLowerInvariant() switch
            {
                "journalentry" => await _db.JournalEntries.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "apinvoice" => await _db.ApInvoices.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "arinvoice" => await _db.ArInvoices.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "appayment" => await _db.ApPayments.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "appaymentrun" => await _db.ApPaymentRuns.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "controlexception" => await _db.ControlExceptions.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "reconciliationrun" => await _db.ReconciliationRuns.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "bankreconciliation" => await _db.BankReconciliations.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "impairmentassessment" => await _db.ImpairmentAssessments.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "inventorynrvassessment" => await _db.InventoryNrvAssessments.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "accrualschedule" => await _db.AccrualSchedules.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "prepaymentschedule" => await _db.PrepaymentSchedules.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "revenuecontract" => await _db.RevenueContracts.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "arcreditnote" => await _db.ArCreditNotes.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "supplierbankchange" => await _db.SupplierBankChanges.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "periodclosetask" => await _db.PeriodCloseTasks.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "pettycashvoucher" => await _db.PettyCashVouchers.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "tendernotice" => await _db.TenderNotices.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
                "payrollstatutoryreturn" => await _db.AuditLogs.AnyAsync(x => x.CompanyId == companyId &&
                    x.Module == "Payroll" && x.EntityType == "PayrollStatutoryReturn" &&
                    x.EntityId == entityId && x.Action == "PayrollStatutoryReturn.Prepared", ct),
                _ => false
            };
        }

        public async Task<AuditEvidenceReference> AttachAsync(Guid companyId, string entityType, Guid entityId, string fileName, string contentType, byte[] content, string? description, Guid userId, CancellationToken ct = default)
        {
            AssertCompanyContext(companyId);
            if (!AllowedEntities.Contains(entityType)) throw new InvalidOperationException("Evidence cannot be attached to that record type.");
            if (!await TargetExistsInCompanyAsync(companyId, entityType, entityId, ct))
                throw new InvalidOperationException("The target record does not exist in the authenticated company.");
            if (content.Length == 0 || content.Length > MaxBytes) throw new InvalidOperationException($"Files must be between 1 byte and {MaxBytes / 1024 / 1024} MB.");
            if (description?.StartsWith("DISPOSED:", StringComparison.Ordinal) == true)
                throw new InvalidOperationException("The DISPOSED evidence marker is reserved for the controlled records-disposal workflow.");
            if (!AllowedTypes.Contains(contentType)) throw new InvalidOperationException("Allowed types: PDF, PNG, JPEG, CSV, text, Excel (.xlsx) and Word (.docx).");
            var safeName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(safeName)) throw new InvalidOperationException("A file name is required.");
            var e = new AuditEvidenceReference
            {
                CompanyId = companyId, EntityType = entityType, EntityId = entityId, FileName = safeName, ContentType = contentType, SizeBytes = content.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(content)), Content = content, Description = description, UploadedBy = userId, CreatedBy = userId
            };
            _db.AuditEvidenceReferences.Add(e);
            _audit.Record(companyId, userId, "Evidence.Attached", "Audit", entityType, entityId, null, new { safeName, e.Sha256, e.SizeBytes });
            await _db.SaveChangesAsync(ct); return e;
        }

        /// <summary>
        /// Stores a supplier-uploaded bid document. The invitation issuer is retained as the
        /// authorising audit actor; UploadedBy remains null because an external supplier is not
        /// an internal ApexERP user. The supplier identity is bound in the reserved description.
        /// </summary>
        public async Task<AuditEvidenceReference> AttachVendorPortalAsync(
            Guid companyId, Guid tenderId, Guid vendorId, string fileName, string contentType,
            byte[] content, Guid invitationIssuerId, CancellationToken ct = default)
        {
            // Anonymous portal requests have no CurrentCompanyId. The controller has already
            // resolved the invitation under a narrowly scoped SystemAccessScope; reject only
            // an explicitly conflicting authenticated company context here.
            if (companyId == Guid.Empty || (_db.CurrentCompanyId.HasValue && _db.CurrentCompanyId.Value != companyId))
                throw new UnauthorizedAccessException("Evidence operations must use the invited company context.");
            if (vendorId == Guid.Empty || invitationIssuerId == Guid.Empty)
                throw new UnauthorizedAccessException("A valid vendor invitation is required.");
            if (!AllowedEntities.Contains(nameof(TenderNotice)) ||
                !await TargetExistsInCompanyAsync(companyId, nameof(TenderNotice), tenderId, ct))
                throw new InvalidOperationException("The tender does not exist in the invited company.");
            if (content.Length == 0 || content.Length > MaxBytes)
                throw new InvalidOperationException($"Files must be between 1 byte and {MaxBytes / 1024 / 1024} MB.");
            if (!AllowedTypes.Contains(contentType))
                throw new InvalidOperationException("Allowed types: PDF, PNG, JPEG, CSV, text, Excel (.xlsx) and Word (.docx).");
            var safeName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(safeName))
                throw new InvalidOperationException("A file name is required.");
            ValidateVendorUpload(safeName, contentType, content);
            var marker = $"VENDOR-PORTAL-BID:{vendorId:N}";
            var evidence = new AuditEvidenceReference
            {
                CompanyId = companyId, EntityType = nameof(TenderNotice), EntityId = tenderId,
                FileName = safeName, ContentType = contentType, SizeBytes = content.LongLength,
                Sha256 = Convert.ToHexString(SHA256.HashData(content)), Content = content,
                Description = marker, UploadedBy = null, CreatedBy = invitationIssuerId
            };
            _db.AuditEvidenceReferences.Add(evidence);
            _audit.Record(companyId, invitationIssuerId, "Procurement.VendorPortalBidDocumentUploaded",
                "PublicSector", nameof(TenderNotice), tenderId, null,
                new { VendorId = vendorId, EvidenceId = evidence.Id, evidence.FileName, evidence.Sha256, evidence.SizeBytes });
            await _db.SaveChangesAsync(ct);
            return evidence;
        }

        public Task<List<object>> ListAsync(Guid companyId, string entityType, Guid entityId, CancellationToken ct = default)
        {
            AssertCompanyContext(companyId);
            return _db.AuditEvidenceReferences.Where(e => e.CompanyId == companyId && e.EntityType == entityType && e.EntityId == entityId).OrderBy(e => e.CreatedAt)
                .Select(e => (object)new { e.Id, e.FileName, e.ContentType, e.SizeBytes, e.Sha256, e.Description, e.UploadedBy, e.CreatedAt }).ToListAsync(ct);
        }

        /// <summary>Returns the file and whether its content still matches the hash recorded at upload.</summary>
        public async Task<(AuditEvidenceReference File, bool IntegrityOk)> DownloadAsync(Guid companyId, Guid id, Guid userId, CancellationToken ct = default)
        {
            AssertCompanyContext(companyId);
            var e = await _db.AuditEvidenceReferences.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Evidence not found.");
            if (e.Description?.StartsWith("DISPOSED:", StringComparison.Ordinal) == true)
            {
                _audit.Record(companyId, userId, "Evidence.DownloadDeniedDisposed", "Audit",
                    e.EntityType, e.EntityId, null, new { e.FileName, e.Sha256, e.SizeBytes });
                await _db.SaveChangesAsync(ct);
                throw new EvidenceDisposedException("This evidence content has been disposed under an approved retention decision.");
            }
            var ok = string.Equals(Convert.ToHexString(SHA256.HashData(e.Content)), e.Sha256, StringComparison.OrdinalIgnoreCase);
            _audit.Record(companyId, userId, "Evidence.Downloaded", "Audit", e.EntityType, e.EntityId, null, new { e.FileName, ok });
            await _db.SaveChangesAsync(ct);
            return (e, ok);
        }

        // ---------------------------------------------------------------------------------------------
        // Drill-down (13.4): statement line -> account -> journal lines -> journal -> source document + audit trail + evidence
        // ---------------------------------------------------------------------------------------------
        public async Task<object> AccountActivityAsync(Guid companyId, Guid accountId, DateTime from, DateTime to, int page, int pageSize, CancellationToken ct = default)
        {
            pageSize = Math.Clamp(pageSize, 10, 200); page = Math.Max(1, page);
            var account = await _db.GlAccounts.FirstOrDefaultAsync(a => a.Id == accountId && a.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Account not found.");
            var q = _db.JournalEntries.Where(j => j.CompanyId == companyId && (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed) && j.EntryDate >= from && j.EntryDate <= to)
                .SelectMany(j => j.Lines.Where(l => l.GlAccountId == accountId).Select(l => new { j.Id, j.EntryNo, j.EntryDate, j.Source, j.Reference, j.Description, l.BaseDebit, l.BaseCredit }));
            var total = await q.CountAsync(ct);
            var items = await q.OrderBy(x => x.EntryDate).ThenBy(x => x.EntryNo).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            var opening = await _db.JournalEntries.Where(j => j.CompanyId == companyId && (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed) && j.EntryDate < from)
                .SelectMany(j => j.Lines).Where(l => l.GlAccountId == accountId).GroupBy(_ => 1).Select(g => g.Sum(l => l.BaseDebit) - g.Sum(l => l.BaseCredit)).FirstOrDefaultAsync(ct);
            return new { Account = new { account.Id, account.Code, account.Name }, From = from, To = to, OpeningBalance = opening, Total = total, Page = page, PageSize = pageSize, Items = items };
        }

        public async Task<object> TraceJournalAsync(Guid companyId, Guid journalId, CancellationToken ct = default)
        {
            var j = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == journalId && x.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Journal not found.");
            var lineAccountIds = j.Lines.Select(l => l.GlAccountId).Distinct().ToList();
            var accounts = await _db.GlAccounts.Where(a => a.CompanyId == companyId && lineAccountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Code + " " + a.Name, ct);

            object? source = null;
            if (!string.IsNullOrWhiteSpace(j.Reference))
            {
                source = j.Source switch
                {
                    JournalSource.AR => await _db.ArInvoices.Where(i => i.CompanyId == companyId && i.InvoiceNo == j.Reference).Select(i => (object)new { Type = "ArInvoice", i.Id, i.InvoiceNo, i.Total }).FirstOrDefaultAsync(ct)
                                        ?? await _db.ArReceipts.Where(r => r.CompanyId == companyId && r.ReceiptNo == j.Reference).Select(r => (object)new { Type = "ArReceipt", r.Id, r.ReceiptNo, r.Amount }).FirstOrDefaultAsync(ct),
                    JournalSource.AP => await _db.ApInvoices.Where(i => i.CompanyId == companyId && i.InvoiceNo == j.Reference).Select(i => (object)new { Type = "ApInvoice", i.Id, i.InvoiceNo, i.Total }).FirstOrDefaultAsync(ct),
                    _ => null
                };
            }
            var audit = await _db.AuditLogs.Where(a => a.CompanyId == companyId && a.EntityId == journalId).OrderBy(a => a.Timestamp)
                .Select(a => new { a.Timestamp, a.Action, a.UserId, a.IpAddress }).ToListAsync(ct);
            var evidence = await ListAsync(companyId, nameof(JournalEntry), journalId, ct);
            return new
            {
                j.Id, j.EntryNo, j.EntryDate, Source = j.Source.ToString(), j.Reference, j.Description, Status = j.Status.ToString(), j.ReversalOfId,
                Lines = j.Lines.Select(l => new { l.GlAccountId, Account = accounts.GetValueOrDefault(l.GlAccountId), l.BaseDebit, l.BaseCredit }),
                SourceDocument = source, AuditTrail = audit, Evidence = evidence
            };
        }
    }

    /// <summary>Executive dashboard (spec 14): financial position, control health, close status, compliance and operations in one call.</summary>
    public class DashboardService
    {
        private readonly ApexErpDbContext _db;
        public DashboardService(ApexErpDbContext db) { _db = db; }

        private static object Ageing(IEnumerable<(DateTime Due, decimal Amount)> items, DateTime asOf)
        {
            decimal current = 0, d30 = 0, d60 = 0, d90 = 0, over = 0;
            foreach (var (due, amt) in items)
            {
                var days = (asOf.Date - due.Date).Days;
                if (days <= 0) current += amt; else if (days <= 30) d30 += amt; else if (days <= 60) d60 += amt; else if (days <= 90) d90 += amt; else over += amt;
            }
            return new { Current = current, Days1to30 = d30, Days31to60 = d60, Days61to90 = d90, Over90 = over, Total = current + d30 + d60 + d90 + over };
        }

        public static async Task<decimal> GetCashBalanceAsync(
            ApexErpDbContext db, Guid companyId, DateTime asOf, CancellationToken ct = default)
        {
            // Match the IAS 7 entity/group eligibility rule: operational bank flags alone
            // do not make a non-asset or otherwise unclassified ledger account cash.
            var cashAccountIds = await db.GlAccounts
                .Where(account => account.CompanyId == companyId &&
                    account.Type == GlAccountType.Asset &&
                    account.CashFlowCategory == CashFlowCategory.CashAndCashEquivalents)
                .Select(account => account.Id)
                .ToListAsync(ct);
            if (cashAccountIds.Count == 0) return 0m;

            var endExclusive = ReportingDates.EndExclusive(asOf);
            return await (
                from line in db.JournalLines
                join journal in db.JournalEntries on line.JournalEntryId equals journal.Id
                where cashAccountIds.Contains(line.GlAccountId) && journal.CompanyId == companyId &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < endExclusive
                select (decimal?)(line.BaseDebit - line.BaseCredit)
            ).SumAsync(ct) ?? 0m;
        }

        public async Task<object> GetAsync(Guid companyId, DateTime asOf, CancellationToken ct = default)
        {
            asOf = asOf.Date;
            var since90 = asOf.AddDays(-90);

            // A. Financial position
            var cash = await GetCashBalanceAsync(_db, companyId, asOf, ct);
            var ar = (await _db.ArInvoices.Where(i => i.CompanyId == companyId && i.Outstanding > 0 && i.Status != InvoiceStatus.Cancelled && i.Status != InvoiceStatus.Draft).ToListAsync(ct)).Select(i => (i.DueDate, i.Outstanding * i.ExchangeRate)).ToList();
            var ap = (await _db.ApInvoices.Where(i => i.CompanyId == companyId && i.Outstanding > 0 && i.Status != InvoiceStatus.Cancelled && i.Status != InvoiceStatus.Draft).ToListAsync(ct)).Select(i => (i.DueDate, i.Outstanding * i.ExchangeRate)).ToList();
            var sales90 = await _db.ArInvoices.Where(i => i.CompanyId == companyId && i.InvoiceDate >= since90 && i.Status != InvoiceStatus.Cancelled && i.Status != InvoiceStatus.Draft).SumAsync(i => (decimal?)(i.Total * i.ExchangeRate), ct) ?? 0m;
            var purch90 = await _db.ApInvoices.Where(i => i.CompanyId == companyId && i.InvoiceDate >= since90 && i.Status != InvoiceStatus.Cancelled && i.Status != InvoiceStatus.Draft).SumAsync(i => (decimal?)(i.Total * i.ExchangeRate), ct) ?? 0m;
            var arTotal = ar.Sum(x => x.Item2); var apTotal = ap.Sum(x => x.Item2);
            var financial = new
            {
                Cash = cash, Receivables = arTotal, Payables = apTotal, NetWorkingCapital = cash + arTotal - apTotal,
                DaysSalesOutstanding = sales90 <= 0 ? (decimal?)null : Math.Round(arTotal / sales90 * 90m, 1),
                DaysPayablesOutstanding = purch90 <= 0 ? (decimal?)null : Math.Round(apTotal / purch90 * 90m, 1),
                ReceivablesAgeing = Ageing(ar, asOf), PayablesAgeing = Ageing(ap, asOf)
            };

            // B. Control health
            var exc = await _db.ControlExceptions.Where(e => e.CompanyId == companyId && e.Status != "CLOSED").ToListAsync(ct);
            var latestTests = (await _db.ControlTestResults.Where(t => t.CompanyId == companyId).OrderByDescending(t => t.RunAt).Take(100).ToListAsync(ct)).GroupBy(t => t.TestCode).Select(g => g.First()).ToList();
            var latestRecs = (await _db.ReconciliationRuns.Where(r => r.CompanyId == companyId).OrderByDescending(r => r.CreatedAt).Take(60).ToListAsync(ct)).GroupBy(r => r.Area).Select(g => g.First()).ToList();
            var controls = new
            {
                OpenExceptions = exc.Count, Critical = exc.Count(e => e.Severity == "Critical"), High = exc.Count(e => e.Severity == "High"),
                Overdue = exc.Count(e => e.DueDate != null && e.DueDate < DateTime.UtcNow),
                UnassignedExceptions = exc.Count(e => e.OwnerUserId == null),
                SelfTests = latestTests.Select(t => new { t.TestCode, t.Title, t.Passed, t.RunAt }),
                SelfTestsFailing = latestTests.Count(t => !t.Passed),
                Reconciliations = latestRecs.Select(r => new { r.Area, r.Status, r.Difference, r.AsOfDate }),
                UnreconciledAreas = latestRecs.Count(r => r.Status == "Unreconciled"),
                PendingJournalApprovals = await _db.JournalEntries.CountAsync(j => j.CompanyId == companyId && j.Status == JournalStatus.Submitted, ct),
                PaymentRunsAwaitingAuthorisation = await _db.ApPaymentRuns.CountAsync(r => r.CompanyId == companyId && r.Status == "Draft", ct),
                SupplierBankChangesPending = await _db.SupplierBankChanges.CountAsync(c => c.CompanyId == companyId && c.Status == "Pending", ct),
                EmergencyAccessUnreviewed = await _db.ApprovalDelegations.CountAsync(d => d.CompanyId == companyId && d.IsEmergency && d.ReviewedAt == null, ct)
            };

            // C. Period close
            var period = await _db.AccountingPeriods.Where(p => p.CompanyId == companyId && p.Status == PeriodStatus.Open).OrderBy(p => p.StartDate).FirstOrDefaultAsync(ct);
            object? close = null;
            if (period != null)
            {
                var tasks = await _db.PeriodCloseTasks.Where(t => t.CompanyId == companyId && t.PeriodId == period.Id).ToListAsync(ct);
                close = new { Period = $"{period.Year}-{period.PeriodNo:D2}", period.EndDate, Tasks = tasks.Count, Done = tasks.Count(t => t.Status is "Done" or "Waived"), Blocked = tasks.Count(t => t.Status == "Blocked") };
            }

            // D. Tax and compliance (current calendar month)
            var monthStart = new DateTime(asOf.Year, asOf.Month, 1);
            var compliance = new
            {
                VatOutputThisMonth = await _db.ArInvoices.Where(i => i.CompanyId == companyId && i.InvoiceDate >= monthStart && i.Status != InvoiceStatus.Cancelled && i.Status != InvoiceStatus.Draft).SumAsync(i => (decimal?)(i.VatAmount * i.ExchangeRate), ct) ?? 0m,
                VatInputThisMonth = await _db.ApInvoices.Where(i => i.CompanyId == companyId && i.InvoiceDate >= monthStart && i.Status != InvoiceStatus.Cancelled && i.Status != InvoiceStatus.Draft).SumAsync(i => (decimal?)(i.VatAmount * i.ExchangeRate), ct) ?? 0m,
                WithholdingThisMonth = await _db.ApInvoices.Where(i => i.CompanyId == companyId && i.InvoiceDate >= monthStart && i.Status != InvoiceStatus.Cancelled && i.Status != InvoiceStatus.Draft).SumAsync(i => (decimal?)(i.WhtAmount * i.ExchangeRate), ct) ?? 0m
            };

            // E. Operations and integrations
            var weekAgo = DateTime.UtcNow.AddDays(-7);
            var operations = new
            {
                IntegrationPending = await _db.IntegrationMessages.CountAsync(m => m.CompanyId == companyId && m.Status == "Pending", ct),
                IntegrationProcessing = await _db.IntegrationMessages.CountAsync(m => m.CompanyId == companyId && m.Status == "Processing", ct),
                IntegrationDeadLetter = await _db.IntegrationMessages.CountAsync(m => m.CompanyId == companyId && m.Status == "DeadLetter", ct),
                BackgroundJobFailures7d = await _db.JobExecutions.CountAsync(j => j.CompanyId == companyId && j.Status == "Failed" && j.StartedAt >= weekAgo, ct),
                LastJobSuccess = await _db.JobExecutions.Where(j => j.CompanyId == companyId && j.Status == "Succeeded").MaxAsync(j => (DateTime?)j.FinishedAt, ct)
            };

            return new { AsOf = asOf, Financial = financial, Controls = controls, PeriodClose = close, Compliance = compliance, Operations = operations };
        }

        /// <summary>
        /// Returns non-financial control health for dashboard users who have Controls read
        /// permission but are not authorised to view financial statements or working-capital data.
        /// </summary>
        public async Task<object> GetControlHealthAsync(Guid companyId, DateTime asOf, CancellationToken ct = default)
        {
            asOf = asOf.Date;
            var exceptions = await _db.ControlExceptions
                .Where(e => e.CompanyId == companyId && e.Status != "CLOSED").ToListAsync(ct);
            var latestTests = (await _db.ControlTestResults.Where(t => t.CompanyId == companyId)
                .OrderByDescending(t => t.RunAt).Take(100).ToListAsync(ct))
                .GroupBy(t => t.TestCode).Select(g => g.First()).ToList();
            var latestReconciliations = (await _db.ReconciliationRuns.Where(r => r.CompanyId == companyId)
                .OrderByDescending(r => r.CreatedAt).Take(60).ToListAsync(ct))
                .GroupBy(r => r.Area).Select(g => g.First()).ToList();
            var controls = new
            {
                OpenExceptions = exceptions.Count,
                Critical = exceptions.Count(e => e.Severity == "Critical"),
                High = exceptions.Count(e => e.Severity == "High"),
                Overdue = exceptions.Count(e => e.DueDate != null && e.DueDate < asOf),
                UnassignedExceptions = exceptions.Count(e => e.OwnerUserId == null),
                SelfTests = latestTests.Select(t => new { t.TestCode, t.Title, t.Passed, t.RunAt }),
                SelfTestsFailing = latestTests.Count(t => !t.Passed),
                Reconciliations = latestReconciliations.Select(r => new { r.Area, r.Status, r.Difference, r.AsOfDate }),
                UnreconciledAreas = latestReconciliations.Count(r => r.Status == "Unreconciled"),
                PendingJournalApprovals = await _db.JournalEntries.CountAsync(j =>
                    j.CompanyId == companyId && j.Status == JournalStatus.Submitted, ct),
                PaymentRunsAwaitingAuthorisation = await _db.ApPaymentRuns.CountAsync(r =>
                    r.CompanyId == companyId && r.Status == "Draft", ct),
                SupplierBankChangesPending = await _db.SupplierBankChanges.CountAsync(c =>
                    c.CompanyId == companyId && c.Status == "Pending", ct),
                EmergencyAccessUnreviewed = await _db.ApprovalDelegations.CountAsync(d =>
                    d.CompanyId == companyId && d.IsEmergency && d.ReviewedAt == null, ct)
            };
            var period = await _db.AccountingPeriods.Where(p => p.CompanyId == companyId &&
                p.Status == PeriodStatus.Open).OrderBy(p => p.StartDate).FirstOrDefaultAsync(ct);
            object? close = null;
            if (period != null)
            {
                var tasks = await _db.PeriodCloseTasks.Where(t =>
                    t.CompanyId == companyId && t.PeriodId == period.Id).ToListAsync(ct);
                close = new { Period = $"{period.Year}-{period.PeriodNo:D2}", period.EndDate,
                    Tasks = tasks.Count, Done = tasks.Count(t => t.Status is "Done" or "Waived"),
                    Blocked = tasks.Count(t => t.Status == "Blocked") };
            }
            return new { AsOf = asOf, Controls = controls, PeriodClose = close };
        }
    }

    /// <summary>Statutory payroll rates are configuration with effective dates and a recorded source (spec 25.2).</summary>
    public class StatutoryRateService
    {
        private readonly ApexErpDbContext _db;
        private readonly AuditService _audit;
        public StatutoryRateService(ApexErpDbContext db, AuditService audit) { _db = db; _audit = audit; }
        private static readonly HashSet<string> Codes = new() { "NSSA_EMPLOYEE", "NSSA_EMPLOYER", "AIDS_LEVY", "ZIMDEF", "NEC_LEVY" };

        public Task<StatutoryRate> ProposeAsync(Guid companyId, string code, decimal ratePct, decimal? ceiling,
            string currency, DateTime effectiveFrom, string sourceReference, Guid userId, CancellationToken ct = default)
        {
            code = (code ?? string.Empty).Trim().ToUpperInvariant();
            currency = JournalValidator.NormaliseCurrency(currency)
                ?? throw new InvalidOperationException("A statutory rate requires a valid three-letter currency code.");
            if (!Codes.Contains(code)) throw new InvalidOperationException("Code must be one of: " + string.Join(", ", Codes));
            if (ratePct < 0 || ratePct > 100) throw new InvalidOperationException("The rate must be between 0 and 100.");
            if (ceiling is < 0) throw new InvalidOperationException("The ceiling cannot be negative.");
            if (effectiveFrom == default) throw new InvalidOperationException("A statutory rate effective date is required.");
            if (string.IsNullOrWhiteSpace(sourceReference)) throw new InvalidOperationException("Record the notice or instrument this rate comes from.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync(
                    $"payroll-statutory-rate:{companyId:N}:{code}:{currency}", token);
                if (await _db.StatutoryRates.AnyAsync(x => x.CompanyId == companyId &&
                    x.Code == code && x.Currency == currency && x.EffectiveFrom == effectiveFrom.Date, token))
                    throw new InvalidOperationException(
                        $"A {code} rate for {currency} already exists with effective date {effectiveFrom:yyyy-MM-dd}.");
                var r = new StatutoryRate
                {
                    CompanyId = companyId, Code = code, RatePct = ratePct, Ceiling = ceiling,
                    Currency = currency, EffectiveFrom = effectiveFrom.Date,
                    SourceReference = sourceReference.Trim(), CreatedBy = userId
                };
                _db.StatutoryRates.Add(r);
                _audit.Record(companyId, userId, "StatutoryRate.Proposed", "Payroll",
                    nameof(StatutoryRate), r.Id, null,
                    new { code, ratePct, ceiling, currency, effectiveFrom = effectiveFrom.Date, sourceReference });
                await _db.SaveChangesAsync(token);
                return r;
            }, ct);
        }

        public Task<StatutoryRate> ApproveAsync(Guid companyId, Guid id, Guid approver, CancellationToken ct = default) =>
            _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var candidate = await _db.StatutoryRates.FirstOrDefaultAsync(
                    x => x.Id == id && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Rate not found.");
                var currency = JournalValidator.NormaliseCurrency(candidate.Currency)
                    ?? throw new InvalidOperationException("The proposed statutory rate has an invalid currency; correct the proposal before approval.");
                var code = (candidate.Code ?? string.Empty).Trim().ToUpperInvariant();
                if (!Codes.Contains(code) || candidate.RatePct is < 0m or > 100m ||
                    candidate.Ceiling is <= 0m || candidate.EffectiveFrom == default ||
                    string.IsNullOrWhiteSpace(candidate.SourceReference))
                    throw new InvalidOperationException("The proposed statutory rate is incomplete or outside its permitted range; correct it before approval.");
                await _db.AcquireTransactionLockAsync(
                    $"payroll-statutory-rate:{companyId:N}:{code}:{currency}", token);

                // Re-read after the lock: another approver may have approved this row while we waited.
                await _db.Entry(candidate).ReloadAsync(token);
                if (candidate.ApprovedBy.HasValue)
                    throw new InvalidOperationException("This statutory rate has already been approved.");
                candidate.Code = code;
                candidate.EffectiveFrom = candidate.EffectiveFrom.Date;
                if (candidate.CreatedBy == approver)
                    throw new InvalidOperationException("A statutory rate must be approved by someone other than its proposer.");

                var approved = await _db.StatutoryRates.AsNoTracking().Where(x =>
                    x.CompanyId == companyId && x.Code == candidate.Code && x.Currency == currency &&
                    x.ApprovedBy != null).OrderBy(x => x.EffectiveFrom).ToListAsync(token);
                if (approved.Any(x => x.EffectiveFrom.Date == candidate.EffectiveFrom.Date))
                    throw new InvalidOperationException(
                        $"An approved {candidate.Code} rate for {currency} already exists on {candidate.EffectiveFrom:yyyy-MM-dd}.");

                var priorRates = approved.Where(x => x.EffectiveFrom.Date < candidate.EffectiveFrom.Date &&
                    (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= candidate.EffectiveFrom.Date)).ToList();
                foreach (var prior in priorRates)
                {
                    var trackedPrior = await _db.StatutoryRates.SingleAsync(x =>
                        x.Id == prior.Id && x.CompanyId == companyId, token);
                    trackedPrior.EffectiveTo = candidate.EffectiveFrom.Date.AddDays(-1);
                }

                var nextRate = approved.Where(x => x.EffectiveFrom.Date > candidate.EffectiveFrom.Date)
                    .OrderBy(x => x.EffectiveFrom).FirstOrDefault();
                candidate.EffectiveTo = nextRate?.EffectiveFrom.Date.AddDays(-1);
                candidate.Currency = currency;
                candidate.ApprovedBy = approver;
                _audit.Record(companyId, approver, "StatutoryRate.Approved", "Payroll",
                    nameof(StatutoryRate), candidate.Id, null,
                    new { candidate.Code, candidate.RatePct, candidate.Ceiling, candidate.Currency,
                        candidate.EffectiveFrom, candidate.EffectiveTo });
                await _db.SaveChangesAsync(token);
                return candidate;
            }, ct);

        public Task<List<StatutoryRate>> ListAsync(Guid companyId, CancellationToken ct = default) =>
            _db.StatutoryRates.Where(r => r.CompanyId == companyId)
                .OrderBy(r => r.Code).ThenBy(r => r.Currency).ThenByDescending(r => r.EffectiveFrom)
                .ToListAsync(ct);
    }
}
