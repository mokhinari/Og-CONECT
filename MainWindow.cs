using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;

namespace OgConect
{
    internal sealed partial class MainWindow
    {
        private bool storeUnreadable;
        private System.Diagnostics.Process recoveryMonitor;

        internal void ConfigureClockPreference(Func<bool> load, Action<bool> save)
        {
            try { autoClock.IsChecked = load(); }
            catch { Notify("انتخاب قبلی همگام‌سازی ساعت خوانده نشد."); }
            autoClock.Click += (sender, args) =>
            {
                try { save(autoClock.IsChecked == true); }
                catch { report.Text = "انتخاب ساعت فقط برای این بار اعمال شد. ذخیرهٔ تنظیمات ممکن نشد."; }
            };
        }

        private async Task ImportLinks()
        {
            if (busy || connected) return;
            if (string.IsNullOrWhiteSpace(links.Text)) { ImportMessage("ابتدا لینک سرور یا اشتراک را وارد کنید."); return; }
            if (editing != null)
            {
                try
                {
                    var replacement = ProfileImporter.Parse(links.Text);
                    if (replacement.Profiles.Count != 1 || replacement.Rejected != 0)
                    {
                        ImportMessage("فقط یک لینک سرور معتبر وارد کنید.");
                        return;
                    }
                    CommitDirect(replacement.Profiles[0]);
                }
                catch (FormatException) { ImportMessage("اطلاعات سرور یا لینک تکراری را بررسی کنید."); }
                catch (Exception) { ImportMessage("ویرایش سرور انجام نشد."); }
                return;
            }
            await ImportEntries(links.Text.Trim(), false);
        }

        private async Task ImportEntries(string entry, bool fromDashboard, bool autoConnect = false)
        {
            Action<string> message = fromDashboard ? (Action<string>)Notify : ImportMessage;
            busy = true;
            UpdateControls();
            message("در حال خواندن ورودی…");
            try
            {
                string source = ProfileImporter.SubscriptionSource(entry);
                bool subscription = source != null;
                if (subscription) entry = source;
                if (subscription && !groups.ContainsKey(entry) && groups.Keys.Count(key => key.Length > 0) >= 20)
                {
                    message("ظرفیت ذخیرهٔ اشتراک‌ها تکمیل شده است.");
                    return;
                }
                int before = rows.Count;
                ImportResult result = await Task.Run(() => ProfileImporter.ImportAsync(entry));
                if (result.Profiles.Count > 0)
                {
                    if (subscription) { groups[entry] = result.Profiles; quotas[SourceId(entry)]=result.Usage??Quota.Parse(null); }
                    else
                    {
                        List<Profile> direct;
                        if (!groups.TryGetValue("", out direct)) direct = new List<Profile>();
                        var combined = direct.Concat(result.Profiles).GroupBy(p => p.SourceLink).Select(g => g.First()).ToList();
                        if (combined.Count > 2000)
                        {
                            message("حداکثر ۲۰۰۰ سرور دستی می‌توانید ذخیره کنید. تعداد کمتری وارد کنید.");
                            return;
                        }
                        groups[""] = combined;
                    }
                    DisplayProfiles();
                }
                int added = rows.Count - before;
                feedback.Text = subscription && result.Profiles.Count > 0
                    ? string.Format("اشتراک با {0} سرور خوانده شد.", result.Profiles.Count)
                    : added == 0 ? "سرور تازه‌ای اضافه نشد." : string.Format("{0} سرور اضافه شد.", added);
                if (result.Rejected > 0) feedback.Text += string.Format(" {0} ورودی نامعتبر یا ناسازگار بود.", result.Rejected);
                if (result.Profiles.Count == 0) { message(feedback.Text); return; }
                if (!connected)
                {
                    search.Clear();
                    SetCategory(subscription ? "SubscriptionRows" : "DirectRows", result.Profiles.First());
                }
                Notify(feedback.Text);
                SaveProfiles();
                if (!fromDashboard) HidePanel(true);
                if (autoConnect && (Selected == null || Selected.SourceLink != result.Profiles.First().SourceLink)) return;
            }
            catch { message("لینک خوانده نشد. لینک کامل را دوباره کپی کنید و اینترنت را بررسی کنید."); return; }
            finally { FinishOperation(); }
            if (autoConnect && !closeRequested && !connected) await ToggleConnection();
        }

