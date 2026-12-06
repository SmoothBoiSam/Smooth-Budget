using SmoothBudget.Api.Auth;

namespace SmoothBudget.Api.Flights;

/// <summary>Smooth Flights under /api/flights (plan 5.4, L5). Everything is your own household's: nothing here is shared.</summary>
public static class FlightsEndpoints
{
    public static void MapFlightsEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/flights").RequireAuthorization();

        g.MapGet("", async (HttpContext ctx, FlightsService f, CancellationToken ct) => Results.Ok(await f.HomeAsync(ctx.User.HouseholdId(), ct)));

        g.MapPut("/settings", async (FlightSettingsRequest req, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            await f.SaveSettingsAsync(ctx.User.HouseholdId(), req, ct) is { } problem
                ? Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest)
                : Results.NoContent());

        g.MapGet("/trips", async (HttpContext ctx, FlightsService f, CancellationToken ct) => Results.Ok(await f.MonthsAsync(ctx.User.HouseholdId(), ct)));

        // A trip's key has spaces and slashes ("N1459 11/06"), so it goes in the query.
        g.MapGet("/trip", async (int year, int month, string key, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            await f.TripAsync(ctx.User.HouseholdId(), year, month, key, ct) is { } t ? Results.Ok(t) : Results.NotFound());

        g.MapGet("/crew", async (HttpContext ctx, FlightsService f, CancellationToken ct) => Results.Ok(await f.CrewAsync(ctx.User.HouseholdId(), ct)));

        g.MapGet("/crew/{id:guid}", async (Guid id, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            await f.CrewMemberAsync(ctx.User.HouseholdId(), id, ct) is { } c ? Results.Ok(c) : Results.NotFound());

        // Crew review (L6): a trip's review page, saving one person's review, skipping the rest, and merging two entries.
        g.MapGet("/review", async (int year, int month, string key, HttpContext ctx, CrewReviewService r, CancellationToken ct) =>
            await r.PageAsync(ctx.User.HouseholdId(), year, month, key, ct) is { } p ? Results.Ok(p) : Results.NotFound());

        g.MapPut("/reviews", async (CrewReviewRequest req, HttpContext ctx, CrewReviewService r, CancellationToken ct) =>
        {
            var (found, problem, review) = await r.SaveAsync(ctx.User.HouseholdId(), req, ct);
            return !found ? Results.NotFound()
                : problem is not null ? Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest)
                : review is null ? Results.NoContent() : Results.Ok(review);
        });

        g.MapPost("/review/skip", async (TripRefRequest req, HttpContext ctx, CrewReviewService r, CancellationToken ct) =>
            await r.SkipRestAsync(ctx.User.HouseholdId(), req, ct) ? Results.NoContent() : Results.NotFound());

        g.MapPost("/crew/{id:guid}/merge", async (Guid id, CrewMergeRequest req, HttpContext ctx, CrewReviewService r, FlightsService f, CancellationToken ct) =>
        {
            var (found, problem) = await r.MergeAsync(ctx.User.HouseholdId(), id, req.OtherId, ct);
            return !found ? Results.NotFound()
                : problem is not null ? Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest)
                : Results.Ok(await f.CrewMemberAsync(ctx.User.HouseholdId(), id, ct));
        });

        g.MapGet("/overnights", async (HttpContext ctx, FlightsService f, CancellationToken ct) => Results.Ok(await f.OvernightsAsync(ctx.User.HouseholdId(), ct)));

        g.MapGet("/overnights/{id:guid}", async (Guid id, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            await f.OvernightAsync(ctx.User.HouseholdId(), id, ct) is { } o ? Results.Ok(o) : Results.NotFound());

        g.MapPut("/overnights/{id:guid}", async (Guid id, OvernightRequest req, HttpContext ctx, FlightsService f, CancellationToken ct) =>
        {
            var (found, problem) = await f.UpdateOvernightAsync(ctx.User.HouseholdId(), id, req, ct);
            return !found ? Results.NotFound()
                : problem is not null ? Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest)
                : Results.Ok(await f.OvernightAsync(ctx.User.HouseholdId(), id, ct));
        });

        g.MapPost("/overnights/{id:guid}/places", async (Guid id, PlaceRequest req, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            Answer(await f.AddPlaceAsync(ctx.User.HouseholdId(), id, req, ct)));

        g.MapPut("/places/{id:guid}", async (Guid id, PlaceRequest req, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            Answer(await f.UpdatePlaceAsync(ctx.User.HouseholdId(), id, req, ct)));

        g.MapDelete("/places/{id:guid}", async (Guid id, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            await f.DeletePlaceAsync(ctx.User.HouseholdId(), id, ct) ? Results.NoContent() : Results.NotFound());

        g.MapGet("/stats", async (string? range, HttpContext ctx, FlightStatsService s, CancellationToken ct) =>
        {
            var r = range ?? "12m";
            return FlightStatsService.Ranges.Contains(r)
                ? Results.Ok(await s.StatsAsync(ctx.User.HouseholdId(), r, ct))
                : Results.Problem("The range is month, year, 12m or all.", statusCode: StatusCodes.Status400BadRequest);
        });
    }

    private static IResult Answer((PlaceDto? Place, string? Problem) r) =>
        r.Problem is not null ? Results.Problem(r.Problem, statusCode: StatusCodes.Status400BadRequest)
        : r.Place is not null ? Results.Ok(r.Place)
        : Results.NotFound();
}
