using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Academy.Api.Infrastructure.Tenancy;

public sealed class SubscriptionOptions
{
    public const string Section = "Subscription";

    /// <summary>Days after the paid period ends during which the academy keeps working while it settles the invoice.</summary>
    public int GraceDays { get; set; } = 7;
    /// <summary>How many days before the period ends the renewal invoice is raised.</summary>
    public int InvoiceLeadDays { get; set; } = 7;
    /// <summary>Trial given when the owner does not choose one. 0: academies start on their plan straight away.</summary>
    public int DefaultTrialDays { get; set; } = 0;
}

/// <summary>Whether an academy may use the product right now, and the facts the UI needs to explain why not.</summary>
public sealed record TenantAccess(
    bool Allowed,
    string Status,
    string? Reason,
    string TenantName,
    string TenantCode,
    string? PlanName,
    DateOnly? PeriodEnd,
    bool InGrace,
    int? MaxStudents,
    int? MaxUsers,
    string Tagline,
    int? LogoVersion,
    int? MaxFaculty = null,
    int? MaxReceiptEmailsPerMonth = null,
    bool Free = false,
    bool Lapsed = false,
    string ShortAddress = "",
    string PublicPhone = "");

public static class TenantAccessRules
{
    /// <summary>Pure decision so it can be unit-tested without a database.</summary>
    /// <param name="free">A free subscription (price 0) never expires; only suspension or cancellation stops it.</param>
    public static (bool Allowed, bool InGrace, string? Reason) Evaluate(
        TenantStatus tenantStatus, SubscriptionStatus? subscriptionStatus, DateOnly? periodEnd, DateOnly today, int graceDays, bool free = false)
    {
        if (tenantStatus == TenantStatus.Suspended)
            return (false, false, "This academy has been suspended. Contact the platform administrator.");
        if (subscriptionStatus is null || periodEnd is null)
            return (false, false, "This academy has no subscription yet.");
        if (subscriptionStatus == SubscriptionStatus.Cancelled)
            return (false, false, "The subscription has been cancelled.");
        if (free)
            return (true, false, null);
        if (today <= periodEnd)
            return (true, false, null);
        if (today <= periodEnd.Value.AddDays(graceDays))
            return (true, true, "Subscription payment is overdue. Access will stop when the grace period ends.");
        return (false, false, "The subscription has expired. Pay the outstanding invoice to restore access.");
    }

    /// <summary>
    /// A paid plan or trial whose time is up moves to the Free plan instead of locking the academy out: a trial on the
    /// day after it ends, a paid plan when its grace period ends. Suspended academies and cancelled subscriptions stay
    /// as they are; those are decisions the platform made.
    /// </summary>
    public static bool ShouldMoveToFree(
        TenantStatus tenantStatus, SubscriptionStatus? subscriptionStatus, DateOnly? periodEnd, DateOnly today, int graceDays, bool free)
    {
        if (tenantStatus != TenantStatus.Active || free || subscriptionStatus is null or SubscriptionStatus.Cancelled || periodEnd is null)
            return false;
        return subscriptionStatus == SubscriptionStatus.Trialing ? today > periodEnd : today > periodEnd.Value.AddDays(graceDays);
    }
}

