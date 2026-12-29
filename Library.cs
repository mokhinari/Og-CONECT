using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace OgConect
{
    internal sealed partial class ServerRow
    {
        internal string Key {
            get {
                using(var hash=SHA256.Create())
                    return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(Profile.SourceLink)));
            }
        }
        internal bool Favorite;
        public string Star { get { return Favorite ? "★" : ""; } }
        internal int? Milliseconds {
            get {
                int n;
                if(Latency=="<1 ms") return 0;
                return Latency!=null && int.TryParse(Latency.Split(' ')[0],out n) ? (int?)n : null;
            }
        }
    }

    internal sealed partial class MainWindow
    {
        private int sortOrder;
        private readonly HashSet<string> favorites=new HashSet<string>();
        private void LoadFavorites()
        {
            try {
                string[] saved=null;
                using(var key=Registry.CurrentUser.OpenSubKey(@"Software\OGSConnect"))if(key!=null)saved=key.GetValue("Favorites") as string[];
                if(saved!=null) favorites.UnionWith(saved);
            } catch { Notify("علاقه‌مندی‌ها خوانده نشد."); }
        }
        private void WireLibrary()
        {
            Find<Button>("ToggleAll").Click += (s,e)=>ToggleRows();
            Find<Button>("SortPing").Click += (s,e)=>{sortOrder=(sortOrder+1)%3; Resort();};
            Find<Button>("PingSelected").Click += async (s,e)=>await PingServersAsync(true);
            Find<Button>("Fastest").Click += async (s,e)=>await PingServersAsync(false,true);
            Find<Button>("More").Click += (s,e)=>ShowTools(Find<Button>("More"));
            Find<Button>("ScanQR").Click += (s,e)=>ScanCode();
            servers.PreviewMouseRightButtonDown += (s,e)=>{
                var source=e.OriginalSource as DependencyObject;
                var item=source==null?null:ItemsControl.ContainerFromElement(servers,source) as ListBoxItem;
                if(item==null || busy)return;
                if(!item.IsSelected) servers.SelectedItem=item.Content;
                e.Handled=true;
                ShowTools(item);
            };
            Find<Button>("QuickTunnel").Click += (s,e)=>{
                if(busy || connected)return;
                tunnelMode=!tunnelMode;
                UpdateControls();
                Notify(tunnelMode?"هنگام اتصال، ویندوز برای ایجاد تونل اجازهٔ مدیر می‌خواهد.":"حالت پراکسی ویندوز انتخاب شد.");
            };
        }
        private void ToggleRows()
        {
            if(busy)return;
            if(servers.SelectedItems.Count==servers.Items.Count)servers.UnselectAll();
            else servers.SelectAll();
        }
        private void Resort()
        {
            var picked=servers.SelectedItems.Cast<ServerRow>().ToArray();
            Filter(Selected);
            servers.UnselectAll();
            foreach(var row in picked)if(servers.Items.Contains(row))servers.SelectedItems.Add(row);
            if(servers.Items.Count>0)servers.ScrollIntoView(servers.Items[0]);
            UpdateControls();
        }
        private void UpdateLibrary()
        {
            int count=servers.SelectedItems.Count;
            bool ready=!busy && pingTest==null && speedTest==null;
            var toggle=Find<Button>("ToggleAll");
            toggle.Content=count>0 && count==servers.Items.Count?"لغو انتخاب":"انتخاب همه";
            toggle.IsEnabled=!busy && servers.Items.Count>0;
            Find<Button>("PingSelected").IsEnabled=ready && count>0;
            Find<Button>("SortPing").Content=sortOrder==0?"ترتیب پینگ":sortOrder==1?"پینگ ↑":"پینگ ↓";
            Find<Button>("SortPing").IsEnabled=ready && (sortOrder!=0 || servers.Items.Cast<ServerRow>().Any(r=>r.Milliseconds.HasValue));
            Find<Button>("Fastest").Visibility=rows.Count>0?Visibility.Visible:Visibility.Collapsed;
            Find<Button>("Fastest").IsEnabled=ready && !connected && servers.Items.Count>0;
            Find<Button>("More").Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
            Find<Button>("More").IsEnabled=!busy;
            Find<Button>("ScanQR").IsEnabled=!busy && !connected;
            Find<Button>("Remove").Content=count>1?"حذف ("+Persian(count)+")":"حذف";
            Find<Button>("Edit").Visibility=count==1 && !connected?Visibility.Visible:Visibility.Collapsed;
            Find<Button>("Remove").Visibility=count>0 && !connected?Visibility.Visible:Visibility.Collapsed;
            Find<Button>("StarRows").IsEnabled=!busy;
            var tun=Find<Button>("QuickTunnel");
            tun.IsEnabled=!busy && !connected;
            tun.Content=tunnelMode?"✓  تونل سراسری":"تونل سراسری";
            tun.Background=tunnelMode?normal:BrushFrom("#1B2C45");
            if(!proxyNeedsRecovery && !connected && !busy && Find<TextBlock>("Status").Text=="قطع" && Selected!=null)
                health.Text=(tunnelMode?"تونل سراسری":"پراکسی ویندوز")+(ProxyEngine.NetworkClock(Selected)?"  •  ساعت داخلی VMess":"");
            if(!connected && !busy && Selected==null && rows.Count>0 && Find<TextBlock>("Status").Text=="قطع")
                health.Text="یک سرور از فهرست انتخاب کنید.";
        }
        private void ShowTools(FrameworkElement anchor)
        {
            var targets=servers.SelectedItems.Cast<ServerRow>().ToArray();
            if(targets.Length==0 || busy)return;
            var menu=new ContextMenu { PlacementTarget=anchor, FlowDirection=FlowDirection.RightToLeft,
                FontFamily=FontFamily, FontSize=15, Background=BrushFrom("#12223C"), Foreground=Brushes.White,
                BorderBrush=BrushFrom("#365181"), Padding=new Thickness(5) };
            Action<string,Action> add=(label,act)=>{
                var mi=new MenuItem {Header=label,Padding=new Thickness(10,7,10,7)};
                mi.Click+=(s,e)=>act();
                menu.Items.Add(mi);
            };
            bool pin=targets.Any(r=>!r.Favorite);
            add(pin?"★  افزودن به منتخب‌ها":"حذف از منتخب‌ها",()=>{
                foreach(var row in targets){if(pin)favorites.Add(row.Key);else favorites.Remove(row.Key);}
                try{using(var key=Registry.CurrentUser.CreateSubKey(@"Software\OGSConnect"))key.SetValue("Favorites",favorites.ToArray(),RegistryValueKind.MultiString);}
                catch { Notify("تغییرات فقط تا زمان بستن برنامه حفظ می‌شود."); }
                foreach(var row in rows)row.Favorite=favorites.Contains(row.Key);
                Resort();
                servers.Items.Refresh();
            });
            add("کپی لینک انتخاب‌شده",()=>{
                try {Clipboard.SetText(string.Join(Environment.NewLine,targets.Select(r=>r.Profile.SourceLink))); Notify("لینک کپی شد. آن را فقط با افراد مطمئن به اشتراک بگذارید.");}
                catch{Notify("کپی لینک ممکن نشد.");}
            });
            if(targets.Length==1)add("نمایش کد QR",()=>ShowCode(targets[0].Profile.SourceLink));
            menu.IsOpen=true;
        }
        private void ShowCode(string link)
        {
            try {
                var writer=new ZXing.BarcodeWriter {Format=ZXing.BarcodeFormat.QR_CODE,
                    Options=new ZXing.QrCode.QrCodeEncodingOptions { Width=620, Height=620, Margin=4, CharacterSet="UTF-8" }};
                using(var bitmap=writer.Write(link))
                using(var ms=new MemoryStream()){
                    bitmap.Save(ms,System.Drawing.Imaging.ImageFormat.Png);
                    ms.Position=0;
                    Find<Image>("QRBitmap").Source=BitmapFrame.Create(ms,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
                }
                ShowPanel("QRPanel","کد اتصال");
            } catch { Notify("لینک برای نمایش کد QR مناسب نیست. از کپی لینک استفاده کنید."); }
        }
        private void ScanCode()
        {
            var dialog=new OpenFileDialog {Filter="PNG / JPEG / BMP|*.png;*.jpg;*.jpeg;*.bmp",Title="انتخاب تصویر کد QR"};
            if(dialog.ShowDialog(this)!=true)return;
            try {
                if(new FileInfo(dialog.FileName).Length>16000000)throw new InvalidDataException();
                using(var image=new System.Drawing.Bitmap(dialog.FileName)){
                    if((long)image.Width*image.Height>18000000)throw new InvalidDataException();
                    var reader=new ZXing.BarcodeReader {AutoRotate=true};
                    reader.Options.PossibleFormats=new[]{ZXing.BarcodeFormat.QR_CODE};
                    var code=reader.Decode(image);
                    if(code==null || string.IsNullOrWhiteSpace(code.Text) || code.Text.Length>links.MaxLength)throw new InvalidDataException();
                    ShowPanel("ImportPanel","بررسی لینک کد QR");
                    links.Text=code.Text.Trim();
                    ImportMessage("لینک را بررسی کنید و سپس آن را اضافه کنید.");
                }
            } catch { Notify("کد QR خوانده نشد. تصویر واضح‌تر یا کوچک‌تری انتخاب کنید."); }
        }
    }
}
