using System;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261128340000_GovernExternalCashbookSourceRegistration")]
public sealed class GovernExternalCashbookSourceRegistration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ExternalSourceSystemCode", table: "PublicSectorExpectedCashSources",
            type: "character varying(80)", maxLength: 80, nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ExternalLedgerIdentifier", table: "PublicSectorExpectedCashSources",
            type: "character varying(160)", maxLength: 160, nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ExternalAccountCode", table: "PublicSectorExpectedCashSources",
            type: "character varying(100)", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ExternalCurrency", table: "PublicSectorExpectedCashSources",
            type: "character varying(3)", maxLength: 3, nullable: true);
        migrationBuilder.AddColumn<bool>(
            name: "ExternalCreditsIncreaseBalance", table: "PublicSectorExpectedCashSources",
            type: "boolean", nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "SourceOwnerName", table: "PublicSectorExpectedCashSources",
            type: "character varying(160)", maxLength: 160, nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "SourceOwnerRole", table: "PublicSectorExpectedCashSources",
            type: "character varying(120)", maxLength: 120, nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "SourceOwnerWorkContact", table: "PublicSectorExpectedCashSources",
            type: "character varying(200)", maxLength: 200, nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "SourceOwnerAuthorityEvidenceReference", table: "PublicSectorExpectedCashSources",
            type: "character varying(1000)", maxLength: 1000, nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "SourceOwnerAuthorityReviewStatus", table: "PublicSectorExpectedCashSources",
            type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: "NotRequired");
        migrationBuilder.AddColumn<Guid>(
            name: "SourceOwnerAuthorityReviewedBy", table: "PublicSectorExpectedCashSources",
            type: "uuid", nullable: true);
        migrationBuilder.AddColumn<DateTime>(
            name: "SourceOwnerAuthorityReviewedAt", table: "PublicSectorExpectedCashSources",
            type: "timestamp with time zone", nullable: true);

        // Extend the existing source-register trigger narrowly: source-owner authority review
        // fields may change only as part of the independent PendingApproval -> Approved transition.
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION apex_guard_expected_cash_source() RETURNS trigger AS $ipsas_source$
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    RAISE EXCEPTION 'Expected cash source register entries cannot be deleted; retire through a controlled successor register.' USING ERRCODE = 'restrict_violation';
                END IF;
                IF TG_OP = 'INSERT' THEN
                    IF NEW."Status" <> 'Draft' OR NEW."SubmittedBy" IS NOT NULL OR NEW."SubmittedAt" IS NOT NULL
                       OR NEW."ApprovedBy" IS NOT NULL OR NEW."ApprovedAt" IS NOT NULL THEN
                        RAISE EXCEPTION 'Expected cash sources must begin as unsubmitted drafts.' USING ERRCODE = 'restrict_violation';
                    END IF;
                    RETURN NEW;
                END IF;
                IF OLD."Status" IN ('Approved', 'Rejected') THEN
                    RAISE EXCEPTION 'Final expected cash source register entries are immutable.' USING ERRCODE = 'restrict_violation';
                END IF;
                IF (NEW."SourceOwnerAuthorityReviewStatus" IS DISTINCT FROM OLD."SourceOwnerAuthorityReviewStatus"
                    OR NEW."SourceOwnerAuthorityReviewedBy" IS DISTINCT FROM OLD."SourceOwnerAuthorityReviewedBy"
                    OR NEW."SourceOwnerAuthorityReviewedAt" IS DISTINCT FROM OLD."SourceOwnerAuthorityReviewedAt")
                   AND NOT (
                    OLD."Status" = 'PendingApproval' AND NEW."Status" = 'Approved'
                    AND OLD."SourceKind" = 'ExternalCashbook'
                    AND NEW."SourceOwnerAuthorityReviewStatus" = 'DocumentaryEvidenceReviewed'
                    AND NEW."SourceOwnerAuthorityReviewedBy" IS NOT NULL
                    AND NEW."SourceOwnerAuthorityReviewedBy" = NEW."ApprovedBy"
                    AND NEW."SourceOwnerAuthorityReviewedAt" IS NOT NULL
                   ) THEN
                    RAISE EXCEPTION 'External source-owner authority review may only be recorded by the independent approver during approval.' USING ERRCODE = 'restrict_violation';
                END IF;
                IF (to_jsonb(NEW) - 'Status' - 'SubmittedBy' - 'SubmittedAt' - 'ApprovedBy' - 'ApprovedAt'
                    - 'SourceOwnerAuthorityReviewStatus' - 'SourceOwnerAuthorityReviewedBy' - 'SourceOwnerAuthorityReviewedAt'
                    - 'UpdatedAt' - 'UpdatedBy')
                   IS DISTINCT FROM
                   (to_jsonb(OLD) - 'Status' - 'SubmittedBy' - 'SubmittedAt' - 'ApprovedBy' - 'ApprovedAt'
                    - 'SourceOwnerAuthorityReviewStatus' - 'SourceOwnerAuthorityReviewedBy' - 'SourceOwnerAuthorityReviewedAt'
                    - 'UpdatedAt' - 'UpdatedBy') THEN
                    RAISE EXCEPTION 'Expected cash source identity and scope are immutable after creation.' USING ERRCODE = 'restrict_violation';
                END IF;
                IF NOT ((OLD."Status" = 'Draft' AND NEW."Status" = 'PendingApproval') OR
                        (OLD."Status" = 'PendingApproval' AND NEW."Status" IN ('Approved', 'Rejected'))) THEN
                    RAISE EXCEPTION 'Invalid expected cash source transition from % to %.', OLD."Status", NEW."Status" USING ERRCODE = 'restrict_violation';
                END IF;
                RETURN NEW;
            END;
            $ipsas_source$ LANGUAGE plpgsql;
            """);

        migrationBuilder.AddCheckConstraint(
            name: "CK_ExpectedCashSource_ExternalRegistration",
            table: "PublicSectorExpectedCashSources",
            sql: "(\"SourceKind\" <> 'ExternalCashbook') OR (\"ExternalSourceSystemCode\" IS NOT NULL AND length(trim(\"ExternalSourceSystemCode\")) > 0 AND \"ExternalLedgerIdentifier\" IS NOT NULL AND length(trim(\"ExternalLedgerIdentifier\")) > 0 AND \"ExternalAccountCode\" IS NOT NULL AND length(trim(\"ExternalAccountCode\")) > 0 AND \"ExternalCurrency\" IS NOT NULL AND char_length(\"ExternalCurrency\") = 3 AND \"ExternalCreditsIncreaseBalance\" IS NOT NULL AND \"SourceOwnerName\" IS NOT NULL AND length(trim(\"SourceOwnerName\")) > 0 AND \"SourceOwnerRole\" IS NOT NULL AND length(trim(\"SourceOwnerRole\")) > 0 AND \"SourceOwnerWorkContact\" IS NOT NULL AND length(trim(\"SourceOwnerWorkContact\")) > 0 AND \"SourceOwnerAuthorityEvidenceReference\" IS NOT NULL AND length(trim(\"SourceOwnerAuthorityEvidenceReference\")) > 0 AND (\"Status\" <> 'Approved' OR (\"SourceOwnerAuthorityReviewStatus\" = 'DocumentaryEvidenceReviewed' AND \"SourceOwnerAuthorityReviewedBy\" IS NOT NULL AND \"SourceOwnerAuthorityReviewedAt\" IS NOT NULL)))");

        migrationBuilder.AddColumn<Guid>(
            name: "ExpectedCashSourceId",
            table: "ExternalCashbookImportBatches",
            type: "uuid",
            nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "SourceLedgerIdentifier",
            table: "ExternalCashbookImportBatches",
            type: "character varying(160)",
            maxLength: 160,
            nullable: false,
            defaultValue: "");
        migrationBuilder.CreateIndex(
            name: "IX_ExternalCashbookImportBatches_ExpectedCashSourceId",
            table: "ExternalCashbookImportBatches",
            column: "ExpectedCashSourceId");
        migrationBuilder.CreateIndex(
            name: "IX_ExternalCashbookBatch_ExpectedCashSource",
            table: "ExternalCashbookImportBatches",
            columns: new[] { "CompanyId", "ExpectedCashSourceId" });
        migrationBuilder.AddForeignKey(
            name: "FK_ExternalCashbookBatch_ExpectedCashSource",
            table: "ExternalCashbookImportBatches",
            column: "ExpectedCashSourceId",
            principalTable: "PublicSectorExpectedCashSources",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION prevent_approved_expected_cash_source_mutation()
            RETURNS trigger AS $source_registry$
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    RAISE EXCEPTION 'Expected cash-source registrations are retained and cannot be deleted';
                END IF;
                IF OLD."Status" = 'Approved' AND
                   (to_jsonb(NEW) - ARRAY['UpdatedAt','UpdatedBy']) IS DISTINCT FROM
                   (to_jsonb(OLD) - ARRAY['UpdatedAt','UpdatedBy']) THEN
                    RAISE EXCEPTION 'Approved expected cash-source registrations are immutable; create a new effective-dated registration';
                END IF;
                RETURN NEW;
            END;
            $source_registry$ LANGUAGE plpgsql;

            CREATE TRIGGER TR_ExpectedCashSource_ApprovedImmutable
            BEFORE UPDATE OR DELETE ON "PublicSectorExpectedCashSources"
            FOR EACH ROW EXECUTE FUNCTION prevent_approved_expected_cash_source_mutation();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION apex_guard_expected_cash_source() RETURNS trigger AS $ipsas_source$
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    RAISE EXCEPTION 'Expected cash source register entries cannot be deleted; retire through a controlled successor register.' USING ERRCODE = 'restrict_violation';
                END IF;
                IF TG_OP = 'INSERT' THEN
                    IF NEW."Status" <> 'Draft' OR NEW."SubmittedBy" IS NOT NULL OR NEW."SubmittedAt" IS NOT NULL
                       OR NEW."ApprovedBy" IS NOT NULL OR NEW."ApprovedAt" IS NOT NULL THEN
                        RAISE EXCEPTION 'Expected cash sources must begin as unsubmitted drafts.' USING ERRCODE = 'restrict_violation';
                    END IF;
                    RETURN NEW;
                END IF;
                IF OLD."Status" IN ('Approved', 'Rejected') THEN
                    RAISE EXCEPTION 'Final expected cash source register entries are immutable.' USING ERRCODE = 'restrict_violation';
                END IF;
                IF (to_jsonb(NEW) - 'Status' - 'SubmittedBy' - 'SubmittedAt' - 'ApprovedBy' - 'ApprovedAt' - 'UpdatedAt' - 'UpdatedBy')
                   IS DISTINCT FROM
                   (to_jsonb(OLD) - 'Status' - 'SubmittedBy' - 'SubmittedAt' - 'ApprovedBy' - 'ApprovedAt' - 'UpdatedAt' - 'UpdatedBy') THEN
                    RAISE EXCEPTION 'Expected cash source identity and scope are immutable after creation.' USING ERRCODE = 'restrict_violation';
                END IF;
                IF NOT ((OLD."Status" = 'Draft' AND NEW."Status" = 'PendingApproval') OR
                        (OLD."Status" = 'PendingApproval' AND NEW."Status" IN ('Approved', 'Rejected'))) THEN
                    RAISE EXCEPTION 'Invalid expected cash source transition from % to %.', OLD."Status", NEW."Status" USING ERRCODE = 'restrict_violation';
                END IF;
                RETURN NEW;
            END;
            $ipsas_source$ LANGUAGE plpgsql;
            """);
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS TR_ExpectedCashSource_ApprovedImmutable ON "PublicSectorExpectedCashSources";
            DROP FUNCTION IF EXISTS prevent_approved_expected_cash_source_mutation();
            """);
        migrationBuilder.DropForeignKey(
            name: "FK_ExternalCashbookBatch_ExpectedCashSource",
            table: "ExternalCashbookImportBatches");
        migrationBuilder.DropIndex(
            name: "IX_ExternalCashbookImportBatches_ExpectedCashSourceId",
            table: "ExternalCashbookImportBatches");
        migrationBuilder.DropIndex(
            name: "IX_ExternalCashbookBatch_ExpectedCashSource",
            table: "ExternalCashbookImportBatches");
        migrationBuilder.DropColumn(
            name: "ExpectedCashSourceId",
            table: "ExternalCashbookImportBatches");
        migrationBuilder.DropColumn(
            name: "SourceLedgerIdentifier",
            table: "ExternalCashbookImportBatches");
        migrationBuilder.DropCheckConstraint(
            name: "CK_ExpectedCashSource_ExternalRegistration",
            table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "ExternalSourceSystemCode", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "ExternalLedgerIdentifier", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "ExternalAccountCode", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "ExternalCurrency", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "ExternalCreditsIncreaseBalance", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "SourceOwnerName", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "SourceOwnerRole", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "SourceOwnerWorkContact", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "SourceOwnerAuthorityEvidenceReference", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "SourceOwnerAuthorityReviewStatus", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "SourceOwnerAuthorityReviewedBy", table: "PublicSectorExpectedCashSources");
        migrationBuilder.DropColumn(name: "SourceOwnerAuthorityReviewedAt", table: "PublicSectorExpectedCashSources");
    }
}
