using System.Globalization;
using System.IO.Compression;

namespace SmoothBudget.Core.Commute;

/// <summary>A station (a stop's parent, or the stop itself when it has none).</summary>
public sealed record TransitStation(string Id, string Name, double? Lat, double? Lon);

/// <summary>A train's call at a station.</summary>
/// <param name="Station">The station's id.</param>
/// <param name="Stop">The platform's own stop id, as the live feed names it.</param>
/// <param name="Arrives">Seconds from the service day's start; past 24 hours for after midnight, as GTFS writes it.</param>
public sealed record TransitCall(string Station, string Stop, int Seq, int Arrives, int Departs);

public sealed record TransitTrip(string Id, string Route, string? Headsign, string Service, IReadOnlyList<TransitCall> Calls);

/// <summary>When a service runs: its weekdays (Monday first) between two dates, plus the dates added and removed.</summary>
public sealed record TransitService(string Id, IReadOnlyList<bool> Days, DateOnly Start, DateOnly End, IReadOnlyList<DateOnly> Added, IReadOnlyList<DateOnly> Removed)
{
    public bool Runs(DateOnly d) =>
        !Removed.Contains(d) && (Added.Contains(d) || (d >= Start && d <= End && Days.Count == 7 && Days[((int)d.DayOfWeek + 6) % 7]));
}

/// <summary>
/// The trains that reach the airport (plan 5.4, L10, DECISIONS.md 416): read from the agency's GTFS schedule, keeping only
/// rail trips that call at the airport station, the stations they call at, and when they run. Small enough to keep in the
/// database and in memory.
/// </summary>
/// <param name="Airport">The airport station's id.</param>
/// <param name="Stations">Along the line, the airport last.</param>
/// <param name="Zone">The agency's time zone (its times are local there).</param>
/// <param name="Until">The last day the schedule covers.</param>
public sealed record Timetable(
    string Airport, string AirportName, string Zone, IReadOnlyList<TransitStation> Stations, IReadOnlyList<TransitTrip> Trips,
    IReadOnlyList<TransitService> Services, DateOnly? Until)
{
    public TransitStation? Station(string id) => Stations.FirstOrDefault(s => s.Id == id);
}

/// <summary>Reads a GTFS schedule zip into a <see cref="Timetable"/>.</summary>
public static class GtfsReader
{
    /// <summary>GTFS route types that are trains: tram/light rail, subway, rail, and the extended rail, metro and tram codes.</summary>
    public static bool IsRail(int type) => type is 0 or 1 or 2 or (>= 100 and <= 199) or (>= 400 and <= 499) or (>= 900 and <= 999);

    /// <param name="airportName">Part of the airport station's name ("Denver Airport").</param>
    public static Timetable Read(Stream zipStream, string airportName)
    {
        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read);

        var zone = "UTC";
        if (Open(zip, "agency.txt") is { } agency)
            foreach (var r in agency.Rows())
                if (r.Get("agency_timezone") is { Length: > 0 } z) { zone = z; break; }

