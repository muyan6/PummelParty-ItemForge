using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

namespace ItemForge
{
    // ============================ v1.2 扩展玩法伴生存档模型 ============================
    internal class LandlordTileRecord
    {
        public int nodeId;
        public short ownerGlobalId;
        public string ownerName = "";
        public int level = 1; // 1..3
    }

    internal class RoamingShopStockRecord
    {
        public int itemIndex = -1;
        public ulong itemId;
        public string name = "";
        public string desc = "";
        public int price = 8;
        public bool sold;
    }

    internal class RoamingShopSaveRecord
    {
        public int nodeId = -1;
        public int spawnedTurn = -1;
        public List<RoamingShopStockRecord> stocks = new List<RoamingShopStockRecord>();
    }

    internal class BoardModesSyncPacket
    {
        public bool landlordEnabled;
        public bool roamingShopEnabled;
        public int completedTurnEpoch = -1;
        public bool turnCompleted;
        public short completedActorGid = -1;
        public List<LandlordTileRecord> tiles = new List<LandlordTileRecord>();
        public RoamingShopSaveRecord shop = null;
        public short rentPayerGid = -1;
        public short rentOwnerGid = -1;
        public string rentOwnerName = "";
        public int rentTileLevel = 0;
        public int rentPaid = 0;
    }

    /// <summary>
    /// v1.2 可选扩展玩法引擎（默认关闭，房主配置全员权威同步 + 伴生存档 + AI 自动决策 + 无死锁 EndTurn 门控）：
    /// 1) 大富翁买地收租模式 (landlordModeEnabled)：普通棋盘格买地/升级(Lv1→Lv3)/自动收租/强行收购 + 3D 领地光环与旗帜
    /// 2) 流动黑市道具商店 (roamingShopEnabled)：每 3 回合随机刷新 3D 紫金黑市摊位，上架 3 件全生效池（含自定义/DIY）道具
    /// </summary>
    internal static class BoardModesManager
    {
        internal const int BUY_COST = 10;
        internal const int UPGRADE_LV2_COST = 12;
        internal const int UPGRADE_LV3_COST = 18;
        internal const int SHOP_RELOCATE_TURNS = 3;

        private const byte ACT_SKIP = 0;
        private const byte ACT_LANDLORD_BUY = 1;
        private const byte ACT_LANDLORD_UPGRADE = 2;
        private const byte ACT_LANDLORD_BUYOUT = 3;
        private const byte ACT_SHOP_BUY_SLOT = 4;

        private enum PromptMode
        {
            None = 0,
            LandlordBuy = 1,
            LandlordUpgrade = 2,
            LandlordBuyout = 3,
            RoamingShop = 4,
            WaitingHost = 5
        }

        // 运行态开关（房主读本地 Cfg，客机以房主同步包为准）
        private static bool _hostLandlordEnabled;
        private static bool _hostRoamingShopEnabled;
        private static bool _hasHostConfig;
        private static int _lastSyncedBoardId = -1;

        // 大富翁领地数据与 3D 视觉
        private static readonly Dictionary<int, LandlordTileRecord> Tiles = new Dictionary<int, LandlordTileRecord>();
        private static readonly Dictionary<int, GameObject> TileVisuals = new Dictionary<int, GameObject>();

        // 流动黑市数据与 3D 视觉
        private static int _shopNodeId = -1;
        private static int _shopSpawnedTurn = -1;
        private static readonly List<RoamingShopStockRecord> ShopStocks = new List<RoamingShopStockRecord>();
        private static GameObject _shopVisual;
        private static Transform _shopCrystal;

        private static readonly System.Reflection.FieldInfo F_BoardCurrentAction = HarmonyLib.AccessTools.Field(typeof(GameBoardController), "currentAction");
        private static readonly System.Reflection.FieldInfo F_BoardWeaponNodes = HarmonyLib.AccessTools.Field(typeof(GameBoardController), "weaponNodes");

        // EndTurn 无死锁暂停门控与交互弹窗状态（使用纯逻辑跨端锁步门控，彻底杜绝原生 ActionSimple(EndTurn) 误关客机买地框与换图 epoch 错位）
        private static readonly BoardModesGateState EndTurnGate = new BoardModesGateState();
        private static int _promptTurnEpoch = -1;
        private static PromptMode _promptMode = PromptMode.None;
        private static BoardPlayer _promptPlayer;
        private static BoardNode _promptNode;
        private static float _promptExpiresAt;
        private static bool _clientActionSent;
        private static int _promptRentPaid;

        internal static bool LandlordActive
        {
            get
            {
                if (ZP.Net.NetSystem.IsServer)
                    return ItemForgePlugin.Cfg != null && ItemForgePlugin.Cfg.landlordModeEnabled;
                return _hasHostConfig && _hostLandlordEnabled;
            }
        }

        internal static bool RoamingShopActive
        {
            get
            {
                if (ZP.Net.NetSystem.IsServer)
                    return ItemForgePlugin.Cfg != null && ItemForgePlugin.Cfg.roamingShopEnabled;
                return _hasHostConfig && _hostRoamingShopEnabled;
            }
        }

        internal static bool HasActivePrompt
        {
            get { return _promptMode != PromptMode.None; }
        }

        internal static int RentForLevel(int level)
        {
            if (level >= 3) return 20;
            if (level == 2) return 12;
            return 6;
        }

        internal static int UpgradeCostForLevel(int currentLevel)
        {
            return currentLevel <= 1 ? UPGRADE_LV2_COST : UPGRADE_LV3_COST;
        }

        internal static int BuyoutCostForLevel(int currentLevel)
        {
            return currentLevel <= 1 ? 20 : 36;
        }

        internal static void ResetAll()
        {
            ClosePrompt();
            EndTurnGate.Reset();
            _lastSyncedBoardId = -1;
            _hasHostConfig = false;
            _hostLandlordEnabled = false;
            _hostRoamingShopEnabled = false;

            ClearLandlordVisuals();
            Tiles.Clear();

            ClearShopVisual();
            _shopNodeId = -1;
            _shopSpawnedTurn = -1;
            ShopStocks.Clear();
        }

        internal static void ClosePrompt()
        {
            _promptMode = PromptMode.None;
            _promptPlayer = null;
            _promptNode = null;
            _promptExpiresAt = 0f;
            _clientActionSent = false;
            _promptRentPaid = 0;
        }

        private static void ClearLandlordVisuals()
        {
            foreach (var kv in TileVisuals)
            {
                if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
            }
            TileVisuals.Clear();
        }

        private static void ClearShopVisual()
        {
            if (_shopVisual != null) UnityEngine.Object.Destroy(_shopVisual);
            _shopVisual = null;
            _shopCrystal = null;
        }

        private static BoardNode FindNodeById(GameBoardController board, int nodeId)
        {
            if (board == null || board.BoardNodes == null || nodeId < 0) return null;
            for (int i = 0; i < board.BoardNodes.Length; i++)
            {
                var n = board.BoardNodes[i];
                if (n != null && n.NodeID == nodeId) return n;
            }
            return null;
        }

