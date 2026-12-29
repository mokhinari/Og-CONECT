using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;

namespace OgConect
{
    internal sealed partial class ServerRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public string Latency { get; private set; }
        public string PingHint { get { return NetworkTests.UsesUdp(Profile) ?
            "پینگ میزبان با ICMP، بدون بررسی درگاه سرویس" : "زمان اتصال مستقیم به درگاه TCP، بدون بررسی احراز هویت"; } }
        internal void SetLatency(string value)
        {
            Latency = value;
            var changed = PropertyChanged;
            if (changed != null) changed(this, new PropertyChangedEventArgs("Latency"));
        }
        private static readonly string[] Tiles = { "#35335C", "#193E42", "#47304B", "#283C59", "#423452" };
        private static readonly string[] Inks = { "#C4BCFF", "#7AE5D1", "#FFBADA", "#9EC9FB", "#DCACFF" };
        internal Profile Profile { get; private set; }
        internal bool Manual { get; private set; }
        public string Origin { get { return Manual ? "دستی" : ""; } }
        public string Name { get; private set; }
        public ImageSource Flag { get; private set; }
        public string Country { get; private set; }
        public string Protocol { get; private set; }
        public string Endpoint { get; private set; }
        public string Monogram { get; private set; }
        public string Tile { get; private set; }
        public string Ink { get; private set; }

