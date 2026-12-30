using System.Security.Claims;
using ApexERP.Application.Services;
using ApexERP.API.Controllers;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class CashBankAccountBalanceIntegrationTests
{
    [PostgresFact]
    public async Task Manual_bank_journal_can_be_registered_once_with_bank_statement_signs()
    {
        await using var database = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlId = Guid.NewGuid();
        var offsetGlId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = database.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Manual bank registration company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2027, 1, 1),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = bankGlId, CompanyId = companyId, Code = "1000", Name = "Main bank",
                    Type = GlAccountType.Asset, Currency = "USD", IsActive = true,
                    IsPostable = true, IsBankAccount = true
                },
                new GlAccount
                {
                    Id = offsetGlId, CompanyId = companyId, Code = "2100", Name = "Tax control",
                    Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true
                });
            seed.BankAccounts.Add(new BankAccount
            {
                Id = bankAccountId, CompanyId = companyId, Name = "Main USD Bank",
                AccountNo = "REGISTER-001", BankName = "Test Bank", Currency = "USD",
                GlAccountId = bankGlId
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = journalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "TAX-MANUAL-001", Reference = "PAYROLL-STATUTORY:1234567890ABCDEF1234567890ABCDEF:ZIMRA",
                EntryDate = date, Source = JournalSource.Manual, Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = offsetGlId, Debit = 25m, BaseDebit = 25m, Currency = "USD", ExchangeRate = 1m, Narrative = "Clear statutory tax liability" },
                    new() { GlAccountId = bankGlId, Credit = 25m, BaseCredit = 25m, Currency = "USD", ExchangeRate = 1m, Narrative = "Bank payment" }
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var context = database.NewContext(companyId);
        var controller = new CashBankController(context,
            new GlPostingService(context, new AuditService(context), new JournalControlOptions()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("company_id", companyId.ToString()),
                    new Claim("sub", Guid.NewGuid().ToString())
                }, "integration-test"))
            }
        };

        var eligible = await controller.GetEligibleBankJournals(bankAccountId, CancellationToken.None);
        var eligibleOk = Assert.IsType<OkObjectResult>(eligible);
        var candidates = ((System.Collections.IEnumerable)eligibleOk.Value!).Cast<object>().ToList();
        Assert.Single(candidates);

        var registered = await controller.RegisterTransactionFromJournal(
            bankAccountId, new RegisterBankTransactionFromJournalRequest(journalId, "ZIMRA-BANK-REF-001"),
            CancellationToken.None);
        var registeredOk = Assert.IsType<OkObjectResult>(registered);
        var bankTransaction = Assert.IsType<BankTransaction>(registeredOk.Value);
        Assert.Equal(journalId, bankTransaction.JournalEntryId);
        Assert.Equal(25m, bankTransaction.Debit);
        Assert.Equal(0m, bankTransaction.Credit);
        Assert.False(bankTransaction.IsReconciled);
        Assert.Equal("ZIMRA-BANK-REF-001", bankTransaction.Reference);

        var duplicate = await controller.RegisterTransactionFromJournal(
            bankAccountId, new RegisterBankTransactionFromJournalRequest(journalId, "ZIMRA-BANK-REF-001"),
            CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(duplicate);
    }

    [PostgresFact]
    public async Task Bank_register_balance_is_derived_from_posted_and_reversed_ledger_journals()
    {
        await using var database = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var bankGlId = Guid.NewGuid();
        var offsetGlId = Guid.NewGuid();
        var pettyCashGlId = Guid.NewGuid();
        var bankRegisterId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var receiptJournalId = Guid.NewGuid();
        var reversedPaymentJournalId = Guid.NewGuid();
        var reversalJournalId = Guid.NewGuid();
        var draftJournalId = Guid.NewGuid();
        var pettyCashJournalId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        await using var context = database.NewContext(companyId, tenantId: tenantId);
        context.CustomerOrganisations.Add(new CustomerOrganisation
        {
            Id = tenantId, Name = "Bank balance test tenant", IsActive = true
        });
        context.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId, Name = "Bank balance test company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        context.AccountingPeriods.Add(new AccountingPeriod
        {
            Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
            StartDate = date, EndDate = date.AddDays(30), Status = PeriodStatus.Open
        });
        context.GlAccounts.AddRange(
            new GlAccount
            {
                Id = bankGlId, CompanyId = companyId, Code = "1100", Name = "Operating bank",
                Type = GlAccountType.Asset, Currency = "USD", IsActive = true,
                IsPostable = true, IsBankAccount = true
            },
            new GlAccount
            {
                Id = pettyCashGlId, CompanyId = companyId, Code = "1020", Name = "Petty cash",
                Type = GlAccountType.Asset, Currency = "USD", IsActive = true,
                IsPostable = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
            },
            new GlAccount
            {
                Id = offsetGlId, CompanyId = companyId, Code = "1200", Name = "Offset account",
                Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true
            });
        context.BankAccounts.Add(new BankAccount
        {
            Id = bankRegisterId, CompanyId = companyId, Name = "Operating bank",
            AccountNo = "BALANCE-001", BankName = "Test Bank", Currency = "USD",
            GlAccountId = bankGlId, CurrentBalance = 999m
        });
        context.JournalEntries.AddRange(
            new JournalEntry
            {
                Id = receiptJournalId, CompanyId = companyId, EntryNo = "AR-RECEIPT-1",
                EntryDate = date, PeriodId = periodId, Source = JournalSource.AR,
                Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = bankGlId, Debit = 80m, BaseDebit = 80m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = offsetGlId, Credit = 80m, BaseCredit = 80m, Currency = "USD", ExchangeRate = 1m }
                }
            },
            new JournalEntry
            {
                Id = reversedPaymentJournalId, CompanyId = companyId, EntryNo = "AP-PAYMENT-REVERSED",
                EntryDate = date.AddDays(1), PeriodId = periodId, Source = JournalSource.AP,
                Status = JournalStatus.Reversed,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = offsetGlId, Debit = 20m, BaseDebit = 20m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = bankGlId, Credit = 20m, BaseCredit = 20m, Currency = "USD", ExchangeRate = 1m }
                }
            },
            new JournalEntry
            {
                Id = reversalJournalId, CompanyId = companyId, EntryNo = "AP-PAYMENT-REVERSAL",
                EntryDate = date.AddDays(2), PeriodId = periodId, Source = JournalSource.AP,
                Status = JournalStatus.Posted, ReversalOfId = reversedPaymentJournalId,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = bankGlId, Debit = 20m, BaseDebit = 20m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = offsetGlId, Credit = 20m, BaseCredit = 20m, Currency = "USD", ExchangeRate = 1m }
                }
            },
            new JournalEntry
            {
                Id = draftJournalId, CompanyId = companyId, EntryNo = "DRAFT-EXCLUDED",
                EntryDate = date.AddDays(3), PeriodId = periodId, Source = JournalSource.Manual,
                Status = JournalStatus.Draft,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = bankGlId, Debit = 500m, BaseDebit = 500m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = offsetGlId, Credit = 500m, BaseCredit = 500m, Currency = "USD", ExchangeRate = 1m }
                }
            },
            new JournalEntry
            {
                Id = pettyCashJournalId, CompanyId = companyId, EntryNo = "PETTY-CASH-OPENING",
                EntryDate = date.AddDays(4), PeriodId = periodId, Source = JournalSource.Manual,
                Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = pettyCashGlId, Debit = 15m, BaseDebit = 15m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = offsetGlId, Credit = 15m, BaseCredit = 15m, Currency = "USD", ExchangeRate = 1m }
                }
            });
        await context.SaveChangesAsync();

        var controller = new CashBankController(context,
            new GlPostingService(context, new AuditService(context), new JournalControlOptions()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("company_id", companyId.ToString())
                }, "integration-test"))
            }
        };

        var response = await controller.GetAccounts(CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(response);
        var accounts = Assert.IsAssignableFrom<List<BankAccount>>(ok.Value);
        var account = Assert.Single(accounts);
        Assert.Equal(bankRegisterId, account.Id);
        Assert.Equal(80m, account.CurrentBalance);

        var dashboardCash = await DashboardService.GetCashBalanceAsync(context, companyId, date.AddDays(5));
        Assert.Equal(95m, dashboardCash);
    }
    [PostgresFact]
    public async Task Bank_account_creation_uses_a_transaction_and_serializes_one_register_per_gl_account()
    {
        await using var database = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var bankGlId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        await using (var seed = database.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Bank account creation company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = bankGlId, CompanyId = companyId, Code = "1000", Name = "Operating bank",
                Type = GlAccountType.Asset, Currency = "USD", IsActive = true,
                IsPostable = true, IsBankAccount = true
            });
            await seed.SaveChangesAsync();
        }

        await using var context = database.NewContext(companyId, userId);
        var controller = new CashBankController(context, null!);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("company_id", companyId.ToString()),
                    new Claim("sub", userId.ToString())
                }, "integration-test"))
            }
        };

        var request = new BankAccount
        {
            Name = "Operating USD",
            AccountNo = "BANK-CREATE-001",
            BankName = "Test Bank",
            Currency = "usd",
            GlAccountId = bankGlId
        };
        var created = await controller.CreateAccount(request, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(created);
        var saved = Assert.IsType<BankAccount>(ok.Value);
        Assert.Equal("USD", saved.Currency);
        Assert.Equal(companyId, saved.CompanyId);

        var duplicate = await controller.CreateAccount(new BankAccount
        {
            Name = "Duplicate register",
            AccountNo = "BANK-CREATE-002",
            BankName = "Test Bank",
            Currency = "USD",
            GlAccountId = bankGlId
        }, CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(duplicate);
        Assert.Single(await context.BankAccounts.Where(x => x.CompanyId == companyId).ToListAsync());
    }

}
