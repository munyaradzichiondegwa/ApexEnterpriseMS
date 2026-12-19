using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record OperationalCurrencyTotal(string Currency, decimal Amount);
public sealed record ProcurementCurrencySummary(string Currency, int PurchaseOrders, decimal ApprovedCommitments);
public sealed record PayrollCurrencySummary(string Currency, int PostedRuns, int EmployeesPaid, decimal GrossPay, decimal NetPay);
public sealed record ReportDataCoverageItem(string Module, string Source, int RecordCount, string AvailabilityStatus, string ReconciliationStatus);
public sealed record ManagementPerformanceAccountLine(string AccountCode, string AccountName, string AccountType, decimal Amount);
public sealed record ManagementPerformanceMonth(int Year, int Month, decimal Revenue, decimal Expenses, decimal NetResult);
public sealed record ManagementPerformancePeriod(
    DateTime From, DateTime To, string FunctionalCurrency, decimal Revenue, decimal Expenses,
    decimal NetResult, int PostedJournalCount,
    decimal? NetMarginPercent,
    IReadOnlyList<ManagementPerformanceMonth> MonthlyTrend,
    IReadOnlyList<ManagementPerformanceAccountLine> AccountBreakdown);
public sealed record ManagementPerformanceComparison(
    ManagementPerformancePeriod Current, ManagementPerformancePeriod Comparative,
    decimal RevenueMovement, decimal ExpenseMovement, decimal NetResultMovement,
    decimal? RevenueMovementPercent, decimal? ExpenseMovementPercent, decimal? NetResultMovementPercent);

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
    IReadOnlyList<OperationalCurrencyTotal> LatestBankReconciliationDifferencesByCurrency);

/// <summary>
/// Read-only, company-scoped operating metrics spanning the main ERP subledgers. Monetary
/// values are either explicitly grouped by their transaction currency or labelled in the
/// company's functional currency; currencies are never silently added together.
/// </summary>
public sealed class OperationalReportingService
{
    private readonly ApexErpDbContext _db;

    public OperationalReportingService(ApexErpDbContext db) => _db = db;

    public async Task<ManagementPerformanceComparison> GetManagementPerformanceAsync(
        Guid companyId, DateTime from, DateTime to, DateTime compareFrom, DateTime compareTo,
        CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || from == default || to == default ||
            compareFrom == default || compareTo == default ||
            from.Date > to.Date || compareFrom.Date > compareTo.Date)
            throw new ArgumentException("Current and comparative management-reporting periods must both be valid.");
        if (_db.CurrentCompanyId.HasValue && _db.CurrentCompanyId.Value != companyId)
            throw new InvalidOperationException("Management reporting is restricted to the authenticated legal company.");

        var currency = await _db.Companies.Where(c => c.Id == companyId)
            .Select(c => c.FunctionalCurrency).SingleOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("The selected company was not found in the current tenant.");

