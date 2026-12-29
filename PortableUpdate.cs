using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace OgConect
{
    // The previously downloaded, digest-verified binary runs this after the UI closes.
    // Only replace a prior version of this application in the same user session.
    internal static class PortableUpdate
    {
        internal static int Apply(string processId,string expectedPath)
        {
            string stage=null;
            try
            {
                int pid;
                if (!int.TryParse(processId,out pid) || pid<1) return 1;
                string target=Path.GetFullPath(expectedPath);
                string source=Assembly.GetExecutingAssembly().Location;
                if(Path.GetFileName(source).StartsWith("setup-",StringComparison.OrdinalIgnoreCase)==false ||
                   !string.Equals(Path.GetDirectoryName(source),UpdatePackage.Folder,StringComparison.OrdinalIgnoreCase) ||
                   !string.Equals(Path.GetExtension(target),".exe",StringComparison.OrdinalIgnoreCase) ||
                   target.StartsWith(@"\\") || target.IndexOf(':',2)>=0)return 1;
                try
                {
                    using(var parent=Process.GetProcessById(pid)) {
                        if(parent.SessionId!=Process.GetCurrentProcess().SessionId ||
                            !string.Equals(parent.MainModule.FileName,target,StringComparison.OrdinalIgnoreCase))return 1;
                        if(!parent.WaitForExit(30000))throw new IOException();
                    }
                } catch(ArgumentException) { /* already exited */ }
                var old=FileVersionInfo.GetVersionInfo(target);
                if(old.ProductName!="Og CONECT" || AssemblyName.GetAssemblyName(target).Version>=Assembly.GetExecutingAssembly().GetName().Version)
                    throw new InvalidDataException();
                stage=target+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.Copy(source,stage,false);
                var backup=target+"."+Guid.NewGuid().ToString("N")+".previous";
                for(int i=0;;i++){
                    try{File.Replace(stage,target,backup);break;}
                    catch(IOException){if(i>=24)throw;Thread.Sleep(250);}
                }
                try {
                    Process.Start(new ProcessStartInfo(target){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(target)});
                } catch {
                    File.Replace(backup,target,null);throw;
                }
                try{File.Delete(backup);}catch(IOException){}
                return 0;
            }
            catch {
                MessageBox.Show("نصب انجام نشد. برنامه را از یک پوشهٔ قابل‌نوشتن اجرا کنید یا نسخهٔ جدید را از صفحهٔ انتشار بگیرید.","Og CONECT");
                return 1;
            }
            finally {
                if(stage!=null)try{File.Delete(stage);}catch{}
            }
        }
    }
}
