using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LoadWatch
{
    public class Group
    {
        public string label;
        public double cpu, memoryGB;
        public int processes;

        internal string MemoryText()
        {
            return memoryGB < 1 ? String.Format("{0:F0} MB", memoryGB * 1024) : String.Format("{0:F1} GB", memoryGB);
        }
    }

    public class Focus
    {
        public string id, name;
        public Group processes;
        public Dictionary<string, double> metrics;
        internal Dictionary<string, double> Tracked = new Dictionary<string, double>();
    }

    public class LoadEvent
    {
        public string at, text;
    }

    public class Snapshot
    {
        public string updatedAt, levelName, advice, reason, memoryPressure, trend;
        public int level, cores;
        public double cpuNow, cpu30s, memTotalGB, memUsedGB;
        public List<Group> groups;
        public Focus focus;
        public List<LoadEvent> events;
        public double unattributedCpu;
        public string processSource;
        public Dictionary<string, double> pcMonitor;
    }

    static class State
    {
        internal static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LoadWatch");
        internal static readonly string FilePath = Path.Combine(DirectoryPath, "state.json");
        internal static readonly string InstanceName = @"Local\LoadWatch.Tray." +
            System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        internal static readonly string[] Names = { "여유", "빠듯", "과부하" };
        internal static readonly string[] Advice = { "새 작업 가능", "새 작업 보류", "새 작업 자제" };

        internal static void Save(Snapshot sample)
        {
            Directory.CreateDirectory(DirectoryPath);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(sample), new UTF8Encoding(false));
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
            else File.Move(temp, FilePath);
        }

        internal static string Read()
        {
            using (var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }

        internal static bool Running()
        {
            Mutex instance;
            if (!Mutex.TryOpenExisting(InstanceName, out instance)) return false;
            instance.Dispose();
            return true;
        }

        internal static void Grade(Snapshot s, int previous, bool lowMemory)
        {
            var reasons = new List<string>();
            int level = 0;
            if (s.cpu30s >= (previous == 2 ? 75 : 80)) level = 2;
            else if (s.cpu30s >= (previous >= 1 ? 50 : 55)) level = 1;
            if (level > 0) reasons.Add(String.Format("CPU 30초 평균 {0:F0}%", s.cpu30s));
            if (lowMemory)
            {
                level = 2;
                reasons.Add("Windows 메모리 부족 신호");
            }
            else if (s.memUsedGB / s.memTotalGB >= 0.92)
            {
                level = Math.Max(level, 1);
                reasons.Add("메모리 92% 이상 사용");
            }
            if (level == 0) reasons.Add(String.Format("메모리 여유 {0:F1} GB", s.memTotalGB - s.memUsedGB));
            s.level = level;
            s.levelName = Names[level];
            s.advice = Advice[level];
            s.memoryPressure = lowMemory ? "위험" : s.memUsedGB / s.memTotalGB >= 0.92 ? "경고" : "정상";
            s.reason = String.Join(" · ", reasons);
        }
    }
}
