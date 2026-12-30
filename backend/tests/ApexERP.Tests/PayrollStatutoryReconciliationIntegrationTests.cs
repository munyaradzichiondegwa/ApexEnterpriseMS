using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class PayrollStatutoryReconciliationIntegrationTests
{
    [PostgresFact]
    public async Task Currency_configuration_guard_detects_draft_payroll_source_before_any_gl_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Draft payroll currency guard company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.PayrollRuns.Add(new PayrollRun
            {
                CompanyId = companyId, PeriodMonth = 3, PeriodYear = 2026,
                Currency = "USD", Status = PayrollRunStatus.Draft
            });
            await seed.SaveChangesAsync();
        }

        await using var verify = db.NewContext(companyId);
        Assert.True(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, companyId));
        Assert.Empty(await verify.JournalEntries.Where(x => x.CompanyId == companyId).ToListAsync());
    }

    [PostgresFact]
    public async Task Payroll_posting_preserves_department_fund_and_cost_centre_dimensions()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var employeeOneId = Guid.NewGuid();
        var employeeTwoId = Guid.NewGuid();
        var departmentOneId = Guid.NewGuid();
        var departmentTwoId = Guid.NewGuid();
        var fundOneId = Guid.NewGuid();
        var fundTwoId = Guid.NewGuid();
        var costOneId = Guid.NewGuid();
        var costTwoId = Guid.NewGuid();
        var salaryId = Guid.NewGuid();
        var employerNssaId = Guid.NewGuid();
        var payeId = Guid.NewGuid();
        var nssaId = Guid.NewGuid();
        var aidsId = Guid.NewGuid();
        var netPayId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Public sector payroll dimension tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Public sector payroll dimension company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsPublicSectorEntity = true, IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 3,
                StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31)
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = Guid.NewGuid(), CompanyId = companyId, Year = 2026, PeriodNo = 4,
                StartDate = new DateTime(2026, 4, 1), EndDate = new DateTime(2026, 4, 30)
            });
            seed.Employees.AddRange(
                new Employee { Id = employeeOneId, CompanyId = companyId, EmployeeNo = "PAY-DIM-01", FirstName = "One", LastName = "Employee", DepartmentId = departmentOneId, StartDate = new DateTime(2025, 1, 1), BasicSalary = 1000m, Currency = "USD", IsActive = true },
                new Employee { Id = employeeTwoId, CompanyId = companyId, EmployeeNo = "PAY-DIM-02", FirstName = "Two", LastName = "Employee", DepartmentId = departmentTwoId, StartDate = new DateTime(2025, 1, 1), BasicSalary = 500m, Currency = "USD", IsActive = true });
            seed.FundCentres.AddRange(
                new FundCentre { Id = fundOneId, CompanyId = companyId, Code = "VOTE-01", Name = "Vote one", Level = FundCentreLevel.Vote, FinancialYear = 2026, AppropriationAmount = 10000m },
                new FundCentre { Id = fundTwoId, CompanyId = companyId, Code = "VOTE-02", Name = "Vote two", Level = FundCentreLevel.Vote, FinancialYear = 2026, AppropriationAmount = 10000m });
            seed.CostCentres.AddRange(
                new CostCentre { Id = costOneId, CompanyId = companyId, Code = "CC-01", Name = "Department one", IsActive = true },
                new CostCentre { Id = costTwoId, CompanyId = companyId, Code = "CC-02", Name = "Department two", IsActive = true });
            seed.Departments.AddRange(
                new Department { Id = departmentOneId, CompanyId = companyId, Name = "Department one", IsActive = true, CostCentreId = costOneId, FundCentreId = fundOneId },
                new Department { Id = departmentTwoId, CompanyId = companyId, Name = "Department two", IsActive = true, CostCentreId = costTwoId, FundCentreId = fundTwoId });
            AddPayrollStatutoryConfiguration(seed, companyId);
            seed.GlAccounts.AddRange(
                new GlAccount { Id = salaryId, CompanyId = companyId, Code = "5000", Name = "Salaries", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = employerNssaId, CompanyId = companyId, Code = "5010", Name = "Employer NSSA", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = payeId, CompanyId = companyId, Code = "2100", Name = "PAYE", Type = GlAccountType.Liability, Currency = "USD", IsActive = true },
                new GlAccount { Id = nssaId, CompanyId = companyId, Code = "2110", Name = "NSSA", Type = GlAccountType.Liability, Currency = "USD", IsActive = true },
                new GlAccount { Id = aidsId, CompanyId = companyId, Code = "2120", Name = "AIDS levy", Type = GlAccountType.Liability, Currency = "USD", IsActive = true },
                new GlAccount { Id = netPayId, CompanyId = companyId, Code = "2130", Name = "Net pay", Type = GlAccountType.Liability, Currency = "USD", IsActive = true });

            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var payroll = new PayrollService(ctx, gl);
        var draft = await payroll.RunAsync(companyId, 3, 2026);
        var payrollRunId = draft.Run.Id;

        // Change a statutory input after draft calculation. Posting must fail until the
        // draft is recalculated, then preserve the original employee department dimensions.
        var employeeRate = await ctx.StatutoryRates.SingleAsync(x =>
            x.CompanyId == companyId && x.Code == "NSSA_EMPLOYEE" && x.Currency == "USD");
        employeeRate.RatePct = 5m;
        await ctx.SaveChangesAsync();
        var staleDraftError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            payroll.ApproveAndPostAsync(companyId, payrollRunId, Guid.NewGuid(),
                salaryId, employerNssaId, payeId, nssaId, aidsId, netPayId));
        Assert.Contains("changed after this draft was calculated", staleDraftError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await ctx.JournalEntries.Where(x => x.CompanyId == companyId).ToListAsync());

        await payroll.RecalculateDraftAsync(companyId, payrollRunId, null, Guid.NewGuid());
        var posted = await payroll.ApproveAndPostAsync(companyId, payrollRunId, Guid.NewGuid(),
            salaryId, employerNssaId, payeId, nssaId, aidsId, netPayId);

        Assert.Equal(PayrollRunStatus.Posted, posted.Status);
        var journal = await ctx.JournalEntries.Include(x => x.Lines).SingleAsync(x => x.Id == posted.JournalEntryId);
        var salaries = journal.Lines.Where(x => x.GlAccountId == salaryId).ToList();
        Assert.Equal(2, salaries.Count);
        Assert.Contains(salaries, x => x.FundCentreId == fundOneId && x.CostCentreId == costOneId && x.BaseDebit == 1000m);
        Assert.Contains(salaries, x => x.FundCentreId == fundTwoId && x.CostCentreId == costTwoId && x.BaseDebit == 500m);
        Assert.All(journal.Lines, line => Assert.True(line.FundCentreId.HasValue));
    }

    [PostgresFact]
    public async Task Concurrent_payroll_approval_posts_exactly_one_gl_journal_and_one_payroll_transition()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var salaryId = Guid.NewGuid();
        var employerNssaId = Guid.NewGuid();
        var payeId = Guid.NewGuid();
        var nssaId = Guid.NewGuid();
        var aidsId = Guid.NewGuid();
        var netPayId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Payroll tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Concurrent payroll posting company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 3,
                StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31),
                Status = PeriodStatus.Open
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "PAY-CONCURRENT-01",
                FirstName = "Concurrent", LastName = "Payroll", StartDate = new DateTime(2025, 1, 1),
                BasicSalary = 1000m, Currency = "USD", IsActive = true
            });
            AddPayrollStatutoryConfiguration(seed, companyId);
            seed.GlAccounts.AddRange(
                new GlAccount { Id = salaryId, CompanyId = companyId, Code = "5000", Name = "Salaries", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = employerNssaId, CompanyId = companyId, Code = "5010", Name = "Employer NSSA", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = payeId, CompanyId = companyId, Code = "2100", Name = "PAYE", Type = GlAccountType.Liability, Currency = "USD", IsActive = true },
                new GlAccount { Id = nssaId, CompanyId = companyId, Code = "2110", Name = "NSSA", Type = GlAccountType.Liability, Currency = "USD", IsActive = true },
                new GlAccount { Id = aidsId, CompanyId = companyId, Code = "2120", Name = "AIDS levy", Type = GlAccountType.Liability, Currency = "USD", IsActive = true },
                new GlAccount { Id = netPayId, CompanyId = companyId, Code = "2130", Name = "Net pay", Type = GlAccountType.Liability, Currency = "USD", IsActive = true });

            await seed.SaveChangesAsync();
        }

        Guid payrollRunId;
        await using (var runContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var runPayroll = new PayrollService(runContext,
                new GlPostingService(runContext, new AuditService(runContext), new JournalControlOptions()));
            payrollRunId = (await runPayroll.RunAsync(companyId, 3, 2026)).Run.Id;
        }

        async Task<(bool Succeeded, string? Error, Guid ActorId)> ApproveAsync()
        {
            var actorId = Guid.NewGuid();
            await using var context = db.NewContext(companyId, tenantId: tenantId);
            var payroll = new PayrollService(context,
                new GlPostingService(context, new AuditService(context), new JournalControlOptions()));
            try
            {
                await payroll.ApproveAndPostAsync(companyId, payrollRunId, actorId,
                    salaryId, employerNssaId, payeId, nssaId, aidsId, netPayId);
                return (true, null, actorId);
            }
            catch (InvalidOperationException exception)
            {
                return (false, exception.Message, actorId);
            }
        }

        var results = await Task.WhenAll(ApproveAsync(), ApproveAsync());
        Assert.True(results.Count(x => x.Succeeded) == 1,
            "Exactly one concurrent approval must post. Outcomes: " +
            string.Join(" | ", results.Select(x => x.Succeeded ? "posted" : x.Error)));

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var postedRun = await verify.PayrollRuns.SingleAsync(x => x.Id == payrollRunId);
        Assert.Equal(PayrollRunStatus.Posted, postedRun.Status);
        Assert.NotNull(postedRun.JournalEntryId);
        var postedJournal = await verify.JournalEntries.SingleAsync(x =>
            x.CompanyId == companyId && x.Source == JournalSource.Payroll &&
            x.Reference == "PAYROLL-202603-USD");
        Assert.Equal(postedRun.ApprovedBy, postedJournal.CreatedBy);
        var postingAudit = await verify.AuditLogs.SingleAsync(x =>
            x.CompanyId == companyId && x.EntityType == nameof(JournalEntry) &&
            x.EntityId == postedJournal.Id && x.Action == "Journal.Posted");
        Assert.Equal(postedRun.ApprovedBy, postingAudit.UserId);
        Assert.Contains(results.Where(x => x.Succeeded), x => x.ActorId == postedRun.ApprovedBy);
    }

    [PostgresFact]
    public async Task Payroll_statutory_bridge_reconciles_paye_nssa_and_aids_levy_to_exact_posted_liability_lines()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var payrollRunId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var salaryExpenseId = Guid.NewGuid();
        var employerNssaExpenseId = Guid.NewGuid();
        var payeId = Guid.NewGuid();
        var nssaId = Guid.NewGuid();
        var aidsId = Guid.NewGuid();
        var netPayId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Payroll statutory reconciliation company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 3,
                StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31)
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "EMP-STAT-01",
                FirstName = "Payroll", LastName = "Employee", StartDate = new DateTime(2025, 1, 1),
                BasicSalary = 1000m, Currency = "USD", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = salaryExpenseId, CompanyId = companyId, Code = "5000", Name = "Salaries", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = employerNssaExpenseId, CompanyId = companyId, Code = "5010", Name = "Employer NSSA", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = payeId, CompanyId = companyId, Code = "2100", Name = "PAYE payable", Type = GlAccountType.Liability, Currency = "USD", IsActive = true },
                new GlAccount { Id = nssaId, CompanyId = companyId, Code = "2110", Name = "NSSA payable", Type = GlAccountType.Liability, Currency = "USD", IsActive = true },
                new GlAccount { Id = aidsId, CompanyId = companyId, Code = "2120", Name = "AIDS Levy payable", Type = GlAccountType.Liability, Currency = "USD", IsActive = true },
                new GlAccount { Id = netPayId, CompanyId = companyId, Code = "2130", Name = "Net salaries payable", Type = GlAccountType.Liability, Currency = "USD", IsActive = true });

            seed.JournalEntries.Add(new JournalEntry
            {
                Id = journalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "PAYROLL-202603-USD", Reference = "PAYROLL-202603-USD", EntryDate = new DateTime(2026, 3, 31),
                Source = JournalSource.Payroll, Status = JournalStatus.Posted
            });
            seed.PayrollRuns.Add(new PayrollRun
            {
                Id = payrollRunId, CompanyId = companyId, PeriodMonth = 3, PeriodYear = 2026,
                Currency = "USD", Status = PayrollRunStatus.Posted, JournalEntryId = journalId,
                Lines = new List<PayrollLine>
                {
                    new()
                    {
                        Id = Guid.NewGuid(), EmployeeId = employeeId, BasicPay = 1000m, Allowances = 0m,
                        GrossPay = 1000m, Paye = 100m, NssaEmployee = 45m, NssaEmployer = 45m,
                        AidsLevy = 3m, OtherDeductions = 0m, NetPay = 852m
                    }
                }
            });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journalId, GlAccountId = salaryExpenseId, Debit = 1000m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 1000m, Narrative = "Gross salaries expense" },
                new JournalLine { JournalEntryId = journalId, GlAccountId = employerNssaExpenseId, Debit = 45m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 45m, Narrative = "NSSA employer contribution expense" },
                new JournalLine { JournalEntryId = journalId, GlAccountId = payeId, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 100m, Narrative = "PAYE payable to ZIMRA" },
                new JournalLine { JournalEntryId = journalId, GlAccountId = nssaId, Credit = 90m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 90m, Narrative = "NSSA payable (employee + employer)" },
                new JournalLine { JournalEntryId = journalId, GlAccountId = aidsId, Credit = 3m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 3m, Narrative = "AIDS Levy payable" },
                new JournalLine { JournalEntryId = journalId, GlAccountId = netPayId, Credit = 852m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 852m, Narrative = "Net salaries payable to employees" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, governance, settings, audit);

        await AddAcceptedFilingEvidenceAsync(context, companyId, payrollRunId, 2026, 3,
            1000m, 100m, 45m, 45m, 3m);
        var reconciled = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 3, 31), Guid.NewGuid());
        Assert.True(reconciled.Status == "Reconciled", reconciled.Explanation);
        Assert.Equal(193m, reconciled.SubledgerTotal);
        Assert.Equal(193m, reconciled.GlTotal);
        Assert.Equal(0m, reconciled.Difference);

        // A prepared return without filed evidence must block statutory reconciliation.
        var filingId = Guid.NewGuid();
        context.AuditLogs.Add(new AuditLogEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, Module = "Payroll",
            EntityType = "PayrollStatutoryReturn", EntityId = filingId,
            Action = "PayrollStatutoryReturn.Prepared", Timestamp = new DateTime(2026, 3, 31, 9, 0, 0, DateTimeKind.Utc),
            AfterValueJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                FilingId = filingId, CompanyId = companyId, TaxpayerTin = "TIN-TEST",
                Year = 2026, Month = 3, Currency = "USD", EmployeeCount = 1, GrossPayroll = 1000m,
                Paye = 100m, NssaEmployee = 45m, NssaEmployer = 45m, AidsLevy = 3m,
                TotalLiability = 193m, YtdGrossPayroll = 1000m, YtdPaye = 100m,
                YtdNssaEmployee = 45m, YtdNssaEmployer = 45m, YtdAidsLevy = 3m,
                YtdTotalLiability = 193m, PayrollRunIds = new[] { payrollRunId },
                PreparedAtUtc = new DateTime(2026, 3, 31, 9, 0, 0, DateTimeKind.Utc),
                SnapshotHash = "test-snapshot-hash"
            })
        });
        await context.SaveChangesAsync();
        var missingFilingEvidence = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 3, 31), Guid.NewGuid());
        Assert.Equal("Unreconciled", missingFilingEvidence.Status);
        Assert.Equal(193m, missingFilingEvidence.SubledgerTotal);
        Assert.Equal(193m, missingFilingEvidence.GlTotal);

        foreach (var agency in new[] { "ZIMRA", "NSSA" })
        {
            context.AuditLogs.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(), CompanyId = companyId, Module = "Payroll",
                EntityType = "PayrollStatutoryReturn", EntityId = filingId,
                Action = "PayrollStatutoryReturn.Submitted", Timestamp = new DateTime(2026, 3, 31, 10, 0, 0, DateTimeKind.Utc),
                AfterValueJson = System.Text.Json.JsonSerializer.Serialize(new { Agency = agency, SubmittedAt = new DateTime(2026, 3, 31, 10, 0, 0, DateTimeKind.Utc), SubmissionReference = $"SUB-{agency}-001", EvidenceReference = $"evidence/submission/{agency}" })
            });
            context.AuditLogs.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(), CompanyId = companyId, Module = "Payroll",
                EntityType = "PayrollStatutoryReturn", EntityId = filingId,
                Action = "PayrollStatutoryReturn.Acknowledged", Timestamp = new DateTime(2026, 3, 31, 11, 0, 0, DateTimeKind.Utc),
                AfterValueJson = System.Text.Json.JsonSerializer.Serialize(new { Agency = agency, Accepted = true, AcknowledgedAt = new DateTime(2026, 3, 31, 11, 0, 0, DateTimeKind.Utc), AcknowledgementReference = $"ACK-{agency}-001", EvidenceReference = $"evidence/acknowledgement/{agency}" })
            });
        }
        await context.SaveChangesAsync();
        var filedAndAcknowledged = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 3, 31), Guid.NewGuid());
        Assert.Equal("Reconciled", filedAndAcknowledged.Status);
        Assert.Equal(193m, filedAndAcknowledged.SubledgerTotal);
        Assert.Equal(193m, filedAndAcknowledged.GlTotal);

        // A payroll reversal is effective on its own journal date. The historical
        // March close must retain the liability; the April as-of view must net it to zero.
        var payrollReversal = await gl.ReverseAsync(companyId, journalId,
            new DateTime(2026, 4, 1), "Payroll statutory reversal acceptance.");
        Assert.Equal(journalId, payrollReversal.ReversalOfId);

        var beforeReversalDate = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 3, 31), Guid.NewGuid());
        Assert.Equal("Reconciled", beforeReversalDate.Status);
        Assert.Equal(193m, beforeReversalDate.SubledgerTotal);
        Assert.Equal(193m, beforeReversalDate.GlTotal);

        var onReversalDate = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 4, 1), Guid.NewGuid());
        Assert.Equal("Reconciled", onReversalDate.Status);
        Assert.Equal(0m, onReversalDate.SubledgerTotal);
        Assert.Equal(0m, onReversalDate.GlTotal);

        // Posted journal lines are immutable. Exact-reversal currency mismatch is
        // exercised by the project bridge's independent malformed-reversal fixture;
        // this statutory scenario verifies the valid posted reversal lifecycle above.

        // An evidenced payment above the immutable ZIMRA liability must block the close.
        context.AuditLogs.Add(new AuditLogEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, Module = "Payroll",
            EntityType = "PayrollStatutoryReturn", EntityId = filingId,
            Action = "PayrollStatutoryReturn.PaymentConfirmed",
            Timestamp = new DateTime(2026, 3, 31, 12, 0, 0, DateTimeKind.Utc),
            AfterValueJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                Agency = "ZIMRA", PaidAt = new DateTime(2026, 3, 31, 12, 0, 0, DateTimeKind.Utc),
                Amount = 104m, PaymentReference = "PAY-ZIMRA-OVER",
                EvidenceReference = "evidence/payment/zimra-over"
            })
        });
        await context.SaveChangesAsync();
        var overpaidReturn = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 4, 1), Guid.NewGuid());
        Assert.Equal("Unreconciled", overpaidReturn.Status);
        Assert.Equal(0m, overpaidReturn.SubledgerTotal);
        Assert.Equal(0m, overpaidReturn.GlTotal);

        // Posted journals are immutable. Introduce a separate, balanced posted adjustment
        // that reduces the PAYE liability by one unit instead of editing the original payroll journal.
        var adjustmentId = Guid.NewGuid();
        context.JournalEntries.Add(new JournalEntry
        {
            Id = adjustmentId, CompanyId = companyId, PeriodId = periodId,
            EntryNo = "PAYROLL-STATUTORY-ADJUSTMENT", EntryDate = new DateTime(2026, 3, 31),
            Source = JournalSource.Manual, Status = JournalStatus.Posted,
            Description = "Deliberate PAYE liability discrepancy fixture"
        });
        context.JournalLines.AddRange(
            new JournalLine { JournalEntryId = adjustmentId, GlAccountId = payeId, Debit = 1m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 1m, Narrative = "PAYE liability adjustment" },
            new JournalLine { JournalEntryId = adjustmentId, GlAccountId = netPayId, Credit = 1m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 1m, Narrative = "Offsetting net pay liability" });
        await context.SaveChangesAsync();

        var mismatch = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 3, 31), Guid.NewGuid());
        Assert.Equal("Unreconciled", mismatch.Status);
        Assert.Equal(193m, mismatch.SubledgerTotal);
        Assert.Equal(192m, mismatch.GlTotal);
        Assert.Equal(1m, mismatch.Difference);
    }

    [PostgresFact]
    public async Task Payroll_statutory_bridge_accepts_zero_tax_and_contribution_components_without_zero_value_journal_lines()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var payrollRunId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var salaryExpenseId = Guid.NewGuid();
        var netPayId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Zero statutory payroll reconciliation company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 4,
                StartDate = new DateTime(2026, 4, 1), EndDate = new DateTime(2026, 4, 30)
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "EMP-STAT-ZERO",
                FirstName = "Zero", LastName = "Deductions", StartDate = new DateTime(2025, 1, 1),
                BasicSalary = 1000m, Currency = "USD", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = salaryExpenseId, CompanyId = companyId, Code = "5000", Name = "Salaries", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = netPayId, CompanyId = companyId, Code = "2130", Name = "Net salaries payable", Type = GlAccountType.Liability, Currency = "USD", IsActive = true });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = journalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "PAYROLL-202604-USD", Reference = "PAYROLL-202604-USD", EntryDate = new DateTime(2026, 4, 30),
                Source = JournalSource.Payroll, Status = JournalStatus.Posted
            });
            seed.PayrollRuns.Add(new PayrollRun
            {
                Id = payrollRunId, CompanyId = companyId, PeriodMonth = 4, PeriodYear = 2026,
                Currency = "USD", Status = PayrollRunStatus.Posted, JournalEntryId = journalId,
                Lines = new List<PayrollLine>
                {
                    new()
                    {
                        Id = Guid.NewGuid(), EmployeeId = employeeId, BasicPay = 1000m, Allowances = 0m,
                        GrossPay = 1000m, Paye = 0m, NssaEmployee = 0m, NssaEmployer = 0m,
                        AidsLevy = 0m, OtherDeductions = 0m, NetPay = 1000m
                    }
                }
            });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journalId, GlAccountId = salaryExpenseId, Debit = 1000m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 1000m, Narrative = "Gross salaries expense" },
                new JournalLine { JournalEntryId = journalId, GlAccountId = netPayId, Credit = 1000m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 1000m, Narrative = "Net salaries payable to employees" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, governance, settings, audit);

        await AddAcceptedFilingEvidenceAsync(context, companyId, payrollRunId, 2026, 4,
            1000m, 0m, 0m, 0m, 0m);
        var result = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 4, 30), Guid.NewGuid());
        Assert.True(result.Status == "Reconciled", result.Explanation);
        Assert.Equal(0m, result.SubledgerTotal);
        Assert.Equal(0m, result.GlTotal);
        Assert.Equal(0m, result.Difference);
    }
    [PostgresFact]
    public async Task Payroll_statutory_bridge_rejects_balanced_source_journal_with_misclassified_payroll_cost()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var payrollRunId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var salaryExpenseId = Guid.NewGuid();
        var employerNssaExpenseId = Guid.NewGuid();
        var netPayId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Misclassified payroll journal company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 4,
                StartDate = new DateTime(2026, 4, 1), EndDate = new DateTime(2026, 4, 30)
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "EMP-STAT-MISMATCH",
                FirstName = "Misclassified", LastName = "Employee", StartDate = new DateTime(2025, 1, 1),
                BasicSalary = 1000m, Currency = "USD", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = salaryExpenseId, CompanyId = companyId, Code = "5000", Name = "Salaries", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = employerNssaExpenseId, CompanyId = companyId, Code = "5010", Name = "Employer NSSA", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = netPayId, CompanyId = companyId, Code = "2130", Name = "Net salaries payable", Type = GlAccountType.Liability, Currency = "USD", IsActive = true });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = journalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "PAYROLL-202604-MISCLASSIFIED", Reference = "PAYROLL-202604-MISCLASSIFIED",
                EntryDate = new DateTime(2026, 4, 30), Source = JournalSource.Payroll,
                Status = JournalStatus.Posted
            });
            seed.PayrollRuns.Add(new PayrollRun
            {
                Id = payrollRunId, CompanyId = companyId, PeriodMonth = 4, PeriodYear = 2026,
                Currency = "USD", Status = PayrollRunStatus.Posted, JournalEntryId = journalId,
                Lines = new List<PayrollLine>
                {
                    new()
                    {
                        Id = Guid.NewGuid(), EmployeeId = employeeId, BasicPay = 1000m,
                        GrossPay = 1000m, Paye = 0m, NssaEmployee = 0m,
                        NssaEmployer = 0m, AidsLevy = 0m, NetPay = 1000m
                    }
                }
            });
            // The journal balances and statutory control balances are zero, but one unit
            // has been incorrectly classified as employer NSSA expense instead of salary.
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journalId, GlAccountId = salaryExpenseId, Debit = 999m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 999m, Narrative = "Gross salaries expense" },
                new JournalLine { JournalEntryId = journalId, GlAccountId = employerNssaExpenseId, Debit = 1m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 1m, Narrative = "NSSA employer contribution expense" },
                new JournalLine { JournalEntryId = journalId, GlAccountId = netPayId, Credit = 1000m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 1000m, Narrative = "Net salaries payable to employees" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, governance, settings, audit);
        await AddAcceptedFilingEvidenceAsync(context, companyId, payrollRunId, 2026, 4,
            1000m, 0m, 0m, 0m, 0m);

        var result = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 4, 30), Guid.NewGuid());
        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("statutory", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Payroll_calculation_fails_closed_when_approved_statutory_rate_ranges_overlap()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = companyId, Name = "Payroll test tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Overlapping statutory rate company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.Employees.Add(new Employee
            {
                CompanyId = companyId, EmployeeNo = "PAY-OVERLAP-01",
                FirstName = "Rate", LastName = "Overlap",
                StartDate = new DateTime(2025, 1, 1), BasicSalary = 1000m,
                Currency = "USD", IsActive = true
            });
            AddPayrollStatutoryConfiguration(seed, companyId);
            seed.StatutoryRates.Add(new StatutoryRate
            {
                CompanyId = companyId, Code = "NSSA_EMPLOYEE", RatePct = 5m,
                Ceiling = 1000m, Currency = "USD", EffectiveFrom = new DateTime(2026, 2, 1),
                CreatedBy = Guid.NewGuid(), ApprovedBy = Guid.NewGuid()
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: companyId);
        var payroll = new PayrollService(context,
            new GlPostingService(context, new AuditService(context), new JournalControlOptions()));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            payroll.RunAsync(companyId, 3, 2026));

        Assert.Contains("multiple approved USD statutory rates overlap", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await context.PayrollRuns.Where(x => x.CompanyId == companyId).ToListAsync());
    }

    [PostgresFact]
    public async Task PAYE_calculation_fails_closed_when_multiple_effective_schedules_overlap()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Overlapping PAYE schedule company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.PayeTaxBands.AddRange(
                new PayeTaxBand
                {
                    CompanyId = companyId, Currency = "USD", LowerBound = 0m, UpperBound = null,
                    Rate = 0.10m, Deduct = 0m, EffectiveFrom = new DateTime(2026, 1, 1)
                },
                new PayeTaxBand
                {
                    CompanyId = companyId, Currency = "USD", LowerBound = 0m, UpperBound = null,
                    Rate = 0.12m, Deduct = 0m, EffectiveFrom = new DateTime(2026, 2, 1)
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var payroll = new PayrollService(context, null!);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            payroll.CalculatePayeAsync(companyId, 1000m, new DateTime(2026, 3, 31), "USD"));
        Assert.Contains("Multiple approved PAYE band schedules overlap", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task PAYE_calculation_rejects_a_gross_amount_that_falls_between_tax_brackets()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "PAYE bracket gap company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.PayeTaxBands.AddRange(
                new PayeTaxBand
                {
                    CompanyId = companyId, Currency = "USD", LowerBound = 0m, UpperBound = 100m,
                    Rate = 0.10m, Deduct = 0m, EffectiveFrom = new DateTime(2026, 1, 1)
                },
                new PayeTaxBand
                {
                    CompanyId = companyId, Currency = "USD", LowerBound = 100.02m, UpperBound = null,
                    Rate = 0.20m, Deduct = 10m, EffectiveFrom = new DateTime(2026, 1, 1)
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var payroll = new PayrollService(context, null!);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            payroll.CalculatePayeAsync(companyId, 100.01m, new DateTime(2026, 3, 31), "USD"));
        Assert.Contains("no bracket covering gross pay", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static void AddPayrollStatutoryConfiguration(
        ApexERP.Infrastructure.Data.ApexErpDbContext context, Guid companyId)
    {
        var sourceId = Guid.NewGuid();
        context.PayeTaxBands.Add(new PayeTaxBand
        {
            CompanyId = companyId, LowerBound = 0m, UpperBound = null,
            Rate = 0.10m, Deduct = 0m, Currency = "USD",
            EffectiveFrom = new DateTime(2026, 1, 1)
        });
        context.StatutoryRates.AddRange(
            new StatutoryRate
            {
                CompanyId = companyId, Code = "NSSA_EMPLOYEE", RatePct = 4.5m,
                Ceiling = 1000m, Currency = "USD", EffectiveFrom = new DateTime(2026, 1, 1),
                CreatedBy = sourceId, ApprovedBy = Guid.NewGuid()
            },
            new StatutoryRate
            {
                CompanyId = companyId, Code = "NSSA_EMPLOYER", RatePct = 4.5m,
                Ceiling = 1000m, Currency = "USD", EffectiveFrom = new DateTime(2026, 1, 1),
                CreatedBy = sourceId, ApprovedBy = Guid.NewGuid()
            },
            new StatutoryRate
            {
                CompanyId = companyId, Code = "AIDS_LEVY", RatePct = 3m,
                Currency = "USD", EffectiveFrom = new DateTime(2026, 1, 1),
                CreatedBy = sourceId, ApprovedBy = Guid.NewGuid()
            });
    }

    private static async Task AddAcceptedFilingEvidenceAsync(
        ApexERP.Infrastructure.Data.ApexErpDbContext context, Guid companyId, Guid payrollRunId,
        int year, int month, decimal gross, decimal paye, decimal nssaEmployee,
        decimal nssaEmployer, decimal aidsLevy)
    {
        var filingId = Guid.NewGuid();
        var preparedAt = new DateTime(year, month, DateTime.DaysInMonth(year, month), 9, 0, 0, DateTimeKind.Utc);
        context.AuditLogs.Add(new AuditLogEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, Module = "Payroll",
            EntityType = "PayrollStatutoryReturn", EntityId = filingId,
            Action = "PayrollStatutoryReturn.Prepared", Timestamp = preparedAt,
            AfterValueJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                FilingId = filingId, CompanyId = companyId, TaxpayerTin = "TIN-TEST",
                Year = year, Month = month, Currency = "USD", EmployeeCount = 1,
                GrossPayroll = gross, Paye = paye, NssaEmployee = nssaEmployee,
                NssaEmployer = nssaEmployer, AidsLevy = aidsLevy,
                TotalLiability = paye + nssaEmployee + nssaEmployer + aidsLevy,
                YtdGrossPayroll = gross, YtdPaye = paye, YtdNssaEmployee = nssaEmployee,
                YtdNssaEmployer = nssaEmployer, YtdAidsLevy = aidsLevy,
                YtdTotalLiability = paye + nssaEmployee + nssaEmployer + aidsLevy,
                PayrollRunIds = new[] { payrollRunId }, PreparedAtUtc = preparedAt,
                SnapshotHash = "accepted-test-snapshot"
            })
        });
        foreach (var agency in new[] { "ZIMRA", "NSSA" })
        {
            var submittedAt = preparedAt.AddHours(1);
            var acknowledgedAt = preparedAt.AddHours(2);
            context.AuditLogs.AddRange(
                new AuditLogEntry
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, Module = "Payroll",
                    EntityType = "PayrollStatutoryReturn", EntityId = filingId,
                    Action = "PayrollStatutoryReturn.Submitted", Timestamp = submittedAt,
                    AfterValueJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        Agency = agency, SubmittedAt = submittedAt,
                        SubmissionReference = $"SUB-{agency}-{filingId:N}",
                        EvidenceReference = $"evidence/submission/{agency}/{filingId:N}"
                    })
                },
                new AuditLogEntry
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, Module = "Payroll",
                    EntityType = "PayrollStatutoryReturn", EntityId = filingId,
                    Action = "PayrollStatutoryReturn.Acknowledged", Timestamp = acknowledgedAt,
                    AfterValueJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        Agency = agency, Accepted = true, AcknowledgedAt = acknowledgedAt,
                        AcknowledgementReference = $"ACK-{agency}-{filingId:N}",
                        EvidenceReference = $"evidence/acknowledgement/{agency}/{filingId:N}"
                    })
                });
        }
        await context.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task Payroll_currency_defaults_to_company_functional_currency_not_usd()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = companyId, Name = "Payroll test tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Functional-currency payroll default company",
                BaseCurrency = "USD", FunctionalCurrency = "ZWG", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: companyId);
        var payroll = new PayrollService(context,
            new GlPostingService(context, new AuditService(context), new JournalControlOptions()));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            payroll.RunAsync(companyId, 3, 2026));

        Assert.Contains("ZWG", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await context.PayrollRuns.Where(x => x.CompanyId == companyId).ToListAsync());
    }

}
