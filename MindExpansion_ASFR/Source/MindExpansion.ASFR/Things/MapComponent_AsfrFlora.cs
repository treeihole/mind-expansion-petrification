using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Tracks spawned petrifying flora on a single map so safe-harvest checks,
    /// stand-off provocation cell searches, and proximity discharge checks
    /// operate only on the small set of active flora without ever scanning all map pawns.
    /// </summary>
    public class MapComponent_AsfrFlora : MapComponent
    {
        private const int ProximityCheckIntervalTicks = 180;
        private const int LoadGraceTicks = 60;

        private readonly List<Comp_AsfrPetrifyingFlora> trackedFlora = new List<Comp_AsfrPetrifyingFlora>();
        private int ticksSinceMapReady;

        public MapComponent_AsfrFlora(Map map)
            : base(map)
        {
        }

        public void Register(Comp_AsfrPetrifyingFlora comp)
        {
            if (comp == null || trackedFlora.Contains(comp))
            {
                return;
            }

            trackedFlora.Add(comp);
        }

        public void Unregister(Comp_AsfrPetrifyingFlora comp)
        {
            if (comp == null)
            {
                return;
            }

            trackedFlora.Remove(comp);
        }

        public int WildFloraCount()
        {
            int count = 0;
            for (int i = trackedFlora.Count - 1; i >= 0; i--)
            {
                Comp_AsfrPetrifyingFlora comp = trackedFlora[i];
                if (comp == null || comp.parent == null || comp.parent.Destroyed || !comp.parent.Spawned)
                {
                    trackedFlora.RemoveAt(i);
                    continue;
                }

                if (comp.parent.def != null
                    && comp.parent.def.defName == AsfrSolidificationRules.WildFloraDefName)
                {
                    count++;
                }
            }

            return count;
        }

        public IEnumerable<Thing> GetProvokeDesignatedFlora()
        {
            for (int i = trackedFlora.Count - 1; i >= 0; i--)
            {
                Comp_AsfrPetrifyingFlora comp = trackedFlora[i];
                if (comp == null || comp.parent == null || comp.parent.Destroyed || !comp.parent.Spawned)
                {
                    trackedFlora.RemoveAt(i);
                    continue;
                }

                if (comp.ProvokeDesignated && comp.IsArmed)
                {
                    yield return comp.parent;
                }
            }
        }

        public bool IsCellInAnyArmedFloraRadius(IntVec3 cell, Thing ignoreThing)
        {
            for (int i = trackedFlora.Count - 1; i >= 0; i--)
            {
                Comp_AsfrPetrifyingFlora comp = trackedFlora[i];
                if (comp == null || comp.parent == null || comp.parent.Destroyed || !comp.parent.Spawned)
                {
                    trackedFlora.RemoveAt(i);
                    continue;
                }

                if (comp.parent == ignoreThing || !comp.IsArmed)
                {
                    continue;
                }

                float radius = comp.EffectiveRadius;
                if (cell.DistanceTo(comp.parent.Position) <= radius + 0.1f)
                {
                    return true;
                }
            }

            return false;
        }

        public int CountArmedFloraNear(IntVec3 cell, float radius, Thing ignoreThing)
        {
            int count = 0;
            for (int i = trackedFlora.Count - 1; i >= 0; i--)
            {
                Comp_AsfrPetrifyingFlora comp = trackedFlora[i];
                if (comp == null || comp.parent == null || comp.parent.Destroyed || !comp.parent.Spawned)
                {
                    trackedFlora.RemoveAt(i);
                    continue;
                }

                if (comp.parent == ignoreThing || !comp.IsArmed)
                {
                    continue;
                }

                if (comp.parent.Position.DistanceTo(cell) <= radius + 0.1f)
                {
                    count++;
                }
            }

            return count;
        }

        public bool TryFindSafeStandOffCell(
            Pawn pawn,
            Thing flora,
            float minRange,
            float maxRange,
            out IntVec3 result)
        {
            result = IntVec3.Invalid;
            if (map == null || pawn == null || flora == null || !flora.Spawned)
            {
                return false;
            }

            IntVec3 center = flora.Position;
            float bestScore = float.MaxValue;
            IntVec3 bestCell = IntVec3.Invalid;
            int maxRadial = GenRadial.NumCellsInRadius(maxRange);

            for (int i = 0; i < maxRadial; i++)
            {
                IntVec3 candidate = center + GenRadial.RadialPattern[i];
                if (!candidate.InBounds(map))
                {
                    continue;
                }

                float dist = candidate.DistanceTo(center);
                if (dist < minRange || dist > maxRange)
                {
                    continue;
                }

                if (!candidate.Standable(map) || candidate.Fogged(map))
                {
                    continue;
                }

                if (IsCellInAnyArmedFloraRadius(candidate, null))
                {
                    continue;
                }

                if (!GenSight.LineOfSight(candidate, center, map, true))
                {
                    continue;
                }

                if (!pawn.CanReach(candidate, PathEndMode.OnCell, Danger.Some))
                {
                    continue;
                }

                float score = candidate.DistanceToSquared(pawn.Position) + dist * 2f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestCell = candidate;
                }
            }

            if (bestCell.IsValid)
            {
                result = bestCell;
                return true;
            }

            return false;
        }

        public override void MapComponentTick()
        {
            base.MapComponentTick();
            if (trackedFlora.Count == 0)
            {
                return;
            }

            if (ticksSinceMapReady < LoadGraceTicks)
            {
                ticksSinceMapReady++;
                return;
            }

            int tick = AsfrSolidificationRules.CurrentTick;
            if (tick <= 0 || tick % ProximityCheckIntervalTicks != 0)
            {
                return;
            }

            for (int i = trackedFlora.Count - 1; i >= 0; i--)
            {
                Comp_AsfrPetrifyingFlora comp = trackedFlora[i];
                if (comp == null || comp.parent == null || comp.parent.Destroyed || !comp.parent.Spawned)
                {
                    trackedFlora.RemoveAt(i);
                    continue;
                }

                if (comp.IsArmed)
                {
                    comp.TryTriggerFromProximity();
                }
            }
        }
    }
}
