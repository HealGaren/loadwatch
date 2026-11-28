using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;

namespace LoadWatch
{
    // Optional feed from the existing WSL monitor. Only numeric measurements enter state.json.
    static class PcMonitor
    {
        internal const string Dashboard = "http://127.0.0.1:3010/";
        static readonly HashSet<string> Metrics = new HashSet<string> {
            "gpu.util", "gpu.vram_pct", "gpu.temp", "stt.sessions", "stt.max_sessions", "stt.lag_p95_ms",
            "svc.stt.up", "svc.stt.cpu", "svc.stt.mem_mb", "svc.bot.up", "svc.bot.main_cpu", "svc.bot.tts.cpu"
        };

        internal static Dictionary<string, double> Read()
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(Dashboard + "api/overlay");
                req.Proxy = null;
                req.AllowAutoRedirect = false;
                req.Timeout = req.ReadWriteTimeout = 600;
                using (var response = req.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    // A different service can own this port. Bound both payload and schema.
                    char[] buffer = new char[8193];
                    int count = reader.ReadBlock(buffer, 0, buffer.Length);
                    return count < buffer.Length ? Parse(new string(buffer, 0, count)) : null;
                }
            }
            catch (WebException) { return null; }
            catch (IOException) { return null; }
        }

        internal static Dictionary<string, double> Parse(string text)
        {
            var result = new Dictionary<string, double>();
            bool fresh = false;
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line == "state=ok") fresh = true;
                int split = line.IndexOf('=');
                if (split <= 0) continue;
                string key = line.Substring(0, split);
                double number;
                if (Metrics.Contains(key) && double.TryParse(line.Substring(split + 1), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out number) && !double.IsNaN(number) && !double.IsInfinity(number))
                    result[key] = number;
            }
            return fresh && result.Count > 0 ? result : null;
        }
    }
}
