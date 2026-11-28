using System;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261128340000_AddZimbabweElectronicCommerceTaxWorkflow")]
public sealed class AddZimbabweElectronicCommerceTaxWorkflow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ZimbabweElectronicCommerceOperators",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                OperatorLegalName = table.Column<string>(type: "text", nullable: false),
                DomicileCountryCode = table.Column<string>(type: "text", nullable: false),
                OperatorTin = table.Column<string>(type: "text", nullable: true),
                OperatorIdentityEvidenceReference = table.Column<string>(type: "text", nullable: false),
                OperatorKind = table.Column<int>(type: "integer", nullable: false),
                ResidentRepresentativeName = table.Column<string>(type: "text", nullable: true),
                ResidentRepresentativeTin = table.Column<string>(type: "text", nullable: true),
                RepresentativeCountryCode = table.Column<string>(type: "text", nullable: true),
                RepresentativeAppointedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                AppointmentReference = table.Column<string>(type: "text", nullable: true),
                AppointmentEvidenceReference = table.Column<string>(type: "text", nullable: true),
                ZimraNotifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ZimraNotificationReference = table.Column<string>(type: "text", nullable: true),
                ZimraNotificationEvidenceReference = table.Column<string>(type: "text", nullable: true),
                FirstQualifyingRevenueDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                Status = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ZimbabweElectronicCommerceOperators", x => x.Id);
                table.CheckConstraint("CK_ZimbabweEcotOperators_Identity",
                    "length(trim(\"OperatorLegalName\")) > 0 AND length(\"DomicileCountryCode\") = 2 AND \"DomicileCountryCode\" <> 'ZW' AND length(trim(\"OperatorIdentityEvidenceReference\")) > 0 AND \"OperatorKind\" IN (0, 1)");
                table.CheckConstraint("CK_ZimbabweEcotOperators_Representative",
                    "\"RepresentativeCountryCode\" IS NULL OR length(\"RepresentativeCountryCode\") = 2");
            });

        migrationBuilder.CreateTable(
            name: "ZimbabweElectronicCommerceRevenueRecords",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                OperatorId = table.Column<Guid>(type: "uuid", nullable: false),
                SourceReference = table.Column<string>(type: "text", nullable: false),
                RevenueDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CustomerName = table.Column<string>(type: "text", nullable: false),
                CustomerCountryCode = table.Column<string>(type: "text", nullable: false),
                Currency = table.Column<string>(type: "text", nullable: false),
                GrossRevenue = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                TaxableGrossRevenue = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                TaxRate = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                TaxLiability = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                CustomerResidentInZimbabwe = table.Column<bool>(type: "boolean", nullable: false),
                ExcludedByIncomeTaxActSection12 = table.Column<bool>(type: "boolean", nullable: false),
                ExclusionLegalReference = table.Column<string>(type: "text", nullable: true),
                RequiresLegacyThresholdReview = table.Column<bool>(type: "boolean", nullable: false),
                TaxTreatmentReason = table.Column<string>(type: "text", nullable: false),
                EvidenceReference = table.Column<string>(type: "text", nullable: false),
                TaxYear = table.Column<int>(type: "integer", nullable: false),
                TaxQuarter = table.Column<int>(type: "integer", nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                ReversalOfId = table.Column<Guid>(type: "uuid", nullable: true),
                ReversalReason = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ZimbabweElectronicCommerceRevenueRecords", x => x.Id);
                table.ForeignKey("FK_ZimbabweEcotRevenue_Operator",
                    x => x.OperatorId, "ZimbabweElectronicCommerceOperators", "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ZimbabweEcotRevenue_Reversal",
                    x => x.ReversalOfId, "ZimbabweElectronicCommerceRevenueRecords", "Id",
                    onDelete: ReferentialAction.Restrict);
                table.CheckConstraint("CK_ZimbabweEcotRevenue_Amounts",
                    "\"GrossRevenue\" > 0 AND \"TaxableGrossRevenue\" >= 0 AND \"TaxableGrossRevenue\" <= \"GrossRevenue\" AND \"TaxRate\" IN (0, 0.05) AND \"TaxLiability\" >= 0");
                table.CheckConstraint("CK_ZimbabweEcotRevenue_Period",
                    "\"TaxYear\" >= 2026 AND \"TaxQuarter\" BETWEEN 1 AND 4 AND \"Currency\" = 'USD'");
                table.CheckConstraint("CK_ZimbabweEcotRevenue_Legacy",
                    "NOT \"RequiresLegacyThresholdReview\" OR (\"TaxableGrossRevenue\" = 0 AND \"TaxRate\" = 0 AND \"TaxLiability\" = 0)");
                table.CheckConstraint("CK_ZimbabweEcotRevenue_Reversal",
                    "\"ReversalOfId\" IS NULL OR (\"Status\" = 1 AND length(trim(\"ReversalReason\")) > 0 AND \"ReversalOfId\" <> \"Id\")");
            });

        migrationBuilder.CreateTable(
            name: "ZimbabweElectronicCommerceFilings",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                OperatorId = table.Column<Guid>(type: "uuid", nullable: false),
                TaxYear = table.Column<int>(type: "integer", nullable: false),
                TaxQuarter = table.Column<int>(type: "integer", nullable: false),
                ReturnVersion = table.Column<int>(type: "integer", nullable: false),
                OperatorLegalName = table.Column<string>(type: "text", nullable: false),
                OperatorTin = table.Column<string>(type: "text", nullable: false),
                RepresentativeName = table.Column<string>(type: "text", nullable: false),
                RepresentativeTin = table.Column<string>(type: "text", nullable: false),
                Currency = table.Column<string>(type: "text", nullable: false),
                PeriodStartInclusive = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                PeriodEndExclusive = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ReturnDueDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                PaymentDueDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                GrossRevenue = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                TaxableGrossRevenue = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ExcludedRevenue = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                LegacyRevenuePendingReview = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                TaxAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                RevenueCount = table.Column<int>(type: "integer", nullable: false),
                TaxableRecordCount = table.Column<int>(type: "integer", nullable: false),
                ExcludedRecordCount = table.Column<int>(type: "integer", nullable: false),
                LegacyReviewCount = table.Column<int>(type: "integer", nullable: false),
                PayloadJson = table.Column<string>(type: "text", nullable: false),
                PayloadSha256 = table.Column<string>(type: "text", nullable: false),
                IdempotencyKey = table.Column<string>(type: "text", nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                SubmissionChannel = table.Column<string>(type: "text", nullable: false),
                SubmittedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                SubmittedBy = table.Column<Guid>(type: "uuid", nullable: true),
                SubmissionReference = table.Column<string>(type: "text", nullable: true),
                SubmissionEvidenceReference = table.Column<string>(type: "text", nullable: true),
                AcknowledgedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                AcknowledgementReference = table.Column<string>(type: "text", nullable: true),
                AcknowledgementEvidenceReference = table.Column<string>(type: "text", nullable: true),
                PaymentConfirmedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                PaymentReference = table.Column<string>(type: "text", nullable: true),
                PaymentAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: true),
                PaymentCurrency = table.Column<string>(type: "text", nullable: true),
                PaymentEvidenceReference = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ZimbabweElectronicCommerceFilings", x => x.Id);
                table.ForeignKey("FK_ZimbabweEcotFiling_Operator",
                    x => x.OperatorId, "ZimbabweElectronicCommerceOperators", "Id",
                    onDelete: ReferentialAction.Restrict);
                table.CheckConstraint("CK_ZimbabweEcotFilings_Period",
                    "\"TaxYear\" >= 2026 AND \"TaxQuarter\" BETWEEN 1 AND 4 AND \"ReturnVersion\" >= 1 AND \"Currency\" = 'USD'");
                table.CheckConstraint("CK_ZimbabweEcotFilings_Amounts",
                    "\"GrossRevenue\" >= 0 AND \"TaxableGrossRevenue\" >= 0 AND \"ExcludedRevenue\" >= 0 AND \"LegacyRevenuePendingReview\" >= 0 AND \"TaxAmount\" >= 0 AND \"RevenueCount\" >= 0 AND \"TaxableRecordCount\" >= 0 AND \"ExcludedRecordCount\" >= 0 AND \"LegacyReviewCount\" >= 0");
                table.CheckConstraint("CK_ZimbabweEcotFilings_Hash",
                    "char_length(\"PayloadSha256\") = 64 AND char_length(\"IdempotencyKey\") = 64");
            });

        migrationBuilder.CreateIndex(
            name: "IX_ZimbabweElectronicCommerceOperators_CompanyId_OperatorLegalName_DomicileCountryCode",
            table: "ZimbabweElectronicCommerceOperators",
            columns: new[] { "CompanyId", "OperatorLegalName", "DomicileCountryCode" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_ZimbabweElectronicCommerceRevenueRecords_CompanyId_OperatorId_SourceReference",
            table: "ZimbabweElectronicCommerceRevenueRecords",
            columns: new[] { "CompanyId", "OperatorId", "SourceReference" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_ZimbabweElectronicCommerceRevenueRecords_CompanyId_OperatorId_TaxYear_TaxQuarter_Status",
            table: "ZimbabweElectronicCommerceRevenueRecords",
            columns: new[] { "CompanyId", "OperatorId", "TaxYear", "TaxQuarter", "Status" });
        migrationBuilder.CreateIndex(
            name: "IX_ZimbabweElectronicCommerceRevenueRecords_OperatorId", table: "ZimbabweElectronicCommerceRevenueRecords",
            column: "OperatorId");
        migrationBuilder.CreateIndex(
            name: "IX_ZimbabweElectronicCommerceRevenueRecords_ReversalOfId", table: "ZimbabweElectronicCommerceRevenueRecords",
            column: "ReversalOfId", unique: true, filter: "\"ReversalOfId\" IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ZimbabweElectronicCommerceFilings_CompanyId_OperatorId_TaxYear_TaxQuarter_ReturnVersion",
            table: "ZimbabweElectronicCommerceFilings",
            columns: new[] { "CompanyId", "OperatorId", "TaxYear", "TaxQuarter", "ReturnVersion" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_ZimbabweElectronicCommerceFilings_CompanyId_IdempotencyKey",
            table: "ZimbabweElectronicCommerceFilings",
            columns: new[] { "CompanyId", "IdempotencyKey" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_ZimbabweElectronicCommerceFilings_CompanyId_SubmissionReference",
            table: "ZimbabweElectronicCommerceFilings",
            columns: new[] { "CompanyId", "SubmissionReference" },
            unique: true, filter: "\"SubmissionReference\" IS NOT NULL");
        migrationBuilder.CreateIndex(
            name: "IX_ZimbabweElectronicCommerceFilings_OperatorId",
            table: "ZimbabweElectronicCommerceFilings", column: "OperatorId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ZimbabweElectronicCommerceFilings");
        migrationBuilder.DropTable(name: "ZimbabweElectronicCommerceRevenueRecords");
        migrationBuilder.DropTable(name: "ZimbabweElectronicCommerceOperators");
    }
}
