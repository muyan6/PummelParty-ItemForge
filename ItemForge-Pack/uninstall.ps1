[CmdletBinding()]
param(
    [Parameter(Position = 0)] [string] $Game,
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'installer-common.ps1')
$transaction = $null
$lock = $null
$result = 1
try {
    $gamePath = Resolve-GameDirectory $Game
    Assert-GameNotRunning $gamePath
    $lock = Enter-InstallerLock $gamePath
    $manifest = Read-InstallManifest $gamePath
    if ($null -eq $manifest) { throw 'No ItemForge ownership manifest. Refusing to remove shared BepInEx or workshop directories.' }
    $modified = [Collections.Generic.List[string]]::new()
    foreach ($entry in $manifest.files) {
        $target = Resolve-ChildPath $gamePath $entry.path
        if (Test-Path -LiteralPath $target -PathType Container) { throw "A directory blocks an owned file: $($entry.path)" }
        if ((Test-Path -LiteralPath $target -PathType Leaf) -and (Get-FileDigest $target) -ne $entry.sha256) { $modified.Add([string]$entry.path) }
    }
    if (-not $Force -and $modified.Count -gt 0) {
        $result = 2
        throw ('Modified owned files preserved; uninstall aborted before changes (pass -Force to proceed): ' + ($modified -join ', '))
    }
    $pluginRoot = Resolve-ChildPath $gamePath 'BepInEx\plugins'
    $foreignPlugins = @()
    if (Test-Path -LiteralPath $pluginRoot -PathType Container) {
        $ownRoot = (Resolve-ChildPath $gamePath 'BepInEx\plugins\ItemForge') + '\'
        $foreignPlugins = @(Get-ChildItem -LiteralPath $pluginRoot -Recurse -File -Filter '*.dll' | Where-Object { -not $_.FullName.StartsWith($ownRoot, [StringComparison]::OrdinalIgnoreCase) })
    }
    $transaction = New-FileTransaction $gamePath
    $retained = 0
    $restored = 0
    $removed = 0
    foreach ($entry in $manifest.files) {
        $sharedRuntime = $entry.path -match '^BepInEx\\core\\' -or $entry.path -in @('winhttp.dll', 'doorstop_config.ini', '.doorstop_version')
        if ($entry.previousSha256) {
            $original = Resolve-ChildPath $gamePath ('BepInEx\plugins\ItemForge\' + $entry.restorePath)
            Write-TransactionFile $transaction $entry.path ([IO.File]::ReadAllBytes($original))
            $restored++
        } elseif ($sharedRuntime -and $foreignPlugins.Count -gt 0) { $retained++ }
        else { Remove-TransactionFile $transaction $entry.path; $removed++ }
    }
    $backupPaths = @($manifest.files | Where-Object { $_.previousSha256 } | ForEach-Object { [string]$_.restorePath } | Sort-Object -Unique)
    foreach ($relative in $backupPaths) { Remove-TransactionFile $transaction ('BepInEx\plugins\ItemForge\' + $relative) }
    foreach ($leftover in @('BepInEx\plugins\ItemForge\turn-saves.json', 'BepInEx\plugins\ItemForge\diagnostics.log', 'BepInEx\plugins\ItemForge\items.ifdat', 'BepInEx\plugins\ItemForge\.itemforge-sync-manifest.json')) {
        $leftoverAbs = Resolve-ChildPath $gamePath $leftover
        if (Test-Path -LiteralPath $leftoverAbs -PathType Leaf) { Remove-TransactionFile $transaction $leftover }
    }
    Remove-TransactionFile $transaction '.itemforge-manifest.json'
    Write-Output "Uninstalled ItemForge: removed $removed owned files; restored $restored original files; retained $retained shared runtime files for other plugins."
    Write-Output 'Other plugins, workshop templates, and untracked user files were preserved.'
    $result = 0
} catch {
    [Console]::Error.WriteLine('[ItemForge] Uninstall failed: ' + $_.Exception.Message)
    if ($null -ne $transaction) {
        try { Undo-FileTransaction $transaction; [Console]::Error.WriteLine('[ItemForge] ROLLBACK verified: all changed file bytes and existence states restored.') }
        catch { [Console]::Error.WriteLine('[ItemForge] ' + $_.Exception.Message) }
    }
} finally {
    Exit-InstallerLock $lock
}
exit $result
