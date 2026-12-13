# Builds Sound Board into .\dist (run from anywhere):  pwsh -File build.ps1   [-SkipUi]
# Needs only what ships with Windows (the .NET Framework C# compiler) plus Node.js for the UI.
#   -Out <folder>  builds somewhere else instead (for a test copy that leaves .\dist alone)
param([switch]$SkipUi, [string]$Out)

$ErrorActionPreference = 'Stop'
$root   = $PSScriptRoot
$csc    = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$build  = Join-Path $root 'build'
$dist   = if ($Out) { [IO.Path]::GetFullPath($Out) } else { Join-Path $root 'dist' }
$lib    = Join-Path $root 'host\lib'
$wv2Ver = '1.0.4370.26'

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }
function Csc([string[]]$cscArgs) {
    & $csc /nologo /utf8output @cscArgs
    if ($LASTEXITCODE -ne 0) { throw "C# compile failed" }
}

New-Item -ItemType Directory -Force $build, $dist | Out-Null

Step 'WebView2 SDK'
if (-not (Test-Path (Join-Path $lib 'Microsoft.Web.WebView2.Core.dll'))) {
    $tmp = Join-Path $build 'webview2'
    New-Item -ItemType Directory -Force $tmp, $lib | Out-Null
    $pkg = Join-Path $tmp 'webview2.zip'
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$wv2Ver/microsoft.web.webview2.$wv2Ver.nupkg" -OutFile $pkg
    Expand-Archive $pkg -DestinationPath (Join-Path $tmp 'x') -Force
    Copy-Item (Join-Path $tmp 'x\lib\net462\Microsoft.Web.WebView2.Core.dll'), (Join-Path $tmp 'x\lib\net462\Microsoft.Web.WebView2.WinForms.dll') $lib
    Copy-Item (Join-Path $tmp 'x\runtimes\win-x64\native\WebView2Loader.dll') $lib
}
if (-not (Test-Path (Join-Path $lib 'WebView2-LICENSE.txt'))) {
    # the WebView2 files go out with their licence
    $tmp = Join-Path $build 'webview2'
    if (-not (Test-Path (Join-Path $tmp 'x\LICENSE.txt'))) {
        New-Item -ItemType Directory -Force $tmp | Out-Null
        $pkg = Join-Path $tmp 'webview2.zip'
        Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$wv2Ver/microsoft.web.webview2.$wv2Ver.nupkg" -OutFile $pkg
        Expand-Archive $pkg -DestinationPath (Join-Path $tmp 'x') -Force
    }
    Copy-Item (Join-Path $tmp 'x\LICENSE.txt') (Join-Path $lib 'WebView2-LICENSE.txt')
}
Write-Host 'ok'

Step 'Icons'
Csc @('/target:exe', "/out:$build\IconGen.exe", '/reference:System.Drawing.dll', "$root\tools\IconGen.cs")
& "$build\IconGen.exe" "$root\host\assets\SoundBoard.ico" "$root\browser-extension\icons"
if ($LASTEXITCODE -ne 0) { throw 'icon generation failed' }

Step 'Tests (ducking rules, tab rules, tab rows, placement)'
Csc @('/target:exe', '/platform:x64', "/out:$build\tests.exe", '/reference:System.Core.dll', '/reference:System.Web.Extensions.dll', '/reference:System.Drawing.dll',
      "$root\host\tests\Tests.cs", "$root\host\src\Planner.cs", "$root\host\src\TabLogic.cs", "$root\host\src\Support.cs", "$root\host\src\Placement.cs")
& "$build\tests.exe"
if ($LASTEXITCODE -ne 0) { throw 'tests failed' }

if (-not $SkipUi) {
    Step 'UI (React + Tailwind, bundled to one file)'
    Push-Location (Join-Path $root 'ui')
    try {
        if (-not (Test-Path 'node_modules')) { npm install --no-audit --no-fund; if ($LASTEXITCODE -ne 0) { throw 'npm install failed' } }
        npm run build
        if ($LASTEXITCODE -ne 0) { throw 'UI build failed' }
    } finally { Pop-Location }
}

Step 'Assemble'
Copy-Item "$root\host\App.config" "$dist\SoundBoard.exe.config" -Force
foreach ($file in "$lib\Microsoft.Web.WebView2.Core.dll", "$lib\Microsoft.Web.WebView2.WinForms.dll", "$lib\WebView2Loader.dll", "$lib\WebView2-LICENSE.txt", "$root\host\assets\SoundBoard.ico") {
    $to = Join-Path $dist (Split-Path $file -Leaf)
    # a running widget keeps these open; copy only what actually changed
    if ((Test-Path $to) -and (Get-FileHash $to).Hash -eq (Get-FileHash $file).Hash) { continue }
    Copy-Item $file $to -Force
}

$uiOut = Join-Path $dist 'ui'
New-Item -ItemType Directory -Force $uiOut | Out-Null
if (Test-Path "$root\ui\dist\index.html") { Copy-Item "$root\ui\dist\index.html" $uiOut -Force }

