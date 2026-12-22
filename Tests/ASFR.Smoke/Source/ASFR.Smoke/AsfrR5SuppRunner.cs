using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 R5 Supplemental Integrated QA Runner (Isolated Chinese Simplified UI + 37-A/B/C/D Gaps):
    ///   -me-asfr-r5-supp-live  :
    ///     1) Chinese full-text inspect verification (statue, stand, round-trip+30x Observed) + 3 real UI screenshots
    ///     2) Real continuous dwell > 4320 ticks (4400 real ticks -> Observed == 1)
    ///     3) Mid-dwell (2 samples) + post-record Scribe save for COLD1
    ///     4) 37-A/C controls: through-wall blocked, cross-room walk-in, mid-watch occlusion,
    ///        same-material exhibit swap, dual-stand B3 attitude reversal, real Touch once, animal beauty control
    ///   -me-asfr-r5-supp-cold1 :
    ///     1) Post-record long-dwell observer stays deduped (0 duplicate)
    ///     2) Mid-dwell observer finishes 3rd sample (+1 once)
    ///     3) Two same-name visitors (distinct pawn IDs) interleaved (+2)
    ///     4) Real leave & return (+1)
    /// </summary>
    public static class AsfrR5SuppRunner
    {
        private const string Prefix = "[ASFR-R5-SUPP] ";
        public const string SaveCold1 = "ME_R5_Supp_Cold1";
        private const string MarkerFile = "ASFR_R5_Supp_Marker.txt";

        private enum Phase
        {
            WaitReady,
            SetupAndLiveFacts,
            WaitRealAdmire,
            WaitFirstObserved,
            ShotStatue,
            ShotStand,
            ShotRoundTrip,
            RunControlsStart,
            WaitCrossRoomAdmire,
            StartOcclusionTest,
            WaitOcclusionAbort,
            StartSwapTest,
            WaitSwapAbort,
            StartTouchTest,
            WaitTouchDone,
            RunInstantControls,
            WaitLongDwell4400,
            WaitMidDwell2Samples,
            SaveCold1Phase,

            Cold1_VerifyStart,
            Cold1_WaitMidDwellFinish,
            Cold1_SameNameInterleave,
            Cold1_LeaveRoom,
            Cold1_ReturnRoom,
            Finish,
            Done
        }

        private static bool started;
        private static bool finished;
        private static bool isCold1;
        private static bool coldLoaded;
        private static int pass;
        private static int fail;
        private static Phase phase;
        private static int phaseTick;
        private static int shotFrames;
        private static string shotsDir;
        private static Map map;
        private static IntVec3 roomCenter;

        // Primary exhibition objects
        private static Building_AsfrDisplayStand mainStand;
        private static Thing_AsfrLivingStatue mainStatue;
        private static Thing_AsfrLivingStatue rtStatue;
        private static Pawn rtPawn;
        private static Pawn admireViewer;
        private static Pawn longDwellObserver;
        private static int longDwellStartTick;
        private static int longDwellObsBaseline;
        private static Pawn midDwellObserver;
        private static int obsAtSave;

        // Controls
        private static Pawn crossViewer;
        private static int crossAdmireBefore;
        private static Pawn occlViewer;
        private static Building occlWall;
        private static bool occlPlaced;
        private static int occlAdmireBefore;
        private static Pawn swapViewer;
        private static Thing_AsfrLivingStatue swapStatueB;
        private static bool swapDone;
        private static int swapAdmireABefore;
        private static int swapAdmireBBefore;
        private static Pawn touchActor;
        private static Thing_AsfrLivingStatue touchStatue;
        private static int touchPendBefore;

        // Cold1 state
        private static string mMainStatueUid;
        private static int mObsAtSave;
        private static Pawn sameName1;
        private static Pawn sameName2;
        private static int obsBeforeSameName;
        private static int obsBeforeLeaveReturn;

        private static int Now() => Find.TickManager != null ? Find.TickManager.TicksGame : 0;

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok) pass++; else fail++;
            string line = Prefix + (ok ? "CHECK PASS " : "CHECK FAIL ") + name
                + (string.IsNullOrEmpty(detail) ? "" : " | " + detail);
            if (ok) Log.Message(line); else Log.Error(line);
        }

        private static void Info(string tag, string detail)
        {
            Log.Message(Prefix + "INFO " + tag + " | " + detail);
        }

        public static bool CanAutoLoadCold1()
        {
            return File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveCold1 + ".rws"))
                && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile));
        }

        public static void BeginLive()
        {
            started = true; finished = false; isCold1 = false; coldLoaded = false;
            pass = 0; fail = 0;
            phase = Phase.WaitReady;
            phaseTick = Now();
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R5SuppShots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=R5-Supp-ZH-Live lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
        }

        public static void BeginCold1()
        {
            started = true; finished = false; isCold1 = true; coldLoaded = false;
            pass = 0; fail = 0;
            phase = Phase.Cold1_VerifyStart;
            phaseTick = Now();
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R5SuppShots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=R5-Supp-ZH-Cold1 lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
        }

        public static void OnColdLoaded()
        {
            if (!isCold1 || finished) return;
            coldLoaded = true;
            phaseTick = Now();
            Log.Message(Prefix + "COLD_LOADED tick=" + phaseTick);
        }

        public static void Update()
        {
            if (!started || finished || Find.TickManager == null) return;
            if (phase == Phase.ShotStatue || phase == Phase.ShotStand || phase == Phase.ShotRoundTrip)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                shotFrames++;
                string fileName = phase == Phase.ShotStatue ? "R5_ZH_Statue_Inspect.png"
                    : phase == Phase.ShotStand ? "R5_ZH_Stand_Inspect.png"
                    : "R5_ZH_RoundTrip_History.png";
                string fullPath = Path.Combine(shotsDir, fileName);
                if (shotFrames == 8)
                {
                    ScreenCapture.CaptureScreenshot(fullPath);
                }
                else if (shotFrames >= 18)
                {
                    bool ready = File.Exists(fullPath) && new FileInfo(fullPath).Length > 2000;
                    if (ready || shotFrames >= 90)
                    {
                        Check("R5_ZH_SHOT_" + phase.ToString().ToUpperInvariant(), ready,
                            "file=" + fileName + " bytes=" + (ready ? new FileInfo(fullPath).Length : 0));
                        shotFrames = 0;
                        if (phase == Phase.ShotStatue)
                        {
                            FocusAndSelect(mainStand);
                            phase = Phase.ShotStand;
                        }
                        else if (phase == Phase.ShotStand)
                        {
                            FocusAndSelect(rtStatue);
                            phase = Phase.ShotRoundTrip;
                        }
                        else
                        {
                            if (Find.Selector != null) Find.Selector.ClearSelection();
                            if (rtStatue != null && !rtStatue.Destroyed) rtStatue.Destroy(DestroyMode.Vanish);
                            if (rtPawn != null && !rtPawn.Destroyed) rtPawn.Destroy(DestroyMode.Vanish);
                            phase = Phase.RunControlsStart;
                            phaseTick = Now();
                        }
                    }
                }
                return;
            }

            Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
        }

        public static void Tick()
        {
            if (!started || finished) return;
            if (isCold1 && !coldLoaded) return;
            try
            {
                switch (phase)
                {
                    case Phase.WaitReady:
                        if (Now() - phaseTick < 15) return;
                        phase = Phase.SetupAndLiveFacts;
                        break;
                    case Phase.SetupAndLiveFacts: StepSetupAndLiveFacts(); break;
                    case Phase.WaitRealAdmire: StepWaitRealAdmire(); break;
                    case Phase.WaitFirstObserved: StepWaitFirstObserved(); break;
                    case Phase.RunControlsStart: StepRunControlsStart(); break;
                    case Phase.WaitCrossRoomAdmire: StepWaitCrossRoomAdmire(); break;
                    case Phase.StartOcclusionTest: StepStartOcclusionTest(); break;
                    case Phase.WaitOcclusionAbort: StepWaitOcclusionAbort(); break;
                    case Phase.StartSwapTest: StepStartSwapTest(); break;
                    case Phase.WaitSwapAbort: StepWaitSwapAbort(); break;
                    case Phase.StartTouchTest: StepStartTouchTest(); break;
                    case Phase.WaitTouchDone: StepWaitTouchDone(); break;
                    case Phase.RunInstantControls: StepRunInstantControls(); break;
                    case Phase.WaitLongDwell4400: StepWaitLongDwell4400(); break;
                    case Phase.WaitMidDwell2Samples: StepWaitMidDwell2Samples(); break;
                    case Phase.SaveCold1Phase: StepSaveCold1(); break;

                    case Phase.Cold1_VerifyStart:
                        if (Now() - phaseTick < 20) return;
                        StepCold1VerifyStart();
                        break;
                    case Phase.Cold1_WaitMidDwellFinish: StepCold1WaitMidDwellFinish(); break;
                    case Phase.Cold1_SameNameInterleave: StepCold1SameNameInterleave(); break;
                    case Phase.Cold1_LeaveRoom: StepCold1LeaveRoom(); break;
                    case Phase.Cold1_ReturnRoom: StepCold1ReturnRoom(); break;
                    case Phase.Finish: Finish(); break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL EXCEPTION phase=" + phase + " | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        private static void FocusAndSelect(Thing target)
        {
            if (target == null || !target.Spawned) return;
            if (Find.CameraDriver != null)
            {
                Find.CameraDriver.JumpToCurrentMapLoc(target.Position.ToVector3Shifted());
                Find.CameraDriver.SetRootPosAndSize(target.Position.ToVector3Shifted(), 8.5f);
            }
            if (Find.Selector != null)
            {
                Find.Selector.ClearSelection();
                Find.Selector.Select(target, false, false);
            }
        }

        private static int CountEvent(Thing_AsfrLivingStatue st, string key)
        {
            return st != null && st.ObjectiveHistory != null
                ? st.ObjectiveHistory.Count(e => e != null && e.eventKey == key)
                : 0;
        }

        private static void ClearAndBuildGallery(IntVec3 center, int halfSize)
        {
            ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            for (int dz = -halfSize - 4; dz <= halfSize + 4; dz++)
            {
                for (int dx = -halfSize - 4; dx <= halfSize + 4; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    foreach (Thing t in c.GetThingList(map).ToList())
                    {
                        if (t is Pawn) continue;
                        if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                    }
                    map.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                    if (Math.Abs(dx) <= halfSize && Math.Abs(dz) <= halfSize)
                    {
                        map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                    }
                    else if (map.roofGrid != null && map.roofGrid.Roofed(c))
                    {
                        map.roofGrid.SetRoof(c, null);
                    }
                }
            }

            for (int dz = -halfSize; dz <= halfSize; dz++)
            {
                for (int dx = -halfSize; dx <= halfSize; dx++)
                {
                    if (Math.Abs(dx) != halfSize && Math.Abs(dz) != halfSize) continue;
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    bool isDoor = dx == halfSize && dz == 0;
                    Thing b = ThingMaker.MakeThing(isDoor ? ThingDefOf.Door : ThingDefOf.Wall, marbleBlocks);
                    b.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(b, c, map);
                }
            }

            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
        }

        private static Pawn SpawnAdult(IntVec3 cell, string nick, bool sameNameTriple = false)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                map.Tile, fixedBiologicalAge: 28f));
            p.Name = new NameTriple(nick, nick, sameNameTriple ? nick : nick);
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                p.workSettings.DisableAll();
            }
            if (p.health != null && p.health.hediffSet != null)
            {
                foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
                {
                    p.health.RemoveHediff(h);
                }
            }
            GenSpawn.Spawn(p, cell, map);
            if (p.needs != null)
            {
                if (p.needs.food != null) p.needs.food.CurLevel = 1f;
                if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
                if (p.needs.joy != null) p.needs.joy.CurLevel = 0.25f;
            }
            return p;
        }

        private static Thing_AsfrLivingStatue SpawnStatue(IntVec3 cell, string matDef, string nick, out Pawn orig)
        {
            orig = SpawnAdult(cell, nick);
            if (orig.apparel != null) orig.apparel.DestroyAll(DestroyMode.Vanish);
            if (orig.equipment != null) orig.equipment.DestroyAllEquipment();
            if (orig.inventory != null) orig.inventory.DestroyAll();
            AsfrApi.Apply(orig, matDef, 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue st;
            GameComponent_AsfrMigration.TryMaterializePawn(orig, out st, map, cell);
            return st;
        }

        private static void StepSetupAndLiveFacts()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            roomCenter = map.Center;
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                p.health.AddHediff(HediffDefOf.Anesthetic);
            }

            ClearAndBuildGallery(roomCenter, 5);
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand");
            ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            Thing standThing = ThingMaker.MakeThing(standDef, marbleBlocks);
            standThing.SetFaction(Faction.OfPlayer);
            mainStand = GenSpawn.Spawn(standThing, roomCenter, map) as Building_AsfrDisplayStand;

            Pawn orig;
            mainStatue = SpawnStatue(roomCenter + new IntVec3(1, 0, 0), "MEASFR_Gold", "R5展品甲", out orig);
            if (mainStand != null && mainStatue != null)
            {
                mainStatue.Position = mainStand.Position;
                mainStand.BindDisplayedStatue(mainStatue, "R5展厅");
            }

            // Active Chinese language check
            bool isZh = LanguageDatabase.activeLanguage != null
                && LanguageDatabase.activeLanguage.folderName.IndexOf("Chinese", StringComparison.OrdinalIgnoreCase) >= 0;
            Check("R5_ZH_ISOLATED_LANGUAGE_ACTIVE", isZh,
                "lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));

            // Start real Admire job to produce genuine Admired event
            admireViewer = SpawnAdult(roomCenter + new IntVec3(0, 0, -2), "R5端详者");
            Job j = JobDriver_AdmireSealedPawn.TryCreateJob(admireViewer, mainStand);
            if (j != null)
            {
                j.ignoreJoyTimeAssignment = true;
                admireViewer.jobs.StartJob(j, JobCondition.InterruptForced);
            }
            else
            {
                Info("R5_ZH_ADMIRE_JOB_NULL", "eligible=" + AsfrAdmireRules.IsEligibleAdmirer(admireViewer));
            }
            phase = Phase.WaitRealAdmire;
            phaseTick = Now();
        }

        private static void StepWaitRealAdmire()
        {
            if (Now() - phaseTick < 20) return;
            if (Now() - phaseTick < 600 && admireViewer.jobs != null && admireViewer.jobs.curDriver is JobDriver_AdmireSealedPawn)
            {
                return;
            }
            bool gotAdmire = CountEvent(mainStatue, "MEASFR_StatueEvt_Admired") >= 1;
            Check("R5_ZH_REAL_ADMIRE_RECORDED", gotAdmire, "admired=" + CountEvent(mainStatue, "MEASFR_StatueEvt_Admired") + " curJob=" + (admireViewer.jobs != null && admireViewer.jobs.curJob != null ? admireViewer.jobs.curJob.def.defName : "null"));
            admireViewer.Destroy(DestroyMode.Vanish);

            // Spawn drafted long-dwell observer in room
            longDwellObserver = SpawnAdult(roomCenter + new IntVec3(0, 0, -2), "R5长驻者");
            if (longDwellObserver.drafter != null) longDwellObserver.drafter.Drafted = true;
            longDwellStartTick = Now();
            longDwellObsBaseline = CountEvent(mainStatue, "MEASFR_StatueEvt_Observed");
            phase = Phase.WaitFirstObserved;
            phaseTick = Now();
        }

        private static void StepWaitFirstObserved()
        {
            if (Now() - phaseTick < 260) return;
            int obsNow = CountEvent(mainStatue, "MEASFR_StatueEvt_Observed");
            Check("R5_ZH_REAL_OBSERVED_RECORDED", obsNow == longDwellObsBaseline + 1,
                "before=" + longDwellObsBaseline + " now=" + obsNow);
            longDwellObsBaseline = obsNow;

            // Verify full-text Chinese inspect for BOTH live statue & live stand (all 4 real facts visible, no UID leak)
            string stTxt = mainStatue.GetInspectString() ?? string.Empty;
            string standTxt = mainStand.GetInspectString() ?? string.Empty;
            bool stHas4 = stTxt.Contains("材质：") && stTxt.Contains("美观：")
                && stTxt.Contains("物化封存") && stTxt.Contains("曾被安放在展台上")
                && stTxt.Contains("曾有人凝神端详") && stTxt.Contains("曾有人驻足观看")
                && !stTxt.Contains("MEASFR-ST-") && !stTxt.Contains("{0}") && !stTxt.Contains("{1}");
            bool standHas4 = standTxt.Contains("物化封存") && standTxt.Contains("曾被安放在展台上")
                && standTxt.Contains("曾有人凝神端详") && standTxt.Contains("曾有人驻足观看")
                && !standTxt.Contains("MEASFR-ST-") && !standTxt.Contains("{0}") && !standTxt.Contains("{1}");
            Check("R5_ZH_FULL_INSPECT_STATUE_AND_STAND_FOUR_REAL_FACTS", stHas4 && standHas4,
                "stHas4=" + stHas4 + " standHas4=" + standHas4);
            Info("R5_ZH_STATUE_INSPECT", stTxt.Replace("\n", " | "));
            Info("R5_ZH_STAND_INSPECT", standTxt.Replace("\n", " | "));

            // Direct injection: round-trip FIRST, then 30x Observed
            rtStatue = SpawnStatue(roomCenter + new IntVec3(-3, 0, 2), "MEASFR_Marble", "R5往返像", out rtPawn);
            rtStatue.RecordObjectiveEvent("MEASFR_StatueEvt_OffMapDepart", "System", "Map#1", "Custody");
            rtStatue.RecordObjectiveEvent("MEASFR_StatueEvt_OffMapReturn", "System", "Map#1", "Custody");
            for (int i = 0; i < 30; i++)
            {
                rtStatue.RecordObjectiveEvent("MEASFR_StatueEvt_Observed", "访客" + i, "展厅", "");
            }

            string rtTxt1 = rtStatue.GetInspectString() ?? string.Empty;
            string rtTxt2 = rtStatue.GetInspectString() ?? string.Empty;
            int obsLines = rtTxt1.Split('\n').Count(l => l.Contains("曾有人驻足观看"));
            bool rtOk = rtTxt1 == rtTxt2
                && rtTxt1.Contains("材质：") && rtTxt1.Contains("美观：")
                && rtTxt1.Contains("物化封存") && rtTxt1.Contains("离开了这片土地")
                && rtTxt1.Contains("后来又回到了地上") && obsLines == 1
                && !rtTxt1.Contains("MEASFR-ST-") && !rtTxt1.Contains("Custody") && !rtTxt1.Contains("{0}")
                && rtStatue.StatueUid.StartsWith("MEASFR-ST-", StringComparison.Ordinal);
            Check("R5_ZH_DIRECT_INJECT_ROUNDTRIP_THEN_30_OBSERVED_DEDUP_AND_NO_SIDE_EFFECT", rtOk,
                "obsLines=" + obsLines + " stable=" + (rtTxt1 == rtTxt2) + " uidKept=" + rtStatue.StatueUid.StartsWith("MEASFR-ST-", StringComparison.Ordinal));
            Info("R5_ZH_ROUNDTRIP_INSPECT", rtTxt1.Replace("\n", " | "));

            // Prepare 3 Chinese UI screenshots
            FocusAndSelect(mainStatue);
            shotFrames = 0;
            phase = Phase.ShotStatue;
        }

        private static void StepRunControlsStart()
        {
            // 1. Through-wall blocked control
            Pawn wallPawn = SpawnAdult(roomCenter + new IntVec3(0, 0, 6), "R5隔墙者");
            bool wallBlocked = !AsfrAdmireRules.HasObservationPosition(wallPawn, mainStatue);
            Check("R5_37A_THROUGH_WALL_OBSERVATION_BLOCKED", wallBlocked, "blocked=" + wallBlocked);
            wallPawn.Destroy(DestroyMode.Vanish);

            // 2. Cross-room walk-in admire (starts outside east door)
            crossViewer = SpawnAdult(roomCenter + new IntVec3(7, 0, 0), "R5跨室者");
            crossAdmireBefore = CountEvent(mainStatue, "MEASFR_StatueEvt_Admired");
            Job crossJob = JobDriver_AdmireSealedPawn.TryCreateJob(crossViewer, mainStand);
            Check("R5_37A_CROSS_ROOM_JOB_CREATED", crossJob != null, "job=" + (crossJob != null ? crossJob.def.defName : "null"));
            if (crossJob != null)
            {
                crossJob.ignoreJoyTimeAssignment = true;
                crossViewer.jobs.StartJob(crossJob, JobCondition.InterruptForced);
                phase = Phase.WaitCrossRoomAdmire;
                phaseTick = Now();
            }
            else
            {
                crossViewer.Destroy(DestroyMode.Vanish);
                phase = Phase.StartOcclusionTest;
            }
        }

        private static void StepWaitCrossRoomAdmire()
        {
            if (Now() - phaseTick < 900 && crossViewer.jobs != null && crossViewer.jobs.curDriver is JobDriver_AdmireSealedPawn)
            {
                return;
            }
            int delta = CountEvent(mainStatue, "MEASFR_StatueEvt_Admired") - crossAdmireBefore;
            Check("R5_37A_CROSS_ROOM_WALKIN_COMPLETED_ONCE", delta == 1, "admireDelta=" + delta);
            crossViewer.Destroy(DestroyMode.Vanish);
            phase = Phase.StartOcclusionTest;
            phaseTick = Now();
        }

        private static void StepStartOcclusionTest()
        {
            // Viewer stands 2 cells north of stand; we will place a wall at (0,0,1) between them mid-watch.
            occlViewer = SpawnAdult(roomCenter + new IntVec3(0, 0, 2), "R5遮挡者");
            occlAdmireBefore = CountEvent(mainStatue, "MEASFR_StatueEvt_Admired");
            occlPlaced = false;
            occlWall = null;
            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.AdmireSealedJobDefName);
            Job j = def != null ? JobMaker.MakeJob(def, mainStand, roomCenter + new IntVec3(0, 0, 2), mainStatue.InnerPawn) : null;
            if (j != null)
            {
                j.ignoreJoyTimeAssignment = true;
                occlViewer.jobs.StartJob(j, JobCondition.InterruptForced);
            }
            phase = Phase.WaitOcclusionAbort;
            phaseTick = Now();
        }

        private static void StepWaitOcclusionAbort()
        {
            if (!occlPlaced)
            {
                if (Now() - phaseTick < 40) return;
                ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
                occlWall = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, marbleBlocks), roomCenter + new IntVec3(0, 0, 1), map) as Building;
                occlPlaced = true;
                phaseTick = Now();
                return;
            }

            if (Now() - phaseTick < 220 && occlViewer.jobs != null && occlViewer.jobs.curDriver is JobDriver_AdmireSealedPawn)
            {
                return;
            }

            bool aborted = !(occlViewer.jobs != null && occlViewer.jobs.curDriver is JobDriver_AdmireSealedPawn);
            int delta = CountEvent(mainStatue, "MEASFR_StatueEvt_Admired") - occlAdmireBefore;
            Check("R5_37A_MIDWATCH_OCCLUSION_ABORTS_NO_RECORD", occlPlaced && aborted && delta == 0,
                "placed=" + occlPlaced + " aborted=" + aborted + " admireDelta=" + delta);
            if (occlWall != null && !occlWall.Destroyed) occlWall.Destroy(DestroyMode.Vanish);
            occlViewer.Destroy(DestroyMode.Vanish);
            phase = Phase.StartSwapTest;
            phaseTick = Now();
        }

        private static void StepStartSwapTest()
        {
            // Same-material (Gold) exhibit swap during active watch must abort old job with zero credit to A or B
            Pawn origB;
            swapStatueB = SpawnStatue(roomCenter + new IntVec3(-2, 0, -2), "MEASFR_Gold", "R5展品乙", out origB);
            swapViewer = SpawnAdult(roomCenter + new IntVec3(2, 0, 0), "R5换展者");
            swapAdmireABefore = CountEvent(mainStatue, "MEASFR_StatueEvt_Admired");
            swapAdmireBBefore = CountEvent(swapStatueB, "MEASFR_StatueEvt_Admired");
            swapDone = false;
            Job j = JobDriver_AdmireSealedPawn.TryCreateJob(swapViewer, mainStand);
            if (j != null)
            {
                j.ignoreJoyTimeAssignment = true;
                swapViewer.jobs.StartJob(j, JobCondition.InterruptForced);
            }
            phase = Phase.WaitSwapAbort;
            phaseTick = Now();
        }

        private static void StepWaitSwapAbort()
        {
            if (!swapDone)
            {
                if (Now() - phaseTick < 60) return;
                mainStand.ReleaseDisplayedStatue();
                mainStatue.Position = roomCenter + new IntVec3(-3, 0, -2);
                swapStatueB.Position = mainStand.Position;
                mainStand.BindDisplayedStatue(swapStatueB, "R5展厅");
                swapDone = true;
                phaseTick = Now();
                return;
            }
            if (Now() - phaseTick < 200 && swapViewer.jobs != null && swapViewer.jobs.curDriver is JobDriver_AdmireSealedPawn)
            {
                return;
            }
            bool aborted = !(swapViewer.jobs != null && swapViewer.jobs.curDriver is JobDriver_AdmireSealedPawn);
            int dA = CountEvent(mainStatue, "MEASFR_StatueEvt_Admired") - swapAdmireABefore;
            int dB = CountEvent(swapStatueB, "MEASFR_StatueEvt_Admired") - swapAdmireBBefore;
            Check("R5_37A_SAME_MATERIAL_SWAP_ABORTS_ZERO_CREDIT", swapDone && aborted && dA == 0 && dB == 0,
                "swapped=" + swapDone + " aborted=" + aborted + " deltaA=" + dA + " deltaB=" + dB);
            // Restore mainStatue onto mainStand
            mainStand.ReleaseDisplayedStatue();
            swapStatueB.Destroy(DestroyMode.Vanish);
            mainStatue.Position = mainStand.Position;
            mainStand.BindDisplayedStatue(mainStatue, "R5展厅");
            swapViewer.Destroy(DestroyMode.Vanish);
            phase = Phase.StartTouchTest;
            phaseTick = Now();
        }

        private static void StepStartTouchTest()
        {
            Pawn touchOrig;
            touchStatue = SpawnStatue(roomCenter + new IntVec3(3, 0, -3), "MEASFR_Marble", "R5触碰像", out touchOrig);
            touchActor = SpawnAdult(roomCenter + new IntVec3(2, 0, -3), "R5触碰者");
            touchPendBefore = touchStatue.PendingExperience != null ? touchStatue.PendingExperience.TotalCount : 0;
            string failReason;
            Job tj = JobDriver_TouchLivingStatue.TryCreateJob(touchActor, touchStatue, out failReason);
            Check("R5_37B_REAL_TOUCH_JOB_CREATED", tj != null, "failReason=" + (failReason ?? "none"));
            if (tj != null)
            {
                touchActor.jobs.StartJob(tj, JobCondition.InterruptForced);
                phase = Phase.WaitTouchDone;
                phaseTick = Now();
            }
            else
            {
                touchActor.Destroy(DestroyMode.Vanish);
                touchStatue.Destroy(DestroyMode.Vanish);
                phase = Phase.RunInstantControls;
            }
        }

        private static void StepWaitTouchDone()
        {
            if (Now() - phaseTick < 600 && touchActor.jobs != null && touchActor.jobs.curDriver is JobDriver_TouchLivingStatue)
            {
                return;
            }
            int pendAfter = touchStatue.PendingExperience != null ? touchStatue.PendingExperience.TotalCount : -1;
            Check("R5_37B_REAL_TOUCH_SETTLES_EXACTLY_ONCE", pendAfter == touchPendBefore + 1,
                "pending=" + touchPendBefore + "->" + pendAfter);
            touchActor.Destroy(DestroyMode.Vanish);
            touchStatue.Destroy(DestroyMode.Vanish);
            phase = Phase.RunInstantControls;
            phaseTick = Now();
        }

        private static void StepRunInstantControls()
        {
            // 1. Dual-stand B3 attitude reversal
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand");
            ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            Building_AsfrDisplayStand s1 = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, marbleBlocks), roomCenter + new IntVec3(-3, 0, 3), map) as Building_AsfrDisplayStand;
            Building_AsfrDisplayStand s2 = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, marbleBlocks), roomCenter + new IntVec3(3, 0, 3), map) as Building_AsfrDisplayStand;
            s1.SetFaction(Faction.OfPlayer); s2.SetFaction(Faction.OfPlayer);
            Pawn p1, p2;
            Thing_AsfrLivingStatue st1 = SpawnStatue(roomCenter + new IntVec3(-2, 0, 3), "MEASFR_Gold", "B3展品1", out p1);
            Thing_AsfrLivingStatue st2 = SpawnStatue(roomCenter + new IntVec3(2, 0, 3), "MEASFR_Gold", "B3展品2", out p2);
            st1.Position = s1.Position; s1.BindDisplayedStatue(st1, "R5展厅");
            st2.Position = s2.Position; s2.BindDisplayedStatue(st2, "R5展厅");
            Pawn b3Visitor = SpawnAdult(roomCenter + new IntVec3(0, 0, 3), "B3评委");
            Comp_AsfrSocialExperience social = b3Visitor.GetComp<Comp_AsfrSocialExperience>();
            Type prefType = typeof(Thing_AsfrLivingStatue).Assembly.GetType("MindExpansion.ASFR.AsfrAdmirePreferenceRules");
            MethodInfo weightMi = prefType != null ? prefType.GetMethod("GetAdmireWeightForStand", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) : null;
            FieldInfo impField = typeof(Comp_AsfrSocialExperience).GetField("impressions", BindingFlags.Instance | BindingFlags.NonPublic);
            List<AsfrSocialImpression> impList = social != null && impField != null ? impField.GetValue(social) as List<AsfrSocialImpression> : null;
            float w1Before = 0f, w2Before = 0f, w1After = 0f, w2After = 0f;
            if (impList != null && weightMi != null)
            {
                int tNow = Now();
                impList.Clear();
                impList.Add(new AsfrSocialImpression { otherPawn = p1, otherLabel = p1.LabelShort, role = AsfrImpressionRole.Speaker, attitude = AsfrSocialAttitude.Reassured, chitchatWeightFactor = 1.3f, lastEventTick = tNow, expiresTick = tNow + 60000, reasonKey = "r5-b3", roomRoleDefName = "Bedroom" });
                impList.Add(new AsfrSocialImpression { otherPawn = p2, otherLabel = p2.LabelShort, role = AsfrImpressionRole.Speaker, attitude = AsfrSocialAttitude.Embarrassed, chitchatWeightFactor = 0.6f, lastEventTick = tNow, expiresTick = tNow + 60000, reasonKey = "r5-b3", roomRoleDefName = "Bedroom" });
                w1Before = (float)weightMi.Invoke(null, new object[] { b3Visitor, s1, tNow });
                w2Before = (float)weightMi.Invoke(null, new object[] { b3Visitor, s2, tNow });

                impList.Clear();
                impList.Add(new AsfrSocialImpression { otherPawn = p1, otherLabel = p1.LabelShort, role = AsfrImpressionRole.Speaker, attitude = AsfrSocialAttitude.Embarrassed, chitchatWeightFactor = 0.6f, lastEventTick = tNow + 1, expiresTick = tNow + 60000, reasonKey = "r5-b3", roomRoleDefName = "Bedroom" });
                impList.Add(new AsfrSocialImpression { otherPawn = p2, otherLabel = p2.LabelShort, role = AsfrImpressionRole.Speaker, attitude = AsfrSocialAttitude.Reassured, chitchatWeightFactor = 1.3f, lastEventTick = tNow + 1, expiresTick = tNow + 60000, reasonKey = "r5-b3", roomRoleDefName = "Bedroom" });
                w1After = (float)weightMi.Invoke(null, new object[] { b3Visitor, s1, tNow + 1 });
                w2After = (float)weightMi.Invoke(null, new object[] { b3Visitor, s2, tNow + 1 });
            }
            Check("R5_37A_DUAL_STAND_B3_ATTITUDE_REVERSAL",
                w1Before > w2Before && w2After > w1After && Math.Abs(w1Before - 1.25f) < 0.01f && Math.Abs(w2Before - 0.80f) < 0.01f,
                string.Format(CultureInfo.InvariantCulture, "before=({0:F2},{1:F2}) after=({2:F2},{3:F2})", w1Before, w2Before, w1After, w2After));
            b3Visitor.Destroy(DestroyMode.Vanish);
            s1.Destroy(DestroyMode.Vanish); s2.Destroy(DestroyMode.Vanish);
            st1.Destroy(DestroyMode.Vanish); st2.Destroy(DestroyMode.Vanish);

            // 2. Animal statue beauty control (materialized adult Thrumbo Gold vs clean concrete floor)
            IntVec3 animCell = roomCenter + new IntVec3(-3, 0, -3);
            foreach (Thing oldThing in animCell.GetThingList(map).ToList())
            {
                if (!(oldThing is Pawn) && !oldThing.Destroyed) oldThing.Destroy(DestroyMode.Vanish);
            }
            float emptyBeauty = BeautyUtility.CellBeauty(animCell, map);
            PawnKindDef thrumboKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Thrumbo") ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Rat");
            Pawn anim = PawnGenerator.GeneratePawn(new PawnGenerationRequest(thrumboKind, null, PawnGenerationContext.NonPlayer, map.Tile));
            GenSpawn.Spawn(anim, animCell, map);
            AsfrApi.Apply(anim, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue animSt;
            GameComponent_AsfrMigration.TryMaterializePawn(anim, out animSt, map, animCell);
            IntVec3 stPos = animSt != null && animSt.Spawned ? animSt.Position : animCell;
            float animBeauty = BeautyUtility.CellBeauty(stPos, map);
            float animMatBeauty = animSt != null ? animSt.GetMaterialBeautyValue() : -1f;
            Check("R5_37C_ANIMAL_STATUE_BEAUTY_CONTROL",
                animSt != null && animSt.BodySizeSnapshotIsAnimal && animMatBeauty > 0f && animBeauty > emptyBeauty,
                string.Format(CultureInfo.InvariantCulture, "isAnimal={0} matBeauty={1:F1} pos={2} cellBeauty={3:F1}->{4:F1}",
                    animSt != null && animSt.BodySizeSnapshotIsAnimal, animMatBeauty, stPos, emptyBeauty, animBeauty));
            if (animSt != null && !animSt.Destroyed) animSt.Destroy(DestroyMode.Vanish);

            // Start a clean undisturbed >4320 tick continuous dwell window AFTER the swap test.
            if (longDwellObserver != null && !longDwellObserver.Destroyed) longDwellObserver.Destroy(DestroyMode.Vanish);
            longDwellObserver = SpawnAdult(roomCenter + new IntVec3(0, 0, -2), "R5长驻者");
            if (longDwellObserver.drafter != null) longDwellObserver.drafter.Drafted = true;
            longDwellStartTick = Now();
            longDwellObsBaseline = CountEvent(mainStatue, "MEASFR_StatueEvt_Observed");
            phase = Phase.WaitLongDwell4400;
            phaseTick = Now();
        }

        private static void StepWaitLongDwell4400()
        {
            // Real tick progression > 4320 ticks (4400 ticks undisturbed continuous dwell: must add EXACTLY 1 Observed)
            int elapsed = Now() - longDwellStartTick;
            if (elapsed < 4400 || Now() % 60 != 5) return;
            int obsNow = CountEvent(mainStatue, "MEASFR_StatueEvt_Observed");
            Check("R5_37B_CONTINUOUS_DWELL_OVER_4320_TICKS_ONLY_ONCE",
                elapsed >= 4400 && obsNow == longDwellObsBaseline + 1,
                "elapsedTicks=" + elapsed + " obsBefore=" + longDwellObsBaseline + " obsNow=" + obsNow);

            midDwellObserver = SpawnAdult(roomCenter + new IntVec3(1, 0, -2), "R5半程访客");
            if (midDwellObserver.drafter != null) midDwellObserver.drafter.Drafted = true;
            obsAtSave = obsNow;
            phase = Phase.WaitMidDwell2Samples;
            phaseTick = Now();
        }

        private static void StepWaitMidDwell2Samples()
        {
            // Started at tick%60==5 -> samples occur at +55 (1st) and +115 (2nd); save at +125 (before 3rd at +175)
            if (Now() - phaseTick < 125) return;
            int obsNow = CountEvent(mainStatue, "MEASFR_StatueEvt_Observed");
            Check("R5_37B_MID_DWELL_2_SAMPLES_NOT_YET_RECORDED", obsNow == obsAtSave,
                "obsAtSpawn=" + obsAtSave + " obsAfter2Samples=" + obsNow + " dt=" + (Now() - phaseTick));
            phase = Phase.SaveCold1Phase;
        }

        private static void StepSaveCold1()
        {
            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile);
            File.WriteAllText(markerPath, mainStatue.StatueUid + "|" + CountEvent(mainStatue, "MEASFR_StatueEvt_Observed"), new System.Text.UTF8Encoding(false));
            GameDataSaveLoader.SaveGame(SaveCold1);
            Check("R5_SUPP_SAVED_COLD1", File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveCold1 + ".rws")));
            phase = Phase.Finish;
        }

        // ==================== COLD1 ====================

        private static void StepCold1VerifyStart()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            roomCenter = map.Center;
            string[] parts = File.ReadAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile)).Trim().Split('|');
            mMainStatueUid = parts[0];
            mObsAtSave = int.Parse(parts[1], CultureInfo.InvariantCulture);
            mainStatue = map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>().FirstOrDefault(s => s.StatueUid == mMainStatueUid);
            longDwellObserver = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.Name != null && p.Name.ToStringShort == "R5长驻者");
            midDwellObserver = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.Name != null && p.Name.ToStringShort == "R5半程访客");
            Check("R5_COLD1_ACTORS_RESTORED", mainStatue != null && longDwellObserver != null && midDwellObserver != null,
                "statue=" + (mainStatue != null) + " longDwell=" + (longDwellObserver != null) + " midDwell=" + (midDwellObserver != null));
            phase = Phase.Cold1_WaitMidDwellFinish;
            phaseTick = Now();
        }

        private static void StepCold1WaitMidDwellFinish()
        {
            if (Now() - phaseTick < 150) return;
            // Mid-dwell observer should finish 3rd sample (+1), while long-dwell observer stays deduped (+0) -> net +1!
            int obsNow = CountEvent(mainStatue, "MEASFR_StatueEvt_Observed");
            Check("R5_COLD1_MID_DWELL_FINISHES_ONCE_AND_LONG_DWELL_STAYS_DEDUPED",
                obsNow == mObsAtSave + 1,
                "saved=" + mObsAtSave + " now=" + obsNow);

            // Spawn two SAME-NAME visitors with distinct pawn IDs interleaved
            obsBeforeSameName = obsNow;
            sameName1 = SpawnAdult(roomCenter + new IntVec3(-1, 0, -2), "同名访客", true);
            sameName2 = SpawnAdult(roomCenter + new IntVec3(2, 0, -2), "同名访客", true);
            if (sameName1.drafter != null) sameName1.drafter.Drafted = true;
            if (sameName2.drafter != null) sameName2.drafter.Drafted = true;
            phase = Phase.Cold1_SameNameInterleave;
            phaseTick = Now();
        }

        private static void StepCold1SameNameInterleave()
        {
            if (Now() - phaseTick < 260) return;
            int obsNow = CountEvent(mainStatue, "MEASFR_StatueEvt_Observed");
            bool sameLabelDistinctIds = sameName1.LabelShort == sameName2.LabelShort && sameName1.thingIDNumber != sameName2.thingIDNumber;
            Check("R5_COLD1_TWO_SAME_NAME_VISITORS_COUNTED_BY_ID",
                sameLabelDistinctIds && obsNow == obsBeforeSameName + 2,
                "label1=" + sameName1.LabelShort + "(" + sameName1.thingIDNumber + ") label2=" + sameName2.LabelShort + "(" + sameName2.thingIDNumber + ") obs=" + obsBeforeSameName + "->" + obsNow);

            // Real leave & return for sameName1
            obsBeforeLeaveReturn = obsNow;
            sameName1.Position = roomCenter + new IntVec3(8, 0, 0);
            sameName1.Notify_Teleported(true, true);
            phase = Phase.Cold1_LeaveRoom;
            phaseTick = Now();
        }

        private static void StepCold1LeaveRoom()
        {
            if (Now() - phaseTick < 180) return;
            sameName1.Position = roomCenter + new IntVec3(-1, 0, -2);
            sameName1.Notify_Teleported(true, true);
            if (sameName1.drafter != null) sameName1.drafter.Drafted = true;
            phase = Phase.Cold1_ReturnRoom;
            phaseTick = Now();
        }

        private static void StepCold1ReturnRoom()
        {
            if (Now() - phaseTick < 260) return;
            int obsNow = CountEvent(mainStatue, "MEASFR_StatueEvt_Observed");
            Check("R5_COLD1_REAL_LEAVE_AND_RETURN_INCREMENTS_BY_ID",
                obsNow == obsBeforeLeaveReturn + 1,
                "obs=" + obsBeforeLeaveReturn + "->" + obsNow);
            phase = Phase.Finish;
        }

        private static void Finish()
        {
            if (finished) return;
            finished = true;
            phase = Phase.Done;
            Log.Message(Prefix + "SUMMARY mode=" + (isCold1 ? "R5-Supp-Cold1" : "R5-Supp-Live") + " total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndR5Supp();
        }
    }
}
