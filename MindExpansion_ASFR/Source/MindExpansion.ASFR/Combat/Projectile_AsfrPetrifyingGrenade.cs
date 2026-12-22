using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Non-serialized observation of the most recent detonation. Used only by the
    /// isolated ASFR.Smoke acceptance suite; it never influences gameplay.
    /// </summary>
    public static class AsfrGrenadeDiagnostics
    {
        public static int DetonationCount;
        public static IntVec3 LastCenter = IntVec3.Invalid;
        public static int LastMapUniqueId = -1;
        public static int LastCellsInRadius;
        public static int LastVisibleCells;
        public static int LastCandidatePawns;
        public static int LastApplied;
        public static int LastSkipped;
        public static int LastDuplicatePawns;
        public static int LastDustFlecks;
        public static bool LastSoundPlayed;

        public static void Reset()
        {
            DetonationCount = 0;
            LastCenter = IntVec3.Invalid;
            LastMapUniqueId = -1;
            LastCellsInRadius = 0;
            LastVisibleCells = 0;
            LastCandidatePawns = 0;
            LastApplied = 0;
            LastSkipped = 0;
            LastDuplicatePawns = 0;
            LastDustFlecks = 0;
            LastSoundPlayed = false;
        }
    }

    /// <summary>
    /// Landing burst of the single-material (marble) petrifying grenade prototype.
    ///
    /// This class deliberately overrides Projectile_Explosive.Explode instead of
    /// calling base: no GenExplosion, no damage, no fire, no building or item
    /// damage. The only gameplay effect is one AsfrApi.Apply call per eligible
    /// adult per explosion, which reuses the normal solidification, immunity,
    /// tending, recovery and materialization pipeline.
    /// </summary>
    public class Projectile_AsfrPetrifyingGrenade : Projectile_Explosive
    {
        private static readonly Color MarbleDustColor = new Color(0.87f, 0.86f, 0.82f, 1f);

        protected override void Explode()
        {
            if (Destroyed)
            {
                return;
            }

            Map map = Map;
            IntVec3 center = Position;
            if (map == null || !center.InBounds(map))
            {
                Destroy(DestroyMode.Vanish);
                return;
            }

            float radius = AsfrSolidificationRules.GrenadeExplosionRadius;
            ThingDef projectileDef = def;
            if (projectileDef != null
                && projectileDef.projectile != null
                && projectileDef.projectile.explosionRadius > 0f)
            {
                radius = projectileDef.projectile.explosionRadius;
            }

            // Remove the projectile before touching any pawn so a re-entrant call can
            // never run the same burst twice.
            Destroy(DestroyMode.Vanish);

            HashSet<int> processedPawnIds = new HashSet<int>();
            int cellsInRadius = GenRadial.NumCellsInRadius(radius);
            int visibleCells = 0;
            int candidatePawns = 0;
            int applied = 0;
            int skipped = 0;
            int duplicates = 0;
            int dustFlecks = 0;

            List<Thing> cellThings = new List<Thing>();
            for (int i = 0; i < cellsInRadius; i++)
            {
                IntVec3 cell = center + GenRadial.RadialPattern[i];
                if (!cell.InBounds(map))
                {
                    continue;
                }

                // Solid walls (full-fillage edifices) block the dust cloud exactly like
                // vanilla line of sight. The origin cell itself always passes.
                if (!GenSight.LineOfSight(center, cell, map))
                {
                    continue;
                }

                visibleCells++;
                cellThings.Clear();
                cellThings.AddRange(cell.GetThingList(map));
                for (int j = 0; j < cellThings.Count; j++)
                {
                    Pawn pawn = cellThings[j] as Pawn;
                    if (pawn == null)
                    {
                        continue;
                    }

                    candidatePawns++;
                    // One explosion may register at most one hit per pawn, even if the
                    // same pawn is somehow encountered more than once.
                    if (!processedPawnIds.Add(pawn.thingIDNumber))
                    {
                        duplicates++;
                        continue;
                    }

                    if (TryPetrify(pawn))
                    {
                        applied++;
                    }
                    else
                    {
                        skipped++;
                    }
                }
            }

            dustFlecks = SpawnDustAndSound(map, center, radius, projectileDef);

            AsfrGrenadeDiagnostics.DetonationCount++;
            AsfrGrenadeDiagnostics.LastCenter = center;
            AsfrGrenadeDiagnostics.LastMapUniqueId = map.uniqueID;
            AsfrGrenadeDiagnostics.LastCellsInRadius = cellsInRadius;
            AsfrGrenadeDiagnostics.LastVisibleCells = visibleCells;
            AsfrGrenadeDiagnostics.LastCandidatePawns = candidatePawns;
            AsfrGrenadeDiagnostics.LastApplied = applied;
            AsfrGrenadeDiagnostics.LastSkipped = skipped;
            AsfrGrenadeDiagnostics.LastDuplicatePawns = duplicates;
            AsfrGrenadeDiagnostics.LastDustFlecks = dustFlecks;
        }

        /// <summary>
        /// Eligibility gate. Every branch that is not an eligible, alive, spawned
        /// adult human outside a statue and outside recovery is a silent no-op.
        /// </summary>
        public static bool IsValidGrenadeTarget(Pawn pawn)
        {
            if (pawn == null
                || pawn.Dead
                || pawn.Destroyed
                || !pawn.Spawned
                || pawn.health == null
                || pawn.health.hediffSet == null)
            {
                return false;
            }

            if (Thing_AsfrLivingStatue.IsPawnMaterialized(pawn)
                || pawn.ParentHolder is Thing_AsfrLivingStatue)
            {
                return false;
            }

            // 8.6-R Option B: physical splash affects any living humanlike without age immunity.
            // Animals and mechanoids fail here; adult/RJW themes remain gated in Core.
            if (!AsfrAnimalRules.IsOrdinaryHumanSolidificationSubject(pawn))
            {
                return false;
            }

            if (AsfrApi.IsRecovering(pawn))
            {
                return false;
            }

            Hediff_AsfrSolidification existing;
            if (AsfrApi.TryGet(pawn, out existing) && existing.IsFullySealed)
            {
                // Already at 100% (waiting for its deferred statue materialization).
                return false;
            }

            return true;
        }

        private static bool TryPetrify(Pawn pawn)
        {
            if (!IsValidGrenadeTarget(pawn))
            {
                return false;
            }

            HediffDef tempDef = DefDatabase<HediffDef>.GetNamedSilentFail(
                AsfrTempPetrificationRules.HediffDefName);
            if (tempDef == null)
            {
                return false;
            }

            Hediff_AsfrTempPetrification temp = pawn.health.hediffSet.GetFirstHediffOfDef(tempDef)
                as Hediff_AsfrTempPetrification;
            if (temp == null)
            {
                temp = HediffMaker.MakeHediff(tempDef, pawn) as Hediff_AsfrTempPetrification;
                if (temp == null)
                {
                    return false;
                }

                temp.Severity = 0.001f;
                pawn.health.AddHediff(temp);
                temp.Severity = 0f;
            }

            temp.ApplyGrenadeHit(AsfrSolidificationRules.CurrentTick);
            return true;
        }

        private static int SpawnDustAndSound(Map map, IntVec3 center, float radius, ThingDef projectileDef)
        {
            Vector3 centerPos = center.ToVector3Shifted();
            FleckMaker.ThrowDustPuffThick(centerPos, map, 4.0f, MarbleDustColor);
            FleckMaker.ThrowDustPuffThick(centerPos + new Vector3(0.25f, 0f, 0.2f), map, 3.0f, MarbleDustColor);
            FleckMaker.ThrowSmoke(centerPos, map, 3.2f);
            FleckMaker.ThrowAirPuffUp(centerPos, map);
            int flecks = 3;

            const int ringCount = 12;
            for (int i = 0; i < ringCount; i++)
            {
                float angle = (i / (float)ringCount) * Mathf.PI * 2f + Rand.Value * 0.35f;
                float distance = radius * Rand.Range(0.45f, 0.85f);
                IntVec3 cell = center + new IntVec3(
                    Mathf.RoundToInt(Mathf.Cos(angle) * distance),
                    0,
                    Mathf.RoundToInt(Mathf.Sin(angle) * distance));
                if (!cell.InBounds(map) || !GenSight.LineOfSight(center, cell, map))
                {
                    continue;
                }

                FleckMaker.ThrowDustPuffThick(cell.ToVector3Shifted(), map, Rand.Range(1.6f, 2.5f), MarbleDustColor);
                flecks++;
            }

            SoundDef sound = projectileDef != null && projectileDef.projectile != null
                ? projectileDef.projectile.soundExplode
                : null;
            if (sound != null && !SoundDefHelper.NullOrUndefined(sound))
            {
                SoundInfo info = new TargetInfo(center, map);
                SoundStarter.PlayOneShot(sound, info);
                AsfrGrenadeDiagnostics.LastSoundPlayed = true;
            }
            else
            {
                AsfrGrenadeDiagnostics.LastSoundPlayed = false;
            }

            return flecks;
        }
    }
}
