using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Security.Principal;
using System.Windows.Forms;

namespace TenssortMonitor
{
    class MainForm : Form
    {
        readonly Collector col;
        readonly Settings settings;
        readonly Watchdog dog = new Watchdog();
        readonly Timer timer = new Timer();
        readonly bool isAdmin;
        readonly int showMsg;

        NotifyIcon tray;
        NavBar nav;
        Panel content;
        Panel[] pages;
        Label status;

        // Overview
        GraphCard cCpu, cMem, cGpu, cDisk, cNet, cVram;
        Label sysInfo;

        // Processes
        DarkGrid pGrid;
        TextBox search;
        Label pInfo;
        readonly List<ProcInfo> view = new List<ProcInfo>(512);
        int sortCol = 2;
        bool sortDesc = true;

        // Startup
        DarkGrid sGrid;
        List<StartupItem> sItems = new List<StartupItem>();
        bool startupLoaded;

        // Watchdog
        DarkGrid rGrid, lGrid;
        CheckBox dogEnable;
        readonly List<string[]> logRows = new List<string[]>();

        bool reallyExit, startHidden, trayHintShown;
        Icon appIcon;
        int lastTrayCpu = -1, lastTrayMem = -1;

        public MainForm(bool hidden)
        {
            startHidden = hidden;
            isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            settings = Settings.Load();
            col = new Collector();

            Text = "Tenssort Monitor" + (isAdmin ? "  (Administrator)" : "");
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Font;
            ClientSize = new Size(Theme.S(1140), Theme.S(730));
            MinimumSize = new Size(Theme.S(780), Theme.S(500));
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Icon = appIcon; } catch { }
            TopMost = settings.AlwaysOnTop;
            showMsg = Native.RegisterWindowMessage("TenssortMonitor_ShowWindow");

            content = new Panel();
            content.Dock = DockStyle.Fill;
            content.BackColor = Theme.Bg;
            pages = new Panel[] { BuildOverview(), BuildProcesses(), BuildStartup(), BuildWatchdog(), BuildSettings() };
            foreach (var p in pages) { p.Dock = DockStyle.Fill; p.Visible = false; content.Controls.Add(p); }
            pages[0].Visible = true;

            nav = new NavBar(new[] { "Overview", "Processes", "Startup apps", "Watchdog", "Settings" });
            nav.Dock = DockStyle.Top;
            nav.Height = Theme.S(46);
            nav.SelectedChanged += ShowPage;
            nav.ActionText = "Mini monitor";
            nav.ActionClicked += delegate { SetMini(!MiniVisible); };

            status = new Label();
            status.Dock = DockStyle.Bottom;
            status.Height = Theme.S(26);
            status.ForeColor = Theme.Dim;
            status.BackColor = Theme.Panel;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.Padding = new Padding(Theme.S(12), 0, 0, 0);

            Controls.Add(content);
            Controls.Add(nav);
            Controls.Add(status);

            BuildTray();

            timer.Interval = settings.IntervalMs;
            timer.Tick += delegate { Tick(); };
            timer.Start();
            Tick();
            if (settings.OverlayOn) SetMini(true);
        }

        // ------------------------------------------------------------------ always-on-top mini monitor

        MiniMonitor mini;
        CheckBox chkMini;

        bool MiniVisible { get { return mini != null && mini.Visible; } }

        void SetMini(bool on)
        {
            if (on)
            {
                if (mini == null || mini.IsDisposed)
                {
                    mini = new MiniMonitor(settings, delegate { SetMini(false); }, delegate { ShowFromTray(); });
                    mini.PlaceInitially();
                }
                mini.UpdateFrom(col);
                mini.Show();
            }
            else if (mini != null)
            {
                mini.Close();
                mini.Dispose();
                mini = null;
                TrimMemory();
            }
            settings.OverlayOn = on;
            settings.Save();
            nav.ActionActive = on;
            nav.Invalidate();
            if (chkMini != null && chkMini.Checked != on) chkMini.Checked = on;
        }

        // ------------------------------------------------------------------ window plumbing

