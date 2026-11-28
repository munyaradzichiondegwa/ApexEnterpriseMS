using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261128350000_AddBankStatementProviderAuthenticationMetadata")]
public sealed class AddBankStatementProviderAuthenticationMetadata : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AuthenticationProviderCode",
            table: "BankStatementImportBatches",
            type: "character varying(80)",
            maxLength: 80,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ProviderVerifiedSha256",
            table: "BankStatementImportBatches",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.DropCheckConstraint(
            name: "CK_BankStatementBatch_Authentication",
            table: "BankStatementImportBatches");

        migrationBuilder.AddCheckConstraint(
            name: "CK_BankStatementBatch_Authentication",
            table: "BankStatementImportBatches",
            sql: "(\"Status\" = 0 AND \"AuthenticationMethod\" = 0 AND \"AuthenticatedBy\" IS NULL AND \"AuthenticatedAt\" IS NULL AND \"AuthenticationEvidenceReference\" IS NULL AND \"AuthenticationProviderCode\" IS NULL AND \"ProviderVerifiedSha256\" IS NULL) OR (\"Status\" IN (1,2) AND \"AuthenticationMethod\" = 1 AND \"AuthenticatedBy\" IS NOT NULL AND \"AuthenticatedAt\" IS NOT NULL AND \"AuthenticationEvidenceReference\" IS NOT NULL AND \"AuthenticationProviderCode\" IS NULL AND \"ProviderVerifiedSha256\" IS NULL) OR (\"Status\" IN (1,2) AND \"AuthenticationMethod\" IN (2,3) AND \"AuthenticatedBy\" IS NOT NULL AND \"AuthenticatedAt\" IS NOT NULL AND \"AuthenticationEvidenceReference\" IS NOT NULL AND length(trim(\"AuthenticationProviderCode\")) > 0 AND \"ProviderVerifiedSha256\" = \"Sha256\") OR \"Status\" = 3");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_BankStatementBatch_Authentication",
            table: "BankStatementImportBatches");

        migrationBuilder.DropColumn(name: "AuthenticationProviderCode", table: "BankStatementImportBatches");
        migrationBuilder.DropColumn(name: "ProviderVerifiedSha256", table: "BankStatementImportBatches");

        migrationBuilder.AddCheckConstraint(
            name: "CK_BankStatementBatch_Authentication",
            table: "BankStatementImportBatches",
            sql: "(\"Status\" = 0 AND \"AuthenticationMethod\" = 0 AND \"AuthenticatedBy\" IS NULL AND \"AuthenticatedAt\" IS NULL AND \"AuthenticationEvidenceReference\" IS NULL) OR (\"Status\" IN (1,2) AND \"AuthenticationMethod\" = 1 AND \"AuthenticatedBy\" IS NOT NULL AND \"AuthenticatedAt\" IS NOT NULL AND \"AuthenticationEvidenceReference\" IS NOT NULL) OR \"Status\" = 3");
    }
}
