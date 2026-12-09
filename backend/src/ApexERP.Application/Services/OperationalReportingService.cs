using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record OperationalCurrencyTotal(string Currency, decimal Amount);
public sealed record ProcurementCurrencySummary(string Currency, int PurchaseOrders, decimal ApprovedCommitments);
public sealed record PayrollCurrencySummary(string Currency, int PostedRuns, int EmployeesPaid, decimal GrossPay, decimal NetPay);

public sealed record OperationalReportingSummary(
    DateTime AsOfDate,
    DateTime GeneratedAtUtc,
    string FunctionalCurrency,
    int ActiveInventoryItems,
    int BelowReorderItems,
    int OutOfStockItems,
    int InventoryValuationExceptions,
    decimal InventoryValue,
    decimal FifoInventoryValue,
    decimal AvcoInventoryValue,
    int ActiveFixedAssets,
    int DisposedFixedAssets,
    decimal FixedAssetNetBookValue,
    int PendingPurchaseOrderApprovals,
    IReadOnlyList<ProcurementCurrencySummary> ApprovedProcurementCommitments,
    IReadOnlyList<PayrollCurrencySummary> PostedPayroll,
    int ActiveGrants,
    IReadOnlyList<OperationalCurrencyTotal> GrantAwardsByCurrency,
    IReadOnlyList<OperationalCurrencyTotal> GrantBudgetsByCurrency,
    decimal GrantExpenseInFunctionalCurrency,
    int ActiveProjects,
    decimal ActiveProjectBudgets,
    int OpenWorkOrders,
    decimal OpenWorkOrderCost,
    int OpenFundCentres,
    decimal OpenAppropriations,
    int BankAccountsAwaitingCertification,
    decimal LatestBankReconciliationDifference);

/// <summary>
/// Read-only, company-scoped operating metrics spanning the main ERP subledgers. Monetary
/// values are either explicitly grouped by their transaction currency or labelled in the
/// company's functional currency; currencies are never silently added together.
/// </summary>
public sealed class OperationalReportingService
{
    private readonly ApexErpDbContext _db;

    public OperationalReportingService(ApexErpDbContext db) => _db = db;

    public async Task<OperationalReportingSummary> GetSummaryAsync(Guid companyId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("A reporting company is required.", nameof(companyId));
        var asOf = DateTime.UtcNow.Date;
        var functionalCurrency = await _db.Companies
            .Where(c => c.Id == companyId)
            .Select(c => c.FunctionalCurrency)
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("The selected company was not found in the current tenant.");

        // Inventory: FIFO value comes from remaining cost layers; AVCO value uses the
        // maintained moving average. Do not apply AVCO to FIFO items or add both measures.
        var inventoryItems = await _db.InventoryItems
            .Where(i => i.CompanyId == companyId && i.IsActive)
            .ToListAsync(ct);
        var fifoItemIds = inventoryItems.Where(i => i.ValuationMethod == ValuationMethod.FIFO).Select(i => i.Id).ToList();
        var fifoLayers = fifoItemIds.Count == 0
            ? new List<InventoryCostLayer>()
            : await _db.InventoryCostLayers
                .Where(l => l.CompanyId == companyId && fifoItemIds.Contains(l.InventoryItemId) && l.RemainingQuantity > 0)
                .ToListAsync(ct);
        var fifoValue = fifoLayers.Sum(l => l.RemainingQuantity * l.UnitCost);
        var avcoValue = inventoryItems
            .Where(i => i.ValuationMethod == ValuationMethod.AVCO)
            .Sum(i => i.QuantityOnHand * i.AverageCost);
        var inventoryValue = fifoValue + avcoValue;
        var fifoLayerQuantities = fifoLayers.GroupBy(l => l.InventoryItemId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.RemainingQuantity));
        var inventoryValuationExceptions = inventoryItems.Count(item =>
            item.ValuationMethod == ValuationMethod.FIFO
                ? Math.Abs(fifoLayerQuantities.GetValueOrDefault(item.Id) - item.QuantityOnHand) > 0.0001m
                : item.QuantityOnHand > 0m && item.AverageCost <= 0m);

        var fixedAssets = await _db.FixedAssets.Where(a => a.CompanyId == companyId).ToListAsync(ct);
        var activeAssets = fixedAssets.Where(a => a.Status == AssetStatus.Active).ToList();

        var purchaseOrders = await _db.PurchaseOrders
            .Where(p => p.CompanyId == companyId &&
                (p.Status == PurchaseOrderStatus.Approved || p.Status == PurchaseOrderStatus.Partial))
            .Include(p => p.Lines)
            .ToListAsync(ct);
        var procurementCommitments = purchaseOrders
            .GroupBy(p => string.IsNullOrWhiteSpace(p.Currency) || p.Lines.Count == 0
                ? "UNRECONCILED"
                : p.Currency!.Trim().ToUpperInvariant())
            .Select(g => new ProcurementCurrencySummary(g.Key, g.Count(), g.Sum(po =>
                po.Lines.Count == 0
                    ? po.Total
                    : po.Lines.Sum(line => Math.Max(0m, line.QuantityOrdered - line.QuantityReceived) * line.UnitCost))))
            .OrderBy(x => x.Currency)
            .ToList();
        var pendingPurchaseOrderApprovals = await _db.PurchaseOrders
            .CountAsync(p => p.CompanyId == companyId && p.Status == PurchaseOrderStatus.Submitted, ct);

