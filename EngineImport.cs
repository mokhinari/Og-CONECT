using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Web.Script.Serialization;

namespace OgConect
{
    public sealed class Profile
    {
        public string Name { get; internal set; }
        public string Protocol { get; internal set; }
        public string Host { get; internal set; }
        public int Port { get; internal set; }
        internal string SourceLink { get; set; }
        internal object ExtraOutbound { get; set; }

        internal string Credential { get; set; }
        internal string Cipher { get; set; }
        internal string Network { get; set; }
        internal string Security { get; set; }
        internal string ServerName { get; set; }
        internal string TransportHost { get; set; }
        internal string Path { get; set; }
        internal string ServiceName { get; set; }
        internal string Authority { get; set; }
        internal bool MultiMode { get; set; }
        internal string[] Alpn { get; set; }
        internal string Fingerprint { get; set; }
        internal string PublicKey { get; set; }
        internal string ShortId { get; set; }
        internal string SpiderPath { get; set; }
        internal string Flow { get; set; }
        internal string XhttpMode { get; set; }

        public override string ToString()
        {
            return Name;
        }
    }

    public sealed class ImportResult
    {
        public List<Profile> Profiles { get; private set; }
        public int Rejected { get; internal set; }
        public int Unsupported { get; internal set; }
        internal Quota Usage {get;set;}

        internal ImportResult()
        {
            Profiles = new List<Profile>();
        }
    }

    public static class ProfileImporter
    {
        private const int MaximumBytes = 2 * 1024 * 1024;
        private const int MaximumProfileLength = 16384;
        private const int MaximumProfiles = 1000;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly char[] Separators = { '\r', '\n' };
        private static readonly char[] SplitAuthority = { '/', '?', '#' };

        public static ImportResult Parse(string input)
        {
            var result = new ImportResult();
            if (String.IsNullOrWhiteSpace(input))
                return result;
            if (input.Length > MaximumBytes)
                throw new InvalidOperationException("The import is too large.");

            input = input.Trim().TrimStart('\uFEFF').TrimStart();
            if (!IsJson(input) && input.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                try
                {
                    input = Decode(input);
                }
                catch (FormatException)
                {
                    result.Rejected++;
                    return result;
                }
            }

            string[] entries;
            try
            {
                entries = IsJson(input) ? SubscriptionJson.Links(input) :
                    input.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            }
            catch (FormatException)
            {
                result.Rejected++;
                return result;
            }
            catch (ArgumentException)
            {
                result.Rejected++;
                return result;
            }
            catch (InvalidOperationException)
            {
                result.Rejected++;
                return result;
            }

            foreach (string line in entries)
            {
                string link = line.Trim().TrimStart('\uFEFF').TrimStart();
                if (link.Length == 0 || link[0] == '#')
                    continue;
                if (result.Profiles.Count >= MaximumProfiles || link.Length > MaximumProfileLength)
                {
                    result.Rejected++;
                    continue;
                }

                try
                {
                    Profile profile = ParseLink(link);
                    profile.SourceLink = link;
                    result.Profiles.Add(profile);
                }
                catch (NotSupportedException)
                {
                    result.Rejected++;
                    result.Unsupported++;
                }
                catch (FormatException)
                {
                    result.Rejected++;
                }
                catch (ArgumentException)
                {
                    result.Rejected++;
                }
                catch (InvalidOperationException)
                {
                    result.Rejected++;
                }
            }

            return result;
        }

        private static bool IsJson(string input)
        {
            return input.Length > 0 && (input[0] == '{' || input[0] == '[');
        }

        public static bool IsSubscriptionUrl(string input)
        {
            return SubscriptionSource(input) != null;
        }

        internal static string SubscriptionSource(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) return null;
            string value = input.Trim().TrimStart('\uFEFF').TrimStart();
            if (value.Length > MaximumProfileLength || value.IndexOfAny(Separators) >= 0 ||
                !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;

            // The fragment is a display label. Keep the original signed path and query intact.
            int label = value.IndexOf('#');
            string source = label < 0 ? value : value.Substring(0, label);
            Uri address;
            if (!Uri.TryCreate(source, UriKind.Absolute, out address) ||
                address.Scheme != Uri.UriSchemeHttps || address.Host.Length == 0 || address.UserInfo.Length != 0)
                return null;
            return source;
        }

