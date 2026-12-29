using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;

[assembly: System.Reflection.AssemblyVersion("1.3.3.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("ItemForge v1.3.3")]

namespace ItemForge
{
    // ============================ 配置 ============================
    internal class ForgeConfig
    {
        public string author = "春风肩上停";
        public string communityText = "反馈与新道具脑洞交流 QQ 群：903635610";
        public string creditSuffix = "";
        public bool banner = true;
        public bool sandboxEnabled = false;
        public bool landlordModeEnabled = false;
        public bool roamingShopEnabled = false;
        public float sfxVolume = 0.55f;
    }

    public class ForgeEffectStep
    {
        public string kind = "gold";
        public int amount = 5;
        public int secondaryAmount = 0;
        public string target = "auto";
        public int chance = 100; // 1..100 触发概率%
    }

    internal class ForgeDef
    {
        public string name = "New Item";
        public string desc = "A forged item";
        public string kind = "chicken_curse";
        public int amount = 5;
        public int secondaryAmount = 1;
        public string target = "auto";      // manual / leader / richest / poorest / lowest_hp / highest_hp / random / self / auto
        public string color = "";
        public int modelTemplate = -1;
        public bool weaponSpaceItem = false;
        public float dropWeight = 1.0f;
        public bool enabled = true;
        public ulong id = 900000001;
        public List<ForgeEffectStep> comboEffects = null; // v5.0: 可选附加子效果（最多 2 条）
    }

    internal static class ForgePaths
    {
        public static string Root;
        public static string ItemsJson { get { return Path.Combine(Root, "items.json"); } }
        public static string ItemsIfDat { get { return Path.Combine(Root, "items.ifdat"); } }
        public static string ConfigJson { get { return Path.Combine(Root, "config.json"); } }
        public static string IconsDir { get { return Path.Combine(Root, "icons"); } }
        public static string ModelsDir { get { return Path.Combine(Root, "models"); } }
        public static string TurnSavesJson { get { return Path.Combine(Root, "turn-saves.json"); } }
        public static string DiagnosticsLog { get { return Path.Combine(Root, "diagnostics.log"); } }
    }

    // ============================ v5.0 统一联机安全随机源 (X10 + P0-09 确定性种子回放) ============================
    internal static class ForgeRand
    {
        private static System.Random _seeded;
        private static int _seedDepth;

        internal static bool IsSeeded { get { return _seeded != null; } }

        internal static void BeginSeed(int seed)
        {
            _seedDepth++;
            if (_seedDepth == 1) _seeded = new System.Random(seed);
        }

        internal static void EndSeed()
        {
            if (_seedDepth > 0) _seedDepth--;
            if (_seedDepth == 0) _seeded = null;
        }

        internal static int NextSeed()
        {
            if (_seeded != null) return _seeded.Next(1, int.MaxValue);
            if (GameManager.rand != null) return GameManager.rand.Next(1, int.MaxValue);
            return UnityEngine.Random.Range(1, int.MaxValue);
        }

        internal static int RngRange(System.Random rng, int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive) return minInclusive;
            if (rng != null) return rng.Next(minInclusive, maxExclusive);
            return Range(minInclusive, maxExclusive);
        }

        internal static float RngValue(System.Random rng)
        {
            if (rng != null) return (float)rng.NextDouble();
            return Value();
        }

        internal static int Range(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive) return minInclusive;
            if (_seeded != null) return _seeded.Next(minInclusive, maxExclusive);
            if (GameManager.rand != null) return GameManager.rand.Next(minInclusive, maxExclusive);
            return UnityEngine.Random.Range(minInclusive, maxExclusive);
        }

        internal static float Value()
        {
            if (_seeded != null) return (float)_seeded.NextDouble();
            if (GameManager.rand != null) return (float)GameManager.rand.NextDouble();
            return UnityEngine.Random.value;
        }
    }

    // ============================ P0-09: 原生 ZP.Net 联机同步桥（借道 RPCRelayEventWithData） ============================
    internal static class ForgeNetSync
    {
        internal const ushort MAGIC_EVENT_TYPE = 0xF09E;
        internal const int PROTOCOL_VERSION = 10303; // v1.3.3
        private const byte MSG_CLIENT_CAST_REQ = 1;
        private const byte MSG_HOST_EXEC_SYNC = 2;
        private const byte MSG_EXACT_DICE_REQ = 3;
        private const byte MSG_EXACT_DICE_SYNC = 4;
        private const byte MSG_HANDSHAKE_HOST = 5;
        private const byte MSG_HANDSHAKE_MISMATCH = 6;
        private const byte MSG_COMPANION_STATE_SYNC = 7;
        private const byte MSG_EXTRA_TURN_CONSUME = 8;
        private const byte MSG_MINE_DETONATE = 9;
        private const byte MSG_COMPANION_STATE_REQ = 10;
        private const byte MSG_CAST_REJECT = 11;
        private const byte MSG_UNSTUCK_REQ = 12;
        private const byte MSG_ITEMS_SYNC_CHUNK = 13;
        private const byte MSG_BOARD_MODES_SYNC = 14;
        private const byte MSG_BOARD_MODES_ACT_REQ = 15;
        private const byte MSG_TOLL_TRIGGER = 16;
        private const byte MSG_HOST_UNSTUCK_SYNC = 17;
        private const byte MSG_HOST_EXEC_PLAN = 18;
        private const byte MSG_BOARD_MODES_PROMPT_OPEN = 19;
        private const byte MSG_SHOP_BUY_VISUAL = 20;

        internal const byte UNSTUCK_MODE_RESTORE_TURN = 1;
        internal const byte UNSTUCK_MODE_END_TURN_CLEANUP = 2;

        internal static string MismatchWarning = "";
        internal static float MismatchWarningUntil = -1f;
        private static int _lastHandshakeBoardId = -1;
        private static bool _loggedHandshakeOk;
        private static readonly HashSet<string> _mismatchedPeers = new HashSet<string>();

        internal static void ResetMatchSync()
        {
            MismatchWarning = "";
            MismatchWarningUntil = -1f;
            _lastHandshakeBoardId = -1;
            _loggedHandshakeOk = false;
            _mismatchedPeers.Clear();
            ForgeNetExtensions.ResetMatch();
        }

        internal static int ComputeItemsHash(out int enabledCount)
        {
            enabledCount = 0;
            unchecked
            {
                uint h = 2166136261u;
                var defs = Forge.CachedDefs;
                if (defs == null) return (int)h;
                var active = defs.Where(d => d != null && d.enabled).OrderBy(d => d.id).ToList();
                enabledCount = active.Count;
                for (int i = 0; i < active.Count; i++)
                {
                    var d = active[i];
                    string sig = d.id + "|" + (d.name ?? "") + "|" + (d.desc ?? "") + "|" + (d.kind ?? "") + "|" + d.amount + "|" + d.secondaryAmount + "|" + (d.target ?? "") + "|" + (d.weaponSpaceItem ? "1" : "0") + "|" + Mathf.RoundToInt(d.dropWeight * 100f);
                    if (d.comboEffects != null && d.comboEffects.Count > 0)
                    {
                        for (int j = 0; j < d.comboEffects.Count; j++)
                        {
                            var c = d.comboEffects[j];
                            if (c == null) continue;
                            sig += ";" + (c.kind ?? "") + ":" + c.amount + ":" + c.secondaryAmount + ":" + (c.target ?? "") + ":" + c.chance;
                        }
                    }
                    for (int k = 0; k < sig.Length; k++)
                    {
                        h ^= sig[k];
                        h *= 16777619u;
                    }
                }
                return (int)h;
            }
        }

        internal static string FormatVersion(int verCode)
        {
            int major = verCode / 10000;
            int minor = (verCode / 100) % 100;
            int patch = verCode % 100;
            return "v" + major + "." + minor + "." + patch;
        }

        internal static void BroadcastHandshakeIfNeeded(GameBoardController board, bool force = false)
        {
            if (board == null || !ZP.Net.NetSystem.IsServer) return;
            int bid = board.GetInstanceID();
            if (!force && _lastHandshakeBoardId == bid) return;
            _lastHandshakeBoardId = bid;
            int enabledCount;
            int hash = ComputeItemsHash(out enabledCount);
            SendPayload(board, Pack(MSG_HANDSHAKE_HOST, -1, PROTOCOL_VERSION, -1, hash, (byte)Mathf.Clamp(enabledCount, 0, 255)));
            BoardModesManager.BroadcastSync(board, -1);
        }

        private static void SendJsonPayload(GameBoardController board, byte msgType, string json)
        {
            if (board == null || !ZP.Net.NetSystem.IsServer || string.IsNullOrEmpty(json)) return;
            byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(json);
            if (utf8.Length > 60000) return;
            using (var ms = new MemoryStream(9 + utf8.Length))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((byte)'I');
                bw.Write((byte)'F');
                bw.Write((byte)'5');
                bw.Write((byte)'0');
                bw.Write(msgType);
                bw.Write(utf8.Length);
                bw.Write(utf8);
                SendPayload(board, ms.ToArray());
            }
        }

        internal static void BroadcastBoardModesSync(GameBoardController board, string json)
        {
            SendJsonPayload(board, MSG_BOARD_MODES_SYNC, json);
        }

        internal static void BroadcastBoardModesPromptOpen(GameBoardController board, BoardModesPromptOpenPacket pkt)
        {
            if (board == null || pkt == null || !ZP.Net.NetSystem.IsServer) return;
            try
            {
                string json = JsonConvert.SerializeObject(pkt, Formatting.None);
                SendJsonPayload(board, MSG_BOARD_MODES_PROMPT_OPEN, json);
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] BroadcastBoardModesPromptOpen: " + e.Message); }
        }

        internal static void BroadcastShopBuyVisual(GameBoardController board, ShopBuyVisualPacket pkt)
        {
            if (board == null || pkt == null || !ZP.Net.NetSystem.IsServer) return;
            try
            {
                string json = JsonConvert.SerializeObject(pkt, Formatting.None);
                SendJsonPayload(board, MSG_SHOP_BUY_VISUAL, json);
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] BroadcastShopBuyVisual: " + e.Message); }
        }

        internal static void BroadcastHostExecPlan(BoardPlayer caster, HostExecPlanPacket plan)
        {
            var board = GameManager.Board;
            if (board == null || caster == null || plan == null || plan.kv == null || plan.kv.Count == 0 || !ZP.Net.NetSystem.IsServer) return;
            try
            {
                string json = JsonConvert.SerializeObject(plan, Formatting.None);
                SendJsonPayload(board, MSG_HOST_EXEC_PLAN, json);
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] BroadcastHostExecPlan: " + e.Message); }
        }

        internal static void SendBoardModesActionRequest(GameBoardController board, BoardPlayer actor, byte actionType, int param)
        {
            if (board == null || actor == null || ZP.Net.NetSystem.IsServer) return;
            SendPayload(board, Pack(MSG_BOARD_MODES_ACT_REQ, TurnStatusManager.KeyOf(actor), param, -1, 0, actionType));
        }

        internal static void BroadcastCompanionState(GameBoardController board, string json)
        {
            if (board == null || !ZP.Net.NetSystem.IsServer || string.IsNullOrEmpty(json)) return;
            byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(json);
            if (utf8.Length > 60000)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 伴生存档联机广播超长(" + utf8.Length + " B)，已跳过广播");
                return;
            }
            using (var ms = new MemoryStream(9 + utf8.Length))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((byte)'I');
                bw.Write((byte)'F');
                bw.Write((byte)'5');
                bw.Write((byte)'0');
                bw.Write(MSG_COMPANION_STATE_SYNC);
                bw.Write(utf8.Length);
                bw.Write(utf8);
                SendPayload(board, ms.ToArray());
            }
        }

        internal static void DrawMismatchHUD()
        {
            if (string.IsNullOrEmpty(MismatchWarning) || Time.unscaledTime >= MismatchWarningUntil) return;
            float w = Mathf.Min(Screen.width - 40f, 760f);
            float x = (Screen.width - w) * 0.5f;
            Rect box = new Rect(x, 40f, w, 54f);
            Color prev = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.75f, 0.12f, 0.12f, 0.94f);
            GUI.Box(box, "");
            GUI.backgroundColor = prev;
            GUI.Label(new Rect(box.x + 12f, box.y + 8f, box.width - 96f, 38f), MismatchWarning);
            if (GUI.Button(new Rect(box.xMax - 76f, box.y + 13f, 64f, 28f), "知道了"))
            {
                MismatchWarning = "";
                MismatchWarningUntil = -1f;
            }
        }

        private static byte[] Pack(byte msgType, short casterGid, int itemIndex, short targetGid, int seedOrVal, byte flags)
        {
            using (var ms = new MemoryStream(20))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((byte)'I');
                bw.Write((byte)'F');
                bw.Write((byte)'5');
                bw.Write((byte)'0');
                bw.Write(msgType);
                bw.Write(casterGid);
                bw.Write(itemIndex);
                bw.Write(targetGid);
                bw.Write(seedOrVal);
                bw.Write(flags);
                return ms.ToArray();
            }
        }

        private static void SendPayload(GameBoardController board, byte[] data)
        {
            if (board == null || data == null) return;
            try
            {
                board.SendRPC(
                    "RPCRelayEventWithData",
                    ZP.Net.NetRPCDelivery.RELIABLE_ORDERED,
                    MAGIC_EVENT_TYPE,
                    (ushort)0,
                    (ushort)0,
                    GameBoardController.NULL_NET_ID,
                    GameBoardController.NULL_NET_ID,
                    data
                );
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] ForgeNetSync SendRPC: " + e.Message);
            }
        }

        internal static void RequestCastFromClient(BoardPlayer caster, int itemIndex, BoardPlayer explicitTarget, bool isTrojan)
        {
            var board = GameManager.Board;
            if (board == null || caster == null) return;
            short cid = TurnStatusManager.KeyOf(caster);
            short tid = explicitTarget != null ? TurnStatusManager.KeyOf(explicitTarget) : (short)-1;
            int reqId = ForgeNetExtensions.NextClientReqId();
            SendPayload(board, Pack(MSG_CLIENT_CAST_REQ, cid, itemIndex, tid, reqId, isTrojan ? (byte)1 : (byte)0));
        }

        internal static void SendCastReject(GameBoardController board, short casterGid, int reqId)
        {
            if (board == null || !ZP.Net.NetSystem.IsServer) return;
            SendPayload(board, Pack(MSG_CAST_REJECT, casterGid, 0, -1, reqId, 0));
            // 同步全房退出 InventoryOpen(15)，避免房主与其他旁观客机滞留在开包状态
            var caster = TurnStatusManager.FindByGlobalId(casterGid);
            if (caster != null && board.CurPlayer == caster && caster.PlayerState == BoardPlayerState.InventoryOpen)
                board.QueueAction(new ActionSimple(SimpleBoardAction.CloseInventory));
        }

        internal static void RequestHostUnstuck(GameBoardController board, BoardPlayer localPlayer)
        {
            if (board == null || ZP.Net.NetSystem.IsServer) return;
            short gid = localPlayer != null ? TurnStatusManager.KeyOf(localPlayer) : (short)-1;
            SendPayload(board, Pack(MSG_UNSTUCK_REQ, gid, 0, -1, 0, 0));
        }

        internal static void BroadcastHostUnstuck(GameBoardController board, BoardPlayer target, byte mode)
        {
            if (board == null || !ZP.Net.NetSystem.IsServer || !ZP.Net.NetSystem.IsConnected) return;
            short gid = target != null ? TurnStatusManager.KeyOf(target) : (short)-1;
            SendPayload(board, Pack(MSG_HOST_UNSTUCK_SYNC, gid, 0, -1, 0, mode));
        }

        internal static void BroadcastHostExecution(BoardPlayer caster, int itemIndex, BoardPlayer explicitTarget, int seed, bool isTrojan, bool consumeInv)
        {
            var board = GameManager.Board;
            if (board == null || caster == null || !ZP.Net.NetSystem.IsServer) return;
            short cid = TurnStatusManager.KeyOf(caster);
            short tid = explicitTarget != null ? TurnStatusManager.KeyOf(explicitTarget) : (short)-1;
            byte flags = (byte)((isTrojan ? 1 : 0) | (consumeInv ? 2 : 0));
            SendPayload(board, Pack(MSG_HOST_EXEC_SYNC, cid, itemIndex, tid, seed, flags));
        }

        internal static void SyncExactDiceChoice(BoardPlayer owner, int steps)
        {
            var board = GameManager.Board;
            if (board == null || owner == null) return;
            short gid = TurnStatusManager.KeyOf(owner);
            byte msg = ZP.Net.NetSystem.IsServer ? MSG_EXACT_DICE_SYNC : MSG_EXACT_DICE_REQ;
            SendPayload(board, Pack(msg, gid, 0, -1, steps, 0));
        }

        internal static void BroadcastExtraTurnConsume(BoardPlayer player)
        {
            var board = GameManager.Board;
            if (board == null || player == null || !ZP.Net.NetSystem.IsServer) return;
            SendPayload(board, Pack(MSG_EXTRA_TURN_CONSUME, TurnStatusManager.KeyOf(player), 0, -1, 0, 0));
        }

        internal static void BroadcastMineDetonate(BoardPlayer victim, int nodeId, int appliedDmg, byte outcomeFlags, short patsyGid)
        {
            var board = GameManager.Board;
            if (board == null || victim == null || !ZP.Net.NetSystem.IsServer) return;
            SendPayload(board, Pack(MSG_MINE_DETONATE, TurnStatusManager.KeyOf(victim), nodeId, patsyGid, appliedDmg, outcomeFlags));
        }

        internal static void BroadcastTollTrigger(BoardPlayer payer, int nodeId, short ownerGid, int paid)
        {
            var board = GameManager.Board;
            if (board == null || payer == null || !ZP.Net.NetSystem.IsServer) return;
            SendPayload(board, Pack(MSG_TOLL_TRIGGER, TurnStatusManager.KeyOf(payer), nodeId, ownerGid, paid, 0));
        }

        internal static void RequestCompanionState(GameBoardController board)
        {
            if (board == null || ZP.Net.NetSystem.IsServer) return;
            SendPayload(board, Pack(MSG_COMPANION_STATE_REQ, -1, 0, -1, 0, 0));
        }

        internal static bool TryHandleRelayPacket(GameBoardController board, ZP.Net.NetPlayer sender, ushort eventType, byte[] data)
        {
            if (eventType != MAGIC_EVENT_TYPE) return false;
            if (data == null || data.Length < 9) return false;
            if (data[0] != (byte)'I' || data[1] != (byte)'F' || data[2] != (byte)'5' || data[3] != (byte)'0') return false;

            try
            {
                if (data[4] == MSG_COMPANION_STATE_SYNC)
                {
                    if (ZP.Net.NetSystem.IsServer || board == null) return true;
                    using (var ms = new MemoryStream(data))
                    using (var br = new BinaryReader(ms))
                    {
                        br.ReadBytes(5);
                        int len = br.ReadInt32();
                        if (len <= 0 || len > 60000 || 9 + len > data.Length) return true;
                        string json = System.Text.Encoding.UTF8.GetString(br.ReadBytes(len));
                        ForgeCompanionSave.ApplySnapshotJson(board, json);
                    }
                    return true;
                }

                if (data[4] == MSG_ITEMS_SYNC_CHUNK)
                {
                    ForgeNetExtensions.HandleRuntimeItemsChunk(board, data);
                    return true;
                }

                if (data[4] == MSG_BOARD_MODES_SYNC)
                {
                    if (ZP.Net.NetSystem.IsServer || board == null) return true;
                    using (var ms = new MemoryStream(data))
                    using (var br = new BinaryReader(ms))
                    {
                        br.ReadBytes(5);
                        int len = br.ReadInt32();
                        if (len <= 0 || len > 60000 || 9 + len > data.Length) return true;
                        string json = System.Text.Encoding.UTF8.GetString(br.ReadBytes(len));
                        BoardModesManager.HandleSyncFromHost(board, json);
                    }
                    return true;
                }

                if (data[4] == MSG_HOST_EXEC_PLAN)
                {
                    if (ZP.Net.NetSystem.IsServer || board == null) return true;
                    using (var ms = new MemoryStream(data))
                    using (var br = new BinaryReader(ms))
                    {
                        br.ReadBytes(5);
                        int len = br.ReadInt32();
                        if (len <= 0 || len > 60000 || 9 + len > data.Length) return true;
                        string json = System.Text.Encoding.UTF8.GetString(br.ReadBytes(len));
                        var pkt = JsonConvert.DeserializeObject<HostExecPlanPacket>(json);
                        if (pkt != null) ForgeDecisionTape.StoreClientPlan(pkt);
                    }
                    return true;
                }

                if (data[4] == MSG_BOARD_MODES_PROMPT_OPEN)
                {
                    if (ZP.Net.NetSystem.IsServer || board == null) return true;
                    using (var ms = new MemoryStream(data))
                    using (var br = new BinaryReader(ms))
                    {
                        br.ReadBytes(5);
                        int len = br.ReadInt32();
                        if (len <= 0 || len > 60000 || 9 + len > data.Length) return true;
                        string json = System.Text.Encoding.UTF8.GetString(br.ReadBytes(len));
                        var pkt = JsonConvert.DeserializeObject<BoardModesPromptOpenPacket>(json);
                        if (pkt != null) BoardModesManager.HandlePromptOpenFromHost(board, pkt);
                    }
                    return true;
                }

                if (data[4] == MSG_SHOP_BUY_VISUAL)
                {
                    if (ZP.Net.NetSystem.IsServer || board == null) return true;
                    using (var ms = new MemoryStream(data))
                    using (var br = new BinaryReader(ms))
                    {
                        br.ReadBytes(5);
                        int len = br.ReadInt32();
                        if (len <= 0 || len > 60000 || 9 + len > data.Length) return true;
                        string json = System.Text.Encoding.UTF8.GetString(br.ReadBytes(len));
                        var pkt = JsonConvert.DeserializeObject<ShopBuyVisualPacket>(json);
                        if (pkt != null) BoardModesManager.HandleShopBuyVisualFromHost(pkt);
                    }
                    return true;
                }

                if (data.Length < 16) return false;
                byte msgType;
                short casterGid;
                int itemIndex;
                short targetGid;
                int seedOrVal;
                byte flags;
                using (var ms = new MemoryStream(data))
                using (var br = new BinaryReader(ms))
                {
                    br.ReadBytes(4);
                    msgType = br.ReadByte();
                    casterGid = br.ReadInt16();
                    itemIndex = br.ReadInt32();
                    targetGid = br.ReadInt16();
                    seedOrVal = br.ReadInt32();
                    flags = br.ReadByte();
                }

                if (msgType == MSG_HANDSHAKE_HOST)
                {
                    if (ZP.Net.NetSystem.IsServer || board == null) return true;
                    int hostVer = itemIndex;
                    int hostHash = seedOrVal;
                    int hostCount = flags;
                    int localCount;
                    int localHash = ComputeItemsHash(out localCount);
                    if (hostVer != PROTOCOL_VERSION || hostHash != localHash || hostCount != localCount)
                    {
                        if (hostVer != PROTOCOL_VERSION)
                        {
                            string reason = "插件版本不一致 (房主 " + FormatVersion(hostVer) + " / 本机 " + FormatVersion(PROTOCOL_VERSION) + ")";
                            MismatchWarning = "[ItemForge 联机告警] " + reason + "！建议退出同步同一份安装包后读档继续。";
                            MismatchWarningUntil = Time.unscaledTime + 25f;
                            ItemForgePlugin.Log.LogWarning(MismatchWarning);
                            NativeAssetVault.ShowBanner("ItemForge 联机配置不一致! " + reason, LargeTextType.PlayerKilled, 4.0f);
                        }
                        else
                        {
                            ItemForgePlugin.Log.LogInfo("[ItemForge] 检测到道具配置/简介与房主不同 (房主 " + hostCount + "件 #" + hostHash.ToString("X8") + " / 本机 " + localCount + "件 #" + localHash.ToString("X8") + ")，正在向房主请求内存态同步...");
                        }

                        short localGid = -1;
                        if (board.BoardPlayers != null)
                        {
                            var lp = board.BoardPlayers.FirstOrDefault(p => p != null && p.GamePlayer != null && p.GamePlayer.IsLocalPlayer);
                            if (lp != null) localGid = TurnStatusManager.KeyOf(lp);
                        }
                        SendPayload(board, Pack(MSG_HANDSHAKE_MISMATCH, localGid, PROTOCOL_VERSION, -1, localHash, (byte)Mathf.Clamp(localCount, 0, 255)));
                    }
                    else
                    {
                        MismatchWarning = "";
                        MismatchWarningUntil = -1f;
                        if (!_loggedHandshakeOk)
                        {
                            _loggedHandshakeOk = true;
                            ItemForgePlugin.Log.LogInfo("[ItemForge] 联机握手校验通过 (" + FormatVersion(PROTOCOL_VERSION) + ", " + localCount + "件, #" + localHash.ToString("X8") + ")");
                        }
                    }
                    return true;
                }

                if (msgType == MSG_HANDSHAKE_MISMATCH)
                {
                    if (!ZP.Net.NetSystem.IsServer) return true;
                    var peer = TurnStatusManager.FindByGlobalId(casterGid);
                    string peerName = peer != null && peer.GamePlayer != null ? peer.GamePlayer.Name : ("客机#" + casterGid);
                    // R-02: 若客机协议版本与房主一致，仅 items.json 配表/简介不同，房主自动分片下发内存态配置实现免手动同步！
                    if (itemIndex == PROTOCOL_VERSION && board != null)
                    {
                        ForgeNetExtensions.BroadcastRuntimeItemsToClients(board, chunk => SendPayload(board, chunk), true);
                        ItemForgePlugin.Log.LogInfo("[ItemForge] 检测到 " + peerName + " 道具配表/简介与房主不同，已触发房主内存态配置同步");
                        return true;
                    }
                    string detail = "版本 " + FormatVersion(itemIndex) + " ≠ 房主 " + FormatVersion(PROTOCOL_VERSION);
                    _mismatchedPeers.Add(peerName + "(" + detail + ")");
                    MismatchWarning = "[ItemForge 房主告警] 插件版本不一致: " + string.Join("；", _mismatchedPeers.ToArray()) + "！请升级至相同版本后读档续玩。";
                    MismatchWarningUntil = Time.unscaledTime + 25f;
                    ItemForgePlugin.Log.LogWarning(MismatchWarning);
                    NativeAssetVault.ShowBanner("联机告警: " + peerName + " 的 ItemForge 版本与房主不一致!", LargeTextType.PlayerKilled, 4.0f);
                    return true;
                }

                var caster = TurnStatusManager.FindByGlobalId(casterGid);
                var target = targetGid >= 0 ? TurnStatusManager.FindByGlobalId(targetGid) : null;

                if (msgType == MSG_CLIENT_CAST_REQ)
                {
                    if (!ZP.Net.NetSystem.IsServer || caster == null || board == null) return true;
                    // R-01: 按 (casterGid, reqId) 幂等去重，防网络抖动/连点重复施放
                    if (!ForgeNetExtensions.TryMarkCastReqProcessed(casterGid, seedOrVal)) return true;
                    if (board.CurPlayer != caster)
                    {
                        SendCastReject(board, casterGid, seedOrVal);
                        return true;
                    }
                    if (sender != null && caster.GamePlayer != null && caster.GamePlayer.NetOwner != null && caster.GamePlayer.NetOwner != sender)
                    {
                        SendCastReject(board, casterGid, seedOrVal);
                        return true;
                    }
                    bool unlimited = ItemForgePlugin.Instance != null && ItemForgePlugin.Instance.IsUnlimitedActive();
                    bool shouldConsume = ItemForgePlugin.ShouldConsumeCustomItem();
                    if (!unlimited && !ItemForgePlugin.CanUseOwnedItem(caster, itemIndex))
                    {
                        SendCastReject(board, casterGid, seedOrVal);
                        return true;
                    }

                    bool isTrojanReq = (flags & 1) != 0;
                    int seed = ForgeRand.NextSeed();
                    TrojanEntry trojan;
                    if (TrojanItemManager.TryTrigger(caster, itemIndex, out trojan))
                    {
                        BroadcastHostExecution(caster, itemIndex, null, seed, true, shouldConsume);
                        ForgeRand.BeginSeed(seed);
                        try { TrojanItemManager.Detonate(caster, itemIndex, trojan, shouldConsume, true); }
                        finally { ForgeRand.EndSeed(); }
                        return true;
                    }
                    if (isTrojanReq)
                    {
                        SendCastReject(board, casterGid, seedOrVal);
                        return true;
                    }

                    var det = ItemForgePlugin.SafeGetItemDetails(itemIndex);
                    var def = det != null ? Forge.CachedDefs.FirstOrDefault(d => d != null && d.id == det.itemID) : null;
                    if (def == null)
                    {
                        SendCastReject(board, casterGid, seedOrVal);
                        return true;
                    }

                    var plan = ForgeDecisionTape.BuildHostPlan(caster, def, itemIndex, target, seed);
                    BroadcastHostExecPlan(caster, plan);
                    BroadcastHostExecution(caster, itemIndex, target, seed, false, shouldConsume);
                    ForgeDecisionTape.BeginActivePlan(plan);
                    try { ForgeAimSession.ExecuteAuthoritativeCast(caster, def, itemIndex, target, seed, shouldConsume); }
                    finally { ForgeDecisionTape.EndActivePlan(); }
                    return true;
                }

                if (msgType == MSG_CAST_REJECT)
                {
                    if (ZP.Net.NetSystem.IsServer || caster == null) return true;
                    ForgeAimSession.CancelClientCastFallback();
                    BoardNavigationHelper.SetCastingLock(caster, false);
                    ForgeAimSession.HideInventoryUIOnly();
                    if (caster.GamePlayer != null && caster.GamePlayer.IsLocalPlayer &&
                        caster.LocalHealth > 0 && caster.PlayerState != BoardPlayerState.Dead && caster.PlayerState != BoardPlayerState.Dying)
                    {
                        ForgeAimSession.RestoreTurnControlFull(caster);
                        NativeAssetVault.PopWorldText(caster, "道具施放已被房主取消", WorldTextType.Static, 1.6f);
                    }
                    return true;
                }

                if (msgType == MSG_UNSTUCK_REQ)
                {
                    if (!ZP.Net.NetSystem.IsServer) return true;
                    string peerName = caster != null && caster.GamePlayer != null ? caster.GamePlayer.Name : ("客机#" + casterGid);
                    NativeAssetVault.ShowBanner("联机求助: " + peerName + " 请求房主按 Ctrl+Shift+F9 协助脱困!", LargeTextType.Neutral, 3.2f);
                    return true;
                }

                if (msgType == MSG_HOST_UNSTUCK_SYNC)
                {
                    if (ZP.Net.NetSystem.IsServer || board == null) return true;
                    if (ItemForgePlugin.Instance != null)
                        ItemForgePlugin.Instance.ApplyHostUnstuckSync(board, caster, flags);
                    return true;
                }

                if (msgType == MSG_HOST_EXEC_SYNC)
                {
                    if (ZP.Net.NetSystem.IsServer || caster == null) return true;
                    ForgeAimSession.CancelClientCastFallback();
                    bool isTrojan = (flags & 1) != 0;
                    bool consumeInv = (flags & 2) != 0;
                    if (isTrojan)
                    {
                        TrojanEntry trojan;
                        if (TrojanItemManager.TryTrigger(caster, itemIndex, out trojan))
                        {
                            ForgeRand.BeginSeed(seedOrVal);
                            try { TrojanItemManager.Detonate(caster, itemIndex, trojan, false, true); }
                            finally { ForgeRand.EndSeed(); }
                        }
                        else
                        {
                            // 兜底防死锁：即使本地木马表未命中，也必须关闭背包并归还回合控制权
                            ForgeAimSession.HideInventoryUIOnly();
                            ItemForgePlugin.SetHasUsedItem(caster, true);
                            if (caster.LocalHealth > 0 && caster.PlayerState != BoardPlayerState.Dead && caster.PlayerState != BoardPlayerState.Dying)
                                ForgeAimSession.RestoreTurnControlFull(caster);
                        }
                        BoardNavigationHelper.SetCastingLock(caster, false);
                        return true;
                    }
                    var det = ItemForgePlugin.SafeGetItemDetails(itemIndex);
                    var def = det != null ? Forge.CachedDefs.FirstOrDefault(d => d != null && d.id == det.itemID) : null;
                    if (def != null)
                    {
                        var clientPlan = ForgeDecisionTape.TakeClientPlan(casterGid, itemIndex, seedOrVal);
                        ForgeDecisionTape.BeginActivePlan(clientPlan);
                        try { ForgeAimSession.ExecuteAuthoritativeCast(caster, def, itemIndex, target, seedOrVal, false); }
                        finally { ForgeDecisionTape.EndActivePlan(); }
                    }
                    else
                    {
                        ForgeAimSession.HideInventoryUIOnly();
                        BoardNavigationHelper.SetCastingLock(caster, false);
                        if (caster.LocalHealth > 0 && caster.PlayerState != BoardPlayerState.Dead && caster.PlayerState != BoardPlayerState.Dying)
                            ForgeAimSession.RestoreTurnControlFull(caster);
                    }
                    return true;
                }

                if (msgType == MSG_EXTRA_TURN_CONSUME)
                {
                    if (ZP.Net.NetSystem.IsServer || caster == null) return true;
                    TurnStatusManager.TryConsumeExtraTurn(caster);
                    string pName = caster.GamePlayer != null ? caster.GamePlayer.Name : "玩家";
                    NativeAssetVault.EnsureHarvested();
                    NativeAssetVault.PlayClip(NativeAssetVault.RocketClip, caster.MidPoint, 1.3f, 0.9f);
                    NativeAssetVault.ShowBanner("时间管理大师! " + pName + " 触发再动一回合!", LargeTextType.Neutral, 2.2f);
                    NativeAssetVault.PopWorldText(caster, "再动一回合!!", WorldTextType.GiveGold, 2.1f);
                    return true;
                }

                if (msgType == MSG_MINE_DETONATE)
                {
                    if (ZP.Net.NetSystem.IsServer || caster == null) return true;
                    BoardMineManager.ApplyDetonationFromHost(caster, itemIndex, seedOrVal, flags, targetGid);
                    return true;
                }

                if (msgType == MSG_TOLL_TRIGGER)
                {
                    if (ZP.Net.NetSystem.IsServer || caster == null) return true;
                    BoardMineManager.ApplyTollFromHost(caster, itemIndex, targetGid, seedOrVal);
                    return true;
                }

                if (msgType == MSG_COMPANION_STATE_REQ)
                {
                    if (!ZP.Net.NetSystem.IsServer || board == null) return true;
                    // P0-7: 响应客机拉取（含切小游戏返场与中途断线重连）时一并下发握手、扩展玩法配置与伴生存档全量快照
                    BroadcastHandshakeIfNeeded(board, true);
                    ForgeCompanionSave.BroadcastCurrentStateToClients(board);
                    return true;
                }

                if (msgType == MSG_EXACT_DICE_REQ)
                {
                    if (!ZP.Net.NetSystem.IsServer || caster == null) return true;
                    if (sender != null && caster.GamePlayer != null && caster.GamePlayer.NetOwner != null && caster.GamePlayer.NetOwner != sender)
                        return true;
                    int clamped = Mathf.Clamp(seedOrVal, 1, 12);
                    TurnStatusManager.ApplyStatus(caster, caster, "exact_dice", 1, clamped);
                    ForgeDiagnostics.Record("ExactDice", "host accepted choice caster=" + (caster.GamePlayer != null ? caster.GamePlayer.Name : "player") + " steps=" + clamped);
                    SendPayload(board, Pack(MSG_EXACT_DICE_SYNC, casterGid, 0, -1, clamped, 0));
                    return true;
                }

                if (msgType == MSG_EXACT_DICE_SYNC)
                {
                    if (ZP.Net.NetSystem.IsServer || caster == null) return true;
                    int clamped = Mathf.Clamp(seedOrVal, 1, 12);
                    TurnStatusManager.ApplyStatus(caster, caster, "exact_dice", 1, clamped);
                    ForgeDiagnostics.Record("ExactDice", "guest synced choice caster=" + (caster.GamePlayer != null ? caster.GamePlayer.Name : "player") + " steps=" + clamped);
                    ExactDiceSession.OnHostSyncAck(caster, clamped);
                    return true;
                }

                if (msgType == MSG_BOARD_MODES_ACT_REQ)
                {
                    if (!ZP.Net.NetSystem.IsServer || caster == null || board == null) return true;
                    BoardModesManager.HandleClientActionRequest(board, sender, caster, flags, itemIndex);
                    return true;
                }
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] ForgeNetSync packet error: " + e.Message);
            }
            return true;
        }
    }

    // ============================ 统一镜头导演（确保所有演出都切视角可见 · N5/N6/N7 加固） ============================
    internal static class BoardCameraDirector
    {
        private static Coroutine _activeFocus;
        private static float _savedDist = 1f;
        private static float _savedAngle = 45f;
        private static bool _hasSavedDefault;
        private static float _enemyFocusLockUntil;

        internal static float DefaultDist { get { return _savedDist > 0.2f ? _savedDist : 1f; } }
        internal static float DefaultAngle { get { return _savedAngle > 10f ? _savedAngle : 45f; } }

        internal static void Reset()
        {
            if (_activeFocus != null && ItemForgePlugin.Instance != null)
            {
                try { ItemForgePlugin.Instance.StopCoroutine(_activeFocus); } catch { }
            }
            _activeFocus = null;
            _enemyFocusLockUntil = 0f;
        }

        internal static void ResetMatchDefaults()
        {
            Reset();
            _savedDist = 1f;
            _savedAngle = 45f;
            _hasSavedDefault = false;
        }

        internal static void SaveDefault()
        {
            var board = GameManager.Board;
            if (board == null || board.Camera == null) return;
            // 仅在非瞄准、非全图俯瞰演出期间记录地图默认镜头（兼容创意工坊 60°~88° 俯视地图配置）
            if (_hasSavedDefault && (ForgeAimSession.Active || _activeFocus != null || board.Camera.TargetDistanceScale >= 1.8f))
                return;
            float nextDist;
            float nextAngle;
            TurnControlState.NormalizeBoardCameraDefaults(
                board.Camera.TargetDistanceScale,
                board.Camera.TargetCameraAngle,
                _savedDist,
                _savedAngle,
                out nextDist,
                out nextAngle
            );
            _savedDist = nextDist;
            _savedAngle = nextAngle;
            _hasSavedDefault = true;
        }

        internal static void RestoreDefaultZoom(GameBoardController board)
        {
            if (board == null || board.Camera == null) return;
            board.Camera.TargetDistanceScale = DefaultDist;
            board.Camera.TargetCameraAngle = DefaultAngle;
        }

        internal static void RestoreDefaultCamera(GameBoardController board, Transform target)
        {
            if (board == null || board.Camera == null) return;
            if (target != null)
                board.Camera.SetTrackedObject(target, Vector3.zero);
            RestoreDefaultZoom(board);
        }

        /// <summary>按当前地图默认镜距与俯角做相对缩放/微调，彻底兼容创意工坊自定义高俯视/低角度镜头</summary>
        internal static void FocusRelative(GameBoardController board, Transform target, float distMultiplier, float angleDelta)
        {
            if (board == null || board.Camera == null) return;
            if (target != null)
                board.Camera.SetTrackedObject(target, Vector3.zero);
            float d;
            float a;
            TurnControlState.ComputeRelativeFocusCamera(DefaultDist, DefaultAngle, distMultiplier, angleDelta, out d, out a);
            board.Camera.TargetDistanceScale = d;
            board.Camera.TargetCameraAngle = a;
        }

        /// <summary>N6: 计算当前棋盘活跃节点的真实几何中心，用于居中全图俯瞰</summary>
        internal static Vector3 ComputeMapCenter(GameBoardController board, BoardPlayer fallback)
        {
            if (board != null && board.BoardNodes != null && board.BoardNodes.Length > 0)
            {
                bool any = false;
                Vector3 min = Vector3.zero;
                Vector3 max = Vector3.zero;
                for (int i = 0; i < board.BoardNodes.Length; i++)
                {
                    var n = board.BoardNodes[i];
                    if (n == null || !n.EnabledState || n.CurrentNodeType == BoardNodeType.Graveyard) continue;
                    Vector3 p = n.transform.position;
                    if (!any) { min = p; max = p; any = true; }
                    else { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                }
                if (any) return (min + max) * 0.5f;
            }
            if (board != null && board.BoardPlayers != null && board.BoardPlayers.Count > 0)
            {
                Vector3 sum = Vector3.zero;
                int c = 0;
                for (int i = 0; i < board.BoardPlayers.Count; i++)
                {
                    if (board.BoardPlayers[i] != null) { sum += board.BoardPlayers[i].transform.position; c++; }
                }
                if (c > 0) return sum / c;
            }
            return fallback != null ? fallback.transform.position : Vector3.zero;
        }

        internal static void MoveToMapOverview(GameBoardController board, BoardPlayer fallback, float distScale = 2.3f, float angle = 62f)
        {
            if (board == null || board.Camera == null) return;
            Vector3 center = ComputeMapCenter(board, fallback);
            float ovDist;
            float ovAngle;
            TurnControlState.ComputeOverviewCamera(DefaultDist, DefaultAngle, distScale, angle, out ovDist, out ovAngle);
            board.Camera.SetTrackedObject(null, Vector3.zero);
            board.Camera.MoveTo(center);
            board.Camera.TargetDistanceScale = ovDist;
            board.Camera.TargetCameraAngle = ovAngle;
        }

        internal static void FocusTarget(BoardPlayer actorToReturn, Transform focusTarget, float holdSec, float distScale, float angle, float shake)
        {
            if (ItemForgePlugin.Instance == null) return;
            // N7: 复合连招中若刚刚切到敌方受击特写，后续同帧的“自身增益”步骤不抢断敌方镜头
            bool isSelfFocus = actorToReturn != null && focusTarget == actorToReturn.transform;
            if (isSelfFocus && Time.unscaledTime < _enemyFocusLockUntil) return;
            if (!isSelfFocus && focusTarget != null)
                _enemyFocusLockUntil = Time.unscaledTime + Mathf.Min(1.2f, Mathf.Max(0.5f, holdSec * 0.7f));

            if (_activeFocus != null) ItemForgePlugin.Instance.StopCoroutine(_activeFocus);
            _activeFocus = ItemForgePlugin.Instance.StartCoroutine(CoFocus(actorToReturn, focusTarget, false, holdSec, distScale, angle, shake));
        }

        internal static void FocusGlobal(BoardPlayer actorToReturn, float holdSec, float shake)
        {
            if (ItemForgePlugin.Instance == null) return;
            _enemyFocusLockUntil = Time.unscaledTime + Mathf.Min(1.2f, Mathf.Max(0.5f, holdSec * 0.6f));
            if (_activeFocus != null) ItemForgePlugin.Instance.StopCoroutine(_activeFocus);
            _activeFocus = ItemForgePlugin.Instance.StartCoroutine(CoFocus(actorToReturn, null, true, holdSec, 2.25f, 62f, shake));
        }

        internal static void Shake(float strength)
        {
            var board = GameManager.Board;
            if (board != null && board.Camera != null && strength > 0f)
                board.Camera.AddShake(strength);
        }

        private static IEnumerator CoFocus(BoardPlayer returnTo, Transform focusTarget, bool isGlobalOverview, float holdSec, float distScale, float angle, float shake)
        {
            var board = GameManager.Board;
            if (board != null && board.Camera != null)
            {
                if (isGlobalOverview)
                {
                    MoveToMapOverview(board, returnTo, distScale, angle);
                }
                else if (focusTarget != null)
                {
                    FocusRelative(board, focusTarget, distScale, angle - 45f);
                }
                if (shake > 0f) board.Camera.AddShake(shake);
            }

            float scaledHold = TurnControlState.ComputeScaledRealDelay(Mathf.Max(0.4f, holdSec), Time.timeScale);
            yield return new WaitForSecondsRealtime(Mathf.Max(0.3f, scaledHold));

            // N5: 仅在仍为同一玩家回合、无原生棋盘动作排队/死亡复活、未切进 ViewingMap / 原生交互弹窗、且无瞄准/异步演出时归位镜头
            if (!ForgeAimSession.Active && !BoardNavigationHelper.IsBusy(returnTo) && returnTo != null && board != null && board.Camera != null
                && board.CurPlayer == returnTo
                && board.CurActionType == BoardActionType.NoAction
                && !BoardNavigationHelper.IsRespawning(returnTo)
                && returnTo.LocalHealth > 0
                && returnTo.PlayerState != BoardPlayerState.Dead
                && returnTo.PlayerState != BoardPlayerState.Dying
                && returnTo.PlayerState != BoardPlayerState.Ragdolling
                && returnTo.PlayerState != BoardPlayerState.MoveOffset
                && returnTo.PlayerState != BoardPlayerState.ViewingMap
                && returnTo.PlayerState != BoardPlayerState.Interacting
                && returnTo.PlayerState != BoardPlayerState.MakingInteractionChoice)
            {
                RestoreDefaultCamera(board, returnTo.transform);
            }
            _activeFocus = null;
        }
    }

    // ============================ 游戏原生 VFX / 音效 / 仙人掌反制资产库 (v4.1) ============================
    internal static class NativeAssetVault
    {
        private static bool _harvested;
        internal static GameObject ExplosionPrefab;
        internal static GameObject ImpactPrefab;
        internal static GameObject SmokeTrailPrefab;
        internal static GameObject TargeterRingPrefab;
        internal static GameObject FlyingKeyPrefab;

        internal static AudioClip ExplosionClip;
        internal static AudioClip RocketClip;
        internal static AudioClip FuseClip;
        internal static AudioClip ShotgunClip;
        internal static AudioClip WooshClip;
        internal static AudioClip SwingClip;
        internal static AudioClip ElectricClip;
        internal static AudioClip PunchImpactClip;
        internal static AudioClip PunchWooshClip;
        internal static AudioClip SpringPopClip;

        internal static void EnsureHarvested()
        {
            if (_harvested && ExplosionPrefab != null) return;
            try
            {
                var il = GameManager.ItemList;
                if (il == null || il.items == null) return;
                foreach (var det in il.items)
                {
                    if (det == null) continue;
                    var pf = det.prefab;
                    var held = det.heldPrefab;

                    if (pf != null)
                    {
                        var rk = pf.GetComponent<RocketSkewerItem>();
                        if (rk != null)
                        {
                            if (rk.explosionPrefab != null) ExplosionPrefab = rk.explosionPrefab;
                            if (rk.explosion != null) ExplosionClip = rk.explosion;
                            if (rk.rocketSound != null) RocketClip = rk.rocketSound;
                            if (rk.fuseSound != null) FuseClip = rk.fuseSound;
                        }
                        var sg = pf.GetComponent<ShotgunItem>();
                        if (sg != null)
                        {
                            if (sg.shotgunFire != null) ShotgunClip = sg.shotgunFire;
                            if (sg.smokeTrailPrefab != null) SmokeTrailPrefab = sg.smokeTrailPrefab;
                        }
                        var mg = pf.GetComponent<MagnetItem>();
                        if (mg != null)
                        {
                            if (mg.goldFlyingPrefab != null) FlyingKeyPrefab = mg.goldFlyingPrefab;
                            if (mg.electricStaticClip != null) ElectricClip = mg.electricStaticClip;
                        }
                        var nb = pf.GetComponent<NukeBarrelItem>();
                        if (nb != null && nb.wooshClip != null) WooshClip = nb.wooshClip;

                        var wb = pf.GetComponent<WreckingBallItem>();
                        if (wb != null)
                        {
                            if (wb.swingClip != null) SwingClip = wb.swingClip;
                            if (wb.wreckingBallTargeter != null) TargeterRingPrefab = wb.wreckingBallTargeter;
                        }
                    }

                    if (held != null)
                    {
                        var pg = held.GetComponentInChildren<PunchingGlove>(true);
                        if (pg != null)
                        {
                            var fImpFx = AccessTools.Field(typeof(PunchingGlove), "m_impactEffect");
                            var fImp = AccessTools.Field(typeof(PunchingGlove), "m_impact");
                            var fWoosh = AccessTools.Field(typeof(PunchingGlove), "m_woosh");
                            var fPop = AccessTools.Field(typeof(PunchingGlove), "m_pressureRelease");
                            if (fImpFx != null) ImpactPrefab = fImpFx.GetValue(pg) as GameObject ?? ImpactPrefab;
                            if (fImp != null) PunchImpactClip = fImp.GetValue(pg) as AudioClip ?? PunchImpactClip;
                            if (fWoosh != null) PunchWooshClip = fWoosh.GetValue(pg) as AudioClip ?? PunchWooshClip;
                            if (fPop != null) SpringPopClip = fPop.GetValue(pg) as AudioClip ?? SpringPopClip;
                        }
                    }
                }
                _harvested = true;
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] NativeAssetVault harvest: " + e.Message); }
        }

        internal static void SpawnExplosion(Vector3 pos, float scale = 1f, float vol = 0.9f)
        {
            EnsureHarvested();
            try
            {
                if (ExplosionPrefab != null)
                {
                    var fx = UnityEngine.Object.Instantiate(ExplosionPrefab, pos, Quaternion.identity);
                    ChaosVisuals.AttachToBoardWorld(fx);
                    if (Mathf.Abs(scale - 1f) > 0.05f) fx.transform.localScale *= scale;
                    UnityEngine.Object.Destroy(fx, 4.0f);
                }
                if (ExplosionClip != null) ChaosVisuals.PlayPitchedClip(ExplosionClip, pos, 1f, Mathf.Clamp(vol, 0.1f, 0.9f));
            }
            catch { }
        }

        internal static void SpawnImpact(Vector3 pos, float vol = 0.9f)
        {
            EnsureHarvested();
            try
            {
                if (ImpactPrefab != null)
                {
                    var fx = UnityEngine.Object.Instantiate(ImpactPrefab, pos, Quaternion.identity);
                    ChaosVisuals.AttachToBoardWorld(fx);
                    UnityEngine.Object.Destroy(fx, 2.5f);
                }
                if (PunchImpactClip != null) ChaosVisuals.PlayPitchedClip(PunchImpactClip, pos, 1f, Mathf.Clamp(vol, 0.1f, 0.9f));
            }
            catch { }
        }

        internal static void SpawnBulletTrail(Vector3 start, Vector3 end)
        {
            EnsureHarvested();
            try
            {
                if (ShotgunClip != null) ChaosVisuals.PlayPitchedClip(ShotgunClip, start, 1f, 0.85f);
                if (SmokeTrailPrefab != null)
                {
                    var dir = end - start;
                    var rot = dir.sqrMagnitude > 0.01f ? Quaternion.LookRotation(dir.normalized) : Quaternion.identity;
                    var trail = UnityEngine.Object.Instantiate(SmokeTrailPrefab, start, rot);
                    ChaosVisuals.AttachToBoardWorld(trail);
                    var lr = trail.GetComponentInChildren<LineRenderer>();
                    if (lr != null) { lr.positionCount = 2; lr.SetPosition(0, start); lr.SetPosition(1, end); }
                    UnityEngine.Object.Destroy(trail, 2.0f);
                }
            }
            catch { }
        }

        internal static GameObject SpawnGroundTargeter(Vector3 pos)
        {
            EnsureHarvested();
            try
            {
                if (TargeterRingPrefab != null)
                {
                    var ring = UnityEngine.Object.Instantiate(TargeterRingPrefab, pos + Vector3.up * 0.15f, Quaternion.identity);
                    ChaosVisuals.AttachToBoardWorld(ring);
                    return ring;
                }
            }
            catch { }
            return null;
        }

        internal static void PlayClip(AudioClip clip, Vector3 pos, float pitch = 1f, float vol = 0.9f)
        {
            if (clip == null) return;
            ChaosVisuals.PlayPitchedClip(clip, pos, pitch, vol);
        }

        /// <summary>原生战术仙人掌反制：若目标套着官方仙人掌，先震碎仙人掌并吸收本次击飞/砸击/诅咒，与官方武器完全一致！</summary>
        internal static bool TryConsumeCactusShield(BoardPlayer target, Vector3 origin, float force = 12f)
        {
            if (target == null) return false;
            try
            {
                if (target.CactusScript != null)
                {
                    target.RemoveCactus(origin, force);
                    SpawnImpact(target.MidPoint, 0.85f);
                    PopWorldText(target, "仙人掌格挡!", WorldTextType.SwiftShootersGood, 1.8f);
                    BoardCameraDirector.Shake(0.45f);
                    ForgeDiagnostics.Record("DamageBlock", "reason=CactusShield victim=" + (target.GamePlayer != null ? target.GamePlayer.Name : "player"));
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>安全套上原生仙人掌：原版 EquipCactus 不检查既有 CactusScript 会重复 Instantiate 泄漏僵尸仙人掌模型，且不应叠加在原版礼盒或电磁囚禁玩家身上</summary>
        internal static bool SafeEquipCactus(BoardPlayer target)
        {
            if (target == null || target.LocalHealth <= 0 ||
                target.PlayerState == BoardPlayerState.Dead || target.PlayerState == BoardPlayerState.Dying ||
                target.TwitchMapEvent)
                return false;
            if (target.CactusScript != null || target.PresentScript != null)
                return false;
            try
            {
                target.EquipCactus();
                TurnStatusManager.RecomputePlayerState(target);
                return true;
            }
            catch { return false; }
        }

        /// <summary>在玩家头顶弹出游戏官方 3D 飘字（伤害/回血/钥匙/状态触发）</summary>
        internal static void PopWorldText(BoardPlayer target, string text, WorldTextType type = WorldTextType.Damage, float life = 1.8f)
        {
            if (target == null || string.IsNullOrEmpty(text)) return;
            try
            {
                var ui = GameManager.UIController;
                if (ui != null)
                    ui.SpawnWorldText(text, target.transform.position + Vector3.up * 2.2f, life, type, 0.35f, null, false);
            }
            catch { }
        }

        private static readonly Queue<KeyValuePair<string, LargeTextType>> _bannerQueue = new Queue<KeyValuePair<string, LargeTextType>>();
        private static bool _bannerPumpRunning;
        private static Coroutine _bannerPumpCoro;

        internal static void ClearBannerQueue()
        {
            _bannerQueue.Clear();
            if (_bannerPumpCoro != null && ItemForgePlugin.Instance != null)
            {
                try { ItemForgePlugin.Instance.StopCoroutine(_bannerPumpCoro); } catch { }
            }
            _bannerPumpCoro = null;
            _bannerPumpRunning = false;
        }

        /// <summary>OPT-03: 游戏官方居中大横幅（带轻量队列，避免 3 段连招同帧硬覆盖吞字）</summary>
        internal static void ShowBanner(string text, LargeTextType type = LargeTextType.Neutral, float life = 2.0f)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                if (ItemForgePlugin.Instance == null)
                {
                    var ui = GameManager.UIController;
                    if (ui != null) ui.ShowLargeText(text, type, life, false, false);
                    return;
                }
                if (_bannerQueue.Count >= 3) _bannerQueue.Dequeue();
                _bannerQueue.Enqueue(new KeyValuePair<string, LargeTextType>(text, type));
                if (!_bannerPumpRunning)
                {
                    _bannerPumpRunning = true;
                    _bannerPumpCoro = ItemForgePlugin.Instance.StartCoroutine(CoPumpBanners(Mathf.Clamp(life, 1.2f, 2.8f)));
                }
            }
            catch { }
        }

        private static IEnumerator CoPumpBanners(float defaultLife)
        {
            try
            {
                while (_bannerQueue.Count > 0)
                {
                    var next = _bannerQueue.Dequeue();
                    try
                    {
                        var ui = GameManager.UIController;
                        if (ui != null) ui.ShowLargeText(next.Key, next.Value, defaultLife, false, false);
                    }
                    catch { }
                    if (_bannerQueue.Count > 0)
                        yield return new WaitForSecondsRealtime(1.15f);
                }
            }
            finally
            {
                _bannerPumpCoro = null;
                _bannerPumpRunning = false;
            }
        }

        /// <summary>飞出游戏官方 3D 旋转钥匙模型（用于偷钥匙/劫富济贫/轮盘赏金可视化）</summary>
        internal static void SpawnFlyingKeys(Vector3 from, Vector3 to, int count)
        {
            EnsureHarvested();
            if (ItemForgePlugin.Instance == null || count <= 0) return;
            ItemForgePlugin.Instance.StartCoroutine(CoFlyKeys(from, to, Mathf.Clamp(count, 1, 8)));
        }

        private static IEnumerator CoFlyKeys(Vector3 from, Vector3 to, int count)
        {
            int fxGen = BoardNavigationHelper.SessionGeneration;
            var objs = new List<GameObject>();
            var starts = new List<Vector3>();
            try
            {
                if (ChaosVisuals.IsBoardExplicitlyDisabled) yield break;
                for (int i = 0; i < count; i++)
                {
                    Vector3 jitter = new Vector3(UnityEngine.Random.Range(-0.7f, 0.7f), UnityEngine.Random.Range(0.4f, 1.2f), UnityEngine.Random.Range(-0.7f, 0.7f));
                    GameObject go;
                    if (FlyingKeyPrefab != null)
                    {
                        go = UnityEngine.Object.Instantiate(FlyingKeyPrefab, from + jitter, Quaternion.identity);
                        foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>()) mb.enabled = false;
                    }
                    else
                    {
                        go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                        var col = go.GetComponent<Collider>();
                        if (col != null) UnityEngine.Object.Destroy(col);
                        go.transform.position = from + jitter;
                        go.transform.localScale = Vector3.one * 0.35f;
                        var r = go.GetComponent<Renderer>();
                        if (r != null) r.sharedMaterial = ForgeMaterialPool.GetOrCreate(new Color(1f, 0.82f, 0.12f), true);
                    }
                    ChaosVisuals.AttachToBoardWorld(go);
                    objs.Add(go);
                    starts.Add(from + jitter);
                }

                float t = 0f;
                float dur = 0.65f;
                while (t < dur && fxGen == BoardNavigationHelper.SessionGeneration && !ChaosVisuals.IsBoardExplicitlyDisabled)
                {
                    t += Time.deltaTime;
                    float u = Mathf.Clamp01(t / dur);
                    float smooth = Mathf.SmoothStep(0f, 1f, u);
                    for (int i = 0; i < objs.Count; i++)
                    {
                        if (objs[i] == null) continue;
                        Vector3 p = Vector3.Lerp(starts[i], to + Vector3.up * 1.1f, smooth);
                        p.y += Mathf.Sin(u * Mathf.PI) * (3.2f + (i % 3) * 0.6f);
                        objs[i].transform.position = p;
                        objs[i].transform.Rotate(Vector3.up, 540f * Time.deltaTime);
                    }
                    yield return null;
                }
            }
            finally
            {
                for (int i = 0; i < objs.Count; i++)
                    if (objs[i] != null) UnityEngine.Object.Destroy(objs[i]);
            }
        }
    }

    // ============================ 原生棋盘导航、传送门与格子事件联动引擎 (v4.1 / Phase 1 统一状态机) ============================
    internal static class BoardNavigationHelper
    {
        internal static readonly TurnControlState Coordinator = new TurnControlState();

        internal static int ActiveAsyncEffects { get { return Coordinator.ActiveAsyncEffects; } }
        internal static bool IsForgeInteractionActive { get { return Coordinator.IsInteractionActive; } }
        internal static int TurnActionEpoch { get { return Coordinator.TurnActionEpoch; } }
        internal static int SessionGeneration { get { return Coordinator.SessionGeneration; } }

        internal static void BumpEpoch() { Coordinator.BumpEpoch(); }
        internal static void MarkHitDiceInCurrentEpoch() { Coordinator.MarkHitDiceInCurrentEpoch(); }
        internal static bool HasHitDiceInEpoch(int epoch) { return Coordinator.HasHitDiceInEpoch(epoch); }

        /// <summary>
        /// 统一判定当前玩家是否仍处于“摇骰前可恢复 GetTurnInput”的安全状态（委托给纯逻辑 TurnControlState）。
        /// </summary>
        internal static bool CanRestoreTurnInput(BoardPlayer owner, GameBoardController board, int epoch, bool allowCompletedInteraction)
        {
            if (owner == null || board == null) return false;
            TurnRecoveryContext ctx;
            ctx.ExpectedEpoch = epoch;
            ctx.ExpectedSessionGen = Coordinator.SessionGeneration;
            ctx.IsBoardPlayTurns = board.BoardState == GameBoardState.PlayTurns;
            ctx.IsCurrentPlayer = board.CurPlayer == owner;
            ctx.IsPlayerDeadOrDying = owner.LocalHealth <= 0 || owner.PlayerState == BoardPlayerState.Dead || owner.PlayerState == BoardPlayerState.Dying;
            ctx.HasMoveStepsRemaining = owner.MoveStepsRemaining > 0;
            ctx.IsInNativeInteraction = owner.IsInInteractionSession;
            ctx.IsBoardActionBusy = board.CurActionType != BoardActionType.NoAction;
            ctx.IsPlayerInNativeTransientState = Coordinator.IsTransientNativeState((int)owner.PlayerState);
            ctx.IsPlayerRespawning = IsRespawning(owner);
            ctx.PlayerStateCode = (int)owner.PlayerState;
            ctx.AllowCompletedInteraction = allowCompletedInteraction;
            return Coordinator.CanRestoreTurnInput(ctx);
        }

        internal static int BeginAsyncEffect() { return Coordinator.BeginAsyncLease(-1).SessionGen; }
        internal static void EndAsyncEffect() { Coordinator.EndAsyncLease(Coordinator.SessionGeneration); }
        internal static void EndAsyncEffectScoped(int gen) { Coordinator.EndAsyncLease(gen); }

        internal static int BeginInteractionLease(BoardPlayer p)
        {
            short gid = p != null ? TurnStatusManager.KeyOf(p) : (short)-1;
            return Coordinator.BeginInteractionLease(gid).SessionGen;
        }
        internal static void EndInteractionLease(int gen) { Coordinator.EndInteractionLease(gen); }

        internal static void SetReverseWalking(BoardPlayer p, bool active)
        {
            if (p == null) return;
            Coordinator.SetReverseWalking(TurnStatusManager.KeyOf(p), active);
        }

        internal static bool IsReverseWalking(BoardPlayer p)
        {
            if (p == null) return false;
            return Coordinator.IsReverseWalking(TurnStatusManager.KeyOf(p));
        }

        internal static void SetCustomFlight(BoardPlayer p, bool active)
        {
            if (p == null) return;
            Coordinator.SetCustomFlight(TurnStatusManager.KeyOf(p), active);
        }

        internal static bool IsCustomFlight(BoardPlayer p)
        {
            if (p == null) return false;
            return Coordinator.IsCustomFlight(TurnStatusManager.KeyOf(p));
        }

        internal static void SetCastingLock(BoardPlayer p, bool active)
        {
            if (p == null) return;
            Coordinator.SetCastingLock(TurnStatusManager.KeyOf(p), active);
        }

        internal static bool IsCastingLocked(BoardPlayer p)
        {
            if (p == null) return false;
            return Coordinator.IsCastingLocked(TurnStatusManager.KeyOf(p));
        }

        internal static void SetRespawning(BoardPlayer p, bool active)
        {
            if (p == null) return;
            Coordinator.SetRespawning(TurnStatusManager.KeyOf(p), active);
        }

        internal static bool IsRespawning(BoardPlayer p)
        {
            if (p == null) return false;
            return Coordinator.IsRespawning(TurnStatusManager.KeyOf(p));
        }

        /// <summary>
        /// 精确追踪原生 BoardPlayer.StartRespawn() 协程完整生命周期（含中途 WaitForSeconds 1s/2s 的 Idle 空窗期）：
        /// 1. 在整个墓地坠落+走位期间保持 IsRespawning=true，防止 CoRecoverDeadTurnOwner/CoRestoreTurnOnly 提前抢跑撞毁复活流程；
        /// 2. 若某端因地图墓地高度或帧率差导致 StartRespawn 晚于 ActionKillPlayer Step 5 完成且被残留成 Idle，结束瞬间自动纠偏回 GetTurnInput 并恢复骰子显示。
        /// </summary>
        internal static IEnumerator WrapStartRespawn(BoardPlayer player, IEnumerator inner)
        {
            if (inner == null) yield break;
            int sessionGen = SessionGeneration;
            if (player != null) SetRespawning(player, true);
            try
            {
                while (inner.MoveNext())
                    yield return inner.Current;
            }
            finally
            {
                if (sessionGen == SessionGeneration && player != null)
                {
                    SetRespawning(player, false);
                    try
                    {
                        var board = GameManager.Board;
                        int curEpoch = TurnActionEpoch;
                        if (board != null && board.BoardState == GameBoardState.PlayTurns && board.CurPlayer == player &&
                            player.LocalHealth > 0 && player.PlayerState != BoardPlayerState.Dead && player.PlayerState != BoardPlayerState.Dying &&
                            !HasHitDiceInEpoch(curEpoch) && player.MoveStepsRemaining <= 0 &&
                            !TurnStatusManager.IsCurrentTurnSkipped(curEpoch) && !player.IsInInteractionSession)
                        {
                            if (player.PlayerState == BoardPlayerState.Idle)
                            {
                                player.SetState(BoardPlayerState.GetTurnInput, false);
                                ForgeDiagnostics.Record("RespawnHeal", "healed post-StartRespawn Idle -> GetTurnInput for " + (player.GamePlayer != null ? player.GamePlayer.Name : "player"));
                            }
                            if (player.IsRollingDice && player.diceEffect != null && !player.diceEffect.gameObject.activeSelf)
                                player.diceEffect.gameObject.SetActive(true);
                            if (player.PlayerState == BoardPlayerState.GetTurnInput && player.IsRollingDice &&
                                player.GamePlayer != null && player.GamePlayer.IsLocalPlayer && !player.GamePlayer.IsAI)
                            {
                                var ui = GameManager.UIController;
                                if (ui != null)
                                {
                                    ui.SetInputPlayer(player.GamePlayer);
                                    ui.SetInputStatus(true);
                                    ui.ShowBoardControls();
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        internal static void ResetAsyncState()
        {
            Coordinator.ResetAsyncState();
        }

        internal static bool IsBusy(BoardPlayer p)
        {
            if (p == null) return Coordinator.IsBusy(false, TurnControlState.STATE_IDLE, -1);
            return Coordinator.IsBusy(p.IsInInteractionSession, (int)p.PlayerState, TurnStatusManager.KeyOf(p));
        }

        /// <summary>只挑选可站立的真实棋盘格（自动过滤 Pathing 拐点、Graveyard 墓地与禁用格；兼容所有创意工坊自定义格）</summary>
        internal static List<BoardNode> GetPlayableNodes(GameBoardController board)
        {
            var res = new List<BoardNode>();
            if (board == null || board.BoardNodes == null) return res;
            foreach (var n in board.BoardNodes)
            {
                if (n == null || !n.EnabledState) continue;
                if (n.CurrentNodeType == BoardNodeType.Pathing || n.CurrentNodeType == BoardNodeType.Graveyard) continue;
                res.Add(n);
            }
            if (res.Count == 0)
            {
                foreach (var n in board.BoardNodes)
                    if (n != null && n.CurrentNodeType != BoardNodeType.Pathing) res.Add(n);
            }
            return res;
        }

        /// <summary>精准定位真实激活中的宝箱/奖杯格（支持原版多宝箱与创意工坊地图）</summary>
        internal static BoardNode GetRealGoalNode(GameBoardController board)
        {
            if (board == null) return null;
            if (board.GoalNode != null && board.GoalNode.Length > 0)
            {
                for (int i = 0; i < board.GoalNode.Length; i++)
                {
                    var g = board.GoalNode[i];
                    if (g != null && g.EnabledState && (board.goalIsReal == null || i >= board.goalIsReal.Length || board.goalIsReal[i]))
                        return g;
                }
                for (int i = 0; i < board.GoalNode.Length; i++)
                {
                    if (board.GoalNode[i] != null && board.GoalNode[i].EnabledState)
                        return board.GoalNode[i];
                }
            }
            if (board.BoardNodes != null)
            {
                foreach (var n in board.BoardNodes)
                    if (n != null && n.EnabledState && n.CurrentNodeType == BoardNodeType.Trophy)
                        return n;
            }
            return null;
        }

        internal static void SyncPlayerSlotAndDice(BoardPlayer p)
        {
            if (p == null) return;
            try
            {
                if (p.CurrentNode != null)
                {
                    Vector3 slotPos = p.CurrentNode.GetPlayersSlotPosition(p);
                    p.transform.position = slotPos;
                }
                if (p.diceEffect != null)
                    p.diceEffect.startPos = p.DicePosition();
            }
            catch { }
        }

        /// <summary>S05: 安全筛选可倒车行走的后退节点（过滤禁用连线、墓地与单向大炮/传送门，兼容双向连线）</summary>
        internal static List<BoardNode> GetWalkableBackNodes(BoardNode node)
        {
            var result = new List<BoardNode>();
            if (node == null || node.nodeConnections == null) return result;
            for (int i = 0; i < node.nodeConnections.Length; i++)
            {
                var c = node.nodeConnections[i];
                if (c == null || !c.IsEnabled || c.node == null) continue;
                if (!c.node.EnabledState || c.node.CurrentNodeType == BoardNodeType.Graveyard) continue;
                bool isBackDir = c.connection_type == BoardNodeConnectionDirection.Back || c.connection_type == BoardNodeConnectionDirection.Both;
                bool isWalkable = c.transition == BoardNodeTransition.Walking || c.transition == BoardNodeTransition.Jumping;
                if (isBackDir && isWalkable && !result.Contains(c.node))
                    result.Add(c.node);
            }
            if (result.Count == 0)
            {
                for (int i = 0; i < node.nodeConnections.Length; i++)
                {
                    var c = node.nodeConnections[i];
                    if (c == null || !c.IsEnabled || c.node == null) continue;
                    if (!c.node.EnabledState || c.node.CurrentNodeType == BoardNodeType.Graveyard) continue;
                    if (c.connection_type == BoardNodeConnectionDirection.Back && !result.Contains(c.node))
                        result.Add(c.node);
                }
            }
            return result;
        }

        private static bool IsUnownedReaperNode(BoardNode node)
        {
            if (node == null || node.nodeEventType != BoardNodeEventType.Custom) return false;
            var rem = node.nodeEvent as RecruitEventManager;
            if (rem == null) return false;
            return rem.owners == null || !rem.owners.ContainsKey(node);
        }

        private static bool IsUnsafeItemPhaseInteraction(Interaction inter)
        {
            if (inter == null) return false;
            // 仅宝箱(TrophyInteraction)与武器库(WeaponGoalInteraction)在道具位移落格时安全可靠；
            // 收割者(ReaperInteract)、大炮(CannonInteraction)及通用选择弹窗(BoardPopupActionInteraction)在道具阶段拉起极易与背包/钥匙不足锁定按钮死锁
            return (inter is ReaperInteract) || (inter is CannonInteraction) || (inter is BoardPopupActionInteraction);
        }

        /// <summary>触发落地格子的真实交互（宝箱/奖杯弹窗、创意工坊买地/商店、加血/加钥匙/扣血/道具/地图事件）；isPassThrough=true 时仅触发路过交互（CurInteractionScript），绝不提前触发落格 OnEnter 事件</summary>
        internal static IEnumerator CoTriggerTileArrival(BoardPlayer landingPlayer, BoardNode node, bool allowInteractionPopup, bool triggeredBeforeRoll = false, bool isPassThrough = false)
        {
            if (landingPlayer == null || node == null) yield break;
            if (landingPlayer.LocalHealth <= 0 || landingPlayer.PlayerState == BoardPlayerState.Dead || landingPlayer.PlayerState == BoardPlayerState.Dying)
                yield break;

            var board = GameManager.Board;
            if (board == null) yield break;

            ForgeDiagnostics.RecordTileArrival(landingPlayer, node, allowInteractionPopup, triggeredBeforeRoll, isPassThrough);

            // 防止道具背包面板与格子交互/领地弹窗重叠抢焦点导致死锁
            try
            {
                var ui = GameManager.UIController;
                if (ui != null && ui.InventoryUI != null) ui.InventoryUI.Hide();
            }
            catch { }

            bool hasWorkshopEvent = node.modBoardSpace != null && node.modBoardSpace.HasBoardSpaceEvent();
            // P0-07: 由调用方显式指明是否为摇骰前道具触发（避免 MoveArc/Idle 瞬态导致 triggeredBeforeRoll 恒为 false）
            bool shouldResetModdedLand = triggeredBeforeRoll || (landingPlayer == board.CurPlayer && !IsReverseWalking(landingPlayer) && landingPlayer.PlayerState != BoardPlayerState.Moving);

            // 1. 优先检查原生/创意工坊交互脚本（如宝箱开奖杯、武器库、商店、买地/收租弹窗等）
            // P0-5: 倒车路过 (IsReverseWalking) 也必须拦截大炮/死神/弹窗，避免大炮改写坐标后被倒车协程拉回原路
            bool isItemPhaseDisplacement = triggeredBeforeRoll || IsReverseWalking(landingPlayer) || board.CurPlayer != landingPlayer || (!isPassThrough && landingPlayer.PlayerState != BoardPlayerState.Moving);
            if (allowInteractionPopup && node.CurHasInteraction && node.CurInteractionScript != null && board.CurPlayer == landingPlayer)
            {
                if (isItemPhaseDisplacement && IsUnsafeItemPhaseInteraction(node.CurInteractionScript))
                {
                    ForgeDiagnostics.Record("InteractionGuard", "Skip unsafe item-phase interaction " + node.CurInteractionScript.GetType().Name + " at Node#" + node.NodeID);
                }
                else
                {
                BoardCameraDirector.FocusRelative(board, landingPlayer.transform, 1.0f, 0f);
                int interGen = BeginInteractionLease(landingPlayer);
                try
                {
                    try
                    {
                        if (landingPlayer.IsInInteractionSession)
                            landingPlayer.AddInteractionToSession(node.CurInteractionScript);
                        else
                            landingPlayer.StartInteractionSession(node.CurInteractionScript);
                    }
                    catch (Exception e)
                    {
                        ForgeDiagnostics.RecordException("CoTriggerTileArrival.StartInteraction", e);
                        ItemForgePlugin.Log.LogWarning("[ItemForge] 触发格子交互异常: " + e.Message);
                        yield break;
                    }

                    float wait = 0f;
                    while (landingPlayer != null && landingPlayer.LocalHealth > 0 && interGen == BoardNavigationHelper.SessionGeneration)
                    {
                        bool boardActionBusy = board != null && (board.CurActionType != BoardActionType.NoAction || board.QueuedActionsCount > 0);
                        if (!TurnControlState.ShouldKeepInteractionLeaseWaiting(landingPlayer.IsInInteractionSession, boardActionBusy, wait, 45f, 90f))
                            break;
                        wait += Time.unscaledDeltaTime;
                        yield return null;
                    }
                    if (interGen != BoardNavigationHelper.SessionGeneration) yield break;
                    yield return new WaitForSeconds(0.25f);
                }
                finally
                {
                    EndInteractionLease(interGen);
                }
                // S03: 若为最终落格且非奖杯格且同时挂有创意工坊 OnEnter 逻辑，不提前中断，继续触发下方 StartOnLandEvent；路过中间格（isPassThrough）到此即止
                if (isPassThrough || !hasWorkshopEvent || node.CurrentNodeType == BoardNodeType.Trophy ||
                    landingPlayer == null || landingPlayer.LocalHealth <= 0 ||
                    landingPlayer.PlayerState == BoardPlayerState.Dead || landingPlayer.PlayerState == BoardPlayerState.Dying)
                {
                    yield break;
                }
                }
            }

            if (isPassThrough) yield break;

            // 2. 检查棋盘落地事件（加血/加钥匙/陷阱扣血/送道具/地图事件/创意工坊自定义事件）
            bool hasSimpleOrMapEvent = node.EnabledState
                && node.CurrentNodeType != BoardNodeType.Pathing
                && node.CurrentNodeType != BoardNodeType.Graveyard
                && node.CurrentNodeType != BoardNodeType.Start
                && node.CurrentNodeType != BoardNodeType.Trophy
                && node.nodeEventType != BoardNodeEventType.None;

            if (!hasSimpleOrMapEvent && !hasWorkshopEvent) yield break;

            // P1-6: 创意工坊自定义事件与原生地图 Custom 事件假设调用者是 CurPlayer，非当前回合玩家被踹飞落格时仅允许安全 Simple 格（加血/加钥匙/扣血/送道具）
            if (board.CurPlayer != landingPlayer && (hasWorkshopEvent || !node.EventTypeIsSimple())) yield break;

            // 收割者领地防死锁守卫：凡是非当前回合玩家、或道具阶段强制位移落地（飞天摔/踹飞/弹簧/换位等）落入无主收割者格时，
            // 统一跳过占领购买弹窗（避免与道具阶段/背包 UI/钥匙不足锁定按钮冲突死锁）；已有主人的收割者格砍人效果仍正常触发！
            if (IsUnownedReaperNode(node) && (board.CurPlayer != landingPlayer || triggeredBeforeRoll || landingPlayer.PlayerState != BoardPlayerState.Moving))
            {
                ForgeDiagnostics.Record("ReaperGuard", "Skip unowned reaper popup on item displacement for " + (landingPlayer.GamePlayer != null ? landingPlayer.GamePlayer.Name : "player") + " at Node#" + node.NodeID);
                yield break;
            }

            BoardCameraDirector.FocusRelative(board, landingPlayer.transform, 1.15f, 0f);

                int evGen = BeginInteractionLease(landingPlayer);
                try
                {
                    try
                    {
                        // D01: 原生简单道具格 (NodeEventAction.GiveItem) 把 seed 参数当作 itemIndex 使用！必须按原生 DoAction 传入真实 itemIndex，不能传大随机数
                        int arrivalSeed = ((board != null ? board.CurTurnNum : 0) * 73856093) ^ (node.NodeID * 19349663) ^ (TurnStatusManager.KeyOf(landingPlayer) * 83492791) ^ 0x5A17;
                        if (arrivalSeed == 0) arrivalSeed = 1337;
                        int landSeed;
                        ForgeRand.BeginSeed(arrivalSeed);
                        try
                        {
                            landSeed = ForgeRand.Range(1, int.MaxValue);
                            if (node.EventTypeIsSimple() && node.eventAction == NodeEventAction.GiveItem)
                            {
                                var il = GameManager.ItemList;
                                var rolled = il != null ? il.GetRandomItem(landingPlayer, false) : null;
                                landSeed = rolled != null ? (int)rolled.itemIndex : 0;
                            }
                        }
                        finally { ForgeRand.EndSeed(); }
                        node.StartOnLandEvent(landingPlayer, landSeed);
                    }
                    catch (Exception e)
                    {
                        ForgeDiagnostics.RecordException("CoTriggerTileArrival.StartOnLandEvent", e);
                        ItemForgePlugin.Log.LogWarning("[ItemForge] 触发格子落地事件异常: " + e.Message);
                        yield break;
                    }

                    float t = 0f;
                    while (node != null && t < 25f && evGen == BoardNavigationHelper.SessionGeneration)
                    {
                        bool evDone = node.IsEventFinished();
                        bool interDone = (board.CurPlayer == null || !board.CurPlayer.IsInInteractionSession) &&
                            (landingPlayer == null || !landingPlayer.IsInInteractionSession);
                        if (evDone && interDone) break;
                        t += Time.unscaledDeltaTime;
                        yield return null;
                    }
                    if (evGen != BoardNavigationHelper.SessionGeneration) yield break;
                    yield return new WaitForSeconds(0.2f);
                }
                finally
                {
                    // S03 + P0-07: 若是在摇骰前由瞬移/换位道具触发的创意工坊落地事件，复位本轮标记，避免后续正式摇骰落进新格子被跳过
                    if (hasWorkshopEvent && shouldResetModdedLand && landingPlayer != null)
                        landingPlayer.HasRunModdedOnLandEventThisTurn = false;
                    EndInteractionLease(evGen);
                }
        }

        /// <summary>原生级高空火箭飞行：超高抛物线越墙（绝不卡墙！）+ 尾焰粒子 + 全程跟镜 + 落地自动触发宝箱/格子事件</summary>
        internal static IEnumerator CoRocketFlyToNode(BoardPlayer player, BoardNode dest, bool triggerArrival)
        {
            if (player == null || dest == null) yield break;
            int fxGen = BeginAsyncEffect();
            SetCustomFlight(player, true);
            GameObject booster = null;
            try
            {
                var board = GameManager.Board;
                Vector3 startPos = player.transform.position;
                Vector3 endPos = dest.GetPlayersSlotPosition(player);
                float dist = Vector3.Distance(startPos, endPos);
                float duration = Mathf.Clamp(dist / 16f, 0.9f, 2.35f);
                float peakHeight = Mathf.Max(15f, dist * 0.45f);

                booster = ChaosVisuals.BuildRocketBoosterModel(player.transform);
                NativeAssetVault.EnsureHarvested();
                if (NativeAssetVault.RocketClip != null)
                    NativeAssetVault.PlayClip(NativeAssetVault.RocketClip, startPos, 1.05f, 0.75f);
                else
                    ChaosVisuals.PlayPitchedClip(player.blinkClip, startPos, 0.72f, 1.0f);
                BoardCameraDirector.Shake(0.45f);

                // P0-01: 配合 SetCustomFlight 屏蔽原生 BoardPlayer.Update 的 MoveArc 残值瞬移与次帧切 Idle
                player.SetState(BoardPlayerState.MoveArc, false);
                if (player.PlayerAnimation != null) player.PlayerAnimation.Grounded = false;
                BoardCameraDirector.FocusRelative(board, player.transform, 1.45f, 5f);

                float elapsed = 0f;
                while (elapsed < duration && player != null && fxGen == SessionGeneration)
                {
                    elapsed += Time.deltaTime;
                    float u = Mathf.Clamp01(elapsed / duration);
                    float smoothU = Mathf.SmoothStep(0f, 1f, u);
                    Vector3 p = Vector3.Lerp(startPos, endPos, smoothU);
                    p.y += Mathf.Sin(u * Mathf.PI) * peakHeight;
                    player.transform.position = p;
                    yield return null;
                }
                if (fxGen != SessionGeneration) yield break;

                if (player != null)
                {
                    player.CurrentNode = dest;
                    SetCustomFlight(player, false);
                    player.SetState(BoardPlayerState.Idle, false);
                    if (player.PlayerAnimation != null) player.PlayerAnimation.Grounded = true;
                    SyncPlayerSlotAndDice(player);
                    NativeAssetVault.SpawnExplosion(player.transform.position, 0.75f, 0.7f);
                    BoardCameraDirector.Shake(0.75f);
                    ChaosVisuals.PlayPitchedClip(player.sfxHealthGain, player.transform.position, 1.15f, 0.9f);
                }

                if (booster != null) { UnityEngine.Object.Destroy(booster); booster = null; }
                yield return new WaitForSeconds(0.25f);
                if (fxGen != SessionGeneration) yield break;

                if (triggerArrival && player != null)
                    yield return CoTriggerTileArrival(player, dest, true, true);
            }
            finally
            {
                SetCustomFlight(player, false);
                if (booster != null) UnityEngine.Object.Destroy(booster);
                EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>原生级传送门（直接复用游戏官方 PortalEffect.Spawn + Ragdoll 坠落 + 触发落地格子事件！）</summary>
        internal static IEnumerator CoNativePortalWarp(BoardPlayer cameraOwner, BoardPlayer target, BoardNode dest, bool triggerArrival)
        {
            if (target == null || dest == null) yield break;
            int fxGen = BeginAsyncEffect();
            PortalEffect pIn = null;
            PortalEffect pOut = null;
            try
            {
                var board = GameManager.Board;
                BoardCameraDirector.FocusRelative(board, target.transform, 1.1f, 0f);

                Vector3 groundPos = target.transform.position;
                Vector3 groundNormal = Vector3.up;
                RaycastHit hit;
                if (Physics.Raycast(target.MidPoint, Vector3.down, out hit, 5f, GameManager.GetTargetItemLayerMask()))
                {
                    groundPos = hit.point;
                    groundNormal = hit.normal;
                }

                pIn = PortalEffect.Spawn(groundPos, groundNormal, PortalOrientation.Horizontal, target.gameObject, true);
                yield return new WaitForSeconds(0.18f);
                if (fxGen != SessionGeneration) yield break;

                // 吸入传送门下沉动画
                target.SetState(BoardPlayerState.Ragdolling, false);
                if (target.PlayerAnimation != null)
                {
                    target.PlayerAnimation.Grounded = false;
                    target.PlayerAnimation.FireFallingTrigger();
                }
                float sunk = 0f;
                while (sunk < 2.8f && target != null && fxGen == SessionGeneration)
                {
                    float step = 12f * Time.deltaTime;
                    target.transform.position -= Vector3.up * step;
                    sunk += step;
                    yield return null;
                }
                if (pIn != null) { pIn.Release(true); pIn = null; }
                if (fxGen != SessionGeneration) yield break;
                yield return new WaitForSeconds(0.12f);
                if (fxGen != SessionGeneration) yield break;

                if (target == null) yield break;
                target.CurrentNode = dest;
                Vector3 slotPos = dest.GetPlayersSlotPosition(target);

                if (board != null && board.Camera != null)
                {
                    board.Camera.SetTrackedObject(null, Vector3.zero);
                    board.Camera.MoveTo(slotPos + board.PlayerCamOffset);
                    float camWait = 0f;
                    while (!board.Camera.WithinDistance(0.6f) && camWait < 1.5f && fxGen == SessionGeneration)
                    {
                        camWait += Time.unscaledDeltaTime;
                        yield return null;
                    }
                }
                if (fxGen != SessionGeneration) yield break;

                // 在目标格上方 5 米开高空传送门把人吐出来
                Vector3 skyPos = slotPos + Vector3.up * 5.0f;
                target.transform.position = skyPos;
                pOut = PortalEffect.Spawn(skyPos, Vector3.down, PortalOrientation.Horizontal, target.gameObject, true);
                yield return new WaitForSeconds(0.15f);
                if (fxGen != SessionGeneration) yield break;

                if (target != null && ItemForgePlugin.Instance != null)
                    yield return ItemForgePlugin.Instance.StartCoroutine(target.StartRagdoll(0f, 24f, false, 0.2f));

                if (pOut != null) { pOut.Release(true); pOut = null; }
                if (fxGen != SessionGeneration) yield break;
                if (target != null)
                {
                    target.SetState(BoardPlayerState.Idle, false);
                    if (target.PlayerAnimation != null) target.PlayerAnimation.Grounded = true;
                    SyncPlayerSlotAndDice(target);
                    if (board != null && board.Camera != null)
                        board.Camera.SetTrackedObject(target.transform, Vector3.zero);
                }

                yield return new WaitForSeconds(0.2f);
                if (fxGen != SessionGeneration) yield break;
                if (triggerArrival && target != null)
                    yield return CoTriggerTileArrival(target, dest, target == board.CurPlayer, target == board.CurPlayer);
            }
            finally
            {
                if (pIn != null) { try { pIn.Release(true); } catch { } }
                if (pOut != null) { try { pOut.Release(true); } catch { } }
                EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>原生级双人互换传送门（完全对标官方 SwapItem 的演出与镜头流！）</summary>
        internal static IEnumerator CoNativePortalSwap(BoardPlayer self, BoardPlayer target)
        {
            if (self == null || target == null || self.CurrentNode == null || target.CurrentNode == null) yield break;
            int fxGen = BeginAsyncEffect();
            PortalEffect pTarget = null;
            PortalEffect pSelf = null;
            PortalEffect pOut1 = null;
            PortalEffect pOut2 = null;
            try
            {
                var board = GameManager.Board;
                var myNode = self.CurrentNode;
                var hisNode = target.CurrentNode;

                // 1. 吸入目标
                if (board != null && board.Camera != null)
                    board.Camera.SetTrackedObject(target.transform, Vector3.zero);
                pTarget = PortalEffect.Spawn(target.transform.position, Vector3.up, PortalOrientation.Horizontal, target.gameObject, true);
                yield return new WaitForSeconds(0.16f);
                if (fxGen != SessionGeneration) yield break;
                target.SetState(BoardPlayerState.Ragdolling, false);
                if (target.PlayerAnimation != null) { target.PlayerAnimation.Grounded = false; target.PlayerAnimation.FireFallingTrigger(); }
                float sunk = 0f;
                while (sunk < 2.6f && target != null && fxGen == SessionGeneration) { float s = 12f * Time.deltaTime; target.transform.position -= Vector3.up * s; sunk += s; yield return null; }
                if (pTarget != null) { pTarget.Release(true); pTarget = null; }
                if (fxGen != SessionGeneration) yield break;

                // 2. 吸入自己
                if (board != null && board.Camera != null)
                    board.Camera.SetTrackedObject(self.transform, Vector3.zero);
                pSelf = PortalEffect.Spawn(self.transform.position, Vector3.up, PortalOrientation.Horizontal, self.gameObject, true);
                yield return new WaitForSeconds(0.16f);
                if (fxGen != SessionGeneration) yield break;
                self.SetState(BoardPlayerState.Ragdolling, false);
                if (self.PlayerAnimation != null) { self.PlayerAnimation.Grounded = false; self.PlayerAnimation.FireFallingTrigger(); }
                sunk = 0f;
                while (sunk < 2.6f && self != null && fxGen == SessionGeneration) { float s = 12f * Time.deltaTime; self.transform.position -= Vector3.up * s; sunk += s; yield return null; }
                if (pSelf != null) { pSelf.Release(true); pSelf = null; }
                if (fxGen != SessionGeneration) yield break;

                // 3. 互换节点并从空中传送门坠落
                target.CurrentNode = myNode;
                self.CurrentNode = hisNode;

                Vector3 targetSlot = myNode.GetPlayersSlotPosition(target);
                target.transform.position = targetSlot + Vector3.up * 5f;
                pOut1 = PortalEffect.Spawn(target.transform.position, Vector3.down, PortalOrientation.Horizontal, target.gameObject, true);
                bool targetRagdollDone = true;
                if (ItemForgePlugin.Instance != null)
                {
                    targetRagdollDone = false;
                    ItemForgePlugin.Instance.StartCoroutine(CoRunSubRoutine(target.StartRagdoll(0f, 24f, false, 0.2f), () => { targetRagdollDone = true; }));
                }

                if (board != null && board.Camera != null)
                    board.Camera.SetTrackedObject(self.transform, Vector3.zero);
                Vector3 selfSlot = hisNode.GetPlayersSlotPosition(self);
                self.transform.position = selfSlot + Vector3.up * 5f;
                pOut2 = PortalEffect.Spawn(self.transform.position, Vector3.down, PortalOrientation.Horizontal, self.gameObject, true);
                yield return new WaitForSeconds(0.12f);
                if (fxGen != SessionGeneration) yield break;

                if (ItemForgePlugin.Instance != null)
                    yield return ItemForgePlugin.Instance.StartCoroutine(self.StartRagdoll(0f, 24f, false, 0.2f));

                float ragWait = 0f;
                while (!targetRagdollDone && ragWait < 2.2f && fxGen == SessionGeneration)
                {
                    ragWait += Time.unscaledDeltaTime;
                    yield return null;
                }

                if (pOut1 != null) { pOut1.Release(true); pOut1 = null; }
                if (pOut2 != null) { pOut2.Release(true); pOut2 = null; }
                if (fxGen != SessionGeneration) yield break;

                if (target != null)
                {
                    target.SetState(BoardPlayerState.Idle, false);
                    if (target.PlayerAnimation != null) target.PlayerAnimation.Grounded = true;
                    SyncPlayerSlotAndDice(target);
                }
                if (self != null)
                {
                    self.SetState(BoardPlayerState.Idle, false);
                    if (self.PlayerAnimation != null) self.PlayerAnimation.Grounded = true;
                    SyncPlayerSlotAndDice(self);
                }

                yield return new WaitForSeconds(0.2f);
                if (fxGen != SessionGeneration) yield break;
                if (self != null && (hisNode.CurHasInteraction || (hisNode.modBoardSpace != null && hisNode.modBoardSpace.HasBoardSpaceEvent())))
                    yield return CoTriggerTileArrival(self, hisNode, true, true);
            }
            finally
            {
                if (pTarget != null) { try { pTarget.Release(true); } catch { } }
                if (pSelf != null) { try { pSelf.Release(true); } catch { } }
                if (pOut1 != null) { try { pOut1.Release(true); } catch { } }
                if (pOut2 != null) { try { pOut2.Release(true); } catch { } }
                EndAsyncEffectScoped(fxGen);
            }
        }

        private static IEnumerator CoRunSubRoutine(IEnumerator routine, Action onDone)
        {
            try
            {
                if (routine != null) yield return routine;
            }
            finally
            {
                if (onDone != null) onDone();
            }
        }

        /// <summary>安全等待 MoveArc 彻底落地（绝不中途打断卡墙），再结算伤害/物理掉钥匙/格子事件</summary>
        internal static IEnumerator CoSafeArcToNode(BoardPlayer source, BoardPlayer target, BoardNode dest, float speed, float arcHeight, int impactDmg, bool triggerArrival)
        {
            if (target == null || dest == null) yield break;
            int fxGen = BeginAsyncEffect();
            try
            {
                var board = GameManager.Board;
                BoardCameraDirector.FocusRelative(board, target.transform, 1.35f, 5f);
                target.MoveArc(dest, speed, Mathf.Max(arcHeight, 14f));
                float wait = 0f;
                while (target != null && (target.PlayerState == BoardPlayerState.MoveArc || target.PlayerState == BoardPlayerState.MoveJump) && wait < 5.0f && fxGen == SessionGeneration)
                {
                    wait += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (fxGen != SessionGeneration) yield break;
                if (target != null)
                {
                    SyncPlayerSlotAndDice(target);
                    BoardCameraDirector.Shake(0.6f);
                    if (impactDmg > 0)
                    {
                        bool hasGhost = TurnStatusManager.HasActiveStatus(target, "ghost");
                        if (!hasGhost) ChaosVisuals.SafeRagdoll(target, target.transform.position + Vector3.up, 18f, 1.4f);
                        ForgeItem.HurtRaw(source, target, impactDmg, "ItemForge_Arc", true);
                    }
                    if (triggerArrival)
                        yield return CoTriggerTileArrival(target, dest, target == (board != null ? board.CurPlayer : null), target == (board != null ? board.CurPlayer : null));
                    // P0-1 旁观挤位兜底：若 EnterNode(target) 把正处于 GetTurnInput 的当前回合玩家挤入 MoveOffset -> Idle，等其偏移结束后立即归还控制权
                    var curOwner = board != null ? board.CurPlayer : null;
                    if (curOwner != null && curOwner != target && curOwner.CurrentNode == dest)
                    {
                        float ow = 0f;
                        while (curOwner != null && curOwner.PlayerState == BoardPlayerState.MoveOffset && ow < 1.2f && fxGen == SessionGeneration)
                        {
                            ow += Time.unscaledDeltaTime;
                            yield return null;
                        }
                        if (fxGen == SessionGeneration && curOwner != null && curOwner.PlayerState == BoardPlayerState.Idle &&
                            CanRestoreTurnInput(curOwner, board, TurnActionEpoch, false) && !IsCastingLocked(curOwner))
                        {
                            ForgeAimSession.RestoreTurnControlFull(curOwner);
                        }
                    }
                }
            }
            finally
            {
                EndAsyncEffectScoped(fxGen);
            }
        }
    }

    // ============================ 5 模式严格交互瞄准会话 ============================
    internal enum AimMode
    {
        ManualPick,       // 仅 target=="manual" 才可左右挑人
        LockedCondition,  // 榜一/最富/残血/满血等条件自动锁定，不可改选！
        RandomCast,       // 随机抽人：拉高全图不提前剧透，释放瞬间现场抽人并切镜头！
        GlobalZoom,       // 全图 AOE：拉高俯瞰全场
        SelfCast          // 自身增益/瞬发
    }

    internal static class ForgeAimSession
    {
        internal static bool Active;
        internal static BoardPlayer Owner;
        internal static ForgeDef Def;
        internal static int SlotItemIndex;
        internal static AimMode Mode;
        internal static List<BoardPlayer> Candidates = new List<BoardPlayer>();
        internal static int SelectedIdx;
        internal static BoardPlayer LockedTarget;
        internal static float OpenedAt;
        internal static bool OverviewMap;
        private static readonly List<GameObject> Reticles = new List<GameObject>();
        private static GameObject _heldVisual;

        internal static bool IsGlobalKind(string kind)
        {
            switch (kind)
            {
                case "cactus_party":
                case "black_hole":
                case "nuke":
                case "smite":
                case "mass_skip":
                case "mass_mute":
                case "chaos_swap":
                case "robin_hood":
                case "tax_redistribute":
                case "drain":
                case "bag_shuffle":
                case "key_rain":
                case "chaos_roulette":
                case "move_goal":
                case "minigame_wager":
                    return true;
                default:
                    return false;
            }
        }

        internal static bool IsSelfKind(string kind, string targetMode)
        {
            if (targetMode == "self") return true;
            switch (kind)
            {
                case "rocket_boots":
                case "thorns_armor":
                case "shield":
                case "cleanse":
                case "heal":
                case "full_heal":
                case "warp_goal":
                case "teleport":
                case "russian_roulette":
                case "mystery_gift":
                case "gamble_gold":
                case "gold":
                case "blood_pact":
                case "scapegoat_doll":
                case "board_mine":
                case "spell_reflect":
                case "exact_dice":
                case "toll_gate":
                case "extra_turn":
                    return true;
                case "ghost_cloak":
                    // P0-11 & P2-10: 仅当 target 为 self/auto 时归为自身施法，配为 manual/leader/richest/random 等敌方目标时进入对应瞄准预览
                    return string.IsNullOrEmpty(targetMode) || targetMode == "self" || targetMode == "auto";
                default:
                    return false;
            }
        }

        internal static AimMode ModeFor(ForgeDef def)
        {
            if (def == null) return AimMode.SelfCast;
            string k = def.kind ?? "";
            string t = string.IsNullOrEmpty(def.target) ? "auto" : def.target;

            // X05: 主效果或任意复合子步骤需要手动选人时，自动升格为 ManualPick 并透传所选目标
            if (!IsGlobalKind(k) && !IsSelfKind(k, t) && t == "manual") return AimMode.ManualPick;
            if (def.comboEffects != null)
            {
                for (int i = 0; i < def.comboEffects.Count; i++)
                {
                    var st = def.comboEffects[i];
                    if (st == null || string.IsNullOrEmpty(st.kind)) continue;
                    string stTarget = string.IsNullOrEmpty(st.target) ? "auto" : st.target;
                    if (stTarget == "manual" && !IsGlobalKind(st.kind) && !IsSelfKind(st.kind, stTarget))
                        return AimMode.ManualPick;
                }
            }

            if (IsGlobalKind(k)) return AimMode.GlobalZoom;
            if (IsSelfKind(k, t)) return AimMode.SelfCast;
            if (t == "random") return AimMode.RandomCast;
            return AimMode.LockedCondition;
        }

        internal static string ConditionLabel(string target)
        {
            switch (target)
            {
                case "leader": return "对手榜一";
                case "richest": return "最富对手";
                case "poorest": return "最穷对手";
                case "lowest_hp": return "最低血量对手";
                case "highest_hp": return "最高血量对手";
                default: return "条件锁定目标";
            }
        }

        internal static bool CanLocalControl(BoardPlayer owner)
        {
            if (owner == null) return false;
            if (ItemForgePlugin.Instance != null && ItemForgePlugin.Instance.IsSandboxActive()) return true;
            return owner.GamePlayer != null && owner.GamePlayer.IsLocalPlayer && !owner.GamePlayer.IsAI;
        }

        internal static void Begin(BoardPlayer owner, ForgeDef def, int slotIndex)
        {
            Cancel(false);
            if (owner == null || def == null) return;
            if (!CanLocalControl(owner)) return;
            var board = GameManager.Board;
            if (board == null) return;

            BoardCameraDirector.SaveDefault();
            Owner = owner;
            Def = def;
            SlotItemIndex = slotIndex;
            Mode = ModeFor(def);
            OpenedAt = Time.unscaledTime;
            Active = true;
            OverviewMap = false;
            LockedTarget = null;

            owner.SetState(BoardPlayerState.ItemEquipped, false);
            if (owner.diceEffect != null) owner.diceEffect.gameObject.SetActive(false);

            // 挂载 3D 手持模型
            try
            {
                var det = ItemForgePlugin.SafeGetItemDetails(slotIndex);
                if (det != null && det.heldPrefab != null)
                {
                    _heldVisual = UnityEngine.Object.Instantiate(det.heldPrefab, owner.transform);
                    _heldVisual.transform.localPosition = new Vector3(0.45f, 1.05f, 0.45f);
                    _heldVisual.transform.localRotation = Quaternion.Euler(det.heldRotation);
                }
            }
            catch { }

            var others = board.BoardPlayers != null
                ? board.BoardPlayers.Where(p => ForgeItem.IsHostileTarget(owner, p)).ToList()
                : new List<BoardPlayer>();

            Candidates = others;
            SelectedIdx = 0;

            if (Mode == AimMode.ManualPick && Candidates.Count > 0)
            {
                FocusManualTarget();
            }
            else if (Mode == AimMode.LockedCondition && Candidates.Count > 0)
            {
                LockedTarget = ForgeItem.PickConditionTarget(owner, Candidates, def.target, def.kind);
                if (LockedTarget != null)
                {
                    BoardCameraDirector.FocusRelative(board, LockedTarget.transform, 1.15f, 3f);
                    SpawnReticle(LockedTarget.transform, new Color(1f, 0.25f, 0.18f));
                    ChaosVisuals.PlayPitchedClip(owner.blinkClip, LockedTarget.transform.position, 1.35f, 0.45f);
                }
            }
            else if (Mode == AimMode.RandomCast || Mode == AimMode.GlobalZoom)
            {
                // N6: 全图/随机瞄准直接居中俯瞰全图，不再偏在边缘玩家一侧
                BoardCameraDirector.MoveToMapOverview(board, owner, 2.25f, 62f);
                Color c = Mode == AimMode.RandomCast ? new Color(1f, 0.78f, 0.12f) : new Color(1f, 0.25f, 0.18f);
                foreach (var p in Candidates) SpawnReticle(p.transform, c);
            }
            else
            {
                BoardCameraDirector.FocusRelative(board, owner.transform, 0.88f, 0f);
                SpawnReticle(owner.transform, new Color(0.15f, 0.9f, 0.55f));
            }
        }

        private static void FocusManualTarget()
        {
            ClearReticles();
            if (SelectedIdx < 0 || SelectedIdx >= Candidates.Count) return;
            var t = Candidates[SelectedIdx];
            if (t == null) return;
            var board = GameManager.Board;
            if (!OverviewMap && board != null && board.Camera != null)
                BoardCameraDirector.FocusRelative(board, t.transform, 1.15f, 3f);
            SpawnReticle(t.transform, new Color(1f, 0.82f, 0.12f));
            ChaosVisuals.PlayPitchedClip(Owner != null ? Owner.blinkClip : null, t.transform.position, 1.55f, 0.45f);
        }

        /// <summary>N4: 瞄准阶段按 [M] 一键切换居中全图俯瞰（看宝箱/地雷/收费站与全员站位），再按切回特写</summary>
        internal static void ToggleOverviewMap()
        {
            var board = GameManager.Board;
            if (board == null || board.Camera == null || Owner == null) return;
            OverviewMap = !OverviewMap;
            ChaosVisuals.PlayPitchedClip(Owner.blinkClip, Owner.transform.position, OverviewMap ? 1.25f : 1.55f, 0.45f);
            if (OverviewMap)
            {
                BoardCameraDirector.MoveToMapOverview(board, Owner, 2.35f, 64f);
            }
            else
            {
                if (Mode == AimMode.ManualPick && SelectedIdx >= 0 && SelectedIdx < Candidates.Count && Candidates[SelectedIdx] != null)
                    BoardCameraDirector.FocusRelative(board, Candidates[SelectedIdx].transform, 1.15f, 3f);
                else if (Mode == AimMode.LockedCondition && LockedTarget != null)
                    BoardCameraDirector.FocusRelative(board, LockedTarget.transform, 1.15f, 3f);
                else if (Mode == AimMode.RandomCast || Mode == AimMode.GlobalZoom)
                    BoardCameraDirector.MoveToMapOverview(board, Owner, 2.25f, 62f);
                else
                    BoardCameraDirector.FocusRelative(board, Owner.transform, 0.88f, 0f);
            }
        }

        private static void SpawnReticle(Transform parent, Color color)
        {
            if (parent == null) return;
            Reticles.Add(ChaosVisuals.BuildAimReticle(parent, color));
        }

        private static void ClearReticles()
        {
            for (int i = 0; i < Reticles.Count; i++)
                if (Reticles[i] != null) UnityEngine.Object.Destroy(Reticles[i]);
            Reticles.Clear();
        }

        internal static void Tick(float dt)
        {
            if (!Active) return;
            var board = GameManager.Board;
            // P0-08: 限时回合到期 (ForceTurnEnd) 或切人/死亡/非本机玩家时立即退出瞄准，防止卡死在 ItemEquipped(7)
            if (Owner == null || board == null || board.CurPlayer != Owner || !CanLocalControl(Owner) || Owner.ForceTurnEnd ||
                Owner.LocalHealth <= 0 || Owner.PlayerState == BoardPlayerState.Dead || Owner.PlayerState == BoardPlayerState.Dying)
            {
                bool canRestore = Owner != null && board != null && board.CurPlayer == Owner && CanLocalControl(Owner) &&
                    Owner.LocalHealth > 0 && Owner.PlayerState != BoardPlayerState.Dead && Owner.PlayerState != BoardPlayerState.Dying;
                Cancel(canRestore);
                return;
            }

            for (int i = 0; i < Reticles.Count; i++)
            {
                if (Reticles[i] == null) continue;
                Reticles[i].transform.Rotate(Vector3.up, 180f * dt);
                float bob = Mathf.Sin(Time.unscaledTime * 6f) * 0.18f;
                Reticles[i].transform.localPosition = new Vector3(0f, 2.55f + bob, 0f);
            }

            if (Time.unscaledTime - OpenedAt < 0.2f) return;

            // S04: 同步读取原生 Rewired 手柄/键鼠动作，手柄玩家同样可切目标/切全图/确认/取消
            var rp = Owner.GamePlayer != null && !Owner.GamePlayer.IsAI ? Owner.GamePlayer.RewiredPlayer : null;

            // N4 + S04: 按 [M] 或手柄查看地图键，随时切换居中全图俯瞰 / 目标特写
            bool toggleMap = Input.GetKeyDown(KeyCode.M) || (rp != null && rp.GetButtonDown(InputActions.ViewMap));
            if (toggleMap)
            {
                ToggleOverviewMap();
                return;
            }

            // 仅 ManualPick 允许上下左右/AD/滚轮/手柄摇杆切人！LockedCondition 禁止改选！
            if (Mode == AimMode.ManualPick && Candidates.Count > 1)
            {
                bool prev = Input.GetKeyDown(KeyCode.A) || Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.UpArrow);
                bool next = Input.GetKeyDown(KeyCode.D) || Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.S) || Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.Tab);
                float scroll = Input.GetAxis("Mouse ScrollWheel");
                if (scroll > 0.05f) prev = true;
                else if (scroll < -0.05f) next = true;
                if (rp != null)
                {
                    if (rp.GetButtonDown(InputActions.UITabLeft) || rp.GetButtonDown(InputActions.UIPrevious)) prev = true;
                    if (rp.GetButtonDown(InputActions.UITabRight) || rp.GetButtonDown(InputActions.UINext)) next = true;
                    float hNow = rp.GetAxis(InputActions.Horizontal);
                    float hPrev = rp.GetAxisPrev(InputActions.Horizontal);
                    if (hNow < -0.55f && hPrev >= -0.55f) prev = true;
                    else if (hNow > 0.55f && hPrev <= 0.55f) next = true;
                }

                if (prev) { SelectedIdx = (SelectedIdx - 1 + Candidates.Count) % Candidates.Count; FocusManualTarget(); return; }
                if (next) { SelectedIdx = (SelectedIdx + 1) % Candidates.Count; FocusManualTarget(); return; }
            }

            // E / Q / ESC / 右键 / 手柄取消 全都是取消装备！（F03: 移除未初始化的 InputActions.UIBack=0 消除 Rewired 警告）
            bool cancel = Input.GetKeyDown(KeyCode.E) || Input.GetKeyDown(KeyCode.Q) || Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1);
            if (!cancel && rp != null)
                cancel = rp.GetButtonDown(InputActions.CancelBoardItem) || rp.GetButtonDown(InputActions.UICancel);
            if (cancel)
            {
                Cancel(true);
                return;
            }

            // 仅 Space / Enter / 左键 / 手柄确认 释放！
            bool confirm = Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return);
            if (!confirm && rp != null)
                confirm = rp.GetButtonDown(InputActions.UseBoardItem) || rp.GetButtonDown(InputActions.UIConfirm) || rp.GetButtonDown(InputActions.UISubmit);
            if (!confirm && Input.GetMouseButtonDown(0))
            {
                if (!ItemForgePlugin.Instance.IsPointerOverOverlay()) confirm = true;
            }
            if (confirm) ConfirmAndFire();
        }

        private static void ConfirmAndFire()
        {
            var owner = Owner;
            var def = Def;
            var slotIdx = SlotItemIndex;
            var mode = Mode;

            bool unlimited = ItemForgePlugin.Instance != null && ItemForgePlugin.Instance.IsUnlimitedActive();
            if (!unlimited && !ItemForgePlugin.CanUseOwnedItem(owner, slotIdx))
            {
                Cancel(ForgeItem.IsAvailableTarget(owner) && GameManager.Board != null && GameManager.Board.CurPlayer == owner);
                return;
            }

            BoardPlayer explicitTarget = null;
            if (mode == AimMode.ManualPick && SelectedIdx >= 0 && SelectedIdx < Candidates.Count)
                explicitTarget = Candidates[SelectedIdx];
            else if (mode == AimMode.LockedCondition)
                explicitTarget = LockedTarget;
            else if (mode == AimMode.SelfCast && def != null && def.target == "self")
                explicitTarget = owner;
            if ((mode == AimMode.ManualPick || mode == AimMode.LockedCondition) && !ForgeItem.IsAvailableTarget(explicitTarget))
            {
                Cancel(true);
                return;
            }
            // RandomCast 故意传 null，在 Execute 内现场随机抽取并立刻把镜头切到中奖者脸上！

            ClearReticles();
            if (_heldVisual != null) { UnityEngine.Object.Destroy(_heldVisual); _heldVisual = null; }
            Active = false;

            // P0-09: 联机客机将施法请求发给房主权威校验与广播，避免仅本地假执行
            if (!ZP.Net.NetSystem.IsServer)
            {
                if (owner != null && owner.LocalHealth > 0 && owner.PlayerState != BoardPlayerState.Dead && owner.PlayerState != BoardPlayerState.Dying)
                    owner.SetState(BoardPlayerState.Idle, false);
                BoardNavigationHelper.SetCastingLock(owner, true);
                ForgeNetSync.RequestCastFromClient(owner, slotIdx, explicitTarget, false);
                StartClientCastFallback(owner, 5.0f);
                return;
            }

            int seed = ForgeRand.NextSeed();
            bool shouldConsume = ItemForgePlugin.ShouldConsumeCustomItem();
            var hostPlan = ForgeDecisionTape.BuildHostPlan(owner, def, slotIdx, explicitTarget, seed);
            ForgeNetSync.BroadcastHostExecPlan(owner, hostPlan);
            ForgeNetSync.BroadcastHostExecution(owner, slotIdx, explicitTarget, seed, false, shouldConsume);
            ForgeDecisionTape.BeginActivePlan(hostPlan);
            try { ExecuteAuthoritativeCast(owner, def, slotIdx, explicitTarget, seed, shouldConsume); }
            finally { ForgeDecisionTape.EndActivePlan(); }
        }

        internal static void ExecuteAuthoritativeCast(BoardPlayer owner, ForgeDef def, int slotIdx, BoardPlayer explicitTarget, int seed, bool consumeInventory)
        {
            if (owner == null || def == null) return;
            // 对齐原生 Item.Setup()：联机开包会在全房所有客户端打开 InventoryUI，施法入口立即全房隐藏背包面板，避免旁观视角被背包遮挡演出
            HideInventoryUIOnly();
            // 原版 BoardPlayer.EquipItem 规则对齐：使用任何道具都会先震掉自身穿戴的战术仙人掌，防止龟缩仙人掌无限放自定义攻击道具
            if (owner.CactusScript != null)
            {
                try { owner.RemoveCactus(owner.transform.position, 5f); } catch { }
                TurnStatusManager.RecomputePlayerState(owner);
            }
            if (consumeInventory && BoardModifier.ShouldConsumeItems() && owner.inventory != null && slotIdx >= 0 && slotIdx < owner.inventory.Length)
            {
                byte cur = owner.inventory[slotIdx];
                if (cur > 0) owner.EditInventory(slotIdx, (byte)(cur - 1), true);
            }
            if (consumeInventory || !BoardModifier.ShouldConsumeItems() || !ZP.Net.NetSystem.IsServer)
                ItemForgePlugin.SetHasUsedItem(owner, true);

            // P0-02 & P0-03: 严禁在无 EquippedItem 时将玩家置为 ItemUsing(8)（会令 ActionKillPlayer 空引用并在自杀复活时永久死锁）
            // 改为置 Idle + 独立 CastingLock，同样阻断双点背包/提前摇骰且 100% 兼容原生死亡与复活状态机
            BoardNavigationHelper.SetCastingLock(owner, true);
            if (owner.LocalHealth > 0 && owner.PlayerState != BoardPlayerState.Dead && owner.PlayerState != BoardPlayerState.Dying)
                owner.SetState(BoardPlayerState.Idle, false);

            var mode = ModeFor(def);
            ForgeRand.BeginSeed(seed);
            try
            {
                ForgeItem.ExecuteWithExplicitTarget(owner, def, explicitTarget);
            }
            catch (Exception ex)
            {
                ForgeDiagnostics.RecordException("ExecuteAuthoritativeCast." + (def.kind ?? "?"), ex);
                ItemForgePlugin.Log.LogError("[ItemForge] 自定义道具执行异常 (" + def.name + "/" + def.kind + "): " + ex);
            }
            finally
            {
                ForgeRand.EndSeed();
            }
            float baseRestoreDelay = mode == AimMode.SelfCast ? 0.35f : (owner.GamePlayer != null && owner.GamePlayer.IsAI ? 0.75f : 1.35f);
            float restoreDelay = TurnControlState.ComputeScaledRealDelay(baseRestoreDelay, Time.timeScale);
            ItemForgePlugin.RunFX(CoRestoreTurnOnly(owner, restoreDelay));
        }

        private static int _restoreTurnGen;
        private static int _deadRecoverEpoch = -1;

        internal static void ScheduleRestoreTurnInput(BoardPlayer owner, float delay = 0.25f)
        {
            if (owner == null) return;
            ItemForgePlugin.RunFX(CoRestoreTurnOnly(owner, Mathf.Max(0.05f, delay)));
        }

        internal static void StartClientCastFallback(BoardPlayer owner, float timeoutSec = 5.0f)
        {
            if (owner == null) return;
            ItemForgePlugin.RunFX(CoRestoreTurnOnly(owner, Mathf.Max(2.5f, timeoutSec)));
        }

        internal static void CancelClientCastFallback()
        {
            _restoreTurnGen++;
        }

        internal static IEnumerator CoRecoverDeadTurnOwner(BoardPlayer owner, int expectedEpoch)
        {
            if (!ZP.Net.NetSystem.IsServer || owner == null) yield break;
            if (_deadRecoverEpoch == expectedEpoch) yield break;
            _deadRecoverEpoch = expectedEpoch;

            int sessionGen = BoardNavigationHelper.SessionGeneration;
            bool wasPreRoll = !BoardNavigationHelper.HasHitDiceInEpoch(expectedEpoch) &&
                !TurnStatusManager.IsCurrentTurnSkipped(expectedEpoch);

            try
            {
                // 1. 先等待原生 ActionKillPlayer + StartRespawn 完整跑完（含 StartRespawn 内部 Idle 空窗期，严禁提前抢插 RollDiceMovement/EndTurn！）
                yield return new WaitForSecondsRealtime(0.25f);
                float wait = 0f;
                while (wait < 22f)
                {
                    if (sessionGen != BoardNavigationHelper.SessionGeneration || expectedEpoch != BoardNavigationHelper.TurnActionEpoch)
                        yield break;
                    var b = GameManager.Board;
                    if (b == null || b.BoardState != GameBoardState.PlayTurns || b.CurPlayer != owner)
                        yield break;
                    bool actionBusy = b.CurActionType != BoardActionType.NoAction || b.QueuedActionsCount > 0;
                    bool respawnBusy = BoardNavigationHelper.IsRespawning(owner) ||
                        BoardNavigationHelper.IsBusy(owner) ||
                        owner.PlayerState == BoardPlayerState.MoveOffset ||
                        owner.PlayerState == BoardPlayerState.Ragdolling;
                    if (!actionBusy && !respawnBusy)
                    {
                        bool stillDead = owner.LocalHealth <= 0 || owner.PlayerState == BoardPlayerState.Dead || owner.PlayerState == BoardPlayerState.Dying;
                        if (!stillDead || wait >= 2.0f) break;
                    }
                    wait += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (wait >= 22f && BoardNavigationHelper.IsRespawning(owner))
                    BoardNavigationHelper.SetRespawning(owner, false);

                // 2. 留 0.35s 窗口让 ActionKillPlayer Step 5 入队的 RollDiceMovement 执行（成功后 StartTurn 会 BumpEpoch 直接退出）
                yield return new WaitForSecondsRealtime(0.35f);
                if (sessionGen != BoardNavigationHelper.SessionGeneration || expectedEpoch != BoardNavigationHelper.TurnActionEpoch)
                    yield break;

                var board = GameManager.Board;
                if (board == null || board.BoardState != GameBoardState.PlayTurns || board.CurPlayer != owner)
                    yield break;
                bool postActionBusy = board.CurActionType != BoardActionType.NoAction || board.QueuedActionsCount > 0;
                bool postRespawning = BoardNavigationHelper.IsRespawning(owner);
                if (postActionBusy || postRespawning)
                    yield break;
                if (BoardNavigationHelper.IsBusy(owner) || owner.IsInInteractionSession)
                    yield break;

                bool isDead = owner.LocalHealth <= 0 || owner.PlayerState == BoardPlayerState.Dead || owner.PlayerState == BoardPlayerState.Dying;
                string pName = owner.GamePlayer != null ? owner.GamePlayer.Name : "player";

                // 若在等待窗口期间玩家已恢复并拍骰开始移动，绝不补发 RollDiceMovement 或 EndTurn
                bool hitDiceNow = BoardNavigationHelper.HasHitDiceInEpoch(expectedEpoch);
                if (wasPreRoll && hitDiceNow)
                    yield break;

                if (TurnControlState.ShouldQueuePostRespawnRollDice(
                    isDead,
                    wasPreRoll,
                    hitDiceNow,
                    TurnStatusManager.IsCurrentTurnSkipped(expectedEpoch),
                    owner.MoveStepsRemaining > 0,
                    postRespawning,
                    postActionBusy,
                    owner.IsInInteractionSession))
                {
                    // 摇骰前死亡已在墓地复活，但 ActionKillPlayer Step 5 因地图墓地坠落高度/StartRespawn 超过 5.0s 窗口或 preKillState 偏差漏发了 RollDiceMovement：
                    // 由房主权威补发原生 RollDiceMovement，全房同步重置骰子、倒计时与底部按键栏！
                    ForgeDiagnostics.Record("DeadTurnRecover", "Queuing RollDiceMovement after graveyard respawn missed Step5: " + pName + " state=" + owner.PlayerState);
                    board.QueueAction(new ActionSimple(SimpleBoardAction.RollDiceMovement));
                    yield break;
                }

                // 摇骰后暴毙（如倒车魔咒中途死亡）或异常滞留死亡态：房主权威推进 EndTurn
                if (isDead || !wasPreRoll)
                {
                    ForgeDiagnostics.Record("DeadTurnRecover", "Auto advancing turn after post-roll/stuck death: " + pName + " state=" + owner.PlayerState + " hp=" + owner.LocalHealth);
                    board.QueueAction(new ActionSimple(SimpleBoardAction.EndTurn));
                }
            }
            finally
            {
                if (_deadRecoverEpoch == expectedEpoch)
                    _deadRecoverEpoch = -1;
            }
        }

        private static IEnumerator CoRestoreTurnOnly(BoardPlayer owner, float delay)
        {
            int epoch = BoardNavigationHelper.TurnActionEpoch;
            int sessionGen = BoardNavigationHelper.SessionGeneration;
            int myGen = ++_restoreTurnGen;
            try
            {
                yield return new WaitForSecondsRealtime(delay);
                if (myGen != _restoreTurnGen || sessionGen != BoardNavigationHelper.SessionGeneration) yield break;
                float wait = 0f;
                while (wait < 45f)
                {
                    if (epoch != BoardNavigationHelper.TurnActionEpoch || myGen != _restoreTurnGen || sessionGen != BoardNavigationHelper.SessionGeneration) yield break;
                    var bWait = GameManager.Board;
                    if (bWait == null || bWait.BoardState != GameBoardState.PlayTurns || bWait.CurPlayer != owner) yield break;
                    // 关键修复：同时等待原生棋盘队列动作（如击杀对手引发的 ActionKillPlayer、刷宝箱 ActionSpawnGoal）跑完，
                    // 彻底杜绝 CanRestoreTurnInput 因 CurActionType != NoAction 提前放弃归还控制权导致客机永久停在 Idle + “E关闭道具栏”！
                    bool boardActionBusy = bWait.CurActionType != BoardActionType.NoAction || bWait.QueuedActionsCount > 0;
                    if (!BoardNavigationHelper.IsBusy(owner) && !boardActionBusy) break;
                    wait += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (epoch != BoardNavigationHelper.TurnActionEpoch || myGen != _restoreTurnGen || sessionGen != BoardNavigationHelper.SessionGeneration) yield break;
                var board = GameManager.Board;
                if (owner != null && board != null && board.CurPlayer == owner)
                {
                    bool isDead = owner.LocalHealth <= 0 || owner.PlayerState == BoardPlayerState.Dead || owner.PlayerState == BoardPlayerState.Dying;
                    if (isDead)
                    {
                        if (ZP.Net.NetSystem.IsServer)
                            ItemForgePlugin.RunFX(CoRecoverDeadTurnOwner(owner, epoch));
                    }
                    else if (BoardNavigationHelper.CanRestoreTurnInput(owner, board, epoch, true))
                    {
                        BoardNavigationHelper.SyncPlayerSlotAndDice(owner);
                        RestoreTurnControlFull(owner);
                    }
                }
            }
            finally
            {
                if (myGen == _restoreTurnGen && sessionGen == BoardNavigationHelper.SessionGeneration)
                    BoardNavigationHelper.SetCastingLock(owner, false);
            }
        }

        internal static void Cancel(bool restoreTurn)
        {
            ClearReticles();
            if (_heldVisual != null) { UnityEngine.Object.Destroy(_heldVisual); _heldVisual = null; }
            var prevOwner = Owner;
            Active = false;
            OverviewMap = false;
            Owner = null;
            Def = null;
            LockedTarget = null;
            if (restoreTurn && prevOwner != null)
            {
                var board = GameManager.Board;
                bool isSandbox = ItemForgePlugin.Instance != null && ItemForgePlugin.Instance.IsSandboxActive();
                // 联机关键修复：打开背包时全房都已通过 ActionSimple(OpenInventory) 把该玩家置为 InventoryOpen(15)，
                // 取消瞄准必须派发原生 ActionSimple(CloseInventory) 同步关闭全房背包态，杜绝“自己能动别人看着卡住”！
                if (!isSandbox && ZP.Net.NetSystem.IsConnected && board != null && board.CurPlayer == prevOwner &&
                    prevOwner.GamePlayer != null && prevOwner.GamePlayer.IsLocalPlayer && !prevOwner.GamePlayer.IsAI)
                {
                    BoardCameraDirector.RestoreDefaultCamera(board, prevOwner.transform);
                    board.QueueAction(new ActionSimple(SimpleBoardAction.CloseInventory));
                    ForgeDiagnostics.Record("AimCancel", "queued network CloseInventory for " + prevOwner.GamePlayer.Name);
                }
                else
                {
                    RestoreTurnControlFull(prevOwner);
                }
            }
        }

        internal static void HideInventoryUIOnly()
        {
            try
            {
                var ui = GameManager.UIController;
                if (ui != null && ui.InventoryUI != null) ui.InventoryUI.Hide();
            }
            catch { }
        }

        internal static void RestoreTurnStateOnly(BoardPlayer owner)
        {
            if (owner == null) return;
            if (owner.LocalHealth <= 0 || owner.PlayerState == BoardPlayerState.Dead || owner.PlayerState == BoardPlayerState.Dying)
                return;
            var board = GameManager.Board;
            int curEpoch = BoardNavigationHelper.TurnActionEpoch;
            bool preRollIdle = !BoardNavigationHelper.HasHitDiceInEpoch(curEpoch) &&
                owner.MoveStepsRemaining <= 0 &&
                !TurnStatusManager.IsCurrentTurnSkipped(curEpoch) &&
                (board == null || (board.CurActionType == BoardActionType.NoAction && board.QueuedActionsCount == 0));
            bool diceReady = owner.IsRollingDice && owner.diceEffect != null;
            if (preRollIdle && !diceReady)
            {
                try { owner.RollDice(BoardDiceType.Movement); }
                catch { }
            }
            if (owner.diceEffect != null) owner.diceEffect.gameObject.SetActive(true);
            owner.SetState(BoardPlayerState.GetTurnInput, false);
            try
            {
                var ui = GameManager.UIController;
                if (ui != null)
                {
                    if (ui.InventoryUI != null) ui.InventoryUI.Hide();
                    // 对齐原生 DoActionSimple(CloseInventory) / Item.Unequip / BoardPlayer.StartTurn：
                    // 仅对本地人类操控者刷新输入归属、恢复输入开关并准确区分 PlayerTurnUsedItem / PlayerTurnDisabledItem / PlayerTurn
                    if (owner.GamePlayer != null && owner.GamePlayer.IsLocalPlayer && !owner.GamePlayer.IsAI)
                    {
                        ui.SetInputPlayer(owner.GamePlayer);
                        BoardInputType helpType = owner.HasUsedItem
                            ? BoardInputType.PlayerTurnUsedItem
                            : ((owner.ItemsDisabled || owner.TwitchMapEvent)
                                ? BoardInputType.PlayerTurnDisabledItem
                                : BoardInputType.PlayerTurn);
                        ui.SetBoardInputHelpType(helpType);
                        ui.SetInputStatus(true);
                        // ActionSpawnGoal 等原生动作会调用 HideBoardControls()，归还控制权时必须同步恢复底部按键条显示
                        ui.ShowBoardControls();
                    }
                }
                GameManager.ShowModifierUI();
            }
            catch { }
        }

        internal static void RestoreTurnControlFull(BoardPlayer owner)
        {
            RestoreTurnStateOnly(owner);
            var board = GameManager.Board;
            if (board != null && board.Camera != null && owner != null)
                BoardCameraDirector.RestoreDefaultCamera(board, owner.transform);
        }

        internal static void DrawAimHUD()
        {
            if (!Active || Def == null) return;
            float w = 720f;
            float h = 68f;
            var rect = new Rect((Screen.width - w) * 0.5f, Screen.height - h - 28f, w, h);

            string line2;
            string mapHint = OverviewMap ? "[M]回特写" : "[M]全图俯瞰";
            if (Mode == AimMode.ManualPick)
            {
                var t = (SelectedIdx >= 0 && SelectedIdx < Candidates.Count) ? Candidates[SelectedIdx] : null;
                string tName = t != null && t.GamePlayer != null ? t.GamePlayer.Name : "无目标";
                string stats = t != null ? (" (HP:" + t.LocalHealth + " 钥匙:" + t.Gold + " 奖杯:" + t.GoalScore + ")") : "";
                line2 = "[自选目标] " + tName + stats + " | [A/D]换人  " + mapHint + "  [空格/左键]释放  [E/Q/右键]取消";
            }
            else if (Mode == AimMode.LockedCondition)
            {
                var t = LockedTarget;
                string tName = t != null && t.GamePlayer != null ? t.GamePlayer.Name : "无符合条件目标";
                string stats = t != null ? (" (HP:" + t.LocalHealth + " 钥匙:" + t.Gold + " 奖杯:" + t.GoalScore + ")") : "";
                line2 = "[自动锁定 · " + ConditionLabel(Def.target == "auto" ? ForgeItem.DefaultTargetMode(Def.kind, "leader") : Def.target) + "] " + tName + stats + " | " + mapHint + "  [空格/左键]释放  [E/Q/右键]取消";
            }
            else if (Mode == AimMode.RandomCast)
            {
                line2 = "[现场随机抽人 · 全图视角] 按确认随机抽一位倒霉蛋！ | [空格/左键]抽签释放  [E/Q/右键]取消";
            }
            else if (Mode == AimMode.GlobalZoom)
            {
                line2 = "[全图范围道具 · 居中俯瞰] 对全场对手同时生效 | [空格/左键]全图释放  [E/Q/右键]取消";
            }
            else
            {
                line2 = "[自身/瞬发道具] | " + mapHint + "  [空格/左键]立即使用  [E/Q/右键]取消";
            }

            GUI.Box(rect, "【" + Def.name + "】 " + Def.desc + "\n" + line2);
        }
    }

    // ============================ 插件入口 ============================
    [BepInPlugin("yg.pummel.itemforge", "Pummel Party Item Forge", "1.3.3")]
    public class ItemForgePlugin : BaseUnityPlugin
    {
        internal static ItemForgePlugin Instance;
        internal static ManualLogSource Log;
        internal static ForgeConfig Cfg = new ForgeConfig();
        private float _nextPoolCheck;

        // F8 局内测试沙盒状态
        private bool _showSandbox;
        private bool _sandboxSessionActive;
        private bool _unlimitedItems = false;
        internal bool ImmortalDummies;
        internal bool MysteryUnowned = true;   // 未获得的道具隐藏效果描述，保留神秘感！
        private float _gameSpeed = 1f;
        private string _searchFilter = "";
        private string _sandboxStatus = "v1.1.0 70种效果底座 + 复合积木连招 + 48件内置道具";
        private Vector2 _scrollPos;
        private Rect _winRect = new Rect(24f, 44f, 560f, 680f);
        private static readonly System.Reflection.FieldInfo F_HasUsedItem = AccessTools.Field(typeof(BoardPlayer), "hasUsedItem");
        private static readonly System.Reflection.FieldInfo F_TurnTimeTaken = AccessTools.Field(typeof(BoardPlayer), "m_turnTimeTaken");

        internal bool IsSandboxActive() { return _sandboxSessionActive; }
        internal bool IsUnlimitedActive() { return _sandboxSessionActive && _unlimitedItems; }
        internal bool IsImmortalActive() { return _sandboxSessionActive && ImmortalDummies; }
        internal static bool ShouldConsumeCustomItem()
        {
            if (Instance != null && Instance.IsUnlimitedActive()) return false;
            try { return BoardModifier.ShouldConsumeItems(); }
            catch { return true; }
        }
        internal static float GetDefaultBoardTimeScale()
        {
            try
            {
                var board = GameManager.Board;
                if (IsActiveBoardMode(board) && GameManager.Minigame == null &&
                    BoardModifier.IsBoardModifierActive(BoardModifierID.DoubleTime))
                    return 2f;
            }
            catch { }
            return 1f;
        }

        private float _boardActiveSince = -1f;
        private float _unstuckConfirmUntil = -1f;

        internal static bool CanUseOwnedItem(BoardPlayer p, int itemIndex)
        {
            if (p == null || BoardNavigationHelper.IsCastingLocked(p)) return false;
            if (!ForgeItem.IsAvailableTarget(p) || p.ItemsDisabled || GameManager.Board == null || GameManager.Board.CurPlayer != p)
                return false;
            // R01: 玩家打开背包点道具时 PlayerState 为 InventoryOpen(15)，必须与 GetTurnInput/ItemEquipped 一并放行
            if (p.PlayerState != BoardPlayerState.GetTurnInput &&
                p.PlayerState != BoardPlayerState.InventoryOpen &&
                p.PlayerState != BoardPlayerState.ItemEquipped)
                return false;
            if (p.inventory == null || itemIndex < 0 || itemIndex >= p.inventory.Length || p.inventory[itemIndex] == 0)
                return false;
            return !p.HasUsedItem;
        }

        internal void EndSandboxSession(bool restoreBoardScale = true)
        {
            bool hadOverride = _sandboxSessionActive && Mathf.Abs(_gameSpeed - 1f) > 0.01f;
            _sandboxSessionActive = false;
            _unlimitedItems = false;
            ImmortalDummies = false;
            // _gameSpeed 仅代表 F8 单机沙盒手动倍速，严禁写入 DoubleTime 的 2x 导致小游戏/跨局永久 2 倍速鬼畜！
            _gameSpeed = 1f;
            if (hadOverride && Time.timeScale > 0.01f)
            {
                Time.timeScale = restoreBoardScale ? GetDefaultBoardTimeScale() : 1f;
            }
        }

        private void OnDisable()
        {
            EndSandboxSession(false);
            TurnStatusManager.ResetEntireMatch();
            ItemIcons.Clear();
        }

        internal bool IsPointerOverSandbox()
        {
            if (!_showSandbox) return false;
            var mp = Input.mousePosition;
            Vector2 guiPos = new Vector2(mp.x, Screen.height - mp.y);
            return _winRect.Contains(guiPos);
        }

        internal bool IsPointerOverOverlay()
        {
            if (IsPointerOverSandbox()) return true;
            var mp = Input.mousePosition;
            Vector2 guiPos = new Vector2(mp.x, Screen.height - mp.y);
            return ExactDiceSession.ContainsGuiPoint(guiPos);
        }

        internal static void SetHasUsedItem(BoardPlayer p, bool val)
        {
            if (p != null && F_HasUsedItem != null) F_HasUsedItem.SetValue(p, val);
        }

        /// <summary>安全索引查询启用道具：原版 GameManager.GetItemFromItemIndex 不做越界检查，此处统一防 IndexOutOfRangeException</summary>
        internal static ItemDetails SafeGetItemDetails(int itemIndex)
        {
            var il = GameManager.ItemList;
            if (il == null || il.enabledItems == null || itemIndex < 0 || itemIndex >= il.enabledItems.Length)
                return null;
            return il.enabledItems[itemIndex];
        }

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            ForgePaths.Root = Path.GetDirectoryName(Info.Location);
            LoadConfig();
            PrintBanner();

            try
            {
                var defs = Forge.LoadDefs();
                int enabledCount = defs.Count(d => d != null && d.enabled);
                Log.LogInfo("[ItemForge] items.json 共 " + defs.Count + " 个道具（启用 " + enabledCount + " 个）");
            }
            catch (Exception e) { Log.LogError("[ItemForge] items.json 校验失败: " + e); }

            var h = new Harmony("yg.pummel.itemforge");
            var patchTypes = new Type[]
            {
                typeof(Patch_ItemListSetup),
                typeof(Patch_ItemList_GetRandomItem),
                typeof(Patch_ItemList_GetItemWithID),
                typeof(Patch_MinigameResults_CalculateItemsForPlayers),
                typeof(Patch_MinigameResults_GiveTeamsNthItemDrop),
                typeof(Patch_GetIsActive),
                typeof(Patch_InventoryUI_OnSelect),
                typeof(Patch_GameBoardController_ClickedItem),
                typeof(Patch_GameBoardController_SpawnNewWeaponGoal),
                typeof(Patch_GameBoardController_EndInteractionSession),
                typeof(Patch_GameBoardController_EndTurn),
                typeof(Patch_GameBoardController_ShowMinigameResults),
                typeof(Patch_GameBoardController_DisableBoard),
                typeof(Patch_GameBoardController_EnableBoard),
                typeof(Patch_GameBoardController_DoActionSimple),
                typeof(Patch_GameBoardController_FinishGame),
                typeof(Patch_GameBoardController_OnDestroy),
                typeof(Patch_GameBoardController_Save),
                typeof(Patch_GameBoardController_Load),
                typeof(Patch_GameBoardController_LoadBoardToRejoinGame),
                typeof(Patch_GameBoardController_RPCNotifyHostOfSuccessfulReconnect),
                typeof(Patch_GameBoardController_RPCRelayEventWithData),
                typeof(Patch_Item_Use),
                typeof(Patch_BoardPlayer_StartTurn),
                typeof(Patch_BoardPlayer_HitDice),
                typeof(Patch_BoardPlayer_Move),
                typeof(Patch_BoardPlayer_ChooseDirection),
                typeof(Patch_BoardPlayer_EndTurn),
                typeof(Patch_BoardPlayer_FinishCurrentInteraction),
                typeof(Patch_BoardPlayer_ApplyDamage),
                typeof(Patch_BoardModifier_ModifyAppliedDamage),
                typeof(Patch_BoardPlayer_SetVisible),
                typeof(Patch_BoardPlayer_KillPlayer),
                typeof(Patch_BoardPlayer_Update),
                typeof(Patch_BoardPlayer_RevivePlayer),
                typeof(Patch_BoardPlayer_StartRespawn)
            };
            int patchedOk = 0;
            for (int i = 0; i < patchTypes.Length; i++)
            {
                try
                {
                    h.PatchAll(patchTypes[i]);
                    patchedOk++;
                }
                catch (Exception pe)
                {
                    Log.LogError("[ItemForge] Harmony 挂钩失败 " + patchTypes[i].Name + ": " + pe);
                }
            }
            Log.LogInfo("[ItemForge] v1.3.3 就绪（Harmony " + patchedOk + "/" + patchTypes.Length + " | 70种效果底座 + 复合积木 + 48件道具 + 大富翁买地/流动黑市）");
        }

        internal static void RunFX(IEnumerator routine)
        {
            if (Instance != null && routine != null)
                Instance.StartCoroutine(routine);
        }

        private void LoadConfig()
        {
            try
            {
                if (File.Exists(ForgePaths.ConfigJson))
                    Cfg = JsonConvert.DeserializeObject<ForgeConfig>(File.ReadAllText(ForgePaths.ConfigJson)) ?? new ForgeConfig();
            }
            catch (Exception e) { Logger.LogWarning("[ItemForge] config.json 读取失败: " + e.Message); }
        }

        private void PrintBanner()
        {
            if (!Cfg.banner) return;
            Log.LogInfo("==================================================");
            Log.LogInfo("  Pummel Party Item Forge v1.3.3   by " + Cfg.author);
            Log.LogInfo("  70种效果底座 + 复合积木连招 + 48件内置道具 + 可选扩展玩法");
            if (!string.IsNullOrEmpty(Cfg.communityText))
                Log.LogInfo("  " + Cfg.communityText);
            Log.LogInfo("==================================================");
        }

        private static bool IsActiveBoardMode(GameBoardController board)
        {
            if (board == null) return false;
            if (GameManager.partyGameMode != PartyGameMode.BoardGame) return false;
            var st = board.BoardState;
            return st != GameBoardState.Loading &&
                   st != GameBoardState.Initializing &&
                   st != GameBoardState.EndingGame &&
                   st != GameBoardState.PummelAwards &&
                   st != GameBoardState.MinigamesOnlyPlay &&
                   st != GameBoardState.Minigame;
        }

        internal static bool CanOpenSandbox(GameBoardController board)
        {
            if (Cfg == null || !Cfg.sandboxEnabled) return false;
            if (!IsActiveBoardMode(board) || !ZP.Net.NetSystem.IsServer) return false;
            if (board.BoardPlayers == null) return false;
            int humanCount = 0;
            for (int i = 0; i < board.BoardPlayers.Count; i++)
            {
                var p = board.BoardPlayers[i];
                if (p != null && p.GamePlayer != null && !p.GamePlayer.IsAI) humanCount++;
            }
            return humanCount <= 1;
        }

        private void Update()
        {
            var curBoard = GameManager.Board;
            if ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) &&
                (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) &&
                Input.GetKeyDown(KeyCode.F9) && IsActiveBoardMode(curBoard))
            {
                TrySafeUnstuck(curBoard);
            }
            if ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) &&
                (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) &&
                Input.GetKeyDown(KeyCode.F10) && IsActiveBoardMode(curBoard))
            {
                ForgeDiagnostics.DumpFreezeSnapshot(curBoard, "ManualSnapshot_Ctrl+Shift+F10");
                NativeAssetVault.ShowBanner("ItemForge 现场诊断快照已保存至 diagnostics.log", LargeTextType.Neutral, 2.4f);
            }
            bool sandboxAllowed = CanOpenSandbox(curBoard);
            if (!sandboxAllowed && (_showSandbox || _sandboxSessionActive))
            {
                _showSandbox = false;
                EndSandboxSession();
            }
            if (sandboxAllowed && Input.GetKeyDown(KeyCode.F8))
            {
                _showSandbox = !_showSandbox;
                _sandboxSessionActive = _showSandbox;
                if (_showSandbox) { Cursor.visible = true; Cursor.lockState = CursorLockMode.None; }
                else EndSandboxSession();
            }

            if ((curBoard == null || GameManager.partyGameMode != PartyGameMode.BoardGame) && _sandboxSessionActive) EndSandboxSession();

            ForgeAimSession.Tick(Time.unscaledDeltaTime);
            ExactDiceSession.Tick();

            bool inMinigame = GameManager.Minigame != null || (curBoard != null && curBoard.BoardState == GameBoardState.Minigame);
            float desiredOverride = TurnControlState.ResolveSandboxTimeScaleOverride(
                _sandboxSessionActive,
                IsActiveBoardMode(curBoard),
                inMinigame,
                _gameSpeed,
                Time.timeScale
            );
            if (desiredOverride > 0f)
                Time.timeScale = desiredOverride;

            if (IsUnlimitedActive())
            {
                var board = GameManager.Board;
                var cur = board != null ? board.CurPlayer : null;
                if (cur != null)
                {
                    if (F_HasUsedItem != null) F_HasUsedItem.SetValue(cur, false);
                    if (F_TurnTimeTaken != null) F_TurnTimeTaken.SetValue(cur, 0f);
                }
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }

            // 视觉装饰旋转/漂浮使用非缩放帧时间（暂停时归零），且仅在棋盘可见且非小游戏时展示与驱动所有棋盘世界 3D 物件（防收费站/地雷/领地/黑市渗入小游戏）
            bool boardWorldVisible = TurnControlState.ShouldShowBoardWorldVisuals(
                IsActiveBoardMode(curBoard),
                inMinigame,
                ChaosVisuals.IsBoardExplicitlyDisabled
            );
            ChaosVisuals.SyncBoardWorldVisibility(boardWorldVisible);
            if (boardWorldVisible)
            {
                float visualDt = Time.timeScale > 0.01f ? Mathf.Min(Time.unscaledDeltaTime, 0.05f) : 0f;
                TurnStatusManager.TickVisuals(visualDt);
                BoardMineManager.Tick(visualDt);
                BoardModesManager.Tick(visualDt);
            }

            if (Time.unscaledTime < _nextPoolCheck) return;
            _nextPoolCheck = Time.unscaledTime + 2f;
            try
            {
                if (Forge.InjectedIds.Count == 0) return;
                var il = GameManager.ItemList;
                if (il == null || !il.IsSetup || il.items == null || il.enabledItems == null) return;

                bool missing = false;
                foreach (var id in Forge.InjectedIds)
                {
                    // 房主在内存态禁用的道具允许不在 enabledItems 中，绝不每 2 秒反复重跑 ItemList.Setup() 破坏槽位索引
                    if (Forge.IsRuntimeDisabledByHost(id)) continue;
                    ItemDetails det = null;
                    for (int i = 0; i < il.items.Length; i++)
                    {
                        if (il.items[i] != null && il.items[i].itemID == id) { det = il.items[i]; break; }
                    }
                    if (det == null) { missing = true; break; }
                    if (!det.GetIsActive()) continue;
                    bool found = false;
                    foreach (var e in il.enabledItems)
                        if (e != null && e.itemID == id) { found = true; break; }
                    if (!found) { missing = true; break; }
                }
                if (!missing) return;

                Forge.Inject(il);
                Forge.EnsureRulesetKnowsItems();
                il.Setup();
                Forge.RebuildInventoryUI();
            }
            catch (Exception e) { Log.LogError("[ItemForge] update tick: " + e); }
        }

        private void OnGUI()
        {
            var board = GameManager.Board;
            bool inMinigame = GameManager.Minigame != null || (board != null && board.BoardState == GameBoardState.Minigame);
            if (!TurnControlState.ShouldShowBoardWorldVisuals(IsActiveBoardMode(board), inMinigame, ChaosVisuals.IsBoardExplicitlyDisabled))
            {
                _boardActiveSince = -1f;
                return;
            }
            if (_boardActiveSince < 0f) _boardActiveSince = Time.unscaledTime;

            ForgeAimSession.DrawAimHUD();
            ExactDiceSession.DrawHUD();
            BoardModesManager.DrawHUD();
            TurnStatusManager.DrawStatusHUD();
            ForgeNetSync.DrawMismatchHUD();

            if (!_showSandbox)
            {
                // P2-01 + 公开发版收口：默认不向普通玩家暴露 F8 沙盒提示；仅前 5 秒显示轻量就绪与安全脱困提示
                if (Time.unscaledTime - _boardActiveSince < 5f || (_sandboxSessionActive && Mathf.Abs(_gameSpeed - 1f) > 0.01f))
                {
                    string hud = CanOpenSandbox(board)
                        ? ("ItemForge v1.3.3 · [F8] 单机沙盒 (倍速:" + _gameSpeed + "x)")
                        : "ItemForge v1.3.3 已就绪 · 脱困 [Ctrl+Shift+F9]";
                    GUI.Box(new Rect(Screen.width * 0.5f - 175f, 8f, 350f, 24f), hud);
                }
                return;
            }

            _winRect = GUI.Window(902026, _winRect, DrawSandboxWindow, "ItemForge v1.3.3 单机测试沙盒 [F8 隐藏]");
        }

        private void DrawSandboxWindow(int winId)
        {
            var board = GameManager.Board;
            var cur = board != null ? board.CurPlayer : null;
            if (cur == null && board != null && board.BoardPlayers != null)
                cur = board.BoardPlayers.FirstOrDefault(p => p != null);

            GUILayout.BeginVertical();
            string curName = cur != null && cur.GamePlayer != null ? cur.GamePlayer.Name : "等待棋盘";
            GUILayout.Label("当前操控: " + curName + "  |  " + _sandboxStatus);

            GUILayout.BeginHorizontal();
            _unlimitedItems = GUILayout.Toggle(_unlimitedItems, " 无限连放+冻倒计时");
            ImmortalDummies = GUILayout.Toggle(ImmortalDummies, " 不死沙包(AI锁1血)");
            MysteryUnowned = GUILayout.Toggle(MysteryUnowned, " 未获得隐藏说明");
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("动画倍速:", GUILayout.Width(64f));
            if (GUILayout.Button(_gameSpeed == 1f ? "[1x]" : "1x")) { _gameSpeed = 1f; Time.timeScale = 1f; }
            if (GUILayout.Button(_gameSpeed == 2f ? "[2x]" : "2x")) { _gameSpeed = 2f; Time.timeScale = 2f; }
            if (GUILayout.Button(_gameSpeed == 4f ? "[4x]" : "4x")) { _gameSpeed = 4f; Time.timeScale = 4f; }
            if (GUILayout.Button("测常规池抽1件")) SandboxTestRandomDrop(cur, false);
            if (GUILayout.Button("测武器库抽1件")) SandboxTestRandomDrop(cur, true);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("全发当前道具到背包(+5)", GUILayout.Height(28f))) SandboxGiveAll(cur, 5);
            if (GUILayout.Button("把AI拉到身边当沙包", GUILayout.Height(28f))) SandboxPullDummies(cur, board);
            if (GUILayout.Button("满血+45钥匙+1奖杯", GUILayout.Height(28f))) SandboxResetPlayers(board);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("模拟下轮开始", GUILayout.Height(26f)))
            {
                if (board != null && board.BoardPlayers != null)
                    foreach (var p in board.BoardPlayers) if (p != null) TurnStatusManager.OnPlayerStartTurn(p);
                _sandboxStatus = "已触发全员 StartTurn（潜伏炸弹/毒奶/变鸡触发）";
            }
            if (GUILayout.Button("模拟本轮结束", GUILayout.Height(26f)))
            {
                if (board != null && board.BoardPlayers != null)
                    foreach (var p in board.BoardPlayers) if (p != null) TurnStatusManager.OnPlayerEndTurn(p);
                _sandboxStatus = "已触发全员 EndTurn（轮数-1）";
            }
            if (GUILayout.Button("清全员状态", GUILayout.Height(26f)))
            {
                if (board != null && board.BoardPlayers != null)
                    foreach (var p in board.BoardPlayers) if (p != null) TurnStatusManager.ForceClearAll(p);
                BoardMineManager.ClearAll();
                TrojanItemManager.ClearAll();
                MinigameWagerManager.ClearAll();
                ExactDiceSession.Close();
                _sandboxStatus = "已清除所有变身、诅咒、陷阱、木马与赌约";
            }
            if (GUILayout.Button("解除卡死", GUILayout.Height(26f)))
            {
                _gameSpeed = 1f;
                if (Time.timeScale > 0.01f) Time.timeScale = GetDefaultBoardTimeScale();
                BoardNavigationHelper.ResetAsyncState();
                ForgeAimSession.Cancel(true);
                ExactDiceSession.Close();
                if (cur != null) ForgeAimSession.RestoreTurnControlFull(cur);
                _sandboxStatus = "已强制重置视角、异步状态与回合控制";
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("搜索:", GUILayout.Width(42f));
            _searchFilter = GUILayout.TextField(_searchFilter ?? "");
            if (GUILayout.Button("清空", GUILayout.Width(48f))) _searchFilter = "";
            GUILayout.EndHorizontal();

            var defs = Forge.CachedDefs;
            _scrollPos = GUILayout.BeginScrollView(_scrollPos, GUILayout.ExpandHeight(true));
            string q = (_searchFilter ?? "").Trim().ToLowerInvariant();

            for (int i = 0; i < defs.Count; i++)
            {
                var def = defs[i];
                if (def == null || !def.enabled) continue;
                if (q.Length > 0 &&
                    (def.name == null || !def.name.ToLowerInvariant().Contains(q)) &&
                    (def.kind == null || !def.kind.ToLowerInvariant().Contains(q)))
                    continue;

                var m = ForgeAimSession.ModeFor(def);
                string tag = m == AimMode.ManualPick ? "[自选]"
                    : m == AimMode.LockedCondition ? "[" + ForgeAimSession.ConditionLabel(def.target == "auto" ? ForgeItem.DefaultTargetMode(def.kind, "leader") : def.target) + "]"
                    : m == AimMode.RandomCast ? "[随机]"
                    : m == AimMode.GlobalZoom ? "[全图]"
                    : "[自身]";

                GUILayout.BeginHorizontal("box");
                GUILayout.Label((i + 1) + ". " + tag + " " + def.name, GUILayout.ExpandWidth(true));
                if (GUILayout.Button("装备", GUILayout.Width(52f)))
                {
                    if (cur != null)
                    {
                        var il = GameManager.ItemList;
                        var det = il != null && il.items != null ? il.items.FirstOrDefault(x => x != null && x.itemID == def.id) : null;
                        int slot = det != null ? det.itemIndex : -1;
                        ForgeAimSession.Begin(cur, def, slot);
                    }
                }
                if (GUILayout.Button("直接放", GUILayout.Width(58f)))
                {
                    if (cur != null)
                    {
                        ForgeItem.ExecuteWithExplicitTarget(cur, def, null);
                        _sandboxStatus = "已释放: " + def.name + "（镜头已自动跟拍）";
                    }
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 24f));
        }

        private void SandboxTestRandomDrop(BoardPlayer cur, bool weaponSpace)
        {
            if (cur == null || GameManager.ItemList == null) return;
            var det = GameManager.ItemList.GetRandomItem(cur, weaponSpace);
            if (det != null)
            {
                cur.GiveItem(det.itemIndex, true, Vector3.zero);
                string poolLabel = weaponSpace ? "武器库宝箱池" : "常规/小游戏池";
                _sandboxStatus = poolLabel + " 抽中: " + det.TranslatedName + " (id=" + det.itemID + ")";
            }
        }

        private void SandboxGiveAll(BoardPlayer cur, byte count)
        {
            if (cur == null) return;
            var il = GameManager.ItemList;
            if (il == null || il.items == null) return;
            int given = 0;
            foreach (var id in Forge.InjectedIds)
            {
                var det = il.items.FirstOrDefault(x => x != null && x.itemID == id);
                if (det == null) continue;
                if (cur.inventory != null && det.itemIndex < cur.inventory.Length)
                {
                    cur.EditInventory(det.itemIndex, count, true);
                    if (cur.ObtainedInventory != null && det.itemIndex < cur.ObtainedInventory.Length && cur.ObtainedInventory[det.itemIndex] == 0)
                        cur.ObtainedInventory[det.itemIndex] = 1;
                    given++;
                }
            }
            _sandboxStatus = "已发放 " + given + " 种道具进背包并解锁图鉴说明";
        }

        private void SandboxPullDummies(BoardPlayer cur, GameBoardController board)
        {
            if (cur == null || board == null || board.BoardPlayers == null || cur.CurrentNode == null) return;
            ImmortalDummies = true;
            var nodes = BoardNavigationHelper.GetPlayableNodes(board)
                .OrderBy(n => Vector3.Distance(n.transform.position, cur.transform.position))
                .ToList();

            int idx = 0;
            foreach (var p in board.BoardPlayers)
            {
                if (p == null || p == cur) continue;
                var targetNode = (idx + 1 < nodes.Count) ? nodes[idx + 1] : cur.CurrentNode;
                p.MoveTeleport(targetNode, false);
                BoardNavigationHelper.SyncPlayerSlotAndDice(p);
                p.ApplyHeal(Mathf.Max(30, (int)p.maxHealth));
                p.SetGoldCount(30 + idx * 8, true); // 错开钥匙数量，方便验证最富/最穷判定！
                p.SetTrophyCount(idx == 0 ? 2 : (idx == 1 ? 1 : 0), true); // 错开奖杯数量，方便验证榜一判定！
                idx++;
            }
            _sandboxStatus = "已拉来 " + idx + " 个不死沙包（已错开奖杯与钥匙数量）";
        }

        private static readonly System.Reflection.FieldInfo F_InteractionStack = typeof(BoardPlayer).GetField("m_interactionSessionStack", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        private static readonly System.Reflection.FieldInfo F_BoardCurrentAction = AccessTools.Field(typeof(GameBoardController), "currentAction");
        private static readonly System.Reflection.FieldInfo F_BoardActiveArrows = AccessTools.Field(typeof(GameBoardController), "activeArrows");
        private static readonly System.Reflection.FieldInfo F_BoardStepsText = AccessTools.Field(typeof(GameBoardController), "m_currentStepsRemainingText");
        private static readonly System.Reflection.MethodInfo M_BoardFinishCurrentAction = AccessTools.Method(typeof(GameBoardController), "FinishCurrentAction");
        private static readonly System.Reflection.FieldInfo F_PlayerTargetNode = AccessTools.Field(typeof(BoardPlayer), "targetNode");
        private static readonly System.Reflection.FieldInfo F_PlayerCurMoveSteps = AccessTools.Field(typeof(BoardPlayer), "curMoveSteps");
        private static readonly System.Reflection.FieldInfo F_PlayerOriginalState = AccessTools.Field(typeof(BoardPlayer), "originalState");

        private static void ClearBoardDirectionArrows(GameBoardController board)
        {
            if (board == null) return;
            try
            {
                var arrows = F_BoardActiveArrows != null ? F_BoardActiveArrows.GetValue(board) as System.Collections.IList : null;
                if (arrows != null)
                {
                    for (int i = 0; i < arrows.Count; i++)
                    {
                        var comp = arrows[i] as Component;
                        if (comp != null && comp.gameObject != null) UnityEngine.Object.Destroy(comp.gameObject);
                    }
                    arrows.Clear();
                }
                var txt = F_BoardStepsText != null ? F_BoardStepsText.GetValue(board) as UIWorldText : null;
                if (txt != null)
                {
                    txt.Kill();
                    F_BoardStepsText.SetValue(board, null);
                }
            }
            catch { }
        }

        /// <summary>无作弊局内强制安全脱困 (Ctrl+Shift+F9): 记录完整现场黑匣子快照，按真实卡死阶段安全清理交互/走路/岔路状态并由房主全房同步推进，绝不单端造失步</summary>
        internal void TrySafeUnstuck(GameBoardController board)
        {
            try
            {
                // 1. 先保留卡死前的真实完整现场快照，方便玩家导出发群定位
                ForgeDiagnostics.DumpFreezeSnapshot(board, "Ctrl+Shift+F9");
                _unstuckConfirmUntil = -1f;

                var cur = board != null ? board.CurPlayer : null;
                var prevState = cur != null ? cur.PlayerState : BoardPlayerState.Idle;
                var curAction = (board != null && F_BoardCurrentAction != null) ? F_BoardCurrentAction.GetValue(board) as BoardAction : null;
                bool wasPreRoll = !BoardNavigationHelper.HasHitDiceInEpoch(BoardNavigationHelper.TurnActionEpoch);
                bool stuckInMovement = (curAction is ActionMovePlayer) || (curAction is ActionChooseDirection) ||
                    prevState == BoardPlayerState.Moving || prevState == BoardPlayerState.WaitingIntersection ||
                    prevState == BoardPlayerState.CompletedDirectionChoice || prevState == BoardPlayerState.MoveArc ||
                    prevState == BoardPlayerState.MoveJump || prevState == BoardPlayerState.MoveTeleport;

                _gameSpeed = 1f;
                if (IsActiveBoardMode(board) && GameManager.Minigame == null && Time.timeScale > 0.01f)
                    Time.timeScale = GetDefaultBoardTimeScale();
                ForgeAimSession.Cancel(false);
                ForgeAimSession.CancelClientCastFallback();
                ExactDiceSession.Close();
                ExactDiceSession.CancelPendingAck();
                bool hadModesPrompt = BoardModesManager.HasActivePrompt;
                BoardModesManager.ForceUnstuck(board);
                BoardNavigationHelper.ResetAsyncState();

                // 2. 清理原生残余 TurnSkip 与岔路箭头
                if (board != null && board.BoardPlayers != null)
                {
                    for (int pi = 0; pi < board.BoardPlayers.Count; pi++)
                        if (board.BoardPlayers[pi] != null) board.BoardPlayers[pi].TurnSkip = 0;
                }
                ClearBoardDirectionArrows(board);

                // 3. 强制关闭残留背包 UI 与原版棋盘交互弹窗
                try
                {
                    var ui = GameManager.UIController;
                    if (ui != null)
                    {
                        if (ui.InventoryUI != null) ui.InventoryUI.Hide();
                        if (ui.BoardPopupDialog != null && ui.BoardPopupDialog.window != null)
                            ui.BoardPopupDialog.window.SetState(MainMenuWindowState.Hidden);
                    }
                }
                catch { }

                // 4. 仅在确实处于交互会话时清理交互栈（严禁对走路/岔路态无脑调用 EndInteractionSession(0f) 往队列硬塞幽灵 ActionMovePlayer！）
                bool wasInInteraction = cur != null && cur.IsInInteractionSession;
                if (cur != null && wasInInteraction)
                {
                    try
                    {
                        int guard = 0;
                        while (cur.IsInInteractionSession && guard < 8)
                        {
                            guard++;
                            cur.FinishCurrentInteraction();
                        }
                        if (cur.IsInInteractionSession && F_InteractionStack != null)
                        {
                            var stackObj = F_InteractionStack.GetValue(cur);
                            if (stackObj != null)
                            {
                                var clearM = stackObj.GetType().GetMethod("Clear", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                                if (clearM != null) clearM.Invoke(stackObj, null);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        ForgeDiagnostics.RecordException("TrySafeUnstuck.ClearInteraction", ex);
                    }
                }

                // 5. 按卡死阶段与联机角色分流脱困，保证房主与所有客机状态收敛
                bool isAuthority = ZP.Net.NetSystem.IsServer || !ZP.Net.NetSystem.IsConnected;
                string unstuckActionDesc = "local-cleanup";
                if (!hadModesPrompt && board != null && board.BoardState == GameBoardState.PlayTurns)
                {
                    if (cur == null)
                    {
                        if (isAuthority && curAction != null)
                        {
                            try
                            {
                                if (M_BoardFinishCurrentAction != null)
                                    M_BoardFinishCurrentAction.Invoke(board, null);
                            }
                            catch { }
                            ForgeNetSync.BroadcastHostUnstuck(board, null, ForgeNetSync.UNSTUCK_MODE_END_TURN_CLEANUP);
                            unstuckActionDesc = "host-clear-orphan-action";
                        }
                    }
                    else if (stuckInMovement)
                    {
                        // 清理残留移动目标格与剩余步数，对齐当前节点
                        try
                        {
                            if (F_PlayerTargetNode != null) F_PlayerTargetNode.SetValue(cur, null);
                            if (F_PlayerCurMoveSteps != null) F_PlayerCurMoveSteps.SetValue(cur, 0);
                            if (cur.CurrentNode != null) BoardNavigationHelper.SyncPlayerSlotAndDice(cur);
                        }
                        catch { }

                        if (isAuthority)
                        {
                            // 房主/单机权威结束卡死的移动动作并同步全房清理后广播标准 EndTurn，绝不把坏掉的 ActionMovePlayer 留到下一个岔路！
                            if (cur.LocalHealth > 0 && cur.PlayerState != BoardPlayerState.Dead && cur.PlayerState != BoardPlayerState.Dying)
                                cur.SetState(BoardPlayerState.Idle, false);
                            try
                            {
                                if (curAction != null && M_BoardFinishCurrentAction != null)
                                    M_BoardFinishCurrentAction.Invoke(board, null);
                            }
                            catch { }
                            ForgeNetSync.BroadcastHostUnstuck(board, cur, ForgeNetSync.UNSTUCK_MODE_END_TURN_CLEANUP);
                            board.QueueAction(new ActionSimple(SimpleBoardAction.EndTurn));
                            unstuckActionDesc = "host-finish-move-and-endturn";
                        }
                        else
                        {
                            // 客机绝不私自把 CurPlayer 强改成 GetTurnInput 制造单端假移动
                            BoardCameraDirector.RestoreDefaultCamera(board, cur.transform);
                            unstuckActionDesc = "guest-move-cleanup-notify-host";
                        }
                    }
                    else if (cur.LocalHealth <= 0 || cur.PlayerState == BoardPlayerState.Dead || cur.PlayerState == BoardPlayerState.Dying)
                    {
                        if (isAuthority)
                        {
                            try
                            {
                                if (curAction != null && M_BoardFinishCurrentAction != null)
                                    M_BoardFinishCurrentAction.Invoke(board, null);
                            }
                            catch { }
                            ForgeNetSync.BroadcastHostUnstuck(board, cur, ForgeNetSync.UNSTUCK_MODE_END_TURN_CLEANUP);
                            board.QueueAction(new ActionSimple(SimpleBoardAction.EndTurn));
                            unstuckActionDesc = "host-dead-curplayer-endturn";
                        }
                    }
                    else if (isAuthority)
                    {
                        try
                        {
                            if (curAction != null && !(curAction is ActionKillPlayer) && M_BoardFinishCurrentAction != null)
                                M_BoardFinishCurrentAction.Invoke(board, null);
                            if (cur.CurrentNode != null) BoardNavigationHelper.SyncPlayerSlotAndDice(cur);
                        }
                        catch { }

                        BoardPlayerState origState = BoardPlayerState.Idle;
                        try
                        {
                            if (F_PlayerOriginalState != null)
                                origState = (BoardPlayerState)F_PlayerOriginalState.GetValue(cur);
                        }
                        catch { }

                        ForgeAimSession.RestoreTurnControlFull(cur);
                        // 联机关键修复：房主按脱困必须广播 MSG_HOST_UNSTUCK_SYNC 同步解锁并恢复客机控制权，
                        // 若曾打开过背包且 originalState 为 GetTurnInput，顺带补发原生 CloseInventory 兼容旧版客机！
                        ForgeNetSync.BroadcastHostUnstuck(board, cur, ForgeNetSync.UNSTUCK_MODE_RESTORE_TURN);
                        bool safeNativeCloseInv = ZP.Net.NetSystem.IsConnected &&
                            (prevState == BoardPlayerState.InventoryOpen ||
                             (wasPreRoll && cur.HasUsedItem && origState == BoardPlayerState.GetTurnInput));
                        if (safeNativeCloseInv)
                        {
                            board.QueueAction(new ActionSimple(SimpleBoardAction.CloseInventory));
                            unstuckActionDesc = "host-sync-restore-and-close-inventory";
                        }
                        else
                        {
                            unstuckActionDesc = "host-sync-restore-turn-input";
                        }
                    }
                    else if (cur.GamePlayer != null && cur.GamePlayer.IsLocalPlayer && !cur.GamePlayer.IsAI &&
                             wasPreRoll && cur.MoveStepsRemaining <= 0)
                    {
                        // 客机自己回合摇骰前卡在开包/Idle/ItemEquipped 时，本地自救恢复输入并同步关闭背包
                        if (prevState == BoardPlayerState.InventoryOpen && ZP.Net.NetSystem.IsConnected)
                        {
                            board.QueueAction(new ActionSimple(SimpleBoardAction.CloseInventory));
                            unstuckActionDesc = "local-owner-close-inventory";
                        }
                        else
                        {
                            try
                            {
                                if (cur.CurrentNode != null) BoardNavigationHelper.SyncPlayerSlotAndDice(cur);
                            }
                            catch { }
                            ForgeAimSession.RestoreTurnControlFull(cur);
                            unstuckActionDesc = "local-owner-restore-turn-input";
                        }
                    }
                    else if (board.Camera != null)
                    {
                        BoardCameraDirector.RestoreDefaultCamera(board, cur.transform);
                    }
                }

                if (!ZP.Net.NetSystem.IsServer && ZP.Net.NetSystem.IsConnected && board != null)
                {
                    BoardPlayer localPlayer = board.BoardPlayers != null
                        ? board.BoardPlayers.FirstOrDefault(p => p != null && p.GamePlayer != null && p.GamePlayer.IsLocalPlayer)
                        : null;
                    ForgeNetSync.RequestHostUnstuck(board, localPlayer);
                }
                ForgeDiagnostics.Record(
                    "Unstuck",
                    "action=" + unstuckActionDesc
                    + " prevState=" + prevState
                    + " curAction=" + (curAction != null ? curAction.GetType().Name : "null")
                    + " cur=" + (cur != null && cur.GamePlayer != null ? cur.GamePlayer.Name : "null")
                    + " postState=" + (cur != null ? cur.PlayerState.ToString() : "null")
                );
                Log.LogInfo("[ItemForge] 已执行安全脱困 (Ctrl+Shift+F9, " + unstuckActionDesc + ")，现场快照已写入 diagnostics.log");
                NativeAssetVault.ShowBanner(
                    isAuthority
                        ? (stuckInMovement ? "房主已强制结束卡死移动并推进下一回合 · 日志已存" : "ItemForge 安全脱困完成 · 现场日志已存至 diagnostics.log")
                        : "已清理本地界面并通知房主按 Ctrl+Shift+F9 同步脱困",
                    LargeTextType.Neutral,
                    3.2f
                );
            }
            catch (Exception e)
            {
                ForgeDiagnostics.RecordException("TrySafeUnstuck", e);
                Log.LogWarning("[ItemForge] TrySafeUnstuck 异常: " + e.Message);
            }
        }

        /// <summary>客机收到房主 Ctrl+Shift+F9 广播后，同步清锁/清弹窗/清卡死 Action 并恢复本回合输入与底部按键条</summary>
        internal void ApplyHostUnstuckSync(GameBoardController board, BoardPlayer target, byte mode)
        {
            if (ZP.Net.NetSystem.IsServer || board == null) return;
            try
            {
                ForgeDiagnostics.DumpFreezeSnapshot(board, "HostUnstuckSync_mode" + mode);
                _gameSpeed = 1f;
                if (IsActiveBoardMode(board) && GameManager.Minigame == null && Time.timeScale > 0.01f)
                    Time.timeScale = GetDefaultBoardTimeScale();

                ForgeAimSession.Cancel(false);
                ForgeAimSession.CancelClientCastFallback();
                ExactDiceSession.Close();
                ExactDiceSession.CancelPendingAck();
                BoardModesManager.ForceUnstuck(board);
                BoardNavigationHelper.ResetAsyncState();

                if (board.BoardPlayers != null)
                {
                    for (int pi = 0; pi < board.BoardPlayers.Count; pi++)
                        if (board.BoardPlayers[pi] != null) board.BoardPlayers[pi].TurnSkip = 0;
                }
                ClearBoardDirectionArrows(board);

                try
                {
                    var ui = GameManager.UIController;
                    if (ui != null)
                    {
                        if (ui.InventoryUI != null) ui.InventoryUI.Hide();
                        if (ui.BoardPopupDialog != null && ui.BoardPopupDialog.window != null)
                            ui.BoardPopupDialog.window.SetState(MainMenuWindowState.Hidden);
                    }
                }
                catch { }

                var cur = board.CurPlayer ?? target;
                if (cur != null && cur.IsInInteractionSession)
                {
                    try
                    {
                        int guard = 0;
                        while (cur.IsInInteractionSession && guard < 8)
                        {
                            guard++;
                            cur.FinishCurrentInteraction();
                        }
                        if (cur.IsInInteractionSession && F_InteractionStack != null)
                        {
                            var stackObj = F_InteractionStack.GetValue(cur);
                            if (stackObj != null)
                            {
                                var clearM = stackObj.GetType().GetMethod("Clear", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                                if (clearM != null) clearM.Invoke(stackObj, null);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        ForgeDiagnostics.RecordException("ApplyHostUnstuckSync.ClearInteraction", ex);
                    }
                }

                var curAction = F_BoardCurrentAction != null ? F_BoardCurrentAction.GetValue(board) as BoardAction : null;
                if (curAction != null)
                {
                    // P2-2: 与房主 TrySafeUnstuck 对齐，除 ActionKillPlayer 外统一结束卡死动作，防客机残留 ActionDoNodeEvent/ActionUseItem/ActionSpawnGoal
                    bool shouldFinishLocal = (mode == ForgeNetSync.UNSTUCK_MODE_END_TURN_CLEANUP) ||
                        !(curAction is ActionKillPlayer);
                    if (shouldFinishLocal && M_BoardFinishCurrentAction != null)
                    {
                        try { M_BoardFinishCurrentAction.Invoke(board, null); } catch { }
                    }
                }

                if (mode == ForgeNetSync.UNSTUCK_MODE_END_TURN_CLEANUP)
                {
                    if (cur != null)
                    {
                        try
                        {
                            if (F_PlayerTargetNode != null) F_PlayerTargetNode.SetValue(cur, null);
                            if (F_PlayerCurMoveSteps != null) F_PlayerCurMoveSteps.SetValue(cur, 0);
                            if (cur.CurrentNode != null) BoardNavigationHelper.SyncPlayerSlotAndDice(cur);
                        }
                        catch { }
                        if (cur.LocalHealth > 0 && cur.PlayerState != BoardPlayerState.Dead && cur.PlayerState != BoardPlayerState.Dying)
                            cur.SetState(BoardPlayerState.Idle, false);
                    }
                }
                else if (mode == ForgeNetSync.UNSTUCK_MODE_RESTORE_TURN && cur != null && board.BoardState == GameBoardState.PlayTurns)
                {
                    if (cur.LocalHealth > 0 && cur.PlayerState != BoardPlayerState.Dead && cur.PlayerState != BoardPlayerState.Dying)
                    {
                        try
                        {
                            if (cur.CurrentNode != null) BoardNavigationHelper.SyncPlayerSlotAndDice(cur);
                        }
                        catch { }
                        ForgeAimSession.RestoreTurnControlFull(cur);
                    }
                }

                ForgeDiagnostics.Record(
                    "HostUnstuckSync",
                    "mode=" + mode
                    + " cur=" + (cur != null && cur.GamePlayer != null ? cur.GamePlayer.Name : "null")
                    + " postState=" + (cur != null ? cur.PlayerState.ToString() : "null")
                );
                NativeAssetVault.ShowBanner("已同步房主安全脱困，恢复本回合操作", LargeTextType.Neutral, 2.6f);
            }
            catch (Exception e)
            {
                ForgeDiagnostics.RecordException("ApplyHostUnstuckSync", e);
                Log.LogWarning("[ItemForge] ApplyHostUnstuckSync 异常: " + e.Message);
            }
        }

        private void SandboxResetPlayers(GameBoardController board)
        {
            if (board == null || board.BoardPlayers == null) return;
            foreach (var p in board.BoardPlayers)
            {
                if (p == null) continue;
                p.ApplyHeal(Mathf.Max(30, (int)p.maxHealth));
                p.SetGoldCount(45, true);
                if (p.GoalScore < 1) p.SetTrophyCount(1, true);
            }
            _sandboxStatus = "全员已补满生命 + 45 钥匙（足够直接开宝箱！）+ 至少 1 奖杯";
        }
    }

    // ============================ 棋盘实体地雷与收费站管理器 (v4.4 / v5.0) ============================
    internal class BoardMineEntry
    {
        public BoardNode node;
        public Vector3 worldPos;
        public short ownerGlobalId;
        public int damage;
        public bool armedForOwner;
        public float pulsePhase;
        public GameObject visualObj;
    }

    internal class BoardTollEntry
    {
        public BoardNode node;
        public Vector3 worldPos;
        public short ownerGlobalId;
        public int fee;
        public int remainingTurns;
        public float pulsePhase;
        public GameObject visualObj;
        public readonly Dictionary<short, int> lastChargedTurnByPlayer = new Dictionary<short, int>();
    }

    internal static class BoardMineManager
    {
        private static readonly List<BoardMineEntry> Mines = new List<BoardMineEntry>();
        private static readonly List<BoardTollEntry> TollGates = new List<BoardTollEntry>();

        internal static void ClearAll()
        {
            for (int i = 0; i < Mines.Count; i++)
                if (Mines[i] != null && Mines[i].visualObj != null)
                    UnityEngine.Object.Destroy(Mines[i].visualObj);
            Mines.Clear();
            for (int i = 0; i < TollGates.Count; i++)
                if (TollGates[i] != null && TollGates[i].visualObj != null)
                    UnityEngine.Object.Destroy(TollGates[i].visualObj);
            TollGates.Clear();
        }

        internal static void PlaceMine(BoardPlayer owner, BoardNode node, int dmg)
        {
            if (owner == null || node == null) return;
            // 同格不重复叠放，覆盖为新地雷
            for (int i = Mines.Count - 1; i >= 0; i--)
            {
                if (Mines[i].node == node)
                {
                    if (Mines[i].visualObj != null) UnityEngine.Object.Destroy(Mines[i].visualObj);
                    Mines.RemoveAt(i);
                }
            }
            Vector3 pos = node.transform.position;
            var entry = new BoardMineEntry
            {
                node = node,
                worldPos = pos,
                ownerGlobalId = TurnStatusManager.KeyOf(owner),
                damage = Mathf.Max(3, dmg),
                armedForOwner = false,
                pulsePhase = 0f,
                visualObj = ChaosVisuals.BuildMineModel(pos),
            };
            Mines.Add(entry);
            // U-01: 同格已存在收费站时给出组合叠放提示
            if (TollGates.Any(g => g != null && g.node == node))
                NativeAssetVault.PopWorldText(owner, "同格叠放：地雷 + 收费站双倍惊喜!", WorldTextType.GiveGold, 2.0f);
        }

        internal static void PlaceTollGate(BoardPlayer owner, BoardNode node, int fee, int turns)
        {
            if (owner == null || node == null) return;
            for (int i = TollGates.Count - 1; i >= 0; i--)
            {
                if (TollGates[i].node == node)
                {
                    if (TollGates[i].visualObj != null) UnityEngine.Object.Destroy(TollGates[i].visualObj);
                    TollGates.RemoveAt(i);
                }
            }
            Vector3 pos = node.transform.position;
            var entry = new BoardTollEntry
            {
                node = node,
                worldPos = pos,
                ownerGlobalId = TurnStatusManager.KeyOf(owner),
                fee = Mathf.Clamp(fee > 0 ? fee : 6, 1, 99),
                remainingTurns = Mathf.Clamp(turns > 0 ? turns : 3, 1, 10),
                pulsePhase = 0f,
                visualObj = ChaosVisuals.BuildTollGateModel(pos),
            };
            TollGates.Add(entry);
            // U-01: 同格已存在地雷时给出组合叠放提示
            if (Mines.Any(m => m != null && m.node == node))
                NativeAssetVault.PopWorldText(owner, "同格叠放：收费站 + 地雷双倍惊喜!", WorldTextType.GiveGold, 2.0f);
        }

        internal static List<MineSaveRecord> ExportMines()
        {
            var res = new List<MineSaveRecord>();
            for (int i = 0; i < Mines.Count; i++)
            {
                var m = Mines[i];
                if (m == null || m.node == null) continue;
                res.Add(new MineSaveRecord { nodeId = m.node.NodeID, ownerGlobalId = m.ownerGlobalId, damage = m.damage, armedForOwner = m.armedForOwner });
            }
            return res;
        }

        internal static List<TollSaveRecord> ExportTollGates()
        {
            var res = new List<TollSaveRecord>();
            for (int i = 0; i < TollGates.Count; i++)
            {
                var g = TollGates[i];
                if (g == null || g.node == null || g.remainingTurns <= 0) continue;
                res.Add(new TollSaveRecord { nodeId = g.node.NodeID, ownerGlobalId = g.ownerGlobalId, fee = g.fee, remainingTurns = g.remainingTurns });
            }
            return res;
        }

        internal static void RestoreFromSave(GameBoardController board, List<MineSaveRecord> mines, List<TollSaveRecord> tolls)
        {
            ClearAll();
            if (board == null || board.BoardNodes == null) return;
            var byId = new Dictionary<int, BoardNode>();
            for (int i = 0; i < board.BoardNodes.Length; i++)
                if (board.BoardNodes[i] != null) byId[board.BoardNodes[i].NodeID] = board.BoardNodes[i];

            if (mines != null)
            {
                for (int i = 0; i < mines.Count; i++)
                {
                    var rec = mines[i];
                    BoardNode node;
                    if (rec == null || !byId.TryGetValue(rec.nodeId, out node) || node == null) continue;
                    Vector3 pos = node.transform.position;
                    Mines.Add(new BoardMineEntry
                    {
                        node = node,
                        worldPos = pos,
                        ownerGlobalId = rec.ownerGlobalId,
                        damage = Mathf.Max(3, rec.damage),
                        armedForOwner = rec.armedForOwner,
                        pulsePhase = 0f,
                        visualObj = ChaosVisuals.BuildMineModel(pos),
                    });
                }
            }
            if (tolls != null)
            {
                for (int i = 0; i < tolls.Count; i++)
                {
                    var rec = tolls[i];
                    BoardNode node;
                    if (rec == null || rec.remainingTurns <= 0 || !byId.TryGetValue(rec.nodeId, out node) || node == null) continue;
                    Vector3 pos = node.transform.position;
                    TollGates.Add(new BoardTollEntry
                    {
                        node = node,
                        worldPos = pos,
                        ownerGlobalId = rec.ownerGlobalId,
                        fee = Mathf.Clamp(rec.fee > 0 ? rec.fee : 6, 1, 99),
                        remainingTurns = Mathf.Clamp(rec.remainingTurns, 1, 10),
                        pulsePhase = 0f,
                        visualObj = ChaosVisuals.BuildTollGateModel(pos),
                    });
                }
            }
        }

        internal static void OnPlayerEndTurn(BoardPlayer player)
        {
            if (player == null) return;
            short gid = TurnStatusManager.KeyOf(player);
            for (int i = 0; i < Mines.Count; i++)
            {
                if (Mines[i].ownerGlobalId == gid && !Mines[i].armedForOwner)
                {
                    // 离开埋雷格后对自己也彻底激活（下轮健忘走过照样炸！）
                    if (player.CurrentNode != Mines[i].node)
                        Mines[i].armedForOwner = true;
                }
            }
            for (int i = TollGates.Count - 1; i >= 0; i--)
            {
                var g = TollGates[i];
                if (g == null) { TollGates.RemoveAt(i); continue; }
                if (g.ownerGlobalId == gid)
                {
                    g.remainingTurns--;
                    if (g.remainingTurns <= 0)
                    {
                        if (g.visualObj != null) UnityEngine.Object.Destroy(g.visualObj);
                        TollGates.RemoveAt(i);
                    }
                }
            }
        }

        internal static void Tick(float dt)
        {
            if (Mines.Count == 0 && TollGates.Count == 0) return;
            var board = GameManager.Board;
            if (board == null || board.BoardPlayers == null || board.BoardState != GameBoardState.PlayTurns) return;

            for (int i = Mines.Count - 1; i >= 0; i--)
            {
                var m = Mines[i];
                if (m == null || m.node == null)
                {
                    if (m != null && m.visualObj != null) UnityEngine.Object.Destroy(m.visualObj);
                    Mines.RemoveAt(i);
                    continue;
                }
                m.pulsePhase += dt;
                if (m.visualObj == null) m.visualObj = ChaosVisuals.BuildMineModel(m.worldPos);
                var lightDot = m.visualObj.transform.Find("MineBlink");
                if (lightDot != null)
                {
                    float s = 0.14f + Mathf.Abs(Mathf.Sin(m.pulsePhase * 6.5f)) * 0.12f;
                    lightDot.localScale = new Vector3(s, s, s);
                }

                // P1-02: 联机下仅房主权威判定踩雷并广播，杜绝客机插值坐标误差导致双端引爆不一致
                if (!ZP.Net.NetSystem.IsServer) continue;

                // 检测任意存活玩家路过或停在雷区（1.1m 半径），排除原生大礼盒与电磁囚禁保护态
                BoardPlayer triggeredBy = null;
                foreach (var p in board.BoardPlayers)
                {
                    if (p == null || p.LocalHealth <= 0 || p.PlayerState == BoardPlayerState.Dead || p.PlayerState == BoardPlayerState.Dying ||
                        p.PresentScript != null || p.TwitchMapEvent)
                        continue;
                    // 跳过正在高空飞跃/传送的（X03: 倒车魔咒玩家仍贴地走过，正常踩雷！）
                    if ((p.PlayerState == BoardPlayerState.MoveArc && !BoardNavigationHelper.IsReverseWalking(p)) || p.PlayerState == BoardPlayerState.MoveTeleport)
                        continue;
                    short pgid = TurnStatusManager.KeyOf(p);
                    if (pgid == m.ownerGlobalId && !m.armedForOwner) continue;
                    // S01: 团队模式下关闭友军伤害时，队友经过自己的地雷不会误炸
                    var mineOwner = TurnStatusManager.FindByGlobalId(m.ownerGlobalId);
                    if (mineOwner != null && pgid != m.ownerGlobalId && !ForgeItem.IsHostileTarget(mineOwner, p)) continue;

                    // P1-06: 校验 Y 轴高度差，杜绝多层立体立交桥跨层误触
                    if (Mathf.Abs(p.transform.position.y - m.worldPos.y) > 1.5f) continue;
                    Vector3 delta = p.transform.position - m.worldPos;
                    delta.y = 0f;
                    if (delta.sqrMagnitude < 1.25f * 1.25f)
                    {
                        triggeredBy = p;
                        break;
                    }
                }

                if (triggeredBy != null)
                {
                    int nodeId = m.node != null ? m.node.NodeID : -1;
                    if (m.visualObj != null) UnityEngine.Object.Destroy(m.visualObj);
                    Mines.RemoveAt(i);

                    var owner = TurnStatusManager.FindByGlobalId(m.ownerGlobalId);
                    string vName = triggeredBy.GamePlayer != null ? triggeredBy.GamePlayer.Name : "倒霉蛋";
                    NativeAssetVault.SpawnExplosion(triggeredBy.MidPoint, 1.25f, 1.0f);
                    BoardCameraDirector.Shake(0.9f);
                    NativeAssetVault.ShowBanner("轰隆! " + vName + " 踩中了棋盘隐形地雷!", LargeTextType.PlayerKilled, 2.1f);

                    // P1-06 & P1-02: 行进中（含倒车魔咒）踩雷绝不把玩家打到 0HP，防止原生 ActionMovePlayer 续走产生 0 血僵尸卡死
                    int appliedDmg = m.damage;
                    bool clampedMidWalk = false;
                    if ((triggeredBy.PlayerState == BoardPlayerState.Moving || BoardNavigationHelper.IsReverseWalking(triggeredBy)) && appliedDmg >= triggeredBy.LocalHealth)
                    {
                        appliedDmg = Mathf.Max(0, triggeredBy.LocalHealth - 1);
                        clampedMidWalk = true;
                    }

                    // P0-3: 先在房主侧过统一防御管线（礼盒/幽灵/仙人掌/替死偶），再把权威结果位掩码广播给客机精准重放！
                    byte outcomeFlags = clampedMidWalk ? MineOutcomeFlags.CLAMPED_MIDWALK : (byte)0;
                    short patsyGid = -1;
                    var defDec = EffectDefenseHelper.ApplyDefense(EffectCategory.DamageWithRagdoll, owner, triggeredBy, m.worldPos, 24f, true);
                    if (defDec.Outcome == DefenseOutcome.BlockedByPresent)
                    {
                        outcomeFlags |= MineOutcomeFlags.BLOCKED_PRESENT;
                    }
                    else if (defDec.Outcome == DefenseOutcome.BlockedByGhost)
                    {
                        outcomeFlags |= MineOutcomeFlags.BLOCKED_GHOST;
                    }
                    else if (defDec.Outcome == DefenseOutcome.BlockedByCactus)
                    {
                        outcomeFlags |= MineOutcomeFlags.BROKE_CACTUS;
                    }
                    else if (defDec.Outcome == DefenseOutcome.Proceed)
                    {
                        TurnStatusManager.LastDamageConsumedScapegoat = false;
                        TurnStatusManager.LastDamageScapegoatPatsyGid = -1;
                        if (appliedDmg > 0)
                            ForgeItem.HurtRaw(owner, triggeredBy, appliedDmg, clampedMidWalk ? "ItemForge_MineNonLethal" : "ItemForge_Mine", true);
                        if (TurnStatusManager.LastDamageConsumedScapegoat)
                        {
                            outcomeFlags |= MineOutcomeFlags.CONSUMED_SCAPEGOAT;
                            patsyGid = TurnStatusManager.LastDamageScapegoatPatsyGid;
                        }
                        else
                        {
                            if (defDec.AllowRagdoll)
                                ChaosVisuals.SafeRagdoll(triggeredBy, m.worldPos + Vector3.down, 24f, 1.7f);
                            NativeAssetVault.PopWorldText(
                                triggeredBy,
                                clampedMidWalk
                                    ? (appliedDmg > 0 ? ("踩雷重创! -" + appliedDmg + "HP(剩1HP)") : "踩雷惊险保命!(剩1HP)")
                                    : ("踩雷炸飞! -" + appliedDmg + "HP"),
                                WorldTextType.SwiftShootersBomb,
                                2.1f
                            );
                        }
                    }

                    ForgeNetSync.BroadcastMineDetonate(triggeredBy, nodeId, appliedDmg, outcomeFlags, patsyGid);
                }
            }

            // v5.0 黑心过路费收费站：由房主权威判定经过并广播给全房同步特效与扣费，杜绝客机插值坐标误差导致不同步
            int curTurn = board.CurTurnNum;
            for (int i = TollGates.Count - 1; i >= 0; i--)
            {
                var g = TollGates[i];
                if (g == null || g.node == null)
                {
                    if (g != null && g.visualObj != null) UnityEngine.Object.Destroy(g.visualObj);
                    TollGates.RemoveAt(i);
                    continue;
                }
                g.pulsePhase += dt;
                if (g.visualObj == null) g.visualObj = ChaosVisuals.BuildTollGateModel(g.worldPos);
                var coinTop = g.visualObj.transform.Find("TollSign");
                if (coinTop != null) coinTop.Rotate(Vector3.up, 120f * dt);

                if (!ZP.Net.NetSystem.IsServer) continue;

                foreach (var p in board.BoardPlayers)
                {
                    if (p == null || p.LocalHealth <= 0 || p.PlayerState == BoardPlayerState.Dead || p.PlayerState == BoardPlayerState.Dying ||
                        p.PresentScript != null || p.TwitchMapEvent)
                        continue;
                    if ((p.PlayerState == BoardPlayerState.MoveArc && !BoardNavigationHelper.IsReverseWalking(p)) || p.PlayerState == BoardPlayerState.MoveTeleport)
                        continue;
                    short pgid = TurnStatusManager.KeyOf(p);
                    if (pgid == g.ownerGlobalId) continue;
                    // S01: 团队模式下关闭友军伤害时，队友免费通过己方收费站
                    var tollOwner = TurnStatusManager.FindByGlobalId(g.ownerGlobalId);
                    if (tollOwner != null && !ForgeItem.IsHostileTarget(tollOwner, p)) continue;

                    int lastTurn;
                    if (g.lastChargedTurnByPlayer.TryGetValue(pgid, out lastTurn) && lastTurn == curTurn)
                        continue;

                    // P1-06: 校验 Y 轴高度差，杜绝多层立体桥跨层收过路费
                    if (Mathf.Abs(p.transform.position.y - g.worldPos.y) > 1.5f) continue;
                    Vector3 delta = p.transform.position - g.worldPos;
                    delta.y = 0f;
                    if (delta.sqrMagnitude < 1.35f * 1.35f)
                    {
                        g.lastChargedTurnByPlayer[pgid] = curTurn;
                        int paid = Mathf.Min(g.fee, Mathf.Max(0, p.Gold));
                        var owner = TurnStatusManager.FindByGlobalId(g.ownerGlobalId);
                        ForgeNetSync.BroadcastTollTrigger(p, g.node.NodeID, g.ownerGlobalId, paid);
                        if (paid > 0)
                        {
                            p.RemoveGold(paid, true, false);
                            if (owner != null)
                            {
                                owner.GiveGold(paid, true);
                                NativeAssetVault.SpawnFlyingKeys(p.MidPoint, owner.MidPoint, Mathf.Min(8, paid));
                                ChaosVisuals.PlayPitchedClip(owner.sfxCurrencyGain, owner.MidPoint, 1.25f, 0.9f);
                                NativeAssetVault.PopWorldText(owner, "收费站进账 +" + paid + " 钥匙!", WorldTextType.GiveGold, 2.0f);
                            }
                            NativeAssetVault.PopWorldText(p, "黑心过路费 -" + paid + " 钥匙!", WorldTextType.Damage, 2.0f);
                        }
                        else
                        {
                            NativeAssetVault.PopWorldText(p, "身无分文白嫖过站!", WorldTextType.Static, 1.6f);
                        }
                    }
                }
            }
        }

        internal static void ApplyTollFromHost(BoardPlayer payer, int nodeId, short ownerGid, int paid)
        {
            if (payer == null) return;
            var owner = TurnStatusManager.FindByGlobalId(ownerGid);
            if (paid > 0)
            {
                if (owner != null)
                {
                    NativeAssetVault.SpawnFlyingKeys(payer.MidPoint, owner.MidPoint, Mathf.Min(8, paid));
                    ChaosVisuals.PlayPitchedClip(owner.sfxCurrencyGain, owner.MidPoint, 1.25f, 0.9f);
                    NativeAssetVault.PopWorldText(owner, "收费站进账 +" + paid + " 钥匙!", WorldTextType.GiveGold, 2.0f);
                }
                NativeAssetVault.PopWorldText(payer, "黑心过路费 -" + paid + " 钥匙!", WorldTextType.Damage, 2.0f);
            }
            else
            {
                NativeAssetVault.PopWorldText(payer, "身无分文白嫖过站!", WorldTextType.Static, 1.6f);
            }
        }

        internal static void ApplyDetonationFromHost(BoardPlayer victim, int nodeId, int appliedDmg, byte outcomeFlags, short patsyGid)
        {
            if (victim == null) return;
            Vector3 minePos = victim.transform.position;
            for (int i = Mines.Count - 1; i >= 0; i--)
            {
                var m = Mines[i];
                if (m != null && m.node != null && m.node.NodeID == nodeId)
                {
                    minePos = m.worldPos;
                    if (m.visualObj != null) UnityEngine.Object.Destroy(m.visualObj);
                    Mines.RemoveAt(i);
                    break;
                }
            }
            string vName = victim.GamePlayer != null ? victim.GamePlayer.Name : "倒霉蛋";
            NativeAssetVault.SpawnExplosion(victim.MidPoint, 1.25f, 1.0f);
            BoardCameraDirector.Shake(0.9f);
            NativeAssetVault.ShowBanner("轰隆! " + vName + " 踩中了棋盘隐形地雷!", LargeTextType.PlayerKilled, 2.1f);

            bool clampedMidWalk = (outcomeFlags & MineOutcomeFlags.CLAMPED_MIDWALK) != 0;
            bool blockedPresent = (outcomeFlags & MineOutcomeFlags.BLOCKED_PRESENT) != 0;
            bool blockedGhost = (outcomeFlags & MineOutcomeFlags.BLOCKED_GHOST) != 0;
            bool brokeCactus = (outcomeFlags & MineOutcomeFlags.BROKE_CACTUS) != 0;
            bool consumedScapegoat = (outcomeFlags & MineOutcomeFlags.CONSUMED_SCAPEGOAT) != 0;

            if (blockedPresent)
            {
                NativeAssetVault.PopWorldText(victim, "大礼盒护盾免受地雷!", WorldTextType.SwiftShootersGood, 1.8f);
                return;
            }
            if (blockedGhost)
            {
                victim.PlayTeleportFX(true);
                ChaosVisuals.PlayPitchedClip(victim.blinkClip, victim.MidPoint, 1.6f, 0.85f);
                NativeAssetVault.PopWorldText(victim, "幽灵闪避!", WorldTextType.SwiftShootersMiss, 1.8f);
                return;
            }
            if (brokeCactus)
            {
                NativeAssetVault.TryConsumeCactusShield(victim, minePos, 24f);
                return;
            }
            if (consumedScapegoat)
            {
                TurnStatusManager.RemoveScapegoatFromHostSync(victim);
                NativeAssetVault.PopWorldText(victim, "替死偶挡灾! 0伤", WorldTextType.Heal, 1.9f);
                var patsy = patsyGid >= 0 ? TurnStatusManager.FindByGlobalId(patsyGid) : null;
                if (patsy != null)
                {
                    NativeAssetVault.SpawnImpact(patsy.MidPoint, 0.95f);
                    NativeAssetVault.PopWorldText(patsy, "替死鬼挨打 -" + appliedDmg + "HP!", WorldTextType.Damage, 2.0f);
                }
                return;
            }

            NativeAssetVault.PopWorldText(
                victim,
                clampedMidWalk
                    ? (appliedDmg > 0 ? ("踩雷重创! -" + appliedDmg + "HP(剩1HP)") : "踩雷惊险保命!(剩1HP)")
                    : ("踩雷炸飞! -" + appliedDmg + "HP"),
                WorldTextType.SwiftShootersBomb,
                2.1f
            );
            ChaosVisuals.SafeRagdoll(victim, minePos + Vector3.down, 24f, 1.7f);
        }
    }

    // ============================ v5.0 木马伪装假道具管理器 ============================
    internal class TrojanEntry
    {
        public int slotIndex;
        public short ownerGlobalId;
        public string ownerName;
        public int damage;
        public int keyDrop;
    }

    internal static class TrojanItemManager
    {
        private static readonly Dictionary<short, List<TrojanEntry>> Traps = new Dictionary<short, List<TrojanEntry>>();

        internal static void ClearAll()
        {
            Traps.Clear();
        }

        internal static List<TrojanSaveRecord> ExportTraps()
        {
            var res = new List<TrojanSaveRecord>();
            foreach (var kv in Traps)
            {
                if (kv.Value == null) continue;
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    var t = kv.Value[i];
                    if (t == null) continue;
                    res.Add(new TrojanSaveRecord
                    {
                        victimGlobalId = kv.Key,
                        slotIndex = t.slotIndex,
                        ownerGlobalId = t.ownerGlobalId,
                        ownerName = t.ownerName ?? "黑手",
                        damage = t.damage,
                        keyDrop = t.keyDrop
                    });
                }
            }
            return res;
        }

        internal static void RestoreFromSave(List<TrojanSaveRecord> traps)
        {
            ClearAll();
            if (traps == null) return;
            for (int i = 0; i < traps.Count; i++)
            {
                var r = traps[i];
                if (r == null || r.slotIndex < 0) continue;
                List<TrojanEntry> list;
                if (!Traps.TryGetValue(r.victimGlobalId, out list))
                {
                    list = new List<TrojanEntry>();
                    Traps[r.victimGlobalId] = list;
                }
                list.Add(new TrojanEntry
                {
                    slotIndex = r.slotIndex,
                    ownerGlobalId = r.ownerGlobalId,
                    ownerName = string.IsNullOrEmpty(r.ownerName) ? "黑手" : r.ownerName,
                    damage = Mathf.Max(1, r.damage),
                    keyDrop = Mathf.Max(0, r.keyDrop),
                });
            }
        }

        private static short BagKeyOf(BoardPlayer p)
        {
            if (p == null) return -1;
            // P1-05: 2v2 团队模式下全队共享同一个背包，按同队最小 GlobalID 归并木马键，防止队友白嫖假货及洗包错位
            if (GameManager.PlayingTeamMode && p.GamePlayer != null && p.GamePlayer.GameTeam != null)
            {
                var board = GameManager.Board;
                if (board != null && board.BoardPlayers != null)
                {
                    short minKey = TurnStatusManager.KeyOf(p);
                    var team = p.GamePlayer.GameTeam;
                    for (int i = 0; i < board.BoardPlayers.Count; i++)
                    {
                        var m = board.BoardPlayers[i];
                        if (m != null && m.GamePlayer != null && m.GamePlayer.GameTeam == team)
                        {
                            short mk = TurnStatusManager.KeyOf(m);
                            if (mk < minKey) minKey = mk;
                        }
                    }
                    return minKey;
                }
            }
            return TurnStatusManager.KeyOf(p);
        }

        internal static void Plant(BoardPlayer victim, BoardPlayer owner, int slotIndex, int damage, int keyDrop)
        {
            if (victim == null || slotIndex < 0) return;
            short vid = BagKeyOf(victim);
            List<TrojanEntry> list;
            if (!Traps.TryGetValue(vid, out list))
            {
                list = new List<TrojanEntry>();
                Traps[vid] = list;
            }
            list.Add(new TrojanEntry
            {
                slotIndex = slotIndex,
                ownerGlobalId = TurnStatusManager.KeyOf(owner),
                ownerName = owner != null && owner.GamePlayer != null ? owner.GamePlayer.Name : "黑手",
                damage = Mathf.Max(1, damage),
                keyDrop = Mathf.Max(0, keyDrop),
            });
        }

        internal static void TransferSlot(BoardPlayer from, BoardPlayer to, int slotIndex)
        {
            if (from == null || to == null || slotIndex < 0) return;
            short fid = BagKeyOf(from);
            List<TrojanEntry> list;
            if (!Traps.TryGetValue(fid, out list) || list.Count == 0) return;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].slotIndex == slotIndex)
                {
                    var moved = list[i];
                    list.RemoveAt(i);
                    short tid = BagKeyOf(to);
                    List<TrojanEntry> dest;
                    if (!Traps.TryGetValue(tid, out dest)) { dest = new List<TrojanEntry>(); Traps[tid] = dest; }
                    dest.Add(moved);
                    return;
                }
            }
        }

        internal static void RotateWithBags(List<BoardPlayer> orderedPlayers)
        {
            if (orderedPlayers == null || orderedPlayers.Count < 2) return;
            var snapshots = new List<List<TrojanEntry>>();
            for (int i = 0; i < orderedPlayers.Count; i++)
            {
                short gid = BagKeyOf(orderedPlayers[i]);
                List<TrojanEntry> list;
                snapshots.Add(Traps.TryGetValue(gid, out list) ? new List<TrojanEntry>(list) : new List<TrojanEntry>());
            }
            for (int i = 0; i < orderedPlayers.Count; i++)
            {
                short gid = BagKeyOf(orderedPlayers[i]);
                Traps[gid] = snapshots[(i + 1) % orderedPlayers.Count];
            }
        }

        internal static void PruneEmptySlots(BoardPlayer p)
        {
            if (p == null || p.inventory == null) return;
            short vid = BagKeyOf(p);
            List<TrojanEntry> list;
            if (!Traps.TryGetValue(vid, out list) || list.Count == 0) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                int slot = list[i].slotIndex;
                if (slot < 0 || slot >= p.inventory.Length || p.inventory[slot] == 0)
                    list.RemoveAt(i);
            }
        }

        internal static bool PeekTrap(BoardPlayer victim, int slotIndex, out TrojanEntry found)
        {
            found = null;
            if (victim == null) return false;
            PruneEmptySlots(victim);
            short vid = BagKeyOf(victim);
            List<TrojanEntry> list;
            if (!Traps.TryGetValue(vid, out list) || list.Count == 0) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].slotIndex == slotIndex)
                {
                    found = list[i];
                    return true;
                }
            }
            return false;
        }

        internal static bool TryTrigger(BoardPlayer victim, int slotIndex, out TrojanEntry triggered)
        {
            triggered = null;
            if (victim == null) return false;
            PruneEmptySlots(victim);
            short vid = BagKeyOf(victim);
            List<TrojanEntry> list;
            if (!Traps.TryGetValue(vid, out list) || list.Count == 0) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].slotIndex == slotIndex)
                {
                    triggered = list[i];
                    list.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        internal static void Detonate(BoardPlayer cur, int itemIndex, TrojanEntry trojan, bool consumeInventory, bool restoreTurnControl)
        {
            if (cur == null || trojan == null) return;
            ForgeAimSession.HideInventoryUIOnly();
            try
            {
                if (consumeInventory && cur.inventory != null && itemIndex >= 0 && itemIndex < cur.inventory.Length && cur.inventory[itemIndex] > 0)
                    cur.EditInventory(itemIndex, (byte)(cur.inventory[itemIndex] - 1), true);
                ItemForgePlugin.SetHasUsedItem(cur, true);
                var planter = TurnStatusManager.FindByGlobalId(trojan.ownerGlobalId);
                string vName = cur.GamePlayer != null ? cur.GamePlayer.Name : "倒霉蛋";
                NativeAssetVault.SpawnExplosion(cur.MidPoint, 1.3f, 1.0f);
                BoardCameraDirector.Shake(0.95f);
                NativeAssetVault.ShowBanner("中计了! " + vName + " 点开了 " + trojan.ownerName + " 塞的木马假货!", LargeTextType.PlayerKilled, 2.3f);
                // 走统一 7 层防御管线（原生礼盒 PresentScript > 幽灵 Ghost > 仙人掌 Cactus），不提前启动会和 ActionKillPlayer 抢镜头的 FocusTarget
                var defDec = EffectDefenseHelper.ApplyDefense(EffectCategory.DamageWithRagdoll, planter, cur, cur.transform.position + Vector3.up, 26f, false);
                if (defDec.Outcome == DefenseOutcome.Proceed)
                {
                    NativeAssetVault.PopWorldText(cur, "木马假道具爆炸! -" + trojan.damage + "HP", WorldTextType.SwiftShootersBomb, 2.2f);
                    if (defDec.AllowRagdoll)
                        ChaosVisuals.SafeRagdoll(cur, cur.transform.position + Vector3.up, 26f, 1.8f);
                    TurnStatusManager.LastDamageConsumedScapegoat = false;
                    TurnStatusManager.LastDamageScapegoatPatsyGid = -1;
                    ForgeItem.HurtRaw(planter, cur, trojan.damage, "ItemForge_Trojan", false);
                    if (!TurnStatusManager.LastDamageConsumedScapegoat && trojan.keyDrop > 0 && cur.Gold > 0 && cur.LocalHealth > 0 && cur.PlayerState != BoardPlayerState.Dead && cur.PlayerState != BoardPlayerState.Dying)
                    {
                        int drop = Mathf.Min(trojan.keyDrop, cur.Gold);
                        cur.RemoveGold(drop, true, true);
                    }
                }
            }
            catch (Exception ex)
            {
                ForgeDiagnostics.RecordException("TrojanItemManager.Detonate", ex);
                ItemForgePlugin.Log.LogWarning("[ItemForge] Trojan Detonate 异常: " + ex);
            }

            bool curDead = cur.LocalHealth <= 0 || cur.PlayerState == BoardPlayerState.Dead || cur.PlayerState == BoardPlayerState.Dying;
            var board = GameManager.Board;
            if (curDead)
            {
                BoardCameraDirector.Reset();
                BoardNavigationHelper.SetCastingLock(cur, false);
                ForgeAimSession.CancelClientCastFallback();
                if (ZP.Net.NetSystem.IsServer && board != null && board.CurPlayer == cur)
                    ItemForgePlugin.RunFX(ForgeAimSession.CoRecoverDeadTurnOwner(cur, BoardNavigationHelper.TurnActionEpoch));
            }
            else
            {
                BoardCameraDirector.FocusTarget(cur, cur.transform, 1.4f, 1.05f, 45f, 0.55f);
                if (restoreTurnControl)
                {
                    bool boardActionBusy = board != null && (board.CurActionType != BoardActionType.NoAction || board.QueuedActionsCount > 0);
                    if (boardActionBusy || BoardNavigationHelper.IsBusy(cur))
                        ForgeAimSession.ScheduleRestoreTurnInput(cur, 0.35f);
                    else
                        ForgeAimSession.RestoreTurnControlFull(cur);
                }
            }
        }
    }

    // ============================ v5.0 遥控精准骰选数面板 ============================
    internal static class ExactDiceSession
    {
        internal static bool Active;
        internal static BoardPlayer Owner;
        internal static int MaxSteps = 10;
        internal static int SelectedStep = 6;
        private static Rect _panelRect;
        private static int _syncAckGen;
        private static short _awaitingAckGid = -1;
        private static BoardPlayer _awaitingAckOwner;

        private static bool IsLocalInteractiveOwner(BoardPlayer owner)
        {
            if (owner == null) return false;
            if (ItemForgePlugin.Instance != null && ItemForgePlugin.Instance.IsSandboxActive()) return true;
            return owner.GamePlayer != null && owner.GamePlayer.IsLocalPlayer && !owner.GamePlayer.IsAI;
        }

        internal static void Begin(BoardPlayer owner, int maxSteps)
        {
            if (owner == null) return;
            int clampedMax = Mathf.Clamp(maxSteps > 0 ? maxSteps : 10, 2, 12);
            int defaultStep = Mathf.Min(6, clampedMax);
            // 全端统一写入预设中间值保底，确保客机未选数直接拍骰时房主与全员步数一致
            TurnStatusManager.ApplyStatus(owner, owner, "exact_dice", 1, defaultStep);

            // 仅本机实际操作者弹出选数面板，严禁旁观者/其他客户端弹框误改本机步数造成联机岔路死锁
            if (!IsLocalInteractiveOwner(owner))
            {
                if (Active && Owner == owner) Close();
                return;
            }

            Owner = owner;
            MaxSteps = clampedMax;
            SelectedStep = defaultStep;
            Active = true;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }

        internal static void CancelPendingAck()
        {
            _syncAckGen++;
            if (_awaitingAckOwner != null)
            {
                BoardNavigationHelper.SetCastingLock(_awaitingAckOwner, false);
                _awaitingAckOwner = null;
            }
            _awaitingAckGid = -1;
        }

        internal static void Close()
        {
            Active = false;
            Owner = null;
            _panelRect = Rect.zero;
        }

        internal static void OnHostSyncAck(BoardPlayer caster, int syncedStep)
        {
            if (caster == null) return;
            short gid = TurnStatusManager.KeyOf(caster);
            if (_awaitingAckGid != gid || _awaitingAckOwner == null) return;
            var owner = _awaitingAckOwner;
            _syncAckGen++;
            _awaitingAckGid = -1;
            _awaitingAckOwner = null;
            BoardNavigationHelper.SetCastingLock(owner, false);
            var board = GameManager.Board;
            if (board != null && board.CurPlayer == owner &&
                owner.LocalHealth > 0 && owner.PlayerState != BoardPlayerState.Dead && owner.PlayerState != BoardPlayerState.Dying &&
                owner.PlayerState == BoardPlayerState.Idle &&
                !ForgeAimSession.Active)
            {
                bool boardActionBusy = board.CurActionType != BoardActionType.NoAction || board.QueuedActionsCount > 0;
                if (BoardNavigationHelper.IsBusy(owner) || boardActionBusy)
                    ForgeAimSession.ScheduleRestoreTurnInput(owner, 0.2f);
                else
                    ForgeAimSession.RestoreTurnStateOnly(owner);
            }
        }

        private static IEnumerator CoReleaseAckTimeout(BoardPlayer owner, int expectedGen, int expectedEpoch)
        {
            yield return new WaitForSecondsRealtime(1.8f);
            if (expectedGen != _syncAckGen) yield break;
            _awaitingAckGid = -1;
            _awaitingAckOwner = null;
            if (owner != null)
            {
                BoardNavigationHelper.SetCastingLock(owner, false);
                var board = GameManager.Board;
                if (expectedEpoch == BoardNavigationHelper.TurnActionEpoch &&
                    board != null && board.CurPlayer == owner &&
                    owner.LocalHealth > 0 && owner.PlayerState != BoardPlayerState.Dead && owner.PlayerState != BoardPlayerState.Dying &&
                    owner.PlayerState == BoardPlayerState.Idle &&
                    !ForgeAimSession.Active)
                {
                    ForgeDiagnostics.Record("ExactDice", "guest sync ack timeout fallback, restoring turn input");
                    bool boardActionBusy = board.CurActionType != BoardActionType.NoAction || board.QueuedActionsCount > 0;
                    if (BoardNavigationHelper.IsBusy(owner) || boardActionBusy)
                        ForgeAimSession.ScheduleRestoreTurnInput(owner, 0.2f);
                    else
                        ForgeAimSession.RestoreTurnStateOnly(owner);
                }
            }
        }

        internal static bool IsVisibleNow()
        {
            if (!Active || Owner == null) return false;
            if (!IsLocalInteractiveOwner(Owner)) return false;
            var board = GameManager.Board;
            if (board == null || board.CurPlayer != Owner) return false;
            if (Owner.PlayerState != BoardPlayerState.GetTurnInput) return false;
            if (ForgeAimSession.Active || BoardNavigationHelper.IsForgeInteractionActive || BoardNavigationHelper.IsBusy(Owner)) return false;
            return true;
        }

        internal static bool ContainsGuiPoint(Vector2 guiPos)
        {
            return IsVisibleNow() && _panelRect.width > 0f && _panelRect.Contains(guiPos);
        }

        internal static void Select(int step)
        {
            if (!Active || Owner == null || !IsLocalInteractiveOwner(Owner)) { Close(); return; }
            var owner = Owner;
            int clamped = Mathf.Clamp(step, 1, MaxSteps);
            TurnStatusManager.ApplyStatus(owner, owner, "exact_dice", 1, clamped);
            ForgeDiagnostics.Record("ExactDice", "local selected steps=" + clamped + " owner=" + (owner.GamePlayer != null ? owner.GamePlayer.Name : "player"));

            // 联机客机选数后短锁掷骰直到房主回播 MSG_EXACT_DICE_SYNC（约 1 RTT，1.8s 超时必释放），杜绝选数与拍骰竞态导致步数不一致
            if (!ZP.Net.NetSystem.IsServer && ZP.Net.NetSystem.IsConnected)
            {
                int gen = ++_syncAckGen;
                _awaitingAckGid = TurnStatusManager.KeyOf(owner);
                _awaitingAckOwner = owner;
                BoardNavigationHelper.SetCastingLock(owner, true);
                if (owner.PlayerState == BoardPlayerState.GetTurnInput)
                    owner.SetState(BoardPlayerState.Idle, false);
                ItemForgePlugin.RunFX(CoReleaseAckTimeout(owner, gen, BoardNavigationHelper.TurnActionEpoch));
            }

            ForgeNetSync.SyncExactDiceChoice(owner, clamped);
            ChaosVisuals.PlayPitchedClip(owner.blinkClip, owner.MidPoint, 1.45f, 0.8f);
            NativeAssetVault.PopWorldText(owner, "遥控锁定: 精确 " + clamped + " 步!", WorldTextType.GiveGold, 2.0f);
            Close();
        }

        internal static void Tick()
        {
            if (!Active) return;
            var board = GameManager.Board;
            if (Owner == null || !IsLocalInteractiveOwner(Owner) || board == null || board.CurPlayer != Owner || Owner.ForceTurnEnd ||
                Owner.PlayerState == BoardPlayerState.Moving ||
                Owner.PlayerState == BoardPlayerState.Dead ||
                Owner.PlayerState == BoardPlayerState.Dying)
            {
                Close();
                return;
            }
            if (!IsVisibleNow()) return;
            var rp = Owner.GamePlayer != null && !Owner.GamePlayer.IsAI ? Owner.GamePlayer.RewiredPlayer : null;
            bool close = Input.GetKeyDown(KeyCode.Escape) || (rp != null && (rp.GetButtonDown(InputActions.CancelBoardItem) || rp.GetButtonDown(InputActions.UICancel)));
            if (close) { Close(); return; }

            // S04: 手柄/方向键选择步数 + 确认键锁定
            bool prev = Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A);
            bool next = Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D);
            if (rp != null)
            {
                if (rp.GetButtonDown(InputActions.UITabLeft) || rp.GetButtonDown(InputActions.UIPrevious)) prev = true;
                if (rp.GetButtonDown(InputActions.UITabRight) || rp.GetButtonDown(InputActions.UINext)) next = true;
                float hNow = rp.GetAxis(InputActions.Horizontal);
                float hPrev = rp.GetAxisPrev(InputActions.Horizontal);
                if (hNow < -0.55f && hPrev >= -0.55f) prev = true;
                else if (hNow > 0.55f && hPrev <= 0.55f) next = true;
            }
            if (prev) { SelectedStep = SelectedStep <= 1 ? MaxSteps : SelectedStep - 1; return; }
            if (next) { SelectedStep = SelectedStep >= MaxSteps ? 1 : SelectedStep + 1; return; }
            bool confirmStep = Input.GetKeyDown(KeyCode.Return) || (rp != null && (rp.GetButtonDown(InputActions.UseBoardItem) || rp.GetButtonDown(InputActions.UIConfirm) || rp.GetButtonDown(InputActions.UISubmit)));
            if (confirmStep) { Select(SelectedStep); return; }

            for (int n = 1; n <= 9 && n <= MaxSteps; n++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha0 + n) || Input.GetKeyDown(KeyCode.Keypad0 + n))
                {
                    Select(n);
                    return;
                }
            }
            if (MaxSteps >= 10 && (Input.GetKeyDown(KeyCode.Alpha0) || Input.GetKeyDown(KeyCode.Keypad0)))
            {
                Select(10);
            }
        }

        internal static void DrawHUD()
        {
            if (!IsVisibleNow()) { _panelRect = Rect.zero; return; }
            float btnW = 46f;
            float w = Mathf.Max(500f, MaxSteps * (btnW + 6f) + 40f);
            float h = 92f;
            float x = (Screen.width - w) * 0.5f;
            float y = Screen.height - h - 108f;
            _panelRect = new Rect(x, y, w, h);
            int revDrop;
            string modHint = TurnStatusManager.HasReverseMove(Owner, out revDrop) ? " [含倒车魔咒:将倒退]" : "";
            GUI.Box(_panelRect, "【老千遥控精准骰】点击/数字键/手柄选步数并确认（Esc/取消关闭）" + modHint);
            float startX = x + (w - (MaxSteps * (btnW + 6f) - 6f)) * 0.5f;
            for (int n = 1; n <= MaxSteps; n++)
            {
                string label = n == SelectedStep ? ("[" + n + "]") : n.ToString();
                if (GUI.Button(new Rect(startX + (n - 1) * (btnW + 6f), y + 34f, btnW, 40f), label))
                {
                    Select(n);
                    break;
                }
            }
        }
    }

    // ============================ v5.0 小游戏生死赌约管理器 (X01: 切回棋盘再结算) ============================
    internal static class MinigameWagerManager
    {
        private static readonly System.Reflection.FieldInfo F_MinigameResults = AccessTools.Field(typeof(GameManager), "minigame_results");
        internal static int WinnerBonus;
        internal static int LoserPenalty;
        internal static int Stacks;
        private static List<KeyValuePair<short, byte>> PendingPlacements;

        internal static bool HasActiveWager { get { return Stacks > 0 && (WinnerBonus > 0 || LoserPenalty > 0); } }

        internal static void ClearAll()
        {
            WinnerBonus = 0;
            LoserPenalty = 0;
            Stacks = 0;
            PendingPlacements = null;
        }

        internal static void RestoreFromSave(int bonus, int penalty, int stacks)
        {
            WinnerBonus = Mathf.Clamp(bonus, 0, 180);
            LoserPenalty = Mathf.Clamp(penalty, 0, 180);
            Stacks = Mathf.Clamp(stacks, 0, 3);
            PendingPlacements = null;
        }

        internal static void AddWager(int bonus, int penalty)
        {
            if (Stacks >= 3) return;
            WinnerBonus += Mathf.Clamp(bonus > 0 ? bonus : 12, 1, 60);
            LoserPenalty += Mathf.Clamp(penalty >= 0 ? penalty : 8, 0, 60);
            Stacks++;
        }

        internal static string StatusSummary()
        {
            if (!HasActiveWager) return null;
            return "小游戏生死赌约(×" + Stacks + "): 冠军+" + WinnerBonus + "钥匙 / 末位-" + LoserPenalty;
        }

        /// <summary>X01: 在 ShowMinigameResults 时仅快照排名，等 EnableBoard 棋盘真正激活后再演出结算</summary>
        internal static void CaptureResultsAtShowScreen()
        {
            if (!HasActiveWager) return;
            try
            {
                var results = F_MinigameResults != null ? F_MinigameResults.GetValue(null) as MinigameResults : null;
                if (results == null) return;
                var snap = new List<KeyValuePair<short, byte>>();
                if (GameManager.PlayingTeamMode && results.teams != null && results.teamPlacements != null && results.teams.Count >= 2)
                {
                    int tCount = Mathf.Min(results.teams.Count, results.teamPlacements.Length);
                    for (int i = 0; i < tCount; i++)
                    {
                        var team = results.teams[i];
                        var members = team != null ? team.GetTeamMembers() : null;
                        if (members == null) continue;
                        byte tPlace = results.teamPlacements[i];
                        for (int m = 0; m < members.Count; m++)
                            if (members[m] != null)
                                snap.Add(new KeyValuePair<short, byte>(members[m].GlobalID, tPlace));
                    }
                }
                else if (results.players != null && results.placements != null)
                {
                    int count = Mathf.Min(results.players.Count, results.placements.Length);
                    for (int i = 0; i < count; i++)
                    {
                        if (results.players[i] != null)
                            snap.Add(new KeyValuePair<short, byte>(results.players[i].GlobalID, results.placements[i]));
                    }
                }
                if (snap.Count >= 2) PendingPlacements = snap;
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] MinigameWager capture: " + e.Message);
            }
        }

        internal static void OnBoardEnabled()
        {
            if (!HasActiveWager || PendingPlacements == null || PendingPlacements.Count < 2) return;
            int bonus = WinnerBonus;
            int penalty = LoserPenalty;
            var snap = PendingPlacements;
            ClearAll();
            ItemForgePlugin.RunFX(CoSettleOnBoardReady(snap, bonus, penalty));
        }

        private static IEnumerator CoSettleOnBoardReady(List<KeyValuePair<short, byte>> snap, int bonus, int penalty)
        {
            yield return new WaitForSecondsRealtime(1.1f);
            try
            {
                var board = GameManager.Board;
                if (board == null || board.BoardPlayers == null) yield break;

                byte minPlace = 255;
                byte maxPlace = 0;
                for (int i = 0; i < snap.Count; i++)
                {
                    if (snap[i].Value < minPlace) minPlace = snap[i].Value;
                    if (snap[i].Value > maxPlace) maxPlace = snap[i].Value;
                }
                if (minPlace == maxPlace) yield break; // 全员平局不误扣

                var winners = new List<BoardPlayer>();
                var losers = new List<BoardPlayer>();
                for (int i = 0; i < snap.Count; i++)
                {
                    short gid = snap[i].Key;
                    var bp = board.BoardPlayers.FirstOrDefault(p => p != null && p.GamePlayer != null && p.GamePlayer.GlobalID == gid);
                    if (bp == null) continue;
                    if (snap[i].Value == minPlace) winners.Add(bp);
                    else if (snap[i].Value == maxPlace) losers.Add(bp);
                }

                if (winners.Count == 0) yield break;

                // P0-10: 2v2 团队模式下共享钥匙池，按 GameTeam 去重结算防止双倍发奖/双倍扣罚
                var awardTargets = ForgeItem.DedupeByTeamIfTeamMode(winners);
                var penaltyTargets = ForgeItem.DedupeByTeamIfTeamMode(losers);

                var winnerNames = new List<string>();
                foreach (var w in winners)
                {
                    ChaosVisuals.PlayPitchedClip(w.sfxCurrencyGain, w.MidPoint, 1.25f, 1.0f);
                    NativeAssetVault.PopWorldText(w, "赌约大胜 +" + bonus + " 钥匙!", WorldTextType.GiveGold, 2.5f);
                    winnerNames.Add(w.GamePlayer != null ? w.GamePlayer.Name : "冠军");
                }
                if (bonus > 0)
                {
                    foreach (var aw in awardTargets) aw.GiveGold(bonus, true);
                }
                if (penalty > 0)
                {
                    foreach (var pl in penaltyTargets)
                    {
                        int lost = Mathf.Min(penalty, Mathf.Max(0, pl.Gold));
                        if (lost > 0)
                        {
                            pl.RemoveGold(lost, true, false);
                            NativeAssetVault.SpawnFlyingKeys(pl.MidPoint, winners[0].MidPoint, Mathf.Min(8, lost));
                        }
                        NativeAssetVault.PopWorldText(pl, lost > 0 ? ("赌约垫底 -" + lost + " 钥匙!") : "赌约垫底(囊中羞涩)", WorldTextType.Damage, 2.4f);
                    }
                }
                NativeAssetVault.ShowBanner("小游戏生死赌约结算! " + string.Join("/", winnerNames.ToArray()) + " 独揽 +" + bonus + " 钥匙!", LargeTextType.Neutral, 2.8f);
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] MinigameWager settle: " + e.Message);
            }
        }
    }

    // ============================ 回合制状态引擎 ============================
    internal class ActiveStatus
    {
        public string type;
        public int remainingTurns;
        public int power;
        public short sourceGlobalId;
        public float animPhase;
        public GameObject visualObj;
        public Vector3 savedScale;
        public bool hasSavedScale;
        public List<Renderer> hiddenRenderers;
        public int skipEndTurnEpoch = -1;
    }

    internal static class TurnStatusManager
    {
        private static readonly Dictionary<short, List<ActiveStatus>> Map = new Dictionary<short, List<ActiveStatus>>();
        private static readonly Dictionary<short, Vector3> BaseScaleByPlayer = new Dictionary<short, Vector3>();
        private static readonly HashSet<short> ExtraTurnUsedThisRound = new HashSet<short>();
        private static readonly HashSet<short> ModDisabledItemsPlayers = new HashSet<short>();
        private static int _lastKnownTurnNum = -1;
        private static int _damageHookDepth = 0;
        internal static bool LastDamageConsumedScapegoat;
        internal static short LastDamageScapegoatPatsyGid = -1;

        internal static short KeyOf(BoardPlayer p)
        {
            if (p == null) return -1;
            if (p.GamePlayer != null) return p.GamePlayer.GlobalID;
            return (short)(1000 + p.ActorID);
        }

        private static Vector3 GetOrRecordBaseScale(BoardPlayer target)
        {
            if (target == null) return Vector3.one;
            short gid = KeyOf(target);
            Vector3 baseScale;
            if (!BaseScaleByPlayer.TryGetValue(gid, out baseScale))
            {
                baseScale = target.transform.localScale;
                if (baseScale.x < 0.05f || baseScale.y < 0.05f || baseScale.z < 0.05f) baseScale = Vector3.one;
                BaseScaleByPlayer[gid] = baseScale;
            }
            return baseScale;
        }

        internal static bool HasActiveStatus(BoardPlayer target, string type)
        {
            if (target == null || string.IsNullOrEmpty(type)) return false;
            var list = GetStatuses(target);
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].type == type && list[i].remainingTurns > 0) return true;
            return false;
        }

        /// <summary>P1-2: 精准解除对端 soul_link 互指，确保净化/死亡/自然到期/覆盖任意路径均不留单向半开锁链</summary>
        private static void UnlinkSoulLinkPartner(short selfGid, short partnerGid)
        {
            if (partnerGid < 0 || partnerGid == selfGid) return;
            var partner = FindByGlobalId(partnerGid);
            List<ActiveStatus> plist;
            if (!Map.TryGetValue(partnerGid, out plist) || plist == null) return;
            for (int j = plist.Count - 1; j >= 0; j--)
            {
                if (plist[j] != null && StatusCatalog.IsSymmetricPair(plist[j].type) && plist[j].sourceGlobalId == selfGid)
                {
                    CleanupVisual(partner, plist[j]);
                    plist.RemoveAt(j);
                }
            }
        }

        /// <summary>P1-08: 解绑既有灵魂锁链双方互指，防止 3 人链覆盖导致单向半开</summary>
        internal static void UnlinkSoulLink(BoardPlayer target)
        {
            if (target == null) return;
            short gid = KeyOf(target);
            var list = GetStatuses(target);
            if (list != null)
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (list[i] != null && StatusCatalog.IsSymmetricPair(list[i].type))
                    {
                        short oldPartnerId = list[i].sourceGlobalId;
                        CleanupVisual(target, list[i]);
                        list.RemoveAt(i);
                        UnlinkSoulLinkPartner(gid, oldPartnerId);
                    }
                }
            }
        }

        internal static bool RemoveScapegoatFromHostSync(BoardPlayer target)
        {
            if (target == null) return false;
            var list = GetStatuses(target);
            if (list == null) return false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].type == "scapegoat" && list[i].remainingTurns > 0)
                {
                    CleanupVisual(target, list[i]);
                    list.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        /// <summary>X13 + P0-04 + P1-04: 按当前剩余状态统一重算缩放、禁魔与隐身，杜绝多状态叠加互相踩踏</summary>
        internal static void RecomputePlayerState(BoardPlayer target)
        {
            if (target == null) return;
            short gid = KeyOf(target);
            var list = GetStatuses(target);
            bool hasChicken = false;
            bool hasShrink = false;
            bool hasPancake = false;
            bool hasGiant = false;
            bool hasGhost = false;
            bool hasMuted = false;
            ActiveStatus chickenStatus = null;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var s = list[i];
                    if (s == null || s.remainingTurns <= 0) continue;
                    if (s.type == "chicken") { hasChicken = true; chickenStatus = s; }
                    else if (s.type == "shrink") hasShrink = true;
                    else if (s.type == "pancake") hasPancake = true;
                    else if (s.type == "delay_giant") hasGiant = true;
                    else if (s.type == "ghost") hasGhost = true;
                    else if (s.type == "muted") hasMuted = true;
                }
            }

            Vector3 baseScale;
            if (BaseScaleByPlayer.TryGetValue(gid, out baseScale))
            {
                if (hasPancake) target.transform.localScale = new Vector3(baseScale.x * 1.85f, baseScale.y * 0.16f, baseScale.z * 1.85f);
                else if (hasShrink) target.transform.localScale = baseScale * 0.32f;
                else if (hasGiant) target.transform.localScale = baseScale * 1.45f;
                else target.transform.localScale = baseScale;
            }
            bool modWantsDisableItems = hasChicken || hasShrink || hasMuted;
            if (modWantsDisableItems)
            {
                target.ItemsDisabled = true;
                ModDisabledItemsPlayers.Add(gid);
            }
            else if (ModDisabledItemsPlayers.Remove(gid))
            {
                target.ItemsDisabled = false;
            }
            // 原生仙人掌/礼盒靠 Visible=false 隐藏角色本体，避免状态变化时把本体重新显示出来造成穿模
            target.Visible = !hasGhost && target.CactusScript == null && target.PresentScript == null;
            // P1-04: BoardPlayer.set_Visible(true) 会重新开启全部子网格渲染器，变鸡期间必须重新隐藏人形原模型
            if (hasChicken && !hasGhost && chickenStatus != null && chickenStatus.hiddenRenderers != null)
            {
                for (int i = 0; i < chickenStatus.hiddenRenderers.Count; i++)
                    if (chickenStatus.hiddenRenderers[i] != null) chickenStatus.hiddenRenderers[i].enabled = false;
            }
        }

        internal static void RehideChickenRenderers(BoardPlayer target)
        {
            if (target == null) return;
            var list = GetStatuses(target);
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i];
                if (s != null && s.type == "chicken" && s.remainingTurns > 0 && s.hiddenRenderers != null)
                {
                    for (int j = 0; j < s.hiddenRenderers.Count; j++)
                        if (s.hiddenRenderers[j] != null) s.hiddenRenderers[j].enabled = false;
                }
            }
        }

        /// <summary>
        /// 颁奖典礼(DisableBoard(enablePlayers=true))期间玩家对象保持激活，统一暂隐挂在玩家身上的自定义 3D 状态挂件、
        /// 临时恢复人形可见性与基础体型，避免变鸡/隐身/巨人/铁球/灵魂锁链穿帮到颁奖台。
        /// </summary>
        internal static void SuspendPlayerStatusVisuals(GameBoardController board)
        {
            if (board == null || board.BoardPlayers == null) return;
            for (int pi = 0; pi < board.BoardPlayers.Count; pi++)
            {
                var p = board.BoardPlayers[pi];
                if (p == null) continue;
                short gid = KeyOf(p);
                Vector3 baseScale;
                if (BaseScaleByPlayer.TryGetValue(gid, out baseScale))
                    p.transform.localScale = baseScale;
                var list = GetStatuses(p);
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var st = list[i];
                        if (st == null) continue;
                        if (st.visualObj != null) st.visualObj.SetActive(false);
                        if (st.hiddenRenderers != null)
                        {
                            for (int j = 0; j < st.hiddenRenderers.Count; j++)
                                if (st.hiddenRenderers[j] != null) st.hiddenRenderers[j].enabled = true;
                        }
                    }
                }
                if (p.CactusScript == null && p.PresentScript == null)
                    p.Visible = true;
            }
        }

        internal static void ResumePlayerStatusVisuals(GameBoardController board)
        {
            if (board == null || board.BoardPlayers == null) return;
            for (int pi = 0; pi < board.BoardPlayers.Count; pi++)
            {
                var p = board.BoardPlayers[pi];
                if (p == null) continue;
                var list = GetStatuses(p);
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var st = list[i];
                        if (st != null && st.remainingTurns > 0 && st.visualObj != null)
                            st.visualObj.SetActive(true);
                    }
                }
            }
        }

        internal static bool TryConsumeExactDiceForTwitch(BoardPlayer player, out int lockedSteps)
        {
            lockedSteps = 0;
            if (player == null) return false;
            var list = GetStatuses(player);
            if (list == null) return false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].type == "exact_dice" && list[i].remainingTurns > 0)
                {
                    lockedSteps = Mathf.Clamp(list[i].power > 0 ? list[i].power : 6, 1, 12);
                    CleanupVisual(player, list[i]);
                    list.RemoveAt(i);
                    if (ExactDiceSession.Active && ExactDiceSession.Owner == player) ExactDiceSession.Close();
                    return true;
                }
            }
            return false;
        }

        /// <summary>S02 + P2-4: 整局结束或棋盘销毁时彻底清空跨局静态状态（含镜头协程、横幅队列与决策带）</summary>
        internal static void ResetEntireMatch()
        {
            foreach (var kv in Map)
                foreach (var st in kv.Value)
                    CleanupVisual(null, st);
            Map.Clear();
            BaseScaleByPlayer.Clear();
            ExtraTurnUsedThisRound.Clear();
            ModDisabledItemsPlayers.Clear();
            _lastKnownTurnNum = -1;
            BoardCameraDirector.ResetMatchDefaults();
            ChaosVisuals.ClearBoardWorldRoot();
            NativeAssetVault.ClearBannerQueue();
            ForgeDecisionTape.ResetAll();
            BoardMineManager.ClearAll();
            TrojanItemManager.ClearAll();
            MinigameWagerManager.ClearAll();
            ForgeAimSession.Cancel(false);
            ExactDiceSession.Close();
            ExactDiceSession.CancelPendingAck();
            BoardModesManager.ResetAll();
            BoardNavigationHelper.ResetAsyncState();
            ForgeNetSync.ResetMatchSync();
        }

        internal static List<StatusSaveRecord> ExportStatuses()
        {
            var res = new List<StatusSaveRecord>();
            foreach (var kv in Map)
            {
                if (kv.Value == null) continue;
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    var s = kv.Value[i];
                    if (s == null || s.remainingTurns <= 0 || string.IsNullOrEmpty(s.type)) continue;
                    res.Add(new StatusSaveRecord
                    {
                        playerGlobalId = kv.Key,
                        type = s.type,
                        remainingTurns = s.remainingTurns,
                        power = s.power,
                        sourceGlobalId = s.sourceGlobalId
                    });
                }
            }
            return res;
        }

        internal static void RestoreFromSave(GameBoardController board, List<StatusSaveRecord> statuses)
        {
            foreach (var kv in Map)
                foreach (var st in kv.Value)
                    CleanupVisual(FindByGlobalId(kv.Key), st);
            Map.Clear();
            ExtraTurnUsedThisRound.Clear();
            // P0-7: 读档/重连恢复前清理旧禁魔登记与旧基础缩放，防止历史缩放/禁魔态污染新档
            foreach (var mutedGid in ModDisabledItemsPlayers)
            {
                var mp = FindByGlobalId(mutedGid);
                if (mp != null) mp.ItemsDisabled = false;
            }
            ModDisabledItemsPlayers.Clear();
            BaseScaleByPlayer.Clear();
            BoardNavigationHelper.Coordinator.SkippedTurnEpoch = -1;
            if (board != null) _lastKnownTurnNum = board.CurTurnNum;

            if (statuses == null || board == null) return;
            var touched = new HashSet<BoardPlayer>();
            for (int i = 0; i < statuses.Count; i++)
            {
                var r = statuses[i];
                if (r == null || r.remainingTurns <= 0 || string.IsNullOrEmpty(r.type)) continue;
                var target = FindByGlobalId(r.playerGlobalId);
                if (target == null) continue;
                var source = FindByGlobalId(r.sourceGlobalId);
                ApplyStatus(target, source, r.type, r.remainingTurns, r.power);
                touched.Add(target);
            }
            foreach (var p in touched) RecomputePlayerState(p);
        }

        internal static void ClearAllIfNewGame()
        {
            var board = GameManager.Board;
            if (board == null) return;
            if (_lastKnownTurnNum != board.CurTurnNum)
            {
                ExtraTurnUsedThisRound.Clear();
                // X08: 跨大轮自动清理上轮未消耗的残留 extra_turn
                foreach (var kv in Map)
                {
                    var p = FindByGlobalId(kv.Key);
                    for (int i = kv.Value.Count - 1; i >= 0; i--)
                    {
                        if (kv.Value[i] != null && kv.Value[i].type == "extra_turn")
                        {
                            CleanupVisual(p, kv.Value[i]);
                            kv.Value.RemoveAt(i);
                        }
                    }
                }
            }
            if (_lastKnownTurnNum > 1 && board.CurTurnNum <= 1)
            {
                ResetEntireMatch();
            }
            _lastKnownTurnNum = board.CurTurnNum;
        }

        /// <summary>X14: 玩家真实死亡时清理变身/诅咒/延迟炸弹并还原缩放与渲染器</summary>
        internal static void OnPlayerDied(BoardPlayer target)
        {
            if (target == null) return;
            if (ExactDiceSession.Active && ExactDiceSession.Owner == target) ExactDiceSession.Close();
            ForceClearAll(target);
        }

        internal static bool TryConsumeSpellReflect(BoardPlayer target)
        {
            if (target == null) return false;
            var list = GetStatuses(target);
            if (list == null) return false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].type == "spell_reflect" && list[i].remainingTurns > 0)
                {
                    CleanupVisual(target, list[i]);
                    list.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        internal static bool IsCurrentTurnSkipped(int epoch)
        {
            return BoardNavigationHelper.Coordinator.IsCurrentTurnSkipped(epoch);
        }

        internal static void ApplyTurnSkip(BoardPlayer target, BoardPlayer source, int turns)
        {
            if (target == null) return;
            target.TurnSkip = 0; // 严禁写入原版缺陷字段 BoardPlayer.TurnSkip（会在 ActionStartTurn 漏调 EndTurn 导致永久死锁）
            int addTurns = Mathf.Clamp(turns > 0 ? turns : 1, 1, 3);
            var list = GetStatuses(target);
            var existing = list != null ? list.FirstOrDefault(s => s != null && s.type == "turn_skip" && s.remainingTurns > 0) : null;
            int totalTurns = Mathf.Clamp((existing != null ? existing.remainingTurns : 0) + addTurns, 1, 3);
            ApplyStatus(target, source, "turn_skip", totalTurns, 1);
            ForgeDiagnostics.Record("TurnSkip", "applied victim=" + (target.GamePlayer != null ? target.GamePlayer.Name : "player") + " turns=" + totalTurns);
        }

        internal static bool TryConsumeTurnSkip(BoardPlayer player)
        {
            if (player == null) return false;
            var list = GetStatuses(player);
            if (list == null) return false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var st = list[i];
                if (st != null && st.type == "turn_skip" && st.remainingTurns > 0)
                {
                    st.remainingTurns--;
                    if (st.remainingTurns <= 0)
                    {
                        CleanupVisual(player, st);
                        list.RemoveAt(i);
                    }
                    return true;
                }
            }
            return false;
        }

        internal static bool TryConsumeExtraTurn(BoardPlayer player)
        {
            if (player == null || player.LocalHealth <= 0 || player.PlayerState == BoardPlayerState.Dead ||
                player.TurnSkip > 0 || HasActiveStatus(player, "turn_skip") ||
                IsCurrentTurnSkipped(BoardNavigationHelper.TurnActionEpoch))
                return false;
            short gid = KeyOf(player);
            if (ExtraTurnUsedThisRound.Contains(gid)) return false;
            var list = GetStatuses(player);
            if (list == null) return false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].type == "extra_turn" && list[i].remainingTurns > 0)
                {
                    CleanupVisual(player, list[i]);
                    list.RemoveAt(i);
                    ExtraTurnUsedThisRound.Add(gid);
                    return true;
                }
            }
            return false;
        }

        internal static bool HasReverseMove(BoardPlayer player, out int bonusKeyDrop)
        {
            bonusKeyDrop = 0;
            if (player == null) return false;
            var list = GetStatuses(player);
            if (list == null) return false;
            var st = list.FirstOrDefault(s => s != null && s.type == "reverse_move" && s.remainingTurns > 0);
            if (st == null) return false;
            bonusKeyDrop = Mathf.Max(0, st.power);
            return true;
        }

        internal static List<ActiveStatus> GetStatuses(BoardPlayer p)
        {
            short k = KeyOf(p);
            List<ActiveStatus> list;
            if (Map.TryGetValue(k, out list)) return list;
            return null;
        }

        internal static void ApplyStatus(BoardPlayer target, BoardPlayer source, string type, int turns, int power)
        {
            if (target == null) return;
            ClearAllIfNewGame();
            short k = KeyOf(target);
            List<ActiveStatus> list;
            if (!Map.TryGetValue(k, out list))
            {
                list = new List<ActiveStatus>();
                Map[k] = list;
            }

            // P1-4: 若 StartTurn 触发类状态（毒奶/充气球/收租蛊/热土豆）被施加到“当前正在行动的回合玩家”身上（如因果律反弹镜弹回），
            // 标记 skipEndTurnEpoch 防止其在本回合结束瞬间被 remainingTurns-- 清空哑火！
            var board = GameManager.Board;
            bool appliedToCurPlayer = board != null && board.CurPlayer == target;
            int bufferEpoch = StatusCatalog.ShouldBufferSameTurnEndDecrement(type, appliedToCurPlayer)
                ? BoardNavigationHelper.TurnActionEpoch
                : -1;

            var existing = list.FirstOrDefault(s => s.type == type);
            if (existing != null)
            {
                existing.remainingTurns = Mathf.Max(existing.remainingTurns, Mathf.Max(1, turns));
                existing.power = power;
                existing.sourceGlobalId = KeyOf(source);
                if (bufferEpoch >= 0) existing.skipEndTurnEpoch = bufferEpoch;
                EnsureVisualAttached(target, existing);
                return;
            }

            var st = new ActiveStatus
            {
                type = type,
                remainingTurns = Mathf.Max(1, turns),
                power = power,
                sourceGlobalId = KeyOf(source),
                animPhase = 0f,
                skipEndTurnEpoch = bufferEpoch,
            };
            list.Add(st);
            EnsureVisualAttached(target, st);
        }

        internal static void ForceClearAll(BoardPlayer target)
        {
            if (target == null) return;
            short k = KeyOf(target);
            List<ActiveStatus> list;
            if (Map.TryGetValue(k, out list))
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var st = list[i];
                    if (st != null && StatusCatalog.IsSymmetricPair(st.type))
                        UnlinkSoulLinkPartner(k, st.sourceGlobalId);
                    CleanupVisual(target, st);
                }
                list.Clear();
            }
            if (ModDisabledItemsPlayers.Remove(k))
                target.ItemsDisabled = false;
            target.TurnSkip = 0;
            target.Visible = target.CactusScript == null && target.PresentScript == null;
        }

        internal static bool HasNegativeStatus(BoardPlayer p)
        {
            var list = GetStatuses(p);
            if (list == null || list.Count == 0) return false;
            return list.Any(s => s != null && s.remainingTurns > 0 && StatusCatalog.IsNegative(s.type));
        }

        internal static void CleansePlayer(BoardPlayer target)
        {
            if (target == null) return;
            short k = KeyOf(target);
            List<ActiveStatus> list;
            if (Map.TryGetValue(k, out list))
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var st = list[i];
                    if (st != null && StatusCatalog.IsNegative(st.type))
                    {
                        if (StatusCatalog.IsSymmetricPair(st.type))
                            UnlinkSoulLinkPartner(k, st.sourceGlobalId);
                        CleanupVisual(target, st);
                        list.RemoveAt(i);
                    }
                }
            }
            if (ModDisabledItemsPlayers.Remove(k))
                target.ItemsDisabled = false;
            target.TurnSkip = 0;
            RecomputePlayerState(target);
        }

        internal static void EnsureVisualAttached(BoardPlayer target, ActiveStatus st)
        {
            if (target == null || st == null) return;
            if (st.type == "chicken")
            {
                if (st.visualObj == null)
                {
                    st.visualObj = ChaosVisuals.BuildChickenModel(target.transform);
                    // X13: 跨小游戏重建鸡模型时绝不覆盖已保存的原始渲染器列表，防止角色永久隐身
                    if (st.hiddenRenderers == null || st.hiddenRenderers.Count == 0)
                    {
                        st.hiddenRenderers = target.GetComponentsInChildren<Renderer>(true)
                            .Where(r => r != null && !r.transform.IsChildOf(st.visualObj.transform) && r.enabled)
                            .ToList();
                    }
                    foreach (var r in st.hiddenRenderers)
                        if (r != null) r.enabled = false;
                }
                target.ItemsDisabled = true;
                ModDisabledItemsPlayers.Add(KeyOf(target));
            }
            else if (st.type == "pancake")
            {
                st.savedScale = GetOrRecordBaseScale(target);
                st.hasSavedScale = true;
                RecomputePlayerState(target);
            }
            else if (st.type == "shrink")
            {
                st.savedScale = GetOrRecordBaseScale(target);
                st.hasSavedScale = true;
                RecomputePlayerState(target);
            }
            else if (st.type == "delay_bomb")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildBombModel(target.transform);
            }
            else if (st.type == "delay_present")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildCursedPresentModel(target.transform);
            }
            else if (st.type == "delay_giant")
            {
                st.savedScale = GetOrRecordBaseScale(target);
                st.hasSavedScale = true;
                RecomputePlayerState(target);
            }
            else if (st.type == "tornado")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildTornadoVortex(target.transform);
            }
            else if (st.type == "iron_ball")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildIronBallModel(target.transform);
            }
            else if (st.type == "rocket_boots")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildOrbitalMotes(target.transform, 0.25f, 0.85f, 6, new Color(1f, 0.58f, 0.06f), true);
            }
            else if (st.type == "thorns")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildOrbitalMotes(target.transform, 0.95f, 1.05f, 8, new Color(0.08f, 0.88f, 0.52f), false);
            }
            else if (st.type == "bounty")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildBountyMarker(target.transform);
            }
            else if (st.type == "soul_link")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildSoulBeam(target.transform);
            }
            else if (st.type == "scapegoat")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildDollModel(target.transform);
            }
            else if (st.type == "hitchhike")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildOrbitalMotes(target.transform, 1.3f, 0.95f, 6, new Color(0.08f, 0.72f, 1f), false);
            }
            else if (st.type == "extreme_dice")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildDiceModel(target.transform);
            }
            else if (st.type == "key_parasite")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildOrbitalMotes(target.transform, 1.65f, 0.85f, 7, new Color(0.72f, 0.25f, 0.98f), true);
            }
            else if (st.type == "spell_reflect")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildReflectMirrorModel(target.transform);
            }
            else if (st.type == "exact_dice")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildOrbitalMotes(target.transform, 2.35f, 0.55f, 4, new Color(0.16f, 0.82f, 1f), false);
            }
            else if (st.type == "extra_turn")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildOrbitalMotes(target.transform, 1.95f, 0.9f, 6, new Color(1f, 0.82f, 0.14f), true);
            }
            else if (st.type == "reverse_move")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildReverseSignModel(target.transform);
            }
            else if (st.type == "ghost")
            {
                target.Visible = false;
            }
            else if (st.type == "muted")
            {
                RecomputePlayerState(target);
            }
            else if (st.type == "turn_skip")
            {
                if (st.visualObj == null) st.visualObj = ChaosVisuals.BuildOrbitalMotes(target.transform, 1.15f, 0.95f, 8, new Color(0.42f, 0.88f, 1f), true);
            }
        }

        internal static void CleanupVisual(BoardPlayer target, ActiveStatus st)
        {
            if (st == null) return;
            st.remainingTurns = 0;
            if (st.visualObj != null) { UnityEngine.Object.Destroy(st.visualObj); st.visualObj = null; }
            if (st.hiddenRenderers != null)
            {
                foreach (var r in st.hiddenRenderers)
                    if (r != null) r.enabled = true;
                st.hiddenRenderers = null;
            }
            if (target != null)
            {
                st.hasSavedScale = false;
                RecomputePlayerState(target);
                target.PlayTeleportFX(true);
            }
        }

        internal static BoardPlayer FindByGlobalId(short gid)
        {
            var board = GameManager.Board;
            if (board == null || board.BoardPlayers == null) return null;
            return board.BoardPlayers.FirstOrDefault(p => p != null && KeyOf(p) == gid);
        }

        private static string StatusShortName(string type)
        {
            switch (type)
            {
                case "chicken": return "变鸡(≤3格·禁魔)";
                case "pancake": return "纸片人(步数÷2·易伤)";
                case "shrink": return "蚂蚁(-3格·禁魔)";
                case "tornado": return "陀螺(乱走·掉钥匙)";
                case "iron_ball": return "铁球(限速)";
                case "rocket_boots": return "火箭鞋(步数×2)";
                case "thorns": return "荆棘反伤(50%)";
                case "bounty": return "赏金通缉(+3钥匙)";
                case "ghost": return "幽灵隐身(免伤)";
                case "delay_bomb": return "传花热土豆(引信)";
                case "delay_present": return "毒奶礼盒(下轮反水)";
                case "delay_giant": return "充气球(下轮爆)";
                case "soul_link": return "同命锁链(伤害互通)";
                case "scapegoat": return "替死偶(榜一挡灾)";
                case "hitchhike": return "顺风车被蹭";
                case "extreme_dice": return "两极鬼骰(1或12)";
                case "key_parasite": return "收租蛊(每轮抽25%)";
                case "spell_reflect": return "反弹镜(原样弹回)";
                case "exact_dice": return "遥控骰(锁定步数)";
                case "extra_turn": return "连动表(再动1轮)";
                case "reverse_move": return "倒车魔咒(向后走)";
                case "muted": return "禁魔封包";
                case "turn_skip": return "时停冰冻(跳过回合)";
                default: return type;
            }
        }

        internal static void DrawStatusHUD()
        {
            var board = GameManager.Board;
            if (board == null || board.BoardPlayers == null) return;
            string modesSummary = BoardModesManager.GetStatusSummaryLine();
            if (Map.Count == 0 && !MinigameWagerManager.HasActiveWager && string.IsNullOrEmpty(modesSummary)) return;

            var lines = new List<string>();
            if (!string.IsNullOrEmpty(modesSummary)) lines.Add(modesSummary);
            string wagerLine = MinigameWagerManager.StatusSummary();
            if (!string.IsNullOrEmpty(wagerLine)) lines.Add(wagerLine);

            // U-01: 当前回合玩家存在步数修正组合时，顶部高亮预览叠加效果（如倒车 + 精准骰/加速/鬼骰）
            var cur = board.CurPlayer;
            if (cur != null)
            {
                var curList = GetStatuses(cur);
                if (curList != null && curList.Count > 0)
                {
                    var moveMods = new List<string>();
                    for (int i = 0; i < curList.Count; i++)
                    {
                        var st = curList[i];
                        if (st.type == "reverse_move") moveMods.Add("倒车后退");
                        else if (st.type == "exact_dice") moveMods.Add("遥控定步(" + Mathf.Clamp(st.power, 1, 12) + "格)");
                        else if (st.type == "extreme_dice") moveMods.Add("极值鬼骰(非1即" + Mathf.Max(10, st.power) + ")");
                        else if (st.type == "tornado") moveMods.Add("陀螺乱步(1~10格)");
                        else if (st.type == "rocket_boots") moveMods.Add("火箭×" + (st.power > 1 ? st.power : 2));
                        else if (st.type == "iron_ball") moveMods.Add("铁球≤" + Mathf.Max(1, st.power > 0 ? st.power : 2) + "格");
                        else if (st.type == "pancake") moveMods.Add("纸片半步");
                        else if (st.type == "shrink") moveMods.Add("缩小-3格");
                        else if (st.type == "chicken") moveMods.Add("变鸡≤3格");
                    }
                    if (moveMods.Count > 0)
                        lines.Add("▶ 本回合步数预览: " + string.Join(" + ", moveMods.ToArray()));
                }
            }
            foreach (var p in board.BoardPlayers)
            {
                if (p == null) continue;
                var list = GetStatuses(p);
                if (list == null || list.Count == 0) continue;
                string pName = p.GamePlayer != null ? p.GamePlayer.Name : ("P" + p.ActorID);
                if (pName.Length > 10) pName = pName.Substring(0, 10) + "..";
                var tags = list.Select(s => StatusShortName(s.type) + "×" + s.remainingTurns + "轮").ToArray();
                lines.Add(pName + ": " + string.Join(" | ", tags));
            }
            if (lines.Count == 0) return;

            int maxLen = lines.Max(l => l != null ? l.Length : 0);
            float w = Mathf.Clamp(maxLen * 11f + 36f, 360f, Mathf.Max(420f, Screen.width * 0.48f));
            float h = 26f + lines.Count * 20f;
            // v1.2 修复：下移至原生右上角「回合顺序」栏下方（>=236px 且按分辨率比例自适应），彻底避免重叠遮挡
            float topY = Mathf.Max(236f, Screen.height * 0.255f);
            GUI.Box(new Rect(Screen.width - w - 16f, topY, w, h), "当前棋盘回合状态\n" + string.Join("\n", lines.ToArray()));
        }

        internal static void OnPlayerStartTurn(BoardPlayer player)
        {
            if (player == null) return;
            BoardNavigationHelper.BumpEpoch();
            BoardCameraDirector.SaveDefault();
            if (player.TurnSkip > 0) player.TurnSkip = 0; // 防原版缺陷 TurnSkip 残留卡死
            ForgeNetSync.BroadcastHandshakeIfNeeded(GameManager.Board, false);
            ClearAllIfNewGame();
            BoardModesManager.OnPlayerStartTurn(GameManager.Board);
            var list = GetStatuses(player);
            if (list == null || list.Count == 0) return;
            string pName = player.GamePlayer != null ? player.GamePlayer.Name : "玩家";

            // 先结算幽灵隐身到期，避免被时停跳过回合时幽灵永久多续一轮
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var st = list[i];
                if (st != null && st.type == "ghost")
                {
                    st.remainingTurns--;
                    if (st.remainingTurns <= 0)
                    {
                        CleanupVisual(player, st);
                        list.RemoveAt(i);
                        NativeAssetVault.PopWorldText(player, "幽灵隐身结束", WorldTextType.Static, 1.5f);
                    }
                }
            }

            // 托管时停跳过：完全替代有死锁缺陷的原版 BoardPlayer.TurnSkip，人机与真人一律安全压住掷骰并由房主派发 ActionSimple(EndTurn) 推进！
            if (TryConsumeTurnSkip(player))
            {
                int skipEpoch = BoardNavigationHelper.TurnActionEpoch;
                BoardNavigationHelper.Coordinator.MarkCurrentTurnSkipped(skipEpoch);
                NativeAssetVault.EnsureHarvested();
                NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? player.turnFailedClip, player.MidPoint, 0.72f, 0.9f);
                NativeAssetVault.ShowBanner("绝对零度时停! " + pName + " 本回合被冻结跳过!", LargeTextType.Neutral, 2.0f);
                NativeAssetVault.PopWorldText(player, "时停冻结 · 跳过本回合!", WorldTextType.Damage, 2.0f);
                ForgeDiagnostics.Record("TurnSkip", "triggered start-of-turn skip player=" + pName + " isAI=" + (player.GamePlayer != null && player.GamePlayer.IsAI ? "1" : "0"));
                ItemForgePlugin.RunFX(CoSkipFrozenTurn(player, skipEpoch));
                return;
            }

            for (int i = list.Count - 1; i >= 0; i--)
            {
                var st = list[i];
                EnsureVisualAttached(player, st);

                if (st.type == "ghost" || st.type == "turn_skip") continue;

                if (st.type == "chicken")
                {
                    player.ItemsDisabled = true;
                    ModDisabledItemsPlayers.Add(KeyOf(player));
                    ChaosVisuals.PlayPitchedClip(player.turnFailedClip, player.transform.position, 2.0f, 1f);
                    int lost = (st.power > 0 && player.Gold > 0) ? Mathf.Min(st.power, player.Gold) : 0;
                    if (lost > 0) player.RemoveGold(lost, true, true);
                    NativeAssetVault.PopWorldText(player, lost > 0 ? ("咯咯变鸡! -" + lost + "钥匙") : "咯咯变鸡! 禁魔", WorldTextType.Damage, 2.0f);
                }
                else if (st.type == "shrink")
                {
                    player.ItemsDisabled = true;
                    ModDisabledItemsPlayers.Add(KeyOf(player));
                    NativeAssetVault.PopWorldText(player, "蚂蚁缩小! 禁魔", WorldTextType.Damage, 1.7f);
                }
                else if (st.type == "muted")
                {
                    player.ItemsDisabled = true;
                    ModDisabledItemsPlayers.Add(KeyOf(player));
                    NativeAssetVault.PopWorldText(player, "禁魔封包中!", WorldTextType.Damage, 1.6f);
                }
                else if (st.type == "key_parasite")
                {
                    var landlord = FindByGlobalId(st.sourceGlobalId);
                    if (landlord != null && landlord != player && player.Gold > 0)
                    {
                        int minTax = Mathf.Max(2, st.power);
                        int tax = Mathf.Min(player.Gold, Mathf.Max(minTax, Mathf.CeilToInt(player.Gold * 0.25f)));
                        if (tax > 0)
                        {
                            player.RemoveGold(tax, true, false);
                            landlord.GiveGold(tax, true);
                            NativeAssetVault.SpawnFlyingKeys(player.MidPoint, landlord.MidPoint, Mathf.Min(8, tax));
                            ChaosVisuals.PlayPitchedClip(landlord.sfxCurrencyGain, landlord.MidPoint, 1.2f, 0.95f);
                            NativeAssetVault.PopWorldText(player, "被抽租 -" + tax + " 钥匙!", WorldTextType.Damage, 2.0f);
                            NativeAssetVault.PopWorldText(landlord, "地主收租 +" + tax + " 钥匙!", WorldTextType.GiveGold, 2.0f);
                        }
                    }
                }
                else if (st.type == "delay_bomb")
                {
                    // 真·击鼓传花：引信 > 1 时先不炸（回合结束会自动甩锅给最近的人！）；归零(<=1)原地核爆！
                    if (st.remainingTurns <= 1)
                    {
                        var src = FindByGlobalId(st.sourceGlobalId);
                        int dmg = Mathf.Max(4, st.power);
                        CleanupVisual(player, st);
                        list.RemoveAt(i);
                        BoardCameraDirector.FocusTarget(player, player.transform, 1.6f, 1.05f, 45f, 0.7f);
                        NativeAssetVault.ShowBanner("引信归零! " + pName + " 头顶的热土豆原地核爆!", LargeTextType.PlayerKilled, 2.2f);
                        ItemForgePlugin.RunFX(ForgeItem.CoInstantBombDetonate(src, player, dmg, false));
                    }
                    else
                    {
                        NativeAssetVault.EnsureHarvested();
                        NativeAssetVault.PlayClip(NativeAssetVault.FuseClip, player.MidPoint, 1.25f, 0.85f);
                        NativeAssetVault.PopWorldText(player, "热土豆引信剩余 " + st.remainingTurns + " 轮! 快靠近别人甩锅!", WorldTextType.SwiftShootersBomb, 2.1f);
                    }
                }
                else if (st.type == "delay_present")
                {
                    var src = FindByGlobalId(st.sourceGlobalId);
                    int dmg = Mathf.Max(4, st.power);
                    CleanupVisual(player, st);
                    list.RemoveAt(i);
                    BoardCameraDirector.FocusTarget(player, player.transform, 1.6f, 1.05f, 45f, 0.7f);
                    NativeAssetVault.ShowBanner(pName + " 的毒奶礼盒反水引爆!", LargeTextType.PlayerKilled, 2.1f);
                    ItemForgePlugin.RunFX(ForgeItem.CoInstantBombDetonate(src, player, dmg, true));
                }
                else if (st.type == "delay_giant")
                {
                    var src = FindByGlobalId(st.sourceGlobalId);
                    int dmg = Mathf.Max(4, st.power);
                    var origScale = st.hasSavedScale ? st.savedScale : Vector3.one;
                    st.hasSavedScale = false;
                    list.RemoveAt(i);
                    BoardCameraDirector.FocusTarget(player, player.transform, 1.8f, 1.15f, 45f, 0.5f);
                    NativeAssetVault.ShowBanner(pName + " 充气过载即将撑爆!", LargeTextType.PlayerKilled, 2.1f);
                    ItemForgePlugin.RunFX(ForgeItem.CoGiantPopNow(src, player, origScale, dmg));
                }
            }
        }

        internal static int ModifyMoveSteps(BoardPlayer player, int steps)
        {
            var list = GetStatuses(player);
            if (list == null || list.Count == 0) return steps;

            // v5.0 老千遥控精准骰：最高优先级直接锁定步数并消耗
            // M02: 确定性步数叠加优先级（与施加先后顺序无关！）
            // 1. 遥控精准骰 (exact_dice) 最高优先级，直接锁定步数并消耗
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].type == "exact_dice" && list[i].remainingTurns > 0)
                {
                    int locked = Mathf.Clamp(list[i].power > 0 ? list[i].power : steps, 1, 12);
                    CleanupVisual(player, list[i]);
                    list.RemoveAt(i);
                    if (ExactDiceSession.Active && ExactDiceSession.Owner == player) ExactDiceSession.Close();
                    ChaosVisuals.PlayPitchedClip(player.blinkClip, player.MidPoint, 1.12f, 0.8f);
                    NativeAssetVault.PopWorldText(player, "遥控精准骰 -> " + locked + " 格!", WorldTextType.GiveGold, 2.0f);
                    return locked;
                }
            }

            int result = steps;
            var active = list.Where(s => s != null && s.remainingTurns > 0).ToList();
            var stExtreme = active.FirstOrDefault(s => s.type == "extreme_dice");
            var stTornado = active.FirstOrDefault(s => s.type == "tornado");
            var stRocket = active.FirstOrDefault(s => s.type == "rocket_boots");
            var stIron = active.FirstOrDefault(s => s.type == "iron_ball");
            var stPancake = active.FirstOrDefault(s => s.type == "pancake");
            var stShrink = active.FirstOrDefault(s => s.type == "shrink");
            var stChicken = active.FirstOrDefault(s => s.type == "chicken");

            // 2. 基础点数改写（鬼骰 / 陀螺）
            if (stExtreme != null)
            {
                int high = Mathf.Max(10, stExtreme.power > 0 ? stExtreme.power : 12);
                bool isHigh = ForgeRand.Value() >= 0.5f;
                result = isHigh ? high : 1;
                NativeAssetVault.EnsureHarvested();
                NativeAssetVault.PlayClip(isHigh ? NativeAssetVault.RocketClip : player.turnFailedClip, player.transform.position, isHigh ? 1.12f : 0.92f, 0.85f);
                NativeAssetVault.PopWorldText(player, isHigh ? ("鬼骰爆冲 -> " + high + " 格!!") : "鬼骰乌龟 -> 仅走 1 格...", isHigh ? WorldTextType.GiveGold : WorldTextType.Damage, 2.0f);
            }
            else if (stTornado != null)
            {
                result = ForgeRand.Range(1, 11);
                NativeAssetVault.EnsureHarvested();
                NativeAssetVault.PlayClip(NativeAssetVault.WooshClip, player.transform.position, 1.1f, 0.8f);
                NativeAssetVault.PopWorldText(player, "陀螺乱走 -> " + result + "格!", WorldTextType.DiceRoll, 1.8f);
            }

            // 3. 加速与限速联动：火箭靴 + 大铅球同时存在时互相抵消；纸片/缩小独立叠加（P1-03）
            if (stRocket != null && stIron != null)
            {
                NativeAssetVault.PopWorldText(player, "火箭靴与大铅球抵消 -> " + result + "格", WorldTextType.Static, 1.8f);
            }
            else if (stRocket != null)
            {
                result = stRocket.power > 1 ? result * stRocket.power : result * 2;
                NativeAssetVault.EnsureHarvested();
                NativeAssetVault.PlayClip(NativeAssetVault.RocketClip, player.transform.position, 1.1f, 0.75f);
                player.PlayTeleportFX(true);
                NativeAssetVault.PopWorldText(player, "火箭推进 -> " + result + "格!", WorldTextType.GiveGold, 1.9f);
            }
            if (stPancake != null)
            {
                result = Mathf.Max(1, result / 2);
                NativeAssetVault.PopWorldText(player, "纸片人减半 -> " + result + "格", WorldTextType.Damage, 1.8f);
            }
            if (stShrink != null)
            {
                result = Mathf.Max(1, result - 3);
                NativeAssetVault.PopWorldText(player, "蚂蚁小短腿 -> " + result + "格", WorldTextType.Damage, 1.8f);
            }
            if (stIron != null && stRocket == null)
            {
                result = Mathf.Min(result, Mathf.Max(1, stIron.power > 0 ? stIron.power : 2));
                NativeAssetVault.EnsureHarvested();
                NativeAssetVault.PlayClip(NativeAssetVault.PunchImpactClip, player.transform.position, 0.9f, 0.7f);
                NativeAssetVault.PopWorldText(player, "大铅球限速 -> " + result + "格", WorldTextType.Damage, 1.8f);
            }

            // 4. 变鸡硬上限最后收敛
            if (stChicken != null)
            {
                result = Mathf.Clamp(Mathf.CeilToInt(result * 0.5f), 1, 3);
                ChaosVisuals.PlayPitchedClip(player.turnFailedClip, player.transform.position, 1.15f, 0.8f);
                NativeAssetVault.PopWorldText(player, "公鸡扑腾 -> " + result + "格", WorldTextType.Damage, 1.8f);
            }
            return Mathf.Max(1, result);
        }

        private static IEnumerator CoSkipFrozenTurn(BoardPlayer player, int skipEpoch)
        {
            if (player == null) yield break;
            BoardNavigationHelper.SetCastingLock(player, true);
            if (player.LocalHealth > 0 && player.PlayerState != BoardPlayerState.Dead && player.PlayerState != BoardPlayerState.Dying)
                player.SetState(BoardPlayerState.Idle, false);
            try
            {
                float waited = 0f;
                // 若玩家正处于原版大礼盒(PresentScript)开箱释放动画中，先等礼盒释放完成再结束时停回合（上限 2.5s）
                while (waited < 0.85f || (player.PresentScript != null && waited < 2.5f))
                {
                    if (skipEpoch != BoardNavigationHelper.TurnActionEpoch) yield break;
                    var b = GameManager.Board;
                    if (b == null || b.CurPlayer != player || b.BoardState != GameBoardState.PlayTurns) yield break;
                    if (player.LocalHealth <= 0 || player.PlayerState == BoardPlayerState.Dead || player.PlayerState == BoardPlayerState.Dying) yield break;
                    if (player.diceEffect != null && player.diceEffect.gameObject.activeSelf)
                        player.diceEffect.gameObject.SetActive(false);
                    if (player.PlayerState != BoardPlayerState.Idle)
                        player.SetState(BoardPlayerState.Idle, false);
                    waited += Time.unscaledDeltaTime;
                    yield return null;
                }

                if (skipEpoch != BoardNavigationHelper.TurnActionEpoch) yield break;
                var board = GameManager.Board;
                if (board == null || board.CurPlayer != player || board.BoardState != GameBoardState.PlayTurns) yield break;
                if (player.diceEffect != null)
                {
                    try { player.diceEffect.DestroyEffect(); } catch { player.diceEffect.gameObject.SetActive(false); }
                }

                if (ZP.Net.NetSystem.IsServer)
                {
                    ForgeDiagnostics.Record("TurnSkip", "host queuing ActionSimple(EndTurn) player=" + (player.GamePlayer != null ? player.GamePlayer.Name : "player"));
                    board.QueueAction(new ActionSimple(SimpleBoardAction.EndTurn));
                }
                else
                {
                    float guestWait = 0f;
                    while (guestWait < 4.0f && skipEpoch == BoardNavigationHelper.TurnActionEpoch)
                    {
                        guestWait += Time.unscaledDeltaTime;
                        yield return null;
                    }
                }
            }
            finally
            {
                BoardNavigationHelper.SetCastingLock(player, false);
            }
        }

        internal static void OnPlayerEndTurn(BoardPlayer player)
        {
            if (player == null) return;
            if (player.TurnSkip > 0) player.TurnSkip = 0;
            BoardMineManager.OnPlayerEndTurn(player);

            var list = GetStatuses(player);
            if (list == null || list.Count == 0) return;

            int curEpoch = BoardNavigationHelper.TurnActionEpoch;
            bool turnWasSkipped = IsCurrentTurnSkipped(curEpoch);
            short playerGid = KeyOf(player);

            for (int i = list.Count - 1; i >= 0; i--)
            {
                var st = list[i];
                if (st == null) { list.RemoveAt(i); continue; }
                var spec = StatusCatalog.Get(st.type);

                if (st.type == "ghost" || st.type == "extra_turn" || st.type == "turn_skip") continue;

                // P1-4: 本回合刚由因果律反弹施加到当前行动者身上的 StartTurn 潜伏状态，跳过本回合结束的扣减，确保下回合正常触发
                if (st.skipEndTurnEpoch >= 0 && st.skipEndTurnEpoch == curEpoch)
                {
                    st.skipEndTurnEpoch = -1;
                    continue;
                }

                // P0-6: 本回合被绝对零度时停冻住跳过行动时，保留未触发的延迟炸弹/毒奶/充气球与移动/收租诅咒，绝不免费拆弹或冻结中仍掉钥匙甩土豆
                if (turnWasSkipped && spec.PreserveOnSkippedTurn)
                    continue;

                // 真·击鼓传花热土豆：回合结束时若引信 > 1，自动甩锅传给离自己最近的存活玩家！
                if (st.type == "delay_bomb")
                {
                    if (st.remainingTurns > 1)
                    {
                        var board = GameManager.Board;
                        var others = board != null && board.BoardPlayers != null
                            ? board.BoardPlayers.Where(p => ForgeItem.IsHostileTarget(player, p)).ToList()
                            : new List<BoardPlayer>();
                        if (others.Count == 0 && board != null && board.BoardPlayers != null)
                            others = board.BoardPlayers.Where(p => ForgeItem.IsAvailableTarget(p) && p != player).ToList();
                        if (others.Count > 0)
                        {
                            var nearest = others
                                .OrderBy(p => (p.CurrentNode != null && player.CurrentNode != null)
                                    ? Vector3.Distance(p.CurrentNode.transform.position, player.CurrentNode.transform.position)
                                    : Vector3.Distance(p.transform.position, player.transform.position))
                                .ThenBy(p => KeyOf(p))
                                .FirstOrDefault();
                            int nextTurns = st.remainingTurns - 1;
                            int bombDmg = st.power;
                            var origSrc = FindByGlobalId(st.sourceGlobalId);
                            CleanupVisual(player, st);
                            list.RemoveAt(i);
                            if (nearest != null)
                            {
                                ApplyStatus(nearest, origSrc ?? player, "delay_bomb", nextTurns, bombDmg);
                                string fromName = player.GamePlayer != null ? player.GamePlayer.Name : "玩家";
                                string toName = nearest.GamePlayer != null ? nearest.GamePlayer.Name : "倒霉蛋";
                                BoardCameraDirector.FocusTarget(player, nearest.transform, 1.4f, 1.1f, 45f, 0.35f);
                                NativeAssetVault.EnsureHarvested();
                                NativeAssetVault.PlayClip(NativeAssetVault.FuseClip, nearest.MidPoint, 1.3f, 0.9f);
                                NativeAssetVault.ShowBanner("击鼓传花! " + fromName + " 把热土豆甩给了 " + toName + "!", LargeTextType.Neutral, 2.0f);
                                NativeAssetVault.PopWorldText(nearest, "接锅热土豆! 下轮必爆!", WorldTextType.SwiftShootersBomb, 2.0f);
                            }
                            continue;
                        }
                    }
                    // 若 remainingTurns <= 1 则留在头上等下轮 StartTurn 爆炸，不在这里直接清理！
                    continue;
                }

                // 赖皮顺风车：目标未被时停、存活且未在墓地时，把存活且不在同格的搭车人高空拉到同一格并顺走钥匙！
                if (st.type == "hitchhike" && !turnWasSkipped &&
                    ForgeItem.IsAvailableTarget(player) && player.CurrentNode != null &&
                    player.CurrentNode.CurrentNodeType != BoardNodeType.Graveyard)
                {
                    var hitcher = FindByGlobalId(st.sourceGlobalId);
                    if (hitcher != null && hitcher != player && ForgeItem.IsAvailableTarget(hitcher) && hitcher.CurrentNode != player.CurrentNode)
                    {
                        ItemForgePlugin.RunFX(ForgeItem.CoHitchhikePull(hitcher, player, player.CurrentNode, st.power));
                    }
                }

                if (st.type == "tornado" && !turnWasSkipped && st.power > 0 && player.Gold > 0)
                {
                    int dropped = Mathf.Min(st.power, player.Gold);
                    player.RemoveGold(dropped, true, true);
                    NativeAssetVault.PopWorldText(player, "甩出 " + dropped + " 把物理钥匙!", WorldTextType.Damage, 1.8f);
                }

                st.remainingTurns--;
                if (st.remainingTurns <= 0)
                {
                    // P1-2: 对称状态自然过期时同步解绑搭档，消除半轮单向半开锁链
                    if (spec.IsSymmetricPair)
                        UnlinkSoulLinkPartner(playerGid, st.sourceGlobalId);
                    CleanupVisual(player, st);
                    list.RemoveAt(i);
                }
            }
        }

        internal static bool OnBeforeDamage(BoardPlayer victim, ref DamageInstance d)
        {
            if (victim == null) return true;
            // 乾坤血条互换的精准调血直通，不触发闪避/替死/反伤/同命锁链
            if (d.details == "ItemForge_HpSwap") return true;
            // P0-05: 镜像原生 BoardPlayer.ApplyDamage 前置死亡与电磁囚禁守卫，杜绝打中尸体或 TwitchMapEvent 免伤目标仍误触替死偶/锁链/赏金/反弹
            if (victim.LocalHealth <= 0 || victim.PlayerState == BoardPlayerState.Dead || victim.PlayerState == BoardPlayerState.Dying || victim.TwitchMapEvent)
                return true;

            // 幽灵隐身斗篷优先于原生仙人掌/礼盒，避免隐身期间无辜震碎仙人掌护盾
            var preList = GetStatuses(victim);
            if (preList != null && preList.Any(s => s != null && s.type == "ghost" && s.remainingTurns > 0))
            {
                victim.PlayTeleportFX(true);
                ChaosVisuals.PlayPitchedClip(victim.blinkClip, victim.MidPoint, 1.6f, 0.85f);
                NativeAssetVault.PopWorldText(victim, "幽灵闪避!", WorldTextType.SwiftShootersMiss, 1.8f);
                ForgeDiagnostics.Record("DamageBlock", "reason=GhostCloak victim=" + (victim.GamePlayer != null ? victim.GamePlayer.Name : "player") + " dmg=" + d.damage + " details=" + (d.details ?? ""));
                return false;
            }

            if (victim.CactusScript != null || victim.PresentScript != null)
            {
                string shieldKind = victim.CactusScript != null ? "NativeCactus" : "NativePresent";
                ForgeDiagnostics.Record("DamageBlock", "reason=" + shieldKind + " victim=" + (victim.GamePlayer != null ? victim.GamePlayer.Name : "player") + " dmg=" + d.damage + " details=" + (d.details ?? ""));
                return true;
            }

            _damageHookDepth++;
            try
            {
                bool allowSecondaryCascade = _damageHookDepth <= 1;
                var list = preList;
                if (list != null && list.Count > 0)
                {
                    // 因果律反弹镜同时反制原版攻击武器（散弹枪/拳套/激光/核弹/蜜蜂/火箭等带 killer 的伤害）
                    if (allowSecondaryCascade && d.damage > 0 &&
                        d.details != "ItemForge_ReflectNative" &&
                        d.details != "ItemForge_SoulLink" &&
                        d.details != "ItemForge_Thorns" &&
                        d.details != "ItemForge_Scapegoat" &&
                        (string.IsNullOrEmpty(d.details) || !d.details.StartsWith("ItemForge_")))
                    {
                        var nativeAttacker = d.killer as BoardPlayer;
                        if (nativeAttacker != null && nativeAttacker != victim && ForgeItem.IsAvailableTarget(nativeAttacker) && TryConsumeSpellReflect(victim))
                        {
                            string vName = victim.GamePlayer != null ? victim.GamePlayer.Name : "玩家";
                            string aName = nativeAttacker.GamePlayer != null ? nativeAttacker.GamePlayer.Name : "攻击者";
                            ForgeDiagnostics.Record("DamageBlock", "reason=SpellReflectNative victim=" + vName + " reflectedTo=" + aName + " dmg=" + d.damage);
                            NativeAssetVault.EnsureHarvested();
                            NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? victim.blinkClip, victim.MidPoint, 1.45f, 0.9f);
                            victim.PlayTeleportFX(true);
                            NativeAssetVault.ShowBanner("因果律反弹镜! " + vName + " 将 " + aName + " 的原版攻击原样弹回!", LargeTextType.Neutral, 2.2f);
                            NativeAssetVault.PopWorldText(victim, "原版攻击弹回! 0伤", WorldTextType.Heal, 1.9f);
                            NativeAssetVault.PopWorldText(nativeAttacker, "遭反弹 -" + d.damage + "HP!", WorldTextType.Damage, 2.0f);
                            ForgeItem.HurtRaw(victim, nativeAttacker, d.damage, "ItemForge_ReflectNative", true);
                            return false;
                        }
                    }

                    // 祸水东引替死偶：自己 0 伤，100% 精准转嫁给当前榜一替你挨打（X15: 深度守卫防级联循环 + 房主决策带对齐）
                    var scapegoat = list.FirstOrDefault(s => s.type == "scapegoat" && s.remainingTurns > 0);
                    if (allowSecondaryCascade && scapegoat != null && d.details != "ItemForge_Scapegoat" && d.damage > 0)
                    {
                        var patsy = ForgeDecisionTape.ResolvePlayer("scapegoat_leader", delegate
                        {
                            var board = GameManager.Board;
                            var others = board != null && board.BoardPlayers != null
                                ? board.BoardPlayers.Where(p => ForgeItem.IsHostileTarget(victim, p)).ToList()
                                : new List<BoardPlayer>();
                            return ForgeItem.PickConditionTarget(victim, others, "leader", "scapegoat_doll");
                        });
                        if (patsy != null)
                        {
                            CleanupVisual(victim, scapegoat);
                            list.Remove(scapegoat);
                            LastDamageConsumedScapegoat = true;
                            LastDamageScapegoatPatsyGid = KeyOf(patsy);
                            string vName = victim.GamePlayer != null ? victim.GamePlayer.Name : "玩家";
                            string pName = patsy.GamePlayer != null ? patsy.GamePlayer.Name : "榜一";
                            bool patsyProtected = HasActiveStatus(patsy, "ghost") || patsy.CactusScript != null || patsy.PresentScript != null;
                            ForgeDiagnostics.Record("DamageBlock", "reason=ScapegoatDoll victim=" + vName + " transferredTo=" + pName + " dmg=" + d.damage + " details=" + (d.details ?? ""));
                            BoardCameraDirector.FocusTarget(victim, patsy.transform, 1.5f, 1.1f, 45f, 0.55f);
                            NativeAssetVault.SpawnImpact(patsy.MidPoint, 0.95f);
                            NativeAssetVault.ShowBanner(
                                patsyProtected
                                    ? ("祸水东引! 伤害转嫁给了 " + pName + "!")
                                    : ("祸水东引! " + pName + " 替 " + vName + " 扛了 " + d.damage + " 伤!"),
                                LargeTextType.Neutral,
                                2.2f
                            );
                            NativeAssetVault.PopWorldText(victim, "替死偶挡灾! 0伤", WorldTextType.Heal, 1.9f);
                            if (!patsyProtected)
                                NativeAssetVault.PopWorldText(patsy, "替死鬼挨打 -" + d.damage + "HP!", WorldTextType.Damage, 2.0f);
                            ForgeItem.HurtRaw(d.killer as BoardPlayer ?? victim, patsy, d.damage, "ItemForge_Scapegoat", true);
                            return false;
                        }
                    }

                    foreach (var st in list)
                    {
                        if (st.remainingTurns <= 0) continue;
                        if (st.type == "pancake" && d.damage > 0)
                        {
                            d.damage += 2;
                            NativeAssetVault.PopWorldText(victim, "纸片易伤 +2!", WorldTextType.Damage, 1.5f);
                        }
                        else if (st.type == "bounty" && EffectDefenseRules.ShouldTriggerBounty(d.damage, _damageHookDepth))
                        {
                            int extra = Mathf.Max(1, st.power);
                            d.damage += extra;
                            var killerBp = d.killer as BoardPlayer;
                            if (killerBp != null && killerBp != victim)
                            {
                                killerBp.GiveGold(3, true);
                                NativeAssetVault.SpawnFlyingKeys(victim.MidPoint, killerBp.MidPoint, 3);
                                ChaosVisuals.PlayPitchedClip(killerBp.sfxCurrencyGain, killerBp.MidPoint, 1.2f, 0.9f);
                                NativeAssetVault.PopWorldText(killerBp, "通缉赏金 +3钥匙!", WorldTextType.GiveGold, 1.9f);
                            }
                        }
                    }

                    // 同命鸳鸯锁链：双向 100% 伤害共享（X15: 深度守卫彻底杜绝 soul_link ↔ scapegoat ↔ thorns 级联循环）
                    var link = list.FirstOrDefault(s => s.type == "soul_link" && s.remainingTurns > 0);
                    if (allowSecondaryCascade && link != null && d.details != "ItemForge_SoulLink" && d.details != "ItemForge_Thorns" && d.damage > 0)
                    {
                        var partner = FindByGlobalId(link.sourceGlobalId);
                        if (partner != null && partner != victim && partner.LocalHealth > 0)
                        {
                            int pct = link.power > 0 ? link.power : 100;
                            int shared = Mathf.Max(1, Mathf.RoundToInt(d.damage * (pct / 100f)));
                            NativeAssetVault.EnsureHarvested();
                            NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip, partner.MidPoint, 1.2f, 0.85f);
                            NativeAssetVault.SpawnImpact(partner.MidPoint, 0.85f);
                            NativeAssetVault.PopWorldText(partner, "同命锁链传导 -" + shared + "HP!", WorldTextType.Damage, 2.0f);
                            ForgeItem.HurtRaw(victim, partner, shared, "ItemForge_SoulLink", true);
                        }
                    }

                    var thorns = list.FirstOrDefault(s => s.type == "thorns" && s.remainingTurns > 0);
                    if (allowSecondaryCascade && thorns != null && d.details != "ItemForge_Thorns" && d.details != "ItemForge_SoulLink")
                    {
                        var attacker = d.killer as BoardPlayer;
                        if (attacker != null && attacker != victim && d.damage > 0)
                        {
                            int reflect = Mathf.Max(1, (d.damage + 1) / 2);
                            NativeAssetVault.SpawnImpact(attacker.MidPoint, 0.85f);
                            NativeAssetVault.PopWorldText(attacker, "荆棘反伤 -" + reflect + "!", WorldTextType.Damage, 1.8f);
                            ForgeItem.HurtRaw(victim, attacker, reflect, "ItemForge_Thorns", true);
                        }
                    }
                }

                if (ItemForgePlugin.Instance != null && ItemForgePlugin.Instance.IsImmortalActive())
                {
                    bool isAi = victim.GamePlayer != null && victim.GamePlayer.IsAI;
                    if (isAi && victim.LocalHealth - d.damage < 1)
                    {
                        d.damage = Mathf.Max(0, victim.LocalHealth - 1);
                        if (victim.LocalHealth <= 1) victim.ApplyHeal(15);
                    }
                }

                return true;
            }
            finally
            {
                _damageHookDepth = Mathf.Max(0, _damageHookDepth - 1);
            }
        }

        internal static void TickVisuals(float dt)
        {
            var board = GameManager.Board;
            if (board == null || board.BoardPlayers == null) return;
            foreach (var p in board.BoardPlayers)
            {
                if (p == null) continue;
                var list = GetStatuses(p);
                if (list == null || list.Count == 0) continue;
                foreach (var st in list)
                {
                    st.animPhase += dt;
                    if (st.visualObj == null) { EnsureVisualAttached(p, st); continue; }

                    if (st.type == "chicken")
                    {
                        var lw = st.visualObj.transform.Find("WingL");
                        var rw = st.visualObj.transform.Find("WingR");
                        var head = st.visualObj.transform.Find("HeadPivot");
                        float flap = Mathf.Sin(st.animPhase * 22f) * 38f;
                        if (lw != null) lw.localRotation = Quaternion.Euler(0f, 0f, flap);
                        if (rw != null) rw.localRotation = Quaternion.Euler(0f, 0f, -flap);
                        if (head != null) head.localRotation = Quaternion.Euler(Mathf.Sin(st.animPhase * 10f) * 18f, 0f, 0f);
                        float hop = Mathf.Abs(Mathf.Sin(st.animPhase * 7.5f)) * 0.28f;
                        st.visualObj.transform.localPosition = new Vector3(0f, 0.55f + hop, 0f);
                    }
                    else if (st.type == "delay_bomb" || st.type == "delay_present")
                    {
                        float pulse = 1f + Mathf.Sin(st.animPhase * 11f) * 0.14f;
                        st.visualObj.transform.localScale = Vector3.one * pulse;
                        st.visualObj.transform.Rotate(Vector3.up, 120f * dt);
                    }
                    else if (st.type == "tornado")
                    {
                        st.visualObj.transform.Rotate(Vector3.up, 420f * dt);
                    }
                    else if (st.type == "thorns" || st.type == "rocket_boots" || st.type == "bounty" || st.type == "hitchhike" || st.type == "key_parasite" || st.type == "spell_reflect" || st.type == "exact_dice" || st.type == "extra_turn" || st.type == "reverse_move" || st.type == "turn_skip")
                    {
                        st.visualObj.transform.Rotate(Vector3.up, 190f * dt);
                    }
                    else if (st.type == "scapegoat")
                    {
                        st.visualObj.transform.Rotate(Vector3.up, 140f * dt);
                        float bob = Mathf.Sin(st.animPhase * 4.5f) * 0.16f;
                        st.visualObj.transform.localPosition = new Vector3(0.85f, 1.35f + bob, 0f);
                    }
                    else if (st.type == "extreme_dice")
                    {
                        st.visualObj.transform.Rotate(new Vector3(130f, 210f, 90f) * dt);
                    }
                    else if (st.type == "soul_link")
                    {
                        var lr = st.visualObj.GetComponent<LineRenderer>();
                        var partner = FindByGlobalId(st.sourceGlobalId);
                        if (lr != null && partner != null)
                        {
                            lr.enabled = true;
                            lr.SetPosition(0, p.MidPoint + Vector3.up * 0.25f);
                            lr.SetPosition(1, partner.MidPoint + Vector3.up * 0.25f);
                        }
                        else if (lr != null)
                        {
                            lr.enabled = false;
                        }
                    }
                }
            }
        }
    }

    // ============================ Harmony 补丁 ============================
    [HarmonyPatch(typeof(ItemList), "Setup")]
    internal static class Patch_ItemListSetup
    {
        private static void Prefix(ItemList __instance)
        {
            if (__instance == null) return;
            try { Forge.Inject(__instance); }
            catch (Exception e) { ItemForgePlugin.Log.LogError("[ItemForge] inject: " + e); }
        }

        private static void Postfix(ItemList __instance)
        {
            try
            {
                if (__instance == null || __instance.items == null) return;
                int enabled = __instance.enabledItems == null ? 0 : __instance.enabledItems.Length;
                if (enabled == Forge.LastEnabledCount) return;
                Forge.LastEnabledCount = enabled;
                ItemForgePlugin.Log.LogInfo("[ItemForge] 发放池就绪: items=" + __instance.items.Length + " enabledItems=" + enabled);
            }
            catch (Exception e) { ItemForgePlugin.Log.LogError("[ItemForge] postfix: " + e); }
        }
    }

    /// <summary>
    /// v4.5 稀有度加权抽签引擎：完整保留游戏原生 ObtainedInventory 防重复衰减 (1.0/0.1/0.03/0.01)，
    /// 再乘以每件道具的 dropWeight（常规1.4 / 稀奇1.0 / 史诗0.65 / 友尽神物0.35；原版道具=1.0），
    /// 并继续使用 GameManager.rand 确保联机随机同步！
    /// </summary>
    [HarmonyPatch(typeof(ItemList), "GetRandomItem", new Type[] { typeof(BoardPlayer), typeof(int[]) })]
    internal static class Patch_ItemList_GetRandomItem
    {
        private static bool Prefix(ItemList __instance, BoardPlayer player, int[] itemPool, ref ItemDetails __result)
        {
            try
            {
                if (__instance == null || __instance.enabledItems == null || itemPool == null || itemPool.Length == 0)
                    return true;

                int n = itemPool.Length;
                float total = 0f;
                float[] weights = new float[n];
                byte[] obtained = player != null ? player.ObtainedInventory : null;

                for (int i = 0; i < n; i++)
                {
                    int idx = itemPool[i];
                    if (idx < 0 || idx >= __instance.enabledItems.Length)
                    {
                        weights[i] = 0f;
                        continue;
                    }
                    var det = __instance.enabledItems[idx];
                    float baseW = 1f;
                    if (player != null && obtained != null && idx < obtained.Length)
                    {
                        byte cnt = obtained[idx];
                        if (cnt == 0) baseW = 1f;
                        else if (cnt == 1) baseW = 0.1f;
                        else if (cnt == 2) baseW = 0.03f;
                        else baseW = 0.01f;
                    }

                    float customMul = 1f;
                    if (det != null && Forge.DropWeights.TryGetValue(det.itemID, out customMul))
                        customMul = Mathf.Clamp(customMul, 0.05f, 5f);
                    else
                        customMul = 1f;

                    float w = baseW * customMul;
                    weights[i] = w;
                    total += w;
                }

                if (total <= 0f) return true;

                float roll = ForgeRand.Value() * total;
                float acc = 0f;
                int pickedIdx = itemPool[n - 1];
                for (int i = 0; i < n; i++)
                {
                    acc += weights[i];
                    if (roll <= acc)
                    {
                        pickedIdx = itemPool[i];
                        break;
                    }
                }

                if (pickedIdx >= 0 && pickedIdx < __instance.enabledItems.Length)
                {
                    __result = __instance.enabledItems[pickedIdx];
                    return false;
                }
                return true;
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] GetRandomItem 加权回退原版: " + e.Message);
                return true;
            }
        }
    }

    /// <summary>
    /// R02: 字节编码桥接：小游戏结算与网络流只能传 1 字节 itemID (0..254, 255=无)，
    /// 自定义道具采用 (128 + enabledItemIndex) 编码，在此自动反解回真实 ItemDetails（兼容结算图标、下轮发包与联机同步）
    /// </summary>
    [HarmonyPatch(typeof(ItemList), "GetItemWithID", new Type[] { typeof(ulong) })]
    internal static class Patch_ItemList_GetItemWithID
    {
        internal const byte CustomItemByteBase = 128;

        internal static byte EncodeForByteReward(ItemDetails det)
        {
            if (det == null) return 255;
            if (Forge.InjectedIds.Contains(det.itemID))
            {
                int encoded = CustomItemByteBase + det.itemIndex;
                return encoded < 255 ? (byte)encoded : (byte)255;
            }
            return det.itemID < CustomItemByteBase ? (byte)det.itemID : (byte)255;
        }

        private static void Postfix(ItemList __instance, ulong id, ref ItemDetails __result)
        {
            if (__result != null || __instance == null || __instance.enabledItems == null) return;
            if (id >= CustomItemByteBase && id < 255UL)
            {
                int idx = (int)(id - CustomItemByteBase);
                if (idx >= 0 && idx < __instance.enabledItems.Length)
                    __result = __instance.enabledItems[idx];
            }
        }
    }

    /// <summary>
    /// R03: 小游戏个人赛结算道具发包池接管：原生 MinigameItemLootTable 仅含 15 件原版道具，
    /// 接管后按全启用的原版+自定义常规池（含稀有度 dropWeight 与防重复衰减）重抽，并以单字节编码透传给结算 UI、下轮发包与联机流
    /// </summary>
    [HarmonyPatch(typeof(MinigameResults), "CalculateItemsForPlayers")]
    internal static class Patch_MinigameResults_CalculateItemsForPlayers
    {
        private static readonly System.Reflection.FieldInfo F_SoloTables = AccessTools.Field(typeof(MinigameResults), "m_soloLootTables");
        private static readonly System.Reflection.FieldInfo F_SameTied = AccessTools.Field(typeof(MinigameResults), "m_sameItemsForTiedPlayers");

        private static void Postfix(MinigameResults __instance)
        {
            try
            {
                if (__instance == null || __instance.players == null || __instance.itemIDs == null || __instance.placements == null) return;
                if (Forge.InjectedIds.Count == 0) return;
                var il = GameManager.ItemList;
                if (il == null || il.enabledItems == null || il.enabledItems.Length == 0) return;

                var soloTables = F_SoloTables != null ? F_SoloTables.GetValue(__instance) as MinigameItemLootTable[] : null;
                bool sameTied = F_SameTied != null && (bool)F_SameTied.GetValue(__instance);

                for (int i = 0; i < __instance.players.Count && i < __instance.itemIDs.Length && i < __instance.placements.Length; i++)
                {
                    byte placement = __instance.placements[i];
                    var gp = __instance.players[i];
                    var bp = gp != null ? gp.BoardObject : null;
                    bool nativeAwarded = __instance.itemIDs[i] != 255;
                    bool nativeTableEmpty = !nativeAwarded && soloTables != null && placement < soloTables.Length && soloTables[placement] != null && !soloTables[placement].HasValidItems(bp, true);
                    if (!nativeAwarded && !nativeTableEmpty) continue;

                    if (sameTied && i > 0 && placement == __instance.placements[i - 1] && __instance.itemIDs[i - 1] != 255)
                    {
                        __instance.itemIDs[i] = __instance.itemIDs[i - 1];
                        continue;
                    }

                    var picked = il.GetRandomItem(bp, false);
                    byte code = Patch_ItemList_GetItemWithID.EncodeForByteReward(picked);
                    if (code != 255) __instance.itemIDs[i] = code;
                }
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] 小游戏个人赛发包注入回退: " + e.Message); }
        }
    }

    /// <summary>R03: 小游戏团队赛结算道具发包池接管（与个人赛共用单字节编码与稀有度权重池）</summary>
    [HarmonyPatch(typeof(MinigameResults), "GiveTeamsNthItemDrop", new Type[] { typeof(int), typeof(int) })]
    internal static class Patch_MinigameResults_GiveTeamsNthItemDrop
    {
        private static readonly System.Reflection.FieldInfo F_TeamPrimary = AccessTools.Field(typeof(MinigameResults), "m_teamPrimaryLootTables");
        private static readonly System.Reflection.FieldInfo F_TeamSecondary = AccessTools.Field(typeof(MinigameResults), "m_teamSecondaryItemLootTables");
        private static readonly System.Reflection.FieldInfo F_SameTied = AccessTools.Field(typeof(MinigameResults), "m_sameItemsForTiedPlayers");

        private static void Postfix(MinigameResults __instance, int teamIndex, int rewardSlotIndex)
        {
            try
            {
                if (__instance == null || __instance.teams == null || __instance.teamItemIDs == null || __instance.teamPlacements == null) return;
                if (Forge.InjectedIds.Count == 0) return;
                var il = GameManager.ItemList;
                if (il == null || il.enabledItems == null || il.enabledItems.Length == 0) return;
                if (teamIndex < 0 || teamIndex >= __instance.teams.Count || teamIndex >= __instance.teamPlacements.Length) return;

                int teamCount = GameManager.GetActiveGameTeamCount();
                int slot = teamIndex + rewardSlotIndex * teamCount;
                if (slot < 0 || slot >= __instance.teamItemIDs.Length) return;

                var team = __instance.teams[teamIndex];
                var members = team != null ? team.GetTeamMembers() : null;
                var bp = members != null && members.Count > 0 && members[0] != null ? members[0].BoardObject : null;
                byte placement = __instance.teamPlacements[teamIndex];

                var tableField = rewardSlotIndex == 0 ? F_TeamPrimary : F_TeamSecondary;
                var tables = tableField != null ? tableField.GetValue(__instance) as MinigameItemLootTable[] : null;
                bool nativeAwarded = __instance.teamItemIDs[slot] != 255;
                bool nativeTableEmpty = !nativeAwarded && tables != null && placement < tables.Length && tables[placement] != null && !tables[placement].HasValidItems(bp, true);
                if (!nativeAwarded && !nativeTableEmpty) return;

                // P1-05: 对齐单人赛与原生团队赛，尊重 m_sameItemsForTiedPlayers 平局同奖规则
                bool sameTied = F_SameTied != null && (bool)F_SameTied.GetValue(__instance);
                if (sameTied && teamIndex > 0 && placement == __instance.teamPlacements[teamIndex - 1])
                {
                    int prevSlot = (teamIndex - 1) + rewardSlotIndex * teamCount;
                    if (prevSlot >= 0 && prevSlot < __instance.teamItemIDs.Length && __instance.teamItemIDs[prevSlot] != 255)
                    {
                        __instance.teamItemIDs[slot] = __instance.teamItemIDs[prevSlot];
                        return;
                    }
                }

                var picked = il.GetRandomItem(bp, false);
                byte code = Patch_ItemList_GetItemWithID.EncodeForByteReward(picked);
                if (code != 255) __instance.teamItemIDs[slot] = code;
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] 小游戏团队赛发包注入回退: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ItemDetails), "GetIsActive")]
    internal static class Patch_GetIsActive
    {
        private static readonly System.Reflection.FieldInfo F_ItemsEnabledMap = AccessTools.Field(typeof(RulesetGroupItems), "m_itemsEnabledMap");

        private static void Postfix(ItemDetails __instance, ref bool __result)
        {
            if (__instance == null) return;
            if (Forge.IsRuntimeDisabledByHost(__instance.itemID))
            {
                __result = false;
                return;
            }
            if (__result) return;
            if (!Forge.InjectedIds.Contains(__instance.itemID)) return;
            // P1-02: 仅当当前规则集尚未登记该自定义 itemID 时兜底开启；若玩家在规则集中显式设为 false 则尊重用户开关
            try
            {
                var rm = GameManager.RulesetManager;
                var itemsGroup = rm != null && rm.ActiveRuleset != null ? rm.ActiveRuleset.Items : null;
                var map = itemsGroup != null && F_ItemsEnabledMap != null
                    ? F_ItemsEnabledMap.GetValue(itemsGroup) as Dictionary<ulong, bool>
                    : null;
                if (map != null && map.ContainsKey(__instance.itemID)) return;
            }
            catch { }
            __result = true;
        }
    }

    /// <summary>
    /// 神秘图鉴：未获得且从未抽取过的自定义道具在背包里隐藏真实名称与效果描述，保留神秘感！
    /// </summary>
    [HarmonyPatch(typeof(InventoryUI), "OnSelect")]
    internal static class Patch_InventoryUI_OnSelect
    {
        private static readonly System.Reflection.FieldInfo F_CurPlayer = AccessTools.Field(typeof(InventoryUI), "curPlayer");
        private static readonly System.Reflection.FieldInfo F_Title = AccessTools.Field(typeof(InventoryUI), "m_toolTipTitle");
        private static readonly System.Reflection.FieldInfo F_Desc = AccessTools.Field(typeof(InventoryUI), "m_toolTipDescription");

        private static void Postfix(InventoryUI __instance, int itemID)
        {
            try
            {
                if (ItemForgePlugin.Instance == null || !ItemForgePlugin.Instance.MysteryUnowned) return;
                var il = GameManager.ItemList;
                if (il == null || il.enabledItems == null || itemID < 0 || itemID >= il.enabledItems.Length) return;

                var det = il.enabledItems[itemID];
                if (det == null || !Forge.InjectedIds.Contains(det.itemID)) return;

                var bp = F_CurPlayer != null ? F_CurPlayer.GetValue(__instance) as BoardPlayer : null;
                if (bp == null) return;

                byte curCount = bp.GetItemCount((byte)itemID);
                byte everObtained = (bp.ObtainedInventory != null && itemID < bp.ObtainedInventory.Length)
                    ? bp.ObtainedInventory[itemID]
                    : (byte)0;

                if (curCount == 0 && everObtained == 0)
                {
                    var title = F_Title != null ? F_Title.GetValue(__instance) as TMP_Text : null;
                    var desc = F_Desc != null ? F_Desc.GetValue(__instance) as TMP_Text : null;
                    if (title != null) title.text = "???（未解锁神秘道具）";
                    if (desc != null) desc.text = "尚未获得此道具 —— 通过小游戏排名奖励或踩中道具格抽取即可揭晓它的爆笑效果！";
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// 拦截原生 ClickedItem：同时兼容人类玩家交互瞄准 + AI 自动释放，彻底杜绝 byte 截断卡死！
    /// </summary>
    [HarmonyPatch(typeof(GameBoardController), "ClickedItem")]
    internal static class Patch_GameBoardController_ClickedItem
    {
        private static readonly System.Reflection.FieldInfo F_AIItemToUse = AccessTools.Field(typeof(GameBoardController), "AIItemToUse");

        private static bool Prefix(GameBoardController __instance, int itemIndex)
        {
            try
            {
                var cur = __instance != null ? __instance.CurPlayer : null;
                if (cur != null)
                {
                    bool unlimited = ItemForgePlugin.Instance != null && ItemForgePlugin.Instance.IsUnlimitedActive();
                    // X02: 木马触发必须先通过合法可用门禁（禁魔/已用过/非持有不得误炸）
                    if (unlimited || ItemForgePlugin.CanUseOwnedItem(cur, itemIndex))
                    {
                        TrojanEntry trojan;
                        if (!ZP.Net.NetSystem.IsServer)
                        {
                            // P0-03: 客机只做只读探测发给房主，绝不提前弹出本地记录导致收到房主同步包后 TryTrigger 失败死锁在 InventoryOpen
                            if (TrojanItemManager.PeekTrap(cur, itemIndex, out trojan))
                            {
                                if (cur.GamePlayer != null && cur.GamePlayer.IsAI && F_AIItemToUse != null && __instance != null)
                                    F_AIItemToUse.SetValue(__instance, -1);
                                try
                                {
                                    var ui = GameManager.UIController;
                                    if (ui != null && ui.InventoryUI != null) ui.InventoryUI.Hide();
                                }
                                catch { }
                                BoardNavigationHelper.SetCastingLock(cur, true);
                                if (cur.LocalHealth > 0 && cur.PlayerState != BoardPlayerState.Dead && cur.PlayerState != BoardPlayerState.Dying)
                                    cur.SetState(BoardPlayerState.Idle, false);
                                ForgeNetSync.RequestCastFromClient(cur, itemIndex, null, true);
                                ForgeAimSession.StartClientCastFallback(cur, 5.0f);
                                return false;
                            }
                        }
                        else if (TrojanItemManager.TryTrigger(cur, itemIndex, out trojan))
                        {
                            if (cur.GamePlayer != null && cur.GamePlayer.IsAI && F_AIItemToUse != null && __instance != null)
                                F_AIItemToUse.SetValue(__instance, -1);
                            int seed = ForgeRand.NextSeed();
                            bool shouldConsume = ItemForgePlugin.ShouldConsumeCustomItem();
                            ForgeNetSync.BroadcastHostExecution(cur, itemIndex, null, seed, true, shouldConsume);
                            ForgeRand.BeginSeed(seed);
                            try { TrojanItemManager.Detonate(cur, itemIndex, trojan, shouldConsume, true); }
                            finally { ForgeRand.EndSeed(); }
                            return false;
                        }
                    }
                }

                var det = ItemForgePlugin.SafeGetItemDetails(itemIndex);
                if (det == null)
                {
                    if (cur != null)
                    {
                        if (cur.GamePlayer != null && cur.GamePlayer.IsAI && F_AIItemToUse != null && __instance != null)
                            F_AIItemToUse.SetValue(__instance, -1);
                        ForgeAimSession.HideInventoryUIOnly();
                        if (cur.PlayerState == BoardPlayerState.InventoryOpen && ZP.Net.NetSystem.IsConnected && __instance != null && cur.GamePlayer != null &&
                            (cur.GamePlayer.IsLocalPlayer || (cur.GamePlayer.IsAI && ZP.Net.NetSystem.IsServer)))
                            __instance.QueueAction(new ActionSimple(SimpleBoardAction.CloseInventory));
                        else if (cur.LocalHealth > 0 && cur.PlayerState != BoardPlayerState.Dead && cur.PlayerState != BoardPlayerState.Dying)
                            ForgeAimSession.RestoreTurnControlFull(cur);
                    }
                    return false;
                }
                if (!Forge.InjectedIds.Contains(det.itemID)) return true;

                if (cur == null) return false;

                var def = Forge.CachedDefs.FirstOrDefault(d => d != null && d.id == det.itemID);
                if (def == null)
                {
                    if (F_AIItemToUse != null && __instance != null) F_AIItemToUse.SetValue(__instance, -1);
                    if (cur.PlayerState == BoardPlayerState.InventoryOpen && ZP.Net.NetSystem.IsConnected && __instance != null && cur.GamePlayer != null && cur.GamePlayer.IsLocalPlayer)
                        __instance.QueueAction(new ActionSimple(SimpleBoardAction.CloseInventory));
                    else
                        ForgeAimSession.RestoreTurnControlFull(cur);
                    return false;
                }
                if ((ItemForgePlugin.Instance == null || !ItemForgePlugin.Instance.IsUnlimitedActive()) &&
                    !ItemForgePlugin.CanUseOwnedItem(cur, itemIndex))
                {
                    if (cur.GamePlayer != null && cur.GamePlayer.IsAI && F_AIItemToUse != null && __instance != null)
                        F_AIItemToUse.SetValue(__instance, -1);
                    if (cur.PlayerState == BoardPlayerState.InventoryOpen)
                    {
                        bool canQueueClose = ZP.Net.NetSystem.IsConnected && __instance != null && cur.GamePlayer != null &&
                            (cur.GamePlayer.IsLocalPlayer || (cur.GamePlayer.IsAI && ZP.Net.NetSystem.IsServer));
                        if (canQueueClose)
                            __instance.QueueAction(new ActionSimple(SimpleBoardAction.CloseInventory));
                        else
                            ForgeAimSession.RestoreTurnStateOnly(cur);
                    }
                    return false;
                }

                // AI 拿到自定义道具时：使用原生级战术评分选定最优目标，弹横幅播报并切镜头演出！
                if (cur.GamePlayer != null && cur.GamePlayer.IsAI)
                {
                    // D02: 立刻清空 AIItemToUse，防止下帧 GameBoardController.Update 重复点击或卡死在 InventoryOpen
                    if (F_AIItemToUse != null && __instance != null) F_AIItemToUse.SetValue(__instance, -1);
                    if (!ZP.Net.NetSystem.IsServer) return false;
                    var aiPlan = ForgeItem.EvaluateAIUse(cur, def.kind, def.amount, def.secondaryAmount, def.target, def.comboEffects);
                    if (aiPlan == null)
                    {
                        // v1.2 修复：AI 放弃使用道具时标记本轮已跳过道具阶段；联机时派发 CloseInventory 同步退出全房 InventoryOpen(15)
                        ItemForgePlugin.SetHasUsedItem(cur, true);
                        if (ZP.Net.NetSystem.IsConnected && __instance != null && cur.PlayerState == BoardPlayerState.InventoryOpen)
                            __instance.QueueAction(new ActionSimple(SimpleBoardAction.CloseInventory));
                        else
                            ForgeAimSession.RestoreTurnStateOnly(cur);
                        if (cur.AIDelayTimer != null) cur.AIDelayTimer.SetInterval(0.15f, 0.25f, true);
                        return false;
                    }
                    var aiTarget = aiPlan != null ? (aiPlan.player as BoardPlayer) : null;
                    if (aiTarget == cur && def.target != "self") aiTarget = null;
                    string aiName = cur.GamePlayer != null ? cur.GamePlayer.Name : "机器人";
                    NativeAssetVault.ShowBanner(aiName + " 使用了【" + def.name + "】!", LargeTextType.Neutral, 1.8f);
                    int seed = ForgeRand.NextSeed();
                    bool aiShouldConsume = ItemForgePlugin.ShouldConsumeCustomItem();
                    var aiPlanPacket = ForgeDecisionTape.BuildHostPlan(cur, def, itemIndex, aiTarget, seed);
                    ForgeNetSync.BroadcastHostExecPlan(cur, aiPlanPacket);
                    ForgeNetSync.BroadcastHostExecution(cur, itemIndex, aiTarget, seed, false, aiShouldConsume);
                    ForgeAimSession.HideInventoryUIOnly();
                    // 原版 BoardPlayer.EquipItem 规则对齐：AI 使用自定义道具时同样先震掉自身穿戴的战术仙人掌
                    if (cur.CactusScript != null)
                    {
                        try { cur.RemoveCactus(cur.transform.position, 5f); } catch { }
                        TurnStatusManager.RecomputePlayerState(cur);
                    }
                    // P0-02/P0-03: 统一走 Idle + CastingLock，杜绝 AI 施法无 EquippedItem 触发 ActionKillPlayer NRE 或自杀死锁
                    if (aiShouldConsume && cur.inventory != null && itemIndex >= 0 && itemIndex < cur.inventory.Length && cur.inventory[itemIndex] > 0)
                        cur.EditInventory(itemIndex, (byte)(cur.inventory[itemIndex] - 1), true);
                    ItemForgePlugin.SetHasUsedItem(cur, true);
                    BoardNavigationHelper.SetCastingLock(cur, true);
                    if (cur.LocalHealth > 0 && cur.PlayerState != BoardPlayerState.Dead && cur.PlayerState != BoardPlayerState.Dying)
                        cur.SetState(BoardPlayerState.Idle, false);
                    bool isInstantSelf = ForgeAimSession.ModeFor(def) == AimMode.SelfCast;
                    ForgeRand.BeginSeed(seed);
                    ForgeDecisionTape.BeginActivePlan(aiPlanPacket);
                    try
                    {
                        ForgeItem.ExecuteWithExplicitTarget(cur, def, aiTarget);
                    }
                    catch (Exception ex)
                    {
                        ForgeDiagnostics.RecordException("AiClickedItem." + (def.kind ?? "?"), ex);
                        ItemForgePlugin.Log.LogError("[ItemForge] AI 自定义道具执行异常 (" + def.name + "/" + def.kind + "): " + ex);
                    }
                    finally
                    {
                        ForgeDecisionTape.EndActivePlan();
                        ForgeRand.EndSeed();
                    }
                    ItemForgePlugin.RunFX(CoFinishAiItem(cur, isInstantSelf));
                    return false;
                }

                if (!ForgeAimSession.CanLocalControl(cur)) return false;
                ForgeAimSession.Begin(cur, def, itemIndex);
                return false;
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogError("[ItemForge] ClickedItem 拦截异常: " + e);
                return true;
            }
        }

        private static IEnumerator CoFinishAiItem(BoardPlayer ai, bool isInstantSelf)
        {
            int epoch = BoardNavigationHelper.TurnActionEpoch;
            int sessionGen = BoardNavigationHelper.SessionGeneration;
            try
            {
                // v1.2 修复：瞬发/自身类道具（如遥控骰/护盾/加速）仅短等 0.35s，远程/全图类 0.75s，消除原先 1.25s + 1.5s 干等假卡顿感
                yield return new WaitForSecondsRealtime(isInstantSelf ? 0.35f : 0.75f);
                if (sessionGen != BoardNavigationHelper.SessionGeneration) yield break;
                float wait = 0f;
                while (wait < 45f)
                {
                    if (epoch != BoardNavigationHelper.TurnActionEpoch || sessionGen != BoardNavigationHelper.SessionGeneration) yield break;
                    var bWait = GameManager.Board;
                    if (bWait == null || bWait.BoardState != GameBoardState.PlayTurns || bWait.CurPlayer != ai) yield break;
                    bool boardActionBusy = bWait.CurActionType != BoardActionType.NoAction || bWait.QueuedActionsCount > 0;
                    if (!BoardNavigationHelper.IsBusy(ai) && !boardActionBusy) break;
                    wait += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (epoch != BoardNavigationHelper.TurnActionEpoch || sessionGen != BoardNavigationHelper.SessionGeneration) yield break;
                var board = GameManager.Board;
                if (ai != null && board != null && board.CurPlayer == ai)
                {
                    bool isDead = ai.LocalHealth <= 0 || ai.PlayerState == BoardPlayerState.Dead || ai.PlayerState == BoardPlayerState.Dying;
                    if (isDead)
                    {
                        if (ZP.Net.NetSystem.IsServer)
                            ItemForgePlugin.RunFX(ForgeAimSession.CoRecoverDeadTurnOwner(ai, epoch));
                    }
                    else if (BoardNavigationHelper.CanRestoreTurnInput(ai, board, epoch, true))
                    {
                        ForgeAimSession.RestoreTurnStateOnly(ai);
                        // 原生 BoardPlayer.SetState(GetTurnInput) 会硬重置 AIDelayTimer 为 0.5~1.5s，这里收紧到 0.15~0.30s 让 AI 用完道具利落掷骰
                        if (ai.AIDelayTimer != null) ai.AIDelayTimer.SetInterval(0.15f, 0.30f, true);
                    }
                }
            }
            finally
            {
                if (sessionGen == BoardNavigationHelper.SessionGeneration)
                    BoardNavigationHelper.SetCastingLock(ai, false);
            }
        }
    }

    /// <summary>
    /// R04: 修复原生 SpawnNewWeaponGoal 把 itemID 强转 (byte) 截断导致武器库二次刷新自定义神装变 null 的底层缺陷
    /// </summary>
    [HarmonyPatch(typeof(GameBoardController), "SpawnNewWeaponGoal", new Type[] { typeof(int) })]
    internal static class Patch_GameBoardController_SpawnNewWeaponGoal
    {
        private static readonly System.Reflection.MethodInfo M_GetGoalSpawnNodeIndex =
            AccessTools.Method(typeof(GameBoardController), "GetGoalSpawnNodeIndex", new Type[] { typeof(bool) });

        private static bool Prefix(GameBoardController __instance, int index)
        {
            try
            {
                if (__instance == null || Forge.InjectedIds.Count == 0 || M_GetGoalSpawnNodeIndex == null) return true;
                var il = GameManager.ItemList;
                if (il == null) return true;
                var picked = il.GetRandomItem(__instance.CurPlayer, true);
                if (picked == null) return true;
                short nodeIdx = (short)M_GetGoalSpawnNodeIndex.Invoke(__instance, new object[] { true });
                __instance.QueueAction(new ActionSpawnWeapon((byte)index, picked.itemID, nodeIdx));
                return false;
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] SpawnNewWeaponGoal 补丁回退: " + e.Message);
                return true;
            }
        }
    }

    /// <summary>
    /// 拦截因 ItemForge 道具触发的宝箱/买地/创意工坊交互结束，避免原生 EndInteractionSession 误派发 ActionMovePlayer(0) 导致跳过本轮掷骰！
    /// </summary>
    [HarmonyPatch(typeof(GameBoardController), "EndInteractionSession")]
    internal static class Patch_GameBoardController_EndInteractionSession
    {
        private static bool Prefix(GameBoardController __instance)
        {
            if (!BoardNavigationHelper.IsForgeInteractionActive) return true;
            try
            {
                var cur = __instance != null ? __instance.CurPlayer : null;
                if (cur != null)
                {
                    // 关键修复：原版弹窗结束依赖 EndInteractionSession 出栈；拦截返回 false 前必须安全弹出交互栈，否则 IsInInteractionSession 永远为 true 卡满 35 秒！
                    try
                    {
                        int guard = 0;
                        while (cur.IsInInteractionSession && guard < 4)
                        {
                            guard++;
                            cur.FinishCurrentInteraction();
                        }
                    }
                    catch { }
                    cur.SetState(BoardPlayerState.CompletedInteraction, true);
                    if (cur.GoalScore >= GameManager.WinningRelics)
                    {
                        var m = AccessTools.Method(typeof(GameBoardController), "CheckPlayersForWinningTrophyAmount");
                        if (m != null) m.Invoke(__instance, null);
                    }
                }
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] EndInteractionSession hook: " + e.Message); }
            return false;
        }
    }

    [HarmonyPatch(typeof(GameBoardController), "EndTurn")]
    internal static class Patch_GameBoardController_EndTurn
    {
        private static readonly System.Reflection.FieldInfo F_CurPlayerIndex = AccessTools.Field(typeof(GameBoardController), "curPlayerIndex");

        private static bool Prefix(GameBoardController __instance, out BoardPlayer __state)
        {
            __state = __instance != null ? __instance.CurPlayer : null;
            try
            {
                if (!BoardModesManager.TryHandleBeforeEndTurn(__instance))
                    return false;
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] EndTurn BoardModes hook: " + e.Message);
            }
            return true;
        }

        private static void Postfix(GameBoardController __instance, BoardPlayer __state)
        {
            try
            {
                // 若 Prefix 暂停了 EndTurn 等待大富翁/黑市选择，CurPlayer 仍非空，跳过 extra_turn 结算直至真正结束回合
                if (__instance == null || __state == null || __instance.CurPlayer != null) return;
                // X08: 联机下仅房主（NetSystem.IsServer）权威推进 curPlayerIndex，避免客机本地漂移
                if (!ZP.Net.NetSystem.IsServer) return;
                if (TurnStatusManager.TryConsumeExtraTurn(__state) && F_CurPlayerIndex != null)
                {
                    int idx = (int)F_CurPlayerIndex.GetValue(__instance);
                    if (idx > 0) F_CurPlayerIndex.SetValue(__instance, idx - 1);
                    ForgeNetSync.BroadcastExtraTurnConsume(__state);
                    string pName = __state.GamePlayer != null ? __state.GamePlayer.Name : "玩家";
                    NativeAssetVault.EnsureHarvested();
                    NativeAssetVault.PlayClip(NativeAssetVault.RocketClip, __state.MidPoint, 1.3f, 0.9f);
                    NativeAssetVault.ShowBanner("时间管理大师! " + pName + " 触发再动一回合!", LargeTextType.Neutral, 2.2f);
                    NativeAssetVault.PopWorldText(__state, "再动一回合!!", WorldTextType.GiveGold, 2.1f);
                }
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] EndTurn extra_turn hook: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(GameBoardController), "ShowMinigameResults")]
    internal static class Patch_GameBoardController_ShowMinigameResults
    {
        private static void Postfix()
        {
            // X01: 此时棋盘尚未重新激活，仅快照排名，待 EnableBoard 淡入后再演出结算
            try { MinigameWagerManager.CaptureResultsAtShowScreen(); }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] ShowMinigameResults hook: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(GameBoardController), "DisableBoard", new Type[] { typeof(bool) })]
    internal static class Patch_GameBoardController_DisableBoard
    {
        private static void Postfix(GameBoardController __instance, bool enablePlayers)
        {
            try
            {
                // 切入小游戏/颁奖台时同步隐藏全部自定义棋盘世界 3D 物件与瞬态特效、截断自定义音效与横幅、复位异步协程与弹窗
                ChaosVisuals.SetBoardWorldVisible(false);
                ChaosVisuals.StopAllCustomSfx();
                NativeAssetVault.ClearBannerQueue();
                BoardNavigationHelper.ResetAsyncState();
                BoardCameraDirector.Reset();
                ForgeAimSession.Cancel(false);
                ExactDiceSession.Close();
                BoardModesManager.ClosePrompt();
                if (TurnControlState.ShouldSuspendPlayerStatusVisuals(enablePlayers))
                    TurnStatusManager.SuspendPlayerStatusVisuals(__instance);
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] DisableBoard hook: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(GameBoardController), "EnableBoard")]
    internal static class Patch_GameBoardController_EnableBoard
    {
        private static void Postfix()
        {
            try
            {
                // X12: 切小游戏回棋盘时强制复位异步状态与临时交互锁，防跨场残留卡死
                BoardNavigationHelper.ResetAsyncState();
                ForgeAimSession.Cancel(false);
                ExactDiceSession.Close();
                BoardModesManager.ClosePrompt();
                ChaosVisuals.SetBoardWorldVisible(true);
                // 切小游戏回棋盘后统一恢复挂件并重算全员隐身/变鸡/体型，防止 OnDisable(Ragdolling) 或原生恢复打开被隐藏的人形渲染器
                var curBoard = GameManager.Board;
                if (curBoard != null && curBoard.BoardPlayers != null)
                {
                    TurnStatusManager.ResumePlayerStatusVisuals(curBoard);
                    for (int pi = 0; pi < curBoard.BoardPlayers.Count; pi++)
                        if (curBoard.BoardPlayers[pi] != null)
                            TurnStatusManager.RecomputePlayerState(curBoard.BoardPlayers[pi]);
                }
                // X01: 棋盘与角色已真正 SetActive(true)，延迟淡入后执行小游戏赌约结算与 3D 演出
                MinigameWagerManager.OnBoardEnabled();
                ForgeNetSync.BroadcastHandshakeIfNeeded(GameManager.Board, true);
                if (!ZP.Net.NetSystem.IsServer && GameManager.Board != null)
                    ForgeNetSync.RequestCompanionState(GameManager.Board);
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] EnableBoard hook: " + e.Message); }
        }
    }

    /// <summary>
    /// 根治 move_goal（移走宝箱）在全地图（含创意工坊）永久卡死：
    /// 原生 ActionSpawnGoal Step 5 末尾无条件派发 SimpleBoardAction.FinishedPlacingChest，
    /// DoActionSimple 对该分支直接调用 CurPlayer.FinishCurrentInteraction() -> m_interactionSessionStack.Pop()，
    /// 道具在摇骰前施放时交互栈为空，抛出 InvalidOperationException 被 try/catch 吞掉且跳过 FinishCurrentAction()，导致动作队列永久锁死！
    /// 当不在交互会话中时直接结束当前动作并安全放行，正常买宝箱(TrophyInteraction)走原生路径不受影响。
    /// </summary>
    [HarmonyPatch(typeof(GameBoardController), "DoActionSimple", new Type[] { typeof(SimpleBoardAction) })]
    internal static class Patch_GameBoardController_DoActionSimple
    {
        private static readonly System.Reflection.MethodInfo M_FinishCurrentAction = AccessTools.Method(typeof(GameBoardController), "FinishCurrentAction");

        private static bool Prefix(GameBoardController __instance, SimpleBoardAction action)
        {
            try
            {
                if (action == SimpleBoardAction.FinishedPlacingChest)
                {
                    var cur = __instance != null ? __instance.CurPlayer : null;
                    bool shouldRunNative = TurnControlState.ShouldRunFinishedPlacingChestFinishInteraction(
                        cur != null,
                        cur != null && cur.IsInInteractionSession
                    );
                    if (!shouldRunNative)
                    {
                        if (__instance != null && M_FinishCurrentAction != null)
                            M_FinishCurrentAction.Invoke(__instance, null);
                        if (cur != null && cur.PlayerState == BoardPlayerState.GetTurnInput &&
                            cur.GamePlayer != null && cur.GamePlayer.IsLocalPlayer && !cur.GamePlayer.IsAI)
                        {
                            var ui = GameManager.UIController;
                            if (ui != null) ui.ShowBoardControls();
                        }
                        ForgeDiagnostics.Record("FinishChestGuard", "Completed FinishedPlacingChest outside interaction session (prevented empty-stack deadlock)");
                        return false;
                    }
                }
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] DoActionSimple guard: " + e.Message); }
            return true;
        }
    }

    /// <summary>底层双保险：保护 BoardPlayer.FinishCurrentInteraction() 永不对空交互栈执行 Pop() 抛异常卡死动作队列</summary>
    [HarmonyPatch(typeof(BoardPlayer), "FinishCurrentInteraction")]
    internal static class Patch_BoardPlayer_FinishCurrentInteraction
    {
        private static bool Prefix(BoardPlayer __instance)
        {
            if (__instance == null || !__instance.IsInInteractionSession)
            {
                ForgeDiagnostics.Record("FinishInteractionGuard", "Skipped FinishCurrentInteraction on empty interaction stack");
                return false;
            }
            return true;
        }
    }

    // ============================ 跨读档伴生存档系统 (v5.0.3 · 与官方 TurnSave 同步) ============================
    internal class StatusSaveRecord
    {
        public short playerGlobalId;
        public string type;
        public int remainingTurns;
        public int power;
        public short sourceGlobalId;
    }

    internal class MineSaveRecord
    {
        public int nodeId;
        public short ownerGlobalId;
        public int damage;
        public bool armedForOwner;
    }

    internal class TollSaveRecord
    {
        public int nodeId;
        public short ownerGlobalId;
        public int fee;
        public int remainingTurns;
    }

    internal class TrojanSaveRecord
    {
        public short victimGlobalId;
        public int slotIndex;
        public short ownerGlobalId;
        public string ownerName;
        public int damage;
        public int keyDrop;
    }

    internal class CompanionTurnSnapshot
    {
        public int format = 1;
        public int protocolVersion = ForgeNetSync.PROTOCOL_VERSION;
        public string saveKey = "";
        public string savedAtUtc = "";
        public int wagerBonus;
        public int wagerPenalty;
        public int wagerStacks;
        public List<StatusSaveRecord> statuses = new List<StatusSaveRecord>();
        public List<MineSaveRecord> mines = new List<MineSaveRecord>();
        public List<TollSaveRecord> tollGates = new List<TollSaveRecord>();
        public List<TrojanSaveRecord> trojans = new List<TrojanSaveRecord>();
        public List<LandlordTileRecord> landlordTiles = new List<LandlordTileRecord>();
        public RoamingShopSaveRecord roamingShop = null;
    }

    internal class CompanionSaveStore
    {
        public int format = 1;
        public List<CompanionTurnSnapshot> entries = new List<CompanionTurnSnapshot>();
    }

    internal static class ForgeCompanionSave
    {
        private const int MAX_STORED_SAVES = 24;

        private static string BuildSaveKey(TurnSave ts)
        {
            if (ts == null) return null;
            return (ts.SaveTime ?? "") + "|" + ts.CurrentTurnNumber;
        }

        internal static CompanionTurnSnapshot CaptureSnapshot(string key)
        {
            return new CompanionTurnSnapshot
            {
                format = 1,
                protocolVersion = ForgeNetSync.PROTOCOL_VERSION,
                saveKey = key ?? "",
                savedAtUtc = DateTime.UtcNow.ToString("o"),
                wagerBonus = MinigameWagerManager.WinnerBonus,
                wagerPenalty = MinigameWagerManager.LoserPenalty,
                wagerStacks = MinigameWagerManager.Stacks,
                statuses = TurnStatusManager.ExportStatuses(),
                mines = BoardMineManager.ExportMines(),
                tollGates = BoardMineManager.ExportTollGates(),
                trojans = TrojanItemManager.ExportTraps(),
                landlordTiles = BoardModesManager.ExportLandlordTiles(),
                roamingShop = BoardModesManager.ExportRoamingShop(),
            };
        }

        private static CompanionSaveStore ReadStore()
        {
            try
            {
                if (!File.Exists(ForgePaths.TurnSavesJson)) return new CompanionSaveStore();
                var store = JsonConvert.DeserializeObject<CompanionSaveStore>(File.ReadAllText(ForgePaths.TurnSavesJson));
                if (store == null || store.entries == null) return new CompanionSaveStore();
                return store;
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 读取伴生存档失败，将重建: " + e.Message);
                return new CompanionSaveStore();
            }
        }

        private static void WriteStoreAtomic(CompanionSaveStore store)
        {
            string target = ForgePaths.TurnSavesJson;
            string tmp = target + ".tmp";
            string json = JsonConvert.SerializeObject(store, Formatting.Indented);
            File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));
            if (File.Exists(target)) File.Replace(tmp, target, null);
            else File.Move(tmp, target);
        }

        internal static void SaveForCurrentTurn(GameBoardController board, bool writeToDisk)
        {
            // P1-07: 纯小游戏模式不写入棋盘伴生存档，防脏数据污染
            if (!writeToDisk || board == null || !ZP.Net.NetSystem.IsServer || GameManager.partyGameMode != PartyGameMode.BoardGame) return;
            try
            {
                var gs = GameManager.CurGameSave;
                if (gs == null || gs.TurnSaves == null || gs.TurnSaves.Count == 0) return;
                var latest = gs.TurnSaves[gs.TurnSaves.Count - 1];
                string key = BuildSaveKey(latest);
                if (string.IsNullOrEmpty(key)) return;

                var snap = CaptureSnapshot(key);
                var store = ReadStore();
                store.entries.RemoveAll(e => e == null || e.saveKey == key);
                store.entries.Add(snap);
                while (store.entries.Count > MAX_STORED_SAVES) store.entries.RemoveAt(0);
                WriteStoreAtomic(store);
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 写入伴生存档失败: " + e.Message);
            }
        }

        internal static void LoadForCurrentTurn(GameBoardController board)
        {
            if (board == null || !ZP.Net.NetSystem.IsServer) return;
            try
            {
                string key = BuildSaveKey(GameManager.TurnSaveToLoad);
                if (string.IsNullOrEmpty(key)) return;
                var store = ReadStore();
                var snap = store.entries.LastOrDefault(e => e != null && e.saveKey == key);
                if (snap == null) return;
                ItemForgePlugin.RunFX(CoApplyAndBroadcast(board, snap));
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 读取伴生存档恢复失败: " + e.Message);
            }
        }

        internal static void BroadcastCurrentStateToClients(GameBoardController board)
        {
            if (board == null || !ZP.Net.NetSystem.IsServer) return;
            try
            {
                var snap = CaptureSnapshot("sync_" + board.CurTurnNum);
                string json = JsonConvert.SerializeObject(snap);
                ForgeNetSync.BroadcastCompanionState(board, json);
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 响应客机伴生存档拉取失败: " + e.Message);
            }
        }

        private static IEnumerator CoApplyAndBroadcast(GameBoardController board, CompanionTurnSnapshot snap)
        {
            yield return new WaitForSecondsRealtime(0.45f);
            if (board == null || snap == null) yield break;
            ApplySnapshot(board, snap);
            try
            {
                string json = JsonConvert.SerializeObject(snap);
                ForgeNetSync.BroadcastCompanionState(board, json);
                ForgeNetSync.BroadcastHandshakeIfNeeded(board, true);
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 广播伴生存档失败: " + e.Message);
            }
        }

        internal static void ApplySnapshotJson(GameBoardController board, string json)
        {
            if (board == null || string.IsNullOrEmpty(json)) return;
            try
            {
                var snap = JsonConvert.DeserializeObject<CompanionTurnSnapshot>(json);
                if (snap != null) ApplySnapshot(board, snap);
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 解析客机伴生存档失败: " + e.Message);
            }
        }

        internal static void ApplySnapshot(GameBoardController board, CompanionTurnSnapshot snap)
        {
            if (board == null || snap == null) return;
            BoardMineManager.RestoreFromSave(board, snap.mines, snap.tollGates);
            TrojanItemManager.RestoreFromSave(snap.trojans);
            MinigameWagerManager.RestoreFromSave(snap.wagerBonus, snap.wagerPenalty, snap.wagerStacks);
            TurnStatusManager.RestoreFromSave(board, snap.statuses);
            BoardModesManager.RestoreFromSave(board, snap.landlordTiles, snap.roamingShop);
            int total = (snap.statuses != null ? snap.statuses.Count : 0)
                      + (snap.mines != null ? snap.mines.Count : 0)
                      + (snap.tollGates != null ? snap.tollGates.Count : 0)
                      + (snap.trojans != null ? snap.trojans.Count : 0)
                      + (snap.landlordTiles != null ? snap.landlordTiles.Count : 0)
                      + (snap.roamingShop != null ? 1 : 0)
                      + (snap.wagerStacks > 0 ? 1 : 0);
            if (total > 0)
            {
                ItemForgePlugin.Log.LogInfo("[ItemForge] 已随官方 TurnSave 恢复 " + total + " 项 Mod 伴生状态 (key=" + snap.saveKey + ")");
            }
        }
    }

    /// <summary>v5.0.3: 挂钩官方回合写盘，自动保存地雷/收费站/木马/状态/生死赌约伴生快照</summary>
    [HarmonyPatch(typeof(GameBoardController), "Save", new Type[] { typeof(bool) })]
    internal static class Patch_GameBoardController_Save
    {
        private static void Postfix(GameBoardController __instance, bool writeToDisk)
        {
            try { ForgeCompanionSave.SaveForCurrentTurn(__instance, writeToDisk); }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] Save hook: " + e.Message); }
        }
    }

    /// <summary>v5.0.3: 挂钩官方读档，自动恢复 Mod 伴生状态并向联机客机同步</summary>
    [HarmonyPatch(typeof(GameBoardController), "Load")]
    internal static class Patch_GameBoardController_Load
    {
        private static void Postfix(GameBoardController __instance)
        {
            try { ForgeCompanionSave.LoadForCurrentTurn(__instance); }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] Load hook: " + e.Message); }
        }
    }

    /// <summary>P0-7: 客机中途断线重连完成 LoadBoardToRejoinGame 后立即重置本地锁并主动向房主拉取握手/配置/扩展玩法与伴生状态全量快照</summary>
    [HarmonyPatch(typeof(GameBoardController), "LoadBoardToRejoinGame", new Type[] { typeof(GameSave) })]
    internal static class Patch_GameBoardController_LoadBoardToRejoinGame
    {
        private static void Postfix(GameBoardController __instance, GameSave save)
        {
            try
            {
                BoardNavigationHelper.ResetAsyncState();
                ForgeAimSession.Cancel(false);
                ExactDiceSession.Close();
                if (!ZP.Net.NetSystem.IsServer && __instance != null)
                {
                    ForgeDiagnostics.Record("Reconnect", "Guest finished LoadBoardToRejoinGame, scheduling full companion state request");
                    ItemForgePlugin.RunFX(CoRequestSyncAfterRejoin(__instance));
                }
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] LoadBoardToRejoinGame hook: " + e.Message); }
        }

        private static IEnumerator CoRequestSyncAfterRejoin(GameBoardController board)
        {
            yield return new WaitForSecondsRealtime(0.45f);
            if (board == null || ZP.Net.NetSystem.IsServer) yield break;
            ForgeNetSync.RequestCompanionState(board);
        }
    }

    /// <summary>P0-7: 房主收到客机重连就绪回执后，立即强制补发握手、内存态道具配表、大富翁/黑市配置与伴生状态快照</summary>
    [HarmonyPatch(typeof(GameBoardController), "RPCNotifyHostOfSuccessfulReconnect", new Type[] { typeof(ZP.Net.NetPlayer) })]
    internal static class Patch_GameBoardController_RPCNotifyHostOfSuccessfulReconnect
    {
        private static void Postfix(GameBoardController __instance, ZP.Net.NetPlayer sender)
        {
            try
            {
                if (!ZP.Net.NetSystem.IsServer || __instance == null) return;
                ForgeDiagnostics.Record("Reconnect", "Host received RPCNotifyHostOfSuccessfulReconnect, scheduling authoritative sync broadcast");
                ItemForgePlugin.RunFX(CoBroadcastAfterClientRejoin(__instance));
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] RPCNotifyHostOfSuccessfulReconnect hook: " + e.Message); }
        }

        private static IEnumerator CoBroadcastAfterClientRejoin(GameBoardController board)
        {
            yield return new WaitForSecondsRealtime(0.35f);
            if (board == null || !ZP.Net.NetSystem.IsServer) yield break;
            ForgeNetSync.BroadcastHandshakeIfNeeded(board, true);
            ForgeCompanionSave.BroadcastCurrentStateToClients(board);
        }
    }

    /// <summary>S02: 整局结算(FinishGame)时彻底清理所有自定义状态/地雷/收费站/木马/赌约，杜绝跨局残留</summary>
    [HarmonyPatch(typeof(GameBoardController), "FinishGame")]
    internal static class Patch_GameBoardController_FinishGame
    {
        private static void Postfix()
        {
            try
            {
                TurnStatusManager.ResetEntireMatch();
                BoardNavigationHelper.ResetAsyncState();
                ForgeAimSession.CancelClientCastFallback();
                if (ItemForgePlugin.Instance != null) ItemForgePlugin.Instance.EndSandboxSession(false);
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] FinishGame hook: " + e.Message); }
        }
    }

    /// <summary>S02: 棋盘控制器销毁(中途退房/返大厅/开新局)时彻底清空所有跨局静态状态</summary>
    [HarmonyPatch(typeof(GameBoardController), "OnDestroy")]
    internal static class Patch_GameBoardController_OnDestroy
    {
        private static void Postfix()
        {
            try
            {
                TurnStatusManager.ResetEntireMatch();
                BoardNavigationHelper.ResetAsyncState();
                ForgeAimSession.CancelClientCastFallback();
                if (ItemForgePlugin.Instance != null) ItemForgePlugin.Instance.EndSandboxSession(false);
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] OnDestroy hook: " + e.Message); }
        }
    }

    /// <summary>P0-09: 拦截魔数事件类型 0xF09E，通过原生 RPCRelayEventWithData 完成联机客机施法请求与房主广播</summary>
    [HarmonyPatch(typeof(GameBoardController), "RPCRelayEventWithData")]
    internal static class Patch_GameBoardController_RPCRelayEventWithData
    {
        private static bool Prefix(GameBoardController __instance, ZP.Net.NetPlayer sender, ushort eventType, byte[] data)
        {
            return !ForgeNetSync.TryHandleRelayPacket(__instance, sender, eventType, data);
        }
    }

    /// <summary>P0-01: 自定义高空火箭/飞天摔/倒车协程期间屏蔽原生 BoardPlayer.Update 的 MoveArc 残值瞬移与次帧切 Idle</summary>
    [HarmonyPatch(typeof(BoardPlayer), "Update")]
    internal static class Patch_BoardPlayer_Update
    {
        private static bool Prefix(BoardPlayer __instance)
        {
            if (__instance != null && __instance.PlayerState == BoardPlayerState.MoveArc && BoardNavigationHelper.IsCustomFlight(__instance))
                return false;
            return true;
        }
    }

    /// <summary>P0-02: 玩家复活前兜底修正异常 preKillState（绝不允许摇骰前当前回合玩家在墓地复活回 Idle/InventoryOpen/ItemUsing 导致无骰子且不倒计时）</summary>
    [HarmonyPatch(typeof(BoardPlayer), "RevivePlayer")]
    internal static class Patch_BoardPlayer_RevivePlayer
    {
        private static readonly System.Reflection.FieldInfo F_PreKillState = AccessTools.Field(typeof(BoardPlayer), "preKillState");

        private static void Prefix(BoardPlayer __instance)
        {
            try
            {
                if (__instance == null || F_PreKillState == null) return;
                var prev = (BoardPlayerState)F_PreKillState.GetValue(__instance);
                var board = GameManager.Board;
                int curEpoch = BoardNavigationHelper.TurnActionEpoch;
                bool isCurTurnPreRoll = board != null &&
                    board.BoardState == GameBoardState.PlayTurns &&
                    board.CurPlayer == __instance &&
                    !BoardNavigationHelper.HasHitDiceInEpoch(curEpoch) &&
                    __instance.MoveStepsRemaining <= 0 &&
                    !__instance.IsInInteractionSession &&
                    !TurnStatusManager.IsCurrentTurnSkipped(curEpoch);

                if (prev == BoardPlayerState.ItemUsing ||
                    prev == BoardPlayerState.ItemEquipped ||
                    prev == BoardPlayerState.InventoryOpen)
                {
                    var safe = isCurTurnPreRoll ? BoardPlayerState.GetTurnInput : BoardPlayerState.Idle;
                    F_PreKillState.SetValue(__instance, safe);
                    ForgeDiagnostics.Record("ReviveFix", "fixed preKillState " + prev + " -> " + safe + " player=" + (__instance.GamePlayer != null ? __instance.GamePlayer.Name : "player"));
                }
                else if (isCurTurnPreRoll &&
                         (prev == BoardPlayerState.Idle ||
                          prev == BoardPlayerState.Ragdolling ||
                          prev == BoardPlayerState.MoveArc ||
                          prev == BoardPlayerState.MoveJump ||
                          prev == BoardPlayerState.MoveTeleport ||
                          prev == BoardPlayerState.MoveOffset ||
                          prev == BoardPlayerState.CompletedInteraction ||
                          prev == BoardPlayerState.ViewingMap))
                {
                    F_PreKillState.SetValue(__instance, BoardPlayerState.GetTurnInput);
                    ForgeDiagnostics.Record("ReviveFix", "fixed pre-roll CurPlayer preKillState " + prev + " -> GetTurnInput player=" + (__instance.GamePlayer != null ? __instance.GamePlayer.Name : "player"));
                }
            }
            catch { }
        }
    }

    /// <summary>追踪原生墓地复活协程完整周期，杜绝 StartRespawn 超过 5.0s 或中途 Idle 空窗引发的 Step 5 漏摇骰/无倒计时死锁</summary>
    [HarmonyPatch(typeof(BoardPlayer), "StartRespawn")]
    internal static class Patch_BoardPlayer_StartRespawn
    {
        private static void Postfix(BoardPlayer __instance, ref IEnumerator __result)
        {
            try
            {
                if (__instance != null && __result != null)
                    __result = BoardNavigationHelper.WrapStartRespawn(__instance, __result);
            }
            catch { }
        }
    }

    /// <summary>X02: 拦截 AI 与原生 Item.Use 路径，确保 AI 点到木马山寨道具同样原地炸脸</summary>
    [HarmonyPatch(typeof(Item), "Use")]
    internal static class Patch_Item_Use
    {
        private static readonly System.Reflection.FieldInfo F_Player = AccessTools.Field(typeof(Item), "player");

        private static bool Prefix(Item __instance)
        {
            try
            {
                if (__instance == null || __instance.details == null) return true;
                var gp = F_Player != null ? F_Player.GetValue(__instance) as GamePlayer : null;
                var bp = gp != null ? gp.BoardObject : null;
                if (bp == null) return true;
                int slotIdx = __instance.details.itemIndex;
                TrojanEntry trojan;
                if (TrojanItemManager.TryTrigger(bp, slotIdx, out trojan))
                {
                    // 木马假货绝不继承伪装原版道具的 skipTurnAfterUse（如传送门/互换），防止 FinishUsingItem 强行 EndTurn 撞毁墓地复活！
                    __instance.skipTurnAfterUse = false;
                    TrojanItemManager.Detonate(bp, slotIdx, trojan, false, false);
                    var finish = AccessTools.Method(typeof(Item), "Finish", new Type[] { typeof(bool) });
                    if (finish != null) finish.Invoke(__instance, new object[] { true });
                    return false;
                }
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] Item.Use trojan hook: " + e.Message); }
            return true;
        }
    }

    [HarmonyPatch(typeof(BoardPlayer), "StartTurn")]
    internal static class Patch_BoardPlayer_StartTurn
    {
        private static void Postfix(BoardPlayer __instance)
        {
            try { TurnStatusManager.OnPlayerStartTurn(__instance); }
            catch (Exception e) { ItemForgePlugin.Log.LogError("[ItemForge] StartTurn hook: " + e); }
        }
    }

    /// <summary>
    /// 联机全房拍骰状态纠偏护栏：原生 ActionHitDice 必在 ActionMovePlayer 前 1 秒全房同步执行；
    /// 若某端因取消瞄准/动画帧率差/网络抖动仍残留 InventoryOpen(15)/ItemEquipped(7)/Idle(0)，立即纠偏为 GetTurnInput(1)，
    /// 彻底杜绝“当事人视角正常动了，其他人机器上跳过 Move() 看着卡住不动”的联机失步！
    /// </summary>
    [HarmonyPatch(typeof(BoardPlayer), "HitDice")]
    internal static class Patch_BoardPlayer_HitDice
    {
        private static readonly System.Reflection.FieldInfo F_CurrentAction = AccessTools.Field(typeof(GameBoardController), "currentAction");
        private static readonly System.Reflection.FieldInfo F_HitDiceRollNumber = AccessTools.Field(typeof(ActionHitDice), "roll_number");

        private static void Prefix(BoardPlayer __instance, ref int rolled_number)
        {
            try
            {
                if (__instance == null) return;
                var board = GameManager.Board;
                if (board == null || board.BoardState != GameBoardState.PlayTurns || board.CurPlayer != __instance) return;
                if (__instance.LocalHealth <= 0 || __instance.PlayerState == BoardPlayerState.Dead || __instance.PlayerState == BoardPlayerState.Dying) return;
                if (TurnStatusManager.IsCurrentTurnSkipped(BoardNavigationHelper.TurnActionEpoch)) return;

                BoardNavigationHelper.MarkHitDiceInCurrentEpoch();
                if (ExactDiceSession.Active && ExactDiceSession.Owner == __instance) ExactDiceSession.Close();
                if (ForgeAimSession.Active && ForgeAimSession.Owner == __instance) ForgeAimSession.Cancel(false);
                // 取消尚未到期的道具收尾协程，防止拍骰进入 Moving/WaitingIntersection 后被延迟回调拖回 GetTurnInput
                ForgeAimSession.CancelClientCastFallback();

                // 兼容原版 TwitchMapEvent 囚禁脱困判定（Step 1 直接读 ActionHitDice.RollNumber > 4，若不提前改写会导致遥控骰失效）
                if (__instance.TwitchMapEvent)
                {
                    int locked;
                    if (TurnStatusManager.TryConsumeExactDiceForTwitch(__instance, out locked))
                    {
                        rolled_number = locked;
                        var ahd = F_CurrentAction != null ? F_CurrentAction.GetValue(board) as ActionHitDice : null;
                        if (ahd != null && F_HitDiceRollNumber != null)
                            F_HitDiceRollNumber.SetValue(ahd, (byte)Mathf.Clamp(locked, 1, 255));
                        NativeAssetVault.PopWorldText(__instance, "遥控骰脱困 -> " + locked + "!", WorldTextType.GiveGold, 2.0f);
                    }
                }

                var st = __instance.PlayerState;
                if (st == BoardPlayerState.InventoryOpen || st == BoardPlayerState.ItemEquipped ||
                    st == BoardPlayerState.Idle || st == BoardPlayerState.ViewingMap || st == BoardPlayerState.ItemUsing)
                {
                    ForgeDiagnostics.Record(
                        "HitDiceStateHeal",
                        "player=" + (__instance.GamePlayer != null ? __instance.GamePlayer.Name : "player")
                        + " healed " + st + " -> GetTurnInput before roll=" + rolled_number
                    );
                    BoardNavigationHelper.SetCastingLock(__instance, false);
                    try
                    {
                        var ui = GameManager.UIController;
                        if (ui != null && ui.InventoryUI != null) ui.InventoryUI.Hide();
                    }
                    catch { }
                    __instance.SetState(BoardPlayerState.GetTurnInput, false);
                }
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] HitDice state heal hook: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(BoardPlayer), "Move")]
    internal static class Patch_BoardPlayer_Move
    {
        private static bool Prefix(BoardPlayer __instance, ref int steps)
        {
            try
            {
                // F04: 原生交互结束时 EndInteractionSession 会派发 Move(0) 或在 CompletedInteraction 下续走剩余步数，
                // 严禁把 Move(0) 改成 1 步或二次触发步数修改/倒车魔咒！仅在 GetTurnInput 首次摇骰且 steps > 0 时生效。
                if (steps <= 0 || __instance == null || __instance.PlayerState != BoardPlayerState.GetTurnInput) return true;
                // S05: 仅在正常回合移动阶段生效，不干扰定序骰等其他棋盘状态
                var board = GameManager.Board;
                if (board != null && board.BoardState != GameBoardState.PlayTurns) return true;

                int rawSteps = steps;
                int curNodeId = __instance.CurrentNode != null ? __instance.CurrentNode.NodeID : 0;
                // 确定性播种：确保房主与所有客机在 extreme_dice / tornado 等随机改步状态上产出完全一致的步数，彻底杜绝联机岔路步数失步与死锁
                int moveSeed = ((board != null ? board.CurTurnNum : 0) * 73856093) ^
                    (TurnStatusManager.KeyOf(__instance) * 19349663) ^
                    (curNodeId * 83492791) ^
                    (rawSteps * 265443576);
                if (moveSeed == 0) moveSeed = 9187;
                ForgeRand.BeginSeed(moveSeed);
                try { steps = TurnStatusManager.ModifyMoveSteps(__instance, steps); }
                finally { ForgeRand.EndSeed(); }

                if (steps != rawSteps)
                {
                    ForgeDiagnostics.Record(
                        "MoveMod",
                        "player=" + (__instance.GamePlayer != null ? __instance.GamePlayer.Name : "player")
                        + " raw=" + rawSteps + " -> mod=" + steps
                        + " node=" + curNodeId
                        + " seed=" + moveSeed
                    );
                }

                int dropKeys;
                if (TurnStatusManager.HasReverseMove(__instance, out dropKeys) && __instance.CurrentNode != null)
                {
                    var back = BoardNavigationHelper.GetWalkableBackNodes(__instance.CurrentNode);
                    if (back.Count > 0)
                    {
                        int revSeed = ((board != null ? board.CurTurnNum : 0) * 73856093) ^
                            (TurnStatusManager.KeyOf(__instance) * 19349663) ^
                            (__instance.CurrentNode.NodeID * 83492791) ^
                            (steps * 265443576);
                        if (revSeed == 0) revSeed = 9187;
                        ItemForgePlugin.RunFX(ForgeItem.CoReverseWalk(__instance, Mathf.Max(1, steps), dropKeys, revSeed));
                        return false;
                    }
                }
            }
            catch (Exception e) { ItemForgePlugin.Log.LogError("[ItemForge] Move hook: " + e); }
            return true;
        }
    }

    /// <summary>
    /// 岔路剩余步数兜底校平：原生 ActionMovePlayer(intersectionStart=true) 携带活跃玩家权威剩余步数 Steps，
    /// 但原生 DoAction 仅调用 ChooseDirection(dir) 不回写 curMoveSteps；在此自动校平，彻底防止任何边缘漂移在岔路放大成卡死。
    /// </summary>
    [HarmonyPatch(typeof(BoardPlayer), "ChooseDirection")]
    internal static class Patch_BoardPlayer_ChooseDirection
    {
        private static readonly System.Reflection.FieldInfo F_CurrentAction = AccessTools.Field(typeof(GameBoardController), "currentAction");
        private static readonly System.Reflection.FieldInfo F_CurMoveSteps = AccessTools.Field(typeof(BoardPlayer), "curMoveSteps");

        private static void Prefix(BoardPlayer __instance, int direction)
        {
            try
            {
                if (__instance == null || F_CurrentAction == null || F_CurMoveSteps == null) return;
                var board = GameManager.Board;
                if (board == null) return;
                var amp = F_CurrentAction.GetValue(board) as ActionMovePlayer;
                if (amp == null || !amp.IntersectionStart || amp.Steps <= 0) return;
                int localSteps = __instance.MoveStepsRemaining;
                if (localSteps != amp.Steps)
                {
                    ForgeDiagnostics.Record(
                        "MoveForkSync",
                        "player=" + (__instance.GamePlayer != null ? __instance.GamePlayer.Name : "player")
                        + " localSteps=" + localSteps + " -> syncedSteps=" + amp.Steps
                        + " dir=" + direction
                        + " node=" + (__instance.CurrentNode != null ? __instance.CurrentNode.NodeID : -1)
                    );
                    F_CurMoveSteps.SetValue(__instance, (int)amp.Steps);
                }
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] ChooseDirection sync hook: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(BoardPlayer), "EndTurn")]
    internal static class Patch_BoardPlayer_EndTurn
    {
        private static void Postfix(BoardPlayer __instance)
        {
            try { TurnStatusManager.OnPlayerEndTurn(__instance); }
            catch (Exception e) { ItemForgePlugin.Log.LogError("[ItemForge] EndTurn hook: " + e); }
        }
    }

    [HarmonyPatch(typeof(BoardPlayer), "ApplyDamage")]
    internal static class Patch_BoardPlayer_ApplyDamage
    {
        private static bool Prefix(BoardPlayer __instance, ref DamageInstance d)
        {
            try { return TurnStatusManager.OnBeforeDamage(__instance, ref d); }
            catch (Exception e) { ItemForgePlugin.Log.LogError("[ItemForge] ApplyDamage hook: " + e); return true; }
        }
    }

    /// <summary>
    /// 兼容原版 BoardModifier(OneHitKill 等)：保护血条互换精准调血、行进中踩雷 1HP 防卡死锁血与沙盒不死 AI 不被一击必杀改写致死
    /// </summary>
    [HarmonyPatch(typeof(BoardModifier), "ModifyAppliedDamage")]
    internal static class Patch_BoardModifier_ModifyAppliedDamage
    {
        private static bool Prefix(BoardPlayer player, ref DamageInstance d)
        {
            try
            {
                if (d.details == "ItemForge_HpSwap" || d.details == "ItemForge_MineNonLethal")
                    return false;
                if (ItemForgePlugin.Instance != null && ItemForgePlugin.Instance.IsImmortalActive() &&
                    player != null && player.GamePlayer != null && player.GamePlayer.IsAI)
                    return false;
            }
            catch { }
            return true;
        }
    }

    /// <summary>
    /// 拦截原版 PresentRelease / RemoveCactus / OnDisable 强写 Visible=true，保持幽灵隐身与变鸡模型不被原生显形击穿穿模
    /// </summary>
    [HarmonyPatch(typeof(BoardPlayer), "set_Visible")]
    internal static class Patch_BoardPlayer_SetVisible
    {
        private static bool _inGuard;

        private static void Postfix(BoardPlayer __instance, bool value)
        {
            if (_inGuard || !value || __instance == null || ChaosVisuals.IsBoardExplicitlyDisabled) return;
            try
            {
                if (TurnStatusManager.HasActiveStatus(__instance, "ghost"))
                {
                    _inGuard = true;
                    try { __instance.Visible = false; }
                    finally { _inGuard = false; }
                    return;
                }
                if (TurnStatusManager.HasActiveStatus(__instance, "chicken"))
                {
                    TurnStatusManager.RehideChickenRenderers(__instance);
                }
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(BoardPlayer), "KillPlayer")]
    internal static class Patch_BoardPlayer_KillPlayer
    {
        private static bool Prefix(BoardPlayer __instance)
        {
            if (ItemForgePlugin.Instance != null && ItemForgePlugin.Instance.IsImmortalActive() &&
                __instance != null && __instance.GamePlayer != null && __instance.GamePlayer.IsAI)
            {
                ChaosVisuals.SafeRagdoll(__instance, __instance.transform.position + Vector3.up, 24f, 1.8f);
                __instance.PlayTeleportFX(true);
                return false;
            }
            return true;
        }

        private static void Postfix(BoardPlayer __instance)
        {
            try
            {
                // X14: 玩家真实死亡后清理变身/诅咒/延迟炸弹/连动标记，防止死后或墓地残留异常状态
                if (__instance != null && (__instance.LocalHealth <= 0 || __instance.PlayerState == BoardPlayerState.Dead || __instance.PlayerState == BoardPlayerState.Dying))
                {
                    TurnStatusManager.OnPlayerDied(__instance);
                    // 取消仍在倒计时的道具镜头归位协程，防止其与原生 ActionKillPlayer 墓地拉镜 WithinDistance(0.1f) 抢镜头
                    BoardCameraDirector.Reset();
                    var board = GameManager.Board;
                    if (board != null && board.CurPlayer == __instance)
                    {
                        ForgeAimSession.HideInventoryUIOnly();
                        ForgeAimSession.CancelClientCastFallback();
                        if (ForgeAimSession.Active && ForgeAimSession.Owner == __instance)
                            ForgeAimSession.Cancel(false);
                        BoardNavigationHelper.SetCastingLock(__instance, false);
                        int curEpoch = BoardNavigationHelper.TurnActionEpoch;
                        if (ZP.Net.NetSystem.IsServer &&
                            board.BoardState == GameBoardState.PlayTurns &&
                            !BoardNavigationHelper.HasHitDiceInEpoch(curEpoch) &&
                            !__instance.IsInInteractionSession)
                        {
                            ItemForgePlugin.RunFX(ForgeAimSession.CoRecoverDeadTurnOwner(__instance, curEpoch));
                        }
                    }
                }
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] KillPlayer cleanup hook: " + e.Message); }
        }
    }

    // ============================ 注入核心（含 64 槽位硬上限护栏） ============================
    internal static class Forge
    {
        internal static readonly List<ulong> InjectedIds = new List<ulong>();
        internal static readonly Dictionary<ulong, float> DropWeights = new Dictionary<ulong, float>();
        internal static List<ForgeDef> CachedDefs = new List<ForgeDef>();
        internal static int LastEnabledCount = -1;
        private static bool _warnedTemplate;

        internal static List<ForgeDef> LoadDefs()
        {
            var list = new List<ForgeDef>();
            try
            {
                string rawJson = null;
                if (File.Exists(ForgePaths.ItemsIfDat))
                    rawJson = ForgeAssetVault.TryReadEncryptedItemsFile(ForgePaths.ItemsIfDat);
                if (string.IsNullOrEmpty(rawJson) && File.Exists(ForgePaths.ItemsJson))
                    rawJson = File.ReadAllText(ForgePaths.ItemsJson);
                if (string.IsNullOrEmpty(rawJson))
                    rawJson = ForgeAssetVault.GetEmbeddedItemsJson();
                if (!string.IsNullOrEmpty(rawJson))
                    list = JsonConvert.DeserializeObject<List<ForgeDef>>(rawJson);
            }
            catch (Exception e) { ItemForgePlugin.Log.LogError("[ItemForge] items 配置解析失败: " + e.Message); }
            CachedDefs = list ?? new List<ForgeDef>();
            return CachedDefs;
        }

        internal static void Inject(ItemList list)
        {
            // 若当前处于联机房主内存态配置同步期间，绝不重读本地磁盘覆盖 CachedDefs；按 id 升序确定性注入保证主客机 64 槽截断集合完全一致
            var sourceDefs = ForgeNetExtensions.HasHostRuntimeOverride ? CachedDefs : LoadDefs();
            var defs = sourceDefs != null ? sourceDefs.Where(d => d != null && d.enabled).OrderBy(d => d.id).ToList() : new List<ForgeDef>();
            if (defs.Count == 0 || list.items == null) return;

            var fallback = list.items.FirstOrDefault(i => i != null && i.prefab != null);
            if (fallback == null)
            {
                if (!_warnedTemplate) { _warnedTemplate = true; ItemForgePlugin.Log.LogError("[ItemForge] 找不到内置模板"); }
                return;
            }

            int added = 0;
            int skippedOverflow = 0;
            foreach (var def in defs)
            {
                DropWeights[def.id] = Mathf.Clamp(def.dropWeight > 0f ? def.dropWeight : 1f, 0.05f, 5f);
                // 硬上限护栏：BoardPlayer.inventory / obtainedInventory 长度固定为 64
                if (list.items.Length >= 64)
                {
                    skippedOverflow++;
                    ItemForgePlugin.Log.LogWarning("[ItemForge] 已达游戏 64 格背包上限，跳过多余道具 id=" + def.id);
                    continue;
                }
                if (list.items.Any(i => i != null && i.itemID == def.id)) continue;
                try
                {
                    var visualTemplate = PickVisualTemplate(list.items, def, fallback);
                    var details = BuildDetails(def, visualTemplate, fallback);
                    var arr = new List<ItemDetails>(list.items);
                    arr.Add(details);
                    list.items = arr.ToArray();
                    if (!InjectedIds.Contains(def.id)) InjectedIds.Add(def.id);
                    added++;
                }
                catch (Exception e) { ItemForgePlugin.Log.LogError("[ItemForge] 添加失败 id=" + def.id + ": " + e); }
            }

            if (skippedOverflow > 0)
                ForgeDiagnostics.Record("SlotOverflow", "skipped=" + skippedOverflow + " totalItems=" + list.items.Length);

            if (added > 0)
            {
                ItemForgePlugin.Log.LogInfo("[ItemForge] 本次注入 " + added + " 个 3D 道具，items 共 " + list.items.Length + "/64");
                EnsureRulesetKnowsItems();
            }
        }

        private static ItemDetails PickVisualTemplate(ItemDetails[] items, ForgeDef def, ItemDetails fallback)
        {
            int targetEnum = def.modelTemplate >= 0 && def.modelTemplate <= 14
                ? def.modelTemplate
                : DefaultModelIndexForKind(def.kind);
            var exact = items.FirstOrDefault(i => i != null && i.itemID == (ulong)targetEnum && i.prefab != null);
            return exact ?? fallback;
        }

        private static int DefaultModelIndexForKind(string kind)
        {
            switch (kind)
            {
                case "chicken_curse": return 3;
                case "sky_drop":
                case "boing_bounce":
                case "rocket_boots":
                case "warp_goal":
                case "extra_turn": return 8;
                case "arc_yeet":
                case "ragdoll_launch": return 0;
                case "flatten_pancake":
                case "iron_ball": return 7;
                case "shrink_ant":
                case "smite": return 12;
                case "giant_inflate":
                case "black_hole":
                case "skip":
                case "mass_skip":
                case "mute":
                case "mass_mute":
                case "soul_link":
                case "spell_reflect": return 11;
                case "tornado_spin":
                case "ghost_cloak":
                case "teleport":
                case "swap":
                case "chaos_swap":
                case "banish_start":
                case "move_goal":
                case "reverse_move": return 6;
                case "cactus":
                case "cactus_party": return 9;
                case "russian_roulette":
                case "snipe":
                case "execute": return 1;
                case "meteor_slam":
                case "hot_potato_bomb":
                case "nuke":
                case "burn_gold":
                case "board_mine": return 13;
                case "cursed_present":
                case "mystery_gift":
                case "gamble_gold":
                case "gold":
                case "scapegoat_doll":
                case "bag_shuffle":
                case "extreme_dice":
                case "chaos_roulette":
                case "exact_dice":
                case "trojan_item": return 10;
                case "rob_item":
                case "steal":
                case "drain":
                case "robin_hood":
                case "hitchhike_leash":
                case "key_rain": return 4;
                case "vampire":
                case "blood_pact":
                case "key_parasite": return 5;
                case "heal":
                case "full_heal":
                case "shield":
                case "cleanse":
                case "thorns_armor":
                case "hp_swap": return 2;
                case "item_clone": return 12;
                case "trophy":
                case "trophy_steal":
                case "tax_redistribute":
                case "bounty_mark":
                case "toll_gate":
                case "minigame_wager": return 14;
                default: return 10;
            }
        }

        internal static void EnsureRulesetKnowsItems()
        {
            try
            {
                var rm = GameManager.RulesetManager;
                if (rm == null) return;
                var list = rm.GetRulesets();
                if (list != null)
                    foreach (var rs in list)
                        if (rs != null && rs.Items != null) rs.Items.Setup();
                if (rm.ActiveRuleset != null && rm.ActiveRuleset.Items != null)
                    rm.ActiveRuleset.Items.Setup();
            }
            catch (Exception e) { ItemForgePlugin.Log.LogError("[ItemForge] ruleset: " + e.Message); }
        }

        internal static string FormatItemDescription(ForgeDef def)
        {
            var desc = (def != null && def.desc != null) ? def.desc : "";
            if (!string.IsNullOrEmpty(ItemForgePlugin.Cfg.creditSuffix)) desc += ItemForgePlugin.Cfg.creditSuffix;
            return desc;
        }

        private sealed class RuntimeItemSnapshot
        {
            internal string itemNameToken;
            internal string descriptionToken;
            internal bool weaponSpaceItem;
            internal bool enabled;
            internal string kind;
            internal int amount;
            internal int secondaryAmount;
            internal string targetMode;
            internal List<ForgeEffectStep> comboEffects;
        }

        private static Dictionary<ulong, RuntimeItemSnapshot> _runtimeItemSnapshots;
        private static readonly HashSet<ulong> _runtimeDisabledByHost = new HashSet<ulong>();
        private static readonly HashSet<ulong> _runtimeAddedIds = new HashSet<ulong>();
        private static bool _runtimeEnabledSetChanged;

        private static readonly System.Reflection.FieldInfo F_InvItems = AccessTools.Field(typeof(InventoryUI), "items");
        private static readonly System.Reflection.FieldInfo F_InvSlots = AccessTools.Field(typeof(InventoryUI), "itemSlots");
        private static readonly System.Reflection.FieldInfo F_InvGridRect = AccessTools.Field(typeof(InventoryUI), "m_itemGridRect");
        private static readonly System.Reflection.FieldInfo F_InvCurPlayer = AccessTools.Field(typeof(InventoryUI), "curPlayer");
        private static readonly System.Reflection.FieldInfo F_InvWindow = AccessTools.Field(typeof(InventoryUI), "window");
        private static readonly System.Reflection.MethodInfo M_InvUpdateSize = AccessTools.Method(typeof(InventoryUI), "UpdateInventoryUISize", new Type[] { typeof(int) });
        private static readonly System.Reflection.MethodInfo M_InvUpdateInventory = AccessTools.Method(typeof(InventoryUI), "UpdateInventory");

        /// <summary>
        /// 联机客机收到房主增删/开关道具并重跑 ItemList.Setup() 后，同步重建原版 InventoryUI 的 itemSlots 与图标绑定：
        /// 1. 全程同步原子替换 itemSlots，绝不置 null 等协程，消除切小游戏失活 StartCoroutine 失败与单帧空引用崩溃；
        /// 2. 100% 对齐原生 InventoryUI.WaitForItemList 槽位构造流程并立刻回绑 curPlayer。
        /// </summary>
        internal static void RebuildInventoryUI()
        {
            try
            {
                var il = GameManager.ItemList;
                if (il == null || !il.IsSetup || il.enabledItems == null) return;
                var ui = GameManager.UIController;
                var inv = ui != null ? ui.InventoryUI : null;
                if (inv == null || F_InvSlots == null || F_InvGridRect == null || inv.slotPrefab == null) return;

                var oldSlots = F_InvSlots.GetValue(inv) as Array;
                if (oldSlots == null || oldSlots.Length == 0) return;
                var slotType = oldSlots.GetType().GetElementType();
                if (slotType == null) return;
                var slotCtor = slotType.GetConstructor(new Type[] { typeof(GameObject) });
                var fBorder = slotType.GetField("border", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var fIcon = slotType.GetField("itemIcon", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var fBtn = slotType.GetField("buttonScript", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (slotCtor == null || fBtn == null) return;

                var prevPlayer = F_InvCurPlayer != null ? F_InvCurPlayer.GetValue(inv) as BoardPlayer : null;
                var gridRect = F_InvGridRect.GetValue(inv) as RectTransform;
                if (gridRect == null) return;

                for (int i = gridRect.childCount - 1; i >= 0; i--)
                {
                    var child = gridRect.GetChild(i);
                    if (child != null)
                    {
                        child.gameObject.SetActive(false);
                        child.SetParent(null, false);
                        UnityEngine.Object.Destroy(child.gameObject);
                    }
                }

                var enabledItems = il.enabledItems;
                var newSlots = Array.CreateInstance(slotType, enabledItems.Length);
                Color defaultBorder = (inv.rarityBorderColors != null && inv.rarityBorderColors.Length > 0)
                    ? inv.rarityBorderColors[0]
                    : Color.white;

                for (int i = 0; i < enabledItems.Length; i++)
                {
                    var det = enabledItems[i];
                    var go = UnityEngine.Object.Instantiate(inv.slotPrefab, gridRect.transform);
                    var slotBoxed = slotCtor.Invoke(new object[] { go });
                    var border = fBorder != null ? fBorder.GetValue(slotBoxed) as UnityEngine.UI.Image : null;
                    if (border != null) border.color = defaultBorder;
                    var icon = fIcon != null ? fIcon.GetValue(slotBoxed) as UnityEngine.UI.Image : null;
                    if (icon != null && det != null)
                    {
                        icon.sprite = det.Icon;
                        icon.rectTransform.localPosition = det.iconOffset;
                        icon.rectTransform.sizeDelta = det.iconSize;
                    }
                    var btnScript = fBtn.GetValue(slotBoxed) as InventorySlotButton;
                    if (btnScript != null)
                    {
                        btnScript.itemID = i;
                        btnScript.inventoryUI = inv;
                    }
                    newSlots.SetValue(slotBoxed, i);
                }

                if (F_InvItems != null) F_InvItems.SetValue(inv, enabledItems);
                F_InvSlots.SetValue(inv, newSlots);

                if (M_InvUpdateSize != null) M_InvUpdateSize.Invoke(inv, new object[] { enabledItems.Length });
                var win = F_InvWindow != null ? F_InvWindow.GetValue(inv) as MainMenuWindow : null;
                if (win != null) win.UpdateSelectables();
                if (prevPlayer != null) inv.SetInventoryPlayer(prevPlayer);
                if (inv.isActiveAndEnabled && M_InvUpdateInventory != null)
                    inv.StartCoroutine((IEnumerator)M_InvUpdateInventory.Invoke(inv, null));

                ForgeDiagnostics.Record("ItemsSync", "synchronously rebuilt InventoryUI slots=" + enabledItems.Length);
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 重建 InventoryUI 槽位异常: " + e.Message);
            }
        }

        internal static bool IsRuntimeDisabledByHost(ulong itemId)
        {
            return _runtimeDisabledByHost.Contains(itemId);
        }

        /// <summary>
        /// 联机客机收到房主内存态配置后，立即把房主的道具名称、简介、启用开关与效果参数回写到 GameManager.ItemList 与 ForgeItem 预制体；
        /// 若房主增删或开关了道具导致启用集合变化，同步重跑 ItemList.Setup() 校平 enabledItems 与 itemIndex 槽位（退房自动还原）。
        /// </summary>
        internal static int ApplyRuntimeDefsToItemList(List<ForgeDef> hostDefs)
        {
            if (hostDefs == null || hostDefs.Count == 0) return 0;
            var il = GameManager.ItemList;
            if (il == null || il.items == null) return 0;

            var byId = new Dictionary<ulong, ForgeDef>();
            for (int i = 0; i < hostDefs.Count; i++)
            {
                var d = hostDefs[i];
                if (d != null && d.enabled) byId[d.id] = d;
            }
            if (byId.Count == 0) return 0;

            if (_runtimeItemSnapshots == null)
                _runtimeItemSnapshots = new Dictionary<ulong, RuntimeItemSnapshot>();

            int updated = 0;
            int toggled = 0;
            for (int i = 0; i < il.items.Length; i++)
            {
                var det = il.items[i];
                if (det == null || !InjectedIds.Contains(det.itemID)) continue;

                var fi = det.prefab != null ? det.prefab.GetComponent<ForgeItem>() : null;
                if (!_runtimeItemSnapshots.ContainsKey(det.itemID))
                {
                    _runtimeItemSnapshots[det.itemID] = new RuntimeItemSnapshot
                    {
                        itemNameToken = det.itemNameToken,
                        descriptionToken = det.descriptionToken,
                        weaponSpaceItem = det.weaponSpaceItem,
                        enabled = det.enabled,
                        kind = fi != null ? fi.kind : null,
                        amount = fi != null ? fi.amount : 0,
                        secondaryAmount = fi != null ? fi.secondaryAmount : 0,
                        targetMode = fi != null ? fi.targetMode : null,
                        comboEffects = fi != null ? fi.comboEffects : null,
                    };
                }

                ForgeDef def;
                if (!byId.TryGetValue(det.itemID, out def))
                {
                    // 房主禁用了该自定义道具：内存态同步禁用，保证 enabledItems 与 itemIndex 与房主完全一致
                    if (_runtimeDisabledByHost.Add(det.itemID) || det.enabled)
                    {
                        det.enabled = false;
                        toggled++;
                    }
                    continue;
                }

                if (_runtimeDisabledByHost.Remove(det.itemID) || !det.enabled)
                {
                    det.enabled = true;
                    toggled++;
                }

                if (!string.IsNullOrEmpty(def.name)) det.itemNameToken = def.name;
                det.descriptionToken = FormatItemDescription(def);
                det.weaponSpaceItem = def.weaponSpaceItem;
                if (fi != null)
                {
                    fi.kind = def.kind ?? fi.kind;
                    fi.amount = def.amount;
                    fi.secondaryAmount = def.secondaryAmount;
                    fi.targetMode = string.IsNullOrEmpty(def.target) ? "auto" : def.target;
                    fi.comboEffects = def.comboEffects;
                }
                updated++;
            }

            // 同步补齐房主新增但客机本地尚未注入的自定义道具（严格遵守 64 格背包上限）
            var fallback = il.items.FirstOrDefault(x => x != null && x.prefab != null);
            int added = 0;
            if (fallback != null)
            {
                foreach (var kv in byId.OrderBy(k => k.Key))
                {
                    if (il.items.Length >= 64) break;
                    if (il.items.Any(x => x != null && x.itemID == kv.Key)) continue;
                    try
                    {
                        var def = kv.Value;
                        var visualTemplate = PickVisualTemplate(il.items, def, fallback);
                        var details = BuildDetails(def, visualTemplate, fallback);
                        var arr = new List<ItemDetails>(il.items);
                        arr.Add(details);
                        il.items = arr.ToArray();
                        if (!InjectedIds.Contains(def.id)) InjectedIds.Add(def.id);
                        _runtimeAddedIds.Add(def.id);
                        added++;
                        updated++;
                    }
                    catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] 运行时补注入房主新道具失败 id=" + kv.Key + ": " + e.Message); }
                }
            }

            if (added > 0 || toggled > 0)
            {
                _runtimeEnabledSetChanged = true;
                EnsureRulesetKnowsItems();
                try { il.Setup(); }
                catch (Exception se) { ItemForgePlugin.Log.LogWarning("[ItemForge] 同步后重建 ItemList.Setup 异常: " + se.Message); }
                RebuildInventoryUI();
            }

            ForgeDiagnostics.Record("ItemsSync", "applied host item names/descriptions updated=" + updated + " added=" + added + " toggled=" + toggled);
            return updated;
        }

        internal static void RestoreItemListFromSnapshot()
        {
            if ((_runtimeItemSnapshots == null || _runtimeItemSnapshots.Count == 0) &&
                _runtimeDisabledByHost.Count == 0 && _runtimeAddedIds.Count == 0)
                return;
            bool needRebuild = _runtimeEnabledSetChanged || _runtimeDisabledByHost.Count > 0 || _runtimeAddedIds.Count > 0;
            try
            {
                _runtimeDisabledByHost.Clear();
                var il = GameManager.ItemList;
                if (il != null && il.items != null)
                {
                    if (_runtimeAddedIds.Count > 0)
                    {
                        il.items = il.items.Where(x => x == null || !_runtimeAddedIds.Contains(x.itemID)).ToArray();
                        InjectedIds.RemoveAll(id => _runtimeAddedIds.Contains(id));
                        _runtimeAddedIds.Clear();
                    }
                    if (_runtimeItemSnapshots != null)
                    {
                        for (int i = 0; i < il.items.Length; i++)
                        {
                            var det = il.items[i];
                            if (det == null) continue;
                            RuntimeItemSnapshot snap;
                            if (!_runtimeItemSnapshots.TryGetValue(det.itemID, out snap)) continue;
                            det.itemNameToken = snap.itemNameToken;
                            det.descriptionToken = snap.descriptionToken;
                            det.weaponSpaceItem = snap.weaponSpaceItem;
                            det.enabled = snap.enabled;
                            var fi = det.prefab != null ? det.prefab.GetComponent<ForgeItem>() : null;
                            if (fi != null)
                            {
                                fi.kind = snap.kind;
                                fi.amount = snap.amount;
                                fi.secondaryAmount = snap.secondaryAmount;
                                fi.targetMode = snap.targetMode;
                                fi.comboEffects = snap.comboEffects;
                            }
                        }
                    }
                    if (needRebuild)
                    {
                        try { il.Setup(); } catch { }
                        RebuildInventoryUI();
                    }
                }
            }
            catch { }
            finally
            {
                _runtimeItemSnapshots = null;
                _runtimeDisabledByHost.Clear();
                _runtimeAddedIds.Clear();
                _runtimeEnabledSetChanged = false;
            }
        }

        private static ItemDetails BuildDetails(ForgeDef def, ItemDetails visualTemplate, ItemDetails fallback)
        {
            var details = ScriptableObject.CreateInstance<ItemDetails>();
            details.enabled = true;
            details.itemNameToken = def.name;
            details.descriptionToken = FormatItemDescription(def);
            details.itemID = def.id;
            // P1-01: 脱离默认 Items.BoxingGlove(0)，防止创意工坊地图 GiveItemAction 发放拳击手套时被 48 件自定义道具淹没
            details.enumReference = (Items)255;
            details.rotateSpeed = visualTemplate.rotateSpeed > 0f ? visualTemplate.rotateSpeed : 100f;
            details.weaponSpaceItem = def.weaponSpaceItem;
            details.skipTurnAfterUse = false;

            GameObject customModel = null;
            try { customModel = ForgeModelLibrary.GetOrCreateModelPrefab(def); }
            catch (Exception me) { ItemForgePlugin.Log.LogWarning("[ItemForge] 自定义 3D 模型生成回退原版模板 id=" + def.id + ": " + me.Message); }

            if (customModel != null)
            {
                details.heldPrefab = customModel;
                details.heldPosition = Vector3.zero;
                details.heldRotation = Vector3.zero;
                details.heldScale = Vector3.one;
                details.heldBone = visualTemplate.heldBone;
                details.recievePrefab = customModel;
            }
            else
            {
                details.heldPrefab = visualTemplate.heldPrefab;
                details.heldPosition = visualTemplate.heldPosition;
                details.heldRotation = visualTemplate.heldRotation;
                details.heldScale = visualTemplate.heldScale;
                details.heldBone = visualTemplate.heldBone;
                details.recievePrefab = visualTemplate.recievePrefab != null ? visualTemplate.recievePrefab : fallback.recievePrefab;
            }

            details.icon = ItemIcons.Get(def);
            details.iconTexture = null;
            details.prefab = BuildPrefab(details, def, fallback);
            return details;
        }

        private static GameObject BuildPrefab(ItemDetails details, ForgeDef def, ItemDetails template)
        {
            var go = UnityEngine.Object.Instantiate(template.prefab);
            go.name = "Forge_" + def.kind + "_" + def.id;
            go.SetActive(false);

            foreach (var it in go.GetComponents<Item>())
                UnityEngine.Object.DestroyImmediate(it, true);

            var forge = go.AddComponent<ForgeItem>();
            forge.kind = def.kind ?? "chicken_curse";
            forge.amount = def.amount;
            forge.secondaryAmount = def.secondaryAmount;
            forge.targetMode = string.IsNullOrEmpty(def.target) ? "auto" : def.target;
            forge.comboEffects = def.comboEffects;
            forge.details = details;

            foreach (var it in go.GetComponents<Item>())
                it.details = details;

            return go;
        }
    }

    // Pure byte arithmetic so palette substitution can be regression-tested outside Unity.
    internal static class ForgeIconColor
    {
        internal static bool ShouldApplyTheme(int format, string[] customIcons, string name)
        {
            return format == 1 && customIcons != null && !customIcons.Contains(name);
        }

        internal static void RecolorRgba(byte[] rgba, byte[] source, byte[] requested)
        {
            if (rgba == null || rgba.Length % 4 != 0 || source == null || source.Length != 3 || requested == null || requested.Length != 3)
                throw new ArgumentException("Invalid RGBA palette input");
            for (int i = 0; i < rgba.Length; i += 4)
            {
                if (rgba[i + 3] == 0) continue;
                if (Math.Abs(rgba[i] - source[0]) > 24 || Math.Abs(rgba[i + 1] - source[1]) > 24 || Math.Abs(rgba[i + 2] - source[2]) > 24)
                    continue;
                rgba[i] = requested[0];
                rgba[i + 1] = requested[1];
                rgba[i + 2] = requested[2];
            }
        }
    }

    // ============================ 图标加载 ============================
    internal static class ItemIcons
    {
        private sealed class Entry
        {
            internal string Key;
            internal Sprite Icon;
        }
        private sealed class IconManifest
        {
            public int format = 0;
            public string[] customIcons;
        }
        private static readonly Dictionary<ulong, Entry> Cache = new Dictionary<ulong, Entry>();

        internal static void Clear()
        {
            foreach (var entry in Cache.Values) Release(entry);
            Cache.Clear();
        }

        private static void Release(Entry entry)
        {
            if (entry == null || entry.Icon == null) return;
            var texture = entry.Icon.texture;
            UnityEngine.Object.Destroy(entry.Icon);
            if (texture != null) UnityEngine.Object.Destroy(texture);
        }

        private static bool IsManagedDefault(string name, out string manifestKey)
        {
            var manifestPath = Path.Combine(ForgePaths.Root, ".itemforge-sync-manifest.json");
            manifestKey = "legacy";
            // Old/manual installations have no provenance; preserve their PNG pixels.
            if (!File.Exists(manifestPath)) return false;
            var raw = File.ReadAllText(manifestPath);
            manifestKey = raw;
            var manifest = JsonConvert.DeserializeObject<IconManifest>(raw);
            if (manifest == null || manifest.format != 1 || manifest.customIcons == null) return false;
            return ForgeIconColor.ShouldApplyTheme(manifest.format, manifest.customIcons, name);
        }

        private static void ApplyTheme(Texture2D texture, Color requested)
        {
            var pixels = texture.GetPixels32();
            // GenIcons' accent band is at x=12/128,y=64/128, inside its black outlines.
            int sampleX = Math.Max(0, Math.Min(texture.width - 1, (int)(texture.width * 12f / 128f)));
            var source = pixels[(texture.height / 2) * texture.width + sampleX];
            var desired = (Color32)requested;
            var rgba = new byte[pixels.Length * 4];
            for (int i = 0; i < pixels.Length; i++)
            {
                rgba[i * 4] = pixels[i].r; rgba[i * 4 + 1] = pixels[i].g;
                rgba[i * 4 + 2] = pixels[i].b; rgba[i * 4 + 3] = pixels[i].a;
            }
            ForgeIconColor.RecolorRgba(rgba, new byte[] { source.r, source.g, source.b }, new byte[] { desired.r, desired.g, desired.b });
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]);
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
        }

        private static Texture2D CreateFallback(Color accent)
        {
            var texture = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            var pixels = new Color32[64 * 64];
            Color32 ink = new Color32(24, 21, 18, 255);
            Color32 color = accent;
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                {
                    int dx = x - 32, dy = y - 32;
                    int distance = dx * dx + dy * dy;
                    pixels[y * 64 + x] = distance > 900 ? new Color32(0, 0, 0, 0) : distance > 729 ? ink : color;
                    // A white bolt distinguishes the generated fallback from an empty color chip.
                    if ((y > 15 && y < 35 && x > 27 && x < 37) || (y >= 32 && y < 48 && x > 23 && x < 33))
                        pixels[y * 64 + x] = new Color32(255, 251, 242, 255);
                }
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }

        internal static Sprite Get(ForgeDef def)
        {
            try
            {
                if (def == null) return null;
                var name = def.id + ".png";
                var p = Path.Combine(ForgePaths.IconsDir, name);
                string manifestKey;
                bool recolor = IsManagedDefault(name, out manifestKey);
                byte[] file = File.Exists(p) ? File.ReadAllBytes(p) : null;
                if (file == null)
                {
                    file = ForgeAssetVault.GetEmbeddedIcon(def.id);
                    if (file != null) recolor = true;
                }
                string fileHash = "missing";
                if (file != null)
                {
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                        fileHash = BitConverter.ToString(sha.ComputeHash(file));
                }
                string key = (def.color ?? "") + ":" + fileHash + ":" + manifestKey;
                Entry cached;
                if (Cache.TryGetValue(def.id, out cached))
                {
                    if (cached.Key == key && cached.Icon != null) return cached.Icon;
                    Release(cached);
                    Cache.Remove(def.id);
                }
                Color accent;
                if (!ColorUtility.TryParseHtmlString(def.color, out accent)) accent = new Color32(255, 77, 61, 255);
                Texture2D tex;
                if (file != null)
                {
                    tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    if (!tex.LoadImage(file))
                    {
                        UnityEngine.Object.Destroy(tex);
                        throw new InvalidDataException("PNG 解码失败");
                    }
                    if (recolor) ApplyTheme(tex, accent);
                }
                else tex = CreateFallback(accent);
                tex.filterMode = FilterMode.Bilinear;
                var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
                Cache[def.id] = new Entry { Key = key, Icon = sp };
                return sp;
            }
            catch (Exception e) { ItemForgePlugin.Log.LogWarning("[ItemForge] 图标加载失败 " + def.id + ": " + e.Message); }
            return null;
        }
    }

    /// <summary>P2-01: 随宿主特效 GameObject 销毁时显式 Destroy 动态 Material，杜绝长局显存缓漏</summary>
    internal class AutoDestroyMaterial : MonoBehaviour
    {
        internal Material OwnedMaterial;
        private void OnDestroy()
        {
            if (OwnedMaterial != null)
            {
                UnityEngine.Object.Destroy(OwnedMaterial);
                OwnedMaterial = null;
            }
        }
    }

    // ============================ 精致 3D 特效与 ParticleSystem 工具箱（彻底移除塑料大圆盘！） ============================
    internal static class ChaosVisuals
    {
        private static GameObject _boardPropsRoot;
        internal static bool IsBoardExplicitlyDisabled;

        private static Transform EnsureBoardPropsRoot()
        {
            if (_boardPropsRoot == null)
            {
                _boardPropsRoot = new GameObject("Forge_BoardPropsRoot");
                var board = GameManager.Board;
                bool inMinigame = GameManager.Minigame != null || (board != null && board.BoardState == GameBoardState.Minigame);
                bool active = TurnControlState.ShouldShowBoardWorldVisuals(
                    board != null && GameManager.partyGameMode == PartyGameMode.BoardGame &&
                    board.BoardState != GameBoardState.Loading &&
                    board.BoardState != GameBoardState.Initializing &&
                    board.BoardState != GameBoardState.EndingGame &&
                    board.BoardState != GameBoardState.PummelAwards &&
                    board.BoardState != GameBoardState.MinigamesOnlyPlay &&
                    board.BoardState != GameBoardState.Minigame,
                    inMinigame,
                    IsBoardExplicitlyDisabled
                );
                _boardPropsRoot.SetActive(active);
            }
            return _boardPropsRoot.transform;
        }

        /// <summary>统一收纳所有棋盘世界空间 3D 模型（收费站/地雷/大富翁领地/黑市摊位/地面特效），切入小游戏时自动整组隐藏，绝不穿帮</summary>
        internal static void AttachToBoardWorld(GameObject obj)
        {
            if (obj == null) return;
            try { obj.transform.SetParent(EnsureBoardPropsRoot(), true); }
            catch { }
        }

        internal static void SetBoardWorldVisible(bool visible)
        {
            IsBoardExplicitlyDisabled = !visible;
            if (_boardPropsRoot != null && _boardPropsRoot.activeSelf != visible)
                _boardPropsRoot.SetActive(visible);
        }

        internal static void SyncBoardWorldVisibility(bool visible)
        {
            if (_boardPropsRoot != null && _boardPropsRoot.activeSelf != visible)
                _boardPropsRoot.SetActive(visible);
        }

        internal static void ClearBoardWorldRoot()
        {
            IsBoardExplicitlyDisabled = false;
            StopAllCustomSfx();
            if (_boardPropsRoot != null)
            {
                try { UnityEngine.Object.Destroy(_boardPropsRoot); } catch { }
                _boardPropsRoot = null;
            }
        }

        /// <summary>
        /// F01: 安全布娃娃门禁：原生 ExternalSpawnRagDoll 会强制把 PlayerState 改成 Ragdolling(16) 并在 1.7s 后改回 Idle(0)，
        /// 若作用在当前回合/正在走路/选岔路/交互中的玩家身上会直接截断 ActionMovePlayer 或冻死岔路箭头与摇骰输入！
        /// 仅对非当前回合且处于 Idle 态的旁观对手播放真实布娃娃；对当前回合/移动中玩家保留爆炸+扣血+掉钥匙，绝不破坏状态机。
        /// </summary>
        internal static void SafeRagdoll(BoardPlayer target, Vector3 origin, float force, float duration)
        {
            if (target == null || target.LocalHealth <= 0 || target.PlayerState == BoardPlayerState.Dead || target.PlayerState == BoardPlayerState.Dying)
                return;
            // 隐身幽灵/替死偶/原生仙人掌或礼盒护盾免伤时绝不播放假布娃娃击飞（避免隐身中飞出可见尸体或 0 伤乱飞）
            if (TurnStatusManager.HasActiveStatus(target, "ghost") ||
                TurnStatusManager.HasActiveStatus(target, "scapegoat") ||
                target.CactusScript != null ||
                target.PresentScript != null)
                return;
            var board = GameManager.Board;
            if (board != null && board.CurPlayer == target) return;
            if (target.PlayerState != BoardPlayerState.Idle) return;
            target.ExternalSpawnRagDoll(origin, force, duration);
        }

        internal static Material MakeMat(Color c, bool emissive)
        {
            var shader = Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
            var m = new Material(shader);
            m.color = c;
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.35f);
            if (emissive && m.HasProperty("_EmissionColor"))
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", c * 1.3f);
            }
            return m;
        }

        internal static void TrackMaterial(GameObject owner, Material mat)
        {
            if (owner == null || mat == null) return;
            var tracker = owner.AddComponent<AutoDestroyMaterial>();
            tracker.OwnedMaterial = mat;
        }

        internal static GameObject MakePart(PrimitiveType type, Transform parent, Vector3 localPos, Vector3 localScale, Color color, bool emissive)
        {
            var go = GameObject.CreatePrimitive(type);
            var col = go.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                // R-07: 改用共享材质缓存池，避免长局反复 new/Destroy 材质造成显存碎片与泄漏
                r.sharedMaterial = ForgeMaterialPool.GetOrCreate(color, emissive);
            }
            return go;
        }

        internal static void AttachParticles(Transform parent, Color startCol, Color endCol, float size, float speed, float rate, float radius, float upVel)
        {
            try
            {
                var go = new GameObject("Forge_VFX");
                go.transform.SetParent(parent, false);
                var ps = go.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.startLifetime = 0.75f;
                main.startSpeed = speed;
                main.startSize = size;
                main.startColor = startCol;
                main.maxParticles = 60;
                main.simulationSpace = ParticleSystemSimulationSpace.World;

                var em = ps.emission;
                em.rateOverTime = rate;

                var shape = ps.shape;
                shape.shapeType = ParticleSystemShapeType.Sphere;
                shape.radius = radius;

                var vel = ps.velocityOverLifetime;
                vel.enabled = true;
                vel.y = upVel;

                var colLife = ps.colorOverLifetime;
                colLife.enabled = true;
                var grad = new Gradient();
                grad.SetKeys(
                    new[] { new GradientColorKey(startCol, 0f), new GradientColorKey(endCol, 1f) },
                    new[] { new GradientAlphaKey(0.95f, 0f), new GradientAlphaKey(0f, 1f) }
                );
                colLife.color = new ParticleSystem.MinMaxGradient(grad);

                var renderer = go.GetComponent<ParticleSystemRenderer>();
                if (renderer != null)
                {
                    var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Standard");
                    var pmat = new Material(sh);
                    renderer.material = pmat;
                    TrackMaterial(go, pmat);
                }
            }
            catch { }
        }

        private static readonly Dictionary<int, float> LastSfxTime = new Dictionary<int, float>();
        private static readonly List<GameObject> ActiveSfxObjects = new List<GameObject>();
        private static int _activeSfxCount;

        internal static void StopAllCustomSfx()
        {
            for (int i = ActiveSfxObjects.Count - 1; i >= 0; i--)
            {
                var go = ActiveSfxObjects[i];
                if (go != null)
                {
                    try
                    {
                        var src = go.GetComponent<AudioSource>();
                        if (src != null) src.Stop();
                        UnityEngine.Object.Destroy(go);
                    }
                    catch { }
                }
            }
            ActiveSfxObjects.Clear();
            _activeSfxCount = 0;
        }

        /// <summary>
        /// A01 + OPT-03: 克制自然的短音效播放器：
        /// 1. 音高严格钳位 [0.88, 1.18]，告别刺耳尖叫或鬼畜慢放；
        /// 2. 所有自定义音效上限 1.15s 并平滑淡出，杜绝原生循环音效拖尾 6~10 秒；
        /// 3. 80ms 同音效去重 + 全局最大 4 轨并发限制，防止全图 AOE 爆音削波；切小游戏自动静音清理。
        /// </summary>
        internal static void PlayPitchedClip(AudioClip clip, Vector3 pos, float pitch, float volume)
        {
            if (clip == null || IsBoardExplicitlyDisabled) return;
            try
            {
                int cid = clip.GetInstanceID();
                float now = Time.unscaledTime;
                float last;
                if (LastSfxTime.TryGetValue(cid, out last) && now - last < 0.08f) return;
                if (_activeSfxCount >= 4) return;
                LastSfxTime[cid] = now;

                float modSfxMul = ItemForgePlugin.Cfg != null ? Mathf.Clamp01(ItemForgePlugin.Cfg.sfxVolume) : 0.55f;
                if (modSfxMul <= 0.001f) return;

                var go = new GameObject("ForgeSFX");
                go.transform.position = pos;
                var src = go.AddComponent<AudioSource>();
                src.clip = clip;
                src.loop = false;
                var sfxMixer = AudioSystem.GetMixerGroup(SoundType.Effect);
                float fallbackGameVol = 1f;
                if (sfxMixer != null)
                {
                    src.outputAudioMixerGroup = sfxMixer;
                }
                else
                {
                    fallbackGameVol = Mathf.Clamp01(Settings.MasterVolume) * Mathf.Clamp01(Settings.EffectsVolume);
                }
                float safePitch = Mathf.Clamp(pitch, 0.88f, 1.18f);
                float safeVol = Mathf.Clamp(volume * 0.72f * modSfxMul * fallbackGameVol, 0f, 0.72f);
                if (safeVol <= 0.001f)
                {
                    UnityEngine.Object.Destroy(go);
                    return;
                }
                src.pitch = safePitch;
                src.volume = safeVol;
                src.spatialBlend = 0.2f;
                src.Play();
                ActiveSfxObjects.Add(go);
                float rawDur = clip.length / safePitch;
                float maxDur = Mathf.Min(rawDur, 1.15f);
                if (ItemForgePlugin.Instance != null)
                {
                    _activeSfxCount++;
                    ItemForgePlugin.RunFX(CoFadeAndDestroySfx(go, src, maxDur, safeVol));
                }
                else
                    UnityEngine.Object.Destroy(go, maxDur + 0.15f);
            }
            catch { }
        }

        private static IEnumerator CoFadeAndDestroySfx(GameObject go, AudioSource src, float maxDur, float startVol)
        {
            try
            {
                float fade = Mathf.Min(0.22f, maxDur * 0.35f);
                float hold = Mathf.Max(0.05f, maxDur - fade);
                float elapsed = 0f;
                while (elapsed < hold && src != null && go != null && !IsBoardExplicitlyDisabled)
                {
                    elapsed += Time.unscaledDeltaTime;
                    yield return null;
                }
                float t = 0f;
                while (t < fade && src != null && go != null && !IsBoardExplicitlyDisabled)
                {
                    t += Time.unscaledDeltaTime;
                    src.volume = Mathf.Lerp(startVol, 0f, Mathf.Clamp01(t / Mathf.Max(0.01f, fade)));
                    yield return null;
                }
                if (src != null) src.Stop();
                if (go != null) UnityEngine.Object.Destroy(go);
            }
            finally
            {
                ActiveSfxObjects.Remove(go);
                _activeSfxCount = Mathf.Max(0, _activeSfxCount - 1);
            }
        }

        /// <summary>精致的环绕发光星石/火粒（替代所有丑陋的实心塑料大圆盘！）</summary>
        internal static GameObject BuildOrbitalMotes(Transform parent, float height, float radius, int count, Color color, bool withFlameParticles)
        {
            var root = new GameObject("Forge_OrbitalMotes");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, height, 0f);
            for (int i = 0; i < count; i++)
            {
                float a = (i / (float)count) * Mathf.PI * 2f;
                var pos = new Vector3(Mathf.Cos(a) * radius, (i % 2 == 0 ? 0.12f : -0.12f), Mathf.Sin(a) * radius);
                var shard = MakePart(PrimitiveType.Cube, root.transform, pos, new Vector3(0.16f, 0.16f, 0.16f), color, true);
                shard.transform.localRotation = Quaternion.Euler(45f, a * Mathf.Rad2Deg, 45f);
            }
            if (withFlameParticles)
                AttachParticles(root.transform, color, new Color(1f, 0.9f, 0.3f), 0.16f, 0.8f, 22f, radius * 0.5f, 1.2f);
            return root;
        }

        /// <summary>精致旋风涡流（细长弧形风刃 + 真实上升青白粒子，彻底告别蓝色大圆盘！）</summary>
        internal static GameObject BuildTornadoVortex(Transform parent)
        {
            var root = new GameObject("Forge_TornadoVFX");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 0.3f, 0f);
            Color wind = new Color(0.55f, 0.94f, 1f);
            for (int i = 0; i < 9; i++)
            {
                float h = 0.15f + i * 0.22f;
                float r = 0.55f + i * 0.09f;
                float a = i * 1.15f;
                var strip = MakePart(PrimitiveType.Cube, root.transform,
                    new Vector3(Mathf.Cos(a) * r, h, Mathf.Sin(a) * r),
                    new Vector3(0.52f, 0.05f, 0.10f), wind, true);
                strip.transform.localRotation = Quaternion.Euler(10f, -a * Mathf.Rad2Deg, 14f);
            }
            AttachParticles(root.transform, wind, Color.white, 0.14f, 1.5f, 35f, 0.7f, 2.4f);
            return root;
        }

        /// <summary>精致瞄准锁定指针（4 角菱形光点 + 倒三角悬浮箭头，干净不挡视野）</summary>
        internal static GameObject BuildAimReticle(Transform parent, Color color)
        {
            var root = new GameObject("Forge_AimReticle3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 2.55f, 0f);
            var diamond = MakePart(PrimitiveType.Cube, root.transform, new Vector3(0f, 0.28f, 0f), new Vector3(0.36f, 0.36f, 0.36f), color, true);
            diamond.transform.localRotation = Quaternion.Euler(45f, 0f, 45f);
            for (int i = 0; i < 4; i++)
            {
                float a = i * Mathf.PI * 0.5f;
                var dot = MakePart(PrimitiveType.Sphere, root.transform, new Vector3(Mathf.Cos(a) * 0.65f, -0.05f, Mathf.Sin(a) * 0.65f), new Vector3(0.14f, 0.14f, 0.14f), new Color(1f, 0.9f, 0.2f), true);
            }
            return root;
        }

        /// <summary>精致 3D 大公鸡（带点头动画枢轴 + 真实掉毛粒子！）</summary>
        internal static GameObject BuildChickenModel(Transform parent)
        {
            var root = new GameObject("Forge_Chicken3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 0.55f, 0f);

            var white = new Color(0.99f, 0.97f, 0.92f);
            var red = new Color(0.95f, 0.18f, 0.16f);
            var orange = new Color(1.0f, 0.56f, 0.08f);
            var black = new Color(0.08f, 0.08f, 0.08f);

            // 圆润鸡身 + 尾羽
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0f, 0f, 0f), new Vector3(0.92f, 0.82f, 1.12f), white, false);
            var tail = MakePart(PrimitiveType.Cube, root.transform, new Vector3(0f, 0.36f, -0.58f), new Vector3(0.28f, 0.42f, 0.34f), white, false);
            tail.transform.localRotation = Quaternion.Euler(-25f, 0f, 0f);

            // 头部枢轴（点头啄米动画！）
            var headPivot = new GameObject("HeadPivot");
            headPivot.transform.SetParent(root.transform, false);
            headPivot.transform.localPosition = new Vector3(0f, 0.48f, 0.42f);
            MakePart(PrimitiveType.Sphere, headPivot.transform, Vector3.zero, new Vector3(0.54f, 0.54f, 0.54f), white, false);
            MakePart(PrimitiveType.Sphere, headPivot.transform, new Vector3(0f, 0.34f, -0.02f), new Vector3(0.17f, 0.25f, 0.18f), red, true);
            MakePart(PrimitiveType.Sphere, headPivot.transform, new Vector3(0f, 0.30f, -0.17f), new Vector3(0.15f, 0.21f, 0.16f), red, true);
            MakePart(PrimitiveType.Sphere, headPivot.transform, new Vector3(0f, 0.25f, 0.12f), new Vector3(0.14f, 0.17f, 0.15f), red, true);
            MakePart(PrimitiveType.Sphere, headPivot.transform, new Vector3(0f, -0.18f, 0.24f), new Vector3(0.15f, 0.19f, 0.13f), red, false);
            var beak = MakePart(PrimitiveType.Cube, headPivot.transform, new Vector3(0f, -0.02f, 0.34f), new Vector3(0.18f, 0.13f, 0.28f), orange, false);
            beak.transform.localRotation = Quaternion.Euler(12f, 0f, 0f);
            MakePart(PrimitiveType.Sphere, headPivot.transform, new Vector3(-0.18f, 0.08f, 0.22f), new Vector3(0.10f, 0.10f, 0.10f), black, false);
            MakePart(PrimitiveType.Sphere, headPivot.transform, new Vector3(0.18f, 0.08f, 0.22f), new Vector3(0.10f, 0.10f, 0.10f), black, false);

            var lw = MakePart(PrimitiveType.Cube, root.transform, new Vector3(-0.52f, 0.06f, 0f), new Vector3(0.20f, 0.42f, 0.62f), white, false);
            lw.name = "WingL";
            var rw = MakePart(PrimitiveType.Cube, root.transform, new Vector3(0.52f, 0.06f, 0f), new Vector3(0.20f, 0.42f, 0.62f), white, false);
            rw.name = "WingR";
            MakePart(PrimitiveType.Cube, root.transform, new Vector3(-0.20f, -0.46f, 0.05f), new Vector3(0.11f, 0.28f, 0.22f), orange, false);
            MakePart(PrimitiveType.Cube, root.transform, new Vector3(0.20f, -0.46f, 0.05f), new Vector3(0.11f, 0.28f, 0.22f), orange, false);

            // 飘落白羽毛粒子！
            AttachParticles(root.transform, white, new Color(1f, 0.92f, 0.7f), 0.13f, 0.6f, 10f, 0.55f, 0.5f);
            return root;
        }

        internal static GameObject BuildBombModel(Transform parent)
        {
            var root = new GameObject("Forge_Bomb3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 2.35f, 0f);
            MakePart(PrimitiveType.Sphere, root.transform, Vector3.zero, new Vector3(0.72f, 0.72f, 0.72f), new Color(0.12f, 0.12f, 0.15f), false);
            MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(0f, 0.40f, 0f), new Vector3(0.20f, 0.10f, 0.20f), new Color(0.45f, 0.45f, 0.5f), false);
            var spark = MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0.14f, 0.62f, 0f), new Vector3(0.22f, 0.22f, 0.22f), new Color(1f, 0.55f, 0.05f), true);
            AttachParticles(spark.transform, new Color(1f, 0.78f, 0.1f), new Color(1f, 0.2f, 0.05f), 0.12f, 1.4f, 28f, 0.08f, 0.8f);
            return root;
        }

        internal static GameObject BuildCursedPresentModel(Transform parent)
        {
            var root = new GameObject("Forge_CursedPresent3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 2.38f, 0f);
            Color red = new Color(0.92f, 0.16f, 0.24f);
            Color gold = new Color(1f, 0.82f, 0.12f);
            MakePart(PrimitiveType.Cube, root.transform, Vector3.zero, new Vector3(0.68f, 0.62f, 0.68f), red, false);
            MakePart(PrimitiveType.Cube, root.transform, Vector3.zero, new Vector3(0.72f, 0.66f, 0.16f), gold, true);
            MakePart(PrimitiveType.Cube, root.transform, Vector3.zero, new Vector3(0.16f, 0.66f, 0.72f), gold, true);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(-0.14f, 0.40f, 0f), new Vector3(0.22f, 0.16f, 0.16f), gold, true);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0.14f, 0.40f, 0f), new Vector3(0.22f, 0.16f, 0.16f), gold, true);
            AttachParticles(root.transform, gold, new Color(1f, 0.2f, 0.35f), 0.11f, 0.7f, 16f, 0.35f, 0.6f);
            return root;
        }

        internal static GameObject BuildIronBallModel(Transform parent)
        {
            var root = new GameObject("Forge_IronBall3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = Vector3.zero;
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0.95f, 0.42f, -0.55f), new Vector3(0.86f, 0.86f, 0.86f), new Color(0.16f, 0.18f, 0.22f), false);
            // 4 节铁链斜连脚踝
            for (int i = 1; i <= 4; i++)
            {
                float k = i / 5f;
                var link = MakePart(PrimitiveType.Cube, root.transform, new Vector3(0.95f * k, 0.22f + 0.2f * k, -0.55f * k), new Vector3(0.14f, 0.10f, 0.22f), new Color(0.45f, 0.48f, 0.52f), false);
                link.transform.localRotation = Quaternion.Euler(0f, -30f, i * 35f);
            }
            return root;
        }

        internal static GameObject BuildBountyMarker(Transform parent)
        {
            var root = new GameObject("Forge_Bounty3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 2.5f, 0f);
            // 悬空红金感叹号 + 环绕星点
            MakePart(PrimitiveType.Cube, root.transform, new Vector3(0f, 0.35f, 0f), new Vector3(0.18f, 0.55f, 0.18f), new Color(1f, 0.18f, 0.15f), true);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0f, -0.05f, 0f), new Vector3(0.20f, 0.20f, 0.20f), new Color(1f, 0.78f, 0.08f), true);
            BuildOrbitalMotes(root.transform, 0.1f, 0.65f, 4, new Color(1f, 0.28f, 0.2f), false);
            return root;
        }

        internal static GameObject BuildMeteorModel(Vector3 startPos)
        {
            var root = new GameObject("Forge_Meteor3D");
            root.transform.position = startPos;
            AttachToBoardWorld(root);
            var rock1 = MakePart(PrimitiveType.Cube, root.transform, Vector3.zero, new Vector3(1.6f, 1.5f, 1.7f), new Color(0.28f, 0.12f, 0.09f), false);
            rock1.transform.localRotation = Quaternion.Euler(25f, 40f, 15f);
            var rock2 = MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0.2f, -0.1f, 0.1f), new Vector3(1.9f, 1.75f, 1.85f), new Color(0.95f, 0.30f, 0.04f), true);
            AttachParticles(rock2.transform, new Color(1f, 0.68f, 0.08f), new Color(0.85f, 0.12f, 0.02f), 0.55f, 2.2f, 55f, 0.75f, 1.5f);
            return root;
        }

        internal static GameObject BuildRocketBoosterModel(Transform parent)
        {
            var root = new GameObject("Forge_RocketBooster3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 0.85f, -0.42f);
            root.transform.localRotation = Quaternion.Euler(12f, 0f, 0f);
            MakePart(PrimitiveType.Cylinder, root.transform, Vector3.zero, new Vector3(0.42f, 0.62f, 0.42f), new Color(0.92f, 0.22f, 0.14f), false);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0f, 0.62f, 0f), new Vector3(0.42f, 0.45f, 0.42f), new Color(0.98f, 0.85f, 0.2f), true);
            var nozzle = MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(0f, -0.62f, 0f), new Vector3(0.32f, 0.16f, 0.32f), new Color(0.2f, 0.22f, 0.25f), false);
            AttachParticles(nozzle.transform, new Color(1f, 0.72f, 0.08f), new Color(1f, 0.2f, 0.02f), 0.38f, 3.6f, 70f, 0.16f, -4.5f);
            AttachParticles(nozzle.transform, new Color(0.92f, 0.92f, 0.92f), new Color(0.4f, 0.4f, 0.4f), 0.52f, 1.5f, 30f, 0.22f, -2.0f);
            return root;
        }

        internal static GameObject BuildSpringShoesModel(Transform parent)
        {
            var root = new GameObject("Forge_SpringShoes3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 0.12f, 0f);
            Color gold = new Color(1f, 0.84f, 0.12f);
            for (int i = 0; i < 4; i++)
            {
                MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(-0.22f, i * 0.11f, 0f), new Vector3(0.28f, 0.03f, 0.28f), gold, true);
                MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(0.22f, i * 0.11f, 0f), new Vector3(0.28f, 0.03f, 0.28f), gold, true);
            }
            AttachParticles(root.transform, gold, Color.white, 0.14f, 1.2f, 24f, 0.4f, -0.8f);
            return root;
        }

        internal static GameObject BuildBoxingPunchModel(Vector3 startPos, Vector3 targetPos)
        {
            var root = new GameObject("Forge_BoxingPunch3D");
            root.transform.position = startPos;
            AttachToBoardWorld(root);
            var dir = targetPos - startPos;
            if (dir.sqrMagnitude > 0.01f) root.transform.rotation = Quaternion.LookRotation(dir.normalized);
            Color red = new Color(0.92f, 0.16f, 0.14f);
            Color metal = new Color(0.75f, 0.78f, 0.82f);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0f, 0f, 0.55f), new Vector3(0.95f, 0.85f, 1.05f), red, false);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0.38f, -0.1f, 0.35f), new Vector3(0.45f, 0.42f, 0.55f), red, false);
            MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(0f, 0f, -0.1f), new Vector3(0.55f, 0.22f, 0.55f), Color.white, false).transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            for (int i = 0; i < 4; i++)
                MakePart(PrimitiveType.Cube, root.transform, new Vector3(0f, 0f, -0.45f - i * 0.28f), new Vector3(0.24f, 0.24f, 0.14f), metal, false);
            return root;
        }

        internal static GameObject BuildRevolverCylinderModel(Transform parent)
        {
            var root = new GameObject("Forge_RevolverCylinder3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 2.55f, 0f);
            Color gold = new Color(0.98f, 0.78f, 0.12f);
            Color dark = new Color(0.14f, 0.14f, 0.18f);
            MakePart(PrimitiveType.Cylinder, root.transform, Vector3.zero, new Vector3(0.95f, 0.22f, 0.95f), gold, true);
            for (int i = 0; i < 6; i++)
            {
                float a = (i / 6f) * Mathf.PI * 2f;
                var col = (i == 0 || i == 3) ? new Color(1f, 0.22f, 0.12f) : dark;
                MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(Mathf.Cos(a) * 0.3f, 0.05f, Mathf.Sin(a) * 0.3f), new Vector3(0.18f, 0.24f, 0.18f), col, i == 0 || i == 3);
            }
            return root;
        }

        internal static GameObject BuildBlackHoleModel(Transform parent)
        {
            var root = new GameObject("Forge_BlackHole3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 2.8f, 0f);
            MakePart(PrimitiveType.Sphere, root.transform, Vector3.zero, new Vector3(1.35f, 1.35f, 1.35f), new Color(0.04f, 0.02f, 0.08f), false);
            var ring = BuildOrbitalMotes(root.transform, 0f, 1.65f, 12, new Color(0.65f, 0.22f, 1f), false);
            ring.transform.localRotation = Quaternion.Euler(28f, 0f, 15f);
            AttachParticles(root.transform, new Color(0.75f, 0.35f, 1f), new Color(0.2f, 0.05f, 0.5f), 0.25f, -2.5f, 45f, 2.2f, 0f);
            return root;
        }

        /// <summary>v4.4 棋盘隐形踩雷器 3D 地雷实体（扁平暗铁盘 + 脉动红光提示灯）</summary>
        internal static GameObject BuildMineModel(Vector3 worldPos)
        {
            var root = new GameObject("Forge_BoardMine3D");
            root.transform.position = worldPos + Vector3.up * 0.14f;
            AttachToBoardWorld(root);
            MakePart(PrimitiveType.Cylinder, root.transform, Vector3.zero, new Vector3(0.95f, 0.12f, 0.95f), new Color(0.16f, 0.17f, 0.20f), false);
            MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(0f, 0.08f, 0f), new Vector3(0.55f, 0.08f, 0.55f), new Color(0.32f, 0.34f, 0.38f), false);
            var blink = MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0f, 0.19f, 0f), new Vector3(0.22f, 0.22f, 0.22f), new Color(1f, 0.14f, 0.12f), true);
            blink.name = "MineBlink";
            return root;
        }

        /// <summary>v4.4 老千两极鬼骰子 3D 红蓝双面魔骰</summary>
        internal static GameObject BuildDiceModel(Transform parent)
        {
            var root = new GameObject("Forge_ExtremeDice3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 2.52f, 0f);
            MakePart(PrimitiveType.Cube, root.transform, Vector3.zero, new Vector3(0.62f, 0.62f, 0.62f), new Color(0.98f, 0.96f, 0.92f), false);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0f, 0.32f, 0f), new Vector3(0.16f, 0.06f, 0.16f), new Color(0.95f, 0.18f, 0.14f), true);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0f, -0.32f, 0f), new Vector3(0.16f, 0.06f, 0.16f), new Color(0.12f, 0.55f, 0.98f), true);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0.32f, 0f, 0f), new Vector3(0.06f, 0.16f, 0.16f), new Color(0.98f, 0.45f, 0.08f), true);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(-0.32f, 0f, 0f), new Vector3(0.06f, 0.16f, 0.16f), new Color(0.98f, 0.45f, 0.08f), true);
            return root;
        }

        /// <summary>v4.4 祸水东引替死稻草人 3D 护身替身偶</summary>
        internal static GameObject BuildDollModel(Transform parent)
        {
            var root = new GameObject("Forge_ScapegoatDoll3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0.85f, 1.35f, 0f);
            Color straw = new Color(0.96f, 0.78f, 0.25f);
            Color hat = new Color(0.75f, 0.32f, 0.12f);
            MakePart(PrimitiveType.Cylinder, root.transform, Vector3.zero, new Vector3(0.24f, 0.36f, 0.24f), straw, false);
            MakePart(PrimitiveType.Sphere, root.transform, new Vector3(0f, 0.42f, 0f), new Vector3(0.34f, 0.34f, 0.34f), straw, true);
            MakePart(PrimitiveType.Cube, root.transform, new Vector3(0f, 0.15f, 0f), new Vector3(0.76f, 0.10f, 0.12f), straw, false);
            MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(0f, 0.60f, 0f), new Vector3(0.46f, 0.06f, 0.46f), hat, false);
            AttachParticles(root.transform, straw, Color.white, 0.11f, 0.5f, 14f, 0.32f, 0.6f);
            return root;
        }

        /// <summary>v4.4 同命鸳鸯锁链：实时发光紫色灵魂连线 LineRenderer + 护心星环</summary>
        internal static GameObject BuildSoulBeam(Transform parent)
        {
            var root = new GameObject("Forge_SoulLinkBeam");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = Vector3.zero;
            var lr = root.AddComponent<LineRenderer>();
            lr.positionCount = 2;
            lr.startWidth = 0.16f;
            lr.endWidth = 0.16f;
            lr.useWorldSpace = true;
            var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Standard");
            var mat = new Material(sh);
            mat.color = new Color(0.78f, 0.22f, 1f, 0.92f);
            lr.material = mat;
            TrackMaterial(root, mat);
            lr.startColor = new Color(0.85f, 0.28f, 1f, 0.95f);
            lr.endColor = new Color(1f, 0.25f, 0.65f, 0.95f);
            BuildOrbitalMotes(root.transform, 1.35f, 0.8f, 4, new Color(0.82f, 0.25f, 1f), false);
            return root;
        }

        /// <summary>v4.4 命运疯人院 3D 炫彩大转盘</summary>
        internal static GameObject BuildChaosWheelModel(Transform parent)
        {
            var root = new GameObject("Forge_ChaosWheel3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 2.75f, 0f);
            Color[] palette =
            {
                new Color(1f, 0.25f, 0.35f),
                new Color(1f, 0.78f, 0.12f),
                new Color(0.18f, 0.85f, 0.55f),
                new Color(0.22f, 0.62f, 1f),
                new Color(0.78f, 0.28f, 1f),
            };
            MakePart(PrimitiveType.Cylinder, root.transform, Vector3.zero, new Vector3(1.35f, 0.14f, 1.35f), new Color(0.12f, 0.12f, 0.16f), false);
            for (int i = 0; i < 5; i++)
            {
                float a = (i / 5f) * Mathf.PI * 2f;
                MakePart(PrimitiveType.Sphere, root.transform, new Vector3(Mathf.Cos(a) * 0.45f, 0.12f, Mathf.Sin(a) * 0.45f), new Vector3(0.32f, 0.18f, 0.32f), palette[i], true);
            }
            AttachParticles(root.transform, new Color(1f, 0.35f, 0.75f), new Color(1f, 0.85f, 0.2f), 0.18f, 1.6f, 36f, 0.75f, 1.2f);
            return root;
        }

        /// <summary>v5.0 因果律反弹镜 3D 青银旋转晶体护盾</summary>
        internal static GameObject BuildReflectMirrorModel(Transform parent)
        {
            var root = new GameObject("Forge_ReflectMirror3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 1.2f, 0f);
            Color glass = new Color(0.22f, 0.88f, 1f);
            Color rim = new Color(0.95f, 0.98f, 1f);
            for (int i = 0; i < 3; i++)
            {
                float a = i * (Mathf.PI * 2f / 3f);
                Vector3 p = new Vector3(Mathf.Cos(a) * 0.95f, 0f, Mathf.Sin(a) * 0.95f);
                var pane = MakePart(PrimitiveType.Cube, root.transform, p, new Vector3(0.55f, 0.82f, 0.08f), glass, true);
                pane.transform.LookAt(root.transform.position);
                var frame = MakePart(PrimitiveType.Cube, root.transform, p + Vector3.up * 0.44f, new Vector3(0.62f, 0.08f, 0.12f), rim, false);
                frame.transform.LookAt(root.transform.position + Vector3.up * 0.44f);
            }
            AttachParticles(root.transform, glass, Color.white, 0.12f, 0.6f, 18f, 0.45f, 0.7f);
            return root;
        }

        /// <summary>v5.0 黑心过路费收费站 3D 金色双柱栏杆与旋转币标</summary>
        internal static GameObject BuildTollGateModel(Vector3 worldPos)
        {
            var root = new GameObject("Forge_TollGate3D");
            root.transform.position = worldPos + Vector3.up * 0.1f;
            AttachToBoardWorld(root);
            Color gold = new Color(1f, 0.78f, 0.12f);
            Color red = new Color(0.92f, 0.18f, 0.14f);
            MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(-0.75f, 0.65f, 0f), new Vector3(0.18f, 0.65f, 0.18f), gold, false);
            MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(0.75f, 0.65f, 0f), new Vector3(0.18f, 0.65f, 0.18f), gold, false);
            MakePart(PrimitiveType.Cube, root.transform, new Vector3(0f, 1.15f, 0f), new Vector3(1.7f, 0.16f, 0.16f), red, true);
            var sign = MakePart(PrimitiveType.Cylinder, root.transform, new Vector3(0f, 1.65f, 0f), new Vector3(0.55f, 0.08f, 0.55f), gold, true);
            sign.name = "TollSign";
            sign.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            return root;
        }

        /// <summary>v5.0 倒车请注意魔咒 3D 旋转红黄警示牌</summary>
        internal static GameObject BuildReverseSignModel(Transform parent)
        {
            var root = new GameObject("Forge_ReverseSign3D");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(0f, 2.55f, 0f);
            MakePart(PrimitiveType.Cube, root.transform, Vector3.zero, new Vector3(0.95f, 0.24f, 0.18f), new Color(1f, 0.22f, 0.18f), true);
            MakePart(PrimitiveType.Cube, root.transform, new Vector3(-0.55f, 0f, 0f), new Vector3(0.35f, 0.45f, 0.22f), new Color(1f, 0.82f, 0.12f), true);
            return root;
        }
    }

    // ============================ 道具效果执行引擎（全程联动镜头导演！） ============================
    public class ForgeItem : Item
    {
        public string kind = "chicken_curse";
        public int amount = 5;
        public int secondaryAmount = 1;
        public string targetMode = "auto";
        public List<ForgeEffectStep> comboEffects = null;

        internal static bool IsAsyncDisplacementKind(string k)
        {
            switch (k ?? "")
            {
                case "warp_goal":
                case "sky_drop":
                case "arc_yeet":
                case "boing_bounce":
                case "teleport":
                case "swap":
                case "chaos_swap":
                case "black_hole":
                case "meteor_slam":
                case "ragdoll_launch":
                case "banish_start":
                case "russian_roulette":
                case "gamble_gold":
                case "key_rain":
                case "chaos_roulette":
                case "move_goal":
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsSymmetricSwapKind(string k)
        {
            return k == "swap" || k == "hp_swap" || k == "soul_link";
        }

        /// <summary>
        /// M01: 全图攻击类道具（核爆/全场跳过/全场禁魔/全场吸金/均富扣钱/黑洞）命中佩戴反弹镜的玩家时：
        /// 佩戴者完全免疫本次全图效果，并消耗反弹镜把反噬弹回施法者；其他未戴镜的对手仍正常受击。
        /// </summary>
        private static bool TryReflectGlobalHit(BoardPlayer caster, BoardPlayer victim, string effectLabel, Action<BoardPlayer> bounceToCaster)
        {
            if (victim == null || victim == caster || !TurnStatusManager.TryConsumeSpellReflect(victim)) return false;
            NativeAssetVault.EnsureHarvested();
            NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? victim.blinkClip, victim.MidPoint, 1.1f, 0.85f);
            NativeAssetVault.SpawnImpact(victim.MidPoint, 1.0f);
            string vName = victim.GamePlayer != null ? victim.GamePlayer.Name : "玩家";
            ForgeDiagnostics.Record("DamageBlock", "reason=SpellReflect victim=" + vName + " effect=" + effectLabel);
            NativeAssetVault.PopWorldText(victim, "反弹镜免疫" + effectLabel + "!", WorldTextType.Heal, 2.0f);
            if (caster != null && caster.LocalHealth > 0 && caster.PlayerState != BoardPlayerState.Dead && caster.PlayerState != BoardPlayerState.Dying)
            {
                NativeAssetVault.PopWorldText(caster, "遭" + vName + "反弹镜反噬!", WorldTextType.Damage, 2.0f);
                if (bounceToCaster != null) bounceToCaster(caster);
            }
            return true;
        }

        /// <summary>P0-10: 2v2 团队模式下按 GameTeam 去重代表玩家，杜绝共享钥匙/背包被逐人重复扣缴或互相覆盖</summary>
        internal static List<BoardPlayer> DedupeByTeamIfTeamMode(List<BoardPlayer> players)
        {
            if (players == null) return new List<BoardPlayer>();
            if (!GameManager.PlayingTeamMode) return new List<BoardPlayer>(players);
            var seenTeams = new HashSet<GameTeam>();
            var deduped = new List<BoardPlayer>();
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null) continue;
                var team = p.GamePlayer != null ? p.GamePlayer.GameTeam : null;
                if (team == null || seenTeams.Add(team))
                    deduped.Add(p);
            }
            return deduped;
        }

        public override ItemAIUse GetTarget(BoardPlayer user)
        {
            var plan = EvaluateAIUse(user, kind, amount, secondaryAmount, targetMode, comboEffects);
            // D03: 原生 GameBoardController.Update 在团队模式下会把 player == 队友(含自己) 的 ItemAIUse 直接忽略，
            // 对自身/全图类技能改传 player=null 即可安全绕过原生队友误判、保留战术优先级！
            if (plan != null && GameManager.PlayingTeamMode && plan.player == user)
                return new ItemAIUse(null, plan.priority);
            return plan;
        }

        /// <summary>
        /// Batch 4 + P1-07 原生级 AI 智能战术评估引擎：兼顾主效果与复合连招子步骤评分
        /// </summary>
        internal static ItemAIUse EvaluateAIUse(BoardPlayer user, string k, int amt, int sec, string tMode, List<ForgeEffectStep> comboSteps = null)
        {
            var plan = EvaluateAIUseTactical(user, k, amt, sec, tMode);
            if (comboSteps != null && comboSteps.Count > 0)
            {
                float bonus = 0f;
                ItemAIUse fallbackStepPlan = null;
                for (int i = 0; i < comboSteps.Count && i < 2; i++)
                {
                    var st = comboSteps[i];
                    if (st == null || string.IsNullOrEmpty(st.kind)) continue;
                    var sp = EvaluateAIUseTactical(user, st.kind, st.amount, st.secondaryAmount, string.IsNullOrEmpty(st.target) ? "auto" : st.target);
                    if (sp != null)
                    {
                        float weight = Mathf.Clamp(st.chance <= 0 ? 100 : st.chance, 1, 100) / 100f;
                        bonus += sp.priority * 0.35f * weight;
                        if (fallbackStepPlan == null) fallbackStepPlan = sp;
                    }
                }
                if (plan == null && fallbackStepPlan != null)
                    plan = new ItemAIUse(fallbackStepPlan.player, Mathf.Clamp(fallbackStepPlan.priority * 0.85f, 0.5f, 5f));
                else if (plan != null && bonus > 0f)
                    plan = new ItemAIUse(plan.player, Mathf.Clamp(plan.priority + bonus, 0.5f, 5f));
            }
            if (plan == null || tMode == "manual" || ForgeAimSession.IsSelfKind(k, "auto") || ForgeAimSession.IsGlobalKind(k)) return plan;
            var board = GameManager.Board;
            var others = board != null && board.BoardPlayers != null ? board.BoardPlayers.Where(p => IsHostileTarget(user, p)).ToList() : new List<BoardPlayer>();
            var target = PickConditionTarget(user, others, tMode, k);
            return target != null ? new ItemAIUse(target, plan.priority) : null;
        }

        private static ItemAIUse EvaluateAIUseTactical(BoardPlayer user, string k, int amt, int sec, string tMode)
        {
            try
            {
                if (user == null) return null;
                var board = GameManager.Board;
                if (board == null || board.BoardPlayers == null) return null;
                var all = board.BoardPlayers.Where(p => IsAvailableTarget(p)).ToList();
                var others = all.Where(p => IsHostileTarget(user, p)).ToList();
                if (others.Count == 0 && !ForgeAimSession.IsSelfKind(k ?? "", tMode ?? "auto")) return null;

                var leader = PickConditionTarget(user, others, "leader", k);
                var richest = PickConditionTarget(user, others, "richest", k);
                var lowestHp = PickConditionTarget(user, others, "lowest_hp", k);
                var goal = BoardNavigationHelper.GetRealGoalNode(board);

                // 找到离宝箱最近的对手（用于换位/流放/踹飞等高价值破坏）
                BoardPlayer closestToGoal = leader;
                if (goal != null && others.Count > 0)
                {
                    closestToGoal = others
                        .OrderBy(p => (p.CurrentNode != null) ? Vector3.Distance(p.CurrentNode.transform.position, goal.transform.position) : Vector3.Distance(p.transform.position, goal.transform.position))
                        .ThenBy(p => TurnStatusManager.KeyOf(p))
                        .FirstOrDefault() ?? leader;
                }

                switch (k ?? "")
                {
                    case "warp_goal":
                        if (goal == null) return null;
                        if (user.Gold >= 40) return new ItemAIUse(user, 2.95f); // 够钥匙直接火箭冲箱！
                        if (Vector3.Distance(user.transform.position, goal.transform.position) > 22f && user.Gold >= 30)
                            return new ItemAIUse(user, 1.35f);
                        return null;

                    case "trophy_steal":
                        if (leader != null && leader.GoalScore >= Mathf.Max(1, amt))
                            return new ItemAIUse(leader, 2.8f);
                        return null;

                    case "trophy":
                        if (leader != null && leader.GoalScore >= 1)
                            return new ItemAIUse(leader, 2.3f);
                        return null;

                    case "execute":
                        {
                            int threshold = amt <= 0 ? 10 : amt;
                            if (lowestHp != null && lowestHp.LocalHealth <= threshold)
                                return new ItemAIUse(lowestHp, 2.65f);
                            return null;
                        }

                    case "heal":
                    case "full_heal":
                        if (user.LocalHealth <= 14) return new ItemAIUse(user, 2.35f);
                        if (user.LocalHealth <= 20) return new ItemAIUse(user, 1.15f);
                        return null;

                    case "shield":
                    case "cleanse":
                        if (TurnStatusManager.HasNegativeStatus(user) || user.ItemsDisabled || user.TurnSkip > 0 || TurnStatusManager.HasActiveStatus(user, "turn_skip"))
                            return new ItemAIUse(user, 2.45f);
                        if (user.LocalHealth <= 16) return new ItemAIUse(user, 1.65f);
                        return null;

                    case "tax_redistribute":
                        {
                            int avg = all.Count > 0 ? all.Sum(p => Mathf.Max(0, p.Gold)) / all.Count : 0;
                            if (user.Gold < avg - 3) return new ItemAIUse(user, 2.05f);
                            return null;
                        }

                    case "robin_hood":
                        if (richest != null && richest != user && richest.Gold >= 15 && user.Gold < richest.Gold)
                            return new ItemAIUse(richest, 1.65f);
                        return null;

                    case "blood_pact":
                        if (user.LocalHealth >= 16 && user.Gold >= 15 && user.Gold < 40)
                            return new ItemAIUse(user, 1.85f);
                        return null;

                    case "swap":
                        if (goal != null && closestToGoal != null)
                        {
                            float myDist = Vector3.Distance(user.transform.position, goal.transform.position);
                            float hisDist = Vector3.Distance(closestToGoal.transform.position, goal.transform.position);
                            if (hisDist + 8f < myDist) return new ItemAIUse(closestToGoal, 2.25f);
                        }
                        return null;

                    case "banish_start":
                    case "arc_yeet":
                        if (closestToGoal != null) return new ItemAIUse(closestToGoal, 1.95f);
                        return null;

                    case "rocket_boots":
                        if (user.Gold >= 35) return new ItemAIUse(user, 2.15f);
                        return new ItemAIUse(user, 1.25f);

                    case "ghost_cloak":
                    case "thorns_armor":
                        if (user.Gold >= 30 || user.LocalHealth <= 18) return new ItemAIUse(user, 1.75f);
                        return new ItemAIUse(user, 1.05f);

                    case "steal":
                    case "burn_gold":
                    case "drain":
                    case "shrink_ant":
                    case "tornado_spin":
                        if (richest != null && richest.Gold >= 8) return new ItemAIUse(richest, 1.75f);
                        return null;

                    case "rob_item":
                        if (richest != null && richest.inventory != null)
                        {
                            bool hasAny = false;
                            for (int i = 0; i < richest.inventory.Length; i++)
                                if (richest.inventory[i] > 0) { hasAny = true; break; }
                            if (hasAny) return new ItemAIUse(richest, 1.8f);
                        }
                        return null;

                    case "nuke":
                        if (user.LocalHealth >= 14 && others.Count >= 2) return new ItemAIUse(user, 1.55f);
                        return null;

                    case "teleport":
                        if (goal != null && Vector3.Distance(user.transform.position, goal.transform.position) > 24f)
                            return new ItemAIUse(user, 1.15f);
                        return null;

                    case "hp_swap":
                        {
                            var healthiest = PickConditionTarget(user, others, "highest_hp", k);
                            if (healthiest != null && healthiest.LocalHealth >= user.LocalHealth + 8)
                                return new ItemAIUse(healthiest, 2.55f);
                            return null;
                        }

                    case "scapegoat_doll":
                        if (TurnStatusManager.HasNegativeStatus(user) || user.LocalHealth <= 18 || user.Gold >= 30)
                            return new ItemAIUse(user, 2.1f);
                        return new ItemAIUse(user, 1.2f);

                    case "soul_link":
                        if (leader != null) return new ItemAIUse(leader, 1.95f);
                        return null;

                    case "board_mine":
                        return new ItemAIUse(user, 1.55f);

                    case "hitchhike_leash":
                        if (closestToGoal != null) return new ItemAIUse(closestToGoal, 2.05f);
                        return null;

                    case "bag_shuffle":
                        {
                            int myItems = 0;
                            if (user.inventory != null)
                                for (int i = 0; i < user.inventory.Length; i++) myItems += user.inventory[i];
                            if (myItems <= 2) return new ItemAIUse(user, 2.0f);
                            return null;
                        }

                    case "item_clone":
                        {
                            BoardPlayer loaded = null;
                            int bestCount = 0;
                            foreach (var p in others)
                            {
                                if (p == null || p.inventory == null) continue;
                                int cnt = 0;
                                for (int i = 0; i < p.inventory.Length; i++) cnt += p.inventory[i];
                                if (cnt > bestCount) { bestCount = cnt; loaded = p; }
                            }
                            if (loaded != null && bestCount > 0)
                                return new ItemAIUse(loaded, 2.15f);
                            return null;
                        }

                    case "extreme_dice":
                        if (closestToGoal != null) return new ItemAIUse(closestToGoal, 1.85f);
                        return null;

                    case "key_rain":
                        if (richest != null && richest.Gold >= 25 && user.Gold < richest.Gold)
                            return new ItemAIUse(user, 1.9f);
                        return null;

                    case "key_parasite":
                        if (richest != null && richest.Gold >= 12) return new ItemAIUse(richest, 1.95f);
                        return null;

                    case "chaos_roulette":
                        return new ItemAIUse(user, 1.75f);

                    case "spell_reflect":
                        if (user.GoalScore >= 1 || user.Gold >= 25) return new ItemAIUse(user, 2.05f);
                        return new ItemAIUse(user, 1.35f);

                    case "exact_dice":
                        if (goal != null) return new ItemAIUse(user, 2.15f);
                        return new ItemAIUse(user, 1.35f);

                    case "trojan_item":
                        if (leader != null) return new ItemAIUse(leader, 1.9f);
                        return null;

                    case "toll_gate":
                        return new ItemAIUse(user, 1.7f);

                    case "move_goal":
                        if (goal != null && closestToGoal != null && Vector3.Distance(closestToGoal.transform.position, goal.transform.position) < 16f)
                            return new ItemAIUse(user, 2.55f);
                        return null;

                    case "extra_turn":
                        return new ItemAIUse(user, 2.4f);

                    case "minigame_wager":
                        return new ItemAIUse(user, 1.65f);

                    case "reverse_move":
                        if (closestToGoal != null) return new ItemAIUse(closestToGoal, 2.1f);
                        return null;

                    default:
                        {
                            var chosen = tMode == "manual" ? (closestToGoal ?? leader) : PickConditionTarget(user, others, tMode, k);
                            return new ItemAIUse(chosen != null ? (BoardActor)chosen : user, 1.55f);
                        }
                }
            }
            catch { return null; }
        }

        protected override void Use(int seed)
        {
            base.Use(seed);
            try
            {
                var self = player != null ? player.BoardObject : null;
                if (self != null)
                {
                    ForgeDiagnostics.RecordItemUse(self, kind, kind, 0, null);
                    Execute(self, null);
                }
            }
            catch (Exception e)
            {
                ForgeDiagnostics.RecordException("ForgeItem.Use(" + kind + ")", e);
                ItemForgePlugin.Log.LogError("[ItemForge] 使用失败 (" + kind + "): " + e);
            }
            Finish(true);
        }

        internal static void ExecuteWithExplicitTarget(BoardPlayer self, ForgeDef def, BoardPlayer explicitTarget)
        {
            if (self == null || def == null) return;
            try
            {
                ForgeDiagnostics.RecordItemUse(self, def.kind, def.name, def.id, explicitTarget);
                var tmpGo = new GameObject("ForgeExecRunner");
                var runner = tmpGo.AddComponent<ForgeItem>();
                runner.kind = def.kind ?? "chicken_curse";
                runner.amount = def.amount;
                runner.secondaryAmount = def.secondaryAmount;
                runner.targetMode = string.IsNullOrEmpty(def.target) ? "auto" : def.target;
                runner.comboEffects = def.comboEffects;
                runner.Execute(self, explicitTarget);
                UnityEngine.Object.Destroy(tmpGo, 0.2f);
            }
            catch (Exception e)
            {
                ForgeDiagnostics.RecordException("ForgeItem.ExecuteWithExplicitTarget(" + def.kind + ")", e);
                ItemForgePlugin.Log.LogError("[ItemForge] 释放失败 (" + def.kind + "): " + e);
            }
        }

        private void Execute(BoardPlayer self, BoardPlayer explicitTarget)
        {
            BoardPlayer reflectedOwner = null;
            bool usedAsync = ExecuteStepWithReflect(
                self,
                explicitTarget,
                new ForgeEffectStep
                {
                    kind = this.kind,
                    amount = this.amount,
                    secondaryAmount = this.secondaryAmount,
                    target = this.targetMode,
                    chance = 100
                },
                false,
                false,
                ref reflectedOwner,
                0
            );

            if (comboEffects == null || comboEffects.Count == 0) return;
            var pending = new List<ForgeEffectStep>();
            int maxExtra = Mathf.Min(2, comboEffects.Count);
            for (int i = 0; i < maxExtra; i++)
            {
                var step = comboEffects[i];
                if (step == null || string.IsNullOrEmpty(step.kind)) continue;
                int chance = Mathf.Clamp(step.chance <= 0 ? 100 : step.chance, 1, 100);
                if (chance < 100)
                {
                    int roll = ForgeRand.Range(0, 100);
                    if (roll >= chance)
                    {
                        NativeAssetVault.PopWorldText(self, "连招未触发 (" + chance + "%)", WorldTextType.Static, 1.4f);
                        continue;
                    }
                }
                bool isAsync = IsAsyncDisplacementKind(step.kind);
                if (usedAsync && isAsync)
                {
                    ItemForgePlugin.Log.LogWarning("[ItemForge] 跳过冲突的附加位移演出 step.kind=" + step.kind);
                    continue;
                }
                pending.Add(step);
                if (isAsync) usedAsync = true;
            }
            if (pending.Count == 0) return;

            // P1-07: 若主效果是异步位移演出，将后续同步连招延迟到异步演出稳定后再执行，避免第 0 帧 FocusTarget 抢镜
            if (IsAsyncDisplacementKind(this.kind))
            {
                int deferredSeed = ForgeRand.NextSeed();
                ItemForgePlugin.RunFX(CoRunDeferredComboSteps(self, explicitTarget, pending, reflectedOwner, deferredSeed));
                return;
            }
            RunComboStepsNow(self, explicitTarget, pending, reflectedOwner, usedAsync);
        }

        private void RunComboStepsNow(BoardPlayer self, BoardPlayer explicitTarget, List<ForgeEffectStep> steps, BoardPlayer reflectedOwner, bool usedAsync)
        {
            var board = GameManager.Board;
            var others = board != null && board.BoardPlayers != null
                ? board.BoardPlayers.Where(p => IsHostileTarget(self, p)).ToList()
                : new List<BoardPlayer>();

            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                string stTarget = string.IsNullOrEmpty(step.target) ? "auto" : step.target;
                // R-03: 延迟连招执行前复核显式目标存活态，避免前段击杀后对尸体继续触发单体位移/控制
                if (stTarget == "manual" && explicitTarget != null && !IsAvailableTarget(explicitTarget) &&
                    !ForgeAimSession.IsGlobalKind(step.kind) && !ForgeAimSession.IsSelfKind(step.kind, stTarget))
                {
                    continue;
                }
                // P1-07: 仅当该子步骤确实瞄准同一被反弹目标 reflectedOwner 时才同步反弹，不误伤指向其他玩家的子步骤
                if (reflectedOwner != null && !ForgeAimSession.IsGlobalKind(step.kind) && !ForgeAimSession.IsSelfKind(step.kind, stTarget))
                {
                    var intended = stTarget == "manual" && IsAvailableTarget(explicitTarget)
                        ? explicitTarget
                        : PickConditionTarget(self, others, stTarget, step.kind);
                    if (intended == reflectedOwner)
                    {
                        if (IsSymmetricSwapKind(step.kind)) continue;
                        var bounced = new ForgeEffectStep
                        {
                            kind = step.kind,
                            amount = step.amount,
                            secondaryAmount = step.secondaryAmount,
                            target = "manual",
                            chance = 100
                        };
                        BoardPlayer dummy = null;
                        if (ExecuteStepWithReflect(reflectedOwner, self, bounced, true, usedAsync, ref dummy, i + 1))
                            usedAsync = true;
                        continue;
                    }
                }
                if (ExecuteStepWithReflect(self, explicitTarget, step, false, usedAsync, ref reflectedOwner, i + 1))
                    usedAsync = true;
            }
        }

        private static IEnumerator CoRunDeferredComboSteps(BoardPlayer self, BoardPlayer explicitTarget, List<ForgeEffectStep> steps, BoardPlayer reflectedOwner, int seed)
        {
            int epoch = BoardNavigationHelper.TurnActionEpoch;
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            try
            {
                yield return new WaitForSecondsRealtime(0.55f);
                if (fxGen != BoardNavigationHelper.SessionGeneration || epoch != BoardNavigationHelper.TurnActionEpoch)
                    yield break;
                float wait = 0f;
                // P1-4: 若玩家正在原生宝箱/商店交互弹窗中，延长等待上限至 36 秒，绝不超时硬插破坏原生交互会话
                while (wait < 36f && fxGen == BoardNavigationHelper.SessionGeneration && epoch == BoardNavigationHelper.TurnActionEpoch)
                {
                    bool otherBusy = BoardNavigationHelper.ActiveAsyncEffects > 1 ||
                                     BoardNavigationHelper.IsForgeInteractionActive ||
                                     (self != null && (self.IsInInteractionSession ||
                                         self.PlayerState == BoardPlayerState.MoveArc ||
                                         self.PlayerState == BoardPlayerState.MoveJump ||
                                         self.PlayerState == BoardPlayerState.MoveTeleport ||
                                         self.PlayerState == BoardPlayerState.Ragdolling ||
                                         self.PlayerState == BoardPlayerState.Interacting ||
                                         self.PlayerState == BoardPlayerState.MakingInteractionChoice));
                    if (!otherBusy) break;
                    wait += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (fxGen != BoardNavigationHelper.SessionGeneration || epoch != BoardNavigationHelper.TurnActionEpoch)
                    yield break;
                if (self == null || self.IsInInteractionSession || self.LocalHealth <= 0 || self.PlayerState == BoardPlayerState.Dead || self.PlayerState == BoardPlayerState.Dying)
                    yield break;
                var tmpGo = new GameObject("ForgeDeferredCombo");
                try
                {
                    var runner = tmpGo.AddComponent<ForgeItem>();
                    ForgeRand.BeginSeed(seed);
                    try { runner.RunComboStepsNow(self, explicitTarget, steps, reflectedOwner, true); }
                    finally { ForgeRand.EndSeed(); }
                }
                finally
                {
                    UnityEngine.Object.Destroy(tmpGo, 0.2f);
                }
            }
            finally
            {
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        private bool ExecuteStepWithReflect(BoardPlayer self, BoardPlayer explicitTarget, ForgeEffectStep step, bool isReflected, bool asyncAlreadyUsed, ref BoardPlayer reflectedBy, int stepIndex = 0)
        {
            if (self == null || step == null || string.IsNullOrEmpty(step.kind)) return false;
            string prevKind = this.kind;
            int prevAmt = this.amount;
            int prevSec = this.secondaryAmount;
            string prevTarget = this.targetMode;
            try
            {
                this.kind = step.kind;
                this.amount = step.amount;
                this.secondaryAmount = step.secondaryAmount;
                this.targetMode = string.IsNullOrEmpty(step.target) ? "auto" : step.target;

                BoardPlayer resolvedSingleTarget = explicitTarget;
                bool lockResolvedTarget = false;

                // v5.0 因果律反弹镜 + Phase 1 房主预解析目标锁定 + P1-1 原生大礼盒保护
                if (!ForgeAimSession.IsGlobalKind(this.kind) && !ForgeAimSession.IsSelfKind(this.kind, this.targetMode))
                {
                    var board = GameManager.Board;
                    var others = board != null && board.BoardPlayers != null
                        ? board.BoardPlayers.Where(p => IsHostileTarget(self, p)).ToList()
                        : new List<BoardPlayer>();
                    BoardPlayer intended;
                    if (isReflected)
                    {
                        intended = IsAvailableTarget(explicitTarget) ? explicitTarget : null;
                    }
                    else
                    {
                        intended = ForgeDecisionTape.ResolvePlayer("s" + stepIndex + "_target", delegate
                        {
                            return this.targetMode == "manual" && IsAvailableTarget(explicitTarget)
                                ? explicitTarget
                                : PickConditionTarget(self, others, this.targetMode, this.kind);
                        });
                    }
                    if (intended != null)
                    {
                        resolvedSingleTarget = intended;
                        lockResolvedTarget = true;
                    }
                    // P1-1: 躲在原生大礼盒(PresentScript)内的对手免疫所有单体负面技能/位移/偷盗/木马
                    if (intended != null && intended != self && intended.PresentScript != null)
                    {
                        ChaosVisuals.PlayPitchedClip(intended.blinkClip, intended.MidPoint, 1.35f, 0.85f);
                        NativeAssetVault.PopWorldText(intended, "大礼盒护盾免受影响!", WorldTextType.SwiftShootersGood, 1.8f);
                        ForgeDiagnostics.Record("DamageBlock", "reason=NativePresent kind=" + this.kind + " victim=" + (intended.GamePlayer != null ? intended.GamePlayer.Name : "player"));
                        return false;
                    }
                    if (!isReflected && this.kind != "spell_reflect" && intended != null && intended != self && TurnStatusManager.TryConsumeSpellReflect(intended))
                    {
                        reflectedBy = intended;
                        string tName = intended.GamePlayer != null ? intended.GamePlayer.Name : "玩家";
                        string sName = self.GamePlayer != null ? self.GamePlayer.Name : "施法者";
                        NativeAssetVault.EnsureHarvested();
                        NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? intended.blinkClip, intended.MidPoint, 1.35f, 1.0f);
                        NativeAssetVault.SpawnImpact(intended.MidPoint, 1.1f);
                        // X04: 对称互换/共享类（换位/血条互换/同命锁链）绝不反手再换一次，直接抵消并反震施法者掉钥匙！
                        if (IsSymmetricSwapKind(this.kind))
                        {
                            int recoil = Mathf.Min(4, Mathf.Max(0, self.Gold));
                            if (recoil > 0) self.RemoveGold(recoil, true, true);
                            NativeAssetVault.ShowBanner("因果律抵消! " + tName + " 震碎了 " + sName + " 的对称技能!", LargeTextType.Neutral, 2.3f);
                            NativeAssetVault.PopWorldText(intended, "反弹镜完全抵消!", WorldTextType.Heal, 2.0f);
                            NativeAssetVault.PopWorldText(self, recoil > 0 ? ("遭反震 -" + recoil + " 钥匙!") : "技能被弹碎无效!", WorldTextType.Damage, 2.0f);
                            return false;
                        }
                        NativeAssetVault.ShowBanner("因果律反弹! " + tName + " 将技能原样弹回给 " + sName + "!", LargeTextType.Neutral, 2.3f);
                        NativeAssetVault.PopWorldText(intended, "反弹镜生效!", WorldTextType.Heal, 2.0f);
                        NativeAssetVault.PopWorldText(self, "遭反弹自食其果!", WorldTextType.Damage, 2.0f);
                        var reflectedStep = new ForgeEffectStep
                        {
                            kind = step.kind,
                            amount = step.amount,
                            secondaryAmount = step.secondaryAmount,
                            target = "manual",
                            chance = 100
                        };
                        BoardPlayer nested = null;
                        return ExecuteStepWithReflect(intended, self, reflectedStep, true, asyncAlreadyUsed, ref nested, stepIndex);
                    }
                }

                if (lockResolvedTarget)
                    this.targetMode = "manual";
                ExecuteCore(self, resolvedSingleTarget);
                return IsAsyncDisplacementKind(this.kind);
            }
            finally
            {
                this.kind = prevKind;
                this.amount = prevAmt;
                this.secondaryAmount = prevSec;
                this.targetMode = prevTarget;
            }
        }

        private void ExecuteCore(BoardPlayer self, BoardPlayer explicitTarget)
        {
            var board = GameManager.Board;
            var all = board != null && board.BoardPlayers != null
                ? board.BoardPlayers.Where(p => IsAvailableTarget(p)).ToList()
                : new List<BoardPlayer>();
            var others = all.Where(p => IsHostileTarget(self, p)).ToList();

            Func<string, BoardPlayer> targetOf = (fallback) =>
                targetMode == "self" ? self :
                targetMode == "manual" && IsAvailableTarget(explicitTarget) ? explicitTarget : PickConditionTarget(self, others, targetMode, kind, fallback);

            switch (kind)
            {
                case "chicken_curse":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            int turns = secondaryAmount > 0 ? secondaryAmount : 1;
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.8f, 1.05f, 45f, 0.35f);
                            if (EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 14f).Outcome == DefenseOutcome.Proceed)
                            {
                                t.PlayTeleportFX(true);
                                ChaosVisuals.PlayPitchedClip(self.turnFailedClip, t.transform.position, 2.0f, 1f);
                                TurnStatusManager.ApplyStatus(t, self, "chicken", turns, Mathf.Max(0, amount));
                                NativeAssetVault.PopWorldText(t, "咯咯变鸡 (" + turns + "轮)!", WorldTextType.Damage, 2.0f);
                            }
                        }
                        break;
                    }

                case "flatten_pancake":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.05f, 45f, 0.65f);
                            NativeAssetVault.EnsureHarvested();
                            NativeAssetVault.PlayClip(NativeAssetVault.SwingClip, t.MidPoint, 0.9f, 0.95f);
                            var defDec = EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 18f);
                            if (defDec.Outcome == DefenseOutcome.Proceed)
                            {
                                int turns = secondaryAmount > 0 ? secondaryAmount : 1;
                                NativeAssetVault.SpawnImpact(t.MidPoint, 1.0f);
                                Hurt(self, t, Mathf.Max(1, amount));
                                TurnStatusManager.ApplyStatus(t, self, "pancake", turns, 2);
                                NativeAssetVault.PopWorldText(t, "压扁纸片 (" + turns + "轮)!", WorldTextType.Damage, 2.0f);
                            }
                        }
                        break;
                    }

                case "shrink_ant":
                    {
                        var t = targetOf("richest");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 0.95f, 45f, 0.25f);
                            NativeAssetVault.EnsureHarvested();
                            if (EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 14f).Outcome == DefenseOutcome.Proceed)
                            {
                                int turns = secondaryAmount > 0 ? secondaryAmount : 2;
                                int steal = Mathf.Min(Mathf.Max(0, amount), Mathf.Max(0, t.Gold));
                                if (steal > 0)
                                {
                                    t.RemoveGold(steal, true, false);
                                    self.GiveGold(steal, true);
                                    NativeAssetVault.SpawnFlyingKeys(t.MidPoint, self.MidPoint, steal);
                                }
                                NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? self.blinkClip, t.transform.position, 1.85f, 0.9f);
                                TurnStatusManager.ApplyStatus(t, self, "shrink", turns, 3);
                                NativeAssetVault.PopWorldText(t, "蚂蚁缩小 (" + turns + "轮)!", WorldTextType.Damage, 2.0f);
                            }
                        }
                        break;
                    }

                case "iron_ball":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.5f, 1.05f, 45f, 0.45f);
                            NativeAssetVault.EnsureHarvested();
                            if (EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 16f).Outcome == DefenseOutcome.Proceed)
                            {
                                int maxStep = amount > 0 ? amount : 2;
                                int turns = secondaryAmount > 0 ? secondaryAmount : 2;
                                NativeAssetVault.SpawnImpact(t.transform.position, 0.85f);
                                NativeAssetVault.PlayClip(NativeAssetVault.PunchImpactClip ?? self.sfxBloodyDamage, t.transform.position, 0.55f, 0.95f);
                                TurnStatusManager.ApplyStatus(t, self, "iron_ball", turns, maxStep);
                                NativeAssetVault.PopWorldText(t, "铁球锁脚 ≤" + maxStep + "格!", WorldTextType.Damage, 2.0f);
                            }
                        }
                        break;
                    }

                case "rocket_boots":
                    {
                        int mult = amount > 1 ? amount : 2;
                        int turns = secondaryAmount > 0 ? secondaryAmount : 1;
                        BoardCameraDirector.FocusTarget(self, self.transform, 1.1f, 0.95f, 45f, 0.2f);
                        NativeAssetVault.EnsureHarvested();
                        NativeAssetVault.PlayClip(NativeAssetVault.RocketClip, self.MidPoint, 1.25f, 0.7f);
                        self.PlayTeleportFX(true);
                        TurnStatusManager.ApplyStatus(self, self, "rocket_boots", turns, mult);
                        NativeAssetVault.PopWorldText(self, "火箭推进 ×" + mult + "!", WorldTextType.GiveGold, 1.9f);
                        break;
                    }

                case "thorns_armor":
                    {
                        int turns = secondaryAmount > 0 ? secondaryAmount : 2;
                        BoardCameraDirector.FocusTarget(self, self.transform, 1.1f, 0.95f, 45f, 0.2f);
                        if (amount > 0) self.ApplyHeal(amount);
                        self.PlayTeleportFX(true);
                        TurnStatusManager.ApplyStatus(self, self, "thorns", turns, 0);
                        NativeAssetVault.PopWorldText(self, "荆棘反伤 (" + turns + "轮)!", WorldTextType.Heal, 1.9f);
                        break;
                    }

                case "bounty_mark":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.08f, 45f, 0.35f);
                            int bonusDmg = amount > 0 ? amount : 3;
                            int turns = secondaryAmount > 0 ? secondaryAmount : 2;
                            t.PlayTeleportFX(true);
                            ChaosVisuals.PlayPitchedClip(self.turnFailedClip, t.MidPoint, 1.15f, 0.95f);
                            TurnStatusManager.ApplyStatus(t, self, "bounty", turns, bonusDmg);
                            NativeAssetVault.PopWorldText(t, "全场通缉! 打他+3钥匙", WorldTextType.Damage, 2.1f);
                        }
                        break;
                    }

                case "tornado_spin":
                    {
                        var t = targetOf("richest");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.7f, 1.05f, 45f, 0.35f);
                            NativeAssetVault.EnsureHarvested();
                            if (EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 14f).Outcome == DefenseOutcome.Proceed)
                            {
                                int turns = secondaryAmount > 0 ? secondaryAmount : 1;
                                t.PlayTeleportFX(true);
                                NativeAssetVault.PlayClip(NativeAssetVault.WooshClip, t.MidPoint, 1.25f, 0.9f);
                                TurnStatusManager.ApplyStatus(t, self, "tornado", turns, Mathf.Max(0, amount));
                                NativeAssetVault.PopWorldText(t, "疯癫陀螺 (" + turns + "轮)!", WorldTextType.Damage, 2.0f);
                            }
                        }
                        break;
                    }

                case "ghost_cloak":
                    {
                        int turns = secondaryAmount > 0 ? secondaryAmount : 1;
                        BoardCameraDirector.FocusTarget(self, self.transform, 1.2f, 0.95f, 45f, 0.2f);
                        self.PlayTeleportFX(true);
                        var t = targetOf("richest");
                        if (t != null && t != self && amount > 0 &&
                            EffectDefenseHelper.ApplyDefense(EffectCategory.EconomySteal, self, t, self.transform.position, 0f).Outcome == DefenseOutcome.Proceed)
                        {
                            // P0-11: 偷钥匙子步骤尊重目标的因果律反弹镜
                            if (!TryReflectGlobalHit(self, t, "暗偷钥匙", c =>
                            {
                                int back = Mathf.Min(amount, Mathf.Max(0, c.Gold));
                                if (back > 0) { c.RemoveGold(back, true, false); t.GiveGold(back, true); NativeAssetVault.SpawnFlyingKeys(c.MidPoint, t.MidPoint, back); }
                            }))
                            {
                                int n = Mathf.Min(amount, Mathf.Max(0, t.Gold));
                                if (n > 0)
                                {
                                    t.RemoveGold(n, true, false);
                                    self.GiveGold(n, true);
                                    NativeAssetVault.SpawnFlyingKeys(t.MidPoint, self.MidPoint, n);
                                }
                            }
                        }
                        TurnStatusManager.ApplyStatus(self, self, "ghost", turns, 0);
                        NativeAssetVault.PopWorldText(self, "幽灵隐身! 免疫伤害", WorldTextType.Heal, 1.9f);
                        break;
                    }

                case "hot_potato_bomb":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.05f, 45f, 0.3f);
                            NativeAssetVault.EnsureHarvested();
                            if (EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 16f).Outcome == DefenseOutcome.Proceed)
                            {
                                int fuse = secondaryAmount > 0 ? secondaryAmount : 2;
                                t.PlayTeleportFX(true);
                                NativeAssetVault.PlayClip(NativeAssetVault.FuseClip, t.MidPoint, 1.1f, 0.9f);
                                TurnStatusManager.ApplyStatus(t, self, "delay_bomb", fuse, Mathf.Max(4, amount));
                                NativeAssetVault.PopWorldText(t, fuse > 1 ? ("传花热土豆(" + fuse + "轮引信)!") : "热土豆已挂顶! 下轮爆", WorldTextType.SwiftShootersBomb, 2.0f);
                            }
                        }
                        break;
                    }

                case "cursed_present":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.05f, 45f, 0.2f);
                            t.ApplyHeal(2);
                            ChaosVisuals.PlayPitchedClip(self.sfxHealthGain, t.transform.position, 1.35f, 0.9f);
                            TurnStatusManager.ApplyStatus(t, self, "delay_present", 1, Mathf.Max(4, amount));
                            NativeAssetVault.PopWorldText(t, "+2HP 神秘礼盒?", WorldTextType.Heal, 2.0f);
                        }
                        break;
                    }

                case "giant_inflate":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.12f, 45f, 0.3f);
                            NativeAssetVault.EnsureHarvested();
                            if (EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 16f).Outcome == DefenseOutcome.Proceed)
                            {
                                NativeAssetVault.PlayClip(NativeAssetVault.SpringPopClip ?? self.sfxHealthGain, t.transform.position, 0.65f, 1f);
                                TurnStatusManager.ApplyStatus(t, self, "delay_giant", 1, Mathf.Max(4, amount));
                                NativeAssetVault.PopWorldText(t, "充气膨胀! 下轮撑爆", WorldTextType.Damage, 2.0f);
                            }
                        }
                        break;
                    }

                case "cactus":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.5f, 1.05f, 45f, 0.35f);
                            if (NativeAssetVault.SafeEquipCactus(t))
                                NativeAssetVault.PopWorldText(t, "强行套上仙人掌!", WorldTextType.SwiftShootersGood, 1.8f);
                            else
                                NativeAssetVault.PopWorldText(t, "已有仙人掌/礼盒护盾!", WorldTextType.Static, 1.6f);
                        }
                        break;
                    }

                case "cactus_party":
                    BoardCameraDirector.FocusGlobal(self, 1.7f, 0.45f);
                    NativeAssetVault.ShowBanner("全员战术仙人掌派对!", LargeTextType.Neutral, 1.9f);
                    foreach (var t in others)
                    {
                        if (NativeAssetVault.SafeEquipCactus(t))
                            NativeAssetVault.PopWorldText(t, "仙人掌+1!", WorldTextType.SwiftShootersGood, 1.6f);
                    }
                    break;

                case "sky_drop":
                    {
                        var t = targetMode == "self" ? self : targetOf("leader");
                        var playable = BoardNavigationHelper.GetPlayableNodes(board);
                        if (t != null && playable.Count > 0)
                        {
                            var dest = playable[ForgeRand.Range(0, playable.Count)];
                            ItemForgePlugin.RunFX(CoSkyDrop(self, t, dest, Mathf.Max(1, amount)));
                        }
                        break;
                    }

                case "arc_yeet":
                    {
                        var t = targetOf("leader");
                        var playable = BoardNavigationHelper.GetPlayableNodes(board);
                        if (t != null && playable.Count > 0)
                        {
                            var farNodes = playable
                                .OrderByDescending(n => Vector3.Distance(n.transform.position, t.CurrentNode != null ? t.CurrentNode.transform.position : t.transform.position))
                                .ThenBy(n => n.NodeID)
                                .Take(Mathf.Max(1, playable.Count / 4))
                                .ToList();
                            var dest = farNodes[ForgeRand.Range(0, farNodes.Count)];
                            ItemForgePlugin.RunFX(CoRainbowArcYeet(self, t, dest, Mathf.Max(0, amount)));
                        }
                        break;
                    }

                case "ragdoll_launch":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            ItemForgePlugin.RunFX(CoRagdollPunch(self, t, Mathf.Max(1, amount)));
                        }
                        break;
                    }

                case "boing_bounce":
                    {
                        var t = targetOf("leader");
                        var playable = BoardNavigationHelper.GetPlayableNodes(board);
                        if (t != null && playable.Count > 0)
                        {
                            ItemForgePlugin.RunFX(CoBoingBounce(self, t, playable, Mathf.Max(1, amount), ForgeRand.NextSeed()));
                        }
                        break;
                    }

                case "black_hole":
                    if (self.CurrentNode != null)
                    {
                        BoardCameraDirector.FocusGlobal(self, 2.4f, 0.45f);
                        ItemForgePlugin.RunFX(CoBlackHole(self, others, Mathf.Max(1, amount)));
                    }
                    break;

                case "meteor_slam":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            ItemForgePlugin.RunFX(CoMeteorSlam(self, t, Mathf.Max(3, amount)));
                        }
                        break;
                    }

                case "russian_roulette":
                    ItemForgePlugin.RunFX(CoRussianRoulette(self, others, Mathf.Max(5, amount), secondaryAmount > 0 ? secondaryAmount : 18, ForgeRand.NextSeed()));
                    break;

                case "robin_hood":
                    {
                        // P1-5 + Phase 1: 2v2 按队去重并通过房主决策带锁定首富与最穷，消除同队互换与 NetVar 滞后分叉
                        var rhUnits = DedupeByTeamIfTeamMode(all);
                        if (rhUnits.Count >= 2)
                        {
                            var richest = ForgeDecisionTape.ResolvePlayer("rh_richest", delegate
                            {
                                return rhUnits.OrderByDescending(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                            });
                            var poorest = ForgeDecisionTape.ResolvePlayer("rh_poorest", delegate
                            {
                                return rhUnits.OrderBy(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                            });
                            if (richest != null && poorest != null && richest != poorest && richest.Gold > 0)
                            {
                                BoardCameraDirector.FocusGlobal(self, 1.8f, 0.35f);
                                int transfer = Mathf.Max(1, Mathf.Min(richest.Gold, amount > 0 ? amount : richest.Gold / 2));
                                if (richest != self && TryReflectGlobalHit(self, richest, "劫富济贫", c =>
                                {
                                    int back = Mathf.Min(transfer, Mathf.Max(0, c.Gold));
                                    if (back > 0) { c.RemoveGold(back, true, true); }
                                })) break;
                                int directPart = Mathf.Max(1, transfer / 2);
                                int scatterPart = Mathf.Max(0, transfer - directPart);
                                richest.RemoveGold(directPart, true, false);
                                poorest.GiveGold(directPart, true);
                                NativeAssetVault.SpawnFlyingKeys(richest.MidPoint, poorest.MidPoint, directPart);
                                if (scatterPart > 0) richest.RemoveGold(scatterPart, true, true);
                                ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, poorest.transform.position, 1.15f, 1f);
                                richest.PlayTeleportFX(true);
                                poorest.PlayTeleportFX(true);
                            }
                        }
                        break;
                    }

                case "teleport":
                    {
                        var playable = BoardNavigationHelper.GetPlayableNodes(board);
                        if (playable.Count > 0)
                        {
                            var candidates = playable.Where(n => n != self.CurrentNode).ToList();
                            if (candidates.Count == 0) candidates = playable;
                            var dest = candidates[ForgeRand.Range(0, candidates.Count)];
                            ItemForgePlugin.RunFX(BoardNavigationHelper.CoNativePortalWarp(self, self, dest, true));
                        }
                        break;
                    }

                case "swap":
                    {
                        var t = targetOf("leader");
                        if (t != null && self.CurrentNode != null && t.CurrentNode != null)
                        {
                            ItemForgePlugin.RunFX(BoardNavigationHelper.CoNativePortalSwap(self, t));
                        }
                        break;
                    }

                case "chaos_swap":
                    {
                        // P1-1: 躲在原生大礼盒里的玩家不参与全员椅子大洗牌，避免礼盒带着乱飞
                        var swapCandidates = all.Where(p => p != null && p.CurrentNode != null && (p == self || p.PresentScript == null)).ToList();
                        if (swapCandidates.Count > 1)
                        {
                            BoardCameraDirector.FocusGlobal(self, 2.4f, 0.5f);
                            var nodes = swapCandidates.Select(p => p.CurrentNode).ToList();
                            int shift = ForgeRand.Range(1, swapCandidates.Count);
                            for (int i = 0; i < swapCandidates.Count; i++)
                            {
                                var targetPlayer = swapCandidates[i];
                                var targetDest = nodes[(i + shift) % swapCandidates.Count];
                                targetPlayer.PlayTeleportFX(true);
                                ItemForgePlugin.RunFX(BoardNavigationHelper.CoSafeArcToNode(self, targetPlayer, targetDest, 15f, 14f, 0, targetPlayer == self));
                            }
                        }
                        break;
                    }

                case "banish_start":
                    if (board != null && board.BoardStartNode != null)
                    {
                        var t = targetOf("leader");
                        if (t != null && EffectDefenseHelper.ApplyDefense(EffectCategory.Displacement, self, t, self.transform.position, 18f).Outcome == DefenseOutcome.Proceed)
                        {
                            t.PlayTeleportFX(true);
                            ItemForgePlugin.RunFX(BoardNavigationHelper.CoSafeArcToNode(self, t, board.BoardStartNode, 16f, 16f, 0, false));
                        }
                    }
                    break;

                case "warp_goal":
                    {
                        var goal = BoardNavigationHelper.GetRealGoalNode(board);
                        if (goal != null)
                            ItemForgePlugin.RunFX(BoardNavigationHelper.CoRocketFlyToNode(self, goal, true));
                        break;
                    }

                case "smite":
                    {
                        BoardCameraDirector.FocusGlobal(self, 1.7f, 0.65f);
                        int smiteDmg = Mathf.Max(1, amount);
                        ForgeDiagnostics.Record("GlobalHit", "kind=smite caster=" + (self.GamePlayer != null ? self.GamePlayer.Name : "player") + " hostileCount=" + others.Count + " dmg=" + smiteDmg);
                        foreach (var t in others)
                        {
                            // P0-12: 全图雷击纳入因果律反弹镜反制体系
                            if (TryReflectGlobalHit(self, t, "天罚雷击", c => HurtRaw(t, c, smiteDmg, "ItemForge_ReflectSmite", true)))
                                continue;
                            NativeAssetVault.SpawnExplosion(t.MidPoint, 0.85f, 0.7f);
                            Hurt(self, t, smiteDmg);
                        }
                        break;
                    }

                case "snipe":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.5f, 1.05f, 45f, 0.65f);
                            NativeAssetVault.SpawnBulletTrail(self.MidPoint, t.MidPoint);
                            NativeAssetVault.SpawnImpact(t.MidPoint, 0.9f);
                            Hurt(self, t, Mathf.Max(1, amount));
                        }
                        break;
                    }

                case "vampire":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.5f, 1.05f, 45f, 0.45f);
                            int dmg = Mathf.Max(1, amount);
                            int healAmt = secondaryAmount > 0 ? secondaryAmount : Mathf.Max(1, dmg / 2);
                            NativeAssetVault.SpawnImpact(t.MidPoint, 0.85f);
                            Hurt(self, t, dmg);
                            self.ApplyHeal(healAmt);
                            NativeAssetVault.PopWorldText(t, "被吸血 -" + dmg + "HP", WorldTextType.Damage, 1.8f);
                            NativeAssetVault.PopWorldText(self, "嗜血回复 +" + healAmt + "HP", WorldTextType.Heal, 1.8f);
                        }
                        break;
                    }

                case "nuke":
                    {
                        BoardCameraDirector.FocusGlobal(self, 1.9f, 0.9f);
                        NativeAssetVault.ShowBanner("核能大爆炸! 玉石俱焚!", LargeTextType.PlayerKilled, 2.0f);
                        int dmg = amount <= 0 ? 4 : amount;
                        int selfDmg = secondaryAmount > 0 ? secondaryAmount : Mathf.Max(1, dmg / 2);
                        ForgeDiagnostics.Record("GlobalHit", "kind=nuke caster=" + (self.GamePlayer != null ? self.GamePlayer.Name : "player") + " hostileCount=" + others.Count + " dmg=" + dmg + " selfDmg=" + selfDmg);
                        NativeAssetVault.SpawnExplosion(self.MidPoint, 1.45f, 1.0f);
                        foreach (var t in others)
                        {
                            if (TryReflectGlobalHit(self, t, "核爆", c => HurtRaw(t, c, dmg, "ItemForge_ReflectNuke", true)))
                                continue;
                            NativeAssetVault.SpawnExplosion(t.MidPoint, 1.1f, 0.65f);
                            // P1-1: 走统一防御管线（礼盒免疫 / 幽灵闪避且不布娃娃不碎仙人掌 / 仙人掌抵挡）
                            var nukeDef = EffectDefenseHelper.ApplyDefense(EffectCategory.DamageWithRagdoll, self, t, self.transform.position, 22f);
                            if (nukeDef.Outcome == DefenseOutcome.Proceed)
                            {
                                if (nukeDef.AllowRagdoll) ChaosVisuals.SafeRagdoll(t, self.transform.position, 20f, 1.6f);
                                if (nukeDef.AllowDamage) Hurt(self, t, dmg);
                            }
                        }
                        HurtRaw(self, self, selfDmg, "ItemForge_Nuke", false);
                        break;
                    }

                case "execute":
                    {
                        var t = targetOf("lowest_hp");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.7f, 1.05f, 45f, 0.75f);
                            int threshold = amount <= 0 ? 10 : amount;
                            NativeAssetVault.SpawnBulletTrail(self.MidPoint, t.MidPoint);
                            bool isLethal = ForgeDecisionTape.ResolveBool("execute_lethal", delegate { return t.LocalHealth <= threshold; });
                            if (isLethal)
                            {
                                // P0-06 + P1-1: 斩杀统一走防御管线（礼盒 / 幽灵 / 仙人掌）与 ApplyDamage 伤害链
                                var execDef = EffectDefenseHelper.ApplyDefense(EffectCategory.Damage, self, t, self.transform.position, 14f);
                                if (execDef.Outcome == DefenseOutcome.Proceed)
                                {
                                    NativeAssetVault.SpawnExplosion(t.MidPoint, 1.25f, 1.0f);
                                    string vName = t.GamePlayer != null ? t.GamePlayer.Name : "对手";
                                    NativeAssetVault.ShowBanner("残血斩杀! " + vName + " 遭断头台处决!", LargeTextType.PlayerKilled, 2.2f);
                                    NativeAssetVault.PopWorldText(t, "斩杀处决!", WorldTextType.BarnBrawlKill, 2.0f);
                                    HurtRaw(self, t, Mathf.Max(t.LocalHealth, threshold, 99), "ItemForge_Execute", true);
                                }
                            }
                            else
                            {
                                int chip = Mathf.Max(4, threshold / 2);
                                NativeAssetVault.SpawnImpact(t.MidPoint, 0.95f);
                                NativeAssetVault.PopWorldText(t, "重创 -" + chip + "HP", WorldTextType.Damage, 1.8f);
                                Hurt(self, t, chip);
                            }
                        }
                        break;
                    }

                case "skip":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.4f, 1.05f, 45f, 0.25f);
                            int sk = amount <= 0 ? 1 : amount;
                            TurnStatusManager.ApplyTurnSkip(t, self, sk);
                            t.PlayTeleportFX(true);
                            NativeAssetVault.EnsureHarvested();
                            NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? self.blinkClip, t.MidPoint, 0.75f, 0.85f);
                            NativeAssetVault.PopWorldText(t, "冰冻跳过 " + sk + " 轮!", WorldTextType.Damage, 2.0f);
                        }
                        break;
                    }

                case "mass_skip":
                    BoardCameraDirector.FocusGlobal(self, 1.6f, 0.35f);
                    NativeAssetVault.EnsureHarvested();
                    NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? self.blinkClip, self.MidPoint, 0.65f, 0.9f);
                    NativeAssetVault.ShowBanner("绝对零度时停! 全场对手跳过回合!", LargeTextType.Neutral, 2.1f);
                    foreach (var t in others)
                    {
                        // P1-5: 2v2 即使开启友伤，全图时停绝不冻结己方队友；P1-1: 尊重原生大礼盒
                        if (!IsEnemyTeamOrSolo(self, t) || t.PresentScript != null) continue;
                        int sk = amount <= 0 ? 1 : amount;
                        if (TryReflectGlobalHit(self, t, "时停", c => TurnStatusManager.ApplyTurnSkip(c, t, sk)))
                            continue;
                        TurnStatusManager.ApplyTurnSkip(t, self, sk);
                        t.PlayTeleportFX(true);
                        NativeAssetVault.PopWorldText(t, "时停冻结!", WorldTextType.Damage, 1.8f);
                    }
                    break;

                case "mute":
                    {
                        var t = targetOf("richest");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.4f, 1.05f, 45f, 0.25f);
                            // P0-04: 通过 TurnStatusManager 登记 1 轮 muted，回合结束自动解除，杜绝永久禁魔
                            TurnStatusManager.ApplyStatus(t, self, "muted", 1, 0);
                            t.PlayTeleportFX(true);
                            ChaosVisuals.PlayPitchedClip(self.turnFailedClip, t.MidPoint, 0.9f, 0.95f);
                            NativeAssetVault.PopWorldText(t, "闭嘴禁魔! 封包1轮", WorldTextType.Damage, 1.9f);
                        }
                        break;
                    }

                case "mass_mute":
                    BoardCameraDirector.FocusGlobal(self, 1.6f, 0.3f);
                    ChaosVisuals.PlayPitchedClip(self.turnFailedClip, self.MidPoint, 0.85f, 0.95f);
                    NativeAssetVault.ShowBanner("全场闭嘴禁魔阵! 禁止使用道具1轮!", LargeTextType.Neutral, 2.0f);
                    foreach (var t in others)
                    {
                        if (!IsEnemyTeamOrSolo(self, t) || t.PresentScript != null) continue;
                        if (TryReflectGlobalHit(self, t, "禁魔", c => TurnStatusManager.ApplyStatus(c, t, "muted", 1, 0)))
                            continue;
                        TurnStatusManager.ApplyStatus(t, self, "muted", 1, 0);
                        t.PlayTeleportFX(true);
                        NativeAssetVault.PopWorldText(t, "道具封锁1轮!", WorldTextType.Damage, 1.7f);
                    }
                    break;

                case "trophy":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.05f, 45f, 0.6f);
                            int cnt = amount <= 0 ? 1 : amount;
                            if (t.GoalScore > 0)
                            {
                                NativeAssetVault.SpawnExplosion(t.MidPoint, 1.05f, 0.9f);
                                // P2-5: 原生 BoardPlayer.RemoveTrophy 内部已有 IsServer 守卫，双端调用可保留客机 3D 碎杯特效
                                t.RemoveTrophy(cnt);
                                string vName = t.GamePlayer != null ? t.GamePlayer.Name : "榜一";
                                NativeAssetVault.ShowBanner(vName + " 的奖杯被当场击碎!", LargeTextType.PlayerKilled, 2.1f);
                                NativeAssetVault.PopWorldText(t, "-" + cnt + " 奖杯!", WorldTextType.Damage, 2.1f);
                            }
                            else
                            {
                                NativeAssetVault.PopWorldText(t, "对方没有奖杯!", WorldTextType.Static, 1.6f);
                            }
                        }
                        break;
                    }

                case "trophy_steal":
                    {
                        var t = targetOf("leader");
                        int cnt = amount <= 0 ? 1 : amount;
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.05f, 45f, 0.55f);
                            int stolen = ForgeDecisionTape.ResolveInt("trophy_stolen", delegate { return Mathf.Min(cnt, Mathf.Max(0, t.GoalScore)); });
                            if (stolen > 0)
                            {
                                NativeAssetVault.SpawnImpact(t.MidPoint, 0.95f);
                                // P2-5 + P1-06: RemoveTrophy 双端调用播 3D 特效（其内部自带 IsServer 守卫），奖杯加分与胜负判定仅房主权威写
                                t.RemoveTrophy(stolen);
                                if (ZP.Net.NetSystem.IsServer)
                                {
                                    self.SetTrophyCount(self.GoalScore + stolen, true);
                                    if (board != null && self.GoalScore >= GameManager.WinningRelics)
                                    {
                                        var mWin = AccessTools.Method(typeof(GameBoardController), "CheckPlayersForWinningTrophyAmount");
                                        if (mWin != null) mWin.Invoke(board, null);
                                    }
                                }
                                string sName = self.GamePlayer != null ? self.GamePlayer.Name : "玩家";
                                string vName = t.GamePlayer != null ? t.GamePlayer.Name : "榜一";
                                NativeAssetVault.ShowBanner(sName + " 当面抢走了 " + vName + " 的奖杯!", LargeTextType.Neutral, 2.3f);
                                NativeAssetVault.PopWorldText(t, "-" + stolen + " 奖杯!", WorldTextType.Damage, 2.1f);
                                NativeAssetVault.PopWorldText(self, "+" + stolen + " 奖杯!", WorldTextType.GiveGoblet, 2.1f);
                                ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, self.MidPoint, 1.15f, 1.0f);
                            }
                            else if (secondaryAmount > 0)
                            {
                                self.GiveGold(secondaryAmount, true);
                                NativeAssetVault.SpawnFlyingKeys(t.MidPoint, self.MidPoint, Mathf.Min(8, secondaryAmount));
                                ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, self.MidPoint, 1.1f, 0.95f);
                                NativeAssetVault.PopWorldText(self, "无杯保底 +" + secondaryAmount + " 钥匙!", WorldTextType.GiveGold, 2.0f);
                            }
                        }
                        break;
                    }

                case "mystery_gift":
                    {
                        var il = GameManager.ItemList;
                        if (il != null && il.enabledItems != null && il.enabledItems.Length > 0)
                        {
                            int count = Mathf.Clamp(amount <= 0 ? 1 : amount, 1, 3);
                            // P0-4 + Phase 1: 房主决策带锁定抽中道具槽位，双端统一调用原生 GiveItem（内部自有 IsServer 守卫，同步 ObtainedInventory 与 3D 动画）
                            var pickedIndices = ForgeDecisionTape.ResolveIntList("mystery_picks", delegate
                            {
                                var list = new List<int>();
                                for (int i = 0; i < count; i++)
                                {
                                    var pick = il.GetRandomItem(self, false);
                                    if (pick != null) list.Add((int)pick.itemIndex);
                                }
                                return list;
                            });
                            var names = new List<string>();
                            for (int i = 0; i < pickedIndices.Count; i++)
                            {
                                int idx = pickedIndices[i];
                                var det = ItemForgePlugin.SafeGetItemDetails(idx);
                                if (det != null)
                                {
                                    self.GiveItem((byte)idx, true, Vector3.zero);
                                    names.Add(det.TranslatedName);
                                }
                            }
                            ChaosVisuals.PlayPitchedClip(self.sfxHealthGain, self.MidPoint, 1.25f, 0.95f);
                            self.PlayTeleportFX(true);
                            NativeAssetVault.PopWorldText(self, "盲盒开出 " + names.Count + " 件道具!", WorldTextType.GiveGold, 2.1f);
                        }
                        break;
                    }

                case "rob_item":
                    {
                        var t = targetOf("richest");
                        if (t != null && t.inventory != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.5f, 1.05f, 45f, 0.3f);
                            NativeAssetVault.EnsureHarvested();
                            NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? self.blinkClip, t.MidPoint, 1.2f, 0.85f);
                            int idx = ForgeDecisionTape.ResolveInt("rob_slot", delegate
                            {
                                var owned = new List<int>();
                                for (int i = 0; i < t.inventory.Length; i++)
                                    if (t.inventory[i] > 0) owned.Add(i);
                                return owned.Count > 0 ? owned[ForgeRand.Range(0, owned.Count)] : -1;
                            });

                            if (idx >= 0 && idx < t.inventory.Length)
                            {
                                if (ZP.Net.NetSystem.IsServer)
                                    t.EditInventory(idx, (byte)Mathf.Max(0, t.inventory[idx] - 1), true);
                                // P0-4: GiveItem 双端调用以同步 ObtainedInventory（inventory 写操作由原生 IsServer 守卫）
                                self.GiveItem((byte)idx, true, Vector3.zero);
                                // X02: 若偷到对方背包里的木马假道具，木马陷阱随道具转移到偷包者身上（房主与客机槽位 100% 一致）
                                TrojanItemManager.TransferSlot(t, self, idx);
                                var stolenDet = ItemForgePlugin.SafeGetItemDetails(idx);
                                string stolenName = stolenDet != null ? stolenDet.TranslatedName : "神秘道具";
                                NativeAssetVault.PopWorldText(t, "被顺走【" + stolenName + "】!", WorldTextType.Damage, 2.0f);
                                NativeAssetVault.PopWorldText(self, "顺手牵羊【" + stolenName + "】!", WorldTextType.GiveGold, 2.0f);
                            }
                            else if (amount > 0)
                            {
                                self.GiveGold(amount, true);
                                NativeAssetVault.PopWorldText(self, "对方空包 · 保底 +" + amount + " 钥匙", WorldTextType.GiveGold, 1.9f);
                            }
                        }
                        break;
                    }

                case "heal":
                    {
                        int h = Mathf.Max(1, amount);
                        self.ApplyHeal(h);
                        NativeAssetVault.PopWorldText(self, "+" + h + " HP", WorldTextType.Heal, 1.7f);
                        break;
                    }
                case "full_heal":
                    self.ApplyHeal(Mathf.Max(30, (int)self.maxHealth));
                    self.PlayTeleportFX(true);
                    NativeAssetVault.PopWorldText(self, "满血复活!", WorldTextType.Heal, 1.9f);
                    break;
                case "shield":
                case "cleanse":
                    TurnStatusManager.CleansePlayer(self);
                    self.ApplyHeal(amount <= 0 ? 8 : amount);
                    self.PlayTeleportFX(true);
                    ChaosVisuals.PlayPitchedClip(self.sfxHealthGain, self.MidPoint, 1.15f, 0.95f);
                    NativeAssetVault.PopWorldText(self, "圣光净化! 解除所有诅咒", WorldTextType.Heal, 2.0f);
                    break;
                case "gold":
                    {
                        int g = Mathf.Max(1, amount);
                        self.GiveGold(g, true);
                        ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, self.MidPoint, 1.1f, 0.95f);
                        NativeAssetVault.PopWorldText(self, "+" + g + " 钥匙!", WorldTextType.GiveGold, 1.8f);
                        break;
                    }
                case "steal":
                    {
                        var t = targetOf("richest");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.4f, 1.05f, 45f, 0.25f);
                            int n = Mathf.Min(Mathf.Max(1, amount), Mathf.Max(0, t.Gold));
                            if (n > 0)
                            {
                                t.RemoveGold(n, true, false);
                                self.GiveGold(n, true);
                                NativeAssetVault.SpawnFlyingKeys(t.MidPoint, self.MidPoint, n);
                                NativeAssetVault.EnsureHarvested();
                                NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip, t.MidPoint, 1.15f, 0.7f);
                                NativeAssetVault.PopWorldText(t, "-" + n + " 钥匙", WorldTextType.Damage, 1.8f);
                                NativeAssetVault.PopWorldText(self, "吸走 +" + n + " 钥匙!", WorldTextType.GiveGold, 1.8f);
                            }
                        }
                        break;
                    }
                case "burn_gold":
                    {
                        var t = targetOf("richest");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.5f, 1.05f, 45f, 0.45f);
                            int n = Mathf.Min(Mathf.Max(1, amount), Mathf.Max(0, t.Gold));
                            if (n > 0)
                            {
                                NativeAssetVault.SpawnExplosion(t.MidPoint, 0.95f, 0.9f);
                                t.RemoveGold(n, true, true);
                                NativeAssetVault.PopWorldText(t, "爆出 " + n + " 把物理钥匙!", WorldTextType.Damage, 2.0f);
                            }
                        }
                        break;
                    }
                case "drain":
                    {
                        BoardCameraDirector.FocusGlobal(self, 1.6f, 0.3f);
                        NativeAssetVault.EnsureHarvested();
                        NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip, self.MidPoint, 1.05f, 0.8f);
                        int per = amount <= 0 ? 3 : amount;
                        int got = 0;
                        // P0-10: 2v2 团队模式下共享钥匙池按队去重征收，防止同队被扣双倍
                        var drainTargets = DedupeByTeamIfTeamMode(others);
                        foreach (var t in drainTargets)
                        {
                            if (TryReflectGlobalHit(self, t, "收租", c =>
                            {
                                int back = Mathf.Min(per, Mathf.Max(0, c.Gold));
                                if (back > 0) { c.RemoveGold(back, true, false); t.GiveGold(back, true); NativeAssetVault.SpawnFlyingKeys(c.MidPoint, t.MidPoint, back); }
                            })) continue;
                            int n = Mathf.Min(per, Mathf.Max(0, t.Gold));
                            if (n <= 0) continue;
                            t.RemoveGold(n, true, false);
                            NativeAssetVault.SpawnFlyingKeys(t.MidPoint, self.MidPoint, n);
                            NativeAssetVault.PopWorldText(t, "-" + n + " 钥匙", WorldTextType.Damage, 1.7f);
                            got += n;
                        }
                        if (got > 0)
                        {
                            self.GiveGold(got, true);
                            ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, self.MidPoint, 1.1f, 0.95f);
                            NativeAssetVault.PopWorldText(self, "全场收租 +" + got + " 钥匙!", WorldTextType.GiveGold, 2.0f);
                        }
                        break;
                    }
                case "tax_redistribute":
                    if (all.Count > 1)
                    {
                        BoardCameraDirector.FocusGlobal(self, 1.9f, 0.35f);
                        // P0-10: 2v2 按队均分，且队内任意成员触发反弹镜时保护整队不被队友回写覆盖
                        var taxUnits = DedupeByTeamIfTeamMode(all);
                        if (taxUnits.Count > 1)
                        {
                            int avg = taxUnits.Sum(p => Mathf.Max(0, p.Gold)) / taxUnits.Count;
                            NativeAssetVault.ShowBanner("均富共产天平! 全员钥匙强制平分 (" + avg + "把)!", LargeTextType.Neutral, 2.2f);
                            var donors = taxUnits.Where(p => p.Gold > avg).ToList();
                            var receivers = taxUnits.Where(p => p.Gold < avg).ToList();
                            foreach (var d in donors)
                                foreach (var r in receivers)
                                    NativeAssetVault.SpawnFlyingKeys(d.MidPoint, r.MidPoint, 2);
                            foreach (var p in taxUnits)
                            {
                                int diff = avg - p.Gold;
                                bool reflected = false;
                                if (diff < 0 && p != self)
                                {
                                    var teamMembers = GameManager.PlayingTeamMode && p.GamePlayer != null && p.GamePlayer.GameTeam != null
                                        ? all.Where(m => m.GamePlayer != null && m.GamePlayer.GameTeam == p.GamePlayer.GameTeam && m != self).ToList()
                                        : new List<BoardPlayer> { p };
                                    foreach (var tm in teamMembers)
                                    {
                                        if (TryReflectGlobalHit(self, tm, "均富扣钱", c =>
                                        {
                                            int recoil = Mathf.Min(4, Mathf.Max(0, c.Gold));
                                            if (recoil > 0) c.RemoveGold(recoil, true, true);
                                        })) { reflected = true; break; }
                                    }
                                }
                                if (reflected) continue;
                                if (ZP.Net.NetSystem.IsServer)
                                    p.SetGoldCount(avg, true);
                                if (diff > 0) NativeAssetVault.PopWorldText(p, "+" + diff + " 钥匙", WorldTextType.GiveGold, 1.9f);
                                else if (diff < 0) NativeAssetVault.PopWorldText(p, diff + " 钥匙", WorldTextType.Damage, 1.9f);
                            }
                            if (amount > 0) self.GiveGold(amount, true);
                            ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, self.MidPoint, 1.0f, 0.95f);
                        }
                    }
                    break;
                case "gamble_gold":
                    ItemForgePlugin.RunFX(CoGambleWheel(self, amount <= 0 ? 25 : amount, secondaryAmount <= 0 ? 10 : secondaryAmount, ForgeRand.NextSeed()));
                    break;
                case "blood_pact":
                    {
                        int selfDmg = secondaryAmount <= 0 ? 6 : secondaryAmount;
                        int gain = amount <= 0 ? 22 : amount;
                        HurtRaw(self, self, selfDmg, "ItemForge_BloodPact", false);
                        self.GiveGold(gain, true);
                        ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, self.MidPoint, 0.9f, 0.95f);
                        NativeAssetVault.PopWorldText(self, "卖血 -" + selfDmg + "HP / +" + gain + " 钥匙!", WorldTextType.GiveGold, 2.1f);
                        break;
                    }

                // ==================== v4.4 新增 11 大零同质化趣味道具执行引擎 ====================
                case "soul_link":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            int turns = secondaryAmount > 0 ? secondaryAmount : 2;
                            int pct = amount > 0 ? amount : 100;
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.15f, 45f, 0.35f);
                            NativeAssetVault.EnsureHarvested();
                            NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? self.blinkClip, t.MidPoint, 0.95f, 0.95f);
                            // P1-08: 先解绑双方旧灵魂锁链，防止 3 人链覆盖出现单向半开锁链
                            TurnStatusManager.UnlinkSoulLink(self);
                            TurnStatusManager.UnlinkSoulLink(t);
                            // 双向绑定！任何一方挨打，另一方同步吃等额伤害
                            TurnStatusManager.ApplyStatus(self, t, "soul_link", turns, pct);
                            TurnStatusManager.ApplyStatus(t, self, "soul_link", turns, pct);
                            string sName = self.GamePlayer != null ? self.GamePlayer.Name : "玩家";
                            string tName = t.GamePlayer != null ? t.GamePlayer.Name : "对手";
                            NativeAssetVault.ShowBanner("同命鸳鸯锁链! " + sName + " 与 " + tName + " 伤害 " + pct + "% 互通 (" + turns + "轮)!", LargeTextType.Neutral, 2.2f);
                            NativeAssetVault.PopWorldText(t, "同命绑定 (" + turns + "轮)!", WorldTextType.Damage, 2.0f);
                            NativeAssetVault.PopWorldText(self, "同命绑定 (" + turns + "轮)!", WorldTextType.Damage, 2.0f);
                        }
                        break;
                    }

                case "hp_swap":
                    {
                        var t = targetOf("highest_hp");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.1f, 45f, 0.45f);
                            int myHp = ForgeDecisionTape.ResolveInt("hp_swap_self", delegate { return Mathf.Max(1, (int)self.LocalHealth); });
                            int hisHp = ForgeDecisionTape.ResolveInt("hp_swap_target", delegate { return Mathf.Max(1, (int)t.LocalHealth); });
                            SetPlayerHealthSafe(self, hisHp);
                            SetPlayerHealthSafe(t, myHp);
                            self.PlayTeleportFX(true);
                            t.PlayTeleportFX(true);
                            ChaosVisuals.PlayPitchedClip(self.sfxHealthGain, self.MidPoint, 1.25f, 1.0f);
                            string sName = self.GamePlayer != null ? self.GamePlayer.Name : "玩家";
                            string tName = t.GamePlayer != null ? t.GamePlayer.Name : "对手";
                            NativeAssetVault.ShowBanner("乾坤血条互换! " + sName + "(" + myHp + "->" + hisHp + ") <-> " + tName + "(" + hisHp + "->" + myHp + ")", LargeTextType.Neutral, 2.3f);
                            NativeAssetVault.PopWorldText(self, "血条互换 -> " + hisHp + "HP!", hisHp >= myHp ? WorldTextType.Heal : WorldTextType.Damage, 2.0f);
                            NativeAssetVault.PopWorldText(t, "血条互换 -> " + myHp + "HP!", myHp >= hisHp ? WorldTextType.Heal : WorldTextType.Damage, 2.0f);
                        }
                        break;
                    }

                case "scapegoat_doll":
                    {
                        int turns = secondaryAmount > 0 ? secondaryAmount : 2;
                        BoardCameraDirector.FocusTarget(self, self.transform, 1.2f, 0.95f, 45f, 0.25f);
                        TurnStatusManager.CleansePlayer(self);
                        TurnStatusManager.ApplyStatus(self, self, "scapegoat", turns, 1);
                        self.PlayTeleportFX(true);
                        ChaosVisuals.PlayPitchedClip(self.sfxHealthGain, self.MidPoint, 1.2f, 0.95f);
                        NativeAssetVault.PopWorldText(self, "替死偶护体! 下次伤害转嫁榜一", WorldTextType.Heal, 2.1f);
                        break;
                    }

                case "board_mine":
                    {
                        if (self.CurrentNode != null)
                        {
                            BoardCameraDirector.FocusTarget(self, self.transform, 1.2f, 1.0f, 45f, 0.3f);
                            int mineDmg = amount > 0 ? amount : 7;
                            BoardMineManager.PlaceMine(self, self.CurrentNode, mineDmg);
                            NativeAssetVault.EnsureHarvested();
                            NativeAssetVault.PlayClip(NativeAssetVault.FuseClip, self.transform.position, 0.9f, 0.9f);
                            NativeAssetVault.PopWorldText(self, "已埋下棋盘地雷! (本轮免疫)", WorldTextType.SwiftShootersBomb, 2.0f);
                        }
                        break;
                    }

                case "hitchhike_leash":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            int turns = secondaryAmount > 0 ? secondaryAmount : 2;
                            int stealAmt = amount > 0 ? amount : 4;
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.5f, 1.08f, 45f, 0.3f);
                            NativeAssetVault.EnsureHarvested();
                            if (EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 14f).Outcome == DefenseOutcome.Proceed)
                            {
                                NativeAssetVault.PlayClip(NativeAssetVault.SpringPopClip ?? self.blinkClip, t.MidPoint, 1.2f, 0.9f);
                                TurnStatusManager.ApplyStatus(t, self, "hitchhike", turns, stealAmt);
                                NativeAssetVault.PopWorldText(t, "被拴顺风车 (" + turns + "轮)!", WorldTextType.Damage, 2.0f);
                                NativeAssetVault.PopWorldText(self, "搭上顺风车! 坐等白嫖", WorldTextType.GiveGold, 2.0f);
                            }
                        }
                        break;
                    }

                case "bag_shuffle":
                    {
                        // P0-10 + Phase 1: 2v2 按队去重并通过房主决策带锁定轮转顺序
                        var bagUnitIds = ForgeDecisionTape.ResolveIntList("bag_units", delegate
                        {
                            var u = DedupeByTeamIfTeamMode(all);
                            var ids = new List<int>();
                            for (int i = 0; i < u.Count; i++) if (u[i] != null) ids.Add((int)TurnStatusManager.KeyOf(u[i]));
                            return ids;
                        });
                        var bagUnits = new List<BoardPlayer>();
                        for (int i = 0; i < bagUnitIds.Count; i++)
                        {
                            var bp = TurnStatusManager.FindByGlobalId((short)bagUnitIds[i]);
                            if (bp != null) bagUnits.Add(bp);
                        }
                        if (bagUnits.Count >= 2)
                        {
                            BoardCameraDirector.FocusGlobal(self, 2.0f, 0.45f);
                            NativeAssetVault.ShowBanner("全员背包顺时针大挪移! 仓鼠玩家哭了!", LargeTextType.Neutral, 2.3f);
                            var snapshots = new List<byte[]>();
                            for (int i = 0; i < bagUnits.Count; i++)
                            {
                                var inv = bagUnits[i].inventory;
                                int len = inv != null ? inv.Length : 64;
                                var copy = new byte[len];
                                if (inv != null)
                                    for (int j = 0; j < len; j++) copy[j] = inv[j];
                                snapshots.Add(copy);
                            }
                            for (int i = 0; i < bagUnits.Count; i++)
                            {
                                var newBag = snapshots[(i + 1) % bagUnits.Count];
                                if (ZP.Net.NetSystem.IsServer)
                                    bagUnits[i].SetInventory(newBag, true);
                                if (bagUnits[i].ObtainedInventory != null)
                                {
                                    int m = Mathf.Min(newBag.Length, bagUnits[i].ObtainedInventory.Length);
                                    for (int j = 0; j < m; j++)
                                        if (newBag[j] > 0) bagUnits[i].ObtainedInventory[j] = 1;
                                }
                                int totalCount = 0;
                                for (int j = 0; j < newBag.Length; j++) totalCount += newBag[j];
                                bagUnits[i].PlayTeleportFX(true);
                                NativeAssetVault.PopWorldText(bagUnits[i], "换得背包 (" + totalCount + " 件)!", WorldTextType.GiveGold, 2.0f);
                            }
                            // X02 + P0-10: 按同序轮转木马归属（团队模式与 bagUnits 保持一致）
                            TrojanItemManager.RotateWithBags(bagUnits);
                            ChaosVisuals.PlayPitchedClip(self.sfxHealthGain, self.MidPoint, 1.15f, 1.0f);
                        }
                        break;
                    }

                case "item_clone":
                    {
                        var t = targetOf("richest");
                        if (t != null && t.inventory != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.05f, 45f, 0.3f);
                            NativeAssetVault.EnsureHarvested();
                            NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? self.blinkClip, t.MidPoint, 1.35f, 0.9f);
                            int copies = Mathf.Clamp(amount > 0 ? amount : 2, 1, 3);
                            var clonedIndices = ForgeDecisionTape.ResolveIntList("clone_picks", delegate
                            {
                                var owned = new List<int>();
                                for (int i = 0; i < t.inventory.Length; i++)
                                    if (t.inventory[i] > 0) owned.Add(i);
                                var picks = new List<int>();
                                for (int c = 0; c < copies && owned.Count > 0; c++)
                                {
                                    int pickPos = ForgeRand.Range(0, owned.Count);
                                    picks.Add(owned[pickPos]);
                                    owned.RemoveAt(pickPos);
                                }
                                return picks;
                            });

                            if (clonedIndices.Count > 0)
                            {
                                var clonedNames = new List<string>();
                                for (int c = 0; c < clonedIndices.Count; c++)
                                {
                                    int itemIdx = clonedIndices[c];
                                    // P0-4: 双端调用 GiveItem 同步 ObtainedInventory 与 3D 领取特效
                                    self.GiveItem((byte)itemIdx, true, Vector3.zero);
                                    var det = ItemForgePlugin.SafeGetItemDetails(itemIdx);
                                    clonedNames.Add(det != null ? det.TranslatedName : "神装");
                                }
                                NativeAssetVault.PopWorldText(t, "背包已被盗版扫描!", WorldTextType.Damage, 1.9f);
                                NativeAssetVault.PopWorldText(self, "复印【" + string.Join("+", clonedNames.ToArray()) + "】!", WorldTextType.GiveGold, 2.2f);
                            }
                            else
                            {
                                var il = GameManager.ItemList;
                                int fbIdx = ForgeDecisionTape.ResolveInt("clone_fallback", delegate
                                {
                                    if (il != null && il.enabledItems != null && il.enabledItems.Length > 0)
                                    {
                                        var randPick = il.GetRandomItem(self, false);
                                        if (randPick != null) return (int)randPick.itemIndex;
                                    }
                                    return -1;
                                });
                                if (fbIdx >= 0)
                                    self.GiveItem((byte)fbIdx, true, Vector3.zero);
                                int bonusKeys = secondaryAmount > 0 ? secondaryAmount : 8;
                                self.GiveGold(bonusKeys, true);
                                NativeAssetVault.PopWorldText(self, "对方空包! 随机印1件 +" + bonusKeys + " 钥匙", WorldTextType.GiveGold, 2.0f);
                            }
                        }
                        break;
                    }

                case "extreme_dice":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.5f, 1.05f, 45f, 0.35f);
                            NativeAssetVault.EnsureHarvested();
                            if (EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 14f).Outcome == DefenseOutcome.Proceed)
                            {
                                int highStep = Mathf.Max(10, amount > 6 ? amount : 12);
                                int turns = secondaryAmount > 0 ? secondaryAmount : 2;
                                t.PlayTeleportFX(true);
                                ChaosVisuals.PlayPitchedClip(self.turnFailedClip, t.MidPoint, 1.4f, 0.9f);
                                TurnStatusManager.ApplyStatus(t, self, "extreme_dice", turns, highStep);
                                NativeAssetVault.PopWorldText(t, "鬼骰魔改: 非1即" + highStep + " (" + turns + "轮)!", WorldTextType.Damage, 2.1f);
                            }
                        }
                        break;
                    }

                case "key_rain":
                    ItemForgePlugin.RunFX(CoKeyRain(self, all, amount > 0 ? amount : 35, ForgeRand.NextSeed()));
                    break;

                case "key_parasite":
                    {
                        var t = targetOf("richest");
                        if (t != null)
                        {
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.5f, 1.05f, 45f, 0.3f);
                            NativeAssetVault.EnsureHarvested();
                            if (EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 14f).Outcome == DefenseOutcome.Proceed)
                            {
                                int minTax = amount > 0 ? amount : 4;
                                int turns = secondaryAmount > 0 ? secondaryAmount : 2;
                                t.PlayTeleportFX(true);
                                NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? self.blinkClip, t.MidPoint, 0.95f, 0.85f);
                                TurnStatusManager.ApplyStatus(t, self, "key_parasite", turns, minTax);
                                NativeAssetVault.PopWorldText(t, "被种收租蛊 (" + turns + "轮)!", WorldTextType.Damage, 2.0f);
                                NativeAssetVault.PopWorldText(self, "躺着收租! 每轮抽25%钥匙", WorldTextType.GiveGold, 2.0f);
                            }
                        }
                        break;
                    }

                case "chaos_roulette":
                    {
                        int crSeed = ForgeRand.NextSeed();
                        int preRoll = ForgeDecisionTape.ResolveInt("cr_roll", delegate { return -1; });
                        short preTop = -1;
                        short preBot = -1;
                        ForgeDecisionTape.TryGetShort("cr_top", out preTop);
                        ForgeDecisionTape.TryGetShort("cr_bot", out preBot);
                        List<int> preGiftUnits;
                        List<int> preGiftItems;
                        ForgeDecisionTape.TryGetIntList("cr_gift_units", out preGiftUnits);
                        ForgeDecisionTape.TryGetIntList("cr_gift_items", out preGiftItems);
                        ItemForgePlugin.RunFX(CoChaosRoulette(self, all, others, crSeed, preRoll, preTop, preBot, preGiftUnits, preGiftItems));
                        break;
                    }

                case "spell_reflect":
                    {
                        int turns = amount > 0 ? Mathf.Clamp(amount, 1, 5) : 2;
                        BoardCameraDirector.FocusTarget(self, self.transform, 1.2f, 0.95f, 45f, 0.2f);
                        NativeAssetVault.EnsureHarvested();
                        NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip ?? self.blinkClip, self.MidPoint, 1.3f, 0.85f);
                        self.PlayTeleportFX(true);
                        TurnStatusManager.ApplyStatus(self, self, "spell_reflect", turns, 1);
                        NativeAssetVault.PopWorldText(self, "因果律反弹镜 (" + turns + "轮)!", WorldTextType.Heal, 2.0f);
                        break;
                    }

                case "exact_dice":
                    {
                        int maxSteps = Mathf.Clamp(amount > 0 ? amount : 10, 2, 12);
                        BoardCameraDirector.FocusTarget(self, self.transform, 1.0f, 0.95f, 45f, 0.15f);
                        if (self.GamePlayer != null && self.GamePlayer.IsAI)
                        {
                            int aiSteps = PickExactDiceStepsForAI(self, board, maxSteps);
                            TurnStatusManager.ApplyStatus(self, self, "exact_dice", 1, aiSteps);
                            NativeAssetVault.PopWorldText(self, "AI 遥控锁定 " + aiSteps + " 步!", WorldTextType.GiveGold, 1.9f);
                        }
                        else
                        {
                            ExactDiceSession.Begin(self, maxSteps);
                            NativeAssetVault.PopWorldText(self, "请选择 1~" + maxSteps + " 精确步数!", WorldTextType.GiveGold, 2.0f);
                        }
                        break;
                    }

                case "trojan_item":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            int dmg = amount > 0 ? amount : 8;
                            int drop = secondaryAmount > 0 ? secondaryAmount : 6;
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.5f, 1.08f, 45f, 0.25f);
                            var il = GameManager.ItemList;
                            int chosenSlot = ForgeDecisionTape.ResolveInt("trojan_slot", delegate
                            {
                                if (il != null && il.enabledItems != null && il.enabledItems.Length > 0 && t.inventory != null)
                                {
                                    var candidates = new List<int>();
                                    for (int idx = 0; idx < il.enabledItems.Length; idx++)
                                    {
                                        var ed = il.enabledItems[idx];
                                        if (ed != null && ed.itemIndex >= 0 && ed.itemIndex < t.inventory.Length)
                                            candidates.Add(ed.itemIndex);
                                    }
                                    if (candidates.Count > 0)
                                        return candidates[ForgeRand.Range(0, candidates.Count)];
                                }
                                return -1;
                            });
                            if (chosenSlot >= 0)
                            {
                                // P0-4: 双端调用 GiveItem 同步 ObtainedInventory 与 3D 接收特效（原版内部自有 IsServer 写背包守卫）
                                t.GiveItem((byte)chosenSlot, true, Vector3.zero);
                                TrojanItemManager.Plant(t, self, chosenSlot, dmg, drop);
                                string tName = t.GamePlayer != null ? t.GamePlayer.Name : "对手";
                                ChaosVisuals.PlayPitchedClip(self.blinkClip, t.MidPoint, 1.4f, 0.85f);
                                NativeAssetVault.ShowBanner("神秘礼物? " + tName + " 背包混入了可疑山寨货!", LargeTextType.Neutral, 2.0f);
                                NativeAssetVault.PopWorldText(self, "木马已潜伏进对方背包!", WorldTextType.GiveGold, 1.9f);
                            }
                            else
                            {
                                HurtRaw(self, t, dmg, "ItemForge_TrojanFallback", true);
                            }
                        }
                        break;
                    }

                case "toll_gate":
                    {
                        if (self.CurrentNode != null)
                        {
                            int fee = amount > 0 ? amount : 6;
                            int turns = secondaryAmount > 0 ? secondaryAmount : 3;
                            BoardCameraDirector.FocusTarget(self, self.transform, 1.3f, 1.0f, 45f, 0.25f);
                            BoardMineManager.PlaceTollGate(self, self.CurrentNode, fee, turns);
                            ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, self.transform.position, 1.1f, 0.9f);
                            NativeAssetVault.PopWorldText(self, "立起收费站! 过路-" + fee + "钥匙(" + turns + "轮)", WorldTextType.GiveGold, 2.1f);
                        }
                        break;
                    }

                case "move_goal":
                    if (board != null)
                        ItemForgePlugin.RunFX(CoMoveGoal(self, others));
                    break;

                case "extra_turn":
                    {
                        BoardCameraDirector.FocusTarget(self, self.transform, 1.2f, 0.95f, 45f, 0.2f);
                        NativeAssetVault.EnsureHarvested();
                        NativeAssetVault.PlayClip(NativeAssetVault.RocketClip ?? self.sfxHealthGain, self.MidPoint, 1.3f, 0.85f);
                        self.PlayTeleportFX(true);
                        TurnStatusManager.ApplyStatus(self, self, "extra_turn", 1, 1);
                        NativeAssetVault.ShowBanner((self.GamePlayer != null ? self.GamePlayer.Name : "玩家") + " 开启时间管理! 本轮结束再动一回合!", LargeTextType.Neutral, 2.0f);
                        NativeAssetVault.PopWorldText(self, "连动就绪: 本轮结束再动1次!", WorldTextType.GiveGold, 2.0f);
                        break;
                    }

                case "minigame_wager":
                    {
                        int bonus = amount > 0 ? amount : 12;
                        // P2-02: 与 effectParameters.ts 口径对齐，负值按 0 处理
                        int penalty = Mathf.Max(0, secondaryAmount);
                        BoardCameraDirector.FocusGlobal(self, 1.8f, 0.35f);
                        MinigameWagerManager.AddWager(bonus, penalty);
                        ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, self.MidPoint, 1.15f, 1.0f);
                        NativeAssetVault.ShowBanner("小游戏生死赌约立下! 下场冠军+" + MinigameWagerManager.WinnerBonus + " / 末位-" + MinigameWagerManager.LoserPenalty + "钥匙!", LargeTextType.Neutral, 2.4f);
                        NativeAssetVault.PopWorldText(self, "生死赌约已生效!", WorldTextType.GiveGold, 2.0f);
                        break;
                    }

                case "reverse_move":
                    {
                        var t = targetOf("leader");
                        if (t != null)
                        {
                            int turns = secondaryAmount > 0 ? secondaryAmount : 1;
                            int drop = Mathf.Max(0, amount);
                            BoardCameraDirector.FocusTarget(self, t.transform, 1.6f, 1.08f, 45f, 0.35f);
                            NativeAssetVault.EnsureHarvested();
                            if (EffectDefenseHelper.ApplyDefense(EffectCategory.ControlDebuff, self, t, self.transform.position, 14f).Outcome == DefenseOutcome.Proceed)
                            {
                                t.PlayTeleportFX(true);
                                ChaosVisuals.PlayPitchedClip(self.turnFailedClip, t.MidPoint, 0.85f, 0.95f);
                                TurnStatusManager.ApplyStatus(t, self, "reverse_move", turns, drop);
                                NativeAssetVault.PopWorldText(t, "倒车请注意! 下轮向后走(" + turns + "轮)", WorldTextType.Damage, 2.1f);
                            }
                        }
                        break;
                    }

                default:
                    self.ApplyHeal(Mathf.Max(1, amount));
                    break;
            }
        }

        /// <summary>v5.0 AI 使用遥控精准骰时 BFS 计算离宝箱的精确步数</summary>
        private static int PickExactDiceStepsForAI(BoardPlayer user, GameBoardController board, int maxSteps)
        {
            if (user == null || user.CurrentNode == null || board == null) return maxSteps;
            var goal = BoardNavigationHelper.GetRealGoalNode(board);
            if (goal == null) return maxSteps;
            var visited = new HashSet<BoardNode> { user.CurrentNode };
            var queue = new Queue<KeyValuePair<BoardNode, int>>();
            queue.Enqueue(new KeyValuePair<BoardNode, int>(user.CurrentNode, 0));
            while (queue.Count > 0)
            {
                var item = queue.Dequeue();
                if (item.Value >= maxSteps) continue;
                var nexts = item.Key.GetForwardNodes(null, false, false);
                if (nexts == null) continue;
                foreach (var n in nexts)
                {
                    if (n == null || !n.EnabledState || visited.Contains(n)) continue;
                    int nextDist = item.Value + (n.CurrentNodeType == BoardNodeType.Pathing ? 0 : 1);
                    if (n == goal && nextDist >= 1 && nextDist <= maxSteps) return nextDist;
                    visited.Add(n);
                    if (nextDist < maxSteps) queue.Enqueue(new KeyValuePair<BoardNode, int>(n, nextDist));
                }
            }
            return maxSteps;
        }

        /// <summary>X07 + X08: 异步等待原生 ActionSpawnGoal 播完再交还镜头与回合控制，且仅房主权威派发（兼容创意工坊自定义镜头与假宝箱地图）</summary>
        private static IEnumerator CoMoveGoal(BoardPlayer self, List<BoardPlayer> others)
        {
            var board = GameManager.Board;
            if (board == null) yield break;
            int epoch = BoardNavigationHelper.TurnActionEpoch;
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            try
            {
                // 立即从 GlobalZoom(2.25x/62°) 恢复地图正常镜头倍率，避免 ActionSpawnGoal 始终拉远不拉回
                BoardCameraDirector.RestoreDefaultZoom(board);

                bool hasGoalSlots = board.GoalNode != null && board.GoalNode.Length > 0;
                int goalIdx = -1;
                BoardNode oldNode = null;
                if (hasGoalSlots)
                {
                    var targetPlayer = PickConditionTarget(self, others, "leader", "move_goal") ?? self;
                    try { goalIdx = board.ClosestGoalIndex(targetPlayer); } catch { goalIdx = 0; }
                    if (goalIdx < 0 || goalIdx >= board.GoalNode.Length || board.GoalNode[goalIdx] == null)
                    {
                        goalIdx = -1;
                        for (int gi = 0; gi < board.GoalNode.Length; gi++)
                        {
                            if (board.GoalNode[gi] != null) { goalIdx = gi; break; }
                        }
                    }
                    if (goalIdx >= 0 && goalIdx < board.GoalNode.Length)
                        oldNode = board.GoalNode[goalIdx];
                }

                if (oldNode == null && !board.areFakeChestsActive)
                {
                    NativeAssetVault.ShowBanner("本图暂无可移动的宝箱!", LargeTextType.Neutral, 2.0f);
                    if (self != null)
                        NativeAssetVault.PopWorldText(self, "本图无宝箱可搬!", WorldTextType.Static, 1.8f);
                    yield return new WaitForSecondsRealtime(0.25f);
                    yield break;
                }
                if (goalIdx < 0) goalIdx = 0;

                NativeAssetVault.EnsureHarvested();
                NativeAssetVault.PlayClip(NativeAssetVault.WooshClip ?? (self != null ? self.blinkClip : null), self != null ? self.MidPoint : Vector3.zero, 1.25f, 1.0f);

                if (ZP.Net.NetSystem.IsServer)
                    board.SpawnNewGoal(goalIdx);

                // 客机留 0.55s 窗口等待房主原生 ActionSpawnGoal/ActionShellGame RPC 抵达，避免高延迟提前收尾
                yield return new WaitForSecondsRealtime(ZP.Net.NetSystem.IsServer ? 0.25f : 0.55f);
                if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                float maxWait = board.areFakeChestsActive ? 35f : 20f;
                float waited = 0f;
                while (board != null && fxGen == BoardNavigationHelper.SessionGeneration && (board.QueuedActionsCount > 0 || board.CurActionType != BoardActionType.NoAction) && waited < maxWait)
                {
                    waited += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;

                BoardNode newNode = (board != null && board.GoalNode != null && goalIdx >= 0 && goalIdx < board.GoalNode.Length) ? board.GoalNode[goalIdx] : null;
                bool actuallyMoved = oldNode == null || newNode == null || oldNode != newNode;
                NativeAssetVault.ShowBanner(
                    actuallyMoved ? "宝箱乾坤大挪移! 真宝箱已瞬间搬家!" : "本图无其他候选宝箱点，宝箱已就地刷新!",
                    LargeTextType.Neutral,
                    2.2f
                );
                if (self != null)
                {
                    NativeAssetVault.PopWorldText(self, actuallyMoved ? "宝箱大搬家!" : "宝箱就地刷新!", WorldTextType.GiveGold, 2.0f);
                    if (board != null && board.CurPlayer == self && epoch == BoardNavigationHelper.TurnActionEpoch &&
                        self.LocalHealth > 0 && self.PlayerState != BoardPlayerState.Dead && self.PlayerState != BoardPlayerState.Dying)
                        BoardCameraDirector.RestoreDefaultCamera(board, self.transform);
                }
                yield return new WaitForSecondsRealtime(0.25f);
            }
            finally
            {
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>v5.0 倒车请注意魔咒 (X03): 沿原生 GetBackNodes() 逐格后退，允许踩雷/交过路费，暴毙立刻中止</summary>
        internal static IEnumerator CoReverseWalk(BoardPlayer player, int steps, int bonusKeyDrop, int rngSeed)
        {
            if (player == null || player.CurrentNode == null) yield break;
            var board = GameManager.Board;
            if (board == null) yield break;
            var rng = new System.Random(rngSeed);

            int epoch = BoardNavigationHelper.TurnActionEpoch;
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            BoardNavigationHelper.SetReverseWalking(player, true);
            BoardNavigationHelper.SetCustomFlight(player, true);
            bool abortedByDeath = false;
            try
            {
                if (player.diceEffect != null) player.diceEffect.gameObject.SetActive(false);
                // P0-01: 配合 SetCustomFlight 阻止 BoardPlayer.Update 在第 2 帧把 MoveArc 瞬移切回 Idle 提前 EndTurn
                player.SetState(BoardPlayerState.MoveArc, false);
                BoardCameraDirector.FocusRelative(board, player.transform, 1.15f, 0f);
                NativeAssetVault.PopWorldText(player, "倒车请注意! 倒走 " + steps + " 格!", WorldTextType.Damage, 2.0f);

                BoardNode cur = player.CurrentNode;
                BoardNode prevNode = null;
                var visitCount = new Dictionary<int, int>();
                if (cur != null) visitCount[cur.NodeID] = 1;
                int remaining = Mathf.Max(1, steps);
                int guard = 0;
                while (remaining > 0 && cur != null && player != null && guard < 40 && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    // X03: 若倒车途中踩雷/陷阱暴毙，立刻中止协程，绝不强行落地或二次 EndTurn
                    if (player.LocalHealth <= 0 || player.PlayerState == BoardPlayerState.Dead || player.PlayerState == BoardPlayerState.Dying)
                    {
                        abortedByDeath = true;
                        yield break;
                    }

                    guard++;
                    var valid = BoardNavigationHelper.GetWalkableBackNodes(cur);
                    // R-04: 创意工坊循环/单向边环路保护：优先避开刚离开的前驱节点且限制单节点最多访问 2 次
                    var filtered = new List<BoardNode>();
                    for (int vi = 0; vi < valid.Count; vi++)
                    {
                        var cand = valid[vi];
                        if (cand == null) continue;
                        int cnt;
                        visitCount.TryGetValue(cand.NodeID, out cnt);
                        if (cnt < 2 && cand != prevNode) filtered.Add(cand);
                    }
                    if (filtered.Count == 0)
                    {
                        for (int vi = 0; vi < valid.Count; vi++)
                        {
                            var cand = valid[vi];
                            if (cand == null) continue;
                            int cnt;
                            visitCount.TryGetValue(cand.NodeID, out cnt);
                            if (cnt < 2) filtered.Add(cand);
                        }
                    }
                    BoardNode next = null;
                    if (filtered.Count > 0)
                    {
                        int pick = ForgeRand.RngRange(rng, 0, filtered.Count);
                        next = filtered[pick];
                    }
                    if (next == null) break;
                    prevNode = cur;
                    int nextCnt;
                    visitCount.TryGetValue(next.NodeID, out nextCnt);
                    visitCount[next.NodeID] = nextCnt + 1;

                    Vector3 startPos = player.transform.position;
                    Vector3 endPos = next.GetPlayersSlotPosition(player);
                    Vector3 dir = endPos - startPos;
                    dir.y = 0f;
                    if (dir.sqrMagnitude > 0.01f)
                        player.transform.rotation = Quaternion.LookRotation(-dir.normalized); // 车尾朝前搞笑倒车！

                    ChaosVisuals.PlayPitchedClip(player.blinkClip, startPos, 0.72f, 0.55f);
                    float t = 0f;
                    float dur = next.CurrentNodeType == BoardNodeType.Pathing ? 0.14f : 0.24f;
                    while (t < dur && player != null && fxGen == BoardNavigationHelper.SessionGeneration)
                    {
                        if (player.LocalHealth <= 0 || player.PlayerState == BoardPlayerState.Dead || player.PlayerState == BoardPlayerState.Dying)
                        {
                            abortedByDeath = true;
                            yield break;
                        }
                        t += Time.deltaTime;
                        float k = Mathf.Clamp01(t / dur);
                        player.transform.position = Vector3.Lerp(startPos, endPos, k) + Vector3.up * Mathf.Sin(k * Mathf.PI) * 0.25f;
                        yield return null;
                    }
                    if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                    if (player == null || player.LocalHealth <= 0 || player.PlayerState == BoardPlayerState.Dead || player.PlayerState == BoardPlayerState.Dying)
                    {
                        abortedByDeath = true;
                        yield break;
                    }

                    // 原生 BoardPlayer.set_CurrentNode 内部已自动执行旧格 LeaveNode 与新格 EnterNode，严禁重复调用
                    player.CurrentNode = next;
                    cur = next;
                    if (next.CurrentNodeType != BoardNodeType.Pathing) remaining--;

                    // N2: 倒车经过真宝箱、武器库宝箱、商店/收租、大炮、死神或创意工坊 OnPass 交互格时，仅触发路过交互（isPassThrough=true，绝不提前触发工坊 OnEnter 落格事件）
                    if (remaining > 0 && cur.CurHasInteraction && cur.CurInteractionScript != null && board.CurPlayer == player)
                    {
                        BoardNavigationHelper.SetCustomFlight(player, false);
                        yield return BoardNavigationHelper.CoTriggerTileArrival(player, cur, true, false, true);
                        if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                        if (player == null || player.LocalHealth <= 0 || player.PlayerState == BoardPlayerState.Dead || player.PlayerState == BoardPlayerState.Dying)
                        {
                            abortedByDeath = true;
                            yield break;
                        }
                        BoardNavigationHelper.SetCustomFlight(player, true);
                        player.SetState(BoardPlayerState.MoveArc, false);
                    }
                }

                if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                if (player != null && cur != null && player.LocalHealth > 0 && player.PlayerState != BoardPlayerState.Dead && player.PlayerState != BoardPlayerState.Dying)
                {
                    BoardNavigationHelper.SyncPlayerSlotAndDice(player);
                    if (bonusKeyDrop > 0 && player.Gold > 0)
                    {
                        int lost = Mathf.Min(bonusKeyDrop, player.Gold);
                        player.RemoveGold(lost, true, true);
                        NativeAssetVault.PopWorldText(player, "倒车刮蹭 -" + lost + " 钥匙!", WorldTextType.Damage, 1.9f);
                    }
                    // F02 + F04 + P0-01 + P0-5: 停在终点格先解除 CustomFlight；若原生 ActionMovePlayer 仍在队列中，
                    // 仅触发交互弹窗 (isPassThrough=true)，将落地 OnLandEvent 留给原生 ActionMovePlayer -> ActionDoNodeEvent 避免重复触发
                    BoardNavigationHelper.SetCustomFlight(player, false);
                    if (cur.CurHasInteraction && cur.CurInteractionScript != null && board.CurPlayer == player)
                    {
                        bool deferLandEventToNativeMove = board != null && board.CurActionType == BoardActionType.MovePlayer;
                        yield return BoardNavigationHelper.CoTriggerTileArrival(player, cur, true, false, deferLandEventToNativeMove);
                        if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                    }
                    if (player != null && player.LocalHealth > 0 && player.PlayerState != BoardPlayerState.Dead && player.PlayerState != BoardPlayerState.Dying)
                    {
                        if (board != null && board.CurPlayer == player && board.CurActionType == BoardActionType.NoAction && player.GamePlayer != null)
                        {
                            player.SetState(BoardPlayerState.CompletedInteraction, false);
                            if (ZP.Net.NetSystem.IsServer)
                                board.QueueAction(new ActionMovePlayer(player.GamePlayer.GlobalID, 0, 0, false));
                        }
                        else
                        {
                            player.SetState(BoardPlayerState.Idle, false);
                        }
                    }
                    else if (player != null)
                    {
                        abortedByDeath = true;
                    }
                }
            }
            finally
            {
                BoardNavigationHelper.SetCustomFlight(player, false);
                BoardNavigationHelper.SetReverseWalking(player, false);
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
                if (!abortedByDeath && board != null && board.CurPlayer == player && epoch == BoardNavigationHelper.TurnActionEpoch &&
                    player != null && player.LocalHealth > 0 && player.PlayerState != BoardPlayerState.Dead && player.PlayerState != BoardPlayerState.Dying)
                {
                    BoardCameraDirector.RestoreDefaultCamera(board, player.transform);
                }
                if (abortedByDeath && ZP.Net.NetSystem.IsServer && board != null && board.CurPlayer == player && epoch == BoardNavigationHelper.TurnActionEpoch)
                {
                    ItemForgePlugin.RunFX(ForgeAimSession.CoRecoverDeadTurnOwner(player, epoch));
                }
            }
        }

        // ==================== 演出协程 ====================
        private static readonly System.Reflection.MethodInfo M_SetProxyHealth = AccessTools.Method(typeof(BoardActor), "set_ProxyHealth", new Type[] { typeof(short) });

        /// <summary>v4.4 安全精准设置玩家血量（乾坤血条互换专用：直接写原生 BoardActor.ProxyHealth + 同步 NetVar，绕过仙人掌/礼盒/一击必杀拦截且绝不误碎护盾）</summary>
        private static void SetPlayerHealthSafe(BoardPlayer p, int targetHp)
        {
            if (p == null) return;
            short clamped = (short)Mathf.Clamp(targetHp, 1, Mathf.Max(30, (int)p.maxHealth));
            try
            {
                if (M_SetProxyHealth != null)
                {
                    M_SetProxyHealth.Invoke(p, new object[] { clamped });
                    var ui = GameManager.UIController;
                    if (ui != null) ui.UpdateScores();
                    return;
                }
            }
            catch { }
            int cur = p.LocalHealth;
            if (clamped > cur)
                p.ApplyHeal(clamped - cur);
            else if (clamped < cur)
                HurtRaw(p, p, cur - clamped, "ItemForge_HpSwap", false);
        }

        /// <summary>v4.4 + P0-1: 赖皮顺风车牵引协程（全程持有异步租约，落地后自动修复被 MoveArc/MoveOffset 挤入 Idle 的当前回合玩家，根治下一顺位/连动表/同格旁观软锁）</summary>
        internal static IEnumerator CoHitchhikePull(BoardPlayer hitcher, BoardPlayer driver, BoardNode dest, int stealAmt)
        {
            if (hitcher == null || driver == null || dest == null) yield break;
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            bool lockedHitcher = false;
            try
            {
                yield return new WaitForSeconds(0.05f);
                var board = GameManager.Board;
                if (fxGen != BoardNavigationHelper.SessionGeneration || board == null || board.BoardState != GameBoardState.PlayTurns) yield break;
                if (!IsAvailableTarget(hitcher) || hitcher.PresentScript != null || driver == null || dest == null) yield break;

                // 若搭车人恰好已开始自己回合且已经拍骰走动，不再半路强拉打断原生 ActionMovePlayer
                int curEpoch = BoardNavigationHelper.TurnActionEpoch;
                if (board.CurPlayer == hitcher && (BoardNavigationHelper.HasHitDiceInEpoch(curEpoch) || hitcher.MoveStepsRemaining > 0))
                    yield break;

                if (board.CurPlayer == hitcher && !BoardNavigationHelper.IsCastingLocked(hitcher))
                {
                    BoardNavigationHelper.SetCastingLock(hitcher, true);
                    lockedHitcher = true;
                }

                string hName = hitcher.GamePlayer != null ? hitcher.GamePlayer.Name : "搭车人";
                string dName = driver.GamePlayer != null ? driver.GamePlayer.Name : "司机";
                NativeAssetVault.ShowBanner("赖皮顺风车! " + hName + " 紧跟 " + dName + " 免费飞来!", LargeTextType.Neutral, 2.0f);
                yield return BoardNavigationHelper.CoSafeArcToNode(driver, hitcher, dest, 16f, 14f, 0, false);

                board = GameManager.Board;
                if (fxGen != BoardNavigationHelper.SessionGeneration || board == null || board.BoardState != GameBoardState.PlayTurns) yield break;
                if (IsAvailableTarget(hitcher) && driver != null && stealAmt > 0 && driver.Gold > 0)
                {
                    int taken = Mathf.Min(stealAmt, driver.Gold);
                    if (taken > 0)
                    {
                        driver.RemoveGold(taken, true, false);
                        hitcher.GiveGold(taken, true);
                        NativeAssetVault.SpawnFlyingKeys(driver.MidPoint, hitcher.MidPoint, taken);
                        ChaosVisuals.PlayPitchedClip(hitcher.sfxCurrencyGain, hitcher.MidPoint, 1.2f, 0.9f);
                        NativeAssetVault.PopWorldText(hitcher, "顺风车真香! +" + taken + " 钥匙", WorldTextType.GiveGold, 2.0f);
                    }
                }

                // P0-1 致命软锁根治：若搭车人是下一顺位(被 MoveArc 置 Idle)，或司机连动/同格旁观者是当前回合(被 EnterNode->MoveOffset 置 Idle)，立刻恢复其 GetTurnInput + 骰子！
                var curNow = board.CurPlayer;
                if (curNow != null && (curNow == hitcher || curNow == driver || curNow.CurrentNode == dest))
                {
                    float offsetWait = 0f;
                    while (curNow != null && curNow.PlayerState == BoardPlayerState.MoveOffset && offsetWait < 1.2f && fxGen == BoardNavigationHelper.SessionGeneration)
                    {
                        offsetWait += Time.unscaledDeltaTime;
                        yield return null;
                    }
                    if (lockedHitcher)
                    {
                        BoardNavigationHelper.SetCastingLock(hitcher, false);
                        lockedHitcher = false;
                    }
                    if (fxGen == BoardNavigationHelper.SessionGeneration && curNow != null &&
                        curNow.PlayerState == BoardPlayerState.Idle &&
                        BoardNavigationHelper.CanRestoreTurnInput(curNow, board, BoardNavigationHelper.TurnActionEpoch, false) &&
                        !BoardNavigationHelper.IsCastingLocked(curNow))
                    {
                        ForgeDiagnostics.Record("HitchhikeRecover", "Restored GetTurnInput after hitchhike pull for curPlayer=" + (curNow.GamePlayer != null ? curNow.GamePlayer.Name : "player"));
                        BoardNavigationHelper.SyncPlayerSlotAndDice(curNow);
                        ForgeAimSession.RestoreTurnControlFull(curNow);
                    }
                }
            }
            finally
            {
                if (lockedHitcher)
                    BoardNavigationHelper.SetCastingLock(hitcher, false);
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>v4.4 全图天女散花钥匙雨：震出全员钥匙化作漫天 3D 物理钥匙撒满多个棋盘格！</summary>
        private static IEnumerator CoKeyRain(BoardPlayer self, List<BoardPlayer> all, int pct, int rngSeed)
        {
            var board = GameManager.Board;
            if (board == null) yield break;
            var rng = new System.Random(rngSeed);
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            try
            {
                BoardCameraDirector.FocusGlobal(self, 2.5f, 0.55f);
                float ratio = Mathf.Clamp(pct, 10, 60) / 100f;
                int totalPool = 0;
                // P0-10: 2v2 团队模式按队去重抽取钥匙，防止同队被重复抽取两次
                var rainUnits = DedupeByTeamIfTeamMode(all);
                foreach (var p in rainUnits)
                {
                    if (p == null || p.Gold <= 0) continue;
                    int take = Mathf.Min(p.Gold, Mathf.Max(1, Mathf.CeilToInt(p.Gold * ratio)));
                    bool reflected = false;
                    if (p != self)
                    {
                        var teamMembers = GameManager.PlayingTeamMode && p.GamePlayer != null && p.GamePlayer.GameTeam != null
                            ? all.Where(m => m.GamePlayer != null && m.GamePlayer.GameTeam == p.GamePlayer.GameTeam && m != self).ToList()
                            : new List<BoardPlayer> { p };
                        foreach (var tm in teamMembers)
                        {
                            if (TryReflectGlobalHit(self, tm, "钥匙雨", c =>
                            {
                                int recoil = Mathf.Min(4, Mathf.Max(0, c.Gold));
                                if (recoil > 0) c.RemoveGold(recoil, true, true);
                            })) { reflected = true; break; }
                        }
                    }
                    if (reflected) continue;
                    p.RemoveGold(take, true, false);
                    NativeAssetVault.PopWorldText(p, "震出 -" + take + " 钥匙!", WorldTextType.Damage, 1.8f);
                    totalPool += take;
                }
                if (totalPool < 12) totalPool = 12;

                NativeAssetVault.ShowBanner("天女散花钥匙雨! " + totalPool + " 把物理钥匙撒满全图!", LargeTextType.Neutral, 2.4f);
                var playable = BoardNavigationHelper.GetPlayableNodes(board);
                var kc = GameManager.KeyController;
                int spots = Mathf.Min(6, playable.Count);
                if (kc != null && spots > 0)
                {
                    int remaining = totalPool;
                    for (int i = 0; i < spots && remaining > 0; i++)
                    {
                        if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                        var node = playable[ForgeRand.RngRange(rng, 0, playable.Count)];
                        int chunk = (i == spots - 1) ? remaining : Mathf.Max(1, remaining / (spots - i));
                        remaining -= chunk;
                        NativeAssetVault.SpawnExplosion(node.transform.position + Vector3.up * 0.5f, 0.65f, 0.6f);
                        // P0-04: 原生 KeyController.SpawnKey 在房主侧会自动广播 RPCSpawnKey，客机严禁重复生成幽灵钥匙
                        if (ZP.Net.NetSystem.IsServer)
                            kc.SpawnKeys(chunk, node, null);
                        yield return new WaitForSeconds(0.18f);
                    }
                }
                else if (self != null)
                {
                    self.GiveGold(totalPool / 2, true);
                }
                yield return new WaitForSeconds(0.45f);
            }
            finally
            {
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>v4.4 + Phase 1: 命运疯人院大事件（支持房主预解析决策包，杜绝 1.1s 旋转后 NetVar 分叉与 2v2 同队互换）</summary>
        private static IEnumerator CoChaosRoulette(
            BoardPlayer self,
            List<BoardPlayer> all,
            List<BoardPlayer> others,
            int rngSeed,
            int preRoll = -1,
            short preTopGid = -1,
            short preBotGid = -1,
            List<int> preGiftUnits = null,
            List<int> preGiftItems = null)
        {
            if (self == null) yield break;
            var rng = new System.Random(rngSeed);
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            GameObject wheel = null;
            try
            {
                var board = GameManager.Board;
                BoardCameraDirector.FocusRelative(board, self.transform, 1.25f, 3f);
                NativeAssetVault.EnsureHarvested();
                wheel = ChaosVisuals.BuildChaosWheelModel(self.transform);
                NativeAssetVault.PlayClip(NativeAssetVault.FuseClip, self.MidPoint, 1.3f, 0.9f);

                float t = 0f;
                while (t < 1.1f && wheel != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    t += Time.deltaTime;
                    float spinDt = Time.timeScale > 0.01f ? Mathf.Min(Time.unscaledDeltaTime, 0.05f) : 0f;
                    float spin = Mathf.Lerp(780f, 150f, Mathf.Clamp01(t / 1.1f));
                    wheel.transform.Rotate(Vector3.up, spin * spinDt);
                    yield return null;
                }
                if (wheel != null) { UnityEngine.Object.Destroy(wheel); wheel = null; }
                if (self == null || board == null || fxGen != BoardNavigationHelper.SessionGeneration) yield break;

                BoardCameraDirector.FocusGlobal(self, 2.4f, 0.55f);
                int roll = preRoll >= 0 ? preRoll : ForgeRand.RngRange(rng, 0, 5);
                switch (roll)
                {
                    case 0:
                        // 众生平等：全员回满血但钥匙强制砍半撒满地（P0-10: 2v2 扣钥匙按队去重）
                        NativeAssetVault.ShowBanner("疯人院事件【众生平等】! 全员回满血但钥匙砍半撒地!", LargeTextType.Neutral, 2.5f);
                        var halvedTeams = new HashSet<GameTeam>();
                        foreach (var p in all)
                        {
                            if (p == null) continue;
                            p.ApplyHeal(Mathf.Max(30, (int)p.maxHealth));
                            var team = GameManager.PlayingTeamMode && p.GamePlayer != null ? p.GamePlayer.GameTeam : null;
                            int drop = 0;
                            if (team == null || halvedTeams.Add(team))
                            {
                                drop = p.Gold / 2;
                                if (drop > 0) p.RemoveGold(drop, true, true);
                            }
                            NativeAssetVault.PopWorldText(p, drop > 0 ? ("满血! -" + drop + "钥匙") : "满血!", WorldTextType.Heal, 2.0f);
                        }
                        break;

                    case 1:
                        // 首尾大颠倒：P1-5 按队去重避免 2v2 同队互换，且优先使用房主预解析 top/bot 杜绝 1.1s 后双端飞错人
                        {
                            var teamUnits = DedupeByTeamIfTeamMode(all);
                            var top = preTopGid >= 0
                                ? TurnStatusManager.FindByGlobalId(preTopGid)
                                : teamUnits.OrderByDescending(p => p.GoalScore).ThenByDescending(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                            var bot = preBotGid >= 0
                                ? TurnStatusManager.FindByGlobalId(preBotGid)
                                : teamUnits.OrderBy(p => p.GoalScore).ThenBy(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                            if (top != null && bot != null && top != bot && top.CurrentNode != null && bot.CurrentNode != null)
                            {
                                string topName = top.GamePlayer != null ? top.GamePlayer.Name : "榜一";
                                string botName = bot.GamePlayer != null ? bot.GamePlayer.Name : "垫底";
                                NativeAssetVault.ShowBanner("疯人院事件【首尾大颠倒】! " + topName + " 与 " + botName + " 位置钥匙全互换!", LargeTextType.Neutral, 2.5f);
                                int gTop = top.Gold;
                                int gBot = bot.Gold;
                                if (ZP.Net.NetSystem.IsServer)
                                {
                                    top.SetGoldCount(gBot, true);
                                    bot.SetGoldCount(gTop, true);
                                }
                                NativeAssetVault.SpawnFlyingKeys(top.MidPoint, bot.MidPoint, 6);
                                var nTop = top.CurrentNode;
                                var nBot = bot.CurrentNode;
                                if (top.PresentScript == null)
                                    ItemForgePlugin.RunFX(BoardNavigationHelper.CoSafeArcToNode(self, top, nBot, 16f, 15f, 0, top == self));
                                if (bot.PresentScript == null)
                                    ItemForgePlugin.RunFX(BoardNavigationHelper.CoSafeArcToNode(self, bot, nTop, 16f, 15f, 0, bot == self));
                            }
                        }
                        break;

                    case 2:
                        // 全员热土豆派对：所有对手集体挂上 2 轮引信热土豆（尊重反弹镜与原生大礼盒）
                        NativeAssetVault.ShowBanner("疯人院事件【热土豆狂欢】! 所有对手头顶挂满传花炸弹!", LargeTextType.PlayerKilled, 2.5f);
                        foreach (var o in others)
                        {
                            if (o == null || o.PresentScript != null) continue;
                            if (TryReflectGlobalHit(self, o, "热土豆", c => TurnStatusManager.ApplyStatus(c, o, "delay_bomb", 2, 8)))
                                continue;
                            TurnStatusManager.ApplyStatus(o, self, "delay_bomb", 2, 8);
                            NativeAssetVault.PopWorldText(o, "喜提传花热土豆!", WorldTextType.SwiftShootersBomb, 2.0f);
                        }
                        break;

                    case 3:
                        // 天降盲盒雨：P0-4 + P1-5 2v2 按队去重、双端调用 GiveItem 同步 ObtainedInventory，并用房主决策包锁定每人抽中道具！
                        NativeAssetVault.ShowBanner("疯人院事件【天降盲盒雨】! 全场每队白领 1 件神秘道具!", LargeTextType.Neutral, 2.5f);
                        if (preGiftUnits != null && preGiftItems != null && preGiftUnits.Count == preGiftItems.Count && preGiftUnits.Count > 0)
                        {
                            for (int i = 0; i < preGiftUnits.Count; i++)
                            {
                                var p = TurnStatusManager.FindByGlobalId((short)preGiftUnits[i]);
                                var pick = ItemForgePlugin.SafeGetItemDetails(preGiftItems[i]);
                                if (p != null && pick != null)
                                {
                                    p.GiveItem(pick.itemIndex, true, Vector3.zero);
                                    NativeAssetVault.PopWorldText(p, "白嫖【" + pick.TranslatedName + "】!", WorldTextType.GiveGold, 2.0f);
                                }
                            }
                        }
                        else
                        {
                            var il = GameManager.ItemList;
                            if (il != null && il.enabledItems != null && il.enabledItems.Length > 0)
                            {
                                var giftUnits = DedupeByTeamIfTeamMode(all);
                                int itemSeed = rng.Next(1, int.MaxValue);
                                ForgeRand.BeginSeed(itemSeed);
                                try
                                {
                                    foreach (var p in giftUnits)
                                    {
                                        if (p == null) continue;
                                        var pick = il.GetRandomItem(p, false);
                                        if (pick != null)
                                        {
                                            p.GiveItem(pick.itemIndex, true, Vector3.zero);
                                            NativeAssetVault.PopWorldText(p, "白嫖【" + pick.TranslatedName + "】!", WorldTextType.GiveGold, 2.0f);
                                        }
                                    }
                                }
                                finally { ForgeRand.EndSeed(); }
                            }
                        }
                        break;

                    default:
                        // 全员仙人掌大乱移：所有人套仙人掌并全体抛物线随机空投（大礼盒内玩家保持原地保护）
                        NativeAssetVault.ShowBanner("疯人院事件【仙人掌大乱飞】! 全员套刺随机空降!", LargeTextType.Neutral, 2.5f);
                        var playable = BoardNavigationHelper.GetPlayableNodes(board);
                        foreach (var p in all)
                        {
                            if (p == null || p.PresentScript != null) continue;
                            NativeAssetVault.SafeEquipCactus(p);
                            if (playable.Count > 0)
                            {
                                var dest = playable[ForgeRand.RngRange(rng, 0, playable.Count)];
                                ItemForgePlugin.RunFX(BoardNavigationHelper.CoSafeArcToNode(self, p, dest, 15f, 14f, 0, p == self));
                            }
                        }
                        break;
                }
                yield return new WaitForSeconds(0.6f);
            }
            finally
            {
                if (wheel != null) UnityEngine.Object.Destroy(wheel);
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>Batch 4 原生级：赌狗命运大转盘（头顶黄金轮盘狂转悬念 + 胜出横幅暴富 vs 翻车爆炸喷满地物理钥匙）</summary>
        private static IEnumerator CoGambleWheel(BoardPlayer self, int winReward, int loseDrop, int rngSeed)
        {
            if (self == null) yield break;
            var rng = new System.Random(rngSeed);
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            GameObject wheel = null;
            try
            {
                var board = GameManager.Board;
                BoardCameraDirector.FocusRelative(board, self.transform, 1.0f, -1f);
                NativeAssetVault.EnsureHarvested();
                wheel = ChaosVisuals.BuildRevolverCylinderModel(self.transform);
                NativeAssetVault.PlayClip(NativeAssetVault.FuseClip, self.MidPoint, 1.25f, 0.85f);

                float t = 0f;
                while (t < 0.95f && wheel != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    t += Time.deltaTime;
                    float spinDt = Time.timeScale > 0.01f ? Mathf.Min(Time.unscaledDeltaTime, 0.05f) : 0f;
                    float spd = Mathf.Lerp(760f, 140f, Mathf.Clamp01(t / 0.95f));
                    wheel.transform.Rotate(Vector3.up, spd * spinDt);
                    yield return null;
                }
                if (wheel != null) { UnityEngine.Object.Destroy(wheel); wheel = null; }
                if (self == null || fxGen != BoardNavigationHelper.SessionGeneration) yield break;

                if (ForgeRand.RngValue(rng) >= 0.45f)
                {
                    self.GiveGold(winReward, true);
                    self.PlayTeleportFX(true);
                    ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, self.MidPoint, 1.2f, 1.0f);
                    NativeAssetVault.ShowBanner("命运转盘大暴富! +" + winReward + " 把钥匙!", LargeTextType.Neutral, 2.0f);
                    NativeAssetVault.PopWorldText(self, "暴富 +" + winReward + " 钥匙!", WorldTextType.GiveGold, 2.1f);
                }
                else
                {
                    int loss = Mathf.Min(loseDrop, Mathf.Max(0, self.Gold));
                    NativeAssetVault.SpawnExplosion(self.MidPoint, 0.85f, 0.85f);
                    BoardCameraDirector.Shake(0.65f);
                    if (loss > 0) self.RemoveGold(loss, true, true);
                    NativeAssetVault.PopWorldText(self, loss > 0 ? ("转盘翻车! 喷掉 " + loss + " 把物理钥匙!") : "转盘翻车! 空手白嫖", WorldTextType.Damage, 2.1f);
                }
                yield return new WaitForSeconds(0.45f);
            }
            finally
            {
                if (wheel != null) UnityEngine.Object.Destroy(wheel);
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        internal static IEnumerator CoInstantBombDetonate(BoardPlayer source, BoardPlayer target, int dmg, bool alsoMute)
        {
            if (target == null) yield break;
            var board = GameManager.Board;
            int epoch = BoardNavigationHelper.TurnActionEpoch;
            bool isCurOwner = board != null && board.CurPlayer == target;
            bool holdLock = isCurOwner && !TurnStatusManager.IsCurrentTurnSkipped(epoch);
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            if (holdLock)
            {
                BoardNavigationHelper.SetCastingLock(target, true);
                if (target.LocalHealth > 0 && target.PlayerState != BoardPlayerState.Dead && target.PlayerState != BoardPlayerState.Dying)
                    target.SetState(BoardPlayerState.Idle, false);
            }
            try
            {
                NativeAssetVault.EnsureHarvested();
                NativeAssetVault.PlayClip(NativeAssetVault.FuseClip, target.MidPoint, 1.35f, 0.95f);
                yield return new WaitForSeconds(0.55f);
                if (target == null || fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                NativeAssetVault.SpawnExplosion(target.MidPoint, 1.25f, 1.0f);
                BoardCameraDirector.Shake(0.9f);
                NativeAssetVault.PopWorldText(target, alsoMute ? ("毒奶反水! -" + dmg + "HP 禁魔") : ("热土豆爆炸! -" + dmg + "HP"), WorldTextType.SwiftShootersBomb, 2.1f);
                ChaosVisuals.SafeRagdoll(target, target.transform.position + Vector3.up, 25f, 1.8f);
                HurtRaw(source, target, dmg, alsoMute ? "ItemForge_CursedPresent" : "ItemForge_HotPotato", true);
                // P0-04: 毒奶反水禁魔必须登记 1 轮 muted 状态，避免永久锁包
                if (alsoMute && target.LocalHealth > 0 && target.PlayerState != BoardPlayerState.Dead && target.PlayerState != BoardPlayerState.Dying)
                    TurnStatusManager.ApplyStatus(target, source, "muted", 1, 0);

                if (isCurOwner && epoch == BoardNavigationHelper.TurnActionEpoch)
                {
                    bool dead = target.LocalHealth <= 0 || target.PlayerState == BoardPlayerState.Dead || target.PlayerState == BoardPlayerState.Dying;
                    if (dead)
                    {
                        if (ZP.Net.NetSystem.IsServer)
                            ItemForgePlugin.RunFX(ForgeAimSession.CoRecoverDeadTurnOwner(target, epoch));
                    }
                    else if (holdLock)
                    {
                        bool boardActionBusy = board != null && (board.CurActionType != BoardActionType.NoAction || board.QueuedActionsCount > 0);
                        if (BoardNavigationHelper.ActiveAsyncEffects <= 1 &&
                            !boardActionBusy &&
                            target.PlayerState == BoardPlayerState.Idle &&
                            BoardNavigationHelper.CanRestoreTurnInput(target, board, epoch, false))
                        {
                            ForgeAimSession.RestoreTurnStateOnly(target);
                        }
                        else if (boardActionBusy || BoardNavigationHelper.ActiveAsyncEffects > 1)
                        {
                            ForgeAimSession.ScheduleRestoreTurnInput(target, 0.25f);
                        }
                    }
                }
            }
            finally
            {
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
                if (holdLock && !TurnStatusManager.IsCurrentTurnSkipped(epoch) && BoardNavigationHelper.ActiveAsyncEffects <= 0)
                    BoardNavigationHelper.SetCastingLock(target, false);
            }
        }

        internal static IEnumerator CoGiantPopNow(BoardPlayer source, BoardPlayer target, Vector3 origScale, int dmg)
        {
            if (target == null) yield break;
            var board = GameManager.Board;
            int epoch = BoardNavigationHelper.TurnActionEpoch;
            bool isCurOwner = board != null && board.CurPlayer == target;
            bool holdLock = isCurOwner && !TurnStatusManager.IsCurrentTurnSkipped(epoch);
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            if (holdLock)
            {
                BoardNavigationHelper.SetCastingLock(target, true);
                if (target.LocalHealth > 0 && target.PlayerState != BoardPlayerState.Dead && target.PlayerState != BoardPlayerState.Dying)
                    target.SetState(BoardPlayerState.Idle, false);
            }
            try
            {
                NativeAssetVault.EnsureHarvested();
                NativeAssetVault.PlayClip(NativeAssetVault.SpringPopClip, target.MidPoint, 0.65f, 0.95f);
                float t = 0f;
                float osc = 0f;
                while (t < 0.85f && target != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    t += Time.deltaTime;
                    osc += Time.timeScale > 0.01f ? Mathf.Min(Time.unscaledDeltaTime, 0.05f) : 0f;
                    float s = Mathf.Lerp(1.45f, 2.35f, Mathf.Clamp01(t / 0.85f)) + Mathf.Sin(osc * 22f) * 0.09f;
                    target.transform.localScale = origScale * s;
                    yield return null;
                }
                if (target != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    // P1-04: 通过 RecomputePlayerState 恢复正确体型（保留仍生效的压扁/缩小状态）
                    TurnStatusManager.RecomputePlayerState(target);
                    NativeAssetVault.SpawnExplosion(target.MidPoint, 1.3f, 1.0f);
                    BoardCameraDirector.Shake(0.95f);
                    NativeAssetVault.PopWorldText(target, "气球撑爆! -" + dmg + "HP", WorldTextType.SwiftShootersBomb, 2.1f);
                    ChaosVisuals.SafeRagdoll(target, target.transform.position + Vector3.down, 25f, 1.8f);
                    HurtRaw(source, target, dmg, "ItemForge_GiantPop", true);

                    if (isCurOwner && epoch == BoardNavigationHelper.TurnActionEpoch)
                    {
                        bool dead = target.LocalHealth <= 0 || target.PlayerState == BoardPlayerState.Dead || target.PlayerState == BoardPlayerState.Dying;
                        if (dead)
                        {
                            if (ZP.Net.NetSystem.IsServer)
                                ItemForgePlugin.RunFX(ForgeAimSession.CoRecoverDeadTurnOwner(target, epoch));
                        }
                        else if (holdLock)
                        {
                            bool boardActionBusy = board != null && (board.CurActionType != BoardActionType.NoAction || board.QueuedActionsCount > 0);
                            if (BoardNavigationHelper.ActiveAsyncEffects <= 1 &&
                                !boardActionBusy &&
                                target.PlayerState == BoardPlayerState.Idle &&
                                BoardNavigationHelper.CanRestoreTurnInput(target, board, epoch, false))
                            {
                                ForgeAimSession.RestoreTurnStateOnly(target);
                            }
                            else if (boardActionBusy || BoardNavigationHelper.ActiveAsyncEffects > 1)
                            {
                                ForgeAimSession.ScheduleRestoreTurnInput(target, 0.25f);
                            }
                        }
                    }
                }
            }
            finally
            {
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
                if (holdLock && !TurnStatusManager.IsCurrentTurnSkipped(epoch) && BoardNavigationHelper.ActiveAsyncEffects <= 0)
                    BoardNavigationHelper.SetCastingLock(target, false);
            }
        }

        private static IEnumerator CoSkyDrop(BoardPlayer source, BoardPlayer target, BoardNode dest, int fallDmg)
        {
            if (target == null || dest == null) yield break;
            // P1-1: 起飞前先过统一防御管线（与 arc_yeet/boing_bounce/black_hole 对齐，仙人掌/大礼盒起飞前即格挡，幽灵免摔伤且不布娃娃）
            var launchDef = EffectDefenseHelper.ApplyDefense(EffectCategory.DisplacementWithDamage, source, target, source != null ? source.transform.position : target.transform.position, 20f);
            if (launchDef.Outcome != DefenseOutcome.Proceed) yield break;

            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            BoardNavigationHelper.SetCustomFlight(target, true);
            GameObject booster = null;
            try
            {
                var board = GameManager.Board;
                BoardCameraDirector.FocusRelative(board, target.transform, 1.35f, 3f);
                booster = ChaosVisuals.BuildRocketBoosterModel(target.transform);
                // P0-01: 配合 SetCustomFlight 避免次帧 MoveArc 残值瞬移
                target.SetState(BoardPlayerState.MoveArc, false);
                if (target.PlayerAnimation != null) target.PlayerAnimation.Grounded = false;
                target.PlayTeleportFX(true);
                NativeAssetVault.EnsureHarvested();
                if (NativeAssetVault.RocketClip != null)
                    NativeAssetVault.PlayClip(NativeAssetVault.RocketClip, target.transform.position, 1.25f, 0.8f);
                else
                    ChaosVisuals.PlayPitchedClip(source != null ? source.blinkClip : null, target.transform.position, 1.55f, 1f);

                var startPos = target.transform.position;
                var origRot = target.transform.rotation;
                float t = 0f;
                while (t < 0.72f && target != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    t += Time.deltaTime;
                    float spinDt = Time.timeScale > 0.01f ? Mathf.Min(Time.unscaledDeltaTime, 0.05f) : 0f;
                    float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / 0.72f));
                    target.transform.position = startPos + Vector3.up * (18f * k);
                    target.transform.Rotate(Vector3.up, 420f * spinDt);
                    yield return null;
                }
                if (booster != null) { UnityEngine.Object.Destroy(booster); booster = null; }
                if (target == null || fxGen != BoardNavigationHelper.SessionGeneration) yield break;

                target.CurrentNode = dest;
                var destPos = dest.GetPlayersSlotPosition(target);
                if (NativeAssetVault.WooshClip != null) NativeAssetVault.PlayClip(NativeAssetVault.WooshClip, destPos, 1.05f, 0.9f);
                t = 0f;
                while (t < 0.48f && target != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    t += Time.deltaTime;
                    float u = Mathf.Clamp01(t / 0.48f);
                    float k = u * u;
                    target.transform.position = Vector3.Lerp(destPos + Vector3.up * 18f, destPos, k);
                    yield return null;
                }

                if (target != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    target.transform.rotation = origRot;
                    BoardNavigationHelper.SetCustomFlight(target, false);
                    target.SetState(BoardPlayerState.Idle, false);
                    if (target.PlayerAnimation != null) target.PlayerAnimation.Grounded = true;
                    BoardNavigationHelper.SyncPlayerSlotAndDice(target);
                    BoardCameraDirector.Shake(0.85f);
                    NativeAssetVault.SpawnExplosion(destPos, 0.85f, 0.8f);
                    if (launchDef.AllowRagdoll) ChaosVisuals.SafeRagdoll(target, destPos + Vector3.up * 3f, 22f, 1.8f);
                    HurtRaw(source, target, fallDmg, "ItemForge_SkyDrop", true);
                    yield return new WaitForSeconds(0.55f);
                    if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                    bool isCur = target == (board != null ? board.CurPlayer : null);
                    yield return BoardNavigationHelper.CoTriggerTileArrival(target, dest, isCur, isCur);
                }
            }
            finally
            {
                BoardNavigationHelper.SetCustomFlight(target, false);
                if (booster != null) UnityEngine.Object.Destroy(booster);
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>Batch 2 原生级：天降 3D 炽热陨石（官方地面预警圈 + 高空呼啸音 + 仙人掌反制 + 官方火焰爆炸 + 物理掉钥匙）</summary>
        private static IEnumerator CoMeteorSlam(BoardPlayer source, BoardPlayer target, int dmg)
        {
            if (target == null) yield break;
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            GameObject ring = null;
            GameObject meteor = null;
            try
            {
                var board = GameManager.Board;
                BoardCameraDirector.FocusRelative(board, target.transform, 1.25f, 3f);
                NativeAssetVault.EnsureHarvested();
                var impactPos = target.transform.position;
                ring = NativeAssetVault.SpawnGroundTargeter(impactPos);
                if (NativeAssetVault.WooshClip != null)
                    NativeAssetVault.PlayClip(NativeAssetVault.WooshClip, impactPos, 0.85f, 0.95f);

                yield return new WaitForSeconds(0.32f);
                if (target == null || fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                impactPos = target.transform.position;
                meteor = ChaosVisuals.BuildMeteorModel(impactPos + new Vector3(5f, 22f, 5f));

                float t = 0f;
                while (t < 0.62f && meteor != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    t += Time.deltaTime;
                    float k = (t / 0.62f) * (t / 0.62f);
                    meteor.transform.position = Vector3.Lerp(impactPos + new Vector3(5f, 22f, 5f), impactPos + Vector3.up * 0.5f, k);
                    meteor.transform.Rotate(new Vector3(280f, 360f, 180f) * Time.deltaTime);
                    yield return null;
                }
                if (meteor != null) { UnityEngine.Object.Destroy(meteor); meteor = null; }
                if (ring != null) { UnityEngine.Object.Destroy(ring); ring = null; }
                if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;

                if (target != null)
                {
                    NativeAssetVault.SpawnExplosion(impactPos + Vector3.up * 0.4f, 1.35f, 1.0f);
                    BoardCameraDirector.Shake(1.05f);
                    var meteorDef = EffectDefenseHelper.ApplyDefense(EffectCategory.DamageWithRagdoll, source, target, impactPos + Vector3.up * 2f, 26f);
                    if (meteorDef.Outcome == DefenseOutcome.Proceed)
                    {
                        if (meteorDef.AllowRagdoll) ChaosVisuals.SafeRagdoll(target, impactPos + Vector3.up * 2f, 26f, 2.0f);
                        if (meteorDef.AllowDamage) HurtRaw(source, target, dmg, "ItemForge_Meteor", true);
                    }
                    yield return new WaitForSeconds(0.45f);
                }
            }
            finally
            {
                if (meteor != null) UnityEngine.Object.Destroy(meteor);
                if (ring != null) UnityEngine.Object.Destroy(ring);
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>Batch 2 原生级：大风车布娃娃重拳（巨型 3D 弹簧拳套飞冲 + 官方拳击呼啸/命中爆星 + 仙人掌反制 + 物理掉钥匙）</summary>
        private static IEnumerator CoRagdollPunch(BoardPlayer source, BoardPlayer target, int dmg)
        {
            if (target == null) yield break;
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            GameObject glove = null;
            try
            {
                var board = GameManager.Board;
                BoardCameraDirector.FocusRelative(board, target.transform, 1.12f, 0f);
                NativeAssetVault.EnsureHarvested();
                Vector3 hitPos = target.MidPoint;
                Vector3 dir = source != null ? (target.transform.position - source.transform.position) : Vector3.forward;
                dir.y = 0f;
                if (dir.sqrMagnitude < 0.01f) dir = Vector3.forward;
                dir.Normalize();

                Vector3 startPos = hitPos - dir * 5.2f;
                glove = ChaosVisuals.BuildBoxingPunchModel(startPos, hitPos);
                NativeAssetVault.PlayClip(NativeAssetVault.PunchWooshClip ?? NativeAssetVault.SwingClip, startPos, 1.05f, 0.95f);

                float t = 0f;
                while (t < 0.24f && glove != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    t += Time.deltaTime;
                    float k = Mathf.SmoothStep(0f, 1f, t / 0.24f);
                    glove.transform.position = Vector3.Lerp(startPos, hitPos - dir * 0.45f, k);
                    yield return null;
                }
                if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;

                if (target != null)
                {
                    NativeAssetVault.SpawnImpact(hitPos, 1.0f);
                    BoardCameraDirector.Shake(0.8f);
                    var punchDef = EffectDefenseHelper.ApplyDefense(EffectCategory.DamageWithRagdoll, source, target, startPos, 24f);
                    if (punchDef.Outcome == DefenseOutcome.Proceed)
                    {
                        if (punchDef.AllowRagdoll) ChaosVisuals.SafeRagdoll(target, startPos, 30f, 2.0f);
                        if (punchDef.AllowDamage) HurtRaw(source, target, dmg, "ItemForge_Punch", true);
                    }
                }
                yield return new WaitForSeconds(0.28f);
            }
            finally
            {
                if (glove != null) UnityEngine.Object.Destroy(glove);
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>Batch 2 原生级：彩虹一脚踹飞（官方挥击/命中特效 + 仙人掌反制 + 彩虹粒子拖尾 + 越墙安全落地触发格子事件）</summary>
        private static IEnumerator CoRainbowArcYeet(BoardPlayer source, BoardPlayer target, BoardNode dest, int dmg)
        {
            if (target == null || dest == null) yield break;
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            GameObject ribbon = null;
            try
            {
                var board = GameManager.Board;
                BoardCameraDirector.FocusRelative(board, target.transform, 1.35f, 5f);
                NativeAssetVault.EnsureHarvested();
                NativeAssetVault.PlayClip(NativeAssetVault.SwingClip, target.MidPoint, 1.1f, 0.95f);
                NativeAssetVault.SpawnImpact(target.MidPoint, 0.95f);

                var yeetDef = EffectDefenseHelper.ApplyDefense(EffectCategory.DisplacementWithDamage, source, target, source != null ? source.transform.position : target.transform.position, 22f);
                if (yeetDef.Outcome != DefenseOutcome.Proceed)
                {
                    yield return new WaitForSeconds(0.45f);
                    yield break;
                }

                ribbon = new GameObject("Forge_RainbowTrail");
                ribbon.transform.SetParent(target.transform, false);
                ribbon.transform.localPosition = new Vector3(0f, 0.9f, 0f);
                ChaosVisuals.AttachParticles(ribbon.transform, new Color(1f, 0.25f, 0.55f), new Color(0.15f, 0.85f, 1f), 0.34f, 0.6f, 60f, 0.25f, 0.2f);

                target.MoveArc(dest, 15.5f, 16f);
                float w = 0f;
                while (target != null && (target.PlayerState == BoardPlayerState.MoveArc || target.PlayerState == BoardPlayerState.MoveJump) && w < 5.0f && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    w += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (ribbon != null) { UnityEngine.Object.Destroy(ribbon); ribbon = null; }
                if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;

                if (target != null)
                {
                    BoardNavigationHelper.SyncPlayerSlotAndDice(target);
                    NativeAssetVault.SpawnExplosion(target.transform.position, 0.72f, 0.75f);
                    BoardCameraDirector.Shake(0.7f);
                    if (dmg > 0)
                    {
                        if (yeetDef.AllowRagdoll) ChaosVisuals.SafeRagdoll(target, target.transform.position + Vector3.up, 20f, 1.5f);
                        HurtRaw(source, target, dmg, "ItemForge_RainbowYeet", true);
                    }
                    yield return new WaitForSeconds(0.45f);
                    if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                    yield return BoardNavigationHelper.CoTriggerTileArrival(target, dest, target == (board != null ? board.CurPlayer : null), target == (board != null ? board.CurPlayer : null));
                }
            }
            finally
            {
                if (ribbon != null) UnityEngine.Object.Destroy(ribbon);
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>Batch 2 原生级：失控弹簧跳跳鞋（脚底 3D 金弹簧 + 升调官方弹簧音 + 仙人掌反制 + 3 连跳可行走格 + 落地事件）</summary>
        private static IEnumerator CoBoingBounce(BoardPlayer source, BoardPlayer target, List<BoardNode> playable, int dmgPerHop, int rngSeed)
        {
            if (target == null || playable == null || playable.Count == 0) yield break;
            var rng = new System.Random(rngSeed);
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            GameObject springs = null;
            try
            {
                BoardNode lastNode = null;
                var board = GameManager.Board;
                BoardCameraDirector.FocusRelative(board, target.transform, 1.3f, 3f);
                NativeAssetVault.EnsureHarvested();
                var boingDef = EffectDefenseHelper.ApplyDefense(EffectCategory.DisplacementWithDamage, source, target, source != null ? source.transform.position : target.transform.position, 16f);
                if (boingDef.Outcome != DefenseOutcome.Proceed)
                {
                    yield return new WaitForSeconds(0.45f);
                    yield break;
                }

                springs = ChaosVisuals.BuildSpringShoesModel(target.transform);
                for (int i = 0; i < 3; i++)
                {
                    if (target == null || fxGen != BoardNavigationHelper.SessionGeneration ||
                        target.LocalHealth <= 0 || target.PlayerState == BoardPlayerState.Dead || target.PlayerState == BoardPlayerState.Dying)
                        yield break;
                    var node = playable[ForgeRand.RngRange(rng, 0, playable.Count)];
                    if (node != null)
                    {
                        lastNode = node;
                        target.MoveArc(node, 16.5f, 12f);
                        var boingClip = NativeAssetVault.SpringPopClip ?? (source != null ? source.blinkClip : null);
                        NativeAssetVault.PlayClip(boingClip, target.transform.position, 1.15f + i * 0.22f, 0.95f);
                        float w = 0f;
                        while (target != null && target.PlayerState == BoardPlayerState.MoveArc && w < 2.5f && fxGen == BoardNavigationHelper.SessionGeneration)
                        {
                            w += Time.unscaledDeltaTime;
                            yield return null;
                        }
                        if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                    }
                    if (target != null && dmgPerHop > 0 && target.LocalHealth > 0 &&
                        target.PlayerState != BoardPlayerState.Dead && target.PlayerState != BoardPlayerState.Dying)
                    {
                        NativeAssetVault.SpawnImpact(target.transform.position, 0.75f);
                        BoardCameraDirector.Shake(0.4f);
                        HurtRaw(source, target, dmgPerHop, "ItemForge_Boing", i == 2);
                    }
                }
                if (springs != null) { UnityEngine.Object.Destroy(springs); springs = null; }
                if (target != null && lastNode != null && fxGen == BoardNavigationHelper.SessionGeneration &&
                    target.LocalHealth > 0 && target.PlayerState != BoardPlayerState.Dead && target.PlayerState != BoardPlayerState.Dying)
                {
                    BoardNavigationHelper.SyncPlayerSlotAndDice(target);
                    yield return new WaitForSeconds(0.25f);
                    if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;
                    yield return BoardNavigationHelper.CoTriggerTileArrival(target, lastNode, target == (board != null ? board.CurPlayer : null), target == (board != null ? board.CurPlayer : null));
                }
            }
            finally
            {
                if (springs != null) UnityEngine.Object.Destroy(springs);
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>Batch 2 原生级：紫色引力黑洞（官方传送门漩涡 + 磁铁电流嗡鸣 + 仙人掌反制 + 官方爆炸坍缩 + 满地物理钥匙）</summary>
        private static IEnumerator CoBlackHole(BoardPlayer self, List<BoardPlayer> others, int dmg)
        {
            if (self == null || self.CurrentNode == null) yield break;
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            GameObject hole = null;
            PortalEffect vortex = null;
            try
            {
                NativeAssetVault.EnsureHarvested();
                hole = ChaosVisuals.BuildBlackHoleModel(self.transform);
                vortex = PortalEffect.Spawn(self.transform.position + Vector3.up * 0.08f, Vector3.up, PortalOrientation.Horizontal, self.gameObject, true);
                NativeAssetVault.PlayClip(NativeAssetVault.ElectricClip, self.MidPoint, 0.72f, 0.95f);

                float t = 0f;
                while (t < 0.75f && hole != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    t += Time.deltaTime;
                    float spinDt = Time.timeScale > 0.01f ? Mathf.Min(Time.unscaledDeltaTime, 0.05f) : 0f;
                    float s = Mathf.Lerp(0.25f, 1.35f, Mathf.Clamp01(t / 0.75f));
                    hole.transform.localScale = new Vector3(s, s, s);
                    hole.transform.Rotate(Vector3.up, 380f * spinDt);
                    yield return null;
                }
                if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;

                var pulled = new List<BoardPlayer>();
                ForgeDiagnostics.Record("GlobalHit", "kind=black_hole caster=" + (self.GamePlayer != null ? self.GamePlayer.Name : "player") + " hostileCount=" + others.Count + " dmg=" + dmg);
                foreach (var o in others)
                {
                    if (o == null) continue;
                    if (TryReflectGlobalHit(self, o, "黑洞", c => { if (dmg > 0) HurtRaw(o, c, dmg, "ItemForge_ReflectBlackHole", true); }))
                        continue;
                    if (EffectDefenseHelper.ApplyDefense(EffectCategory.DisplacementWithDamage, self, o, self.transform.position, 18f).Outcome != DefenseOutcome.Proceed)
                        continue;
                    o.MoveArc(self.CurrentNode, 16f, 14f);
                    pulled.Add(o);
                }
                float w = 0f;
                while (w < 3.4f && fxGen == BoardNavigationHelper.SessionGeneration && pulled.Any(o => o != null && o.PlayerState == BoardPlayerState.MoveArc))
                {
                    w += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (hole != null) { UnityEngine.Object.Destroy(hole); hole = null; }
                if (vortex != null) { vortex.Release(true); vortex = null; }
                if (fxGen != BoardNavigationHelper.SessionGeneration) yield break;

                NativeAssetVault.SpawnExplosion(self.MidPoint, 1.35f, 1.0f);
                BoardCameraDirector.Shake(0.95f);
                foreach (var o in pulled)
                {
                    if (o == null) continue;
                    BoardNavigationHelper.SyncPlayerSlotAndDice(o);
                    if (!TurnStatusManager.HasActiveStatus(o, "ghost"))
                        ChaosVisuals.SafeRagdoll(o, self.transform.position, 22f, 1.6f);
                    if (dmg > 0) HurtRaw(self, o, dmg, "ItemForge_BlackHole", true);
                }
                yield return new WaitForSeconds(0.45f);
            }
            finally
            {
                if (hole != null) UnityEngine.Object.Destroy(hole);
                if (vortex != null) { try { vortex.Release(true); } catch { } }
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        /// <summary>Batch 2 原生级：俄罗斯轮盘左轮（3D 黄金六发弹巢 + 官方引信声 + 官方霰弹枪火烟迹 + 爆炸 + 官方 3D 飞钥匙赏金）</summary>
        private static IEnumerator CoRussianRoulette(BoardPlayer self, List<BoardPlayer> others, int dmg, int keyReward, int rngSeed)
        {
            if (self == null) yield break;
            var rng = new System.Random(rngSeed);
            int fxGen = BoardNavigationHelper.BeginAsyncEffect();
            GameObject cyl = null;
            try
            {
                var board = GameManager.Board;
                BoardCameraDirector.FocusRelative(board, self.transform, 1.0f, -1f);
                NativeAssetVault.EnsureHarvested();
                cyl = ChaosVisuals.BuildRevolverCylinderModel(self.transform);
                NativeAssetVault.PlayClip(NativeAssetVault.FuseClip, self.MidPoint, 1.15f, 0.9f);

                float t = 0f;
                while (t < 1.15f && cyl != null && fxGen == BoardNavigationHelper.SessionGeneration)
                {
                    t += Time.deltaTime;
                    float spinDt = Time.timeScale > 0.01f ? Mathf.Min(Time.unscaledDeltaTime, 0.05f) : 0f;
                    float spin = Mathf.Lerp(780f, 160f, Mathf.Clamp01(t / 1.15f));
                    cyl.transform.Rotate(Vector3.up, spin * spinDt);
                    yield return null;
                }
                if (cyl != null) { UnityEngine.Object.Destroy(cyl); cyl = null; }
                if (self == null || fxGen != BoardNavigationHelper.SessionGeneration) yield break;

                if (ForgeRand.RngValue(rng) < 0.35f)
                {
                    NativeAssetVault.SpawnBulletTrail(self.MidPoint + Vector3.up * 0.6f, self.MidPoint);
                    NativeAssetVault.SpawnExplosion(self.MidPoint, 1.0f, 0.95f);
                    BoardCameraDirector.Shake(0.9f);
                    ChaosVisuals.SafeRagdoll(self, self.transform.position + Vector3.up, 26f, 1.8f);
                    HurtRaw(self, self, dmg, "ItemForge_RouletteSelf", true);
                }
                else
                {
                    var leader = PickConditionTarget(self, others, "leader", "russian_roulette");
                    if (leader != null)
                    {
                        if (board != null && board.Camera != null)
                            board.Camera.SetTrackedObject(leader.transform, Vector3.zero);
                        NativeAssetVault.SpawnBulletTrail(self.MidPoint, leader.MidPoint);
                        NativeAssetVault.SpawnExplosion(leader.MidPoint, 1.15f, 0.95f);
                        BoardCameraDirector.Shake(0.95f);
                        var rouletteDef = EffectDefenseHelper.ApplyDefense(EffectCategory.DamageWithRagdoll, self, leader, self.transform.position, 26f);
                        if (rouletteDef.Outcome == DefenseOutcome.Proceed)
                        {
                            if (rouletteDef.AllowRagdoll) ChaosVisuals.SafeRagdoll(leader, self.transform.position, 26f, 1.8f);
                            if (rouletteDef.AllowDamage) HurtRaw(self, leader, dmg, "ItemForge_RouletteWin", true);
                        }
                        NativeAssetVault.SpawnFlyingKeys(leader.MidPoint, self.MidPoint, Mathf.Min(8, keyReward));
                    }
                    self.GiveGold(keyReward, true);
                    ChaosVisuals.PlayPitchedClip(self.sfxCurrencyGain, self.MidPoint, 1.1f, 1.0f);
                }
                yield return new WaitForSeconds(0.55f);
            }
            finally
            {
                if (cyl != null) UnityEngine.Object.Destroy(cyl);
                BoardNavigationHelper.EndAsyncEffectScoped(fxGen);
            }
        }

        private static IEnumerator CoDelayedHurt(BoardPlayer source, BoardPlayer target, int dmg, float delay, bool ragdoll)
        {
            yield return new WaitForSeconds(delay);
            if (target == null) yield break;
            BoardCameraDirector.Shake(0.55f);
            if (ragdoll) ChaosVisuals.SafeRagdoll(target, target.transform.position + Vector3.up, 18f, 1.5f);
            Hurt(source, target, dmg);
        }

        /// <summary>
        /// 严格目标判定：按游戏官方排名 CurScorePosition / 奖杯 / 金币 / 血量 / 现场真随机
        /// </summary>
        internal static BoardPlayer PickConditionTarget(BoardPlayer self, List<BoardPlayer> others, string configuredMode, string kind, string fallbackMode = "leader")
        {
            if (configuredMode == "self") return self;
            if (others == null) return null;
            others = others.Where(p => IsHostileTarget(self, p)).ToList();
            if (others.Count == 0) return null;
            string mode = string.IsNullOrEmpty(configuredMode) || configuredMode == "auto" || configuredMode == "manual"
                ? DefaultTargetMode(kind, fallbackMode)
                : configuredMode;

            switch (mode)
            {
                case "leader":
                    return others
                        .OrderByDescending(p => p.GoalScore)
                        .ThenByDescending(p => p.Gold)
                        .ThenBy(p => p.CurScorePosition)
                        .ThenBy(p => TurnStatusManager.KeyOf(p))
                        .FirstOrDefault();
                case "richest":
                    return others.OrderByDescending(p => p.Gold).ThenByDescending(p => p.GoalScore).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                case "poorest":
                    return others.OrderBy(p => p.Gold).ThenBy(p => p.GoalScore).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                case "lowest_hp":
                    return others.OrderBy(p => p.LocalHealth).ThenByDescending(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                case "highest_hp":
                    return others.OrderByDescending(p => p.LocalHealth).ThenByDescending(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                case "random":
                    return others[ForgeRand.Range(0, others.Count)];
                default:
                    return others.OrderByDescending(p => p.GoalScore).ThenByDescending(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
            }
        }

        internal static bool IsAvailableTarget(BoardPlayer p)
        {
            return p != null && p.LocalHealth > 0 && p.PlayerState != BoardPlayerState.Dead && p.PlayerState != BoardPlayerState.Dying && !p.TwitchMapEvent;
        }

        /// <summary>P1-5: 严格敌队判定（用于全图时停/禁魔，即使开启友伤也绝不误冻/误禁己方 2v2 队友）</summary>
        internal static bool IsEnemyTeamOrSolo(BoardPlayer self, BoardPlayer candidate)
        {
            if (!IsAvailableTarget(candidate) || candidate == self) return false;
            if (self == null || GameManager.PlayingSoloMode) return true;
            var sg = self.GamePlayer;
            var cg = candidate.GamePlayer;
            if (sg == null || cg == null || sg.GameTeam == null || cg.GameTeam == null) return true;
            return sg.GameTeam.TeamID != cg.GameTeam.TeamID;
        }

        /// <summary>S01: 团队模式友军伤害联动：单人模式或开启队友误伤时全员可选；团队模式关闭友伤时自动屏蔽同队队友</summary>
        internal static bool IsHostileTarget(BoardPlayer self, BoardPlayer candidate)
        {
            if (!IsAvailableTarget(candidate) || candidate == self) return false;
            if (self == null) return true;
            if (GameManager.PlayingSoloMode || GameManager.IsBoardItemTeamFriendlyFireEnabled) return true;
            var sg = self.GamePlayer;
            var cg = candidate.GamePlayer;
            if (sg == null || cg == null || sg.GameTeam == null || cg.GameTeam == null) return true;
            return sg.GameTeam.TeamID != cg.GameTeam.TeamID;
        }

        internal static string DefaultTargetMode(string kind, string fallbackMode)
        {
            if (kind == "shrink_ant" || kind == "tornado_spin" || kind == "ghost_cloak" || kind == "rob_item" ||
                kind == "steal" || kind == "burn_gold" || kind == "item_clone" || kind == "key_parasite") return "richest";
            if (kind == "execute") return "lowest_hp";
            if (kind == "hp_swap") return "highest_hp";
            return fallbackMode;
        }

        private static void Hurt(BoardPlayer source, BoardPlayer target, int dmg)
        {
            HurtRaw(source, target, dmg, "ItemForge", true);
        }

        internal static void HurtRaw(BoardPlayer source, BoardPlayer target, int dmg, string details, bool dropKeys = true)
        {
            if (target == null || dmg <= 0) return;
            var d = new DamageInstance();
            d.damage = dmg;
            d.hitAnim = true;
            d.sound = true;
            d.volume = 1f;
            d.origin = source != null ? source.transform.position : target.transform.position;
            d.ragdoll = false;
            d.blood = true;
            d.bloodVel = 1f;
            d.bloodAmount = 0.6f;
            d.removeKeys = dropKeys; // 对齐原生伤害机制：命中打掉物理3D钥匙，可被别人捡走或磁铁吸走！
            d.details = details;
            d.killer = source;
            target.ApplyDamage(d);
        }
    }
}
