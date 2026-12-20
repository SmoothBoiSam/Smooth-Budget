using System.Text.RegularExpressions;

namespace SmoothBudget.Api.Flights;

/// <summary>The FAA's public aircraft registry, for a plane's model by tail number (L13). Off in tests.</summary>
public sealed class AircraftRegistryOptions
{
    public Uri BaseAddress { get; set; } = new("https://registry.faa.gov/AircraftInquiry/Search/");
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// A plane's type from the FAA registry (L13, DECISIONS.md 437). Flight data calls a CRJ550 a CRJ700, but the registry
/// lists their models apart (CL-600-2C11 and CL-600-2C10), so the type is certain once a flight has a US tail number.
/// Each tail is looked up once and kept. Only the tail number is sent, from the server, with a generic app name.
/// </summary>
public sealed partial class AircraftRegistryClient(HttpClient http, AircraftRegistryOptions options)
{
    [GeneratedRegex(@"^N[1-9][0-9A-Z]{0,4}$")]
    private static partial Regex NNumber();

    // The aircraft's model is the first "Model" cell on the page (the engine's comes later).
    [GeneratedRegex("data-label=\"Model\"[^>]*>\\s*([^<]+?)\\s*<")]
    private static partial Regex ModelCell();

    /// <summary>A US tail number the registry can answer for.</summary>
    public static bool IsUs(string? tail) => tail is not null && NNumber().IsMatch(tail);

    /// <summary>The app's type for a registry model, or null for one it doesn't fly.</summary>
    public static string? TypeOf(string? model) =>
        model is null ? null : new string(model.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant() switch
        {
            var m when m.Contains("2C11") => "CRJ550",
            var m when m.Contains("2C10") => "CRJ700",
            var m when m.Contains("2B19") => "CRJ200",
            var m when m.Contains("2D24") || m.Contains("2D15") => "CRJ900",
            var m when m.StartsWith("ERJ170200") => "E175",
            var m when m.StartsWith("ERJ170100") => "E170",
            _ => null,
        };

    /// <summary>The registry's model for the tail, or null when it can't be had (not a US tail, not found, or no answer).</summary>
    public async Task<string?> ModelAsync(string tail, CancellationToken ct)
    {
        if (!options.Enabled || !IsUs(tail)) return null;
        using var res = await http.GetAsync(new Uri(options.BaseAddress, $"NNumberResult?nNumberTxt={tail}"), ct);
        if (!res.IsSuccessStatusCode) return null;
        var model = ModelCell().Match(await res.Content.ReadAsStringAsync(ct));
        return model.Success && model.Groups[1].Value.Trim() is { Length: > 0 and <= 40 } m ? m : null;
    }
}