        private static bool IsNodeWeaponGoal(GameBoardController board, BoardNode node)
        {
            if (board == null || node == null) return false;
            try
            {
                if (board.GoalNode != null)
                {
                    for (int i = 0; i < board.GoalNode.Length; i++)
                        if (board.GoalNode[i] == node) return true;
                }
                // P2-1: 同时检查原版武器库节点数组 weaponNodes，防止黑市/买地与武器库箱重叠
                var weaponNodes = F_BoardWeaponNodes != null ? F_BoardWeaponNodes.GetValue(board) as BoardNode[] : null;
                if (weaponNodes != null)
                {
                    for (int i = 0; i < weaponNodes.Length; i++)
                        if (weaponNodes[i] == node) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsSafeNormalNode(GameBoardController board, BoardNode node)
        {
            if (board == null || node == null || !node.EnabledState) return false;
            if (node.CurrentNodeType == BoardNodeType.Pathing ||
                node.CurrentNodeType == BoardNodeType.Graveyard ||
                node.CurrentNodeType == BoardNodeType.Start ||
                node.CurrentNodeType == BoardNodeType.Trophy)
                return false;
            if (node.CurHasInteraction || node.CurInteractionScript != null) return false;
            if (node.nodeEventType == BoardNodeEventType.Custom) return false;
            if (node.modBoardSpace != null && node.modBoardSpace.HasBoardSpaceEvent()) return false;
            if (IsNodeWeaponGoal(board, node)) return false;
            return true;
        }

        private static bool IsEligibleLandlordNode(GameBoardController board, BoardNode node)
        {
            if (!IsSafeNormalNode(board, node)) return false;
            if (RoamingShopActive && _shopNodeId >= 0 && node.NodeID == _shopNodeId) return false;
            return true;
        }

        private static bool IsSameOwnerOrTeam(BoardPlayer visitor, short ownerGid)
        {
            if (visitor == null) return false;
            if (TurnStatusManager.KeyOf(visitor) == ownerGid) return true;
            if (!GameManager.PlayingTeamMode) return false;
            var owner = TurnStatusManager.FindByGlobalId(ownerGid);
            if (owner == null || owner.GamePlayer == null || visitor.GamePlayer == null) return false;
            return owner.GamePlayer.GameTeam != null && owner.GamePlayer.GameTeam == visitor.GamePlayer.GameTeam;
        }

        private static Color GetPlayerThemeColor(BoardPlayer p, short fallbackGid)
        {
            if (p != null && p.GamePlayer != null)
            {
                try
                {
                    Color mc = p.GamePlayer.MOD_Color;
                    if (mc.r + mc.g + mc.b > 0.15f) return mc;
                }
                catch { }
                try
                {
                    Color pc = p.GamePlayer.Color.skinColor1;
                    if (pc.r + pc.g + pc.b > 0.15f) return pc;
                }
                catch { }
            }
            Color[] palette = new Color[]
            {
                new Color(0.95f, 0.25f, 0.22f),
                new Color(0.18f, 0.62f, 1.0f),
                new Color(0.16f, 0.85f, 0.45f),
                new Color(0.98f, 0.72f, 0.12f),
                new Color(0.75f, 0.35f, 0.98f),
                new Color(0.12f, 0.88f, 0.88f),
                new Color(1.0f, 0.42f, 0.72f),
                new Color(0.96f, 0.52f, 0.14f)
            };
            int idx = Math.Abs((int)fallbackGid) % palette.Length;
            return palette[idx];
        }

        // ============================ 3D 棋盘可视化 ============================
        private static void RebuildTileVisual(GameBoardController board, LandlordTileRecord rec)
        {
            if (board == null || rec == null) return;
            GameObject old;
            if (TileVisuals.TryGetValue(rec.nodeId, out old))
            {
                if (old != null) UnityEngine.Object.Destroy(old);
                TileVisuals.Remove(rec.nodeId);
            }
            var node = FindNodeById(board, rec.nodeId);
            if (node == null) return;

            var owner = TurnStatusManager.FindByGlobalId(rec.ownerGlobalId);
            Color col = GetPlayerThemeColor(owner, rec.ownerGlobalId);
            Material ringMat = ForgeMaterialPool.GetOrCreate(col, true);
            Material poleMat = ForgeMaterialPool.GetOrCreate(new Color(0.92f, 0.88f, 0.76f), false);
            Material goldMat = ForgeMaterialPool.GetOrCreate(new Color(1f, 0.82f, 0.16f), true);

            var root = new GameObject("ForgeLandlord_" + rec.nodeId);
            root.transform.position = node.transform.position + Vector3.up * 0.06f;
            ChaosVisuals.AttachToBoardWorld(root);

            // 1. 领地光环边框（8 段贴地亮条）
            int segs = 8;
            float radius = 1.08f;
            for (int i = 0; i < segs; i++)
            {
                float a = (i / (float)segs) * Mathf.PI * 2f;
                var bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var c = bar.GetComponent<Collider>();
                if (c != null) UnityEngine.Object.Destroy(c);
                bar.transform.SetParent(root.transform, false);
                bar.transform.localPosition = new Vector3(Mathf.Cos(a) * radius, 0.04f, Mathf.Sin(a) * radius);
                bar.transform.localRotation = Quaternion.Euler(0f, -a * Mathf.Rad2Deg, 0f);
                bar.transform.localScale = new Vector3(0.11f, 0.08f, 0.76f);
                var r = bar.GetComponent<Renderer>();
                if (r != null) r.sharedMaterial = ringMat;
            }

            // 2. 等级旗帜/地标柱（Lv1=1面旗，Lv2=2面旗，Lv3=3面旗+金皇冠球）
            int lvl = Mathf.Clamp(rec.level, 1, 3);
            for (int i = 0; i < lvl; i++)
            {
                float angle = (0.35f + i * 2.1f);
                float dist = 1.16f;
                float poleH = 0.95f + lvl * 0.25f;
                var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                var c = pole.GetComponent<Collider>();
                if (c != null) UnityEngine.Object.Destroy(c);
                pole.transform.SetParent(root.transform, false);
                pole.transform.localPosition = new Vector3(Mathf.Cos(angle) * dist, poleH * 0.5f, Mathf.Sin(angle) * dist);
                pole.transform.localScale = new Vector3(0.08f, poleH * 0.5f, 0.08f);
                var pr = pole.GetComponent<Renderer>();
                if (pr != null) pr.sharedMaterial = poleMat;

                var flag = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var fc = flag.GetComponent<Collider>();
                if (fc != null) UnityEngine.Object.Destroy(fc);
                flag.transform.SetParent(root.transform, false);
                flag.transform.localPosition = new Vector3(Mathf.Cos(angle) * dist + 0.18f, poleH - 0.14f, Mathf.Sin(angle) * dist);
                flag.transform.localScale = new Vector3(0.38f, 0.24f, 0.06f);
                var fr = flag.GetComponent<Renderer>();
                if (fr != null) fr.sharedMaterial = ringMat;

                if (lvl >= 3)
                {
                    var gem = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    var gc = gem.GetComponent<Collider>();
                    if (gc != null) UnityEngine.Object.Destroy(gc);
                    gem.transform.SetParent(root.transform, false);
                    gem.transform.localPosition = new Vector3(Mathf.Cos(angle) * dist, poleH + 0.12f, Mathf.Sin(angle) * dist);
                    gem.transform.localScale = Vector3.one * 0.2f;
                    var gr = gem.GetComponent<Renderer>();
                    if (gr != null) gr.sharedMaterial = goldMat;
                }
            }

            TileVisuals[rec.nodeId] = root;
        }

        private static void RebuildShopVisual(GameBoardController board)
        {
            ClearShopVisual();
            if (!RoamingShopActive || board == null || _shopNodeId < 0) return;
            var node = FindNodeById(board, _shopNodeId);
            if (node == null) return;

            Material purpleMat = ForgeMaterialPool.GetOrCreate(new Color(0.55f, 0.18f, 0.96f), true);
            Material goldMat = ForgeMaterialPool.GetOrCreate(new Color(1f, 0.80f, 0.12f), true);
            Material darkMat = ForgeMaterialPool.GetOrCreate(new Color(0.18f, 0.14f, 0.24f), false);

            var root = new GameObject("ForgeRoamingShop_" + _shopNodeId);
            root.transform.position = node.transform.position + Vector3.up * 0.06f;
            ChaosVisuals.AttachToBoardWorld(root);

            // 紫金底座光环
            for (int i = 0; i < 8; i++)
            {
                float a = (i / 8f) * Mathf.PI * 2f;
                var seg = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var c = seg.GetComponent<Collider>();
                if (c != null) UnityEngine.Object.Destroy(c);
                seg.transform.SetParent(root.transform, false);
                seg.transform.localPosition = new Vector3(Mathf.Cos(a) * 1.18f, 0.05f, Mathf.Sin(a) * 1.18f);
                seg.transform.localRotation = Quaternion.Euler(0f, -a * Mathf.Rad2Deg, 0f);
                seg.transform.localScale = new Vector3(0.14f, 0.1f, 0.82f);
                var r = seg.GetComponent<Renderer>();
                if (r != null) r.sharedMaterial = (i % 2 == 0) ? purpleMat : goldMat;
            }

            // 摊位双侧灯柱与高空紫金遮棚（高悬 2.6m 绝不遮挡角色站立）
            for (int side = -1; side <= 1; side += 2)
            {
                var pillar = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                var pc = pillar.GetComponent<Collider>();
                if (pc != null) UnityEngine.Object.Destroy(pc);
                pillar.transform.SetParent(root.transform, false);
                pillar.transform.localPosition = new Vector3(side * 1.15f, 1.35f, -0.75f);
                pillar.transform.localScale = new Vector3(0.11f, 1.35f, 0.11f);
                var pr = pillar.GetComponent<Renderer>();
                if (pr != null) pr.sharedMaterial = darkMat;
            }

            var canopy = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var cc = canopy.GetComponent<Collider>();
            if (cc != null) UnityEngine.Object.Destroy(cc);
            canopy.transform.SetParent(root.transform, false);
            canopy.transform.localPosition = new Vector3(0f, 2.72f, -0.75f);
            canopy.transform.localScale = new Vector3(2.55f, 0.16f, 0.72f);
            var cr = canopy.GetComponent<Renderer>();
            if (cr != null) cr.sharedMaterial = purpleMat;

            var crystal = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var xcol = crystal.GetComponent<Collider>();
            if (xcol != null) UnityEngine.Object.Destroy(xcol);
            crystal.transform.SetParent(root.transform, false);
            crystal.transform.localPosition = new Vector3(0f, 3.25f, -0.75f);
            crystal.transform.localRotation = Quaternion.Euler(45f, 0f, 45f);
            crystal.transform.localScale = Vector3.one * 0.45f;
            var xr = crystal.GetComponent<Renderer>();
            if (xr != null) xr.sharedMaterial = goldMat;

            _shopVisual = root;
            _shopCrystal = crystal.transform;
        }

        // ============================ 回合生命周期 ============================
        internal static void OnPlayerStartTurn(GameBoardController board)
        {
            if (board == null || GameManager.partyGameMode != PartyGameMode.BoardGame) return;

            if (ZP.Net.NetSystem.IsServer)
            {
                bool needSync = false;
                int bid = board.GetInstanceID();
                if (_lastSyncedBoardId != bid || board.CurTurnNum <= 1)
                {
                    _lastSyncedBoardId = bid;
                    needSync = true;
                }

                if (RoamingShopActive && board.CurTurnNum >= 1)
                {
                    bool expired = _shopNodeId < 0 ||
                                   FindNodeById(board, _shopNodeId) == null ||
                                   (board.CurTurnNum - _shopSpawnedTurn >= SHOP_RELOCATE_TURNS) ||
                                   !HasUnsoldStock();
                    if (expired)
                    {
                        RespawnRoamingShop(board);
                        needSync = true;
                    }
                }
                else if (!RoamingShopActive && _shopVisual != null)
                {
                    ClearShopVisual();
                    _shopNodeId = -1;
                    ShopStocks.Clear();
                }

                if (needSync)
                    BroadcastSync(board, -1);
            }
        }

        private static bool HasUnsoldStock()
        {
            for (int i = 0; i < ShopStocks.Count; i++)
                if (ShopStocks[i] != null && !ShopStocks[i].sold) return true;
            return false;
        }

        private static void RespawnRoamingShop(GameBoardController board)
        {
            if (board == null || board.BoardNodes == null) return;
            var candidates = new List<BoardNode>();
            for (int i = 0; i < board.BoardNodes.Length; i++)
            {
                var n = board.BoardNodes[i];
                if (!IsSafeNormalNode(board, n)) continue;
                if (Tiles.ContainsKey(n.NodeID)) continue;
                if (n.NodeID == _shopNodeId) continue;
                candidates.Add(n);
            }
            if (candidates.Count == 0)
            {
                for (int i = 0; i < board.BoardNodes.Length; i++)
                {
                    var n = board.BoardNodes[i];
                    if (IsSafeNormalNode(board, n) && !Tiles.ContainsKey(n.NodeID))
                        candidates.Add(n);
                }
            }
            if (candidates.Count == 0) return;

            var chosen = candidates[ForgeRand.Range(0, candidates.Count)];
            _shopNodeId = chosen.NodeID;
            _shopSpawnedTurn = board.CurTurnNum;
            ShopStocks.Clear();

            var il = GameManager.ItemList;
            if (il != null && il.enabledItems != null && il.enabledItems.Length > 0)
            {
                var pool = new List<ItemDetails>();
                for (int i = 0; i < il.enabledItems.Length; i++)
                {
                    var d = il.enabledItems[i];
                    if (d != null && d.itemIndex >= 0 && d.itemIndex < 64) pool.Add(d);
                }
                int want = Math.Min(3, pool.Count);
                for (int s = 0; s < want && pool.Count > 0; s++)
                {
                    int pick = ForgeRand.Range(0, pool.Count);
                    var det = pool[pick];
                    pool.RemoveAt(pick);

                    float dw = 1f;
                    Forge.DropWeights.TryGetValue(det.itemID, out dw);
                    int price = det.weaponSpaceItem ? 18 : (dw < 0.8f ? 12 : 8);
                    string itemName = !string.IsNullOrEmpty(det.TranslatedName) ? det.TranslatedName : (det.itemNameToken ?? ("道具#" + det.itemID));
                    string itemDesc = det.descriptionToken ?? "";
                    if (itemDesc.Length > 36) itemDesc = itemDesc.Substring(0, 36) + "…";

                    ShopStocks.Add(new RoamingShopStockRecord
                    {
                        itemIndex = det.itemIndex,
                        itemId = det.itemID,
                        name = itemName,
                        desc = itemDesc,
                        price = price,
                        sold = false
                    });
                }
            }

            RebuildShopVisual(board);
            NativeAssetVault.EnsureHarvested();
            NativeAssetVault.ShowBanner("流动黑市开张! 棋盘已刷新神秘摊位（上架 " + ShopStocks.Count + " 件道具）", LargeTextType.Neutral, 2.5f);
        }

        // ============================ EndTurn 门控核心（P0-2: 房主独占决策，客机零 Gold 分叉） ============================
        private static void PlayRentFeedback(BoardPlayer payer, short ownerGid, string ownerName, int tileLevel, int paid)
        {
            if (payer == null) return;
            if (paid > 0)
            {
                var owner = TurnStatusManager.FindByGlobalId(ownerGid);
                if (owner != null)
                    NativeAssetVault.SpawnFlyingKeys(payer.MidPoint, owner.MidPoint, Mathf.Min(8, paid));
                ChaosVisuals.PlayPitchedClip(payer.turnFailedClip, payer.MidPoint, 1.15f, 0.85f);
                string ownerLabel = !string.IsNullOrEmpty(ownerName) ? ownerName : "地主";
                string vName = payer.GamePlayer != null ? payer.GamePlayer.Name : "玩家";
                NativeAssetVault.PopWorldText(payer, "交过路费 -" + paid + " 钥匙!", WorldTextType.Damage, 2.1f);
                if (owner != null)
                    NativeAssetVault.PopWorldText(owner, "收租 +" + paid + " 钥匙!", WorldTextType.GiveGold, 2.0f);
                NativeAssetVault.ShowBanner("大富翁收租! " + vName + " 踩中 " + ownerLabel + " 的 Lv" + tileLevel + " 领地，缴纳 " + paid + " 钥匙!", LargeTextType.Neutral, 2.2f);
            }
            else
            {
                NativeAssetVault.PopWorldText(payer, "身无分文免交过路费!", WorldTextType.Static, 1.8f);
            }
        }

        private static bool FinishHostNoPrompt(
            GameBoardController board,
            int epoch,
            short rentPayerGid = -1,
            short rentOwnerGid = -1,
            string rentOwnerName = "",
            int rentTileLevel = 0,
            int rentPaid = 0)
        {
            EndTurnGate.MarkHostCompleted(epoch);
            if (ZP.Net.NetSystem.IsConnected)
            {
                // 联机下客机在结构 Eligible 节点统一消费原生第 1 次 EndTurn 等候房主裁决；房主广播 turnCompleted=true 并下发第 2 次权威 ActionSimple(EndTurn) 锁步结束回合
                short actorGid = board != null && board.CurPlayer != null ? TurnStatusManager.KeyOf(board.CurPlayer) : (short)-1;
                BroadcastSync(board, epoch, rentPayerGid, rentOwnerGid, rentOwnerName, rentTileLevel, rentPaid, true, actorGid);
                if (board != null && board.CurPlayer != null)
                    board.QueueAction(new ActionSimple(SimpleBoardAction.EndTurn));
                return false;
            }
            return true;
        }

        private static void OpenPromptAndBroadcast(
            GameBoardController board,
            PromptMode mode,
            BoardPlayer player,
            BoardNode node,
            float timeoutSec,
            int rentPaid,
            short rentOwnerGid = -1,
            string rentOwnerName = "",
            int rentTileLevel = 0)
        {
            OpenPrompt(mode, player, node, timeoutSec, rentPaid);
            if (ZP.Net.NetSystem.IsServer && ZP.Net.NetSystem.IsConnected && board != null && player != null && node != null)
            {
                ForgeNetSync.BroadcastBoardModesPromptOpen(board, new BoardModesPromptOpenPacket
                {
                    epoch = BoardNavigationHelper.TurnActionEpoch,
                    playerGid = TurnStatusManager.KeyOf(player),
                    nodeId = node.NodeID,
                    mode = (int)mode,
                    rentPaid = rentPaid,
                    rentOwnerGid = rentOwnerGid,
                    rentOwnerName = rentOwnerName ?? "",
                    rentTileLevel = rentTileLevel,
                    timeoutSec = timeoutSec
                });
            }
        }

        /// <summary>
        /// 在 GameBoardController.EndTurn() 前介入：
        /// - 返回 true：允许原生 EndTurn 立即执行；
        /// - 返回 false：暂停 EndTurn 等待房主裁决或本地人类玩家做出选择（或超时自动继续）。
        /// </summary>
        internal static bool TryHandleBeforeEndTurn(GameBoardController board)
        {
            if (!LandlordActive && !RoamingShopActive) return true;
            if (board == null || GameManager.partyGameMode != PartyGameMode.BoardGame) return true;
            if (board.BoardState != GameBoardState.PlayTurns) return true;

            var cur = board.CurPlayer;
            if (cur == null || cur.CurrentNode == null) return true;
            if (cur.LocalHealth <= 0 || cur.PlayerState == BoardPlayerState.Dead || cur.PlayerState == BoardPlayerState.Dying)
                return true;

            int epoch = BoardNavigationHelper.TurnActionEpoch;
            bool isTurnSkipped = TurnStatusManager.IsCurrentTurnSkipped(epoch);
            var node = cur.CurrentNode;
            bool isAi = cur.GamePlayer != null && cur.GamePlayer.IsAI;
            short curGid = TurnStatusManager.KeyOf(cur);

            bool onShopNode = RoamingShopActive && _shopNodeId >= 0 && node.NodeID == _shopNodeId && HasUnsoldStock();
            bool onLandlordNode = !onShopNode && LandlordActive && IsEligibleLandlordNode(board, node);
            bool isEligibleNode = onShopNode || onLandlordNode;

            bool isSimpleEndTurnAction = false;
            try
            {
                var curAct = F_BoardCurrentAction != null ? F_BoardCurrentAction.GetValue(board) as ActionSimple : null;
                isSimpleEndTurnAction = curAct != null && curAct.SimpleAction == SimpleBoardAction.EndTurn;
            }
            catch { }

            BoardModesEndTurnDecision decision = EndTurnGate.EvaluateEndTurn(
                ZP.Net.NetSystem.IsServer,
                epoch,
                isTurnSkipped,
                _promptMode != PromptMode.None,
                _promptMode == PromptMode.WaitingHost,
                isSimpleEndTurnAction,
                isEligibleNode,
                isAi
            );

            if (decision == BoardModesEndTurnDecision.AllowVanillaEndTurn)
                return true;

            if (decision == BoardModesEndTurnDecision.ClosePromptAndAllowEndTurn)
            {
                ForgeDiagnostics.Record("BoardModes", "Pass through host-authorized EndTurn prompt=" + _promptMode + " epoch=" + epoch);
                ClosePrompt();
                return true;
            }

            if (decision == BoardModesEndTurnDecision.BlockAndKeepPrompt)
            {
                ForgeDiagnostics.Record("BoardModes", "Blocked duplicate/vanilla EndTurn while prompt=" + _promptMode + " simpleEnd=" + isSimpleEndTurnAction + " epoch=" + epoch);
                return false;
            }

            if (decision == BoardModesEndTurnDecision.BlockAndEnterWaitingHost)
            {
                OpenPrompt(PromptMode.WaitingHost, cur, node, 16f, 0);
                return false;
            }

            // ================= 以下仅在房主/单机执行权威判定 =================

            // 1. 优先判定流动黑市
            if (onShopNode)
            {
                if (isAi)
                {
                    ExecuteAiShopPurchase(board, cur);
                    EndTurnGate.MarkHostCompleted(epoch);
                    return true;
                }
                if (cur.ForceTurnEnd)
                    return FinishHostNoPrompt(board, epoch);
                OpenPromptAndBroadcast(board, PromptMode.RoamingShop, cur, node, 12f, 0);
                return false;
            }

            // 2. 判定大富翁买地收租
            if (onLandlordNode)
            {
                LandlordTileRecord tile;
                Tiles.TryGetValue(node.NodeID, out tile);

                if (tile != null)
                {
                    // 自己的领地 或 2v2 队友领地（P1-5: 队友同样免租且可帮团队升级）
                    if (IsSameOwnerOrTeam(cur, tile.ownerGlobalId))
                    {
                        bool isTeammate = tile.ownerGlobalId != curGid;
                        if (isTeammate)
                            NativeAssetVault.PopWorldText(cur, "队友领地 · 免过路费!", WorldTextType.Heal, 1.8f);
                        if (isAi)
                        {
                            int aiUpCost = UpgradeCostForLevel(tile.level);
                            if (tile.level < 3 && !cur.ForceTurnEnd && cur.Gold - aiUpCost >= 10)
                            {
                                ServerApplyLandlordUpgrade(board, cur, tile);
                                BroadcastSync(board, -1);
                            }
                            EndTurnGate.MarkHostCompleted(epoch);
                            return true;
                        }
                        if (tile.level >= 3 || cur.ForceTurnEnd)
                            return FinishHostNoPrompt(board, epoch);
                        int upCost = UpgradeCostForLevel(tile.level);
                        if (cur.Gold < upCost)
                            return FinishHostNoPrompt(board, epoch);
                        OpenPromptAndBroadcast(board, PromptMode.LandlordUpgrade, cur, node, 10f, 0);
                        return false;
                    }

                    // 对手领地 → 立刻扣过路费 + 可选强行收购（快照扣租前钥匙数 goldBeforeRent 保证房主判定精确）
                    int goldBeforeRent = cur.Gold;
                    int rent = RentForLevel(tile.level);
                    int paid = Mathf.Min(rent, Mathf.Max(0, goldBeforeRent));
                    if (paid > 0)
                    {
                        var owner = TurnStatusManager.FindByGlobalId(tile.ownerGlobalId);
                        cur.RemoveGold(paid, true, false);
                        if (owner != null) owner.GiveGold(paid, true);
                    }
                    PlayRentFeedback(cur, tile.ownerGlobalId, tile.ownerName, tile.level, paid);

                    int remGold = Mathf.Max(0, goldBeforeRent - paid);
                    bool canBuyout = tile.level < 3 && remGold >= BuyoutCostForLevel(tile.level);
                    if (isAi)
                    {
                        if (canBuyout && !cur.ForceTurnEnd)
                        {
                            int boCost = BuyoutCostForLevel(tile.level);
                            if (remGold - boCost >= 12)
                                ServerApplyLandlordBuyout(board, cur, tile);
                        }
                        BroadcastSync(board, -1, curGid, tile.ownerGlobalId, tile.ownerName, tile.level, paid);
                        EndTurnGate.MarkHostCompleted(epoch);
                        return true;
                    }
                    if (canBuyout && !cur.ForceTurnEnd)
                    {
                        OpenPromptAndBroadcast(board, PromptMode.LandlordBuyout, cur, node, 10f, paid, tile.ownerGlobalId, tile.ownerName, tile.level);
                        return false;
                    }
                    return FinishHostNoPrompt(board, epoch, curGid, tile.ownerGlobalId, tile.ownerName, tile.level, paid);
                }
                else
                {
                    // 无主普通格 → 买地
                    if (isAi)
                    {
                        if (!cur.ForceTurnEnd && cur.Gold >= BUY_COST + 8)
                        {
                            ServerApplyLandlordBuy(board, cur, node);
                            BroadcastSync(board, -1);
                        }
                        EndTurnGate.MarkHostCompleted(epoch);
                        return true;
                    }
                    if (cur.ForceTurnEnd || cur.Gold < BUY_COST)
                        return FinishHostNoPrompt(board, epoch);
                    OpenPromptAndBroadcast(board, PromptMode.LandlordBuy, cur, node, 10f, 0);
                    return false;
                }
            }

            EndTurnGate.MarkHostCompleted(epoch);
            return true;
        }

        private static void OpenPrompt(PromptMode mode, BoardPlayer player, BoardNode node, float timeoutSec, int rentPaid)
        {
            _promptMode = mode;
            _promptPlayer = player;
            _promptNode = node;
            _promptRentPaid = rentPaid;
            _promptTurnEpoch = BoardNavigationHelper.TurnActionEpoch;
            _clientActionSent = false;
            bool isLocalOwner = player != null && player.GamePlayer != null && player.GamePlayer.IsLocalPlayer && !player.GamePlayer.IsAI;
            // 远端客机超时比本地宽裕 4 秒，防网络抖动提前跳过；若客机掉线房主 15s 兜底继续
            _promptExpiresAt = Time.unscaledTime + (isLocalOwner ? timeoutSec : (timeoutSec + 4f));
            ForgeDiagnostics.Record("BoardModes", "OpenPrompt mode=" + mode + " player=" + (player != null && player.GamePlayer != null ? player.GamePlayer.Name : "null") + " node=" + (node != null ? node.NodeID : -1) + " epoch=" + _promptTurnEpoch);
            if (isLocalOwner)
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
        }

        // ============================ AI 自动决策 ============================
        private static void ExecuteAiShopPurchase(GameBoardController board, BoardPlayer ai)
        {
            if (board == null || ai == null) return;
            int bestSlot = -1;
            int bestPrice = -1;
            for (int i = 0; i < ShopStocks.Count; i++)
            {
                var s = ShopStocks[i];
                if (s == null || s.sold) continue;
                if (ai.Gold >= s.price + 8 && s.price > bestPrice)
                {
                    bestSlot = i;
                    bestPrice = s.price;
                }
            }
            if (bestSlot >= 0)
                ServerApplyShopBuy(board, ai, bestSlot);
        }

        // ============================ 房主权威执行 ============================
        private static void ServerApplyLandlordBuy(GameBoardController board, BoardPlayer player, BoardNode node)
        {
            if (!ZP.Net.NetSystem.IsServer || board == null || player == null || node == null) return;
            if (Tiles.ContainsKey(node.NodeID) || player.Gold < BUY_COST) return;

            player.RemoveGold(BUY_COST, true, false);
            string pName = player.GamePlayer != null ? player.GamePlayer.Name : ("P" + player.ActorID);
            var rec = new LandlordTileRecord
            {
                nodeId = node.NodeID,
                ownerGlobalId = TurnStatusManager.KeyOf(player),
                ownerName = pName,
                level = 1
            };
            Tiles[node.NodeID] = rec;
            RebuildTileVisual(board, rec);
            ChaosVisuals.PlayPitchedClip(player.sfxCurrencyGain, player.MidPoint, 1.2f, 0.9f);
            NativeAssetVault.PopWorldText(player, "买地成功 Lv1! -" + BUY_COST + "钥匙", WorldTextType.GiveGold, 2.0f);
            NativeAssetVault.ShowBanner(pName + " 买下领地 (Lv1 · 过路费 " + RentForLevel(1) + " 钥匙)!", LargeTextType.Neutral, 2.0f);
        }

        private static void ServerApplyLandlordUpgrade(GameBoardController board, BoardPlayer player, LandlordTileRecord tile)
        {
            if (!ZP.Net.NetSystem.IsServer || board == null || player == null || tile == null) return;
            // P1-5: 2v2 队友也可升级团队领地
            if (tile.level >= 3 || !IsSameOwnerOrTeam(player, tile.ownerGlobalId)) return;
            int cost = UpgradeCostForLevel(tile.level);
            if (player.Gold < cost) return;

            player.RemoveGold(cost, true, false);
            tile.level++;
            RebuildTileVisual(board, tile);
            string pName = player.GamePlayer != null ? player.GamePlayer.Name : "地主";
            ChaosVisuals.PlayPitchedClip(player.sfxCurrencyGain, player.MidPoint, 1.35f, 0.95f);
            NativeAssetVault.PopWorldText(player, "领地升至 Lv" + tile.level + "! -" + cost + "钥匙", WorldTextType.GiveGold, 2.1f);
            NativeAssetVault.ShowBanner(pName + " 升级领地至 Lv" + tile.level + " (过路费涨至 " + RentForLevel(tile.level) + " 钥匙)!", LargeTextType.Neutral, 2.2f);
        }

        private static void ServerApplyLandlordBuyout(GameBoardController board, BoardPlayer buyer, LandlordTileRecord tile)
        {
            if (!ZP.Net.NetSystem.IsServer || board == null || buyer == null || tile == null) return;
            if (tile.level >= 3 || IsSameOwnerOrTeam(buyer, tile.ownerGlobalId)) return;
            int cost = BuyoutCostForLevel(tile.level);
            if (buyer.Gold < cost) return;

            var oldOwner = TurnStatusManager.FindByGlobalId(tile.ownerGlobalId);
            buyer.RemoveGold(cost, true, false);
            int compensate = cost / 2;
            if (oldOwner != null && compensate > 0)
            {
                oldOwner.GiveGold(compensate, true);
                NativeAssetVault.SpawnFlyingKeys(buyer.MidPoint, oldOwner.MidPoint, Mathf.Min(8, compensate));
            }

            string bName = buyer.GamePlayer != null ? buyer.GamePlayer.Name : "玩家";
            tile.ownerGlobalId = TurnStatusManager.KeyOf(buyer);
            tile.ownerName = bName;
            RebuildTileVisual(board, tile);
            ChaosVisuals.PlayPitchedClip(buyer.sfxCurrencyGain, buyer.MidPoint, 1.3f, 0.95f);
            NativeAssetVault.PopWorldText(buyer, "强行收购成功! -" + cost + "钥匙", WorldTextType.GiveGold, 2.1f);
            NativeAssetVault.ShowBanner("资本收购! " + bName + " 花费 " + cost + " 钥匙买下对手领地!", LargeTextType.Neutral, 2.3f);
        }

        private static void ServerApplyShopBuy(GameBoardController board, BoardPlayer buyer, int slotIdx)
        {
            if (!ZP.Net.NetSystem.IsServer || board == null || buyer == null) return;
            if (slotIdx < 0 || slotIdx >= ShopStocks.Count) return;
            var stock = ShopStocks[slotIdx];
            if (stock == null || stock.sold || stock.itemIndex < 0 || stock.itemIndex >= 64) return;
            if (buyer.Gold < stock.price) return;

            buyer.RemoveGold(stock.price, true, false);
            buyer.GiveItem((byte)stock.itemIndex, true, Vector3.zero);
            stock.sold = true;

            // P0-4: 广播给客机补跑 GiveItem 以同步 ObtainedInventory 与 3D 接收特效/横幅
            if (ZP.Net.NetSystem.IsConnected)
            {
                ForgeNetSync.BroadcastShopBuyVisual(board, new ShopBuyVisualPacket
                {
                    buyerGid = TurnStatusManager.KeyOf(buyer),
                    itemIndex = stock.itemIndex,
                    price = stock.price,
                    itemName = stock.name ?? ""
                });
            }

            string bName = buyer.GamePlayer != null ? buyer.GamePlayer.Name : "玩家";
            ChaosVisuals.PlayPitchedClip(buyer.sfxCurrencyGain, buyer.MidPoint, 1.25f, 0.95f);
            NativeAssetVault.PopWorldText(buyer, "黑市购入【" + stock.name + "】!", WorldTextType.GiveGold, 2.2f);
            NativeAssetVault.ShowBanner(bName + " 在流动黑市花费 " + stock.price + " 钥匙买走了【" + stock.name + "】!", LargeTextType.Neutral, 2.2f);
        }

        internal static void HandleShopBuyVisualFromHost(ShopBuyVisualPacket pkt)
        {
            if (ZP.Net.NetSystem.IsServer || pkt == null) return;
            var buyer = TurnStatusManager.FindByGlobalId(pkt.buyerGid);
            if (buyer == null) return;
            if (pkt.itemIndex >= 0 && pkt.itemIndex < 64)
                buyer.GiveItem((byte)pkt.itemIndex, true, Vector3.zero);
            string bName = buyer.GamePlayer != null ? buyer.GamePlayer.Name : "玩家";
            string iName = !string.IsNullOrEmpty(pkt.itemName) ? pkt.itemName : "黑市道具";
            ChaosVisuals.PlayPitchedClip(buyer.sfxCurrencyGain, buyer.MidPoint, 1.25f, 0.95f);
            NativeAssetVault.PopWorldText(buyer, "黑市购入【" + iName + "】!", WorldTextType.GiveGold, 2.2f);
            NativeAssetVault.ShowBanner(bName + " 在流动黑市花费 " + pkt.price + " 钥匙买走了【" + iName + "】!", LargeTextType.Neutral, 2.2f);
        }

        internal static void HandlePromptOpenFromHost(GameBoardController board, BoardModesPromptOpenPacket pkt)
        {
            if (ZP.Net.NetSystem.IsServer || board == null || pkt == null) return;
            var actor = TurnStatusManager.FindByGlobalId(pkt.playerGid) ?? board.CurPlayer;
            var node = FindNodeById(board, pkt.nodeId) ?? (actor != null ? actor.CurrentNode : null);
            if (actor == null || node == null) return;
            if (pkt.rentPaid > 0 && pkt.rentOwnerGid >= 0)
                PlayRentFeedback(actor, pkt.rentOwnerGid, pkt.rentOwnerName, pkt.rentTileLevel, pkt.rentPaid);
            PromptMode mode = (PromptMode)pkt.mode;
            if (mode == PromptMode.None || mode == PromptMode.WaitingHost) return;
            // 若晚进图客机此前漏收首轮配置同步包，收到房主开窗包时立刻补齐本地模式开关，保证同回合原生 EndTurn 正确拦截
            _hasHostConfig = true;
            if (mode == PromptMode.RoamingShop) _hostRoamingShopEnabled = true;
            else _hostLandlordEnabled = true;
            OpenPrompt(mode, actor, node, pkt.timeoutSec > 1f ? pkt.timeoutSec : 10f, pkt.rentPaid);
        }

        private static void SubmitLocalChoice(byte actionType, int param)
        {
            var board = GameManager.Board;
            if (board == null)
            {
                ClosePrompt();
                return;
            }
            if (ZP.Net.NetSystem.IsServer)
            {
                ServerCompletePrompt(board, _promptPlayer, actionType, param);
            }
            else if (!_clientActionSent)
            {
                _clientActionSent = true;
                ForgeNetSync.SendBoardModesActionRequest(board, _promptPlayer, actionType, param);
            }
        }

        private static void ServerCompletePrompt(GameBoardController board, BoardPlayer actor, byte actionType, int param)
        {
            if (!ZP.Net.NetSystem.IsServer || board == null) return;
            var node = _promptNode != null ? _promptNode : (actor != null ? actor.CurrentNode : null);

            if (actor != null && node != null)
            {
                if (actionType == ACT_LANDLORD_BUY)
                {
                    ServerApplyLandlordBuy(board, actor, node);
                }
                else if (actionType == ACT_LANDLORD_UPGRADE)
                {
                    LandlordTileRecord tile;
                    if (Tiles.TryGetValue(node.NodeID, out tile))
                        ServerApplyLandlordUpgrade(board, actor, tile);
                }
                else if (actionType == ACT_LANDLORD_BUYOUT)
                {
                    LandlordTileRecord tile;
                    if (Tiles.TryGetValue(node.NodeID, out tile))
                        ServerApplyLandlordBuyout(board, actor, tile);
                }
                else if (actionType == ACT_SHOP_BUY_SLOT)
                {
                    ServerApplyShopBuy(board, actor, param);
                }
            }

            int epoch = BoardNavigationHelper.TurnActionEpoch;
            short actorGid = actor != null ? TurnStatusManager.KeyOf(actor) : (board.CurPlayer != null ? TurnStatusManager.KeyOf(board.CurPlayer) : (short)-1);
            EndTurnGate.MarkHostCompleted(epoch);
            ForgeDiagnostics.Record("BoardModes", "ServerCompletePrompt action=" + actionType + " param=" + param + " epoch=" + epoch);
            ClosePrompt();
            BroadcastSync(board, epoch, -1, -1, "", 0, 0, true, actorGid);

            if (board.CurPlayer != null)
                board.QueueAction(new ActionSimple(SimpleBoardAction.EndTurn));
        }

        // ============================ Tick / Unstuck / HUD ============================
        internal static void Tick(float dt)
        {
            if (_shopCrystal != null)
            {
                _shopCrystal.Rotate(Vector3.up, 90f * dt, Space.World);
                Vector3 lp = _shopCrystal.localPosition;
                lp.y = 3.25f + Mathf.Sin(Time.unscaledTime * 3.2f) * 0.16f;
                _shopCrystal.localPosition = lp;
            }

            if (_promptMode == PromptMode.None) return;

            var board = GameManager.Board;
            bool epochChanged = _promptTurnEpoch != BoardNavigationHelper.TurnActionEpoch;
            bool hostForceExpired = ZP.Net.NetSystem.IsServer && _promptPlayer != null && _promptPlayer.ForceTurnEnd;
            bool invalid = board == null || board.BoardState != GameBoardState.PlayTurns || _promptPlayer == null || board.CurPlayer != _promptPlayer ||
                           epochChanged ||
                           _promptPlayer.LocalHealth <= 0 || _promptPlayer.PlayerState == BoardPlayerState.Dead ||
                           _promptPlayer.PlayerState == BoardPlayerState.Dying || hostForceExpired;

            if (invalid || Time.unscaledTime >= _promptExpiresAt)
            {
                ForgeDiagnostics.Record("BoardModes", "PromptAutoClose invalid=" + invalid + " epochChanged=" + epochChanged + " expired=" + (Time.unscaledTime >= _promptExpiresAt));
                if (!epochChanged && ZP.Net.NetSystem.IsServer && board != null && board.BoardState == GameBoardState.PlayTurns)
                    ServerCompletePrompt(board, _promptPlayer, ACT_SKIP, 0);
                else
                    ClosePrompt();
                return;
            }

            // WaitingHost 态仅等待房主裁决包或 ActionSimple(EndTurn)，不响应本地按键
            if (_promptMode == PromptMode.WaitingHost) return;

            // 本地人类玩家快捷键支持（[1]/[2]/[3] 购买，[0]/[Esc]/[E] 跳过）
            bool isLocalOwner = _promptPlayer.GamePlayer != null && _promptPlayer.GamePlayer.IsLocalPlayer && !_promptPlayer.GamePlayer.IsAI;
            if (!isLocalOwner || _clientActionSent) return;

            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Alpha0) || Input.GetKeyDown(KeyCode.E))
            {
                SubmitLocalChoice(ACT_SKIP, 0);
                return;
            }
            if (_promptMode == PromptMode.LandlordBuy && (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Return)))
            {
                SubmitLocalChoice(ACT_LANDLORD_BUY, 0);
            }
            else if (_promptMode == PromptMode.LandlordUpgrade && (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Return)))
            {
                SubmitLocalChoice(ACT_LANDLORD_UPGRADE, 0);
            }
            else if (_promptMode == PromptMode.LandlordBuyout && (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Return)))
            {
                SubmitLocalChoice(ACT_LANDLORD_BUYOUT, 0);
            }
            else if (_promptMode == PromptMode.RoamingShop)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1) && ShopStocks.Count > 0 && !ShopStocks[0].sold && _promptPlayer.Gold >= ShopStocks[0].price)
                    SubmitLocalChoice(ACT_SHOP_BUY_SLOT, 0);
                else if (Input.GetKeyDown(KeyCode.Alpha2) && ShopStocks.Count > 1 && !ShopStocks[1].sold && _promptPlayer.Gold >= ShopStocks[1].price)
                    SubmitLocalChoice(ACT_SHOP_BUY_SLOT, 1);
                else if (Input.GetKeyDown(KeyCode.Alpha3) && ShopStocks.Count > 2 && !ShopStocks[2].sold && _promptPlayer.Gold >= ShopStocks[2].price)
                    SubmitLocalChoice(ACT_SHOP_BUY_SLOT, 2);
            }
        }

        internal static void ForceUnstuck(GameBoardController board)
        {
            bool wasOpen = _promptMode != PromptMode.None;
            ClosePrompt();
            int localEpoch = BoardNavigationHelper.TurnActionEpoch;
            EndTurnGate.MarkHostCompleted(localEpoch);
            if (wasOpen && ZP.Net.NetSystem.IsServer && board != null)
            {
                short actorGid = board.CurPlayer != null ? TurnStatusManager.KeyOf(board.CurPlayer) : (short)-1;
                BroadcastSync(board, localEpoch, -1, -1, "", 0, 0, true, actorGid);
                if (board.CurPlayer != null && board.CurPlayer.PlayerState == BoardPlayerState.Idle && board.QueuedActionsCount == 0)
                    board.QueueAction(new ActionSimple(SimpleBoardAction.EndTurn));
            }
        }

        internal static string GetStatusSummaryLine()
        {
            var parts = new List<string>();
            if (LandlordActive)
                parts.Add("大富翁领地: " + Tiles.Count + " 格");
            if (RoamingShopActive && _shopNodeId >= 0)
            {
                int left = 0;
                for (int i = 0; i < ShopStocks.Count; i++)
                    if (ShopStocks[i] != null && !ShopStocks[i].sold) left++;
                parts.Add("流动黑市: 余 " + left + " 件");
            }
            return parts.Count > 0 ? string.Join(" | ", parts.ToArray()) : "";
        }

        internal static void DrawHUD()
        {
            if (_promptMode == PromptMode.None || _promptMode == PromptMode.WaitingHost || _promptPlayer == null) return;
            var curBoard = GameManager.Board;
            if (curBoard == null || curBoard.BoardState != GameBoardState.PlayTurns || curBoard.CurPlayer != _promptPlayer || _promptTurnEpoch != BoardNavigationHelper.TurnActionEpoch)
            {
                ClosePrompt();
                return;
            }
            bool isLocalOwner = _promptPlayer.GamePlayer != null && _promptPlayer.GamePlayer.IsLocalPlayer && !_promptPlayer.GamePlayer.IsAI;
            int secLeft = Mathf.Max(0, Mathf.CeilToInt(_promptExpiresAt - Time.unscaledTime));

            if (!isLocalOwner)
            {
                string pName = _promptPlayer.GamePlayer != null ? _promptPlayer.GamePlayer.Name : "玩家";
                string modeTxt = _promptMode == PromptMode.RoamingShop ? "流动黑市商店" : "大富翁买地决策";
                float ww = 420f;
                GUI.Box(new Rect((Screen.width - ww) * 0.5f, Screen.height - 86f, ww, 42f),
                    "等待 " + pName + " 完成【" + modeTxt + "】… (" + secLeft + "s)");
                return;
            }

            if (_promptMode == PromptMode.RoamingShop)
            {
                float w = Mathf.Min(Screen.width - 40f, 680f);
                float h = 220f;
                Rect box = new Rect((Screen.width - w) * 0.5f, Screen.height - h - 34f, w, h);
                GUI.Box(box, "【流动黑市道具商店】 当前钥匙: " + _promptPlayer.Gold + "  |  剩余 " + secLeft + " 秒自动离开");

                float rowY = box.y + 34f;
                for (int i = 0; i < ShopStocks.Count; i++)
                {
                    var s = ShopStocks[i];
                    if (s == null) continue;
                    bool canBuy = !s.sold && _promptPlayer.Gold >= s.price && !_clientActionSent;
                    string label = "[" + (i + 1) + "] " + s.name + "  —  " + s.price + " 钥匙" + (s.sold ? "（已售罄）" : "");
                    GUI.Label(new Rect(box.x + 16f, rowY, box.width - 170f, 22f), label);
                    GUI.Label(new Rect(box.x + 28f, rowY + 18f, box.width - 182f, 20f), s.desc);

                    GUI.enabled = canBuy;
                    if (GUI.Button(new Rect(box.xMax - 140f, rowY + 4f, 124f, 32f), s.sold ? "已售罄" : ("购买 (-" + s.price + ")")))
                        SubmitLocalChoice(ACT_SHOP_BUY_SLOT, i);
                    GUI.enabled = true;
                    rowY += 46f;
                }

                GUI.enabled = !_clientActionSent;
                if (GUI.Button(new Rect(box.xMax - 160f, box.yMax - 38f, 144f, 28f), "[Esc/0] 暂不购买"))
                    SubmitLocalChoice(ACT_SKIP, 0);
                GUI.enabled = true;
                return;
            }

            // 大富翁买地 / 升级 / 强行收购卡片
            {
                float w = Mathf.Min(Screen.width - 40f, 560f);
                float h = 132f;
                Rect box = new Rect((Screen.width - w) * 0.5f, Screen.height - h - 34f, w, h);
                string title = "";
                string detail = "";
                string confirmText = "";
                byte act = ACT_SKIP;
                int cost = 0;

                LandlordTileRecord tile = null;
                if (_promptNode != null) Tiles.TryGetValue(_promptNode.NodeID, out tile);

                if (_promptMode == PromptMode.LandlordBuy)
                {
                    cost = BUY_COST;
                    act = ACT_LANDLORD_BUY;
                    title = "【大富翁 · 购买无主领地】  当前钥匙: " + _promptPlayer.Gold + "  (" + secLeft + "s)";
                    detail = "花费 " + cost + " 把钥匙买下此格（Lv1，对手踩中自动交 " + RentForLevel(1) + " 钥匙过路费，后续可升至 Lv3）";
                    confirmText = "[1] 买下领地 (-" + cost + " 钥匙)";
                }
                else if (_promptMode == PromptMode.LandlordUpgrade && tile != null)
                {
                    cost = UpgradeCostForLevel(tile.level);
                    act = ACT_LANDLORD_UPGRADE;
                    int nextLv = tile.level + 1;
                    title = "【大富翁 · 升级自有领地 Lv" + tile.level + " → Lv" + nextLv + "】  钥匙: " + _promptPlayer.Gold + "  (" + secLeft + "s)";
                    detail = "花费 " + cost + " 把钥匙升级，过路费将由 " + RentForLevel(tile.level) + " 钥匙提升至 " + RentForLevel(nextLv) + " 钥匙！";
                    confirmText = "[1] 立即升级 (-" + cost + " 钥匙)";
                }
                else if (_promptMode == PromptMode.LandlordBuyout && tile != null)
                {
                    cost = BuyoutCostForLevel(tile.level);
                    act = ACT_LANDLORD_BUYOUT;
                    title = "【大富翁 · 强行收购对手领地】  当前钥匙: " + _promptPlayer.Gold + "  (" + secLeft + "s)";
                    detail = "刚交过路费 " + _promptRentPaid + " 钥匙。可追加 " + cost + " 钥匙买断 " + tile.ownerName + " 的 Lv" + tile.level + " 领地！";
                    confirmText = "[1] 强行收购 (-" + cost + " 钥匙)";
                }

                GUI.Box(box, title);
                GUI.Label(new Rect(box.x + 16f, box.y + 34f, box.width - 32f, 42f), detail);

                GUI.enabled = !_clientActionSent && _promptPlayer.Gold >= cost;
                if (GUI.Button(new Rect(box.x + 16f, box.yMax - 44f, 250f, 32f), confirmText))
                    SubmitLocalChoice(act, 0);
                GUI.enabled = !_clientActionSent;
                if (GUI.Button(new Rect(box.xMax - 176f, box.yMax - 44f, 160f, 32f), "[Esc/0] 跳过结束回合"))
                    SubmitLocalChoice(ACT_SKIP, 0);
                GUI.enabled = true;
            }
        }

        // ============================ 联机同步与伴生存档 ============================
        internal static List<LandlordTileRecord> ExportLandlordTiles()
        {
            return Tiles.Values.Select(t => new LandlordTileRecord
            {
                nodeId = t.nodeId,
                ownerGlobalId = t.ownerGlobalId,
                ownerName = t.ownerName,
                level = t.level
            }).ToList();
        }

        internal static RoamingShopSaveRecord ExportRoamingShop()
        {
            if (_shopNodeId < 0) return null;
            return new RoamingShopSaveRecord
            {
                nodeId = _shopNodeId,
                spawnedTurn = _shopSpawnedTurn,
                stocks = ShopStocks.Select(s => new RoamingShopStockRecord
                {
                    itemIndex = s.itemIndex,
                    itemId = s.itemId,
                    name = s.name,
                    desc = s.desc,
                    price = s.price,
                    sold = s.sold
                }).ToList()
            };
        }

        internal static void RestoreFromSave(GameBoardController board, List<LandlordTileRecord> savedTiles, RoamingShopSaveRecord savedShop)
        {
            ClearLandlordVisuals();
            Tiles.Clear();
            if (savedTiles != null)
            {
                for (int i = 0; i < savedTiles.Count; i++)
                {
                    var r = savedTiles[i];
                    if (r == null || r.nodeId < 0) continue;
                    var copy = new LandlordTileRecord
                    {
                        nodeId = r.nodeId,
                        ownerGlobalId = r.ownerGlobalId,
                        ownerName = r.ownerName ?? "",
                        level = Mathf.Clamp(r.level, 1, 3)
                    };
                    Tiles[copy.nodeId] = copy;
                    if (board != null) RebuildTileVisual(board, copy);
                }
            }

            ClearShopVisual();
            ShopStocks.Clear();
            if (savedShop != null && savedShop.nodeId >= 0)
            {
                _shopNodeId = savedShop.nodeId;
                _shopSpawnedTurn = savedShop.spawnedTurn;
                if (savedShop.stocks != null)
                {
                    for (int i = 0; i < savedShop.stocks.Count; i++)
                    {
                        var s = savedShop.stocks[i];
                        if (s == null) continue;
                        ShopStocks.Add(new RoamingShopStockRecord
                        {
                            itemIndex = s.itemIndex,
                            itemId = s.itemId,
                            name = s.name ?? "",
                            desc = s.desc ?? "",
                            price = s.price > 0 ? s.price : 8,
                            sold = s.sold
                        });
                    }
                }
                if (board != null) RebuildShopVisual(board);
            }
            else
            {
                _shopNodeId = -1;
                _shopSpawnedTurn = -1;
            }
        }

        internal static void BroadcastSync(
            GameBoardController board,
            int completedEpoch,
            short rentPayerGid = -1,
            short rentOwnerGid = -1,
            string rentOwnerName = "",
            int rentTileLevel = 0,
            int rentPaid = 0,
            bool turnCompleted = false,
            short completedActorGid = -1)
        {
            if (board == null || !ZP.Net.NetSystem.IsServer) return;
            bool isTurnDone = turnCompleted || completedEpoch >= 0;
            var pkt = new BoardModesSyncPacket
            {
                landlordEnabled = LandlordActive,
                roamingShopEnabled = RoamingShopActive,
                completedTurnEpoch = isTurnDone ? completedEpoch : -1,
                turnCompleted = isTurnDone,
                completedActorGid = completedActorGid,
                tiles = ExportLandlordTiles(),
                shop = ExportRoamingShop(),
                rentPayerGid = rentPayerGid,
                rentOwnerGid = rentOwnerGid,
                rentOwnerName = rentOwnerName ?? "",
                rentTileLevel = rentTileLevel,
                rentPaid = rentPaid
            };
            string json = JsonConvert.SerializeObject(pkt, Formatting.None);
            ForgeNetSync.BroadcastBoardModesSync(board, json);
        }

        internal static void HandleSyncFromHost(GameBoardController board, string json)
        {
            if (ZP.Net.NetSystem.IsServer || board == null || string.IsNullOrEmpty(json)) return;
            try
            {
                var pkt = JsonConvert.DeserializeObject<BoardModesSyncPacket>(json);
                if (pkt == null) return;
                _hasHostConfig = true;
                _hostLandlordEnabled = pkt.landlordEnabled;
                _hostRoamingShopEnabled = pkt.roamingShopEnabled;
                if (pkt.rentPaid > 0 && pkt.rentPayerGid >= 0)
                {
                    var payer = TurnStatusManager.FindByGlobalId(pkt.rentPayerGid);
                    PlayRentFeedback(payer, pkt.rentOwnerGid, pkt.rentOwnerName, pkt.rentTileLevel, pkt.rentPaid);
                }
                bool hostTurnDone = pkt.turnCompleted || pkt.completedTurnEpoch >= 0;
                if (hostTurnDone)
                {
                    short curGid = board.CurPlayer != null ? TurnStatusManager.KeyOf(board.CurPlayer) : (short)-1;
                    short promptGid = _promptPlayer != null ? TurnStatusManager.KeyOf(_promptPlayer) : (short)-1;
                    bool matchesTurn = pkt.completedActorGid < 0 || pkt.completedActorGid == curGid || pkt.completedActorGid == promptGid;
                    // 绝不把房主本地 TurnActionEpoch 写进客机！只按客机自己的 TurnActionEpoch 标记放行
                    EndTurnGate.MarkGuestHostTurnCompleted(BoardNavigationHelper.TurnActionEpoch, matchesTurn);
                    if (matchesTurn) ClosePrompt();
                }
                RestoreFromSave(board, pkt.tiles, pkt.shop);
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 同步 v1.2 扩展玩法状态失败: " + e.Message);
            }
        }

        internal static void HandleClientActionRequest(GameBoardController board, ZP.Net.NetPlayer sender, BoardPlayer actor, byte actionType, int param)
        {
            if (!ZP.Net.NetSystem.IsServer || board == null || actor == null) return;
            if (_promptMode == PromptMode.None || _promptPlayer != actor || board.CurPlayer != actor) return;
            if (sender != null && actor.GamePlayer != null && actor.GamePlayer.NetOwner != null && actor.GamePlayer.NetOwner != sender)
                return;
            ServerCompletePrompt(board, actor, actionType, param);
        }
    }
}
