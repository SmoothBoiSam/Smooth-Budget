using SmoothBudget.Core.Flights;

namespace SmoothBudget.Core.Tests;

/// <summary>A leg's taxi, climb and descent times (DECISIONS.md 471). Tracks and weather are invented.</summary>
public class PhaseTimingTests
{
    [Fact]
    public void Each_airport_has_its_usual_taxi_times_by_time_of_day()
    {
        Assert.True(TaxiTimes.Count > 300);
        // A busy hub's taxi out is longer than a small field's; a band without enough flights falls back to the airport's.
        Assert.True(TaxiTimes.Out("ORD", 17) > TaxiTimes.Out("GJT", 17));
        Assert.True(TaxiTimes.In("ORD", 17) > TaxiTimes.In("GJT", 17));
        Assert.NotNull(TaxiTimes.Out("DEN", 2));
        Assert.Null(TaxiTimes.Out("ZZZ", 12));
    }

    [Fact]
    public void Climb_and_descent_follow_the_altitude()
    {
        Assert.Equal((18, 23), (PhaseTiming.Minutes(35_000, 2000), PhaseTiming.Minutes(35_000, 1500)));
        Assert.Equal(3, PhaseTiming.Minutes(1000, 2000)); // never under 3
        Assert.Equal(45, PhaseTiming.Minutes(40_000, 300)); // nor over 45
        Assert.Equal((2000, 1500), PhaseTiming.Rates(Turbulence.Medium));
    }

    [Fact]
    public void Deicing_is_for_falling_snow_ice_pellets_and_freezing_precipitation_or_fog()
    {
        Assert.Equal("snow", PhaseTiming.DeiceReason("-SN BR"));
        Assert.Equal("snow", PhaseTiming.DeiceReason("+SHSN"));
        Assert.Equal("freezing rain", PhaseTiming.DeiceReason("-FZRA"));
        Assert.Equal("freezing fog", PhaseTiming.DeiceReason("FZFG"));
        Assert.Equal("ice pellets", PhaseTiming.DeiceReason("PL"));
        // Blowing snow off the ground, snow nearby, rain, hail in a storm, or nothing: no deicing.
        Assert.Null(PhaseTiming.DeiceReason("BLSN"));
        Assert.Null(PhaseTiming.DeiceReason("VCSH"));
        Assert.Null(PhaseTiming.DeiceReason("-RA BR"));
        Assert.Null(PhaseTiming.DeiceReason("TSGR"));
        Assert.Null(PhaseTiming.DeiceReason(null));
    }

    [Fact]
    public void A_flown_track_shows_its_climb_and_descent_rates()
    {
        var off = new DateTime(2027, 2, 4, 15, 0, 0, DateTimeKind.Utc);
        var on = off.AddMinutes(60);
        // 5,000 ft at takeoff to 35,000 in 15 minutes; level; down from 35,000 to 6,000 over the last 20 minutes.
        var track = new List<(DateTime, int)> { (off, 5000), (off.AddMinutes(5), 15_000), (off.AddMinutes(10), 27_000), (off.AddMinutes(15), 35_000),
            (off.AddMinutes(30), 35_000), (off.AddMinutes(40), 35_000), (off.AddMinutes(50), 20_000), (off.AddMinutes(58), 8000), (on, 6000) };
        Assert.Equal((2000, 1450), PhaseTiming.RatesFromTrack(track, off, on));
        // Too few points, or no takeoff time: it can't tell.
        Assert.Equal((null, null), PhaseTiming.RatesFromTrack(track.Take(3).ToList(), off, on));
        Assert.Equal((null, 1450), PhaseTiming.RatesFromTrack(track, null, on));
        Assert.Equal(30.0, PhaseTiming.Median([28, 31, 30]));
    }
}
