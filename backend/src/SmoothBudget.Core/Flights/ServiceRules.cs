using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmoothBudget.Core.Flights;

/// <summary>
/// The service rules (plan 5.4, L8, DECISIONS.md 414), loaded from the owner's private rules file. The file is built from
/// the company's service manual and never committed: only bands, short items and steps, and section references. The repo
/// has a made-up example (docs/service-rules.example.json) with the same shape.
/// </summary>
public sealed record ServiceRules(string? Source, string Revision, string? RevisionDate, IReadOnlyList<ServicePartner> Partners);

/// <param name="Code">"UA", "DL", "AA" or "AS".</param>
/// <param name="DowngradeCities">Airports where service drops a band (windy or turbulent cities).</param>
public sealed record ServicePartner(
    string Code, string? Name, string? Reference, IReadOnlyList<ServiceAircraft>? Aircraft, IReadOnlyList<string>? DowngradeCities,
    IReadOnlyList<ServiceBand> Bands, ServiceTurbulence? Turbulence, IReadOnlyDictionary<string, string>? Phases,
    IReadOnlyList<CateringStation>? Catering, string? CateringReminder, int? BoardingMinutes = null);

/// <param name="Cabins">"single" or "dual".</param>
public sealed record ServiceAircraft(string Type, string Cabins, bool? Wifi);

public sealed record ServiceBand(string Name, int FromMiles, int ToMiles, IReadOnlyList<CabinService> Cabins);

/// <param name="Cabin">"single" (one class), or in dual class "first", "plus" or "main".</param>
/// <param name="Aircraft">The types this cabin's service is for, when a band's service differs by type; null or empty for any.</param>
/// <param name="Title">The manual's name for the cabin ("Economy Plus and Economy"); the usual name when null.</param>
public sealed record CabinService(
    string Cabin, IReadOnlyList<ServiceItem> Items, IReadOnlyList<string>? Steps, string? Reference, IReadOnlyList<string>? Aircraft = null,
    string? Title = null);

/// <param name="Priority">1 always happens; 2 and 3 are dropped, 3 first, when time is short.</param>
public sealed record ServiceItem(string Name, int Minutes, int Priority);

public sealed record ServiceTurbulence(IReadOnlyList<string>? First, IReadOnlyList<string>? Drop, string? Reference);

/// <param name="Aircraft">The types this applies to; empty or null for all.</param>
/// <param name="Provides">"full" (full service) or "ice" (ice and trash only).</param>
public sealed record CateringStation(string Airport, IReadOnlyList<string>? Aircraft, string Provides, string? Note, string? Reference);

// ---------------------------------------------------------------- the plan for one leg

public sealed record ServiceItemPlan(string Name, int Minutes, int Priority);

public sealed record CabinPlan(string Cabin, string Title, IReadOnlyList<ServiceItemPlan> Items, IReadOnlyList<string> Dropped, IReadOnlyList<string> Steps, string? Reference, int Minutes);

/// <param name="Provides">"full", "ice" or "none" (a line station).</param>
public sealed record CateringPlan(string Airport, string Provides, string Text, string? Reminder, string? Reference);

/// <param name="Band">The band used; <paramref name="Overridden"/> when it's yours from the trip sheet.</param>
/// <param name="Downgraded">One band lower for a windy or turbulent city.</param>
/// <param name="Short">Time is short: some items are dropped.</param>
public sealed record ServicePlan(
    string Carrier, string CarrierName, bool RulesSet, string? Revision, string? Band, IReadOnlyList<string> Bands, int? Miles, bool Downgraded,
    bool Overridden, IReadOnlyList<CabinPlan> Cabins, int? CruiseMinutes, bool Short, string? TurbulenceNote, IReadOnlyList<string> TurbulenceFirst,
    IReadOnlyList<string> TurbulenceDrop, string? Reference, string? Note, CateringPlan? Catering, IReadOnlyDictionary<string, string> Phases,
    bool? Wifi);

