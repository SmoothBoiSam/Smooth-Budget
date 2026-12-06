using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Flights;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Api.Seeding;

/// <summary>
/// The demo's Flights (plan 4.6, DECISIONS.md 390–393): made-up crew on its invented trips, a 75-minute "leave by", and
/// its overnight in Pierre with amenities, notes and three made-up places pinned on the map. Nothing here is real.
/// </summary>
public static class DemoFlights
{
    public static async Task SeedAsync(AppDbContext db, Guid household, FlightsService flights, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var months = await db.ScheduleMonths.AsNoTracking().Where(m => m.HouseholdId == household).Select(m => new { m.Year, m.Month }).ToListAsync(ct);
        foreach (var m in months)
            await flights.SaveCrewAsync(household, DemoPay.Schedule(m.Year, m.Month, PayRules.Default), ct);

        db.FlightSettings.Add(new FlightSettings { HouseholdId = household, LeaveMinutes = 75, UpdatedUtc = now });
        var map = await flights.OvernightsByKeyAsync(household, await flights.TripsAsync(household, ct), ct);
        if (map.TryGetValue(("PIR", "Riverside Suites"), out var pir))
        {
            pir.Amenities = "gym,breakfast,shuttle";
            pir.ShuttlePhone = "555-0142";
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
            cos.Amenities = "gym,pool";
        await db.SaveChangesAsync(ct);
    }
}