        var routes = new Dictionary<string, string>();
        foreach (var r in Need(zip, "routes.txt").Rows())
            if (int.TryParse(r.Get("route_type"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var type) && IsRail(type) && r.Get("route_id") is { Length: > 0 } id)
                routes[id] = RouteLabel(r.Get("route_short_name"), r.Get("route_long_name"), id);

        var stops = new Dictionary<string, (string Name, string? Parent, double? Lat, double? Lon)>();
        foreach (var r in Need(zip, "stops.txt").Rows())
            if (r.Get("stop_id") is { Length: > 0 } id)
                stops[id] = (r.Get("stop_name") ?? id, r.Get("parent_station") is { Length: > 0 } p ? p : null, Num(r.Get("stop_lat")), Num(r.Get("stop_lon")));
        string StationOf(string stop) => stops.TryGetValue(stop, out var s) && s.Parent is { } p && stops.ContainsKey(p) ? p : stop;

        var trips = new Dictionary<string, (string Route, string Service, string? Headsign)>();
        foreach (var r in Need(zip, "trips.txt").Rows())
            if (r.Get("route_id") is { } route && routes.TryGetValue(route, out var label) && r.Get("trip_id") is { Length: > 0 } id && r.Get("service_id") is { Length: > 0 } service)
                trips[id] = (label, service, r.Get("trip_headsign") is { Length: > 0 } h ? h : null);

        var calls = new Dictionary<string, List<TransitCall>>();
        foreach (var r in Need(zip, "stop_times.txt").Rows())
        {
            if (r.Get("trip_id") is not { } id || !trips.ContainsKey(id) || r.Get("stop_id") is not { Length: > 0 } stop) continue;
            var dep = Seconds(r.Get("departure_time")) ?? Seconds(r.Get("arrival_time"));
            var arr = Seconds(r.Get("arrival_time")) ?? dep;
            if (dep is null || arr is null || !int.TryParse(r.Get("stop_sequence"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seq)) continue;
            (calls.TryGetValue(id, out var have) ? have : calls[id] = []).Add(new TransitCall(StationOf(stop), stop, seq, arr.Value, dep.Value));
        }

        var used = calls.Values.SelectMany(c => c).Select(c => c.Station).ToHashSet();
        var airport = used.Where(s => stops.TryGetValue(s, out var x) && x.Name.Contains(airportName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => stops[s].Name.Length).FirstOrDefault()
            ?? throw new InvalidDataException($"No train station's name has \"{airportName}\" in it.");

        var kept = calls.Where(c => c.Value.Any(x => x.Station == airport))
            .Select(c => new TransitTrip(c.Key, trips[c.Key].Route, trips[c.Key].Headsign, trips[c.Key].Service, c.Value.OrderBy(x => x.Seq).ToList()))
            .OrderBy(t => t.Id, StringComparer.Ordinal).ToList();

        // Stations along the line: the longest trip into the airport in order, then any others by name; the airport last.
        var order = kept.Where(t => t.Calls[^1].Station == airport).MaxBy(t => t.Calls.Count)?.Calls.Select(c => c.Station).ToList() ?? [];
        var ids = order.Concat(kept.SelectMany(t => t.Calls).Select(c => c.Station).Distinct().OrderBy(s => stops.TryGetValue(s, out var x) ? x.Name : s, StringComparer.Ordinal))
            .Where(s => s != airport).Distinct().Append(airport).ToList();
        var stations = ids.Select(s => stops.TryGetValue(s, out var x) ? new TransitStation(s, x.Name, x.Lat, x.Lon) : new TransitStation(s, s, null, null)).ToList();

        var needed = kept.Select(t => t.Service).ToHashSet();
        var services = new Dictionary<string, (bool[] Days, DateOnly Start, DateOnly End, List<DateOnly> Added, List<DateOnly> Removed)>();
        (bool[] Days, DateOnly Start, DateOnly End, List<DateOnly> Added, List<DateOnly> Removed) Service(string id) =>
            services.TryGetValue(id, out var s) ? s : services[id] = (new bool[7], DateOnly.MaxValue, DateOnly.MinValue, [], []);
        if (Open(zip, "calendar.txt") is { } calendar)
            foreach (var r in calendar.Rows())
            {
                if (r.Get("service_id") is not { } id || !needed.Contains(id) || Date(r.Get("start_date")) is not { } start || Date(r.Get("end_date")) is not { } end) continue;
                var days = new[] { "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday" }.Select(d => r.Get(d) == "1").ToArray();
                var s = Service(id);
                services[id] = (days, start, end, s.Added, s.Removed);
            }
        if (Open(zip, "calendar_dates.txt") is { } dates)
            foreach (var r in dates.Rows())
                if (r.Get("service_id") is { } id && needed.Contains(id) && Date(r.Get("date")) is { } d)
                    (r.Get("exception_type") == "1" ? Service(id).Added : Service(id).Removed).Add(d);

        var list = services.Select(s => new TransitService(s.Key, s.Value.Days, s.Value.Start, s.Value.End, s.Value.Added.Order().ToList(), s.Value.Removed.Order().ToList()))
            .OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        var until = list.SelectMany(s => s.Added.Append(s.End)).Where(d => d != DateOnly.MinValue).DefaultIfEmpty().Max();
        return new Timetable(airport, stops.TryGetValue(airport, out var a) ? a.Name : airport, zone, stations, kept, list, until == default ? null : until);
    }

    /// <summary>"A Line" from a one- or two-letter short name; else the short name, the long name, or the id.</summary>
    public static string RouteLabel(string? shortName, string? longName, string id) =>
        shortName is { Length: > 0 and <= 2 } s ? $"{s} Line" : shortName is { Length: > 0 } x ? x : longName is { Length: > 0 } l ? l : id;

    /// <summary>"05:58:00", " 5:58:00" or "25:10:00" (after midnight) as seconds from the service day's start.</summary>
    public static int? Seconds(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var p = s.Trim().Split(':');
        return p.Length == 3 && int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)
               && int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out var sec) && m < 60 && sec < 60 && h < 48
            ? h * 3600 + m * 60 + sec : null;
    }

    private static DateOnly? Date(string? s) =>
        DateOnly.TryParseExact(s?.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static double? Num(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static CsvFile? Open(ZipArchive zip, string name) =>
        zip.Entries.FirstOrDefault(e => e.FullName.Equals(name, StringComparison.OrdinalIgnoreCase) || e.FullName.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)) is { } e
            ? new CsvFile(e) : null;

    private static CsvFile Need(ZipArchive zip, string name) => Open(zip, name) ?? throw new InvalidDataException($"The schedule has no {name}.");
}

/// <summary>A GTFS text file, read a row at a time (stop_times.txt is large).</summary>
internal sealed class CsvFile(ZipArchiveEntry entry)
{
    public IEnumerable<CsvRow> Rows()
    {
        using var reader = new StreamReader(entry.Open());
        var header = reader.ReadLine();
        if (header is null) yield break;
        var columns = Split(header.TrimStart('﻿')).Select((h, i) => (h.Trim(), i)).GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().i);
        while (reader.ReadLine() is { } line)
            if (line.Length > 0) yield return new CsvRow(columns, Split(line));
    }

    /// <summary>Splits a CSV line: commas, with double-quoted fields that can hold commas and doubled quotes.</summary>
    public static List<string> Split(string line)
    {
        var fields = new List<string>();
        var sb = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }
}

internal readonly record struct CsvRow(Dictionary<string, int> Columns, List<string> Fields)
{
    public string? Get(string column) => Columns.TryGetValue(column, out var i) && i < Fields.Count ? Fields[i].Trim() : null;
}