        private async Task RefreshSubscriptions(string only=null)
        {
            if (busy) return;
            string[] sources = groups.Keys.Where(key => key.Length > 0 && (only==null || only==key)).ToArray();
            if (sources.Length == 0) return;
            busy = true;
            Notify("در حال تازه‌سازی اشتراک‌ها…");
            UpdateControls();
            try
            {
                int updated = 0;
                int rejected = 0;
                for (int offset = 0; offset < sources.Length && !closeRequested; offset += 4)
                {
                    var batch = sources.Skip(offset).Take(4).Select(async source =>
                    {
                        try { return new { Source = source, Result = await ProfileImporter.ImportAsync(source) }; }
                        catch { return new { Source = source, Result = (ImportResult)null }; }
                    });
                    foreach (var item in await Task.WhenAll(batch))
                    {
                        if (item.Result == null) continue;
                        if(item.Result.Usage!=null)quotas[SourceId(item.Source)]=item.Result.Usage;
                        rejected += item.Result.Rejected;
                        if (item.Result.Profiles.Count == 0) continue;
                        groups[item.Source] = item.Result.Profiles;
                        updated++;
                    }
                }
                feedback.Text = string.Format("{0} از {1} اشتراک تازه شد. {2} ورودی رد شد.", updated, sources.Length, rejected);
                if (updated > 0) { DisplayProfiles(); SaveProfiles(); }
                else { SaveQuotas(); Notify("فهرست تازه‌ای دریافت نشد. سرورهای قبلی حفظ شدند."); }
                if(Find<System.Windows.Controls.StackPanel>("ManagerPanel").IsVisible){
                    var list=Find<System.Windows.Controls.ListBox>("Sources");
                    int index=list.SelectedIndex;
                    FillSources();
                    list.SelectedIndex=index;
                    Find<System.Windows.Controls.TextBlock>("ManagerResult").Text=feedback.Text;
                }
            }
            finally { FinishOperation(); }
        }

        private void RemoveProfile()
        {
            var targets=servers.SelectedItems.Cast<ServerRow>().ToArray();
            if (busy || connected || targets.Length==0) return;
            if (MessageBox.Show(this,"تعداد "+Persian(targets.Length)+" سرور از فهرست حذف شود؟","Og CONECT",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No,MessageBoxOptions.RtlReading|MessageBoxOptions.RightAlign)!=MessageBoxResult.Yes)return;
            var manual=new HashSet<Profile>(targets.Where(r=>r.Manual).Select(r=>r.Profile));
            var subscriptions=new HashSet<string>(targets.Where(r=>!r.Manual).Select(r=>r.Profile.SourceLink));
            foreach(var group in groups)
                group.Value.RemoveAll(item=>group.Key.Length==0?manual.Contains(item):subscriptions.Contains(item.SourceLink));
            if (groups.ContainsKey("") && groups[""].Count == 0) groups.Remove("");
            DisplayProfiles();
            Notify(subscriptions.Count==0?"سرورهای انتخابی حذف شدند.":"با تازه‌سازی اشتراک ممکن است سرورهای حذف‌شده برگردند.");
            SaveProfiles();
            UpdateControls();
        }

        private void SaveProfiles()
        {
            if (storeUnreadable)
            {
                Notify("فهرست قبلی خوانده نشد. تغییرات این نشست موقت است.");
                return;
            }
            try { ProfileStore.Save(groups); SaveQuotas(); }
            catch { Notify("تغییرات فهرست فقط برای این نشست اعمال شد. ذخیرهٔ محلی انجام نشد."); }
        }

