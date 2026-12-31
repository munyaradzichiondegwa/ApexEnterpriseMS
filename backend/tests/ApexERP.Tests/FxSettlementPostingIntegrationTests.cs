using Microsoft.EntityFrameworkCore;
using ApexERP.Domain.Common;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class FxSettlementPostingIntegrationTests
{

    [Fact]
    public void Prior_settlement_lifecycle_rejects_draft_duplicate_and_non_exact_reversal_siblings()
    {
        var companyId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var controlAccountId = Guid.NewGuid();
        var original = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, Source = JournalSource.AP,
            Reference = "PAY-001", EntryDate = new DateTime(2026, 12, 10),
            Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new() { GlAccountId = expenseAccountId, Debit = 100m, BaseDebit = 120m, Currency = "USD", ExchangeRate = 1.2m },
                new() { GlAccountId = controlAccountId, Credit = 100m, BaseCredit = 120m, Currency = "USD", ExchangeRate = 1.2m }
            }
        };
        var settlementDate = new DateTime(2026, 12, 12);

        Assert.True(FxSettlementPosting.IsValidPriorSettlementLifecycle(
            original, Array.Empty<JournalEntry>(), settlementDate));

        var draftSibling = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, Source = JournalSource.AP,
            Reference = original.Reference, EntryDate = new DateTime(2026, 12, 11),
            Status = JournalStatus.Draft, ReversalOfId = original.Id
        };
        Assert.False(FxSettlementPosting.IsValidPriorSettlementLifecycle(
            original, new[] { draftSibling }, settlementDate));

        original.Status = JournalStatus.Reversed;
        var reversal = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, Source = original.Source,
            Reference = original.Reference, EntryDate = new DateTime(2026, 12, 11),
            Status = JournalStatus.Posted, ReversalOfId = original.Id,
            Lines = original.Lines.Select(line => new JournalLine
            {
                GlAccountId = line.GlAccountId, Debit = line.Credit, Credit = line.Debit,
                BaseDebit = line.BaseCredit, BaseCredit = line.BaseDebit,
                Currency = line.Currency, ExchangeRate = line.ExchangeRate
            }).ToList()
        };
        Assert.True(FxSettlementPosting.IsValidPriorSettlementLifecycle(
            original, new[] { reversal }, settlementDate));
        Assert.False(FxSettlementPosting.IsValidPriorSettlementLifecycle(
            original, new[] { reversal, draftSibling }, settlementDate));

        reversal.Lines.First().BaseCredit = 119m;
        Assert.False(FxSettlementPosting.IsValidPriorSettlementLifecycle(
            original, new[] { reversal }, settlementDate));
    }
    [PostgresFact]
    public async Task Rate_resolution_uses_effective_inverse_and_rejects_future_or_stale_rates()
    {
        await using var db = await TestDb.CreateAsync();
        var company = Guid.NewGuid();
        var date = new DateTime(2026, 12, 20);
        await using (var seed = db.NewContext(company))
        {
            seed.Companies.Add(new Company { Id = company, Name = "FX settlement",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.ExchangeRates.AddRange(
                new ExchangeRate { CompanyId = company, FromCurrency = "USD", ToCurrency = "EUR",
                    RateDate = date.AddDays(-1), Rate = 0.8m, RateSource = "test",
                    SourceReference = "FX-SETTLEMENT-TEST-001" },
                new ExchangeRate { CompanyId = company, FromCurrency = "EUR", ToCurrency = "USD",
                    RateDate = date.AddDays(1), Rate = 2m, RateSource = "future",
                    SourceReference = "FX-SETTLEMENT-FUTURE-001" });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(company);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FxSettlementPosting.RateAsync(ctx, company, "EUR", "USD", date, default));
        var unapproved = await ctx.ExchangeRates.SingleAsync(x =>
            x.CompanyId == company && x.FromCurrency == "USD" && x.ToCurrency == "EUR");
        unapproved.ApprovedBy = Guid.NewGuid();
        unapproved.ApprovedAt = date.AddHours(12);
        await ctx.SaveChangesAsync();
        Assert.Equal(1.25m, await FxSettlementPosting.RateAsync(ctx, company, "EUR", "USD", date, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FxSettlementPosting.RateAsync(ctx, company, "EUR", "USD", date.AddDays(9), default));
        Assert.Equal(1m, await FxSettlementPosting.RateAsync(ctx, company, "USD", "USD", date, default));
    }
    [PostgresFact]
    public async Task Shared_AR_control_revaluation_is_allocated_and_consumed_proportionally_per_invoice()
    {
        await using var db = await TestDb.CreateAsync();
        var company = Guid.NewGuid();
        var ar = Guid.NewGuid(); var income = Guid.NewGuid(); var bank = Guid.NewGuid();
        var ap = Guid.NewGuid(); var expense = Guid.NewGuid();
        var gain = Guid.NewGuid(); var loss = Guid.NewGuid();
        var customer = Guid.NewGuid(); var supplier = Guid.NewGuid(); var period = Guid.NewGuid();
        var firstInvoice = Guid.NewGuid(); var secondInvoice = Guid.NewGuid();
        var firstJournal = Guid.NewGuid(); var secondJournal = Guid.NewGuid();
        var firstApInvoice = Guid.NewGuid(); var secondApInvoice = Guid.NewGuid();
        var firstApJournal = Guid.NewGuid(); var secondApJournal = Guid.NewGuid();
        var invoiceDate = new DateTime(2026, 12, 10);
        var revaluationDate = new DateTime(2026, 12, 20);

        await using (var seed = db.NewContext(company))
        {
            seed.Companies.Add(new Company { Id = company, Name = "Shared FX control",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = period, CompanyId = company,
                Year = 2026, PeriodNo = 12, StartDate = invoiceDate.AddDays(-1),
                EndDate = revaluationDate.AddDays(12), Status = PeriodStatus.Open });
            seed.Customers.Add(new Customer { Id = customer, CompanyId = company, Code = "FX-C",
                Name = "FX customer", Currency = "EUR", IsActive = true });
            seed.Suppliers.Add(new Supplier { Id = supplier, CompanyId = company, Code = "FX-S",
                Name = "FX supplier", Currency = "EUR", IsActive = true });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = ar, CompanyId = company, Code = "1200", Name = "Trade receivables",
                    Type = GlAccountType.Asset, Currency = "EUR", IsActive = true, IsPostable = true, IsMonetary = true },
                new GlAccount { Id = income, CompanyId = company, Code = "4000", Name = "Sales",
                    Type = GlAccountType.Income, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = bank, CompanyId = company, Code = "1000", Name = "Bank",
                    Type = GlAccountType.Asset, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = ap, CompanyId = company, Code = "2100", Name = "Trade payables",
                    Type = GlAccountType.Liability, Currency = "EUR", IsActive = true, IsPostable = true, IsMonetary = true },
                new GlAccount { Id = expense, CompanyId = company, Code = "5000", Name = "Purchases",
                    Type = GlAccountType.Expense, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = gain, CompanyId = company, Code = "4100", Name = "FX gain",
                    Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = loss, CompanyId = company, Code = "5100", Name = "FX loss",
                    Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.ExchangeRates.Add(new ExchangeRate { CompanyId = company, FromCurrency = "EUR",
                ToCurrency = "USD", RateDate = revaluationDate, Rate = 1.2m, RateSource = "test",
                SourceReference = "FX-REVALUATION-TEST-001", ApprovedBy = Guid.NewGuid(),
                ApprovedAt = revaluationDate.AddHours(12) });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = firstJournal, CompanyId = company, PeriodId = period,
                    EntryNo = "AR-FX-1", Reference = "AR-FX-1", EntryDate = invoiceDate,
                    Source = JournalSource.AR, Status = JournalStatus.Posted, Lines = new List<JournalLine> {
                        new() { GlAccountId = ar, Debit = 100m, BaseDebit = 100m, Currency = "EUR", ExchangeRate = 1m, Narrative = "AR: AR-FX-1" },
                        new() { GlAccountId = income, Credit = 100m, BaseCredit = 100m, Currency = "EUR", ExchangeRate = 1m } } },
                new JournalEntry { Id = secondJournal, CompanyId = company, PeriodId = period,
                    EntryNo = "AR-FX-2", Reference = "AR-FX-2", EntryDate = invoiceDate,
                    Source = JournalSource.AR, Status = JournalStatus.Posted, Lines = new List<JournalLine> {
                        new() { GlAccountId = ar, Debit = 100m, BaseDebit = 100m, Currency = "EUR", ExchangeRate = 1m, Narrative = "AR: AR-FX-2" },
                        new() { GlAccountId = income, Credit = 100m, BaseCredit = 100m, Currency = "EUR", ExchangeRate = 1m } } },
                new JournalEntry { Id = firstApJournal, CompanyId = company, PeriodId = period,
                    EntryNo = "AP-FX-1", Reference = "AP-FX-1", EntryDate = invoiceDate,
                    Source = JournalSource.AP, Status = JournalStatus.Posted, Lines = new List<JournalLine> {
                        new() { GlAccountId = expense, Debit = 100m, BaseDebit = 100m, Currency = "EUR", ExchangeRate = 1m },
                        new() { GlAccountId = ap, Credit = 100m, BaseCredit = 100m, Currency = "EUR", ExchangeRate = 1m, Narrative = "AP: AP-FX-1" } } },
                new JournalEntry { Id = secondApJournal, CompanyId = company, PeriodId = period,
                    EntryNo = "AP-FX-2", Reference = "AP-FX-2", EntryDate = invoiceDate,
                    Source = JournalSource.AP, Status = JournalStatus.Posted, Lines = new List<JournalLine> {
                        new() { GlAccountId = expense, Debit = 100m, BaseDebit = 100m, Currency = "EUR", ExchangeRate = 1m },
                        new() { GlAccountId = ap, Credit = 100m, BaseCredit = 100m, Currency = "EUR", ExchangeRate = 1m, Narrative = "AP: AP-FX-2" } } });
            seed.ArInvoices.AddRange(
                new ArInvoice { Id = firstInvoice, CompanyId = company, CustomerId = customer,
                    InvoiceNo = "AR-FX-1", InvoiceDate = invoiceDate, DueDate = invoiceDate.AddDays(30),
                    Currency = "EUR", ExchangeRate = 1m, Subtotal = 100m, Total = 100m,
                    Outstanding = 100m, Status = InvoiceStatus.Posted, JournalEntryId = firstJournal,
                    Lines = new List<ArInvoiceLine> { new() { Description = "first sale", Quantity = 1m,
                        UnitPrice = 100m, LineSubtotal = 100m, LineTotal = 100m, GlAccountId = income } } },
                new ArInvoice { Id = secondInvoice, CompanyId = company, CustomerId = customer,
                    InvoiceNo = "AR-FX-2", InvoiceDate = invoiceDate, DueDate = invoiceDate.AddDays(30),
                    Currency = "EUR", ExchangeRate = 1m, Subtotal = 100m, Total = 100m,
                    Outstanding = 100m, Status = InvoiceStatus.Posted, JournalEntryId = secondJournal,
                    Lines = new List<ArInvoiceLine> { new() { Description = "second sale", Quantity = 1m,
                        UnitPrice = 100m, LineSubtotal = 100m, LineTotal = 100m, GlAccountId = income } } });
            seed.ApInvoices.AddRange(
                new ApInvoice { Id = firstApInvoice, CompanyId = company, SupplierId = supplier,
                    InvoiceNo = "AP-FX-1", InvoiceDate = invoiceDate, DueDate = invoiceDate.AddDays(30),
                    Currency = "EUR", ExchangeRate = 1m, Subtotal = 100m, Total = 100m,
                    Outstanding = 100m, Status = InvoiceStatus.Posted, JournalEntryId = firstApJournal, MatchStatus = "NotRequired",
                    Lines = new List<ApInvoiceLine> { new() { Description = "first purchase", Quantity = 1m,
                        UnitCost = 100m, LineSubtotal = 100m, LineTotal = 100m, GlAccountId = expense } } },
                new ApInvoice { Id = secondApInvoice, CompanyId = company, SupplierId = supplier,
                    InvoiceNo = "AP-FX-2", InvoiceDate = invoiceDate, DueDate = invoiceDate.AddDays(30),
                    Currency = "EUR", ExchangeRate = 1m, Subtotal = 100m, Total = 100m,
                    Outstanding = 100m, Status = InvoiceStatus.Posted, JournalEntryId = secondApJournal, MatchStatus = "NotRequired",
                    Lines = new List<ApInvoiceLine> { new() { Description = "second purchase", Quantity = 1m,
                        UnitCost = 100m, LineSubtotal = 100m, LineTotal = 100m, GlAccountId = expense } } });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(company);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var service = new FxRevaluationService(ctx, gl);
        var journal = await service.PostAsync(company, revaluationDate, gain, loss, Guid.NewGuid());
        await gl.ReverseAsync(company, journal.Id, revaluationDate.AddDays(1),
            "Reverse period-end revaluation before settlement", default, Guid.NewGuid());
        var reversedRelease = await FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ar,
            firstInvoice, true, "EUR", "USD", revaluationDate.AddDays(2), 100m, 50m, default);
        Assert.Equal(50m, reversedRelease);
        journal = await service.PostAsync(company, revaluationDate.AddDays(2), gain, loss, Guid.NewGuid());

        var allocatedLines = await ctx.JournalLines.Where(x => x.JournalEntryId == journal.Id &&
            x.GlAccountId == ar && x.Narrative!.Contains("ApexERP-FX-INV:")).ToListAsync();
        Assert.Equal(2, allocatedLines.Count);
        Assert.All(allocatedLines, x => Assert.Contains("ApexERP-FX-FOREIGN:100", x.Narrative));
        var apAllocatedLines = await ctx.JournalLines.Where(x => x.JournalEntryId == journal.Id &&
            x.GlAccountId == ap && x.Narrative!.Contains("ApexERP-FX-INV:")).ToListAsync();
        Assert.Equal(2, apAllocatedLines.Count);
        Assert.All(apAllocatedLines, x => Assert.Contains("ApexERP-FX-FOREIGN:100", x.Narrative));

        var reconciliationSettings = new SettingsService(ctx);
        await reconciliationSettings.SetAsync(company, "recon.ar.accounts", ar.ToString(), null);
        await reconciliationSettings.SetAsync(company, "recon.ap.accounts", ap.ToString(), null);
        var reconciliation = new ReconciliationService(ctx, gl, null!, reconciliationSettings, new AuditService(ctx));
        var arAfterRevaluation = await reconciliation.RunAsync(company, "AR",
            revaluationDate.AddDays(2), Guid.NewGuid());
        var apAfterRevaluation = await reconciliation.RunAsync(company, "AP",
            revaluationDate.AddDays(2), Guid.NewGuid());
        Assert.Equal("Reconciled", arAfterRevaluation.Status);
        Assert.Equal("Reconciled", apAfterRevaluation.Status);
        Assert.Equal(240m, arAfterRevaluation.SubledgerTotal);
        Assert.Equal(240m, arAfterRevaluation.GlTotal);
        Assert.Equal(240m, apAfterRevaluation.SubledgerTotal);
        Assert.Equal(240m, apAfterRevaluation.GlTotal);

        var apRelease = await FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ap,
            firstApInvoice, false, "EUR", "USD", revaluationDate.AddDays(3), 100m, 50m, default);
        Assert.Equal(60m, apRelease);
        var apCreditAdjustedRelease = await FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ap,
            secondApInvoice, false, "EUR", "USD", revaluationDate.AddDays(3), 75m, 75m, default);
        Assert.Equal(90m, apCreditAdjustedRelease);

        var firstRelease = await FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ar,
            firstInvoice, true, "EUR", "USD", revaluationDate.AddDays(3), 100m, 50m, default);
        Assert.Equal(60m, firstRelease);
        // A credit-note-adjusted residual balance consumes only its proportional
        // share of the invoice's period-end revaluation allocation.
        var creditAdjustedRelease = await FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ar,
            secondInvoice, true, "EUR", "USD", revaluationDate.AddDays(3), 75m, 75m, default);
        Assert.Equal(90m, creditAdjustedRelease);

        var arService = new ArService(ctx, gl);
        var receipt = await arService.ReceiveAndAllocateAsync(company, customer, revaluationDate.AddDays(3),
            "EUR", 100m, PaymentMethod.BankTransfer, "shared-control-settlement", bank, ar,
            new Dictionary<Guid, decimal> { [firstInvoice] = 50m, [secondInvoice] = 50m });
        Assert.NotNull(receipt.JournalEntryId);
        Assert.Equal(50m, (await ctx.ArInvoices.SingleAsync(x => x.Id == firstInvoice)).Outstanding);
        Assert.Equal(50m, (await ctx.ArInvoices.SingleAsync(x => x.Id == secondInvoice)).Outstanding);

        var apService = new ApService(ctx, gl);
        var payment = await apService.PayAndAllocateAsync(company, supplier, revaluationDate.AddDays(3),
            "EUR", 100m, PaymentMethod.BankTransfer, bank, ap,
            new Dictionary<Guid, decimal> { [firstApInvoice] = 50m, [secondApInvoice] = 50m });
        Assert.NotNull(payment.JournalEntryId);
        Assert.Equal(50m, (await ctx.ApInvoices.SingleAsync(x => x.Id == firstApInvoice)).Outstanding);
        Assert.Equal(50m, (await ctx.ApInvoices.SingleAsync(x => x.Id == secondApInvoice)).Outstanding);

        // A historical release must ignore later-dated settlements, even when those
        // later allocations already exist in the current subledger.
        Assert.Equal(60m, await FxSettlementPosting.RevaluedCarryingAsync(ctx, company,
            ar, firstInvoice, true, "EUR", "USD", revaluationDate.AddDays(2), 100m, 50m, default));
        Assert.Equal(60m, await FxSettlementPosting.RevaluedCarryingAsync(ctx, company,
            ap, firstApInvoice, false, "EUR", "USD", revaluationDate.AddDays(2), 100m, 50m, default));

        // A second revalued release must first validate the exact journal evidence
        // for the earlier partial receipt/payment allocations.
        Assert.Equal(60m, await FxSettlementPosting.RevaluedCarryingAsync(ctx, company,
            ar, firstInvoice, true, "EUR", "USD", revaluationDate.AddDays(4), 50m, 50m, default));
        Assert.Equal(60m, await FxSettlementPosting.RevaluedCarryingAsync(ctx, company,
            ap, firstApInvoice, false, "EUR", "USD", revaluationDate.AddDays(4), 50m, 50m, default));

        // A subledger allocation redirected to an unrelated posted journal must not
        // be accepted as evidence for a prior FX settlement.
        var receiptJournalId = receipt.JournalEntryId;
        receipt.JournalEntryId = journal.Id;
        await ctx.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ar, firstInvoice, true,
                "EUR", "USD", revaluationDate.AddDays(4), 50m, 25m, default));
        receipt.JournalEntryId = receiptJournalId;
        await ctx.SaveChangesAsync();

        var paymentJournalId = payment.JournalEntryId;
        payment.JournalEntryId = journal.Id;
        await ctx.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ap, firstApInvoice, false,
                "EUR", "USD", revaluationDate.AddDays(4), 50m, 25m, default));
        payment.JournalEntryId = paymentJournalId;
        await ctx.SaveChangesAsync();

        var arAfterSettlement = await reconciliation.RunAsync(company, "AR",
            revaluationDate.AddDays(3), Guid.NewGuid());
        var apAfterSettlement = await reconciliation.RunAsync(company, "AP",
            revaluationDate.AddDays(3), Guid.NewGuid());
        Assert.True(arAfterSettlement.Status == "Reconciled",
            $"AR settlement reconciliation failed: subledger={arAfterSettlement.SubledgerTotal}, GL={arAfterSettlement.GlTotal}, difference={arAfterSettlement.Difference}; {arAfterSettlement.Explanation}");
        Assert.True(apAfterSettlement.Status == "Reconciled",
            $"AP settlement reconciliation failed: subledger={apAfterSettlement.SubledgerTotal}, GL={apAfterSettlement.GlTotal}, difference={apAfterSettlement.Difference}; {apAfterSettlement.Explanation}");
        Assert.Equal(120m, arAfterSettlement.SubledgerTotal);
        Assert.Equal(120m, arAfterSettlement.GlTotal);
        Assert.Equal(120m, apAfterSettlement.SubledgerTotal);
        Assert.Equal(120m, apAfterSettlement.GlTotal);

        var apResidualRelease = await FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ap,
            firstApInvoice, false, "EUR", "USD", revaluationDate.AddDays(4), 50m, 50m, default);
        Assert.Equal(60m, apResidualRelease);

        // A later partial settlement consumes only the proportional remainder of the
        // first invoice's allocated revaluation, not the original full adjustment.
        var residualRelease = await FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ar,
            firstInvoice, true, "EUR", "USD", revaluationDate.AddDays(4), 50m, 50m, default);
        Assert.Equal(60m, residualRelease);

        // Revalue the residual balances again after partial settlements. The second
        // period adjustment must be allocated against the then-open 50 EUR per invoice,
        // while the first period's remaining adjustment is consumed only proportionally.
        ctx.ExchangeRates.Add(new ExchangeRate { CompanyId = company, FromCurrency = "EUR",
            ToCurrency = "USD", RateDate = revaluationDate.AddDays(4), Rate = 1.3m,
            RateSource = "second-period test rate", SourceReference = "FX-REVALUATION-TEST-002",
            ApprovedBy = Guid.NewGuid(), ApprovedAt = revaluationDate.AddDays(4).AddHours(12) });
        await ctx.SaveChangesAsync();
        var secondRevaluationJournal = await service.PostAsync(company, revaluationDate.AddDays(4), gain, loss, Guid.NewGuid());
        Assert.NotEqual(journal.Id, secondRevaluationJournal.Id);
        var arAfterSecondRevaluation = await FxSettlementPosting.RevaluedCarryingAsync(ctx,
            company, ar, firstInvoice, true, "EUR", "USD", revaluationDate.AddDays(5), 50m, 50m, default);
        var apAfterSecondRevaluation = await FxSettlementPosting.RevaluedCarryingAsync(ctx,
            company, ap, firstApInvoice, false, "EUR", "USD", revaluationDate.AddDays(5), 50m, 50m, default);
        Assert.Equal(65m, arAfterSecondRevaluation);
        Assert.Equal(65m, apAfterSecondRevaluation);
        var arAfterSecondRevaluationReconciliation = await reconciliation.RunAsync(company, "AR",
            revaluationDate.AddDays(4), Guid.NewGuid());
        var apAfterSecondRevaluationReconciliation = await reconciliation.RunAsync(company, "AP",
            revaluationDate.AddDays(4), Guid.NewGuid());
        Assert.Equal("Reconciled", arAfterSecondRevaluationReconciliation.Status);
        Assert.Equal("Reconciled", apAfterSecondRevaluationReconciliation.Status);
        Assert.Equal(130m, arAfterSecondRevaluationReconciliation.SubledgerTotal);
        Assert.Equal(130m, arAfterSecondRevaluationReconciliation.GlTotal);
        Assert.Equal(130m, apAfterSecondRevaluationReconciliation.SubledgerTotal);
        Assert.Equal(130m, apAfterSecondRevaluationReconciliation.GlTotal);

        // A legacy aggregate revaluation in a different currency on the same shared
        // control account must not block settlement of the EUR invoice.
        ctx.JournalEntries.Add(new JournalEntry
        {
            CompanyId = company, PeriodId = period, EntryNo = "FX-GBP-UNRELATED",
            Reference = "FX-GBP-UNRELATED", EntryDate = revaluationDate.AddDays(4),
            Source = JournalSource.FxRevaluation, Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new() { GlAccountId = ar, Debit = 5m, BaseDebit = 5m, Currency = "USD",
                    ExchangeRate = 1m, Narrative = "IAS 21 GBP closing-rate revaluation; rate 1.25; direct test rate" },
                new() { GlAccountId = gain, Credit = 5m, BaseCredit = 5m, Currency = "USD",
                    ExchangeRate = 1m, Narrative = "Unrealised GBP gain" }
            }
        });
        await ctx.SaveChangesAsync();
        var eurAfterUnrelatedGbpRevaluation = await FxSettlementPosting.RevaluedCarryingAsync(ctx,
            company, ar, firstInvoice, true, "EUR", "USD", revaluationDate.AddDays(5), 50m, 50m, default);
        Assert.Equal(65m, eurAfterUnrelatedGbpRevaluation);

        // A fully reversed legacy EUR aggregate adjustment has no remaining carrying
        // effect and must not permanently prevent subsequent invoice settlement.
        var legacyEur = new JournalEntry
        {
            CompanyId = company, PeriodId = period, EntryNo = "FX-EUR-LEGACY",
            Reference = "FX-EUR-LEGACY", EntryDate = revaluationDate.AddDays(4),
            Source = JournalSource.FxRevaluation, Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new() { GlAccountId = ar, Debit = 3m, BaseDebit = 3m, Currency = "USD",
                    ExchangeRate = 1m, Narrative = "IAS 21 EUR closing-rate revaluation; rate 1.03; legacy aggregate" },
                new() { GlAccountId = gain, Credit = 3m, BaseCredit = 3m, Currency = "USD",
                    ExchangeRate = 1m, Narrative = "Unrealised EUR gain" }
            }
        };
        ctx.JournalEntries.Add(legacyEur);
        await ctx.SaveChangesAsync();
        await gl.ReverseAsync(company, legacyEur.Id, revaluationDate.AddDays(5),
            "Reverse legacy aggregate before invoice settlement", default, Guid.NewGuid());
        // The same reversal must not erase the aggregate adjustment from an
        // earlier as-of settlement. Its current status is already Reversed.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ar, firstInvoice, true,
                "EUR", "USD", revaluationDate.AddDays(4), 50m, 50m, default));
        var eurAfterReversedLegacyAdjustment = await FxSettlementPosting.RevaluedCarryingAsync(ctx,
            company, ar, firstInvoice, true, "EUR", "USD", revaluationDate.AddDays(6), 50m, 50m, default);
        Assert.Equal(65m, eurAfterReversedLegacyAdjustment);

        await Assert.ThrowsAsync<InvalidOperationException>(() => gl.ReverseAsync(company, journal.Id,
            revaluationDate.AddDays(5), "Cannot reverse consumed invoice allocations", default, Guid.NewGuid()));

        // A subledger allocation with its source journal detached must not consume
        // the invoice's immutable revaluation allocation.
        receipt.JournalEntryId = null;
        await ctx.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ar, firstInvoice, true,
                "EUR", "USD", revaluationDate.AddDays(4), 50m, 25m, default));
        payment.JournalEntryId = null;
        await ctx.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FxSettlementPosting.RevaluedCarryingAsync(ctx, company, ap, firstApInvoice, false,
                "EUR", "USD", revaluationDate.AddDays(4), 50m, 25m, default));
    }

}
