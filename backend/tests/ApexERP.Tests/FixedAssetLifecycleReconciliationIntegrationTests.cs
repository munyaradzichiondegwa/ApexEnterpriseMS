using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class FixedAssetLifecycleReconciliationIntegrationTests
{
    [Fact]
    public async Task IAS16_straight_line_depreciation_uses_current_carrying_amount_and_remaining_useful_life()
    {
        await using var db = await TestDb.CreateAsync();
        await using var context = db.NewContext(null);
        var service = new FixedAssetService(context,
            new GlPostingService(context, new AuditService(context), new JournalControlOptions()));
        var asset = new FixedAsset
        {
            AssetNo = "IAS16-REMEASURED-001",
            AcquisitionDate = new DateTime(2025, 1, 1),
            AcquisitionCost = 1000m,
            ResidualValue = 100m,
            CurrentNbv = 880m,
            UsefulLifeMonths = 60,
            DepreciationMethod = DepreciationMethod.StraightLine,
            Status = AssetStatus.Active
        };

        // Twelve months have elapsed. A revised carrying amount of 880 must be
        // allocated over the remaining 48 months, not the original cost over 60.
        Assert.Equal(16.25m, service.CalculateMonthlyDepreciation(asset, 12));

        // A carrying-value reduction is also spread over the remaining life.
        asset.CurrentNbv = 700m;
        Assert.Equal(12.5m, service.CalculateMonthlyDepreciation(asset, 12));
        Assert.Equal(10m, service.CalculateMonthlyDepreciation(asset, 0));
    }

    [PostgresFact]
    public async Task Lifecycle_reconciliation_rejects_missing_authenticated_company_context()
    {
        await using var db = await TestDb.CreateAsync();
        await using var context = db.NewContext(null);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var service = new FixedAssetService(context, gl);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.GetLifecycleReconciliationAsync(Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task Lifecycle_reconciliation_rejects_asset_cost_linked_to_unrelated_manual_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var accumulatedAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var acquisitionLineId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var acquisitionDate = new DateTime(2026, 6, 1);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Asset source identity tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Asset source identity company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 6,
                StartDate = new DateTime(2026, 6, 1), EndDate = new DateTime(2026, 6, 30),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Asset cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bankAccountId, CompanyId = companyId, Code = "1000", Name = "Bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Asset source identity",
                DefaultMethod = DepreciationMethod.StraightLine, DefaultUsefulLifeMonths = 60,
                AssetAccountId = assetAccountId, DepreciationExpenseAccountId = expenseAccountId,
                AccumulatedDepreciationAccountId = accumulatedAccountId
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "FA-UNRELATED-001",
                Name = "Asset with unrelated journal", CategoryId = categoryId,
                AcquisitionDate = acquisitionDate, AcquisitionCost = 100m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 60,
                ResidualValue = 0m, AccumulatedDepreciation = 0m, CurrentNbv = 100m,
                CumulativeRevaluationSurplus = 0m, Status = AssetStatus.Active,
                AcquisitionJournalLineId = acquisitionLineId
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = Guid.NewGuid(), CompanyId = companyId, EntryNo = "MANUAL-UNRELATED-ASSET",
                EntryDate = acquisitionDate, PeriodId = periodId, Source = JournalSource.Manual,
                Reference = "FA-UNRELATED-001", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { Id = acquisitionLineId, GlAccountId = assetAccountId, Debit = 100m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m, BaseCredit = 0m, Narrative = "Unrelated manual debit" },
                    new() { Id = Guid.NewGuid(), GlAccountId = bankAccountId, Debit = 0m, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 100m, Narrative = "Unrelated manual credit" }
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new FixedAssetService(context, gl);
        var result = await service.GetLifecycleReconciliationAsync(companyId);

        var row = Assert.Single(result.Rows);
        Assert.False(row.JournalEvidenceComplete);
        Assert.Contains(row.Exceptions, x => x.Contains("Acquisition source is missing, reversed or inconsistent"));
    }

    [PostgresFact]
    public async Task Lifecycle_reconciliation_compares_asset_control_accounts_to_functional_currency_ledger_balances()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var accumulatedAccountId = Guid.NewGuid();
        var surplusAccountId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var acquisitionLineId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var today = DateTime.UtcNow.Date;

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Fixed asset reconciliation tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Fixed asset reconciliation company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId,
                Year = today.Year, PeriodNo = today.Month,
                StartDate = new DateTime(today.Year, today.Month, 1),
                EndDate = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Asset cost control", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation control", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = surplusAccountId, CompanyId = companyId, Code = "3200", Name = "Revaluation surplus control", Type = GlAccountType.Equity, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bankAccountId, CompanyId = companyId, Code = "1000", Name = "Bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Reconciliation assets",
                DefaultMethod = DepreciationMethod.StraightLine, DefaultUsefulLifeMonths = 60,
                AssetAccountId = assetAccountId, DepreciationExpenseAccountId = expenseAccountId,
                AccumulatedDepreciationAccountId = accumulatedAccountId,
                RevaluationSurplusEquityAccountId = surplusAccountId
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "FA-RECON-001",
                Name = "Reconciliation asset", CategoryId = categoryId,
                AcquisitionDate = today.AddDays(-10), AcquisitionCost = 100m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 60,
                ResidualValue = 0m, AccumulatedDepreciation = 0m, CurrentNbv = 100m,
                CumulativeRevaluationSurplus = 0m, Status = AssetStatus.Active,
                AcquisitionJournalLineId = acquisitionLineId
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = Guid.NewGuid(), CompanyId = companyId, EntryNo = "FA-RECON-OPEN",
                EntryDate = today.AddDays(-10), PeriodId = periodId, Source = JournalSource.Assets,
                Reference = "FA-RECON-001", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { Id = acquisitionLineId, GlAccountId = assetAccountId, Debit = 100m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m, BaseCredit = 0m, Narrative = "Asset acquisition" },
                    new() { Id = Guid.NewGuid(), GlAccountId = bankAccountId, Debit = 0m, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 100m, Narrative = "Bank settlement" }
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new FixedAssetService(ctx, gl);

        var reconciled = await service.GetLifecycleReconciliationAsync(companyId);
        Assert.True(reconciled.Reconciled, string.Join("; ", reconciled.ControlAccounts.Where(x => !x.Reconciled).Select(x => x.Exception)));
        Assert.Equal(3, reconciled.ControlAccounts.Count);
        Assert.Equal(100m, reconciled.ControlAccounts.Single(x => x.AccountRole == "Asset cost").SubledgerBalance);
        Assert.Equal(100m, reconciled.ControlAccounts.Single(x => x.AccountRole == "Asset cost").LedgerBalance);

        var depreciationEntries = await service.RunMonthlyDepreciationAsync(companyId, today);
        var depreciationEntry = Assert.Single(depreciationEntries);
        var depreciationJournal = await ctx.JournalEntries.SingleAsync(x =>
            x.Id == depreciationEntry.JournalEntryId);
        var afterDepreciation = await service.GetLifecycleReconciliationAsync(companyId);
        Assert.True(afterDepreciation.Reconciled,
            string.Join("; ", afterDepreciation.Rows.Single().Exceptions));

        // A valid posted depreciation journal must still be rejected if its
        // subledger period predates the asset's IAS 16 available-for-use date.
        var chronologyAsset = await ctx.FixedAssets.SingleAsync(x => x.Id == assetId);
        chronologyAsset.AvailableForUseDate = today.AddDays(1);
        await ctx.SaveChangesAsync();
        var prematureDepreciation = await service.GetLifecycleReconciliationAsync(companyId);
        Assert.False(prematureDepreciation.Rows.Single().ChronologyValid);
        Assert.False(prematureDepreciation.Rows.Single().JournalEvidenceComplete);
        Assert.Contains(prematureDepreciation.Rows.Single().Exceptions,
            x => x.Contains("before the asset was available for use under IAS 16"));
        chronologyAsset.AvailableForUseDate = today.AddDays(-10);
        await ctx.SaveChangesAsync();

        var draftDepreciationReversal = new JournalEntry
        {
            CompanyId = companyId, PeriodId = periodId, EntryNo = "FA-DEP-DRAFT-REV",
            Description = "Unposted depreciation reversal sibling",
            EntryDate = today, Source = JournalSource.Assets,
            Reference = depreciationJournal.Reference, Status = JournalStatus.Draft,
            ReversalOfId = depreciationJournal.Id
        };
        ctx.JournalEntries.Add(draftDepreciationReversal);
        await ctx.SaveChangesAsync();
        var blockedByDraftReversal = await service.GetLifecycleReconciliationAsync(companyId);
        Assert.False(blockedByDraftReversal.Rows.Single().JournalEvidenceComplete);
        ctx.JournalEntries.Remove(draftDepreciationReversal);
        await ctx.SaveChangesAsync();
        var afterDraftReversalRemoval = await service.GetLifecycleReconciliationAsync(companyId);
        Assert.True(afterDraftReversalRemoval.Rows.Single().JournalEvidenceComplete,
            string.Join("; ", afterDraftReversalRemoval.Rows.Single().Exceptions));

        var assetBeforeRevaluation = await ctx.FixedAssets.SingleAsync(x => x.Id == assetId);
        var fairValue = assetBeforeRevaluation.CurrentNbv + 20m;
        await service.RevalueAsync(companyId, assetId, today, fairValue, "Independent valuation");
        var afterValidRevaluation = await service.GetLifecycleReconciliationAsync(companyId);
        Assert.True(afterValidRevaluation.Rows.Single().JournalEvidenceComplete,
            string.Join("; ", afterValidRevaluation.Rows.Single().Exceptions));

        // A linked Draft revaluation journal is not immutable posted accounting
        // evidence and must not be folded into the next reserve/P&L-loss replay.
        var draftHistoricalRevaluationJournalId = Guid.NewGuid();
        var draftHistoricalRevaluation = new AssetRevaluation
        {
            CompanyId = companyId, FixedAssetId = assetId, RevaluationDate = today,
            NbvBeforeRevaluation = fairValue, FairValue = fairValue + 3m,
            SurplusAmount = 3m, JournalEntryId = draftHistoricalRevaluationJournalId
        };
        ctx.JournalEntries.Add(new JournalEntry
        {
            Id = draftHistoricalRevaluationJournalId, CompanyId = companyId,
            EntryNo = "FA-REVAL-DRAFT-HISTORY", EntryDate = today, PeriodId = periodId,
            Source = JournalSource.Assets, Reference = "FA-UNRELATED-001", Status = JournalStatus.Draft,
        });
        ctx.AssetRevaluations.Add(draftHistoricalRevaluation);
        await ctx.SaveChangesAsync();
        var draftHistoryFailure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RevalueAsync(companyId, assetId, today.AddDays(1), fairValue + 10m, "Independent valuation"));
        Assert.Contains("posted, asset-specific, unreversed", draftHistoryFailure.Message);
        ctx.AssetRevaluations.Remove(draftHistoricalRevaluation);
        // Keep the empty draft journal as an unlinked test artifact. Journal-line
        // history is append-only; the test must not delete posted or draft lines.
        await ctx.SaveChangesAsync();

        // A direct reversal sibling must also prevent the historical reserve replay
        // from treating the original posted journal as still active.
        var validRevaluationJournalId = await ctx.AssetRevaluations
            .Where(x => x.CompanyId == companyId && x.FixedAssetId == assetId &&
                x.JournalEntryId.HasValue)
            .Select(x => x.JournalEntryId!.Value).FirstAsync();
        var revaluationReversalId = Guid.NewGuid();
        ctx.JournalEntries.Add(new JournalEntry
        {
            Id = revaluationReversalId, CompanyId = companyId, EntryNo = "FA-REVAL-HISTORY-REV",
            EntryDate = today.AddDays(1), PeriodId = periodId, Source = JournalSource.Assets,
            Reference = "FA-UNRELATED-001", Status = JournalStatus.Posted, ReversalOfId = validRevaluationJournalId
        });
        await ctx.SaveChangesAsync();
        var reversedHistoryFailure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RevalueAsync(companyId, assetId, today.AddDays(2), fairValue + 10m, "Independent valuation"));
        Assert.Contains("direct reversal", reversedHistoryFailure.Message);
        // Posted reversal evidence is immutable; retain this empty fixture journal.


        var forgedRevaluationJournalId = Guid.NewGuid();
        ctx.JournalEntries.Add(new JournalEntry
        {
            Id = forgedRevaluationJournalId, CompanyId = companyId, EntryNo = "FA-REVAL-FORGED",
            EntryDate = today, PeriodId = periodId, Source = JournalSource.Assets,
            Reference = "WRONG-ASSET-REFERENCE", Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new() { Id = Guid.NewGuid(), GlAccountId = assetAccountId, Debit = 5m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 5m, BaseCredit = 0m, CostCentreId = null },
                new() { Id = Guid.NewGuid(), GlAccountId = surplusAccountId, Debit = 0m, Credit = 5m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 5m, CostCentreId = null }
            }
        });
        ctx.AssetRevaluations.Add(new AssetRevaluation
        {
            CompanyId = companyId, FixedAssetId = assetId, RevaluationDate = today,
            NbvBeforeRevaluation = fairValue, FairValue = fairValue + 5m,
            SurplusAmount = 5m, JournalEntryId = forgedRevaluationJournalId
        });
        await ctx.SaveChangesAsync();
        var forgedRevaluation = await service.GetLifecycleReconciliationAsync(companyId);
        Assert.False(forgedRevaluation.Rows.Single().JournalEvidenceComplete);
        Assert.Contains(forgedRevaluation.Rows.Single().Exceptions, x =>
            x.Contains("Revaluation does not reconcile to its exact asset-cost movement"));

        // Seed a malformed posted depreciation journal at creation time. Posted ledger
        // rows are immutable, so a valid test must not mutate the generated journal after posting.
        var malformedJournalId = Guid.NewGuid();
        var assetForMalformedJournal = await ctx.FixedAssets.SingleAsync(x => x.Id == assetId);
        var malformedAmount = 1m;
        assetForMalformedJournal.AccumulatedDepreciation += malformedAmount;
        assetForMalformedJournal.CurrentNbv -= malformedAmount;
        ctx.JournalEntries.Add(new JournalEntry
        {
            Id = malformedJournalId, CompanyId = companyId, EntryNo = "FA-DEP-MALFORMED",
            EntryDate = today, PeriodId = periodId, Source = JournalSource.Assets,
            Reference = $"DEPR-{today:yyyyMM}-{categoryId.ToString()[..8]}",
            Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new() { Id = Guid.NewGuid(), GlAccountId = expenseAccountId, Debit = malformedAmount, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = malformedAmount, BaseCredit = 0m, Narrative = "Expected depreciation expense" },
                new() { Id = Guid.NewGuid(), GlAccountId = accumulatedAccountId, Debit = 0m, Credit = malformedAmount, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = malformedAmount, Narrative = "Expected accumulated depreciation" },
                new() { Id = Guid.NewGuid(), GlAccountId = expenseAccountId, Debit = 1m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 1m, BaseCredit = 0m, Narrative = "Unexpected depreciation expense" },
                new() { Id = Guid.NewGuid(), GlAccountId = bankAccountId, Debit = 0m, Credit = 1m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 1m, Narrative = "Offsetting unsupported entry" }
            }
        });
        ctx.DepreciationEntries.Add(new DepreciationEntry
        {
            CompanyId = companyId, FixedAssetId = assetId, PeriodDate = today,
            Amount = malformedAmount, NbvAfter = assetForMalformedJournal.CurrentNbv,
            JournalEntryId = malformedJournalId
        });
        await ctx.SaveChangesAsync();
        var alteredDepreciation = await service.GetLifecycleReconciliationAsync(companyId);
        var alteredDepreciationRow = alteredDepreciation.Rows.Single(x => x.AssetId == assetId);
        Assert.False(alteredDepreciationRow.JournalEvidenceComplete);
        Assert.Contains(alteredDepreciationRow.Exceptions, x =>
            x.Contains("exact expense and accumulated-depreciation lines by cost centre"));

        // A balanced control account is not sufficient if the asset register has no
        // direct acquisition-line link (or posted component-allocation source).
        var registeredAsset = await ctx.FixedAssets.SingleAsync(x => x.Id == assetId);
        registeredAsset.AcquisitionJournalLineId = null;
        await ctx.SaveChangesAsync();
        var missingAcquisition = await service.GetLifecycleReconciliationAsync(companyId);
        var missingSourceRow = missingAcquisition.Rows.Single(x => x.AssetId == assetId);
        Assert.False(missingSourceRow.JournalEvidenceComplete);
        Assert.Contains(missingSourceRow.Exceptions, x => x.Contains("Acquisition source journal line is not linked"));
        registeredAsset.AcquisitionJournalLineId = acquisitionLineId;
        await ctx.SaveChangesAsync();

        ctx.JournalEntries.Add(new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, EntryNo = "FA-RECON-UNMATCHED",
            EntryDate = today, PeriodId = periodId, Source = JournalSource.Manual,
            Reference = "UNSUPPORTED-ASSET-ADJUSTMENT", Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new() { Id = Guid.NewGuid(), GlAccountId = assetAccountId, Debit = 5m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 5m, BaseCredit = 0m },
                new() { Id = Guid.NewGuid(), GlAccountId = bankAccountId, Debit = 0m, Credit = 5m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 5m }
            }
        });
        await ctx.SaveChangesAsync();

        var unreconciled = await service.GetLifecycleReconciliationAsync(companyId);
        Assert.False(unreconciled.Reconciled);
        var assetControl = unreconciled.ControlAccounts.Single(x => x.AccountRole == "Asset cost");
        // Ledger includes acquisition 100, valid revaluation 20, unsupported revaluation 5
        // and unrelated manual adjustment 5. The subledger remains at 100.
        // Ledger includes acquisition 100, valid revaluation 20, unsupported revaluation 5
        // and unrelated manual adjustment 5. The register's carrying amount remains 120.
        Assert.Equal(130m, assetControl.LedgerBalance);
        Assert.Equal(120m, assetControl.SubledgerBalance);
        Assert.Equal(10m, assetControl.Difference);
        Assert.False(assetControl.Reconciled);

        // A journal may still have Posted status after a separate reversal is posted.
        // Its subledger evidence must not be treated as an unreversed depreciation charge.
        var depreciationJournalId = Guid.NewGuid();
        ctx.JournalEntries.AddRange(
            new JournalEntry
            {
                Id = depreciationJournalId, CompanyId = companyId, EntryNo = "FA-DEP-EVIDENCE",
                EntryDate = today, PeriodId = periodId, Source = JournalSource.Assets,
                Reference = "FA-DEP-EVIDENCE", Status = JournalStatus.Posted
            },
            new JournalEntry
            {
                Id = Guid.NewGuid(), CompanyId = companyId, EntryNo = "FA-DEP-REVERSAL",
                EntryDate = today, PeriodId = periodId, Source = JournalSource.Assets,
                Reference = "FA-DEP-REVERSAL", Status = JournalStatus.Posted,
                ReversalOfId = depreciationJournalId
            });
        ctx.DepreciationEntries.Add(new DepreciationEntry
        {
            CompanyId = companyId, FixedAssetId = assetId, PeriodDate = today,
            Amount = 1m, NbvAfter = 99m, JournalEntryId = depreciationJournalId
        });
        await ctx.SaveChangesAsync();
        var reversed = await service.GetLifecycleReconciliationAsync(companyId);
        var row = reversed.Rows.Single(x => x.AssetId == assetId);
        Assert.False(row.JournalEvidenceComplete);
        Assert.Contains(row.Exceptions, x => x.Contains("Depreciation entry"));

    }
}
