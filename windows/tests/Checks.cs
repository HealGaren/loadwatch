using System;
using System.Threading;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Drawing;

namespace LoadWatch
{
    static class Checks
    {
        static void Require(bool pass, string description)
        {
            if (!pass) throw new Exception(description);
        }

        static void Grade(double cpu, int previous, double used, bool low, int expected)
        {
            var sample = new Snapshot { cpu30s = cpu, memTotalGB = 100, memUsedGB = used };
            State.Grade(sample, previous, low);
            Require(sample.level == expected, "grade: " + cpu + " / " + previous + " / " + used);
        }

        static void CustomFeed()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var custom = Profile.Parse("render", "{\"name\":\"Render\",\"endpoint\":\"http://127.0.0.1:" + port +
                "/status\",\"fields\":[{\"label\":\"Queue\",\"key\":\"queued\",\"trackChanges\":true}]}");
            var server = new Thread(delegate()
            {
                using (var client = listener.AcceptTcpClient())
                using (var stream = client.GetStream())
                {
                    var reader = new StreamReader(stream, Encoding.ASCII);
                    stream.ReadTimeout = 2000;
                    while (!String.IsNullOrEmpty(reader.ReadLine())) { }
                    var body = Encoding.ASCII.GetBytes("queued=0\ninternal=99\n");
                    var header = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n\r\n");
                    stream.Write(header, 0, header.Length);
                    stream.Write(body, 0, body.Length);
                }
            });
            server.IsBackground = true;
            server.Start();
            try
            {
                var s = new Snapshot { cpuNow = 35, level = 1 };
                custom.Attach(s, new Group[0]);
                Require(s.focus.metrics != null && s.focus.metrics.Count == 1 && s.focus.Tracked["Queue"] == 0 &&
                    s.pcMonitor == null && s.level == 1 && s.cpuNow == 35, "custom local endpoint");
            }
            finally { listener.Stop(); server.Join(2000); }
            var offline = new Snapshot { cpuNow = 35, level = 1 };
            custom.Attach(offline, new Group[0]);
            Require(offline.focus.metrics == null && offline.cpuNow == 35 && offline.level == 1, "offline feed isolation");
        }

        static void ChartHistory()
        {
            var charts = new Charts();
            var start = DateTime.UtcNow;
            for (int i = 0; i < 130; i++)
            {
                var s = new Snapshot { updatedAt = start.AddSeconds(i * 5).ToString("o"), cpuNow = 60,
                    memUsedGB = 6, memTotalGB = 8, unattributedCpu = 5,
                    groups = new System.Collections.Generic.List<Group> {
                        new Group { label = "build", cpu = 35 }, new Group { label = "browser", cpu = 20 } } };
                charts.Add(s);
            }
            Require(charts.Frames.Length == 121 && charts.Window(600) == 600 && charts.Window(180) == 180, "rolling graph windows");
            Require(charts.Leaders.Length == 2 && charts.GroupColor("build") != charts.GroupColor("browser"), "stack legend");
            using (var bitmap = new Bitmap(380, 110))
            using (var g = Graphics.FromImage(bitmap))
            {
                charts.DrawStack(g, new RectangleF(10, 5, 360, 100));
                Require(bitmap.GetPixel(75, 90).ToArgb() == charts.GroupColor("build").ToArgb(), "first stacked band");
                Require(bitmap.GetPixel(75, 62).ToArgb() == charts.GroupColor("browser").ToArgb(), "second stacked band");
                Require(bitmap.GetPixel(75, 30).R > 170, "memory line over stacked CPU");
            }
            charts.Clear();
            Require(charts.Frames.Length == 0 && charts.Leaders.Length == 0, "reset after sampling gap");
        }

