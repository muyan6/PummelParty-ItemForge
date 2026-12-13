using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace ItemForge
{
    /// <summary>
    /// Layer 2 资产保护引擎：
    /// 1. 内置 48 件默认道具与 48 张 128x128 默认 PNG 经 XOR+SHA256 流加密内嵌在 ItemForge.dll 资源 if_vault.bin 中，
    ///    游戏目录默认不再暴露明文 items.json 与 48 张原图。
    /// 2. 支持解密读取工坊写入的加密差分/全量道具数据 items.ifdat（魔数 IFDT1），同时向后兼容手工放置的 items.json。
    /// </summary>
    internal static class ForgeAssetVault
    {
        private const string VAULT_RESOURCE_NAME = "if_vault.bin";
        private static bool _loaded;
        private static string _embeddedItemsJson = "";
        private static readonly Dictionary<ulong, byte[]> EmbeddedIcons = new Dictionary<ulong, byte[]>();

        private static byte[] DeriveKeyStream(byte[] salt, int length)
        {
            // 分片拼接密钥种子（经 Layer 1 混淆后无明文）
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

        internal static byte[] TransformBytes(byte[] data, byte[] salt)
        {
            byte[] ks = DeriveKeyStream(salt, data.Length);
            byte[] res = new byte[data.Length];
            for (int i = 0; i < data.Length; i++)
                res[i] = (byte)(data[i] ^ ks[i]);
            return res;
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var stream = asm.GetManifestResourceStream(VAULT_RESOURCE_NAME))
                {
                    if (stream == null) return;
                    byte[] raw;
                    using (var ms = new MemoryStream())
                    {
                        stream.CopyTo(ms);
                        raw = ms.ToArray();
                    }
                    if (raw.Length < 24) return;
                    if (raw[0] != (byte)'I' || raw[1] != (byte)'F' || raw[2] != (byte)'V' || raw[3] != (byte)'T')
                        return;

                    byte[] salt = new byte[16];
                    Buffer.BlockCopy(raw, 4, salt, 0, 16);
                    byte[] enc = new byte[raw.Length - 20];
                    Buffer.BlockCopy(raw, 20, enc, 0, enc.Length);
                    byte[] plain = TransformBytes(enc, salt);

                    using (var br = new BinaryReader(new MemoryStream(plain)))
                    {
                        int jsonLen = br.ReadInt32();
                        if (jsonLen > 0 && jsonLen < 4 * 1024 * 1024)
                            _embeddedItemsJson = Encoding.UTF8.GetString(br.ReadBytes(jsonLen));

                        int iconCount = br.ReadInt32();
                        for (int i = 0; i < iconCount && i < 256; i++)
                        {
                            ulong id = br.ReadUInt64();
                            int pngLen = br.ReadInt32();
                            if (pngLen <= 0 || pngLen > 2 * 1024 * 1024) break;
                            EmbeddedIcons[id] = br.ReadBytes(pngLen);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                if (ItemForgePlugin.Log != null)
                    ItemForgePlugin.Log.LogWarning("[ItemForge] 内嵌资产库解包异常: " + e.Message);
            }
        }

        internal static string GetEmbeddedItemsJson()
        {
            EnsureLoaded();
            return _embeddedItemsJson;
        }

        internal static byte[] GetEmbeddedIcon(ulong id)
        {
            EnsureLoaded();
            byte[] png;
            return EmbeddedIcons.TryGetValue(id, out png) ? png : null;
        }

        /// <summary>解密读取工坊写入的加密道具配置 items.ifdat（魔数 IFDT1 + 16 字节盐 + XOR-SHA256 密文）</summary>
        internal static string TryReadEncryptedItemsFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length < 22) return null;
            if (raw[0] != (byte)'I' || raw[1] != (byte)'F' || raw[2] != (byte)'D' || raw[3] != (byte)'T' || raw[4] != (byte)'1')
                return null;
            byte[] salt = new byte[16];
            Buffer.BlockCopy(raw, 5, salt, 0, 16);
            byte[] enc = new byte[raw.Length - 21];
            Buffer.BlockCopy(raw, 21, enc, 0, enc.Length);
            byte[] plain = TransformBytes(enc, salt);
            return Encoding.UTF8.GetString(plain);
        }
    }

    /// <summary>
    /// Layer 1 运行时字符串解密池（由 ForgeObfuscator 将所有 ldstr 改写为对 D(int) 的调用）
    /// </summary>
    internal static class ForgeStringVault
    {
        private static string[] _cache;
        private static readonly object _lock = new object();

        internal static string D(int idx)
        {
            var arr = _cache;
            if (arr == null)
            {
                lock (_lock)
                {
                    if (_cache == null)
                        _cache = LoadTable();
                    arr = _cache;
                }
            }
            if (arr == null || idx < 0 || idx >= arr.Length) return "";
            return arr[idx] ?? "";
        }

        private static string[] LoadTable()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var stream = asm.GetManifestResourceStream("if_s.bin"))
                {
                    if (stream == null) return new string[0];
                    byte[] raw;
                    using (var ms = new MemoryStream())
                    {
                        stream.CopyTo(ms);
                        raw = ms.ToArray();
                    }
                    if (raw.Length < 24 || raw[0] != (byte)'I' || raw[1] != (byte)'F' || raw[2] != (byte)'S' || raw[3] != (byte)'1')
                        return new string[0];
                    byte[] salt = new byte[16];
                    Buffer.BlockCopy(raw, 4, salt, 0, 16);
                    byte[] enc = new byte[raw.Length - 20];
                    Buffer.BlockCopy(raw, 20, enc, 0, enc.Length);
                    byte[] plain = ForgeAssetVault.TransformBytes(enc, salt);
                    using (var br = new BinaryReader(new MemoryStream(plain)))
                    {
                        int count = br.ReadInt32();
                        if (count <= 0 || count > 100000) return new string[0];
                        var list = new string[count];
                        for (int i = 0; i < count; i++)
                        {
                            int len = br.ReadInt32();
                            if (len < 0 || len > 1024 * 1024) break;
                            list[i] = len == 0 ? "" : Encoding.UTF8.GetString(br.ReadBytes(len));
                        }
                        return list;
                    }
                }
            }
            catch
            {
                return new string[0];
            }
        }
    }
}
