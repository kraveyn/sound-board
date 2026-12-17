# Builds Sound Board into .\dist (run from anywhere):  pwsh -File build.ps1   [-SkipUi]
# Needs Visual Studio Build Tools (its C# compiler) plus Node.js for the UI.
#   -Out <folder>  builds somewhere else instead (for a test copy that leaves .\dist alone)
#   -Release       also signs the build for the in-app updater: writes update-manifest.json and update-manifest.json.sig
#                  next to SoundBoard.exe (upload all three to the GitHub release)
# The release signing key (once per computer, kept out of this folder, in %USERPROFILE%\.sound-board-signing):
#   -NewSigningKey                 makes it, and writes its public half to host\update-key.pem (commit that file)
#   -BackupSigningKey <file>       a copy locked with a password you type (keep it off this laptop)
#   -RestoreSigningKey <file>      puts a backup back, on a new computer or after a reinstall of Windows
# Without the key nobody can publish an update that installed copies accept, including you, so keep the backup.
#   -UpdateKeyPem <file>           tests only: builds a copy that trusts another public key
param([switch]$SkipUi, [string]$Out, [switch]$Release, [switch]$NewSigningKey, [string]$BackupSigningKey, [string]$RestoreSigningKey,
      [string]$UpdateKeyPem, [string]$SigningKeyDir)

$ErrorActionPreference = 'Stop'
$root   = $PSScriptRoot
$fw     = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'   # .NET Framework 4.8: what the app runs on
$build  = Join-Path $root 'build'
$dist   = if ($Out) { [IO.Path]::GetFullPath($Out) } else { Join-Path $root 'dist' }
$lib    = Join-Path $root 'host\lib'
$wv2Ver = '1.0.4370.26'

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }
# The C# compiler from Visual Studio Build Tools: C# 9 or later, for the module initializer in host\src\Hardening.cs
# (Windows' own .NET Framework compiler stops at C# 5).
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'Visual Studio Build Tools are needed for their C# compiler: https://visualstudio.microsoft.com/downloads/' }
$csc = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
if (-not $csc -or -not (Test-Path $csc)) { throw 'no C# compiler found in Visual Studio Build Tools (workload: .NET desktop build tools)' }
function Csc([string[]]$cscArgs) {
    & $csc /nologo /utf8output /langversion:9 /deterministic @cscArgs
    if ($LASTEXITCODE -ne 0) { throw "C# compile failed" }
}

New-Item -ItemType Directory -Force $build | Out-Null

