import os,sys,subprocess,hashlib,zipfile,re
from pathlib import Path
os.chdir(Path(__file__).resolve().parent)
core=Path(sys.argv[1]) if len(sys.argv)>1 else Path('../core')
fw=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319'
libs='mscorlib System System.Core System.Drawing System.IO.Compression System.Management System.Net.Http System.Security System.ServiceProcess System.Web System.Web.Extensions System.Windows.Forms System.Xml System.Xaml WindowsBase PresentationCore PresentationFramework'.split()
refs=[]
for lib in libs:
 f=fw/(lib+'.dll')
 if not f.exists():f=fw/'WPF'/f.name
 refs.append('/r:'+str(f))
tun=Path(sys.argv[2]) if len(sys.argv)>2 else Path('../sing.zip')
assert hashlib.sha256(tun.read_bytes()).hexdigest()=='9ac21f14aa2b5e7c9f93109959403fcdbce16932af774e134c34f0ee0da89a47'
import ipaddress
def varint(data,i):
 n=shift=0
 while True:
  x=data[i];i+=1;n|=(x&127)<<shift
  if x<128:return n,i
  shift+=7
def fields(data):
 i=0
 while i<len(data):
  key,i=varint(data,i);val,i=varint(data,i)
  if key%8==2: val,i=data[i:i+val],i+val
  elif key%8!=0:raise ValueError(key)
  yield key>>3,val
iran=[]
for k,d in fields((core/'geoip.dat').read_bytes()):
 if k!=1 or next(fields(d))[1]!=b'IR':continue
 for key,cidr in fields(d):
  if key==2:
   obj=dict(fields(cidr))
   iran.append(str(ipaddress.ip_address(obj[1]))+'/'+str(obj.get(2,0)))
 break
assert len(iran)>100
Path('iran.txt').write_text(chr(10).join(iran),'ascii')
sources=sorted(Path().glob('*.cs'))
repo=os.environ.get("OG_RELEASE_REPO","").strip()
if repo:
 if not re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9][A-Za-z0-9._-]{0,99}',repo):raise ValueError('Invalid owner/repository')
 policy=Path('UpdatePolicy.cs')
 policy.write_text(re.sub('const string Project = "[^"]*";','const string Project = "'+repo+'";',policy.read_text('utf8')),encoding='utf8')
if hashlib.sha256(Path("assets/zxing.dll").read_bytes()).hexdigest()!='52f00a43f9574a411009899a6236f3efb5b597fbae0f3163dfec9cbb0c1f4d38':raise ValueError('QR library mismatch')
assert hashlib.sha256((core/'xray.exe').read_bytes()).hexdigest().upper()=='AE822A90C80378365C4656B6606B3F226D36AA7CD4C1255C37FB8F031FCAB3EB'
with zipfile.ZipFile('Og-CONECT-source.zip','w',8) as z:
 for p in sources+[f for f in Path('assets').glob('*') if f.name in ('OGS.ico','OGS.png','flags80.zip','Vazirmatn-Regular.ttf','Vazirmatn-Bold.ttf','Vazirmatn-OFL.txt','zxing.dll','ZXing-LICENSE.txt','sing-box-LICENSE.txt')]+list(map(Path,['Dashboard.xaml','NOTICE.txt','Xray-SOURCE.txt','app.manifest','build.py','LICENSE'])):z.write(p)
with zipfile.ZipFile('bundle.zip','w',8) as z:
 def add(f,name):
  data=Path(f).read_bytes()
  z.writestr(hashlib.sha256(data).hexdigest().upper()+'/'+name,data)
 for f in ['xray.exe','geoip.dat','LICENSE']:add(core/f,'core/'+('LICENSE-Xray.txt' if f=='LICENSE' else f))
 for f in ['Og-CONECT-source.zip','NOTICE.txt','LICENSE','Xray-SOURCE.txt','assets/Vazirmatn-Regular.ttf','assets/Vazirmatn-Bold.ttf','assets/Vazirmatn-OFL.txt','assets/ZXing-LICENSE.txt','assets/sing-box-LICENSE.txt']:add(f,f)
args=[str(fw/'csc.exe'),'/nologo','/noconfig','/nostdlib','/codepage:65001','/platform:x64','/optimize+','/resource:iran.txt,iran.txt','/resource:Dashboard.xaml,Dashboard.xaml','/resource:assets/flags80.zip,flags80.zip','/resource:bundle.zip,bundle.zip','/resource:assets/OGS.png,OGS.png','/resource:assets/OGS.ico,OGS.ico','/win32icon:assets/OGS.ico','/resource:'+str(tun)+',tun.zip','/resource:assets/zxing.dll,zxing.dll','/r:assets/zxing.dll','/win32manifest:app.manifest']+refs
subprocess.check_call(args+['/target:winexe','/out:Og-CONECT.exe']+list(map(str,sources)))