        public static async Task<ImportResult> ImportAsync(string input)
        {
            if (input == null)
                return Parse(input);
            if (input.Length > MaximumBytes)
                throw new InvalidOperationException("The import is too large.");

            string trimmed = input.Trim().TrimStart('\uFEFF').TrimStart();
            string address = SubscriptionSource(trimmed);
            if (address == null)
                return Parse(trimmed);

            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            using (var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false,
                UseDefaultCredentials = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            })
            using (var client = new HttpClient(handler))
            {
                try
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Og-CONECT/" +
                        typeof(ProfileImporter).Assembly.GetName().Version.ToString(3));
                    using (var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                            throw new InvalidOperationException("The subscription server rejected the request.");
                        if (response.Content.Headers.ContentLength > MaximumBytes)
                            throw new InvalidOperationException("The subscription is too large.");

                        using (timeout.Token.Register(response.Dispose))
                        using (Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var content = new MemoryStream())
                        {
                            var buffer = new byte[8192];
                            int count;
                            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
                            {
                                if (content.Length + count > MaximumBytes)
                                    throw new InvalidOperationException("The subscription is too large.");
                                content.Write(buffer, 0, count);
                            }
                            var result=Parse(StrictUtf8.GetString(content.GetBuffer(), 0, (int)content.Length));
                            result.Usage=Quota.From(response);
                            return result;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw new InvalidOperationException("The subscription request timed out.");
                }
                catch (HttpRequestException)
                {
                    throw new InvalidOperationException("The subscription could not be reached over HTTPS.");
                }
                catch (IOException)
                {
                    if (timeout.IsCancellationRequested)
                        throw new InvalidOperationException("The subscription request timed out.");
                    throw new InvalidOperationException("The subscription download could not be completed.");
                }
                catch (ObjectDisposedException)
                {
                    throw new InvalidOperationException("The subscription request timed out.");
                }
                catch (DecoderFallbackException)
                {
                    throw new InvalidOperationException("The subscription text is invalid.");
                }
            }
        }

        private static Profile ParseLink(string link)
        {
            int delimiter = link.IndexOf("://", StringComparison.Ordinal);
            if (delimiter < 1)
                throw new FormatException();

            string protocol = link.Substring(0, delimiter).ToLowerInvariant();
            if (protocol == "vmess")
                return ParseVmess(link.Substring(delimiter + 3));
            if (protocol == "ss")
                return ParseShadowsocks(link.Substring(delimiter + 3));
            if (protocol == "vless" || protocol == "trojan")
                return ParseUri(link, protocol);
            Profile extra = ExtraProfiles.Parse(link, protocol);
            if (extra != null)
                return extra;
            throw new NotSupportedException();
        }

