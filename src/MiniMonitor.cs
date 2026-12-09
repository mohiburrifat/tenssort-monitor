using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TenssortMonitor
{
    // Small borderless always-on-top window that shows every key stat with an icon, value and bar.
    // It never takes focus (WS_EX_NOACTIVATE) and is hidden from Alt+Tab (WS_EX_TOOLWINDOW).
    class MiniMonitor : Form
    {
        enum Kind { Cpu, Gpu, Ram, Vram, Disk, Net }

        struct Row
        {
            public Kind Kind;
            public string Label, Value, Detail;
            public double Pct;
            public Color Color;
        }

        readonly Row[] rows = new Row[6];
        readonly Settings settings;
        readonly Action hideRequested, showMain;
        bool hover, hoverClose;
        Rectangle closeRect;
        double netPeak = 64 * 1024;
        int topmostTick;

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        public MiniMonitor(Settings settings, Action hideRequested, Action showMain)
        {
            this.settings = settings;
            this.hideRequested = hideRequested;
            this.showMain = showMain;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(20, 20, 26);
            Text = "Tenssort Mini Monitor";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            string[] labels = { "CPU", "GPU", "RAM", "VRAM", "DISK", "NET" };
            Color[] colors = { Theme.Cpu, Theme.Gpu, Theme.Mem, Theme.Vram, Theme.Disk, Theme.Net };
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i].Kind = (Kind)i;
                rows[i].Label = labels[i];
                rows[i].Color = colors[i];
                rows[i].Value = "-";
                rows[i].Detail = "";
            }

            ContextMenuStrip = BuildMenu();
            ApplyLayout();
            Opacity = Math.Max(0.3, Math.Min(1.0, settings.OverlayOpacity / 100.0));
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */ | 0x00000008 /* TOPMOST */;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2; // DWMWCP_ROUND (Windows 11)
            try { Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
            int dark = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
        }

        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip();
            m.Renderer = new DarkRenderer();
            var open = new ToolStripMenuItem("Open Tenssort Monitor", null, delegate { showMain(); });
            open.Font = Theme.Bold;
            m.Items.Add(open);
            m.Items.Add(new ToolStripSeparator());

            var vertical = new ToolStripMenuItem("Vertical layout", null, delegate { SetHorizontal(false); });
            var horizontal = new ToolStripMenuItem("Horizontal layout", null, delegate { SetHorizontal(true); });
            m.Items.Add(vertical);
            m.Items.Add(horizontal);

            var opacity = new ToolStripMenuItem("Opacity");
            foreach (int o in new[] { 100, 90, 80, 70, 55 })
            {
                int val = o;
                var it = new ToolStripMenuItem(o + "%", null, delegate { settings.OverlayOpacity = val; Opacity = val / 100.0; settings.Save(); });
                it.Tag = val;
                opacity.DropDownItems.Add(it);
            }
            m.Items.Add(opacity);

            var lockPos = new ToolStripMenuItem("Lock position", null, delegate { settings.OverlayLocked = !settings.OverlayLocked; settings.Save(); });
            m.Items.Add(lockPos);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Hide mini monitor", null, delegate { hideRequested(); }));

            m.Opening += delegate
            {
                vertical.Checked = !settings.OverlayHorizontal;
                horizontal.Checked = settings.OverlayHorizontal;
                lockPos.Checked = settings.OverlayLocked;
                foreach (ToolStripMenuItem it in opacity.DropDownItems) it.Checked = (int)it.Tag == settings.OverlayOpacity;
            };
            return m;
        }

        void SetHorizontal(bool h)
        {
            if (settings.OverlayHorizontal == h) return;
            settings.OverlayHorizontal = h;
            ApplyLayout();
            KeepOnScreen();
            settings.Save();
            Invalidate();
        }

        void ApplyLayout()
        {
            if (settings.OverlayHorizontal)
                ClientSize = new Size(Theme.S(40) + rows.Length * Theme.S(128), Theme.S(54));
            else
                ClientSize = new Size(Theme.S(252), Theme.S(34) + rows.Length * Theme.S(42) + Theme.S(6));
        }

        public void PlaceInitially()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (settings.OverlayX == int.MinValue)
                Location = new Point(wa.Right - Width - Theme.S(16), wa.Top + Theme.S(16));
            else
                Location = new Point(settings.OverlayX, settings.OverlayY);
            KeepOnScreen();
        }

        void KeepOnScreen()
        {
            Rectangle wa = Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2)).WorkingArea;
            int x = Math.Max(wa.Left, Math.Min(Left, wa.Right - Width));
            int y = Math.Max(wa.Top, Math.Min(Top, wa.Bottom - Height));
            if (x != Left || y != Top) Location = new Point(x, y);
        }

        // ------------------------------------------------------------------ data

        public void UpdateFrom(Collector c)
        {
            rows[0].Pct = c.CpuTotal;
            rows[0].Value = Fmt.Pct(c.CpuTotal);
            rows[0].Detail = c.CpuMhz > 0 ? (c.CpuMhz / 1000).ToString("0.00") + " GHz" : c.Cores + " cores";

            if (c.HasGpuCounters)
            {
                rows[1].Pct = c.GpuTotal;
                rows[1].Value = Fmt.Pct(c.GpuTotal);
            }
            else { rows[1].Pct = 0; rows[1].Value = "N/A"; }
            rows[1].Detail = "";

            long used = c.MemTotal - c.MemAvail;
            rows[2].Pct = c.MemTotal > 0 ? used * 100.0 / c.MemTotal : 0;
            rows[2].Value = Fmt.Pct(rows[2].Pct);
            rows[2].Detail = Gb(used) + " / " + Gb(c.MemTotal) + " GB";

            if (c.VramTotal > 0)
            {
                rows[3].Pct = Math.Min(100, c.VramUsed * 100.0 / c.VramTotal);
                rows[3].Value = Fmt.Pct(rows[3].Pct);
                rows[3].Detail = Gb(c.VramUsed) + " / " + Gb(c.VramTotal) + " GB";
            }
            else
            {
                rows[3].Pct = 0;
                rows[3].Value = Fmt.Bytes(c.VramUsed);
                rows[3].Detail = "dedicated";
            }

            rows[4].Pct = c.DiskActive;
            rows[4].Value = Fmt.Pct(c.DiskActive);
            rows[4].Detail = "R " + Compact(c.DiskRead) + "  W " + Compact(c.DiskWrite);

            double net = c.NetRecv + c.NetSend;
            netPeak = Math.Max(Math.Max(64 * 1024, netPeak * 0.97), net);
            rows[5].Pct = net * 100.0 / netPeak;
            rows[5].Value = "↓" + Compact(c.NetRecv);
            rows[5].Detail = "↑ " + Compact(c.NetSend) + "/s";

            // Some full-screen apps push themselves above other topmost windows; re-assert every few ticks.
            if (++topmostTick % 5 == 0 && IsHandleCreated)
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* NOSIZE|NOMOVE|NOACTIVATE */);

            Invalidate();
        }

        static string Gb(long b) { return (b / 1073741824.0).ToString("0.0"); }

        static string Compact(double b)
        {
            if (b < 1024) return b.ToString("0") + "B";
            if (b < 1048576) return (b / 1024).ToString("0") + "K";
            if (b < 1073741824) return (b / 1048576).ToString(b < 10485760 ? "0.0" : "0") + "M";
            return (b / 1073741824).ToString("0.0") + "G";
        }

        // ------------------------------------------------------------------ painting

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            using (var pen = new Pen(Color.FromArgb(55, 55, 70))) g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            if (settings.OverlayHorizontal) PaintHorizontal(g); else PaintVertical(g);

            closeRect = Rectangle.Empty;
            if (hover)
            {
                int cs = Theme.S(18);
                closeRect = new Rectangle(ClientSize.Width - cs - Theme.S(5), Theme.S(5), cs, cs);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(hoverClose ? Color.FromArgb(200, 60, 66) : Color.FromArgb(48, 48, 60))) g.FillEllipse(b, closeRect);
                int k = Theme.S(5);
                using (var p = new Pen(Color.White, Math.Max(1.2f, Theme.Scale * 1.2f)))
                {
                    g.DrawLine(p, closeRect.X + k, closeRect.Y + k, closeRect.Right - k, closeRect.Bottom - k);
                    g.DrawLine(p, closeRect.Right - k, closeRect.Y + k, closeRect.X + k, closeRect.Bottom - k);
                }
                g.SmoothingMode = SmoothingMode.Default;
            }
        }

        const TextFormatFlags TF = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        void PaintVertical(Graphics g)
        {
            int pad = Theme.S(12), w = ClientSize.Width;
            int ls = Theme.S(16);
            Image logo = Theme.LogoAt(ls);
            if (logo != null) g.DrawImage(logo, pad, Theme.S(9), ls, ls);
            TextRenderer.DrawText(g, "TENSSORT", Theme.OverlayLabel, new Rectangle(pad + ls + Theme.S(6), Theme.S(8), Theme.S(120), Theme.S(18)), Theme.Dim, TF);

            int y = Theme.S(34);
            int rh = Theme.S(42);
            int tx = pad + Theme.S(30);
            for (int i = 0; i < rows.Length; i++, y += rh)
            {
                Row r = rows[i];
                Icons.Draw(g, (int)r.Kind, new Rectangle(pad, y + Theme.S(4), Theme.S(20), Theme.S(20)), r.Color);
                int lw = TextRenderer.MeasureText(r.Label, Theme.Bold).Width;
                TextRenderer.DrawText(g, r.Label, Theme.Bold, new Rectangle(tx, y + Theme.S(2), lw + 2, Theme.S(22)), Theme.Text, TF);
                int vw = Theme.S(64);
                TextRenderer.DrawText(g, r.Detail, Theme.OverlayLabel, new Rectangle(tx + lw + Theme.S(6), y + Theme.S(3), w - pad - vw - (tx + lw + Theme.S(6)), Theme.S(22)), Theme.Dim, TF);
                TextRenderer.DrawText(g, r.Value, Theme.OverlayValue, new Rectangle(w - pad - vw, y + Theme.S(1), vw, Theme.S(24)), BarColor(r), TF | TextFormatFlags.Right);
                DrawBar(g, new Rectangle(tx, y + Theme.S(27), w - pad - tx, Theme.S(5)), r);
            }
        }

        void PaintHorizontal(Graphics g)
        {
            int ls = Theme.S(22);
            Image logo = Theme.LogoAt(ls);
            if (logo != null) g.DrawImage(logo, Theme.S(10), (ClientSize.Height - ls) / 2, ls, ls);
            int cw = Theme.S(128);
            int x0 = Theme.S(40);
            using (var sep = new Pen(Color.FromArgb(45, 45, 58)))
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    Row r = rows[i];
                    int x = x0 + i * cw;
                    g.DrawLine(sep, x, Theme.S(8), x, ClientSize.Height - Theme.S(8));
                    int ix = x + Theme.S(10);
                    Icons.Draw(g, (int)r.Kind, new Rectangle(ix, Theme.S(8), Theme.S(18), Theme.S(18)), r.Color);
                    TextRenderer.DrawText(g, r.Value, Theme.OverlayValue, new Rectangle(ix + Theme.S(24), Theme.S(5), cw - Theme.S(40), Theme.S(24)), BarColor(r), TF);
                    string sub = r.Detail.Length > 0 ? r.Label + "  " + r.Detail : r.Label;
                    TextRenderer.DrawText(g, sub, Theme.OverlayLabel, new Rectangle(ix, Theme.S(29), cw - Theme.S(18), Theme.S(14)), Theme.Dim, TF);
                    DrawBar(g, new Rectangle(ix, Theme.S(44), cw - Theme.S(20), Theme.S(4)), r);
                }
            }
        }

        static Color BarColor(Row r)
        {
            if (r.Kind != Kind.Net && r.Pct >= 90) return Color.FromArgb(255, 90, 90);
            if (r.Kind != Kind.Net && r.Pct >= 75) return Color.FromArgb(255, 180, 60);
            return r.Color;
        }

        static void DrawBar(Graphics g, Rectangle rc, Row r)
        {
            using (var bg = new SolidBrush(Color.FromArgb(42, 42, 54))) g.FillRectangle(bg, rc);
            int fw = (int)(rc.Width * Math.Max(0, Math.Min(100, r.Pct)) / 100.0);
            if (fw > 0)
                using (var fb = new LinearGradientBrush(new Rectangle(rc.X - 1, rc.Y, rc.Width + 2, rc.Height), Color.FromArgb(160, r.Color), BarColor(r), 0f))
                    g.FillRectangle(fb, rc.X, rc.Y, fw, rc.Height);
        }

        // ------------------------------------------------------------------ mouse

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool hc = closeRect.Contains(e.Location);
            if (!hover || hc != hoverClose) { hover = true; hoverClose = hc; Invalidate(); }
            Cursor = hc ? Cursors.Hand : (settings.OverlayLocked ? Cursors.Default : Cursors.SizeAll);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false; hoverClose = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (closeRect.Contains(e.Location)) { hideRequested(); return; }
            if (settings.OverlayLocked) return;
            ReleaseCapture();
            SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, new IntPtr(2) /* HTCAPTION */, IntPtr.Zero);
            KeepOnScreen();
            settings.OverlayX = Left;
            settings.OverlayY = Top;
            settings.Save();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !closeRect.Contains(e.Location)) showMain();
        }
    }

    // Simple vector icons drawn with GDI+, so they stay crisp at any DPI and cost no image memory.
    static class Icons
    {
        public static void Draw(Graphics g, int kind, Rectangle r, Color c)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float pw = Math.Max(1.4f, r.Width / 12f);
            using (var p = new Pen(c, pw))
            using (var b = new SolidBrush(c))
            using (var soft = new SolidBrush(Color.FromArgb(60, c)))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                float x = r.X, y = r.Y, w = r.Width, h = r.Height;
                switch (kind)
                {
                    case 0: // CPU: chip with pins
                    {
                        var body = new RectangleF(x + w * 0.22f, y + h * 0.22f, w * 0.56f, h * 0.56f);
                        g.FillRectangle(soft, body);
                        g.DrawRectangle(p, body.X, body.Y, body.Width, body.Height);
                        g.FillRectangle(b, x + w * 0.38f, y + h * 0.38f, w * 0.24f, h * 0.24f);
                        for (int i = 0; i < 3; i++)
                        {
                            float o = 0.33f + i * 0.17f;
                            g.DrawLine(p, x + w * o, y + h * 0.06f, x + w * o, y + h * 0.2f);
                            g.DrawLine(p, x + w * o, y + h * 0.8f, x + w * o, y + h * 0.94f);
                            g.DrawLine(p, x + w * 0.06f, y + h * o, x + w * 0.2f, y + h * o);
                            g.DrawLine(p, x + w * 0.8f, y + h * o, x + w * 0.94f, y + h * o);
                        }
                        break;
                    }
                    case 1: // GPU: card with fan
                    {
                        var card = new RectangleF(x + w * 0.12f, y + h * 0.26f, w * 0.8f, h * 0.48f);
                        g.FillRectangle(soft, card);
                        g.DrawRectangle(p, card.X, card.Y, card.Width, card.Height);
                        float fr = h * 0.15f, fx = x + w * 0.6f, fy = y + h * 0.5f;
                        g.DrawEllipse(p, fx - fr, fy - fr, fr * 2, fr * 2);
                        g.FillEllipse(b, fx - fr * 0.35f, fy - fr * 0.35f, fr * 0.7f, fr * 0.7f);
                        g.DrawLine(p, x + w * 0.04f, y + h * 0.18f, x + w * 0.04f, y + h * 0.86f);
                        g.DrawLine(p, x + w * 0.24f, y + h * 0.74f, x + w * 0.24f, y + h * 0.86f);
                        g.DrawLine(p, x + w * 0.36f, y + h * 0.74f, x + w * 0.36f, y + h * 0.86f);
                        break;
                    }
                    case 2: // RAM: stick with chips and contacts
                    {
                        var stick = new RectangleF(x + w * 0.06f, y + h * 0.3f, w * 0.88f, h * 0.36f);
                        g.FillRectangle(soft, stick);
                        g.DrawRectangle(p, stick.X, stick.Y, stick.Width, stick.Height);
                        for (int i = 0; i < 3; i++)
                            g.FillRectangle(b, x + w * (0.17f + i * 0.25f), y + h * 0.38f, w * 0.16f, h * 0.2f);
                        for (int i = 0; i < 5; i++)
                        {
                            float o = 0.16f + i * 0.17f;
                            g.DrawLine(p, x + w * o, y + h * 0.66f, x + w * o, y + h * 0.78f);
                        }
                        break;
                    }
                    case 3: // VRAM: stacked memory layers
                    {
                        for (int i = 2; i >= 0; i--)
                        {
                            float oy = y + h * (0.2f + i * 0.2f);
                            var pts = new[] {
                                new PointF(x + w * 0.5f, oy), new PointF(x + w * 0.92f, oy + h * 0.14f),
                                new PointF(x + w * 0.5f, oy + h * 0.28f), new PointF(x + w * 0.08f, oy + h * 0.14f) };
                            if (i == 0) g.FillPolygon(soft, pts);
                            g.DrawPolygon(p, pts);
                        }
                        break;
                    }
                    case 4: // Disk: drive with activity light
                    {
                        var drive = new RectangleF(x + w * 0.1f, y + h * 0.24f, w * 0.8f, h * 0.52f);
                        using (var path = Theme.RoundRect(Rectangle.Round(drive), Math.Max(2, (int)(w * 0.1f))))
                        {
                            g.FillPath(soft, path);
                            g.DrawPath(p, path);
                        }
                        g.DrawLine(p, x + w * 0.24f, y + h * 0.5f, x + w * 0.56f, y + h * 0.5f);
                        g.FillEllipse(b, x + w * 0.66f, y + h * 0.43f, w * 0.14f, h * 0.14f);
                        break;
                    }
                    default: // Network: down and up arrows
                    {
                        float lx = x + w * 0.32f, rx = x + w * 0.68f;
                        g.DrawLine(p, lx, y + h * 0.14f, lx, y + h * 0.84f);
                        g.DrawLines(p, new[] { new PointF(lx - w * 0.16f, y + h * 0.66f), new PointF(lx, y + h * 0.84f), new PointF(lx + w * 0.16f, y + h * 0.66f) });
                        g.DrawLine(p, rx, y + h * 0.16f, rx, y + h * 0.86f);
                        g.DrawLines(p, new[] { new PointF(rx - w * 0.16f, y + h * 0.34f), new PointF(rx, y + h * 0.16f), new PointF(rx + w * 0.16f, y + h * 0.34f) });
                        break;
                    }
                }
            }
            g.SmoothingMode = old;
        }
    }
}
