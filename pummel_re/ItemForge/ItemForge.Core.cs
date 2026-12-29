using System;
using System.Collections.Generic;

namespace ItemForge
{
    // =========================================================================
    // Pure-Logic Core Module (Zero Unity / Assembly-CSharp dependencies)
    // Shared identically by ItemForge.dll and Headless Unit Tests.
    // =========================================================================

    // ------------------------- 1. Turn Control State Machine -------------------------
    internal enum TurnRecoveryDecision
    {
        None = 0,
        WaitMore = 1,
        TriggerDeadRecovery = 2,
        RestoreTurnInput = 3
    }

    internal struct TurnRecoveryContext
    {
        public int ExpectedEpoch;
        public int ExpectedSessionGen;
        public bool IsBoardPlayTurns;
        public bool IsCurrentPlayer;
        public bool IsPlayerDeadOrDying;
        public bool HasMoveStepsRemaining;
        public bool IsInNativeInteraction;
        public bool IsBoardActionBusy;
        public bool IsPlayerInNativeTransientState;
        public bool IsPlayerRespawning;
        public int PlayerStateCode; // BoardPlayerState raw int value
        public bool AllowCompletedInteraction;
    }

    internal struct LeaseToken
    {
        public int SessionGen;
        public int Epoch;
        public short OwnerGid;
    }

    /// <summary>
    /// Single-source-of-truth turn & async lease coordinator replacing scattered booleans/counters.
    /// Encapsulates session generation, turn action epoch, hit-dice/skip/dead-recover epochs,
    /// reference-counted async & interaction leases, and per-player lock sets.
    /// </summary>
    internal sealed class TurnControlState
    {
        // Native BoardPlayerState enum numeric constants (verified against Assembly-CSharp.dll by ContractGate)
        internal const int STATE_IDLE = 0;
        internal const int STATE_GET_TURN_INPUT = 1;
        internal const int STATE_MOVING = 2;
        internal const int STATE_WAITING_INTERSECTION = 3;
        internal const int STATE_MOVE_OFFSET = 4;
        internal const int STATE_MOVE_ARC = 5;
        internal const int STATE_VIEWING_MAP = 6;
        internal const int STATE_ITEM_EQUIPPED = 7;
        internal const int STATE_ITEM_USING = 8;
        internal const int STATE_MAKING_INTERACTION_CHOICE = 9;
        internal const int STATE_INTERACTING = 10;
        internal const int STATE_COMPLETED_INTERACTION = 11;
        internal const int STATE_COMPLETED_DIRECTION = 12;
        internal const int STATE_DYING = 13;
        internal const int STATE_DEAD = 14;
        internal const int STATE_INVENTORY_OPEN = 15;
        internal const int STATE_RAGDOLLING = 16;
        internal const int STATE_MOVE_TELEPORT = 17;
        internal const int STATE_MOVE_JUMP = 18;

        public int ActiveAsyncEffects;
        public int ActiveInteractionLeases;
        public int TurnActionEpoch;
        public int SessionGeneration;
        public int HitDiceEpoch;
        public int SkippedTurnEpoch;
        public int DeadRecoverEpoch;

        public readonly HashSet<short> ReverseWalkingPlayers = new HashSet<short>();
        public readonly HashSet<short> CustomFlightPlayers = new HashSet<short>();
        public readonly HashSet<short> CastingLockPlayers = new HashSet<short>();
        public readonly HashSet<short> RespawningPlayers = new HashSet<short>();

        public TurnControlState()
        {
            HitDiceEpoch = -1;
            SkippedTurnEpoch = -1;
            DeadRecoverEpoch = -1;
        }

        public bool IsInteractionActive
        {
            get { return ActiveInteractionLeases > 0; }
        }

        public void BumpEpoch()
        {
            TurnActionEpoch++;
            SkippedTurnEpoch = -1;
        }

        public void MarkHitDiceInCurrentEpoch()
        {
            HitDiceEpoch = TurnActionEpoch;
        }

        public bool HasHitDiceInEpoch(int epoch)
        {
            return HitDiceEpoch >= 0 && HitDiceEpoch == epoch;
        }

        public void MarkCurrentTurnSkipped(int epoch)
        {
            SkippedTurnEpoch = epoch;
        }

        public bool IsCurrentTurnSkipped(int epoch)
        {
            return SkippedTurnEpoch >= 0 && SkippedTurnEpoch == epoch;
        }

        public LeaseToken BeginAsyncLease(short ownerGid)
        {
            ActiveAsyncEffects++;
            LeaseToken tok;
            tok.SessionGen = SessionGeneration;
            tok.Epoch = TurnActionEpoch;
            tok.OwnerGid = ownerGid;
            return tok;
        }

