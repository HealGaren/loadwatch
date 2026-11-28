using System;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace LoadWatch
{
    static class Cli
    {
        static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length != 1 || (args[0] != "status" && args[0] != "json"))
            {
                Console.Error.WriteLine("loadwatch status | json");
                return 64;
            }
            try
            {
                string json = State.Read();
                if (args[0] == "json")
                {
                    Console.WriteLine(json);
                    return 0;
                }
                var s = new JavaScriptSerializer().Deserialize<Snapshot>(json);
                var age = DateTimeOffset.UtcNow - DateTimeOffset.Parse(s.updatedAt, CultureInfo.InvariantCulture);
                if (!State.Running() || age.TotalSeconds > 30 || age.TotalSeconds < -5 || s.level < 0 || s.level > 2)
                    throw new InvalidOperationException();
                Console.WriteLine("{0} · {1} — {2}", s.levelName, s.advice, s.reason);
                Console.WriteLine("CPU {0:F0}% (30초 {1:F0}%) · 메모리 {2:F1}/{3:F1} GB",
                    s.cpuNow, s.cpu30s, s.memUsedGB, s.memTotalGB);
                foreach (var group in s.groups.GetRange(0, Math.Min(6, s.groups.Count)))
                    Console.WriteLine("  {0}   {1:F1}%   {2}", group.label, group.cpu,
                        group.processes == 0 ? "—" : String.Format("{0:F1} GB", group.memoryGB));
                return s.level;
            }
            catch (Exception)
            {
                Console.Error.WriteLine("LoadWatch가 꺼져 있거나 최근 측정값을 읽을 수 없습니다.");
                return 3;
            }
        }
    }
}
