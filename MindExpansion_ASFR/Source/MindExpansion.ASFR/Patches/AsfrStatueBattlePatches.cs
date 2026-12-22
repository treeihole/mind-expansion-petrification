using System.Collections.Generic;
using HarmonyLib;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>Per-instance material maximum; the shared ThingDef stays untouched.</summary>
    [HarmonyPatch(typeof(Thing), nameof(Thing.MaxHitPoints), MethodType.Getter)]
    internal static class Patch_AsfrStatueMaterialMaxHitPoints
    {
        [HarmonyPrefix]
        private static bool Prefix(Thing __instance, ref int __result)
        {
            Thing_AsfrLivingStatue statue = __instance as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return true;
            }

            __result = statue.EffectiveMaxHitPoints;
            return false;
        }
    }

    /// <summary>
    /// Actual ranged/melee cover uses CoverUtility.BaseBlockChance(Thing) from
    /// TryFindAdjustedCoverInCell. Redirect only the living-statue instance; all
    /// vanilla things continue through the original definition-based method.
    /// </summary>
    [HarmonyPatch(typeof(CoverUtility), nameof(CoverUtility.BaseBlockChance), new[] { typeof(Thing) })]
    internal static class Patch_AsfrStatueInstanceCoverChance
    {
        [HarmonyPostfix]
        private static void Postfix(Thing thing, ref float __result)
        {
            Thing_AsfrLivingStatue statue = thing as Thing_AsfrLivingStatue;
            if (statue != null)
            {
                __result = AsfrStatueCoverRules.GetPlacedStatueBaseBlockChance(statue);
            }
        }
    }

    /// <summary>
    /// CoverGrid.RecalculateCell normally compares the shared ThingDef.fillPercent.
    /// Replace only that comparison with an instance-aware value. For every non-statue
    /// candidate the exact same field and strict greater-than tie rule are used.
    /// </summary>
    [HarmonyPatch(typeof(CoverGrid), "RecalculateCell", new[] { typeof(IntVec3), typeof(Thing) })]
    internal static class Patch_AsfrStatueCoverRecalculateCell
    {
        [HarmonyPrefix]
        private static bool Prefix(
            CoverGrid __instance,
            IntVec3 c,
            Thing ignoreThing,
            Map ___map,
            Thing[] ___innerArray)
        {
            AsfrStatueCoverGridRuntime.Recalculate(__instance, ___map, ___innerArray, c, ignoreThing);
            return false;
        }
    }

    [HarmonyPatch(typeof(CoverGrid), nameof(CoverGrid.Register))]
    internal static class Patch_AsfrStatueCoverRegister
    {
        [HarmonyPrefix]
        private static bool Prefix(CoverGrid __instance, Thing t, Map ___map, Thing[] ___innerArray)
        {
            Thing_AsfrLivingStatue statue = t as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return true;
            }

            AsfrStatueCoverGridRuntime.RecalculateOccupied(
                __instance,
                ___map,
                ___innerArray,
                statue,
                null,
                true);
            return false;
        }
    }

    [HarmonyPatch(typeof(CoverGrid), nameof(CoverGrid.DeRegister))]
    internal static class Patch_AsfrStatueCoverDeregister
    {
        [HarmonyPrefix]
        private static bool Prefix(CoverGrid __instance, Thing t, Map ___map, Thing[] ___innerArray)
        {
            Thing_AsfrLivingStatue statue = t as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return true;
            }

            AsfrStatueCoverGridRuntime.RecalculateOccupied(
                __instance,
                ___map,
                ___innerArray,
                statue,
                statue,
                false);
            return false;
        }
    }

    internal static class AsfrStatueCoverGridRuntime
    {
        internal static void RecalculateOccupied(
            CoverGrid grid,
            Map map,
            Thing[] innerArray,
            Thing_AsfrLivingStatue statue,
            Thing ignoreThing,
            bool requireSpawnedOnMap)
        {
            if (grid == null
                || map == null
                || innerArray == null
                || statue == null
                || (requireSpawnedOnMap && (!statue.Spawned || statue.Map != map)))
            {
                return;
            }

            CellRect rect = GenAdj.OccupiedRect(statue);
            for (int z = rect.minZ; z <= rect.maxZ; z++)
            {
                for (int x = rect.minX; x <= rect.maxX; x++)
                {
                    IntVec3 cell = new IntVec3(x, 0, z);
                    if (cell.InBounds(map))
                    {
                        Recalculate(grid, map, innerArray, cell, ignoreThing);
                    }
                }
            }
        }

        internal static void Recalculate(
            CoverGrid grid,
            Map map,
            Thing[] innerArray,
            IntVec3 c,
            Thing ignoreThing)
        {
            if (grid == null
                || map == null
                || innerArray == null
                || map.thingGrid == null
                || !c.InBounds(map))
            {
                return;
            }

            Thing best = null;
            float bestFill = 0.001f;
            List<Thing> things = map.thingGrid.ThingsListAtFast(c);
            for (int i = 0; i < things.Count; i++)
            {
                Thing thing = things[i];
                if (thing == null
                    || thing == ignoreThing
                    || thing.Destroyed
                    || !thing.Spawned)
                {
                    continue;
                }

                Thing_AsfrLivingStatue statue = thing as Thing_AsfrLivingStatue;
                float candidateFill = statue != null
                    ? AsfrStatueCoverRules.GetPlacedStatueBaseBlockChance(statue)
                    : thing.def.fillPercent;
                if (candidateFill > bestFill)
                {
                    best = thing;
                    bestFill = candidateFill;
                }
            }

            innerArray[map.cellIndices.CellToIndex(c)] = best;
        }
    }
}
