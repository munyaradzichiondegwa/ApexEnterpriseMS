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
                table.CheckConstraint("CK_CommitmentLedgerEntry_Amounts", "\"RealisedAmountDelta\" >= 0 AND \"OutstandingAmount\" >= 0");
                table.ForeignKey("FK_CommitmentLedgerEntry_Commitment", x => x.CommitmentId,
                    "Commitments", "Id", onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex("IX_CommitmentLedgerEntries_CommitmentId", "CommitmentLedgerEntries",
            "CommitmentId");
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
            DECLARE
                v_commitment "Commitments"%ROWTYPE;
                v_previous "CommitmentLedgerEntries"%ROWTYPE;
                v_expected_outstanding numeric(20,6);
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended(NEW."CommitmentId"::text, 0));

                SELECT * INTO v_commitment
                FROM "Commitments"
                WHERE "Id" = NEW."CommitmentId"
                  AND "CompanyId" = NEW."CompanyId";
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Commitment ledger entry company must match its commitment company.';
                END IF;

                IF NEW."Sequence" < 1
                   OR btrim(NEW."Reason") = ''
                   OR btrim(NEW."SourceReference") = '' THEN
                    RAISE EXCEPTION 'Commitment ledger sequence, reason and source reference are mandatory.';
                END IF;

                SELECT * INTO v_previous
                FROM "CommitmentLedgerEntries"
                WHERE "CompanyId" = NEW."CompanyId"
                  AND "CommitmentId" = NEW."CommitmentId"
                ORDER BY "Sequence" DESC
                LIMIT 1;

                IF NOT FOUND THEN
                    v_expected_outstanding := v_commitment."Amount" - v_commitment."RealisedAmount";
                    IF v_commitment."Status" <> 0 THEN
                        v_expected_outstanding := 0;
                    END IF;

                    IF NEW."Sequence" <> 1
                       OR NEW."EventType" NOT IN ('Created', 'OpeningBalance')
                       OR NEW."AmountDelta" <> v_commitment."Amount"
                       OR NEW."AmountDelta" <= 0
                       OR NEW."RealisedAmountDelta" <> v_commitment."RealisedAmount"
                       OR NEW."OutstandingAmount" <> v_expected_outstanding
                       OR (NEW."EventType" = 'Created'
                           AND (v_commitment."RealisedAmount" <> 0 OR v_commitment."Status" <> 0)) THEN
                        RAISE EXCEPTION 'The first commitment ledger entry must accurately record creation or a reconciled opening balance.';
                    END IF;
                    RETURN NEW;
                END IF;

                IF NEW."Sequence" <> v_previous."Sequence" + 1 THEN
                    RAISE EXCEPTION 'Commitment ledger sequence is invalid.';
                END IF;

                IF NEW."EventType" = 'Adjusted' THEN
                    v_expected_outstanding := v_previous."OutstandingAmount" + NEW."AmountDelta";
                    IF NEW."AmountDelta" = 0
                       OR NEW."RealisedAmountDelta" <> 0
                       OR v_commitment."Status" <> 0
                       OR v_expected_outstanding < 0
                       OR NEW."OutstandingAmount" <> v_expected_outstanding
                       OR NEW."OutstandingAmount" <> v_commitment."Amount" - v_commitment."RealisedAmount" THEN
                        RAISE EXCEPTION 'Commitment adjustment ledger movement does not reconcile to the active commitment.';
                    END IF;
                ELSIF NEW."EventType" = 'Realised' THEN
                    v_expected_outstanding := v_previous."OutstandingAmount" - NEW."RealisedAmountDelta";
                    IF NEW."AmountDelta" <> 0
                       OR NEW."RealisedAmountDelta" <= 0
                       OR v_expected_outstanding < 0
                       OR v_commitment."Status" NOT IN (0, 1)
                       OR (v_commitment."Status" = 1 AND v_commitment."RealisedAmount" <> v_commitment."Amount")
                       OR NEW."OutstandingAmount" <> v_expected_outstanding THEN
                        RAISE EXCEPTION 'Commitment realisation ledger movement does not reconcile to the commitment.';
                    END IF;
                ELSIF NEW."EventType" = 'Released' THEN
                    IF NEW."AmountDelta" <> 0
                       OR NEW."RealisedAmountDelta" <> 0
                       OR NEW."OutstandingAmount" <> 0
                       OR v_commitment."Status" <> 1
                       OR v_commitment."RealisedAmount" >= v_commitment."Amount" THEN
                        RAISE EXCEPTION 'Commitment release must close the outstanding balance and match the released aggregate status.';
                    END IF;
                ELSIF NEW."EventType" = 'Cancelled' THEN
                    IF NEW."AmountDelta" <> 0
                       OR NEW."RealisedAmountDelta" <> 0
                       OR NEW."OutstandingAmount" <> 0
                       OR v_commitment."Status" <> 2 THEN
                        RAISE EXCEPTION 'Commitment cancellation must close the outstanding balance and match the cancelled aggregate status.';
                    END IF;
                ELSE
                    RAISE EXCEPTION 'Unsupported commitment ledger event type: %', NEW."EventType";
                END IF;

                RETURN NEW;
            END;
            $tenant$;
            CREATE TRIGGER "TR_CommitmentLedgerEntries_Tenant"
            BEFORE INSERT ON "CommitmentLedgerEntries"
            FOR EACH ROW EXECUTE FUNCTION fn_guard_commitment_ledger_tenant();

            -- Preserve existing encumbrances without fabricating their pre-ledger movement history.
            INSERT INTO "CommitmentLedgerEntries"
                ("Id", "CompanyId", "CommitmentId", "Sequence", "EventType", "AmountDelta",
                 "RealisedAmountDelta", "OutstandingAmount", "Reason", "SourceReference",
                 "ActorId", "OccurredAtUtc", "CreatedAt")
            SELECT
                gen_random_uuid(), c."CompanyId", c."Id", 1, 'OpeningBalance', c."Amount",
                c."RealisedAmount",
                CASE WHEN c."Status" = 0 THEN GREATEST(c."Amount" - c."RealisedAmount", 0) ELSE 0 END,
                'Legacy commitment opening balance imported during ledger migration; earlier movements were not reconstructed.',
                'LEGACY-COMMITMENT:' || c."Id"::text,
                '00000000-0000-0000-0000-000000000000'::uuid,
                CURRENT_TIMESTAMP, CURRENT_TIMESTAMP
            FROM "Commitments" c;
        """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_CommitmentLedgerEntries_Tenant\" ON \"CommitmentLedgerEntries\";");
        migrationBuilder.Sql("DROP FUNCTION IF EXISTS fn_guard_commitment_ledger_tenant();");
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_CommitmentLedgerEntries_NoTruncate\" ON \"CommitmentLedgerEntries\";");
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_CommitmentLedgerEntries_AppendOnly\" ON \"CommitmentLedgerEntries\";");
        migrationBuilder.Sql("DROP FUNCTION IF EXISTS fn_prevent_commitment_ledger_mutation();");
        migrationBuilder.DropTable(name: "CommitmentLedgerEntries");
    }
}
