using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

namespace ItemForge
{
    /// <summary>
    /// R-07: 共享 3D 材质缓存池（按 Color32 + emissive 复用 Material，避免长局反复 new Material 导致显存/内存缓慢累积）
    /// </summary>
    internal static class ForgeMaterialPool
    {
        private static readonly Dictionary<ulong, Material> Cache = new Dictionary<ulong, Material>();

        internal static Material GetOrCreate(Color c, bool emissive)
        {
            Color32 c32 = (Color32)c;
            ulong key = ((ulong)c32.r) | ((ulong)c32.g << 8) | ((ulong)c32.b << 16) | ((ulong)c32.a << 24) | (emissive ? (1UL << 32) : 0UL);
            Material mat;
            if (Cache.TryGetValue(key, out mat) && mat != null)
                return mat;

            var shader = Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
            mat = new Material(shader);
            mat.hideFlags = HideFlags.HideAndDontSave;
            mat.color = c;
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.35f);
            if (emissive && mat.HasProperty("_EmissionColor"))
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", c * 1.3f);
            }
            Cache[key] = mat;
            return mat;
        }
    }

    /// <summary>
    /// R-01 + R-02 + R-06: 联机增强模块
    /// - R-01: 客机施法 reqId 幂等去重 + 房主拒绝回执立即解锁
    /// - R-02: 同版本不同 items.json 时房主分片下发内存态配置给客机（不污染本地磁盘，退房自动恢复）
    /// - R-06: 客机脱困求助通知房主
    /// </summary>
    internal static class ForgeNetExtensions
    {
        private const int CHUNK_SIZE = 8192;
        // 按进程启动时间戳高 15 位加盐，防止客机重连/重启后 reqId 从 2 重排撞上房主历史 ProcessedCastReqs 被静默丢弃
        private static int _nextClientReqId = (((Environment.TickCount & 0x7FFF) + 1) << 16) | 1;
        private static readonly HashSet<long> ProcessedCastReqs = new HashSet<long>();
        private static int _lastSyncedHostHash = 0;
        private static float _lastBroadcastAt = -999f;

        // 分片接收缓冲
        private static int _rxSessionId = -1;
        private static int _rxTotalChunks = 0;
        private static Dictionary<int, byte[]> _rxChunks = new Dictionary<int, byte[]>();

        // 客机原始本地配置备份（退房/重开自动还原，绝不写坏本地磁盘）
        private static List<ForgeDef> _localDefsBackup;
        internal static bool HasHostRuntimeOverride { get { return _localDefsBackup != null; } }

        internal static int NextClientReqId()
        {
            _nextClientReqId++;
            if (_nextClientReqId <= 0) _nextClientReqId = 1;
            return _nextClientReqId;
        }

        internal static void ResetMatch()
        {
            ProcessedCastReqs.Clear();
            _lastSyncedHostHash = 0;
            _lastBroadcastAt = -999f;
            _rxSessionId = -1;
            _rxTotalChunks = 0;
            _rxChunks.Clear();
            RestoreLocalDefsIfOverridden();
        }

        internal static bool TryMarkCastReqProcessed(short casterGid, int reqId)
        {
            if (reqId <= 0) return true;
            long key = ((long)(ushort)casterGid << 32) | (uint)reqId;
            if (ProcessedCastReqs.Contains(key)) return false;
            if (ProcessedCastReqs.Count > 512) ProcessedCastReqs.Clear();
            ProcessedCastReqs.Add(key);
            return true;
        }

        internal static void RestoreLocalDefsIfOverridden()
        {
            if (_localDefsBackup == null) return;
            var backup = _localDefsBackup;
            _localDefsBackup = null;
            try
            {
                Forge.CachedDefs = backup;
                RebuildDropWeights(Forge.CachedDefs);
                Forge.RestoreItemListFromSnapshot();
                ItemForgePlugin.Log.LogInfo("[ItemForge] 已还原客机本地 items.json 内存配置与道具简介");
            }
            catch { }
        }

        private static void RebuildDropWeights(List<ForgeDef> defs)
        {
            if (defs == null) return;
            Forge.DropWeights.Clear();
            for (int i = 0; i < defs.Count; i++)
            {
                var d = defs[i];
                if (d != null && d.dropWeight > 0f)
                    Forge.DropWeights[d.id] = d.dropWeight;
            }
        }

        internal static void BroadcastRuntimeItemsToClients(GameBoardController board, Action<byte[]> sendRawChunk, bool force = false)
        {
            if (board == null || !ZP.Net.NetSystem.IsServer || sendRawChunk == null) return;
            try
            {
                int count;
                int hash = ForgeNetSync.ComputeItemsHash(out count);
                float now = Time.unscaledTime;
                // 仅在 0.8s 内防多客机同帧洪峰重发；绝不整局锁死，确保后进场或重连的每一位客机都能收到房主名称/简介/效果！
                if (!force && hash == _lastSyncedHostHash) return;
                if (hash == _lastSyncedHostHash && now - _lastBroadcastAt < 0.8f) return;
                _lastSyncedHostHash = hash;
                _lastBroadcastAt = now;

                var defs = Forge.CachedDefs;
                if (defs == null || defs.Count == 0) return;

                // 仅序列化启用态道具的运行期核心字段，极大压缩传输体积
                var compact = defs.Where(d => d != null && d.enabled).ToList();
                string json = JsonConvert.SerializeObject(compact, Formatting.None);
                byte[] utf8 = Encoding.UTF8.GetBytes(json);
                if (utf8.Length == 0 || utf8.Length > 256 * 1024) return;

                int totalChunks = (utf8.Length + CHUNK_SIZE - 1) / CHUNK_SIZE;
                int sessionId = hash;
                for (int idx = 0; idx < totalChunks; idx++)
                {
                    int offset = idx * CHUNK_SIZE;
                    int len = Math.Min(CHUNK_SIZE, utf8.Length - offset);
                    using (var ms = new MemoryStream(17 + len))
                    using (var bw = new BinaryWriter(ms))
                    {
                        bw.Write((byte)'I');
                        bw.Write((byte)'F');
                        bw.Write((byte)'5');
                        bw.Write((byte)'0');
                        bw.Write((byte)13); // MSG_ITEMS_SYNC_CHUNK
                        bw.Write(sessionId);
                        bw.Write((ushort)idx);
                        bw.Write((ushort)totalChunks);
                        bw.Write(len);
                        bw.Write(utf8, offset, len);
                        sendRawChunk(ms.ToArray());
                    }
                }
                ItemForgePlugin.Log.LogInfo("[ItemForge] 房主已分片广播内存态道具配置 (" + compact.Count + " 件, " + totalChunks + " 片, " + utf8.Length + " B)");
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 房主广播道具配置失败: " + e.Message);
            }
        }

        internal static void HandleRuntimeItemsChunk(GameBoardController board, byte[] data)
        {
            if (ZP.Net.NetSystem.IsServer || board == null || data == null || data.Length < 17) return;
            try
            {
                int sessionId;
                ushort chunkIdx;
                ushort totalChunks;
                int len;
                byte[] slice;
                using (var ms = new MemoryStream(data))
                using (var br = new BinaryReader(ms))
                {
                    br.ReadBytes(5);
                    sessionId = br.ReadInt32();
                    chunkIdx = br.ReadUInt16();
                    totalChunks = br.ReadUInt16();
                    len = br.ReadInt32();
                    if (totalChunks == 0 || totalChunks > 64 || chunkIdx >= totalChunks || len <= 0 || 17 + len > data.Length)
                        return;
                    slice = br.ReadBytes(len);
                }

                if (sessionId != _rxSessionId || totalChunks != _rxTotalChunks)
                {
                    _rxSessionId = sessionId;
                    _rxTotalChunks = totalChunks;
                    _rxChunks.Clear();
                }
                _rxChunks[chunkIdx] = slice;
                if (_rxChunks.Count < _rxTotalChunks) return;

                using (var full = new MemoryStream())
                {
                    for (int i = 0; i < _rxTotalChunks; i++)
                    {
                        byte[] part;
                        if (!_rxChunks.TryGetValue(i, out part)) return;
                        full.Write(part, 0, part.Length);
                    }
                    string json = Encoding.UTF8.GetString(full.ToArray());
                    var hostDefs = JsonConvert.DeserializeObject<List<ForgeDef>>(json);
                    if (hostDefs == null || hostDefs.Count == 0) return;

                    if (_localDefsBackup == null && Forge.CachedDefs != null)
                        _localDefsBackup = new List<ForgeDef>(Forge.CachedDefs);

                    int prevCnt;
                    bool alreadySynced = ForgeNetSync.ComputeItemsHash(out prevCnt) == sessionId;
                    Forge.CachedDefs = hostDefs;
                    RebuildDropWeights(hostDefs);
                    int updatedDetails = Forge.ApplyRuntimeDefsToItemList(hostDefs);
                    ForgeNetSync.MismatchWarning = "";
                    ForgeNetSync.MismatchWarningUntil = -1f;
                    _rxChunks.Clear();

                    ItemForgePlugin.Log.LogInfo("[ItemForge] 客机已自动同步房主内存态道具配置与简介 (" + hostDefs.Count + " 件, 更新展示 " + updatedDetails + " 件，不改写本地磁盘)");
                    if (!alreadySynced)
                        NativeAssetVault.ShowBanner("已同步房主道具效果与简介 (" + hostDefs.Count + " 件)，背包说明已与房主一致!", LargeTextType.Neutral, 3.2f);
                }
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 客机接收房主配置分片失败: " + e.Message);
            }
        }
    }
}
