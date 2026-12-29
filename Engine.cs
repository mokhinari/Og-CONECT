using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace OgConect
{
    public sealed partial class ProxyEngine : IDisposable
    {
        internal const string ProbeUrl = "https://www.gstatic.com/generate_204";
        private readonly object gate = new object();
        private readonly string corePath;
        private CoreSession active;
        private bool disposed;
        internal bool EnableTunnel;
        internal int TunPort;
        internal string TunSecret;

        public static string DefaultCorePath
        {
            get { return Path.Combine(Bundle.Root, "core", "xray.exe"); }
        }

        public ProxyEngine(string corePath)
        {
            this.corePath = Path.GetFullPath(corePath);
            if (this.corePath.Length < 4 || this.corePath[1] != ':' || this.corePath.IndexOf(':', 2) >= 0 ||
                !String.Equals(Path.GetFileName(this.corePath), "xray.exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The core must be a local Xray executable.");
        }

        public int Port
        {
            get { lock (gate) { return active == null || active.Gateway == null ? 0 : active.Gateway.Port; } }
        }

        internal void Totals(out long down,out long up)
        {
            lock(gate){
                var gateway=active==null?null:active.Gateway;
                down=gateway==null?0:gateway.TotalDown;
                up=gateway==null?0:gateway.TotalUp;
            }
        }
        public bool IsRunning
        {
            get { lock (gate) { return active != null && !active.Process.HasExited && active.Gateway != null && active.Gateway.IsListening; } }
        }

        public Task StartAsync(Profile profile)
        {
            return StartAsync(profile, new Routing());
        }

        internal async Task StartAsync(Profile profile, Routing routing)
        {
            if (profile == null)
                throw new ArgumentNullException("profile");

            CoreSession session;
            string password = SessionPassword();
            lock (gate)
            {
                if (disposed)
                    throw new ObjectDisposedException("ProxyEngine");
                if (active != null)
                    throw new InvalidOperationException("Disconnect the current server first.");
                session = Launch(profile, password, routing);
                active = session;
            }

            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                while (stopwatch.Elapsed < TimeSpan.FromSeconds(12))
                {
                    lock (gate)
                    {
                        if (active != session)
                            throw new InvalidOperationException("Connection setup stopped.");
                        if (session.Process.HasExited)
                            throw new InvalidOperationException("The proxy core rejected the profile or failed to start.");
                        if (NativeCore.OwnsLoopbackListener(session.Process.Id, session.Port))
                        {
                            session.OpenGateway(password);
                            return;
                        }
                    }
                    await Task.Delay(100).ConfigureAwait(false);
                }
                throw new InvalidOperationException("The proxy core did not open its local port.");
            }
            catch
            {
                lock (gate)
                {
                    if (active == session)
                        StopSession();
                }
                throw;
            }
        }

        internal async Task<bool> SwitchAsync(Profile profile, Routing routing,
            Func<ProxyEngine, Task<bool>> probe, Func<bool> canCommit)
        {
            CoreSession previous;
            lock (gate)
            {
                if (!IsRunning) return false;
                previous = active;
            }
            using (var candidate = new ProxyEngine(corePath))
            {
                await candidate.StartAsync(profile, routing);
                if (!await probe(candidate) || !canCommit()) return false;
                lock (gate)
                {
                    if (active != previous || !IsRunning || !candidate.IsRunning) return false;
                    // Keep the same Windows proxy port and recovery journal.
                    candidate.active.TakeOverGateway(previous);
                    active = candidate.active;
                    candidate.active = previous;
                }
            }
            return true;
        }

        public void Stop()
        {
            lock (gate)
            {
                StopSession();
            }
        }

        internal HttpClient CreateTestClient()
        {
            CoreSession session;
            var client = CreateTestClient(out session);
            if (client == null) throw new InvalidOperationException("No active tunnel");
            client.Timeout = TimeSpan.FromSeconds(45);
            client.MaxResponseContentBufferSize = NetworkTests.DownloadBytes;
            return client;
        }

        private HttpClient CreateTestClient(out CoreSession session)
        {
            lock (gate)
            {
                session = active;
                if (session == null || session.Gateway == null || session.Process.HasExited ||
                    !NativeCore.OwnsLoopbackListener(session.Process.Id, session.Port))
                    return null;
            }

            var proxyUri = new Uri("http://127.0.0.1:" + session.Gateway.Port);
            var handler = new HttpClientHandler
            {
                UseProxy = true,
                Proxy = new WebProxy(proxyUri),
                UseCookies = false,
                UseDefaultCredentials = false,
                AllowAutoRedirect = false
            };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        }

        public async Task<bool> ProbeAsync()
        {
            CoreSession session;
            using (var client = CreateTestClient(out session))
            {
                if (client == null) return false;
                try
                {
                    using (var response = await client.GetAsync(ProbeUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        lock (gate)
                        {
                            return active == session && !session.Process.HasExited &&
                                response.StatusCode == HttpStatusCode.NoContent;
                        }
                    }
                }
                catch (HttpRequestException)
                {
                    return false;
                }
                catch (TaskCanceledException)
                {
                    return false;
                }
            }
        }

        private void StopSession()
        {
            CoreSession session = active;
            active = null;
            if (session != null)
                session.Dispose();
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                StopSession();
            }
        }

        private static string SessionPassword()
        {
            var random = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(random);
            return Convert.ToBase64String(random);
        }

        private CoreSession Launch(Profile profile, string password, Routing routing)
        {
            if (!File.Exists(corePath))
                throw new InvalidOperationException("The bundled proxy core is missing.");

            CoreSession session = null;
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.ExclusiveAddressUse = true;
                int port;
                try
                {
                    listener.Start();
                    port = ((IPEndPoint)listener.LocalEndpoint).Port;
                }
                finally
                {
                    listener.Stop();
                }
                bool clock=NetworkClock(profile);
                string path=clock?ClockCore:corePath;
                session = new CoreSession(path, port,clock);
                TunPort=0;
                if(EnableTunnel){
                    var extra=new TcpListener(IPAddress.Loopback,0);
                    try {
                        extra.Start();
                        TunPort=((IPEndPoint)extra.LocalEndpoint).Port;
                        if(TunPort==port)throw new IOException();
                    } finally {extra.Stop();}
                    TunSecret=SessionPassword();
                }
                session.Start(path, clock?VmConfig(profile,session.Port,password,routing,TunPort,TunSecret):MakeConfig(profile, session.Port, password, routing, TunPort,TunSecret));
                return session;
            }
            catch (IOException)
            {
                throw new InvalidOperationException("The proxy core could not read its configuration.");
            }
            catch (UnauthorizedAccessException)
            {
                throw new InvalidOperationException("Windows denied access to the bundled proxy core.");
            }
            catch (Win32Exception)
            {
                throw new InvalidOperationException("Windows could not launch or supervise the proxy core.");
            }
            finally
            {
                if (session != null && !session.Started)
                    session.Dispose();
            }
        }

        internal static string BuildConfig(Profile profile, int port, string password = null, Routing routing = null)
        {
            return MakeConfig(profile,port,password,routing,0,null);
        }
        internal static string MakeConfig(Profile profile,int port,string password,Routing routing,int socksPort,string secret)
        {
            var proxy = profile.ExtraOutbound == null ? MakeOutbound(profile) :
                new Dictionary<string, object>((Dictionary<string, object>)profile.ExtraOutbound);
            proxy["tag"] = "proxy";
            var config = Fields(
                "log", Fields("loglevel", "none", "access", "none", "error", "none"),
                "inbounds", new[]
                {
                    Fields("listen", "127.0.0.1", "port", port, "protocol", "http",
                        "settings", Fields("allowTransparent", false,
                            "users", new[] { Fields("user", "local", "pass", password ?? SessionPassword()) }))
                },
                "routing", (routing ?? new Routing()).Configuration(),
                "outbounds", new[] { proxy, Fields("protocol", "freedom", "tag", "direct"),
                    Fields("protocol", "blackhole", "tag", "block") });
            if(socksPort>0) {
                var inbound=(Dictionary<string,object>[])config["inbounds"];
                config["inbounds"]=new[] { inbound[0],Fields("listen","127.0.0.1","port",socksPort,"protocol","socks",
                    "settings",Fields("auth","password","accounts",new[]{Fields("user","local","pass",secret)},"udp",true,"ip","127.0.0.1"),
                    "sniffing",Fields("enabled",true,"destOverride",new[]{"http","tls","quic"},"routeOnly",true)) };
            }
            return new JavaScriptSerializer().Serialize(config);
        }

        private static Dictionary<string, object> MakeOutbound(Profile profile)
        {
            return Fields("protocol", profile.Protocol, "settings", OutboundSettings(profile),
                "streamSettings", StreamSettings(profile));
        }

        private static Dictionary<string, object> OutboundSettings(Profile profile)
        {
            var settings = Fields("address", profile.Host, "port", profile.Port);
            switch (profile.Protocol)
            {
                case "vmess":
                    settings.Add("id", profile.Credential);
                    settings.Add("security", profile.Cipher);
                    break;
                case "vless":
                    settings.Add("id", profile.Credential);
                    settings.Add("encryption", profile.Cipher);
                    if (!String.IsNullOrEmpty(profile.Flow))
                        settings.Add("flow", profile.Flow);
                    break;
                case "trojan":
                    settings.Add("password", profile.Credential);
                    break;
                case "shadowsocks":
                    settings.Add("password", profile.Credential);
                    settings.Add("method", profile.Cipher);
                    break;
                default:
                    throw new NotSupportedException("The selected protocol is unsupported.");
            }
            return settings;
        }

        private static Dictionary<string, object> StreamSettings(Profile profile)
        {
            var stream = Fields("network", profile.Network, "security", profile.Security);
            if (profile.Security == "tls")
            {
                var tls = Fields();
                AddIfPresent(tls, "serverName", profile.ServerName);
                AddIfPresent(tls, "fingerprint", profile.Fingerprint);
                if (profile.Alpn.Length > 0)
                    tls.Add("alpn", profile.Alpn);
                stream.Add("tlsSettings", tls);
            }
            if (profile.Security == "reality")
            {
                stream.Add("realitySettings", Fields("serverName", profile.ServerName,
                    "fingerprint", profile.Fingerprint, "password", profile.PublicKey,
                    "shortId", profile.ShortId, "spiderX", profile.SpiderPath));
            }

            switch (profile.Network)
            {
                case "ws":
                case "httpupgrade":
                    var http = Fields("path", profile.Path);
                    AddIfPresent(http, "host", profile.TransportHost);
                    stream.Add(profile.Network + "Settings", http);
                    break;
                case "grpc":
                    var grpc = Fields("multiMode", profile.MultiMode);
                    AddIfPresent(grpc, "serviceName", profile.ServiceName);
                    AddIfPresent(grpc, "authority", profile.Authority);
                    stream.Add("grpcSettings", grpc);
                    break;
                case "xhttp":
                    var xhttp = Fields("path", profile.Path, "mode", profile.XhttpMode);
                    AddIfPresent(xhttp, "host", profile.TransportHost);
                    stream.Add("xhttpSettings", xhttp);
                    break;
            }
            return stream;
        }

        private static void AddIfPresent(Dictionary<string, object> data, string key, string value)
        {
            if (!String.IsNullOrEmpty(value))
                data.Add(key, value);
        }

        private static Dictionary<string, object> Fields(params object[] entries)
        {
            var fields = new Dictionary<string, object>();
            for (int index = 0; index < entries.Length; index += 2)
                fields.Add((string)entries[index], entries[index + 1]);
            return fields;
        }
    }
}
