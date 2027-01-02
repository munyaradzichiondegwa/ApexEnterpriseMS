using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReceivableCreditLossPopulationIntegrationTests
{
    [PostgresFact]
    public async Task Ecl_population_matches_ar_ageing_for_partial_paid_and_reversed_sources_at_historical_cutoff()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var arControlId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var bankId = Guid.NewGuid();
        var invoiceDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var asOf = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        var beforeCutoff = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
        var afterCutoff = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);

        var partialId = Guid.NewGuid(); var partialJournalId = Guid.NewGuid();
        var paidId = Guid.NewGuid(); var paidJournalId = Guid.NewGuid();
        var receiptReversalId = Guid.NewGuid(); var receiptReversalJournalId = Guid.NewGuid();
        var reversedReceiptReversalJournalId = Guid.NewGuid();
        var creditReversalId = Guid.NewGuid(); var creditReversalJournalId = Guid.NewGuid();
        var cancelledAfterId = Guid.NewGuid(); var cancelledAfterJournalId = Guid.NewGuid();
        var cancelledBeforeId = Guid.NewGuid(); var cancelledBeforeJournalId = Guid.NewGuid();

        JournalEntry MakeJournal(Guid id, string entryNo, string reference, DateTime entryDate,
            JournalStatus status, Guid? reversalOf, Guid debitAccount, Guid creditAccount, decimal amount)
        {
            return new JournalEntry
            {
                Id = id, CompanyId = companyId, PeriodId = periodId, EntryNo = entryNo,
                EntryDate = entryDate, Source = JournalSource.AR, Reference = reference,
                Status = status, ReversalOfId = reversalOf,
                Lines = new List<JournalLine>
                {
                    new() { Id = Guid.NewGuid(), GlAccountId = debitAccount, Debit = amount, BaseDebit = amount, Currency = "USD", ExchangeRate = 1m },
                    new() { Id = Guid.NewGuid(), GlAccountId = creditAccount, Credit = amount, BaseCredit = amount, Currency = "USD", ExchangeRate = 1m }
                }
            };
        }

        ArInvoice MakeInvoice(Guid id, string invoiceNo, decimal total, decimal outstanding,
            InvoiceStatus status, Guid journalId)
            => new()
            {
                Id = id, CompanyId = companyId, CustomerId = customerId, InvoiceNo = invoiceNo,
                InvoiceDate = invoiceDate, DueDate = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
                Currency = "USD", ExchangeRate = 1m, Subtotal = total, VatAmount = 0m,
                Total = total, Outstanding = outstanding, Status = status,
                JournalEntryId = journalId
            };

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "ECL test tenant", IsActive = true });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "ECL test company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12, StartDate = invoiceDate, EndDate = invoiceDate.AddDays(30), Status = PeriodStatus.Open });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId, Code = "ECL-C-001", Name = "ECL customer", Currency = "USD", IsActive = true });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = arControlId, CompanyId = companyId, Code = "1200", Name = "Trade receivables", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Revenue", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bankId, CompanyId = companyId, Code = "1100", Name = "Bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true });

            seed.ArInvoices.AddRange(
                MakeInvoice(partialId, "ECL-PARTIAL", 100m, 40m, InvoiceStatus.Partial, partialJournalId),
                MakeInvoice(paidId, "ECL-PAID-LATER", 80m, 0m, InvoiceStatus.Paid, paidJournalId),
                MakeInvoice(receiptReversalId, "ECL-RECEIPT-REVERSAL", 120m, 120m, InvoiceStatus.Posted, receiptReversalJournalId),
                MakeInvoice(creditReversalId, "ECL-CREDIT-REVERSAL", 100m, 100m, InvoiceStatus.Posted, creditReversalJournalId),
                MakeInvoice(cancelledAfterId, "ECL-CANCELLED-AFTER", 50m, 0m, InvoiceStatus.Cancelled, cancelledAfterJournalId),
                MakeInvoice(cancelledBeforeId, "ECL-CANCELLED-BEFORE", 70m, 0m, InvoiceStatus.Cancelled, cancelledBeforeJournalId));

            var journals = new List<JournalEntry>
            {
                MakeJournal(partialJournalId, "ECL-J-01", "ECL-PARTIAL", invoiceDate, JournalStatus.Posted, null, arControlId, revenueId, 100m),
                MakeJournal(paidJournalId, "ECL-J-02", "ECL-PAID-LATER", invoiceDate, JournalStatus.Posted, null, arControlId, revenueId, 80m),
                MakeJournal(receiptReversalJournalId, "ECL-J-03", "ECL-RECEIPT-REVERSAL", invoiceDate, JournalStatus.Posted, null, arControlId, revenueId, 120m),
                MakeJournal(creditReversalJournalId, "ECL-J-04", "ECL-CREDIT-REVERSAL", invoiceDate, JournalStatus.Posted, null, arControlId, revenueId, 100m),
                MakeJournal(cancelledAfterJournalId, "ECL-J-05", "ECL-CANCELLED-AFTER", invoiceDate, JournalStatus.Reversed, null, arControlId, revenueId, 50m),
                MakeJournal(Guid.NewGuid(), "ECL-J-05-R", "ECL-CANCELLED-AFTER", afterCutoff, JournalStatus.Posted, cancelledAfterJournalId, revenueId, arControlId, 50m),
                MakeJournal(cancelledBeforeJournalId, "ECL-J-06", "ECL-CANCELLED-BEFORE", invoiceDate, JournalStatus.Reversed, null, arControlId, revenueId, 70m),
                MakeJournal(Guid.NewGuid(), "ECL-J-06-R", "ECL-CANCELLED-BEFORE", beforeCutoff, JournalStatus.Posted, cancelledBeforeJournalId, revenueId, arControlId, 70m)
            };

            var partialReceiptId = Guid.NewGuid(); var partialReceiptJournalId = Guid.NewGuid();
            var paidReceiptId = Guid.NewGuid(); var paidReceiptJournalId = Guid.NewGuid();
            var reversedReceiptId = Guid.NewGuid(); var reversedReceiptJournalId = Guid.NewGuid();
            journals.Add(MakeJournal(partialReceiptJournalId, "ECL-R-01", "ECL-RCPT-PARTIAL", beforeCutoff,
                JournalStatus.Posted, null, bankId, arControlId, 60m));
            journals.Add(MakeJournal(paidReceiptJournalId, "ECL-R-02", "ECL-RCPT-PAID", afterCutoff,
                JournalStatus.Posted, null, bankId, arControlId, 80m));
            journals.Add(MakeJournal(reversedReceiptJournalId, "ECL-R-03", "ECL-RCPT-REVERSAL", beforeCutoff,
                JournalStatus.Reversed, null, bankId, arControlId, 30m));
            journals.Add(MakeJournal(reversedReceiptReversalJournalId, "ECL-R-03-R", "ECL-RCPT-REVERSAL", afterCutoff,
                JournalStatus.Posted, reversedReceiptJournalId, arControlId, bankId, 30m));

            seed.ArReceipts.AddRange(
                new ArReceipt { Id = partialReceiptId, CompanyId = companyId, CustomerId = customerId, ReceiptNo = "ECL-RCPT-PARTIAL", ReceiptDate = beforeCutoff, Currency = "USD", Amount = 60m, PaymentMethod = PaymentMethod.BankTransfer, JournalEntryId = partialReceiptJournalId },
                new ArReceipt { Id = paidReceiptId, CompanyId = companyId, CustomerId = customerId, ReceiptNo = "ECL-RCPT-PAID", ReceiptDate = afterCutoff, Currency = "USD", Amount = 80m, PaymentMethod = PaymentMethod.BankTransfer, JournalEntryId = paidReceiptJournalId },
                new ArReceipt { Id = reversedReceiptId, CompanyId = companyId, CustomerId = customerId, ReceiptNo = "ECL-RCPT-REVERSAL", ReceiptDate = beforeCutoff, Currency = "USD", Amount = 30m, PaymentMethod = PaymentMethod.BankTransfer, JournalEntryId = reversedReceiptJournalId });
            seed.ArReceiptAllocations.AddRange(
                new ArReceiptAllocation { Id = Guid.NewGuid(), ArReceiptId = partialReceiptId, ArInvoiceId = partialId, AmountApplied = 60m },
                new ArReceiptAllocation { Id = Guid.NewGuid(), ArReceiptId = paidReceiptId, ArInvoiceId = paidId, AmountApplied = 80m },
                new ArReceiptAllocation { Id = Guid.NewGuid(), ArReceiptId = reversedReceiptId, ArInvoiceId = receiptReversalId, AmountApplied = 30m });

            var creditNoteId = Guid.NewGuid(); var creditNoteJournalId = Guid.NewGuid();
            seed.ArCreditNotes.Add(new ArCreditNote
            {
                Id = creditNoteId, CompanyId = companyId, ArInvoiceId = creditReversalId, CustomerId = customerId,
                CreditNoteNo = "ECL-CN-REVERSAL", Amount = 20m, Reason = "Historical credit note reversal",
                Status = "Posted", JournalEntryId = creditNoteJournalId,
                ArControlAccountId = arControlId, RevenueReversalAccountId = revenueId
            });
            journals.Add(MakeJournal(creditNoteJournalId, "ECL-CN-01", "ECL-CN-REVERSAL", beforeCutoff,
                JournalStatus.Reversed, null, revenueId, arControlId, 20m));
            journals.Add(MakeJournal(Guid.NewGuid(), "ECL-CN-01-R", "ECL-CN-REVERSAL", afterCutoff,
                JournalStatus.Posted, creditNoteJournalId, arControlId, revenueId, 20m));
            seed.JournalEntries.AddRange(journals);
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var ar = new ArService(ctx, gl);
        var ap = new ApService(ctx, gl);
        var notes = new NotesToFinancialStatementsService(ctx, ar, ap);
        var ecl = await notes.GetReceivableCreditLossPopulationAsync(companyId, Guid.NewGuid(), asOf);
        var ageing = await ar.GetAgeingAsync(companyId, asOf);
        Assert.Equal(5, ecl.Exposures.Count);
        Assert.Equal(new[] { 40m, 50m, 80m, 80m, 90m },
            ecl.Exposures.Select(x => x.Exposure).OrderBy(x => x).ToArray());
        Assert.Equal(340m, ecl.Exposures.Sum(x => x.Exposure));
        Assert.Equal(340m, ageing.Sum(x => x.Total));

        await using (var tamper = db.NewContext(companyId, tenantId: tenantId))
        {
            var reversal = await tamper.JournalEntries.Include(x => x.Lines)
                .SingleAsync(x => x.Id == reversedReceiptReversalJournalId);
            reversal.Lines.First().Credit = 1m;
            var immutabilityError = await Assert.ThrowsAsync<InvalidOperationException>(
                () => tamper.SaveChangesAsync());
            Assert.Contains("immutable", immutabilityError.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var verificationContext = db.NewContext(companyId, tenantId: tenantId);
        var verificationNotes = new NotesToFinancialStatementsService(
            verificationContext, new ArService(verificationContext,
                new GlPostingService(verificationContext, new AuditService(verificationContext), new JournalControlOptions())),
            new ApService(verificationContext,
                new GlPostingService(verificationContext, new AuditService(verificationContext), new JournalControlOptions())));
        var protectedEcl = await verificationNotes.GetReceivableCreditLossPopulationAsync(
            companyId, Guid.NewGuid(), asOf);
        Assert.Equal(5, protectedEcl.Exposures.Count);
        Assert.Equal(340m, protectedEcl.Exposures.Sum(x => x.Exposure));
        var verificationAr = new ArService(verificationContext,
            new GlPostingService(verificationContext, new AuditService(verificationContext), new JournalControlOptions()));
        var protectedAgeing = await verificationAr.GetAgeingAsync(companyId, asOf);
        Assert.Equal(340m, protectedAgeing.Sum(x => x.Total));
    }
    [PostgresFact]
    public async Task Legacy_ecl_run_uses_historical_closing_rate_and_posts_in_functional_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var arControlId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var bankId = Guid.NewGuid();
        var receiptId = Guid.NewGuid();
        var receiptJournalId = Guid.NewGuid();
        var badDebtExpenseId = Guid.NewGuid();
        var allowanceId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var invoiceJournalId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var invoiceDate = new DateTime(2026, 12, 1);
        var asOf = new DateTime(2026, 12, 20);

        await using (var seed = db.NewContext(companyId, tenantId: companyId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = companyId, Name = "Test tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = companyId, Name = "Foreign-currency ECL company",
                BaseCurrency = "ZWL", FunctionalCurrency = "ZWL"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "ECL-FX-001",
                Name = "Foreign currency ECL customer", Currency = "USD", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = arControlId, CompanyId = companyId, Code = "1200", Name = "USD receivables", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true, IsMonetary = true },
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "USD revenue", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bankId, CompanyId = companyId, Code = "1010", Name = "USD bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = badDebtExpenseId, CompanyId = companyId, Code = "6100", Name = "ECL expense", Type = GlAccountType.Expense, Currency = "ZWL", IsActive = true, IsPostable = true },
                new GlAccount { Id = allowanceId, CompanyId = companyId, Code = "1290", Name = "ECL allowance", Type = GlAccountType.Asset, Currency = "ZWL", IsActive = true, IsPostable = true });
            seed.ExchangeRates.Add(new ExchangeRate
            {
                CompanyId = companyId, FromCurrency = "USD", ToCurrency = "ZWL",
                RateDate = asOf, Rate = 26m, RateSource = "ECL reporting-date closing rate",
                SourceReference = "ECL-FX-CLOSING-2026-12-20", ApprovedBy = Guid.NewGuid(), ApprovedAt = DateTime.UtcNow
            });
            seed.EclLossRates.Add(new EclLossRate
            {
                CompanyId = companyId, FromDays = 0, ToDays = 9999, LossRatePct = 10m,
                EffectiveFrom = new DateTime(2026, 1, 1), IsActive = true, CreatedBy = userId
            });
            seed.ArInvoices.Add(new ArInvoice
            {
                Id = invoiceId, CompanyId = companyId, CustomerId = customerId,
                InvoiceNo = "ECL-FX-INV-001", InvoiceDate = invoiceDate,
                DueDate = new DateTime(2027, 1, 15), Currency = "USD", ExchangeRate = 25m,
                Subtotal = 100m, VatAmount = 0m, Total = 100m, Outstanding = 0m,
                Status = InvoiceStatus.Paid, JournalEntryId = invoiceJournalId
            });
            seed.ArReceipts.Add(new ArReceipt
            {
                Id = receiptId, CompanyId = companyId, CustomerId = customerId,
                ReceiptNo = "ECL-FX-RCPT-001", ReceiptDate = new DateTime(2026, 12, 29),
                Currency = "USD", Amount = 100m, PaymentMethod = PaymentMethod.BankTransfer,
                JournalEntryId = receiptJournalId
            });
            seed.ArReceiptAllocations.Add(new ArReceiptAllocation
            {
                Id = Guid.NewGuid(), ArReceiptId = receiptId, ArInvoiceId = invoiceId, AmountApplied = 100m
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = invoiceJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "ECL-FX-AR-001", EntryDate = invoiceDate,
                    Source = JournalSource.AR, Reference = "ECL-FX-INV-001",
                    Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { Id = Guid.NewGuid(), GlAccountId = arControlId, Debit = 100m, Currency = "USD", ExchangeRate = 25m, BaseDebit = 2500m },
                        new() { Id = Guid.NewGuid(), GlAccountId = revenueId, Credit = 100m, Currency = "USD", ExchangeRate = 25m, BaseCredit = 2500m }
                    }
                },
                new JournalEntry
                {
                    Id = receiptJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "ECL-FX-RCPT-001", EntryDate = new DateTime(2026, 12, 29),
                    Source = JournalSource.AR, Reference = "ECL-FX-RCPT-001",
                    Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { Id = Guid.NewGuid(), GlAccountId = bankId, Debit = 100m, Currency = "USD", ExchangeRate = 26m, BaseDebit = 2600m },
                        new() { Id = Guid.NewGuid(), GlAccountId = arControlId, Credit = 100m, Currency = "USD", ExchangeRate = 26m, BaseCredit = 2600m }
                    }
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId, companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReceivablesControlService(context, gl, governance, audit);

        var run = await service.CalculateAsync(companyId, asOf, badDebtExpenseId, allowanceId, userId);
        Assert.Equal(2600m, run.TotalReceivables);
        Assert.Equal(260m, run.RequiredAllowance);
        Assert.Contains("ZWL", run.MatrixSnapshotJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ECL-FX-CLOSING-2026-12-20", run.MatrixSnapshotJson, StringComparison.Ordinal);
        Assert.Contains("AR-CLOSING-FX-RATE:ECL-FX-INV-001", run.MatrixSnapshotJson, StringComparison.Ordinal);
        // TotalReceivables = 2,600 from a 100 USD exposure proves the reporting-date 26 ZWL/USD rate was applied.

        run.Status = "Approved";
        run.ApprovedBy = Guid.NewGuid();
        await context.SaveChangesAsync();
        var posted = await service.PostRunAsync(companyId, run.Id, Guid.NewGuid());
        var journal = await context.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == posted.JournalEntryId);
        Assert.Equal(JournalStatus.Posted, journal.Status);
        Assert.Equal(2, journal.Lines.Count);
        Assert.All(journal.Lines, line =>
        {
            Assert.Equal("ZWL", line.Currency);
            Assert.Equal(1m, line.ExchangeRate);
        });
        Assert.Equal(260m, journal.Lines.Sum(x => x.Debit));
        Assert.Equal(260m, journal.Lines.Sum(x => x.Credit));
    }

    [PostgresFact]
    public async Task Ecl_calculation_rejects_duplicate_reporting_dates_and_future_reporting_dates()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var asOf = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        var preparer = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "ECL idempotency test",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.EclProvisionRuns.Add(new EclProvisionRun { CompanyId = companyId, AsOfDate = asOf,
                Status = "Draft", CreatedBy = preparer, MatrixSnapshotJson = "{}" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReceivablesControlService(context, gl, governance, audit);
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CalculateAsync(companyId, asOf, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()));
        Assert.Contains("already exists", duplicate.Message, StringComparison.OrdinalIgnoreCase);

        var future = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CalculateAsync(companyId, DateTime.UtcNow.Date.AddDays(1),
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()));
        Assert.Contains("no later than today", future.Message, StringComparison.OrdinalIgnoreCase);
    }
    [PostgresFact]
    public async Task Ecl_posting_rejects_stale_opening_allowance_and_later_posted_runs()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var poster = Guid.NewGuid();
        var date = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        var staleId = Guid.NewGuid();
        var earlierId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "ECL sequence test",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.EclProvisionRuns.AddRange(
                new EclProvisionRun { Id = staleId, CompanyId = companyId, AsOfDate = date,
                    Status = "Approved", CreatedBy = preparer, ApprovedBy = approver,
                    PreviousAllowance = 0m, RequiredAllowance = 100m, Movement = 100m, MatrixSnapshotJson = "{}" },
                new EclProvisionRun { Id = earlierId, CompanyId = companyId, AsOfDate = date.AddDays(-1),
                    Status = "Posted", CreatedBy = preparer, ApprovedBy = approver,
                    RequiredAllowance = 50m, MatrixSnapshotJson = "{}" });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var governance = new GovernanceService(context, audit, new SettingsService(context));
        var service = new ReceivablesControlService(context, new GlPostingService(context, audit, new JournalControlOptions()), governance, audit);
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PostRunAsync(companyId, staleId, poster));
        Assert.Contains("opening allowance", stale.Message, StringComparison.OrdinalIgnoreCase);
        context.EclProvisionRuns.Add(new EclProvisionRun { Id = Guid.NewGuid(), CompanyId = companyId,
            AsOfDate = date.AddDays(1), Status = "Posted", CreatedBy = preparer, ApprovedBy = approver,
            RequiredAllowance = 50m, MatrixSnapshotJson = "{}" });
        await context.SaveChangesAsync();
        var sequence = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PostRunAsync(companyId, staleId, poster));
        Assert.Contains("later or same-date", sequence.Message, StringComparison.OrdinalIgnoreCase);
    }


    [PostgresFact]
    public async Task Customer_statement_excludes_future_invoices_and_identifies_current_balance_basis()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var cutoff = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Statement test",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId,
                Code = "C1", Name = "Customer", Currency = "USD", IsActive = true });
            seed.ArInvoices.AddRange(
                new ArInvoice { Id = Guid.NewGuid(), CompanyId = companyId, CustomerId = customerId,
                    InvoiceNo = "EARLY", InvoiceDate = cutoff, DueDate = cutoff.AddDays(10),
                    Currency = "USD", ExchangeRate = 1m, Subtotal = 100m, Total = 100m,
                    Outstanding = 40m, Status = InvoiceStatus.Partial },
                new ArInvoice { Id = Guid.NewGuid(), CompanyId = companyId, CustomerId = customerId,
                    InvoiceNo = "FUTURE", InvoiceDate = cutoff.AddDays(1), DueDate = cutoff.AddDays(20),
                    Currency = "USD", ExchangeRate = 1m, Subtotal = 200m, Total = 200m,
                    Outstanding = 200m, Status = InvoiceStatus.Posted },
                new ArInvoice { Id = Guid.NewGuid(), CompanyId = companyId, CustomerId = customerId,
                    InvoiceNo = "EUR", InvoiceDate = cutoff, DueDate = cutoff.AddDays(10),
                    Currency = "EUR", ExchangeRate = 1.1m, Subtotal = 30m, Total = 30m,
                    Outstanding = 30m, Status = InvoiceStatus.Posted });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var governance = new GovernanceService(context, audit, new SettingsService(context));
        var service = new ReceivablesControlService(context,
            new GlPostingService(context, audit, new JournalControlOptions()), governance, audit);
        var result = await service.StatementAsync(companyId, customerId, cutoff);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(result);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, json.GetProperty("TotalOutstanding").ValueKind);
        Assert.Equal(2, json.GetProperty("Items").GetArrayLength());
        Assert.Contains("not a historical", json.GetProperty("Basis").GetString());
        var balances = json.GetProperty("OutstandingByCurrency").EnumerateArray().ToDictionary(x => x.GetProperty("Currency").GetString()!, x => x.GetProperty("Amount").GetDecimal());
        Assert.Equal(40m, balances["USD"]);
        Assert.Equal(30m, balances["EUR"]);
    }

    [PostgresFact]
    public async Task Historical_ageing_rejects_posted_invoices_without_source_journals()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Ageing evidence", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId, Code = "C1", Name = "Customer", Currency = "USD", IsActive = true });
            seed.Suppliers.Add(new Supplier { Id = supplierId, CompanyId = companyId, Code = "S1", Name = "Supplier", Currency = "USD", IsActive = true, PaymentTermsDays = 30 });
            seed.ArInvoices.Add(new ArInvoice { Id = Guid.NewGuid(), CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-MISSING", InvoiceDate = date, DueDate = date, Currency = "USD", ExchangeRate = 1m, Subtotal = 100m, Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted });
            seed.ApInvoices.Add(new ApInvoice { Id = Guid.NewGuid(), CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-MISSING", InvoiceDate = date, DueDate = date, Currency = "USD", ExchangeRate = 1m, Subtotal = 100m, Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var arError = await Assert.ThrowsAsync<InvalidOperationException>(() => new ArService(context, gl).GetAgeingAsync(companyId, date));
        var apError = await Assert.ThrowsAsync<InvalidOperationException>(() => new ApService(context, gl).GetAgeingAsync(companyId, date));
        Assert.Contains("without a source journal", arError.Message);
        Assert.Contains("without a source journal", apError.Message);
    }

    [PostgresFact]
    public async Task Ecl_population_rejects_cancelled_invoice_without_original_source_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "ECL cancellation evidence",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId,
                Code = "C1", Name = "Customer", Currency = "USD", IsActive = true });
            seed.ArInvoices.Add(new ArInvoice { Id = Guid.NewGuid(), CompanyId = companyId,
                CustomerId = customerId, InvoiceNo = "AR-CANCELLED-MISSING", InvoiceDate = date,
                DueDate = date, Currency = "USD", ExchangeRate = 1m, Subtotal = 100m,
                Total = 100m, Outstanding = 0m, Status = InvoiceStatus.Cancelled });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var notes = new NotesToFinancialStatementsService(context, new ArService(context, gl), new ApService(context, gl));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => notes.GetReceivableCreditLossPopulationAsync(companyId, date));
        Assert.Contains("without source journals", error.Message);
    }
}
