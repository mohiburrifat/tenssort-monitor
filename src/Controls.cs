using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TenssortMonitor
{
    // A self-painted card: title, big value, two detail lines, optional per-core bars, and a 60-sample graph.
    class GraphCard : Control
    {
        const int N = 60;
        readonly float[] a = new float[N], b = new float[N];
        readonly PointF[] line = new PointF[N];
        readonly PointF[] poly = new PointF[N + 2];
        int head, count;

        public string Title = "", Value = "", Line1 = "", Line2 = "";
        public Color Accent = Theme.Accent, Accent2 = Theme.Accent;
        public bool Percent = true, Two;
        public double[] Bars;
        public Func<double, string> Format = Fmt.Rate;
        public float MinScale = 100 * 1024;

        public GraphCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public void Push(double v1) { Push(v1, 0); }

        public void Push(double v1, double v2)
        {
            a[head] = (float)v1;
            b[head] = (float)v2;
            head = (head + 1) % N;
            if (count < N) count++;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            r.Inflate(-Theme.S(5), -Theme.S(5));
            if (r.Width < 20 || r.Height < 20) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(r, Theme.S(8)))
            using (var bg = new SolidBrush(Theme.Panel))
            using (var pen = new Pen(Theme.Border))
            {
                g.FillPath(bg, path);
                g.DrawPath(pen, path);
            }

            int pad = Theme.S(14);
            int x = r.X + pad, w = r.Width - pad * 2;
            int y = r.Y + Theme.S(10);
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;

            TextRenderer.DrawText(g, Title, Theme.Title, new Rectangle(x, y + Theme.S(8), w / 2, Theme.S(22)), Theme.Dim, flags | TextFormatFlags.Left);
            TextRenderer.DrawText(g, Value, Theme.Big, new Rectangle(x + w / 3, y, w - w / 3, Theme.S(38)), Accent, flags | TextFormatFlags.Right);
            y += Theme.S(42);

            int lx = x;
            if (Two)
            {
                using (var b1 = new SolidBrush(Accent)) g.FillRectangle(b1, x, y + Theme.S(5), Theme.S(8), Theme.S(8));
                using (var b2 = new SolidBrush(Accent2)) g.FillRectangle(b2, x, y + Theme.S(23), Theme.S(8), Theme.S(8));
                lx += Theme.S(14);
            }
            TextRenderer.DrawText(g, Line1, Theme.Font, new Rectangle(lx, y, x + w - lx, Theme.S(18)), Theme.Text, flags);
            TextRenderer.DrawText(g, Line2, Theme.Font, new Rectangle(lx, y + Theme.S(18), x + w - lx, Theme.S(18)), Theme.Dim, flags);
            y += Theme.S(44);

            if (Bars != null && Bars.Length > 0 && r.Bottom - y > Theme.S(90))
            {
                int bh = Theme.S(26);
                int n = Bars.Length;
                float gap = n > 32 ? 1 : Theme.S(3);
                float bw = (w - gap * (n - 1)) / n;
                using (var back = new SolidBrush(Theme.Panel2))
                using (var fill = new SolidBrush(Accent))
                {
                    for (int i = 0; i < n; i++)
                    {
                        float bx = x + i * (bw + gap);
                        g.FillRectangle(back, bx, y, bw, bh);
                        float fh = (float)(Bars[i] / 100.0 * bh);
                        if (fh > 0.5f) g.FillRectangle(fill, bx, y + bh - fh, bw, fh);
                    }
                }
                y += bh + Theme.S(10);
            }

            var gr = new Rectangle(x, y, w, r.Bottom - pad - y);
            if (gr.Height < Theme.S(16)) return;

            using (var gb = new SolidBrush(Color.FromArgb(22, 22, 28))) g.FillRectangle(gb, gr);
            using (var grid = new Pen(Color.FromArgb(40, 40, 50)))
            {
                for (int i = 1; i < 4; i++)
                {
                    int gy = gr.Y + gr.Height * i / 4;
                    g.DrawLine(grid, gr.X, gy, gr.Right, gy);
                }
                g.DrawRectangle(grid, gr);
            }

            float max = 100;
            if (!Percent)
            {
                max = MinScale;
                for (int i = 0; i < N; i++)
                {
                    if (a[i] > max) max = a[i];
                    if (Two && b[i] > max) max = b[i];
                }
                max *= 1.15f;
            }
            if (count >= 2)
            {
                if (Two) DrawSeries(g, b, gr, max, Accent2);
                DrawSeries(g, a, gr, max, Accent);
            }

            string scale = Percent ? "100%" : Format(max);
            TextRenderer.DrawText(g, scale, Theme.Small, new Point(gr.X + Theme.S(4), gr.Y + Theme.S(3)), Theme.Dim);
        }

        // Draws only the samples collected so far, right-aligned, so the graph never shows a fake jump from zero.
        void DrawSeries(Graphics g, float[] s, Rectangle gr, float max, Color c)
        {
            int skip = N - count;
            for (int i = skip; i < N; i++)
            {
                float v = s[(head + i) % N];
                if (v < 0) v = 0;
                if (v > max) v = max;
                float px = gr.X + gr.Width * (float)i / (N - 1);
                float py = gr.Bottom - (v / max) * (gr.Height - 1);
                line[i] = new PointF(px, py);
                poly[i + 1] = line[i];
            }
            for (int i = 0; i < skip; i++) { line[i] = line[skip]; poly[i + 1] = line[skip]; }
            poly[0] = new PointF(line[skip].X, gr.Bottom);
            poly[N + 1] = new PointF(gr.Right, gr.Bottom);
            using (var br = new SolidBrush(Color.FromArgb(48, c))) g.FillPolygon(br, poly);
            using (var pen = new Pen(c, Math.Max(1.5f, Theme.Scale * 1.5f))) g.DrawLines(pen, line);
        }
    }

    class NavBar : Control
    {
        readonly string[] items;
        readonly Rectangle[] rects;
        int hover = -1;
        public int Selected;
        public event Action<int> SelectedChanged;

        public NavBar(string[] items)
        {
            this.items = items;
            rects = new Rectangle[items.Length];
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Panel);
            var vc = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            int x = Theme.S(14);
            int ls = Theme.S(26);
            Image logo = Theme.LogoAt(ls);
            if (logo != null) g.DrawImage(logo, x, (Height - ls) / 2, ls, ls);
            x += ls + Theme.S(8);
            int tw = TextRenderer.MeasureText("Tenssort", Theme.Logo).Width;
            TextRenderer.DrawText(g, "Tenssort", Theme.Logo, new Rectangle(x, 0, tw + Theme.S(4), Height), Theme.Text, vc | TextFormatFlags.Left | TextFormatFlags.NoPadding);
            x += tw;
            int mw = TextRenderer.MeasureText("Monitor", Theme.LogoLight).Width;
            TextRenderer.DrawText(g, "Monitor", Theme.LogoLight, new Rectangle(x, 0, mw + Theme.S(4), Height), Theme.Accent, vc | TextFormatFlags.Left | TextFormatFlags.NoPadding);
            x += mw + Theme.S(22);

            // "Mini monitor" toggle on the right edge.
            if (ActionText != null)
            {
                int aw = TextRenderer.MeasureText(ActionText, Theme.Bold).Width + Theme.S(46);
                int ah = Theme.S(30);
                actionRect = new Rectangle(Width - aw - Theme.S(12), (Height - ah) / 2, aw, ah);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color fill = ActionActive ? Theme.Selection : (hover == -2 ? Theme.Hover : Theme.Panel2);
                using (var path = Theme.RoundRect(actionRect, ah / 2))
                using (var b = new SolidBrush(fill))
                using (var p = new Pen(ActionActive ? Theme.Accent : Theme.Border))
                {
                    g.FillPath(b, path);
                    g.DrawPath(p, path);
                }
                int dot = Theme.S(8);
                using (var db = new SolidBrush(ActionActive ? Color.FromArgb(70, 220, 130) : Theme.Dim))
                    g.FillEllipse(db, actionRect.X + Theme.S(14), actionRect.Y + (ah - dot) / 2, dot, dot);
                g.SmoothingMode = SmoothingMode.Default;
                TextRenderer.DrawText(g, ActionText, Theme.Bold, new Rectangle(actionRect.X + Theme.S(28), actionRect.Y, aw - Theme.S(34), ah), Theme.Text, vc | TextFormatFlags.Left);
            }

            for (int i = 0; i < items.Length; i++)
            {
                int w = TextRenderer.MeasureText(items[i], Theme.Bold).Width + Theme.S(26);
                rects[i] = new Rectangle(x, 0, w, Height);
                if (i == hover && i != Selected)
                    using (var hb = new SolidBrush(Theme.Panel2)) g.FillRectangle(hb, rects[i]);
                Color c = (i == Selected || i == hover) ? Theme.Text : Theme.Dim;
                TextRenderer.DrawText(g, items[i], Theme.Bold, rects[i], c, vc | TextFormatFlags.HorizontalCenter);
                if (i == Selected)
                    using (var ab = new SolidBrush(Theme.Accent)) g.FillRectangle(ab, x + Theme.S(10), Height - Theme.S(3), w - Theme.S(20), Theme.S(3));
                x += w;
            }
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }

        public string ActionText;
        public bool ActionActive;
        public event EventHandler ActionClicked;
        Rectangle actionRect;

        int Hit(Point p)
        {
            if (ActionText != null && actionRect.Contains(p)) return -2;
            for (int i = 0; i < rects.Length; i++) if (rects[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != hover) { hover = h; Cursor = h != -1 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hover != -1) { hover = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h >= 0) SelectItem(h);
            else if (h == -2 && ActionClicked != null) ActionClicked(this, EventArgs.Empty);
        }

        public void SelectItem(int i)
        {
            if (i == Selected) return;
            Selected = i;
            Invalidate();
            if (SelectedChanged != null) SelectedChanged(i);
        }
    }

    class GridColumn
    {
        public string Title;
        public int Width;
        public bool Right;
        public GridColumn(string title, int width, bool right) { Title = title; Width = width; Right = right; }
    }

    // A lightweight virtual grid. It stores no row data: it asks for cell text only for visible rows.
    class DarkGrid : Control
    {
        public readonly List<GridColumn> Columns = new List<GridColumn>();
        public Func<int, int, string> GetText;
        public Func<int, int, double> GetHeat;
        public Func<int, long> GetKey;
        public Func<int, Color> GetRowColor;
        public string EmptyText;
        public int SortColumn = -1;
        public bool SortDesc;
        public long SelectedKey = long.MinValue;
        public event Action<int> HeaderClicked;
        public event EventHandler SelectionChanged, RowActivated, DeletePressed;

        readonly VScrollBar vs = new VScrollBar();
        readonly int rowH, headH;
        int rowCount;
        int[] widths = new int[0];
        const TextFormatFlags TF = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

        public DarkGrid()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            rowH = Theme.S(24);
            headH = Theme.S(30);
            vs.Dock = DockStyle.Right;
            vs.ValueChanged += delegate { Invalidate(); };
            Controls.Add(vs);
            BackColor = Theme.Panel;
            Font = Theme.Font;
            TabStop = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { Native.SetWindowTheme(vs.Handle, "DarkMode_Explorer", null); } catch { }
        }

        public int RowCount
        {
            get { return rowCount; }
            set { rowCount = value; UpdateScroll(); Invalidate(); }
        }

        int VisibleRows { get { return Math.Max(1, (ClientSize.Height - headH) / rowH); } }

        void UpdateScroll()
        {
            int vis = VisibleRows;
            if (rowCount > vis)
            {
                vs.Maximum = rowCount - 1;
                vs.LargeChange = vis;
                vs.SmallChange = 1;
                if (vs.Value > rowCount - vis) vs.Value = rowCount - vis;
                vs.Enabled = true;
            }
            else
            {
                vs.Value = 0;
                vs.Maximum = 0;
                vs.LargeChange = 1;
                vs.Enabled = false;
            }
        }

        void LayoutCols()
        {
            int n = Columns.Count;
            if (widths.Length != n) widths = new int[n];
            int avail = ClientSize.Width - vs.Width;
            int fixedSum = 0;
            for (int i = 1; i < n; i++) { widths[i] = Theme.S(Columns[i].Width); fixedSum += widths[i]; }
            if (n > 0) widths[0] = Math.Max(Theme.S(Columns[0].Width), avail - fixedSum);
        }

        public int SelectedIndex
        {
            get
            {
                if (SelectedKey == long.MinValue || GetKey == null) return -1;
                for (int i = 0; i < rowCount; i++) if (GetKey(i) == SelectedKey) return i;
                return -1;
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateScroll();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            LayoutCols();
            int w = ClientSize.Width - vs.Width;
            int pad = Theme.S(8);
            g.Clear(Theme.Panel);
            using (var hb = new SolidBrush(Theme.Panel2)) g.FillRectangle(hb, 0, 0, w, headH);

            int x = 0;
            using (var pen = new Pen(Theme.Border))
            {
                for (int c = 0; c < Columns.Count; c++)
                {
                    var col = Columns[c];
                    string t = col.Title;
                    if (c == SortColumn) t = col.Right ? (SortDesc ? "▾ " : "▴ ") + t : t + (SortDesc ? " ▾" : " ▴");
                    TextRenderer.DrawText(g, t, Theme.Bold, new Rectangle(x + pad, 0, widths[c] - pad * 2, headH),
                        c == SortColumn ? Theme.Text : Theme.Dim, TF | (col.Right ? TextFormatFlags.Right : TextFormatFlags.Left));
                    x += widths[c];
                    if (c < Columns.Count - 1) g.DrawLine(pen, x - 1, Theme.S(8), x - 1, headH - Theme.S(8));
                }
                g.DrawLine(pen, 0, headH - 1, w, headH - 1);
            }

            if (GetText == null) return;
            if (rowCount == 0 && !string.IsNullOrEmpty(EmptyText))
            {
                TextRenderer.DrawText(g, EmptyText, Font, new Rectangle(0, headH, w, Theme.S(60)), Theme.Dim, TF | TextFormatFlags.HorizontalCenter);
                return;
            }

            int sel = SelectedIndex;
            using (var alt = new SolidBrush(Theme.PanelAlt))
            using (var selB = new SolidBrush(Theme.Selection))
            using (var heatB = new SolidBrush(Color.Transparent))
            {
                for (int row = vs.Value, y = headH; row < rowCount && y < ClientSize.Height; row++, y += rowH)
                {
                    if (row == sel) g.FillRectangle(selB, 0, y, w, rowH);
                    else if (row % 2 == 1) g.FillRectangle(alt, 0, y, w, rowH);
                    Color fc = GetRowColor != null ? GetRowColor(row) : Theme.Text;
                    x = 0;
                    for (int c = 0; c < Columns.Count; c++)
                    {
                        if (GetHeat != null && row != sel)
                        {
                            double h = GetHeat(row, c);
                            if (h > 0.02)
                            {
                                heatB.Color = Color.FromArgb((int)(Math.Min(1.0, h) * 150), 255, 160, 0);
                                g.FillRectangle(heatB, x, y, widths[c] - 1, rowH);
                            }
                        }
                        TextRenderer.DrawText(g, GetText(row, c), Font, new Rectangle(x + pad, y, widths[c] - pad * 2, rowH), fc,
                            TF | (Columns[c].Right ? TextFormatFlags.Right : TextFormatFlags.Left));
                        x += widths[c];
                    }
                }
            }
        }

        int HitCol(int px)
        {
            int x = 0;
            for (int c = 0; c < widths.Length; c++) { x += widths[c]; if (px < x) return c; }
            return -1;
        }

        public void SelectRow(int idx)
        {
            if (idx < 0 || idx >= rowCount || GetKey == null) return;
            long k = GetKey(idx);
            bool changed = k != SelectedKey;
            SelectedKey = k;
            EnsureVisible(idx);
            Invalidate();
            if (changed && SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        void EnsureVisible(int idx)
        {
            int vis = VisibleRows;
            int max = Math.Max(0, rowCount - vis);
            int v = vs.Value;
            if (idx < v) v = idx;
            else if (idx >= v + vis) v = idx - vis + 1;
            vs.Value = Math.Max(0, Math.Min(max, v));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Y < headH)
            {
                if (e.Button == MouseButtons.Left)
                {
                    int c = HitCol(e.X);
                    if (c >= 0 && HeaderClicked != null) HeaderClicked(c);
                }
                return;
            }
            int row = vs.Value + (e.Y - headH) / rowH;
            if (row < rowCount) SelectRow(row);
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Y > headH && e.Button == MouseButtons.Left && SelectedIndex >= 0 && RowActivated != null) RowActivated(this, EventArgs.Empty);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int max = Math.Max(0, rowCount - VisibleRows);
            int v = vs.Value - Math.Sign(e.Delta) * 3;
            vs.Value = Math.Max(0, Math.Min(max, v));
        }

        protected override bool IsInputKey(Keys k)
        {
            switch (k & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End: return true;
            }
            return base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int i = SelectedIndex;
            switch (e.KeyCode)
            {
                case Keys.Up: SelectRow(Math.Max(0, i - 1)); break;
                case Keys.Down: SelectRow(Math.Min(rowCount - 1, i + 1)); break;
                case Keys.PageUp: SelectRow(Math.Max(0, i - VisibleRows)); break;
                case Keys.PageDown: SelectRow(Math.Min(rowCount - 1, i + VisibleRows)); break;
                case Keys.Home: SelectRow(0); break;
                case Keys.End: SelectRow(rowCount - 1); break;
                case Keys.Delete: if (i >= 0 && DeletePressed != null) DeletePressed(this, EventArgs.Empty); break;
                case Keys.Enter: if (i >= 0 && RowActivated != null) RowActivated(this, EventArgs.Empty); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
        }
    }
}
