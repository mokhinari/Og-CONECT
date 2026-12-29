# Building Og CONECT for Windows x64

Use Python 3 and the .NET Framework 4.8 compiler on Windows 10 or 11. Work in the source directory. Do not build in a directory with unrelated C# files. The project includes the interface, fonts, icon, flags and ZXing.Net. The source archive attached to the release contains the expanded assets folder.

Get the Xray-windows-64.zip archive for [Xray v26.12.22](https://github.com/XTLS/Xray-core/releases/tag/v26.12.22) and the sing-box-1.14.12-windows-amd64.zip archive for [sing-box v1.14.12](https://github.com/SagerNet/sing-box/releases/tag/v1.14.12). Verify the hashes before running the build.

~~~powershell
$ErrorActionPreference = "Stop"
Invoke-WebRequest https://github.com/XTLS/Xray-core/releases/download/v26.12.22/Xray-windows-64.zip -OutFile xray.zip
Invoke-WebRequest https://github.com/SagerNet/sing-box/releases/download/v1.14.12/sing-box-1.14.12-windows-amd64.zip -OutFile sing.zip
if ((Get-FileHash xray.zip).Hash -ne "911102b2e68f91e38c44a54081657c25c586a1f4119a809b68e24c2e382a369d") { throw "Xray archive mismatch" }
if ((Get-FileHash sing.zip).Hash -ne "9ac21f14aa2b5e7c9f93109959403fcdbce16932af774e134c34f0ee0da89a47") { throw "sing-box archive mismatch" }
Expand-Archive xray.zip core
if (!(Test-Path assets)) { Expand-Archive assets.zip assets }
python build.py core sing.zip
~~~

Publish tagged stable releases as vMAJOR.MINOR.PATCH. Keep Version.cs and Bundle.cs in sync. Attach Og-CONECT.exe, Og-CONECT-source.zip and Og-CONECT.sha256. The minimum-version.txt file on main controls the oldest supported build. Raise it only after making the corresponding stable version available. Set OG_RELEASE_REPO to the owner/repository of your own fork before building to replace the upstream release feed in UpdatePolicy.cs.
