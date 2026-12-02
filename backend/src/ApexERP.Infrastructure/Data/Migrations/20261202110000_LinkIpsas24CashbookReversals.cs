using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ApexERP.Infrastructure.Data;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261202110000_LinkIpsas24CashbookReversals")]
public sealed class LinkIpsas24CashbookReversals : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ReversalSourceRecordId",
            table: "PublicSectorBudgetExecutionActuals",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddForeignKey(
            name: "FK_PublicSectorBudgetExecutionActual_ReversalCashbookSource",
            table: "PublicSectorBudgetExecutionActuals",
            column: "ReversalSourceRecordId",
            principalTable: "ExternalCashbookImportedTransactions",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.CreateIndex(
            name: "UX_PublicSectorBudgetExecutionActual_ReversalSource",
            table: "PublicSectorBudgetExecutionActuals",
            column: "ReversalSourceRecordId",
            unique: true,
            filter: "\"ReversalSourceRecordId\" IS NOT NULL");

        migrationBuilder.Sql("""
CREATE OR REPLACE FUNCTION apex_guard_budget_execution_actual() RETURNS trigger AS $ipsas_actual$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW."Status" <> 0 OR NEW."CertifiedBy" IS NOT NULL OR NEW."CertifiedAt" IS NOT NULL THEN
            RAISE EXCEPTION 'Budget execution actuals must be inserted as uncertified drafts.' USING ERRCODE = 'restrict_violation';
        END IF;
        IF NEW."ReversalOfId" IS NULL AND NEW."ReversalSourceRecordId" IS NOT NULL THEN
            RAISE EXCEPTION 'A cashbook reversal source link is only valid on a compensating reversal actual.' USING ERRCODE = 'restrict_violation';
        END IF;
        IF NEW."ReversalOfId" IS NOT NULL AND
           (NEW."ReversalReason" IS NULL OR length(trim(NEW."ReversalReason")) < 10) THEN
            RAISE EXCEPTION 'A reversal requires a documented reason.' USING ERRCODE = 'restrict_violation';
        END IF;
        IF NEW."ReversalOfId" IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM "PublicSectorBudgetExecutionActuals" original
            WHERE original."Id" = NEW."ReversalOfId"
              AND original."CompanyId" = NEW."CompanyId"
              AND original."Status" = 2
              AND original."ReversalOfId" IS NULL
              AND original."Amount" = NEW."Amount"
              AND original."SourceAmount" = NEW."SourceAmount"
              AND original."Currency" = NEW."Currency"
              AND original."ExchangeRateToBudgetCurrency" = NEW."ExchangeRateToBudgetCurrency"
              AND original."ExchangeRateDate" IS NOT DISTINCT FROM NEW."ExchangeRateDate"
              AND original."ExchangeRateSource" IS NOT DISTINCT FROM NEW."ExchangeRateSource"
              AND original."ExchangeRateSourceReference" IS NOT DISTINCT FROM NEW."ExchangeRateSourceReference"
              AND original."ExchangeRateIsInverse" = NEW."ExchangeRateIsInverse"
              AND original."ExchangeRateApprovedBy" IS NOT DISTINCT FROM NEW."ExchangeRateApprovedBy"
              AND original."ExchangeRateApprovedAt" IS NOT DISTINCT FROM NEW."ExchangeRateApprovedAt"
              AND original."SourceDate" = NEW."SourceDate"
              AND original."EffectiveDate" = NEW."EffectiveDate"
              AND original."SourceReference" = NEW."SourceReference"
              AND original."CashFlowSection" = NEW."CashFlowSection"
              AND original."FundCentreId" = NEW."FundCentreId"
              AND original."GlAccountId" = NEW."GlAccountId"
              AND original."CostCentreId" IS NOT DISTINCT FROM NEW."CostCentreId"
              AND original."BudgetVersionId" = NEW."BudgetVersionId"
              AND original."BudgetVersionLineId" = NEW."BudgetVersionLineId"
              AND original."SourceKind" = NEW."SourceKind"
              AND original."SourceRecordId" = NEW."SourceRecordId"
              AND original."EventKind" <> NEW."EventKind"
              AND original."CreatedBy" IS DISTINCT FROM NEW."CreatedBy"
              AND original."CertifiedBy" IS DISTINCT FROM NEW."CreatedBy"
              AND (
                  (original."SourceKind" <> 3 AND NEW."ReversalSourceRecordId" IS NULL)
                  OR
                  (
                      original."SourceKind" = 3
                      AND NEW."ReversalSourceRecordId" IS NOT NULL
                      AND EXISTS (
                          SELECT 1
                          FROM "ExternalCashbookImportedTransactions" original_row
                          JOIN "ExternalCashbookImportedTransactions" reversal_row
                            ON reversal_row."Id" = NEW."ReversalSourceRecordId"
                          JOIN "ExternalCashbookImportBatches" original_batch
                            ON original_batch."Id" = original_row."ImportBatchId"
                          JOIN "ExternalCashbookImportBatches" reversal_batch
                            ON reversal_batch."Id" = reversal_row."ImportBatchId"
                          JOIN "PublicSectorBudgetVersions" budget_version
                            ON budget_version."Id" = NEW."BudgetVersionId"
                           AND budget_version."CompanyId" = NEW."CompanyId"
                          WHERE original_row."Id" = original."SourceRecordId"
                            AND original_row."CompanyId" = original."CompanyId"
                            AND reversal_row."CompanyId" = NEW."CompanyId"
                            AND original_row."IsReversal" = FALSE
                            AND reversal_row."IsReversal" = TRUE
                            AND reversal_row."OriginalTransactionId" = original_row."ExternalTransactionId"
                            AND original_row."Debit" = reversal_row."Credit"
                            AND original_row."Credit" = reversal_row."Debit"
                            AND original_row."Currency" = reversal_row."Currency"
                            AND original_row."ExternalAccountCode" = reversal_row."ExternalAccountCode"
                            AND original_row."Status" = 0
                            AND reversal_row."Status" = 0
                            AND original_row."TransactionDate" >= budget_version."PeriodStart"
                            AND original_row."TransactionDate" < budget_version."PeriodEnd"
                            AND reversal_row."TransactionDate" >= original_row."TransactionDate"
                            AND reversal_row."TransactionDate" >= budget_version."PeriodStart"
                            AND reversal_row."TransactionDate" < budget_version."PeriodEnd"
                            AND original_batch."CompanyId" = NEW."CompanyId"
                            AND reversal_batch."CompanyId" = NEW."CompanyId"
                            AND original_batch."Status" = 1
                            AND reversal_batch."Status" = 1
                            AND original_batch."ExpectedCashSourceId" IS NOT NULL
                            AND original_batch."ExpectedCashSourceId" = reversal_batch."ExpectedCashSourceId"
                            AND original_batch."SourceSystemCode" = reversal_batch."SourceSystemCode"
                            AND original_batch."SourceLedgerIdentifier" = reversal_batch."SourceLedgerIdentifier"
                            AND original_batch."SourceAccountCode" = reversal_batch."SourceAccountCode"
                            AND original_batch."SourceAccountCode" = original_row."ExternalAccountCode"
                            AND reversal_batch."SourceAccountCode" = reversal_row."ExternalAccountCode"
                            AND original_batch."Currency" = reversal_batch."Currency"
                            AND original_batch."CreditsIncreaseBalance" = reversal_batch."CreditsIncreaseBalance"
                            AND NULLIF(btrim(original_batch."IndependentEvidenceReference"), '') IS NOT NULL
                            AND NULLIF(btrim(reversal_batch."IndependentEvidenceReference"), '') IS NOT NULL
                            AND original_batch."IndependentlyReviewedBy" IS NOT NULL
                            AND original_batch."IndependentlyReviewedAt" IS NOT NULL
                            AND original_batch."UploadedBy" IS DISTINCT FROM original_batch."IndependentlyReviewedBy"
                            AND reversal_batch."IndependentlyReviewedBy" IS NOT NULL
                            AND reversal_batch."IndependentlyReviewedAt" IS NOT NULL
                            AND reversal_batch."UploadedBy" IS DISTINCT FROM reversal_batch."IndependentlyReviewedBy"
                            AND original."SourceAmount" = GREATEST(original_row."Debit", original_row."Credit")
                            AND NEW."SourceAmount" = GREATEST(reversal_row."Debit", reversal_row."Credit")
                            AND original."SourceDate" = original_row."TransactionDate"
                            AND original."SourceReference" = COALESCE(NULLIF(btrim(original_row."SourceDocumentReference"), ''), original_row."ExternalTransactionId")
                            AND (
                                (original_batch."CreditsIncreaseBalance" AND
                                    ((original."EventKind" = 0 AND original_row."Credit" > 0) OR
                                     (original."EventKind" = 1 AND original_row."Debit" > 0)))
                                OR
                                (NOT original_batch."CreditsIncreaseBalance" AND
                                    ((original."EventKind" = 0 AND original_row."Debit" > 0) OR
                                     (original."EventKind" = 1 AND original_row."Credit" > 0)))
                            )
                            AND (
                                (reversal_batch."CreditsIncreaseBalance" AND
                                    ((NEW."EventKind" = 0 AND reversal_row."Credit" > 0) OR
                                     (NEW."EventKind" = 1 AND reversal_row."Debit" > 0)))
                                OR
                                (NOT reversal_batch."CreditsIncreaseBalance" AND
                                    ((NEW."EventKind" = 0 AND reversal_row."Debit" > 0) OR
                                     (NEW."EventKind" = 1 AND reversal_row."Credit" > 0)))
                            )
                            AND NOT EXISTS (
                                SELECT 1 FROM "PublicSectorBudgetExecutionActuals" already_used
                                WHERE already_used."CompanyId" = NEW."CompanyId"
                                  AND (already_used."SourceRecordId" = NEW."ReversalSourceRecordId"
                                       OR already_used."ReversalSourceRecordId" = NEW."ReversalSourceRecordId")
                            )
                      )
                  )
              )
        ) THEN
            RAISE EXCEPTION 'A reversal must compensate an unreversed certified original and cite its authenticated source reversal row.' USING ERRCODE = 'restrict_violation';
        END IF;
        RETURN NEW;
    END IF;
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'Budget execution actual evidence is immutable; a controlled reversal workflow is required.' USING ERRCODE = 'restrict_violation';
    END IF;
    IF NEW."Status" = OLD."Status" THEN
        IF (to_jsonb(NEW) - 'UpdatedAt' - 'UpdatedBy') IS DISTINCT FROM
           (to_jsonb(OLD) - 'UpdatedAt' - 'UpdatedBy') THEN
            RAISE EXCEPTION 'Budget execution actual evidence and certification are immutable.' USING ERRCODE = 'restrict_violation';
        END IF;
    ELSE
        IF (to_jsonb(NEW) - 'Status' - 'CertifiedBy' - 'CertifiedAt' - 'UpdatedAt' - 'UpdatedBy') IS DISTINCT FROM
           (to_jsonb(OLD) - 'Status' - 'CertifiedBy' - 'CertifiedAt' - 'UpdatedAt' - 'UpdatedBy') THEN
            RAISE EXCEPTION 'Budget execution actual source evidence cannot be edited.' USING ERRCODE = 'restrict_violation';
        END IF;
        IF NOT ((OLD."Status" = 0 AND NEW."Status" = 1) OR
                (OLD."Status" = 1 AND NEW."Status" IN (2, 3)) OR
                (OLD."Status" = 2 AND NEW."Status" = 4)) THEN
            RAISE EXCEPTION 'Invalid budget actual status transition from % to %.', OLD."Status", NEW."Status" USING ERRCODE = 'restrict_violation';
        END IF;
        IF OLD."Status" = 2 AND NEW."Status" = 4 AND NOT EXISTS (
            SELECT 1 FROM "PublicSectorBudgetExecutionActuals" reversal
            WHERE reversal."ReversalOfId" = OLD."Id"
              AND reversal."CompanyId" = OLD."CompanyId"
              AND reversal."Status" = 2
              AND reversal."CertifiedBy" IS NOT NULL
        ) THEN
            RAISE EXCEPTION 'An original actual cannot be marked reversed without a linked compensating event.' USING ERRCODE = 'restrict_violation';
        END IF;
    END IF;
    RETURN NEW;
END;
$ipsas_actual$ LANGUAGE plpgsql;
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
CREATE OR REPLACE FUNCTION apex_guard_budget_execution_actual() RETURNS trigger AS $ipsas_actual$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW."Status" <> 0 OR NEW."CertifiedBy" IS NOT NULL OR NEW."CertifiedAt" IS NOT NULL THEN
            RAISE EXCEPTION 'Budget execution actuals must be inserted as uncertified drafts.' USING ERRCODE = 'restrict_violation';
        END IF;
        IF NEW."ReversalOfId" IS NOT NULL AND
           (NEW."ReversalReason" IS NULL OR length(trim(NEW."ReversalReason")) < 10) THEN
            RAISE EXCEPTION 'A reversal requires a documented reason.' USING ERRCODE = 'restrict_violation';
        END IF;
        IF NEW."ReversalOfId" IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM "PublicSectorBudgetExecutionActuals" original
            WHERE original."Id" = NEW."ReversalOfId"
              AND original."CompanyId" = NEW."CompanyId"
              AND original."Status" = 2
              AND original."ReversalOfId" IS NULL
              AND original."Amount" = NEW."Amount"
              AND original."SourceAmount" = NEW."SourceAmount"
              AND original."Currency" = NEW."Currency"
              AND original."ExchangeRateToBudgetCurrency" = NEW."ExchangeRateToBudgetCurrency"
              AND original."ExchangeRateDate" IS NOT DISTINCT FROM NEW."ExchangeRateDate"
              AND original."ExchangeRateSource" IS NOT DISTINCT FROM NEW."ExchangeRateSource"
              AND original."ExchangeRateSourceReference" IS NOT DISTINCT FROM NEW."ExchangeRateSourceReference"
              AND original."ExchangeRateIsInverse" = NEW."ExchangeRateIsInverse"
              AND original."ExchangeRateApprovedBy" IS NOT DISTINCT FROM NEW."ExchangeRateApprovedBy"
              AND original."ExchangeRateApprovedAt" IS NOT DISTINCT FROM NEW."ExchangeRateApprovedAt"
              AND original."SourceDate" = NEW."SourceDate"
              AND original."EffectiveDate" = NEW."EffectiveDate"
              AND original."SourceReference" = NEW."SourceReference"
              AND original."CashFlowSection" = NEW."CashFlowSection"
              AND original."FundCentreId" = NEW."FundCentreId"
              AND original."GlAccountId" = NEW."GlAccountId"
              AND original."CostCentreId" IS NOT DISTINCT FROM NEW."CostCentreId"
              AND original."BudgetVersionId" = NEW."BudgetVersionId"
              AND original."BudgetVersionLineId" = NEW."BudgetVersionLineId"
              AND original."SourceKind" = NEW."SourceKind"
              AND original."SourceRecordId" = NEW."SourceRecordId"
              AND original."EventKind" <> NEW."EventKind"
              AND original."CreatedBy" IS DISTINCT FROM NEW."CreatedBy"
              AND original."CertifiedBy" IS DISTINCT FROM NEW."CreatedBy"
        ) THEN
            RAISE EXCEPTION 'A reversal must compensate an unreversed certified original and cannot reverse another reversal.' USING ERRCODE = 'restrict_violation';
        END IF;
        RETURN NEW;
    END IF;
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'Budget execution actual evidence is immutable; a controlled reversal workflow is required.' USING ERRCODE = 'restrict_violation';
    END IF;
    IF NEW."Status" = OLD."Status" THEN
        IF (to_jsonb(NEW) - 'UpdatedAt' - 'UpdatedBy') IS DISTINCT FROM
           (to_jsonb(OLD) - 'UpdatedAt' - 'UpdatedBy') THEN
            RAISE EXCEPTION 'Budget execution actual evidence and certification are immutable.' USING ERRCODE = 'restrict_violation';
        END IF;
    ELSE
        IF (to_jsonb(NEW) - 'Status' - 'CertifiedBy' - 'CertifiedAt' - 'UpdatedAt' - 'UpdatedBy') IS DISTINCT FROM
           (to_jsonb(OLD) - 'Status' - 'CertifiedBy' - 'CertifiedAt' - 'UpdatedAt' - 'UpdatedBy') THEN
            RAISE EXCEPTION 'Budget execution actual source evidence cannot be edited.' USING ERRCODE = 'restrict_violation';
        END IF;
        IF NOT ((OLD."Status" = 0 AND NEW."Status" = 1) OR
                (OLD."Status" = 1 AND NEW."Status" IN (2, 3)) OR
                (OLD."Status" = 2 AND NEW."Status" = 4)) THEN
            RAISE EXCEPTION 'Invalid budget actual status transition from % to %.', OLD."Status", NEW."Status" USING ERRCODE = 'restrict_violation';
        END IF;
        IF OLD."Status" = 2 AND NEW."Status" = 4 AND NOT EXISTS (
            SELECT 1 FROM "PublicSectorBudgetExecutionActuals" reversal
            WHERE reversal."ReversalOfId" = OLD."Id"
              AND reversal."CompanyId" = OLD."CompanyId"
              AND reversal."Status" = 2
              AND reversal."CertifiedBy" IS NOT NULL
        ) THEN
            RAISE EXCEPTION 'An original actual cannot be marked reversed without a linked compensating event.' USING ERRCODE = 'restrict_violation';
        END IF;
    END IF;
    RETURN NEW;
END;
$ipsas_actual$ LANGUAGE plpgsql;
""");

        migrationBuilder.DropIndex(
            name: "UX_PublicSectorBudgetExecutionActual_ReversalSource",
            table: "PublicSectorBudgetExecutionActuals");

        migrationBuilder.DropForeignKey(
            name: "FK_PublicSectorBudgetExecutionActual_ReversalCashbookSource",
            table: "PublicSectorBudgetExecutionActuals");

        migrationBuilder.DropColumn(
            name: "ReversalSourceRecordId",
            table: "PublicSectorBudgetExecutionActuals");
    }
}
