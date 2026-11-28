using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LoadWatch
{
    sealed class Sampler : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        sealed class MemoryInfo
        {
            public uint length = (uint)Marshal.SizeOf(typeof(MemoryInfo));
            public uint load;
            public ulong total, available, totalPage, availablePage, totalVirtual, availableVirtual, extended;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx([In, Out] MemoryInfo info);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")]
        static extern SafeWaitHandle CreateMemoryResourceNotification(int type);
        [DllImport("kernel32.dll")]
        static extern bool QueryMemoryResourceNotification(SafeWaitHandle handle, out bool low);

        const double GiB = 1073741824.0;
        readonly SafeWaitHandle memorySignal = CreateMemoryResourceNotification(0);
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly ProcessTable table = new ProcessTable();
        readonly Queue<Interval> history = new Queue<Interval>();
        Dictionary<int, ProcessTime> previous = new Dictionary<int, ProcessTime>();
        long lastIdle, lastTotal, lastWall;
        double lastTime;
        int lastLevel;

        struct ProcessTime { public long Start, Cpu; }
        struct Interval { public double Start, End, Cpu; }

        static string Label(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "msbuild": case "vbcscompiler": case "csc": case "cl": case "link":
                case "rustc": case "cargo": case "go": case "compile": case "ninja":
                case "cmake": case "clang": case "clang++": return "빌드 도구";
                case "vmmem": case "vmmemwsl": case "wslservice": case "wslhost": return "WSL · VM";
                case "com.docker.backend": case "docker desktop": return "Docker";
                case "emulator": case "qemu-system-x86_64": case "qemu-system-aarch64": return "Android 에뮬레이터";
                case "msedge": case "chrome": case "firefox": case "brave": return "브라우저";
                case "node": case "bun": return "Node · Bun";
                case "searchindexer": case "searchprotocolhost": case "searchfilterhost": return "검색 색인";
                default: return name;
            }
        }

        internal List<Group> ByName { get; private set; }

        List<Group> Processes(long capacity)
        {
            var groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
            var current = new Dictionary<int, ProcessTime>();
            foreach (var process in table.Read())
            {
                Group group;
                if (!groups.TryGetValue(process.Name, out group))
                    groups[process.Name] = group = new Group { label = process.Name };
                group.memoryGB += process.Memory / GiB;
                group.processes++;
                ProcessTime old;
                bool same = previous.TryGetValue(process.Pid, out old) && process.Start == old.Start;
                if (capacity > 0 && process.Start > 0 && (same || process.Start >= lastWall))
                    group.cpu += 100.0 * Math.Max(0, process.Cpu - (same ? old.Cpu : 0)) / capacity;
                current[process.Pid] = new ProcessTime { Start = process.Start, Cpu = process.Cpu };
            }
            previous = current;
            ByName = groups.Values.ToList();
            return ByName.GroupBy(g => Label(g.label), StringComparer.OrdinalIgnoreCase)
                .Select(set => new Group { label = set.Key, cpu = set.Sum(g => g.cpu),
                    memoryGB = set.Sum(g => g.memoryGB), processes = set.Sum(g => g.processes) })
                .OrderByDescending(g => g.cpu).ThenByDescending(g => g.memoryGB).ToList();
        }

        internal Snapshot Next()
        {
            long idle, kernel, user;
            var memory = new MemoryInfo();
            if (!GetSystemTimes(out idle, out kernel, out user) || !GlobalMemoryStatusEx(memory))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            long total = kernel + user;
            double now = clock.Elapsed.TotalSeconds;
            double elapsed = now - lastTime;
            bool baseline = lastTotal == 0 || elapsed > 30 || total <= lastTotal;
            long wall = DateTime.UtcNow.ToFileTimeUtc();
            var groups = Processes(baseline ? 0 : total - lastTotal);
            lastWall = wall;
            double cpu = baseline ? 0 : Math.Max(0, Math.Min(100, 100.0 * (1 - (idle - lastIdle) / (double)(total - lastTotal))));
            double start = lastTime;
            lastIdle = idle;
            lastTotal = total;
            lastTime = now;
            if (baseline)
            {
                history.Clear();
                return null;
            }
            history.Enqueue(new Interval { Start = start, End = now, Cpu = cpu });
            double cutoff = now - 60;
            while (history.Peek().End <= cutoff) history.Dequeue();
            double average = AverageSince(now, now - 30);
            double difference = now - history.Peek().Start >= 30 ? cpu - AverageSince(now, cutoff) : 0;
            bool low = false;
            if (!memorySignal.IsInvalid && !QueryMemoryResourceNotification(memorySignal, out low))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var sample = new Snapshot {
                updatedAt = DateTime.UtcNow.ToString("o"), cores = Environment.ProcessorCount,
                cpuNow = cpu, cpu30s = average, groups = groups, processSource = table.Source,
                trend = difference > 10 ? "상승" : difference < -10 ? "하락" : "",
                unattributedCpu = Math.Max(0, cpu - groups.Sum(g => g.cpu)),
                memTotalGB = memory.total / GiB, memUsedGB = (memory.total - memory.available) / GiB
            };
            State.Grade(sample, lastLevel, low);
            lastLevel = sample.level;
            return sample;
        }

        double AverageSince(double now, double cutoff)
        {
            return history.Sum(i => i.Cpu * Math.Max(0, i.End - Math.Max(i.Start, cutoff))) /
                (now - Math.Max(history.Peek().Start, cutoff));
        }

        public void Dispose() { memorySignal.Dispose(); table.Dispose(); }
    }
}
