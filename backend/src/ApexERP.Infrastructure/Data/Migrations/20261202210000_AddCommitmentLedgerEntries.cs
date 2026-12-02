using System;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261202210000_AddCommitmentLedgerEntries")]
public sealed class AddCommitmentLedgerEntries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CommitmentLedgerEntries",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                CommitmentId = table.Column<Guid>(type: "uuid", nullable: false),
                Sequence = table.Column<long>(type: "bigint", nullable: false),
                EventType = table.Column<string>(type: "text", nullable: false),
                AmountDelta = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                RealisedAmountDelta = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                OutstandingAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                Reason = table.Column<string>(type: "text", nullable: false),
                SourceReference = table.Column<string>(type: "text", nullable: false),
                ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CommitmentLedgerEntries", x => x.Id);
                table.CheckConstraint("CK_CommitmentLedgerEntry_Amounts", "\"AmountDelta\" >= 0 AND \"RealisedAmountDelta\" >= 0 AND \"OutstandingAmount\" >= 0");
                table.ForeignKey("FK_CommitmentLedgerEntry_Commitment", x => x.CommitmentId,
                    "Commitments", "Id", onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex("UX_CommitmentLedgerEntry_Sequence", "CommitmentLedgerEntries",
            new[] { "CompanyId", "CommitmentId", "Sequence" }, unique: true);
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION fn_prevent_commitment_ledger_mutation()
            RETURNS trigger LANGUAGE plpgsql AS $ledger$
            BEGIN
                RAISE EXCEPTION 'Commitment ledger entries are append-only; updates and deletes are prohibited.';
            END;
            $ledger$;
            CREATE TRIGGER "TR_CommitmentLedgerEntries_AppendOnly"
            BEFORE UPDATE OR DELETE ON "CommitmentLedgerEntries"
            FOR EACH ROW EXECUTE FUNCTION fn_prevent_commitment_ledger_mutation();
            CREATE TRIGGER "TR_CommitmentLedgerEntries_NoTruncate"
            BEFORE TRUNCATE ON "CommitmentLedgerEntries"
            FOR EACH STATEMENT EXECUTE FUNCTION fn_prevent_commitment_ledger_mutation();
            CREATE OR REPLACE FUNCTION fn_guard_commitment_ledger_tenant()
            RETURNS trigger LANGUAGE plpgsql AS $tenant$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM "Commitments"
                    WHERE "Id" = NEW."CommitmentId" AND "CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'Commitment ledger entry company must match its commitment company.';
                END IF;
                RETURN NEW;
            END;
            $tenant$;
            CREATE TRIGGER "TR_CommitmentLedgerEntries_Tenant"
            BEFORE INSERT ON "CommitmentLedgerEntries"
            FOR EACH ROW EXECUTE FUNCTION fn_guard_commitment_ledger_tenant();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS "TR_CommitmentLedgerEntries_Tenant" ON "CommitmentLedgerEntries";
            DROP FUNCTION IF EXISTS fn_guard_commitment_ledger_tenant();
            DROP TRIGGER IF EXISTS "TR_CommitmentLedgerEntries_NoTruncate" ON "CommitmentLedgerEntries";
            DROP TRIGGER IF EXISTS "TR_CommitmentLedgerEntries_AppendOnly" ON "CommitmentLedgerEntries";
            DROP FUNCTION IF EXISTS fn_prevent_commitment_ledger_mutation();
            """);
        migrationBuilder.DropTable(name: "CommitmentLedgerEntries");
    }
}
