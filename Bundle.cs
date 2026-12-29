using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
namespace OgConect {
 internal static class Bundle {
  internal static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OGSConnect","1.3.0")+Path.DirectorySeparatorChar;
  internal static void Prepare() {
   var clock=ProxyEngine.ClockCore;
   Directory.CreateDirectory(Path.GetDirectoryName(clock));
   bool valid=false;
   using(var hash=SHA256.Create()){
    if(File.Exists(clock))using(var f=File.OpenRead(clock))valid=BitConverter.ToString(hash.ComputeHash(f)).Replace("-","")==TunAdapter.Pin;
   }
   if(!valid)using(var payload=new ZipArchive(Assembly.GetExecutingAssembly().GetManifestResourceStream("tun.zip"),ZipArchiveMode.Read))
   using(var input=payload.GetEntry("sing-box-1.14.12-windows-amd64/sing-box.exe").Open())
   using(var file=File.Create(clock))input.CopyTo(file);
   using(var zip=new ZipArchive(Assembly.GetExecutingAssembly().GetManifestResourceStream("bundle.zip"),ZipArchiveMode.Read))
   using(var hash=SHA256.Create()){
    foreach(var entry in zip.Entries){
     var path=Path.GetFullPath(Path.Combine(Root,entry.FullName.Substring(65)));
     if(!path.StartsWith(Root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
     Directory.CreateDirectory(Path.GetDirectoryName(path));
     if(File.Exists(path))using(var input=File.OpenRead(path)){
      if(BitConverter.ToString(hash.ComputeHash(input)).Replace("-","")==entry.FullName.Substring(0,64))continue;
     }
     using(var input=entry.Open())
     using(var output=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None))input.CopyTo(output);
    }
   }
  }
 }
}
