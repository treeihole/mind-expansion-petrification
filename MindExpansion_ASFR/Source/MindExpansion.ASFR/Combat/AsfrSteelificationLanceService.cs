using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Non-serialized observation for isolated QA. These fields never influence
    /// gameplay. Reset them explicitly before a test case; a successful cast sets
    /// LastCommitted only after the original Pawn is inside the unique statue.
    /// </summary>
    public static class AsfrSteelificationLanceDiagnostics
    {
        public static int AttemptCount;
        public static int CommittedCount;
        public static int RejectedCount;
        public static bool LastCommitted;
        public static string LastReasonKey = string.Empty;
        public static int LastCasterPawnId = -1;
        public static int LastTargetPawnId = -1;
        public static int LastEquipmentThingId = -1;
        public static int LastStatueThingId = -1;
        public static bool LastRecoveryCustodyFallback;
        public static int LastChargeConsumedCount;

        public static void Reset()
        {
            AttemptCount = 0;
            CommittedCount = 0;
            RejectedCount = 0;
            LastCommitted = false;
            LastReasonKey = string.Empty;
            LastCasterPawnId = -1;
            LastTargetPawnId = -1;
            LastEquipmentThingId = -1;
            LastStatueThingId = -1;
            LastRecoveryCustodyFallback = false;
            LastChargeConsumedCount = 0;
        }
    }

    /// <summary>
    /// Re-entrancy guard for one target Pawn during the synchronous staging +
    /// materialization transaction. Different targets do not block each other.
    /// </summary>
    internal static class AsfrSteelificationLanceCastGuard
    {
        private static readonly HashSet<int> ActiveTargetPawnIds = new HashSet<int>();

        internal static bool TryEnter(int pawnId)
        {
            return ActiveTargetPawnIds.Add(pawnId);
        }

        internal static void Exit(int pawnId)
        {
            ActiveTargetPawnIds.Remove(pawnId);
        }
    }

    /// <summary>
    /// The synchronous 38-3A cast transaction.
    ///
    /// Order:
    ///   1. Re-evaluate the same shared eligibility rules at the end of warm-up.
    ///   2. Suppress only this Pawn's automatic deferred materialization while the
    ///      staged Hediff is added; restore the prior suppression value immediately.
    ///   3. TryMaterializePawn synchronously through the normal materialization path
    ///      (same statue/container/gear ledger as any other fully sealed Pawn).
    ///   4. Only when the exact original Pawn is the sole InnerPawn of one statue is
    ///      the deferred history/feedback/seal commit applied. The caller consumes the
    ///      equipment once after this method returns true.
    ///   5. If no statue holds the Pawn, the staged Hediff is rolled back and false is
    ///      returned; the caller must not consume anything and nothing is queued.
    ///
    /// The existing RecoveryCustody safety net (both placement and drop-back failed)
    /// leaves the exact Pawn inside one persisted statue already. That is the same
    /// unique-owner commit and is finalized here rather than stripped or duplicated.
    /// No ring timer, joy reward or ring pre-scan stripping is involved.
    /// </summary>
    internal static class AsfrSteelificationLanceService
    {
        internal static bool TryExecute(
            Pawn caster,
            Pawn target,
            ThingWithComps equipment,
            out Thing_AsfrLivingStatue statue)
        {
            statue = null;
            AsfrSteelificationLanceDiagnostics.AttemptCount++;
            AsfrSteelificationLanceDiagnostics.LastCommitted = false;
            AsfrSteelificationLanceDiagnostics.LastReasonKey = string.Empty;
            AsfrSteelificationLanceDiagnostics.LastCasterPawnId = caster != null ? caster.thingIDNumber : -1;
            AsfrSteelificationLanceDiagnostics.LastTargetPawnId = target != null ? target.thingIDNumber : -1;
            AsfrSteelificationLanceDiagnostics.LastEquipmentThingId = equipment != null ? equipment.thingIDNumber : -1;
            AsfrSteelificationLanceDiagnostics.LastStatueThingId = -1;
            AsfrSteelificationLanceDiagnostics.LastRecoveryCustodyFallback = false;

            string reasonKey = null;
            if (target == null
                || !AsfrSteelificationLanceRules.TryEvaluateLiveTarget(
                    caster,
                    new LocalTargetInfo(target),
                    out reasonKey))
            {
                return Reject(reasonKey ?? AsfrSteelificationLanceRules.ReasonInvalidTarget);
            }

            if (equipment == null || equipment.Destroyed)
            {
                return Reject(AsfrSteelificationLanceRules.ReasonNoCharge);
            }

            int pawnId = target.thingIDNumber;
            if (!AsfrSteelificationLanceCastGuard.TryEnter(pawnId))
            {
                return Reject(AsfrSteelificationLanceRules.ReasonBusy);
            }

            int priorSuppress = GameComponent_AsfrMigration.SuppressMaterializationForPawnId;
            Hediff_AsfrSolidification solid = null;
            bool staged = false;
            bool committed = false;
            try
            {
                // Suppression covers ONLY the deferred staging call. It must be
                // restored before the explicit TryMaterializePawn below, otherwise
                // its own guard would reject our legitimate explicit handoff.
                GameComponent_AsfrMigration.SuppressMaterializationForPawnId = pawnId;
                try
                {
                    staged = AsfrApi.TryStageSteelificationLanceSolidification(
                        target,
                        caster,
                        out solid,
                        out reasonKey);
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Steelification lance staging threw for "
                        + (target.LabelShort ?? "?") + ": "
                        + ex.GetType().Name + ": " + ex.Message);
                    reasonKey = AsfrSteelificationLanceRules.ReasonInternalFailure;
                }
                finally
                {
                    GameComponent_AsfrMigration.SuppressMaterializationForPawnId = priorSuppress;
                }

                if (!staged || solid == null)
                {
                    return Reject(reasonKey ?? AsfrSteelificationLanceRules.ReasonInternalFailure);
                }

                Thing_AsfrLivingStatue created = null;
                bool materialized = false;
                try
                {
                    // Deliberately no overrideMap/overrideCell/ring: this is the
                    // same normal placement path used by deferred natural sealing.
                    materialized = GameComponent_AsfrMigration.TryMaterializePawn(
                        target,
                        out created);
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Steelification lance materialization threw for "
                        + (target.LabelShort ?? "?") + ": "
                        + ex.GetType().Name + ": " + ex.Message);
                }

                Thing_AsfrLivingStatue holder = created;
                bool exactOriginal = materialized
                    && holder != null
                    && !holder.Destroyed
                    && holder.Spawned
                    && holder.HasInnerPawn
                    && ReferenceEquals(holder.InnerPawn, target)
                    && holder.OriginalPawnId == pawnId;
                bool heldInPersistentStatue = false;
                if (!exactOriginal)
                {
                    // Double-failure fallback stores the complete statue in the
                    // persistent RecoveryCustody and TryMaterializePawn returns false.
                    // The Pawn is still exclusively held by exactly one statue; accept
                    // that as the commit and let the existing custody retry land it.
                    Thing_AsfrLivingStatue held;
                    if (Thing_AsfrLivingStatue.TryGetStatueForPawn(target, out held)
                        && held != null
                        && !held.Destroyed
                        && held.HasInnerPawn
                        && ReferenceEquals(held.InnerPawn, target)
                        && held.OriginalPawnId == pawnId)
                    {
                        holder = held;
                        heldInPersistentStatue = true;
                    }
                }

                if (!exactOriginal && !heldInPersistentStatue)
                {
                    // No statue owns the Pawn: undo only the staged Hediff. The
                    // original Pawn, gear and history remain untouched on the map.
                    if (!Thing_AsfrLivingStatue.IsPawnMaterialized(target))
                    {
                        AsfrApi.RollbackStagedSolidification(target, solid);
                    }

                    return Reject(AsfrSteelificationLanceRules.ReasonNoSafePlacement);
                }

                // Unique commit point: one statue exclusively holds this exact Pawn.
                committed = true;
                statue = holder;
                bool sealCommitted;
                string commitError;
                AsfrApi.CommitSteelificationLanceSolidification(
                    target,
                    solid,
                    out sealCommitted,
                    out commitError);
                if (!sealCommitted)
                {
                    Log.Error("[ASFR] Steelification lance materialized but deferred seal commit reported: "
                        + commitError + " for uid=" + holder.StatueUid);
                }

                AsfrSteelificationLanceDiagnostics.LastCommitted = true;
                AsfrSteelificationLanceDiagnostics.CommittedCount++;
                AsfrSteelificationLanceDiagnostics.LastStatueThingId = holder.thingIDNumber;
                AsfrSteelificationLanceDiagnostics.LastRecoveryCustodyFallback = heldInPersistentStatue;
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Steelification lance transaction threw for "
                    + (target != null ? target.LabelShort : "?") + ": "
                    + ex.GetType().Name + ": " + ex.Message);
                if (staged
                    && !committed
                    && target != null
                    && !Thing_AsfrLivingStatue.IsPawnMaterialized(target))
                {
                    AsfrApi.RollbackStagedSolidification(target, solid);
                }

                return Reject(AsfrSteelificationLanceRules.ReasonInternalFailure);
            }
            finally
            {
                GameComponent_AsfrMigration.SuppressMaterializationForPawnId = priorSuppress;
                AsfrSteelificationLanceCastGuard.Exit(pawnId);
            }
        }

        private static bool Reject(string reasonKey)
        {
            AsfrSteelificationLanceDiagnostics.RejectedCount++;
            AsfrSteelificationLanceDiagnostics.LastCommitted = false;
            AsfrSteelificationLanceDiagnostics.LastReasonKey = reasonKey ?? string.Empty;
            return false;
        }
    }
}
