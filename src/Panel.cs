using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace PingFortnite
{
    internal sealed class PanelState
    {
        public bool Enabled = true, Busy, Locked, Opening;
        public long? Ping;              // -1: sin respuesta
        public string Title = "", Detail = "", Region = "", TargetKey = "auto";
        public Measurements Direct, Warp;
        public double?[] Hours;
        public double? Normal;
        public int Samples;
    }

    // Ventana sin bordes, al estilo del interruptor de WARP. Se dibuja completa en 380 x 590 y se escala.
    internal sealed class Panel : Form
    {
        private const int W = 380, H = 590;
        private static readonly Color Orange = Color.FromArgb(255, 102, 51), Red = Color.FromArgb(224, 36, 48);
        private static readonly Color Bar = Color.FromArgb(42, 49, 52), Ink = Color.White, Muted = Color.FromArgb(160, 166, 170);
        private static readonly Color Green = Color.FromArgb(112, 225, 151), Off = Color.FromArgb(92, 98, 102), Dark = Color.FromArgb(24, 28, 30);
        private static readonly Rectangle ToggleBox = new Rectangle(100, 148, 180, 92), RegionBox = new Rectangle(40, 408, 300, 40),
            PlayBox = new Rectangle(40, 460, 300, 44), ListBox = new Rectangle(270, 536, 44, 44), GearBox = new Rectangle(322, 536, 44, 44),
            ClockBox = new Rectangle(222, 536, 44, 44), CloseBox = new Rectangle(338, 8, 34, 34);
        private const int RowTop = 92, RowHeight = 26;

        public event Action ToggleRequested, PlayRequested, RegionRequested, SettingsRequested;
        public event Action<EpicLocation> ServerRequested;
        public DateTime HiddenAt { get; private set; }
        public Func<bool> KeepOpen = delegate { return false; };

        private readonly Timer _animation = new Timer { Interval = 15 };
        private PanelState _state = new PanelState();
        private float _knob = 1, _scale = 1;
        private bool _table, _hours;
        private Point _mouse = new Point(-1, -1);

        public Panel()
        {
            Text = "Ping Fortnite";
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            BackColor = Color.Black;
            StartPosition = FormStartPosition.Manual;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            using (Graphics g = CreateGraphics()) _scale = g.DpiX / 96f;
            ClientSize = new Size((int)(W * _scale), (int)(H * _scale));
            _animation.Tick += delegate {
                float goal = _state.Enabled ? 1 : 0;
                _knob = Math.Abs(goal - _knob) < 0.11f ? goal : _knob + (goal > _knob ? 0.1f : -0.1f);
                if (_knob == goal) _animation.Stop();
                Invalidate();
            };
        }

        public Point RegionPoint { get { return Real(RegionBox.Left, RegionBox.Bottom); } }
        public Point GearPoint { get { return Real(GearBox.Right, GearBox.Top); } }
        public bool Table { get { return _table; } set { _table = value; _hours = false; Invalidate(); } }
        public bool HoursPage { get { return _hours; } set { _hours = value; _table = false; Invalidate(); } }
        private Point Real(int x, int y) { return new Point((int)(x * _scale), (int)(y * _scale)); }

        public void UpdateState(PanelState state)
        {
            bool moved = state.Enabled != _state.Enabled;
            _state = state;
            if (moved && Visible) _animation.Start();
            else if (!_animation.Enabled || !Visible) _knob = state.Enabled ? 1 : 0;
            AccessibleName = "Ping Fortnite. " + state.Title + ". " + state.Detail;
            if (Visible) Invalidate();
        }

        public void ShowNearTray()
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
            _table = _hours = false;
            _knob = _state.Enabled ? 1 : 0;
            Show();
            Activate();
            Invalidate();
        }

        private void HidePanel() { HiddenAt = DateTime.UtcNow; Hide(); }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!KeepOpen()) HidePanel();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HidePanel(); }
            base.OnFormClosing(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { if (_table || _hours) Table = false; else HidePanel(); }
            else if (e.KeyCode == Keys.Space && !_table && !_hours) Fire(ToggleRequested);
            base.OnKeyDown(e);
        }

        private static void Fire(Action action) { if (action != null) action(); }

        private static int RowAt(Point p)
        {
            int row = (p.Y - RowTop) / RowHeight;
            return p.Y >= RowTop && row < EpicLocation.All.Length && p.X > 12 && p.X < W - 12 ? row : -1;
        }

        private bool Hot(Point p)
        {
            if (ClockBox.Contains(p) || ListBox.Contains(p) || GearBox.Contains(p) || CloseBox.Contains(p)) return true;
            if (_hours) return false;
            return _table ? RowAt(p) >= 0 : ToggleBox.Contains(p) || RegionBox.Contains(p) || PlayBox.Contains(p);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Point before = _mouse;
            _mouse = new Point((int)(e.X / _scale), (int)(e.Y / _scale));
            Cursor = Hot(_mouse) ? Cursors.Hand : Cursors.Default;
            if (Hot(before) || Hot(_mouse)) Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { _mouse = new Point(-1, -1); Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Point p = new Point((int)(e.X / _scale), (int)(e.Y / _scale));
            if (CloseBox.Contains(p)) HidePanel();
            else if (GearBox.Contains(p)) Fire(SettingsRequested);
            else if (ListBox.Contains(p)) Table = !Table;
            else if (ClockBox.Contains(p)) HoursPage = !HoursPage;
            else if (_hours) return;
            else if (_table)
            {
                int row = RowAt(p);
                if (row >= 0 && ServerRequested != null) ServerRequested(EpicLocation.All[row]);
            }
            else if (ToggleBox.Contains(p)) Fire(ToggleRequested);
            else if (RegionBox.Contains(p)) Fire(RegionRequested);
            else if (PlayBox.Contains(p) && !_state.Locked && !_state.Busy && !_state.Opening) Fire(PlayRequested);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.ScaleTransform(_scale, _scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Black);
            if (_table) PaintTable(g); else if (_hours) PaintHours(g); else PaintMain(g);
            PaintBar(g);
            Centered(g, "×", 22, false, CloseBox.Contains(_mouse) ? Ink : Muted, CloseBox);
            using (Pen border = new Pen(Color.FromArgb(70, 76, 80))) g.DrawRectangle(border, 0, 0, W - 1, H - 1);
        }

        private void PaintMain(Graphics g)
        {
            using (GraphicsPath logo = new GraphicsPath())
            using (FontFamily family = new FontFamily("Segoe UI Black"))
            using (StringFormat center = Middle())
            using (LinearGradientBrush brush = new LinearGradientBrush(new Rectangle(80, 18, 220, 80), Red, Color.FromArgb(255, 150, 60), 0f))
            {
                logo.AddString("PING", family, 0, 68, new Rectangle(0, 18, W, 80), center);
                g.FillPath(brush, logo);
            }
            Centered(g, "F  O  R  T  N  I  T  E", 15, true, Ink, new Rectangle(0, 94, W, 26));

            Color track = Mix(Off, Orange, _knob);
            using (GraphicsPath pill = Round(ToggleBox, ToggleBox.Height / 2))
            using (SolidBrush brush = new SolidBrush(ToggleBox.Contains(_mouse) ? Mix(track, Color.White, 0.1f) : track)) g.FillPath(brush, pill);
            float x = ToggleBox.Left + 9 + _knob * (ToggleBox.Width - ToggleBox.Height);
            g.FillEllipse(Brushes.White, x, ToggleBox.Top + 9, ToggleBox.Height - 18, ToggleBox.Height - 18);

            Centered(g, _state.Title, 27, false, Ink, new Rectangle(10, 254, W - 20, 40));
            string value = !_state.Ping.HasValue ? "midiendo…" : _state.Ping < 0 ? "sin respuesta" : _state.Ping + " ms";
            Pair(g, "Tu ping: ", value, _state.Ping < 0 ? Red : Orange, 304);
            using (Font font = Make(14, false))
            using (SolidBrush brush = new SolidBrush(Muted))
            using (StringFormat center = Middle())
                g.DrawString(_state.Detail, font, brush, new Rectangle(24, 342, W - 48, 58), center);

            Pill(g, RegionBox, "Región: " + _state.Region + "  ▾", Dark, Ink);
            bool ready = !_state.Locked && !_state.Busy && !_state.Opening;
            Pill(g, PlayBox, _state.Locked ? "Fortnite está abierto" : _state.Busy ? "Preparando…" : _state.Opening ? "Abriendo Fortnite…" : "Jugar Fortnite",
                ready ? Orange : Dark, ready ? Color.Black : Muted);
        }

        private void PaintTable(Graphics g)
        {
            Write(g, "Ping por servidor", 20, true, Ink, 20, 14);
            Write(g, "Elige uno para darle prioridad", 13, false, Muted, 20, 42);
            Write(g, "Servidor", 12, true, Muted, 24, 70);
            Write(g, "Directo", 12, true, Muted, 206, 70);
            Write(g, "WARP", 12, true, Muted, 298, 70);
            for (int i = 0; i < EpicLocation.All.Length; i++)
            {
                EpicLocation point = EpicLocation.All[i];
                Rectangle row = new Rectangle(12, RowTop + i * RowHeight, W - 24, RowHeight - 2);
                bool chosen = _state.TargetKey == "srv:" + point.Code;
                if (chosen || RowAt(_mouse) == i)
                    using (GraphicsPath path = Round(row, 6))
                    using (SolidBrush brush = new SolidBrush(chosen ? Color.FromArgb(92, 42, 24) : Color.FromArgb(32, 37, 40))) g.FillPath(brush, path);
                Write(g, point.Name, 14, false, Ink, 24, row.Top + 2);
                ProbeResult a = Get(_state.Direct, point), b = Get(_state.Warp, point);
                Cell(g, a, b, 206, row.Top + 2);
                Cell(g, b, a, 298, row.Top + 2);
            }
        }

        private void PaintHours(Graphics g)
        {
            Write(g, "Tu conexión por hora", 20, true, Ink, 20, 14);
            Write(g, "Ping a México; más bajo es mejor", 13, false, Muted, 20, 42);
            double?[] hours = _state.Hours ?? new double?[24];
            double top = 20;
            int best = -1, worst = -1, known = 0;
            for (int i = 0; i < 24; i++)
            {
                if (!hours[i].HasValue) continue;
                known++;
                top = Math.Max(top, Math.Min(150, hours[i].Value));
                if (best < 0 || hours[i] < hours[best]) best = i;
                if (worst < 0 || hours[i] > hours[worst]) worst = i;
            }
            const int left = 24, bottom = 320, height = 220;
            for (int i = 0; i < 24; i++)
            {
                float x = left + i * 13.9f;
                if (i == DateTime.Now.Hour)
                    using (SolidBrush brush = new SolidBrush(Color.FromArgb(32, 37, 40))) g.FillRectangle(brush, x - 1, bottom - height, 13, height);
                Color color = Off;
                float size = 3;
                if (hours[i].HasValue)
                {
                    double extra = hours[i].Value - (_state.Normal ?? hours[i].Value);
                    color = extra <= 3 ? Green : extra <= 8 ? Orange : Red;
                    size = (float)(Math.Min(hours[i].Value, top) / top * height);
                }
                using (SolidBrush brush = new SolidBrush(color)) g.FillRectangle(brush, x, bottom - size, 11, size);
                if (i % 6 == 0) Write(g, i + ":00", 12, false, Muted, x, bottom + 6);
            }
            if (known < 6)
            {
                Write(g, "Todavía faltan datos", 17, true, Ink, 24, 366);
                Write(g, "Deja el programa abierto unos días para saber", 14, false, Muted, 24, 394);
                Write(g, "a qué horas se congestiona tu internet.", 14, false, Muted, 24, 414);
            }
            else if (hours[worst].Value - hours[best].Value < 3)
            {
                Write(g, "Estable en las horas medidas", 17, true, Ink, 24, 366);
                Write(g, "No se ve congestión por horario.", 14, false, Muted, 24, 394);
            }
            else
            {
                Write(g, "Mejor: " + best + ":00   (" + Math.Round(hours[best].Value) + " ms)", 17, true, Green, 24, 366);
                Write(g, "Peor: " + worst + ":00   (" + Math.Round(hours[worst].Value) + " ms)", 17, true, Orange, 24, 396);
            }
            Write(g, _state.Samples + " mediciones en los últimos 30 días", 12, false, Muted, 24, 490);
        }

        private static ProbeResult Get(Measurements m, EpicLocation point)
        {
            ProbeResult result;
            return m != null && m.Results.TryGetValue(point, out result) ? result : null;
        }

        private static void Cell(Graphics g, ProbeResult own, ProbeResult other, int x, int y)
        {
            string text = own == null ? "—" : own.Replies == 0 ? "sin resp." : Math.Round(own.Median) + " ms";
            if (own != null && own.Replies > 0 && own.Loss > 0) text += " !";
            bool best = own != null && own.Usable && other != null
                && (!other.Usable || own.Score + RouteController.Margin < other.Score);
            Write(g, text, 14, best, best ? Green : own == null ? Muted : Ink, x, y);
        }

        private void PaintBar(Graphics g)
        {
            using (SolidBrush brush = new SolidBrush(Bar)) g.FillRectangle(brush, 0, 526, W, H - 526);
            Write(g, "PING FORTNITE", 16, true, Ink, 18, 535);
            Write(g, "Directo + Cloudflare WARP", 12, false, Muted, 18, 559);
            using (Pen pen = new Pen(ListBox.Contains(_mouse) || _table ? Orange : Ink, 3f))
                for (int i = 0; i < 3; i++)
                {
                    int x = ListBox.Left + 13 + i * 9;
                    g.DrawLine(pen, x, ListBox.Bottom - 12, x, ListBox.Bottom - 18 - i * 6);
                }
            using (Font font = new Font("Segoe MDL2 Assets", 21, GraphicsUnit.Pixel))
            using (SolidBrush brush = new SolidBrush(GearBox.Contains(_mouse) ? Orange : Ink))
            using (SolidBrush clock = new SolidBrush(ClockBox.Contains(_mouse) || _hours ? Orange : Ink))
            using (StringFormat center = Middle())
            {
                g.DrawString("\uE713", font, brush, GearBox, center);
                g.DrawString("\uE823", font, clock, ClockBox, center);
            }
        }

        private void Pill(Graphics g, Rectangle area, string text, Color back, Color fore)
        {
            if (area.Contains(_mouse)) back = Mix(back, Color.White, 0.12f);
            using (GraphicsPath path = Round(area, area.Height / 2))
            using (SolidBrush brush = new SolidBrush(back)) g.FillPath(brush, path);
            Centered(g, text, 15, true, fore, area);
        }

        private static void Pair(Graphics g, string plain, string strong, Color color, int y)
        {
            using (Font a = Make(20, false))
            using (Font b = Make(20, true))
            using (SolidBrush brush = new SolidBrush(color))
            {
                StringFormat format = StringFormat.GenericTypographic;
                float left = g.MeasureString(plain, a, W, format).Width + 6, right = g.MeasureString(strong, b, W, format).Width;
                float x = (W - left - right) / 2;
                g.DrawString(plain, a, Brushes.White, x, y, format);
                g.DrawString(strong, b, brush, x + left, y, format);
            }
        }

        private static Font Make(float size, bool bold)
        {
            return new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private static StringFormat Middle()
        {
            return new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        }

        private static void Centered(Graphics g, string text, float size, bool bold, Color color, Rectangle area)
        {
            using (Font font = Make(size, bold))
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat center = Middle())
            {
                center.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(text, font, brush, area, center);
            }
        }

        private static void Write(Graphics g, string text, float size, bool bold, Color color, float x, float y)
        {
            using (Font font = Make(size, bold))
            using (SolidBrush brush = new SolidBrush(color)) g.DrawString(text, font, brush, x, y, StringFormat.GenericTypographic);
        }

        private static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        private static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
