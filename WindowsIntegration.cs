using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security;
using System.Text;
using System.Threading.Tasks;

namespace OgConect
{
    internal static class WindowsIntegration
    {
        private const string ProxyJournalKey = @"Software\OGSConnect";
        private const string ProxyJournalName = "LanProxyRecoveryV1";
        private const string InternetPolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\Internet Settings";
        private const string InternetControlPolicyKey = @"SOFTWARE\Policies\Microsoft\Internet Explorer\Control Panel";
        private const string TimeServiceKey = @"SYSTEM\CurrentControlSet\Services\W32Time";
        private const string TimePolicyKey = @"SOFTWARE\Policies\Microsoft\W32Time";
        private const uint ProxyFlags = 1 | 2;
        private const string ProxyBypass = "<local>";
        private const uint InternetOptionPerConnection = 75;
        private const uint InternetOptionSettingsChanged = 39;
        private const uint InternetOptionRefresh = 37;
        private const uint PerConnFlags = 1;
        private const uint PerConnProxyServer = 2;
        private const uint PerConnProxyBypass = 3;
        private const uint PerConnAutoConfigUrl = 4;
        private const uint PerConnFlagsUi = 10;
        private const int ResolveTimeoutMs = 4000;

        internal static bool IsUdProxyActive()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\UnlimitedDev\Connect"))
            {
                var data = key == null ? null : key.GetValue(ProxyJournalName) as byte[];
                if (data == null || data.Length < 4) return false;
                int port = BitConverter.ToInt32(data, 0);
                return port > 0 && port <= 65535 && ReadProxy().UsesServer(AppProxy(port, "").Server);
            }
        }

        internal static void RecoverProxy()
        {
            RestoreProxy();
        }

        internal static void EnableProxy(int loopbackPort)
        {
            if (loopbackPort < 1 || loopbackPort > 65535)
                throw new ArgumentOutOfRangeException("loopbackPort");

            EnsureUserProxyAvailable();
            RestoreProxy();
            ProxyState previous = ReadProxy();
            ProxyState desired = AppProxy(loopbackPort, previous.AutoConfigUrl);
            if (previous.UsesServer(desired.Server))
                throw new InvalidOperationException("پراکسی ویندوز از قبل به درگاه برنامه اشاره می‌کند. تنظیمات پراکسی ویندوز را بررسی کنید.");

            SaveJournal(loopbackPort, previous);
            try
            {
                ApplyProxy(desired);
                if (!desired.Matches(ReadProxy()))
                    throw new InvalidOperationException("ویندوز تنظیمات پراکسی برنامه را اعمال نکرد.");
                NotifyProxyChanged();
            }
            catch (Exception applyError)
            {
                try
                {
                    RestoreProxy();
                }
                catch (Exception restoreError)
                {
                    throw new InvalidOperationException("تنظیم پراکسی کامل نشد. پروندهٔ بازیابی برای تلاش بعدی باقی ماند.",
                        new AggregateException(applyError, restoreError));
                }
                throw;
            }
        }

