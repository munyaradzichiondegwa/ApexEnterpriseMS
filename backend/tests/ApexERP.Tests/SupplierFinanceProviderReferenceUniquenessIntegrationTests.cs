using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class SupplierFinanceProviderReferenceUniquenessIntegrationTests
{
    [PostgresFact]
    public async Task Provider_payment_references_are_case_insensitively_unique_per_company_and_liability()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();
        const string indexName = "UX_SupplierFinanceProviderPayments_CompanyId_LiabilityId_ProviderReference_CI";

        // Isolate the unique-index contract from the separate liability/company trigger contract.
        await db.ExecuteDatabaseAsync("""
            ALTER TABLE public."SupplierFinanceProviderPayments"
            DISABLE TRIGGER trg_supplier_finance_provider_payment_company;
            """);
        try
        {
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."SupplierFinanceProviderPayments"
                    ("Id", "CompanyId", "SupplierFinanceLiabilityId", "Amount", "PaymentDate",
                     "ProviderReference", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{companyId}', '{liabilityId}', 10,
                     '2026-12-31T00:00:00Z', 'PAY-ABC', NOW());
                """);

            var duplicate = await Assert.ThrowsAsync<PostgresException>(() =>
                db.ExecuteDatabaseAsync($"""
                    INSERT INTO public."SupplierFinanceProviderPayments"
                        ("Id", "CompanyId", "SupplierFinanceLiabilityId", "Amount", "PaymentDate",
                         "ProviderReference", "CreatedAt")
                    VALUES
                        ('{Guid.NewGuid()}', '{companyId}', '{liabilityId}', 10,
                         '2026-12-31T00:00:00Z', 'pay-abc', NOW());
                    """));

            Assert.Equal("23505", duplicate.SqlState);
            Assert.Equal(indexName, duplicate.ConstraintName);

            // The uniqueness scope remains company + liability, not a global provider-reference namespace.
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."SupplierFinanceProviderPayments"
                    ("Id", "CompanyId", "SupplierFinanceLiabilityId", "Amount", "PaymentDate",
                     "ProviderReference", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{companyId}', '{Guid.NewGuid()}', 10,
                     '2026-12-31T00:00:00Z', 'PAY-ABC', NOW()),
                    ('{Guid.NewGuid()}', '{Guid.NewGuid()}', '{liabilityId}', 10,
                     '2026-12-31T00:00:00Z', 'PAY-ABC', NOW());
                """);
        }
        finally
        {
            await db.ExecuteDatabaseAsync("""
                ALTER TABLE public."SupplierFinanceProviderPayments"
                ENABLE TRIGGER trg_supplier_finance_provider_payment_company;
                """);
        }
    }


    [PostgresFact]
    public async Task Migration_fails_closed_when_legacy_case_only_provider_reference_duplicates_exist()
    {
        await using var db = await TestDb.CreateAsync("20261231200000_AddFixedAssetAvailableForUseDate");
        var companyId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();

        await db.ExecuteDatabaseAsync("""
            ALTER TABLE public."SupplierFinanceProviderPayments"
            DISABLE TRIGGER trg_supplier_finance_provider_payment_company;
            """);
        try
        {
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."SupplierFinanceProviderPayments"
                    ("Id", "CompanyId", "SupplierFinanceLiabilityId", "Amount", "PaymentDate",
                     "ProviderReference", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{companyId}', '{liabilityId}', 10,
                     '2026-12-31T00:00:00Z', 'PAY-ABC', NOW()),
                    ('{Guid.NewGuid()}', '{companyId}', '{liabilityId}', 10,
                     '2026-12-31T00:00:00Z', 'pay-abc', NOW());
                """);
        }
        finally
        {
            await db.ExecuteDatabaseAsync("""
                ALTER TABLE public."SupplierFinanceProviderPayments"
                ENABLE TRIGGER trg_supplier_finance_provider_payment_company;
                """);
        }

        await using var context = db.NewContext(null);
        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        var migrationFailure = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync());

        Assert.Equal("P0001", migrationFailure.SqlState);
        Assert.Contains("existing case-only duplicates must be reconciled", migrationFailure.Message,
            StringComparison.OrdinalIgnoreCase);

        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM public."__EFMigrationsHistory"
                 WHERE "MigrationId" = '20261231210000_EnforceCaseInsensitiveSupplierFinanceProviderReference'),
                (SELECT COUNT(*) FROM pg_indexes
                 WHERE schemaname = 'public'
                   AND indexname = 'IX_SupplierFinanceProviderPayments_CompanyId_SupplierFinanceLiabilityId_ProviderReference'),
                (SELECT COUNT(*) FROM pg_indexes
                 WHERE schemaname = 'public'
                   AND indexname = 'UX_SupplierFinanceProviderPayments_CompanyId_LiabilityId_ProviderReference_CI');
            """;
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(0L, reader.GetInt64(0));
        Assert.Equal(1L, reader.GetInt64(1));
        Assert.Equal(0L, reader.GetInt64(2));
    }
}