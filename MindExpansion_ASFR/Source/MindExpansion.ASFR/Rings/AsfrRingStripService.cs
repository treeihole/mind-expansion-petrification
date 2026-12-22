using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// R8 hardening of the R7 pre-scan strip rule ("move all worn apparel and held
    /// equipment outside the 2x2 ring before scanning starts").
    ///
    /// Design goals:
    ///   * preflight before the request is accepted and again while approaching;
    ///   * never fall back to the Pawn's own cell or any ring footprint cell;
    ///   * a chosen drop cell contains no other Thing except harmless filth, is
    ///     standable, unfogged, in bounds and outside the footprint;
    ///   * locked apparel and destroy-on-drop gear are refused before any drop;
    ///   * every drop uses ThingPlaceMode.Direct on the Pawn's real apparel /
    ///     equipment ThingOwner, so vanilla Near placement cannot silently move a
    ///     piece back into the ring;
    ///   * if any actual drop fails, stop immediately and leave already dropped
    ///     originals untouched and unique on the map. Nothing is destroyed, cloned
    ///     or re-created;
    ///   * a later cold load/withdraw/second sealing only sees the real gear the
    ///     Pawn still holds; already dropped items are ordinary map Things and are
    ///     never dropped a second time.
    /// </summary>
    internal static class AsfrRingStripService
    {
        internal const float DropSearchRadius = 4.5f;

        private static List<Apparel> SnapshotWornApparel(Pawn pawn)
        {
            List<Apparel> list = new List<Apparel>();
            if (pawn == null || pawn.apparel == null)
            {
                return list;
            }

            List<Apparel> worn = pawn.apparel.WornApparel;
            for (int i = 0; i < worn.Count; i++)
            {
                Apparel ap = worn[i];
                if (ap != null && !ap.Destroyed)
                {
                    list.Add(ap);
                }
            }

            return list;
        }

        private static List<ThingWithComps> SnapshotEquipment(Pawn pawn)
        {
            List<ThingWithComps> list = new List<ThingWithComps>();
            if (pawn == null || pawn.equipment == null)
            {
                return list;
            }

            List<ThingWithComps> equipment = pawn.equipment.AllEquipmentListForReading;
            for (int i = 0; i < equipment.Count; i++)
            {
                ThingWithComps eq = equipment[i];
                if (eq != null && !eq.Destroyed)
                {
                    list.Add(eq);
                }
            }

            return list;
        }

        /// <summary>
        /// Pure preflight used by TryRequestFrom and ValidateForApproach. When the
        /// Pawn holds no gear (including after a successful strip) this succeeds.
        /// </summary>
        internal static bool TryPreflight(
            Pawn pawn,
            Building_AsfrSolidificationRing ring,
            out string reasonKey)
        {
            reasonKey = null;
            if (pawn == null
                || ring == null
                || !pawn.Spawned
                || pawn.Map == null
                || !ring.Spawned
                || ring.Map != pawn.Map)
            {
                reasonKey = AsfrRingRules.ReasonWrongMap;
                return false;
            }

            List<Apparel> worn = SnapshotWornApparel(pawn);
            List<ThingWithComps> equipment = SnapshotEquipment(pawn);
            if (worn.Count == 0 && equipment.Count == 0)
            {
                return true;
            }

            for (int i = 0; i < worn.Count; i++)
            {
                Apparel ap = worn[i];
                if (ap.def == null || ap.def.destroyOnDrop || pawn.apparel.IsLocked(ap))
                {
                    reasonKey = AsfrRingRules.ReasonStripForbiddenGear;
                    return false;
                }
            }

            for (int i = 0; i < equipment.Count; i++)
            {
                ThingWithComps eq = equipment[i];
                if (eq.def == null || eq.def.destroyOnDrop)
                {
                    reasonKey = AsfrRingRules.ReasonStripForbiddenGear;
                    return false;
                }
            }

            Map map = pawn.Map;
            CellRect footprint = AsfrRingGeometry.Footprint(ring.Position, ring.Rotation);
            IntVec3 dropCell;
            if (!TryFindDropCell(map, footprint, pawn.Position, out dropCell))
            {
                reasonKey = AsfrRingRules.ReasonNoGearDropCell;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Actual pre-scan strip. All items are placed directly on the single clean
        /// outside cell chosen by the same finder as preflight. On the first failed
        /// drop the method stops; already dropped originals remain spawned and owned
        /// by the map, never destroyed or duplicated.
        /// </summary>
        internal static bool TryStrip(
            Pawn pawn,
            Building_AsfrSolidificationRing ring,
            out string reasonKey,
            out int strippedCount)
        {
            strippedCount = 0;
            if (!TryPreflight(pawn, ring, out reasonKey))
            {
                return false;
            }

            Map map = pawn.Map;
            CellRect footprint = AsfrRingGeometry.Footprint(ring.Position, ring.Rotation);
            IntVec3 dropCell;
            if (!TryFindDropCell(map, footprint, pawn.Position, out dropCell))
            {
                reasonKey = AsfrRingRules.ReasonNoGearDropCell;
                return false;
            }

            List<Apparel> worn = SnapshotWornApparel(pawn);
            for (int i = 0; i < worn.Count; i++)
            {
                Apparel ap = worn[i];
                if (ap == null || ap.Destroyed)
                {
                    continue;
                }

                if (pawn.apparel.IsLocked(ap))
                {
                    reasonKey = AsfrRingRules.ReasonStripForbiddenGear;
                    return false;
                }

                Apparel dropped;
                if (!TryDropApparelDirect(pawn, ap, dropCell, out dropped))
                {
                    reasonKey = AsfrRingRules.ReasonStripFailed;
                    return false;
                }

                if (!IsValidDroppedOriginal(dropped, map, footprint))
                {
                    reasonKey = AsfrRingRules.ReasonStripFailed;
                    return false;
                }

                strippedCount++;
            }

            List<ThingWithComps> equipment = SnapshotEquipment(pawn);
            for (int i = 0; i < equipment.Count; i++)
            {
                ThingWithComps eq = equipment[i];
                if (eq == null || eq.Destroyed)
                {
                    continue;
                }

                ThingWithComps dropped;
                if (!TryDropEquipmentDirect(pawn, eq, dropCell, out dropped))
                {
                    reasonKey = AsfrRingRules.ReasonStripFailed;
                    return false;
                }

                if (!IsValidDroppedOriginal(dropped, map, footprint))
                {
                    reasonKey = AsfrRingRules.ReasonStripFailed;
                    return false;
                }

                strippedCount++;
            }

            // Final defensive ownership check: a refusal/exception from any later
            // item must never be silently ignored. The scan only starts naked.
            if (SnapshotWornApparel(pawn).Count > 0 || SnapshotEquipment(pawn).Count > 0)
            {
                reasonKey = AsfrRingRules.ReasonStripFailed;
                return false;
            }

            if (strippedCount > 0
                && pawn.Drawer != null
                && pawn.Drawer.renderer != null)
            {
                pawn.Drawer.renderer.SetAllGraphicsDirty();
            }

            reasonKey = null;
            return true;
        }

        private static bool IsValidDroppedOriginal(Thing dropped, Map map, CellRect footprint)
        {
            return dropped != null
                && !dropped.Destroyed
                && dropped.Spawned
                && dropped.Map == map
                && !footprint.Contains(dropped.Position);
        }

        private static bool TryDropApparelDirect(
            Pawn pawn,
            Apparel apparel,
            IntVec3 dropCell,
            out Apparel dropped)
        {
            dropped = null;
            ThingOwner<Apparel> owner = pawn.apparel.GetDirectlyHeldThings() as ThingOwner<Apparel>;
            if (owner == null)
            {
                return false;
            }

            if (!owner.TryDrop(
                    apparel,
                    dropCell,
                    pawn.Map,
                    ThingPlaceMode.Direct,
                    out dropped,
                    null,
                    null))
            {
                return false;
            }

            if (dropped != null)
            {
                ForbidUtility.SetForbidden(dropped, false, false);
            }

            return dropped != null;
        }

        private static bool TryDropEquipmentDirect(
            Pawn pawn,
            ThingWithComps equipment,
            IntVec3 dropCell,
            out ThingWithComps dropped)
        {
            dropped = null;
            ThingOwner<ThingWithComps> owner = pawn.equipment.GetDirectlyHeldThings() as ThingOwner<ThingWithComps>;
            if (owner == null)
            {
                return false;
            }

            if (!owner.TryDrop(
                    equipment,
                    dropCell,
                    pawn.Map,
                    ThingPlaceMode.Direct,
                    out dropped,
                    null,
                    null))
            {
                return false;
            }

            if (dropped != null)
            {
                ForbidUtility.SetForbidden(dropped, false, false);
            }

            return dropped != null;
        }

        private static bool TryFindDropCell(
            Map map,
            CellRect footprint,
            IntVec3 origin,
            out IntVec3 cell)
        {
            cell = IntVec3.Invalid;
            if (map == null || !origin.InBounds(map))
            {
                return false;
            }

            int radial = GenRadial.NumCellsInRadius(DropSearchRadius);
            for (int i = 1; i < radial; i++)
            {
                IntVec3 c = origin + GenRadial.RadialPattern[i];
                if (!c.InBounds(map) || footprint.Contains(c))
                {
                    continue;
                }

                if (!c.Standable(map) || c.Fogged(map) || c.GetEdifice(map) != null)
                {
                    continue;
                }

                if (HasNonFilthOccupant(map, c))
                {
                    continue;
                }

                cell = c;
                return true;
            }

            return false;
        }

        private static bool HasNonFilthOccupant(Map map, IntVec3 cell)
        {
            List<Thing> things = cell.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t == null || t.Destroyed || t is Filth)
                {
                    continue;
                }

                return true;
            }

            return false;
        }
    }
}
