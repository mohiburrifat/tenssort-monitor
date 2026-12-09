using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TenssortMonitor
{
    public class ProcInfo
    {
        public int Pid, ParentPid, Threads, Handles, Session, BasePri;
        public string Name, Path;
        public long CreateTime, CpuTime, IoBytes, PrivateWs, WorkingSet, Commit, Vram;
        public double Cpu, Gpu, IoRate;
        public int Seen;
    }

    class PdhCounter
    {
        public IntPtr Handle;
        IntPtr buf;
        uint bufSize;
        const uint FMT = 0x00000200 | 0x00008000; // PDH_FMT_DOUBLE | PDH_FMT_NOCAP100
        const uint PDH_MORE_DATA = 0x800007D2;

        public bool Valid { get { return Handle != IntPtr.Zero; } }

        public double Value()
        {
            if (!Valid) return double.NaN;
            Native.PDH_FMT_COUNTERVALUE v;
            uint r = Native.PdhGetFormattedCounterValue(Handle, FMT, IntPtr.Zero, out v);
            if (r != 0 || v.CStatus > 1) return double.NaN;
            return v.Value;
        }

        // Returns the number of items; each item is 24 bytes (x64): name ptr, status, pad, double.
        public int Array(out IntPtr items)
        {
            items = IntPtr.Zero;
            if (!Valid) return 0;
            uint count;
            uint size = bufSize;
            uint r = Native.PdhGetFormattedCounterArrayW(Handle, FMT, ref size, out count, buf);
            if (r == PDH_MORE_DATA)
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                bufSize = size + 16384;
                buf = Marshal.AllocHGlobal((int)bufSize);
                size = bufSize;
                r = Native.PdhGetFormattedCounterArrayW(Handle, FMT, ref size, out count, buf);
            }
            if (r != 0) return 0;
            items = buf;
            return (int)count;
        }

        public double Sum()
        {
            IntPtr items;
            int n = Array(out items);
            double s = 0;
            for (int i = 0; i < n; i++)
            {
                IntPtr it = items + i * 24;
                if ((uint)Marshal.ReadInt32(it, 8) > 1) continue;
                s += BitConverter.Int64BitsToDouble(Marshal.ReadInt64(it, 16));
            }
            return s;
        }

        public void Free()
        {
            if (buf != IntPtr.Zero) { Marshal.FreeHGlobal(buf); buf = IntPtr.Zero; }
        }
    }

    class Collector : IDisposable
    {
        public readonly int Cores;
        public readonly int OwnPid;
        public readonly Dictionary<int, ProcInfo> Procs = new Dictionary<int, ProcInfo>(512);
        public readonly List<ProcInfo> List = new List<ProcInfo>(512);
        public double Elapsed;

        public double CpuTotal, CpuMhz, CpuBaseMhz;
        public double[] CoreUsage;
        public long MemTotal, MemAvail, CommitTotal, CommitLimit, Cached;
        public double GpuTotal;
        public long VramUsed, VramShared, VramTotal;
        public bool HasGpuCounters;
        public double DiskActive, DiskRead, DiskWrite, NetRecv, NetSend;
        public int ProcCount, ThreadCount, HandleCount;
        public ulong UptimeMs;
        public bool HasBattery, OnAC;
        public int BatteryPct;
        public string CpuName = "CPU", GpuName = "GPU";

        IntPtr procBuf; int procBufLen;
        IntPtr coreBuf; long[] prevCore;
        long pIdle, pKern, pUser;
        long lastTs;
        int tick;

        IntPtr query;
        PdhCounter cGpuEng, cGpuProcMem, cGpuDed, cGpuShared, cDiskIdle, cDiskRead, cDiskWrite, cNetRecv, cNetSend, cCpuPerf, cCpuUtil;
        readonly Dictionary<int, double> gpuByPid = new Dictionary<int, double>();
        readonly Dictionary<int, long> vramByPid = new Dictionary<int, long>();
        readonly Dictionary<long, double> engSum = new Dictionary<long, double>();
        readonly List<int> dead = new List<int>();

        static readonly int MemStatusSize = Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
        static readonly int PerfInfoSize = Marshal.SizeOf(typeof(Native.PERFORMANCE_INFORMATION));

        public Collector()
        {
            Cores = Environment.ProcessorCount;
            using (var me = Process.GetCurrentProcess()) OwnPid = me.Id;

            procBufLen = 1 << 20;
            procBuf = Marshal.AllocHGlobal(procBufLen);
            coreBuf = Marshal.AllocHGlobal(Cores * 48);
            prevCore = new long[Cores * 3];
            CoreUsage = new double[Cores];

            if (Native.PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) query = IntPtr.Zero;
            cGpuEng = Add(@"\GPU Engine(*)\Utilization Percentage");
            cGpuProcMem = Add(@"\GPU Process Memory(*)\Dedicated Usage");
            cGpuDed = Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
            cGpuShared = Add(@"\GPU Adapter Memory(*)\Shared Usage");
            cDiskIdle = Add(@"\PhysicalDisk(_Total)\% Idle Time");
            cDiskRead = Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
            cDiskWrite = Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
            cNetRecv = Add(@"\Network Interface(*)\Bytes Received/sec");
            cNetSend = Add(@"\Network Interface(*)\Bytes Sent/sec");
            cCpuPerf = Add(@"\Processor Information(_Total)\% Processor Performance");
            cCpuUtil = Add(@"\Processor Information(_Total)\% Processor Utility");
            HasGpuCounters = cGpuEng.Valid;

            ReadStaticInfo();
            lastTs = Stopwatch.GetTimestamp();
            Sample();
        }

        PdhCounter Add(string path)
        {
            var c = new PdhCounter();
            IntPtr h;
            if (query != IntPtr.Zero && Native.PdhAddEnglishCounterW(query, path, IntPtr.Zero, out h) == 0) c.Handle = h;
            return c;
        }

        void ReadStaticInfo()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (k != null)
                    {
                        CpuName = Convert.ToString(k.GetValue("ProcessorNameString", "CPU")).Trim();
                        CpuBaseMhz = Convert.ToDouble(k.GetValue("~MHz", 0));
                    }
                }
            }
            catch { }

            try
            {
                var names = new List<string>();
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls != null)
                    {
                        foreach (string sub in cls.GetSubKeyNames())
                        {
                            if (sub.Length != 4 || !char.IsDigit(sub[0])) continue;
                            try
                            {
                                using (var k = cls.OpenSubKey(sub))
                                {
                                    if (k == null) continue;
                                    string desc = k.GetValue("DriverDesc") as string;
                                    if (string.IsNullOrEmpty(desc) || desc.StartsWith("Microsoft Basic")) continue;
                                    long mem = 0;
                                    object v = k.GetValue("HardwareInformation.qwMemorySize");
                                    if (v is long) mem = (long)v;
                                    else
                                    {
                                        byte[] bb = v as byte[];
                                        if (bb != null && bb.Length >= 8) mem = BitConverter.ToInt64(bb, 0);
                                        else
                                        {
                                            object v2 = k.GetValue("HardwareInformation.MemorySize");
                                            if (v2 is int) mem = (uint)(int)v2;
                                            else
                                            {
                                                byte[] b2 = v2 as byte[];
                                                if (b2 != null && b2.Length >= 4) mem = BitConverter.ToUInt32(b2, 0);
                                            }
                                        }
                                    }
                                    if (!names.Contains(desc)) names.Add(desc);
                                    if (mem > VramTotal) VramTotal = mem;
                                }
                            }
                            catch { }
                        }
                    }
                }
                if (names.Count > 0) GpuName = string.Join(" + ", names.ToArray());
            }
            catch { }
        }

        public void Sample()
        {
            long now = Stopwatch.GetTimestamp();
            Elapsed = (now - lastTs) / (double)Stopwatch.Frequency;
            if (Elapsed <= 0) Elapsed = 0.001;
            lastTs = now;

            SampleCpu();
            SampleMemory();
            SamplePdh();
            SampleProcesses();
            UptimeMs = Native.GetTickCount64();

            Native.SYSTEM_POWER_STATUS ps;
            if (Native.GetSystemPowerStatus(out ps))
            {
                HasBattery = (ps.BatteryFlag & 128) == 0 && ps.BatteryFlag != 255 && ps.BatteryLifePercent <= 100;
                BatteryPct = ps.BatteryLifePercent;
                OnAC = ps.ACLineStatus == 1;
            }
        }

        void SampleCpu()
        {
            long idle, kern, user;
            double timeCpu = 0;
            if (Native.GetSystemTimes(out idle, out kern, out user))
            {
                long dI = idle - pIdle, dT = (kern - pKern) + (user - pUser);
                if (dT > 0 && pKern != 0) timeCpu = Clamp((1.0 - dI / (double)dT) * 100.0, 0, 100);
                pIdle = idle; pKern = kern; pUser = user;
            }

            int ret;
            if (Native.NtQuerySystemInformation(8, coreBuf, Cores * 48, out ret) == 0)
            {
                for (int i = 0; i < Cores; i++)
                {
                    int off = i * 48;
                    long ci = Marshal.ReadInt64(coreBuf, off);
                    long ck = Marshal.ReadInt64(coreBuf, off + 8);
                    long cu = Marshal.ReadInt64(coreBuf, off + 16);
                    long di = ci - prevCore[i * 3], dt = (ck - prevCore[i * 3 + 1]) + (cu - prevCore[i * 3 + 2]);
                    CoreUsage[i] = dt > 0 ? Clamp((1.0 - di / (double)dt) * 100.0, 0, 100) : 0;
                    prevCore[i * 3] = ci; prevCore[i * 3 + 1] = ck; prevCore[i * 3 + 2] = cu;
                }
            }

            CpuTotal = timeCpu;
        }

        void SampleMemory()
        {
            var ms = new Native.MEMORYSTATUSEX();
            ms.dwLength = (uint)MemStatusSize;
            if (Native.GlobalMemoryStatusEx(ref ms))
            {
                MemTotal = (long)ms.ullTotalPhys;
                MemAvail = (long)ms.ullAvailPhys;
            }
            Native.PERFORMANCE_INFORMATION pi;
            if (Native.GetPerformanceInfo(out pi, PerfInfoSize))
            {
                long page = (long)pi.PageSize.ToUInt64();
                CommitTotal = (long)pi.CommitTotal.ToUInt64() * page;
                CommitLimit = (long)pi.CommitLimit.ToUInt64() * page;
                Cached = (long)pi.SystemCache.ToUInt64() * page;
            }
        }

        void SamplePdh()
        {
            if (query == IntPtr.Zero) return;
            Native.PdhCollectQueryData(query);

            DiskRead = Nz(cDiskRead.Value());
            DiskWrite = Nz(cDiskWrite.Value());
            double idle = cDiskIdle.Value();
            DiskActive = double.IsNaN(idle) ? 0 : Clamp(100 - idle, 0, 100);
            NetRecv = cNetRecv.Sum();
            NetSend = cNetSend.Sum();

            double perf = cCpuPerf.Value();
            CpuMhz = (!double.IsNaN(perf) && CpuBaseMhz > 0) ? CpuBaseMhz * perf / 100.0 : CpuBaseMhz;

            // Match Task Manager: prefer "% Processor Utility" when available.
            double util = cCpuUtil.Value();
            if (!double.IsNaN(util) && util >= 0) CpuTotal = Clamp(util, 0, 100);

            // GPU: per-engine utilization, instance names look like
            // "pid_1234_luid_0x..._phys_0_eng_3_engtype_3D".
            gpuByPid.Clear(); engSum.Clear(); vramByPid.Clear();
            GpuTotal = 0;
            IntPtr items;
            int n = cGpuEng.Array(out items);
            for (int i = 0; i < n; i++)
            {
                IntPtr it = items + i * 24;
                if ((uint)Marshal.ReadInt32(it, 8) > 1) continue;
                double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(it, 16));
                int pid; long eng;
                ParseGpuName(Marshal.ReadIntPtr(it, 0), out pid, out eng);
                if (pid < 0) continue;
                double cur;
                gpuByPid.TryGetValue(pid, out cur);
                if (v > cur) gpuByPid[pid] = v;
                engSum.TryGetValue(eng, out cur);
                engSum[eng] = cur + v;
            }
            foreach (var kv in engSum) if (kv.Value > GpuTotal) GpuTotal = kv.Value;
            GpuTotal = Clamp(GpuTotal, 0, 100);

            n = cGpuProcMem.Array(out items);
            for (int i = 0; i < n; i++)
            {
                IntPtr it = items + i * 24;
                if ((uint)Marshal.ReadInt32(it, 8) > 1) continue;
                long v = (long)BitConverter.Int64BitsToDouble(Marshal.ReadInt64(it, 16));
                int pid; long eng;
                ParseGpuName(Marshal.ReadIntPtr(it, 0), out pid, out eng);
                if (pid < 0) continue;
                long cur;
                vramByPid.TryGetValue(pid, out cur);
                vramByPid[pid] = cur + v;
            }
            VramUsed = (long)cGpuDed.Sum();
            VramShared = (long)cGpuShared.Sum();
        }

        static void ParseGpuName(IntPtr s, out int pid, out long hash)
        {
            pid = -1; hash = 0;
            if (s == IntPtr.Zero || Marshal.ReadInt16(s, 0) != 'p') return;
            int i = 4, v = 0;
            char c;
            while (i < 16)
            {
                c = (char)Marshal.ReadInt16(s, i * 2);
                if (c < '0' || c > '9') break;
                v = v * 10 + (c - '0');
                i++;
            }
            pid = v;
            long h = unchecked((long)14695981039346656037UL);
            for (int k = 0; k < 200; k++)
            {
                c = (char)Marshal.ReadInt16(s, i * 2);
                if (c == 0) break;
                h = unchecked((h ^ c) * 1099511628211L);
                i++;
            }
            hash = h;
        }

        void SampleProcesses()
        {
            int ret, status;
            while (true)
            {
                status = Native.NtQuerySystemInformation(5, procBuf, procBufLen, out ret);
                if (status == Native.STATUS_INFO_LENGTH_MISMATCH)
                {
                    Marshal.FreeHGlobal(procBuf);
                    procBufLen = Math.Max(procBufLen * 2, ret + 65536);
                    procBuf = Marshal.AllocHGlobal(procBufLen);
                    continue;
                }
                break;
            }
            if (status != 0) return;

            tick++;
            ProcCount = 0; ThreadCount = 0; HandleCount = 0;
            double cpuDen = Elapsed * 1e7 * Cores;
            int off = 0;
            // SYSTEM_PROCESS_INFORMATION (x64 layout)
            while (true)
            {
                IntPtr p = procBuf + off;
                int next = Marshal.ReadInt32(p, 0);
                int pid = (int)Marshal.ReadInt64(p, 80);
                if (pid != 0)
                {
                    long create = Marshal.ReadInt64(p, 32);
                    long cpu = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48);
                    long io = Marshal.ReadInt64(p, 232) + Marshal.ReadInt64(p, 240);
                    ProcInfo pi;
                    if (!Procs.TryGetValue(pid, out pi) || pi.CreateTime != create)
                    {
                        pi = new ProcInfo();
                        pi.Pid = pid;
                        pi.CreateTime = create;
                        int nameLen = (ushort)Marshal.ReadInt16(p, 56);
                        IntPtr namePtr = Marshal.ReadIntPtr(p, 64);
                        pi.Name = (nameLen > 0 && namePtr != IntPtr.Zero) ? Marshal.PtrToStringUni(namePtr, nameLen / 2) : (pid == 4 ? "System" : "Process " + pid);
                        pi.CpuTime = cpu;
                        pi.IoBytes = io;
                        Procs[pid] = pi;
                    }
                    else
                    {
                        pi.Cpu = Clamp((cpu - pi.CpuTime) / cpuDen * 100.0, 0, 100);
                        pi.IoRate = Math.Max(0, (io - pi.IoBytes) / Elapsed);
                        pi.CpuTime = cpu;
                        pi.IoBytes = io;
                    }
                    pi.Threads = Marshal.ReadInt32(p, 4);
                    pi.PrivateWs = Marshal.ReadInt64(p, 8);
                    pi.BasePri = Marshal.ReadInt32(p, 72);
                    pi.ParentPid = (int)Marshal.ReadInt64(p, 88);
                    pi.Handles = Marshal.ReadInt32(p, 96);
                    pi.Session = Marshal.ReadInt32(p, 100);
                    pi.WorkingSet = Marshal.ReadInt64(p, 144);
                    pi.Commit = Marshal.ReadInt64(p, 200);
                    double g;
                    pi.Gpu = gpuByPid.TryGetValue(pid, out g) ? Math.Min(100, g) : 0;
                    long vr;
                    pi.Vram = vramByPid.TryGetValue(pid, out vr) ? vr : 0;
                    pi.Seen = tick;
                    ProcCount++;
                    ThreadCount += pi.Threads;
                    HandleCount += pi.Handles;
                }
                if (next == 0) break;
                off += next;
            }

            dead.Clear();
            foreach (var kv in Procs) if (kv.Value.Seen != tick) dead.Add(kv.Key);
            for (int i = 0; i < dead.Count; i++) Procs.Remove(dead[i]);
            List.Clear();
            foreach (var kv in Procs) List.Add(kv.Value);
        }

        static double Clamp(double v, double lo, double hi) { return v < lo ? lo : (v > hi ? hi : v); }
        static double Nz(double v) { return double.IsNaN(v) ? 0 : v; }

        public void Dispose()
        {
            if (query != IntPtr.Zero) { Native.PdhCloseQuery(query); query = IntPtr.Zero; }
            foreach (var c in new[] { cGpuEng, cGpuProcMem, cGpuDed, cGpuShared, cDiskIdle, cDiskRead, cDiskWrite, cNetRecv, cNetSend, cCpuPerf, cCpuUtil })
                if (c != null) c.Free();
            if (procBuf != IntPtr.Zero) { Marshal.FreeHGlobal(procBuf); procBuf = IntPtr.Zero; }
            if (coreBuf != IntPtr.Zero) { Marshal.FreeHGlobal(coreBuf); coreBuf = IntPtr.Zero; }
        }
    }
}
