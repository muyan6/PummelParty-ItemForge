using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

/// <summary>
/// ItemForge Layer 1 & Layer 2 构建工具（基于 Mono.Cecil，零第三方外挂壳误报，100% 兼容 Unity Mono + Harmony + Newtonsoft.Json）：
/// - mode "pack-vault": 把 48 件 items.json + 48 张 icons/*.png 加密打包为 if_vault.bin 供 csc /resource 内嵌
/// - mode "obfuscate":  对编译后的 .NET DLL/EXE 执行：
///     1) 全量 IL 字符串加密（ldstr -> _0xS._0(id) + 加密内嵌资源 if_s.bin）
///     2) 内部类/方法/字段/形参符号混淆（严格白名单保护 Unity MonoBehaviour、BepInPlugin、Harmony Prefix/Postfix 形参、JSON DTO 字段）
/// </summary>
class ForgeObfuscator
{
    private static byte[] DeriveKeyStream(byte[] salt, int length)
    {
        byte[] k1 = new byte[] { 0x49, 0x46, 0x56, 0x31, 0x9A, 0x3C, 0x7E, 0x51 };
        byte[] k2 = new byte[] { 0xB2, 0x68, 0x1D, 0xE4, 0x55, 0x8F, 0x20, 0xC9 };
        byte[] seed = new byte[k1.Length + k2.Length + salt.Length];
        Buffer.BlockCopy(k1, 0, seed, 0, k1.Length);
        Buffer.BlockCopy(salt, 0, seed, k1.Length, salt.Length);
        Buffer.BlockCopy(k2, 0, seed, k1.Length + salt.Length, k2.Length);

        byte[] output = new byte[length];
        int offset = 0;
        uint counter = 0;
        using (var sha = SHA256.Create())
        {
            byte[] blockInput = new byte[seed.Length + 4];
            Buffer.BlockCopy(seed, 0, blockInput, 0, seed.Length);
            while (offset < length)
            {
                blockInput[seed.Length] = (byte)(counter & 0xFF);
                blockInput[seed.Length + 1] = (byte)((counter >> 8) & 0xFF);
                blockInput[seed.Length + 2] = (byte)((counter >> 16) & 0xFF);
                blockInput[seed.Length + 3] = (byte)((counter >> 24) & 0xFF);
                byte[] hash = sha.ComputeHash(blockInput);
                int take = Math.Min(hash.Length, length - offset);
                Buffer.BlockCopy(hash, 0, output, offset, take);
                offset += take;
                counter++;
            }
        }
        return output;
    }

    private static byte[] XorTransform(byte[] data, byte[] salt)
    {
        byte[] ks = DeriveKeyStream(salt, data.Length);
        byte[] res = new byte[data.Length];
        for (int i = 0; i < data.Length; i++)
            res[i] = (byte)(data[i] ^ ks[i]);
        return res;
    }

    private static void PackVault(string itemsJsonPath, string iconsDir, string outVaultPath)
    {
        byte[] jsonBytes = File.ReadAllBytes(itemsJsonPath);
        var pngFiles = Directory.GetFiles(iconsDir, "*.png")
            .Select(p => new { Path = p, Stem = Path.GetFileNameWithoutExtension(p) })
            .Where(x => { ulong tmp; return ulong.TryParse(x.Stem, out tmp); })
            .OrderBy(x => ulong.Parse(x.Stem))
            .ToList();

        byte[] plain;
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write(jsonBytes.Length);
            bw.Write(jsonBytes);
            bw.Write(pngFiles.Count);
            foreach (var f in pngFiles)
            {
                ulong id = ulong.Parse(f.Stem);
                byte[] bytes = File.ReadAllBytes(f.Path);
                bw.Write(id);
                bw.Write(bytes.Length);
                bw.Write(bytes);
            }
            plain = ms.ToArray();
        }

        byte[] salt = new byte[16];
        using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(salt);
        byte[] enc = XorTransform(plain, salt);

