using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class RealisedFxSettlementIntegrationTests
{
    [PostgresFact]
    public async Task Partial_and_final_AR_and_AP_settlements_post_balanced_realised_FX()
    {
        await using var db = await TestDb.CreateAsync();
        var company = Guid.NewGuid();
        var customer = Guid.NewGuid(); var supplier = Guid.NewGuid();
        var ar = Guid.NewGuid(); var ap = Guid.NewGuid(); var bank = Guid.NewGuid();
        var income = Guid.NewGuid(); var expense = Guid.NewGuid(); var gain = Guid.NewGuid(); var loss = Guid.NewGuid();
        var ai = Guid.NewGuid(); var pi = Guid.NewGuid(); var aj = Guid.NewGuid(); var pj = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var period = Guid.NewGuid(); var date = new DateTime(2026, 12, 10);
        await using (var seed = db.NewContext(company))
        {
            seed.Companies.Add(new Company { Id = company, Name = "FX settlement", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = period, CompanyId = company, Year = 2026,
                PeriodNo = 12, StartDate = date.AddDays(-9), EndDate = date.AddDays(21), Status = PeriodStatus.Open });
            seed.Customers.Add(new Customer { Id = customer, CompanyId = company, Code = "C", Name = "Customer", Currency = "EUR", IsActive = true });
            seed.Suppliers.Add(new Supplier { Id = supplier, CompanyId = company, Code = "S", Name = "Supplier", Currency = "EUR", IsActive = true });
            seed.Projects.Add(new Project { Id = projectId, CompanyId = company, ProjectNo = "PRJ-FX",
                Name = "FX attribution project", ManagerId = Guid.NewGuid(), StartDate = date, Budget = 1000m });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = ar, CompanyId = company, Code = "1200", Name = "AR", Type = GlAccountType.Asset, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = ap, CompanyId = company, Code = "2100", Name = "AP", Type = GlAccountType.Liability, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = bank, CompanyId = company, Code = "1000", Name = "Bank", Type = GlAccountType.Asset, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = income, CompanyId = company, Code = "4000", Name = "Sales", Type = GlAccountType.Income, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = expense, CompanyId = company, Code = "5000", Name = "Expense", Type = GlAccountType.Expense, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = gain, CompanyId = company, Code = "4100", Name = "FX gain", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = loss, CompanyId = company, Code = "5100", Name = "FX loss", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.CompanySettings.AddRange(
                new CompanySetting { CompanyId = company, Key = "gl.fx.realisedGainAccountId", Value = gain.ToString() },
                new CompanySetting { CompanyId = company, Key = "gl.fx.realisedLossAccountId", Value = loss.ToString() });
            seed.ExchangeRates.Add(new ExchangeRate { CompanyId = company, FromCurrency = "EUR", ToCurrency = "USD",
                RateDate = date, Rate = 1.2m, RateSource = "test",
                SourceReference = "FX-REALIZED-TEST-001", ApprovedBy = Guid.NewGuid(),
                ApprovedAt = date.AddHours(12) });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = aj, CompanyId = company, PeriodId = period, EntryNo = "AR1", Reference = "AR1",
                    EntryDate = date, Source = JournalSource.AR, Status = JournalStatus.Posted, Lines = new List<JournalLine> {
                        new() { GlAccountId = ar, Debit = 100, BaseDebit = 100, Currency = "EUR", ExchangeRate = 1 },
                        new() { GlAccountId = income, Credit = 100, BaseCredit = 100, Currency = "EUR", ExchangeRate = 1 } } },
                new JournalEntry { Id = pj, CompanyId = company, PeriodId = period, EntryNo = "AP1", Reference = "AP1",
                    EntryDate = date, Source = JournalSource.AP, Status = JournalStatus.Posted, Lines = new List<JournalLine> {
                        new() { GlAccountId = expense, Debit = 100, BaseDebit = 100, Currency = "EUR", ExchangeRate = 1 },
                        new() { GlAccountId = ap, Credit = 100, BaseCredit = 100, Currency = "EUR", ExchangeRate = 1, Narrative = "AP: AP1", ProjectId = projectId } } });
            seed.ArInvoices.Add(new ArInvoice { Id = ai, CompanyId = company, CustomerId = customer, InvoiceNo = "AR1",
                InvoiceDate = date, DueDate = date, Currency = "EUR", ExchangeRate = 1, Subtotal = 100, Total = 100,
                Outstanding = 100, Status = InvoiceStatus.Posted, JournalEntryId = aj,
                Lines = new List<ArInvoiceLine> { new() { Description = "sale", Quantity = 1, UnitPrice = 100, LineSubtotal = 100, LineTotal = 100, GlAccountId = income } } });
            seed.ApInvoices.Add(new ApInvoice { Id = pi, CompanyId = company, SupplierId = supplier, InvoiceNo = "AP1",
                InvoiceDate = date, DueDate = date, Currency = "EUR", ExchangeRate = 1, Subtotal = 100, Total = 100,
                Outstanding = 100, Status = InvoiceStatus.Posted, JournalEntryId = pj, MatchStatus = "NotRequired",
                ProjectId = projectId,
                Lines = new List<ApInvoiceLine> { new() { Description = "purchase", Quantity = 1, UnitCost = 100, LineSubtotal = 100, LineTotal = 100, GlAccountId = expense } } });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(company);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var ars = new ArService(ctx, gl); var aps = new ApService(ctx, gl);
        // Source carrying values must agree with the invoice's original foreign amount and rate.
        // A mismatch would otherwise distort realised FX even when the exchange-rate field matches.
        await Assert.ThrowsAsync<InvalidOperationException>(() => FxSettlementPosting.OriginalCarryingAsync(
            ctx, company, ar, ai, true, 100m, 40m, 105m, date, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => FxSettlementPosting.OriginalCarryingAsync(
            ctx, company, ap, pi, false, 100m, 40m, 105m, date, CancellationToken.None));
        // A project-attributed source journal must not be settled after the AP
        // subledger header loses that project attribution.
        var sourceApInvoice = await ctx.ApInvoices.SingleAsync(x => x.Id == pi);
        sourceApInvoice.ProjectId = null;
        await ctx.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => aps.PayAndAllocateAsync(
            company, supplier, date, "EUR", 40m, PaymentMethod.BankTransfer,
            bank, ap, new Dictionary<Guid, decimal> { [pi] = 40m }));
        sourceApInvoice.ProjectId = projectId;
        await ctx.SaveChangesAsync();

        // First partial settlement uses the invoice-date rate; the final settlement
        // uses a later rate. The remaining carrying value must be released exactly once.
        await ars.ReceiveAndAllocateAsync(company, customer, date, "EUR", 40m, PaymentMethod.BankTransfer,
            "FX-AR-PARTIAL", bank, ar, new Dictionary<Guid, decimal> { [ai] = 40m });
        await aps.PayAndAllocateAsync(company, supplier, date, "EUR", 40m, PaymentMethod.BankTransfer,
            bank, ap, new Dictionary<Guid, decimal> { [pi] = 40m });
        await using (var rates = db.NewContext(company))
        {
            rates.ExchangeRates.Add(new ExchangeRate { CompanyId = company, FromCurrency = "EUR",
                ToCurrency = "USD", RateDate = date.AddDays(1), Rate = 1.3m,
                RateSource = "final settlement test rate", SourceReference = "FX-REALIZED-TEST-002",
                ApprovedBy = Guid.NewGuid(), ApprovedAt = date.AddDays(1).AddHours(12) });
            await rates.SaveChangesAsync();
        }
        await ars.ReceiveAndAllocateAsync(company, customer, date.AddDays(1), "EUR", 60m, PaymentMethod.BankTransfer,
            "FX-AR-FINAL", bank, ar, new Dictionary<Guid, decimal> { [ai] = 60m });
        await aps.PayAndAllocateAsync(company, supplier, date.AddDays(1), "EUR", 60m, PaymentMethod.BankTransfer,
            bank, ap, new Dictionary<Guid, decimal> { [pi] = 60m });
        Assert.Equal(0m, (await ctx.ArInvoices.SingleAsync(x => x.Id == ai)).Outstanding);
        Assert.Equal(0m, (await ctx.ApInvoices.SingleAsync(x => x.Id == pi)).Outstanding);
        var lines = await ctx.JournalLines.Where(x => x.JournalEntry!.CompanyId == company &&
            (x.GlAccountId == gain || x.GlAccountId == loss)).ToListAsync();
        Assert.Equal(26m, lines.Where(x => x.GlAccountId == gain).Sum(x => x.BaseCredit));
        Assert.Equal(26m, lines.Where(x => x.GlAccountId == loss).Sum(x => x.BaseDebit));
        Assert.Equal(4, lines.Count);
    }
}