        async Task<ManagementPerformancePeriod> BuildPeriod(DateTime periodFrom, DateTime periodTo)
        {
            var start = ReportingDates.StartInclusive(periodFrom);
            var endExclusive = ReportingDates.EndExclusive(periodTo);
            var rows = await (
                from line in _db.JournalLines
                join journal in _db.JournalEntries on line.JournalEntryId equals journal.Id
                join account in _db.GlAccounts on line.GlAccountId equals account.Id
                where journal.CompanyId == companyId && account.CompanyId == companyId &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.Source != JournalSource.YearEnd &&
                    journal.EntryDate >= start && journal.EntryDate < endExclusive &&
                    (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
                select new
                {
                    journal.Id,
                    journal.EntryDate,
                    AccountCode = account.Code,
                    AccountName = account.Name,
                    AccountType = account.Type,
                    line.BaseDebit,
                    line.BaseCredit
                }).ToListAsync(ct);

            var accountBreakdown = rows.GroupBy(x => new { x.AccountCode, x.AccountName, x.AccountType })
                .Select(g => new ManagementPerformanceAccountLine(
                    g.Key.AccountCode, g.Key.AccountName, g.Key.AccountType.ToString(),
                    g.Key.AccountType == GlAccountType.Income
                        ? g.Sum(x => x.BaseCredit - x.BaseDebit)
                        : g.Sum(x => x.BaseDebit - x.BaseCredit)))
                .OrderBy(x => x.AccountType).ThenBy(x => x.AccountCode).ToArray();
            var monthlyActivity = rows.GroupBy(x => new { x.EntryDate.Year, x.EntryDate.Month })
                .ToDictionary(g => (g.Key.Year, g.Key.Month), g =>
                {
                    var revenue = g.Where(x => x.AccountType == GlAccountType.Income).Sum(x => x.BaseCredit - x.BaseDebit);
                    var expenses = g.Where(x => x.AccountType == GlAccountType.Expense).Sum(x => x.BaseDebit - x.BaseCredit);
                    return (Revenue: revenue, Expenses: expenses);
                });
            // Keep zero-activity months in the series so charts and period comparisons do not
            // silently compress the calendar or imply that omitted months were not reported.
            var monthly = new List<ManagementPerformanceMonth>();
            var monthCursor = new DateTime(periodFrom.Year, periodFrom.Month, 1);
            var finalMonth = new DateTime(periodTo.Year, periodTo.Month, 1);
            while (monthCursor <= finalMonth)
            {
                var totals = monthlyActivity.GetValueOrDefault((monthCursor.Year, monthCursor.Month));
                monthly.Add(new ManagementPerformanceMonth(monthCursor.Year, monthCursor.Month,
                    totals.Revenue, totals.Expenses, totals.Revenue - totals.Expenses));
                monthCursor = monthCursor.AddMonths(1);
            }
            var revenueTotal = accountBreakdown.Where(x => x.AccountType == GlAccountType.Income.ToString()).Sum(x => x.Amount);
            var expenseTotal = accountBreakdown.Where(x => x.AccountType == GlAccountType.Expense.ToString()).Sum(x => x.Amount);
            var netResult = revenueTotal - expenseTotal;
            var netMargin = revenueTotal == 0m ? (decimal?)null : Math.Round(netResult / revenueTotal * 100m, 2);
            return new ManagementPerformancePeriod(periodFrom.Date, periodTo.Date, currency,
                revenueTotal, expenseTotal, netResult,
                rows.Select(x => x.Id).Distinct().Count(), netMargin, monthly, accountBreakdown);
        }

        var current = await BuildPeriod(from, to);
        var comparative = await BuildPeriod(compareFrom, compareTo);
        var revenueMovement = current.Revenue - comparative.Revenue;
        var expenseMovement = current.Expenses - comparative.Expenses;
        var netResultMovement = current.NetResult - comparative.NetResult;
        return new ManagementPerformanceComparison(current, comparative,
            revenueMovement, expenseMovement, netResultMovement,
            PercentageMovement(revenueMovement, comparative.Revenue),
            PercentageMovement(expenseMovement, comparative.Expenses),
            PercentageMovement(netResultMovement, comparative.NetResult));
    }