        private static Profile ParseVmess(string payload)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = MaximumProfileLength, RecursionLimit = 12 };
            var values = json.DeserializeObject(Decode(payload)) as Dictionary<string, object>;
            if (values == null)
                throw new FormatException();

            string alterId = Field(values, "aid");
            if (alterId.Length != 0 && alterId != "0")
                throw new NotSupportedException();

            string network = NetworkName(Field(values, "net"));
            string header = Field(values, "type");
            if (network == "raw" && header.Length != 0 && header != "none")
                throw new NotSupportedException();

            string cipher = Default(Field(values, "scy"), "auto").ToLowerInvariant();
            if (!Allowed(cipher, "auto", "aes-128-gcm", "chacha20-poly1305"))
                throw new NotSupportedException();

            string host = HostName(Field(values, "add"));
            var profile = new Profile
            {
                Name = DisplayName(Field(values, "ps"), host),
                Protocol = "vmess",
                Host = host,
                Port = PortNumber(Field(values, "port")),
                Credential = Uuid(Field(values, "id")),
                Cipher = cipher,
                Network = network,
                Security = SecurityName(Field(values, "tls"), "none"),
                ServerName = Field(values, "sni"),
                TransportHost = Field(values, "host"),
                Path = Field(values, "path"),
                ServiceName = Field(values, "path"),
                MultiMode = header == "multi",
                Alpn = List(Field(values, "alpn")),
                Fingerprint = Field(values, "fp")
            };

            ValidateTransport(profile);
            // Some VMess links supply only a WS Host for a TLS endpoint addressed by IP.
            IPAddress address;
            if (profile.Network == "ws" && profile.Security == "tls" && profile.ServerName.Length == 0 &&
                IPAddress.TryParse(profile.Host, out address) &&
                Uri.CheckHostName(profile.TransportHost) == UriHostNameType.Dns)
                profile.ServerName = HostName(profile.TransportHost);
            return profile;
        }

        private static Profile ParseUri(string link, string protocol)
        {
            Uri uri;
            if (!Uri.TryCreate(link, UriKind.Absolute, out uri) || uri.UserInfo.Length == 0 ||
                (uri.AbsolutePath != "/" && uri.AbsolutePath.Length != 0))
                throw new FormatException();

            var query = HttpUtility.ParseQueryString(uri.Query);
            if (!string.IsNullOrEmpty(query["pinSHA256"]) || !string.IsNullOrEmpty(query["pcs"]) ||
                !string.IsNullOrEmpty(query["pinnedPeerCertSha256"]))
                throw new NotSupportedException();
            string network = NetworkName(query["type"]);
            if (network == "raw" && !Allowed(Default(query["headerType"], "none"), "none"))
                throw new NotSupportedException();

            string credential = Clean(Uri.UnescapeDataString(uri.UserInfo), 512);
            string security = SecurityName(query["security"], protocol == "trojan" ? "tls" : "none");
            string host = HostName(uri.IdnHost);
            var profile = new Profile
            {
                Name = DisplayName(Uri.UnescapeDataString(uri.Fragment.TrimStart('#')), host),
                Protocol = protocol,
                Host = host,
                Port = PortNumber(UriPort(uri, link)),
                Credential = protocol == "vless" ? Uuid(credential) : credential,
                Cipher = Default(query["encryption"], "none"),
                Network = network,
                Security = security,
                ServerName = query["sni"],
                TransportHost = query["host"],
                Path = query["path"],
                ServiceName = query["serviceName"],
                Authority = query["authority"],
                MultiMode = query["mode"] == "multi",
                Alpn = List(query["alpn"]),
                Fingerprint = query["fp"],
                PublicKey = query["pbk"],
                ShortId = query["sid"],
                SpiderPath = query["spx"],
                Flow = query["flow"],
                XhttpMode = query["mode"]
            };

            if (protocol == "vless")
                ValidateVlessEncryption(profile.Cipher);
            if (protocol == "trojan" && security == "none")
                throw new NotSupportedException();
            if (!String.IsNullOrEmpty(profile.Flow) &&
                (protocol != "vless" || profile.Network != "raw" || security == "none" ||
                    !Allowed(profile.Flow, "xtls-rprx-vision", "xtls-rprx-vision-udp443")))
                throw new NotSupportedException();
            if (!String.IsNullOrEmpty(query["extra"]) || !String.IsNullOrEmpty(query["pqv"]))
                throw new NotSupportedException();

            ValidateTransport(profile);
            return profile;
        }

        private static void ValidateVlessEncryption(string value)
        {
            if (value == "none")
                return;

            string[] segments = Clean(value, 6600).Split('.');
            if (segments.Length < 4 || segments.Length > 10 || segments[0] != "mlkem768x25519plus" ||
                !Allowed(segments[1], "native", "xorpub", "random") ||
                !Allowed(segments[2], "1rtt", "0rtt"))
                throw new NotSupportedException();

            foreach (string key in segments.Skip(3))
            {
                if ((key.Length != 43 && key.Length != 1579) || key.Any(c => !IsBase64Url(c)))
                    throw new NotSupportedException();
            }
        }

        private static Profile ParseShadowsocks(string address)
        {
            int fragmentStart = address.IndexOf('#');
            string name = fragmentStart < 0 ? "" : Uri.UnescapeDataString(address.Substring(fragmentStart + 1));
            if (fragmentStart >= 0)
                address = address.Substring(0, fragmentStart);

            int queryStart = address.IndexOf('?');
            if (queryStart >= 0)
            {
                if (address.Substring(queryStart + 1).Length != 0)
                    throw new NotSupportedException();
                address = address.Substring(0, queryStart);
            }

            address = address.TrimEnd('/');
            if (address.IndexOf('@') < 0)
                address = Decode(address);
            int at = address.LastIndexOf('@');
            if (at < 1)
                throw new FormatException();

            string user = Uri.UnescapeDataString(address.Substring(0, at));
            if (user.IndexOf(':') < 0)
                user = Decode(user);

            int passwordStart = user.IndexOf(':');
            if (passwordStart < 1 || passwordStart == user.Length - 1)
                throw new FormatException();

            string method = user.Substring(0, passwordStart).ToLowerInvariant();
            if (!Allowed(method, "aes-128-gcm", "aes-256-gcm", "chacha20-ietf-poly1305",
                "2022-blake3-aes-128-gcm", "2022-blake3-aes-256-gcm", "2022-blake3-chacha20-poly1305"))
                throw new NotSupportedException();

            string authority = address.Substring(at + 1);
            Uri uri;
            if (!Uri.TryCreate("ss://" + authority, UriKind.Absolute, out uri) ||
                uri.UserInfo.Length != 0 || (uri.AbsolutePath != "/" && uri.AbsolutePath != "") ||
                uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new FormatException();

            string host = HostName(uri.IdnHost);
            return new Profile
            {
                Name = DisplayName(name, host),
                Protocol = "shadowsocks",
                Host = host,
                Port = PortNumber(UriPort(uri, "ss://" + authority)),
                Credential = Clean(user.Substring(passwordStart + 1), 512),
                Cipher = method,
                Network = "raw",
                Security = "none",
                Alpn = new string[0]
            };
        }

        private static string UriPort(Uri uri, string link)
        {
            string authority = link.Substring(link.IndexOf("://", StringComparison.Ordinal) + 3);
            int authorityEnd = authority.IndexOfAny(SplitAuthority);
            if (authorityEnd >= 0)
                authority = authority.Substring(0, authorityEnd);
            authority = authority.Substring(authority.LastIndexOf('@') + 1);
            int portStart = authority.LastIndexOf(':');
            if (portStart < 0 || authority.IndexOf(']') > portStart)
                throw new FormatException();
            return uri.Port.ToString(CultureInfo.InvariantCulture);
        }

        private static void ValidateTransport(Profile profile)
        {
            if (profile.Security == "reality" && profile.Protocol == "vmess")
                throw new NotSupportedException();

            profile.ServerName = String.IsNullOrEmpty(profile.ServerName) ? "" : HostName(profile.ServerName);
            profile.TransportHost = Clean(profile.TransportHost, 255);
            profile.Path = Default(Clean(profile.Path, 2048), "/");
            profile.Authority = Clean(profile.Authority, 255);
            profile.ServiceName = Clean(profile.ServiceName, 255);
            profile.SpiderPath = Default(Clean(profile.SpiderPath, 2048), "/");
            profile.Fingerprint = Clean(profile.Fingerprint, 32);
            if (profile.Fingerprint.Length != 0 &&
                !Allowed(profile.Fingerprint, "chrome", "firefox", "safari", "ios", "android",
                    "edge", "360", "qq", "random", "randomized"))
                throw new NotSupportedException();

            if (profile.Network == "xhttp")
            {
                profile.XhttpMode = Default(profile.XhttpMode, "auto");
                if (!Allowed(profile.XhttpMode, "auto", "packet-up", "stream-up", "stream-one"))
                    throw new NotSupportedException();
            }

            if (profile.Security != "reality")
                return;

            profile.PublicKey = Clean(profile.PublicKey, 64);
            profile.ShortId = Clean(profile.ShortId, 16);
            if (profile.ServerName.Length == 0 || profile.PublicKey.Length != 43 ||
                profile.PublicKey.Any(c => !IsBase64Url(c)) ||
                profile.ShortId.Length % 2 != 0 || profile.ShortId.Any(c => !Uri.IsHexDigit(c)))
                throw new FormatException();
            profile.Fingerprint = Default(profile.Fingerprint, "chrome");
        }

        private static bool IsBase64Url(char c)
        {
            return c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c >= '0' && c <= '9' ||
                c == '_' || c == '-';
        }

        private static string NetworkName(string value)
        {
            switch (Default(value, "tcp").ToLowerInvariant())
            {
                case "tcp":
                case "raw":
                    return "raw";
                case "ws":
                case "grpc":
                case "httpupgrade":
                    return value.ToLowerInvariant();
                case "splithttp":
                case "xhttp":
                    return "xhttp";
                default:
                    throw new NotSupportedException();
            }
        }

        private static string SecurityName(string value, string fallback)
        {
            string security = Default(value, fallback).ToLowerInvariant();
            if (!Allowed(security, "none", "tls", "reality"))
                throw new NotSupportedException();
            return security;
        }

        internal static string HostName(string value)
        {
            if (String.IsNullOrWhiteSpace(value))
                throw new FormatException();
            value = value.Trim();
            if (value.StartsWith("[", StringComparison.Ordinal) && value.EndsWith("]", StringComparison.Ordinal))
                value = value.Substring(1, value.Length - 2);

            IPAddress ip;
            if (IPAddress.TryParse(value, out ip) && value.IndexOf('%') < 0)
                return ip.ToString();

            value = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(value);
            if (value.Length > 253 || Uri.CheckHostName(value) != UriHostNameType.Dns)
                throw new FormatException();
            return value;
        }

        private static int PortNumber(string value)
        {
            int port;
            if (!Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port) ||
                port < 1 || port > 65535)
                throw new FormatException();
            return port;
        }

        private static string Default(string value, string fallback)
        {
            return String.IsNullOrEmpty(value) ? fallback : value;
        }

        private static string Uuid(string value)
        {
            Guid id;
            if (!Guid.TryParseExact(value, "D", out id) || id == Guid.Empty)
                throw new FormatException();
            return id.ToString("D");
        }

        private static bool Allowed(string value, params string[] values)
        {
            return Array.IndexOf(values, value) >= 0;
        }

        private static string Field(Dictionary<string, object> values, string field)
        {
            object value;
            if (!values.TryGetValue(field, out value) || value == null)
                return "";
            if (value is string || value is int || value is long)
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            throw new FormatException();
        }

        internal static string Clean(string value, int maximum)
        {
            value = value ?? "";
            if (value.Length > maximum || value.Any(Char.IsControl))
                throw new FormatException();
            return value;
        }

        internal static string DisplayName(string value, string fallback)
        {
            value = new string(value.Where(c => !Char.IsControl(c) && Char.GetUnicodeCategory(c) != UnicodeCategory.Format).Take(80).ToArray()).Trim();
            return Default(value, fallback);
        }

        private static string[] List(string value)
        {
            return Clean(value, 128).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(item => item.Trim()).Where(item => item.Length > 0).ToArray();
        }

        internal static string Decode(string data)
        {
            data = new string(data.Where(c => !Char.IsWhiteSpace(c)).ToArray()).Replace('-', '+').Replace('_', '/');
            data += new string('=', (4 - data.Length % 4) % 4);
            try
            {
                return StrictUtf8.GetString(Convert.FromBase64String(data)).TrimStart('\uFEFF');
            }
            catch (DecoderFallbackException)
            {
                throw new FormatException();
            }
        }
    }
}
