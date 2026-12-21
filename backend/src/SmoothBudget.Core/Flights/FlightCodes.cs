namespace SmoothBudget.Core.Flights;

/// <summary>
/// Carriers and aircraft types (plan 5.4, L13): which partner a flight number flies for, the type names the app uses, and
/// whether wifi is expected. The app plans no service (DECISIONS.md 443): the ride graph and the flight's length are there
/// for your own judgement.
/// </summary>
public static class FlightCodes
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

    /// <summary>"CRJ200", "CRJ700", "E175" from a CSV type, the flight-data service's type code or the short code the app shows ("550").</summary>
    public static string? AircraftName(string? code) => code is null ? null : new string(code.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant() switch
    {
        "" => null,
        "200" or "CR2" or "CRJ2" or "CRJ200" => "CRJ200",
        "550" or "CR5" or "CRJ5" or "CRJ550" => "CRJ550",
        "700" or "CR7" or "CRJ7" or "CRJ700" => "CRJ700",
        "900" or "CR9" or "CRJ9" or "CRJ900" => "CRJ900",
        "175" or "E75" or "E75L" or "E75S" or "E7W" or "E175" or "ERJ175" => "E175",
        "E70" or "E170" => "E170",
        var other => other,
    };

    /// <summary>
    /// The leg's type without its plane's registry entry (L13): what flight data says is flying (a swap on the day shows
    /// there first), except a CRJ700, which could be a CRJ550; then the leg's own planned type (your choice for the trip, or
    /// the CSV's), else not known.
    /// </summary>
    public static string? LegAircraft(string? flightData, string? planned)
    {
        var live = AircraftName(flightData);
        return live is null || live == "CRJ700" ? AircraftName(planned) : live;
    }

    /// <summary>The types you can set a trip to before its planes are known (L13).</summary>
    public static readonly string[] AircraftTypes = ["CRJ200", "CRJ550", "CRJ700", "E175"];

    /// <summary>Wifi isn't expected on the CRJ200 (plan 5.4). Null when the type isn't known.</summary>
    public static bool? Wifi(string? aircraft) => aircraft is null ? null : aircraft != "CRJ200";
}
