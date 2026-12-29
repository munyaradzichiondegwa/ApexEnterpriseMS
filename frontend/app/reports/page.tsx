"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import AppShell from "@/components/AppShell";
import { useAuth } from "@/lib/auth";
import { api, extractErrorMessage } from "@/lib/api";
import FinancialTrendPanel from "@/components/FinancialTrendPanel";
import { downloadCsv } from "@/lib/exports";

type Tab = "tb" | "is" | "bs" | "equity" | "cashflow" | "notes" | "comparative" | "operations" | "coverage" | "forecast" | "reconciliation" | "scenarios" | "dimensions";
type DateRange = { from: string; to: string };
const dateRangeKey = (value: DateRange) => `${value.from}|${value.to}`;

const TABS: { key: Tab; label: string }[] = [
  { key: "bs", label: "1. Financial Position" },
  { key: "is", label: "2. Profit or Loss & OCI" },
  { key: "equity", label: "3. Changes in Equity" },
  { key: "cashflow", label: "4. Cash Flows" },
  { key: "notes", label: "5. Notes" },
  { key: "tb", label: "Trial Balance" },
  { key: "comparative", label: "Comparative Pack" },
  { key: "operations", label: "Operational Analytics" },
  { key: "coverage", label: "Data Coverage" },
  { key: "forecast", label: "Cash Forecast" },
  { key: "reconciliation", label: "Statement Reconciliation" },
  { key: "scenarios", label: "Management Scenarios" },
  { key: "dimensions", label: "Dimension Drill-down" },
];

