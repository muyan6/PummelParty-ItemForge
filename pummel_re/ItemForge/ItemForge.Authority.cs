using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace ItemForge
{
    // =========================================================================
    // JSON DTOs for Host-Authoritative Sync (preserved in ForgeObfuscator.PreservedTypeNames)
    // =========================================================================

    internal class HostExecPlanPacket
    {
        public short casterGid;
        public int itemIndex;
        public int seed;
        public Dictionary<string, string> kv = new Dictionary<string, string>();
    }

    internal class BoardModesPromptOpenPacket
    {
        public int epoch;
        public short playerGid;
        public int nodeId;
        public int mode;       // PromptMode raw int
        public int rentPaid;
        public short rentOwnerGid;
        public string rentOwnerName = "";
        public int rentTileLevel;
        public float timeoutSec;
    }

    internal class ShopBuyVisualPacket
    {
        public short buyerGid;
        public int itemIndex;
        public int price;
        public string itemName = "";
    }

    // =========================================================================
    // Host-Authoritative Pre-Resolved Plan Adapter
    // Pre-computes NetVar/inventory-sensitive decisions on Host BEFORE any RPC or
    // NetVar mutation, broadcasts MSG_HOST_EXEC_PLAN before MSG_HOST_EXEC_SYNC,
    // and both Host & Clients consume the exact same plan (zero RTT desync, zero RPC inversion).
    // =========================================================================
    internal static class ForgeDecisionTape
    {
        private static HostExecPlanPacket _activePlan;
        private static readonly Dictionary<string, HostExecPlanPacket> PendingClientPlans = new Dictionary<string, HostExecPlanPacket>();

        private static string MakeKey(short casterGid, int itemIndex, int seed)
        {
            return casterGid + "|" + itemIndex + "|" + seed;
        }

        internal static void ResetAll()
        {
            _activePlan = null;
            PendingClientPlans.Clear();
        }

        internal static bool HasActivePlan { get { return _activePlan != null && _activePlan.kv != null; } }

        internal static void BeginActivePlan(HostExecPlanPacket plan)
        {
            _activePlan = plan;
        }

        internal static void EndActivePlan()
        {
            _activePlan = null;
        }

        internal static void StoreClientPlan(HostExecPlanPacket pkt)
        {
            if (pkt == null) return;
            if (PendingClientPlans.Count > 32) PendingClientPlans.Clear();
            PendingClientPlans[MakeKey(pkt.casterGid, pkt.itemIndex, pkt.seed)] = pkt;
        }

        internal static HostExecPlanPacket TakeClientPlan(short casterGid, int itemIndex, int seed)
        {
            string key = MakeKey(casterGid, itemIndex, seed);
            HostExecPlanPacket pkt;
            if (PendingClientPlans.TryGetValue(key, out pkt))
            {
                PendingClientPlans.Remove(key);
                return pkt;
            }
            return null;
        }

        internal static bool TryGetInt(string key, out int value)
        {
            value = 0;
            if (_activePlan == null || _activePlan.kv == null) return false;
            string raw;
            return _activePlan.kv.TryGetValue(key, out raw) && int.TryParse(raw, out value);
        }

        internal static bool TryGetShort(string key, out short value)
        {
            value = -1;
            if (_activePlan == null || _activePlan.kv == null) return false;
            string raw;
            return _activePlan.kv.TryGetValue(key, out raw) && short.TryParse(raw, out value);
        }

        internal static bool TryGetBool(string key, out bool value)
        {
            value = false;
            if (_activePlan == null || _activePlan.kv == null) return false;
            string raw;
            if (!_activePlan.kv.TryGetValue(key, out raw)) return false;
            value = raw == "1";
            return true;
        }

        internal static bool TryGetIntList(string key, out List<int> list)
        {
            list = null;
            if (_activePlan == null || _activePlan.kv == null) return false;
            string raw;
            if (!_activePlan.kv.TryGetValue(key, out raw)) return false;
            list = new List<int>();
            if (!string.IsNullOrEmpty(raw))
            {
                string[] parts = raw.Split(',');
                for (int i = 0; i < parts.Length; i++)
                {
                    int v;
                    if (int.TryParse(parts[i], out v)) list.Add(v);
                }
            }
            return true;
        }

        internal static BoardPlayer ResolvePlayer(string key, Func<BoardPlayer> fallbackCompute)
        {
            short gid;
            if (TryGetShort(key, out gid))
                return gid >= 0 ? TurnStatusManager.FindByGlobalId(gid) : null;
            return fallbackCompute != null ? fallbackCompute() : null;
        }

        internal static int ResolveInt(string key, Func<int> fallbackCompute)
        {
            int val;
            if (TryGetInt(key, out val)) return val;
            return fallbackCompute != null ? fallbackCompute() : 0;
        }

        internal static bool ResolveBool(string key, Func<bool> fallbackCompute)
        {
            bool val;
            if (TryGetBool(key, out val)) return val;
            return fallbackCompute != null && fallbackCompute();
        }

        internal static List<int> ResolveIntList(string key, Func<List<int>> fallbackCompute)
        {
            List<int> list;
            if (TryGetIntList(key, out list)) return list;
            return fallbackCompute != null ? fallbackCompute() : new List<int>();
        }

        private static string JoinInts(List<int> vals)
        {
            if (vals == null || vals.Count == 0) return "";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < vals.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(vals[i]);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Pure read-only Host pre-resolution pass: snapshots all NetVar/inventory/ObtainedInventory-dependent
        /// choices BEFORE executing the item or mutating any game state, eliminating Host/Client RTT lag splits.
        /// </summary>
        internal static HostExecPlanPacket BuildHostPlan(BoardPlayer self, ForgeDef def, int itemIndex, BoardPlayer explicitTarget, int seed)
        {
            if (self == null || def == null || !ZP.Net.NetSystem.IsServer) return null;
            var board = GameManager.Board;
            if (board == null || board.BoardPlayers == null) return null;

            var plan = new HostExecPlanPacket
            {
                casterGid = TurnStatusManager.KeyOf(self),
                itemIndex = itemIndex,
                seed = seed,
                kv = new Dictionary<string, string>()
            };

            var all = board.BoardPlayers.Where(p => ForgeItem.IsAvailableTarget(p)).ToList();
            var others = all.Where(p => ForgeItem.IsHostileTarget(self, p)).ToList();

            // Use an isolated deterministic RNG derived from cast seed so preview NEVER mutates live ForgeRand
            var rng = new System.Random(seed ^ 0x4A7E29D1);

            var steps = new List<ForgeEffectStep>();
            steps.Add(new ForgeEffectStep
            {
                kind = def.kind ?? "chicken_curse",
                amount = def.amount,
                secondaryAmount = def.secondaryAmount,
                target = string.IsNullOrEmpty(def.target) ? "auto" : def.target,
                chance = 100
            });
            if (def.comboEffects != null)
            {
                for (int i = 0; i < def.comboEffects.Count && i < 2; i++)
                {
                    if (def.comboEffects[i] != null && !string.IsNullOrEmpty(def.comboEffects[i].kind))
                        steps.Add(def.comboEffects[i]);
                }
            }

            // Snapshot leader for any scapegoat redirect that might fire during this cast
            var globalLeader = ForgeItem.PickConditionTarget(self, others, "leader", "scapegoat_doll");
            if (globalLeader != null)
                plan.kv["scapegoat_leader"] = TurnStatusManager.KeyOf(globalLeader).ToString();

            var il = GameManager.ItemList;

            for (int si = 0; si < steps.Count; si++)
            {
                var st = steps[si];
                string k = st.kind ?? "";
                string tMode = string.IsNullOrEmpty(st.target) ? "auto" : st.target;
                string prefix = "s" + si + "_";

                BoardPlayer intended = null;
                if (!ForgeAimSession.IsGlobalKind(k) && !ForgeAimSession.IsSelfKind(k, tMode))
                {
                    intended = (tMode == "manual" && ForgeItem.IsAvailableTarget(explicitTarget))
                        ? explicitTarget
                        : (tMode == "random" && others.Count > 0
                            ? others[ForgeRand.RngRange(rng, 0, others.Count)]
                            : ForgeItem.PickConditionTarget(self, others, tMode, k));
                    if (intended != null)
                        plan.kv[prefix + "target"] = TurnStatusManager.KeyOf(intended).ToString();
                }

                // Resolve NetVar / inventory / ObtainedInventory sensitive branches authoritatively on Host
                if (k == "execute" && intended != null)
                {
                    int threshold = st.amount <= 0 ? 10 : st.amount;
                    plan.kv["execute_lethal"] = (intended.LocalHealth <= threshold) ? "1" : "0";
                }
                else if (k == "hp_swap" && intended != null)
                {
                    plan.kv["hp_swap_self"] = Mathf.Max(1, (int)self.LocalHealth).ToString();
                    plan.kv["hp_swap_target"] = Mathf.Max(1, (int)intended.LocalHealth).ToString();
                }
                else if (k == "trophy_steal" && intended != null)
                {
                    int cnt = st.amount <= 0 ? 1 : st.amount;
                    int stolen = Mathf.Min(cnt, Mathf.Max(0, intended.GoalScore));
                    plan.kv["trophy_stolen"] = stolen.ToString();
                }
                else if (k == "rob_item")
                {
                    // Could be reflected (if intended has spell_reflect, victim becomes self)
                    var robVictim = (intended != null && TurnStatusManager.HasActiveStatus(intended, "spell_reflect")) ? self : intended;
                    int chosen = -1;
                    if (robVictim != null && robVictim.inventory != null)
                    {
                        var owned = new List<int>();
                        for (int i = 0; i < robVictim.inventory.Length; i++)
                            if (robVictim.inventory[i] > 0) owned.Add(i);
                        if (owned.Count > 0)
                            chosen = owned[ForgeRand.RngRange(rng, 0, owned.Count)];
                    }
                    plan.kv["rob_slot"] = chosen.ToString();
                }
                else if (k == "mystery_gift" && il != null && il.enabledItems != null && il.enabledItems.Length > 0)
                {
                    int count = Mathf.Clamp(st.amount <= 0 ? 1 : st.amount, 1, 3);
                    var picks = new List<int>();
                    ForgeRand.BeginSeed(rng.Next(1, int.MaxValue));
                    try
                    {
                        for (int i = 0; i < count; i++)
                        {
                            var pick = il.GetRandomItem(self, false);
                            if (pick != null) picks.Add((int)pick.itemIndex);
                        }
                    }
                    finally { ForgeRand.EndSeed(); }
                    plan.kv["mystery_picks"] = JoinInts(picks);
                }
                else if (k == "item_clone")
                {
                    var cloneVictim = (intended != null && TurnStatusManager.HasActiveStatus(intended, "spell_reflect")) ? self : intended;
                    var cloneRecipient = (intended != null && TurnStatusManager.HasActiveStatus(intended, "spell_reflect")) ? intended : self;
                    var picks = new List<int>();
                    int fallbackPick = -1;
                    if (cloneVictim != null && cloneVictim.inventory != null)
                    {
                        var owned = new List<int>();
                        for (int i = 0; i < cloneVictim.inventory.Length; i++)
                            if (cloneVictim.inventory[i] > 0) owned.Add(i);
                        int copies = Mathf.Clamp(st.amount > 0 ? st.amount : 2, 1, 3);
                        for (int c = 0; c < copies && owned.Count > 0; c++)
                        {
                            int pos = ForgeRand.RngRange(rng, 0, owned.Count);
                            picks.Add(owned[pos]);
                            owned.RemoveAt(pos);
                        }
                    }
                    if (picks.Count == 0 && il != null && il.enabledItems != null && il.enabledItems.Length > 0)
                    {
                        ForgeRand.BeginSeed(rng.Next(1, int.MaxValue));
                        try
                        {
                            var rp = il.GetRandomItem(cloneRecipient, false);
                            if (rp != null) fallbackPick = (int)rp.itemIndex;
                        }
                        finally { ForgeRand.EndSeed(); }
                    }
                    plan.kv["clone_picks"] = JoinInts(picks);
                    plan.kv["clone_fallback"] = fallbackPick.ToString();
                }
                else if (k == "trojan_item" && il != null && il.enabledItems != null && il.enabledItems.Length > 0)
                {
                    var candidates = new List<int>();
                    for (int idx = 0; idx < il.enabledItems.Length; idx++)
                    {
                        var ed = il.enabledItems[idx];
                        if (ed != null && ed.itemIndex >= 0 && ed.itemIndex < 64)
                            candidates.Add(ed.itemIndex);
                    }
                    int slot = candidates.Count > 0 ? candidates[ForgeRand.RngRange(rng, 0, candidates.Count)] : -1;
                    plan.kv["trojan_slot"] = slot.ToString();
                }
                else if (k == "robin_hood")
                {
                    var units = ForgeItem.DedupeByTeamIfTeamMode(all);
                    if (units.Count >= 2)
                    {
                        var richest = units.OrderByDescending(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                        var poorest = units.OrderBy(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                        if (richest != null) plan.kv["rh_richest"] = TurnStatusManager.KeyOf(richest).ToString();
                        if (poorest != null) plan.kv["rh_poorest"] = TurnStatusManager.KeyOf(poorest).ToString();
                    }
                }
                else if (k == "bag_shuffle")
                {
                    var bagUnits = ForgeItem.DedupeByTeamIfTeamMode(all);
                    var gids = new List<int>();
                    for (int i = 0; i < bagUnits.Count; i++)
                        if (bagUnits[i] != null) gids.Add((int)TurnStatusManager.KeyOf(bagUnits[i]));
                    plan.kv["bag_units"] = JoinInts(gids);
                }
                else if (k == "chaos_roulette")
                {
                    int roll = ForgeRand.RngRange(rng, 0, 5);
                    plan.kv["cr_roll"] = roll.ToString();
                    if (roll == 1)
                    {
                        var teamUnits = ForgeItem.DedupeByTeamIfTeamMode(all);
                        if (teamUnits.Count >= 2)
                        {
                            var top = teamUnits.OrderByDescending(p => p.GoalScore).ThenByDescending(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                            var bot = teamUnits.OrderBy(p => p.GoalScore).ThenBy(p => p.Gold).ThenBy(p => TurnStatusManager.KeyOf(p)).FirstOrDefault();
                            if (top != null && bot != null && top != bot)
                            {
                                plan.kv["cr_top"] = TurnStatusManager.KeyOf(top).ToString();
                                plan.kv["cr_bot"] = TurnStatusManager.KeyOf(bot).ToString();
                            }
                        }
                    }
                    else if (roll == 3 && il != null && il.enabledItems != null && il.enabledItems.Length > 0)
                    {
                        var giftUnits = ForgeItem.DedupeByTeamIfTeamMode(all);
                        var unitIds = new List<int>();
                        var itemIds = new List<int>();
                        ForgeRand.BeginSeed(rng.Next(1, int.MaxValue));
                        try
                        {
                            for (int i = 0; i < giftUnits.Count; i++)
                            {
                                var p = giftUnits[i];
                                if (p == null) continue;
                                var pick = il.GetRandomItem(p, false);
                                if (pick != null)
                                {
                                    unitIds.Add((int)TurnStatusManager.KeyOf(p));
                                    itemIds.Add((int)pick.itemIndex);
                                }
                            }
                        }
                        finally { ForgeRand.EndSeed(); }
                        plan.kv["cr_gift_units"] = JoinInts(unitIds);
                        plan.kv["cr_gift_items"] = JoinInts(itemIds);
                    }
                }
            }

            return plan;
        }
    }

    // =========================================================================
    // Unified Defense Pipeline Adapter (Bridges BoardPlayer -> EffectDefenseRules)
    // =========================================================================
    internal static class EffectDefenseHelper
    {
        internal static TargetDefenseSnapshot CaptureSnapshot(BoardPlayer caster, BoardPlayer target, bool isReflectedPass)
        {
            TargetDefenseSnapshot snap;
            snap.IsAlive = target != null
                && target.LocalHealth > 0
                && target.PlayerState != BoardPlayerState.Dead
                && target.PlayerState != BoardPlayerState.Dying;
            snap.IsTwitchJailed = target != null && target.TwitchMapEvent;
            snap.HasPresentShield = target != null && target.PresentScript != null;
            snap.HasGhost = target != null && TurnStatusManager.HasActiveStatus(target, "ghost");
            snap.HasCactus = target != null && target.CactusScript != null;
            snap.HasSpellReflect = target != null && TurnStatusManager.HasActiveStatus(target, "spell_reflect");
            snap.IsSelfCast = caster != null && caster == target;
            snap.IsReflectedPass = isReflectedPass;
            return snap;
        }

        internal static DefenseDecision ApplyDefense(
            EffectCategory category,
            BoardPlayer caster,
            BoardPlayer target,
            Vector3 origin,
            float cactusForce,
            bool showBlockFeedback = true)
        {
            var snap = CaptureSnapshot(caster, target, false);
            var dec = EffectDefenseRules.Resolve(category, snap, false);

            if (target == null) return dec;

            if (dec.Outcome == DefenseOutcome.BlockedByPresent)
            {
                if (showBlockFeedback)
                {
                    ChaosVisuals.PlayPitchedClip(target.blinkClip, target.MidPoint, 1.35f, 0.85f);
                    NativeAssetVault.PopWorldText(target, "大礼盒护盾免受影响!", WorldTextType.SwiftShootersGood, 1.8f);
                }
                ForgeDiagnostics.Record("DamageBlock", "reason=NativePresent category=" + category + " victim=" + (target.GamePlayer != null ? target.GamePlayer.Name : "player"));
                return dec;
            }

            if (dec.Outcome == DefenseOutcome.BlockedByGhost)
            {
                if (showBlockFeedback)
                {
                    target.PlayTeleportFX(true);
                    ChaosVisuals.PlayPitchedClip(target.blinkClip, target.MidPoint, 1.6f, 0.85f);
                    NativeAssetVault.PopWorldText(target, "幽灵闪避!", WorldTextType.SwiftShootersMiss, 1.8f);
                }
                ForgeDiagnostics.Record("DamageBlock", "reason=GhostCloak category=" + category + " victim=" + (target.GamePlayer != null ? target.GamePlayer.Name : "player"));
                return dec;
            }

            if (dec.ConsumeCactus)
            {
                NativeAssetVault.TryConsumeCactusShield(target, origin, cactusForce);
            }

            return dec;
        }
    }
}
