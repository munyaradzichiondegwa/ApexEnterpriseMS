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
        return await db.JournalEntries.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ApInvoices.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ArInvoices.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ApPayments.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ArReceipts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PayrollRuns.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.InventoryMovements.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.BankTransactions.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PurchaseOrders.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.GoodsReceipts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.FixedAssets.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.DepreciationEntries.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.SupplierReturns.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.IntercompanyTransactions.IgnoreQueryFilters().AnyAsync(x => x.FromCompanyId == companyId || x.ToCompanyId == companyId, ct) ||
            await db.NettingBatches.IgnoreQueryFilters().AnyAsync(x => x.CompanyAId == companyId || x.CompanyBId == companyId, ct) ||
            await db.DividendDeclarations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.EclProvisionRuns.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.AccrualSchedules.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ProjectCostJournals.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            // Draft measurement schedules and governed monetary registers are also tied to
            // the current functional currency even before they generate a journal.
            await db.MaterialityConfigurations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PrepaymentSchedules.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.RevenueContracts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ImpairmentAssessments.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.InventoryNrvAssessments.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.CreditLimitOverrides.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ArCreditNotes.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ApPaymentRuns.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.BankReconciliations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PettyCashFunds.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PettyCashVouchers.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            // Public-sector budget, commitment and cash-source records can contain
            // functional-currency amounts before a corresponding GL journal is posted.
            await db.FundCentres.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PublicSectorBudgetVersions.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PublicSectorBudgetVersionLines.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PublicSectorBudgetReconciliations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PublicSectorBudgetAllocations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PublicSectorBudgetExecutionActuals.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PublicSectorBudgetVarianceExplanations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.Commitments.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.CommitmentLedgerEntries.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PublicSectorExpectedCashSources.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PublicSectorCashSourceSubmissions.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PublicSectorCashSourceReconciliationLines.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            // Imported statement batches carry denomination and opening/closing balances
            // even when their transactions have not yet been matched or journaled.
            await db.BankStatementImportBatches.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.BankStatementImportedTransactions.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ExternalCashbookImportBatches.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ExternalCashbookImportedTransactions.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ExternalCashbookTransferPairs.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.AssetRevaluations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            // Inventory cost layers, asset components and project/manufacturing cost plans
            // can hold functional-currency valuations without a posted journal yet.
            await db.InventoryCostLayers.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.InventoryLotBalances.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.FixedAssetComponentAllocations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ProjectResourcePlans.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ProjectMilestones.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ProjectMilestoneBillings.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ProjectMilestoneCredits.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ProjectCloseouts.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.SalesQuotes.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.SalesOrders.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.CustomerReturns.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.WorkOrders.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ManufacturingWorkCentres.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.WorkOrderRoutingOperations.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ManufacturingScrapRecords.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ManufacturingReworkRecords.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ManufacturingVariances.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            // Donor and statutory source registers may carry transaction currency before
            // the corresponding subledger or GL settlement is completed.
            await db.Grants.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.SubAwards.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.Distributions.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.GrantCloseoutChecklists.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ModifiedCashRecognitionPolicies.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ModifiedCashRecognitionMappings.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ModifiedCashRecognitionLedgerEvents.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PublicSectorGoodsReceiptAcceptances.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ZimbabweDswtWithholdingRecords.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ZimbabweDswtFilings.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ZimbabweElectronicCommerceRevenueRecords.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ZimbabweElectronicCommerceFilings.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.FinancialStatementNotes.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct);
    }
}
