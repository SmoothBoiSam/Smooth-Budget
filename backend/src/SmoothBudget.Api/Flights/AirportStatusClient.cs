using SmoothBudget.Core.Flights;

namespace SmoothBudget.Api.Flights;

/// <summary>Where the FAA's airport status comes from.</summary>
public sealed class AirportStatusOptions
{
    public Uri BaseAddress { get; set; } = new("https://nasstatus.faa.gov/api/");
}

/// <summary>
/// The FAA's airport status (DECISIONS.md 474): one free, public feed for every US airport's ground stops, ground delay
/// programs, delays and closures. Asked from the server only, with the app's generic name, kept 5 minutes and shared by
/// everyone; a failed answer keeps the last good one.
/// </summary>
public sealed class AirportStatusClient(HttpClient http, AirportConditionsCache cache, TimeProvider clock, ILogger<AirportStatusClient> log)
{
    private const string Key = "faa:status";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Everything the FAA lists now, by airport; null when it can't be had and nothing is kept.</summary>
    public async Task<IReadOnlyDictionary<string, List<AirportStatus.Entry>>?> AllAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (cache.Items.TryGetValue(Key, out var hit) && now - hit.At < TimeSpan.FromMinutes(5) && hit.Value is Dictionary<string, List<AirportStatus.Entry>> fresh) return fresh;
        await Gate.WaitAsync(ct);
        try
        {
            if (cache.Items.TryGetValue(Key, out hit) && now - hit.At < TimeSpan.FromMinutes(5) && hit.Value is Dictionary<string, List<AirportStatus.Entry>> again) return again;
            var last = hit.Value as Dictionary<string, List<AirportStatus.Entry>>;
            try
            {
                using var res = await http.GetAsync("airport-status-information", ct);
                if (res.IsSuccessStatusCode)
                {
                    var all = AirportStatus.Parse(await res.Content.ReadAsStringAsync(ct), now);
                    cache.Items[Key] = (now, all);
                    return all;
                }
                log.LogInformation("FAA airport status answered {Status}", (int)res.StatusCode);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                log.LogInformation("FAA airport status didn't answer: {Error}", ex.GetType().Name);
            }
            // Asked again in a minute; meanwhile the last good answer, if any.
            cache.Items[Key] = (now - TimeSpan.FromMinutes(4), last);
            return last;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// What one airport's pill says, in its own local time for a closure's end. <paramref name="departing"/>: you leave from it.
    /// Null when the FAA can't be reached and nothing is kept.
    /// </summary>
    public async Task<AirportOps?> ForAsync(string airport, bool departing, CancellationToken ct)
    {
        if (await AllAsync(ct) is not { } all) return null;
        var zone = Airports.Find(airport)?.Zone is { } tz ? FlightWatchService.Zone(tz, TimeZoneInfo.Utc) : TimeZoneInfo.Utc;
        return AirportStatus.For(all, airport.ToUpperInvariant(), departing,
            utc => FlightWatchService.Local(utc, zone).ToString("MMM d, h:mm tt", System.Globalization.CultureInfo.InvariantCulture));
    }
}
