using System;
using System.Windows;
using System.Windows.Controls;

namespace OgConect
{
    internal sealed partial class MainWindow
    {
        private Routing routing = new Routing();
        private enum RouteMode { Proxy, IranDirect, Direct }
        private RouteMode routeMode;

        private void ShowSettings()
        {
            ShowPanel("SettingsPanel", "تنظیمات مسیریابی");
            EditRouting(routing ?? new Routing());
            if (routing == null) RoutingError("تنظیمات قبلی خوانده نشد. برای ادامه مسیر دلخواه را ذخیره کنید.");
            Find<Button>(routeMode == RouteMode.IranDirect ? "IranDefault" :
                routeMode == RouteMode.Direct ? "DirectDefault" : "ProxyDefault").Focus();
        }

        private static RouteMode ModeOf(Routing settings)
        {
            // Older versions allowed both switches. Direct was the effective default in that case.
            return settings.DefaultDirect ? RouteMode.Direct :
                settings.DirectIran ? RouteMode.IranDirect : RouteMode.Proxy;
        }

        private void EditRouting(Routing settings)
        {
            SelectRouteMode(ModeOf(settings));
            Find<TextBox>("RouteDirect").Text = settings.Direct ?? "";
            Find<TextBox>("RouteProxy").Text = settings.Proxy ?? "";
            Find<TextBox>("RouteBlock").Text = settings.Block ?? "";
            RoutingError("");
        }

        private void SelectRouteMode(RouteMode mode)
        {
            routeMode = mode;
            MarkRoutes(false, mode);
            Find<TextBlock>("RoutingHint").Text = mode == RouteMode.IranDirect
                ? "دامنه‌های ‎.ir و ‎.ایران و آی‌پی‌های ایران مستقیم باز می‌شوند و بقیه از پراکسی می‌گذرند."
                : mode == RouteMode.Direct
                    ? "فقط سایت‌های فهرست پراکسی و آزمون اتصال از سرور می‌گذرند. بقیه مستقیم باز می‌شوند."
                    : "همهٔ درخواست‌ها از پراکسی می‌گذرند، مگر اینکه برایشان قانون دیگری بنویسید.";
        }

        private void MarkRoutes(bool quick, RouteMode? mode)
        {
            MarkMode(quick ? "QuickIran" : "IranDefault", quick ? "ایران مستقیم" : "ایران مستقیم، بقیه پراکسی", mode == RouteMode.IranDirect);
            MarkMode(quick ? "QuickProxy" : "ProxyDefault", "همه با پراکسی", mode == RouteMode.Proxy);
            MarkMode(quick ? "QuickDirect" : "DirectDefault", "فقط فهرست پراکسی", mode == RouteMode.Direct);
        }

        private void MarkMode(string name, string title, bool selected)
        {
            var button = Find<Button>(name);
            button.Background = selected ? normal : BrushFrom("#1B2C45");
            button.Content = selected ? "✓  " + title : title;
            System.Windows.Automation.AutomationProperties.SetName(button, selected ? title + "، انتخاب شده" : title);
        }

        private void RoutingError(string text)
        {
            var error = Find<TextBlock>("RouteError");
            error.Text = text;
            error.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void QuickRoute(RouteMode mode, Action<Routing> store)
        {
            if (busy || routing == null || ModeOf(routing) == mode) return;
            CommitRouting(new Routing {
                DefaultDirect = mode == RouteMode.Direct, DirectIran = mode == RouteMode.IranDirect,
                Direct = routing.Direct, Proxy = routing.Proxy, Block = routing.Block
            }, store, true);
        }

        private void SaveRouting(Action<Routing> store)
        {
            var next = new Routing
            {
                DefaultDirect = routeMode == RouteMode.Direct,
                DirectIran = routeMode == RouteMode.IranDirect,
                Direct = Find<TextBox>("RouteDirect").Text,
                Proxy = Find<TextBox>("RouteProxy").Text,
                Block = Find<TextBox>("RouteBlock").Text
            };
            CommitRouting(next, store, false);
        }

        private void CommitRouting(Routing next, Action<Routing> store, bool quick)
        {
            Action<string> errorMessage = quick ? (Action<string>)Notify : RoutingError;
            try
            {
                next.Configuration();
                store(next);
            }
            catch (FormatException error) { errorMessage(error.Message); return; }
            catch { errorMessage("ذخیرهٔ تنظیمات مسیریابی انجام نشد. دوباره تلاش کنید."); return; }
            routing = next;
            if (quick) MarkRoutes(true, ModeOf(next));
            else HidePanel();
            Notify(connected ? "مسیریابی ذخیره شد. برای اعمال آن، قطع و دوباره وصل شوید." : "تنظیمات مسیریابی ذخیره شد.");
        }
    }
}
