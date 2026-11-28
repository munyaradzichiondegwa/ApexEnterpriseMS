using System;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261128330000_AddIpsas24ExternalCashbookImports")]
public sealed class AddIpsas24ExternalCashbookImports : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ExternalCashbookImportBatches",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                SourceSystemCode = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                SourceSystemName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                SourceAccountCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                StatementReference = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                CreditsIncreaseBalance = table.Column<bool>(type: "boolean", nullable: false),
                PeriodStart = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                PeriodEnd = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                OpeningBalance = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ClosingBalance = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                TotalDebits = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                TotalCredits = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                TransactionCount = table.Column<int>(type: "integer", nullable: false),
                OriginalFileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                MediaType = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                ParserVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                ByteLength = table.Column<long>(type: "bigint", nullable: false),
                OriginalBytes = table.Column<byte[]>(type: "bytea", nullable: false),
                UploadedBy = table.Column<Guid>(type: "uuid", nullable: false),
                UploadedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ReviewWorkflowId = table.Column<Guid>(type: "uuid", nullable: true),
                IndependentEvidenceReference = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                IndependentlyReviewedBy = table.Column<Guid>(type: "uuid", nullable: true),
                IndependentlyReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                Status = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ExternalCashbookImportBatches", x => x.Id);
                table.CheckConstraint("CK_ExternalCashbookBatch_Period", "\"PeriodEnd\" > \"PeriodStart\"");
                table.CheckConstraint("CK_ExternalCashbookBatch_ByteLength", "\"ByteLength\" > 0 AND octet_length(\"OriginalBytes\") = \"ByteLength\"");
                table.CheckConstraint("CK_ExternalCashbookBatch_Totals", "\"TotalDebits\" >= 0 AND \"TotalCredits\" >= 0 AND \"TransactionCount\" >= 0");
                table.CheckConstraint("CK_ExternalCashbookBatch_Balance", "CASE WHEN \"CreditsIncreaseBalance\" THEN \"OpeningBalance\" + \"TotalCredits\" - \"TotalDebits\" ELSE \"OpeningBalance\" + \"TotalDebits\" - \"TotalCredits\" END = \"ClosingBalance\"");
                table.CheckConstraint("CK_ExternalCashbookBatch_Review", "(\"Status\" = 0 AND \"IndependentEvidenceReference\" IS NULL AND \"IndependentlyReviewedBy\" IS NULL AND \"IndependentlyReviewedAt\" IS NULL) OR (\"Status\" = 1 AND \"ReviewWorkflowId\" IS NOT NULL AND length(trim(\"IndependentEvidenceReference\")) > 0 AND \"IndependentlyReviewedBy\" IS NOT NULL AND \"IndependentlyReviewedAt\" IS NOT NULL) OR \"Status\" = 2");
            });
        migrationBuilder.CreateTable(
            name: "ExternalCashbookImportedTransactions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                ImportBatchId = table.Column<Guid>(type: "uuid", nullable: false),
                ExternalTransactionId = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                TransactionDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                PostingDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                SourceDocumentReference = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                Debit = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                Credit = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                ExternalAccountCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                IsReversal = table.Column<bool>(type: "boolean", nullable: false),
                OriginalTransactionId = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                SourceLineNumber = table.Column<int>(type: "integer", nullable: false),
                TransactionFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                MatchedBankTransactionId = table.Column<Guid>(type: "uuid", nullable: true),
                MatchedArReceiptId = table.Column<Guid>(type: "uuid", nullable: true),
                MatchedApPaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                MatchedBy = table.Column<Guid>(type: "uuid", nullable: true),
                MatchedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ExclusionReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                ExcludedBy = table.Column<Guid>(type: "uuid", nullable: true),
                ExcludedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ExternalCashbookImportedTransactions", x => x.Id);
                table.ForeignKey("FK_ExternalCashbookTransaction_Batch", x => x.ImportBatchId,
                    "ExternalCashbookImportBatches", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ExternalCashbookTransaction_MatchedBankTransaction", x => x.MatchedBankTransactionId,
                    "BankTransactions", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ExternalCashbookTransaction_MatchedArReceipt", x => x.MatchedArReceiptId,
                    "ArReceipts", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ExternalCashbookTransaction_MatchedApPayment", x => x.MatchedApPaymentId,
                    "ApPayments", "Id", onDelete: ReferentialAction.Restrict);
                table.CheckConstraint("CK_ExternalCashbookTransaction_Amounts",
                    "(\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0)");
                table.CheckConstraint("CK_ExternalCashbookTransaction_SourceLine", "\"SourceLineNumber\" > 1");
                table.CheckConstraint("CK_ExternalCashbookTransaction_Identity",
                    "length(trim(\"ExternalTransactionId\")) > 0 AND length(\"Currency\") = 3 AND length(\"TransactionFingerprint\") = 64");
table.CheckConstraint("CK_ExternalCashbookTransaction_Review",
                    "(\"Status\" = 0 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NULL AND \"MatchedBy\" IS NULL AND \"MatchedAt\" IS NULL AND \"ExclusionReason\" IS NULL AND \"ExcludedBy\" IS NULL AND \"ExcludedAt\" IS NULL) OR ((( \"Status\" = 1 AND \"MatchedBankTransactionId\" IS NOT NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NULL) OR (\"Status\" = 3 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NOT NULL AND \"MatchedApPaymentId\" IS NULL) OR (\"Status\" = 4 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NOT NULL)) AND \"MatchedBy\" IS NOT NULL AND \"MatchedAt\" IS NOT NULL AND \"ExclusionReason\" IS NULL AND \"ExcludedBy\" IS NULL AND \"ExcludedAt\" IS NULL) OR (\"Status\" = 2 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NULL AND \"MatchedBy\" IS NULL AND \"MatchedAt\" IS NULL AND length(trim(\"ExclusionReason\")) > 0 AND \"ExcludedBy\" IS NOT NULL AND \"ExcludedAt\" IS NOT NULL)");
            });
        migrationBuilder.CreateIndex("UX_ExternalCashbookBatch_StatementIdentity", "ExternalCashbookImportBatches",
            new[] { "CompanyId", "SourceSystemCode", "SourceAccountCode", "StatementReference" }, unique: true);
        migrationBuilder.CreateIndex("IX_ExternalCashbookBatch_SourcePeriod", "ExternalCashbookImportBatches",
            new[] { "CompanyId", "SourceSystemCode", "SourceAccountCode", "PeriodStart", "PeriodEnd" });
        migrationBuilder.CreateIndex("IX_ExternalCashbookTransaction_BatchStatus", "ExternalCashbookImportedTransactions",
            new[] { "CompanyId", "ImportBatchId", "Status" });
        migrationBuilder.CreateIndex("UX_ExternalCashbookTransaction_ExternalIdentity", "ExternalCashbookImportedTransactions",
            new[] { "CompanyId", "ImportBatchId", "ExternalTransactionId" }, unique: true);
        migrationBuilder.CreateIndex("UX_ExternalCashbookTransaction_Fingerprint", "ExternalCashbookImportedTransactions",
            new[] { "CompanyId", "ImportBatchId", "TransactionFingerprint" }, unique: true);
        migrationBuilder.CreateIndex("UX_ExternalCashbookTransaction_MatchedBankTransaction", "ExternalCashbookImportedTransactions",
            "MatchedBankTransactionId", unique: true, filter: "\"MatchedBankTransactionId\" IS NOT NULL");
        migrationBuilder.CreateIndex("UX_ExternalCashbookTransaction_MatchedArReceipt", "ExternalCashbookImportedTransactions",
            "MatchedArReceiptId", unique: true, filter: "\"MatchedArReceiptId\" IS NOT NULL");
        migrationBuilder.CreateIndex("UX_ExternalCashbookTransaction_MatchedApPayment", "ExternalCashbookImportedTransactions",
            "MatchedApPaymentId", unique: true, filter: "\"MatchedApPaymentId\" IS NOT NULL");
        migrationBuilder.CreateIndex("IX_ExternalCashbookImportedTransactions_ImportBatchId", "ExternalCashbookImportedTransactions", "ImportBatchId");
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION prevent_external_cashbook_batch_source_mutation()
            RETURNS trigger AS $cashbook$
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    RAISE EXCEPTION 'External cashbook import batches are retained and cannot be deleted';
                END IF;
                IF (to_jsonb(NEW) - ARRAY['ReviewWorkflowId','IndependentEvidenceReference','IndependentlyReviewedBy','IndependentlyReviewedAt','Status','UpdatedAt','UpdatedBy'])
                   IS DISTINCT FROM
                   (to_jsonb(OLD) - ARRAY['ReviewWorkflowId','IndependentEvidenceReference','IndependentlyReviewedBy','IndependentlyReviewedAt','Status','UpdatedAt','UpdatedBy']) THEN
                    RAISE EXCEPTION 'External cashbook source envelope is immutable';
                END IF;
                IF OLD."Status" <> 0 AND
                   (to_jsonb(NEW) - ARRAY['UpdatedAt','UpdatedBy']) IS DISTINCT FROM
                   (to_jsonb(OLD) - ARRAY['UpdatedAt','UpdatedBy']) THEN
                    RAISE EXCEPTION 'Authenticated or rejected external cashbook batches are terminal';
                END IF;
                RETURN NEW;
            END;
            $cashbook$ LANGUAGE plpgsql;

            CREATE TRIGGER TR_ExternalCashbookBatch_Immutable
            BEFORE UPDATE OR DELETE ON "ExternalCashbookImportBatches"
            FOR EACH ROW EXECUTE FUNCTION prevent_external_cashbook_batch_source_mutation();

            CREATE OR REPLACE FUNCTION prevent_external_cashbook_transaction_source_mutation()
            RETURNS trigger AS $cashbook$
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    RAISE EXCEPTION 'External cashbook imported transaction rows cannot be deleted';
                END IF;
                IF (to_jsonb(NEW) - ARRAY['Status','MatchedBankTransactionId','MatchedArReceiptId','MatchedApPaymentId','MatchedBy','MatchedAt','ExclusionReason','ExcludedBy','ExcludedAt','UpdatedAt','UpdatedBy'])
                   IS DISTINCT FROM
                   (to_jsonb(OLD) - ARRAY['Status','MatchedBankTransactionId','MatchedArReceiptId','MatchedApPaymentId','MatchedBy','MatchedAt','ExclusionReason','ExcludedBy','ExcludedAt','UpdatedAt','UpdatedBy']) THEN
                    RAISE EXCEPTION 'External cashbook transaction source data is immutable';
                END IF;
                IF OLD."Status" <> 0 AND
                   (to_jsonb(NEW) - ARRAY['UpdatedAt','UpdatedBy']) IS DISTINCT FROM
                   (to_jsonb(OLD) - ARRAY['UpdatedAt','UpdatedBy']) THEN
                    RAISE EXCEPTION 'Matched or excluded external cashbook rows are terminal';
                END IF;
                RETURN NEW;
            END;
            $cashbook$ LANGUAGE plpgsql;

            CREATE TRIGGER TR_ExternalCashbookTransaction_Immutable
            BEFORE UPDATE OR DELETE ON "ExternalCashbookImportedTransactions"
            FOR EACH ROW EXECUTE FUNCTION prevent_external_cashbook_transaction_source_mutation();
            """);

    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS TR_ExternalCashbookTransaction_Immutable ON "ExternalCashbookImportedTransactions";
            DROP TRIGGER IF EXISTS TR_ExternalCashbookBatch_Immutable ON "ExternalCashbookImportBatches";
            DROP FUNCTION IF EXISTS prevent_external_cashbook_transaction_source_mutation();
            DROP FUNCTION IF EXISTS prevent_external_cashbook_batch_source_mutation();
            """);
        migrationBuilder.DropTable(name: "ExternalCashbookImportedTransactions");
        migrationBuilder.DropTable(name: "ExternalCashbookImportBatches");
    }
}
