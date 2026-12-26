namespace SmoothBudget.Core.Flights;

/// <summary>
/// Turbulence as EDR (eddy dissipation rate to the 1/3 power, m^2/3 s^-1), the aircraft-independent measure NOAA's
/// turbulence model gives and airliners report automatically, and what it feels like by aircraft weight class
/// (DECISIONS.md 470). The thresholds are the GTG nowcast's own (EDR x 100, light / moderate / severe / extreme):
/// light aircraft 13 / 16 / 36 / 64, medium 15 / 20 / 44 / 79, heavy 17 / 24 / 54 / 96.
/// </summary>
public static class Turbulence
{
    public const string Light = "light";
    public const string Medium = "medium";
    public const string Heavy = "heavy";

    /// <summary>A weight class's EDR thresholds: where light, moderate, severe and extreme start.</summary>
    public sealed record Thresholds(double Light, double Moderate, double Severe, double Extreme);

    public static Thresholds For(string weightClass) => weightClass switch
    {
        Light => new(0.13, 0.16, 0.36, 0.64),
        Heavy => new(0.17, 0.24, 0.54, 0.96),
        _ => new(0.15, 0.20, 0.44, 0.79),
    };

    // Wide-bodies (ICAO wake category heavy, over about 300,000 lb).
    private static readonly HashSet<string> HeavyTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "A306", "A30B", "A310", "A332", "A333", "A337", "A338", "A339", "A342", "A343", "A345", "A346", "A359", "A35K", "A388", "A3ST",
        "B741", "B742", "B743", "B744", "B748", "B74S", "B762", "B763", "B764", "B772", "B773", "B77L", "B77W", "B778", "B779",
        "B788", "B789", "B78X", "MD11", "DC10", "C17", "C5", "C5M", "KC10", "K35R", "IL76", "AN12", "AN124", "A400", "B52",
    };

    // Small airplanes (under 15,500 lb): pistons, small turboprops and the smallest jets.
    private static readonly HashSet<string> LightTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "C150", "C152", "C162", "C170", "C172", "C175", "C177", "C180", "C182", "C185", "C195", "C205", "C206", "C207", "C208", "C210",
        "C303", "C310", "C320", "C335", "C340", "C402", "C404", "C414", "C421", "C425", "C441", "P210", "T206", "T210",
        "C510", "C525", "C25A", "C25B", "E50P", "EA50", "SF50", "PC12", "PC6T", "TBM7", "TBM8", "TBM9", "KODI", "GA8",
        "BE20", "BE30", "BE9L", "BE9T", "BE10", "BE99", "BE33", "BE35", "BE36", "BE55", "BE58", "BE60", "BE76", "BE95", "BE19", "BE23", "BE24",
        "SR20", "SR22", "S22T", "DA20", "DA40", "DA42", "DA62", "M20P", "M20T", "M20J", "M20K", "AA5", "AA1", "LJ23", "MU2", "AC90", "AC95",
        "P28A", "P28B", "P28R", "P28T", "P32R", "P32T", "PA18", "PA22", "PA23", "PA24", "PA27", "PA28", "PA30", "PA31", "PA32", "PA34", "PA44",
        "PA46", "P46T", "PA60", "PA12", "J3", "C77R", "RV6", "RV7", "RV8", "RV10", "RV12", "BT36", "B36T", "DHC2", "DHC3", "DHC6",
    };

    /// <summary>
    /// The weight class of an aircraft type code (ICAO, like "CRJ7" or "C172"): heavy for wide-bodies, light for small
    /// airplanes, medium for the rest, including airliners like yours and anything unknown.
    /// </summary>
    public static string ClassOf(string? type)
    {
        var t = (type ?? "").Trim().ToUpperInvariant();
        if (t.Length == 0) return Medium;
        if (HeavyTypes.Contains(t)) return Heavy;
        if (LightTypes.Contains(t) || t.StartsWith("PA", StringComparison.Ordinal) || t.StartsWith("RV", StringComparison.Ordinal)) return Light;
        return Medium;
    }

    /// <summary>
    /// What a pilot's words mean as EDR (DECISIONS.md 470), for the aircraft that reported it: the middle of that class's
    /// band for the word ("MOD" is halfway from moderate to severe), the threshold for an in-between word ("LGT-MOD" is
    /// where moderate starts). A small plane's moderate is less turbulence than an airliner's; a wide-body's is more.
    /// Null when it says nothing about the ride.
    /// </summary>
    public static double? ReportEdr(string? intensity, string reporterClass)
    {
        var i = (intensity ?? "").Trim().ToUpperInvariant().Replace(' ', '-');
        if (i.Length == 0) return null;
        var t = For(reporterClass);
        return i switch
        {
            "NEG" or "SMTH" or "SMOOTH" or "NIL" => 0.05,
            "SMTH-LGT" or "NEG-LGT" => (0.05 + t.Light) / 2,
            "LGT" or "LIGHT" => (t.Light + t.Moderate) / 2,
            "LGT-MOD" => t.Moderate,
            "MOD" or "MODERATE" => (t.Moderate + t.Severe) / 2,
            "MOD-SEV" => t.Severe,
            "SEV" or "SEVERE" => (t.Severe + t.Extreme) / 2,
            "SEV-EXTM" or "SEV-EXTRM" => t.Extreme,
            "EXTM" or "EXTRM" or "EXTREME" => t.Extreme + 0.1,
            _ => FlightWeather.Rate(i) switch
            {
                "severe" => (t.Severe + t.Extreme) / 2,
                "moderate" => (t.Moderate + t.Severe) / 2,
                "light" => (t.Light + t.Moderate) / 2,
                "smooth" => 0.05,
                _ => null,
            },
        };
    }

    /// <summary>The ride an EDR means for an aircraft of this class: "smooth", "light", "moderate" or "severe".</summary>
    public static string Rating(double edr, string weightClass)
    {
        var t = For(weightClass);
        return edr >= t.Severe ? "severe" : edr >= t.Moderate ? "moderate" : edr >= t.Light ? "light" : "smooth";
    }
}

