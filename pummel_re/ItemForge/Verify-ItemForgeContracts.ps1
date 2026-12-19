[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $ModDllPath,
    [Parameter(Mandatory = $true)]
    [string] $ManagedDir,
    [Parameter(Mandatory = $true)]
    [string] $CecilDllPath,
    [Parameter(Mandatory = $true)]
    [string] $SourceDir
)

$ErrorActionPreference = 'Stop'

$gameDll = Join-Path $ManagedDir 'Assembly-CSharp.dll'
if (-not (Test-Path -LiteralPath $ModDllPath)) { throw "[ContractGate] Mod DLL not found: $ModDllPath" }
if (-not (Test-Path -LiteralPath $gameDll)) { throw "[ContractGate] Game DLL not found: $gameDll" }
if (-not (Test-Path -LiteralPath $CecilDllPath)) { throw "[ContractGate] Mono.Cecil.dll not found: $CecilDllPath" }

Add-Type -Path $CecilDllPath

$gameAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($gameDll)
$modAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($ModDllPath)

try {
    $gameTypes = @{}
    foreach ($t in $gameAsm.MainModule.Types) {
        $gameTypes[$t.FullName] = $t
        if (-not $gameTypes.ContainsKey($t.Name)) { $gameTypes[$t.Name] = $t }
        foreach ($nt in $t.NestedTypes) {
            $gameTypes[$nt.FullName] = $nt
        }
    }

    $errors = [Collections.Generic.List[string]]::new()

    # 1. Inspect EVERY [HarmonyPatch] type in the ACTUAL built DLL (including post-obfuscation!)
    $builtPatchTypes = [Collections.Generic.List[Mono.Cecil.TypeDefinition]]::new()
    foreach ($td in $modAsm.MainModule.Types) {
        $ha = $td.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'HarmonyPatch' } | Select-Object -First 1
        if (-not $ha) { continue }
        $builtPatchTypes.Add($td)

        $targetTypeRef = $null
        $targetMethodName = $null
        $argTypes = $null
        foreach ($ca in $ha.ConstructorArguments) {
            if ($ca.Type.FullName -eq 'System.Type') {
                $targetTypeRef = $ca.Value
            } elseif ($ca.Type.FullName -eq 'System.String') {
                $targetMethodName = [string]$ca.Value
            } elseif ($ca.Type.FullName -eq 'System.Type[]') {
                $argTypes = @($ca.Value | ForEach-Object { $_.Value.FullName })
            }
        }

        if (-not $targetTypeRef -or [string]::IsNullOrWhiteSpace($targetMethodName)) {
            $errors.Add("HarmonyPatch type '$($td.FullName)' missing target type or method name.")
            continue
        }

        $gt = $gameTypes[$targetTypeRef.FullName]
        if (-not $gt) {
            $errors.Add("HarmonyPatch '$($td.Name)' targets unknown type '$($targetTypeRef.FullName)'.")
            continue
        }

        $candidates = @($gt.Methods | Where-Object { $_.Name -eq $targetMethodName })
        if ($argTypes) {
            $candidates = @($candidates | Where-Object {
                $ps = @($_.Parameters | ForEach-Object { $_.ParameterType.FullName })
                if ($ps.Count -ne $argTypes.Count) { return $false }
                for ($k = 0; $k -lt $ps.Count; $k++) {
                    if ($ps[$k] -ne $argTypes[$k]) { return $false }
                }
                return $true
            })
        }

        if ($candidates.Count -ne 1) {
            $errors.Add("HarmonyPatch '$($td.Name)' -> '$($gt.FullName).$targetMethodName' matched $($candidates.Count) overloads (expected exactly 1).")
            continue
        }

        $targetMethod = $candidates[0]
        $patchMethods = @($td.Methods | Where-Object { $_.Name -in @('Prefix', 'Postfix', 'Transpiler', 'Finalizer') })
        if ($patchMethods.Count -eq 0) {
            $errors.Add("HarmonyPatch '$($td.Name)' -> '$($gt.FullName).$targetMethodName' defines no Prefix/Postfix/Transpiler/Finalizer (check obfuscator whitelist).")
            continue
        }

        foreach ($pm in $patchMethods) {
            if ($pm.Name -eq 'Transpiler') { continue }
            foreach ($p in $pm.Parameters) {
                $pn = $p.Name
                if ($pn -in @('__instance', '__result', '__state', '__args', '__originalMethod', '__runOriginal') -or $pn.StartsWith('___')) {
                    if ($pn -eq '__instance' -and $targetMethod.IsStatic) {
                        $errors.Add("HarmonyPatch '$($td.Name).$($pm.Name)' declares __instance for static method '$($gt.Name).$($targetMethod.Name)'.")
                    }
                    if ($pn -eq '__result' -and $targetMethod.ReturnType.FullName -eq 'System.Void') {
                        $errors.Add("HarmonyPatch '$($td.Name).$($pm.Name)' declares __result for void method '$($gt.Name).$($targetMethod.Name)'.")
                    }
                    continue
                }
                $tp = $targetMethod.Parameters | Where-Object { $_.Name -eq $pn } | Select-Object -First 1
                if (-not $tp) {
                    $actualNames = ($targetMethod.Parameters | ForEach-Object { $_.Name }) -join ', '
                    $errors.Add("HarmonyPatch '$($td.Name).$($pm.Name)' -> '$($gt.Name).$($targetMethod.Name)': param '$pn' NOT FOUND (actual params: $actualNames).")
                    continue
                }
                $pBase = $p.ParameterType.FullName.TrimEnd('&')
                $tBase = $tp.ParameterType.FullName.TrimEnd('&')
                if ($pBase -ne $tBase) {
                    $errors.Add("HarmonyPatch '$($td.Name).$($pm.Name)' -> '$($gt.Name).$($targetMethod.Name)': param '$pn' type mismatch ($($p.ParameterType.FullName) vs $($tp.ParameterType.FullName)).")
                }
            }
        }
    }

    # 2. Verify every [HarmonyPatch] class declared in source is registered in ItemForgePlugin.Awake patchTypes
    $mainSrcPath = Join-Path $SourceDir 'ItemForge.cs'
    $mainSrc = Get-Content -LiteralPath $mainSrcPath -Raw -Encoding UTF8
    $declaredPatches = [Collections.Generic.HashSet[string]]::new()
    foreach ($m in [regex]::Matches($mainSrc, '\[HarmonyPatch\([^\r\n]+\)\]\s*internal static class\s+([A-Za-z0-9_]+)')) {
        [void]$declaredPatches.Add($m.Groups[1].Value)
    }
    $registeredPatches = [Collections.Generic.HashSet[string]]::new()
    if ($mainSrc -match 'var patchTypes = new Type\[\]\s*\{([\s\S]*?)\};') {
        foreach ($m in [regex]::Matches($Matches[1], 'typeof\(([A-Za-z0-9_]+)\)')) {
            [void]$registeredPatches.Add($m.Groups[1].Value)
        }
    }
    foreach ($dp in $declaredPatches) {
        if (-not $registeredPatches.Contains($dp)) {
            $errors.Add("Declared HarmonyPatch class '$dp' is NOT registered in ItemForgePlugin.Awake patchTypes.")
        }
    }
    foreach ($rp in $registeredPatches) {
        if (-not $declaredPatches.Contains($rp)) {
            $errors.Add("Registered patchTypes entry '$rp' has no matching [HarmonyPatch] class.")
        }
    }
    if ($builtPatchTypes.Count -ne $declaredPatches.Count) {
        $errors.Add("Built DLL has $($builtPatchTypes.Count) [HarmonyPatch] classes, but source declares $($declaredPatches.Count).")
    }

    # 3. Verify EVERY AccessTools / Type.GetField|GetMethod|GetProperty lookup against Assembly-CSharp.dll
    $csFiles = Get-ChildItem -LiteralPath $SourceDir -Filter 'ItemForge*.cs'
    foreach ($f in $csFiles) {
        $lines = (Get-Content -LiteralPath $f.FullName -Raw -Encoding UTF8) -split "`r?`n"
        for ($i = 0; $i -lt $lines.Length; $i++) {
            $line = $lines[$i]
            foreach ($m in [regex]::Matches($line, 'AccessTools\.(Field|Method|Property)\(typeof\(([^)]+)\),\s*"([^"]+)"')) {
                $kind = $m.Groups[1].Value
                $tn = $m.Groups[2].Value.Trim()
                $mem = $m.Groups[3].Value
                $gt = $gameTypes[$tn]
                if (-not $gt) { continue }
                $ok = $false
                $cur = $gt
                while ($cur -and -not $ok) {
                    if ($kind -eq 'Field') { $ok = ($cur.Fields | Where-Object { $_.Name -eq $mem }).Count -gt 0 }
                    elseif ($kind -eq 'Method') { $ok = ($cur.Methods | Where-Object { $_.Name -eq $mem }).Count -gt 0 }
                    elseif ($kind -eq 'Property') { $ok = ($cur.Properties | Where-Object { $_.Name -eq $mem }).Count -gt 0 }
                    $bt = $cur.BaseType
                    $cur = if ($bt -and $gameTypes.ContainsKey($bt.FullName)) { $gameTypes[$bt.FullName] } elseif ($bt -and $gameTypes.ContainsKey($bt.Name)) { $gameTypes[$bt.Name] } else { $null }
                }
                if (-not $ok) {
                    $errors.Add("Reflection miss at $($f.Name):$($i+1): AccessTools.$kind($tn, `"$mem`") not found in Assembly-CSharp.dll.")
                }
            }
            foreach ($m in [regex]::Matches($line, 'typeof\(([^)]+)\)\.(GetField|GetMethod|GetProperty)\("([^"]+)"')) {
                $tn = $m.Groups[1].Value.Trim()
                $kind = $m.Groups[2].Value
                $mem = $m.Groups[3].Value
                $gt = $gameTypes[$tn]
                if (-not $gt) { continue }
                $ok = $false
                $cur = $gt
                while ($cur -and -not $ok) {
                    if ($kind -eq 'GetField') { $ok = ($cur.Fields | Where-Object { $_.Name -eq $mem }).Count -gt 0 }
                    elseif ($kind -eq 'GetMethod') { $ok = ($cur.Methods | Where-Object { $_.Name -eq $mem }).Count -gt 0 }
                    elseif ($kind -eq 'GetProperty') { $ok = ($cur.Properties | Where-Object { $_.Name -eq $mem }).Count -gt 0 }
                    $bt = $cur.BaseType
                    $cur = if ($bt -and $gameTypes.ContainsKey($bt.FullName)) { $gameTypes[$bt.FullName] } elseif ($bt -and $gameTypes.ContainsKey($bt.Name)) { $gameTypes[$bt.Name] } else { $null }
                }
                if (-not $ok) {
                    $errors.Add("Reflection miss at $($f.Name):$($i+1): typeof($tn).$kind(`"$mem`") not found in Assembly-CSharp.dll.")
                }
            }
        }
    }

    # 4. Verify all JsonConvert DTO types in ItemForge*.cs are preserved in ForgeObfuscator.cs
    $obfPath = Join-Path $SourceDir 'ForgeObfuscator.cs'
    if (Test-Path -LiteralPath $obfPath) {
        $obfSrc = Get-Content -LiteralPath $obfPath -Raw -Encoding UTF8
        $preserved = [Collections.Generic.HashSet[string]]::new()
        if ($obfSrc -match 'PreservedTypeNames = new HashSet<string>\s*\{([\s\S]*?)\};') {
            foreach ($m in [regex]::Matches($Matches[1], '"([A-Za-z0-9_]+)"')) {
                [void]$preserved.Add($m.Groups[1].Value)
            }
        }
        foreach ($f in $csFiles) {
            $txt = Get-Content -LiteralPath $f.FullName -Raw -Encoding UTF8
            foreach ($m in [regex]::Matches($txt, 'JsonConvert\.DeserializeObject<(?:List<)?([A-Za-z0-9_]+)>?>')) {
                $dto = $m.Groups[1].Value
                if (-not $preserved.Contains($dto)) {
                    $errors.Add("JSON DTO '$dto' deserialized in $($f.Name) is missing from ForgeObfuscator.PreservedTypeNames.")
                }
            }
        }
    }

    # 5. Anti-regression guards
    if ($mainSrc -match '!\s*[A-Za-z0-9_]+\.IsRollingDice') {
        $errors.Add("Inverted '!<player>.IsRollingDice' check found in ItemForge.cs (native BoardPlayer.RollDice sets isRollingDice=true at turn start until HitDice!).")
    }
    if ($mainSrc -match 'GameManager\.GetItemFromItemIndex\(') {
        $errors.Add("Direct GameManager.GetItemFromItemIndex() call found in ItemForge.cs (no bounds check in game DLL; use ItemForgePlugin.SafeGetItemDetails).")
    }

    # 6. Verify EVERY TurnControlState.STATE_* constant in ItemForge.Core.cs matches BoardPlayerState in Assembly-CSharp.dll
    $corePath = Join-Path $SourceDir 'ItemForge.Core.cs'
    $bpStateType = $gameTypes['BoardPlayerState']
    if ((Test-Path -LiteralPath $corePath) -and $bpStateType) {
        $bpStateMap = @{}
        foreach ($f in $bpStateType.Fields) {
            if ($f.HasConstant) { $bpStateMap[$f.Name] = [int]$f.Constant }
        }
        $constToEnum = @{
            'STATE_IDLE'                      = 'Idle'
            'STATE_GET_TURN_INPUT'            = 'GetTurnInput'
            'STATE_MOVING'                    = 'Moving'
            'STATE_WAITING_INTERSECTION'      = 'WaitingIntersection'
            'STATE_MOVE_OFFSET'               = 'MoveOffset'
            'STATE_MOVE_ARC'                  = 'MoveArc'
            'STATE_VIEWING_MAP'               = 'ViewingMap'
            'STATE_ITEM_EQUIPPED'             = 'ItemEquipped'
            'STATE_ITEM_USING'                = 'ItemUsing'
            'STATE_MAKING_INTERACTION_CHOICE' = 'MakingInteractionChoice'
            'STATE_INTERACTING'               = 'Interacting'
            'STATE_COMPLETED_INTERACTION'     = 'CompletedInteraction'
            'STATE_COMPLETED_DIRECTION'       = 'CompletedDirectionChoice'
            'STATE_DYING'                     = 'Dying'
            'STATE_DEAD'                      = 'Dead'
            'STATE_INVENTORY_OPEN'            = 'InventoryOpen'
            'STATE_RAGDOLLING'                = 'Ragdolling'
            'STATE_MOVE_TELEPORT'             = 'MoveTeleport'
            'STATE_MOVE_JUMP'                 = 'MoveJump'
        }
        $coreSrc = Get-Content -LiteralPath $corePath -Raw -Encoding UTF8
        foreach ($kv in $constToEnum.GetEnumerator()) {
            $cName = $kv.Key
            $eName = $kv.Value
            if (-not $bpStateMap.ContainsKey($eName)) {
                $errors.Add("BoardPlayerState.$eName missing in Assembly-CSharp.dll.")
                continue
            }
            if ($coreSrc -match "internal const int $cName\s*=\s*(\d+)\s*;") {
                $actualVal = [int]$Matches[1]
                $expectedVal = $bpStateMap[$eName]
                if ($actualVal -ne $expectedVal) {
                    $errors.Add("ItemForge.Core.cs $cName = $actualVal does NOT match Assembly-CSharp BoardPlayerState.$eName = $expectedVal.")
                }
            } else {
                $errors.Add("ItemForge.Core.cs missing expected constant '$cName' for BoardPlayerState.$eName.")
            }
        }
    }

    if ($errors.Count -gt 0) {
        Write-Error ("`n[ContractGate] FAILED with $($errors.Count) error(s):`n - " + ($errors -join "`n - "))
        exit 1
    }

    Write-Host "[ContractGate] PASSED: $($builtPatchTypes.Count) Harmony patches (all exact param/type matches & registered), all reflection lookups, BoardPlayerState enum constants, JSON DTO preservation, and IsRollingDice invariants verified against Assembly-CSharp.dll."
}
finally {
    $gameAsm.Dispose()
    $modAsm.Dispose()
}
