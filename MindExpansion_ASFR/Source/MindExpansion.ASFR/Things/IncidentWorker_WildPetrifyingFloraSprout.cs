using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Low-frequency wild sprout incident inspired by IncidentWorker_AmbrosiaSprout,
    /// strictly restricted to exposed, walkable, unbuilt natural rough stone surfaces
    /// (building.naturalTerrain such as Marble_Rough, Granite_Rough, etc.).
    /// Excludes soil, sand, constructed stone tiles, smoothed stone, mined rough-hewn stone,
    /// unmined walls, and occupied cells. Honestly refuses to fire (never falls back to soil)
    /// when no valid natural rock cluster exists.
    /// </summary>
    public class IncidentWorker_WildPetrifyingFloraSprout : IncidentWorker
    {
        private const int MaxExistingWildFlora = 8;
        private const int MinPatchCount = 3;
        private const int MaxPatchCount = 5;
        private const float SpawnRadius = 4.2f;

        protected override bool CanFireNowSub(IncidentParms parms)
        {
            if (!base.CanFireNowSub(parms))
            {
                return false;
            }

            Map map = parms != null ? parms.target as Map : null;
            if (map == null)
            {
                return false;
            }

            ThingDef wildDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.WildFloraDefName);
            if (wildDef == null || wildDef.plant == null)
            {
                return false;
            }

            if (map.mapTemperature == null
                || map.mapTemperature.OutdoorTemp < 0f
                || map.mapTemperature.OutdoorTemp > 48f)
            {
                return false;
            }

            MapComponent_AsfrFlora tracker = map.GetComponent<MapComponent_AsfrFlora>();
            if (tracker != null && tracker.WildFloraCount() >= MaxExistingWildFlora)
            {
                return false;
            }

            IntVec3 root;
            return TryFindRootCell(map, wildDef, out root);
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = parms != null ? parms.target as Map : null;
            if (map == null)
            {
                return false;
            }

            ThingDef wildDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.WildFloraDefName);
            if (wildDef == null || wildDef.plant == null)
            {
                return false;
            }

            IntVec3 root;
            if (!TryFindRootCell(map, wildDef, out root))
            {
                return false;
            }

            int desiredCount = Rand.RangeInclusive(MinPatchCount, MaxPatchCount);
            List<Plant> spawned = new List<Plant>();
            int radialCount = GenRadial.NumCellsInRadius(SpawnRadius);
            List<IntVec3> candidates = new List<IntVec3>();

            for (int i = 0; i < radialCount; i++)
            {
                IntVec3 cell = root + GenRadial.RadialPattern[i];
                if (IsValidNaturalRockCell(cell, map, wildDef))
                {
                    candidates.Add(cell);
                }
            }

            candidates.Shuffle();
            for (int i = 0; i < candidates.Count && spawned.Count < desiredCount; i++)
            {
                IntVec3 cell = candidates[i];
                Plant plant = GenSpawn.Spawn(wildDef, cell, map) as Plant;
                if (plant == null)
                {
                    continue;
                }

                // Start as visible young sprouts on natural rock so players witness real growth
                // and receive warning before the patch reaches armed maturity.
                plant.Growth = Rand.Range(0.20f, 0.38f);
                spawned.Add(plant);
            }

            if (spawned.Count == 0)
            {
                return false;
            }

            LookTargets targets = new LookTargets(spawned[0]);
            SendStandardLetter(
                MindExpansionText.T("MEASFR_Incident_WildFlora_LetterLabel"),
                MindExpansionText.T("MEASFR_Incident_WildFlora_LetterText", spawned.Count),
                LetterDefOf.ThreatSmall,
                parms,
                targets);
            return true;
        }

        public static int CountValidNaturalRockCells(Map map)
        {
            if (map == null)
            {
                return 0;
            }

            ThingDef wildDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.WildFloraDefName);
            if (wildDef == null)
            {
                return 0;
            }

            int count = 0;
            foreach (IntVec3 c in map.AllCells)
            {
                if (IsValidNaturalRockCell(c, map, wildDef))
                {
                    count++;
                }
            }

            return count;
        }

        public static bool IsValidNaturalRockCell(IntVec3 c, Map map, ThingDef wildDef)
        {
            if (map == null
                || !c.InBounds(map)
                || c.Fogged(map)
                || c.Roofed(map)
                || !c.Standable(map))
            {
                return false;
            }

            // Strictly accept ONLY exposed natural rough stone surfaces (building.naturalTerrain).
            // Excludes mined rough-hewn stone, smoothed stone, stone tiles, soil, sand, etc.
            TerrainDef terrain = c.GetTerrain(map);
            string _;
            if (!AsfrSolidificationRules.TryGetNaturalRoughRockMaterial(terrain, out _))
            {
                return false;
            }

            if (c.GetEdifice(map) != null)
            {
                return false;
            }

            List<Thing> things = c.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t == null)
                {
                    continue;
                }

                if (t.def.category == ThingCategory.Building
                    || t.def.category == ThingCategory.Item
                    || t.def.category == ThingCategory.Plant)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool TryFindRootCell(Map map, ThingDef wildDef, out IntVec3 cell)
        {
            if (CellFinderLoose.TryFindRandomNotEdgeCellWith(
                10,
                c => CanSpawnClusterAt(c, map, wildDef, true),
                map,
                out cell))
            {
                return true;
            }

            return CellFinderLoose.TryFindRandomNotEdgeCellWith(
                8,
                c => CanSpawnClusterAt(c, map, wildDef, false),
                map,
                out cell);
        }

        private static bool CanSpawnClusterAt(IntVec3 root, Map map, ThingDef wildDef, bool avoidHome)
        {
            if (!IsValidNaturalRockCell(root, map, wildDef))
            {
                return false;
            }

            if (avoidHome && map.areaManager != null && map.areaManager.Home != null && map.areaManager.Home[root])
            {
                return false;
            }

            if (map.reachability != null && !map.reachability.CanReachColony(root))
            {
                return false;
            }

            if (HasEligibleAdultNear(root, map, AsfrSolidificationRules.FloraRadius + 4.5f))
            {
                return false;
            }

            int validNearby = 0;
            int radialCount = GenRadial.NumCellsInRadius(SpawnRadius);
            for (int i = 0; i < radialCount; i++)
            {
                IntVec3 c = root + GenRadial.RadialPattern[i];
                if (IsValidNaturalRockCell(c, map, wildDef))
                {
                    validNearby++;
                    if (validNearby >= MinPatchCount)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool HasEligibleAdultNear(IntVec3 center, Map map, float radius)
        {
            foreach (Thing thing in GenRadial.RadialDistinctThingsAround(center, map, radius, true))
            {
                Pawn pawn = thing as Pawn;
                if (pawn != null && MindExpansionEligibility.IsEligibleAdult(pawn))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
