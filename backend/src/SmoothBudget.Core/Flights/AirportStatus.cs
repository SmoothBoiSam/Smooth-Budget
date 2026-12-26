using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SmoothBudget.Core.Flights;

/// <summary>An airport's operations now (DECISIONS.md 474): "ok" (green), "delay" (yellow) or "stop" (red), in a few words, and why.</summary>
public sealed record AirportOps(string Level, string Text, string? Reason = null);

/// <summary>
/// The FAA's airport status (nasstatus.faa.gov, DECISIONS.md 474): ground stops, ground delay programs, departure and arrival
/// delays and closures, by airport, read into what each airport's pill says. A ground stop or ground delay at an airport
/// holds flights flying into it; departure and arrival delays are at the airport itself.
/// </summary>
public static partial class AirportStatus
{
    /// <summary>One thing the FAA lists for an airport.</summary>
    /// <param name="Kind">"stop", "program" (a ground delay program), "departure", "arrival" or "closed".</param>
    /// <param name="Until">A ground stop's end as the FAA writes it ("7:30 pm EST"); a closure's reopening, in UTC.</param>
    public sealed record Entry(string Kind, int? Min, int? Max, int? Avg, string? Until, DateTime? ReopenUtc, string? Reason);

    [GeneratedRegex(@"(\d+)\s*hours?|(\d+)\s*minutes?", RegexOptions.IgnoreCase)]
    private static partial Regex DurationParts();

    [GeneratedRegex(@"AD AP CLSD(?! TO)")]
    private static partial Regex FullClosure();

