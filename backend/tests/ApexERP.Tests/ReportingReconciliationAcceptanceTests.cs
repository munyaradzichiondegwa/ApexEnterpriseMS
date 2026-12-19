using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReportingReconciliationAcceptanceTests
{
    [PostgresFact]
    public async Task Public_sector_reconciliation_accepts_a_contiguous_commitment_ledger_with_source_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedCommitmentScenarioAsync(db, sequenceGap: false);

        await using var ctx = db.NewContext(scenario.CompanyId);
        var service = new ReconciliationService(ctx, null!, null!, null!, new AuditService(ctx));
        var run = await service.RunAsync(scenario.CompanyId, "PublicSector",
            new DateTime(2026, 12, 31), Guid.NewGuid());

        Assert.Equal("Reconciled", run.Status);
        Assert.Contains("append-only commitment ledger", run.Explanation,
            StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Public_sector_reconciliation_rejects_a_commitment_ledger_with_a_sequence_gap()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedCommitmentScenarioAsync(db, sequenceGap: true);

        await using var ctx = db.NewContext(scenario.CompanyId);
        var service = new ReconciliationService(ctx, null!, null!, null!, new AuditService(ctx));
        var run = await service.RunAsync(scenario.CompanyId, "PublicSector",
            new DateTime(2026, 12, 31), Guid.NewGuid());

        Assert.Equal("Unreconciled", run.Status);
        Assert.Contains("append-only commitment ledger", run.Explanation,
            StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<CommitmentScenario> SeedCommitmentScenarioAsync(TestDb db, bool sequenceGap)
    {
        var companyId = Guid.NewGuid();
        var fundCentreId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var purchaseOrderId = Guid.NewGuid();
        var commitmentId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var occurredAt = new DateTime(2026, 2, 1, 10, 0, 0, DateTimeKind.Utc);

        await using var seed = db.NewContext(null);
        seed.Companies.Add(new Company
        {
            Id = companyId, Name = "Commitment reconciliation company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        seed.Vendors.Add(new Vendor
        {
            Id = vendorId, CompanyId = companyId, Code = "V-RECON",
            Name = "Reconciliation supplier"
        });
        seed.FundCentres.Add(new FundCentre
        {
            Id = fundCentreId, CompanyId = companyId, Code = "VOTE-RECON",
            Name = "Reconciliation vote", Level = FundCentreLevel.Vote,
            FinancialYear = 2026, AppropriationAmount = 1000m
        });
        seed.PurchaseOrders.Add(new PurchaseOrder
        {
            Id = purchaseOrderId, CompanyId = companyId, VendorId = vendorId,
            PoNo = "PO-RECON-001", IssueDate = new DateTime(2026, 1, 15),
            Status = PurchaseOrderStatus.Approved, Total = 100m, Currency = "USD",
            FundCentreId = fundCentreId
        });
        seed.Commitments.Add(new Commitment
        {
            Id = commitmentId, CompanyId = companyId, FundCentreId = fundCentreId,
            PurchaseOrderId = purchaseOrderId, Amount = 100m, RealisedAmount = 0m,
            Status = CommitmentStatus.Active, CommittedDate = new DateTime(2026, 1, 15)
        });
        seed.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
        {
            CompanyId = companyId, CommitmentId = commitmentId, Sequence = 1,
            EventType = "Created", AmountDelta = 100m, RealisedAmountDelta = 0m,
            OutstandingAmount = 100m, Reason = "Initial approved purchase order commitment",
            SourceReference = "PO:PO-RECON-001", ActorId = actorId, OccurredAtUtc = occurredAt
        });
        await seed.SaveChangesAsync();
        if (sequenceGap)
        {
            // The database trigger rejects sequence gaps before they can enter the ledger.
            var commitment = await seed.Commitments.SingleAsync(x => x.Id == commitmentId);
            commitment.RealisedAmount = 10m;
            await seed.SaveChangesAsync();
            seed.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
            {
                CompanyId = companyId, CommitmentId = commitmentId, Sequence = 3,
                EventType = "Realised", AmountDelta = 0m, RealisedAmountDelta = 10m,
                OutstandingAmount = 90m, Reason = "Realisation with a deliberate sequence gap",
                SourceReference = "AP:RECONCILIATION-TEST", ActorId = actorId,
                OccurredAtUtc = occurredAt.AddMinutes(5)
            });
            await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() => seed.SaveChangesAsync());
            return new CommitmentScenario(companyId);
        }
        return new CommitmentScenario(companyId);
    }

    private sealed record CommitmentScenario(Guid CompanyId);
}