        public void EndAsyncLease(int sessionGen)
        {
            if (sessionGen == SessionGeneration && ActiveAsyncEffects > 0)
                ActiveAsyncEffects--;
        }

        public LeaseToken BeginInteractionLease(short ownerGid)
        {
            ActiveInteractionLeases++;
            LeaseToken tok;
            tok.SessionGen = SessionGeneration;
            tok.Epoch = TurnActionEpoch;
            tok.OwnerGid = ownerGid;
            return tok;
        }

        public void EndInteractionLease(int sessionGen)
        {
            if (sessionGen == SessionGeneration && ActiveInteractionLeases > 0)
                ActiveInteractionLeases--;
        }

        public void SetReverseWalking(short gid, bool active)
        {
            if (gid < 0) return;
            if (active) ReverseWalkingPlayers.Add(gid);
            else ReverseWalkingPlayers.Remove(gid);
        }

        public bool IsReverseWalking(short gid)
        {
            return gid >= 0 && ReverseWalkingPlayers.Contains(gid);
        }

        public void SetCustomFlight(short gid, bool active)
        {
            if (gid < 0) return;
            if (active) CustomFlightPlayers.Add(gid);
            else CustomFlightPlayers.Remove(gid);
        }

        public bool IsCustomFlight(short gid)
        {
            return gid >= 0 && CustomFlightPlayers.Contains(gid);
        }

        public void SetCastingLock(short gid, bool active)
        {
            if (gid < 0) return;
            if (active) CastingLockPlayers.Add(gid);
            else CastingLockPlayers.Remove(gid);
        }

        public bool IsCastingLocked(short gid)
        {
            return gid >= 0 && CastingLockPlayers.Contains(gid);
        }

        public void SetRespawning(short gid, bool active)
        {
            if (gid < 0) return;
            if (active) RespawningPlayers.Add(gid);
            else RespawningPlayers.Remove(gid);
        }

        public bool IsRespawning(short gid)
        {
            return gid >= 0 && RespawningPlayers.Contains(gid);
        }

        public void ResetAsyncState()
        {
            SessionGeneration++;
            ActiveAsyncEffects = 0;
            ActiveInteractionLeases = 0;
            TurnActionEpoch++;
            HitDiceEpoch = -1;
            SkippedTurnEpoch = -1;
            DeadRecoverEpoch = -1;
            ReverseWalkingPlayers.Clear();
            CustomFlightPlayers.Clear();
            CastingLockPlayers.Clear();
            RespawningPlayers.Clear();
        }

        public bool IsTransientNativeState(int playerStateCode)
        {
            return playerStateCode == STATE_MOVE_ARC
                || playerStateCode == STATE_MOVE_JUMP
                || playerStateCode == STATE_MOVE_TELEPORT
                || playerStateCode == STATE_MOVE_OFFSET
                || playerStateCode == STATE_RAGDOLLING
                || playerStateCode == STATE_INTERACTING
                || playerStateCode == STATE_MAKING_INTERACTION_CHOICE;
        }

        public bool IsBusy(bool inNativeInteraction, int playerStateCode)
        {
            return IsBusy(inNativeInteraction, playerStateCode, -1);
        }

        public bool IsBusy(bool inNativeInteraction, int playerStateCode, short playerGid)
        {
            if (ActiveAsyncEffects > 0 || ActiveInteractionLeases > 0) return true;
            if (inNativeInteraction) return true;
            if (playerGid >= 0 && RespawningPlayers.Contains(playerGid)) return true;
            return IsTransientNativeState(playerStateCode);
        }

        public bool CanRestoreTurnInput(TurnRecoveryContext ctx)
        {
            if (!ctx.IsBoardPlayTurns || !ctx.IsCurrentPlayer || ctx.IsPlayerDeadOrDying) return false;
            if (ctx.ExpectedSessionGen != SessionGeneration || ctx.ExpectedEpoch != TurnActionEpoch) return false;
            if (HasHitDiceInEpoch(ctx.ExpectedEpoch) || IsCurrentTurnSkipped(ctx.ExpectedEpoch)) return false;
            if (ctx.HasMoveStepsRemaining || ctx.IsInNativeInteraction || ctx.IsBoardActionBusy || ctx.IsPlayerRespawning) return false;
            int st = ctx.PlayerStateCode;
            return st == STATE_IDLE
                || st == STATE_GET_TURN_INPUT
                || st == STATE_INVENTORY_OPEN
                || st == STATE_ITEM_EQUIPPED
                || (ctx.AllowCompletedInteraction && st == STATE_COMPLETED_INTERACTION);
        }

