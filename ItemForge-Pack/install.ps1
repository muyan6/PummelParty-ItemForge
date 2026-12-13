[CmdletBinding()]
param(
    [Parameter(Position = 0)] [string] $Game,
    [string] $SteamRoot,
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'installer-common.ps1')

function Find-SteamGame {
    if (-not [string]::IsNullOrWhiteSpace($Game)) { return $Game }
    $roots = [Collections.Generic.List[string]]::new()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    if (-not [string]::IsNullOrWhiteSpace($SteamRoot)) { $roots.Add([IO.Path]::GetFullPath($SteamRoot)) }
    else {
        foreach ($key in @('HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')) {
            if (-not (Test-Path -LiteralPath $key)) { continue }
            $properties = Get-ItemProperty -LiteralPath $key
            foreach ($property in @('SteamPath', 'InstallPath')) {
                $value = $properties.$property
                if ($value) { $roots.Add([IO.Path]::GetFullPath([string]$value)) }
            }
        }
        foreach ($base in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) { if ($base) { $roots.Add((Join-Path $base 'Steam')) } }
        foreach ($drive in @('C', 'D', 'E', 'F', 'G', 'H')) {
            foreach ($relative in @('SteamLibrary', 'Steam', 'Games\SteamLibrary', 'SteamGames')) { $roots.Add("${drive}:\$relative") }
        }
    }
    for ($index = 0; $index -lt $roots.Count; $index++) {
        $root = [IO.Path]::GetFullPath($roots[$index]).TrimEnd('\')
        if (-not $seen.Add($root)) { continue }
        $candidate = Join-Path $root 'steamapps\common\Pummel Party'
        if (Test-Path -LiteralPath (Join-Path $candidate 'PummelParty.exe') -PathType Leaf) { return $candidate }
        $vdf = Join-Path $root 'steamapps\libraryfolders.vdf'
        if (-not (Test-Path -LiteralPath $vdf -PathType Leaf)) { continue }
        $text = [IO.File]::ReadAllText($vdf, $script:Utf8)
        foreach ($match in [regex]::Matches($text, '"(?:path|\d+)"\s*"((?:\\.|[^"\\])*)"')) {
            $path = $match.Groups[1].Value.Replace('\\', '\').Replace('\"', '"')
            if ([IO.Path]::IsPathRooted($path)) { $roots.Add($path) }
        }
    }
    throw 'Pummel Party not found. Drag its game folder onto install.bat or pass the game path.'
}

function Read-Payload {
    $payloadRoot = Join-Path $PSScriptRoot 'payload'
    if (-not (Test-Path -LiteralPath $payloadRoot -PathType Container)) { throw "Missing payload directory: $payloadRoot" }
    $required = @(
        '.doorstop_version', 'doorstop_config.ini', 'winhttp.dll',
        'BepInEx\core\0Harmony.dll', 'BepInEx\core\0Harmony.xml', 'BepInEx\core\0Harmony20.dll',
        'BepInEx\core\BepInEx.dll', 'BepInEx\core\BepInEx.Harmony.dll', 'BepInEx\core\BepInEx.Harmony.xml',
        'BepInEx\core\BepInEx.Preloader.dll', 'BepInEx\core\BepInEx.Preloader.xml', 'BepInEx\core\BepInEx.xml',
        'BepInEx\core\HarmonyXInterop.dll', 'BepInEx\core\Mono.Cecil.dll', 'BepInEx\core\Mono.Cecil.Mdb.dll',
        'BepInEx\core\Mono.Cecil.Pdb.dll', 'BepInEx\core\Mono.Cecil.Rocks.dll',
        'BepInEx\core\MonoMod.RuntimeDetour.dll', 'BepInEx\core\MonoMod.RuntimeDetour.xml',
        'BepInEx\core\MonoMod.Utils.dll', 'BepInEx\core\MonoMod.Utils.xml',
        'ItemForge\ItemForge.dll', 'ItemForge\items.json', 'ItemForge\config.json'
    )
    foreach ($name in @('ItemDetails.json', 'Lighting.json', 'MainScene.scene', 'MapDetails.json', 'Meta.json', 'ModSettings.json', 'PostProcessing.data', 'Preview.jpg', 'WorkshopItem.json')) { $required += 'WorkshopTemplates\Items\Item Template\Data\' + $name }
    foreach ($relative in $required) {
        $file = Resolve-ChildPath $payloadRoot $relative
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing required payload file: $relative" }
    }
    $items = [IO.File]::ReadAllText((Join-Path $payloadRoot 'ItemForge\items.json'), $script:Utf8) | ConvertFrom-Json
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    if ($items -isnot [array] -or $items.Count -ne 48) { throw "Expected 48 bundled item definitions; found $($items.Count)." }
    foreach ($item in $items) {
        $id = [string]$item.id
        if ($id -notmatch '^[0-9]+$' -or -not $ids.Add($id)) { throw "Invalid or duplicate bundled item ID: $id" }
        $required += 'ItemForge\icons\' + $id + '.png'
    }
    $config = [IO.File]::ReadAllText((Join-Path $payloadRoot 'ItemForge\config.json'), $script:Utf8) | ConvertFrom-Json
    if ($null -eq $config -or $config -is [array]) { throw 'The bundled config.json must contain a JSON object.' }
    $actualFiles = @(Get-ChildItem -LiteralPath $payloadRoot -Recurse -File -Force)
    if ($actualFiles.Count -ne $required.Count) { throw "Unexpected payload inventory: expected $($required.Count) files; found $($actualFiles.Count)." }
    Add-Type -AssemblyName System.Drawing
    $entries = [Collections.Generic.List[object]]::new()
    foreach ($relative in ($required | Sort-Object)) {
        $file = Resolve-ChildPath $payloadRoot $relative
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing required payload file: $relative" }
        $bytes = [IO.File]::ReadAllBytes($file)
        if ($bytes.Length -eq 0) { throw "Empty payload file: $relative" }
        if ($relative.EndsWith('.dll') -and ($bytes.Length -lt 64 -or $bytes[0] -ne 77 -or $bytes[1] -ne 90)) { throw "Invalid PE payload file: $relative" }
        if ($relative.StartsWith('ItemForge\icons\')) {
            $stream = [IO.MemoryStream]::new($bytes, $false)
            $image = $null
            try {
                $image = [Drawing.Image]::FromStream($stream, $true, $true)
                if ($image.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid -or $image.Width -ne 128 -or $image.Height -ne 128) { throw "Expected a valid 128x128 PNG: $relative" }
                $bitmap = [Drawing.Bitmap]::new($image)
                try { $null = $bitmap.GetPixel(127, 127) } finally { $bitmap.Dispose() }
            } finally { if ($null -ne $image) { $image.Dispose() }; $stream.Dispose() }
        }
        if ($relative.StartsWith('ItemForge\')) { $target = 'BepInEx\plugins\ItemForge\' + $relative.Substring(10) }
        elseif ($relative.StartsWith('WorkshopTemplates\')) { $target = 'PummelParty_Data\StreamingAssets\WorkshopTemplates\' + $relative.Substring(18) }
        else { $target = $relative }
        Assert-OwnedPath $target
        $entries.Add([pscustomobject]@{ path = $target; bytes = $bytes; sha256 = (Get-ByteDigest $bytes); length = $bytes.Length })
    }
    return $entries.ToArray()
}

$transaction = $null
$lock = $null
$result = 1
try {
    $entries = @(Read-Payload)
    $gamePath = Resolve-GameDirectory (Find-SteamGame)
    Assert-GameNotRunning $gamePath
    $lock = Enter-InstallerLock $gamePath
    $previousManifest = Read-InstallManifest $gamePath
    $previous = @{}
    if ($null -ne $previousManifest) {
        foreach ($entry in $previousManifest.files) {
            $previous[[string]$entry.path] = $entry
            $target = Resolve-ChildPath $gamePath $entry.path
            if (-not $Force -and (Test-Path -LiteralPath $target -PathType Leaf) -and (Get-FileDigest $target) -ne $entry.sha256) {
                throw "An installed file was modified (e.g. via item-manager sync): $($entry.path). Pass -Force to overwrite and upgrade."
            }
        }
    }
    foreach ($entry in $entries) {
        $target = Resolve-ChildPath $gamePath $entry.path
        if (Test-Path -LiteralPath $target -PathType Container) { throw "A directory blocks the file destination: $($entry.path)" }
    }
    $transaction = New-FileTransaction $gamePath
    $manifestFiles = [Collections.Generic.List[object]]::new()
    foreach ($entry in $entries) {
        $target = Resolve-ChildPath $gamePath $entry.path
        $previousHash = $null
        $restoreRelative = $null
        if ($previous.ContainsKey($entry.path)) {
            $previousHash = $previous[$entry.path].previousSha256
            $restoreRelative = $previous[$entry.path].restorePath
        } elseif (Test-Path -LiteralPath $target -PathType Leaf) {
            $originalBytes = [IO.File]::ReadAllBytes($target)
            $previousHash = Get-ByteDigest $originalBytes
            $restoreRelative = '.itemforge-restore\' + $previousHash
            Write-TransactionFile $transaction ('BepInEx\plugins\ItemForge\' + $restoreRelative) $originalBytes
        }
        Write-TransactionFile $transaction $entry.path $entry.bytes
        $manifestFiles.Add([ordered]@{ path = $entry.path; sha256 = $entry.sha256; length = $entry.length; previousSha256 = $previousHash; restorePath = $restoreRelative })
    }
    foreach ($old in $previous.Values) {
        if ($entries.path -contains [string]$old.path) { continue }
        if ($old.previousSha256) {
            $original = Resolve-ChildPath $gamePath ('BepInEx\plugins\ItemForge\' + $old.restorePath)
            Write-TransactionFile $transaction $old.path ([IO.File]::ReadAllBytes($original))
        } else { Remove-TransactionFile $transaction $old.path }
    }
    $retainedBackups = @($manifestFiles | Where-Object { $_.previousSha256 } | ForEach-Object { [string]$_.restorePath })
    foreach ($oldBackup in @($previous.Values | Where-Object { $_.previousSha256 } | ForEach-Object { [string]$_.restorePath } | Sort-Object -Unique)) {
        if ($retainedBackups -notcontains $oldBackup) { Remove-TransactionFile $transaction ('BepInEx\plugins\ItemForge\' + $oldBackup) }
    }
    $manifest = [ordered]@{ format = 1; package = 'ItemForge'; installedAt = [DateTime]::UtcNow.ToString('o'); files = $manifestFiles.ToArray() }
    Write-TransactionFile $transaction '.itemforge-manifest.json' ($script:Utf8.GetBytes(($manifest | ConvertTo-Json -Depth 8)))
    $null = Read-InstallManifest $gamePath
    Write-Output "Installed ItemForge into $gamePath"
    Write-Output "Verified $($entries.Count) payload files and 48 icons."
    Write-Output 'Disk installation is verified. Start the game through Steam to check plugin loading.'
    $result = 0
} catch {
    [Console]::Error.WriteLine('[ItemForge] Install failed: ' + $_.Exception.Message)
    if ($null -ne $transaction) {
        try { Undo-FileTransaction $transaction; [Console]::Error.WriteLine('[ItemForge] ROLLBACK verified: all changed file bytes and existence states restored.') }
        catch { [Console]::Error.WriteLine('[ItemForge] ' + $_.Exception.Message) }
    }
} finally {
    Exit-InstallerLock $lock
}
exit $result
