using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;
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
/// Controller-action acceptance tests against disposable PostgreSQL. These execute the real
/// transaction, company-scope, workflow and database-trigger paths; they do not replace a
/// full HTTP/JWT middleware test.
/// </summary>
public sealed class ExternalCashbookTransferPairControllerIntegrationTests
{
    [PostgresFact]
    public async Task Independent_proposer_and_assigned_approver_can_complete_transfer_pair()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);

        IActionResult proposal;
        await using (var proposerDb = db.NewContext(fixture.CompanyId, fixture.ProposerId))
        {
            var controller = Controller(proposerDb, fixture.CompanyId, fixture.ProposerId);
            proposal = await controller.Propose(new ProposeExternalCashbookTransferPairRequest(
                fixture.OutgoingId, fixture.IncomingId, fixture.TransferReference,
                25m, "USD", "TRANSFER-EVIDENCE-API-001", fixture.ApproverId), default);
        }

        var proposed = Assert.IsType<OkObjectResult>(proposal);
        var pair = Assert.IsType<ExternalCashbookTransferPair>(proposed.Value);
        Assert.Equal(ExternalCashbookTransferPairStatus.PendingApproval, pair.Status);
        Assert.Equal(fixture.ProposerId, pair.ProposedBy);

        IActionResult decision;
        await using (var approverDb = db.NewContext(fixture.CompanyId, fixture.ApproverId))
        {
            var controller = Controller(approverDb, fixture.CompanyId, fixture.ApproverId);
            decision = await controller.Decide(pair.Id,
                new DecideExternalCashbookTransferPairRequest(true,
                    "Independent review confirms both authenticated transfer legs."), default);
        }

        var decided = Assert.IsType<OkObjectResult>(decision);
        Assert.NotNull(decided.Value);
        await using var verify = db.NewContext(fixture.CompanyId);
        var persistedPair = await verify.ExternalCashbookTransferPairs.SingleAsync(x => x.Id == pair.Id);
        var workflow = await verify.WorkflowRequests.SingleAsync(x => x.Id == pair.WorkflowRequestId);
        Assert.Equal(ExternalCashbookTransferPairStatus.Approved, persistedPair.Status);
        Assert.Equal(fixture.ApproverId, persistedPair.ApprovedBy);
        Assert.Equal(WorkflowStatus.Approved, workflow.Status);
        Assert.Equal(fixture.ApproverId,
            (await verify.WorkflowApprovals.SingleAsync(x => x.WorkflowRequestId == workflow.Id)).ApproverId);
        Assert.Equal(ExternalCashbookTransactionStatus.Imported,
            (await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == fixture.OutgoingId)).Status);
        Assert.Equal(ExternalCashbookTransactionStatus.Imported,
            (await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == fixture.IncomingId)).Status);
        Assert.False(await verify.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
            x.CompanyId == fixture.CompanyId &&
            (x.SourceRecordId == fixture.OutgoingId || x.SourceRecordId == fixture.IncomingId)));
    }

    [PostgresFact]
    public async Task Source_uploader_cannot_propose_its_own_transfer_pair()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);
        await using var uploaderDb = db.NewContext(fixture.CompanyId, fixture.UploaderAId);
        var controller = Controller(uploaderDb, fixture.CompanyId, fixture.UploaderAId);

        var result = await controller.Propose(new ProposeExternalCashbookTransferPairRequest(
            fixture.OutgoingId, fixture.IncomingId, fixture.TransferReference,
            25m, "USD", "TRANSFER-EVIDENCE-SELF-001", fixture.ApproverId), default);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.NotNull(badRequest.Value);
        await using var verify = db.NewContext(fixture.CompanyId);
        Assert.Empty(await verify.ExternalCashbookTransferPairs.ToListAsync());
        Assert.Empty(await verify.WorkflowRequests.Where(x =>
            x.RequestType == "ExternalCashbookTransferPair").ToListAsync());
    }

    [PostgresFact]
    public async Task Transfer_pair_proposal_rejects_an_approver_from_another_company()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);
        var otherCompanyId = Guid.NewGuid();
        var otherRoleId = Guid.NewGuid();
        var foreignApproverId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = otherCompanyId, Name = "Foreign company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role
            {
                Id = otherRoleId, CompanyId = otherCompanyId, Name = "Foreign approver",
                PermissionsJson = "[]", IsSystemRole = false
            });
            seed.Users.Add(new User
            {
                Id = foreignApproverId, CompanyId = otherCompanyId, RoleId = otherRoleId,
                Email = "foreign.approver@example.test", PasswordHash = "test-only",
                FirstName = "Foreign", LastName = "Approver", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var proposerDb = db.NewContext(fixture.CompanyId, fixture.ProposerId);
        var controller = Controller(proposerDb, fixture.CompanyId, fixture.ProposerId);
        var result = await controller.Propose(new ProposeExternalCashbookTransferPairRequest(
            fixture.OutgoingId, fixture.IncomingId, fixture.TransferReference,
            25m, "USD", "TRANSFER-EVIDENCE-FOREIGN-001", foreignApproverId), default);

        Assert.IsType<BadRequestObjectResult>(result);
        await using var verify = db.NewContext(fixture.CompanyId);
        Assert.Empty(await verify.ExternalCashbookTransferPairs.ToListAsync());
    }

    [PostgresFact]
    public async Task Assigned_approver_can_reject_transfer_pair_without_changing_source_rows()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);
        IActionResult proposal;
        await using (var proposerDb = db.NewContext(fixture.CompanyId, fixture.ProposerId))
        {
            proposal = await Controller(proposerDb, fixture.CompanyId, fixture.ProposerId).Propose(
                new ProposeExternalCashbookTransferPairRequest(fixture.OutgoingId, fixture.IncomingId,
                    fixture.TransferReference, 25m, "USD", "TRANSFER-EVIDENCE-REJECT-001",
                    fixture.ApproverId), default);
        }

        var pair = Assert.IsType<ExternalCashbookTransferPair>(Assert.IsType<OkObjectResult>(proposal).Value);
        IActionResult decision;
        await using (var approverDb = db.NewContext(fixture.CompanyId, fixture.ApproverId))
        {
            decision = await Controller(approverDb, fixture.CompanyId, fixture.ApproverId).Decide(
                pair.Id, new DecideExternalCashbookTransferPairRequest(false,
                    "Evidence does not establish that these are matching internal transfer legs."), default);
        }

        Assert.IsType<OkObjectResult>(decision);
        await using var verify = db.NewContext(fixture.CompanyId);
        var persisted = await verify.ExternalCashbookTransferPairs.SingleAsync(x => x.Id == pair.Id);
        var workflow = await verify.WorkflowRequests.SingleAsync(x => x.Id == pair.WorkflowRequestId);
        Assert.Equal(ExternalCashbookTransferPairStatus.Rejected, persisted.Status);
        Assert.Equal(fixture.ApproverId, persisted.RejectedBy);
        Assert.Equal(WorkflowStatus.Rejected, workflow.Status);
        Assert.Equal(ExternalCashbookTransactionStatus.Imported,
            (await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == fixture.OutgoingId)).Status);
        Assert.Equal(ExternalCashbookTransactionStatus.Imported,
            (await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == fixture.IncomingId)).Status);
    }


    [PostgresFact]
    public async Task Only_the_assigned_approver_can_decide_a_pending_transfer_pair()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);
        IActionResult proposal;
        await using (var proposerDb = db.NewContext(fixture.CompanyId, fixture.ProposerId))
        {
            proposal = await Controller(proposerDb, fixture.CompanyId, fixture.ProposerId).Propose(
                new ProposeExternalCashbookTransferPairRequest(fixture.OutgoingId, fixture.IncomingId,
                    fixture.TransferReference, 25m, "USD", "TRANSFER-EVIDENCE-WRONG-DECIDER",
                    fixture.ApproverId), default);
        }
        var pair = Assert.IsType<ExternalCashbookTransferPair>(Assert.IsType<OkObjectResult>(proposal).Value);
        await using (var wrongApproverDb = db.NewContext(fixture.CompanyId, fixture.ProposerId))
        {
            var result = await Controller(wrongApproverDb, fixture.CompanyId, fixture.ProposerId).Decide(
                pair.Id, new DecideExternalCashbookTransferPairRequest(true,
                    "Attempted decision by the proposer."), default);
            Assert.IsType<BadRequestObjectResult>(result);
        }
        await using var verify = db.NewContext(fixture.CompanyId);
        Assert.Equal(ExternalCashbookTransferPairStatus.PendingApproval,
            (await verify.ExternalCashbookTransferPairs.SingleAsync(x => x.Id == pair.Id)).Status);
        Assert.Empty(await verify.WorkflowApprovals.Where(x => x.WorkflowRequestId == pair.WorkflowRequestId).ToListAsync());
    }

    [PostgresFact]
    public async Task Concurrent_proposals_cannot_reserve_the_same_cashbook_source_rows_twice()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);
        async Task<IActionResult> ProposeAsync(Guid actorId, string evidence)
        {
            await using var context = db.NewContext(fixture.CompanyId, actorId);
            return await Controller(context, fixture.CompanyId, actorId).Propose(
                new ProposeExternalCashbookTransferPairRequest(fixture.OutgoingId, fixture.IncomingId,
                    fixture.TransferReference, 25m, "USD", evidence, fixture.ApproverId), default);
        }

        var results = await Task.WhenAll(
            ProposeAsync(fixture.ProposerId, "TRANSFER-EVIDENCE-CONCURRENT-A"),
            ProposeAsync(fixture.SecondProposerId, "TRANSFER-EVIDENCE-CONCURRENT-B"));
        Assert.Single(results.OfType<OkObjectResult>());
        Assert.Single(results, x => x is BadRequestObjectResult || x is ConflictObjectResult);
        await using var verify = db.NewContext(fixture.CompanyId);
        Assert.Single(await verify.ExternalCashbookTransferPairs.ToListAsync());
        Assert.Single(await verify.WorkflowRequests.ToListAsync(), x =>
            x.RequestType == "ExternalCashbookTransferPair");
    }


    [Theory]
    [InlineData(24.0, "USD", "TRF-API-2026-001")]
    [InlineData(25.0, "EUR", "TRF-API-2026-001")]
    [InlineData(25.0, "USD", "WRONG-TRANSFER-REFERENCE")]
    public async Task Proposal_rejects_amount_currency_or_reference_mismatches(
        double amount, string currency, string transferReference)
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);
        await using var proposerDb = db.NewContext(fixture.CompanyId, fixture.ProposerId);
        var controller = Controller(proposerDb, fixture.CompanyId, fixture.ProposerId);
        var result = await controller.Propose(new ProposeExternalCashbookTransferPairRequest(
            fixture.OutgoingId, fixture.IncomingId, transferReference,
            (decimal)amount, currency, "TRANSFER-EVIDENCE-MISMATCH", fixture.ApproverId), default);

        Assert.IsType<BadRequestObjectResult>(result);
        await using var verify = db.NewContext(fixture.CompanyId);
        Assert.Empty(await verify.ExternalCashbookTransferPairs.ToListAsync());
        Assert.Empty(await verify.WorkflowRequests.Where(x =>
            x.RequestType == "ExternalCashbookTransferPair").ToListAsync());
    }

    [PostgresFact]
    public async Task A_source_uploader_cannot_be_nominated_as_the_independent_transfer_approver()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);
        await using var proposerDb = db.NewContext(fixture.CompanyId, fixture.ProposerId);
        var result = await Controller(proposerDb, fixture.CompanyId, fixture.ProposerId).Propose(
            new ProposeExternalCashbookTransferPairRequest(fixture.OutgoingId, fixture.IncomingId,
                fixture.TransferReference, 25m, "USD", "TRANSFER-EVIDENCE-SOURCE-APPROVER",
                fixture.UploaderAId), default);

        Assert.IsType<BadRequestObjectResult>(result);
        await using var verify = db.NewContext(fixture.CompanyId);
        Assert.Empty(await verify.ExternalCashbookTransferPairs.ToListAsync());
    }

    [PostgresFact]
    public async Task Proposal_rejects_a_source_row_that_exists_only_in_another_company()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);
        var foreignCompanyId = Guid.NewGuid();
        var foreignRoleId = Guid.NewGuid();
        var foreignUploaderId = Guid.NewGuid();
        var foreignReviewerId = Guid.NewGuid();
        var foreignBatchId = Guid.NewGuid();
        var foreignWorkflowId = Guid.NewGuid();
        var foreignRowId = Guid.NewGuid();
        var foreignBytes = Encoding.UTF8.GetBytes("foreign company cashbook source");
        var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var periodEnd = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = foreignCompanyId, Name = "Foreign source company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role
            {
                Id = foreignRoleId, CompanyId = foreignCompanyId, Name = "Foreign source role",
                PermissionsJson = "[]", IsSystemRole = false
            });
            seed.Users.AddRange(
                TestUser(foreignUploaderId, foreignCompanyId, foreignRoleId, "foreign-uploader"),
                TestUser(foreignReviewerId, foreignCompanyId, foreignRoleId, "foreign-reviewer"));
            seed.WorkflowRequests.Add(SourceWorkflow(
                foreignWorkflowId, foreignCompanyId, foreignBatchId, foreignUploaderId));
            seed.WorkflowApprovals.Add(SourceApproval(
                foreignCompanyId, foreignWorkflowId, foreignReviewerId));
            seed.ExternalCashbookImportBatches.Add(AuthenticatedBatch(
                foreignCompanyId, foreignBatchId, foreignWorkflowId, foreignUploaderId, foreignReviewerId,
                "FOREIGN-CASH", "FOREIGN-STATEMENT", foreignBytes, periodStart, periodEnd,
                0m, 25m, 40m, 65m));
            seed.ExternalCashbookImportedTransactions.Add(CashbookRow(
                foreignCompanyId, foreignRowId, foreignBatchId, "FOREIGN-ROW",
                fixture.TransferReference, "FOREIGN-CASH", 0m, 25m));
            await seed.SaveChangesAsync();
        }

        await using var proposerDb = db.NewContext(fixture.CompanyId, fixture.ProposerId);
        var result = await Controller(proposerDb, fixture.CompanyId, fixture.ProposerId).Propose(
            new ProposeExternalCashbookTransferPairRequest(
                fixture.OutgoingId, foreignRowId, fixture.TransferReference,
                25m, "USD", "TRANSFER-EVIDENCE-CROSS-COMPANY", fixture.ApproverId), default);

        Assert.IsType<BadRequestObjectResult>(result);
        await using var verify = db.NewContext(fixture.CompanyId);
        Assert.Empty(await verify.ExternalCashbookTransferPairs.ToListAsync());
        Assert.Empty(await verify.WorkflowRequests.Where(x =>
            x.RequestType == "ExternalCashbookTransferPair").ToListAsync());
    }

    [PostgresFact]
    public async Task Inactive_assigned_approver_cannot_decide_a_pending_transfer_pair()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);
        IActionResult proposal;
        await using (var proposerDb = db.NewContext(fixture.CompanyId, fixture.ProposerId))
        {
            proposal = await Controller(proposerDb, fixture.CompanyId, fixture.ProposerId).Propose(
                new ProposeExternalCashbookTransferPairRequest(
                    fixture.OutgoingId, fixture.IncomingId, fixture.TransferReference,
                    25m, "USD", "TRANSFER-EVIDENCE-INACTIVE-APPROVER", fixture.ApproverId), default);
        }
        var pair = Assert.IsType<ExternalCashbookTransferPair>(
            Assert.IsType<OkObjectResult>(proposal).Value);

        await using (var deactivate = db.NewContext(fixture.CompanyId))
        {
            var approver = await deactivate.Users.SingleAsync(x => x.Id == fixture.ApproverId);
            approver.IsActive = false;
            await deactivate.SaveChangesAsync();
        }

        await using (var approverDb = db.NewContext(fixture.CompanyId, fixture.ApproverId))
        {
            var result = await Controller(approverDb, fixture.CompanyId, fixture.ApproverId).Decide(
                pair.Id, new DecideExternalCashbookTransferPairRequest(
                    true, "Decision by a now-inactive assigned approver."), default);
            Assert.IsType<BadRequestObjectResult>(result);
        }

        await using var verify = db.NewContext(fixture.CompanyId);
        Assert.Equal(ExternalCashbookTransferPairStatus.PendingApproval,
            (await verify.ExternalCashbookTransferPairs.SingleAsync(x => x.Id == pair.Id)).Status);
        Assert.Empty(await verify.WorkflowApprovals.Where(x =>
            x.WorkflowRequestId == pair.WorkflowRequestId).ToListAsync());
    }

    [PostgresFact]
    public async Task Transfer_pair_rejects_two_cashbook_rows_with_the_same_cash_direction()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db, incomingDebit: 25m, incomingCredit: 0m);
        await using var proposerDb = db.NewContext(fixture.CompanyId, fixture.ProposerId);

        var result = await Controller(proposerDb, fixture.CompanyId, fixture.ProposerId).Propose(
            new ProposeExternalCashbookTransferPairRequest(
                fixture.OutgoingId, fixture.IncomingId, fixture.TransferReference,
                25m, "USD", "TRANSFER-EVIDENCE-SAME-DIRECTION", fixture.ApproverId), default);

        Assert.IsType<BadRequestObjectResult>(result);
        await using var verify = db.NewContext(fixture.CompanyId);
        Assert.Empty(await verify.ExternalCashbookTransferPairs.ToListAsync());
        Assert.Empty(await verify.WorkflowRequests.Where(x =>
            x.RequestType == "ExternalCashbookTransferPair").ToListAsync());
    }

    [PostgresFact]
    public async Task Concurrent_decisions_cannot_finalize_the_same_transfer_pair_twice()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db);
        IActionResult proposal;
        await using (var proposerDb = db.NewContext(fixture.CompanyId, fixture.ProposerId))
        {
            proposal = await Controller(proposerDb, fixture.CompanyId, fixture.ProposerId).Propose(
                new ProposeExternalCashbookTransferPairRequest(
                    fixture.OutgoingId, fixture.IncomingId, fixture.TransferReference,
                    25m, "USD", "TRANSFER-EVIDENCE-DECISION-RACE", fixture.ApproverId), default);
        }
        var pair = Assert.IsType<ExternalCashbookTransferPair>(
            Assert.IsType<OkObjectResult>(proposal).Value);

        async Task<IActionResult> DecideAsync(bool approve)
        {
            await using var approverDb = db.NewContext(fixture.CompanyId, fixture.ApproverId);
            return await Controller(approverDb, fixture.CompanyId, fixture.ApproverId).Decide(
                pair.Id, new DecideExternalCashbookTransferPairRequest(
                    approve, approve ? "Approve decision race." : "Reject decision race."), default);
        }

        var decisions = await Task.WhenAll(DecideAsync(true), DecideAsync(false));
        Assert.Single(decisions.OfType<OkObjectResult>());
        Assert.Single(decisions, x => x is BadRequestObjectResult || x is ConflictObjectResult);

        await using var verify = db.NewContext(fixture.CompanyId);
        var persisted = await verify.ExternalCashbookTransferPairs.SingleAsync(x => x.Id == pair.Id);
        var workflow = await verify.WorkflowRequests.SingleAsync(x => x.Id == pair.WorkflowRequestId);
        Assert.Contains(persisted.Status, new[]
        {
            ExternalCashbookTransferPairStatus.Approved,
            ExternalCashbookTransferPairStatus.Rejected
        });
        Assert.Equal(persisted.Status == ExternalCashbookTransferPairStatus.Approved
            ? WorkflowStatus.Approved : WorkflowStatus.Rejected, workflow.Status);
        Assert.Single(await verify.WorkflowApprovals.Where(x =>
            x.WorkflowRequestId == pair.WorkflowRequestId).ToListAsync());
    }

    private static ExternalCashbookTransferPairController Controller(
        ApexErpDbContext db, Guid companyId, Guid userId)
    {
        var controller = new ExternalCashbookTransferPairController(db, new AuditService(db));
        var identity = new ClaimsIdentity(new[]
        {
            new Claim("sub", userId.ToString("D")),
            new Claim("company_id", companyId.ToString("D")),
            new Claim("permissions", "PublicSectorBudgetOverride"),
            new Claim("permissions", "WorkflowDecide")
        }, "integration-test");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
        return controller;
    }

    private static async Task<Fixture> SeedAsync(TestDb db, decimal incomingDebit = 0m, decimal incomingCredit = 25m)
    {
        var companyId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var uploaderAId = Guid.NewGuid();
        var uploaderBId = Guid.NewGuid();
        var reviewerAId = Guid.NewGuid();
        var reviewerBId = Guid.NewGuid();
        var proposerId = Guid.NewGuid();
        var secondProposerId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var outgoingId = Guid.NewGuid();
        var incomingId = Guid.NewGuid();
        var batchAId = Guid.NewGuid();
        var batchBId = Guid.NewGuid();
        var sourceWorkflowAId = Guid.NewGuid();
        var sourceWorkflowBId = Guid.NewGuid();
        var transferReference = "TRF-API-2026-001";
        var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var periodEnd = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        await using var seed = db.NewContext(null);
        seed.Companies.Add(new Company
        {
            Id = companyId, Name = "Transfer Pair API Test",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        seed.Roles.Add(new Role
        {
            Id = roleId, CompanyId = companyId, Name = "Transfer Workflow Test",
            PermissionsJson = "[]", IsSystemRole = false
        });
        seed.Users.AddRange(
            TestUser(uploaderAId, companyId, roleId, "upload-a"),
            TestUser(uploaderBId, companyId, roleId, "upload-b"),
            TestUser(reviewerAId, companyId, roleId, "review-a"),
            TestUser(reviewerBId, companyId, roleId, "review-b"),
            TestUser(proposerId, companyId, roleId, "proposer"),
            TestUser(secondProposerId, companyId, roleId, "proposer-b"),
            TestUser(approverId, companyId, roleId, "approver"));
        var bytesA = Encoding.UTF8.GetBytes("source-account-a");
        var bytesB = Encoding.UTF8.GetBytes("source-account-b");
        seed.WorkflowRequests.AddRange(
            SourceWorkflow(sourceWorkflowAId, companyId, batchAId, uploaderAId),
            SourceWorkflow(sourceWorkflowBId, companyId, batchBId, uploaderBId));
        seed.WorkflowApprovals.AddRange(
            SourceApproval(companyId, sourceWorkflowAId, reviewerAId),
            SourceApproval(companyId, sourceWorkflowBId, reviewerBId));
        seed.ExternalCashbookImportBatches.AddRange(
            AuthenticatedBatch(companyId, batchAId, sourceWorkflowAId, uploaderAId, reviewerAId,
                "CASH-A", "STATEMENT-A", bytesA, periodStart, periodEnd, 25m, 0m, 100m, 75m),
            AuthenticatedBatch(companyId, batchBId, sourceWorkflowBId, uploaderBId, reviewerBId,
                "CASH-B", "STATEMENT-B", bytesB, periodStart, periodEnd,
                incomingDebit, incomingCredit, 40m, 40m + incomingCredit - incomingDebit));
        seed.ExternalCashbookImportedTransactions.AddRange(
            CashbookRow(companyId, outgoingId, batchAId, "OUT-API-1", transferReference, "CASH-A", 25m, 0m),
            CashbookRow(companyId, incomingId, batchBId, "IN-API-1", transferReference, "CASH-B",
                incomingDebit, incomingCredit));
        await seed.SaveChangesAsync();

        return new Fixture(companyId, uploaderAId, proposerId, secondProposerId, approverId,
            outgoingId, incomingId, transferReference);
    }

    private static User TestUser(Guid id, Guid companyId, Guid roleId, string suffix) => new()
    {
        Id = id, CompanyId = companyId, RoleId = roleId,
        Email = $"cashbook.{suffix}@example.test", PasswordHash = "test-only",
        FirstName = "Cashbook", LastName = suffix, IsActive = true
    };

    private static WorkflowRequest SourceWorkflow(Guid id, Guid companyId, Guid batchId, Guid uploaderId) => new()
    {
        Id = id, CompanyId = companyId, RequestType = "ExternalCashbookImportBatch",
        ReferenceId = batchId, ReferenceTable = nameof(ExternalCashbookImportBatch),
        SubmittedBy = uploaderId, Amount = 25m, Status = WorkflowStatus.Approved,
        CreatedBy = uploaderId
    };

    private static WorkflowApproval SourceApproval(Guid companyId, Guid workflowId, Guid reviewerId) => new()
    {
        CompanyId = companyId, WorkflowRequestId = workflowId, Tier = 1,
        ApproverId = reviewerId, Approved = true,
        Comments = "Independently authenticated source evidence",
        DecidedAt = DateTime.UtcNow, CreatedBy = reviewerId
    };

    private static ExternalCashbookImportBatch AuthenticatedBatch(
        Guid companyId, Guid batchId, Guid workflowId, Guid uploaderId, Guid reviewerId,
        string accountCode, string statementReference, byte[] bytes,
        DateTime periodStart, DateTime periodEnd,
        decimal debits, decimal credits, decimal opening, decimal closing) => new()
    {
        Id = batchId, CompanyId = companyId, SourceSystemCode = "IFMIS",
        SourceSystemName = "IFMIS", SourceLedgerIdentifier = "LEDGER-API-01",
        SourceAccountCode = accountCode, StatementReference = statementReference,
        Currency = "USD", CreditsIncreaseBalance = true,
        PeriodStart = periodStart, PeriodEnd = periodEnd, OpeningBalance = opening,
        ClosingBalance = closing, TotalDebits = debits, TotalCredits = credits,
        TransactionCount = 1, OriginalFileName = statementReference + ".csv",
        MediaType = "text/csv", ParserVersion = "apex-ipsas24-cashbook-v1",
        Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
        ByteLength = bytes.LongLength, OriginalBytes = bytes, UploadedBy = uploaderId,
        UploadedAt = DateTime.UtcNow, ReviewWorkflowId = workflowId,
        IndependentEvidenceReference = "BANK-CONFIRM-" + statementReference,
        IndependentlyReviewedBy = reviewerId, IndependentlyReviewedAt = DateTime.UtcNow,
        Status = ExternalCashbookImportStatus.Authenticated, CreatedBy = uploaderId
    };

    private static ExternalCashbookImportedTransaction CashbookRow(
        Guid companyId, Guid rowId, Guid batchId, string externalId,
        string reference, string accountCode, decimal debit, decimal credit)
    {
        var fingerprint = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{externalId}|{reference}|{debit}|{credit}"))).ToLowerInvariant();
        return new ExternalCashbookImportedTransaction
        {
            Id = rowId, CompanyId = companyId, ImportBatchId = batchId,
            ExternalTransactionId = externalId,
            TransactionDate = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            PostingDate = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            SourceDocumentReference = reference, Description = "Inter-account transfer",
            Debit = debit, Credit = credit, Currency = "USD",
            ExternalAccountCode = accountCode, SourceLineNumber = 2,
            TransactionFingerprint = fingerprint,
            Status = ExternalCashbookTransactionStatus.Imported, CreatedBy = Guid.NewGuid()
        };
    }

    private sealed record Fixture(
        Guid CompanyId, Guid UploaderAId, Guid ProposerId, Guid SecondProposerId, Guid ApproverId,
        Guid OutgoingId, Guid IncomingId, string TransferReference);
}
