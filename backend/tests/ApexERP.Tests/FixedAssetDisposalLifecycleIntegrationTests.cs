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
        var category = Guid.NewGuid();
        var cost = Guid.NewGuid();
        var accumulated = Guid.NewGuid();
        var expense = Guid.NewGuid();
        var bank = Guid.NewGuid();
        var line = Guid.NewGuid();
        var journal = Guid.NewGuid();
        var period = Guid.NewGuid();
        var date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company { Id = company, Name = "Acquisition source", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = period, CompanyId = company, Year = 2026, PeriodNo = 12, StartDate = date, EndDate = date.AddDays(30), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cost, CompanyId = company, Code = "1500", Name = "Cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulated, CompanyId = company, Code = "1590", Name = "Accumulated", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expense, CompanyId = company, Code = "6100", Name = "Expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bank, CompanyId = company, Code = "1100", Name = "Bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory { Id = category, CompanyId = company, Name = "Plant", AssetAccountId = cost, AccumulatedDepreciationAccountId = accumulated, DepreciationExpenseAccountId = expense, DefaultUsefulLifeMonths = 60 });
            seed.JournalEntries.Add(new JournalEntry { Id = journal, CompanyId = company, EntryNo = "ACQ-1", EntryDate = date, PeriodId = period, Source = JournalSource.Assets, Reference = "ACQ-1", Status = JournalStatus.Posted,
                Lines = new List<JournalLine> {
                    new() { Id = line, GlAccountId = cost, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { Id = Guid.NewGuid(), GlAccountId = bank, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                } });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(company);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var service = new FixedAssetService(ctx, gl);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAssetAsync(company, "BAD", "Bad", category, date, 99m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: line));
        var asset = await service.RegisterAssetAsync(company, "FA-1", "Plant", category, date, 100m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: line);
        Assert.Equal(line, asset.AcquisitionJournalLineId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAssetAsync(company, "FA-2", "Duplicate", category, date, 100m, DepreciationMethod.StraightLine, 60, 0m, null, acquisitionJournalLineId: line));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gl.ReverseAsync(company, journal, date, "Attempt reversal"));
        var result = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(result.Reconciled, string.Join("; ", result.Rows.SelectMany(x => x.Exceptions)));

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
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DisposeAsync(company, asset.Id, date.AddDays(3), 80m, bank, expense));
        var after = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(after.Reconciled, string.Join("; ", after.Rows.SelectMany(x => x.Exceptions)));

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
        disposed.DisposalDate = date.AddDays(-1);
        await ctx.SaveChangesAsync();
        var backdatedDisposal = await service.GetLifecycleReconciliationAsync(company);
        var backdatedRow = backdatedDisposal.Rows.Single(x => x.AssetId == asset.Id);
        Assert.False(backdatedRow.ChronologyValid);
        Assert.False(backdatedRow.DisposalEvidenceComplete);

        disposed.DisposalDate = date.AddDays(2);
        await ctx.SaveChangesAsync();
        // The database's append-only journal guard rejects direct edits to posted entries.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => ctx.JournalEntries
            .Where(x => x.Id == disposal.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.EntryDate, date.AddDays(3))));
        var protectedJournal = await service.GetLifecycleReconciliationAsync(company);
        Assert.True(protectedJournal.Reconciled, string.Join("; ", protectedJournal.Rows.SelectMany(x => x.Exceptions)));
    }

}