        public TurnRecoveryDecision EvaluateTurnRecovery(TurnRecoveryContext ctx)
        {
            if (!ctx.IsBoardPlayTurns || !ctx.IsCurrentPlayer) return TurnRecoveryDecision.None;
            if (ctx.ExpectedSessionGen != SessionGeneration || ctx.ExpectedEpoch != TurnActionEpoch) return TurnRecoveryDecision.None;
            if (ctx.IsPlayerDeadOrDying) return TurnRecoveryDecision.TriggerDeadRecovery;
            if (HasHitDiceInEpoch(ctx.ExpectedEpoch) || IsCurrentTurnSkipped(ctx.ExpectedEpoch)) return TurnRecoveryDecision.None;

            bool busy = ActiveAsyncEffects > 0
                || ActiveInteractionLeases > 0
                || ctx.IsBoardActionBusy
                || ctx.IsInNativeInteraction
                || ctx.IsPlayerRespawning
                || ctx.IsPlayerInNativeTransientState;
            if (busy) return TurnRecoveryDecision.WaitMore;

            if (CanRestoreTurnInput(ctx)) return TurnRecoveryDecision.RestoreTurnInput;
            return TurnRecoveryDecision.None;
        }

        public static bool ShouldQueuePostRespawnRollDice(
            bool isDead,
            bool wasPreRoll,
            bool hasHitDiceInEpoch,
            bool isCurrentTurnSkipped,
            bool hasMoveStepsRemaining,
            bool isRespawning,
            bool isBoardActionBusy,
            bool isInNativeInteraction)
        {
            if (isDead || !wasPreRoll || hasHitDiceInEpoch || isCurrentTurnSkipped) return false;
            if (hasMoveStepsRemaining || isRespawning || isBoardActionBusy || isInNativeInteraction) return false;
            return true;
        }

        /// <summary>
        /// Decides whether the F8 single-player sandbox speed multiplier should overwrite Unity Time.timeScale.
        /// Returns -1f whenever sandbox is inactive, outside active board play, inside any minigame, paused,
        /// set to 1x, or already matching currentTimeScale — guaranteeing zero conflict with vanilla
        /// Modifier_BoardDoubleTime (2x on board, 1x in minigames, 1x on match exit).
        /// </summary>
        public static float ResolveSandboxTimeScaleOverride(
            bool sandboxActive,
            bool isActiveBoardMode,
            bool isInMinigame,
            float sandboxSpeed,
            float currentTimeScale)
        {
            if (!sandboxActive || !isActiveBoardMode || isInMinigame) return -1f;
            if (sandboxSpeed <= 0.01f || Math.Abs(sandboxSpeed - 1f) <= 0.01f) return -1f;
            if (currentTimeScale <= 0.01f) return -1f;
            if (Math.Abs(currentTimeScale - sandboxSpeed) <= 0.05f) return -1f;
            return sandboxSpeed;
        }

        /// <summary>
        /// Scales real-time camera/turn delays inversely with board DoubleTime (clamped to [1x, 2x])
        /// so camera focus and turn-input return stay synchronized with 2x board animations.
        /// </summary>
        public static float ComputeScaledRealDelay(float baseSeconds, float currentTimeScale)
        {
            if (baseSeconds <= 0f) return 0f;
            float scale = currentTimeScale;
            if (scale < 1f) scale = 1f;
            else if (scale > 2f) scale = 2f;
            return baseSeconds / scale;
        }

        /// <summary>
        /// Vanilla ActionSpawnGoal unconditionally queues SimpleBoardAction.FinishedPlacingChest,
        /// which pops CurPlayer.m_interactionSessionStack without checking whether an interaction is active.
        /// Only when CurPlayer exists AND is genuinely inside an interaction session (e.g. TrophyInteraction)
        /// should FinishCurrentInteraction() run; otherwise FinishCurrentAction() must run directly to avoid
        /// an infinite exception deadlock on move_goal!
        /// </summary>
        public static bool ShouldRunFinishedPlacingChestFinishInteraction(bool hasCurPlayer, bool isInInteractionSession)
        {
            return hasCurPlayer && isInInteractionSession;
        }

        /// <summary>
        /// Controls visibility and ticking of all ItemForge board-world 3D props (toll gates, mines,
        /// landlord halos/flags, roaming shop stalls, ground VFX). Because Pummel Party loads minigames
        /// additively while hiding board objects via DisableBoard, all custom world props must stay hidden
        /// whenever outside active board play, inside a minigame, or explicitly disabled by DisableBoard.
        /// </summary>
        public static bool ShouldShowBoardWorldVisuals(bool isActiveBoardMode, bool isInMinigame, bool isBoardDisabled)
        {
            return isActiveBoardMode && !isInMinigame && !isBoardDisabled;
        }

