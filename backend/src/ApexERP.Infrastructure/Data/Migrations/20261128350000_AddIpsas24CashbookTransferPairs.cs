using System;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261128350000_AddIpsas24CashbookTransferPairs")]
public sealed class AddIpsas24CashbookTransferPairs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ExternalCashbookTransferPairs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                FromTransactionId = table.Column<Guid>(type: "uuid", nullable: false),
                ToTransactionId = table.Column<Guid>(type: "uuid", nullable: false),
                TransferReference = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                Amount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                EvidenceReference = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                ProposedBy = table.Column<Guid>(type: "uuid", nullable: false),
                ProposedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                WorkflowRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true),
                ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                RejectedBy = table.Column<Guid>(type: "uuid", nullable: true),
                RejectedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ExternalCashbookTransferPairs", x => x.Id);
                table.ForeignKey("FK_ExternalCashbookTransferPair_FromTransaction",
                    x => x.FromTransactionId, "ExternalCashbookImportedTransactions", "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ExternalCashbookTransferPair_ToTransaction",
                    x => x.ToTransactionId, "ExternalCashbookImportedTransactions", "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ExternalCashbookTransferPair_Workflow",
                    x => x.WorkflowRequestId, "WorkflowRequests", "Id",
                    onDelete: ReferentialAction.Restrict);
                table.CheckConstraint("CK_ExternalCashbookTransferPair_DistinctRows", "\"FromTransactionId\" <> \"ToTransactionId\"");
                table.CheckConstraint("CK_ExternalCashbookTransferPair_Amount", "\"Amount\" > 0");
                table.CheckConstraint("CK_ExternalCashbookTransferPair_Identity",
                    "length(trim(\"TransferReference\")) > 0 AND length(\"Currency\") = 3 AND length(trim(\"EvidenceReference\")) > 0");
                table.CheckConstraint("CK_ExternalCashbookTransferPair_Decision",
                    "(\"Status\" = 0 AND \"ApprovedBy\" IS NULL AND \"ApprovedAt\" IS NULL AND \"RejectedBy\" IS NULL AND \"RejectedAt\" IS NULL) OR " +
                    "(\"Status\" = 1 AND \"ApprovedBy\" IS NOT NULL AND \"ApprovedAt\" IS NOT NULL AND \"RejectedBy\" IS NULL AND \"RejectedAt\" IS NULL) OR " +
                    "(\"Status\" = 2 AND \"ApprovedBy\" IS NULL AND \"ApprovedAt\" IS NULL AND \"RejectedBy\" IS NOT NULL AND \"RejectedAt\" IS NOT NULL)");
            });

        migrationBuilder.CreateIndex(
            name: "UX_ExternalCashbookTransferPair_From_Active",
            table: "ExternalCashbookTransferPairs",
            columns: new[] { "CompanyId", "FromTransactionId" },
            unique: true,
            filter: "\"Status\" <> 2");
        migrationBuilder.CreateIndex(
            name: "UX_ExternalCashbookTransferPair_To_Active",
            table: "ExternalCashbookTransferPairs",
            columns: new[] { "CompanyId", "ToTransactionId" },
            unique: true,
            filter: "\"Status\" <> 2");
        migrationBuilder.CreateIndex(
            name: "UX_ExternalCashbookTransferPair_TransferReference",
            table: "ExternalCashbookTransferPairs",
            columns: new[] { "CompanyId", "TransferReference" },
            unique: true,
            filter: "\"Status\" <> 2");
        migrationBuilder.CreateIndex(
            name: "UX_ExternalCashbookTransferPair_Workflow",
            table: "ExternalCashbookTransferPairs",
            columns: new[] { "CompanyId", "WorkflowRequestId" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_ExternalCashbookTransferPair_WorkflowRequestId",
            table: "ExternalCashbookTransferPairs",
            column: "WorkflowRequestId");
        migrationBuilder.CreateIndex(
            name: "IX_ExternalCashbookTransferPair_FromTransaction",
            table: "ExternalCashbookTransferPairs",
            column: "FromTransactionId");
        migrationBuilder.CreateIndex(
            name: "IX_ExternalCashbookTransferPair_ToTransaction",
            table: "ExternalCashbookTransferPairs",
            column: "ToTransactionId");
        migrationBuilder.CreateIndex(
            name: "IX_ExternalCashbookTransferPairs_CompanyId",
            table: "ExternalCashbookTransferPairs",
            column: "CompanyId");

        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION apex_guard_external_cashbook_transfer_pair()
            RETURNS trigger AS $cashbook_transfer$
            DECLARE
                outgoing record;
                incoming record;
                existing_pair boolean;
                workflow_status integer;
                workflow_submitter uuid;
                workflow_approver uuid;
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    RAISE EXCEPTION 'Cashbook transfer-pair decisions are retained and cannot be deleted';
                END IF;

                PERFORM pg_advisory_xact_lock(hashtextextended(LEAST(NEW."FromTransactionId"::text, NEW."ToTransactionId"::text), 0));
                PERFORM pg_advisory_xact_lock(hashtextextended(GREATEST(NEW."FromTransactionId"::text, NEW."ToTransactionId"::text), 0));

                IF TG_OP = 'INSERT' OR NEW."Status" = 1 THEN
                    IF EXISTS (
                        SELECT 1 FROM "PublicSectorBudgetExecutionActuals" a
                         WHERE a."CompanyId" = NEW."CompanyId" AND a."SourceKind" = 3
                           AND a."SourceRecordId" IN (NEW."FromTransactionId", NEW."ToTransactionId")
                           AND a."Status" NOT IN (3, 4)
                    ) THEN
                        RAISE EXCEPTION 'A cashbook source row already used by an active IPSAS 24 budget actual cannot be paired';
                    END IF;
                END IF;
                IF (TG_OP = 'INSERT' OR NEW."Status" = 1) AND EXISTS (
                    SELECT 1 FROM "PublicSectorCashSourceReconciliationLines" l
                     WHERE l."CompanyId" = NEW."CompanyId"
                       AND l."SourceRecordId" IN (NEW."FromTransactionId", NEW."ToTransactionId")
                ) THEN
                    RAISE EXCEPTION 'A source row already included in record-level cash reconciliation cannot be paired';
                END IF;

                SELECT t.*, b."Status" AS batch_status, b."SourceSystemCode" AS source_system,
                       b."SourceLedgerIdentifier" AS ledger_id, b."SourceAccountCode" AS account_code,
                       b."CreditsIncreaseBalance" AS credits_increase, b."Currency" AS batch_currency,
                       b."PeriodStart" AS period_start, b."PeriodEnd" AS period_end,
                       b."UploadedBy" AS uploader_id, b."IndependentlyReviewedBy" AS authenticator_id,
                       b."ReviewWorkflowId" AS source_workflow_id,
                       b."IndependentEvidenceReference" AS source_auth_evidence
                  INTO outgoing
                  FROM "ExternalCashbookImportedTransactions" t
                  JOIN "ExternalCashbookImportBatches" b ON b."Id" = t."ImportBatchId" AND b."CompanyId" = t."CompanyId"
                 WHERE t."Id" = NEW."FromTransactionId" AND t."CompanyId" = NEW."CompanyId"
                 FOR SHARE OF t, b;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'The outgoing transfer leg is not in this company';
                END IF;

                SELECT t.*, b."Status" AS batch_status, b."SourceSystemCode" AS source_system,
                       b."SourceLedgerIdentifier" AS ledger_id, b."SourceAccountCode" AS account_code,
                       b."CreditsIncreaseBalance" AS credits_increase, b."UploadedBy" AS uploader_id,
                       b."IndependentlyReviewedBy" AS authenticator_id,
                       b."ReviewWorkflowId" AS source_workflow_id,
                       b."IndependentEvidenceReference" AS source_auth_evidence
                  INTO incoming
                  FROM "ExternalCashbookImportedTransactions" t
                  JOIN "ExternalCashbookImportBatches" b ON b."Id" = t."ImportBatchId" AND b."CompanyId" = t."CompanyId"
                 WHERE t."Id" = NEW."ToTransactionId" AND t."CompanyId" = NEW."CompanyId"
                 FOR SHARE OF t, b;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'The incoming transfer leg is not in this company';
                END IF;
                IF outgoing.batch_status <> 1 OR incoming.batch_status <> 1 THEN
                    RAISE EXCEPTION 'Both source batches must remain independently authenticated';
                END IF;
                IF outgoing.source_system = incoming.source_system AND
                   outgoing.ledger_id = incoming.ledger_id AND
                   outgoing.account_code = incoming.account_code THEN
                    RAISE EXCEPTION 'A transfer must connect two distinct cashbook accounts';
                END IF;

                -- Proposal and approval require the exact two-leg evidence to remain live.
                -- Rejection is still permitted if a source row changed while the proposal was pending.
                IF TG_OP = 'INSERT' OR NEW."Status" = 1 THEN
                    IF outgoing."Status" <> 0 OR incoming."Status" <> 0 OR
                       outgoing."IsReversal" OR incoming."IsReversal" THEN
                        RAISE EXCEPTION 'Transfer legs must be unmatched, non-reversal rows';
                    END IF;
                    IF outgoing."Currency" <> incoming."Currency" OR outgoing."Currency" <> NEW."Currency" OR
                       outgoing."Currency" <> outgoing.batch_currency OR incoming."Currency" <> incoming.batch_currency OR
                       outgoing."ExternalAccountCode" <> outgoing.account_code OR incoming."ExternalAccountCode" <> incoming.account_code OR
                       outgoing."TransactionDate" < outgoing.period_start OR outgoing."TransactionDate" >= outgoing.period_end OR
                       incoming."TransactionDate" < incoming.period_start OR incoming."TransactionDate" >= incoming.period_end OR
                       outgoing."SourceDocumentReference" <> NEW."TransferReference" OR
                       incoming."SourceDocumentReference" <> NEW."TransferReference" OR
                       outgoing."Debit" + outgoing."Credit" <> NEW."Amount" OR
                       incoming."Debit" + incoming."Credit" <> NEW."Amount" THEN
                        RAISE EXCEPTION 'Transfer legs must agree on exact reference, currency and amount';
                    END IF;
                    IF (outgoing.credits_increase AND (outgoing."Debit" <> NEW."Amount" OR outgoing."Credit" <> 0)) OR
                       (NOT outgoing.credits_increase AND (outgoing."Credit" <> NEW."Amount" OR outgoing."Debit" <> 0)) OR
                       (incoming.credits_increase AND (incoming."Credit" <> NEW."Amount" OR incoming."Debit" <> 0)) OR
                       (NOT incoming.credits_increase AND (incoming."Debit" <> NEW."Amount" OR incoming."Credit" <> 0)) THEN
                        RAISE EXCEPTION 'Transfer legs must have opposite cash-flow directions under each account balance convention';
                    END IF;
                    IF outgoing.source_workflow_id IS NULL OR incoming.source_workflow_id IS NULL OR
                       outgoing.authenticator_id IS NULL OR incoming.authenticator_id IS NULL OR
                       outgoing.authenticator_id = outgoing.uploader_id OR incoming.authenticator_id = incoming.uploader_id OR
                       length(trim(outgoing.source_auth_evidence)) = 0 OR length(trim(incoming.source_auth_evidence)) = 0 OR
                       NOT EXISTS (
                           SELECT 1 FROM "WorkflowRequests" w
                           JOIN "WorkflowApprovals" a ON a."WorkflowRequestId" = w."Id" AND a."CompanyId" = w."CompanyId"
                           WHERE w."Id" = outgoing.source_workflow_id AND w."CompanyId" = NEW."CompanyId"
                             AND w."RequestType" = 'ExternalCashbookImportBatch' AND w."ReferenceId" = outgoing."ImportBatchId"
                             AND w."SubmittedBy" = outgoing.uploader_id AND w."Status" = 1
                             AND a."ApproverId" = outgoing.authenticator_id AND a."Approved" = true
                             AND EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = outgoing.authenticator_id
                                           AND u."CompanyId" = NEW."CompanyId" AND u."IsActive" = true)
                       ) OR NOT EXISTS (
                           SELECT 1 FROM "WorkflowRequests" w
                           JOIN "WorkflowApprovals" a ON a."WorkflowRequestId" = w."Id" AND a."CompanyId" = w."CompanyId"
                           WHERE w."Id" = incoming.source_workflow_id AND w."CompanyId" = NEW."CompanyId"
                             AND w."RequestType" = 'ExternalCashbookImportBatch' AND w."ReferenceId" = incoming."ImportBatchId"
                             AND w."SubmittedBy" = incoming.uploader_id AND w."Status" = 1
                             AND a."ApproverId" = incoming.authenticator_id AND a."Approved" = true
                             AND EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = incoming.authenticator_id
                                           AND u."CompanyId" = NEW."CompanyId" AND u."IsActive" = true)
                       ) THEN
                        RAISE EXCEPTION 'Both cashbook source batches require independent authenticated workflow evidence';
                    END IF;
                    IF outgoing.uploader_id = NEW."ProposedBy" OR incoming.uploader_id = NEW."ProposedBy" OR
                       outgoing.authenticator_id = NEW."ProposedBy" OR incoming.authenticator_id = NEW."ProposedBy" THEN
                        RAISE EXCEPTION 'The transfer proposer cannot be either source uploader or authenticator';
                    END IF;
                END IF;

                SELECT EXISTS (
                    SELECT 1 FROM "ExternalCashbookTransferPairs" p
                     WHERE p."CompanyId" = NEW."CompanyId" AND p."Status" <> 2
                       AND p."Id" <> NEW."Id"
                       AND (p."FromTransactionId" IN (NEW."FromTransactionId", NEW."ToTransactionId")
                         OR p."ToTransactionId" IN (NEW."FromTransactionId", NEW."ToTransactionId"))
                ) INTO existing_pair;
                IF existing_pair THEN
                    RAISE EXCEPTION 'A cashbook source row is already reserved by another pending or approved transfer pair';
                END IF;

                IF TG_OP = 'INSERT' THEN
                    IF NEW."Status" <> 0 OR NEW."ApprovedBy" IS NOT NULL OR NEW."ApprovedAt" IS NOT NULL OR
                       NEW."RejectedBy" IS NOT NULL OR NEW."RejectedAt" IS NOT NULL THEN
                        RAISE EXCEPTION 'A transfer pair must begin pending independent approval';
                    END IF;
                    SELECT w."Status", w."SubmittedBy", w."CurrentApproverId"
                      INTO workflow_status, workflow_submitter, workflow_approver
                      FROM "WorkflowRequests" w
                     WHERE w."Id" = NEW."WorkflowRequestId" AND w."CompanyId" = NEW."CompanyId"
                       AND w."ReferenceId" = NEW."Id" AND w."RequestType" = 'ExternalCashbookTransferPair';
                    IF workflow_status <> 0 OR workflow_submitter IS DISTINCT FROM NEW."ProposedBy" OR
                       workflow_approver IS NULL OR NOT EXISTS (
                           SELECT 1 FROM "Users" u WHERE u."Id" = workflow_approver
                             AND u."CompanyId" = NEW."CompanyId" AND u."IsActive" = true
                       ) THEN
                        RAISE EXCEPTION 'A transfer pair requires a pending workflow assigned to an active company approver';
                    END IF;
                    RETURN NEW;
                END IF;

                IF OLD."Status" <> 0 OR NEW."Status" NOT IN (1, 2) OR
                   (to_jsonb(NEW) - 'Status' - 'ApprovedBy' - 'ApprovedAt' - 'RejectedBy' - 'RejectedAt' - 'UpdatedAt' - 'UpdatedBy')
                   IS DISTINCT FROM
                   (to_jsonb(OLD) - 'Status' - 'ApprovedBy' - 'ApprovedAt' - 'RejectedBy' - 'RejectedAt' - 'UpdatedAt' - 'UpdatedBy') THEN
                    RAISE EXCEPTION 'Only a pending transfer pair may receive one terminal decision; proposal evidence is immutable';
                END IF;

                SELECT w."Status", w."SubmittedBy", w."CurrentApproverId"
                  INTO workflow_status, workflow_submitter, workflow_approver
                  FROM "WorkflowRequests" w
                 WHERE w."Id" = NEW."WorkflowRequestId" AND w."CompanyId" = NEW."CompanyId"
                   AND w."ReferenceId" = NEW."Id" AND w."RequestType" = 'ExternalCashbookTransferPair';
                IF workflow_submitter IS NULL OR workflow_submitter <> NEW."ProposedBy" OR
                   (NEW."Status" = 1 AND (workflow_status <> 1 OR workflow_approver IS DISTINCT FROM NEW."ApprovedBy")) OR
                   (NEW."Status" = 2 AND (workflow_status <> 2 OR workflow_approver IS DISTINCT FROM NEW."RejectedBy")) THEN
                    RAISE EXCEPTION 'Transfer-pair decision must agree with its linked approval workflow';
                END IF;
                IF NEW."Status" = 1 THEN
                    IF NEW."ApprovedBy" IS NULL OR NEW."ApprovedAt" IS NULL OR
                       NEW."ApprovedBy" = NEW."ProposedBy" OR
                       NEW."ApprovedBy" IN (outgoing.uploader_id, incoming.uploader_id, outgoing.authenticator_id, incoming.authenticator_id) OR
                       NOT EXISTS (SELECT 1 FROM "WorkflowApprovals" a
                                    WHERE a."CompanyId" = NEW."CompanyId" AND a."WorkflowRequestId" = NEW."WorkflowRequestId"
                                      AND a."ApproverId" = NEW."ApprovedBy" AND a."Approved" = true) THEN
                        RAISE EXCEPTION 'Final transfer-pair approval must be recorded by an independent workflow approver';
                    END IF;
                ELSE
                    IF NEW."RejectedBy" IS NULL OR NEW."RejectedAt" IS NULL OR
                       NEW."RejectedBy" = NEW."ProposedBy" OR
                       NEW."RejectedBy" IN (outgoing.uploader_id, incoming.uploader_id, outgoing.authenticator_id, incoming.authenticator_id,
                           outgoing."MatchedBy", incoming."MatchedBy", outgoing."ExcludedBy", incoming."ExcludedBy") OR
                       NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = NEW."RejectedBy" AND u."CompanyId" = NEW."CompanyId" AND u."IsActive" = true) OR
                       NOT EXISTS (SELECT 1 FROM "WorkflowApprovals" a
                                    WHERE a."CompanyId" = NEW."CompanyId" AND a."WorkflowRequestId" = NEW."WorkflowRequestId"
                                      AND a."ApproverId" = NEW."RejectedBy" AND a."Approved" = false) THEN
                        RAISE EXCEPTION 'Transfer-pair rejection must be recorded by its workflow approver';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $cashbook_transfer$ LANGUAGE plpgsql;

            CREATE TRIGGER TR_ExternalCashbookTransferPair_Guard
            BEFORE INSERT OR UPDATE OR DELETE ON "ExternalCashbookTransferPairs"
            FOR EACH ROW EXECUTE FUNCTION apex_guard_external_cashbook_transfer_pair();

            CREATE OR REPLACE FUNCTION apex_guard_cashbook_transfer_pair_source()
            RETURNS trigger AS $cashbook_transfer_source$
            BEGIN
                IF TG_OP = 'DELETE' AND EXISTS (
                    SELECT 1 FROM "ExternalCashbookTransferPairs" p
                     WHERE p."Status" = 1 AND (p."FromTransactionId" = OLD."Id" OR p."ToTransactionId" = OLD."Id")
                ) THEN
                    RAISE EXCEPTION 'A source row in an approved transfer pair cannot be deleted';
                END IF;
                IF TG_OP = 'UPDATE' AND OLD."Status" IS DISTINCT FROM NEW."Status" AND EXISTS (
                    SELECT 1 FROM "ExternalCashbookTransferPairs" p
                     WHERE p."Status" = 1 AND (p."FromTransactionId" = OLD."Id" OR p."ToTransactionId" = OLD."Id")
                ) THEN
                    RAISE EXCEPTION 'A source row in an approved transfer pair cannot change its reconciliation disposition';
                END IF;
                IF TG_OP = 'DELETE' THEN
                    RETURN OLD;
                END IF;
                RETURN NEW;
            END;
            $cashbook_transfer_source$ LANGUAGE plpgsql;

            CREATE TRIGGER TR_ExternalCashbookTransferPair_SourceGuard
            BEFORE UPDATE OR DELETE ON "ExternalCashbookImportedTransactions"
            FOR EACH ROW EXECUTE FUNCTION apex_guard_cashbook_transfer_pair_source();

            CREATE OR REPLACE FUNCTION apex_guard_external_cashbook_actual_transfer_pair()
            RETURNS trigger AS $cashbook_actual_transfer$
            BEGIN
                IF NEW."SourceKind" = 3 THEN
                    PERFORM pg_advisory_xact_lock(hashtextextended(NEW."SourceRecordId"::text, 0));
                    IF NEW."Status" NOT IN (3, 4) AND EXISTS (
                        SELECT 1 FROM "ExternalCashbookTransferPairs" p
                         WHERE p."CompanyId" = NEW."CompanyId" AND p."Status" IN (0, 1)
                           AND (p."FromTransactionId" = NEW."SourceRecordId" OR p."ToTransactionId" = NEW."SourceRecordId")
                    ) THEN
                        RAISE EXCEPTION 'A cashbook source row reserved by a pending or approved transfer pair cannot be recognised as an IPSAS 24 budget actual';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $cashbook_actual_transfer$ LANGUAGE plpgsql;

            CREATE TRIGGER TR_ExternalCashbookActual_TransferPairGuard
            BEFORE INSERT OR UPDATE ON "PublicSectorBudgetExecutionActuals"
            FOR EACH ROW EXECUTE FUNCTION apex_guard_external_cashbook_actual_transfer_pair();

            CREATE OR REPLACE FUNCTION apex_guard_cash_source_line_transfer_pair()
            RETURNS trigger AS $cash_source_line_transfer$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM "ExternalCashbookImportedTransactions" t
                     WHERE t."Id" = NEW."SourceRecordId" AND t."CompanyId" = NEW."CompanyId"
                ) THEN
                    PERFORM pg_advisory_xact_lock(hashtextextended(NEW."SourceRecordId"::text, 0));
                    IF EXISTS (
                        SELECT 1 FROM "ExternalCashbookTransferPairs" p
                         WHERE p."CompanyId" = NEW."CompanyId"
                           AND (p."FromTransactionId" = NEW."SourceRecordId" OR p."ToTransactionId" = NEW."SourceRecordId")
                           AND (p."Status" = 0 OR (p."Status" = 1 AND NEW."IsExcluded" = false))
                    ) THEN
                        RAISE EXCEPTION 'A pending transfer row cannot be reconciled; an approved transfer row must be recorded only as an exclusion';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $cash_source_line_transfer$ LANGUAGE plpgsql;

            CREATE TRIGGER TR_CashSourceLine_TransferPairGuard
            BEFORE INSERT OR UPDATE ON "PublicSectorCashSourceReconciliationLines"
            FOR EACH ROW EXECUTE FUNCTION apex_guard_cash_source_line_transfer_pair();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS TR_CashSourceLine_TransferPairGuard ON "PublicSectorCashSourceReconciliationLines";
            DROP FUNCTION IF EXISTS apex_guard_cash_source_line_transfer_pair();
            DROP TRIGGER IF EXISTS TR_ExternalCashbookActual_TransferPairGuard ON "PublicSectorBudgetExecutionActuals";
            DROP FUNCTION IF EXISTS apex_guard_external_cashbook_actual_transfer_pair();
            DROP TRIGGER IF EXISTS TR_ExternalCashbookTransferPair_SourceGuard ON "ExternalCashbookImportedTransactions";
            DROP FUNCTION IF EXISTS apex_guard_cashbook_transfer_pair_source();
            DROP TRIGGER IF EXISTS TR_ExternalCashbookTransferPair_Guard ON "ExternalCashbookTransferPairs";
            DROP FUNCTION IF EXISTS apex_guard_external_cashbook_transfer_pair();
            """);
        migrationBuilder.DropTable(name: "ExternalCashbookTransferPairs");
    }
}
