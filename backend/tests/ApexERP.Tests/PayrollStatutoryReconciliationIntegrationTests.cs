using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class PayrollStatutoryReconciliationIntegrationTests
{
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
                EntryNo = "PAYROLL-202603-USD", EntryDate = new DateTime(2026, 3, 31),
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

        var reconciled = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 3, 31), Guid.NewGuid());
        Assert.Equal("Reconciled", reconciled.Status);
        Assert.Equal(193m, reconciled.SubledgerTotal);
        Assert.Equal(193m, reconciled.GlTotal);
        Assert.Equal(0m, reconciled.Difference);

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
                EntryNo = "PAYROLL-202604-USD", EntryDate = new DateTime(2026, 4, 30),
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

        var result = await service.RunAsync(
            companyId, "PayrollStatutory", new DateTime(2026, 4, 30), Guid.NewGuid());
        Assert.Equal("Reconciled", result.Status);
        Assert.Equal(0m, result.SubledgerTotal);
        Assert.Equal(0m, result.GlTotal);
        Assert.Equal(0m, result.Difference);
    }
}