        /// <summary>
        /// Captures map-specific camera defaults (supporting both official 37.5°/45° maps and top-down
        /// Workshop BoardModCameraSettings up to 88°), while ignoring zoomed-out overview/aim presets (>=1.8x).
        /// </summary>
        public static void NormalizeBoardCameraDefaults(
            float candidateDist,
            float candidateAngle,
            float fallbackDist,
            float fallbackAngle,
            out float outDist,
            out float outAngle)
        {
            outDist = (candidateDist > 0.2f && candidateDist < 1.8f)
                ? candidateDist
                : (fallbackDist > 0.2f && fallbackDist < 1.8f ? fallbackDist : 1f);
            outAngle = (candidateAngle > 10f && candidateAngle <= 88f)
                ? candidateAngle
                : (fallbackAngle > 10f && fallbackAngle <= 88f ? fallbackAngle : 45f);
        }

        /// <summary>
        /// Computes a focus camera relative to the map's saved defaults so Workshop maps with steep/shallow
        /// custom camera angles never get slammed to hardcoded 45°/48°.
        /// </summary>
        public static void ComputeRelativeFocusCamera(
            float defaultDist,
            float defaultAngle,
            float distMultiplier,
            float angleDelta,
            out float outDist,
            out float outAngle)
        {
            float baseDist = (defaultDist > 0.2f && defaultDist < 1.8f) ? defaultDist : 1f;
            float baseAngle = (defaultAngle > 10f && defaultAngle <= 88f) ? defaultAngle : 45f;
            float mul = distMultiplier > 0.2f ? distMultiplier : 1f;
            float d = baseDist * mul;
            outDist = d < 0.55f ? 0.55f : (d > 2.6f ? 2.6f : d);
            float a = baseAngle + angleDelta;
            outAngle = a < 15f ? 15f : (a > 88f ? 88f : a);
        }

        /// <summary>
        /// Computes an overview camera that zooms out relative to the map's base distance and never tilts
        /// shallower than the map's own default angle (e.g. an 80° top-down Workshop map stays >= 80°).
        /// </summary>
        public static void ComputeOverviewCamera(
            float defaultDist,
            float defaultAngle,
            float overviewDistMultiplier,
            float minOverviewAngle,
            out float outDist,
            out float outAngle)
        {
            float baseDist = (defaultDist > 0.2f && defaultDist < 1.8f) ? defaultDist : 1f;
            float baseAngle = (defaultAngle > 10f && defaultAngle <= 88f) ? defaultAngle : 45f;
            float d = baseDist * (overviewDistMultiplier > 1f ? overviewDistMultiplier : 2.25f);
            outDist = d < 1.5f ? 1.5f : (d > 3.2f ? 3.2f : d);
            float a = baseAngle > minOverviewAngle ? baseAngle : minOverviewAngle;
            outAngle = a < 15f ? 15f : (a > 88f ? 88f : a);
        }

        /// <summary>
        /// Keeps ItemForge's interaction lease alive while an interaction session is running, extending the
        /// wait budget when a native BoardAction (e.g. Fake Chests ActionShellGame + ActionSpawnGoal) is
        /// actively animating so EndInteractionSession is never prematurely unguarded.
        /// </summary>
        public static bool ShouldKeepInteractionLeaseWaiting(
            bool isInInteractionSession,
            bool isBoardActionBusy,
            float elapsedSec,
            float baseTimeoutSec,
            float extendedTimeoutSec)
        {
            if (!isInInteractionSession) return false;
            float limit = isBoardActionBusy
                ? (extendedTimeoutSec > baseTimeoutSec ? extendedTimeoutSec : baseTimeoutSec)
                : baseTimeoutSec;
            return elapsedSec < limit;
        }

        /// <summary>
        /// When DisableBoard(enablePlayers=true) runs (PummelAwards podium), BoardPlayers stay active so
        /// custom player-attached 3D status props/mesh hides/scales must be suspended to prevent awards-stage leaks.
        /// </summary>
        public static bool ShouldSuspendPlayerStatusVisuals(bool enablePlayersInDisableBoard)
        {
            return enablePlayersInDisableBoard;
        }

        public static int EvaluateRevivePreKillState(int prevState, bool isCurTurnPreRoll)
        {
            if (prevState == STATE_ITEM_USING
                || prevState == STATE_ITEM_EQUIPPED
                || prevState == STATE_INVENTORY_OPEN)
            {
                return isCurTurnPreRoll ? STATE_GET_TURN_INPUT : STATE_IDLE;
            }
            if (isCurTurnPreRoll && (
                prevState == STATE_IDLE
                || prevState == STATE_RAGDOLLING
                || prevState == STATE_MOVE_ARC
                || prevState == STATE_MOVE_JUMP
                || prevState == STATE_MOVE_TELEPORT
                || prevState == STATE_MOVE_OFFSET
                || prevState == STATE_COMPLETED_INTERACTION
                || prevState == STATE_VIEWING_MAP))
            {
                return STATE_GET_TURN_INPUT;
            }
            return prevState;
        }
    }