export default function ReportsPage() {
  const { can, user } = useAuth();
  const [tab, setTab] = useState<Tab>("bs");
  const [trialBalance, setTrialBalance] = useState<any>(null);
  const [incomeStatement, setIncomeStatement] = useState<any>(null);
  const [balanceSheet, setBalanceSheet] = useState<any>(null);
  const [equity, setEquity] = useState<any>(null);
  const [cashFlow, setCashFlow] = useState<any>(null);
  const [notes, setNotes] = useState<any>(null);
  const [reportContext, setReportContext] = useState<any>(null);
  const [comparative, setComparative] = useState<any>(null);
  const [ifrs18Snapshot, setIfrs18Snapshot] = useState<any>(null);
  const [savedIfrs18Snapshots, setSavedIfrs18Snapshots] = useState<any[]>([]);
  const [operational, setOperational] = useState<any>(null);
  const [managementPerformance, setManagementPerformance] = useState<any>(null);
  const [dataCoverage, setDataCoverage] = useState<any[]>([]);
  const [cashForecast, setCashForecast] = useState<any>(null);
  const [scenarioAnalysis, setScenarioAnalysis] = useState<any>(null);
  const [scenarioInputs, setScenarioInputs] = useState({ horizonMonths: 12, actualsMonths: 3, revenueGrowth: 2, expenseGrowth: 1 });
  const [scenarioScopeType, setScenarioScopeType] = useState("company");
  const [scenarioScopeId, setScenarioScopeId] = useState("");
  const [scenarioCostCentreId, setScenarioCostCentreId] = useState("");
  const [scenarioPublicSectorFinancialYear, setScenarioPublicSectorFinancialYear] = useState(String(new Date().getFullYear()));
  const [dimensionType, setDimensionType] = useState("branch");
  const [dimensionOptions, setDimensionOptions] = useState<Record<string, any[]>>({});
  const [dimensionId, setDimensionId] = useState("");
  const [dimensionDrilldown, setDimensionDrilldown] = useState<any>(null);
  const [dimensionLoading, setDimensionLoading] = useState(false);
  const [reconciliationPack, setReconciliationPack] = useState<any>(null);
  const [fullStatementSnapshot, setFullStatementSnapshot] = useState<any>(null);
  const [savedFullStatementSnapshots, setSavedFullStatementSnapshots] = useState<any[]>([]);
  const [issuanceTimeline, setIssuanceTimeline] = useState<any>(null);
  const [issuanceNote, setIssuanceNote] = useState("");
  const [loading, setLoading] = useState(false);
  const [loadedKey, setLoadedKey] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const now = new Date();
  const [range, setRange] = useState<DateRange>({ from: new Date(now.getFullYear(), 0, 1).toISOString().slice(0, 10), to: now.toISOString().slice(0, 10) });
  const [compareRange, setCompareRange] = useState<DateRange>({
    from: new Date(now.getFullYear() - 1, 0, 1).toISOString().slice(0, 10),
    to: new Date(now.getFullYear() - 1, now.getMonth(), now.getDate()).toISOString().slice(0, 10)
  });

  useEffect(() => {
    let active = true;
    api.get(`/reports/balance-sheet?asOf=${range.to}`)
      .then(response => {
        if (active) {
          setBalanceSheet(response.data);
          setLoadedKey(dateRangeKey(range));
        }
      })
      .catch(e => { if (active) setError(extractErrorMessage(e)); });
    return () => { active = false; };
    // Initial report is intentionally loaded once; later date changes use the explicit Refresh action.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    let active = true;
    api.get(`/reports/context?asOf=${range.to}`)
      .then(response => { if (active) setReportContext(response.data); })
      .catch(() => { if (active) setReportContext(null); });
    return () => { active = false; };
  }, [range.to]);

  useEffect(() => {
    if (!user?.companyId) return;
    let active = true;
    const company = user.companyId;
    const year = Number(range.to.slice(0, 4)) || new Date().getFullYear();
    Promise.all([
      api.get(`/organisation/companies/${company}/branches`).catch(() => ({ data: [] })),
      api.get(`/organisation/companies/${company}/cost-centres`).catch(() => ({ data: [] })),
      api.get(`/organisation/companies/${company}/segments`).catch(() => ({ data: [] })),
      api.get(`/public-sector/fund-centres?year=${year}`).catch(() => ({ data: [] })),
      api.get("/grants").catch(() => ({ data: [] })),
      api.get("/projects").catch(() => ({ data: [] }))
    ]).then(([branches, costCentres, segments, fundCentres, grants, projects]) => {
      if (!active) return;
      const options: Record<string, any[]> = {
        branch: branches.data ?? [],
        "cost-centre": costCentres.data ?? [],
        segment: segments.data ?? [],
        "fund-centre": fundCentres.data ?? [],
        grant: grants.data ?? [],
        project: projects.data ?? []
      };
      setDimensionOptions(options);
      setDimensionId(current => (options[dimensionType] ?? []).some((x: any) => x.id === current)
        ? current : ((options[dimensionType] ?? [])[0]?.id ?? ""));
    });
    return () => { active = false; };
  }, [user?.companyId, range.to, dimensionType]);

  const fmt = (n: number) => (n ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  type ExportRow = { section: string; code?: string; name?: string; amount?: number; debit?: number; credit?: number; details?: string };

  function clearLoadedReports() {
    setTrialBalance(null);
    setIncomeStatement(null);
    setBalanceSheet(null);
    setEquity(null);
    setCashFlow(null);
    setNotes(null);
    setComparative(null);
    setIfrs18Snapshot(null);
    setOperational(null);
    setManagementPerformance(null);
    setDataCoverage([]);
    setCashForecast(null);
    setScenarioAnalysis(null);
    setDimensionDrilldown(null);
    setReconciliationPack(null);
    setFullStatementSnapshot(null);
    setSavedFullStatementSnapshots([]);
    setLoadedKey(null);
    setError(null);
  }

  function changeRange(next: DateRange) {
    setRange(next);
    clearLoadedReports();
  }

  function changeCompareRange(next: DateRange) {
    setCompareRange(next);
    setComparative(null);
    setIfrs18Snapshot(null);
    setLoadedKey(null);
  }

  function exportCurrentReport() {
    if (!currentReportLoaded) return;
    const rows: ExportRow[] = [
      { section: "Report Metadata", name: "Reporting entity", details: reportContext?.companyName ?? "Not available" },
      { section: "Report Metadata", name: "Framework", details: reportContext?.reportingFramework ?? "Not configured" },
      { section: "Report Metadata", name: "Jurisdiction", details: reportContext?.jurisdictionCode ?? "Not configured" },
      { section: "Report Metadata", name: "Accounting basis", details: reportContext?.accountingBasis ?? "Not available" },
      { section: "Report Metadata", name: "Functional currency", details: reportContext?.functionalCurrency ?? "Not available" },
      { section: "Report Metadata", name: "Period", details: `${range.from} to ${range.to}` }
    ];
    if (tab === "tb" && trialBalance) {
      trialBalance.lines.forEach((line: any) => rows.push({ section: "Trial Balance", code: line.code, name: line.name, debit: line.debit, credit: line.credit }));
    } else if (tab === "is" && incomeStatement) {
      incomeStatement.incomeLines.forEach((line: any) => rows.push({ section: "Income", code: line.code, name: line.name, debit: line.debit, credit: line.credit }));
      incomeStatement.expenseLines.forEach((line: any) => rows.push({ section: "Expense", code: line.code, name: line.name, debit: line.debit, credit: line.credit }));
      incomeStatement.ociLines.forEach((line: any) => rows.push({ section: "Other Comprehensive Income", name: line.accountName, amount: line.amount, details: String(line.category) }));
      rows.push({ section: "Net Profit", amount: incomeStatement.netProfit });
      rows.push({ section: "Total Comprehensive Income", amount: incomeStatement.totalComprehensiveIncome });
    } else if (tab === "bs" && balanceSheet) {
      for (const [section, lines, total] of [["Assets", balanceSheet.assets, balanceSheet.totalAssets], ["Liabilities", balanceSheet.liabilities, balanceSheet.totalLiabilities], ["Equity", balanceSheet.equity, balanceSheet.totalEquity]] as any[]) {
        lines.forEach((line: any) => rows.push({ section, code: line.code, name: line.name, debit: line.debit, credit: line.credit }));
        rows.push({ section: section + " Total", amount: total });
      }
    } else if (tab === "equity" && equity) {
      equity.accounts.forEach((line: any) => rows.push({ section: "Changes in Equity", name: line.accountName, amount: line.closingBalance, details: `Opening ${line.openingBalance}; profit ${line.profitForPeriod}; OCI ${line.ociMovement}; dividends ${line.dividendsDeclared}; share capital ${line.shareCapitalMovement}; other ${line.otherMovement}` }));
    } else if (tab === "cashflow" && cashFlow) {
      rows.push({ section: "Operating Activities", name: "Net Profit", amount: cashFlow.netProfit });
      cashFlow.operatingAdjustments.forEach((line: any) => rows.push({ section: "Operating Activities", name: line.label, amount: line.amount }));
      cashFlow.investingActivities.forEach((line: any) => rows.push({ section: "Investing Activities", name: line.label, amount: line.amount }));
      cashFlow.financingActivities.forEach((line: any) => rows.push({ section: "Financing Activities", name: line.label, amount: line.amount }));
      rows.push({ section: "Effect of Exchange Rate Changes on Cash", amount: cashFlow.fxEffectOnCash });
      rows.push({ section: "Net Increase in Cash", amount: cashFlow.netIncreaseInCash });
      rows.push({ section: "Cash at Start", amount: cashFlow.cashAtStart });
      rows.push({ section: "Cash at End", amount: cashFlow.cashAtEnd });
      rows.push({ section: "Cash Reconciliation Difference", amount: cashFlow.reconciliationDifference });
      cashFlow.nonCashInvestingAndFinancing?.forEach((line: any) => rows.push({ section: "Non-cash Investing/Financing", name: line.label, amount: line.amount }));
      cashFlow.classificationExceptions?.forEach((line: string) => rows.push({ section: "Cash-flow Classification Exception", details: line }));
    } else if (tab === "notes" && notes) {
      rows.push({ section: "Accounting Policies", details: notes.accountingPoliciesNote });
      notes.propertyPlantEquipment.forEach((line: any) => rows.push({ section: "Property, Plant & Equipment", name: line.categoryName, amount: line.closingNbv, details: `Opening cost ${line.openingCost}; additions ${line.additions}; disposals ${line.disposalsAtCost}; revaluations ${line.revaluations}; depreciation ${line.depreciationCharge}` }));
      notes.inventory.forEach((line: any) => rows.push({ section: "Inventory", name: line.itemName, amount: line.totalValue, details: `Method ${line.valuationMethod}; quantity ${line.quantityOnHand}; average cost ${line.averageCost}` }));
      notes.tradeReceivablesAgeing.forEach((line: any) => rows.push({ section: "Trade Receivables Ageing", name: line.customerName, details: `Current ${line.current}; 30d ${line.days30}; 60d ${line.days60}; 90d+ ${line.days90Plus}` }));
      notes.tradePayablesAgeing.forEach((line: any) => rows.push({ section: "Trade Payables Ageing", name: line.supplierName, details: `Current ${line.current}; 30d ${line.days30}; 60d ${line.days60}; 90d+ ${line.days90Plus}` }));
      notes.relatedPartyTransactions.forEach((line: any) => rows.push({ section: "Related Party Transactions", name: line.counterpartyCompanyName, amount: line.amount, details: `Direction ${line.direction}; status ${line.status}` }));
      notes.segmentReporting.forEach((line: any) => rows.push({ section: "Segment Reporting", name: line.segmentName, amount: line.result, details: `Revenue ${line.revenue}; expense ${line.expense}` }));
      notes.otherDisclosures.forEach((line: any) => rows.push({ section: "Other Disclosures", name: line.noteTitle, details: line.noteBody }));
    } else if (tab === "coverage" && dataCoverage.length > 0) {
      dataCoverage.forEach((item: any) => rows.push({
        section: item.module, name: item.source, amount: item.recordCount,
        details: `${item.availabilityStatus}; ${item.reconciliationStatus}`
      }));
    } else if (tab === "operations" && operational) {
      [
        ["Active inventory items", operational.activeInventoryItems],
        ["Below reorder level", operational.belowReorderItems],
        ["Out of stock", operational.outOfStockItems],
        ["Inventory value", operational.inventoryValue],
        ["Active fixed assets", operational.activeFixedAssets],
        ["Fixed asset net book value", operational.fixedAssetNetBookValue],
        ["Pending PO approvals", operational.pendingPurchaseOrderApprovals],
        ["Active grants", operational.activeGrants],
        ["Grant expense", operational.grantExpenseInFunctionalCurrency],
        ["Active projects", operational.activeProjects],
        ["Active project budgets", operational.activeProjectBudgets],
        ["Open work orders", operational.openWorkOrders],
        ["Open work order cost", operational.openWorkOrderCost],
        ["Open fund centres", operational.openFundCentres],
        ["Open appropriations", operational.openAppropriations],
        ["Bank reconciliations awaiting certification", operational.bankAccountsAwaitingCertification],
      ].forEach(([name, amount]: any) => rows.push({ section: "Operational Analytics", name, amount, details: operational.functionalCurrency }));
      operational.approvedProcurementCommitments.forEach((line: any) => rows.push({ section: "Approved Procurement Commitments", name: line.currency, amount: line.approvedCommitments, details: `${line.purchaseOrders} purchase orders` }));
      operational.postedPayroll.forEach((line: any) => rows.push({ section: "Posted Payroll", name: line.currency, amount: line.grossPay, details: `${line.postedRuns} runs; ${line.employeesPaid} employees; net ${line.netPay}` }));
      operational.grantAwardsByCurrency.forEach((line: any) => rows.push({ section: "Grant Awards", name: line.currency, amount: line.amount }));
      operational.grantBudgetsByCurrency.forEach((line: any) => rows.push({ section: "Grant Budgets", name: line.currency, amount: line.amount }));
      operational.latestBankReconciliationDifferencesByCurrency.forEach((line: any) => rows.push({ section: "Latest Bank Reconciliation Difference", name: line.currency, amount: line.amount }));
      if (managementPerformance) {
        const current = managementPerformance.current;
        const prior = managementPerformance.comparative;
        rows.push(
          { section: "Management Financial Performance", name: "Current revenue", amount: current.revenue, details: current.functionalCurrency },
          { section: "Management Financial Performance", name: "Comparative revenue", amount: prior.revenue, details: prior.functionalCurrency },
          { section: "Management Financial Performance", name: "Revenue movement", amount: managementPerformance.revenueMovement },
          { section: "Management Financial Performance", name: "Current expenses", amount: current.expenses, details: current.functionalCurrency },
          { section: "Management Financial Performance", name: "Comparative expenses", amount: prior.expenses, details: prior.functionalCurrency },
          { section: "Management Financial Performance", name: "Expense movement", amount: managementPerformance.expenseMovement },
          { section: "Management Financial Performance", name: "Current net result", amount: current.netResult, details: current.functionalCurrency },
          { section: "Management Financial Performance", name: "Comparative net result", amount: prior.netResult, details: prior.functionalCurrency },
          { section: "Management Financial Performance", name: "Net result movement", amount: managementPerformance.netResultMovement }
        );
        current.monthlyTrend.forEach((line: any) => rows.push({
          section: "Management Monthly Trend", name: `${line.year}-${String(line.month).padStart(2, "0")}`,
          amount: line.netResult, details: `Revenue ${line.revenue}; expenses ${line.expenses}`
        }));
        current.accountBreakdown.forEach((line: any) => rows.push({
          section: "Management GL Account Detail", code: line.accountCode,
          name: line.accountName, amount: line.amount, details: line.accountType
        }));
      }
    } else if (tab === "forecast" && cashForecast) {
      rows.push({ section: "Cash Forecast Metadata", name: "As of", details: cashForecast.asOf });
      rows.push({ section: "Cash Forecast Metadata", name: "Basis", details: cashForecast.basis });
      rows.push({ section: "Cash Forecast Metadata", name: "Opening cash", amount: cashForecast.openingCash });
      cashForecast.weeks.forEach((week: any) => rows.push({ section: "Week " + week.week, name: "Cash forecast", amount: week.closing, details: "Inflow " + week.inflow + "; outflow " + week.outflow + "; net " + week.net }));
      rows.push({ section: "Cash Forecast Summary", name: "Lowest projected closing cash", amount: cashForecast.lowestClosing });
    } else if (tab === "reconciliation" && reconciliationPack?.reconciliation) {
      rows.push({ section: "Reconciliation Summary", name: "Overall status", details: reconciliationPack.reconciliation.isReconciled ? "Reconciled" : "Exceptions require review" });
      if (fullStatementSnapshot?.snapshotHash) rows.push({ section: "Snapshot Metadata", name: "Snapshot SHA-256", details: fullStatementSnapshot.snapshotHash });
      reconciliationPack.reconciliation.checks.forEach((check: any) => rows.push({
        section: "Statement Reconciliation", code: check.code, name: check.description,
        amount: check.difference, details: `${check.passed ? "Passed" : "Failed"}; ${check.evidence}`
      }));
    } else if (tab === "comparative" && comparative) {
      const currentContext = comparative.currentReportingContext;
      const comparativeContext = comparative.comparativeReportingContext;
      rows.push(
        { section: "Current Period Framework", name: "Framework", details: currentContext?.reportingFramework ?? "Not configured" },
        { section: "Current Period Framework", name: "Standard set", details: currentContext?.standardSetEdition ?? "Not versioned" },
        { section: "Current Period Framework", name: "Profile coverage", details: currentContext?.frameworkCoverageStatus ?? "not-versioned" },
        { section: "Comparative Period Framework", name: "Framework", details: comparativeContext?.reportingFramework ?? "Not configured" },
        { section: "Comparative Period Framework", name: "Standard set", details: comparativeContext?.standardSetEdition ?? "Not versioned" },
        { section: "Comparative Period Framework", name: "Profile coverage", details: comparativeContext?.frameworkCoverageStatus ?? "not-versioned" }
      );
      const current = comparative.current;
      const prior = comparative.comparative;
      const bridge = comparative.ifrs18OperatingExpenseComparativeBridge;
      if (bridge) {
        const expenseSection = bridge.comparativeMustRemainAsReported
          ? "IFRS 18 Expense Assessment Impact (Disclosure only)"
          : "IFRS 18 Comparative Reclassification";
        rows.push({ section: expenseSection, name: "Bridge status", details: bridge.status });
        rows.push({ section: expenseSection, name: "Source fingerprint", details: bridge.sourceFingerprint });
        bridge.lineAdjustments.forEach((line: any) => rows.push({
          section: expenseSection, name: line.line,
          amount: line.movement,
          details: `Originally reported ${line.originallyReported}; analysis ${line.restated}; movement ${line.movement}`
        }));
      }
      const categoryBridge = comparative.ifrs18ProfitOrLossComparativeBridge;
      if (categoryBridge) {
        const categorySection = categoryBridge.comparativeMustRemainAsReported
          ? "IFRS 18 Assessment Impact (Disclosure only)"
          : "IFRS 18 Profit-or-loss Category Reclassification";
        rows.push({ section: categorySection, name: "Bridge status", details: categoryBridge.status });
        rows.push({ section: categorySection, name: "Source fingerprint", details: categoryBridge.sourceFingerprint });
        categoryBridge.categoryAdjustments.forEach((line: any) => rows.push({
          section: categorySection, name: line.category,
          amount: line.movement,
          details: `Originally reported ${line.originallyReported}; analysis ${line.restated}; movement ${line.movement}`
        }));
        categoryBridge.accountLineAdjustments.forEach((line: any) => rows.push({
          section: categorySection, name: line.accountCode + " — " + line.accountName,
          amount: line.movement,
          details: `Original category ${line.originallyReportedCategory ?? "unmapped"}; analysis category ${line.restatedCategory ?? "unmapped"}; originally reported ${line.originallyReported}; analysis ${line.restated}; movement ${line.movement}`
        }));
        const activityChange = categoryBridge.businessActivityAssessmentChange;
        if (activityChange) {
          rows.push({ section: "IFRS 18 B41 Assessment Change", name: "Effective date", details: activityChange.effectiveFrom });
          rows.push({ section: "IFRS 18 B41 Assessment Change", name: "Disclosure status", details: activityChange.status });
          rows.push({
            section: "IFRS 18 B41 Assessment Change", name: "Current period before change",
            amount: activityChange.currentPeriodBeforeChange?.profitOrLoss ?? 0,
            details: activityChange.currentPeriodBeforeChange ? "Segment totals before the effective date" : "No pre-change segment in the current reporting period"
          });
          rows.push({ section: "IFRS 18 B41 Assessment Change", name: "Current period after change", amount: activityChange.currentPeriodAfterChange.profitOrLoss });
          (activityChange.currentPeriodBeforeChange?.categories ?? []).forEach((line: any) => rows.push({
            section: "IFRS 18 B41 Current-period pre-change categories", name: line.category, amount: line.amount
          }));
          activityChange.currentPeriodAfterChange.categories.forEach((line: any) => rows.push({
            section: "IFRS 18 B41 Current-period post-change categories", name: line.category, amount: line.amount
          }));
          activityChange.priorPeriodAffectedItems.forEach((line: any) => rows.push({
            section: "IFRS 18 B41 Prior-period affected items",
            name: line.accountCode + " — " + line.accountName,
            amount: line.originallyReported,
            details: `Previously ${line.originallyReportedCategory ?? "unmapped"}; under new assessment ${line.restatedCategory ?? "unmapped"}`
          }));
        }
      }
      const metrics = [
        ["Revenue", current.incomeStatement.totalIncome, prior.incomeStatement.totalIncome],
        ["Expenses", current.incomeStatement.totalExpense, prior.incomeStatement.totalExpense],
        ["Net profit", current.incomeStatement.netProfit, prior.incomeStatement.netProfit],
        ["Total assets", current.balanceSheet.totalAssets, prior.balanceSheet.totalAssets],
        ["Total liabilities", current.balanceSheet.totalLiabilities, prior.balanceSheet.totalLiabilities],
        ["Total equity", current.balanceSheet.totalEquity, prior.balanceSheet.totalEquity],
        ["Operating cash flow", current.cashFlowStatement.netCashFromOperating, prior.cashFlowStatement.netCashFromOperating],
        ["Investing cash flow", current.cashFlowStatement.netCashFromInvesting, prior.cashFlowStatement.netCashFromInvesting],
        ["Financing cash flow", current.cashFlowStatement.netCashFromFinancing, prior.cashFlowStatement.netCashFromFinancing],
        ["Cash at end", current.cashFlowStatement.cashAtEnd, prior.cashFlowStatement.cashAtEnd]
      ] as [string, number, number][];
      metrics.forEach(([name, currentValue, priorValue]) => rows.push({
        section: "Comparative Statement Pack", name, amount: currentValue - priorValue,
        details: `Current ${currentValue}; comparative ${priorValue}; variance ${currentValue - priorValue}`
      }));
    } else if (tab === "dimensions" && dimensionDrilldown) {
      rows.push(
        { section: "Dimension Drill-down", name: "Dimension type", details: dimensionDrilldown.dimensionType },
        { section: "Dimension Drill-down", name: "Dimension ID", details: dimensionDrilldown.dimensionId },
        { section: "Dimension Drill-down", name: "Functional currency", details: dimensionDrilldown.functionalCurrency },
        { section: "Dimension Drill-down", name: "Total debit", amount: dimensionDrilldown.totalDebit },
        { section: "Dimension Drill-down", name: "Total credit", amount: dimensionDrilldown.totalCredit },
        { section: "Dimension Drill-down", name: "Total net", amount: dimensionDrilldown.totalNet }
      );
      dimensionDrilldown.rows.forEach((line: any) => rows.push({
        section: "Dimension GL Detail", code: line.accountCode, name: line.accountName,
        amount: line.net, debit: line.debit, credit: line.credit,
        details: `${String(line.month).slice(0, 7)}; ${line.journalSource}; ${line.currency}; ${line.journalCount} journals; ${line.lineCount} lines`
      }));
    }
    if (rows.length === 0) return;
    downloadCsv(`apexerp-${tab}-${range.from}-${range.to}`, rows, [
      { header: "Section", value: row => row.section },
      { header: "Code", value: row => row.code },
      { header: "Name", value: row => row.name },
      { header: "Amount", value: row => row.amount },
      { header: "Debit", value: row => row.debit },
      { header: "Credit", value: row => row.credit },
      { header: "Details", value: row => row.details }
    ]);
  }

  async function downloadStatementDocument(format: "pdf" | "xlsx") {
    if (!range.from || !range.to || range.from > range.to) return;
    setError(null);
    try {
      const comparativeExport = tab === "comparative" && comparative;
      let snapshotQuery = "";
      if (comparativeExport && comparative.ifrs18OperatingExpenseComparativeBridge?.complete) {
        const sealed = ifrs18Snapshot ?? (await api.post("/reports/ifrs18/operating-expense-disclosure-snapshots", {
          compareFrom: compareRange.from, compareTo: compareRange.to,
          currentFrom: range.from, currentTo: range.to
        })).data;
        setIfrs18Snapshot(sealed);
        setSavedIfrs18Snapshots((previous: any[]) => [sealed, ...previous.filter(x => x.snapshotHash !== sealed.snapshotHash)]);
        setComparative((previous: any) => previous ? { ...previous, ifrs18OperatingExpenseComparativeBridge: sealed.comparativeBridge } : previous);
        snapshotQuery = `&snapshotHash=${encodeURIComponent(sealed.snapshotHash)}`;
      }
      if (!comparativeExport && fullStatementSnapshot?.snapshotHash) {
        snapshotQuery = `&snapshotHash=${encodeURIComponent(fullStatementSnapshot.snapshotHash)}`;
      }
      const endpoint = comparativeExport
        ? `/reports/comparative-statement-pack.${format}?from=${range.from}&to=${range.to}&compareFrom=${compareRange.from}&compareTo=${compareRange.to}${snapshotQuery}`
        : `/reports/full-statement-pack.${format}?from=${range.from}&to=${range.to}${snapshotQuery}`;
      const response = await api.get(endpoint, { responseType: "blob" });
      const mime = format === "pdf" ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
      const blob = new Blob([response.data], { type: mime });
      const url = URL.createObjectURL(blob);
      const anchor = document.createElement("a");
      anchor.href = url;
      anchor.download = `ApexERP-Financial-Statements-${range.to.replaceAll("-", "")}.${format}`;
      document.body.appendChild(anchor);
      anchor.click();
      anchor.remove();
      URL.revokeObjectURL(url);
    } catch (e) {
      setError(extractErrorMessage(e));
    }
  }

  async function openSavedIfrs18Snapshot(snapshot: any) {
    const bridge = snapshot?.comparativeBridge;
    if (!bridge) return;
    setError(null);
    setLoading(true);
    try {
      const currentRange = { from: String(bridge.currentPeriodStart).slice(0, 10), to: String(bridge.currentPeriodEnd).slice(0, 10) };
      const priorRange = { from: String(bridge.comparativePeriodStart).slice(0, 10), to: String(bridge.comparativePeriodEnd).slice(0, 10) };
      const response = await api.get(`/reports/comparative-statement-pack?from=${currentRange.from}&to=${currentRange.to}&compareFrom=${priorRange.from}&compareTo=${priorRange.to}`);
      setRange(currentRange);
      setCompareRange(priorRange);
      setComparative({
        ...response.data,
        ifrs18OperatingExpenseComparativeBridge: bridge,
        ifrs18ProfitOrLossComparativeBridge: snapshot.profitOrLossComparativeBridge ?? response.data.ifrs18ProfitOrLossComparativeBridge
      });
      setIfrs18Snapshot(snapshot);
      setLoadedKey(`${dateRangeKey(currentRange)}|${dateRangeKey(priorRange)}`);
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  async function sealFullStatementSnapshot() {
    if (!reconciliationPack || !range.from || !range.to) return;
    setError(null);
    setLoading(true);
    try {
      const response = await api.post("/reports/full-statement-snapshots", { from: range.from, to: range.to });
      setFullStatementSnapshot(response.data);
      setIssuanceTimeline(response.data.issuance);
      setIssuanceNote("");
      setSavedFullStatementSnapshots((previous: any[]) => [
        { snapshotId: response.data.snapshotId, companyId: response.data.companyId,
          createdBy: response.data.createdBy, createdAtUtc: response.data.createdAtUtc,
          periodStart: response.data.periodStart, periodEnd: response.data.periodEnd,
          snapshotHash: response.data.snapshotHash },
        ...previous.filter(x => x.snapshotHash !== response.data.snapshotHash)
      ]);
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  async function openFullStatementSnapshot(snapshot: any) {
    setError(null);
    setLoading(true);
    try {
      const response = await api.get(`/reports/full-statement-snapshots/${encodeURIComponent(snapshot.snapshotHash)}`);
      const report = response.data.report;
      const nextRange = { from: String(report.periodStart).slice(0, 10), to: String(report.periodEnd).slice(0, 10) };
      setRange(nextRange);
      setReconciliationPack(report);
      setFullStatementSnapshot(response.data);
      const issuance = await api.get(`/reports/full-statement-snapshots/${encodeURIComponent(snapshot.snapshotHash)}/issuance`);
      setIssuanceTimeline(issuance.data);
      setIssuanceNote("");
      setLoadedKey(dateRangeKey(nextRange));
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  async function transitionFullStatementIssuance(action: "review" | "approve" | "publish") {
    const hash = fullStatementSnapshot?.snapshotHash;
    if (!hash) return;
    if (issuanceNote.trim().length < 5) {
      setError("Enter a reason or publication authority reference of at least five characters.");
      return;
    }
    setError(null);
    setLoading(true);
    try {
      const response = await api.post(
        `/reports/full-statement-snapshots/${encodeURIComponent(hash)}/issuance/${action}`,
        { note: issuanceNote.trim() }
      );
      setIssuanceTimeline(response.data);
      setIssuanceNote("");
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  async function sealIfrs18ComparativeSnapshot() {
    if (!comparative?.ifrs18OperatingExpenseComparativeBridge?.complete) return;
    setError(null);
    setLoading(true);
    try {
      const response = await api.post("/reports/ifrs18/operating-expense-disclosure-snapshots", {
        compareFrom: compareRange.from, compareTo: compareRange.to,
        currentFrom: range.from, currentTo: range.to
      });
      setIfrs18Snapshot(response.data);
      setSavedIfrs18Snapshots((previous: any[]) => [response.data, ...previous.filter(x => x.snapshotHash !== response.data.snapshotHash)]);
      setComparative((previous: any) => previous ? {
        ...previous,
        ifrs18OperatingExpenseComparativeBridge: response.data.comparativeBridge,
        ifrs18ProfitOrLossComparativeBridge: response.data.profitOrLossComparativeBridge
      } : previous);
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  const expectedLoadedKey = tab === "comparative"
    ? `${dateRangeKey(range)}|${dateRangeKey(compareRange)}`
    : dateRangeKey(range);
  const currentReportLoaded = loadedKey === expectedLoadedKey && (
    (tab === "tb" && !!trialBalance) || (tab === "is" && !!incomeStatement) ||
    (tab === "bs" && !!balanceSheet) || (tab === "equity" && !!equity) ||
    (tab === "cashflow" && !!cashFlow) || (tab === "notes" && !!notes) ||
    (tab === "comparative" && !!comparative) || (tab === "operations" && !!operational) || (tab === "coverage" && dataCoverage.length > 0) || (tab === "forecast" && !!cashForecast) || (tab === "reconciliation" && !!reconciliationPack) || (tab === "scenarios" && !!scenarioAnalysis) || (tab === "dimensions" && !!dimensionDrilldown)
  );

  async function selectTab(t: Tab) {
    setTab(t);
    setError(null);
    setLoading(true);
    setLoadedKey(null);
    if (t === "tb") setTrialBalance(null);
    if (t === "is") setIncomeStatement(null);
    if (t === "bs") setBalanceSheet(null);
    if (t === "equity") setEquity(null);
    if (t === "cashflow") setCashFlow(null);
    if (t === "notes") setNotes(null);
    if (t === "comparative") { setComparative(null); setIfrs18Snapshot(null); setSavedIfrs18Snapshots([]); }
    if (t === "operations") { setOperational(null); setManagementPerformance(null); }
    if (t === "coverage") setDataCoverage([]);
    if (t === "forecast") setCashForecast(null);
    if (t === "reconciliation") setReconciliationPack(null);
    if (t === "scenarios") setScenarioAnalysis(null);
    if (t === "dimensions") setDimensionDrilldown(null);
    try {
      if (t === "tb") setTrialBalance((await api.get(`/reports/trial-balance?asOf=${range.to}`)).data);
      if (t === "is") setIncomeStatement((await api.get(`/reports/income-statement?from=${range.from}&to=${range.to}`)).data);
      if (t === "bs") setBalanceSheet((await api.get(`/reports/balance-sheet?asOf=${range.to}`)).data);
      if (t === "equity") setEquity((await api.get(`/reports/statement-of-changes-in-equity?from=${range.from}&to=${range.to}`)).data);
      if (t === "cashflow") setCashFlow((await api.get(`/reports/cash-flow-statement?from=${range.from}&to=${range.to}`)).data);
      if (t === "notes") setNotes((await api.get(`/reports/notes?from=${range.from}&to=${range.to}`)).data);
      if (t === "comparative") {
        const [packResponse, snapshotsResponse] = await Promise.all([
          api.get(`/reports/comparative-statement-pack?from=${range.from}&to=${range.to}&compareFrom=${compareRange.from}&compareTo=${compareRange.to}`),
          api.get("/reports/ifrs18/operating-expense-disclosure-snapshots?take=20")
        ]);
        setComparative(packResponse.data);
        setSavedIfrs18Snapshots(snapshotsResponse.data);
      }
      if (t === "operations") {
        const [summary, performance] = await Promise.all([
          api.get("/reports/operational-summary"),
          api.get(`/reports/management-performance?from=${range.from}&to=${range.to}&compareFrom=${compareRange.from}&compareTo=${compareRange.to}`)
        ]);
        setOperational(summary.data);
        setManagementPerformance(performance.data);
      }
      if (t === "coverage") {
        setDataCoverage((await api.get("/reports/data-coverage")).data);
      }
      if (t === "forecast") {
        setCashForecast((await api.get("/reports/cash-forecast?asOf=" + range.to + "&weeks=13")).data);
      }
      if (t === "reconciliation") {
        const [packResponse, snapshotsResponse] = await Promise.all([
          api.get(`/reports/full-statement-pack?from=${range.from}&to=${range.to}`),
          api.get("/reports/full-statement-snapshots?take=20")
        ]);
        setReconciliationPack(packResponse.data);
        setSavedFullStatementSnapshots(snapshotsResponse.data);
        setFullStatementSnapshot(null);
      }
      setLoadedKey(t === "comparative" ? `${dateRangeKey(range)}|${dateRangeKey(compareRange)}` : dateRangeKey(range));
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  async function runScenarioAnalysis() {
    setError(null);
    setLoading(true);
    setScenarioAnalysis(null);
    try {
      const query = new URLSearchParams({
        from: range.from, to: range.to,
        compareFrom: compareRange.from, compareTo: compareRange.to
      });
      if (scenarioScopeType === "fund-centre" && scenarioPublicSectorFinancialYear.trim())
        query.set("publicSectorFinancialYear", scenarioPublicSectorFinancialYear.trim());
      if (scenarioScopeType === "grant" && scenarioScopeId) query.set("grantId", scenarioScopeId);
      if (scenarioScopeType === "project" && scenarioScopeId) query.set("projectId", scenarioScopeId);
      const response = await api.post(`/reports/management-dashboard?${query.toString()}`, {
        asOfDate: range.to,
        horizonMonths: scenarioInputs.horizonMonths,
        actualsMonths: scenarioInputs.actualsMonths,
        fundCentreId: scenarioScopeType === "fund-centre" ? scenarioScopeId || null : null,
        costCentreId: scenarioCostCentreId || null,
        branchId: scenarioScopeType === "branch" ? scenarioScopeId || null : null,
        segmentId: scenarioScopeType === "segment" ? scenarioScopeId || null : null,
        scenarios: [
          { name: "Baseline", monthlyRevenueGrowthPercent: 0, monthlyExpenseGrowthPercent: 0 },
          { name: "User scenario", monthlyRevenueGrowthPercent: scenarioInputs.revenueGrowth, monthlyExpenseGrowthPercent: scenarioInputs.expenseGrowth }
        ]
      });
      setScenarioAnalysis({
        ...response.data.scenarioAnalysis,
        scenarioGrantBudgetComparison: response.data.scenarioGrantBudgetComparison,
        scenarioPublicSectorBudgetAlignment: response.data.scenarioPublicSectorBudgetAlignment,
        approvedGrantBudget: response.data.approvedGrantBudget,
        approvedGrantForecastBudget: response.data.approvedGrantForecastBudget,
        approvedPublicSectorBudget: response.data.approvedPublicSectorBudget,
        projectGlBridge: response.data.projectGlBridge
      });
      setLoadedKey(dateRangeKey(range));
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setLoading(false); }
  }

  async function runDimensionDrilldown() {
    if (!dimensionId) {
      setError("Select a dimension before running the ledger drill-down.");
      return;
    }
    setError(null);
    setDimensionLoading(true);
    setDimensionDrilldown(null);
    try {
      const response = await api.get(`/reports/dimensions/${dimensionType}/${dimensionId}?from=${range.from}&to=${range.to}`);
      setDimensionDrilldown(response.data);
      setLoadedKey(dateRangeKey(range));
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setDimensionLoading(false); }
  }

  function dimensionOptionLabel(option: any) {
    const code = option.code ?? option.grantNo ?? "";
    const name = option.name ?? option.title ?? "";
    return [code, name].filter(Boolean).join(" — ") || option.id;
  }

  return (
    <AppShell>
      <div className="flex flex-wrap items-center justify-between gap-3 mb-2">
        <div>
          <h1 className="text-2xl font-bold mb-1">Reporting & BI</h1>
          <p className="text-slate-500">Financial statements, management analysis and comparative reporting from posted ledger data and connected ERP modules.</p>
        </div>
        <div className="flex flex-wrap gap-2">
          <Link href="/reports/ifrs18-expenses" className="btn-secondary">IFRS 18 Reporting Configuration</Link>
          <Link href="/reports/frameworks" className="btn-secondary">Manage Accounting Frameworks</Link>
        </div>
      </div>
      {reportContext && (
        <div className="text-xs text-slate-500 mb-5">
          <strong>{reportContext.companyName}</strong> · {reportContext.jurisdictionCode ?? "Jurisdiction not configured"} ·
          {reportContext.reportingFramework ?? "Framework not configured"} ({reportContext.frameworkConfigurationStatus ?? "Status unknown"}) ·
          {reportContext.standardSetEdition ?? "Standard set not versioned"} · profile {reportContext.frameworkProfileVersion ?? "—"} ·
          coverage {reportContext.frameworkCoverageStatus ?? "not-versioned"} · {reportContext.frameworkProfileResolutionStatus ?? "Profile status unknown"} · {reportContext.frameworkComplianceStatus ?? "Not certified"} ·
          {reportContext.accountingBasis} · {reportContext.functionalCurrency} functional currency · FY starts month {reportContext.fiscalYearStartMonth}
        </div>
      )}
      {reportContext?.accountingPolicyCoverage && (
        <div className="card mb-5 space-y-2">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <strong>Framework accounting-policy coverage</strong>
            <span className={reportContext.accountingPolicyCoverage.coverageComplete ? "text-xs text-emerald-700" : "text-xs text-amber-700"}>
              {reportContext.accountingPolicyCoverage.policyConfigurationComplete ? "Policy configuration complete — engine validation pending" : "Policy configuration incomplete"}
            </span>
          </div>
          <p className="text-xs text-slate-500">{reportContext.accountingPolicyCoverage.complianceBoundary}</p>
          <div className="grid md:grid-cols-2 gap-x-6 gap-y-1 text-xs">
            {reportContext.accountingPolicyCoverage.requirements.filter((item: any) => !item.effectiveRule).map((item: any) => (
              <div key={item.topicCode} className="flex justify-between gap-3 border-b border-slate-100 py-1">
                <span>{item.topicName} · {item.standardReference}</span>
                <span className="text-amber-700">{item.status}</span>
              </div>
            ))}
          </div>
          <p className="text-xs text-slate-500">Policy configuration does not prove executable recognition, measurement, presentation or disclosure behaviour. Those engines remain incomplete and approval stays blocked until topic-level tests and independent review are complete.</p>
        </div>
      )}
      {error && <div className="text-sm text-red-600 mb-4">{error}</div>}

      <div className="card mb-6 flex flex-wrap items-end gap-3">
        <div><label className="label">From</label><input className="input" type="date" disabled={loading} value={range.from} onChange={(e) => changeRange({ ...range, from: e.target.value })} /></div>
        <div><label className="label">To / As Of</label><input className="input" type="date" disabled={loading} value={range.to} onChange={(e) => changeRange({ ...range, to: e.target.value })} /></div>
        {tab === "comparative" && <>
          <div><label className="label">Compare from</label><input className="input" type="date" disabled={loading} value={compareRange.from} onChange={(e) => changeCompareRange({ ...compareRange, from: e.target.value })} /></div>
          <div><label className="label">Compare to</label><input className="input" type="date" disabled={loading} value={compareRange.to} onChange={(e) => changeCompareRange({ ...compareRange, to: e.target.value })} /></div>
        </>}
        <button className="btn-primary" onClick={() => void selectTab(tab)} disabled={loading || !range.from || !range.to || range.from > range.to || (tab === "comparative" && (!compareRange.from || !compareRange.to || compareRange.from > compareRange.to))}>{loading ? "Loading…" : "Refresh"}</button>
        {can("reports.export") && (
          <>
            <button className="btn-secondary" onClick={exportCurrentReport} disabled={!currentReportLoaded || loading}>Export CSV</button>
            <button className="btn-secondary" onClick={() => void downloadStatementDocument("pdf")} disabled={loading || !range.from || !range.to || range.from > range.to || (tab === "comparative" && !comparative)}>{tab === "comparative" ? "Comparative Pack PDF" : "Full Pack PDF"}</button>
            <button className="btn-secondary" onClick={() => void downloadStatementDocument("xlsx")} disabled={loading || !range.from || !range.to || range.from > range.to || (tab === "comparative" && !comparative)}>{tab === "comparative" ? "Comparative Pack Excel" : "Full Pack Excel"}</button>
          </>
        )}
      </div>
      {loading && <p className="text-sm text-slate-500 mb-3" role="status">Generating report from the selected reporting period…</p>}

      <FinancialTrendPanel from={range.from} to={range.to} />

      <div className="flex flex-wrap gap-2 mb-6">
        {TABS.map((t) => (
          <button key={t.key} className={tab === t.key ? "btn-primary" : "btn-secondary"} onClick={() => void selectTab(t.key)} disabled={loading}>{t.label}</button>
        ))}
      </div>




      {tab === "reconciliation" && reconciliationPack?.reconciliation && (
        <div className="space-y-4">
          <div className="card">
            <h2 className="font-semibold mb-1">Financial statement reconciliation</h2>
            <p className="text-xs text-slate-500 mb-3">
              Reporting period: {String(reconciliationPack.periodStart).slice(0, 10)} to {String(reconciliationPack.periodEnd).slice(0, 10)}.
              These controls cross-cast the published schedules; they do not alter source ledger values.
            </p>
            <div className={`text-sm font-semibold ${reconciliationPack.reconciliation.isReconciled ? "text-emerald-700" : "text-amber-700"}`} role="status">
              {reconciliationPack.reconciliation.isReconciled ? "All statement reconciliation controls passed." : "Reconciliation exceptions detected. Review failed controls before relying on or issuing this pack."}
            </div>
          </div>
          <div className="card overflow-x-auto">
            <table className="table-base">
              <thead><tr><th>Control</th><th>Description</th><th className="text-right">Difference / count</th><th>Result</th><th>Evidence</th></tr></thead>
              <tbody>{reconciliationPack.reconciliation.checks.map((check: any) => (
                <tr key={check.code}>
                  <td className="font-mono text-xs">{check.code}</td>
                  <td>{check.description}</td>
                  <td className="text-right tabular-nums">{fmt(check.difference)}</td>
                  <td><span className={check.passed ? "text-emerald-700" : "text-amber-700"}>{check.passed ? "Passed" : "Failed"}</span></td>
                  <td className="text-xs">{check.evidence}</td>
                </tr>
              ))}</tbody>
            </table>
          </div>
          {can("reports.export") && (
            <div className="card flex flex-wrap items-center gap-3">
              <button className="btn-primary" onClick={() => void sealFullStatementSnapshot()} disabled={loading || !!fullStatementSnapshot}>
                {fullStatementSnapshot ? "Report snapshot sealed" : "Seal immutable full statement snapshot"}
              </button>
              {fullStatementSnapshot && <span className="text-xs text-slate-500">SHA-256: {fullStatementSnapshot.snapshotHash}</span>}
            </div>
          )}
          {issuanceTimeline && fullStatementSnapshot?.snapshotHash && (
            <div className="card space-y-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <h3 className="font-semibold">Report issuance and approval trail</h3>
                <span className="text-sm font-semibold">{issuanceTimeline.status}</span>
              </div>
              <p className="text-xs text-slate-500">Prepared by {issuanceTimeline.preparedBy} · Reviewer {issuanceTimeline.reviewedBy ?? "Pending"} · Approver {issuanceTimeline.approvedBy ?? "Pending"} · Publisher {issuanceTimeline.publishedBy ?? "Pending"}</p>
              <ol className="space-y-1 text-xs">
                {issuanceTimeline.events.map((event: any) => (
                  <li key={event.eventHash} className="border-b border-slate-100 pb-1">
                    {event.status} · {new Date(event.occurredAtUtc).toLocaleString()} · {event.actorId} · {event.note}
                  </li>
                ))}
              </ol>
              {issuanceTimeline.status !== "Published" && (
                <div className="flex flex-wrap gap-2 items-end">
                  <label className="min-w-[240px] flex-1 text-xs text-slate-600">
                    Review / approval note or publication authority reference
                    <input className="input-base mt-1 w-full" value={issuanceNote} onChange={e => setIssuanceNote(e.target.value)} />
                  </label>
                  {issuanceTimeline.status === "Prepared" && can("reports.issuance.review") && <button className="btn-secondary" onClick={() => void transitionFullStatementIssuance("review")} disabled={loading}>Record review</button>}
                  {issuanceTimeline.status === "Reviewed" && can("reports.issuance.approve") && <button className="btn-secondary" onClick={() => void transitionFullStatementIssuance("approve")} disabled={loading}>Approve report</button>}
                  {issuanceTimeline.status === "Approved" && can("reports.issuance.publish") && <button className="btn-primary" onClick={() => void transitionFullStatementIssuance("publish")} disabled={loading}>Publish report</button>}
                </div>
              )}
              <p className="text-xs text-slate-500">Each stage is append-only. The preparer cannot review, the preparer/reviewer cannot approve, and none of them can publish. Approval and publication are blocked while accounting reconciliation is incomplete.</p>
            </div>
          )}
          {savedFullStatementSnapshots.length > 0 && (
            <div className="card overflow-x-auto">
              <h3 className="font-semibold mb-2">Saved financial statement snapshots</h3>
              <table className="table-base">
                <thead><tr><th>Sealed at (UTC)</th><th>Period</th><th>SHA-256 integrity hash</th><th></th></tr></thead>
                <tbody>{savedFullStatementSnapshots.map((snapshot: any) => (
                  <tr key={snapshot.snapshotHash}>
                    <td>{new Date(snapshot.createdAtUtc).toLocaleString()}</td>
                    <td>{String(snapshot.periodStart).slice(0, 10)} – {String(snapshot.periodEnd).slice(0, 10)}</td>
                    <td className="font-mono text-xs">{snapshot.snapshotHash.slice(0, 16)}…</td>
                    <td><button className="btn-secondary" onClick={() => void openFullStatementSnapshot(snapshot)} disabled={loading}>Open snapshot</button></td>
                  </tr>
                ))}</tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {tab === "forecast" && cashForecast && (
        <div className="space-y-4">
          <div className="text-xs text-slate-500">13-week operational cash forecast as of {cashForecast.asOf}. This model uses current bank balances and outstanding AR/AP by due date. It excludes payroll, tax and other unscheduled cash flows; it is not a complete liquidity forecast.</div>
          <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
            <div className="card"><div className="text-xs text-slate-500">Opening cash</div><div className="text-xl font-semibold mt-1">{fmt(cashForecast.openingCash)}</div></div>
            <div className="card"><div className="text-xs text-slate-500">Lowest projected closing cash</div><div className="text-xl font-semibold mt-1">{fmt(cashForecast.lowestClosing)}</div></div>
            <div className="card"><div className="text-xs text-slate-500">Forecast horizon</div><div className="text-xl font-semibold mt-1">{cashForecast.weeks.length} weeks</div></div>
          </div>
          <div className="card overflow-x-auto">
            <h2 className="font-semibold mb-3">Weekly cash forecast</h2>
            <table className="table-base"><thead><tr><th>Week</th><th className="text-right">Inflows</th><th className="text-right">Outflows</th><th className="text-right">Net movement</th><th className="text-right">Closing cash</th></tr></thead>
              <tbody>{cashForecast.weeks.map((week: any) => <tr key={week.week}><td>{week.week}</td><td className="text-right">{fmt(week.inflow)}</td><td className="text-right">{fmt(week.outflow)}</td><td className="text-right">{fmt(week.net)}</td><td className="text-right font-medium">{fmt(week.closing)}</td></tr>)}</tbody>
            </table>
          </div>
          <div className="card text-sm"><strong>Forecast basis:</strong> {cashForecast.basis}</div>
        </div>
      )}

      {tab === "dimensions" && (
        <div className="space-y-4">
          <div className="card flex flex-wrap items-end gap-3">
            <div>
              <label className="label" htmlFor="report-dimension-type">Dimension</label>
              <select id="report-dimension-type" className="input min-w-44" value={dimensionType} onChange={e => {
                const next = e.target.value;
                setDimensionType(next);
                setDimensionId((dimensionOptions[next] ?? [])[0]?.id ?? "");
                setDimensionDrilldown(null);
              }}>
                <option value="branch">Branch</option>
                <option value="cost-centre">Cost centre</option>
                <option value="segment">Operating segment</option>
                <option value="fund-centre">Fund centre</option>
                <option value="grant">Grant</option>
              </select>
            </div>
            <div>
              <label className="label" htmlFor="report-dimension-id">Reporting dimension</label>
              <select id="report-dimension-id" className="input min-w-64" value={dimensionId} onChange={e => setDimensionId(e.target.value)}>
                <option value="">Select a dimension</option>
                {(dimensionOptions[dimensionType] ?? []).map((option: any) => (
                  <option key={option.id} value={option.id}>{dimensionOptionLabel(option)}</option>
                ))}
              </select>
            </div>
            <button className="btn-primary" onClick={() => void runDimensionDrilldown()}
              disabled={!can("reports.financial.read") || dimensionLoading || !dimensionId || !range.from || !range.to}>
              {dimensionLoading ? "Loading…" : "Run ledger drill-down"}
            </button>
          </div>
          <p className="text-xs text-slate-500">This view drills into posted and reversed GL journal lines for the selected company-owned dimension and reporting period. Branch, cost-centre and segment results use the cost-centre allocation on each journal line. Missing allocations are not inferred. This is ledger evidence, not a substitute for source-subledger reconciliation.</p>
          {dimensionDrilldown && (
            <>
              <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
                <div className="card"><div className="text-xs text-slate-500">Total debit ({dimensionDrilldown.functionalCurrency})</div><div className="text-xl font-semibold mt-1">{fmt(dimensionDrilldown.totalDebit)}</div></div>
                <div className="card"><div className="text-xs text-slate-500">Total credit ({dimensionDrilldown.functionalCurrency})</div><div className="text-xl font-semibold mt-1">{fmt(dimensionDrilldown.totalCredit)}</div></div>
                <div className="card"><div className="text-xs text-slate-500">Net ledger movement</div><div className="text-xl font-semibold mt-1">{fmt(dimensionDrilldown.totalNet)}</div></div>
              </div>
              <div className="card overflow-x-auto">
                <h2 className="font-semibold mb-3">Monthly posted-ledger detail</h2>
                <table className="table-base">
                  <thead><tr><th>Month</th><th>Account</th><th>Journal source</th><th>Currency</th><th className="text-right">Debits</th><th className="text-right">Credits</th><th className="text-right">Net</th><th className="text-right">Journals / lines</th></tr></thead>
                  <tbody>{dimensionDrilldown.rows.map((row: any, index: number) => (
                    <tr key={row.accountId + row.month + row.journalSource + row.currency + index}>
                      <td>{String(row.month).slice(0, 7)}</td>
                      <td><span className="font-medium">{row.accountCode}</span> — {row.accountName}</td>
                      <td>{row.journalSource}</td><td>{row.currency}</td>
                      <td className="text-right">{fmt(row.debit)}</td><td className="text-right">{fmt(row.credit)}</td>
                      <td className="text-right">{fmt(row.net)}</td><td className="text-right">{row.journalCount} / {row.lineCount}</td>
                    </tr>
                  ))}</tbody>
                </table>
                {dimensionDrilldown.rows.length === 0 && <p className="text-sm text-slate-500 py-3">No posted ledger lines were found for this dimension and period.</p>}
              </div>
            </>
          )}
        </div>
      )}

      {tab === "scenarios" && (
        <div className="space-y-4">
          <div className="card flex flex-wrap items-end gap-3">
            <div>
              <label className="label">Forecast horizon (months)</label>
              <input className="input w-28" type="number" min="1" max="24" value={scenarioInputs.horizonMonths}
                onChange={e => setScenarioInputs({ ...scenarioInputs, horizonMonths: Math.max(1, Math.min(24, Number(e.target.value) || 1)) })} />
            </div>
            <div>
              <label className="label">Actuals baseline (months)</label>
              <select className="input w-28" value={scenarioInputs.actualsMonths}
                onChange={e => setScenarioInputs({ ...scenarioInputs, actualsMonths: Number(e.target.value) })}>
                {[3, 6, 12, 24, 36].map(months => <option key={months} value={months}>{months}</option>)}
              </select>
            </div>
            <div>
              <label className="label">Monthly revenue growth (%)</label>
              <input className="input w-36" type="number" min="-100" max="100" step="0.1" value={scenarioInputs.revenueGrowth}
                onChange={e => setScenarioInputs({ ...scenarioInputs, revenueGrowth: Math.max(-100, Math.min(100, Number(e.target.value) || 0)) })} />
            </div>
            <div>
              <label className="label">Monthly operating expense growth (%)</label>
              <input className="input w-36" type="number" min="-100" max="100" step="0.1" value={scenarioInputs.expenseGrowth}
                onChange={e => setScenarioInputs({ ...scenarioInputs, expenseGrowth: Math.max(-100, Math.min(100, Number(e.target.value) || 0)) })} />
            </div>
            <div>
              <label className="label">Budget / scenario scope</label>
              <select className="input min-w-44" value={scenarioScopeType} onChange={e => {
                setScenarioScopeType(e.target.value);
                setScenarioScopeId((dimensionOptions[e.target.value] ?? [])[0]?.id ?? "");
                setScenarioAnalysis(null);
              }}>
                <option value="company">Company-wide</option>
                <option value="fund-centre">Public-sector fund centre</option>
                <option value="grant">Grant</option>
                <option value="project">Project</option>
                <option value="branch">Branch</option>
                <option value="segment">Operating segment</option>
              </select>
            </div>
            {scenarioScopeType !== "company" && (
              <div>
                <label className="label">{scenarioScopeType === "fund-centre" ? "Fund centre" : scenarioScopeType === "grant" ? "Grant" : scenarioScopeType === "project" ? "Project" : scenarioScopeType === "branch" ? "Branch" : "Operating segment"}</label>
                <select className="input min-w-56" value={scenarioScopeId} onChange={e => setScenarioScopeId(e.target.value)}>
                  <option value="">Select scope</option>
                  {(dimensionOptions[scenarioScopeType] ?? []).map((option: any) => (
                    <option key={option.id} value={option.id}>{dimensionOptionLabel(option)}</option>
                  ))}
                </select>
              </div>
            )}
            {scenarioScopeType === "fund-centre" && (
              <div>
                <label className="label">Public-sector financial year</label>
                <input className="input w-32" type="number" min="2000" max="2200"
                  value={scenarioPublicSectorFinancialYear}
                  onChange={e => setScenarioPublicSectorFinancialYear(e.target.value)} />
              </div>
            )}
            <div>
              <label className="label">Cost-centre filter (optional)</label>
              <select className="input min-w-52" value={scenarioCostCentreId} onChange={e => setScenarioCostCentreId(e.target.value)}>
                <option value="">All cost centres in selected scope</option>
                {(dimensionOptions["cost-centre"] ?? []).map((option: any) => (
                  <option key={option.id} value={option.id}>{dimensionOptionLabel(option)}</option>
                ))}
              </select>
            </div>
            <button className="btn-primary" onClick={() => void runScenarioAnalysis()} disabled={loading || !range.to || (scenarioScopeType !== "company" && !scenarioScopeId) || (scenarioScopeType === "fund-centre" && !scenarioPublicSectorFinancialYear.trim())}>Run scenario analysis</button>
          </div>
          <p className="text-xs text-slate-500">The baseline uses the selected trailing {scenarioInputs.actualsMonths} calendar months of posted GL income and expense within the selected scope. Approved grant and aligned public-sector budgets are compared by GL account without being substituted for scenario assumptions. Project lifetime budgets remain separate from periodised forecasts. This is a management what-if analysis, not an approved forecast or complete cash forecast.</p>
          {scenarioAnalysis && (
            <>
              <div className="grid md:grid-cols-2 gap-3">
                {scenarioAnalysis.scenarios.map((scenario: any) => (
                  <div className="card" key={scenario.name}>
                    <strong>{scenario.name}</strong>
                    <p className="text-xs text-slate-500 mt-1">Revenue growth {scenario.monthlyRevenueGrowthPercent}% monthly · expense growth {scenario.monthlyExpenseGrowthPercent}% monthly</p>
                    <div className="grid grid-cols-3 gap-2 mt-3 text-sm">
                      <div><span className="text-xs text-slate-500">Revenue</span><div className="font-semibold">{fmt(scenario.totalProjectedRevenue)}</div></div>
                      <div><span className="text-xs text-slate-500">Expenses</span><div className="font-semibold">{fmt(scenario.totalProjectedOperatingExpense)}</div></div>
                      <div><span className="text-xs text-slate-500">Operating result</span><div className="font-semibold">{fmt(scenario.totalProjectedOperatingResult)}</div></div>
                    </div>
                  </div>
                ))}
              </div>
              <div className="card overflow-x-auto">
                <h3 className="font-semibold mb-2">Monthly scenario comparison ({scenarioAnalysis.functionalCurrency})</h3>
                <table className="table-base">
                  <thead><tr><th>Month</th><th>Scenario</th><th className="text-right">Revenue</th><th className="text-right">Operating expense</th><th className="text-right">Operating result</th></tr></thead>
                  <tbody>{scenarioAnalysis.scenarios.map((scenario: any) => scenario.months.map((month: any) => (
                    <tr key={scenario.name + month.monthNumber}>
                      <td>{String(month.periodStart).slice(0, 7)}</td><td>{scenario.name}</td>
                      <td className="text-right">{fmt(month.projectedRevenue)}</td>
                      <td className="text-right">{fmt(month.projectedOperatingExpense)}</td>
                      <td className="text-right">{fmt(month.projectedOperatingResult)}</td>
                    </tr>
                  )))}</tbody>
                </table>
              </div>
              {scenarioAnalysis.scenarioGrantBudgetComparison && (
                <div className="card overflow-x-auto">
                  <h3 className="font-semibold mb-2">Approved grant budget vs scenario forecast</h3>
                  <p className="text-xs text-slate-500 mb-2">{scenarioAnalysis.scenarioGrantBudgetComparison.basis}</p>
                  <p className="text-xs mb-2">Comparable: {scenarioAnalysis.scenarioGrantBudgetComparison.isComparable ? "Yes" : "No — investigate schedule or scope exceptions"}</p>
                  {scenarioAnalysis.scenarioGrantBudgetComparison.scenarios ? scenarioAnalysis.scenarioGrantBudgetComparison.scenarios.map((scenario: any) => (
                    <div key={scenario.name} className="mb-4">
                      <strong>{scenario.name}</strong>
                      <table className="table-base"><thead><tr><th>GL account</th><th className="text-right">Approved budget</th><th className="text-right">Projected forecast</th><th className="text-right">Variance</th></tr></thead>
                        <tbody>{scenario.accounts.map((line: any) => <tr key={line.accountCode}>
                          <td>{line.accountCode}</td><td className="text-right">{line.approvedBudget == null ? "—" : fmt(line.approvedBudget)}</td>
                          <td className="text-right">{line.projectedForecast == null ? "—" : fmt(line.projectedForecast)}</td>
                          <td className="text-right">{line.variance == null ? "—" : fmt(line.variance)}</td>
                        </tr>)}</tbody>
                      </table>
                    </div>
                  )) : <p className="text-xs text-amber-700">The grant schedule is not comparable; account variances are withheld.</p>}
                </div>
              )}
              {scenarioAnalysis.scenarioPublicSectorBudgetAlignment && (
                <div className="card overflow-x-auto">
                  <h3 className="font-semibold mb-2">Approved public-sector budget vs scenario forecast</h3>
                  <p className="text-xs text-slate-500 mb-2">{scenarioAnalysis.scenarioPublicSectorBudgetAlignment.basis}</p>
                  <p className="text-xs mb-2">Comparable: {scenarioAnalysis.scenarioPublicSectorBudgetAlignment.isComparable ? "Yes" : "No — fiscal period or fund-centre scope is not aligned"}</p>
                  {scenarioAnalysis.scenarioPublicSectorBudgetAlignment.scenarios ? scenarioAnalysis.scenarioPublicSectorBudgetAlignment.scenarios.map((scenario: any) => (
                    <div key={scenario.name} className="mb-4">
                      <strong>{scenario.name}</strong>
                      <table className="table-base"><thead><tr><th>GL account</th><th className="text-right">Approved budget</th><th className="text-right">Projected forecast</th><th className="text-right">Variance</th></tr></thead>
                        <tbody>{scenario.accounts.map((line: any) => <tr key={line.accountCode}>
                          <td>{line.accountCode}</td><td className="text-right">{line.approvedBudget == null ? "—" : fmt(line.approvedBudget)}</td>
                          <td className="text-right">{line.projectedForecast == null ? "—" : fmt(line.projectedForecast)}</td>
                          <td className="text-right">{line.variance == null ? "—" : fmt(line.variance)}</td>
                        </tr>)}</tbody>
                      </table>
                    </div>
                  )) : <p className="text-xs text-amber-700">The approved fiscal-year budget cannot be compared with this forecast period and scope.</p>}
                </div>
              )}
              {scenarioAnalysis.projectGlBridge && (
                <div className="card overflow-x-auto">
                  <h3 className="font-semibold mb-2">Project budget and posted-cost bridge</h3>
                  <p className="text-xs text-slate-500 mb-2">{scenarioAnalysis.projectGlBridge.basisNote}</p>
                  <div className="grid md:grid-cols-3 gap-3 text-sm">
                    <div><span className="text-xs text-slate-500">Project budget (lifetime)</span><div className="font-semibold">{fmt(scenarioAnalysis.projectGlBridge.projectBudget)}</div></div>
                    <div><span className="text-xs text-slate-500">Posted GL expense</span><div className="font-semibold">{scenarioAnalysis.projectGlBridge.postedGlExpense == null ? "—" : fmt(scenarioAnalysis.projectGlBridge.postedGlExpense)}</div></div>
                    <div><span className="text-xs text-slate-500">Budget variance</span><div className="font-semibold">{scenarioAnalysis.projectGlBridge.budgetVariance == null ? "—" : fmt(scenarioAnalysis.projectGlBridge.budgetVariance)}</div></div>
                  </div>
                  <p className="text-xs mt-2">Project budget is lifetime-based and is not presented as a periodised scenario budget. GL bridge comparable: {scenarioAnalysis.projectGlBridge.comparable ? "Yes" : "No"}.</p>
                </div>
              )}
              {scenarioAnalysis.approvedGrantBudget && (
                <div className="card text-xs text-slate-500">Selected-period grant budget: {scenarioAnalysis.approvedGrantBudget.comparable ? "comparable" : "not comparable"} · {scenarioAnalysis.approvedGrantBudget.basisNote}</div>
              )}
              {scenarioAnalysis.approvedPublicSectorBudget && (
                <div className="card text-xs text-slate-500">Approved public-sector allocation: {scenarioAnalysis.approvedPublicSectorBudget.comparable ? "comparable" : "not comparable"} · {scenarioAnalysis.approvedPublicSectorBudget.basisNote}</div>
              )}
              {scenarioAnalysis.scenarioGrantBudgetComparison && (
                <div className="card overflow-x-auto">
                  <h3 className="font-semibold mb-1">Approved grant budget vs scenario</h3>
                  <p className="text-xs text-slate-500 mb-3">{scenarioAnalysis.scenarioGrantBudgetComparison.basis} · Comparable: {scenarioAnalysis.scenarioGrantBudgetComparison.isComparable ? "Yes" : "No"}</p>
                  {(scenarioAnalysis.scenarioGrantBudgetComparison.scenarios ?? []).map((scenario: any) => (
                    <div key={scenario.name} className="mb-4">
                      <h4 className="text-sm font-medium mb-2">{scenario.name}</h4>
                      <table className="table-base"><thead><tr><th>GL account</th><th className="text-right">Approved budget</th><th className="text-right">Projected forecast</th><th className="text-right">Variance</th></tr></thead>
                        <tbody>{scenario.accounts.map((line: any) => (
                          <tr key={line.accountCode}><td>{line.accountCode}</td>
                            <td className="text-right">{line.approvedBudget == null ? "—" : fmt(line.approvedBudget)}</td>
                            <td className="text-right">{line.projectedForecast == null ? "—" : fmt(line.projectedForecast)}</td>
                            <td className="text-right">{line.variance == null ? "—" : fmt(line.variance)}</td></tr>
                        ))}</tbody>
                      </table>
                    </div>
                  ))}
                </div>
              )}
              {scenarioAnalysis.scenarioPublicSectorBudgetAlignment && (
                <div className="card overflow-x-auto">
                  <h3 className="font-semibold mb-1">Approved public-sector budget vs scenario</h3>
                  <p className="text-xs text-slate-500 mb-3">{scenarioAnalysis.scenarioPublicSectorBudgetAlignment.basis} · Period aligned: {scenarioAnalysis.scenarioPublicSectorBudgetAlignment.isPeriodAligned ? "Yes" : "No"} · Comparable: {scenarioAnalysis.scenarioPublicSectorBudgetAlignment.isComparable ? "Yes" : "No"}</p>
                  {(scenarioAnalysis.scenarioPublicSectorBudgetAlignment.scenarios ?? []).map((scenario: any) => (
                    <div key={scenario.name} className="mb-4">
                      <h4 className="text-sm font-medium mb-2">{scenario.name}</h4>
                      <table className="table-base"><thead><tr><th>GL account</th><th className="text-right">Approved budget</th><th className="text-right">Projected forecast</th><th className="text-right">Variance</th></tr></thead>
                        <tbody>{scenario.accounts.map((line: any) => (
                          <tr key={line.accountCode}><td>{line.accountCode}</td>
                            <td className="text-right">{line.approvedBudget == null ? "—" : fmt(line.approvedBudget)}</td>
                            <td className="text-right">{line.projectedForecast == null ? "—" : fmt(line.projectedForecast)}</td>
                            <td className="text-right">{line.variance == null ? "—" : fmt(line.variance)}</td></tr>
                        ))}</tbody>
                      </table>
                    </div>
                  ))}
                </div>
              )}
              {scenarioScopeType === "project" && scenarioAnalysis.actualAccountBreakdown?.length > 0 && (
                <div className="card overflow-x-auto">
                  <h3 className="font-semibold mb-2">Project posted costs by GL account</h3>
                  <p className="text-xs text-slate-500 mb-2">Expense actuals are restricted to the selected project and the three-month scenario baseline period. The lifetime project budget bridge above is kept separate from these period actuals.</p>
                  <table className="table-base"><thead><tr><th>Account</th><th className="text-right">Posted cost</th><th className="text-right">Journals</th><th className="text-right">Lines</th></tr></thead>
                    <tbody>{scenarioAnalysis.actualAccountBreakdown.filter((line: any) => line.accountType === "Expense").map((line: any) => (
                      <tr key={line.accountId}><td>{line.accountCode} — {line.accountName}</td><td className="text-right">{fmt(line.amount)}</td>
                        <td className="text-right">{line.journalCount}</td><td className="text-right">{line.lineCount}</td></tr>
                    ))}</tbody>
                  </table>
                </div>
              )}
              {scenarioAnalysis.monthlyAccountBreakdown?.length > 0 && (
                <div className="card overflow-x-auto">
                  <h3 className="font-semibold mb-2">Monthly actuals by account and source</h3>
                  <p className="text-xs text-slate-500 mb-2">Posted ledger actuals for the selected company, date window and scope, retaining monthly account and source-journal evidence.</p>
                  <table className="table-base"><thead><tr><th>Month</th><th>Account</th><th>Type</th><th className="text-right">Actual</th><th className="text-right">Journals</th><th>Sources</th></tr></thead>
                    <tbody>{scenarioAnalysis.monthlyAccountBreakdown.map((line: any) => (
                      <tr key={line.accountId + String(line.periodStart)}>
                        <td>{String(line.periodStart).slice(0, 7)}</td><td>{line.accountCode} — {line.accountName}</td>
                        <td>{line.accountType}</td><td className="text-right">{fmt(line.amount)}</td>
                        <td className="text-right">{line.journalCount}</td>
                        <td className="text-xs">{(line.sources ?? []).map((source: any) => source.source + " (" + source.journalCount + ")").join(", ")}</td>
                      </tr>
                    ))}</tbody>
                  </table>
                </div>
              )}
              {scenarioAnalysis.actualAccountBreakdown?.length > 0 && (
                <div className="card overflow-x-auto">
                  <h3 className="font-semibold mb-2">Posted actuals by GL account</h3>
                  <table className="table-base"><thead><tr><th>Account</th><th>Type</th><th className="text-right">Actual</th><th className="text-right">Journals</th><th className="text-right">Lines</th></tr></thead>
                    <tbody>{scenarioAnalysis.actualAccountBreakdown.map((line: any) => <tr key={line.accountId}>
                      <td>{line.accountCode} — {line.accountName}</td><td>{line.accountType}</td>
                      <td className="text-right">{fmt(line.amount)}</td><td className="text-right">{line.journalCount}</td><td className="text-right">{line.lineCount}</td>
                    </tr>)}</tbody>
                  </table>
                </div>
              )}
              <div className="card text-xs text-slate-500">{scenarioAnalysis.basisAndLimitations}</div>
            </>
          )}
        </div>
      )}

      {tab === "coverage" && dataCoverage.length > 0 && (
        <div className="card overflow-x-auto">
          <h2 className="font-semibold mb-2">ERP reporting data-source coverage</h2>
          <p className="text-xs text-slate-500 mb-4">This inventory shows whether each major module contains records and identifies the reconciliation bridge that must be checked. "Records present" does not mean complete, reconciled or compliant.</p>
          <table className="table-base">
            <thead><tr><th>Module</th><th>Source</th><th className="text-right">Records</th><th>Availability</th><th>Reconciliation / control required</th></tr></thead>
            <tbody>
              {dataCoverage.map((item: any, i: number) => (
                <tr key={i}>
                  <td className="font-medium">{item.module}</td>
                  <td>{item.source}</td>
                  <td className="text-right tabular-nums">{item.recordCount}</td>
                  <td><span className={item.recordCount === 0 ? "text-amber-700" : "text-emerald-700"}>{item.availabilityStatus}</span></td>
                  <td className="text-xs">{item.reconciliationStatus}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {tab === "operations" && operational && (
        <div className="space-y-5">
          {managementPerformance && (
            <div className="card overflow-x-auto">
              <h2 className="font-semibold mb-1">Management financial performance</h2>
              <p className="text-xs text-slate-500 mb-3">Posted General Ledger income and expense activity · {managementPerformance.current.functionalCurrency} · Year-end transfer journals excluded.</p>
              <table className="table-base">
                <thead><tr><th>Measure</th><th className="text-right">Current period</th><th className="text-right">Comparative</th><th className="text-right">Movement</th><th className="text-right">Movement %</th></tr></thead>
                <tbody>
                  {[
                    ["Revenue", managementPerformance.current.revenue, managementPerformance.comparative.revenue, managementPerformance.revenueMovement, managementPerformance.revenueMovementPercent],
                    ["Expenses", managementPerformance.current.expenses, managementPerformance.comparative.expenses, managementPerformance.expenseMovement, managementPerformance.expenseMovementPercent],
                    ["Net result", managementPerformance.current.netResult, managementPerformance.comparative.netResult, managementPerformance.netResultMovement, managementPerformance.netResultMovementPercent],
                    ["Net margin", managementPerformance.current.netMarginPercent, managementPerformance.comparative.netMarginPercent, null, null]
                  ].map(([label, current, prior, movement, movementPercent]: any) => <tr key={label}><td>{label}</td><td className="text-right">{label === "Net margin" ? (current == null ? "—" : `${fmt(current)}%`) : fmt(current)}</td><td className="text-right">{label === "Net margin" ? (prior == null ? "—" : `${fmt(prior)}%`) : fmt(prior)}</td><td className="text-right">{movement == null ? "—" : fmt(movement)}</td><td className="text-right">{movementPercent == null ? "—" : `${fmt(movementPercent)}%`}</td></tr>)}
                </tbody>
              </table>
              <div className="grid grid-cols-1 lg:grid-cols-2 gap-4 mt-4">
                <div>
                  <h3 className="font-medium mb-2">Monthly net result</h3>
                  <table className="table-base"><thead><tr><th>Month</th><th className="text-right">Revenue</th><th className="text-right">Expenses</th><th className="text-right">Result</th></tr></thead>
                    <tbody>{managementPerformance.current.monthlyTrend.map((m: any) => <tr key={m.year + "-" + m.month}><td>{m.year}-{String(m.month).padStart(2, "0")}</td><td className="text-right">{fmt(m.revenue)}</td><td className="text-right">{fmt(m.expenses)}</td><td className="text-right">{fmt(m.netResult)}</td></tr>)}</tbody></table>
                </div>
                <div>
                  <h3 className="font-medium mb-2">GL account performance detail</h3>
                  <table className="table-base"><thead><tr><th>Account</th><th>Type</th><th className="text-right">Amount</th></tr></thead>
                    <tbody>{managementPerformance.current.accountBreakdown.map((line: any) => <tr key={line.accountCode}><td>{line.accountCode} — {line.accountName}</td><td>{line.accountType}</td><td className="text-right">{fmt(line.amount)}</td></tr>)}</tbody></table>
                </div>
              </div>
              <p className="text-xs text-slate-500 mt-3">Current: {String(managementPerformance.current.from).slice(0, 10)} to {String(managementPerformance.current.to).slice(0, 10)} · Comparative: {String(managementPerformance.comparative.from).slice(0, 10)} to {String(managementPerformance.comparative.to).slice(0, 10)} · Current posted journals: {managementPerformance.current.postedJournalCount} · Comparative posted journals: {managementPerformance.comparative.postedJournalCount}</p>
            </div>
          )}
          <div className="text-xs text-slate-500">Current snapshot generated {new Date(operational.generatedAtUtc).toLocaleString()} · Monetary totals labelled {operational.functionalCurrency} are in the company's functional currency. Procurement, payroll and grant awards remain grouped by their own currencies.</div>
          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-3">
            {[
              ["Inventory value", operational.inventoryValue],
              ["Fixed asset NBV", operational.fixedAssetNetBookValue],
              ["Active project budgets", operational.activeProjectBudgets],
              ["Open work-order cost", operational.openWorkOrderCost],
              ["Active grant expenditure", operational.grantExpenseInFunctionalCurrency],
              ["Open appropriations", operational.openAppropriations]
            ].map(([label, value]: any) => <div className="card" key={label}><div className="text-xs text-slate-500">{label}</div><div className="text-xl font-semibold mt-1">{fmt(value)}</div><div className="text-xs text-slate-400">{operational.functionalCurrency}</div></div>)}
            {[
              ["Inventory items", operational.activeInventoryItems],
              ["Below reorder", operational.belowReorderItems],
              ["Inventory valuation exceptions", operational.inventoryValuationExceptions],
              ["Out of stock", operational.outOfStockItems],
              ["Active fixed assets", operational.activeFixedAssets],
              ["Pending PO approvals", operational.pendingPurchaseOrderApprovals],
              ["Active grants", operational.activeGrants],
              ["Active projects", operational.activeProjects],
              ["Open work orders", operational.openWorkOrders],
              ["Bank reconciliations awaiting certification", operational.bankAccountsAwaitingCertification]
            ].map(([label, value]: any) => <div className="card" key={label}><div className="text-xs text-slate-500">{label}</div><div className="text-xl font-semibold mt-1">{value}</div></div>)}
          </div>
          <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
            <div className="card overflow-x-auto">
              <h3 className="font-semibold mb-2">Outstanding approved procurement commitments</h3>
              <table className="table-base"><thead><tr><th>Currency</th><th>Purchase orders</th><th className="text-right">Commitment</th></tr></thead><tbody>
                {operational.approvedProcurementCommitments.map((line: any) => <tr key={line.currency}><td>{line.currency}</td><td>{line.purchaseOrders}</td><td className="text-right">{fmt(line.approvedCommitments)}</td></tr>)}
                {operational.approvedProcurementCommitments.length === 0 && <tr><td colSpan={3}>No approved commitments.</td></tr>}
              </tbody></table>
            </div>
            <div className="card overflow-x-auto">
              <h3 className="font-semibold mb-2">Cumulative posted payroll</h3>
              <table className="table-base"><thead><tr><th>Currency</th><th>Runs</th><th>Employees</th><th className="text-right">Gross</th><th className="text-right">Net</th></tr></thead><tbody>
                {operational.postedPayroll.map((line: any) => <tr key={line.currency}><td>{line.currency}</td><td>{line.postedRuns}</td><td>{line.employeesPaid}</td><td className="text-right">{fmt(line.grossPay)}</td><td className="text-right">{fmt(line.netPay)}</td></tr>)}
                {operational.postedPayroll.length === 0 && <tr><td colSpan={5}>No posted payroll runs.</td></tr>}
              </tbody></table>
            </div>
            <div className="card overflow-x-auto">
              <h3 className="font-semibold mb-2">Active grant funding and budgets</h3>
              <table className="table-base"><thead><tr><th>Currency</th><th className="text-right">Awards</th><th className="text-right">Budgets</th></tr></thead><tbody>
                {[...new Set([...operational.grantAwardsByCurrency.map((x: any) => x.currency), ...operational.grantBudgetsByCurrency.map((x: any) => x.currency)])].map((currency: any) => {
                  const award = operational.grantAwardsByCurrency.find((x: any) => x.currency === currency)?.amount ?? 0;
                  const budget = operational.grantBudgetsByCurrency.find((x: any) => x.currency === currency)?.amount ?? 0;
                  return <tr key={currency}><td>{currency}</td><td className="text-right">{fmt(award)}</td><td className="text-right">{fmt(budget)}</td></tr>;
                })}
              </tbody></table>
            </div>
            <div className="card">
              <h3 className="font-semibold mb-2">Inventory valuation split</h3>
              <p className="text-xs text-slate-500 mb-2">{operational.inventoryValuationExceptions} item(s) have FIFO layer quantity mismatches or missing AVCO costs.</p>
              <div className="flex justify-between text-sm py-1"><span>FIFO cost layers</span><span>{fmt(operational.fifoInventoryValue)}</span></div>
              <div className="flex justify-between text-sm py-1"><span>AVCO moving average</span><span>{fmt(operational.avcoInventoryValue)}</span></div>
              <div className="border-t mt-2 pt-2 flex justify-between font-semibold"><span>Total inventory</span><span>{fmt(operational.inventoryValue)}</span></div>
            </div>
          </div>
          <div className="card">
            <h3 className="font-semibold mb-2">Treasury and control indicators</h3>
            <div className="text-sm font-medium mb-2">Latest bank reconciliation differences by bank-account currency</div>
            {operational.latestBankReconciliationDifferencesByCurrency.map((line: any) => (
              <div key={line.currency} className="flex justify-between text-sm py-1"><span>{line.currency}</span><span>{fmt(line.amount)}</span></div>
            ))}
            {operational.latestBankReconciliationDifferencesByCurrency.length === 0 && <div className="text-sm text-slate-500">No bank reconciliation snapshots available.</div>}
            <div className="text-xs text-slate-500 mt-2">Differences are grouped by bank-account currency and are not added across currencies. These are aggregated indicators; they do not replace transaction-level reports, reconciliations, approvals or framework-specific statutory disclosures.</div>
          </div>
        </div>
      )}

      {tab === "comparative" && comparative && (
        <div className="card overflow-x-auto">
          <h2 className="font-semibold mb-1">Comparative financial statement summary</h2>
          <p className="text-xs text-slate-500 mb-4">
            Current: {comparative.currentPeriod.from.slice(0, 10)} to {comparative.currentPeriod.to.slice(0, 10)} ·
            Comparative: {comparative.comparativePeriod.from.slice(0, 10)} to {comparative.comparativePeriod.to.slice(0, 10)}
          </p>
          <table className="table-base">
            <thead><tr><th>Measure</th><th className="text-right">Current</th><th className="text-right">Comparative</th><th className="text-right">Variance</th><th className="text-right">Variance %</th></tr></thead>
            <tbody>
              {[
                ["Revenue", comparative.current.incomeStatement.totalIncome, comparative.comparative.incomeStatement.totalIncome],
                ["Expenses", comparative.current.incomeStatement.totalExpense, comparative.comparative.incomeStatement.totalExpense],
                ["Net profit/(loss)", comparative.current.incomeStatement.netProfit, comparative.comparative.incomeStatement.netProfit],
                ["Other comprehensive income", comparative.current.incomeStatement.totalOci, comparative.comparative.incomeStatement.totalOci],
                ["Total comprehensive income", comparative.current.incomeStatement.totalComprehensiveIncome, comparative.comparative.incomeStatement.totalComprehensiveIncome],
                ["Total assets", comparative.current.balanceSheet.totalAssets, comparative.comparative.balanceSheet.totalAssets],
                ["Total liabilities", comparative.current.balanceSheet.totalLiabilities, comparative.comparative.balanceSheet.totalLiabilities],
                ["Total equity", comparative.current.balanceSheet.totalEquity, comparative.comparative.balanceSheet.totalEquity],
                ["Operating cash flow", comparative.current.cashFlowStatement.netCashFromOperating, comparative.comparative.cashFlowStatement.netCashFromOperating],
                ["Investing cash flow", comparative.current.cashFlowStatement.netCashFromInvesting, comparative.comparative.cashFlowStatement.netCashFromInvesting],
                ["Financing cash flow", comparative.current.cashFlowStatement.netCashFromFinancing, comparative.comparative.cashFlowStatement.netCashFromFinancing],
                ["Cash at end of period", comparative.current.cashFlowStatement.cashAtEnd, comparative.comparative.cashFlowStatement.cashAtEnd],
                ["Closing equity", comparative.current.statementOfChangesInEquity.totalClosing, comparative.comparative.statementOfChangesInEquity.totalClosing]
              ].map(([label, current, prior]: any) => {
                const variance = current - prior;
                const percentage = prior === 0 ? null : (variance / Math.abs(prior)) * 100;
                return <tr key={label}><td>{label}</td><td className="text-right">{fmt(current)}</td><td className="text-right">{fmt(prior)}</td><td className="text-right">{fmt(variance)}</td><td className="text-right">{percentage === null ? "—" : `${percentage.toFixed(2)}%`}</td></tr>;
              })}
            </tbody>
          </table>
          {comparative.ifrs18OperatingExpenseComparativeBridge && (
            <section className="mt-6 border-t pt-4">
              <h3 className="font-semibold mb-1">IFRS 18 operating-expense comparative presentation</h3>
              <p className="text-sm mb-2">{comparative.ifrs18OperatingExpenseComparativeBridge.status}</p>
              <p className="text-xs text-slate-500 mb-3">
                Original basis: {comparative.ifrs18OperatingExpenseComparativeBridge.originallyReported.basis} ·
                {comparative.ifrs18OperatingExpenseComparativeBridge.comparativeMustRemainAsReported ? "Disclosure-analysis basis: " : "Restated basis: "}
                {(comparative.ifrs18OperatingExpenseComparativeBridge.currentAssessmentComparativeAnalysis ?? comparative.ifrs18OperatingExpenseComparativeBridge.restatedUnderCurrentPolicy).basis} ·
                Source fingerprint: {comparative.ifrs18OperatingExpenseComparativeBridge.sourceFingerprint}
              </p>
              <table className="table-base">
                <thead><tr><th>Presentation line</th><th className="text-right">Originally reported</th><th className="text-right">{comparative.ifrs18OperatingExpenseComparativeBridge.comparativeMustRemainAsReported ? "Disclosure analysis" : "Restated"}</th><th className="text-right">Movement</th></tr></thead>
                <tbody>{comparative.ifrs18OperatingExpenseComparativeBridge.lineAdjustments.map((line: any) => (
                  <tr key={line.line}><td>{line.line}</td><td className="text-right">{fmt(line.originallyReported)}</td><td className="text-right">{fmt(line.restated)}</td><td className="text-right">{fmt(line.movement)}</td></tr>
                ))}</tbody>
              </table>
              {!comparative.ifrs18OperatingExpenseComparativeBridge.complete && <p className="text-xs text-amber-700 mt-2">This comparative analysis is incomplete and must not be treated as a final disclosure.</p>}
              {comparative.ifrs18OperatingExpenseComparativeBridge.complete &&
                comparative.ifrs18ProfitOrLossComparativeBridge?.complete &&
                can("reports.disclosures.manage") && (
                <div className="mt-3 flex flex-wrap items-center gap-3">
                  <button className="btn-primary" onClick={() => void sealIfrs18ComparativeSnapshot()} disabled={loading || !!ifrs18Snapshot}>
                    {ifrs18Snapshot ? "Disclosure snapshot sealed" : "Seal immutable disclosure snapshot"}
                  </button>
                  {ifrs18Snapshot && <span className="text-xs text-slate-500">Snapshot hash: {ifrs18Snapshot.snapshotHash}</span>}
                </div>
              )}
            </section>
          )}
          {comparative.ifrs18ProfitOrLossComparativeBridge && (
            <section className="mt-6 border-t pt-4">
              <h3 className="font-semibold mb-1">IFRS 18 profit-or-loss comparative presentation</h3>
              <p className="text-sm mb-2">{comparative.ifrs18ProfitOrLossComparativeBridge.status}</p>
              <p className="text-xs text-slate-500 mb-3">
                Originally reported operating profit/loss: {fmt(comparative.ifrs18ProfitOrLossComparativeBridge.originallyReported.operatingProfitOrLoss)} ·
                {comparative.ifrs18ProfitOrLossComparativeBridge.comparativeMustRemainAsReported ? "Current-assessment analysis (disclosure only): " : "Restated operating profit/loss: "}
                {fmt((comparative.ifrs18ProfitOrLossComparativeBridge.currentAssessmentComparativeAnalysis ?? comparative.ifrs18ProfitOrLossComparativeBridge.restatedUnderCurrentPolicy).operatingProfitOrLoss)} ·
                Source fingerprint: {comparative.ifrs18ProfitOrLossComparativeBridge.sourceFingerprint}
              </p>
              {comparative.ifrs18ProfitOrLossComparativeBridge.businessActivityAssessmentChange && (
                <div className="rounded border p-3 mb-4">
                  <h4 className="font-medium mb-1">Main-business-activity assessment change — IFRS 18 B41</h4>
                  <p className="text-sm">Effective from {new Date(comparative.ifrs18ProfitOrLossComparativeBridge.businessActivityAssessmentChange.effectiveFrom).toLocaleDateString()}. The comparative statement remains as originally reported; the assessment change is applied prospectively.</p>
                  <p className="text-sm mt-2">
                    Current-period operating profit/loss before change: {comparative.ifrs18ProfitOrLossComparativeBridge.businessActivityAssessmentChange.currentPeriodBeforeChange ? fmt(comparative.ifrs18ProfitOrLossComparativeBridge.businessActivityAssessmentChange.currentPeriodBeforeChange.operatingProfitOrLoss) : "No pre-change segment in the current period"} ·
                    After change: {fmt(comparative.ifrs18ProfitOrLossComparativeBridge.businessActivityAssessmentChange.currentPeriodAfterChange.operatingProfitOrLoss)}
                  </p>
                  <h5 className="font-medium mt-3 mb-1">Prior-period affected items (disclosure only)</h5>
                  <div className="overflow-x-auto">
                    <table className="table-base">
                      <thead><tr><th>Account</th><th>Previously reported</th><th>Under new assessment</th><th className="text-right">Prior-period amount</th></tr></thead>
                      <tbody>{comparative.ifrs18ProfitOrLossComparativeBridge.businessActivityAssessmentChange.priorPeriodAffectedItems.map((line: any) => (
                        <tr key={line.accountId}><td>{line.accountCode} — {line.accountName}</td><td>{line.originallyReportedCategory ?? "Unmapped"}</td><td>{line.restatedCategory ?? "Unmapped"}</td><td className="text-right">{fmt(line.originallyReported)}</td></tr>
                      ))}</tbody>
                    </table>
                  </div>
                </div>
              )}
              <table className="table-base">
                <thead><tr><th>IFRS 18 category</th><th className="text-right">Originally reported</th><th className="text-right">{comparative.ifrs18ProfitOrLossComparativeBridge.comparativeMustRemainAsReported ? "Disclosure analysis" : "Restated"}</th><th className="text-right">Movement</th></tr></thead>
                <tbody>{comparative.ifrs18ProfitOrLossComparativeBridge.categoryAdjustments.map((line: any) => (
                  <tr key={line.category}><td>{line.category}</td><td className="text-right">{fmt(line.originallyReported)}</td><td className="text-right">{fmt(line.restated)}</td><td className="text-right">{fmt(line.movement)}</td></tr>
                ))}</tbody>
              </table>
              <h4 className="font-medium mt-4 mb-2">Account-level classification detail</h4>
              <div className="overflow-x-auto">
                <table className="table-base">
                  <thead><tr><th>Account</th><th>Original category</th><th>{comparative.ifrs18ProfitOrLossComparativeBridge.comparativeMustRemainAsReported ? "Disclosure category" : "Restated category"}</th><th className="text-right">Originally reported</th><th className="text-right">{comparative.ifrs18ProfitOrLossComparativeBridge.comparativeMustRemainAsReported ? "Disclosure amount" : "Restated"}</th><th className="text-right">Movement</th></tr></thead>
                  <tbody>{comparative.ifrs18ProfitOrLossComparativeBridge.accountLineAdjustments.map((line: any) => (
                    <tr key={line.accountId}><td>{line.accountCode} — {line.accountName}</td><td>{line.originallyReportedCategory ?? "Unmapped"}</td><td>{line.restatedCategory ?? "Unmapped"}</td><td className="text-right">{fmt(line.originallyReported)}</td><td className="text-right">{fmt(line.restated)}</td><td className="text-right">{fmt(line.movement)}</td></tr>
                  ))}</tbody>
                </table>
              </div>
              {!comparative.ifrs18ProfitOrLossComparativeBridge.complete && <p className="text-xs text-amber-700 mt-2">The required classifications or prospective assessment-change disclosures are incomplete; do not seal or issue this comparative disclosure.</p>}
            </section>
          )}
          {savedIfrs18Snapshots.length > 0 && (
            <section className="mt-6 border-t pt-4">
              <h3 className="font-semibold mb-2">Saved IFRS 18 disclosure snapshots</h3>
              <div className="overflow-x-auto">
                <table className="table-base">
                  <thead><tr><th>Sealed at (UTC)</th><th>Comparative period</th><th>Current period</th><th>Integrity hash</th><th></th></tr></thead>
                  <tbody>{savedIfrs18Snapshots.map((snapshot: any) => (
                    <tr key={snapshot.snapshotHash}>
                      <td>{new Date(snapshot.createdAtUtc).toLocaleString()}</td>
                      <td>{String(snapshot.comparativeBridge.comparativePeriodStart).slice(0, 10)} – {String(snapshot.comparativeBridge.comparativePeriodEnd).slice(0, 10)}</td>
                      <td>{String(snapshot.comparativeBridge.currentPeriodStart).slice(0, 10)} – {String(snapshot.comparativeBridge.currentPeriodEnd).slice(0, 10)}</td>
                      <td className="font-mono text-xs">{snapshot.snapshotHash.slice(0, 16)}…</td>
                      <td><button className="btn-secondary" onClick={() => void openSavedIfrs18Snapshot(snapshot)} disabled={loading}>Open snapshot</button></td>
                    </tr>
                  ))}</tbody>
                </table>
              </div>
            </section>
          )}
          <p className="text-xs text-slate-500 mt-3">Notes are included in both packs and are available through the Notes tab for each period. This summary does not replace framework-required line-by-line comparative disclosures.</p>
        </div>
      )}

      {tab === "tb" && trialBalance && (
        <div className="card overflow-x-auto">
          <table className="table-base">
            <thead><tr><th>Code</th><th>Account</th><th>Debit</th><th>Credit</th></tr></thead>
            <tbody>
              {trialBalance.lines.map((l: any, idx: number) => (
                <tr key={idx}><td>{l.code}</td><td>{l.name}</td><td className="text-right">{fmt(l.debit)}</td><td className="text-right">{fmt(l.credit)}</td></tr>
              ))}
              <tr className="font-semibold"><td colSpan={2}>Total</td><td className="text-right">{fmt(trialBalance.totalDebit)}</td><td className="text-right">{fmt(trialBalance.totalCredit)}</td></tr>
            </tbody>
          </table>
        </div>
      )}

      {tab === "is" && incomeStatement && (
        <div className="card">
          <h3 className="font-semibold mb-2">Income</h3>
          <table className="table-base mb-4"><tbody>{incomeStatement.incomeLines.map((l: any, i: number) => (<tr key={i}><td>{l.name}</td><td className="text-right">{fmt(l.credit)}</td></tr>))}</tbody></table>
          <h3 className="font-semibold mb-2">Expenses</h3>
          <table className="table-base mb-4"><tbody>{incomeStatement.expenseLines.map((l: any, i: number) => (<tr key={i}><td>{l.name}</td><td className="text-right">{fmt(l.debit)}</td></tr>))}</tbody></table>
          <div className="border-t pt-3 font-semibold flex justify-between"><span>Net Profit for the Period</span><span>{fmt(incomeStatement.netProfit)}</span></div>

          <h3 className="font-semibold mb-2 mt-6">Other Comprehensive Income</h3>
          {incomeStatement.ociLines.length === 0 && <p className="text-sm text-slate-400">No OCI movements this period (e.g. asset revaluations, foreign operation translation).</p>}
          <table className="table-base mb-2"><tbody>{incomeStatement.ociLines.map((l: any, i: number) => (<tr key={i}><td>{l.accountName}</td><td className="text-right">{fmt(l.amount)}</td></tr>))}</tbody></table>
          <div className="border-t pt-3 font-semibold flex justify-between text-brand-700"><span>Total Comprehensive Income</span><span>{fmt(incomeStatement.totalComprehensiveIncome)}</span></div>
        </div>
      )}

      {tab === "bs" && balanceSheet && (
        <div className="grid grid-cols-1 md:grid-cols-3 gap-4">
          {[["Assets", balanceSheet.assets, balanceSheet.totalAssets], ["Liabilities", balanceSheet.liabilities, balanceSheet.totalLiabilities], ["Equity", balanceSheet.equity, balanceSheet.totalEquity]].map(([title, lines, total]: any) => (
            <div key={title} className="card">
              <h3 className="font-semibold mb-2">{title}</h3>
              <table className="table-base"><tbody>{lines.map((l: any, i: number) => (<tr key={i}><td>{l.name}</td><td className="text-right">{fmt(l.debit || l.credit)}</td></tr>))}</tbody></table>
              <div className="border-t pt-2 mt-2 font-semibold flex justify-between"><span>Total</span><span>{fmt(total)}</span></div>
            </div>
          ))}
        </div>
      )}

      {tab === "equity" && equity && (
        <div className="card overflow-x-auto">
          <table className="table-base">
            <thead><tr><th>Account</th><th>Opening</th><th>Profit</th><th>OCI</th><th>Dividends</th><th>Share Capital</th><th>Other</th><th>Closing</th></tr></thead>
            <tbody>
              {equity.accounts.map((a: any, i: number) => (
                <tr key={i}>
                  <td>{a.accountName}</td><td className="text-right">{fmt(a.openingBalance)}</td><td className="text-right">{fmt(a.profitForPeriod)}</td>
                  <td className="text-right">{fmt(a.ociMovement)}</td><td className="text-right">{fmt(a.dividendsDeclared)}</td>
                  <td className="text-right">{fmt(a.shareCapitalMovement)}</td><td className="text-right">{fmt(a.otherMovement)}</td><td className="text-right font-medium">{fmt(a.closingBalance)}</td>
                </tr>
              ))}
              <tr className="font-semibold"><td>Total</td><td className="text-right">{fmt(equity.totalOpening)}</td><td colSpan={5}></td><td className="text-right">{fmt(equity.totalClosing)}</td></tr>
            </tbody>
          </table>
        </div>
      )}

      {tab === "cashflow" && cashFlow && (
        <div className="card space-y-4">
          <div>
            <h3 className="font-semibold mb-2">Operating Activities</h3>
            <div className="flex justify-between text-sm py-1"><span>Net Profit</span><span>{fmt(cashFlow.netProfit)}</span></div>
            {cashFlow.operatingAdjustments.map((l: any, i: number) => (<div key={i} className="flex justify-between text-sm py-1"><span>{l.label}</span><span>{fmt(l.amount)}</span></div>))}
            <div className="border-t pt-2 mt-1 font-semibold flex justify-between"><span>Net Cash from Operating Activities</span><span>{fmt(cashFlow.netCashFromOperating)}</span></div>
          </div>
          <div>
            <h3 className="font-semibold mb-2">Investing Activities</h3>
            {cashFlow.investingActivities.map((l: any, i: number) => (<div key={i} className="flex justify-between text-sm py-1"><span>{l.label}</span><span>{fmt(l.amount)}</span></div>))}
            <div className="border-t pt-2 mt-1 font-semibold flex justify-between"><span>Net Cash from Investing Activities</span><span>{fmt(cashFlow.netCashFromInvesting)}</span></div>
          </div>
          <div>
            <h3 className="font-semibold mb-2">Financing Activities</h3>
            {cashFlow.financingActivities.map((l: any, i: number) => (<div key={i} className="flex justify-between text-sm py-1"><span>{l.label}</span><span>{fmt(l.amount)}</span></div>))}
            <div className="border-t pt-2 mt-1 font-semibold flex justify-between"><span>Net Cash from Financing Activities</span><span>{fmt(cashFlow.netCashFromFinancing)}</span></div>
          </div>
          <div className="border-t-2 pt-3 space-y-1">
            <div className="flex justify-between font-semibold"><span>Net Increase/(Decrease) in Cash</span><span>{fmt(cashFlow.netIncreaseInCash)}</span></div>
            <div className="flex justify-between text-sm"><span>Cash at Start of Period</span><span>{fmt(cashFlow.cashAtStart)}</span></div>
            <div className="flex justify-between text-sm font-semibold"><span>Cash at End of Period</span><span>{fmt(cashFlow.cashAtEnd)}</span></div>
            {Math.abs(cashFlow.reconciliationDifference) > 0.01 ? (
              <div className="text-xs text-amber-700 mt-2">Cash reconciliation difference: {fmt(cashFlow.reconciliationDifference)}. Investigate the classification exceptions and cash-equivalent account mapping before relying on this statement.</div>
            ) : (
              <div className="text-xs text-emerald-700 mt-2">Cash movement reconciles to the reported closing cash balance.</div>
            )}
            {(cashFlow.nonCashInvestingAndFinancing?.length ?? 0) > 0 && (
              <div className="mt-4">
                <h3 className="font-semibold mb-2">Non-cash investing and financing transactions</h3>
                {cashFlow.nonCashInvestingAndFinancing.map((line: any, i: number) => (
                  <div key={i} className="flex justify-between text-sm py-1"><span>{line.label}</span><span>{fmt(line.amount)}</span></div>
                ))}
              </div>
            )}
            {(cashFlow.classificationExceptions?.length ?? 0) > 0 && (
              <div className="mt-4 rounded border border-amber-300 bg-amber-50 p-3">
                <h3 className="font-semibold text-amber-800 mb-2">Cash-flow classification exceptions</h3>
                <ul className="list-disc pl-5 text-sm text-amber-800">
                  {cashFlow.classificationExceptions.map((item: string, i: number) => <li key={i}>{item}</li>)}
                </ul>
              </div>
            )}
          </div>
        </div>
      )}

      {tab === "notes" && notes && (
        <div className="space-y-6">
          <div className="card"><h3 className="font-semibold mb-2">1. Basis of Preparation & Accounting Policies</h3><p className="text-sm text-slate-600 leading-relaxed">{notes.accountingPoliciesNote}</p></div>

          <div className="card overflow-x-auto">
            <h3 className="font-semibold mb-2">2. Property, Plant & Equipment</h3>
            <table className="table-base">
              <thead><tr><th>Category</th><th>Opening Cost</th><th>Additions</th><th>Disposals</th><th>Revaluations</th><th>Closing Cost</th><th>Dep. Charge</th><th>Closing Acc. Dep</th><th>Closing NBV</th></tr></thead>
              <tbody>{notes.propertyPlantEquipment.map((p: any, i: number) => (
                <tr key={i}><td>{p.categoryName}</td><td className="text-right">{fmt(p.openingCost)}</td><td className="text-right">{fmt(p.additions)}</td>
                  <td className="text-right">{fmt(p.disposalsAtCost)}</td><td className="text-right">{fmt(p.revaluations)}</td><td className="text-right">{fmt(p.closingCost)}</td>
                  <td className="text-right">{fmt(p.depreciationCharge)}</td><td className="text-right">{fmt(p.closingAccDep)}</td><td className="text-right font-medium">{fmt(p.closingNbv)}</td></tr>
              ))}</tbody>
            </table>
          </div>

          <div className="card overflow-x-auto">
            <h3 className="font-semibold mb-2">3. Inventory</h3>
            <table className="table-base"><thead><tr><th>Item</th><th>Method</th><th>Qty on Hand</th><th>Avg Cost</th><th>Value</th></tr></thead>
              <tbody>{notes.inventory.map((n: any, i: number) => (<tr key={i}><td>{n.itemName}</td><td>{n.valuationMethod}</td><td className="text-right">{n.quantityOnHand}</td><td className="text-right">{n.averageCost.toFixed(4)}</td><td className="text-right">{fmt(n.totalValue)}</td></tr>))}</tbody>
            </table>
          </div>

          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            <div className="card overflow-x-auto">
              <h3 className="font-semibold mb-2">4a. Trade Receivables Ageing</h3>
              <table className="table-base"><thead><tr><th>Customer</th><th>Current</th><th>30d</th><th>60d</th><th>90d+</th></tr></thead>
                <tbody>{notes.tradeReceivablesAgeing.map((r: any, i: number) => (<tr key={i}><td>{r.customerName}</td><td className="text-right">{fmt(r.current)}</td><td className="text-right">{fmt(r.days30)}</td><td className="text-right">{fmt(r.days60)}</td><td className="text-right">{fmt(r.days90Plus)}</td></tr>))}</tbody>
              </table>
            </div>
            <div className="card overflow-x-auto">
              <h3 className="font-semibold mb-2">4b. Trade Payables Ageing</h3>
              <table className="table-base"><thead><tr><th>Supplier</th><th>Current</th><th>30d</th><th>60d</th><th>90d+</th></tr></thead>
                <tbody>{notes.tradePayablesAgeing.map((r: any, i: number) => (<tr key={i}><td>{r.supplierName}</td><td className="text-right">{fmt(r.current)}</td><td className="text-right">{fmt(r.days30)}</td><td className="text-right">{fmt(r.days60)}</td><td className="text-right">{fmt(r.days90Plus)}</td></tr>))}</tbody>
              </table>
            </div>
          </div>

          <div className="card overflow-x-auto">
            <h3 className="font-semibold mb-2">5. Share Capital Movements</h3>
            <table className="table-base"><tbody>{notes.shareCapital.map((s: any, i: number) => (<tr key={i}><td>{new Date(s.date).toLocaleDateString()}</td><td>{s.description}</td><td className="text-right">{fmt(s.amount)}</td></tr>))}</tbody></table>
          </div>

          <div className="card overflow-x-auto">
            <h3 className="font-semibold mb-2">6. Related Party Transactions (Inter-Company)</h3>
            {notes.relatedPartyTransactions.length === 0 && <p className="text-sm text-slate-400">No inter-company transactions this period.</p>}
            <table className="table-base"><thead><tr><th>Group Entity</th><th>Amount</th><th>Direction</th><th>Status</th></tr></thead>
              <tbody>{notes.relatedPartyTransactions.map((r: any, i: number) => (<tr key={i}><td>{r.counterpartyCompanyName}</td><td className="text-right">{fmt(r.amount)}</td><td>{r.direction}</td><td>{r.status}</td></tr>))}</tbody>
            </table>
          </div>

          {notes.segmentReporting.length > 0 && (
            <div className="card overflow-x-auto">
              <h3 className="font-semibold mb-2">7. Segment Reporting (IFRS 8)</h3>
              <table className="table-base"><thead><tr><th>Segment</th><th>Revenue</th><th>Expense</th><th>Result</th></tr></thead>
                <tbody>{notes.segmentReporting.map((s: any, i: number) => (<tr key={i}><td>{s.segmentName}</td><td className="text-right">{fmt(s.revenue)}</td><td className="text-right">{fmt(s.expense)}</td><td className="text-right">{fmt(s.result)}</td></tr>))}</tbody>
              </table>
            </div>
          )}

          {notes.otherDisclosures.length > 0 && (
            <div className="card">
              <h3 className="font-semibold mb-2">Other Disclosures</h3>
              {notes.otherDisclosures.map((d: any) => (<div key={d.id} className="mb-3"><div className="font-medium text-sm">{d.noteTitle}</div><div className="text-sm text-slate-600">{d.noteBody}</div></div>))}
            </div>
          )}
        </div>
      )}
    </AppShell>
  );
}
