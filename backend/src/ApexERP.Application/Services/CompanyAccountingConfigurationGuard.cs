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
            await db.ProjectCostJournals.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId, ct);
    }
}
