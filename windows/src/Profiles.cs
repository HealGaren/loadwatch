using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace LoadWatch
{
    public class MetricField
    {
        public string key, label, unit;
        public bool onOff, trackChanges;

        internal string Display(Dictionary<string, double> values)
        {
            double n;
            if (values == null || !values.TryGetValue(key, out n)) return "—";
            return onOff ? (n == 0 ? "중지" : "실행") : n.ToString("0.#") + unit;
        }
    }

    public class Profile
    {
        public string name, endpoint, dashboard, readyLine;
        public string[] processes = new string[0], extraKeys = new string[0];
        public bool trackProcessCount;
        public MetricField[] fields = new MetricField[0];
        internal string Id;
        internal HashSet<string> ProcessNames, Keys;

        static bool LocalUrl(string value)
        {
            Uri url;
            return Uri.TryCreate(value, UriKind.Absolute, out url) && url.IsLoopback &&
                (url.Scheme == "http" || url.Scheme == "https") && String.IsNullOrEmpty(url.UserInfo);
        }

        internal static Profile Parse(string id, string json)
        {
            var p = new JavaScriptSerializer().Deserialize<Profile>(json);
            if (p == null || String.IsNullOrWhiteSpace(p.name) || p.fields == null || p.processes == null ||
                p.extraKeys == null || p.fields.Length > 12 || p.processes.Length > 128 ||
                p.fields.Any(f => f == null || String.IsNullOrWhiteSpace(f.key) || String.IsNullOrWhiteSpace(f.label)) ||
                p.processes.Concat(p.extraKeys).Any(String.IsNullOrWhiteSpace))
                throw new InvalidDataException("이름, 프로세스 목록, 지표 정의를 확인하세요.");
            if ((p.endpoint != null && !LocalUrl(p.endpoint)) || (p.dashboard != null && !LocalUrl(p.dashboard)))
                throw new InvalidDataException("수집기와 대시보드는 로컬 HTTP(S) 주소여야 합니다.");
            if ((p.fields.Length > 0) != (p.endpoint != null) || (p.processes.Length == 0 && p.fields.Length == 0))
                throw new InvalidDataException("관심 프로세스 또는 수집기 주소와 지표가 필요합니다.");
            p.Id = id;
            p.ProcessNames = new HashSet<string>(p.processes.Select(n => n.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? n.Trim().Substring(0, n.Trim().Length - 4) : n.Trim()), StringComparer.OrdinalIgnoreCase);
            p.Keys = new HashSet<string>(p.fields.Select(f => f.key).Concat(p.extraKeys), StringComparer.Ordinal);
            return p;
        }

        internal void Attach(Snapshot sample, IEnumerable<Group> processesByName)
        {
            var focus = new Focus { id = Id, name = name };
            if (ProcessNames.Count > 0)
            {
                var matches = processesByName.Where(g => ProcessNames.Contains(g.label)).ToList();
                focus.processes = new Group { label = name, cpu = matches.Sum(g => g.cpu),
                    memoryGB = matches.Sum(g => g.memoryGB), processes = matches.Sum(g => g.processes) };
                if (trackProcessCount) focus.Tracked["프로세스 수"] = focus.processes.processes;
            }
            if (endpoint != null) focus.metrics = MetricFeed.Read(this);
            if (focus.metrics != null)
                foreach (var field in fields.Where(f => f.trackChanges && focus.metrics.ContainsKey(f.key)))
                    focus.Tracked[field.label] = focus.metrics[field.key];
            sample.focus = focus;
            if (Id == "pc-monitor") sample.pcMonitor = focus.metrics; // 0.1 CLI consumers
        }
    }

    sealed class ProfileCatalog
    {
        internal readonly Dictionary<string, Profile> Items = new Dictionary<string, Profile>(StringComparer.OrdinalIgnoreCase);
        internal readonly List<string> Errors = new List<string>();
        internal static readonly string UserFolder = Path.Combine(State.DirectoryPath, "profiles");

        internal void LoadFolder(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (string path in Directory.GetFiles(folder, "*.json").OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        if (new FileInfo(path).Length > 32768) throw new InvalidDataException("프로필 제한은 32 KB입니다.");
                        var id = Path.GetFileNameWithoutExtension(path);
                        Items[id] = Profile.Parse(id, File.ReadAllText(path));
                    }
                    catch (Exception e) { Errors.Add(Path.GetFileName(path) + " · " + e.Message); }
                }
            }
            catch (IOException e) { Errors.Add(e.Message); }
            catch (UnauthorizedAccessException e) { Errors.Add(e.Message); }
        }

        internal static ProfileCatalog Read()
        {
            var catalog = new ProfileCatalog();
            catalog.LoadFolder(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profiles"));
            catalog.LoadFolder(UserFolder);
            return catalog;
        }

        internal static string InitialId(string saved, int legacy, string lastState)
        {
            if (saved != null) return saved;
            if (legacy != -1) return legacy == 1 ? "pc-monitor" : "";
            if (!String.IsNullOrEmpty(lastState))
            {
                try
                {
                    var last = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(lastState);
                    object value;
                    if (last != null && !last.ContainsKey("focus") && last.TryGetValue("pcMonitor", out value) && value != null)
                        return "pc-monitor";
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            return "";
        }
    }
}
