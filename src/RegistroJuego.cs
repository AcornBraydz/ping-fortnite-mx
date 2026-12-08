using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PingFortnite
{
    // Lee del registro de Fortnite solo la región, la subregión y el servidor. No guarda ni envía nada.
    internal sealed class GameLog
    {
        private const int FirstRead = 16 * 1024 * 1024;
        private static readonly Regex Event = new Regex(
            "Current selected: \"(?<zone>\\w+)\"|client_match_assigned\\].*?Matchmaking:SubRegion:(?<sub>\\w+)"
            + "|Browse Started Browse: \"(?:(?<ip>\\d+\\.\\d+\\.\\d+\\.\\d+):|(?<menu>/))", RegexOptions.Compiled);

        private readonly string _path;
        private long _position = -1;
        private string _rest = "";
        public string ZoneCode { get; private set; }
        public string Server { get; private set; }
        public IPAddress MatchAddress { get; private set; }

        public GameLog(string path) { _path = path; }

        public static string DefaultPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"FortniteGame\Saved\Logs\FortniteGame.log");
            }
        }

        public void Read()
        {
            try
            {
                using (FileStream file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (_position < 0 || file.Length < _position)
                    {
                        _position = Math.Max(0, file.Length - FirstRead);
                        _rest = "";
                        MatchAddress = null;
                        Server = null;
                    }
                    if (file.Length == _position) return;
                    file.Seek(_position, SeekOrigin.Begin);
                    byte[] buffer = new byte[256 * 1024];
                    int count;
                    while ((count = file.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        _position += count;
                        string text = _rest + Encoding.UTF8.GetString(buffer, 0, count);
                        int end = text.LastIndexOf('\n');
                        _rest = end < 0 ? text : text.Substring(end + 1);
                        if (end >= 0) Parse(text.Substring(0, end));
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void Parse(string text)
        {
            foreach (Match found in Event.Matches(text))
            {
                if (found.Groups["zone"].Success)
                {
                    ZoneCode = found.Groups["zone"].Value;
                    EpicLocation point = EpicLocation.Find(Server);
                    Zone zone = Zone.Find(ZoneCode);
                    // Cambió de región: el servidor de la última partida ya no sirve de guía.
                    if (zone == null || (point != null && point.ZoneCode != zone.Code)) Server = null;
                }
                else if (found.Groups["sub"].Success) Server = found.Groups["sub"].Value;
                else
                {
                    IPAddress address;
                    MatchAddress = IPAddress.TryParse(found.Groups["ip"].Value, out address) ? address : null;
                    if (MatchAddress == null) Server = null; // de vuelta en el lobby
                }
            }
        }
    }
}
