using ApexERP.Domain.Common;
using ApexERP.Domain.Controls;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace ApexERP.Application.Services
{
    /// <summary>
    /// Sub-ledger to general-ledger reconciliation (spec 13.3), bank reconciliation certification and petty cash (spec 18),
    /// and the cash-flow forecast. A difference is never hidden: it is stored, must be explained, and must be signed off by a second person.
    /// </summary>
    public class ReconciliationService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;
        private readonly GovernanceService _gov;
        private readonly SettingsService _settings;
        private readonly AuditService _audit;
        private readonly ManufacturingService? _manufacturing;
        private readonly SupplyChainService? _supplyChain;
        private readonly ApService _ap;
        private const decimal Tolerance = 0.005m;

        public ReconciliationService(ApexErpDbContext db, GlPostingService gl, GovernanceService gov, SettingsService settings, AuditService audit, ManufacturingService? manufacturing = null, SupplyChainService? supplyChain = null, ApService? ap = null)
        {
            _db = db; _gl = gl; _gov = gov; _settings = settings; _audit = audit;
            _manufacturing = manufacturing; _supplyChain = supplyChain;
            _ap = ap ?? new ApService(db, gl ?? new GlPostingService(db, audit ?? new AuditService(db), new JournalControlOptions()));
        }

        public static readonly string[] Areas = { "AP", "AR", "Inventory", "FixedAssets", "Payroll", "PayrollStatutory", "Project", "Grant", "PublicSector", "Procurement", "Manufacturing", "Bank", "Tax" };


        internal static bool IsExactProjectCostJournalSource(
            ProjectCostJournal record, JournalEntry journal, JournalStatus expectedStatus)
        {
            if (record.CompanyId != journal.CompanyId || record.ProjectId == Guid.Empty ||
                record.SourceType is not ("Timesheet" or "InventoryMovement" or "ApInvoice" or "ResourcePlan") || record.Amount <= 0m ||
                !record.JournalEntryId.HasValue || record.JournalEntryId.Value != journal.Id ||
                record.Status != (expectedStatus == JournalStatus.Posted ? "Posted" : "Reversed") ||
                (expectedStatus == JournalStatus.Posted && record.ReversalJournalEntryId.HasValue) ||
                (expectedStatus == JournalStatus.Reversed && !record.ReversalJournalEntryId.HasValue) ||
                journal.Status != expectedStatus || journal.Source != JournalSource.Manual ||
                journal.ReversalOfId.HasValue ||
                journal.Reference != $"PROJECT-COST-{record.Id:N}" ||
                journal.EntryDate.Date != record.CostDate.Date ||
                record.DebitAccountId == record.CreditAccountId || journal.Lines.Count != 2)
                return false;

            var debitLines = journal.Lines.Where(line =>
                line.GlAccountId == record.DebitAccountId && line.Debit == record.Amount &&
                line.Credit == 0m && line.BaseDebit == record.Amount && line.BaseCredit == 0m &&
                line.ProjectId == record.ProjectId && line.ExchangeRate == 1m).ToList();
            var creditLines = journal.Lines.Where(line =>
                line.GlAccountId == record.CreditAccountId && line.Credit == record.Amount &&
                line.Debit == 0m && line.BaseCredit == record.Amount && line.BaseDebit == 0m &&
                line.ProjectId == record.ProjectId && line.ExchangeRate == 1m).ToList();
            return debitLines.Count == 1 && creditLines.Count == 1 &&
                !string.IsNullOrWhiteSpace(debitLines[0].Currency) &&
                string.Equals(debitLines[0].Currency, creditLines[0].Currency, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs(journal.Lines.Sum(line => line.Debit) - record.Amount) <= Tolerance &&
                Math.Abs(journal.Lines.Sum(line => line.Credit) - record.Amount) <= Tolerance &&
                Math.Abs(journal.Lines.Sum(line => line.BaseDebit) - record.Amount) <= Tolerance &&
                Math.Abs(journal.Lines.Sum(line => line.BaseCredit) - record.Amount) <= Tolerance;
        }

        private async Task<string?> ValidateExactProjectPayrollSourceAsync(
            Guid companyId, Timesheet timesheet, JournalEntry allocation, CancellationToken ct)
        {
            var evidence = await _db.AuditLogs.AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.Module == "Projects" &&
                    x.EntityType == nameof(Timesheet) && x.EntityId == timesheet.Id &&
                    x.Action == "Project.TimesheetLabourAllocated")
                .Select(x => x.AfterValueJson)
                .ToListAsync(ct);
            if (evidence.Count == 0 || evidence.Any(string.IsNullOrWhiteSpace))
                return "the allocation has no complete immutable timesheet-to-payroll source evidence.";

            var activeEvidence = new List<string>();
            var historicalJournalIds = new List<Guid>();
            foreach (var payload in evidence)
            {
                if (!TryReadJson(payload, out var root) ||
                    !TryReadGuid(root, "journalId", out var evidenceJournalId) ||
                    !TryReadGuid(root, "projectId", out var evidenceProjectId) ||
                    evidenceProjectId != timesheet.ProjectId)
                    return "the immutable timesheet allocation evidence is malformed or identifies another project.";
                if (evidenceJournalId == allocation.Id)
                    activeEvidence.Add(payload!);
                else
                    historicalJournalIds.Add(evidenceJournalId);
            }

            if (activeEvidence.Count != 1 ||
                historicalJournalIds.Distinct().Count() != historicalJournalIds.Count)
                return "the active allocation does not have exactly one unique immutable timesheet-to-payroll source event.";

            if (historicalJournalIds.Count > 0)
            {
                var historicalJournals = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && historicalJournalIds.Contains(x.Id))
                    .ToListAsync(ct);
                if (historicalJournals.Count != historicalJournalIds.Count)
                    return "a prior project labour allocation audit event no longer resolves to its original journal.";
                foreach (var historical in historicalJournals)
                {
                    var reversals = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                        .Where(x => x.CompanyId == companyId && x.ReversalOfId == historical.Id)
                        .ToListAsync(ct);
                    if (!HasExactJournalReversalLifecycle(historical, reversals) ||
                        historical.Status != JournalStatus.Reversed ||
                        historical.Reference != $"PROJECT-LABOUR-{timesheet.Id:N}")
                        return "a prior project labour allocation was replaced without an exact posted reversal.";
                }
            }

            Guid payrollRunId;
            Guid journalId;
            Guid projectId;
            decimal allocatedAmount;
            string currency;
            try
            {
                using var document = JsonDocument.Parse(activeEvidence[0]);
                var root = document.RootElement;
                payrollRunId = root.GetProperty("payrollRunId").GetGuid();
                journalId = root.GetProperty("journalId").GetGuid();
                projectId = root.GetProperty("projectId").GetGuid();
                allocatedAmount = root.GetProperty("amount").GetDecimal();
                currency = root.GetProperty("currency").GetString() ?? string.Empty;
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                return "the immutable timesheet allocation evidence is malformed or incomplete.";
            }

            if (journalId != allocation.Id || projectId != timesheet.ProjectId ||
                allocatedAmount <= 0m || string.IsNullOrWhiteSpace(currency))
                return "the immutable timesheet allocation evidence does not identify this exact journal, project and positive amount.";

            var payrollRun = await _db.PayrollRuns.AsNoTracking().Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == payrollRunId, ct);
            if (payrollRun == null || payrollRun.Status != PayrollRunStatus.Posted ||
                !payrollRun.JournalEntryId.HasValue ||
                payrollRun.PeriodYear != timesheet.Date.Year ||
                payrollRun.PeriodMonth != timesheet.Date.Month ||
                !string.Equals(payrollRun.Currency, currency, StringComparison.OrdinalIgnoreCase))
                return "the referenced payroll run is missing, unposted, outside the timesheet period, or has a different currency.";

            var payrollLines = payrollRun.Lines.Where(x => x.EmployeeId == timesheet.EmployeeId).ToList();
            if (payrollLines.Count != 1)
                return "the referenced payroll run does not contain exactly one line for the timesheet employee.";
            var payrollLine = payrollLines[0];
            var payrollJournal = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.CompanyId == companyId &&
                    x.Id == payrollRun.JournalEntryId.Value, ct);
            var hasPayrollReversalSibling = payrollJournal != null &&
                await _db.JournalEntries.AsNoTracking().AnyAsync(x =>
                    x.CompanyId == companyId && x.ReversalOfId == payrollJournal.Id, ct);
            if (payrollJournal == null || hasPayrollReversalSibling ||
                payrollJournal.Source != JournalSource.Payroll ||
                payrollJournal.Status != JournalStatus.Posted || payrollJournal.ReversalOfId.HasValue ||
                payrollJournal.EntryDate.Year != payrollRun.PeriodYear ||
                payrollJournal.EntryDate.Month != payrollRun.PeriodMonth ||
                payrollJournal.Reference != $"PAYROLL-{payrollRun.PeriodYear}{payrollRun.PeriodMonth:D2}-{payrollRun.Currency}" ||
                payrollJournal.Lines.Count < 2 ||
                Math.Abs(payrollJournal.Lines.Sum(x => x.Debit) -
                    payrollJournal.Lines.Sum(x => x.Credit)) > Tolerance ||
                Math.Abs(payrollJournal.Lines.Sum(x => x.BaseDebit) -
                    payrollJournal.Lines.Sum(x => x.BaseCredit)) > Tolerance)
                return "the payroll run does not resolve to its exact same-company balanced posted payroll source journal.";

            var salaryLines = payrollJournal.Lines.Where(x =>
                x.Narrative == "Gross salaries expense" && x.Debit > 0m && x.Credit == 0m).ToList();
            var employerLines = payrollJournal.Lines.Where(x =>
                x.Narrative == "NSSA employer contribution expense" && x.Debit > 0m && x.Credit == 0m).ToList();
            if (salaryLines.Count == 0 ||
                Math.Abs(salaryLines.Sum(x => x.Debit) - payrollRun.Lines.Sum(x => x.GrossPay)) > Tolerance ||
                Math.Abs(employerLines.Sum(x => x.Debit) - payrollRun.Lines.Sum(x => x.NssaEmployer)) > Tolerance ||
                salaryLines.Concat(employerLines).Any(x =>
                    !string.Equals(x.Currency, payrollRun.Currency, StringComparison.OrdinalIgnoreCase) ||
                    x.ExchangeRate <= 0m) ||
                salaryLines.Select(x => x.ExchangeRate).Distinct().Count() != 1 ||
                employerLines.Any(x => x.ExchangeRate != salaryLines[0].ExchangeRate))
                return "the posted payroll source journal does not reconcile to the immutable payroll run gross salary, employer NSSA and currency/rate evidence.";

            var allocationReversals = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.ReversalOfId == allocation.Id)
                .ToListAsync(ct);
            var allocationLifecycleValid =
                HasExactJournalReversalLifecycle(allocation, allocationReversals);
            if (!allocationLifecycleValid)
                return "the original project allocation does not have a valid, exact posted-reversal lifecycle.";

            var wipDebit = allocation.Lines.Where(x =>
                x.Narrative == "Capitalise approved project timesheet labour into WIP" &&
                x.Debit > 0m && x.Credit == 0m).Sum(x => x.Debit);
            var salaryReclassification = allocation.Lines.Where(x =>
                x.Narrative == "Project labour allocation - salary reclassification")
                .Sum(x => x.Credit);
            var employerReclassification = allocation.Lines.Where(x =>
                x.Narrative == "Project labour allocation - employer contribution reclassification")
                .Sum(x => x.Credit);
            var employeeLabourCost = payrollLine.GrossPay + payrollLine.NssaEmployer;
            if (employeeLabourCost <= 0m)
                return "the employee payroll line has no positive gross salary plus employer NSSA cost to allocate.";
            var expectedSalaryAllocation = Math.Round(
                allocatedAmount * payrollLine.GrossPay / employeeLabourCost, 6, MidpointRounding.AwayFromZero);
            var expectedEmployerAllocation = allocatedAmount - expectedSalaryAllocation;
            if (Math.Abs(wipDebit - allocatedAmount) > Tolerance ||
                Math.Abs(salaryReclassification - expectedSalaryAllocation) > Tolerance ||
                Math.Abs(employerReclassification - expectedEmployerAllocation) > Tolerance ||
                allocatedAmount > employeeLabourCost + Tolerance)
                return "the allocation amount or salary/employer-NSSA split does not tie to the exact WIP debit and original employee payroll-line proportions.";

            return null;
        }

        // ---------------------------------------------------------------------------------------------
        // GL balance helper
        // ---------------------------------------------------------------------------------------------
        private async Task<(decimal Balance, int ExceptionCount, string Explanation)> ReconstructHistoricalFixedAssetNbvAsync(
            Guid companyId, IReadOnlyList<FixedAsset> allAssets, DateTime endExclusive, CancellationToken ct)
        {
            var lifecycle = await new FixedAssetService(_db, _gl).GetLifecycleReconciliationAsync(companyId, ct);
            var lifecycleByAsset = lifecycle.Rows.ToDictionary(x => x.AssetId);
            var assetIds = allAssets.Select(x => x.Id).ToArray();
            var depreciationEntries = await _db.DepreciationEntries.AsNoTracking()
                .Where(x => x.CompanyId == companyId && assetIds.Contains(x.FixedAssetId)).ToListAsync(ct);
            var revaluations = await _db.AssetRevaluations.AsNoTracking()
                .Where(x => x.CompanyId == companyId && assetIds.Contains(x.FixedAssetId)).ToListAsync(ct);
            var impairments = await _db.ImpairmentAssessments.AsNoTracking()
                .Where(x => x.CompanyId == companyId && assetIds.Contains(x.FixedAssetId) && x.Status == "Posted")
                .ToListAsync(ct);
            var allocations = await _db.FixedAssetComponentAllocations.AsNoTracking()
                .Where(x => x.CompanyId == companyId &&
                    (assetIds.Contains(x.ParentAssetId) || assetIds.Contains(x.ComponentAssetId)))
                .ToListAsync(ct);

            var acquisitionLineIds = allAssets.Where(x => x.AcquisitionJournalLineId.HasValue)
                .Select(x => x.AcquisitionJournalLineId!.Value).Distinct().ToArray();
            var acquisitionSources = acquisitionLineIds.Length == 0
                ? new List<(Guid LineId, Guid JournalId, Guid GlAccountId, decimal BaseDebit, decimal BaseCredit, JournalStatus Status, Guid? ReversalOfId)>()
                : (await (from line in _db.JournalLines.AsNoTracking()
                          join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                          where journal.CompanyId == companyId && acquisitionLineIds.Contains(line.Id)
                          select new
                          {
                              LineId = line.Id, JournalId = line.JournalEntryId, line.GlAccountId,
                              line.BaseDebit, line.BaseCredit, journal.Status, journal.ReversalOfId
                          }).ToListAsync(ct))
                    .Select(x => (x.LineId, x.JournalId, x.GlAccountId, x.BaseDebit, x.BaseCredit, x.Status, x.ReversalOfId))
                    .ToList();
            var acquisitionSourceByLine = acquisitionSources.ToDictionary(x => x.LineId);
            var acquisitionJournalIds = acquisitionSources.Select(x => x.JournalId).Distinct().ToArray();
            var acquisitionJournals = acquisitionJournalIds.Length == 0
                ? new Dictionary<Guid, JournalEntry>()
                : await _db.JournalEntries.Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && acquisitionJournalIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);

            var exceptions = 0;
            var balance = 0m;
            var recognizedAssetCount = 0;
            var activeAssetCount = 0;
            foreach (var asset in allAssets)
            {
                var initialNbv = 0m;
                var sourceJournal = (JournalEntry?)null;
                var recognizedAtAsOf = false;

                if (asset.AcquisitionJournalLineId.HasValue)
                {
                    var lineId = asset.AcquisitionJournalLineId.Value;
                    if (!acquisitionSourceByLine.TryGetValue(lineId, out var source) ||
                        !acquisitionJournals.TryGetValue(source.JournalId, out sourceJournal))
                    {
                        if (asset.AcquisitionDate < endExclusive) exceptions++;
                        continue;
                    }
                    if (sourceJournal.EntryDate >= endExclusive) continue;
                    if (asset.AcquisitionDate >= endExclusive)
                    {
                        exceptions++;
                        continue;
                    }
                    recognizedAtAsOf = true;
                    if (source.Status != JournalStatus.Posted || source.ReversalOfId.HasValue)
                        exceptions++;
                    var sourceLine = sourceJournal.Lines.SingleOrDefault(x => x.Id == lineId);
                    if (sourceLine == null || asset.Category == null ||
                        sourceLine.GlAccountId != asset.Category.AssetAccountId ||
                        sourceLine.BaseDebit <= 0m || sourceLine.BaseCredit != 0m)
                    {
                        exceptions++;
                    }
                    else
                    {
                        var openingAccumulatedDepreciation = sourceJournal.Lines
                            .Where(x => x.GlAccountId == asset.Category.AccumulatedDepreciationAccountId)
                            .Sum(x => x.BaseCredit - x.BaseDebit);
                        initialNbv = sourceLine.BaseDebit - openingAccumulatedDepreciation;
                    }
                }
                else if (asset.ParentAssetId.HasValue)
                {
                    var componentAllocations = allocations.Where(x =>
                        x.ComponentAssetId == asset.Id && x.Status == "Posted").ToList();
                    if (componentAllocations.Any(x => x.AllocationDate < endExclusive))
                    {
                        if (asset.AcquisitionDate >= endExclusive)
                        {
                            exceptions++;
                            continue;
                        }
                        recognizedAtAsOf = true;
                    }
                    else if (componentAllocations.Count > 0)
                    {
                        continue;
                    }
                    else if (asset.AcquisitionDate < endExclusive)
                    {
                        exceptions++;
                        continue;
                    }
                    else
                    {
                        continue;
                    }
                }
                else
                {
                    if (asset.AcquisitionDate < endExclusive) exceptions++;
                    continue;
                }

                if (!recognizedAtAsOf) continue;
                recognizedAssetCount++;
                if (!lifecycleByAsset.TryGetValue(asset.Id, out var lifecycleRow) ||
                    !lifecycleRow.JournalEvidenceComplete || !lifecycleRow.DisposalEvidenceComplete ||
                    !lifecycleRow.ChronologyValid)
                    exceptions++;

                decimal ComponentMovement(DateTime? beforeExclusive)
                {
                    return allocations.Where(x => x.Status == "Posted" &&
                        (!beforeExclusive.HasValue || x.AllocationDate < beforeExclusive.Value) &&
                        (x.ParentAssetId == asset.Id || x.ComponentAssetId == asset.Id))
                        .Sum(x =>
                        {
                            var carryingValue = x.AllocatedCost - x.AllocatedAccumulatedDepreciation +
                                x.AllocatedRevaluationSurplus;
                            return x.ComponentAssetId == asset.Id ? carryingValue : -carryingValue;
                        });
                }

                var historicalDepreciation = depreciationEntries.Where(x =>
                    x.FixedAssetId == asset.Id && x.PeriodDate < endExclusive).Sum(x => x.Amount);
                var historicalRevaluation = revaluations.Where(x =>
                    x.FixedAssetId == asset.Id && x.RevaluationDate < endExclusive).Sum(x => x.SurplusAmount);
                var historicalImpairment = impairments.Where(x =>
                    x.FixedAssetId == asset.Id && x.AssessmentDate < endExclusive).Sum(x => x.ImpairmentLoss);
                var historicalNbv = initialNbv + historicalRevaluation - historicalDepreciation -
                    historicalImpairment + ComponentMovement(endExclusive);

                if (asset.Status == AssetStatus.Active)
                {
                    var currentExpectedNbv = initialNbv +
                        revaluations.Where(x => x.FixedAssetId == asset.Id).Sum(x => x.SurplusAmount) -
                        depreciationEntries.Where(x => x.FixedAssetId == asset.Id).Sum(x => x.Amount) -
                        impairments.Where(x => x.FixedAssetId == asset.Id).Sum(x => x.ImpairmentLoss) +
                        ComponentMovement(null);
                    if (Math.Abs(currentExpectedNbv - asset.CurrentNbv) > Tolerance)
                        exceptions++;
                }

                if (!asset.DisposalDate.HasValue || asset.DisposalDate.Value >= endExclusive)
                {
                    activeAssetCount++;
                    if (historicalNbv < -Tolerance || historicalNbv + Tolerance < asset.ResidualValue)
                        exceptions++;
                    balance += historicalNbv;
                }
            }

            var explanation = recognizedAssetCount == 0
                ? $"No fixed asset had a posted acquisition or component-allocation source on or before {endExclusive.AddDays(-1):yyyy-MM-dd}; historical NBV is zero and every configured asset-cost and accumulated-depreciation control account is still checked."
                : $"Historical fixed-asset NBV reconstructed from posted acquisition-source journals and dated depreciation, revaluation, impairment and component-transfer events; assets recognized by period end: {recognizedAssetCount}; assets active at period end: {activeAssetCount}; reconstructed NBV: {balance:0.00}; lifecycle/source/current-register exceptions: {exceptions}. Assets disposed on or before period end are excluded only after their disposal journal evidence and event chronology validate.";
            if (exceptions > 0)
                explanation += " The historical reconciliation remains blocked until missing acquisition, lifecycle, disposal, component-transfer or current-register evidence is corrected.";
            return (balance, exceptions, explanation);
        }

        public async Task<decimal> GlDebitBalanceAsync(Guid companyId, IReadOnlyCollection<Guid> accountIds, DateTime asOf, CancellationToken ct = default)
        {
            if (accountIds.Count == 0) return 0m;
            var endExclusive = ReportingDates.EndExclusive(asOf);
            var lines = _db.JournalEntries
                .Where(j => j.CompanyId == companyId && (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed) && j.EntryDate < endExclusive)
                .SelectMany(j => j.Lines).Where(l => accountIds.Contains(l.GlAccountId));
            var d = await lines.SumAsync(l => (decimal?)l.BaseDebit, ct) ?? 0m;
            var c = await lines.SumAsync(l => (decimal?)l.BaseCredit, ct) ?? 0m;
            return d - c;
        }

        /// <summary>Control accounts come from the company setting "recon.&lt;area&gt;.accounts" (comma-separated ids); otherwise the account most used by that module's journals.</summary>
        private async Task<List<Guid>> ControlAccountsAsync(Guid companyId, string area, JournalSource source, bool creditSide, GlAccountType type, CancellationToken ct)
        {
            var configured = await _settings.GetAsync(companyId, $"recon.{area.ToLowerInvariant()}.accounts", ct);
            if (!string.IsNullOrWhiteSpace(configured))
            {
                var configuredIds = new List<Guid>();
                foreach (var token in configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!Guid.TryParse(token, out var id) || id == Guid.Empty)
                        throw new InvalidOperationException($"The configured {area} control-account list contains an invalid account ID.");
                    if (!configuredIds.Contains(id)) configuredIds.Add(id);
                }
                var configuredAccounts = await _db.GlAccounts
                    .Where(a => a.CompanyId == companyId && configuredIds.Contains(a.Id))
                    .Select(a => new { a.Id, a.Type, a.IsActive }).ToListAsync(ct);
                if (configuredAccounts.Count != configuredIds.Count ||
                    configuredAccounts.Any(a => a.Type != type || !a.IsActive))
                    throw new InvalidOperationException($"Every configured {area} control account must be active, belong to this company and have account type {type}.");
                return configuredIds;
            }
            var q = _db.JournalEntries.Where(j => j.CompanyId == companyId && j.Source == source &&
                (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed)).SelectMany(j => j.Lines);
            q = creditSide ? q.Where(l => l.BaseCredit > 0) : q.Where(l => l.BaseDebit > 0);
            var typed = _db.GlAccounts.Where(a => a.CompanyId == companyId && a.Type == type).Select(a => a.Id);
            var top = await q.Where(l => typed.Contains(l.GlAccountId)).GroupBy(l => l.GlAccountId).Select(g => new { g.Key, N = g.Count() }).OrderByDescending(x => x.N).Take(1).ToListAsync(ct);
            return top.Select(t => t.Key).ToList();
        }

        // ---------------------------------------------------------------------------------------------
        // Runs
        // ---------------------------------------------------------------------------------------------
        private static bool PayrollJournalMatchesRun(PayrollRun run, JournalEntry journal) =>
            PayrollStatutoryPaymentEvidenceValidator.PayrollJournalMatchesRun(run, journal);

        private static bool IsBalancedPostedSourceJournal(JournalEntry journal) =>
            journal.Lines.Count >= 2 &&
            Math.Abs(journal.Lines.Sum(line => line.Debit) - journal.Lines.Sum(line => line.Credit)) <= Tolerance &&
            Math.Abs(journal.Lines.Sum(line => line.BaseDebit) - journal.Lines.Sum(line => line.BaseCredit)) <= Tolerance &&
            journal.Lines.All(line => line.Debit >= 0m && line.Credit >= 0m &&
                line.BaseDebit >= 0m && line.BaseCredit >= 0m &&
                !(line.Debit > 0m && line.Credit > 0m) &&
                !(line.BaseDebit > 0m && line.BaseCredit > 0m));

        // AR/AP settlements can legitimately contain foreign-currency control and bank
        // lines plus functional-currency realised-FX adjustments. Their raw amounts must
        // not be summed across currencies; balance and line integrity are assessed in base.
        private static bool IsBalancedPostedSettlementJournal(JournalEntry journal, string settlementCurrency, string functionalCurrency) =>
            journal.Lines.Count >= 2 &&
            Math.Abs(journal.Lines.Sum(line => line.BaseDebit) -
                journal.Lines.Sum(line => line.BaseCredit)) <= Tolerance &&
            journal.Lines.All(line => line.Debit >= 0m && line.Credit >= 0m &&
                line.BaseDebit >= 0m && line.BaseCredit >= 0m &&
                !(line.Debit > 0m && line.Credit > 0m) &&
                !(line.BaseDebit > 0m && line.BaseCredit > 0m) &&
                (string.Equals(line.Currency, settlementCurrency, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(line.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase)) &&
                (!string.Equals(line.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                 Math.Abs(line.ExchangeRate - 1m) <= 0.0000001m) &&
                line.ExchangeRate > 0m &&
                Math.Abs(line.BaseDebit - Math.Round(line.Debit * line.ExchangeRate, 6,
                    MidpointRounding.AwayFromZero)) <= Tolerance &&
                Math.Abs(line.BaseCredit - Math.Round(line.Credit * line.ExchangeRate, 6,
                    MidpointRounding.AwayFromZero)) <= Tolerance);

        private async Task<bool> ApSettlementAllocationsMatchAsync(
            Guid companyId, ApPayment payment, JournalEntry settlementJournal,
            IReadOnlyDictionary<Guid, ApInvoice> invoices,
            IReadOnlyDictionary<Guid, JournalEntry> sourceJournals,
            string functionalCurrency, CancellationToken ct)
        {
            if (payment.Allocations.Select(x => x.ApInvoiceId).Distinct().Count() != payment.Allocations.Count)
                return false;
            var bankLines = settlementJournal.Lines.Where(line =>
                line.Narrative == "Cash/bank paid out" && line.Debit == 0m &&
                line.Credit == payment.Amount &&
                string.Equals(line.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase)).ToList();
            if (bankLines.Count != 1 || bankLines[0].ExchangeRate <= 0m ||
                Math.Abs(bankLines[0].BaseCredit -
                    JournalValidator.Round(payment.Amount * bankLines[0].ExchangeRate)) > Tolerance ||
                bankLines[0].BaseDebit != 0m)
                return false;

            var expectedLineIds = new HashSet<Guid> { bankLines[0].Id };
            var legacyFxLines = settlementJournal.Lines.Where(line =>
                line.Narrative == "Realised FX gain/loss").ToList();
            var expectedLegacyDifference = 0m;
            var hasProjectDimensions = false;
            var hasPerInvoiceFx = false;
            foreach (var allocation in payment.Allocations)
            {
                if (!invoices.TryGetValue(allocation.ApInvoiceId, out var invoice) ||
                    invoice.SupplierId != payment.SupplierId ||
                    !string.Equals(invoice.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase) ||
                    !invoice.JournalEntryId.HasValue ||
                    !sourceJournals.TryGetValue(invoice.JournalEntryId.Value, out var sourceJournal) ||
                    !InvoiceJournalMatches(sourceJournal, JournalSource.AP, invoice.InvoiceNo,
                        invoice.InvoiceDate, invoice.Currency, invoice.ExchangeRate, invoice.Total))
                    return false;

                Project? invoiceProject = null;
                if (invoice.ProjectId.HasValue)
                {
                    invoiceProject = await _db.Projects.IgnoreQueryFilters().SingleOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == invoice.ProjectId.Value, ct);
                    if (invoiceProject == null) return false;
                }
                var projectCostCentreId = invoiceProject?.CostCentreId;
                hasProjectDimensions = hasProjectDimensions || invoice.ProjectId.HasValue ||
                    invoice.FundCentreId.HasValue || invoice.GrantId.HasValue || projectCostCentreId.HasValue;
                var payable = invoice.Total - invoice.WhtAmount;
                var sourceControlLines = sourceJournal.Lines.Where(line =>
                    line.Narrative == "AP: " + invoice.InvoiceNo && line.Credit > 0m &&
                    line.Debit == 0m).ToList();
                if (sourceControlLines.Count != 1 ||
                    Math.Abs(sourceControlLines[0].Credit - payable) > Tolerance ||
                    Math.Abs(sourceControlLines[0].BaseCredit -
                        JournalValidator.Round(payable * invoice.ExchangeRate)) > Tolerance ||
                    sourceControlLines[0].ProjectId != invoice.ProjectId ||
                    sourceControlLines[0].FundCentreId != invoice.FundCentreId ||
                    sourceControlLines[0].GrantId != invoice.GrantId ||
                    sourceControlLines[0].CostCentreId != projectCostCentreId)
                    return false;

                var settlementLines = settlementJournal.Lines.Where(line =>
                    line.GlAccountId == sourceControlLines[0].GlAccountId &&
                    line.Narrative == $"AP settlement invoice {invoice.Id:N}").ToList();
                if (settlementLines.Count != 1 ||
                    Math.Abs(settlementLines[0].Debit - allocation.AmountApplied) > Tolerance ||
                    settlementLines[0].Credit != 0m ||
                    Math.Abs(settlementLines[0].BaseDebit -
                        JournalValidator.Round(allocation.AmountApplied * invoice.ExchangeRate)) > Tolerance ||
                    settlementLines[0].BaseCredit != 0m ||
                    !string.Equals(settlementLines[0].Currency, payment.Currency, StringComparison.OrdinalIgnoreCase) ||
                    Math.Abs(settlementLines[0].ExchangeRate - invoice.ExchangeRate) > 0.0000001m ||
                    settlementLines[0].ProjectId != invoice.ProjectId ||
                    settlementLines[0].FundCentreId != invoice.FundCentreId ||
                    settlementLines[0].GrantId != invoice.GrantId ||
                    settlementLines[0].CostCentreId != projectCostCentreId)
                    return false;
                expectedLineIds.Add(settlementLines[0].Id);

                var revalued = settlementJournal.Lines.Where(line =>
                    line.Narrative == $"Revalued AP settlement invoice {invoice.Id:N}").ToList();
                if (revalued.Count > 1 || revalued.Any(line =>
                    line.GlAccountId != sourceControlLines[0].GlAccountId ||
                    !string.Equals(line.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                    Math.Abs(line.ExchangeRate - 1m) > 0.0000001m ||
                    line.ProjectId != invoice.ProjectId || line.FundCentreId != invoice.FundCentreId ||
                    line.GrantId != invoice.GrantId || line.CostCentreId != projectCostCentreId))
                    return false;
                foreach (var line in revalued) expectedLineIds.Add(line.Id);

                var carryingReleased = settlementLines[0].BaseDebit +
                    revalued.Sum(line => line.BaseDebit) - revalued.Sum(line => line.BaseCredit);
                var cashBase = JournalValidator.Round(allocation.AmountApplied * bankLines[0].ExchangeRate);
                var realisedDifference = JournalValidator.Round(carryingReleased - cashBase);
                var realisedFx = settlementJournal.Lines.Where(line =>
                    line.Narrative == $"Realised FX gain/loss AP settlement invoice {invoice.Id:N}").ToList();
                if (realisedDifference == 0m && realisedFx.Count != 0 ||
                    realisedDifference != 0m && realisedFx.Count > 1 ||
                    realisedFx.Any(line =>
                        !string.Equals(line.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                        Math.Abs(line.ExchangeRate - 1m) > 0.0000001m ||
                        line.ProjectId != invoice.ProjectId || line.FundCentreId != invoice.FundCentreId ||
                        line.GrantId != invoice.GrantId || line.CostCentreId != projectCostCentreId ||
                        line.Debit != (realisedDifference < 0m ? -realisedDifference : 0m) ||
                        line.Credit != (realisedDifference > 0m ? realisedDifference : 0m)))
                    return false;
                if (realisedFx.Count == 1)
                {
                    hasPerInvoiceFx = true;
                    var expectedFxType = realisedDifference > 0m ? GlAccountType.Income : GlAccountType.Expense;
                    if (!await _db.GlAccounts.AnyAsync(x => x.CompanyId == companyId &&
                        x.Id == realisedFx[0].GlAccountId && x.Type == expectedFxType, ct))
                        return false;
                    expectedLineIds.Add(realisedFx[0].Id);
                }
                else if (realisedDifference != 0m)
                {
                    if (invoice.ProjectId.HasValue || invoice.FundCentreId.HasValue || invoice.GrantId.HasValue)
                        return false; // Historical aggregate FX journals cannot prove project/fund attribution.
                    expectedLegacyDifference += carryingReleased - allocation.AmountApplied * bankLines[0].ExchangeRate;
                }
            }
            expectedLegacyDifference = JournalValidator.Round(expectedLegacyDifference);
            if (legacyFxLines.Count > 0)
            {
                if (hasPerInvoiceFx || hasProjectDimensions || legacyFxLines.Count != 1 ||
                    expectedLegacyDifference == 0m)
                    return false;
                var legacy = legacyFxLines[0];
                var legacyFxType = expectedLegacyDifference > 0m ? GlAccountType.Income : GlAccountType.Expense;
                if (!string.Equals(legacy.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                    Math.Abs(legacy.ExchangeRate - 1m) > 0.0000001m ||
                    legacy.ProjectId.HasValue || legacy.FundCentreId.HasValue || legacy.GrantId.HasValue || legacy.CostCentreId.HasValue ||
                    legacy.Debit != (expectedLegacyDifference < 0m ? -expectedLegacyDifference : 0m) ||
                    legacy.Credit != (expectedLegacyDifference > 0m ? expectedLegacyDifference : 0m) ||
                    !await _db.GlAccounts.AnyAsync(x => x.CompanyId == companyId &&
                        x.Id == legacy.GlAccountId && x.Type == legacyFxType, ct))
                    return false;
                expectedLineIds.Add(legacy.Id);
            }
            else if (expectedLegacyDifference != 0m)
                return false;
            return expectedLineIds.Count == settlementJournal.Lines.Count &&
                settlementJournal.Lines.All(line => expectedLineIds.Contains(line.Id));
        }

        private static bool ArSettlementAllocationsMatch(
            ArReceipt receipt, JournalEntry settlementJournal,
            IReadOnlyDictionary<Guid, ArInvoice> invoices,
            IReadOnlyDictionary<Guid, JournalEntry> sourceJournals)
        {
            foreach (var allocation in receipt.Allocations)
            {
                if (!invoices.TryGetValue(allocation.ArInvoiceId, out var invoice) ||
                    invoice.CustomerId != receipt.CustomerId ||
                    !string.Equals(invoice.Currency, receipt.Currency, StringComparison.OrdinalIgnoreCase) ||
                    !invoice.JournalEntryId.HasValue ||
                    !sourceJournals.TryGetValue(invoice.JournalEntryId.Value, out var sourceJournal) ||
                    !InvoiceJournalMatches(sourceJournal, JournalSource.AR, invoice.InvoiceNo,
                        invoice.InvoiceDate, invoice.Currency, invoice.ExchangeRate, invoice.Total))
                    return false;

                var sourceControlLines = sourceJournal.Lines.Where(line =>
                    line.Narrative == "AR: " + invoice.InvoiceNo && line.Debit > 0m).ToList();
                if (sourceControlLines.Count != 1 ||
                    Math.Abs(sourceControlLines[0].Debit - invoice.Total) > Tolerance)
                    return false;

                var settlementLines = settlementJournal.Lines.Where(line =>
                    line.GlAccountId == sourceControlLines[0].GlAccountId &&
                    line.Narrative == $"AR settlement invoice {invoice.Id:N}").ToList();
                if (settlementLines.Count != 1 ||
                    Math.Abs(settlementLines[0].Credit - allocation.AmountApplied) > Tolerance ||
                    settlementLines[0].Debit != 0m ||
                    !string.Equals(settlementLines[0].Currency, receipt.Currency, StringComparison.OrdinalIgnoreCase) ||
                    Math.Abs(settlementLines[0].ExchangeRate - invoice.ExchangeRate) > 0.0000001m)
                    return false;
            }
            return true;
        }

        private static Guid? InvoiceControlAccountId(
            JournalEntry? sourceJournal, string narrative, bool creditSide)
        {
            if (sourceJournal == null) return null;
            var lines = sourceJournal.Lines.Where(line => line.Narrative == narrative &&
                (creditSide ? line.Credit > 0m && line.Debit == 0m : line.Debit > 0m && line.Credit == 0m))
                .ToList();
            return lines.Count == 1 ? lines[0].GlAccountId : null;
        }

        private async Task<decimal> InvoiceCarryingAtAsync(
            Guid companyId, Guid controlAccountId, Guid invoiceId, bool receivable,
            string currency, string functionalCurrency, DateTime asOf,
            decimal outstandingForeign, decimal originalRate, CancellationToken ct)
        {
            if (outstandingForeign <= 0m) return 0m;
            var originalCarrying = Math.Round(outstandingForeign * originalRate, 6, MidpointRounding.AwayFromZero);
            if (string.Equals(currency, functionalCurrency, StringComparison.OrdinalIgnoreCase))
                return originalCarrying;

            var revalued = await ApexERP.Application.Services.FxSettlementPosting.RevaluedCarryingAsync(
                _db, companyId, controlAccountId, invoiceId, receivable, currency,
                functionalCurrency, asOf, outstandingForeign, outstandingForeign, ct);
            return revalued ?? originalCarrying;
        }

        private static bool SettlementJournalMatches(
            JournalEntry journal, JournalSource expectedSource, string settlementNumber,
            DateTime settlementDate, string currency, string functionalCurrency, decimal amount)
        {
            var currencyLines = journal.Lines.Where(line =>
                string.Equals(line.Currency, currency, StringComparison.OrdinalIgnoreCase)).ToList();
            return journal.Source == expectedSource && journal.ReversalOfId == null &&
                string.Equals(journal.Reference, settlementNumber, StringComparison.Ordinal) &&
                journal.EntryDate.Date == settlementDate.Date &&
                IsBalancedPostedSettlementJournal(journal, currency, functionalCurrency) &&
                currencyLines.Count >= 2 &&
                Math.Abs(currencyLines.Sum(line => line.Debit) - amount) <= Tolerance &&
                Math.Abs(currencyLines.Sum(line => line.Credit) - amount) <= Tolerance;
        }

        private static bool InvoiceJournalMatches(
            JournalEntry journal, JournalSource expectedSource, string invoiceNumber,
            DateTime invoiceDate, string currency, decimal exchangeRate, decimal total)
        {
            return journal.Source == expectedSource && journal.ReversalOfId == null &&
                string.Equals(journal.Reference, invoiceNumber, StringComparison.Ordinal) &&
                journal.EntryDate.Date == invoiceDate.Date &&
                IsBalancedPostedSourceJournal(journal) &&
                Math.Abs(journal.Lines.Sum(line => line.Debit) - total) <= Tolerance &&
                Math.Abs(journal.Lines.Sum(line => line.Credit) - total) <= Tolerance &&
                journal.Lines.All(line =>
                    string.Equals(line.Currency, currency, StringComparison.OrdinalIgnoreCase) &&
                    line.ExchangeRate > 0m &&
                    Math.Abs(line.ExchangeRate - exchangeRate) <= 0.0000001m &&
                    Math.Abs(line.BaseDebit - Math.Round(line.Debit * exchangeRate, 6, MidpointRounding.AwayFromZero)) <= Tolerance &&
                    Math.Abs(line.BaseCredit - Math.Round(line.Credit * exchangeRate, 6, MidpointRounding.AwayFromZero)) <= Tolerance);
        }

        internal static async Task<int> CountInvalidJournalReversalEvidenceAsync(
            IQueryable<JournalEntry> journalQuery, IReadOnlyCollection<Guid> companyIds, CancellationToken ct)
        {
            if (companyIds.Count == 0 || companyIds.Any(id => id == Guid.Empty))
                throw new ArgumentException("A non-empty list of valid company IDs is required.", nameof(companyIds));

            var reversed = await journalQuery.AsNoTracking().Include(j => j.Lines)
                .Where(j => companyIds.Contains(j.CompanyId) && j.Status == JournalStatus.Reversed)
                .ToListAsync(ct);
            var reversals = await journalQuery.AsNoTracking().Include(j => j.Lines)
                .Where(j => companyIds.Contains(j.CompanyId) && j.ReversalOfId.HasValue)
                .ToListAsync(ct);
            var reversedById = reversed.ToDictionary(j => j.Id);
            var reversalsByOriginal = reversals.GroupBy(j => j.ReversalOfId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList());
            var invalidOriginals = reversed.Count(original =>
                !reversalsByOriginal.TryGetValue(original.Id, out var matches) ||
                matches.Count != 1 || !JournalReversesExactly(original, matches[0]));
            var invalidReversals = reversals.Count(reversal =>
                !reversedById.TryGetValue(reversal.ReversalOfId!.Value, out var original) ||
                !JournalReversesExactly(original, reversal));
            return invalidOriginals + invalidReversals;
        }

        internal static async Task EnsureExactJournalReversalEvidenceAsync(
            IQueryable<JournalEntry> journalQuery, IReadOnlyCollection<Guid> companyIds,
            CancellationToken ct, string context)
        {
            var invalid = await CountInvalidJournalReversalEvidenceAsync(journalQuery, companyIds, ct);
            if (invalid > 0)
                throw new InvalidOperationException(
                    $"{context} is blocked by {invalid} missing, duplicate, cross-company or non-exact journal reversal evidence issue(s).");
        }

        /// <summary>
        /// Validates reversal lineage only for journals selected as source evidence. The related
        /// population includes each selected journal's original and every direct reversal sibling,
        /// regardless of sibling status, so draft/pending duplicates cannot be ignored.
        /// </summary>
        internal static IReadOnlyList<Guid> FindInvalidSelectedJournalReversalEvidence(
            IReadOnlyCollection<JournalEntry> relatedJournals,
            IReadOnlyCollection<Guid> selectedJournalIds)
        {
            if (selectedJournalIds.Any(id => id == Guid.Empty))
                throw new ArgumentException("Selected journal IDs must be valid.", nameof(selectedJournalIds));

            var byId = relatedJournals.GroupBy(journal => journal.Id)
                .ToDictionary(group => group.Key, group => group.Single());
            var invalid = new List<Guid>();
            foreach (var selectedId in selectedJournalIds.Distinct())
            {
                if (!byId.TryGetValue(selectedId, out var selected))
                {
                    invalid.Add(selectedId);
                    continue;
                }

                var originalId = selected.ReversalOfId ?? selected.Id;
                if (!byId.TryGetValue(originalId, out var original))
                {
                    invalid.Add(selectedId);
                    continue;
                }

                var directReversals = relatedJournals
                    .Where(journal => journal.ReversalOfId == originalId).ToArray();
                if (!HasExactJournalReversalLifecycle(original, directReversals) ||
                    (selected.ReversalOfId.HasValue &&
                     directReversals.Count(journal => journal.Id == selected.Id) != 1))
                    invalid.Add(selectedId);
            }

            return invalid.Distinct().ToArray();
        }

        internal static async Task EnsureSelectedJournalReversalEvidenceAsync(
            IQueryable<JournalEntry> journalQuery, Guid companyId,
            IReadOnlyCollection<Guid> selectedJournalIds, CancellationToken ct, string context)
        {
            if (companyId == Guid.Empty || selectedJournalIds.Any(id => id == Guid.Empty))
                throw new ArgumentException("A valid company and selected journal IDs are required.");
            var ids = selectedJournalIds.Distinct().ToArray();
            if (ids.Length == 0) return;

            var selected = await journalQuery.AsNoTracking().Include(journal => journal.Lines)
                .Where(journal => journal.CompanyId == companyId && ids.Contains(journal.Id))
                .ToListAsync(ct);
            if (selected.Count != ids.Length)
                throw new InvalidOperationException($"{context} references a missing or foreign-company journal.");

            var originalIds = selected.Select(journal => journal.ReversalOfId ?? journal.Id)
                .Distinct().ToArray();
            // Keep the tenant query filter active, but do not constrain this related
            // population to the selected company: a foreign-company sibling pointing at
            // the selected original is itself invalid reversal evidence.
            var related = await journalQuery.AsNoTracking().Include(journal => journal.Lines)
                .Where(journal => originalIds.Contains(journal.Id) ||
                    (journal.ReversalOfId.HasValue && originalIds.Contains(journal.ReversalOfId.Value)))
                .ToListAsync(ct);
            var invalid = FindInvalidSelectedJournalReversalEvidence(related, ids);
            if (invalid.Count > 0)
                throw new InvalidOperationException(
                    $"{context} is blocked by {invalid.Count} selected journal(s) with missing, duplicate, non-exact or invalid reversal evidence.");
        }

        internal static async Task EnsureCashJournalReversalEvidenceAsync(
            IQueryable<JournalEntry> journalQuery,
            IQueryable<JournalLine> journalLineQuery,
            IQueryable<GlAccount> accountQuery,
            Guid companyId,
            IReadOnlyCollection<Guid> cashAccountIds,
            DateTime asOfExclusive,
            CancellationToken ct,
            string context)
        {
            if (companyId == Guid.Empty || asOfExclusive == default)
                throw new ArgumentException("A valid company and cash-flow reporting boundary are required.");
            var accountIds = cashAccountIds.Distinct().ToArray();
            if (accountIds.Any(id => id == Guid.Empty))
                throw new ArgumentException("Cash-equivalent account identifiers must be valid.");
            if (accountIds.Length == 0) return;

            // Validate every historical journal that contributes to opening or closing cash,
            // not only the current-period movements. A Draft/Pending/duplicate reversal sibling
            // invalidates an otherwise Posted cash journal and must not be silently netted.
            var selectedJournalIds = await (
                from line in journalLineQuery.AsNoTracking()
                join journal in journalQuery.AsNoTracking() on line.JournalEntryId equals journal.Id
                join account in accountQuery.AsNoTracking() on line.GlAccountId equals account.Id
                where journal.CompanyId == companyId && account.CompanyId == companyId &&
                    accountIds.Contains(account.Id) &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < asOfExclusive
                select journal.Id
            ).Distinct().ToArrayAsync(ct);

            await EnsureSelectedJournalReversalEvidenceAsync(
                journalQuery, companyId, selectedJournalIds, ct, context);
        }

        internal static bool HasExactJournalReversalLifecycle(
            JournalEntry original, IReadOnlyCollection<JournalEntry> directReversals)
        {
            if (original.ReversalOfId.HasValue)
                return false;
            if (original.Status == JournalStatus.Posted)
                return directReversals.Count == 0;
            return original.Status == JournalStatus.Reversed &&
                directReversals.Count == 1 &&
                JournalReversesExactly(original, directReversals.Single());
        }

        internal static bool HasExactJournalReversalLifecycle(
            JournalEntry original, IReadOnlyCollection<JournalEntry> directReversals,
            Guid? linkedReversalId)
        {
            if (original.ReversalOfId.HasValue)
                return false;
            if (original.Status == JournalStatus.Posted)
                return directReversals.Count == 0 && !linkedReversalId.HasValue;
            return original.Status == JournalStatus.Reversed &&
                directReversals.Count == 1 &&
                linkedReversalId == directReversals.Single().Id &&
                JournalReversesExactly(original, directReversals.Single());
        }

        public static bool JournalReversesExactly(JournalEntry original, JournalEntry reversal, bool requireFxAllocationNarrative = false, bool requireGrantDimension = false)
        {
            if (original.Id == reversal.Id || original.ReversalOfId.HasValue ||
                original.CompanyId != reversal.CompanyId || original.Status != JournalStatus.Reversed ||
                reversal.Status != JournalStatus.Posted || reversal.ReversalOfId != original.Id ||
                original.Source != reversal.Source || original.Reference != reversal.Reference ||
                reversal.EntryDate.Date < original.EntryDate.Date ||
                original.Lines.Count < 2 || original.Lines.Count != reversal.Lines.Count ||
                (requireGrantDimension && (!original.Lines.Any(line => line.GrantId.HasValue) ||
                    string.IsNullOrWhiteSpace(original.Reference))))
                return false;
            var remaining = reversal.Lines.ToList();
            foreach (var source in original.Lines)
            {
                var matches = remaining.Where(candidate =>
                {
                    var sourceHasFxAllocation = source.Narrative?.Contains("ApexERP-FX-INV:", StringComparison.Ordinal) == true;
                    var reversalHasFxAllocation = candidate.Narrative?.Contains("ApexERP-FX-INV:", StringComparison.Ordinal) == true;
                    return candidate.GlAccountId == source.GlAccountId &&
                        candidate.Debit == source.Credit && candidate.Credit == source.Debit &&
                        candidate.BaseDebit == source.BaseCredit && candidate.BaseCredit == source.BaseDebit &&
                        string.Equals(candidate.Currency, source.Currency, StringComparison.OrdinalIgnoreCase) &&
                        candidate.ExchangeRate == source.ExchangeRate &&
                        candidate.CostCentreId == source.CostCentreId &&
                        candidate.FundCentreId == source.FundCentreId &&
                        candidate.GrantId == source.GrantId &&
                        candidate.TaxCodeId == source.TaxCodeId &&
                        candidate.ProjectId == source.ProjectId &&
                        (!requireFxAllocationNarrative ||
                            (sourceHasFxAllocation == reversalHasFxAllocation &&
                             (!sourceHasFxAllocation ||
                              string.Equals(candidate.Narrative, source.Narrative, StringComparison.Ordinal))));
                }).ToList();
                if (matches.Count == 0) return false;
                remaining.Remove(matches[0]);
            }
            // Settlement journals can contain both transaction-currency control lines and
            // functional-currency FX lines. Raw amounts in different currencies cannot be
            // added together; require exact line reversal and balanced functional amounts.
            bool BalancedReversalEvidence(JournalEntry journal)
            {
                var currencies = journal.Lines.Select(x => x.Currency?.ToUpperInvariant()).Distinct().ToList();
                var validLines = journal.Lines.All(x => !string.IsNullOrWhiteSpace(x.Currency) &&
                    x.ExchangeRate > 0m && x.Debit >= 0m && x.Credit >= 0m &&
                    x.BaseDebit >= 0m && x.BaseCredit >= 0m &&
                    !(x.Debit > 0m && x.Credit > 0m) && !(x.BaseDebit > 0m && x.BaseCredit > 0m) &&
                    Math.Abs(x.BaseDebit - Math.Round(x.Debit * x.ExchangeRate, 6, MidpointRounding.AwayFromZero)) <= Tolerance &&
                    Math.Abs(x.BaseCredit - Math.Round(x.Credit * x.ExchangeRate, 6, MidpointRounding.AwayFromZero)) <= Tolerance);
                if (!validLines || currencies.Any(x => string.IsNullOrWhiteSpace(x))) return false;
                if (currencies.Count <= 1)
                    return Math.Abs(journal.Lines.Sum(x => x.Debit) - journal.Lines.Sum(x => x.Credit)) <= Tolerance &&
                        Math.Abs(journal.Lines.Sum(x => x.BaseDebit) - journal.Lines.Sum(x => x.BaseCredit)) <= Tolerance;

                // The original journal is Reversed, not Posted, by definition. Validate
                // its line evidence directly rather than calling a helper that requires
                // JournalStatus.Posted; the reversal journal's status was checked above.
                return Math.Abs(journal.Lines.Sum(x => x.BaseDebit) - journal.Lines.Sum(x => x.BaseCredit)) <= Tolerance;
            }
            return remaining.Count == 0 &&
                BalancedReversalEvidence(original) && BalancedReversalEvidence(reversal);
        }

        private static bool HasExactFundCentreInvoiceMovement(
            JournalEntry journal, Guid fundCentreId, ApInvoice invoice, decimal expectedBaseAmount)
        {
            if (invoice.ExchangeRate <= 0m || string.IsNullOrWhiteSpace(invoice.Currency) ||
                !IsBalancedPostedSourceJournal(journal))
                return false;
            var tagged = journal.Lines.Where(line => line.FundCentreId == fundCentreId).ToList();
            return tagged.Count > 0 &&
                tagged.All(line => line.Debit > 0m && line.Credit == 0m &&
                    line.BaseDebit > 0m && line.BaseCredit == 0m &&
                    string.Equals(line.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) &&
                    line.ExchangeRate == invoice.ExchangeRate &&
                    Math.Abs(line.BaseDebit - line.Debit * invoice.ExchangeRate) <= Tolerance) &&
                Math.Abs(tagged.Sum(line => line.BaseDebit) - expectedBaseAmount) <= Tolerance;
        }

        private static bool GrantJournalReversesExactly(JournalEntry original, JournalEntry reversal) =>
            JournalReversesExactly(original, reversal, requireGrantDimension: true);

        private async Task<string?> ValidatePayrollStatutoryFilingEvidenceAsync(
            Guid companyId, DateTime asOf, CancellationToken ct)
        {
            var endExclusive = ReportingDates.EndExclusive(asOf);
            var events = await _db.AuditLogs.AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.Module == "Payroll" &&
                    x.EntityType == "PayrollStatutoryReturn" &&
                    x.Timestamp < endExclusive &&
                    (x.Action == "PayrollStatutoryReturn.Prepared" ||
                     x.Action == "PayrollStatutoryReturn.Submitted" ||
                     x.Action == "PayrollStatutoryReturn.Acknowledged" ||
                     x.Action == "PayrollStatutoryReturn.Rejected" ||
                     x.Action == "PayrollStatutoryReturn.PaymentConfirmed"))
                .OrderBy(x => x.Timestamp).ToListAsync(ct);

            var prepared = events.Where(x => x.Action == "PayrollStatutoryReturn.Prepared").ToList();
            if (prepared.Count == 0)
                return "No prepared statutory return evidence exists for the posted payroll population.";

            var usedPaymentBankTransactions = new HashSet<Guid>();
            foreach (var paymentEvent in events.Where(x => x.Action == "PayrollStatutoryReturn.PaymentConfirmed"))
            {
                // Legacy payment events without bank links are rejected within their own filing below;
                // they must not block unrelated periods. Non-empty links are still globally unique.
                if (!TryReadJson(paymentEvent.AfterValueJson, out var paymentEvidence) ||
                    !TryReadGuid(paymentEvidence, "BankTransactionId", out var bankTransactionId) ||
                    bankTransactionId == Guid.Empty)
                    continue;
                if (!usedPaymentBankTransactions.Add(bankTransactionId))
                    return "A reconciled bank transaction has been reused across payroll statutory payment events.";
            }
            foreach (var filing in prepared)
            {
                if (!TryReadJson(filing.AfterValueJson, out var snapshot))
                    return "The prepared filing JSON is malformed.";

                if (!TryReadGuid(snapshot, "FilingId", out var filingId) || filingId != filing.EntityId ||
                    !TryReadGuid(snapshot, "CompanyId", out var snapshotCompanyId) || snapshotCompanyId != companyId ||
                    !TryReadInt(snapshot, "Year", out var year) ||
                    !TryReadInt(snapshot, "Month", out var month) || month is < 1 or > 12 ||
                    !TryReadString(snapshot, "Currency", out var currency) || currency.Length != 3 ||
                    !TryReadDecimal(snapshot, "Paye", out var paye) ||
                    !TryReadDecimal(snapshot, "NssaEmployee", out var nssaEmployee) ||
                    !TryReadDecimal(snapshot, "NssaEmployer", out var nssaEmployer) ||
                    !TryReadDecimal(snapshot, "AidsLevy", out var aidsLevy) ||
                    !TryReadGuidArray(snapshot, "PayrollRunIds", out var payrollRunIds) ||
                    payrollRunIds.Count == 0 || payrollRunIds.Distinct().Count() != payrollRunIds.Count ||
                    !TryReadInt(snapshot, "EmployeeCount", out var employeeCount) ||
                    !TryReadDecimal(snapshot, "GrossPayroll", out var grossPayroll) ||
                    !TryReadDecimal(snapshot, "TotalLiability", out var totalLiability) ||
                    !TryReadDecimal(snapshot, "YtdGrossPayroll", out var ytdGrossPayroll) ||
                    !TryReadDecimal(snapshot, "YtdPaye", out var ytdPaye) ||
                    !TryReadDecimal(snapshot, "YtdNssaEmployee", out var ytdNssaEmployee) ||
                    !TryReadDecimal(snapshot, "YtdNssaEmployer", out var ytdNssaEmployer) ||
                    !TryReadDecimal(snapshot, "YtdAidsLevy", out var ytdAidsLevy) ||
                    !TryReadDecimal(snapshot, "YtdTotalLiability", out var ytdTotalLiability) ||
                    paye < 0m || nssaEmployee < 0m || nssaEmployer < 0m || aidsLevy < 0m ||
                    employeeCount <= 0 || grossPayroll < 0m || totalLiability < 0m ||
                    year > asOf.Year || (year == asOf.Year && month > asOf.Month))
                    return "The prepared filing snapshot metadata, amounts, period or payroll-run IDs are invalid.";

                // Rebuild the frozen filing figures from the exact same-company posted payroll
                // runs. A valid hash alone proves immutability, not that the snapshot matches
                // the payroll source population or that later runs have not made it stale.
                var sourceRuns = await _db.PayrollRuns.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && payrollRunIds.Contains(x.Id))
                    .ToListAsync(ct);
                if (sourceRuns.Count != payrollRunIds.Count ||
                    sourceRuns.Any(x => x.Status != PayrollRunStatus.Posted ||
                        x.PeriodYear != year || x.PeriodMonth != month ||
                        !string.Equals(x.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
                        !x.JournalEntryId.HasValue))
                    return "The filing payroll-run IDs do not resolve to the exact same-company posted payroll population.";
                var currentPeriodRunIds = await _db.PayrollRuns.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && x.PeriodYear == year &&
                        x.PeriodMonth == month && x.Currency == currency &&
                        x.Status == PayrollRunStatus.Posted)
                    .Select(x => x.Id).ToListAsync(ct);
                if (!currentPeriodRunIds.ToHashSet().SetEquals(payrollRunIds))
                    return "The filing omits a posted payroll run or includes a run from another period or currency.";
                var currentLines = sourceRuns.SelectMany(x => x.Lines).ToList();
                var sourceEmployeeCount = currentLines.Select(x => x.EmployeeId).Distinct().Count();
                if (sourceEmployeeCount != employeeCount ||
                    Math.Abs(currentLines.Sum(x => x.GrossPay) - grossPayroll) > Tolerance ||
                    Math.Abs(currentLines.Sum(x => x.Paye) - paye) > Tolerance ||
                    Math.Abs(currentLines.Sum(x => x.NssaEmployee) - nssaEmployee) > Tolerance ||
                    Math.Abs(currentLines.Sum(x => x.NssaEmployer) - nssaEmployer) > Tolerance ||
                    Math.Abs(currentLines.Sum(x => x.AidsLevy) - aidsLevy) > Tolerance ||
                    Math.Abs(currentLines.Sum(x => x.Paye + x.NssaEmployee + x.NssaEmployer + x.AidsLevy) - totalLiability) > Tolerance)
                    return "The prepared filing totals do not match the posted payroll-run lines.";

                var ytdRuns = await _db.PayrollRuns.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.PeriodYear == year &&
                        x.PeriodMonth <= month && x.Currency == currency &&
                        x.Status == PayrollRunStatus.Posted)
                    .ToListAsync(ct);
                if (ytdRuns.Any(x => !x.JournalEntryId.HasValue))
                    return "The year-to-date filing totals do not match the posted payroll-run population.";
                var ytdLines = ytdRuns.SelectMany(x => x.Lines).ToList();
                if (Math.Abs(ytdLines.Sum(x => x.GrossPay) - ytdGrossPayroll) > Tolerance ||
                    Math.Abs(ytdLines.Sum(x => x.Paye) - ytdPaye) > Tolerance ||
                    Math.Abs(ytdLines.Sum(x => x.NssaEmployee) - ytdNssaEmployee) > Tolerance ||
                    Math.Abs(ytdLines.Sum(x => x.NssaEmployer) - ytdNssaEmployer) > Tolerance ||
                    Math.Abs(ytdLines.Sum(x => x.AidsLevy) - ytdAidsLevy) > Tolerance ||
                    Math.Abs(ytdLines.Sum(x => x.Paye + x.NssaEmployee + x.NssaEmployer + x.AidsLevy) - ytdTotalLiability) > Tolerance)
                    return "The prepared filing maps multiple payroll runs to one journal.";

                var payrollJournalIds = sourceRuns.Select(x => x.JournalEntryId!.Value).Distinct().ToList();
                if (payrollJournalIds.Count != sourceRuns.Count)
                    return "A payroll filing source journal is missing from the authenticated company.";
                var payrollJournals = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && payrollJournalIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);
                if (payrollJournals.Count != payrollJournalIds.Count)
                    return "A payroll source journal is not posted, balanced, or dated in the filing period.";
                var payrollReversals = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                        payrollJournalIds.Contains(x.ReversalOfId.Value))
                    .ToListAsync(ct);
                var filingPeriodEnd = new DateTime(year, month, DateTime.DaysInMonth(year, month));
                if (sourceRuns.Any(run =>
                {
                    var journal = payrollJournals[run.JournalEntryId!.Value];
                    var reversals = payrollReversals.Where(x => x.ReversalOfId == journal.Id).ToList();
                    var sourceStatusValid = journal.Status == JournalStatus.Posted && reversals.Count == 0 ||
                        journal.Status == JournalStatus.Reversed && reversals.Count == 1 &&
                        reversals[0].EntryDate.Date > filingPeriodEnd.Date &&
                        JournalReversesExactly(journal, reversals[0]);
                    return journal.Source != JournalSource.Payroll || !sourceStatusValid ||
                        journal.EntryDate.Year != year || journal.EntryDate.Month != month ||
                        !IsBalancedPostedSourceJournal(journal) ||
                        !PayrollJournalMatchesRun(run, journal);
                }))
                    return "A statutory agency submission or accepted acknowledgement is missing or invalid.";

                var related = events.Where(x => x.EntityId == filingId && x.Id != filing.Id).ToList();
                foreach (var agency in new[] { "ZIMRA", "NSSA" })
                {
                    var submissions = related.Where(x => x.Action == "PayrollStatutoryReturn.Submitted" &&
                        HasAgency(x.AfterValueJson, agency)).ToList();
                    var acknowledgements = related.Where(x =>
                        (x.Action == "PayrollStatutoryReturn.Acknowledged" || x.Action == "PayrollStatutoryReturn.Rejected") &&
                        HasAgency(x.AfterValueJson, agency)).ToList();
                    if (submissions.Count != 1 || acknowledgements.Count != 1 ||
                        !TryReadJson(submissions[0].AfterValueJson, out var submission) ||
                        !TryReadJson(acknowledgements[0].AfterValueJson, out var acknowledgement) ||
                        !TryReadDate(submission, "SubmittedAt", out var submittedAt) ||
                        !TryReadDate(acknowledgement, "AcknowledgedAt", out var acknowledgedAt) ||
                        !TryReadBool(acknowledgement, "Accepted", out var accepted) || !accepted ||
                        !HasNonBlankString(submission, "SubmissionReference") ||
                        !HasNonBlankString(submission, "EvidenceReference") ||
                        !HasNonBlankString(acknowledgement, "AcknowledgementReference") ||
                        !HasNonBlankString(acknowledgement, "EvidenceReference") ||
                        acknowledgedAt < submittedAt || submittedAt.Date > asOf.Date ||
                        acknowledgedAt.Date > asOf.Date)
                        return "A statutory payment event is invalid or out of sequence.";

                    var payments = related.Where(x => x.Action == "PayrollStatutoryReturn.PaymentConfirmed" &&
                        HasAgency(x.AfterValueJson, agency)).ToList();
                    decimal paid = 0m;
                    DateTime? previousPaidAt = null;
                    var paymentReferences = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var paymentEvent in payments)
                    {
                        if (!TryReadJson(paymentEvent.AfterValueJson, out var payment) ||
                            !TryReadDate(payment, "PaidAt", out var paidAt) ||
                            !TryReadDecimal(payment, "Amount", out var amount) || amount <= 0m ||
                            paidAt.Date < acknowledgedAt.Date || paidAt.Date > asOf.Date ||
                            (previousPaidAt.HasValue && paidAt.Date < previousPaidAt.Value.Date) ||
                            !TryReadString(payment, "PaymentReference", out var paymentReference) ||
                            string.IsNullOrWhiteSpace(paymentReference) ||
                            !paymentReferences.Add(paymentReference.Trim()) ||
                            !TryReadGuid(payment, "BankTransactionId", out var bankTransactionId) ||
                            !TryReadGuid(payment, "JournalEntryId", out var journalEntryId) ||
                            !TryReadGuid(payment, "StatementLineId", out var statementLineId) ||
                            !HasNonBlankString(payment, "EvidenceReference"))
                            return "A statutory payment is missing its bank/GL evidence, has duplicate references or is out of sequence.";

                        var paymentValidation = await PayrollStatutoryPaymentEvidenceValidator.ValidateAsync(
                            _db, companyId, filingId, payrollRunIds, currency, agency, amount,
                            paidAt, paymentReference, bankTransactionId, ct);
                        if (!paymentValidation.IsValid ||
                            paymentValidation.JournalEntryId != journalEntryId ||
                            paymentValidation.StatementLineId != statementLineId)
                            return paymentValidation.Error ??
                                "A statutory payment no longer matches its exact posted tax-liability journal and certified bank statement.";

                        previousPaidAt = paidAt;
                        paid += amount;
                    }

                    var liability = agency == "ZIMRA" ? paye + aidsLevy : nssaEmployee + nssaEmployer;
                    if (paid > liability)
                        return "The statutory filing evidence is invalid.";
                }
            }

            return null;
        }

        private static bool TryReadJson(string? json, out JsonElement root)
        {
            root = default;
            if (string.IsNullOrWhiteSpace(json)) return false;
            try
            {
                using var document = JsonDocument.Parse(json);
                root = document.RootElement.Clone();
                return root.ValueKind == JsonValueKind.Object;
            }
            catch (JsonException) { return false; }
        }

        private static bool TryReadGuid(JsonElement root, string name, out Guid value)
        {
            value = Guid.Empty;
            return root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String &&
                property.TryGetGuid(out value);
        }

        private static bool TryReadGuidArray(JsonElement root, string name, out List<Guid> values)
        {
            values = new List<Guid>();
            if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Array)
                return false;
            foreach (var item in property.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !item.TryGetGuid(out var value))
                    return false;
                values.Add(value);
            }
            return true;
        }

        private static bool TryReadInt(JsonElement root, string name, out int value)
        {
            value = 0;
            return root.TryGetProperty(name, out var property) && property.TryGetInt32(out value);
        }

        private static bool TryReadDecimal(JsonElement root, string name, out decimal value)
        {
            value = 0m;
            return root.TryGetProperty(name, out var property) && property.TryGetDecimal(out value);
        }

        private static bool TryReadDate(JsonElement root, string name, out DateTime value)
        {
            value = default;
            return root.TryGetProperty(name, out var property) && property.TryGetDateTime(out value);
        }

        private static bool TryReadBool(JsonElement root, string name, out bool value)
        {
            value = false;
            if (!root.TryGetProperty(name, out var property) ||
                (property.ValueKind != JsonValueKind.True && property.ValueKind != JsonValueKind.False))
                return false;
            value = property.GetBoolean();
            return true;
        }

        private static bool TryReadString(JsonElement root, string name, out string value)
        {
            value = string.Empty;
            if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
                return false;
            value = property.GetString() ?? string.Empty;
            return true;
        }

        private static bool HasNonBlankString(JsonElement root, string name) =>
            TryReadString(root, name, out var value) && !string.IsNullOrWhiteSpace(value);

        private static bool HasAgency(string? json, string agency) =>
            TryReadJson(json, out var root) && TryReadString(root, "Agency", out var value) &&
            string.Equals(value, agency, StringComparison.OrdinalIgnoreCase);

        public async Task<ReconciliationRun> RunAsync(Guid companyId, string area, DateTime asOf, Guid? userId, CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || _db.CurrentCompanyId != companyId)
                throw new UnauthorizedAccessException("Reconciliation requires an authenticated legal-company context matching the requested company.");
            asOf = asOf.Date;
            decimal sub, gl; string basis;
            var hasBlockingExceptions = false;
            switch (area)
            {
                case "AP":
                {
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var invoiceCandidates = await _db.ApInvoices.AsNoTracking()
                        .Where(invoice => invoice.CompanyId == companyId &&
                            invoice.Status != InvoiceStatus.Draft &&
                            (invoice.Status != InvoiceStatus.Cancelled || invoice.JournalEntryId.HasValue) &&
                            invoice.InvoiceDate < endExclusive)
                        .ToListAsync(ct);
                    var sourceJournalIds = invoiceCandidates.Where(invoice => invoice.JournalEntryId.HasValue)
                        .Select(invoice => invoice.JournalEntryId!.Value).Distinct().ToList();
                    var sourceJournals = sourceJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId && sourceJournalIds.Contains(journal.Id))
                            .ToListAsync(ct);
                    var sourceJournalsById = sourceJournals.ToDictionary(journal => journal.Id);
                    var sourceReversals = sourceJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId &&
                                journal.ReversalOfId.HasValue && sourceJournalIds.Contains(journal.ReversalOfId.Value) &&
                                journal.Status == JournalStatus.Posted)
                            .ToListAsync(ct);
                    var sourceReversalsByOriginal = sourceReversals.GroupBy(journal => journal.ReversalOfId!.Value)
                        .ToDictionary(group => group.Key, group => group.ToList());
                    var invoices = new List<ApInvoice>();
                    var invalidInvoiceSourceCount = 0;
                    foreach (var invoice in invoiceCandidates)
                    {
                        if (!invoice.JournalEntryId.HasValue ||
                            !sourceJournalsById.TryGetValue(invoice.JournalEntryId.Value, out var sourceJournal) ||
                            !InvoiceJournalMatches(sourceJournal, JournalSource.AP, invoice.InvoiceNo,
                                invoice.InvoiceDate, invoice.Currency, invoice.ExchangeRate, invoice.Total))
                        {
                            invalidInvoiceSourceCount++;
                            invoices.Add(invoice);
                            continue;
                        }
                        if (sourceJournal.Status == JournalStatus.Reversed)
                        {
                            if (!sourceReversalsByOriginal.TryGetValue(sourceJournal.Id, out var reversals) ||
                                reversals.Count != 1 || !JournalReversesExactly(sourceJournal, reversals[0]))
                            {
                                invalidInvoiceSourceCount++;
                                invoices.Add(invoice);
                            }
                            else if (reversals[0].EntryDate >= endExclusive)
                                invoices.Add(invoice);
                        }
                        else if (sourceJournal.Status == JournalStatus.Posted)
                        {
                            if (invoice.Status == InvoiceStatus.Cancelled ||
                                sourceReversalsByOriginal.ContainsKey(sourceJournal.Id))
                                invalidInvoiceSourceCount++;
                            invoices.Add(invoice);
                        }
                        else
                        {
                            invalidInvoiceSourceCount++;
                            invoices.Add(invoice);
                        }
                    }
                    var ids = invoices.Select(i => i.Id).ToList();
                    var functionalCurrency = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
                        .Where(company => company.Id == companyId && _db.CurrentCompanyId == companyId)
                        .Select(company => company.FunctionalCurrency ?? company.BaseCurrency)
                        .SingleOrDefaultAsync(ct)
                        ?? throw new InvalidOperationException("The authenticated company functional currency is not configured.");
                    var paymentCandidates = await _db.ApPayments.AsNoTracking().Include(payment => payment.Allocations)
                        .Where(payment => payment.CompanyId == companyId && payment.PaymentDate < endExclusive)
                        .ToListAsync(ct);
                    var paymentJournalIds = paymentCandidates.Where(payment => payment.JournalEntryId.HasValue)
                        .Select(payment => payment.JournalEntryId!.Value).Distinct().ToList();
                    var paymentJournals = paymentJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId && paymentJournalIds.Contains(journal.Id))
                            .ToListAsync(ct);
                    var paymentJournalsById = paymentJournals.ToDictionary(journal => journal.Id);
                    var paymentReversals = paymentJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId && journal.ReversalOfId.HasValue &&
                                paymentJournalIds.Contains(journal.ReversalOfId.Value) &&
                                journal.Status == JournalStatus.Posted)
                            .ToListAsync(ct);
                    var paymentReversalsByOriginal = paymentReversals
                        .GroupBy(journal => journal.ReversalOfId!.Value)
                        .ToDictionary(group => group.Key, group => group.ToList());
                    var paymentAllocationInvoiceIds = paymentCandidates.SelectMany(payment =>
                        payment.Allocations.Select(allocation => allocation.ApInvoiceId)).Distinct().ToList();
                    var paymentAllocationInvoices = paymentAllocationInvoiceIds.Count == 0
                        ? new Dictionary<Guid, ApInvoice>()
                        : await _db.ApInvoices.AsNoTracking()
                            .Where(invoice => invoice.CompanyId == companyId &&
                                paymentAllocationInvoiceIds.Contains(invoice.Id))
                            .ToDictionaryAsync(invoice => invoice.Id, ct);
                    var postedPaymentIds = new List<Guid>();
                    var invalidPaymentSourceCount = 0;
                    foreach (var payment in paymentCandidates)
                    {
                        if (!payment.JournalEntryId.HasValue ||
                            !paymentJournalsById.TryGetValue(payment.JournalEntryId.Value, out var paymentJournal) ||
                            !SettlementJournalMatches(paymentJournal, JournalSource.AP, payment.PaymentNo,
                                payment.PaymentDate, payment.Currency, functionalCurrency, payment.Amount) ||
                            payment.Allocations.Count == 0 ||
                            Math.Abs(payment.Allocations.Sum(allocation => allocation.AmountApplied) - payment.Amount) > Tolerance ||
                            payment.Allocations.Any(allocation => allocation.AmountApplied <= 0m) ||
                            !await ApSettlementAllocationsMatchAsync(companyId, payment, paymentJournal,
                                paymentAllocationInvoices, sourceJournalsById, functionalCurrency, ct))
                        {
                            invalidPaymentSourceCount++;
                            continue;
                        }

                        if (paymentJournal.Status == JournalStatus.Reversed)
                        {
                            if (!paymentReversalsByOriginal.TryGetValue(paymentJournal.Id, out var reversals) ||
                                reversals.Count != 1 || !JournalReversesExactly(paymentJournal, reversals[0]))
                            {
                                invalidPaymentSourceCount++;
                            }
                            else if (reversals[0].EntryDate >= endExclusive)
                                postedPaymentIds.Add(payment.Id);
                        }
                        else if (paymentJournal.Status == JournalStatus.Posted)
                        {
                            if (paymentReversalsByOriginal.ContainsKey(paymentJournal.Id))
                                invalidPaymentSourceCount++;
                            else
                                postedPaymentIds.Add(payment.Id);
                        }
                        else
                        {
                            invalidPaymentSourceCount++;
                        }
                    }
                    var allocs = await _db.ApPaymentAllocations
                        .Where(a => ids.Contains(a.ApInvoiceId) && postedPaymentIds.Contains(a.ApPaymentId))
                        .Select(a => new { a.ApInvoiceId, a.AmountApplied }).ToListAsync(ct);
                    var creditNotes = await _db.ApSupplierCreditNotes.AsNoTracking()
                        .Where(note => note.CompanyId == companyId && note.Status != ApSupplierCreditNoteStatus.Draft &&
                            note.CreditNoteDate < endExclusive)
                        .ToListAsync(ct);
                    var creditNoteJournalIds = creditNotes.Where(note => note.JournalEntryId.HasValue)
                        .Select(note => note.JournalEntryId!.Value).Distinct().ToList();
                    var creditNoteJournals = creditNoteJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId && creditNoteJournalIds.Contains(journal.Id))
                            .ToListAsync(ct);
                    var creditNoteJournalsById = creditNoteJournals.ToDictionary(journal => journal.Id);
                    var creditNoteReversals = creditNoteJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId && journal.ReversalOfId.HasValue &&
                                creditNoteJournalIds.Contains(journal.ReversalOfId.Value) &&
                                journal.Status == JournalStatus.Posted)
                            .ToListAsync(ct);
                    var creditNoteReversalsByOriginal = creditNoteReversals
                        .GroupBy(journal => journal.ReversalOfId!.Value)
                        .ToDictionary(group => group.Key, group => group.ToList());
                    var creditSourceInvoiceIds = creditNotes.Select(note => note.ApInvoiceId).Distinct().ToList();
                    var creditSourceInvoices = creditSourceInvoiceIds.Count == 0
                        ? new Dictionary<Guid, ApInvoice>()
                        : await _db.ApInvoices.AsNoTracking()
                            .Where(invoice => invoice.CompanyId == companyId && creditSourceInvoiceIds.Contains(invoice.Id))
                            .ToDictionaryAsync(invoice => invoice.Id, ct);
                    var creditNoteIds = creditNotes.Select(note => note.Id).ToList();
                    var creditApplications = creditNoteIds.Count == 0
                        ? new List<ApSupplierCreditApplication>()
                        : await _db.ApSupplierCreditApplications.AsNoTracking()
                            .Where(application => application.CompanyId == companyId &&
                                creditNoteIds.Contains(application.ApSupplierCreditNoteId))
                            .ToListAsync(ct);
                    var applicationInvoiceIds = creditApplications.Select(application => application.ApInvoiceId)
                        .Distinct().ToList();
                    var applicationInvoices = applicationInvoiceIds.Count == 0
                        ? new Dictionary<Guid, ApInvoice>()
                        : await _db.ApInvoices.AsNoTracking()
                            .Where(invoice => invoice.CompanyId == companyId && applicationInvoiceIds.Contains(invoice.Id))
                            .ToDictionaryAsync(invoice => invoice.Id, ct);
                    var applicationsByCreditNote = creditApplications.GroupBy(application => application.ApSupplierCreditNoteId)
                        .ToDictionary(group => group.Key, group => group.ToList());
                    var creditApplicationsAtAsOfByInvoice = creditApplications
                        .Where(application => application.ApplicationDate < endExclusive &&
                            (!application.ReversedAtUtc.HasValue || application.ReversedAtUtc.Value >= endExclusive))
                        .GroupBy(application => application.ApInvoiceId)
                        .ToDictionary(group => group.Key, group => group.Sum(application => application.AppliedAmount));
                    decimal unallocatedSupplierCredits = 0m;
                    var invalidCreditNoteSourceCount = 0;
                    try
                    {
                        await _ap.ValidateSupplierCreditApplicationEvidenceAsync(companyId, asOf, ct: ct);
                    }
                    catch (InvalidOperationException)
                    {
                        invalidCreditNoteSourceCount++;
                    }
                    foreach (var note in creditNotes)
                    {
                        var noteApplications = applicationsByCreditNote.GetValueOrDefault(note.Id) ??
                            new List<ApSupplierCreditApplication>();
                        var activeApplications = noteApplications.Where(application =>
                            !application.ReversedAtUtc.HasValue).Sum(application => application.AppliedAmount);
                        var applicationsAtAsOf = noteApplications.Where(application =>
                            application.ApplicationDate < endExclusive &&
                            (!application.ReversedAtUtc.HasValue || application.ReversedAtUtc.Value >= endExclusive))
                            .Sum(application => application.AppliedAmount);
                        var invalidApplicationEvidence = false;
                        foreach (var application in noteApplications)
                        {
                            if (application.AppliedAmount <= 0m ||
                                !applicationInvoices.TryGetValue(application.ApInvoiceId, out var targetInvoice) ||
                                targetInvoice.SupplierId != note.SupplierId ||
                                !string.Equals(targetInvoice.Currency, note.Currency, StringComparison.OrdinalIgnoreCase) ||
                                application.ApplicationDate.Date < note.CreditNoteDate.Date ||
                                application.ApplicationDate.Date < targetInvoice.InvoiceDate.Date ||
                                application.ReversedAtUtc.HasValue &&
                                    application.ReversedAtUtc.Value.Date < application.ApplicationDate.Date ||
                                application.ApplicationDate < endExclusive &&
                                    (!application.ReversedAtUtc.HasValue || application.ReversedAtUtc.Value >= endExclusive) &&
                                    !invoices.Any(invoice => invoice.Id == application.ApInvoiceId))
                            {
                                invalidApplicationEvidence = true;
                                break;
                            }
                        }
                        var currentCreditBalanceMatches = note.Status == ApSupplierCreditNoteStatus.Posted
                            ? Math.Abs(note.CreditBalance - (note.SupplierCreditAmount - activeApplications)) <= Tolerance
                            : note.Status == ApSupplierCreditNoteStatus.Reversed &&
                                note.CreditBalance == 0m && activeApplications <= Tolerance &&
                                (!note.ReversedAtUtc.HasValue || noteApplications.All(application =>
                                    !application.ReversedAtUtc.HasValue ||
                                    application.ReversedAtUtc.Value.Date <= note.ReversedAtUtc.Value.Date));
                        if (invalidApplicationEvidence || !currentCreditBalanceMatches ||
                            activeApplications > note.SupplierCreditAmount + Tolerance)
                        {
                            invalidCreditNoteSourceCount++;
                            continue;
                        }

                        if (!note.JournalEntryId.HasValue ||
                            !creditNoteJournalsById.TryGetValue(note.JournalEntryId.Value, out var creditJournal) ||
                            !creditSourceInvoices.TryGetValue(note.ApInvoiceId, out var sourceInvoice) ||
                            ((note.Status == ApSupplierCreditNoteStatus.Posted ||
                                note.Status == ApSupplierCreditNoteStatus.Reversed &&
                                note.ReversedAtUtc >= endExclusive) &&
                                !invoices.Any(invoice => invoice.Id == note.ApInvoiceId)) ||
                            sourceInvoice.SupplierId != note.SupplierId ||
                            !string.Equals(sourceInvoice.Currency, note.Currency, StringComparison.OrdinalIgnoreCase) ||
                            note.ExchangeRate <= 0m ||
                            note.SupplierCreditAmount <= 0m ||
                            note.SupplierCreditAmount > sourceInvoice.Total - sourceInvoice.WhtAmount ||
                            creditJournal.Source != JournalSource.AP ||
                            creditJournal.ReversalOfId.HasValue ||
                            creditJournal.Reference != note.CreditNoteNo ||
                            creditJournal.EntryDate.Date != note.CreditNoteDate.Date ||
                            !IsBalancedPostedSourceJournal(creditJournal) ||
                            Math.Abs(creditJournal.Lines.Sum(line => line.Debit) - note.Total) > Tolerance ||
                            Math.Abs(creditJournal.Lines.Sum(line => line.Credit) - note.Total) > Tolerance ||
                            creditJournal.Lines.Any(line =>
                                !string.Equals(line.Currency, note.Currency, StringComparison.OrdinalIgnoreCase) ||
                                Math.Abs(line.ExchangeRate - note.ExchangeRate) > 0.0000001m))
                        {
                            invalidCreditNoteSourceCount++;
                            continue;
                        }

                        var sourceInvoiceControlAccountId = sourceInvoice.JournalEntryId.HasValue &&
                            sourceJournalsById.TryGetValue(sourceInvoice.JournalEntryId.Value, out var sourceInvoiceJournal)
                                ? InvoiceControlAccountId(sourceInvoiceJournal, "AP: " + sourceInvoice.InvoiceNo, true)
                                : null;
                        var controlLines = creditJournal.Lines.Where(line =>
                            line.GlAccountId == note.ApControlAccountId).ToList();
                        if (sourceInvoiceControlAccountId != note.ApControlAccountId ||
                            controlLines.Count != 1 ||
                            Math.Abs(controlLines[0].Debit - note.SupplierCreditAmount) > Tolerance ||
                            controlLines[0].Credit != 0m)
                        {
                            invalidCreditNoteSourceCount++;
                            continue;
                        }

                        if (note.Status == ApSupplierCreditNoteStatus.Posted &&
                            creditJournal.Status == JournalStatus.Posted &&
                            !creditNoteReversalsByOriginal.ContainsKey(creditJournal.Id) &&
                            !note.ReversalJournalEntryId.HasValue && !note.ReversedAtUtc.HasValue)
                        {
                            unallocatedSupplierCredits += Math.Max(0m,
                                note.SupplierCreditAmount - applicationsAtAsOf) * note.ExchangeRate;
                            continue;
                        }

                        if (note.Status == ApSupplierCreditNoteStatus.Reversed &&
                            creditJournal.Status == JournalStatus.Reversed &&
                            creditNoteReversalsByOriginal.TryGetValue(creditJournal.Id, out var noteReversals) &&
                            noteReversals.Count == 1 &&
                            JournalReversesExactly(creditJournal, noteReversals[0]) &&
                            note.ReversalJournalEntryId == noteReversals[0].Id &&
                            note.ReversedAtUtc?.Date == noteReversals[0].EntryDate.Date)
                        {
                            if (noteReversals[0].EntryDate >= endExclusive)
                                unallocatedSupplierCredits += Math.Max(0m,
                                    note.SupplierCreditAmount - applicationsAtAsOf) * note.ExchangeRate;
                            continue;
                        }

                        invalidCreditNoteSourceCount++;
                    }

                    var accts = await ControlAccountsAsync(companyId, "ap", JournalSource.AP, true, GlAccountType.Liability, ct);
                    var invalidFxRevaluationCount = 0;
                    var invoiceCarryingTotal = 0m;
                    foreach (var invoice in invoices)
                    {
                        var paymentApplied = allocs.Where(allocation => allocation.ApInvoiceId == invoice.Id)
                            .Sum(allocation => allocation.AmountApplied);
                        var creditApplied = creditApplicationsAtAsOfByInvoice.GetValueOrDefault(invoice.Id);
                        var outstandingForeign = Math.Round(invoice.Total - invoice.WhtAmount -
                            paymentApplied - creditApplied, 6, MidpointRounding.AwayFromZero);
                        if (outstandingForeign < -Tolerance)
                        {
                            invalidCreditNoteSourceCount++;
                            continue;
                        }
                        if (outstandingForeign <= 0m) continue;

                        var originalCarrying = Math.Round(outstandingForeign * invoice.ExchangeRate,
                            6, MidpointRounding.AwayFromZero);
                        var sourceJournal = invoice.JournalEntryId.HasValue &&
                            sourceJournalsById.TryGetValue(invoice.JournalEntryId.Value, out var invoiceJournal)
                                ? invoiceJournal : null;
                        if (sourceJournal == null)
                        {
                            invoiceCarryingTotal += originalCarrying;
                            continue;
                        }
                        var controlAccountId = InvoiceControlAccountId(sourceJournal,
                            "AP: " + invoice.InvoiceNo, true);
                        if (!controlAccountId.HasValue || !accts.Contains(controlAccountId.Value))
                        {
                            invalidInvoiceSourceCount++;
                            invoiceCarryingTotal += originalCarrying;
                            continue;
                        }
                        try
                        {
                            invoiceCarryingTotal += await InvoiceCarryingAtAsync(companyId,
                                controlAccountId.Value, invoice.Id, false, invoice.Currency,
                                functionalCurrency, asOf, outstandingForeign, invoice.ExchangeRate, ct);
                        }
                        catch (InvalidOperationException)
                        {
                            invalidFxRevaluationCount++;
                            invoiceCarryingTotal += originalCarrying;
                        }
                    }

                    sub = invoiceCarryingTotal - unallocatedSupplierCredits;
                    gl = -await GlDebitBalanceAsync(companyId, accts, asOf, ct);
                    hasBlockingExceptions = accts.Count == 0 || invalidInvoiceSourceCount > 0 ||
                        invalidPaymentSourceCount > 0 || invalidCreditNoteSourceCount > 0 ||
                        invalidFxRevaluationCount > 0;
                    basis = accts.Count == 0 ? "No active AP control account is configured or supported by posted AP journals; reconciliation is blocked."
                        : $"AP control account(s): {string.Join(",", accts.Select(a => a.ToString("N")[..8]))}. Invoice source-journal exceptions: {invalidInvoiceSourceCount}; payment source-journal exceptions: {invalidPaymentSourceCount}; supplier-credit source-journal exceptions: {invalidCreditNoteSourceCount}; FX revaluation evidence exceptions: {invalidFxRevaluationCount}.";
                    break;
                }
                case "AR":
                {
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var invoiceCandidates = await _db.ArInvoices.AsNoTracking()
                        .Where(invoice => invoice.CompanyId == companyId &&
                            invoice.Status != InvoiceStatus.Draft &&
                            (invoice.Status != InvoiceStatus.Cancelled || invoice.JournalEntryId.HasValue) &&
                            invoice.InvoiceDate < endExclusive)
                        .ToListAsync(ct);
                    var sourceJournalIds = invoiceCandidates.Where(invoice => invoice.JournalEntryId.HasValue)
                        .Select(invoice => invoice.JournalEntryId!.Value).Distinct().ToList();
                    var sourceJournals = sourceJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId && sourceJournalIds.Contains(journal.Id))
                            .ToListAsync(ct);
                    var sourceJournalsById = sourceJournals.ToDictionary(journal => journal.Id);
                    var sourceReversals = sourceJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId &&
                                journal.ReversalOfId.HasValue && sourceJournalIds.Contains(journal.ReversalOfId.Value) &&
                                journal.Status == JournalStatus.Posted)
                            .ToListAsync(ct);
                    var sourceReversalsByOriginal = sourceReversals.GroupBy(journal => journal.ReversalOfId!.Value)
                        .ToDictionary(group => group.Key, group => group.ToList());
                    var invoices = new List<ArInvoice>();
                    var invalidInvoiceSourceCount = 0;
                    foreach (var invoice in invoiceCandidates)
                    {
                        if (!invoice.JournalEntryId.HasValue ||
                            !sourceJournalsById.TryGetValue(invoice.JournalEntryId.Value, out var sourceJournal) ||
                            !InvoiceJournalMatches(sourceJournal, JournalSource.AR, invoice.InvoiceNo,
                                invoice.InvoiceDate, invoice.Currency, invoice.ExchangeRate, invoice.Total))
                        {
                            invalidInvoiceSourceCount++;
                            invoices.Add(invoice);
                            continue;
                        }
                        if (sourceJournal.Status == JournalStatus.Reversed)
                        {
                            if (!sourceReversalsByOriginal.TryGetValue(sourceJournal.Id, out var reversals) ||
                                reversals.Count != 1 || !JournalReversesExactly(sourceJournal, reversals[0]))
                            {
                                invalidInvoiceSourceCount++;
                                invoices.Add(invoice);
                            }
                            else if (reversals[0].EntryDate >= endExclusive)
                                invoices.Add(invoice);
                        }
                        else if (sourceJournal.Status == JournalStatus.Posted)
                        {
                            if (invoice.Status == InvoiceStatus.Cancelled ||
                                sourceReversalsByOriginal.ContainsKey(sourceJournal.Id))
                                invalidInvoiceSourceCount++;
                            invoices.Add(invoice);
                        }
                        else
                        {
                            invalidInvoiceSourceCount++;
                            invoices.Add(invoice);
                        }
                    }
                    var ids = invoices.Select(i => i.Id).ToList();
                    var functionalCurrency = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
                        .Where(company => company.Id == companyId && _db.CurrentCompanyId == companyId)
                        .Select(company => company.FunctionalCurrency ?? company.BaseCurrency)
                        .SingleOrDefaultAsync(ct)
                        ?? throw new InvalidOperationException("The authenticated company functional currency is not configured.");
                    var receiptCandidates = await _db.ArReceipts.AsNoTracking().Include(receipt => receipt.Allocations)
                        .Where(receipt => receipt.CompanyId == companyId && receipt.ReceiptDate < endExclusive)
                        .ToListAsync(ct);
                    var receiptJournalIds = receiptCandidates.Where(receipt => receipt.JournalEntryId.HasValue)
                        .Select(receipt => receipt.JournalEntryId!.Value).Distinct().ToList();
                    var receiptJournals = receiptJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId && receiptJournalIds.Contains(journal.Id))
                            .ToListAsync(ct);
                    var receiptJournalsById = receiptJournals.ToDictionary(journal => journal.Id);
                    var receiptReversals = receiptJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId && journal.ReversalOfId.HasValue &&
                                receiptJournalIds.Contains(journal.ReversalOfId.Value) &&
                                journal.Status == JournalStatus.Posted)
                            .ToListAsync(ct);
                    var receiptReversalsByOriginal = receiptReversals
                        .GroupBy(journal => journal.ReversalOfId!.Value)
                        .ToDictionary(group => group.Key, group => group.ToList());
                    var receiptAllocationInvoiceIds = receiptCandidates.SelectMany(receipt =>
                        receipt.Allocations.Select(allocation => allocation.ArInvoiceId)).Distinct().ToList();
                    var receiptAllocationInvoices = receiptAllocationInvoiceIds.Count == 0
                        ? new Dictionary<Guid, ArInvoice>()
                        : await _db.ArInvoices.AsNoTracking()
                            .Where(invoice => invoice.CompanyId == companyId &&
                                receiptAllocationInvoiceIds.Contains(invoice.Id))
                            .ToDictionaryAsync(invoice => invoice.Id, ct);
                    var postedReceiptIds = new List<Guid>();
                    var invalidReceiptSourceCount = 0;
                    foreach (var receipt in receiptCandidates)
                    {
                        if (!receipt.JournalEntryId.HasValue ||
                            !receiptJournalsById.TryGetValue(receipt.JournalEntryId.Value, out var receiptJournal) ||
                            !SettlementJournalMatches(receiptJournal, JournalSource.AR, receipt.ReceiptNo,
                                receipt.ReceiptDate, receipt.Currency, functionalCurrency, receipt.Amount) ||
                            receipt.Allocations.Count == 0 ||
                            Math.Abs(receipt.Allocations.Sum(allocation => allocation.AmountApplied) - receipt.Amount) > Tolerance ||
                            receipt.Allocations.Any(allocation => allocation.AmountApplied <= 0m) ||
                            !ArSettlementAllocationsMatch(receipt, receiptJournal,
                                receiptAllocationInvoices, sourceJournalsById))
                        {
                            invalidReceiptSourceCount++;
                            continue;
                        }

                        if (receiptJournal.Status == JournalStatus.Reversed)
                        {
                            if (!receiptReversalsByOriginal.TryGetValue(receiptJournal.Id, out var reversals) ||
                                reversals.Count != 1 || !JournalReversesExactly(receiptJournal, reversals[0]))
                            {
                                invalidReceiptSourceCount++;
                            }
                            else if (reversals[0].EntryDate >= endExclusive)
                                postedReceiptIds.Add(receipt.Id);
                        }
                        else if (receiptJournal.Status == JournalStatus.Posted)
                        {
                            if (receiptReversalsByOriginal.ContainsKey(receiptJournal.Id))
                                invalidReceiptSourceCount++;
                            else
                                postedReceiptIds.Add(receipt.Id);
                        }
                        else
                        {
                            invalidReceiptSourceCount++;
                        }
                    }
                    var allocs = await _db.ArReceiptAllocations
                        .Where(a => ids.Contains(a.ArInvoiceId) && postedReceiptIds.Contains(a.ArReceiptId))
                        .Select(a => new { a.ArInvoiceId, a.AmountApplied }).ToListAsync(ct);
                    var creditNoteCandidates = await _db.ArCreditNotes.AsNoTracking()
                        .Where(note => note.CompanyId == companyId && note.Status == "Posted" &&
                            note.CreatedAt < endExclusive)
                        .ToListAsync(ct);
                    var creditNoteJournalIds = creditNoteCandidates.Where(note => note.JournalEntryId.HasValue)
                        .Select(note => note.JournalEntryId!.Value).Distinct().ToList();
                    var creditNoteJournals = creditNoteJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId && creditNoteJournalIds.Contains(journal.Id))
                            .ToListAsync(ct);
                    var creditNoteJournalsById = creditNoteJournals.ToDictionary(journal => journal.Id);
                    var creditNoteReversals = creditNoteJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
                            .Where(journal => journal.CompanyId == companyId && journal.ReversalOfId.HasValue &&
                                creditNoteJournalIds.Contains(journal.ReversalOfId.Value) &&
                                journal.Status == JournalStatus.Posted)
                            .ToListAsync(ct);
                    var creditNoteReversalsByOriginal = creditNoteReversals
                        .GroupBy(journal => journal.ReversalOfId!.Value)
                        .ToDictionary(group => group.Key, group => group.ToList());
                    var creditSourceInvoiceIds = creditNoteCandidates.Select(note => note.ArInvoiceId).Distinct().ToList();
                    var creditSourceInvoices = creditSourceInvoiceIds.Count == 0
                        ? new Dictionary<Guid, ArInvoice>()
                        : await _db.ArInvoices.AsNoTracking()
                            .Where(invoice => invoice.CompanyId == companyId && creditSourceInvoiceIds.Contains(invoice.Id))
                            .ToDictionaryAsync(invoice => invoice.Id, ct);
                    var activeArCreditsByInvoice = new Dictionary<Guid, decimal>();
                    var invalidCreditNoteSourceCount = 0;
                    foreach (var note in creditNoteCandidates)
                    {
                        if (!note.JournalEntryId.HasValue ||
                            !creditNoteJournalsById.TryGetValue(note.JournalEntryId.Value, out var creditJournal) ||
                            !creditSourceInvoices.TryGetValue(note.ArInvoiceId, out var sourceInvoice) ||
                            sourceInvoice.CustomerId != note.CustomerId ||
                            note.Amount <= 0m || note.Amount > sourceInvoice.Total ||
                            !note.ArControlAccountId.HasValue ||
                            creditJournal.Source != JournalSource.AR ||
                            creditJournal.ReversalOfId.HasValue ||
                            creditJournal.Reference != note.CreditNoteNo ||
                            !IsBalancedPostedSourceJournal(creditJournal) ||
                            Math.Abs(creditJournal.Lines.Sum(line => line.Debit) - note.Amount) > Tolerance ||
                            Math.Abs(creditJournal.Lines.Sum(line => line.Credit) - note.Amount) > Tolerance ||
                            creditJournal.Lines.Any(line =>
                                !string.Equals(line.Currency, sourceInvoice.Currency, StringComparison.OrdinalIgnoreCase) ||
                                Math.Abs(line.ExchangeRate - sourceInvoice.ExchangeRate) > 0.0000001m))
                        {
                            invalidCreditNoteSourceCount++;
                            continue;
                        }

                        var sourceInvoiceControlAccountId = sourceInvoice.JournalEntryId.HasValue &&
                            sourceJournalsById.TryGetValue(sourceInvoice.JournalEntryId.Value, out var sourceInvoiceJournal)
                                ? InvoiceControlAccountId(sourceInvoiceJournal, "AR: " + sourceInvoice.InvoiceNo, false)
                                : null;
                        var controlLines = creditJournal.Lines.Where(line =>
                            line.GlAccountId == note.ArControlAccountId.Value).ToList();
                        if (sourceInvoiceControlAccountId != note.ArControlAccountId ||
                            controlLines.Count != 1 || controlLines[0].Debit != 0m ||
                            Math.Abs(controlLines[0].Credit - note.Amount) > Tolerance)
                        {
                            invalidCreditNoteSourceCount++;
                            continue;
                        }

                        if (creditJournal.Status == JournalStatus.Posted)
                        {
                            if (creditNoteReversalsByOriginal.ContainsKey(creditJournal.Id))
                            {
                                invalidCreditNoteSourceCount++;
                                continue;
                            }
                            if (creditJournal.EntryDate < endExclusive)
                            {
                                if (!invoices.Any(invoice => invoice.Id == note.ArInvoiceId))
                                    invalidCreditNoteSourceCount++;
                                else
                                    activeArCreditsByInvoice[note.ArInvoiceId] =
                                        activeArCreditsByInvoice.GetValueOrDefault(note.ArInvoiceId) + note.Amount;
                            }
                            continue;
                        }

                        if (creditJournal.Status == JournalStatus.Reversed)
                        {
                            if (!creditNoteReversalsByOriginal.TryGetValue(creditJournal.Id, out var reversals) ||
                                reversals.Count != 1 || !JournalReversesExactly(creditJournal, reversals[0]))
                            {
                                invalidCreditNoteSourceCount++;
                                continue;
                            }
                            if (reversals[0].EntryDate >= endExclusive)
                            {
                                if (!invoices.Any(invoice => invoice.Id == note.ArInvoiceId))
                                    invalidCreditNoteSourceCount++;
                                else
                                    activeArCreditsByInvoice[note.ArInvoiceId] =
                                        activeArCreditsByInvoice.GetValueOrDefault(note.ArInvoiceId) + note.Amount;
                            }
                            continue;
                        }

                        invalidCreditNoteSourceCount++;
                    }

                    var accts = await ControlAccountsAsync(companyId, "ar", JournalSource.AR, false, GlAccountType.Asset, ct);
                    var invalidFxRevaluationCount = 0;
                    var invoiceCarryingTotal = 0m;
                    foreach (var invoice in invoices)
                    {
                        var receiptApplied = allocs.Where(allocation => allocation.ArInvoiceId == invoice.Id)
                            .Sum(allocation => allocation.AmountApplied);
                        var creditApplied = activeArCreditsByInvoice.GetValueOrDefault(invoice.Id);
                        var outstandingForeign = Math.Round(invoice.Total - receiptApplied - creditApplied,
                            6, MidpointRounding.AwayFromZero);
                        if (outstandingForeign < -Tolerance)
                        {
                            invalidCreditNoteSourceCount++;
                            continue;
                        }
                        if (outstandingForeign <= 0m) continue;

                        var originalCarrying = Math.Round(outstandingForeign * invoice.ExchangeRate,
                            6, MidpointRounding.AwayFromZero);
                        var sourceJournal = invoice.JournalEntryId.HasValue &&
                            sourceJournalsById.TryGetValue(invoice.JournalEntryId.Value, out var invoiceJournal)
                                ? invoiceJournal : null;
                        if (sourceJournal == null)
                        {
                            invoiceCarryingTotal += originalCarrying;
                            continue;
                        }
                        var controlAccountId = InvoiceControlAccountId(sourceJournal,
                            "AR: " + invoice.InvoiceNo, false);
                        if (!controlAccountId.HasValue || !accts.Contains(controlAccountId.Value))
                        {
                            invalidInvoiceSourceCount++;
                            invoiceCarryingTotal += originalCarrying;
                            continue;
                        }
                        try
                        {
                            invoiceCarryingTotal += await InvoiceCarryingAtAsync(companyId,
                                controlAccountId.Value, invoice.Id, true, invoice.Currency,
                                functionalCurrency, asOf, outstandingForeign, invoice.ExchangeRate, ct);
                        }
                        catch (InvalidOperationException)
                        {
                            invalidFxRevaluationCount++;
                            invoiceCarryingTotal += originalCarrying;
                        }
                    }

                    sub = invoiceCarryingTotal;
                    gl = await GlDebitBalanceAsync(companyId, accts, asOf, ct);
                    hasBlockingExceptions = accts.Count == 0 || invalidInvoiceSourceCount > 0 ||
                        invalidReceiptSourceCount > 0 || invalidCreditNoteSourceCount > 0 ||
                        invalidFxRevaluationCount > 0;
                    basis = accts.Count == 0 ? "No active AR control account is configured or supported by posted AR journals; reconciliation is blocked."
                        : $"AR control account(s): {string.Join(",", accts.Select(a => a.ToString("N")[..8]))}. Invoice source-journal exceptions: {invalidInvoiceSourceCount}; receipt source-journal exceptions: {invalidReceiptSourceCount}; credit-note source-journal exceptions: {invalidCreditNoteSourceCount}; FX revaluation evidence exceptions: {invalidFxRevaluationCount}.";
                    break;
                }
                case "Inventory":
                {
                    var items = await _db.InventoryItems.Where(i => i.CompanyId == companyId).ToListAsync(ct);
                    var itemIds = items.Select(x => x.Id).ToArray();
                    var fifoItemIds = items.Where(i => i.ValuationMethod == ValuationMethod.FIFO).Select(i => i.Id).ToList();
                    var fifoLayers = fifoItemIds.Count == 0
                        ? new List<InventoryCostLayer>()
                        : await _db.InventoryCostLayers
                            .Where(l => l.CompanyId == companyId && fifoItemIds.Contains(l.InventoryItemId))
                            .ToListAsync(ct);
                    var fifoValue = fifoLayers.Sum(l => l.RemainingQuantity * l.UnitCost);
                    var avcoValue = items.Where(i => i.ValuationMethod == ValuationMethod.AVCO)
                        .Sum(i => i.QuantityOnHand * i.AverageCost);
                    sub = fifoValue + avcoValue;

                    var fifoLayerQuantities = fifoLayers.GroupBy(l => l.InventoryItemId)
                        .ToDictionary(g => g.Key, g => g.Sum(x => x.RemainingQuantity));
                    var valuationExceptionCount = items.Count(item =>
                        item.QuantityOnHand < 0m ||
                        (item.ValuationMethod == ValuationMethod.FIFO
                            ? Math.Abs(fifoLayerQuantities.GetValueOrDefault(item.Id) - item.QuantityOnHand) > 0.0001m
                            : item.QuantityOnHand > 0m && item.AverageCost <= 0m));

                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var historicalInventoryAsOf = asOf.Date < DateTime.UtcNow.Date;
                    var currentMovementByItemRows = await _db.InventoryMovements
                        .Where(x => x.CompanyId == companyId)
                        .GroupBy(x => x.InventoryItemId)
                        .Select(x => new { InventoryItemId = x.Key, Quantity = x.Sum(y => y.Quantity) })
                        .ToListAsync(ct);
                    var currentMovementByLocationRows = await _db.InventoryMovements
                        .Where(x => x.CompanyId == companyId)
                        .GroupBy(x => new { x.InventoryItemId, x.WarehouseId })
                        .Select(x => new { x.Key.InventoryItemId, x.Key.WarehouseId, Quantity = x.Sum(y => y.Quantity) })
                        .ToListAsync(ct);
                    var movementRows = await _db.InventoryMovements.Where(x =>
                        x.CompanyId == companyId && x.MovementDate < endExclusive)
                        .Select(x => new { x.Id, x.InventoryItemId, x.WarehouseId, x.MovementDate,
                            x.MovementType, x.Quantity, x.UnitCost, x.Reference, x.JournalEntryId })
                        .ToListAsync(ct);
                    var lotBalances = await _db.InventoryLotBalances.Where(x => x.CompanyId == companyId)
                        .Select(x => new { x.InventoryItemId, x.WarehouseId, x.LotNumber, x.SerialNumber,
                            x.ExpiryDate, x.QuantityOnHand, x.IsQuarantined }).ToListAsync(ct);
                    var movementByItem = currentMovementByItemRows
                        .ToDictionary(x => x.InventoryItemId, x => x.Quantity);
                    var movementByLocation = currentMovementByLocationRows
                        .ToDictionary(x => (x.InventoryItemId, x.WarehouseId), x => x.Quantity);
                    var lotByLocation = lotBalances.GroupBy(x => (x.InventoryItemId, x.WarehouseId))
                        .ToDictionary(x => x.Key, x => x.Sum(y => y.QuantityOnHand));
                    var fifoByLocation = fifoLayers.GroupBy(x => (x.InventoryItemId, x.WarehouseId))
                        .ToDictionary(x => x.Key, x => x.Sum(y => y.RemainingQuantity));
                    var trackedItemIds = items.Where(x => x.RequiresLotTracking || x.RequiresSerialTracking ||
                        x.RequiresExpiryTracking || lotBalances.Any(l => l.InventoryItemId == x.Id))
                        .Select(x => x.Id).ToHashSet();
                    var fifoTrackedItemIds = items.Where(x => x.ValuationMethod == ValuationMethod.FIFO)
                        .Select(x => x.Id).ToHashSet();
                    const decimal quantityTolerance = 0.0001m;
                    var movementExceptionCount = items.Count(item =>
                        Math.Abs(item.QuantityOnHand - movementByItem.GetValueOrDefault(item.Id)) > quantityTolerance);
                    var lotLocationExceptionCount = movementByLocation.Keys.Concat(lotByLocation.Keys)
                        .Where(key => trackedItemIds.Contains(key.InventoryItemId)).Distinct()
                        .Count(key => Math.Abs(movementByLocation.GetValueOrDefault(key) -
                            lotByLocation.GetValueOrDefault(key)) > quantityTolerance);
                    var fifoLocationExceptionCount = movementByLocation.Keys.Concat(fifoByLocation.Keys)
                        .Where(key => fifoTrackedItemIds.Contains(key.InventoryItemId)).Distinct()
                        .Count(key => Math.Abs(movementByLocation.GetValueOrDefault(key) -
                            fifoByLocation.GetValueOrDefault(key)) > quantityTolerance);
                    var itemById = items.ToDictionary(x => x.Id);
                    var traceabilityExceptionCount = lotBalances.Count(balance =>
                    {
                        if (balance.QuantityOnHand < -quantityTolerance) return true;
                        if (balance.QuantityOnHand <= quantityTolerance ||
                            !itemById.TryGetValue(balance.InventoryItemId, out var item)) return false;
                        if (item.RequiresLotTracking && string.IsNullOrWhiteSpace(balance.LotNumber)) return true;
                        if (item.RequiresSerialTracking && (string.IsNullOrWhiteSpace(balance.SerialNumber) ||
                            Math.Abs(balance.QuantityOnHand - 1m) > quantityTolerance)) return true;
                        return item.RequiresExpiryTracking &&
                            (!balance.ExpiryDate.HasValue || balance.ExpiryDate.Value.Date < asOf.Date) &&
                            !balance.IsQuarantined;
                    });
                    var inventoryControlExceptionCount = movementExceptionCount + lotLocationExceptionCount +
                        fifoLocationExceptionCount + traceabilityExceptionCount;
                    var historicalInventoryEvidenceExists = movementRows.Count > 0 ||
                        items.Any(item => item.CreatedAt < endExclusive);
                    if (historicalInventoryAsOf && !historicalInventoryEvidenceExists)
                    {
                        sub = 0m;
                        hasBlockingExceptions = false;
                        basis = $"No inventory items or dated movements existed on or before {asOf:yyyy-MM-dd}; historical inventory quantity and value are zero. Future current-register, cost-layer and lot balances are excluded. Mapped GL control accounts are still checked.";
                    }
                    else
                    {
                        hasBlockingExceptions = valuationExceptionCount > 0 || inventoryControlExceptionCount > 0;
                        basis = $"FIFO remaining cost layers plus AVCO moving-average valuation; valuation exceptions: {valuationExceptionCount}; movement-ledger exceptions: {movementExceptionCount}; warehouse/lot balance exceptions: {lotLocationExceptionCount}; FIFO location exceptions: {fifoLocationExceptionCount}; traceability/quarantine exceptions: {traceabilityExceptionCount}.";
                        if (historicalInventoryAsOf)
                        {
                            var nrvAssessments = itemIds.Length == 0
                                ? new List<InventoryNrvAssessment>()
                                : await _db.InventoryNrvAssessments.AsNoTracking()
                                    .Where(x => x.CompanyId == companyId && itemIds.Contains(x.InventoryItemId) &&
                                        x.AssessmentDate < endExclusive && x.Status == "Posted")
                                    .OrderBy(x => x.AssessmentDate).ThenBy(x => x.Id).ToListAsync(ct);
                            var nrvJournalIds = nrvAssessments.Where(x => x.JournalEntryId.HasValue)
                                .Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
                            var nrvJournals = nrvJournalIds.Length == 0
                                ? new List<JournalEntry>()
                                : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                                    .Where(x => x.CompanyId == companyId &&
                                        (nrvJournalIds.Contains(x.Id) ||
                                         (x.ReversalOfId.HasValue && nrvJournalIds.Contains(x.ReversalOfId.Value))))
                                    .ToListAsync(ct);
                            var nrvJournalById = nrvJournals.ToDictionary(x => x.Id);
                            var nrvReversalsByOriginal = nrvJournals.Where(x => x.ReversalOfId.HasValue)
                                .GroupBy(x => x.ReversalOfId!.Value)
                                .ToDictionary(x => x.Key, x => x.ToList());
                            var nrvSourceExceptionCount = 0;
                            var nrvMovementExceptionCount = 0;
                            var activeNrvAssessmentIds = new HashSet<Guid>();
                            foreach (var assessment in nrvAssessments.Where(x => x.WriteDownAmount > 0m))
                            {
                                if (!assessment.JournalEntryId.HasValue ||
                                    !nrvJournalById.TryGetValue(assessment.JournalEntryId.Value, out var journal))
                                {
                                    nrvSourceExceptionCount++;
                                }
                                else
                                {
                                    var item = itemById.GetValueOrDefault(assessment.InventoryItemId);
                                    var expenseLines = journal.Lines.Where(x =>
                                        x.GlAccountId == assessment.WriteDownExpenseAccountId &&
                                        x.BaseDebit == assessment.WriteDownAmount && x.BaseCredit == 0m).ToList();
                                    var inventoryLines = item == null ? new List<JournalLine>() : journal.Lines.Where(x =>
                                        x.GlAccountId == item.AssetAccountId && x.BaseDebit == 0m &&
                                        x.BaseCredit == assessment.WriteDownAmount).ToList();
                                    var exactJournal = journal.CompanyId == companyId &&
                                        !journal.ReversalOfId.HasValue &&
                                        journal.Source == JournalSource.Inventory &&
                                        journal.Reference == $"INV-{assessment.Kind}-{assessment.Id.ToString("N")[..8]}" &&
                                        journal.EntryDate.Date == assessment.AssessmentDate.Date &&
                                        journal.Status is JournalStatus.Posted or JournalStatus.Reversed &&
                                        journal.Lines.Count == 2 && expenseLines.Count == 1 &&
                                        inventoryLines.Count == 1 &&
                                        journal.Lines.Sum(x => x.BaseDebit) == journal.Lines.Sum(x => x.BaseCredit);
                                    if (!exactJournal) nrvSourceExceptionCount++;

                                    var reversals = nrvReversalsByOriginal.GetValueOrDefault(journal.Id) ??
                                        new List<JournalEntry>();
                                    var reversalEvidenceValid = journal.Status switch
                                    {
                                        JournalStatus.Posted => reversals.Count == 0,
                                        JournalStatus.Reversed => reversals.Count == 1 &&
                                            JournalReversesExactly(journal, reversals[0]),
                                        _ => false
                                    };
                                    if (!reversalEvidenceValid)
                                    {
                                        nrvSourceExceptionCount++;
                                    }
                                    else
                                    {
                                        var reversedByAsOf = journal.Status == JournalStatus.Reversed &&
                                            reversals[0].EntryDate < endExclusive;
                                        // A write-off also changes inventory quantity. Its journal reversal
                                        // has no paired stock movement, so do not certify a pre-as-of
                                        // write-off reversal until a dated inventory restoration exists.
                                        if (reversedByAsOf && assessment.Kind == "WriteOff")
                                            nrvSourceExceptionCount++;
                                        else if (!reversedByAsOf && assessment.Kind != "WriteOff")
                                            activeNrvAssessmentIds.Add(assessment.Id);
                                    }
                                }

                                var expectedQuantity = assessment.Kind == "WriteOff" ? -assessment.Quantity : 0m;
                                var matchingMovement = movementRows.Any(x =>
                                    x.MovementType == MovementType.Adjustment &&
                                    x.JournalEntryId == assessment.JournalEntryId &&
                                    x.Reference == assessment.Kind &&
                                    Math.Abs(x.Quantity - expectedQuantity) <= quantityTolerance);
                                if (!matchingMovement) nrvMovementExceptionCount++;
                            }

                            var unmatchedZeroQuantityAdjustments = movementRows.Count(x =>
                                x.MovementType == MovementType.Adjustment &&
                                Math.Abs(x.Quantity) <= quantityTolerance &&
                                !nrvAssessments.Any(a => a.JournalEntryId == x.JournalEntryId &&
                                    a.Kind == x.Reference && a.WriteDownAmount > 0m));
                            var historicalQuantityByItem = movementRows.GroupBy(x => x.InventoryItemId)
                                .ToDictionary(x => x.Key, x => x.Sum(y => y.Quantity));
                            var negativeHistoricalQuantityCount = historicalQuantityByItem.Count(x =>
                                x.Value < -quantityTolerance);
                            var invalidHistoricalMovementCount = movementRows.Count(x => x.UnitCost < 0m) +
                                unmatchedZeroQuantityAdjustments + nrvSourceExceptionCount + nrvMovementExceptionCount;
                            var trackedHistoricalItemCount = trackedItemIds.Count(id =>
                                movementRows.Any(x => x.InventoryItemId == id));
                            var unlinkedCurrentQuantityCount = items.Count(item =>
                                Math.Abs(item.QuantityOnHand) > quantityTolerance &&
                                !movementByItem.ContainsKey(item.Id));
                            var nrvWriteDowns = nrvAssessments
                                .Where(x => x.Kind != "WriteOff" && activeNrvAssessmentIds.Contains(x.Id))
                                .Sum(x => x.WriteDownAmount);
                            var historicalMovementValue = movementRows.Sum(x => x.Quantity * x.UnitCost) -
                                nrvWriteDowns;
                            sub = historicalMovementValue;
                            hasBlockingExceptions = hasBlockingExceptions ||
                                invalidHistoricalMovementCount > 0 || negativeHistoricalQuantityCount > 0 ||
                                trackedHistoricalItemCount > 0 || unlinkedCurrentQuantityCount > 0 ||
                                historicalMovementValue < -Tolerance;
                            basis = $"Historical inventory carrying value reconstructed from dated signed movements at their recorded issue/receipt costs, less posted NRV and obsolescence write-downs; as-of movements: {movementRows.Count}; NRV write-downs: {nrvWriteDowns:0.00}; historical value: {historicalMovementValue:0.00}; valuation exceptions: {valuationExceptionCount}; current movement exceptions: {movementExceptionCount}; historical invalid/unlinked movement exceptions: {invalidHistoricalMovementCount}; negative historical item quantities: {negativeHistoricalQuantityCount}; traceable items requiring lot/serial/expiry history: {trackedHistoricalItemCount}.";
                            if (trackedHistoricalItemCount > 0)
                                basis += " Historical lot/serial/expiry balances cannot be certified from mutable current lot balances; traceable inventory remains blocked until dated lot/serial issue history is available.";
                            if (unlinkedCurrentQuantityCount > 0)
                                basis += " One or more current stock balances have no movement-ledger source.";
                            if (nrvSourceExceptionCount > 0 || nrvMovementExceptionCount > 0 ||
                                unmatchedZeroQuantityAdjustments > 0)
                                basis += " NRV/obsolescence value adjustments do not have exact dated assessment, movement and journal evidence.";
                        }
                        if (valuationExceptionCount > 0 || inventoryControlExceptionCount > 0)
                            basis += " The reconciliation is blocked until valuation, movement, warehouse, FIFO and traceability exceptions are resolved.";
                    }

                    gl = await GlDebitBalanceAsync(companyId, items.Select(i => i.AssetAccountId).Distinct().ToList(), asOf, ct);
                    break;
                }
                case "FixedAssets":
                {
                    var allAssets = await _db.FixedAssets.Include(asset => asset.Category)
                        .Where(asset => asset.CompanyId == companyId).ToListAsync(ct);
                    var activeAssets = allAssets.Where(asset => asset.Status == AssetStatus.Active).ToList();
                    var categories = await _db.AssetCategories.AsNoTracking()
                        .Where(category => category.CompanyId == companyId).ToListAsync(ct);
                    var cost = categories.Select(category => category.AssetAccountId).Distinct().ToList();
                    var depreciation = categories.Select(category => category.AccumulatedDepreciationAccountId)
                        .Distinct().ToList();
                    var categoryAccountIds = cost.Concat(depreciation).Distinct().ToList();
                    var categoryAccounts = await _db.GlAccounts.AsNoTracking()
                        .Where(account => account.CompanyId == companyId && categoryAccountIds.Contains(account.Id))
                        .Select(account => new { account.Id, account.Type, account.IsActive, account.IsPostable })
                        .ToListAsync(ct);
                    var invalidCategoryAccounts = categoryAccounts.Count != categoryAccountIds.Count ||
                        categoryAccounts.Any(account => account.Type != GlAccountType.Asset ||
                            !account.IsActive || !account.IsPostable);
                    var historicalAsOf = asOf.Date < DateTime.UtcNow.Date;
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var assetsExistingByAsOf = historicalAsOf
                        ? allAssets.Where(asset => asset.AcquisitionDate < endExclusive).ToList()
                        : activeAssets;
                    if (invalidCategoryAccounts || assetsExistingByAsOf.Any(asset =>
                        asset.Category == null || asset.Category.CompanyId != companyId))
                        hasBlockingExceptions = true;

                    if (historicalAsOf)
                    {
                        var historical = await ReconstructHistoricalFixedAssetNbvAsync(
                            companyId, allAssets, endExclusive, ct);
                        sub = historical.Balance;
                        hasBlockingExceptions = hasBlockingExceptions || historical.ExceptionCount > 0;
                        basis = historical.Explanation;
                    }
                    else
                    {
                        var lifecycle = await new FixedAssetService(_db, _gl)
                            .GetLifecycleReconciliationAsync(companyId, ct);
                        sub = activeAssets.Sum(asset => asset.CurrentNbv);
                        if (!lifecycle.Reconciled)
                            hasBlockingExceptions = true;
                        var lifecycleExceptionCount = lifecycle.Rows.Sum(row => row.Exceptions.Count);
                        basis = "Net book value of active fixed assets against all company asset-category cost less accumulated-depreciation control accounts. " +
                            $"Current fixed-asset lifecycle evidence reconciled: {lifecycle.Reconciled}; lifecycle exceptions: {lifecycleExceptionCount}.";
                        if (!lifecycle.Reconciled)
                            basis += " Acquisition, depreciation, revaluation, impairment, component-transfer or disposal source evidence must be corrected before certification.";
                    }
                    gl = await GlDebitBalanceAsync(companyId, cost, asOf, ct) +
                        await GlDebitBalanceAsync(companyId, depreciation, asOf, ct);
                    if (invalidCategoryAccounts)
                        basis += " One or more asset-category control-account mappings are missing, inactive, non-postable or not same-company Asset accounts.";
                    if (assetsExistingByAsOf.Any(asset => asset.Category == null || asset.Category.CompanyId != companyId))
                        basis += " One or more assets existing by the selected date have no valid same-company category.";
                    break;
                }
                case "Payroll":
                {
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var runs = await (from payrollRun in _db.PayrollRuns.Include(r => r.Lines)
                        join journal in _db.JournalEntries on payrollRun.JournalEntryId equals journal.Id
                        where payrollRun.CompanyId == companyId && payrollRun.JournalEntryId.HasValue &&
                            (payrollRun.PeriodYear < asOf.Year || (payrollRun.PeriodYear == asOf.Year && payrollRun.PeriodMonth <= asOf.Month)) &&
                            journal.CompanyId == companyId && journal.EntryDate < endExclusive &&
                            (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                        select payrollRun).ToListAsync(ct);
                    sub = runs.Sum(r => r.Lines.Sum(l => l.GrossPay + l.NssaEmployer));
                    var jids = runs.Select(r => r.JournalEntryId!.Value).Distinct().ToList();
                    gl = await _db.JournalEntries.Where(j => j.CompanyId == companyId && jids.Contains(j.Id) &&
                            (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed))
                        .SelectMany(j => j.Lines).SumAsync(l => (decimal?)l.BaseDebit, ct) ?? 0m;
                    basis = "Gross pay plus employer NSSA for payroll periods on or before the as-of month, matched only to same-company posted payroll journals and their debit-side expense postings.";
                    break;
                }
                case "PayrollStatutory":
                {
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var payrollRuns = await _db.PayrollRuns.Include(r => r.Lines)
                        .Where(r => r.CompanyId == companyId && r.Status == PayrollRunStatus.Posted &&
                            (r.PeriodYear < asOf.Year || (r.PeriodYear == asOf.Year && r.PeriodMonth <= asOf.Month)))
                        .OrderBy(r => r.PeriodYear).ThenBy(r => r.PeriodMonth).ToListAsync(ct);
                    var hasUnpostedRuns = await _db.PayrollRuns.AnyAsync(r =>
                        r.CompanyId == companyId && r.Status != PayrollRunStatus.Posted &&
                        (r.PeriodYear < asOf.Year || (r.PeriodYear == asOf.Year && r.PeriodMonth <= asOf.Month)), ct);
                    var journalIds = payrollRuns.Where(r => r.JournalEntryId.HasValue)
                        .Select(r => r.JournalEntryId!.Value).Distinct().ToList();
                    var payrollJournals = await _db.JournalEntries.Include(j => j.Lines)
                        .Where(j => j.CompanyId == companyId && journalIds.Contains(j.Id) &&
                            j.Source == JournalSource.Payroll &&
                            (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed) &&
                            j.EntryDate < endExclusive)
                        .ToListAsync(ct);
                    var payrollJournalsById = payrollJournals.ToDictionary(j => j.Id);
                    var validJournalIds = payrollJournalsById.Keys.ToHashSet();
                    var statutoryJournalLines = payrollJournals.SelectMany(j => j.Lines)
                        .Where(l => l.Narrative == "PAYE payable to ZIMRA" ||
                            l.Narrative == "NSSA payable (employee + employer)" ||
                            l.Narrative == "AIDS Levy payable")
                        .ToList();
                    var payrollReversals = await _db.JournalEntries.Include(j => j.Lines)
                        .Where(j => j.CompanyId == companyId && j.Source == JournalSource.Payroll &&
                            j.ReversalOfId.HasValue && journalIds.Contains(j.ReversalOfId.Value))
                        .ToListAsync(ct);
                    var payrollReversalsByOriginal = payrollReversals
                        .GroupBy(j => j.ReversalOfId!.Value)
                        .ToDictionary(g => g.Key, g => g.ToList());
                    var accountIds = statutoryJournalLines.Select(l => l.GlAccountId).Distinct().ToList();
                    var liabilityAccounts = await _db.GlAccounts
                        .Where(a => a.CompanyId == companyId && accountIds.Contains(a.Id) &&
                            a.IsActive && a.Type == GlAccountType.Liability)
                        .Select(a => a.Id).ToListAsync(ct);
                    var liabilityAccountSet = liabilityAccounts.ToHashSet();

                    sub = 0m;
                    gl = 0m;
                    hasBlockingExceptions = hasUnpostedRuns;
                    foreach (var payrollRun in payrollRuns)
                    {
                        if (!payrollRun.JournalEntryId.HasValue || !validJournalIds.Contains(payrollRun.JournalEntryId.Value))
                        {
                            hasBlockingExceptions = true;
                            continue;
                        }

                        var journalId = payrollRun.JournalEntryId.Value;
                        var components = new[]
                        {
                            (Narrative: "PAYE payable to ZIMRA", Expected: payrollRun.Lines.Sum(x => x.Paye)),
                            (Narrative: "NSSA payable (employee + employer)", Expected: payrollRun.Lines.Sum(x => x.NssaEmployee + x.NssaEmployer)),
                            (Narrative: "AIDS Levy payable", Expected: payrollRun.Lines.Sum(x => x.AidsLevy))
                        };
                        foreach (var component in components)
                        {
                            var matched = statutoryJournalLines
                                .Where(l => l.JournalEntryId == journalId && l.Narrative == component.Narrative)
                                .ToList();
                            if (component.Expected == 0m && matched.Count == 0)
                                continue; // Zero statutory deductions do not require a zero-value journal line.
                            if (matched.Count != 1)
                            {
                                hasBlockingExceptions = true;
                                gl += matched.Sum(l => l.BaseCredit - l.BaseDebit);
                                continue;
                            }

                            var line = matched[0];
                            var expectedBase = Math.Round(component.Expected * line.ExchangeRate, 6);
                            sub += expectedBase;
                            gl += line.BaseCredit - line.BaseDebit;
                            if (!liabilityAccountSet.Contains(line.GlAccountId) ||
                                line.Currency != payrollRun.Currency || line.ExchangeRate <= 0m ||
                                line.Debit != 0m || line.Credit != component.Expected ||
                                line.BaseDebit != 0m || line.BaseCredit != expectedBase)
                                hasBlockingExceptions = true;
                        }

                        // Reconstruct the statutory liability at the requested as-of date.
                        // A currently reversed payroll source remains in historical balances
                        // until its exact posted compensating journal's effective date.
                        var sourceJournal = payrollJournalsById[journalId];
                        var sourceReversals = payrollReversalsByOriginal.GetValueOrDefault(journalId) ??
                            new List<JournalEntry>();
                        if (!HasExactJournalReversalLifecycle(sourceJournal, sourceReversals))
                            hasBlockingExceptions = true;
                        if (sourceJournal.EntryDate.Year != payrollRun.PeriodYear ||
                            sourceJournal.EntryDate.Month != payrollRun.PeriodMonth ||
                            sourceJournal.Reference is null ||
                            Math.Abs(sourceJournal.Lines.Sum(line => line.BaseDebit) -
                                sourceJournal.Lines.Sum(line => line.BaseCredit)) > Tolerance)
                            hasBlockingExceptions = true;
                        if (sourceJournal.Status == JournalStatus.Reversed)
                        {
                            if (!payrollReversalsByOriginal.TryGetValue(journalId, out var reversals) ||
                                reversals.Count != 1)
                            {
                                hasBlockingExceptions = true;
                            }
                            else
                            {
                                var reversal = reversals[0];
                                var exactReversal = JournalReversesExactly(sourceJournal, reversal);
                                if (!exactReversal)
                                    hasBlockingExceptions = true;
                                else if (reversal.EntryDate < endExclusive)
                                    sub -= components.Where(component => component.Expected > 0m)
                                        .Sum(component =>
                                        {
                                            var sourceLine = statutoryJournalLines.SingleOrDefault(line =>
                                                line.JournalEntryId == journalId &&
                                                line.Narrative == component.Narrative);
                                            return sourceLine == null ? 0m :
                                                Math.Round(component.Expected * sourceLine.ExchangeRate, 6);
                                        });
                            }
                        }
                    }

                    // Reconcile against full closing control-account balances. Manual
                    // adjustments and reversals must remain visible as differences.
                    gl = liabilityAccounts.Count == 0
                        ? 0m
                        : -await GlDebitBalanceAsync(companyId, liabilityAccounts, asOf, ct);

                    var filingEvidenceFailure = await ValidatePayrollStatutoryFilingEvidenceAsync(companyId, asOf, ct);
                    if (filingEvidenceFailure != null)
                        hasBlockingExceptions = true;

                    if (payrollRuns.Count == 0)
                        basis = hasUnpostedRuns
                            ? "Draft or otherwise unposted payroll runs exist on or before the as-of month; statutory reconciliation is blocked until they are resolved."
                            : "No payroll runs exist on or before the as-of month; there is no payroll statutory liability to reconcile.";
                    else
                        basis = "PAYE, combined employee/employer NSSA and AIDS Levy are reconstructed from immutable posted payroll lines and matched one-to-one to the same-company posted Payroll journal liability credits. Each matched control account must be active, same-company and Liability type; source currency, exchange rate and base-currency amounts must agree. Every prepared statutory return must have exactly one evidenced ZIMRA and NSSA submission and accepted acknowledgement by the as-of date; payment evidence is checked for valid references, chronology and overpayment.";
                    if (filingEvidenceFailure != null)
                        basis += " Filing evidence exception: " + filingEvidenceFailure;
                    break;
                }

                case "Project":
                {
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var projects = await _db.Projects.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && x.StartDate < endExclusive)
                        .Select(x => x.Id).ToListAsync(ct);
                    var projectLines = await (from line in _db.JournalLines.AsNoTracking()
                        join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                        where line.ProjectId.HasValue &&
                            journal.CompanyId == companyId && journal.EntryDate < endExclusive &&
                            (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                        select new { line.ProjectId, line.GlAccountId, line.BaseDebit, line.BaseCredit }).ToListAsync(ct);
                    var projectAccountIds = projectLines.Select(x => x.GlAccountId).Distinct().ToList();
                    var approvedTimesheets = await _db.Timesheets.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && x.IsApproved && x.Date < endExclusive &&
                            projects.Contains(x.ProjectId))
                        .ToListAsync(ct);
                    var allocationReferences = approvedTimesheets
                        .Select(x => $"PROJECT-LABOUR-{x.Id:N}").ToHashSet(StringComparer.Ordinal);
                    var allocationJournals = allocationReferences.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                            .Where(x => x.CompanyId == companyId && x.Reference != null &&
                                allocationReferences.Contains(x.Reference) && !x.ReversalOfId.HasValue)
                            .ToListAsync(ct);
                    var allocationJournalsByReference = allocationJournals
                        .GroupBy(x => x.Reference!, StringComparer.Ordinal)
                        .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
                    var allocationOriginalIds = allocationJournals.Select(x => x.Id).ToList();
                    var allocationReversalsByOriginal = allocationOriginalIds.Count == 0
                        ? new Dictionary<Guid, List<JournalEntry>>()
                        : (await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                            .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                                allocationOriginalIds.Contains(x.ReversalOfId.Value))
                            .ToListAsync(ct))
                            .GroupBy(x => x.ReversalOfId!.Value)
                            .ToDictionary(group => group.Key, group => group.ToList());
                    var wipSetting = await _db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Key == "inventory.accounting.wipAccountId", ct);
                    var configuredWipAccountId = wipSetting != null &&
                        Guid.TryParse(wipSetting.Value, out var parsedWipAccountId)
                        ? parsedWipAccountId : Guid.Empty;
                    var configuredWipAccountValid = configuredWipAccountId != Guid.Empty &&
                        await _db.GlAccounts.AsNoTracking().AnyAsync(x => x.CompanyId == companyId &&
                            x.Id == configuredWipAccountId && x.IsActive && x.IsPostable &&
                            x.Type == GlAccountType.Asset, ct);
                    var unallocatedTimesheets = 0;
                    var invalidAllocationJournals = 0;
                    var projectAllocationSourceExceptions = new List<string>();
                    var activeAllocationJournalIds = new HashSet<Guid>();
                    var allocationJournalsById = allocationJournals.ToDictionary(x => x.Id);
                    var projectTimesheetIds = approvedTimesheets.Select(x => x.Id).ToList();
                    var timesheetCostRecords = projectTimesheetIds.Count == 0
                        ? new List<ProjectCostJournal>()
                        : await _db.ProjectCostJournals.AsNoTracking()
                            .Where(x => x.CompanyId == companyId && x.SourceType == "Timesheet" &&
                                projectTimesheetIds.Contains(x.SourceId))
                            .ToListAsync(ct);
                    var projectCostEvidenceJournalIds = timesheetCostRecords
                        .SelectMany(x => new[] { x.JournalEntryId, x.ReversalJournalEntryId })
                        .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
                    var projectCostEvidenceJournals = projectCostEvidenceJournalIds.Count == 0
                        ? new Dictionary<Guid, JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                            .Where(x => x.CompanyId == companyId &&
                                projectCostEvidenceJournalIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, ct);

                    bool ValidateProjectCostHistory(Timesheet timesheet, out int activeCount)
                    {
                        activeCount = 0;
                        var records = timesheetCostRecords.Where(x => x.SourceId == timesheet.Id).ToList();
                        foreach (var record in records)
                        {
                            if (!record.JournalEntryId.HasValue ||
                                !projectCostEvidenceJournals.TryGetValue(record.JournalEntryId.Value, out var sourceJournal) ||
                                !IsExactProjectCostJournalSource(record, sourceJournal,
                                    record.Status == "Reversed" ? JournalStatus.Reversed : JournalStatus.Posted))
                                return false;

                            if (record.Status == "Posted")
                            {
                                if (record.ReversalJournalEntryId.HasValue) return false;
                                activeCount++;
                            }
                            else if (record.Status == "Reversed")
                            {
                                if (!record.ReversalJournalEntryId.HasValue ||
                                    !projectCostEvidenceJournals.TryGetValue(
                                        record.ReversalJournalEntryId.Value, out var reversalJournal) ||
                                    reversalJournal.CompanyId != companyId ||
                                    reversalJournal.Status != JournalStatus.Posted ||
                                    reversalJournal.ReversalOfId != sourceJournal.Id ||
                                    !JournalReversesExactly(sourceJournal, reversalJournal))
                                    return false;
                            }
                            else
                            {
                                return false;
                            }
                        }

                        return activeCount <= 1;
                    }
                    foreach (var timesheet in approvedTimesheets)
                    {
                        var reference = $"PROJECT-LABOUR-{timesheet.Id:N}";
                        var costHistoryValid = ValidateProjectCostHistory(timesheet, out var activeCostRecordCount);
                        if (!costHistoryValid)
                        {
                            invalidAllocationJournals++;
                            projectAllocationSourceExceptions.Add(
                                $"{timesheet.Id:D}: alternative project-cost journal history is incomplete, duplicated or does not match its exact source journal.");
                            continue;
                        }

                        if (allocationJournalsByReference.TryGetValue(reference, out var existingPayrollCandidates) &&
                            existingPayrollCandidates.Any(x => x.Status == JournalStatus.Posted) &&
                            activeCostRecordCount > 0)
                        {
                            invalidAllocationJournals++;
                            projectAllocationSourceExceptions.Add(
                                $"{timesheet.Id:D}: both payroll-to-WIP and project-cost journals are active for the same timesheet; duplicate labour attribution is blocked.");
                            continue;
                        }

                        if (!allocationJournalsByReference.TryGetValue(reference, out var candidates) ||
                            candidates.Count == 0)
                        {
                            if (activeCostRecordCount == 1)
                            {
                                // ProjectCostJournal is the supported non-payroll source path for
                                // an approved timesheet. Its original GL journal must be exact;
                                // do not require a second payroll-to-WIP allocation for the same hours.
                            }
                            else
                            {
                                unallocatedTimesheets++;
                            }
                            continue;
                        }

                        // A corrected allocation may legitimately follow an exact posted
                        // reversal. Reconcile the active allocation, but retain and validate
                        // every prior journal so historical retries cannot hide bad reversals.
                        var activeCandidates = new List<JournalEntry>();
                        var invalidHistory = false;
                        foreach (var candidate in candidates)
                        {
                            var candidateReversals = allocationReversalsByOriginal.GetValueOrDefault(candidate.Id) ??
                                new List<JournalEntry>();
                            if (candidate.Status == JournalStatus.Posted && candidateReversals.Count == 0)
                                activeCandidates.Add(candidate);
                            else if (candidate.Status == JournalStatus.Reversed &&
                                candidateReversals.Count == 1 &&
                                candidateReversals[0].Status == JournalStatus.Posted &&
                                JournalReversesExactly(candidate, candidateReversals[0]))
                            {
                                // Valid, fully reversed historical allocation.
                            }
                            else
                            {
                                invalidHistory = true;
                            }
                        }

                        if (invalidHistory || activeCandidates.Count > 1)
                        {
                            invalidAllocationJournals++;
                            projectAllocationSourceExceptions.Add(
                                $"{timesheet.Id:D}: project labour allocation history contains an invalid reversal or multiple active journals.");
                            continue;
                        }
                        if (activeCandidates.Count == 0)
                        {
                            // A fully reversed payroll allocation may be replaced by one exact
                            // project-cost journal; both source paths share the same timesheet identity.
                            if (activeCostRecordCount > 0)
                                continue;
                            // Fully reversed payroll evidence remains valid historical evidence.
                            continue;
                        }

                        var allocation = activeCandidates[0];
                        activeAllocationJournalIds.Add(allocation.Id);
                        var lines = allocation.Lines.ToList();
                        var lifecycleValid = allocation.Status == JournalStatus.Posted;
                        var wipDebits = lines.Where(line => line.GlAccountId == configuredWipAccountId &&
                            line.Debit > 0m && line.Credit == 0m && line.Narrative ==
                                "Capitalise approved project timesheet labour into WIP").ToList();
                        var salaryCredits = lines.Where(line => line.Credit > 0m && line.Debit == 0m &&
                            line.Narrative == "Project labour allocation - salary reclassification").ToList();
                        var employerCredits = lines.Where(line => line.Credit > 0m && line.Debit == 0m &&
                            line.Narrative == "Project labour allocation - employer contribution reclassification").ToList();
                        var allocationDebit = lines.Sum(line => line.Debit);
                        var allocationCredit = lines.Sum(line => line.Credit);
                        var structurallyValid = configuredWipAccountValid && lifecycleValid &&
                            allocation.Source == JournalSource.Payroll &&
                            allocation.EntryDate.Date == timesheet.Date.Date &&
                            lines.Count == (employerCredits.Count == 1 ? 3 : 2) &&
                            wipDebits.Count == 1 && wipDebits[0].ProjectId == timesheet.ProjectId &&
                            wipDebits[0].Currency.Length > 0 && wipDebits[0].ExchangeRate > 0m &&
                            salaryCredits.Count == 1 &&
                            employerCredits.Count <= 1 &&
                            lines.All(line => string.Equals(line.Currency, wipDebits[0].Currency,
                                StringComparison.OrdinalIgnoreCase) &&
                                line.ExchangeRate == wipDebits[0].ExchangeRate) &&
                            Math.Abs(allocationDebit - allocationCredit) <= Tolerance &&
                            Math.Abs(wipDebits.Sum(line => line.Debit) -
                                salaryCredits.Sum(line => line.Credit) -
                                employerCredits.Sum(line => line.Credit)) <= Tolerance &&
                            lines.All(line => line.Debit >= 0m && line.Credit >= 0m &&
                                !(line.Debit > 0m && line.Credit > 0m));
                        if (!structurallyValid)
                        {
                            invalidAllocationJournals++;
                            projectAllocationSourceExceptions.Add(
                                $"{timesheet.Id:D}: allocation journal is not a valid posted payroll allocation.");
                            continue;
                        }

                        var sourceException = await ValidateExactProjectPayrollSourceAsync(
                            companyId, timesheet, allocation, ct);
                        if (sourceException != null)
                        {
                            invalidAllocationJournals++;
                            projectAllocationSourceExceptions.Add($"{timesheet.Id:D}: {sourceException}");
                        }
                    }
                    // Multiple timesheets for one employee can each be individually below
                    // the payroll ceiling while their combined allocation exceeds it. Rebuild
                    // the aggregate by original payroll run and employee before sign-off.
                    var approvedTimesheetById = approvedTimesheets.ToDictionary(x => x.Id);
                    var approvedProjectTimesheetIdsForAudit = approvedTimesheets.Select(x => x.Id).ToList();
                    var allocationAuditEvents = approvedProjectTimesheetIdsForAudit.Count == 0
                        ? new List<AuditLogEntry>()
                        : await _db.AuditLogs.AsNoTracking().Where(x =>
                            x.CompanyId == companyId && x.Module == "Projects" &&
                            x.EntityType == nameof(Timesheet) &&
                            approvedProjectTimesheetIdsForAudit.Contains(x.EntityId) &&
                            x.Action == "Project.TimesheetLabourAllocated")
                            .ToListAsync(ct);
                    var allocationTotals = new Dictionary<(Guid PayrollRunId, Guid EmployeeId), decimal>();
                    var countedAllocationJournalIds = new HashSet<Guid>();
                    foreach (var allocationEvent in allocationAuditEvents)
                    {
                        if (!approvedTimesheetById.TryGetValue(allocationEvent.EntityId, out var sourceTimesheet) ||
                            !TryReadJson(allocationEvent.AfterValueJson, out var allocationPayload) ||
                            !TryReadGuid(allocationPayload, "payrollRunId", out var sourcePayrollRunId) ||
                            !TryReadGuid(allocationPayload, "journalId", out var sourceJournalId) ||
                            !TryReadGuid(allocationPayload, "projectId", out var sourceProjectId) ||
                            !TryReadDecimal(allocationPayload, "amount", out var sourceAmount) ||
                            sourceAmount <= 0m || sourceProjectId != sourceTimesheet.ProjectId ||
                            !allocationJournalsById.TryGetValue(sourceJournalId, out var sourceJournal) ||
                            sourceJournal.Reference != $"PROJECT-LABOUR-{sourceTimesheet.Id:N}")
                        {
                            invalidAllocationJournals++;
                            projectAllocationSourceExceptions.Add(
                                $"{allocationEvent.EntityId:D}: malformed or orphaned aggregate payroll allocation evidence.");
                            continue;
                        }

                        if (sourceJournal.Status == JournalStatus.Reversed)
                        {
                            var reversals = allocationReversalsByOriginal.GetValueOrDefault(sourceJournal.Id) ??
                                new List<JournalEntry>();
                            if (reversals.Count == 1 && reversals[0].Status == JournalStatus.Posted &&
                                JournalReversesExactly(sourceJournal, reversals[0]))
                                continue; // Reversed allocation no longer consumes the employee payroll ceiling.
                        }

                        if (!activeAllocationJournalIds.Contains(sourceJournalId) ||
                            !countedAllocationJournalIds.Add(sourceJournalId))
                        {
                            invalidAllocationJournals++;
                            projectAllocationSourceExceptions.Add(
                                $"{allocationEvent.EntityId:D}: allocation audit evidence does not map one-to-one to an active payroll/WIP journal.");
                            continue;
                        }
                        var key = (sourcePayrollRunId, sourceTimesheet.EmployeeId);
                        allocationTotals[key] = allocationTotals.GetValueOrDefault(key) + sourceAmount;
                    }
                    var aggregatePayrollRunIds = allocationTotals.Keys.Select(x => x.PayrollRunId)
                        .Distinct().ToList();
                    var aggregatePayrollRuns = aggregatePayrollRunIds.Count == 0
                        ? new Dictionary<Guid, PayrollRun>()
                        : await _db.PayrollRuns.AsNoTracking().Include(x => x.Lines)
                            .Where(x => x.CompanyId == companyId && aggregatePayrollRunIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, ct);
                    foreach (var allocationTotal in allocationTotals)
                    {
                        if (!aggregatePayrollRuns.TryGetValue(allocationTotal.Key.PayrollRunId, out var sourceRun) ||
                            sourceRun.Status != PayrollRunStatus.Posted)
                        {
                            invalidAllocationJournals++;
                            projectAllocationSourceExceptions.Add(
                                $"{allocationTotal.Key.PayrollRunId:D}: aggregate allocation does not resolve to a same-company posted payroll run.");
                            continue;
                        }
                        var employeePayrollLines = sourceRun.Lines.Where(x =>
                            x.EmployeeId == allocationTotal.Key.EmployeeId).ToList();
                        if (employeePayrollLines.Count != 1 ||
                            allocationTotal.Value > employeePayrollLines[0].GrossPay +
                                employeePayrollLines[0].NssaEmployer + Tolerance)
                        {
                            invalidAllocationJournals++;
                            projectAllocationSourceExceptions.Add(
                                $"{allocationTotal.Key.PayrollRunId:D}/{allocationTotal.Key.EmployeeId:D}: combined project timesheet allocations exceed the employee's original gross salary plus employer NSSA ceiling.");
                        }
                    }

                    var unpostedProjectActivity = await (from line in _db.JournalLines.AsNoTracking()
                        join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                        where line.ProjectId.HasValue && projects.Contains(line.ProjectId.Value) &&
                            journal.CompanyId == companyId && journal.EntryDate < endExclusive &&
                            journal.Status != JournalStatus.Posted && journal.Status != JournalStatus.Reversed
                        select line.Id).AnyAsync(ct);
                    var projectAttributionIds = projectLines.Where(line => line.ProjectId.HasValue)
                        .Select(line => line.ProjectId!.Value).Distinct().ToList();
                    var validProjectIds = await _db.Projects.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && projectAttributionIds.Contains(x.Id))
                        .Select(x => x.Id).ToListAsync(ct);
                    var invalidProjectAttribution = projectLines.Any(x =>
                        !x.ProjectId.HasValue || !validProjectIds.Contains(x.ProjectId.Value));
                    var projectWorkOrderIds = await _db.WorkOrders.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && x.ProjectId.HasValue &&
                            projects.Contains(x.ProjectId.Value))
                        .Select(x => x.Id).ToListAsync(ct);
                    var unreconciledWipWorkOrders = 0;
                    var wipReconciliationExceptions = new List<string>();
                    if (!configuredWipAccountValid)
                        wipReconciliationExceptions.Add(
                            "Project labour/WIP configuration exception: configure an active, postable, same-company WIP asset account.");
                    if (projectWorkOrderIds.Count > 0)
                    {
                        if (_manufacturing == null)
                        {
                            unreconciledWipWorkOrders = projectWorkOrderIds.Count;
                            wipReconciliationExceptions.Add("Manufacturing WIP reconciliation service is unavailable for project work orders.");
                        }
                        else
                        {
                            foreach (var workOrderId in projectWorkOrderIds)
                            {
                                try
                                {
                                    var wip = await _manufacturing.GetWipReconciliationAsync(companyId, workOrderId, ct);
                                    if (!wip.Reconciled)
                                    {
                                        unreconciledWipWorkOrders++;
                                        wipReconciliationExceptions.AddRange(wip.Exceptions.Select(issue =>
                                            $"{wip.WorkOrderNumber}: {issue}"));
                                    }
                                }
                                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                                {
                                    throw;
                                }
                                catch (InvalidOperationException exception)
                                {
                                    // A malformed work order or missing operational configuration is
                                    // reconciliation evidence, not a reason to abort the entire report.
                                    unreconciledWipWorkOrders++;
                                    wipReconciliationExceptions.Add(
                                        $"Work order {workOrderId:D}: WIP validation could not complete: {exception.Message}");
                                }
                            }
                        }
                    }
                    sub = projectLines.Sum(x => x.BaseDebit - x.BaseCredit);
                    gl = await GlDebitBalanceAsync(companyId, projectAccountIds, asOf, ct);
                    hasBlockingExceptions = unallocatedTimesheets > 0 || invalidAllocationJournals > 0 ||
                        unpostedProjectActivity || invalidProjectAttribution || unreconciledWipWorkOrders > 0 ||
                        (projects.Count > 0 && projectLines.Count == 0 && approvedTimesheets.Count > 0);
                    basis = "Direct project-attributed posted/reversed journal movements are compared with the complete same-company GL balances of the affected accounts. Unattributed/manual movements on shared project accounts remain visible as differences. Approved timesheets require their unique PROJECT-LABOUR allocation journal; draft/unposted project journals and invalid project references block reconciliation. WIP manufacturing balances are separately validated by the work-order WIP reconciliation service.";
                    if (unallocatedTimesheets > 0)
                        basis += $" {unallocatedTimesheets} approved timesheet(s) do not resolve to exactly one original allocation journal.";
                    if (invalidAllocationJournals > 0)
                    {
                        basis += $" {invalidAllocationJournals} project labour allocation journal(s) fail the original posted payroll journal, WIP debit, project attribution, currency/rate, or balanced salary/NSSA reclassification checks.";
                        if (projectAllocationSourceExceptions.Count > 0)
                            basis += " Recorded project labour source exceptions: " +
                                string.Join(" | ", projectAllocationSourceExceptions.Take(12));
                    }
                    if (unpostedProjectActivity)
                        basis += " Unposted project-attributed journal activity exists.";
                    if (invalidProjectAttribution)
                        basis += " Project journal attribution does not resolve to a project owned by this company.";
                    if (unreconciledWipWorkOrders > 0)
                        basis += $" {unreconciledWipWorkOrders} project work order(s) have unverified or unreconciled material, labour, overhead and finished-goods WIP roll-forwards.";
                    if (wipReconciliationExceptions.Count > 0)
                        basis += " Recorded WIP/configuration exceptions: " +
                            string.Join(" | ", wipReconciliationExceptions.Take(12));
                    break;
                }
                case "Grant":
                {
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var grants = await _db.Grants.AsNoTracking()
                        .Where(x => x.CompanyId == companyId)
                        .Select(x => x.Id).ToListAsync(ct);
                    var budgetAccountIds = await _db.GrantBudgetLines.AsNoTracking()
                        .Where(x => grants.Contains(x.GrantId))
                        .Select(x => x.GlAccountId).Distinct().ToListAsync(ct);
                    var validGrantBudgetAccountIds = budgetAccountIds.Count == 0
                        ? new List<Guid>()
                        : await _db.GlAccounts.AsNoTracking()
                            .Where(x => x.CompanyId == companyId && x.IsActive && x.IsPostable &&
                                budgetAccountIds.Contains(x.Id))
                            .Select(x => x.Id).ToListAsync(ct);
                    var invalidGrantBudgetAccounts =
                        validGrantBudgetAccountIds.Count != budgetAccountIds.Count;
                    var taggedLines = await (from line in _db.JournalLines.AsNoTracking()
                        join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                        where line.GrantId.HasValue &&
                            journal.CompanyId == companyId && journal.EntryDate < endExclusive &&
                            (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                        select new { line.GrantId, line.GlAccountId, line.BaseDebit, line.BaseCredit }).ToListAsync(ct);
                    var accountIds = validGrantBudgetAccountIds.Concat(taggedLines.Select(x => x.GlAccountId))
                        .Distinct().ToList();
                    var grantJournals = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                        .Where(journal => journal.CompanyId == companyId &&
                            journal.EntryDate < endExclusive &&
                            journal.Lines.Any(line => line.GrantId.HasValue &&
                                grants.Contains(line.GrantId.Value)))
                        .ToListAsync(ct);
                    var grantApJournalIds = grantJournals.Where(journal => journal.Source == JournalSource.AP)
                        .Select(journal => journal.Id).ToList();
                    var grantApInvoices = grantApJournalIds.Count == 0
                        ? new List<ApInvoice>()
                        : await _db.ApInvoices.AsNoTracking().Where(invoice =>
                            invoice.CompanyId == companyId && invoice.JournalEntryId.HasValue &&
                            grantApJournalIds.Contains(invoice.JournalEntryId.Value))
                            .ToListAsync(ct);
                    var grantAccountIds = grantJournals.SelectMany(journal => journal.Lines)
                        .Select(line => line.GlAccountId).Distinct().ToList();
                    var grantAccounts = grantAccountIds.Count == 0
                        ? new Dictionary<Guid, GlAccount>()
                        : await _db.GlAccounts.AsNoTracking().Where(account =>
                            account.CompanyId == companyId && account.IsActive && account.IsPostable &&
                            grantAccountIds.Contains(account.Id))
                            .ToDictionaryAsync(account => account.Id, ct);
                    var grantApPeriodIds = grantJournals.Where(journal => journal.Source == JournalSource.AP)
                        .Select(journal => journal.PeriodId).Distinct().ToList();
                    var grantApPeriods = grantApPeriodIds.Count == 0
                        ? new Dictionary<Guid, AccountingPeriod>()
                        : await _db.AccountingPeriods.AsNoTracking()
                            .Where(period => period.CompanyId == companyId && grantApPeriodIds.Contains(period.Id))
                            .ToDictionaryAsync(period => period.Id, ct);
                    bool HasValidGrantApPeriod(JournalEntry journal) =>
                        grantApPeriods.TryGetValue(journal.PeriodId, out var period) &&
                        journal.EntryDate.Date >= period.StartDate.Date &&
                        journal.EntryDate.Date <= period.EndDate.Date;
                    var invalidGrantSourceJournals = grantJournals
                        .Where(journal => !journal.ReversalOfId.HasValue && journal.Reference != null &&
                            (journal.Reference.StartsWith("GRANT-RECEIPT-", StringComparison.Ordinal) ||
                             journal.Reference.StartsWith("GRANT-RECOVERY-", StringComparison.Ordinal)))
                        .GroupBy(journal => journal.Reference!, StringComparer.Ordinal)
                        .Any(group => group.Count() != 1);
                    foreach (var journal in grantJournals)
                    {
                        var grantJournalLines = journal.Lines.Where(line => line.GrantId.HasValue).ToList();
                        if ((journal.Status != JournalStatus.Posted &&
                                journal.Status != JournalStatus.Reversed) ||
                            string.IsNullOrWhiteSpace(journal.Reference) ||
                            grantJournalLines.Count == 0 ||
                            Math.Abs(journal.Lines.Sum(line => line.Debit) -
                                journal.Lines.Sum(line => line.Credit)) > Tolerance ||
                            Math.Abs(journal.Lines.Sum(line => line.BaseDebit) -
                                journal.Lines.Sum(line => line.BaseCredit)) > Tolerance ||
                            journal.Lines.Any(line => line.Debit < 0m || line.Credit < 0m ||
                                line.BaseDebit < 0m || line.BaseCredit < 0m ||
                                line.Debit > 0m && line.Credit > 0m ||
                                line.BaseDebit > 0m && line.BaseCredit > 0m ||
                                !grantAccounts.ContainsKey(line.GlAccountId)))
                        {
                            invalidGrantSourceJournals = true;
                            continue;
                        }

                        if (journal.Source == JournalSource.AP)
                        {
                            var isApReversal = journal.ReversalOfId.HasValue;
                            var linkedInvoices = grantApInvoices.Where(invoice =>
                                invoice.GrantId.HasValue &&
                                grantJournalLines.Any(line => line.GrantId == invoice.GrantId.Value) &&
                                (isApReversal
                                    ? invoice.ReversalJournalEntryId == journal.Id &&
                                      invoice.JournalEntryId == journal.ReversalOfId
                                    : invoice.JournalEntryId == journal.Id)).ToList();
                            if (linkedInvoices.Count != 1)
                                invalidGrantSourceJournals = true;
                            else
                            {
                                var invoice = linkedInvoices[0];
                                var isReversedSource = journal.Status == JournalStatus.Reversed || isApReversal;
                                var expectedInvoiceStatus = isReversedSource
                                    ? invoice.Status == InvoiceStatus.Cancelled
                                    : invoice.Status is InvoiceStatus.Posted or InvoiceStatus.Partial or InvoiceStatus.Paid;
                                var exactInvoiceReference = journal.Reference == invoice.InvoiceNo &&
                                    journal.EntryDate.Date == invoice.InvoiceDate.Date &&
                                    HasValidGrantApPeriod(journal);
                                var exactInvoiceCurrency = invoice.ExchangeRate > 0m &&
                                    !string.IsNullOrWhiteSpace(invoice.Currency) &&
                                    journal.Lines.All(line =>
                                        string.Equals(line.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) &&
                                        line.ExchangeRate == invoice.ExchangeRate &&
                                        Math.Abs(line.BaseDebit - line.Debit * invoice.ExchangeRate) <= Tolerance &&
                                        Math.Abs(line.BaseCredit - line.Credit * invoice.ExchangeRate) <= Tolerance);
                                var taggedExpense = grantJournalLines.Where(line =>
                                    line.GrantId == invoice.GrantId &&
                                    grantAccounts.TryGetValue(line.GlAccountId, out var account) &&
                                    account.Type == GlAccountType.Expense)
                                    .Sum(line => line.BaseDebit - line.BaseCredit);
                                var expectedExpenseMovement = invoice.Subtotal * invoice.ExchangeRate *
                                    (isApReversal ? -1m : 1m);
                                if (!expectedInvoiceStatus || !exactInvoiceReference || !exactInvoiceCurrency ||
                                    invoice.Subtotal <= 0m ||
                                    isApReversal && (!invoice.ReversedAtUtc.HasValue ||
                                        !invoice.ReversedBy.HasValue ||
                                        string.IsNullOrWhiteSpace(invoice.ReversalReason)) ||
                                    Math.Abs(taggedExpense - expectedExpenseMovement) > Tolerance)
                                    invalidGrantSourceJournals = true;
                                if (journal.Status == JournalStatus.Reversed)
                                {
                                    var reversal = grantJournals.SingleOrDefault(candidate =>
                                        candidate.ReversalOfId == journal.Id &&
                                        candidate.Status == JournalStatus.Posted);
                                    if (reversal == null || invoice.ReversalJournalEntryId != reversal.Id)
                                        invalidGrantSourceJournals = true;
                                }
                                else if (isApReversal &&
                                    (journal.Status != JournalStatus.Posted ||
                                     invoice.ReversalJournalEntryId != journal.Id ||
                                     invoice.JournalEntryId != journal.ReversalOfId))
                                    invalidGrantSourceJournals = true;
                            }
                        }

                        foreach (var grantGroup in grantJournalLines.GroupBy(line => line.GrantId!.Value))
                        {
                            var taggedMovement = grantGroup.Sum(line => line.BaseDebit - line.BaseCredit);
                            var hasBankMovement = grantGroup.Any(line =>
                                grantAccounts.TryGetValue(line.GlAccountId, out var account) && account.IsBankAccount);
                            if (hasBankMovement)
                            {
                                var bankLines = grantGroup.Where(line =>
                                    grantAccounts.TryGetValue(line.GlAccountId, out var account) &&
                                    account.IsBankAccount).ToList();
                                var offsetLines = grantGroup.Where(line =>
                                    grantAccounts.TryGetValue(line.GlAccountId, out var account) &&
                                    !account.IsBankAccount).ToList();
                                if (Math.Abs(taggedMovement) > Tolerance || bankLines.Count != 1 ||
                                    offsetLines.Count == 0)
                                    invalidGrantSourceJournals = true;
                                if (journal.Reference!.StartsWith("GRANT-RECEIPT-", StringComparison.Ordinal) &&
                                    (bankLines.Count != 1 || offsetLines.Count != 1))
                                    invalidGrantSourceJournals = true;
                            }

                            if (!journal.ReversalOfId.HasValue && journal.Reference!.StartsWith("GRANT-RECOVERY-", StringComparison.Ordinal))
                            {
                                var referenceParts = journal.Reference.Split('-', StringSplitOptions.None);
                                var recoveryExpenseLines = grantGroup.Where(line =>
                                    grantAccounts.TryGetValue(line.GlAccountId, out var account) &&
                                    account.Type == GlAccountType.Expense &&
                                    line.BaseDebit > 0m && line.BaseCredit == 0m).ToList();
                                var recoveryIncomeLines = grantGroup.Where(line =>
                                    grantAccounts.TryGetValue(line.GlAccountId, out var account) &&
                                    account.Type == GlAccountType.Income &&
                                    line.BaseCredit > 0m && line.BaseDebit == 0m).ToList();
                                var exactRecoveryReference = referenceParts.Length == 4 &&
                                    Guid.TryParseExact(referenceParts[2], "N", out var referenceGrantId) &&
                                    referenceGrantId == grantGroup.Key &&
                                    referenceParts[3].Length == 6 &&
                                    referenceParts[3].All(char.IsDigit);
                                if (!exactRecoveryReference || grantGroup.Count() != 2 ||
                                    recoveryExpenseLines.Count != 1 || recoveryIncomeLines.Count != 1 ||
                                    Math.Abs(recoveryExpenseLines.Sum(line => line.BaseDebit) -
                                        recoveryIncomeLines.Sum(line => line.BaseCredit)) > Tolerance ||
                                    recoveryExpenseLines.Concat(recoveryIncomeLines).Any(line =>
                                        line.Currency != recoveryExpenseLines[0].Currency ||
                                        line.ExchangeRate != recoveryExpenseLines[0].ExchangeRate))
                                    invalidGrantSourceJournals = true;
                            }
                        }

                        if (journal.Status == JournalStatus.Reversed)
                        {
                            var reversals = grantJournals.Where(candidate =>
                                candidate.ReversalOfId == journal.Id &&
                                candidate.Status == JournalStatus.Posted).ToList();
                            if (reversals.Count != 1 ||
                                !GrantJournalReversesExactly(journal, reversals[0]))
                                invalidGrantSourceJournals = true;
                        }
                        else if (journal.ReversalOfId.HasValue)
                        {
                            var original = grantJournals.SingleOrDefault(candidate =>
                                candidate.Id == journal.ReversalOfId.Value);
                            if (journal.Status != JournalStatus.Posted || original == null ||
                                original.Status != JournalStatus.Reversed ||
                                !GrantJournalReversesExactly(original, journal))
                                invalidGrantSourceJournals = true;
                        }

                        if (journal.Reference.StartsWith("GRANT-RECOVERY-", StringComparison.Ordinal))
                        {
                            var recoveryLines = grantJournalLines;
                            var validRecoveryDirections = journal.ReversalOfId.HasValue
                                ? recoveryLines.Count(line => grantAccounts.TryGetValue(line.GlAccountId,
                                    out var account) && account.Type == GlAccountType.Expense &&
                                    line.Credit > 0m && line.Debit == 0m) == 1 &&
                                  recoveryLines.Count(line => grantAccounts.TryGetValue(line.GlAccountId,
                                    out var account) && account.Type == GlAccountType.Income &&
                                    line.Debit > 0m && line.Credit == 0m) == 1
                                : recoveryLines.Count(line => grantAccounts.TryGetValue(line.GlAccountId,
                                    out var account) && account.Type == GlAccountType.Expense &&
                                    line.Debit > 0m && line.Credit == 0m) == 1 &&
                                  recoveryLines.Count(line => grantAccounts.TryGetValue(line.GlAccountId,
                                    out var account) && account.Type == GlAccountType.Income &&
                                    line.Credit > 0m && line.Debit == 0m) == 1;
                            if (journal.Source != JournalSource.Manual ||
                                journal.Lines.Count != 2 || recoveryLines.Count != 2 ||
                                recoveryLines.Any(line => !grantAccounts.ContainsKey(line.GlAccountId)) ||
                                !validRecoveryDirections ||
                                Math.Abs(recoveryLines.Sum(line => line.Debit) -
                                    recoveryLines.Sum(line => line.Credit)) > Tolerance)
                                invalidGrantSourceJournals = true;
                        }
                    }
                    var unpostedGrantActivity = await (from line in _db.JournalLines.AsNoTracking()
                        join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                        where line.GrantId.HasValue && grants.Contains(line.GrantId.Value) &&
                            journal.CompanyId == companyId && journal.EntryDate < endExclusive &&
                            journal.Status != JournalStatus.Posted && journal.Status != JournalStatus.Reversed
                        select line.Id).AnyAsync(ct);
                    var grantAttributionIds = taggedLines.Where(line => line.GrantId.HasValue)
                        .Select(line => line.GrantId!.Value).Distinct().ToList();
                    var validGrantIds = await _db.Grants.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && grantAttributionIds.Contains(x.Id))
                        .Select(x => x.Id).ToListAsync(ct);
                    var invalidGrantAttribution = taggedLines.Any(x =>
                        !x.GrantId.HasValue || !validGrantIds.Contains(x.GrantId.Value));
                    sub = taggedLines.Sum(x => x.BaseDebit - x.BaseCredit);
                    gl = await GlDebitBalanceAsync(companyId, accountIds, asOf, ct);
                    hasBlockingExceptions = grants.Count == 0 || unpostedGrantActivity ||
                        invalidGrantAttribution || invalidGrantSourceJournals || invalidGrantBudgetAccounts ||
                        (taggedLines.Count == 0 && budgetAccountIds.Count > 0);
                    basis = "Grant receipts, receivables, expenditure, recoveries and reversals are sourced from same-company grant-tagged posted/reversed journal lines and exact source links; approved grant-budget accounts are included in the GL comparison even where no grant-tagged activity exists. Untagged/manual movements on those shared accounts remain visible as differences. Draft journals, missing grant attribution and absent source activity against configured grant budgets block sign-off. Cash/receivable evidence and framework grant-recognition controls remain separately enforced by GrantService.";
                    if (unpostedGrantActivity)
                        basis += " Unposted grant-tagged journal activity exists.";
                    if (invalidGrantAttribution)
                        basis += " Grant journal attribution does not resolve to a grant owned by this company.";
                    if (invalidGrantBudgetAccounts)
                        basis += " One or more approved grant-budget GL accounts do not resolve to active company-owned ledger accounts.";
                    if (invalidGrantSourceJournals)
                        basis += " One or more grant receipt, expenditure, recovery or reversal source journals are unbalanced, lack exact source evidence, or do not reverse the original grant-tagged journal lines.";
                    break;
                }
                case "PublicSector":
                {
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var fundCentreIds = await _db.FundCentres.AsNoTracking()
                        .Where(x => x.CompanyId == companyId)
                        .Select(x => x.Id).ToListAsync(ct);
                    var approvedBudgetVersionIds = await _db.PublicSectorBudgetVersions.AsNoTracking()
                        .Where(x => x.CompanyId == companyId &&
                            x.Status == PublicSectorBudgetVersionStatus.Approved &&
                            x.PeriodStart < endExclusive)
                        .Select(x => x.Id).ToListAsync(ct);
                    var budgetAccountIds = await _db.PublicSectorBudgetVersionLines.AsNoTracking()
                        .Where(x => x.CompanyId == companyId &&
                            approvedBudgetVersionIds.Contains(x.BudgetVersionId) &&
                            fundCentreIds.Contains(x.FundCentreId))
                        .Select(x => x.GlAccountId).Distinct().ToListAsync(ct);
                    var taggedLines = await (from line in _db.JournalLines.AsNoTracking()
                        join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                        where line.FundCentreId.HasValue &&
                            journal.CompanyId == companyId && journal.EntryDate < endExclusive &&
                            (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                        select new { line.FundCentreId, line.GlAccountId, line.BaseDebit, line.BaseCredit }).ToListAsync(ct);
                    var accountIds = budgetAccountIds.Concat(taggedLines.Select(x => x.GlAccountId))
                        .Distinct().ToList();
                    var validPublicSectorAccounts = accountIds.Count == 0
                        ? new List<Guid>()
                        : await _db.GlAccounts.AsNoTracking().Where(x =>
                            x.CompanyId == companyId && x.IsActive && x.IsPostable &&
                            accountIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct);
                    var invalidPublicSectorAccountAttribution =
                        validPublicSectorAccounts.Count != accountIds.Count;
                    var unpostedFundActivity = await (from line in _db.JournalLines.AsNoTracking()
                        join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                        where line.FundCentreId.HasValue && fundCentreIds.Contains(line.FundCentreId.Value) &&
                            journal.CompanyId == companyId && journal.EntryDate < endExclusive &&
                            journal.Status != JournalStatus.Posted && journal.Status != JournalStatus.Reversed
                        select line.Id).AnyAsync(ct);
                    var commitments = await _db.Commitments.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && fundCentreIds.Contains(x.FundCentreId) &&
                            x.CommittedDate < endExclusive)
                        .ToListAsync(ct);
                    var commitmentIds = commitments.Select(x => x.Id).ToList();
                    var commitmentEvents = commitmentIds.Count == 0
                        ? new List<CommitmentLedgerEntry>()
                        : await _db.CommitmentLedgerEntries.AsNoTracking()
                            .Where(x => x.CompanyId == companyId && commitmentIds.Contains(x.CommitmentId) &&
                                x.OccurredAtUtc < endExclusive)
                            .OrderBy(x => x.Sequence).ToListAsync(ct);
                    var commitmentInvoices = commitmentIds.Count == 0
                        ? new List<ApInvoice>()
                        : await _db.ApInvoices.AsNoTracking().Where(x =>
                            x.CompanyId == companyId && x.CommitmentId.HasValue &&
                            commitmentIds.Contains(x.CommitmentId.Value) && x.InvoiceDate < endExclusive)
                            .ToListAsync(ct);
                    var commitmentInvoiceJournalIds = commitmentInvoices
                        .SelectMany(x => new[] { x.JournalEntryId, x.ReversalJournalEntryId })
                        .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
                    var commitmentInvoiceJournals = commitmentInvoiceJournalIds.Count == 0
                        ? new Dictionary<Guid, JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                            .Where(x => x.CompanyId == companyId && commitmentInvoiceJournalIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, ct);
                    var commitmentJournalAccountIds = commitmentInvoiceJournals.Values
                        .SelectMany(journal => journal.Lines).Select(line => line.GlAccountId)
                        .Distinct().ToList();
                    var validCommitmentJournalAccountIds = commitmentJournalAccountIds.Count == 0
                        ? new HashSet<Guid>()
                        : (await _db.GlAccounts.AsNoTracking().Where(account =>
                            account.CompanyId == companyId && account.IsActive && account.IsPostable &&
                            commitmentJournalAccountIds.Contains(account.Id))
                            .Select(account => account.Id).ToListAsync(ct)).ToHashSet();
                    var commitmentJournalPeriodIds = commitmentInvoiceJournals.Values
                        .Select(journal => journal.PeriodId).Distinct().ToList();
                    var commitmentJournalPeriods = commitmentJournalPeriodIds.Count == 0
                        ? new Dictionary<Guid, AccountingPeriod>()
                        : await _db.AccountingPeriods.AsNoTracking()
                            .Where(period => period.CompanyId == companyId &&
                                commitmentJournalPeriodIds.Contains(period.Id))
                            .ToDictionaryAsync(period => period.Id, ct);
                    bool HasValidCommitmentJournalPeriod(JournalEntry journal) =>
                        commitmentJournalPeriods.TryGetValue(journal.PeriodId, out var period) &&
                        journal.EntryDate.Date >= period.StartDate.Date &&
                        journal.EntryDate.Date <= period.EndDate.Date;
                    foreach (var commitment in commitments)
                    {
                        var events = commitmentEvents.Where(x => x.CommitmentId == commitment.Id).ToList();
                        var purchaseOrder = await _db.PurchaseOrders.AsNoTracking().FirstOrDefaultAsync(x =>
                            x.Id == commitment.PurchaseOrderId && x.CompanyId == companyId &&
                            x.FundCentreId == commitment.FundCentreId, ct);
                        var expectedOutstanding = commitment.Status == CommitmentStatus.Active
                            ? Math.Max(0m, commitment.Amount - commitment.RealisedAmount) : 0m;
                        var latest = events.LastOrDefault();
                        var ledgerSequenceValid = events.Count > 0 &&
                            events.Select((entry, index) => entry.Sequence == index + 1L).All(valid => valid);
                        var ledgerEvidenceValid = purchaseOrder != null && events.Count > 0;
                        decimal ledgerAmount = 0m;
                        decimal ledgerRealised = 0m;
                        decimal ledgerOutstanding = 0m;
                        DateTime? previousEventAt = null;
                        for (var index = 0; index < events.Count; index++)
                        {
                            var entry = events[index];
                            if (entry.ActorId == Guid.Empty || string.IsNullOrWhiteSpace(entry.Reason) ||
                                string.IsNullOrWhiteSpace(entry.SourceReference) ||
                                previousEventAt.HasValue && entry.OccurredAtUtc < previousEventAt.Value)
                                ledgerEvidenceValid = false;
                            previousEventAt = entry.OccurredAtUtc;

                            switch (entry.EventType)
                            {
                                case "OpeningBalance" when index == 0:
                                    ledgerAmount = entry.AmountDelta;
                                    ledgerRealised = entry.RealisedAmountDelta;
                                    ledgerOutstanding = entry.OutstandingAmount;
                                    ledgerEvidenceValid &= entry.SourceReference ==
                                        $"LEGACY-COMMITMENT:{commitment.Id:D}";
                                    break;
                                case "Created" when index == 0:
                                    ledgerAmount = entry.AmountDelta;
                                    ledgerRealised = entry.RealisedAmountDelta;
                                    ledgerOutstanding = entry.AmountDelta - entry.RealisedAmountDelta;
                                    ledgerEvidenceValid &= entry.AmountDelta > 0m &&
                                        entry.RealisedAmountDelta == 0m &&
                                        purchaseOrder != null && entry.SourceReference == purchaseOrder.PoNo;
                                    break;
                                case "Adjusted":
                                    ledgerAmount += entry.AmountDelta;
                                    ledgerOutstanding += entry.AmountDelta;
                                    ledgerEvidenceValid &= entry.AmountDelta != 0m &&
                                        entry.SourceReference.StartsWith("COMMITMENT-ADJUSTMENT:", StringComparison.Ordinal) &&
                                        entry.SourceReference.Length > "COMMITMENT-ADJUSTMENT:".Length &&
                                        entry.Reason.Contains("| Authority evidence:", StringComparison.Ordinal) &&
                                        entry.Reason.Split("| Authority evidence:", 2,
                                            StringSplitOptions.TrimEntries).LastOrDefault() is { Length: > 0 };
                                    break;
                                case "Realised":
                                    ledgerRealised += entry.RealisedAmountDelta;
                                    ledgerOutstanding -= entry.RealisedAmountDelta;
                                    ledgerEvidenceValid &= entry.AmountDelta == 0m &&
                                        entry.RealisedAmountDelta > 0m &&
                                        entry.SourceReference.StartsWith("AP:", StringComparison.Ordinal);
                                    break;
                                case "RealisationReversed":
                                    ledgerRealised += entry.RealisedAmountDelta;
                                    ledgerOutstanding -= entry.RealisedAmountDelta;
                                    ledgerEvidenceValid &= entry.AmountDelta == 0m &&
                                        entry.RealisedAmountDelta < 0m &&
                                        entry.SourceReference.StartsWith("AP:", StringComparison.Ordinal);
                                    break;
                                case "Released":
                                case "Cancelled":
                                    ledgerOutstanding = 0m;
                                    ledgerEvidenceValid &= entry.AmountDelta == 0m &&
                                        entry.RealisedAmountDelta == 0m &&
                                        purchaseOrder != null &&
                                        entry.SourceReference == purchaseOrder.Id.ToString("D");
                                    break;
                                default:
                                    ledgerEvidenceValid = false;
                                    break;
                            }

                            if (Math.Abs(entry.OutstandingAmount - ledgerOutstanding) > Tolerance ||
                                ledgerAmount < -Tolerance || ledgerRealised < -Tolerance ||
                                ledgerRealised - ledgerAmount > Tolerance ||
                                ledgerOutstanding < -Tolerance)
                                ledgerEvidenceValid = false;
                        }
                        if (commitment.Status == CommitmentStatus.Active &&
                                latest?.EventType is "Released" or "Cancelled" ||
                            commitment.Status != CommitmentStatus.Active &&
                                latest?.EventType is not ("Released" or "Cancelled"))
                            ledgerEvidenceValid = false;
                        if (!ledgerSequenceValid || !ledgerEvidenceValid ||
                            Math.Abs(ledgerAmount - commitment.Amount) > Tolerance ||
                            Math.Abs(ledgerRealised - commitment.RealisedAmount) > Tolerance ||
                            Math.Abs(ledgerOutstanding - expectedOutstanding) > Tolerance ||
                            latest == null ||
                            Math.Abs(latest.OutstandingAmount - expectedOutstanding) > Tolerance ||
                            Math.Abs(events.Sum(x => x.RealisedAmountDelta) - commitment.RealisedAmount) > Tolerance)
                            hasBlockingExceptions = true;

                        var invoicesForCommitment = commitmentInvoices
                            .Where(x => x.CommitmentId == commitment.Id).ToList();
                        var activeInvoices = invoicesForCommitment.Where(x =>
                            x.Status == InvoiceStatus.Posted || x.Status == InvoiceStatus.Partial ||
                            x.Status == InvoiceStatus.Paid).ToList();
                        var reversedInvoices = invoicesForCommitment.Where(x =>
                            x.Status == InvoiceStatus.Cancelled && x.JournalEntryId.HasValue).ToList();
                        decimal postedInvoiceAmount = 0m;
                        foreach (var invoice in activeInvoices)
                        {
                            var invoiceAmount = Math.Round(invoice.Subtotal * invoice.ExchangeRate, 2,
                                MidpointRounding.AwayFromZero);
                            postedInvoiceAmount += invoiceAmount;
                            var exactInvoiceJournal = invoice.JournalEntryId.HasValue &&
                                commitmentInvoiceJournals.TryGetValue(invoice.JournalEntryId.Value, out var invoiceJournal) &&
                                invoiceJournal.CompanyId == companyId &&
                                invoiceJournal.Source == JournalSource.AP &&
                                invoiceJournal.Status == JournalStatus.Posted &&
                                !invoiceJournal.ReversalOfId.HasValue &&
                                invoiceJournal.Reference == invoice.InvoiceNo &&
                                invoiceJournal.EntryDate.Date == invoice.InvoiceDate.Date &&
                                HasValidCommitmentJournalPeriod(invoiceJournal) &&
                                invoiceJournal.Lines.All(line => validCommitmentJournalAccountIds.Contains(line.GlAccountId)) &&
                                HasExactFundCentreInvoiceMovement(invoiceJournal, commitment.FundCentreId,
                                    invoice, invoiceAmount);
                            if (invoice.PurchaseOrderId != commitment.PurchaseOrderId ||
                                invoice.FundCentreId != commitment.FundCentreId ||
                                !invoice.JournalEntryId.HasValue || !exactInvoiceJournal)
                                hasBlockingExceptions = true;

                            var sourceReference = $"AP:{invoice.InvoiceNo}:{invoice.Id:D}";
                            var realisationEvents = events.Where(x => x.EventType == "Realised" &&
                                x.SourceReference == sourceReference).ToList();
                            if (realisationEvents.Count != 1 ||
                                Math.Abs(realisationEvents.Sum(x => x.RealisedAmountDelta) - invoiceAmount) > Tolerance ||
                                events.Any(x => x.EventType == "RealisationReversed" && x.SourceReference == sourceReference))
                                hasBlockingExceptions = true;
                        }
                        foreach (var invoice in reversedInvoices)
                        {
                            var sourceReference = $"AP:{invoice.InvoiceNo}:{invoice.Id:D}";
                            var originalAmount = Math.Round(invoice.Subtotal * invoice.ExchangeRate, 2,
                                MidpointRounding.AwayFromZero);
                            var originalEvent = events.Where(x => x.EventType == "Realised" &&
                                x.SourceReference == sourceReference).ToList();
                            var reversalEvents = events.Where(x => x.EventType == "RealisationReversed" &&
                                x.SourceReference == sourceReference).ToList();
                            JournalEntry? originalJournal = null;
                            var originalValid = invoice.JournalEntryId.HasValue &&
                                commitmentInvoiceJournals.TryGetValue(invoice.JournalEntryId.Value, out originalJournal) &&
                                originalJournal.CompanyId == companyId &&
                                originalJournal.Source == JournalSource.AP &&
                                originalJournal.Status == JournalStatus.Reversed &&
                                !originalJournal.ReversalOfId.HasValue &&
                                originalJournal.Reference == invoice.InvoiceNo &&
                                originalJournal.EntryDate.Date == invoice.InvoiceDate.Date &&
                                HasValidCommitmentJournalPeriod(originalJournal) &&
                                invoice.ReversedAtUtc.HasValue && invoice.ReversedBy.HasValue &&
                                !string.IsNullOrWhiteSpace(invoice.ReversalReason) &&
                                originalJournal.Lines.All(line => validCommitmentJournalAccountIds.Contains(line.GlAccountId)) &&
                                HasExactFundCentreInvoiceMovement(originalJournal, commitment.FundCentreId,
                                    invoice, originalAmount);
                            JournalEntry? reversalJournal = null;
                            var reversalValid = originalValid && invoice.ReversalJournalEntryId.HasValue &&
                                commitmentInvoiceJournals.TryGetValue(invoice.ReversalJournalEntryId.Value, out reversalJournal) &&
                                reversalJournal.CompanyId == companyId &&
                                reversalJournal.Source == JournalSource.AP &&
                                reversalJournal.Status == JournalStatus.Posted &&
                                reversalJournal.ReversalOfId == invoice.JournalEntryId &&
                                reversalJournal.Reference == invoice.InvoiceNo &&
                                HasValidCommitmentJournalPeriod(reversalJournal) &&
                                reversalJournal.Lines.All(line => validCommitmentJournalAccountIds.Contains(line.GlAccountId)) &&
                                JournalReversesExactly(originalJournal!, reversalJournal);
                            if (invoice.PurchaseOrderId != commitment.PurchaseOrderId ||
                                invoice.FundCentreId != commitment.FundCentreId ||
                                !originalValid || !reversalValid || originalEvent.Count != 1 ||
                                reversalEvents.Count != 1 ||
                                Math.Abs(originalEvent.Sum(x => x.RealisedAmountDelta) - originalAmount) > Tolerance ||
                                Math.Abs(reversalEvents.Sum(x => x.RealisedAmountDelta) + originalAmount) > Tolerance)
                                hasBlockingExceptions = true;
                        }
                        var apRealisationEvents = events.Where(x =>
                            (x.EventType == "Realised" || x.EventType == "RealisationReversed") &&
                            x.SourceReference.StartsWith("AP:", StringComparison.Ordinal)).ToList();
                        if (apRealisationEvents.Any(x =>
                            !invoicesForCommitment.Any(invoice =>
                                x.SourceReference == $"AP:{invoice.InvoiceNo}:{invoice.Id:D}")) ||
                            Math.Abs(postedInvoiceAmount - commitment.RealisedAmount) > Tolerance)
                            hasBlockingExceptions = true;
                    }
                    var fundAttributionIds = taggedLines.Where(line => line.FundCentreId.HasValue)
                        .Select(line => line.FundCentreId!.Value).Distinct().ToList();
                    var validFundCentreIds = await _db.FundCentres.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && fundAttributionIds.Contains(x.Id))
                        .Select(x => x.Id).ToListAsync(ct);
                    var invalidFundAttribution = taggedLines.Any(x =>
                        !x.FundCentreId.HasValue || !validFundCentreIds.Contains(x.FundCentreId.Value));
                    sub = taggedLines.Sum(x => x.BaseDebit - x.BaseCredit);
                    gl = await GlDebitBalanceAsync(companyId, validPublicSectorAccounts, asOf, ct);
                    hasBlockingExceptions = hasBlockingExceptions || unpostedFundActivity || invalidFundAttribution ||
                        invalidPublicSectorAccountAttribution ||
                        (fundCentreIds.Count > 0 && taggedLines.Count == 0 && budgetAccountIds.Count > 0);
                    basis = "Appropriation/fund-centre expenditure is reconstructed from fund-centre-tagged posted/reversed GL lines and compared with complete same-company GL balances on approved budget accounts. Active procurement commitments are independently checked against append-only ledger closing balances, realised movements, same-company purchase-order/fund-centre links and posted AP invoice journals with one-to-one realisation evidence; encumbrances are not misrepresented as GAAP GL liabilities. Untagged/manual movements, unposted activity, invalid fund references and broken commitment evidence block sign-off.";
                    if (commitments.Count > 0)
                        basis += $" {commitments.Count} commitment(s) were checked against the append-only commitment ledger.";
                    if (unpostedFundActivity)
                        basis += " Unposted fund-centre journal activity exists.";
                    if (invalidFundAttribution)
                        basis += " Fund-centre journal attribution does not resolve to a fund centre owned by this company.";
                    if (invalidPublicSectorAccountAttribution)
                        basis += " One or more approved budget or fund-tagged journal accounts are inactive, non-postable, or not owned by this company.";
                    break;
                }
                case "Bank":
                {
                    var banks = await _db.BankAccounts.AsNoTracking()
                        .Where(bank => bank.CompanyId == companyId)
                        .OrderBy(bank => bank.Id)
                        .ToListAsync(ct);
                    var duplicateControlAccounts = banks.GroupBy(bank => bank.GlAccountId)
                        .Where(group => group.Count() > 1).Select(group => group.Key).ToList();
                    if (duplicateControlAccounts.Count > 0)
                    {
                        hasBlockingExceptions = true;
                    }

                    var bankIssues = new List<string>();
                    sub = 0m;
                    gl = 0m;
                    foreach (var bank in banks)
                    {
                        var certificates = await _db.BankReconciliations.AsNoTracking()
                            .Where(reconciliation => reconciliation.CompanyId == companyId &&
                                reconciliation.BankAccountId == bank.Id &&
                                reconciliation.StatementDate == asOf.Date &&
                                reconciliation.Status == "Certified")
                            .OrderByDescending(reconciliation => reconciliation.CertifiedAt)
                            .ToListAsync(ct);
                        if (certificates.Count != 1)
                        {
                            bankIssues.Add($"{bank.Name}: expected exactly one certified bank reconciliation for {asOf:yyyy-MM-dd}, found {certificates.Count}.");
                            hasBlockingExceptions = true;
                        }

                        decimal bookBalance;
                        try
                        {
                            bookBalance = await BankBookBalanceAsync(companyId, bank, asOf, ct);
                        }
                        catch (InvalidOperationException exception)
                        {
                            bankIssues.Add($"{bank.Name}: {exception.Message}");
                            hasBlockingExceptions = true;
                            continue;
                        }

                        gl += bookBalance;
                        if (certificates.Count != 1)
                            continue;

                        var certificate = certificates[0];
                        sub += certificate.BookBalance;
                        if (!certificate.PreparedBy.HasValue || !certificate.ReviewedBy.HasValue ||
                            certificate.PreparedBy == certificate.ReviewedBy ||
                            !certificate.CertifiedAt.HasValue)
                        {
                            bankIssues.Add($"{bank.Name}: certified reconciliation lacks independent preparer/reviewer evidence.");
                            hasBlockingExceptions = true;
                        }
                        if (Math.Abs(certificate.BookBalance - bookBalance) > Tolerance)
                        {
                            bankIssues.Add($"{bank.Name}: certified book balance {certificate.BookBalance:N2} no longer agrees with the posted GL balance {bookBalance:N2}.");
                            hasBlockingExceptions = true;
                        }

                        var unmatchedTransactions = await _db.BankTransactions.AsNoTracking()
                            .Where(transaction => transaction.CompanyId == companyId &&
                                transaction.BankAccountId == bank.Id &&
                                (!transaction.IsReconciled || !transaction.MatchedStatementLineHash.HasValue) &&
                                transaction.TransactionDate < ReportingDates.EndExclusive(asOf))
                            .ToListAsync(ct);
                        var unmatchedNet = BankReconciliationOutstandingAdjustment(unmatchedTransactions);
                        if (Math.Abs(unmatchedNet - certificate.UnreconciledItemsTotal) > Tolerance)
                        {
                            bankIssues.Add($"{bank.Name}: unreconciled cashbook items changed after the certified reconciliation.");
                            hasBlockingExceptions = true;
                        }

                        var recalculatedDifference = Math.Round(
                            certificate.StatementBalance - (bookBalance + unmatchedNet), 2);
                        if (Math.Abs(certificate.Difference) > Tolerance)
                        {
                            bankIssues.Add($"{bank.Name}: certified statement-to-book reconciliation retains an unexplained difference of {certificate.Difference:N2}; reviewer notes do not resolve it.");
                            hasBlockingExceptions = true;
                        }
                        if (Math.Abs(recalculatedDifference - certificate.Difference) > Tolerance)
                        {
                            bankIssues.Add($"{bank.Name}: statement-to-book reconciliation changed after certification.");
                            hasBlockingExceptions = true;
                        }
                    }

                    basis = $"Certified bank reconciliation book balances against independently recomputed same-company posted GL control balances; bank accounts assessed: {banks.Count}; duplicate bank control-account mappings: {duplicateControlAccounts.Count}. Historical dates require a certified reconciliation for the exact as-of date; current register balances are not used as historical evidence.";
                    if (bankIssues.Count > 0)
                        basis += " Bank evidence exceptions: " + string.Join(" | ", bankIssues.Take(16));
                    break;
                }
                case "Procurement":
                {
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var purchaseOrderIds = await _db.PurchaseOrders.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && x.IssueDate < endExclusive &&
                            x.Status != PurchaseOrderStatus.Draft)
                        .OrderBy(x => x.IssueDate).ThenBy(x => x.PoNo)
                        .Select(x => x.Id).ToListAsync(ct);
                    if (_supplyChain == null)
                    {
                        sub = 0m; gl = 0m; hasBlockingExceptions = true;
                        basis = "Procurement reconciliation is blocked because the purchase-order/GRN/AP/credit-note/commitment lifecycle service is unavailable.";
                        break;
                    }
                    var procurementRuns = new List<ProcurementLifecycleReconciliation>();
                    foreach (var purchaseOrderId in purchaseOrderIds)
                        procurementRuns.Add(await _supplyChain.GetProcurementLifecycleReconciliationAsync(companyId, purchaseOrderId, ct));
                    sub = procurementRuns.Sum(x => x.GoodsReceivedAmount);
                    gl = procurementRuns.Sum(x => x.InventoryReceiptJournalAmount);
                    var procurementExceptions = procurementRuns.SelectMany(x => x.Exceptions).ToList();
                    hasBlockingExceptions = procurementRuns.Any(x => !x.Reconciled) || procurementExceptions.Count > 0;
                    basis = $"Cross-module PO/GRN/inventory movement/GRNI/AP invoice/supplier credit-note/payment/commitment reconciliation; purchase orders assessed: {procurementRuns.Count}; fully reconciled: {procurementRuns.Count(x => x.Reconciled)}; open accruals: {procurementRuns.Sum(x => x.OpenAccrualAmount):0.00}; commitment outstanding: {procurementRuns.Sum(x => x.CommitmentOutstandingAmount):0.00}; receipt subledger vs posted inventory journals.";
                    if (procurementExceptions.Count > 0)
                        basis += " Source exceptions: " + string.Join(" | ", procurementExceptions.Take(16));
                    if (asOf.Date < DateTime.UtcNow.Date && procurementRuns.Count > 0)
                    {
                        hasBlockingExceptions = true;
                        basis += " Historical procurement lifecycle state is not reconstructed from dated source snapshots; current PO/GRN/AP/commitment states cannot certify a prior as-of date.";
                    }
                    break;
                }
                case "Manufacturing":
                {
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    var workOrderIds = await _db.WorkOrders.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && x.CreatedAt < endExclusive && x.Status != WorkOrderStatus.Draft)
                        .OrderBy(x => x.CreatedAt).ThenBy(x => x.WoNo)
                        .Select(x => x.Id).ToListAsync(ct);
                    if (_manufacturing == null)
                    {
                        sub = 0m; gl = 0m; hasBlockingExceptions = true;
                        basis = "Manufacturing reconciliation is blocked because the work-order WIP source-to-ledger service is unavailable.";
                        break;
                    }
                    var wipRuns = new List<WorkOrderWipReconciliation>();
                    foreach (var workOrderId in workOrderIds)
                        wipRuns.Add(await _manufacturing.GetWipReconciliationAsync(companyId, workOrderId, ct));
                    sub = wipRuns.Sum(x => x.ExpectedWip);
                    gl = wipRuns.Sum(x => x.LedgerWip);
                    var wipExceptions = wipRuns.SelectMany(x => x.Exceptions).ToList();
                    hasBlockingExceptions = wipRuns.Any(x => !x.Reconciled) || wipExceptions.Count > 0;
                    basis = $"Manufacturing source-to-ledger roll-forward across material issues, finished-goods receipts, labour/overhead absorption, scrap, rework, routing inspections and standard-cost variance; work orders assessed: {wipRuns.Count}; fully reconciled: {wipRuns.Count(x => x.Reconciled)}.";
                    if (wipExceptions.Count > 0)
                        basis += " WIP source exceptions: " + string.Join(" | ", wipExceptions.Take(16));
                    if (asOf.Date < DateTime.UtcNow.Date && wipRuns.Count > 0)
                    {
                        hasBlockingExceptions = true;
                        basis += " Historical WIP is not reconstructed from dated work-order snapshots; current WIP state cannot certify a prior as-of date.";
                    }
                    break;
                }
                case "Tax":
                {
                    var endExclusive = ReportingDates.EndExclusive(asOf);
                    // Include every approved mapping effective by the as-of date. An expired
                    // mapping may still carry a balance and must remain in the bridge.
                    var mappings = await _db.TaxAccountMappings
                        .Where(x => x.CompanyId == companyId && x.Status == TaxConfigurationStatus.Approved &&
                            x.EffectiveFrom < endExclusive)
                        .ToListAsync(ct);
                    var accountPurposes = mappings.GroupBy(x => x.GlAccountId)
                        .ToDictionary(g => g.Key, g => g.Select(x => x.Purpose).Distinct().ToArray());
                    var accountIds = accountPurposes.Keys.ToList();
                    var accounts = await _db.GlAccounts.Where(x => x.CompanyId == companyId && accountIds.Contains(x.Id))
                        .Select(x => new { x.Id, x.Type, x.IsActive }).ToListAsync(ct);
                    var expectedAccountCount = accountIds.Count;
                    var invalidPurpose = mappings.Any(x => x.Purpose is not ("AR-VAT-OUTPUT" or "AP-VAT-INPUT" or "AP-WHT-PAYABLE"));
                    var conflictingPurpose = accountPurposes.Values.Any(x => x.Length != 1);
                    var invalidAccounts = accounts.Count != expectedAccountCount || accounts.Any(x => !x.IsActive ||
                        (accountPurposes[x.Id][0] == "AP-VAT-INPUT" ? x.Type != GlAccountType.Asset : x.Type != GlAccountType.Liability));
                    hasBlockingExceptions = mappings.Count == 0 || invalidPurpose || conflictingPurpose || invalidAccounts;
                    if (hasBlockingExceptions)
                    {
                        sub = 0m;
                        gl = 0m;
                        basis = "Tax reconciliation is blocked: approved effective-dated VAT/WHT control-account mappings are missing, conflicting, inactive, invalid or outside the authenticated company.";
                        break;
                    }

                    var mappingIds = mappings.Select(x => x.Id).ToList();
                    var componentEvidence = await (from component in _db.InvoiceTaxComponents.AsNoTracking()
                        join journal in _db.JournalEntries.AsNoTracking() on component.JournalEntryId equals journal.Id
                        join line in _db.JournalLines.AsNoTracking() on component.JournalLineId equals line.Id
                        where component.CompanyId == companyId && mappingIds.Contains(component.TaxAccountMappingId) &&
                            journal.CompanyId == companyId && line.JournalEntryId == journal.Id &&
                            line.GlAccountId == component.GlAccountId &&
                            (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                            journal.EntryDate < endExclusive
                        select new
                        {
                            ComponentId = component.Id, component.InvoiceKind, component.InvoiceId, component.TaxAccountMappingId,
                            component.MappingVersionNumber, component.TaxCodeId, component.TaxType,
                            component.GlAccountId, component.JournalEntryId, component.JournalLineId,
                            component.Amount, JournalDate = journal.EntryDate
                        }).ToListAsync(ct);
                    // An inner join alone would silently drop an immutable component whose
                    // journal or exact journal-line link is missing. Compare every component
                    // due by the reporting date with the independently resolved evidence set.
                    var allTaxComponents = await _db.InvoiceTaxComponents.AsNoTracking()
                        .Where(component => component.CompanyId == companyId &&
                            mappingIds.Contains(component.TaxAccountMappingId))
                        .ToListAsync(ct);
                    var componentJournalIds = allTaxComponents.Select(component => component.JournalEntryId)
                        .Distinct().ToList();
                    var componentJournalDates = componentJournalIds.Count == 0
                        ? new Dictionary<Guid, DateTime>()
                        : await _db.JournalEntries.AsNoTracking()
                            .Where(journal => journal.CompanyId == companyId &&
                                componentJournalIds.Contains(journal.Id))
                            .Select(journal => new { journal.Id, journal.EntryDate })
                            .ToDictionaryAsync(journal => journal.Id, journal => journal.EntryDate, ct);
                    var componentsDue = allTaxComponents.Where(component =>
                        !componentJournalDates.TryGetValue(component.JournalEntryId, out var journalDate) ||
                        journalDate < endExclusive).ToList();
                    var evidencedComponentIds = componentEvidence.Select(component => component.ComponentId).ToHashSet();
                    var invalidTaxSourceEvidence = componentsDue.Count != evidencedComponentIds.Count ||
                        componentsDue.Any(component => !evidencedComponentIds.Contains(component.Id)) ||
                        componentEvidence.Any(component =>
                    {
                        var mapping = mappings.SingleOrDefault(x => x.Id == component.TaxAccountMappingId);
                        return mapping == null || mapping.VersionNumber != component.MappingVersionNumber ||
                            mapping.GlAccountId != component.GlAccountId || mapping.TaxCodeId != component.TaxCodeId ||
                            mapping.TaxType != component.TaxType ||
                            component.JournalDate < mapping.EffectiveFrom ||
                            (mapping.EffectiveTo.HasValue && component.JournalDate >= mapping.EffectiveTo.Value) ||
                            component.InvoiceKind is not ("AR" or "AP");
                    });
                    var arSourceIds = componentEvidence.Where(x => x.InvoiceKind == "AR")
                        .Select(x => x.InvoiceId).Distinct().ToList();
                    var apSourceIds = componentEvidence.Where(x => x.InvoiceKind == "AP")
                        .Select(x => x.InvoiceId).Distinct().ToList();
                    var arSourceJournals = arSourceIds.Count == 0
                        ? new Dictionary<Guid, Guid?>()
                        : await _db.ArInvoices.AsNoTracking().Where(x => x.CompanyId == companyId && arSourceIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, x => x.JournalEntryId, ct);
                    var apSourceJournals = apSourceIds.Count == 0
                        ? new Dictionary<Guid, Guid?>()
                        : await _db.ApInvoices.AsNoTracking().Where(x => x.CompanyId == companyId && apSourceIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, x => x.JournalEntryId, ct);
                    invalidTaxSourceEvidence |= componentEvidence.Any(component =>
                        component.InvoiceKind == "AR"
                            ? !arSourceJournals.TryGetValue(component.InvoiceId, out var arJournalId) ||
                              arJournalId != component.JournalEntryId
                            : component.InvoiceKind == "AP"
                                ? !apSourceJournals.TryGetValue(component.InvoiceId, out var apJournalId) ||
                                  apJournalId != component.JournalEntryId
                                : true);
                    if (invalidTaxSourceEvidence)
                    {
                        sub = 0m;
                        gl = 0m;
                        hasBlockingExceptions = true;
                        basis = "Tax reconciliation is blocked: one or more immutable invoice tax components do not resolve to the exact same-company source invoice, approved mapping version, effective period and posted journal.";
                        break;
                    }

                    var componentLines = await (from component in _db.InvoiceTaxComponents
                        join journal in _db.JournalEntries on component.JournalEntryId equals journal.Id
                        join line in _db.JournalLines on component.JournalLineId equals line.Id
                        where component.CompanyId == companyId && mappingIds.Contains(component.TaxAccountMappingId) &&
                            journal.CompanyId == companyId && line.JournalEntryId == journal.Id &&
                            line.GlAccountId == component.GlAccountId &&
                            (journal.Status == JournalStatus.Posted ||
                             (journal.Status == JournalStatus.Reversed &&
                              !_db.JournalEntries.Any(reversal => reversal.CompanyId == companyId &&
                                  reversal.ReversalOfId == journal.Id &&
                                  reversal.Status == JournalStatus.Posted &&
                                  reversal.EntryDate < endExclusive))) &&
                            journal.EntryDate < endExclusive
                        select new { component.GlAccountId, line.BaseDebit, line.BaseCredit }).ToListAsync(ct);
                    var glRows = await (from line in _db.JournalLines
                        join journal in _db.JournalEntries on line.JournalEntryId equals journal.Id
                        where journal.CompanyId == companyId && accountIds.Contains(line.GlAccountId) &&
                            (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                            journal.EntryDate < endExclusive
                        group line by line.GlAccountId into g
                        select new { AccountId = g.Key,
                            Debit = g.Sum(x => x.BaseDebit), Credit = g.Sum(x => x.BaseCredit) })
                        .ToListAsync(ct);
                    var componentRows = componentLines.GroupBy(x => x.GlAccountId)
                        .ToDictionary(g => g.Key, g => new
                        {
                            Debit = g.Sum(x => x.BaseDebit),
                            Credit = g.Sum(x => x.BaseCredit)
                        });
                    var glByAccount = glRows.ToDictionary(x => x.AccountId);
                    sub = 0m;
                    gl = 0m;
                    foreach (var accountId in accountIds)
                    {
                        var purpose = accountPurposes[accountId][0];
                        var sign = purpose == "AP-VAT-INPUT" ? 1m : -1m;
                        var component = componentRows.GetValueOrDefault(accountId);
                        var ledger = glByAccount.GetValueOrDefault(accountId);
                        sub += sign * ((component?.Debit ?? 0m) - (component?.Credit ?? 0m));
                        gl += sign * ((ledger?.Debit ?? 0m) - (ledger?.Credit ?? 0m));
                    }
                    var postedArCreditNotes = await _db.ArCreditNotes.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && x.Status == "Posted")
                        .ToListAsync(ct);
                    var creditInvoiceIds = postedArCreditNotes.Select(x => x.ArInvoiceId).Distinct().ToList();
                    var creditInvoices = creditInvoiceIds.Count == 0
                        ? new Dictionary<Guid, ArInvoice>()
                        : await _db.ArInvoices.AsNoTracking()
                            .Where(x => x.CompanyId == companyId && creditInvoiceIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, ct);
                    var creditJournalIds = postedArCreditNotes.Where(x => x.JournalEntryId.HasValue)
                        .Select(x => x.JournalEntryId!.Value)
                        .Concat(creditInvoices.Values.Where(x => x.JournalEntryId.HasValue)
                            .Select(x => x.JournalEntryId!.Value))
                        .Distinct().ToList();
                    var creditJournals = creditJournalIds.Count == 0
                        ? new Dictionary<Guid, JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                            .Where(x => x.CompanyId == companyId && creditJournalIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, ct);
                    var creditNoteJournalIds = postedArCreditNotes.Where(x => x.JournalEntryId.HasValue)
                        .Select(x => x.JournalEntryId!.Value).Distinct().ToList();
                    var creditNoteReversals = creditNoteJournalIds.Count == 0
                        ? new List<JournalEntry>()
                        : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                            .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                                creditNoteJournalIds.Contains(x.ReversalOfId.Value) &&
                                x.Status == JournalStatus.Posted)
                            .ToListAsync(ct);
                    var reversalsByCreditNote = creditNoteReversals
                        .GroupBy(x => x.ReversalOfId!.Value)
                        .ToDictionary(x => x.Key, x => x.ToList());
                    var creditNoteAccountIds = postedArCreditNotes.SelectMany(note => new[]
                        {
                            note.RevenueReversalAccountId, note.ArControlAccountId, note.VatOutputAccountId
                        })
                        .Concat(creditInvoices.Values.Select(invoice => invoice.VatOutputAccountId))
                        .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
                    var creditNoteAccounts = creditNoteAccountIds.Count == 0
                        ? new Dictionary<Guid, GlAccount>()
                        : await _db.GlAccounts.AsNoTracking()
                            .Where(x => x.CompanyId == companyId && creditNoteAccountIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, ct);
                    var creditNoteTaxExceptions = new List<string>();
                    decimal creditNoteVatMovement = 0m;
                    var duplicateCreditNoteJournals = postedArCreditNotes
                        .Where(note => note.JournalEntryId.HasValue)
                        .GroupBy(note => note.JournalEntryId!.Value)
                        .Any(group => group.Count() != 1);

                    foreach (var creditNote in postedArCreditNotes)
                    {
                        if (!creditInvoices.TryGetValue(creditNote.ArInvoiceId, out var sourceInvoice) ||
                            !sourceInvoice.JournalEntryId.HasValue ||
                            !creditJournals.TryGetValue(sourceInvoice.JournalEntryId.Value, out var originalJournal) ||
                            !creditNote.JournalEntryId.HasValue ||
                            !creditJournals.TryGetValue(creditNote.JournalEntryId.Value, out var creditJournal))
                        {
                            creditNoteTaxExceptions.Add(
                                $"AR credit note {creditNote.CreditNoteNo} has missing same-company invoice or journal evidence.");
                            continue;
                        }

                        // The credit note's posted journal date, not its mutable status date,
                        // determines whether its VAT movement belongs in this as-of balance.
                        if (creditJournal.EntryDate >= endExclusive)
                            continue;

                        var creditVat = sourceInvoice.Total > 0m && sourceInvoice.VatAmount > 0m &&
                            creditNote.Amount > 0m && creditNote.Amount <= sourceInvoice.Total
                            ? Math.Round(creditNote.Amount * sourceInvoice.VatAmount /
                                sourceInvoice.Total, 2, MidpointRounding.ToEven)
                            : 0m;
                        var originalTaxComponents = componentEvidence.Where(component =>
                            component.InvoiceKind == "AR" && component.InvoiceId == sourceInvoice.Id &&
                            component.JournalEntryId == originalJournal.Id).ToList();
                        var originalVatEvidenceComplete = sourceInvoice.VatAmount == 0m ||
                            (sourceInvoice.VatOutputAccountId.HasValue &&
                             originalTaxComponents.Count > 0 &&
                             Math.Abs(originalTaxComponents.Sum(component => component.Amount) -
                                sourceInvoice.VatAmount) <= Tolerance &&
                             originalTaxComponents.All(component =>
                                component.GlAccountId == sourceInvoice.VatOutputAccountId.Value));
                        var hasValidAccounts =
                            creditNote.RevenueReversalAccountId.HasValue &&
                            creditNote.ArControlAccountId.HasValue &&
                            creditNoteAccounts.TryGetValue(creditNote.RevenueReversalAccountId.Value, out var revenueAccount) &&
                            revenueAccount.IsActive && revenueAccount.IsPostable &&
                            revenueAccount.Type == GlAccountType.Income &&
                            creditNoteAccounts.TryGetValue(creditNote.ArControlAccountId.Value, out var receivableAccount) &&
                            receivableAccount.IsActive && receivableAccount.IsPostable &&
                            receivableAccount.Type == GlAccountType.Asset &&
                            (creditVat == 0m ||
                             (creditNote.VatOutputAccountId.HasValue &&
                              creditNote.VatOutputAccountId == sourceInvoice.VatOutputAccountId &&
                              creditNoteAccounts.TryGetValue(creditNote.VatOutputAccountId.Value, out var vatAccount) &&
                              vatAccount.IsActive && vatAccount.IsPostable &&
                              vatAccount.Type == GlAccountType.Liability &&
                              accountPurposes.TryGetValue(vatAccount.Id, out var vatPurposes) &&
                              vatPurposes.Contains("AR-VAT-OUTPUT", StringComparer.Ordinal)));

                        var expectedLineCount = creditVat > 0m ? 3 : 2;
                        bool ExactCreditNoteLine(Guid accountId, decimal debit, decimal credit)
                        {
                            var matches = creditJournal.Lines.Where(line =>
                                line.GlAccountId == accountId && line.Debit == debit && line.Credit == credit &&
                                string.Equals(line.Currency, sourceInvoice.Currency, StringComparison.OrdinalIgnoreCase) &&
                                line.ExchangeRate == sourceInvoice.ExchangeRate &&
                                line.ExchangeRate > 0m &&
                                Math.Abs(line.BaseDebit - debit * line.ExchangeRate) <= Tolerance &&
                                Math.Abs(line.BaseCredit - credit * line.ExchangeRate) <= Tolerance).ToList();
                            return matches.Count == 1;
                        }

                        var netCredit = creditNote.Amount - creditVat;
                        var exactCreditNoteJournal =
                            creditJournal.Lines.Count == expectedLineCount &&
                            IsBalancedPostedSourceJournal(creditJournal) &&
                            creditJournal.Source == JournalSource.AR &&
                            creditJournal.Reference == creditNote.CreditNoteNo &&
                            !creditJournal.ReversalOfId.HasValue &&
                            creditJournal.EntryDate.Date >= sourceInvoice.InvoiceDate.Date &&
                            ExactCreditNoteLine(creditNote.RevenueReversalAccountId ?? Guid.Empty, netCredit, 0m) &&
                            (creditVat == 0m ||
                             ExactCreditNoteLine(creditNote.VatOutputAccountId ?? Guid.Empty, creditVat, 0m)) &&
                            ExactCreditNoteLine(creditNote.ArControlAccountId ?? Guid.Empty, 0m, creditNote.Amount);
                        var exactOriginalJournal =
                            originalJournal.Source == JournalSource.AR &&
                            originalJournal.Status == JournalStatus.Posted &&
                            originalJournal.Reference == sourceInvoice.InvoiceNo &&
                            originalJournal.EntryDate.Date == sourceInvoice.InvoiceDate.Date &&
                            sourceInvoice.Status is not (InvoiceStatus.Draft or InvoiceStatus.Cancelled) &&
                            originalVatEvidenceComplete;
                        var validCreditNote =
                            !duplicateCreditNoteJournals &&
                            creditNote.CustomerId == sourceInvoice.CustomerId &&
                            sourceInvoice.Total > 0m && sourceInvoice.VatAmount >= 0m &&
                            sourceInvoice.ExchangeRate > 0m &&
                            creditNote.Amount > 0m && creditNote.Amount <= sourceInvoice.Total &&
                            hasValidAccounts && exactOriginalJournal && exactCreditNoteJournal;

                        if (!validCreditNote)
                        {
                            creditNoteTaxExceptions.Add(
                                $"AR credit note {creditNote.CreditNoteNo} has invalid source invoice, approved VAT mapping, account, amount or exact posted journal-line evidence.");
                            continue;
                        }

                        var reversalList = reversalsByCreditNote.GetValueOrDefault(creditJournal.Id) ??
                            new List<JournalEntry>();
                        var creditNoteIsReversedAtAsOf = false;
                        if (creditJournal.Status == JournalStatus.Reversed)
                        {
                            if (reversalList.Count != 1 ||
                                !JournalReversesExactly(creditJournal, reversalList[0]))
                            {
                                creditNoteTaxExceptions.Add(
                                    $"AR credit note {creditNote.CreditNoteNo} has missing, duplicate or inexact reversal evidence.");
                                continue;
                            }
                            creditNoteIsReversedAtAsOf = reversalList[0].EntryDate < endExclusive;
                        }
                        else if (creditJournal.Status != JournalStatus.Posted || reversalList.Count != 0)
                        {
                            creditNoteTaxExceptions.Add(
                                $"AR credit note {creditNote.CreditNoteNo} has an inconsistent journal/reversal lifecycle.");
                            continue;
                        }

                        if (!creditNoteIsReversedAtAsOf)
                            creditNoteVatMovement += creditVat;
                    }

                    // Credit notes debit the output VAT liability. Reduce the immutable
                    // invoice-component subledger by that evidenced amount; the full GL
                    // control-account balance independently includes the credit-note journal,
                    // its exact reversal (when effective), and any unlinked/manual movements.
                    sub -= creditNoteVatMovement;
                    hasBlockingExceptions = Math.Abs(Math.Round(sub - gl, 2)) > Tolerance ||
                        creditNoteTaxExceptions.Count > 0;
                    basis = "Approved company-owned VAT/WHT mappings and immutable invoice tax components linked to exact posted journal lines; posted AR credit notes reduce output VAT only when their source invoice, effective mapping, same-company journal lines and reversal lifecycle are independently evidenced. Input VAT is debit-nature and output VAT/WHT is credit-nature. Unlinked or manual control-account movements remain visible as reconciliation differences.";
                    if (creditNoteTaxExceptions.Count > 0)
                        basis += " Credit-note source exceptions: " +
                            string.Join(" | ", creditNoteTaxExceptions.Take(12));
                    break;
                }
                default: throw new InvalidOperationException("Area must be one of: " + string.Join(", ", Areas));
            }

            var diff = Math.Round(sub - gl, 2);
            var run = new ReconciliationRun
            {
                CompanyId = companyId, Area = area, AsOfDate = asOf, SubledgerTotal = Math.Round(sub, 2), GlTotal = Math.Round(gl, 2), Difference = diff,
                Status = Math.Abs(diff) <= Tolerance && !hasBlockingExceptions ? "Reconciled" : "Unreconciled", Explanation = basis, RunBy = userId, CreatedBy = userId
            };
            _db.ReconciliationRuns.Add(run);
            _audit.Record(companyId, userId, "Reconciliation.Run", "Reconciliation", nameof(ReconciliationRun), run.Id, null, new { area, asOf, diff });
            await _db.SaveChangesAsync(ct);
            return run;
        }

        public async Task<List<ReconciliationRun>> RunAllAsync(Guid companyId, DateTime asOf, Guid? userId, CancellationToken ct = default)
        {
            var list = new List<ReconciliationRun>();
            foreach (var a in Areas) list.Add(await RunAsync(companyId, a, asOf, userId, ct));
            return list;
        }

        public async Task<ReconciliationRun> ExplainAsync(Guid companyId, Guid id, string explanation, Guid userId, CancellationToken ct = default)
        {
            var r = await LoadRun(companyId, id, ct);
            if (r.Status != "Unreconciled") throw new InvalidOperationException("Only unreconciled runs need an explanation.");
            if (string.IsNullOrWhiteSpace(explanation) || explanation.Trim().Length < 15) throw new InvalidOperationException("Explain the difference in enough detail for a reviewer to follow (at least 15 characters).");
            r.Explanation = (r.Explanation ?? "") + " || " + explanation.Trim(); r.Status = "Explained"; r.UpdatedBy = userId; r.UpdatedAt = DateTime.UtcNow;
            _audit.Record(companyId, userId, "Reconciliation.Explained", "Reconciliation", nameof(ReconciliationRun), r.Id, null, new { r.Difference });
            await _db.SaveChangesAsync(ct); return r;
        }

        public async Task<ReconciliationRun> SignOffAsync(Guid companyId, Guid id, Guid reviewer, CancellationToken ct = default)
        {
            var r = await LoadRun(companyId, id, ct);
            if (r.Status is not ("Reconciled" or "Explained")) throw new InvalidOperationException("Only reconciled or explained runs can be signed off.");
            if (r.RunBy == reviewer) throw new InvalidOperationException("The reviewer must be someone other than the person who ran the reconciliation.");
            r.Status = "SignedOff"; r.SignedOffBy = reviewer; r.SignedOffAt = DateTime.UtcNow;
            _audit.Record(companyId, reviewer, "Reconciliation.SignedOff", "Reconciliation", nameof(ReconciliationRun), r.Id, null, new { r.Area, r.Difference });
            await _db.SaveChangesAsync(ct); return r;
        }

        public Task<List<ReconciliationRun>> ListAsync(Guid companyId, string? area, CancellationToken ct = default)
        {
            var q = _db.ReconciliationRuns.Where(r => r.CompanyId == companyId);
            if (!string.IsNullOrWhiteSpace(area)) q = q.Where(r => r.Area == area);
            return q.OrderByDescending(r => r.AsOfDate).ThenByDescending(r => r.CreatedAt).Take(200).ToListAsync(ct);
        }

        private async Task<ReconciliationRun> LoadRun(Guid companyId, Guid id, CancellationToken ct) =>
            await _db.ReconciliationRuns.FirstOrDefaultAsync(r => r.Id == id && r.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Reconciliation run not found.");

        private static decimal BankReconciliationOutstandingAdjustment(IEnumerable<BankTransaction> transactions) =>
            transactions.Sum(transaction => transaction.JournalEntryId.HasValue
                ? transaction.Debit - transaction.Credit
                : transaction.Credit - transaction.Debit);

        private async Task<decimal> BankBookBalanceAsync(Guid companyId, BankAccount bank, DateTime asOfDate,
            CancellationToken ct)
        {
            var account = await _db.GlAccounts.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == bank.GlAccountId && x.IsActive && x.IsPostable &&
                x.Type == GlAccountType.Asset, ct)
                ?? throw new InvalidOperationException("The bank account must map to an active, postable same-company Asset GL account.");
            if (!string.Equals(account.Currency, bank.Currency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The bank account currency must match its GL control account currency.");
            var endExclusive = ReportingDates.EndExclusive(asOfDate);
            var lines = _db.JournalEntries.Where(j => j.CompanyId == companyId &&
                (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed) &&
                j.EntryDate < endExclusive).SelectMany(j => j.Lines)
                .Where(l => l.GlAccountId == bank.GlAccountId);
            var currencies = await lines.Select(l => l.Currency).Distinct().ToListAsync(ct);
            if (currencies.Any(x => !string.Equals(x, bank.Currency, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The bank GL control account contains journal lines in a currency different from the bank account. Reconcile and correct the account-currency mapping before certification.");
            return await lines.SumAsync(l => (decimal?)(l.Debit - l.Credit), ct) ?? 0m;
        }

        // ---------------------------------------------------------------------------------------------
        // Bank reconciliation certification (spec 18)
        // ---------------------------------------------------------------------------------------------
        /// <summary>
        /// BankTransaction uses bank-statement signs (debits are outflows; credits are inflows).
        /// Unmatched posted cashbook payments increase the statement-to-book adjustment; unmatched
        /// statement items not yet posted to the GL use the opposite sign. The statement date is inclusive.
        /// </summary>
        public Task<BankReconciliation> PrepareBankReconciliationAsync(Guid companyId, Guid bankAccountId, DateTime statementDate, decimal statementBalance, string? notes, Guid userId, CancellationToken ct = default)
        {
            if (statementDate == default || bankAccountId == Guid.Empty)
                throw new InvalidOperationException("A bank account and valid statement date are required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"bank-reconciliation:{companyId:N}:{bankAccountId:N}", token);
                var bank = await _db.BankAccounts.FirstOrDefaultAsync(b =>
                    b.Id == bankAccountId && b.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Bank account not found.");
                var book = await BankBookBalanceAsync(companyId, bank, statementDate.Date, token);
                var unmatched = await _db.BankTransactions.Where(t => t.CompanyId == companyId &&
                    t.BankAccountId == bankAccountId && (!t.IsReconciled || !t.MatchedStatementLineHash.HasValue) &&
                    t.TransactionDate < ReportingDates.EndExclusive(statementDate))
                    .ToListAsync(token);
                var unmatchedNet = BankReconciliationOutstandingAdjustment(unmatched);
                var diff = Math.Round(statementBalance - (book + unmatchedNet), 2);
                var rec = new BankReconciliation
                {
                    CompanyId = companyId, BankAccountId = bankAccountId, StatementDate = statementDate.Date,
                    StatementBalance = statementBalance, BookBalance = book, UnreconciledItemsTotal = unmatchedNet,
                    Difference = diff, PreparedBy = userId, CreatedBy = userId, Notes = notes
                };
                _db.BankReconciliations.Add(rec);
                _audit.Record(companyId, userId, "BankRec.Prepared", "Bank", nameof(BankReconciliation),
                    rec.Id, null, new { bankAccountId, diff, unreconciledItemCount = unmatched.Count });
                await _db.SaveChangesAsync(token);
                return rec;
            }, ct);
        }

        public Task<BankReconciliation> CertifyBankReconciliationAsync(Guid companyId, Guid id, Guid reviewer, string? reviewerNotes, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                var rec = await _db.BankReconciliations.FirstOrDefaultAsync(r =>
                    r.Id == id && r.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Bank reconciliation not found.");
                await _db.AcquireTransactionLockAsync(
                    $"bank-reconciliation:{companyId:N}:{rec.BankAccountId:N}", token);
                await _db.Entry(rec).ReloadAsync(token);
                if (rec.Status != "Draft")
                    throw new InvalidOperationException("Only draft reconciliations can be certified.");
                if (rec.PreparedBy == reviewer)
                    throw new InvalidOperationException("A bank reconciliation must be certified by someone other than its preparer.");

                var bank = await _db.BankAccounts.FirstOrDefaultAsync(b =>
                    b.Id == rec.BankAccountId && b.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The bank account no longer belongs to this company.");
                var book = await BankBookBalanceAsync(companyId, bank, rec.StatementDate, token);
                var unmatched = await _db.BankTransactions.Where(t => t.CompanyId == companyId &&
                    t.BankAccountId == rec.BankAccountId && (!t.IsReconciled || !t.MatchedStatementLineHash.HasValue) &&
                    t.TransactionDate < ReportingDates.EndExclusive(rec.StatementDate))
                    .ToListAsync(token);
                var unmatchedNet = BankReconciliationOutstandingAdjustment(unmatched);
                var currentDifference = Math.Round(rec.StatementBalance - (book + unmatchedNet), 2);
                if (Math.Abs(book - rec.BookBalance) > Tolerance ||
                    Math.Abs(unmatchedNet - rec.UnreconciledItemsTotal) > Tolerance ||
                    Math.Abs(currentDifference - rec.Difference) > Tolerance)
                    throw new InvalidOperationException("The bank ledger or unreconciled cashbook changed after preparation. Prepare a fresh reconciliation before certification.");

                if (Math.Abs(rec.Difference) > Tolerance)
                    throw new InvalidOperationException($"The reconciliation has an unexplained difference of {rec.Difference:N2}. A reviewer explanation cannot replace reconciliation; resolve the difference and prepare a fresh reconciliation before certification.");
                rec.Status = "Certified";
                rec.ReviewedBy = reviewer;
                rec.CertifiedAt = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(reviewerNotes))
                    rec.Notes = (rec.Notes ?? "") + " | Reviewer: " + reviewerNotes;
                _audit.Record(companyId, reviewer, "BankRec.Certified", "Bank", nameof(BankReconciliation),
                    rec.Id, null, new { rec.Difference, bookBalance = book, unreconciledItemsTotal = unmatchedNet });
                await _db.SaveChangesAsync(token);
                return rec;
            }, ct);
        }

        public Task<List<BankReconciliation>> ListBankReconciliationsAsync(Guid companyId, CancellationToken ct = default) =>
            _db.BankReconciliations.Where(r => r.CompanyId == companyId).OrderByDescending(r => r.StatementDate).Take(200).ToListAsync(ct);

        // ---------------------------------------------------------------------------------------------
        // Petty cash (spec 18)
        // ---------------------------------------------------------------------------------------------
        public Task<PettyCashFund> CreateFundAsync(Guid companyId, string name, Guid glAccountId,
            decimal imprest, Guid? custodian, Guid userId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreateFundCoreAsync(companyId, name, glAccountId, imprest, custodian, userId, token);
            }, ct);
        }

        private async Task<PettyCashFund> CreateFundCoreAsync(Guid companyId, string name, Guid glAccountId, decimal imprest, Guid? custodian, Guid userId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(name) || imprest <= 0)
                throw new InvalidOperationException("A petty-cash fund name and positive functional-currency imprest are required.");
            var cashAccount = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                a.Id == glAccountId && a.CompanyId == companyId && a.IsActive && a.IsPostable, ct);
            if (cashAccount == null || cashAccount.Type != GlAccountType.Asset)
                throw new InvalidOperationException("A petty-cash fund must use an active, postable same-company Asset control account.");
            var f = new PettyCashFund { CompanyId = companyId, Name = name.Trim(), GlAccountId = glAccountId, ImprestAmount = imprest, CustodianUserId = custodian, CreatedBy = userId };
            _db.PettyCashFunds.Add(f);
            _audit.Record(companyId, userId, "PettyCash.FundCreated", "Bank", nameof(PettyCashFund), f.Id, null, new { name = f.Name, imprest });
            await _db.SaveChangesAsync(ct); return f;
        }

        public Task<PettyCashVoucher> CreateVoucherAsync(Guid companyId, Guid fundId, DateTime date, decimal amount, Guid expenseAccountId, string description, Guid userId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreateVoucherCoreAsync(companyId, fundId, date, amount, expenseAccountId,
                    description, userId, token);
            }, ct);
        }

        private async Task<PettyCashVoucher> CreateVoucherCoreAsync(Guid companyId, Guid fundId, DateTime date,
            decimal amount, Guid expenseAccountId, string description, Guid userId, CancellationToken ct)
        {
            var fund = await _db.PettyCashFunds.FirstOrDefaultAsync(f => f.Id == fundId && f.CompanyId == companyId && f.IsActive, ct)
                ?? throw new InvalidOperationException("Fund not found.");
            if (date == default || amount <= 0) throw new InvalidOperationException("A valid voucher date and positive amount are required.");
            if (amount > fund.ImprestAmount) throw new InvalidOperationException("A single voucher cannot exceed the imprest amount.");
            if (string.IsNullOrWhiteSpace(description)) throw new InvalidOperationException("A description is required.");
            var expenseAccount = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                a.Id == expenseAccountId && a.CompanyId == companyId && a.IsActive && a.IsPostable, ct);
            if (expenseAccount == null || expenseAccount.Type != GlAccountType.Expense)
                throw new InvalidOperationException("A petty-cash voucher must use an active, postable same-company Expense account.");
            var voucher = new PettyCashVoucher
            {
                CompanyId = companyId, PettyCashFundId = fundId, VoucherDate = date.Date, Amount = amount,
                ExpenseAccountId = expenseAccountId, Description = description.Trim(), PreparedBy = userId, CreatedBy = userId
            };
            _db.PettyCashVouchers.Add(voucher);
            _audit.Record(companyId, userId, "PettyCash.VoucherCreated", "Bank", nameof(PettyCashVoucher),
                voucher.Id, null, new { amount });
            await _db.SaveChangesAsync(ct);
            return voucher;
        }
        public Task<PettyCashVoucher> ApproveAndPostVoucherAsync(Guid companyId, Guid voucherId, Guid approver, CancellationToken ct = default) =>
            _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var v = await _db.PettyCashVouchers.FirstOrDefaultAsync(x => x.Id == voucherId && x.CompanyId == companyId, token) ?? throw new InvalidOperationException("Voucher not found.");
                if (v.Status != "Draft") throw new InvalidOperationException("Only draft vouchers can be approved.");
                var decision = await _gov.CheckApprovalAuthorityAsync(companyId, approver, "PettyCash", v.Amount, v.PreparedBy, token);
                if (!decision.Allowed) throw new InvalidOperationException(decision.Reason ?? "Not authorised.");
                await _db.AcquireTransactionLockAsync(
                    $"petty-cash-fund:{companyId:N}:{v.PettyCashFundId:N}", token);
                var fund = await _db.PettyCashFunds.FirstAsync(f => f.Id == v.PettyCashFundId && f.CompanyId == companyId && f.IsActive, token);
                var functionalCurrency = await _db.Companies.Where(c => c.Id == companyId)
                    .Select(c => c.FunctionalCurrency).SingleOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured for petty-cash posting.");
                var fundAccount = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                    a.Id == fund.GlAccountId && a.CompanyId == companyId && a.IsActive && a.IsPostable &&
                    a.Type == GlAccountType.Asset, token)
                    ?? throw new InvalidOperationException("The petty-cash control account is no longer an active postable Asset account.");
                var expenseAccount = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                    a.Id == v.ExpenseAccountId && a.CompanyId == companyId && a.IsActive && a.IsPostable &&
                    a.Type == GlAccountType.Expense, token)
                    ?? throw new InvalidOperationException("The voucher expense account is no longer an active postable Expense account.");
                var onHand = await GlDebitBalanceAsync(companyId, new[] { fund.GlAccountId }, DateTime.UtcNow.Date, token);
                if (onHand < v.Amount) throw new InvalidOperationException($"The fund holds only {onHand:N2}. Replenish it first.");
                var je = await _gl.PostAsync(companyId, v.VoucherDate, JournalSource.Bank, $"Petty cash: {v.Description}", $"PCV-{v.Id.ToString("N")[..8]}",
                    new[] { new GlLineRequest(expenseAccount.Id, v.Amount, 0, functionalCurrency, 1m, null, v.Description), new GlLineRequest(fundAccount.Id, 0, v.Amount, functionalCurrency, 1m, null, "Petty cash paid out") }, token, approver);
                v.Status = "Posted"; v.ApprovedBy = approver; v.JournalEntryId = je.Id;
                _audit.Record(companyId, approver, "PettyCash.VoucherPosted", "Bank", nameof(PettyCashVoucher), v.Id, null, new { je.EntryNo });
                await _db.SaveChangesAsync(token); return v;
            }, ct);

        public Task<JournalEntry> ReplenishFundAsync(Guid companyId, Guid fundId, Guid bankGlAccountId, DateTime date, Guid userId, CancellationToken ct = default) =>
            _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                if (date == default)
                    throw new InvalidOperationException("A valid petty-cash replenishment date is required.");
                await _db.AcquireTransactionLockAsync(
                    $"petty-cash-fund:{companyId:N}:{fundId:N}", token);
                var fund = await _db.PettyCashFunds.FirstOrDefaultAsync(f => f.Id == fundId && f.CompanyId == companyId && f.IsActive, token) ?? throw new InvalidOperationException("Fund not found.");
                var functionalCurrency = await _db.Companies.Where(c => c.Id == companyId)
                    .Select(c => c.FunctionalCurrency).SingleOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured for petty-cash replenishment.");
                if (fund.GlAccountId == bankGlAccountId)
                    throw new InvalidOperationException("The petty-cash control account and replenishment bank account must be different GL accounts.");
                var bankGlAccount = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                    a.Id == bankGlAccountId && a.CompanyId == companyId && a.IsActive && a.IsPostable &&
                    a.Type == GlAccountType.Asset && a.IsBankAccount, token)
                    ?? throw new InvalidOperationException("The replenishment source must be an active, postable, bank-designated same-company Asset account.");
                var bankRegisters = await _db.BankAccounts.Where(x =>
                    x.CompanyId == companyId && x.GlAccountId == bankGlAccountId)
                    .OrderBy(x => x.Id).Take(2).ToListAsync(token);
                if (bankRegisters.Count != 1)
                    throw new InvalidOperationException("Petty-cash replenishment requires exactly one registered bank account mapped to the source GL account.");
                var registeredBank = bankRegisters[0];
                var fundAccount = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                    a.Id == fund.GlAccountId && a.CompanyId == companyId && a.IsActive && a.IsPostable &&
                    a.Type == GlAccountType.Asset, token)
                    ?? throw new InvalidOperationException("The petty-cash control account is no longer an active postable Asset account.");
                if (!string.Equals(bankGlAccount.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(registeredBank.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(fundAccount.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Petty-cash replenishment requires the bank GL, registered bank account and petty-cash control account to use the company functional currency.");
                var onHand = await GlDebitBalanceAsync(companyId, new[] { fund.GlAccountId }, date.Date, token);
                var topUp = fund.ImprestAmount - onHand;
                if (topUp <= 0) throw new InvalidOperationException("The fund is already at its imprest level.");
                var reference = $"PCR-{fund.Id.ToString("N")[..6]}-{date:yyyyMMdd}";
                var je = await _gl.PostAsync(companyId, date, JournalSource.Bank, $"Petty cash replenishment: {fund.Name}", reference,
                    new[] { new GlLineRequest(fundAccount.Id, topUp, 0, functionalCurrency, 1m, null, "Replenish to imprest"), new GlLineRequest(bankGlAccount.Id, 0, topUp, functionalCurrency, 1m, null, "Cash to petty cash") }, token, userId);
                _db.BankTransactions.Add(new BankTransaction
                {
                    CompanyId = companyId,
                    BankAccountId = registeredBank.Id,
                    TransactionDate = date.Date,
                    Description = $"Petty cash replenishment: {fund.Name}",
                    Debit = topUp,
                    Credit = 0m,
                    Reference = reference,
                    IsReconciled = false,
                    JournalEntryId = je.Id
                });
                _audit.Record(companyId, userId, "PettyCash.Replenished", "Bank", nameof(PettyCashFund), fund.Id, null,
                    new { topUp, BankAccountId = registeredBank.Id, BankTransactionReference = reference, JournalEntryId = je.Id });
                await _db.SaveChangesAsync(token);
                return je;
            }, ct);

        public Task<List<PettyCashVoucher>> ListVouchersAsync(Guid companyId, CancellationToken ct = default) =>
            _db.PettyCashVouchers.Where(v => v.CompanyId == companyId).OrderByDescending(v => v.VoucherDate).Take(300).ToListAsync(ct);
        public Task<List<PettyCashFund>> ListFundsAsync(Guid companyId, CancellationToken ct = default) =>
            _db.PettyCashFunds.Where(f => f.CompanyId == companyId).OrderBy(f => f.Name).ToListAsync(ct);

        // ---------------------------------------------------------------------------------------------
        // Cash forecast (spec 18)
        // ---------------------------------------------------------------------------------------------
        public async Task<object> ForecastAsync(Guid companyId, DateTime asOf, int weeks, CancellationToken ct = default)
        {
            weeks = Math.Clamp(weeks, 1, 26);
            var endExclusive = ReportingDates.EndExclusive(asOf);
            var company = await _db.Companies
                .Where(c => c.Id == companyId)
                .Select(c => new { Currency = c.FunctionalCurrency ?? c.BaseCurrency })
                .FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("The forecast company was not found in the current tenant.");

            // BankAccount.CurrentBalance is denominated in each account's own currency. Adding
            // USD, EUR, ZWG, etc. directly produces a meaningless total. Use posted GL base
            // amounts across the company's bank-control accounts so every opening balance is
            // expressed in the same company functional currency as invoice ExchangeRate conversions.
            var bankGlAccountIds = await (
                from bank in _db.BankAccounts
                join account in _db.GlAccounts on bank.GlAccountId equals account.Id
                where bank.CompanyId == companyId && account.CompanyId == companyId
                select account.Id).Distinct().ToListAsync(ct);
            var opening = bankGlAccountIds.Count == 0
                ? 0m
                : await _db.JournalLines
                    .Where(line => bankGlAccountIds.Contains(line.GlAccountId)
                        && line.JournalEntry!.CompanyId == companyId
                        && (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed)
                        && line.JournalEntry.EntryDate < endExclusive)
                    .SumAsync(line => (decimal?)(line.BaseDebit - line.BaseCredit), ct) ?? 0m;

            var rec = (await _db.ArInvoices.Where(i => i.CompanyId == companyId && i.InvoiceDate < endExclusive && i.Outstanding > 0 && (i.Status == InvoiceStatus.Posted || i.Status == InvoiceStatus.Partial)).ToListAsync(ct)).Select(i => (i.DueDate, i.Outstanding * i.ExchangeRate)).ToList();
            var pay = (await _db.ApInvoices.Where(i => i.CompanyId == companyId && i.InvoiceDate < endExclusive && i.Outstanding > 0 && (i.Status == InvoiceStatus.Posted || i.Status == InvoiceStatus.Partial)).ToListAsync(ct)).Select(i => (i.DueDate, i.Outstanding * i.ExchangeRate)).ToList();
            var rows = ValuationRules.CashForecast(opening, asOf, rec, pay, weeks);
            return new
            {
                AsOf = asOf.Date, Currency = company.Currency, OpeningCash = opening, Basis = "Posted bank-control GL balances and open receivables/payables converted to company functional currency by invoice exchange rate; overdue items fall in week 1; only invoices dated on or before the forecast date are included; invoice balances are current outstanding amounts, not reconstructed historical balances; excludes payroll, tax and other unscheduled flows.",
                Weeks = rows.Select(r => new { r.Week, r.Inflow, r.Outflow, r.Net, r.Closing }), LowestClosing = rows.Min(r => r.Closing)
            };
        }
    }
}
