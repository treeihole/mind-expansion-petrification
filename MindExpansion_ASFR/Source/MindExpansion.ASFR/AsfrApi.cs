using System;
using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// The only public apply/read/remove entry points for ASFR solidification.
    /// Natural sources and developer actions both go through this class.
    /// Formal writes through the five-argument Apply (or a newly created hediff)
    /// evaluate the seal transition synchronously. Direct third-party writes to
    /// Hediff.Severity are observed no later than the next Hediff.TickInterval;
    /// live restrictions and the current monologue already read Severity.
    /// </summary>
    public static class AsfrApi
    {
        public static bool Apply(Pawn pawn, string materialDefName, float severity)
        {
            return Apply(
                pawn,
                materialDefName,
                severity,
                AsfrSolidificationRules.SourceOtherKey,
                false);
        }

        public static bool Apply(
            Pawn pawn,
            string materialDefName,
            float severity,
            string sourceKey,
            bool overwriteExisting)
        {
            return Apply(pawn, materialDefName, severity, sourceKey, overwriteExisting, null);
        }

        public static bool Apply(
            Pawn pawn,
            string materialDefName,
            float severity,
            string sourceKey,
            bool overwriteExisting,
            Pawn sourceActor)
        {
            return ApplyCore(
                pawn,
                materialDefName,
                severity,
                sourceKey,
                overwriteExisting,
                sourceActor,
                false);
        }

        /// <summary>
        /// Internal ring staging overload of Apply. With deferSealCommit=true the same
        /// Apply implementation validates/creates the Hediff and calls InitializeNew,
        /// but leaves history Increment, the post-add state notification, mental feedback,
        /// seal notification and any materialization request for the explicit commit.
        /// Existing public Apply overloads always pass false and keep their old behavior.
        /// </summary>
        internal static bool Apply(
            Pawn pawn,
            string materialDefName,
            float severity,
            string sourceKey,
            bool overwriteExisting,
            Pawn sourceActor,
            bool deferSealCommit)
        {
            return ApplyCore(
                pawn,
                materialDefName,
                severity,
                sourceKey,
                overwriteExisting,
                sourceActor,
                deferSealCommit);
        }

        private static bool ApplyCore(
            Pawn pawn,
            string materialDefName,
            float severity,
            string sourceKey,
            bool overwriteExisting,
            Pawn sourceActor,
            bool deferSealCommit)
        {
            if (!AsfrAnimalRules.IsSolidificationTarget(pawn)
                || pawn.health == null
                || pawn.health.hediffSet == null)
            {
                return false;
            }

            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(
                AsfrSolidificationRules.HediffDefName);
            if (def == null)
            {
                return false;
            }

            Hediff existing = pawn.health.hediffSet.GetFirstHediffOfDef(def, false);
            Hediff_AsfrSolidification solid = existing as Hediff_AsfrSolidification;
            int now = AsfrSolidificationRules.CurrentTick;

            if (existing != null)
            {
                if (deferSealCommit || !overwriteExisting || solid == null || solid.IsRecovering)
                {
                    return false;
                }

                solid.AdjustExisting(materialDefName, severity, sourceKey, now);
                if (AsfrAnimalRules.IsHumanSubject(pawn))
                {
                    MindExpansionApi.NotifySymptomStateChanged(pawn);
                }
                return true;
            }

            Hediff added = pawn.health.AddHediff(def, null, null, null);
            solid = added as Hediff_AsfrSolidification;
            if (solid == null)
            {
                if (added != null)
                {
                    pawn.health.RemoveHediff(added);
                }

                return false;
            }

            int priorExposureCount = 0;
            RecordDef history = DefDatabase<RecordDef>.GetNamedSilentFail(
                AsfrSolidificationRules.HistoryRecordDefName);
            if (history != null && pawn.records != null)
            {
                priorExposureCount = pawn.records.GetAsInt(history);
                if (priorExposureCount < 0)
                {
                    priorExposureCount = 0;
                }
            }

            bool repeat = priorExposureCount > 0;
            solid.InitializeNew(
                materialDefName,
                severity,
                repeat,
                sourceKey,
                now,
                priorExposureCount,
                deferSealCommit);
            if (!deferSealCommit && history != null && pawn.records != null)
            {
                pawn.records.Increment(history);
            }

            if (sourceActor != null)
            {
                solid.RecordSourceActor(sourceActor);
            }

            if (!deferSealCommit && AsfrAnimalRules.IsHumanSubject(pawn))
            {
                MindExpansionApi.NotifySymptomStateChanged(pawn);
            }
            return true;
        }

        public static bool TryGet(Pawn pawn, out Hediff_AsfrSolidification hediff)
        {
            hediff = null;
            if (!AsfrAnimalRules.IsSolidificationSubject(pawn)
                || pawn.health == null
                || pawn.health.hediffSet == null)
            {
                return false;
            }

            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(
                AsfrSolidificationRules.HediffDefName);
            if (def == null)
            {
                return false;
            }

            Hediff found = pawn.health.hediffSet.GetFirstHediffOfDef(def, false);
            hediff = found as Hediff_AsfrSolidification;
            return hediff != null;
        }

        /// <summary>
        /// Ring-only staged path. It reuses Apply's subject/material/eligibility checks,
        /// hediff construction and InitializeNew, but defers the exposure-record increment,
        /// initial mental feedback, sealing notification and materialization request until
        /// the exact-origin statue placement has succeeded. Removing the staged Hediff on
        /// a pre-placement failure therefore leaves Pawn, gear and all history unchanged.
        /// </summary>
        internal static bool TryStageRingSolidification(
            Pawn pawn,
            string materialDefName,
            out Hediff_AsfrSolidification solid,
            out string reasonKey)
        {
            solid = null;
            reasonKey = null;
            if (pawn == null
                || !AsfrAnimalRules.IsSolidificationTarget(pawn)
                || pawn.health == null
                || pawn.health.hediffSet == null)
            {
                reasonKey = AsfrRingRules.ReasonCannotAct;
                return false;
            }

            if (!AsfrRingRules.IsSupportedMaterial(materialDefName))
            {
                reasonKey = AsfrRingRules.ReasonMaterialInvalid;
                return false;
            }

            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(
                AsfrSolidificationRules.HediffDefName);
            if (def == null)
            {
                reasonKey = AsfrRingRules.ReasonInternalFailure;
                return false;
            }

            Hediff existing = pawn.health.hediffSet.GetFirstHediffOfDef(def, false);
            if (existing != null)
            {
                Hediff_AsfrSolidification existingSolid = existing as Hediff_AsfrSolidification;
                reasonKey = existingSolid != null && existingSolid.IsRecovering
                    ? AsfrRingRules.ReasonRecovering
                    : AsfrRingRules.ReasonAlreadySolidifying;
                return false;
            }

            bool applied;
            int priorStagingGuard = AsfrRingStagingGuard.Enter(pawn.thingIDNumber);
            try
            {
                // Literally reuse Apply via its internal staging overload. No history,
                // mental feedback, seal notification or materialization request occurs
                // until the exact-origin statue placement has succeeded.
                //
                // R7 defect fix: raising the staged severity to 1.0 makes vanilla
                // CheckForStateChange call MakeDowned. During this scoped call only,
                // the MakeDowned prefix skips that transient downing (and its
                // DropAndForbidEverything) so held gear stays with the original Pawn
                // for the explicit materialization + AsfrGearRelease ledger below.
                applied = Apply(
                    pawn,
                    materialDefName,
                    AsfrSolidificationRules.SealedSeverity,
                    AsfrSolidificationRules.SourceRingKey,
                    false,
                    null,
                    deferSealCommit: true);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Staging ring solidification threw: "
                    + ex.GetType().Name + ": " + ex.Message);
                Hediff_AsfrSolidification partial;
                if (TryGet(pawn, out partial))
                {
                    RollbackStagedRingSolidification(pawn, partial);
                }
                reasonKey = AsfrRingRules.ReasonInternalFailure;
                return false;
            }
            finally
            {
                AsfrRingStagingGuard.Exit(priorStagingGuard);
            }

            if (!applied || !TryGet(pawn, out solid))
            {
                if (solid != null)
                {
                    RollbackStagedRingSolidification(pawn, solid);
                    solid = null;
                }
                reasonKey = AsfrRingRules.ReasonInternalFailure;
                return false;
            }

            if (!solid.IsFullySealed)
            {
                RollbackStagedRingSolidification(pawn, solid);
                solid = null;
                reasonKey = AsfrRingRules.ReasonRecovering;
                return false;
            }

            return true;
        }

        internal static void RollbackStagedRingSolidification(
            Pawn pawn,
            Hediff_AsfrSolidification solid)
        {
            if (pawn == null
                || pawn.health == null
                || pawn.health.hediffSet == null
                || solid == null)
            {
                return;
            }

            try
            {
                if (pawn.health.hediffSet.hediffs != null
                    && pawn.health.hediffSet.hediffs.Contains(solid))
                {
                    pawn.health.RemoveHediff(solid);
                }
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Rollback of staged ring solidification threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>
        /// 38-3A staged path for the single-use player steelification lance. It
        /// reuses the shared Apply implementation with its deferred seal commit,
        /// so the target Pawn is not marked through history/mental feedback and
        /// no deferred materialization is queued before the explicit handoff.
        /// The exact caller Pawn is recorded as the source actor; MEASFR_Steel is
        /// written as the final material at full sealed severity.
        /// The narrow MakeDowned staging guard is entered only for this Apply call
        /// and is always restored in finally. The migration suppression flag is
        /// managed by the caller around this staging call only.
        /// </summary>
        internal static bool TryStageSteelificationLanceSolidification(
            Pawn pawn,
            Pawn sourceActor,
            out Hediff_AsfrSolidification solid,
            out string reasonKey)
        {
            solid = null;
            reasonKey = null;
            if (pawn == null
                || !AsfrAnimalRules.IsOrdinaryHumanSolidificationSubject(pawn)
                || pawn.health == null
                || pawn.health.hediffSet == null)
            {
                reasonKey = AsfrSteelificationLanceRules.ReasonInvalidTarget;
                return false;
            }

            if (DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(
                    AsfrSteelificationLanceRules.TargetMaterialDefName) == null)
            {
                reasonKey = AsfrSteelificationLanceRules.ReasonInternalFailure;
                return false;
            }

            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(
                AsfrSolidificationRules.HediffDefName);
            if (def == null)
            {
                reasonKey = AsfrSteelificationLanceRules.ReasonInternalFailure;
                return false;
            }

            Hediff existing = pawn.health.hediffSet.GetFirstHediffOfDef(def, false);
            if (existing != null)
            {
                Hediff_AsfrSolidification existingSolid = existing as Hediff_AsfrSolidification;
                reasonKey = existingSolid != null && existingSolid.IsRecovering
                    ? AsfrSteelificationLanceRules.ReasonRecovering
                    : AsfrSteelificationLanceRules.ReasonAlreadySolidified;
                return false;
            }

            bool applied;
            int priorStagingGuard = AsfrRingStagingGuard.Enter(pawn.thingIDNumber);
            try
            {
                applied = Apply(
                    pawn,
                    AsfrSteelificationLanceRules.TargetMaterialDefName,
                    AsfrSolidificationRules.SealedSeverity,
                    AsfrSolidificationRules.SourceSteelificationLanceKey,
                    false,
                    sourceActor,
                    deferSealCommit: true);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Staging steelification lance solidification threw: "
                    + ex.GetType().Name + ": " + ex.Message);
                Hediff_AsfrSolidification partial;
                if (TryGet(pawn, out partial))
                {
                    RollbackStagedSolidification(pawn, partial);
                }

                reasonKey = AsfrSteelificationLanceRules.ReasonInternalFailure;
                return false;
            }
            finally
            {
                AsfrRingStagingGuard.Exit(priorStagingGuard);
            }

            if (!applied || !TryGet(pawn, out solid))
            {
                if (solid != null)
                {
                    RollbackStagedSolidification(pawn, solid);
                    solid = null;
                }

                reasonKey = AsfrSteelificationLanceRules.ReasonInternalFailure;
                return false;
            }

            if (!solid.IsFullySealed
                || solid.SourceKey != AsfrSolidificationRules.SourceSteelificationLanceKey
                || solid.MaterialDefName != AsfrSteelificationLanceRules.TargetMaterialDefName)
            {
                RollbackStagedSolidification(pawn, solid);
                solid = null;
                reasonKey = AsfrSteelificationLanceRules.ReasonInternalFailure;
                return false;
            }

            return true;
        }

        internal static void RollbackStagedSolidification(
            Pawn pawn,
            Hediff_AsfrSolidification solid)
        {
            if (pawn == null
                || pawn.health == null
                || pawn.health.hediffSet == null
                || solid == null)
            {
                return;
            }

            try
            {
                if (pawn.health.hediffSet.hediffs != null
                    && pawn.health.hediffSet.hediffs.Contains(solid))
                {
                    pawn.health.RemoveHediff(solid);
                }
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Rollback of staged solidification threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>
        /// 38-3A post-materialization commit. Called only after the exact original
        /// target Pawn is the sole InnerPawn of the unique statue. No timer, joy or
        /// entertainment-ring reward is scheduled here.
        /// </summary>
        internal static void CommitSteelificationLanceSolidification(
            Pawn pawn,
            Hediff_AsfrSolidification solid,
            out bool committed,
            out string errorKey)
        {
            committed = false;
            errorKey = null;
            if (pawn == null || solid == null || solid.pawn != pawn || !solid.IsFullySealed)
            {
                errorKey = AsfrSteelificationLanceRules.ReasonInternalFailure;
                return;
            }

            try
            {
                solid.CommitDeferredRingSeal(AsfrSolidificationRules.CurrentTick);
                RecordDef history = DefDatabase<RecordDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.HistoryRecordDefName);
                if (history != null && pawn.records != null)
                {
                    pawn.records.Increment(history);
                }

                if (AsfrAnimalRules.IsHumanSubject(pawn))
                {
                    MindExpansionApi.NotifySymptomStateChanged(pawn);
                }

                committed = true;
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Commit of steelification lance solidification threw: "
                    + ex.GetType().Name + ": " + ex.Message);
                errorKey = AsfrSteelificationLanceRules.ReasonInternalFailure;
            }
        }

        /// <summary>
        /// Ring-only post-materialization commit. At this point exactly one statue holds
        /// the exact original Pawn at the ring centre. The deferred Hediff finalizes its
        /// normal first/repeat feedback and sealed notification, and the exposure record
        /// is incremented once. EnsureSealedState will not enqueue materialization because
        /// the Pawn is already owned by the spawned statue.
        /// </summary>
        internal static void CommitRingSolidification(
            Pawn pawn,
            Hediff_AsfrSolidification solid,
            out bool committed,
            out string errorKey)
        {
            committed = false;
            errorKey = null;
            if (pawn == null || solid == null || solid.pawn != pawn || !solid.IsFullySealed)
            {
                errorKey = AsfrRingRules.ReasonInternalFailure;
                return;
            }

            try
            {
                solid.CommitDeferredRingSeal(AsfrSolidificationRules.CurrentTick);
                RecordDef history = DefDatabase<RecordDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.HistoryRecordDefName);
                if (history != null && pawn.records != null)
                {
                    pawn.records.Increment(history);
                }

                if (AsfrAnimalRules.IsHumanSubject(pawn))
                {
                    MindExpansionApi.NotifySymptomStateChanged(pawn);
                }

                committed = true;
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Commit of ring solidification threw: "
                    + ex.GetType().Name + ": " + ex.Message);
                errorKey = AsfrRingRules.ReasonInternalFailure;
            }
        }

        public static bool Remove(Pawn pawn)
        {
            Hediff_AsfrSolidification hediff;
            if (!TryGet(pawn, out hediff))
            {
                return false;
            }

            pawn.health.RemoveHediff(hediff);
            return true;
        }

        public static bool IsFullySealed(Pawn pawn)
        {
            Hediff_AsfrSolidification hediff;
            return TryGet(pawn, out hediff) && hediff.IsFullySealed;
        }

        public static bool IsRecovering(Pawn pawn)
        {
            Hediff_AsfrSolidification hediff;
            return TryGet(pawn, out hediff) && hediff.IsRecovering;
        }

        public static bool BeginAntidoteRecovery(Pawn pawn)
        {
            Hediff_AsfrSolidification hediff;
            return TryGet(pawn, out hediff) && hediff.BeginAntidoteRecovery();
        }

        public static string PickRandomMaterialDefName()
        {
            return AsfrSolidificationRules.PickRandomMaterialDefName();
        }
    }
}
