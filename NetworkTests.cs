using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace OgConect
{
    internal static class NetworkTests
    {
        internal const string SpeedHost = "speed.cloudflare.com";
        internal const int DownloadBytes = 10000000, UploadBytes = 2000000;

        internal static bool UsesUdp(Profile target)
        {
            return target.Protocol == "wireguard" || target.Protocol == "hysteria" || target.Protocol == "masque";
        }

        internal static async Task<long> ConnectAsync(Profile target, int timeout, CancellationToken token)
        {
            IPAddress address;
            bool literal = IPAddress.TryParse(target.Host, out address);
            AddressFamily family = literal ? address.AddressFamily
                : Socket.OSSupportsIPv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
            using (var socket = new TcpClient(family))
            using (var timer = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                if (!literal && family == AddressFamily.InterNetworkV6) socket.Client.DualMode = true;
                var clock = Stopwatch.StartNew();
                Task connection = literal ? socket.ConnectAsync(address, target.Port)
                    : socket.ConnectAsync(target.Host, target.Port);
                if (await Task.WhenAny(connection, Task.Delay(timeout, timer.Token)).ConfigureAwait(false) != connection)
                {
                    var observe = connection.ContinueWith(task => { var error = task.Exception; },
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException();
                }
                timer.Cancel();
                await connection.ConfigureAwait(false);
                return clock.ElapsedMilliseconds;
            }
        }

        internal static async Task<string> LatencyAsync(Profile profile, CancellationToken token)
        {
            try
            {
                long elapsed;
                if (UsesUdp(profile))
                {
                    using (var ping = new Ping())
                    {
                        var reply = await ping.SendPingAsync(profile.Host, 3000).ConfigureAwait(false);
                        if (reply.Status != IPStatus.Success) return "بی‌پاسخ";
                        elapsed = reply.RoundtripTime;
                    }
                }
                else elapsed = await ConnectAsync(profile, 3000, token).ConfigureAwait(false);
                return elapsed == 0 ? "<1 ms" : elapsed + " ms";
            }
            catch (SocketException) { return "ناموفق"; }
            catch (PingException) { return "بی‌پاسخ"; }
            catch (TimeoutException) { return "بی‌پاسخ"; }
        }

        internal static async Task<double> MeasureAsync(HttpClient client, bool upload, CancellationToken token)
        {
            int bytes = upload ? UploadBytes : DownloadBytes;
            string path = upload ? "/__up" : "/__down?bytes=" + bytes + "&id=" + Guid.NewGuid().ToString("N");
            using (var request = new HttpRequestMessage(upload ? HttpMethod.Post : HttpMethod.Get, "https://" + SpeedHost + path))
            {
                if (upload)
                {
                    var data = new byte[bytes];
                    new Random().NextBytes(data);
                    request.Content = new ByteArrayContent(data);
                    request.Headers.ExpectContinue = false;
                }
                var clock = Stopwatch.StartNew();
                using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
                {
                    clock.Stop();
                    response.EnsureSuccessStatusCode();
                    // Check the buffered body itself, including chunked responses.
                    if (!upload && (response.Content == null ||
                        (await response.Content.ReadAsStreamAsync().ConfigureAwait(false)).Length != bytes))
                        throw new HttpRequestException("Incomplete download");
                    return bytes * 8.0 / 1000000 / clock.Elapsed.TotalSeconds;
                }
            }
        }
    }

    internal sealed partial class MainWindow
    {
        private CancellationTokenSource pingTest, speedTest;

        private async Task PingServersAsync(bool selectedOnly=false, bool fastest=false)
        {
            if (pingTest != null) { pingTest.Cancel(); return; }
            if (busy || speedTest!=null) return;
            var targets = selectedOnly ? servers.SelectedItems.Cast<ServerRow>().ToArray() : servers.Items.Cast<ServerRow>().ToArray();
            if (targets.Length==0) return;
            var button = Find<Button>("PingServers");
            pingTest = new CancellationTokenSource();
            var token = pingTest.Token;
            button.Content = "لغو پینگ";
            UpdateControls();
            int next = 0;
            // Each worker resumes on the dispatcher before claiming another row.
            Func<Task> worker = async () =>
            {
                while (!token.IsCancellationRequested && next < targets.Length)
                {
                    var row = targets[next++];
                    row.SetLatency("…");
                    try
                    {
                        var value = await Task.Run(() => NetworkTests.LatencyAsync(row.Profile, token), token);
                        row.SetLatency(token.IsCancellationRequested ? null : value);
                    }
                    catch (OperationCanceledException) { row.SetLatency(null); }
                    catch (Exception) { row.SetLatency("ناموفق"); }
                }
            };
            try
            {
                foreach (var row in targets) row.SetLatency(null);
                await Task.WhenAll(Enumerable.Range(0, Math.Min(6, targets.Length)).Select(i => worker()));
            }
            finally
            {
                pingTest.Dispose();
                pingTest = null;
                button.Content = "پینگ فهرست";
                if(!token.IsCancellationRequested){
                    if(sortOrder!=0)Resort();
                    if(fastest && !connected && !busy){
                        var best=targets.Where(r=>r.Milliseconds.HasValue && servers.Items.Contains(r)).OrderBy(r=>r.Milliseconds.Value).FirstOrDefault();
                        if(best==null)Notify("هیچ سروری به پینگ پاسخ نداد.");
                        else {
                            servers.UnselectAll();
                            servers.SelectedItem=best;
                            servers.ScrollIntoView(best);
                            Notify("کمترین پینگ فهرست  •  "+best.Name+"  •  "+best.Latency);
                        }
                    }
                }
                UpdateControls();
            }
        }

        private void ResetSpeedTest()
        {
            if (speedTest != null) speedTest.Cancel();
            Find<TextBlock>("SpeedResult").Text = "";
        }

        private async Task SpeedTestAsync()
        {
            if (speedTest != null) { ResetSpeedTest(); return; }
            if (!connected || busy || !engine.IsRunning) return;
            var output = Find<TextBlock>("SpeedResult");
            var button = Find<Button>("SpeedTest");
            speedTest = new CancellationTokenSource();
            var token = speedTest.Token;
            button.Content = "لغو تست";
            UpdateControls();
            string down = "";
            try
            {
                using (var client = engine.CreateTestClient())
                {
                    output.Text = "سنجش دانلود…";
                    double download = await NetworkTests.MeasureAsync(client, false, token);
                    token.ThrowIfCancellationRequested();
                    down = "↓ " + download.ToString("0.##", CultureInfo.InvariantCulture);
                    output.Text = down + "   ↑ …";
                    double upload = await NetworkTests.MeasureAsync(client, true, token);
                    token.ThrowIfCancellationRequested();
                    output.Text = down + "   ↑ " + upload.ToString("0.##", CultureInfo.InvariantCulture) + " Mbps";
                }
            }
            catch (Exception)
            {
                output.Text = token.IsCancellationRequested ? "" : down == "" ? "تست ناموفق" : down + " Mbps   ↑ —";
            }
            finally
            {
                speedTest.Dispose();
                speedTest = null;
                button.Content = "تست سرعت";
                UpdateControls();
            }
        }
    }
}
