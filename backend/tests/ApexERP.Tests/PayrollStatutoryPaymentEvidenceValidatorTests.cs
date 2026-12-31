using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class PayrollStatutoryPaymentEvidenceValidatorTests
{
    [PostgresFact]
    public async Task Zimra_payment_requires_exact_payroll_liability_bank_journal_and_certified_statement_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var payrollRunId = Guid.NewGuid();
        var payrollJournalId = Guid.NewGuid();
        var paymentJournalId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankTransactionId = Guid.NewGuid();
        var statementBatchId = Guid.NewGuid();
        var statementLineId = Guid.NewGuid();
        var filingId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);
        var currency = "USD";
        var salaryId = Guid.NewGuid();
        var employerNssaExpenseId = Guid.NewGuid();
        var payeId = Guid.NewGuid();
        var nssaId = Guid.NewGuid();
        var aidsId = Guid.NewGuid();
        var netPayId = Guid.NewGuid();
        var bankGlId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Statutory payment evidence company",
                BaseCurrency = currency, FunctionalCurrency = currency, IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                EndDate = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc)
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "EMP-TAX-001",
                FirstName = "Tax", LastName = "Evidence", StartDate = new DateTime(2025, 1, 1),
                BasicSalary = 1000m, Currency = currency, IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = salaryId, CompanyId = companyId, Code = "5000", Name = "Gross salaries expense", Type = GlAccountType.Expense, Currency = currency, IsActive = true, IsPostable = true },
                new GlAccount { Id = employerNssaExpenseId, CompanyId = companyId, Code = "5010", Name = "NSSA employer contribution expense", Type = GlAccountType.Expense, Currency = currency, IsActive = true, IsPostable = true },
                new GlAccount { Id = payeId, CompanyId = companyId, Code = "2100", Name = "PAYE payable", Type = GlAccountType.Liability, Currency = currency, IsActive = true, IsPostable = true },
                new GlAccount { Id = nssaId, CompanyId = companyId, Code = "2110", Name = "NSSA payable", Type = GlAccountType.Liability, Currency = currency, IsActive = true, IsPostable = true },
                new GlAccount { Id = aidsId, CompanyId = companyId, Code = "2120", Name = "AIDS Levy payable", Type = GlAccountType.Liability, Currency = currency, IsActive = true, IsPostable = true },
                new GlAccount { Id = netPayId, CompanyId = companyId, Code = "2130", Name = "Net salaries payable", Type = GlAccountType.Liability, Currency = currency, IsActive = true, IsPostable = true },
                new GlAccount { Id = bankGlId, CompanyId = companyId, Code = "1000", Name = "Main bank", Type = GlAccountType.Asset, Currency = currency, IsActive = true, IsPostable = true, IsBankAccount = true });

            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = payrollJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "PAYROLL-202612-USD", Reference = "PAYROLL-202612-USD",
                    EntryDate = date.Date, Source = JournalSource.Payroll, Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = salaryId, Debit = 1000m, Currency = currency, ExchangeRate = 1m, BaseDebit = 1000m, Narrative = "Gross salaries expense" },
                        new() { GlAccountId = employerNssaExpenseId, Debit = 45m, Currency = currency, ExchangeRate = 1m, BaseDebit = 45m, Narrative = "NSSA employer contribution expense" },
                        new() { GlAccountId = payeId, Credit = 100m, Currency = currency, ExchangeRate = 1m, BaseCredit = 100m, Narrative = "PAYE payable to ZIMRA" },
                        new() { GlAccountId = nssaId, Credit = 90m, Currency = currency, ExchangeRate = 1m, BaseCredit = 90m, Narrative = "NSSA payable (employee + employer)" },
                        new() { GlAccountId = aidsId, Credit = 3m, Currency = currency, ExchangeRate = 1m, BaseCredit = 3m, Narrative = "AIDS Levy payable" },
                        new() { GlAccountId = netPayId, Credit = 852m, Currency = currency, ExchangeRate = 1m, BaseCredit = 852m, Narrative = "Net salaries payable to employees" }
                    }
                },
                new JournalEntry
                {
                    Id = paymentJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "TAX-PAY-ZIMRA-001",
                    Reference = $"PAYROLL-STATUTORY:{filingId:N}:ZIMRA",
                    EntryDate = date.Date, Source = JournalSource.Manual, Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = payeId, Debit = 100m, Currency = currency, ExchangeRate = 1m, BaseDebit = 100m, Narrative = "Clear PAYE liability for statutory filing" },
                        new() { GlAccountId = aidsId, Debit = 3m, Currency = currency, ExchangeRate = 1m, BaseDebit = 3m, Narrative = "Clear AIDS Levy liability for statutory filing" },
                        new() { GlAccountId = bankGlId, Credit = 103m, Currency = currency, ExchangeRate = 1m, BaseCredit = 103m, Narrative = "ZIMRA statutory payment" }
                    }
                });

            seed.PayrollRuns.Add(new PayrollRun
            {
                Id = payrollRunId, CompanyId = companyId, PeriodMonth = 12, PeriodYear = 2026,
                Currency = currency, Status = PayrollRunStatus.Posted, JournalEntryId = payrollJournalId,
                Lines = new List<PayrollLine>
                {
                    new()
                    {
                        Id = Guid.NewGuid(), EmployeeId = employeeId, BasicPay = 1000m,
                        GrossPay = 1000m, Paye = 100m, NssaEmployee = 45m,
                        NssaEmployer = 45m, AidsLevy = 3m, OtherDeductions = 0m, NetPay = 852m
                    }
                }
            });
            seed.BankAccounts.Add(new BankAccount
            {
                Id = bankAccountId, CompanyId = companyId, Name = "Main USD Bank",
                AccountNo = "TEST-001", BankName = "Test Bank", Currency = currency,
                GlAccountId = bankGlId
            });
            seed.BankStatementImportBatches.Add(new BankStatementImportBatch
            {
                Id = statementBatchId, CompanyId = companyId, BankAccountId = bankAccountId,
                SourceInstitution = "Test Bank", SourceAccountReference = "TEST-001",
                StatementReference = "STATEMENT-2026-12", PeriodStart = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                PeriodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                OpeningBalance = 1000m, ClosingBalance = 897m, TotalDebits = 103m,
                TotalCredits = 0m, TransactionCount = 1, OriginalFileName = "statement.csv",
                MediaType = "text/csv", ParserVersion = "test-v1", Sha256 = new string('a', 64),
                ByteLength = 1, OriginalBytes = new byte[] { 1 }, UploadedBy = Guid.NewGuid(),
                UploadedAt = date.AddDays(-1), AuthenticationMethod = BankStatementOriginAuthenticationMethod.IndependentBankConfirmation,
                AuthenticationEvidenceReference = "bank-confirmation://test/001",
                AuthenticatedBy = Guid.NewGuid(), AuthenticatedAt = date.AddHours(-1),
                Status = BankStatementImportStatus.Certified, CompletenessCertifiedBy = Guid.NewGuid(),
                CompletenessCertifiedAt = date.AddMinutes(-30)
            });
            seed.BankStatementImportedTransactions.Add(new BankStatementImportedTransaction
            {
                Id = statementLineId, CompanyId = companyId, ImportBatchId = statementBatchId,
                BankAccountId = bankAccountId, ExternalTransactionId = "EXT-TAX-001",
                TransactionDate = date, Description = "ZIMRA statutory payment",
                Reference = "ZIMRA-PAY-001", Debit = 103m, Credit = 0m, Currency = currency,
                SourceLineNumber = 2, TransactionFingerprint = new string('b', 64),
                Status = BankStatementImportedTransactionStatus.Matched,
                MatchedBankTransactionId = bankTransactionId, MatchedBy = Guid.NewGuid(), MatchedAt = date
            });
            seed.BankTransactions.Add(new BankTransaction
            {
                Id = bankTransactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                TransactionDate = date, Description = "ZIMRA statutory payment",
                Debit = 103m, Credit = 0m, Reference = "ZIMRA-PAY-001", IsReconciled = true,
                JournalEntryId = paymentJournalId, MatchedStatementLineHash = statementLineId
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var valid = await PayrollStatutoryPaymentEvidenceValidator.ValidateAsync(
            context, companyId, filingId, new[] { payrollRunId }, currency, "ZIMRA",
            103m, date, "ZIMRA-PAY-001", bankTransactionId);
        Assert.True(valid.IsValid, valid.Error);
        Assert.Equal(paymentJournalId, valid.JournalEntryId);
        Assert.Equal(statementLineId, valid.StatementLineId);

        var wrongAmount = await PayrollStatutoryPaymentEvidenceValidator.ValidateAsync(
            context, companyId, filingId, new[] { payrollRunId }, currency, "ZIMRA",
            102m, date, "ZIMRA-PAY-001", bankTransactionId);
        Assert.False(wrongAmount.IsValid);

        // A draft reversal against the payroll liability source must be rejected while
        // the bank payment itself remains supported by its exact posted journal.
        context.JournalEntries.Add(new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, PeriodId = periodId,
            EntryNo = "PAYROLL-202612-USD-REV-DRAFT",
            Reference = "PAYROLL-202612-USD", EntryDate = date.Date,
            Source = JournalSource.Payroll, Status = JournalStatus.Draft,
            ReversalOfId = payrollJournalId
        });
        await context.SaveChangesAsync();
        var invalidPayrollSourceReversal = await PayrollStatutoryPaymentEvidenceValidator.ValidateAsync(
            context, companyId, filingId, new[] { payrollRunId }, currency, "ZIMRA",
            103m, date, "ZIMRA-PAY-001", bankTransactionId);
        Assert.False(invalidPayrollSourceReversal.IsValid);
        Assert.Contains("payroll liability source journal", invalidPayrollSourceReversal.Error!,
            StringComparison.OrdinalIgnoreCase);

        // A stray posted reversal pointer invalidates the bank outflow even if the
        // original journal has not been transitioned out of Posted status.
        var paymentReversalId = Guid.NewGuid();
        context.JournalEntries.Add(new JournalEntry
        {
            Id = paymentReversalId, CompanyId = companyId, PeriodId = periodId,
            EntryNo = "TAX-PAY-ZIMRA-001-REV-INVALID",
            Reference = $"PAYROLL-STATUTORY:{filingId:N}:ZIMRA",
            EntryDate = date.Date, Source = JournalSource.Manual,
            Status = JournalStatus.Posted, ReversalOfId = paymentJournalId
        });
        await context.SaveChangesAsync();
        var invalidReversal = await PayrollStatutoryPaymentEvidenceValidator.ValidateAsync(
            context, companyId, filingId, new[] { payrollRunId }, currency, "ZIMRA",
            103m, date, "ZIMRA-PAY-001", bankTransactionId);
        Assert.False(invalidReversal.IsValid);
        Assert.Contains("reversal", invalidReversal.Error!, StringComparison.OrdinalIgnoreCase);
    }
}