# ---- the release signing key (tools\UpdateSigner.cs; host\src\UpdateVerifier.cs checks what it signs) ----
if (-not $SigningKeyDir) { $SigningKeyDir = Join-Path $env:USERPROFILE '.sound-board-signing' }
$SigningKeyDir = [IO.Path]::GetFullPath($SigningKeyDir)
if ($SigningKeyDir.StartsWith([IO.Path]::GetFullPath($root).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'the signing key must live outside this folder, so that it can never be committed'
}
$repoPem = Join-Path $root 'host\update-key.pem'
$signer = Join-Path $build 'UpdateSigner.exe'
Csc @('/target:exe', '/platform:x64', "/out:$signer", '/reference:System.Core.dll', '/reference:System.Web.Extensions.dll', '/reference:System.Security.dll',
      "$root\tools\UpdateSigner.cs", "$root\host\src\UpdateVerifier.cs", "$root\host\src\Support.cs")
function Signer([string[]]$signerArgs) {
    & $signer @signerArgs
    if ($LASTEXITCODE -ne 0) { throw "UpdateSigner $($signerArgs[0]) failed" }
}
if ($NewSigningKey) { Signer @('new-key', $SigningKeyDir, $repoPem); return }
if ($BackupSigningKey) { Signer @('backup', $SigningKeyDir, [IO.Path]::GetFullPath($BackupSigningKey)); return }
if ($RestoreSigningKey) { Signer @('restore', [IO.Path]::GetFullPath($RestoreSigningKey), $SigningKeyDir, $repoPem); return }

if ($UpdateKeyPem) {
    if ($Release) { throw '-UpdateKeyPem is for test builds: a release always trusts host\update-key.pem' }
    $pem = [IO.Path]::GetFullPath($UpdateKeyPem)
} else { $pem = $repoPem }
if (-not (Test-Path $pem)) { throw "no update key at ${pem}: run  pwsh -File build.ps1 -NewSigningKey  once (or -RestoreSigningKey <backup>)" }
Signer @('check-key', $pem)
$pemText = (Get-Content $pem -Raw).Replace("`r", '')
$updateKeyCs = Join-Path $build 'UpdateKey.cs'
[IO.File]::WriteAllText($updateKeyCs, "// Made by build.ps1 from $(Split-Path $pem -Leaf): the public half of the key that signs Sound Board's releases.`n" +
    "namespace SoundBoard`n{`n    internal static class UpdateKey`n    {`n        public const string PublicKeyPem =`n            `"" +
    $pemText.Trim().Replace("`n", '\n') + "\n`";`n    }`n}`n")

New-Item -ItemType Directory -Force $dist | Out-Null

Step 'WebView2 SDK'
# The package and the four files taken from it are pinned: nuget.org's own SHA-512 for the package (its catalog entry for
# 1.0.4370.26, published 2026-11-21, compared with a fresh download on 2026-12-17), and SHA-256 for each file. Files in
# host\lib that don't match are fetched again; a package that doesn't match stops the build.
$wv2Sha512 = '6y+vmgBDP/1YeSZiQt9JRSj3w5ffdiL/uu/SwIQ3hSgyvqcnRGunhOvwGGG5WOrDp150G6MP8JjRG8AtW5FZ5w=='
$wv2Files = [ordered]@{
    'Microsoft.Web.WebView2.Core.dll'     = @('lib\net462\Microsoft.Web.WebView2.Core.dll', '43319abb99f77a74cc7e05c987e8e3dc9029bfd95bb2bbb9eef61c4976998313')
    'Microsoft.Web.WebView2.WinForms.dll' = @('lib\net462\Microsoft.Web.WebView2.WinForms.dll', 'ad7fa76950f997368c17e8cc83cbaa2e75f8f9b4e66ad793ced7db82cb66caec')
    'WebView2Loader.dll'                  = @('runtimes\win-x64\native\WebView2Loader.dll', '37996d81f0f3a13e93549f74f722fce25d70b00e93e4a470c34b75d7231bfd1d')
    'WebView2-LICENSE.txt'                = @('LICENSE.txt', '0af8f1b807512aae39c2ac1aa4d0cae65cabecb6fd554b8439a5162a0d6eca55')
}
function Test-WebView2Lib {
    foreach ($name in $wv2Files.Keys) {
        $f = Join-Path $lib $name
        if (-not (Test-Path $f -PathType Leaf)) { return $false }
        if ((Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant() -ne $wv2Files[$name][1]) { return $false }
    }
    return $true
}
if (-not (Test-WebView2Lib)) {
    $tmp = Join-Path $build 'webview2'
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
    New-Item -ItemType Directory -Force $tmp, $lib | Out-Null
    $pkg = Join-Path $tmp 'webview2.zip'
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$wv2Ver/microsoft.web.webview2.$wv2Ver.nupkg" -OutFile $pkg
    $got = [Convert]::ToBase64String([Security.Cryptography.SHA512]::HashData([IO.File]::ReadAllBytes($pkg)))
    if ($got -ne $wv2Sha512) { throw "the WebView2 package from nuget.org isn't the pinned one (SHA-512 $got)" }
    Expand-Archive $pkg -DestinationPath (Join-Path $tmp 'x') -Force
    foreach ($name in $wv2Files.Keys) { Copy-Item (Join-Path $tmp ('x\' + $wv2Files[$name][0])) (Join-Path $lib $name) -Force }
    Remove-Item $tmp -Recurse -Force
    if (-not (Test-WebView2Lib)) { throw 'the WebView2 files taken from the pinned package have other hashes than pinned' }
}
Write-Host 'ok (pinned)'

Step 'Build tools'
Csc @('/target:exe', "/out:$build\IconGen.exe", '/reference:System.Drawing.dll', "$root\tools\IconGen.cs")

Step 'Icons'
& "$build\IconGen.exe" "$root\host\assets\SoundBoard.ico" "$root\browser-extension\icons"
if ($LASTEXITCODE -ne 0) { throw 'icon generation failed' }

Step 'Tests (ducking rules, tab rules, tab rows, placement, pairing, signed updates, app files, settings, music apps)'
Csc @('/target:exe', '/platform:x64', "/out:$build\tests.exe", '/reference:System.Core.dll', '/reference:System.Web.Extensions.dll', '/reference:System.Drawing.dll',
      '/reference:System.Security.dll', '/reference:System.IO.Compression.dll',
      "$root\host\tests\Tests.cs", "$root\host\src\Planner.cs", "$root\host\src\TabLogic.cs", "$root\host\src\Support.cs", "$root\host\src\Placement.cs",
      "$root\host\src\Pairing.cs", "$root\host\tests\UpdateTests.cs", "$root\host\src\UpdateVerifier.cs", "$root\tools\UpdateSigner.cs",
      "$root\host\tests\AppFilesTests.cs", "$root\host\src\AppFiles.cs", "$root\host\src\Hardening.cs", "$root\host\src\Settings.cs",
      "$root\host\src\StudioRules.cs", "$root\host\tests\StudioTests.cs", '/main:Tests')
& "$build\tests.exe"
if ($LASTEXITCODE -ne 0) { throw 'tests failed' }

if (-not $SkipUi) {
    Step 'UI (React + Tailwind, bundled to one file)'
    Push-Location (Join-Path $root 'ui')
    try {
        # Only what package-lock.json names, with the hashes it records: a fresh install is npm ci (it checks each
        # package's integrity). Packages already installed must be exactly the locked ones; they aren't wiped here,
        # since a running dev server uses them.
        if (-not (Test-Path 'package-lock.json')) { throw 'ui\package-lock.json is missing: the UI installs only what it pins' }
        if (-not (Test-Path 'node_modules')) {
            npm ci --no-audit --no-fund
            if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' }
        } else {
            npm ls --all *> $null
            if ($LASTEXITCODE -ne 0) { throw 'ui\node_modules is not what package-lock.json names: stop any dev server and run "npm ci" in ui' }
        }
        npm run build
        if ($LASTEXITCODE -ne 0) { throw 'UI build failed' }
    } finally { Pop-Location }
}

# A running widget keeps its .exe locked. Windows still lets a running .exe be renamed, so move it aside before anything
# in this folder is written: the widget keeps running, and the next start picks up the new build. The running copy
# checks its files while it runs (host\src\AppFiles.cs) and stops doing so as soon as its exe is no longer
# SoundBoard.exe here, so it never puts its own older files back over this build's.
$exe = Join-Path $dist 'SoundBoard.exe'
Get-ChildItem $dist -Filter 'SoundBoard.old*.exe' -ErrorAction SilentlyContinue | ForEach-Object { Remove-Item $_.FullName -ErrorAction SilentlyContinue }
if (Test-Path $exe) {
    try { [IO.File]::Open($exe, 'Open', 'ReadWrite', 'None').Dispose() }
    catch {
        $aside = Join-Path $dist ("SoundBoard.old-{0:yyyyMMddHHmmss}.exe" -f (Get-Date))
        Move-Item $exe $aside
        Write-Host "Sound Board is running: its old .exe was moved aside. Quit it from the tray and start it again to use this build." -ForegroundColor Yellow
        Start-Sleep -Seconds 3     # its file check notices and stands down (it waits 1.5 s after a change)
    }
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
if (Test-Path "$root\ui\dist\index.html") {
    # The page gets a Content-Security-Policy: only its own inline scripts run (allowed by their SHA-256), it can't
    # connect anywhere, and images come only from data: and the app's icon folder (icons.soundboard.example, see
    # host\src\MainForm.cs). Scripts are found by skipping over each script's text, so a "<script" inside one isn't
    # taken for another.
    $html = [IO.File]::ReadAllText("$root\ui\dist\index.html")
    if ($html -match 'Content-Security-Policy') { throw 'ui\dist\index.html already has a Content-Security-Policy: build.ps1 writes it' }
    $hashes = @()
    $pos = 0
    $open = [regex]'<script\b[^>]*>'
    while ($true) {
        $m = $open.Match($html, $pos)
        if (-not $m.Success) { break }
        if ($m.Value -match '\ssrc\s*=') { throw "the page loads a script from a file ($($m.Value)): it must stay inline" }
        $start = $m.Index + $m.Length
        $end = $html.IndexOf('</script>', $start, [StringComparison]::OrdinalIgnoreCase)
        if ($end -lt 0) { throw 'a script in the page has no end' }
        # (the browser reads line ends as LF before it hashes, as HTML parsing does)
        $body = [Text.Encoding]::UTF8.GetBytes($html.Substring($start, $end - $start).Replace("`r`n", "`n").Replace("`r", "`n"))
        $hashes += "'sha256-" + [Convert]::ToBase64String([Security.Cryptography.SHA256]::HashData($body)) + "'"
        $pos = $end + 9
    }
    if ($hashes.Count -eq 0) { throw 'no script found in the page' }
    $csp = "default-src 'none'; script-src $($hashes -join ' '); style-src 'unsafe-inline'; img-src data: https://icons.soundboard.example; " +
           "font-src data:; connect-src 'none'; media-src 'none'; object-src 'none'; frame-src 'none'; worker-src 'none'; " +
           "manifest-src 'none'; base-uri 'none'; form-action 'none'"
    $meta = '<meta http-equiv="Content-Security-Policy" content="' + $csp + '" />'
    $at = $html.IndexOf('<meta charset="UTF-8" />')
    if ($at -lt 0) { throw 'the page has no <meta charset="UTF-8" /> to put the policy after' }
    $at += '<meta charset="UTF-8" />'.Length
    $html = $html.Substring(0, $at) + "`n    " + $meta + $html.Substring($at)
    [IO.File]::WriteAllText((Join-Path $uiOut 'index.html'), $html, (New-Object Text.UTF8Encoding($false)))
    Write-Host "page policy: $($hashes.Count) inline script(s) allowed by hash, no connections"
}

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
$ff['permissions'] = @($ff['permissions'] | Where-Object { $_ -ne 'favicon' })   # Chromium's icon cache; Firefox has none
$ff['background'] = [ordered]@{ scripts = @('pairing.js', 'background.js') }   # Chrome's service worker imports pairing.js itself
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
# Windows' media controls (to pause and play apps) come from the WinRT metadata that ships with Windows 10 and 11.
$wmd = Join-Path $env:WINDIR 'System32\WinMetadata'
$refs = @('System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll', 'System.Security.dll',
          "$fw\System.Runtime.dll", "$fw\System.Runtime.WindowsRuntime.dll", "$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
          "$wmd\Windows.Foundation.winmd", "$wmd\Windows.Media.winmd",
          "$lib\Microsoft.Web.WebView2.Core.dll", "$lib\Microsoft.Web.WebView2.WinForms.dll") | ForEach-Object { "/reference:$_" }
