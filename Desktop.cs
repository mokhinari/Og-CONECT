using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using Forms=System.Windows.Forms;
namespace OgConect
{
    internal sealed partial class MainWindow
    {
        private Forms.NotifyIcon tray;
        private Forms.ToolStripMenuItem trayAction;
        private readonly double[] inboundHistory=new double[36], outboundHistory=new double[36];
        private long previousUp,previousDown,previousSample;
        private NetworkInterface adapterStats;
        private void SetupDesktop()
        {
            try {
                using(var key=Registry.CurrentUser.OpenSubKey(@"Software\OGSConnect")){
                    var remembered=key==null?null:key.GetValue("LastServer") as string;
                    var row=remembered==null?null:rows.FirstOrDefault(r=>r.Key==remembered);
                    if(row!=null){servers.SelectedItem=row;servers.ScrollIntoView(row);}
                }
            } catch {}
            try {
                var menu=new Forms.ContextMenuStrip {RightToLeft=Forms.RightToLeft.Yes};
                menu.Items.Add("باز کردن برنامه",null,(s,e)=>RestoreWindow());
                trayAction=new Forms.ToolStripMenuItem("اتصال");
                trayAction.Click+=async(s,e)=>{
                    if(overlay.IsVisible || busy || (!connected && Selected==null)){RestoreWindow();return;}
                    await ToggleConnection();
                    if(!connected && Find<TextBlock>("Status").Text!="قطع")RestoreWindow();
                };
                menu.Items.Add(trayAction);
                menu.Items.Add("خروج",null,(s,e)=>Close());
                tray=new Forms.NotifyIcon { Icon=System.Drawing.Icon.ExtractAssociatedIcon(typeof(Program).Assembly.Location),
                    Text="Og CONECT",ContextMenuStrip=menu, Visible=true };
                tray.DoubleClick+=(s,e)=>RestoreWindow();
                Closed+=(s,e)=>{tray.Visible=false; tray.Icon.Dispose();tray.Dispose();menu.Dispose();};
                RefreshTray();
            } catch {}
        }
        private void RestoreWindow(){if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();}
        private void RefreshTray(){
            if(tray==null)return;
            trayAction.Text=connected?"قطع اتصال":"اتصال";
            trayAction.Enabled=!busy;
            tray.Text=connected?"Og CONECT • متصل":"Og CONECT • قطع";
        }
        private void MarkConnected()
        {
            try {
                using(var key=Registry.CurrentUser.CreateSubKey(@"Software\OGSConnect"))key.SetValue("LastServer",connectedRow.Key);
            }catch{}
            ResetMeter();
            try {
                if(tunnelMode)adapterStats=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.Name=="OGS-Tunnel");
                ReadMeter(out previousDown,out previousUp);
            } catch {}
            previousSample=Stopwatch.GetTimestamp();
        }
        private void ResetMeter()
        {
            adapterStats=null;
            Array.Clear(inboundHistory,0,inboundHistory.Length);
            Array.Clear(outboundHistory,0,outboundHistory.Length);
            Find<TextBlock>("RateDown").Text="↓  —";
            Find<TextBlock>("RateUp").Text="↑  —";
            wave.Children.Clear();
            previousSample=0;
        }
        private void ReadMeter(out long down,out long up)
        {
            if(!tunnelMode){engine.Totals(out down,out up);return;}
            if(adapterStats==null)throw new InvalidOperationException();
            var stats=adapterStats.GetIPStatistics();
            down=stats.BytesSent;
            up=stats.BytesReceived;
        }
        private static string Rate(double n){
            return n>=1048576?(n/1048576).ToString("0.0",CultureInfo.InvariantCulture)+" MB/s":
                (n/1024).ToString("0",CultureInfo.InvariantCulture)+" KB/s";
        }
        private void TickMeter(){
            if(!connected || previousSample==0 || WindowState==WindowState.Minimized)return;
            long down,up;
            try {ReadMeter(out down,out up);} catch {return;}
            long now=Stopwatch.GetTimestamp();
            double seconds=Math.Max(.2,(now-previousSample)/(double)Stopwatch.Frequency);
            double rx=Math.Max(0,down-previousDown)/seconds,tx=Math.Max(0,up-previousUp)/seconds;
            previousDown=down;previousUp=up;previousSample=now;
            Find<TextBlock>("RateDown").Text="↓ "+Rate(rx);
            Find<TextBlock>("RateUp").Text="↑ "+Rate(tx);
            int last=inboundHistory.Length-1;
            Array.Copy(inboundHistory,1,inboundHistory,0,last);
            Array.Copy(outboundHistory,1,outboundHistory,0,last);
            inboundHistory[last]=rx; outboundHistory[last]=tx;
            wave.Children.Clear();
            double peak=Math.Max(1024,Math.Max(inboundHistory.Max(),outboundHistory.Max()));
            foreach(var data in new[]{inboundHistory,outboundHistory}){
                var graph=new Polyline {Stroke=BrushFrom(data==inboundHistory?"#68F2E2":"#A8A7FF"),StrokeThickness=1.6,StrokeLineJoin=PenLineJoin.Round};
                for(int i=0;i<=last;i++)graph.Points.Add(new Point(wave.ActualWidth*i/last,Math.Max(0,wave.ActualHeight-2)*(1-data[i]/peak)+1));
                wave.Children.Add(graph);
            }
        }
    }
}
