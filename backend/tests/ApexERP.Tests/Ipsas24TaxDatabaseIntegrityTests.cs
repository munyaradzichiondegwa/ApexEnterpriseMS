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

public sealed class Ipsas24TaxDatabaseIntegrityTests
{
    private static readonly DateTime InvoiceDate = new(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);

    private static GlPostingService Gl(ApexErpDbContext db) =>
        new(db, new AuditService(db), new JournalControlOptions());

    private static async Task AssertIntegrityRejectedAsync(TestDb db, string sql)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.ExecuteDatabaseAsync(sql));
        Assert.Equal("23514", error.SqlState);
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
    public async Task Invoice_tax_components_must_match_the_posted_invoice_journal_and_exact_taxable_line()
    {
        await using var db = await TestDb.CreateAsync();
        var company = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var taxCodeId = Guid.NewGuid();
        var revenue = new GlAccount
        {
            CompanyId = company, Code = "4000", Name = "Revenue", Type = GlAccountType.Income
        };
        var arControl = new GlAccount
        {
            CompanyId = company, Code = "1100", Name = "AR Control", Type = GlAccountType.Asset
        };
        var vatOutput = new GlAccount
        {
            CompanyId = company, Code = "2100", Name = "VAT Output", Type = GlAccountType.Liability
        };
        var taxCode = new TaxCode
        {
            Id = taxCodeId, CompanyId = company, Code = "VAT15", Name = "VAT 15%",
            Rate = 0.15m, Type = TaxType.VAT, IsActive = true,
            EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var mapping = new TaxAccountMapping
        {
            CompanyId = company, TaxType = TaxType.VAT, Purpose = "AR-VAT-OUTPUT",
            TaxCodeId = taxCodeId, GlAccountId = vatOutput.Id, VersionNumber = 1,
            EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Status = TaxConfigurationStatus.Approved,
            SubmittedBy = Guid.NewGuid(), SubmittedAt = InvoiceDate.AddDays(-1),
            ApprovedBy = Guid.NewGuid(), ApprovedAt = InvoiceDate.AddDays(-1)
        };

        await using var seed = db.NewContext(company);
        seed.GlAccounts.AddRange(revenue, arControl, vatOutput);
        seed.Customers.Add(new Customer
        {
            Id = customerId, CompanyId = company, Code = "C-TAX-DB", Name = "Tax integrity customer"
        });
        seed.TaxCodes.Add(taxCode);
        seed.TaxAccountMappings.Add(mapping);
        await seed.SaveChangesAsync();

        Guid invoiceId;
        Guid taxableLineId;
        Guid untaxedLineId;
        Guid invoiceJournalEntryId;
        Guid invoiceTaxJournalLineId;
        Guid otherInvoiceJournalEntryId;
        Guid otherInvoiceTaxJournalLineId;

        var ar = new ArService(seed, Gl(seed));
        var invoice = await ar.CreateInvoiceAsync(company, customerId, InvoiceDate, "USD", 1m,
            new[]
            {
                new ArInvoiceLineRequest("Taxable service", 1m, 100m, taxCodeId, revenue.Id),
                new ArInvoiceLineRequest("Non-taxable service", 1m, 100m, null, revenue.Id)
            }, vatOutput.Id);
        invoiceId = invoice.Id;
        taxableLineId = invoice.Lines.Single(x => x.TaxCodeId == taxCodeId).Id;
        untaxedLineId = invoice.Lines.Single(x => x.TaxCodeId == null).Id;
        await ar.PostInvoiceAsync(company, invoice.Id, arControl.Id, vatOutput.Id);

        var otherInvoice = await ar.CreateInvoiceAsync(company, customerId, InvoiceDate, "USD", 1m,
            new[]
            {
                new ArInvoiceLineRequest("Other taxable service", 1m, 100m, taxCodeId, revenue.Id)
            }, vatOutput.Id);
        await ar.PostInvoiceAsync(company, otherInvoice.Id, arControl.Id, vatOutput.Id);

        var originalTaxComponent = await seed.InvoiceTaxComponents.SingleAsync(x =>
            x.InvoiceKind == "AR" && x.InvoiceId == invoiceId);
        var otherTaxComponent = await seed.InvoiceTaxComponents.SingleAsync(x =>
            x.InvoiceKind == "AR" && x.InvoiceId == otherInvoice.Id);
        invoiceJournalEntryId = originalTaxComponent.JournalEntryId;
        invoiceTaxJournalLineId = originalTaxComponent.JournalLineId;
        otherInvoiceJournalEntryId = otherTaxComponent.JournalEntryId;
        otherInvoiceTaxJournalLineId = otherTaxComponent.JournalLineId;

        await AssertIntegrityRejectedAsync(db, $"""
            INSERT INTO public."InvoiceTaxComponents"
                ("Id", "CompanyId", "InvoiceKind", "InvoiceId", "InvoiceLineId", "TaxCodeId",
                 "TaxType", "TaxableBase", "Rate", "Amount", "GlAccountId", "TaxAccountMappingId",
                 "MappingVersionNumber", "JournalEntryId", "JournalLineId", "CreatedAt")
            VALUES
                ('{Guid.NewGuid()}', '{company}', 'AR', '{invoiceId}', '{taxableLineId}', '{taxCodeId}',
                 0, 100, 0.15, 15, '{vatOutput.Id}', '{mapping.Id}', 1,
                 '{otherInvoiceJournalEntryId}', '{otherInvoiceTaxJournalLineId}', NOW());
            """);

        await AssertIntegrityRejectedAsync(db, $"""
            INSERT INTO public."InvoiceTaxComponents"
                ("Id", "CompanyId", "InvoiceKind", "InvoiceId", "InvoiceLineId", "TaxCodeId",
                 "TaxType", "TaxableBase", "Rate", "Amount", "GlAccountId", "TaxAccountMappingId",
                 "MappingVersionNumber", "JournalEntryId", "JournalLineId", "CreatedAt")
            VALUES
                ('{Guid.NewGuid()}', '{company}', 'AR', '{invoiceId}', '{untaxedLineId}', '{taxCodeId}',
                 0, 100, 0.15, 15, '{vatOutput.Id}', '{mapping.Id}', 1,
                 '{invoiceJournalEntryId}', '{invoiceTaxJournalLineId}', NOW());
            """);
    }

    [PostgresFact]
    public async Task Separate_tax_budget_classification_requires_a_budget_gl_account_and_fund_centre()
    {
        await using var db = await TestDb.CreateAsync();
        var company = Guid.NewGuid();
        var budgetAccount = new GlAccount
        {
            CompanyId = company, Code = "2200", Name = "Tax budget classification", Type = GlAccountType.Expense
        };

        await using (var seed = db.NewContext(company))
        {
            seed.GlAccounts.Add(budgetAccount);
            await seed.SaveChangesAsync();
        }

        await AssertIntegrityRejectedAsync(db, $"""
            INSERT INTO public."PublicSectorTaxBudgetPolicies"
                ("Id", "CompanyId", "TaxType", "TaxCodeId", "Treatment", "BudgetGlAccountId",
                 "FundCentreId", "CostCentreId", "VersionNumber", "EffectiveFrom", "Status", "CreatedAt")
            VALUES
                ('{Guid.NewGuid()}', '{company}', 1, NULL, 2, '{budgetAccount.Id}',
                 NULL, NULL, 1, '2026-01-01T00:00:00Z', 0, NOW());
            """);
    }

    [PostgresFact]
    public async Task Tax_allocation_migration_preserves_an_equivalent_preexisting_journal_line_tax_code_column_on_rollback()
    {
        const string baseline = "20261128230000_AddIpsas24InvoiceLineCostCentres";
        const string taxAllocationMigration = "20261128240000_AddIpsas24TaxAllocationControls";
        const string column = """
            SELECT COUNT(*) FROM information_schema.columns
            WHERE table_schema='public' AND table_name='JournalLines' AND column_name='TaxCodeId';
            """;
        await using var db = await TestDb.CreateAsync(baseline);
        await db.ExecuteDatabaseAsync(
            """ALTER TABLE public."JournalLines" ADD COLUMN "TaxCodeId" uuid NULL;""");

        await using var context = db.NewContext(null);
        var migrator = context.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(taxAllocationMigration);

        Assert.Equal(1L, await ScalarAsync(db, column));
        Assert.Null(await ReadJournalLineTaxCodeCommentAsync(db));

        await migrator.MigrateAsync(baseline);

        Assert.Equal(1L, await ScalarAsync(db, column));
        Assert.Null(await ReadJournalLineTaxCodeCommentAsync(db));
    }

    [PostgresFact]
    public async Task Tax_allocation_migration_removes_only_the_journal_line_tax_code_column_it_created()
    {
        const string baseline = "20261128230000_AddIpsas24InvoiceLineCostCentres";
        const string taxAllocationMigration = "20261128240000_AddIpsas24TaxAllocationControls";
        const string column = """
            SELECT COUNT(*) FROM information_schema.columns
            WHERE table_schema='public' AND table_name='JournalLines' AND column_name='TaxCodeId';
            """;
        const string ownershipMarker =
            "apexerp-migration-owned:20261128240000_AddIpsas24TaxAllocationControls";
        await using var db = await TestDb.CreateAsync(baseline);
        await using var context = db.NewContext(null);
        var migrator = context.Database.GetService<IMigrator>();

        await migrator.MigrateAsync(taxAllocationMigration);

        Assert.Equal(1L, await ScalarAsync(db, column));
        Assert.Equal(ownershipMarker, await ReadJournalLineTaxCodeCommentAsync(db));

        await migrator.MigrateAsync(baseline);

        Assert.Equal(0L, await ScalarAsync(db, column));
        Assert.Null(await ReadJournalLineTaxCodeCommentAsync(db));
    }

    [PostgresFact]
    public async Task Tax_allocation_migration_rejects_an_incompatible_preexisting_journal_line_tax_code_column()
    {
        const string baseline = "20261128230000_AddIpsas24InvoiceLineCostCentres";
        const string taxAllocationMigration = "20261128240000_AddIpsas24TaxAllocationControls";
        await using var db = await TestDb.CreateAsync(baseline);
        await db.ExecuteDatabaseAsync(
            """ALTER TABLE public."JournalLines" ADD COLUMN "TaxCodeId" text NULL;""");

        await using var context = db.NewContext(null);
        var migrator = context.Database.GetService<IMigrator>();
        var error = await Assert.ThrowsAsync<PostgresException>(
            () => migrator.MigrateAsync(taxAllocationMigration));

        Assert.Equal("P0001", error.SqlState);
        Assert.Equal("text", await ReadJournalLineTaxCodeDataTypeAsync(db));
        Assert.Equal(0L, await ScalarAsync(db, """
            SELECT COUNT(*) FROM information_schema.tables
            WHERE table_schema='public' AND table_name='TaxAccountMappings';
            """));
    }

    private static async Task<string?> ReadJournalLineTaxCodeCommentAsync(TestDb db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT col_description(a.attrelid, a.attnum)
            FROM pg_attribute a
            WHERE a.attrelid = 'public."JournalLines"'::regclass
              AND a.attname = 'TaxCodeId'
              AND NOT a.attisdropped;
            """;
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    private static async Task<string?> ReadJournalLineTaxCodeDataTypeAsync(TestDb db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT data_type FROM information_schema.columns
            WHERE table_schema='public' AND table_name='JournalLines' AND column_name='TaxCodeId';
            """;
        return (string?)await command.ExecuteScalarAsync();
    }

    [PostgresFact]
    public async Task Tax_referential_integrity_migration_rejects_existing_cross_company_journal_line_tax_codes()
    {
        const string baseline = "20261128240000_AddIpsas24TaxAllocationControls";
        const string taxMigration = "20261211120000_EnforceIpsas24TaxReferentialIntegrity";
        await using var db = await TestDb.CreateAsync(baseline);
        var journalCompany = Guid.NewGuid();
        var taxCodeCompany = Guid.NewGuid();
        var taxCodeId = Guid.NewGuid();

        await using (var taxContext = db.NewContext(taxCodeCompany))
        {
            taxContext.TaxCodes.Add(new TaxCode
            {
                Id = taxCodeId, CompanyId = taxCodeCompany, Code = "VAT-OTHER",
                Name = "Other company VAT", Rate = 0.15m, Type = TaxType.VAT,
                IsActive = true,
                EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            });
            await taxContext.SaveChangesAsync();
        }

        // This migration baseline predates the later ProjectId column. Add that nullable
        // column only to this isolated fixture so the current EF posting service can seed the
        // historical cross-company tax-code reference without changing the tax migration.
        await db.ExecuteDatabaseAsync(
            """ALTER TABLE public."JournalLines" ADD COLUMN "ProjectId" uuid NULL;""");

        await using (var journalContext = db.NewContext(journalCompany))
        {
            var cash = new GlAccount
            {
                CompanyId = journalCompany, Code = "1000", Name = "Cash",
                Type = GlAccountType.Asset
            };
            var revenue = new GlAccount
            {
                CompanyId = journalCompany, Code = "4000", Name = "Revenue",
                Type = GlAccountType.Income
            };
            journalContext.GlAccounts.AddRange(cash, revenue);
            await journalContext.SaveChangesAsync();

            var legacyJournal = await Gl(journalContext).PostAsync(
                journalCompany,
                InvoiceDate,
                JournalSource.Manual,
                "Cross-company tax-code preflight",
                null,
                new[]
                {
                    new GlLineRequest(cash.Id, 100m, 0m, "USD", 1m),
                    new GlLineRequest(revenue.Id, 0m, 100m, "USD", 1m)
                });
            // Simulate a pre-control legacy row directly: the current GL posting
            // boundary correctly rejects cross-company tax codes before they can be
            // introduced through the application service.
            await db.ExecuteDatabaseAsync($"""
                ALTER TABLE public."JournalLines" DISABLE TRIGGER USER;
                UPDATE public."JournalLines"
                SET "TaxCodeId" = '{taxCodeId}'
                WHERE "JournalEntryId" = '{legacyJournal.Id}'
                  AND "GlAccountId" = '{cash.Id}';
                ALTER TABLE public."JournalLines" ENABLE TRIGGER USER;
                """);
        }

        Assert.Equal(1L, await ScalarAsync(db, $"""
            SELECT COUNT(*) FROM public."JournalLines" l
            JOIN public."JournalEntries" j ON j."Id" = l."JournalEntryId"
            JOIN public."TaxCodes" t ON t."Id" = l."TaxCodeId"
            WHERE j."CompanyId" = '{journalCompany}'::uuid
              AND t."CompanyId" = '{taxCodeCompany}'::uuid;
            """));

        await using var context = db.NewContext(null);
        var migrator = context.Database.GetService<IMigrator>();
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(taxMigration));

        Assert.Equal("23514", error.SqlState);
        Assert.Equal(0L, await ScalarAsync(db, """
            SELECT COUNT(*) FROM pg_constraint
            WHERE conname = 'FK_JournalLines_TaxCodes_TaxCodeId';
            """));
        Assert.Equal(0L, await ScalarAsync(db, $"""
            SELECT COUNT(*) FROM public."__EFMigrationsHistory"
            WHERE "MigrationId" = '{taxMigration}';
            """));
    }

    [PostgresFact]
    public async Task Tax_referential_integrity_migration_rolls_back_and_reapplies_cleanly()
    {
        const string baseline = "20261210110000_ProtectIfrs18ExpenseDisclosureSnapshots";
        const string taxMigration = "20261211120000_EnforceIpsas24TaxReferentialIntegrity";
        await using var db = await TestDb.CreateAsync(baseline);
        await using var context = db.NewContext(null);
        var migrator = context.Database.GetService<IMigrator>();

        await migrator.MigrateAsync(taxMigration);
        await AssertTaxMigrationObjectsAsync(db, expected: true);

        await migrator.MigrateAsync(baseline);
        await AssertTaxMigrationObjectsAsync(db, expected: false);

        var policyCheck = await ReadPolicyCheckDefinitionAsync(db);
        Assert.DoesNotContain("FundCentreId", policyCheck);

        await migrator.MigrateAsync(taxMigration);
        await AssertTaxMigrationObjectsAsync(db, expected: true);
        policyCheck = await ReadPolicyCheckDefinitionAsync(db);
        Assert.Contains("FundCentreId", policyCheck);
    }

    private static async Task AssertTaxMigrationObjectsAsync(TestDb db, bool expected)
    {
        const string foreignKeys = """
            SELECT COUNT(*) FROM pg_constraint
            WHERE conname IN (
                'FK_TaxAccountMappings_TaxCodes_TaxCodeId',
                'FK_TaxAccountMappings_GlAccounts_GlAccountId',
                'FK_PublicSectorTaxBudgetPolicies_TaxCodes_TaxCodeId',
                'FK_PublicSectorTaxBudgetPolicies_GlAccounts_BudgetGlAccountId',
                'FK_PublicSectorTaxBudgetPolicies_FundCentres_FundCentreId',
                'FK_PublicSectorTaxBudgetPolicies_CostCentres_CostCentreId',
                'FK_InvoiceTaxComponents_TaxCodes_TaxCodeId',
                'FK_InvoiceTaxComponents_GlAccounts_GlAccountId',
                'FK_InvoiceTaxComponents_TaxAccountMappings_MappingId',
                'FK_InvoiceTaxComponents_JournalEntries_JournalEntryId',
                'FK_InvoiceTaxComponents_JournalLines_JournalLineId',
                'FK_SettlementComponentAllocations_InvoiceTaxComponents_TaxComponentId',
                'FK_JournalLines_TaxCodes_TaxCodeId'
            );
            """;
        const string triggers = """
            SELECT COUNT(*) FROM pg_trigger
            WHERE NOT tgisinternal AND tgname IN (
                'TR_TaxAccountMappings_ValidateReferences',
                'TR_PublicSectorTaxBudgetPolicies_ValidateReferences',
                'TR_JournalLines_ValidateTaxCode',
                'TR_InvoiceTaxComponents_ValidateReferences',
                'TR_SettlementComponentAllocations_ValidateReferences',
                'TR_InvoiceTaxComponents_Immutable',
                'TR_SettlementComponentAllocations_Immutable',
                'TR_TaxAccountMappings_ApprovedImmutable',
                'TR_PublicSectorTaxBudgetPolicies_ApprovedImmutable'
            );
            """;
        const string functions = """
            SELECT COUNT(*) FROM pg_proc p
            JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'public' AND p.proname IN (
                'apex_validate_tax_account_mapping',
                'apex_validate_tax_budget_policy',
                'apex_validate_journal_line_tax_code',
                'apex_validate_invoice_tax_component',
                'apex_validate_settlement_component_allocation',
                'apex_guard_ipsas24_tax_evidence_mutation'
            );
            """;
        const string lineKind = """
            SELECT COUNT(*) FROM pg_constraint
            WHERE conname = 'CK_InvoiceTaxComponents_LineKind';
            """;

        Assert.Equal(expected ? 13L : 0L, await ScalarAsync(db, foreignKeys));
        Assert.Equal(expected ? 9L : 0L, await ScalarAsync(db, triggers));
        Assert.Equal(expected ? 6L : 0L, await ScalarAsync(db, functions));
        Assert.Equal(expected ? 1L : 0L, await ScalarAsync(db, lineKind));
    }

    private static async Task<string> ReadPolicyCheckDefinitionAsync(TestDb db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT pg_get_constraintdef(oid)
            FROM pg_constraint
            WHERE conname = 'CK_PublicSectorTaxBudgetPolicies_Separate';
            """;
        return (string)(await command.ExecuteScalarAsync() ?? string.Empty);
    }
}
