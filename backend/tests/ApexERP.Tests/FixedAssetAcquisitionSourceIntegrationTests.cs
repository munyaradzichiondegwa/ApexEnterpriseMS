using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class FixedAssetAcquisitionSourceIntegrationTests
{
    [PostgresFact]
    public async Task Acquisition_source_is_company_scoped_unique_and_protects_the_posted_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var company = Guid.NewGuid();
        var assetTenantId = Guid.NewGuid();
        var category = Guid.NewGuid();
        var cost = Guid.NewGuid();
        var accumulated = Guid.NewGuid();
        var expense = Guid.NewGuid();
        var bank = Guid.NewGuid();
        var line = Guid.NewGuid();
        var journal = Guid.NewGuid();
        var apLine = Guid.NewGuid();
        var apJournal = Guid.NewGuid();
        var fakeLine = Guid.NewGuid();
        var period = Guid.NewGuid();
        var date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = assetTenantId, Name = "Asset test tenant", IsActive = true });
            seed.Companies.Add(new Company { Id = company, TenantId = assetTenantId, Name = "Acquisition source", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = period, CompanyId = company, Year = 2026, PeriodNo = 12, StartDate = date, EndDate = date.AddDays(30), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cost, CompanyId = company, Code = "1500", Name = "Cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulated, CompanyId = company, Code = "1590", Name = "Accumulated", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expense, CompanyId = company, Code = "6100", Name = "Expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bank, CompanyId = company, Code = "1100", Name = "Bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory { Id = category, CompanyId = company, Name = "Plant", AssetAccountId = cost, AccumulatedDepreciationAccountId = accumulated, DepreciationExpenseAccountId = expense, DefaultUsefulLifeMonths = 60 });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = journal, CompanyId = company, EntryNo = "ACQ-1", EntryDate = date, PeriodId = period, Source = JournalSource.Assets, Reference = "FA-1", Status = JournalStatus.Posted,
                    Lines = new List<JournalLine> {
                        new() { Id = line, GlAccountId = cost, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                        new() { Id = Guid.NewGuid(), GlAccountId = bank, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                    } },
                new JournalEntry { Id = apJournal, CompanyId = company, EntryNo = "AP-FA-1", EntryDate = date, PeriodId = period, Source = JournalSource.AP, Reference = "PINV-FA-001", Status = JournalStatus.Posted,
                    Lines = new List<JournalLine> {
                        new() { Id = apLine, GlAccountId = cost, Debit = 200m, BaseDebit = 200m, Currency = "USD", ExchangeRate = 1m, Narrative = "Purchase expense/asset" },
                        new() { Id = Guid.NewGuid(), GlAccountId = bank, Credit = 200m, BaseCredit = 200m, Currency = "USD", ExchangeRate = 1m }
                    } });
            var supplier = new Supplier { Id = Guid.NewGuid(), CompanyId = company, Code = "FA-SUP", Name = "Asset supplier", Currency = "USD" };
            seed.Suppliers.Add(supplier);
            seed.ApInvoices.Add(new ApInvoice
            {
                CompanyId = company, SupplierId = supplier.Id, InvoiceNo = "PINV-FA-001",
                InvoiceDate = date, DueDate = date, Currency = "USD", ExchangeRate = 1m,
                Subtotal = 200m, Total = 200m, Outstanding = 200m, Status = InvoiceStatus.Posted,
                JournalEntryId = apJournal,
                Lines = new List<ApInvoiceLine> { new() { GlAccountId = cost, Quantity = 1m, UnitCost = 200m, LineSubtotal = 200m, LineTotal = 200m } }
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(company, tenantId: assetTenantId);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var service = new FixedAssetService(ctx, gl);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAssetAsync(company, "BAD", "Bad", category, date, 99m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: line));
        var asset = await service.RegisterAssetAsync(company, "FA-1", "Plant", category, date, 100m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: line);
        Assert.Equal(line, asset.AcquisitionJournalLineId);
        var apAcquiredAsset = await service.RegisterAssetAsync(company, "FA-AP-1", "AP-invoiced plant", category,
            date, 200m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: apLine);
        Assert.Equal(apLine, apAcquiredAsset.AcquisitionJournalLineId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAssetAsync(company, "FA-2", "Duplicate", category, date, 100m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: line));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gl.ReverseAsync(company, journal, date, "Attempt reversal"));
        var result = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(result.Reconciled, string.Join("; ", result.Rows.SelectMany(x => x.Exceptions)));

        // The linked posted debit must continue to equal the asset's recorded acquisition cost.
        asset.AcquisitionCost = 99m;
        await ctx.SaveChangesAsync();
        var mismatchedCost = await service.GetLifecycleReconciliationAsync(company);
        var mismatchedCostRow = Assert.Single(mismatchedCost.Rows.Where(x => x.AssetNo == "FA-1"));
        Assert.False(mismatchedCostRow.JournalEvidenceComplete);
        Assert.False(mismatchedCost.Reconciled);

        asset.AcquisitionCost = 100m;
        await ctx.SaveChangesAsync();
        var restored = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(restored.Reconciled, string.Join("; ", restored.Rows.SelectMany(x => x.Exceptions)));
        // An orphan AP journal must not qualify, even when its debit otherwise matches.
        await using (var seed = db.NewContext(null))
        {
            var fakeJournal = new JournalEntry
            {
                CompanyId = company, EntryNo = "AP-FA-FAKE", EntryDate = date, PeriodId = period,
                Source = JournalSource.AP, Reference = "PINV-NOT-EXIST", Status = JournalStatus.Posted,
                Lines = new List<JournalLine> {
                    new() { Id = fakeLine, GlAccountId = cost, Debit = 200m, BaseDebit = 200m, Currency = "USD", ExchangeRate = 1m, Narrative = "Purchase expense/asset" },
                    new() { GlAccountId = bank, Credit = 200m, BaseCredit = 200m, Currency = "USD", ExchangeRate = 1m }
                }
            };
            seed.JournalEntries.Add(fakeJournal);
            await seed.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAssetAsync(company, "FA-FAKE", "No invoice", category, date, 200m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: fakeLine));

    }

    [PostgresFact]
    public async Task Acquisition_journal_line_cannot_be_linked_to_an_asset_in_another_company()
    {
        await using var db = await TestDb.CreateAsync();
        var sourceCompanyId = Guid.NewGuid();
        var assetTenantId = Guid.NewGuid();
        var targetCompanyId = Guid.NewGuid();
        var sourceCategoryId = Guid.NewGuid();
        var targetCategoryId = Guid.NewGuid();
        var sourceAssetAccountId = Guid.NewGuid();
        var sourceAccumulatedAccountId = Guid.NewGuid();
        var sourceExpenseAccountId = Guid.NewGuid();
        var sourceBankAccountId = Guid.NewGuid();
        var targetAssetAccountId = Guid.NewGuid();
        var targetAccumulatedAccountId = Guid.NewGuid();
        var targetExpenseAccountId = Guid.NewGuid();
        var sourceLineId = Guid.NewGuid();
        var sourcePeriodId = Guid.NewGuid();
        var acquisitionDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = assetTenantId, Name = "Asset test tenant", IsActive = true });
            seed.Companies.AddRange(
                new Company { Id = sourceCompanyId, TenantId = assetTenantId, Name = "Asset source company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = targetCompanyId, TenantId = assetTenantId, Name = "Asset target company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = sourcePeriodId, CompanyId = sourceCompanyId, Year = 2026, PeriodNo = 12,
                StartDate = acquisitionDate, EndDate = acquisitionDate.AddDays(30), Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = sourceAssetAccountId, CompanyId = sourceCompanyId, Code = "1500", Name = "Source asset cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = sourceAccumulatedAccountId, CompanyId = sourceCompanyId, Code = "1590", Name = "Source accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = sourceExpenseAccountId, CompanyId = sourceCompanyId, Code = "6100", Name = "Source depreciation expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = sourceBankAccountId, CompanyId = sourceCompanyId, Code = "1100", Name = "Source bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = targetAssetAccountId, CompanyId = targetCompanyId, Code = "1500", Name = "Target asset cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = targetAccumulatedAccountId, CompanyId = targetCompanyId, Code = "1590", Name = "Target accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = targetExpenseAccountId, CompanyId = targetCompanyId, Code = "6100", Name = "Target depreciation expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.AddRange(
                new AssetCategory
                {
                    Id = sourceCategoryId, CompanyId = sourceCompanyId, Name = "Source plant",
                    AssetAccountId = sourceAssetAccountId, AccumulatedDepreciationAccountId = sourceAccumulatedAccountId,
                    DepreciationExpenseAccountId = sourceExpenseAccountId, DefaultUsefulLifeMonths = 60
                },
                new AssetCategory
                {
                    Id = targetCategoryId, CompanyId = targetCompanyId, Name = "Target plant",
                    AssetAccountId = targetAssetAccountId, AccumulatedDepreciationAccountId = targetAccumulatedAccountId,
                    DepreciationExpenseAccountId = targetExpenseAccountId, DefaultUsefulLifeMonths = 60
                });
            seed.JournalEntries.Add(new JournalEntry
            {
                CompanyId = sourceCompanyId, EntryNo = "SOURCE-ACQUISITION-001",
                EntryDate = acquisitionDate, PeriodId = sourcePeriodId, Source = JournalSource.Assets,
                Reference = "SOURCE-ACQUISITION-001", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { Id = sourceLineId, GlAccountId = sourceAssetAccountId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = sourceBankAccountId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var target = db.NewContext(targetCompanyId, tenantId: assetTenantId);
        var gl = new GlPostingService(target, new AuditService(target), new JournalControlOptions());
        var service = new FixedAssetService(target, gl);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RegisterAssetAsync(targetCompanyId, "FA-CROSS-COMPANY", "Cross-company asset",
                targetCategoryId, acquisitionDate, 100m, DepreciationMethod.StraightLine,
                60, 0m, null, acquisitionJournalLineId: sourceLineId));

        Assert.Contains("Acquisition source must be a posted AP invoice or asset-specific opening journal debit", error.Message);
        Assert.Empty(await target.FixedAssets.ToListAsync());
    }


    [PostgresFact]
    public async Task Asset_tag_is_trimmed_and_case_insensitively_unique_within_company()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var assetTenantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var accumulatedAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = assetTenantId, Name = "Asset test tenant", IsActive = true });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = assetTenantId, Name = "Asset tag uniqueness", BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Asset cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Tagged equipment",
                AssetAccountId = assetAccountId, AccumulatedDepreciationAccountId = accumulatedAccountId,
                DepreciationExpenseAccountId = expenseAccountId, DefaultUsefulLifeMonths = 60
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: assetTenantId);
        var service = new FixedAssetService(ctx,
            new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
        var asset = await service.RegisterAssetAsync(companyId, "TAG-ASSET-001", "Tagged equipment",
            categoryId, date, 100m, DepreciationMethod.StraightLine, 60, 0m, null,
            assetTagValue: "  RFID-0001  ");

        Assert.Equal("RFID-0001", asset.AssetTagValue);
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RegisterAssetAsync(companyId, "TAG-ASSET-002", "Duplicate tag",
                categoryId, date, 100m, DepreciationMethod.StraightLine, 60, 0m, null,
                assetTagValue: "rfid-0001"));
        Assert.Contains("asset tag value already exists", duplicate.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(await ctx.FixedAssets.Where(x => x.CompanyId == companyId).ToListAsync());
    }

}