Step 'Browser connector (Chrome, Edge, Opera, Brave, Vivaldi, and a copy for Firefox)'
$extSrc = Join-Path $root 'browser-extension'
$appVersion = [regex]::Match((Get-Content "$root\host\src\Support.cs" -Raw), 'Version = "([^"]+)"').Groups[1].Value
$extManifest = Get-Content "$extSrc\manifest.json" -Raw | ConvertFrom-Json -AsHashtable
if ($extManifest.version -ne $appVersion) { throw "connector is $($extManifest.version) but the app is ${appVersion}: keep them in step" }
foreach ($js in Get-ChildItem $extSrc -Filter *.js) {
    & node --check $js.FullName
    if ($LASTEXITCODE -ne 0) { throw "$($js.Name) doesn't parse" }
}
# Updated in place, never deleted: a browser that loaded the connector from this folder keeps it, and the connector
# reloads itself from it when the app asks (see browser-extension/background.js, selfUpdate)
function Sync-Folder([string]$from, [string]$to) {
    New-Item -ItemType Directory -Force $to | Out-Null
    $want = @{}
    foreach ($file in Get-ChildItem $from -Recurse -File) {
        $rel = $file.FullName.Substring($from.Length + 1)
        $want[$rel] = $true
        $dest = Join-Path $to $rel
        if ((Test-Path $dest) -and (Get-FileHash $dest).Hash -eq (Get-FileHash $file.FullName).Hash) { continue }
        New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
        Copy-Item $file.FullName $dest -Force
    }
    foreach ($file in Get-ChildItem $to -Recurse -File) {
        if (-not $want.ContainsKey($file.FullName.Substring($to.Length + 1))) { Remove-Item $file.FullName -Force }
    }
}
$extOut = Join-Path $dist 'browser-extension'
Sync-Folder $extSrc $extOut
# Firefox runs the same files with a background script instead of a service worker, and needs an add-on id
$ffOut = Join-Path $dist 'browser-extension-firefox'
Sync-Folder $extSrc $ffOut
$ff = Get-Content "$extSrc\manifest.json" -Raw | ConvertFrom-Json -AsHashtable
$ff.Remove('minimum_chrome_version')
$ff['background'] = [ordered]@{ scripts = @('background.js') }
# Firefox's default policy for an MV3 add-on's own pages upgrades every ws:// link to wss://, so the connector
# never reached the app (plain ws:// on 127.0.0.1, nothing ever logged). Its own policy keeps the default's
# script rule and leaves that out.
$ff['content_security_policy'] = [ordered]@{ extension_pages = "script-src 'self'" }
$ff['browser_specific_settings'] = [ordered]@{ gecko = [ordered]@{
    id = '{01a26ca0-b033-7e41-b0c3-8ff52f69765b}'
    strict_min_version = '128.0'
    data_collection_permissions = [ordered]@{ required = @('none') }
} }
[IO.File]::WriteAllText((Join-Path $ffOut 'manifest.json'), ($ff | ConvertTo-Json -Depth 10) + "`n")
Write-Host "connector $($extManifest.version): $extOut, and for Firefox: $ffOut"

Step 'Widget host (C#, .NET Framework 4.8)'
# A running widget keeps its .exe locked. Windows still lets a running .exe be renamed, so move it aside:
# the widget keeps running, and the next start picks up the new build.
$exe = Join-Path $dist 'SoundBoard.exe'
Get-ChildItem $dist -Filter 'SoundBoard.old*.exe' -ErrorAction SilentlyContinue | ForEach-Object { Remove-Item $_.FullName -ErrorAction SilentlyContinue }
if (Test-Path $exe) {
    try { [IO.File]::Open($exe, 'Open', 'ReadWrite', 'None').Dispose() }
    catch {
        $aside = Join-Path $dist ("SoundBoard.old-{0:yyyyMMddHHmmss}.exe" -f (Get-Date))
        Move-Item $exe $aside
        Write-Host "Sound Board is running: its old .exe was moved aside. Quit it from the tray and start it again to use this build." -ForegroundColor Yellow
    }
}
# Windows' media controls (to pause and play apps) come from the WinRT metadata that ships with Windows 10 and 11.
$fw  = Split-Path $csc
$wmd = Join-Path $env:WINDIR 'System32\WinMetadata'
$refs = @('System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll',
          "$fw\System.Runtime.dll", "$fw\System.Runtime.WindowsRuntime.dll", "$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
          "$wmd\Windows.Foundation.winmd", "$wmd\Windows.Media.winmd",
          "$lib\Microsoft.Web.WebView2.Core.dll", "$lib\Microsoft.Web.WebView2.WinForms.dll") | ForEach-Object { "/reference:$_" }
$sources = Get-ChildItem "$root\host\src\*.cs" | ForEach-Object { $_.FullName }
# Everything above rides inside SoundBoard.exe, so the exe alone can be downloaded: started on its own, it installs
# itself (host\src\Setup.cs). Started from this folder, it runs from the files next to it.
$payloadDir = Join-Path $build 'payload'
$payload = Join-Path $build 'payload.zip'
if (Test-Path $payloadDir) { Remove-Item $payloadDir -Recurse -Force }
New-Item -ItemType Directory -Force $payloadDir | Out-Null
foreach ($item in 'SoundBoard.exe.config', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll',
                  'WebView2-LICENSE.txt', 'SoundBoard.ico', 'ui', 'browser-extension', 'browser-extension-firefox') {
    Copy-Item (Join-Path $dist $item) $payloadDir -Recurse -Force
}
if (Test-Path $payload) { Remove-Item $payload -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($payloadDir, $payload, [IO.Compression.CompressionLevel]::Optimal, $false)
$refs += "/reference:System.IO.Compression.dll"
Csc (@('/target:winexe', '/platform:x64', '/optimize+', "/out:$dist\SoundBoard.exe", "/resource:$payload,SoundBoard.payload.zip",
       "/win32icon:$root\host\assets\SoundBoard.ico", "/win32manifest:$root\host\app.manifest") + $refs + $sources)

Get-ChildItem $dist -Recurse -File | Where-Object { $_.FullName -notlike "*\data\*" } |
    Select-Object @{n='File';e={$_.FullName.Substring($dist.Length + 1)}}, @{n='KB';e={[math]::Round($_.Length / 1KB, 1)}} | Format-Table -AutoSize
Write-Host "Built: $dist\SoundBoard.exe" -ForegroundColor Green