    // ------------------------- 1.5. BoardModes Multiplayer Lockstep Gate (Zero Unity Dependency) -------------------------
    public enum BoardModesEndTurnDecision
    {
        AllowVanillaEndTurn = 0,
        BlockAndKeepPrompt = 1,
        BlockAndEnterWaitingHost = 2,
        ClosePromptAndAllowEndTurn = 3,
        EvaluateHostRules = 4
    }

    /// <summary>
    /// Host/Guest lockstep EndTurn gate for Landlord & RoamingShop prompts.
    /// Guarantees:
    /// 1) Guests NEVER misidentify vanilla ActionDoNodeEvent's first ActionSimple(EndTurn) as Host completion
    ///    when Host's PromptOpen RPC arrived 1~3 frames earlier (eliminates "prompt flashes 1 frame & closes").
    /// 2) Cross-peer local TurnActionEpoch counters are NEVER copied across machines; completion binds to this
    ///    machine's own localEpoch (eliminates post-map-switch epoch drift breaking all guests).
    /// 3) Even when Host runs FinishHostNoPrompt ahead of Guest, Guest consumes vanilla Call #1 and completes
    ///    exactly once on Host's authoritative Call #2 ActionSimple(EndTurn) (zero double curPlayerIndex++).
    /// </summary>
    public sealed class BoardModesGateState
    {
        public int CompletedLocalEpoch = -1;
        public int GuestInterceptedLocalEpoch = -1;
        public int HostAuthorizedEndLocalEpoch = -1;

        public void Reset()
        {
            CompletedLocalEpoch = -1;
            GuestInterceptedLocalEpoch = -1;
            HostAuthorizedEndLocalEpoch = -1;
        }

        public void MarkHostCompleted(int localEpoch)
        {
            CompletedLocalEpoch = localEpoch;
        }

        public void MarkGuestHostTurnCompleted(int localEpoch, bool matchesCurrentTurn)
        {
            if (matchesCurrentTurn)
                HostAuthorizedEndLocalEpoch = localEpoch;
        }

        public BoardModesEndTurnDecision EvaluateEndTurn(
            bool isServer,
            int localEpoch,
            bool isTurnSkipped,
            bool hasActivePrompt,
            bool isWaitingHostPrompt,
            bool isSimpleEndTurnAction,
            bool isEligibleNode,
            bool isAi)
        {
            if (isTurnSkipped)
                return BoardModesEndTurnDecision.AllowVanillaEndTurn;
            if (CompletedLocalEpoch == localEpoch)
                return BoardModesEndTurnDecision.AllowVanillaEndTurn;

            if (isServer)
            {
                if (hasActivePrompt)
                    return BoardModesEndTurnDecision.BlockAndKeepPrompt;
                if (!isEligibleNode)
                {
                    CompletedLocalEpoch = localEpoch;
                    return BoardModesEndTurnDecision.AllowVanillaEndTurn;
                }
                return BoardModesEndTurnDecision.EvaluateHostRules;
            }

            // Guest path: if Host already opened a real prompt (Landlord/Shop), honor it even if local eligibility differed.
            bool hostOpenedInteractivePrompt = hasActivePrompt && !isWaitingHostPrompt;
            if (!hostOpenedInteractivePrompt && (!isEligibleNode || isAi))
            {
                CompletedLocalEpoch = localEpoch;
                return BoardModesEndTurnDecision.AllowVanillaEndTurn;
            }

            // Consume Guest's own vanilla Call #1 EndTurn() exactly once per turn.
            if (GuestInterceptedLocalEpoch != localEpoch)
            {
                GuestInterceptedLocalEpoch = localEpoch;
                if (hasActivePrompt || HostAuthorizedEndLocalEpoch == localEpoch)
                    return BoardModesEndTurnDecision.BlockAndKeepPrompt;
                return BoardModesEndTurnDecision.BlockAndEnterWaitingHost;
            }

            // Call #1 was already intercepted in this localEpoch -> Call #2 from Host authoritative EndTurn.
            if (HostAuthorizedEndLocalEpoch == localEpoch || isSimpleEndTurnAction)
            {
                CompletedLocalEpoch = localEpoch;
                return BoardModesEndTurnDecision.ClosePromptAndAllowEndTurn;
            }

            return BoardModesEndTurnDecision.BlockAndKeepPrompt;
        }
    }

    // ------------------------- 2. Declarative Status Spec Catalog -------------------------
    internal sealed class StatusSpec
    {
        public readonly string Type;
        public readonly bool IsNegative;
        public readonly bool IsSymmetricPair;
        public readonly bool TriggersOnStartTurn;
        public readonly bool PreserveOnSkippedTurn;
        public readonly bool PreventSameTurnExpiryOnSelfApply;
        public readonly bool DisablesItems;
        public readonly bool AffectsScale;
        public readonly bool SkipNormalEndTurnDecrement;

