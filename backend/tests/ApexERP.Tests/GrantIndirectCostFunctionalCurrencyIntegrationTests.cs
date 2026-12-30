using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class GrantIndirectCostFunctionalCurrencyIntegrationTests
{
    [PostgresFact]
    public async Task Indirect_cost_recovery_uses_functional_currency_for_base_currency_costs()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var incomeId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var sourceJournalId = Guid.NewGuid();
        var recoveryDate = new DateTime(2026, 11, 30);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Grant functional-currency tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Grant functional-currency company",
                FunctionalCurrency = "ZWG", BaseCurrency = "ZWG", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-FX",
                Name = "Grant donor", Currency = "ZWG", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = expenseId, CompanyId = companyId, Code = "6100",
                    Name = "Indirect cost expense", Type = GlAccountType.Expense, IsActive = true
                },
                new GlAccount
                {
                    Id = incomeId, CompanyId = companyId, Code = "4100",
                    Name = "Overhead recovery income", Type = GlAccountType.Income, IsActive = true
                });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 11,
                    StartDate = new DateTime(2026, 11, 1), EndDate = recoveryDate,
                    Status = PeriodStatus.Open
                },
                new AccountingPeriod
                {
                    CompanyId = companyId, Year = 2026, PeriodNo = 12,
                    StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                    Status = PeriodStatus.Open
                });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyId, GrantNo = "GRANT-ZWG-001",
                Title = "Functional currency grant", DonorCustomerId = donorId,
                AwardAmount = 1000m, Currency = "USD",
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                IndirectCostRatePct = 10m, RestrictionsJson = "{}", EnforceRestriction = true,
                Status = GrantStatus.Active
            });
            seed.GrantBudgetLines.AddRange(
                new GrantBudgetLine { GrantId = grantId, GlAccountId = expenseId, PeriodYear = 2026, PeriodMonth = 11, BudgetAmount = 50m },
                new GrantBudgetLine { GrantId = grantId, GlAccountId = expenseId, PeriodYear = 2026, PeriodMonth = 12, BudgetAmount = 200m });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = sourceJournalId, CompanyId = companyId, EntryNo = "GRANT-DIRECT-COST-001",
                Description = "Direct grant costs", EntryDate = new DateTime(2026, 11, 15),
                PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
            });
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = sourceJournalId, GlAccountId = expenseId, GrantId = grantId,
                    Debit = 100m, Credit = 0m, Currency = "ZWG", ExchangeRate = 1m,
                    BaseDebit = 100m, BaseCredit = 0m
                },
                new JournalLine
                {
                    JournalEntryId = sourceJournalId, GlAccountId = incomeId, GrantId = grantId,
                    Debit = 0m, Credit = 100m, Currency = "ZWG", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 100m
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var grants = new GrantService(context, gl, new TaxComplianceService(context));

        var recovery = await grants.CalculateAndPostIndirectCostRecoveryAsync(
            companyId, grantId, recoveryDate, expenseId, incomeId);

        var postedLines = await context.JournalLines
            .Where(x => x.JournalEntryId == recovery.Id)
            .ToListAsync();
        Assert.Equal(2, postedLines.Count);
        Assert.All(postedLines, line =>
        {
            Assert.Equal("ZWG", line.Currency);
            Assert.Equal(1m, line.ExchangeRate);
        });
        Assert.Equal(10m, postedLines.Sum(x => x.BaseDebit));
        Assert.Equal(10m, postedLines.Sum(x => x.BaseCredit));
        Assert.All(postedLines, line => Assert.Equal(grantId, line.GrantId));
        Assert.Equal($"GRANT-RECOVERY-{grantId:N}-202611", recovery.Reference);
        Assert.Equal(JournalSource.Manual, recovery.Source);
        Assert.Equal(JournalStatus.Posted, recovery.Status);

        var donorReport = await grants.GenerateDonorReportAsync(
            companyId, grantId, new DateTime(2026, 11, 1), recoveryDate);
        Assert.Equal(50m, donorReport.TotalBudget);
        Assert.Equal(110m, donorReport.TotalActual);
        Assert.Equal(10m, donorReport.IndirectCostRecovered);
        Assert.Null(donorReport.FxVariance);
        Assert.Contains("Not calculated", donorReport.FxVarianceStatus, StringComparison.Ordinal);
        Assert.Equal(new DateTime(2026, 11, 1), donorReport.PeriodStart);
        Assert.Equal(recoveryDate, donorReport.PeriodEnd);

        var retry = await grants.CalculateAndPostIndirectCostRecoveryAsync(
            companyId, grantId, recoveryDate, expenseId, incomeId);
        Assert.Equal(recovery.Id, retry.Id);
        Assert.Single(await context.JournalEntries.Where(x =>
            x.CompanyId == companyId && x.Reference == recovery.Reference).ToListAsync());

        await gl.ReverseAsync(companyId, recovery.Id, new DateTime(2026, 12, 5),
            "Reverse the grant recovery in the following reporting period");
        var reversalPeriodReport = await grants.GenerateDonorReportAsync(
            companyId, grantId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));
        Assert.Equal(200m, reversalPeriodReport.TotalBudget);
        Assert.Equal(-10m, reversalPeriodReport.TotalActual);
        Assert.Equal(-10m, reversalPeriodReport.IndirectCostRecovered);

        // Donor reporting must not trust a reference prefix on a malformed journal.
        var decemberPeriodId = await context.AccountingPeriods
            .Where(x => x.CompanyId == companyId && x.Year == 2026 && x.PeriodNo == 12)
            .Select(x => x.Id).SingleAsync();
        context.JournalEntries.Add(new JournalEntry
        {
            CompanyId = companyId, EntryNo = "GRANT-RECOVERY-FORGED",
            Description = "Malformed recovery report evidence",
            EntryDate = new DateTime(2026, 12, 10), PeriodId = decemberPeriodId,
            Source = JournalSource.Manual, Status = JournalStatus.Posted,
            Reference = $"GRANT-RECOVERY-{grantId:N}-202612",
            Lines = new List<JournalLine>
            {
                new() { Id = Guid.NewGuid(), GlAccountId = incomeId, GrantId = grantId,
                    Debit = 0m, Credit = 99m, Currency = "ZWG", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 99m }
            }
        });
        await context.SaveChangesAsync();
        var malformedReport = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            grants.GenerateDonorReportAsync(companyId, grantId,
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 31)));
        Assert.Contains("grant tag or reversal link",
            malformedReport.Message, StringComparison.OrdinalIgnoreCase);

        // A matching reference is not sufficient for idempotency: reject an otherwise
        // balanced prior journal whose source lines use a non-functional currency.
        var malformedGrantId = Guid.NewGuid();
        var malformedJournalId = Guid.NewGuid();
        var malformedReference = $"GRANT-RECOVERY-{malformedGrantId:N}-202611";
        context.Grants.Add(new Grant
        {
            Id = malformedGrantId, CompanyId = companyId, GrantNo = "GRANT-ZWG-002",
            Title = "Malformed recovery evidence", DonorCustomerId = donorId,
            AwardAmount = 1000m, Currency = "USD",
            StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
            IndirectCostRatePct = 10m, RestrictionsJson = "{}", EnforceRestriction = true,
            Status = GrantStatus.Active
        });
        context.JournalEntries.Add(new JournalEntry
        {
            Id = malformedJournalId, CompanyId = companyId, EntryNo = "GRANT-RECOVERY-MALFORMED",
            Description = "Malformed grant recovery", EntryDate = recoveryDate, PeriodId = periodId,
            Source = JournalSource.Manual, Reference = malformedReference, Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new() { Id = Guid.NewGuid(), GlAccountId = expenseId, GrantId = malformedGrantId,
                    Debit = 10m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 10m, BaseCredit = 0m },
                new() { Id = Guid.NewGuid(), GlAccountId = incomeId, GrantId = malformedGrantId,
                    Debit = 0m, Credit = 10m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 10m }
            }
        });
        await context.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            grants.CalculateAndPostIndirectCostRecoveryAsync(
                companyId, malformedGrantId, recoveryDate, expenseId, incomeId));
    }

    [PostgresFact]
    public async Task Grant_closeout_cannot_be_initiated_for_a_nonexistent_or_foreign_company_grant()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Grant closeout tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Grant closeout company",
                FunctionalCurrency = "USD", BaseCurrency = "USD", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var grants = new GrantService(context, null!, new TaxComplianceService(context));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            grants.InitiateCloseoutAsync(companyId, Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task Grant_operations_reject_a_grant_owned_by_another_tenant()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantAId = Guid.NewGuid();
        var tenantBId = Guid.NewGuid();
        var companyAId = Guid.NewGuid();
        var companyBId = Guid.NewGuid();
        var donorBId = Guid.NewGuid();
        var foreignGrantId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantAId, Name = "Grant tenant A", IsActive = true },
                new CustomerOrganisation { Id = tenantBId, Name = "Grant tenant B", IsActive = true });
            seed.Companies.AddRange(
                new Company { Id = companyAId, TenantId = tenantAId, Name = "Grant company A", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true },
                new Company { Id = companyBId, TenantId = tenantBId, Name = "Grant company B", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            seed.Customers.Add(new Customer
            {
                Id = donorBId, CompanyId = companyBId, Code = "FOREIGN-DONOR",
                Name = "Foreign donor", Currency = "USD", IsActive = true
            });
            seed.Grants.Add(new Grant
            {
                Id = foreignGrantId, CompanyId = companyBId, GrantNo = "FOREIGN-GRANT-001",
                Title = "Foreign tenant grant", DonorCustomerId = donorBId, AwardAmount = 1000m,
                Currency = "USD", StartDate = new DateTime(2026, 1, 1),
                EndDate = new DateTime(2026, 12, 31), IndirectCostRatePct = 10m,
                RestrictionsJson = "{}", EnforceRestriction = true, Status = GrantStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyAId, tenantId: tenantAId);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var grants = new GrantService(context, gl, new TaxComplianceService(context));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            grants.CalculateAndPostIndirectCostRecoveryAsync(companyAId, foreignGrantId,
                new DateTime(2026, 11, 30), Guid.NewGuid(), Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            grants.CreateSubAwardAsync(companyAId, foreignGrantId, "Foreign sub-awardee",
                null, 100m, "USD", new DateTime(2026, 1, 1),
                new DateTime(2026, 12, 31), "Quarterly reporting"));
        Assert.Empty(await context.JournalEntries.ToListAsync());
        Assert.Empty(await context.SubAwards.ToListAsync());
    }
    [PostgresFact]
    public async Task Grant_reconciliation_accepts_balanced_posted_grant_source_journals()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantReconciliationAsync(db, reverseOriginal: false);

        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var service = new ReconciliationService(ctx, null!, null!, null!, new AuditService(ctx));
        var run = await service.RunAsync(scenario.CompanyId, "Grant",
            new DateTime(2026, 12, 31), Guid.NewGuid());

        Assert.Equal("Reconciled", run.Status);
    }

    [PostgresFact]
    public async Task Grant_reconciliation_accepts_an_exact_original_and_reversal_journal_pair()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantReconciliationAsync(db, reverseOriginal: true, addReversal: true);

        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var service = new ReconciliationService(ctx, null!, null!, null!, new AuditService(ctx));
        var run = await service.RunAsync(scenario.CompanyId, "Grant",
            new DateTime(2026, 12, 31), Guid.NewGuid());

        Assert.True(run.Status == "Reconciled", run.Explanation);
    }

    [PostgresFact]
    public async Task Grant_reconciliation_accepts_exact_indirect_cost_recovery_reversal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantReconciliationAsync(db, reverseOriginal: true, addReversal: true, recovery: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var run = await new ReconciliationService(context, null!, null!, null!, new AuditService(context)).RunAsync(scenario.CompanyId, "Grant",
            new DateTime(2026, 12, 31), Guid.NewGuid());
        Assert.True(run.Status == "Reconciled", run.Explanation);
    }

    [PostgresFact]
    public async Task Grant_reconciliation_rejects_duplicate_posted_reversals()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantReconciliationAsync(db, reverseOriginal: true,
            addReversal: true, duplicateReversal: true);

        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var service = new ReconciliationService(ctx, null!, null!, null!, new AuditService(ctx));
        var run = await service.RunAsync(scenario.CompanyId, "Grant",
            new DateTime(2026, 12, 31), Guid.NewGuid());

        Assert.Equal("Unreconciled", run.Status);
        Assert.Contains("exact reversal", run.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Grant_reconciliation_rejects_a_reversed_source_journal_without_its_exact_reversal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantReconciliationAsync(db, reverseOriginal: true);

        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var service = new ReconciliationService(ctx, null!, null!, null!, new AuditService(ctx));
        var run = await service.RunAsync(scenario.CompanyId, "Grant",
            new DateTime(2026, 12, 31), Guid.NewGuid());

        Assert.Equal("Unreconciled", run.Status);
        Assert.Contains("grant receipt, expenditure, recovery or reversal source journals",
            run.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Sub_award_commitments_must_use_the_grant_award_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedSubAwardScenarioAsync(db, 100m);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var service = new GrantService(context, null!, new TaxComplianceService(context));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateSubAwardAsync(scenario.CompanyId, scenario.GrantId,
                "Foreign-currency sub-award", null, 50m, "ZWG",
                new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "Quarterly reports"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateSubAwardAsync(scenario.CompanyId, scenario.GrantId,
                "Out-of-period sub-award", null, 50m, "USD",
                new DateTime(2025, 12, 31), new DateTime(2026, 12, 31), "Quarterly reports"));

        var accepted = await service.CreateSubAwardAsync(scenario.CompanyId, scenario.GrantId,
            "USD sub-award", null, 80m, " usd ",
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "Quarterly reports");
        Assert.Equal("USD", accepted.Currency);
        Assert.Equal(80m, accepted.Amount);
    }

    [PostgresFact]
    public async Task Concurrent_sub_award_disbursements_cannot_exceed_the_award_commitment()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedSubAwardScenarioAsync(db, 100m);
        Guid subAwardId;
        await using (var seedContext = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var service = new GrantService(seedContext, null!, new TaxComplianceService(seedContext));
            var subAward = await service.CreateSubAwardAsync(scenario.CompanyId, scenario.GrantId,
                "Concurrent sub-award", null, 100m, "USD",
                new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "Quarterly reports");
            subAwardId = subAward.Id;
        }

        await using (var invalidDateContext = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var invalidDateService = new GrantService(invalidDateContext, null!, new TaxComplianceService(invalidDateContext));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                invalidDateService.RecordDisbursementAsync(scenario.CompanyId, subAwardId,
                    10m, new DateTime(2025, 12, 31), null));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                invalidDateService.RecordDisbursementAsync(scenario.CompanyId, subAwardId,
                    10m, new DateTime(2026, 12, 20), Guid.NewGuid()));
        }

        async Task<(bool Success, string? Error)> TryDisburseAsync()
        {
            await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
            var service = new GrantService(context, null!, new TaxComplianceService(context));
            try
            {
                await service.RecordDisbursementAsync(scenario.CompanyId, subAwardId,
                    60m, new DateTime(2026, 12, 20), null);
                return (true, null);
            }
            catch (InvalidOperationException ex)
            {
                return (false, ex.Message);
            }
        }

        var results = await Task.WhenAll(TryDisburseAsync(), TryDisburseAsync());
        Assert.Single(results.Where(x => x.Success));
        Assert.Single(results.Where(x => !x.Success));
        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var saved = await verify.SubAwards.SingleAsync(x => x.Id == subAwardId);
        Assert.Equal(60m, saved.TotalDisbursed);
        Assert.Equal(60m, await verify.SubAwardDisbursements
            .Where(x => x.SubAwardId == subAwardId).SumAsync(x => x.Amount));
    }

    [PostgresFact]
    public async Task Concurrent_grant_creation_cannot_duplicate_a_company_grant_number()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedSubAwardScenarioAsync(db, 100m);
        Guid donorId;
        await using (var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
            donorId = await context.Grants.Where(x => x.Id == scenario.GrantId)
                .Select(x => x.DonorCustomerId).SingleAsync();

        async Task<(bool Success, string? Error)> TryCreateAsync()
        {
            await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
            var service = new GrantService(context, null!, new TaxComplianceService(context));
            try
            {
                await service.CreateGrantAsync(scenario.CompanyId, "GRANT-CONCURRENT-001",
                    "Concurrent grant creation", donorId, 50m, "USD",
                    new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), 0m,
                    "{}", true);
                return (true, null);
            }
            catch (InvalidOperationException ex)
            {
                return (false, ex.Message);
            }
        }

        var results = await Task.WhenAll(TryCreateAsync(), TryCreateAsync());
        Assert.Single(results.Where(x => x.Success));
        Assert.Single(results.Where(x => !x.Success));
        Assert.Contains("grant number already exists", results.Single(x => !x.Success).Error!,
            StringComparison.OrdinalIgnoreCase);

        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        Assert.Equal(1, await verify.Grants.CountAsync(x =>
            x.CompanyId == scenario.CompanyId && x.GrantNo == "GRANT-CONCURRENT-001"));
    }

    [PostgresFact]
    public async Task Concurrent_sub_award_creation_cannot_commit_more_than_the_grant_award()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedSubAwardScenarioAsync(db, 100m);

        async Task<(bool Success, string? Error)> TryCreateAsync(string name)
        {
            await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
            var service = new GrantService(context, null!, new TaxComplianceService(context));
            try
            {
                await service.CreateSubAwardAsync(scenario.CompanyId, scenario.GrantId,
                    name, null, 60m, "USD",
                    new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "Quarterly reports");
                return (true, null);
            }
            catch (InvalidOperationException ex)
            {
                return (false, ex.Message);
            }
        }

        var results = await Task.WhenAll(
            TryCreateAsync("Concurrent sub-award A"),
            TryCreateAsync("Concurrent sub-award B"));

        Assert.Single(results.Where(x => x.Success));
        Assert.Single(results.Where(x => !x.Success));
        Assert.Contains("exceed the grant award amount", results.Single(x => !x.Success).Error!,
            StringComparison.OrdinalIgnoreCase);

        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var savedAwards = await verify.SubAwards.Where(x =>
            x.CompanyId == scenario.CompanyId && x.GrantId == scenario.GrantId &&
            x.Status == SubAwardStatus.Active).ToListAsync();
        Assert.Single(savedAwards);
        Assert.Equal(60m, savedAwards.Sum(x => x.Amount));
    }

    [PostgresFact]
    public async Task Concurrent_grant_closeout_initiation_returns_one_persisted_checklist()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedSubAwardScenarioAsync(db, 100m);

        async Task<Guid> InitiateAsync()
        {
            await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
            var service = new GrantService(context, null!, new TaxComplianceService(context));
            return (await service.InitiateCloseoutAsync(scenario.CompanyId, scenario.GrantId)).Id;
        }

        var checklistIds = await Task.WhenAll(InitiateAsync(), InitiateAsync());
        Assert.Equal(checklistIds[0], checklistIds[1]);

        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        Assert.Equal(1, await verify.GrantCloseoutChecklists.CountAsync(x =>
            x.CompanyId == scenario.CompanyId && x.GrantId == scenario.GrantId));
    }

    public async Task Grant_closeout_requires_closed_sub_awards_and_reconciled_disbursement_totals()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedSubAwardScenarioAsync(db, 100m);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var service = new GrantService(context, null!, new TaxComplianceService(context));
        var subAward = await service.CreateSubAwardAsync(scenario.CompanyId, scenario.GrantId,
            "Closeout sub-award", null, 100m, "USD",
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "Final narrative report");
        var checklist = await service.InitiateCloseoutAsync(scenario.CompanyId, scenario.GrantId);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateCloseoutChecklistAsync(scenario.CompanyId, checklist.Id,
                allExpendituresPosted: false, subAwardsClosed: true,
                indirectCostCalculated: false, finalReportGenerated: false,
                surplusAmount: null, surplusDisposition: null, acknowledgedBy: Guid.NewGuid()));

        subAward.Status = SubAwardStatus.Closed;
        subAward.TotalDisbursed = 10m;
        await context.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateCloseoutChecklistAsync(scenario.CompanyId, checklist.Id,
                allExpendituresPosted: false, subAwardsClosed: true,
                indirectCostCalculated: false, finalReportGenerated: false,
                surplusAmount: null, surplusDisposition: null, acknowledgedBy: Guid.NewGuid()));

        subAward.TotalDisbursed = 1m;
        var unsupportedPaymentLink = new SubAwardDisbursement
        {
            SubAwardId = subAward.Id, Amount = 1m,
            DisbursementDate = new DateTime(2026, 6, 30), ApPaymentId = Guid.NewGuid()
        };
        context.SubAwardDisbursements.Add(unsupportedPaymentLink);
        await context.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateCloseoutChecklistAsync(scenario.CompanyId, checklist.Id,
                allExpendituresPosted: false, subAwardsClosed: true,
                indirectCostCalculated: false, finalReportGenerated: false,
                surplusAmount: null, surplusDisposition: null, acknowledgedBy: Guid.NewGuid()));

        context.SubAwardDisbursements.Remove(unsupportedPaymentLink);
        subAward.TotalDisbursed = 0m;
        await context.SaveChangesAsync();
        var updated = await service.UpdateCloseoutChecklistAsync(scenario.CompanyId, checklist.Id,
            allExpendituresPosted: false, subAwardsClosed: true,
            indirectCostCalculated: false, finalReportGenerated: false,
            surplusAmount: null, surplusDisposition: null, acknowledgedBy: Guid.NewGuid());
        Assert.True(updated.SubAwardsClosed);
        Assert.Null(updated.AcknowledgedAt);
    }

    private static async Task<SubAwardScenario> SeedSubAwardScenarioAsync(TestDb db, decimal awardAmount)
    {
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(new CustomerOrganisation
        {
            Id = tenantId, Name = "Sub-award control tenant", IsActive = true
        });
        seed.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId, Name = "Sub-award control company",
            BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
        });
        seed.Customers.Add(new Customer
        {
            Id = donorId, CompanyId = companyId, Code = "DONOR-SUB",
            Name = "Sub-award donor", Currency = "USD", IsActive = true
        });
        seed.Grants.Add(new Grant
        {
            Id = grantId, CompanyId = companyId, GrantNo = "GRANT-SUB-001",
            Title = "Sub-award currency and concurrency", DonorCustomerId = donorId,
            AwardAmount = awardAmount, Currency = "USD",
            StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
            IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
            Status = GrantStatus.Active
        });
        await seed.SaveChangesAsync();
        return new SubAwardScenario(tenantId, companyId, grantId);
    }

    private sealed record SubAwardScenario(Guid TenantId, Guid CompanyId, Guid GrantId);

    private static async Task<GrantReconciliationScenario> SeedGrantReconciliationAsync(
        TestDb db, bool reverseOriginal, bool addReversal = false, bool recovery = false, bool duplicateReversal = false)
    {
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var offsetId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var reversalJournalId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var reference = recovery ? $"GRANT-RECOVERY-{grantId:N}-202606" : "GRANT-EXPENDITURE-RECON-001";

        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(new CustomerOrganisation
        {
            Id = tenantId, Name = "Grant reconciliation tenant", IsActive = true
        });
        seed.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId, Name = "Grant reconciliation company",
            BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
        });
        seed.Customers.Add(new Customer
        {
            Id = donorId, CompanyId = companyId, Code = "DONOR-RECON",
            Name = "Grant reconciliation donor", Currency = "USD", IsActive = true
        });
        seed.Grants.Add(new Grant
        {
            Id = grantId, CompanyId = companyId, GrantNo = "GRANT-RECON-001",
            Title = "Grant source reconciliation", DonorCustomerId = donorId,
            AwardAmount = 1000m, Currency = "USD",
            StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
            IndirectCostRatePct = 10m, RestrictionsJson = "{}", EnforceRestriction = true,
            Status = GrantStatus.Active
        });
        seed.AccountingPeriods.Add(new AccountingPeriod
        {
            Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 6,
            StartDate = new DateTime(2026, 6, 1), EndDate = new DateTime(2026, 6, 30),
            Status = PeriodStatus.Open
        });
        seed.GlAccounts.AddRange(
            new GlAccount
            {
                Id = expenseId, CompanyId = companyId, Code = "6100",
                Name = "Grant programme expense", Type = GlAccountType.Expense,
                Currency = "USD", IsActive = true, IsPostable = true
            },
            new GlAccount
            {
                Id = offsetId, CompanyId = companyId, Code = "2100",
                Name = "Grant programme offset", Type = recovery ? GlAccountType.Income : GlAccountType.Liability,
                Currency = "USD", IsActive = true, IsPostable = true
            });
        seed.JournalEntries.Add(new JournalEntry
        {
            Id = journalId, CompanyId = companyId, EntryNo = "JE-GRANT-RECON",
            Description = "Grant source evidence", EntryDate = new DateTime(2026, 6, 15),
            PeriodId = periodId, Source = JournalSource.Manual,
            Status = reverseOriginal ? JournalStatus.Reversed : JournalStatus.Posted,
            Reference = reference
        });
        seed.JournalLines.AddRange(
            new JournalLine
            {
                JournalEntryId = journalId, GlAccountId = expenseId, GrantId = grantId,
                Debit = 100m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                BaseDebit = 100m, BaseCredit = 0m, Narrative = "Grant programme expenditure"
            },
            new JournalLine
            {
                JournalEntryId = journalId, GlAccountId = offsetId, GrantId = grantId,
                Debit = 0m, Credit = 100m, Currency = "USD", ExchangeRate = 1m,
                BaseDebit = 0m, BaseCredit = 100m, Narrative = "Grant programme funding"
            });
        if (addReversal)
        {
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = reversalJournalId, CompanyId = companyId, EntryNo = "JE-REV-GRANT-RECON",
                Description = "Exact grant source reversal", EntryDate = new DateTime(2026, 6, 16),
                PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted,
                Reference = reference, ReversalOfId = journalId
            });
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = reversalJournalId, GlAccountId = expenseId, GrantId = grantId,
                    Debit = 0m, Credit = 100m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 100m, Narrative = "Reversal of grant programme expenditure"
                },
                new JournalLine
                {
                    JournalEntryId = reversalJournalId, GlAccountId = offsetId, GrantId = grantId,
                    Debit = 100m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 100m, BaseCredit = 0m, Narrative = "Reversal of grant programme funding"
                });
        }
        if (duplicateReversal)
        {
            var duplicateId = Guid.NewGuid();
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = duplicateId, CompanyId = companyId, EntryNo = "JE-REV-GRANT-RECON-DUP",
                Description = "Duplicate grant source reversal", EntryDate = new DateTime(2026, 6, 16),
                PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted,
                Reference = reference, ReversalOfId = journalId
            });
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = duplicateId, GlAccountId = expenseId, GrantId = grantId,
                    Debit = 0m, Credit = 100m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 100m, Narrative = "Duplicate reversal of grant programme expenditure"
                },
                new JournalLine
                {
                    JournalEntryId = duplicateId, GlAccountId = offsetId, GrantId = grantId,
                    Debit = 100m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 100m, BaseCredit = 0m, Narrative = "Duplicate reversal of grant programme funding"
                });
        }
        await seed.SaveChangesAsync();
        return new GrantReconciliationScenario(tenantId, companyId);
    }

    private sealed record GrantReconciliationScenario(Guid TenantId, Guid CompanyId);

    [PostgresFact]
    public async Task Grant_and_sub_award_currency_default_to_donor_and_parent_award_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Grant default-currency tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Grant default-currency company",
                FunctionalCurrency = "ZWG", BaseCurrency = "ZWG", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-DEFAULT",
                Name = "ZWG donor", Currency = "ZWG", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var grants = new GrantService(context, gl, new TaxComplianceService(context));
        var grant = await grants.CreateGrantAsync(companyId, "GRANT-DEFAULT-001",
            "Donor-currency default", donorId, 1000m, null,
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), 0m,
            new Dictionary<Guid, decimal>(), false, userId);
        Assert.Equal("ZWG", grant.Currency);

        var subAward = await grants.CreateSubAwardAsync(companyId, grant.Id,
            "Local implementing partner", null, 250m, null,
            new DateTime(2026, 2, 1), new DateTime(2026, 11, 30), "Quarterly reporting");
        Assert.Equal(grant.Currency, subAward.Currency);
    }

}
