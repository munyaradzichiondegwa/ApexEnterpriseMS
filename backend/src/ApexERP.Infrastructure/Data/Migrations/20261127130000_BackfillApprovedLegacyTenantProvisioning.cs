using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ApexERP.Infrastructure.Data;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261127130000_BackfillApprovedLegacyTenantProvisioning")]
public sealed class BackfillApprovedLegacyTenantProvisioning : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The platform owner confirmed four independent customer organisations. ParentCompanyId
        // is not a tenant-inference rule. Permit a clean database with none of these legacy IDs;
        // reject partial or pre-assigned sets before any tenant data is written.
        migrationBuilder.Sql("""
            SELECT 1 / CASE
                WHEN COUNT(*) = 0 THEN 1
                WHEN COUNT(*) = 4 AND BOOL_AND("TenantId" IS NULL) THEN 1
                ELSE 0
            END
            FROM "Companies"
            WHERE "Id" IN (
                'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                '2c1eca55-a7cd-4436-aaea-873141e74b39',
                '2187ef65-1c47-4f65-8541-1b543e377b70',
                '591c3f64-d2a7-40d0-8067-a06bd977667d'
            );
            """);

        migrationBuilder.Sql("""
            INSERT INTO "CustomerOrganisations"
                ("Id", "Name", "LegalName", "RegistrationNumber", "IsActive", "CreatedAt")
            SELECT v."Id", v."Name", v."LegalName", NULL, TRUE, now()
            FROM (VALUES
                ('8e6a1d1a-1a1a-4e1a-8a1a-000000000001'::uuid, 'NevTech Technology', 'NevTech Technology', 'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac'::uuid),
                ('8e6a1d1a-1a1a-4e1a-8a1a-000000000002'::uuid, 'RMZ', 'RMZ', '2c1eca55-a7cd-4436-aaea-873141e74b39'::uuid),
                ('8e6a1d1a-1a1a-4e1a-8a1a-000000000003'::uuid, 'Smith Holdings', 'Smith Holdings', '2187ef65-1c47-4f65-8541-1b543e377b70'::uuid),
                ('8e6a1d1a-1a1a-4e1a-8a1a-000000000004'::uuid, 'Starnet', 'Starnet', '591c3f64-d2a7-40d0-8067-a06bd977667d'::uuid)
            ) AS v("Id", "Name", "LegalName", "CompanyId")
            INNER JOIN "Companies" c ON c."Id" = v."CompanyId"
            WHERE (SELECT COUNT(*) FROM "Companies" WHERE "Id" IN (
                'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                '2c1eca55-a7cd-4436-aaea-873141e74b39',
                '2187ef65-1c47-4f65-8541-1b543e377b70',
                '591c3f64-d2a7-40d0-8067-a06bd977667d'
            )) = 4;
            """);

        migrationBuilder.Sql("""
            UPDATE "Companies" AS c
            SET "TenantId" = v."TenantId"
            FROM (VALUES
                ('af4b0522-e4cb-4e34-bfdc-dcdc270d22ac'::uuid, '8e6a1d1a-1a1a-4e1a-8a1a-000000000001'::uuid),
                ('2c1eca55-a7cd-4436-aaea-873141e74b39'::uuid, '8e6a1d1a-1a1a-4e1a-8a1a-000000000002'::uuid),
                ('2187ef65-1c47-4f65-8541-1b543e377b70'::uuid, '8e6a1d1a-1a1a-4e1a-8a1a-000000000003'::uuid),
                ('591c3f64-d2a7-40d0-8067-a06bd977667d'::uuid, '8e6a1d1a-1a1a-4e1a-8a1a-000000000004'::uuid)
            ) AS v("CompanyId", "TenantId")
            WHERE c."Id" = v."CompanyId"
              AND c."TenantId" IS NULL
              AND (SELECT COUNT(*) FROM "Companies" WHERE "Id" IN (
                'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                '2c1eca55-a7cd-4436-aaea-873141e74b39',
                '2187ef65-1c47-4f65-8541-1b543e377b70',
                '591c3f64-d2a7-40d0-8067-a06bd977667d'
              )) = 4;
            """);

        migrationBuilder.Sql("""
            SELECT 1 / CASE
                WHEN COUNT(*) = 0 THEN 1
                WHEN COUNT(*) = 4 AND COUNT("TenantId") = 4
                     AND COUNT(DISTINCT "TenantId") = 4 THEN 1
                ELSE 0
            END
            FROM "Companies"
            WHERE "Id" IN (
                'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                '2c1eca55-a7cd-4436-aaea-873141e74b39',
                '2187ef65-1c47-4f65-8541-1b543e377b70',
                '591c3f64-d2a7-40d0-8067-a06bd977667d'
            );
            """);

        // Match the platform's existing self-service default: one 30-day TRIAL per approved legacy tenant.
        migrationBuilder.Sql("""
            INSERT INTO "TenantSubscriptions"
                ("Id","TenantId","PlanId","Status","StartsAt","TrialEndsAt","CurrentPeriodEndsAt",
                 "SuspendedAt","CancelledAt","ExternalBillingReference","SeatOverride","CompanyOverride","CreatedAt")
            SELECT gen_random_uuid(), t."Id", p."Id", 'Trial', now(), now() + interval '30 days',
                   now() + interval '30 days', NULL, NULL, NULL, 0, 0, now()
            FROM "CustomerOrganisations" t
            JOIN "SubscriptionPlans" p ON p."Code" = 'TRIAL'
            WHERE t."Id" IN (
                '8e6a1d1a-1a1a-4e1a-8a1a-000000000001',
                '8e6a1d1a-1a1a-4e1a-8a1a-000000000002',
                '8e6a1d1a-1a1a-4e1a-8a1a-000000000003',
                '8e6a1d1a-1a1a-4e1a-8a1a-000000000004'
            )
              AND NOT EXISTS (SELECT 1 FROM "TenantSubscriptions" ts WHERE ts."TenantId" = t."Id");
            """);

        migrationBuilder.Sql("""
            INSERT INTO "TenantOnboardings"
                ("Id","TenantId","Status","CompletedStepsJson","DeploymentProfileId","CompletedAt","BlockedReason","CreatedAt")
            SELECT gen_random_uuid(), t."Id", 'AdministratorCreated',
                   '["organisation","companies","members"]'::jsonb, NULL, NULL, NULL, now()
            FROM "CustomerOrganisations" t
            WHERE t."Id" IN (
                '8e6a1d1a-1a1a-4e1a-8a1a-000000000001',
                '8e6a1d1a-1a1a-4e1a-8a1a-000000000002',
                '8e6a1d1a-1a1a-4e1a-8a1a-000000000003',
                '8e6a1d1a-1a1a-4e1a-8a1a-000000000004'
            )
              AND NOT EXISTS (SELECT 1 FROM "TenantOnboardings" o WHERE o."TenantId" = t."Id");
            """);

        // Fail the migration if the four legacy tenants cannot enter the app through the
        // same trial entitlement and onboarding state used by normal registration.
        migrationBuilder.Sql("""
            SELECT 1 / CASE
                WHEN (SELECT COUNT(*) FROM "Companies" WHERE "Id" IN (
                    'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                    '2c1eca55-a7cd-4436-aaea-873141e74b39',
                    '2187ef65-1c47-4f65-8541-1b543e377b70',
                    '591c3f64-d2a7-40d0-8067-a06bd977667d'
                )) = 0 THEN 1
                WHEN (SELECT COUNT(*) FROM "CustomerOrganisations" t
                      JOIN "TenantSubscriptions" s ON s."TenantId" = t."Id"
                      JOIN "SubscriptionPlans" p ON p."Id" = s."PlanId"
                      WHERE t."Id" IN (
                        '8e6a1d1a-1a1a-4e1a-8a1a-000000000001',
                        '8e6a1d1a-1a1a-4e1a-8a1a-000000000002',
                        '8e6a1d1a-1a1a-4e1a-8a1a-000000000003',
                        '8e6a1d1a-1a1a-4e1a-8a1a-000000000004'
                      )
                      AND t."IsActive" AND s."Status" = 'Trial'
                      AND s."TrialEndsAt" > now() AND s."CurrentPeriodEndsAt" > now()
                      AND p."Code" = 'TRIAL' AND p."IsActive") = 4
                 AND (SELECT COUNT(*) FROM "TenantOnboardings"
                      WHERE "TenantId" IN (
                        '8e6a1d1a-1a1a-4e1a-8a1a-000000000001',
                        '8e6a1d1a-1a1a-4e1a-8a1a-000000000002',
                        '8e6a1d1a-1a1a-4e1a-8a1a-000000000003',
                        '8e6a1d1a-1a1a-4e1a-8a1a-000000000004'
                      )) = 4 THEN 1
                ELSE 0
            END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException(
            "Legacy tenant provisioning is intentionally irreversible after access may have been granted. Use a separately reviewed recovery/restore plan.");
    }
}
