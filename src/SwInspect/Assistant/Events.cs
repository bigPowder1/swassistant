using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SwInspect.Assistant
{
    // What happened, in order: tool calls from the AI, chat messages, proposals and their outcome, sheet
    // edits. The UI long-polls it, so changes made from Claude Desktop show up in the browser as they happen.
    public sealed class EventLog
    {
        public sealed class Event
        {
            public long Seq;
            public DateTime Time;
            public string Kind;
            public object Data;
        }

        readonly List<Event> events = new List<Event>();
        readonly object gate = new object();
        long seq;

        public long Add(string kind, object data)
        {
            lock (gate)
            {
                events.Add(new Event { Seq = ++seq, Time = DateTime.Now, Kind = kind, Data = data });
                if (events.Count > 2000) events.RemoveRange(0, 500);
                Monitor.PulseAll(gate);
                return seq;
            }
        }

        // Events after `since`, waiting up to `wait` for the first one.
        public List<Event> Since(long since, TimeSpan wait)
        {
            var until = DateTime.UtcNow + wait;
            lock (gate)
            {
                while (seq <= since)
                {
                    var left = until - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || !Monitor.Wait(gate, left))
                        break;
                }
                return events.Where(e => e.Seq > since).ToList();
            }
        }

        public long Last { get { lock (gate) return seq; } }
    }
}