public static class ServicePlanner
{
    public static readonly IReadOnlyDictionary<string, string> Carriers = new Dictionary<string, string>
    {
        ["UA"] = "United Express", ["DL"] = "Delta Connection", ["AA"] = "American Eagle", ["AS"] = "Alaska",
    };

    /// <summary>The carrier from a flight number's letters (DL5512 → DL); digits only, or letters it doesn't know, are United Express.</summary>
    public static string CarrierOf(string flight)
    {
        var letters = new string(flight.TakeWhile(char.IsAsciiLetter).ToArray()).ToUpperInvariant();
        return Carriers.ContainsKey(letters) ? letters : "UA";
    }

    /// <summary>What each phase is for, when the rules file doesn't say. Plain and general; the company's procedures come first.</summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultPhases = new Dictionary<string, string>
    {
        ["boarding"] = "Greet passengers, help with bags and keep an eye on the exit rows.",
        ["doors"] = "Doors closed: the safety demo and the cabin check before taxi.",
        ["taxiOut"] = "Seated and belted for takeoff.",
        ["climb"] = "Stay seated until the captain says it's time to get up.",
        ["service"] = "The service window: work the plan below.",
        ["descent"] = "Finish up, collect trash, and secure the cabin and the galley.",
        ["taxiIn"] = "Seated until the plane stops at the gate.",
    };

    private static readonly string[] CabinOrder = ["first", "plus", "main", "single"];

    public static string CabinTitle(string cabin) => cabin switch
    {
        "first" => "First class",
        "plus" => "Economy Plus",
        "main" => "Main cabin",
        _ => "Cabin",
    };