    /// <summary>"1 hour and 15 minutes" as 75; null when it isn't a duration.</summary>
    public static int? Minutes(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var total = 0;
        var any = false;
        foreach (Match m in DurationParts().Matches(text))
        {
            any = true;
            if (m.Groups[1].Success) total += 60 * int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (m.Groups[2].Success) total += int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        return any ? total : null;
    }

    /// <summary>75 as "1 h 15 min", 45 as "45 min", 120 as "2 h".</summary>
    public static string Duration(int minutes) =>
        minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";

    /// <summary>The FAA's reason in plain words ("WX:Low Ceilings" is "Low ceilings", "VOL:Volume" is "Heavy traffic"); null when it says nothing.</summary>
    public static string? Reason(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var last = raw.Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        var key = last.ToLowerInvariant();
        string? said = key switch
        {
            "vol" or "volume" or "airport volume" or "airspace volume" => "Heavy traffic",
            "wx" or "weather" => "Weather",
            "staff" or "staffing" => "Staffing",
            "rwy" or "runway" or "runway construction" => "Runway work",
            "eqpt" or "equipment" or "equipment outage" => "Equipment outage",
            "mit" or "tm initiatives" => "Traffic management",
            "other" or "" => null,
            _ => char.ToUpperInvariant(last[0]) + last[1..].ToLowerInvariant(),
        };
        return said;
    }

    /// <summary>A closure's "Dec 29 at 18:00 UTC." in UTC: this year, or the next when that's long past.</summary>
    public static DateTime? WhenUtc(string? text, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().TrimEnd('.').Replace(" UTC", "", StringComparison.Ordinal);
        if (!DateTime.TryParseExact($"{t} {nowUtc.Year}", "MMM dd 'at' HH:mm yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when)) return null;
        if (when < nowUtc.AddDays(-180)) when = when.AddYears(1);
        else if (when > nowUtc.AddDays(180)) when = when.AddYears(-1);
        return DateTime.SpecifyKind(when, DateTimeKind.Utc);
    }

    /// <summary>
    /// Reads the FAA's feed: every element with an airport (ARPT) in it, by the list it's in. Closures count only when the
    /// whole airport is closed and it has started (not "closed to non-scheduled transient GA", which airlines fly through).
    /// </summary>
    public static Dictionary<string, List<Entry>> Parse(string xml, DateTime nowUtc)
    {
        var result = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException)
        {
            return result;
        }
        static string? Get(XElement e, string name) => e.Element(name)?.Value.Trim() is { Length: > 0 } v ? v : null;
        foreach (var e in doc.Descendants().Where(x => x.Element("ARPT") is not null))
        {
            var airport = Get(e, "ARPT")!.ToUpperInvariant();
            var list = e.Ancestors().FirstOrDefault(a => a.Name.LocalName.EndsWith("_List", StringComparison.Ordinal))?.Name.LocalName ?? "";
            var reason = Get(e, "Reason");
            var found = new List<Entry>();
            switch (list)
            {
                case "Ground_Stop_List":
                    found.Add(new Entry("stop", null, null, null, Get(e, "End_Time"), null, reason));
                    break;
                case "Ground_Delay_List":
                    found.Add(new Entry("program", null, Minutes(Get(e, "Max")), Minutes(Get(e, "Avg")), null, null, reason));
                    break;
                case "Arrival_Departure_Delay_List":
                    foreach (var d in e.Elements("Arrival_Departure"))
                    {
                        var kind = (string?)d.Attribute("Type") is { } type && type.StartsWith("Arr", StringComparison.OrdinalIgnoreCase) ? "arrival" : "departure";
                        found.Add(new Entry(kind, Minutes(Get(d, "Min")), Minutes(Get(d, "Max")), null, null, null, reason));
                    }
                    break;
                case "Airport_Closure_List":
                    var start = WhenUtc(Get(e, "Start"), nowUtc);
                    var reopen = WhenUtc(Get(e, "Reopen"), nowUtc);
                    if (reason is not null && FullClosure().IsMatch(reason) && (start is null || start <= nowUtc) && (reopen is null || reopen > nowUtc))
                        found.Add(new Entry("closed", null, null, null, null, reopen, null));
                    break;
            }
            if (found.Count == 0) continue;
            if (!result.TryGetValue(airport, out var entries)) result[airport] = entries = [];
            entries.AddRange(found);
        }
        return result;
    }

    /// <summary>
    /// What an airport's pill says: closed or a ground stop (red), else a ground delay program or delays (yellow, the
    /// direction your flight goes there first), else on time (green). <paramref name="departing"/>: you leave from it.
    /// <paramref name="local"/> writes a UTC time in the airport's own time.
    /// </summary>
    public static AirportOps For(IReadOnlyDictionary<string, List<Entry>> all, string airport, bool departing, Func<DateTime, string> local)
    {
        if (!all.TryGetValue(airport, out var entries) || entries.Count == 0) return new AirportOps("ok", "On time");
        if (entries.FirstOrDefault(e => e.Kind == "closed") is { } closed)
            return new AirportOps("stop", closed.ReopenUtc is { } r ? $"Closed until {local(r)}" : "Closed");
        if (entries.FirstOrDefault(e => e.Kind == "stop") is { } stop)
            return new AirportOps("stop", stop.Until is { } u ? $"Ground stop until {u.ToUpperInvariant()}" : "Ground stop", Reason(stop.Reason));
        if (entries.FirstOrDefault(e => e.Kind == "program") is { } program)
            return new AirportOps("delay", program.Avg is { } avg ? $"Ground delay · avg {Duration(avg)}" : "Ground delay", Reason(program.Reason));
        var mine = departing ? "departure" : "arrival";
        if (entries.Where(e => e.Kind is "departure" or "arrival").OrderBy(e => e.Kind == mine ? 0 : 1).FirstOrDefault() is { } delay)
        {
            // "31–45 min" when both are under an hour, else "1 h–1 h 15 min".
            var range = delay.Min is { } lo && delay.Max is { } hi && hi > lo ? hi < 60 ? $"{lo}–{hi} min" : $"{Duration(lo)}–{Duration(hi)}"
                : (delay.Max ?? delay.Min) is { } one ? Duration(one) : null;
            var word = delay.Kind == "departure" ? "Departure delays" : "Arrival delays";
            return new AirportOps("delay", range is null ? word : $"{word} {range}", Reason(delay.Reason));
        }
        return new AirportOps("ok", "On time");
    }
}
