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
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(name: "CK_CommitmentLedgerEntry_Amounts", table: "CommitmentLedgerEntries");
        migrationBuilder.AddCheckConstraint(name: "CK_CommitmentLedgerEntry_Amounts",
            table: "CommitmentLedgerEntries", sql: "\"RealisedAmountDelta\" >= 0 AND \"OutstandingAmount\" >= 0");
        migrationBuilder.DropIndex(name: "IX_ApInvoices_ReversalJournalEntryId", table: "ApInvoices");
        migrationBuilder.DropColumn(name: "ReversalJournalEntryId", table: "ApInvoices");
        migrationBuilder.DropColumn(name: "ReversedAtUtc", table: "ApInvoices");
        migrationBuilder.DropColumn(name: "ReversedBy", table: "ApInvoices");
        migrationBuilder.DropColumn(name: "ReversalReason", table: "ApInvoices");
    }
}
