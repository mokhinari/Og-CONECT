using System;
using System.Diagnostics;
using System.Net;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace OgConect
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender,e) => {
                if(!string.Equals(new System.Reflection.AssemblyName(e.Name).Name,"zxing",StringComparison.OrdinalIgnoreCase))return null;
                using(var file=typeof(Program).Assembly.GetManifestResourceStream("zxing.dll"))
                using(var bytes=new System.IO.MemoryStream()){file.CopyTo(bytes);return System.Reflection.Assembly.Load(bytes.ToArray());}
            };
            bool elevated;
            using (var identity = WindowsIdentity.GetCurrent())
                elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            int parent;
            if(elevated && args.Length==3 && args[0]=="--tun" && int.TryParse(args[2],out parent))
                return TunAdapter.Run(args[1],parent);
            if (args.Length == 1 && elevated)
                return WindowsIntegration.RunMaintenance(args[0]);
            if (elevated)
            {
                MessageBox.Show("برای اجرای امن هسته، برنامه را از حساب عادی و بدون گزینهٔ اجرای مدیر باز کنید.",
                    "Og CONECT", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
            if (args.Length==3 && args[0]=="--apply-update")return PortableUpdate.Apply(args[1],args[2]);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            string sid;
            using (var identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
            using (var mutex = new Mutex(false, @"Global\OGSConnect-" + sid))
            {
                if (args.Length != 0) return WatchProxy(args, mutex);
                bool acquired;
                try { acquired = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                {
                    ActivateExistingWindow();
                    return 0;
                }
                try
                {
                    try { Bundle.Prepare(); }
                    catch { MessageBox.Show("فایل‌های برنامه آماده نشدند. فضای خالی و دسترسی پوشهٔ کاربر را بررسی کنید.", "Og CONECT"); return 1; }
                    var application = new System.Windows.Application();
                    var window = new MainWindow();
                    window.ConfigureClockPreference(ProfileStore.LoadAutoClock, ProfileStore.SaveAutoClock);
                    application.Run(window);
                }
                finally { mutex.ReleaseMutex(); }
            }
            return 0;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr handle);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr handle);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr handle, int command);

        private static void ActivateExistingWindow()
        {
            using (var current = Process.GetCurrentProcess())
            {
                for (int attempt = 0; attempt < 30; attempt++)
                {
                    foreach (var candidate in Process.GetProcessesByName(current.ProcessName))
                    using (candidate)
                    {
                        try
                        {
                            if (candidate.Id == current.Id || candidate.SessionId != current.SessionId ||
                                candidate.MainWindowTitle != "Og CONECT") continue;
                            var handle = candidate.MainWindowHandle;
                            if (handle == IntPtr.Zero) continue;
                            if (IsIconic(handle)) ShowWindowAsync(handle, 9);
                            SetForegroundWindow(handle);
                            return;
                        }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
                    Thread.Sleep(100);
                }
            }
        }

        private static int WatchProxy(string[] args, Mutex mutex)
        {
            int pid;
            if (args.Length != 2 || args[0] != "--watch-proxy" || !int.TryParse(args[1], out pid) || pid <= 0)
                return 1;
            try
            {
                using (var parent = Process.GetProcessById(pid)) parent.WaitForExit();
            }
            catch (ArgumentException) { /* Parent already exited. */ }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { return 1; }
            try { if (!mutex.WaitOne(0)) return 0; }
            catch (AbandonedMutexException) { }
            try { WindowsIntegration.RecoverProxy(); return 0; }
            catch { return 1; }
            finally { mutex.ReleaseMutex(); }
        }
    }
}

