using System;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>Pure predicate for the battlefield shatter entry; host-testable.</summary>
    public static class AsfrStatueShatterRules
    {
        public const int MinimumRollbackHitPoints = 1;

        public static bool IsLethalShellDamage(
            bool statueDestroyed,
            bool hasInnerPawn,
            bool originalAlive,
            bool originalDestroyed,
            bool identityMatched,
            int shellHitPoints,
            bool hasDamageInfo,
            bool damageHarmsHealth,
            float damageAmount)
        {
            return !statueDestroyed
                && hasInnerPawn
                && originalAlive
                && !originalDestroyed
                && identityMatched
                && shellHitPoints <= 0
                && hasDamageInfo
                && damageHarmsHealth
                && damageAmount > 0f;
        }

        public static int RollbackHitPoints(int currentHitPoints, int maxHitPoints)
        {
            if (maxHitPoints <= 0)
            {
                return 0;
            }

            return Math.Min(maxHitPoints, Math.Max(MinimumRollbackHitPoints, currentHitPoints));
        }
    }

    /// <summary>
    /// 38-3B battlefield shatter. This is deliberately reached only from the statue's
    /// virtual Thing.Kill when DamageWorker.Apply has already reduced the real shell to
    /// zero using an actual damage packet. It releases the sole original and calls the
    /// same vanilla Pawn.Kill(dinfo, culprit) death settlement as #35, without creating
    /// any reclamation order or output. Death side effects, attacker attribution,
    /// relations, thoughts and corpse/equipment handling stay vanilla.
    /// </summary>
    internal static class AsfrStatueShatterRuntime
    {
        internal static int ShatterCommittedCount { get; private set; }
        internal static int ShatterRolledBackCount { get; private set; }
        internal static string LastOutcome { get; private set; } = string.Empty;

        internal static bool IsLethalRealDamage(Thing_AsfrLivingStatue statue, DamageInfo? dinfo)
        {
            if (statue == null || !dinfo.HasValue)
            {
                return false;
            }

            DamageInfo info = dinfo.Value;
            Pawn inner = statue.InnerPawn;
            bool identityMatched = inner != null
                && statue.OriginalPawnId >= 0
                && inner.thingIDNumber == statue.OriginalPawnId;
            return AsfrStatueShatterRules.IsLethalShellDamage(
                statue.Destroyed,
                statue.HasInnerPawn && inner != null,
                inner != null && !inner.Dead,
                inner != null && inner.Destroyed,
                identityMatched,
                statue.HitPoints,
                true,
                info.Def != null && info.Def.harmsHealth,
                info.Amount);
        }

        internal static bool TryShatterFromLethalDamage(
            Thing_AsfrLivingStatue statue,
            DamageInfo dinfo,
            Hediff exactCulprit)
        {
            DamageInfo? nullableInfo = new DamageInfo?(dinfo);
            if (!IsLethalRealDamage(statue, nullableInfo))
            {
                return false;
            }

            Pawn victim = statue.InnerPawn;
            Map map = statue.Map;
            if (victim == null
                || victim.Dead
                || victim.Destroyed
                || victim.thingIDNumber != statue.OriginalPawnId)
            {
                LastOutcome = "RejectedIdentity";
                Log.Error("[ASFR] Shatter rejected: statue original identity mismatch uid="
                    + statue.StatueUid + " stored=" + statue.OriginalPawnId);
                return false;
            }

            if (!statue.Spawned || map == null)
            {
                LastOutcome = "RejectedOffMap";
                return false;
            }

            // Permanent processing (including a persisted, not-yet-committed #35 record)
            // must not also settle this death. Cancel only live/uncommitted work for this
            // exact statue before the real damage death is committed. Completed or already
            // dead #35 records are not touched by this helper.
            try
            {
                GameComponent_AsfrReclamation reclamation = GameComponent_AsfrReclamation.Current;
                if (reclamation != null)
                {
                    reclamation.CancelUncommittedForTimedRecovery(statue);
                }
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Shatter could not cancel uncommitted reclamation; aborting before release: "
                    + ex.GetType().Name + ": " + ex.Message);
                LastOutcome = "ReclamationCancelFailed";
                RestoreAliveAfterFailedShatter(statue, victim, null, false);
                return false;
            }

            if (!statue.HasInnerPawn
                || !ReferenceEquals(statue.InnerPawn, victim)
                || victim.Dead
                || victim.Destroyed)
            {
                LastOutcome = "RejectedAfterReclamationCancel";
                return false;
            }

            Pawn released = null;
            Building_AsfrDisplayStand previousStand = null;
            bool releasedOk = false;
            try
            {
                // Place the exact original Direct in the shell's already-hit cell. For a
                // projectile/melee hit this is ordinary placement; for a ticking explosion
                // it also prevents the SAME blast from finding the newly released pawn in
                // a later cell and applying the hit a second time. The original still
                // dies only through Pawn.Kill(dinfo), never through a second TakeDamage.
                releasedOk = statue.TryReleasePawn(
                    statue.Position,
                    map,
                    out released,
                    out previousStand,
                    ThingPlaceMode.Direct);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Shatter release threw before vanilla death: "
                    + ex.GetType().Name + ": " + ex.Message);
                LastOutcome = "ReleaseException";
            }

            if (!releasedOk
                || released == null
                || !ReferenceEquals(released, victim)
                || !released.Spawned
                || released.Map != map
                || released.thingIDNumber != statue.OriginalPawnId)
            {
                LastOutcome = "ReleaseFailed";
                Log.Error("[ASFR] Shatter release failed; restoring the same living pawn to its shell: uid="
                    + statue.StatueUid + " pawn=" + statue.OriginalPawnId);
                RestoreAliveAfterFailedShatter(
                    statue,
                    victim,
                    previousStand,
                    !statue.HasInnerPawn && released != null && ReferenceEquals(released, victim));
                return false;
            }

            // Same core vanilla death call as #35: Pawn.Kill runs the normal death side
            // effects, relation/battle-log attribution and corpse handling. DamageWorker
            // already charged this hit to the shell; Kill does not apply its amount again.
            try
            {
                victim.Kill(nullableInfo, exactCulprit);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Shatter vanilla Pawn.Kill threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }

            if (victim.Dead)
            {
                statue.CancelUnsealOrderAndConsent();
                try
                {
                    GameComponent_AsfrTimedRecovery timed = GameComponent_AsfrTimedRecovery.Current;
                    if (timed != null)
                    {
                        timed.CancelAfterDeath(statue);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Shatter failed to cancel the timed recovery after confirmed death: "
                        + ex.GetType().Name + ": " + ex.Message);
                }

                // Empty shell only: there is exactly one corpse/original, no loop, no
                // processing output and no fragments. The original ActiveBy entry was
                // removed by the verified TryReleasePawn above.
                try
                {
                    if (!statue.Destroyed && !statue.HasInnerPawn)
                    {
                        statue.Destroy(DestroyMode.Vanish);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Shatter empty-shell cleanup threw (original already dead once): "
                        + ex.GetType().Name + ": " + ex.Message);
                }

                ShatterCommittedCount++;
                LastOutcome = "Committed";
                return true;
            }

            // Pawn.Kill proved not committed (an unexpected internal refusal). Exactly as
            // #35's safe rollback, reabsorb the same living pawn into the same shell,
            // preserve the timer, and leave the shell at 1 HP so it remains repairable.
            LastOutcome = "VanillaDeathNotCommitted";
            try
            {
                if (victim.health != null)
                {
                    victim.health.isBeingKilled = false;
                }
            }
            catch (Exception)
            {
            }

            RestoreAliveAfterFailedShatter(statue, victim, previousStand, true);
            return false;
        }

        private static void RestoreAliveAfterFailedShatter(
            Thing_AsfrLivingStatue statue,
            Pawn victim,
            Building_AsfrDisplayStand previousStand,
            bool victimNeedsReabsorb)
        {
            if (statue == null || statue.Destroyed)
            {
                return;
            }

            if (statue.HasInnerPawn)
            {
                if (statue.InnerPawn == victim && !victim.Dead)
                {
                    statue.HitPoints = AsfrStatueShatterRules.RollbackHitPoints(
                        statue.HitPoints,
                        statue.EffectiveMaxHitPoints);
                }

                ShatterRolledBackCount++;
                return;
            }

            bool restored = false;
            if (victimNeedsReabsorb
                && victim != null
                && !victim.Dead
                && !victim.Destroyed
                && victim.Spawned)
            {
                try
                {
                    restored = statue.TryReabsorbAfterFailedUnseal(victim, previousStand);
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Shatter rollback reabsorb threw: "
                        + ex.GetType().Name + ": " + ex.Message);
                }
            }

            if (restored)
            {
                // At least one hit point remains so a later repair job can restore the
                // living shell; no death was committed and no timer was cancelled.
                statue.HitPoints = AsfrStatueShatterRules.RollbackHitPoints(
                    statue.HitPoints,
                    statue.EffectiveMaxHitPoints);
            }
            else
            {
                Log.Error("[ASFR] Shatter rollback could not reabsorb the living original: uid="
                    + statue.StatueUid + " pawn=" + (victim != null ? victim.thingIDNumber : -1)
                    + " dead=" + (victim != null && victim.Dead));
            }

            ShatterRolledBackCount++;
        }
    }
}
