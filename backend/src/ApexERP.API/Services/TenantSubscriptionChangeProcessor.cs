using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Services;

/// <summary>
/// Applies customer-approved subscription plan/limit changes at their effective UTC instant.
/// Uses a conditional database update so multiple API instances cannot apply the same change twice.
/// </summary>
public sealed class TenantSubscriptionChangeProcessor : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TenantSubscriptionChangeProcessor> _logger;

    public TenantSubscriptionChangeProcessor(IServiceScopeFactory scopeFactory,
        ILogger<TenantSubscriptionChangeProcessor> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessDueChangesAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogError(ex, "Subscription plan-change processing failed."); }
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    public async Task ProcessDueChangesAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApexErpDbContext>();
        using var system = db.SystemAccessScope("subscription processor: apply effective-dated plan changes");
        // Render auto-deploys the API when main advances. During the brief interval
        // before the managed-Neon migration job applies the additive schedule columns,
        // defer processing instead of flooding production logs with missing-column errors.
        var scheduleColumns = await db.Database.SqlQueryRaw<int>(
            "SELECT count(*)::int AS \"Value\" FROM information_schema.columns " +
            "WHERE table_schema = 'public' AND table_name = 'TenantSubscriptions' " +
            "AND column_name IN ('PendingPlanId', 'PendingPlanEffectiveAt', 'PendingSeatOverride', 'PendingCompanyOverride')")
            .SingleAsync(ct);
        if (scheduleColumns != 4)
        {
            _logger.LogWarning("Subscription change processor is waiting for migration 20261213100000_AddSubscriptionLifecycleIntegrity.");
            return;
        }
        var now = DateTime.UtcNow;
        var due = await db.TenantSubscriptions.AsNoTracking()
            .Where(x => x.PendingPlanId != null && x.PendingPlanEffectiveAt <= now)
            .OrderBy(x => x.PendingPlanEffectiveAt)
            .Select(x => new { x.Id, x.TenantId, PreviousPlanId = x.PlanId, NewPlanId = x.PendingPlanId!.Value })
            .Take(50).ToListAsync(ct);

        foreach (var item in due)
        {
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(ct) : null;
            await db.AcquireTenantCapacityLockAsync(item.TenantId, "subscription-commercial", ct);
            var changed = await db.TenantSubscriptions
                .Where(x => x.Id == item.Id && x.PendingPlanId == item.NewPlanId &&
                    x.PendingPlanEffectiveAt <= now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.PlanId, x => x.PendingPlanId!.Value)
                    .SetProperty(x => x.SeatOverride, x => x.PendingSeatOverride ?? x.SeatOverride)
                    .SetProperty(x => x.CompanyOverride, x => x.PendingCompanyOverride ?? x.CompanyOverride)
                    .SetProperty(x => x.PendingPlanId, (Guid?)null)
                    .SetProperty(x => x.PendingPlanEffectiveAt, (DateTime?)null)
                    .SetProperty(x => x.PendingSeatOverride, (int?)null)
                    .SetProperty(x => x.PendingCompanyOverride, (int?)null), ct);

            if (changed == 1)
            {
                db.PlatformAuditEvents.Add(new PlatformAuditEvent
                {
                    TenantId = item.TenantId,
                    Action = "subscription.plan-change.applied",
                    TargetType = "TenantSubscription",
                    TargetId = item.Id.ToString(),
                    Outcome = "Succeeded",
                    DetailsJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        previousPlanId = item.PreviousPlanId,
                        newPlanId = item.NewPlanId,
                        effectiveAt = now
                    })
                });
                await db.SaveChangesAsync(ct);
            }
            if (transaction is not null) await transaction.CommitAsync(ct);
        }
    }
}
