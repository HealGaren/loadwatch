using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;

namespace LoadWatch
{
    static class MetricFeed
    {
        internal static Dictionary<string, double> Read(Profile profile)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(profile.endpoint);
                req.Proxy = null;
                req.AllowAutoRedirect = false;
                req.Timeout = req.ReadWriteTimeout = 600;
                using (var deadline = new System.Threading.Timer(delegate { req.Abort(); }, null, 1000, -1))
                using (var response = req.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    // A different service can own this port. Bound both payload and schema.
                    char[] buffer = new char[8193];
                    int count = reader.ReadBlock(buffer, 0, buffer.Length);
                    return count < buffer.Length ? Parse(profile, new string(buffer, 0, count)) : null;
                }
            }
            catch (WebException) { return null; }
            catch (IOException) { return null; }
            catch (ObjectDisposedException) { return null; } // Timeout can close the response during a read.
        }

        internal static Dictionary<string, double> Parse(Profile profile, string text)
        {
            var result = new Dictionary<string, double>();
            bool fresh = String.IsNullOrEmpty(profile.readyLine);
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line == profile.readyLine) fresh = true;
                int split = line.IndexOf('=');
                if (split <= 0) continue;
                string key = line.Substring(0, split);
                double number;
                if (profile.Keys.Contains(key) && double.TryParse(line.Substring(split + 1), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out number) && !double.IsNaN(number) && !double.IsInfinity(number))
                    result[key] = number;
            }
            return fresh && result.Count > 0 ? result : null;
        }
    }
}
