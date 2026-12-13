using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261211160000_EnablePostgisExtension")]
public sealed class EnablePostgisExtension : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $postgis_check$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1
                    FROM pg_available_extensions
                    WHERE name = 'postgis'
                ) THEN
                    RAISE EXCEPTION 'PostGIS extension files are not available on this PostgreSQL server';
                END IF;
            END
            $postgis_check$;

            CREATE EXTENSION IF NOT EXISTS postgis WITH SCHEMA public;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP EXTENSION IF EXISTS postgis;");
    }
}