        var payroll = await (
            from line in _db.PayrollLines
            join run in _db.PayrollRuns on line.PayrollRunId equals run.Id
            where run.CompanyId == companyId && run.Status == PayrollRunStatus.Posted && run.JournalEntryId != null
            group new { line, run } by run.Currency into g
            select new
            {
                Currency = g.Key,
                PostedRuns = g.Select(x => x.run.Id).Distinct().Count(),
                EmployeesPaid = g.Select(x => x.line.EmployeeId).Distinct().Count(),
                GrossPay = g.Sum(x => x.line.GrossPay),
                NetPay = g.Sum(x => x.line.NetPay)
            }).ToListAsync(ct);
        var payrollSummary = payroll
            .Select(x => new PayrollCurrencySummary(x.Currency, x.PostedRuns, x.EmployeesPaid, x.GrossPay, x.NetPay))
            .OrderBy(x => x.Currency)
            .ToList();

        var activeGrants = await _db.Grants
            .Where(g => g.CompanyId == companyId && g.Status == GrantStatus.Active)
            .Select(g => new { g.Id, g.Currency, g.AwardAmount })
            .ToListAsync(ct);
        var grantAwards = activeGrants
            .GroupBy(g => g.Currency)
            .Select(g => new OperationalCurrencyTotal(g.Key, g.Sum(x => x.AwardAmount)))
            .OrderBy(x => x.Currency)
            .ToList();
        var grantIds = activeGrants.Select(g => g.Id).ToList();
        var grantBudgets = grantIds.Count == 0
            ? new List<OperationalCurrencyTotal>()
            : await (
                from budget in _db.GrantBudgetLines
                join grant in _db.Grants on budget.GrantId equals grant.Id
                where grant.CompanyId == companyId && grantIds.Contains(grant.Id)
                group budget by grant.Currency into g
                select new OperationalCurrencyTotal(g.Key, g.Sum(x => x.BudgetAmount)))
                .OrderBy(x => x.Currency)
                .ToListAsync(ct);
        var grantExpense = await (
            from line in _db.JournalLines
            join journal in _db.JournalEntries on line.JournalEntryId equals journal.Id
            join account in _db.GlAccounts on line.GlAccountId equals account.Id
            where journal.CompanyId == companyId
                && (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                && line.GrantId.HasValue && grantIds.Contains(line.GrantId.Value)
                && account.Type == GlAccountType.Expense
            select line.BaseDebit - line.BaseCredit).SumAsync(ct);

        var activeProjects = await _db.Projects
            .Where(p => p.CompanyId == companyId && p.Status == ProjectStatus.Active)
            .Select(p => p.Budget)
            .ToListAsync(ct);
        var openWorkOrders = await _db.WorkOrders
            .Where(w => w.CompanyId == companyId && (w.Status == WorkOrderStatus.Released || w.Status == WorkOrderStatus.InProgress))
            .ToListAsync(ct);
        var openFundCentres = await _db.FundCentres
            .Where(f => f.CompanyId == companyId && !f.IsClosed)
            .Select(f => f.AppropriationAmount)
            .ToListAsync(ct);
        var latestBankReconciliations = (await _db.BankReconciliations
            .Where(r => r.CompanyId == companyId)
            .OrderByDescending(r => r.StatementDate)
            .ThenByDescending(r => r.CreatedAt)
            .ToListAsync(ct))
            .GroupBy(r => r.BankAccountId)
            .Select(g => g.First())
            .ToList();

        return new OperationalReportingSummary(
            asOf,
            DateTime.UtcNow,
            functionalCurrency,
            inventoryItems.Count,
            inventoryItems.Count(i => i.QuantityOnHand > 0 && i.QuantityOnHand <= i.ReorderLevel),
            inventoryItems.Count(i => i.QuantityOnHand <= 0),
            inventoryValuationExceptions,
            inventoryValue,
            fifoValue,
            avcoValue,
            activeAssets.Count,
            fixedAssets.Count(a => a.Status == AssetStatus.Disposed),
            activeAssets.Sum(a => a.CurrentNbv),
            pendingPurchaseOrderApprovals,
            procurementCommitments,
            payrollSummary,
            activeGrants.Count,
            grantAwards,
            grantBudgets,
            grantExpense,
            activeProjects.Count,
            activeProjects.Sum(),
            openWorkOrders.Count,
            openWorkOrders.Sum(w => w.TotalMaterialCost + w.TotalLabourCost + w.TotalOverheadCost),
            openFundCentres.Count,
            openFundCentres.Sum(),
            latestBankReconciliations.Count(r => !string.Equals(r.Status, "Certified", StringComparison.OrdinalIgnoreCase)),
            latestBankReconciliations.Sum(r => r.Difference));
    }
}
