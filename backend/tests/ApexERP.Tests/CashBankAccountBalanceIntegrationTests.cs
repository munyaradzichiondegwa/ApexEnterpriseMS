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
}