    /// <summary>"CRJ200", "CRJ700", "E175" from the schedule's fleet code or the flight-data service's type code.</summary>
    public static string? AircraftName(string? code) => code is null ? null : new string(code.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant() switch
    {
        "" => null,
        "CR2" or "CRJ2" or "CRJ200" => "CRJ200",
        "CR5" or "CRJ5" or "CRJ550" => "CRJ550",
        "CR7" or "CRJ7" or "CRJ700" => "CRJ700",
        "CR9" or "CRJ9" or "CRJ900" => "CRJ900",
        "E75" or "E75L" or "E75S" or "E7W" or "E175" or "ERJ175" => "E175",
        "E70" or "E170" => "E170",
        var other => other,
    };

    /// <summary>
    /// The leg's type: what flight data says is flying (a swap on the day shows there first), else your schedule's (the CSV's
    /// A/C Type, or the fleet on the text export). Flight data calls a CRJ550 a CRJ700, so a schedule saying CRJ550 wins then.
    /// </summary>
    public static string? LegAircraft(string? flightData, string? schedule)
    {
        var (live, planned) = (AircraftName(flightData), AircraftName(schedule));
        return live is null || (live == "CRJ700" && planned == "CRJ550") ? planned : live;
    }

    /// <summary>The types a plane can be remembered as, by tail (L13).</summary>
    public static readonly string[] AircraftTypes = ["CRJ200", "CRJ550", "CRJ700", "CRJ900", "E175"];

    /// <summary>
    /// Whether flight data's type agrees with the schedule's own type for the leg (L13): none yet, or the same plane once a
    /// CRJ700 that's really a CRJ550 is allowed for. A tail that flies it is only remembered as that type when it does.
    /// </summary>
    public static bool Fits(string? flightData, string pick) =>
        AircraftName(flightData) is null || LegAircraft(flightData, pick) == AircraftName(pick);

    /// <summary>Wifi isn't expected on the CRJ200 (plan 5.4); the rules file can say otherwise per type. Null when the type isn't known.</summary>
    public static bool? Wifi(string? aircraft, ServicePartner? partner) =>
        aircraft is null ? null : partner?.Aircraft?.FirstOrDefault(a => AircraftName(a.Type) == aircraft)?.Wifi ?? aircraft != "CRJ200";

    /// <summary>
    /// The suggested service for a leg: the partner's band for the distance (one lower into or out of a listed windy city),
    /// or the band you chose from the trip sheet; each cabin's items fitted into the usable cruise time; what to do first
    /// and drop when turbulence is moderate or worse along the route; and catering where you land.
    /// </summary>
    public static ServicePlan Plan(
        ServiceRules? rules, string carrier, string? aircraft, string origin, string destination, int? miles, int? cruiseMinutes, string? turbulence,
        string? bandOverride)
    {
        var name = Carriers.GetValueOrDefault(carrier, carrier);
        var partner = rules?.Partners.FirstOrDefault(p => p.Code == carrier);
        var phases = DefaultPhases.ToDictionary(p => p.Key, p => partner?.Phases?.GetValueOrDefault(p.Key) is { Length: > 0 } mine ? mine : p.Value);
        var wifi = Wifi(aircraft, partner);
        if (rules is null || partner is null || partner.Bands.Count == 0)
            return new ServicePlan(carrier, name, false, rules?.Revision, null, [], miles, false, false, [], cruiseMinutes, false, TurbulenceText(turbulence), [], [],
                null, rules is null ? "No service rules are loaded yet. Add your private rules file in Flights settings."
                : $"Service rules for {name} aren't set up yet. See the manual's {name} chapter.", null, phases, wifi);

        var bands = partner.Bands.OrderBy(b => b.FromMiles).ToList();
        ServiceBand? band = null;
        bool downgraded = false, overridden = false;
        if (bandOverride is not null && bands.FirstOrDefault(b => b.Name.Equals(bandOverride, StringComparison.OrdinalIgnoreCase)) is { } chosen)
            (band, overridden) = (chosen, true);
        else if (miles is { } m)
        {
            var i = bands.FindIndex(b => m >= b.FromMiles && m <= b.ToMiles);
            if (i < 0 && m > bands[^1].ToMiles) i = bands.Count - 1;
            if (i < 0 && m < bands[0].FromMiles) i = 0;
            var windy = partner.DowngradeCities?.Any(c => c.Equals(origin, StringComparison.OrdinalIgnoreCase) || c.Equals(destination, StringComparison.OrdinalIgnoreCase)) == true;
            if (windy && i > 0) (i, downgraded) = (i - 1, true);
            band = i >= 0 ? bands[i] : null;
        }

        var dual = partner.Aircraft?.FirstOrDefault(a => AircraftName(a.Type) == aircraft)?.Cabins is { } c ? c == "dual" : aircraft is not (null or "CRJ200");
        var cabins = new List<CabinPlan>();
        var isShort = false;
        if (band is not null)
        {
            // Service written for this type wins; else the service for any type; else (an odd file) all of it.
            var forType = band.Cabins.Where(x => aircraft is not null && x.Aircraft?.Any(t => AircraftName(t) == aircraft) == true).ToList();
            var general = band.Cabins.Where(x => x.Aircraft is null or { Count: 0 }).ToList();
            var pool = forType.Count > 0 ? forType : general.Count > 0 ? general : band.Cabins.ToList();
            var want = pool.Where(x => dual ? x.Cabin != "single" : x.Cabin == "single").ToList();
            if (want.Count == 0) want = pool; // a band written for one layout serves the other too
            foreach (var cab in want.OrderBy(x => Array.IndexOf(CabinOrder, x.Cabin)))
            {
                var (kept, dropped) = Fit(cab.Items, cruiseMinutes);
                if (dropped.Count > 0) isShort = true;
                cabins.Add(new CabinPlan(cab.Cabin, cab.Title is { Length: > 0 } t ? t : CabinTitle(cab.Cabin), kept, dropped, cab.Steps ?? [], cab.Reference,
                    kept.Sum(k => k.Minutes)));
            }
        }

        var rough = turbulence == "moderate";
        var note = band is null ? "The distance isn't known, so pick the service from your trip sheet."
            : aircraft is null && band.Cabins.Any(x => x.Aircraft is { Count: > 0 }) ? "The aircraft isn't known yet, so this is the service for any type. It changes once the plane is."
            : null;
        return new ServicePlan(carrier, name, true, rules.Revision, band?.Name, bands.Select(b => b.Name).ToList(), miles, downgraded, overridden, cabins,
            cruiseMinutes, isShort, TurbulenceText(turbulence), rough ? partner.Turbulence?.First ?? [] : [], rough ? partner.Turbulence?.Drop ?? [] : [],
            partner.Reference, note, Catering(partner, destination, aircraft), phases, wifi);
    }

    /// <summary>Items in order of priority while they fit the time; priority 1 always stays. Without a time, everything stays.</summary>
    public static (IReadOnlyList<ServiceItemPlan> Kept, IReadOnlyList<string> Dropped) Fit(IReadOnlyList<ServiceItem> items, int? minutes)
    {
        var all = items.Select((x, i) => (x, i)).ToList();
        if (minutes is not { } left) return (all.Select(a => new ServiceItemPlan(a.x.Name, a.x.Minutes, a.x.Priority)).ToList(), []);
        var keep = new HashSet<int>();
        var used = 0;
        foreach (var (x, i) in all.OrderBy(a => a.x.Priority).ThenBy(a => a.i))
            if (x.Priority <= 1 || used + x.Minutes <= left)
            {
                keep.Add(i);
                used += x.Minutes;
            }
        return (all.Where(a => keep.Contains(a.i)).Select(a => new ServiceItemPlan(a.x.Name, a.x.Minutes, a.x.Priority)).ToList(),
            all.Where(a => !keep.Contains(a.i)).Select(a => a.x.Name).ToList());
    }

    private static string? TurbulenceText(string? turbulence) => turbulence switch
    {
        "moderate" => "Moderate or worse turbulence is reported or forecast along the route. Do the essentials first and be ready to stop; the captain's call comes first.",
        "light" => "Light turbulence along the route.",
        _ => null,
    };

    /// <summary>"Catering at DEN (CRJ200): full service", "Ice and trash only", or "No catering: line station".</summary>
    public static CateringPlan? Catering(ServicePartner partner, string destination, string? aircraft)
    {
        if (partner.Catering is not { Count: > 0 } stations) return null;
        var here = stations.Where(s => s.Airport.Equals(destination, StringComparison.OrdinalIgnoreCase)).ToList();
        var s = here.FirstOrDefault(x => aircraft is not null && x.Aircraft?.Any(a => AircraftName(a) == aircraft) == true)
                ?? here.FirstOrDefault(x => x.Aircraft is null or { Count: 0 });
        var where = destination.ToUpperInvariant() + (aircraft is null ? "" : $" ({aircraft})");
        if (s is null) return new CateringPlan(destination, "none", $"No catering at {destination.ToUpperInvariant()}: line station.", null, null);
        var what = s.Provides == "ice" ? "ice and trash only" : "full service";
        return new CateringPlan(destination, s.Provides == "ice" ? "ice" : "full", $"Catering at {where}: {what}" + (s.Note is { Length: > 0 } n ? $". {n}" : "."),
            partner.CateringReminder, s.Reference);
    }

    // ---------------------------------------------------------------- reading the file

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };

