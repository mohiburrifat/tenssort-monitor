using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TenssortMonitor
{
    static class Theme
    {
        public static float Scale = 1f;
        public static int S(int v) { return (int)Math.Round(v * Scale); }

        public static readonly Color Bg = Color.FromArgb(17, 17, 21);
        public static readonly Color Panel = Color.FromArgb(27, 27, 33);
        public static readonly Color PanelAlt = Color.FromArgb(31, 31, 38);
        public static readonly Color Panel2 = Color.FromArgb(40, 40, 49);
        public static readonly Color Hover = Color.FromArgb(54, 54, 66);
        public static readonly Color Border = Color.FromArgb(52, 52, 64);
        public static readonly Color Selection = Color.FromArgb(36, 72, 116);
        public static readonly Color Text = Color.FromArgb(232, 232, 238);
        public static readonly Color Dim = Color.FromArgb(145, 145, 160);
        public static readonly Color Accent = Color.FromArgb(64, 170, 255);
        public static readonly Color Danger = Color.FromArgb(150, 40, 46);
        public static readonly Color DangerHover = Color.FromArgb(185, 52, 58);

        public static readonly Color Cpu = Color.FromArgb(64, 170, 255);
        public static readonly Color Mem = Color.FromArgb(176, 120, 255);
        public static readonly Color Gpu = Color.FromArgb(70, 210, 130);
        public static readonly Color Disk = Color.FromArgb(255, 176, 50);
        public static readonly Color Disk2 = Color.FromArgb(255, 120, 60);
        public static readonly Color Net = Color.FromArgb(255, 96, 140);
        public static readonly Color Net2 = Color.FromArgb(120, 200, 255);
        public static readonly Color Vram = Color.FromArgb(50, 205, 205);

        public static readonly Font Font = new Font("Segoe UI", 9f);
        public static readonly Font Small = new Font("Segoe UI", 8.25f);
        public static readonly Font Bold = new Font("Segoe UI Semibold", 9f);
        public static readonly Font Title = new Font("Segoe UI Semibold", 9.5f);
        public static readonly Font Header = new Font("Segoe UI Semibold", 11f);
        public static readonly Font Big = new Font("Segoe UI Light", 20f);
        public static readonly Font Logo = new Font("Segoe UI Semibold", 12f);
        public static readonly Font LogoLight = new Font("Segoe UI Light", 12f);
        public static readonly Font OverlayValue = new Font("Segoe UI Semibold", 10f);
        public static readonly Font OverlayLabel = new Font("Segoe UI", 7.5f);

        // The logo is embedded in the exe; scaled copies are cached so painting never re-scales it.
        static Image logo;
        static readonly System.Collections.Generic.Dictionary<int, Image> logoCache = new System.Collections.Generic.Dictionary<int, Image>();

        public static Image LogoAt(int size)
        {
            Image img;
            if (logoCache.TryGetValue(size, out img)) return img;
            try
            {
                if (logo == null)
                {
                    var s = typeof(Theme).Assembly.GetManifestResourceStream("TenssortMonitor.logo.png");
                    if (s == null) return null;
                    logo = Image.FromStream(s);
                }
                var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(logo, 0, 0, size, size);
                }
                logoCache[size] = bmp;
                return bmp;
            }
            catch { return null; }
        }

        public static GraphicsPath RoundRect(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Button MakeButton(string text, EventHandler click)
        {
            return MakeButton(text, click, false);
        }

        public static Button MakeButton(string text, EventHandler click, bool danger)
        {
            var b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = danger ? DangerHover : Border;
            b.FlatAppearance.MouseOverBackColor = danger ? DangerHover : Hover;
            b.FlatAppearance.MouseDownBackColor = danger ? Danger : Selection;
            b.BackColor = danger ? Danger : Panel2;
            b.ForeColor = Text;
            b.UseVisualStyleBackColor = false;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(S(8), S(2), S(8), S(2));
            b.Margin = new Padding(0, 0, S(6), 0);
            b.Cursor = Cursors.Hand;
            if (click != null) b.Click += click;
            return b;
        }

        public static FlowLayoutPanel MakeToolbar()
        {
            var f = new FlowLayoutPanel();
            f.Dock = DockStyle.Top;
            f.Height = S(46);
            f.Padding = new Padding(S(10), S(8), S(10), S(4));
            f.WrapContents = false;
            f.BackColor = Bg;
            return f;
        }

        public static void StyleInput(Control c)
        {
            c.BackColor = Panel2;
            c.ForeColor = Text;
            var tb = c as TextBox;
            if (tb != null) tb.BorderStyle = BorderStyle.FixedSingle;
            var nud = c as NumericUpDown;
            if (nud != null) nud.BorderStyle = BorderStyle.FixedSingle;
            var cb = c as ComboBox;
            if (cb != null) { cb.FlatStyle = FlatStyle.Flat; cb.DropDownStyle = ComboBoxStyle.DropDownList; }
        }

        public static CheckBox MakeCheck(string text, bool value)
        {
            var c = new CheckBox();
            c.Text = text;
            c.Checked = value;
            c.AutoSize = true;
            c.ForeColor = Text;
            c.BackColor = Bg;
            c.FlatStyle = FlatStyle.Flat;
            c.FlatAppearance.BorderColor = Dim;
            c.FlatAppearance.CheckedBackColor = Accent;
            c.Margin = new Padding(0, S(4), 0, S(4));
            c.Cursor = Cursors.Hand;
            return c;
        }
    }

    class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Panel; } }
        public override Color MenuBorder { get { return Theme.Border; } }
        public override Color MenuItemBorder { get { return Theme.Hover; } }
        public override Color MenuItemSelected { get { return Theme.Hover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.Hover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.Hover; } }
        public override Color MenuItemPressedGradientBegin { get { return Theme.Panel2; } }
        public override Color MenuItemPressedGradientEnd { get { return Theme.Panel2; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Panel; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Panel; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Panel; } }
        public override Color SeparatorDark { get { return Theme.Border; } }
        public override Color SeparatorLight { get { return Theme.Border; } }
        public override Color CheckBackground { get { return Theme.Selection; } }
        public override Color CheckSelectedBackground { get { return Theme.Selection; } }
    }

    class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Dim;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Text;
            base.OnRenderArrow(e);
        }
    }

    static class Fmt
    {
        public static string Bytes(double b)
        {
            if (b < 1024) return b.ToString("0") + " B";
            b /= 1024;
            if (b < 1024) return b.ToString("0") + " KB";
            b /= 1024;
            if (b < 1024) return b.ToString(b < 10 ? "0.0" : "0") + " MB";
            b /= 1024;
            return b.ToString(b < 100 ? "0.0" : "0") + " GB";
        }

        public static string Rate(double b) { return Bytes(b) + "/s"; }

        public static string Pct(double v) { return v.ToString("0") + "%"; }

        public static string Count(long n)
        {
            if (n >= 1000000) return (n / 1e6).ToString("0.0") + "M";
            if (n >= 10000) return (n / 1000.0).ToString("0.#") + "k";
            return n.ToString("N0");
        }

        public static string Uptime(ulong ms)
        {
            var t = TimeSpan.FromMilliseconds(ms);
            if (t.Days > 0) return t.Days + "d " + t.Hours + "h " + t.Minutes + "m";
            return t.Hours + "h " + t.Minutes + "m";
        }

        public static string Priority(int p)
        {
            if (p <= 0) return "-";
            if (p <= 4) return "Low";
            if (p <= 6) return "Below normal";
            if (p <= 8) return "Normal";
            if (p <= 10) return "Above normal";
            if (p <= 15) return "High";
            return "Realtime";
        }
    }
}
