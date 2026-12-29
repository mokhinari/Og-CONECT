using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace OgConect
{
    internal sealed class Quota
    {
        public long? Upload {get;set;}
        public long? Download {get;set;}
        public long? Total {get;set;}
        public long? Expire {get;set;}
        public long Checked {get;set;}
        internal static Quota Parse(string header) {
            var info=new Quota{Checked=DateTime.UtcNow.Ticks};
            if(string.IsNullOrEmpty(header) || header.Length>4096)return info;
            foreach(var pair in Regex.Split(header,@"[;,]")){
                var parts=pair.Split('=');
                long n;
                if(parts.Length!=2 || !long.TryParse(parts[1].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out n) || n<0)continue;
                switch(parts[0].Trim().ToLowerInvariant()){
                    case "upload":info.Upload=n;break;
                    case "download":info.Download=n;break;
                    case "total":info.Total=n;break;
                    case "expire":
                        if(n>253402300799L)n/=1000;
                        if(n<253402214400L)info.Expire=n;
                        break;
                }
            }
            return info;
        }
        internal static Quota From(HttpResponseMessage response) {
            IEnumerable<string> values;
            return Parse(response.Headers.TryGetValues("Subscription-Userinfo",out values)?string.Join(";",values):"");
        }
        internal decimal? Used {get{return Upload.HasValue && Download.HasValue ? (decimal?)((decimal)Upload.Value+Download.Value):null;}}
        internal string Description() {
            var details=new List<string>();
            if(Used.HasValue)details.Add("مصرف "+Size(Used.Value));
            else {
                if(Download.HasValue)details.Add("دریافت "+Size(Download.Value));
                if(Upload.HasValue)details.Add("ارسال "+Size(Upload.Value));
            }
            if(Total==0)details.Add("حجم نامحدود");
            else if(Total.HasValue){
                details.Add("کل "+Size(Total.Value));
                if(Used.HasValue)details.Add("مانده "+Size(Math.Max(0,Total.Value-Used.Value)));
            }
            if(details.Count==0)details.Add("سرور اطلاعات حجم نفرستاد");
            if(Expire==0)details.Add("بدون انقضا");
            else if(Expire.HasValue){
                var expiry=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(Expire.Value).ToLocalTime();
                double left=(expiry-DateTime.Now).TotalDays;
                details.Add(left<=0?"منقضی شده":"تا "+Digits(expiry.ToString("yyyy/MM/dd",CultureInfo.InvariantCulture))+" ("+Digits(Math.Ceiling(left).ToString(CultureInfo.InvariantCulture))+" روز)");
            }
            return string.Join("   •   ",details);
        }
        internal static string Digits(string s){
            return new string(s.Select(c=>c>='0' && c<='9'?(char)('۰'+c-'0'):c).ToArray());
        }
        private static string Size(decimal n) {
            var units=new[]{"بایت","کیلوبایت","مگابایت","گیگابایت","ترابایت"};
            int i=0;
            while(n>=1024 && i<units.Length-1){n/=1024;i++;}
            return Digits(n.ToString("0.##",CultureInfo.InvariantCulture))+" "+units[i];
        }
    }
    internal sealed partial class MainWindow
    {
        private Dictionary<string,Quota> quotas=new Dictionary<string,Quota>();
        private static readonly byte[] quotaContext=Encoding.UTF8.GetBytes("Og CONECT quota v1");
        private static string SourceId(string url) {
            using(var hash=SHA256.Create())return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(url)));
        }
        private void LoadQuotas() {
            try{
                using(var key=Registry.CurrentUser.OpenSubKey(@"Software\OGSConnect")){
                    var bytes=key==null?null:key.GetValue("Usage") as byte[];
                    if(bytes==null || bytes.Length>131072)return;
                    var clear=ProtectedData.Unprotect(bytes,quotaContext,DataProtectionScope.CurrentUser);
                    var saved=new JavaScriptSerializer().Deserialize<Dictionary<string,Quota>>(Encoding.UTF8.GetString(clear));
                    if(saved!=null)quotas=saved;
                }
            }catch{}
        }
        private void SaveQuotas(){
            try{
                var ids=new HashSet<string>(groups.Keys.Where(s=>s.Length>0).Select(SourceId));
                quotas=quotas.Where(p=>ids.Contains(p.Key)).ToDictionary(p=>p.Key,p=>p.Value);
                var data=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(quotas));
                using(var key=Registry.CurrentUser.CreateSubKey(@"Software\OGSConnect"))
                    key.SetValue("Usage",ProtectedData.Protect(data,quotaContext,DataProtectionScope.CurrentUser),RegistryValueKind.Binary);
            }catch{}
        }
        private string QuotaText(string source,bool includeTime){
            Quota q;
            if(!quotas.TryGetValue(SourceId(source),out q) || q==null)return "برای دریافت حجم و تاریخ انقضا، اشتراک را به‌روزرسانی کنید.";
            return q.Description()+(includeTime?"   •   آخرین بررسی "+Quota.Digits(new DateTime(q.Checked,DateTimeKind.Utc).ToLocalTime().ToString("MM/dd HH:mm",CultureInfo.InvariantCulture)):"");
        }
        private void ShowQuota(){
            var urls=groups.Keys.Where(x=>x.Length>0).ToList();
            Find<Border>("QuotaBar").Visibility=urls.Count>0?Visibility.Visible:Visibility.Collapsed;
            if(urls.Count==0)return;
            var row=servers.SelectedItem as ServerRow ?? CurrentRow;
            var chosen=urls.Count==1?urls[0]:row==null || row.Manual?null:urls.FirstOrDefault(x=>groups[x].Contains(row.Profile));
            var line=Find<TextBlock>("UsageLine");
            line.Text=chosen==null?"برای دیدن مصرف هر اشتراک، مدیریت اشتراک‌ها را باز کنید.":QuotaText(chosen,false);
            line.ToolTip=chosen==null?line.Text:QuotaText(chosen,true);
            Quota q;
            var bar=Find<ProgressBar>("UsageBar");
            bar.Visibility=Visibility.Collapsed;
            if(chosen!=null && quotas.TryGetValue(SourceId(chosen),out q) && q.Total>0 && q.Used.HasValue){
                bar.Value=(double)Math.Min(100m,100m*q.Used.Value/q.Total.Value);
                bar.Visibility=Visibility.Visible;
                bar.Foreground=BrushFrom(bar.Value>=90?"#FFAD82":"#50D6C2");
                bar.ToolTip=line.ToolTip;
            }
        }
    }
}
