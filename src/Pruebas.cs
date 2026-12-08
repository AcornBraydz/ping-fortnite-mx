using System;
using System.Drawing;
using System.IO;
using System.Linq;

namespace PingFortnite
{
    // Pruebas con una conexión simulada: nunca cambian la ruta real.
    internal static class Tests
    {
        private static int _failed, _run;
        private static void Check(string name, bool ok) { _run++; if (ok) return; _failed++; Console.WriteLine("FALLA " + name); }
        private static ProbeResult P(int ms, bool tunnel, int n = 10) { return new ProbeResult(Enumerable.Repeat((long)ms, n), tunnel); }

        private static Measurements M(Route r, Func<EpicLocation, ProbeResult> f)
        {
            return new Measurements(r, EpicLocation.All.ToDictionary(p => p, f));
        }

        private sealed class Net
        {
            public Route Now = Route.Warp;
            public bool Game, Stuck, FailSecond;
            public int Changes, OpenAtChange = -1, Illegal, Probes;
            public Func<Route, EpicLocation, ProbeResult> Ms;

            public RouteController Controller()
            {
                return new RouteController(() => Game, () => Now, r => {
                    if (Game) Illegal++;
                    Changes++;
                    if (!Stuck) Now = r;
                    if (Changes == OpenAtChange) Game = true;
                }, delegate { }, g => () => {
                    if (g()) throw new GameOpenException();
                    if (++Probes == 2 && FailSecond) throw new IOException("x");
                    return EpicLocation.All.ToDictionary(p => p, p => Ms(Now, p));
                }, ms => { });
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            foreach (EpicLocation p in EpicLocation.All)
                foreach (bool warpWins in new[] { true, false })
                    foreach (Route start in new[] { Route.Direct, Route.Warp })
                    {
                        // Los demás servidores favorecen la ruta contraria: solo debe contar el elegido.
                        Net net = new Net { Now = start };
                        net.Ms = (r, q) => P((r == Route.Warp) == warpWins ? (q == p ? 40 : 90) : (q == p ? 60 : 70), r == Route.Warp);
                        Target t = Target.Resolve("srv:" + p.Code, null);
                        Route got = net.Controller().Compare(() => t, m => { });
                        Check("servidor " + p.Code, got == (warpWins ? Route.Warp : Route.Direct) && net.Now == got);
                    }
            foreach (Zone z in Zone.All)
                foreach (bool warpWins in new[] { true, false })
                {
                    Net net = new Net();
                    net.Ms = (r, q) => P(q.ZoneCode != z.Code ? 80 : (r == Route.Warp) == warpWins ? 40 : 60, r == Route.Warp);
                    Check("zona " + z.Code, net.Controller().Compare(() => Target.Resolve("zone:" + z.Code, null), m => { }) == (warpWins ? Route.Warp : Route.Direct));
                }
            Target mx = Target.Resolve("srv:mx", null);
            Func<int, int, bool, Route> tie = (other, mxw, tunnel) => RouteController.Decide(Route.Warp,
                M(Route.Direct, p => P(p.Code == "mx" ? 7 : 100, false)), M(Route.Warp, p => P(p.Code == "mx" ? mxw : other, p.Code != "mx" || tunnel)), mx);
            Check("empate excluido, WARP mejora Texas", tie(80, 7, false) == Route.Warp);
            Check("empate excluido, WARP empeora el resto", tie(120, 7, false) == Route.Direct);
            Check("empate por túnel prefiere la directa", tie(80, 8, true) == Route.Direct);
            Check("pérdida pesa más que ms", RouteController.Decide(Route.Warp, M(Route.Direct, p => P(45, false)), M(Route.Warp, p => P(40, true, 8)), mx) == Route.Direct);
            Check("sin respuesta conserva", RouteController.Decide(Route.Warp, M(Route.Direct, p => P(1, false, 0)), M(Route.Warp, p => P(1, true, 0)), mx) == Route.Warp);
            Check("solo responde una", RouteController.Decide(Route.Warp, M(Route.Direct, p => P(50, false)), M(Route.Warp, p => P(1, true, 2)), mx) == Route.Direct);

            Func<Route, EpicLocation, ProbeResult> flat = (r, p) => P(r == Route.Direct ? 20 : 40, r == Route.Warp);
            foreach (Route r in new[] { Route.Direct, Route.Warp })
            {
                Net open = new Net { Game = true, Ms = flat };
                int blocked = 0;
                try { open.Controller().Apply(r); } catch (GameOpenException) { blocked++; }
                try { open.Controller().Compare(() => mx, m => { }); } catch (GameOpenException) { blocked++; }
                Check("juego abierto no cambia", blocked == 2 && open.Changes == 0);
            }
            for (int k = 1; k <= 2; k++)
            {
                Net mid = new Net { Now = Route.Direct, OpenAtChange = k, Ms = flat };
                try { mid.Controller().Compare(() => mx, m => { }); } catch (GameOpenException) { }
                Check("se abre a media comparación " + k, mid.Changes == k && mid.Illegal == 0);
            }
            Net fail = new Net { FailSecond = true, Ms = flat };
            bool threw = false;
            try { fail.Controller().Compare(() => mx, m => { }); } catch (IOException) { threw = true; }
            Check("error restaura la ruta", threw && fail.Now == Route.Warp);
            Net stuck = new Net { Stuck = true, Ms = flat };
            threw = false;
            try { stuck.Controller().Apply(Route.Direct); } catch (IOException) { threw = true; }
            Check("Cloudflare no confirma", threw);

            Check("auto NA busca México", Target.Resolve("auto", "NA").IncludesMexico);
            // México siempre sale directo; Texas decide si WARP se queda conectado.
            foreach (string key in new[] { "srv:mx", "zone:NA", "auto" })
                foreach (Route start in new[] { Route.Direct, Route.Warp })
                    foreach (int warpTexas in new[] { 36, 44, 60 })
                    {
                        Net net = new Net { Now = start };
                        net.Ms = (r, q) => q.Code == "mx" ? P(7, false) : P(q.Code == "tx" ? (r == Route.Warp ? warpTexas : 45) : 90, r == Route.Warp);
                        Route got = net.Controller().Compare(() => Target.Resolve(key, "NA"), m => { });
                        Check("México y Texas " + key + start + warpTexas, got == (warpTexas == 36 ? Route.Warp : Route.Direct));
                    }
            Net hurt = new Net { Ms = (r, q) => P(q.Code == "mx" ? (r == Route.Warp ? 70 : 7) : r == Route.Warp ? 30 : 60, r == Route.Warp) };
            Check("nunca sacrifica México", hurt.Controller().Compare(() => mx, m => { }) == Route.Direct);
            Net spike = new Net { Ms = (r, q) => q.Code == "mx" ? P(r == Route.Warp ? 30 : 7, false) : P(q.Code == "tx" ? (r == Route.Warp ? 36 : 77) : 90, r == Route.Warp) };
            Check("un pico en México no quita WARP", spike.Controller().Compare(() => mx, m => { }) == Route.Warp);
            Check("salud buena", History.Diagnose(new Sample { Median = 7, Gateway = 1 }, 7) == Health.Good);
            Check("congestión Telmex", History.Diagnose(new Sample { Median = 30, Gateway = 1, Mbps = 1 }, 7) == Health.Provider);
            Check("descarga propia", History.Diagnose(new Sample { Median = 30, Gateway = 1, Mbps = 60 }, 7) == Health.OwnTraffic);
            Check("módem", History.Diagnose(new Sample { Median = 30, Gateway = -1 }, 7) == Health.LocalNetwork);
            Check("descarga sin daño", History.Diagnose(new Sample { Median = 7, Gateway = 1, Mbps = 80 }, 7) == Health.Good);
            string csv = Path.GetTempFileName();
            History h = new History(csv);
            Check("historial vacío", h.Normal == null && h.Last == null && h.ByHour().All(v => v == null));
            for (int i = 0; i < 24 * 3; i++) h.Add(new Sample { Time = DateTime.Today.AddDays(-1).AddHours(i % 24), Median = i % 24 == 21 ? 40 : 7.5, Gateway = 1 });
            File.AppendAllText(csv, "basura\n2020-01-01 00:00:00,7.0,0.0,0,1,0.0\n");
            h = new History(csv);
            Check("historial se recupera", h.Count == 72 && h.ByHour()[21] == 40 && h.Normal == 7.5 && File.ReadAllLines(csv).Length == 72);

            Check("auto NAC", Target.Resolve("auto", "NAC").Label == "Norteamérica");
            Check("auto EU", Target.Resolve("auto", "EU").Label == "Europa" && !Target.Resolve("auto", "EU").IncludesMexico);
            Check("sin datos", Target.Resolve("auto", null).Locations.Length == 16);
            Check("preferencia dañada", Target.Resolve("srv:xx", null).Locations.Length == 16);

            string tmp = Path.GetTempFileName();
            GameLog log = new GameLog(tmp);
            File.WriteAllText(tmp, "a Current selected: \"NA\")\nLogMatchmaking: [x][client_match_assigned] A=[{/Fortnite.com/Matchmaking:SubRegion:MX, s\nBrowse Started Browse: \"34.51.72.87:9097/Game\"\nCurrent sel");
            log.Read();
            Check("registro MX", log.ZoneCode == "NA" && log.Server == "MX" && log.MatchAddress.ToString() == "34.51.72.87");
            File.AppendAllText(tmp, "ected: \"EU\")\n");
            log.Read();
            Check("cambio de región partido en dos lecturas", log.ZoneCode == "EU" && log.Server == null);
            foreach (Zone z in Zone.All)
            {
                File.AppendAllText(tmp, "Current selected: \"" + z.Code + "\")\n");
                log.Read();
                Check("detecta " + z.Code, Target.Resolve("auto", log.ZoneCode).Label == z.Name);
            }
            File.AppendAllText(tmp, "Browse Started Browse: \"/Game/Maps/Frontend\"\n");
            log.Read();
            Check("vuelve al lobby", log.MatchAddress == null && log.Server == null);
            File.WriteAllText(tmp, "Current selected: \"BR\"\n");
            log.Read();
            Check("registro nuevo", log.ZoneCode == "BR");
            File.Delete(tmp);
            log.Read();

            if (args.Contains("--sin-red"))
            {
                Console.WriteLine(_run + " pruebas, " + _failed + " fallas");
                return _failed;
            }

            GameLog real = new GameLog(GameLog.DefaultPath);
            real.Read();
            Console.WriteLine("Registro real: zona=" + real.ZoneCode + " servidor=" + real.Server + " partida por tunel="
                + (real.MatchAddress == null ? "-" : WarpClient.IsTunneled(real.MatchAddress).ToString()));
            Route route = WarpClient.ReadRoute();
            Console.WriteLine("Juego abierto=" + WarpClient.GameOpen() + " ruta=" + route + " modem=" + (WarpClient.Gateway() != null));
            Measurements now = new Measurements(route, WarpClient.PrepareProbes(() => false)());
            foreach (EpicLocation p in EpicLocation.All)
            {
                ProbeResult r = now.Results[p];
                Console.WriteLine("{0,-5} {1,5} ms  {2}/10  {3}", p.Code, r.Median, r.Replies, r.Tunneled ? "WARP" : "Directo");
            }

            Check("responden al menos 14 de 16 servidores", EpicLocation.All.Count(p => now.Results[p].Usable) >= 14);
            Sample burst = WarpClient.Burst(WarpClient.Resolve(EpicLocation.Find("mx")).Result);
            Console.WriteLine("Rafaga MX: " + burst.Median + " ms, variacion " + burst.Jitter.ToString("0.0") + ", perdida " + burst.Loss + "%, modem " + burst.Gateway + " ms, uso " + burst.Mbps.ToString("0.0") + " Mbps");
            PanelState[] states = {
                new PanelState { Ping = 7, Title = "Activado", Detail = "México · Conexión directa\nEs la mejor ruta medida", Region = "Automática" },
                new PanelState { Ping = 7, Locked = true, Title = "Conexión protegida", Detail = "México · Conexión directa\nNo cambio tu conexión mientras juegas", Region = "Automática" },
                new PanelState { Ping = 51, Locked = true, Title = "No es México", Detail = "Servidor: California norte · Conexión directa\nSi aún no empieza, sal y busca otra partida", Region = "México" },
                new PanelState { Hours = h.ByHour(), Normal = h.Normal, Samples = h.Count }
            };
            using (Bitmap sheet = new Bitmap(380 * 4, 590))
            {
                for (int i = 0; i < 4; i++)
                    using (Panel panel = new Panel())
                    {
                        panel.UpdateState(states[i]);
                        if (i == 3) panel.HoursPage = true;
                        panel.DrawToBitmap(sheet, new Rectangle(380 * i, 0, 380, 590));
                    }
                sheet.Save(Path.Combine(args[0], "panel.png"));
            }
            Console.WriteLine(_run + " pruebas, " + _failed + " fallas");
            return _failed;
        }
    }
}
