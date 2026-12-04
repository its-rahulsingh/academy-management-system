using System.Globalization;
using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Ai;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Features;

/// <summary>
/// The owner's AI cost report: what Claude cost for every academy, month by month, against what the academies paid
/// (credit packs bought, and their subscriptions). Costs come from the tokens Claude reported for each conversion at
/// Anthropic's price; rupees use <c>Teaching:InrPerUsd</c>. Counts and totals only, no academy's own records.
/// </summary>
public static class PlatformAiCost
{
    private static string MonthLabel(DateOnly d) => d.ToString("MMM yyyy", CultureInfo.InvariantCulture);

    public static async Task<IResult> Report(int? months, AcademyDbContext db, AiCatalog catalog, CancellationToken ct)
    {
        var count = Math.Clamp(months ?? 6, 1, 24);
        var today = AcademyClock.LocalDate(DateTime.UtcNow);
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-(count - 1));
        var fromUtc = AcademyClock.UtcStartOf(first);
        var rate = catalog.InrPerUsd;
        static DateOnly MonthOf(DateTime utc) { var d = AcademyClock.LocalDate(utc); return new DateOnly(d.Year, d.Month, 1); }

        var tenants = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .Select(t => new { t.Id, t.Name, t.Code }).ToListAsync(ct);
        var plans = await db.Subscriptions.IgnoreQueryFilters().AsNoTracking()
            .Select(s => new { s.TenantId, PlanName = s.Plan.Name, s.Plan.AiCreditsPerMonth }).ToListAsync(ct);
        var planOf = plans.GroupBy(p => p.TenantId).ToDictionary(g => g.Key, g => g.First());

        var entries = await db.AiCreditEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.CreatedAtUtc >= fromUtc && (e.Kind == AiCreditKind.Charge || e.Kind == AiCreditKind.Grant))
            .Select(e => new { e.TenantId, e.Kind, e.Credits, e.Tier, e.CostUsd, e.CreatedAtUtc }).ToListAsync(ct);
        var charges = entries.Where(e => e.Kind == AiCreditKind.Charge).ToList();
        var grants = entries.Where(e => e.Kind == AiCreditKind.Grant).ToList();

        var paid = await db.SubscriptionInvoices.IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.Status == InvoiceStatus.Paid && i.PaidAtUtc >= fromUtc)
            .Select(i => new { i.TenantId, i.Amount, i.AiCredits, PaidAtUtc = i.PaidAtUtc!.Value }).ToListAsync(ct);
        var packs = paid.Where(i => i.AiCredits != null).ToList();
        var subscriptions = paid.Where(i => i.AiCredits == null).ToList();

        decimal Inr(decimal usd) => decimal.Round(usd * rate, 2);

        var monthList = new List<object>();
        for (var m = first; m <= today; m = m.AddMonths(1))
        {
            var mc = charges.Where(c => MonthOf(c.CreatedAtUtc) == m).ToList();
            var cost = mc.Sum(c => c.CostUsd);
            monthList.Add(new
            {
                month = m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                label = MonthLabel(m),
                conversions = mc.Count,
                academies = mc.Select(c => c.TenantId).Distinct().Count(),
                costUsd = decimal.Round(cost, 4),
                costInr = Inr(cost),
                credits = decimal.Round(mc.Sum(c => c.Credits), 2),
                packRevenue = packs.Where(p => MonthOf(p.PaidAtUtc) == m).Sum(p => p.Amount),
                subscriptionRevenue = subscriptions.Where(p => MonthOf(p.PaidAtUtc) == m).Sum(p => p.Amount),
            });
        }

        var academies = tenants.Select(t =>
        {
            var tc = charges.Where(c => c.TenantId == t.Id).ToList();
            var cost = tc.Sum(c => c.CostUsd);
            var packRevenue = packs.Where(p => p.TenantId == t.Id).Sum(p => p.Amount);
            var subRevenue = subscriptions.Where(p => p.TenantId == t.Id).Sum(p => p.Amount);
            var revenue = packRevenue + subRevenue;
            var plan = planOf.GetValueOrDefault(t.Id);
            return new
            {
                tenantId = t.Id,
                academy = t.Name,
                code = t.Code,
                plan = plan?.PlanName ?? "",
                monthlyCredits = plan?.AiCreditsPerMonth,
                conversions = tc.Count,
                costUsd = decimal.Round(cost, 4),
                costInr = Inr(cost),
                credits = decimal.Round(tc.Sum(c => c.Credits), 2),
                grantedCredits = decimal.Round(grants.Where(g => g.TenantId == t.Id).Sum(g => g.Credits), 2),
                packRevenue,
                subscriptionRevenue = subRevenue,
                revenue,
                // What is left of what the academy paid once its AI is paid for; negative when AI cost more.
                marginAfterAi = revenue - Inr(cost),
                aiSharePercent = revenue > 0 ? (decimal?)decimal.Round(Inr(cost) / revenue * 100, 1) : null,
                byModel = tc.GroupBy(c => c.Tier).Select(g => new { tier = g.Key, conversions = g.Count(), costUsd = decimal.Round(g.Sum(c => c.CostUsd), 4) })
                    .OrderByDescending(x => x.costUsd).ToList(),
            };
        })
        .Where(a => a.conversions > 0 || a.revenue > 0 || a.grantedCredits > 0)
        .OrderByDescending(a => a.costUsd).ThenBy(a => a.academy).ToList();

        var totalCost = charges.Sum(c => c.CostUsd);
        var totalPacks = packs.Sum(p => p.Amount);
        var totalSubs = subscriptions.Sum(p => p.Amount);
        return Results.Ok(new
        {
            inrPerUsd = rate,
            from = first,
            to = today,
            totals = new
            {
                conversions = charges.Count,
                costUsd = decimal.Round(totalCost, 4),
                costInr = Inr(totalCost),
                credits = decimal.Round(charges.Sum(c => c.Credits), 2),
                grantedCredits = decimal.Round(grants.Sum(g => g.Credits), 2),
                packRevenue = totalPacks,
                subscriptionRevenue = totalSubs,
                marginAfterAi = totalPacks + totalSubs - Inr(totalCost),
                aiSharePercent = totalPacks + totalSubs > 0 ? (decimal?)decimal.Round(Inr(totalCost) / (totalPacks + totalSubs) * 100, 1) : null,
                packsCoverPercent = totalCost > 0 ? (decimal?)decimal.Round(totalPacks / Inr(totalCost) * 100, 0) : null,
            },
            byModel = charges.GroupBy(c => c.Tier).Select(g => new
            {
                tier = g.Key,
                conversions = g.Count(),
                costUsd = decimal.Round(g.Sum(c => c.CostUsd), 4),
                averageInr = g.Any() ? decimal.Round(Inr(g.Sum(c => c.CostUsd)) / g.Count(), 2) : 0,
            }).OrderByDescending(x => x.costUsd).ToList(),
            months = monthList,
            academies,
        });
    }
}