        private async Task ToggleConnection()
        {
            if (connecting)
            {
                cancelConnection = true;
                health.Text = connected ? "در حال لغو تعویض سرور…" : "پس از پایان مرحلهٔ جاری، اتصال لغو می‌شود.";
                UpdateControls();
                return;
            }
            if (busy) return;
            if (connected) { Disconnect(); return; }
            if (routing == null) { ShowSettings(); return; }
            if (updates.Required)
            {
                Find<System.Windows.Controls.Button>("GetUpdate").Focus();
                return;
            }
            Profile selected = Selected;
            if (selected == null && rows.Count>0) {Notify("ابتدا سرور مورد نظر را انتخاب کنید.");return;}
            if (selected == null) { ShowPanel("ImportPanel", "افزودن سرور یا اشتراک"); return; }
            connecting = true;
            busy = true;
            cancelConnection = false;
            SetState("در حال اتصال", selected.Name, muted);
            UpdateControls();
            try
            {
                if (proxyNeedsRecovery)
                {
                    WindowsIntegration.RecoverProxy();
                    proxyNeedsRecovery = false;
                }
                if (WindowsIntegration.IsUdProxyActive())
                {
                    SetState("اتصال هم‌زمان", "اول اتصال پراکسی دیگر را قطع کنید، بعد دکمهٔ اتصال را بزنید.", danger);
                    return;
                }
                string clockReport = ProxyEngine.NetworkClock(selected) ? "زمان شبکه برای VMess در خود برنامه بررسی می‌شود." :
                    autoClock.IsChecked == true ? await WindowsIntegration.SynchronizeClockAsync() : "";
                report.Text = clockReport;
                if (cancelConnection) return;
                health.Text = ProxyEngine.NetworkClock(selected)?"راه‌اندازی VMess با ساعت داخلی…":"هسته در حال راه‌اندازی است.";
                engine.EnableTunnel=tunnelMode;
                await engine.StartAsync(selected, routing);
                if (cancelConnection) return;
                health.Text = "مسیر پراکسی در حال آزمون است.";
                if (!await engine.ProbeAsync())
                {
                    SetState("خطا در اتصال", ProxyEngine.NetworkClock(selected)?"اتصال VMess برقرار نشد. سرور، دسترسی به زمان شبکه و ساعت را بررسی کنید.":"آزمون پراکسی پاسخ نگرفت. ساعت، دی‌ان‌اس یا مسیر سرور را بررسی کنید.", danger);
                    return;
                }
                if (cancelConnection) return;
                if (!engine.IsRunning) throw new InvalidOperationException();
                if (WindowsIntegration.IsUdProxyActive())
                {
                    SetState("اتصال هم‌زمان", "اول اتصال پراکسی دیگر را قطع کنید، بعد دکمهٔ اتصال را بزنید.", danger);
                    return;
                }
                if(tunnelMode) {
                    health.Text="در انتظار تأیید ویندوز برای تونل…";
                    await StartTunnel(selected.Host);
                    if(cancelConnection)return;
                    health.Text="در حال بررسی مسیر تونل…";
                    using(var client=new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler{UseProxy=false,AllowAutoRedirect=false})){
                        client.Timeout=TimeSpan.FromSeconds(12);
                        using(var reply=await client.GetAsync(ProxyEngine.ProbeUrl))
                            if((int)reply.StatusCode!=204 || !TunnelAlive || !engine.IsRunning)throw new InvalidOperationException();
                    }
                    if(cancelConnection)return;
                } else {
                    EnsureRecoveryMonitor();
                    proxyNeedsRecovery = true;
                    WindowsIntegration.EnableProxy(engine.Port);
                }
                connectedRow = CurrentRow;
                connected = true;
                MarkConnected();
                SetState("متصل", tunnelMode?"تونل سراسری فعال است.":"پراکسی ویندوز فعال است.", green);
            }
            catch
            {
                SetState("خطا در اتصال", tunnelMode?"تونل فعال نشد. اجازهٔ مدیر و اتصال سرور را بررسی کنید.":"راه‌اندازی هسته یا پراکسی ویندوز انجام نشد. بستهٔ نصب و مسیر سرور را بررسی کنید.", danger);
            }
            finally
            {
                if (!connected)
                {
                    RestoreProxy();
                    StopTunnel();
                    engine.Stop();
                    if (cancelConnection) SetState("قطع", "اتصال لغو شد.", muted);
                }
                connecting = false;
                FinishOperation();
            }
        }

