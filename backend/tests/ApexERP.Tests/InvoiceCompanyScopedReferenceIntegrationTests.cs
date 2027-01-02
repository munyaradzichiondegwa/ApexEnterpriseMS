using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class InvoiceCompanyScopedReferenceIntegrationTests
{
    private static readonly DateTime InvoiceDate = new(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);

    private sealed record Fixture(
        Guid TenantA, Guid TenantB, Guid CompanyA, Guid CompanyB,
        Guid CustomerA, Guid SupplierA,
        Guid FundA, Guid FundB, Guid CostA, Guid CostB, Guid GlA, Guid GlB);

    private static GlPostingService Gl(ApexErpDbContext db) =>
        new(db, new AuditService(db), new JournalControlOptions());

    private static async Task<Fixture> SeedAsync(TestDb db)
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();
        var customerA = Guid.NewGuid();
        var supplierA = Guid.NewGuid();
        var fundA = Guid.NewGuid();
        var fundB = Guid.NewGuid();
        var costA = Guid.NewGuid();
        var costB = Guid.NewGuid();
        var glA = Guid.NewGuid();
        var glB = Guid.NewGuid();

        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.AddRange(
            new CustomerOrganisation { Id = tenantA, Name = "Invoice tenant A" },
            new CustomerOrganisation { Id = tenantB, Name = "Invoice tenant B" });
        seed.Companies.AddRange(
            new Company { Id = companyA, TenantId = tenantA, Name = "Invoice company A" },
            new Company { Id = companyB, TenantId = tenantB, Name = "Invoice company B" });
        seed.Customers.Add(new Customer
        {
            Id = customerA, CompanyId = companyA, Code = "AR-COMPANY-A", Name = "AR customer A"
        });
        seed.Suppliers.Add(new Supplier
        {
            Id = supplierA, CompanyId = companyA, Code = "AP-COMPANY-A", Name = "AP supplier A"
        });
        seed.FundCentres.AddRange(
            new FundCentre { Id = fundA, CompanyId = companyA, Code = "FUND-A", Name = "Fund A", FinancialYear = 2026 },
            new FundCentre { Id = fundB, CompanyId = companyB, Code = "FUND-B", Name = "Fund B", FinancialYear = 2026 });
        seed.CostCentres.AddRange(
            new CostCentre { Id = costA, CompanyId = companyA, Code = "COST-A", Name = "Cost centre A" },
            new CostCentre { Id = costB, CompanyId = companyB, Code = "COST-B", Name = "Cost centre B" });
        seed.GlAccounts.AddRange(
            new GlAccount { Id = glA, CompanyId = companyA, Code = "4000-A", Name = "Company A control account", Type = GlAccountType.Liability },
            new GlAccount { Id = glB, CompanyId = companyB, Code = "4000-B", Name = "Company B control account", Type = GlAccountType.Liability });
        await seed.SaveChangesAsync();

        return new Fixture(tenantA, tenantB, companyA, companyB, customerA, supplierA,
            fundA, fundB, costA, costB, glA, glB);
    }

    private static ArInvoice NewArInvoice(Fixture f, string number, Guid? fundCentreId, Guid? vatOutputAccountId) =>
        new()
        {
            CompanyId = f.CompanyA,
            InvoiceNo = number,
            CustomerId = f.CustomerA,
            InvoiceDate = InvoiceDate,
            DueDate = InvoiceDate.AddDays(30),
            Currency = "USD",
            ExchangeRate = 1m,
            Subtotal = 100m,
            VatAmount = 0m,
            Total = 100m,
            Outstanding = 100m,
            Status = InvoiceStatus.Draft,
            FundCentreId = fundCentreId,
            VatOutputAccountId = vatOutputAccountId
        };

    private static ApInvoice NewApInvoice(Fixture f, string number, Guid? fundCentreId,
        Guid? vatInputAccountId, Guid? whtPayableAccountId) =>
        new()
        {
            CompanyId = f.CompanyA,
            InvoiceNo = number,
            SupplierId = f.SupplierA,
            InvoiceDate = InvoiceDate,
            DueDate = InvoiceDate.AddDays(30),
            Currency = "USD",
            ExchangeRate = 1m,
            Subtotal = 100m,
            VatAmount = 0m,
            WhtAmount = 0m,
            Total = 100m,
            Outstanding = 100m,
            Status = InvoiceStatus.Draft,
            FundCentreId = fundCentreId,
            VatInputAccountId = vatInputAccountId,
            WhtPayableAccountId = whtPayableAccountId
        };

    private static async Task<Guid> CreateArInvoiceAsync(TestDb db, Fixture f, string number)
    {
        await using var context = db.NewContext(f.CompanyA, tenantId: f.TenantA);
        var invoice = NewArInvoice(f, number, f.FundA, f.GlA);
        context.ArInvoices.Add(invoice);
        await context.SaveChangesAsync();
        return invoice.Id;
    }

    private static async Task<Guid> CreateApInvoiceAsync(TestDb db, Fixture f, string number)
    {
        await using var context = db.NewContext(f.CompanyA, tenantId: f.TenantA);
        var invoice = NewApInvoice(f, number, f.FundA, f.GlA, f.GlA);
        context.ApInvoices.Add(invoice);
        await context.SaveChangesAsync();
        return invoice.Id;
    }

    private static async Task AssertCompanyScopeRejectedAsync(Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<DbUpdateException>(action);
        Assert.Equal("23514", error.GetBaseException() is PostgresException postgres ? postgres.SqlState : null);
    }

    [PostgresFact]
    public async Task AR_and_AP_services_reject_foreign_or_closed_fund_centres_before_invoice_creation()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);

        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            var ar = new ArService(context, Gl(context));
            var lines = new[] { new ArInvoiceLineRequest("Service", 1m, 100m, null, f.GlA) };

            await Assert.ThrowsAsync<InvalidOperationException>(() => ar.CreateInvoiceAsync(
                f.CompanyA, f.CustomerA, InvoiceDate, "USD", 1m, lines, f.GlA,
                fundCentreId: f.FundB));

            var closedFund = await context.FundCentres.SingleAsync(x => x.Id == f.FundA);
            closedFund.IsClosed = true;
            await context.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => ar.CreateInvoiceAsync(
                f.CompanyA, f.CustomerA, InvoiceDate, "USD", 1m, lines, f.GlA,
                fundCentreId: f.FundA));
        }

        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            var ap = new ApService(context, Gl(context));
            var lines = new[] { new ApInvoiceLineRequest("Service", 1m, 100m, null, f.GlA) };

            await Assert.ThrowsAsync<InvalidOperationException>(() => ap.CreateInvoiceAsync(
                f.CompanyA, f.SupplierA, InvoiceDate, "USD", 1m, lines,
                fundCentreId: f.FundB));

            var closedFund = await context.FundCentres.SingleAsync(x => x.Id == f.FundA);
            closedFund.IsClosed = true;
            await context.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => ap.CreateInvoiceAsync(
                f.CompanyA, f.SupplierA, InvoiceDate, "USD", 1m, lines,
                fundCentreId: f.FundA));
        }

        await using var verify = db.NewContext(f.CompanyA, tenantId: f.TenantA);
        Assert.Empty(await verify.ArInvoices.ToListAsync());
        Assert.Empty(await verify.ApInvoices.ToListAsync());
    }

    [PostgresFact]
    public async Task Database_rejects_cross_company_invoice_header_and_line_references()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);

        var arId = await CreateArInvoiceAsync(db, f, "AR-COMPANY-SCOPE-1");
        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            var invoice = await context.ArInvoices.SingleAsync(x => x.Id == arId);
            invoice.FundCentreId = f.FundB;
            await AssertCompanyScopeRejectedAsync(() => context.SaveChangesAsync());
        }
        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            var invoice = await context.ArInvoices.SingleAsync(x => x.Id == arId);
            invoice.VatOutputAccountId = f.GlB;
            await AssertCompanyScopeRejectedAsync(() => context.SaveChangesAsync());
        }

        var apId = await CreateApInvoiceAsync(db, f, "AP-COMPANY-SCOPE-1");
        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            var invoice = await context.ApInvoices.SingleAsync(x => x.Id == apId);
            invoice.FundCentreId = f.FundB;
            await AssertCompanyScopeRejectedAsync(() => context.SaveChangesAsync());
        }
        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            var invoice = await context.ApInvoices.SingleAsync(x => x.Id == apId);
            invoice.VatInputAccountId = f.GlB;
            await AssertCompanyScopeRejectedAsync(() => context.SaveChangesAsync());
        }
        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            var invoice = await context.ApInvoices.SingleAsync(x => x.Id == apId);
            invoice.WhtPayableAccountId = f.GlB;
            await AssertCompanyScopeRejectedAsync(() => context.SaveChangesAsync());
        }

        var arLineId = Guid.NewGuid();
        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            context.ArInvoiceLines.Add(new ArInvoiceLine
            {
                Id = arLineId, ArInvoiceId = arId, Description = "AR line",
                Quantity = 1m, UnitPrice = 100m, LineSubtotal = 100m, LineVat = 0m,
                LineTotal = 100m, GlAccountId = f.GlA, CostCentreId = f.CostA
            });
            await context.SaveChangesAsync();
        }
        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            var line = await context.ArInvoiceLines.SingleAsync(x => x.Id == arLineId);
            line.CostCentreId = f.CostB;
            await AssertCompanyScopeRejectedAsync(() => context.SaveChangesAsync());
        }

        var apLineId = Guid.NewGuid();
        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            context.ApInvoiceLines.Add(new ApInvoiceLine
            {
                Id = apLineId, ApInvoiceId = apId, Description = "AP line",
                Quantity = 1m, UnitCost = 100m, LineSubtotal = 100m, LineVat = 0m,
                LineTotal = 100m, GlAccountId = f.GlA, CostCentreId = f.CostA
            });
            await context.SaveChangesAsync();
        }
        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            var line = await context.ApInvoiceLines.SingleAsync(x => x.Id == apLineId);
            line.CostCentreId = f.CostB;
            await AssertCompanyScopeRejectedAsync(() => context.SaveChangesAsync());
        }
    }

    [PostgresFact]
    public async Task Same_company_invoice_references_are_accepted_and_referenced_accounts_cannot_be_deleted()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);

        var arId = await CreateArInvoiceAsync(db, f, "AR-COMPANY-SCOPE-VALID");
        var apId = await CreateApInvoiceAsync(db, f, "AP-COMPANY-SCOPE-VALID");

        await using (var context = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            context.ArInvoiceLines.Add(new ArInvoiceLine
            {
                ArInvoiceId = arId, Description = "AR valid line", Quantity = 1m,
                UnitPrice = 100m, LineSubtotal = 100m, LineVat = 0m, LineTotal = 100m,
                GlAccountId = f.GlA, CostCentreId = f.CostA
            });
            context.ApInvoiceLines.Add(new ApInvoiceLine
            {
                ApInvoiceId = apId, Description = "AP valid line", Quantity = 1m,
                UnitCost = 100m, LineSubtotal = 100m, LineVat = 0m, LineTotal = 100m,
                GlAccountId = f.GlA, CostCentreId = f.CostA
            });
            await context.SaveChangesAsync();
        }

        await using var deleteContext = db.NewContext(f.CompanyA, tenantId: f.TenantA);
        var account = await deleteContext.GlAccounts.SingleAsync(x => x.Id == f.GlA);
        deleteContext.GlAccounts.Remove(account);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => deleteContext.SaveChangesAsync());
        Assert.Equal("23503", error.GetBaseException() is PostgresException postgres ? postgres.SqlState : null);
    }

    [PostgresFact]
    public async Task Invoice_company_reference_migration_rolls_back_and_reapplies_cleanly()
    {
        const string baseline = "20261211120000_EnforceIpsas24TaxReferentialIntegrity";
        const string migration = "20261211130000_EnforceInvoiceCompanyScopedReferences";
        await using var db = await TestDb.CreateAsync(baseline);
        await using var context = db.NewContext(null);
        var migrator = context.Database.GetService<IMigrator>();

        await migrator.MigrateAsync(migration);
        await AssertMigrationObjectsAsync(db, expected: true);

        await migrator.MigrateAsync(baseline);
        await AssertMigrationObjectsAsync(db, expected: false);

        await migrator.MigrateAsync(migration);
        await AssertMigrationObjectsAsync(db, expected: true);
    }

    private static async Task AssertMigrationObjectsAsync(TestDb db, bool expected)
    {
        const string foreignKeys = """
            SELECT COUNT(*) FROM pg_constraint
            WHERE conname IN (
                'FK_ApInvoices_FundCentres_FundCentreId',
                'FK_ArInvoices_GlAccounts_VatOutputAccountId',
                'FK_ApInvoices_GlAccounts_VatInputAccountId',
                'FK_ApInvoices_GlAccounts_WhtPayableAccountId'
            );
            """;
        const string triggers = """
            SELECT COUNT(*) FROM pg_trigger
            WHERE NOT tgisinternal AND tgname IN (
                'TR_ArInvoices_ValidateCompanyReferences',
                'TR_ApInvoices_ValidateCompanyReferences',
                'TR_ArInvoiceLines_ValidateCostCentreCompany',
                'TR_ApInvoiceLines_ValidateCostCentreCompany'
            );
            """;
        const string functions = """
            SELECT COUNT(*) FROM pg_proc p
            JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'public' AND p.proname IN (
                'apex_validate_ar_invoice_company_references',
                'apex_validate_ap_invoice_company_references',
                'apex_validate_ar_invoice_line_cost_centre_company',
                'apex_validate_ap_invoice_line_cost_centre_company'
            );
            """;
        const string indexes = """
            SELECT COUNT(*) FROM pg_indexes
            WHERE schemaname = 'public' AND indexname IN (
                'IX_ApInvoices_FundCentreId',
                'IX_ArInvoices_VatOutputAccountId',
                'IX_ApInvoices_VatInputAccountId',
                'IX_ApInvoices_WhtPayableAccountId'
            );
            """;

        Assert.Equal(expected ? 4L : 0L, await ScalarAsync(db, foreignKeys));
        Assert.Equal(expected ? 4L : 0L, await ScalarAsync(db, triggers));
        Assert.Equal(expected ? 4L : 0L, await ScalarAsync(db, functions));
        Assert.Equal(expected ? 4L : 0L, await ScalarAsync(db, indexes));
    }

    private static async Task<long> ScalarAsync(TestDb db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    [PostgresFact]
    public async Task Ifrs9_ecl_schedule_uses_only_posted_open_AR_subledger_exposures()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        var periodId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var receiptPeriodId = Guid.NewGuid();
        var receiptJournalId = Guid.NewGuid();
        var creditNoteJournalId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var receiptId = Guid.NewGuid();
        var creditNoteId = Guid.NewGuid();
        await using (var seed = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = f.CompanyA, Year = 2026, PeriodNo = 10,
                StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2026, 10, 31),
                Status = PeriodStatus.Open
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = journalId, CompanyId = f.CompanyA, EntryNo = "ECL-JE-001",
                EntryDate = new DateTime(2026, 10, 1), PeriodId = periodId,
                Source = JournalSource.AR, Reference = "ECL-POSTED", Status = JournalStatus.Posted
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = receiptPeriodId, CompanyId = f.CompanyA, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = receiptJournalId, CompanyId = f.CompanyA, EntryNo = "ECL-JE-002",
                    EntryDate = new DateTime(2026, 12, 15), PeriodId = receiptPeriodId,
                    Source = JournalSource.AR, Reference = "ECL-RCPT-001", Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = creditNoteJournalId, CompanyId = f.CompanyA, EntryNo = "ECL-JE-003",
                    EntryDate = new DateTime(2026, 12, 20), PeriodId = receiptPeriodId,
                    Source = JournalSource.AR, Reference = "ECL-CN-001", Status = JournalStatus.Posted
                });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journalId, GlAccountId = f.GlA,
                    Debit = 200m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 200m, BaseCredit = 0m },
                new JournalLine { JournalEntryId = journalId, GlAccountId = f.GlA,
                    Debit = 0m, Credit = 200m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 200m },
                new JournalLine { JournalEntryId = receiptJournalId, GlAccountId = f.GlA,
                    Debit = 50m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 50m, BaseCredit = 0m },
                new JournalLine { JournalEntryId = receiptJournalId, GlAccountId = f.GlA,
                    Debit = 0m, Credit = 50m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 50m },
                new JournalLine { JournalEntryId = creditNoteJournalId, GlAccountId = f.GlA,
                    Debit = 10m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 10m, BaseCredit = 0m },
                new JournalLine { JournalEntryId = creditNoteJournalId, GlAccountId = f.GlA,
                    Debit = 0m, Credit = 10m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 10m });
            var cancelledJournalId = Guid.NewGuid();
            var cancelledReversalId = Guid.NewGuid();
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = cancelledJournalId, CompanyId = f.CompanyA, EntryNo = "ECL-JE-CANCEL",
                    EntryDate = new DateTime(2026, 10, 1), PeriodId = receiptPeriodId, Source = JournalSource.AR,
                    Reference = "ECL-CANCELLED", Status = JournalStatus.Reversed },
                new JournalEntry { Id = cancelledReversalId, CompanyId = f.CompanyA, EntryNo = "ECL-JE-CANCEL-REV",
                    EntryDate = new DateTime(2026, 12, 21), PeriodId = receiptPeriodId, Source = JournalSource.AR,
                    Reference = "ECL-CANCELLED", Status = JournalStatus.Posted, ReversalOfId = cancelledJournalId });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = cancelledJournalId, GlAccountId = f.GlA, Debit = 300m, BaseDebit = 300m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = cancelledJournalId, GlAccountId = f.GlA, Credit = 300m, BaseCredit = 300m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = cancelledReversalId, GlAccountId = f.GlA, Credit = 300m, BaseCredit = 300m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = cancelledReversalId, GlAccountId = f.GlA, Debit = 300m, BaseDebit = 300m, Currency = "USD", ExchangeRate = 1m });
            seed.ArInvoices.AddRange(
                new ArInvoice
                {
                    Id = invoiceId, CompanyId = f.CompanyA, InvoiceNo = "ECL-POSTED", CustomerId = f.CustomerA,
                    InvoiceDate = new DateTime(2026, 10, 1), DueDate = new DateTime(2026, 11, 14),
                    Currency = "USD", ExchangeRate = 1m, Subtotal = 200m, Total = 200m,
                    Outstanding = 140m, Status = InvoiceStatus.Posted, JournalEntryId = journalId
                },
                new ArInvoice
                {
                    CompanyId = f.CompanyA, InvoiceNo = "ECL-DRAFT", CustomerId = f.CustomerA,
                    InvoiceDate = new DateTime(2026, 10, 1), DueDate = new DateTime(2026, 11, 14),
                    Currency = "USD", ExchangeRate = 1m, Subtotal = 500m, Total = 500m,
                    Outstanding = 500m, Status = InvoiceStatus.Draft
                },
                new ArInvoice
                {
                    CompanyId = f.CompanyA, InvoiceNo = "ECL-CANCELLED", CustomerId = f.CustomerA,
                    InvoiceDate = new DateTime(2026, 10, 1), DueDate = new DateTime(2026, 11, 14),
                    Currency = "USD", ExchangeRate = 1m, Subtotal = 300m, Total = 300m,
                    Outstanding = 300m, Status = InvoiceStatus.Cancelled, JournalEntryId = cancelledJournalId
                });
            seed.ArReceipts.Add(new ArReceipt
            {
                Id = receiptId, CompanyId = f.CompanyA, ReceiptNo = "ECL-RCPT-001",
                CustomerId = f.CustomerA, ReceiptDate = new DateTime(2026, 12, 15),
                Currency = "USD", Amount = 50m, PaymentMethod = PaymentMethod.BankTransfer,
                JournalEntryId = receiptJournalId
            });
            seed.ArReceiptAllocations.Add(new ArReceiptAllocation
            {
                ArReceiptId = receiptId, ArInvoiceId = invoiceId, AmountApplied = 50m
            });
            seed.ArCreditNotes.Add(new ArCreditNote
            {
                Id = creditNoteId, CompanyId = f.CompanyA, CreditNoteNo = "ECL-CN-001",
                ArInvoiceId = invoiceId, CustomerId = f.CustomerA, Amount = 10m,
                Reason = "Approved pricing adjustment", Status = "Posted",
                JournalEntryId = creditNoteJournalId
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(f.CompanyA, tenantId: f.TenantA);
        var ar = new ArService(context, Gl(context));
        var ap = new ApService(context, Gl(context));
        var notes = new NotesToFinancialStatementsService(context, ar, ap);
        var scenarios = new[]
        {
            new EclScenario("Base", 70m, new[]
            {
                new EclAgeingBand(0, 0, 1m), new EclAgeingBand(1, 30, 2m),
                new EclAgeingBand(31, 60, 5m), new EclAgeingBand(61, int.MaxValue, 20m)
            }),
            new EclScenario("Downside", 30m, new[]
            {
                new EclAgeingBand(0, 0, 2m), new EclAgeingBand(1, 30, 4m),
                new EclAgeingBand(31, 60, 10m), new EclAgeingBand(61, int.MaxValue, 30m)
            })
        };

        var ageingBeforeReceipt = await ar.GetAgeingAsync(f.CompanyA, new DateTime(2026, 12, 10));
        var ageingAfterReceipt = await ar.GetAgeingAsync(f.CompanyA, new DateTime(2026, 12, 31));
        Assert.Equal(200m, Assert.Single(ageingBeforeReceipt).Total);
        Assert.Equal(140m, Assert.Single(ageingAfterReceipt).Total);
        var result = await notes.CalculateReceivableExpectedCreditLossAsync(
            f.CompanyA, Guid.NewGuid(), new DateTime(2026, 12, 31), scenarios);

        Assert.Equal(140m, result.GrossExposure);
        Assert.Equal(7m, result.Scenarios[0].ExpectedLoss);
        Assert.Equal(14m, result.Scenarios[1].ExpectedLoss);
        Assert.Equal(9.1m, result.WeightedExpectedCreditLoss);
        Assert.Contains(result.SourceEvidenceReferences,
            reference => reference.Contains(invoiceId.ToString("N"), StringComparison.Ordinal));
        Assert.Contains(result.SourceEvidenceReferences,
            reference => reference.Contains(receiptJournalId.ToString("N"), StringComparison.Ordinal));
        Assert.Contains(result.SourceEvidenceReferences,
            reference => reference.Contains(creditNoteId.ToString("N"), StringComparison.Ordinal));
        Assert.Contains(result.SourceEvidenceReferences,
            reference => reference.Contains(creditNoteJournalId.ToString("N"), StringComparison.Ordinal));
    }


    [PostgresFact]
    public async Task Notes_include_IAS7_financing_liability_rollforward_reconciled_to_posted_GL()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        var cashId = Guid.NewGuid();
        var financingLiabilityId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var loanJournalId = Guid.NewGuid();
        var fxJournalId = Guid.NewGuid();
        var otherJournalId = Guid.NewGuid();
        await using (var seed = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = f.CompanyA, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cashId, CompanyId = f.CompanyA, Code = "1000-CASH", Name = "Cash at bank",
                    Type = GlAccountType.Asset, IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents },
                new GlAccount { Id = financingLiabilityId, CompanyId = f.CompanyA, Code = "2500-LOAN", Name = "Term loan",
                    Type = GlAccountType.Liability, CashFlowCategory = CashFlowCategory.Financing },
                new GlAccount { Id = expenseId, CompanyId = f.CompanyA, Code = "7100-FX", Name = "FX loss",
                    Type = GlAccountType.Expense },
                new GlAccount { Id = assetId, CompanyId = f.CompanyA, Code = "1600-ASSET", Name = "Equipment",
                    Type = GlAccountType.Asset, CashFlowCategory = CashFlowCategory.Investing });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = loanJournalId, CompanyId = f.CompanyA, EntryNo = "IAS7-LOAN-001",
                    EntryDate = new DateTime(2026, 2, 1), PeriodId = periodId, Source = JournalSource.Bank,
                    Reference = "LOAN-DRAW-001", Status = JournalStatus.Posted },
                new JournalEntry { Id = fxJournalId, CompanyId = f.CompanyA, EntryNo = "IAS7-FX-001",
                    EntryDate = new DateTime(2026, 6, 30), PeriodId = periodId, Source = JournalSource.FxRevaluation,
                    Reference = "LOAN-FX-REVAL", Status = JournalStatus.Posted },
                new JournalEntry { Id = otherJournalId, CompanyId = f.CompanyA, EntryNo = "IAS7-NONCASH-001",
                    EntryDate = new DateTime(2026, 9, 30), PeriodId = periodId, Source = JournalSource.Assets,
                    Reference = "LOAN-CAPITALISATION", Status = JournalStatus.Posted });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = loanJournalId, GlAccountId = cashId, Debit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m },
                new JournalLine { JournalEntryId = loanJournalId, GlAccountId = financingLiabilityId, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 100m },
                new JournalLine { JournalEntryId = fxJournalId, GlAccountId = expenseId, Debit = 10m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 10m },
                new JournalLine { JournalEntryId = fxJournalId, GlAccountId = financingLiabilityId, Credit = 10m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 10m },
                new JournalLine { JournalEntryId = otherJournalId, GlAccountId = assetId, Debit = 5m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 5m },
                new JournalLine { JournalEntryId = otherJournalId, GlAccountId = financingLiabilityId, Credit = 5m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 5m });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(f.CompanyA, tenantId: f.TenantA);
        var gl = Gl(context);
        var notes = new NotesToFinancialStatementsService(context, new ArService(context, gl), new ApService(context, gl));
        var result = await notes.GetNotesAsync(f.CompanyA, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));

        var movement = Assert.Single(result.FinancingLiabilityMovements);
        Assert.Equal("2500-LOAN", movement.AccountCode);
        Assert.Equal(0m, movement.OpeningBalance);
        Assert.Equal(100m, movement.FinancingCashFlows);
        Assert.Equal(10m, movement.ForeignExchangeChanges);
        Assert.Equal(5m, movement.OtherChanges);
        Assert.Equal(115m, movement.ClosingBalance);
        Assert.Equal(0m, movement.ReconciliationDifference);
        Assert.True(movement.RequiresOtherChangeExplanation);
        Assert.Contains(movement.OtherChangeSourceReferences, x => x.Contains("IAS7-NONCASH-001"));
        Assert.Contains("require preparer explanation", result.FinancingLiabilityMovementStatus,
            StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Ap_ageing_reconstructs_historical_balance_from_posted_payment_allocations()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        var invoicePeriodId = Guid.NewGuid();
        var invoiceJournalId = Guid.NewGuid();
        var paymentPeriodId = Guid.NewGuid();
        var paymentJournalId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        await using (var seed = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod { Id = invoicePeriodId, CompanyId = f.CompanyA, Year = 2026,
                    PeriodNo = 10, StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2026, 10, 31),
                    Status = PeriodStatus.Open },
                new AccountingPeriod { Id = paymentPeriodId, CompanyId = f.CompanyA, Year = 2026,
                    PeriodNo = 12, StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                    Status = PeriodStatus.Open });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = invoiceJournalId, CompanyId = f.CompanyA, EntryNo = "AP-INV-JE",
                    EntryDate = new DateTime(2026, 10, 15), PeriodId = invoicePeriodId,
                    Source = JournalSource.AP, Reference = "AP-AGE-001", Status = JournalStatus.Posted },
                new JournalEntry { Id = paymentJournalId, CompanyId = f.CompanyA, EntryNo = "AP-PAY-JE",
                    EntryDate = new DateTime(2026, 12, 15), PeriodId = paymentPeriodId,
                    Source = JournalSource.AP, Reference = "AP-PAY-001", Status = JournalStatus.Posted });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = invoiceJournalId, GlAccountId = f.GlA,
                    Debit = 200m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 200m, BaseCredit = 0m },
                new JournalLine { JournalEntryId = invoiceJournalId, GlAccountId = f.GlA,
                    Debit = 0m, Credit = 200m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 200m },
                new JournalLine { JournalEntryId = paymentJournalId, GlAccountId = f.GlA,
                    Debit = 50m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 50m, BaseCredit = 0m },
                new JournalLine { JournalEntryId = paymentJournalId, GlAccountId = f.GlA,
                    Debit = 0m, Credit = 50m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 50m });
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = invoiceId, CompanyId = f.CompanyA, InvoiceNo = "AP-AGE-001",
                SupplierId = f.SupplierA, InvoiceDate = new DateTime(2026, 10, 15),
                DueDate = new DateTime(2026, 11, 14), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 200m, VatAmount = 0m, WhtAmount = 0m, Total = 200m,
                Outstanding = 150m, Status = InvoiceStatus.Posted, JournalEntryId = invoiceJournalId
            });
            seed.ApPayments.Add(new ApPayment
            {
                Id = paymentId, CompanyId = f.CompanyA, PaymentNo = "AP-PAY-001",
                SupplierId = f.SupplierA, PaymentDate = new DateTime(2026, 12, 15),
                Currency = "USD", Amount = 50m, PaymentMethod = PaymentMethod.BankTransfer,
                JournalEntryId = paymentJournalId
            });
            seed.ApPaymentAllocations.Add(new ApPaymentAllocation
            {
                ApPaymentId = paymentId, ApInvoiceId = invoiceId, AmountApplied = 50m
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(f.CompanyA, tenantId: f.TenantA);
        var ap = new ApService(context, Gl(context));
        var beforePayment = await ap.GetAgeingAsync(f.CompanyA, new DateTime(2026, 12, 10));
        var afterPayment = await ap.GetAgeingAsync(f.CompanyA, new DateTime(2026, 12, 31));
        Assert.Equal(200m, Assert.Single(beforePayment).Total);
        Assert.Equal(150m, Assert.Single(afterPayment).Total);
    }


    [PostgresFact]
    public async Task Supplier_finance_register_preserves_provider_payment_events_and_blocks_cross_company_or_excess_amounts()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        var invoiceAId = Guid.NewGuid();
        var invoiceBId = Guid.NewGuid();
        var arrangementId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            var supplierBId = Guid.NewGuid();
            seed.Suppliers.Add(new Supplier
            {
                Id = supplierBId, CompanyId = f.CompanyB, Code = "AP-COMPANY-B",
                Name = "AP supplier B", Currency = "USD"
            });
            seed.ApInvoices.AddRange(
                new ApInvoice
                {
                    Id = invoiceAId, CompanyId = f.CompanyA, SupplierId = f.SupplierA,
                    InvoiceNo = "SF-AP-A-001", InvoiceDate = new DateTime(2026, 10, 1),
                    DueDate = new DateTime(2026, 10, 31), Currency = "USD", ExchangeRate = 1m,
                    Subtotal = 100m, Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted
                },
                new ApInvoice
                {
                    Id = invoiceBId, CompanyId = f.CompanyB, SupplierId = supplierBId,
                    InvoiceNo = "SF-AP-B-001", InvoiceDate = new DateTime(2026, 10, 1),
                    DueDate = new DateTime(2026, 10, 31), Currency = "USD", ExchangeRate = 1m,
                    Subtotal = 100m, Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted
                });
            seed.SupplierFinanceArrangements.Add(new SupplierFinanceArrangement
            {
                Id = arrangementId, CompanyId = f.CompanyA, ArrangementReference = "SF-2026-001",
                FinanceProviderName = "Finance Provider A", TermsAndConditions = "Provider pays approved suppliers; company settles on extended due date.",
                EffectiveFrom = new DateTime(2026, 1, 1), IsActive = true
            });
            await seed.SaveChangesAsync();
            seed.SupplierFinanceLiabilities.Add(new SupplierFinanceLiability
            {
                Id = liabilityId, CompanyId = f.CompanyA, ArrangementId = arrangementId,
                ApInvoiceId = invoiceAId, EntityPaymentDueDate = new DateTime(2026, 11, 30),
                StatementOfFinancialPositionLineItem = "Trade and other payables"
            });
            await seed.SaveChangesAsync();
            seed.SupplierFinanceProviderPayments.AddRange(
                new SupplierFinanceProviderPayment
                {
                    CompanyId = f.CompanyA, SupplierFinanceLiabilityId = liabilityId,
                    Amount = 35m, PaymentDate = new DateTime(2026, 10, 5), ProviderReference = "PROVIDER-A-001"
                },
                new SupplierFinanceProviderPayment
                {
                    CompanyId = f.CompanyA, SupplierFinanceLiabilityId = liabilityId,
                    Amount = 25m, PaymentDate = new DateTime(2026, 10, 8), ProviderReference = "PROVIDER-A-002"
                });
            await seed.SaveChangesAsync();
        }

        await using (var verify = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            var payments = await verify.SupplierFinanceProviderPayments
                .Where(x => x.SupplierFinanceLiabilityId == liabilityId).OrderBy(x => x.PaymentDate).ToListAsync();
            Assert.Equal(2, payments.Count);
            Assert.Equal(60m, payments.Sum(x => x.Amount));
        }

        await using (var crossCompany = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            crossCompany.SupplierFinanceLiabilities.Add(new SupplierFinanceLiability
            {
                CompanyId = f.CompanyA, ArrangementId = arrangementId, ApInvoiceId = invoiceBId,
                EntityPaymentDueDate = new DateTime(2026, 11, 30),
                StatementOfFinancialPositionLineItem = "Trade and other payables"
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => crossCompany.SaveChangesAsync());
        }

        await using (var excessive = db.NewContext(f.CompanyA, tenantId: f.TenantA))
        {
            excessive.SupplierFinanceProviderPayments.Add(new SupplierFinanceProviderPayment
            {
                CompanyId = f.CompanyA, SupplierFinanceLiabilityId = liabilityId,
                Amount = 41m, PaymentDate = new DateTime(2026, 10, 9), ProviderReference = "PROVIDER-A-003"
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => excessive.SaveChangesAsync());
        }
    }
}
