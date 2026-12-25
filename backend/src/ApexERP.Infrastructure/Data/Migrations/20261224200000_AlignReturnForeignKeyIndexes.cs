using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261224200000_AlignReturnForeignKeyIndexes")]
public sealed class AlignReturnForeignKeyIndexes : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.DropIndex("IX_ArInvoiceLines_ArInvoiceId", "ArInvoiceLines");
        m.CreateIndex("IX_ArCreditNoteLines_CustomerReturnLineId", "ArCreditNoteLines", "CustomerReturnLineId");
    }

    protected override void Down(MigrationBuilder m)
    {
        m.DropIndex("IX_ArCreditNoteLines_CustomerReturnLineId", "ArCreditNoteLines");
        m.CreateIndex("IX_ArInvoiceLines_ArInvoiceId", "ArInvoiceLines", "ArInvoiceId");
    }
}
