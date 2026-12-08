using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PingFortnite
{
    // Una ráfaga de pings a México, con lo que respondía el módem y lo que ocupaba la propia red.
    internal sealed class Sample
    {
        public DateTime Time;
        public double Median, Jitter, Loss, Gateway, Mbps; // Gateway -1: el módem no respondió
        public double Score { get { return Median + Jitter + Loss * 2; } }
    }

    internal enum Health { Unknown, Good, LocalNetwork, OwnTraffic, Provider }

    // Guarda las mediciones para saber a qué horas se congestiona la conexión.
    internal sealed class History
    {
        private const int Days = 30;
        public const int MinPerHour = 3;
        private readonly string _path;
        private readonly List<Sample> _samples = new List<Sample>();

        public History(string path)
        {
            _path = path;
            try
            {
                if (!File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path);
                foreach (string line in lines)
                {
                    Sample sample = Parse(line);
                    if (sample != null && sample.Time > DateTime.Now.AddDays(-Days)) _samples.Add(sample);
                }
                if (_samples.Count < lines.Length) File.WriteAllLines(path, _samples.Select(Format));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public int Count { get { return _samples.Count; } }
        public Sample Last { get { return _samples.LastOrDefault(); } }

        private static string Format(Sample s)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd HH:mm:ss},{1:0.0},{2:0.0},{3:0},{4:0},{5:0.0}",
                s.Time, s.Median, s.Jitter, s.Loss, s.Gateway, s.Mbps);
        }

        private static Sample Parse(string line)
        {
            string[] p = line.Split(',');
            DateTime time;
            double[] n = new double[5];
            if (p.Length != 6 || !DateTime.TryParseExact(p[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time)) return null;
            for (int i = 0; i < 5; i++)
                if (!double.TryParse(p[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i])) return null;
            return new Sample { Time = time, Median = n[0], Jitter = n[1], Loss = n[2], Gateway = n[3], Mbps = n[4] };
        }

        public void Add(Sample sample)
        {
            _samples.Add(sample);
            try { File.AppendAllText(_path, Format(sample) + Environment.NewLine); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Lo normal de esta conexión; hace falta un mínimo de muestras para no adivinar.
        public double? Normal
        {
            get
            {
                double[] sorted = _samples.Where(s => s.Loss < 100).Select(s => s.Score).OrderBy(v => v).ToArray();
                return sorted.Length < 5 ? (double?)null : sorted[sorted.Length / 2];
            }
        }

        public double?[] ByHour()
        {
            double?[] hours = new double?[24];
            foreach (IGrouping<int, Sample> group in _samples.GroupBy(s => s.Time.Hour))
                if (group.Count() >= MinPerHour) hours[group.Key] = group.Average(s => s.Score);
            return hours;
        }

        public static Health Diagnose(Sample s, double? normal)
        {
            if (s == null) return Health.Unknown;
            if (s.Gateway < 0 || s.Gateway > 8) return Health.LocalNetwork;
            bool bad = s.Loss >= 10 || s.Jitter > 5 || (normal.HasValue && s.Median > normal.Value + 8);
            if (!bad) return Health.Good;
            return s.Mbps > 15 ? Health.OwnTraffic : Health.Provider;
        }

        public static string Explain(Health health)
        {
            if (health == Health.LocalNetwork) return "Tu módem tarda en responder: revisa tu cable o Wi-Fi";
            if (health == Health.OwnTraffic) return "Algo está usando tu internet: pausa descargas";
            if (health == Health.Provider) return "Tu proveedor de internet está congestionado";
            return "";
        }
    }
}
