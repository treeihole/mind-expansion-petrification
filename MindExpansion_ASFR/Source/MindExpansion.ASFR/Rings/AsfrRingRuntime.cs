using System;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    internal static class AsfrRingRuntime
    {
        /// <summary>
        /// Extension point for isolated QA to make the ring offer itself explicitly
        /// unacceptable. Null in play, where a powered, supported ring with a supported
        /// material is acceptable as an activity and consent still requires the pure
        /// willingness rule to accept.
        /// </summary>
        internal static Func<Pawn, Building_AsfrSolidificationRing, string, bool> RingOfferAcceptableHook { get; set; }

        internal static bool TryGetHardEligibilityReason(Pawn pawn, out string reasonKey)
        {
            reasonKey = null;
            if (pawn == null)
            {
                reasonKey = AsfrRingRules.ReasonNotPlayerColonist;
                return false;
            }

            AsfrRingEligibilityInput input = new AsfrRingEligibilityInput();
            input.IsPlayerColonist = pawn.IsColonistPlayerControlled;
            input.IsAlive = !pawn.Dead && !pawn.Destroyed;
            input.IsAdult = MindExpansionEligibility.IsEligibleAdult(pawn);
            input.IsHostile = pawn.HostileTo(Faction.OfPlayer);
            input.InMentalState = pawn.InMentalState;
            input.IsDrafted = pawn.Drafted;
            input.IsCarried = pawn.ParentHolder is Pawn_CarryTracker;
            input.IsOnMap = pawn.Spawned && pawn.Map != null;
            input.IsDowned = pawn.Downed;
            input.IsAwake = input.IsAlive
                && pawn.health != null
                && pawn.health.capacities != null
                && pawn.health.capacities.CanBeAwake
                && RestUtility.Awake(pawn);
            input.CanMove = input.IsAlive
                && pawn.health != null
                && pawn.health.capacities != null
                && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Moving);
            input.CanManipulate = input.IsAlive
                && pawn.health != null
                && pawn.health.capacities != null
                && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation);

            Hediff_AsfrSolidification solid = null;
            if (input.IsAlive && pawn.health != null && pawn.health.hediffSet != null)
            {
                AsfrApi.TryGet(pawn, out solid);
            }

            input.HasSolidification = solid != null;
            input.IsRecovering = solid != null && solid.IsRecovering;
            return AsfrRingRules.TryEvaluateHardEligibility(input, out reasonKey);
        }

        internal static bool IsPowered(Building_AsfrSolidificationRing ring)
        {
            if (ring == null || ring.Destroyed || !ring.Spawned || ring.Map == null)
            {
                return false;
            }

            CompPowerTrader power = ring.GetComp<CompPowerTrader>();
            return power != null && power.PowerOn;
        }

        internal static AsfrRingPlacementInput ProbePlacement(
            Map map,
            IntVec3 loc,
            Rot4 rot,
            Thing ignored,
            Pawn allowedRequester = null)
        {
            AsfrRingPlacementInput input = new AsfrRingPlacementInput();
            if (map == null || !loc.InBounds(map) || !rot.IsValid)
            {
                return input;
            }

            CellRect footprint = AsfrRingGeometry.Footprint(loc, rot);
            input.AllFootprintCellsInBounds = footprint.InBounds(map);
            if (!input.AllFootprintCellsInBounds)
            {
                return input;
            }

            input.AllFootprintCellsWalkable = true;
            input.AllFootprintCellsUnfogged = true;
            input.AnyFootprintCellOccupied = false;
            foreach (IntVec3 cell in footprint)
            {
                if (!cell.Walkable(map))
                {
                    input.AllFootprintCellsWalkable = false;
                }

                if (cell.Fogged(map))
                {
                    input.AllFootprintCellsUnfogged = false;
                }

                List<Thing> here = cell.GetThingList(map);
                for (int i = 0; i < here.Count; i++)
                {
                    Thing t = here[i];
                    if (t == null
                        || t.Destroyed
                        || ReferenceEquals(t, ignored)
                        || IsLegalCoexistingCable(t)
                        || (allowedRequester != null && ReferenceEquals(t, allowedRequester)))
                    {
                        continue;
                    }

                    if (IsOccupancyBlocker(t))
                    {
                        input.AnyFootprintCellOccupied = true;
                    }
                }
            }

            IntVec3 supportA;
            IntVec3 supportB;
            if (!AsfrRingGeometry.TryGetSupportCells(loc, rot, out supportA, out supportB))
            {
                return input;
            }

            bool wallA;
            bool doorA;
            bool wallB;
            bool doorB;
            ClassifySupportCell(supportA, map, out wallA, out doorA);
            ClassifySupportCell(supportB, map, out wallB, out doorB);
            input.SupportValidWallCount = (wallA ? 1 : 0) + (wallB ? 1 : 0);
            input.SupportSideHasDoor = doorA || doorB;

            // Other sides are diagnostic only ("wrong facing"); they never add support.
            // Check the two outer cells of each of the other three cardinal sides;
            // diagonal corner cells are not sides and cannot explain a wrong facing.
            for (int dir = 0; dir < 4; dir++)
            {
                if (dir == rot.AsInt)
                {
                    continue;
                }

                IntVec3 otherA;
                IntVec3 otherB;
                if (!AsfrRingGeometry.TryGetOuterSideCells(
                        footprint,
                        dir,
                        loc.y,
                        out otherA,
                        out otherB))
                {
                    continue;
                }

                bool wallOtherA;
                bool doorOtherA;
                bool wallOtherB;
                bool doorOtherB;
                ClassifySupportCell(otherA, map, out wallOtherA, out doorOtherA);
                ClassifySupportCell(otherB, map, out wallOtherB, out doorOtherB);
                if ((wallOtherA && !doorOtherA) || (wallOtherB && !doorOtherB))
                {
                    input.AnyOtherSideHasValidWall = true;
                    break;
                }
            }

            return input;
        }

        /// <summary>
        /// Vanilla power conduits (ordinary, hidden and waterproof) are legal under
        /// other buildings. Only finished conduit Buildings are exempt; conduit
        /// blueprints/frames still follow the ordinary footprint rules below.
        /// </summary>
        internal static bool IsLegalCoexistingCable(Thing thing)
        {
            Building building = thing as Building;
            return building != null
                && !building.Destroyed
                && building.def != null
                && building.def.building != null
                && building.def.building.isPowerConduit;
        }

        internal static bool IsOccupancyBlocker(Thing thing)
        {
            return thing is Building
                || thing is Blueprint_Build
                || thing is Frame
                || thing is Thing_AsfrLivingStatue
                || thing is Pawn;
        }

        private static void ClassifySupportCell(
            IntVec3 cell,
            Map map,
            out bool validWall,
            out bool hasDoor)
        {
            validWall = false;
            hasDoor = false;
            List<Thing> things = cell.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Building b = things[i] as Building;
                if (b == null || b.Destroyed || b.def == null || b.def.building == null)
                {
                    continue;
                }

                if (b is Building_Door)
                {
                    hasDoor = true;
                    continue;
                }

                if (b.def.building.isWall && b.def.building.supportsWallAttachments)
                {
                    validWall = true;
                }
            }
        }

        internal static bool ValidateSite(
            Building_AsfrSolidificationRing ring,
            out string reasonKey,
            Pawn allowedRequester = null)
        {
            reasonKey = null;
            if (ring == null || ring.Destroyed || !ring.Spawned || ring.Map == null)
            {
                reasonKey = AsfrRingRules.ReasonNoRing;
                return false;
            }

            AsfrRingPlacementInput site = ProbePlacement(
                ring.Map,
                ring.Position,
                ring.Rotation,
                ring,
                allowedRequester);
            if (!AsfrRingPlacementRules.TryEvaluate(site, out reasonKey))
            {
                return false;
            }

            if (!IsPowered(ring))
            {
                reasonKey = AsfrRingRules.ReasonNoPower;
                return false;
            }

            return true;
        }

        internal static bool IsFootprintOpen(
            Building_AsfrSolidificationRing ring,
            Pawn allowedRequester,
            out string reasonKey)
        {
            reasonKey = null;
            if (ring == null || !ring.Spawned || ring.Map == null)
            {
                reasonKey = AsfrRingRules.ReasonNoRing;
                return false;
            }

            CellRect footprint = AsfrRingGeometry.Footprint(ring.Position, ring.Rotation);
            foreach (IntVec3 cell in footprint)
            {
                List<Thing> things = cell.GetThingList(ring.Map);
                for (int i = 0; i < things.Count; i++)
                {
                    Thing t = things[i];
                    if (t == null
                        || t.Destroyed
                        || ReferenceEquals(t, ring)
                        || IsLegalCoexistingCable(t))
                    {
                        continue;
                    }

                    if (t is Pawn)
                    {
                        if (!ReferenceEquals(t, allowedRequester))
                        {
                            reasonKey = AsfrRingRules.ReasonCenterOccupied;
                            return false;
                        }

                        continue;
                    }

                    if (t is Thing_AsfrLivingStatue)
                    {
                        reasonKey = AsfrRingRules.ReasonCenterOccupied;
                        return false;
                    }

                    if (t is Building || t is Blueprint_Build || t is Frame)
                    {
                        reasonKey = AsfrRingRules.ReasonOverlapBuilding;
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Pick and lock the first (CellRect enumeration order) standable, unfogged
        /// footprint cell that is free of blockers and reachable by the requester.
        /// This is a real cell, not the root and not the visual pad centre.
        /// </summary>
        internal static bool TrySelectWorkCell(
            Building_AsfrSolidificationRing ring,
            Pawn requester,
            out IntVec3 workCell,
            out string reasonKey)
        {
            workCell = IntVec3.Invalid;
            reasonKey = null;
            if (ring == null
                || requester == null
                || ring.Destroyed
                || !ring.Spawned
                || ring.Map == null
                || !requester.Spawned
                || requester.Map != ring.Map)
            {
                reasonKey = AsfrRingRules.ReasonOffMap;
                return false;
            }

            Map map = ring.Map;
            CellRect footprint = AsfrRingGeometry.Footprint(ring.Position, ring.Rotation);
            if (!footprint.InBounds(map))
            {
                reasonKey = AsfrRingRules.ReasonWrongMap;
                return false;
            }

            foreach (IntVec3 cell in footprint)
            {
                if (!cell.Walkable(map) || cell.Fogged(map))
                {
                    continue;
                }

                if (!IsCellOpenForWork(ring, requester, cell, out reasonKey))
                {
                    continue;
                }

                if (!requester.CanReach(cell, PathEndMode.OnCell, Danger.Some))
                {
                    continue;
                }

                workCell = cell;
                reasonKey = null;
                return true;
            }

            reasonKey = AsfrRingRules.ReasonNoWorkCell;
            return false;
        }

        internal static bool IsCellOpenForWork(
            Building_AsfrSolidificationRing ring,
            Pawn requester,
            IntVec3 cell,
            out string reasonKey)
        {
            reasonKey = null;
            if (ring == null || ring.Map == null || !cell.InBounds(ring.Map))
            {
                reasonKey = AsfrRingRules.ReasonWrongMap;
                return false;
            }

            List<Thing> things = cell.GetThingList(ring.Map);
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t == null
                    || t.Destroyed
                    || ReferenceEquals(t, ring)
                    || IsLegalCoexistingCable(t)
                    || (requester != null && ReferenceEquals(t, requester)))
                {
                    continue;
                }

                if (t is Pawn || t is Thing_AsfrLivingStatue)
                {
                    reasonKey = AsfrRingRules.ReasonCenterOccupied;
                    return false;
                }

                if (t is Building || t is Blueprint_Build || t is Frame)
                {
                    reasonKey = AsfrRingRules.ReasonOverlapBuilding;
                    return false;
                }
            }

            return true;
        }

        internal static bool TryPreflightGear(Pawn requester, Map map, IntVec3 center, out string reasonKey)
        {
            reasonKey = null;
            List<AsfrGearReleaseEntry> planned = new List<AsfrGearReleaseEntry>();
            AsfrGearRelease.CaptureTargets(requester, planned);
            for (int i = 0; i < planned.Count; i++)
            {
                Thing held = AsfrGearRelease.FindHeld(requester, planned[i]);
                if (held == null)
                {
                    continue;
                }

                if (!AsfrGearRelease.HasCandidateDropCell(held, map, center))
                {
                    reasonKey = AsfrRingRules.ReasonNoGearDropCell;
                    return false;
                }
            }

            return true;
        }

        internal static bool TryEvaluateWillingness(
            Pawn requester,
            Building_AsfrSolidificationRing ring,
            string materialDefName,
            out string reasonKey,
            out float joyLevel)
        {
            reasonKey = null;
            joyLevel = 0f;
            Need_Joy joy = requester != null && requester.needs != null ? requester.needs.joy : null;
            if (joy == null)
            {
                reasonKey = AsfrRingRules.ReasonCannotAct;
                return false;
            }

            joyLevel = joy.CurLevel;
            bool acceptable = RingOfferAcceptableHook == null
                || RingOfferAcceptableHook(requester, ring, materialDefName);
            AsfrRingWillingnessProbeResult probe;
            try
            {
                probe = AsfrRingWillingnessProbe.Probe(requester);
            }
            catch (Exception ex)
            {
                probe = new AsfrRingWillingnessProbeResult
                {
                    HasAcceptableOrdinaryJoy = false,
                    Failed = true,
                    FailureDetail = "Unexpected probe wrapper exception="
                        + ex.GetType().Name + ": " + ex.Message
                };
            }

            if (probe.Failed)
            {
                Log.Error("[ASFR] Ring willingness probe failed for "
                    + (requester.LabelShort ?? "?") + " (pawnId="
                    + requester.thingIDNumber + "): " + probe.FailureDetail
                    + ". Request aborted; exception is not treated as absence of ordinary joy.");
            }

            AsfrRingConsentInput input = new AsfrRingConsentInput
            {
                JoyLevel = joyLevel,
                HasAcceptableOrdinaryJoy = probe.HasAcceptableOrdinaryJoy,
                RingOfferAcceptable = acceptable,
                WillingnessProbeFailed = probe.Failed
            };
            AsfrRingConsentDecision decision = AsfrRingRules.EvaluateConsent(input);
            reasonKey = decision.ReasonKey;
            return decision.Accepted;
        }
    }
}