        static void Main()
        {
            ChartHistory();
            Grade(54.99, 0, 40, false, 0);
            Grade(55, 0, 40, false, 1);
            Grade(80, 1, 40, false, 2);
            Grade(75, 2, 40, false, 2);
            Grade(74.99, 2, 40, false, 1);
            Grade(50, 1, 40, false, 1);
            Grade(49.99, 1, 40, false, 0);
            Grade(10, 0, 92, false, 1);
            Grade(10, 0, 75, true, 2);
            var catalog = new ProfileCatalog();
            catalog.LoadFolder(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profiles"));
            Require(catalog.Errors.Count == 0 && catalog.Items.Count == 2, "packaged profiles");
            var feed = catalog.Items["pc-monitor"];
            CustomFeed();
            Require(MetricFeed.Parse(feed, "state=stale\ngpu.util=90") == null, "stale feed");
            Require(MetricFeed.Parse(feed, "state=ok\nstt.sessions=NaN") == null, "invalid feed");
            var metrics = MetricFeed.Parse(feed, "state=ok\r\nstt.sessions=0\r\ngpu.util=4.5\r\nother.key=9");
            Require(metrics.Count == 2 && metrics["stt.sessions"] == 0 && metrics["gpu.util"] == 4.5, "feed allowlist");
            Require(ProfileCatalog.InitialId(null, -1, null) == "" &&
                ProfileCatalog.InitialId("", 1, null) == "" && ProfileCatalog.InitialId(null, 0, null) == "" &&
                ProfileCatalog.InitialId(null, 1, null) == "pc-monitor" &&
                ProfileCatalog.InitialId(null, -1, "{\"pcMonitor\":{}}") == "pc-monitor", "migration");
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).FullName;
            try
            {
                File.WriteAllText(Path.Combine(folder, "broken.json"), "{");
                File.WriteAllText(Path.Combine(folder, "render.json"), "{\"name\":\"Render\",\"processes\":[\"Blender.exe\"]}");
                catalog.LoadFolder(folder);
                Require(catalog.Errors.Count == 1 && catalog.Items.Count == 3, "custom profile discovery and isolation");
                var snapshot = new Snapshot();
                catalog.Items["render"].Attach(snapshot, new[] {
                    new Group { label = "blender", processes = 2, cpu = 12, memoryGB = 1.25 },
                    new Group { label = "browser", processes = 6, cpu = 40 }
                });
                Require(snapshot.focus.processes.processes == 2 && snapshot.focus.processes.cpu == 12 &&
                    snapshot.focus.processes.memoryGB == 1.25 && snapshot.focus.metrics == null, "process focus");
            }
            finally { Directory.Delete(folder, true); }

            var activity = new ActivityLog();
            var busyGroup = new Group { label = "renderer", cpu = 26 };
            var simulated = new Snapshot { groups = new System.Collections.Generic.List<Group> { busyGroup } };
            var now = DateTime.UtcNow;
            activity.Record(simulated, now);
            activity.Record(simulated, now.AddSeconds(5));
            Require(simulated.events.Count == 1, "sustained group activity");
            simulated.groups.Clear();
            activity.Record(simulated, now.AddSeconds(10));
            activity.Record(simulated, now.AddSeconds(30));
            Require(simulated.events.Count == 2, "ended activity after exit");
            using (var sampler = new Sampler())
            {
                Require(sampler.Next() == null, "first CPU reading needs a baseline");
                Thread.Sleep(1000);
                var s = sampler.Next();
                Require(s.focus == null && s.pcMonitor == null && s.cpuNow >= 0 && s.cpuNow <= 100 &&
                    s.memTotalGB > 0 && s.groups.Count > 0, "standalone Windows sample");
                Require(Math.Abs(Math.Max(0, s.cpuNow - s.groups.Sum(g => g.cpu)) - s.unattributedCpu) < 0.00001,
                    "honest residual outside the process ranking");
                Require(sampler.ByName.Any(g => g.label.Equals("checks", StringComparison.OrdinalIgnoreCase)
                    && g.memoryGB > 0 && g.processes > 0), "native process table name and working set");
            }
            Console.WriteLine("Passed: load grades, profile discovery and migration, local/offline feeds, activity history and Windows CPU accounting.");
        }
    }
}
