using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace SmoothBudget.Tests.Shared;

/// <summary>
/// A small made-up transit agency for tests (L10): one airport line (Alpha, Bravo, Airport Station) with weekday trains
/// every 15 minutes and weekend ones every 30, a bus that must be left out, and Christmas run on the weekend service.
/// Nothing here is real.
/// </summary>
public static class MadeUpTransit
{
    public static byte[] Zip()
    {
        var files = new Dictionary<string, string>
        {
            ["agency.txt"] = "agency_id,agency_name,agency_url,agency_timezone\nMT,\"Made-up Transit, Inc\",https://example.test,America/Denver\n",
            ["routes.txt"] = "route_id,route_short_name,route_long_name,route_type\nA,A,Airport Line,2\nB9,9,Bus 9,3\n",
            ["stops.txt"] = "﻿stop_id,stop_name,stop_lat,stop_lon,location_type,parent_station\n"
                            + "100,Alpha Station,39.75,-104.99,1,\n101,Alpha Station Track 1,39.75,-104.99,0,100\n102,Alpha Station Track 2,39.75,-104.99,0,100\n"
                            + "200,Bravo Station,39.77,-104.80,1,\n201,Bravo Station Track 1,39.77,-104.80,0,200\n202,Bravo Station Track 2,39.77,-104.80,0,200\n"
                            + "300,Airport Station,39.85,-104.67,1,\n301,Airport Station Track 1,39.85,-104.67,0,300\n"
                            + "400,Bus Stop by Bravo,39.77,-104.81,0,\n",
            ["calendar.txt"] = "service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date\n"
                               + "WK,1,1,1,1,1,0,0,20261201,20271231\nWE,0,0,0,0,0,1,1,20261201,20271231\nBUS,1,1,1,1,1,1,1,20261201,20271231\n",
            ["calendar_dates.txt"] = "service_id,date,exception_type\nWK,20261225,2\nWE,20261225,1\n",
        };
        var trips = new StringBuilder("route_id,service_id,trip_id,trip_headsign\n");
        var times = new StringBuilder("trip_id,arrival_time,departure_time,stop_id,stop_sequence\n");
        void Trip(string id, string service, string headsign, int start, params (string Stop, int After)[] calls)
        {
            trips.Append(CultureInfo.InvariantCulture, $"A,{service},{id},{headsign}\n");
            for (var i = 0; i < calls.Length; i++)
                times.Append(CultureInfo.InvariantCulture, $"{id},{T(start + calls[i].After)},{T(start + calls[i].After)},{calls[i].Stop},{i + 1}\n");
        }
        // To the airport: Alpha at the start, Bravo 10 minutes later, the airport 30 minutes after Alpha.
        for (var m = 4 * 60 + 13; m <= 24 * 60 + 28; m += 15) Trip($"WK-OUT-{m}", "WK", "Airport", m, ("101", 0), ("201", 10), ("301", 30));
        for (var m = 5 * 60; m <= 23 * 60; m += 30) Trip($"WE-OUT-{m}", "WE", "Airport", m, ("101", 0), ("201", 10), ("301", 30));
        // From the airport: Bravo 20 minutes later, Alpha 30.
        for (var m = 4 * 60; m <= 24 * 60 + 30; m += 15) Trip($"WK-IN-{m}", "WK", "Alpha", m, ("301", 0), ("202", 20), ("102", 30));
        for (var m = 5 * 60; m <= 23 * 60; m += 30) Trip($"WE-IN-{m}", "WE", "Alpha", m, ("301", 0), ("202", 20), ("102", 30));
        trips.Append("B9,BUS,BUS-1,Somewhere\n");
        times.Append("BUS-1,06:00:00,06:00:00,400,1\nBUS-1,06:05:00,06:05:00,201,2\n");
        files["trips.txt"] = trips.ToString();
        files["stop_times.txt"] = times.ToString();

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(text);
            }
        return ms.ToArray();
    }

    /// <summary>"05:58:00", or "24:28:00" for after midnight, from minutes.</summary>
    public static string T(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}:00";

    /// <summary>The trip id of the weekday train that leaves Alpha at this time ("05:58").</summary>
    public static string Out(string alpha) => $"WK-OUT-{int.Parse(alpha[..2], CultureInfo.InvariantCulture) * 60 + int.Parse(alpha[3..], CultureInfo.InvariantCulture)}";

    // ---------------------------------------------------------------- a GTFS Realtime TripUpdates feed

    public sealed record Update(string TripId, string? StartDate = null, bool Cancelled = false, int? Delay = null, params Stop[] Stops);
    public sealed record Stop(int? Seq = null, string? StopId = null, int? ArrivalDelay = null, int? DepartureDelay = null, long? DepartureTime = null, bool Skipped = false);

    /// <summary>Encodes updates the way the protocol buffers wire format does, for the reader to read back.</summary>
    public static byte[] Feed(params Update[] updates)
    {
        var msg = new List<byte>();
        Bytes(msg, 1, Message(h => { Str(h, 1, "2.0"); Int(h, 3, 1_800_000_000); })); // header
        foreach (var u in updates)
            Bytes(msg, 2, Message(e =>
            {
                Str(e, 1, "e-" + u.TripId);
                Bytes(e, 3, Message(tu =>
                {
                    Bytes(tu, 1, Message(td =>
                    {
                        Str(td, 1, u.TripId);
                        if (u.StartDate is { } sd) Str(td, 3, sd);
                        if (u.Cancelled) Int(td, 4, 3);
                    }));
                    foreach (var s in u.Stops)
                        Bytes(tu, 2, Message(st =>
                        {
                            if (s.Seq is { } q) Int(st, 1, q);
                            if (s.ArrivalDelay is { } ad) Bytes(st, 2, Message(ev => Int(ev, 1, ad)));
                            if (s.DepartureDelay is not null || s.DepartureTime is not null)
                                Bytes(st, 3, Message(ev =>
                                {
                                    if (s.DepartureDelay is { } dd) Int(ev, 1, dd);
                                    if (s.DepartureTime is { } dt) Int(ev, 2, dt);
                                    Int(ev, 3, 30); // uncertainty, skipped by the reader
                                }));
                            if (s.StopId is { } id) Str(st, 4, id);
                            if (s.Skipped) Int(st, 5, 1);
                        }));
                    if (u.Delay is { } d) Int(tu, 5, d);
                }));
            }));
        return msg.ToArray();
    }

    private static List<byte> Message(Action<List<byte>> build)
    {
        var b = new List<byte>();
        build(b);
        return b;
    }

    private static void Varint(List<byte> b, ulong v)
    {
        while (v >= 0x80) { b.Add((byte)(v | 0x80)); v >>= 7; }
        b.Add((byte)v);
    }

    private static void Int(List<byte> b, int field, long v) { Varint(b, (ulong)(field << 3)); Varint(b, unchecked((ulong)v)); }
    private static void Bytes(List<byte> b, int field, List<byte> v) { Varint(b, (ulong)((field << 3) | 2)); Varint(b, (ulong)v.Count); b.AddRange(v); }
    private static void Str(List<byte> b, int field, string s) => Bytes(b, field, Encoding.UTF8.GetBytes(s).ToList());
}
