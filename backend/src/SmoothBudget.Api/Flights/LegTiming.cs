using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

/// <summary>
/// A leg's own taxi, climb and descent times (DECISIONS.md 471), for the flight phases when the flight data has no expected
/// takeoff or landing yet:
/// <list type="bullet">
/// <item>Taxi out at the departure airport: the median of your last year's flights from there once there are 3, else the
/// airport's usual for that time of day from every US airline flight (BTS), else your setting; plus 20 minutes when the
/// weather at departure calls for deicing (snow, ice pellets, freezing rain, drizzle or fog).</item>
/// <item>Taxi in at the arrival airport the same way, without deicing.</item>
/// <item>Climb and descent: the cruise altitude (filed, else estimated by distance) at your flights' median climb and descent
/// rates (from their tracks, once there are 3; of the same weight class when there are 3 of those), else a regional jet's
/// usual 2,000 and 1,500 feet a minute.</item>
/// </list>
/// </summary>
public sealed class LegTimingService(AppDbContext db, TimeProvider clock, AviationWeatherClient noaa)
{
    public async Task<TimingDto> ForAsync(LegWatch w, FlightSettings? s, TimeZoneInfo home, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var since = DateOnly.FromDateTime(now).AddDays(-365);
        var household = w.HouseholdId;
        var why = new List<string>();

        // Taxi out: yours at the airport, its usual for the hour, or your setting; then deicing.
        var outs = await db.LegWatches.AsNoTracking()
            .Where(x => x.HouseholdId == household && x.Id != w.Id && x.Origin == w.Origin && x.Date >= since && x.ActualOutUtc != null && x.ActualOffUtc != null)
            .Select(x => new { x.ActualOutUtc, x.ActualOffUtc }).ToListAsync(ct);
        var outMinutes = outs.Select(x => (x.ActualOffUtc!.Value - x.ActualOutUtc!.Value).TotalMinutes).Where(m => m is >= 1 and <= 90).ToList();
        var (taxiOut, outFrom) = Taxi(outMinutes, TaxiTimes.Out(w.Origin, w.Departure.Hour), s?.TaxiOutMinutes ?? 15, $"from {w.Origin}", w.Origin);
        why.Add($"taxi out {taxiOut} min{outFrom}");
        if (await DeiceAsync(w, home, now, ct) is { } reason)
        {
            taxiOut += PhaseTiming.DeiceMinutes;
            why.Add($"{PhaseTiming.DeiceMinutes} more for deicing ({reason})");
        }

        // Taxi in the same way at the arrival airport.
        var ins = await db.LegWatches.AsNoTracking()
            .Where(x => x.HouseholdId == household && x.Id != w.Id && x.Destination == w.Destination && x.Date >= since && x.ActualOnUtc != null && x.ActualInUtc != null)
            .Select(x => new { x.ActualOnUtc, x.ActualInUtc }).ToListAsync(ct);
        var inMinutes = ins.Select(x => (x.ActualInUtc!.Value - x.ActualOnUtc!.Value).TotalMinutes).Where(m => m is >= 1 and <= 60).ToList();
        var (taxiIn, inFrom) = Taxi(inMinutes, TaxiTimes.In(w.Destination, w.Arrival.Hour), s?.TaxiInMinutes ?? 8, $"into {w.Destination}", w.Destination);
        why.Add($"taxi in {taxiIn} min{inFrom}");

        // Climb and descent from the cruise altitude and the rates your flights show.
        var weightClass = Turbulence.ClassOf(FlightWatchService.Aircraft(w));
        var (climbFpm, descentFpm, learned) = await RatesAsync(household, weightClass, ct);
        var cruise = w.FiledFeet is > 1000 and < 50_000 ? w.FiledFeet.Value
            : Airports.Find(w.Origin) is { } a && Airports.Find(w.Destination) is { } b ? RideProfile.EstimatedCruise(FlightWeather.Nm(new(a.Lat, a.Lon), new(b.Lat, b.Lon))) : 24_000;
        var climb = PhaseTiming.Minutes(cruise, climbFpm);
        var descent = PhaseTiming.Minutes(cruise, descentFpm);
        why.Add($"climb {climb} and descent {descent} min to {FlightWeather.Level(cruise)}{(learned ? ", at your flights' rates" : "")}");
        var text = string.Join("; ", why);
        return new TimingDto(taxiOut, climb, descent, taxiIn, char.ToUpperInvariant(text[0]) + text[1..] + ".");
    }

    /// <summary>Taxi minutes from your flights (3 or more), the airport's usual, or your setting, and where they come from.</summary>
    private static (int Minutes, string From) Taxi(List<double> yours, int? usual, int setting, string where, string airport)
    {
        if (yours.Count >= PhaseTiming.Enough) return ((int)Math.Round(PhaseTiming.Median(yours)!.Value), $" from your {yours.Count} flights {where}");
        if (usual is { } u) return (u, $", {airport}'s usual at that time of day");
        return (setting, ", your setting");
    }

    /// <summary>
    /// The weather at departure that calls for deicing: the latest report when it leaves within 90 minutes, and the forecast
    /// for then (its main line and any temporary or chance line). Null when nothing does.
    /// </summary>
    private async Task<string?> DeiceAsync(LegWatch w, TimeZoneInfo home, DateTime now, CancellationToken ct)
    {
        var dep = w.ActualOutUtc ?? w.EstimatedOutUtc ?? FlightWatchService.DepartureUtc(w, home);
        if (w.ActualOffUtc is not null || dep < now.AddHours(-2) || dep > now.AddHours(30)) return null;
        var weather = new List<string?>();
        if (Math.Abs((dep - now).TotalMinutes) <= 90 && (await noaa.MetarsAsync([w.Origin], ct)).GetValueOrDefault(w.Origin.ToUpperInvariant()) is { } m)
            weather.Add(m.WxString);
        if ((await noaa.TafsAsync([w.Origin], ct)).GetValueOrDefault(w.Origin.ToUpperInvariant()) is { Fcsts: { } periods })
            weather.AddRange(periods.Where(p => AviationWeatherClient.FromUnix(p.TimeFrom) <= dep && dep < AviationWeatherClient.FromUnix(p.TimeTo)).Select(p => p.WxString));
        return weather.Select(PhaseTiming.DeiceReason).FirstOrDefault(r => r is not null);
    }

    /// <summary>
    /// Your flights' median climb and descent rates: first worked out from the tracks of flown legs that don't have them yet
    /// (a few at a time), then the median of the same weight class when there are 3, else of all, else the class's usual.
    /// </summary>
    private async Task<(int Climb, int Descent, bool Learned)> RatesAsync(Guid household, string weightClass, CancellationToken ct)
    {
        var todo = await db.LegWatches.Where(x => x.HouseholdId == household && x.ClimbFpm == null && x.ActualOnUtc != null && x.ActualOffUtc != null)
            .OrderByDescending(x => x.ActualOnUtc).Take(10).ToListAsync(ct);
        foreach (var leg in todo)
        {
            var track = await db.LegTrackPoints.AsNoTracking().Where(p => p.LegWatchId == leg.Id).OrderBy(p => p.SeenUtc)
                .Select(p => new { p.SeenUtc, p.AltitudeFeet }).ToListAsync(ct);
            var (climb, descent) = PhaseTiming.RatesFromTrack(track.Select(p => (p.SeenUtc, p.AltitudeFeet)).ToList(), leg.ActualOffUtc, leg.ActualOnUtc);
            (leg.ClimbFpm, leg.DescentFpm) = (climb ?? 0, descent ?? 0);
        }
        if (todo.Count > 0) await db.SaveChangesAsync(ct);

        var rows = (await db.LegWatches.AsNoTracking().Where(x => x.HouseholdId == household && (x.ClimbFpm > 0 || x.DescentFpm > 0))
            .OrderByDescending(x => x.ActualOnUtc).Take(200).ToListAsync(ct))
            .Select(x => (Class: Turbulence.ClassOf(FlightWatchService.Aircraft(x)), x.ClimbFpm, x.DescentFpm)).ToList();
        var usual = PhaseTiming.Rates(weightClass);
        int? Pick(Func<(string Class, int? ClimbFpm, int? DescentFpm), int?> rate)
        {
            var same = rows.Where(r => r.Class == weightClass).Select(rate).Where(v => v > 0).Select(v => (double)v!.Value).ToList();
            var all = rows.Select(rate).Where(v => v > 0).Select(v => (double)v!.Value).ToList();
            var pick = same.Count >= PhaseTiming.Enough ? same : weightClass == Turbulence.Medium && all.Count >= PhaseTiming.Enough ? all : null;
            return pick is null ? null : (int)Math.Round(PhaseTiming.Median(pick)!.Value);
        }
        var c = Pick(r => r.ClimbFpm);
        var d = Pick(r => r.DescentFpm);
        return (c ?? usual.Climb, d ?? usual.Descent, c is not null || d is not null);
    }
}
