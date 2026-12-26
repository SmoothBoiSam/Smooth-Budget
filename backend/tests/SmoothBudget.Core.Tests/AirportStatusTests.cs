using SmoothBudget.Core.Flights;

namespace SmoothBudget.Core.Tests;

/// <summary>The FAA's airport status read into each airport's pill (DECISIONS.md 474). The feed below is made up.</summary>
public class AirportStatusTests
{
    private static readonly DateTime Now = new(2027, 2, 4, 18, 0, 0, DateTimeKind.Utc);

    private const string Feed = """
        <AIRPORT_STATUS_INFORMATION><Update_Time>Thu Feb 4 18:00:00 2027 GMT</Update_Time>
        <Delay_type><Name>Ground Stops</Name><Ground_Stop_List>
          <Program><ARPT>AAA</ARPT><Reason>WX:Thunderstorms</Reason><End_Time>1:30 pm MST</End_Time></Program>
        </Ground_Stop_List></Delay_type>
        <Delay_type><Name>Ground Delay Programs</Name><Ground_Delay_List>
          <Ground_Delay><ARPT>BBB</ARPT><Reason>WX:Low Ceilings</Reason><Avg>1 hour and 47 minutes</Avg><Max>5 hours and 46 minutes</Max></Ground_Delay>
        </Ground_Delay_List></Delay_type>
        <Delay_type><Name>General Arrival/Departure Delay Info</Name><Arrival_Departure_Delay_List>
          <Delay><ARPT>CCC</ARPT><Reason>VOL:Volume</Reason><Arrival_Departure Type="Departure"><Min>31 minutes</Min><Max>45 minutes</Max><Trend>Increasing</Trend></Arrival_Departure></Delay>
          <Delay><ARPT>DDD</ARPT><Reason>STAFF:Staffing</Reason><Arrival_Departure Type="Arrival"><Min>1 hour and 1 minute</Min><Max>1 hour and 15 minutes</Max><Trend>Increasing</Trend></Arrival_Departure></Delay>
        </Arrival_Departure_Delay_List></Delay_type>
        <Delay_type><Name>Airport Closures</Name><Airport_Closure_List>
          <Airport><ARPT>EEE</ARPT><Reason>!EEE 02/001 EEE AD AP CLSD TO NON SKED TRANSIENT GA ACFT EXC PPR</Reason><Start>Jan 01 at 08:00 UTC.</Start><Reopen>Mar 01 at 08:00 UTC.</Reopen></Airport>
          <Airport><ARPT>FFF</ARPT><Reason>!FFF 02/002 FFF AD AP CLSD SNOW REMOVAL</Reason><Start>Feb 04 at 17:00 UTC.</Start><Reopen>Feb 04 at 20:00 UTC.</Reopen></Airport>
        </Airport_Closure_List></Delay_type>
        </AIRPORT_STATUS_INFORMATION>
        """;

    private static AirportOps For(string airport, bool departing = true) =>
        AirportStatus.For(AirportStatus.Parse(Feed, Now), airport, departing, utc => utc.ToString("HH:mm'Z'", System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void Each_airport_says_on_time_delays_or_a_ground_stop_in_a_few_words()
    {
        Assert.Equal(new AirportOps("stop", "Ground stop until 1:30 PM MST", "Thunderstorms"), For("AAA"));
        Assert.Equal(new AirportOps("delay", "Ground delay · avg 1 h 47 min", "Low ceilings"), For("BBB"));
        Assert.Equal(new AirportOps("delay", "Departure delays 31–45 min", "Heavy traffic"), For("CCC"));
        Assert.Equal(new AirportOps("delay", "Arrival delays 1 h 1 min–1 h 15 min", "Staffing"), For("DDD", departing: false));
        // Only arrival delays listed, and you're leaving from it: still shown, saying which way.
        Assert.Equal("Arrival delays 1 h 1 min–1 h 15 min", For("DDD", departing: true).Text);
        Assert.Equal(new AirportOps("ok", "On time"), For("ZZZ"));
    }

    [Fact]
    public void Only_a_whole_airport_closure_that_has_started_counts()
    {
        // Closed to small private planes only: airlines fly as usual.
        Assert.Equal("ok", For("EEE").Level);
        Assert.Equal(new AirportOps("stop", "Closed until 20:00Z"), For("FFF"));
        // Before it starts, or once it's over: open.
        Assert.Equal("ok", AirportStatus.For(AirportStatus.Parse(Feed, Now.AddHours(-2)), "FFF", true, _ => "").Level);
        Assert.Equal("ok", AirportStatus.For(AirportStatus.Parse(Feed, Now.AddHours(3)), "FFF", true, _ => "").Level);
    }

    [Fact]
    public void Durations_and_reasons_read_plainly_and_a_bad_feed_is_empty()
    {
        Assert.Equal((75, 120, 31, (int?)null), (AirportStatus.Minutes("1 hour and 15 minutes"), AirportStatus.Minutes("2 hours"), AirportStatus.Minutes("31 minutes"), AirportStatus.Minutes("soon")));
        Assert.Equal(("1 h 15 min", "45 min", "2 h"), (AirportStatus.Duration(75), AirportStatus.Duration(45), AirportStatus.Duration(120)));
        Assert.Equal(("Heavy traffic", "Traffic management", "Low ceilings", (string?)null), (AirportStatus.Reason("airport volume"), AirportStatus.Reason("TM Initiatives:MIT"), AirportStatus.Reason("WX:Low Ceilings"), AirportStatus.Reason("other")));
        Assert.Empty(AirportStatus.Parse("{\"not\":\"xml\"}", Now));
    }
}
