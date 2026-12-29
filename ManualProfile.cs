using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace OgConect
{
    internal static class ManualProfile
    {
        internal static Profile Build(Dictionary<string, string> fields)
        {
            var form = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var field in fields)
            {
                string value = field.Value ?? "";
                if (value.Length > 16384 || value.Any(char.IsControl))
                    throw new FormatException("طول یا نویسه‌های یکی از فیلدها معتبر نیست.");
                form[field.Key] = field.Key == "credential" || field.Key == "username" ? value : value.Trim();
            }

            string host;
            try { host = ProfileImporter.HostName(Get(form, "host")); }
            catch (ArgumentException) { throw BadHost(); }
            catch (FormatException) { throw BadHost(); }

            int port;
            string digits = new string(Get(form, "port").Select(AsciiDigit).ToArray());
            if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
                throw new FormatException("درگاه باید عددی از ۱ تا ۶۵۵۳۵ باشد.");

            string name = Get(form, "name");
            if (name.Length > 80 && name != host)
                throw new FormatException("نام سرور باید حداکثر ۸۰ نویسه باشد.");
            string protocol = Get(form, "protocol");
            string credential = Get(form, "credential");
            if (protocol == "vmess" || protocol == "vless")
            {
                Guid id;
                if (!Guid.TryParseExact(credential.Trim(), "D", out id) || id == Guid.Empty)
                    throw new FormatException("شناسهٔ کاربر باید یک UUID معتبر باشد.");
                credential = id.ToString("D");
            }
            else if (protocol != "socks" && protocol != "http" && protocol != "masque" && string.IsNullOrWhiteSpace(credential))
                throw new FormatException("گذرواژه یا کلید سرور را وارد کنید.");

            string endpoint = (host.Contains(":") ? "[" + host + "]" : host) + ":" + port.ToString(CultureInfo.InvariantCulture);
            string link;
            if (protocol == "vmess")
                link = Vmess(form, host, port, credential);
            else
                link = ShareLink(form, protocol, endpoint, credential) + "#" + Escape(name);

            ImportResult parsed = ProfileImporter.Parse(link);
            if (parsed.Profiles.Count != 1 || parsed.Rejected != 0 || parsed.Profiles[0].Protocol != protocol)
                throw new FormatException("تنظیمات سرور معتبر نیست. نوع اتصال، کلید و فیلدهای امنیتی را بررسی کنید.");
            return parsed.Profiles[0];
        }

        private static string Vmess(Dictionary<string, string> form, string host, int port, string credential)
        {
            string network = Get(form, "network", "raw");
            string security = Get(form, "security", "none");
            var data = new
            {
                v = "2", ps = Get(form, "name"), add = host, port = port, id = credential,
                aid = "0", scy = Get(form, "cipher", "auto"), net = network, type = "none",
                path = Get(form, network == "grpc" ? "serviceName" : "path"),
                host = Get(form, "transportHost"), tls = security,
                sni = Get(form, "sni"), fp = Get(form, "fingerprint"), alpn = Get(form, "alpn")
            };
            return "vmess://" + Base64(new JavaScriptSerializer().Serialize(data));
        }

        private static string ShareLink(Dictionary<string, string> form, string protocol, string endpoint, string credential)
        {
            var query = new Dictionary<string, string>();
            string security = Get(form, "security", protocol == "trojan" || protocol == "hysteria" || protocol == "masque" ? "tls" : "none");
            string scheme = protocol;
            string userInfo = Escape(credential);
            switch (protocol)
            {
                case "shadowsocks":
                    string cipher = Get(form, "cipher", "aes-256-gcm");
                    if (cipher.Contains(":")) throw new FormatException("روش رمزنگاری معتبر نیست.");
                    return "ss://" + Base64(cipher + ":" + credential) + "@" + endpoint;
                case "vless":
                case "trojan":
                    string network = Get(form, "network", "raw");
                    query["type"] = network;
                    query["security"] = security;
                    if (protocol == "vless")
                    {
                        query["encryption"] = Get(form, "cipher", "none");
                        query["flow"] = Get(form, "flow");
                    }
                    if (network == "grpc") query["serviceName"] = Get(form, "serviceName");
                    if (network == "ws" || network == "httpupgrade" || network == "xhttp")
                    {
                        query["path"] = Get(form, "path");
                        query["host"] = Get(form, "transportHost");
                    }
                    if (security == "reality")
                    {
                        query["pbk"] = Get(form, "publicKey");
                        query["sid"] = Get(form, "shortId");
                        if (query["pbk"].Length == 0 || Get(form, "sni").Length == 0)
                            throw new FormatException("برای رئالیتی، کلید عمومی و نام سرور را وارد کنید.");
                    }
                    if (security != "none") query["fp"] = Get(form, "fingerprint");
                    break;
                case "socks":
                case "http":
                case "masque":
                    string username = Get(form, "username");
                    if (username.Contains(":") || (username.Length == 0 && credential.Length > 0))
                        throw new FormatException("نام کاربری معتبر وارد کنید. در نام کاربری از دونقطه استفاده نکنید.");
                    userInfo = username.Length == 0 ? "" : Escape(username) + ":" + Escape(credential);
                    if (protocol == "masque")
                    {
                        security = "tls";
                        query["path"] = Get(form, "path");
                        query["host"] = Get(form, "transportHost");
                    }
                    else
                    {
                        if (security != "tls" && security != "none")
                            throw new FormatException("نوع امنیت این پروتکل معتبر نیست.");
                        if (protocol == "http") scheme = security == "tls" ? "https-proxy" : "http-proxy";
                        else scheme = security == "tls" ? "socks5s" : "socks5";
                    }
                    break;
                case "hysteria":
                    scheme = "hysteria2";
                    security = "tls";
                    break;
                case "wireguard":
                    security = "none";
                    query["publickey"] = Get(form, "publicKey");
                    query["address"] = Get(form, "address");
                    if (query["publickey"].Length == 0 || query["address"].Length == 0)
                        throw new FormatException("کلید عمومی و نشانی داخلی وایرگارد را وارد کنید.");
                    break;
                default:
                    throw new FormatException("پروتکل سرور را انتخاب کنید.");
            }
            if (security != "none") query["sni"] = Get(form, "sni");
            if (security == "tls") query["alpn"] = Get(form, "alpn");
            string queryString = string.Join("&", query.Where(pair => pair.Value.Length != 0)
                .Select(pair => pair.Key + "=" + Escape(pair.Value)));
            return scheme + "://" + (userInfo.Length > 0 ? userInfo + "@" : "") + endpoint +
                (queryString.Length == 0 ? "" : "?" + queryString);
        }

        internal static Dictionary<string, string> Read(Profile profile)
        {
            var fields = new Dictionary<string, string>
            {
                { "protocol", profile.Protocol }, { "name", profile.Name }, { "host", profile.Host },
                { "port", profile.Port.ToString(CultureInfo.InvariantCulture) }, { "security", profile.Security },
                { "network", profile.Network ?? "raw" }, { "credential", profile.Credential ?? "" },
                { "cipher", profile.Cipher ?? "" }, { "sni", profile.ServerName ?? "" },
                { "transportHost", profile.TransportHost ?? "" }, { "path", profile.Path ?? "" },
                { "serviceName", profile.ServiceName ?? "" }, { "publicKey", profile.PublicKey ?? "" },
                { "shortId", profile.ShortId ?? "" }, { "flow", profile.Flow ?? "" },
                { "fingerprint", profile.Fingerprint ?? "" }, { "alpn", string.Join(",", profile.Alpn ?? new string[0]) },
                { "username", "" }, { "address", "" }
            };
            if (profile.ExtraOutbound != null) ReadExtra(profile, fields);

            // Refuse the form when it cannot represent an imported option. The link editor keeps it intact.
            Profile roundTrip;
            try { roundTrip = Build(fields); }
            catch (FormatException) { throw new NotSupportedException(); }
            if (ProxyEngine.BuildConfig(profile, 1, "check") != ProxyEngine.BuildConfig(roundTrip, 1, "check"))
                throw new NotSupportedException();
            return fields;
        }

        private static void ReadExtra(Profile profile, Dictionary<string, string> fields)
        {
            var outbound = (Dictionary<string, object>)profile.ExtraOutbound;
            var settings = (Dictionary<string, object>)outbound["settings"];
            if (profile.Protocol == "wireguard")
            {
                var peer = ((Dictionary<string, object>[])settings["peers"])[0];
                fields["credential"] = (string)settings["secretKey"];
                fields["publicKey"] = (string)peer["publicKey"];
                fields["address"] = string.Join(",", (string[])settings["address"]);
                return;
            }
            if (profile.Security == "tls")
            {
                var stream = (Dictionary<string, object>)outbound["streamSettings"];
                var tls = (Dictionary<string, object>)stream["tlsSettings"];
                if (tls.ContainsKey("serverName")) fields["sni"] = (string)tls["serverName"];
                if (tls.ContainsKey("alpn")) fields["alpn"] = string.Join(",", (string[])tls["alpn"]);
                if (profile.Protocol == "hysteria")
                {
                    var serializer = new JavaScriptSerializer();
                    var data = serializer.Deserialize<Dictionary<string, object>>(serializer.Serialize(stream["hysteriaSettings"]));
                    fields["credential"] = (string)data["auth"];
                    return;
                }
                if (profile.Protocol == "masque")
                {
                    settings = (Dictionary<string, object>)stream["masqueSettings"];
                    if (settings.ContainsKey("path")) fields["path"] = (string)settings["path"];
                    if (settings.ContainsKey("host")) fields["transportHost"] = (string)settings["host"];
                }
            }
            if (settings.ContainsKey("user")) fields["username"] = (string)settings["user"];
            if (settings.ContainsKey("pass")) fields["credential"] = (string)settings["pass"];
        }

        private static FormatException BadHost()
        {
            return new FormatException("نشانی سرور باید نام دامنه یا نشانی آی‌پی بدون درگاه و مسیر باشد.");
        }

        private static string Get(Dictionary<string, string> fields, string key, string fallback = "")
        {
            string value;
            return fields.TryGetValue(key, out value) && !string.IsNullOrEmpty(value) ? value : fallback;
        }

        private static string Base64(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string Escape(string value) { return Uri.EscapeDataString(value); }

        private static char AsciiDigit(char digit)
        {
            if (digit >= '۰' && digit <= '۹') return (char)('0' + digit - '۰');
            if (digit >= '٠' && digit <= '٩') return (char)('0' + digit - '٠');
            return digit;
        }
    }
}
