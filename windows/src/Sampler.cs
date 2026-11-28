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
        readonly Queue<Interval> history = new Queue<Interval>();
        Dictionary<int, ProcessTime> previous = new Dictionary<int, ProcessTime>();
        long lastIdle, lastTotal;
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
                case "claude": case "codex": case "codex-cli": return "Claude · Codex";
                case "node": case "bun": return "Node · Bun";
                case "searchindexer": case "searchprotocolhost": case "searchfilterhost": return "검색 색인";
                default: return name;
            }
        }

        List<Group> Processes(double seconds)
        {
            var groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
            var current = new Dictionary<int, ProcessTime>();
            foreach (var process in Process.GetProcesses())
            using (process)
            {
                if (process.Id == 0) continue;
                try
                {
                    string label = Label(process.ProcessName);
                    long workingSet = process.WorkingSet64;
                    Group group;
                    if (!groups.TryGetValue(label, out group)) groups[label] = group = new Group { label = label };
                    group.memoryGB += workingSet / GiB;
                    group.processes++;
                    var stamp = new ProcessTime { Start = process.StartTime.ToFileTimeUtc(), Cpu = process.TotalProcessorTime.Ticks };
                    ProcessTime old;
                    if (seconds > 0 && previous.TryGetValue(process.Id, out old) && stamp.Start == old.Start)
                        group.cpu += Math.Max(0, stamp.Cpu - old.Cpu) / (double)TimeSpan.TicksPerSecond
                            / seconds / Environment.ProcessorCount * 100;
                    current[process.Id] = stamp;
                }
                catch (Win32Exception) { } // Protected processes still contribute to system-wide CPU.
                catch (InvalidOperationException) { } // Process exited during the sample.
            }
            previous = current;
            return groups.Values.OrderByDescending(g => g.cpu).ThenByDescending(g => g.memoryGB).ToList();
        }

        internal Snapshot Next(bool useFeed)
        {
            long idle, kernel, user;
            var memory = new MemoryInfo();
            if (!GetSystemTimes(out idle, out kernel, out user) || !GlobalMemoryStatusEx(memory))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            long total = kernel + user;
            double now = clock.Elapsed.TotalSeconds;
            double elapsed = now - lastTime;
            bool baseline = lastTotal == 0 || elapsed > 30 || total <= lastTotal;
            var groups = Processes(baseline ? 0 : elapsed);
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
            double cutoff = now - 30;
            while (history.Peek().End <= cutoff) history.Dequeue();
            double average = history.Sum(i => i.Cpu * (i.End - Math.Max(i.Start, cutoff))) /
                (now - Math.Max(history.Peek().Start, cutoff));
            double remainder = cpu - groups.Sum(g => g.cpu);
            if (remainder >= 1)
            {
                groups.Add(new Group { label = "시스템·미집계", cpu = remainder });
                groups = groups.OrderByDescending(g => g.cpu).ToList();
            }
            bool low = false;
            if (!memorySignal.IsInvalid && !QueryMemoryResourceNotification(memorySignal, out low))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var sample = new Snapshot {
                updatedAt = DateTime.UtcNow.ToString("o"), cores = Environment.ProcessorCount,
                cpuNow = cpu, cpu30s = average, groups = groups,
                memTotalGB = memory.total / GiB, memUsedGB = (memory.total - memory.available) / GiB
            };
            State.Grade(sample, lastLevel, low);
            lastLevel = sample.level;
            sample.pcMonitor = useFeed ? PcMonitor.Read() : null;
            return sample;
        }

        public void Dispose() { memorySignal.Dispose(); }
    }
}
