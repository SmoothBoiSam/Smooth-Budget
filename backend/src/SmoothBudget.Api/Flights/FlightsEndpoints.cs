using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Flights;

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
        g.MapPut("/legs/{id:guid}/holding", async (Guid id, HoldingRequest req, HttpContext ctx, FlightLiveService f, CancellationToken ct) =>
            await f.SaveHoldingAsync(ctx.User.HouseholdId(), id, req.Minutes, ct) switch
            {
                (false, _) => Results.NotFound(),
                (_, { } problem) => Results.ValidationProblem(new Dictionary<string, string[]> { ["minutes"] = [problem] }),
                _ => Results.NoContent(),
            });
        g.MapPut("/legs/{id:guid}/ron", async (Guid id, RonMarkRequest req, HttpContext ctx, FlightLiveService f, CancellationToken ct) =>
            Answer(await f.SetRonAsync(ctx.User.HouseholdId(), id, req.Mark, ct)));
        g.MapPut("/legs/{id:guid}/checklist", async (Guid id, ChecklistRequest req, HttpContext ctx, FlightLiveService f, CancellationToken ct) =>
            Answer(await f.SetCheckedAsync(ctx.User.HouseholdId(), id, req.Checked, ct)));
        // Live flight (L8): weather along the route, the briefing the phone keeps, carriers and the phase timers.
        g.MapGet("/legs/{id:guid}/weather", async (Guid id, HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
            await f.WeatherAsync(ctx.User.HouseholdId(), id, ct) is { } w ? Results.Ok(w) : Results.NotFound());
        g.MapGet("/legs/{id:guid}/briefing", async (Guid id, HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
            await f.BriefingAsync(ctx.User.HouseholdId(), id, ct) is { } b ? Results.Ok(b) : Results.NotFound());
        // A friend's flight, read-only (DECISIONS.md 465): while they share their flights, its page and plane, from their own data.
        g.MapGet("/friends/{friendId:guid}/legs/{id:guid}/briefing", async (Guid friendId, Guid id, HttpContext ctx, FlightsService flights, FlightBriefingService f,
            AppDbContext db, CancellationToken ct) =>
            await flights.FlightsSharerAsync(ctx.User.HouseholdId(), friendId, ct) is { } sharer && await FriendLegAsync(db, sharer, id, ct)
                && await f.BriefingAsync(sharer, id, ct) is { } b
                ? Results.Ok(b with { Flight = b.Flight with { Leg = b.Flight.Leg is { } l ? l with { Ron = null, Watch = null } : null, Later = [] } })
                : Results.NotFound());
        g.MapGet("/friends/{friendId:guid}/legs/{id:guid}/position", async (Guid friendId, Guid id, HttpContext ctx, FlightsService flights, FlightLiveService f,
            AppDbContext db, CancellationToken ct) =>
            await flights.FlightsSharerAsync(ctx.User.HouseholdId(), friendId, ct) is { } sharer && await FriendLegAsync(db, sharer, id, ct)
                ? await f.PositionAsync(sharer, id, ct) is { } p ? Results.Ok(p) : Results.NoContent()
                : Results.NotFound());
        // The Now section's other cards (DECISIONS.md 465): your flights, friends' trips and flights, and the flights you track.
        g.MapGet("/now-cards", async (HttpContext ctx, FlightsService f, CancellationToken ct) => Results.Ok(await f.NowCardsAsync(ctx.User.HouseholdId(), ct)));
        g.MapPut("/carriers", async (CarrierRequest req, HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
            Answer(await f.SetCarrierAsync(ctx.User.HouseholdId(), req, ct)));
        g.MapGet("/phase-settings", async (HttpContext ctx, FlightBriefingService f, CancellationToken ct) => Results.Ok(await f.SettingsAsync(ctx.User.HouseholdId(), ct)));
        g.MapPut("/phase-settings", async (PhaseSettingsRequest req, HttpContext ctx, FlightBriefingService f, CancellationToken ct) =>
            Answer(await f.SaveSettingsAsync(ctx.User.HouseholdId(), req, ct)));
        g.MapGet("/live-settings", async (HttpContext ctx, FlightLiveService f, CancellationToken ct) => Results.Ok(await f.SettingsAsync(ctx.User.HouseholdId(), ct)));
        g.MapPut("/live-settings", async (LiveSettingsRequest req, HttpContext ctx, FlightLiveService f, CancellationToken ct) =>
            Answer(await f.SaveSettingsAsync(ctx.User.HouseholdId(), req, ct)));

        // Flight Search (DECISIONS.md 455): any flight by code, number and date; add it to your flights or track it.
        g.MapPost("/search", async (FlightSearchRequest req, HttpContext ctx, FlightSearchService f, CancellationToken ct) =>
            await f.SearchAsync(ctx.User.HouseholdId(), req, ct) is var r && r.Problem is { } problem
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["flight"] = [problem] })
                : Results.Ok(r));
        g.MapPut("/legs/{id:guid}/watch", async (Guid id, WatchRequest req, HttpContext ctx, FlightSearchService f, CancellationToken ct) =>
            await f.WatchAsync(ctx.User.HouseholdId(), id, req.Action, ct) switch
            {
                (false, _) => Results.NotFound(),
                (_, { } problem) => Results.ValidationProblem(new Dictionary<string, string[]> { ["action"] = [problem] }),
                _ => Results.NoContent(),
            });
        g.MapGet("/legs/{id:guid}/plane", async (Guid id, HttpContext ctx, FlightSearchService f, CancellationToken ct) =>
            await f.PlaneAsync(ctx.User.HouseholdId(), id, ct) switch
            {
                null => Results.NotFound(),
                { Problem: { } problem } => Results.ValidationProblem(new Dictionary<string, string[]> { ["plane"] = [problem] }),
                var p => Results.Ok(p),
            });
        g.MapGet("/tracked", async (HttpContext ctx, FlightSearchService f, CancellationToken ct) => Results.Ok(await f.TrackedAsync(ctx.User.HouseholdId(), ct)));

        g.MapGet("/trips", async (HttpContext ctx, FlightsService f, CancellationToken ct) => Results.Ok(await f.MonthsAsync(ctx.User.HouseholdId(), ct)));
        g.MapGet("/friends", async (HttpContext ctx, FlightsService f, CancellationToken ct) => Results.Ok(await f.FriendsTripsAsync(ctx.User.HouseholdId(), ct)));
        g.MapPut("/friends/{friendId:guid}/follow", async (Guid friendId, FollowRequest req, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            await f.FollowAsync(ctx.User.HouseholdId(), friendId, req.On, ct) ? Results.NoContent() : Results.NotFound());
        g.MapGet("/now", async (HttpContext ctx, FlightsService f, CancellationToken ct) => Results.Ok(await f.NowAsync(ctx.User.HouseholdId(), ct)));
        g.MapGet("/personal", async (HttpContext ctx, FlightsService f, PersonalFlightsService p, CancellationToken ct) =>
            Results.Ok(await p.ListAsync(ctx.User.HouseholdId(), DateOnly.FromDateTime(await f.NowLocalAsync(ctx.User.HouseholdId(), ct)), ct)));
        g.MapGet("/personal/lookup", async (string? flight, DateOnly date, PersonalFlightsService p, CancellationToken ct) => Results.Ok(await p.LookupAsync(flight, date, ct)));
        g.MapPost("/personal", async (PersonalFlightRequest req, HttpContext ctx, PersonalFlightsService p, CancellationToken ct) =>
            await p.AddAsync(ctx.User.HouseholdId(), req, ct) switch
            {
                ({ } added, _) => Results.Ok(added),
                (_, { } problem) => Results.ValidationProblem(new Dictionary<string, string[]> { ["flight"] = [problem] }),
                _ => Results.NotFound(),
            });
        g.MapPut("/personal/{id:guid}/chosen", async (Guid id, HttpContext ctx, PersonalFlightsService p, CancellationToken ct) =>
            await p.ChooseAsync(ctx.User.HouseholdId(), id, ct) ? Results.NoContent() : Results.NotFound());
        g.MapDelete("/personal/{id:guid}", async (Guid id, HttpContext ctx, PersonalFlightsService p, CancellationToken ct) =>
            await p.DeleteAsync(ctx.User.HouseholdId(), id, ct) ? Results.NoContent() : Results.NotFound());
        g.MapPut("/van", async (VanRequest req, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            await f.SaveVanAsync(ctx.User.HouseholdId(), req, ct) switch
            {
                (false, _) => Results.NotFound(),
                (_, { } problem) => Results.ValidationProblem(new Dictionary<string, string[]> { ["vanUtc"] = [problem] }),
                _ => Results.NoContent(),
            });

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

        // The trip's aircraft (L13): set on every leg you work, in place of the schedule's or the CSV's.
        g.MapPut("/trip/aircraft", async (int year, int month, string key, TripAircraftRequest req, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            await f.SetTripAircraftAsync(ctx.User.HouseholdId(), year, month, key, req.Type, ct) switch
            {
                null => Results.NotFound(),
                false => Results.ValidationProblem(new Dictionary<string, string[]> { ["type"] = [$"Pick one of {string.Join(", ", FlightCodes.AircraftTypes)}."] }),
                _ => Results.NoContent(),
            });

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

        g.MapPut("/overnights/{id:guid}/pin", async (Guid id, PinRequest req, HttpContext ctx, FlightsService f, CancellationToken ct) =>
            await f.PinOvernightAsync(ctx.User.HouseholdId(), id, req, ct) switch
            {
                (false, _) => Results.NotFound(),
                (_, { } problem) => Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest),
                _ => Results.NoContent(),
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

    /// <summary>A leg a friend shares with you: one of their own (their trips or flights they took), never one they only looked up or track.</summary>
    private static Task<bool> FriendLegAsync(AppDbContext db, Guid sharer, Guid id, CancellationToken ct) =>
        db.LegWatches.AnyAsync(w => w.Id == id && w.HouseholdId == sharer && (w.Watch == null || w.Watch == "added"), ct);

    private static IResult Answer((PlaceDto? Place, string? Problem) r) =>
        r.Problem is not null ? Results.Problem(r.Problem, statusCode: StatusCodes.Status400BadRequest)
        : r.Place is not null ? Results.Ok(r.Place)
        : Results.NotFound();
}
