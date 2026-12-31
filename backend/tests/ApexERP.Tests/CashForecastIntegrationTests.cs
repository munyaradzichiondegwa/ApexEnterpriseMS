using System.Text.Json;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class CashForecastIntegrationTests
{
    [PostgresFact]
    public async Task Forecast_opening_cash_uses_posted_base_currency_bank_control_balances()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var usdBankGlId = Guid.NewGuid();
        var eurBankGlId = Guid.NewGuid();
        var incomeGlId = Guid.NewGuid();
        var usdBankId = Guid.NewGuid();
        var eurBankId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Cash Forecast Test Tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId,
                TenantId = tenantId,
                Name = "Cash Forecast Currency Test",
                BaseCurrency = "EUR",
                FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId,
                CompanyId = companyId,
                Year = 2026,
                PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1),
                EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = usdBankGlId, CompanyId = companyId, Code = "1010", Name = "USD Bank", Type = GlAccountType.Asset, IsBankAccount = true },
                new GlAccount { Id = eurBankGlId, CompanyId = companyId, Code = "1020", Name = "EUR Bank", Type = GlAccountType.Asset, IsBankAccount = true },
                new GlAccount { Id = incomeGlId, CompanyId = companyId, Code = "4000", Name = "Opening Income", Type = GlAccountType.Income });
            seed.BankAccounts.AddRange(
                new BankAccount { Id = usdBankId, CompanyId = companyId, Name = "USD Account", AccountNo = "USD-001", BankName = "Test Bank", Currency = "USD", GlAccountId = usdBankGlId, CurrentBalance = 100m },
                new BankAccount { Id = eurBankId, CompanyId = companyId, Name = "EUR Account", AccountNo = "EUR-001", BankName = "Test Bank", Currency = "EUR", GlAccountId = eurBankGlId, CurrentBalance = 200m });

            var journal = new JournalEntry
            {
                CompanyId = companyId,
                PeriodId = periodId,
                EntryNo = "CASH-FORECAST-OPENING",
                EntryDate = new DateTime(2026, 12, 2),
                Source = JournalSource.Manual,
                Status = JournalStatus.Posted
            };
            seed.JournalEntries.Add(journal);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = usdBankGlId, Debit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m },
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = eurBankGlId, Debit = 200m, Currency = "EUR", ExchangeRate = 1.5m, BaseDebit = 300m },
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = incomeGlId, Credit = 400m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 400m });
            // A forecast dated 9 December includes the whole day, but not 10 December.
            var late = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "CASH-FORECAST-LATE",
                EntryDate = new DateTime(2026, 12, 9, 18, 30, 0),
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var nextDay = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "CASH-FORECAST-NEXT",
                EntryDate = new DateTime(2026, 12, 10),
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            seed.JournalEntries.AddRange(late, nextDay);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = late.Id, GlAccountId = usdBankGlId, Debit = 25m, BaseDebit = 25m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = late.Id, GlAccountId = incomeGlId, Credit = 25m, BaseCredit = 25m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = nextDay.Id, GlAccountId = usdBankGlId, Debit = 50m, BaseDebit = 50m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = nextDay.Id, GlAccountId = incomeGlId, Credit = 50m, BaseCredit = 50m, Currency = "USD", ExchangeRate = 1m });
            var customer = new Customer { CompanyId = companyId, Code = "FC-C", Name = "Forecast customer" };
            var supplier = new Supplier { CompanyId = companyId, Code = "FC-S", Name = "Forecast supplier" };
            seed.Customers.Add(customer);
            seed.Suppliers.Add(supplier);
            seed.ArInvoices.Add(new ArInvoice { CompanyId = companyId, CustomerId = customer.Id,
                InvoiceNo = "FUTURE-AR", InvoiceDate = new DateTime(2026, 12, 10), DueDate = new DateTime(2026, 12, 15),
                Outstanding = 100m, Total = 100m, Status = InvoiceStatus.Posted });
            seed.ApInvoices.Add(new ApInvoice { CompanyId = companyId, SupplierId = supplier.Id,
                InvoiceNo = "FUTURE-AP", InvoiceDate = new DateTime(2026, 12, 10), DueDate = new DateTime(2026, 12, 15),
                Outstanding = 200m, Total = 200m, Status = InvoiceStatus.Posted });
            // A stale outstanding amount on a paid invoice must not become a forecast flow.
            seed.ArInvoices.Add(new ArInvoice { CompanyId = companyId, CustomerId = customer.Id,
                InvoiceNo = "PAID-AR", InvoiceDate = new DateTime(2026, 12, 5), DueDate = new DateTime(2026, 12, 8),
                Outstanding = 100m, Total = 100m, ExchangeRate = 1m, Status = InvoiceStatus.Paid });
            seed.ApInvoices.Add(new ApInvoice { CompanyId = companyId, SupplierId = supplier.Id,
                InvoiceNo = "PAID-AP", InvoiceDate = new DateTime(2026, 12, 5), DueDate = new DateTime(2026, 12, 8),
                Outstanding = 200m, Total = 200m, ExchangeRate = 1m, Status = InvoiceStatus.Paid });
            seed.ArInvoices.Add(new ArInvoice { CompanyId = companyId, CustomerId = customer.Id,
                InvoiceNo = "OPEN-AR", InvoiceDate = new DateTime(2026, 12, 5), DueDate = new DateTime(2026, 12, 8),
                Outstanding = 40m, Total = 40m, ExchangeRate = 1.5m, Status = InvoiceStatus.Posted });
            seed.ApInvoices.Add(new ApInvoice { CompanyId = companyId, SupplierId = supplier.Id,
                InvoiceNo = "PARTIAL-AP", InvoiceDate = new DateTime(2026, 12, 5), DueDate = new DateTime(2026, 12, 8),
                Outstanding = 30m, Total = 50m, ExchangeRate = 2m, Status = InvoiceStatus.Partial });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new ReconciliationService(ctx, gl, governance, settings, audit);

        var result = await service.ForecastAsync(companyId, new DateTime(2026, 12, 9), 13);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result));

        Assert.Equal("USD", json.RootElement.GetProperty("Currency").GetString());
        Assert.Equal(425m, json.RootElement.GetProperty("OpeningCash").GetDecimal());
        var weeks = json.RootElement.GetProperty("Weeks").EnumerateArray().ToArray();
        Assert.Equal(60m, weeks[0].GetProperty("Inflow").GetDecimal());
        Assert.Equal(60m, weeks[0].GetProperty("Outflow").GetDecimal());
        foreach (var week in weeks.Skip(1))
        {
            Assert.Equal(0m, week.GetProperty("Inflow").GetDecimal());
            Assert.Equal(0m, week.GetProperty("Outflow").GetDecimal());
        }
    }
}
