using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;
using ZP.Net;

namespace ItemForge
{
    /// <summary>
    /// 轻量飞行黑匣子诊断记录器：
    /// 1. 环形记录最近 400 条关键玩法轨迹（道具使用、位移落格、收割者守卫、联机同步、异常与脱困）；
    /// 2. 落盘至 BepInEx/plugins/ItemForge/diagnostics.log（自动滚动限额 <= 256KB），运行时输出全明文，
    ///    即使正式加固版混淆 DLL 也能让玩家一键导出清晰可读的卡死现场快照。
    /// </summary>
    internal static class ForgeDiagnostics
    {
        private const int MaxRingEntries = 400;
        private const long MaxLogBytes = 256 * 1024;
        private const int TrimKeepBytes = 128 * 1024;

        private static readonly object SyncLock = new object();
        private static readonly Queue<string> Ring = new Queue<string>(MaxRingEntries + 8);
        private static bool _sessionHeaderWritten;

        private static string GetNetRoleTag()
        {
            try
            {
                if (!NetSystem.IsConnected) return "Solo";
                return NetSystem.IsServer ? "Host" : "Guest";
            }
            catch
            {
                return "Unknown";
            }
        }

        private static string GetTurnTag()
        {
            try
            {
                var board = GameManager.Board;
                if (board == null) return "T-";
                return "T" + board.CurTurnNum;
            }
            catch
            {
                return "T-";
            }
        }

        private static string SafePlayerLabel(BoardPlayer p)
        {
            if (p == null) return "null";
            try
            {
                string name = p.GamePlayer != null && !string.IsNullOrEmpty(p.GamePlayer.Name)
                    ? p.GamePlayer.Name
                    : ("P#" + p.OwnerSlot);
                string ai = (p.GamePlayer != null && p.GamePlayer.IsAI) ? "AI" : "Human";
                short gid = p.GamePlayer != null ? p.GamePlayer.GlobalID : (short)-1;
                return name + "(" + ai + ",gid=" + gid + ")";
            }
            catch
            {
                return "player";
            }
        }

        private static string SafeNodeLabel(BoardNode node)
        {
            if (node == null) return "null";
            try
            {
                bool hasMod = node.modBoardSpace != null && node.modBoardSpace.HasBoardSpaceEvent();
                string evName = node.nodeEvent != null ? node.nodeEvent.GetType().Name : "None";
                return "Node#" + node.NodeID
                    + "(" + node.CurrentNodeType
                    + ",evType=" + node.nodeEventType
                    + ",ev=" + evName
                    + ",inter=" + (node.CurHasInteraction ? "1" : "0")
                    + ",modSpace=" + (hasMod ? "1" : "0") + ")";
            }
            catch
            {
                return "Node(?)";
            }
        }

        internal static void Record(string tag, string detail)
        {
            try
            {
                string ts = DateTime.Now.ToString("HH:mm:ss.fff");
                string line = "[" + ts + "][" + GetTurnTag() + "][" + GetNetRoleTag() + "][" + (tag ?? "INFO") + "] " + (detail ?? "");
                lock (SyncLock)
                {
                    if (Ring.Count >= MaxRingEntries) Ring.Dequeue();
                    Ring.Enqueue(line);
                    AppendRawUnlocked(line + Environment.NewLine);
                }
            }
            catch { }
        }

        internal static void RecordItemUse(BoardPlayer caster, string kind, string itemName, ulong itemId, BoardPlayer explicitTarget)
        {
            Record(
                "ItemUse",
                "caster=" + SafePlayerLabel(caster)
                + " item=" + (itemName ?? kind ?? "?") + "(id=" + itemId + ",kind=" + (kind ?? "?") + ")"
                + " target=" + SafePlayerLabel(explicitTarget)
                + " casterNode=" + SafeNodeLabel(caster != null ? caster.CurrentNode : null)
            );
        }

        internal static void RecordTileArrival(BoardPlayer landingPlayer, BoardNode node, bool allowInteractionPopup, bool triggeredBeforeRoll, bool isPassThrough)
        {
            Record(
                "TileArrival",
                "player=" + SafePlayerLabel(landingPlayer)
                + " state=" + (landingPlayer != null ? landingPlayer.PlayerState.ToString() : "null")
                + " dest=" + SafeNodeLabel(node)
                + " allowPopup=" + (allowInteractionPopup ? "1" : "0")
                + " beforeRoll=" + (triggeredBeforeRoll ? "1" : "0")
                + " passThrough=" + (isPassThrough ? "1" : "0")
            );
        }

        internal static void RecordException(string where, Exception e)
        {
            if (e == null) return;
            Record("Exception", where + ": " + e.GetType().Name + " - " + e.Message + " | " + (e.StackTrace ?? "").Replace('\r', ' ').Replace('\n', ' '));
        }

