using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Durable, idempotent post-death reclamation ledger. The leader is linear and bounded:
    ///   DeathCommitting --(verified dead)--> DeathCommitted --(output delta verified)-->
    ///   OutputPlaced --(confirm)--> Completed.
    /// A persisted DeathCommitting whose original is still alive is ALWAYS aborted; a
    /// persisted DeathCommitted/OutputPlaced only fills whatever is still missing and never
    /// calls Kill again, never revives and never respawns output that the map delta proves.
    /// </summary>
    public class GameComponent_AsfrReclamation : GameComponent
    {
        private const int MaxRecords = 128;

        private List<AsfrReclamationRecord> records = new List<AsfrReclamationRecord>();

        public GameComponent_AsfrReclamation(Game game)
            : base()
        {
            if (records == null)
            {
                records = new List<AsfrReclamationRecord>();
            }
        }

        public static GameComponent_AsfrReclamation Current
        {
            get
            {
                return Verse.Current.Game != null
                    ? Verse.Current.Game.GetComponent<GameComponent_AsfrReclamation>()
                    : null;
            }
        }

        public IReadOnlyList<AsfrReclamationRecord> Records
        {
            get
            {
                if (records == null)
                {
                    records = new List<AsfrReclamationRecord>();
                }

                return records;
            }
        }

        public AsfrReclamationRecord FindByOrderId(string orderId)
        {
            if (records == null || string.IsNullOrEmpty(orderId))
            {
                return null;
            }

            for (int i = 0; i < records.Count; i++)
            {
                AsfrReclamationRecord record = records[i];
                if (record != null
                    && record.order != null
                    && string.Equals(record.order.orderId, orderId, StringComparison.Ordinal))
                {
                    return record;
                }
            }

            return null;
        }

        public void RegisterRecord(AsfrReclamationRecord record)
        {
            if (record == null)
            {
                return;
            }

            if (records == null)
            {
                records = new List<AsfrReclamationRecord>();
            }

            if (FindByOrderId(record.order != null ? record.order.orderId : null) == null)
            {
                records.Add(record);
            }
        }

        public void AbortRecord(AsfrReclamationRecord record, string outcome)
        {
            if (record == null)
            {
                return;
            }

            record.phase = AsfrReclamationPhase.Aborted;
            record.originalPawn = null;
            record.lastOutcome = outcome ?? string.Empty;
            record.completedTick = AsfrSolidificationRules.CurrentTick;
        }

        /// <summary>
        /// Called by the job driver's single settle toil when the order has no record yet.
        /// Any failure before the original is verified dead aborts this record and leaves
        /// the original alive with no output. From the moment death is verified all further
        /// work is idempotent and is also retried by GameComponentTick.
        /// </summary>
        public void BeginDeathCommit(
            AsfrReclamationRecord record,
            Pawn worker,
            Thing_AsfrLivingStatue statue)
        {
            if (record == null || record.order == null || record.phase != AsfrReclamationPhase.DeathCommitting)
            {
                return;
            }

            Pawn victim = statue != null ? statue.InnerPawn : null;
            if (statue == null
                || victim == null
                || victim.Dead
                || victim.Destroyed
                || victim.thingIDNumber != record.order.originalPawnId
                || statue.OriginalPawnId != record.order.originalPawnId)
            {
                AbortRecord(record, "InvalidVictim");
                AsfrReclamationMessages.NotifyRejected(
                    record.order.originalPawnNameSnapshot,
                    AsfrReclamationReasons.MissingInner);
                return;
            }

            AsfrTimedRecoveryRecord activeTimer =
                GameComponent_AsfrTimedRecovery.FindRecordStatic(statue);
            if (AsfrTimedRecoveryRules.EvaluateReclamationGate(
                    AsfrSolidificationRules.CurrentTick,
                    activeTimer,
                    false) == AsfrReclamationExpiryGate.RefuseDueBeforeCommit)
            {
                AbortRecord(record, "TimedRecoveryDue");
                AsfrReclamationMessages.NotifyRejected(
                    record.order.originalPawnNameSnapshot,
                    AsfrReclamationReasons.TimedRecoveryDue);
                return;
            }

            record.originalPawn = victim;

            try
            {
                AsfrReclamationTestHooks.PreDeathHook?.Invoke(record, statue, victim);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Reclamation pre-death gate threw; aborting with original alive: "
                    + ex.GetType().Name + ": " + ex.Message);
                AbortRecord(record, "PreDeathHook:" + ex.GetType().Name);
                AsfrReclamationMessages.NotifyRejected(
                    record.order.originalPawnNameSnapshot,
                    AsfrReclamationReasons.WorkInterrupted);
                return;
            }

            Map map = statue.Map;
            IntVec3 dropCell;
            ThingDef corpseDef = victim.RaceProps != null ? victim.RaceProps.corpseDef : null;
            if (map == null
                || !AsfrReclamationRules.TryFindDeathDropCell(map, statue.Position, worker, corpseDef, out dropCell))
            {
                AbortRecord(record, "NoDropCell");
                AsfrReclamationMessages.NotifyRejected(
                    record.order.originalPawnNameSnapshot,
                    AsfrReclamationReasons.NoDropCell);
                return;
            }

            Pawn released = null;
            Building_AsfrDisplayStand previousStand = null;
            bool releasedOk = false;
            try
            {
                releasedOk = statue.TryReleasePawn(dropCell, map, out released, out previousStand);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Reclamation release threw: " + ex.GetType().Name + ": " + ex.Message);
            }

            if (!releasedOk
                || released == null
                || released != victim
                || !released.Spawned
                || released.Map != map)
            {
                if (!statue.HasInnerPawn && victim != null && !victim.Dead && victim.Spawned)
                {
                    try
                    {
                        statue.TryReabsorbAfterFailedUnseal(victim, previousStand);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("[ASFR] Reclamation reabsorb after release failure threw: "
                            + ex.GetType().Name + ": " + ex.Message);
                    }
                }

                AbortRecord(record, "ReleaseFailed");
                AsfrReclamationMessages.NotifyRejected(
                    record.order.originalPawnNameSnapshot,
                    AsfrReclamationReasons.ReleaseFailed);
                return;
            }

            // Vanilla death path: Pawn.Kill -> DoKillSideEffects / PreDeathPawnModifications /
            // DropBeforeDying / SetDead -> Corpse creation -> tale, battle log, relations and
            // TryGiveThoughts. We never set Dead directly and never add mood thoughts by hand.
            try
            {
                DamageInfo dinfo = AsfrReclamationRules.CreateDeathDamageInfo(victim, worker, record.order.kind);
                using (AsfrReclamationAudioScope.Enter(victim))
                {
                    victim.Kill(new DamageInfo?(dinfo), null);
                }
            }
            catch (Exception ex)
            {
                // Pawn.Kill also catches and logs internally; this is only for an unexpected
                // escape. The real Dead flag below is the sole authority for commit vs rollback.
                Log.Error("[ASFR] Reclamation vanilla kill threw: " + ex.GetType().Name + ": " + ex.Message);
            }

            if (victim.Dead)
            {
                record.phase = AsfrReclamationPhase.DeathCommitted;
                record.deathTick = AsfrSolidificationRules.CurrentTick;
                record.lastOutcome = string.Empty;
                GameComponent_AsfrTimedRecovery timed = GameComponent_AsfrTimedRecovery.Current;
                if (timed != null)
                {
                    timed.CancelAfterDeath(statue);
                }

                TryComplete(record);
                return;
            }

            // Death was not committed. Put the SAME living pawn back into the SAME statue if
            // possible; there is no output and the record can never be resumed into a kill.
            try
            {
                if (victim.health != null)
                {
                    // Pawn.Kill sets this at entry and normally clears it at the end. An
                    // injected/vanilla internal exception before SetDead could leave it set;
                    // clear it so the alive rollback is a normal fully sealed pawn again.
                    victim.health.isBeingKilled = false;
                }
            }
            catch (Exception)
            {
            }

            bool restored = false;
            try
            {
                restored = statue.TryReabsorbAfterFailedUnseal(victim, previousStand);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Reclamation reabsorb after non-death threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }

            AbortRecord(record, restored ? "DeathNotCommitted" : "DeathNotCommittedReabsorbFailed");
            AsfrReclamationMessages.NotifyRejected(
                record.order.originalPawnNameSnapshot,
                AsfrReclamationReasons.DeathNotCommitted);
        }

        /// <summary>Resume hook used by the job's settle toil when a record already exists.</summary>
        public void ResumeRecord(AsfrReclamationRecord record)
        {
            if (record == null
                || record.phase == AsfrReclamationPhase.Completed
                || record.phase == AsfrReclamationPhase.Aborted)
            {
                return;
            }

            if (record.phase == AsfrReclamationPhase.DeathCommitting)
            {
                bool alreadyDead = record.originalPawn != null && record.originalPawn.Dead;
                AsfrTimedRecoveryRecord timer =
                    GameComponent_AsfrTimedRecovery.FindRecordForOrderStatic(record.order);
                if (AsfrTimedRecoveryRules.EvaluateReclamationGate(
                        AsfrSolidificationRules.CurrentTick,
                        timer,
                        alreadyDead) == AsfrReclamationExpiryGate.RefuseDueBeforeCommit)
                {
                    AbortRecord(record, "TimedRecoveryDue");
                    return;
                }

                ResolveUncertainDeath(record);
            }

            if (record.phase == AsfrReclamationPhase.DeathCommitted
                || record.phase == AsfrReclamationPhase.OutputPlaced)
            {
                TryComplete(record);
            }
        }

        /// <summary>
        /// A persisted DeathCommitting without proof of death NEVER kills. If a live pawn is
        /// still around it is restored to its statue when possible and the record is aborted.
        /// </summary>
        private void ResolveUncertainDeath(AsfrReclamationRecord record)
        {
            if (record == null || record.phase != AsfrReclamationPhase.DeathCommitting)
            {
                return;
            }

            Pawn pawn = record.originalPawn;
            if (pawn != null && pawn.Dead)
            {
                record.phase = AsfrReclamationPhase.DeathCommitted;
                if (record.deathTick < 0)
                {
                    record.deathTick = AsfrSolidificationRules.CurrentTick;
                }

                record.lastOutcome = string.Empty;
                return;
            }

            if (pawn != null && !pawn.Dead && pawn.Spawned && pawn.Map != null)
            {
                try
                {
                    Thing_AsfrLivingStatue statue = FindStatueOnMap(pawn.Map, record.order);
                    if (statue != null && !statue.HasInnerPawn)
                    {
                        statue.TryReabsorbAfterFailedUnseal(pawn, null);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Reclamation uncertain-commit restore threw: "
                        + ex.GetType().Name + ": " + ex.Message);
                }
            }

            AbortRecord(
                record,
                pawn == null ? "DeathUnprovable" : (pawn.Dead ? "Unexpected" : "DeathNotCommittedOnResume"));
        }

        public bool TryComplete(AsfrReclamationRecord record)
        {
            if (record == null
                || record.order == null
                || record.phase == AsfrReclamationPhase.Completed)
            {
                return record != null && record.phase == AsfrReclamationPhase.Completed;
            }

            if (record.phase == AsfrReclamationPhase.Aborted || record.phase == AsfrReclamationPhase.None)
            {
                return false;
            }

            if (record.phase == AsfrReclamationPhase.DeathCommitting)
            {
                bool alreadyDead = record.originalPawn != null && record.originalPawn.Dead;
                AsfrTimedRecoveryRecord timer =
                    GameComponent_AsfrTimedRecovery.FindRecordForOrderStatic(record.order);
                if (AsfrTimedRecoveryRules.EvaluateReclamationGate(
                        AsfrSolidificationRules.CurrentTick,
                        timer,
                        alreadyDead) == AsfrReclamationExpiryGate.RefuseDueBeforeCommit)
                {
                    // Exactly the uncommitted gate: observe the live/dead status first,
                    // then refuse only a still-live victim. Proven death falls through
                    // to the existing ResolveUncertainDeath/TryComplete output path.
                    AbortRecord(record, "TimedRecoveryDue");
                    return false;
                }

                ResolveUncertainDeath(record);
                if (record.phase != AsfrReclamationPhase.DeathCommitted)
                {
                    return false;
                }
            }

            if (record.phase != AsfrReclamationPhase.DeathCommitted
                && record.phase != AsfrReclamationPhase.OutputPlaced)
            {
                return false;
            }

            try
            {
                Map map = FindMap(record.order.mapUniqueId);
                if (map == null)
                {
                    SetOutcome(record, "MapUnavailable");
                    return false;
                }

                if (!record.postDeathHookDone)
                {
                    AsfrReclamationTestHooks.PostDeathPreOutputHook?.Invoke(record);
                    record.postDeathHookDone = true;
                }

                if (!record.shellConsumed || !record.corpseConsumed)
                {
                    ConsumeDeathRemains(record, map);
                }

                if (record.phase == AsfrReclamationPhase.DeathCommitted)
                {
                    PlaceOutputIfNeeded(record, map);
                }

                if (record.phase == AsfrReclamationPhase.OutputPlaced)
                {
                    if (!record.postOutputHookDone)
                    {
                        AsfrReclamationTestHooks.PostOutputPreConfirmHook?.Invoke(record);
                        record.postOutputHookDone = true;
                    }

                    record.phase = AsfrReclamationPhase.Completed;
                    record.completedTick = AsfrSolidificationRules.CurrentTick;
                    record.lastOutcome = "Completed";
                    record.originalPawn = null;
                    AsfrReclamationMessages.NotifySuccess(record);
                    return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                SetOutcome(record, "Pending:" + ex.GetType().Name);
                return false;
            }
        }

        private static Map FindMap(int uniqueId)
        {
            if (Find.Maps == null || uniqueId < 0)
            {
                return null;
            }

            for (int i = 0; i < Find.Maps.Count; i++)
            {
                Map map = Find.Maps[i];
                if (map != null && map.uniqueID == uniqueId)
                {
                    return map;
                }
            }

            return null;
        }

        private static Thing_AsfrLivingStatue FindStatueOnMap(Map map, AsfrReclamationOrder order)
        {
            if (map == null || order == null)
            {
                return null;
            }

            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(map);
            for (int i = 0; i < statues.Count; i++)
            {
                Thing_AsfrLivingStatue statue = statues[i];
                if (statue != null
                    && !statue.Destroyed
                    && statue.thingIDNumber == order.statueThingId
                    && order.MatchesStatue(statue))
                {
                    return statue;
                }
            }

            ThingDef statueDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.LivingStatueDefName);
            if (statueDef != null && map.listerThings != null)
            {
                List<Thing> things = map.listerThings.ThingsOfDef(statueDef);
                if (things != null)
                {
                    for (int i = 0; i < things.Count; i++)
                    {
                        Thing_AsfrLivingStatue statue = things[i] as Thing_AsfrLivingStatue;
                        if (statue != null
                            && !statue.Destroyed
                            && statue.thingIDNumber == order.statueThingId
                            && order.MatchesStatue(statue))
                        {
                            return statue;
                        }
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Consumes ONLY the empty statue shell and the corresponding corpse produced by the
        /// vanilla death above. The dead Pawn itself is kept in WorldPawns (KeepForever), so
        /// death records and other Pawns' references remain resolvable, while no resurrectable
        /// corpse and no re-processable statue shell is left behind.
        /// </summary>
        private static void ConsumeDeathRemains(AsfrReclamationRecord record, Map map)
        {
            if (!record.shellConsumed)
            {
                Thing_AsfrLivingStatue shell = FindStatueOnMap(map, record.order);
                if (shell != null)
                {
                    if (shell.HasInnerPawn)
                    {
                        throw new InvalidOperationException(
                            "Reclamation shell still holds a pawn; refusing to consume it.");
                    }

                    shell.Destroy(DestroyMode.Vanish);
                }

                record.shellConsumed = true;
            }

            if (!record.corpseConsumed)
            {
                Pawn victim = record.originalPawn;
                Corpse corpse = victim != null ? (victim.ParentHolder as Corpse) : null;
                if (corpse == null && map != null && map.listerThings != null && record.order != null)
                {
                    List<Thing> corpses = map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse);
                    if (corpses != null)
                    {
                        for (int i = 0; i < corpses.Count; i++)
                        {
                            Corpse cand = corpses[i] as Corpse;
                            if (cand != null
                                && !cand.Destroyed
                                && cand.InnerPawn != null
                                && cand.InnerPawn.thingIDNumber == record.order.originalPawnId)
                            {
                                corpse = cand;
                                if (victim == null)
                                {
                                    victim = cand.InnerPawn;
                                }
                                break;
                            }
                        }
                    }
                }

                if (corpse != null && !corpse.Destroyed)
                {
                    corpse.Destroy(DestroyMode.Vanish);
                }

                if (victim != null
                    && !victim.Destroyed
                    && Find.WorldPawns != null
                    && !Find.WorldPawns.Contains(victim))
                {
                    Find.WorldPawns.PassToWorld(victim, PawnDiscardDecideMode.KeepForever);
                }

                record.corpseConsumed = true;
                record.originalPawn = null;
            }
        }

        private static void ClearPendingOutput(AsfrReclamationRecord record)
        {
            record.pendingOutputThingId = -1;
            record.pendingOutputCount = 0;
            record.pendingOutputTargetId = -1;
            record.pendingOutputTargetBefore = -1;
        }

        private static Thing FindSpawnedThingById(Map map, ThingDef def, int thingId)
        {
            if (map == null || def == null || map.listerThings == null || thingId < 0)
            {
                return null;
            }

            List<Thing> things = map.listerThings.ThingsOfDef(def);
            if (things == null)
            {
                return null;
            }

            for (int i = 0; i < things.Count; i++)
            {
                Thing thing = things[i];
                if (thing != null
                    && thing.thingIDNumber == thingId
                    && thing.def == def
                    && !thing.Destroyed
                    && thing.Spawned
                    && thing.Map == map)
                {
                    return thing;
                }
            }

            return null;
        }

        private bool IsPendingOutputTargetForOther(AsfrReclamationRecord record, int thingId)
        {
            if (records == null)
            {
                return false;
            }

            for (int i = 0; i < records.Count; i++)
            {
                AsfrReclamationRecord other = records[i];
                if (other == null
                    || ReferenceEquals(other, record)
                    || other.phase == AsfrReclamationPhase.Completed
                    || other.phase == AsfrReclamationPhase.Aborted)
                {
                    continue;
                }

                if (other.pendingOutputThingId > 0
                    && other.pendingOutputCount > 0
                    && other.pendingOutputTargetId == thingId)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Due-tick priority hook called by GameComponent_AsfrTimedRecovery before any
        /// release. It aborts only still-live DeathCommitting records and stops in-progress
        /// reclamation jobs (which have not persisted a record yet). Already-dead /
        /// DeathCommitted obligations are never aborted here: their original output may
        /// still be completed by the ordinary idempotent TryComplete path.
        /// </summary>
        public void CancelUncommittedForTimedRecovery(Thing_AsfrLivingStatue statue)
        {
            if (statue == null)
            {
                return;
            }

            string uid = statue.StatueUid ?? string.Empty;
            int statueThingId = statue.thingIDNumber;
            if (records != null)
            {
                for (int i = 0; i < records.Count; i++)
                {
                    AsfrReclamationRecord record = records[i];
                    if (record == null
                        || record.order == null
                        || record.phase != AsfrReclamationPhase.DeathCommitting)
                    {
                        continue;
                    }

                    bool matches = string.Equals(record.order.statueUid, uid, StringComparison.Ordinal)
                        || record.order.statueThingId == statueThingId;
                    if (!matches)
                    {
                        continue;
                    }

                    bool alreadyDead = record.originalPawn != null && record.originalPawn.Dead;
                    if (!alreadyDead)
                    {
                        AbortRecord(record, "TimedRecoveryDue");
                    }
                }
            }

            if (Find.Maps == null)
            {
                return;
            }

            List<Pawn> snapshot = new List<Pawn>();
            for (int m = 0; m < Find.Maps.Count; m++)
            {
                Map map = Find.Maps[m];
                if (map == null || map.mapPawns == null)
                {
                    continue;
                }

                IReadOnlyList<Pawn> spawned = map.mapPawns.AllPawnsSpawned;
                for (int p = 0; p < spawned.Count; p++)
                {
                    Pawn pawn = spawned[p];
                    if (pawn == null
                        || pawn.jobs == null
                        || pawn.CurJob == null
                        || pawn.CurJob.def == null
                        || !string.Equals(
                            pawn.CurJob.def.defName,
                            AsfrSolidificationRules.ReclaimStatueJobDefName,
                            StringComparison.Ordinal)
                        || !ReferenceEquals(pawn.CurJob.targetA.Thing, statue))
                    {
                        continue;
                    }

                    snapshot.Add(pawn);
                }
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                Pawn pawn = snapshot[i];
                if (pawn == null || pawn.jobs == null || pawn.CurJob == null)
                {
                    continue;
                }

                try
                {
                    JobDriver_ReclaimStatue.ClearPendingOrder(pawn.CurJob);
                    pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                }
                catch (Exception ex)
                {
                    Log.Warning("[ASFR] Stopping uncommitted reclamation for timed recovery failed: "
                        + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Resolves the single in-flight delivery receipt by exact Thing ID. A merge receipt
        /// checks only its target stack's count relative to the persisted before-count; a
        /// new-stack receipt checks only the Thing ID created for this record. This never
        /// uses a map-wide count of the material and therefore cannot credit another
        /// reclamation's steel/gold to this record.
        /// </summary>
        private static void ResolvePendingOutput(
            AsfrReclamationRecord record,
            Map map,
            ThingDef stuffDef)
        {
            if (record.pendingOutputThingId <= 0 || record.pendingOutputCount <= 0)
            {
                ClearPendingOutput(record);
                return;
            }

            int added = 0;
            if (record.pendingOutputTargetId >= 0)
            {
                Thing target = FindSpawnedThingById(map, stuffDef, record.pendingOutputTargetId);
                if (target != null)
                {
                    int diff = target.stackCount - record.pendingOutputTargetBefore;
                    if (diff > 0)
                    {
                        added = Math.Min(diff, record.pendingOutputCount);
                    }

                    record.outputThingId = target.thingIDNumber;
                }
            }
            else
            {
                Thing spawned = FindSpawnedThingById(map, stuffDef, record.pendingOutputThingId);
                if (spawned != null)
                {
                    added = Math.Min(spawned.stackCount, record.pendingOutputCount);
                    record.outputThingId = spawned.thingIDNumber;
                }
            }

            if (added > 0)
            {
                record.outputDeliveredCount += added;
            }

            ClearPendingOutput(record);
        }

        /// <summary>
        /// Controlled own-output delivery. Every chunk records an exact receipt (new stack
        /// Thing ID, or an existing merge target Thing ID + its stackCount before the merge)
        /// before mutating anything. A resume resolves that exact receipt and only delivers
        /// the still-missing count. Size is always the record's own order.outputCount.
        /// </summary>
        private void PlaceOutputIfNeeded(AsfrReclamationRecord record, Map map)
        {
            AsfrReclamationMaterialSpec spec;
            if (!AsfrReclamationRules.TryGetSpecForPair(
                    record.order.materialDefName,
                    record.order.stuffDefName,
                    out spec))
            {
                SetOutcome(record, "InvalidOutputSpec");
                return;
            }

            ThingDef stuffDef = DefDatabase<ThingDef>.GetNamedSilentFail(spec.StuffDefName);
            if (stuffDef == null || !stuffDef.IsStuff)
            {
                SetOutcome(record, "MissingOutputDef");
                return;
            }

            int amount = record.order.outputCount;
            if (!AsfrReclamationRules.IsValidReclamationOutput(
                    record.order.craftingSkill,
                    record.order.targetKind,
                    record.order.formulaVersion,
                    record.order.targetBodySizeSnapshot,
                    amount))
            {
                SetOutcome(record, "InvalidOutputAmount");
                return;
            }

            if (record.outputDeliveredCount < 0)
            {
                record.outputDeliveredCount = 0;
            }

            if (record.pendingOutputThingId > 0 && record.pendingOutputCount > 0)
            {
                ResolvePendingOutput(record, map, stuffDef);
            }
            else if (record.pendingOutputThingId > 0 || record.pendingOutputCount != 0)
            {
                ClearPendingOutput(record);
            }

            int guard = 0;
            while (record.outputDeliveredCount < amount && guard++ < 32)
            {
                int remaining = amount - record.outputDeliveredCount;
                Thing mergeTarget;
                IntVec3 spawnCell;
                int chunk;
                if (!AsfrReclamationRules.TryChooseOutputPlacement(
                        spec,
                        remaining,
                        map,
                        record.order.workCell,
                        delegate(int thingId)
                        {
                            return thingId == record.blockedOutputTargetId
                                || IsPendingOutputTargetForOther(record, thingId);
                        },
                        out mergeTarget,
                        out spawnCell,
                        out chunk))
                {
                    break;
                }

                if (chunk <= 0)
                {
                    break;
                }

                if (mergeTarget != null)
                {
                    Thing newStack = ThingMaker.MakeThing(stuffDef, null);
                    newStack.stackCount = chunk;
                    record.pendingOutputThingId = newStack.thingIDNumber;
                    record.pendingOutputCount = chunk;
                    record.pendingOutputTargetId = mergeTarget.thingIDNumber;
                    record.pendingOutputTargetBefore = mergeTarget.stackCount;

                    bool absorbed;
                    try
                    {
                        absorbed = mergeTarget.TryAbsorbStack(newStack, true);
                    }
                    catch (Exception ex)
                    {
                        // The receipt stays in-flight; the next tick verifies the exact
                        // target stack before deciding how much was actually absorbed.
                        SetOutcome(record, "OutputMergeThrew:" + ex.GetType().Name);
                        return;
                    }

                    if (!absorbed)
                    {
                        // CanStackWith refused this target (e.g. a relic/modded stack that
                        // runs no absorption at all). Do not retry the same target forever.
                        if (!newStack.Destroyed && !newStack.Spawned && newStack.holdingOwner == null)
                        {
                            try
                            {
                                newStack.Destroy(DestroyMode.Vanish);
                            }
                            catch (Exception)
                            {
                            }
                        }

                        ClearPendingOutput(record);
                        record.blockedOutputTargetId = mergeTarget.thingIDNumber;
                        SetOutcome(record, "OutputMergeRefused");
                        continue;
                    }

                    record.outputThingId = mergeTarget.thingIDNumber;
                    // Test breakpoint: throwing here leaves the exact merge receipt to be
                    // resolved on the next tick/reload without absorbing the chunk again.
                    AsfrReclamationTestHooks.PostOutputPlacementAttemptHook?.Invoke(record, mergeTarget);
                    record.outputDeliveredCount += chunk;
                    ClearPendingOutput(record);
                    continue;
                }

                if (spawnCell.IsValid)
                {
                    Thing stack = ThingMaker.MakeThing(stuffDef, null);
                    stack.stackCount = chunk;
                    record.pendingOutputThingId = stack.thingIDNumber;
                    record.pendingOutputCount = chunk;
                    record.pendingOutputTargetId = -1;
                    record.pendingOutputTargetBefore = -1;

                    Thing spawned;
                    try
                    {
                        spawned = GenSpawn.Spawn(
                            stack,
                            spawnCell,
                            map,
                            Rot4.North,
                            WipeMode.Vanish,
                            false,
                            false);
                    }
                    catch (Exception ex)
                    {
                        // Leave the receipt: if the stack did spawn before the exception, the
                        // pending Thing ID finds it; otherwise the next tick retries safely.
                        SetOutcome(record, "OutputSpawnThrew:" + ex.GetType().Name);
                        return;
                    }

                    if (spawned == null || spawned != stack || !spawned.Spawned || spawned.Map != map)
                    {
                        if (stack != null && !stack.Destroyed && !stack.Spawned && stack.holdingOwner == null)
                        {
                            try
                            {
                                stack.Destroy(DestroyMode.Vanish);
                            }
                            catch (Exception)
                            {
                            }
                        }

                        ClearPendingOutput(record);
                        SetOutcome(record, "OutputSpawnFailed");
                        return;
                    }

                    record.outputThingId = stack.thingIDNumber;
                    // Test breakpoint: throwing here leaves the pending Thing ID, which the
                    // next tick resolves to this exact spawned stack.
                    AsfrReclamationTestHooks.PostOutputPlacementAttemptHook?.Invoke(record, spawned);
                    record.outputDeliveredCount += chunk;
                    ClearPendingOutput(record);
                    continue;
                }

                break;
            }

            if (record.outputDeliveredCount >= amount)
            {
                record.outputPlacedTick = AsfrSolidificationRules.CurrentTick;
                record.phase = AsfrReclamationPhase.OutputPlaced;
                record.lastOutcome = string.Empty;
            }
            else
            {
                SetOutcome(
                    record,
                    "OutputPending:delivered=" + record.outputDeliveredCount + "/" + amount);
            }
        }

        private static void SetOutcome(AsfrReclamationRecord record, string outcome)
        {
            string next = outcome ?? string.Empty;
            if (string.Equals(record.lastOutcome, next, StringComparison.Ordinal))
            {
                return;
            }

            record.lastOutcome = next;
            Log.Warning("[ASFR] Reclamation deferred for order " + record.order.orderId + ": " + next);
        }

        public override void GameComponentTick()
        {
            base.GameComponentTick();
            if (Scribe.mode != LoadSaveMode.Inactive || records == null || records.Count == 0)
            {
                return;
            }

            for (int i = 0; i < records.Count; i++)
            {
                AsfrReclamationRecord record = records[i];
                if (record == null
                    || record.order == null
                    || record.phase == AsfrReclamationPhase.Completed
                    || record.phase == AsfrReclamationPhase.Aborted
                    || record.phase == AsfrReclamationPhase.None)
                {
                    continue;
                }

                try
                {
                    if (record.phase == AsfrReclamationPhase.DeathCommitting)
                    {
                        ResolveUncertainDeath(record);
                    }

                    if (record.phase == AsfrReclamationPhase.DeathCommitted
                        || record.phase == AsfrReclamationPhase.OutputPlaced)
                    {
                        TryComplete(record);
                    }
                }
                catch (Exception ex)
                {
                    SetOutcome(record, "TickFailure:" + ex.GetType().Name);
                }
            }

            PruneOldRecords();
        }

        private void PruneOldRecords()
        {
            if (records.Count <= MaxRecords)
            {
                return;
            }

            int toRemove = records.Count - MaxRecords;
            for (int i = 0; i < records.Count && toRemove > 0;)
            {
                AsfrReclamationRecord record = records[i];
                if (record == null
                    || record.phase == AsfrReclamationPhase.Completed
                    || record.phase == AsfrReclamationPhase.Aborted)
                {
                    records.RemoveAt(i);
                    toRemove--;
                }
                else
                {
                    i++;
                }
            }
        }

        public override void StartedNewGame()
        {
            base.StartedNewGame();
            if (records == null)
            {
                records = new List<AsfrReclamationRecord>();
            }
            else
            {
                records.Clear();
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref records, "MEASFR_ReclamationRecords", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (records == null)
                {
                    records = new List<AsfrReclamationRecord>();
                }

                for (int i = records.Count - 1; i >= 0; i--)
                {
                    if (records[i] == null || records[i].order == null)
                    {
                        records.RemoveAt(i);
                    }
                }
            }
        }
    }
}
