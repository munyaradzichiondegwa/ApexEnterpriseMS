using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261221150000_AddComponentRevaluationSurplusAllocation")]
public sealed class AddComponentRevaluationSurplusAllocation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "AllocatedRevaluationSurplus",
            table: "FixedAssetComponentAllocations",
            type: "numeric(20,6)",
            nullable: false,
            defaultValue: 0m);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AllocatedRevaluationSurplus",
            table: "FixedAssetComponentAllocations");
    }
}
