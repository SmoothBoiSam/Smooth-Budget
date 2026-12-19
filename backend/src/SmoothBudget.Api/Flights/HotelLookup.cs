using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmoothBudget.Api.Flights;

/// <summary>OpenStreetMap's free Overpass API, for a hotel's place and amenities (L13). Off in tests.</summary>
public sealed class HotelLookupOptions
{
    public Uri BaseAddress { get; set; } = new("https://overpass-api.de/api/");
    public bool Enabled { get; set; } = true;
}

/// <summary>A hotel as OpenStreetMap has it: where it is, and the amenities its tags name.</summary>
public sealed record HotelFound(double Lat, double Lon, IReadOnlyList<string> Amenities);

/// <summary>
/// Hotel amenities from OpenStreetMap (L13, DECISIONS.md 430): the first time an overnight is shown, the hotel is looked up
/// once by name within 30 km of the airport. Its spot fills the map and the amenities its tags name are filled in when you
/// haven't set any; you edit them from there. Only the hotel's name and the airport's place are sent, from the server, with
/// a generic app name.
/// </summary>
public sealed partial class HotelLookupClient(HttpClient http, HotelLookupOptions options)
{
    [GeneratedRegex("[^A-Za-z0-9 ]")]
    private static partial Regex Unsafe();

    /// <summary>The first two words of the schedule's hotel name, which it often cuts short, safe to search with.</summary>
    public static string? SearchName(string? hotel)
    {
        var words = Unsafe().Replace(hotel ?? "", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1).Take(2).ToList();
        return words.Count == 0 ? null : string.Join(' ', words);
    }

    /// <summary>The OpenStreetMap tags that mean each of the app's amenities.</summary>
    public static IReadOnlyList<string> Amenities(IReadOnlyDictionary<string, string> tags)
    {
        bool Yes(params string[] keys) => keys.Any(k => tags.TryGetValue(k, out var v) && v is "yes" or "free" or "paid" or "indoor" or "outdoor");
        var list = new List<string>();
        if (Yes("fitness_centre", "gym", "fitness")) list.Add("gym");
        if (Yes("swimming_pool", "pool")) list.Add("pool");
        if (Yes("breakfast")) list.Add("breakfast");
        if (Yes("shuttle", "airport_shuttle", "shuttle_bus")) list.Add("shuttle");
        if (Yes("laundry", "laundry_service")) list.Add("laundry");
        if (Yes("kitchenette", "kitchen")) list.Add("kitchenette");
        return list;
    }

    public async Task<HotelFound?> FindAsync(string? hotel, double lat, double lon, CancellationToken ct)
    {
        if (!options.Enabled || SearchName(hotel) is not { } name) return null;
        var at = $"{lat.ToString("0.####", CultureInfo.InvariantCulture)},{lon.ToString("0.####", CultureInfo.InvariantCulture)}";
        var query = $"[out:json][timeout:8];nwr[\"tourism\"=\"hotel\"][\"name\"~\"{name}\",i](around:30000,{at});out center tags 5;";
        using var res = await http.PostAsync(new Uri(options.BaseAddress, "interpreter"), new FormUrlEncodedContent([new("data", query)]), ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        foreach (var e in doc.RootElement.TryGetProperty("elements", out var els) ? els.EnumerateArray() : default)
        {
            var (la, lo) = e.TryGetProperty("lat", out var a) && e.TryGetProperty("lon", out var b) ? (a.GetDouble(), b.GetDouble())
                : e.TryGetProperty("center", out var c) ? (c.GetProperty("lat").GetDouble(), c.GetProperty("lon").GetDouble()) : (double.NaN, double.NaN);
            if (double.IsNaN(la)) continue;
            var tags = e.TryGetProperty("tags", out var t)
                ? t.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>();
            return new HotelFound(la, lo, Amenities(tags));
        }
        return null;
    }
}