        public StatusSpec(
            string type,
            bool isNegative,
            bool isSymmetricPair,
            bool triggersOnStartTurn,
            bool preserveOnSkippedTurn,
            bool preventSameTurnExpiryOnSelfApply,
            bool disablesItems,
            bool affectsScale,
            bool skipNormalEndTurnDecrement)
        {
            Type = type;
            IsNegative = isNegative;
            IsSymmetricPair = isSymmetricPair;
            TriggersOnStartTurn = triggersOnStartTurn;
            PreserveOnSkippedTurn = preserveOnSkippedTurn;
            PreventSameTurnExpiryOnSelfApply = preventSameTurnExpiryOnSelfApply;
            DisablesItems = disablesItems;
            AffectsScale = affectsScale;
            SkipNormalEndTurnDecrement = skipNormalEndTurnDecrement;
        }
    }

    /// <summary>
    /// Declarative metadata for all 23 TurnStatusManager statuses.
    /// Single source of truth for Cleanse, Symmetric Pair unlinking (soul_link),
    /// TurnSkip preservation (delay_present/delay_giant/debuffs), and Reflected-to-CurPlayer buffering.
    /// </summary>
    internal static class StatusCatalog
    {
        private static readonly Dictionary<string, StatusSpec> Specs = BuildSpecs();
        private static readonly StatusSpec DefaultSpec = new StatusSpec("unknown", false, false, false, false, false, false, false, false);

        private static Dictionary<string, StatusSpec> BuildSpecs()
        {
            var d = new Dictionary<string, StatusSpec>(StringComparer.Ordinal);
            Action<StatusSpec> add = delegate(StatusSpec s) { d[s.Type] = s; };

            //                     type             neg    pair   start  keepSkip bufSelf noItem scale  skipDec
            add(new StatusSpec("chicken",           true,  false, true,  true,    false,  true,  false, false));
            add(new StatusSpec("pancake",           true,  false, false, true,    false,  false, true,  false));
            add(new StatusSpec("shrink",            true,  false, true,  true,    false,  true,  true,  false));
            add(new StatusSpec("tornado",           true,  false, false, true,    false,  false, false, false));
            add(new StatusSpec("iron_ball",         true,  false, false, true,    false,  false, false, false));
            add(new StatusSpec("bounty",            true,  false, false, false,   false,  false, false, false));
            add(new StatusSpec("muted",             true,  false, true,  true,    false,  true,  false, false));
            add(new StatusSpec("turn_skip",         true,  false, true,  false,   false,  false, false, true));
            add(new StatusSpec("delay_bomb",        true,  false, true,  true,    true,   false, false, true));
            add(new StatusSpec("delay_present",     true,  false, true,  true,    true,   false, false, false));
            add(new StatusSpec("delay_giant",       true,  false, true,  true,    true,   false, true,  false));
            add(new StatusSpec("extreme_dice",      true,  false, false, true,    false,  false, false, false));
            add(new StatusSpec("key_parasite",      true,  false, true,  true,    true,   false, false, false));
            add(new StatusSpec("hitchhike",         true,  false, false, true,    false,  false, false, false));
            add(new StatusSpec("soul_link",         true,  true,  false, false,   false,  false, false, false));
            add(new StatusSpec("reverse_move",      true,  false, false, true,    false,  false, false, false));

            // Positive / Neutral statuses
            add(new StatusSpec("rocket_boots",      false, false, false, true,    false,  false, false, false));
            add(new StatusSpec("thorns",            false, false, false, false,   false,  false, false, false));
            add(new StatusSpec("ghost",             false, false, true,  false,   false,  false, false, true));
            add(new StatusSpec("scapegoat",         false, false, false, false,   false,  false, false, false));
            add(new StatusSpec("spell_reflect",     false, false, false, false,   false,  false, false, false));
            add(new StatusSpec("exact_dice",        false, false, false, true,    false,  false, false, false));
            add(new StatusSpec("extra_turn",        false, false, false, false,   false,  false, false, true));

            return d;
        }

        public static StatusSpec Get(string type)
        {
            if (string.IsNullOrEmpty(type)) return DefaultSpec;
            StatusSpec s;
            return Specs.TryGetValue(type, out s) ? s : DefaultSpec;
        }

        public static bool IsNegative(string type)
        {
            return Get(type).IsNegative;
        }

        public static bool IsSymmetricPair(string type)
        {
            return Get(type).IsSymmetricPair;
        }

        public static bool ShouldPreserveOnSkippedTurn(string type)
        {
            return Get(type).PreserveOnSkippedTurn;
        }

        public static bool ShouldBufferSameTurnEndDecrement(string type, bool appliedToCurrentTurnPlayer)
        {
            return appliedToCurrentTurnPlayer && Get(type).PreventSameTurnExpiryOnSelfApply;
        }

