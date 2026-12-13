[CmdletBinding()]
param(
    [switch] $Force,
    [switch] $SkipWebView2,
    [switch] $CheckOnly
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir '..')).Path

$bepVersion = '5.4.23.3'
$bepUrl = "https://github.com/BepInEx/BepInEx/releases/download/v$bepVersion/BepInEx_win_x64_$bepVersion.zip"
$wv2Version = '1.0.2903.40'
$wv2Url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$wv2Version/microsoft.web.webview2.$wv2Version.nupkg"

$bepDevRoot = Join-Path $repoRoot 'pummel_re\bep'
$cecilTarget = Join-Path $repoRoot 'pummel_re\Mono.Cecil.dll'
$payloadRoot = Join-Path $repoRoot 'ItemForge-Pack\payload'
$wv2Dir = Join-Path $repoRoot 'item-manager\desktop-shell\webview2'

$requiredBepFiles = @(
    '.doorstop_version',
    'doorstop_config.ini',
    'winhttp.dll',
    'BepInEx\core\0Harmony.dll',
    'BepInEx\core\0Harmony.xml',
    'BepInEx\core\0Harmony20.dll',
    'BepInEx\core\BepInEx.dll',
    'BepInEx\core\BepInEx.Harmony.dll',
    'BepInEx\core\BepInEx.Harmony.xml',
    'BepInEx\core\BepInEx.Preloader.dll',
    'BepInEx\core\BepInEx.Preloader.xml',
    'BepInEx\core\BepInEx.xml',
    'BepInEx\core\HarmonyXInterop.dll',
    'BepInEx\core\Mono.Cecil.dll',
    'BepInEx\core\Mono.Cecil.Mdb.dll',
    'BepInEx\core\Mono.Cecil.Pdb.dll',
    'BepInEx\core\Mono.Cecil.Rocks.dll',
    'BepInEx\core\MonoMod.RuntimeDetour.dll',
    'BepInEx\core\MonoMod.RuntimeDetour.xml',
    'BepInEx\core\MonoMod.Utils.dll',
    'BepInEx\core\MonoMod.Utils.xml'
)

$requiredWv2Files = @(
    'Microsoft.Web.WebView2.Core.dll',
    'Microsoft.Web.WebView2.WinForms.dll',
    'WebView2Loader.dll'
)

function Test-BepReady {
    if (-not (Test-Path -LiteralPath $cecilTarget)) { return $false }
    foreach ($rel in $requiredBepFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $bepDevRoot $rel))) { return $false }
        if (-not (Test-Path -LiteralPath (Join-Path $payloadRoot $rel))) { return $false }
    }
    return $true
}

function Test-Wv2Ready {
    foreach ($name in $requiredWv2Files) {
        if (-not (Test-Path -LiteralPath (Join-Path $wv2Dir $name))) { return $false }
    }
    return $true
}

if ($CheckOnly) {
    $bepOk = Test-BepReady
    $wv2Ok = Test-Wv2Ready
    Write-Host "[Check] BepInEx $bepVersion + Mono.Cecil ready: $bepOk"
    Write-Host "[Check] WebView2 $wv2Version ready:             $wv2Ok"
    if (-not $bepOk -or (-not $SkipWebView2 -and -not $wv2Ok)) { exit 1 }
    exit 0
}

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression.FileSystem
$tmpRoot = Join-Path $env:TEMP ("itemforge_deps_" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $tmpRoot -Force | Out-Null

try {
    if ($Force -or -not (Test-BepReady)) {
        Write-Host "[1/2] Downloading BepInEx $bepVersion (win_x64) from official GitHub Releases..."
        $bepZip = Join-Path $tmpRoot "BepInEx_win_x64_$bepVersion.zip"
        Invoke-WebRequest -Uri $bepUrl -OutFile $bepZip -UseBasicParsing -Headers @{ 'User-Agent' = 'ItemForge-SetupDeps' }

        $bepExtract = Join-Path $tmpRoot 'bep_extract'
        [System.IO.Compression.ZipFile]::ExtractToDirectory($bepZip, $bepExtract)

        foreach ($rel in $requiredBepFiles) {
            $src = Join-Path $bepExtract $rel
            if (-not (Test-Path -LiteralPath $src)) {
                throw "Downloaded BepInEx archive is missing expected file: $rel"
            }
            foreach ($destRoot in @($bepDevRoot, $payloadRoot)) {
                $dst = Join-Path $destRoot $rel
                $parent = Split-Path -Parent $dst
                if (-not (Test-Path -LiteralPath $parent)) {
                    New-Item -ItemType Directory -Path $parent -Force | Out-Null
                }
                Copy-Item -Force -LiteralPath $src -Destination $dst
            }
        }
        Copy-Item -Force -LiteralPath (Join-Path $bepExtract 'BepInEx\core\Mono.Cecil.dll') -Destination $cecilTarget
        Write-Host "[1/2] BepInEx $bepVersion (21 files) + Mono.Cecil.dll installed."
    } else {
        Write-Host "[1/2] BepInEx $bepVersion + Mono.Cecil.dll already present (use -Force to re-download)."
    }

    if ($SkipWebView2) {
        Write-Host "[2/2] Skipped WebView2 SDK (-SkipWebView2)."
    } elseif ($Force -or -not (Test-Wv2Ready)) {
        Write-Host "[2/2] Downloading Microsoft.Web.WebView2 $wv2Version from NuGet..."
        $nupkg = Join-Path $tmpRoot "webview2_$wv2Version.nupkg"
        Invoke-WebRequest -Uri $wv2Url -OutFile $nupkg -UseBasicParsing -Headers @{ 'User-Agent' = 'ItemForge-SetupDeps' }

        $wv2Extract = Join-Path $tmpRoot 'wv2_extract'
        [System.IO.Compression.ZipFile]::ExtractToDirectory($nupkg, $wv2Extract)
        New-Item -ItemType Directory -Path $wv2Dir -Force | Out-Null

        $mapping = @{
            'lib\net462\Microsoft.Web.WebView2.Core.dll'     = 'Microsoft.Web.WebView2.Core.dll'
            'lib\net462\Microsoft.Web.WebView2.WinForms.dll' = 'Microsoft.Web.WebView2.WinForms.dll'
            'runtimes\win-x64\native\WebView2Loader.dll'     = 'WebView2Loader.dll'
        }
        foreach ($entry in $mapping.GetEnumerator()) {
            $src = Join-Path $wv2Extract $entry.Key
            if (-not (Test-Path -LiteralPath $src)) {
                throw "Downloaded WebView2 package is missing: $($entry.Key)"
            }
            Copy-Item -Force -LiteralPath $src -Destination (Join-Path $wv2Dir $entry.Value)
        }
        Write-Host "[2/2] WebView2 $wv2Version (3 DLLs) installed to item-manager/desktop-shell/webview2/."
    } else {
        Write-Host "[2/2] WebView2 $wv2Version already present (use -Force to re-download)."
    }

    if (-not (Test-BepReady)) { throw 'Verification failed: BepInEx files incomplete.' }
    if (-not $SkipWebView2 -and -not (Test-Wv2Ready)) { throw 'Verification failed: WebView2 files incomplete.' }
    Write-Host '[Done] All third-party build dependencies are verified and ready.'
} finally {
    if (Test-Path -LiteralPath $tmpRoot) {
        Remove-Item -Recurse -Force -LiteralPath $tmpRoot -ErrorAction SilentlyContinue
    }
}
