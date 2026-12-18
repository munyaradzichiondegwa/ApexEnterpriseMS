using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261218210000_AddApInvoiceReversalEvidence")]
public sealed class AddApInvoiceReversalEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(name: "ReversalJournalEntryId", table: "ApInvoices", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<DateTime>(name: "ReversedAtUtc", table: "ApInvoices", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<Guid>(name: "ReversedBy", table: "ApInvoices", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<string>(name: "ReversalReason", table: "ApInvoices", type: "text", nullable: true);
        migrationBuilder.CreateIndex(name: "IX_ApInvoices_ReversalJournalEntryId", table: "ApInvoices", column: "ReversalJournalEntryId", unique: true);

        migrationBuilder.DropCheckConstraint(name: "CK_CommitmentLedgerEntry_Amounts", table: "CommitmentLedgerEntries");
        migrationBuilder.AddCheckConstraint(name: "CK_CommitmentLedgerEntry_Amounts",
            table: "CommitmentLedgerEntries", sql: "\"OutstandingAmount\" >= 0");

        migrationBuilder.Sql("""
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
                ELSIF NEW."EventType" = 'RealisationReversed' THEN
                    v_expected_outstanding := v_previous."OutstandingAmount" - NEW."RealisedAmountDelta";
                    IF NEW."AmountDelta" <> 0
                       OR NEW."RealisedAmountDelta" >= 0
                       OR v_expected_outstanding < 0
                       OR v_commitment."Status" <> 0
                       OR NEW."OutstandingAmount" <> v_expected_outstanding
                       OR NEW."OutstandingAmount" <> v_commitment."Amount" - v_commitment."RealisedAmount" THEN
                        RAISE EXCEPTION 'Commitment realisation reversal does not reconcile to the active commitment.';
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
        """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(name: "CK_CommitmentLedgerEntry_Amounts", table: "CommitmentLedgerEntries");
        migrationBuilder.AddCheckConstraint(name: "CK_CommitmentLedgerEntry_Amounts",
            table: "CommitmentLedgerEntries", sql: "\"RealisedAmountDelta\" >= 0 AND \"OutstandingAmount\" >= 0");

        migrationBuilder.Sql("""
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
        """);
        migrationBuilder.DropIndex(name: "IX_ApInvoices_ReversalJournalEntryId", table: "ApInvoices");
        migrationBuilder.DropColumn(name: "ReversalJournalEntryId", table: "ApInvoices");
        migrationBuilder.DropColumn(name: "ReversedAtUtc", table: "ApInvoices");
        migrationBuilder.DropColumn(name: "ReversedBy", table: "ApInvoices");
        migrationBuilder.DropColumn(name: "ReversalReason", table: "ApInvoices");
    }
}
