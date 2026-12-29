using System;
using System.Collections.Generic;
using ItemForge;

internal static class ItemForgeCoreTestRunner
{
    private static int _passed;
    private static int _failed;

    private static void Assert(bool condition, string name)
    {
        if (condition)
        {
            _passed++;
        }
        else
        {
            _failed++;
            Console.Error.WriteLine("[FAIL] " + name);
        }
    }

    public static int Main()
    {
        TestTurnControlLeasesAndGenerations();
        TestTurnControlRecoveryAndRevive();
        TestStatusCatalogInvariants();
        TestEffectDefenseMatrix();
        TestBountyAndMineFlags();
        TestDecisionTapeDeterminism();
        TestBoardModesMultiplayerLockstep();

        Console.WriteLine("[UnitTestGate] ItemForge.Core tests: " + _passed + " passed, " + _failed + " failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestTurnControlLeasesAndGenerations()
    {
        var tc = new TurnControlState();
        // P1-6: Reference-counted interaction leases must stay active until ALL overlapping leases finish
        var l1 = tc.BeginInteractionLease(1);
        var l2 = tc.BeginInteractionLease(2);
        Assert(tc.IsInteractionActive && tc.ActiveInteractionLeases == 2, "Interaction leases increment to 2");
        tc.EndInteractionLease(l1.SessionGen);
        Assert(tc.IsInteractionActive && tc.ActiveInteractionLeases == 1, "Releasing 1 of 2 interaction leases keeps guard active");
        tc.EndInteractionLease(l2.SessionGen);
        Assert(!tc.IsInteractionActive && tc.ActiveInteractionLeases == 0, "Releasing 2nd interaction lease clears guard");

        // Stale session generation must never decrement new match leases
        var oldAsync = tc.BeginAsyncLease(1);
        tc.ResetAsyncState();
        var newAsync = tc.BeginAsyncLease(1);
        tc.EndAsyncLease(oldAsync.SessionGen);
        Assert(tc.ActiveAsyncEffects == 1, "Stale SessionGeneration EndAsyncLease does not touch new session");
        tc.EndAsyncLease(newAsync.SessionGen);
        Assert(tc.ActiveAsyncEffects == 0, "Current SessionGeneration EndAsyncLease decrements cleanly");
    }

    private static void TestTurnControlRecoveryAndRevive()
    {
        var tc = new TurnControlState();
        tc.BumpEpoch();
        int ep = tc.TurnActionEpoch;

        TurnRecoveryContext ctx = new TurnRecoveryContext();
        ctx.ExpectedEpoch = ep;
        ctx.ExpectedSessionGen = tc.SessionGeneration;
        ctx.IsBoardPlayTurns = true;
        ctx.IsCurrentPlayer = true;
        ctx.PlayerStateCode = TurnControlState.STATE_IDLE;
        ctx.AllowCompletedInteraction = true;

        // While native BoardAction (e.g. ActionKillPlayer) is busy, must WaitMore instead of abandoning restore
        ctx.IsBoardActionBusy = true;
        Assert(tc.EvaluateTurnRecovery(ctx) == TurnRecoveryDecision.WaitMore, "BoardActionBusy yields WaitMore");

        // Once BoardAction finishes, pre-roll Idle restores GetTurnInput
        ctx.IsBoardActionBusy = false;
        Assert(tc.EvaluateTurnRecovery(ctx) == TurnRecoveryDecision.RestoreTurnInput, "Pre-roll Idle restores GetTurnInput");

        // Native interaction / transient state yields WaitMore; remaining move steps yields None
        ctx.IsInNativeInteraction = true;
        Assert(tc.EvaluateTurnRecovery(ctx) == TurnRecoveryDecision.WaitMore, "InNativeInteraction yields WaitMore");
        ctx.IsInNativeInteraction = false;
        ctx.IsPlayerInNativeTransientState = true;
        Assert(tc.EvaluateTurnRecovery(ctx) == TurnRecoveryDecision.WaitMore, "NativeTransientState yields WaitMore");
        ctx.IsPlayerInNativeTransientState = false;
        ctx.HasMoveStepsRemaining = true;
        Assert(tc.EvaluateTurnRecovery(ctx) == TurnRecoveryDecision.None, "HasMoveStepsRemaining blocks GetTurnInput restore");
        ctx.HasMoveStepsRemaining = false;

        // After HitDice in same epoch, must NOT restore GetTurnInput
        tc.MarkHitDiceInCurrentEpoch();
        Assert(tc.EvaluateTurnRecovery(ctx) == TurnRecoveryDecision.None, "Post-HitDice never restores GetTurnInput");

        // Skipped turn must NOT restore GetTurnInput
        tc.BumpEpoch();
        ctx.ExpectedEpoch = tc.TurnActionEpoch;
        tc.MarkCurrentTurnSkipped(tc.TurnActionEpoch);
        Assert(tc.EvaluateTurnRecovery(ctx) == TurnRecoveryDecision.None, "Skipped turn never restores GetTurnInput");

        // Dead turn owner triggers DeadRecovery
        tc.BumpEpoch();
        ctx.ExpectedEpoch = tc.TurnActionEpoch;
        ctx.IsPlayerDeadOrDying = true;
        Assert(tc.EvaluateTurnRecovery(ctx) == TurnRecoveryDecision.TriggerDeadRecovery, "Dead CurPlayer triggers DeadRecovery");

        // Revive preKillState healing matrix
        Assert(TurnControlState.EvaluateRevivePreKillState(TurnControlState.STATE_IDLE, true) == TurnControlState.STATE_GET_TURN_INPUT, "Pre-roll revive Idle -> GetTurnInput");
        Assert(TurnControlState.EvaluateRevivePreKillState(TurnControlState.STATE_INVENTORY_OPEN, true) == TurnControlState.STATE_GET_TURN_INPUT, "Pre-roll revive InventoryOpen -> GetTurnInput");
        Assert(TurnControlState.EvaluateRevivePreKillState(TurnControlState.STATE_ITEM_USING, true) == TurnControlState.STATE_GET_TURN_INPUT, "Pre-roll revive ItemUsing -> GetTurnInput");
        Assert(TurnControlState.EvaluateRevivePreKillState(TurnControlState.STATE_RAGDOLLING, true) == TurnControlState.STATE_GET_TURN_INPUT, "Pre-roll revive Ragdolling -> GetTurnInput");
        Assert(TurnControlState.EvaluateRevivePreKillState(TurnControlState.STATE_VIEWING_MAP, true) == TurnControlState.STATE_GET_TURN_INPUT, "Pre-roll revive ViewingMap -> GetTurnInput");
        Assert(TurnControlState.EvaluateRevivePreKillState(TurnControlState.STATE_MOVE_OFFSET, true) == TurnControlState.STATE_GET_TURN_INPUT, "Pre-roll revive MoveOffset -> GetTurnInput");
        Assert(TurnControlState.EvaluateRevivePreKillState(TurnControlState.STATE_ITEM_USING, false) == TurnControlState.STATE_IDLE, "Off-turn revive ItemUsing -> Idle");
        Assert(TurnControlState.EvaluateRevivePreKillState(TurnControlState.STATE_MOVING, false) == TurnControlState.STATE_MOVING, "Mid-walk revive preserves Moving");

        // Graveyard StartRespawn tracking: during StartRespawn's Idle WaitForSeconds(1s/2s) windows,
        // player MUST be treated as busy so CoRestoreTurnOnly / CoRecoverDeadTurnOwner never race with StartRespawn
        tc.BumpEpoch();
        ctx.ExpectedEpoch = tc.TurnActionEpoch;
        ctx.IsPlayerDeadOrDying = false;
        ctx.PlayerStateCode = TurnControlState.STATE_IDLE;
        tc.SetRespawning(3, true);
        Assert(tc.IsRespawning(3), "SetRespawning marks player 3 active");
        Assert(tc.IsBusy(false, TurnControlState.STATE_IDLE, 3), "IsBusy returns true during StartRespawn Idle wait window");
        Assert(!tc.IsBusy(false, TurnControlState.STATE_IDLE, 4), "IsBusy does not block unrelated player 4");
        ctx.IsPlayerRespawning = true;
        Assert(tc.EvaluateTurnRecovery(ctx) == TurnRecoveryDecision.WaitMore, "EvaluateTurnRecovery yields WaitMore during StartRespawn");
        Assert(!tc.CanRestoreTurnInput(ctx), "CanRestoreTurnInput blocks premature restore during StartRespawn");
        Assert(!TurnControlState.ShouldQueuePostRespawnRollDice(false, true, false, false, false, true, false, false), "Post-respawn RollDice waits while StartRespawn still running");
        tc.SetRespawning(3, false);
        ctx.IsPlayerRespawning = false;
        Assert(tc.EvaluateTurnRecovery(ctx) == TurnRecoveryDecision.RestoreTurnInput, "Once StartRespawn ends, Idle pre-roll restores GetTurnInput");
        Assert(TurnControlState.ShouldQueuePostRespawnRollDice(false, true, false, false, false, false, false, false), "Post-respawn RollDice queues once ActionKillPlayer + StartRespawn both finish");
        Assert(!TurnControlState.ShouldQueuePostRespawnRollDice(false, true, true, false, false, false, false, false), "Post-respawn RollDice does not fire if player already hit dice");

        // Exact Assembly-CSharp BoardPlayerState numeric values (guards against enum drift)
        Assert(TurnControlState.STATE_MOVE_OFFSET == 4, "STATE_MOVE_OFFSET == 4");
        Assert(TurnControlState.STATE_VIEWING_MAP == 6, "STATE_VIEWING_MAP == 6");
        Assert(TurnControlState.STATE_MAKING_INTERACTION_CHOICE == 9, "STATE_MAKING_INTERACTION_CHOICE == 9");
        Assert(TurnControlState.STATE_INTERACTING == 10, "STATE_INTERACTING == 10");
        Assert(TurnControlState.STATE_COMPLETED_DIRECTION == 12, "STATE_COMPLETED_DIRECTION == 12");
        Assert(TurnControlState.STATE_MOVE_TELEPORT == 17, "STATE_MOVE_TELEPORT == 17");
        Assert(TurnControlState.STATE_MOVE_JUMP == 18, "STATE_MOVE_JUMP == 18");
        Assert(tc.IsTransientNativeState(TurnControlState.STATE_MOVE_OFFSET), "MoveOffset(4) is transient");
        Assert(!tc.IsTransientNativeState(TurnControlState.STATE_VIEWING_MAP), "ViewingMap(6) is NOT transient");

        // DoubleTime (Modifier_BoardDoubleTime) compatibility: sandbox speed override MUST NEVER touch Time.timeScale
        // outside active F8 sandbox on an active board (prevents 2x sped-up minigames & cross-match timescale leaks)
        Assert(TurnControlState.ResolveSandboxTimeScaleOverride(false, true, false, 2f, 1f) < 0f, "Inactive sandbox never overrides Time.timeScale on board");
        Assert(TurnControlState.ResolveSandboxTimeScaleOverride(false, false, true, 2f, 1f) < 0f, "Inactive sandbox never overrides Time.timeScale in minigame");
        Assert(TurnControlState.ResolveSandboxTimeScaleOverride(true, true, true, 2f, 1f) < 0f, "Active sandbox never overrides Time.timeScale inside minigame");
        Assert(TurnControlState.ResolveSandboxTimeScaleOverride(true, false, false, 2f, 1f) < 0f, "Active sandbox never overrides Time.timeScale outside active board");
        Assert(TurnControlState.ResolveSandboxTimeScaleOverride(true, true, false, 2f, 0f) < 0f, "Paused game (timeScale=0) is never overridden");
        Assert(TurnControlState.ResolveSandboxTimeScaleOverride(true, true, false, 1f, 2f) < 0f, "Sandbox 1x never interferes with vanilla DoubleTime 2x");
        Assert(Math.Abs(TurnControlState.ResolveSandboxTimeScaleOverride(true, true, false, 4f, 2f) - 4f) < 0.001f, "Active sandbox 4x applies on active board");
        Assert(TurnControlState.ResolveSandboxTimeScaleOverride(true, true, false, 2f, 2f) < 0f, "Already-matching timescale requires no redundant write");

        // Real-time delay scaling under DoubleTime stays clamped in [1x, 2x]
        Assert(Math.Abs(TurnControlState.ComputeScaledRealDelay(1.8f, 1f) - 1.8f) < 0.001f, "ScaledRealDelay at 1x stays 1.8s");
        Assert(Math.Abs(TurnControlState.ComputeScaledRealDelay(1.8f, 2f) - 0.9f) < 0.001f, "ScaledRealDelay at 2x DoubleTime becomes 0.9s");
        Assert(Math.Abs(TurnControlState.ComputeScaledRealDelay(1.8f, 0f) - 1.8f) < 0.001f, "ScaledRealDelay when paused clamps to 1x");
        Assert(Math.Abs(TurnControlState.ComputeScaledRealDelay(1.8f, 4f) - 0.9f) < 0.001f, "ScaledRealDelay at 4x clamps at 2x");

        // move_goal / ActionSpawnGoal FinishedPlacingChest empty-stack deadlock guard:
        // Only run native CurPlayer.FinishCurrentInteraction() when CurPlayer exists AND is in an active interaction session
        Assert(TurnControlState.ShouldRunFinishedPlacingChestFinishInteraction(true, true), "FinishedPlacingChest runs native FinishCurrentInteraction during real TrophyInteraction");
        Assert(!TurnControlState.ShouldRunFinishedPlacingChestFinishInteraction(true, false), "FinishedPlacingChest skips FinishCurrentInteraction during pre-roll move_goal (empty stack)");
        Assert(!TurnControlState.ShouldRunFinishedPlacingChestFinishInteraction(false, false), "FinishedPlacingChest skips FinishCurrentInteraction when CurPlayer is null");
        Assert(!TurnControlState.ShouldRunFinishedPlacingChestFinishInteraction(false, true), "FinishedPlacingChest skips FinishCurrentInteraction when CurPlayer is null even if flag true");

        // Board-world 3D visual containment (TollGate / Mine / Landlord / RoamingShop never leak into Minigames)
        Assert(TurnControlState.ShouldShowBoardWorldVisuals(true, false, false), "Board world visuals shown during active board play");
        Assert(!TurnControlState.ShouldShowBoardWorldVisuals(true, true, false), "Board world visuals hidden inside minigames");
        Assert(!TurnControlState.ShouldShowBoardWorldVisuals(true, false, true), "Board world visuals hidden when DisableBoard called");
        Assert(!TurnControlState.ShouldShowBoardWorldVisuals(false, false, false), "Board world visuals hidden outside active board mode");

        // Workshop map custom camera defaults preservation (supports up to 88° top-down Workshop cameras while rejecting >=1.8x overview zoom)
        float camDist;
        float camAngle;
        TurnControlState.NormalizeBoardCameraDefaults(0.85f, 37.5f, 1f, 45f, out camDist, out camAngle);
        Assert(Math.Abs(camDist - 0.85f) < 0.001f && Math.Abs(camAngle - 37.5f) < 0.001f, "Vanilla 0.85x/37.5deg camera defaults preserved");
        TurnControlState.NormalizeBoardCameraDefaults(1.25f, 72f, 1f, 45f, out camDist, out camAngle);
        Assert(Math.Abs(camDist - 1.25f) < 0.001f && Math.Abs(camAngle - 72f) < 0.001f, "Workshop 1.25x/72deg top-down camera defaults preserved");
        TurnControlState.NormalizeBoardCameraDefaults(2.25f, 62f, 0.9f, 52f, out camDist, out camAngle);
        Assert(Math.Abs(camDist - 0.9f) < 0.001f && Math.Abs(camAngle - 62f) < 0.001f, "Zoomed-out 2.25x overview distance falls back to saved 0.9x");
        TurnControlState.NormalizeBoardCameraDefaults(0f, 5f, 0f, 5f, out camDist, out camAngle);
        Assert(Math.Abs(camDist - 1f) < 0.001f && Math.Abs(camAngle - 45f) < 0.001f, "Invalid zero camera defaults fall back safely to 1x/45deg");

        // Workshop-safe relative focus & overview camera calculations (never slam steep Workshop maps down to 45deg)
        TurnControlState.ComputeRelativeFocusCamera(1.0f, 45f, 1.15f, 3f, out camDist, out camAngle);
        Assert(Math.Abs(camDist - 1.15f) < 0.001f && Math.Abs(camAngle - 48f) < 0.001f, "Official 1.0x/45deg relative focus matches 1.15x/48deg");
        TurnControlState.ComputeRelativeFocusCamera(1.1f, 78f, 1.15f, 3f, out camDist, out camAngle);
        Assert(Math.Abs(camDist - 1.265f) < 0.001f && Math.Abs(camAngle - 81f) < 0.001f, "Workshop 78deg map preserves steep top-down focus at 81deg");
        TurnControlState.ComputeRelativeFocusCamera(1.0f, 86f, 1.35f, 5f, out camDist, out camAngle);
        Assert(Math.Abs(camAngle - 88f) < 0.001f, "Relative focus angle clamps safely at 88deg");
        TurnControlState.ComputeOverviewCamera(1.0f, 45f, 2.25f, 62f, out camDist, out camAngle);
        Assert(Math.Abs(camDist - 2.25f) < 0.001f && Math.Abs(camAngle - 62f) < 0.001f, "Official 45deg overview zooms to 2.25x/62deg");
        TurnControlState.ComputeOverviewCamera(1.0f, 80f, 2.25f, 62f, out camDist, out camAngle);
        Assert(Math.Abs(camDist - 2.25f) < 0.001f && Math.Abs(camAngle - 80f) < 0.001f, "Workshop 80deg overview never tilts shallower to 62deg");

        // Fake-chest interaction lease extension (prevents ActionShellGame + ActionSpawnGoal from prematurely dropping EndInteractionSession guard)
        Assert(TurnControlState.ShouldKeepInteractionLeaseWaiting(true, false, 40f, 45f, 90f), "Interaction lease waits up to 45s when idle");
        Assert(!TurnControlState.ShouldKeepInteractionLeaseWaiting(true, false, 46f, 45f, 90f), "Interaction lease expires after 45s when no BoardAction is busy");
        Assert(TurnControlState.ShouldKeepInteractionLeaseWaiting(true, true, 65f, 45f, 90f), "Interaction lease extends to 90s while ActionShellGame/ActionSpawnGoal runs");
        Assert(!TurnControlState.ShouldKeepInteractionLeaseWaiting(true, true, 91f, 45f, 90f), "Interaction lease still bounds at 90s max");
        Assert(!TurnControlState.ShouldKeepInteractionLeaseWaiting(false, true, 5f, 45f, 90f), "Interaction lease stops immediately once interaction stack exits");

        // PummelAwards DisableBoard(enablePlayers=true) player visual suspension
        Assert(TurnControlState.ShouldSuspendPlayerStatusVisuals(true), "DisableBoard(enablePlayers=true) suspends custom player status visuals for PummelAwards");
        Assert(!TurnControlState.ShouldSuspendPlayerStatusVisuals(false), "DisableBoard(enablePlayers=false) keeps standard minigame player deactivation path");
    }

    private static void TestStatusCatalogInvariants()
    {
        // P1-2: soul_link is both negative and symmetric pair
        Assert(StatusCatalog.IsNegative("soul_link"), "soul_link is negative");
        Assert(StatusCatalog.IsSymmetricPair("soul_link"), "soul_link is symmetric pair");

        // P0-6: Start-turn bombs & movement/rent debuffs must be preserved across turn_skip
        string[] keepOnSkip = new string[]
        {
            "delay_present", "delay_giant", "delay_bomb", "key_parasite",
            "chicken", "shrink", "muted", "extreme_dice", "reverse_move",
            "pancake", "iron_ball", "tornado", "hitchhike", "rocket_boots"
        };
        for (int i = 0; i < keepOnSkip.Length; i++)
            Assert(StatusCatalog.ShouldPreserveOnSkippedTurn(keepOnSkip[i]), "PreserveOnSkippedTurn: " + keepOnSkip[i]);

        // P1-4: Start-turn triggered debuffs bounced onto CurPlayer must buffer same-turn EndTurn decrement
        string[] bufferOnSelf = new string[] { "delay_present", "delay_giant", "key_parasite", "delay_bomb" };
        for (int i = 0; i < bufferOnSelf.Length; i++)
        {
            Assert(StatusCatalog.ShouldBufferSameTurnEndDecrement(bufferOnSelf[i], true), "BufferSameTurnEndDecrement(curPlayer=true): " + bufferOnSelf[i]);
            Assert(!StatusCatalog.ShouldBufferSameTurnEndDecrement(bufferOnSelf[i], false), "BufferSameTurnEndDecrement(curPlayer=false): " + bufferOnSelf[i]);
        }
    }

    private static void TestEffectDefenseMatrix()
    {
        EffectCategory[] hostileCats = new EffectCategory[]
        {
            EffectCategory.Damage,
            EffectCategory.DamageWithRagdoll,
            EffectCategory.ControlDebuff,
            EffectCategory.Displacement,
            EffectCategory.DisplacementWithDamage,
            EffectCategory.EconomySteal,
            EffectCategory.TrojanPlant,
            EffectCategory.SymmetricSwap
        };

        // 1. Native Present blocks EVERY hostile category without breaking Cactus or ragdolling
        for (int i = 0; i < hostileCats.Length; i++)
        {
            TargetDefenseSnapshot snap = new TargetDefenseSnapshot();
            snap.IsAlive = true;
            snap.HasPresentShield = true;
            snap.HasCactus = true;
            var d = EffectDefenseRules.Resolve(hostileCats[i], snap, true);
            Assert(d.Outcome == DefenseOutcome.BlockedByPresent && !d.ConsumeCactus && !d.AllowRagdoll && !d.AllowDamage,
                "Present blocks " + hostileCats[i]);
        }

        // 2. Ghost + Cactus: NEVER consumes Cactus, NEVER ragdolls, NEVER deals damage across ALL categories!
        for (int i = 0; i < hostileCats.Length; i++)
        {
            TargetDefenseSnapshot snap = new TargetDefenseSnapshot();
            snap.IsAlive = true;
            snap.HasGhost = true;
            snap.HasCactus = true;
            var d = EffectDefenseRules.Resolve(hostileCats[i], snap, false);
            Assert(!d.ConsumeCactus && !d.AllowRagdoll && !d.AllowDamage,
                "Ghost+Cactus invariant holds for " + hostileCats[i]);
        }

        // 3. DamageWithRagdoll against Ghost returns BlockedByGhost
        {
            TargetDefenseSnapshot snap = new TargetDefenseSnapshot();
            snap.IsAlive = true;
            snap.HasGhost = true;
            var d = EffectDefenseRules.Resolve(EffectCategory.DamageWithRagdoll, snap, false);
            Assert(d.Outcome == DefenseOutcome.BlockedByGhost && !d.AllowRagdoll, "Ghost blocks DamageWithRagdoll with AllowRagdoll=false");
        }

        // 4. Cactus without Ghost blocks Damage / ControlDebuff / Displacement / DisplacementWithDamage
        EffectCategory[] cactusBlocked = new EffectCategory[]
        {
            EffectCategory.Damage, EffectCategory.DamageWithRagdoll,
            EffectCategory.ControlDebuff, EffectCategory.Displacement, EffectCategory.DisplacementWithDamage
        };
        for (int i = 0; i < cactusBlocked.Length; i++)
        {
            TargetDefenseSnapshot snap = new TargetDefenseSnapshot();
            snap.IsAlive = true;
            snap.HasCactus = true;
            var d = EffectDefenseRules.Resolve(cactusBlocked[i], snap, false);
            Assert(d.Outcome == DefenseOutcome.BlockedByCactus && d.ConsumeCactus && !d.AllowRagdoll && !d.AllowDamage,
                "Cactus blocks " + cactusBlocked[i]);
        }

        // 5. SpellReflect reflects hostile, cancels symmetric, and stops infinite recursion
        {
            TargetDefenseSnapshot snap = new TargetDefenseSnapshot();
            snap.IsAlive = true;
            snap.HasSpellReflect = true;
            Assert(EffectDefenseRules.Resolve(EffectCategory.ControlDebuff, snap, true).Outcome == DefenseOutcome.ReflectedToCaster, "Reflect bounces ControlDebuff");
            Assert(EffectDefenseRules.Resolve(EffectCategory.SymmetricSwap, snap, true).Outcome == DefenseOutcome.CancelledSymmetricReflect, "Reflect cancels SymmetricSwap");
            snap.IsReflectedPass = true;
            Assert(EffectDefenseRules.Resolve(EffectCategory.ControlDebuff, snap, true).Outcome == DefenseOutcome.Proceed, "ReflectedPass does not bounce infinitely");
        }

        // 6. TwitchJailed, Dead, and SelfCast invariants
        {
            TargetDefenseSnapshot snap = new TargetDefenseSnapshot();
            snap.IsAlive = true;
            snap.IsTwitchJailed = true;
            Assert(EffectDefenseRules.Resolve(EffectCategory.Damage, snap, true).Outcome == DefenseOutcome.BlockedByInvalidTarget, "TwitchJailed blocked");
            snap.IsTwitchJailed = false;
            snap.IsAlive = false;
            Assert(EffectDefenseRules.Resolve(EffectCategory.Damage, snap, true).Outcome == DefenseOutcome.BlockedByInvalidTarget, "Dead target blocked");
            snap.IsAlive = true;
            snap.HasPresentShield = true;
            snap.HasCactus = true;
            snap.HasSpellReflect = true;
            snap.IsSelfCast = true;
            var selfDec = EffectDefenseRules.Resolve(EffectCategory.SelfBuff, snap, true);
            Assert(selfDec.Outcome == DefenseOutcome.Proceed && !selfDec.ConsumeCactus && !selfDec.ConsumeSpellReflect, "SelfCast SelfBuff proceeds without consuming Cactus or Reflect");
        }
    }

    private static void TestBountyAndMineFlags()
    {
        // P1-3: Bounty only on primary positive damage
        Assert(EffectDefenseRules.ShouldTriggerBounty(5, 1), "Bounty triggers on primary damage=5 depth=1");
        Assert(!EffectDefenseRules.ShouldTriggerBounty(0, 1), "Bounty blocked on 0 damage");
        Assert(!EffectDefenseRules.ShouldTriggerBounty(-2, 1), "Bounty blocked on negative damage");
        Assert(!EffectDefenseRules.ShouldTriggerBounty(5, 2), "Bounty blocked on secondary cascade depth=2");

        // P0-3: Mine outcome bit flags are disjoint powers of 2
        byte all = (byte)(MineOutcomeFlags.CLAMPED_MIDWALK | MineOutcomeFlags.BROKE_CACTUS | MineOutcomeFlags.BLOCKED_GHOST | MineOutcomeFlags.CONSUMED_SCAPEGOAT | MineOutcomeFlags.BLOCKED_PRESENT);
        Assert(all == 31, "MineOutcomeFlags are 5 disjoint low bits (1|2|4|8|16 = 31)");
    }

    private static void TestDecisionTapeDeterminism()
    {
        var host = new DecisionTapeEngine();
        host.BeginRecord();
        int a = host.RecordOrReplayInt(delegate { return 42; });
        short b = host.RecordOrReplayShort(delegate { return (short)7; });
        bool c = host.RecordOrReplayBool(delegate { return true; });
        List<int> d = host.RecordOrReplayIntList(delegate { return new List<int> { 3, 19, 25 }; });
        var recorded = host.EndRecord();

        Assert(a == 42 && b == 7 && c && d.Count == 3 && d[1] == 19, "Host records exact values");

        var client = new DecisionTapeEngine();
        client.BeginReplay(recorded);
        // Simulate lagging NetVars on Client returning completely different values
        int ca = client.RecordOrReplayInt(delegate { return 999; });
        short cb = client.RecordOrReplayShort(delegate { return (short)0; });
        bool cc = client.RecordOrReplayBool(delegate { return false; });
        List<int> cd = client.RecordOrReplayIntList(delegate { return new List<int> { 1 }; });
        client.EndReplay();

        Assert(ca == 42 && cb == 7 && cc && cd.Count == 3 && cd[0] == 3 && cd[1] == 19 && cd[2] == 25,
            "Client replays Host-recorded decisions identically despite lagging local state");
    }

    private static void TestBoardModesMultiplayerLockstep()
    {
        // Case B (THE BUG REPORT): Host is 1-3 frames ahead -> Guest receives HandlePromptOpenFromHost (LandlordBuy)
        // BEFORE Guest's own vanilla ActionDoNodeEvent queues ActionSimple(EndTurn).
        // Vanilla Call #1 MUST be blocked WITHOUT closing the prompt, and only Host Call #2 after Sync closes & ends turn!
        {
            var g = new BoardModesGateState();
            int guestEpoch = 49;
            // Call #1 (vanilla ActionSimple(EndTurn)) arrives while LandlordBuy prompt is already open:
            var d1 = g.EvaluateEndTurn(false, guestEpoch, false, true, false, true, true, false);
            Assert(d1 == BoardModesEndTurnDecision.BlockAndKeepPrompt, "Guest vanilla ActionSimple(EndTurn) MUST NOT close already-open LandlordBuy prompt");

            // Host completes choice -> sends Sync(turnCompleted=true) matching guest's current turn:
            g.MarkGuestHostTurnCompleted(guestEpoch, true);
            // Call #2 (Host authoritative ActionSimple(EndTurn)) arrives:
            var d2 = g.EvaluateEndTurn(false, guestEpoch, false, false, false, true, true, false);
            Assert(d2 == BoardModesEndTurnDecision.ClosePromptAndAllowEndTurn, "Guest allows Host authoritative Call #2 ActionSimple(EndTurn) once");

            // Subsequent call in same epoch passes cleanly without re-blocking:
            var d3 = g.EvaluateEndTurn(false, guestEpoch, false, false, false, true, true, false);
            Assert(d3 == BoardModesEndTurnDecision.AllowVanillaEndTurn, "Completed epoch stays completed");
        }

        // Case A (Normal order): Guest reaches vanilla Call #1 first -> enters WaitingHost -> Host opens prompt ->
        // Host completes -> Sync + Call #2 closes prompt and ends turn once.
        {
            var g = new BoardModesGateState();
            int guestEpoch = 10;
            var d1 = g.EvaluateEndTurn(false, guestEpoch, false, false, false, true, true, false);
            Assert(d1 == BoardModesEndTurnDecision.BlockAndEnterWaitingHost, "Guest enters WaitingHost on Call #1 when Host prompt has not arrived yet");

            g.MarkGuestHostTurnCompleted(guestEpoch, true);
            var d2 = g.EvaluateEndTurn(false, guestEpoch, false, true, false, true, true, false);
            Assert(d2 == BoardModesEndTurnDecision.ClosePromptAndAllowEndTurn, "Guest closes prompt and allows Call #2 after Host completion sync");
        }

        // Case C (Host fast FinishHostNoPrompt, e.g. Guest has < 10 keys): Host Sync(turnCompleted=true) arrives
        // BEFORE Guest's vanilla Call #1 -> Guest MUST STILL block Call #1 so Call #2 doesn't double-EndTurn (double curPlayerIndex++)!
        {
            var g = new BoardModesGateState();
            int guestEpoch = 22;
            g.MarkGuestHostTurnCompleted(guestEpoch, true);
            var d1 = g.EvaluateEndTurn(false, guestEpoch, false, false, false, true, true, false);
            Assert(d1 == BoardModesEndTurnDecision.BlockAndKeepPrompt, "Guest blocks vanilla Call #1 even if Host FinishHostNoPrompt Sync arrived early (prevents double EndTurn)");

            var d2 = g.EvaluateEndTurn(false, guestEpoch, false, false, false, true, true, false);
            Assert(d2 == BoardModesEndTurnDecision.ClosePromptAndAllowEndTurn, "Guest allows Host Call #2 ActionSimple(EndTurn) so EndTurn executes exactly once");
        }

        // Case D (Cross-map TurnActionEpoch drift): Host is at epoch 50 while Guest is at epoch 49.
        // Guest binds Host completion strictly to Guest's own local epoch 49 -> next turn (guest epoch 50) is NOT polluted!
        {
            var g = new BoardModesGateState();
            g.MarkGuestHostTurnCompleted(49, true);
            var dNextTurn = g.EvaluateEndTurn(false, 50, false, true, false, true, true, false);
            Assert(dNextTurn == BoardModesEndTurnDecision.BlockAndKeepPrompt, "Next turn epoch 50 is unaffected by previous turn completion at local epoch 49");
        }

        // Case E (Mismatched actor Sync ignored): stale turnCompleted for previous player does NOT authorize current player's turn
        {
            var g = new BoardModesGateState();
            g.MarkGuestHostTurnCompleted(60, false);
            Assert(g.HostAuthorizedEndLocalEpoch == -1, "Stale completion packet for wrong actorGid is ignored");
        }

        // Case F (Host already opened prompt even if guest node eligibility differed slightly, e.g. Workshop or late shop sync)
        {
            var g = new BoardModesGateState();
            var d = g.EvaluateEndTurn(false, 71, false, true, false, true, false, false);
            Assert(d == BoardModesEndTurnDecision.BlockAndKeepPrompt, "Guest honors Host-opened prompt even when local isEligibleNode was false");
        }

        // Case G (Host side): Host evaluates rules on Call #1, blocks duplicate while prompt open, allows Call #2 once MarkHostCompleted called
        {
            var g = new BoardModesGateState();
            Assert(g.EvaluateEndTurn(true, 5, false, false, false, true, true, false) == BoardModesEndTurnDecision.EvaluateHostRules, "Host evaluates rules on Call #1");
            Assert(g.EvaluateEndTurn(true, 5, false, true, false, true, true, false) == BoardModesEndTurnDecision.BlockAndKeepPrompt, "Host blocks stray EndTurn while prompt open");
            g.MarkHostCompleted(5);
            Assert(g.EvaluateEndTurn(true, 5, false, false, false, true, true, false) == BoardModesEndTurnDecision.AllowVanillaEndTurn, "Host allows Call #2 after MarkHostCompleted");
        }

        // Case H (Non-eligible node or AI passes through immediately on Call #1)
        {
            var g = new BoardModesGateState();
            Assert(g.EvaluateEndTurn(false, 80, false, false, false, true, false, false) == BoardModesEndTurnDecision.AllowVanillaEndTurn, "Non-eligible node passes through on Guest");
            var gAi = new BoardModesGateState();
            Assert(gAi.EvaluateEndTurn(false, 81, false, false, false, true, true, true) == BoardModesEndTurnDecision.AllowVanillaEndTurn, "AI turn passes through immediately on Guest");
        }
    }
}
