using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace OgConect
{
    internal static class ExtraProfiles
    {
        internal static Profile Parse(string link, string lowerScheme)
        {
            switch (lowerScheme)
            {
                case "socks":
                case "socks5":
                    return ProxyProfile(ReadAddress(ExpandLegacySocks(link, lowerScheme), 1080), "socks", false, false);
                case "socks5s":
                    return ProxyProfile(ReadAddress(link, 1080), "socks", true, false);
                case "http-proxy":
                case "http":
                    return ProxyProfile(ReadAddress(link, 80), "http", false, lowerScheme == "http");
                case "https-proxy":
                case "https":
                    return ProxyProfile(ReadAddress(link, 443), "http", true, lowerScheme == "https");
                case "hysteria":
                    throw new NotSupportedException();
                case "hysteria2":
                case "hy2":
                    return Hysteria(ReadAddress(link, 443, true));
                case "wireguard":
                    return WireGuard(ReadAddress(link, 51820));
                case "masque":
                    return Masque(ReadAddress(link, 443));
                default:
                    return null;
            }
        }

        private static Profile ProxyProfile(LinkAddress link, string protocol, bool tls, bool requireCredentials)
        {
            RequireNoPath(link);
            var settings = ServerSettings(link);
            if (requireCredentials && link.Auth.Length == 0)
                throw new NotSupportedException();

            if (link.Auth.Length != 0)
            {
                KeyValuePair<string, string> credentials = Credentials(link.Auth, protocol == "socks");
                settings.Add("user", credentials.Key);
                settings.Add("pass", credentials.Value);
            }
            object stream = tls ? TlsStream(link, "raw", protocol == "http" ? new[] { "h2", "http/1.1" } : new string[0])
                : null;
            return FinishProfile(link, protocol, settings, stream);
        }

        private static Profile Hysteria(LinkAddress link)
        {
            RequireNoPath(link);
            string auth = ProfileImporter.Clean(DecodeComponent(link.Auth), 512);
            var settings = ServerSettings(link);
            settings.Add("version", 2);
            var stream = TlsStream(link, "hysteria", new[] { "h3" });
            stream.Add("hysteriaSettings", new { version = 2, auth = auth });

            var masks = new List<object>();
            string obfuscation = link.Take("obfs");
            string obfuscationPassword = ProfileImporter.Clean(link.Take("obfs-password"), 512);
            string minPacketSize = link.Take("minPacketSize");
            string maxPacketSize = link.Take("maxPacketSize");
            if (obfuscation.Length != 0)
            {
                if (obfuscation != "salamander" && obfuscation != "gecko")
                    throw new NotSupportedException();
                if (obfuscationPassword.Length == 0)
                    throw new FormatException();

                var maskSettings = new Dictionary<string, object> { { "password", obfuscationPassword } };
                if (obfuscation == "gecko")
                {
                    int minimum = minPacketSize.Length == 0 ? 512 : Number(minPacketSize, 1, 2048);
                    int maximum = maxPacketSize.Length == 0 ? 1200 : Number(maxPacketSize, minimum, 2048);
                    if (maximum < minimum)
                        throw new FormatException();
                    maskSettings.Add("packetSize", minimum.ToString(CultureInfo.InvariantCulture) + "-" +
                        maximum.ToString(CultureInfo.InvariantCulture));
                }
                else if (minPacketSize.Length != 0 || maxPacketSize.Length != 0)
                {
                    throw new NotSupportedException();
                }
                masks.Add(new { type = "salamander", settings = maskSettings });
            }
            else if (obfuscationPassword.Length != 0 || minPacketSize.Length != 0 || maxPacketSize.Length != 0)
            {
                throw new FormatException();
            }

            string extraPorts = link.Take("mport");
            if (extraPorts.Length != 0 && link.PortRange.Length != 0)
                throw new FormatException();
            string ports = extraPorts.Length == 0 ? link.PortRange : NormalizePortRange(extraPorts);
            if (ports.Length != 0)
            {
                masks.Add(new { type = "udphop", settings = new { mode = "intervalRemote", remotePorts = ports } });
            }
            if (masks.Count != 0)
                stream.Add("finalmask", new { udp = masks });
            return FinishProfile(link, "hysteria", settings, stream);
        }

        private static Profile WireGuard(LinkAddress link)
        {
            RequireNoPath(link);
            string privateKey = WireGuardKey(DecodeComponent(link.Auth));
            string publicKey = WireGuardKey(link.Take("publickey"));
            string preSharedKey = link.Take("presharedkey");
            string localAddresses = link.Take("address");
            string endpointHost = link.Host.IndexOf(':') < 0 ? link.Host : "[" + link.Host + "]";
            var peer = new Dictionary<string, object>
            {
                { "publicKey", publicKey },
                { "endpoint", endpointHost + ":" + link.Port.ToString(CultureInfo.InvariantCulture) }
            };
            if (preSharedKey.Length != 0)
                peer.Add("preSharedKey", WireGuardKey(preSharedKey));
            string allowedAddresses = link.Take("allowedIPs");
            if (allowedAddresses.Length != 0)
                peer.Add("allowedIPs", IpList(allowedAddresses, true));
            string keepAlive = link.Take("keepAlive");
            if (keepAlive.Length != 0)
                peer.Add("keepAlive", Number(keepAlive, 0, 65535));

            var settings = new Dictionary<string, object>
            {
                { "secretKey", privateKey },
                { "address", IpList(localAddresses, true) },
                { "noKernelTun", true },
                { "peers", new[] { peer } }
            };
            string mtu = link.Take("mtu");
            if (mtu.Length != 0)
                settings.Add("mtu", Number(mtu, 576, 65535));
            string reserved = link.Take("reserved");
            if (reserved.Length != 0)
            {
                string[] parts = reserved.Split(',');
                if (parts.Length != 3)
                    throw new FormatException();
                settings.Add("reserved", parts.Select(part => Number(part.Trim(), 0, 255)).ToArray());
            }
            string dns = link.Take("dns", "remoteDNS");
            if (dns.Length != 0)
                settings.Add("remoteDNS", IpList(dns, false));
            return FinishProfile(link, "wireguard", settings, null);
        }

        private static Profile Masque(LinkAddress link)
        {
            var settings = ServerSettings(link);
            string dns = link.Take("dns", "remoteDNS");
            if (dns.Length != 0)
                settings.Add("remoteDNS", IpList(dns, false));
            var masque = new Dictionary<string, object>();
            if (link.Auth.Length != 0)
            {
                KeyValuePair<string, string> credentials = Credentials(link.Auth, false);
                masque.Add("user", credentials.Key);
                masque.Add("pass", credentials.Value);
            }
            string path = link.Take("path");
            if (path.Length != 0 && link.Path != "/")
                throw new FormatException();
            if (path.Length == 0 && link.Path != "/")
                path = DecodeComponent(link.Path);
            if (path.Length != 0)
            {
                ProfileImporter.Clean(path, 2048);
                if (!path.StartsWith("/", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
                    path.IndexOfAny(new[] { '#', '\\', ' ' }) >= 0)
                    throw new FormatException();
                masque.Add("path", path);
            }
            string host = link.Take("host");
            if (host.Length != 0)
                masque.Add("host", ProfileImporter.HostName(host));
            var stream = TlsStream(link, "masque", new[] { "h3", "h2" });
            stream.Add("masqueSettings", masque);
            return FinishProfile(link, "masque", settings, stream);
        }

        private static Dictionary<string, object> TlsStream(LinkAddress link, string method, string[] acceptedAlpn)
        {
            string pin = link.Take("pinSHA256", "pcs");
            string insecure = link.Take("insecure", "allowInsecure");
            if (insecure != "" && insecure != "0" && insecure != "false" &&
                ((insecure != "1" && insecure != "true") || pin.Length == 0))
                throw new NotSupportedException();
            string tls = link.Take("security");
            if (tls.Length != 0 && tls != "tls")
                throw new NotSupportedException();
            var tlsSettings = new Dictionary<string, object>();
            string sni = link.Take("sni");
            if (sni.Length != 0)
                tlsSettings.Add("serverName", ProfileImporter.HostName(sni));
            if (pin.Length != 0)
            {
                string[] pins = pin.Replace(":", "").Split(',');
                if (pins.Length > 4 || pins.Any(value => value.Length != 64 || value.Any(c => !Uri.IsHexDigit(c))))
                    throw new FormatException();
                tlsSettings.Add("pinnedPeerCertSha256", string.Join(",", pins));
            }
            string alpn = link.Take("alpn");
            if (alpn.Length != 0)
            {
                string[] protocols = alpn.Split(',');
                if (protocols.Distinct().Count() != protocols.Length || protocols.Any(value => !acceptedAlpn.Contains(value)))
                    throw new NotSupportedException();
                tlsSettings.Add("alpn", protocols);
            }
            return new Dictionary<string, object>
            {
                { "method", method }, { "security", "tls" }, { "tlsSettings", tlsSettings }
            };
        }

        private static Profile FinishProfile(LinkAddress link, string protocol, object settings, object stream)
        {
            if (link.Query.Count != 0)
                throw new NotSupportedException();
            var outbound = new Dictionary<string, object> { { "protocol", protocol }, { "settings", settings } };
            if (stream != null)
                outbound.Add("streamSettings", stream);
            return new Profile
            {
                Name = ProfileImporter.DisplayName(link.Name, link.Host),
                Host = link.Host,
                Port = link.Port,
                Protocol = protocol,
                Security = stream == null ? "none" : "tls",
                ExtraOutbound = outbound
            };
        }

        private static Dictionary<string, object> ServerSettings(LinkAddress link)
        {
            return new Dictionary<string, object> { { "address", link.Host }, { "port", link.Port } };
        }

        private static KeyValuePair<string, string> Credentials(string userInfo, bool base64Socks)
        {
            string decoded = DecodeComponent(userInfo);
            int separator = decoded.IndexOf(':');
            if (separator < 0 && base64Socks)
            {
                decoded = ProfileImporter.Decode(decoded);
                separator = decoded.IndexOf(':');
            }
            if (separator < 1)
                throw new FormatException();

            string user = ProfileImporter.Clean(decoded.Substring(0, separator), 255);
            string password = ProfileImporter.Clean(decoded.Substring(separator + 1), 512);
            if (base64Socks && (System.Text.Encoding.UTF8.GetByteCount(user) > 255 ||
                password.Length == 0 || System.Text.Encoding.UTF8.GetByteCount(password) > 255))
                throw new FormatException();
            return new KeyValuePair<string, string>(user, password);
        }

        private static string ExpandLegacySocks(string link, string scheme)
        {
            if (scheme != "socks")
                return link;
            int fragment = link.IndexOf('#');
            string payload = fragment < 0 ? link.Substring(8) : link.Substring(8, fragment - 8);
            if (payload.IndexOfAny(new[] { '@', ':', '?' }) >= 0)
                return link;
            string decoded;
            try { decoded = ProfileImporter.Decode(payload); }
            catch (FormatException) { return link; }
            int separator = decoded.LastIndexOf('@');
            if (separator < 1)
                return link;
            return "socks://" + Uri.EscapeDataString(decoded.Substring(0, separator)) + decoded.Substring(separator) +
                (fragment < 0 ? "" : link.Substring(fragment));
        }

        private static string WireGuardKey(string value)
        {
            if (value.Length == 64 && value.All(Uri.IsHexDigit))
                return value;
            string normalized = value.Replace('-', '+').Replace('_', '/');
            if (normalized.Length == 43)
                normalized += "=";
            if (normalized.Length != 44 || normalized[43] != '=' || normalized.Any(char.IsWhiteSpace))
                throw new FormatException();
            byte[] key = Convert.FromBase64String(normalized);
            if (key.Length != 32)
                throw new FormatException();
            return Convert.ToBase64String(key);
        }

        private static string[] IpList(string value, bool permitPrefix)
        {
            string[] input = value.Split(',');
            if (input.Length > 16)
                throw new FormatException();

            var result = new List<string>(input.Length);
            foreach (string item in input)
            {
                string[] parts = item.Trim().Split('/');
                IPAddress ip;
                if (parts.Length > 2 || parts[0].IndexOf('%') >= 0 || !IPAddress.TryParse(parts[0], out ip) ||
                    (!permitPrefix && parts.Length != 1))
                    throw new FormatException();
                string address = ip.ToString();
                if (parts.Length == 2)
                {
                    int maxPrefix = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
                    int prefix = Number(parts[1], 0, maxPrefix);
                    address += "/" + prefix.ToString(CultureInfo.InvariantCulture);
                }
                result.Add(address);
            }
            return result.ToArray();
        }

        private static void RequireNoPath(LinkAddress link)
        {
            if (link.Path != "/")
                throw new NotSupportedException();
        }

        private static string NormalizePortRange(string value)
        {
            string[] entries = value.Replace(':', '-').Split(',');
            if (entries.Length > 32)
                throw new FormatException();
            string[] normalized = new string[entries.Length];
            for (int i = 0; i < entries.Length; i++)
            {
                string[] bounds = entries[i].Split('-');
                int first = Number(bounds[0], 1, 65535);
                if (bounds.Length > 2)
                    throw new FormatException();
                normalized[i] = first.ToString(CultureInfo.InvariantCulture);
                if (bounds.Length == 2)
                    normalized[i] += "-" + Number(bounds[1], first, 65535).ToString(CultureInfo.InvariantCulture);
            }
            return string.Join(",", normalized);
        }

        private static int Number(string value, int minimum, int maximum)
        {
            int number;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) ||
                number < minimum || number > maximum)
                throw new FormatException();
            return number;
        }

        private static string DecodeComponent(string raw)
        {
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] != '%')
                    continue;
                if (i + 2 >= raw.Length || !Uri.IsHexDigit(raw[i + 1]) || !Uri.IsHexDigit(raw[i + 2]))
                    throw new FormatException();
                i += 2;
            }
            return Uri.UnescapeDataString(raw);
        }

        private static LinkAddress ReadAddress(string link, int defaultPort, bool rangeAllowed = false)
        {
            if (link.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\'))
                throw new FormatException();
            string address = link.Substring(link.IndexOf("://", StringComparison.Ordinal) + 3);
            var result = new LinkAddress { Path = "/", Port = defaultPort };
            int position = address.IndexOf('#');
            result.Name = position < 0 ? "" : DecodeComponent(address.Substring(position + 1).Replace("+", " "));
            if (position >= 0)
                address = address.Substring(0, position);

            position = address.IndexOf('?');
            if (position >= 0)
            {
                string query = address.Substring(position + 1);
                address = address.Substring(0, position);
                foreach (string entry in query.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int equals = entry.IndexOf('=');
                    if (equals < 1)
                        throw new FormatException();
                    result.Query.Add(DecodeComponent(entry.Substring(0, equals)), DecodeComponent(entry.Substring(equals + 1)));
                }
            }

            position = address.IndexOf('/');
            if (position >= 0)
            {
                result.Path = address.Substring(position);
                address = address.Substring(0, position);
            }

            position = address.IndexOf('@');
            result.Auth = position < 0 ? "" : address.Substring(0, position);
            if (position >= 0)
            {
                if (position == 0 || address.IndexOf('@', position + 1) >= 0)
                    throw new FormatException();
                address = address.Substring(position + 1);
            }
            ReadHostAndPort(address, rangeAllowed, result);
            return result;
        }

        private static void ReadHostAndPort(string address, bool rangeAllowed, LinkAddress result)
        {
            int portSeparator = address.IndexOf(':');
            if (address.StartsWith("[", StringComparison.Ordinal))
            {
                int end = address.IndexOf(']');
                if (end < 1 || (end + 1 < address.Length && address[end + 1] != ':'))
                    throw new FormatException();
                portSeparator = end + 1 < address.Length ? end + 1 : -1;
            }
            string host = portSeparator < 0 ? address : address.Substring(0, portSeparator);
            if (host.IndexOf('%') >= 0 || (host.StartsWith("[", StringComparison.Ordinal) && host.IndexOf(':') < 0))
                throw new FormatException();
            result.Host = ProfileImporter.HostName(host);
            if (portSeparator < 0)
                return;

            string port = address.Substring(portSeparator + 1);
            if (!rangeAllowed || port.IndexOfAny(new[] { ',', '-' }) < 0)
            {
                result.Port = Number(port, 1, 65535);
                return;
            }
            result.PortRange = NormalizePortRange(port);
            result.Port = Number(result.PortRange.Split(',', '-')[0], 1, 65535);
        }

        private sealed class LinkAddress
        {
            internal readonly Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal string Host;
            internal int Port;
            internal string PortRange = "";
            internal string Path;
            internal string Auth;
            internal string Name;

            internal string Take(string name, string alias = null)
            {
                string first;
                bool present = Query.TryGetValue(name, out first);
                Query.Remove(name);
                string alternative;
                if (alias != null && Query.TryGetValue(alias, out alternative))
                {
                    if (present)
                        throw new FormatException();
                    Query.Remove(alias);
                    return alternative;
                }
                return first ?? "";
            }
        }
    }
}
