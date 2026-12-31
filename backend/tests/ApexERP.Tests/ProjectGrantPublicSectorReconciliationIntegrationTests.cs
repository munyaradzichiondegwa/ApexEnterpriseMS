using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProjectGrantPublicSectorReconciliationIntegrationTests
{
    [PostgresFact]
    public async Task Grant_restriction_distinguishes_zero_budget_from_missing_budget()
    {
        await using var db = await TestDb.CreateAsync();
        var tenant = Guid.NewGuid(); var company = Guid.NewGuid(); var grant = Guid.NewGuid();
        var account = Guid.NewGuid(); var donor = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenant, Name = "Zero budget tenant" });
            seed.Companies.Add(new Company { Id = company, TenantId = tenant, Name = "Zero budget company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Customers.Add(new Customer { Id = donor, CompanyId = company, Code = "DONOR", Name = "Donor", Currency = "USD", IsActive = true });
            seed.GlAccounts.Add(new GlAccount { Id = account, CompanyId = company, Code = "5000", Name = "Expense", Type = GlAccountType.Expense, IsActive = true });
            seed.Grants.Add(new Grant { Id = grant, CompanyId = company, GrantNo = "G-0", Title = "Zero budget",
                DonorCustomerId = donor, AwardAmount = 100m, Currency = "USD", StartDate = new DateTime(2026,1,1),
                EndDate = new DateTime(2026,12,31), RestrictionsJson = "{}", EnforceRestriction = true, Status = GrantStatus.Active });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(company, tenantId: tenant);
        var service = new GrantService(context, null!, new TaxComplianceService(context));
        Assert.False(await service.WouldExceedBudgetAsync(company, grant, account, 1m));
        await service.SetBudgetLineAsync(company, grant, account, 2026, null, 0m);
        Assert.True(await service.WouldExceedBudgetAsync(company, grant, account, 1m));
        Assert.False(await service.WouldExceedBudgetAsync(company, grant, account, 0m));
    }

    [PostgresFact]
    public async Task Project_grant_and_public_sector_bridges_exclude_other_company_rows_and_expose_untagged_gl_adjustments()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantOne = Guid.NewGuid();
        var tenantTwo = Guid.NewGuid();
        var companyOne = Guid.NewGuid();
        var companyTwo = Guid.NewGuid();
        var periodOne = Guid.NewGuid();
        var periodTwo = Guid.NewGuid();
        var accountOne = Guid.NewGuid();
        var accountTwo = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var fundCentreId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var taggedJournalId = Guid.NewGuid();
        var adjustmentJournalId = Guid.NewGuid();
        var foreignJournalId = Guid.NewGuid();
        var reversalJournalId = Guid.NewGuid();
        var draftJournalId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantOne, Name = "Reconciliation tenant one" },
                new CustomerOrganisation { Id = tenantTwo, Name = "Reconciliation tenant two" });
            seed.Companies.AddRange(
                new Company { Id = companyOne, TenantId = tenantOne, Name = "Reconciliation company one", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true },
                new Company { Id = companyTwo, TenantId = tenantTwo, Name = "Reconciliation company two", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod { Id = periodOne, CompanyId = companyOne, Year = 2026, PeriodNo = 1, StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31) },
                new AccountingPeriod { Id = periodTwo, CompanyId = companyTwo, Year = 2026, PeriodNo = 1, StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31) });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = accountOne, CompanyId = companyOne, Code = "5100", Name = "Project and grant expenditure", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = accountTwo, CompanyId = companyTwo, Code = "5100", Name = "Other tenant expenditure", Type = GlAccountType.Expense, Currency = "USD", IsActive = true });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyOne, Name = "Project Manager", PermissionsJson = "[]" });
            seed.Users.Add(new User { Id = managerId, CompanyId = companyOne, RoleId = roleId, Email = "project.manager@example.test", PasswordHash = "test-hash", FirstName = "Project", LastName = "Manager", IsActive = true });
            seed.Customers.Add(new Customer { Id = donorId, CompanyId = companyOne, Code = "DONOR-01", Name = "Grant donor", Currency = "USD", IsActive = true });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyOne, ProjectNo = "PRJ-01", Name = "Project one",
                ManagerId = managerId, StartDate = new DateTime(2026, 1, 1), Budget = 1000m,
                Status = ProjectStatus.Active
            });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyOne, GrantNo = "GR-01", Title = "Grant one",
                DonorCustomerId = donorId, AwardAmount = 1000m, Currency = "USD",
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                Status = GrantStatus.Active
            });
            seed.GrantBudgetLines.Add(new GrantBudgetLine
            {
                Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = accountOne,
                PeriodYear = 2026, PeriodMonth = null, BudgetAmount = 1000m
            });
            seed.FundCentres.Add(new FundCentre
            {
                Id = fundCentreId, CompanyId = companyOne, Code = "VOTE-01", Name = "Vote one",
                Level = FundCentreLevel.Vote, FinancialYear = 2026, AppropriationAmount = 1000m
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = taggedJournalId, CompanyId = companyOne, PeriodId = periodOne,
                    EntryNo = "TAGGED-001", EntryDate = new DateTime(2026, 1, 15),
                    Source = JournalSource.Manual, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = adjustmentJournalId, CompanyId = companyOne, PeriodId = periodOne,
                    EntryNo = "ADJUST-001", EntryDate = new DateTime(2026, 1, 20),
                    Source = JournalSource.Manual, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = reversalJournalId, CompanyId = companyOne, PeriodId = periodOne,
                    EntryNo = "REVERSAL-001", EntryDate = new DateTime(2026, 1, 25),
                    Source = JournalSource.Manual, Status = JournalStatus.Reversed
                },
                new JournalEntry
                {
                    Id = draftJournalId, CompanyId = companyOne, PeriodId = periodOne,
                    EntryNo = "DRAFT-001", EntryDate = new DateTime(2026, 1, 26),
                    Source = JournalSource.Manual, Status = JournalStatus.Draft
                },
                new JournalEntry
                {
                    Id = foreignJournalId, CompanyId = companyTwo, PeriodId = periodTwo,
                    EntryNo = "FOREIGN-001", EntryDate = new DateTime(2026, 1, 15),
                    Source = JournalSource.Manual, Status = JournalStatus.Posted
                });
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = taggedJournalId, GlAccountId = accountOne,
                    Debit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m,
                    Narrative = "Tagged source expenditure", ProjectId = projectId,
                    GrantId = grantId, FundCentreId = fundCentreId
                },
                new JournalLine
                {
                    JournalEntryId = adjustmentJournalId, GlAccountId = accountOne,
                    Debit = 10m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 10m,
                    Narrative = "Unattributed manual adjustment"
                },
                new JournalLine
                {
                    JournalEntryId = reversalJournalId, GlAccountId = accountOne,
                    Credit = 20m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 20m,
                    Narrative = "Posted reversal movement", ProjectId = projectId,
                    GrantId = grantId, FundCentreId = fundCentreId
                },
                new JournalLine
                {
                    JournalEntryId = draftJournalId, GlAccountId = accountOne,
                    Debit = 50m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 50m,
                    Narrative = "Draft source movement", ProjectId = projectId,
                    GrantId = grantId, FundCentreId = fundCentreId
                },
                new JournalLine
                {
                    JournalEntryId = foreignJournalId, GlAccountId = accountTwo,
                    Debit = 900m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 900m,
                    Narrative = "Other tenant transaction", ProjectId = projectId,
                    GrantId = grantId, FundCentreId = fundCentreId
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyOne, tenantId: tenantOne);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, governance, settings, audit);

        foreach (var area in new[] { "Project", "Grant", "PublicSector" })
        {
            var result = await service.RunAsync(companyOne, area, new DateTime(2026, 1, 31), Guid.NewGuid());
            Assert.Equal("Unreconciled", result.Status);
            Assert.Equal(80m, result.SubledgerTotal);
            Assert.Equal(90m, result.GlTotal);
            Assert.Equal(-10m, result.Difference);
            Assert.Contains("same-company", result.Explanation, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Unposted", result.Explanation, StringComparison.OrdinalIgnoreCase);
        }
    }

    [PostgresFact]
    public async Task Project_bridge_records_missing_WIP_configuration_as_a_blocking_reconciliation_exception()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectPayrollAllocationAsync(
            db, JournalSource.Payroll, duplicate: false, missingWipConfiguration: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), scenario.ActorId);

        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("WIP asset account", result.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WIP/configuration exceptions", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Project_bridge_accepts_the_exact_original_posted_payroll_allocation_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectPayrollAllocationAsync(db, JournalSource.Payroll, duplicate: false);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), scenario.ActorId);
        Assert.Equal("Reconciled", result.Status);
        Assert.Equal(100m, result.SubledgerTotal);
        Assert.Equal(100m, result.GlTotal);
        Assert.Equal(0m, result.Difference);
    }

    [PostgresFact]
    public async Task Project_bridge_accepts_an_exact_posted_reversal_of_the_original_payroll_allocation()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectPayrollAllocationAsync(db, JournalSource.Payroll, duplicate: false);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var original = await context.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.CompanyId == scenario.CompanyId &&
                x.Reference != null && x.Reference.StartsWith("PROJECT-LABOUR-"));
        original.Status = JournalStatus.Reversed;
        var reversal = new JournalEntry
        {
            CompanyId = scenario.CompanyId,
            PeriodId = original.PeriodId,
            EntryNo = "PROJECT-ALLOC-EXACT-REVERSAL",
            Reference = original.Reference,
            Description = "Exact reversal of project labour allocation",
            EntryDate = new DateTime(2026, 12, 30),
            Source = original.Source,
            Status = JournalStatus.Posted,
            ReversalOfId = original.Id,
            Lines = original.Lines.Select(line => new JournalLine
            {
                GlAccountId = line.GlAccountId,
                Debit = line.Credit,
                Credit = line.Debit,
                BaseDebit = line.BaseCredit,
                BaseCredit = line.BaseDebit,
                Currency = line.Currency,
                ExchangeRate = line.ExchangeRate,
                CostCentreId = line.CostCentreId,
                FundCentreId = line.FundCentreId,
                GrantId = line.GrantId,
                TaxCodeId = line.TaxCodeId,
                ProjectId = line.ProjectId,
                Narrative = line.Narrative
            }).ToList()
        };
        context.JournalEntries.Add(reversal);
        await context.SaveChangesAsync();

        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), scenario.ActorId);

        Assert.Equal("Reconciled", result.Status);
        Assert.Equal(0m, result.SubledgerTotal);
        Assert.Equal(0m, result.GlTotal);
        Assert.Equal(0m, result.Difference);
    }

    [PostgresFact]
    public async Task Project_bridge_accepts_a_replacement_allocation_after_an_exact_posted_reversal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectPayrollAllocationAsync(db, JournalSource.Payroll, duplicate: false);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var original = await context.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.CompanyId == scenario.CompanyId &&
                x.Reference != null && x.Reference.StartsWith("PROJECT-LABOUR-"));
        var timesheet = await context.Timesheets.SingleAsync(x => x.CompanyId == scenario.CompanyId);
        var payrollRun = await context.PayrollRuns.SingleAsync(x => x.CompanyId == scenario.CompanyId);
        original.Status = JournalStatus.Reversed;

        var reversal = new JournalEntry
        {
            CompanyId = scenario.CompanyId, PeriodId = original.PeriodId,
            EntryNo = "PROJECT-ALLOC-REPLACEMENT-REVERSAL", Reference = original.Reference,
            Description = "Exact reversal before corrected project allocation",
            EntryDate = new DateTime(2026, 1, 20), Source = original.Source,
            Status = JournalStatus.Posted, ReversalOfId = original.Id,
            Lines = original.Lines.Select(line => new JournalLine
            {
                GlAccountId = line.GlAccountId, Debit = line.Credit, Credit = line.Debit,
                BaseDebit = line.BaseCredit, BaseCredit = line.BaseDebit,
                Currency = line.Currency, ExchangeRate = line.ExchangeRate,
                CostCentreId = line.CostCentreId, FundCentreId = line.FundCentreId,
                GrantId = line.GrantId, TaxCodeId = line.TaxCodeId,
                ProjectId = line.ProjectId, Narrative = line.Narrative
            }).ToList()
        };
        var replacement = new JournalEntry
        {
            CompanyId = scenario.CompanyId, PeriodId = original.PeriodId,
            EntryNo = "PROJECT-ALLOC-CORRECTED", Reference = original.Reference,
            Description = "Corrected project labour allocation",
            EntryDate = original.EntryDate, Source = original.Source, Status = JournalStatus.Posted,
            Lines = original.Lines.Select(line => new JournalLine
            {
                GlAccountId = line.GlAccountId, Debit = line.Debit, Credit = line.Credit,
                BaseDebit = line.BaseDebit, BaseCredit = line.BaseCredit,
                Currency = line.Currency, ExchangeRate = line.ExchangeRate,
                CostCentreId = line.CostCentreId, FundCentreId = line.FundCentreId,
                GrantId = line.GrantId, TaxCodeId = line.TaxCodeId,
                ProjectId = line.ProjectId, Narrative = line.Narrative
            }).ToList()
        };
        context.JournalEntries.AddRange(reversal, replacement);
        context.AuditLogs.Add(new AuditLogEntry
        {
            CompanyId = scenario.CompanyId, UserId = scenario.ActorId, Module = "Projects",
            Action = "Project.TimesheetLabourAllocated", EntityType = nameof(Timesheet),
            EntityId = timesheet.Id, Timestamp = new DateTime(2026, 1, 21),
            AfterValueJson = JsonSerializer.Serialize(new
            {
                payrollRunId = payrollRun.Id, projectId = timesheet.ProjectId,
                amount = 100m, currency = "USD", journalId = replacement.Id
            })
        });
        await context.SaveChangesAsync();

        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), scenario.ActorId);

        Assert.Equal("Reconciled", result.Status);
        Assert.Equal(100m, result.SubledgerTotal);
        Assert.Equal(100m, result.GlTotal);
        Assert.Equal(0m, result.Difference);
    }

    [PostgresFact]
    public async Task Project_bridge_accepts_exact_project_cost_journal_as_alternative_to_reversed_payroll_wip_allocation()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectPayrollAllocationAsync(db, JournalSource.Payroll, duplicate: false, attributePayrollExpense: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var original = await context.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.CompanyId == scenario.CompanyId &&
                x.Reference != null && x.Reference.StartsWith("PROJECT-LABOUR-"));
        original.Status = JournalStatus.Reversed;
        var periodId = original.PeriodId;
        var timesheet = await context.Timesheets.SingleAsync(x => x.CompanyId == scenario.CompanyId);
        var reversal = new JournalEntry
        {
            CompanyId = scenario.CompanyId, PeriodId = periodId,
            EntryNo = "PROJECT-LABOUR-ALTERNATIVE-REVERSAL", Reference = original.Reference,
            Description = "Exact reversal before alternative project-cost posting",
            EntryDate = new DateTime(2026, 1, 20), Source = original.Source,
            Status = JournalStatus.Posted, ReversalOfId = original.Id,
            Lines = original.Lines.Select(line => new JournalLine
            {
                GlAccountId = line.GlAccountId, Debit = line.Credit, Credit = line.Debit,
                BaseDebit = line.BaseCredit, BaseCredit = line.BaseDebit,
                Currency = line.Currency, ExchangeRate = line.ExchangeRate,
                CostCentreId = line.CostCentreId, FundCentreId = line.FundCentreId,
                GrantId = line.GrantId, TaxCodeId = line.TaxCodeId, ProjectId = line.ProjectId,
                Narrative = line.Narrative
            }).ToList()
        };
        var wipAccountId = await context.GlAccounts.Where(x =>
            x.CompanyId == scenario.CompanyId && x.Code == "1450").Select(x => x.Id).SingleAsync();
        var expenseAccountId = await context.GlAccounts.Where(x =>
            x.CompanyId == scenario.CompanyId && x.Code == "6100").Select(x => x.Id).SingleAsync();
        var costRecordId = Guid.NewGuid();
        var costJournalId = Guid.NewGuid();
        var costJournal = new JournalEntry
        {
            Id = costJournalId, CompanyId = scenario.CompanyId, PeriodId = periodId,
            EntryNo = "PROJECT-COST-ALTERNATIVE", Reference = $"PROJECT-COST-{costRecordId:N}",
            Description = "Approved timesheet project cost", EntryDate = timesheet.Date,
            Source = JournalSource.Manual, Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new() { GlAccountId = wipAccountId, Debit = 100m, BaseDebit = 100m,
                    Currency = "USD", ExchangeRate = 1m, ProjectId = timesheet.ProjectId,
                    Narrative = "Project cost debit" },
                new() { GlAccountId = expenseAccountId, Credit = 100m, BaseCredit = 100m,
                    Currency = "USD", ExchangeRate = 1m, ProjectId = timesheet.ProjectId,
                    Narrative = "Project cost credit" }
            }
        };
        context.ProjectCostJournals.Add(new ProjectCostJournal
        {
            Id = costRecordId, CompanyId = scenario.CompanyId, ProjectId = timesheet.ProjectId,
            SourceType = "Timesheet", SourceId = timesheet.Id, CostDate = timesheet.Date,
            Amount = 100m, DebitAccountId = wipAccountId, CreditAccountId = expenseAccountId,
            Status = "Posted", PreparedBy = Guid.NewGuid(), PostedBy = scenario.ActorId,
            PostedAt = DateTime.UtcNow, JournalEntryId = costJournalId
        });
        context.JournalEntries.AddRange(reversal, costJournal);
        await context.SaveChangesAsync();

        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), scenario.ActorId);

        Assert.True(result.Status == "Reconciled", result.Explanation);
        Assert.Equal(0m, result.Difference);
    }

    [PostgresFact]
    public async Task Project_bridge_rejects_a_payroll_allocation_reversal_with_changed_source_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectPayrollAllocationAsync(db, JournalSource.Payroll, duplicate: false);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var original = await context.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.CompanyId == scenario.CompanyId &&
                x.Reference != null && x.Reference.StartsWith("PROJECT-LABOUR-"));
        original.Status = JournalStatus.Reversed;
        var reversal = new JournalEntry
        {
            CompanyId = scenario.CompanyId,
            PeriodId = original.PeriodId,
            EntryNo = "PROJECT-ALLOC-MISMATCHED-REVERSAL",
            Reference = original.Reference,
            Description = "Mismatched reversal of project labour allocation",
            EntryDate = new DateTime(2026, 12, 30),
            Source = original.Source,
            Status = JournalStatus.Posted,
            ReversalOfId = original.Id,
            Lines = original.Lines.Select(line => new JournalLine
            {
                GlAccountId = line.GlAccountId,
                Debit = line.Credit,
                Credit = line.Debit,
                BaseDebit = line.BaseCredit,
                BaseCredit = line.BaseDebit,
                Currency = line.Currency,
                ExchangeRate = line.ExchangeRate,
                CostCentreId = line.CostCentreId,
                FundCentreId = line.FundCentreId,
                GrantId = line.GrantId,
                TaxCodeId = line.TaxCodeId,
                ProjectId = line.ProjectId,
                Narrative = line.Narrative
            }).ToList()
        };
        reversal.Lines.First().Currency = "EUR";
        context.JournalEntries.Add(reversal);
        await context.SaveChangesAsync();

        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), scenario.ActorId);

        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("Direct project-attributed posted/reversed", result.Explanation,
            StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Project_bridge_rejects_aggregate_timesheet_allocations_above_the_employee_payroll_cost()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectPayrollAllocationAsync(db, JournalSource.Payroll, duplicate: false);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var originalTimesheet = await context.Timesheets.SingleAsync(x => x.CompanyId == scenario.CompanyId);
        var payrollRun = await context.PayrollRuns.Include(x => x.Lines)
            .SingleAsync(x => x.CompanyId == scenario.CompanyId);
        var secondTimesheet = new Timesheet
        {
            CompanyId = scenario.CompanyId, EmployeeId = originalTimesheet.EmployeeId,
            ProjectId = originalTimesheet.ProjectId, Date = originalTimesheet.Date,
            Hours = 8m, IsApproved = true, ApprovedBy = scenario.ActorId,
            CreatedBy = scenario.ActorId
        };
        var periodId = await context.AccountingPeriods
            .Where(x => x.CompanyId == scenario.CompanyId).Select(x => x.Id).SingleAsync();
        var wipAccountId = await context.GlAccounts.Where(x => x.CompanyId == scenario.CompanyId && x.Code == "1450")
            .Select(x => x.Id).SingleAsync();
        var salaryAccountId = await context.GlAccounts.Where(x => x.CompanyId == scenario.CompanyId && x.Code == "6100")
            .Select(x => x.Id).SingleAsync();
        var allocationJournal = new JournalEntry
        {
            CompanyId = scenario.CompanyId, PeriodId = periodId,
            EntryNo = "PROJECT-ALLOC-OVER-CAP", Reference = $"PROJECT-LABOUR-{secondTimesheet.Id:N}",
            EntryDate = originalTimesheet.Date, Source = JournalSource.Payroll, Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new()
                {
                    GlAccountId = wipAccountId, Debit = 100m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 100m, ProjectId = originalTimesheet.ProjectId,
                    Narrative = "Capitalise approved project timesheet labour into WIP"
                },
                new()
                {
                    GlAccountId = salaryAccountId, Credit = 100m, Currency = "USD", ExchangeRate = 1m,
                    BaseCredit = 100m, Narrative = "Project labour allocation - salary reclassification"
                }
            }
        };
        context.Timesheets.Add(secondTimesheet);
        context.JournalEntries.Add(allocationJournal);
        context.AuditLogs.Add(new AuditLogEntry
        {
            CompanyId = scenario.CompanyId, UserId = scenario.ActorId, Module = "Projects",
            Action = "Project.TimesheetLabourAllocated", EntityType = nameof(Timesheet),
            EntityId = secondTimesheet.Id, Timestamp = DateTime.UtcNow,
            AfterValueJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                payrollRunId = payrollRun.Id, projectId = originalTimesheet.ProjectId,
                amount = 100m, currency = "USD", journalId = allocationJournal.Id
            })
        });
        await context.SaveChangesAsync();

        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), scenario.ActorId);
        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("combined project timesheet allocations exceed",
            result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Project_bridge_rejects_a_reference_only_or_duplicated_payroll_allocation_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectPayrollAllocationAsync(db, JournalSource.Manual, duplicate: false);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), scenario.ActorId);
        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("original posted payroll journal", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Project_bridge_rejects_a_reference_only_allocation_without_immutable_payroll_source_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectPayrollAllocationAsync(
            db, JournalSource.Payroll, duplicate: false, missingAllocationAuditEvidence: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), scenario.ActorId);

        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("no complete immutable timesheet-to-payroll source evidence",
            result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Project_bridge_rejects_duplicate_original_allocation_journals_even_when_references_match()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectPayrollAllocationAsync(db, JournalSource.Payroll, duplicate: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), scenario.ActorId);
        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("multiple active journals", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Grant_bridge_accepts_receipts_expenditure_recovery_and_exact_reversal_journals()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantJournalChainAsync(db, corruptReversal: false);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Grant", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Reconciled", result.Status);
        Assert.Equal(0m, result.Difference);
    }

    [PostgresFact]
    public async Task Grant_bridge_rejects_expenditure_journals_without_the_exact_linked_AP_invoice()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantJournalChainAsync(db, corruptReversal: false, missingApInvoice: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Grant", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Unreconciled", result.Status);
    }

    [PostgresFact]
    public async Task Grant_bridge_rejects_a_balanced_source_journal_with_an_untagged_foreign_company_account()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantJournalChainAsync(
            db, corruptReversal: false, addCrossCompanyUntaggedSourceLines: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Grant", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("source journals", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Grant_bridge_rejects_balanced_untagged_lines_added_to_an_otherwise_exact_reversal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantJournalChainAsync(
            db, corruptReversal: false, addUntaggedReversalLines: true);
        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(verify).RunAsync(
            scenario.CompanyId, "Grant", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("reversal", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Grant_bridge_rejects_a_reversal_that_does_not_exactly_offset_its_original_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantJournalChainAsync(db, corruptReversal: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Grant", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("reversal source journals", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Grant_bridge_rejects_a_reversal_with_a_different_journal_reference()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantJournalChainAsync(db, corruptReversal: false,
            corruptReversalReference: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Grant", new DateTime(2026, 1, 31), scenario.ActorId);

        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("reversal source journals", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Grant_bridge_rejects_a_reversal_with_a_different_journal_source()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedGrantJournalChainAsync(db, corruptReversal: false,
            corruptReversalSource: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "Grant", new DateTime(2026, 1, 31), scenario.ActorId);

        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("reversal source journals", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Public_sector_bridge_accepts_a_contiguous_commitment_ledger_with_purchase_order_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedCommitmentLedgerAsync(db, sequence: 1, sourceReference: "PO-COMMITMENT-001");
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "PublicSector", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Reconciled", result.Status);
    }

    [PostgresFact]
    public async Task Commitment_ledger_database_guard_rejects_a_sequence_gap()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedCommitmentLedgerAsync(db, sequence: 2,
            sourceReference: $"AP:VALID:{Guid.NewGuid():D}");
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        context.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
        {
            CompanyId = scenario.CompanyId, CommitmentId = scenario.CommitmentId,
            Sequence = 4, EventType = "Realised", AmountDelta = 0m,
            RealisedAmountDelta = 1m, OutstandingAmount = 89m,
            Reason = "Deliberate sequence-gap acceptance fixture",
            SourceReference = $"AP:GAP:{Guid.NewGuid():D}", ActorId = scenario.ActorId,
            OccurredAtUtc = new DateTime(2026, 1, 2)
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    [PostgresFact]
    public async Task Public_sector_bridge_accepts_a_fully_reconciled_same_company_AP_invoice_realisation()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedCommitmentLedgerAsync(db, sequence: 2, sourceReference: "unused",
            includeLinkedInvoice: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "PublicSector", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Reconciled", result.Status);
    }

    [PostgresFact]
    public async Task Public_sector_bridge_rejects_a_linked_AP_invoice_with_a_mismatched_fund_centre_journal_amount()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedCommitmentLedgerAsync(db, sequence: 2, sourceReference: "unused",
            includeLinkedInvoice: true, corruptLinkedJournal: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "PublicSector", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Unreconciled", result.Status);
    }

    [PostgresFact]
    public async Task Public_sector_bridge_accepts_an_exact_AP_invoice_reversal_and_commitment_realisation_reversal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedCommitmentLedgerAsync(db, sequence: 3, sourceReference: "unused",
            includeLinkedInvoice: true, reverseLinkedInvoice: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "PublicSector", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Reconciled", result.Status);
    }

    [PostgresFact]
    public async Task Public_sector_bridge_rejects_a_balanced_but_non_exact_AP_invoice_reversal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedCommitmentLedgerAsync(db, sequence: 3, sourceReference: "unused",
            includeLinkedInvoice: true, reverseLinkedInvoice: true, corruptLinkedJournal: true);
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "PublicSector", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Unreconciled", result.Status);
    }

    [PostgresFact]
    public async Task Public_sector_bridge_rejects_a_realisation_without_an_exact_linked_AP_invoice()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedCommitmentLedgerAsync(
            db, sequence: 2, sourceReference: $"AP:ORPHAN:{Guid.NewGuid():D}");
        await using var context = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var result = await CreateReconciliationService(context).RunAsync(
            scenario.CompanyId, "PublicSector", new DateTime(2026, 1, 31), scenario.ActorId);
        Assert.Equal("Unreconciled", result.Status);
    }

    private static ReconciliationService CreateReconciliationService(ApexERP.Infrastructure.Data.ApexErpDbContext context)
    {
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        return new ReconciliationService(context, gl, governance, settings, audit);
    }

    private static async Task<(Guid TenantId, Guid CompanyId, Guid ActorId)> SeedProjectPayrollAllocationAsync(
        TestDb db, JournalSource source, bool duplicate, bool missingWipConfiguration = false,
        bool missingAllocationAuditEvidence = false, bool attributePayrollExpense = false)
    {
        var tenantId = Guid.NewGuid(); var companyId = Guid.NewGuid(); var actorId = Guid.NewGuid();
        var roleId = Guid.NewGuid(); var projectId = Guid.NewGuid(); var employeeId = Guid.NewGuid();
        var timesheetId = Guid.NewGuid(); var periodId = Guid.NewGuid();
        var wipId = Guid.NewGuid(); var salaryId = Guid.NewGuid(); var payrollLiabilityId = Guid.NewGuid();
        var journalId = Guid.NewGuid(); var duplicateJournalId = Guid.NewGuid();
        var payrollRunId = Guid.NewGuid(); var payrollJournalId = Guid.NewGuid();
        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Project payroll tenant" });
        seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Project payroll company",
            BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
        seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager", PermissionsJson = "[]" });
        seed.Users.Add(new User { Id = actorId, CompanyId = companyId, RoleId = roleId,
            Email = $"project-{actorId:N}@example.test", PasswordHash = "test-hash",
            FirstName = "Project", LastName = "Manager", IsActive = true });
        seed.Employees.Add(new Employee { Id = employeeId, CompanyId = companyId, EmployeeNo = "EMP-RECON",
            FirstName = "Project", LastName = "Worker", StartDate = new DateTime(2025, 1, 1),
            BasicSalary = 1000m, Currency = "USD" });
        seed.Projects.Add(new Project { Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-RECON",
            Name = "Payroll allocation reconciliation", ManagerId = actorId,
            StartDate = new DateTime(2026, 1, 1), Budget = 1000m, Status = ProjectStatus.Active });
        seed.Timesheets.Add(new Timesheet { Id = timesheetId, CompanyId = companyId, EmployeeId = employeeId,
            ProjectId = projectId, Date = new DateTime(2026, 1, 15), Hours = 8m,
            IsApproved = true, ApprovedBy = actorId, CreatedBy = Guid.NewGuid() });
        seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
            Year = 2026, PeriodNo = 1, StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 1, 31), Status = PeriodStatus.Open });
        seed.GlAccounts.AddRange(
            new GlAccount { Id = wipId, CompanyId = companyId, Code = "1450", Name = "Project WIP",
                Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = salaryId, CompanyId = companyId, Code = "6100", Name = "Salary expense",
                Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = payrollLiabilityId, CompanyId = companyId, Code = "2200", Name = "Net salaries payable",
                Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
        if (!missingWipConfiguration)
            seed.CompanySettings.Add(new CompanySetting { CompanyId = companyId,
                Key = "inventory.accounting.wipAccountId", Value = wipId.ToString("D") });
        seed.JournalEntries.Add(new JournalEntry
        {
            Id = payrollJournalId, CompanyId = companyId, PeriodId = periodId,
            EntryNo = "PAYROLL-202601-USD", EntryDate = new DateTime(2026, 1, 31),
            Source = JournalSource.Payroll, Reference = "PAYROLL-202601-USD",
            Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new JournalLine { GlAccountId = salaryId, Debit = 100m, Currency = "USD",
                    ExchangeRate = 1m, BaseDebit = 100m, ProjectId = attributePayrollExpense ? projectId : null, Narrative = "Gross salaries expense" },
                new JournalLine { GlAccountId = payrollLiabilityId, Credit = 100m, Currency = "USD",
                    ExchangeRate = 1m, BaseCredit = 100m, Narrative = "Net salaries payable to employees" }
            }
        });
        var payrollRun = new PayrollRun
        {
            Id = payrollRunId, CompanyId = companyId, PeriodMonth = 1, PeriodYear = 2026,
            Currency = "USD", Status = PayrollRunStatus.Posted, JournalEntryId = payrollJournalId,
            Lines = new List<PayrollLine>
            {
                new PayrollLine { PayrollRunId = payrollRunId, EmployeeId = employeeId,
                    GrossPay = 100m, NssaEmployer = 0m, NetPay = 100m }
            }
        };
        seed.PayrollRuns.Add(payrollRun);
        void AddAllocation(Guid id, string entryNo) => seed.JournalEntries.Add(new JournalEntry
        {
            Id = id, CompanyId = companyId, PeriodId = periodId, EntryNo = entryNo,
            EntryDate = new DateTime(2026, 1, 15), Source = source,
            Reference = $"PROJECT-LABOUR-{timesheetId:N}", Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new JournalLine { GlAccountId = wipId, Debit = 100m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 100m, ProjectId = projectId,
                    Narrative = "Capitalise approved project timesheet labour into WIP" },
                new JournalLine { GlAccountId = salaryId, Credit = 100m, Currency = "USD", ExchangeRate = 1m,
                    BaseCredit = 100m, Narrative = "Project labour allocation - salary reclassification" }
            }
        });
        AddAllocation(journalId, "PROJECT-ALLOC-001");
        if (duplicate) AddAllocation(duplicateJournalId, "PROJECT-ALLOC-002");
        if (!missingAllocationAuditEvidence)
            seed.AuditLogs.Add(new AuditLogEntry
            {
                CompanyId = companyId, UserId = actorId, Module = "Projects",
                Action = "Project.TimesheetLabourAllocated", EntityType = nameof(Timesheet),
                EntityId = timesheetId, Timestamp = new DateTime(2026, 1, 15),
                AfterValueJson = JsonSerializer.Serialize(new
                {
                    payrollRunId, projectId, amount = 100m, currency = "USD", journalId
                })
            });
        await seed.SaveChangesAsync();
        return (tenantId, companyId, actorId);
    }

    private static async Task<(Guid TenantId, Guid CompanyId, Guid ActorId)> SeedGrantJournalChainAsync(
        TestDb db, bool corruptReversal, bool missingApInvoice = false, bool addUntaggedReversalLines = false,
        bool addCrossCompanyUntaggedSourceLines = false, bool corruptReversalReference = false,
        bool corruptReversalSource = false)
    {
        var tenantId = Guid.NewGuid(); var companyId = Guid.NewGuid(); var actorId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid(); var foreignExpenseId = Guid.NewGuid();
        var donorId = Guid.NewGuid(); var grantId = Guid.NewGuid(); var supplierId = Guid.NewGuid();
        var apInvoiceId = Guid.NewGuid(); var apExpenseJournalId = Guid.NewGuid();
        var reversalInvoiceId = Guid.NewGuid(); var originalReversalJournalId = Guid.NewGuid();
        var reversalJournalId = Guid.NewGuid();
        var bankId = Guid.NewGuid(); var expenseId = Guid.NewGuid();
        var payableId = Guid.NewGuid(); var incomeId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var originalId = Guid.NewGuid(); var reversalId = Guid.NewGuid();
        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Grant journal tenant" });
        seed.Companies.AddRange(
            new Company { Id = companyId, TenantId = tenantId, Name = "Grant journal company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true },
            new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other grant journal company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
        seed.Customers.Add(new Customer { Id = donorId, CompanyId = companyId, Code = "DONOR-RECON",
            Name = "Donor", Currency = "USD", IsActive = true });
        seed.Suppliers.Add(new Supplier { Id = supplierId, CompanyId = companyId, Code = "SUP-RECON",
            Name = "Grant supplier", Currency = "USD", IsActive = true });
        seed.Grants.Add(new Grant { Id = grantId, CompanyId = companyId, GrantNo = "GR-RECON",
            Title = "Grant journal chain", DonorCustomerId = donorId, AwardAmount = 1000m,
            Currency = "USD", StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
            IndirectCostRatePct = 10m, RestrictionsJson = "{}", EnforceRestriction = true, Status = GrantStatus.Active });
        seed.AccountingPeriods.Add(new AccountingPeriod
        {
            Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 1,
            StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31),
            Status = PeriodStatus.Open
        });
        seed.GlAccounts.AddRange(
            new GlAccount { Id = bankId, CompanyId = companyId, Code = "1000", Name = "Grant bank",
                Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true, IsBankAccount = true },
            new GlAccount { Id = expenseId, CompanyId = companyId, Code = "6100", Name = "Grant expense",
                Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = payableId, CompanyId = companyId, Code = "2100", Name = "Grant payable",
                Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = incomeId, CompanyId = companyId, Code = "4100", Name = "Recovery income",
                Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = foreignExpenseId, CompanyId = otherCompanyId, Code = "6100", Name = "Foreign grant expense",
                Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
        seed.GrantBudgetLines.Add(new GrantBudgetLine { Id = Guid.NewGuid(), GrantId = grantId,
            GlAccountId = expenseId, PeriodYear = 2026, BudgetAmount = 1000m });
        JournalEntry MakeJournal(string entryNo, string reference, JournalStatus status,
            Guid debitAccount, Guid creditAccount, decimal amount, Guid? reversalOf = null) => new()
        {
            CompanyId = companyId, PeriodId = periodId, EntryNo = entryNo, Reference = reference,
            EntryDate = new DateTime(2026, 1, 15), Source = JournalSource.Manual,
            Status = status, ReversalOfId = reversalOf,
            Lines = new List<JournalLine>
            {
                new JournalLine { GlAccountId = debitAccount, GrantId = grantId, Debit = amount,
                    Currency = "USD", ExchangeRate = 1m, BaseDebit = amount, Narrative = entryNo + " debit" },
                new JournalLine { GlAccountId = creditAccount, GrantId = grantId, Credit = amount,
                    Currency = "USD", ExchangeRate = 1m, BaseCredit = amount, Narrative = entryNo + " credit" }
            }
        };
        seed.JournalEntries.AddRange(
            MakeJournal("GRANT-RECEIPT", "GRANT-RECEIPT-001", JournalStatus.Posted, bankId, payableId, 100m),
            MakeJournal("GRANT-RECOVERY", $"GRANT-RECOVERY-{grantId:N}-202601", JournalStatus.Posted, expenseId, incomeId, 5m));
        var apExpense = MakeJournal("GRANT-EXPENDITURE", "INV-GRANT-001",
            JournalStatus.Posted, expenseId, payableId, 50m);
        apExpense.Id = apExpenseJournalId;
        apExpense.Source = JournalSource.AP;
        if (addCrossCompanyUntaggedSourceLines)
        {
            apExpense.Lines.Add(new JournalLine
            {
                GlAccountId = foreignExpenseId, Debit = 2m, BaseDebit = 2m,
                Currency = "USD", ExchangeRate = 1m, Narrative = "Foreign company untagged debit"
            });
            apExpense.Lines.Add(new JournalLine
            {
                GlAccountId = payableId, Credit = 2m, BaseCredit = 2m,
                Currency = "USD", ExchangeRate = 1m, Narrative = "Balancing local untagged credit"
            });
        }
        seed.JournalEntries.Add(apExpense);
        var original = MakeJournal("GRANT-ORIGINAL-REVERSAL",
            "INV-GRANT-REV-001", JournalStatus.Reversed,
            expenseId, payableId, 10m);
        original.Id = originalReversalJournalId;
        original.Source = JournalSource.AP;
        seed.JournalEntries.Add(original);
        var reversal = MakeJournal("GRANT-REVERSAL",
            corruptReversalReference ? "INV-GRANT-REV-OTHER" : "INV-GRANT-REV-001",
            JournalStatus.Posted, payableId, expenseId, corruptReversal ? 9m : 10m, original.Id);
        reversal.Id = reversalJournalId;
        reversal.Source = corruptReversalSource ? JournalSource.Manual : JournalSource.AP;
        if (addUntaggedReversalLines)
        {
            reversal.Lines.Add(new JournalLine
            {
                GlAccountId = bankId, Debit = 2m, Currency = "USD",
                ExchangeRate = 1m, BaseDebit = 2m, Narrative = "Unlinked extra debit"
            });
            reversal.Lines.Add(new JournalLine
            {
                GlAccountId = payableId, Credit = 2m, Currency = "USD",
                ExchangeRate = 1m, BaseCredit = 2m, Narrative = "Unlinked extra credit"
            });
        }
        seed.JournalEntries.Add(reversal);
        if (!missingApInvoice)
        {
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = apInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                InvoiceNo = "INV-GRANT-001", InvoiceDate = new DateTime(2026, 1, 15),
                DueDate = new DateTime(2026, 2, 14), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 50m, VatAmount = 0m, WhtAmount = 0m, Total = 50m, Outstanding = 50m,
                Status = InvoiceStatus.Posted, JournalEntryId = apExpenseJournalId, GrantId = grantId
            });
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = reversalInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                InvoiceNo = "INV-GRANT-REV-001", InvoiceDate = new DateTime(2026, 1, 15),
                DueDate = new DateTime(2026, 2, 14), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 10m, VatAmount = 0m, WhtAmount = 0m, Total = 10m, Outstanding = 0m,
                Status = InvoiceStatus.Cancelled, JournalEntryId = originalReversalJournalId,
                ReversalJournalEntryId = reversalJournalId, GrantId = grantId,
                ReversedAtUtc = new DateTime(2026, 1, 20, 12, 0, 0, DateTimeKind.Utc),
                ReversedBy = Guid.NewGuid(), ReversalReason = "Grant invoice reversal evidence"
            });
        }
        await seed.SaveChangesAsync();
        return (tenantId, companyId, actorId);
    }

    private static async Task<(Guid TenantId, Guid CompanyId, Guid ActorId, Guid CommitmentId)> SeedCommitmentLedgerAsync(
        TestDb db, long sequence, string sourceReference, bool includeLinkedInvoice = false,
        bool reverseLinkedInvoice = false, bool corruptLinkedJournal = false)
    {
        var tenantId = Guid.NewGuid(); var companyId = Guid.NewGuid(); var actorId = Guid.NewGuid();
        var vendorId = Guid.NewGuid(); var fundCentreId = Guid.NewGuid();
        var purchaseOrderId = Guid.NewGuid(); var commitmentId = Guid.NewGuid();
        var supplierId = Guid.NewGuid(); var periodId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid(); var payableAccountId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid(); var originalJournalId = Guid.NewGuid(); var reversalJournalId = Guid.NewGuid();
        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Commitment ledger tenant" });
        seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Commitment ledger company",
            BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
        seed.Vendors.Add(new Vendor { Id = vendorId, CompanyId = companyId, Code = "V-RECON",
            Name = "Commitment supplier" });
        seed.FundCentres.Add(new FundCentre { Id = fundCentreId, CompanyId = companyId,
            Code = "VOTE-RECON", Name = "Commitment vote", Level = FundCentreLevel.Vote,
            FinancialYear = 2026, AppropriationAmount = 1000m });
        seed.PurchaseOrders.Add(new PurchaseOrder { Id = purchaseOrderId, CompanyId = companyId,
            VendorId = vendorId, PoNo = "PO-COMMITMENT-001", IssueDate = new DateTime(2026, 1, 1),
            Status = PurchaseOrderStatus.Approved, Total = 100m, Currency = "USD", FundCentreId = fundCentreId });
        if (includeLinkedInvoice)
        {
            seed.Suppliers.Add(new Supplier { Id = supplierId, CompanyId = companyId,
                Code = "SUP-COMMITMENT", Name = "Commitment invoice supplier", Currency = "USD", IsActive = true });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 1, StartDate = new DateTime(2026, 1, 1),
                EndDate = new DateTime(2026, 1, 31), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100",
                    Name = "Commitment expense", Type = GlAccountType.Expense, Currency = "USD",
                    IsActive = true, IsPostable = true },
                new GlAccount { Id = payableAccountId, CompanyId = companyId, Code = "2100",
                    Name = "Commitment payable", Type = GlAccountType.Liability, Currency = "USD",
                    IsActive = true, IsPostable = true });
        }
        var commitment = new Commitment { Id = commitmentId, CompanyId = companyId,
            FundCentreId = fundCentreId, PurchaseOrderId = purchaseOrderId, Amount = 100m,
            RealisedAmount = 0m, Status = CommitmentStatus.Active, CommittedDate = new DateTime(2026, 1, 1) };
        seed.Commitments.Add(commitment);
        seed.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
        {
            CompanyId = companyId, CommitmentId = commitmentId, Sequence = 1,
            EventType = "Created", AmountDelta = 100m, RealisedAmountDelta = 0m,
            OutstandingAmount = 100m, Reason = "Approved PO commitment",
            SourceReference = "PO-COMMITMENT-001", ActorId = actorId,
            OccurredAtUtc = new DateTime(2026, 1, 1)
        });
        await seed.SaveChangesAsync();
        if (sequence > 1)
        {
            commitment.RealisedAmount = 10m;
            await seed.SaveChangesAsync();
            var invoiceSourceReference = includeLinkedInvoice
                ? $"AP:INV-COMMITMENT:{invoiceId:D}"
                : sourceReference;
            if (includeLinkedInvoice)
            {
                var originalAmount = 10m;
                var postedAmount = corruptLinkedJournal && !reverseLinkedInvoice ? 9m : originalAmount;
                var originalJournal = new JournalEntry
                {
                    Id = originalJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "AP-COMMITMENT-001", Reference = "INV-COMMITMENT",
                    EntryDate = new DateTime(2026, 1, 5), Source = JournalSource.AP,
                    Status = reverseLinkedInvoice ? JournalStatus.Reversed : JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new JournalLine { GlAccountId = expenseAccountId, FundCentreId = fundCentreId,
                            Debit = postedAmount, BaseDebit = postedAmount, Currency = "USD", ExchangeRate = 1m },
                        new JournalLine { GlAccountId = payableAccountId, Credit = postedAmount,
                            BaseCredit = postedAmount, Currency = "USD", ExchangeRate = 1m }
                    }
                };
                seed.JournalEntries.Add(originalJournal);
                if (reverseLinkedInvoice)
                {
                    var reversalAmount = corruptLinkedJournal ? 9m : originalAmount;
                    seed.JournalEntries.Add(new JournalEntry
                    {
                        Id = reversalJournalId, CompanyId = companyId, PeriodId = periodId,
                        EntryNo = "AP-COMMITMENT-REVERSAL", Reference = "INV-COMMITMENT",
                        EntryDate = new DateTime(2026, 1, 20), Source = JournalSource.AP,
                        Status = JournalStatus.Posted, ReversalOfId = originalJournalId,
                        Lines = new List<JournalLine>
                        {
                            new JournalLine { GlAccountId = expenseAccountId, FundCentreId = fundCentreId,
                                Credit = reversalAmount, BaseCredit = reversalAmount, Currency = "USD", ExchangeRate = 1m },
                            new JournalLine { GlAccountId = payableAccountId, Debit = reversalAmount,
                                BaseDebit = reversalAmount, Currency = "USD", ExchangeRate = 1m }
                        }
                    });
                }
                seed.ApInvoices.Add(new ApInvoice
                {
                    Id = invoiceId, CompanyId = companyId, SupplierId = supplierId,
                    InvoiceNo = "INV-COMMITMENT", InvoiceDate = new DateTime(2026, 1, 5),
                    DueDate = new DateTime(2026, 2, 5), Currency = "USD", ExchangeRate = 1m,
                    Subtotal = originalAmount, Total = originalAmount,
                    Outstanding = reverseLinkedInvoice ? 0m : originalAmount,
                    Status = reverseLinkedInvoice ? InvoiceStatus.Cancelled : InvoiceStatus.Posted,
                    JournalEntryId = originalJournalId,
                    ReversalJournalEntryId = reverseLinkedInvoice ? reversalJournalId : null,
                    ReversedAtUtc = reverseLinkedInvoice ? new DateTime(2026, 1, 20, 12, 0, 0, DateTimeKind.Utc) : null,
                    ReversedBy = reverseLinkedInvoice ? actorId : null,
                    ReversalReason = reverseLinkedInvoice ? "Commitment invoice reversal" : null,
                    FundCentreId = fundCentreId, CommitmentId = commitmentId,
                    PurchaseOrderId = purchaseOrderId
                });
            }
            seed.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
            {
                CompanyId = companyId, CommitmentId = commitmentId, Sequence = 2,
                EventType = "Realised", AmountDelta = 0m, RealisedAmountDelta = 10m,
                OutstandingAmount = 90m, Reason = "Commitment realisation source validation",
                SourceReference = invoiceSourceReference, ActorId = actorId,
                OccurredAtUtc = new DateTime(2026, 1, 1, 0, 5, 0, DateTimeKind.Utc)
            });
            // Persist the realisation before the reversal so the append-only database guard
            // observes each consecutive sequence against the aggregate state for that event.
            await seed.SaveChangesAsync();
            if (includeLinkedInvoice && reverseLinkedInvoice)
            {
                commitment.RealisedAmount = 0m;
                // Persist the aggregate before inserting the guarded reversal: EF may
                // otherwise order the ledger insert before the aggregate update.
                await seed.SaveChangesAsync();
                seed.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
                {
                    CompanyId = companyId, CommitmentId = commitmentId, Sequence = 3,
                    EventType = "RealisationReversed", AmountDelta = 0m, RealisedAmountDelta = -10m,
                    OutstandingAmount = 100m, Reason = "Commitment realisation reversal",
                    SourceReference = invoiceSourceReference, ActorId = actorId,
                    OccurredAtUtc = new DateTime(2026, 1, 20, 12, 5, 0, DateTimeKind.Utc)
                });
                await seed.SaveChangesAsync();
            }
        }
        return (tenantId, companyId, actorId, commitmentId);
    }
}