        internal ServerRow(Profile item, int index, bool manual)
        {
            Profile = item;
            Manual = manual;
            string host = item.Host.Contains(":") ? "[" + item.Host + "]" : item.Host;
            Endpoint = host + ":" + item.Port;
            string security = item.Security == "tls" ? " · TLS" : item.Security == "reality" ? " · REALITY" : "";
            Protocol = item.Protocol.ToUpperInvariant() + security;
            string country, title;
            Flag = CountryFlags.Find(item.Name, out country, out title);
            Country = country;
            Name = title;
            if (Flag == null)
                Monogram = string.IsNullOrEmpty(item.Name) ? "•" : StringInfo.GetNextTextElement(item.Name).ToUpperInvariant();
            Tile = Tiles[index % Tiles.Length];
            Ink = Inks[index % Inks.Length];
        }
        public override string ToString() { return Profile.Name + " " + Country + " " + Protocol + " " + Endpoint; }
    }

    internal sealed partial class MainWindow : Window
    {
        private readonly Grid root;
        private readonly ProxyEngine engine = new ProxyEngine(ProxyEngine.DefaultCorePath);
        private Dictionary<string, List<Profile>> groups = new Dictionary<string, List<Profile>>(StringComparer.Ordinal);
        private readonly List<ServerRow> rows = new List<ServerRow>();
        private readonly DispatcherTimer watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly Stopwatch duration = new Stopwatch();
        private readonly ListBox servers;
        private ServerRow connectedRow;
        private readonly TextBox links, search;
        private readonly TextBlock report, feedback, health;
        private readonly Button connect;
        private readonly CheckBox autoClock;
        private readonly Grid overlay;
        private readonly Grid workspace;
        private readonly Canvas wave;
        private readonly Brush normal, active;
        private readonly Brush muted = BrushFrom("#C3C1FF");
        private readonly Brush danger = BrushFrom("#FF92AE");
        private readonly Brush green = BrushFrom("#63EBC4");
        private bool busy, connected, connecting, cancelConnection, proxyNeedsRecovery, closeRequested;
        private string[] sourceKeys = new string[0];
        private IInputElement previousFocus;

        internal MainWindow()
        {
            Title = "Og CONECT";
            Width = 1100;
            Height = 760;
            MinWidth = 900;
            MinHeight = 585;
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BrushFrom("#0B0B10");
            WindowChrome.SetWindowChrome(this, new WindowChrome {
                CaptionHeight = 0, GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(6),
                CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false
            });
            using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Dashboard.xaml"))
                root = (Grid)XamlReader.Load(resource);
            Content = root;
            var assembly = Assembly.GetExecutingAssembly();
            using (var input = assembly.GetManifestResourceStream("OGS.png"))
            {
                var logo = System.Windows.Media.Imaging.BitmapFrame.Create(input,
                    System.Windows.Media.Imaging.BitmapCreateOptions.None,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                var brush = new ImageBrush(logo);
                brush.Freeze();
                Find<Rectangle>("HeaderLogo").Fill = brush;
                Find<Rectangle>("AboutLogo").Fill = brush;
            }
            using (var input = assembly.GetManifestResourceStream("OGS.ico"))
                Icon = System.Windows.Media.Imaging.BitmapFrame.Create(input,
                    System.Windows.Media.Imaging.BitmapCreateOptions.None,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            FontFamily = new FontFamily(new Uri(Bundle.Root), "./assets/#Vazirmatn, Segoe UI, Tahoma");
            servers = Find<ListBox>("Servers");
            links = Find<TextBox>("Links");
            search = Find<TextBox>("Search");
            report = Find<TextBlock>("Report");
            feedback = Find<TextBlock>("Feedback");
            health = Find<TextBlock>("Health");
            connect = Find<Button>("Connect");
            autoClock = Find<CheckBox>("AutoClock");
            overlay = Find<Grid>("Overlay");
            workspace = Find<Grid>("Workspace");
            wave = Find<Canvas>("Wave");
            normal = (Brush)root.Resources["Primary"];
            active = new LinearGradientBrush(Color.FromRgb(29, 189, 157), Color.FromRgb(6, 120, 111), 60);
            WireEvents();
            WireEditor();
            WireLibrary();
            Find<Button>("OpenLicenses").Click += (s,e)=>{
                try { Process.Start(new ProcessStartInfo(Bundle.Root){UseShellExecute=true}); }
                catch { Find<TextBlock>("AboutMessage").Text="پوشهٔ برنامه باز نشد."; }
            };
            UpdateControls();
            Loaded += OnLoaded;
            Closing += HandleClosing;
        }

        private T Find<T>(string name) where T : class
        {
            var element = root.FindName(name) as T;
            if (element == null) throw new InvalidDataException("Missing element: " + name);
            return element;
        }

        private static SolidColorBrush BrushFrom(string hex)
        {
            var result = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            result.Freeze();
            return result;
        }

        private void WireEvents()
        {
            Find<Button>("CloseApp").Click += (sender, e) => Close();
            Find<Button>("MinimizeApp").Click += (sender, e) => WindowState = WindowState.Minimized;
            Find<Button>("MaximizeApp").Click += (sender, e) => ToggleMaximize();
            Find<Grid>("TitleArea").MouseLeftButtonDown += (sender, e) =>
            {
                if (e.ClickCount == 2) ToggleMaximize();
                else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
            };
            PreviewKeyDown += HandleKey;
            Find<Button>("ShowSettings").Click += (sender, e) => ShowSettings();
            Find<Button>("QuickIran").Click += (sender, e) => QuickRoute(RouteMode.IranDirect, ProfileStore.SaveRouting);
            Find<Button>("QuickProxy").Click += (sender, e) => QuickRoute(RouteMode.Proxy, ProfileStore.SaveRouting);
            Find<Button>("QuickDirect").Click += (sender, e) => QuickRoute(RouteMode.Direct, ProfileStore.SaveRouting);
            Find<Button>("IranDefault").Click += (sender, e) => SelectRouteMode(RouteMode.IranDirect);
            Find<Button>("ProxyDefault").Click += (sender, e) => SelectRouteMode(RouteMode.Proxy);
            Find<Button>("DirectDefault").Click += (sender, e) => SelectRouteMode(RouteMode.Direct);
            Find<Button>("ResetRouting").Click += (sender, e) => EditRouting(new Routing());
            Find<Button>("SaveRouting").Click += (sender, e) => SaveRouting(ProfileStore.SaveRouting);
            Find<Button>("ShowDiagnostics").Click += (sender, e) => ShowPanel("DiagnosticPanel", "عیب‌یابی اتصال");
            Find<Button>("ShowAbout").Click += (sender, e) => ShowAbout();
            Find<Button>("ShowUpdates").Click += async (sender, e) => await ShowUpdatesAsync();
            Find<Button>("CheckUpdate").Click += async (sender, e) => await CheckForUpdatesAsync(true);
            Find<Button>("GetUpdate").Click += async (sender, e) => await UpdateActionAsync();
            Find<Button>("DeferUpdate").Click += (sender, e) => DeferUpdate();
            Find<Button>("ReadGuide").Click += (sender, e) => OpenGuide();
            Find<Button>("InstallButton").Click += async (sender, e) => await UpdateActionAsync();
            Find<Button>("CopySupport").Click += (sender, e) => CopySupportReport();
            Find<Button>("FirstPaste").Click += (sender,e) => Find<Button>("QuickPaste").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Find<Button>("QuickPaste").Click += async (sender,e) => {
                if (busy || connected) return;
                string input = ReadClipboard(Clipboard.GetText, Notify);
                if (input != null) await ImportEntries(input,true,true);
            };
            Find<Button>("OpenImport").Click += (sender, e) => ShowPanel("ImportPanel", "افزودن سرور یا اشتراک");
            Find<Button>("Dismiss").Click += (sender, e) => HidePanel();
            overlay.MouseLeftButtonDown += (sender, e) => { if (e.OriginalSource == overlay) HidePanel(); };
            Find<Button>("Paste").Click += (sender, e) =>
            {
                var value = ReadClipboard(Clipboard.GetText, ImportMessage);
                if (value == null) return;
                links.Text = value;
                links.Focus();
                links.CaretIndex = links.Text.Length;
            };
            Find<Button>("Import").Click += async (sender, e) => await ImportLinks();
            Find<Button>("Refresh").Click += async (sender, e) => await RefreshSubscriptions();
            Find<Button>("PingServers").Click += async (sender, e) => await PingServersAsync();
            Find<Button>("SpeedTest").Click += async (sender, e) => await SpeedTestAsync();
            Find<Button>("Remove").Click += (sender, e) => RemoveProfile();
            Find<Button>("Manage").Click += (sender, e) => OpenManager();
            Find<ListBox>("Sources").SelectionChanged += (sender, e) => UpdateControls();
            Find<Button>("DeleteSource").Click += (sender, e) => RemoveSubscription();
            search.TextChanged += (sender, e) => Filter(Selected);
            servers.SelectionChanged += (sender, e) =>
            {
                if (!connected && !connecting)
                {
                    SetState("قطع", "", muted);
                    report.Text = "هنوز بررسی انجام نشده است.";
                }
                UpdateControls();
            };
            servers.PreviewMouseLeftButtonDown += async (sender, e) =>
            {
                if (!connected || Keyboard.Modifiers==ModifierKeys.Control || Keyboard.Modifiers==ModifierKeys.Shift) return;
                var source = e.OriginalSource as DependencyObject;
                var item = source == null ? null : ItemsControl.ContainerFromElement(servers, source) as ListBoxItem;
                if (item == null) return;
                // A single click must not change the active selection.
                e.Handled = true;
                if (e.ClickCount == 2) await SwitchServerAsync(item.Content as ServerRow, candidate => candidate.ProbeAsync());
            };
            servers.MouseDoubleClick += async (sender, e) =>
            {
                var source = e.OriginalSource as DependencyObject;
                if (e.ChangedButton == MouseButton.Left && source != null && ItemsControl.ContainerFromElement(servers, source) is ListBoxItem && !busy && !connected)
                    await ToggleConnection();
            };
            connect.Click += async (sender, e) => await ToggleConnection();
            Find<Button>("Time").Click += async (sender, e) => await Diagnose(WindowsIntegration.SynchronizeClockAsync);
            Find<Button>("Dns").Click += async (sender, e) => await Diagnose(() => WindowsIntegration.DiagnoseDnsAsync(Selected.Host, true));
            Find<Button>("Firewall").Click += async (sender, e) => await Diagnose(() => TestServerRoute(Selected));
            Find<Button>("Probe").Click += async (sender, e) => await Diagnose(async () => await engine.ProbeAsync()
                ? "درخواست آزمایشی از پراکسی عبور کرد." : "آزمون پراکسی پاسخ نگرفت.");
            wave.SizeChanged += (sender, e) => DrawWave();
            watchdog.Tick += (sender, e) =>
            {
                if (connected && (!engine.IsRunning || (tunnelMode && !TunnelAlive)))
                {
                    Disconnect();
                    SetState("اتصال قطع شد", "هسته متوقف شد. برای اتصال دوباره تلاش کنید.", danger);
                }
                ShowDuration();
            };
        }

        private void OnLoaded(object sender, RoutedEventArgs args)
        {
            try { WindowsIntegration.RecoverProxy(); }
            catch { proxyNeedsRecovery = true; Notify("بازیابی تنظیمات پراکسی انجام نشد."); }
            LoadFavorites();
            try { groups = ProfileStore.Load(); }
            catch { storeUnreadable = true; Notify("فهرست قبلی خوانده نشد. تغییرات این نشست موقت است."); }
            try { routing = ProfileStore.LoadRouting(); }
            catch { routing = null; Notify("مسیریابی خوانده نشد. تنظیمات را بررسی و دوباره ذخیره کنید."); }
            DisplayProfiles();
            SetCategory("AllRows", Selected);
            watchdog.Start();
            StartUpdateChecks();
        }

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private string ReadClipboard(Func<string> read, Action<string> message)
        {
            try
            {
                string value = read();
                if (string.IsNullOrWhiteSpace(value)) { message("متنی در حافظه پیدا نشد."); return null; }
                if (value.Length > links.MaxLength) { message("متن ورودی بیش از حد طولانی است."); return null; }
                return value.Trim();
            }
            catch (System.Runtime.InteropServices.ExternalException) { message("خواندن حافظه ممکن نشد."); return null; }
        }

        private async Task PasteServerLinks(Func<string> read)
        {
            if (busy || overlay.Visibility == Visibility.Visible) return;
            var value = ReadClipboard(read, Notify);
            if (value != null) await ImportEntries(value, true);
        }

        private async void HandleKey(object sender, KeyEventArgs e)
        {
            if (!overlay.IsVisible && !busy && !search.IsKeyboardFocusWithin) {
                if (e.Key==Key.A && Keyboard.Modifiers==ModifierKeys.Control) {e.Handled=true;if(!e.IsRepeat)ToggleRows();return;}
                if (e.Key==Key.Delete && !connected) {e.Handled=true;if(!e.IsRepeat)RemoveProfile();return;}
            }
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control &&
                overlay.Visibility != Visibility.Visible && !search.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                if (!e.IsRepeat) await PasteServerLinks(Clipboard.GetText);
                return;
            }
            if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control && !overlay.IsVisible && !busy)
            {
                e.Handled = true;
                ShowSettings();
                return;
            }
            if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (!e.IsRepeat && overlay.Visibility != Visibility.Visible) ShowAbout();
                return;
            }
            if (e.IsRepeat && (e.Key == Key.Escape || (e.Key == Key.Enter && (!links.IsVisible || Keyboard.Modifiers == ModifierKeys.Control))))
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                if (e.OriginalSource is ComboBox && ((ComboBox)e.OriginalSource).IsDropDownOpen) return;
                if (overlay.IsVisible) HidePanel();
                else if (connecting) await ToggleConnection();
                else search.Clear();
                e.Handled = true;
            }
            if (e.Key == Key.Enter && overlay.IsVisible && links.IsVisible && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                await ImportLinks();
                return;
            }
            if (!overlay.IsVisible && e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && search.IsEnabled)
            {
                e.Handled = true;
                search.Focus();
                search.SelectAll();
            }
            if (e.Key == Key.Enter && !overlay.IsVisible && (servers.IsKeyboardFocusWithin || Keyboard.Modifiers == ModifierKeys.Control))
            {
                e.Handled = true;
                await ToggleConnection();
            }
        }

        private void ShowPanel(string name, string title)
        {
            previousFocus = Keyboard.FocusedElement;
            foreach (var panel in new[] { "QRPanel", "DiagnosticPanel", "ManagerPanel", "ImportPanel", "ManualPanel", "AboutPanel", "UpdatePanel", "SettingsPanel" })
                Find<StackPanel>(panel).Visibility = name == panel ? Visibility.Visible : Visibility.Collapsed;
            bool entry = name == "ImportPanel" && editing == null;
            Find<Grid>("EntryTabs").Visibility = entry ? Visibility.Visible : Visibility.Collapsed;
            Find<Border>("Dialog").Width = name == "SettingsPanel" ? 670 : entry || name == "ManualPanel" ? 590 : 494;
            Find<TextBlock>("DialogTitle").Text = title;
            overlay.Visibility = Visibility.Visible;
            workspace.IsEnabled = false;
            ImportMessage("");
            if (entry) SelectEntryTab(false);
            else if (name == "ImportPanel") links.Focus();
            else Find<Button>("Dismiss").Focus();
        }

        private void HidePanel(bool completed = false)
        {
            if (!completed && busy && Find<StackPanel>("ImportPanel").Visibility == Visibility.Visible) return;
            overlay.Visibility = Visibility.Collapsed;
            Find<Image>("QRBitmap").Source=null;
            workspace.IsEnabled = true;
            links.Clear();
            ClearEditor();
            UpdateControls();
            if (previousFocus != null) Keyboard.Focus(previousFocus);
        }

        private void Notify(string message)
        {
            feedback.Text = message;
            feedback.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            feedback.ToolTip = message;
        }

        private void ImportMessage(string message)
        {
            Find<TextBlock>("ImportMessage").Text = message;
        }

        private void ShowDuration()
        {
            var elapsed = duration.Elapsed;
            Find<TextBlock>("Elapsed").Text = string.Format(CultureInfo.InvariantCulture,
                "{0:00}:{1:00}:{2:00}", (int)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds);
        }

        private ServerRow CurrentRow
        {
            get { return connectedRow ?? servers.SelectedItem as ServerRow; }
        }

        private Profile Selected
        {
            get
            {
                var row = CurrentRow;
                return row == null ? null : row.Profile;
            }
        }

        private void DisplayProfiles()
        {
            if (pingTest != null) pingTest.Cancel();
            var selected = Selected;
            rows.Clear();
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in groups.OrderBy(pair => pair.Key.Length == 0 ? 0 : 1))
            {
                bool manual = group.Key.Length == 0;
                foreach (var profile in group.Value)
                {
                    if (manual || unique.Add(profile.SourceLink))
                        {
                            var row=new ServerRow(profile, rows.Count, manual);
                            row.Favorite=favorites.Contains(row.Key);
                            rows.Add(row);
                        }
                }
            }
            Filter(selected);
        }

        private void Filter(Profile selected)
        {
            string term = search.Text.Trim();
            Func<ServerRow, bool> visible = row => (category == "AllRows" || (category == "StarRows" ? row.Favorite : row.Manual == (category == "DirectRows")))
                && (term.Length == 0 || row.ToString().IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
            var matches = rows.Where(visible).ToList();
            // A pasted subscription can replace its active entry. Keep that row only
            // in the connected view, never in the saved subscription.
            var current = connectedRow;
            if (current != null && visible(current))
            {
                selected = current.Profile;
                if (!matches.Any(row => row.Profile == selected))
                {
                    int index = matches.FindIndex(row => row.Manual == current.Manual &&
                        row.Profile.SourceLink == current.Profile.SourceLink);
                    if (index >= 0) matches[index] = current;
                    else matches.Insert(0, current);
                }
            }
            if(sortOrder!=0) matches=matches.OrderBy(r=>!r.Milliseconds.HasValue)
                .ThenBy(r=>sortOrder*r.Milliseconds.GetValueOrDefault()).ToList();
            servers.ItemsSource = matches;
            servers.SelectedItem = matches.FirstOrDefault(row => row.Profile == selected)
                ?? matches.FirstOrDefault(row => selected != null && row.Profile.SourceLink == selected.SourceLink)
                ?? (connected ? null : matches.FirstOrDefault());
            if (servers.SelectedItem != null) servers.ScrollIntoView(servers.SelectedItem);
            Find<TextBlock>("ServerCount").Text = Persian(matches.Count);
            Find<TextBlock>("SearchHint").Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Find<StackPanel>("Empty").Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Find<TextBlock>("EmptyTitle").Text = rows.Count == 0 ? "اولین اتصال" : "سروری پیدا نشد";
            Find<TextBlock>("EmptyBody").Text = rows.Count == 0 ? "لینک سرور یا اشتراک را کپی کنید و دکمهٔ زیر را بزنید." : "فیلتر یا عبارت جست‌وجو را تغییر دهید.";
            UpdateControls();
        }

        private static string Persian(int number)
        {
            return new string(number.ToString(CultureInfo.InvariantCulture).Select(n => (char)('۰' + n - '0')).ToArray());
        }

        private void OpenManager()
        {
            if (busy || connected) return;
            sourceKeys = groups.Keys.Where(key => key.Length > 0).ToArray();
            var list = Find<ListBox>("Sources");
            list.ItemsSource = sourceKeys.Select((source, i) =>
                string.Format("اشتراک {0}   ·   {1}   ·   {2} سرور", Persian(i + 1), new Uri(source).IdnHost, Persian(groups[source].Count))).ToList();
            list.SelectedIndex = -1;
            ShowPanel("ManagerPanel", "مدیریت اشتراک‌ها");
            UpdateControls();
        }

        private void RemoveSubscription()
        {
            int index = Find<ListBox>("Sources").SelectedIndex;
            if (index < 0 || index >= sourceKeys.Length || busy || connected) return;
            groups.Remove(sourceKeys[index]);
            DisplayProfiles();
            SaveProfiles();
            HidePanel();
        }

        private void SetState(string text, string details, Brush color)
        {
            var status = Find<TextBlock>("Status");
            status.Text = text;
            status.Foreground = color;
            Find<Ellipse>("StatusDot").Fill = color;
            health.Text = details;
        }

        private void UpdateControls()
        {
            bool unlocked = !busy && !connected;
            bool hasSources = groups.Keys.Any(key => key.Length > 0);
            var target = Selected;
            bool hasProfile = target != null;
            bool importShown = Find<StackPanel>("ImportPanel").Visibility == Visibility.Visible && overlay.Visibility == Visibility.Visible;
            bool blocked = updates.Required && !connecting && !connected;
            string action = connecting ? (connected ? "لغو تعویض سرور" : "لغو اتصال") : connected ? "قطع اتصال" : blocked ? "به‌روزرسانی لازم است" :
                hasProfile ? "اتصال" : rows.Count>0?"انتخاب سرور":"افزودن سرور";
            Find<TextBlock>("Action").Text = !connecting && !connected && !blocked && hasProfile ? "برای اتصال کلیک کنید" : action;
            connect.ToolTip = action;
            AutomationProperties.SetName(connect, action);
            connect.IsEnabled = connecting ? !cancelConnection : !busy && !blocked;
            connect.Background = connected ? active : normal;
            servers.IsEnabled = !busy;
            search.IsEnabled = !busy;
            servers.ToolTip = connected ? "برای تعویض سرور روی سرور دیگری دوبار کلیک کنید." : null;
            links.IsReadOnly = !unlocked;
            Find<Button>("OpenImport").IsEnabled = unlocked;
            Visibility populated = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Find<Grid>("SearchBar").Visibility = populated;
            Find<StackPanel>("Filters").Visibility = populated;
            Find<Button>("QuickPaste").Visibility = populated;
            Find<Button>("FirstPaste").Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Find<Button>("FirstPaste").IsEnabled = unlocked;
            Find<Button>("QuickPaste").IsEnabled = unlocked;
            Find<Button>("Refresh").Visibility = hasSources ? Visibility.Visible : Visibility.Collapsed;
            Find<Button>("Manage").Visibility = hasSources ? Visibility.Visible : Visibility.Collapsed;
            Find<Button>("Edit").Visibility = hasProfile ? Visibility.Visible : Visibility.Collapsed;
            Find<Button>("Remove").Visibility = hasProfile ? Visibility.Visible : Visibility.Collapsed;
            Find<Button>("Import").IsEnabled = unlocked;
            Find<Button>("Paste").IsEnabled = unlocked;
            Find<Button>("Refresh").IsEnabled = unlocked && hasSources;
            Find<Button>("Manage").IsEnabled = unlocked && hasSources;
            Find<Button>("DeleteSource").IsEnabled = unlocked && Find<ListBox>("Sources").SelectedIndex >= 0;
            Find<Button>("Remove").IsEnabled = unlocked && hasProfile;
            Find<Button>("Edit").IsEnabled = unlocked && servers.SelectedItems.Count==1 && ((ServerRow)servers.SelectedItem).Manual;
            Find<Button>("LinkTab").IsEnabled = unlocked;
            Find<Button>("ManualTab").IsEnabled = unlocked;
            Find<Button>("SaveManual").IsEnabled = unlocked;
            foreach (string key in new[] { "AllRows", "DirectRows", "SubscriptionRows" }) Find<Button>(key).IsEnabled = !busy;
            Find<Button>("Dismiss").IsEnabled = !(busy && importShown);
            autoClock.IsEnabled = unlocked;
            Find<Button>("Probe").IsEnabled = !busy && connected;
            Find<Button>("PingServers").IsEnabled = pingTest != null || (!busy && servers.Items.Count > 0 && speedTest == null);
            Find<Button>("SpeedTest").IsEnabled = speedTest != null || (connected && !busy && pingTest == null);
            Find<Button>("Time").IsEnabled = !busy;
            Find<Button>("Dns").IsEnabled = !busy && hasProfile;
            Find<Button>("Firewall").IsEnabled = !busy && hasProfile;
            Find<Button>("ShowDiagnostics").IsEnabled = !connecting;
            Find<Button>("ShowSettings").IsEnabled = !busy;
            Find<Grid>("QuickRoutes").IsEnabled = !busy && !connected && routing != null;
            MarkRoutes(true, routing == null ? (RouteMode?)null : ModeOf(routing));
            Find<ProgressBar>("Progress").Visibility = busy ? Visibility.Visible : Visibility.Hidden;
            var selectedRow = CurrentRow;
            Find<Image>("CurrentFlag").Source = selectedRow == null ? null : selectedRow.Flag;
            Find<TextBlock>("Current").Text = hasProfile ? selectedRow.Name : "انتخاب نشده";
            Find<TextBlock>("Current").ToolTip = hasProfile ? selectedRow.ToString() : null;
            if (unlocked && Find<TextBlock>("Status").Text == "قطع")
                health.Text = proxyNeedsRecovery ? "بازیابی پراکسی نیاز به بررسی دارد." :
                    hasProfile ? "مسیر اتصال با پراکسی ویندوز برقرار می‌شود." : "برای شروع، لینک سرور یا اشتراک را کپی کنید.";
            if (connected && !duration.IsRunning) duration.Restart();
            if (!connected && duration.IsRunning) duration.Reset();
            ShowDuration();
            ShowUpdateNotice();
            UpdateLibrary();
            DrawWave();
        }

        private void DrawWave()
        {
            double width = wave.ActualWidth, height = wave.ActualHeight;
            if (width < 1 || height < 1) return;
            string palette = connected ? "teal" : "indigo";
            string key = width + "/" + height + "/" + palette;
            if (Equals(wave.Tag, key)) return;
            wave.Tag = key;
            wave.Children.Clear();
            var stroke = connected ? BrushFrom("#42DEC1") : BrushFrom("#66E8FF");
            var glow = Find<GradientStop>("Glow");
            glow.Color = connected ? Color.FromArgb(168, 9, 151, 129) : Color.FromArgb(170, 80, 69, 229);
            Find<Ellipse>("Pulse").Stroke = stroke;
            for (int i = 0; i < 22; i++)
            {
                double t = i / 21.0;
                var curve = new StreamGeometry();
                using (var path = curve.Open())
                {
                    path.BeginFigure(new Point(0, height * (0.47 + 0.23 * t)), false, false);
                    path.BezierTo(new Point(width * 0.24, height * (0.35 - 0.14 * t)),
                        new Point(width * 0.25, height * (0.73 - 0.26 * t)), new Point(width * 0.5, height * 0.53), true, true);
                    path.BezierTo(new Point(width * 0.71, height * (0.28 + 0.30 * t)),
                        new Point(width * 0.81, height * (0.68 + 0.17 * t)), new Point(width, height * (0.34 + 0.18 * t)), true, true);
                }
                curve.Freeze();
                wave.Children.Add(new System.Windows.Shapes.Path { Data = curve, Stroke = stroke, StrokeThickness = 0.9,
                    Opacity = 0.11 + 0.34 * Math.Sin(t * Math.PI) });
            }
        }
    }
}
