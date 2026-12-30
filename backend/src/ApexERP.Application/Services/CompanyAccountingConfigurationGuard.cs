using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

/// <summary>
/// Prevents changing a company's measurement currency after currency-sensitive accounting
/// source documents or posted ledger activity exist. The guard is called while the shared
/// company-accounting-configuration transaction lock is held.
/// </summary>
public static class CompanyAccountingConfigurationGuard
{
    public static async Task<bool> HasCurrencySensitiveActivityAsync(
        ApexErpDbContext db, Guid companyId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty)
            throw new ArgumentException("A company is required.", nameof(companyId));

        using var crossTenant = db.CrossTenantScope();

        // Evaluate the entire source inventory in one SQL round-trip. This endpoint is
        // rarely used, but a chain of dozens of sequential AnyAsync calls would otherwise
        // make a legitimate configuration check scale with the number of modules.
        return await db.Companies.IgnoreQueryFilters().AnyAsync(company =>
            company.Id == companyId && (
                db.JournalEntries.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.GlAccounts.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id && x.CurrentBalance != 0m) ||
                db.ApInvoices.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ArInvoices.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ApPayments.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ArReceipts.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PayrollRuns.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.InventoryMovements.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.BankTransactions.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PurchaseOrders.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.GoodsReceipts.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.FixedAssets.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.DepreciationEntries.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.SupplierReturns.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.IntercompanyTransactions.IgnoreQueryFilters().Any(x =>
                    x.FromCompanyId == company.Id || x.ToCompanyId == company.Id) ||
                db.NettingBatches.IgnoreQueryFilters().Any(x =>
                    x.CompanyAId == company.Id || x.CompanyBId == company.Id) ||
                db.DividendDeclarations.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.EclProvisionRuns.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.AccrualSchedules.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ProjectCostJournals.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                // Project budgets are denominated in the company's functional-currency measurement basis.
                db.Projects.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id && x.Budget > 0m) ||
                db.MaterialityConfigurations.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ApprovalDelegations.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id && x.MaxAmount.HasValue) ||
                db.ApprovalMatrixTiers.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PrepaymentSchedules.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.RevenueContracts.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ImpairmentAssessments.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.InventoryNrvAssessments.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.CreditLimitOverrides.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ArCreditNotes.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ApPaymentRuns.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.BankReconciliations.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PettyCashFunds.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PettyCashVouchers.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.FundCentres.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PublicSectorBudgetVersions.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PublicSectorBudgetVersionLines.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PublicSectorBudgetReconciliations.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PublicSectorBudgetAllocations.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PublicSectorBudgetExecutionActuals.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PublicSectorBudgetVarianceExplanations.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.Commitments.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.CommitmentLedgerEntries.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PublicSectorExpectedCashSources.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PublicSectorCashSourceSubmissions.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PublicSectorCashSourceReconciliationLines.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.BankStatementImportBatches.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.BankStatementImportedTransactions.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ExternalCashbookImportBatches.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ExternalCashbookImportedTransactions.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ExternalCashbookTransferPairs.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.AssetRevaluations.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.InventoryCostLayers.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.InventoryLotBalances.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.InventoryItems.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id &&
                    (x.AverageCost != 0m || x.StandardSalesPrice != 0m)) ||
                db.FixedAssetComponentAllocations.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.Projects.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id && x.Budget != 0m) ||
                db.ProjectResourcePlans.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                // Timesheet bill rates are monetary project actuals with no independent
                // currency field; they use the company's functional-currency basis.
                db.Timesheets.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id && x.BillRate.HasValue) ||
                db.ProjectMilestones.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ProjectMilestoneBillings.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ProjectMilestoneCredits.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ProjectCloseouts.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.SalesQuotes.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.SalesOrders.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                // Tender bid prices have no separate currency column and therefore retain
                // the company's functional-currency basis used when the bid was submitted.
                db.TenderBids.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.CustomerReturns.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.WorkOrders.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ManufacturingWorkCentres.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.WorkOrderRoutingOperations.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ManufacturingScrapRecords.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ManufacturingReworkRecords.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ManufacturingVariances.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.Grants.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.SubAwards.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.Distributions.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.GrantCloseoutChecklists.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ModifiedCashRecognitionPolicies.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ModifiedCashRecognitionMappings.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ModifiedCashRecognitionLedgerEvents.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.PublicSectorGoodsReceiptAcceptances.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ZimbabweDswtWithholdingRecords.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ZimbabweDswtFilings.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ZimbabweElectronicCommerceRevenueRecords.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.ZimbabweElectronicCommerceFilings.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id) ||
                db.FinancialStatementNotes.IgnoreQueryFilters().Any(x => x.CompanyId == company.Id)
            ), ct);
    }
}
