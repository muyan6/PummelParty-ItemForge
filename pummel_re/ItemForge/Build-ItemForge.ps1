[CmdletBinding()]
param(
    [string] $ManagedDir = '',
    [string] $GameDir = '',
    [Alias('DebugBuild')]
    [switch] $NoObfuscate,
    [switch] $Deploy
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir '..\..')).Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$bep = Join-Path $repoRoot 'pummel_re\bep\BepInEx\core'
$cecilDll = Join-Path $repoRoot 'pummel_re\Mono.Cecil.dll'
if (-not (Test-Path -LiteralPath $cecilDll)) {
    $fallbackCecil = Join-Path $bep 'Mono.Cecil.dll'
    if (Test-Path -LiteralPath $fallbackCecil) { $cecilDll = $fallbackCecil }
}
$outDll = if ($NoObfuscate) { Join-Path $scriptDir 'ItemForge.debug.dll' } else { Join-Path $scriptDir 'ItemForge.dll' }
$payloadDll = Join-Path $repoRoot 'ItemForge-Pack\payload\ItemForge\ItemForge.dll'
$itemsJson = Join-Path $scriptDir 'items.json'
$iconsDir = Join-Path $repoRoot 'ItemForge-Pack\payload\ItemForge\icons'

function Find-PummelPartyGameDir {
    param([string] $ExplicitGameDir)
    if (-not [string]::IsNullOrWhiteSpace($ExplicitGameDir)) { return $ExplicitGameDir }
    if (-not [string]::IsNullOrWhiteSpace($env:PUMMEL_PARTY_DIR)) { return $env:PUMMEL_PARTY_DIR }

    $roots = [Collections.Generic.List[string]]::new()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($key in @('HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')) {
        if (-not (Test-Path -LiteralPath $key)) { continue }
        $props = Get-ItemProperty -LiteralPath $key
        foreach ($prop in @('SteamPath', 'InstallPath')) {
            $val = $props.$prop
            if ($val) { $roots.Add([IO.Path]::GetFullPath([string]$val)) }
        }
    }
    foreach ($base in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
        if ($base) { $roots.Add((Join-Path $base 'Steam')) }
    }
    foreach ($drive in @('C', 'D', 'E', 'F', 'G', 'H')) {
        if (-not (Test-Path -LiteralPath "${drive}:\")) { continue }
        foreach ($rel in @('SteamLibrary', 'Steam', 'Games\SteamLibrary', 'SteamGames')) {
            $roots.Add("${drive}:\$rel")
        }
    }
    for ($i = 0; $i -lt $roots.Count; $i++) {
        $root = [IO.Path]::GetFullPath($roots[$i]).TrimEnd('\')
        if (-not $seen.Add($root)) { continue }
        $candidate = [IO.Path]::Combine($root, 'steamapps\common\Pummel Party')
        if (Test-Path -LiteralPath ([IO.Path]::Combine($candidate, 'PummelParty_Data\Managed\Assembly-CSharp.dll'))) {
            return $candidate
        }
        $vdf = [IO.Path]::Combine($root, 'steamapps\libraryfolders.vdf')
        if (-not (Test-Path -LiteralPath $vdf)) { continue }
        $text = [IO.File]::ReadAllText($vdf, [Text.Encoding]::UTF8)
        foreach ($m in [regex]::Matches($text, '"(?:path|\d+)"\s*"((?:\\.|[^"\\])*)"')) {
            $p = $m.Groups[1].Value.Replace('\\', '\').Replace('\"', '"')
            if ([IO.Path]::IsPathRooted($p)) { $roots.Add($p) }
        }
    }
    return ''
}

if ([string]::IsNullOrWhiteSpace($ManagedDir)) {
    if (-not [string]::IsNullOrWhiteSpace($env:PUMMEL_MANAGED_DIR)) {
        $ManagedDir = $env:PUMMEL_MANAGED_DIR
    } else {
        $detectedGame = Find-PummelPartyGameDir -ExplicitGameDir $GameDir
        if ($detectedGame) {
            $GameDir = $detectedGame
            $ManagedDir = Join-Path $detectedGame 'PummelParty_Data\Managed'
        }
    }
} elseif ([string]::IsNullOrWhiteSpace($GameDir)) {
    $dataDir = Split-Path -Parent $ManagedDir
    if ($dataDir -and (Split-Path -Leaf $dataDir) -eq 'PummelParty_Data') {
        $GameDir = Split-Path -Parent $dataDir
    }
}

if (-not (Test-Path -LiteralPath $csc)) {
    throw "Microsoft .NET Framework 4.x csc.exe not found at $csc"
}
if ([string]::IsNullOrWhiteSpace($ManagedDir) -or -not (Test-Path -LiteralPath (Join-Path $ManagedDir 'Assembly-CSharp.dll'))) {
    throw "Pummel Party Managed directory not found. Pass -ManagedDir '<game>\PummelParty_Data\Managed' or set PUMMEL_PARTY_DIR."
}
if (-not (Test-Path -LiteralPath (Join-Path $bep 'BepInEx.dll')) -or -not (Test-Path -LiteralPath $cecilDll)) {
    throw "Missing BepInEx 5.4.23.3 / Mono.Cecil build dependencies. Run 'powershell -ExecutionPolicy Bypass -File scripts/setup-deps.ps1' first."
}

# 1. Static anti-regression gate on C# sources (always enforced, even in -NoObfuscate debug mode)
$mainSrc = Get-Content (Join-Path $scriptDir 'ItemForge.cs') -Raw -Encoding UTF8
if ($mainSrc -match 'case "trojan_item":[\s\S]{0,1200}GameManager\.rand\.Next') {
    throw '[StaticGate] trojan_item must use ForgeRand, never GameManager.rand.Next'
}
if ($mainSrc -match 'Patch_ItemList_GetRandomItem[\s\S]{0,2000}GameManager\.rand\.NextDouble') {
    throw '[StaticGate] Patch_ItemList_GetRandomItem must use ForgeRand.Value()'
}
if ($mainSrc -notmatch 'if \(ZP\.Net\.NetSystem\.IsServer\)\s*kc\.SpawnKeys') {
    throw '[StaticGate] CoKeyRain kc.SpawnKeys must be guarded by ZP.Net.NetSystem.IsServer'
}
if ($mainSrc -notmatch 'Patch_BoardPlayer_Move[\s\S]{0,1600}ForgeRand\.BeginSeed[\s\S]{0,400}ModifyMoveSteps') {
    throw '[StaticGate] Patch_BoardPlayer_Move must wrap TurnStatusManager.ModifyMoveSteps in deterministic ForgeRand.BeginSeed'
}
if ($mainSrc -notmatch 'typeof\(Patch_BoardPlayer_ChooseDirection\)') {
    throw '[StaticGate] Patch_BoardPlayer_ChooseDirection must be registered in Harmony patchTypes'
}
if ($mainSrc -notmatch 'class ExactDiceSession[\s\S]{0,900}IsLocalInteractiveOwner[\s\S]{0,900}IsLocalPlayer') {
    throw '[StaticGate] ExactDiceSession must guard UI/input with IsLocalPlayer'
}
if ($mainSrc -match 'case "(?:mass_)?skip":[\s\S]{0,700}\.TurnSkip\s*=\s*\(byte\)') {
    throw '[StaticGate] skip/mass_skip must use TurnStatusManager.ApplyTurnSkip, never broken native BoardPlayer.TurnSkip'
}
if ($mainSrc -notmatch 'typeof\(Patch_BoardPlayer_HitDice\)') {
    throw '[StaticGate] Patch_BoardPlayer_HitDice must be registered in Harmony patchTypes'
}
if ($mainSrc -notmatch 'typeof\(Patch_BoardModifier_ModifyAppliedDamage\)') {
    throw '[StaticGate] Patch_BoardModifier_ModifyAppliedDamage must be registered in Harmony patchTypes'
}
if ($mainSrc -notmatch 'typeof\(Patch_BoardPlayer_SetVisible\)') {
    throw '[StaticGate] Patch_BoardPlayer_SetVisible must be registered in Harmony patchTypes'
}
if ($mainSrc -match '\.\s*EquipCactus\(\)' -and ($mainSrc | Select-String -Pattern '\.\s*EquipCactus\(\)' -AllMatches).Matches.Count -gt 1) {
    throw '[StaticGate] Direct EquipCactus() calls must go through NativeAssetVault.SafeEquipCactus to prevent orphan cactus leaks'
}
if ($mainSrc -notmatch 'BoardModifier\.ShouldConsumeItems\(\)') {
    throw '[StaticGate] Custom item cast must respect native BoardModifier.ShouldConsumeItems()'
}
if ($mainSrc -notmatch 'RebuildInventoryUI\(\)') {
    throw '[StaticGate] ApplyRuntimeDefsToItemList must call RebuildInventoryUI() after ItemList.Setup()'
}
if ($mainSrc -match 'TrySafeUnstuck[\s\S]{0,4000}board\.EndInteractionSession\(') {
    throw '[StaticGate] TrySafeUnstuck must never blindly call board.EndInteractionSession(...) which queues phantom ActionMovePlayer'
}
if ($mainSrc -notmatch 'internal static void Cancel\(bool restoreTurn\)[\s\S]{0,1400}SimpleBoardAction\.CloseInventory') {
    throw '[StaticGate] ForgeAimSession.Cancel must queue SimpleBoardAction.CloseInventory in multiplayer'
}
if ($mainSrc -notmatch 'private static IEnumerator CoRestoreTurnOnly[\s\S]{0,1600}CurActionType != BoardActionType\.NoAction') {
    throw '[StaticGate] CoRestoreTurnOnly must wait for active BoardAction/QueuedActionsCount before checking CanRestoreTurnInput'
}
if ($mainSrc -notmatch 'private static IEnumerator CoFinishAiItem[\s\S]{0,1400}CurActionType != BoardActionType\.NoAction') {
    throw '[StaticGate] CoFinishAiItem must wait for active BoardAction/QueuedActionsCount before checking CanRestoreTurnInput'
}
if ($mainSrc -notmatch 'internal static IEnumerator CoRecoverDeadTurnOwner[\s\S]{0,2500}CurActionType != BoardActionType\.NoAction[\s\S]{0,3500}SimpleBoardAction\.RollDiceMovement') {
    throw '[StaticGate] CoRecoverDeadTurnOwner must wait for ActionKillPlayer/StartRespawn and fall back to RollDiceMovement for pre-roll graveyard revives'
}
if ($mainSrc -notmatch 'internal void TrySafeUnstuck[\s\S]{0,8000}BroadcastHostUnstuck') {
    throw '[StaticGate] TrySafeUnstuck must broadcast MSG_HOST_UNSTUCK_SYNC to rescue stuck multiplayer clients'
}
if ($mainSrc -notmatch 'class Patch_BoardPlayer_RevivePlayer[\s\S]{0,1800}prev == BoardPlayerState\.Idle[\s\S]{0,900}BoardPlayerState\.GetTurnInput') {
    throw '[StaticGate] Patch_BoardPlayer_RevivePlayer must heal pre-roll CurPlayer preKillState=Idle -> GetTurnInput'
}
if ($mainSrc -notmatch 'typeof\(Patch_GameBoardController_LoadBoardToRejoinGame\)' -or $mainSrc -notmatch 'typeof\(Patch_GameBoardController_RPCNotifyHostOfSuccessfulReconnect\)') {
    throw '[StaticGate] Reconnect sync patches (LoadBoardToRejoinGame & RPCNotifyHostOfSuccessfulReconnect) must be registered'
}
if ($mainSrc -notmatch 'internal static IEnumerator CoHitchhikePull[\s\S]{0,4500}RestoreTurnControlFull') {
    throw '[StaticGate] CoHitchhikePull must restore GetTurnInput if hitcher/driver/bystander CurPlayer was knocked to Idle'
}
if ($mainSrc -notmatch 'EffectDefenseHelper\.ApplyDefense\(') {
    throw '[StaticGate] ItemForge effects and mines must route through unified EffectDefenseHelper.ApplyDefense'
}
if ($mainSrc -notmatch 'ForgeDecisionTape\.BuildHostPlan\(') {
    throw '[StaticGate] Host cast pipeline must pre-resolve HostExecPlanPacket via ForgeDecisionTape.BuildHostPlan'
}
if ($mainSrc -notmatch 'typeof\(Patch_BoardPlayer_StartRespawn\)') {
    throw '[StaticGate] Patch_BoardPlayer_StartRespawn must be registered to track graveyard respawn coroutines and prevent Step 5 races'
}
if ($mainSrc -notmatch 'internal static void Detonate\([\s\S]{0,2200}EffectDefenseHelper\.ApplyDefense\(') {
    throw '[StaticGate] TrojanItemManager.Detonate must route through unified EffectDefenseHelper.ApplyDefense'
}
if ($mainSrc -notmatch 'private static IEnumerator CoFocus\([\s\S]{0,1400}CurActionType == BoardActionType\.NoAction[\s\S]{0,600}IsRespawning\(') {
    throw '[StaticGate] BoardCameraDirector.CoFocus must not hijack camera during active BoardAction or player death/respawn'
}
if ($mainSrc -match '_gameSpeed\s*=\s*(?:baseScale|GetDefaultBoardTimeScale\s*\()') {
    throw '[StaticGate] _gameSpeed is strictly for F8 sandbox overrides and must never be assigned DoubleTime baseScale (leaks 2x into minigames)'
}
if ($mainSrc -notmatch 'ResolveSandboxTimeScaleOverride\(\s*_sandboxSessionActive,') {
    throw '[StaticGate] ItemForgePlugin.Update must gate Time.timeScale writes via TurnControlState.ResolveSandboxTimeScaleOverride(_sandboxSessionActive, ...)'
}
if ($mainSrc -notmatch 'typeof\(Patch_GameBoardController_DisableBoard\)' -or $mainSrc -notmatch 'typeof\(Patch_GameBoardController_DoActionSimple\)' -or $mainSrc -notmatch 'typeof\(Patch_BoardPlayer_FinishCurrentInteraction\)') {
    throw '[StaticGate] DisableBoard, DoActionSimple, and FinishCurrentInteraction patches must all be registered in patchTypes'
}
if ($mainSrc -notmatch 'BuildTollGateModel\([\s\S]{0,300}AttachToBoardWorld' -or $mainSrc -notmatch 'BuildMineModel\([\s\S]{0,300}AttachToBoardWorld') {
    throw '[StaticGate] BuildTollGateModel and BuildMineModel must attach visuals to BoardPropsRoot so they never leak into minigames'
}
if ($mainSrc -notmatch 'internal static void RestoreTurnStateOnly\((?:(?!internal static void )[\s\S]){0,3500}ui\.ShowBoardControls\(\)') {
    throw '[StaticGate] RestoreTurnStateOnly must restore ui.ShowBoardControls() after ActionSpawnGoal HideBoardControls()'
}
if ($mainSrc -match 'TargetCameraAngle\s*=\s*\d') {
    throw '[StaticGate] Direct hardcoded TargetCameraAngle assignments are forbidden (must route through BoardCameraDirector relative/default helpers for Workshop maps)'
}
if ($mainSrc -notmatch 'class Patch_GameBoardController_DisableBoard[\s\S]{0,900}StopAllCustomSfx\(\)[\s\S]{0,300}ResetAsyncState\(\)[\s\S]{0,300}BoardModesManager\.ClosePrompt\(\)[\s\S]{0,300}SuspendPlayerStatusVisuals') {
    throw '[StaticGate] DisableBoard hook must clean up custom SFX, async state, BoardModes prompts, and PummelAwards player status visuals'
}
if ($mainSrc -notmatch 'ShouldKeepInteractionLeaseWaiting\(') {
    throw '[StaticGate] CoTriggerTileArrival must extend interaction lease while native BoardActions (ActionShellGame/ActionSpawnGoal) run'
}
$boardModesSrc = Get-Content (Join-Path $scriptDir 'ItemForge.BoardModes.cs') -Raw -Encoding UTF8
if ($boardModesSrc -notmatch 'ForgeLandlord_[\s\S]{0,250}AttachToBoardWorld' -or $boardModesSrc -notmatch 'ForgeRoamingShop_[\s\S]{0,250}AttachToBoardWorld') {
    throw '[StaticGate] BoardModes Landlord and RoamingShop visuals must attach to BoardPropsRoot so they never leak into minigames'
}
if ($boardModesSrc -notmatch 'int goldBeforeRent\s*=\s*cur\.Gold') {
    throw '[StaticGate] BoardModesManager must snapshot goldBeforeRent before RemoveGold to prevent Host/Guest buyout desync'
}
if ($boardModesSrc -notmatch 'PromptMode\.WaitingHost' -or $boardModesSrc -notmatch 'HandlePromptOpenFromHost') {
    throw '[StaticGate] BoardModesManager must use Host-authoritative prompt gating (WaitingHost + HandlePromptOpenFromHost)'
}
if ($boardModesSrc -match '_completedTurnEpoch\s*=\s*pkt\.completedTurnEpoch') {
    throw '[StaticGate] BoardModesManager must NEVER overwrite local epoch state with remote Host pkt.completedTurnEpoch (causes cross-map epoch drift)'
}
if ($boardModesSrc -notmatch 'EndTurnGate\.EvaluateEndTurn\(') {
    throw '[StaticGate] BoardModesManager.TryHandleBeforeEndTurn must route through pure-logic BoardModesGateState.EvaluateEndTurn'
}
$netExtSrc = Get-Content (Join-Path $scriptDir 'ItemForge.NetExtensions.cs') -Raw -Encoding UTF8
if ($netExtSrc -notmatch 'Forge\.ApplyRuntimeDefsToItemList\(') {
    throw '[StaticGate] ForgeNetExtensions must sync host item names & descriptions into GameManager.ItemList'
}
Write-Host '[StaticGate] C# netcode & RNG invariants passed.'

# 1.5. Headless pure-logic state machine & synergy matrix unit tests (zero Unity dependency)
$testWorkDir = Join-Path $env:TEMP 'itemforge_unit_tests'
if (Test-Path $testWorkDir) { Remove-Item -Recurse -Force $testWorkDir }
New-Item -ItemType Directory -Path $testWorkDir -Force | Out-Null
$testExe = Join-Path $testWorkDir 'ItemForgeCoreTests.exe'
& $csc /nologo /utf8output /codepage:65001 /target:exe /optimize- "/out:$testExe" (Join-Path $scriptDir 'ItemForge.Core.cs') (Join-Path $scriptDir 'ItemForge.Core.Tests.cs')
if ($LASTEXITCODE -ne 0) { throw "Headless unit test compile failed ($LASTEXITCODE)" }
& $testExe
if ($LASTEXITCODE -ne 0) { throw "Headless unit tests FAILED ($LASTEXITCODE)" }
Remove-Item -Recurse -Force $testWorkDir -ErrorAction SilentlyContinue

# 2. Build ForgeObfuscator tool in temp dir (used for pack-vault in all modes, and IL obfuscation in release mode)
$workDir = Join-Path $env:TEMP 'itemforge_build_work'
if (Test-Path $workDir) { Remove-Item -Recurse -Force $workDir }
New-Item -ItemType Directory -Path $workDir -Force | Out-Null
Copy-Item -Force $cecilDll (Join-Path $workDir 'Mono.Cecil.dll')
$obfExe = Join-Path $workDir 'ForgeObfuscator.exe'
& $csc /nologo /utf8output /codepage:65001 /optimize+ "/r:$(Join-Path $workDir 'Mono.Cecil.dll')" "/out:$obfExe" (Join-Path $scriptDir 'ForgeObfuscator.cs')
if ($LASTEXITCODE -ne 0) { throw "ForgeObfuscator compile failed ($LASTEXITCODE)" }

# 3. Pack encrypted embedded vault (48 default items + 48 default PNGs -> if_vault.bin)
$vaultBin = Join-Path $workDir 'if_vault.bin'
& $obfExe pack-vault $itemsJson $iconsDir $vaultBin
if ($LASTEXITCODE -ne 0) { throw "pack-vault failed ($LASTEXITCODE)" }

# 4. Compile modular C# sources + embedded encrypted vault
$refs = @(
    "$bep\BepInEx.dll",
    "$bep\0Harmony.dll",
    "$ManagedDir\netstandard.dll",
    "$ManagedDir\Assembly-CSharp.dll",
    "$ManagedDir\Assembly-CSharp-firstpass.dll",
    "$ManagedDir\UnityEngine.dll",
    "$ManagedDir\UnityEngine.CoreModule.dll",
    "$ManagedDir\UnityEngine.UI.dll",
    "$ManagedDir\UnityEngine.UIModule.dll",
    "$ManagedDir\UnityEngine.IMGUIModule.dll",
    "$ManagedDir\UnityEngine.PhysicsModule.dll",
    "$ManagedDir\UnityEngine.AudioModule.dll",
    "$ManagedDir\UnityEngine.ImageConversionModule.dll",
    "$ManagedDir\UnityEngine.TextRenderingModule.dll",
    "$ManagedDir\UnityEngine.InputLegacyModule.dll",
    "$ManagedDir\UnityEngine.ParticleSystemModule.dll",
    "$ManagedDir\UnityEngine.AnimationModule.dll",
    "$ManagedDir\Unity.TextMeshPro.dll",
    "$ManagedDir\Newtonsoft.Json.dll",
    "$ManagedDir\Rewired_Core.dll",
    "$ManagedDir\Rewired_Windows.dll"
) | Where-Object { Test-Path $_ } | ForEach-Object { "/r:$_" }

$sources = @(
    (Join-Path $scriptDir 'ItemForge.Core.cs'),
    (Join-Path $scriptDir 'ItemForge.Authority.cs'),
    (Join-Path $scriptDir 'ItemForge.cs'),
    (Join-Path $scriptDir 'ItemForge.NetExtensions.cs'),
    (Join-Path $scriptDir 'ItemForge.BoardModes.cs'),
    (Join-Path $scriptDir 'ItemForge.Models.cs'),
    (Join-Path $scriptDir 'ItemForge.Vault.cs'),
    (Join-Path $scriptDir 'ItemForge.Diagnostics.cs')
)

if ($NoObfuscate) {
    $pdbOut = [IO.Path]::ChangeExtension($outDll, '.pdb')
    & $csc /nologo /utf8output /codepage:65001 /target:library /debug:full /optimize- /define:DEBUG /nowarn:0169,0649,0414,1701 "/resource:$vaultBin,if_vault.bin" "/out:$outDll" $refs $sources
    if ($LASTEXITCODE -ne 0) { throw "csc.exe (debug) failed with exit code $LASTEXITCODE" }
    & (Join-Path $scriptDir 'Verify-ItemForgeContracts.ps1') -ModDllPath $outDll -ManagedDir $ManagedDir -CecilDllPath $cecilDll -SourceDir $scriptDir
    if ($LASTEXITCODE -ne 0) { throw "Verify-ItemForgeContracts failed on debug DLL ($LASTEXITCODE)" }
    Remove-Item -Recurse -Force $workDir -ErrorAction SilentlyContinue
    $fi = Get-Item $outDll
    $hash = (Get-FileHash $outDll -Algorithm SHA256).Hash.ToLower()
    Write-Host "[Build-ItemForge] Built UNOBFUSCATED DEBUG DLL $outDll ($($fi.Length) bytes, SHA256=$hash)"
    if (Test-Path -LiteralPath $pdbOut) {
        Write-Host "[Build-ItemForge] Debug symbols: $pdbOut"
    }
    Write-Host '[Build-ItemForge] Note: Release payload DLL was NOT overwritten (debug mode).'
} else {
    $rawDll = Join-Path $workDir 'ItemForge.raw.dll'
    & $csc /nologo /utf8output /codepage:65001 /target:library /optimize+ /nowarn:0169,0649,0414,1701 "/resource:$vaultBin,if_vault.bin" "/out:$rawDll" $refs $sources
    if ($LASTEXITCODE -ne 0) { throw "csc.exe failed with exit code $LASTEXITCODE" }

    # 5. Layer 1 IL Obfuscation + String Encryption -> ItemForge.dll
    & $obfExe obfuscate $rawDll $outDll $ManagedDir $bep
    if ($LASTEXITCODE -ne 0) { throw "ForgeObfuscator obfuscate failed ($LASTEXITCODE)" }

    # 6. Automated Hardening Verification Gate (zero plaintext QQ/Chinese/PNG headers in final DLL!)
    $dllBytes = [IO.File]::ReadAllBytes($outDll)
    $utf16 = [Text.Encoding]::Unicode.GetString($dllBytes)
    $utf8 = [Text.Encoding]::UTF8.GetString($dllBytes)
    if ($utf16.Contains('903635610') -or $utf8.Contains('903635610')) {
        throw '[HardeningGate] Plaintext QQ group leaked in ItemForge.dll!'
    }
    if ($utf16.Contains('TurnStatusManager') -or $utf8.Contains('TurnStatusManager')) {
        throw '[HardeningGate] Internal symbol TurnStatusManager was not obfuscated!'
    }
    for ($i = 0; $i -lt $dllBytes.Length - 8; $i++) {
        if ($dllBytes[$i] -eq 0x89 -and $dllBytes[$i+1] -eq 0x50 -and $dllBytes[$i+2] -eq 0x4E -and $dllBytes[$i+3] -eq 0x47 -and $dllBytes[$i+4] -eq 0x0D -and $dllBytes[$i+5] -eq 0x0A -and $dllBytes[$i+6] -eq 0x1A -and $dllBytes[$i+7] -eq 0x0A) {
            throw "[HardeningGate] Raw unencrypted PNG header found at offset $i in ItemForge.dll!"
        }
    }
    Write-Host '[HardeningGate] Verified: 0 plaintext QQ/internal-symbols/PNG headers in obfuscated ItemForge.dll!'

    # 7. Automated IL & Harmony Contract Verification Gate on final obfuscated DLL against Assembly-CSharp.dll
    & (Join-Path $scriptDir 'Verify-ItemForgeContracts.ps1') -ModDllPath $outDll -ManagedDir $ManagedDir -CecilDllPath $cecilDll -SourceDir $scriptDir
    if ($LASTEXITCODE -ne 0) { throw "Verify-ItemForgeContracts failed on release DLL ($LASTEXITCODE)" }

    Copy-Item -Force $outDll $payloadDll
    Remove-Item -Recurse -Force $workDir -ErrorAction SilentlyContinue
    $fi = Get-Item $outDll
    $hash = (Get-FileHash $outDll -Algorithm SHA256).Hash.ToLower()
    Write-Host "[Build-ItemForge] Built hardened $outDll ($($fi.Length) bytes, SHA256=$hash) and synced to payload."
}

if ($Deploy) {
    if ([string]::IsNullOrWhiteSpace($GameDir) -or -not (Test-Path -LiteralPath $GameDir)) {
        throw 'Cannot deploy: game directory not resolved. Pass -GameDir "<path to Pummel Party>".'
    }
    $targetPluginDir = Join-Path $GameDir 'BepInEx\plugins\ItemForge'
    if (-not (Test-Path -LiteralPath (Join-Path $GameDir 'BepInEx\core\BepInEx.dll'))) {
        throw "BepInEx is not installed in '$GameDir'. Run ItemForge-Pack\install.bat or install BepInEx 5.4.23.3 x64 first."
    }
    New-Item -ItemType Directory -Path $targetPluginDir -Force | Out-Null
    $targetDll = Join-Path $targetPluginDir 'ItemForge.dll'
    Copy-Item -Force $outDll $targetDll
    if ($NoObfuscate) {
        $srcPdb = [IO.Path]::ChangeExtension($outDll, '.pdb')
        if (Test-Path -LiteralPath $srcPdb) {
            Copy-Item -Force $srcPdb (Join-Path $targetPluginDir 'ItemForge.pdb')
        }
    }
    Write-Host "[Deploy] Deployed to $targetDll"
}
