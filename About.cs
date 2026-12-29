using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace OgConect
{
    internal sealed partial class MainWindow
    {
        private const string OfficialProject = "https://github.com/" + UpdatePolicy.Project;

        private void ShowAbout()
        {
            Find<TextBlock>("AppVersion").Text = "نسخهٔ " + ApplicationVersion();
            Find<TextBlock>("SupportPreview").Text = SupportReport();
            Find<TextBlock>("AboutMessage").Text = "";
            ShowPanel("AboutPanel", "دربارهٔ ما");
            Find<Button>("ReadGuide").Focus();
        }

        private static string ApplicationVersion()
        {
            Version version = Assembly.GetExecutingAssembly().GetName().Version;
            return version.ToString(version.Revision == 0 ? 3 : 4);
        }

        // Build the preview and clipboard text exclusively from system and application values.
        private static string SupportReport()
        {
            return "Og CONECT     " + ApplicationVersion() + Environment.NewLine +
                "نسخهٔ ویندوز " + Environment.OSVersion.Version.ToString(3) + Environment.NewLine +
                "معماری سیستم " + (Environment.Is64BitOperatingSystem ? "۶۴ بیتی" : "۳۲ بیتی");
        }

        private void CopySupportReport()
        {
            var message = Find<TextBlock>("AboutMessage");
            try
            {
                Clipboard.SetText(SupportReport());
                message.Text = "گزارش کپی شد.";
            }
            catch (ExternalException)
            {
                message.Text = "کپی انجام نشد. دوباره تلاش کنید.";
            }
        }

        private void OpenGuide()
        {
            if(!UpdatePolicy.Configured){
                Find<TextBlock>("AboutMessage").Text="لینک سرور یا اشتراک را کپی کنید و «افزودن و اتصال» را بزنید. برای ابزارهای هر سرور روی آن راست‌کلیک کنید.";
                return;
            }
            string url = OfficialProject + "#readme";
            var message = Find<TextBlock>("AboutMessage");
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                message.Text = "";
            }
            catch (Win32Exception)
            {
                message.Text = "مرورگر باز نشد. مرورگر پیش‌فرض ویندوز را بررسی کنید.";
            }
        }
    }
}
