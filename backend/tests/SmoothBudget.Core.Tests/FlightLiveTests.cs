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

    // ---------------------------------------------------------------- the service plan (made-up rules, like the example file)

    private static ServiceRules Rules() => new("Made-up", "Test 1", null,
    [
        new ServicePartner("UA", "United Express", "Ch 3",
            [new ServiceAircraft("CRJ200", "single", false), new ServiceAircraft("E175", "dual", true)], ["ASE"],
            [
                new ServiceBand("Short", 1, 300, [new CabinService("single", [new ServiceItem("Water", 5, 1)], ["Offer water."], "3.1")]),
                new ServiceBand("Medium", 301, 900,
                [
                    new CabinService("single", [new ServiceItem("Drinks", 20, 1), new ServiceItem("Snacks", 10, 2), new ServiceItem("Refills", 10, 3)], null, "3.2"),
                    new CabinService("first", [new ServiceItem("Drinks and snack", 15, 1), new ServiceItem("Refills", 5, 3)], null, "3.2"),
                    new CabinService("main", [new ServiceItem("Drinks", 20, 1), new ServiceItem("Snacks", 10, 2)], null, "3.2"),
                ]),
            ],
            new ServiceTurbulence(["Cold drinks only"], ["Hot drinks"], "3.9"), null,
            [new CateringStation("DEN", ["CRJ200"], "full", "You stock the carts.", "5.1"), new CateringStation("DEN", null, "full", null, "5.1"),
             new CateringStation("SLC", null, "ice", null, "5.1")], "Check the receipts."),
    ]);

    [Fact]
    public void The_band_comes_from_the_distance_and_the_cabins_from_the_aircraft()
    {
        var single = ServicePlanner.Plan(Rules(), "UA", "CRJ200", "COS", "SLC", 500, null, null, null);
        Assert.Equal("Medium", single.Band);
        Assert.Equal(["single"], single.Cabins.Select(c => c.Cabin));
        Assert.Equal(3, single.Cabins[0].Items.Count);
        Assert.False(single.Wifi);
        Assert.Equal("Catering at SLC (CRJ200): ice and trash only.", single.Catering!.Text);

        var dual = ServicePlanner.Plan(Rules(), "UA", "E175", "COS", "DEN", 500, null, null, null);
        Assert.Equal(["first", "main"], dual.Cabins.Select(c => c.Cabin));
        Assert.True(dual.Wifi);
        Assert.Equal("Catering at DEN (E175): full service.", dual.Catering!.Text);
        Assert.Equal("Catering at DEN (CRJ200): full service. You stock the carts.", ServicePlanner.Plan(Rules(), "UA", "CRJ200", "COS", "DEN", 500, null, null, null).Catering!.Text);
        Assert.Equal("none", ServicePlanner.Plan(Rules(), "UA", "E175", "DEN", "BOI", 500, null, null, null).Catering!.Provides);
    }

    [Fact]
    public void A_cabin_written_for_some_types_wins_for_them_with_its_own_name()
    {
        var rules = new ServiceRules(null, "Test 2", null,
        [
            new ServicePartner("UA", null, null, [new ServiceAircraft("CRJ550", "dual", true)], null,
            [
                new ServiceBand("Short", 1, 400,
                [
                    new CabinService("single", [new ServiceItem("Water walk", 10, 1)], null, "2.1", null, "Economy"),
                    new CabinService("first", [new ServiceItem("Drinks", 10, 1)], null, "3.4", ["CRJ700", "E175"]),
                    new CabinService("first", [new ServiceItem("Drinks and snack basket", 15, 1)], null, "3.1", ["CRJ550"]),
                    new CabinService("main", [new ServiceItem("Water walk", 10, 1)], null, "3.3", ["CRJ550"], "Economy Plus and Economy"),
                ]),
            ], null, null, null, null),
        ]);
        Assert.True(ServicePlanner.Read(System.Text.Json.JsonSerializer.Serialize(rules, System.Text.Json.JsonSerializerOptions.Web)).Problem is null);

        var crj550 = ServicePlanner.Plan(rules, "UA", ServicePlanner.AircraftName("CR5"), "DEN", "COS", 100, null, null, null);
        Assert.Equal([("first", "First class", "3.1"), ("main", "Economy Plus and Economy", "3.3")], crj550.Cabins.Select(c => (c.Cabin, c.Title, c.Reference)));
        var e175 = ServicePlanner.Plan(rules, "UA", "E175", "DEN", "COS", 100, null, null, null);
        Assert.Equal(["3.4"], e175.Cabins.Select(c => c.Reference));
        var unknown = ServicePlanner.Plan(rules, "UA", null, "DEN", "COS", 100, null, null, null);
        Assert.Equal([("single", "Economy")], unknown.Cabins.Select(c => (c.Cabin, c.Title)));
        Assert.StartsWith("The aircraft isn't known yet", unknown.Note);
    }

    [Theory]
    [InlineData("CRJ7", "CR5", "CRJ550")] // flight data can't tell a CRJ550 from a CRJ700; the schedule can
    [InlineData("CRJ7", "CR7", "CRJ700")]
    [InlineData("E75L", "CR7", "E175")] // a swap on the day
    [InlineData(null, "ERJ-175", "E175")]
    [InlineData(null, "CRJ 200", "CRJ200")]
    [InlineData(null, null, null)]
    public void The_leg_type_comes_from_flight_data_then_the_schedule(string? live, string? schedule, string? want) =>
        Assert.Equal(want, ServicePlanner.LegAircraft(live, schedule));

    [Theory]
    [InlineData("CRJ7", "CRJ550", true)] // a CRJ550 shows up as a CRJ700 in flight data
    [InlineData("CRJ7", "CRJ700", true)]
    [InlineData(null, "CRJ550", true)]
    [InlineData("E75L", "CRJ550", false)] // swapped: not the plane you picked
    [InlineData("CRJ9", "CRJ700", false)]
    public void A_plane_is_remembered_as_its_legs_type_only_when_flight_data_agrees(string? live, string pick, bool fits) =>
        Assert.Equal(fits, ServicePlanner.Fits(live, pick));

    [Fact]
    public void Short_time_drops_the_least_needed_items_first_and_keeps_the_must_dos()
    {
        var plan = ServicePlanner.Plan(Rules(), "UA", "CRJ200", "COS", "SLC", 500, 32, null, null);
        Assert.True(plan.Short);
        Assert.Equal(["Drinks", "Snacks"], plan.Cabins[0].Items.Select(i => i.Name));
        Assert.Equal(["Refills"], plan.Cabins[0].Dropped);
        var tight = ServicePlanner.Plan(Rules(), "UA", "CRJ200", "COS", "SLC", 500, 5, null, null);
        Assert.Equal(["Drinks"], tight.Cabins[0].Items.Select(i => i.Name)); // a must-do stays even past the time
        Assert.False(ServicePlanner.Plan(Rules(), "UA", "CRJ200", "COS", "SLC", 500, 60, null, null).Short);
    }

    [Fact]
    public void Windy_cities_drop_a_band_and_the_trip_sheet_wins()
    {
        var windy = ServicePlanner.Plan(Rules(), "UA", "CRJ200", "ASE", "SLC", 400, null, null, null);
        Assert.Equal("Short", windy.Band);
        Assert.True(windy.Downgraded);
        var yours = ServicePlanner.Plan(Rules(), "UA", "CRJ200", "ASE", "SLC", 400, null, null, "medium");
        Assert.Equal("Medium", yours.Band);
        Assert.True(yours.Overridden);
    }

    [Fact]
    public void Turbulence_says_what_to_do_first_and_other_partners_say_they_are_not_set_up()
    {
        var rough = ServicePlanner.Plan(Rules(), "UA", "CRJ200", "COS", "SLC", 500, null, "moderate", null);
        Assert.Equal(["Cold drinks only"], rough.TurbulenceFirst);
        Assert.Equal(["Hot drinks"], rough.TurbulenceDrop);
        Assert.Empty(ServicePlanner.Plan(Rules(), "UA", "CRJ200", "COS", "SLC", 500, null, "light", null).TurbulenceFirst);

        var other = ServicePlanner.Plan(Rules(), "DL", "E175", "COS", "SLC", 500, null, null, null);
        Assert.False(other.RulesSet);
        Assert.Contains("Delta Connection aren't set up yet", other.Note);
        var none = ServicePlanner.Plan(null, "UA", "CRJ200", "COS", "SLC", 500, null, null, null);
        Assert.Contains("No service rules", none.Note);
        Assert.False(none.Wifi);
    }

    [Theory]
    [InlineData("5501", "UA")]
    [InlineData("DL5512", "DL")]
    [InlineData("AA123", "AA")]
    [InlineData("ZZ12", "UA")]
    public void The_carrier_comes_from_the_flight_numbers_letters(string flight, string carrier) => Assert.Equal(carrier, ServicePlanner.CarrierOf(flight));

    [Fact]
    public void A_rules_file_is_checked_before_its_kept()
    {
        Assert.Null(ServicePlanner.Read("""{"revision":"R1","partners":[{"code":"UA","bands":[{"name":"A","fromMiles":0,"toMiles":10,"cabins":[{"cabin":"single","items":[]}]}]}]}""").Problem);
        Assert.Contains("valid JSON", ServicePlanner.Read("{nope").Problem);
        Assert.Contains("revision", ServicePlanner.Read("""{"partners":[]}""").Problem);
        Assert.Contains("UA, DL, AA or AS", ServicePlanner.Read("""{"revision":"R1","partners":[{"code":"XX","bands":[]}]}""").Problem);
        Assert.Contains("low to high", ServicePlanner.Read("""{"revision":"R1","partners":[{"code":"UA","bands":[{"name":"A","fromMiles":50,"toMiles":10,"cabins":[]}]}]}""").Problem);
        Assert.Contains("priority", ServicePlanner.Read("""{"revision":"R1","partners":[{"code":"UA","bands":[{"name":"A","fromMiles":0,"toMiles":10,"cabins":[{"cabin":"single","items":[{"name":"x","minutes":5,"priority":9}]}]}]}]}""").Problem);
    }
}