    public const int MaxBytes = 256 * 1024;

    /// <summary>Reads and checks a rules file. Answers the rules, or what's wrong with the file.</summary>
    public static (ServiceRules? Rules, string? Problem) Read(string json)
    {
        if (json.Length > MaxBytes) return (null, "The rules file is too big (256 KB at most).");
        ServiceRules? r;
        try
        {
            r = JsonSerializer.Deserialize<ServiceRules>(json, Json);
        }
        catch (JsonException ex)
        {
            return (null, $"The rules file isn't valid JSON{(ex.LineNumber is { } l ? $" (line {l + 1})" : "")}.");
        }
        if (r is null || string.IsNullOrWhiteSpace(r.Revision)) return (null, "The rules file needs a revision, like \"Rev 12\".");
        if (r.Partners is null or { Count: 0 }) return (null, "The rules file has no partners.");
        if (r.Partners.Count > 8) return (null, "The rules file has too many partners.");
        foreach (var p in r.Partners)
        {
            if (p is null || !Carriers.ContainsKey(p.Code ?? "")) return (null, "Each partner's code is UA, DL, AA or AS.");
            if (r.Partners.Count(x => x.Code == p.Code) > 1) return (null, $"{p.Code} is in the file twice.");
            if (p.Bands is null || p.Bands.Count > 20) return (null, $"{p.Code}: give 1 to 20 bands.");
            foreach (var b in p.Bands)
            {
                if (b is null || string.IsNullOrWhiteSpace(b.Name) || b.FromMiles < 0 || b.ToMiles < b.FromMiles)
                    return (null, $"{p.Code}: each band needs a name and miles from low to high.");
                if (b.Cabins is null || b.Cabins.Count is 0 or > 6) return (null, $"{p.Code} {b.Name}: give 1 to 6 cabins.");
                foreach (var c in b.Cabins)
                {
                    if (c is null || !CabinOrder.Contains(c.Cabin)) return (null, $"{p.Code} {b.Name}: a cabin is single, first, plus or main.");
                    if (c.Items is null || c.Items.Count > 40 || c.Steps?.Count > 40) return (null, $"{p.Code} {b.Name}: keep each cabin to 40 items and 40 steps.");
                    if (c.Aircraft is { Count: > 10 }) return (null, $"{p.Code} {b.Name}: list at most 10 aircraft for a cabin.");
                    if (c.Items.Any(i => i is null || string.IsNullOrWhiteSpace(i.Name) || i.Minutes is < 0 or > 300 || i.Priority is < 1 or > 3))
                        return (null, $"{p.Code} {b.Name}: each item needs a name, minutes and a priority from 1 to 3.");
                }
            }
            if (p.Aircraft?.Any(a => a is null || a.Cabins is not ("single" or "dual")) == true) return (null, $"{p.Code}: an aircraft's cabins are single or dual.");
            if (p.Catering is { Count: > 300 }) return (null, $"{p.Code}: too many catering stations.");
            if (p.Catering?.Any(s => s is null || string.IsNullOrWhiteSpace(s.Airport) || s.Provides is not ("full" or "ice")) == true)
                return (null, $"{p.Code}: each catering station needs an airport and provides full or ice.");
        }
        if (Strings(r).Any(s => s.Length > 300)) return (null, "Keep each line in the rules file to 300 characters.");
        return (r, null);
    }

    private static IEnumerable<string> Strings(ServiceRules r)
    {
        foreach (var s in new[] { r.Source, r.Revision, r.RevisionDate }) if (s is not null) yield return s;
        foreach (var p in r.Partners)
        {
            foreach (var s in new[] { p.Name, p.Reference, p.CateringReminder }) if (s is not null) yield return s;
            foreach (var s in p.Phases?.Values ?? []) yield return s;
            foreach (var s in (p.Turbulence?.First ?? []).Concat(p.Turbulence?.Drop ?? [])) yield return s;
            foreach (var b in p.Bands)
                foreach (var c in b.Cabins)
                {
                    foreach (var i in c.Items) yield return i.Name;
                    foreach (var s in c.Steps ?? []) yield return s;
                    if (c.Reference is not null) yield return c.Reference;
                    if (c.Title is not null) yield return c.Title;
                    foreach (var t in c.Aircraft ?? []) if (t is not null) yield return t;
                }
            foreach (var s in p.Catering ?? []) if (s.Note is not null) yield return s.Note;
        }
    }
}
