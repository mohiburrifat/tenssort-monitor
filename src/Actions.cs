using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TenssortMonitor
{
    static class ProcessActions
    {
        static readonly HashSet<string> critical = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Registry", "Secure System", "Memory Compression", "smss.exe", "csrss.exe", "wininit.exe",
            "services.exe", "lsass.exe", "LsaIso.exe", "winlogon.exe", "svchost.exe", "dwm.exe", "fontdrvhost.exe",
            "MsMpEng.exe", "audiodg.exe", "explorer.exe"
        };

        public static bool IsCritical(string name) { return critical.Contains(name); }

        public static string Kill(int pid)
        {
            IntPtr h = Native.OpenProcess(0x0001 /* PROCESS_TERMINATE */, false, pid);
            if (h == IntPtr.Zero) return ErrorText(Marshal.GetLastWin32Error());
            try
            {
                if (!Native.TerminateProcess(h, 1)) return ErrorText(Marshal.GetLastWin32Error());
                return null;
            }
            finally { Native.CloseHandle(h); }
        }

        static string ErrorText(int code)
        {
            if (code == 5) return "Access denied.";
            if (code == 87) return "The process has already exited.";
            return new Win32Exception(code).Message;
        }

        public static string CloseGracefully(int pid)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    if (p.MainWindowHandle == IntPtr.Zero) return "This process has no window to close. Use \"Kill\" to force it to stop.";
                    p.CloseMainWindow();
                    return null;
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Root first, then descendants (breadth-first). Kill in reverse order.
        public static List<int> Tree(Dictionary<int, ProcInfo> procs, int root)
        {
            var res = new List<int>();
            res.Add(root);
            for (int i = 0; i < res.Count; i++)
            {
                ProcInfo parent;
                if (!procs.TryGetValue(res[i], out parent)) continue;
                foreach (var p in procs.Values)
                {
                    if (p.ParentPid == parent.Pid && p.Pid != parent.Pid && p.CreateTime >= parent.CreateTime && !res.Contains(p.Pid))
                        res.Add(p.Pid);
                }
            }
            return res;
        }

        public static string SetPriority(int pid, ProcessPriorityClass c)
        {
            try
            {
                using (var p = Process.GetProcessById(pid)) p.PriorityClass = c;
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        public static string GetPath(int pid)
        {
            IntPtr h = Native.OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return Native.QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { Native.CloseHandle(h); }
        }

        public static bool OpenLocation(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); return true; }
            catch { return false; }
        }
    }

    enum Metric { Cpu, Memory, Gpu }
    enum RuleAction { Notify, LowerPriority, Kill }

    class Rule
    {
        public string Pattern = "*";
        public Metric Metric;
        public double Threshold = 80;
        public int Seconds = 10;
        public RuleAction Action;
        public bool Enabled = true;
        Regex rx;

        public bool Matches(string name)
        {
            if (rx == null)
                rx = new Regex("^" + Regex.Escape(Pattern.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "(\\.exe)?$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return rx.IsMatch(name);
        }

        public double ValueOf(ProcInfo p)
        {
            switch (Metric)
            {
                case Metric.Cpu: return p.Cpu;
                case Metric.Gpu: return p.Gpu;
                default: return p.PrivateWs / 1048576.0;
            }
        }

        public string Unit { get { return Metric == Metric.Memory ? " MB" : "%"; } }
        public string MetricName { get { return Metric == Metric.Cpu ? "CPU" : Metric == Metric.Gpu ? "GPU" : "Memory"; } }

        public string Condition
        {
            get { return MetricName + " above " + Threshold.ToString("0", CultureInfo.InvariantCulture) + Unit + " for " + Seconds + " s"; }
        }

        public string ActionText
        {
            get { return Action == RuleAction.Kill ? "Kill process" : Action == RuleAction.LowerPriority ? "Set low priority" : "Notify me"; }
        }

        public string Describe(double v)
        {
            return "used " + v.ToString("0") + Unit + " " + MetricName + " for over " + Seconds + " s (limit " + Threshold.ToString("0") + Unit + ")";
        }

        public string Serialize()
        {
            return string.Join("|", new[] { Pattern.Replace("|", ""), ((int)Metric).ToString(), Threshold.ToString(CultureInfo.InvariantCulture),
                Seconds.ToString(), ((int)Action).ToString(), Enabled ? "1" : "0" });
        }

        public static Rule Parse(string s)
        {
            try
            {
                string[] p = s.Split('|');
                if (p.Length < 6) return null;
                var r = new Rule();
                r.Pattern = p[0];
                r.Metric = (Metric)int.Parse(p[1]);
                r.Threshold = double.Parse(p[2], CultureInfo.InvariantCulture);
                r.Seconds = int.Parse(p[3]);
                r.Action = (RuleAction)int.Parse(p[4]);
                r.Enabled = p[5] == "1";
                return r;
            }
            catch { return null; }
        }
    }

    class Watchdog
    {
        class Entry { public double Secs; public int Tick; public bool Fired; }
        readonly Dictionary<long, Entry> state = new Dictionary<long, Entry>();
        readonly List<long> stale = new List<long>();
        int tick;

        public void Evaluate(Settings s, List<ProcInfo> procs, double elapsed, int ownPid, Action<Rule, ProcInfo, double> trigger)
        {
            if (!s.WatchdogEnabled || s.Rules.Count == 0)
            {
                if (state.Count > 0) state.Clear();
                return;
            }
            tick++;
            for (int ri = 0; ri < s.Rules.Count; ri++)
            {
                Rule r = s.Rules[ri];
                if (!r.Enabled) continue;
                for (int i = 0; i < procs.Count; i++)
                {
                    ProcInfo p = procs[i];
                    if (p.Pid == ownPid || p.Pid <= 4) continue;
                    double v = r.ValueOf(p);
                    if (v <= r.Threshold || !r.Matches(p.Name)) continue;
                    long key = ((long)ri << 32) | (uint)p.Pid;
                    Entry en;
                    if (!state.TryGetValue(key, out en)) { en = new Entry(); state[key] = en; }
                    en.Secs += elapsed;
                    en.Tick = tick;
                    if (!en.Fired && en.Secs >= r.Seconds)
                    {
                        en.Fired = true;
                        trigger(r, p, v);
                    }
                }
            }
            stale.Clear();
            foreach (var kv in state) if (kv.Value.Tick != tick) stale.Add(kv.Key);
            for (int i = 0; i < stale.Count; i++) state.Remove(stale[i]);
        }

        public void Reset() { state.Clear(); }
    }

    class Settings
    {
        public int IntervalMs = 1000;
        public bool CloseToTray = true;
        public bool AlwaysOnTop;
        public bool ConfirmKill = true;
        public bool WatchdogEnabled = true;
        public bool OverlayOn, OverlayHorizontal, OverlayLocked;
        public int OverlayX = int.MinValue, OverlayY = int.MinValue, OverlayOpacity = 92;
        public readonly List<Rule> Rules = new List<Rule>();

        static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TenssortMonitor"); } }
        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq), v = line.Substring(eq + 1);
                    switch (k)
                    {
                        case "interval": int iv; if (int.TryParse(v, out iv) && iv >= 250 && iv <= 60000) s.IntervalMs = iv; break;
                        case "closeToTray": s.CloseToTray = v == "1"; break;
                        case "alwaysOnTop": s.AlwaysOnTop = v == "1"; break;
                        case "confirmKill": s.ConfirmKill = v == "1"; break;
                        case "watchdog": s.WatchdogEnabled = v == "1"; break;
                        case "rule": Rule r = Rule.Parse(v); if (r != null) s.Rules.Add(r); break;
                        case "overlay": s.OverlayOn = v == "1"; break;
                        case "overlayHorizontal": s.OverlayHorizontal = v == "1"; break;
                        case "overlayLocked": s.OverlayLocked = v == "1"; break;
                        case "overlayX": int.TryParse(v, out s.OverlayX); break;
                        case "overlayY": int.TryParse(v, out s.OverlayY); break;
                        case "overlayOpacity": int op; if (int.TryParse(v, out op) && op >= 30 && op <= 100) s.OverlayOpacity = op; break;
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var lines = new List<string>();
                lines.Add("interval=" + IntervalMs);
                lines.Add("closeToTray=" + (CloseToTray ? "1" : "0"));
                lines.Add("alwaysOnTop=" + (AlwaysOnTop ? "1" : "0"));
                lines.Add("confirmKill=" + (ConfirmKill ? "1" : "0"));
                lines.Add("watchdog=" + (WatchdogEnabled ? "1" : "0"));
                lines.Add("overlay=" + (OverlayOn ? "1" : "0"));
                lines.Add("overlayHorizontal=" + (OverlayHorizontal ? "1" : "0"));
                lines.Add("overlayLocked=" + (OverlayLocked ? "1" : "0"));
                if (OverlayX != int.MinValue) { lines.Add("overlayX=" + OverlayX); lines.Add("overlayY=" + OverlayY); }
                lines.Add("overlayOpacity=" + OverlayOpacity);
                foreach (var r in Rules) lines.Add("rule=" + r.Serialize());
                File.WriteAllLines(FilePath, lines.ToArray());
            }
            catch { }
        }
    }

    class StartupItem
    {
        public string Name, Command, Location, ApprovedKey, FilePath;
        public RegistryKey Hive;
        public bool Enabled;
    }

    static class StartupManager
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        const string AppName = "TenssortMonitor";

        public static List<StartupItem> Load()
        {
            var list = new List<StartupItem>();
            AddRun(list, Registry.CurrentUser, RunKey, "Registry - current user", "Run");
            AddRun(list, Registry.LocalMachine, RunKey, "Registry - all users", "Run");
            AddRun(list, Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Registry - all users (32-bit)", "Run32");
            AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, "Startup folder - current user");
            AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, "Startup folder - all users");
            list.Sort(delegate(StartupItem a, StartupItem b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return list;
        }

        static void AddRun(List<StartupItem> list, RegistryKey hive, string path, string loc, string approved)
        {
            try
            {
                using (var k = hive.OpenSubKey(path))
                {
                    if (k == null) return;
                    foreach (string n in k.GetValueNames())
                    {
                        if (n.Length == 0) continue;
                        var it = new StartupItem();
                        it.Name = n;
                        it.Command = Convert.ToString(k.GetValue(n));
                        it.Location = loc;
                        it.Hive = hive;
                        it.ApprovedKey = ApprovedBase + approved;
                        it.Enabled = IsEnabled(it);
                        list.Add(it);
                    }
                }
            }
            catch { }
        }

        static void AddFolder(List<StartupItem> list, string dir, RegistryKey hive, string loc)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir))
                {
                    string n = Path.GetFileName(f);
                    if (n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    var it = new StartupItem();
                    it.Name = n;
                    it.Command = f;
                    it.FilePath = f;
                    it.Location = loc;
                    it.Hive = hive;
                    it.ApprovedKey = ApprovedBase + "StartupFolder";
                    it.Enabled = IsEnabled(it);
                    list.Add(it);
                }
            }
            catch { }
        }

        static bool IsEnabled(StartupItem it)
        {
            try
            {
                using (var k = it.Hive.OpenSubKey(it.ApprovedKey))
                {
                    if (k == null) return true;
                    byte[] b = k.GetValue(it.Name) as byte[];
                    if (b == null || b.Length == 0) return true;
                    return (b[0] & 1) == 0; // 02/06 = enabled, 03/07 = disabled
                }
            }
            catch { return true; }
        }

        // Uses the same "StartupApproved" mechanism as Task Manager, so it is fully reversible.
        public static string SetEnabled(StartupItem it, bool on)
        {
            try
            {
                using (var k = it.Hive.CreateSubKey(it.ApprovedKey))
                {
                    var b = new byte[12];
                    b[0] = on ? (byte)2 : (byte)3;
                    if (!on) Array.Copy(BitConverter.GetBytes(DateTime.Now.ToFileTime()), 0, b, 4, 8);
                    k.SetValue(it.Name, b, RegistryValueKind.Binary);
                }
                it.Enabled = on;
                return null;
            }
            catch (Exception ex)
            {
                if (ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    return "Administrator rights are needed to change items that apply to all users.\n\nUse Settings > Restart as administrator, then try again.";
                return ex.Message;
            }
        }

        public static string ExePath(string cmd)
        {
            if (string.IsNullOrEmpty(cmd)) return null;
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            string p;
            if (cmd.StartsWith("\""))
            {
                int e = cmd.IndexOf('"', 1);
                p = e > 1 ? cmd.Substring(1, e - 1) : cmd.Trim('"');
            }
            else
            {
                int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                p = i > 0 ? cmd.Substring(0, i + 4) : cmd.Split(' ')[0];
            }
            return File.Exists(p) ? p : null;
        }

        public static bool IsAutoStart()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(AppName) != null;
            }
            catch { return false; }
        }

        public static void SetAutoStart(bool on, string exe)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue(AppName, "\"" + exe + "\" --tray");
                    else k.DeleteValue(AppName, false);
                }
            }
            catch { }
        }
    }
}
