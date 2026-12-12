# Builds Sound Board into .\dist (run from anywhere):  pwsh -File build.ps1   [-SkipUi]
# Needs only what ships with Windows (the .NET Framework C# compiler) plus Node.js for the UI.
param([switch]$SkipUi)

$ErrorActionPreference = 'Stop'
$root   = $PSScriptRoot
$csc    = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$build  = Join-Path $root 'build'
$dist   = Join-Path $root 'dist'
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
Write-Host 'ok'

Step 'Icons'
Csc @('/target:exe', "/out:$build\IconGen.exe", '/reference:System.Drawing.dll', "$root\tools\IconGen.cs")
& "$build\IconGen.exe" "$root\host\assets\SoundBoard.ico" "$root\browser-extension\icons"
if ($LASTEXITCODE -ne 0) { throw 'icon generation failed' }

Step 'Tests (ducking rules)'
Csc @('/target:exe', '/platform:x64', "/out:$build\tests.exe", '/reference:System.Core.dll', "$root\host\tests\Tests.cs", "$root\host\src\Planner.cs")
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
Csc (@('/target:winexe', '/platform:x64', '/optimize+', "/out:$dist\SoundBoard.exe",
       "/win32icon:$root\host\assets\SoundBoard.ico", "/win32manifest:$root\host\app.manifest") + $refs + $sources)
Copy-Item "$root\host\App.config" "$dist\SoundBoard.exe.config" -Force
foreach ($file in "$lib\Microsoft.Web.WebView2.Core.dll", "$lib\Microsoft.Web.WebView2.WinForms.dll", "$lib\WebView2Loader.dll", "$root\host\assets\SoundBoard.ico") {
    $to = Join-Path $dist (Split-Path $file -Leaf)
    # a running widget keeps these open; copy only what actually changed
    if ((Test-Path $to) -and (Get-FileHash $to).Hash -eq (Get-FileHash $file).Hash) { continue }
    Copy-Item $file $to -Force
}

Step 'Assemble'
$uiOut = Join-Path $dist 'ui'
New-Item -ItemType Directory -Force $uiOut | Out-Null
if (Test-Path "$root\ui\dist\index.html") { Copy-Item "$root\ui\dist\index.html" $uiOut -Force }
$extOut = Join-Path $dist 'browser-extension'
if (Test-Path $extOut) { Remove-Item -Recurse -Force $extOut }
Copy-Item -Recurse "$root\browser-extension" $extOut
Get-ChildItem $dist -Recurse -File | Where-Object { $_.FullName -notlike "*\data\*" } |
    Select-Object @{n='File';e={$_.FullName.Substring($dist.Length + 1)}}, @{n='KB';e={[math]::Round($_.Length / 1KB, 1)}} | Format-Table -AutoSize
Write-Host "Built: $dist\SoundBoard.exe" -ForegroundColor Green
