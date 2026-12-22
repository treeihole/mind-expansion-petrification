using System.Reflection;
using HarmonyLib;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// R7 defect fix for the atomic ring staging window. A severity-1 staged Hediff
    /// normally makes vanilla Pawn_HealthTracker.CheckForStateChange call MakeDowned,
    /// whose DropAndForbidEverything drops the primary weapon and can block Direct
    /// statue placement at workCell.
    /// For that one guarded Pawn and only while TryStageRingSolidification is running,
    /// skip MakeDowned and defensively leave forceDowned=false. The Pawn stays upright
    /// with all gear held; TryMaterializePawn then
    /// captures that gear in AsfrGearRelease and releases it once the statue is placed.
    /// </summary>
    [HarmonyPatch(typeof(Pawn_HealthTracker), "MakeDowned")]
    internal static class Patch_AsfrRingStagingPreventDownedDrop
    {
        private static readonly FieldInfo PawnField =
            AccessTools.Field(typeof(Pawn_HealthTracker), "pawn");

        [HarmonyPrefix]
        private static bool Prefix(Pawn_HealthTracker __instance)
        {
            if (__instance == null || PawnField == null || !AsfrRingStagingGuard.IsActiveFor(
                    PawnField.GetValue(__instance) as Pawn))
            {
                return true;
            }

            // CheckForStateChange reaches MakeDowned for this player colonist through
            // ShouldBeDowned (and clears forceDowned just before the call). Keep it
            // false defensively because we skip the state transition, so a later health
            // check cannot retry the downing after the staging scope ended.
            __instance.forceDowned = false;
            return false;
        }
    }

    /// <summary>
    /// Guard against vanilla Pawn_JobTracker.JobTrackerTickInterval calling
    /// TryFindAndStartJob on the exact same tick that a Pawn was despawned into a
    /// Thing_AsfrLivingStatue container during its own JobDriver settle toil.
    /// </summary>
    [HarmonyPatch(typeof(Verse.AI.Pawn_JobTracker), "StartJob")]
    internal static class Patch_AsfrMaterializedPawnSuppressStartJob
    {
        private static readonly FieldInfo TrackerPawnField =
            AccessTools.Field(typeof(Verse.AI.Pawn_JobTracker), "pawn");

        [HarmonyPrefix]
        private static bool Prefix(Verse.AI.Pawn_JobTracker __instance)
        {
            if (__instance == null || TrackerPawnField == null)
            {
                return true;
            }

            Pawn pawn = TrackerPawnField.GetValue(__instance) as Pawn;
            if (pawn != null && !pawn.Spawned && Thing_AsfrLivingStatue.IsPawnMaterialized(pawn))
            {
                return false;
            }

            return true;
        }
    }
}
