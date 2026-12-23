using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Flights;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Api.Seeding;

/// <summary>
/// The demo's Flights (plan 4.6, DECISIONS.md 390–393): made-up crew on its invented trips, a 75-minute "leave by", and
/// its overnight in Pierre with amenities, notes and three made-up places pinned on the map, and crew reviews (L6): on the
/// last trip that ended only the captain is reviewed, so its task has one left, and the captain flies the next trip too, so
/// that trip shows your notes. Each person's newest earlier trip is reviewed and older ones skipped. The made-up service
/// rules (L8) are loaded. Nothing here is real.
/// </summary>
public static class DemoFlights
{
    private static readonly Dictionary<string, (string[] Tags, string Notes, int? Rating)> Reviews = new()
    {
        ["Avery Stone"] = (["Great to fly with", "Likes the window"], "Brings snacks for the whole crew. Ask about the garden.", 5),
        ["Morgan Hale"] = (["Great to fly with", "Laid back"], "Knows every diner on the route.", 5),
        ["Jules Moreno"] = (["Has kids", "Commutes"], "Quiet early in the morning, chatty after coffee.", 4),
        ["Taylor Brooks"] = (["By the book"], "Likes the checklist read word for word.", 4),
        ["Reese Park"] = (["Helpful"], "Second month on the line. Happy to help in the galley.", null),
    };

    public static async Task SeedAsync(AppDbContext db, Guid household, FlightsService flights, CrewReviewService reviews, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var months = await db.ScheduleMonths.AsNoTracking().Where(m => m.HouseholdId == household).Select(m => new { m.Year, m.Month }).ToListAsync(ct);
        foreach (var m in months)
            await flights.SaveCrewAsync(household, DemoPay.Schedule(m.Year, m.Month, PayRules.Default), ct);

        db.FlightSettings.Add(new FlightSettings { HouseholdId = household, LeaveMinutes = 75, UpdatedUtc = now });
        // The commute (L10): the station just before the airport on the agency's schedule, once it's loaded (it's public).
        var stations = await db.TransitTimetables.AsNoTracking().Select(t => t.Json).FirstOrDefaultAsync(ct) is { } json
            ? System.Text.Json.JsonSerializer.Deserialize<SmoothBudget.Core.Commute.Timetable>(json, System.Text.Json.JsonSerializerOptions.Web)?.Stations ?? []
            : [];
        var station = stations.Count >= 2 ? stations[^2] : null;
        db.CommuteSettings.Add(new CommuteSettings
        {
            HouseholdId = household, StationId = station?.Id, StationName = station?.Name, MinutesToStation = 10, MinutesBeforeReport = 20, MinutesAfterRelease = 30,
            ShowBackup = true, UpdatedUtc = now,
        });
        var map = await flights.OvernightsByKeyAsync(household, await flights.TripsAsync(household, ct), ct);
        if (map.TryGetValue(("PIR", "Riverside Suites"), out var pir))
        {
            (pir.Rating, pir.HotelPhone) = (4, "555-0140");
            (pir.Breakfast, pir.BreakfastTimes, pir.BreakfastRating) = ("free", "6–9:30", 3);
            (pir.ShuttleBy, pir.ShuttleName, pir.ShuttlePhone) = ("third", "Capital City Shuttle", "555-0142");
            (pir.Microwave, pir.MicrowaveWhere, pir.Fridge) = ("hotel", "Lobby, by the elevators", "room");
            (pir.Gym, pir.GymEquipment, pir.Pool) = ("yes", "Two treadmills, dumbbells to 50", "none");
            pir.Notes = "Ask for a room facing the river. Breakfast starts at 6.";
            (pir.Lat, pir.Lon) = (44.3662, -100.3478);
            OvernightPlace Place(string name, string kind, string? notes, double lat, double lon, string goBack) => new()
            {
                Id = Guid.NewGuid(), HouseholdId = household, OvernightId = pir.Id, Name = name, Kind = kind, Notes = notes, Lat = lat, Lon = lon, GoBack = goBack, CreatedUtc = now,
            };
            db.OvernightPlaces.AddRange(
                Place("Main Street Diner", "food", "Two blocks north. The pancakes.", 44.3690, -100.3504, "yes"),
                Place("Riverfront Trail", "walk", "About 2 miles out and back.", 44.3641, -100.3531, "yes"),
                Place("Corner Coffee", "coffee", "Closes at 2.", 44.3696, -100.3489, "maybe"));
        }
        if (map.TryGetValue(("COS", "Garden Hotel Downtown"), out var cos))
            (cos.Gym, cos.Pool) = ("yes", "yes");
        await db.SaveChangesAsync(ct);

        var nowLocal = await flights.NowLocalAsync(household, ct);
        var trips = await flights.TripsAsync(household, ct);
        var ended = trips.Where(t => !t.Dropped && t.End < nowLocal).ToList();
        if (ended.Count == 0) return;
        var names = await flights.NamesAsync(household, null, ct);
        var reviewed = new HashSet<Guid>();
        // Newest first: each person's newest trip gets the review and older ones a skip, but on the latest only the captain.
        foreach (var (t, i) in ended.OrderByDescending(t => t.End).Select((t, i) => (t, i)))
            foreach (var c in (await flights.CrewOnAsync(household, t, trips, ct)).DistinctBy(c => c.Id).Where(c => i > 0 || c.Position == "CA"))
            {
                var write = reviewed.Add(c.Id) && Reviews.ContainsKey(names.GetValueOrDefault(c.Id, ""));
                var (tags, notes, rating) = write ? Reviews[names[c.Id]] : ([], "", null);
                await reviews.SaveAsync(household, new CrewReviewRequest(t.Year, t.Month, t.Pairing.Key, c.Id, tags, write ? notes : null, rating, !write), ct);
            }
    }
}
