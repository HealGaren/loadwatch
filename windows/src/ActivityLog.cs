using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Web.Script.Serialization;

namespace LoadWatch
{
    sealed class ActivityLog
    {
        sealed class Activity
        {
            internal bool Confirmed;
            internal double Peak;
            internal DateTime Start;
            internal DateTime? Quiet;
        }

        readonly Dictionary<string, Activity> tracked = new Dictionary<string, Activity>(StringComparer.OrdinalIgnoreCase);
        readonly List<LoadEvent> events = new List<LoadEvent>();
        int previousLevel = -1;
        Focus lastFocus;

        internal void ResetBaseline() { tracked.Clear(); previousLevel = -1; lastFocus = null; }

        internal void Restore()
        {
            try
            {
                var previous = new JavaScriptSerializer().Deserialize<Snapshot>(State.Read());
                if (previous != null && previous.events != null)
                    events.AddRange(previous.events.Where(e => e != null && !String.IsNullOrEmpty(e.text) &&
                        ValidDate(e.at)).Take(40));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }

        static bool ValidDate(string at)
        {
            DateTime parsed;
            return DateTime.TryParseExact(at, "o", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out parsed);
        }

        void Add(DateTime now, string message)
        {
            events.Insert(0, new LoadEvent { at = now.ToUniversalTime().ToString("o"), text = message });
            if (events.Count > 40) events.RemoveAt(40);
        }

        internal void Record(Snapshot sample, DateTime now)
        {
            if (previousLevel >= 0 && previousLevel != sample.level)
                Add(now, State.Names[previousLevel] + " → " + State.Names[sample.level]);
            previousLevel = sample.level;
            if (sample.focus != null && lastFocus != null && lastFocus.id == sample.focus.id)
            {
                foreach (var pair in sample.focus.Tracked)
                {
                    double old;
                    if (lastFocus.Tracked.TryGetValue(pair.Key, out old) && old != pair.Value)
                        Add(now, String.Format("{0} · {1} {2:0.#} → {3:0.#}", sample.focus.name, pair.Key, old, pair.Value));
                }
            }
            lastFocus = sample.focus;
            var busy = sample.groups.ToDictionary(g => g.label, g => g.cpu, StringComparer.OrdinalIgnoreCase);
            foreach (var name in busy.Keys.Concat(tracked.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
            {
                double cpu;
                busy.TryGetValue(name, out cpu);
                Activity activity;
                if (!tracked.TryGetValue(name, out activity))
                {
                    if (cpu >= 15) tracked[name] = new Activity { Start = now, Peak = cpu };
                    continue;
                }
                activity.Peak = Math.Max(activity.Peak, cpu);
                if (!activity.Confirmed)
                {
                    if (cpu < 15) { tracked.Remove(name); continue; }
                    activity.Confirmed = true;
                    Add(now, String.Format("{0} · 높은 부하 감지 ({1:F0}%)", name, cpu));
                }
                if (cpu >= 5) { activity.Quiet = null; continue; }
                if (activity.Quiet == null) activity.Quiet = now;
                if ((now - activity.Quiet.Value).TotalSeconds < 20) continue;
                Add(now, String.Format("{0} · 부하 완화 ({1:F0}초, 최고 {2:F0}%)", name,
                    (activity.Quiet.Value - activity.Start).TotalSeconds, activity.Peak));
                tracked.Remove(name);
            }
            sample.events = new List<LoadEvent>(events);
        }
    }
}
