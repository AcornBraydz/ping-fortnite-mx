using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PingFortnite
{
    internal enum Route { Unknown, Direct, Warp, Transition }

    internal sealed class Zone
    {
        public readonly string Code, Name;
        private Zone(string code, string name) { Code = code; Name = name; }

        public static readonly Zone[] All = {
            new Zone("NA", "Norteamérica"), new Zone("EU", "Europa"), new Zone("BR", "Brasil"),
            new Zone("ASIA", "Asia"), new Zone("OCE", "Oceanía"), new Zone("ME", "Medio Oriente")
        };

        public static Zone Find(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            code = code.ToUpperInvariant();
            if (code.StartsWith("NA")) code = "NA"; // NAC, NAE y NAW
            return All.FirstOrDefault(zone => zone.Code == code);
        }

        public EpicLocation[] Locations { get { return EpicLocation.All.Where(p => p.ZoneCode == Code).ToArray(); } }
    }

    internal sealed class EpicLocation
    {
        public readonly string Name, ZoneCode, Code, Host;

        private EpicLocation(string name, string zone, string code)
        {
            Name = name;
            ZoneCode = zone;
            Code = code;
            Host = "ping-" + code + ".ds.on.epicgames.com";
        }

        public static readonly EpicLocation[] All = {
            new EpicLocation("México", "NA", "mx"),
            new EpicLocation("Texas", "NA", "tx"),
            new EpicLocation("California norte", "NA", "ncal"),
            new EpicLocation("Iowa", "NA", "ia"),
            new EpicLocation("Virginia", "NA", "va"),
            new EpicLocation("Ohio", "NA", "oh"),
            new EpicLocation("Oregón", "NA", "or"),
            new EpicLocation("Reino Unido", "EU", "gb"),
            new EpicLocation("Francia", "EU", "fr"),
            new EpicLocation("Alemania", "EU", "de"),
            new EpicLocation("São Paulo", "BR", "sao"),
            new EpicLocation("Tokio", "ASIA", "tok"),
            new EpicLocation("Sídney", "OCE", "syd"),
            new EpicLocation("Baréin", "ME", "bah"),
            new EpicLocation("Mumbai", "ME", "mum"),
            new EpicLocation("Israel", "ME", "il")
        };

        public static EpicLocation Find(string code)
        {
            return All.FirstOrDefault(p => string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase));
        }
    }

    // Dónde se quiere jugar: "auto", "zone:EU" o "srv:mx".
    internal sealed class Target
    {
        public readonly string Label;
        public readonly EpicLocation[] Locations;

        private Target(string label, params EpicLocation[] locations)
        {
            Label = label;
            Locations = locations;
        }

        public bool IncludesMexico { get { return Locations.Any(p => p.Code == "mx"); } }

        public static Target Resolve(string key, string gameZone)
        {
            key = key ?? "auto";
            if (key.StartsWith("srv:"))
            {
                EpicLocation chosen = EpicLocation.Find(key.Substring(4));
                if (chosen != null) return new Target(chosen.Name, chosen);
            }
            Zone zone = key.StartsWith("zone:") ? Zone.Find(key.Substring(5)) : null;
            if (zone != null) return new Target(zone.Name, zone.Locations);
            zone = Zone.Find(gameZone);
            if (zone != null) return new Target(zone.Name, zone.Locations);
            return new Target("Todas las regiones", EpicLocation.All);
        }
    }

    internal sealed class ProbeResult
    {
        public const int SampleCount = 10;
        public readonly int Replies;
        public readonly double Median, Jitter;
        public readonly bool Tunneled;

        public ProbeResult(IEnumerable<long> replies, bool tunneled)
        {
            Tunneled = tunneled;
            long[] sorted = replies.OrderBy(value => value).ToArray();
            Replies = sorted.Length;
            if (Replies == 0) return;
            double median = (sorted[(Replies - 1) / 2] + sorted[Replies / 2]) / 2.0;
            Median = median;
            Jitter = sorted.Average(value => Math.Abs(value - median));
        }

        public bool Usable { get { return Replies * 10 >= SampleCount * 7; } }
        public double Loss { get { return 100.0 * (SampleCount - Replies) / SampleCount; } }
        // Una ruta que pierde paquetes se siente peor que una con unos ms más.
        public double Score { get { return Median + Jitter + Loss * 2; } }
    }

    internal sealed class Measurements
    {
        public readonly Route Route;
        public readonly DateTime MeasuredAt = DateTime.UtcNow;
        public readonly Dictionary<EpicLocation, ProbeResult> Results;

        public Measurements(Route route, Dictionary<EpicLocation, ProbeResult> results)
        {
            Route = route;
            Results = results;
        }

        public EpicLocation BestLocation(IEnumerable<EpicLocation> points)
        {
            return points.Where(p => Results.ContainsKey(p) && Results[p].Usable)
                .OrderBy(p => Results[p].Score).FirstOrDefault();
        }

        public ProbeResult Best(IEnumerable<EpicLocation> points)
        {
            EpicLocation point = BestLocation(points);
            return point == null ? null : Results[point];
        }
    }

    internal sealed class GameOpenException : InvalidOperationException
    {
        public GameOpenException() : base("Fortnite está abierto. No se cambia la conexión.") { }
    }

    internal sealed class RouteController
    {
        public const double Margin = 3;       // ms: por debajo de esto es empate
        private readonly Func<bool> _gameOpen;
        private readonly Func<Route> _readRoute;
        private readonly Action<Route> _changeRoute;
        private readonly Action _prepareWarp;
        private readonly Func<Func<bool>, Func<Dictionary<EpicLocation, ProbeResult>>> _prepareProbes;
        private readonly Action<int> _sleep;

        public RouteController(Func<bool> gameOpen, Func<Route> readRoute, Action<Route> changeRoute, Action prepareWarp,
            Func<Func<bool>, Func<Dictionary<EpicLocation, ProbeResult>>> prepareProbes, Action<int> sleep)
        {
            _gameOpen = gameOpen;
            _readRoute = readRoute;
            _changeRoute = changeRoute;
            _prepareWarp = prepareWarp;
            _prepareProbes = prepareProbes;
            _sleep = sleep;
        }

        public static bool IsStable(Route route) { return route == Route.Direct || route == Route.Warp; }

        public static Route Decide(Route original, Measurements direct, Measurements warp, Target target)
        {
            ProbeResult a = direct.Best(target.Locations), b = warp.Best(target.Locations);
            if (a == null && b == null) return original;
            if (a == null) return Route.Warp;
            if (b == null) return Route.Direct;
            // Si México sale directo con y sin WARP, es el mismo camino: un pico pasajero al medirlo no debe decidir.
            EpicLocation mexico = EpicLocation.Find("mx"), tx = EpicLocation.Find("tx");
            if (target.IncludesMexico && direct.Results[mexico].Usable && warp.Results[mexico].Usable && !warp.Results[mexico].Tunneled
                && direct.Results[tx].Usable && warp.Results[tx].Usable)
                return warp.Results[tx].Score + Margin < direct.Results[tx].Score ? Route.Warp : Route.Direct;
            if (a.Score + Margin < b.Score) return Route.Direct;
            if (b.Score + Margin < a.Score) return Route.Warp;
            // Empate: sin túnel hay una pieza menos que pueda fallar.
            return Route.Direct;
        }

        private void EnsureClosed() { if (_gameOpen()) throw new GameOpenException(); }

        public Route Apply(Route target)
        {
            if (!IsStable(target)) throw new ArgumentOutOfRangeException("target");
            EnsureClosed();
            if (_readRoute() == target) return target;
            if (target == Route.Warp) _prepareWarp();
            EnsureClosed();
            _changeRoute(target);
            for (int attempt = 0; attempt < 20; attempt++)
            {
                EnsureClosed();
                if (_readRoute() == target) return target;
                _sleep(650);
            }
            throw new IOException("Cloudflare no confirmó el cambio a " + WarpClient.Label(target) + ".");
        }

        private Measurements Measure(Route route, Func<Dictionary<EpicLocation, ProbeResult>> probe)
        {
            if (_readRoute() != route) throw new IOException("La ruta cambió durante la medición.");
            Dictionary<EpicLocation, ProbeResult> results = probe();
            if (_readRoute() != route) throw new IOException("La ruta cambió durante la medición.");
            return new Measurements(route, results);
        }

        public Route Compare(Func<Target> target, Action<Measurements> publish)
        {
            EnsureClosed();
            _prepareWarp();
            Route original = _readRoute();
            for (int i = 0; i < 12 && !IsStable(original); i++) { _sleep(650); original = _readRoute(); }
            if (!IsStable(original)) throw new IOException("Cloudflare todavía no está listo.");
            // Se resuelve una sola vez para probar las mismas direcciones por ambas rutas.
            Func<Dictionary<EpicLocation, ProbeResult>> probe = _prepareProbes(_gameOpen);
            try
            {
                EnsureClosed();
                Measurements first = Measure(original, probe);
                Route other = original == Route.Direct ? Route.Warp : Route.Direct;
                Apply(other);
                _sleep(1500);
                Measurements second = Measure(other, probe);
                Measurements direct = original == Route.Direct ? first : second;
                Measurements warp = original == Route.Direct ? second : first;
                if (direct.Best(EpicLocation.All) == null && warp.Best(EpicLocation.All) == null)
                    throw new IOException("Los servidores de Epic no respondieron.");
                publish(first);
                publish(second);
                return Apply(Decide(original, direct, warp, target()));
            }
            catch (GameOpenException) { throw; }
            catch (Exception)
            {
                // Con el juego abierto, hasta restaurar la ruta sería un corte.
                if (_gameOpen()) throw new GameOpenException();
                Apply(original);
                throw;
            }
        }
    }

    internal static class WarpClient
    {
        [DllImport("iphlpapi.dll")]
        private static extern int GetBestInterface(uint address, out uint index);

        private static readonly string Cli = FindCli();

        private static string FindCli()
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cloudflare");
            return new[] { "Cloudflare WARP", "Cloudflare One Client" }.Select(name => Path.Combine(root, name, "warp-cli.exe"))
                .FirstOrDefault(File.Exists) ?? Path.Combine(root, "Cloudflare WARP", "warp-cli.exe");
        }
        private static readonly string[] GameNames = { "FortniteClient", "FortniteLauncher", "FortniteBootstrapper", "FortniteGame" };

        public static string Label(Route route)
        {
            if (route == Route.Direct) return "Conexión directa";
            if (route == Route.Warp) return "WARP";
            if (route == Route.Transition) return "Cambiando de ruta";
            return "Sin confirmar";
        }

        public static bool GameOpen()
        {
            Process[] processes = Process.GetProcesses();
            try
            {
                return processes.Any(process => {
                    string name;
                    try { name = process.ProcessName; }
                    catch (InvalidOperationException) { return false; }
                    return GameNames.Any(game => name.StartsWith(game, StringComparison.OrdinalIgnoreCase));
                });
            }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        private static string Run(string arguments)
        {
            ProcessStartInfo info = new ProcessStartInfo(Cli, arguments) {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            using (Process process = Process.Start(info))
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(6000))
                {
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    throw new IOException("Cloudflare no respondió a tiempo.");
                }
                if (!Task.WaitAll(new Task[] { output, error }, 1000)) throw new IOException("Cloudflare respondió incompleto.");
                if (process.ExitCode != 0) throw new IOException("Cloudflare rechazó la operación.");
                return output.Result.Trim();
            }
        }

        public static Route ReadRoute()
        {
            using (ServiceController service = new ServiceController("CloudflareWARP"))
                if (service.Status == ServiceControllerStatus.Stopped) return Route.Direct;
            Dictionary<string, object> status = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Run("-j status"));
            object value;
            string text = status != null && status.TryGetValue("status", out value) ? Convert.ToString(value) : "";
            if (text == "Connected") return Route.Warp;
            if (text == "Disconnected") return Route.Direct;
            if (text == "Connecting" || text == "Disconnecting" || text == "Reconnecting") return Route.Transition;
            return Route.Unknown;
        }

        public static void PrepareWarp()
        {
            using (ServiceController service = new ServiceController("CloudflareWARP"))
                if (service.Status == ServiceControllerStatus.Stopped)
                {
                    if (GameOpen()) throw new GameOpenException();
                    service.Start();
                    service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(8));
                }
            string mode = Run("settings list").Split('\n').FirstOrDefault(line => line.Contains("Mode:"));
            if (mode == null || !mode.Trim().EndsWith("Mode: Warp", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Cloudflare no está en modo WARP.");
        }

        public static void ChangeRoute(Route route)
        {
            if (GameOpen()) throw new GameOpenException();
            Run(route == Route.Warp ? "connect" : "disconnect");
        }

        // true si esta dirección sale por el túnel; WARP deja fuera algunas por sus exclusiones.
        public static bool IsTunneled(IPAddress address)
        {
            uint index;
            if (GetBestInterface(BitConverter.ToUInt32(address.GetAddressBytes(), 0), out index) != 0) return false;
            try
            {
                NetworkInterface warp = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(card => card.Name == "CloudflareWARP");
                return warp != null && warp.GetIPProperties().GetIPv4Properties().Index == index;
            }
            catch (NetworkInformationException) { return false; }
        }

        public static IPAddress Gateway()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(card => card.OperationalStatus == OperationalStatus.Up && card.Name != "CloudflareWARP")
                    .SelectMany(card => card.GetIPProperties().GatewayAddresses).Select(g => g.Address)
                    .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork && !ip.Equals(IPAddress.Any));
            }
            catch (NetworkInformationException) { return null; }
        }

        public static Func<Dictionary<EpicLocation, ProbeResult>> PrepareProbes(Func<bool> gameOpen)
        {
            IPAddress[] addresses = Task.WhenAll(EpicLocation.All.Select(p => Resolve(p))).GetAwaiter().GetResult();
            if (addresses.All(address => address == null)) throw new IOException("No hay conexión con los servidores de Epic.");
            return delegate
            {
                SemaphoreSlim turns = new SemaphoreSlim(Parallel);
                Task<ProbeResult[]> all = Task.WhenAll(addresses.Select(address => Probe(address, turns)).ToArray());
                while (!all.Wait(250)) if (gameOpen()) throw new GameOpenException();
                return EpicLocation.All.Select((point, i) => new { point, result = all.Result[i] })
                    .ToDictionary(entry => entry.point, entry => entry.result);
            };
        }

        public static async Task<IPAddress> Resolve(EpicLocation point)
        {
            Task<IPAddress[]> lookup = Dns.GetHostAddressesAsync(point.Host);
            // Observa el error aunque ya no se espere la respuesta.
            Task ignored = lookup.ContinueWith(t => { Exception e = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            try
            {
                if (await Task.WhenAny(lookup, Task.Delay(3000)).ConfigureAwait(false) != lookup) return null;
                return (await lookup.ConfigureAwait(false)).FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork);
            }
            catch (SocketException) { return null; }
        }

        private const int Parallel = 6;

        private static async Task<ProbeResult> Probe(IPAddress address, SemaphoreSlim turns)
        {
            if (address == null) return new ProbeResult(new long[0], false);
            await turns.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Factory.StartNew(delegate {
                    List<long> replies = new List<long>();
                    bool tunneled = IsTunneled(address);
                    for (int i = 0; i < ProbeResult.SampleCount; i++)
                    {
                        long value = Send(address);
                        if (value >= 0) replies.Add(value);
                        Thread.Sleep(60);
                    }
                    return new ProbeResult(replies, tunneled);
                }, TaskCreationOptions.LongRunning).ConfigureAwait(false);
            }
            finally { turns.Release(); }
        }

        // El límite no debe bajar de 1 s: con 950 ms Windows da por perdidas respuestas que sí llegan.
        private static long Send(IPAddress address)
        {
            try
            {
                using (Ping ping = new Ping())
                {
                    PingReply reply = ping.Send(address, 1500);
                    return reply.Status == IPStatus.Success ? reply.RoundtripTime : -1;
                }
            }
            catch (PingException) { return -1; }
        }

        private static NetworkInterface Card()
        {
            return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(card => card.OperationalStatus == OperationalStatus.Up
                && card.Name != "CloudflareWARP" && card.GetIPProperties().GatewayAddresses.Count > 0);
        }

        // Ráfaga corta para el historial; devuelve null si México no sale directo.
        public static Sample Burst(IPAddress address)
        {
            if (address == null || IsTunneled(address)) return null;
            try
            {
                NetworkInterface card = Card();
                IPAddress gateway = Gateway();
                if (card == null || gateway == null) return null;
                IPInterfaceStatistics before = card.GetIPStatistics();
                Stopwatch clock = Stopwatch.StartNew();
                List<long> replies = new List<long>(), local = new List<long>();
                const int count = 20;
                for (int i = 0; i < count; i++)
                {
                    long value = Send(address);
                    if (value >= 0) replies.Add(value);
                    if (i % 4 == 0) { value = Send(gateway); if (value >= 0) local.Add(value); }
                    Thread.Sleep(100);
                }
                IPInterfaceStatistics after = card.GetIPStatistics();
                double bytes = after.BytesReceived - before.BytesReceived + after.BytesSent - before.BytesSent;
                ProbeResult result = new ProbeResult(replies, false);
                local.Sort();
                return new Sample { Time = DateTime.Now, Median = result.Median, Jitter = result.Jitter, Loss = 100.0 * (count - replies.Count) / count,
                    Gateway = local.Count == 0 ? -1 : local[local.Count / 2], Mbps = Math.Max(0, bytes * 8 / 1e6 / clock.Elapsed.TotalSeconds) };
            }
            catch (NetworkInformationException) { return null; }
        }

        public static Task<long> PingOnce(IPAddress address)
        {
            return address == null ? Task.FromResult(-1L) : Task.Run(() => Send(address));
        }
    }
}