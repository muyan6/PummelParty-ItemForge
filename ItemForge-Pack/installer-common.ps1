# Shared by install.ps1 and uninstall.ps1; compatible with Windows PowerShell 5.1.
$ErrorActionPreference = 'Stop'
$script:Utf8 = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding = $script:Utf8

function Get-FileDigest([string] $File) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($File)
    try { return ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '').ToLowerInvariant() }
    finally { $stream.Dispose(); $sha.Dispose() }
}

function Get-ByteDigest([byte[]] $Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($Bytes))).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Resolve-GameDirectory([string] $Value) {
    if ([string]::IsNullOrWhiteSpace($Value)) { throw 'Pummel Party not found. Drag its game folder onto install.bat or pass the game path.' }
    $root = [IO.Path]::GetFullPath($Value).TrimEnd('\')
    if (-not (Test-Path -LiteralPath (Join-Path $root 'PummelParty.exe') -PathType Leaf)) { throw "Not a Pummel Party game directory: $root" }
    return $root
}

function Resolve-ChildPath([string] $Root, [string] $Relative) {
    $relative = $Relative.Replace('/', '\')
    if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or $relative -match '[:\x00-\x1f]') { throw "Unsafe relative path: $Relative" }
    foreach ($segment in $relative.Split('\')) {
        if ($segment -in @('', '.', '..') -or $segment -match '[. ]$|^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)') { throw "Unsafe path segment: $Relative" }
    }
    $resolved = [IO.Path]::GetFullPath((Join-Path $Root $relative))
    if (-not $resolved.StartsWith($Root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "Path escaped its root: $Relative" }
    $cursor = $resolved
    while ($cursor -and -not $cursor.Equals($Root, [StringComparison]::OrdinalIgnoreCase)) {
        if (Test-Path -LiteralPath $cursor) {
            if (((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Refusing a linked destination inside the game directory: $cursor" }
        }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
    return $resolved
}

function Assert-OwnedPath([string] $Relative) {
    $core = '^BepInEx\\core\\(0Harmony\.(dll|xml)|0Harmony20\.dll|BepInEx\.(dll|xml)|BepInEx\.Harmony\.(dll|xml)|BepInEx\.Preloader\.(dll|xml)|HarmonyXInterop\.dll|Mono\.Cecil(?:\.Mdb|\.Pdb|\.Rocks)?\.dll|MonoMod\.RuntimeDetour\.(dll|xml)|MonoMod\.Utils\.(dll|xml))$'
    $plugin = '^BepInEx\\plugins\\ItemForge\\(ItemForge\.dll|items\.json|config\.json|icons\\[0-9]+\.png)$'
    $template = '^PummelParty_Data\\StreamingAssets\\WorkshopTemplates\\Items\\Item Template\\Data\\(ItemDetails\.json|Lighting\.json|MainScene\.scene|MapDetails\.json|Meta\.json|ModSettings\.json|PostProcessing\.data|Preview\.jpg|WorkshopItem\.json)$'
    if ($Relative -notin @('winhttp.dll', 'doorstop_config.ini', '.doorstop_version') -and $Relative -notmatch $core -and $Relative -notmatch $plugin -and $Relative -notmatch $template) { throw "Manifest contains an unsupported ownership path: $Relative" }
}

function Read-InstallManifest([string] $Root) {
    $file = Resolve-ChildPath $Root '.itemforge-manifest.json'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return $null }
    $manifest = [IO.File]::ReadAllText($file, $script:Utf8) | ConvertFrom-Json
    if ($manifest.package -ne 'ItemForge' -or $manifest.format -ne 1 -or $null -eq $manifest.files) { throw "Unrecognized ItemForge installation manifest: $file" }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $manifest.files) {
        $relative = [string]$entry.path
        Assert-OwnedPath $relative
        $null = Resolve-ChildPath $Root $relative
        if (-not $seen.Add($relative)) { throw "Duplicate manifest ownership path: $relative" }
        if ([string]$entry.sha256 -notmatch '^[a-f0-9]{64}$' -or $null -eq $entry.length -or [long]$entry.length -lt 0) { throw "Invalid manifest hash or length: $relative" }
        if ($entry.previousSha256) {
            if ([string]$entry.previousSha256 -notmatch '^[a-f0-9]{64}$' -or [string]$entry.restorePath -cne ('.itemforge-restore\' + $entry.previousSha256)) { throw "Invalid original-file backup: $relative" }
            $backup = Resolve-ChildPath $Root ('BepInEx\plugins\ItemForge\' + $entry.restorePath)
            if (-not (Test-Path -LiteralPath $backup -PathType Leaf) -or (Get-FileDigest $backup) -ne $entry.previousSha256) { throw "Missing or corrupt original-file backup: $relative" }
        } elseif ($entry.restorePath) { throw "Unexpected original-file backup path: $relative" }
    }
    return $manifest
}

function New-FileTransaction([string] $Root) {
    return [pscustomobject]@{
        root = $Root
        changes = [Collections.Generic.List[object]]::new()
        seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        createdDirectories = [Collections.Generic.List[string]]::new()
    }
}

function Save-TransactionState($Transaction, [string] $Relative) {
    $target = Resolve-ChildPath $Transaction.root $Relative
    if (Test-Path -LiteralPath $target -PathType Container) { throw "A directory blocks the file destination: $target" }
    if ($Transaction.seen.Add($target)) {
        $previous = $null
        if (Test-Path -LiteralPath $target -PathType Leaf) { $previous = [IO.File]::ReadAllBytes($target) }
        $Transaction.changes.Add([pscustomobject]@{ target = $target; previous = $previous })
    }
    return $target
}

function Ensure-TransactionDirectory($Transaction, [string] $Directory) {
    if (Test-Path -LiteralPath $Directory -PathType Container) { return }
    if (Test-Path -LiteralPath $Directory) { throw "A file blocks the destination directory: $Directory" }
    Ensure-TransactionDirectory $Transaction ([IO.Path]::GetDirectoryName($Directory))
    $null = [IO.Directory]::CreateDirectory($Directory)
    $Transaction.createdDirectories.Add($Directory)
}

function Write-AtomicBytes([string] $Target, [byte[]] $Bytes) {
    $temporary = Join-Path ([IO.Path]::GetDirectoryName($Target)) ('.itemforge-write-' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        $stream = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $stream.Write($Bytes, 0, $Bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
        if (Test-Path -LiteralPath $Target -PathType Leaf) { [IO.File]::Replace($temporary, $Target, [NullString]::Value) }
        else { [IO.File]::Move($temporary, $Target) }
        if ((Get-FileDigest $Target) -ne (Get-ByteDigest $Bytes)) { throw "SHA-256 readback mismatch: $Target" }
    } finally {
        if (Test-Path -LiteralPath $temporary -PathType Leaf) { [IO.File]::Delete($temporary) }
    }
}

function Write-TransactionFile($Transaction, [string] $Relative, [byte[]] $Bytes) {
    $target = Save-TransactionState $Transaction $Relative
    Ensure-TransactionDirectory $Transaction ([IO.Path]::GetDirectoryName($target))
    Write-AtomicBytes $target $Bytes
}

function Remove-TransactionFile($Transaction, [string] $Relative) {
    $target = Save-TransactionState $Transaction $Relative
    if (Test-Path -LiteralPath $target -PathType Leaf) { [IO.File]::Delete($target) }
}

function Undo-FileTransaction($Transaction) {
    $failures = [Collections.Generic.List[string]]::new()
    for ($index = $Transaction.changes.Count - 1; $index -ge 0; $index--) {
        $change = $Transaction.changes[$index]
        try {
            $exists = Test-Path -LiteralPath $change.target -PathType Leaf
            if ($null -eq $change.previous) {
                if ($exists) { [IO.File]::Delete($change.target) }
                if (Test-Path -LiteralPath $change.target) { throw 'New file still exists after compensation' }
            } else {
                $expected = Get-ByteDigest $change.previous
                if (-not $exists -or (Get-FileDigest $change.target) -ne $expected) { Write-AtomicBytes $change.target $change.previous }
                if ((Get-FileDigest $change.target) -ne $expected) { throw 'Original bytes were not restored' }
            }
        } catch { $failures.Add($change.target + ': ' + $_.Exception.Message) }
    }
    for ($index = $Transaction.createdDirectories.Count - 1; $index -ge 0; $index--) {
        $directory = $Transaction.createdDirectories[$index]
        try {
            if ((Test-Path -LiteralPath $directory -PathType Container) -and @(Get-ChildItem -LiteralPath $directory -Force).Count -eq 0) { [IO.Directory]::Delete($directory, $false) }
        } catch { $failures.Add($directory + ': ' + $_.Exception.Message) }
    }
    if ($failures.Count -gt 0) { throw ('Incomplete compensation: ' + ($failures -join '; ')) }
}

function Assert-GameNotRunning([string] $Root) {
    $prefix = $Root.TrimEnd('\') + '\'
    $procs = @(Get-Process -Name 'PummelParty' -ErrorAction SilentlyContinue)
    foreach ($proc in $procs) {
        $exe = $null
        try { $exe = $proc.MainModule.FileName } catch { $exe = $null }
        if ($null -eq $exe -or $exe.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Pummel Party is currently running (PID $($proc.Id)). Exit the game before installing or uninstalling ItemForge."
        }
    }
}

function Enter-InstallerLock([string] $Root) {
    $hash = Get-ByteDigest ($script:Utf8.GetBytes($Root.ToLowerInvariant()))
    $mutex = [Threading.Mutex]::new($false, ('Local\ItemForge-' + $hash))
    try {
        if (-not $mutex.WaitOne(0)) { throw 'Another ItemForge installation or uninstall is running for this game directory.' }
    } catch [Threading.AbandonedMutexException] {
        [Console]::Error.WriteLine('[ItemForge] Recovered an abandoned installer lock; validating all files before continuing.')
    } catch { $mutex.Dispose(); throw }

    $lockFile = Resolve-ChildPath $Root '.itemforge-operation.lock'
    $stream = $null
    try {
        $stream = [IO.File]::Open($lockFile, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        $payload = $script:Utf8.GetBytes((([ordered]@{ pid = $PID; source = 'ItemForge-Pack'; startedAt = [DateTime]::UtcNow.ToString('o') }) | ConvertTo-Json -Compress))
        $stream.Write($payload, 0, $payload.Length)
        $stream.Flush($true)
    } catch {
        if ($null -ne $stream) { $stream.Dispose() }
        try { $mutex.ReleaseMutex() } catch {}
        $mutex.Dispose()
        throw "Game directory is currently locked by another ItemForge operation (installer or item-manager): $lockFile"
    }
    return [pscustomobject]@{ mutex = $mutex; lockFile = $lockFile; stream = $stream }
}

function Exit-InstallerLock($Lock) {
    if ($null -eq $Lock) { return }
    try { if ($null -ne $Lock.stream) { $Lock.stream.Dispose() } } catch {}
    try { if ($Lock.lockFile -and (Test-Path -LiteralPath $Lock.lockFile -PathType Leaf)) { [IO.File]::Delete($Lock.lockFile) } } catch {}
    try { if ($null -ne $Lock.mutex) { $Lock.mutex.ReleaseMutex() } } catch {}
    try { if ($null -ne $Lock.mutex) { $Lock.mutex.Dispose() } } catch {}
}