        public static IEnumerable<StatusSpec> All()
        {
            return Specs.Values;
        }
    }

    // ------------------------- 3. Unified 7-Layer Defense Pipeline -------------------------
    internal enum EffectCategory
    {
        Damage = 0,
        DamageWithRagdoll = 1,
        ControlDebuff = 2,
        Displacement = 3,
        DisplacementWithDamage = 4,
        EconomySteal = 5,
        TrojanPlant = 6,
        SymmetricSwap = 7,
        SelfBuff = 8
    }

    internal enum DefenseOutcome
    {
        Proceed = 0,
        BlockedByInvalidTarget = 1,
        BlockedByPresent = 2,
        BlockedByGhost = 3,
        BlockedByCactus = 4,
        ReflectedToCaster = 5,
        CancelledSymmetricReflect = 6
    }

    internal struct TargetDefenseSnapshot
    {
        public bool IsAlive;
        public bool IsTwitchJailed;
        public bool HasPresentShield;
        public bool HasGhost;
        public bool HasCactus;
        public bool HasSpellReflect;
        public bool IsSelfCast;
        public bool IsReflectedPass;
    }

    internal struct DefenseDecision
    {
        public DefenseOutcome Outcome;
        public bool ConsumeSpellReflect;
        public bool ConsumeCactus;
        public bool AllowDamage;
        public bool AllowRagdoll;
        public bool AllowControlOrDisplacement;
    }

    /// <summary>
    /// Wire outcome flags for MSG_MINE_DETONATE (bit-packed into existing 1-byte flags field).
    /// </summary>
    internal static class MineOutcomeFlags
    {
        public const byte CLAMPED_MIDWALK = 1;
        public const byte BROKE_CACTUS = 2;
        public const byte BLOCKED_GHOST = 4;
        public const byte CONSUMED_SCAPEGOAT = 8;
        public const byte BLOCKED_PRESENT = 16;
    }

    internal static class EffectDefenseRules
    {
        /// <summary>
        /// Single authoritative resolution order for all hostile item effects, debuffs,
        /// displacements, and mines:
        /// 0) Alive + Not TwitchJailed
        /// 1) Native PresentShield (blocks all hostile effects cleanly without breaking Present)
        /// 2) SpellReflect (if eligible & not already reflected)
        /// 3) Ghost Cloak (ALWAYS evaluated BEFORE Cactus! Never shatters Cactus, NEVER ragdolls Ghost)
        /// 4) Native CactusShield (shatters Cactus & absorbs hit/debuff/displacement)
        /// 5) Proceed
        /// </summary>
        public static DefenseDecision Resolve(EffectCategory category, TargetDefenseSnapshot snap, bool checkReflectInThisStep)
        {
            var res = new DefenseDecision();

            if (!snap.IsAlive || snap.IsTwitchJailed)
            {
                res.Outcome = DefenseOutcome.BlockedByInvalidTarget;
                return res;
            }

            if (category == EffectCategory.SelfBuff)
            {
                res.Outcome = DefenseOutcome.Proceed;
                res.AllowControlOrDisplacement = true;
                return res;
            }

            // Native Present protects against all hostile effects (damage, debuffs, displacement, steal, trojan)
            if (snap.HasPresentShield && !snap.IsSelfCast)
            {
                res.Outcome = DefenseOutcome.BlockedByPresent;
                return res;
            }

            // Spell Reflect (checked before Ghost/Cactus when requested)
            if (checkReflectInThisStep && !snap.IsSelfCast && !snap.IsReflectedPass && snap.HasSpellReflect)
            {
                res.ConsumeSpellReflect = true;
                res.Outcome = category == EffectCategory.SymmetricSwap
                    ? DefenseOutcome.CancelledSymmetricReflect
                    : DefenseOutcome.ReflectedToCaster;
                return res;
            }

            // Ghost Cloak: ALWAYS takes priority over Cactus!
            // - For pure Damage / DamageWithRagdoll: completely dodged (0 dmg, NO ragdoll, Cactus untouched)
            // - For ControlDebuff / DisplacementWithDamage / Displacement: never shatters Cactus, never ragdolls, damage blocked
            if (snap.HasGhost)
            {
                if (category == EffectCategory.Damage || category == EffectCategory.DamageWithRagdoll)
                {
                    res.Outcome = DefenseOutcome.BlockedByGhost;
                    res.ConsumeCactus = false;
                    res.AllowDamage = false;
                    res.AllowRagdoll = false;
                    res.AllowControlOrDisplacement = false;
                    return res;
                }
                // For Displacement / DisplacementWithDamage / ControlDebuff / EconomySteal / TrojanPlant / SymmetricSwap:
                // Ghost preserves Cactus & prevents damage/ragdoll, while allowing non-damage effect (matching Ghost Cloak spec "免疫一切伤害")
                res.Outcome = DefenseOutcome.Proceed;
                res.ConsumeCactus = false;
                res.AllowDamage = false;
                res.AllowRagdoll = false;
                res.AllowControlOrDisplacement = true;
                return res;
            }

            // Native CactusShield: blocks Damage, DamageWithRagdoll, ControlDebuff, Displacement, DisplacementWithDamage
            bool cactusCanBlock = category == EffectCategory.Damage
                || category == EffectCategory.DamageWithRagdoll
                || category == EffectCategory.ControlDebuff
                || category == EffectCategory.Displacement
                || category == EffectCategory.DisplacementWithDamage;
            if (cactusCanBlock && snap.HasCactus && !snap.IsSelfCast)
            {
                res.Outcome = DefenseOutcome.BlockedByCactus;
                res.ConsumeCactus = true;
                res.AllowDamage = false;
                res.AllowRagdoll = false;
                res.AllowControlOrDisplacement = false;
                return res;
            }

            res.Outcome = DefenseOutcome.Proceed;
            res.AllowDamage = (category == EffectCategory.Damage || category == EffectCategory.DamageWithRagdoll || category == EffectCategory.DisplacementWithDamage);
            res.AllowRagdoll = (category == EffectCategory.DamageWithRagdoll || category == EffectCategory.DisplacementWithDamage);
            res.AllowControlOrDisplacement = true;
            return res;
        }

