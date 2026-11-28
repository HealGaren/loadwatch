using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace LoadWatch
{
    static class Cli
    {
        static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length == 1 && args[0] == "debug")
            {
                try
                {
                    using (var sampler = new Sampler())
                    {
                        sampler.Next();
                        System.Threading.Thread.Sleep(5000);
                        var s = sampler.Next();
                        if (s == null) return 3;
                        Console.WriteLine("전체 CPU {0:F1}% · 프로세스 합계 {1:F1}% · 미귀속 {2:F1}%p ({3})",
                            s.cpuNow, s.groups.Sum(g => g.cpu), s.unattributedCpu, s.processSource);
                        foreach (var g in sampler.ByName.OrderByDescending(g => g.cpu).Take(20))
                            Console.WriteLine("  {0,-24} {1,6:F1}%  {2,6:F2} GB  ×{3}", g.label, g.cpu, g.memoryGB, g.processes);
                        return 0;
                    }
                }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 3; }
            }
            if (args.Length != 1 || (args[0] != "status" && args[0] != "json"))
            {
                Console.Error.WriteLine("loadwatch status | json | debug");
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
                        group.processes == 0 ? "—" : group.MemoryText());
                if (s.focus != null) Console.WriteLine("관심 작업 · " + s.focus.name);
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
