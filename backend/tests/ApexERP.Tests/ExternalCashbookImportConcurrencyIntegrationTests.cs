using System.Security.Claims;
using ApexERP.API.Controllers;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

/// <summary>
/// PostgreSQL acceptance tests for the external-cashbook import workflow's concurrency boundary.
/// </summary>
public sealed class ExternalCashbookImportConcurrencyIntegrationTests
{
    [PostgresFact]
    public async Task Concurrent_review_submissions_create_exactly_one_workflow()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var uploaderId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var bytes = System.Text.Encoding.UTF8.GetBytes("immutable source evidence");

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId,
                Name = "External cashbook concurrency test",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role
            {
                Id = roleId,
                CompanyId = companyId,
                Name = "Cashbook test role",
                PermissionsJson = "[]",
                IsSystemRole = false
            });
            seed.Users.Add(new User
            {
                Id = uploaderId,
                CompanyId = companyId,
                RoleId = roleId,
                Email = "cashbook-concurrency@example.test",
                PasswordHash = "test-only",
                FirstName = "Cashbook",
                LastName = "Uploader",
                IsActive = true
            });
            seed.ApprovalChains.Add(new ApprovalChain
            {
                CompanyId = companyId,
                Name = "External cashbook review",
                EntityType = "ExternalCashbookImportBatch",
                AmountThreshold = 0m,
                IsActive = true,
                Tiers =
                {
                    new ApprovalChainTier { TierOrder = 1, ApproverRoleId = roleId, SlaHours = 24 }
                }
            });
            seed.ExternalCashbookImportBatches.Add(new ExternalCashbookImportBatch
            {
                Id = batchId,
                CompanyId = companyId,
                SourceSystemCode = "TEST-SOURCE",
                SourceSystemName = "Test source",
                SourceLedgerIdentifier = "TEST-LEDGER",
                SourceAccountCode = "CASH-01",
                StatementReference = "STATEMENT-001",
                Currency = "USD",
                CreditsIncreaseBalance = true,
                PeriodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                PeriodEnd = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
                OpeningBalance = 100m,
                ClosingBalance = 100m,
                TotalDebits = 0m,
                TotalCredits = 0m,
                TransactionCount = 0,
                OriginalFileName = "statement.csv",
                MediaType = "text/csv",
                ParserVersion = "apex-ipsas24-cashbook-v1",
                Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(),
                ByteLength = bytes.LongLength,
                OriginalBytes = bytes,
                UploadedBy = uploaderId,
                UploadedAt = DateTime.UtcNow,
                Status = ExternalCashbookImportStatus.PendingIndependentReview,
                CreatedBy = uploaderId
            });
            await seed.SaveChangesAsync();
        }

        async Task<IActionResult> SubmitAsync()
        {
            await using var context = db.NewContext(companyId, uploaderId);
            var controller = new ExternalCashbookImportController(
                context, new ApprovalChainService(context), new AuditService(context));
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("sub", uploaderId.ToString("D")),
                        new Claim("company_id", companyId.ToString("D")),
                        new Claim("permissions", "PublicSectorBudgetOverride")
                    }, "integration-test"))
                }
            };
            return await controller.SubmitReview(batchId, default);
        }

        var results = await Task.WhenAll(SubmitAsync(), SubmitAsync());

        Assert.Single(results.OfType<OkObjectResult>());
        Assert.Single(results.OfType<BadRequestObjectResult>());

        await using var verify = db.NewContext(companyId);
        var batch = await verify.ExternalCashbookImportBatches.SingleAsync(x => x.Id == batchId);
        Assert.NotNull(batch.ReviewWorkflowId);
        Assert.Single(await verify.WorkflowRequests.Where(x =>
            x.RequestType == "ExternalCashbookImportBatch" && x.ReferenceId == batchId).ToListAsync());
        Assert.Single(await verify.AuditLogs.Where(x => x.EntityId == batchId &&
            x.Action == "ExternalCashbookImportBatch.SubmittedForIndependentReview").ToListAsync());
    }
}
