using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ApexERP.Infrastructure.Data;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(ApexErpDbContext))]
    [Migration("20261202170000_ProcurementLifecycleEvents")]
    public partial class ProcurementLifecycleEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProcurementLifecycleEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenderNoticeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    EventType = table.Column<string>(type: "text", nullable: false),
                    EventAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "text", nullable: false),
                    PayloadJson = table.Column<string>(type: "text", nullable: false),
                    PreviousEventHash = table.Column<string>(type: "text", nullable: false),
                    EventHash = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcurementLifecycleEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcurementLifecycleEvents_TenderNotices_TenderNoticeId",
                        column: x => x.TenderNoticeId,
                        principalTable: "TenderNotices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.CheckConstraint("CK_ProcurementLifecycleEvent_Sequence", "\"Sequence\" > 0");
                    table.CheckConstraint("CK_ProcurementLifecycleEvent_Identity",
                        "length(trim(\"EventType\")) > 0 AND length(trim(\"IdempotencyKey\")) > 0 AND length(\"EventHash\") = 64 AND (length(\"PreviousEventHash\") = 0 OR length(\"PreviousEventHash\") = 64)");
                });


            migrationBuilder.Sql(@"
                CREATE OR REPLACE FUNCTION prevent_procurement_lifecycle_event_mutation()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $function$
                BEGIN
                    RAISE EXCEPTION 'Procurement lifecycle events are append-only';
                END;
                $function$;

                CREATE TRIGGER TR_ProcurementLifecycleEvents_AppendOnly
                BEFORE UPDATE OR DELETE ON ""ProcurementLifecycleEvents""
                FOR EACH ROW EXECUTE FUNCTION prevent_procurement_lifecycle_event_mutation();
            ");

            migrationBuilder.CreateIndex(
                name: "UX_ProcurementLifecycleEvent_TenderSequence",
                table: "ProcurementLifecycleEvents",
                columns: new[] { "CompanyId", "TenderNoticeId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ProcurementLifecycleEvent_Idempotency",
                table: "ProcurementLifecycleEvents",
                columns: new[] { "CompanyId", "TenderNoticeId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProcurementLifecycleEvents_TenderNoticeId",
                table: "ProcurementLifecycleEvents",
                column: "TenderNoticeId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS TR_ProcurementLifecycleEvents_AppendOnly ON ""ProcurementLifecycleEvents""; DROP FUNCTION IF EXISTS prevent_procurement_lifecycle_event_mutation();");
            migrationBuilder.DropTable(name: "ProcurementLifecycleEvents");
        }
    }
}