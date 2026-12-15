namespace SmoothBudget.Core.Commute;

/// <summary>One stop in a live trip update. Delays in seconds; times as Unix seconds.</summary>
public sealed record LiveStop(int? Seq, string? Stop, int? ArrivalDelay, long? ArrivalTime, int? DepartureDelay, long? DepartureTime, bool Skipped);

/// <summary>A trip in the agency's live feed.</summary>
/// <param name="StartDate">The service day, "20261215", when the feed says.</param>
public sealed record LiveTrip(string TripId, string? StartDate, bool Cancelled, int? Delay, IReadOnlyList<LiveStop> Stops);

/// <summary>
/// Reads a GTFS Realtime TripUpdates feed (protocol buffers; plan D10, DECISIONS.md 416). Only the fields the planner uses
/// are read, by their field numbers in the GTFS Realtime spec; anything else is skipped.
/// </summary>
public static class LiveFeedReader
{
    public static List<LiveTrip> Read(ReadOnlySpan<byte> feed)
    {
        var trips = new List<LiveTrip>();
        var r = new Wire(feed.ToArray());
        while (r.Next(out var field, out var type))
            if (field == 2 && type == 2) // FeedMessage.entity
            {
                var e = r.Sub();
                while (e.Next(out var f, out var t))
                    if (f == 3 && t == 2 && TripUpdate(e.Sub()) is { } trip) trips.Add(trip); // FeedEntity.trip_update
                    else e.Skip(t);
            }
            else r.Skip(type);
        return trips;
    }

    private static LiveTrip? TripUpdate(Wire r)
    {
        string? id = null, start = null;
        var cancelled = false;
        int? delay = null;
        var stops = new List<LiveStop>();
        while (r.Next(out var f, out var t))
            switch (f, t)
            {
                case (1, 2): // trip (TripDescriptor)
                    var d = r.Sub();
                    while (d.Next(out var df, out var dt))
                        switch (df, dt)
                        {
                            case (1, 2): id = d.String(); break;
                            case (3, 2): start = d.String(); break;
                            case (4, 0): cancelled = d.Varint() == 3; break; // ScheduleRelationship.CANCELED
                            default: d.Skip(dt); break;
                        }
                    break;
                case (2, 2): stops.Add(Stop(r.Sub())); break; // stop_time_update
                case (5, 0): delay = (int)(long)r.Varint(); break;
                default: r.Skip(t); break;
            }
        return id is null ? null : new LiveTrip(id, start, cancelled, delay, stops);
    }

    private static LiveStop Stop(Wire r)
    {
        int? seq = null;
        string? stop = null;
        (int? Delay, long? Time) arr = default, dep = default;
        var skipped = false;
        while (r.Next(out var f, out var t))
            switch (f, t)
            {
                case (1, 0): seq = (int)r.Varint(); break;
                case (4, 2): stop = r.String(); break;
                case (2, 2): arr = Event(r.Sub()); break;
                case (3, 2): dep = Event(r.Sub()); break;
                case (5, 0): skipped = r.Varint() == 1; break; // SKIPPED
                default: r.Skip(t); break;
            }
        return new LiveStop(seq, stop, arr.Delay, arr.Time, dep.Delay, dep.Time, skipped);
    }

    private static (int? Delay, long? Time) Event(Wire r)
    {
        (int? Delay, long? Time) e = default;
        while (r.Next(out var f, out var t))
            switch (f, t)
            {
                case (1, 0): e.Delay = (int)(long)r.Varint(); break;
                case (2, 0): e.Time = (long)r.Varint(); break;
                default: r.Skip(t); break;
            }
        return e;
    }

    /// <summary>The protocol buffers wire format: varints, fixed 32 and 64 bits, and length-delimited fields.</summary>
    private sealed class Wire(byte[] data, int start = 0, int end = -1)
    {
        private int _at = start;
        private readonly int _end = end < 0 ? data.Length : end;

        public bool Next(out int field, out int type)
        {
            if (_at >= _end) { field = type = 0; return false; }
            var key = Varint();
            (field, type) = ((int)(key >> 3), (int)(key & 7));
            return true;
        }

        public ulong Varint()
        {
            ulong v = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                if (_at >= _end) throw new InvalidDataException("The live feed ended in the middle of a number.");
                var b = data[_at++];
                v |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80) return v;
            }
            throw new InvalidDataException("The live feed has a number that's too long.");
        }

        public Wire Sub()
        {
            var length = (int)Varint();
            if (length < 0 || _at + length > _end) throw new InvalidDataException("The live feed is cut short.");
            var sub = new Wire(data, _at, _at + length);
            _at += length;
            return sub;
        }

        public string String()
        {
            var length = (int)Varint();
            if (length < 0 || _at + length > _end) throw new InvalidDataException("The live feed is cut short.");
            var s = System.Text.Encoding.UTF8.GetString(data, _at, length);
            _at += length;
            return s;
        }

        public void Skip(int type)
        {
            switch (type)
            {
                case 0: Varint(); break;
                case 1: _at += 8; break;
                case 2: Sub(); break;
                case 5: _at += 4; break;
                default: throw new InvalidDataException("The live feed has a field it can't read.");
            }
            if (_at > _end) throw new InvalidDataException("The live feed is cut short.");
        }
    }
}
