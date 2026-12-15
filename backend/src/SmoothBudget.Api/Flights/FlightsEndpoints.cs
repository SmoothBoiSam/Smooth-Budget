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

        // Live flight data (L7): the next leg, any leg of the next few days, your tail, RON and checklist, and the plane's position.
        g.MapGet("/next", async (HttpContext ctx, FlightLiveService f, CancellationToken ct) => Results.Ok(await f.NextAsync(ctx.User.HouseholdId(), ct)));
        g.MapGet("/legs/{id:guid}", async (Guid id, HttpContext ctx, FlightLiveService f, CancellationToken ct) =>
            await f.LegAsync(ctx.User.HouseholdId(), id, ct) is { } leg ? Results.Ok(leg) : Results.NotFound());
        g.MapGet("/legs/{id:guid}/position", async (Guid id, HttpContext ctx, FlightLiveService f, CancellationToken ct) =>
            await f.PositionAsync(ctx.User.HouseholdId(), id, ct) is { } p ? Results.Ok(p) : Results.NoContent());
        g.MapPut("/legs/{id:guid}/tail", async (Guid id, TailRequest req, HttpContext ctx, FlightLiveService f, CancellationToken ct) =>
            Answer(await f.SetTailAsync(ctx.User.HouseholdId(), id, req.Tail, ct)));
        g.MapPut("/legs/{id:guid}/ron", async (Guid id, RonMarkRequest req, HttpContext ctx, FlightLiveService f, CancellationToken ct) =>
            Answer(await f.SetRonAsync(ctx.User.HouseholdId(), id, req.Mark, ct)));
        g.MapPut("/legs/{id:guid}/checklist", async (Guid id, ChecklistRequest req, HttpContext ctx, FlightLiveService f, CancellationToken ct) =>
            Answer(await f.SetCheckedAsync(ctx.User.HouseholdId(), id, req.Checked, ct)));
        // Live flight and service (L8): weather along the route, the briefing the phone keeps, the service, carriers and the rules file.
        g.MapGet("/legs/{id:guid}/weather", async (Guid id, HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
            await f.WeatherAsync(ctx.User.HouseholdId(), id, ct) is { } w ? Results.Ok(w) : Results.NotFound());
        g.MapGet("/legs/{id:guid}/briefing", async (Guid id, HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
            await f.BriefingAsync(ctx.User.HouseholdId(), id, ct) is { } b ? Results.Ok(b) : Results.NotFound());
        g.MapPut("/legs/{id:guid}/service", async (Guid id, ServiceBandRequest req, HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
            Answer(await f.SetBandAsync(ctx.User.HouseholdId(), id, req.Band, ct)));
        g.MapPut("/carriers", async (CarrierRequest req, HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
            Answer(await f.SetCarrierAsync(ctx.User.HouseholdId(), req, ct)));
        g.MapGet("/service-settings", async (HttpContext ctx, FlightBriefingService f, CancellationToken ct) => Results.Ok(await f.SettingsAsync(ctx.User.HouseholdId(), ct)));
        g.MapPut("/service-settings", async (ServiceSettingsRequest req, HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
            Answer(await f.SaveSettingsAsync(ctx.User.HouseholdId(), req, ct)));
        g.MapPut("/service-rules", async (RulesRequest req, HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
            Answer(await f.SaveRulesAsync(ctx.User.HouseholdId(), req.Json, ct)));
        g.MapDelete("/service-rules", async (HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
        {
            await f.RemoveRulesAsync(ctx.User.HouseholdId(), ct);
            return Results.NoContent();
        });
        g.MapGet("/live-settings", async (HttpContext ctx, FlightLiveService f, CancellationToken ct) => Results.Ok(await f.SettingsAsync(ctx.User.HouseholdId(), ct)));
        g.MapPut("/live-settings", async (LiveSettingsRequest req, HttpContext ctx, FlightLiveService f, CancellationToken ct) =>
            Answer(await f.SaveSettingsAsync(ctx.User.HouseholdId(), req, ct)));

        g.MapGet("/trips", async (HttpContext ctx, FlightsService f, CancellationToken ct) => Results.Ok(await f.MonthsAsync(ctx.User.HouseholdId(), ct)));

        // The commute planner (L10, DECISIONS.md 416): your station and minutes, and a trip's trains.
        g.MapGet("/commute", async (HttpContext ctx, CommuteService c, CancellationToken ct) => Results.Ok(await c.SettingsAsync(ctx.User.HouseholdId(), ct)));
        g.MapPut("/commute", async (CommuteSettingsRequest req, HttpContext ctx, CommuteService c, CancellationToken ct) =>
            Answer(await c.SaveAsync(ctx.User.HouseholdId(), req, ct)));
        g.MapGet("/commute/trip", async (int year, int month, string key, HttpContext ctx, FlightsService f, CommuteService c, CancellationToken ct) =>
        {
            var t = (await f.TripsAsync(ctx.User.HouseholdId(), ct)).FirstOrDefault(x => x.Year == year && x.Month == month && x.Pairing.Key == key);
            if (t is null) return Results.NotFound();
            return await c.PlanAsync(ctx.User.HouseholdId(), t.Pairing, ct) is { } plan ? Results.Ok(plan) : Results.NoContent();
        });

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

    private static IResult Answer(string? problem) =>
        problem is null ? Results.NoContent()
        : problem == "not found" ? Results.NotFound()
        : Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest);

    private static IResult Answer((PlaceDto? Place, string? Problem) r) =>
        r.Problem is not null ? Results.Problem(r.Problem, statusCode: StatusCodes.Status400BadRequest)
        : r.Place is not null ? Results.Ok(r.Place)
        : Results.NotFound();
}