        /// <summary>
        /// P1-3: Bounty bonus damage & +3 gold reward must ONLY fire on real positive primary damage,
        /// never on 0-damage events or secondary thorns/soul_link/scapegoat cascade reflections.
        /// </summary>
        public static bool ShouldTriggerBounty(int damage, int hookDepth)
        {
            return damage > 0 && hookDepth <= 1;
        }
    }

    // ------------------------- 4. Pure Host Decision Tape (Record on Host, Replay on Client) -------------------------
    internal sealed class DecisionTapeEngine
    {
        private bool _recording;
        private bool _replaying;
        private readonly List<string> _entries = new List<string>();
        private int _cursor;

        public bool IsRecording { get { return _recording; } }
        public bool IsReplaying { get { return _replaying; } }

        public void BeginRecord()
        {
            _entries.Clear();
            _cursor = 0;
            _replaying = false;
            _recording = true;
        }

        public List<string> EndRecord()
        {
            _recording = false;
            var result = new List<string>(_entries);
            _entries.Clear();
            _cursor = 0;
            return result;
        }

        public void BeginReplay(List<string> entries)
        {
            _entries.Clear();
            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                    _entries.Add(entries[i] ?? "");
            }
            _cursor = 0;
            _recording = false;
            _replaying = true;
        }

        public void EndReplay()
        {
            _replaying = false;
            _entries.Clear();
            _cursor = 0;
        }

        public int RecordOrReplayInt(Func<int> computeOnHost)
        {
            if (_replaying && _cursor < _entries.Count)
            {
                string raw = _entries[_cursor++];
                int parsed;
                if (int.TryParse(raw, out parsed)) return parsed;
            }
            int val = computeOnHost != null ? computeOnHost() : 0;
            if (_recording) _entries.Add(val.ToString());
            return val;
        }

        public short RecordOrReplayShort(Func<short> computeOnHost)
        {
            if (_replaying && _cursor < _entries.Count)
            {
                string raw = _entries[_cursor++];
                short parsed;
                if (short.TryParse(raw, out parsed)) return parsed;
            }
            short val = computeOnHost != null ? computeOnHost() : (short)-1;
            if (_recording) _entries.Add(val.ToString());
            return val;
        }

        public bool RecordOrReplayBool(Func<bool> computeOnHost)
        {
            if (_replaying && _cursor < _entries.Count)
            {
                string raw = _entries[_cursor++];
                return raw == "1";
            }
            bool val = computeOnHost != null && computeOnHost();
            if (_recording) _entries.Add(val ? "1" : "0");
            return val;
        }

        public List<int> RecordOrReplayIntList(Func<List<int>> computeOnHost)
        {
            if (_replaying && _cursor < _entries.Count)
            {
                string raw = _entries[_cursor++];
                var res = new List<int>();
                if (!string.IsNullOrEmpty(raw))
                {
                    string[] parts = raw.Split(',');
                    for (int i = 0; i < parts.Length; i++)
                    {
                        int v;
                        if (int.TryParse(parts[i], out v)) res.Add(v);
                    }
                }
                return res;
            }
            var list = computeOnHost != null ? computeOnHost() : new List<int>();
            if (list == null) list = new List<int>();
            if (_recording)
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < list.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(list[i]);
                }
                _entries.Add(sb.ToString());
            }
            return list;
        }
    }
}
