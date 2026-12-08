using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("Ping Fortnite")]
[assembly: AssemblyProduct("Ping Fortnite")]
[assembly: AssemblyVersion("2.0.0.0")]

namespace PingFortnite
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            SetProcessDPIAware();
            bool created;
            using (Mutex instance = new Mutex(true, @"Local\PingFortnite", out created))
            using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PingFortnite_Mostrar"))
            {
                if (!created) { show.Set(); return; } // ya está abierto: solo muestra su ventana
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayContext(show, !args.Contains("--inicio")));
            }
        }
    }

    internal sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);
        public event Action Pressed;
        private readonly bool _registered;

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams());
            _registered = RegisterHotKey(Handle, 9001, 0x4003, 0x57); // Ctrl+Alt+W
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && Pressed != null) Pressed();
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            if (_registered) UnregisterHotKey(Handle, 9001);
            DestroyHandle();
        }
    }

    internal sealed class Preferences
    {
        public bool Enabled { get; set; }
        public bool Sound { get; set; }
        public string Mode { get; set; }   // auto, direct o warp
        public string Target { get; set; } // auto, zone:XX o srv:xx
        public Preferences() { Enabled = true; Sound = true; Mode = "auto"; Target = "srv:mx"; }
    }

    internal sealed class TrayContext : ApplicationContext
    {
        private const string GameUri = "com.epicgames.launcher://apps/fn%3A4fe75bbc5a674f4f9b356b5c90567da5%3AFortnite?action=launch&silent=true";
        private static readonly TimeSpan Fresh = TimeSpan.FromHours(3);
        private static readonly string Folder = AppDomain.CurrentDomain.BaseDirectory;
        private readonly string _preferencesPath = Path.Combine(Folder, "ping-fortnite.json");
        private readonly Preferences _preferences;
        private readonly RouteController _controller;
        private readonly GameLog _log = new GameLog(GameLog.DefaultPath);
        private readonly Panel _panel = new Panel();
        private readonly ContextMenuStrip _menu = NewMenu(), _regions = NewMenu();
        private readonly NotifyIcon _tray;
        private readonly HotkeyWindow _hotkey = new HotkeyWindow();
        private readonly System.Windows.Forms.Timer _timer;
        private readonly RegisteredWaitHandle _showWait;
        private readonly Icon _onIcon, _offIcon;
        private readonly Dictionary<EpicLocation, IPAddress> _addresses = new Dictionary<EpicLocation, IPAddress>();
        private readonly History _history = new History(Path.Combine(Folder, "historial.csv"));
        private bool _sampling;
        private DateTime _nextSample = DateTime.UtcNow.AddSeconds(30);
        private Route _desired;
        private Measurements _direct, _warp;
        private Target _target;
        private Route _route;
        private bool _gameOpen, _busy, _reading, _pinging, _logging, _pending = true, _exiting, _outage;
        private DateTime _startAfter = DateTime.UtcNow.AddSeconds(20), _nextStatus, _nextPing, _nextLog, _outageStart, _openingUntil;
        private int _failures;
        private long? _ping;
        private string _note = "";

        public TrayContext(EventWaitHandle show, bool visible)
        {
            _preferences = Load();
            _target = Target.Resolve(_preferences.Target, null);
            _controller = new RouteController(WarpClient.GameOpen, WarpClient.ReadRoute, WarpClient.ChangeRoute,
                WarpClient.PrepareWarp, WarpClient.PrepareProbes, Thread.Sleep);
            _gameOpen = WarpClient.GameOpen();
            _onIcon = Lightning(Color.FromArgb(255, 102, 51));
            _offIcon = Lightning(Color.FromArgb(120, 126, 130));
            IntPtr handle = _panel.Handle; // crea la ventana sin mostrarla
            _panel.KeepOpen = delegate { return _menu.Visible || _regions.Visible; };
            _panel.ToggleRequested += Toggle;
            _panel.PlayRequested += delegate { Optimize(true); };
            _panel.RegionRequested += delegate { FillRegions(); _regions.Show(_panel, _panel.RegionPoint); };
            _panel.SettingsRequested += delegate { _menu.Show(_panel, _panel.GearPoint, ToolStripDropDownDirection.AboveLeft); };
            _panel.ServerRequested += delegate(EpicLocation point) {
                string key = "srv:" + point.Code;
                SetTarget(_preferences.Target == key ? "auto" : key);
            };
            _menu.Opening += delegate { FillMenu(); };
            FillMenu();
            _tray = new NotifyIcon { Icon = _onIcon, Text = "Ping Fortnite", ContextMenuStrip = _menu, Visible = true };
            _tray.MouseClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button != MouseButtons.Left) return;
                // El clic en la bandeja ya ocultó la ventana: no volver a abrirla.
                if (!_panel.Visible && DateTime.UtcNow - _panel.HiddenAt > TimeSpan.FromMilliseconds(300)) _panel.ShowNearTray();
            };
            _hotkey.Pressed += delegate { if (!_gameOpen && !WarpClient.GameOpen()) Toggle(); };
            _showWait = ThreadPool.RegisterWaitForSingleObject(show, delegate {
                try { _panel.BeginInvoke((Action)_panel.ShowNearTray); } catch (InvalidOperationException) { }
            }, null, -1, false);
            _timer = new System.Windows.Forms.Timer { Interval = 2000 };
            _timer.Tick += OnTimer;
            _timer.Start();
            Render();
            if (visible) _panel.ShowNearTray();
        }

        // ---- Preferencias y menús

        private Preferences Load()
        {
            try
            {
                if (File.Exists(_preferencesPath))
                    return new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(_preferencesPath)) ?? new Preferences();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return new Preferences();
        }

        private void Save()
        {
            try { File.WriteAllText(_preferencesPath, new JavaScriptSerializer().Serialize(_preferences), new UTF8Encoding(false)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static ContextMenuStrip NewMenu()
        {
            return new ContextMenuStrip { Renderer = new DarkRenderer(), Font = new Font("Segoe UI", 10), ShowImageMargin = false, ShowCheckMargin = true };
        }

        private static void Add(ContextMenuStrip menu, string text, bool check, bool enabled, Action click)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text) { Checked = check, Enabled = enabled };
            item.Click += delegate { click(); };
            menu.Items.Add(item);
        }

        private static void Clear(ContextMenuStrip menu)
        {
            while (menu.Items.Count > 0) menu.Items[0].Dispose();
        }

        private void FillMenu()
        {
            Clear(_menu);
            Add(_menu, "Abrir Ping Fortnite", false, true, _panel.ShowNearTray);
            Add(_menu, "Volver a medir ahora", false, !_busy && !_gameOpen && _preferences.Enabled,
                delegate { _direct = _warp = null; Optimize(false); });
            _menu.Items.Add(new ToolStripSeparator());
            Add(_menu, "Ruta automática (menor ping)", _preferences.Mode == "auto", true, delegate { SetMode("auto"); });
            Add(_menu, "Siempre directa", _preferences.Mode == "direct", true, delegate { SetMode("direct"); });
            Add(_menu, "Siempre WARP", _preferences.Mode == "warp", true, delegate { SetMode("warp"); });
            _menu.Items.Add(new ToolStripSeparator());
            Add(_menu, "Sonidos (ruta y servidor lejano)", _preferences.Sound, true, delegate { _preferences.Sound = !_preferences.Sound; Save(); });
            Add(_menu, "Salir", false, !_busy, ExitThread);
        }

        private void FillRegions()
        {
            Clear(_regions);
            Add(_regions, "México (recomendada)", _preferences.Target == "srv:mx", true, delegate { SetTarget("srv:mx"); });
            Add(_regions, "Automática (la de Fortnite)", _preferences.Target == "auto", true, delegate { SetTarget("auto"); });
            foreach (Zone zone in Zone.All)
            {
                string key = "zone:" + zone.Code;
                Add(_regions, zone.Name, _preferences.Target == key, true, delegate { SetTarget(key); });
            }
        }

        private void SetMode(string mode)
        {
            _preferences.Mode = mode;
            _preferences.Enabled = true;
            Changed();
        }

        private void SetTarget(string key)
        {
            _preferences.Target = key;
            UpdateTarget();
            Changed();
        }

        private void Toggle()
        {
            _preferences.Enabled = !_preferences.Enabled;
            Changed();
        }

        private void Changed()
        {
            Save();
            _note = "";
            _pending = true;
            _startAfter = DateTime.UtcNow;
            if (!_busy && !_gameOpen) Optimize(false);
            Render();
        }

        private void UpdateTarget()
        {
            Target next = Target.Resolve(_preferences.Target, _log.ZoneCode);
            if (next.Label == _target.Label) return;
            _target = next;
            _ping = null;
            _failures = 0;
            EndOutage("cambió la región");
            _nextPing = DateTime.MinValue;
            _pending = true;
        }

        // ---- Elección de ruta: nunca con Fortnite abierto

        private static bool IsFresh(Measurements m) { return m != null && DateTime.UtcNow - m.MeasuredAt < Fresh; }

        private bool Opening() { return DateTime.UtcNow < _openingUntil; }

        private async void Optimize(bool launch)
        {
            if (_busy) return;
            // Epic ya recibió la orden: ni otra orden (error LS-0018) ni cambios de ruta mientras el juego arranca.
            if (Opening()) { if (!launch) _pending = true; Render(); return; }
            _gameOpen = WarpClient.GameOpen();
            if (_gameOpen) { _pending = true; Render(); return; }
            _busy = true;
            _pending = false;
            _note = "";
            Render();
            Route before = _route;
            try
            {
                bool automatic = _preferences.Enabled && _preferences.Mode == "auto";
                Route manual = _preferences.Enabled && _preferences.Mode == "warp" ? Route.Warp : Route.Direct;
                bool known = IsFresh(_direct) && IsFresh(_warp);
                Measurements direct = _direct, warp = _warp;
                _route = await Task.Run(delegate {
                    if (!automatic) return _controller.Apply(manual);
                    if (known) return _controller.Apply(RouteController.Decide(RouteController.IsStable(before) ? before : Route.Direct, direct, warp, _target));
                    return _controller.Compare(() => _target, delegate(Measurements m) {
                        if (m.Route == Route.Direct) _direct = m; else _warp = m;
                    });
                });
                _desired = _route;
                if (_preferences.Sound && RouteController.IsStable(before) && before != _route) System.Media.SystemSounds.Asterisk.Play();
            }
            catch (GameOpenException) { _pending = true; }
            catch (Exception error)
            {
                _note = error.Message;
                _pending = true;
                _startAfter = DateTime.UtcNow.AddMinutes(2);
            }
            // Aunque falle la medición, el botón de jugar abre el juego.
            if (launch && !WarpClient.GameOpen())
            {
                _openingUntil = DateTime.UtcNow.AddSeconds(90);
                try { using (Process.Start(new ProcessStartInfo(GameUri) { UseShellExecute = true })) { } }
                catch (System.ComponentModel.Win32Exception) { _openingUntil = DateTime.MinValue; _note = "No se pudo abrir Epic Games."; }
            }
            _busy = false;
            _nextStatus = DateTime.MinValue;
            _nextPing = DateTime.MinValue;
            Render();
        }

        private async void OnTimer(object sender, EventArgs e)
        {
            bool running = WarpClient.GameOpen();
            if (_gameOpen && !running)
            {
                _startAfter = DateTime.UtcNow.AddSeconds(15);
                if (!IsFresh(_direct) || !IsFresh(_warp)) _pending = true;
                EndOutage("Fortnite se cerró");
            }
            _gameOpen = running;
            if (running) _openingUntil = DateTime.MinValue;
            DateTime now = DateTime.UtcNow;
            // Jugando trabaja lo mínimo.
            int interval = _gameOpen && !_panel.Visible ? 3000 : 2000;
            if (_timer.Interval != interval) _timer.Interval = interval;

            if (!_logging && now >= _nextLog)
            {
                _nextLog = now.AddSeconds(_gameOpen ? 3 : 10);
                _logging = true;
                await Task.Run((Action)_log.Read);
                _logging = false;
                UpdateTarget();
                AlertFarServer();
            }
            TrackMatch();
            if (!_busy && !_reading && now >= _nextStatus)
            {
                _nextStatus = now.AddSeconds(_gameOpen ? 30 : 8);
                _reading = true;
                Route route;
                try { route = await Task.Run((Func<Route>)WarpClient.ReadRoute); }
                catch (Exception) { route = Route.Unknown; }
                _reading = false;
                if (!_busy) _route = route;
            }
            // Algo volvió a conectar o desconectar WARP: regresa a la mejor ruta.
            if (!_busy && !_gameOpen && !_pending && _preferences.Enabled && RouteController.IsStable(_desired)
                && RouteController.IsStable(_route) && _route != _desired)
            {
                _pending = true;
                _startAfter = DateTime.UtcNow.AddSeconds(5);
            }
            if (!_busy && !_sampling && now >= _nextSample)
            {
                _nextSample = now.AddMinutes(2);
                TakeSample();
            }
            if (!_busy && !_gameOpen && _pending && DateTime.UtcNow >= _startAfter) Optimize(false);
            if (!_busy && !_pinging && now >= _nextPing && (_gameOpen || _panel.Visible))
            {
                _nextPing = now.AddSeconds(_gameOpen ? 5 : 3);
                await UpdatePing();
            }
            Render();
        }

        // ---- Ping en vivo y registro de cortes

        private async void TakeSample()
        {
            _sampling = true;
            EpicLocation mexico = EpicLocation.Find("mx");
            IPAddress address;
            if (!_addresses.TryGetValue(mexico, out address))
            {
                address = await WarpClient.Resolve(mexico);
                if (address != null) _addresses[mexico] = address;
            }
            Sample sample = await Task.Run(() => WarpClient.Burst(address));
            if (sample != null && !_busy) _history.Add(sample);
            if (sample != null && sample.Loss >= 100) _addresses.Remove(mexico);
            _sampling = false;
        }

        // Anota cada partida: servidor real, por dónde salió y cómo se portó.
        private IPAddress _matchAddress;
        private string _matchServer, _matchPath;
        private bool _matchReplies;
        private DateTime _matchStart;
        private readonly List<long> _matchPings = new List<long>();

        private void TrackMatch()
        {
            IPAddress current = _gameOpen ? _log.MatchAddress : null;
            if (Equals(current, _matchAddress)) return;
            if (_matchAddress != null)
            {
                long[] good = _matchPings.Where(v => v >= 0).OrderBy(v => v).ToArray();
                string line = _matchStart.ToString("yyyy-MM-dd HH:mm") + "," + (int)(DateTime.Now - _matchStart).TotalMinutes + "," + _matchServer + ","
                    + _matchAddress + "," + _matchPath + "," + (good.Length == 0 ? "sin respuesta,," : good[good.Length / 2] + "," + good[good.Length - 1]
                    + "," + (_matchPings.Count - good.Length) + " de " + _matchPings.Count);
                try
                {
                    string path = Path.Combine(Folder, "partidas.csv");
                    if (!File.Exists(path)) File.WriteAllText(path, "inicio,minutos,servidor,direccion,ruta,ping,ping maximo,perdidos" + Environment.NewLine, Encoding.UTF8);
                    File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                EndOutage("terminó la partida");
            }
            _matchAddress = current;
            _matchServer = _log.Server ?? "?";
            _matchStart = DateTime.Now;
            _matchPings.Clear();
            _matchReplies = false;
            _ping = null;
            _failures = 0;
            _nextPing = DateTime.MinValue;
            if (current != null) _matchPath = WarpClient.IsTunneled(current) ? "WARP" : "Directo";
        }

        // Suena en cuanto Epic asigna un servidor que no es México, para poder salir antes del autobús.
        private string _lastServer;
        private bool _logSeen;

        private void AlertFarServer()
        {
            string server = _gameOpen ? _log.Server : null;
            bool changed = server != _lastServer;
            _lastServer = server;
            bool first = !_logSeen;
            _logSeen = true; // lo que ya estaba al abrir el programa no avisa
            if (!changed || first || string.IsNullOrEmpty(server) || !_preferences.Enabled || !_preferences.Sound || !_target.IncludesMexico
                || server.Equals("MX", StringComparison.OrdinalIgnoreCase)) return;
            System.Media.SystemSounds.Hand.Play();
        }

        private EpicLocation MatchPoint()
        {
            return _gameOpen && _log.MatchAddress != null ? EpicLocation.Find(_log.Server) : null;
        }

        // Fortnite asignó una partida fuera de México aunque se busca México.
        private bool FarMatch()
        {
            return _gameOpen && _log.MatchAddress != null && !string.IsNullOrEmpty(_log.Server) && _target.IncludesMexico
                && !_log.Server.Equals("MX", StringComparison.OrdinalIgnoreCase);
        }

        private EpicLocation LivePoint()
        {
            if (MatchPoint() != null) return MatchPoint();
            Measurements m = _route == Route.Warp ? _warp : _direct;
            EpicLocation best = m == null ? null : m.BestLocation(_target.Locations);
            return best ?? _target.Locations[0];
        }

        private async Task UpdatePing()
        {
            _pinging = true;
            try
            {
                IPAddress match = _matchAddress;
                if (match != null && (_matchReplies || _matchPings.Count < 5))
                {
                    // El servidor real de la partida, si contesta; si no, el punto de Epic de esa región.
                    long real = await WarpClient.PingOnce(match);
                    if (!Equals(match, _matchAddress)) return;
                    _matchPings.Add(real);
                    if (real >= 0) _matchReplies = true;
                    if (real >= 0 || _matchReplies)
                    {
                        await Report(real, LivePoint(), null);
                        return;
                    }
                }
                EpicLocation point = LivePoint();
                IPAddress address;
                if (!_addresses.TryGetValue(point, out address))
                {
                    address = await WarpClient.Resolve(point);
                    if (address != null) _addresses[point] = address;
                }
                long value = await WarpClient.PingOnce(address);
                if (_busy || point != LivePoint()) return;
                await Report(value, point, point);
            }
            finally { _pinging = false; }
        }

        private async Task Report(long value, EpicLocation point, EpicLocation retry)
        {
                if (value >= 0)
                {
                    _ping = value;
                    _failures = 0;
                    EndOutage("volvió la conexión");
                    return;
                }
                if (++_failures == 1) _outageStart = DateTime.UtcNow;
                if (_failures < 3) return; // uno perdido no es un corte
                _ping = -1;
                if (!_gameOpen && retry != null) _addresses.Remove(retry);
                if (_failures == 3 && _gameOpen)
                {
                    _outage = true;
                    bool router = await WarpClient.PingOnce(WarpClient.Gateway()) >= 0;
                    Write((router ? "Corte de internet o del servidor (tu módem sí responde)" : "Corte en tu red (el módem no responde)")
                        + ", hacia " + point.Name + ", ruta " + WarpClient.Label(_route));
                }
        }

        private void EndOutage(string reason)
        {
            if (!_outage) return;
            _outage = false;
            Write("Fin del corte (" + reason + ") después de " + (int)(DateTime.UtcNow - _outageStart).TotalSeconds + " s");
        }

        private static void Write(string text)
        {
            try
            {
                string path = Path.Combine(Folder, "cortes.txt");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ---- Pantalla

        private string Detail()
        {
            if (_busy) return "Midiendo los servidores de Epic\nNo abras Fortnite todavía";
            if (_note != "") return _note;
            string path = WarpClient.Label(_route);
            if (_gameOpen)
            {
                if (_log.MatchAddress != null && _route == Route.Warp && !WarpClient.IsTunneled(_log.MatchAddress))
                    path = "Conexión directa";
                if (FarMatch())
                    return "Servidor: " + (MatchPoint() == null ? _log.Server : MatchPoint().Name) + " · " + path
                        + "\nSi aún no empieza, sal y busca otra partida";
                string text = LivePoint().Name + " · " + path;
                string trouble = History.Explain(History.Diagnose(_history.Last, _history.Normal));
                if (trouble != "") return text + "\n" + trouble;
                if (!_preferences.Enabled) return text + "\nSe desactivará al cerrar Fortnite";
                if (_preferences.Mode == "auto" && _direct != null && _warp != null && RouteController.IsStable(_route))
                {
                    Route better = RouteController.Decide(_route, _direct, _warp, _target);
                    if (better != _route) return text + "\nAl cerrar Fortnite cambio a " + WarpClient.Label(better);
                }
                return text + "\nNo cambio tu conexión mientras juegas";
            }
            string now = LivePoint().Name + " · " + path;
            if (!_preferences.Enabled) return now + "\nActívalo para buscar el menor ping";
            if (_preferences.Mode != "auto") return now + "\nRuta fija elegida por ti";
            string problem = History.Explain(History.Diagnose(_history.Last, _history.Normal));
            if (problem != "") return now + "\n" + problem;
            return now + (_direct != null && _warp != null ? "\nEs la mejor ruta medida" : "\nEn un momento mido tu conexión");
        }

        private void Render()
        {
            if (_exiting) return;
            bool on = _preferences.Enabled;
            _tray.Icon = on ? _onIcon : _offIcon;
            _tray.Text = "Ping Fortnite · " + (on ? "Activado" : "Desactivado") + " · " + WarpClient.Label(_route);
            _panel.UpdateState(new PanelState {
                Enabled = on, Busy = _busy, Locked = _gameOpen, Opening = Opening(), Ping = _ping, Direct = _direct, Warp = _warp,
                Title = _busy ? "Buscando ruta…" : !on ? "Desactivado" : FarMatch() ? "No es México" : _gameOpen ? "Conexión protegida" : "Activado",
                Hours = _panel.Visible ? _history.ByHour() : null, Normal = _history.Normal, Samples = _history.Count,
                Detail = Detail(), TargetKey = _preferences.Target,
                Region = _preferences.Target == "auto" ? "Automática" : _target.Label
            });
        }

        protected override void ExitThreadCore()
        {
            if (_busy) return;
            _exiting = true;
            _timer.Dispose();
            _showWait.Unregister(null);
            _hotkey.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _panel.Dispose();
            base.ExitThreadCore();
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);

        private static Icon Lightning(Color color)
        {
            using (Bitmap bitmap = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bitmap))
            using (SolidBrush brush = new SolidBrush(color))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillEllipse(brush, 2, 2, 28, 28);
                g.FillPolygon(Brushes.White, new[] { new Point(17, 6), new Point(9, 18), new Point(15, 18), new Point(14, 26), new Point(23, 14), new Point(17, 14) });
                IntPtr handle = bitmap.GetHicon();
                try { return (Icon)Icon.FromHandle(handle).Clone(); }
                finally { DestroyIcon(handle); }
            }
        }
    }

    internal sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.White : Color.Gray;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(255, 102, 51)))
                e.Graphics.FillEllipse(brush, e.ImageRectangle.Left + 4, e.ImageRectangle.Top + 4, 8, 8);
        }
    }

    internal sealed class DarkColors : ProfessionalColorTable
    {
        private static readonly Color Back = Color.FromArgb(24, 28, 30), Edge = Color.FromArgb(62, 70, 74);
        public override Color ToolStripDropDownBackground { get { return Back; } }
        public override Color ImageMarginGradientBegin { get { return Back; } }
        public override Color ImageMarginGradientMiddle { get { return Back; } }
        public override Color ImageMarginGradientEnd { get { return Back; } }
        public override Color MenuBorder { get { return Edge; } }
        public override Color MenuItemBorder { get { return Edge; } }
        public override Color MenuItemSelected { get { return Edge; } }
        public override Color SeparatorDark { get { return Edge; } }
    }
}