/// <summary>A turbulence grid (NOAA's nowcast): EDR at a place and altitude, as of when it's valid.</summary>
public interface IRideGrid
{
    DateTime ValidUtc { get; }
    /// <summary>EDR there, at that altitude (feet); null outside the grid.</summary>
    double? Edr(GeoPoint at, int feet);
}

/// <summary>
/// NOAA's turbulence nowcast (GTGN) held in memory (DECISIONS.md 470): EDR x 100 as one byte per cell, one layer per
/// altitude level, on its Lambert conformal grid. Read at the cell nearest the point (each cell already the roughest of
/// the 3 km cells it holds), between the two levels around the altitude.
/// </summary>
public sealed class LambertRideGrid : IRideGrid
{
    private readonly double n, f, rho0, x0, y0, lov, radius, dx;
    public int Nx { get; }
    public int Ny { get; }
    public DateTime ValidUtc { get; }
    /// <summary>Each level's altitude in feet, lowest first.</summary>
    public IReadOnlyList<int> LevelFeet { get; }
    private readonly IReadOnlyList<byte[]> layers;

    /// <param name="lat1">The first grid point (south-west corner), degrees.</param>
    /// <param name="lon1">Its longitude, degrees east or west.</param>
    /// <param name="latin">The standard parallel (one, tangent), degrees.</param>
    /// <param name="lov">The orientation longitude, degrees.</param>
    /// <param name="dxMeters">The grid spacing.</param>
    /// <param name="layers">Per level, Nx x Ny bytes of EDR x 100, rows from south to north.</param>
    public LambertRideGrid(DateTime validUtc, int nx, int ny, double lat1, double lon1, double latin, double lov, double dxMeters,
        IReadOnlyList<int> levelFeet, IReadOnlyList<byte[]> layers, double radiusMeters = 6_371_229)
    {
        (ValidUtc, Nx, Ny, LevelFeet, this.layers, radius, dx) = (validUtc, nx, ny, levelFeet, layers, radiusMeters, dxMeters);
        this.lov = Norm(lov);
        var phi1 = Deg(latin);
        n = Math.Sin(phi1);
        f = Math.Cos(phi1) * Math.Pow(Math.Tan(Math.PI / 4 + phi1 / 2), n) / n;
        rho0 = Rho(phi1);
        (x0, y0) = Xy(lat1, lon1);
    }

    private static double Deg(double d) => d * Math.PI / 180;
    private static double Norm(double lon) => lon > 180 ? lon - 360 : lon;
    private double Rho(double phi) => radius * f / Math.Pow(Math.Tan(Math.PI / 4 + phi / 2), n);

    private (double X, double Y) Xy(double lat, double lon)
    {
        var rho = Rho(Deg(lat));
        var dl = Norm(Norm(lon) - lov);
        var theta = n * Deg(dl);
        return (rho * Math.Sin(theta), rho0 - rho * Math.Cos(theta));
    }

    /// <summary>The grid cell (column, row) nearest a place, as fractions; outside the grid when off its edges.</summary>
    public (double I, double J) Cell(GeoPoint p)
    {
        var (x, y) = Xy(p.Lat, p.Lon);
        return ((x - x0) / dx, (y - y0) / dx);
    }

    public double? Edr(GeoPoint at, int feet)
    {
        var (fi, fj) = Cell(at);
        var (ci, cj) = ((int)Math.Round(fi), (int)Math.Round(fj));
        if (ci < 0 || cj < 0 || ci >= Nx || cj >= Ny || LevelFeet.Count == 0) return null;
        // The two levels around the altitude, and how far between them.
        var k = 0;
        while (k < LevelFeet.Count - 1 && LevelFeet[k + 1] <= feet) k++;
        var k2 = Math.Min(k + 1, LevelFeet.Count - 1);
        var share = k2 == k ? 0 : Math.Clamp((double)(feet - LevelFeet[k]) / (LevelFeet[k2] - LevelFeet[k]), 0, 1);
        // 0 is a cell under the ground (the file has nothing there): the other level, or nothing.
        int At(int level) => layers[level][cj * Nx + ci];
        var (lo, hi) = (At(k), At(k2));
        if (lo == 0 && hi == 0) return null;
        if (lo == 0) return hi / 100.0;
        if (hi == 0) return lo / 100.0;
        return (lo * (1 - share) + hi * share) / 100.0;
    }
}
