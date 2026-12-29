using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OgConect
{
    internal sealed partial class MainWindow
    {
        private readonly DispatcherTimer updateTimer = new DispatcherTimer();
        private readonly CancellationTokenSource updateLifetime = new CancellationTokenSource();
        private UpdatePolicy updates = new UpdatePolicy(new Version(ApplicationVersion()), null);
        private Version deferredVersion;
        private bool checkingUpdate;
        private bool cacheWritePending;
        private bool updateCheckIncomplete;
        private bool hasChecked;
        private CancellationTokenSource download;
        private UpdatePackage ready;
        private string transferStatus;
        private bool launchingSetup;

        private async Task ShowUpdatesAsync()
        {
            ShowPanel("UpdatePanel", "به‌روزرسانی");
            Find<TextBlock>("InstalledVersion").Text = "نسخهٔ نصب‌شده " + ApplicationVersion();
            ShowUpdateResult();
            if (ready == null && download == null) await CheckForUpdatesAsync(true);
            if (Find<StackPanel>("UpdatePanel").IsVisible && updates.Available) Find<Button>("InstallButton").Focus();
        }

        private async void StartUpdateChecks()
        {
            UpdatePackage.CleanPrevious();
            if(!UpdatePolicy.Configured)return;
            string cached = null;
            try { cached = ProfileStore.LoadMinimumVersion(); }
            catch { Notify("خواندن نسخهٔ موردنیاز از تنظیمات ویندوز ممکن نشد."); }
            updates = new UpdatePolicy(new Version(ApplicationVersion()), cached);
            UpdateControls();
            updateTimer.Tick += async (sender, args) => await CheckForUpdatesAsync(false);
            await CheckForUpdatesAsync(false);
        }

        private void StopUpdateChecks()
        {
            updateTimer.Stop();
            updateLifetime.Cancel();
            if (!launchingSetup && ready != null) ready.Dispose();
            updateLifetime.Dispose();
        }

        private async Task CheckForUpdatesAsync(bool manual)
        {
            if(!UpdatePolicy.Configured){ShowUpdateNotice();return;}
            if (checkingUpdate || download != null || launchingSetup || updateLifetime.IsCancellationRequested) return;
            transferStatus = null;
            checkingUpdate = true;
            ShowUpdateNotice();
            updateTimer.Stop();
            if (manual) deferredVersion = null;
            try
            {
                var release = await UpdatePolicy.FetchAsync(updateLifetime.Token);
                if (updateLifetime.IsCancellationRequested) return;
                ApplyUpdate(release.Item1, release.Item2, ProfileStore.SaveMinimumVersion);
            }
            catch (Exception)
            {
                // Unreachable, malformed or incomplete metadata cannot clear a stored requirement.
                updateCheckIncomplete = true;
            }
            finally
            {
                if (!updateLifetime.IsCancellationRequested)
                {
                    checkingUpdate = false;
                    hasChecked = true;
                    UpdateControls();
                    updateTimer.Interval = updateCheckIncomplete || cacheWritePending
                        ? TimeSpan.FromMinutes(30) : TimeSpan.FromHours(6);
                    updateTimer.Start();
                }
            }
        }

        private void ApplyUpdate(Version latest, string floor, Action<string> save)
        {
            Version previous = updates.Minimum;
            updateCheckIncomplete = !updates.Apply(latest, floor);
            if (ready != null && ready.Version != updates.Latest)
            {
                ready.Dispose();
                ready = null;
            }
            if (updates.Required && connecting) cancelConnection = true;
            if (updates.Minimum == previous && !cacheWritePending) return;
            try
            {
                save(updates.Minimum.ToString());
                cacheWritePending = false;
            }
            catch
            {
                cacheWritePending = true;
                Notify("ذخیرهٔ حداقل نسخه در این حساب ممکن نشد. برنامه دوباره تلاش می‌کند.");
            }
        }

        private string UpdateSummary()
        {
            if(!UpdatePolicy.Configured)return "مخزن انتشار هنوز به برنامه متصل نشده است.";
            if (transferStatus != null) return transferStatus;
            if (ready != null) return connected ? "فایل تأیید شد. نصب، اتصال را قطع می‌کند." :
                "نسخهٔ " + ready.Version + " آمادهٔ نصب است.";
            if (updates.Required) return "برای اتصال جدید، نسخهٔ " + updates.Minimum + " یا بالاتر را نصب کنید.";
            if (updates.Available) return "نسخهٔ " + updates.Latest + " در دسترس است.";
            if (updateCheckIncomplete) return "بررسی کامل نشد. اتصال اینترنت را بررسی و دوباره تلاش کنید.";
            return hasChecked ? "نسخهٔ برنامه به‌روز است." : "";
        }

        private void ShowUpdateResult()
        {
            Find<TextBlock>("UpdateResult").Text = checkingUpdate ? "در حال بررسی…" : UpdateSummary();
            Find<Button>("CheckUpdate").IsEnabled = UpdatePolicy.Configured && !checkingUpdate && download == null && !launchingSetup;
            Find<ProgressBar>("DownloadProgress").Visibility = download == null ? Visibility.Collapsed : Visibility.Visible;
            foreach (var name in new[] { "InstallButton", "GetUpdate" })
            {
                var button = Find<Button>(name);
                button.Content = download != null ? "لغو دانلود" : ready != null ? "نصب و بازگشایی" : "دانلود نسخهٔ جدید";
                button.IsEnabled = updates.Available && !checkingUpdate && !launchingSetup &&
                    (download != null ? !download.IsCancellationRequested : ready == null || !busy);
            }
        }

        private void ShowUpdateNotice()
        {
            ShowUpdateResult();
            var banner = Find<Border>("UpdateBanner");
            bool show = updates.Required || (updates.Available && deferredVersion != updates.Latest);
            banner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            Find<Button>("DeferUpdate").Visibility = updates.Required || download != null ? Visibility.Collapsed : Visibility.Visible;
            var notice = Find<TextBlock>("UpdateNotice");
            notice.Text = UpdateSummary();
            notice.Foreground = updates.Required ? danger : muted;
        }

        private void DeferUpdate()
        {
            if (updates.Required) return;
            deferredVersion = updates.Latest;
            ShowUpdateNotice();
        }

        private async Task UpdateActionAsync()
        {
            if (checkingUpdate || launchingSetup || !updates.Available || updateLifetime.IsCancellationRequested) return;
            if (download != null)
            {
                download.Cancel();
                ShowUpdateNotice();
                return;
            }
            deferredVersion = null;
            if (ready != null)
            {
                if (!busy) InstallUpdate();
                return;
            }
            updateTimer.Stop();
            var source = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
            download = source;
            Find<ProgressBar>("DownloadProgress").Value = 0;
            transferStatus = "در حال دریافت اطلاعات نسخهٔ " + updates.Latest + "…";
            ShowUpdateNotice();
            var progress = new Progress<int>(percent =>
            {
                if (download != source || source.IsCancellationRequested) return;
                Find<ProgressBar>("DownloadProgress").Value = percent;
                transferStatus = percent == 100 ? "در حال بررسی فایل…" : "دانلود نسخهٔ " + updates.Latest + " — " + percent + "٪";
                ShowUpdateNotice();
            });
            try
            {
                var version = updates.Latest;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(source.Token))
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(30));
                    var package = await Task.Run(() => UpdatePackage.DownloadAsync(version, progress, timeout.Token));
                    if (source.IsCancellationRequested) package.Dispose();
                    else ready = package;
                }
                transferStatus = null;
            }
            catch (Exception error)
            {
                transferStatus = source.IsCancellationRequested ? "دانلود لغو شد." :
                    error is System.IO.InvalidDataException ? "فایل به‌روزرسانی تأیید نشد. دوباره تلاش کنید." :
                    "دانلود کامل نشد. اینترنت و فضای خالی را بررسی کنید.";
            }
            finally
            {
                download = null;
                source.Dispose();
                if (!updateLifetime.IsCancellationRequested)
                {
                    ShowUpdateNotice();
                    updateTimer.Start();
                    if (closeRequested && !busy) Close();
                }
            }
        }

        private void InstallUpdate()
        {
            if (connected && MessageBox.Show(this, "برای نصب، اتصال قطع و برنامه بسته می‌شود. ادامه می‌دهید؟",
                "به‌روزرسانی", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != MessageBoxResult.Yes) return;
            if (busy || ready == null || checkingUpdate || updateLifetime.IsCancellationRequested) return;
            launchingSetup = true;
            ShowUpdateNotice();
            try
            {
                using (var process = Process.Start(new ProcessStartInfo(ready.FileName,
                    "--apply-update " + Process.GetCurrentProcess().Id + " \"" + typeof(Program).Assembly.Location + "\"") { UseShellExecute = true, WorkingDirectory = Environment.SystemDirectory }))
                {
                    if (process == null) throw new Win32Exception();
                }
            }
            catch (Exception error)
            {
                launchingSetup = false;
                transferStatus = error is Win32Exception && ((Win32Exception)error).NativeErrorCode == 1223 ?
                    "نصب لغو شد." : "نصب شروع نشد. دوباره تلاش کنید.";
                ShowUpdateNotice();
                return;
            }
            Close();
        }
    }
}