        internal static void RestoreProxy()
        {
            int port;
            ProxyState previous;
            if (!TryReadJournal(out port, out previous))
                return;

            EnsureUserProxyAvailable();
            ProxyState current = ReadProxy();
            ProxyState desired = AppProxy(port, previous.AutoConfigUrl);
            ProxyState restore = RecoveryTarget(previous, desired, current);
            if (restore != null)
            {
                if (!current.Matches(ReadProxy()))
                    throw new InvalidOperationException("تنظیمات پراکسی هم‌زمان تغییر کرد. دوباره تلاش کنید.");
                ApplyProxy(restore);
                if (!restore.Matches(ReadProxy()))
                    throw new InvalidOperationException("ویندوز تنظیمات قبلی پراکسی را کامل بازیابی نکرد.");
                NotifyProxyChanged();
            }
            else if (previous.Matches(current))
            {
                NotifyProxyChanged();
            }

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ProxyJournalKey, true))
            {
                if (key != null)
                    key.DeleteValue(ProxyJournalName, false);
            }
        }

        internal static ProxyState RecoveryTarget(ProxyState previous, ProxyState desired, ProxyState current)
        {
            if (!string.Equals(current.Server, desired.Server, StringComparison.OrdinalIgnoreCase)) return null;
            // Undo only the fields we still own. Preserve changes to auto-detection, PAC and bypass.
            uint flags = current.Flags == desired.Flags ? previous.Flags : current.Flags;
            if ((previous.Flags & 2u) == 0) flags &= ~2u;
            if (flags == 0) flags = 1;
            return new ProxyState(flags, previous.Server,
                current.Bypass == desired.Bypass ? previous.Bypass : current.Bypass, current.AutoConfigUrl);
        }

        private static ProxyState AppProxy(int port, string previousAutoConfigUrl)
        {
            string server = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
            return new ProxyState(ProxyFlags, server, ProxyBypass, previousAutoConfigUrl);
        }

        private static void EnsureUserProxyAvailable()
        {
            RequireDesktopUser();
            if (ReadDword(Registry.LocalMachine, InternetPolicyKey, "ProxySettingsPerUser", 1) == 0 ||
                ReadDword(Registry.LocalMachine, InternetControlPolicyKey, "Proxy", 0) != 0 ||
                ReadDword(Registry.CurrentUser, InternetControlPolicyKey, "Proxy", 0) != 0 ||
                ReadDword(Registry.LocalMachine, InternetControlPolicyKey, "Autoconfig", 0) != 0 ||
                ReadDword(Registry.CurrentUser, InternetControlPolicyKey, "Autoconfig", 0) != 0)
                throw new InvalidOperationException("تنظیمات پراکسی با سیاست ویندوز مدیریت می‌شود.");
        }

        private static void RequireDesktopUser()
        {
            IntPtr shell = GetShellWindow();
            uint processId;
            if (shell == IntPtr.Zero || GetWindowThreadProcessId(shell, out processId) == 0)
                throw new InvalidOperationException("حساب فعال دسکتاپ ویندوز قابل تشخیص نیست.");

            IntPtr shellProcess = OpenProcess(0x1000, false, processId);
            if (shellProcess == IntPtr.Zero)
                throw new InvalidOperationException("حساب فعال دسکتاپ ویندوز قابل بررسی نیست.");

            try
            {
                IntPtr shellToken;
                if (!OpenProcessToken(shellProcess, 0x0008, out shellToken))
                    throw new InvalidOperationException("حساب فعال دسکتاپ ویندوز قابل بررسی نیست.");

                try
                {
                    using (var desktopIdentity = new WindowsIdentity(shellToken))
                    using (var appIdentity = WindowsIdentity.GetCurrent())
                    {
                        if (desktopIdentity.User != null && desktopIdentity.User.Equals(appIdentity.User))
                            return;
                    }
                }
                finally
                {
                    CloseHandle(shellToken);
                }
            }
            finally
            {
                CloseHandle(shellProcess);
            }

            throw new InvalidOperationException("برای تنظیم پراکسی، برنامه باید با حساب فعال دسکتاپ اجرا شود.");
        }

        private static void SaveJournal(int port, ProxyState previous)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8))
            {
                writer.Write(port);
                writer.Write(previous.Flags);
                writer.Write(previous.Server);
                writer.Write(previous.Bypass);
                writer.Write(previous.AutoConfigUrl);
                writer.Flush();
                if (stream.Length > 65536)
                    throw new InvalidOperationException("تنظیمات فعلی پراکسی برای بازیابی بیش از حد طولانی است.");

                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(ProxyJournalKey))
                {
                    key.SetValue(ProxyJournalName, stream.ToArray(), RegistryValueKind.Binary);
                    key.Flush();
                }
            }
        }

        private static bool TryReadJournal(out int port, out ProxyState previous)
        {
            object saved;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ProxyJournalKey))
                saved = key == null ? null : key.GetValue(ProxyJournalName);
            port = 0;
            previous = null;
            if (saved == null)
                return false;

            var bytes = saved as byte[];
            if (bytes != null && bytes.Length <= 65536)
            {
                try
                {
                    using (var stream = new MemoryStream(bytes))
                    using (var reader = new BinaryReader(stream, new UTF8Encoding(false, true)))
                    {
                        port = reader.ReadInt32();
                        previous = new ProxyState(reader.ReadUInt32(), reader.ReadString(), reader.ReadString(), reader.ReadString());
                        if (port >= 1 && port <= 65535 && previous.IsValid && stream.Position == stream.Length)
                            return true;
                    }
                }
                catch (IOException) { }
                catch (ArgumentException) { }
                catch (FormatException) { }
            }

            throw new InvalidOperationException("پروندهٔ بازیابی پراکسی ویندوز خوانا نیست.");
        }

        private static ProxyState ReadProxy()
        {
            int error;
            ProxyState state = QueryProxy(PerConnFlagsUi, out error) ?? QueryProxy(PerConnFlags, out error);
            if (state == null)
                throw new InvalidOperationException(WithCode("خواندن تنظیمات پراکسی ویندوز ممکن نشد.", error));
            if (!state.IsValid)
                throw new InvalidOperationException("نوع تنظیمات پراکسی ویندوز برای بازیابی پشتیبانی نمی‌شود.");
            return state;
        }

        private static ProxyState QueryProxy(uint flagOption, out int error)
        {
            var options = new[]
            {
                new ConnectionOption { Id = flagOption },
                new ConnectionOption { Id = PerConnProxyServer },
                new ConnectionOption { Id = PerConnProxyBypass },
                new ConnectionOption { Id = PerConnAutoConfigUrl }
            };
            bool succeeded = UseConnectionOptions(options, false, out error);
            try
            {
                if (!succeeded)
                    return null;
                return new ProxyState(options[0].Value.Number, Marshal.PtrToStringUni(options[1].Value.Text),
                    Marshal.PtrToStringUni(options[2].Value.Text), Marshal.PtrToStringUni(options[3].Value.Text));
            }
            finally
            {
                for (int i = 1; i < options.Length; i++)
                {
                    if (options[i].Value.Text != IntPtr.Zero)
                        GlobalFree(options[i].Value.Text);
                }
            }
        }

        private static void ApplyProxy(ProxyState state)
        {
            var options = new ConnectionOption[4];
            try
            {
                options[0] = new ConnectionOption { Id = PerConnFlags, Value = new OptionValue { Number = state.Flags } };
                options[1] = AllocateTextOption(PerConnProxyServer, state.Server);
                options[2] = AllocateTextOption(PerConnProxyBypass, state.Bypass);
                options[3] = AllocateTextOption(PerConnAutoConfigUrl, state.AutoConfigUrl);
                int error;
                if (!UseConnectionOptions(options, true, out error))
                    throw new InvalidOperationException(WithCode("تغییر تنظیمات پراکسی ویندوز ممکن نشد.", error));
            }
            finally
            {
                for (int i = 1; i < options.Length; i++)
                    Marshal.FreeHGlobal(options[i].Value.Text);
            }
        }

        private static ConnectionOption AllocateTextOption(uint id, string value)
        {
            return new ConnectionOption { Id = id, Value = new OptionValue { Text = Marshal.StringToHGlobalUni(value) } };
        }

        private static bool UseConnectionOptions(ConnectionOption[] options, bool write, out int error)
        {
            int optionSize = Marshal.SizeOf(typeof(ConnectionOption));
            IntPtr optionBuffer = Marshal.AllocHGlobal(optionSize * options.Length);
            try
            {
                for (int i = 0; i < options.Length; i++)
                    Marshal.StructureToPtr(options[i], IntPtr.Add(optionBuffer, i * optionSize), false);
                int listSize = Marshal.SizeOf(typeof(ConnectionOptionList));
                var list = new ConnectionOptionList { Size = listSize, Count = options.Length, Options = optionBuffer };
                bool success = write
                    ? InternetSetOptionList(IntPtr.Zero, InternetOptionPerConnection, ref list, listSize)
                    : InternetQueryOptionList(IntPtr.Zero, InternetOptionPerConnection, ref list, ref listSize);
                error = success ? 0 : Marshal.GetLastWin32Error();
                if (!write)
                {
                    for (int i = 0; i < options.Length; i++)
                        options[i] = (ConnectionOption)Marshal.PtrToStructure(IntPtr.Add(optionBuffer, i * optionSize), typeof(ConnectionOption));
                }
                return success;
            }
            finally
            {
                Marshal.FreeHGlobal(optionBuffer);
            }
        }

        private static void NotifyProxyChanged()
        {
            if (!InternetSetOptionSignal(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0) ||
                !InternetSetOptionSignal(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0))
                throw new InvalidOperationException(WithCode("اعلان تغییر پراکسی به برنامه‌های ویندوز کامل نشد.", Marshal.GetLastWin32Error()));
        }

        internal static Task<string> SynchronizeClockAsync()
        {
            return Task.Run(() =>
            {
                int result = RequestMaintenance("--sync-clock");
                if (result == 0) return ClockSuccess;
                if (result == 1223) return "اجازهٔ مدیر برای همگام‌سازی ساعت تأیید نشد.";
                return "همگام‌سازی ساعت انجام نشد. سرویس زمان، اینترنت و سیاست دستگاه را بررسی کنید.";
            });
        }

        private const string ClockSuccess = "ساعت و تاریخ ویندوز با منبع زمانی ویندوز همگام شد.";

        internal static int RunMaintenance(string operation)
        {
            try
            {
                if (operation == "--sync-clock") return SynchronizeClock() == ClockSuccess ? 0 : 1;
                if (operation == "--flush-dns") return RunSystemCommand("ipconfig.exe", "/flushdns");
                return 87;
            }
            catch { return 1; }
        }

        private static int RequestMaintenance(string operation)
        {
            try
            {
                var start = new ProcessStartInfo(System.Windows.Forms.Application.ExecutablePath, operation)
                {
                    UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory
                };
                using (var helper = Process.Start(start))
                {
                    if (helper == null || !helper.WaitForExit(75000)) return -1;
                    return helper.ExitCode;
                }
            }
            catch (Win32Exception error) { return error.NativeErrorCode; }
        }

        private static string SynchronizeClock()
        {
            try
            {
                using (RegistryKey service = Registry.LocalMachine.OpenSubKey(TimeServiceKey))
                {
                    if (service == null)
                        return "سرویس ساعت ویندوز پیدا نشد.";
                }

                bool unmanaged = CanConfigureLocalTime();
                if (ReadDword(Registry.LocalMachine, TimeServiceKey, "Start", -1) == 4)
                {
                    if (!unmanaged)
                        return "سرویس ساعت غیرفعال است و تنظیمات این دستگاه را سازمان مدیریت می‌کند.";
                    int enableService = RunSystemCommand("sc.exe", "config W32Time start= demand");
                    if (enableService != 0)
                        return WithCode("فعال‌کردن سرویس ساعت ویندوز انجام نشد.", enableService);
                }

                int start = RunSystemCommand("sc.exe", "start W32Time");
                if (start != 0 && start != 1056)
                    return WithCode("راه‌اندازی سرویس ساعت ویندوز انجام نشد.", start);

                // A newly started service may accept controls shortly after sc.exe exits.
                using (var service = new System.ServiceProcess.ServiceController("W32Time"))
                    service.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running, TimeSpan.FromSeconds(6));

                if (unmanaged)
                {
                    string result = ConfigureLocalTimeIfNeeded();
                    if (result != null)
                        return result;
                }

                int sync = RunSystemCommand("w32tm.exe", "/resync");
                if (sync == 0)
                    return ClockSuccess;
                return unmanaged
                    ? WithCode("همگام‌سازی ساعت انجام نشد. دسترسی اینترنت و منبع زمانی ویندوز را بررسی کنید.", sync)
                    : WithCode("همگام‌سازی ساعت با تنظیمات سازمان انجام نشد.", sync);
            }
            catch (Exception error)
            {
                if (!(error is Win32Exception || error is IOException || error is UnauthorizedAccessException ||
                    error is InvalidOperationException || error is System.ServiceProcess.TimeoutException || error is SecurityException))
                    throw;
                return "همگام‌سازی ساعت ممکن نشد. دسترسی مدیر و وضعیت سرویس ساعت ویندوز را بررسی کنید.";
            }
        }

        private static string ConfigureLocalTimeIfNeeded()
        {
            int enabled = ReadDword(Registry.LocalMachine, TimeServiceKey + @"\TimeProviders\NtpClient", "Enabled", 1);
            string type;
            string peer;
            using (RegistryKey parameters = Registry.LocalMachine.OpenSubKey(TimeServiceKey + @"\Parameters"))
            {
                if (parameters == null)
                    return "تنظیمات منبع زمانی ویندوز پیدا نشد.";
                type = parameters.GetValue("Type") as string;
                peer = parameters.GetValue("NtpServer") as string;
            }
            bool noSync = string.Equals(type, "NoSync", StringComparison.OrdinalIgnoreCase);
            if (!noSync && enabled != 0)
                return null;
            if (string.IsNullOrWhiteSpace(peer))
                return "برای ساعت ویندوز منبع زمانی ثبت نشده است.";
            if (!CanConfigureLocalTime())
                return "تنظیمات زمان در اختیار سیاست سازمان است.";

            if (enabled == 0)
            {
                using (RegistryKey provider = Registry.LocalMachine.OpenSubKey(TimeServiceKey + @"\TimeProviders\NtpClient", true))
                {
                    if (provider == null)
                        return "سرویس ارتباط با منبع زمانی ویندوز پیدا نشد.";
                    provider.SetValue("Enabled", 1, RegistryValueKind.DWord);
                }
            }

            int configuration = RunSystemCommand("w32tm.exe",
                noSync ? "/config /syncfromflags:manual /update" : "/config /update");
            return configuration == 0 ? null : WithCode("فعال‌کردن همگام‌سازی خودکار ساعت کامل نشد.", configuration);
        }

        private static bool CanConfigureLocalTime()
        {
            using (RegistryKey policy = Registry.LocalMachine.OpenSubKey(TimePolicyKey))
            {
                if (policy != null)
                    return false;
            }

            IntPtr domain;
            int joinStatus;
            int status = NetGetJoinInformation(null, out domain, out joinStatus);
            try
            {
                // Configuration is permitted only for a confirmed workgroup or unjoined device.
                if (status != 0 || (joinStatus != 1 && joinStatus != 2))
                    return false;
            }
            finally
            {
                if (domain != IntPtr.Zero)
                    NetApiBufferFree(domain);
            }

            IntPtr cloudJoin;
            try
            {
                status = NetGetAadJoinInformation(null, out cloudJoin);
            }
            catch (EntryPointNotFoundException)
            {
                return Environment.OSVersion.Version.Major == 6 && Environment.OSVersion.Version.Minor >= 1;
            }
            try
            {
                return status == 0 && cloudJoin == IntPtr.Zero;
            }
            finally
            {
                if (cloudJoin != IntPtr.Zero)
                    NetFreeAadJoinInformation(cloudJoin);
            }
        }

        internal static async Task<string> DiagnoseDnsAsync(string hostname, bool repair)
        {
            if (string.IsNullOrWhiteSpace(hostname))
                return "برای بررسی دی‌ان‌اس، یک سرور انتخاب کنید.";
            IPAddress numericalAddress;
            if (IPAddress.TryParse(hostname, out numericalAddress))
                return "سرور با نشانی عددی ثبت شده است و برای پیدا کردن آن به دی‌ان‌اس نیاز نیست.";
            if (Uri.CheckHostName(hostname) != UriHostNameType.Dns)
                return "نام دامنهٔ سرور معتبر نیست.";

            string firstFailure = await ResolveFailureAsync(hostname).ConfigureAwait(false);
            if (firstFailure == null)
                return "دی‌ان‌اس ویندوز نشانی سرور را پیدا کرد.";
            if (!NetworkInterface.GetIsNetworkAvailable())
                return firstFailure + " اتصال شبکه در دسترس نیست.";
            if (!repair)
                return firstFailure;

            int flush;
            try
            {
                flush = await Task.Run(() => RequestMaintenance("--flush-dns")).ConfigureAwait(false);
            }
            catch (Win32Exception)
            {
                return firstFailure + " پاک‌سازی حافظهٔ موقت انجام نشد.";
            }
            if (flush != 0)
                return firstFailure + " " + WithCode("پاک‌سازی حافظهٔ موقت انجام نشد.", flush);
            string retryFailure = await ResolveFailureAsync(hostname).ConfigureAwait(false);
            return retryFailure == null
                ? "پس از پاک‌سازی حافظهٔ موقت دی‌ان‌اس، نشانی سرور پیدا شد."
                : "حافظهٔ موقت دی‌ان‌اس پاک شد. " + retryFailure;
        }

        private static async Task<string> ResolveFailureAsync(string hostname)
        {
            Task<IPAddress[]> lookup = Dns.GetHostAddressesAsync(hostname);
            if (await Task.WhenAny(lookup, Task.Delay(ResolveTimeoutMs)).ConfigureAwait(false) != lookup)
            {
                // The .NET Framework resolver cannot cancel an in-flight operating system query.
                ObserveLookupFailure(lookup);
                return "پاسخ دی‌ان‌اس در زمان تعیین‌شده نرسید.";
            }

            try
            {
                IPAddress[] addresses = await lookup.ConfigureAwait(false);
                return addresses.Length != 0 ? null : "دی‌ان‌اس برای نام سرور نشانی برنگرداند.";
            }
            catch (SocketException error)
            {
                if (error.SocketErrorCode == SocketError.HostNotFound || error.SocketErrorCode == SocketError.NoData)
                    return "دی‌ان‌اس ویندوز نشانی سرور را پیدا نکرد.";
                return WithCode("دی‌ان‌اس ویندوز نتوانست نام سرور را بررسی کند.", error.ErrorCode);
            }
        }

        private static void ObserveLookupFailure(Task<IPAddress[]> lookup)
        {
            lookup.ContinueWith(task => task.Exception.Handle(exception => true),
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        private static int RunSystemCommand(string executable, string arguments)
        {
            using (var process = new Process())
            {
                process.StartInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, executable), arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.SystemDirectory
                };
                if (!process.Start())
                    return -1;
                if (process.WaitForExit(12000))
                    return process.ExitCode;
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                return -2;
            }
        }

        private static int ReadDword(RegistryKey root, string path, string name, int fallback)
        {
            using (RegistryKey key = root.OpenSubKey(path))
            {
                object value = key == null ? null : key.GetValue(name);
                return value is int ? (int)value : fallback;
            }
        }

        private static string WithCode(string message, int error)
        {
            return message + " کد وضعیت " + error.ToString(CultureInfo.InvariantCulture);
        }

        internal sealed class ProxyState
        {
            internal readonly uint Flags;
            internal readonly string Server;
            internal readonly string Bypass;
            internal readonly string AutoConfigUrl;

            internal ProxyState(uint flags, string server, string bypass, string autoConfigUrl)
            {
                Flags = flags;
                Server = server ?? string.Empty;
                Bypass = bypass ?? string.Empty;
                AutoConfigUrl = autoConfigUrl ?? string.Empty;
            }

            internal bool IsValid
            {
                get
                {
                    return (Flags & ~15u) == 0 && Server.IndexOf('\0') < 0 &&
                        Bypass.IndexOf('\0') < 0 && AutoConfigUrl.IndexOf('\0') < 0;
                }
            }

            internal bool Matches(ProxyState other)
            {
                return Flags == other.Flags && Server == other.Server && Bypass == other.Bypass &&
                    AutoConfigUrl == other.AutoConfigUrl;
            }

            internal bool UsesServer(string server)
            {
                return (Flags & 2u) != 0 && string.Equals(Server, server, StringComparison.OrdinalIgnoreCase);
            }
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct OptionValue
        {
            [FieldOffset(0)] internal uint Number;
            [FieldOffset(0)] internal IntPtr Text;
            [FieldOffset(0)] internal System.Runtime.InteropServices.ComTypes.FILETIME Time;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ConnectionOption
        {
            internal uint Id;
            internal OptionValue Value;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ConnectionOptionList
        {
            internal int Size;
            internal IntPtr Connection;
            internal int Count;
            internal int Error;
            internal IntPtr Options;
        }

        [DllImport("wininet.dll", EntryPoint = "InternetQueryOptionW", SetLastError = true)]
        private static extern bool InternetQueryOptionList(IntPtr handle, uint option, ref ConnectionOptionList list, ref int length);
        [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
        private static extern bool InternetSetOptionList(IntPtr handle, uint option, ref ConnectionOptionList list, int length);
        [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
        private static extern bool InternetSetOptionSignal(IntPtr handle, uint option, IntPtr data, int length);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalFree(IntPtr memory);
        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);
        [DllImport("advapi32.dll")]
        private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetGetJoinInformation(string serverName, out IntPtr name, out int joined);
        [DllImport("netapi32.dll")]
        private static extern int NetApiBufferFree(IntPtr buffer);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetGetAadJoinInformation(string tenantId, out IntPtr joinInfo);
        [DllImport("netapi32.dll")]
        private static extern void NetFreeAadJoinInformation(IntPtr joinInfo);
    }
}