public sealed class TenantAccessService(
    AcademyDbContext db, IMemoryCache cache, IOptions<SubscriptionOptions> options, IServiceScopeFactory scopes, ILogger<TenantAccessService> logger)
{
    private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(30);
    /// <summary>How long to wait before trying again when an academy could not be moved to Free (no active Free plan).</summary>
    private static readonly TimeSpan RetryMoveAfter = TimeSpan.FromMinutes(5);
    /// <summary>One move at a time, so two requests arriving together do not both move the academy and email twice.</summary>
    private static readonly SemaphoreSlim MoveGate = new(1, 1);

    /// <summary>
    /// The academy's access. A paid plan or trial whose time is up is moved to the Free plan here, on its first request,
    /// rather than waiting for the billing job, so the academy keeps working.
    /// </summary>
    public async Task<TenantAccess?> GetAsync(Guid tenantId, CancellationToken ct)
    {
        var state = await CachedAsync(tenantId, ct);
        if (state is not { Lapsed: true } || cache.TryGetValue(NoMoveKey(tenantId), out _)) return state;

        if (await MoveToFreeAsync(tenantId, ct))
        {
            Invalidate(tenantId);
            return await CachedAsync(tenantId, ct);
        }
        cache.Set(NoMoveKey(tenantId), true, RetryMoveAfter);
        return state;
    }

    private Task<TenantAccess?> CachedAsync(Guid tenantId, CancellationToken ct) =>
        cache.GetOrCreateAsync(CacheKey(tenantId), async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTime;
            return await LoadAsync(tenantId, ct);
        });

    /// <summary>Moves a lapsed subscription to Free in its own scope, so nothing the request has tracked is saved with it.</summary>
    private async Task<bool> MoveToFreeAsync(Guid tenantId, CancellationToken ct)
    {
        await MoveGate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var scoped = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
            var subscription = await scoped.Subscriptions.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.TenantId == tenantId, CancellationToken.None);
            var tenantStatus = await scoped.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId).Select(t => t.Status).FirstOrDefaultAsync(CancellationToken.None);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            // Checked again under the gate: another request may have moved it already.
            if (subscription is null || !TenantAccessRules.ShouldMoveToFree(tenantStatus, subscription.Status, subscription.CurrentPeriodEnd,
                    today, options.Value.GraceDays, subscription.Price <= 0))
                return subscription is not null;

            var why = subscription.Status == SubscriptionStatus.Trialing ? "Your free trial has ended" : "The invoice for your plan was not paid in time";
            var moved = await scope.ServiceProvider.GetRequiredService<BillingService>().MoveToFreeAsync(subscription, why, CancellationToken.None);
            if (moved) logger.LogInformation("Academy {TenantId} moved to the Free plan on its next request: {Why}", tenantId, why);
            return moved;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not move academy {TenantId} to the Free plan", tenantId);
            return false;
        }
        finally
        {
            MoveGate.Release();
        }
    }

    public void Invalidate(Guid tenantId) => cache.Remove(CacheKey(tenantId));

    private async Task<TenantAccess?> LoadAsync(Guid tenantId, CancellationToken ct)
    {
        var row = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => new
            {
                t.Name,
                t.Code,
                t.Status,
                t.Tagline,
                t.LogoVersion,
                t.ShortAddress,
                t.PublicPhone,
                Subscription = db.Subscriptions
                    .Where(s => s.TenantId == t.Id)
                    .Select(s => new
                    {
                        s.Status, s.CurrentPeriodEnd, s.Price, PlanName = s.Plan.Name, s.Plan.MaxStudents, s.Plan.MaxUsers,
                        s.Plan.MaxFaculty, s.Plan.MaxReceiptEmailsPerMonth
                    })
                    .FirstOrDefault()
            })
            .FirstOrDefaultAsync(ct);
        if (row is null) return null;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var (allowed, inGrace, reason) = TenantAccessRules.Evaluate(
            row.Status, row.Subscription?.Status, row.Subscription?.CurrentPeriodEnd, today, options.Value.GraceDays,
            free: row.Subscription is { Price: <= 0 });

        var status = row.Status == TenantStatus.Suspended ? "Suspended"
            : row.Subscription is null ? "None"
            : !allowed ? "Expired"
            : inGrace ? "PastDue"
            : row.Subscription.Status.ToString();

        return new TenantAccess(allowed, status, reason, row.Name, row.Code, row.Subscription?.PlanName,
            row.Subscription?.CurrentPeriodEnd, inGrace, row.Subscription?.MaxStudents, row.Subscription?.MaxUsers,
            row.Tagline, row.LogoVersion,
            row.Subscription?.MaxFaculty, row.Subscription?.MaxReceiptEmailsPerMonth, row.Subscription is { Price: <= 0 },
            TenantAccessRules.ShouldMoveToFree(row.Status, row.Subscription?.Status, row.Subscription?.CurrentPeriodEnd, today,
                options.Value.GraceDays, row.Subscription is { Price: <= 0 }),
            row.ShortAddress, row.PublicPhone);
    }

    private static string CacheKey(Guid tenantId) => $"tenant-access:{tenantId}";
    private static string NoMoveKey(Guid tenantId) => $"tenant-access-no-free:{tenantId}";
}