    private static decimal? PercentageMovement(decimal movement, decimal comparativeBase) =>
        comparativeBase == 0m ? null : Math.Round(movement / Math.Abs(comparativeBase) * 100m, 2);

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
        var reconciledBankAccountIds = latestBankReconciliations.Select(r => r.BankAccountId).Distinct().ToList();
        var bankAccountCurrencies = reconciledBankAccountIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.BankAccounts.Where(a => a.CompanyId == companyId && reconciledBankAccountIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.Currency, ct);
        var bankReconciliationDifferences = latestBankReconciliations
            .GroupBy(r => bankAccountCurrencies.GetValueOrDefault(r.BankAccountId, "UNRECONCILED"))
            .Select(g => new OperationalCurrencyTotal(g.Key, g.Sum(x => x.Difference)))
            .OrderBy(x => x.Currency)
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
            bankReconciliationDifferences);
    }
    /// <summary>
    /// Shows whether major ERP reporting sources contain records. This is a coverage inventory,
    /// not a reconciliation assertion: each source explicitly reports the reconciliation bridge
    /// that still needs to be run or reviewed.
    /// </summary>
    public async Task<IReadOnlyList<ReportDataCoverageItem>> GetDataCoverageAsync(Guid companyId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("A reporting company is required.", nameof(companyId));
        var items = new List<ReportDataCoverageItem>();

        async Task Add(string module, string source, Task<int> countTask, string reconciliation)
        {
            var count = await countTask;
            items.Add(new ReportDataCoverageItem(module, source, count,
                count == 0 ? "No records" : "Records present", reconciliation));
        }

        await Add("General Ledger", "Posted/reversed journal entries",
            _db.JournalEntries.CountAsync(x => x.CompanyId == companyId &&
                (x.Status == JournalStatus.Posted || x.Status == JournalStatus.Reversed), ct),
            "Run Trial Balance and Integrity Check; confirm the accounting equation and subledger control accounts.");

        await Add("Accounts Receivable", "AR invoices",
            _db.ArInvoices.CountAsync(x => x.CompanyId == companyId, ct),
            "AR-to-GL control-account reconciliation is not evaluated by this coverage check.");
        await Add("Accounts Payable", "AP invoices",
            _db.ApInvoices.CountAsync(x => x.CompanyId == companyId, ct),
            "AP-to-GL control-account reconciliation is not evaluated by this coverage check.");
        await Add("Cash & Banking", "Bank accounts",
            _db.BankAccounts.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile each bank account to statements and certify the latest reconciliation.");
        await Add("Cash & Banking", "Bank transactions",
            _db.BankTransactions.CountAsync(x => x.CompanyId == companyId, ct),
            "Match imported statement lines to cashbook entries and posted bank journals.");
        await Add("Cash & Banking", "Bank reconciliations",
            _db.BankReconciliations.CountAsync(x => x.CompanyId == companyId, ct),
            "Review unreconciled items, outstanding lodgements/payments and certification status.");
        await Add("Foreign Currency", "Exchange rates",
            _db.ExchangeRates.CountAsync(x => x.CompanyId == companyId, ct),
            "Validate rate source, rate type, effective date and translation/revaluation policy.");

        await Add("Inventory", "Inventory items",
            _db.InventoryItems.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile inventory valuation and movements to GL; inspect FIFO/AVCO valuation exceptions.");
        await Add("Inventory", "Inventory cost layers",
            _db.InventoryCostLayers.CountAsync(x => x.CompanyId == companyId, ct),
            "Confirm remaining layer quantities and cost-layer valuation agree to inventory quantities.");
        await Add("Inventory", "NRV assessments",
            _db.InventoryNrvAssessments.CountAsync(x => x.CompanyId == companyId, ct),
            "Review lower-of-cost-and-NRV assessments and write-down postings.");

        await Add("Fixed Assets", "Fixed asset register",
            _db.FixedAssets.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile cost, accumulated depreciation, impairment and net book value to GL.");
        await Add("Fixed Assets", "Depreciation entries",
            _db.DepreciationEntries.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile depreciation runs and accumulated depreciation to GL.");
        await Add("Fixed Assets", "Asset revaluations",
            _db.AssetRevaluations.CountAsync(x => x.CompanyId == companyId, ct),
            "Review valuation evidence, reserve movements and GL postings.");

        await Add("Procurement", "Purchase orders",
            _db.PurchaseOrders.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile approved commitments, receipts, accruals and supplier invoices.");
        await Add("Procurement", "Commitment ledger entries",
            _db.CommitmentLedgerEntries.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile open commitments and releases to approved procurement records.");
        await Add("Procurement", "Tender notices",
            _db.TenderNotices.CountAsync(x => x.CompanyId == companyId, ct),
            "Review tender lifecycle, award approvals and contract-to-PO traceability.");

        await Add("Payroll & HR", "Payroll runs",
            _db.PayrollRuns.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile posted payroll expense, net pay and statutory liabilities to GL.");
        await Add("Payroll & HR", "Employees",
            _db.Employees.CountAsync(x => x.CompanyId == companyId, ct),
            "Use permission-scoped headcount and employee-benefit reports; do not expose personal records in aggregate BI.");

        await Add("Sales & CRM", "Customers",
            _db.Customers.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile customer master data, credit limits and receivables control accounts.");
        await Add("Sales & CRM", "Sales orders",
            _db.SalesOrders.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile order fulfilment, invoicing, revenue recognition and contract liabilities.");
        await Add("Projects", "Projects",
            _db.Projects.CountAsync(x => x.CompanyId == companyId, ct),
            "Project actual-cost attribution requires a unique project dimension and GL reconciliation.");
        await Add("Projects", "Timesheets",
            _db.Timesheets.CountAsync(x => x.CompanyId == companyId, ct),
            "Review approved hours, labour costing and project cost postings.");

        await Add("Manufacturing", "Work orders",
            _db.WorkOrders.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile WIP, material/labour/overhead absorption and production variances to GL.");
        await Add("Manufacturing", "Bills of materials",
            _db.BomHeaders.CountAsync(x => x.CompanyId == companyId, ct),
            "Validate effective BOM versions, standard costs and engineering changes.");

        await Add("Grants & NGOs", "Grants",
            _db.Grants.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile donor restrictions, award balances, eligible expenditure and grant liabilities.");
        await Add("Grants & NGOs", "Grant budget lines",
            (from line in _db.GrantBudgetLines
             join grant in _db.Grants on line.GrantId equals grant.Id
             where grant.CompanyId == companyId
             select line.Id).CountAsync(ct),
            "Compare approved grant budgets with posted eligible expenditure and commitments.");
        await Add("Grants & NGOs", "Grant closeout checklists",
            _db.GrantCloseoutChecklists.CountAsync(x => x.CompanyId == companyId, ct),
            "Confirm final financial reports, asset disposition and donor closeout evidence.");

        await Add("Public Sector", "Public-sector budget versions",
            _db.PublicSectorBudgetVersions.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile original/final budget, actuals, commitments and cash/accrual basis.");
        await Add("Public Sector", "Budget execution actuals",
            _db.PublicSectorBudgetExecutionActuals.CountAsync(x => x.CompanyId == companyId, ct),
            "Validate budget-to-actual basis, source evidence and Treasury classifications.");
        await Add("Public Sector", "Cash period attestations",
            _db.PublicSectorCashPeriodAttestations.CountAsync(x => x.CompanyId == companyId, ct),
            "Review source completeness, certification and cash-to-budget reconciliation.");

        await Add("Tax", "Tax codes",
            _db.TaxCodes.CountAsync(x => x.CompanyId == companyId, ct),
            "Confirm tax code effective dates and reconcile tax control accounts to returns.");
        await Add("Tax", "Zimbabwe DSWT filings",
            _db.ZimbabweDswtFilings.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile withholding declarations, payments and ZIMRA submission receipts.");
        await Add("Tax", "Electronic commerce filings",
            _db.ZimbabweElectronicCommerceFilings.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile declared e-commerce revenue, tax and filing evidence.");

        await Add("Revenue Recognition", "Revenue contracts",
            _db.RevenueContracts.CountAsync(x => x.CompanyId == companyId, ct),
            "Review performance obligations, contract assets/liabilities and IFRS 15/ASC 606 policy.");
        await Add("Revenue Recognition", "Performance obligations",
            (from obligation in _db.PerformanceObligations
             join contract in _db.RevenueContracts on obligation.RevenueContractId equals contract.Id
             where contract.CompanyId == companyId
             select obligation.Id).CountAsync(ct),
            "Reconcile satisfaction schedules and recognised revenue to GL.");

        await Add("Impairment & Credit Risk", "Impairment assessments",
            _db.ImpairmentAssessments.CountAsync(x => x.CompanyId == companyId, ct),
            "Review impairment indicators, recoverable amounts and posted adjustments.");
        await Add("Impairment & Credit Risk", "ECL provision runs",
            _db.EclProvisionRuns.CountAsync(x => x.CompanyId == companyId, ct),
            "Reconcile IFRS 9/ASC 326 expected-credit-loss models, staging and provisions.");

        await Add("Group Reporting", "Intercompany transactions",
            _db.IntercompanyTransactions.CountAsync(x => x.CompanyId == companyId, ct),
            "Match counterparties and eliminate balances/transactions in the approved consolidation scope.");
        await Add("Financial Statements", "Financial statement disclosures",
            _db.FinancialStatementNotes.CountAsync(x => x.CompanyId == companyId, ct),
            "Review framework-required notes, evidence, comparatives and approval status.");
        await Add("Accounting Governance", "Accounting policy versions",
            _db.AccountingPolicyVersions.CountAsync(x => x.CompanyId == companyId, ct),
            "Confirm policy applicability, framework references, effective dates and approvals.");
        await Add("Accounting Governance", "Published statutory packs",
            _db.CompanySettings.CountAsync(x => x.CompanyId == companyId && x.Key.StartsWith("statutory-pack:"), ct),
            "Verify local statutory pack version, adoption basis, review and approval.");
        await Add("Accounting Governance", "Reporting framework profiles",
            _db.CompanySettings.CountAsync(x => x.CompanyId == companyId && x.Key.StartsWith("reporting.framework:"), ct),
            "Verify effective profile, standard-set edition, local endorsement, coverage and licensing.");
        await Add("Accounting Governance", "Materiality configurations",
            _db.MaterialityConfigurations.CountAsync(x => x.CompanyId == companyId, ct),
            "Confirm materiality thresholds and disclosure judgements are approved for the reporting entity.");

        return items;
    }

}
