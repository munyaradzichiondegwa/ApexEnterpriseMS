using ApexERP.Tests;
using ApexERP.API.Controllers;
using ApexERP.API.Services;
using Microsoft.Extensions.Configuration;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using Npgsql;

namespace ApexERP.Tests
{
    /// <summary>
    /// Real-PostgreSQL acceptance tests for the MDA/SOE fund hierarchy and commitment-control
    /// workflows. These tests deliberately exercise the database-backed service and transaction
    /// boundaries rather than only the FinancialIdentities arithmetic helper.
    /// </summary>
    public sealed class PublicSectorIntegrationTests
    {
        private static BankStatementImportBatch ZeroActivityStatement(
            Guid companyId, Guid bankAccountId, string accountNo, DateTime periodStart,
            DateTime periodEnd, decimal balance, Guid uploaderId, Guid authenticatorId,
            Guid completenessCertifierId, string statementReference)
        {
            var bytes = Encoding.UTF8.GetBytes(
                "ExternalTransactionId,TransactionDate,Description,Reference,Debit,Credit,Currency");
            return new BankStatementImportBatch
            {
                CompanyId = companyId, BankAccountId = bankAccountId,
                SourceInstitution = "Test Bank", SourceAccountReference = accountNo,
                StatementReference = statementReference, PeriodStart = periodStart, PeriodEnd = periodEnd,
                OpeningBalance = balance, ClosingBalance = balance,
                TotalDebits = 0m, TotalCredits = 0m, TransactionCount = 0,
                OriginalFileName = "zero-activity.csv", MediaType = "text/csv",
                ParserVersion = BankStatementCsvParser.ParserVersion,
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                ByteLength = bytes.Length, OriginalBytes = bytes,
                UploadedBy = uploaderId, UploadedAt = DateTime.UtcNow,
                AuthenticationMethod = BankStatementOriginAuthenticationMethod.IndependentBankConfirmation,
                AuthenticationEvidenceReference = "BANK-CONFIRM-" + statementReference,
                AuthenticatedBy = authenticatorId, AuthenticatedAt = DateTime.UtcNow,
                Status = BankStatementImportStatus.Certified,
                CompletenessCertifiedBy = completenessCertifierId,
                CompletenessCertifiedAt = DateTime.UtcNow, CreatedBy = uploaderId
            };
        }
        [PostgresFact]
        public async Task Asset_verification_scans_are_company_scoped_unique_and_immutable_after_completion()
        {
            await using var db = await TestDb.CreateAsync();
            var companyA = Guid.NewGuid();
            var companyB = Guid.NewGuid();
            await using (var seed = db.NewContext(companyA, Guid.NewGuid()))
            {
                seed.Companies.AddRange(
                    new Company { Id = companyA, Name = "Asset Verification A", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                    new Company { Id = companyB, Name = "Asset Verification B", BaseCurrency = "USD", FunctionalCurrency = "USD" });
                await seed.SaveChangesAsync();
            }

            Guid batchAId;
            Guid batchBId;
            await using (var contextA = db.NewContext(companyA, Guid.NewGuid()))
            {
                var serviceA = new AssetVerificationService(contextA);
                var batchA = await serviceA.StartBatchAsync(companyA, "HQ", Guid.NewGuid());
                batchAId = batchA.Id;
            }
            await using (var contextB = db.NewContext(companyB, Guid.NewGuid()))
            {
                var serviceB = new AssetVerificationService(contextB);
                var batchB = await serviceB.StartBatchAsync(companyB, "Branch", Guid.NewGuid());
                batchBId = batchB.Id;
            }

            await using (var contextA = db.NewContext(companyA, Guid.NewGuid()))
            {
                var serviceA = new AssetVerificationService(contextA);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    serviceA.RecordScanAsync(companyA, batchBId, "TAG-CROSS-COMPANY", null));

                var scan = await serviceA.RecordScanAsync(companyA, batchAId, "  UNREGISTERED-TAG-01  ", "Observed at reception");
                Assert.Equal("UNREGISTERED-TAG-01", scan.ScannedTagValue);
                Assert.Null(scan.FixedAssetId);
                Assert.Equal(AssetVerificationResult.Unregistered, scan.Result);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    serviceA.RecordScanAsync(companyA, batchAId, "UNREGISTERED-TAG-01", null));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    serviceA.RecordScanAsync(companyA, batchAId, new string('X', 257), null));

                var completed = await serviceA.CompleteBatchAsync(companyA, batchAId);
                Assert.True(completed.IsComplete);
                Assert.Single(completed.Scans);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    serviceA.RecordScanAsync(companyA, batchAId, "TAG-AFTER-CLOSE", null));

                var replay = await serviceA.CompleteBatchAsync(companyA, batchAId);
                Assert.True(replay.IsComplete);
                Assert.Single(replay.Scans);
            }

            await using (var verify = db.NewContext(companyA, Guid.NewGuid()))
            {
                var persisted = await verify.AssetVerificationBatches
                    .Include(x => x.Scans).SingleAsync(x => x.Id == batchAId);
                Assert.False(persisted.IsComplete); // Completion is recorded in the append-only audit log.
                Assert.True((await new AssetVerificationService(verify).CompleteBatchAsync(companyA, batchAId)).IsComplete);
                Assert.Single(persisted.Scans);
                Assert.DoesNotContain(await verify.AssetVerificationScans.ToListAsync(),
                    x => x.AssetVerificationBatchId == batchBId);
            }
        }

        [PostgresFact]
        public async Task Fund_hierarchy_enforces_vote_program_subprogram_and_financial_year()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId,
                    Name = "MDA Test",
                    BaseCurrency = "USD",
                    FunctionalCurrency = "USD"
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var vote = await service.CreateFundCentreAsync(companyId, "VOTE-01", "Ministry Vote",
                FundCentreLevel.Vote, null, 2026, 1000m, 0m);
            var program = await service.CreateFundCentreAsync(companyId, "PROG-01", "Primary Programme",
                FundCentreLevel.Program, vote.Id, 2026, 0m, 0m);
            var subProgram = await service.CreateFundCentreAsync(companyId, "SUB-01", "Primary Sub-Programme",
                FundCentreLevel.SubProgram, program.Id, 2026, 0m, 0m);

            Assert.Equal(FundCentreLevel.Vote, vote.Level);
            Assert.Equal(FundCentreLevel.Program, program.Level);
            Assert.Equal(FundCentreLevel.SubProgram, subProgram.Level);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateFundCentreAsync(companyId, "BAD-ROOT", "Invalid root",
                    FundCentreLevel.Program, null, 2026, 0m, 0m));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateFundCentreAsync(companyId, "BAD-SKIP", "Skipped level",
                    FundCentreLevel.SubProgram, vote.Id, 2026, 0m, 0m));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateFundCentreAsync(companyId, "BAD-YEAR", "Wrong financial year",
                    FundCentreLevel.Program, vote.Id, 2025, 0m, 0m));
        }

        [PostgresFact]
        public async Task Purchase_order_commitment_is_atomic_and_enforces_available_budget()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var overBudgetPoId = Guid.NewGuid();
            var validPoId = Guid.NewGuid();
            var baseCurrencyPoId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId,
                    Name = "Public Entity",
                    BaseCurrency = "USD",
                    FunctionalCurrency = "ZWG"
                });
                seed.Vendors.Add(new Vendor { Id = vendorId, CompanyId = companyId, Code = "V-001", Name = "Test Supplier" });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId,
                    CompanyId = companyId,
                    Code = "VOTE-100",
                    Name = "Operating Vote",
                    Level = FundCentreLevel.Vote,
                    FinancialYear = 2026,
                    AppropriationAmount = 100m
                });
                seed.PurchaseOrders.AddRange(
                    new PurchaseOrder
                    {
                        Id = overBudgetPoId,
                        CompanyId = companyId,
                        VendorId = vendorId,
                        PoNo = "PO-OVER",
                        IssueDate = new DateTime(2026, 1, 1),
                        Status = PurchaseOrderStatus.Draft,
                        Total = 125m,
                        Currency = "ZWG",
                        FundCentreId = fundCentreId
                    },
                    new PurchaseOrder
                    {
                        Id = validPoId,
                        CompanyId = companyId,
                        VendorId = vendorId,
                        PoNo = "PO-VALID",
                        IssueDate = new DateTime(2026, 1, 2),
                        Status = PurchaseOrderStatus.Draft,
                        Total = 80m,
                        Currency = "ZWG",
                        FundCentreId = fundCentreId
                    },
                    new PurchaseOrder
                    {
                        Id = baseCurrencyPoId,
                        CompanyId = companyId,
                        VendorId = vendorId,
                        PoNo = "PO-BASE-CURRENCY",
                        IssueDate = new DateTime(2026, 1, 3),
                        Status = PurchaseOrderStatus.Approved,
                        Total = 10m,
                        Currency = "USD",
                        FundCentreId = fundCentreId
                    });
                await seed.SaveChangesAsync();
            }

            await using (var ctx = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(ctx, new AuditService(ctx));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ctx.InTransactionAsync(async token =>
                    {
                        var po = await ctx.PurchaseOrders.SingleAsync(x => x.Id == overBudgetPoId, token);
                        po.Status = PurchaseOrderStatus.Approved;
                        await ctx.SaveChangesAsync(token);
                        await service.CommitAsync(companyId, fundCentreId, overBudgetPoId, 125m,
                            false, null, Guid.NewGuid(), null, token);
                        return true;
                    }));
            }

            await using (var verifyRollback = db.NewContext(companyId, Guid.NewGuid()))
            {
                Assert.Equal(PurchaseOrderStatus.Draft,
                    (await verifyRollback.PurchaseOrders.SingleAsync(x => x.Id == overBudgetPoId)).Status);
                Assert.Empty(await verifyRollback.Commitments.Where(x => x.PurchaseOrderId == overBudgetPoId).ToListAsync());
            }

            await using (var ctx = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(ctx, new AuditService(ctx));
                await ctx.InTransactionAsync(async token =>
                {
                    var po = await ctx.PurchaseOrders.SingleAsync(x => x.Id == validPoId, token);
                    po.Status = PurchaseOrderStatus.Approved;
                    await ctx.SaveChangesAsync(token);
                    await service.CommitAsync(companyId, fundCentreId, validPoId, 80m,
                        false, null, Guid.NewGuid(), null, token);
                    return true;
                });
            }

            await using (var verify = db.NewContext(companyId, Guid.NewGuid()))
            {
                var currencyMismatchService = new PublicSectorService(verify, new AuditService(verify));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    currencyMismatchService.CommitAsync(companyId, fundCentreId, baseCurrencyPoId,
                        10m, false, null, Guid.NewGuid()));
                Assert.Empty(await verify.Commitments.Where(x => x.PurchaseOrderId == baseCurrencyPoId).ToListAsync());

                var commitment = await verify.Commitments.SingleAsync(x => x.PurchaseOrderId == validPoId);
                Assert.Equal(80m, commitment.Amount);
                Assert.Equal(CommitmentStatus.Active, commitment.Status);

                var utilisation = await new PublicSectorService(verify, new AuditService(verify))
                    .GetBudgetUtilizationAsync(companyId, fundCentreId);
                Assert.Equal(100m, utilisation.Appropriation);
                Assert.Equal(80m, utilisation.Commitments);
                Assert.Equal(0m, utilisation.Actuals);
                Assert.Equal(20m, utilisation.Available);

                // Partial invoice realisation releases only the fulfilled portion of the encumbrance.
                var publicSector = new PublicSectorService(verify, new AuditService(verify));
                await publicSector.RealiseCommitmentAsync(companyId, commitment.Id, 30m);
                var partiallyRealised = await verify.Commitments.SingleAsync(x => x.Id == commitment.Id);
                Assert.Equal(30m, partiallyRealised.RealisedAmount);
                Assert.Equal(CommitmentStatus.Active, partiallyRealised.Status);
                var afterPartial = await publicSector.GetBudgetUtilizationAsync(companyId, fundCentreId);
                Assert.Equal(50m, afterPartial.Commitments);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    publicSector.RealiseCommitmentAsync(companyId, commitment.Id, 51m));

                await publicSector.RealiseCommitmentAsync(companyId, commitment.Id, 50m);
                var released = await verify.Commitments.SingleAsync(x => x.Id == commitment.Id);
                Assert.Equal(80m, released.RealisedAmount);
                Assert.Equal(CommitmentStatus.Released, released.Status);
                Assert.NotNull(released.ReleasedDate);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    new PublicSectorService(verify, new AuditService(verify)).CommitAsync(
                        companyId, fundCentreId, validPoId, 80m, false, null, Guid.NewGuid()));
            }
        }

        [PostgresFact]
        public async Task Procurement_goods_receipt_posts_to_GL_with_purchase_order_fund_centre()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            var inventoryAccountId = Guid.NewGuid();
            var grniAccountId = Guid.NewGuid();
            var date = new DateTime(2026, 3, 15);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company { Id = companyId, Name = "Procurement GL bridge",
                    BaseCurrency = "USD", FunctionalCurrency = "USD" });
                seed.AccountingPeriods.Add(new AccountingPeriod { CompanyId = companyId,
                    Year = 2026, PeriodNo = 3, StartDate = new DateTime(2026, 3, 1),
                    EndDate = new DateTime(2026, 3, 31) });
                seed.FundCentres.Add(new FundCentre { Id = fundCentreId, CompanyId = companyId,
                    Code = "VOTE-GRN", Name = "Goods receipt vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 10000m });
                seed.GlAccounts.AddRange(
                    new GlAccount { Id = inventoryAccountId, CompanyId = companyId, Code = "1300",
                        Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                    new GlAccount { Id = grniAccountId, CompanyId = companyId, Code = "2100",
                        Name = "Goods received not invoiced", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
                seed.CompanySettings.Add(new CompanySetting { CompanyId = companyId,
                    Key = "inventory.accounting.grniAccountId", Value = grniAccountId.ToString() });
                seed.InventoryItems.Add(new InventoryItem { Id = itemId, CompanyId = companyId,
                    Sku = "GRN-FUND-01", Name = "Vote-funded stock", AssetAccountId = inventoryAccountId,
                    CogsAccountId = inventoryAccountId, QuantityOnHand = 0m, AverageCost = 0m,
                    ValuationMethod = ValuationMethod.AVCO, IsActive = true });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var audit = new AuditService(ctx);
            var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
            var inventory = new InventoryService(ctx, gl);
            await inventory.ReceiveAsync(companyId, itemId, null, 2m, 50m, date,
                MovementType.GRN, "GRN-FUND-001", fundCentreId: fundCentreId);

            var journal = await ctx.JournalEntries.Include(x => x.Lines)
                .SingleAsync(x => x.Reference == "GRN-FUND-001");
            Assert.Equal(100m, journal.Lines.Sum(x => x.BaseDebit));
            Assert.Equal(100m, journal.Lines.Sum(x => x.BaseCredit));
            Assert.All(journal.Lines, line => Assert.Equal(fundCentreId, line.FundCentreId));
        }

        [PostgresFact]
        public async Task Year_end_carry_forward_preserves_the_next_year_fund_hierarchy()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId,
                    Name = "Year End MDA",
                    BaseCurrency = "USD",
                    FunctionalCurrency = "USD"
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var vote = await service.CreateFundCentreAsync(companyId, "VOTE-YE", "Vote",
                FundCentreLevel.Vote, null, 2026, 1000m, 0m);
            var program = await service.CreateFundCentreAsync(companyId, "PROG-YE", "Programme",
                FundCentreLevel.Program, vote.Id, 2026, 100m, 0m);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CloseYearEndAsync(companyId, program.Id, carryForward: true));

            var voteClose = await service.CloseYearEndAsync(companyId, vote.Id, carryForward: true);
            Assert.NotNull(voteClose.NewFundCentreId);

            var programClose = await service.CloseYearEndAsync(companyId, program.Id, carryForward: true);
            Assert.NotNull(programClose.NewFundCentreId);

            var nextVote = await ctx.FundCentres.SingleAsync(x => x.Id == voteClose.NewFundCentreId.Value);
            var nextProgram = await ctx.FundCentres.SingleAsync(x => x.Id == programClose.NewFundCentreId!.Value);
            Assert.Equal(2027, nextVote.FinancialYear);
            Assert.Equal(2027, nextProgram.FinancialYear);
            Assert.Equal(nextVote.Id, nextProgram.ParentId);
            Assert.Equal(100m, nextProgram.CarriedForwardAmount);

            var yearEndAudit = await ctx.AuditLogs.Where(x =>
                x.Action == "PublicSectorYearEnd.Closed" && x.EntityId == vote.Id).ToListAsync();
            Assert.Single(yearEndAudit);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CloseYearEndAsync(companyId, program.Id, carryForward: true));
        }

        [PostgresFact]
        public async Task Public_sector_budget_override_requires_an_independent_approval_chain()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var purchaseOrderId = Guid.NewGuid();
            var approverRoleId = Guid.NewGuid();
            var submitterId = Guid.NewGuid();
            var approverId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Budget Override MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", IsPublicSectorEntity = true
                });
                seed.Vendors.Add(new Vendor { Id = vendorId, CompanyId = companyId, Code = "V-OVR", Name = "Override Vendor", IsApproved = true });
                seed.Roles.Add(new Role { Id = approverRoleId, CompanyId = companyId, Name = "Budget Approver", PermissionsJson = "[]" });
                seed.Users.AddRange(
                    new User { Id = submitterId, CompanyId = companyId, Email = "budget.submitter@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true },
                    new User { Id = approverId, CompanyId = companyId, Email = "budget.approver@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-OVR", Name = "Operating Vote",
                    Level = FundCentreLevel.Vote, FinancialYear = 2026, AppropriationAmount = 100m
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = purchaseOrderId, CompanyId = companyId, VendorId = vendorId, PoNo = "PO-OVERRIDE",
                    IssueDate = new DateTime(2026, 1, 1), Status = PurchaseOrderStatus.Approved,
                    Total = 125m, Currency = "USD", FundCentreId = fundCentreId
                });
                seed.ApprovalChains.Add(new ApprovalChain
                {
                    CompanyId = companyId, Name = "Budget override approval",
                    EntityType = "PublicSectorBudgetOverride", AmountThreshold = 0m, FundCentreId = fundCentreId,
                    Tiers = new List<ApprovalChainTier> { new() { TierOrder = 1, ApproverRoleId = approverRoleId, SlaHours = 24 } }
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CommitAsync(companyId, fundCentreId, purchaseOrderId, 125m, true,
                    "Emergency appropriation", submitterId));

            var workflows = new ApprovalChainService(ctx);
            var request = await workflows.SubmitForApprovalAsync(companyId, "PublicSectorBudgetOverride",
                purchaseOrderId, "PurchaseOrder", submitterId, 125m, fundCentreId, "Emergency appropriation");
            await workflows.DecideAsync(companyId, request.Id, approverId, true, "Reviewed and approved.");
            var persistedRequest = await ctx.WorkflowRequests.SingleAsync(w => w.Id == request.Id);
            Assert.Equal(125m, persistedRequest.Amount);
            Assert.Equal(fundCentreId, persistedRequest.FundCentreId);
            Assert.Equal(WorkflowStatus.Approved, persistedRequest.Status);
            Assert.Single(await ctx.WorkflowApprovals.Where(a => a.WorkflowRequestId == request.Id).ToListAsync());

            var commitment = await service.CommitAsync(companyId, fundCentreId, purchaseOrderId, 125m,
                true, "Emergency appropriation", submitterId);
            Assert.Equal(125m, commitment.Amount);
            Assert.Equal(CommitmentStatus.Active, commitment.Status);
        }

        [PostgresFact]
        public async Task Tender_evaluation_requires_approved_vendor_valid_scoring_and_eligible_award()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var secondVendorId = Guid.NewGuid();
            var blacklistedVendorId = Guid.NewGuid();
            var expiredVendorId = Guid.NewGuid();
            var lateVendorId = Guid.NewGuid();
            var tenderDeadline = DateTime.UtcNow.AddMinutes(-5);
            var scheduledOpening = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).AddMinutes(-1);
            var tenderId = Guid.NewGuid();
            var expiredReportTenderId = Guid.NewGuid();
            var bidId = Guid.NewGuid();
            var secondBidId = Guid.NewGuid();
            var approverRoleId = Guid.NewGuid();
            var submitterId = Guid.NewGuid();
            var approverId = Guid.NewGuid();
            var reportReviewerId = Guid.NewGuid();
            var financialMemberId = Guid.NewGuid();
            var replacementFinancialId = Guid.NewGuid();
            var legalMemberId = Guid.NewGuid();
            var commercialMemberId = Guid.NewGuid();
            var conflictedMemberId = Guid.NewGuid();
            var accountingOfficerId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId,
                    Name = "Tender Evaluation MDA",
                    BaseCurrency = "USD",
                    FunctionalCurrency = "USD"
                });
                seed.Vendors.AddRange(
                    new Vendor { Id = vendorId, CompanyId = companyId, Code = "V-003", Name = "Approved Supplier", IsApproved = true, TaxClearanceValidTo = DateTime.UtcNow.AddDays(30), RegistrationValidTo = DateTime.UtcNow.AddDays(30) },
                    new Vendor { Id = secondVendorId, CompanyId = companyId, Code = "V-004", Name = "Second Approved Supplier", IsApproved = true, TaxClearanceValidTo = DateTime.UtcNow.AddDays(30), RegistrationValidTo = DateTime.UtcNow.AddDays(30) },
                    new Vendor { Id = blacklistedVendorId, CompanyId = companyId, Code = "V-005", Name = "Blacklisted Supplier", IsApproved = true, IsBlacklisted = true, BlacklistedReason = "Test blacklist", TaxClearanceValidTo = DateTime.UtcNow.AddDays(30), RegistrationValidTo = DateTime.UtcNow.AddDays(30) },
                    new Vendor { Id = expiredVendorId, CompanyId = companyId, Code = "V-006", Name = "Expired Supplier", IsApproved = true, TaxClearanceValidTo = DateTime.UtcNow.AddDays(-1), RegistrationValidTo = DateTime.UtcNow.AddDays(30) },
                    new Vendor { Id = lateVendorId, CompanyId = companyId, Code = "V-007", Name = "Late Bid Supplier", IsApproved = true, TaxClearanceValidTo = DateTime.UtcNow.AddDays(30), RegistrationValidTo = DateTime.UtcNow.AddDays(30) });
                seed.Roles.Add(new Role { Id = approverRoleId, CompanyId = companyId, Name = "Tender Approver", PermissionsJson = "[]" });
                seed.Users.AddRange(
                    new User { Id = submitterId, CompanyId = companyId, Email = "submitter@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true },
                    new User { Id = approverId, CompanyId = companyId, Email = "approver@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true },
                    new User { Id = reportReviewerId, CompanyId = companyId, Email = "report-reviewer@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true },
                    new User { Id = financialMemberId, CompanyId = companyId, Email = "finance-member@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true },
                    new User { Id = replacementFinancialId, CompanyId = companyId, Email = "replacement-finance@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true },
                    new User { Id = legalMemberId, CompanyId = companyId, Email = "legal-member@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true },
                    new User { Id = commercialMemberId, CompanyId = companyId, Email = "commercial-member@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true },
                    new User { Id = conflictedMemberId, CompanyId = companyId, Email = "conflicted-member@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true },
                    new User { Id = accountingOfficerId, CompanyId = companyId, Email = "accounting-officer@test.local", PasswordHash = "test-hash", RoleId = approverRoleId, IsActive = true });
                seed.ApprovalChains.Add(new ApprovalChain
                {
                    CompanyId = companyId, Name = "Tender award approval", EntityType = "TenderAward", AmountThreshold = 0m,
                    Tiers = new List<ApprovalChainTier> { new() { TierOrder = 1, ApproverRoleId = approverRoleId, SlaHours = 24 } }
                });
                seed.TenderNotices.Add(new TenderNotice
                {
                    Id = tenderId, CompanyId = companyId, TenderNo = "TND-2026-TEST",
                    Title = "Network equipment", SubmissionDeadline = tenderDeadline,
                    Status = TenderStatus.Open
                });
                seed.TenderNotices.Add(new TenderNotice
                {
                    Id = expiredReportTenderId, CompanyId = companyId, TenderNo = "TND-2026-EXPIRED-REPORT",
                    Title = "Expired evaluation report retention isolation", SubmissionDeadline = DateTime.UtcNow.AddDays(10),
                    Status = TenderStatus.Open
                });
                var tenderSchedule = new TenderProcurementScheduleDocument(
                    "NationalOnly", new DateOnly(2026, 9, 10), 20,
                    DateOnly.FromDateTime(tenderDeadline.AddHours(2)), DateOnly.FromDateTime(tenderDeadline.AddHours(2)),
                    new DateTimeOffset(tenderDeadline, TimeSpan.Zero).ToOffset(TimeSpan.FromHours(2)),
                    scheduledOpening, "Main Conference Room", "Clause 4.3",
                    Array.Empty<ZimbabweProcurementCalendarVersion>(),
                    "S.I. 5 of 2018 regulation 19; PPDPA Act section 46; S.I. 5 of 2018 regulation 27",
                    DateTime.UtcNow, submitterId, "Goods", 15_000m, "USD", 1m, 15_000m,
                    true, true, true, true, "ESTIMATE/GOODS-15000", null, null, 10_000m, true,
                    "S.I. 5 of 2018 as amended by S.I. 219 of 2020, regulation 10(2) and (7)-(9); PRAZ Procurement Manual Module 6");
                seed.CompanySettings.Add(new CompanySetting
                {
                    CompanyId = companyId, Key = $"procurement.tender.schedule:{tenderId:N}",
                    Value = JsonSerializer.Serialize(tenderSchedule), CreatedBy = submitterId
                });
                seed.TenderBids.AddRange(
                    new TenderBid
                    {
                        Id = bidId, CompanyId = companyId, TenderNoticeId = tenderId, VendorId = vendorId,
                        PriceAmount = 1000m, SubmittedAt = DateTime.UtcNow.AddMinutes(-10), IsLateRejected = false
                    },
                    new TenderBid
                    {
                        Id = secondBidId, CompanyId = companyId, TenderNoticeId = tenderId, VendorId = secondVendorId,
                        PriceAmount = 950m, SubmittedAt = DateTime.UtcNow.AddMinutes(-9), IsLateRejected = false
                    },
                    new TenderBid
                    {
                        CompanyId = companyId, TenderNoticeId = tenderId, VendorId = lateVendorId,
                        PriceAmount = 500m, SubmittedAt = tenderDeadline.AddMinutes(1), IsLateRejected = true
                    });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, approverId);
            var service = new TenderService(ctx, new ApprovalChainService(ctx));
            var sealedList = await service.GetTenderListAsync(companyId);
            Assert.Null(sealedList.Single(x => x.Id == tenderId).BidCount);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.BeginEvaluationAsync(companyId, tenderId));
            var openingPreparation = await service.GetOpeningPreparationAsync(companyId, tenderId, submitterId);
            Assert.Equal(2, openingPreparation.Bids.Count);
            var openingRequest = new TenderBidOpeningRequest(
                DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)),
                "Main Conference Room", "Clause 4.3", "Physical", null, "Opening Officer",
                new[] { new TenderBidOpeningWitness("Independent Witness", "AO-APPOINTMENT-2026-001") },
                Array.Empty<TenderBidOpeningAttendee>(),
                new[]
                {
                    new TenderBidOpeningEntryRequest(bidId, 1000m, "USD", null, false, null, null, null,
                        1, new[] { "Signed bid form", "Tax clearance certificate" }, null, null, true, true),
                    new TenderBidOpeningEntryRequest(secondBidId, 950m, "USD", "No discount or alternative", false, null, null, null,
                        1, new[] { "Signed bid form", "Company registration certificate" }, null, null, true, true)
                },
                "The two timely bids were opened in public. Bidder names and totals were read aloud. No rejection or disqualification decision was made.",
                "PROCUREMENT-FILE/OPENING-MINUTES-001", true, true, true);
            var incompleteOpening = openingRequest with { BidEntries = new[] { openingRequest.BidEntries[0] } };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordPublicBidOpeningAsync(companyId, tenderId, incompleteOpening, submitterId));
            var malformedSecurityCurrencyOpening = openingRequest with
            {
                BidEntries = openingRequest.BidEntries.Select((entry, index) =>
                    index == 0 ? entry with
                    {
                        BidSecurityProvided = true,
                        BidSecurityForm = "BankGuarantee",
                        BidSecurityCurrency = "US",
                        BidSecurityAmount = 100m
                    } : entry).ToArray()
            };
            var malformedSecurityCurrencyError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordPublicBidOpeningAsync(companyId, tenderId, malformedSecurityCurrencyOpening, submitterId));
            Assert.Contains("three-letter uppercase currency code", malformedSecurityCurrencyError.Message);
            var mixedCurrencyOpening = openingRequest with
            {
                BidEntries = openingRequest.BidEntries.Select((entry, index) =>
                    index == 1 ? entry with { Currency = "EUR" } : entry).ToArray()
            };
            var mixedCurrencyError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordPublicBidOpeningAsync(companyId, tenderId, mixedCurrencyOpening, submitterId));
            Assert.Contains("must match the approved tender estimate currency", mixedCurrencyError.Message);
            var openingRecord = await service.RecordPublicBidOpeningAsync(companyId, tenderId, openingRequest, submitterId);
            Assert.Equal(2, openingRecord.BidEntries.Count);

            var lifecycle = new ProcurementLifecycleService(ctx, new ZimbabweProcurementCalendarService(ctx));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.RecordOpeningMinutesRequestAsync(companyId, tenderId, vendorId,
                    "MINUTES-REQ-PREOPEN", openingRecord.OpenedAt.UtcDateTime.AddMinutes(-1),
                    "BIDDER-PORTAL/REQUEST-PREOPEN", submitterId, "opening-minutes-request-preopen"));
            var minutesReceivedAt = DateTime.UtcNow;
            var minutesRequest = await lifecycle.RecordOpeningMinutesRequestAsync(companyId, tenderId,
                vendorId, "MINUTES-REQ-001", minutesReceivedAt, "BIDDER-PORTAL/REQUEST-001",
                submitterId, "opening-minutes-request-001");
            var minutesRequestReplay = await lifecycle.RecordOpeningMinutesRequestAsync(companyId, tenderId,
                vendorId, "MINUTES-REQ-001", minutesReceivedAt, "BIDDER-PORTAL/REQUEST-001",
                submitterId, "opening-minutes-request-001");
            Assert.Equal(minutesRequest.Id, minutesRequestReplay.Id);
            Assert.Equal("TenderOpeningMinutesRequested", minutesRequest.EventType);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.RecordOpeningMinutesRequestAsync(companyId, tenderId, lateVendorId,
                    "MINUTES-REQ-LATE", minutesReceivedAt, "BIDDER-PORTAL/REQUEST-LATE",
                    submitterId, "opening-minutes-request-late"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.RecordOpeningMinutesRequestAsync(companyId, tenderId, secondVendorId,
                    "MINUTES-REQ-001", minutesReceivedAt, "BIDDER-PORTAL/REQUEST-DUPLICATE",
                    submitterId, "opening-minutes-request-duplicate"));

            var minutesSuppliedAt = DateTime.UtcNow;
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.FulfilOpeningMinutesRequestAsync(companyId, tenderId, minutesRequest.Id,
                    minutesSuppliedAt, "MINUTES-RESPONSE-001", "PROCUREMENT-FILE/MINUTES-COPY-001",
                    submitterId, "opening-minutes-fulfil-self"));
            var minutesFulfilment = await lifecycle.FulfilOpeningMinutesRequestAsync(companyId, tenderId,
                minutesRequest.Id, minutesSuppliedAt, "MINUTES-RESPONSE-001",
                "PROCUREMENT-FILE/MINUTES-COPY-001", approverId, "opening-minutes-fulfil-001");
            var minutesFulfilmentReplay = await lifecycle.FulfilOpeningMinutesRequestAsync(companyId, tenderId,
                minutesRequest.Id, minutesSuppliedAt, "MINUTES-RESPONSE-001",
                "PROCUREMENT-FILE/MINUTES-COPY-001", approverId, "opening-minutes-fulfil-001");
            Assert.Equal(minutesFulfilment.Id, minutesFulfilmentReplay.Id);
            Assert.Equal("TenderOpeningMinutesFulfilled", minutesFulfilment.EventType);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.FulfilOpeningMinutesRequestAsync(companyId, tenderId, minutesRequest.Id,
                    minutesSuppliedAt, "MINUTES-RESPONSE-002", "PROCUREMENT-FILE/MINUTES-COPY-002",
                    Guid.NewGuid(), "opening-minutes-fulfil-duplicate"));
            var openingMinutesEvents = await lifecycle.GetEventsAsync(companyId, tenderId);
            Assert.Contains(openingMinutesEvents, x => x.Id == minutesRequest.Id);
            Assert.Contains(openingMinutesEvents, x => x.Id == minutesFulfilment.Id);
            var committeeLifecycle = new ProcurementLifecycleService(ctx, new ZimbabweProcurementCalendarService(ctx),
                procurementStorageVerifiers: new[] { new TestProcurementDocumentStorageVerifier() },
                procurementAuthorityVerifiers: new[] { new TestProcurementAuthorityEvidenceVerifier() });
            // Use the same configured storage verifier for award-gate reads; the verifier is
            // required to re-fetch the accepted report bytes after attestation.
            service = new TenderService(ctx, new ApprovalChainService(ctx),
                procurementLifecycle: committeeLifecycle);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.BeginEvaluationAsync(companyId, tenderId));
            var committeeAppointmentDate = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
            var committeeMembers = new[]
            {
                new ProcurementEvaluationCommitteeMember(submitterId, "PMU Adviser", "PMU Adviser", "Procurement",
                    true, false, false, false, false, false, "COI/PMU/001", null, "APPOINT/PMU/001"),
                new ProcurementEvaluationCommitteeMember(approverId, "Technical Evaluator", "Technical Evaluator", "Technical",
                    false, true, true, false, false, false, "COI/TECH/001", null, "APPOINT/TECH/001"),
                new ProcurementEvaluationCommitteeMember(financialMemberId, "Financial Officer", "Financial Officer", "Financial",
                    false, true, false, true, false, false, "COI/FIN/001", null, "APPOINT/FIN/001"),
                new ProcurementEvaluationCommitteeMember(legalMemberId, "Legal Specialist", "Legal Specialist", "Legal",
                    false, true, false, false, true, false, "COI/LEGAL/001", null, "APPOINT/LEGAL/001"),
                new ProcurementEvaluationCommitteeMember(commercialMemberId, "Commercial Specialist", "Commercial Specialist", "Commercial",
                    false, true, false, false, true, false, "COI/COMM/001", null, "APPOINT/COMM/001"),
                new ProcurementEvaluationCommitteeMember(conflictedMemberId, "Conflicted Procurement Adviser", "Technical Adviser", "Technical",
                    false, false, false, false, false, true, "COI/DECLARED/001", "RECUSAL/DECLARED/001", "APPOINT/DECLARED/001")
            };
            var incompleteCommittee = committeeMembers.Take(3).ToArray();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.RecordEvaluationCommitteeAppointmentAsync(companyId, tenderId,
                    "AO-APPT-001", new string('a', 64), committeeAppointmentDate,
                    "AO-DELEGATION/001", incompleteCommittee, accountingOfficerId, "committee-incomplete"));
            var votingPmuRoster = committeeMembers.Select(x => x.UserId == submitterId
                ? x with { HasVotingRights = true }
                : x).ToArray();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.RecordEvaluationCommitteeAppointmentAsync(companyId, tenderId,
                    "AO-APPT-001", new string('a', 64), committeeAppointmentDate,
                    "AO-DELEGATION/001", votingPmuRoster, accountingOfficerId, "committee-pmu-vote"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.RecordEvaluationCommitteeAppointmentAsync(companyId, tenderId,
                    "AO-APPT-001", new string('a', 64), committeeAppointmentDate,
                    "AO-DELEGATION/001", committeeMembers, approverId, "committee-appointing-member"));
            var conflictedPmuRoster = committeeMembers.Select(x => x.UserId == submitterId
                ? x with { ConflictDeclared = true, RecusalEvidenceReference = "RECUSAL/PMU/001" }
                : x).ToArray();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.RecordEvaluationCommitteeAppointmentAsync(companyId, tenderId,
                    "AO-APPT-001", new string('a', 64), committeeAppointmentDate,
                    "AO-DELEGATION/001", conflictedPmuRoster, accountingOfficerId, "committee-pmu-conflict"));
            var conflictedVotingRoster = committeeMembers.Select(x => x.UserId == legalMemberId
                ? x with { ConflictDeclared = true, RecusalEvidenceReference = null }
                : x).ToArray();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.RecordEvaluationCommitteeAppointmentAsync(companyId, tenderId,
                    "AO-APPT-001", new string('a', 64), committeeAppointmentDate,
                    "AO-DELEGATION/001", conflictedVotingRoster, accountingOfficerId, "committee-conflict"));

            var committeeAppointment = await committeeLifecycle.RecordEvaluationCommitteeAppointmentAsync(
                companyId, tenderId, "AO-APPT-001", new string('a', 64), committeeAppointmentDate,
                "AO-DELEGATION/001", committeeMembers, accountingOfficerId, "committee-appointment-001");
            var committeeAppointmentReplay = await committeeLifecycle.RecordEvaluationCommitteeAppointmentAsync(
                companyId, tenderId, "AO-APPT-001", new string('a', 64), committeeAppointmentDate,
                "AO-DELEGATION/001", committeeMembers, accountingOfficerId, "committee-appointment-001");
            Assert.Equal(committeeAppointment.Id, committeeAppointmentReplay.Id);
            Assert.Equal("ProcurementEvaluationCommitteeAppointed", committeeAppointment.EventType);
            Assert.True(await committeeLifecycle.IsEvaluationCommitteeValidAsync(companyId, tenderId));
            Assert.False(await committeeLifecycle.IsEvaluationCommitteeVotingMemberAsync(companyId, tenderId, conflictedMemberId));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.RecordEvaluationCommitteeMemberRecusalAsync(companyId, tenderId,
                    legalMemberId, "A committee member cannot independently make the accounting-officer recusal decision",
                    "COI/LEGAL/POST-APPT-001", "RECUSAL/LEGAL/001", "AO-DELEGATION/RECUSAL-001",
                    approverId, "committee-member-attempted-recusal"));
            var financialRecusal = await committeeLifecycle.RecordEvaluationCommitteeMemberRecusalAsync(
                companyId, tenderId, financialMemberId, "Declared financial interest after appointment",
                "COI/FIN/POST-APPT-001", "RECUSAL/FIN/001", "AO-DELEGATION/RECUSAL-001",
                accountingOfficerId, "committee-financial-recusal-001");
            var financialRecusalReplay = await committeeLifecycle.RecordEvaluationCommitteeMemberRecusalAsync(
                companyId, tenderId, financialMemberId, "Declared financial interest after appointment",
                "COI/FIN/POST-APPT-001", "RECUSAL/FIN/001", "AO-DELEGATION/RECUSAL-001",
                accountingOfficerId, "committee-financial-recusal-001");
            Assert.Equal(financialRecusal.Id, financialRecusalReplay.Id);
            Assert.False(await committeeLifecycle.IsEvaluationCommitteeValidAsync(companyId, tenderId));
            Assert.False(await committeeLifecycle.IsEvaluationCommitteeVotingMemberAsync(companyId, tenderId, financialMemberId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.RecordEvaluationCommitteeMemberRecusalAsync(companyId, tenderId,
                    financialMemberId, "Self-recusal is not independent", "COI/SELF/001", "RECUSAL/SELF/001",
                    "AO-DELEGATION/RECUSAL-001", financialMemberId, "committee-self-recusal"));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.AmendEvaluationCommitteeAppointmentAsync(companyId, tenderId,
                    committeeAppointment.Id, "Attempt to reinstate a recused member",
                    "AO-APPT-REJECTED", new string('b', 64), committeeAppointmentDate,
                    "AO-DELEGATION/002", committeeMembers, accountingOfficerId, "committee-reinstate-recused"));
            var amendedCommitteeMembers = committeeMembers.Where(x => x.UserId != conflictedMemberId)
                .Select(x => x.UserId == financialMemberId
                    ? new ProcurementEvaluationCommitteeMember(replacementFinancialId, "Replacement Financial Officer",
                        "Financial Officer", "Financial", false, true, false, true, false, false,
                        "COI/FIN/002", null, "APPOINT/FIN/002")
                    : x).ToArray();
            var reinstatedDeclaredConflictRoster = amendedCommitteeMembers.Append(
                committeeMembers.Single(x => x.UserId == conflictedMemberId) with
                { ConflictDeclared = false, HasVotingRights = true, RecusalEvidenceReference = null }).ToArray();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.AmendEvaluationCommitteeAppointmentAsync(companyId, tenderId,
                    committeeAppointment.Id, "Attempt to reinstate a member with an existing conflict declaration",
                    "AO-APPT-REJECTED-CONFLICT", new string('e', 64), committeeAppointmentDate,
                    "AO-DELEGATION/REJECTED", reinstatedDeclaredConflictRoster,
                    accountingOfficerId, "committee-reinstate-declared-conflict"));
            var committeeAmendment = await committeeLifecycle.AmendEvaluationCommitteeAppointmentAsync(
                companyId, tenderId, committeeAppointment.Id, "Replace recused financial officer before evaluation",
                "AO-APPT-002", new string('b', 64), committeeAppointmentDate,
                "AO-DELEGATION/002", amendedCommitteeMembers, accountingOfficerId, "committee-amendment-001");
            var committeeAmendmentReplay = await committeeLifecycle.AmendEvaluationCommitteeAppointmentAsync(
                companyId, tenderId, committeeAppointment.Id, "Replace recused financial officer before evaluation",
                "AO-APPT-002", new string('b', 64), committeeAppointmentDate,
                "AO-DELEGATION/002", amendedCommitteeMembers, accountingOfficerId, "committee-amendment-001");
            Assert.Equal(committeeAmendment.Id, committeeAmendmentReplay.Id);
            Assert.Equal("ProcurementEvaluationCommitteeAppointmentAmended", committeeAmendment.EventType);
            Assert.True(await committeeLifecycle.IsEvaluationCommitteeValidAsync(companyId, tenderId));
            Assert.False(await committeeLifecycle.IsEvaluationCommitteeVotingMemberAsync(companyId, tenderId, financialMemberId));
            Assert.True(await committeeLifecycle.IsEvaluationCommitteeVotingMemberAsync(companyId, tenderId, replacementFinancialId));
            var commercialCommitteeUser = await ctx.Users.SingleAsync(x => x.Id == commercialMemberId);
            commercialCommitteeUser.IsActive = false;
            await ctx.SaveChangesAsync();
            Assert.False(await committeeLifecycle.IsEvaluationCommitteeValidAsync(companyId, tenderId));
            commercialCommitteeUser.IsActive = true;
            await ctx.SaveChangesAsync();
            Assert.True(await committeeLifecycle.IsEvaluationCommitteeValidAsync(companyId, tenderId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.AmendEvaluationCommitteeAppointmentAsync(companyId, tenderId,
                    committeeAppointment.Id, "Stale appointment must be rejected",
                    "AO-APPT-003", new string('c', 64), committeeAppointmentDate,
                    "AO-DELEGATION/003", amendedCommitteeMembers, accountingOfficerId, "committee-amendment-stale"));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.RecordEvaluationCommitteeAppointmentAsync(companyId, tenderId,
                    "AO-APPT-003", new string('c', 64), committeeAppointmentDate,
                    "AO-DELEGATION/003", amendedCommitteeMembers, accountingOfficerId, "committee-appointment-duplicate"));
            await using (var unauthorisedScorerContext = db.NewContext(companyId, accountingOfficerId))
            {
                var unauthorisedScorer = new TenderService(unauthorisedScorerContext,
                    new ApprovalChainService(unauthorisedScorerContext));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    unauthorisedScorer.ScoreBidAsync(companyId, bidId, 80m, 90m, 70m, 0.4m, 0.4m, 0.2m));
            }

            var genericSettings = new SettingsService(ctx);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                genericSettings.GetAsync(companyId, $"procurement.tender.opening:{tenderId:N}"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                genericSettings.SetAsync(companyId, $"procurement.tender.opening:{tenderId:N}", "{}", submitterId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordPublicBidOpeningAsync(companyId, tenderId, openingRequest, submitterId));
            var openedList = await service.GetTenderListAsync(companyId);
            Assert.Equal(2, openedList.Single(x => x.Id == tenderId).BidCount);
            var evaluation = await service.BeginEvaluationAsync(companyId, tenderId);
            Assert.Equal(TenderStatus.Evaluation, evaluation.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.AmendEvaluationCommitteeAppointmentAsync(companyId, tenderId,
                    committeeAmendment.Id, "Amendment after evaluation is blocked",
                    "AO-APPT-004", new string('d', 64), committeeAppointmentDate,
                    "AO-DELEGATION/004", amendedCommitteeMembers, accountingOfficerId, "committee-amendment-after-evaluation"));
            var committeeAmendmentAfterEvaluation = await committeeLifecycle.AmendEvaluationCommitteeAppointmentAsync(
                companyId, tenderId, committeeAppointment.Id, "Replace recused financial officer before evaluation",
                "AO-APPT-002", new string('b', 64), committeeAppointmentDate,
                "AO-DELEGATION/002", amendedCommitteeMembers, accountingOfficerId, "committee-amendment-001");
            Assert.Equal(committeeAmendment.Id, committeeAmendmentAfterEvaluation.Id);
            var legalRecusal = await committeeLifecycle.RecordEvaluationCommitteeMemberRecusalAsync(
                companyId, tenderId, legalMemberId, "Conflict identified during evaluation",
                "COI/LEGAL/POST-APPT-001", "RECUSAL/LEGAL/001", "AO-DELEGATION/RECUSAL-002",
                accountingOfficerId, "committee-legal-recusal-001");
            var legalRecusalReplay = await committeeLifecycle.RecordEvaluationCommitteeMemberRecusalAsync(
                companyId, tenderId, legalMemberId, "Conflict identified during evaluation",
                "COI/LEGAL/POST-APPT-001", "RECUSAL/LEGAL/001", "AO-DELEGATION/RECUSAL-002",
                accountingOfficerId, "committee-legal-recusal-001");
            Assert.Equal(legalRecusal.Id, legalRecusalReplay.Id);
            Assert.True(await committeeLifecycle.IsEvaluationCommitteeValidAsync(companyId, tenderId));
            Assert.False(await committeeLifecycle.IsEvaluationCommitteeVotingMemberAsync(companyId, tenderId, legalMemberId));
            await using (var recusedScorerContext = db.NewContext(companyId, legalMemberId))
            {
                var recusedScorer = new TenderService(recusedScorerContext, new ApprovalChainService(recusedScorerContext));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    recusedScorer.ScoreBidAsync(companyId, bidId, 80m, 90m, 70m, 0.4m, 0.4m, 0.2m));
            }
            var committeeAppointmentAfterEvaluation = await committeeLifecycle.RecordEvaluationCommitteeAppointmentAsync(
                companyId, tenderId, "AO-APPT-001", new string('a', 64), committeeAppointmentDate,
                "AO-DELEGATION/001", committeeMembers, accountingOfficerId, "committee-appointment-001");
            Assert.Equal(committeeAppointment.Id, committeeAppointmentAfterEvaluation.Id);

            // Evaluation re-reads the immutable public-opening record rather than trusting
            // an earlier opening-time check. A changed currency register must stop scoring.
            var openingSetting = await ctx.CompanySettings.SingleAsync(x =>
                x.CompanyId == companyId && x.Key == $"procurement.tender.opening:{tenderId:N}");
            var originalOpeningJson = openingSetting.Value;
            openingSetting.Value = JsonSerializer.Serialize(openingRecord with
            {
                BidEntries = openingRecord.BidEntries.Select((entry, index) =>
                    index == 1 ? entry with { Currency = "EUR" } : entry).ToArray()
            });
            await ctx.SaveChangesAsync();
            var tamperedCurrencyError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ScoreBidAsync(companyId, bidId, 80m, 90m, 70m, 0.4m, 0.4m, 0.2m));
            Assert.Contains("approved tender estimate currency", tamperedCurrencyError.Message);
            openingSetting.Value = originalOpeningJson;
            await ctx.SaveChangesAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ScoreBidAsync(companyId, bidId, 80m, 90m, 70m, 0.5m, 0.5m, 0.5m));
            var scored = await service.ScoreBidAsync(companyId, bidId, 80m, 90m, 70m, 0.4m, 0.4m, 0.2m);
            Assert.Equal(82m, scored.TotalScore);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ScoreBidAsync(companyId, secondBidId, 70m, 80m, 70m, 0.5m, 0.3m, 0.2m));
            var secondScored = await service.ScoreBidAsync(companyId, secondBidId, 70m, 80m, 70m, 0.4m, 0.4m, 0.2m);
            Assert.Equal(74m, secondScored.TotalScore);

            // The financial basis is checked again at award submission, not only at opening/scoring.
            openingSetting.Value = JsonSerializer.Serialize(openingRecord with
            {
                BidEntries = openingRecord.BidEntries.Select((entry, index) =>
                    index == 1 ? entry with { Currency = "EUR" } : entry).ToArray()
            });
            await ctx.SaveChangesAsync();
            var awardCurrencyError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SubmitAwardForApprovalAsync(companyId, tenderId, vendorId, submitterId));
            Assert.Contains("approved tender estimate currency", awardCurrencyError.Message);
            openingSetting.Value = originalOpeningJson;
            await ctx.SaveChangesAsync();

            // Scoring alone is not a complete evaluation report. Award approval must fail
            // until a signed, criteria-versioned report is registered and independently accepted.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SubmitAwardForApprovalAsync(companyId, tenderId, vendorId, submitterId));
            var evaluationReportDate = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
            const string evaluationReportSchedule = "RETENTION-SCHEDULE/EVALUATION/2026";
            await committeeLifecycle.RecordProcurementRetentionScheduleAsync(companyId, tenderId,
                evaluationReportSchedule, "EvaluationReport", 3650, evaluationReportDate, null,
                "PUBLIC RECORDS AND ARCHIVES ACT / APPROVED EVALUATION RECORDS SCHEDULE",
                "AUTH/RECORDS/EVALUATION-SCHEDULE-2026", submitterId,
                "evaluation-report-retention-2026", default, "TEST-AUTHORITY");
            var evaluationReport = await committeeLifecycle.ProposeProcurementFileAsync(companyId, tenderId,
                "EvaluationReport", "TND-2026-TEST/EVALUATION-REPORT",
                "Signed criteria-versioned evaluation report — CRITERIA-V1", 1,
                new string('e', 64), evaluationReportDate, "Confidential",
                evaluationReportSchedule, "DMS/EVALUATION-REPORT/001", submitterId,
                "evaluation-report-proposal-001", default, "TEST-DMS");
            await committeeLifecycle.ReviewProcurementFileAsync(companyId, tenderId,
                evaluationReport.ProposalEventId, true,
                "Verified signed report, approved criteria version, individual scores, moderation and award recommendation.",
                "AUTH/EVALUATION-REPORT/INDEPENDENT-REVIEW-001", accountingOfficerId,
                "evaluation-report-review-001", default, "TEST-AUTHORITY");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.SubmitEvaluationReportAttestationAsync(companyId, tenderId,
                    evaluationReport.ProposalEventId, "CRITERIA-V1", "CRITERIA/EVIDENCE/V1",
                    "RESPONSIVENESS/ASSESSMENT/V1", "ARITHMETIC/RECONCILIATION/V1",
                    "CURRENCY/CONVERSION/V1", "SIGNATURE/EVIDENCE/V1", secondVendorId,
                    submitterId, "evaluation-report-attestation-wrong-winner"));
            var evaluationReportAttestation = await committeeLifecycle.SubmitEvaluationReportAttestationAsync(
                companyId, tenderId, evaluationReport.ProposalEventId, "CRITERIA-V1",
                "CRITERIA/EVIDENCE/V1", "RESPONSIVENESS/ASSESSMENT/V1",
                "ARITHMETIC/RECONCILIATION/V1", "CURRENCY/CONVERSION/V1",
                "SIGNATURE/EVIDENCE/V1", vendorId, submitterId, "evaluation-report-attestation-v1");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.ReviewEvaluationReportAttestationAsync(companyId, tenderId,
                    evaluationReportAttestation.Id, true, "Self-review must be rejected",
                    "AUTH/EVALUATION-REPORT/SELF-REVIEW", submitterId,
                    "evaluation-report-attestation-self-review"));
            var evaluationReportAttestationReview = await committeeLifecycle.ReviewEvaluationReportAttestationAsync(
                companyId, tenderId, evaluationReportAttestation.Id, true,
                "Verified the signed report against the locked criteria and complete eligible-bid score snapshot.",
                "AUTH/EVALUATION-REPORT/STRUCTURED-REVIEW-001", reportReviewerId,
                "evaluation-report-attestation-review-v1");
            Assert.Equal("EvaluationReportAttestationReviewed", evaluationReportAttestationReview.EventType);
            Assert.True(await committeeLifecycle.HasAcceptedCurrentEvaluationReportAttestationAsync(
                companyId, tenderId, evaluationReport.ProposalEventId, new string('e', 64)));

            // An accepted file is not sufficient once its approved retention period has expired.
            // Isolate the expired record on a separate tender so it cannot invalidate the live
            // evaluation-report register for the award-path scenario below.
            var expiredReportDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-400));
            const string expiredReportSchedule = "RETENTION-SCHEDULE/EVALUATION/EXPIRED";
            await committeeLifecycle.RecordProcurementRetentionScheduleAsync(companyId, expiredReportTenderId,
                expiredReportSchedule, "EvaluationReport", 365, expiredReportDate, null,
                "PUBLIC RECORDS AND ARCHIVES ACT / APPROVED EVALUATION RECORDS SCHEDULE",
                "AUTH/RECORDS/EVALUATION-SCHEDULE-EXPIRED", submitterId,
                "evaluation-report-retention-expired", default, "TEST-AUTHORITY");
            var expiredEvaluationReport = await committeeLifecycle.ProposeProcurementFileAsync(companyId, expiredReportTenderId,
                "EvaluationReport", "TND-2026-EXPIRED-REPORT/EVALUATION-REPORT",
                "Expired retained evaluation report", 1, new string('a', 64), expiredReportDate,
                "Confidential", expiredReportSchedule, "DMS/EVALUATION-REPORT/EXPIRED", submitterId,
                "evaluation-report-proposal-expired", default, "TEST-DMS");
            await committeeLifecycle.ReviewProcurementFileAsync(companyId, expiredReportTenderId,
                expiredEvaluationReport.ProposalEventId, true,
                "File bytes and historical contents verified; retention period has elapsed.",
                "AUTH/EVALUATION-REPORT/EXPIRED-REVIEW", accountingOfficerId,
                "evaluation-report-review-expired", default, "TEST-AUTHORITY");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                committeeLifecycle.SubmitEvaluationReportAttestationAsync(companyId, expiredReportTenderId,
                    expiredEvaluationReport.ProposalEventId, "CRITERIA-V1", "CRITERIA/EVIDENCE/V1",
                    "RESPONSIVENESS/ASSESSMENT/V1", "ARITHMETIC/RECONCILIATION/V1",
                    "CURRENCY/CONVERSION/V1", "SIGNATURE/EVIDENCE/EXPIRED", vendorId,
                    submitterId, "evaluation-report-attestation-expired"));

            var pendingEvaluationReportRevision = await committeeLifecycle.ProposeProcurementFileAsync(
                companyId, tenderId, "EvaluationReport", "TND-2026-TEST/EVALUATION-REPORT",
                "Signed criteria-versioned evaluation report — CRITERIA-V1 revision 2", 2,
                new string('f', 64), evaluationReportDate, "Confidential",
                evaluationReportSchedule, "DMS/EVALUATION-REPORT/002", submitterId,
                "evaluation-report-proposal-002", default, "TEST-DMS");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SubmitAwardForApprovalAsync(companyId, tenderId, vendorId, submitterId));
            await committeeLifecycle.ReviewProcurementFileAsync(companyId, tenderId,
                pendingEvaluationReportRevision.ProposalEventId, true,
                "Independently verified the revised signed report and reconciled the complete evaluation matrix.",
                "AUTH/EVALUATION-REPORT/INDEPENDENT-REVIEW-002", accountingOfficerId,
                "evaluation-report-review-002", default, "TEST-AUTHORITY");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SubmitAwardForApprovalAsync(companyId, tenderId, vendorId, submitterId));
            var revisedEvaluationReportAttestation = await committeeLifecycle.SubmitEvaluationReportAttestationAsync(
                companyId, tenderId, pendingEvaluationReportRevision.ProposalEventId, "CRITERIA-V1",
                "CRITERIA/EVIDENCE/V1", "RESPONSIVENESS/ASSESSMENT/V1",
                "ARITHMETIC/RECONCILIATION/V1", "CURRENCY/CONVERSION/V1",
                "SIGNATURE/EVIDENCE/V2", vendorId, submitterId, "evaluation-report-attestation-v2");
            await committeeLifecycle.ReviewEvaluationReportAttestationAsync(companyId, tenderId,
                revisedEvaluationReportAttestation.Id, true,
                "Verified the revised signed report and reconciled every eligible bid to the current score snapshot.",
                "AUTH/EVALUATION-REPORT/STRUCTURED-REVIEW-002", reportReviewerId,
                "evaluation-report-attestation-review-v2");
            Assert.True(await committeeLifecycle.HasAcceptedCurrentEvaluationReportAttestationAsync(
                companyId, tenderId, pendingEvaluationReportRevision.ProposalEventId, new string('f', 64)));
            var snapshotBid = await ctx.TenderBids.SingleAsync(x => x.Id == bidId);
            var acceptedSnapshotTotal = snapshotBid.TotalScore;
            snapshotBid.TotalScore = acceptedSnapshotTotal + 1m;
            await ctx.SaveChangesAsync();
            Assert.False(await committeeLifecycle.HasAcceptedCurrentEvaluationReportAttestationAsync(
                companyId, tenderId, pendingEvaluationReportRevision.ProposalEventId, new string('f', 64)));
            snapshotBid.TotalScore = acceptedSnapshotTotal;
            await ctx.SaveChangesAsync();
            openingSetting.Value = JsonSerializer.Serialize(openingRecord with
            {
                BidEntries = openingRecord.BidEntries.Select((entry, index) =>
                    index == 1 ? entry with { Currency = "EUR" } : entry).ToArray()
            });
            await ctx.SaveChangesAsync();
            Assert.False(await committeeLifecycle.HasAcceptedCurrentEvaluationReportAttestationAsync(
                companyId, tenderId, pendingEvaluationReportRevision.ProposalEventId, new string('f', 64)));
            openingSetting.Value = originalOpeningJson;
            await ctx.SaveChangesAsync();
            Assert.True(await committeeLifecycle.HasAcceptedCurrentEvaluationReportAttestationAsync(
                companyId, tenderId, pendingEvaluationReportRevision.ProposalEventId, new string('f', 64)));
            await using var isolatedReportContext = db.NewContext(companyId, submitterId);
            var isolatedReportLifecycle = new ProcurementLifecycleService(isolatedReportContext,
                new ZimbabweProcurementCalendarService(isolatedReportContext),
                procurementStorageVerifiers: new[] { new TestProcurementDocumentStorageVerifier() });
            var isolatedReportFile = (await isolatedReportLifecycle.GetProcurementFileRegisterAsync(companyId, tenderId))
                .Single(x => x.ProposalEventId == pendingEvaluationReportRevision.ProposalEventId);
            Assert.True(isolatedReportFile.RetentionExpiresOn.HasValue,
                "The approved EvaluationReport retention schedule must be visible to a fresh company-scoped DbContext.");
            var isolatedReportStatus = await isolatedReportLifecycle.GetEvaluationReportAttestationStatusAsync(
                companyId, tenderId, pendingEvaluationReportRevision.ProposalEventId, new string('f', 64));
            Assert.True(isolatedReportStatus.Accepted && isolatedReportStatus.SnapshotCurrent,
                isolatedReportStatus.FailureReason ?? "The accepted report attestation must remain current across DbContexts.");

            await using var tamperedReportContext = db.NewContext(companyId, submitterId);
            var tamperedStorageVerifier = new TestProcurementDocumentStorageVerifier(returnWrongDigest: true);
            var tamperedReportLifecycle = new ProcurementLifecycleService(tamperedReportContext,
                new ZimbabweProcurementCalendarService(tamperedReportContext),
                procurementStorageVerifiers: new[] { tamperedStorageVerifier });
            Assert.False(await tamperedReportLifecycle.HasAcceptedCurrentEvaluationReportAttestationAsync(
                companyId, tenderId, pendingEvaluationReportRevision.ProposalEventId, new string('f', 64)),
                "Award readiness must fail when the current DMS bytes no longer match the accepted report digest.");




            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AwardAsync(companyId, tenderId, Guid.NewGuid(), "Unsupported supplier"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AwardAsync(companyId, tenderId, vendorId, " "));

            var winningVendor = await ctx.Vendors.SingleAsync(v => v.Id == vendorId);
            winningVendor.IsApproved = false;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AwardAsync(companyId, tenderId, vendorId, "Approval was revoked after bid submission."));

            winningVendor.IsApproved = true;
            await ctx.SaveChangesAsync();
            // Exercise the cross-worker race with independent DbContexts. The transaction-scoped
            // tender lock must make simultaneous submissions converge on one live workflow.
            await using var concurrentContextA = db.NewContext(companyId, submitterId);
            await using var concurrentContextB = db.NewContext(companyId, submitterId);
            var concurrentLifecycleA = new ProcurementLifecycleService(concurrentContextA,
                new ZimbabweProcurementCalendarService(concurrentContextA),
                procurementStorageVerifiers: new[] { new TestProcurementDocumentStorageVerifier() });
            var concurrentLifecycleB = new ProcurementLifecycleService(concurrentContextB,
                new ZimbabweProcurementCalendarService(concurrentContextB),
                procurementStorageVerifiers: new[] { new TestProcurementDocumentStorageVerifier() });
            var concurrentServiceA = new TenderService(concurrentContextA,
                new ApprovalChainService(concurrentContextA), procurementLifecycle: concurrentLifecycleA);
            var concurrentServiceB = new TenderService(concurrentContextB,
                new ApprovalChainService(concurrentContextB), procurementLifecycle: concurrentLifecycleB);
            var concurrentRequests = await Task.WhenAll(
                concurrentServiceA.SubmitAwardForApprovalAsync(companyId, tenderId, vendorId, submitterId),
                concurrentServiceB.SubmitAwardForApprovalAsync(companyId, tenderId, vendorId, submitterId));
            Assert.Equal(concurrentRequests[0].Id, concurrentRequests[1].Id);

            var approvalService = new ApprovalChainService(ctx);
            var approvalRequest = await service.SubmitAwardForApprovalAsync(companyId, tenderId, vendorId, submitterId);
            Assert.Equal(concurrentRequests[0].Id, approvalRequest.Id);
            var repeatedApprovalRequest = await service.SubmitAwardForApprovalAsync(companyId, tenderId, vendorId, submitterId);
            Assert.Equal(approvalRequest.Id, repeatedApprovalRequest.Id);
            Assert.Single(await ctx.WorkflowRequests.Where(x => x.CompanyId == companyId &&
                x.RequestType == "TenderAward" && x.ReferenceId == bidId).ToListAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                approvalService.DecideAsync(companyId, approvalRequest.Id, approverId, false, " "));
            await approvalService.DecideAsync(companyId, approvalRequest.Id, approverId, false,
                "The evaluation report omitted the mandatory local-content verification evidence.");
            var rejectedWorkflow = await ctx.WorkflowRequests.Include(x => x.Approvals)
                .SingleAsync(x => x.Id == approvalRequest.Id);
            Assert.Equal(WorkflowStatus.Rejected, rejectedWorkflow.Status);
            Assert.Contains(rejectedWorkflow.Approvals, x => !x.Approved);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SubmitAwardForApprovalAsync(companyId, tenderId, vendorId, submitterId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ResubmitRejectedAwardForApprovalAsync(companyId, tenderId, vendorId,
                    Guid.NewGuid(), submitterId, "Attempt to reference an unrelated workflow."));
            var resubmissionReason = "Completed independent local-content verification and attached the signed assessment.";
            var resubmittedWorkflow = await service.ResubmitRejectedAwardForApprovalAsync(
                companyId, tenderId, vendorId, approvalRequest.Id, submitterId, resubmissionReason);
            Assert.Equal(WorkflowStatus.Pending, resubmittedWorkflow.Status);
            Assert.Contains(approvalRequest.Id.ToString("D"), resubmittedWorkflow.Notes);
            Assert.Contains(resubmissionReason, resubmittedWorkflow.Notes);
            var repeatedResubmission = await service.ResubmitRejectedAwardForApprovalAsync(
                companyId, tenderId, vendorId, approvalRequest.Id, submitterId, resubmissionReason);
            Assert.Equal(resubmittedWorkflow.Id, repeatedResubmission.Id);
            var preservedRejectedWorkflow = await ctx.WorkflowRequests.Include(x => x.Approvals)
                .SingleAsync(x => x.Id == approvalRequest.Id);
            Assert.Equal(WorkflowStatus.Rejected, preservedRejectedWorkflow.Status);
            Assert.Single(preservedRejectedWorkflow.Approvals);
            Assert.Equal(2, await ctx.WorkflowRequests.CountAsync(x => x.CompanyId == companyId &&
                x.RequestType == "TenderAward" && x.ReferenceId == bidId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AwardAsync(companyId, tenderId, vendorId, "Award must not bypass approval."));
            await approvalService.DecideAsync(companyId, resubmittedWorkflow.Id, approverId, true,
                "Corrected evaluation evidence independently verified and accepted.");
            var awarded = await service.AwardAsync(companyId, tenderId, vendorId, "Highest evaluated compliant bid.");
            Assert.Equal(TenderStatus.Awarded, awarded.Status);
            Assert.Equal(vendorId, awarded.AwardedVendorId);

            var awardApprovalHistory = await service.GetAwardApprovalHistoryAsync(companyId, tenderId);
            Assert.Equal(2, awardApprovalHistory.Count);
            Assert.Equal(approvalRequest.Id, awardApprovalHistory[0].WorkflowId);
            Assert.Equal(WorkflowStatus.Rejected, awardApprovalHistory[0].Status);
            Assert.Single(awardApprovalHistory[0].Decisions);
            Assert.False(awardApprovalHistory[0].Decisions[0].Approved);
            Assert.Equal(approverId, awardApprovalHistory[0].Decisions[0].ApproverId);
            Assert.Equal(resubmittedWorkflow.Id, awardApprovalHistory[1].WorkflowId);
            Assert.Equal(WorkflowStatus.Approved, awardApprovalHistory[1].Status);
            Assert.Single(awardApprovalHistory[1].Decisions);
            Assert.True(awardApprovalHistory[1].Decisions[0].Approved);
            Assert.Equal(resubmissionReason, awardApprovalHistory[1].Notes!.Split("Reason: ").Last());

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AwardAsync(companyId, tenderId, secondVendorId, "A second award must not overwrite the finalised award."));
            var persistedTender = await ctx.TenderNotices.SingleAsync(x => x.Id == tenderId);
            Assert.Equal(vendorId, persistedTender.AwardedVendorId);

            var tenderAudit = await ctx.AuditLogs.Where(x => x.CompanyId == companyId &&
                x.EntityId == tenderId && x.Action.StartsWith("Tender.")).Select(x => x.Action).ToListAsync();
            Assert.Contains("Tender.EvaluationStarted", tenderAudit);
            Assert.Contains("Tender.Awarded", tenderAudit);
            var bidAudit = await ctx.AuditLogs.Where(x => x.CompanyId == companyId &&
                (x.EntityId == bidId || x.EntityId == secondBidId) && x.Action == "Tender.BidScored")
                .ToListAsync();
            Assert.Equal(2, bidAudit.Count);
            Assert.All(bidAudit, entry =>
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.BeforeValueJson));
                Assert.False(string.IsNullOrWhiteSpace(entry.AfterValueJson));
            });
        }

        [PostgresFact]
        public async Task Below_threshold_procurement_requires_authorised_pmu_route_and_limits_scoring_to_pmu_officer()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var creatorId = Guid.NewGuid();
            var pmuOfficerId = Guid.NewGuid();
            var outsiderId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            var tenderId = Guid.NewGuid();
            var legacyTenderId = Guid.NewGuid();
            var bidId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var deadline = DateTime.UtcNow.AddMinutes(-10);
            await using (var seed = db.NewContext(companyId, creatorId))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "PMU Evaluation MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Procurement Officer", PermissionsJson = "[]" });
                seed.Users.AddRange(
                    new User { Id = creatorId, CompanyId = companyId, Email = "creator-pmu@test.local", PasswordHash = "test-hash", RoleId = roleId, IsActive = true },
                    new User { Id = pmuOfficerId, CompanyId = companyId, Email = "pmu-officer@test.local", PasswordHash = "test-hash", RoleId = roleId, IsActive = true },
                    new User { Id = outsiderId, CompanyId = companyId, Email = "outsider-pmu@test.local", PasswordHash = "test-hash", RoleId = roleId, IsActive = true });
                seed.TenderNotices.AddRange(
                    new TenderNotice
                    {
                        Id = tenderId, CompanyId = companyId, TenderNo = "TND-2026-PMU",
                        Title = "Below-threshold goods", SubmissionDeadline = deadline,
                        Status = TenderStatus.Open, CreatedBy = creatorId
                    },
                    new TenderNotice
                    {
                        Id = legacyTenderId, CompanyId = companyId, TenderNo = "TND-2026-LEGACY",
                        Title = "Legacy tender without threshold assessment", SubmissionDeadline = deadline,
                        Status = TenderStatus.Open, CreatedBy = creatorId
                    });
                var legacySchedule = new TenderProcurementScheduleDocument(
                    "NationalOnly", new DateOnly(2026, 9, 10), 20,
                    DateOnly.FromDateTime(deadline.AddHours(2)), DateOnly.FromDateTime(deadline.AddHours(2)),
                    new DateTimeOffset(deadline, TimeSpan.Zero).ToOffset(TimeSpan.FromHours(2)),
                    DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).AddMinutes(-1),
                    "PMU Conference Room", "Clause 4.3", Array.Empty<ZimbabweProcurementCalendarVersion>(),
                    "Legacy schedule without threshold assessment", DateTime.UtcNow, creatorId);
                var schedule = new TenderProcurementScheduleDocument(
                    "NationalOnly", new DateOnly(2026, 9, 10), 20,
                    DateOnly.FromDateTime(deadline.AddHours(2)), DateOnly.FromDateTime(deadline.AddHours(2)),
                    new DateTimeOffset(deadline, TimeSpan.Zero).ToOffset(TimeSpan.FromHours(2)),
                    DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).AddMinutes(-1),
                    "PMU Conference Room", "Clause 4.3", Array.Empty<ZimbabweProcurementCalendarVersion>(),
                    "S.I. 5 of 2018 regulation 19; PPDPA Act sections 17-18",
                    DateTime.UtcNow, creatorId, "Goods", 9_000m, "USD", 1m, 9_000m,
                    true, true, true, true, "ESTIMATE/GOODS-9000", null, null, 10_000m, false,
                    "S.I. 5 of 2018 as amended by S.I. 219 of 2020, regulation 10(2) and (7)-(9); PRAZ Procurement Manual Module 6");
                seed.CompanySettings.AddRange(
                    new CompanySetting
                    {
                        CompanyId = companyId, Key = $"procurement.tender.schedule:{tenderId:N}",
                        Value = JsonSerializer.Serialize(schedule), CreatedBy = creatorId
                    },
                    new CompanySetting
                    {
                        CompanyId = companyId, Key = $"procurement.tender.opening:{tenderId:N}",
                        Value = "{}", CreatedBy = creatorId
                    },
                    new CompanySetting
                    {
                        CompanyId = companyId, Key = $"procurement.tender.schedule:{legacyTenderId:N}",
                        Value = JsonSerializer.Serialize(legacySchedule), CreatedBy = creatorId
                    },
                    new CompanySetting
                    {
                        CompanyId = companyId, Key = $"procurement.tender.opening:{legacyTenderId:N}",
                        Value = "{}", CreatedBy = creatorId
                    });
                seed.Vendors.Add(new Vendor
                {
                    Id = vendorId, CompanyId = companyId, Code = "V-PMU-001",
                    Name = "PMU Route Supplier", Currency = "USD", IsApproved = true
                });
                seed.TenderBids.Add(new TenderBid
                {
                    Id = bidId, CompanyId = companyId, TenderNoticeId = tenderId,
                    VendorId = vendorId, PriceAmount = 8_500m,
                    SubmittedAt = DateTime.UtcNow.AddMinutes(-20), IsLateRejected = false
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, pmuOfficerId);
            var lifecycle = new ProcurementLifecycleService(ctx, new ZimbabweProcurementCalendarService(ctx));
            var tenderService = new TenderService(ctx, new ApprovalChainService(ctx));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tenderService.BeginEvaluationAsync(companyId, tenderId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tenderService.BeginEvaluationAsync(companyId, legacyTenderId));

            var route = await lifecycle.RecordPmuEvaluationRouteAsync(companyId, tenderId,
                "PMU/MDA/01", "Below-threshold estimate supported by approved procurement plan.",
                "AO-AUTHORITY/PMU/001", new[] { pmuOfficerId }, pmuOfficerId, "pmu-route-001");
            var replay = await lifecycle.RecordPmuEvaluationRouteAsync(companyId, tenderId,
                "PMU/MDA/01", "Below-threshold estimate supported by approved procurement plan.",
                "AO-AUTHORITY/PMU/001", new[] { pmuOfficerId }, pmuOfficerId, "pmu-route-001");
            Assert.Equal(route.Id, replay.Id);
            Assert.True(await lifecycle.IsPmuEvaluationOfficerAsync(companyId, tenderId, pmuOfficerId));
            Assert.False(await lifecycle.IsPmuEvaluationOfficerAsync(companyId, tenderId, outsiderId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.RecordPmuEvaluationRouteAsync(companyId, tenderId,
                    "PMU/MDA/01", "Duplicate route", "AO-AUTHORITY/PMU/001",
                    new[] { outsiderId }, outsiderId, "pmu-route-duplicate"));

            var evaluation = await tenderService.BeginEvaluationAsync(companyId, tenderId);
            Assert.Equal(TenderStatus.Evaluation, evaluation.Status);
            var routeAfterEvaluation = await lifecycle.RecordPmuEvaluationRouteAsync(companyId, tenderId,
                "PMU/MDA/01", "Below-threshold estimate supported by approved procurement plan.",
                "AO-AUTHORITY/PMU/001", new[] { pmuOfficerId }, pmuOfficerId, "pmu-route-001");
            Assert.Equal(route.Id, routeAfterEvaluation.Id);
            var scored = await tenderService.ScoreBidAsync(companyId, bidId,
                80m, 90m, 70m, 0.4m, 0.4m, 0.2m);
            Assert.Equal(82m, scored.TotalScore);
            await using var outsiderContext = db.NewContext(companyId, outsiderId);
            var outsiderService = new TenderService(outsiderContext, new ApprovalChainService(outsiderContext));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                outsiderService.ScoreBidAsync(companyId, bidId, 80m, 90m, 70m, 0.4m, 0.4m, 0.2m));
        }

        [PostgresFact]
        public async Task Regulated_tender_requires_an_independently_approved_calendar_and_enforces_minimum_working_days()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var makerId = Guid.NewGuid();
            var approverId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Procurement Calendar MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Procurement Officer", PermissionsJson = "[]" });
                seed.Users.AddRange(
                    new User { Id = makerId, CompanyId = companyId, Email = "calendar.maker@test.local", PasswordHash = "test-hash", RoleId = roleId, IsActive = true },
                    new User { Id = approverId, CompanyId = companyId, Email = "calendar.approver@test.local", PasswordHash = "test-hash", RoleId = roleId, IsActive = true });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var calendars = new ZimbabweProcurementCalendarService(ctx);
            var draft = await calendars.Create2026DraftAsync(companyId, makerId);
            Assert.Equal("Draft", draft.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                calendars.ApproveAsync(companyId, 2026, 1, makerId));
            var approved = await calendars.ApproveAsync(companyId, 2026, 1, approverId);
            Assert.Equal("Approved", approved.Status);
            Assert.Equal(15, approved.Holidays.Count);

            var tenderService = new TenderService(ctx, new ApprovalChainService(ctx),
                new AuditService(ctx), calendars, utcNow: () => new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
            var closing = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.FromHours(2));
            var opening = new DateTimeOffset(2026, 12, 29, 11, 0, 0, TimeSpan.FromHours(2));
            var tender = await tenderService.CreateRegulatedTenderAsync(companyId, "National competitive tender",
                "Test specifications", new DateOnly(2026, 11, 27), "NationalOnly", closing,
                opening, "PRAZ Conference Hall", "Bidding document clause 4.2",
                "Goods", 15_000m, "USD", 1m, true, true, true, true, "ESTIMATE/GOODS-15000", null, null, makerId);
            Assert.Equal(closing.UtcDateTime, tender.SubmissionDeadline);
            var schedule = await tenderService.GetProcurementScheduleAsync(companyId, tender.Id);
            Assert.NotNull(schedule);
            Assert.Equal(20, schedule!.MinimumWorkingDays);
            Assert.Equal(new DateOnly(2026, 12, 29), schedule.MinimumClosingDate);
            Assert.Contains(schedule.CalendarVersions, x => x.Year == 2026 && x.Version == 1);
            Assert.Equal("Goods", schedule.ProcurementCategory);
            Assert.Equal(15_000m, schedule.EstimatedPriceUsd);
            Assert.Equal(10_000m, schedule.EvaluationCommitteeThresholdUsd);
            Assert.True(schedule.RequiresEvaluationCommittee);

            // Legacy tenders must be backfilled from the original published record, never inferred.
            var legacyTender = await tenderService.CreateTenderAsync(companyId, "Legacy tender requiring schedule backfill",
                "Legacy specifications", closing.UtcDateTime);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tenderService.BeginEvaluationAsync(companyId, legacyTender.Id));
            var backfilledSchedule = await tenderService.BackfillLegacyTenderScheduleAsync(
                companyId, legacyTender.Id, new DateOnly(2026, 11, 27), "NationalOnly", closing, opening,
                "PRAZ Conference Hall", "Bidding document clause 4.2", "Goods", 15_000m, "USD", 1m,
                true, true, true, true, "ESTIMATE/LEGACY-15000", null, null,
                "PUBLISHED-BIDDING-DOCUMENT/LEGACY-001", makerId, "legacy-schedule-backfill-001");
            Assert.True(backfilledSchedule.IsLegacyBackfill);
            Assert.Equal("PUBLISHED-BIDDING-DOCUMENT/LEGACY-001", backfilledSchedule.BackfillSourceEvidenceReference);
            Assert.True(backfilledSchedule.RequiresEvaluationCommittee);
            var backfillReplay = await tenderService.BackfillLegacyTenderScheduleAsync(
                companyId, legacyTender.Id, new DateOnly(2026, 11, 27), "NationalOnly", closing, opening,
                "PRAZ Conference Hall", "Bidding document clause 4.2", "Goods", 15_000m, "USD", 1m,
                true, true, true, true, "ESTIMATE/LEGACY-15000", null, null,
                "PUBLISHED-BIDDING-DOCUMENT/LEGACY-001", makerId, "legacy-schedule-backfill-001");
            Assert.Equal(backfilledSchedule.RecordedAt, backfillReplay.RecordedAt);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tenderService.BackfillLegacyTenderScheduleAsync(
                    companyId, legacyTender.Id, new DateOnly(2026, 11, 27), "NationalOnly", closing, opening,
                    "PRAZ Conference Hall", "Bidding document clause 4.2", "Goods", 16_000m, "USD", 1m,
                    true, true, true, true, "ESTIMATE/LEGACY-15000", null, null,
                    "PUBLISHED-BIDDING-DOCUMENT/LEGACY-001", makerId, "legacy-schedule-backfill-001"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tenderService.BackfillLegacyTenderScheduleAsync(
                    companyId, legacyTender.Id, new DateOnly(2026, 11, 27), "NationalOnly",
                    closing.AddMinutes(1), opening, "PRAZ Conference Hall", "Bidding document clause 4.2",
                    "Goods", 15_000m, "USD", 1m, true, true, true, true,
                    "ESTIMATE/LEGACY-15000", null, null, "PUBLISHED-BIDDING-DOCUMENT/LEGACY-002",
                    makerId, "legacy-schedule-invalid-deadline"));

            var foreignCurrencyTender = await tenderService.CreateRegulatedTenderAsync(companyId,
                "Foreign-currency works tender", null, new DateOnly(2026, 11, 27), "NationalOnly",
                closing, opening, "PRAZ Conference Hall", "Bidding document clause 4.2",
                "ConstructionWorks", 10_000_000m, "ZWG", 0.002m, true, true, true, true,
                "ESTIMATE/WORKS-ZWG-10000000", "RBZ-FX-RATE/2026-12-01", new DateOnly(2026, 12, 1), makerId);
            var foreignSchedule = await tenderService.GetProcurementScheduleAsync(companyId, foreignCurrencyTender.Id);
            Assert.NotNull(foreignSchedule);
            Assert.Equal(20_000m, foreignSchedule!.EstimatedPriceUsd);
            Assert.Equal(20_000m, foreignSchedule.EvaluationCommitteeThresholdUsd);
            Assert.True(foreignSchedule.RequiresEvaluationCommittee);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tenderService.CreateRegulatedTenderAsync(companyId, "Unsubstantiated FX tender", null,
                    new DateOnly(2026, 11, 27), "NationalOnly", closing, opening,
                    "PRAZ Conference Hall", "Bidding document clause 4.2", "Goods",
                    9_000m, "ZWG", 0.002m, true, true, true, true, "ESTIMATE/NO-FX",
                    null, null, makerId));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tenderService.CreateRegulatedTenderAsync(companyId, "Too-short tender", null,
                    new DateOnly(2026, 11, 27), "NationalOnly",
                    new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(2)),
                    new DateTimeOffset(2026, 12, 29, 11, 0, 0, TimeSpan.FromHours(2)),
                    "PRAZ Conference Hall", "Bidding document clause 4.2",
                    "Goods", 15_000m, "USD", 1m, true, true, true, true, "ESTIMATE/GOODS-15000", null, null, makerId));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                calendars.CalculateCompetitiveBiddingDeadlineAsync(companyId,
                    new DateOnly(2026, 12, 15), "NationalAndInternational"));
        }

        [PostgresFact]
        public async Task Vendor_self_registration_is_pending_and_cannot_set_eligibility_or_bank_details()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var tenantId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId))
            {
                seed.CustomerOrganisations.Add(new CustomerOrganisation
                {
                    Id = tenantId, Name = "Supplier Registration Tenant", IsActive = true
                });
                seed.Companies.Add(new Company
                {
                    Id = companyId, TenantId = tenantId, Name = "Registration MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId);
            var registrationEmail = new RecordingEmailDeliveryService();
            var controller = new VendorPortalController(ctx,
                new TenderService(ctx, new ApprovalChainService(ctx)), registrationEmail);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            };
            var result = Assert.IsType<AcceptedResult>(await controller.RegisterSupplier(
                new VendorSelfRegistrationRequest(companyId, "New Supplier Ltd",
                    "registration@example.test", "Jane Doe", "+263771234567",
                    "Harare, Zimbabwe", "ICT"), CancellationToken.None));
            using var response = JsonDocument.Parse(JsonSerializer.Serialize(result.Value));
            Assert.Equal("PendingEmailVerification", response.RootElement.GetProperty("status").GetString());
            Assert.Equal("AcceptedBySmtpRelay", response.RootElement.GetProperty("emailDispatchStatus").GetString());
            Assert.NotNull(registrationEmail.Body);
            var vendor = await ctx.Vendors.SingleAsync(x => x.CompanyId == companyId);
            var approvalActor = Guid.NewGuid();
            var eligibilityController = new SupplyChainController(ctx, null!, null!, new AuditService(ctx));
            eligibilityController.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("company_id", companyId.ToString()),
                        new Claim("sub", approvalActor.ToString())
                    }, "test"))
                }
            };
            var eligibilityRequest = new SupplyChainController.VendorEligibilityUpdateRequest(
                true, false, null, DateTime.UtcNow.AddDays(60), DateTime.UtcNow.AddDays(60));
            var blockedApproval = Assert.IsType<ConflictObjectResult>(
                await eligibilityController.UpdateVendorEligibility(vendor.Id, eligibilityRequest));
            Assert.NotNull(blockedApproval.Value);

            var verificationToken = registrationEmail.Body!.Split("portal: ")[1].Split('.')[0];
            var verified = Assert.IsType<OkObjectResult>(await controller.VerifySupplierRegistrationEmail(
                new VerifyVendorRegistrationEmailRequest(verificationToken), CancellationToken.None));
            using var verifiedResponse = JsonDocument.Parse(JsonSerializer.Serialize(verified.Value));
            Assert.Equal("Verified", verifiedResponse.RootElement.GetProperty("status").GetString());
            var verificationSetting = await ctx.CompanySettings.SingleAsync(x =>
                x.Key.StartsWith("procurement.vendor-registration.email-verification:"));
            using (var verificationDocument = JsonDocument.Parse(verificationSetting.Value))
                Assert.Equal("Verified", verificationDocument.RootElement.GetProperty("status").GetString());
            var approved = Assert.IsType<OkObjectResult>(
                await eligibilityController.UpdateVendorEligibility(vendor.Id, eligibilityRequest));
            Assert.NotNull(approved.Value);
            // Email verification proves control of the contact address; it does not itself
            // confer eligibility. The separate authenticated staff action above performs
            // approval only after the required current statutory documents are supplied.
            Assert.True(vendor.IsApproved);
            Assert.False(vendor.IsBlacklisted);
            Assert.Null(vendor.BankDetailsJson);
            Assert.Equal(eligibilityRequest.TaxClearanceValidTo!.Value.Date, vendor.TaxClearanceValidTo);
            Assert.Equal(eligibilityRequest.RegistrationValidTo!.Value.Date, vendor.RegistrationValidTo);
            Assert.StartsWith("SELF-", vendor.Code);
            Assert.Null(vendor.CreatedBy);
            Assert.Single(await ctx.AuditLogs.Where(x =>
                x.Action == "Vendor.SelfRegistrationSubmitted").ToListAsync());

            var duplicate = Assert.IsType<ConflictObjectResult>(await controller.RegisterSupplier(
                new VendorSelfRegistrationRequest(companyId, "Duplicate Supplier",
                    "REGISTRATION@example.test"), CancellationToken.None));
            Assert.NotNull(duplicate.Value);
            Assert.Equal(1, await ctx.Vendors.CountAsync(x => x.CompanyId == companyId));

            await using var concurrentContext1 = db.NewContext(companyId);
            await using var concurrentContext2 = db.NewContext(companyId);
            var concurrentController1 = new VendorPortalController(concurrentContext1,
                new TenderService(concurrentContext1, new ApprovalChainService(concurrentContext1)),
                new RecordingEmailDeliveryService());
            var concurrentController2 = new VendorPortalController(concurrentContext2,
                new TenderService(concurrentContext2, new ApprovalChainService(concurrentContext2)),
                new RecordingEmailDeliveryService());
            concurrentController1.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
            concurrentController2.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
            var concurrentResults = await Task.WhenAll(
                concurrentController1.RegisterSupplier(new VendorSelfRegistrationRequest(companyId,
                    "Concurrent Supplier A", "race@example.test"), CancellationToken.None),
                concurrentController2.RegisterSupplier(new VendorSelfRegistrationRequest(companyId,
                    "Concurrent Supplier B", "RACE@example.test"), CancellationToken.None));
            Assert.Single(concurrentResults.OfType<AcceptedResult>());
            Assert.Single(concurrentResults.OfType<ConflictObjectResult>());
            Assert.Equal(2, await ctx.Vendors.CountAsync(x => x.CompanyId == companyId));
        }

        [PostgresFact]
        public async Task Vendor_portal_invitation_is_tender_scoped_expires_and_allows_only_one_immutable_bid()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var tenantId = Guid.NewGuid();
            var actorId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var pendingVendorId = Guid.NewGuid();
            var tenderId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, actorId, tenantId))
            {
                seed.CustomerOrganisations.Add(new CustomerOrganisation
                {
                    Id = tenantId, Name = "Vendor Portal Tenant", IsActive = true
                });
                seed.Companies.Add(new Company
                {
                    Id = companyId, TenantId = tenantId, Name = "Vendor Portal MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Vendors.Add(new Vendor
                {
                    Id = vendorId, CompanyId = companyId, Code = "VP-001", Name = "Portal Supplier",
                    Email = "portal-supplier@example.test", IsApproved = true,
                    TaxClearanceValidTo = DateTime.UtcNow.AddDays(30),
                    RegistrationValidTo = DateTime.UtcNow.AddDays(30)
                });
                seed.Vendors.Add(new Vendor
                {
                    Id = pendingVendorId, CompanyId = companyId, Code = "VP-PENDING", Name = "Pending Portal Supplier",
                    Email = "pending-supplier@example.test", IsApproved = false,
                    TaxClearanceValidTo = DateTime.UtcNow.AddDays(30),
                    RegistrationValidTo = DateTime.UtcNow.AddDays(30)
                });
                seed.TenderNotices.Add(new TenderNotice
                {
                    Id = tenderId, CompanyId = companyId, TenderNo = "VP-TENDER-001",
                    Title = "Supply of office equipment", Specifications = "Published tender specifications",
                    SubmissionDeadline = DateTime.UtcNow.AddDays(2), Status = TenderStatus.Open
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, actorId, tenantId);
            var service = new TenderService(ctx, new ApprovalChainService(ctx));
            var evidenceService = new EvidenceService(ctx, new AuditService(ctx));
            var emailSender = new RecordingVendorPortalEmailDeliveryService();
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["VendorPortal:BaseUrl"] = "https://portal.example.test" }).Build();
            var controller = new VendorPortalController(ctx, service, emailSender, configuration, evidenceService);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("company_id", companyId.ToString()),
                        new Claim("sub", actorId.ToString())
                    }, "integration-test"))
                }
            };

            var pendingInvitation = await controller.CreateInvitation(
                new CreateVendorPortalInvitationRequest(tenderId, pendingVendorId, 48), CancellationToken.None);
            Assert.IsType<ConflictObjectResult>(pendingInvitation);

            var issued = Assert.IsType<OkObjectResult>(await controller.CreateInvitation(
                new CreateVendorPortalInvitationRequest(tenderId, vendorId, 48), CancellationToken.None));
            using var issuedJson = JsonDocument.Parse(JsonSerializer.Serialize(issued.Value));
            var token = issuedJson.RootElement.GetProperty("accessToken").GetString();
            Assert.False(string.IsNullOrWhiteSpace(token));
            var storedInvitation = await ctx.CompanySettings.SingleAsync(x =>
                x.CompanyId == companyId && x.Key.StartsWith("procurement.vendor-portal.invitation:"));
            Assert.DoesNotContain(token!, storedInvitation.Value, StringComparison.Ordinal);
            using (var invitationJson = JsonDocument.Parse(storedInvitation.Value))
            {
                Assert.Equal("AcceptedBySmtpRelay", invitationJson.RootElement.GetProperty("emailDispatchStatus").GetString());
                Assert.True(invitationJson.RootElement.GetProperty("emailDispatchAttemptedAtUtc").ValueKind != JsonValueKind.Null);
                Assert.True(invitationJson.RootElement.GetProperty("emailRelayAcceptedAtUtc").ValueKind != JsonValueKind.Null);
            }
            Assert.True(emailSender.WasCalled);
            Assert.Equal("portal-supplier@example.test", emailSender.LastRecipient);
            var dispatchAudit = await ctx.AuditLogs.SingleAsync(x =>
                x.Action == "Procurement.VendorPortalInvitationEmailDispatchRecorded");
            using (var dispatchJson = JsonDocument.Parse(dispatchAudit.AfterValueJson!))
            {
                Assert.Equal("SMTP", dispatchJson.RootElement.GetProperty("provider").GetString());
                Assert.Equal("AcceptedBySmtpRelay", dispatchJson.RootElement.GetProperty("status").GetString());
                Assert.False(dispatchJson.RootElement.GetProperty("finalRecipientDeliveryConfirmed").GetBoolean());
            }
            Assert.Single(await ctx.AuditLogs.Where(x =>
                x.Action == "Procurement.VendorPortalInvitationEmailDispatchRecorded").ToListAsync());
            var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token!)));
            Assert.EndsWith(tokenHash, storedInvitation.Key, StringComparison.Ordinal);
            Assert.IsType<BadRequestObjectResult>(await controller.CreateInvitation(
                new CreateVendorPortalInvitationRequest(tenderId, vendorId, 0), CancellationToken.None));

            controller.ControllerContext.HttpContext.Request.Headers["X-Vendor-Portal-Token"] = token + "tampered";
            Assert.IsType<UnauthorizedObjectResult>(await controller.GetTender(CancellationToken.None));
            controller.ControllerContext.HttpContext.Request.Headers["X-Vendor-Portal-Token"] = token;
            var tenderView = Assert.IsType<OkObjectResult>(await controller.GetTender(CancellationToken.None));
            using var tenderJson = JsonDocument.Parse(JsonSerializer.Serialize(tenderView.Value));
            Assert.Equal("VP-TENDER-001", tenderJson.RootElement.GetProperty("tenderNo").GetString());
            Assert.False(tenderJson.RootElement.GetProperty("bidAlreadySubmitted").GetBoolean());

            var documentBytes = Encoding.UTF8.GetBytes("%PDF-1.7\nSigned supplier bid document\n%%EOF");
            var uploadFile = new FormFile(new MemoryStream(documentBytes), 0, documentBytes.Length,
                "file", "supplier-bid.pdf")
            {
                Headers = new HeaderDictionary(),
                ContentType = "application/pdf"
            };
            var forgedFile = new FormFile(new MemoryStream(Encoding.UTF8.GetBytes("not a pdf")), 0,
                Encoding.UTF8.GetByteCount("not a pdf"), "file", "forged.pdf")
            {
                Headers = new HeaderDictionary(),
                ContentType = "application/pdf"
            };
            Assert.IsType<BadRequestObjectResult>(await controller.UploadBidDocument(forgedFile, CancellationToken.None));
            Assert.Empty(await ctx.AuditEvidenceReferences.Where(x =>
                x.Description == $"VENDOR-PORTAL-BID:{vendorId:N}").ToListAsync());

            var uploadResult = Assert.IsType<OkObjectResult>(await controller.UploadBidDocument(uploadFile, CancellationToken.None));
            using var uploadJson = JsonDocument.Parse(JsonSerializer.Serialize(uploadResult.Value));
            var evidenceId = uploadJson.RootElement.GetProperty("evidenceReference").GetString()!;
            var calculatedDigest = uploadJson.RootElement.GetProperty("sha256").GetString()!;
            Assert.Equal(Convert.ToHexString(SHA256.HashData(documentBytes)).ToLowerInvariant(), calculatedDigest);
            var storedUpload = await ctx.AuditEvidenceReferences.SingleAsync(x => x.Id == Guid.Parse(evidenceId));
            Assert.Equal(documentBytes, storedUpload.Content);
            Assert.Null(storedUpload.UploadedBy);
            Assert.Equal($"VENDOR-PORTAL-BID:{vendorId:N}", storedUpload.Description);

            var request = new VendorPortalBidSubmissionRequest(1250m, evidenceId, calculatedDigest);
            var submitted = Assert.IsType<OkObjectResult>(await controller.SubmitBid(request, CancellationToken.None));
            using var submittedJson = JsonDocument.Parse(JsonSerializer.Serialize(submitted.Value));
            var bidId = submittedJson.RootElement.GetProperty("bidId").GetGuid();
            var bid = await ctx.TenderBids.SingleAsync(x => x.Id == bidId && x.CompanyId == companyId);
            Assert.Equal(1250m, bid.PriceAmount);
            Assert.Contains(evidenceId, bid.Notes);
            Assert.Contains(calculatedDigest, bid.Notes);

            var replay = Assert.IsType<OkObjectResult>(await controller.SubmitBid(request, CancellationToken.None));
            using var replayJson = JsonDocument.Parse(JsonSerializer.Serialize(replay.Value));
            Assert.True(replayJson.RootElement.GetProperty("replayed").GetBoolean());
            var tampered = await controller.SubmitBid(request with { SubmissionDocumentSha256 = new string('b', 64) }, CancellationToken.None);
            Assert.IsType<ConflictObjectResult>(tampered);
            var changed = await controller.SubmitBid(request with { PriceAmount = 1300m }, CancellationToken.None);
            Assert.IsType<ConflictObjectResult>(changed);

            var replacement = Assert.IsType<OkObjectResult>(await controller.CreateInvitation(
                new CreateVendorPortalInvitationRequest(tenderId, vendorId, 48), CancellationToken.None));
            using var replacementJson = JsonDocument.Parse(JsonSerializer.Serialize(replacement.Value));
            var replacementToken = replacementJson.RootElement.GetProperty("accessToken").GetString();
            controller.ControllerContext.HttpContext.Request.Headers["X-Vendor-Portal-Token"] = token;
            Assert.IsType<UnauthorizedObjectResult>(await controller.GetTender(CancellationToken.None));
            controller.ControllerContext.HttpContext.Request.Headers["X-Vendor-Portal-Token"] = replacementToken;
            Assert.IsType<OkObjectResult>(await controller.GetTender(CancellationToken.None));
        }

        [PostgresFact]
        public async Task Tender_service_rejects_late_bids_from_evaluation()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId,
                    Name = "Tendering MDA",
                    BaseCurrency = "USD",
                    FunctionalCurrency = "USD"
                });
                seed.Vendors.Add(new Vendor { Id = vendorId, CompanyId = companyId, Code = "V-002", Name = "Late Supplier", IsApproved = true, TaxClearanceValidTo = DateTime.UtcNow.AddDays(30), RegistrationValidTo = DateTime.UtcNow.AddDays(30) });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var tenderService = new TenderService(ctx, new ApprovalChainService(ctx));
            var tender = await tenderService.CreateTenderAsync(companyId, "Office supplies",
                "Stationery and office consumables", DateTime.UtcNow.AddMinutes(-1));
            var bid = await tenderService.SubmitBidAsync(companyId, tender.Id, vendorId, 500m);

            Assert.True(bid.IsLateRejected);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tenderService.ScoreBidAsync(companyId, bid.Id, 80m, 90m, 70m, 0.4m, 0.4m, 0.2m));
            var bidSubmissionAudit = await ctx.AuditLogs.Where(x => x.CompanyId == companyId &&
                x.EntityId == bid.Id && x.Action == "Tender.BidSubmitted").SingleAsync();
            Assert.Contains("true", bidSubmissionAudit.AfterValueJson!, StringComparison.OrdinalIgnoreCase);
        }

        [PostgresFact]
        public async Task Expenditure_report_separates_encumbrances_from_realised_commitments_and_resolves_hierarchy()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var voteId = Guid.NewGuid();
            var programId = Guid.NewGuid();
            var purchaseOrderId = Guid.NewGuid();
            var expenseAccountId = Guid.NewGuid();
            var incomeAccountId = Guid.NewGuid();
            var cashAccountId = Guid.NewGuid();
            var periodId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Expenditure Report MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Vendors.Add(new Vendor
                {
                    Id = vendorId, CompanyId = companyId, Code = "V-REPORT", Name = "Report Supplier"
                });
                seed.FundCentres.AddRange(
                    new FundCentre
                    {
                        Id = voteId, CompanyId = companyId, Code = "VOTE-R", Name = "Education Vote",
                        Level = FundCentreLevel.Vote, FinancialYear = 2026, AppropriationAmount = 500m
                    },
                    new FundCentre
                    {
                        Id = programId, CompanyId = companyId, Code = "PROG-R", Name = "School Programme",
                        Level = FundCentreLevel.Program, ParentId = voteId, FinancialYear = 2026,
                        AppropriationAmount = 100m
                    });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = purchaseOrderId, CompanyId = companyId, VendorId = vendorId,
                    PoNo = "PO-REPORT", IssueDate = new DateTime(2026, 2, 1),
                    Status = PurchaseOrderStatus.Approved, Total = 60m, Currency = "USD", FundCentreId = programId
                });
                seed.GlAccounts.AddRange(
                    new GlAccount
                    {
                        Id = expenseAccountId, CompanyId = companyId, Code = "5000",
                        Name = "School Supplies", Type = GlAccountType.Expense, Currency = "USD"
                    },
                    new GlAccount
                    {
                        Id = incomeAccountId, CompanyId = companyId, Code = "4000",
                        Name = "Programme Income", Type = GlAccountType.Income, Currency = "USD"
                    },
                    new GlAccount
                    {
                        Id = cashAccountId, CompanyId = companyId, Code = "1000",
                        Name = "Cash", Type = GlAccountType.Asset, Currency = "USD"
                    });
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 3,
                    StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 4, 1),
                    Status = PeriodStatus.Open
                });
                var actualJournal = new JournalEntry
                {
                    CompanyId = companyId, EntryNo = "JE-REPORT-ACTUAL",
                    Description = "Posted school supplies expense", EntryDate = new DateTime(2026, 3, 15),
                    PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
                };
                seed.JournalEntries.Add(actualJournal);
                seed.JournalLines.AddRange(
                    new JournalLine
                    {
                        JournalEntryId = actualJournal.Id, GlAccountId = expenseAccountId,
                        Debit = 15m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                        BaseDebit = 15m, BaseCredit = 0m, FundCentreId = programId
                    },
                    // A tagged income line must not reduce the Vote/Programme expenditure actual.
                    new JournalLine
                    {
                        JournalEntryId = actualJournal.Id, GlAccountId = incomeAccountId,
                        Debit = 0m, Credit = 25m, Currency = "USD", ExchangeRate = 1m,
                        BaseDebit = 0m, BaseCredit = 25m, FundCentreId = programId
                    },
                    new JournalLine
                    {
                        JournalEntryId = actualJournal.Id, GlAccountId = cashAccountId,
                        Debit = 10m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                        BaseDebit = 10m, BaseCredit = 0m
                    });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var commitment = await service.CommitAsync(companyId, programId, purchaseOrderId,
                60m, false, null, Guid.NewGuid());
            await service.RealiseCommitmentAsync(companyId, commitment.Id, 20m);

            var report = await service.GetExpenditureReportAsync(companyId, 2026);
            var vote = Assert.Single(report, x => x.FundCentreId == voteId);
            var program = Assert.Single(report, x => x.FundCentreId == programId);

            Assert.Equal(FundCentreLevel.Vote, vote.Level);
            Assert.Null(vote.ParentCode);
            Assert.Equal("VOTE-R", program.ParentCode);
            Assert.Equal("Education Vote", program.ParentName);
            Assert.Equal(100m, program.TotalBudget);
            Assert.Equal(60m, program.CommittedToDate);
            Assert.Equal(20m, program.RealisedAgainstCommitments);
            Assert.Equal(40m, program.OutstandingCommitments);
            Assert.Equal(15m, program.PostedActuals);
            Assert.Equal(45m, program.AvailableBudget);
            Assert.Equal(85m, program.ActualVariance);
            Assert.Equal(85m, program.ActualVariancePercent);
            var utilisation = await service.GetBudgetUtilizationAsync(companyId, programId);
            Assert.Equal(15m, utilisation.Actuals);
            Assert.Equal(45m, utilisation.Available);
        }

        [PostgresFact]
        public async Task Ipsas24_budget_versions_are_isolated_by_company()
        {
            await using var db = await TestDb.CreateAsync();
            var companyA = Guid.NewGuid();
            var companyB = Guid.NewGuid();
            await using (var seed = db.NewContext(companyA))
            {
                seed.Companies.AddRange(
                    new Company { Id = companyA, Name = "MDA A", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                    new Company { Id = companyB, Name = "MDA B", BaseCurrency = "USD", FunctionalCurrency = "USD" });
                seed.PublicSectorBudgetVersions.AddRange(
                    new PublicSectorBudgetVersion
                    {
                        CompanyId = companyA, FinancialYear = 2026, VersionNumber = 1,
                        Kind = PublicSectorBudgetVersionKind.Original, Status = PublicSectorBudgetVersionStatus.Approved,
                        Currency = "USD", AccountingBasis = AccountingBasis.Accrual,
                        ClassificationBasis = "A", EntityScope = "MDA A",
                        PeriodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                        PeriodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                        AuthorityReference = "A-APPROPRIATION"
                    },
                    new PublicSectorBudgetVersion
                    {
                        CompanyId = companyB, FinancialYear = 2026, VersionNumber = 1,
                        Kind = PublicSectorBudgetVersionKind.Original, Status = PublicSectorBudgetVersionStatus.Approved,
                        Currency = "USD", AccountingBasis = AccountingBasis.Accrual,
                        ClassificationBasis = "B", EntityScope = "MDA B",
                        PeriodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                        PeriodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                        AuthorityReference = "B-APPROPRIATION"
                    });
                await seed.SaveChangesAsync();
            }

            await using var companyAContext = db.NewContext(companyA);
            var visible = await companyAContext.PublicSectorBudgetVersions.ToListAsync();
            var onlyVersion = Assert.Single(visible);
            Assert.Equal(companyA, onlyVersion.CompanyId);
            Assert.Equal("A-APPROPRIATION", onlyVersion.AuthorityReference);
        }

        [PostgresFact]
        public async Task Ipsas24_comparison_preserves_original_final_and_comparable_actuals_including_added_lines()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var expenseId = Guid.NewGuid();
            var incomeId = Guid.NewGuid();
            var addedExpenseId = Guid.NewGuid();
            var removedExpenseId = Guid.NewGuid();
            var periodId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "IPSAS 24 MDA", BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-IPSAS",
                    Name = "IPSAS Vote", Level = FundCentreLevel.Vote, FinancialYear = 2026,
                    AppropriationAmount = 1000m
                });
                seed.GlAccounts.AddRange(
                    new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5100", Name = "Operating Expense", SubType = "EC-01", Type = GlAccountType.Expense, Currency = "USD" },
                    new GlAccount { Id = incomeId, CompanyId = companyId, Code = "4100", Name = "Service Revenue", SubType = "REV-01", Type = GlAccountType.Income, Currency = "USD" },
                    new GlAccount { Id = addedExpenseId, CompanyId = companyId, Code = "5200", Name = "New Programme Expense", SubType = "EC-02", Type = GlAccountType.Expense, Currency = "USD" },
                    new GlAccount { Id = removedExpenseId, CompanyId = companyId, Code = "5300", Name = "Removed Programme Expense", SubType = "EC-03", Type = GlAccountType.Expense, Currency = "USD" });
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 1,
                    StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 2, 1),
                    Status = PeriodStatus.Open
                });
                var journal = new JournalEntry
                {
                    CompanyId = companyId, EntryNo = "JE-IPSAS24", Description = "Budget comparison actuals",
                    EntryDate = new DateTime(2026, 6, 30), PeriodId = periodId,
                    Source = JournalSource.Manual, Status = JournalStatus.Posted
                };
                seed.JournalEntries.Add(journal);
                seed.JournalLines.AddRange(
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = expenseId, Debit = 60m, Credit = 0m, BaseDebit = 60m, BaseCredit = 0m, FundCentreId = fundCentreId },
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = incomeId, Debit = 0m, Credit = 20m, BaseDebit = 0m, BaseCredit = 20m, FundCentreId = fundCentreId },
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = addedExpenseId, Debit = 10m, Credit = 0m, BaseDebit = 10m, BaseCredit = 0m, FundCentreId = fundCentreId });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateBudgetVersionAsync(companyId, 2026,
                PublicSectorBudgetVersionKind.Original, "USD", AccountingBasis.Accrual,
                "ZFRM Appendix 5", "IPSAS 24 MDA", periodStart, periodEnd, "Appropriation Act 2026", null,
                new[] { new PublicSectorService.BudgetVersionLineInput(fundCentreId, expenseId, null,
                    "Operating Expense", "EC-01", 100m) }, Guid.NewGuid()));

            var original = await service.CreateBudgetVersionAsync(companyId, 2026,
                PublicSectorBudgetVersionKind.Original, "USD", AccountingBasis.Accrual,
                "ZFRM Appendix 5", "IPSAS 24 MDA",
                periodStart, periodEnd, "Appropriation Act 2026", null,
                new[]
                {
                    new PublicSectorService.BudgetVersionLineInput(fundCentreId, expenseId, null, "Operating Expense", "EC-01", 100m, null, "Use of Goods and services"),
                    new PublicSectorService.BudgetVersionLineInput(fundCentreId, incomeId, null, "Service Revenue", "REV-01", 50m, null, "Sales of goods and services"),
                    new PublicSectorService.BudgetVersionLineInput(fundCentreId, removedExpenseId, null, "Removed Programme Expense", "EC-03", 20m, null, "Compensation of Employees")
                }, Guid.NewGuid());
            original.Status = PublicSectorBudgetVersionStatus.Approved;
            original.ApprovedBy = Guid.NewGuid();
            original.ApprovedAt = DateTime.UtcNow;
            await ctx.SaveChangesAsync();

            var revised = await service.CreateBudgetVersionAsync(companyId, 2026,
                PublicSectorBudgetVersionKind.Revised, "USD", AccountingBasis.Accrual,
                "ZFRM Appendix 5", "IPSAS 24 MDA",
                periodStart, periodEnd, "Supplementary Appropriation 2026",
                "Supplementary funding and reprioritisation approved.",
                new[]
                {
                    new PublicSectorService.BudgetVersionLineInput(fundCentreId, expenseId, null, "Operating Expense", "EC-01", 120m, "Note 12", "Use of Goods and services"),
                    new PublicSectorService.BudgetVersionLineInput(fundCentreId, incomeId, null, "Service Revenue", "REV-01", 70m, "Note 13", "Sales of goods and services"),
                    new PublicSectorService.BudgetVersionLineInput(fundCentreId, addedExpenseId, null, "New Programme Expense", "EC-02", 30m, "Note 14", "Grants")
                }, Guid.NewGuid(), default, PublicSectorBudgetAmendmentNature.Mixed);
            revised.Status = PublicSectorBudgetVersionStatus.Approved;
            revised.ApprovedBy = Guid.NewGuid();
            revised.ApprovedAt = DateTime.UtcNow;
            await ctx.SaveChangesAsync();

            var preparerId = Guid.NewGuid();
            var approverId = Guid.NewGuid();
            var reconciliation = await service.CreateBudgetReconciliationAsync(companyId, 2026,
                PublicSectorBudgetReconciliationType.Basis, "Manual cash-flow adjustment without a calculated source fingerprint",
                "Operating", 5m, -2m, 0m, "Reconciliation workpaper WP-IPSAS24-01",
                preparerId, default, 10m, -15m, budgetVersionId: revised.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.MarkBudgetReconciliationPendingAsync(companyId, reconciliation.Id, Guid.NewGuid()));

            var report = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.Equal(original.Id, report.OriginalBudgetVersionId);
            Assert.Equal(revised.Id, report.FinalBudgetVersionId);
            Assert.True(report.FinalBudgetAvailable);
            Assert.True(report.ComparableActualsAvailable, report.ComparabilityMessage);
            Assert.True(report.OriginalToFinalExplanationsComplete);
            Assert.Equal(4, report.Lines.Count);
            Assert.Equal("Vote", report.Lines[0].FundCentreLevel);
            Assert.Equal(string.Empty, report.Lines[0].CostCentreCode);
            var expense = Assert.Single(report.Lines, x => x.AccountCode == "5100");
            Assert.Equal(100m, expense.OriginalBudget);
            Assert.Equal(120m, expense.FinalBudget);
            Assert.Equal(60m, expense.ActualOnComparableBasis);
            Assert.Equal(60m, expense.Variance);
            Assert.Equal("Note 12", expense.NoteReference);
            Assert.Equal("Use of Goods and services", expense.TreasuryClassificationCode);
            Assert.Equal("Expense", expense.AccountType);
            var income = Assert.Single(report.Lines, x => x.AccountCode == "4100");
            Assert.Equal(20m, income.ActualOnComparableBasis);
            var added = Assert.Single(report.Lines, x => x.AccountCode == "5200");
            Assert.Equal(0m, added.OriginalBudget);
            Assert.Equal(30m, added.FinalBudget);
            Assert.Equal(10m, added.ActualOnComparableBasis);
            var removed = Assert.Single(report.Lines, x => x.AccountCode == "5300");
            Assert.Equal(20m, removed.OriginalBudget);
            Assert.Equal(0m, removed.FinalBudget);
            Assert.Equal(0m, removed.ActualOnComparableBasis);
            Assert.Equal(0m, removed.Variance);
            // The manually entered cash-flow row is not approved or included in the
            // statement because it lacks a system-calculated source fingerprint.
            Assert.Empty(report.Reconciliations);

            Assert.False(report.VarianceExplanationsComplete);
            var varianceExplanation = await service.CreateBudgetVarianceExplanationAsync(
                companyId, revised.Id, expense.BudgetVersionLineId,
                "Actual expenditure was below the final appropriation because two planned service contracts commenced in the next quarter.",
                "WP-IPSAS24-VARIANCE-5100", preparerId, default, "Comment 12");
            await service.SubmitBudgetVarianceExplanationAsync(companyId, varianceExplanation.Id, preparerId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReviewBudgetVarianceExplanationAsync(companyId, varianceExplanation.Id,
                    preparerId, true, null));
            var approvedVariance = await service.ReviewBudgetVarianceExplanationAsync(
                companyId, varianceExplanation.Id, approverId, true,
                "Explanation and supporting workpaper reviewed.");
            Assert.Equal("Approved", approvedVariance.Status);
            Assert.Equal("Comment 12", approvedVariance.CommentReference);
            foreach (var remainingVariance in report.Lines.Where(x =>
                x.Variance.HasValue && x.Variance.Value != 0m &&
                x.BudgetVersionLineId != expense.BudgetVersionLineId))
            {
                var additionalExplanation = await service.CreateBudgetVarianceExplanationAsync(
                    companyId, revised.Id, remainingVariance.BudgetVersionLineId,
                    $"Actual activity differed from the final approved budget for {remainingVariance.AccountName}; the difference is supported by the period variance workpaper.",
                    $"WP-IPSAS24-VARIANCE-{remainingVariance.AccountCode}", preparerId);
                await service.SubmitBudgetVarianceExplanationAsync(companyId, additionalExplanation.Id, preparerId);
                await service.ReviewBudgetVarianceExplanationAsync(companyId, additionalExplanation.Id,
                    approverId, true, "Explanation and supporting workpaper reviewed.");
            }
            var explainedReport = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.True(explainedReport.VarianceExplanationsComplete);
            Assert.Contains(explainedReport.VarianceExplanations, x => x.Id == varianceExplanation.Id);

            // A later posted journal entry changes the actual variance. The earlier approved
            // explanation remains immutable but no longer satisfies the current variance.
            var laterJournal = new JournalEntry
            {
                CompanyId = companyId, EntryNo = "JE-IPSAS24-LATE-ACTUAL",
                Description = "Subsequent posted actual", EntryDate = new DateTime(2026, 7, 1),
                PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            ctx.JournalEntries.Add(laterJournal);
            ctx.JournalLines.Add(new JournalLine
            {
                JournalEntryId = laterJournal.Id, GlAccountId = expenseId, FundCentreId = fundCentreId,
                Debit = 10m, Credit = 0m, BaseDebit = 10m, BaseCredit = 0m
            });
            await ctx.SaveChangesAsync();
            var changedVarianceReport = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.Equal(50m, changedVarianceReport.Lines.Single(x => x.AccountCode == "5100").Variance);
            Assert.False(changedVarianceReport.VarianceExplanationsComplete);
        }


        [PostgresFact]
        public async Task Ipsas24_original_budget_is_final_budget_when_no_revision_is_approved()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var accountId = Guid.NewGuid();
            var versionId = Guid.NewGuid();
            var lineId = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "No Revision MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-NR",
                    Name = "No Revision Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 100m
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = accountId, CompanyId = companyId, Code = "5100",
                    Name = "Operating Expense", SubType = "EC-01",
                    Type = GlAccountType.Expense, Currency = "USD", IsActive = true
                });
                seed.PublicSectorBudgetVersions.Add(new PublicSectorBudgetVersion
                {
                    Id = versionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Accrual, ClassificationBasis = "EC-01",
                    EntityScope = "No Revision MDA",
                    PeriodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    PeriodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    AuthorityReference = "Appropriation Act 2026",
                    ApprovedBy = Guid.NewGuid(), ApprovedAt = DateTime.UtcNow
                });
                seed.PublicSectorBudgetVersionLines.Add(new PublicSectorBudgetVersionLine
                {
                    Id = lineId, CompanyId = companyId, BudgetVersionId = versionId,
                    FundCentreId = fundCentreId, GlAccountId = accountId, LineNumber = 1,
                    Description = "Operating expense", ClassificationCode = "EC-01", Amount = 100m
                });
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 1,
                    StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 2, 1),
                    Status = PeriodStatus.Open
                });
                var journal = new JournalEntry
                {
                    CompanyId = companyId, EntryNo = "JE-NO-REVISION",
                    Description = "Actual expenditure", EntryDate = new DateTime(2026, 6, 30),
                    PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
                };
                seed.JournalEntries.Add(journal);
                seed.JournalLines.Add(new JournalLine
                {
                    JournalEntryId = journal.Id, GlAccountId = accountId,
                    FundCentreId = fundCentreId, Debit = 40m, Credit = 0m,
                    BaseDebit = 40m, BaseCredit = 0m
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var report = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.True(report.FinalBudgetAvailable);
            Assert.Equal(versionId, report.FinalBudgetVersionId);
            var line = Assert.Single(report.Lines);
            Assert.Equal(100m, line.OriginalBudget);
            Assert.Equal(100m, line.FinalBudget);
            Assert.Equal(40m, line.ActualOnComparableBasis);
            Assert.Equal(60m, line.Variance);

            // Posted journal lines are immutable. Add a separate posted transaction with
            // an intentionally missing Fund Centre to verify that the comparison detects it.
            await using (var untaggedContext = db.NewContext(companyId, Guid.NewGuid()))
            {
                var untaggedJournal = new JournalEntry
                {
                    CompanyId = companyId, EntryNo = "JE-NO-REVISION-UNTAGGED",
                    Description = "Untagged budget-scope actual", EntryDate = new DateTime(2026, 7, 1),
                    PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
                };
                untaggedContext.JournalEntries.Add(untaggedJournal);
                untaggedContext.JournalLines.Add(new JournalLine
                {
                    JournalEntryId = untaggedJournal.Id, GlAccountId = accountId,
                    FundCentreId = null, Debit = 5m, Credit = 0m,
                    BaseDebit = 5m, BaseCredit = 0m
                });
                await untaggedContext.SaveChangesAsync();
            }
            var blocked = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.False(blocked.ComparableActualsAvailable);
            Assert.Contains("missing or unmatched Fund Centre/cost-centre dimensions", blocked.ComparabilityMessage,
                StringComparison.OrdinalIgnoreCase);
        }

        [PostgresFact]
        public async Task Ipsas24_cash_basis_budget_does_not_mislabel_accrual_gl_as_comparable_actuals()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var expenseId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company { Id = companyId, Name = "Cash Basis MDA", BaseCurrency = "USD", FunctionalCurrency = "USD" });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-CASH",
                    Name = "Cash Vote", Level = FundCentreLevel.Vote, FinancialYear = 2026
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = expenseId, CompanyId = companyId, Code = "5300", Name = "Cash Expense", SubType = "EC-CASH",
                    Type = GlAccountType.Expense, Currency = "USD"
                });
                await seed.SaveChangesAsync();
            }
            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var version = await service.CreateBudgetVersionAsync(companyId, 2026,
                PublicSectorBudgetVersionKind.Original, "USD", AccountingBasis.Cash,
                "Cash economic classification", "Whole MDA",
                new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                "Appropriation Act 2026", null,
                new[] { new PublicSectorService.BudgetVersionLineInput(fundCentreId, expenseId, null, "Cash Expense", "EC-CASH", 100m) },
                Guid.NewGuid());
            version.Status = PublicSectorBudgetVersionStatus.Approved;
            version.ApprovedBy = Guid.NewGuid();
            version.ApprovedAt = DateTime.UtcNow;
            await ctx.SaveChangesAsync();

            var report = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.False(report.ComparableActualsAvailable);
            Assert.All(report.Lines, line => Assert.Null(line.ActualOnComparableBasis));
            Assert.Contains("zero-activity attestation", report.ComparabilityMessage, StringComparison.OrdinalIgnoreCase);
        }

        [PostgresFact]
        public async Task Dimensional_budget_variance_uses_only_approved_account_and_cost_centre_allocations()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var expenseAccountId = Guid.NewGuid();
            var secondExpenseAccountId = Guid.NewGuid();
            var actualOnlyExpenseAccountId = Guid.NewGuid();
            var costCentreId = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var actorId = Guid.NewGuid();
            var submitterId = Guid.NewGuid();
            var approverId = Guid.NewGuid();
            var pendingAllocationId = Guid.NewGuid();
            var workflowId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Dimensional Budget MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", FiscalYearStartMonth = 1
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-DIM",
                    Name = "Dimensional Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                seed.GlAccounts.AddRange(
                    new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "5100", Name = "Travel", SubType = "EC-TRAVEL", Type = GlAccountType.Expense, Currency = "USD" },
                    new GlAccount { Id = secondExpenseAccountId, CompanyId = companyId, Code = "5200", Name = "Training", SubType = "EC-TRAINING", Type = GlAccountType.Expense, Currency = "USD" },
                    new GlAccount { Id = actualOnlyExpenseAccountId, CompanyId = companyId, Code = "5300", Name = "Unbudgeted repairs", SubType = "EC-REPAIRS", Type = GlAccountType.Expense, Currency = "USD" });
                seed.CostCentres.Add(new CostCentre
                {
                    Id = costCentreId, CompanyId = companyId, Code = "CC-OPS", Name = "Operations", IsActive = true
                });
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 3,
                    StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 4, 1),
                    Status = PeriodStatus.Open
                });
                var journal = new JournalEntry
                {
                    CompanyId = companyId, EntryNo = "JE-DIMENSIONAL-BUDGET",
                    Description = "Operations travel expense", EntryDate = new DateTime(2026, 3, 15),
                    PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
                };
                seed.JournalEntries.Add(journal);
                seed.JournalLines.AddRange(
                    new JournalLine
                    {
                        JournalEntryId = journal.Id, GlAccountId = expenseAccountId,
                        Debit = 25m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                        BaseDebit = 25m, BaseCredit = 0m, FundCentreId = fundCentreId, CostCentreId = costCentreId
                    },
                    new JournalLine
                    {
                        JournalEntryId = journal.Id, GlAccountId = expenseAccountId,
                        Debit = 10m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                        BaseDebit = 10m, BaseCredit = 0m, FundCentreId = fundCentreId
                    });
                seed.PublicSectorBudgetAllocations.AddRange(
                    new PublicSectorBudgetAllocation
                    {
                        CompanyId = companyId, FundCentreId = fundCentreId, GlAccountId = expenseAccountId,
                        CostCentreId = costCentreId, FinancialYear = 2026, Amount = 80m,
                        Status = PublicSectorBudgetAllocationStatus.Approved,
                        ApprovedBy = actorId, ApprovedAt = DateTime.UtcNow
                    },
                    new PublicSectorBudgetAllocation
                    {
                        Id = pendingAllocationId, CompanyId = companyId, FundCentreId = fundCentreId,
                        GlAccountId = secondExpenseAccountId, FinancialYear = 2026, Amount = 120m,
                        Status = PublicSectorBudgetAllocationStatus.PendingApproval, ApprovalWorkflowId = workflowId
                    });
                seed.WorkflowRequests.Add(new WorkflowRequest
                {
                    Id = workflowId, CompanyId = companyId, RequestType = "PublicSectorBudgetAllocation",
                    ReferenceId = pendingAllocationId, ReferenceTable = "PublicSectorBudgetAllocation",
                    SubmittedBy = submitterId, Amount = 120m, FundCentreId = fundCentreId,
                    Status = WorkflowStatus.Approved
                });
                seed.WorkflowApprovals.Add(new WorkflowApproval
                {
                    CompanyId = companyId, WorkflowRequestId = workflowId, Tier = 1,
                    ApproverId = approverId, Approved = true
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var report = await service.GetBudgetVarianceReportAsync(companyId, 2026, fundCentreId);
            var line = Assert.Single(report, x => x.CostCentreCode == "CC-OPS");
            var unallocated = Assert.Single(report, x => x.CostCentreCode == null);
            Assert.Equal("5100", line.AccountCode);
            Assert.Equal(80m, line.ApprovedBudget);
            Assert.Equal(25m, line.PostedActuals);
            Assert.Equal(55m, line.Variance);
            Assert.Equal(68.75m, line.VariancePercent);
            Assert.Equal("5100", unallocated.AccountCode);
            Assert.Equal(0m, unallocated.ApprovedBudget);
            Assert.Equal(10m, unallocated.PostedActuals);
            Assert.Equal(-10m, unallocated.Variance);

            var classification = await service.GetClassificationScheduleAsync(companyId, 2026, fundCentreId);
            var classifiedTravel = Assert.Single(classification, x => x.ObjectiveCode == "CC-OPS");
            var unallocatedTravel = Assert.Single(classification, x => x.ObjectiveCode == null);
            Assert.Equal(0m, unallocatedTravel.ApprovedBudget);
            Assert.Equal(10m, unallocatedTravel.PostedActuals);
            Assert.Equal("VOTE-DIM", classifiedTravel.ProgrammeCode);
            Assert.Equal("EC-TRAVEL", classifiedTravel.EconomicClassificationCode);
            Assert.Equal("CC-OPS", classifiedTravel.ObjectiveCode);
            Assert.Equal(80m, classifiedTravel.ApprovedBudget);
            Assert.Equal(25m, classifiedTravel.PostedActuals);
            Assert.Equal(55m, classifiedTravel.Variance);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.FinaliseBudgetAllocationApprovalAsync(companyId, pendingAllocationId, Guid.NewGuid()));
            var finalised = await service.FinaliseBudgetAllocationApprovalAsync(companyId, pendingAllocationId, approverId);
            Assert.Equal(PublicSectorBudgetAllocationStatus.Approved, finalised.Status);
            var unbudgetedJournal = new JournalEntry
            {
                CompanyId = companyId, EntryNo = "JE-UNBUDGETED-REPAIRS",
                Description = "Unbudgeted repairs", EntryDate = new DateTime(2026, 3, 20),
                PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var yearEndTransfer = new JournalEntry
            {
                CompanyId = companyId, EntryNo = "JE-BUDGET-YEAR-END",
                Description = "Year-end transfer", EntryDate = new DateTime(2026, 3, 25),
                PeriodId = periodId, Source = JournalSource.YearEnd, Status = JournalStatus.Posted
            };
            ctx.JournalEntries.AddRange(unbudgetedJournal, yearEndTransfer);
            ctx.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = unbudgetedJournal.Id, GlAccountId = actualOnlyExpenseAccountId,
                    Debit = 40m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 40m,
                    FundCentreId = fundCentreId
                },
                new JournalLine
                {
                    JournalEntryId = yearEndTransfer.Id, GlAccountId = actualOnlyExpenseAccountId,
                    Debit = 500m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 500m,
                    FundCentreId = fundCentreId
                });
            await ctx.SaveChangesAsync();
            var finalReport = await service.GetBudgetVarianceReportAsync(companyId, 2026, fundCentreId);
            Assert.Equal(4, finalReport.Count);
            var approvedTraining = Assert.Single(finalReport, x => x.AccountCode == "5200");
            Assert.Equal(120m, approvedTraining.ApprovedBudget);
            Assert.Equal(0m, approvedTraining.PostedActuals);
            Assert.Equal(120m, approvedTraining.Variance);
            var actualOnly = Assert.Single(finalReport, x => x.AccountCode == "5300");
            Assert.Equal(0m, actualOnly.ApprovedBudget);
            Assert.Equal(40m, actualOnly.PostedActuals);
            Assert.Equal(-40m, actualOnly.Variance);
            var finalClassification = await service.GetClassificationScheduleAsync(companyId, 2026, fundCentreId);
            var unbudgetedClassification = Assert.Single(finalClassification,
                x => x.EconomicClassificationCode == "EC-REPAIRS");
            Assert.Equal(0m, unbudgetedClassification.ApprovedBudget);
            Assert.Equal(40m, unbudgetedClassification.PostedActuals);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBudgetAllocationAsync(companyId, fundCentreId, Guid.NewGuid(),
                    null, 2026, 10m, actorId));
        }

        [PostgresFact]
        public async Task Year_end_lapse_records_unexpended_appropriation_and_prevents_a_second_close()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var voteId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Lapse Reporting MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = voteId, CompanyId = companyId, Code = "VOTE-LAPSE",
                    Name = "Health Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 100m
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var result = await service.CloseYearEndAsync(companyId, voteId, carryForward: false);

            Assert.Equal(100m, result.UnexpendedBalance);
            Assert.Equal(0m, result.CarriedForward);
            Assert.Equal(100m, result.Lapsed);
            Assert.Null(result.NewFundCentreId);

            var closed = await ctx.FundCentres.SingleAsync(x => x.Id == voteId);
            Assert.True(closed.IsClosed);
            Assert.Equal(100m, closed.LapsedAmount);
            Assert.Equal(0m, (await service.GetBudgetUtilizationAsync(companyId, voteId)).Available);
            var closedSchedule = Assert.Single(await service.GetExpenditureReportAsync(companyId, 2026),
                x => x.FundCentreId == voteId);
            Assert.Equal(100m, closedSchedule.LapsedAmount);
            Assert.Equal(0m, closedSchedule.AvailableBudget);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CloseYearEndAsync(companyId, voteId, carryForward: false));
        }

        [PostgresFact]
        public async Task Repeated_commitment_release_is_idempotent_and_audits_the_no_op()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var commitmentId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Commitment release audit test",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-REL",
                    Name = "Release Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 500m
                });
                seed.Commitments.Add(new Commitment
                {
                    Id = commitmentId, CompanyId = companyId, FundCentreId = fundCentreId,
                    Amount = 100m, RealisedAmount = 25m,
                    Status = CommitmentStatus.Active, CommittedDate = new DateTime(2026, 3, 1)
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            await service.ReleaseCommitmentAsync(companyId, commitmentId);
            await service.ReleaseCommitmentAsync(companyId, commitmentId);

            var commitment = await ctx.Commitments.SingleAsync(x => x.Id == commitmentId);
            Assert.Equal(CommitmentStatus.Released, commitment.Status);
            Assert.NotNull(commitment.ReleasedDate);
            Assert.Equal(25m, commitment.RealisedAmount);
            Assert.Equal(1, await ctx.AuditLogs.CountAsync(x =>
                x.EntityId == commitmentId && x.Action == "BudgetCommitment.Released"));
            Assert.Equal(1, await ctx.AuditLogs.CountAsync(x =>
                x.EntityId == commitmentId && x.Action == "BudgetCommitment.ReleaseNoOp"));
        }


        [PostgresFact]
        public async Task Ipsas24_cash_actual_requires_reconciled_posted_source_and_independent_certification()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var accountId = Guid.NewGuid();
            var bankAccountId = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var journalId = Guid.NewGuid();
            var excludedJournalId = Guid.NewGuid();
            var bankTransactionId = Guid.NewGuid();
            var unmappedBankTransactionId = Guid.NewGuid();
            var lateBankTransactionId = Guid.NewGuid();
            var statementBatchId = Guid.NewGuid();
            var statementLineId = Guid.NewGuid();
            var excludedStatementLineId = Guid.NewGuid();
            var bankUploaderId = Guid.NewGuid();
            var bankAuthenticatorId = Guid.NewGuid();
            var bankMatcherId = Guid.NewGuid();
            var bankCompletenessCertifierId = Guid.NewGuid();
            var statementPeriodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var statementPeriodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var statementBytes = Encoding.UTF8.GetBytes("authenticated-test-statement");
            var statementSha256 = Convert.ToHexString(SHA256.HashData(statementBytes)).ToLowerInvariant();
            var budgetVersionId = Guid.NewGuid();
            var budgetLineId = Guid.NewGuid();
            var preparerId = Guid.NewGuid();
            var certifierId = Guid.NewGuid();
            var effectiveDate = new DateTime(2026, 6, 30, 0, 0, 0, DateTimeKind.Utc);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "IPSAS Cash Actual MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-CASH-ACT",
                    Name = "Cash Actual Vote", Level = FundCentreLevel.Vote, FinancialYear = 2026
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = accountId, CompanyId = companyId, Code = "5101", Name = "Operating Cash Expenditure",
                    Type = GlAccountType.Expense, SubType = "EC-CASH-ACT", Currency = "USD",
                    CashFlowCategory = CashFlowCategory.Operating
                });
                seed.BankAccounts.Add(new BankAccount
                {
                    Id = bankAccountId, CompanyId = companyId, Name = "Operating Bank",
                    AccountNo = "TEST-001", BankName = "Test Bank", Currency = "USD", GlAccountId = accountId
                });
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 6,
                    StartDate = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
                    EndDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                    Status = PeriodStatus.Open
                });
                seed.JournalEntries.AddRange(
                    new JournalEntry
                    {
                        Id = journalId, CompanyId = companyId, EntryNo = "JE-CASH-ACT",
                        Description = "Reconciled cash execution", EntryDate = effectiveDate,
                        PeriodId = periodId, Source = JournalSource.Bank, Status = JournalStatus.Posted
                    },
                    new JournalEntry
                    {
                        Id = excludedJournalId, CompanyId = companyId, EntryNo = "JE-CASH-EXCLUDED",
                        Description = "Separately identified bank charge", EntryDate = effectiveDate,
                        PeriodId = periodId, Source = JournalSource.Bank, Status = JournalStatus.Posted
                    });
                seed.BankTransactions.Add(new BankTransaction
                {
                    Id = bankTransactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                    TransactionDate = effectiveDate, Description = "Verified supplier payment",
                    Debit = 75m, Credit = 0m, Reference = "BANK-REF-001",
                    IsReconciled = true, JournalEntryId = journalId,
                    MatchedStatementLineHash = statementLineId
                });
                seed.BankTransactions.Add(new BankTransaction
                {
                    Id = unmappedBankTransactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                    TransactionDate = effectiveDate,
                    Description = "Bank charge excluded from budget actual allocation",
                    Debit = 25m, Credit = 0m, Reference = "BANK-REF-002",
                    IsReconciled = true, JournalEntryId = excludedJournalId,
                    MatchedStatementLineHash = excludedStatementLineId
                });
                seed.JournalLines.Add(new JournalLine
                {
                    JournalEntryId = journalId, GlAccountId = accountId, FundCentreId = fundCentreId,
                    Debit = 75m, Credit = 0m, BaseDebit = 75m, BaseCredit = 0m
                });
                // The bank population is now backed by a retained, independently authenticated
                // statement. Both statement rows are matched to the bank ledger; the separate
                // budget-source reconciliation below excludes the bank charge from budget actuals.
                seed.BankStatementImportBatches.Add(new BankStatementImportBatch
                {
                    Id = statementBatchId, CompanyId = companyId, BankAccountId = bankAccountId,
                    SourceInstitution = "Test Bank", SourceAccountReference = "TEST-001",
                    StatementReference = "TEST-STATEMENT-2026",
                    PeriodStart = statementPeriodStart, PeriodEnd = statementPeriodEnd,
                    OpeningBalance = 1000m, ClosingBalance = 900m,
                    TotalDebits = 100m, TotalCredits = 0m, TransactionCount = 2,
                    OriginalFileName = "statement-2026.csv", MediaType = "text/csv",
                    ParserVersion = BankStatementCsvParser.ParserVersion,
                    Sha256 = statementSha256, ByteLength = statementBytes.Length,
                    OriginalBytes = statementBytes,
                    UploadedBy = bankUploaderId, UploadedAt = DateTime.UtcNow,
                    AuthenticationMethod = BankStatementOriginAuthenticationMethod.IndependentBankConfirmation,
                    AuthenticationEvidenceReference = "BANK-CONFIRM-TEST-2026",
                    AuthenticatedBy = bankAuthenticatorId, AuthenticatedAt = DateTime.UtcNow,
                    Status = BankStatementImportStatus.Certified,
                    CompletenessCertifiedBy = bankCompletenessCertifierId,
                    CompletenessCertifiedAt = DateTime.UtcNow,
                    CreatedBy = bankUploaderId
                });
                seed.BankStatementImportedTransactions.AddRange(
                    new BankStatementImportedTransaction
                    {
                        Id = statementLineId, CompanyId = companyId, ImportBatchId = statementBatchId,
                        BankAccountId = bankAccountId, ExternalTransactionId = "EXT-TXN-001",
                        TransactionDate = effectiveDate, Description = "Verified supplier payment",
                        Reference = "BANK-REF-001", Debit = 75m, Credit = 0m, Currency = "USD",
                        SourceLineNumber = 2, TransactionFingerprint = new string('b', 64),
                        Status = BankStatementImportedTransactionStatus.Matched,
                        MatchedBankTransactionId = bankTransactionId, MatchedBy = bankMatcherId,
                        MatchedAt = DateTime.UtcNow, CreatedBy = bankUploaderId
                    },
                    new BankStatementImportedTransaction
                    {
                        Id = excludedStatementLineId, CompanyId = companyId, ImportBatchId = statementBatchId,
                        BankAccountId = bankAccountId, ExternalTransactionId = "EXT-TXN-002",
                        TransactionDate = effectiveDate, Description = "Separately identified bank charge",
                        Reference = "BANK-REF-002", Debit = 25m, Credit = 0m, Currency = "USD",
                        SourceLineNumber = 3, TransactionFingerprint = new string('c', 64),
                        Status = BankStatementImportedTransactionStatus.Matched,
                        MatchedBankTransactionId = unmappedBankTransactionId, MatchedBy = bankMatcherId,
                        MatchedAt = DateTime.UtcNow, CreatedBy = bankUploaderId
                    });
                var version = new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Cash, ClassificationBasis = "MDA cash classification",
                    EntityScope = "IPSAS Cash Actual MDA",
                    PeriodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    PeriodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    AuthorityReference = "Appropriation Act 2026", ApprovedBy = certifierId,
                    ApprovedAt = DateTime.UtcNow, CreatedBy = preparerId
                };
                version.Lines.Add(new PublicSectorBudgetVersionLine
                {
                    Id = budgetLineId, CompanyId = companyId, BudgetVersionId = budgetVersionId,
                    FundCentreId = fundCentreId, GlAccountId = accountId, LineNumber = 1,
                    Description = "Operating cash expenditure", ClassificationCode = "EC-CASH-ACT",
                    Amount = 100m, CreatedBy = preparerId
                });
                seed.PublicSectorBudgetVersions.Add(version);
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            // A reconciliation must not be prepared before certified actuals and the
            // complete independently reviewed source register make the comparison current.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBudgetReconciliationAsync(companyId, 2026,
                    PublicSectorBudgetReconciliationType.Basis, "Premature cash-to-accrual reconciliation",
                    "Revenue", 0m, 0m, 0m, "WP-IPSAS24-CASH-PREMATURE", preparerId,
                    default, 5m, 0m));
            var actual = await service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId,
                budgetLineId, PublicSectorBudgetActualEventKind.CashPayment,
                PublicSectorBudgetActualSourceKind.BankTransaction, bankTransactionId,
                effectiveDate, CashFlowCategory.Operating, preparerId);

            Assert.Equal(75m, actual.Amount);
            Assert.Equal("BANK-REF-001", actual.SourceReference);
            Assert.Equal(PublicSectorBudgetActualStatus.Draft, actual.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CertifyBudgetExecutionActualAsync(companyId, actual.Id, preparerId));

            await service.SubmitBudgetExecutionActualAsync(companyId, actual.Id, preparerId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CertifyBudgetExecutionActualAsync(companyId, actual.Id, preparerId));
            var certified = await service.CertifyBudgetExecutionActualAsync(companyId, actual.Id, certifierId);

            Assert.Equal(PublicSectorBudgetActualStatus.Certified, certified.Status);
            Assert.Equal(certifierId, certified.CertifiedBy);
            Assert.NotNull(certified.CertifiedAt);

            var sourceReviewerId = Guid.NewGuid();
            var reconciliationPreparerId = Guid.NewGuid();
            var reconciliationReviewerId = Guid.NewGuid();
            var expectedSource = await service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                "BankAccount", "BANK-OPERATING-01", "Operating bank account",
                bankAccountId.ToString(), true,
                new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), preparerId);
            await service.SubmitExpectedCashSourceAsync(companyId, expectedSource.Id, preparerId);
            await service.ApproveExpectedCashSourceAsync(companyId, expectedSource.Id, sourceReviewerId);
            var submission = await service.CreateCashSourceSubmissionAsync(companyId, expectedSource.Id,
                2, 100m, 1000m, 900m, "USD", "Operating bank statement and reconciliation", preparerId);
            await service.SubmitCashSourceSubmissionAsync(companyId, submission.Id, preparerId);
            await service.ReviewCashSourceSubmissionAsync(companyId, submission.Id, sourceReviewerId,
                true, "Statement control total independently confirmed.");
            await service.AddCashSourceReconciliationLineAsync(companyId, submission.Id,
                bankTransactionId, "BANK-REF-001", certified.Id, false, null, reconciliationPreparerId);
            await service.AddCashSourceReconciliationLineAsync(companyId, submission.Id,
                unmappedBankTransactionId, "BANK-REF-002", null, true,
                "Separately identified bank charge excluded from this budget line under the approved classification workpaper.",
                reconciliationPreparerId);
            await service.SubmitCashSourceRecordReconciliationAsync(companyId, submission.Id,
                reconciliationPreparerId);
            await service.ReviewCashSourceRecordReconciliationAsync(companyId, submission.Id,
                reconciliationReviewerId, true, "Bank statement transaction matched to certified budget actual.");
            var registerAttestation = await service.CreateExpectedCashSourceRegisterAttestationAsync(
                companyId, budgetVersionId, 1, "IPSAS Cash Actual MDA",
                "Signed bank account register for the reporting entity", preparerId);
            await service.SubmitExpectedCashSourceRegisterAttestationAsync(companyId, registerAttestation.Id, preparerId);
            await service.ReviewExpectedCashSourceRegisterAttestationAsync(companyId, registerAttestation.Id,
                certifierId, true, "All expected bank source populations independently confirmed.");

            // Cash-basis IPSAS 24 comparison must use certified source actuals, never
            // accrual GL totals. An unlinked bank movement is not treated as a posted
            // cash event and remains ineligible for capture.
            var comparison = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.True(comparison.ComparableActualsAvailable, comparison.ComparabilityMessage);
            var comparisonLine = Assert.Single(comparison.Lines);
            Assert.Equal(75m, comparisonLine.ActualOnComparableBasis);

            // A certified actual is corrected only through an independently certified
            // compensating event. The original source evidence remains in the audit trail.
            var reversalInitiatorId = Guid.NewGuid();
            var reversalCertifierId = Guid.NewGuid();
            var reversal = await service.CreateBudgetExecutionActualReversalAsync(companyId,
                certified.Id, "Correct the original classification after independent source review.",
                reversalInitiatorId);
            Assert.Equal(PublicSectorBudgetActualStatus.Draft, reversal.Status);
            Assert.Equal(certified.Id, reversal.ReversalOfId);
            Assert.Equal(PublicSectorBudgetActualEventKind.CashReceipt, reversal.EventKind);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBudgetExecutionActualReversalAsync(companyId, certified.Id,
                    "Attempt a duplicate reversal of the same certified source allocation.", Guid.NewGuid()));
            await service.SubmitBudgetExecutionActualAsync(companyId, reversal.Id, reversalInitiatorId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CertifyBudgetExecutionActualAsync(companyId, reversal.Id, reversalInitiatorId));
            var certifiedReversal = await service.CertifyBudgetExecutionActualAsync(
                companyId, reversal.Id, reversalCertifierId);
            Assert.Equal(PublicSectorBudgetActualStatus.Certified, certifiedReversal.Status);
            Assert.Equal(PublicSectorBudgetActualStatus.Reversed,
                (await ctx.PublicSectorBudgetExecutionActuals.SingleAsync(x => x.Id == certified.Id)).Status);

            // The PostgreSQL trigger independently rejects a chained reversal even if
            // a caller bypasses the application service.
            await using (var chainContext = db.NewContext(companyId, Guid.NewGuid()))
            {
                chainContext.PublicSectorBudgetExecutionActuals.Add(new PublicSectorBudgetExecutionActual
                {
                    CompanyId = companyId,
                    FinancialYear = certifiedReversal.FinancialYear,
                    BudgetVersionId = certifiedReversal.BudgetVersionId,
                    BudgetVersionLineId = certifiedReversal.BudgetVersionLineId,
                    FundCentreId = certifiedReversal.FundCentreId,
                    GlAccountId = certifiedReversal.GlAccountId,
                    CostCentreId = certifiedReversal.CostCentreId,
                    EventKind = PublicSectorBudgetActualEventKind.CashPayment,
                    SourceKind = certifiedReversal.SourceKind,
                    SourceRecordId = certifiedReversal.SourceRecordId,
                    SourceReference = certifiedReversal.SourceReference,
                    SourceDate = certifiedReversal.SourceDate,
                    EffectiveDate = certifiedReversal.EffectiveDate,
                    Currency = certifiedReversal.Currency,
                    SourceAmount = certifiedReversal.SourceAmount,
                    Amount = certifiedReversal.Amount,
                    ExchangeRateToBudgetCurrency = certifiedReversal.ExchangeRateToBudgetCurrency,
                    ExchangeRateDate = certifiedReversal.ExchangeRateDate,
                    ExchangeRateSource = certifiedReversal.ExchangeRateSource,
                    ExchangeRateSourceReference = certifiedReversal.ExchangeRateSourceReference,
                    ExchangeRateIsInverse = certifiedReversal.ExchangeRateIsInverse,
                    ExchangeRateApprovedBy = certifiedReversal.ExchangeRateApprovedBy,
                    ExchangeRateApprovedAt = certifiedReversal.ExchangeRateApprovedAt,
                    CashFlowSection = certifiedReversal.CashFlowSection,
                    ReversalOfId = certifiedReversal.Id,
                    ReversalReason = "Attempt to chain a second compensating reversal.",
                    Status = PublicSectorBudgetActualStatus.Draft,
                    CreatedBy = Guid.NewGuid()
                });
                await Assert.ThrowsAsync<DbUpdateException>(() => chainContext.SaveChangesAsync());
            }

            // A source population can be corrected by a new numbered revision without
            // mutating the previously reviewed submission. Certified actuals are reused
            // only within the latest revision's record-level mapping.
            var revisedSubmission = await service.CreateCashSourceSubmissionAsync(companyId,
                expectedSource.Id, 2, 100m, 1000m, 900m, "USD",
                "Replacement bank statement after late statement delivery", preparerId,
                default, "The bank supplied a corrected statement export; reconcile the revised source population.");
            Assert.Equal(2, revisedSubmission.SubmissionRevision);
            Assert.Equal("Reviewed", submission.Status);
            Assert.Equal("Reviewed", submission.RecordLevelStatus);
            await service.SubmitCashSourceSubmissionAsync(companyId, revisedSubmission.Id, preparerId);
            await service.ReviewCashSourceSubmissionAsync(companyId, revisedSubmission.Id, sourceReviewerId,
                true, "Replacement statement control totals independently confirmed.");

            // Reuse the genuine bank transaction identifier only after the certified
            // reversal and in the new source-submission revision; no fabricated source ID.
            var replacementPreparerId = Guid.NewGuid();
            var replacementCertifierId = Guid.NewGuid();
            var replacementActual = await service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId,
                budgetLineId, PublicSectorBudgetActualEventKind.CashPayment,
                PublicSectorBudgetActualSourceKind.BankTransaction, bankTransactionId,
                effectiveDate, CashFlowCategory.Operating, replacementPreparerId);
            await service.SubmitBudgetExecutionActualAsync(companyId, replacementActual.Id, replacementPreparerId);
            await service.CertifyBudgetExecutionActualAsync(companyId, replacementActual.Id, replacementCertifierId);

            await service.AddCashSourceReconciliationLineAsync(companyId, revisedSubmission.Id,
                bankTransactionId, "BANK-REF-001", replacementActual.Id, false, null, reconciliationPreparerId);
            await service.AddCashSourceReconciliationLineAsync(companyId, revisedSubmission.Id,
                unmappedBankTransactionId, "BANK-REF-002", null, true,
                "Separately identified bank charge excluded from this budget line under the approved classification workpaper.",
                reconciliationPreparerId);
            await service.SubmitCashSourceRecordReconciliationAsync(companyId, revisedSubmission.Id,
                reconciliationPreparerId);
            await service.ReviewCashSourceRecordReconciliationAsync(companyId, revisedSubmission.Id,
                reconciliationReviewerId, true, "Replacement source population reconciled and independently reviewed.");
            var revisedComparison = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.True(revisedComparison.ComparableActualsAvailable, revisedComparison.ComparabilityMessage);
            Assert.Equal(75m, Assert.Single(revisedComparison.Lines).ActualOnComparableBasis);
            Assert.True(revisedComparison.FinancialStatementReconciliation.Required);
            Assert.False(revisedComparison.FinancialStatementReconciliation.Complete);

            async Task ApproveFinancialStatementReconciliationAsync(PublicSectorBudgetReconciliation item, decimal workflowAmount)
            {
                var workflowId = Guid.NewGuid();
                ctx.WorkflowRequests.Add(new WorkflowRequest
                {
                    Id = workflowId, CompanyId = companyId, RequestType = "PublicSectorBudgetReconciliation",
                    ReferenceId = item.Id, ReferenceTable = "PublicSectorBudgetReconciliation",
                    SubmittedBy = reconciliationPreparerId, Amount = workflowAmount, Status = WorkflowStatus.Pending
                });
                await ctx.SaveChangesAsync();
                await service.MarkBudgetReconciliationPendingAsync(companyId, item.Id, workflowId);
                var workflow = await ctx.WorkflowRequests.SingleAsync(x => x.Id == workflowId);
                workflow.Status = WorkflowStatus.Approved;
                ctx.WorkflowApprovals.Add(new WorkflowApproval
                {
                    CompanyId = companyId, WorkflowRequestId = workflowId, Tier = 1,
                    ApproverId = reconciliationReviewerId, Approved = true, DecidedAt = DateTime.UtcNow
                });
                await ctx.SaveChangesAsync();
                await service.FinaliseBudgetReconciliationApprovalAsync(companyId, item.Id, reconciliationReviewerId);
            }

            foreach (var candidate in revisedComparison.AutomaticReconciliationCandidates)
            {
                var automaticRow = await service.CreateAutomaticBudgetReconciliationAsync(companyId, 2026,
                    revisedComparison.FinalBudgetVersionId!.Value, candidate.Type, candidate.StatementSection,
                    candidate.Explanation,
                    $"AUTO-IPSAS24-{candidate.Type}-{candidate.StatementSection}-{candidate.SourceFingerprint[..12]}",
                    revisedComparison.StatementPeriodStart, revisedComparison.StatementPeriodEnd,
                    revisedComparison.FinancialStatementEntityScope, reconciliationPreparerId);
                var workflowAmount = Math.Abs(automaticRow.RevenueAmount) + Math.Abs(automaticRow.ExpenseAmount);
                await ApproveFinancialStatementReconciliationAsync(automaticRow, workflowAmount);
            }

            var reconciledComparison = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.True(reconciledComparison.FinancialStatementReconciliation.Complete,
                reconciledComparison.FinancialStatementReconciliation.Message);
            var expectedRevenueAdjustment = revisedComparison.AutomaticReconciliationCandidates
                .Where(x => x.StatementSection == "Revenue").Sum(x => x.ExpectedAdjustment);
            var expectedExpenseAdjustment = revisedComparison.AutomaticReconciliationCandidates
                .Where(x => x.StatementSection == "Expense").Sum(x => x.ExpectedAdjustment);
            Assert.Equal(revisedComparison.FinancialStatementReconciliation.ComparableRevenueActual!.Value +
                expectedRevenueAdjustment, reconciledComparison.FinancialStatementReconciliation.FinancialStatementRevenueActual);
            Assert.Equal(revisedComparison.FinancialStatementReconciliation.ComparableExpenseActual!.Value +
                expectedExpenseAdjustment, reconciledComparison.FinancialStatementReconciliation.FinancialStatementExpenseActual);
            
            // Reconciliation must also revalidate each record, not just the aggregate
            // count and control total. A changed reference on an excluded record is stale.
            var changedExcludedSource = await ctx.BankTransactions.SingleAsync(x => x.Id == unmappedBankTransactionId);
            changedExcludedSource.Reference = "BANK-REF-CHANGED-AFTER-REVIEW";
            await ctx.SaveChangesAsync();
            var changedSourceComparison = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.False(changedSourceComparison.ComparableActualsAvailable);
            Assert.Contains("source record population", changedSourceComparison.ComparabilityMessage,
                StringComparison.OrdinalIgnoreCase);

            // A new, unlinked bank movement after certification must block comparability;
            // the earlier independently reviewed exclusion remains a valid covered source row.
            ctx.BankTransactions.Add(new BankTransaction
            {
                Id = lateBankTransactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                TransactionDate = effectiveDate, Description = "Late unreconciled bank movement",
                Debit = 15m, Credit = 0m, Reference = "BANK-REF-003",
                IsReconciled = false, JournalEntryId = null
            });
            await ctx.SaveChangesAsync();
            var incompleteComparison = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.False(incompleteComparison.ComparableActualsAvailable);
            Assert.Contains("source coverage is incomplete", incompleteComparison.ComparabilityMessage);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId, budgetLineId,
                    PublicSectorBudgetActualEventKind.CashPayment,
                    PublicSectorBudgetActualSourceKind.BankTransaction, bankTransactionId,
                    effectiveDate, CashFlowCategory.Operating, preparerId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId, budgetLineId,
                    PublicSectorBudgetActualEventKind.CashPayment,
                    PublicSectorBudgetActualSourceKind.BankTransaction, unmappedBankTransactionId,
                    effectiveDate, CashFlowCategory.Operating, preparerId));
        }

        [PostgresFact]
        public async Task Ipsas24_cash_budget_allows_investing_asset_classification_lines()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var assetAccountId = Guid.NewGuid();
            var actorId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "IPSAS Cash Capital MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-CAPEX",
                    Name = "Capital Programme", Level = FundCentreLevel.Vote, FinancialYear = 2026
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = assetAccountId, CompanyId = companyId, Code = "1500",
                    Name = "Property Plant and Equipment", Type = GlAccountType.Asset,
                    SubType = "CAPEX-01", Currency = "USD",
                    CashFlowCategory = CashFlowCategory.Investing
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var version = await service.CreateBudgetVersionAsync(companyId, 2026,
                PublicSectorBudgetVersionKind.Original, "USD", AccountingBasis.Cash,
                "Treasury cash economic classification", "IPSAS Cash Capital MDA",
                new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                "Appropriation Act 2026", null,
                new[]
                {
                    new PublicSectorService.BudgetVersionLineInput(
                        fundCentreId, assetAccountId, null, "Capital asset acquisitions", "CAPEX-01", 250m)
                }, actorId);

            var line = Assert.Single(version.Lines);
            Assert.Equal(assetAccountId, line.GlAccountId);
            Assert.Equal(250m, line.Amount);
        }

        [PostgresFact]
        public async Task Ipsas24_cash_actuals_accept_fully_settled_AR_receipts_and_authorised_AP_payments()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var costCentreId = Guid.NewGuid();
            var bankGlId = Guid.NewGuid();
            var arControlGlId = Guid.NewGuid();
            var apControlGlId = Guid.NewGuid();
            var revenueGlId = Guid.NewGuid();
            var revenueGl2Id = Guid.NewGuid();
            var expenseGlId = Guid.NewGuid();
            var expenseGl2Id = Guid.NewGuid();
            var bankAccountId = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var arInvoiceJournalId = Guid.NewGuid();
            var arInvoice2JournalId = Guid.NewGuid();
            var arReceiptJournalId = Guid.NewGuid();
            var apInvoiceJournalId = Guid.NewGuid();
            var apInvoice2JournalId = Guid.NewGuid();
            var apPaymentJournalId = Guid.NewGuid();
            var customerId = Guid.NewGuid();
            var supplierId = Guid.NewGuid();
            var arInvoiceId = Guid.NewGuid();
            var arInvoice2Id = Guid.NewGuid();
            var arReceiptId = Guid.NewGuid();
            var arReceiptAllocation1Id = Guid.NewGuid();
            var arReceiptAllocation2Id = Guid.NewGuid();
            var arLine1Id = Guid.NewGuid();
            var arLine2Id = Guid.NewGuid();
            var arInvoice2LineId = Guid.NewGuid();
            var apInvoiceId = Guid.NewGuid();
            var apPaymentAllocation1Id = Guid.NewGuid();
            var apPaymentAllocation2Id = Guid.NewGuid();
            var apLine1Id = Guid.NewGuid();
            var apLine2Id = Guid.NewGuid();
            var apInvoice2LineId = Guid.NewGuid();
            var apInvoice2Id = Guid.NewGuid();
            var apPaymentId = Guid.NewGuid();
            var budgetVersionId = Guid.NewGuid();
            var arBudgetLineId = Guid.NewGuid();
            var arBudgetLine2Id = Guid.NewGuid();
            var apBudgetLineId = Guid.NewGuid();
            var apBudgetLine2Id = Guid.NewGuid();
            var preparerId = Guid.NewGuid();
            var certifierId = Guid.NewGuid();
            var effectiveDate = new DateTime(2026, 6, 30, 0, 0, 0, DateTimeKind.Utc);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "IPSAS AR AP Settlement MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-SETTLE",
                    Name = "Settlement Vote", Level = FundCentreLevel.Vote, FinancialYear = 2026
                });
                seed.CostCentres.Add(new CostCentre
                {
                    Id = costCentreId, CompanyId = companyId, Code = "CC-SETTLE",
                    Name = "Settlement Cost Centre", IsActive = true
                });
                seed.GlAccounts.AddRange(
                    new GlAccount
                    {
                        Id = bankGlId, CompanyId = companyId, Code = "1000", Name = "Operating Bank",
                        Type = GlAccountType.Asset, SubType = "BANK", Currency = "USD",
                        CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
                    },
                    new GlAccount
                    {
                        Id = arControlGlId, CompanyId = companyId, Code = "1200", Name = "Trade Receivables",
                        Type = GlAccountType.Asset, SubType = "AR-CONTROL", Currency = "USD"
                    },
                    new GlAccount
                    {
                        Id = apControlGlId, CompanyId = companyId, Code = "2100", Name = "Trade Payables",
                        Type = GlAccountType.Liability, SubType = "AP-CONTROL", Currency = "USD"
                    },
                    new GlAccount
                    {
                        Id = revenueGlId, CompanyId = companyId, Code = "4100", Name = "Service Revenue",
                        Type = GlAccountType.Income, SubType = "REV-SVC", Currency = "USD",
                        CashFlowCategory = CashFlowCategory.Operating
                    },
                    new GlAccount
                    {
                        Id = revenueGl2Id, CompanyId = companyId, Code = "4200", Name = "Other Service Revenue",
                        Type = GlAccountType.Income, SubType = "REV-OTHER", Currency = "USD",
                        CashFlowCategory = CashFlowCategory.Operating
                    },
                    new GlAccount
                    {
                        Id = expenseGlId, CompanyId = companyId, Code = "5100", Name = "Operating Supplies",
                        Type = GlAccountType.Expense, SubType = "EXP-SUP", Currency = "USD",
                        CashFlowCategory = CashFlowCategory.Operating
                    },
                    new GlAccount
                    {
                        Id = expenseGl2Id, CompanyId = companyId, Code = "5101", Name = "Other Operating Supplies",
                        Type = GlAccountType.Expense, SubType = "EXP-OTHER", Currency = "USD",
                        CashFlowCategory = CashFlowCategory.Operating
                    });
                seed.BankAccounts.Add(new BankAccount
                {
                    Id = bankAccountId, CompanyId = companyId, Name = "Operating Bank",
                    AccountNo = "SETTLE-001", BankName = "Test Bank", Currency = "USD", GlAccountId = bankGlId
                });
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 6,
                    StartDate = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
                    EndDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                    Status = PeriodStatus.Open
                });
                seed.JournalEntries.AddRange(
                    new JournalEntry { Id = arInvoiceJournalId, CompanyId = companyId, EntryNo = "JE-AR-INV", Description = "AR invoice 1", EntryDate = effectiveDate, PeriodId = periodId, Source = JournalSource.AR, Status = JournalStatus.Posted },
                    new JournalEntry { Id = arInvoice2JournalId, CompanyId = companyId, EntryNo = "JE-AR-INV-2", Description = "AR invoice 2", EntryDate = effectiveDate, PeriodId = periodId, Source = JournalSource.AR, Status = JournalStatus.Posted },
                    new JournalEntry { Id = arReceiptJournalId, CompanyId = companyId, EntryNo = "JE-AR-REC", Description = "AR receipt", EntryDate = effectiveDate, PeriodId = periodId, Source = JournalSource.AR, Status = JournalStatus.Posted },
                    new JournalEntry { Id = apInvoiceJournalId, CompanyId = companyId, EntryNo = "JE-AP-INV", Description = "AP invoice 1", EntryDate = effectiveDate, PeriodId = periodId, Source = JournalSource.AP, Status = JournalStatus.Posted },
                    new JournalEntry { Id = apInvoice2JournalId, CompanyId = companyId, EntryNo = "JE-AP-INV-2", Description = "AP invoice 2", EntryDate = effectiveDate, PeriodId = periodId, Source = JournalSource.AP, Status = JournalStatus.Posted },
                    new JournalEntry { Id = apPaymentJournalId, CompanyId = companyId, EntryNo = "JE-AP-PAY", Description = "AP payment", EntryDate = effectiveDate, PeriodId = periodId, Source = JournalSource.AP, Status = JournalStatus.Posted });
                seed.JournalLines.AddRange(
                    new JournalLine { JournalEntryId = arInvoiceJournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = revenueGlId, FundCentreId = fundCentreId, CostCentreId = costCentreId, Credit = 60m, Debit = 0m, BaseCredit = 60m, BaseDebit = 0m },
                    new JournalLine { JournalEntryId = arInvoiceJournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = revenueGl2Id, FundCentreId = fundCentreId, Credit = 40m, Debit = 0m, BaseCredit = 40m, BaseDebit = 0m },
                    new JournalLine { JournalEntryId = arInvoiceJournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = arControlGlId, Debit = 100m, Credit = 0m, BaseDebit = 100m, BaseCredit = 0m },
                    new JournalLine { JournalEntryId = arInvoice2JournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = revenueGl2Id, FundCentreId = fundCentreId, Credit = 60m, Debit = 0m, BaseCredit = 60m, BaseDebit = 0m },
                    new JournalLine { JournalEntryId = arInvoice2JournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = arControlGlId, Debit = 60m, Credit = 0m, BaseDebit = 60m, BaseCredit = 0m },
                    new JournalLine { JournalEntryId = arReceiptJournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = bankGlId, Debit = 130m, Credit = 0m, BaseDebit = 130m, BaseCredit = 0m },
                    new JournalLine { JournalEntryId = arReceiptJournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = arControlGlId, Debit = 0m, Credit = 130m, BaseDebit = 0m, BaseCredit = 130m },
                    new JournalLine { JournalEntryId = apInvoiceJournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = expenseGlId, FundCentreId = fundCentreId, CostCentreId = costCentreId, Debit = 120m, Credit = 0m, BaseDebit = 120m, BaseCredit = 0m },
                    new JournalLine { JournalEntryId = apInvoiceJournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = expenseGl2Id, FundCentreId = fundCentreId, Debit = 80m, Credit = 0m, BaseDebit = 80m, BaseCredit = 0m },
                    new JournalLine { JournalEntryId = apInvoiceJournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = apControlGlId, Debit = 0m, Credit = 200m, BaseDebit = 0m, BaseCredit = 200m },
                    new JournalLine { JournalEntryId = apInvoice2JournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = expenseGl2Id, FundCentreId = fundCentreId, Debit = 120m, Credit = 0m, BaseDebit = 120m, BaseCredit = 0m },
                    new JournalLine { JournalEntryId = apInvoice2JournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = apControlGlId, Debit = 0m, Credit = 120m, BaseDebit = 0m, BaseCredit = 120m },
                    new JournalLine { JournalEntryId = apPaymentJournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = apControlGlId, Debit = 260m, Credit = 0m, BaseDebit = 260m, BaseCredit = 0m },
                    new JournalLine { JournalEntryId = apPaymentJournalId, Currency = "USD", ExchangeRate = 1m, GlAccountId = bankGlId, Debit = 0m, Credit = 260m, BaseDebit = 0m, BaseCredit = 260m });
                seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId, Code = "C-SETTLE", Name = "Settlement Customer", Currency = "USD", ArAccountId = arControlGlId });
                seed.Suppliers.Add(new Supplier { Id = supplierId, CompanyId = companyId, Code = "S-SETTLE", Name = "Settlement Supplier", Currency = "USD", ApAccountId = apControlGlId });
                seed.ArInvoices.Add(new ArInvoice
                {
                    Id = arInvoiceId, CompanyId = companyId, InvoiceNo = "AR-SETTLE-001",
                    CustomerId = customerId, InvoiceDate = effectiveDate, DueDate = effectiveDate,
                    Currency = "USD", Subtotal = 100m, Total = 100m, Outstanding = 0m,
                    Status = InvoiceStatus.Paid, JournalEntryId = arInvoiceJournalId, FundCentreId = fundCentreId,
                    Lines = new List<ArInvoiceLine>
                    {
                        new() { Id = arLine1Id, ArInvoiceId = arInvoiceId, Description = "Service", Quantity = 1m, UnitPrice = 60m, LineSubtotal = 60m, LineVat = 0m, LineTotal = 60m, GlAccountId = revenueGlId, CostCentreId = costCentreId },
                        new() { Id = arLine2Id, ArInvoiceId = arInvoiceId, Description = "Other service", Quantity = 1m, UnitPrice = 40m, LineSubtotal = 40m, LineVat = 0m, LineTotal = 40m, GlAccountId = revenueGl2Id }
                    }
                });
                seed.ArInvoices.Add(new ArInvoice
                {
                    Id = arInvoice2Id, CompanyId = companyId, InvoiceNo = "AR-SETTLE-002",
                    CustomerId = customerId, InvoiceDate = effectiveDate, DueDate = effectiveDate,
                    Currency = "USD", Subtotal = 60m, Total = 60m, Outstanding = 30m,
                    Status = InvoiceStatus.Partial, JournalEntryId = arInvoice2JournalId, FundCentreId = fundCentreId,
                    Lines = new List<ArInvoiceLine>
                    {
                        new() { Id = arInvoice2LineId, ArInvoiceId = arInvoice2Id, Description = "Additional service", Quantity = 1m, UnitPrice = 60m, LineSubtotal = 60m, LineVat = 0m, LineTotal = 60m, GlAccountId = revenueGl2Id }
                    }
                });
                seed.ArReceipts.Add(new ArReceipt
                {
                    Id = arReceiptId, CompanyId = companyId, ReceiptNo = "RCT-SETTLE-001",
                    CustomerId = customerId, ReceiptDate = effectiveDate, Currency = "USD",
                    Amount = 130m, JournalEntryId = arReceiptJournalId,
                    Allocations = new List<ArReceiptAllocation>
                    {
                        new() { Id = arReceiptAllocation1Id, ArReceiptId = arReceiptId, ArInvoiceId = arInvoiceId, AmountApplied = 100m },
                        new() { Id = arReceiptAllocation2Id, ArReceiptId = arReceiptId, ArInvoiceId = arInvoice2Id, AmountApplied = 30m }
                    }
                });
                seed.ApInvoices.Add(new ApInvoice
                {
                    Id = apInvoiceId, CompanyId = companyId, InvoiceNo = "AP-SETTLE-001",
                    SupplierId = supplierId, InvoiceDate = effectiveDate, DueDate = effectiveDate,
                    Currency = "USD", Subtotal = 200m, Total = 200m, Outstanding = 0m,
                    Status = InvoiceStatus.Paid, JournalEntryId = apInvoiceJournalId, FundCentreId = fundCentreId,
                    Lines = new List<ApInvoiceLine>
                    {
                        new() { Id = apLine1Id, ApInvoiceId = apInvoiceId, Description = "Supplies", Quantity = 1m, UnitCost = 120m, LineSubtotal = 120m, LineVat = 0m, LineTotal = 120m, GlAccountId = expenseGlId, CostCentreId = costCentreId },
                        new() { Id = apLine2Id, ApInvoiceId = apInvoiceId, Description = "Other supplies", Quantity = 1m, UnitCost = 80m, LineSubtotal = 80m, LineVat = 0m, LineTotal = 80m, GlAccountId = expenseGl2Id }
                    }
                });
                seed.ApInvoices.Add(new ApInvoice
                {
                    Id = apInvoice2Id, CompanyId = companyId, InvoiceNo = "AP-SETTLE-002",
                    SupplierId = supplierId, InvoiceDate = effectiveDate, DueDate = effectiveDate,
                    Currency = "USD", Subtotal = 120m, Total = 120m, Outstanding = 60m,
                    Status = InvoiceStatus.Partial, JournalEntryId = apInvoice2JournalId, FundCentreId = fundCentreId,
                    Lines = new List<ApInvoiceLine>
                    {
                        new() { Id = apInvoice2LineId, ApInvoiceId = apInvoice2Id, Description = "Other supplies", Quantity = 1m, UnitCost = 120m, LineSubtotal = 120m, LineVat = 0m, LineTotal = 120m, GlAccountId = expenseGl2Id }
                    }
                });
                seed.ApPayments.Add(new ApPayment
                {
                    Id = apPaymentId, CompanyId = companyId, PaymentNo = "PAY-SETTLE-001",
                    SupplierId = supplierId, PaymentDate = effectiveDate, Currency = "USD",
                    Amount = 260m, JournalEntryId = apPaymentJournalId,
                    PreparedBy = preparerId, AuthorisedBy = certifierId, AuthorisedAt = DateTime.UtcNow,
                    Allocations = new List<ApPaymentAllocation>
                    {
                        new() { Id = apPaymentAllocation1Id, ApPaymentId = apPaymentId, ApInvoiceId = apInvoiceId, AmountApplied = 200m },
                        new() { Id = apPaymentAllocation2Id, ApPaymentId = apPaymentId, ApInvoiceId = apInvoice2Id, AmountApplied = 60m }
                    }
                });
                seed.SettlementComponentAllocations.AddRange(
                    new SettlementComponentAllocation { CompanyId = companyId, SettlementKind = "AR", SettlementAllocationId = arReceiptAllocation1Id, InvoiceId = arInvoiceId, ComponentKind = SettlementComponentKind.InvoiceLine, InvoiceLineId = arLine1Id, AmountApplied = 60m },
                    new SettlementComponentAllocation { CompanyId = companyId, SettlementKind = "AR", SettlementAllocationId = arReceiptAllocation1Id, InvoiceId = arInvoiceId, ComponentKind = SettlementComponentKind.InvoiceLine, InvoiceLineId = arLine2Id, AmountApplied = 40m },
                    new SettlementComponentAllocation { CompanyId = companyId, SettlementKind = "AR", SettlementAllocationId = arReceiptAllocation2Id, InvoiceId = arInvoice2Id, ComponentKind = SettlementComponentKind.InvoiceLine, InvoiceLineId = arInvoice2LineId, AmountApplied = 30m },
                    new SettlementComponentAllocation { CompanyId = companyId, SettlementKind = "AP", SettlementAllocationId = apPaymentAllocation1Id, InvoiceId = apInvoiceId, ComponentKind = SettlementComponentKind.InvoiceLine, InvoiceLineId = apLine1Id, AmountApplied = 120m },
                    new SettlementComponentAllocation { CompanyId = companyId, SettlementKind = "AP", SettlementAllocationId = apPaymentAllocation1Id, InvoiceId = apInvoiceId, ComponentKind = SettlementComponentKind.InvoiceLine, InvoiceLineId = apLine2Id, AmountApplied = 80m },
                    new SettlementComponentAllocation { CompanyId = companyId, SettlementKind = "AP", SettlementAllocationId = apPaymentAllocation2Id, InvoiceId = apInvoice2Id, ComponentKind = SettlementComponentKind.InvoiceLine, InvoiceLineId = apInvoice2LineId, AmountApplied = 60m });
                var version = new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Cash, ClassificationBasis = "Cash economic classification",
                    EntityScope = "IPSAS AR AP Settlement MDA",
                    PeriodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    PeriodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    AuthorityReference = "Appropriation Act 2026", ApprovedBy = certifierId,
                    ApprovedAt = DateTime.UtcNow, CreatedBy = preparerId
                };
                version.Lines.Add(new PublicSectorBudgetVersionLine
                {
                    Id = arBudgetLineId, CompanyId = companyId, BudgetVersionId = budgetVersionId,
                    FundCentreId = fundCentreId, GlAccountId = revenueGlId, CostCentreId = costCentreId, LineNumber = 1,
                    Description = "Service revenue", ClassificationCode = "REV-SVC", Amount = 60m, CreatedBy = preparerId
                });
                version.Lines.Add(new PublicSectorBudgetVersionLine
                {
                    Id = arBudgetLine2Id, CompanyId = companyId, BudgetVersionId = budgetVersionId,
                    FundCentreId = fundCentreId, GlAccountId = revenueGl2Id, LineNumber = 2,
                    Description = "Other service revenue", ClassificationCode = "REV-OTHER", Amount = 70m, CreatedBy = preparerId
                });
                version.Lines.Add(new PublicSectorBudgetVersionLine
                {
                    Id = apBudgetLineId, CompanyId = companyId, BudgetVersionId = budgetVersionId,
                    FundCentreId = fundCentreId, GlAccountId = expenseGlId, CostCentreId = costCentreId, LineNumber = 3,
                    Description = "Operating supplies", ClassificationCode = "EXP-SUP", Amount = 120m, CreatedBy = preparerId
                });
                version.Lines.Add(new PublicSectorBudgetVersionLine
                {
                    Id = apBudgetLine2Id, CompanyId = companyId, BudgetVersionId = budgetVersionId,
                    FundCentreId = fundCentreId, GlAccountId = expenseGl2Id, LineNumber = 4,
                    Description = "Other operating supplies", ClassificationCode = "EXP-OTHER", Amount = 140m, CreatedBy = preparerId
                });
                seed.PublicSectorBudgetVersions.Add(version);
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var arActual = await service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId,
                arBudgetLineId, PublicSectorBudgetActualEventKind.CashReceipt,
                PublicSectorBudgetActualSourceKind.ArReceipt, arReceiptId,
                effectiveDate, CashFlowCategory.Operating, preparerId);
            await service.SubmitBudgetExecutionActualAsync(companyId, arActual.Id, preparerId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CertifyBudgetExecutionActualAsync(companyId, arActual.Id, certifierId));

            var arActual2 = await service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId,
                arBudgetLine2Id, PublicSectorBudgetActualEventKind.CashReceipt,
                PublicSectorBudgetActualSourceKind.ArReceipt, arReceiptId,
                effectiveDate, CashFlowCategory.Operating, preparerId);
            var apActual = await service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId,
                apBudgetLineId, PublicSectorBudgetActualEventKind.CashPayment,
                PublicSectorBudgetActualSourceKind.ApPayment, apPaymentId,
                effectiveDate, CashFlowCategory.Operating, preparerId);
            var apActual2 = await service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId,
                apBudgetLine2Id, PublicSectorBudgetActualEventKind.CashPayment,
                PublicSectorBudgetActualSourceKind.ApPayment, apPaymentId,
                effectiveDate, CashFlowCategory.Operating, preparerId);

            Assert.Equal(60m, arActual.Amount);
            Assert.Equal(70m, arActual2.Amount);
            Assert.Equal("RCT-SETTLE-001", arActual.SourceReference);
            Assert.Equal("RCT-SETTLE-001", arActual2.SourceReference);
            Assert.Equal(120m, apActual.Amount);
            Assert.Equal(140m, apActual2.Amount);
            Assert.Equal("PAY-SETTLE-001", apActual.SourceReference);
            Assert.Equal(PublicSectorBudgetActualStatus.PendingCertification, arActual.Status);
            Assert.Equal(PublicSectorBudgetActualStatus.Draft, arActual2.Status);
            Assert.Equal(PublicSectorBudgetActualStatus.Draft, apActual.Status);
            Assert.Equal(PublicSectorBudgetActualStatus.Draft, apActual2.Status);

            foreach (var item in new[] { arActual2, apActual, apActual2 })
                await service.SubmitBudgetExecutionActualAsync(companyId, item.Id, preparerId);
            foreach (var item in new[] { arActual, arActual2, apActual, apActual2 })
                await service.CertifyBudgetExecutionActualAsync(companyId, item.Id, certifierId);

            // Cash actuals are not comparable until each registered source population has
            // independently reviewed control totals, record-level allocations and a certified
            // completeness attestation for the full reporting entity.
            var sourceReviewerId = Guid.NewGuid();
            var reconciliationPreparerId = Guid.NewGuid();
            var reconciliationReviewerId = Guid.NewGuid();
            var registerCertifierId = Guid.NewGuid();
            var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var arExpectedSource = await service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                "ReceivablesControl", "AR-CONTROL-001", "Trade receivables control",
                arControlGlId.ToString(), true, periodStart, periodEnd, preparerId);
            var apExpectedSource = await service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                "PayablesControl", "AP-CONTROL-001", "Trade payables control",
                apControlGlId.ToString(), true, periodStart, periodEnd, preparerId);
            foreach (var expectedSource in new[] { arExpectedSource, apExpectedSource })
            {
                await service.SubmitExpectedCashSourceAsync(companyId, expectedSource.Id, preparerId);
                await service.ApproveExpectedCashSourceAsync(companyId, expectedSource.Id, sourceReviewerId);
            }

            var arSubmission = await service.CreateCashSourceSubmissionAsync(companyId, arExpectedSource.Id,
                1, 130m, 0m, 30m, "USD", "AR control account statement and receipt listing", preparerId);
            var apSubmission = await service.CreateCashSourceSubmissionAsync(companyId, apExpectedSource.Id,
                1, 260m, 0m, 60m, "USD", "AP control account statement and payment listing", preparerId);
            foreach (var submission in new[] { arSubmission, apSubmission })
            {
                await service.SubmitCashSourceSubmissionAsync(companyId, submission.Id, preparerId);
                await service.ReviewCashSourceSubmissionAsync(companyId, submission.Id, sourceReviewerId,
                    true, "Source control totals independently agreed to supporting statement.");
            }

            await service.AddCashSourceReconciliationLineAsync(companyId, arSubmission.Id, arReceiptId,
                "RCT-SETTLE-001", arActual.Id, false, null, reconciliationPreparerId);
            await service.AddCashSourceReconciliationLineAsync(companyId, arSubmission.Id, arReceiptId,
                "RCT-SETTLE-001", arActual2.Id, false, null, reconciliationPreparerId);
            await service.AddCashSourceReconciliationLineAsync(companyId, apSubmission.Id, apPaymentId,
                "PAY-SETTLE-001", apActual.Id, false, null, reconciliationPreparerId);
            await service.AddCashSourceReconciliationLineAsync(companyId, apSubmission.Id, apPaymentId,
                "PAY-SETTLE-001", apActual2.Id, false, null, reconciliationPreparerId);
            foreach (var submission in new[] { arSubmission, apSubmission })
            {
                await service.SubmitCashSourceRecordReconciliationAsync(companyId, submission.Id, reconciliationPreparerId);
                await service.ReviewCashSourceRecordReconciliationAsync(companyId, submission.Id,
                    reconciliationReviewerId, true, "Every source transaction is fully allocated to certified budget actuals.");
            }

            var registerAttestation = await service.CreateExpectedCashSourceRegisterAttestationAsync(
                companyId, budgetVersionId, 2, "IPSAS AR AP Settlement MDA",
                "Signed register of AR and AP control accounts for the reporting entity", preparerId);
            await service.SubmitExpectedCashSourceRegisterAttestationAsync(companyId, registerAttestation.Id, preparerId);
            await service.ReviewExpectedCashSourceRegisterAttestationAsync(companyId, registerAttestation.Id,
                registerCertifierId, true, "Register completeness and all source populations independently confirmed.");

            var comparison = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.True(comparison.ComparableActualsAvailable, comparison.ComparabilityMessage);
            Assert.Equal(60m, comparison.Lines.Single(x => x.AccountCode == "4100").ActualOnComparableBasis);
            Assert.Equal(70m, comparison.Lines.Single(x => x.AccountCode == "4200").ActualOnComparableBasis);
            Assert.Equal(120m, comparison.Lines.Single(x => x.AccountCode == "5100").ActualOnComparableBasis);
            Assert.Equal(140m, comparison.Lines.Single(x => x.AccountCode == "5101").ActualOnComparableBasis);

            // A complete-looking set of certified actuals must not conceal additional posted
            // AR/AP settlements that have not been captured in the IPSAS 24 source ledger.
            var omittedArJournalId = Guid.NewGuid();
            var omittedApJournalId = Guid.NewGuid();
            await using (var omittedSources = db.NewContext(companyId, Guid.NewGuid()))
            {
                omittedSources.JournalEntries.AddRange(
                    new JournalEntry
                    {
                        Id = omittedArJournalId, CompanyId = companyId, EntryNo = "JE-AR-OMITTED",
                        Description = "Omitted AR cash receipt", EntryDate = effectiveDate,
                        PeriodId = periodId, Source = JournalSource.AR, Status = JournalStatus.Posted
                    },
                    new JournalEntry
                    {
                        Id = omittedApJournalId, CompanyId = companyId, EntryNo = "JE-AP-OMITTED",
                        Description = "Omitted AP cash payment", EntryDate = effectiveDate,
                        PeriodId = periodId, Source = JournalSource.AP, Status = JournalStatus.Posted
                    });
                omittedSources.ArReceipts.Add(new ArReceipt
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, CustomerId = customerId,
                    ReceiptNo = "RCT-OMITTED-001", ReceiptDate = effectiveDate,
                    Currency = "USD", Amount = 15m, JournalEntryId = omittedArJournalId
                });
                omittedSources.ApPayments.Add(new ApPayment
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, SupplierId = supplierId,
                    PaymentNo = "PAY-OMITTED-001", PaymentDate = effectiveDate,
                    Currency = "USD", Amount = 20m, JournalEntryId = omittedApJournalId
                });
                await omittedSources.SaveChangesAsync();
            }

            var incompleteComparison = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.False(incompleteComparison.ComparableActualsAvailable);
            Assert.Contains("posted AR receipts", incompleteComparison.ComparabilityMessage,
                StringComparison.OrdinalIgnoreCase);
            Assert.Contains("posted AP payments", incompleteComparison.ComparabilityMessage,
                StringComparison.OrdinalIgnoreCase);
        }

        [PostgresFact]
        public async Task Cash_period_zero_activity_requires_independent_attestation_and_rechecks_sources()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var preparerId = Guid.NewGuid();
            var certifierId = Guid.NewGuid();
            var customerId = Guid.NewGuid();
            var budgetVersionId = Guid.NewGuid();
            var bankAccountId = Guid.NewGuid();
            var bankGlId = Guid.NewGuid();
            var expenseGlId = Guid.NewGuid();
            var payableGlId = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Zero Activity MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = bankGlId, CompanyId = companyId, Code = "1000", Name = "Operating Bank",
                    Type = GlAccountType.Asset, SubType = "BANK", Currency = "USD",
                    CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
                });
                seed.BankAccounts.Add(new BankAccount
                {
                    Id = bankAccountId, CompanyId = companyId, Name = "Operating account",
                    AccountNo = "ZERO-OPERATING-01", BankName = "Test Bank",
                    Currency = "USD", GlAccountId = bankGlId
                });
                seed.BankStatementImportBatches.Add(ZeroActivityStatement(
                    companyId, bankAccountId, "ZERO-OPERATING-01", periodStart, periodEnd,
                    1000m, preparerId, Guid.NewGuid(), Guid.NewGuid(), "ZERO-STATEMENT-2026"));
                seed.GlAccounts.AddRange(
                    new GlAccount { Id = expenseGlId, CompanyId = companyId, Code = "6000",
                        Name = "Accrued operating expense", Type = GlAccountType.Expense,
                        CashFlowCategory = CashFlowCategory.NotApplicable },
                    new GlAccount { Id = payableGlId, CompanyId = companyId, Code = "2000",
                        Name = "Accrued operating payable", Type = GlAccountType.Liability,
                        CashFlowCategory = CashFlowCategory.Operating });
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, PeriodNo = 6,
                    StartDate = new DateTime(2026, 6, 1), EndDate = new DateTime(2026, 7, 1),
                    Status = PeriodStatus.Open
                });
                seed.PublicSectorBudgetVersions.Add(new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Cash,
                    ClassificationBasis = "Cash economic classification",
                    EntityScope = "Zero Activity MDA", PeriodStart = periodStart, PeriodEnd = periodEnd,
                    AuthorityReference = "Appropriation Act 2026", ApprovedBy = certifierId,
                    ApprovedAt = DateTime.UtcNow, CreatedBy = preparerId
                });
                seed.Customers.Add(new Customer
                {
                    Id = customerId, CompanyId = companyId, Code = "ZERO-TEST-CUST",
                    Name = "Zero Activity Test Customer", Currency = "USD"
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var cashFlowService = new CashFlowStatementService(ctx, new ReportingService(ctx));
            var service = new PublicSectorService(ctx, new AuditService(ctx), cashFlowService);
            var blocked = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.False(blocked.ComparableActualsAvailable);
            Assert.Contains("zero-activity attestation", blocked.ComparabilityMessage, StringComparison.OrdinalIgnoreCase);

            var attestation = await service.CreateCashPeriodAttestationAsync(companyId,
                budgetVersionId, "MDA cashbook nil-return 2026", preparerId);
            Assert.Equal("Draft", attestation.Status);
            await service.SubmitCashPeriodAttestationAsync(companyId, attestation.Id, preparerId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CertifyCashPeriodAttestationAsync(companyId, attestation.Id, preparerId));

            var certified = await service.CertifyCashPeriodAttestationAsync(companyId, attestation.Id, certifierId);
            Assert.Equal("Certified", certified.Status);
            Assert.Equal(0, certified.ObservedBankTransactionCount);
            Assert.Equal(0, certified.ObservedArReceiptCount);
            Assert.Equal(0, certified.ObservedApPaymentCount);
            Assert.True(await service.HasValidCertifiedZeroActivityAttestationAsync(companyId, budgetVersionId));

            var sourceReviewerId = Guid.NewGuid();
            var reconciliationPreparerId = Guid.NewGuid();
            var reconciliationReviewerId = Guid.NewGuid();
            var source = await service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                "BankAccount", "ZERO-OPERATING-01", "Operating bank account",
                bankAccountId.ToString(), true, periodStart, periodEnd, preparerId);
            await service.SubmitExpectedCashSourceAsync(companyId, source.Id, preparerId);
            await service.ApproveExpectedCashSourceAsync(companyId, source.Id, sourceReviewerId);
            var submission = await service.CreateCashSourceSubmissionAsync(companyId, source.Id,
                0, 0m, 1000m, 1000m, "USD", "Bank statement nil-activity evidence", preparerId);
            await service.SubmitCashSourceSubmissionAsync(companyId, submission.Id, preparerId);
            await service.ReviewCashSourceSubmissionAsync(companyId, submission.Id, sourceReviewerId,
                true, "Zero bank transactions confirmed.");
            await service.SubmitCashSourceRecordReconciliationAsync(companyId, submission.Id,
                reconciliationPreparerId);
            await service.ReviewCashSourceRecordReconciliationAsync(companyId, submission.Id,
                reconciliationReviewerId, false, "Initial zero-record pack did not include the signed bank confirmation.");

            // A rejected record-level reconciliation remains immutable history, but a new
            // source submission revision can be prepared and independently reviewed.
            var revisedSubmission = await service.CreateCashSourceSubmissionAsync(companyId, source.Id,
                0, 0m, 1000m, 1000m, "USD", "Corrected signed bank statement nil-activity evidence", preparerId,
                default, "The initial record-level pack was rejected because signed bank confirmation was missing.");
            Assert.Equal(2, revisedSubmission.SubmissionRevision);
            await service.SubmitCashSourceSubmissionAsync(companyId, revisedSubmission.Id, preparerId);
            await service.ReviewCashSourceSubmissionAsync(companyId, revisedSubmission.Id, sourceReviewerId,
                true, "Corrected source control totals independently confirmed.");
            await service.SubmitCashSourceRecordReconciliationAsync(companyId, revisedSubmission.Id,
                reconciliationPreparerId);
            await service.ReviewCashSourceRecordReconciliationAsync(companyId, revisedSubmission.Id,
                reconciliationReviewerId, true, "Corrected zero-record population independently confirmed.");

            var registerAttestation = await service.CreateExpectedCashSourceRegisterAttestationAsync(
                companyId, budgetVersionId, 1, "Zero Activity MDA",
                "Signed bank account inventory for the reporting entity", preparerId);
            await service.SubmitExpectedCashSourceRegisterAttestationAsync(companyId, registerAttestation.Id, preparerId);
            await service.ReviewExpectedCashSourceRegisterAttestationAsync(companyId, registerAttestation.Id,
                certifierId, true, "All expected source populations are complete.");

            var comparison = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.True(comparison.ComparableActualsAvailable, comparison.ComparabilityMessage);

            async Task<PublicSectorBudgetReconciliation> PrepareCashFlowAdjustmentAsync(string section, string reference)
            {
                var item = await service.CreateAutomaticCashFlowBudgetReconciliationAsync(companyId,
                    2026, budgetVersionId, section, reference, preparerId);
                Assert.True(item.IsNoDifferenceAttestation);
                var workflowId = Guid.NewGuid();
                ctx.WorkflowRequests.Add(new WorkflowRequest
                {
                    Id = workflowId, CompanyId = companyId, RequestType = "PublicSectorBudgetReconciliation",
                    ReferenceId = item.Id, ReferenceTable = "PublicSectorBudgetReconciliation",
                    SubmittedBy = preparerId, Amount = 0m, Status = WorkflowStatus.Pending
                });
                await ctx.SaveChangesAsync();
                await service.MarkBudgetReconciliationPendingAsync(companyId, item.Id, workflowId);
                var workflow = await ctx.WorkflowRequests.SingleAsync(x => x.Id == workflowId);
                workflow.Status = WorkflowStatus.Approved;
                ctx.WorkflowApprovals.Add(new WorkflowApproval
                {
                    CompanyId = companyId, WorkflowRequestId = workflowId, Tier = 1,
                    ApproverId = certifierId, Approved = true, DecidedAt = DateTime.UtcNow
                });
                await ctx.SaveChangesAsync();
                return item;
            }

            var approvedOperating = await PrepareCashFlowAdjustmentAsync("Operating", "WP-CASHFLOW-OPERATING-NIL");
            await service.FinaliseBudgetReconciliationApprovalAsync(companyId, approvedOperating.Id, certifierId);
            Assert.Equal(PublicSectorBudgetReconciliationStatus.Approved, approvedOperating.Status);

            var pendingInvesting = await PrepareCashFlowAdjustmentAsync("Investing", "WP-CASHFLOW-INVESTING-NIL");
            Assert.Equal(PublicSectorBudgetReconciliationStatus.PendingApproval, pendingInvesting.Status);

            // A non-cash accrual changes the statement-of-cash-flows calculation without
            // changing the registered cash source population. Its changed statement detail
            // must still invalidate the prepared fingerprint.
            var nonCashJournal = new JournalEntry
            {
                CompanyId = companyId, EntryNo = "JE-IPSAS24-NONCASH-ACCRUAL",
                Description = "Accrued operating cost with no cash settlement",
                EntryDate = new DateTime(2026, 6, 30), PeriodId = periodId,
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            ctx.JournalEntries.Add(nonCashJournal);
            ctx.JournalLines.AddRange(
                new JournalLine { JournalEntryId = nonCashJournal.Id, GlAccountId = expenseGlId,
                    Debit = 10m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 10m, BaseCredit = 0m },
                new JournalLine { JournalEntryId = nonCashJournal.Id, GlAccountId = payableGlId,
                    Debit = 0m, Credit = 10m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 10m });
            await ctx.SaveChangesAsync();
            var changedEvidence = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.FinaliseBudgetReconciliationApprovalAsync(companyId, pendingInvesting.Id, certifierId));
            Assert.Contains("changed since preparation", changedEvidence.Message, StringComparison.OrdinalIgnoreCase);

            // Certification is not a permanent assertion that later source activity cannot occur.
            // The bridge and comparison must re-count source populations on every read.
            await using (var lateActivity = db.NewContext(companyId, Guid.NewGuid()))
            {
                lateActivity.ArReceipts.Add(new ArReceipt
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, CustomerId = customerId,
                    ReceiptNo = "POST-CERT-NIL-001",
                    ReceiptDate = new DateTime(2026, 8, 10, 0, 0, 0, DateTimeKind.Utc),
                    Currency = "USD", Amount = 25m
                });
                await lateActivity.SaveChangesAsync();
            }

            Assert.False(await service.HasValidCertifiedZeroActivityAttestationAsync(companyId, budgetVersionId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.FinaliseBudgetReconciliationApprovalAsync(companyId, pendingInvesting.Id, certifierId));
            var staleComparison = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.False(staleComparison.ComparableActualsAvailable);
            Assert.Contains("no cash actuals were captured", staleComparison.ComparabilityMessage, StringComparison.OrdinalIgnoreCase);
        }

        [PostgresFact]
        public async Task Cash_period_attestation_is_rejected_when_source_activity_appears_after_submission()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var preparerId = Guid.NewGuid();
            var certifierId = Guid.NewGuid();
            var customerId = Guid.NewGuid();
            var budgetVersionId = Guid.NewGuid();
            var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Late Activity MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.PublicSectorBudgetVersions.Add(new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Cash, ClassificationBasis = "Cash",
                    EntityScope = "Late Activity MDA", PeriodStart = periodStart, PeriodEnd = periodEnd,
                    AuthorityReference = "Appropriation Act 2026", ApprovedBy = certifierId,
                    ApprovedAt = DateTime.UtcNow, CreatedBy = preparerId
                });
                seed.Customers.Add(new Customer
                {
                    Id = customerId, CompanyId = companyId, Code = "NIL-TEST-CUST",
                    Name = "Nil Test Customer", Currency = "USD"
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var attestation = await service.CreateCashPeriodAttestationAsync(companyId,
                budgetVersionId, "Nil return evidence", preparerId);
            await service.SubmitCashPeriodAttestationAsync(companyId, attestation.Id, preparerId);

            await using (var activity = db.NewContext(companyId, Guid.NewGuid()))
            {
                activity.ArReceipts.Add(new ArReceipt
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, CustomerId = customerId,
                    ReceiptNo = "LATE-RECEIPT-001", ReceiptDate = new DateTime(2026, 8, 10, 0, 0, 0, DateTimeKind.Utc),
                    Currency = "USD", Amount = 25m
                });
                await activity.SaveChangesAsync();
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CertifyCashPeriodAttestationAsync(companyId, attestation.Id, certifierId));
            var rejected = await ctx.PublicSectorCashPeriodAttestations.SingleAsync(x => x.Id == attestation.Id);
            Assert.Equal("Rejected", rejected.Status);
            Assert.Contains("Source activity detected", rejected.RejectionReason);
        }

        [PostgresFact]
        public async Task External_cashbook_registration_and_authenticated_population_are_independently_controlled()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var budgetVersionId = Guid.NewGuid();
            var preparerId = Guid.NewGuid();
            var approverId = Guid.NewGuid();
            var actualCertifierId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var glAccountId = Guid.NewGuid();
            var budgetLineId = Guid.NewGuid();
            var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "External Cashbook MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = glAccountId, CompanyId = companyId, Code = "IFMIS-CASH-01",
                    Name = "IFMIS cashbook mapped income", Type = GlAccountType.Income,
                    SubType = "REVENUE", Currency = "USD", CashFlowCategory = CashFlowCategory.Operating,
                    IsActive = true
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-IFMIS",
                    Name = "IFMIS Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                var budget = new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Cash, ClassificationBasis = "Cash",
                    EntityScope = "External Cashbook MDA", PeriodStart = periodStart, PeriodEnd = periodEnd,
                    AuthorityReference = "Appropriation Act 2026", ApprovedBy = approverId,
                    ApprovedAt = DateTime.UtcNow, CreatedBy = preparerId
                };
                budget.Lines.Add(new PublicSectorBudgetVersionLine
                {
                    Id = budgetLineId, CompanyId = companyId, BudgetVersionId = budgetVersionId,
                    FundCentreId = fundCentreId, GlAccountId = glAccountId, LineNumber = 1,
                    Description = "IFMIS cash receipts", ClassificationCode = "REV-IFMIS",
                    Amount = 1000m, CreatedBy = preparerId
                });
                seed.PublicSectorBudgetVersions.Add(budget);
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                    "ExternalCashbook", "IFMIS-CASH-01", "IFMIS",
                    null, true, periodStart, periodEnd, preparerId,
                    default, "IFMIS", "LEDGER-01", "IFMIS-CASH-01", "USD", true,
                    "Treasury Cashbook Officer", "Director of Finance",
                    "cashbook.owner@gov.example", null));

            var registration = await service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                "ExternalCashbook", "IFMIS-CASH-01", "IFMIS",
                null, true, periodStart, periodEnd, preparerId,
                default, "IFMIS", "LEDGER-01", "IFMIS-CASH-01", "USD", true,
                "Treasury Cashbook Officer", "Director of Finance",
                "cashbook.owner@gov.example", "AUTHORITY-LETTER-2026-014");

            Assert.Equal("PendingDocumentaryReview", registration.SourceOwnerAuthorityReviewStatus);
            await service.SubmitExpectedCashSourceAsync(companyId, registration.Id, preparerId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveExpectedCashSourceAsync(companyId, registration.Id, preparerId));

            var approved = await service.ApproveExpectedCashSourceAsync(companyId, registration.Id, approverId);
            Assert.Equal("Approved", approved.Status);
            Assert.Equal("DocumentaryEvidenceReviewed", approved.SourceOwnerAuthorityReviewStatus);
            Assert.Equal(approverId, approved.SourceOwnerAuthorityReviewedBy);
            Assert.NotNull(approved.SourceOwnerAuthorityReviewedAt);

            // The registration is immutable once approved.
            approved.ExternalAccountCode = "ALTERED-ACCOUNT";
            await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());

            // An approved registration alone cannot be submitted without authenticated source rows.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateCashSourceSubmissionAsync(companyId, registration.Id,
                    0, 0m, 0m, 0m, "USD", "Cashbook evidence", preparerId));

            // Restore the tracked registration after the deliberate immutability attempt.
            await ctx.Entry(approved).ReloadAsync();

            const string header = "ExternalTransactionId,TransactionDate,PostingDate,SourceDocumentReference,Description,Debit,Credit,Currency,ExternalAccountCode,ReversalIndicator,OriginalTransactionId";
            var originalBytes = Encoding.UTF8.GetBytes(header + "\n" +
                "TX-1,2026-01-02T00:00:00Z,2026-01-02T00:00:00Z,RCPT-1,Receipt,0,50,USD,IFMIS-CASH-01,false," + "\n" +
                "TX-2,2026-01-03T00:00:00Z,2026-01-03T00:00:00Z,PAY-1,Payment,20,0,USD,IFMIS-CASH-01,false,\n" +
                "TX-3,2026-01-04T00:00:00Z,2026-01-04T00:00:00Z,REV-TX-1,Reversal,50,0,USD,IFMIS-CASH-01,true,TX-1\n" +
                "TX-4,2026-01-05T00:00:00Z,2026-01-05T00:00:00Z,REV-TX-2,Reversal,0,20,USD,IFMIS-CASH-01,true,TX-2");
            var parsed = ExternalCashbookCsvParser.Parse(originalBytes, "USD", periodStart, periodEnd,
                70m, 70m, 100m, 100m, 4, true);
            var batchId = Guid.NewGuid();
            var reviewWorkflowId = Guid.NewGuid();
            var externalReceiptId = Guid.NewGuid();
            await using (var import = db.NewContext(companyId, Guid.NewGuid()))
            {
                import.WorkflowRequests.Add(new WorkflowRequest
                {
                    Id = reviewWorkflowId, CompanyId = companyId,
                    RequestType = "ExternalCashbookImportBatch", ReferenceId = batchId,
                    ReferenceTable = nameof(ExternalCashbookImportBatch), SubmittedBy = preparerId,
                    Amount = 90m, Status = WorkflowStatus.Approved, CreatedBy = preparerId
                });
                import.WorkflowApprovals.Add(new WorkflowApproval
                {
                    CompanyId = companyId, WorkflowRequestId = reviewWorkflowId, Tier = 1,
                    ApproverId = approverId, Approved = true,
                    Comments = "Independent source authentication", DecidedAt = DateTime.UtcNow,
                    CreatedBy = approverId
                });
                import.ExternalCashbookImportBatches.Add(new ExternalCashbookImportBatch
                {
                    Id = batchId, CompanyId = companyId, ExpectedCashSourceId = registration.Id,
                    ReviewWorkflowId = reviewWorkflowId,
                    SourceSystemCode = "IFMIS", SourceSystemName = "IFMIS",
                    SourceLedgerIdentifier = "LEDGER-01", SourceAccountCode = "IFMIS-CASH-01",
                    StatementReference = "IFMIS-2026-01", Currency = "USD",
                    CreditsIncreaseBalance = true, PeriodStart = periodStart, PeriodEnd = periodEnd,
                    OpeningBalance = 100m, ClosingBalance = 100m, TotalDebits = 70m, TotalCredits = 70m,
                    TransactionCount = 4, OriginalFileName = "ifmis-2026.csv", MediaType = "text/csv",
                    ParserVersion = "apex-ipsas24-cashbook-v1",
                    Sha256 = Convert.ToHexString(SHA256.HashData(originalBytes)).ToLowerInvariant(),
                    ByteLength = originalBytes.LongLength, OriginalBytes = originalBytes,
                    UploadedBy = preparerId, UploadedAt = DateTime.UtcNow,
                    IndependentEvidenceReference = "TREASURY-EMAIL-2026-001",
                    IndependentlyReviewedBy = approverId, IndependentlyReviewedAt = DateTime.UtcNow,
                    Status = ExternalCashbookImportStatus.Authenticated, CreatedBy = preparerId
                });
                import.ExternalCashbookImportedTransactions.AddRange(parsed.Transactions.Select(row =>
                    new ExternalCashbookImportedTransaction
                    {
                        Id = row.ExternalTransactionId == "TX-1" ? externalReceiptId : Guid.NewGuid(),
                        CompanyId = companyId, ImportBatchId = batchId,
                        ExternalTransactionId = row.ExternalTransactionId,
                        TransactionDate = row.TransactionDate, PostingDate = row.PostingDate,
                        SourceDocumentReference = row.SourceDocumentReference, Description = row.Description,
                        Debit = row.Debit, Credit = row.Credit, Currency = row.Currency,
                        ExternalAccountCode = row.ExternalAccountCode, IsReversal = row.IsReversal,
                        OriginalTransactionId = row.OriginalTransactionId, SourceLineNumber = row.SourceLineNumber,
                        TransactionFingerprint = row.TransactionFingerprint,
                        Status = ExternalCashbookTransactionStatus.Imported,
                        ExcludedBy = null, ExcludedAt = null, ExclusionReason = null,
                        CreatedBy = preparerId
                    }));
                await import.SaveChangesAsync();
            }

            var actual = await service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId,
                budgetLineId, PublicSectorBudgetActualEventKind.CashReceipt,
                PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction, externalReceiptId,
                new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
                CashFlowCategory.Operating, preparerId);
            Assert.Equal(50m, actual.SourceAmount);
            Assert.Equal("RCPT-1", actual.SourceReference);
            await service.SubmitBudgetExecutionActualAsync(companyId, actual.Id, preparerId);
            var certified = await service.CertifyBudgetExecutionActualAsync(companyId, actual.Id, actualCertifierId);
            Assert.Equal(PublicSectorBudgetActualStatus.Certified, certified.Status);

            var reversal = await ctx.ExternalCashbookImportedTransactions
                .SingleAsync(x => x.CompanyId == companyId && x.ExternalTransactionId == "TX-3");
            var reversalId = reversal.Id;

            // A reversal row cannot be captured as an ordinary positive cash actual.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId, budgetLineId,
                    PublicSectorBudgetActualEventKind.CashPayment,
                    PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction, reversalId,
                    new DateTime(2026, 1, 4, 0, 0, 0, DateTimeKind.Utc),
                    CashFlowCategory.Operating, preparerId));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBudgetExecutionActualReversalAsync(companyId, certified.Id,
                    "Reverse the external receipt without identifying its source reversal row.", Guid.NewGuid()));

            var receiptReversalInitiatorId = Guid.NewGuid();
            var receiptReversalCertifierId = Guid.NewGuid();
            var importedReceiptReversal = await ctx.ExternalCashbookImportedTransactions
                .SingleAsync(x => x.CompanyId == companyId && x.ExternalTransactionId == "TX-3");
            var importedPaymentReversal = await ctx.ExternalCashbookImportedTransactions
                .SingleAsync(x => x.CompanyId == companyId && x.ExternalTransactionId == "TX-4");

            // TX-4 reverses TX-2, so it must not be accepted as evidence for TX-1.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBudgetExecutionActualReversalAsync(companyId, certified.Id,
                    "Attempt to attach a reversal row for a different original transaction.",
                    receiptReversalInitiatorId, importedPaymentReversal.Id));

            var receiptSourceLinkedReversal = await service.CreateBudgetExecutionActualReversalAsync(
                companyId, certified.Id,
                "Reverse the receipt using its authenticated source cashbook reversal row.",
                receiptReversalInitiatorId, importedReceiptReversal.Id);
            Assert.Equal(certified.SourceRecordId, receiptSourceLinkedReversal.SourceRecordId);
            Assert.Equal(importedReceiptReversal.Id, receiptSourceLinkedReversal.ReversalSourceRecordId);
            await service.SubmitBudgetExecutionActualAsync(companyId, receiptSourceLinkedReversal.Id, receiptReversalInitiatorId);
            var certifiedReceiptReversal = await service.CertifyBudgetExecutionActualAsync(
                companyId, receiptSourceLinkedReversal.Id, receiptReversalCertifierId);
            Assert.Equal(PublicSectorBudgetActualStatus.Certified, certifiedReceiptReversal.Status);
            Assert.Equal(PublicSectorBudgetActualStatus.Reversed,
                (await ctx.PublicSectorBudgetExecutionActuals.SingleAsync(x => x.Id == certified.Id)).Status);

            // The second original cashbook transaction is captured as a payment actual.
            // TX-4 is its separately imported, exact opposite-leg reversal row.
            var paymentActual = await service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId,
                budgetLineId, PublicSectorBudgetActualEventKind.CashPayment,
                PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction,
                (await ctx.ExternalCashbookImportedTransactions.SingleAsync(x =>
                    x.CompanyId == companyId && x.ExternalTransactionId == "TX-2")).Id,
                new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc),
                CashFlowCategory.Operating, preparerId);
            await service.SubmitBudgetExecutionActualAsync(companyId, paymentActual.Id, preparerId);
            var certifiedPayment = await service.CertifyBudgetExecutionActualAsync(
                companyId, paymentActual.Id, actualCertifierId);
            Assert.Equal(PublicSectorBudgetActualStatus.Certified, certifiedPayment.Status);

            var importedReversal = importedPaymentReversal;
            var reversalInitiatorId = Guid.NewGuid();
            var reversalCertifierId = Guid.NewGuid();

            // The already-linked TX-3 reversal cannot be reused for TX-2.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBudgetExecutionActualReversalAsync(companyId, certifiedPayment.Id,
                    "Attempt to reuse a reversal row already linked to another actual.",
                    reversalInitiatorId, reversalId));

            var sourceLinkedReversal = await service.CreateBudgetExecutionActualReversalAsync(
                companyId, certifiedPayment.Id,
                "Reverse the payment using the authenticated source cashbook reversal row.",
                reversalInitiatorId, importedReversal.Id);
            Assert.Equal(certifiedPayment.SourceRecordId, sourceLinkedReversal.SourceRecordId);
            Assert.Equal(importedReversal.Id, sourceLinkedReversal.ReversalSourceRecordId);
            Assert.Equal(certifiedPayment.Id, sourceLinkedReversal.ReversalOfId);
            Assert.Equal(certifiedPayment.SourceDate, sourceLinkedReversal.SourceDate);
            await service.SubmitBudgetExecutionActualAsync(companyId, sourceLinkedReversal.Id, reversalInitiatorId);
            var certifiedSourceLinkedReversal = await service.CertifyBudgetExecutionActualAsync(
                companyId, sourceLinkedReversal.Id, reversalCertifierId);
            Assert.Equal(PublicSectorBudgetActualStatus.Certified, certifiedSourceLinkedReversal.Status);
            Assert.Equal(PublicSectorBudgetActualStatus.Reversed,
                (await ctx.PublicSectorBudgetExecutionActuals.SingleAsync(x => x.Id == certifiedPayment.Id)).Status);
            Assert.Equal(ExternalCashbookTransactionStatus.Imported, importedReversal.Status);

            var submission = await service.CreateCashSourceSubmissionAsync(companyId, registration.Id,
                4, 140m, 100m, 100m, "USD", "Authenticated IFMIS cashbook source controls", preparerId);
            Assert.Equal(4, submission.RecordCount);
            Assert.Equal(140m, submission.ControlTotal);
            Assert.Equal(100m, submission.OpeningBalance);
            Assert.Equal(100m, submission.ClosingBalance);

            await service.SubmitCashSourceSubmissionAsync(companyId, submission.Id, preparerId);
            await service.ReviewCashSourceSubmissionAsync(companyId, submission.Id, approverId,
                true, "Independent review of IFMIS source population controls.");

            var paymentSourceId = (await ctx.ExternalCashbookImportedTransactions.SingleAsync(x =>
                x.CompanyId == companyId && x.ExternalTransactionId == "TX-2")).Id;
            var recordPreparerId = Guid.NewGuid();
            await service.AddCashSourceReconciliationLineAsync(companyId, submission.Id,
                externalReceiptId, "RCPT-1", certified.Id, false, null, recordPreparerId);
            await service.AddCashSourceReconciliationLineAsync(companyId, submission.Id,
                paymentSourceId, "PAY-1", certifiedPayment.Id, false, null, recordPreparerId);
            await service.AddCashSourceReconciliationLineAsync(companyId, submission.Id,
                importedReceiptReversal.Id, "REV-TX-1", certifiedReceiptReversal.Id, false, null, recordPreparerId);
            await service.AddCashSourceReconciliationLineAsync(companyId, submission.Id,
                importedPaymentReversal.Id, "REV-TX-2", certifiedSourceLinkedReversal.Id, false, null, recordPreparerId);

            var recordSubmitterId = Guid.NewGuid();
            await service.SubmitCashSourceRecordReconciliationAsync(companyId, submission.Id, recordSubmitterId);
            var recordReviewerId = Guid.NewGuid();
            var reviewedSubmission = await service.ReviewCashSourceRecordReconciliationAsync(
                companyId, submission.Id, recordReviewerId, true,
                "All original and reversal rows independently reconciled to their certified actuals.");
            Assert.Equal("Reviewed", reviewedSubmission.RecordLevelStatus);
        }

        [PostgresFact]
        public async Task Expected_cash_source_register_requires_independent_approval_and_is_immutable()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var preparerId = Guid.NewGuid();
            var approverId = Guid.NewGuid();
            var budgetVersionId = Guid.NewGuid();
            var bankAccountId = Guid.NewGuid();
            var bankGlId = Guid.NewGuid();
            var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Expected Source MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = bankGlId, CompanyId = companyId, Code = "1000", Name = "Operating Bank",
                    Type = GlAccountType.Asset, SubType = "BANK", Currency = "USD",
                    CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
                });
                seed.BankAccounts.Add(new BankAccount
                {
                    Id = bankAccountId, CompanyId = companyId, Name = "Operating account",
                    AccountNo = "BANK-OPERATING-01", BankName = "Test Bank",
                    Currency = "USD", GlAccountId = bankGlId
                });
                seed.BankStatementImportBatches.Add(ZeroActivityStatement(
                    companyId, bankAccountId, "BANK-OPERATING-01", periodStart, periodEnd,
                    1000m, preparerId, Guid.NewGuid(), Guid.NewGuid(), "BANK-STATEMENT-2026"));
                seed.PublicSectorBudgetVersions.Add(new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Cash, ClassificationBasis = "Cash economic classification",
                    EntityScope = "Expected Source MDA", PeriodStart = periodStart, PeriodEnd = periodEnd,
                    AuthorityReference = "Appropriation Act 2026", ApprovedBy = approverId,
                    ApprovedAt = DateTime.UtcNow, CreatedBy = preparerId
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var source = await service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                "BankAccount", "BANK-OPERATING-01", "Operating account", bankAccountId.ToString(),
                true, periodStart, periodEnd, preparerId);
            Assert.Equal("Draft", source.Status);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveExpectedCashSourceAsync(companyId, source.Id, preparerId));
            await service.SubmitExpectedCashSourceAsync(companyId, source.Id, preparerId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveExpectedCashSourceAsync(companyId, source.Id, preparerId));

            var approved = await service.ApproveExpectedCashSourceAsync(companyId, source.Id, approverId);
            Assert.Equal("Approved", approved.Status);
            Assert.Equal(approverId, approved.ApprovedBy);
            Assert.NotNull(approved.ApprovedAt);

            var register = await service.GetExpectedCashSourcesAsync(companyId, budgetVersionId);
            Assert.Single(register);
            Assert.Equal("BANK-OPERATING-01", register[0].SourceCode);

            // This source has no activity in the period. Its zero control total is only accepted
            // after the separate record-level reconciliation is independently reviewed.
            var submission = await service.CreateCashSourceSubmissionAsync(companyId, approved.Id,
                0, 0m, 1000m, 1000m, "USD", "Bank statement and reconciliation pack", preparerId);
            Assert.Equal("Draft", submission.Status);
            await service.SubmitCashSourceSubmissionAsync(companyId, submission.Id, preparerId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReviewCashSourceSubmissionAsync(companyId, submission.Id, preparerId, true, null));
            var reviewed = await service.ReviewCashSourceSubmissionAsync(companyId, submission.Id,
                approverId, true, "Statement control totals agreed.");
            Assert.Equal("Reviewed", reviewed.Status);
            Assert.Equal(approverId, reviewed.ReviewedBy);

            var reconciliationPreparerId = Guid.NewGuid();
            var reconciliationReviewerId = Guid.NewGuid();
            var submittedReconciliation = await service.SubmitCashSourceRecordReconciliationAsync(
                companyId, submission.Id, reconciliationPreparerId);
            Assert.Equal("PendingReview", submittedReconciliation.RecordLevelStatus);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReviewCashSourceRecordReconciliationAsync(companyId, submission.Id,
                    reconciliationPreparerId, true, null));
            var reviewedReconciliation = await service.ReviewCashSourceRecordReconciliationAsync(
                companyId, submission.Id, reconciliationReviewerId, true, "Zero source records confirmed against the reviewed bank statement.");
            Assert.Equal("Reviewed", reviewedReconciliation.RecordLevelStatus);
            Assert.Equal(reconciliationReviewerId, reviewedReconciliation.RecordLevelReviewedBy);

            var registerAttestation = await service.CreateExpectedCashSourceRegisterAttestationAsync(
                companyId, budgetVersionId, 1, "Expected Source MDA",
                "Signed management bank-account inventory", preparerId);
            Assert.Equal("Draft", registerAttestation.Status);
            await service.SubmitExpectedCashSourceRegisterAttestationAsync(companyId, registerAttestation.Id, preparerId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReviewExpectedCashSourceRegisterAttestationAsync(companyId, registerAttestation.Id,
                    preparerId, true, null));
            var registerCertified = await service.ReviewExpectedCashSourceRegisterAttestationAsync(
                companyId, registerAttestation.Id, Guid.NewGuid(), true,
                "Register completeness independently checked against the signed inventory.");
            Assert.Equal("Certified", registerCertified.Status);
            Assert.NotNull(registerCertified.CertifiedAt);

            // EF guards reject mutations in the application unit of work; direct SQL must also
            // be rejected by the PostgreSQL trigger.
            reviewed.ControlTotal = 999999m;
            await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());

            await using var immutableContext = db.NewContext(companyId, Guid.NewGuid());
            var immutableSource = await immutableContext.PublicSectorExpectedCashSources.SingleAsync(x => x.Id == approved.Id);
            immutableSource.SourceName = "Silently altered account";
            await Assert.ThrowsAsync<InvalidOperationException>(() => immutableContext.SaveChangesAsync());

            await using var directSqlContext = db.NewContext(companyId, Guid.NewGuid());
            await Assert.ThrowsAsync<PostgresException>(() => directSqlContext.Database.ExecuteSqlRawAsync(
                "UPDATE \"PublicSectorExpectedCashSources\" SET \"SourceName\" = 'Direct SQL tampering' WHERE \"Id\" = {0}",
                approved.Id));

            await using var frozenContext = db.NewContext(companyId, Guid.NewGuid());
            // Bypass application validation to exercise the database trigger itself:
            // a certified completeness attestation must prevent direct inserts too.
            frozenContext.PublicSectorExpectedCashSources.Add(new PublicSectorExpectedCashSource
            {
                CompanyId = companyId, BudgetVersionId = budgetVersionId,
                SourceKind = "BankAccount", SourceCode = "BANK-SECONDARY-01",
                SourceName = "Secondary account", SourceIdentifier = approved.SourceIdentifier,
                IsRequired = true, EffectiveFrom = periodStart, EffectiveTo = periodEnd,
                Status = "Draft", CreatedBy = preparerId
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => frozenContext.SaveChangesAsync());
        }

        [PostgresFact]
        public async Task Ipsas24_cash_actual_translates_foreign_currency_with_immutable_rate_provenance()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var accountId = Guid.NewGuid();
            var bankAccountId = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var journalId = Guid.NewGuid();
            var transactionId = Guid.NewGuid();
            var budgetVersionId = Guid.NewGuid();
            var budgetLineId = Guid.NewGuid();
            var preparerId = Guid.NewGuid();
            var certifierId = Guid.NewGuid();
            var effectiveDate = new DateTime(2026, 6, 30, 0, 0, 0, DateTimeKind.Utc);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "IPSAS FX Cash MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-FX",
                    Name = "FX Vote", Level = FundCentreLevel.Vote, FinancialYear = 2026
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = accountId, CompanyId = companyId, Code = "5102",
                    Name = "Foreign Currency Operating Expenditure",
                    Type = GlAccountType.Expense, SubType = "EC-FX",
                    Currency = "USD", CashFlowCategory = CashFlowCategory.Operating
                });
                seed.BankAccounts.Add(new BankAccount
                {
                    Id = bankAccountId, CompanyId = companyId, Name = "ZWG Operating Bank",
                    AccountNo = "FX-TEST-001", BankName = "Test Bank",
                    Currency = "ZWG", GlAccountId = accountId
                });
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 6,
                    StartDate = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
                    EndDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                    Status = PeriodStatus.Open
                });
                seed.JournalEntries.Add(new JournalEntry
                {
                    Id = journalId, CompanyId = companyId, EntryNo = "JE-IPSAS24-FX",
                    Description = "Foreign currency cash execution", EntryDate = effectiveDate,
                    PeriodId = periodId, Source = JournalSource.Bank, Status = JournalStatus.Posted
                });
                seed.BankTransactions.Add(new BankTransaction
                {
                    Id = transactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                    TransactionDate = effectiveDate, Description = "Foreign currency supplier payment",
                    Debit = 500m, Credit = 0m, Reference = "ZWG-BANK-001",
                    IsReconciled = true, JournalEntryId = journalId
                });
                seed.JournalLines.Add(new JournalLine
                {
                    JournalEntryId = journalId, GlAccountId = accountId, FundCentreId = fundCentreId,
                    Debit = 500m, Credit = 0m, Currency = "ZWG", ExchangeRate = 0.02m,
                    BaseDebit = 10m, BaseCredit = 0m
                });
                seed.ExchangeRates.Add(new ExchangeRate
                {
                    CompanyId = companyId, FromCurrency = "ZWG", ToCurrency = "USD",
                    RateDate = effectiveDate, Rate = 0.02m, IsManualOverride = false,
                    RateSource = "RBZ published rate", SourceReference = "RBZ-DAILY-2026-06-30",
                    CreatedBy = preparerId
                });
                var version = new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Cash, ClassificationBasis = "MDA cash classification",
                    EntityScope = "IPSAS FX Cash MDA",
                    PeriodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    PeriodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    AuthorityReference = "Appropriation Act 2026", ApprovedBy = certifierId,
                    ApprovedAt = DateTime.UtcNow, CreatedBy = preparerId
                };
                version.Lines.Add(new PublicSectorBudgetVersionLine
                {
                    Id = budgetLineId, CompanyId = companyId, BudgetVersionId = budgetVersionId,
                    FundCentreId = fundCentreId, GlAccountId = accountId, LineNumber = 1,
                    Description = "Foreign currency operating expenditure",
                    ClassificationCode = "EC-FX", Amount = 100m, CreatedBy = preparerId
                });
                seed.PublicSectorBudgetVersions.Add(version);
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId,
                    budgetLineId, PublicSectorBudgetActualEventKind.CashPayment,
                    PublicSectorBudgetActualSourceKind.BankTransaction, transactionId,
                    effectiveDate, CashFlowCategory.Operating, preparerId));

            var rate = await ctx.ExchangeRates.SingleAsync(x =>
                x.CompanyId == companyId && x.FromCurrency == "ZWG" && x.ToCurrency == "USD");
            rate.ApprovedBy = certifierId;
            rate.ApprovedAt = DateTime.UtcNow;
            await ctx.SaveChangesAsync();

            var actual = await service.CreateBudgetExecutionActualAsync(companyId, budgetVersionId,
                budgetLineId, PublicSectorBudgetActualEventKind.CashPayment,
                PublicSectorBudgetActualSourceKind.BankTransaction, transactionId,
                effectiveDate, CashFlowCategory.Operating, preparerId);

            Assert.Equal(500m, actual.SourceAmount);
            Assert.Equal(10m, actual.Amount);
            Assert.Equal(0.02m, actual.ExchangeRateToBudgetCurrency);
            Assert.Equal(effectiveDate.Date, actual.ExchangeRateDate!.Value.Date);
            Assert.Equal("RBZ published rate", actual.ExchangeRateSource);
            Assert.Equal("RBZ-DAILY-2026-06-30", actual.ExchangeRateSourceReference);
            Assert.False(actual.ExchangeRateIsInverse);
            Assert.Equal(certifierId, actual.ExchangeRateApprovedBy);
            Assert.NotNull(actual.ExchangeRateApprovedAt);

            await service.SubmitBudgetExecutionActualAsync(companyId, actual.Id, preparerId);
            await service.CertifyBudgetExecutionActualAsync(companyId, actual.Id, certifierId);
            Assert.True(await service.IsCertifiedCashActualSourceValidAsync(companyId, actual, default));

            rate.Rate = 0.03m;
            await ctx.SaveChangesAsync();
            Assert.False(await service.IsCertifiedCashActualSourceValidAsync(companyId, actual, default));
        }

        [PostgresFact]
        public async Task Ipsas24_ar_ap_opening_and_closing_balances_must_reconcile_to_gl_control_accounts()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var openingPeriodId = Guid.NewGuid();
            var arControlId = Guid.NewGuid();
            var apControlId = Guid.NewGuid();
            var revenueId = Guid.NewGuid();
            var expenseId = Guid.NewGuid();
            var customerId = Guid.NewGuid();
            var supplierId = Guid.NewGuid();
            var arOpeningJournalId = Guid.NewGuid();
            var arClosingJournalId = Guid.NewGuid();
            var apOpeningJournalId = Guid.NewGuid();
            var apClosingJournalId = Guid.NewGuid();
            var arLateJournalId = Guid.NewGuid();
            var apLateJournalId = Guid.NewGuid();
            var budgetVersionId = Guid.NewGuid();
            var preparerId = Guid.NewGuid();
            var sourceReviewerId = Guid.NewGuid();
            var periodStart = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "IPSAS AR AP Control MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.AccountingPeriods.AddRange(
                    new AccountingPeriod
                    {
                        Id = openingPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 1,
                        StartDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                        EndDate = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
                        Status = PeriodStatus.Open
                    },
                    new AccountingPeriod
                    {
                        Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 6,
                        StartDate = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
                        EndDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                        Status = PeriodStatus.Open
                    });
                seed.GlAccounts.AddRange(
                    new GlAccount
                    {
                        Id = arControlId, CompanyId = companyId, Code = "1200",
                        Name = "Trade Receivables Control", Type = GlAccountType.Asset,
                        Currency = "USD", SubType = "AR-CONTROL"
                    },
                    new GlAccount
                    {
                        Id = apControlId, CompanyId = companyId, Code = "2100",
                        Name = "Trade Payables Control", Type = GlAccountType.Liability,
                        Currency = "USD", SubType = "AP-CONTROL"
                    },
                    new GlAccount
                    {
                        Id = revenueId, CompanyId = companyId, Code = "4100",
                        Name = "Service Revenue", Type = GlAccountType.Income,
                        Currency = "USD", SubType = "REV"
                    },
                    new GlAccount
                    {
                        Id = expenseId, CompanyId = companyId, Code = "5100",
                        Name = "Operating Expense", Type = GlAccountType.Expense,
                        Currency = "USD", SubType = "EXP"
                    });
                seed.Customers.Add(new Customer
                {
                    Id = customerId, CompanyId = companyId, Code = "C-AR-01",
                    Name = "AR Control Customer", Currency = "USD", ArAccountId = arControlId
                });
                seed.Suppliers.Add(new Supplier
                {
                    Id = supplierId, CompanyId = companyId, Code = "S-AP-01",
                    Name = "AP Control Supplier", Currency = "USD", ApAccountId = apControlId
                });
                seed.JournalEntries.AddRange(
                    new JournalEntry
                    {
                        Id = arOpeningJournalId, CompanyId = companyId, EntryNo = "JE-AR-OPEN",
                        Description = "Opening AR invoice", EntryDate = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc),
                        PeriodId = openingPeriodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
                    },
                    new JournalEntry
                    {
                        Id = arClosingJournalId, CompanyId = companyId, EntryNo = "JE-AR-CLOSE",
                        Description = "In-period AR invoice", EntryDate = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc),
                        PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
                    },
                    new JournalEntry
                    {
                        Id = apOpeningJournalId, CompanyId = companyId, EntryNo = "JE-AP-OPEN",
                        Description = "Opening AP invoice", EntryDate = new DateTime(2026, 1, 12, 0, 0, 0, DateTimeKind.Utc),
                        PeriodId = openingPeriodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
                    },
                    new JournalEntry
                    {
                        Id = apClosingJournalId, CompanyId = companyId, EntryNo = "JE-AP-CLOSE",
                        Description = "In-period AP invoice", EntryDate = new DateTime(2026, 6, 20, 0, 0, 0, DateTimeKind.Utc),
                        PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
                    });
                seed.JournalLines.AddRange(
                    new JournalLine { JournalEntryId = arOpeningJournalId, GlAccountId = arControlId, Debit = 100m, Credit = 0m, Currency = "USD" },
                    new JournalLine { JournalEntryId = arOpeningJournalId, GlAccountId = revenueId, Debit = 0m, Credit = 100m, Currency = "USD" },
                    new JournalLine { JournalEntryId = arClosingJournalId, GlAccountId = arControlId, Debit = 50m, Credit = 0m, Currency = "USD" },
                    new JournalLine { JournalEntryId = arClosingJournalId, GlAccountId = revenueId, Debit = 0m, Credit = 50m, Currency = "USD" },
                    new JournalLine { JournalEntryId = apOpeningJournalId, GlAccountId = expenseId, Debit = 60m, Credit = 0m, Currency = "USD" },
                    new JournalLine { JournalEntryId = apOpeningJournalId, GlAccountId = apControlId, Debit = 0m, Credit = 60m, Currency = "USD" },
                    new JournalLine { JournalEntryId = apClosingJournalId, GlAccountId = expenseId, Debit = 30m, Credit = 0m, Currency = "USD" },
                    new JournalLine { JournalEntryId = apClosingJournalId, GlAccountId = apControlId, Debit = 0m, Credit = 30m, Currency = "USD" });
                seed.ArInvoices.AddRange(
                    new ArInvoice
                    {
                        CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-OPEN",
                        InvoiceDate = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc),
                        DueDate = new DateTime(2026, 2, 9, 0, 0, 0, DateTimeKind.Utc),
                        Currency = "USD", Total = 100m, Outstanding = 100m,
                        Status = InvoiceStatus.Posted, JournalEntryId = arOpeningJournalId
                    },
                    new ArInvoice
                    {
                        CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-CLOSE",
                        InvoiceDate = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc),
                        DueDate = new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc),
                        Currency = "USD", Total = 50m, Outstanding = 50m,
                        Status = InvoiceStatus.Posted, JournalEntryId = arClosingJournalId
                    });
                seed.ApInvoices.AddRange(
                    new ApInvoice
                    {
                        CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-OPEN",
                        InvoiceDate = new DateTime(2026, 1, 12, 0, 0, 0, DateTimeKind.Utc),
                        DueDate = new DateTime(2026, 2, 11, 0, 0, 0, DateTimeKind.Utc),
                        Currency = "USD", Total = 60m, Outstanding = 60m,
                        Status = InvoiceStatus.Posted, JournalEntryId = apOpeningJournalId
                    },
                    new ApInvoice
                    {
                        CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-CLOSE",
                        InvoiceDate = new DateTime(2026, 6, 20, 0, 0, 0, DateTimeKind.Utc),
                        DueDate = new DateTime(2026, 7, 20, 0, 0, 0, DateTimeKind.Utc),
                        Currency = "USD", Total = 30m, Outstanding = 30m,
                        Status = InvoiceStatus.Posted, JournalEntryId = apClosingJournalId
                    });
                seed.PublicSectorBudgetVersions.Add(new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Cash, ClassificationBasis = "MDA cash classification",
                    EntityScope = "IPSAS AR AP Control MDA", PeriodStart = periodStart, PeriodEnd = periodEnd,
                    AuthorityReference = "Appropriation Act 2026", ApprovedBy = Guid.NewGuid(),
                    ApprovedAt = DateTime.UtcNow, CreatedBy = preparerId
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var arExpected = await service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                "ReceivablesControl", "AR-CONTROL", "Trade receivables control account",
                arControlId.ToString(), true, periodStart, periodEnd, preparerId);
            var apExpected = await service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                "PayablesControl", "AP-CONTROL", "Trade payables control account",
                apControlId.ToString(), true, periodStart, periodEnd, preparerId);
            foreach (var expected in new[] { arExpected, apExpected })
            {
                await service.SubmitExpectedCashSourceAsync(companyId, expected.Id, preparerId);
                await service.ApproveExpectedCashSourceAsync(companyId, expected.Id, sourceReviewerId);
            }

            var arSubmission = await service.CreateCashSourceSubmissionAsync(companyId, arExpected.Id,
                0, 0m, 100m, 150m, "USD", "AR control account opening and closing trial-balance workpaper", preparerId);
            var apSubmission = await service.CreateCashSourceSubmissionAsync(companyId, apExpected.Id,
                0, 0m, 60m, 90m, "USD", "AP control account opening and closing trial-balance workpaper", preparerId);
            await service.SubmitCashSourceSubmissionAsync(companyId, arSubmission.Id, preparerId);
            await service.SubmitCashSourceSubmissionAsync(companyId, apSubmission.Id, preparerId);

            ctx.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = arLateJournalId, CompanyId = companyId, EntryNo = "JE-AR-LATE",
                    Description = "Late AR control adjustment", EntryDate = new DateTime(2026, 6, 25, 0, 0, 0, DateTimeKind.Utc),
                    PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = apLateJournalId, CompanyId = companyId, EntryNo = "JE-AP-LATE",
                    Description = "Late AP control adjustment", EntryDate = new DateTime(2026, 6, 26, 0, 0, 0, DateTimeKind.Utc),
                    PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
                });
            ctx.JournalLines.AddRange(
                new JournalLine { JournalEntryId = arLateJournalId, GlAccountId = arControlId, Debit = 5m, Credit = 0m, Currency = "USD" },
                new JournalLine { JournalEntryId = arLateJournalId, GlAccountId = revenueId, Debit = 0m, Credit = 5m, Currency = "USD" },
                new JournalLine { JournalEntryId = apLateJournalId, GlAccountId = expenseId, Debit = 5m, Credit = 0m, Currency = "USD" },
                new JournalLine { JournalEntryId = apLateJournalId, GlAccountId = apControlId, Debit = 0m, Credit = 5m, Currency = "USD" });
            await ctx.SaveChangesAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReviewCashSourceSubmissionAsync(companyId, arSubmission.Id, sourceReviewerId,
                    true, "AR control balances independently reviewed."));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReviewCashSourceSubmissionAsync(companyId, apSubmission.Id, sourceReviewerId,
                    true, "AP control balances independently reviewed."));
        }
        [PostgresFact]
        public async Task Ipsas24_statement_issue_requires_three_independent_stages_and_stable_snapshot()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var accountId = Guid.NewGuid();
            var budgetVersionId = Guid.NewGuid();
            var budgetLineId = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var preparerId = Guid.NewGuid();
            var reviewerId = Guid.NewGuid();
            var approverId = Guid.NewGuid();
            var publisherId = Guid.NewGuid();
            var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Statement Issue MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-ISSUE",
                    Name = "Statement Issue Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 100m
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = accountId, CompanyId = companyId, Code = "6100",
                    Name = "Operating expense", SubType = "EC-01",
                    Type = GlAccountType.Expense, Currency = "USD", IsActive = true
                });
                seed.PublicSectorBudgetVersions.Add(new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Accrual, ClassificationBasis = "IPSAS accrual",
                    EntityScope = "Statement Issue MDA", PeriodStart = periodStart, PeriodEnd = periodEnd,
                    AuthorityReference = "Appropriation Act 2026", ApprovedBy = reviewerId,
                    ApprovedAt = DateTime.UtcNow
                });
                seed.PublicSectorBudgetVersionLines.Add(new PublicSectorBudgetVersionLine
                {
                    Id = budgetLineId, CompanyId = companyId, BudgetVersionId = budgetVersionId,
                    FundCentreId = fundCentreId, GlAccountId = accountId, LineNumber = 1,
                    Description = "Operating expense", ClassificationCode = "EC-01", Amount = 100m,
                    NoteReference = "Note 1"
                });
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 6,
                    StartDate = new DateTime(2026, 6, 1), EndDate = new DateTime(2026, 7, 1),
                    Status = PeriodStatus.Open
                });
                var journal = new JournalEntry
                {
                    CompanyId = companyId, EntryNo = "JE-IPSAS24-ISSUE",
                    Description = "Actual expenditure for statement issue",
                    EntryDate = new DateTime(2026, 6, 30), PeriodId = periodId,
                    Source = JournalSource.Manual, Status = JournalStatus.Posted
                };
                seed.JournalEntries.Add(journal);
                seed.JournalLines.Add(new JournalLine
                {
                    JournalEntryId = journal.Id, GlAccountId = accountId, FundCentreId = fundCentreId,
                    Debit = 100m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                    BaseDebit = 100m, BaseCredit = 0m
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var audit = new AuditService(ctx);
            var cashFlow = new CashFlowStatementService(ctx, new ReportingService(ctx));
            var publicSector = new PublicSectorService(ctx, audit, cashFlow);
            var controller = new PublicSectorController(ctx, publicSector, null!, null!, null!, null!, cashFlow, audit);
            void SetActor(Guid actorId)
            {
                var http = new DefaultHttpContext();
                http.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("company_id", companyId.ToString()),
                    new Claim("sub", actorId.ToString())
                }, "integration-test"));
                controller.ControllerContext = new ControllerContext { HttpContext = http };
            }

            var readyReport = await publicSector.GetBudgetComparisonAsync(companyId, 2026);
            Assert.True(readyReport.ComparableActualsAvailable, readyReport.ComparabilityMessage);
            Assert.True(readyReport.VarianceExplanationsComplete);
            Assert.True(readyReport.OriginalToFinalExplanationsComplete);
            Assert.True(readyReport.FinancialStatementReconciliation.Complete);

            SetActor(preparerId);
            var create = await controller.CreateBudgetStatementIssue(new CreateBudgetStatementIssueRequest(
                2026, null, null, null, "Entity-approved financial reporting template", "2026.1",
                "IPSAS24-ISSUE-2026-001"), default);
            var draft = Assert.IsType<BudgetStatementIssueDocument>(Assert.IsType<OkObjectResult>(create).Value);
            Assert.Equal("Draft", draft.Status);
            Assert.Equal(64, draft.SnapshotSha256.Length);
            Assert.Equal(preparerId, draft.PreparedBy);

            SetActor(preparerId);
            var selfReview = await controller.ReviewBudgetStatementIssue(draft.Id,
                new ReviewBudgetStatementIssueRequest("Treasury template verification ref", "Reviewed template."), default);
            Assert.IsType<BadRequestObjectResult>(selfReview);

            SetActor(reviewerId);
            var reviewed = Assert.IsType<BudgetStatementIssueDocument>(Assert.IsType<OkObjectResult>(
                await controller.ReviewBudgetStatementIssue(draft.Id,
                    new ReviewBudgetStatementIssueRequest("Treasury circular / template verification ref",
                        "Verified the supplied template reference and statement presentation."), default)).Value);
            Assert.Equal("Reviewed", reviewed.Status);
            Assert.Equal("IndependentlyVerified", reviewed.TemplateReferenceStatus);
            Assert.Equal(draft.SnapshotSha256, reviewed.SnapshotSha256);

            SetActor(reviewerId);
            var selfApproval = await controller.ApproveBudgetStatementIssue(draft.Id,
                new ApproveBudgetStatementIssueRequest("Approval minute 01", "Approved."), default);
            Assert.IsType<BadRequestObjectResult>(selfApproval);

            SetActor(approverId);
            var approved = Assert.IsType<BudgetStatementIssueDocument>(Assert.IsType<OkObjectResult>(
                await controller.ApproveBudgetStatementIssue(draft.Id,
                    new ApproveBudgetStatementIssueRequest("Approval minute 02",
                        "Approved for issue after independent review."), default)).Value);
            Assert.Equal("Approved", approved.Status);
            Assert.Equal(draft.SnapshotSha256, approved.SnapshotSha256);

            SetActor(approverId);
            var selfPublish = await controller.PublishBudgetStatementIssue(draft.Id,
                new PublishBudgetStatementIssueRequest("Publication register 01", "Issued."), default);
            Assert.IsType<BadRequestObjectResult>(selfPublish);

            SetActor(publisherId);
            var issued = Assert.IsType<BudgetStatementIssueDocument>(Assert.IsType<OkObjectResult>(
                await controller.PublishBudgetStatementIssue(draft.Id,
                    new PublishBudgetStatementIssueRequest("Publication register 02",
                        "Published to the entity's approved reporting repository."), default)).Value);
            Assert.Equal("Issued", issued.Status);
            Assert.Equal(preparerId, issued.PreparedBy);
            Assert.Equal(reviewerId, issued.ReviewedBy);
            Assert.Equal(approverId, issued.ApprovedBy);
            Assert.Equal(publisherId, issued.IssuedBy);
            Assert.Equal("Treasury circular / template verification ref", issued.TemplateVerificationReference);
            Assert.Equal("Approval minute 02", issued.ApprovalReference);
            Assert.Equal("Publication register 02", issued.PublicationReference);
            Assert.Equal(draft.SnapshotJson, issued.SnapshotJson);
            Assert.Equal(draft.SnapshotSha256, issued.SnapshotSha256);
        }

        [PostgresFact]
        public async Task External_cashbook_source_registration_requires_independent_owner_authority_review()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var preparerId = Guid.NewGuid();
            var reviewerId = Guid.NewGuid();
            var budgetVersionId = Guid.NewGuid();
            var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "External Cashbook Source Owner Test",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.PublicSectorBudgetVersions.Add(new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Cash, ClassificationBasis = "Cash economic classification",
                    EntityScope = "External Cashbook Test Entity", PeriodStart = periodStart, PeriodEnd = periodEnd,
                    AuthorityReference = "Appropriation Act 2026", ApprovedBy = reviewerId,
                    ApprovedAt = DateTime.UtcNow, CreatedBy = preparerId
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                    "ExternalCashbook", "CASH-01", "General Ledger Cashbook", null,
                    true, periodStart, periodEnd, preparerId,
                    externalSourceSystemCode: "ERP-GL",
                    externalLedgerIdentifier: "LEDGER-01",
                    externalAccountCode: "CASH-01",
                    externalCurrency: "USD",
                    externalCreditsIncreaseBalance: true,
                    sourceOwnerName: "Finance Director",
                    sourceOwnerRole: "Delegated source owner",
                    sourceOwnerWorkContact: "finance.director@example.invalid",
                    sourceOwnerAuthorityEvidenceReference: null));

            var source = await service.CreateExpectedCashSourceAsync(companyId, budgetVersionId,
                "ExternalCashbook", "CASH-01", "General Ledger Cashbook", null,
                true, periodStart, periodEnd, preparerId,
                externalSourceSystemCode: "ERP-GL",
                externalLedgerIdentifier: "LEDGER-01",
                externalAccountCode: "CASH-01",
                externalCurrency: "USD",
                externalCreditsIncreaseBalance: true,
                sourceOwnerName: "Finance Director",
                sourceOwnerRole: "Delegated source owner",
                sourceOwnerWorkContact: "finance.director@example.invalid",
                sourceOwnerAuthorityEvidenceReference: "Signed delegation instrument REF-001");

            Assert.Equal("Draft", source.Status);
            Assert.Equal("PendingDocumentaryReview", source.SourceOwnerAuthorityReviewStatus);
            Assert.Null(source.SourceOwnerAuthorityReviewedBy);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveExpectedCashSourceAsync(companyId, source.Id, reviewerId));

            await service.SubmitExpectedCashSourceAsync(companyId, source.Id, preparerId);
            var approved = await service.ApproveExpectedCashSourceAsync(companyId, source.Id, reviewerId);

            Assert.Equal("Approved", approved.Status);
            Assert.Equal("DocumentaryEvidenceReviewed", approved.SourceOwnerAuthorityReviewStatus);
            Assert.Equal(reviewerId, approved.SourceOwnerAuthorityReviewedBy);
            Assert.NotNull(approved.SourceOwnerAuthorityReviewedAt);
            Assert.Equal("ERP-GL", approved.ExternalSourceSystemCode);
            Assert.Equal("LEDGER-01", approved.ExternalLedgerIdentifier);
            Assert.Equal("CASH-01", approved.ExternalAccountCode);
            Assert.Equal("USD", approved.ExternalCurrency);
            Assert.True(approved.ExternalCreditsIncreaseBalance);
        }

        [PostgresFact]
        public async Task Tender_award_cancellation_is_independent_immutable_idempotent_and_blocks_downstream_processing()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var tenderId = Guid.NewGuid();
            var winningVendorId = Guid.NewGuid();
            var winningBidId = Guid.NewGuid();
            var awardMakerId = Guid.NewGuid();
            var cancellationReviewerId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Award Cancellation Control Test",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.TenderNotices.Add(new TenderNotice
                {
                    Id = tenderId, CompanyId = companyId, TenderNo = "AC-2026-001",
                    Title = "Award cancellation control", SubmissionDeadline = DateTime.UtcNow.AddDays(-5),
                    Status = TenderStatus.Awarded, AwardedVendorId = winningVendorId,
                    AwardJustification = "Initial approved decision"
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var calendar = new ZimbabweProcurementCalendarService(ctx);
            var lifecycle = new ProcurementLifecycleService(ctx, calendar);
            var award = await lifecycle.RecordTenderAwardFinalisedAsync(companyId, tenderId,
                winningBidId, winningVendorId, Guid.NewGuid(), "Initial approved decision",
                awardMakerId);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.CancelTenderAwardAsync(companyId, tenderId,
                    "Material evaluation error", "AUTHORITY-CANCEL-001",
                    awardMakerId, "award-cancel-001"));

            var cancelled = await lifecycle.CancelTenderAwardAsync(companyId, tenderId,
                "Material evaluation error", "AUTHORITY-CANCEL-001",
                cancellationReviewerId, "award-cancel-001");
            Assert.Equal("TenderAwardCancelled", cancelled.EventType);
            Assert.NotEqual(award.ActorId, cancelled.ActorId);
            var persistedTender = await ctx.TenderNotices.SingleAsync(x => x.Id == tenderId);
            Assert.Equal(TenderStatus.Cancelled, persistedTender.Status);
            Assert.Equal(winningVendorId, persistedTender.AwardedVendorId);

            var cancellationAuditCount = await ctx.AuditLogs.CountAsync(x =>
                x.CompanyId == companyId && x.EntityId == tenderId &&
                x.Action == "Procurement.TenderAwardCancelled");
            var retry = await lifecycle.CancelTenderAwardAsync(companyId, tenderId,
                "Material evaluation error", "AUTHORITY-CANCEL-001",
                cancellationReviewerId, "award-cancel-001");
            Assert.Equal(cancelled.Id, retry.Id);
            Assert.Equal(cancellationAuditCount, await ctx.AuditLogs.CountAsync(x =>
                x.CompanyId == companyId && x.EntityId == tenderId &&
                x.Action == "Procurement.TenderAwardCancelled"));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.CancelTenderAwardAsync(companyId, tenderId,
                    "Changed cancellation reason", "AUTHORITY-CANCEL-001",
                    cancellationReviewerId, "award-cancel-001"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.CancelTenderAwardAsync(companyId, tenderId,
                    "Second cancellation", "AUTHORITY-CANCEL-002",
                    cancellationReviewerId, "award-cancel-002"));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.IssueProposedAwardNoticeAsync(companyId, tenderId, winningBidId,
                    "NOTICE-AC-001",
                    new[] { new ProposedAwardRecipient(winningVendorId,
                        "supplier@example.invalid", "DELIVERY-AC-001", "Delivered") },
                    cancellationReviewerId, "award-cancel-notice-blocked"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.RecordAwardPublicationAsync(companyId, tenderId,
                    DateTime.UtcNow, "Official Gazette", "PUB-AC-001", "PUB-EVIDENCE-001",
                    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                    null, true, DateTime.UtcNow.AddMinutes(1), "AUTHORITY-AC-001",
                    "AUTHORITY-EVIDENCE-001", cancellationReviewerId, "award-cancel-publication-blocked"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.RecordContractDraftAsync(companyId, tenderId, winningBidId,
                    "CONTRACT-AC-001", 1,
                    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                    1000m, "USD", new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31),
                    100m, cancellationReviewerId, "award-cancel-contract-blocked"));

            var events = await lifecycle.GetEventsAsync(companyId, tenderId);
            Assert.Equal(2, events.Count);
            Assert.Equal("TenderAwardFinalised", events[0].EventType);
            Assert.Equal("TenderAwardCancelled", events[1].EventType);
            Assert.Equal(events[0].EventHash, events[1].PreviousEventHash);
        }

        [PostgresFact]
        public async Task Proposed_award_notice_requires_delivery_to_every_eligible_bidder_and_starts_a_hash_chained_standstill()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var tenantId = Guid.NewGuid();
            var makerId = Guid.NewGuid();
            var reviewerId = Guid.NewGuid();
            var winningVendorId = Guid.NewGuid();
            var otherVendorId = Guid.NewGuid();
            var tenderId = Guid.NewGuid();
            var winningBidId = Guid.NewGuid();
            var contractFundCentreId = Guid.NewGuid();
            var contractPurchaseOrderId = Guid.NewGuid();
            var contractCommitmentId = Guid.NewGuid();
            var secondContractPurchaseOrderId = Guid.NewGuid();
            var secondContractCommitmentId = Guid.NewGuid();
            var thirdContractPurchaseOrderId = Guid.NewGuid();
            var thirdContractCommitmentId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid(), tenantId))
            {
                seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Standstill Test Tenant" });
                seed.Companies.Add(new Company
                {
                    Id = companyId, TenantId = tenantId, Name = "Standstill Test MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Vendors.AddRange(
                    new Vendor { Id = winningVendorId, CompanyId = companyId, Code = "ST-001",
                        Name = "Winning Supplier", IsApproved = true,
                        TaxClearanceValidTo = DateTime.UtcNow.AddDays(60), RegistrationValidTo = DateTime.UtcNow.AddDays(60) },
                    new Vendor { Id = otherVendorId, CompanyId = companyId, Code = "ST-002",
                        Name = "Unsuccessful Supplier", IsApproved = true,
                        TaxClearanceValidTo = DateTime.UtcNow.AddDays(60), RegistrationValidTo = DateTime.UtcNow.AddDays(60) });
                seed.TenderNotices.Add(new TenderNotice
                {
                    Id = tenderId, CompanyId = companyId, TenderNo = "ST-2026-001",
                    Title = "Standstill acceptance test", SubmissionDeadline = DateTime.UtcNow.AddDays(-10),
                    Status = TenderStatus.Awarded, AwardedVendorId = winningVendorId,
                    AwardJustification = "Approved highest-ranked bid"
                });
                seed.TenderBids.AddRange(
                    new TenderBid { Id = winningBidId, CompanyId = companyId, TenderNoticeId = tenderId,
                        VendorId = winningVendorId, PriceAmount = 1000m, TotalScore = 90m },
                    new TenderBid { CompanyId = companyId, TenderNoticeId = tenderId,
                        VendorId = otherVendorId, PriceAmount = 1100m, TotalScore = 80m });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = contractFundCentreId, CompanyId = companyId, Code = "ST-LINK-VOTE",
                    Name = "Contract linkage vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2027, AppropriationAmount = 5000m
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = contractPurchaseOrderId, CompanyId = companyId, VendorId = winningVendorId,
                    PoNo = "ST-LINK-PO-001", IssueDate = new DateTime(2027, 1, 1),
                    Status = PurchaseOrderStatus.Approved, Total = 700m, Currency = "USD",
                    FundCentreId = contractFundCentreId
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = secondContractPurchaseOrderId, CompanyId = companyId, VendorId = winningVendorId,
                    PoNo = "ST-LINK-PO-002", IssueDate = new DateTime(2027, 1, 1),
                    Status = PurchaseOrderStatus.Approved, Total = 400m, Currency = "USD",
                    FundCentreId = contractFundCentreId
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = thirdContractPurchaseOrderId, CompanyId = companyId, VendorId = winningVendorId,
                    PoNo = "ST-LINK-PO-003", IssueDate = new DateTime(2027, 1, 1),
                    Status = PurchaseOrderStatus.Approved, Total = 100m, Currency = "USD",
                    FundCentreId = contractFundCentreId
                });
                seed.Commitments.AddRange(
                    new Commitment
                    {
                        Id = contractCommitmentId, CompanyId = companyId,
                        FundCentreId = contractFundCentreId, PurchaseOrderId = contractPurchaseOrderId,
                        Amount = 700m, RealisedAmount = 0m, Status = CommitmentStatus.Active,
                        CommittedDate = new DateTime(2027, 1, 1)
                    },
                    new Commitment
                    {
                        Id = secondContractCommitmentId, CompanyId = companyId,
                        FundCentreId = contractFundCentreId, PurchaseOrderId = secondContractPurchaseOrderId,
                        Amount = 400m, RealisedAmount = 0m, Status = CommitmentStatus.Active,
                        CommittedDate = new DateTime(2027, 1, 1)
                    },
                    new Commitment
                    {
                        Id = thirdContractCommitmentId, CompanyId = companyId,
                        FundCentreId = contractFundCentreId, PurchaseOrderId = thirdContractPurchaseOrderId,
                        Amount = 100m, RealisedAmount = 0m, Status = CommitmentStatus.Active,
                        CommittedDate = new DateTime(2027, 1, 1)
                    });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid(), tenantId);
            var calendar = new ZimbabweProcurementCalendarService(ctx);
            await calendar.Create2026DraftAsync(companyId, makerId);
            await calendar.ApproveAsync(companyId, 2026, 1, reviewerId);
            var lifecycle = new ProcurementLifecycleService(ctx, calendar,
                utcNow: () => new DateTime(2026, 12, 2, 18, 0, 0, DateTimeKind.Utc));
            var awardAtUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
            await lifecycle.RecordTenderAwardFinalisedAsync(companyId, tenderId, winningBidId,
                winningVendorId, Guid.NewGuid(), "Approved highest-ranked bid", makerId,
                occurredAtUtc: awardAtUtc);
            var incompleteRecipients = new[]
            {
                new ProposedAwardRecipient(winningVendorId, "winning@example.invalid",
                    "DELIVERY-WIN-001", "Delivered")
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.IssueProposedAwardNoticeAsync(companyId, tenderId, winningBidId,
                    "NOTICE-ST-001", incompleteRecipients, makerId, "standstill-test-incomplete"));

            var recipients = new[]
            {
                new ProposedAwardRecipient(winningVendorId, "winning@example.invalid",
                    "DELIVERY-WIN-001", "Delivered"),
                new ProposedAwardRecipient(otherVendorId, "unsuccessful@example.invalid",
                    "DELIVERY-UNSUCCESSFUL-001", "Delivered")
            };
            var issued = await lifecycle.IssueProposedAwardNoticeAsync(companyId, tenderId,
                winningBidId, "NOTICE-ST-001", recipients, makerId, "standstill-test-001");

            Assert.Equal(14, issued.MinimumWorkingDays);
            Assert.Equal(2, issued.RecipientCount);
            Assert.Equal(new DateOnly(2026, 12, 23), issued.MinimumStandstillExpiryDate);
            Assert.Contains(issued.CalendarVersions, x => x.Year == 2026 && x.Version == 1);

            var retry = await lifecycle.IssueProposedAwardNoticeAsync(companyId, tenderId,
                winningBidId, "NOTICE-ST-001", recipients, makerId, "standstill-test-001");
            Assert.Equal(issued.NoticeEventId, retry.NoticeEventId);
            Assert.Equal(issued.StandstillEventId, retry.StandstillEventId);

            var alteredRecipients = new[]
            {
                new ProposedAwardRecipient(winningVendorId, "changed-winning@example.invalid",
                    "DELIVERY-WIN-001", "Delivered"),
                recipients[1]
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.IssueProposedAwardNoticeAsync(companyId, tenderId, winningBidId,
                    "NOTICE-ST-001", alteredRecipients, makerId, "standstill-test-001"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.IssueProposedAwardNoticeAsync(companyId, tenderId, winningBidId,
                    "NOTICE-ST-002", recipients, makerId, "standstill-test-002"));

            var requestReceivedAt = new DateTime(2026, 12, 2, 18, 30, 0, DateTimeKind.Utc);
            var requestEvent = await lifecycle.RecordInformationRequestAsync(companyId, tenderId,
                otherVendorId, "INFO-REQ-001", requestReceivedAt, "INCOMING-REQUEST-001",
                makerId, "information-request-001");
            var requestRetry = await lifecycle.RecordInformationRequestAsync(companyId, tenderId,
                otherVendorId, "INFO-REQ-001", requestReceivedAt, "INCOMING-REQUEST-001",
                makerId, "information-request-001");
            Assert.Equal(requestEvent.Id, requestRetry.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.DetermineInformationRequestEffectAsync(companyId, tenderId,
                    requestEvent.Id, true, "Request is within the statutory period.",
                    "LEGAL-REVIEW-001", makerId, "information-determination-self"));
            var determination = await lifecycle.DetermineInformationRequestEffectAsync(companyId, tenderId,
                requestEvent.Id, true, "Request is within the statutory period.",
                "LEGAL-REVIEW-001", reviewerId, "information-determination-001");
            var determinationRetry = await lifecycle.DetermineInformationRequestEffectAsync(companyId, tenderId,
                requestEvent.Id, true, "Request is within the statutory period.",
                "LEGAL-REVIEW-001", reviewerId, "information-determination-001");
            Assert.Equal(determination.Id, determinationRetry.Id);
            Assert.Equal("StandstillInformationRequestDetermined", determination.EventType);
            var responseSuppliedAt = new DateTime(2026, 12, 2, 19, 0, 0, DateTimeKind.Utc);
            var response = await lifecycle.RecordInformationResponseSuppliedAsync(companyId, tenderId,
                requestEvent.Id, responseSuppliedAt, "RESPONSE-001", "OUTGOING-RESPONSE-001",
                makerId, "information-response-001");
            var responseRetry = await lifecycle.RecordInformationResponseSuppliedAsync(companyId, tenderId,
                requestEvent.Id, responseSuppliedAt, "RESPONSE-001", "OUTGOING-RESPONSE-001",
                makerId, "information-response-001");
            Assert.Equal(response.Id, responseRetry.Id);
            Assert.Equal("StandstillInformationResponseSupplied", response.EventType);

            var standstillStatus = await lifecycle.GetStandstillStatusAsync(companyId, tenderId);
            Assert.Equal(new DateOnly(2026, 12, 23), standstillStatus.MinimumExpiryDate);
            Assert.Equal(standstillStatus.MinimumExpiryDate, standstillStatus.EffectiveExpiryDate);
            Assert.Equal(1, standstillStatus.InformationRequestCount);
            Assert.Equal(0, standstillStatus.UnresolvedDeterminationCount);
            Assert.Equal(0, standstillStatus.UnansweredExtendingRequestCount);
            Assert.False(standstillStatus.StandstillPeriodExpired);
            Assert.NotEmpty(standstillStatus.Blockers);

            var challengeEvent = await lifecycle.RecordChallengeAsync(companyId, tenderId,
                otherVendorId, "CHALLENGE-001", new DateTime(2026, 12, 2, 18, 3, 0, DateTimeKind.Utc),
                "Challenge to the proposed award evaluation.", "CHALLENGE-FILING-001",
                makerId, "challenge-filed-001");
            var pendingChallengeStatus = await lifecycle.GetStandstillStatusAsync(companyId, tenderId);
            Assert.Equal(1, pendingChallengeStatus.UnresolvedChallengeDeterminationCount);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.DetermineChallengeEffectAsync(companyId, tenderId, challengeEvent.Id,
                    true, "Interim suspension applies.", "AUTHORITY-ORDER-001",
                    makerId, "challenge-determination-self"));
            var challengeDetermination = await lifecycle.DetermineChallengeEffectAsync(companyId, tenderId,
                challengeEvent.Id, true, "Interim suspension applies.",
                "AUTHORITY-ORDER-001", reviewerId, "challenge-determination-001");
            Assert.Equal("ProcurementChallengeDetermined", challengeDetermination.EventType);
            var activeHoldStatus = await lifecycle.GetStandstillStatusAsync(companyId, tenderId);
            Assert.Equal(1, activeHoldStatus.ActiveChallengeHoldCount);
            var liftedHold = await lifecycle.LiftChallengeHoldAsync(companyId, tenderId,
                challengeEvent.Id, "Competent authority has lifted the interim suspension.",
                "AUTHORITY-LIFT-001", makerId, "challenge-hold-lifted-001");
            Assert.Equal("ProcurementChallengeHoldLifted", liftedHold.EventType);
            var finalStandstillStatus = await lifecycle.GetStandstillStatusAsync(companyId, tenderId);
            Assert.Equal(1, finalStandstillStatus.ChallengeCount);
            Assert.Equal(0, finalStandstillStatus.UnresolvedChallengeDeterminationCount);
            Assert.Equal(0, finalStandstillStatus.ActiveChallengeHoldCount);

            var contractDraft = await lifecycle.RecordContractDraftAsync(companyId, tenderId,
                winningBidId, "CONTRACT-2026-001", 1,
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                1000m, "USD", new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31),
                100m, makerId, "contract-draft-001");
            Assert.Equal("ProcurementContractDraftRecorded", contractDraft.EventType);
            var contractDraftRetry = await lifecycle.RecordContractDraftAsync(companyId, tenderId,
                winningBidId, "CONTRACT-2026-001", 1,
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                1000m, "USD", new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31),
                100m, makerId, "contract-draft-001");
            Assert.Equal(contractDraft.Id, contractDraftRetry.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.VerifyPerformanceSecurityAsync(companyId, tenderId, contractDraft.Id,
                    "Bank Guarantee", "BG-001", "Test Bank", 100m, "USD",
                    new DateOnly(2027, 12, 31), "BG-EVIDENCE-001", makerId,
                    "performance-security-self"));
            var security = await lifecycle.VerifyPerformanceSecurityAsync(companyId, tenderId,
                contractDraft.Id, "Bank Guarantee", "BG-001", "Test Bank", 100m, "USD",
                new DateOnly(2027, 12, 31), "BG-EVIDENCE-001", reviewerId,
                "performance-security-verified-001");
            Assert.Equal("PerformanceSecurityVerified", security.EventType);
            using (var securityPayload = System.Text.Json.JsonDocument.Parse(security.PayloadJson))
            {
                Assert.Equal("ManualEvidenceAttestation",
                    securityPayload.RootElement.GetProperty("verificationMode").GetString());
                Assert.Equal("NotIndependentlyConfirmed",
                    securityPayload.RootElement.GetProperty("issuerVerificationStatus").GetString());
            }
            var securityRetry = await lifecycle.VerifyPerformanceSecurityAsync(companyId, tenderId,
                contractDraft.Id, "Bank Guarantee", "BG-001", "Test Bank", 100m, "USD",
                new DateOnly(2027, 12, 31), "BG-EVIDENCE-001", reviewerId,
                "performance-security-verified-001");
            Assert.Equal(security.Id, securityRetry.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.VerifyPerformanceSecurityAsync(companyId, tenderId, contractDraft.Id,
                    "Bank Guarantee", "BG-002", "Test Bank", 100m, "USD",
                    new DateOnly(2027, 12, 31), "BG-EVIDENCE-002", reviewerId,
                    "performance-security-verified-002"));

            var issuerVerifierId = Guid.NewGuid();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.RecordPerformanceSecurityIssuerVerificationAsync(companyId, tenderId,
                    contractDraft.Id, "BG-001", "Test Bank", "Telephone", "Bank officer",
                    "CALL-LOG-001", reviewerId, "issuer-confirmation-self"));
            var issuerConfirmation = await lifecycle.RecordPerformanceSecurityIssuerVerificationAsync(
                companyId, tenderId, contractDraft.Id, "BG-001", "Test Bank", "Telephone",
                "Bank officer", "CALL-LOG-001", issuerVerifierId, "issuer-confirmation-001");
            Assert.Equal("PerformanceSecurityIssuerVerificationAttested", issuerConfirmation.EventType);
            using (var issuerPayload = System.Text.Json.JsonDocument.Parse(issuerConfirmation.PayloadJson))
            {
                Assert.Equal("ManualIssuerContactAttestation",
                    issuerPayload.RootElement.GetProperty("verificationMode").GetString());
                Assert.Equal("ManuallyConfirmedByAuthorisedOfficer",
                    issuerPayload.RootElement.GetProperty("issuerVerificationStatus").GetString());
            }
            var issuerConfirmationRetry = await lifecycle.RecordPerformanceSecurityIssuerVerificationAsync(
                companyId, tenderId, contractDraft.Id, "BG-001", "Test Bank", "Telephone",
                "Bank officer", "CALL-LOG-001", issuerVerifierId, "issuer-confirmation-001");
            Assert.Equal(issuerConfirmation.Id, issuerConfirmationRetry.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.RecordPerformanceSecurityIssuerVerificationAsync(companyId, tenderId,
                    contractDraft.Id, "BG-002", "Test Bank", "Telephone", "Bank officer",
                    "CALL-LOG-002", Guid.NewGuid(), "issuer-confirmation-conflict"));

            async Task AssertContractExecutionBlockedForVendorAsync(string key, string expectedMessage)
            {
                await using var validationContext = db.NewContext(companyId, Guid.NewGuid(), tenantId);
                var validationService = new ProcurementLifecycleService(validationContext,
                    new ZimbabweProcurementCalendarService(validationContext),
                    utcNow: () => new DateTime(2027, 1, 2, 0, 0, 0, DateTimeKind.Utc));
                var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    validationService.ExecuteContractAsync(companyId, tenderId, contractDraft.Id,
                        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                        "SIGNED-CONTRACT-001", "Authorised Signatory", "Accounting Officer",
                        "SIGNATORY-AUTHORITY-001", Guid.NewGuid(), key));
                Assert.Contains(expectedMessage, failure.Message);
            }

            var contractVendor = await ctx.Vendors.SingleAsync(x => x.Id == winningVendorId);
            contractVendor.IsApproved = false;
            await ctx.SaveChangesAsync();
            await AssertContractExecutionBlockedForVendorAsync(
                "contract-vendor-revoked", "approval is no longer valid");
            contractVendor.IsApproved = true;
            contractVendor.IsBlacklisted = true;
            await ctx.SaveChangesAsync();
            await AssertContractExecutionBlockedForVendorAsync(
                "contract-vendor-blacklisted", "vendor is blacklisted");
            contractVendor.IsBlacklisted = false;
            contractVendor.TaxClearanceValidTo = DateTime.UtcNow.AddDays(-1);
            await ctx.SaveChangesAsync();
            await AssertContractExecutionBlockedForVendorAsync(
                "contract-vendor-tax-expired", "tax-clearance certificate has expired");
            contractVendor.TaxClearanceValidTo = DateTime.UtcNow.AddDays(60);
            contractVendor.RegistrationValidTo = DateTime.UtcNow.AddDays(-1);
            await ctx.SaveChangesAsync();
            await AssertContractExecutionBlockedForVendorAsync(
                "contract-vendor-registration-expired", "company registration has expired");
            contractVendor.RegistrationValidTo = DateTime.UtcNow.AddDays(60);
            await ctx.SaveChangesAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.ExecuteContractAsync(companyId, tenderId, contractDraft.Id,
                    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                    "SIGNED-CONTRACT-001", "Authorised Signatory", "Accounting Officer",
                    "SIGNATORY-AUTHORITY-001", Guid.NewGuid(), "contract-execute-blocked-001"));

            var executionActorId = Guid.NewGuid();
            await using var executionContext1 = db.NewContext(companyId, executionActorId, tenantId);
            await using var executionContext2 = db.NewContext(companyId, executionActorId, tenantId);
            var executionService1 = new ProcurementLifecycleService(executionContext1,
                new ZimbabweProcurementCalendarService(executionContext1),
                utcNow: () => new DateTime(2027, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            var executionService2 = new ProcurementLifecycleService(executionContext2,
                new ZimbabweProcurementCalendarService(executionContext2),
                utcNow: () => new DateTime(2027, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            async Task<ProcurementLifecycleEvent> Execute(ProcurementLifecycleService service) =>
                await service.ExecuteContractAsync(companyId, tenderId, contractDraft.Id,
                    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                    "SIGNED-CONTRACT-001", "Authorised Signatory", "Accounting Officer",
                    "SIGNATORY-AUTHORITY-001", executionActorId, "contract-execute-001");
            var concurrentExecutions = await Task.WhenAll(
                Execute(executionService1), Execute(executionService2));
            var executedContract = concurrentExecutions[0];
            Assert.Equal("ProcurementContractExecuted", executedContract.EventType);
            Assert.Equal(executedContract.Id, concurrentExecutions[1].Id);
            var executionRetry = await executionService1.ExecuteContractAsync(companyId, tenderId,
                contractDraft.Id, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                "SIGNED-CONTRACT-001", "Authorised Signatory", "Accounting Officer",
                "SIGNATORY-AUTHORITY-001", executionActorId, "contract-execute-001");
            Assert.Equal(executedContract.Id, executionRetry.Id);

            var publicationService = new ProcurementLifecycleService(ctx, calendar,
                utcNow: () => new DateTime(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc));
            var publicationActorId = Guid.NewGuid();
            var publicationAt = new DateTime(2027, 1, 2, 8, 0, 0, DateTimeKind.Utc);
            var authorityCopyAt = new DateTime(2027, 1, 2, 9, 0, 0, DateTimeKind.Utc);
            var publication = await publicationService.RecordAwardPublicationAsync(companyId, tenderId,
                publicationAt, "Gazette", "GAZETTE-AWARD-001", "GAZETTE-PDF-EVIDENCE-001",
                "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                "https://example.invalid/award/001", true, authorityCopyAt,
                "PRAZ-SUBMISSION-001", "PRAZ-TRANSMISSION-EVIDENCE-001",
                publicationActorId, "award-publication-001");
            Assert.Equal("ProcurementAwardPublicationRecorded", publication.EventType);
            var publicationRetry = await publicationService.RecordAwardPublicationAsync(companyId, tenderId,
                publicationAt, "Gazette", "GAZETTE-AWARD-001", "GAZETTE-PDF-EVIDENCE-001",
                "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                "https://example.invalid/award/001", true, authorityCopyAt,
                "PRAZ-SUBMISSION-001", "PRAZ-TRANSMISSION-EVIDENCE-001",
                publicationActorId, "award-publication-001");
            Assert.Equal(publication.Id, publicationRetry.Id);
            var publicationReviewerId = Guid.NewGuid();
            var publicationReview = await publicationService.ReviewAwardPublicationAsync(companyId, tenderId,
                publication.Id, true, "Publication and Authority-copy evidence checked.",
                "INDEPENDENT-REVIEW-AUTHORITY-001", publicationReviewerId, "award-publication-review-001");
            Assert.Equal("ProcurementAwardPublicationReviewed", publicationReview.EventType);
            var publicationReviewRetry = await publicationService.ReviewAwardPublicationAsync(companyId, tenderId,
                publication.Id, true, "Publication and Authority-copy evidence checked.",
                "INDEPENDENT-REVIEW-AUTHORITY-001", publicationReviewerId, "award-publication-review-001");
            Assert.Equal(publicationReview.Id, publicationReviewRetry.Id);
            var publicationStatus = await publicationService.GetAwardPublicationStatusAsync(companyId, tenderId);
            Assert.Equal(new DateOnly(2026, 12, 1), publicationStatus.AwardDateZimbabwe);
            Assert.Equal(new DateOnly(2027, 1, 1), publicationStatus.PublicationDueDate);
            Assert.True(publicationStatus.IsComplete);
            Assert.True(publicationStatus.IsLate);
            Assert.False(publicationStatus.IsOverdue);

            // Correction submission and independent determination are separate authenticated actions.
            var correctionActorId = Guid.NewGuid();
            var correctionReviewerId = Guid.NewGuid();
            var correction = await publicationService.SubmitAwardPublicationCorrectionAsync(companyId, tenderId,
                publication.Id, new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc),
                "Official Gazette", "GAZETTE-AWARD-001-CORRECTED",
                "GAZETTE-PDF-CORRECTED-EVIDENCE-001",
                "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                "https://example.invalid/award/001/corrected", true,
                new DateTime(2027, 1, 2, 11, 0, 0, DateTimeKind.Utc),
                "PRAZ-SUBMISSION-001-CORRECTED", "PRAZ-TRANSMISSION-CORRECTED-001",
                "Corrected publication reference and authenticated content digest.",
                "AUTHORITY-CORRECTION-APPROVAL-001",
                correctionActorId, "award-publication-correction-001");
            Assert.Equal("ProcurementAwardPublicationCorrectionProposed", correction.EventType);
            var correctionRetry = await publicationService.SubmitAwardPublicationCorrectionAsync(companyId, tenderId,
                publication.Id, new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc),
                "Official Gazette", "GAZETTE-AWARD-001-CORRECTED",
                "GAZETTE-PDF-CORRECTED-EVIDENCE-001",
                "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                "https://example.invalid/award/001/corrected", true,
                new DateTime(2027, 1, 2, 11, 0, 0, DateTimeKind.Utc),
                "PRAZ-SUBMISSION-001-CORRECTED", "PRAZ-TRANSMISSION-CORRECTED-001",
                "Corrected publication reference and authenticated content digest.",
                "AUTHORITY-CORRECTION-APPROVAL-001",
                correctionActorId, "award-publication-correction-001");
            Assert.Equal(correction.Id, correctionRetry.Id);
            var pendingCorrectionStatus = await publicationService.GetAwardPublicationStatusAsync(companyId, tenderId);
            Assert.True(pendingCorrectionStatus.IsComplete);
            Assert.True(pendingCorrectionStatus.IsLate);
            Assert.True(pendingCorrectionStatus.PublicationRecorded);
            Assert.True(pendingCorrectionStatus.ReviewAccepted);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ReviewAwardPublicationCorrectionAsync(companyId, tenderId,
                    correction.Id, true, "Submitter cannot approve own correction.",
                    "INDEPENDENT-CORRECTION-REVIEW-001", correctionActorId,
                    "award-publication-correction-review-self"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ReviewAwardPublicationCorrectionAsync(companyId, tenderId,
                    correction.Id, true, "Prior publication reviewer cannot approve the correction.",
                    "INDEPENDENT-CORRECTION-REVIEW-001", publicationReviewerId,
                    "award-publication-correction-review-prior-reviewer"));
            var correctionReview = await publicationService.ReviewAwardPublicationCorrectionAsync(companyId, tenderId,
                correction.Id, true, "Corrected evidence independently checked and accepted.",
                "INDEPENDENT-CORRECTION-REVIEW-001", correctionReviewerId,
                "award-publication-correction-review-001");
            Assert.Equal("ProcurementAwardPublicationCorrectionReviewed", correctionReview.EventType);
            var correctionReviewRetry = await publicationService.ReviewAwardPublicationCorrectionAsync(companyId, tenderId,
                correction.Id, true, "Corrected evidence independently checked and accepted.",
                "INDEPENDENT-CORRECTION-REVIEW-001", correctionReviewerId,
                "award-publication-correction-review-001");
            Assert.Equal(correctionReview.Id, correctionReviewRetry.Id);
            var correctedStatus = await publicationService.GetAwardPublicationStatusAsync(companyId, tenderId);
            Assert.True(correctedStatus.IsComplete);
            Assert.True(correctedStatus.PublicationRecorded);
            Assert.True(correctedStatus.IndependentlyReviewed);
            Assert.True(correctedStatus.ReviewAccepted);
            Assert.Equal(2, await ctx.ProcurementLifecycleEvents.CountAsync(x =>
                x.CompanyId == companyId && x.TenderNoticeId == tenderId &&
                (x.EventType == "ProcurementAwardPublicationRecorded" ||
                 x.EventType == "ProcurementAwardPublicationCorrectionProposed")));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.SubmitAwardPublicationCorrectionAsync(companyId, tenderId, publication.Id,
                    new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc),
                    "Official Gazette", "GAZETTE-AWARD-001-ALTERED",
                    "GAZETTE-PDF-CORRECTED-EVIDENCE-002",
                    "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd",
                    null, true, new DateTime(2027, 1, 2, 11, 0, 0, DateTimeKind.Utc),
                    "PRAZ-SUBMISSION-ALTERED", "PRAZ-TRANSMISSION-ALTERED",
                    "Attempt to supersede a non-current publication record.",
                    "AUTHORITY-CORRECTION-APPROVAL-002",
                    Guid.NewGuid(), "award-publication-correction-002"));

            var firstMonitoringRun = await publicationService.MonitorAwardPublicationDeadlinesAsync(
                companyId, new DateTime(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc));
            Assert.Equal(1, firstMonitoringRun.Raised);
            Assert.Equal(1, firstMonitoringRun.Late);
            Assert.Equal(0, firstMonitoringRun.Overdue);
            var repeatedMonitoringRun = await publicationService.MonitorAwardPublicationDeadlinesAsync(
                companyId, new DateTime(2027, 1, 3, 12, 0, 0, DateTimeKind.Utc));
            Assert.Equal(0, repeatedMonitoringRun.Raised);
            Assert.Equal(1, repeatedMonitoringRun.AlreadyTracked);
            var publicationException = await ctx.ControlExceptions.SingleAsync(x =>
                x.CompanyId == companyId && x.DetectorCode == "PROCUREMENT_AWARD_PUBLICATION_LATE");
            Assert.Equal("High", publicationException.Severity);
            Assert.Equal(tenderId, publicationException.SourceId);

            var amendmentProposerId = Guid.NewGuid();
            var amendmentReviewerId = Guid.NewGuid();
            var amendmentExecutorId = Guid.NewGuid();
            var amendmentProposal = await publicationService.ProposeContractAmendmentAsync(companyId, tenderId,
                executedContract.Id, "AMEND-2027-001", "Approved scope and term extension",
                "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                1100m, new DateOnly(2028, 12, 31), "AMENDMENT-APPROVAL-AUTHORITY-001",
                "PERFORMANCE-SECURITY-REVALIDATION-001", amendmentProposerId, "contract-amendment-001");
            Assert.Equal("ProcurementContractAmendmentProposed", amendmentProposal.EventType);
            var amendmentProposalRetry = await publicationService.ProposeContractAmendmentAsync(companyId, tenderId,
                executedContract.Id, "AMEND-2027-001", "Approved scope and term extension",
                "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                1100m, new DateOnly(2028, 12, 31), "AMENDMENT-APPROVAL-AUTHORITY-001",
                "PERFORMANCE-SECURITY-REVALIDATION-001", amendmentProposerId, "contract-amendment-001");
            Assert.Equal(amendmentProposal.Id, amendmentProposalRetry.Id);

            var amendmentReview = await publicationService.ReviewContractAmendmentAsync(companyId, tenderId,
                amendmentProposal.Id, true, "Independent approval evidence checked.",
                "AMENDMENT-REVIEW-AUTHORITY-001", amendmentReviewerId, "contract-amendment-review-001");
            Assert.Equal("ProcurementContractAmendmentReviewed", amendmentReview.EventType);
            var amendmentReviewRetry = await publicationService.ReviewContractAmendmentAsync(companyId, tenderId,
                amendmentProposal.Id, true, "Independent approval evidence checked.",
                "AMENDMENT-REVIEW-AUTHORITY-001", amendmentReviewerId, "contract-amendment-review-001");
            Assert.Equal(amendmentReview.Id, amendmentReviewRetry.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ReviewContractAmendmentAsync(companyId, tenderId,
                    amendmentProposal.Id, true, "Independent approval evidence checked.",
                    "AMENDMENT-REVIEW-AUTHORITY-001", Guid.NewGuid(), "contract-amendment-review-001"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ReviewContractAmendmentAsync(companyId, tenderId,
                    amendmentProposal.Id, false, "Changed decision on retry.",
                    "AMENDMENT-REVIEW-AUTHORITY-001", amendmentReviewerId, "contract-amendment-review-001"));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ExecuteContractAmendmentAsync(companyId, tenderId, amendmentProposal.Id,
                    "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                    "SIGNED-AMENDMENT-001", "Authorised Signatory", "Accounting Officer",
                    "AMENDMENT-SIGNATORY-AUTHORITY-001", amendmentReviewerId, "contract-amendment-execute-blocked"));
            var amendmentExecution = await publicationService.ExecuteContractAmendmentAsync(companyId, tenderId,
                amendmentProposal.Id, "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                "SIGNED-AMENDMENT-001", "Authorised Signatory", "Accounting Officer",
                "AMENDMENT-SIGNATORY-AUTHORITY-001", amendmentExecutorId, "contract-amendment-execute-001");
            Assert.Equal("ProcurementContractAmendmentExecuted", amendmentExecution.EventType);
            var amendmentExecutionRetry = await publicationService.ExecuteContractAmendmentAsync(companyId, tenderId,
                amendmentProposal.Id, "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                "SIGNED-AMENDMENT-001", "Authorised Signatory", "Accounting Officer",
                "AMENDMENT-SIGNATORY-AUTHORITY-001", amendmentExecutorId, "contract-amendment-execute-001");
            Assert.Equal(amendmentExecution.Id, amendmentExecutionRetry.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ExecuteContractAmendmentAsync(companyId, tenderId, amendmentProposal.Id,
                    "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                    "SIGNED-AMENDMENT-001", "Authorised Signatory", "Accounting Officer",
                    "AMENDMENT-SIGNATORY-AUTHORITY-001", Guid.NewGuid(), "contract-amendment-execute-001"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ExecuteContractAmendmentAsync(companyId, tenderId, amendmentProposal.Id,
                    "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                    "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd", "Authorised Signatory", "Accounting Officer",
                    "AMENDMENT-SIGNATORY-AUTHORITY-001", amendmentExecutorId, "contract-amendment-execute-001"));
            var amendmentProposalLateRetry = await publicationService.ProposeContractAmendmentAsync(companyId, tenderId,
                executedContract.Id, "AMEND-2027-001", "Approved scope and term extension",
                "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                1100m, new DateOnly(2028, 12, 31), "AMENDMENT-APPROVAL-AUTHORITY-001",
                "PERFORMANCE-SECURITY-REVALIDATION-001", amendmentProposerId, "contract-amendment-001");
            Assert.Equal(amendmentProposal.Id, amendmentProposalLateRetry.Id);

            var linkProposerId = Guid.NewGuid();
            var linkReviewerId = Guid.NewGuid();
            var linkProposal = await publicationService.ProposeContractPurchaseOrderLinkAsync(
                companyId, tenderId, executedContract.Id, contractPurchaseOrderId,
                "PO-LINK-AUTHORITY-001", linkProposerId, "contract-po-link-001");
            Assert.Equal("ProcurementContractPurchaseOrderLinkProposed", linkProposal.EventType);
            var linkProposalRetry = await publicationService.ProposeContractPurchaseOrderLinkAsync(
                companyId, tenderId, executedContract.Id, contractPurchaseOrderId,
                "PO-LINK-AUTHORITY-001", linkProposerId, "contract-po-link-001");
            Assert.Equal(linkProposal.Id, linkProposalRetry.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ReviewContractPurchaseOrderLinkAsync(companyId, tenderId,
                    linkProposal.Id, true, "Approved", "PO-LINK-REVIEW-AUTHORITY-001",
                    linkProposerId, "contract-po-link-review-self"));
            var linkReview = await publicationService.ReviewContractPurchaseOrderLinkAsync(
                companyId, tenderId, linkProposal.Id, true,
                "The executed amendment, approved PO, vendor, fund centre and active commitment reconcile.",
                "PO-LINK-REVIEW-AUTHORITY-001", linkReviewerId, "contract-po-link-review-001");
            Assert.Equal("ProcurementContractPurchaseOrderLinkReviewed", linkReview.EventType);
            var linkReviewRetry = await publicationService.ReviewContractPurchaseOrderLinkAsync(
                companyId, tenderId, linkProposal.Id, true,
                "The executed amendment, approved PO, vendor, fund centre and active commitment reconcile.",
                "PO-LINK-REVIEW-AUTHORITY-001", linkReviewerId, "contract-po-link-review-001");
            Assert.Equal(linkReview.Id, linkReviewRetry.Id);

            var secondLinkProposerId = Guid.NewGuid();
            var secondLinkReviewerId = Guid.NewGuid();
            var secondLinkProposal = await publicationService.ProposeContractPurchaseOrderLinkAsync(
                companyId, tenderId, executedContract.Id, secondContractPurchaseOrderId,
                "PO-LINK-AUTHORITY-002", secondLinkProposerId, "contract-po-link-002");
            var secondLinkReview = await publicationService.ReviewContractPurchaseOrderLinkAsync(
                companyId, tenderId, secondLinkProposal.Id, true,
                "Second PO allocation independently reconciles to the awarded vendor and active commitment.",
                "PO-LINK-REVIEW-AUTHORITY-002", secondLinkReviewerId, "contract-po-link-review-002");
            Assert.Equal("ProcurementContractPurchaseOrderLinkReviewed", secondLinkReview.EventType);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ProposeContractPurchaseOrderLinkAsync(companyId, tenderId,
                    executedContract.Id, secondContractPurchaseOrderId,
                    "PO-LINK-AUTHORITY-003", Guid.NewGuid(), "contract-po-link-duplicate-po"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ProposeContractPurchaseOrderLinkAsync(companyId, tenderId,
                    executedContract.Id, thirdContractPurchaseOrderId,
                    "PO-LINK-AUTHORITY-004", Guid.NewGuid(), "contract-po-link-over-allocation"));

            // Milestone schedule capacity is reserved by pending/approved claims, but released
            // when a claim is rejected. Preparers/reviewers remain segregated from contract actors.
            var milestonePreparerId = Guid.NewGuid();
            var milestoneReviewerId = Guid.NewGuid();
            var rejectedMilestone = await publicationService.ProposePaymentMilestoneAsync(
                companyId, tenderId, amendmentExecution.Id, linkProposal.Id,
                "MILESTONE-REJECTED-001", "Initial mobilisation claim", 700m, "USD",
                new DateOnly(2027, 6, 1), milestonePreparerId, "milestone-proposal-rejected-001");
            Assert.Equal("ProcurementPaymentMilestoneProposed", rejectedMilestone.EventType);
            var rejectedMilestoneRetry = await publicationService.ProposePaymentMilestoneAsync(
                companyId, tenderId, amendmentExecution.Id, linkProposal.Id,
                "MILESTONE-REJECTED-001", "Initial mobilisation claim", 700m, "USD",
                new DateOnly(2027, 6, 1), milestonePreparerId, "milestone-proposal-rejected-001");
            Assert.Equal(rejectedMilestone.Id, rejectedMilestoneRetry.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ReviewPaymentMilestoneAsync(companyId, tenderId,
                    rejectedMilestone.Id, false, "Rejected by independent review.",
                    "MILESTONE-REVIEW-AUTHORITY-001", milestonePreparerId,
                    "milestone-review-self-001"));
            var rejectedMilestoneReview = await publicationService.ReviewPaymentMilestoneAsync(
                companyId, tenderId, rejectedMilestone.Id, false,
                "Insufficient supporting delivery schedule.",
                "MILESTONE-REVIEW-AUTHORITY-001", milestoneReviewerId,
                "milestone-review-rejected-001");
            Assert.Equal("ProcurementPaymentMilestoneReviewed", rejectedMilestoneReview.EventType);

            var acceptedMilestonePreparerId = Guid.NewGuid();
            var acceptedMilestone = await publicationService.ProposePaymentMilestoneAsync(
                companyId, tenderId, amendmentExecution.Id, linkProposal.Id,
                "MILESTONE-APPROVED-001", "Verified delivery milestone", 700m, "USD",
                new DateOnly(2027, 7, 1), acceptedMilestonePreparerId, "milestone-proposal-approved-001");
            var acceptedMilestoneReviewerId = Guid.NewGuid();
            var acceptedMilestoneReview = await publicationService.ReviewPaymentMilestoneAsync(
                companyId, tenderId, acceptedMilestone.Id, true,
                "Scope, value and due date independently verified.",
                "MILESTONE-REVIEW-AUTHORITY-002", acceptedMilestoneReviewerId,
                "milestone-review-approved-001");
            Assert.Equal("ProcurementPaymentMilestoneReviewed", acceptedMilestoneReview.EventType);
            var secondMilestonePreparerId = Guid.NewGuid();
            var secondMilestone = await publicationService.ProposePaymentMilestoneAsync(
                companyId, tenderId, amendmentExecution.Id, secondLinkProposal.Id,
                "MILESTONE-APPROVED-002", "Second PO allocation delivery milestone", 400m, "USD",
                new DateOnly(2027, 8, 1), secondMilestonePreparerId, "milestone-proposal-approved-002");
            var secondMilestoneReviewerId = Guid.NewGuid();
            var secondMilestoneReview = await publicationService.ReviewPaymentMilestoneAsync(
                companyId, tenderId, secondMilestone.Id, true,
                "Second PO milestone independently verified.",
                "MILESTONE-REVIEW-AUTHORITY-003", secondMilestoneReviewerId,
                "milestone-review-approved-002");
            Assert.Equal("ProcurementPaymentMilestoneReviewed", secondMilestoneReview.EventType);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publicationService.ProposePaymentMilestoneAsync(companyId, tenderId,
                    amendmentExecution.Id, linkProposal.Id, "MILESTONE-OVER-CAP-001",
                    "Exceeds this PO's remaining allocation ceiling", 0.01m, "USD",
                    new DateOnly(2027, 8, 1), Guid.NewGuid(), "milestone-over-cap-001"));
            var milestoneHistory = await publicationService.GetPaymentMilestonesAsync(companyId, tenderId);
            Assert.Equal(3, milestoneHistory.Count);
            Assert.Equal("Rejected", milestoneHistory.Single(x => x.MilestoneReference == "MILESTONE-REJECTED-001").Status);
            Assert.Equal("Approved", milestoneHistory.Single(x => x.MilestoneReference == "MILESTONE-APPROVED-001").Status);
            Assert.Equal(700m, milestoneHistory.Single(x => x.MilestoneReference == "MILESTONE-APPROVED-001").Amount);
            Assert.Equal(400m, milestoneHistory.Single(x => x.MilestoneReference == "MILESTONE-APPROVED-002").Amount);
            Assert.Equal(milestonePreparerId, milestoneHistory.Single(x => x.MilestoneReference == "MILESTONE-REJECTED-001").PreparedBy);
            Assert.Equal(milestoneReviewerId, milestoneHistory.Single(x => x.MilestoneReference == "MILESTONE-REJECTED-001").ReviewedBy);
            Assert.Equal(acceptedMilestonePreparerId, milestoneHistory.Single(x => x.MilestoneReference == "MILESTONE-APPROVED-001").PreparedBy);
            Assert.Equal(acceptedMilestoneReviewerId, milestoneHistory.Single(x => x.MilestoneReference == "MILESTONE-APPROVED-001").ReviewedBy);
            Assert.Equal(secondMilestonePreparerId, milestoneHistory.Single(x => x.MilestoneReference == "MILESTONE-APPROVED-002").PreparedBy);
            Assert.Equal(secondMilestoneReviewerId, milestoneHistory.Single(x => x.MilestoneReference == "MILESTONE-APPROVED-002").ReviewedBy);


            var events = await lifecycle.GetEventsAsync(companyId, tenderId);
            Assert.Equal(30, events.Count);
            Assert.Equal(events.Count, events[^1].Sequence);
            for (var eventIndex = 0; eventIndex < events.Count; eventIndex++)
            {
                Assert.Equal(eventIndex + 1, events[eventIndex].Sequence);
                Assert.Equal(eventIndex == 0 ? string.Empty : events[eventIndex - 1].EventHash,
                    events[eventIndex].PreviousEventHash);
                Assert.Equal(64, events[eventIndex].EventHash.Length);
            }
            Assert.Equal("TenderAwardFinalised", events[0].EventType);
            Assert.Equal("ProposedAwardNoticeIssued", events[1].EventType);
            Assert.Equal("StandstillStarted", events[2].EventType);
            Assert.Equal("StandstillInformationRequestReceived", events[3].EventType);
            Assert.Equal("StandstillInformationRequestDetermined", events[4].EventType);
            Assert.Equal("StandstillInformationResponseSupplied", events[5].EventType);
            Assert.Equal("ProcurementChallengeFiled", events[6].EventType);
            Assert.Equal("ProcurementChallengeDetermined", events[7].EventType);
            Assert.Equal("ProcurementChallengeHoldLifted", events[8].EventType);
            Assert.Equal("ProcurementContractDraftRecorded", events[9].EventType);
            Assert.Equal("PerformanceSecurityVerified", events[10].EventType);
            Assert.Equal("PerformanceSecurityIssuerVerificationAttested", events[11].EventType);
            Assert.Equal("ProcurementContractExecuted", events[12].EventType);
            Assert.Equal("ProcurementAwardPublicationRecorded", events[13].EventType);
            Assert.Equal("ProcurementAwardPublicationReviewed", events[14].EventType);
            Assert.Equal("ProcurementAwardPublicationCorrectionProposed", events[15].EventType);
            Assert.Equal("ProcurementAwardPublicationCorrectionReviewed", events[16].EventType);
            Assert.Equal("ProcurementContractAmendmentProposed", events[17].EventType);
            Assert.Equal("ProcurementContractAmendmentReviewed", events[18].EventType);
            Assert.Equal("ProcurementContractAmendmentExecuted", events[19].EventType);
            Assert.Equal("ProcurementContractPurchaseOrderLinkProposed", events[20].EventType);
            Assert.Equal("ProcurementContractPurchaseOrderLinkReviewed", events[21].EventType);
            Assert.Equal(1, events[0].Sequence);
            Assert.Equal(2, events[1].Sequence);
            Assert.Equal(string.Empty, events[0].PreviousEventHash);
            Assert.Equal(events[0].EventHash, events[1].PreviousEventHash);
            Assert.All(events, e => Assert.Equal(64, e.EventHash.Length));

            await using var tamper = db.NewContext(companyId, Guid.NewGuid(), tenantId);
            var immutableEvent = await tamper.ProcurementLifecycleEvents.SingleAsync(x => x.Id == issued.NoticeEventId);
            immutableEvent.PayloadJson += " ";
            var tamperFailure = await Assert.ThrowsAsync<DbUpdateException>(() => tamper.SaveChangesAsync());
            Assert.IsType<PostgresException>(tamperFailure.InnerException);
        }

        [PostgresFact]
        public async Task Commitment_movements_are_recorded_in_an_append_only_sequenced_ledger()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var purchaseOrderId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Commitment Ledger MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Vendors.Add(new Vendor
                {
                    Id = vendorId, CompanyId = companyId, Code = "LEDGER-V",
                    Name = "Ledger Vendor", IsApproved = true
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "LEDGER-VOTE",
                    Name = "Ledger Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = purchaseOrderId, CompanyId = companyId, VendorId = vendorId,
                    PoNo = "PO-LEDGER-001", IssueDate = new DateTime(2026, 1, 1),
                    Status = PurchaseOrderStatus.Approved, Total = 100m, Currency = "USD",
                    FundCentreId = fundCentreId
                });
                await seed.SaveChangesAsync();
            }

            Guid commitmentId;
            await using (var ctx = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(ctx, new AuditService(ctx));
                var commitment = await service.CommitAsync(companyId, fundCentreId, purchaseOrderId,
                    100m, false, null, Guid.NewGuid());
                commitmentId = commitment.Id;
                await service.RealiseCommitmentAsync(companyId, commitmentId, 35m);
            }

            await using (var ctx = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(ctx, new AuditService(ctx));
                await service.RealiseCommitmentAsync(companyId, commitmentId, 65m);
            }

            await using (var verify = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(verify, new AuditService(verify));
                var entries = await service.GetCommitmentLedgerAsync(companyId, commitmentId);
                Assert.Equal(3, entries.Count);
                Assert.Equal(new long[] { 3, 2, 1 }, entries.Select(x => x.Sequence));
                Assert.Equal(new[] { "Realised", "Realised", "Created" }, entries.Select(x => x.EventType));
                Assert.Equal(100m, entries[2].AmountDelta);
                Assert.Equal(35m, entries[1].RealisedAmountDelta);
                Assert.Equal(65m, entries[0].RealisedAmountDelta);
                Assert.Equal(65m, entries[1].OutstandingAmount);
                Assert.Equal(0m, entries[0].OutstandingAmount);

                var newestFirstPage = await service.GetCommitmentLedgerAsync(companyId, commitmentId,
                    CancellationToken.None, page: 1, pageSize: 2);
                Assert.Equal(new long[] { 3, 2 }, newestFirstPage.Select(x => x.Sequence));
                var secondPage = await service.GetCommitmentLedgerAsync(companyId, commitmentId,
                    CancellationToken.None, page: 2, pageSize: 2);
                Assert.Equal(new long[] { 1 }, secondPage.Select(x => x.Sequence));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.GetCommitmentLedgerAsync(companyId, commitmentId, CancellationToken.None, page: 0));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.GetCommitmentLedgerAsync(companyId, commitmentId, CancellationToken.None, pageSize: 501));

                var tamper = await verify.CommitmentLedgerEntries.SingleAsync(x => x.Id == entries[0].Id);
                tamper.Reason = "tampered";
                var failure = await Assert.ThrowsAsync<DbUpdateException>(() => verify.SaveChangesAsync());
                Assert.IsType<PostgresException>(failure.InnerException);
            }

            await using (var truncate = db.NewContext(companyId, Guid.NewGuid()))
            {
                var truncateFailure = await Assert.ThrowsAsync<PostgresException>(() =>
                    truncate.Database.ExecuteSqlRawAsync("TRUNCATE TABLE \"CommitmentLedgerEntries\""));
                Assert.Contains("append-only", truncateFailure.Message.ToLowerInvariant());
            }

            await using (var invalidSequence = db.NewContext(companyId, Guid.NewGuid()))
            {
                invalidSequence.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
                {
                    CompanyId = companyId, CommitmentId = commitmentId, Sequence = 5,
                    EventType = "Released", AmountDelta = 0m, RealisedAmountDelta = 0m,
                    OutstandingAmount = 0m, Reason = "Attempt to skip a sequence",
                    SourceReference = "PO-LEDGER-001", ActorId = Guid.NewGuid(), OccurredAtUtc = DateTime.UtcNow
                });
                var sequenceFailure = await Assert.ThrowsAsync<DbUpdateException>(() => invalidSequence.SaveChangesAsync());
                Assert.IsType<PostgresException>(sequenceFailure.InnerException);
            }

            await using (var invalidBalance = db.NewContext(companyId, Guid.NewGuid()))
            {
                invalidBalance.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
                {
                    CompanyId = companyId, CommitmentId = commitmentId, Sequence = 4,
                    EventType = "Realised", AmountDelta = 0m, RealisedAmountDelta = 1m,
                    OutstandingAmount = 1m, Reason = "Attempt to falsify balance",
                    SourceReference = "PO-LEDGER-001", ActorId = Guid.NewGuid(), OccurredAtUtc = DateTime.UtcNow
                });
                var balanceFailure = await Assert.ThrowsAsync<DbUpdateException>(() => invalidBalance.SaveChangesAsync());
                Assert.IsType<PostgresException>(balanceFailure.InnerException);
            }

            var foreignCompanyId = Guid.NewGuid();
            await using (var foreignTenant = db.NewContext(foreignCompanyId))
            {
                var foreignService = new PublicSectorService(foreignTenant, new AuditService(foreignTenant));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    foreignService.GetCommitmentLedgerAsync(foreignCompanyId, commitmentId));
                foreignTenant.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
                {
                    CompanyId = foreignCompanyId,
                    CommitmentId = commitmentId,
                    Sequence = 1,
                    EventType = "ForgedCrossTenantEntry",
                    AmountDelta = 1m,
                    RealisedAmountDelta = 0m,
                    OutstandingAmount = 1m,
                    Reason = "Cross-tenant insertion test",
                    SourceReference = "FOREIGN-PO-REFERENCE",
                    ActorId = Guid.NewGuid(),
                    OccurredAtUtc = DateTime.UtcNow
                });
                var tenantFailure = await Assert.ThrowsAsync<DbUpdateException>(() => foreignTenant.SaveChangesAsync());
                Assert.IsType<PostgresException>(tenantFailure.InnerException);
            }
        }


        [PostgresFact]
        public async Task Public_sector_commitment_rejects_functional_currency_without_base_currency_fx_provenance()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var purchaseOrderId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Foreign Functional Currency MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "ZWG", IsPublicSectorEntity = true
                });
                seed.Vendors.Add(new Vendor { Id = vendorId, CompanyId = companyId, Code = "FX-V", Name = "FX Vendor" });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "FX-VOTE",
                    Name = "FX Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = purchaseOrderId, CompanyId = companyId, VendorId = vendorId,
                    PoNo = "PO-FX-UNPROVEN", IssueDate = new DateTime(2026, 1, 1),
                    Status = PurchaseOrderStatus.Approved, Total = 100m,
                    Currency = "USD", FundCentreId = fundCentreId
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, Guid.NewGuid());
            var service = new PublicSectorService(ctx, new AuditService(ctx));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CommitAsync(companyId, fundCentreId, purchaseOrderId, 100m,
                    false, null, Guid.NewGuid()));
            Assert.Contains("functional currency", error.Message.ToLowerInvariant());
            Assert.Empty(await ctx.Commitments.Where(x => x.PurchaseOrderId == purchaseOrderId).ToListAsync());
            Assert.Empty(await ctx.CommitmentLedgerEntries.Where(x => x.SourceReference == "PO-FX-UNPROVEN").ToListAsync());
        }


        [PostgresFact]
        public async Task Commitment_ledger_records_explicit_release_and_purchase_order_cancellation()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var releasePoId = Guid.NewGuid();
            var cancelPoId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Commitment Closure MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Vendors.Add(new Vendor
                {
                    Id = vendorId, CompanyId = companyId, Code = "CLOSE-V",
                    Name = "Closure Vendor"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "CLOSE-VOTE",
                    Name = "Closure Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                seed.PurchaseOrders.AddRange(
                    new PurchaseOrder
                    {
                        Id = releasePoId, CompanyId = companyId, VendorId = vendorId,
                        PoNo = "PO-RELEASE-001", IssueDate = new DateTime(2026, 1, 1),
                        Status = PurchaseOrderStatus.Approved, Total = 100m,
                        Currency = "USD", FundCentreId = fundCentreId
                    },
                    new PurchaseOrder
                    {
                        Id = cancelPoId, CompanyId = companyId, VendorId = vendorId,
                        PoNo = "PO-CANCEL-001", IssueDate = new DateTime(2026, 1, 1),
                        Status = PurchaseOrderStatus.Approved, Total = 150m,
                        Currency = "USD", FundCentreId = fundCentreId
                    });
                await seed.SaveChangesAsync();
            }

            Guid releaseCommitmentId;
            await using (var ctx = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(ctx, new AuditService(ctx));
                var commitment = await service.CommitAsync(companyId, fundCentreId, releasePoId,
                    100m, false, null, Guid.NewGuid());
                releaseCommitmentId = commitment.Id;
                await service.ReleaseCommitmentAsync(companyId, commitment.Id);
            }

            Guid cancelCommitmentId;
            await using (var ctx = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(ctx, new AuditService(ctx));
                var commitment = await service.CommitAsync(companyId, fundCentreId, cancelPoId,
                    150m, false, null, Guid.NewGuid());
                cancelCommitmentId = commitment.Id;
                await service.CancelCommitmentForPoAsync(companyId, cancelPoId);
            }

            await using var verify = db.NewContext(companyId, Guid.NewGuid());
            var releaseEvents = await verify.CommitmentLedgerEntries
                .Where(x => x.CommitmentId == releaseCommitmentId)
                .OrderBy(x => x.Sequence).Select(x => x.EventType).ToListAsync();
            var cancelEvents = await verify.CommitmentLedgerEntries
                .Where(x => x.CommitmentId == cancelCommitmentId)
                .OrderBy(x => x.Sequence).Select(x => x.EventType).ToListAsync();
            Assert.Equal(new[] { "Created", "Released" }, releaseEvents);
            Assert.Equal(new[] { "Created", "Cancelled" }, cancelEvents);
        }


        [PostgresFact]
        public async Task Commitment_ledger_realisation_retains_posted_AP_invoice_reference()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var poId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "AP Source Reference MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Vendors.Add(new Vendor { Id = vendorId, CompanyId = companyId, Code = "AP-REF", Name = "AP Reference Vendor" });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "AP-REF-VOTE",
                    Name = "AP Reference Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = poId, CompanyId = companyId, VendorId = vendorId, PoNo = "PO-AP-REF",
                    IssueDate = new DateTime(2026, 1, 1), Status = PurchaseOrderStatus.Approved,
                    Total = 100m, Currency = "USD", FundCentreId = fundCentreId
                });
                await seed.SaveChangesAsync();
            }

            Guid commitmentId;
            await using (var ctx = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(ctx, new AuditService(ctx));
                var commitment = await service.CommitAsync(companyId, fundCentreId, poId, 100m,
                    false, null, Guid.NewGuid());
                commitmentId = commitment.Id;
                await service.RealiseCommitmentAsync(companyId, commitmentId, 40m,
                    CancellationToken.None, "AP:INV-2026-0042:" + Guid.NewGuid().ToString("D"));
            }

            await using var verify = db.NewContext(companyId, Guid.NewGuid());
            var entry = await verify.CommitmentLedgerEntries.SingleAsync(x =>
                x.CommitmentId == commitmentId && x.EventType == "Realised");
            Assert.StartsWith("AP:INV-2026-0042:", entry.SourceReference);
        }


        [PostgresFact]
        public async Task Legacy_commitment_is_represented_by_a_reconciled_opening_balance()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var poId = Guid.NewGuid();
            var commitmentId = Guid.NewGuid();

            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Legacy Commitment MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Vendors.Add(new Vendor { Id = vendorId, CompanyId = companyId, Code = "LEGACY-C", Name = "Legacy Vendor" });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "LEGACY-VOTE",
                    Name = "Legacy Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = poId, CompanyId = companyId, VendorId = vendorId, PoNo = "PO-LEGACY-C",
                    IssueDate = new DateTime(2026, 1, 1), Status = PurchaseOrderStatus.Approved,
                    Total = 100m, Currency = "USD", FundCentreId = fundCentreId
                });
                seed.Commitments.Add(new Commitment
                {
                    Id = commitmentId, CompanyId = companyId, FundCentreId = fundCentreId,
                    PurchaseOrderId = poId, Amount = 100m, RealisedAmount = 30m,
                    Status = CommitmentStatus.Active, CommittedDate = new DateTime(2026, 2, 1)
                });
                await seed.SaveChangesAsync();
            }

            await using (var opening = db.NewContext(companyId, Guid.NewGuid()))
            {
                opening.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
                {
                    CompanyId = companyId, CommitmentId = commitmentId, Sequence = 1,
                    EventType = "OpeningBalance", AmountDelta = 100m,
                    RealisedAmountDelta = 30m, OutstandingAmount = 70m,
                    Reason = "Legacy opening balance imported for migration compatibility.",
                    SourceReference = "LEGACY-COMMITMENT:" + commitmentId.ToString("D"),
                    ActorId = Guid.Empty, OccurredAtUtc = DateTime.UtcNow
                });
                await opening.SaveChangesAsync();
            }

            await using (var apply = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(apply, new AuditService(apply));
                await service.RealiseCommitmentAsync(companyId, commitmentId, 20m,
                    CancellationToken.None, "AP:LEGACY-INV:" + Guid.NewGuid().ToString("D"));
            }

            await using var verify = db.NewContext(companyId, Guid.NewGuid());
            var entries = await verify.CommitmentLedgerEntries.Where(x => x.CommitmentId == commitmentId)
                .OrderBy(x => x.Sequence).ToListAsync();
            Assert.Equal(new[] { "OpeningBalance", "Realised" }, entries.Select(x => x.EventType));
            Assert.Equal(70m, entries[0].OutstandingAmount);
            Assert.Equal(50m, entries[1].OutstandingAmount);
            Assert.Equal(20m, entries[1].RealisedAmountDelta);
        }


        [PostgresFact]
        public async Task Commitment_adjustment_is_append_only_idempotent_and_cannot_reduce_below_realised_amount()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var poId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Commitment Adjustment MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Vendors.Add(new Vendor { Id = vendorId, CompanyId = companyId, Code = "ADJ-V", Name = "Adjustment Vendor" });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "ADJ-VOTE",
                    Name = "Adjustment Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = poId, CompanyId = companyId, VendorId = vendorId, PoNo = "PO-ADJ",
                    IssueDate = new DateTime(2026, 1, 1), Status = PurchaseOrderStatus.Approved,
                    Total = 100m, Currency = "USD", FundCentreId = fundCentreId
                });
                await seed.SaveChangesAsync();
            }

            Guid commitmentId;
            var actorId = Guid.NewGuid();
            await using (var apply = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(apply, new AuditService(apply));
                var commitment = await service.CommitAsync(companyId, fundCentreId, poId,
                    100m, false, null, actorId);
                commitmentId = commitment.Id;
                await service.RealiseCommitmentAsync(companyId, commitmentId, 30m,
                    CancellationToken.None, "AP:ADJ-REALISATION");
                var adjusted = await service.AdjustCommitmentAsync(companyId, commitmentId, -20m,
                    "Approved scope reduction", "AUTH:PO-ADJ-01", actorId, "adjustment-001");
                Assert.Equal(80m, adjusted.Amount);
                Assert.Equal(30m, adjusted.RealisedAmount);

                var replay = await service.AdjustCommitmentAsync(companyId, commitmentId, -20m,
                    "Approved scope reduction", "AUTH:PO-ADJ-01", actorId, "adjustment-001");
                Assert.Equal(80m, replay.Amount);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.AdjustCommitmentAsync(companyId, commitmentId, -20m,
                        "Approved scope reduction", "AUTH:PO-ADJ-DIFFERENT", actorId, "adjustment-001"));

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.AdjustCommitmentAsync(companyId, commitmentId, -60m,
                        "Attempt to reduce below actuals", "AUTH:PO-ADJ-02", Guid.NewGuid(), "adjustment-002"));
            }

            await using var verify = db.NewContext(companyId, Guid.NewGuid());
            var entries = await verify.CommitmentLedgerEntries.Where(x => x.CommitmentId == commitmentId)
                .OrderBy(x => x.Sequence).ToListAsync();
            Assert.Equal(new[] { "Created", "Realised", "Adjusted" }, entries.Select(x => x.EventType));
            Assert.Equal(-20m, entries[2].AmountDelta);
            Assert.Equal(50m, entries[2].OutstandingAmount);
            Assert.Equal("COMMITMENT-ADJUSTMENT:adjustment-001", entries[2].SourceReference);
            Assert.Equal("Approved scope reduction | Authority evidence: AUTH:PO-ADJ-01", entries[2].Reason);
            Assert.Equal(80m, (await verify.Commitments.SingleAsync(x => x.Id == commitmentId)).Amount);
        }

        [PostgresFact]
        public async Task Purchase_order_cancellation_releases_only_unrealised_commitment_and_is_idempotent()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var actorId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var poId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, actorId))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Commitment Cancellation MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Vendors.Add(new Vendor
                {
                    Id = vendorId, CompanyId = companyId, Code = "CANCEL-V",
                    Name = "Cancellation Vendor"
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "CANCEL-VOTE",
                    Name = "Cancellation Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = poId, CompanyId = companyId, VendorId = vendorId,
                    PoNo = "PO-CANCEL", IssueDate = new DateTime(2026, 1, 1),
                    Status = PurchaseOrderStatus.Approved, Total = 100m,
                    Currency = "USD", FundCentreId = fundCentreId
                });
                await seed.SaveChangesAsync();
            }

            Guid commitmentId;
            await using (var apply = db.NewContext(companyId, actorId))
            {
                var service = new PublicSectorService(apply, new AuditService(apply));
                var commitment = await service.CommitAsync(companyId, fundCentreId, poId,
                    100m, false, null, actorId);
                commitmentId = commitment.Id;
                await service.RealiseCommitmentAsync(companyId, commitmentId, 25m,
                    CancellationToken.None, "AP:PO-CANCEL-PARTIAL");
                var purchaseOrder = await apply.PurchaseOrders.SingleAsync(x => x.Id == poId);
                purchaseOrder.Status = PurchaseOrderStatus.Cancelled;
                await apply.SaveChangesAsync();
                await service.CancelCommitmentForPoAsync(companyId, poId);
                await service.CancelCommitmentForPoAsync(companyId, poId);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CommitAsync(companyId, fundCentreId, poId, 100m,
                        false, null, actorId));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.AdjustCommitmentAsync(companyId, commitmentId, -1m,
                        "Post-cancellation adjustment", "AUTH:PO-CANCEL-01",
                        actorId, "cancelled-adjustment"));
            }

            await using var verify = db.NewContext(companyId, actorId);
            var commitmentAfterCancellation = await verify.Commitments
                .SingleAsync(x => x.Id == commitmentId);
            Assert.Equal(CommitmentStatus.Cancelled, commitmentAfterCancellation.Status);
            Assert.Equal(100m, commitmentAfterCancellation.Amount);
            Assert.Equal(25m, commitmentAfterCancellation.RealisedAmount);
            Assert.NotNull(commitmentAfterCancellation.ReleasedDate);

            var ledger = await verify.CommitmentLedgerEntries
                .Where(x => x.CommitmentId == commitmentId)
                .OrderBy(x => x.Sequence).ToListAsync();
            Assert.Equal(new[] { "Created", "Realised", "Cancelled" },
                ledger.Select(x => x.EventType));
            Assert.Equal(0m, ledger[2].OutstandingAmount);
            Assert.Equal(0m, ledger[2].AmountDelta);
            Assert.Equal(poId.ToString("D"), ledger[2].SourceReference);
        }

        [PostgresFact]
        public async Task Commitment_increase_over_available_budget_requires_exact_independent_override_approval()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var poId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Commitment Increase MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Vendors.Add(new Vendor { Id = vendorId, CompanyId = companyId, Code = "INC-V", Name = "Increase Vendor" });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "INC-VOTE",
                    Name = "Increase Vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 100m
                });
                seed.PurchaseOrders.Add(new PurchaseOrder
                {
                    Id = poId, CompanyId = companyId, VendorId = vendorId, PoNo = "PO-INC",
                    IssueDate = new DateTime(2026, 1, 1), Status = PurchaseOrderStatus.Approved,
                    Total = 80m, Currency = "USD", FundCentreId = fundCentreId
                });
                await seed.SaveChangesAsync();
            }

            Guid commitmentId;
            await using (var apply = db.NewContext(companyId, Guid.NewGuid()))
            {
                var service = new PublicSectorService(apply, new AuditService(apply));
                commitmentId = (await service.CommitAsync(companyId, fundCentreId, poId,
                    80m, false, null, Guid.NewGuid())).Id;
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.AdjustCommitmentAsync(companyId, commitmentId, 30m,
                        "Approved contract scope increase", "AUTH:PO-INC-01",
                        Guid.NewGuid(), "increase-001"));
            }

            await using var verify = db.NewContext(companyId, Guid.NewGuid());
            Assert.Equal(80m, (await verify.Commitments.SingleAsync(x => x.Id == commitmentId)).Amount);
            Assert.DoesNotContain(await verify.CommitmentLedgerEntries
                .Where(x => x.CommitmentId == commitmentId).ToListAsync(), x => x.EventType == "Adjusted");
        }


        [PostgresFact]
        public async Task Procurement_file_register_is_versioned_immutable_and_maker_checker_controlled()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var tenderId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            var delegateRoleId = Guid.NewGuid();
            var proposerId = Guid.NewGuid();
            var reviewerId = Guid.NewGuid();
            var emergencyDelegateId = Guid.NewGuid();
            var emergencyDelegationId = Guid.NewGuid();
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
            await using (var seed = db.NewContext(companyId, proposerId))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Section 69 Procurement MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
                seed.Roles.Add(new Role
                {
                    Id = roleId, CompanyId = companyId, Name = "Procurement Records Officer",
                    PermissionsJson = "[]"
                });
                seed.Users.AddRange(
                    new User { Id = proposerId, CompanyId = companyId, Email = "records-proposer@test.local",
                        PasswordHash = "test-hash", RoleId = roleId, IsActive = true },
                    new User { Id = reviewerId, CompanyId = companyId, Email = "records-reviewer@test.local",
                        PasswordHash = "test-hash", RoleId = roleId, IsActive = true });
                seed.TenderNotices.Add(new TenderNotice
                {
                    Id = tenderId, CompanyId = companyId, TenderNo = "TND-2026-SEC69",
                    Title = "Section 69 file register acceptance", SubmissionDeadline = DateTime.UtcNow.AddDays(10),
                    Status = TenderStatus.Open, CreatedBy = proposerId
                });
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, proposerId);
            var lifecycle = new ProcurementLifecycleService(ctx, new ZimbabweProcurementCalendarService(ctx),
                procurementStorageVerifiers: new[] { new TestProcurementDocumentStorageVerifier() },
                procurementAuthorityVerifiers: new[] { new TestProcurementAuthorityEvidenceVerifier() });
            var retentionSchedule = await lifecycle.RecordProcurementRetentionScheduleAsync(companyId, tenderId,
                "RETENTION-SCHEDULE/PROCUREMENT/2026", "BiddingDocument", 3650,
                today, null, "PUBLIC RECORDS AND ARCHIVES ACT / APPROVED RECORDS SCHEDULE",
                "AUTH/RECORDS/SCHEDULE-2026", proposerId, "sec69-retention-schedule", default, "TEST-AUTHORITY");
            var retentionScheduleReplay = await lifecycle.RecordProcurementRetentionScheduleAsync(companyId, tenderId,
                "RETENTION-SCHEDULE/PROCUREMENT/2026", "BiddingDocument", 3650,
                today, null, "PUBLIC RECORDS AND ARCHIVES ACT / APPROVED RECORDS SCHEDULE",
                "AUTH/RECORDS/SCHEDULE-2026", proposerId, "sec69-retention-schedule", default, "TEST-AUTHORITY");
            Assert.Equal(retentionSchedule.Id, retentionScheduleReplay.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.RecordProcurementRetentionScheduleAsync(companyId, tenderId,
                    "RETENTION-SCHEDULE/PROCUREMENT/2026", "BiddingDocument", 3600,
                    today, null, "PUBLIC RECORDS AND ARCHIVES ACT / APPROVED RECORDS SCHEDULE",
                    "AUTH/RECORDS/SCHEDULE-2026", proposerId, "sec69-retention-schedule", default, "TEST-AUTHORITY"));
            var noStorageAdapter = new ProcurementLifecycleService(ctx, new ZimbabweProcurementCalendarService(ctx));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                noStorageAdapter.ProposeProcurementFileAsync(companyId, tenderId,
                    "BiddingDocument", "TND-2026-SEC69/NO-DMS", "Must fail without DMS verification", 1,
                    new string('d', 64), today, "CommercialInConfidence",
                    "RETENTION-SCHEDULE/PROCUREMENT/2026", "DMS/OBJECT/NO-DMS",
                    proposerId, "sec69-no-storage-adapter"));
            
            var first = await lifecycle.ProposeProcurementFileAsync(companyId, tenderId,
                "BiddingDocument", "TND-2026-SEC69/BD-001", "Issued bidding document", 1,
                new string('a', 64), today, "CommercialInConfidence",
                "RETENTION-SCHEDULE/PROCUREMENT/2026", "DMS/OBJECT/BD-001",
                proposerId, "sec69-file-v1", default, "TEST-DMS");
            var firstReplay = await lifecycle.ProposeProcurementFileAsync(companyId, tenderId,
                "BiddingDocument", "TND-2026-SEC69/BD-001", "Issued bidding document", 1,
                new string('a', 64), today, "CommercialInConfidence",
                "RETENTION-SCHEDULE/PROCUREMENT/2026", "DMS/OBJECT/BD-001",
                proposerId, "sec69-file-v1", default, "TEST-DMS");
            Assert.Equal(first.ProposalEventId, firstReplay.ProposalEventId);
            Assert.Equal("PendingReview", first.Status);

            var noAuthorityAdapter = new ProcurementLifecycleService(ctx,
                new ZimbabweProcurementCalendarService(ctx),
                procurementStorageVerifiers: new[] { new TestProcurementDocumentStorageVerifier() });
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                noAuthorityAdapter.ReviewProcurementFileAsync(companyId, tenderId, first.ProposalEventId,
                    true, "Authority provider must fail closed", "AUTH/RECORDS/REVIEW-FAIL-CLOSED",
                    reviewerId, "sec69-file-no-authority-provider"));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.ReviewProcurementFileAsync(companyId, tenderId, first.ProposalEventId,
                    true, "I prepared this document registration", "AUTH/RECORDS/REVIEW",
                    proposerId, "sec69-file-self-review", default, "TEST-AUTHORITY"));

            var accepted = await lifecycle.ReviewProcurementFileAsync(companyId, tenderId,
                first.ProposalEventId, true, "Digest and repository evidence checked",
                "AUTH/RECORDS/REVIEW-001", reviewerId, "sec69-file-review-v1", default, "TEST-AUTHORITY");
            var acceptedReplay = await lifecycle.ReviewProcurementFileAsync(companyId, tenderId,
                first.ProposalEventId, true, "Digest and repository evidence checked",
                "AUTH/RECORDS/REVIEW-001", reviewerId, "sec69-file-review-v1");
            Assert.Equal("Accepted", accepted.Status);
            Assert.Equal(accepted.ProposalEventId, acceptedReplay.ProposalEventId);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.ReviewProcurementFileAsync(companyId, tenderId, first.ProposalEventId,
                    false, "Attempt to reverse acceptance", "AUTH/RECORDS/REVIEW-002",
                    proposerId, "sec69-file-conflicting-review", default, "TEST-AUTHORITY"));

            var second = await lifecycle.ProposeProcurementFileAsync(companyId, tenderId,
                "BiddingDocument", "TND-2026-SEC69/BD-001", "Revised issued bidding document", 2,
                new string('b', 64), today, "CommercialInConfidence",
                "RETENTION-SCHEDULE/PROCUREMENT/2026", "DMS/OBJECT/BD-001-V2",
                proposerId, "sec69-file-v2", default, "TEST-DMS");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.ProposeProcurementFileAsync(companyId, tenderId,
                    "BiddingDocument", "TND-2026-SEC69/BD-001", "Skipped version", 4,
                    new string('c', 64), today, "CommercialInConfidence",
                    "RETENTION-SCHEDULE/PROCUREMENT/2026", "DMS/OBJECT/BD-001-V4",
                    proposerId, "sec69-file-v4", default, "TEST-DMS"));
            var secondReview = await lifecycle.ReviewProcurementFileAsync(companyId, tenderId,
                second.ProposalEventId, true, "Revised version verified",
                "AUTH/RECORDS/REVIEW-003", reviewerId, "sec69-file-review-v2", default, "TEST-AUTHORITY");
            Assert.Equal("Accepted", secondReview.Status);

            var register = await lifecycle.GetProcurementFileRegisterAsync(companyId, tenderId);
            Assert.Equal(2, register.Count);
            Assert.Equal(new[] { 1, 2 }, register.OrderBy(x => x.VersionNumber).Select(x => x.VersionNumber));
            Assert.All(register, x => Assert.Equal("Accepted", x.Status));
            Assert.All(register, x => Assert.Equal("RETENTION-SCHEDULE/PROCUREMENT/2026", x.RetentionScheduleReference));
            Assert.All(register, x => Assert.False(x.UnderLegalHold));
            Assert.All(register, x => Assert.NotNull(x.RetentionExpiresOn));
            var placedHold = await lifecycle.PlaceProcurementLegalHoldAsync(companyId, tenderId,
                "LEGAL-HOLD/INVESTIGATION-001", "Preserve records pending investigation",
                "AUTH/LEGAL/HOLD-001", "TND-2026-SEC69/BD-001", reviewerId, "sec69-hold-place", default, "TEST-AUTHORITY");
            var placedHoldReplay = await lifecycle.PlaceProcurementLegalHoldAsync(companyId, tenderId,
                "LEGAL-HOLD/INVESTIGATION-001", "Preserve records pending investigation",
                "AUTH/LEGAL/HOLD-001", "TND-2026-SEC69/BD-001", reviewerId, "sec69-hold-place", default, "TEST-AUTHORITY");
            Assert.Equal(placedHold.Id, placedHoldReplay.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.PlaceProcurementLegalHoldAsync(companyId, tenderId,
                    "LEGAL-HOLD/INVESTIGATION-001", "Altered reason must conflict with the original idempotency key",
                    "AUTH/LEGAL/HOLD-001", "TND-2026-SEC69/BD-001", reviewerId, "sec69-hold-place", default, "TEST-AUTHORITY"));
            var heldRegister = await lifecycle.GetProcurementFileRegisterAsync(companyId, tenderId);
            Assert.All(heldRegister, x => Assert.True(x.UnderLegalHold));
            Assert.False(await lifecycle.IsProcurementFileDisposalPermittedAsync(companyId, tenderId, first.ProposalEventId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.ReleaseProcurementLegalHoldAsync(companyId, tenderId,
                    "LEGAL-HOLD/INVESTIGATION-001", "Self-approved release",
                    "AUTH/LEGAL/HOLD-SELF-RELEASE", reviewerId, "sec69-hold-self-release", default, "TEST-AUTHORITY"));
            var releasedHold = await lifecycle.ReleaseProcurementLegalHoldAsync(companyId, tenderId,
                "LEGAL-HOLD/INVESTIGATION-001", "Investigation formally concluded",
                "AUTH/LEGAL/HOLD-RELEASE-001", proposerId, "sec69-hold-release", default, "TEST-AUTHORITY");
            var releasedHoldReplay = await lifecycle.ReleaseProcurementLegalHoldAsync(companyId, tenderId,
                "LEGAL-HOLD/INVESTIGATION-001", "Investigation formally concluded",
                "AUTH/LEGAL/HOLD-RELEASE-001", proposerId, "sec69-hold-release", default, "TEST-AUTHORITY");
            Assert.Equal(releasedHold.Id, releasedHoldReplay.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.ReleaseProcurementLegalHoldAsync(companyId, tenderId,
                    "LEGAL-HOLD/INVESTIGATION-001", "Altered release reason conflicts with the original idempotency key",
                    "AUTH/LEGAL/HOLD-RELEASE-001", proposerId, "sec69-hold-release", default, "TEST-AUTHORITY"));
            var releasedRegister = await lifecycle.GetProcurementFileRegisterAsync(companyId, tenderId);
            Assert.All(releasedRegister, x => Assert.False(x.UnderLegalHold));

            var rejected = await lifecycle.ProposeProcurementFileAsync(companyId, tenderId,
                "BiddingDocument", "TND-2026-SEC69/BD-REJECTED", "Rejected registration must never be disposed", 1,
                new string('e', 64), today, "Confidential",
                "RETENTION-SCHEDULE/PROCUREMENT/2026", "DMS/OBJECT/BD-REJECTED",
                proposerId, "sec69-file-rejected", default, "TEST-DMS");
            var rejectedReview = await lifecycle.ReviewProcurementFileAsync(companyId, tenderId,
                rejected.ProposalEventId, false, "The submitted evidence does not meet the records requirements",
                "AUTH/RECORDS/REVIEW-REJECTED", reviewerId, "sec69-file-review-rejected", default, "TEST-AUTHORITY");
            Assert.Equal("Rejected", rejectedReview.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.IsProcurementFileDisposalPermittedAsync(companyId, tenderId, rejected.ProposalEventId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.DisposeProcurementFileAsync(companyId, tenderId, rejected.ProposalEventId,
                    "Attempt to dispose a rejected registration", "AUTH/RECORDS/DISPOSAL-REJECTED",
                    reviewerId, "sec69-file-disposal-rejected", default, "TEST-AUTHORITY"));

            var events = await lifecycle.GetEventsAsync(companyId, tenderId);
            Assert.Equal(6, events.Count(x => x.EventType == "ProcurementFileProposed" ||
                x.EventType == "ProcurementFileReviewed"));
            Assert.All(events.Where(x => x.EventType.StartsWith("ProcurementFile", StringComparison.Ordinal)),
                x => Assert.Equal(64, x.EventHash.Length));
        }

        [PostgresFact]
        public async Task First_party_procurement_evidence_verifiers_and_disposal_preserve_a_tamper_evident_tombstone()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var tenderId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            var delegateRoleId = Guid.NewGuid();
            var proposerId = Guid.NewGuid();
            var reviewerId = Guid.NewGuid();
            var emergencyDelegateId = Guid.NewGuid();
            var emergencyDelegationId = Guid.NewGuid();
            var documentBytes = Encoding.UTF8.GetBytes("retained procurement document bytes");
            var documentHash = Convert.ToHexString(SHA256.HashData(documentBytes));
            var documentEvidenceId = Guid.NewGuid();
            var scheduleEvidenceId = Guid.NewGuid();
            var reviewEvidenceId = Guid.NewGuid();
            var disposalEvidenceId = Guid.NewGuid();
            var documentDate = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2).AddDays(-10));

            AuditEvidenceReference Evidence(Guid id, string description, byte[] bytes, Guid uploader) => new()
            {
                Id = id, CompanyId = companyId, EntityType = nameof(TenderNotice), EntityId = tenderId,
                FileName = id.ToString("N") + ".pdf", ContentType = "application/pdf",
                SizeBytes = bytes.LongLength, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                Content = bytes, Description = description, UploadedBy = uploader, CreatedBy = uploader
            };

            await using (var seed = db.NewContext(companyId, proposerId))
            {
                seed.Companies.Add(new Company { Id = companyId, Name = "Procurement Evidence MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD" });
                seed.Roles.AddRange(
                    new Role { Id = roleId, CompanyId = companyId, Name = "Records Authority",
                        PermissionsJson = "[\"public-sector.procurement-evidence.verify\",\"controls.governance.approve\"]" },
                    new Role { Id = delegateRoleId, CompanyId = companyId, Name = "Emergency Delegate",
                        PermissionsJson = "[]" });
                seed.Users.AddRange(
                    new User { Id = proposerId, CompanyId = companyId, Email = "first-party-proposer@test.local",
                        PasswordHash = "test-hash", RoleId = roleId, IsActive = true },
                    new User { Id = reviewerId, CompanyId = companyId, Email = "first-party-reviewer@test.local",
                        PasswordHash = "test-hash", RoleId = roleId, IsActive = true },
                    new User { Id = emergencyDelegateId, CompanyId = companyId, Email = "emergency-delegate@test.local",
                        PasswordHash = "test-hash", RoleId = delegateRoleId, IsActive = true });
                seed.ApprovalDelegations.Add(new ApprovalDelegation
                {
                    Id = emergencyDelegationId, CompanyId = companyId, DelegatorUserId = reviewerId,
                    DelegateUserId = emergencyDelegateId, EntityType = "ProcurementFile.Dispose",
                    ValidFrom = DateTime.UtcNow.AddHours(-1), ValidTo = DateTime.UtcNow.AddHours(1),
                    Reason = "Emergency records officer cover", IsEmergency = true, CreatedBy = reviewerId
                });
                seed.TenderNotices.Add(new TenderNotice { Id = tenderId, CompanyId = companyId,
                    TenderNo = "TND-FIRST-PARTY", Title = "First-party evidence integration",
                    SubmissionDeadline = DateTime.UtcNow.AddDays(5), Status = TenderStatus.Open, CreatedBy = proposerId });
                seed.AuditEvidenceReferences.AddRange(
                    Evidence(documentEvidenceId, "procurement-document:TND-FIRST-PARTY/DOC-1:1", documentBytes, proposerId),
                    Evidence(scheduleEvidenceId, "procurement-authority:RetentionSchedule.Record", Encoding.UTF8.GetBytes("approved schedule authority"), reviewerId),
                    Evidence(reviewEvidenceId, "procurement-authority:ProcurementFile.Review", Encoding.UTF8.GetBytes("review authority"), reviewerId),
                    Evidence(disposalEvidenceId, "procurement-authority:ProcurementFile.Dispose", Encoding.UTF8.GetBytes("disposal authority"), reviewerId));
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(companyId, proposerId);
            var lifecycle = new ProcurementLifecycleService(ctx, new ZimbabweProcurementCalendarService(ctx),
                procurementStorageVerifiers: new IProcurementDocumentStorageVerifier[]
                    { new ApexEvidenceProcurementDocumentStorageVerifier(ctx) },
                procurementAuthorityVerifiers: new IProcurementAuthorityEvidenceVerifier[]
                    { new ApexEvidenceProcurementAuthorityVerifier(ctx) });
            var authorityVerifier = new ApexEvidenceProcurementAuthorityVerifier(ctx);
            var emergencyAuthority = new ProcurementAuthorityEvidenceVerificationRequest(
                companyId, tenderId, emergencyDelegateId, "ProcurementFile.Dispose", disposalEvidenceId.ToString("D"));
            var unreviewedEmergency = await authorityVerifier.VerifyAsync(emergencyAuthority, default);
            Assert.False(unreviewedEmergency.IsVerified);
            var emergencyDelegation = await ctx.ApprovalDelegations.SingleAsync(x => x.Id == emergencyDelegationId);
            emergencyDelegation.ReviewedBy = reviewerId;
            emergencyDelegation.ReviewedAt = DateTime.UtcNow;
            await ctx.SaveChangesAsync();
            var reviewedEmergency = await authorityVerifier.VerifyAsync(emergencyAuthority, default);
            Assert.True(reviewedEmergency.IsVerified);

            await lifecycle.RecordProcurementRetentionScheduleAsync(companyId, tenderId,
                "RETENTION-FIRST-PARTY", "BiddingDocument", 1, documentDate, null,
                "Approved organisational records schedule", scheduleEvidenceId.ToString("D"),
                reviewerId, "first-party-schedule", default, ApexEvidenceProcurementAuthorityVerifier.Code);

            var proposed = await lifecycle.ProposeProcurementFileAsync(companyId, tenderId,
                "BiddingDocument", "TND-FIRST-PARTY/DOC-1", "First-party retained file", 1,
                documentHash, documentDate, "Confidential", "RETENTION-FIRST-PARTY",
                documentEvidenceId.ToString("D"), proposerId, "first-party-file",
                default, ApexEvidenceProcurementDocumentStorageVerifier.Code);

            var reviewed = await lifecycle.ReviewProcurementFileAsync(companyId, tenderId,
                proposed.ProposalEventId, true, "Stored bytes and authority independently verified",
                reviewEvidenceId.ToString("D"), reviewerId, "first-party-review",
                default, ApexEvidenceProcurementAuthorityVerifier.Code);
            Assert.Equal("Accepted", reviewed.Status);

            var disposal = await lifecycle.DisposeProcurementFileAsync(companyId, tenderId,
                proposed.ProposalEventId, "Retention period expired under the approved records schedule",
                disposalEvidenceId.ToString("D"), reviewerId, "first-party-disposal",
                default, ApexEvidenceProcurementAuthorityVerifier.Code);
            Assert.Equal("ProcurementFileDisposed", disposal.EventType);

            var tombstone = await ctx.AuditEvidenceReferences.SingleAsync(x => x.Id == documentEvidenceId);
            Assert.Empty(tombstone.Content);
            Assert.Equal(documentBytes.LongLength, tombstone.SizeBytes);
            Assert.Equal(documentHash, tombstone.Sha256);
            var register = await lifecycle.GetProcurementFileRegisterAsync(companyId, tenderId);
            Assert.True(Assert.Single(register).Disposed);
            Assert.False(await lifecycle.IsProcurementFileDisposalPermittedAsync(companyId, tenderId, proposed.ProposalEventId));
            Assert.All(await lifecycle.GetEventsAsync(companyId, tenderId),
                e => Assert.Equal(64, e.EventHash.Length));
        }

        [PostgresFact]
        public async Task Prequalification_notice_applications_and_independent_decisions_are_deadline_bound_and_tender_scoped()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            var issuerId = Guid.NewGuid();
            var applicantRecorderId = Guid.NewGuid();
            var reviewerId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var lateVendorId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, issuerId))
            {
                seed.Companies.Add(new Company { Id = companyId, Name = "Prequalification MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD" });
                seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Procurement Officer",
                    PermissionsJson = "[]" });
                seed.Users.AddRange(
                    new User { Id = issuerId, CompanyId = companyId, Email = "prequal-issuer@test.local",
                        PasswordHash = "test-hash", RoleId = roleId, IsActive = true },
                    new User { Id = applicantRecorderId, CompanyId = companyId, Email = "prequal-recorder@test.local",
                        PasswordHash = "test-hash", RoleId = roleId, IsActive = true },
                    new User { Id = reviewerId, CompanyId = companyId, Email = "prequal-reviewer@test.local",
                        PasswordHash = "test-hash", RoleId = roleId, IsActive = true });
                seed.Vendors.AddRange(
                    new Vendor { Id = vendorId, CompanyId = companyId, Code = "PREQUAL-001", Name = "Prequalification Applicant",
                        IsApproved = true, TaxClearanceValidTo = DateTime.UtcNow.AddDays(30),
                        RegistrationValidTo = DateTime.UtcNow.AddDays(30) },
                    new Vendor { Id = lateVendorId, CompanyId = companyId, Code = "PREQUAL-002", Name = "Unqualified Applicant",
                        IsApproved = true, TaxClearanceValidTo = DateTime.UtcNow.AddDays(30),
                        RegistrationValidTo = DateTime.UtcNow.AddDays(30) });
                var tenderId = Guid.NewGuid();
                seed.TenderNotices.Add(new TenderNotice { Id = tenderId, CompanyId = companyId,
                    TenderNo = "TND-PREQUAL-001", Title = "Prequalification test",
                    SubmissionDeadline = new DateTime(2026, 12, 29, 8, 0, 0, DateTimeKind.Utc),
                    Status = TenderStatus.Open, CreatedBy = issuerId });
                await seed.SaveChangesAsync();
            }

            var tenderIdValue = await GetTenderIdAsync(db, companyId);
            await using var ctx = db.NewContext(companyId, issuerId);
            var calendar = new ZimbabweProcurementCalendarService(ctx);
            await calendar.Create2026DraftAsync(companyId, issuerId);
            await calendar.ApproveAsync(companyId, 2026, 1, reviewerId);
            // Record the notice at its actual issue time, then advance the clock before
            // accepting applications. The event timestamp must not be later than a valid
            // application merely because the test seeded a historical Gazette publication date.
            var nowUtc = new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc);
            var lifecycle = new ProcurementLifecycleService(ctx, calendar,
                utcNow: () => nowUtc);

            var notice = await lifecycle.IssuePrequalificationNoticeAsync(companyId, tenderIdValue,
                new DateOnly(2026, 11, 27), "PREQUAL-NOTICE-001", "CRITERIA/V1",
                "GAZETTE/PREQUAL/001", issuerId, "prequal-notice-001");
            Assert.Equal("PrequalificationNoticeIssued", notice.EventType);
            var noticeReplay = await lifecycle.IssuePrequalificationNoticeAsync(companyId, tenderIdValue,
                new DateOnly(2026, 11, 27), "PREQUAL-NOTICE-001", "CRITERIA/V1",
                "GAZETTE/PREQUAL/001", issuerId, "prequal-notice-001");
            Assert.Equal(notice.Id, noticeReplay.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.IssuePrequalificationNoticeAsync(companyId, tenderIdValue,
                    new DateOnly(2026, 11, 27), "PREQUAL-NOTICE-001", "CRITERIA/V2",
                    "GAZETTE/PREQUAL/001", issuerId, "prequal-notice-001"));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.SubmitPrequalificationApplicationAsync(companyId, tenderIdValue,
                    vendorId, "APPLICATION-BEFORE-NOTICE",
                    new DateTime(2026, 11, 27, 8, 0, 0, DateTimeKind.Utc),
                    "APPLICATION-EVIDENCE/BEFORE-NOTICE", applicantRecorderId,
                    "prequal-application-before-notice"));

            // The notice is now recorded. Advance the controlled clock to the application
            // period while preserving the real event chronology.
            nowUtc = new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc);
            var application = await lifecycle.SubmitPrequalificationApplicationAsync(companyId, tenderIdValue,
                vendorId, "APPLICATION-001", new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc),
                "APPLICATION-EVIDENCE/001", applicantRecorderId, "prequal-application-001");
            Assert.Equal("PrequalificationApplicationSubmitted", application.EventType);
            var replay = await lifecycle.SubmitPrequalificationApplicationAsync(companyId, tenderIdValue,
                vendorId, "APPLICATION-001", new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc),
                "APPLICATION-EVIDENCE/001", applicantRecorderId, "prequal-application-001");
            Assert.Equal(application.Id, replay.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.SubmitPrequalificationApplicationAsync(companyId, tenderIdValue,
                    vendorId, "APPLICATION-DUPLICATE", new DateTime(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc),
                    "APPLICATION-EVIDENCE/002", applicantRecorderId, "prequal-application-duplicate"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.SubmitPrequalificationApplicationAsync(companyId, tenderIdValue,
                    lateVendorId, "APPLICATION-LATE", new DateTime(2026, 12, 19, 8, 0, 0, DateTimeKind.Utc),
                    "APPLICATION-EVIDENCE/LATE", applicantRecorderId, "prequal-application-late"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.DeterminePrequalificationApplicationAsync(companyId, tenderIdValue,
                    application.Id, true, "Self-review must fail", "AUTH/PREQUAL/001",
                    applicantRecorderId, "prequal-self-review"));

            var beforeDeadlineLifecycle = new ProcurementLifecycleService(ctx, calendar,
                utcNow: () => new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                beforeDeadlineLifecycle.DeterminePrequalificationApplicationAsync(companyId, tenderIdValue,
                    application.Id, true, "Decision before application window closed",
                    "AUTH/PREQUAL/REVIEW-EARLY", reviewerId, "prequal-decision-early"));

            var decision = await lifecycle.DeterminePrequalificationApplicationAsync(companyId, tenderIdValue,
                application.Id, true, "Eligibility evidence independently checked against published criteria.",
                "AUTH/PREQUAL/REVIEW-001", reviewerId, "prequal-decision-001");
            Assert.Equal("PrequalificationApplicationDetermined", decision.EventType);
            var decisionReplay = await lifecycle.DeterminePrequalificationApplicationAsync(companyId, tenderIdValue,
                application.Id, true, "Eligibility evidence independently checked against published criteria.",
                "AUTH/PREQUAL/REVIEW-001", reviewerId, "prequal-decision-001");
            Assert.Equal(decision.Id, decisionReplay.Id);

            var tenderService = new TenderService(ctx, new ApprovalChainService(ctx),
                new AuditService(ctx), calendar, lifecycle,
                utcNow: () => new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tenderService.SubmitBidAsync(companyId, tenderIdValue, lateVendorId, 100m));
            var eligibleBid = await tenderService.SubmitBidAsync(companyId, tenderIdValue, vendorId, 100m);
            Assert.False(eligibleBid.IsLateRejected);

            var lateTender = new TenderNotice
            {
                CompanyId = companyId,
                TenderNo = "TND-PREQUAL-LATE-001",
                Title = "Controlled late-bid test",
                SubmissionDeadline = new DateTime(2026, 12, 29, 8, 0, 0, DateTimeKind.Utc),
                Status = TenderStatus.Open,
                CreatedBy = issuerId
            };
            ctx.TenderNotices.Add(lateTender);
            await ctx.SaveChangesAsync();
            var afterDeadlineTenderService = new TenderService(ctx, new ApprovalChainService(ctx),
                new AuditService(ctx), calendar, lifecycle,
                utcNow: () => new DateTime(2026, 12, 30, 10, 0, 0, DateTimeKind.Utc));
            var lateBid = await afterDeadlineTenderService.SubmitBidAsync(
                companyId, lateTender.Id, lateVendorId, 100m);
            Assert.True(lateBid.IsLateRejected);

            var progressedTender = await ctx.TenderNotices.SingleAsync(x => x.Id == tenderIdValue);
            progressedTender.Status = TenderStatus.Evaluation;
            await ctx.SaveChangesAsync();
            var advancedStateReplay = await lifecycle.SubmitPrequalificationApplicationAsync(companyId, tenderIdValue,
                vendorId, "APPLICATION-001", new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc),
                "APPLICATION-EVIDENCE/001", applicantRecorderId, "prequal-application-001");
            Assert.Equal(application.Id, advancedStateReplay.Id);
            var advancedDecisionReplay = await lifecycle.DeterminePrequalificationApplicationAsync(companyId, tenderIdValue,
                application.Id, true, "Eligibility evidence independently checked against published criteria.",
                "AUTH/PREQUAL/REVIEW-001", reviewerId, "prequal-decision-001");
            Assert.Equal(decision.Id, advancedDecisionReplay.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                lifecycle.DeterminePrequalificationApplicationAsync(companyId, tenderIdValue,
                    application.Id, false, "A post-evaluation decision change must fail.",
                    "AUTH/PREQUAL/REVIEW-002", reviewerId, "prequal-decision-post-evaluation"));

            var register = await lifecycle.GetPrequalificationRegisterAsync(companyId, tenderIdValue);
            Assert.Equal(new DateOnly(2026, 12, 18), register.ApplicationDeadline);
            Assert.Equal(15, register.MinimumWorkingDays);
            var entry = Assert.Single(register.Applications);
            Assert.Equal("Prequalified", entry.Status);
            Assert.Equal(reviewerId, entry.ReviewedBy);
            Assert.Equal(applicantRecorderId, entry.SubmittedBy);
            Assert.True(await ctx.Vendors.Where(x => x.Id == vendorId).Select(x => x.IsApproved).SingleAsync());
            Assert.All(await lifecycle.GetEventsAsync(companyId, tenderIdValue),
                x => Assert.Equal(64, x.EventHash.Length));
        }

        private static async Task<Guid> GetTenderIdAsync(TestDb db, Guid companyId)
        {
            await using var lookup = db.NewContext(companyId, Guid.Empty);
            return await lookup.TenderNotices.Where(x => x.CompanyId == companyId)
                .Select(x => x.Id).SingleAsync();
        }

        private sealed class RecordingVendorPortalEmailDeliveryService : IEmailDeliveryService
        {
            public bool WasCalled { get; private set; }
            public string? LastRecipient { get; private set; }

            public Task<bool> SendAsync(string recipient, string subject, string body, CancellationToken ct = default)
            {
                WasCalled = true;
                LastRecipient = recipient;
                Assert.Contains("https://portal.example.test/vendor-portal", body, StringComparison.Ordinal);
                Assert.Contains("one-time access token", body, StringComparison.Ordinal);
                return Task.FromResult(true);
            }
        }

        private sealed class TestProcurementAuthorityEvidenceVerifier : IProcurementAuthorityEvidenceVerifier
        {
            public string ProviderCode => "TEST-AUTHORITY";
            public Task<ProcurementAuthorityEvidenceVerificationResult> VerifyAsync(
                ProcurementAuthorityEvidenceVerificationRequest request, CancellationToken ct)
            {
                return Task.FromResult(new ProcurementAuthorityEvidenceVerificationResult(
                    true, ProviderCode, request.ActorId, request.EvidenceReference,
                    "Test adapter authenticated the actor's delegated authority."));
            }
        }

        private sealed class RecordingEmailDeliveryService : IEmailDeliveryService
        {
            public string? Body { get; private set; }
            public Task<bool> SendAsync(string recipient, string subject, string body, CancellationToken ct = default)
            {
                Body = body;
                return Task.FromResult(true);
            }
        }

        private sealed class TestProcurementDocumentStorageVerifier : IProcurementDocumentStorageVerifier
        {
            private readonly bool _returnWrongDigest;
            public TestProcurementDocumentStorageVerifier(bool returnWrongDigest = false) =>
                _returnWrongDigest = returnWrongDigest;
            public string ProviderCode => "TEST-DMS";
            public Task<ProcurementDocumentStorageVerificationResult> VerifyAsync(
                ProcurementDocumentStorageVerificationRequest request, CancellationToken ct)
            {
                var digest = _returnWrongDigest ? new string('0', 64) : request.ExpectedSha256;
                return Task.FromResult(new ProcurementDocumentStorageVerificationResult(
                    true, ProviderCode, digest, 128,
                    "TEST-DMS:VERIFIED:" + request.StorageEvidenceReference, "Test adapter verified the object digest."));
            }
        }

    }
}


namespace ApexERP.Tests
{
    /// <summary>Direct service-level race acceptance for original public-sector budget version allocation.</summary>
    public sealed class PublicSectorBudgetVersionConcurrencyAcceptanceTests
    {
        [PostgresFact]
        public async Task Concurrent_original_budget_submissions_create_exactly_one_original_version()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var accountId = Guid.NewGuid();

            await using (var seed = db.NewContext(null))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "Concurrent budget MDA",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", IsPublicSectorEntity = true
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-CONC",
                    Name = "Concurrent budget vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = accountId, CompanyId = companyId, Code = "5100",
                    Name = "Operating expense", SubType = "EC-01",
                    Type = GlAccountType.Expense, Currency = "USD", IsActive = true
                });
                await seed.SaveChangesAsync();
            }

            async Task<bool> SubmitOriginalAsync()
            {
                await using var context = db.NewContext(companyId, Guid.NewGuid());
                var service = new PublicSectorService(context, new AuditService(context));
                try
                {
                    await service.CreateBudgetVersionAsync(companyId, 2026,
                        PublicSectorBudgetVersionKind.Original, "USD", AccountingBasis.Accrual,
                        "EC-01", "Concurrent budget MDA",
                        new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                        new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                        "Appropriation Act 2026", null,
                        new[]
                        {
                            new PublicSectorService.BudgetVersionLineInput(
                                fundCentreId, accountId, null, "Operating expense", "EC-01", 100m)
                        }, Guid.NewGuid());
                    return true;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }

            var outcomes = await Task.WhenAll(SubmitOriginalAsync(), SubmitOriginalAsync());
            Assert.Single(outcomes.Where(x => x));

            await using var verify = db.NewContext(companyId);
            var versions = await verify.PublicSectorBudgetVersions.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && x.FinancialYear == 2026 &&
                    x.Kind == PublicSectorBudgetVersionKind.Original).ToListAsync();
            var version = Assert.Single(versions);
            Assert.Equal(1, version.VersionNumber);
            Assert.Equal(PublicSectorBudgetVersionStatus.Draft, version.Status);
        }

        [PostgresFact]
        public async Task IPSAS24_accrual_comparison_blocks_actual_only_GL_dimensions_outside_the_approved_budget()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var fundCentreId = Guid.NewGuid();
            var budgetAccountId = Guid.NewGuid();
            var actualOnlyAccountId = Guid.NewGuid();
            var cashAccountId = Guid.NewGuid();
            var budgetVersionId = Guid.NewGuid();

            await using (var seed = db.NewContext(null))
            {
                seed.Companies.Add(new Company
                {
                    Id = companyId, Name = "IPSAS 24 actual-only test entity",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
                });
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 5,
                    StartDate = new DateTime(2026, 5, 1), EndDate = new DateTime(2026, 5, 31)
                });
                seed.FundCentres.Add(new FundCentre
                {
                    Id = fundCentreId, CompanyId = companyId, Code = "VOTE-IPSAS",
                    Name = "IPSAS vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 100m
                });
                seed.GlAccounts.AddRange(
                    new GlAccount
                    {
                        Id = budgetAccountId, CompanyId = companyId, Code = "6100",
                        Name = "Budgeted expense", Type = GlAccountType.Expense,
                        Currency = "USD", IsActive = true
                    },
                    new GlAccount
                    {
                        Id = actualOnlyAccountId, CompanyId = companyId, Code = "6199",
                        Name = "Unbudgeted expense", Type = GlAccountType.Expense,
                        Currency = "USD", IsActive = true
                    },
                    new GlAccount
                    {
                        Id = cashAccountId, CompanyId = companyId, Code = "1000",
                        Name = "Operating bank", Type = GlAccountType.Asset,
                        Currency = "USD", IsActive = true
                    });
                seed.PublicSectorBudgetVersions.Add(new PublicSectorBudgetVersion
                {
                    Id = budgetVersionId, CompanyId = companyId, FinancialYear = 2026,
                    VersionNumber = 1, Kind = PublicSectorBudgetVersionKind.Original,
                    Status = PublicSectorBudgetVersionStatus.Approved, Currency = "USD",
                    AccountingBasis = AccountingBasis.Accrual,
                    ClassificationBasis = "IPSAS economic classification",
                    EntityScope = "Registered entity", PeriodStart = new DateTime(2026, 1, 1),
                    PeriodEnd = new DateTime(2027, 1, 1), AuthorityReference = "AUTH-IPSAS-001",
                    Lines = new List<PublicSectorBudgetVersionLine>
                    {
                        new()
                        {
                            Id = Guid.NewGuid(), CompanyId = companyId, BudgetVersionId = budgetVersionId,
                            FundCentreId = fundCentreId, GlAccountId = budgetAccountId,
                            LineNumber = 1, Description = "Budgeted programme expense",
                            ClassificationCode = "EXP-01", Amount = 100m
                        }
                    }
                });
                var journal = new JournalEntry
                {
                    CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "IPSAS-ACTUAL-ONLY", EntryDate = new DateTime(2026, 5, 20),
                    Source = JournalSource.Manual, Status = JournalStatus.Posted
                };
                seed.JournalEntries.Add(journal);
                seed.JournalLines.AddRange(
                    new JournalLine
                    {
                        JournalEntryId = journal.Id, GlAccountId = budgetAccountId,
                        Debit = 60m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 60m,
                        FundCentreId = fundCentreId
                    },
                    new JournalLine
                    {
                        JournalEntryId = journal.Id, GlAccountId = actualOnlyAccountId,
                        Debit = 25m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 25m,
                        FundCentreId = fundCentreId
                    },
                    new JournalLine
                    {
                        JournalEntryId = journal.Id, GlAccountId = cashAccountId,
                        Credit = 85m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 85m
                    });
                await seed.SaveChangesAsync();
            }

            await using var context = db.NewContext(companyId);
            var service = new PublicSectorService(context, new AuditService(context));
            var comparison = await service.GetBudgetComparisonAsync(companyId, 2026);
            Assert.False(comparison.ComparableActualsAvailable);
            Assert.Contains("outside the approved budget dimensions", comparison.ComparabilityMessage,
                StringComparison.OrdinalIgnoreCase);
        }

    }
}
