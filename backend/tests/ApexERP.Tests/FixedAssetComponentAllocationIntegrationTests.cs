using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class FixedAssetComponentAllocationIntegrationTests
{
    [PostgresFact]
    public async Task Component_cost_allocation_transfers_gross_cost_and_accumulated_depreciation_with_segregation()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var assetTenantId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var otherComponentId = Guid.NewGuid();
        var parentCategoryId = Guid.NewGuid();
        var componentCategoryId = Guid.NewGuid();
        var parentAssetAccountId = Guid.NewGuid();
        var parentAccumulatedDepreciationAccountId = Guid.NewGuid();
        var componentAssetAccountId = Guid.NewGuid();
        var componentAccumulatedDepreciationAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var revaluationEquityAccountId = Guid.NewGuid();
        var openingPeriodId = Guid.NewGuid();
        var openingBankId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var componentOneId = Guid.NewGuid();
        var componentTwoId = Guid.NewGuid();
        var preparerId = Guid.NewGuid();
        var posterId = Guid.NewGuid();
        var parentAcquisitionLineId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = assetTenantId, Name = "Asset test tenant", IsActive = true });
            seed.Companies.AddRange(
                new Company
                {
                    Id = companyId, TenantId = assetTenantId, Name = "Component allocation acceptance",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                },
                new Company
                {
                    Id = otherCompanyId, TenantId = assetTenantId, Name = "Other component allocation company",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = openingPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2027, PeriodNo = 1,
                StartDate = new DateTime(2027, 1, 1), EndDate = new DateTime(2027, 1, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = parentAssetAccountId, CompanyId = companyId, Code = "1500", Name = "Parent asset cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = parentAccumulatedDepreciationAccountId, CompanyId = companyId, Code = "1590", Name = "Parent accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = componentAssetAccountId, CompanyId = companyId, Code = "1510", Name = "Component asset cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = componentAccumulatedDepreciationAccountId, CompanyId = companyId, Code = "1591", Name = "Component accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = revaluationEquityAccountId, CompanyId = companyId, Code = "3500", Name = "Revaluation surplus", Type = GlAccountType.Equity, Currency = "USD", IsActive = true, IsPostable = true });
            seed.GlAccounts.Add(new GlAccount { Id = openingBankId, CompanyId = companyId, Code = "1100", Name = "Opening bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = Guid.NewGuid(), CompanyId = companyId, EntryNo = "FA-OPENING",
                EntryDate = new DateTime(2026, 12, 1), PeriodId = openingPeriodId,
                Source = JournalSource.Assets, Reference = "FA-PARENT", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { Id = parentAcquisitionLineId, GlAccountId = parentAssetAccountId, Debit = 1120m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 1120m, Narrative = "Opening asset carrying value before depreciation" },
                    new() { Id = Guid.NewGuid(), GlAccountId = parentAccumulatedDepreciationAccountId, Credit = 200m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 200m, Narrative = "Opening accumulated depreciation" },
                    new() { Id = Guid.NewGuid(), GlAccountId = revaluationEquityAccountId, Credit = 120m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 120m, Narrative = "Opening revaluation surplus" },
                    new() { Id = Guid.NewGuid(), GlAccountId = openingBankId, Credit = 800m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 800m, Narrative = "Opening acquisition funding" }
                }
            });
            seed.AssetCategories.AddRange(
                new AssetCategory { Id = parentCategoryId, CompanyId = companyId, Name = "Plant and equipment", AssetAccountId = parentAssetAccountId, AccumulatedDepreciationAccountId = parentAccumulatedDepreciationAccountId, DepreciationExpenseAccountId = expenseAccountId, RevaluationSurplusEquityAccountId = revaluationEquityAccountId, DefaultUsefulLifeMonths = 120 },
                new AssetCategory { Id = componentCategoryId, CompanyId = companyId, Name = "Plant components", AssetAccountId = componentAssetAccountId, AccumulatedDepreciationAccountId = componentAccumulatedDepreciationAccountId, DepreciationExpenseAccountId = expenseAccountId, RevaluationSurplusEquityAccountId = revaluationEquityAccountId, DefaultUsefulLifeMonths = 60 });
            seed.FixedAssets.AddRange(
                new FixedAsset
                {
                    Id = parentId, CompanyId = companyId, AssetNo = "FA-PARENT",
                    Name = "Production line", CategoryId = parentCategoryId,
                    AcquisitionDate = new DateTime(2024, 1, 1), AcquisitionCost = 1000m,
                    AccumulatedDepreciation = 200m, CurrentNbv = 920m,
                    CumulativeRevaluationSurplus = 120m,
                    DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 120,
                    ResidualValue = 100m, Status = AssetStatus.Active,
                    AcquisitionJournalLineId = parentAcquisitionLineId
                },
                new FixedAsset
                {
                    Id = componentOneId, CompanyId = companyId, AssetNo = "FA-COMP-1",
                    Name = "Motor component", CategoryId = componentCategoryId,
                    AcquisitionDate = new DateTime(2024, 1, 1), AcquisitionCost = 0m,
                    CurrentNbv = 0m, DepreciationMethod = DepreciationMethod.StraightLine,
                    UsefulLifeMonths = 60, ParentAssetId = parentId, Status = AssetStatus.Active
                },
                new FixedAsset
                {
                    Id = componentTwoId, CompanyId = companyId, AssetNo = "FA-COMP-2",
                    Name = "Control component", CategoryId = componentCategoryId,
                    AcquisitionDate = new DateTime(2024, 1, 1), AcquisitionCost = 0m,
                    CurrentNbv = 0m, DepreciationMethod = DepreciationMethod.StraightLine,
                    UsefulLifeMonths = 48, ParentAssetId = parentId, Status = AssetStatus.Active
                },
                new FixedAsset
                {
                    Id = otherComponentId, CompanyId = otherCompanyId, AssetNo = "FA-OTHER-COMP",
                    Name = "Foreign-company component", CategoryId = componentCategoryId,
                    AcquisitionDate = new DateTime(2024, 1, 1), AcquisitionCost = 0m,
                    CurrentNbv = 0m, DepreciationMethod = DepreciationMethod.StraightLine,
                    UsefulLifeMonths = 48, Status = AssetStatus.Active
                });
            await seed.SaveChangesAsync();
        }

        Guid batchId;
        await using (var ctx = db.NewContext(companyId, tenantId: assetTenantId))
        {
            var service = new FixedAssetService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var crossCompanyAllocation = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PrepareComponentCostAllocationAsync(companyId, parentId,
                    new DateTime(2026, 12, 15), "Reject foreign-company component",
                    new[] { new AssetComponentAllocationRequest(otherComponentId, 100m) }, preparerId));
            Assert.Contains("active component", crossCompanyAllocation.Message);
            Assert.Equal(0, await ctx.FixedAssetComponentAllocations.CountAsync());
            batchId = await service.PrepareComponentCostAllocationAsync(companyId, parentId,
                new DateTime(2026, 12, 15), "Allocate separately depreciated components",
                new[]
                {
                    new AssetComponentAllocationRequest(componentOneId, 300m),
                    new AssetComponentAllocationRequest(componentTwoId, 200m)
                }, preparerId);

            var prepared = await ctx.FixedAssetComponentAllocations.Where(x => x.BatchId == batchId).ToListAsync();
            Assert.Equal(2, prepared.Count);
            Assert.All(prepared, x => Assert.Equal("Draft", x.Status));
            Assert.Equal(100m, prepared.Sum(x => x.AllocatedAccumulatedDepreciation));
            Assert.Equal(60m, prepared.Sum(x => x.AllocatedRevaluationSurplus));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostComponentCostAllocationAsync(companyId, batchId, preparerId));
            var laterRevaluation = new AssetRevaluation
            {
                CompanyId = companyId, FixedAssetId = parentId,
                RevaluationDate = new DateTime(2026, 12, 20),
                NbvBeforeRevaluation = 920m, FairValue = 1020m, SurplusAmount = 100m
            };
            ctx.AssetRevaluations.Add(laterRevaluation);
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostComponentCostAllocationAsync(companyId, batchId, posterId));
            ctx.AssetRevaluations.Remove(laterRevaluation);
            await ctx.SaveChangesAsync();
            async Task<(bool Success, string? Error)> TryPostAsync(Guid postingUserId)
            {
                await using var postingContext = db.NewContext(companyId, tenantId: assetTenantId);
                var postingService = new FixedAssetService(postingContext,
                    new GlPostingService(postingContext, new AuditService(postingContext), new JournalControlOptions()));
                try
                {
                    await postingService.PostComponentCostAllocationAsync(companyId, batchId, postingUserId);
                    return (true, null);
                }
                catch (InvalidOperationException ex)
                {
                    return (false, ex.Message);
                }
            }

            // Independent contexts contend for the same draft batch. Exactly one may post it.
            var concurrentPosts = await Task.WhenAll(Enumerable.Range(0, 8)
                .Select(_ => TryPostAsync(Guid.NewGuid())));
            Assert.True(concurrentPosts.Count(x => x.Success) == 1,
                "Exactly one component allocation post should succeed. Failures: " +
                string.Join(" || ", concurrentPosts.Where(x => !x.Success).Select(x => x.Error)));
        }

        await using var verify = db.NewContext(companyId, tenantId: assetTenantId);
        var parent = await verify.FixedAssets.SingleAsync(x => x.Id == parentId);
        var componentOne = await verify.FixedAssets.SingleAsync(x => x.Id == componentOneId);
        var componentTwo = await verify.FixedAssets.SingleAsync(x => x.Id == componentTwoId);
        Assert.Equal(500m, parent.AcquisitionCost);
        Assert.Equal(100m, parent.AccumulatedDepreciation);
        Assert.Equal(460m, parent.CurrentNbv);
        Assert.Equal(60m, parent.CumulativeRevaluationSurplus);
        Assert.Equal(300m, componentOne.AcquisitionCost);
        Assert.Equal(60m, componentOne.AccumulatedDepreciation);
        Assert.Equal(276m, componentOne.CurrentNbv);
        Assert.Equal(36m, componentOne.CumulativeRevaluationSurplus);
        Assert.Equal(200m, componentTwo.AcquisitionCost);
        Assert.Equal(40m, componentTwo.AccumulatedDepreciation);
        Assert.Equal(184m, componentTwo.CurrentNbv);
        Assert.Equal(24m, componentTwo.CumulativeRevaluationSurplus);
        var journal = await verify.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Reference == "ASSET-COMPONENT-ALLOC-" + batchId.ToString("N"));
        Assert.Equal(JournalStatus.Posted, journal.Status);
        Assert.Equal(journal.Lines.Sum(x => x.Debit), journal.Lines.Sum(x => x.Credit));
        Assert.Equal(720m, journal.Lines.Sum(x => x.Debit));
        Assert.Equal(2, await verify.FixedAssetComponentAllocations.CountAsync(x => x.BatchId == batchId));

        var notesGl = new GlPostingService(verify, new AuditService(verify), new JournalControlOptions());
        var notesService = new NotesToFinancialStatementsService(
            verify, new ArService(verify, notesGl), new ApService(verify, notesGl));
        var notes = await notesService.GetNotesAsync(
            companyId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));
        var parentPpe = notes.PropertyPlantEquipment.Single(x => x.CategoryName == "Plant and equipment");
        var componentPpe = notes.PropertyPlantEquipment.Single(x => x.CategoryName == "Plant components");
        Assert.Equal(500m, parentPpe.ComponentCostTransfersOut);
        Assert.Equal(500m, componentPpe.ComponentCostTransfersIn);
        Assert.Equal(100m, parentPpe.ComponentAccumulatedDepreciationTransfersOut);
        Assert.Equal(100m, componentPpe.ComponentAccumulatedDepreciationTransfersIn);
        Assert.Equal(60m, parentPpe.ComponentRevaluationSurplusTransfersOut);
        Assert.Equal(60m, componentPpe.ComponentRevaluationSurplusTransfersIn);
        Assert.Equal(0m, parentPpe.CostMovementReconciliationDifference);
        Assert.Equal(0m, componentPpe.CostMovementReconciliationDifference);
        Assert.Equal(0m, parentPpe.AccumulatedDepreciationMovementReconciliationDifference);
        Assert.Equal(0m, componentPpe.AccumulatedDepreciationMovementReconciliationDifference);
        Assert.All(notes.PropertyPlantEquipment, x => Assert.True(x.IsReconciled,
            string.Join(" | ", x.ComponentTransferEvidenceExceptions)));
        Assert.Contains("reconcile", notes.PpeMovementStatus, StringComparison.OrdinalIgnoreCase);

        var impairmentAudit = new AuditService(verify);
        var impairmentGl = new GlPostingService(verify, impairmentAudit, new JournalControlOptions());
        var impairmentGovernance = new GovernanceService(verify, impairmentAudit, new SettingsService(verify));
        var impairmentService = new ImpairmentService(verify, impairmentGl, impairmentGovernance, impairmentAudit);
        var backdatedImpairment = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            impairmentService.AssessAsync(companyId, parentId, new DateTime(2026, 12, 14),
                400m, null, 400m, 10m, "Market decline", "Independent valuation",
                expenseAccountId, Guid.NewGuid()));
        Assert.Contains("latest depreciation, revaluation, impairment, component-allocation or component-disposal event", backdatedImpairment.Message);

        var depreciationService = new FixedAssetService(verify,
            new GlPostingService(verify, new AuditService(verify), new JournalControlOptions()));
        var depreciation = await depreciationService.RunMonthlyDepreciationAsync(companyId,
            new DateTime(2027, 1, 31));
        Assert.Equal(3, depreciation.Count);
        // Component allocation transfers the revaluation-adjusted carrying amount.
        // Depreciation therefore uses each asset's current NBV less residual value,
        // allocated over the remaining life, rather than reverting to gross cost.
        Assert.Equal(3m, depreciation.Single(x => x.FixedAssetId == parentId).Amount);
        Assert.Equal(4.6m, depreciation.Single(x => x.FixedAssetId == componentOneId).Amount);
        Assert.Equal(3.833333m, depreciation.Single(x => x.FixedAssetId == componentTwoId).Amount);
        Assert.Equal(11.43m, Math.Round(depreciation.Sum(x => x.Amount), 2));
        Assert.All(depreciation, x => Assert.NotEqual(Guid.Empty, x.JournalEntryId));

        var impairmentPreparer = Guid.NewGuid();
        var impairmentApprover = Guid.NewGuid();
        var impairmentPoster = Guid.NewGuid();
        var componentCarryingAmount = componentOne.CurrentNbv;
        var componentImpairmentId = Guid.NewGuid();
        verify.ImpairmentAssessments.Add(new ImpairmentAssessment
        {
            Id = componentImpairmentId, CompanyId = companyId, FixedAssetId = componentOneId,
            AssessmentDate = new DateTime(2027, 1, 31), CarryingAmount = componentCarryingAmount,
            FairValueLessCostsToSell = componentCarryingAmount - 50m,
            ValueInUse = componentCarryingAmount - 50m, DiscountRatePct = 10m,
            RecoverableAmount = componentCarryingAmount - 50m, ImpairmentLoss = 50m,
            Indicators = "Component obsolescence", Assumptions = "Independent component valuation",
            Status = "Approved", CreatedBy = impairmentPreparer, ApprovedBy = impairmentApprover,
            ImpairmentLossAccountId = expenseAccountId
        });
        await verify.SaveChangesAsync();
        var componentImpairment = await impairmentService.PostAsync(
            companyId, componentImpairmentId, impairmentPoster);
        Assert.Equal("Posted", componentImpairment.Status);
        Assert.Equal(0m, componentOne.CumulativeRevaluationSurplus);
        Assert.Equal(componentCarryingAmount - 50m, componentOne.CurrentNbv);
        var componentImpairmentReference = $"IMP-{componentImpairmentId.ToString("N").Substring(0, 8)}";
        var componentImpairmentJournal = await verify.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Reference == componentImpairmentReference);
        Assert.Equal(36m, componentImpairmentJournal.Lines
            .Where(x => x.GlAccountId == revaluationEquityAccountId).Sum(x => x.Debit));
        Assert.Equal(14m, componentImpairmentJournal.Lines
            .Where(x => x.GlAccountId == expenseAccountId).Sum(x => x.Debit));
        Assert.Equal(componentImpairmentJournal.Lines.Sum(x => x.Debit),
            componentImpairmentJournal.Lines.Sum(x => x.Credit));

        var lifecycle = await depreciationService.GetLifecycleReconciliationAsync(companyId);
        Assert.True(lifecycle.Reconciled,
            string.Join(" | ", lifecycle.Rows.SelectMany(x => x.Exceptions.Select(e => x.AssetNo + ": " + e))
                .Concat(lifecycle.ControlAccounts.Where(x => !x.Reconciled).Select(x => x.AccountRole + ": " + x.Exception))));

        // A posted impairment must reconcile to its source amounts, not just a journal ID.
        var persistedImpairment = await verify.ImpairmentAssessments.SingleAsync(x => x.Id == componentImpairmentId);
        persistedImpairment.ImpairmentLoss = 51m;
        await verify.SaveChangesAsync();
        var alteredImpairment = await depreciationService.GetLifecycleReconciliationAsync(companyId);
        var alteredImpairmentRow = alteredImpairment.Rows.Single(x => x.AssetId == componentOneId);
        Assert.False(alteredImpairmentRow.JournalEvidenceComplete);
        Assert.Contains(alteredImpairmentRow.Exceptions, x => x.Contains("exact accumulated-impairment"));

        persistedImpairment.ImpairmentLoss = 50m;
        verify.ImpairmentAssessments.Add(new ImpairmentAssessment
        {
            Id = Guid.NewGuid(), CompanyId = companyId, FixedAssetId = componentTwoId,
            AssessmentDate = new DateTime(2027, 2, 1), CarryingAmount = componentTwo.CurrentNbv,
            FairValueLessCostsToSell = componentTwo.CurrentNbv, ValueInUse = componentTwo.CurrentNbv,
            RecoverableAmount = componentTwo.CurrentNbv, ImpairmentLoss = 0m,
            Indicators = "No impairment indicator requiring a write-down",
            Assumptions = "Recoverable amount equals carrying amount", Status = "Posted",
            CreatedBy = impairmentPreparer
        });
        await verify.SaveChangesAsync();
        var zeroLossLifecycle = await depreciationService.GetLifecycleReconciliationAsync(companyId);
        Assert.True(zeroLossLifecycle.Rows.Single(x => x.AssetId == componentTwoId).JournalEvidenceComplete);
        Assert.True(zeroLossLifecycle.Reconciled,
            string.Join(" | ", zeroLossLifecycle.Rows.SelectMany(x => x.Exceptions.Select(e => x.AssetNo + ": " + e))
                .Concat(zeroLossLifecycle.ControlAccounts.Where(x => !x.Reconciled).Select(x => x.AccountRole + ": " + x.Exception))));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            depreciationService.PrepareComponentCostAllocationAsync(companyId, parentId,
                new DateTime(2026, 12, 14), "Backdated component allocation",
                new[] { new AssetComponentAllocationRequest(componentOneId, 10m) }, Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            depreciationService.PrepareComponentCostAllocationAsync(companyId, parentId,
                new DateTime(2026, 12, 31), "Allocation before component depreciation",
                new[] { new AssetComponentAllocationRequest(componentOneId, 10m) }, Guid.NewGuid()));
    }
}
