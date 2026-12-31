using ApexERP.API.Authorization;
using ApexERP.API.Services;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ApexERP.API.Controllers
{
    public record CreateInterCompanyRuleRequest(Guid ToCompanyId, bool AutoMirror, Guid DefaultSenderArAccountId, Guid DefaultReceiverApAccountId);
    public record NettingRequest(Guid CompanyBId, DateTime SettlementDate, Guid CompanyABankAccountId, Guid CompanyBBankAccountId);
    public record UpdateGroupStructureRequest(Guid? ParentCompanyId, decimal? OwnershipPercentage);

    /// <summary>
    /// Group / inter-company / consolidation. Everything here is scoped to the caller's OWN group (itself, its parents and its
    /// subsidiaries): the earlier version listed every company in the system and let any user re-parent any company, after which
    /// "consolidated statements" would read that company's books -- a cross-tenant data-exposure path closed by this scoping.
    /// </summary>
    [Route("api/v1/group")]
    public class GroupController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly InterCompanyService _interCompany;
        private readonly ConsolidationService _consolidation;
        private readonly GroupCashFlowStatementService _groupCashFlow;
        private readonly GroupFinancialStatementPackService _groupStatementPack;
        private readonly GroupFinancialStatementSnapshotService _groupSnapshots;
        private readonly ReportIssuanceService _reportIssuance;
        private readonly GroupScopeService _scope;
        private readonly AuditService _audit;

        public GroupController(ApexErpDbContext db, InterCompanyService interCompany, ConsolidationService consolidation,
            GroupCashFlowStatementService groupCashFlow, GroupFinancialStatementPackService groupStatementPack,
            GroupFinancialStatementSnapshotService groupSnapshots, ReportIssuanceService reportIssuance, GroupScopeService scope, AuditService audit)
        {
            _db = db;
            _interCompany = interCompany;
            _consolidation = consolidation;
            _groupCashFlow = groupCashFlow;
            _groupStatementPack = groupStatementPack;
            _groupSnapshots = groupSnapshots;
            _reportIssuance = reportIssuance;
            _scope = scope;
            _audit = audit;
        }

        /// <summary>Lists the companies in this company's own group (itself, its parents and subsidiaries) -- never other tenants.</summary>
        [HttpGet("companies")]
        public async Task<IActionResult> GetGroupCompanies()
        {
            var visible = (await _scope.GetVisibleCompanyIdsAsync(CompanyId)).ToList();
            return Ok(await _db.Companies.Where(c => visible.Contains(c.Id))
                .Select(c => new { c.Id, c.Name, c.ParentCompanyId, c.OwnershipPercentage }).ToListAsync());
        }

        /// <summary>
        /// Changes where a company sits in the group. Allowed only for your own company and its subsidiaries; placing your own
        /// company under an outside parent additionally requires that parent to have registered you as a linked customer or
        /// supplier (consent from both sides).
        /// </summary>
        [HttpPut("companies/{id}/structure")]
        [HasPermission(Permissions.GroupStructureManage)]
        public async Task<IActionResult> UpdateGroupStructure(Guid id, UpdateGroupStructureRequest req)
        {
            if (req.OwnershipPercentage is < 0 or > 100)
                return BadRequest(new { error = "Ownership percentage must be between 0 and 100." });

            var tenantId = await _db.Companies.Where(c => c.Id == CompanyId)
                .Select(c => c.TenantId).SingleOrDefaultAsync();
            if (!tenantId.HasValue)
                return Conflict(new { error = "The current company has no tenant assignment; group structure changes are blocked." });

            // Serialize every group-tree mutation for this tenant. Validation and the update
            // must share the same transaction/lock or two individually valid concurrent moves
            // could combine into a circular hierarchy.
            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireTransactionLockAsync($"group-structure:{tenantId.Value:N}", token);

                var problem = await _scope.ValidateStructureChangeAsync(CompanyId, id, req.ParentCompanyId, token);
                if (problem != null)
                    return problem == "Company not found." ? NotFound(new { error = problem }) : BadRequest(new { error = problem });

                var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == id, token);
                if (company == null) return NotFound();

                var before = new { company.ParentCompanyId, company.OwnershipPercentage };
                company.ParentCompanyId = req.ParentCompanyId;
                company.OwnershipPercentage = req.OwnershipPercentage;
                _audit.Record(CompanyId, UserId, "Group.StructureChanged", "Group", nameof(Company), company.Id,
                    before, new { company.ParentCompanyId, company.OwnershipPercentage });
                await _db.SaveChangesAsync(token);
                return Ok(new { company.Id, company.Name, company.ParentCompanyId, company.OwnershipPercentage });
            });
        }

        [HttpGet("companies/{id}/structure")]
        public async Task<IActionResult> GetGroupStructure(Guid id)
        {
            if (!await _scope.IsVisibleAsync(CompanyId, id))
                return NotFound(new { error = "Company not found." });

            try
            {
                var group = await _consolidation.GetGroupStructureAsync(id);
                return Ok(group.Select(c => new { c.Id, c.Name, c.ParentCompanyId, c.OwnershipPercentage }));
            }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("intercompany-rules")]
        public async Task<IActionResult> GetRules() => Ok(await _db.InterCompanyRules.Where(r => r.CompanyId == CompanyId).ToListAsync());

        [HttpPost("intercompany-rules")]
        public async Task<IActionResult> CreateRule(CreateInterCompanyRuleRequest req)
        {
            if (req.ToCompanyId == CompanyId)
                return BadRequest(new { error = "An inter-company rule must point at a different company." });

            // A rule may only connect companies in the caller's own tenant-scoped group.
            // This check must happen before opening the cross-company account lookup below.
            if (!await _scope.IsVisibleAsync(CompanyId, req.ToCompanyId))
                return NotFound(new { error = "The target company was not found in your group." });

            // Both control accounts must belong to the correct legal entities. The explicit
            // cross-tenant scope is limited to this lookup; the rule itself remains caller-company scoped.
            using (var crossTenant = _db.CrossTenantScope())
            {
                var senderAccountExists = await _db.GlAccounts.IgnoreQueryFilters()
                    .AnyAsync(a => a.Id == req.DefaultSenderArAccountId && a.CompanyId == CompanyId &&
                        a.IsActive && a.IsPostable && a.Type == GlAccountType.Asset);
                var receiverAccountExists = await _db.GlAccounts.IgnoreQueryFilters()
                    .AnyAsync(a => a.Id == req.DefaultReceiverApAccountId && a.CompanyId == req.ToCompanyId &&
                        a.IsActive && a.IsPostable &&
                        (a.Type == GlAccountType.Expense || a.Type == GlAccountType.Asset));

                if (!senderAccountExists || !receiverAccountExists)
                    return BadRequest(new { error = "The sender and receiver control accounts must belong to their respective companies." });
            }

            var rule = new InterCompanyRule
            {
                CompanyId = CompanyId,
                FromCompanyId = CompanyId,
                ToCompanyId = req.ToCompanyId,
                AutoMirror = req.AutoMirror,
                DefaultSenderArAccountId = req.DefaultSenderArAccountId,
                DefaultReceiverApAccountId = req.DefaultReceiverApAccountId
            };
            _db.InterCompanyRules.Add(rule);
            await _db.SaveChangesAsync();
            return Ok(rule);
        }

        /// <summary>(Re)triggers the mirror AP invoice in the counterparty entity for an already-posted AR invoice whose
        /// customer is linked to another group company. Idempotent; a failure is queued as an exception and reported
        /// in the outcome rather than thrown.</summary>
        [HttpPost("intercompany/mirror/{arInvoiceId}")]
        public async Task<IActionResult> CreateMirrorPosting(Guid arInvoiceId)
        {
            try
            {
                return Ok(await _interCompany.TryMirrorAsync(CompanyId, arInvoiceId, UserId));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("intercompany/reconciliation")]
        public async Task<IActionResult> GetReconciliation() => Ok(await _interCompany.GetReconciliationReportAsync(CompanyId));

        [HttpGet("intercompany/netting/propose/{companyBId}")]
        public async Task<IActionResult> ProposeNetting(Guid companyBId)
        {
            if (!await _scope.IsVisibleAsync(CompanyId, companyBId))
                return NotFound(new { error = "Company not found in your group." });
            return Ok(await _interCompany.ProposeNettingAsync(CompanyId, companyBId));
        }

        [HttpPost("intercompany/netting/execute")]
        [HasPermission(Permissions.GroupNettingExecute)]
        public async Task<IActionResult> ExecuteNetting(NettingRequest req)
        {
            if (!await _scope.IsVisibleAsync(CompanyId, req.CompanyBId))
                return NotFound(new { error = "Company not found in your group." });

            try
            {
                var batch = await _interCompany.ExecuteNettingAsync(CompanyId, req.CompanyBId, req.SettlementDate, req.CompanyABankAccountId, req.CompanyBBankAccountId);
                return Ok(batch);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>
        /// Returns two independently period-aligned consolidated statements of financial position
        /// and account-level movement. It deliberately does not treat a point-in-time balance
        /// comparison as a statement of profit or loss or cash flows.
        /// </summary>
        [HttpGet("consolidated-statements/comparative")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> GetComparativeConsolidatedStatements(
            [FromQuery] DateTime currentAsOf, [FromQuery] DateTime comparativeAsOf,
            CancellationToken ct)
        {
            if (currentAsOf == default || comparativeAsOf == default ||
                currentAsOf.Date <= comparativeAsOf.Date)
                return BadRequest(new { error = "Current and comparative dates are required, and the current date must be later." });

            try
            {
                var current = await _consolidation.ConsolidateAsync(CompanyId, currentAsOf, ct);
                var comparative = await _consolidation.ConsolidateAsync(CompanyId, comparativeAsOf, ct);
                var currentByCode = current.Lines.ToDictionary(x => x.Code, StringComparer.OrdinalIgnoreCase);
                var comparativeByCode = comparative.Lines.ToDictionary(x => x.Code, StringComparer.OrdinalIgnoreCase);
                var codes = currentByCode.Keys.Union(comparativeByCode.Keys, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
                var movements = codes.Select(code =>
                {
                    currentByCode.TryGetValue(code, out var currentLine);
                    comparativeByCode.TryGetValue(code, out var comparativeLine);
                    return new
                    {
                        Code = code,
                        Name = currentLine?.Name ?? comparativeLine?.Name ?? code,
                        Type = currentLine?.Type ?? comparativeLine?.Type,
                        Current = currentLine?.ConsolidatedAmount ?? 0m,
                        Comparative = comparativeLine?.ConsolidatedAmount ?? 0m,
                        Movement = (currentLine?.ConsolidatedAmount ?? 0m) -
                            (comparativeLine?.ConsolidatedAmount ?? 0m)
                    };
                }).ToList();

                return Ok(new
                {
                    Current = current,
                    Comparative = comparative,
                    AccountMovements = movements,
                    CurrentBalanced = current.StatementOfFinancialPosition.IsBalanced,
                    ComparativeBalanced = comparative.StatementOfFinancialPosition.IsBalanced
                });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Comparative consolidated profit-or-loss with account-level movements, period-specific eliminations and FX evidence.</summary>
        [HttpGet("consolidated-income-statement/comparative")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> GetComparativeConsolidatedIncomeStatement(
            [FromQuery] DateTime currentFrom, [FromQuery] DateTime currentTo,
            [FromQuery] DateTime comparativeFrom, [FromQuery] DateTime comparativeTo,
            CancellationToken ct)
        {
            bool Valid(DateTime from, DateTime to) => from != default && to != default &&
                from.Date <= to.Date && (to.Date - from.Date).TotalDays <= 3660;
            if (!Valid(currentFrom, currentTo) || !Valid(comparativeFrom, comparativeTo) ||
                currentTo.Date <= comparativeTo.Date)
                return BadRequest(new { error = "Both consolidated profit-or-loss periods must be valid, and the current period must end after the comparative period." });

            try
            {
                var current = await _consolidation.ConsolidateIncomeStatementAsync(
                    CompanyId, currentFrom, currentTo, ct);
                var comparative = await _consolidation.ConsolidateIncomeStatementAsync(
                    CompanyId, comparativeFrom, comparativeTo, ct);
                if (!string.Equals(current.PresentationCurrency, comparative.PresentationCurrency,
                    StringComparison.OrdinalIgnoreCase))
                    return Conflict(new { error = "Comparative consolidated statements must use the same group presentation currency." });

                var currentLines = current.RevenueLines.Concat(current.ExpenseLines)
                    .ToDictionary(x => (x.Code, x.Type));
                var comparativeLines = comparative.RevenueLines.Concat(comparative.ExpenseLines)
                    .ToDictionary(x => (x.Code, x.Type));
                var movements = currentLines.Keys.Union(comparativeLines.Keys)
                    .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(x => x.Type)
                    .Select(key =>
                    {
                        currentLines.TryGetValue(key, out var currentLine);
                        comparativeLines.TryGetValue(key, out var comparativeLine);
                        var currentAmount = currentLine?.ConsolidatedAmount ?? 0m;
                        var comparativeAmount = comparativeLine?.ConsolidatedAmount ?? 0m;
                        return new
                        {
                            key.Code,
                            Name = currentLine?.Name ?? comparativeLine?.Name ?? key.Code,
                            key.Type,
                            Current = currentAmount,
                            Comparative = comparativeAmount,
                            Movement = currentAmount - comparativeAmount
                        };
                    }).ToArray();

                return Ok(new
                {
                    Current = current,
                    Comparative = comparative,
                    AccountMovements = movements,
                    RevenueMovement = current.TotalRevenue - comparative.TotalRevenue,
                    ExpenseMovement = current.TotalExpenses - comparative.TotalExpenses,
                    NetProfitMovement = current.NetProfit - comparative.NetProfit,
                    PresentationCurrency = current.PresentationCurrency
                });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Consolidated period profit-or-loss statement, including posting-date FX translation and validated intercompany eliminations.</summary>
        [HttpGet("consolidated-income-statement")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> GetConsolidatedIncomeStatement(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            if (from == default || to == default || from.Date > to.Date ||
                (to.Date - from.Date).TotalDays > 3660)
                return BadRequest(new { error = "A valid consolidated income-statement period of no more than ten years is required." });
            try
            {
                return Ok(await _consolidation.ConsolidateIncomeStatementAsync(CompanyId, from, to, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }


        /// <summary>
        /// Group IAS 7 direct-method cash flow, with transaction-date currency translation,
        /// explicit classification exceptions and matched intercompany cash-settlement eliminations.
        /// </summary>
        [HttpGet("consolidated-cash-flow-statement")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> GetConsolidatedCashFlowStatement(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            if (from == default || to == default || from.Date > to.Date ||
                (to.Date - from.Date).TotalDays > 3660)
                return BadRequest(new { error = "A valid consolidated cash-flow period of no more than ten years is required." });
            try
            {
                return Ok(await _groupCashFlow.GetStatementAsync(CompanyId, from, to, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        }


        private static readonly JsonSerializerOptions GroupStatementPackJsonOptions = new(JsonSerializerDefaults.Web);

        private static (JsonElement Report, string Hash) SerializeGroupStatementPack(GroupFinancialStatementPackResult pack)
        {
            var json = JsonSerializer.Serialize(pack, GroupStatementPackJsonOptions);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
            using var document = JsonDocument.Parse(json);
            return (document.RootElement.Clone(), hash);
        }

        /// <summary>Builds all five group statement components and their cross-statement reconciliation evidence.</summary>
        [HttpGet("financial-statement-pack")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> GetGroupFinancialStatementPack(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct,
            [FromQuery] string? jurisdictionCode = null, [FromQuery] string? frameworkCode = null)
        {
            if (from == default || to == default || from.Date > to.Date ||
                (to.Date - from.Date).TotalDays > 3660)
                return BadRequest(new { error = "A valid group financial statement-pack period of no more than ten years is required." });
            try
            {
                var pack = await _groupStatementPack.GetStatementPackAsync(CompanyId, from, to, ct, jurisdictionCode, frameworkCode);
                var serialized = SerializeGroupStatementPack(pack);
                return Ok(new { report = serialized.Report, reportHash = serialized.Hash });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Seals the current group pack and freezes its exact group membership and source payload.</summary>
        [HttpPost("financial-statement-pack/snapshots")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        [HasPermission(Permissions.ReportsExport)]
        public async Task<IActionResult> SealGroupFinancialStatementPack(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct,
            [FromQuery] string? jurisdictionCode = null, [FromQuery] string? frameworkCode = null)
        {
            if (from == default || to == default || from.Date > to.Date ||
                (to.Date - from.Date).TotalDays > 3660)
                return BadRequest(new { error = "A valid group financial statement-pack period is required." });
            var tenantId = await _db.Companies.Where(x => x.Id == CompanyId)
                .Select(x => x.TenantId).SingleOrDefaultAsync(ct);
            if (!tenantId.HasValue)
                return Conflict(new { error = "The current company has no tenant assignment; group snapshot sealing is blocked." });

            try
            {
                // Use the same tenant-scoped tree lock as group-structure changes. The report
                // calculation and frozen member list must describe one consistent group tree.
                return await _db.InTransactionAsync<IActionResult>(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"group-structure:{tenantId.Value:N}", token);
                    var pack = await _groupStatementPack.GetStatementPackAsync(CompanyId, from, to, token, jurisdictionCode, frameworkCode);
                    var reportJson = JsonSerializer.Serialize(pack, GroupStatementPackJsonOptions);
                    var groupCompanyIds = await _scope.GetVisibleCompanyIdsAsync(CompanyId);
                    var snapshot = await _groupSnapshots.CreateAsync(
                        CompanyId, UserId, from, to, groupCompanyIds, reportJson, token);
                    var issuance = await _reportIssuance.PrepareAsync(CompanyId, "group", snapshot.SnapshotHash, UserId, token);
                    using var reportDocument = JsonDocument.Parse(snapshot.ReportJson);
                    return Ok(new
                    {
                        snapshotId = snapshot.SnapshotId,
                        snapshotHash = snapshot.SnapshotHash,
                        snapshot.CreatedAtUtc,
                        snapshot.PeriodStart,
                        snapshot.PeriodEnd,
                        snapshot.GroupCompanyIds,
                        issuance,
                        report = reportDocument.RootElement.Clone(),
                        issueStatus = pack.Reconciliation.IsComplete
                            ? "Complete — subject to approval"
                            : "DRAFT — outstanding reconciliation or disclosure limitations"
                    });
                });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Lists sealed group packs for the current root company.</summary>
        [HttpGet("financial-statement-pack/snapshots")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> ListGroupFinancialStatementSnapshots(
            [FromQuery] int take = 25, CancellationToken ct = default)
        {
            try
            {
                var snapshots = await _groupSnapshots.ListAsync(CompanyId, take, ct);
                return Ok(snapshots.Select(x => new
                {
                    snapshotId = x.SnapshotId, snapshotHash = x.SnapshotHash,
                    x.CreatedBy, x.CreatedAtUtc, x.PeriodStart, x.PeriodEnd,
                    x.GroupCompanyIds
                }));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Reopens an exact sealed group payload after verifying its hash and root-company scope.</summary>
        [HttpGet("financial-statement-pack/snapshots/{snapshotHash}")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> GetGroupFinancialStatementSnapshot(string snapshotHash, CancellationToken ct)
        {
            try
            {
                var snapshot = await _groupSnapshots.GetAsync(CompanyId, snapshotHash, ct);
                if (snapshot == null) return NotFound();
                return Ok(new
                {
                    snapshotId = snapshot.SnapshotId, snapshotHash = snapshot.SnapshotHash,
                    snapshot.CreatedBy, snapshot.CreatedAtUtc, snapshot.PeriodStart,
                    snapshot.PeriodEnd, snapshot.GroupCompanyIds,
                    report = JsonDocument.Parse(snapshot.ReportJson).RootElement.Clone()
                });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("financial-statement-pack/snapshots/{snapshotHash}/issuance")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> GetGroupFinancialStatementIssuance(string snapshotHash, CancellationToken ct)
        {
            try { return Ok(await _reportIssuance.GetAsync(CompanyId, "group", snapshotHash, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("financial-statement-pack/snapshots/{snapshotHash}/issuance/review")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        [HasPermission(Permissions.ReportsIssuanceReview)]
        public async Task<IActionResult> ReviewGroupFinancialStatementSnapshot(string snapshotHash, [FromBody] ReportIssuanceDecisionRequest request, CancellationToken ct)
        {
            try { return Ok(await _reportIssuance.ReviewAsync(CompanyId, "group", snapshotHash, UserId, request.Note, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("financial-statement-pack/snapshots/{snapshotHash}/issuance/approve")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        [HasPermission(Permissions.ReportsIssuanceApprove)]
        public async Task<IActionResult> ApproveGroupFinancialStatementSnapshot(string snapshotHash, [FromBody] ReportIssuanceDecisionRequest request, CancellationToken ct)
        {
            try { return Ok(await _reportIssuance.ApproveAsync(CompanyId, "group", snapshotHash, UserId, request.Note, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("financial-statement-pack/snapshots/{snapshotHash}/issuance/publish")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        [HasPermission(Permissions.ReportsIssuancePublish)]
        public async Task<IActionResult> PublishGroupFinancialStatementSnapshot(string snapshotHash, [FromBody] ReportIssuanceDecisionRequest request, CancellationToken ct)
        {
            try { return Ok(await _reportIssuance.PublishAsync(CompanyId, "group", snapshotHash, UserId, request.Note, ct)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        /// <summary>Exports a previously sealed group pack; it never recalculates against current ledger data.</summary>
        [HttpGet("financial-statement-pack/snapshots/{snapshotHash}.pdf")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        [HasPermission(Permissions.ReportsExport)]
        public async Task<IActionResult> ExportGroupFinancialStatementSnapshotPdf(string snapshotHash, CancellationToken ct)
        {
            try
            {
                var snapshot = await _groupSnapshots.GetAsync(CompanyId, snapshotHash, ct);
                if (snapshot == null) return NotFound();
                using var document = JsonDocument.Parse(snapshot.ReportJson);
                var report = document.RootElement;
                var rows = ReportingDocumentExportService.Flatten(report)
                    .Select(x => (x.Field, x.Value)).ToList();
                var isComplete = report.TryGetProperty("reconciliation", out var reconciliation) &&
                    reconciliation.TryGetProperty("isComplete", out var completeValue) && completeValue.GetBoolean();
                rows.Insert(0, ("SnapshotHash", snapshot.SnapshotHash));
                rows.Insert(1, ("IssueStatus", isComplete ? "Complete — subject to approval" :
                    "DRAFT — outstanding reconciliation or disclosure limitations"));
                var bytes = ReportingDocumentExportService.CreatePdf(
                    "APEXERP GROUP FINANCIAL STATEMENT SNAPSHOT", rows, snapshot.PeriodEnd);
                return File(bytes, "application/pdf",
                    $"ApexERP-Group-Statement-Snapshot-{snapshot.PeriodEnd:yyyyMMdd}.pdf");
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Exports a previously sealed group pack to reproducible multi-sheet XLSX.</summary>
        [HttpGet("financial-statement-pack/snapshots/{snapshotHash}.xlsx")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        [HasPermission(Permissions.ReportsExport)]
        public async Task<IActionResult> ExportGroupFinancialStatementSnapshotXlsx(string snapshotHash, CancellationToken ct)
        {
            try
            {
                var snapshot = await _groupSnapshots.GetAsync(CompanyId, snapshotHash, ct);
                if (snapshot == null) return NotFound();
                using var document = JsonDocument.Parse(snapshot.ReportJson);
                var root = document.RootElement;
                var isComplete = root.TryGetProperty("reconciliation", out var reconciliation) &&
                    reconciliation.TryGetProperty("isComplete", out var completeValue) && completeValue.GetBoolean();
                var issueStatus = isComplete ? "Complete — subject to approval" :
                    "DRAFT — outstanding reconciliation or disclosure limitations";
                static IReadOnlyList<(string Field, string Value, bool IsNumber)> Rows(
                    JsonElement section, string hash, string status)
                {
                    var rows = ReportingDocumentExportService.Flatten(section).ToList();
                    rows.Insert(0, ("SnapshotHash", hash, false));
                    rows.Insert(1, ("IssueStatus", status, false));
                    return rows;
                }
                var sheets = new[]
                {
                    new ReportingExportSheet("Position", Rows(root.GetProperty("statementOfFinancialPosition"), snapshot.SnapshotHash, issueStatus)),
                    new ReportingExportSheet("Profit or Loss", Rows(root.GetProperty("incomeStatement"), snapshot.SnapshotHash, issueStatus)),
                    new ReportingExportSheet("Cash Flow", Rows(root.GetProperty("cashFlowStatement"), snapshot.SnapshotHash, issueStatus)),
                    new ReportingExportSheet("Changes in Equity", Rows(root.GetProperty("changesInEquity"), snapshot.SnapshotHash, issueStatus)),
                    new ReportingExportSheet("Notes", Rows(root.GetProperty("notes"), snapshot.SnapshotHash, issueStatus)),
                    new ReportingExportSheet("Reconciliation", Rows(root.GetProperty("reconciliation"), snapshot.SnapshotHash, issueStatus))
                };
                var bytes = ReportingDocumentExportService.CreateXlsx(sheets);
                return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"ApexERP-Group-Statement-Snapshot-{snapshot.PeriodEnd:yyyyMMdd}.xlsx");
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
            catch (KeyNotFoundException) { return BadRequest(new { error = "The stored group snapshot is missing a required statement section." }); }
        }

        /// <summary>Exports the current group statement pack as a deterministic draft PDF. Both group-read and export permissions are required.</summary>
        [HttpGet("financial-statement-pack.pdf")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        [HasPermission(Permissions.ReportsExport)]
        public async Task<IActionResult> ExportGroupFinancialStatementPackPdf(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct,
            [FromQuery] string? jurisdictionCode = null, [FromQuery] string? frameworkCode = null)
        {
            if (from == default || to == default || from.Date > to.Date ||
                (to.Date - from.Date).TotalDays > 3660)
                return BadRequest(new { error = "A valid group financial statement-pack period is required." });
            try
            {
                var pack = await _groupStatementPack.GetStatementPackAsync(CompanyId, from, to, ct, jurisdictionCode, frameworkCode);
                var serialized = SerializeGroupStatementPack(pack);
                var rows = ReportingDocumentExportService.Flatten(serialized.Report)
                    .Select(x => (x.Field, x.Value)).ToList();
                rows.Insert(0, ("ReportHash", serialized.Hash));
                rows.Insert(1, ("IssueStatus", pack.Reconciliation.IsComplete ? "Complete — subject to approval" : "DRAFT — outstanding reconciliation or disclosure limitations"));
                var bytes = ReportingDocumentExportService.CreatePdf(
                    "APEXERP GROUP FINANCIAL STATEMENT PACK", rows, to.Date);
                return File(bytes, "application/pdf", $"ApexERP-Group-Statement-Pack-{to:yyyyMMdd}.pdf");
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Exports the current group statement pack as a deterministic multi-sheet XLSX. Both group-read and export permissions are required.</summary>
        [HttpGet("financial-statement-pack.xlsx")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        [HasPermission(Permissions.ReportsExport)]
        public async Task<IActionResult> ExportGroupFinancialStatementPackXlsx(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct,
            [FromQuery] string? jurisdictionCode = null, [FromQuery] string? frameworkCode = null)
        {
            if (from == default || to == default || from.Date > to.Date ||
                (to.Date - from.Date).TotalDays > 3660)
                return BadRequest(new { error = "A valid group financial statement-pack period is required." });
            try
            {
                var pack = await _groupStatementPack.GetStatementPackAsync(CompanyId, from, to, ct, jurisdictionCode, frameworkCode);
                var serialized = SerializeGroupStatementPack(pack);
                static IReadOnlyList<(string Field, string Value, bool IsNumber)> AddHash(
                    JsonElement section, string hash, string issueStatus)
                {
                    var rows = ReportingDocumentExportService.Flatten(section).ToList();
                    rows.Insert(0, ("ReportHash", hash, false));
                    rows.Insert(1, ("IssueStatus", issueStatus, false));
                    return rows;
                }
                var status = pack.Reconciliation.IsComplete ? "Complete — subject to approval" :
                    "DRAFT — outstanding reconciliation or disclosure limitations";
                var root = serialized.Report;
                var sheets = new[]
                {
                    new ReportingExportSheet("Position", AddHash(root.GetProperty("statementOfFinancialPosition"), serialized.Hash, status)),
                    new ReportingExportSheet("Profit or Loss", AddHash(root.GetProperty("incomeStatement"), serialized.Hash, status)),
                    new ReportingExportSheet("Cash Flow", AddHash(root.GetProperty("cashFlowStatement"), serialized.Hash, status)),
                    new ReportingExportSheet("Changes in Equity", AddHash(root.GetProperty("changesInEquity"), serialized.Hash, status)),
                    new ReportingExportSheet("Notes", AddHash(root.GetProperty("notes"), serialized.Hash, status)),
                    new ReportingExportSheet("Reconciliation", AddHash(root.GetProperty("reconciliation"), serialized.Hash, status))
                };
                var bytes = ReportingDocumentExportService.CreateXlsx(sheets);
                return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"ApexERP-Group-Statement-Pack-{to:yyyyMMdd}.xlsx");
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Consolidated Balance Sheet + eliminations + non-controlling interest for the
        /// group rooted at this company (must be a parent).</summary>
        [HttpGet("consolidated-statements")]
        [HasPermission(Permissions.GroupConsolidationRead)]
        public async Task<IActionResult> GetConsolidatedStatements([FromQuery] DateTime? asOf)
        {
            try
            {
                var result = await _consolidation.ConsolidateAsync(CompanyId, asOf ?? DateTime.UtcNow);
                return Ok(result);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }
    }
}
