using System.Net;
using System.Net.Http.Json;
using System.Text;
using Academy.Api.Domain;
using Academy.Api.Features;
using Academy.Api.Infrastructure;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Infrastructure.Tenancy;
using Academy.Api.Infrastructure.Web;
using Academy.Api.Tests.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Academy.Api.Tests;

/// <summary>Rules that need no database: when the jobs run, when a plan moves to Free, the website proxy's secret.</summary>
public sealed class ScheduleRuleTests
{
    private static DateTime Utc(string indianTime) =>
        DateTime.SpecifyKind(DateTime.Parse(indianTime, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc) - AcademyClock.Offset;

    [Theory]
    [InlineData("2026-12-05T08:00:00", 60)]        // before the first run: 9 AM
    [InlineData("2026-12-05T09:00:00", 120)]       // exactly on a run: the next one, never zero
    [InlineData("2026-12-05T12:10:00", 50)]        // 1 PM
    [InlineData("2026-12-05T22:59:00", 1)]         // 11 PM
    [InlineData("2026-12-05T23:30:00", 570)]       // after the last run: 9 AM the next day
    [InlineData("2026-12-05T00:00:00", 540)]
    public void Jobs_run_eight_times_a_day_indian_time(string indianNow, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), QuietSchedule.UntilNextRun(Utc(indianNow)));
    }

    [Fact]
    public void A_class_from_an_earlier_indian_day_counts_as_forgotten()
    {
        var clock = new FacultyClock { InAtUtc = Utc("2026-12-04T23:50:00") };
        Assert.True(ClassWatchService.FromEarlierDay(clock, Utc("2026-12-05T00:10:00")));
        Assert.False(ClassWatchService.FromEarlierDay(clock, Utc("2026-12-04T23:59:00")));
    }

    [Fact]
    public void Lapsed_plans_and_trials_move_to_free_but_platform_decisions_stay()
    {
        var today = new DateOnly(2026, 12, 5);
        bool Move(TenantStatus tenant, SubscriptionStatus? status, int endDaysAgo, bool free = false) =>
            TenantAccessRules.ShouldMoveToFree(tenant, status, today.AddDays(-endDaysAgo), today, graceDays: 7, free);

        Assert.False(Move(TenantStatus.Active, SubscriptionStatus.Trialing, 0));      // last day of the trial
        Assert.True(Move(TenantStatus.Active, SubscriptionStatus.Trialing, 1));       // the day after
        Assert.False(Move(TenantStatus.Active, SubscriptionStatus.PastDue, 7));       // paid plan, still in grace
        Assert.True(Move(TenantStatus.Active, SubscriptionStatus.PastDue, 8));
        Assert.True(Move(TenantStatus.Active, SubscriptionStatus.Active, 30));        // the billing job never ran
        Assert.False(Move(TenantStatus.Suspended, SubscriptionStatus.PastDue, 30));
        Assert.False(Move(TenantStatus.Active, SubscriptionStatus.Cancelled, 30));
        Assert.False(Move(TenantStatus.Active, SubscriptionStatus.Active, 400, free: true));
        Assert.False(Move(TenantStatus.Active, null, 30));
    }

    [Fact]
    public void The_visitor_address_from_the_website_proxy_is_trusted_only_with_the_secret()
    {
        var key = Encoding.UTF8.GetBytes("a-long-shared-secret");
        HeaderDictionary Headers(string givenKey, string ip) => new() { [FrontendProxy.KeyHeader] = givenKey, [FrontendProxy.ClientIpHeader] = ip };

        Assert.True(FrontendProxy.TryClientIp(Headers("a-long-shared-secret", "203.0.113.7"), key, out var address));
        Assert.Equal("203.0.113.7", address!.ToString());
        Assert.False(FrontendProxy.TryClientIp(Headers("wrong", "203.0.113.7"), key, out _));
        Assert.False(FrontendProxy.TryClientIp(Headers("a-long-shared-secret", "not an address"), key, out _));
        Assert.False(FrontendProxy.TryClientIp(new HeaderDictionary(), key, out _));
    }

    [Theory]
    [InlineData("ojas-web.pages.dev", true)]
    [InlineData("localhost:5181", true)]
    [InlineData("", false)]
    [InlineData("a.com, b.com", false)]
    [InlineData("evil.com/path", false)]
    [InlineData("user@evil.com", false)]
    public void Only_a_plain_website_address_is_taken_from_the_proxy(string value, bool ok)
    {
        var headers = new HeaderDictionary { ["X-Forwarded-Host"] = value };
        Assert.Equal(ok, FrontendProxy.TryWebsiteHost(headers, out var host));
        if (ok) Assert.Equal(value, host.Value);
    }
}