        protected override void SetVisibleCore(bool value)
        {
            if (startHidden)
            {
                startHidden = false;
                if (!IsHandleCreated) CreateHandle();
                value = false;
                TrimMemory();
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { } // dark title bar
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == showMsg && showMsg != 0) ShowFromTray();
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F))
            {
                nav.SelectItem(1);
                search.Focus();
                return true;
            }
            if (keyData == (Keys.Control | Keys.M)) { SetMini(!MiniVisible); return true; }
            if (keyData == Keys.F5) { Tick(); if (nav.Selected == 2) LoadStartup(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized) TrimMemory();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!reallyExit && settings.CloseToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop();
            if (mini != null) { mini.Close(); mini.Dispose(); }
            settings.Save();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            col.Dispose();
            base.OnFormClosed(e);
        }

        static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }

        void HideToTray()
        {
            Hide();
            if (!trayHintShown)
            {
                trayHintShown = true;
                tray.ShowBalloonTip(3000, "Tenssort Monitor is still running", "It keeps monitoring in the tray. Right-click the tray icon to exit.", ToolTipIcon.Info);
            }
            TrimMemory();
        }

        void ShowFromTray()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            Tick();
        }

        void ExitApp()
        {
            reallyExit = true;
            Close();
        }

        void Msg(string text)
        {
            MessageBox.Show(this, text, "Tenssort Monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void ShowPage(int i)
        {
            for (int k = 0; k < pages.Length; k++) pages[k].Visible = k == i;
            if (i == 2 && !startupLoaded) LoadStartup();
            if (i == 3) { rGrid.RowCount = settings.Rules.Count; lGrid.RowCount = logRows.Count; }
            UpdateUi();
        }

        // ------------------------------------------------------------------ tray

        void BuildTray()
        {
            var menu = new ContextMenuStrip();
            menu.Renderer = new DarkRenderer();
            var open = new ToolStripMenuItem("Open Tenssort Monitor", null, delegate { ShowFromTray(); });
            open.Font = Theme.Bold;
            menu.Items.Add(open);
            menu.Items.Add(new ToolStripMenuItem("Processes", null, delegate { ShowFromTray(); nav.SelectItem(1); }));
            var miniItem = new ToolStripMenuItem("Mini monitor (always on top)", null, delegate { SetMini(!MiniVisible); });
            menu.Items.Add(miniItem);
            menu.Opening += delegate { miniItem.Checked = MiniVisible; };
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { ExitApp(); }));

            tray = new NotifyIcon();
            tray.ContextMenuStrip = menu;
            tray.Text = "Tenssort Monitor";
            tray.Icon = appIcon ?? SystemIcons.Application;
            tray.Visible = true;
            tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (Visible && WindowState != FormWindowState.Minimized) HideToTray(); else ShowFromTray();
            };
        }

        void UpdateTray()
        {
            int cpu = (int)Math.Round(col.CpuTotal);
            int mem = col.MemTotal > 0 ? (int)Math.Round((col.MemTotal - col.MemAvail) * 100.0 / col.MemTotal) : 0;
            if (cpu == lastTrayCpu && mem == lastTrayMem) return;
            lastTrayCpu = cpu; lastTrayMem = mem;

            string tip = "Tenssort Monitor  CPU " + cpu + "%  RAM " + mem + "%";
            if (col.HasGpuCounters) tip += "  GPU " + (int)Math.Round(col.GpuTotal) + "%";
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        // ------------------------------------------------------------------ main loop

        void Tick()
        {
            col.Sample();
            dog.Evaluate(settings, col.List, col.Elapsed, col.OwnPid, OnRuleTriggered);
            UpdateOverview();
            UpdateTray();
            if (MiniVisible) mini.UpdateFrom(col);

            bool visible = Visible && WindowState != FormWindowState.Minimized;
            bool dogActive = settings.WatchdogEnabled && settings.Rules.Count > 0;
            int want = (!visible && !dogActive && !MiniVisible) ? Math.Max(settings.IntervalMs, 3000) : settings.IntervalMs;
            if (timer.Interval != want) timer.Interval = want;

            if (visible) UpdateUi();
        }

        void UpdateUi()
        {
            switch (nav.Selected)
            {
                case 0:
                    cCpu.Invalidate(); cMem.Invalidate(); cGpu.Invalidate(); cDisk.Invalidate(); cNet.Invalidate(); cVram.Invalidate();
                    break;
                case 1:
                    UpdateProcesses();
                    break;
            }
            UpdateStatus();
        }

        void UpdateStatus()
        {
            ProcInfo me;
            string own = col.Procs.TryGetValue(col.OwnPid, out me) ? Fmt.Bytes(me.PrivateWs) : "?";
            string s = col.ProcCount + " processes   ·   " + Fmt.Count(col.ThreadCount) + " threads   ·   Up " + Fmt.Uptime(col.UptimeMs)
                + "   ·   Watchdog " + (!settings.WatchdogEnabled ? "off" : settings.Rules.Count == 0 ? "has no rules" : settings.Rules.Count + (settings.Rules.Count == 1 ? " rule" : " rules"))
                + "   ·   Tenssort Monitor is using " + own + " RAM";
            if (status.Text != s) status.Text = s;
        }

        // ------------------------------------------------------------------ overview

        Panel BuildOverview()
        {
            var page = new Panel();
            page.BackColor = Theme.Bg;
            page.Padding = new Padding(Theme.S(8), Theme.S(8), Theme.S(8), 0);

            var tl = new TableLayoutPanel();
            tl.Dock = DockStyle.Fill;
            tl.ColumnCount = 3;
            tl.RowCount = 2;
            for (int i = 0; i < 3; i++) tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
            for (int i = 0; i < 2; i++) tl.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

            cCpu = Card("CPU", Theme.Cpu);
            cMem = Card("MEMORY", Theme.Mem);
            cGpu = Card("GPU", Theme.Gpu);
            cDisk = Card("DISK", Theme.Disk); cDisk.Two = true; cDisk.Percent = false; cDisk.Accent2 = Theme.Disk2;
            cNet = Card("NETWORK", Theme.Net); cNet.Two = true; cNet.Percent = false; cNet.Accent2 = Theme.Net2; cNet.MinScale = 10 * 1024;
            cVram = Card("GPU MEMORY", Theme.Vram);
            tl.Controls.Add(cCpu, 0, 0); tl.Controls.Add(cMem, 1, 0); tl.Controls.Add(cGpu, 2, 0);
            tl.Controls.Add(cDisk, 0, 1); tl.Controls.Add(cNet, 1, 1); tl.Controls.Add(cVram, 2, 1);

            sysInfo = new Label();
            sysInfo.Dock = DockStyle.Bottom;
            sysInfo.Height = Theme.S(50);
            sysInfo.ForeColor = Theme.Dim;
            sysInfo.Padding = new Padding(Theme.S(8), Theme.S(6), Theme.S(8), 0);

            page.Controls.Add(tl);
            page.Controls.Add(sysInfo);
            return page;
        }

        static GraphCard Card(string title, Color accent)
        {
            var c = new GraphCard();
            c.Title = title;
            c.Accent = accent;
            c.Dock = DockStyle.Fill;
            c.Margin = new Padding(0);
            return c;
        }

        void UpdateOverview()
        {
            var c = col;
            cCpu.Push(c.CpuTotal);
            cCpu.Value = Fmt.Pct(c.CpuTotal);
            cCpu.Line1 = (c.CpuMhz > 0 ? "Speed " + (c.CpuMhz / 1000).ToString("0.00") + " GHz   ·   " : "") + c.Cores + " logical processors";
            cCpu.Line2 = c.ProcCount + " processes   ·   " + Fmt.Count(c.ThreadCount) + " threads   ·   " + Fmt.Count(c.HandleCount) + " handles";
            cCpu.Bars = c.CoreUsage;

            long used = c.MemTotal - c.MemAvail;
            double memPct = c.MemTotal > 0 ? used * 100.0 / c.MemTotal : 0;
            cMem.Push(memPct);
            cMem.Value = Fmt.Pct(memPct);
            cMem.Line1 = Fmt.Bytes(used) + " of " + Fmt.Bytes(c.MemTotal) + " in use   ·   " + Fmt.Bytes(c.MemAvail) + " available";
            cMem.Line2 = "Committed " + Fmt.Bytes(c.CommitTotal) + " / " + Fmt.Bytes(c.CommitLimit) + "   ·   Cached " + Fmt.Bytes(c.Cached);

            ProcInfo topGpu = null;
            foreach (var p in c.List) if (topGpu == null || p.Gpu > topGpu.Gpu) topGpu = p;
            if (c.HasGpuCounters)
            {
                cGpu.Push(c.GpuTotal);
                cGpu.Value = Fmt.Pct(c.GpuTotal);
                cGpu.Line1 = c.GpuName;
                cGpu.Line2 = topGpu != null && topGpu.Gpu >= 0.5 ? "Top: " + topGpu.Name + " (" + Fmt.Pct(topGpu.Gpu) + ")" : "No significant GPU activity";
            }
            else
            {
                cGpu.Value = "N/A";
                cGpu.Line1 = c.GpuName;
                cGpu.Line2 = "GPU counters are not available on this system";
            }

            cDisk.Push(c.DiskRead, c.DiskWrite);
            cDisk.Value = Fmt.Pct(c.DiskActive);
            cDisk.Line1 = "Read  " + Fmt.Rate(c.DiskRead) + "   ·   active time " + Fmt.Pct(c.DiskActive);
            cDisk.Line2 = "Write  " + Fmt.Rate(c.DiskWrite);

            cNet.Push(c.NetRecv, c.NetSend);
            cNet.Value = Fmt.Rate(c.NetRecv + c.NetSend);
            cNet.Line1 = "Download  " + Fmt.Rate(c.NetRecv);
            cNet.Line2 = "Upload  " + Fmt.Rate(c.NetSend);

            if (c.VramTotal > 0)
            {
                double vp = Math.Min(100, c.VramUsed * 100.0 / c.VramTotal);
                cVram.Percent = true;
                cVram.Push(vp);
                cVram.Value = Fmt.Pct(vp);
                cVram.Line1 = "Dedicated " + Fmt.Bytes(c.VramUsed) + " of " + Fmt.Bytes(c.VramTotal);
            }
            else
            {
                cVram.Percent = false;
                cVram.Format = Fmt.Bytes;
                cVram.MinScale = 256 * 1048576f;
                cVram.Push(c.VramUsed);
                cVram.Value = Fmt.Bytes(c.VramUsed);
                cVram.Line1 = "Dedicated " + Fmt.Bytes(c.VramUsed) + " in use";
            }
            cVram.Line2 = "Shared " + Fmt.Bytes(c.VramShared);

            string info = "CPU:  " + c.CpuName + "        GPU:  " + c.GpuName + "        RAM:  " + Fmt.Bytes(c.MemTotal)
                + "\nUptime:  " + Fmt.Uptime(c.UptimeMs) + "        " + Environment.OSVersion.VersionString.Replace("Microsoft Windows NT", "Windows NT");
            if (c.HasBattery) info += "        Battery:  " + c.BatteryPct + "%" + (c.OnAC ? " (plugged in)" : " (on battery)");
            if (sysInfo.Text != info) sysInfo.Text = info;
        }

        // ------------------------------------------------------------------ processes

        Panel BuildProcesses()
        {
            var page = new Panel();
            page.BackColor = Theme.Bg;

            var bar = Theme.MakeToolbar();
            search = new TextBox();
            Theme.StyleInput(search);
            search.Width = Theme.S(250);
            search.Margin = new Padding(0, Theme.S(3), Theme.S(12), 0);
            search.TextChanged += delegate { UpdateProcesses(); };
            search.HandleCreated += delegate { Native.SendMessage(search.Handle, 0x1501, new IntPtr(1), "Search name or PID  (Ctrl+F)"); };
            bar.Controls.Add(search);
            bar.Controls.Add(Theme.MakeButton("End task", delegate { EndSelected(0); }));
            bar.Controls.Add(Theme.MakeButton("Kill process", delegate { EndSelected(1); }, true));
            bar.Controls.Add(Theme.MakeButton("Kill process tree", delegate { EndSelected(2); }, true));
            bar.Controls.Add(Theme.MakeButton("Open file location", delegate { OpenSelectedLocation(); }));

            pInfo = new Label();
            pInfo.Dock = DockStyle.Top;
            pInfo.Height = Theme.S(26);
            pInfo.ForeColor = Theme.Dim;
            pInfo.AutoEllipsis = true;
            pInfo.Padding = new Padding(Theme.S(12), 0, Theme.S(12), Theme.S(4));
            pInfo.TextAlign = ContentAlignment.MiddleLeft;

            pGrid = new DarkGrid();
            pGrid.Dock = DockStyle.Fill;
            pGrid.Columns.Add(new GridColumn("Name", 200, false));
            pGrid.Columns.Add(new GridColumn("PID", 64, true));
            pGrid.Columns.Add(new GridColumn("CPU", 70, true));
            pGrid.Columns.Add(new GridColumn("Memory", 90, true));
            pGrid.Columns.Add(new GridColumn("GPU", 64, true));
            pGrid.Columns.Add(new GridColumn("GPU mem", 84, true));
            pGrid.Columns.Add(new GridColumn("Disk I/O", 90, true));
            pGrid.Columns.Add(new GridColumn("Threads", 70, true));
            pGrid.Columns.Add(new GridColumn("Handles", 72, true));
            pGrid.Columns.Add(new GridColumn("Priority", 100, false));
            pGrid.SortColumn = sortCol;
            pGrid.SortDesc = sortDesc;
            pGrid.EmptyText = "No matching processes";
            pGrid.GetKey = delegate(int r) { return r < view.Count ? view[r].Pid : -1; };
            pGrid.GetText = delegate(int r, int c) { return r < view.Count ? ProcCell(view[r], c) : ""; };
            pGrid.GetHeat = delegate(int r, int c) { return r < view.Count ? ProcHeat(view[r], c) : 0; };
            pGrid.HeaderClicked += delegate(int c)
            {
                if (c == sortCol) sortDesc = !sortDesc; else { sortCol = c; sortDesc = c != 0 && c != 9; }
                pGrid.SortColumn = sortCol; pGrid.SortDesc = sortDesc;
                UpdateProcesses();
            };
            pGrid.SelectionChanged += delegate { UpdateProcInfo(); };
            pGrid.DeletePressed += delegate { EndSelected(1); };
            pGrid.RowActivated += delegate { OpenSelectedLocation(); };
            pGrid.ContextMenuStrip = BuildProcMenu();

            page.Controls.Add(pGrid);
            page.Controls.Add(pInfo);
            page.Controls.Add(bar);
            return page;
        }

        ContextMenuStrip BuildProcMenu()
        {
            var m = new ContextMenuStrip();
            m.Renderer = new DarkRenderer();
            m.Items.Add(new ToolStripMenuItem("End task (close window)", null, delegate { EndSelected(0); }));
            m.Items.Add(new ToolStripMenuItem("Kill process", null, delegate { EndSelected(1); }) { ShortcutKeyDisplayString = "Del" });
            m.Items.Add(new ToolStripMenuItem("Kill process tree", null, delegate { EndSelected(2); }));
            m.Items.Add(new ToolStripSeparator());
            var pri = new ToolStripMenuItem("Set priority");
            AddPri(pri, "Realtime", ProcessPriorityClass.RealTime);
            AddPri(pri, "High", ProcessPriorityClass.High);
            AddPri(pri, "Above normal", ProcessPriorityClass.AboveNormal);
            AddPri(pri, "Normal", ProcessPriorityClass.Normal);
            AddPri(pri, "Below normal", ProcessPriorityClass.BelowNormal);
            AddPri(pri, "Low", ProcessPriorityClass.Idle);
            pri.DropDown.BackColor = Theme.Panel;
            m.Items.Add(pri);
            m.Items.Add(new ToolStripMenuItem("Create watchdog rule...", null, delegate { var p = SelectedProc(); AddRule(p != null ? p.Name : "*"); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Open file location", null, delegate { OpenSelectedLocation(); }));
            m.Items.Add(new ToolStripMenuItem("Copy name", null, delegate { var p = SelectedProc(); if (p != null) Clipboard.SetText(p.Name); }));
            m.Items.Add(new ToolStripMenuItem("Copy path", null, delegate
            {
                var p = SelectedProc();
                if (p == null) return;
                if (p.Path == null) p.Path = ProcessActions.GetPath(p.Pid) ?? "";
                if (p.Path.Length > 0) Clipboard.SetText(p.Path);
            }));
            m.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e) { if (SelectedProc() == null) e.Cancel = true; };
            return m;
        }

        void AddPri(ToolStripMenuItem parent, string text, ProcessPriorityClass cls)
        {
            parent.DropDownItems.Add(new ToolStripMenuItem(text, null, delegate
            {
                var p = SelectedProc();
                if (p == null) return;
                if (cls == ProcessPriorityClass.RealTime &&
                    MessageBox.Show(this, "Realtime priority can make Windows unresponsive. Continue?", "Tenssort Monitor", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
                string err = ProcessActions.SetPriority(p.Pid, cls);
                if (err != null) Msg("Could not change priority of " + p.Name + ":\n" + err + AdminTip());
                else AddLog("Set priority of " + p.Name + " (PID " + p.Pid + ") to " + text);
            }));
        }

        string AdminTip()
        {
            return isAdmin ? "" : "\n\nTip: protected or system processes can only be changed when Tenssort Monitor runs as administrator (Settings > Restart as administrator).";
        }

        string ProcCell(ProcInfo p, int c)
        {
            switch (c)
            {
                case 0: return p.Name;
                case 1: return p.Pid.ToString();
                case 2: return p.Cpu.ToString("0.0") + "%";
                case 3: return Fmt.Bytes(p.PrivateWs);
                case 4: return p.Gpu >= 0.05 ? p.Gpu.ToString("0.0") + "%" : "0%";
                case 5: return p.Vram > 0 ? Fmt.Bytes(p.Vram) : "-";
                case 6: return p.IoRate >= 1 ? Fmt.Rate(p.IoRate) : "0 B/s";
                case 7: return p.Threads.ToString();
                case 8: return p.Handles.ToString();
                case 9: return Fmt.Priority(p.BasePri);
            }
            return "";
        }

        double ProcHeat(ProcInfo p, int c)
        {
            switch (c)
            {
                case 2: return Math.Sqrt(p.Cpu / 100.0);
                case 3: return col.MemTotal > 0 ? Math.Sqrt(p.PrivateWs / (double)col.MemTotal) : 0;
                case 4: return Math.Sqrt(p.Gpu / 100.0);
                case 6: return Math.Sqrt(Math.Min(1.0, p.IoRate / (100.0 * 1048576)));
            }
            return 0;
        }

        int CompareProc(ProcInfo a, ProcInfo b)
        {
            int r;
            switch (sortCol)
            {
                case 0: r = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); break;
                case 1: r = a.Pid.CompareTo(b.Pid); break;
                case 2: r = a.Cpu.CompareTo(b.Cpu); break;
                case 3: r = a.PrivateWs.CompareTo(b.PrivateWs); break;
                case 4: r = a.Gpu.CompareTo(b.Gpu); break;
                case 5: r = a.Vram.CompareTo(b.Vram); break;
                case 6: r = a.IoRate.CompareTo(b.IoRate); break;
                case 7: r = a.Threads.CompareTo(b.Threads); break;
                case 8: r = a.Handles.CompareTo(b.Handles); break;
                default: r = a.BasePri.CompareTo(b.BasePri); break;
            }
            if (sortDesc) r = -r;
            return r != 0 ? r : a.Pid.CompareTo(b.Pid);
        }

        void UpdateProcesses()
        {
            string f = search.Text.Trim();
            view.Clear();
            foreach (var p in col.List)
            {
                if (f.Length == 0 || p.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0 || p.Pid.ToString() == f)
                    view.Add(p);
            }
            view.Sort(CompareProc);
            pGrid.RowCount = view.Count;
            UpdateProcInfo();
        }

        ProcInfo SelectedProc()
        {
            if (pGrid.SelectedKey == long.MinValue) return null;
            ProcInfo p;
            return col.Procs.TryGetValue((int)pGrid.SelectedKey, out p) ? p : null;
        }

        void UpdateProcInfo()
        {
            ProcInfo p = SelectedProc();
            string s;
            if (p == null) s = "Select a process to see details.  Right-click for actions, Delete to kill, double-click to open its folder.";
            else
            {
                if (p.Path == null) p.Path = ProcessActions.GetPath(p.Pid) ?? "";
                ProcInfo parent;
                string par = col.Procs.TryGetValue(p.ParentPid, out parent) && parent.CreateTime <= p.CreateTime
                    ? parent.Name + " (" + p.ParentPid + ")" : p.ParentPid.ToString();
                s = p.Name + "   ·   PID " + p.Pid + "   ·   Parent " + par;
                if (p.CreateTime > 0) s += "   ·   Started " + DateTime.FromFileTime(p.CreateTime).ToString("g");
                s += "   ·   Working set " + Fmt.Bytes(p.WorkingSet);
                if (p.Path.Length > 0) s += "   ·   " + p.Path;
                else if (!isAdmin) s += "   ·   (path hidden - run as administrator)";
            }
            if (pInfo.Text != s) pInfo.Text = s;
        }

        void OpenSelectedLocation()
        {
            var p = SelectedProc();
            if (p == null) return;
            if (p.Path == null) p.Path = ProcessActions.GetPath(p.Pid) ?? "";
            if (!ProcessActions.OpenLocation(p.Path)) Msg("The file location of " + p.Name + " is not available." + AdminTip());
        }

        // mode: 0 = close gracefully, 1 = kill, 2 = kill tree
        void EndSelected(int mode)
        {
            ProcInfo p = SelectedProc();
            if (p == null) { Msg("Select a process first."); return; }
            if (p.Pid == col.OwnPid) { Msg("That's Tenssort Monitor itself. Use Exit from the tray icon menu instead."); return; }
            if (p.Pid <= 4) { Msg("The System process can't be ended."); return; }

            List<int> targets = mode == 2 ? ProcessActions.Tree(col.Procs, p.Pid) : new List<int> { p.Pid };
            if (ProcessActions.IsCritical(p.Name))
            {
                if (MessageBox.Show(this, p.Name + " is an important Windows process.\nEnding it can make Windows unstable, sign you out, or crash the system.\n\nEnd it anyway?",
                    "Tenssort Monitor - warning", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }
            else if (settings.ConfirmKill)
            {
                string verb = mode == 0 ? "Close" : mode == 1 ? "Kill" : "Kill the process tree of";
                string extra = mode == 2 && targets.Count > 1 ? "\n\nThis ends " + targets.Count + " processes." : "";
                if (mode != 0) extra += "\n\nUnsaved work in that program will be lost.";
                if (MessageBox.Show(this, verb + " " + p.Name + " (PID " + p.Pid + ")?" + extra, "Tenssort Monitor",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            }

            string err = null;
            if (mode == 0) err = ProcessActions.CloseGracefully(p.Pid);
            else
            {
                int ok = 0;
                for (int i = targets.Count - 1; i >= 0; i--)
                {
                    if (targets[i] == col.OwnPid) continue;
                    string e = ProcessActions.Kill(targets[i]);
                    if (e == null) ok++;
                    else if (targets[i] == p.Pid) err = e;
                }
                if (err == null) AddLog("Killed " + p.Name + " (PID " + p.Pid + ")" + (ok > 1 ? " and " + (ok - 1) + " child process(es)" : ""));
            }
            if (mode == 0 && err == null) AddLog("Asked " + p.Name + " (PID " + p.Pid + ") to close");
            if (err != null) Msg("Could not end " + p.Name + ":\n" + err + AdminTip());
            Tick();
        }

        // ------------------------------------------------------------------ startup apps

        Panel BuildStartup()
        {
            var page = new Panel();
            page.BackColor = Theme.Bg;
            var bar = Theme.MakeToolbar();
            bar.Controls.Add(Theme.MakeButton("Enable", delegate { SetStartup(true); }));
            bar.Controls.Add(Theme.MakeButton("Disable", delegate { SetStartup(false); }, true));
            bar.Controls.Add(Theme.MakeButton("Open file location", delegate
            {
                var it = SelectedStartup();
                if (it == null) return;
                string path = it.FilePath ?? StartupManager.ExePath(it.Command);
                if (!ProcessActions.OpenLocation(path)) Msg("Could not find the file for this entry.");
            }));
            bar.Controls.Add(Theme.MakeButton("Refresh", delegate { LoadStartup(); }));
            var note = new Label();
            note.Text = "Disabled apps won't start at your next sign-in. This is reversible and uses the same setting as Task Manager.";
            note.AutoSize = true;
            note.ForeColor = Theme.Dim;
            note.Margin = new Padding(Theme.S(8), Theme.S(6), 0, 0);
            bar.Controls.Add(note);

            sGrid = new DarkGrid();
            sGrid.Dock = DockStyle.Fill;
            sGrid.Columns.Add(new GridColumn("Name", 180, false));
            sGrid.Columns.Add(new GridColumn("Status", 90, false));
            sGrid.Columns.Add(new GridColumn("Location", 220, false));
            sGrid.Columns.Add(new GridColumn("Command", 440, false));
            sGrid.EmptyText = "No startup apps found";
            sGrid.GetKey = delegate(int r) { return r; };
            sGrid.GetText = delegate(int r, int c)
            {
                if (r >= sItems.Count) return "";
                var it = sItems[r];
                switch (c)
                {
                    case 0: return it.Name;
                    case 1: return it.Enabled ? "Enabled" : "Disabled";
                    case 2: return it.Location;
                    default: return it.Command;
                }
            };
            sGrid.GetRowColor = delegate(int r) { return r < sItems.Count && !sItems[r].Enabled ? Theme.Dim : Theme.Text; };
            sGrid.RowActivated += delegate { var it = SelectedStartup(); if (it != null) SetStartup(!it.Enabled); };

            page.Controls.Add(sGrid);
            page.Controls.Add(bar);
            return page;
        }

        StartupItem SelectedStartup()
        {
            int i = (int)sGrid.SelectedKey;
            return sGrid.SelectedKey != long.MinValue && i >= 0 && i < sItems.Count ? sItems[i] : null;
        }

        void LoadStartup()
        {
            sItems = StartupManager.Load();
            startupLoaded = true;
            sGrid.SelectedKey = long.MinValue;
            sGrid.RowCount = sItems.Count;
        }

        void SetStartup(bool on)
        {
            var it = SelectedStartup();
            if (it == null) { Msg("Select a startup app first."); return; }
            if (it.Enabled == on) return;
            string err = StartupManager.SetEnabled(it, on);
            if (err != null) Msg(err);
            else AddLog((on ? "Enabled" : "Disabled") + " startup app " + it.Name);
            sGrid.Invalidate();
        }

        // ------------------------------------------------------------------ watchdog

        Panel BuildWatchdog()
        {
            var page = new Panel();
            page.BackColor = Theme.Bg;

            var bar = Theme.MakeToolbar();
            dogEnable = Theme.MakeCheck("Watchdog enabled", settings.WatchdogEnabled);
            dogEnable.Margin = new Padding(0, Theme.S(5), Theme.S(16), 0);
            dogEnable.CheckedChanged += delegate { settings.WatchdogEnabled = dogEnable.Checked; dog.Reset(); settings.Save(); UpdateStatus(); };
            bar.Controls.Add(dogEnable);
            bar.Controls.Add(Theme.MakeButton("Add rule...", delegate { AddRule("*"); }));
            bar.Controls.Add(Theme.MakeButton("Pause / resume rule", delegate
            {
                int i = SelectedRule();
                if (i < 0) return;
                settings.Rules[i].Enabled = !settings.Rules[i].Enabled;
                dog.Reset(); settings.Save(); rGrid.Invalidate();
            }));
            bar.Controls.Add(Theme.MakeButton("Remove rule", delegate
            {
                int i = SelectedRule();
                if (i < 0) return;
                settings.Rules.RemoveAt(i);
                dog.Reset(); settings.Save();
                rGrid.SelectedKey = long.MinValue;
                rGrid.RowCount = settings.Rules.Count;
            }, true));
            bar.Controls.Add(Theme.MakeButton("Clear log", delegate { logRows.Clear(); lGrid.RowCount = 0; }));

            var help = new Label();
            help.Dock = DockStyle.Top;
            help.Height = Theme.S(40);
            help.ForeColor = Theme.Dim;
            help.Padding = new Padding(Theme.S(12), Theme.S(2), Theme.S(12), 0);
            help.Text = "Rules watch processes automatically, even when Tenssort Monitor is in the tray. Example: kill \"chrome\" if it uses more than 4000 MB for 30 s, "
                + "or notify when any process (*) uses more than 90% CPU for 20 s. Important Windows processes are never killed by rules.";

            rGrid = new DarkGrid();
            rGrid.Dock = DockStyle.Top;
            rGrid.Height = Theme.S(200);
            rGrid.Columns.Add(new GridColumn("Process", 160, false));
            rGrid.Columns.Add(new GridColumn("Condition", 260, false));
            rGrid.Columns.Add(new GridColumn("Action", 150, false));
            rGrid.Columns.Add(new GridColumn("State", 90, false));
            rGrid.EmptyText = "No rules yet. Click \"Add rule...\" to create one.";
            rGrid.GetKey = delegate(int r) { return r; };
            rGrid.GetText = delegate(int r, int c)
            {
                if (r >= settings.Rules.Count) return "";
                var rule = settings.Rules[r];
                switch (c)
                {
                    case 0: return rule.Pattern;
                    case 1: return rule.Condition;
                    case 2: return rule.ActionText;
                    default: return rule.Enabled ? "Active" : "Paused";
                }
            };
            rGrid.GetRowColor = delegate(int r) { return r < settings.Rules.Count && !settings.Rules[r].Enabled ? Theme.Dim : Theme.Text; };
            rGrid.RowCount = settings.Rules.Count;

            var logTitle = new Label();
            logTitle.Dock = DockStyle.Top;
            logTitle.Height = Theme.S(34);
            logTitle.Text = "Activity log";
            logTitle.Font = Theme.Header;
            logTitle.ForeColor = Theme.Text;
            logTitle.TextAlign = ContentAlignment.BottomLeft;
            logTitle.Padding = new Padding(Theme.S(10), 0, 0, Theme.S(4));

            lGrid = new DarkGrid();
            lGrid.Dock = DockStyle.Fill;
            lGrid.Columns.Add(new GridColumn("Event", 300, false));
            lGrid.Columns.Add(new GridColumn("Time", 90, false));
            lGrid.EmptyText = "Nothing has happened yet";
            lGrid.GetKey = delegate(int r) { return r; };
            lGrid.GetText = delegate(int r, int c) { return r < logRows.Count ? logRows[r][c == 0 ? 1 : 0] : ""; };

            page.Controls.Add(lGrid);
            page.Controls.Add(logTitle);
            page.Controls.Add(rGrid);
            page.Controls.Add(help);
            page.Controls.Add(bar);
            return page;
        }

        int SelectedRule()
        {
            int i = (int)rGrid.SelectedKey;
            if (rGrid.SelectedKey == long.MinValue || i < 0 || i >= settings.Rules.Count) { Msg("Select a rule first."); return -1; }
            return i;
        }

        void AddRule(string preset)
        {
            using (var d = new RuleDialog(preset))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Result == null) return;
                settings.Rules.Add(d.Result);
                settings.Save();
                dog.Reset();
                rGrid.RowCount = settings.Rules.Count;
                AddLog("Added rule: " + d.Result.Pattern + " - " + d.Result.Condition + " -> " + d.Result.ActionText);
                if (nav.Selected != 3) nav.SelectItem(3);
            }
        }

        void AddLog(string text)
        {
            logRows.Insert(0, new[] { DateTime.Now.ToString("HH:mm:ss"), text });
            if (logRows.Count > 300) logRows.RemoveAt(logRows.Count - 1);
            if (lGrid != null) lGrid.RowCount = logRows.Count;
        }

        void OnRuleTriggered(Rule r, ProcInfo p, double v)
        {
            string desc = p.Name + " (PID " + p.Pid + ") " + r.Describe(v);
            bool protect = ProcessActions.IsCritical(p.Name);
            string err;
            switch (r.Action)
            {
                case RuleAction.Kill:
                    if (protect) { AddLog("Watchdog skipped protected process: " + desc); break; }
                    err = ProcessActions.Kill(p.Pid);
                    AddLog(err == null ? "Watchdog killed " + desc : "Watchdog could not kill " + p.Name + ": " + err);
                    tray.ShowBalloonTip(5000, "Tenssort Monitor watchdog", (err == null ? "Killed " : "Could not kill ") + desc, err == null ? ToolTipIcon.Warning : ToolTipIcon.Error);
                    break;
                case RuleAction.LowerPriority:
                    if (protect) { AddLog("Watchdog skipped protected process: " + desc); break; }
                    err = ProcessActions.SetPriority(p.Pid, ProcessPriorityClass.Idle);
                    AddLog(err == null ? "Watchdog lowered priority: " + desc : "Watchdog could not lower priority of " + p.Name + ": " + err);
                    break;
                default:
                    AddLog("Alert: " + desc);
                    tray.ShowBalloonTip(5000, "Tenssort Monitor alert", desc, ToolTipIcon.Warning);
                    break;
            }
        }

        // ------------------------------------------------------------------ settings

        Panel BuildSettings()
        {
            var page = new Panel();
            page.BackColor = Theme.Bg;
            var flow = new FlowLayoutPanel();
            flow.Dock = DockStyle.Fill;
            flow.FlowDirection = FlowDirection.TopDown;
            flow.WrapContents = false;
            flow.AutoScroll = true;
            flow.Padding = new Padding(Theme.S(28), Theme.S(18), Theme.S(28), Theme.S(18));
            flow.HandleCreated += delegate { Native.SetWindowTheme(flow.Handle, "DarkMode_Explorer", null); };

            flow.Controls.Add(SectionLabel("General"));

            var row = new FlowLayoutPanel();
            row.AutoSize = true;
            row.WrapContents = false;
            row.Margin = new Padding(0, Theme.S(4), 0, Theme.S(6));
            var lbl = new Label();
            lbl.Text = "Update every";
            lbl.AutoSize = true;
            lbl.ForeColor = Theme.Text;
            lbl.Margin = new Padding(0, Theme.S(5), Theme.S(8), 0);
            var combo = new ComboBox();
            Theme.StyleInput(combo);
            combo.Width = Theme.S(140);
            int[] values = { 500, 1000, 2000, 5000 };
            combo.Items.AddRange(new object[] { "0.5 seconds", "1 second", "2 seconds", "5 seconds (lowest overhead)" });
            int sel = Array.IndexOf(values, settings.IntervalMs);
            combo.SelectedIndex = sel >= 0 ? sel : 1;
            combo.SelectedIndexChanged += delegate
            {
                settings.IntervalMs = values[combo.SelectedIndex];
                timer.Interval = settings.IntervalMs;
                settings.Save();
            };
            row.Controls.Add(lbl);
            row.Controls.Add(combo);
            flow.Controls.Add(row);

            var chkStart = Theme.MakeCheck("Start with Windows (in the tray)", StartupManager.IsAutoStart());
            chkStart.CheckedChanged += delegate { StartupManager.SetAutoStart(chkStart.Checked, Application.ExecutablePath); };
            flow.Controls.Add(chkStart);

            var chkTray = Theme.MakeCheck("Closing the window keeps Tenssort Monitor running in the tray", settings.CloseToTray);
            chkTray.CheckedChanged += delegate { settings.CloseToTray = chkTray.Checked; settings.Save(); };
            flow.Controls.Add(chkTray);

            var chkTop = Theme.MakeCheck("Keep the main window always on top", settings.AlwaysOnTop);
            chkTop.CheckedChanged += delegate { settings.AlwaysOnTop = chkTop.Checked; TopMost = chkTop.Checked; settings.Save(); };
            flow.Controls.Add(chkTop);

            flow.Controls.Add(SectionLabel("Mini monitor"));
            chkMini = Theme.MakeCheck("Show the always-on-top mini monitor  (Ctrl+M)", settings.OverlayOn);
            chkMini.CheckedChanged += delegate { if (chkMini.Checked != MiniVisible) SetMini(chkMini.Checked); };
            flow.Controls.Add(chkMini);
            flow.Controls.Add(TextLabel("A small floating panel with CPU, GPU, RAM, GPU memory, disk and network that stays above all windows. "
                + "Drag it anywhere. Right-click it for vertical/horizontal layout, opacity and lock position. Double-click it to open the main window."));

            var chkConfirm = Theme.MakeCheck("Ask before ending a task", settings.ConfirmKill);
            chkConfirm.CheckedChanged += delegate { settings.ConfirmKill = chkConfirm.Checked; settings.Save(); };
            flow.Controls.Add(chkConfirm);

            flow.Controls.Add(SectionLabel("Permissions"));
            flow.Controls.Add(TextLabel(isAdmin
                ? "Tenssort Monitor is running as administrator: it can end and inspect all processes."
                : "Tenssort Monitor is running with normal rights. Some system and other-user processes can't be ended or inspected."));
            if (!isAdmin)
            {
                var b = Theme.MakeButton("Restart as administrator", delegate { RestartAsAdmin(); });
                b.Margin = new Padding(0, Theme.S(6), 0, 0);
                flow.Controls.Add(b);
            }

            flow.Controls.Add(SectionLabel("Memory"));
            flow.Controls.Add(TextLabel("Tenssort Monitor reads data straight from Windows (no WMI, no background services) and frees its memory when hidden.\n"
                + "Its own RAM use is shown in the bottom status bar."));
            var trim = Theme.MakeButton("Free Tenssort Monitor memory now", delegate { TrimMemory(); Tick(); });
            trim.Margin = new Padding(0, Theme.S(6), 0, 0);
            flow.Controls.Add(trim);

            flow.Controls.Add(SectionLabel("Shortcuts"));
            flow.Controls.Add(TextLabel("Ctrl+F  search processes      Ctrl+M  mini monitor      Delete  kill selected process      F5  refresh      Double-click  open file location"));

            flow.Controls.Add(SectionLabel("About"));
            flow.Controls.Add(TextLabel("Tenssort Monitor 1.1 - lightweight system monitor and task manager.\nSettings file: %APPDATA%\\TenssortMonitor\\settings.ini"));

            page.Controls.Add(flow);
            return page;
        }

        static Label SectionLabel(string text)
        {
            var l = new Label();
            l.Text = text;
            l.Font = Theme.Header;
            l.ForeColor = Theme.Accent;
            l.AutoSize = true;
            l.Margin = new Padding(0, Theme.S(16), 0, Theme.S(4));
            return l;
        }

        static Label TextLabel(string text)
        {
            var l = new Label();
            l.Text = text;
            l.ForeColor = Theme.Dim;
            l.AutoSize = true;
            l.MaximumSize = new Size(Theme.S(820), 0);
            l.Margin = new Padding(0, Theme.S(2), 0, Theme.S(2));
            return l;
        }

        void RestartAsAdmin()
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, "--restart");
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                Process.Start(psi);
                ExitApp();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // User cancelled the UAC prompt.
            }
        }
    }

    class RuleDialog : Form
    {
        public Rule Result;
        readonly TextBox name = new TextBox();
        readonly ComboBox metric = new ComboBox(), action = new ComboBox();
        readonly NumericUpDown threshold = new NumericUpDown(), seconds = new NumericUpDown();

        public RuleDialog(string preset)
        {
            Text = "Add watchdog rule";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Font;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var t = new TableLayoutPanel();
            t.ColumnCount = 2;
            t.AutoSize = true;
            t.Padding = new Padding(Theme.S(16));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.S(230)));

            name.Text = preset;
            metric.Items.AddRange(new object[] { "CPU usage (%)", "Memory (MB)", "GPU usage (%)" });
            action.Items.AddRange(new object[] { "Notify me", "Set low priority", "Kill process" });
            threshold.Maximum = 1000000; threshold.Minimum = 1; threshold.Value = 80;
            seconds.Maximum = 86400; seconds.Minimum = 1; seconds.Value = 10;
            foreach (Control c in new Control[] { name, metric, action, threshold, seconds }) { Theme.StyleInput(c); c.Dock = DockStyle.Fill; c.Margin = new Padding(0, Theme.S(4), 0, Theme.S(4)); }
            metric.SelectedIndex = 0;
            action.SelectedIndex = 0;
            metric.SelectedIndexChanged += delegate { threshold.Value = metric.SelectedIndex == 1 ? 2000 : 80; };

            Row(t, "Process name  (* and ? allowed)", name);
            Row(t, "Watch", metric);
            Row(t, "When above", threshold);
            Row(t, "For at least (seconds)", seconds);
            Row(t, "Then", action);

            var buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.AutoSize = true;
            buttons.Dock = DockStyle.Fill;
            buttons.Margin = new Padding(0, Theme.S(12), 0, 0);
            var ok = Theme.MakeButton("Add rule", delegate { Accept(); });
            var cancel = Theme.MakeButton("Cancel", delegate { DialogResult = DialogResult.Cancel; });
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            t.Controls.Add(buttons, 0, 5);
            t.SetColumnSpan(buttons, 2);

            Controls.Add(t);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        static void Row(TableLayoutPanel t, string label, Control c)
        {
            var l = new Label();
            l.Text = label;
            l.AutoSize = true;
            l.ForeColor = Theme.Dim;
            l.Anchor = AnchorStyles.Left;
            l.Margin = new Padding(0, Theme.S(4), Theme.S(12), Theme.S(4));
            t.Controls.Add(l);
            t.Controls.Add(c);
        }

        void Accept()
        {
            string n = name.Text.Trim();
            if (n.Length == 0) { MessageBox.Show(this, "Enter a process name, or * for all processes.", "TenssortMonitor"); return; }
            var r = new Rule();
            r.Pattern = n;
            r.Metric = (Metric)metric.SelectedIndex;
            r.Threshold = (double)threshold.Value;
            r.Seconds = (int)seconds.Value;
            r.Action = action.SelectedIndex == 2 ? RuleAction.Kill : action.SelectedIndex == 1 ? RuleAction.LowerPriority : RuleAction.Notify;
            if (r.Action == RuleAction.Kill && (n == "*" || n == "*.exe") &&
                MessageBox.Show(this, "This rule will kill ANY process that crosses the limit. Are you sure?", "Tenssort Monitor",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            Result = r;
            DialogResult = DialogResult.OK;
        }
    }
}
