using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    internal static class AsfrTimedRecoveryTestHooks
    {
        internal static Func<IntVec3, Map, bool> DropCellGateHook { get; set; }
        internal static Action<Thing_AsfrLivingStatue, AsfrTimedRecoveryRecord> PreRewardHook { get; set; }

        internal static void ResetHooks()
        {
            DropCellGateHook = null;
            PreRewardHook = null;
        }
    }

    /// <summary>
    /// World/game-time clock and driver for timed recovery. Only records created by a
    /// successful ring materialization exist here; ordinary/legacy statues and statues
    /// from old saves have no record. Every tick touches only this small persisted list
    /// and resolves each record through the existing original-Pawn-ID index, never by
    /// searching the whole map.
    /// </summary>
    public class GameComponent_AsfrTimedRecovery : GameComponent
    {
        private const int MaxRecords = 512;
        private List<AsfrTimedRecoveryRecord> records = new List<AsfrTimedRecoveryRecord>();

        public GameComponent_AsfrTimedRecovery(Game game)
            : base()
        {
            if (records == null)
            {
                records = new List<AsfrTimedRecoveryRecord>();
            }
        }

        public static GameComponent_AsfrTimedRecovery Current
        {
            get
            {
                return Verse.Current.Game != null
                    ? Verse.Current.Game.GetComponent<GameComponent_AsfrTimedRecovery>()
                    : null;
            }
        }

        public IReadOnlyList<AsfrTimedRecoveryRecord> Records
        {
            get
            {
                if (records == null)
                {
                    records = new List<AsfrTimedRecoveryRecord>();
                }

                return records;
            }
        }

        internal static AsfrTimedRecoveryRecord FindRecordStatic(Thing_AsfrLivingStatue statue)
        {
            if (statue == null)
            {
                return null;
            }

            GameComponent_AsfrTimedRecovery current = Current;
            return current != null ? current.FindRecord(statue) : null;
        }

        internal static AsfrTimedRecoveryRecord FindRecordForOrderStatic(AsfrReclamationOrder order)
        {
            if (order == null)
            {
                return null;
            }

            GameComponent_AsfrTimedRecovery current = Current;
            if (current == null || current.records == null)
            {
                return null;
            }

            for (int i = 0; i < current.records.Count; i++)
            {
                AsfrTimedRecoveryRecord record = current.records[i];
                if (record == null)
                {
                    continue;
                }

                if (record.statueThingId == order.statueThingId
                    && record.originalPawnId == order.originalPawnId
                    && string.Equals(record.statueUid, order.statueUid, StringComparison.Ordinal))
                {
                    return record;
                }
            }

            return null;
        }

        public static bool IsRecoveryDueForStatue(Thing_AsfrLivingStatue statue, int nowTick)
        {
            AsfrTimedRecoveryRecord record = FindRecordStatic(statue);
            return AsfrTimedRecoveryRules.EvaluateReclamationGate(nowTick, record, false)
                == AsfrReclamationExpiryGate.RefuseDueBeforeCommit;
        }

        public AsfrTimedRecoveryRecord FindRecord(Thing_AsfrLivingStatue statue)
        {
            if (statue == null || records == null || string.IsNullOrEmpty(statue.StatueUid))
            {
                return null;
            }

            for (int i = 0; i < records.Count; i++)
            {
                AsfrTimedRecoveryRecord record = records[i];
                if (record != null
                    && record.statueThingId == statue.thingIDNumber
                    && record.originalPawnId == statue.OriginalPawnId
                    && string.Equals(record.statueUid, statue.StatueUid, StringComparison.Ordinal))
                {
                    return record;
                }
            }

            return null;
        }

        internal static bool ScheduleFor(
            Thing_AsfrLivingStatue statue,
            AsfrRingRequest request,
            int nowTick,
            out string error)
        {
            error = null;
            GameComponent_AsfrTimedRecovery current = Current;
            if (current == null)
            {
                error = "NoGameComponent";
                return false;
            }

            if (statue == null
                || statue.Destroyed
                || (!statue.Spawned && !(statue.ParentHolder is GameComponent_AsfrMigration))
                || !statue.HasInnerPawn
                || statue.InnerPawn == null
                || statue.InnerPawn.Dead
                || statue.InnerPawn.thingIDNumber != statue.OriginalPawnId
                || string.IsNullOrEmpty(statue.StatueUid))
            {
                error = "InvalidStatue";
                return false;
            }

            if (request == null
                || string.IsNullOrEmpty(request.requestId)
                || request.ringThingId <= 0
                || request.requesterPawnId != statue.OriginalPawnId
                || !string.Equals(request.materialDefName, statue.StoredMaterialDefName, StringComparison.Ordinal)
                || !AsfrRingRules.IsSupportedMaterial(request.materialDefName))
            {
                error = "InvalidRequest";
                return false;
            }

            if (current.FindRecord(statue) != null)
            {
                error = "Duplicate";
                return false;
            }

            int dueTick = AsfrTimedRecoveryRules.ComputeDueTick(nowTick);
            if (dueTick <= nowTick)
            {
                error = "InvalidDueTick";
                return false;
            }

            AsfrTimedRecoveryRecord record = new AsfrTimedRecoveryRecord
            {
                sourceRequestId = request.requestId,
                sourceThingId = request.ringThingId,
                originalPawnId = statue.OriginalPawnId,
                statueUid = statue.StatueUid,
                statueThingId = statue.thingIDNumber,
                materialDefName = statue.StoredMaterialDefName,
                sealedTick = nowTick,
                dueTick = dueTick,
                releaseStarted = false,
                joyGranted = false,
                joyGrantedTick = -1,
                lastOutcome = "Scheduled"
            };
            if (!AsfrTimedRecoveryRules.IsWellFormed(record))
            {
                error = "MalformedRecord";
                return false;
            }

            if (current.records == null)
            {
                current.records = new List<AsfrTimedRecoveryRecord>();
            }

            current.records.Add(record);
            return true;
        }

        public bool CancelForManualUnseal(Thing_AsfrLivingStatue statue)
        {
            return CancelForStatue(statue, "ManualUnseal");
        }

        public static void CancelForManualUnsealStatic(Thing_AsfrLivingStatue statue)
        {
            GameComponent_AsfrTimedRecovery current = Current;
            if (current != null)
            {
                current.CancelForManualUnseal(statue);
            }
        }

        public bool CancelAfterDeath(Thing_AsfrLivingStatue statue)
        {
            return CancelForStatue(statue, "DeathCommittedNoRevival");
        }

        private bool CancelForStatue(Thing_AsfrLivingStatue statue, string outcome)
        {
            AsfrTimedRecoveryRecord record = FindRecord(statue);
            if (record == null)
            {
                return false;
            }

            record.lastOutcome = outcome ?? string.Empty;
            records.Remove(record);
            return true;
        }

        private void RemoveRecord(AsfrTimedRecoveryRecord record)
        {
            if (record != null && records != null)
            {
                records.Remove(record);
            }
        }

        private static void SetOutcome(AsfrTimedRecoveryRecord record, string outcome)
        {
            if (record == null)
            {
                return;
            }

            string next = outcome ?? string.Empty;
            if (string.Equals(record.lastOutcome, next, StringComparison.Ordinal))
            {
                return;
            }

            record.lastOutcome = next;
            if (next == "Completed")
            {
                return;
            }

            Log.Warning("[ASFR] Timed recovery deferred for " + record.statueUid + ": " + next);
        }

        public override void GameComponentTick()
        {
            base.GameComponentTick();
            if (Scribe.mode != LoadSaveMode.Inactive || records == null || records.Count == 0)
            {
                return;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            for (int i = records.Count - 1; i >= 0; i--)
            {
                if (i >= records.Count)
                {
                    continue;
                }

                AsfrTimedRecoveryRecord record = records[i];
                if (!AsfrTimedRecoveryRules.IsWellFormed(record))
                {
                    records.RemoveAt(i);
                    continue;
                }

                try
                {
                    ProcessRecord(record, now);
                }
                catch (Exception ex)
                {
                    SetOutcome(record, "TickFailure:" + ex.GetType().Name);
                    Log.Error("[ASFR] Timed recovery tick failure for " + record.statueUid + ": "
                        + ex.GetType().Name + ": " + ex.Message);
                }
            }

            if (records.Count > MaxRecords)
            {
                Log.Warning("[ASFR] Timed recovery active record count exceeded " + MaxRecords
                    + "; keeping every active timer to avoid losing a due recovery.");
            }
        }

        private void ProcessRecord(AsfrTimedRecoveryRecord record, int now)
        {
            Thing_AsfrLivingStatue statue;
            if (!Thing_AsfrLivingStatue.TryGetLiveStatueForTimedRecovery(record.originalPawnId, out statue))
            {
                // The exact original statue no longer exists in the live index. There is
                // nothing to release or resurrect; stop tracking this dead record.
                RemoveRecord(record);
                return;
            }

            if (!AsfrTimedRecoveryRules.Identifies(record, statue))
            {
                RemoveRecord(record);
                return;
            }

            Pawn inner = statue.InnerPawn;
            if (inner == null || inner.Dead || inner.Destroyed)
            {
                RemoveRecord(record);
                return;
            }

            if (!record.IsDue(now))
            {
                return;
            }

            // Before any physical release, revoke every still-uncommitted reclamation job
            // or live DeathCommitting attempt for this exact statue. Already-dead/committed
            // records are deliberately untouched by that helper.
            GameComponent_AsfrReclamation reclamation = GameComponent_AsfrReclamation.Current;
            if (reclamation != null && statue.MapHeld != null)
            {
                reclamation.CancelUncommittedForTimedRecovery(statue);
                if (!AsfrTimedRecoveryRules.Identifies(record, statue))
                {
                    RemoveRecord(record);
                    return;
                }

                inner = statue.InnerPawn;
                if (inner == null || inner.Dead || inner.Destroyed)
                {
                    RemoveRecord(record);
                    return;
                }
            }

            if (record.joyGranted)
            {
                // Defensive idempotency for a crash/exception after the one-time reward
                // flag was persisted but before this bookkeeping finished. The physical
                // release already happened, so never re-release or grant joy again.
                if (!statue.HasInnerPawn)
                {
                    if (!statue.Destroyed)
                    {
                        statue.Destroy(DestroyMode.Vanish);
                    }

                    RemoveRecord(record);
                }

                return;
            }

            bool spawnedOnMap = statue.Spawned && statue.Map != null;
            IntVec3 landing = IntVec3.Invalid;
            bool hasSafeLanding = false;
            if (spawnedOnMap)
            {
                bool hookAllows = AsfrTimedRecoveryTestHooks.DropCellGateHook == null
                    || AsfrTimedRecoveryTestHooks.DropCellGateHook(statue.Position, statue.Map);
                hasSafeLanding = hookAllows
                    && AsfrStatueRecoveryFlow.TryFindLandingCell(statue.Position, statue.Map, out landing)
                    && landing.IsValid;
            }

            AsfrTimedRecoveryDecision decision = AsfrTimedRecoveryRules.DecideDueAction(
                now,
                record,
                true,
                true,
                spawnedOnMap,
                hasSafeLanding);
            if (decision == AsfrTimedRecoveryDecision.WaitForSafeLanding)
            {
                SetOutcome(record, "WaitingForSafeLanding");
                return;
            }

            if (decision == AsfrTimedRecoveryDecision.NoLongerValid)
            {
                RemoveRecord(record);
                return;
            }

            if (decision == AsfrTimedRecoveryDecision.RecoverNow)
            {
                TryRecoverDue(record, statue, inner, landing, now);
            }
        }

        private void TryRecoverDue(
            AsfrTimedRecoveryRecord record,
            Thing_AsfrLivingStatue statue,
            Pawn inner,
            IntVec3 landing,
            int now)
        {
            Map map = statue.Map;
            if (map == null || !landing.IsValid)
            {
                SetOutcome(record, "WaitingForSafeLanding");
                return;
            }

            Hediff_AsfrSolidification solid;
            if (!AsfrApi.TryGet(inner, out solid)
                || solid == null
                || !solid.IsFullySealed
                || solid.IsRecovering)
            {
                SetOutcome(record, "HediffNotSealed");
                return;
            }

            int pawnId = record.originalPawnId;
            int priorSuppress = GameComponent_AsfrMigration.SuppressMaterializationForPawnId;
            GameComponent_AsfrMigration.SuppressMaterializationForPawnId = pawnId;
            try
            {
                AsfrRecoveryLease lease;
                AsfrRecoveryLeaseFailure failure;
                string detail;
                if (!AsfrStatueRecoveryFlow.TryAcquireLease(
                        statue,
                        null,
                        landing,
                        map,
                        out lease,
                        out failure,
                        out detail))
                {
                    SetOutcome(record, "Lease:" + failure);
                    return;
                }

                bool completed;
                try
                {
                    completed = solid.CompleteTimedRecovery();
                }
                catch (Exception ex)
                {
                    completed = false;
                    Log.Error("[ASFR] Timed recovery completion threw for " + record.statueUid + ": "
                        + ex.GetType().Name + ": " + ex.Message);
                }

                if (!completed)
                {
                    AsfrStatueRecoveryFlow.RollbackAfterFailedRecoveryStart(lease);
                    SetOutcome(record, "CompleteTimedRecoveryRefused");
                    return;
                }

                record.releaseStarted = true;
                AsfrStatueRecoveryFlow.CompleteHandoffAfterPhysicalSuccess(lease);

                Pawn released = lease.releasedPawn;
                AsfrTradeSettlement.ApplyPendingJoinAfterUnseal(statue, released);
                if (!record.joyGranted)
                {
                    // Mark before invoking the one-shot reward so any repeated callback or
                    // cold read can never grant the same timed recovery twice.
                    record.joyGranted = true;
                    record.joyGrantedTick = now;
                    try
                    {
                        AsfrTimedRecoveryTestHooks.PreRewardHook?.Invoke(statue, record);
                        Need_Joy joy = released != null && released.needs != null
                            ? released.needs.joy
                            : null;
                        if (joy != null)
                        {
                            float before = joy.CurLevel;
                            float next = AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(
                                before,
                                joy.MaxLevel);
                            if (!float.IsNaN(next) && !float.IsInfinity(next))
                            {
                                // R7 v2: actual value min(max, old + 0.50), not
                                // GainJoy's tolerance-multiplied base increase.
                                // Direct assignment leaves tolerances (boredom)
                                // untouched and adds no Meditative gain event.
                                joy.CurLevel = next;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error("[ASFR] Timed recovery joy grant failed for " + record.statueUid + ": "
                            + ex.GetType().Name + ": " + ex.Message);
                    }
                }

                if (statue != null && !statue.Destroyed && !statue.HasInnerPawn)
                {
                    statue.Destroy(DestroyMode.Vanish);
                }

                record.lastOutcome = "Completed";
                RemoveRecord(record);
                if (released != null)
                {
                    Messages.Message(
                        MindExpansionText.T(
                            AsfrRingRules.MessageRecovered,
                            released.LabelShort ?? record.statueUid),
                        released,
                        MessageTypeDefOf.PositiveEvent,
                        false);
                }
            }
            finally
            {
                GameComponent_AsfrMigration.SuppressMaterializationForPawnId = priorSuppress;
            }
        }

        public override void StartedNewGame()
        {
            base.StartedNewGame();
            if (records == null)
            {
                records = new List<AsfrTimedRecoveryRecord>();
            }
            else
            {
                records.Clear();
            }

            AsfrTimedRecoveryTestHooks.ResetHooks();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref records, "MEASFR_TimedRecoveryRecords", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (records == null)
                {
                    records = new List<AsfrTimedRecoveryRecord>();
                }

                for (int i = records.Count - 1; i >= 0; i--)
                {
                    if (!AsfrTimedRecoveryRules.IsWellFormed(records[i]))
                    {
                        records.RemoveAt(i);
                    }
                }
            }
        }
    }
}
