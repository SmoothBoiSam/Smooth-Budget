using SmoothBudget.Core.Flights;

namespace SmoothBudget.Core.Tests;

/// <summary>Live flight and service (plan 5.4, L8, DECISIONS.md 413–414): weather in plain English, the route, and the service plan.</summary>
public class FlightLiveTests
{
    [Theory]
    [InlineData("-SHRA BR", "light rain showers, mist")]
    [InlineData("+TSRA", "thunderstorms with heavy rain")]
    [InlineData("TS", "thunderstorms")]
    [InlineData("FZFG", "freezing fog")]
    [InlineData("VCSH", "showers nearby")]
    [InlineData("-SN", "light snow")]
    [InlineData("BLSN", "blowing snow")]
    [InlineData("RASN", "rain and snow")]
    public void Weather_codes_read_as_words(string wx, string words) => Assert.Equal(words, FlightWeather.Weather(wx));

    [Fact]
    public void A_report_reads_as_a_sentence()
    {
        var r = new WeatherReport("340", 12, 22, "2", "-SN", [new CloudLayer("BKN", 1200), new CloudLayer("OVC", 3000)], -4.4);
        Assert.Equal("Light snow, broken clouds at 1,200 ft, overcast at 3,000 ft, visibility 2 miles, wind 340° at 12 kt, gusting 22, −4°C.", FlightWeather.Describe(r));
        Assert.Equal("Clear, calm.", FlightWeather.Describe(new WeatherReport("0", 0, null, "10+", null, [new CloudLayer("CLR", null)])));
        Assert.Equal("Clear, wind variable at 4 kt.", FlightWeather.Describe(new WeatherReport("VRB", 4, null, "6+", null, [])));
        Assert.Equal("Fog, sky hidden, vertical visibility 100 ft, visibility 1/4 mile, calm.",
            FlightWeather.Describe(new WeatherReport("0", 0, null, "1/4", "FG", [new CloudLayer("OVX", 100)], null, 100)));
    }

    [Theory]
    [InlineData("NEG", "smooth")]
    [InlineData("SMTH-LGT", "light")]
    [InlineData("LGT", "light")]
    [InlineData("LGT-MOD", "moderate")]
    [InlineData("MOD", "moderate")]
    [InlineData("SEV", "moderate")]
    [InlineData("", null)]
    public void Ride_reports_are_rated(string intensity, string? rating) => Assert.Equal(rating, FlightWeather.Rate(intensity));

    [Fact]
    public void The_route_finds_reports_near_it_and_areas_it_crosses()
    {
        var den = new GeoPoint(39.86, -104.67);
        var slc = new GeoPoint(40.79, -111.98);
        var route = FlightWeather.Route(den, slc);
        Assert.True(route.Count > 10);
        Assert.Equal(den, route[0]);
        // A report over the mountains near the line is on it; one over Kansas isn't.
        Assert.True(FlightWeather.FromRoute(new GeoPoint(40.4, -107.5), route) < 50);
        Assert.True(FlightWeather.FromRoute(new GeoPoint(38.5, -98.0), route) > 200);
        // An area the line goes through, and one well south of it.
        var across = new List<GeoPoint> { new(41.5, -109), new(41.5, -107), new(39, -107), new(39, -109) };
        var south = new List<GeoPoint> { new(35, -109), new(35, -107), new(33, -107), new(33, -109) };
        Assert.True(FlightWeather.Touches(across, route));
        Assert.False(FlightWeather.Touches(south, route));
        Assert.Equal("FL350", FlightWeather.Level(35000));
        Assert.Equal("12,000 ft", FlightWeather.Level(12000));
    }

    [Theory]
    [InlineData("DEN", "KDEN")]
    [InlineData("YQR", "CYQR")]
    [InlineData("ANC", "PANC")]
    [InlineData("HNL", "PHNL")]
    public void Weather_uses_four_letter_codes(string code, string icao) => Assert.Equal(icao, Airports.Icao(code));

    [Theory]
    [InlineData("CRJ7", "CR5", "CRJ550")] // flight data can't tell a CRJ550 from a CRJ700; the planned type can
    [InlineData("CRJ7", null, null)] // and alone it isn't a type: it waits for the plane's registry entry
    [InlineData("E75L", "CRJ550", "E175")] // a swap on the day
    [InlineData("CRJ2", null, "CRJ200")]
    [InlineData(null, "ERJ-175", "E175")]
    [InlineData(null, "CRJ 200", "CRJ200")]
    [InlineData(null, null, null)]
    public void The_leg_type_comes_from_flight_data_then_the_planned_type(string? live, string? planned, string? want) =>
        Assert.Equal(want, FlightCodes.LegAircraft(live, planned));

    [Theory]
    [InlineData("5501", "UA")]
    [InlineData("DL5512", "DL")]
    [InlineData("AA123", "AA")]
    [InlineData("ZZ12", "UA")]
    public void The_carrier_comes_from_the_flight_numbers_letters(string flight, string carrier) => Assert.Equal(carrier, FlightCodes.CarrierOf(flight));

    [Theory]
    [InlineData("DEN", "Denver, CO", "America/Denver")]
    [InlineData("DFW", "Dallas, TX", "America/Chicago")]
    [InlineData("PHX", "Phoenix, AZ", "America/Phoenix")]
    [InlineData("RAP", "Rapid City, SD", "America/Denver")]
    [InlineData("YQR", "Regina, SK", "America/Regina")]
    public void Airports_know_their_town_and_time_zone(string code, string place, string zone) =>
        Assert.Equal((place, zone), (Airports.Find(code)!.Location, Airports.Find(code)!.Zone));

    [Fact]
    public void Every_airport_has_a_state_and_a_real_time_zone()
    {
        foreach (var code in new[] { "ABI", "ANC", "HNL", "YYZ", "EVV", "LWS", "DIK", "BFF", "IPL" })
        {
            var a = Airports.Find(code)!;
            Assert.NotNull(a.State);
            Assert.NotNull(TimeZoneInfo.FindSystemTimeZoneById(a.Zone!));
        }
    }
}