        using (var fs = File.Create(outVaultPath))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((byte)'I');
            bw.Write((byte)'F');
            bw.Write((byte)'V');
            bw.Write((byte)'T');
            bw.Write(salt);
            bw.Write(enc);
        }
        Console.WriteLine("[ForgeObfuscator] Packed encrypted vault: " + pngFiles.Count + " icons + items.json -> " + outVaultPath + " (" + new FileInfo(outVaultPath).Length + " bytes)");
    }

    // 严格保护 JSON DTO（Newtonsoft.Json 依赖字段名）与 Unity/BepInEx 宿主类
    private static readonly HashSet<string> PreservedTypeNames = new HashSet<string>
    {
        "ItemForgePlugin",
        "ForgeItem",
        "AutoDestroyMaterial",
        "ForgeConfig",
        "ForgeDef",
        "ForgeEffectStep",
        "StatusSaveRecord",
        "MineSaveRecord",
        "TollSaveRecord",
        "TrojanSaveRecord",
        "LandlordTileRecord",
        "RoamingShopStockRecord",
        "RoamingShopSaveRecord",
        "BoardModesSyncPacket",
        "BoardModesPromptOpenPacket",
        "HostExecPlanPacket",
        "ShopBuyVisualPacket",
        "CompanionTurnSnapshot",
        "CompanionSaveStore",
        "IconManifest",
        "Program",
        "StudioMainForm",
    };

    private static readonly HashSet<string> UnityMagicMethods = new HashSet<string>
    {
        "Awake", "Start", "Update", "FixedUpdate", "LateUpdate",
        "OnGUI", "OnDestroy", "OnEnable", "OnDisable", "OnApplicationQuit",
        "Prefix", "Postfix", "Transpiler", "Finalizer", "Prepare", "TargetMethod", "TargetMethods",
        "Main", "Dispose"
    };

    private static bool IsHarmonyPatchType(TypeDefinition t)
    {
        return t.CustomAttributes.Any(a => a.AttributeType.Name.Contains("HarmonyPatch"));
    }

    private static bool IsUnityOrPluginType(TypeDefinition t)
    {
        if (t.CustomAttributes.Any(a => a.AttributeType.Name.Contains("BepInPlugin"))) return true;
        var bt = t.BaseType;
        while (bt != null)
        {
            if (bt.Name == "BaseUnityPlugin" || bt.Name == "MonoBehaviour" || bt.Name == "ScriptableObject" || bt.Name == "Item" || bt.Name == "Form")
                return true;
            try
            {
                var resolved = bt.Resolve();
                bt = resolved != null ? resolved.BaseType : null;
            }
            catch { break; }
        }
        return false;
    }

    private static bool IsCompilerGenerated(ICustomAttributeProvider provider, string name)
    {
        if (!string.IsNullOrEmpty(name) && (name.Contains("<") || name.Contains(">") || name.StartsWith("$")))
            return true;
        return provider.CustomAttributes.Any(a => a.AttributeType.Name == "CompilerGeneratedAttribute");
    }

    private static void ObfuscateAssembly(string inputPath, string outputPath, string managedDir, string bepDir)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(inputPath)));
        if (!string.IsNullOrEmpty(managedDir) && Directory.Exists(managedDir)) resolver.AddSearchDirectory(managedDir);
        if (!string.IsNullOrEmpty(bepDir) && Directory.Exists(bepDir)) resolver.AddSearchDirectory(bepDir);

        var readerParams = new ReaderParameters { AssemblyResolver = resolver, ReadWrite = false };
        var asm = AssemblyDefinition.ReadAssembly(inputPath, readerParams);
        var module = asm.MainModule;

        // 1. 收集并加密全部 ldstr 字符串常量
        var strings = new List<string>();
        var stringIndex = new Dictionary<string, int>();
        var ldstrSites = new List<Tuple<MethodDefinition, Instruction, int>>();

        var allTypes = new List<TypeDefinition>();
        Action<TypeDefinition> collectTypes = null;
        collectTypes = (td) =>
        {
            if (td.Name == "<Module>") return;
            allTypes.Add(td);
            foreach (var nt in td.NestedTypes) collectTypes(nt);
        };
        foreach (var td in module.Types) collectTypes(td);

        // 跳过 ForgeStringVault 自身（若有）
        foreach (var td in allTypes)
        {
            if (td.Name == "ForgeStringVault") continue;
            foreach (var m in td.Methods)
            {
                if (!m.HasBody) continue;
                var insList = m.Body.Instructions;
                for (int i = 0; i < insList.Count; i++)
                {
                    var ins = insList[i];
                    if (ins.OpCode == OpCodes.Ldstr && ins.Operand is string)
                    {
                        string val = (string)ins.Operand;
                        if (string.IsNullOrEmpty(val)) continue;
                        int idx;
                        if (!stringIndex.TryGetValue(val, out idx))
                        {
                            idx = strings.Count;
                            strings.Add(val);
                            stringIndex[val] = idx;
                        }
                        ldstrSites.Add(Tuple.Create(m, ins, idx));
                    }
                }
            }
        }

        // 查找程序集内预置的运行时解密入口 ForgeStringVault.D(int)
        var vaultType = allTypes.FirstOrDefault(t => t.Name == "ForgeStringVault");
        var decryptMethod = vaultType != null ? vaultType.Methods.FirstOrDefault(m => m.Name == "D" && m.Parameters.Count == 1) : null;

        int encryptedStrings = 0;
        if (decryptMethod != null && strings.Count > 0)
        {
            // 打包加密字符串表 if_s.bin
            byte[] plainBuf;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(strings.Count);
                for (int i = 0; i < strings.Count; i++)
                {
                    byte[] u8 = Encoding.UTF8.GetBytes(strings[i]);
                    bw.Write(u8.Length);
                    bw.Write(u8);
                }
                plainBuf = ms.ToArray();
            }
            byte[] salt = new byte[16];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(salt);
            byte[] encBuf = XorTransform(plainBuf, salt);
            byte[] resBytes;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((byte)'I');
                bw.Write((byte)'F');
                bw.Write((byte)'S');
                bw.Write((byte)'1');
                bw.Write(salt);
                bw.Write(encBuf);
                resBytes = ms.ToArray();
            }

            // 移除同名旧资源并嵌入新资源
            var existingRes = module.Resources.FirstOrDefault(r => r.Name == "if_s.bin");
            if (existingRes != null) module.Resources.Remove(existingRes);
            module.Resources.Add(new EmbeddedResource("if_s.bin", ManifestResourceAttributes.Private, resBytes));

            // 替换所有 ldstr 为 ldc.i4 <idx> + call ForgeStringVault.D(int)
            var byMethod = ldstrSites.GroupBy(x => x.Item1);
            foreach (var grp in byMethod)
            {
                var m = grp.Key;
                var il = m.Body.GetILProcessor();
                foreach (var site in grp)
                {
                    var ins = site.Item2;
                    int idx = site.Item3;
                    // 保持原指令对象作为跳转目标，原位改为 ldc.i4，紧后插入 call D
                    ins.OpCode = OpCodes.Ldc_I4;
                    ins.Operand = idx;
                    var callIns = il.Create(OpCodes.Call, decryptMethod);
                    il.InsertAfter(ins, callIns);
                    encryptedStrings++;
                }
                // 自动扩展短分支指令 (br.s -> br) 防止插入指令导致偏移超 127 字节
                ExpandShortBranches(m.Body);
            }
        }

        // 2. 符号混淆：重命名非白名单内部类型、非虚方法、非 DTO 字段、非 Harmony 形参
        int seq = 0x1040;
        Func<string> nextSym = () =>
        {
            seq += 7;
            return "_0x" + seq.ToString("X4");
        };

        int renamedTypes = 0, renamedMethods = 0, renamedFields = 0;

        foreach (var td in allTypes)
        {
            bool preserveType = PreservedTypeNames.Contains(td.Name) || IsUnityOrPluginType(td) || IsCompilerGenerated(td, td.Name);
            bool isHarmony = IsHarmonyPatchType(td);
            bool isDto = PreservedTypeNames.Contains(td.Name) && !IsUnityOrPluginType(td);
            bool isEnum = td.IsEnum;

            // 重命名类型自身（HarmonyPatch 类名也可安全混淆，只要其 Attribute 与 Prefix/Postfix 方法名及参数名保持不变！）
            if (!preserveType && !td.IsPublic && !isEnum)
            {
                td.Name = nextSym();
                renamedTypes++;
            }

            // 重命名字段（保护枚举值、JSON DTO 字段、MonoBehaviour 序列化字段）
            if (!isEnum && !isDto && !IsUnityOrPluginType(td))
            {
                foreach (var f in td.Fields)
                {
                    if (f.IsSpecialName || f.IsRuntimeSpecialName || IsCompilerGenerated(f, f.Name)) continue;
                    // 保留与原版反射字段不冲突的内部字段混淆
                    f.Name = nextSym();
                    renamedFields++;
                }
            }

            // 重命名方法（保护虚方法、接口实现、构造、Unity 生命周期、Harmony Prefix/Postfix、编译器生成）
            foreach (var m in td.Methods)
            {
                if (m.IsConstructor || m.IsVirtual || m.IsAbstract || m.IsSpecialName || m.IsRuntimeSpecialName || m.HasOverrides)
                    continue;
                if (UnityMagicMethods.Contains(m.Name) || IsCompilerGenerated(m, m.Name))
                    continue;
                if (td.Name == "ItemForgePlugin" && m.IsPublic) continue;

                // 非 Harmony 补丁方法：连方法名和形参名一起混淆
                if (!isHarmony)
                {
                    m.Name = nextSym();
                    renamedMethods++;
                    foreach (var p in m.Parameters)
                        p.Name = nextSym();
                }
            }
        }

        asm.Write(outputPath);
        Console.WriteLine("[ForgeObfuscator] Obfuscated " + Path.GetFileName(outputPath)
            + " | EncryptedStrings=" + encryptedStrings + " (" + strings.Count + " unique)"
            + " | RenamedTypes=" + renamedTypes + " Methods=" + renamedMethods + " Fields=" + renamedFields);
    }

    private static void ExpandShortBranches(MethodBody body)
    {
        foreach (var ins in body.Instructions)
        {
            if (ins.OpCode == OpCodes.Br_S) ins.OpCode = OpCodes.Br;
            else if (ins.OpCode == OpCodes.Brfalse_S) ins.OpCode = OpCodes.Brfalse;
            else if (ins.OpCode == OpCodes.Brtrue_S) ins.OpCode = OpCodes.Brtrue;
            else if (ins.OpCode == OpCodes.Beq_S) ins.OpCode = OpCodes.Beq;
            else if (ins.OpCode == OpCodes.Bge_S) ins.OpCode = OpCodes.Bge;
            else if (ins.OpCode == OpCodes.Bgt_S) ins.OpCode = OpCodes.Bgt;
            else if (ins.OpCode == OpCodes.Ble_S) ins.OpCode = OpCodes.Ble;
            else if (ins.OpCode == OpCodes.Blt_S) ins.OpCode = OpCodes.Blt;
            else if (ins.OpCode == OpCodes.Bne_Un_S) ins.OpCode = OpCodes.Bne_Un;
            else if (ins.OpCode == OpCodes.Bge_Un_S) ins.OpCode = OpCodes.Bge_Un;
            else if (ins.OpCode == OpCodes.Bgt_Un_S) ins.OpCode = OpCodes.Bgt_Un;
            else if (ins.OpCode == OpCodes.Ble_Un_S) ins.OpCode = OpCodes.Ble_Un;
            else if (ins.OpCode == OpCodes.Blt_Un_S) ins.OpCode = OpCodes.Blt_Un;
            else if (ins.OpCode == OpCodes.Leave_S) ins.OpCode = OpCodes.Leave;
        }
    }

    static int Main(string[] args)
    {
        try
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("Usage: ForgeObfuscator pack-vault <itemsJson> <iconsDir> <outVault> | obfuscate <inDll> <outDll> <managedDir> [bepDir]");
                return 2;
            }
            if (args[0] == "pack-vault")
            {
                PackVault(args[1], args[2], args[3]);
                return 0;
            }
            if (args[0] == "obfuscate")
            {
                ObfuscateAssembly(args[1], args[2], args[3], args.Length > 4 ? args[4] : "");
                return 0;
            }
            Console.Error.WriteLine("Unknown mode: " + args[0]);
            return 2;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("[ForgeObfuscator] ERROR: " + e);
            return 1;
        }
    }
}
