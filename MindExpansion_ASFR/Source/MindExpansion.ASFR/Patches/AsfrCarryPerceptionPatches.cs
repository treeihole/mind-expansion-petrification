using System;
using System.Reflection;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// B2-1: observe the real pickup / drop / container-transfer entry points and reconcile
    /// the statue's carry episode with its ACTUAL owner. Every hook is a read-and-reconcile
    /// postfix only; it never changes the result of the vanilla call, never scans the map and
    /// never runs per frame.
    /// </summary>
    internal static class AsfrCarryPerceptionHooks
    {
        internal static void AfterOwnershipMayHaveChanged(Thing item)
        {
            try
            {
                Thing_AsfrLivingStatue statue = item as Thing_AsfrLivingStatue;
                if (statue != null && !statue.Destroyed)
                {
                    int tick = AsfrSolidificationRules.CurrentTick;
                    if (tick > 0) AsfrStatueCarryPerception.ReconcileCarryOwnership(statue, tick);
                }
            }
            catch (Exception ex)
            {
                // Perception bookkeeping must never break the vanilla carry/drop call.
                Log.Warning("[ASFR] Carry perception hook failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.TryStartCarry), new[] { typeof(Thing) })]
    internal static class Patch_AsfrCarryStartSingle
    {
        private static void Postfix(Thing item, bool __result)
        {
            if (__result) AsfrCarryPerceptionHooks.AfterOwnershipMayHaveChanged(item);
        }
    }

    [HarmonyPatch(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.TryStartCarry), new[] { typeof(Thing), typeof(int), typeof(bool) })]
    internal static class Patch_AsfrCarryStartCount
    {
        private static void Postfix(Thing item, int __result)
        {
            if (__result > 0) AsfrCarryPerceptionHooks.AfterOwnershipMayHaveChanged(item);
        }
    }

    [HarmonyPatch]
    internal static class Patch_AsfrCarryDrop
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(Pawn_CarryTracker),
                nameof(Pawn_CarryTracker.TryDropCarriedThing),
                new[] { typeof(IntVec3), typeof(ThingPlaceMode), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>) });
        }

        private static void Postfix(bool __result, Thing resultingThing)
        {
            if (__result) AsfrCarryPerceptionHooks.AfterOwnershipMayHaveChanged(resultingThing);
        }
    }

    [HarmonyPatch]
    internal static class Patch_AsfrCarryDropCount
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(Pawn_CarryTracker),
                nameof(Pawn_CarryTracker.TryDropCarriedThing),
                new[] { typeof(IntVec3), typeof(int), typeof(ThingPlaceMode), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>) });
        }

        private static void Postfix(bool __result, Thing resultingThing)
        {
            if (__result) AsfrCarryPerceptionHooks.AfterOwnershipMayHaveChanged(resultingThing);
        }
    }

    [HarmonyPatch(typeof(ThingOwner), nameof(ThingOwner.TryTransferToContainer),
        new[] { typeof(Thing), typeof(ThingOwner), typeof(bool) })]
    internal static class Patch_AsfrOwnerTransfer1
    {
        private static void Postfix(Thing item, bool __result)
        {
            if (__result) AsfrCarryPerceptionHooks.AfterOwnershipMayHaveChanged(item);
        }
    }

    [HarmonyPatch(typeof(ThingOwner), nameof(ThingOwner.TryTransferToContainer),
        new[] { typeof(Thing), typeof(ThingOwner), typeof(int), typeof(bool) })]
    internal static class Patch_AsfrOwnerTransfer2
    {
        private static void Postfix(Thing item, int __result)
        {
            if (__result > 0) AsfrCarryPerceptionHooks.AfterOwnershipMayHaveChanged(item);
        }
    }

    [HarmonyPatch]
    internal static class Patch_AsfrOwnerTransfer3
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(ThingOwner),
                nameof(ThingOwner.TryTransferToContainer),
                new[] { typeof(Thing), typeof(ThingOwner), typeof(int), typeof(Thing).MakeByRefType(), typeof(bool) });
        }

        private static void Postfix(Thing item, Thing resultingTransferredItem, int __result)
        {
            if (__result > 0)
            {
                AsfrCarryPerceptionHooks.AfterOwnershipMayHaveChanged(item);
                if (!ReferenceEquals(item, resultingTransferredItem))
                    AsfrCarryPerceptionHooks.AfterOwnershipMayHaveChanged(resultingTransferredItem);
            }
        }
    }

    /// <summary>Fallback for drop paths that do not go through Pawn_CarryTracker.TryDropCarriedThing.</summary>
    [HarmonyPatch]
    internal static class Patch_AsfrOwnerDrop1
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(ThingOwner),
                nameof(ThingOwner.TryDrop),
                new[] { typeof(Thing), typeof(ThingPlaceMode), typeof(int), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>), typeof(Predicate<IntVec3>) });
        }

        private static void Postfix(bool __result, Thing thing)
        {
            if (__result) AsfrCarryPerceptionHooks.AfterOwnershipMayHaveChanged(thing);
        }
    }

    /// <summary>
    /// B2-Fix 6.1: Observe the actual carrier leaving the map (caravan / exit map).
    /// A carried statue is already despawned inside carryTracker, so statue.DeSpawn never runs.
    /// </summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.ExitMap), new[] { typeof(bool), typeof(Rot4) })]
    internal static class Patch_AsfrCarrierExitMap
    {
        private static void Prefix(Pawn __instance)
        {
            try
            {
                if (__instance == null || Scribe.mode != LoadSaveMode.Inactive) return;
                int tick = AsfrSolidificationRules.CurrentTick;
                AsfrStatueCarryPerception.OnCarrierLeftMap(__instance, tick);
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR] Carrier ExitMap hook failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    /// <summary>
    /// B2-Fix 6.1: Observe the actual carrier despawning from a map (transport pod, shuttle,
    /// world transfer, or map exit fallback). Ignored during Scribe save/load.
    /// </summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.DeSpawn), new[] { typeof(DestroyMode) })]
    internal static class Patch_AsfrCarrierDeSpawn
    {
        private static void Prefix(Pawn __instance)
        {
            try
            {
                if (__instance == null || Scribe.mode != LoadSaveMode.Inactive) return;
                int tick = AsfrSolidificationRules.CurrentTick;
                AsfrStatueCarryPerception.OnCarrierLeftMap(__instance, tick);
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR] Carrier DeSpawn hook failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    /// <summary>
    /// B2-Fix 6.1: Observe carrier re-entering a map. Cold reload (respawningAfterLoad == true)
    /// is ignored so same-map reload continues the existing episode without duplicate pickup.
    /// </summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.SpawnSetup), new[] { typeof(Map), typeof(bool) })]
    internal static class Patch_AsfrCarrierSpawnSetup
    {
        private static void Postfix(Pawn __instance, bool respawningAfterLoad)
        {
            try
            {
                if (__instance == null || respawningAfterLoad || Scribe.mode != LoadSaveMode.Inactive) return;
                int tick = AsfrSolidificationRules.CurrentTick;
                AsfrStatueCarryPerception.OnCarrierEnteredMap(__instance, false, tick);
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR] Carrier SpawnSetup hook failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
