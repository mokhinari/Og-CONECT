using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace OgConect
{
    internal static class SubscriptionJson
    {
        private const string Unsupported = "unsupported-json://";

        internal static string[] Links(string document)
        {
            var parser = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024, RecursionLimit = 20 };
            var result = new List<string>();
            object root = parser.DeserializeObject(document);
            foreach (object item in root as object[] ?? new[] { root })
            {
                var entry = item as Dictionary<string, object>;
                if (entry == null) { result.Add(Unsupported); continue; }
                object entries;
                if (!entry.TryGetValue("outbounds", out entries))
                {
                    Add(entry, result);
                    continue;
                }
                var outbounds = entries as object[];
                if (outbounds == null) { result.Add(Unsupported); continue; }
                foreach (object outbound in outbounds)
                {
                    var map = outbound as Dictionary<string, object>;
                    if (map == null) { result.Add(Unsupported); continue; }
                    string kind = Value(map, "protocol", Value(map, "type"));
                    if (new[] { "direct", "freedom", "blackhole", "block", "dns", "loopback", "selector", "urltest" }.Contains(kind)) continue;
                    Add(map, result);
                }
            }
            return result.ToArray();
        }

        private static void Add(Dictionary<string, object> entry, List<string> result)
        {
            if (result.Count >= 1000) return;
            var settings = Child(entry, "settings");
            object nested;
            if (!settings.TryGetValue("vnext", out nested) && !settings.TryGetValue("servers", out nested))
            {
                result.Add(MapSafely(entry));
                return;
            }
            var nodes = nested as object[];
            if (nodes == null || nodes.Length == 0) { result.Add(Unsupported); return; }
            foreach (var node in nodes.OfType<Dictionary<string, object>>())
            {
                object rawUsers;
                var users = node.TryGetValue("users", out rawUsers) ? rawUsers as object[] : new object[] { null };
                if (users == null) { result.Add(Unsupported); continue; }
                foreach (var user in users)
                {
                    if (result.Count >= 1000) return;
                    var flattened = new Dictionary<string, object>(node);
                    flattened.Remove("users");
                    var account = user as Dictionary<string, object>;
                    if (account != null)
                        foreach (var pair in account)
                            if (pair.Key != "address" && pair.Key != "port") flattened[pair.Key] = pair.Value;
                    var copy = new Dictionary<string, object>(entry);
                    copy["settings"] = flattened;
                    result.Add(MapSafely(copy));
                }
            }
        }

        private static string MapSafely(Dictionary<string, object> entry)
        {
            try { return Map(entry) ?? Unsupported; }
            catch (UriFormatException) { return Unsupported; }
        }

        private static string Map(Dictionary<string, object> entry)
        {
            string xrayType = Value(entry, "protocol");
            bool xray = xrayType.Length > 0;
            string type = xray ? xrayType : Value(entry, "type");
            var options = Child(entry, "streamSettings");
            var settings = xray ? Child(entry, "settings") : entry;
            if ((xray && entry.ContainsKey("streamSettings") && !(entry["streamSettings"] is Dictionary<string, object>))
                || (!xray && entry.ContainsKey("tls") && !(entry["tls"] is Dictionary<string, object>))
                || (xray && options.ContainsKey("security") && !(options["security"] is string))) return null;
            var tls = xray ? Child(options, "tlsSettings") : Child(entry, "tls");
            if (!xray && tls.ContainsKey("enabled") && !(tls["enabled"] is bool)) return null;
            var reality = xray ? Child(options, "realitySettings") : Child(tls, "reality");
            if (True(tls, "insecure") || True(tls, "allowInsecure") ||
                HasAny(tls, "certificates", "certificate", "certificate_path", "certificate_public_key_sha256",
                    "pinSHA256", "pinnedPeerCertSha256", "pinnedPeerCertificateChainSha256"))
                return null;
            if (HasAny(entry, "proxySettings", "sendThrough", "detour", "bind_interface", "bind_address", "multiplex")
                || HasAny(options, "sockopt", "finalmask") || HasAny(tls, "ech", "echConfigList") || HasAny(reality, "mldsa65Verify"))
                return null;

            string address = Value(settings, xray ? "address" : "server");
            string port = Value(settings, xray ? "port" : "server_port");
            int portNumber;
            if (address.Length == 0 || address.IndexOfAny(new[] { '/', '?', '#', '@' }) >= 0
                || !int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out portNumber)
                || portNumber < 1 || portNumber > 65535) return null;
            if (address.Contains(":") && !address.StartsWith("[")) address = "[" + address + "]";
            string endpoint = address + ":" + port;
            string tag = Value(entry, "tag", type);
            string fragment = "#" + Escape(tag);
            string security = xray ? Value(options, "security", "none")
                : True(reality, "enabled") ? "reality" : True(tls, "enabled") ? "tls" : "none";
            if (security != "none" && security != "tls" && security != "reality") return null;
            var transport = Child(entry, "transport");
            string network = xray ? Value(options, "method", Value(options, "network", "tcp")) : Value(transport, "type", "tcp");
            string mode = network == "raw" ? "tcp" : network;
            if (xray)
            {
                if (network == "raw" || network == "tcp")
                {
                    if (Value(Child(Child(options, "rawSettings"), "header"), "type", "none") != "none"
                        || Value(Child(Child(options, "tcpSettings"), "header"), "type", "none") != "none") return null;
                }
                transport = Child(options, network + "Settings");
            }
            string host = Value(transport, "host", Value(Child(transport, "headers"), "Host"));
            string path = Value(transport, "path");
            string serviceName = Value(transport, xray ? "serviceName" : "service_name");
            string authority = Value(transport, "authority");
            string serverName = Value(tls, xray ? "serverName" : "server_name");
            string fingerprint = xray ? Value(tls, "fingerprint") : Value(Child(tls, "utls"), "fingerprint");
            string[] alpn = ArrayOfStrings(tls, "alpn");
            string id = Value(settings, xray ? "id" : "uuid");

            if (type == "hysteria2" || (xray && type == "hysteria" && Value(settings, "version") == "2"))
            {
                if (security != "tls" || (xray && network != "hysteria")) return null;
                string auth = Value(xray ? Child(options, "hysteriaSettings") : settings, xray ? "auth" : "password");
                if (auth.Length == 0) return null;
                string query = "?sni=" + Escape(serverName);
                if (alpn.Length > 0) query += "&alpn=" + Escape(string.Join(",", alpn));
                var obfs = Child(settings, "obfs");
                if (!xray && obfs.Count > 0)
                    query += "&obfs=" + Escape(Value(obfs, "type")) + "&obfs-password=" + Escape(Value(obfs, "password"));
                return "hysteria2://" + Escape(auth) + "@" + endpoint + query + fragment;
            }
            if (xray && type == "masque")
            {
                if (security != "tls" || network != "masque") return null;
                string user = Value(transport, "user");
                string pass = Value(transport, "pass");
                string credentials = user.Length == 0 && pass.Length == 0 ? "" : Escape(user) + ":" + Escape(pass) + "@";
                string query = "?sni=" + Escape(serverName) + "&path=" + Escape(path) + "&host=" + Escape(host);
                if (alpn.Length > 0) query += "&alpn=" + Escape(string.Join(",", alpn));
                var resolvers = ArrayOfStrings(settings, "remoteDNS");
                if (resolvers.Length > 0) query += "&remoteDNS=" + Escape(string.Join(",", resolvers));
                return "masque://" + credentials + endpoint + query + fragment;
            }
            if (type == "vmess")
            {
                if (security == "reality") return null;
                var fields = new Dictionary<string, object> {
                    { "v", "2" }, { "ps", tag }, { "add", address }, { "port", port }, { "id", id },
                    { "aid", Value(settings, xray ? "alterId" : "alter_id", "0") }, { "scy", Value(settings, "security", "auto") },
                    { "net", mode }, { "tls", security }, { "sni", serverName }, { "alpn", string.Join(",", alpn) },
                    { "fp", fingerprint }, { "host", host }, { "path", mode == "grpc" ? serviceName : path }
                };
                return "vmess://" + Base64(new JavaScriptSerializer().Serialize(fields));
            }
            if (type == "shadowsocks")
            {
                if (HasAny(settings, "plugin", "plugin_opts") || security != "none" || mode != "tcp") return null;
                return "ss://" + Base64(Value(settings, "method") + ":" + Value(settings, "password")) + "@" + endpoint + fragment;
            }
            if (type == "socks" || type == "http")
            {
                if (mode != "tcp" || security == "reality" || HasAny(settings, "headers")) return null;
                if (type == "socks" && (security != "none" || Value(settings, "version", "5") != "5")) return null;
                if (security == "tls" && serverName.Length > 0 && !string.Equals(serverName, address, StringComparison.OrdinalIgnoreCase)) return null;
                string user = Value(settings, xray ? "user" : "username");
                string pass = Value(settings, xray ? "pass" : "password");
                string credential = user.Length == 0 && pass.Length == 0 ? "" : Escape(user) + ":" + Escape(pass) + "@";
                return (type == "socks" ? "socks5" : security == "tls" ? "https-proxy" : "http-proxy")
                    + "://" + credential + endpoint + fragment;
            }
            if (type != "vless" && type != "trojan") return null;
            var args = new Dictionary<string, string> {
                { "type", mode }, { "security", security }, { "sni", serverName }, { "fp", fingerprint },
                { "alpn", string.Join(",", alpn) }, { "host", host }, { "path", path }, { "serviceName", serviceName },
                { "authority", authority }, { "mode", Value(transport, "mode") }
            };
            if (mode == "grpc" && True(transport, "multiMode")) args["mode"] = "multi";
            if (security == "reality")
            {
                args["sni"] = xray ? Value(reality, "serverName") : serverName;
                args["fp"] = xray ? Value(reality, "fingerprint") : fingerprint;
                args["pbk"] = xray ? Value(reality, "password", Value(reality, "publicKey")) : Value(reality, "public_key");
                args["sid"] = Value(reality, xray ? "shortId" : "short_id");
                args["spx"] = Value(reality, "spiderX");
            }
            if (type == "vless") { args["encryption"] = Value(settings, "encryption", "none"); args["flow"] = Value(settings, "flow"); }
            string protocolQuery = string.Join("&", args.Where(pair => pair.Value.Length > 0)
                .Select(pair => pair.Key + "=" + Escape(pair.Value)));
            return type + "://" + Escape(type == "vless" ? id : Value(settings, "password")) + "@" + endpoint + "?" + protocolQuery + fragment;
        }

        private static bool HasAny(Dictionary<string, object> map, params string[] keys)
        {
            return keys.Any(map.ContainsKey);
        }

        private static Dictionary<string, object> Child(Dictionary<string, object> map, string key)
        {
            object value;
            return map.TryGetValue(key, out value) && value is Dictionary<string, object>
                ? (Dictionary<string, object>)value : new Dictionary<string, object>();
        }

        private static string Value(Dictionary<string, object> map, string key, string fallback = "")
        {
            object value;
            if (!map.TryGetValue(key, out value)) return fallback;
            return value is string || value is int || value is long
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : fallback;
        }

        private static bool True(Dictionary<string, object> map, string key)
        {
            object value;
            return map.TryGetValue(key, out value) && value is bool && (bool)value;
        }

        private static string[] ArrayOfStrings(Dictionary<string, object> map, string key)
        {
            object value;
            return map.TryGetValue(key, out value) && value is object[] ? ((object[])value).OfType<string>().ToArray() : new string[0];
        }

        private static string Escape(string value) { return Uri.EscapeDataString(value); }
        private static string Base64(string value) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)); }
    }
}
