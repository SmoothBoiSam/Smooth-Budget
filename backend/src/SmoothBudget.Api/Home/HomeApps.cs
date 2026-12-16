using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;

namespace SmoothBudget.Api.Home;

/// <summary>Home's app widgets, in your order, and which you hid (DECISIONS.md 423).</summary>
public record HomeAppsDto(IReadOnlyList<string> Order, IReadOnlyList<string> Hidden);

public static class HomeApps
{
    /// <summary>The app widgets on Home, in the usual order. Quests is the wide widget above them and always shows.</summary>
    public static readonly string[] All = ["budget", "pets", "days", "flights"];

    /// <summary>Your order, with any app it doesn't name (one added later) after the rest, in the usual order.</summary>
    public static HomeAppsDto For(Household h) =>
        new(h.HomeAppOrder.Where(All.Contains).Distinct().Concat(All.Where(a => !h.HomeAppOrder.Contains(a))).ToList(),
            h.HomeAppsHidden.Where(All.Contains).Distinct().ToList());

    public static void MapHomeAppsEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/home/apps").RequireAuthorization();
        g.MapGet("", async (HttpContext ctx, AppDbContext db, CancellationToken ct) =>
            For(await db.Households.AsNoTracking().SingleAsync(h => h.Id == ctx.User.HouseholdId(), ct)));
        g.MapPut("", async (HomeAppsDto req, HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            if (req.Order is null || req.Hidden is null || req.Order.Concat(req.Hidden).Any(a => !All.Contains(a)))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["order"] = ["That isn't one of Home's apps."] });
            var h = await db.Households.SingleAsync(x => x.Id == ctx.User.HouseholdId(), ct);
            h.HomeAppOrder = req.Order.Distinct().ToList();
            h.HomeAppsHidden = req.Hidden.Distinct().ToList();
            await db.SaveChangesAsync(ct);
            return Results.Ok(For(h));
        });
    }
}
