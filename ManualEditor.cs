using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace OgConect
{
    internal sealed partial class MainWindow
    {
        private readonly Dictionary<string, Control> inputs = new Dictionary<string, Control>();
        private readonly Dictionary<string, string> draft = new Dictionary<string, string>();
        private Profile editing;
        private string category = "AllRows";
        private bool rebuilding;
        private string previousProtocol;

        private void WireEditor()
        {
            foreach (var key in new[] { "AllRows", "DirectRows", "SubscriptionRows", "StarRows" })
            {
                string filter = key;
                Find<Button>(key).Click += (sender, e) => SetCategory(filter, Selected);
            }
            Find<Button>("Edit").Click += (sender, e) => EditSelected();
            Find<Button>("LinkTab").Click += (sender, e) => SelectEntryTab(false);
            Find<Button>("ManualTab").Click += (sender, e) => SelectEntryTab(true);
            Find<Button>("SaveManual").Click += (sender, e) => SaveManual();
            root.SizeChanged += (sender, e) => SizeEditor();
        }

        private void SizeEditor()
        {
            double available = root.ActualHeight > 0 ? root.ActualHeight : Height;
            Find<ScrollViewer>("ManualScroll").MaxHeight = Math.Max(160, Math.Min(425, available - 290));
        }

        private void SetCategory(string filter, Profile selected)
        {
            category = filter;
            foreach (var name in new[] { "AllRows", "DirectRows", "SubscriptionRows", "StarRows" })
            {
                var button = Find<Button>(name);
                button.Background = name == category ? normal : Brushes.Transparent;
                button.IsEnabled = !busy;
            }
            Filter(selected);
        }

        private void ClearEditor()
        {
            editing = null;
            draft.Clear();
            inputs.Clear();
            Find<UniformGrid>("Fields").Children.Clear();
            Find<TextBlock>("ManualError").Text = "";
            Find<Button>("Import").Content = "افزودن به فهرست";
        }

        private void SelectEntryTab(bool manual)
        {
            if (busy || connected || editing != null) return;
            Find<StackPanel>("ImportPanel").Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
            Find<StackPanel>("ManualPanel").Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
            Find<Button>("LinkTab").Background = manual ? Brushes.Transparent : normal;
            Find<Button>("ManualTab").Background = manual ? normal : Brushes.Transparent;
            if (manual)
            {
                if (inputs.Count == 0) BuildEditor();
                inputs["name"].Focus();
            }
            else links.Focus();
        }

        private void EditSelected()
        {
            var row = servers.SelectedItem as ServerRow;
            if (row == null || !row.Manual || connected || busy) return;
            ClearEditor();
            editing = row.Profile;
            try
            {
                foreach (var pair in ManualProfile.Read(editing)) draft[pair.Key] = pair.Value;
                ShowPanel("ManualPanel", "ویرایش سرور دستی");
                BuildEditor();
                inputs["name"].Focus();
            }
            catch (NotSupportedException)
            {
                ShowPanel("ImportPanel", "ویرایش لینک سرور دستی");
                Find<Button>("Import").Content = "ذخیرهٔ تغییرات";
                links.Clear();
                ImportMessage("برای جایگزینی تنظیمات پیشرفته، لینک کامل سرور را وارد کنید.");
            }
        }

        private void RememberFields()
        {
            foreach (var item in inputs)
            {
                var text = item.Value as TextBox;
                var password = item.Value as PasswordBox;
                draft[item.Key] = text != null ? text.Text :
                    password != null ? password.Password : (string)((ComboBox)item.Value).SelectedItem;
            }
        }

        private string AddField(string key, string label, string fallback = "", string[] options = null, bool secret = false)
        {
            string value;
            if (!draft.TryGetValue(key, out value) || value == null) value = fallback;
            Control field;
            if (options != null)
            {
                if (!options.Contains(value)) value = options[0];
                var combo = new ComboBox { ItemsSource = options, SelectedItem = value };
                if (key == "protocol" || key == "network" || key == "security")
                    combo.SelectionChanged += (sender, e) => Reconfigure(key);
                field = combo;
            }
            else if (secret)
                field = new PasswordBox { Password = value, MaxLength = 8192 };
            else
                field = new TextBox { Text = value, MaxLength = 8192, Padding = new Thickness(10, 4, 10, 4) };
            field.Height = 40;
            field.FlowDirection = key == "name" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            field.VerticalContentAlignment = VerticalAlignment.Center;
            if (key != "name") field.FontFamily = new FontFamily("Segoe UI");
            AutomationProperties.SetName(field, label);
            inputs.Add(key, field);
            var cell = new StackPanel { Margin = new Thickness(5, 3, 5, 10) };
            cell.Children.Add(new TextBlock { Text = label, Foreground = BrushFrom("#CACADF"), FontSize = 13,
                Margin = new Thickness(2, 0, 2, 5) });
            cell.Children.Add(field);
            Find<UniformGrid>("Fields").Children.Add(cell);
            return value;
        }

        private void Reconfigure(string key)
        {
            if (rebuilding || !inputs.ContainsKey(key)) return;
            RememberFields();
            if (key == "protocol")
            {
                if (draft["port"] == DefaultPort(previousProtocol) || string.IsNullOrWhiteSpace(draft["port"]))
                    draft.Remove("port");
                foreach (string name in draft.Keys.Except(new[] { "name", "host", "protocol", "port" }).ToArray()) draft.Remove(name);
            }
            BuildEditor();
            inputs[key].Focus();
        }

        private static string DefaultPort(string protocol)
        {
            return protocol == "socks" ? "1080" : protocol == "wireguard" ? "51820" :
                protocol == "shadowsocks" ? "8388" : "443";
        }

        private void BuildEditor()
        {
            rebuilding = true;
            try
            {
                SizeEditor();
                Find<TextBlock>("ManualError").Text = "";
                Find<UniformGrid>("Fields").Children.Clear();
                inputs.Clear();
                AddField("name", "نام دلخواه سرور");
                string protocol = AddField("protocol", "پروتکل", "vmess", new[] {
                    "vmess", "vless", "trojan", "shadowsocks", "socks", "http", "hysteria", "wireguard", "masque" });
                AddField("host", "نشانی سرور");
                previousProtocol = protocol;
                AddField("port", "درگاه", DefaultPort(protocol));
                bool proxy = protocol == "http" || protocol == "socks" || protocol == "masque";
                bool uuid = protocol == "vmess" || protocol == "vless";
                bool stream = uuid || protocol == "trojan";
                if (proxy) AddField("username", "نام کاربری (اختیاری)");
                string credential = uuid ? "شناسهٔ کاربر (UUID)" : protocol == "wireguard" ? "کلید خصوصی" :
                    proxy ? "رمز عبور (اختیاری)" : "رمز عبور";
                AddField("credential", credential, secret: true);
                if (protocol == "wireguard")
                {
                    AddField("publicKey", "کلید عمومی سرور");
                    AddField("address", "نشانی محلی با پیشوند شبکه");
                    return;
                }
                if (protocol == "shadowsocks")
                {
                    AddField("cipher", "روش رمزگذاری", "aes-256-gcm", new[] { "aes-128-gcm", "aes-256-gcm",
                        "chacha20-ietf-poly1305", "2022-blake3-aes-128-gcm", "2022-blake3-aes-256-gcm", "2022-blake3-chacha20-poly1305" });
                    return;
                }
                if (protocol == "vmess")
                    AddField("cipher", "روش رمزگذاری", "auto", new[] { "auto", "aes-128-gcm", "chacha20-poly1305" });
                if (protocol == "vless") AddField("cipher", "رمزگذاری پروتکل", "none");
                string network = stream ? AddField("network", "نوع انتقال", "raw",
                    new[] { "raw", "ws", "grpc", "httpupgrade", "xhttp" }) : "";
                var choices = protocol == "trojan" ? new[] { "tls", "reality" } :
                    protocol == "vless" ? new[] { "tls", "none", "reality" } :
                    protocol == "hysteria" || protocol == "masque" ? new[] { "tls" } : new[] { "tls", "none" };
                string security = AddField("security", "امنیت انتقال", protocol == "socks" ? "none" : "tls", choices);
                if (security != "none")
                {
                    AddField("sni", security == "reality" ? "نام دامنهٔ مقصد (SNI)" : "نام دامنهٔ مقصد (اختیاری)");
                    if (stream) AddField("fingerprint", "اثر انگشت مرورگر", security == "reality" ? "chrome" : "");
                    if (security == "tls" && protocol != "socks") AddField("alpn", "مذاکرهٔ پروتکل (ALPN)");
                    if (security == "reality")
                    {
                        AddField("publicKey", "کلید عمومی سرور");
                        AddField("shortId", "شناسهٔ کوتاه");
                    }
                    if (protocol == "vless" && network == "raw") AddField("flow", "جریان انتقال (Flow)");
                }
                if (network == "grpc") AddField("serviceName", "نام سرویس");
                if (network == "ws" || network == "httpupgrade" || network == "xhttp" || protocol == "masque")
                {
                    AddField("transportHost", "میزبان انتقال (Host)");
                    AddField("path", "مسیر", "/");
                }
            }
            finally { rebuilding = false; }
        }

        private void SaveManual()
        {
            if (busy || connected) return;
            try
            {
                RememberFields();
                var fields = inputs.Keys.ToDictionary(key => key, key => draft[key]);
                CommitDirect(ManualProfile.Build(fields));
            }
            catch (FormatException error) { Find<TextBlock>("ManualError").Text = error.Message; }
            catch (Exception) { Find<TextBlock>("ManualError").Text = "اطلاعات سرور را بررسی کنید."; }
        }

        private void CommitDirect(Profile profile)
        {
            List<Profile> direct;
            if (!groups.TryGetValue("", out direct)) direct = new List<Profile>();
            if (direct.Any(p => p != editing && p.SourceLink == profile.SourceLink))
                throw new FormatException("این سرور قبلاً اضافه شده است.");
            if (editing == null && direct.Count >= 2000)
                throw new FormatException("ظرفیت ۲۰۰۰ سرور دستی تکمیل شده است.");
            bool wasEditing = editing != null;
            if (wasEditing)
            {
                int index = direct.IndexOf(editing);
                if (index < 0) throw new FormatException("سرور قبلی پیدا نشد. فهرست را دوباره بررسی کنید.");
                direct[index] = profile;
            }
            else direct.Add(profile);
            groups[""] = direct;
            search.Clear();
            DisplayProfiles();
            SetCategory("DirectRows", profile);
            Notify(wasEditing ? "تغییرات سرور دستی اعمال شد." : "سرور به فهرست سرورهای دستی اضافه شد.");
            SaveProfiles();
            HidePanel();
        }
    }
}
