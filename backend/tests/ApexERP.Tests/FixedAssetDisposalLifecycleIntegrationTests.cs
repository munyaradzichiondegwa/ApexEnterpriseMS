using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class FixedAssetDisposalLifecycleIntegrationTests
{
    [PostgresFact]
    public async Task Disposal_preserves_acquisition_source_and_posts_balanced_loss()
    {
        await using var db = await TestDb.CreateAsync();
        var company = Guid.NewGuid();
        var assetTenantId = Guid.NewGuid();
        var category = Guid.NewGuid();
        var cost = Guid.NewGuid();
        var accumulated = Guid.NewGuid();
        var expense = Guid.NewGuid();
        var bank = Guid.NewGuid();
        var foreignAssetAccount = Guid.NewGuid();
        var bankRegister = Guid.NewGuid();
        var line = Guid.NewGuid();
        var journal = Guid.NewGuid();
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
                new GlAccount { Id = bank, CompanyId = company, Code = "1100", Name = "Bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true, IsBankAccount = true },
                new GlAccount { Id = foreignAssetAccount, CompanyId = company, Code = "1190", Name = "Foreign-currency receivable", Type = GlAccountType.Asset, Currency = "EUR", IsActive = true, IsPostable = true });
            seed.BankAccounts.Add(new BankAccount
            {
                Id = bankRegister, CompanyId = company, Name = "Disposal proceeds bank",
                AccountNo = "FA-DISPOSAL-001", BankName = "Test Bank", Currency = "USD",
                GlAccountId = bank
            });
            seed.AssetCategories.Add(new AssetCategory { Id = category, CompanyId = company, Name = "Plant", AssetAccountId = cost, AccumulatedDepreciationAccountId = accumulated, DepreciationExpenseAccountId = expense, DefaultUsefulLifeMonths = 60 });
            seed.JournalEntries.Add(new JournalEntry { Id = journal, CompanyId = company, EntryNo = "ACQ-1", EntryDate = date, PeriodId = period, Source = JournalSource.Assets, Reference = "FA-1", Status = JournalStatus.Posted,
                Lines = new List<JournalLine> {
                    new() { Id = line, GlAccountId = cost, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { Id = Guid.NewGuid(), GlAccountId = bank, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                } });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(company, tenantId: assetTenantId);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var service = new FixedAssetService(ctx, gl);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAssetAsync(company, "BAD", "Bad", category, date, 99m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: line));
        var asset = await service.RegisterAssetAsync(company, "FA-1", "Plant", category, date, 100m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: line);
        Assert.Equal(line, asset.AcquisitionJournalLineId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAssetAsync(company, "FA-2", "Duplicate", category, date, 100m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: line));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gl.ReverseAsync(company, journal, date, "Attempt reversal"));
        var result = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(result.Reconciled, string.Join("; ", result.Rows.SelectMany(x => x.Exceptions)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DisposeAsync(
            company, asset.Id, date.AddDays(2), 80m, cost, expense));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DisposeAsync(
            company, asset.Id, date.AddDays(2), 80m, accumulated, expense));
        Assert.Equal(AssetStatus.Active, asset.Status);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DisposeAsync(
            company, asset.Id, date.AddDays(2), 80m, foreignAssetAccount, expense));
        Assert.Equal(AssetStatus.Active, asset.Status);
        Assert.Empty(await ctx.BankTransactions.Where(x => x.CompanyId == company && x.JournalEntryId == null).ToListAsync());

        var disposed = await service.DisposeAsync(company, asset.Id, date.AddDays(2), 80m, bank, expense);
        Assert.Equal(AssetStatus.Disposed, disposed.Status);
        Assert.Equal(line, disposed.AcquisitionJournalLineId);
        Assert.Equal(0m, disposed.CurrentNbv);
        Assert.NotNull(disposed.DisposalJournalEntryId);
        var disposal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == disposed.DisposalJournalEntryId);
        Assert.Equal(JournalStatus.Posted, disposal.Status);
        Assert.Equal(JournalSource.Assets, disposal.Source);
        Assert.Equal(asset.AssetNo, disposal.Reference);
        Assert.Equal(disposal.Lines.Sum(x => x.BaseDebit), disposal.Lines.Sum(x => x.BaseCredit));
        Assert.Contains(disposal.Lines, x => x.GlAccountId == bank && x.BaseDebit == 80m);
        Assert.Contains(disposal.Lines, x => x.GlAccountId == cost && x.BaseCredit == 100m);
        Assert.Contains(disposal.Lines, x => x.GlAccountId == expense && x.BaseDebit == 20m);
        var bankMovement = await ctx.BankTransactions.SingleAsync(x =>
            x.CompanyId == company && x.JournalEntryId == disposal.Id);
        Assert.Equal(bankRegister, bankMovement.BankAccountId);
        Assert.Equal(0m, bankMovement.Debit);
        Assert.Equal(80m, bankMovement.Credit);
        Assert.Equal(asset.AssetNo, bankMovement.Reference);
        Assert.False(bankMovement.IsReconciled);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DisposeAsync(company, asset.Id, date.AddDays(3), 80m, bank, expense));
        var after = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(after.Reconciled, string.Join("; ", after.Rows.SelectMany(x => x.Exceptions)));

        // A balanced disposal journal cannot hide an earlier depreciation record that
        // has no posted source journal, even when that record carries no monetary amount.
        var unpostedDepreciation = new DepreciationEntry
        {
            CompanyId = company, FixedAssetId = asset.Id, PeriodDate = date.AddDays(1),
            Amount = 0m, NbvAfter = 100m, JournalEntryId = null
        };
        ctx.DepreciationEntries.Add(unpostedDepreciation);
        await ctx.SaveChangesAsync();
        var missingLifecycleJournal = await service.GetLifecycleReconciliationAsync(company);
        var missingLifecycleRow = Assert.Single(missingLifecycleJournal.Rows);
        Assert.False(missingLifecycleRow.JournalEvidenceComplete);
        Assert.False(missingLifecycleRow.DisposalEvidenceComplete);
        Assert.False(missingLifecycleJournal.Reconciled);

        ctx.DepreciationEntries.Remove(unpostedDepreciation);
        await ctx.SaveChangesAsync();
        var restoredLifecycle = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(restoredLifecycle.Reconciled,
            string.Join("; ", restoredLifecycle.Rows.SelectMany(x => x.Exceptions)));

        // The disposal journal's gross cost must agree with the asset register, not merely
        // balance internally against its accumulated-depreciation and gain/loss lines.
        disposed.AcquisitionCost = 99m;
        await ctx.SaveChangesAsync();
        var mismatchedDisposalCost = await service.GetLifecycleReconciliationAsync(company);
        var mismatchedDisposalRow = Assert.Single(mismatchedDisposalCost.Rows);
        Assert.False(mismatchedDisposalRow.DisposalEvidenceComplete);
        Assert.False(mismatchedDisposalCost.Reconciled);

        disposed.AcquisitionCost = 100m;
        await ctx.SaveChangesAsync();
        var restoredDisposal = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(restoredDisposal.Reconciled,
            string.Join("; ", restoredDisposal.Rows.SelectMany(x => x.Exceptions)));

        // Persisted disposal metadata must remain aligned with both acquisition chronology
        // and the exact posted disposal journal date.
        await ctx.FixedAssets.Where(x => x.Id == asset.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.DisposalDate, date.AddDays(-1)));
        ctx.ChangeTracker.Clear();
        var backdatedDisposal = await service.GetLifecycleReconciliationAsync(company);
        var backdatedRow = backdatedDisposal.Rows.Single(x => x.AssetId == asset.Id);
        Assert.False(backdatedRow.ChronologyValid);
        Assert.False(backdatedRow.DisposalEvidenceComplete);

        await ctx.FixedAssets.Where(x => x.Id == asset.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.DisposalDate, date.AddDays(2)));
        ctx.ChangeTracker.Clear();
        // The database's append-only journal guard rejects direct edits to posted entries.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => ctx.JournalEntries
            .Where(x => x.Id == disposal.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.EntryDate, date.AddDays(3))));
        var protectedJournal = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(protectedJournal.Reconciled, string.Join("; ", protectedJournal.Rows.SelectMany(x => x.Exceptions)));
    }


    [PostgresFact]
    public async Task Zero_proceeds_writeoff_posts_balanced_disposal_without_a_bank_account_line()
    {
        await using var db = await TestDb.CreateAsync();
        var company = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var category = Guid.NewGuid();
        var cost = Guid.NewGuid();
        var accumulated = Guid.NewGuid();
        var expense = Guid.NewGuid();
        var bank = Guid.NewGuid();
        var acquisitionLine = Guid.NewGuid();
        var acquisitionJournal = Guid.NewGuid();
        var period = Guid.NewGuid();
        var date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenant, Name = "Write-off tenant", IsActive = true });
            seed.Companies.Add(new Company { Id = company, TenantId = tenant, Name = "Write-off company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = period, CompanyId = company, Year = 2026, PeriodNo = 12, StartDate = date, EndDate = date.AddDays(30), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cost, CompanyId = company, Code = "1500", Name = "Asset cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulated, CompanyId = company, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expense, CompanyId = company, Code = "6100", Name = "Disposal loss", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bank, CompanyId = company, Code = "1100", Name = "Bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory { Id = category, CompanyId = company, Name = "Equipment", AssetAccountId = cost, AccumulatedDepreciationAccountId = accumulated, DepreciationExpenseAccountId = expense, DefaultUsefulLifeMonths = 60 });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = acquisitionJournal, CompanyId = company, EntryNo = "ACQ-WO-1", EntryDate = date,
                PeriodId = period, Source = JournalSource.Assets, Reference = "FA-WO-1", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { Id = acquisitionLine, GlAccountId = cost, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { Id = Guid.NewGuid(), GlAccountId = bank, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                }
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(company, tenantId: tenant);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var service = new FixedAssetService(ctx, gl);
        var asset = await service.RegisterAssetAsync(company, "FA-WO-1", "Equipment", category, date, 100m,
            DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: acquisitionLine);
        var disposed = await service.DisposeAsync(company, asset.Id, date.AddDays(2), 0m, Guid.Empty, expense);
        Assert.Equal(AssetStatus.Disposed, disposed.Status);
        var journal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == disposed.DisposalJournalEntryId);
        Assert.DoesNotContain(journal.Lines, x => x.GlAccountId == Guid.Empty);
        Assert.DoesNotContain(journal.Lines, x => x.GlAccountId == accumulated);
        Assert.All(journal.Lines, x => Assert.True(x.Debit > 0m || x.Credit > 0m));
        Assert.DoesNotContain(journal.Lines, x => x.GlAccountId == bank && x.Debit > 0m);
        Assert.Equal(journal.Lines.Sum(x => x.Debit), journal.Lines.Sum(x => x.Credit));
        Assert.Equal(100m, journal.Lines.Single(x => x.GlAccountId == expense).Debit);
        Assert.Equal(100m, journal.Lines.Single(x => x.GlAccountId == cost).Credit);
        var reconciliation = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(reconciliation.Reconciled, string.Join("; ", reconciliation.Rows.SelectMany(x => x.Exceptions)));
    }

    [PostgresFact]
    public async Task Lifecycle_reconciliation_rejects_disposal_journal_with_foreign_currency_lines()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var assetTenantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var accumulatedAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var acquisitionJournalId = Guid.NewGuid();
        var acquisitionLineId = Guid.NewGuid();
        var disposalJournalId = Guid.NewGuid();
        var assetNo = "FA-DISPOSAL-FX-001";
        var acquisitionDate = new DateTime(2026, 12, 1);
        var disposalDate = new DateTime(2026, 12, 2);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = assetTenantId, Name = "Asset test tenant", IsActive = true });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = assetTenantId, Name = "Disposal currency evidence",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Asset cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Disposal loss", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bankAccountId, CompanyId = companyId, Code = "1100", Name = "Bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Disposal currency",
                AssetAccountId = assetAccountId, AccumulatedDepreciationAccountId = accumulatedAccountId,
                DepreciationExpenseAccountId = expenseAccountId, DefaultUsefulLifeMonths = 60
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = acquisitionJournalId, CompanyId = companyId, EntryNo = "FA-FX-ACQ",
                    EntryDate = acquisitionDate, PeriodId = periodId, Source = JournalSource.Assets,
                    Reference = assetNo, Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { Id = acquisitionLineId, GlAccountId = assetAccountId, Debit = 100m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m, BaseCredit = 0m },
                        new() { GlAccountId = bankAccountId, Debit = 0m, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 100m }
                    }
                },
                new JournalEntry
                {
                    Id = disposalJournalId, CompanyId = companyId, EntryNo = "FA-FX-DISPOSAL",
                    EntryDate = disposalDate, PeriodId = periodId, Source = JournalSource.Assets,
                    Reference = assetNo, Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = accumulatedAccountId, Debit = 0m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 0m },
                        new() { GlAccountId = assetAccountId, Debit = 0m, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 100m },
                        new() { GlAccountId = bankAccountId, Debit = 80m, Credit = 0m, Currency = "EUR", ExchangeRate = 1m, BaseDebit = 80m, BaseCredit = 0m },
                        new() { GlAccountId = expenseAccountId, Debit = 20m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 20m, BaseCredit = 0m }
                    }
                });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = assetNo, Name = "Disposed asset",
                CategoryId = categoryId, AcquisitionDate = acquisitionDate, AcquisitionCost = 100m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 60,
                ResidualValue = 0m, AccumulatedDepreciation = 0m, CurrentNbv = 0m,
                CumulativeRevaluationSurplus = 0m, Status = AssetStatus.Disposed,
                AcquisitionJournalLineId = acquisitionLineId, DisposalJournalEntryId = disposalJournalId,
                DisposalDate = disposalDate, DisposalProceeds = 80m
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: assetTenantId);
        var audit = new AuditService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new FixedAssetService(context, gl);
        var result = await service.GetLifecycleReconciliationAsync(companyId);

        var row = Assert.Single(result.Rows);
        Assert.False(row.DisposalEvidenceComplete);
        Assert.Contains(row.Exceptions, x => x.Contains("Disposal status, date, proceeds and posted disposal journal lines"));
        Assert.False(result.Reconciled);
    }

    [PostgresFact]
    public async Task Disposal_reconciles_opening_gross_cost_and_accumulated_depreciation_from_the_original_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var assetTenantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var accumulatedAccountId = Guid.NewGuid();
        var surplusAccountId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var lossAccountId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var acquisitionLineId = Guid.NewGuid();
        var acquisitionJournalId = Guid.NewGuid();
        var assetNo = "FA-OPENING-DISPOSAL";
        var acquisitionDate = new DateTime(2024, 1, 1);
        var sourceDate = new DateTime(2026, 12, 1);
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = assetTenantId, Name = "Asset test tenant", IsActive = true });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = assetTenantId, Name = "Opening disposal reconciliation",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = sourceDate, EndDate = sourceDate.AddDays(30), Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Asset cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = surplusAccountId, CompanyId = companyId, Code = "3500", Name = "Revaluation surplus", Type = GlAccountType.Equity, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bankAccountId, CompanyId = companyId, Code = "1100", Name = "Opening bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = lossAccountId, CompanyId = companyId, Code = "6100", Name = "Disposal loss", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Opening plant",
                AssetAccountId = assetAccountId, AccumulatedDepreciationAccountId = accumulatedAccountId,
                DepreciationExpenseAccountId = lossAccountId, RevaluationSurplusEquityAccountId = surplusAccountId,
                DefaultUsefulLifeMonths = 120
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = acquisitionJournalId, CompanyId = companyId, EntryNo = "OPENING-FA-1",
                EntryDate = sourceDate, PeriodId = periodId, Source = JournalSource.Assets,
                Reference = assetNo, Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { Id = acquisitionLineId, GlAccountId = assetAccountId, Debit = 1120m, BaseDebit = 1120m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = accumulatedAccountId, Credit = 200m, BaseCredit = 200m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = surplusAccountId, Credit = 120m, BaseCredit = 120m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = bankAccountId, Credit = 800m, BaseCredit = 800m, Currency = "USD", ExchangeRate = 1m }
                }
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = assetNo, Name = "Opening plant asset",
                CategoryId = categoryId, AcquisitionDate = acquisitionDate, AcquisitionCost = 1000m,
                AccumulatedDepreciation = 200m, CurrentNbv = 920m, CumulativeRevaluationSurplus = 120m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 120,
                ResidualValue = 0m, Status = AssetStatus.Active, AcquisitionJournalLineId = acquisitionLineId
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: assetTenantId);
        var service = new FixedAssetService(ctx,
            new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
        var disposed = await service.DisposeAsync(companyId, assetId, sourceDate.AddDays(1),
            900m, bankAccountId, lossAccountId);
        var disposal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == disposed.DisposalJournalEntryId);
        Assert.Contains(disposal.Lines, x => x.GlAccountId == assetAccountId && x.BaseCredit == 1120m);
        Assert.Contains(disposal.Lines, x => x.GlAccountId == accumulatedAccountId && x.BaseDebit == 200m);
        Assert.Contains(disposal.Lines, x => x.GlAccountId == lossAccountId && x.BaseDebit == 20m);

        var reconciliation = await service.GetLifecycleReconciliationAsync(companyId);
        var row = Assert.Single(reconciliation.Rows);
        Assert.True(row.DisposalEvidenceComplete, string.Join("; ", row.Exceptions));
        Assert.True(reconciliation.Reconciled,
            string.Join("; ", reconciliation.Rows.SelectMany(x => x.Exceptions)
                .Concat(reconciliation.ControlAccounts.Where(x => !x.Reconciled).Select(x => x.Exception ?? x.AccountRole))));
    }

}
