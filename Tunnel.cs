using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace OgConect
{
    // The UI retains the server profile. The elevated adapter only receives an
    // authenticated loopback endpoint and the server hostname for DNS bootstrap.
    internal static class TunAdapter
    {
        internal const string Pin="A6537F3611A5B3859569D4669CC25668D6989D90B2345782E8B94754A7FD168C";
        [DllImport("kernel32.dll")] internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint pid);
        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);

        internal static string Config(int port,string password,string hostname)
        {
            IPAddress ip;
            bool numeric=IPAddress.TryParse(hostname,out ip);
            if(port<1 || port>65535 || password.Length!=44 || (!numeric && Uri.CheckHostName(hostname)!=UriHostNameType.Dns))
                throw new InvalidDataException();
            var settings=new {
                log=new {level="warn"},
                dns=new {
                    servers=new object[]{
                        new {type="https",tag="secure",server="1.1.1.1",detour="through"},
                        new {type="udp",tag="bootstrap",server="1.1.1.1"}
                    },
                    rules=numeric?new object[0]:new object[]{new {domain=new[]{hostname},action="route",server="bootstrap"}},
                    final="secure"
                },
                inbounds=new[]{new {type="tun",tag="ogs-in",interface_name="OGS-Tunnel",
                    address=new[]{"172.29.253.1/30","fd32:ad15:4701::1/126"}, mtu=1400,auto_route=true,strict_route=true,
                    stack="mixed",dns_mode="hijack"}},
                outbounds=new object[]{
                    new {type="socks",tag="through",server="127.0.0.1",server_port=port,version="5",username="local",password=password},
                    new {type="direct",tag="local"}
                },
                route=new {
                    default_domain_resolver="bootstrap",auto_detect_interface=true,find_process=true,
                    rules=new object[]{
                        new {process_path=new[]{ProxyEngine.DefaultCorePath,ProxyEngine.ClockCore},action="route",outbound="local"},
                        new {port=new[]{53},action="hijack-dns"}
                    },
                    final="through"
                }
            };
            return new JavaScriptSerializer().Serialize(settings);
        }

        internal static int Run(string token,int parentPid)
        {
            Guid nonce;
            if(!Guid.TryParseExact(token,"N",out nonce) || parentPid<=0)return 1;
            string folder=null,exe=null;
            try {
                using(var parent=Process.GetProcessById(parentPid))
                using(var pipe=new NamedPipeClientStream(".","OGSTun-"+token,PipeDirection.InOut,PipeOptions.None,TokenImpersonationLevel.Anonymous)){
                    pipe.Connect(9000);
                    uint owner;
                    if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out owner) || owner!=parentPid ||
                        !String.Equals(parent.MainModule.FileName,typeof(Program).Assembly.Location,StringComparison.OrdinalIgnoreCase))return 2;
                    var reader=new BinaryReader(pipe);
                    int port=reader.ReadInt32();
                    string pass=Convert.ToBase64String(reader.ReadBytes(32));
                    string host=System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadUInt16()));
                    var config=Config(port,pass,host);
                    if(NetworkInterface.GetAllNetworkInterfaces().Any(n=>n.Name=="OGS-Tunnel"))return 3;
                    folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"OGS-Tun-"+Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(folder);
                    exe=Path.Combine(folder,"sing-box.exe");
                    using(var zip=new ZipArchive(typeof(Program).Assembly.GetManifestResourceStream("tun.zip"),ZipArchiveMode.Read))
                    using(var input=zip.Entries.Single(e=>e.Name=="sing-box.exe").Open())
                    using(var output=new FileStream(exe,FileMode.CreateNew,FileAccess.Write,FileShare.None))input.CopyTo(output);
                    using(var file=File.OpenRead(exe))
                    using(var sha=SHA256.Create())
                    using(var job=NativeCore.CreateKillJob()){
                        if(BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")!=Pin)return 4;
                        var info=new ProcessStartInfo(exe,"run -c stdin"){
                            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=folder,RedirectStandardInput=true,
                            RedirectStandardOutput=true,RedirectStandardError=true};
                        info.EnvironmentVariables.Clear();
                        info.EnvironmentVariables["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                        info.EnvironmentVariables["PATH"]=Environment.SystemDirectory;
                        using(var child=Process.Start(info)){
                            try {
                                NativeCore.Attach(job,child.Handle);
                                child.BeginOutputReadLine();child.BeginErrorReadLine();
                                var bytes=System.Text.Encoding.UTF8.GetBytes(config);
                                child.StandardInput.BaseStream.Write(bytes,0,bytes.Length);
                                child.StandardInput.Close();
                                bool ready=false;
                                for(int attempt=0;attempt<100 && !child.HasExited && !parent.HasExited;attempt++){
                                    Thread.Sleep(120);
                                    if(NetworkInterface.GetAllNetworkInterfaces().Any(n=>n.Name=="OGS-Tunnel" && n.OperationalStatus==OperationalStatus.Up &&
                                        n.GetIPProperties().UnicastAddresses.Any(a=>a.Address.ToString()=="172.29.253.1"))){ready=true;break;}
                                }
                                if(!ready || child.HasExited)return 5;
                                pipe.WriteByte(1);
                                pipe.Flush();
                                var end=Task.Run(()=>pipe.ReadByte());
                                while(!child.HasExited && !parent.HasExited && !end.IsCompleted)Thread.Sleep(180);
                            } finally {
                                if(!child.HasExited){child.Kill();child.WaitForExit(3000);}
                            }
                        }
                    }
                }
                return 0;
            } catch {return 6;}
            finally {
                try {if(exe!=null)File.Delete(exe);if(folder!=null)Directory.Delete(folder,false);} catch{}
            }
        }
    }

    internal sealed partial class MainWindow
    {
        private bool tunnelMode;
        private NamedPipeServerStream tunnelPipe;
        private Process adapter;
        private bool TunnelAlive {get {return adapter!=null && !adapter.HasExited;}}
        private async Task StartTunnel(string hostname)
        {
            string token=Guid.NewGuid().ToString("N");
            tunnelPipe=new NamedPipeServerStream("OGSTun-"+token,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
            var connectPipe=tunnelPipe.WaitForConnectionAsync();
            int pid=Process.GetCurrentProcess().Id;
            var info=new ProcessStartInfo(typeof(Program).Assembly.Location,"--tun "+token+" "+pid){
                Verb="runas",UseShellExecute=true,WorkingDirectory=Environment.SystemDirectory};
            adapter=await Task.Run(()=>Process.Start(info));
            var timeout=Stopwatch.StartNew();
            while(!connectPipe.IsCompleted){
                if(!TunnelAlive || cancelConnection || timeout.ElapsedMilliseconds>12000)throw new IOException();
                await Task.Delay(120);
            }
            await connectPipe;
            uint client;
            if(!TunAdapter.GetNamedPipeClientProcessId(tunnelPipe.SafePipeHandle,out client) || client!=adapter.Id)throw new IOException();
            var writer=new BinaryWriter(tunnelPipe);
            writer.Write(engine.TunPort);
            writer.Write(Convert.FromBase64String(engine.TunSecret));
            var name=System.Text.Encoding.UTF8.GetBytes(hostname);
            writer.Write((ushort)name.Length);writer.Write(name);writer.Flush();
            var reply=new byte[1];
            var read=tunnelPipe.ReadAsync(reply,0,1);
            while(!read.IsCompleted){
                if(!TunnelAlive || cancelConnection || timeout.ElapsedMilliseconds>26000)throw new IOException();
                await Task.Delay(120);
            }
            if(await read!=1 || reply[0]!=1)throw new IOException();
        }
        private void StopTunnel()
        {
            if(tunnelPipe!=null){tunnelPipe.Dispose();tunnelPipe=null;}
            if(adapter!=null){adapter.Dispose();adapter=null;}
        }
    }
}