$sources = @(Get-ChildItem "$root\host\src\*.cs" | ForEach-Object { $_.FullName }) + $updateKeyCs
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

# No load config directory (DependentLoadFlags): .NET Framework refuses to start an IL-only exe that has one (tested
# 2026-12-14: the patched exe died at start with an unhandled CLR exception). The exe has no static imports anyway;
# DLL loading is limited by the module initializer in host\src\Hardening.cs.

# A release is signed for the in-app updater: update-manifest.json names this exact exe (size and SHA-256) and its
# version, and update-manifest.json.sig is its signature. The signer reads both back and checks them as an installed
# copy will before it returns.
foreach ($f in 'update-manifest.json', 'update-manifest.json.sig') { if (Test-Path (Join-Path $dist $f)) { Remove-Item (Join-Path $dist $f) -Force } }
if ($Release) {
    Step 'Sign the release for the in-app updater'
    Signer @('sign', $SigningKeyDir, $pem, "$dist\SoundBoard.exe", $appVersion, $dist)
}

Get-ChildItem $dist -Recurse -File | Where-Object { $_.FullName -notlike "*\data\*" } |
    Select-Object @{n='File';e={$_.FullName.Substring($dist.Length + 1)}}, @{n='KB';e={[math]::Round($_.Length / 1KB, 1)}} | Format-Table -AutoSize
Write-Host "Built: $dist\SoundBoard.exe" -ForegroundColor Green
