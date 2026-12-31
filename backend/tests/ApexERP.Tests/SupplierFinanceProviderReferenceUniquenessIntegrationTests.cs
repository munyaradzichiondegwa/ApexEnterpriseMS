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
}