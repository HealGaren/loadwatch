using System;
using System.Threading;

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

        static void Main()
        {
            Grade(54.99, 0, 40, false, 0);
            Grade(55, 0, 40, false, 1);
            Grade(80, 1, 40, false, 2);
            Grade(75, 2, 40, false, 2);
            Grade(74.99, 2, 40, false, 1);
            Grade(50, 1, 40, false, 1);
            Grade(49.99, 1, 40, false, 0);
            Grade(10, 0, 92, false, 1);
            Grade(10, 0, 75, true, 2);
            Require(PcMonitor.Parse("state=stale\ngpu.util=90") == null, "stale feed");
            Require(PcMonitor.Parse("state=ok\nstt.sessions=NaN") == null, "invalid feed");
            var metrics = PcMonitor.Parse("state=ok\r\nstt.sessions=0\r\ngpu.util=4.5\r\nother.key=9");
            Require(metrics.Count == 2 && metrics["stt.sessions"] == 0 && metrics["gpu.util"] == 4.5, "feed allowlist");

            using (var sampler = new Sampler())
            {
                Require(sampler.Next(false) == null, "first CPU reading needs a baseline");
                Thread.Sleep(1000);
                var s = sampler.Next(false);
                Require(s.pcMonitor == null && s.cpuNow >= 0 && s.cpuNow <= 100 &&
                    s.memTotalGB > 0 && s.groups.Count > 0, "standalone Windows sample");
            }
            Console.WriteLine("Passed: grade thresholds, recovery, memory pressure, pc-monitor, standalone sampler.");
        }
    }
}
