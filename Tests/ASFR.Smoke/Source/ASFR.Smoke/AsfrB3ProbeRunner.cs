using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.3 B3 opt-in read-only diagnostic probe.
    /// Activated ONLY when -quicktest -me-asfr-smoke -me-asfr-b3-probe are passed inside the
    /// sandbox save path. Default OFF; makes ZERO modifications to production MindExpansion.Core
    /// or MindExpansion.ASFR behavior (no preference system, no dependency, no auto-petrification).
    ///
    /// Proves and logs four separated stages without double-rolling:
    ///   1) candidates: legal adult visitors + map display stands with registration order
    ///   2) selected:   dual-stand registration-order swap counterexample on JoyGiver_AdmireAsfrStatue
    ///   3) actual_visit: real multi-tick arrival at watch cell for the exact selected Job
    ///   4) completed:  single-pass Admire settlement recorded on the selected statue
    /// </summary>
    public static class AsfrB3ProbeRunner
    {
        public const string Prefix = "[ASFR-B3Probe] ";
        private const float TimeoutSeconds = 180f;

        public static bool Active;
        private static bool finished;
        private static int phase; // 0 setup+order-swap+dispatch, 1 wait visit+complete
        private static float startReal;
        private static int dispatchTick;
        private static Map map;

        private static Pawn visitor;
        private static Pawn subjectA;
        private static Pawn subjectB;
        private static Building_AsfrDisplayStand standA;
        private static Building_AsfrDisplayStand standB;
        private static Thing_AsfrLivingStatue statueA;
        private static Thing_AsfrLivingStatue statueB;
        private static IntVec3 expectedWatchCell;
        private static int pendingBeforeVisit;
        private static int admiredObjBeforeVisit;
        private static bool sawActualVisit;
        private static bool sawCompleted;

        private static int checkTotal;
        private static int checkOk;
        private static int checkFailed;
        private static readonly List<string> failures = new List<string>();

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static string B(bool v)
        {
            return v ? "true" : "false";
        }

        private static void Info(string msg)
        {
            Log.Message(Prefix + msg);
        }

        private static void Check(string name, bool ok, string detail = "")
        {
            checkTotal++;
            if (ok)
            {
                checkOk++;
                Log.Message(Prefix + "B3_PROBE_CHECK name=" + name + " status=PASS"
                    + (string.IsNullOrEmpty(detail) ? string.Empty : " detail=" + detail));
            }
            else
            {
                checkFailed++;
                failures.Add(name + (string.IsNullOrEmpty(detail) ? string.Empty : "(" + detail + ")"));
                Log.Error(Prefix + "B3_PROBE_CHECK name=" + name + " status=FAIL detail=" + detail);
            }
        }

        public static void Begin()
        {
            Active = true;
            finished = false;
            phase = 0;
            startReal = Time.realtimeSinceStartup;
            dispatchTick = 0;
            map = null;
            visitor = null;
            subjectA = null;
            subjectB = null;
            standA = null;
            standB = null;
            statueA = null;
            statueB = null;
            expectedWatchCell = IntVec3.Invalid;
            pendingBeforeVisit = 0;
            admiredObjBeforeVisit = 0;
            sawActualVisit = false;
            sawCompleted = false;
            checkTotal = checkOk = checkFailed = 0;
            failures.Clear();
            Info("begin mode=readonly-probe");
        }

        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void Tick()
        {
            if (!Active || finished) return;
            if (Time.realtimeSinceStartup - startReal > TimeoutSeconds)
            {
                Check("probe_timeout", false, "phase=" + phase);
                Finish();
                return;
            }

            try
            {
                if (phase == 0)
                {
                    map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                    if (map == null || map.mapPawns == null) return;
                    RunProbeSetupAndOrderSwap();
                    return;
                }

                if (phase == 1)
                {
                    MonitorActualVisitAndCompletion();
                }
            }
            catch (Exception ex)
            {
                Log.Error(Prefix + "exception " + ex.GetType().Name + ": " + ex.Message);
                Check("probe_exception", false, ex.GetType().Name + ":" + ex.Message);
                Finish();
            }
        }

        private static void RunProbeSetupAndOrderSwap()
        {
            IntVec3 roomOrigin;
            if (!TryFindClearGalleryOrigin(out roomOrigin))
            {
                Check("gallery_origin_found", false, "no_clear_7x7");
                Finish();
                return;
            }

            BuildIndoorGallery(roomOrigin, 7, 7);
            map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();

            IntVec3 cellStandA = new IntVec3(roomOrigin.x + 2, 0, roomOrigin.z + 3);
            IntVec3 cellStandB = new IntVec3(roomOrigin.x + 4, 0, roomOrigin.z + 3);
            IntVec3 cellVisitor = new IntVec3(roomOrigin.x + 3, 0, roomOrigin.z + 2);

            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand", true);
            ThingDef statueDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingStatue", true);
            ThingDef stuffDef = ThingDefOf.WoodLog;

            standA = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, stuffDef), cellStandA, map, Rot4.South) as Building_AsfrDisplayStand;
            standB = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, stuffDef), cellStandB, map, Rot4.South) as Building_AsfrDisplayStand;
            Check("stands_spawned", standA != null && standB != null, "A=" + (standA != null) + ",B=" + (standB != null));
            if (standA == null || standB == null) { Finish(); return; }
            standA.SetFaction(Faction.OfPlayer);
            standB.SetFaction(Faction.OfPlayer);

            subjectA = SpawnCleanAdultPawn(new IntVec3(roomOrigin.x + 2, 0, roomOrigin.z + 4), "B3SubA");
            subjectB = SpawnCleanAdultPawn(new IntVec3(roomOrigin.x + 4, 0, roomOrigin.z + 4), "B3SubB");
            visitor = SpawnCleanAdultPawn(cellVisitor, "B3Visitor");
            Check("pawns_spawned", subjectA != null && subjectB != null && visitor != null, "ok");
            if (subjectA == null || subjectB == null || visitor == null) { Finish(); return; }

            statueA = ThingMaker.MakeThing(statueDef) as Thing_AsfrLivingStatue;
            statueB = ThingMaker.MakeThing(statueDef) as Thing_AsfrLivingStatue;
            bool accepted = statueA != null && statueB != null
                && statueA.TryAcceptPawn(subjectA, "MEASFR_Marble", AsfrSolidificationRules.SourceDebugKey, "b3-probe")
                && statueB.TryAcceptPawn(subjectB, "MEASFR_Gold", AsfrSolidificationRules.SourceDebugKey, "b3-probe");
            Check("statues_accepted", accepted, "A=Marble,B=Gold");
            if (!accepted) { Finish(); return; }

            Thing placedA, placedB;
            bool placed = GenPlace.TryPlaceThing(statueA, standA.Position, map, ThingPlaceMode.Direct, out placedA)
                && GenPlace.TryPlaceThing(statueB, standB.Position, map, ThingPlaceMode.Direct, out placedB);
            Check("statues_placed", placed, "ok");
            if (!placed) { Finish(); return; }

            standA.BindDisplayedStatue(statueA, "b3-probe");
            standB.BindDisplayedStatue(statueB, "b3-probe");

            Room roomA = standA.GetRoom();
            Room roomB = standB.GetRoom();
            Check("stands_indoor_same_room",
                roomA != null && !roomA.PsychologicallyOutdoors && roomA == roomB,
                "outdoors=" + B(roomA == null || roomA.PsychologicallyOutdoors));

            // Stage 1: Log candidates (eligible adult visitors + registered stands)
            int eligibleVisitors = 0;
            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
            for (int i = 0; i < colonists.Count; i++)
            {
                if (MindExpansionEligibility.IsEligibleAdult(colonists[i]))
                {
                    eligibleVisitors++;
                }
            }

            IReadOnlyList<Building_AsfrDisplayStand> standsBefore = Building_AsfrDisplayStand.GetStandsOnMap(map);
            Info("B3_STAGE stage=candidates eligibleVisitors=" + eligibleVisitors
                + " mapStands=" + standsBefore.Count
                + " orderBefore=" + FormatStandOrder(standsBefore));
            Check("stage_candidates_logged", eligibleVisitors >= 1 && standsBefore.Count >= 2,
                "visitors=" + eligibleVisitors + ",stands=" + standsBefore.Count);

            // Stage 2: Dual-stand registration-order swap counterexample on real JoyGiver_AdmireAsfrStatue
            JoyGiverDef joyDef = DefDatabase<JoyGiverDef>.GetNamed("MEASFR_AdmireDisplayStatue", true);
            JoyGiver_AdmireAsfrStatue giver = joyDef.Worker as JoyGiver_AdmireAsfrStatue;
            Check("joy_giver_resolved", giver != null, joyDef.defName);
            if (giver == null) { Finish(); return; }

            Job jobBefore = giver.TryGiveJob(visitor);
            Building_AsfrDisplayStand selectedBefore = jobBefore != null ? jobBefore.targetA.Thing as Building_AsfrDisplayStand : null;
            Info("B3_STAGE stage=selected_before_swap standId=" + StandTag(selectedBefore)
                + " material=" + MaterialOf(selectedBefore)
                + " watchCell=" + (jobBefore != null ? jobBefore.targetB.Cell.ToString() : "none"));

            // Swap registration order ONLY (keep exact map coordinates and materials identical)
            IntVec3 posA = standA.Position;
            standA.DeSpawn(DestroyMode.Vanish);
            GenSpawn.Spawn(standA, posA, map, Rot4.South);
            standA.SetFaction(Faction.OfPlayer);
            standA.BindDisplayedStatue(statueA, "b3-probe-swap");

            IReadOnlyList<Building_AsfrDisplayStand> standsAfter = Building_AsfrDisplayStand.GetStandsOnMap(map);
            Job jobAfter = giver.TryGiveJob(visitor);
            Building_AsfrDisplayStand selectedAfter = jobAfter != null ? jobAfter.targetA.Thing as Building_AsfrDisplayStand : null;
            Info("B3_STAGE stage=selected_after_swap orderAfter=" + FormatStandOrder(standsAfter)
                + " standId=" + StandTag(selectedAfter)
                + " material=" + MaterialOf(selectedAfter)
                + " watchCell=" + (jobAfter != null ? jobAfter.targetB.Cell.ToString() : "none"));

            bool swapFlippedSelection = ReferenceEquals(selectedBefore, standA) && ReferenceEquals(selectedAfter, standB);
            Check("order_swap_counterexample_proven", swapFlippedSelection,
                "before=" + StandTag(selectedBefore) + "(" + MaterialOf(selectedBefore)
                + ") after=" + StandTag(selectedAfter) + "(" + MaterialOf(selectedAfter) + ")");

            if (jobAfter == null || selectedAfter == null)
            {
                Check("selected_job_dispatched", false, "jobAfter_null");
                Finish();
                return;
            }

            // Stage 3/4 handoff: execute the EXACT selected job without double-rolling
            expectedWatchCell = jobAfter.targetB.Cell;
            pendingBeforeVisit = statueB.PendingExperience != null ? statueB.PendingExperience.totalCount : 0;
            admiredObjBeforeVisit = CountObjectiveEvents(statueB, "MEASFR_StatueEvt_Admired");
            bool took = visitor.jobs != null && visitor.jobs.TryTakeOrderedJob(jobAfter, JobTag.Misc);
            Check("selected_job_dispatched_no_reroll", took, "target=" + StandTag(selectedAfter));
            dispatchTick = Now();
            phase = 1;
        }

        private static void MonitorActualVisitAndCompletion()
        {
            int elapsed = Now() - dispatchTick;
            Job cur = visitor != null ? visitor.CurJob : null;
            if (!sawActualVisit
                && cur != null
                && cur.def != null
                && string.Equals(cur.def.defName, AsfrSolidificationRules.AdmireSealedJobDefName, StringComparison.Ordinal)
                && visitor.Position == expectedWatchCell)
            {
                sawActualVisit = true;
                Info("B3_STAGE stage=actual_visit visitor=" + visitor.thingIDNumber
                    + " cell=" + visitor.Position
                    + " standId=" + StandTag(standB)
                    + " elapsedTicks=" + elapsed);
            }

            // Per B12 rules, silent Admire records objective event MEASFR_StatueEvt_Admired
            // and must NOT consume subjective PendingExperience slots (pendingDelta stays 0).
            int admiredObjNow = CountObjectiveEvents(statueB, "MEASFR_StatueEvt_Admired");
            int pendingNow = statueB != null && statueB.PendingExperience != null
                ? statueB.PendingExperience.totalCount
                : 0;
            if (!sawCompleted && admiredObjNow > admiredObjBeforeVisit)
            {
                sawCompleted = true;
                int admiredDelta = admiredObjNow - admiredObjBeforeVisit;
                int pendingDelta = pendingNow - pendingBeforeVisit;
                Info("B3_STAGE stage=completed visitor=" + visitor.thingIDNumber
                    + " standId=" + StandTag(standB)
                    + " admiredObjBefore=" + admiredObjBeforeVisit
                    + " admiredObjAfter=" + admiredObjNow
                    + " pendingBefore=" + pendingBeforeVisit
                    + " pendingAfter=" + pendingNow
                    + " elapsedTicks=" + elapsed);
                Check("stage_actual_visit_observed", sawActualVisit, "cell=" + expectedWatchCell);
                Check("stage_completed_single_pass", admiredDelta == 1 && pendingDelta == 0,
                    "admiredObjDelta=" + admiredDelta + ",pendingDelta=" + pendingDelta);
                Finish();
                return;
            }

            if (elapsed > 1200)
            {
                Check("stage_actual_visit_observed", sawActualVisit, "timeout_elapsed=" + elapsed);
                Check("stage_completed_single_pass", sawCompleted,
                    "admiredObjDelta=" + (admiredObjNow - admiredObjBeforeVisit)
                    + ",pendingDelta=" + (pendingNow - pendingBeforeVisit));
                Finish();
            }
        }

        private static int CountObjectiveEvents(Thing_AsfrLivingStatue statue, string eventKey)
        {
            if (statue == null || statue.ObjectiveHistory == null || string.IsNullOrEmpty(eventKey))
            {
                return 0;
            }

            int count = 0;
            IReadOnlyList<AsfrStatueHistoryEntry> hist = statue.ObjectiveHistory;
            for (int i = 0; i < hist.Count; i++)
            {
                if (hist[i] != null && string.Equals(hist[i].eventKey, eventKey, StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }

        private static bool TryFindClearGalleryOrigin(out IntVec3 origin)
        {
            origin = IntVec3.Invalid;
            IntVec3 center = map.Center;
            for (int r = 0; r <= 40; r += 3)
            {
                for (int dx = -r; dx <= r; dx += 3)
                {
                    for (int dz = -r; dz <= r; dz += 3)
                    {
                        IntVec3 cand = new IntVec3(center.x + dx, 0, center.z + dz);
                        if (IsAreaUsable(cand, 7, 7))
                        {
                            origin = cand;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool IsAreaUsable(IntVec3 origin, int width, int height)
        {
            for (int x = 0; x < width; x++)
            {
                for (int z = 0; z < height; z++)
                {
                    IntVec3 c = new IntVec3(origin.x + x, 0, origin.z + z);
                    if (!c.InBounds(map) || c.Fogged(map)) return false;
                    TerrainDef t = c.GetTerrain(map);
                    if (t == null || !t.affordances.Contains(TerrainAffordanceDefOf.Medium)) return false;
                    if (c.GetFirstBuilding(map) != null || c.GetFirstPawn(map) != null) return false;
                }
            }

            return true;
        }

        private static void BuildIndoorGallery(IntVec3 origin, int width, int height)
        {
            ThingDef wallDef = ThingDefOf.Wall;
            ThingDef stuff = ThingDefOf.WoodLog;
            for (int x = 0; x < width; x++)
            {
                for (int z = 0; z < height; z++)
                {
                    IntVec3 c = new IntVec3(origin.x + x, 0, origin.z + z);
                    List<Thing> things = new List<Thing>(c.GetThingList(map));
                    for (int i = 0; i < things.Count; i++)
                    {
                        if (things[i] != null && !(things[i] is Pawn) && things[i].def.destroyable)
                        {
                            things[i].Destroy(DestroyMode.Vanish);
                        }
                    }

                    bool isBorder = x == 0 || z == 0 || x == width - 1 || z == height - 1;
                    if (isBorder)
                    {
                        Thing w = ThingMaker.MakeThing(wallDef, stuff);
                        w.SetFaction(Faction.OfPlayer);
                        GenSpawn.Spawn(w, c, map);
                    }

                    map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                }
            }
        }

        private static Pawn SpawnCleanAdultPawn(IntVec3 cell, string nick)
        {
            PawnGenerationRequest req = new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                -1,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false,
                canGeneratePawnRelations: false,
                mustBeCapableOfViolence: false,
                colonistRelationChanceFactor: 0f,
                forceAddFreeWarmLayerIfNeeded: false,
                allowGay: true,
                allowPregnant: false,
                allowFood: true,
                allowAddictions: false,
                inhabitant: false,
                certainlyBeenInCryptosleep: false,
                forceRedressWorldPawnIfFormerColonist: false,
                worldPawnFactionDoesntMatter: false,
                biocodeWeaponChance: 0f,
                biocodeApparelChance: 0f,
                extraPawnForExtraRelationChance: null,
                relationWithExtraPawnChanceFactor: 0f,
                validatorPreGear: null,
                validatorPostGear: null,
                forcedTraits: null,
                prohibitedTraits: null,
                minChanceToRedressWorldPawn: null,
                fixedBiologicalAge: 28f,
                fixedChronologicalAge: 28f);
            Pawn p = PawnGenerator.GeneratePawn(req);
            if (p != null)
            {
                p.Name = new NameTriple(nick, nick, "Probe");
                GenSpawn.Spawn(p, cell, map);
            }

            return p;
        }

        private static string FormatStandOrder(IReadOnlyList<Building_AsfrDisplayStand> list)
        {
            if (list == null || list.Count == 0) return "none";
            List<string> parts = new List<string>();
            for (int i = 0; i < list.Count; i++)
            {
                Building_AsfrDisplayStand s = list[i];
                parts.Add(i.ToString(CultureInfo.InvariantCulture) + ":" + StandTag(s) + "(" + MaterialOf(s) + ")");
            }

            return string.Join("->", parts.ToArray());
        }

        private static string StandTag(Building_AsfrDisplayStand s)
        {
            if (s == null) return "null";
            if (ReferenceEquals(s, standA)) return "standA#" + s.thingIDNumber;
            if (ReferenceEquals(s, standB)) return "standB#" + s.thingIDNumber;
            return "stand#" + s.thingIDNumber;
        }

        private static string MaterialOf(Building_AsfrDisplayStand s)
        {
            if (s == null || s.DisplayedStatue == null) return "none";
            return s.DisplayedStatue.MaterialDefName ?? "unknown";
        }

        private static void Finish()
        {
            if (finished) return;
            finished = true;
            Active = false;
            bool ok = checkFailed == 0 && checkTotal > 0;
            Info("B3_PROBE_SUMMARY checksTotal=" + checkTotal
                + " checksOk=" + checkOk
                + " checksFailed=" + checkFailed
                + " failures=" + (failures.Count == 0 ? "none" : string.Join(";", failures.ToArray())));
            string line = Prefix + "RESULT=" + (ok ? "PASS" : "FAIL");
            if (ok) Log.Message(line); else Log.Error(line);
            SmokeRunner.EndB3Probe();
        }
    }
}