        private async Task SwitchServerAsync(ServerRow target, Func<ProxyEngine, Task<bool>> probe)
        {
            if(tunnelMode){Notify("برای تعویض سرور، ابتدا تونل را قطع کنید.");return;}
            if (busy || !connected || target == null || target.Profile.SourceLink == Selected.SourceLink) return;
            if (updates.Required) { Find<System.Windows.Controls.Button>("GetUpdate").Focus(); return; }
            if (routing == null) { ShowSettings(); return; }
            connecting = busy = true;
            cancelConnection = false;
            SetState("تعویض سرور", "در حال بررسی " + target.Name, muted);
            ResetSpeedTest();
            UpdateControls();
            bool changed = false;
            try
            {
                changed = await engine.SwitchAsync(target.Profile, routing,
                    candidate => cancelConnection ? Task.FromResult(false) : probe(candidate),
                    () => connected && !cancelConnection && !updates.Required && !closeRequested);
            }
            catch (Exception) { changed = false; }
            finally
            {
                if (connected && changed)
                {
                    connectedRow = target;
                    MarkConnected();
                    duration.Restart();
                    Filter(target.Profile);
                    report.Text = "مسیر سرور جدید تأیید شد.";
                    SetState("متصل", "اتصال به " + target.Name + " برقرار شد.", green);
                }
                else if (connected)
                {
                    SetState("متصل", cancelConnection ? "تعویض لغو شد. سرور قبلی فعال است." :
                        "سرور جدید پاسخ نداد. سرور قبلی فعال است.", green);
                }
                connecting = false;
                FinishOperation();
            }
        }

        private void EnsureRecoveryMonitor()
        {
            if (recoveryMonitor != null && !recoveryMonitor.HasExited) return;
            if (recoveryMonitor != null) recoveryMonitor.Dispose();
            using (var current = System.Diagnostics.Process.GetCurrentProcess())
            {
                var start = new System.Diagnostics.ProcessStartInfo(System.Windows.Forms.Application.ExecutablePath, "--watch-proxy " + current.Id)
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory
                };
                recoveryMonitor = System.Diagnostics.Process.Start(start);
                if (recoveryMonitor == null) throw new InvalidOperationException();
            }
        }

        private void Disconnect()
        {
            ResetSpeedTest();
            StopTunnel();
            RestoreProxy();
            engine.Stop();
            bool wasConnected = connected;
            var selected = Selected;
            connected = false;
            ResetMeter();
            connectedRow = null;
            if (wasConnected) Filter(selected);
            SetState("قطع", proxyNeedsRecovery ? "بازیابی پراکسی نیاز به بررسی دارد." : tunnelMode?"تونل قطع شد.":"تنظیمات پراکسی برنامه برداشته شد.", muted);
            UpdateControls();
        }

        private void RestoreProxy()
        {
            if (!proxyNeedsRecovery) return;
            try { WindowsIntegration.RestoreProxy(); proxyNeedsRecovery = false; }
            catch { report.Text = "بازیابی پراکسی ویندوز انجام نشد. برنامه در راه‌اندازی بعدی دوباره تلاش می‌کند."; }
        }

        private async Task Diagnose(Func<Task<string>> run)
        {
            if (busy) return;
            busy = true;
            report.Text = "در حال بررسی…";
            UpdateControls();
            try { report.Text = await run(); }
            catch { report.Text = "بررسی کامل نشد. دوباره تلاش کنید."; }
            finally { FinishOperation(); }
        }

        internal static async Task<string> TestServerRoute(Profile target)
        {
            if (NetworkTests.UsesUdp(target))
                return "برای این سرور از «آزمون پراکسی» پس از اتصال استفاده کنید.";
            try
            {
                await NetworkTests.ConnectAsync(target, 4500, System.Threading.CancellationToken.None).ConfigureAwait(false);
                return "اتصال مستقیم به درگاه سرور برقرار شد. آزمون پراکسی جداگانه انجام می‌شود.";
            }
            catch (TimeoutException)
            {
                return "پاسخی از درگاه سرور دریافت نشد. مسیر شبکه، فایروال و درگاه را بررسی کنید.";
            }
            catch (SocketException error)
            {
                if (error.SocketErrorCode == SocketError.AccessDenied)
                    return "ویندوز اجازهٔ اتصال را رد کرد. سیاست فایروال را با مدیر دستگاه بررسی کنید.";
                return "درگاه سرور در آزمون مستقیم در دسترس نبود. نشانی و مسیر شبکه را بررسی کنید.";
            }
        }

        private void HandleClosing(object sender, CancelEventArgs args)
        {
            if (pingTest != null) pingTest.Cancel();
            ResetSpeedTest();
            if (busy || download != null)
            {
                closeRequested = true;
                if (download != null) download.Cancel();
                cancelConnection = true;
                args.Cancel = true;
                return;
            }
            watchdog.Stop();
            StopUpdateChecks();
            Disconnect();
            engine.Dispose();
            if (recoveryMonitor != null) recoveryMonitor.Dispose();
            duration.Stop();
        }

        private void FinishOperation()
        {
            busy = false;
            UpdateControls();
            if (closeRequested) Close();
        }

    }
}