        internal static void DumpFreezeSnapshot(GameBoardController board, string reason)
        {
            try
            {
                var sb = new StringBuilder(2048);
                sb.AppendLine("==================== FREEZE SNAPSHOT (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + ") ====================");
                sb.AppendLine("Reason: " + (reason ?? "manual") + " | Role: " + GetNetRoleTag() + " | Scene: " + SceneManager.GetActiveScene().name);
                sb.AppendLine("TimeScale: " + Time.timeScale.ToString("0.00") + " | PartyMode: " + GameManager.partyGameMode);

                if (board != null)
                {
                    sb.AppendLine(
                        "BoardState: " + board.BoardState
                        + " | Turn: " + board.CurTurnNum
                        + " | CurPlayer: " + SafePlayerLabel(board.CurPlayer)
                        + " | CurAction: " + board.CurActionType + "(" + board.CurSimpleActionType + ")"
                        + " | Queued: " + board.QueuedActionsCount
                    );
                }
                else
                {
                    sb.AppendLine("Board: null");
                }

                bool invOpen = false;
                bool popupOpen = false;
                try
                {
                    var ui = GameManager.UIController;
                    if (ui != null)
                    {
                        if (ui.InventoryUI != null && ui.InventoryUI.gameObject != null)
                            invOpen = ui.InventoryUI.gameObject.activeInHierarchy;
                        if (ui.BoardPopupDialog != null && ui.BoardPopupDialog.window != null && ui.BoardPopupDialog.window.gameObject != null)
                            popupOpen = ui.BoardPopupDialog.window.gameObject.activeInHierarchy;
                    }
                }
                catch { }

                sb.AppendLine(
                    "ModFlags: AimActive=" + ForgeAimSession.Active
                    + " | ExactDice=" + ExactDiceSession.Active
                    + " | BoardModesPrompt=" + BoardModesManager.HasActivePrompt
                    + " | ForgeInteraction=" + BoardNavigationHelper.IsForgeInteractionActive
                    + " | AsyncFx=" + BoardNavigationHelper.ActiveAsyncEffects
                    + " | Epoch=" + BoardNavigationHelper.TurnActionEpoch
                    + " | HitDice=" + BoardNavigationHelper.HasHitDiceInEpoch(BoardNavigationHelper.TurnActionEpoch)
                    + " | InvActive=" + invOpen
                    + " | PopupVisible=" + popupOpen
                );

                if (board != null && board.BoardPlayers != null)
                {
                    sb.AppendLine("Players (" + board.BoardPlayers.Count + "):");
                    for (int i = 0; i < board.BoardPlayers.Count; i++)
                    {
                        var p = board.BoardPlayers[i];
                        if (p == null) continue;
                        string curMark = (p == board.CurPlayer) ? "*" : " ";
                        sb.AppendLine(
                            "  " + curMark + SafePlayerLabel(p)
                            + " state=" + p.PlayerState
                            + " hp=" + p.LocalHealth
                            + " keys=" + p.Gold
                            + " trophies=" + p.GoalScore
                            + " rolling=" + (p.IsRollingDice ? "1" : "0")
                            + " usedItem=" + (p.HasUsedItem ? "1" : "0")
                            + " steps=" + p.MoveStepsRemaining
                            + " castLock=" + (BoardNavigationHelper.IsCastingLocked(p) ? "1" : "0")
                            + " inInter=" + p.IsInInteractionSession
                            + " node=" + SafeNodeLabel(p.CurrentNode)
                        );
                    }
                }

                lock (SyncLock)
                {
                    sb.AppendLine("RecentEvents (last " + Math.Min(40, Ring.Count) + "):");
                    var arr = Ring.ToArray();
                    int start = Math.Max(0, arr.Length - 40);
                    for (int i = start; i < arr.Length; i++)
                        sb.AppendLine("  " + arr[i]);
                    sb.AppendLine("========================================================================");
                    AppendRawUnlocked(sb.ToString());
                }
            }
            catch { }
        }

        private static void AppendRawUnlocked(string text)
        {
            if (string.IsNullOrEmpty(ForgePaths.Root)) return;
            try
            {
                string logPath = ForgePaths.DiagnosticsLog;
                if (!Directory.Exists(ForgePaths.Root)) Directory.CreateDirectory(ForgePaths.Root);

                if (!_sessionHeaderWritten)
                {
                    _sessionHeaderWritten = true;
                    string header = Environment.NewLine
                        + "-------- ItemForge Diagnostics Session " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                        + " (v1.3.0, Unity " + Application.unityVersion + ") --------"
                        + Environment.NewLine;
                    File.AppendAllText(logPath, header, Encoding.UTF8);
                }

                File.AppendAllText(logPath, text, Encoding.UTF8);

                var fi = new FileInfo(logPath);
                if (fi.Exists && fi.Length > MaxLogBytes)
                {
                    byte[] all = File.ReadAllBytes(logPath);
                    int offset = Math.Max(0, all.Length - TrimKeepBytes);
                    while (offset < all.Length && all[offset] != (byte)'\n') offset++;
                    if (offset < all.Length) offset++;
                    int keep = all.Length - offset;
                    if (keep > 0)
                    {
                        byte[] trimmed = new byte[keep];
                        Buffer.BlockCopy(all, offset, trimmed, 0, keep);
                        File.WriteAllBytes(logPath, trimmed);
                    }
                }
            }
            catch { }
        }
    }
}