/// <summary>The same rules end to end, against the database.</summary>
[Collection(AppCollection.Name)]
public sealed class ScheduleAndAccessTests(AppFactory factory)
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private Task SetSubscriptionAsync(TestAcademy academy, SubscriptionStatus status, DateOnly periodEnd) => factory.WithDbAsync(async db =>
    {
        var subscription = await db.Subscriptions.IgnoreQueryFilters().SingleAsync(s => s.TenantId == academy.Id);
        subscription.Status = status;
        subscription.Price = 999;
        subscription.CurrentPeriodStart = periodEnd.AddMonths(-1);
        subscription.CurrentPeriodEnd = periodEnd;
        return await db.SaveChangesAsync();
    });

    /// <summary>Access is cached briefly; an owner action clears the cache without touching the subscription.</summary>
    private static Task RefreshAccessAsync(TestAcademy academy) =>
        academy.Owner.PostAsJsonAsync($"/api/platform/tenants/{academy.Id}/activate", new { });

    private Task<(string PlanCode, decimal Price, SubscriptionStatus Status)> SubscriptionAsync(TestAcademy academy) => factory.WithDbAsync(async db =>
    {
        var s = await db.Subscriptions.IgnoreQueryFilters().Include(x => x.Plan).SingleAsync(x => x.TenantId == academy.Id);
        return (s.Plan.Code, s.Price, s.Status);
    });

    [Fact]
    public async Task A_lapsed_paid_plan_moves_to_free_on_the_academys_next_request()
    {
        var academy = await factory.NewAcademyAsync();
        await SetSubscriptionAsync(academy, SubscriptionStatus.Active, Today.AddDays(-3));
        await RefreshAccessAsync(academy);
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.GetAsync("/api/students")).StatusCode);
        Assert.True((await academy.Admin.GetJsonAsync("/api/auth/session"))["access"]!["inGrace"]!.GetValue<bool>());
        Assert.NotEqual(PlanCodes.Free, (await SubscriptionAsync(academy)).PlanCode);

        // Grace over and the billing job has not run: the request itself moves the academy to Free and goes through.
        await SetSubscriptionAsync(academy, SubscriptionStatus.PastDue, Today.AddDays(-30));
        await RefreshAccessAsync(academy);
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.GetAsync("/api/students")).StatusCode);
        Assert.Equal((PlanCodes.Free, 0m, SubscriptionStatus.Active), await SubscriptionAsync(academy));
        var access = (await academy.Admin.GetJsonAsync("/api/auth/session"))["access"]!;
        Assert.True(access["allowed"]!.GetValue<bool>());
        Assert.False(access["inGrace"]!.GetValue<bool>());

        var told = await factory.WithDbAsync(db => db.EmailMessages.IgnoreQueryFilters()
            .CountAsync(m => m.TenantId == academy.Id && m.Subject.Contains("Free")));
        Assert.Equal(1, told);
    }

    [Fact]
    public async Task An_ended_trial_moves_to_free_when_the_academy_signs_in()
    {
        var academy = await factory.NewAcademyAsync();
        await factory.WithDbAsync(async db =>
        {
            var s = await db.Subscriptions.IgnoreQueryFilters().SingleAsync(x => x.TenantId == academy.Id);
            s.CurrentPeriodEnd = Today.AddDays(-1);
            return await db.SaveChangesAsync();
        });
        await RefreshAccessAsync(academy);

        var access = (await academy.Admin.GetJsonAsync("/api/auth/session"))["access"]!;
        Assert.True(access["allowed"]!.GetValue<bool>());
        Assert.Equal(PlanCodes.Free, (await SubscriptionAsync(academy)).PlanCode);
    }

    [Fact]
    public async Task A_cancelled_subscription_stays_locked()
    {
        var academy = await factory.NewAcademyAsync();
        await SetSubscriptionAsync(academy, SubscriptionStatus.Cancelled, Today.AddDays(-30));
        await RefreshAccessAsync(academy);

        Assert.Equal(HttpStatusCode.PaymentRequired, (await academy.Admin.GetAsync("/api/students")).StatusCode);
        Assert.NotEqual(PlanCodes.Free, (await SubscriptionAsync(academy)).PlanCode);
    }

    [Fact]
    public async Task Clocking_in_closes_the_teachers_own_class_left_running_from_an_earlier_day()
    {
        var academy = await factory.NewAcademyAsync();
        var facultyId = await FacultyPortalTests.FacultyAsync(academy, rate: 600);
        var portal = await FacultyPortalTests.PortalAsync(academy, facultyId);
        async Task<HttpStatusCode> ClockInAsync()
        {
            var code = (await academy.Admin.GetJsonAsync("/api/attendance/qr"))["code"]!.GetValue<string>();
            return (await portal.PostAsJsonAsync("/api/me/faculty/clock/in", new { method = "Qr", code })).StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await ClockInAsync());
        // Still running today: clocking in again is refused.
        Assert.Equal(HttpStatusCode.Conflict, await ClockInAsync());

        // Left running since yesterday evening: the new clock-in closes it at midnight, unpaid, and starts the new class.
        var midnight = AcademyClock.UtcStartOf(AcademyClock.LocalDate(DateTime.UtcNow));
        await factory.WithDbAsync(db => db.FacultyClocks.IgnoreQueryFilters()
            .Where(c => c.FacultyId == facultyId && c.OutAtUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.InAtUtc, midnight.AddHours(-4))));
        Assert.Equal(HttpStatusCode.OK, await ClockInAsync());

        var clocks = await factory.WithDbAsync(db => db.FacultyClocks.IgnoreQueryFilters()
            .Where(c => c.FacultyId == facultyId).OrderBy(c => c.InAtUtc).ToListAsync());
        Assert.Equal(2, clocks.Count);
        Assert.Equal(ClockMethod.Auto, clocks[0].OutMethod);
        Assert.Equal(midnight, clocks[0].OutAtUtc);
        Assert.Null(clocks[1].OutAtUtc);
        var emailed = await factory.WithDbAsync(db => db.EmailMessages.IgnoreQueryFilters()
            .CountAsync(m => m.TenantId == academy.Id && m.Subject == "Your class was not clocked out"));
        Assert.Equal(1, emailed);
    }

    [Fact]
    public async Task Signing_in_through_the_website_proxy_passes_the_cross_site_check_only_with_the_secret()
    {
        async Task<HttpStatusCode> SignInAsync(bool withKey)
        {
            var browser = factory.NewBrowser();
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new { academyCode = (string?)null, email = AppFactory.OwnerEmail, password = AppFactory.Password }),
            };
            // What the Cloudflare function sends: the browser's Origin is the website, the Host is the server.
            request.Headers.Add("Origin", "https://ojas-web.pages.dev");
            request.Headers.Add("X-Forwarded-Host", "ojas-web.pages.dev");
            if (withKey)
            {
                request.Headers.Add(FrontendProxy.KeyHeader, AppFactory.ProxyKey);
                request.Headers.Add(FrontendProxy.ClientIpHeader, "203.0.113.9");
            }
            return (await browser.SendAsync(request)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await SignInAsync(withKey: true));
        // Anyone else claiming to be the website is still treated as another site.
        Assert.Equal(HttpStatusCode.Forbidden, await SignInAsync(withKey: false));
    }

    [Fact]
    public async Task The_app_is_told_the_websites_address_for_the_links_it_makes()
    {
        // Without App:PublicBaseUrl it is the address the request came to; on Render it is the Cloudflare address.
        var site = await factory.NewBrowser().GetJsonAsync("/api/auth/site");
        Assert.Equal("http://localhost", site["baseUrl"]!.GetValue<string>());
    }

    [Fact]
    public async Task Sign_in_keys_are_kept_in_the_database_so_a_restart_keeps_people_signed_in()
    {
        // Protecting anything creates the key ring in the database if this test run has none yet.
        var protectedText = factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("hello");
        await factory.OwnerAsync();
        Assert.True(await factory.WithDbAsync(db => db.SignInKeys.CountAsync()) >= 1);

        // A second server reading the same database (a restart, a new deploy) can read what this one protected.
        var repository = new DbSignInKeyRepository(factory.Services.GetRequiredService<IServiceScopeFactory>());
        var services = new ServiceCollection();
        services.AddDataProtection().SetApplicationName("AcademyFlow");
        services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(o => o.XmlRepository = repository);
        using var second = services.BuildServiceProvider();
        Assert.Equal("hello", second.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Unprotect(protectedText));
    }
}
