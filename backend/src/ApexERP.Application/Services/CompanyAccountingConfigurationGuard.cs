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

        return await db.JournalEntries.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ApInvoices.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ArInvoices.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ApPayments.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ArReceipts.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PayrollRuns.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.InventoryMovements.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.BankTransactions.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.PurchaseOrders.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.GoodsReceipts.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.FixedAssets.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.DepreciationEntries.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.SupplierReturns.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.IntercompanyTransactions.IgnoreQueryFilters().AnyAsync(x => x.FromCompanyId == companyId || x.ToCompanyId == companyId, ct) ||
            await db.NettingBatches.IgnoreQueryFilters().AnyAsync(x => x.CompanyAId == companyId || x.CompanyBId == companyId, ct) ||
            await db.DividendDeclarations.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.EclProvisionRuns.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.AccrualSchedules.AnyAsync(x => x.CompanyId == companyId, ct) ||
            await db.ProjectCostJournals.AnyAsync(x => x.CompanyId == companyId, ct);
    }
}
