using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace OgConect
{
    internal sealed class Routing
    {
        public bool DefaultDirect { get; set; }
        public bool DirectIran { get; set; }
        public string Direct { get; set; }
        public string Proxy { get; set; }
        public string Block { get; set; }

        internal object Configuration()
        {
            var rules = new List<object>();
            // The connection check must always exercise the selected server.
            rules.Add(new { domain = new[] { "full:" + new Uri(ProxyEngine.ProbeUrl).Host }, outboundTag = "proxy" });
            AddRules(rules, Block, "block", "مسدود");
            // Keep the measurement on the tunnel even in direct-by-default mode.
            rules.Add(new { domain = new[] { "full:" + NetworkTests.SpeedHost }, outboundTag = "proxy" });
            AddRules(rules, Proxy, "proxy", "پراکسی");
            AddRules(rules, Direct, "direct", "مستقیم");
            if (DirectIran)
            {
                rules.Add(new { domain = new[] { "domain:ir", "domain:xn--mgba3a4f16a" }, outboundTag = "direct" });
                rules.Add(new { ip = new[] { "geoip:ir" }, outboundTag = "direct" });
            }
            rules.Add(new { network = "tcp,udp", outboundTag = DefaultDirect ? "direct" : "proxy" });
            return new { domainStrategy = "AsIs", rules = rules };
        }

        private static void AddRules(List<object> rules, string text, string tag, string label)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (text.Length > 8192) throw new FormatException("فهرست " + label + " بیش از حد طولانی است.");
            var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var addresses = new HashSet<string>();
            var idn = new IdnMapping { UseStd3AsciiRules = true };
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int index = 0; index < lines.Length; index++)
            {
                string value = lines[index].Trim();
                if (value.Length == 0) continue;
                var error = new FormatException(string.Format("فهرست {0}، خط {1} معتبر نیست. فقط دامنه، آی‌پی یا محدوده وارد کنید.", label, index + 1));
                string[] parts = value.Split('/');
                IPAddress ip;
                if (IPAddress.TryParse(parts[0], out ip))
                {
                    bool ipv4 = ip.AddressFamily == AddressFamily.InterNetwork;
                    if (parts.Length > 2 || (ipv4 && ip.ToString() != parts[0]) || parts[0].IndexOfAny(new[] { '%', '[', ']' }) >= 0)
                        throw error;
                    int bits = ipv4 ? 32 : 128;
                    if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out bits)
                        || bits > (ipv4 ? 32 : 128))) throw error;
                    addresses.Add(ip + "/" + bits.ToString(CultureInfo.InvariantCulture));
                    continue;
                }
                if (parts.Length != 1) throw error;
                if (value.StartsWith("*.", StringComparison.Ordinal)) value = value.Substring(2);
                if (value.EndsWith(".", StringComparison.Ordinal)) value = value.Substring(0, value.Length - 1);
                try { value = idn.GetAscii(value).ToLowerInvariant(); }
                catch (ArgumentException) { throw error; }
                if (value.Length > 253 || !value.Contains(".") || Regex.IsMatch(value, @"^[\d.]+$") ||
                    value.Split('.').Any(part => !Regex.IsMatch(part, @"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")))
                    throw error;
                domains.Add("domain:" + value);
            }
            if (domains.Count > 0) rules.Add(new { domain = domains.ToArray(), outboundTag = tag });
            if (addresses.Count > 0) rules.Add(new { ip = addresses.ToArray(), outboundTag = tag });
        }
    }
}
