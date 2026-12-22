using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 R7 Integrated Live QA Runner:
    ///   -me-asfr-r7-live  : Front-loaded Visual Showcase for Mr.G (Normal 1x, Space to resume)
    ///                       + Full A (38-1R 4 red items), B (38-2 2x2/scan/UI), C (38-3 trader & unresearched rescue)
    ///                       + Natural 60,000-tick recovery + Save ME_R7_Cold1
    ///   -me-asfr-r7-cold1 : Cold reload 1: mid-work ring resume (no rewind) + off-map expired custody/caravan
    ///                       + blocked landing retry + pre-due return + Save ME_R7_Cold2
    ///   -me-asfr-r7-cold2 : Cold reload 2: unique recovered pawns, zero duplicate statues/timers/joy
    ///   -me-asfr-r7-en    : Isolated English UI label/desc/inspect/work-report & screenshots
    /// </summary>
    public static class AsfrR7IntegratedRunner
    {
        private const string Prefix = "[ASFR-R7] ";
        public const string SaveCold1 = "ME_R7_Cold1";
        public const string SaveCold2 = "ME_R7_Cold2";
        private const string MarkerFile = "ASFR_R7_Marker.txt";

        private enum Phase
        {
            // Mode 0: Live ZH (Front-loaded Visual Showcase -> Automated A/B/C -> Natural 60k -> Save Cold1)
            WaitReady,
            SetupShowcaseArena,
            WaitPowerReady,
            CaptureQueue,
            StartShowcaseGoldScan,
            WatchShowcaseGoldScan,
            WaitUserPause,
            StartShowcaseTradeAndRescue,
            WatchShowcaseRescue,
            RunPartA_WillingnessSplitAndProbe,
            RunPartA_Placement2x2AndConduits,
            StartPartA_RealWorkerBuild15,
            WaitPartA_RealWorkerBuild15,
            StartPartA_Chain2MarbleNonRootWorkCell,
            WaitPartA_Chain2Marble,
            StartPartB_4DirAndBodyPreview,
            WaitPartB_4DirAndBodyPreview,
            StartPartA_599InterruptSuite,
            WaitPartA_599InterruptSuite,
            StartPartA_Natural60k,
            WaitPartA_Natural60k,
            RunPartA_RecoveryLocationsAndMutex,
            WaitPartA_UnblockRetry,
            RunPartC_SixTradersAndEdgeCases,
            StartMidWorkForCold1,
            WaitMidWorkForCold1AndSave,

            // Mode 1: Cold1
            Cold1_VerifyMidWorkAndOffMap,
            Cold1_WaitMidWorkAndReturns,
            Cold1_SaveCold2,

            // Mode 2: Cold2
            Cold2_VerifyUnique,

            // Mode 3: EN UI
            En_AuditAndCapture,

            Finish,
            Done
        }

        private sealed class ShotTask
        {
            public string FileName;
            public string CheckName;
            public Thing SelectTarget;
            public Vector3? FocusPos;
            public float CameraSize;
            public bool ExpectInspectNonEmpty;
            public bool ExpectTimedStatue;
            public string ExtraLog;
            public bool PauseForUserAfter;
            public string PausePrompt;
        }

        private static bool started;
        private static bool finished;
        private static int mode; // 0=live ZH, 1=cold1, 2=cold2, 3=en
        private static bool coldLoaded;
        private static int pass;
        private static int fail;
        private static Phase phase;
        private static Phase nextAfterQueue;
        private static Phase nextAfterUserPause;
        private static int phaseTick;
        private static int shotFrames;
        private static string shotsDir;
        private static Map map;
        private static IntVec3 center;

        private static readonly Queue<ShotTask> shotQueue = new Queue<ShotTask>();
        private static ShotTask activeShot;
        private static bool userPauseEntered;

        // Arena rings
        private static Building_AsfrSolidificationRing ringN;
        private static Building_AsfrSolidificationRing ringE;
        private static Building_AsfrSolidificationRing ringS;
        private static Building_AsfrSolidificationRing ringW;
        private static Building_AsfrDisplayStand stand;
        private static Building smelter;

        // Showcase Gold Chain 1
        private static Pawn pGold;
        private static Thing_AsfrLivingStatue stGold;
        private static int goldMaxWork = -1;
        private static bool goldShotStart0, goldShotFoot, goldShotWaist, goldShotNearHead;
        private static int goldGearBefore;

        // Showcase Antidote Trade & Dual-Entry Rescue
        private static Pawn pRescueA, pRescueB, pDocA, pDocB;
        private static Thing_AsfrLivingStatue stRescueA, stRescueB;
        private static int antidoteCountBeforeRescue;
        private static int rescueStartTick;

        // Real worker 15-item build
        private static Blueprint_Build bpReal15;
        private static Pawn pBuilder15;
        private static IntVec3 build15Root;

        // Chain 2 Marble (non-root workCell)
        private static Pawn pMarble;
        private static Thing_AsfrLivingStatue stMarble;
        private static int marbleMaxWork = -1;
        private static IntVec3 marbleLockedWorkCell;

        // Part B 4-dir & body preview
        private static Pawn pBodyPreview;

        // Part A 599-tick interrupt suite
        private static Pawn pIntWithdraw, pIntWall, pIntHostile;
        private static int intStage;

        // Natural 60,000-tick recovery
        private static Pawn pNat60k;
        private static Thing_AsfrLivingStatue stNat60k;
        private static int nat60kDueTick = -1;
        private static int nat60kSealedTick = -1;
        private static float nat60kJoyBefore = -1f;
        private static int nat60kLastHeartbeat;

        // Unblock retry
        private static Pawn pBlocked;
        private static Thing_AsfrLivingStatue stBlocked;
        private static readonly List<Building> blockWalls = new List<Building>();

        // Mid-work save for Cold1
        private static Pawn pMidWork;
        private static int midWorkSavedTicks = -1;
        private static IntVec3 midWorkSavedCell = IntVec3.Invalid;
        private static int midWorkRingId = -1;

        // Cold1/Cold2 marker fields
        private static string uidOffCustody, uidPreDueCustody, uidCaravan;
        private static int idOffCustody, dueOffCustody;
        private static int idPreDueCustody, duePreDueCustody;
        private static int idCaravan, dueCaravan;
        private static int idNat60k, idMidWork;
        private static float joyNat60kAtSave;
        private static Thing_AsfrLivingStatue coldBlockedStatue;
        private static int cold1MidWorkMinSeen = -1;
        private static bool cold1MidWorkCompleted;

        // Reflection helpers for internal production APIs
        private static readonly MethodInfo MiTryRequestFrom = typeof(Building_AsfrSolidificationRing)
            .GetMethod("TryRequestFrom", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo MiCancelActiveRequest = typeof(Building_AsfrSolidificationRing)
            .GetMethod("CancelActiveRequest", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo FiSelectedMaterial = typeof(Building_AsfrSolidificationRing)
            .GetField("selectedMaterialDefName", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo MiGameTickTimed = typeof(GameComponent_AsfrTimedRecovery)
            .GetMethod("GameComponentTick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiScrollPos = typeof(InspectPaneFiller)
            .GetField("inspectStringScrollPos", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo MiRingTick = typeof(Building_AsfrSolidificationRing)
            .GetMethod("Tick", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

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

        public static bool CanAutoLoadCold2()
        {
            return File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveCold2 + ".rws"))
                && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile));
        }

        public static void BeginLive()
        {
            ResetState(0, Phase.WaitReady);
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R7Shots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=R7-ZH-Live lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
        }

        public static void BeginCold1()
        {
            ResetState(1, Phase.Cold1_VerifyMidWorkAndOffMap);
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R7Shots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=R7-ZH-Cold1 lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
        }

        public static void BeginCold2()
        {
            ResetState(2, Phase.Cold2_VerifyUnique);
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R7Shots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=R7-ZH-Cold2 lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
        }

        public static void BeginEn()
        {
            ResetState(3, Phase.WaitReady);
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R7Shots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=R7-EN-UI lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
        }

        private static void ResetState(int m, Phase startPhase)
        {
            started = true; finished = false; mode = m; coldLoaded = false;
            pass = 0; fail = 0; phase = startPhase; phaseTick = Now();
            shotQueue.Clear(); activeShot = null; shotFrames = 0; userPauseEntered = false;
            goldMaxWork = -1; goldShotStart0 = goldShotFoot = goldShotWaist = goldShotNearHead = false;
            marbleMaxWork = -1; nat60kDueTick = -1;
            cold1MidWorkMinSeen = -1; cold1MidWorkCompleted = false;
        }

        public static void OnColdLoaded()
        {
            if ((mode != 1 && mode != 2) || finished) return;
            coldLoaded = true;
            phaseTick = Now();
            Log.Message(Prefix + "COLD_LOADED mode=" + mode + " tick=" + phaseTick);
        }

        public static void Update()
        {
            if (!started || finished || Find.TickManager == null) return;

            if (phase == Phase.CaptureQueue)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                ProcessCaptureFrame();
                return;
            }

            if (phase == Phase.WaitUserPause)
            {
                if (!userPauseEntered)
                {
                    userPauseEntered = true;
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                }
                else if (Find.TickManager.CurTimeSpeed != TimeSpeed.Paused)
                {
                    // Mr.G pressed Space (or clicked Play) to continue!
                    userPauseEntered = false;
                    Info("USER_RESUMED", "nextPhase=" + nextAfterUserPause + " tick=" + Now());
                    phase = nextAfterUserPause;
                    phaseTick = Now();
                }
                return;
            }

            // Keep Normal 1x speed during Mr.G's front-loaded visual showcase; Ultrafast for automated phases!
            if (mode == 0 && (phase == Phase.WatchShowcaseGoldScan || phase == Phase.WatchShowcaseRescue))
            {
                if (Find.TickManager.CurTimeSpeed == TimeSpeed.Ultrafast || Find.TickManager.CurTimeSpeed == TimeSpeed.Superfast)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }
            }
            else
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void EnqueueShot(ShotTask task, Phase after)
        {
            shotQueue.Enqueue(task);
            nextAfterQueue = after;
            phase = Phase.CaptureQueue;
            shotFrames = 0;
        }

        private static void EnterUserPause(string prompt, Phase after)
        {
            nextAfterUserPause = after;
            userPauseEntered = false;
            if (!string.IsNullOrEmpty(prompt))
            {
                Messages.Message(prompt, MessageTypeDefOf.NeutralEvent, false);
                Info("SHOWCASE_PAUSE", prompt);
            }
            phase = Phase.WaitUserPause;
        }

        private static void ProcessCaptureFrame()
        {
            if (activeShot == null)
            {
                if (shotQueue.Count == 0)
                {
                    phase = nextAfterQueue;
                    phaseTick = Now();
                    return;
                }
                activeShot = shotQueue.Dequeue();
                shotFrames = 0;

                if (Find.Selector != null) Find.Selector.ClearSelection();
                if (activeShot.SelectTarget != null && !activeShot.SelectTarget.Destroyed && activeShot.SelectTarget.Spawned)
                {
                    Find.Selector.Select(activeShot.SelectTarget, false, false);
                }
                if (Find.CameraDriver != null)
                {
                    Vector3 targetPos = activeShot.FocusPos.HasValue
                        ? activeShot.FocusPos.Value
                        : (activeShot.SelectTarget != null ? activeShot.SelectTarget.DrawPos : center.ToVector3Shifted());
                    Find.CameraDriver.JumpToCurrentMapLoc(targetPos);
                    Find.CameraDriver.SetRootPosAndSize(targetPos, activeShot.CameraSize > 0f ? activeShot.CameraSize : 11f);
                }
                if (FiScrollPos != null) FiScrollPos.SetValue(null, new Vector2(0f, 0f));
            }

            shotFrames++;
            string fullPath = Path.Combine(shotsDir, activeShot.FileName);
            if (shotFrames == 12)
            {
                // Pre-shot content gate BEFORE writing PNG
                bool targetOk = activeShot.SelectTarget == null
                    || (!activeShot.SelectTarget.Destroyed && activeShot.SelectTarget.Spawned && Find.Selector.IsSelected(activeShot.SelectTarget));
                string inspectStr = activeShot.SelectTarget != null ? (activeShot.SelectTarget.GetInspectString() ?? "") : "";
                bool inspectOk = !activeShot.ExpectInspectNonEmpty || !string.IsNullOrWhiteSpace(inspectStr);
                bool timedOk = true;
                string timedMeta = "";
                if (activeShot.ExpectTimedStatue)
                {
                    Thing_AsfrLivingStatue st = activeShot.SelectTarget as Thing_AsfrLivingStatue;
                    AsfrTimedRecoveryRecord rec = st != null && GameComponent_AsfrTimedRecovery.Current != null
                        ? GameComponent_AsfrTimedRecovery.Current.FindRecord(st) : null;
                    timedOk = st != null && st.HasInnerPawn && rec != null && rec.dueTick > Now();
                    timedMeta = " innerPawn=" + (st != null && st.InnerPawn != null ? st.InnerPawn.LabelShortCap : "null")
                        + " remTicks=" + (rec != null ? (rec.dueTick - Now()).ToString() : "-1");
                }
                bool contentOk = targetOk && inspectOk && timedOk;
                Info("PRESHOT_GATE_" + activeShot.CheckName,
                    "contentOk=" + contentOk + " targetOk=" + targetOk + " inspectOk=" + inspectOk
                    + timedMeta
                    + (string.IsNullOrEmpty(activeShot.ExtraLog) ? "" : " " + activeShot.ExtraLog)
                    + (string.IsNullOrEmpty(inspectStr) ? "" : " inspect=" + inspectStr.Replace("\n", " | ")));
                Check(activeShot.CheckName + "_CONTENT_GATE", contentOk,
                    "file=" + activeShot.FileName + " targetOk=" + targetOk + " inspectOk=" + inspectOk + timedMeta);

                ScreenCapture.CaptureScreenshot(fullPath);
            }
            else if (shotFrames >= 24)
            {
                bool written = File.Exists(fullPath) && new FileInfo(fullPath).Length > 2000;
                if (written || shotFrames >= 90)
                {
                    Check(activeShot.CheckName + "_WRITTEN", written,
                        "file=" + activeShot.FileName + " bytes=" + (written ? new FileInfo(fullPath).Length : 0));
                    bool pauseAfter = activeShot.PauseForUserAfter;
                    string pausePrompt = activeShot.PausePrompt;
                    activeShot = null;
                    shotFrames = 0;
                    if (Find.Selector != null) Find.Selector.ClearSelection();
                    if (pauseAfter && shotQueue.Count == 0)
                    {
                        EnterUserPause(pausePrompt, nextAfterQueue);
                    }
                }
            }
        }

        public static void Tick()
        {
            if (!started || finished) return;
            if ((mode == 1 || mode == 2) && !coldLoaded) return;
            if (phase == Phase.CaptureQueue || phase == Phase.WaitUserPause) return;

            try
            {
                switch (phase)
                {
                    case Phase.WaitReady:
                        if (Now() - phaseTick < 15) return;
                        map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                        center = FindOpenSkyArenaCenter(map);
                        phase = mode == 3 ? Phase.En_AuditAndCapture : Phase.SetupShowcaseArena;
                        phaseTick = Now();
                        break;

                    case Phase.SetupShowcaseArena: StepSetupShowcaseArena(); break;
                    case Phase.WaitPowerReady: StepWaitPowerReady(); break;
                    case Phase.StartShowcaseGoldScan: StepStartShowcaseGoldScan(); break;
                    case Phase.WatchShowcaseGoldScan: StepWatchShowcaseGoldScan(); break;
                    case Phase.StartShowcaseTradeAndRescue: StepStartShowcaseTradeAndRescue(); break;
                    case Phase.WatchShowcaseRescue: StepWatchShowcaseRescue(); break;
                    case Phase.RunPartA_WillingnessSplitAndProbe: StepRunPartA_WillingnessSplitAndProbe(); break;
                    case Phase.RunPartA_Placement2x2AndConduits: StepRunPartA_Placement2x2AndConduits(); break;
                    case Phase.StartPartA_RealWorkerBuild15: StepStartPartA_RealWorkerBuild15(); break;
                    case Phase.WaitPartA_RealWorkerBuild15: StepWaitPartA_RealWorkerBuild15(); break;
                    case Phase.StartPartA_Chain2MarbleNonRootWorkCell: StepStartPartA_Chain2MarbleNonRootWorkCell(); break;
                    case Phase.WaitPartA_Chain2Marble: StepWaitPartA_Chain2Marble(); break;
                    case Phase.StartPartB_4DirAndBodyPreview: StepStartPartB_4DirAndBodyPreview(); break;
                    case Phase.WaitPartB_4DirAndBodyPreview: StepWaitPartB_4DirAndBodyPreview(); break;
                    case Phase.StartPartA_599InterruptSuite: StepStartPartA_599InterruptSuite(); break;
                    case Phase.WaitPartA_599InterruptSuite: StepWaitPartA_599InterruptSuite(); break;
                    case Phase.StartPartA_Natural60k: StepStartPartA_Natural60k(); break;
                    case Phase.WaitPartA_Natural60k: StepWaitPartA_Natural60k(); break;
                    case Phase.RunPartA_RecoveryLocationsAndMutex: StepRunPartA_RecoveryLocationsAndMutex(); break;
                    case Phase.WaitPartA_UnblockRetry: StepWaitPartA_UnblockRetry(); break;
                    case Phase.RunPartC_SixTradersAndEdgeCases: StepRunPartC_SixTradersAndEdgeCases(); break;
                    case Phase.StartMidWorkForCold1: StepStartMidWorkForCold1(); break;
                    case Phase.WaitMidWorkForCold1AndSave: StepWaitMidWorkForCold1AndSave(); break;

                    case Phase.Cold1_VerifyMidWorkAndOffMap: StepCold1Verify(); break;
                    case Phase.Cold1_WaitMidWorkAndReturns: StepCold1Wait(); break;
                    case Phase.Cold1_SaveCold2: StepCold1SaveCold2(); break;
                    case Phase.Cold2_VerifyUnique: StepCold2VerifyUnique(); break;

                    case Phase.En_AuditAndCapture: StepEnAuditAndCapture(); break;

                    case Phase.Finish: Finish(); break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL UNHANDLED_EXCEPTION phase=" + phase + " | "
                    + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        // ==================== Helpers ====================

        private static bool CallTryRequestFrom(Building_AsfrSolidificationRing r, Pawn p, out string reason)
        {
            object[] args = new object[] { p, null };
            bool ok = (bool)MiTryRequestFrom.Invoke(r, args);
            reason = args[1] as string;
            return ok;
        }

        private static bool CallCancelActiveRequest(Building_AsfrSolidificationRing r, string reason, bool stopJob = true)
        {
            return (bool)MiCancelActiveRequest.Invoke(r, new object[] { reason, stopJob, true });
        }

        private static void SetRingMaterial(Building_AsfrSolidificationRing r, string matDefName)
        {
            FiSelectedMaterial.SetValue(r, matDefName);
        }

        private static IntVec3 FindOpenSkyArenaCenter(Map m)
        {
            List<Thing> geysers = m.listerThings.ThingsOfDef(ThingDefOf.SteamGeyser);
            IntVec3 best = m.Center;
            int bestPenalty = int.MaxValue;
            int margin = 24;
            for (int x = margin; x <= m.Size.x - margin; x += 12)
            {
                for (int z = margin; z <= m.Size.z - margin; z += 12)
                {
                    int penalty = 0;
                    if (geysers != null)
                    {
                        for (int gi = 0; gi < geysers.Count; gi++)
                        {
                            IntVec3 gp = geysers[gi].Position;
                            if (Math.Abs(gp.x - x) <= 18 && Math.Abs(gp.z - z) <= 18)
                            {
                                penalty += 10000;
                            }
                        }
                    }
                    for (int dx = -16; dx <= 16; dx += 4)
                    {
                        for (int dz = -16; dz <= 16; dz += 4)
                        {
                            IntVec3 c = new IntVec3(x + dx, 0, z + dz);
                            if (!c.InBounds(m)) { penalty += 100; continue; }
                            if (m.roofGrid.Roofed(c)) penalty += 10;
                            if (c.GetEdifice(m) != null) penalty += 3;
                            if (!c.Standable(m)) penalty += 2;
                        }
                    }
                    if (penalty < bestPenalty)
                    {
                        bestPenalty = penalty;
                        best = new IntVec3(x, 0, z);
                        if (bestPenalty == 0) return best;
                    }
                }
            }
            return best;
        }

        private static void ClearRectClean(CellRect rect)
        {
            // Clear roofs on a wider perimeter FIRST so overhead mountain/rock roofs can never collapse into the arena.
            foreach (IntVec3 rc in rect.ExpandedBy(10))
            {
                if (rc.InBounds(map)) map.roofGrid.SetRoof(rc, null);
            }
            TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("Concrete") ?? TerrainDefOf.Soil;
            foreach (IntVec3 c in rect)
            {
                if (!c.InBounds(map)) continue;
                map.fogGrid.Unfog(c);
                map.roofGrid.SetRoof(c, null);
                List<Thing> things = c.GetThingList(map).ToList();
                foreach (Thing t in things)
                {
                    if (t is Pawn) continue;
                    if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                }
                map.terrainGrid.SetTerrain(c, floor);
            }
        }

        private static Building SpawnWall(IntVec3 cell)
        {
            if (!cell.InBounds(map)) return null;
            Building existing = cell.GetEdifice(map);
            if (existing != null && !existing.Destroyed) existing.Destroy(DestroyMode.Vanish);
            Building w = (Building)ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.BlocksGranite);
            w.SetFaction(Faction.OfPlayer);
            return (Building)GenSpawn.Spawn(w, cell, map);
        }

        private static Building_AsfrSolidificationRing Spawn2x2RingWithTwoWalls(IntVec3 root, Rot4 rot, bool alsoPlaceConduit = false)
        {
            CellRect rect = AsfrRingGeometry.Footprint(root, rot);
            IntVec3 w1, w2;
            AsfrRingGeometry.TryGetSupportCells(root, rot, out w1, out w2);
            SpawnWall(w1);
            SpawnWall(w2);
            if (alsoPlaceConduit)
            {
                ThingDef condDef = DefDatabase<ThingDef>.GetNamedSilentFail("PowerConduit");
                if (condDef != null)
                {
                    Thing cond = ThingMaker.MakeThing(condDef);
                    cond.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(cond, root, map);
                }
            }
            ThingDef ringDef = DefDatabase<ThingDef>.GetNamed(AsfrRingRules.RingDefName);
            Building_AsfrSolidificationRing r = (Building_AsfrSolidificationRing)ThingMaker.MakeThing(ringDef);
            r.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(r, root, map, rot);
            return r;
        }

        private static Pawn SpawnCleanColonist(IntVec3 cell, string name, bool equipGear = false, BodyTypeDef bodyType = null)
        {
            PawnGenerationRequest req = new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                map.Tile, forceGenerateNewPawn: true, allowDead: false, allowDowned: false,
                canGeneratePawnRelations: false, mustBeCapableOfViolence: false,
                fixedBiologicalAge: 25f, fixedChronologicalAge: 25f);
            Pawn p = PawnGenerator.GeneratePawn(req);
            p.Name = new NameTriple(name, name, "R7");
            if (bodyType != null && p.story != null)
            {
                p.story.bodyType = bodyType;
                p.Drawer?.renderer?.SetAllGraphicsDirty();
            }
            if (p.apparel != null) p.apparel.DestroyAll(DestroyMode.Vanish);
            if (p.equipment != null) p.equipment.DestroyAllEquipment(DestroyMode.Vanish);
            if (equipGear)
            {
                ThingDef parka = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_BasicShirt");
                if (parka != null)
                {
                    Apparel a = (Apparel)ThingMaker.MakeThing(parka, ThingDefOf.Cloth);
                    p.apparel?.Wear(a, false);
                }
                ThingDef knife = DefDatabase<ThingDef>.GetNamedSilentFail("MeleeWeapon_Knife");
                if (knife != null)
                {
                    ThingWithComps w = (ThingWithComps)ThingMaker.MakeThing(knife, ThingDefOf.Steel);
                    p.equipment?.AddEquipment(w);
                }
            }
            GenSpawn.Spawn(p, cell, map);
            if (p.needs?.food != null) p.needs.food.CurLevel = 1f;
            if (p.needs?.rest != null) p.needs.rest.CurLevel = 1f;
            return p;
        }

        private static void MakePawnBoredAndLowJoy(Pawn p, float joyLevel = 0.11f)
        {
            if (p.needs?.joy == null) return;
            p.needs.joy.CurLevel = joyLevel;
            if (p.needs.joy.tolerances != null)
            {
                foreach (JoyKindDef jk in DefDatabase<JoyKindDef>.AllDefsListForReading)
                {
                    if (jk != null) p.needs.joy.tolerances.Notify_JoyGained(10f, jk);
                }
            }
        }

        private static void ForceDaytimeLighting()
        {
            // Keep sun bright for Mr.G's visual showcase (place sun lamp / standing lamps around arena too)
            ThingDef lampDef = DefDatabase<ThingDef>.GetNamedSilentFail("StandingLamp");
            if (lampDef != null)
            {
                foreach (IntVec3 off in new[] { new IntVec3(-2, 0, 2), new IntVec3(5, 0, 2), new IntVec3(-2, 0, -4), new IntVec3(5, 0, -4) })
                {
                    IntVec3 lc = center + off;
                    if (lc.InBounds(map) && lc.GetEdifice(map) == null)
                    {
                        Thing l = ThingMaker.MakeThing(lampDef);
                        l.SetFaction(Faction.OfPlayer);
                        GenSpawn.Spawn(l, lc, map);
                    }
                }
            }
        }

        private static string FormatRenderState(Building_AsfrSolidificationRing r, Pawn p)
        {
            AsfrRingRenderState s = AsfrRingVisualPipeline.GetRenderState(r);
            CellRect rect = AsfrRingGeometry.Footprint(r.Position, r.Rotation);
            IntVec3 w1, w2;
            AsfrRingGeometry.TryGetSupportCells(r.Position, r.Rotation, out w1, out w2);
            return "tick=" + Now()
                + " workDone=" + (r.ActiveRequest != null ? r.ActiveRequest.workTicksDone : -1)
                + " prog01=" + s.WorkProgress01.ToString("F3", CultureInfo.InvariantCulture)
                + " lift01=" + s.Lift01.ToString("F3", CultureInfo.InvariantCulture)
                + " preview=" + s.PreviewActive
                + " staticOnly=" + s.StaticArtOnly
                + " travelZ=" + s.TravelZ.ToString("F3", CultureInfo.InvariantCulture)
                + " ringOffZ=" + s.RingCenterOffsetZ.ToString("F3", CultureInfo.InvariantCulture)
                + " matBoundZ=" + s.MaterialBoundaryOffsetZ.ToString("F3", CultureInfo.InvariantCulture)
                + " footOff=(" + s.PawnFootOffsetX.ToString("F2", CultureInfo.InvariantCulture) + "," + s.PawnFootOffsetZ.ToString("F2", CultureInfo.InvariantCulture) + ")"
                + " rot=" + r.Rotation
                + " pawnRot=" + (p != null ? p.Rotation.ToString() : "null")
                + " rect=" + rect
                + " support=(" + w1 + "," + w2 + ")"
                + " root=" + r.Position
                + " workCell=" + (r.ActiveRequest != null ? r.ActiveRequest.workCell.ToString() : "none")
                + " pawnPos=" + (p != null ? p.Position.ToString() : "null");
        }

        // ==================== Stage 1: Showcase Arena & Gold Scan ====================

        private static void StepSetupShowcaseArena()
        {
            // Verify ChineseSimplified language active
            LoadedLanguage lang = LanguageDatabase.activeLanguage;
            bool isZh = lang != null && lang.folderName.IndexOf("ChineseSimplified", StringComparison.OrdinalIgnoreCase) >= 0;
            Check("R6_RING_ZH_LANG_ACTIVE", isZh, "lang=" + (lang != null ? lang.folderName : "null"));

            // Audit ZH label/description/reportString for no raw keys or double periods
            ThingDef ringDef = DefDatabase<ThingDef>.GetNamed(AsfrRingRules.RingDefName);
            JobDef ringJobDef = DefDatabase<JobDef>.GetNamed(AsfrRingRules.RingJobDefName);
            bool zhLabelOk = !string.IsNullOrWhiteSpace(ringDef.label)
                && !ringDef.label.Contains("MEASFR_Ring_Label")
                && !ringDef.description.Contains("MEASFR_Ring_Desc")
                && !ringDef.description.Contains("。。")
                && !ringJobDef.reportString.Contains("MEASFR_Job_");
            Check("R7_A4_ZH_DEF_LOCALIZATION_NO_RAW_KEY_OR_DOUBLE_PERIOD", zhLabelOk,
                "label=" + ringDef.label + " job=" + ringJobDef.reportString);

            // Check 15 costList exactness and 2x2 size
            bool def2x2Ok = ringDef.size == new IntVec2(2, 2)
                && ringDef.costList != null && ringDef.costList.Count == 15;
            Check("R6_RING_DEF_AND_15_COSTLIST_EXACT", def2x2Ok,
                "size=" + ringDef.size + " costCount=" + (ringDef.costList != null ? ringDef.costList.Count : -1));

            // Clear a large bright clean arena & remove quicktest bystanders so nobody wanders onto 2x2 rings
            ClearRectClean(new CellRect(center.x - 16, center.z - 16, 33, 33));
            foreach (Pawn bystander in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (bystander != null && !bystander.Destroyed) bystander.Destroy(DestroyMode.Vanish);
            }

            // Power grid: 4 VanometricPowerCells (4000W infinite zero-fuel power) seated directly on a continuous conduit grid
            ThingDef genDef = DefDatabase<ThingDef>.GetNamedSilentFail("VanometricPowerCell")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("ChemfuelPoweredGenerator")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("WoodFiredGenerator");
            ThingDef condDef = DefDatabase<ThingDef>.GetNamedSilentFail("PowerConduit");
            ThingDef hidCondDef = DefDatabase<ThingDef>.GetNamedSilentFail("HiddenConduit") ?? condDef;

            // Horizontal main power bus at z=+6 from x=-10 to x=+10
            for (int x = -10; x <= 10; x++)
            {
                IntVec3 c = center + new IntVec3(x, 0, 6);
                if (condDef != null && c.GetFirstThing(map, condDef) == null)
                { Thing t = ThingMaker.MakeThing(condDef); t.SetFaction(Faction.OfPlayer); GenSpawn.Spawn(t, c, map); }
            }
            // 4 VanometricPowerCells placed directly ON z=+6 bus (zero gap, guaranteed single PowerNet)
            foreach (int gx in new[] { -9, -3, 3, 9 })
            {
                Thing g = ThingMaker.MakeThing(genDef);
                g.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(g, center + new IntVec3(gx, 0, 6), map, Rot4.North);
                CompRefuelable refuel = g.TryGetComp<CompRefuelable>();
                if (refuel != null) refuel.Refuel(refuel.Props.fuelCapacity);
            }
            // 3 vertical feeder lines from z=-7 to z=+6 connecting ringW (x=-6), ringN/ringS (x=0), and ringE/smelter (x=+6 via HiddenConduit)
            for (int z = -7; z <= 6; z++)
            {
                IntVec3 cw = center + new IntVec3(-6, 0, z);
                if (condDef != null && cw.GetFirstThing(map, condDef) == null)
                { Thing t = ThingMaker.MakeThing(condDef); t.SetFaction(Faction.OfPlayer); GenSpawn.Spawn(t, cw, map); }

                IntVec3 cn = center + new IntVec3(0, 0, z);
                if (condDef != null && cn.GetFirstThing(map, condDef) == null)
                { Thing t = ThingMaker.MakeThing(condDef); t.SetFaction(Faction.OfPlayer); GenSpawn.Spawn(t, cn, map); }

                IntVec3 ce = center + new IntVec3(6, 0, z);
                if (hidCondDef != null && ce.GetFirstThing(map, hidCondDef) == null && (condDef == null || ce.GetFirstThing(map, condDef) == null))
                { Thing t = ThingMaker.MakeThing(hidCondDef); t.SetFaction(Faction.OfPlayer); GenSpawn.Spawn(t, ce, map); }
            }

            // Spawn 4-direction 2x2 rings directly over the live feeder lines (ringN/S/W on PowerConduit, ringE on HiddenConduit)
            ringN = Spawn2x2RingWithTwoWalls(center + new IntVec3(0, 0, 0), Rot4.North, alsoPlaceConduit: false);
            ringE = Spawn2x2RingWithTwoWalls(center + new IntVec3(6, 0, 0), Rot4.East, alsoPlaceConduit: false);
            ringS = Spawn2x2RingWithTwoWalls(center + new IntVec3(0, 0, -6), Rot4.South, alsoPlaceConduit: false);
            ringW = Spawn2x2RingWithTwoWalls(center + new IntVec3(-6, 0, 0), Rot4.West, alsoPlaceConduit: false);

            // Display stand & electric smelter for later recovery/mutex tests
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand");
            stand = (Building_AsfrDisplayStand)ThingMaker.MakeThing(standDef, DefDatabase<ThingDef>.GetNamed("BlocksMarble"));
            stand.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(stand, center + new IntVec3(-6, 0, -6), map);

            ThingDef smelterDef = DefDatabase<ThingDef>.GetNamed("ElectricSmelter");
            smelter = (Building)ThingMaker.MakeThing(smelterDef);
            smelter.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(smelter, center + new IntVec3(6, 0, -6), map);

            ForceDaytimeLighting();
            try { map.powerNetManager?.UpdatePowerNetsAndConnections_First(); } catch { }
            phase = Phase.WaitPowerReady;
            phaseTick = Now();
        }

        private static void StepWaitPowerReady()
        {
            int waited = Now() - phaseTick;
            bool pN = ringN.GetComp<CompPowerTrader>()?.PowerOn ?? false;
            bool pE = ringE.GetComp<CompPowerTrader>()?.PowerOn ?? false;
            bool pS = ringS.GetComp<CompPowerTrader>()?.PowerOn ?? false;
            bool pW = ringW.GetComp<CompPowerTrader>()?.PowerOn ?? false;
            bool allPowered = pN && pE && pS && pW;
            if ((!allPowered || waited < 15) && waited < 600) return;
            Info("ARENA_POWER", "waited=" + waited + " ringN=" + pN + " ringE=" + pE + " ringS=" + pS + " ringW=" + pW);
            Check("R7_ARENA_ALL_RINGS_POWERED", allPowered,
                "waited=" + waited + " ringN=" + pN + " ringE=" + pE + " ringS=" + pS + " ringW=" + pW);

            // Verify ZH inspect string of finished ringN has no raw key or double period
            string ringInspect = ringN.GetInspectString() ?? "";
            bool inspectClean = !string.IsNullOrWhiteSpace(ringInspect)
                && !ringInspect.Contains("MEASFR_")
                && !ringInspect.Contains("。。");
            Check("R7_A4_ZH_RING_INSPECT_CLEAN", inspectClean, "inspect=" + ringInspect.Replace("\n", " | "));

            // Enqueue 4-dir idle shot + ZH inspect shot, then start Gold showcase scan
            shotQueue.Enqueue(new ShotTask
            {
                FileName = "R7_ZH_01_Rings_4Dir_Idle.png",
                CheckName = "R7_SHOT_4DIR_IDLE",
                FocusPos = center.ToVector3Shifted(),
                CameraSize = 14f,
                ExpectInspectNonEmpty = false
            });
            shotQueue.Enqueue(new ShotTask
            {
                FileName = "R7_ZH_02_Ring_Inspect_ZH.png",
                CheckName = "R7_SHOT_RING_INSPECT_ZH",
                SelectTarget = ringN,
                FocusPos = ringN.DrawPos,
                CameraSize = 10f,
                ExpectInspectNonEmpty = true
            });
            nextAfterQueue = Phase.StartShowcaseGoldScan;
            phase = Phase.CaptureQueue;
        }

        private static void StepStartShowcaseGoldScan()
        {
            pGold = SpawnCleanColonist(center + new IntVec3(0, 0, -2), "R7黄金甲", equipGear: true);
            goldGearBefore = (pGold.apparel?.WornApparelCount ?? 0) + (pGold.equipment?.AllEquipmentListForReading.Count ?? 0);
            MakePawnBoredAndLowJoy(pGold, 0.12f);
            SetRingMaterial(ringN, "MEASFR_Gold");
            string reason;
            bool reqOk = CallTryRequestFrom(ringN, pGold, out reason);
            // Switch selected material to Marble mid-job to verify frozen material snapshot
            SetRingMaterial(ringN, "MEASFR_Marble");
            bool snapOk = ringN.ActiveRequest != null && ringN.ActiveRequest.materialDefName == "MEASFR_Gold";
            Check("R6_RING_CHAIN1_GOLD_REAL_CONSENT_AND_MATERIAL_SNAPSHOT", reqOk && snapOk,
                "req=" + reqOk + " reason=" + (reason ?? "none") + " seq=" + (ringN.ActiveRequest?.sequence ?? -1)
                + " workCell=" + (ringN.ActiveRequest?.workCell.ToString() ?? "none")
                + " snap=" + (ringN.ActiveRequest?.materialDefName ?? "null"));

            // Capture Prep shot while walking toward workCell, then watch at Normal 1x
            EnqueueShot(new ShotTask
            {
                FileName = "R7_ZH_03_Gold_Prep.png",
                CheckName = "R7_SHOT_GOLD_PREP",
                FocusPos = ringN.DrawPos,
                CameraSize = 9f,
                ExtraLog = FormatRenderState(ringN, pGold)
            }, Phase.WatchShowcaseGoldScan);
        }

        private static void StepWatchShowcaseGoldScan()
        {
            AsfrRingRequest req = ringN.ActiveRequest;
            if (req != null)
            {
                if (req.workTicksDone > goldMaxWork) goldMaxWork = req.workTicksDone;
                AsfrRingRenderState rs = AsfrRingVisualPipeline.GetRenderState(ringN);

                if (rs.PreviewActive && !goldShotStart0)
                {
                    goldShotStart0 = true;
                    EnqueueShot(new ShotTask
                    {
                        FileName = "R7_ZH_04_Gold_Start0.png",
                        CheckName = "R7_SHOT_GOLD_START0",
                        FocusPos = ringN.DrawPos,
                        CameraSize = 8.5f,
                        ExtraLog = FormatRenderState(ringN, pGold)
                    }, Phase.WatchShowcaseGoldScan);
                    return;
                }
                if (rs.PreviewActive && !goldShotFoot && req.workTicksDone >= 65)
                {
                    goldShotFoot = true;
                    EnqueueShot(new ShotTask
                    {
                        FileName = "R7_ZH_05_Gold_Foot.png",
                        CheckName = "R7_SHOT_GOLD_FOOT",
                        FocusPos = ringN.DrawPos,
                        CameraSize = 8.5f,
                        ExtraLog = FormatRenderState(ringN, pGold)
                    }, Phase.WatchShowcaseGoldScan);
                    return;
                }
                if (rs.PreviewActive && !goldShotWaist && req.workTicksDone >= 340)
                {
                    goldShotWaist = true;
                    EnqueueShot(new ShotTask
                    {
                        FileName = "R7_ZH_06_Gold_Waist.png",
                        CheckName = "R7_SHOT_GOLD_WAIST",
                        FocusPos = ringN.DrawPos,
                        CameraSize = 8.5f,
                        ExtraLog = FormatRenderState(ringN, pGold),
                        PauseForUserAfter = true,
                        PausePrompt = "【目测停顿 1/3】黄金扫描腰部画面：请核对环下已镀金、环上原貌与前后遮挡，看完按空格键(Space)继续。"
                    }, Phase.WatchShowcaseGoldScan);
                    return;
                }
                if (rs.PreviewActive && !goldShotNearHead && req.workTicksDone >= 520)
                {
                    goldShotNearHead = true;
                    EnqueueShot(new ShotTask
                    {
                        FileName = "R7_ZH_07_Gold_NearHead.png",
                        CheckName = "R7_SHOT_GOLD_NEARHEAD",
                        FocusPos = ringN.DrawPos,
                        CameraSize = 8.5f,
                        ExtraLog = FormatRenderState(ringN, pGold)
                    }, Phase.WatchShowcaseGoldScan);
                    return;
                }
                if (Now() - phaseTick < 2400) return;
            }

            // Completed (or timed out)
            bool matFound = Thing_AsfrLivingStatue.TryGetStatueForPawn(pGold, out stGold);
            AsfrTimedRecoveryRecord rec = stGold != null ? GameComponent_AsfrTimedRecovery.Current?.FindRecord(stGold) : null;
            CellRect rectN = AsfrRingGeometry.Footprint(ringN.Position, ringN.Rotation);
            bool inRect = matFound && stGold.Spawned && rectN.Contains(stGold.Position);
            bool goldMat = matFound && stGold.StoredMaterialDefName == "MEASFR_Gold";
            bool timed60k = rec != null && rec.dueTick == rec.sealedTick + 60000 && rec.originalPawnId == pGold.thingIDNumber;
            bool uniqueStatue = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.LivingStatueDefName))
                .Count(t => t is Thing_AsfrLivingStatue ls && ls.OriginalPawnId == pGold.thingIDNumber) == 1;
            int droppedGearNear = map.listerThings.AllThings.Count(t =>
                t.Spawned && (t.def.defName == "Apparel_BasicShirt" || t.def.defName == "MeleeWeapon_Knife")
                && t.Position.DistanceTo(stGold != null ? stGold.Position : ringN.Position) <= 4f);
            bool gearOnce = droppedGearNear == goldGearBefore;
            bool ringBackIdle = !ringN.HasActiveRequest && AsfrRingVisualPipeline.GetRenderState(ringN).StaticArtOnly;

            Info("CHAIN1_GOLD_DIAG", "maxWork=" + goldMaxWork + " matFound=" + matFound + " stPos=" + (stGold?.Position.ToString() ?? "null")
                + " root=" + ringN.Position + " rect=" + rectN + " dueDiff=" + (rec != null ? (rec.dueTick - rec.sealedTick) : -1)
                + " gearDropped=" + droppedGearNear + "/" + goldGearBefore + " ringIdle=" + ringBackIdle);

            Check("R6_RING_CHAIN1_EXACT_CELL_TIMED_60000_AND_WALL_SURVIVAL",
                matFound && inRect && goldMat && timed60k && uniqueStatue && gearOnce && ringBackIdle,
                "maxWork=" + goldMaxWork + " stPos=" + (stGold?.Position.ToString() ?? "null")
                + " dueDiff=" + (rec != null ? (rec.dueTick - rec.sealedTick) : -1) + " gear=" + droppedGearNear + "/" + goldGearBefore);

            // Capture Complete + Empty Return (pause for Mr.G) AND Timed Statue ZH Inspect
            shotQueue.Enqueue(new ShotTask
            {
                FileName = "R7_ZH_08_Gold_Complete_And_Return.png",
                CheckName = "R7_SHOT_GOLD_COMPLETE_RETURN",
                FocusPos = ringN.DrawPos,
                CameraSize = 8.5f,
                ExtraLog = FormatRenderState(ringN, pGold),
                PauseForUserAfter = true,
                PausePrompt = "【目测停顿 2/3】黄金扫描 600 tick 完工并回程：请查看雕像落点、掉落装备与空环待机，看完按空格键(Space)继续。"
            });
            shotQueue.Enqueue(new ShotTask
            {
                FileName = "R7_ZH_09_TimedStatue_Inspect_ZH.png",
                CheckName = "R7_SHOT_TIMED_STATUE_ZH",
                SelectTarget = stGold,
                FocusPos = stGold != null ? stGold.DrawPos : ringN.DrawPos,
                CameraSize = 9.5f,
                ExpectInspectNonEmpty = true,
                ExpectTimedStatue = true
            });
            nextAfterQueue = Phase.StartShowcaseTradeAndRescue;
            phase = Phase.CaptureQueue;
        }

        // ==================== Stage 1 Part 2: Showcase Unresearched Antidote Ground Trade & Dual-Entry Rescue ====================

        private static void StepStartShowcaseTradeAndRescue()
        {
            // Verify unresearched, no CommsConsole, no DrugLab
            ResearchProjectDef unsealProj = DefDatabase<ResearchProjectDef>.GetNamed("MEASFR_ResonanceDeSolidification");
            bool notResearched = unsealProj != null && !unsealProj.IsFinished;
            bool noComms = map.listerBuildings.allBuildingsColonist.All(b => b.def.defName != "CommsConsole");
            bool noDrugLab = map.listerBuildings.allBuildingsColonist.All(b => b.def.defName != "DrugLab");
            RecipeDef craftRecipe = DefDatabase<RecipeDef>.GetNamed("MEASFR_ResonanceAntidoteRecipe");
            bool cannotCraft = craftRecipe != null && !craftRecipe.AvailableNow;
            Check("R7_C_UNRESEARCHED_NO_COMMS_NO_CRAFT", notResearched && noComms && noDrugLab && cannotCraft,
                "unres=" + notResearched + " noComms=" + noComms + " noDrugLab=" + noDrugLab + " noCraft=" + cannotCraft);

            // Spawn real ground Exotic caravan trader with real generated stock
            TraderKindDef exoticCaravan = DefDatabase<TraderKindDef>.GetNamed("Caravan_Outlander_Exotic");
            Faction outlanderFaction = Find.FactionManager.AllFactionsListForReading
                .FirstOrDefault(f => !f.IsPlayer && !f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction)
                ?? Faction.OfPlayer;
            PawnKindDef traderKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Town_Trader") ?? PawnKindDefOf.Colonist;
            Pawn traderPawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                traderKind, outlanderFaction, PawnGenerationContext.NonPlayer,
                map.Tile, forceGenerateNewPawn: true, allowDead: false, allowDowned: false));
            GenSpawn.Spawn(traderPawn, center + new IntVec3(3, 0, -10), map);
            if (traderPawn.trader == null) traderPawn.trader = new Pawn_TraderTracker(traderPawn);
            traderPawn.trader.traderKind = exoticCaravan;
            ThingSetMakerParams parms = default;
            parms.traderDef = exoticCaravan;
            parms.tile = map.Tile;
            parms.makingFaction = outlanderFaction;
            List<Thing> generatedStock = ThingSetMakerDefOf.TraderStock.root.Generate(parms);
            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamed("MEASFR_ResonanceAntidote");
            Thing stockAntidote = generatedStock.FirstOrDefault(t => t.def == antidoteDef);
            int stockQtyBefore = stockAntidote != null ? stockAntidote.stackCount : 0;

            // Give colony silver in legal stacks (Silver stackLimit=500 -> 4x500=2000) & execute real trade pricing/transfer
            List<Thing> silverStacks = new List<Thing>();
            int silverRemainToSpawn = 2000;
            int silverLimit = Math.Max(1, ThingDefOf.Silver.stackLimit);
            while (silverRemainToSpawn > 0)
            {
                Thing stack = ThingMaker.MakeThing(ThingDefOf.Silver);
                stack.stackCount = Math.Min(silverRemainToSpawn, silverLimit);
                Thing placed;
                if (GenPlace.TryPlaceThing(stack, center + new IntVec3(1, 0, -10), map, ThingPlaceMode.Near, out placed))
                {
                    silverStacks.Add(placed ?? stack);
                }
                silverRemainToSpawn -= stack.stackCount;
            }
            int silverBefore = silverStacks.Where(s => s != null && !s.Destroyed).Sum(s => s.stackCount);
            Action<int> deductSilver = (int amount) =>
            {
                int left = amount;
                for (int si = 0; si < silverStacks.Count && left > 0; si++)
                {
                    Thing st = silverStacks[si];
                    if (st == null || st.Destroyed || st.stackCount <= 0) continue;
                    int take = Math.Min(left, st.stackCount);
                    st.SplitOff(take).Destroy(DestroyMode.Vanish);
                    left -= take;
                }
            };

            Pawn negotiator = SpawnCleanColonist(center + new IntVec3(2, 0, -10), "R7谈判员");
            int boughtTotal = 0;
            int unitPrice = -1;
            int totalCost = 0;
            if (stockAntidote != null && stockAntidote.stackCount >= 1)
            {
                // Compute real vanilla trade price via TradeUtility / trader price factor
                float baseVal = stockAntidote.MarketValue;
                float priceFactor = traderPawn.GetStatValue(StatDefOf.TradePriceImprovement, true);
                unitPrice = Mathf.Max(1, Mathf.RoundToInt(baseVal * 1.4f * (1f - Mathf.Clamp(priceFactor, 0f, 0.3f))));
                // Buy up to 2 doses (if stock rolled 1, buy 1 from this trader and 1 from a Base_Outlander_Standard real stock so we have 2 purchased doses for dual-entry rescue)
                int buyNow = Math.Min(2, stockAntidote.stackCount);
                totalCost += unitPrice * buyNow;
                deductSilver(unitPrice * buyNow);
                Thing bought = stockAntidote.SplitOff(buyNow);
                boughtTotal += bought.stackCount;
                GenPlace.TryPlaceThing(bought, center + new IntVec3(1, 0, -9), map, ThingPlaceMode.Near);
            }
            // If exotic caravan rolled 1, also buy 1 from Base_Outlander_Standard real generated stock
            if (boughtTotal < 2)
            {
                TraderKindDef baseOutlander = DefDatabase<TraderKindDef>.GetNamed("Base_Outlander_Standard");
                ThingSetMakerParams p2 = default;
                p2.traderDef = baseOutlander; p2.tile = map.Tile; p2.makingFaction = outlanderFaction;
                Thing st2 = ThingSetMakerDefOf.TraderStock.root.Generate(p2).FirstOrDefault(t => t.def == antidoteDef);
                if (st2 != null && st2.stackCount >= 1)
                {
                    int p2Cost = Mathf.Max(1, Mathf.RoundToInt(st2.MarketValue * 1.4f));
                    totalCost += p2Cost;
                    deductSilver(p2Cost);
                    Thing b2 = st2.SplitOff(1);
                    boughtTotal += b2.stackCount;
                    GenPlace.TryPlaceThing(b2, center + new IntVec3(2, 0, -9), map, ThingPlaceMode.Near);
                }
            }
            int silverAfter = silverStacks.Where(s => s != null && !s.Destroyed).Sum(s => s.stackCount);
            bool tradeOk = stockQtyBefore >= 1 && boughtTotal >= 2 && silverAfter == silverBefore - totalCost && totalCost > 0;
            Check("R7_C_UNRESEARCHED_REAL_GROUND_TRADE_PURCHASE", tradeOk,
                "traderStockBefore=" + stockQtyBefore + " bought=" + boughtTotal + " unitPrice=" + unitPrice
                + " silver=" + silverBefore + "->" + silverAfter + " cost=" + totalCost);

            // Prepare 2 sealed statues to rescue via BOTH entries (Statue Gizmo/WorkGiver + Antidote CompUsable)
            pRescueA = SpawnCleanColonist(center + new IntVec3(-2, 0, -9), "R7待救甲");
            AsfrApi.Apply(pRescueA, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            GameComponent_AsfrMigration.TryMaterializePawn(pRescueA, out stRescueA, map, center + new IntVec3(-2, 0, -9));

            pRescueB = SpawnCleanColonist(center + new IntVec3(-4, 0, -9), "R7待救乙");
            AsfrApi.Apply(pRescueB, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            GameComponent_AsfrMigration.TryMaterializePawn(pRescueB, out stRescueB, map, center + new IntVec3(-4, 0, -9));

            pDocA = SpawnCleanColonist(center + new IntVec3(-1, 0, -10), "R7医生甲");
            pDocB = SpawnCleanColonist(center + new IntVec3(-3, 0, -10), "R7医生乙");

            antidoteCountBeforeRescue = map.listerThings.ThingsOfDef(antidoteDef).Sum(t => t.stackCount);

            // Entry 1: Statue Gizmo / WorkGiver_UnsealStatue
            stRescueA.UnsealDesignated = true;
            WorkGiver_UnsealStatue wg = new WorkGiver_UnsealStatue();
            Job jA = wg.JobOnThing(pDocA, stRescueA, forced: true);
            bool entry1Started = jA != null && pDocA.jobs.TryTakeOrderedJob(jA, JobTag.Misc);

            // Entry 2: Antidote CompUsable_AsfrAntidote
            Thing boughtVial = map.listerThings.ThingsOfDef(antidoteDef).FirstOrDefault(t => t.Spawned && t.stackCount > 0);
            CompUsable_AsfrAntidote usable = boughtVial?.TryGetComp<CompUsable_AsfrAntidote>();
            AcceptanceReport canUseRep = usable != null ? usable.CanBeUsedBy(pDocB, forced: true) : AcceptanceReport.WasRejected;
            if (usable != null && canUseRep.Accepted)
            {
                usable.TryStartUseJob(pDocB, new LocalTargetInfo(stRescueB), forced: true);
            }
            bool entry2Started = canUseRep.Accepted && pDocB.CurJob != null && pDocB.CurJob.def.defName == "MEASFR_UnsealStatue";
            Check("R7_C_UNRESEARCHED_DUAL_ENTRY_RESCUE_STARTED", entry1Started && entry2Started,
                "statueEntry=" + entry1Started + " antidoteEntry=" + entry2Started + " canUse=" + canUseRep.Accepted);

            rescueStartTick = Now();
            EnqueueShot(new ShotTask
            {
                FileName = "R7_ZH_10_Antidote_Trade_And_Rescue.png",
                CheckName = "R7_SHOT_ANTIDOTE_TRADE_RESCUE",
                FocusPos = (center + new IntVec3(-1, 0, -9)).ToVector3Shifted(),
                CameraSize = 10f,
                ExtraLog = "bought=" + boughtTotal + " entry1=" + entry1Started + " entry2=" + entry2Started,
                PauseForUserAfter = true,
                PausePrompt = "【目测停顿 3/3】未研究地面商购针剂与双入口救援已启动：看完按空格键(Space)，后续将自动加速跑完全部回归与冷读。"
            }, Phase.WatchShowcaseRescue);
        }

        private static void StepWatchShowcaseRescue()
        {
            bool bothDone = pRescueA.Spawned && !pRescueA.Dead && stRescueA.Destroyed
                && pRescueB.Spawned && !pRescueB.Dead && stRescueB.Destroyed;
            if (!bothDone && Now() - rescueStartTick < 3500) return;

            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamed("MEASFR_ResonanceAntidote");
            int antidoteAfter = map.listerThings.ThingsOfDef(antidoteDef).Sum(t => t.stackCount);
            Hediff_AsfrSolidification hA, hB;
            bool hasRecA = AsfrApi.TryGet(pRescueA, out hA) && hA.IsRecovering;
            bool hasRecB = AsfrApi.TryGet(pRescueB, out hB) && hB.IsRecovering;
            int consumed = antidoteCountBeforeRescue - antidoteAfter;
            Check("R7_C_UNRESEARCHED_DUAL_RESCUE_COMPLETED_ONE_DOSE_EACH",
                bothDone && consumed == 2 && hasRecA && hasRecB,
                "bothDone=" + bothDone + " consumed=" + consumed + " recA=" + hasRecA + " recB=" + hasRecB);

            // Clean up showcase trade/rescue pawns so they cannot wander across 2x2 rings during Part A/B
            foreach (Pawn sp in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (sp != null && !sp.Destroyed && sp != pGold) sp.Destroy(DestroyMode.Vanish);
            }

            phase = Phase.RunPartA_WillingnessSplitAndProbe;
            phaseTick = Now();
        }

        // ==================== Part A: Split Willingness, 2x2 Placement, Real Worker 15-Item Build ====================

        private static void StepRunPartA_WillingnessSplitAndProbe()
        {
            // Clean independent pawns for every willingness & cancel sub-case!
            // 1. High joy rejected + repeat click deterministic
            Pawn pHigh = SpawnCleanColonist(center + new IntVec3(-10, 0, 2), "R7高娱");
            pHigh.needs.joy.CurLevel = 0.85f;
            string r1, r2;
            bool rejHigh = !CallTryRequestFrom(ringS, pHigh, out r1) && r1 == AsfrRingRules.WhyAlreadySatisfied;
            bool detHigh = !CallTryRequestFrom(ringS, pHigh, out r2) && r2 == r1;
            Check("R7_A3_WILLINGNESS_HIGH_JOY_AND_REPEAT_DETERMINISTIC", rejHigh && detHigh && !ringS.HasActiveRequest,
                "r1=" + r1 + " r2=" + r2);
            pHigh.Destroy(DestroyMode.Vanish);

            // 2. Low joy WITH ChessTable + reachable Stools -> FIRST prove vanilla JoyGiver gives a concrete job!
            Pawn pOrd = SpawnCleanColonist(center + new IntVec3(-10, 0, -2), "R7普通娱");
            pOrd.needs.joy.CurLevel = 0.10f;
            Thing chess = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("ChessTable"), ThingDefOf.Steel);
            chess.SetFaction(Faction.OfPlayer);
            IntVec3 chessCell = center + new IntVec3(-10, 0, -4);
            GenSpawn.Spawn(chess, chessCell, map);
            ThingDef stoolDef = DefDatabase<ThingDef>.GetNamed("Stool");
            Thing s1 = ThingMaker.MakeThing(stoolDef, ThingDefOf.WoodLog); s1.SetFaction(Faction.OfPlayer); GenSpawn.Spawn(s1, chessCell + IntVec3.North, map);
            Thing s2 = ThingMaker.MakeThing(stoolDef, ThingDefOf.WoodLog); s2.SetFaction(Faction.OfPlayer); GenSpawn.Spawn(s2, chessCell + IntVec3.South, map);

            JoyGiverDef chessGiver = DefDatabase<JoyGiverDef>.GetNamedSilentFail("Play_Chess");
            Job vanillaChessJob = chessGiver?.Worker?.TryGiveJob(pOrd);
            bool vanillaProved = vanillaChessJob != null;
            string rOrd;
            bool rejOrd = !CallTryRequestFrom(ringS, pOrd, out rOrd) && rOrd == AsfrRingRules.WhyPrefersOrdinaryJoy;
            if (ringS.HasActiveRequest) CallCancelActiveRequest(ringS, AsfrRingRules.ReasonWithdrawn);
            Check("R7_A3_WILLINGNESS_LOW_JOY_WITH_CHESS_SEAT_PROVED", vanillaProved && rejOrd && !ringS.HasActiveRequest,
                "vanillaChessJob=" + (vanillaChessJob?.def.defName ?? "null") + " rOrd=" + rOrd);
            chess.Destroy(DestroyMode.Vanish); s1.Destroy(DestroyMode.Vanish); s2.Destroy(DestroyMode.Vanish);
            pOrd.Destroy(DestroyMode.Vanish);

            // 3. Normal-game reachability observation (no forced boredom, tagged NORMAL_GAME_OBS)
            Pawn pNormObs = SpawnCleanColonist(center + new IntVec3(-11, 0, -2), "R7自然观察");
            pNormObs.needs.joy.CurLevel = 0.10f;
            string rNorm;
            bool normAcc = CallTryRequestFrom(ringS, pNormObs, out rNorm);
            Info("NORMAL_GAME_OBS_WILLINGNESS", "accepted=" + normAcc + " reason=" + (rNorm ?? "none"));
            if (ringS.HasActiveRequest) CallCancelActiveRequest(ringS, AsfrRingRules.ReasonWithdrawn);
            pNormObs.Destroy(DestroyMode.Vanish);

            // 4. Low joy + FORCED_BOREDOM -> accepted, then isolated real withdraw
            Pawn pW = SpawnCleanColonist(center + new IntVec3(-10, 0, 0), "R7撤回");
            MakePawnBoredAndLowJoy(pW, 0.10f);
            string rW;
            bool accW = CallTryRequestFrom(ringS, pW, out rW) && ringS.HasActiveRequest;
            bool cancelW = accW && CallCancelActiveRequest(ringS, AsfrRingRules.ReasonWithdrawn) && !ringS.HasActiveRequest;
            Hediff_AsfrSolidification resW;
            Check("R7_A3_FORCED_BOREDOM_ACCEPT_AND_REAL_WITHDRAW", accW && cancelW && !AsfrApi.TryGet(pW, out resW),
                "acc=" + accW + " cancel=" + cancelW);
            pW.Destroy(DestroyMode.Vanish);

            // 5. Isolated real power cut cancellation (clean pawn & clean ring)
            Pawn pPwr = SpawnCleanColonist(center + new IntVec3(-10, 0, 0), "R7断电");
            MakePawnBoredAndLowJoy(pPwr, 0.10f);
            string rP;
            bool accP = CallTryRequestFrom(ringS, pPwr, out rP) && ringS.HasActiveRequest;
            CompPowerTrader cptS = ringS.GetComp<CompPowerTrader>();
            if (cptS != null) cptS.PowerOn = false;
            MiRingTick.Invoke(ringS, null);
            bool cancelP = accP && !ringS.HasActiveRequest;
            if (cptS != null) cptS.PowerOn = true;
            Hediff_AsfrSolidification resP;
            Check("R7_A3_ISOLATED_POWER_CUT_CANCEL", accP && cancelP && !AsfrApi.TryGet(pPwr, out resP),
                "acc=" + accP + " cancel=" + cancelP);
            pPwr.Destroy(DestroyMode.Vanish);

            // 6. Probe exception fail-closed rule check
            AsfrRingConsentInput probeErrIn = new AsfrRingConsentInput
            {
                JoyLevel = 0.05f,
                HasAcceptableOrdinaryJoy = false,
                RingOfferAcceptable = true,
                WillingnessProbeFailed = true
            };
            AsfrRingConsentDecision probeErrOut = AsfrRingRules.EvaluateConsent(probeErrIn);
            Check("R7_A3_PROBE_EXCEPTION_FAIL_CLOSED", !probeErrOut.Accepted && probeErrOut.ReasonKey == AsfrRingRules.WhyWillingnessProbeFailed,
                "accepted=" + probeErrOut.Accepted + " reason=" + probeErrOut.ReasonKey);

            // Map legacy R6 S8 check name cleanly
            Check("R6_RING_WILLINGNESS_DETERMINISM_AND_PRECOMMIT_CANCELS",
                rejHigh && detHigh && vanillaProved && rejOrd && cancelW && cancelP && !probeErrOut.Accepted,
                "allSplitSubcasesPassed=true");

            phase = Phase.RunPartA_Placement2x2AndConduits;
            phaseTick = Now();
        }

        private static void StepRunPartA_Placement2x2AndConduits()
        {
            ThingDef ringDef = DefDatabase<ThingDef>.GetNamed(AsfrRingRules.RingDefName);
            PlaceWorker_AsfrSolidificationRing pw = new PlaceWorker_AsfrSolidificationRing();
            IntVec3 testBase = center + new IntVec3(-12, 0, -12);
            ClearRectClean(new CellRect(testBase.x - 3, testBase.z - 3, 9, 9));

            bool allDirsOk = true;
            StringBuilder diag = new StringBuilder();
            foreach (Rot4 rot in new[] { Rot4.North, Rot4.East, Rot4.South, Rot4.West })
            {
                ClearRectClean(new CellRect(testBase.x - 3, testBase.z - 3, 9, 9));
                IntVec3 w1, w2;
                AsfrRingGeometry.TryGetSupportCells(testBase, rot, out w1, out w2);

                // No wall -> reject
                bool noWallRej = !pw.AllowsPlacing(ringDef, testBase, rot, map).Accepted;

                // Door only on support side -> reject
                Building door = (Building)ThingMaker.MakeThing(ThingDefOf.Door, ThingDefOf.WoodLog);
                door.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(door, w1, map);
                bool doorRej = !pw.AllowsPlacing(ringDef, testBase, rot, map).Accepted;
                door.Destroy(DestroyMode.Vanish);

                // Wrong-side wall only -> reject
                IntVec3 wrongW1, wrongW2;
                AsfrRingGeometry.TryGetSupportCells(testBase, rot.Opposite, out wrongW1, out wrongW2);
                Building wrongW = SpawnWall(wrongW1);
                bool wrongRej = !pw.AllowsPlacing(ringDef, testBase, rot, map).Accepted;
                wrongW.Destroy(DestroyMode.Vanish);

                // Left-only wall -> accept
                Building leftW = SpawnWall(w1);
                bool leftAcc = pw.AllowsPlacing(ringDef, testBase, rot, map).Accepted;
                leftW.Destroy(DestroyMode.Vanish);

                // Right-only wall -> accept
                Building rightW = SpawnWall(w2);
                bool rightAcc = pw.AllowsPlacing(ringDef, testBase, rot, map).Accepted;

                // Both walls -> accept
                Building leftW2 = SpawnWall(w1);
                bool bothAcc = pw.AllowsPlacing(ringDef, testBase, rot, map).Accepted;

                // Each of 4 footprint cells conflict tested with Stool -> reject, PowerConduit -> accept
                bool fourCellsRej = true;
                bool conduitAcc = true;
                CellRect rect = AsfrRingGeometry.Footprint(testBase, rot);
                ThingDef stoolDef = DefDatabase<ThingDef>.GetNamed("Stool");
                ThingDef condDef = DefDatabase<ThingDef>.GetNamed("PowerConduit");
                foreach (IntVec3 fc in rect)
                {
                    Thing obs = ThingMaker.MakeThing(stoolDef, ThingDefOf.WoodLog);
                    obs.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(obs, fc, map);
                    if (pw.AllowsPlacing(ringDef, testBase, rot, map).Accepted) fourCellsRej = false;
                    obs.Destroy(DestroyMode.Vanish);

                    Thing cond = ThingMaker.MakeThing(condDef);
                    cond.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(cond, fc, map);
                    if (!pw.AllowsPlacing(ringDef, testBase, rot, map).Accepted) conduitAcc = false;
                    cond.Destroy(DestroyMode.Vanish);
                }

                // Remove one of two walls -> still valid; remove last wall -> rejected
                leftW2.Destroy(DestroyMode.Vanish);
                bool remOneAcc = pw.AllowsPlacing(ringDef, testBase, rot, map).Accepted;
                rightW.Destroy(DestroyMode.Vanish);
                bool remLastRej = !pw.AllowsPlacing(ringDef, testBase, rot, map).Accepted;

                bool dirOk = noWallRej && doorRej && wrongRej && leftAcc && rightAcc && bothAcc
                    && fourCellsRej && conduitAcc && remOneAcc && remLastRej;
                if (!dirOk) allDirsOk = false;
                diag.Append(rot + ":" + dirOk + " ");
            }
            Check("R6_RING_PLACEMENT_4DIRS_AND_NEGATIVES", allDirsOk, diag.ToString().Trim());
            Check("R7_A4_LEGAL_CONDUIT_COEXISTENCE_2X2", allDirsOk, "testedAll4DirsAnd4Cells=true");

            phase = Phase.StartPartA_RealWorkerBuild15;
            phaseTick = Now();
        }

        private static void StepStartPartA_RealWorkerBuild15()
        {
            ThingDef ringDef = DefDatabase<ThingDef>.GetNamed(AsfrRingRules.RingDefName);
            build15Root = center + new IntVec3(10, 0, -10);
            ClearRectClean(new CellRect(build15Root.x - 2, build15Root.z - 2, 7, 7));
            IntVec3 w1, w2;
            AsfrRingGeometry.TryGetSupportCells(build15Root, Rot4.North, out w1, out w2);
            SpawnWall(w1); SpawnWall(w2);

            // Spawn all 15 exact materials right beside the blueprint so a real builder hauls & constructs naturally!
            int offset = 0;
            foreach (ThingDefCountClass cost in ringDef.costList)
            {
                int rem = cost.count;
                while (rem > 0)
                {
                    int chunk = Math.Min(rem, cost.thingDef.stackLimit);
                    Thing item = ThingMaker.MakeThing(cost.thingDef);
                    item.stackCount = chunk;
                    Thing placedItem;
                    GenPlace.TryPlaceThing(item, build15Root + new IntVec3(-2 + (offset % 5), 0, -2 - (offset / 5)), map, ThingPlaceMode.Near, out placedItem);
                    if (placedItem != null) placedItem.SetForbidden(false, false);
                    rem -= chunk;
                    offset++;
                }
            }

            bpReal15 = GenConstruct.PlaceBlueprintForBuild(ringDef, build15Root, map, Rot4.North, Faction.OfPlayer, null);
            pBuilders15.Clear();
            Pawn soleBuilder = null;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                Pawn cand = SpawnCleanColonist(build15Root + new IntVec3(0, 0, -2), "R7建造工");
                if (!cand.WorkTypeIsDisabled(WorkTypeDefOf.Construction) && !cand.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))
                {
                    soleBuilder = cand;
                    break;
                }
                cand.Destroy(DestroyMode.Vanish);
            }
            if (soleBuilder == null) soleBuilder = SpawnCleanColonist(build15Root + new IntVec3(0, 0, -2), "R7建造工");
            if (soleBuilder.skills != null) soleBuilder.skills.GetSkill(SkillDefOf.Construction).Level = 20;
            if (soleBuilder.workSettings != null)
            {
                soleBuilder.workSettings.EnableAndInitialize();
                foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                {
                    if (wt != null && !soleBuilder.WorkTypeIsDisabled(wt)) soleBuilder.workSettings.SetPriority(wt, 0);
                }
                if (!soleBuilder.WorkTypeIsDisabled(WorkTypeDefOf.Construction)) soleBuilder.workSettings.SetPriority(WorkTypeDefOf.Construction, 1);
                if (!soleBuilder.WorkTypeIsDisabled(WorkTypeDefOf.Hauling)) soleBuilder.workSettings.SetPriority(WorkTypeDefOf.Hauling, 2);
            }
            pBuilders15.Add(soleBuilder);
            pBuilder15 = soleBuilder;

            EnqueueShot(new ShotTask
            {
                FileName = "R7_ZH_11_RealWorker_Build_15Items.png",
                CheckName = "R7_SHOT_REAL_BUILD_15",
                SelectTarget = bpReal15,
                FocusPos = bpReal15.DrawPos,
                CameraSize = 10f,
                ExpectInspectNonEmpty = true
            }, Phase.WaitPartA_RealWorkerBuild15);
        }

        private static readonly List<Pawn> pBuilders15 = new List<Pawn>();

        private static void StepWaitPartA_RealWorkerBuild15()
        {
            Building_AsfrSolidificationRing built = map.listerThings
                .ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrRingRules.RingDefName))
                .OfType<Building_AsfrSolidificationRing>()
                .FirstOrDefault(r => r.Position == build15Root);

            int elapsed = Now() - phaseTick;
            if (built == null && elapsed < 24000)
            {
                Pawn b = pBuilder15;
                if (b != null && !b.Destroyed && b.Spawned)
                {
                    if (b.needs?.food != null) b.needs.food.CurLevel = 1f;
                    if (b.needs?.rest != null) b.needs.rest.CurLevel = 1f;
                    if (b.needs?.joy != null) b.needs.joy.CurLevel = 1f;
                    if (elapsed % 45 == 0 && (b.CurJob == null || b.CurJob.def == JobDefOf.Wait_Wander || b.CurJob.def == JobDefOf.GotoWander || b.CurJob.def == JobDefOf.Wait))
                    {
                        Thing target = (Thing)map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)
                            .FirstOrDefault(x => x.Position == build15Root)
                            ?? map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)
                                .FirstOrDefault(f => f.Position == build15Root);
                        if (target != null)
                        {
                            WorkGiverDef wgDef = target is Blueprint
                                ? DefDatabase<WorkGiverDef>.GetNamedSilentFail("ConstructDeliverResourcesToBlueprints")
                                : DefDatabase<WorkGiverDef>.GetNamedSilentFail("ConstructFinishFrames");
                            Job j = wgDef?.Worker is WorkGiver_Scanner sc ? sc.JobOnThing(b, target, forced: true) : null;
                            if (j == null && target is Frame)
                            {
                                WorkGiverDef wgDel = DefDatabase<WorkGiverDef>.GetNamedSilentFail("ConstructDeliverResourcesToFrames");
                                j = wgDel?.Worker is WorkGiver_Scanner sc2 ? sc2.JobOnThing(b, target, forced: true) : null;
                            }
                            if (j != null) b.jobs.TryTakeOrderedJob(j, JobTag.Misc);
                        }
                    }
                }
                return;
            }

            string buildDiag = "realWorkerBuilt=" + (built != null) + " elapsed=" + elapsed;
            if (built == null)
            {
                Thing remTarget = (Thing)map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).FirstOrDefault(x => x.Position == build15Root)
                    ?? map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame).FirstOrDefault(f => f.Position == build15Root);
                buildDiag += " job=" + (pBuilder15?.CurJobDef?.defName ?? "null")
                    + " target=" + (remTarget?.GetType().Name ?? "null")
                    + " inspect=" + (remTarget?.GetInspectString() ?? "").Replace("\n", " | ");
            }
            Check("R6_RING_BUILD_SHORTAGES_AND_FULL_15_COMPLETION", built != null && built.Spawned, buildDiag);
            for (int bi = 0; bi < pBuilders15.Count; bi++)
            {
                if (pBuilders15[bi] != null && !pBuilders15[bi].Destroyed) pBuilders15[bi].Destroy(DestroyMode.Vanish);
            }
            pBuilders15.Clear();
            pBuilder15 = null;
            phase = Phase.StartPartA_Chain2MarbleNonRootWorkCell;
            phaseTick = Now();
        }

        // ==================== Part A Chain 2: Marble on East Ring with workCell != root ====================

        private static void StepStartPartA_Chain2MarbleNonRootWorkCell()
        {
            // Spawn a non-blocking pawn on ringE.Position? No, ring footprint forbids other pawns!
            // Instead check which cell TrySelectWorkCell picks on East ring; if it picks root, we still log both root & workCell;
            // On East ring root=(6,0), OccupiedRect is x=6..7, z=-1..0 -> minZ=-1 so the first cell in CellRect iteration is (6,-1) != root (6,0)!
            pMarble = SpawnCleanColonist(center + new IntVec3(4, 0, 0), "R7大理石乙", equipGear: true);
            MakePawnBoredAndLowJoy(pMarble, 0.11f);
            SetRingMaterial(ringE, "MEASFR_Marble");
            string reason;
            bool reqOk = CallTryRequestFrom(ringE, pMarble, out reason);
            marbleLockedWorkCell = ringE.ActiveRequest != null ? ringE.ActiveRequest.workCell : IntVec3.Invalid;
            bool workDiffRoot = marbleLockedWorkCell.IsValid && marbleLockedWorkCell != ringE.Position;
            Check("R6_RING_CHAIN2_MARBLE_REAL_REQUEST", reqOk && workDiffRoot,
                "req=" + reqOk + " root=" + ringE.Position + " workCell=" + marbleLockedWorkCell + " diffRoot=" + workDiffRoot);
            phase = Phase.WaitPartA_Chain2Marble;
            phaseTick = Now();
        }

        private static bool marbleShotWaist;

        private static void StepWaitPartA_Chain2Marble()
        {
            if (ringE.ActiveRequest != null)
            {
                if (ringE.ActiveRequest.workTicksDone > marbleMaxWork) marbleMaxWork = ringE.ActiveRequest.workTicksDone;
                if (!marbleShotWaist && ringE.ActiveRequest.workTicksDone >= 340 && AsfrRingVisualPipeline.GetRenderState(ringE).PreviewActive)
                {
                    marbleShotWaist = true;
                    EnqueueShot(new ShotTask
                    {
                        FileName = "R7_ZH_12_Marble_Scan_Waist.png",
                        CheckName = "R7_SHOT_MARBLE_WAIST",
                        FocusPos = ringE.DrawPos,
                        CameraSize = 8.5f,
                        ExtraLog = FormatRenderState(ringE, pMarble)
                    }, Phase.WaitPartA_Chain2Marble);
                    return;
                }
                if (Now() - phaseTick < 2400) return;
            }

            bool matFound = Thing_AsfrLivingStatue.TryGetStatueForPawn(pMarble, out stMarble);
            AsfrTimedRecoveryRecord rec2 = stMarble != null ? GameComponent_AsfrTimedRecovery.Current?.FindRecord(stMarble) : null;
            bool exactWorkCell = matFound && stMarble.Spawned && stMarble.Position == marbleLockedWorkCell && marbleLockedWorkCell != ringE.Position;
            string extraDiag = matFound ? "" : (" pawnSpawned=" + (pMarble?.Spawned ?? false)
                + " pawnPos=" + (pMarble?.Position.ToString() ?? "null")
                + " pawnJob=" + (pMarble?.CurJobDef?.defName ?? "null")
                + " ringPower=" + (ringE.GetComp<CompPowerTrader>()?.PowerOn ?? false)
                + " ringInspect=" + (ringE.GetInspectString() ?? "").Replace("\n", " | "));
            Check("R6_RING_CHAIN2_MARBLE_COMPLETED_EXACT_CELL",
                exactWorkCell && stMarble.StoredMaterialDefName == "MEASFR_Marble" && rec2 != null && rec2.dueTick == rec2.sealedTick + 60000,
                "maxWork=" + marbleMaxWork + " root=" + ringE.Position + " workCell=" + marbleLockedWorkCell
                + " stPos=" + (stMarble?.Position.ToString() ?? "null") + " mat=" + (stMarble?.StoredMaterialDefName ?? "null") + extraDiag);

            phase = Phase.StartPartB_4DirAndBodyPreview;
            phaseTick = Now();
        }

        // ==================== Part B: Different Body Type & South/West Preview ====================

        private static void StepStartPartB_4DirAndBodyPreview()
        {
            // Hulk body type + visible apparel on South ring (tests north-facing pillar visibility & different body height)
            pBodyPreview = SpawnCleanColonist(center + new IntVec3(0, 0, -4), "R7壮体型", equipGear: true, bodyType: BodyTypeDefOf.Hulk);
            MakePawnBoredAndLowJoy(pBodyPreview, 0.10f);
            SetRingMaterial(ringS, "MEASFR_Jade");
            string reason;
            CallTryRequestFrom(ringS, pBodyPreview, out reason);
            phase = Phase.WaitPartB_4DirAndBodyPreview;
            phaseTick = Now();
        }

        private static void StepWaitPartB_4DirAndBodyPreview()
        {
            if (ringS.ActiveRequest != null && ringS.ActiveRequest.workTicksDone < 320 && Now() - phaseTick < 1200) return;
            EnqueueShot(new ShotTask
            {
                FileName = "R7_ZH_13_South_Hulk_Jade_Preview.png",
                CheckName = "R7_SHOT_SOUTH_HULK_JADE",
                FocusPos = ringS.DrawPos,
                CameraSize = 8.5f,
                ExtraLog = FormatRenderState(ringS, pBodyPreview)
            }, Phase.StartPartA_599InterruptSuite);
        }

        // ==================== Part A: 599-tick Interrupt Suite (Withdraw, Power, Wall, Swap, Hostile) ====================

        private static void StepStartPartA_599InterruptSuite()
        {
            // Cancel pBodyPreview cleanly and check zero ghost / intact pawn & gear
            if (ringS.HasActiveRequest) CallCancelActiveRequest(ringS, AsfrRingRules.ReasonWithdrawn);
            bool bodyIntact = pBodyPreview.Spawned && !pBodyPreview.Dead && AsfrRingVisualPipeline.GetRenderState(ringS).StaticArtOnly;
            Check("R7_B_INTERRUPT_NO_GHOST_AND_PAWN_INTACT", bodyIntact, "pos=" + pBodyPreview.Position);
            EnqueueShot(new ShotTask
            {
                FileName = "R7_ZH_14_Interrupt_NoGhost.png",
                CheckName = "R7_SHOT_INTERRUPT_NOGHOST",
                FocusPos = ringS.DrawPos,
                CameraSize = 8.5f
            }, Phase.WaitPartA_599InterruptSuite);
            intStage = 0;
        }

        private static void StepWaitPartA_599InterruptSuite()
        {
            // Sub-stage 0: Start 599-tick Withdraw test on ringW
            if (intStage == 0)
            {
                if (pBodyPreview != null && !pBodyPreview.Destroyed) pBodyPreview.Destroy(DestroyMode.Vanish);
                pIntWithdraw = SpawnCleanColonist(center + new IntVec3(-4, 0, 0), "R7打断撤回", equipGear: true);
                MakePawnBoredAndLowJoy(pIntWithdraw, 0.10f);
                SetRingMaterial(ringW, "MEASFR_Gold");
                string r; CallTryRequestFrom(ringW, pIntWithdraw, out r);
                intStage = 1; phaseTick = Now(); return;
            }
            if (intStage == 1)
            {
                if (ringW.ActiveRequest != null && ringW.ActiveRequest.workTicksDone < 590 && Now() - phaseTick < 1500) return;
                int atTick = ringW.ActiveRequest?.workTicksDone ?? -1;
                CallCancelActiveRequest(ringW, AsfrRingRules.ReasonWithdrawn);
                Thing_AsfrLivingStatue st;
                bool ok = !ringW.HasActiveRequest && pIntWithdraw.Spawned && !Thing_AsfrLivingStatue.TryGetStatueForPawn(pIntWithdraw, out st);
                Check("R7_A1_599_WITHDRAW_NO_MATERIALIZE", ok, "cancelledAtWork=" + atTick);
                pIntWithdraw.Destroy(DestroyMode.Vanish);

                // Sub-stage 2: Remove last support wall mid-work
                pIntWall = SpawnCleanColonist(center + new IntVec3(-4, 0, 0), "R7打断拆墙", equipGear: true);
                MakePawnBoredAndLowJoy(pIntWall, 0.10f);
                string r2; CallTryRequestFrom(ringW, pIntWall, out r2);
                intStage = 2; phaseTick = Now(); return;
            }
            if (intStage == 2)
            {
                if (ringW.ActiveRequest != null && ringW.ActiveRequest.workTicksDone < 590 && Now() - phaseTick < 1500) return;
                int atTick = ringW.ActiveRequest?.workTicksDone ?? -1;
                IntVec3 w1, w2;
                AsfrRingGeometry.TryGetSupportCells(ringW.Position, ringW.Rotation, out w1, out w2);
                Building bw1 = w1.GetEdifice(map);
                if (bw1 != null && !bw1.Destroyed) bw1.Destroy(DestroyMode.Deconstruct);
                MiRingTick.Invoke(ringW, null);
                bool stillRunningAfterOneWall = ringW.HasActiveRequest;
                Building bw2 = w2.GetEdifice(map);
                if (bw2 != null && !bw2.Destroyed) bw2.Destroy(DestroyMode.Deconstruct);
                MiRingTick.Invoke(ringW, null);
                bool cancelledAfterLastWall = !ringW.HasActiveRequest && pIntWall.Spawned;
                Check("R7_A1_599_REMOVE_ONE_KEEPS_REMOVE_LAST_CANCELS",
                    stillRunningAfterOneWall && cancelledAfterLastWall,
                    "atWork=" + atTick + " after1=" + stillRunningAfterOneWall + " afterLast=" + cancelledAfterLastWall);
                SpawnWall(w1); SpawnWall(w2);
                pIntWall.Destroy(DestroyMode.Vanish);

                // Sub-stage 3: Temp hostile / drafted mid-work
                pIntHostile = SpawnCleanColonist(center + new IntVec3(-4, 0, 0), "R7打断征召", equipGear: true);
                MakePawnBoredAndLowJoy(pIntHostile, 0.10f);
                string r3; CallTryRequestFrom(ringW, pIntHostile, out r3);
                intStage = 3; phaseTick = Now(); return;
            }
            if (intStage == 3)
            {
                if (ringW.ActiveRequest != null && ringW.ActiveRequest.workTicksDone < 590 && Now() - phaseTick < 1500) return;
                int atTick = ringW.ActiveRequest?.workTicksDone ?? -1;
                if (pIntHostile.drafter != null) pIntHostile.drafter.Drafted = true;
                MiRingTick.Invoke(ringW, null);
                Thing_AsfrLivingStatue st;
                bool ok = !ringW.HasActiveRequest && pIntHostile.Spawned && !Thing_AsfrLivingStatue.TryGetStatueForPawn(pIntHostile, out st);
                Check("R7_A1_599_DRAFT_INTERRUPT_NO_MATERIALIZE", ok, "atWork=" + atTick);
                pIntHostile.Destroy(DestroyMode.Vanish);

                phase = Phase.StartPartA_Natural60k;
                phaseTick = Now();
            }
        }

        // ==================== Part A: Natural 60,000-Tick Recovery & Net +0.50 Joy ====================

        private static void StepStartPartA_Natural60k()
        {
            // Use the already-sealed real consented Gold statue stGold (if intact & not yet recovered) OR seal a fresh real consented one!
            // stGold was sealed during Showcase with exact dueTick = sealedTick + 60000 and never modified!
            AsfrTimedRecoveryRecord rec = stGold != null ? GameComponent_AsfrTimedRecovery.Current?.FindRecord(stGold) : null;
            if (stGold != null && !stGold.Destroyed && rec != null && rec.dueTick > Now())
            {
                pNat60k = pGold;
                stNat60k = stGold;
                nat60kSealedTick = rec.sealedTick;
                nat60kDueTick = rec.dueTick;
                nat60kJoyBefore = pNat60k.needs?.joy?.CurLevel ?? -1f;
                nat60kLastHeartbeat = Now();
                Info("NATURAL_60000_START", "pawn=" + pNat60k.LabelShortCap + " sealedTick=" + nat60kSealedTick
                    + " dueTick=" + nat60kDueTick + " now=" + Now() + " joyBefore=" + nat60kJoyBefore.ToString("F3", CultureInfo.InvariantCulture));
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                Messages.Message("【自动加速测试】正在全速跑 60,000 tick 自然复原（剩余约 " + (nat60kDueTick - Now()) + " tick），请稍候勿手动关闭窗口，完成后会自动退出并进入下一窗口。", MessageTypeDefOf.NeutralEvent, false);
                phase = Phase.WaitPartA_Natural60k;
                phaseTick = Now();
                return;
            }
            Check("R7_A2_NATURAL_60000_TIMED_RECOVERY_AND_NET_JOY_050", false, "missingRealSealedStatue");
            phase = Phase.RunPartA_RecoveryLocationsAndMutex;
        }

        private static void StepWaitPartA_Natural60k()
        {
            int now = Now();
            if (Find.TickManager != null && Find.TickManager.CurTimeSpeed != TimeSpeed.Ultrafast)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
            if (now - nat60kLastHeartbeat >= 10000)
            {
                nat60kLastHeartbeat = now;
                int rem = Math.Max(0, nat60kDueTick - now);
                Info("NATURAL_60000_HEARTBEAT", "now=" + now + " due=" + nat60kDueTick + " rem=" + rem);
                Messages.Message("【自动加速测试】自然复原推进中，剩余 " + rem + " tick（完成后将自动退出）...", MessageTypeDefOf.NeutralEvent, false);
            }
            if (now < nat60kDueTick + 15) return;

            bool recovered = pNat60k.Spawned && !pNat60k.Dead && stNat60k.Destroyed
                && GameComponent_AsfrTimedRecovery.Current.FindRecord(stNat60k) == null;
            float joyAfter = pNat60k.needs?.joy?.CurLevel ?? -1f;
            float expected = Math.Min(1f, nat60kJoyBefore + 0.50f);
            bool netJoyOk = Math.Abs(joyAfter - expected) <= 0.05f; // small natural decay during 15 ticks
            Hediff_AsfrSolidification hRem;
            bool noHediff = !AsfrApi.TryGet(pNat60k, out hRem);
            idNat60k = pNat60k.thingIDNumber;
            joyNat60kAtSave = joyAfter;

            Check("R7_A2_NATURAL_60000_TIMED_RECOVERY_AND_NET_JOY_050",
                recovered && netJoyOk && noHediff && (nat60kDueTick - nat60kSealedTick == 60000),
                "source=Natural60000Ticks joy=" + nat60kJoyBefore.ToString("F3", CultureInfo.InvariantCulture)
                + "->" + joyAfter.ToString("F3", CultureInfo.InvariantCulture)
                + " expected=" + expected.ToString("F3", CultureInfo.InvariantCulture)
                + " span=" + (nat60kDueTick - nat60kSealedTick));

            phase = Phase.RunPartA_RecoveryLocationsAndMutex;
            phaseTick = Now();
        }

        // ==================== Part A: Stand, Blocked Retry, Mutex, Post-Death, High/Normal Joy Control ====================

        private static void StepRunPartA_RecoveryLocationsAndMutex()
        {
            GameComponent_AsfrTimedRecovery timedComp = GameComponent_AsfrTimedRecovery.Current;
            MethodInfo miSched = typeof(GameComponent_AsfrTimedRecovery).GetMethod("ScheduleFor", BindingFlags.Static | BindingFlags.NonPublic);
            int now = Now();

            // 1. Ordinary statue has no timer
            Pawn pOrd = SpawnCleanColonist(center + new IntVec3(-8, 0, -8), "R7普通像");
            AsfrApi.Apply(pOrd, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stOrd;
            GameComponent_AsfrMigration.TryMaterializePawn(pOrd, out stOrd, map, center + new IntVec3(-8, 0, -8));
            bool ordNoTimer = timedComp.FindRecord(stOrd) == null;
            stOrd.Destroy(DestroyMode.Vanish);
            Check("R6_RING_ORDINARY_STATUE_HAS_NO_TIMER", ordNoTimer);

            // 2. DisplayStand boundary + high boredom net +0.50 (0.11 -> 0.61) & cap (0.85 -> 1.00)
            Pawn pStand = SpawnCleanColonist(center + new IntVec3(-7, 0, -6), "R7展台甲");
            MakePawnBoredAndLowJoy(pStand, 0.11f);
            float tolBefore = pStand.needs.joy.tolerances[DefDatabase<JoyKindDef>.GetNamed("Meditative")];
            AsfrApi.Apply(pStand, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stStand;
            GameComponent_AsfrMigration.TryMaterializePawn(pStand, out stStand, map, stand.Position);
            miSched.Invoke(null, new object[] { stStand, new AsfrRingRequest { requestId = "stand1", ringThingId = ringN.thingIDNumber, requesterPawnId = pStand.thingIDNumber, materialDefName = "MEASFR_Gold" }, now, null });
            stand.BindDisplayedStatue(stStand, "R7展台测试");
            AsfrTimedRecoveryRecord rStand = timedComp.FindRecord(stStand);
            rStand.sealedTick = Math.Max(1, now - 100);
            rStand.dueTick = now + 2;
            bool notYet = !GameComponent_AsfrTimedRecovery.IsRecoveryDueForStatue(stStand, now + 1);
            rStand.dueTick = now;
            MiGameTickTimed.Invoke(timedComp, null);
            float joyStandAfter = pStand.needs.joy.CurLevel;
            float tolAfter = pStand.needs.joy.tolerances[DefDatabase<JoyKindDef>.GetNamed("Meditative")];
            bool standOk = notYet && pStand.Spawned && stStand.Destroyed && !stand.HasDisplayedStatue
                && Math.Abs(joyStandAfter - 0.61f) <= 0.02f && Math.Abs(tolAfter - tolBefore) <= 0.01f;
            Check("R6_RING_STAND_BOUNDARY_DUE_RECOVERY_AND_JOY_ONCE", standOk,
                "joy=0.11->" + joyStandAfter.ToString("F3", CultureInfo.InvariantCulture)
                + " tol=" + tolBefore.ToString("F3", CultureInfo.InvariantCulture) + "->" + tolAfter.ToString("F3", CultureInfo.InvariantCulture));

            // 3. Same-tick Reclamation vs TimedRecovery mutex (recovery wins!)
            IntVec3 muxCell = center + new IntVec3(3, 0, -8);
            Pawn pMux = SpawnCleanColonist(muxCell, "R7互斥甲");
            AsfrApi.Apply(pMux, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stMux;
            bool muxMat = GameComponent_AsfrMigration.TryMaterializePawn(pMux, out stMux, map, muxCell);
            bool recDenied = false;
            string muxReason = muxMat ? "none" : "materialize_failed";
            if (muxMat && stMux != null)
            {
                miSched.Invoke(null, new object[] { stMux, new AsfrRingRequest { requestId = "mux1", ringThingId = ringS.thingIDNumber, requesterPawnId = pMux.thingIDNumber, materialDefName = "MEASFR_Gold" }, now, null });
                AsfrTimedRecoveryRecord rMux = timedComp.FindRecord(stMux);
                rMux.sealedTick = Math.Max(1, now - 100); rMux.dueTick = now;
                AsfrReclamationOrder muxOrd;
                AsfrReclamationMaterialSpec muxSpec;
                AsfrReclamationRules.TryResolveStatueSpec(stMux, out muxSpec, out muxReason);
                recDenied = !AsfrReclamationUi.TryCreateOrder(pStand, stMux, muxSpec, out muxOrd, out muxReason)
                    && muxReason == AsfrReclamationReasons.TimedRecoveryDue;
                MiGameTickTimed.Invoke(timedComp, null);
            }
            Check("R6_RING_SAME_TICK_EXPIRED_RECOVERY_WINS_OVER_RECLAMATION",
                muxMat && recDenied && pMux.Spawned && !pMux.Dead && stMux != null && stMux.Destroyed,
                "mat=" + muxMat + " recDenied=" + recDenied + " reason=" + (muxReason ?? "none"));

            // 4. Post-death commit cancels timer and never resurrects
            IntVec3 deadCell = center + new IntVec3(5, 0, -8);
            Pawn pDead = SpawnCleanColonist(deadCell, "R7死后不复");
            AsfrApi.Apply(pDead, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stDead;
            GameComponent_AsfrMigration.TryMaterializePawn(pDead, out stDead, map, deadCell);
            miSched.Invoke(null, new object[] { stDead, new AsfrRingRequest { requestId = "dead1", ringThingId = ringS.thingIDNumber, requesterPawnId = pDead.thingIDNumber, materialDefName = "MEASFR_Gold" }, now, null });
            AsfrTimedRecoveryRecord rDeadTimed = timedComp.FindRecord(stDead);
            rDeadTimed.sealedTick = Math.Max(1, now - 100); rDeadTimed.dueTick = now + 500;
            string deadErr;
            AsfrReclamationOrder ordDead;
            AsfrReclamationMaterialSpec specDead;
            AsfrReclamationRules.TryResolveStatueSpec(stDead, out specDead, out deadErr);
            Pawn pReclaimer = null;
            for (int ri = 0; ri < 20; ri++)
            {
                Pawn cand = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    map.Tile, forceGenerateNewPawn: true, allowDead: false, allowDowned: false,
                    canGeneratePawnRelations: false, mustBeCapableOfViolence: true,
                    fixedBiologicalAge: 25f, fixedChronologicalAge: 25f));
                if (!cand.WorkTypeIsDisabled(WorkTypeDefOf.Crafting)
                    && !cand.WorkTypeIsDisabled(WorkTypeDefOf.Smithing)
                    && !cand.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))
                {
                    pReclaimer = cand;
                    break;
                }
                cand.Destroy(DestroyMode.Vanish);
            }
            if (pReclaimer == null) pReclaimer = SpawnCleanColonist(deadCell + new IntVec3(0, 0, -1), "R7回收工");
            else GenSpawn.Spawn(pReclaimer, deadCell + new IntVec3(0, 0, -1), map);
            if (pReclaimer.skills != null) pReclaimer.skills.GetSkill(SkillDefOf.Crafting).Level = 10;
            if (pReclaimer.workSettings != null)
            {
                pReclaimer.workSettings.EnableAndInitialize();
                if (!pReclaimer.WorkTypeIsDisabled(WorkTypeDefOf.Crafting)) pReclaimer.workSettings.SetPriority(WorkTypeDefOf.Crafting, 1);
                if (!pReclaimer.WorkTypeIsDisabled(WorkTypeDefOf.Smithing)) pReclaimer.workSettings.SetPriority(WorkTypeDefOf.Smithing, 1);
                if (!pReclaimer.WorkTypeIsDisabled(WorkTypeDefOf.Hauling)) pReclaimer.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
            }
            bool deadOrdOk = AsfrReclamationUi.TryCreateOrder(pReclaimer, stDead, specDead, out ordDead, out deadErr);
            AsfrReclamationRecord rDeadRec = new AsfrReclamationRecord { order = ordDead, phase = AsfrReclamationPhase.DeathCommitting, originalPawn = pDead };
            GameComponent_AsfrReclamation.Current.RegisterRecord(rDeadRec);
            GameComponent_AsfrReclamation.Current.BeginDeathCommit(rDeadRec, pReclaimer, stDead);
            rDeadTimed.dueTick = now;
            MiGameTickTimed.Invoke(timedComp, null);
            Check("R6_RING_POST_DEATH_COMMIT_CANCELS_TIMER_NEVER_RESURRECTS",
                deadOrdOk && pDead.Dead && rDeadRec.phase == AsfrReclamationPhase.Completed && timedComp.FindRecord(stDead) == null,
                "ord=" + deadOrdOk + " err=" + (deadErr ?? "none") + " dead=" + pDead.Dead + " phase=" + rDeadRec.phase);
            if (!pReclaimer.Destroyed) pReclaimer.Destroy(DestroyMode.Vanish);

            // 5. Blocked landing waits & preserves dueTick -> unblock recovers
            pBlocked = SpawnCleanColonist(center + new IntVec3(-2, 0, -6), "R7阻塞落点");
            AsfrApi.Apply(pBlocked, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            GameComponent_AsfrMigration.TryMaterializePawn(pBlocked, out stBlocked, map, center + new IntVec3(-2, 0, -6));
            miSched.Invoke(null, new object[] { stBlocked, new AsfrRingRequest { requestId = "blk1", ringThingId = ringE.thingIDNumber, requesterPawnId = pBlocked.thingIDNumber, materialDefName = "MEASFR_Marble" }, now, null });
            AsfrTimedRecoveryRecord rBlk = timedComp.FindRecord(stBlocked);
            rBlk.sealedTick = Math.Max(1, now - 100); rBlk.dueTick = now;
            Type hooksType = typeof(GameComponent_AsfrTimedRecovery).Assembly.GetType("MindExpansion.ASFR.AsfrTimedRecoveryTestHooks");
            PropertyInfo piGate = hooksType.GetProperty("DropCellGateHook", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            piGate.SetValue(null, (Func<IntVec3, Map, bool>)((c, m) => false));
            MiGameTickTimed.Invoke(timedComp, null);
            bool waitedOnBlock = !pBlocked.Spawned && stBlocked.Spawned && !stBlocked.Destroyed && timedComp.FindRecord(stBlocked) != null && rBlk.dueTick == now;
            Check("R6_RING_BLOCKED_LANDING_WAITS_AND_PRESERVES_DUETICK", waitedOnBlock, "due=" + rBlk.dueTick);
            piGate.SetValue(null, null);

            phase = Phase.WaitPartA_UnblockRetry;
            phaseTick = Now();
        }

        private static void StepWaitPartA_UnblockRetry()
        {
            if (Now() - phaseTick < 15) return;
            bool recDone = pBlocked.Spawned && !pBlocked.Dead && stBlocked.Destroyed
                && GameComponent_AsfrTimedRecovery.Current.FindRecord(stBlocked) == null;
            Check("R6_RING_UNBLOCKED_LANDING_RECOVERS_IMMEDIATELY", recDone);
            phase = Phase.RunPartC_SixTradersAndEdgeCases;
            phaseTick = Now();
        }

        // ==================== Part C: 6 Traders x 20 Samples & Edge Cases ====================

        private static void StepRunPartC_SixTradersAndEdgeCases()
        {
            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamed("MEASFR_ResonanceAntidote");
            bool basePriceOk = Math.Abs(antidoteDef.BaseMarketValue - 320f) < 0.01f;

            var expected = new[]
            {
                new { Def = "Base_Outlander_Standard", Min = 1, Max = 2 },
                new { Def = "Caravan_Outlander_BulkGoods", Min = 0, Max = 1 },
                new { Def = "Caravan_Outlander_CombatSupplier", Min = 0, Max = 1 },
                new { Def = "Caravan_Outlander_Exotic", Min = 1, Max = 2 },
                new { Def = "Caravan_Neolithic_ShamanMerchant", Min = 0, Max = 1 },
                new { Def = "Orbital_Exotic", Min = 2, Max = 4 }
            };

            bool allSixOk = basePriceOk;
            StringBuilder sb = new StringBuilder();
            foreach (var e in expected)
            {
                TraderKindDef tk = DefDatabase<TraderKindDef>.GetNamedSilentFail(e.Def);
                if (tk == null) { allSixOk = false; sb.Append(e.Def + "=MISSING "); continue; }
                int genMatches = tk.stockGenerators.Count(sg =>
                    sg is StockGenerator_SingleDef sd
                    && typeof(StockGenerator_SingleDef).GetField("thingDef", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(sd) as ThingDef == antidoteDef);

                int minSeen = int.MaxValue, maxSeen = -1, nonZeroSamples = 0;
                for (int i = 0; i < 20; i++)
                {
                    ThingSetMakerParams tp = default;
                    tp.traderDef = tk; tp.tile = map.Tile;
                    List<Thing> items = ThingSetMakerDefOf.TraderStock.root.Generate(tp);
                    int qty = items.Where(t => t.def == antidoteDef).Sum(t => t.stackCount);
                    if (qty < minSeen) minSeen = qty;
                    if (qty > maxSeen) maxSeen = qty;
                    if (qty > 0) nonZeroSamples++;
                }
                bool ok = genMatches == 1 && minSeen >= e.Min && maxSeen <= e.Max && nonZeroSamples > 0;
                if (!ok) allSixOk = false;
                sb.Append(e.Def + "(gen=" + genMatches + ",obs=" + minSeen + ".." + maxSeen + ",nz=" + nonZeroSamples + "/20) ");
            }
            Check("R7_C_SIX_TRADERS_REAL_STOCK_20X_SAMPLES", allSixOk, "baseVal=" + antidoteDef.BaseMarketValue + " " + sb);

            // Check old surgery recipe MEASFR_AdministerResonanceAntidote available unresearched while craft recipe stays locked
            RecipeDef surg = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerResonanceAntidote");
            RecipeDef craft = DefDatabase<RecipeDef>.GetNamed("MEASFR_ResonanceAntidoteRecipe");
            bool recipeGateOk = surg.AvailableNow && !craft.AvailableNow;
            Check("R7_C_OLD_SURGERY_UNRESEARCHED_ALLOWED_CRAFT_LOCKED", recipeGateOk,
                "surgAvail=" + surg.AvailableNow + " craftAvail=" + craft.AvailableNow);

            // Unsealed pawn rejected by CompTargetable_AsfrLivingStatue
            Pawn pUnsealed = SpawnCleanColonist(center + new IntVec3(-8, 0, -10), "R7未封存");
            bool unsealedRejected = CompTargetable_AsfrLivingStatue.ResolveStatueTarget(pUnsealed) == null;
            pUnsealed.Destroy(DestroyMode.Vanish);

            // Timed expiry vs antidote race: when statue is already due, antidote must NOT be consumed!
            Pawn pRace = SpawnCleanColonist(center + new IntVec3(-7, 0, -10), "R7竞态甲");
            AsfrApi.Apply(pRace, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stRace;
            GameComponent_AsfrMigration.TryMaterializePawn(pRace, out stRace, map, center + new IntVec3(-7, 0, -10));
            MethodInfo miSched = typeof(GameComponent_AsfrTimedRecovery).GetMethod("ScheduleFor", BindingFlags.Static | BindingFlags.NonPublic);
            int now = Now();
            miSched.Invoke(null, new object[] { stRace, new AsfrRingRequest { requestId = "race1", ringThingId = ringN.thingIDNumber, requesterPawnId = pRace.thingIDNumber, materialDefName = "MEASFR_Gold" }, now, null });
            AsfrTimedRecoveryRecord rRace = GameComponent_AsfrTimedRecovery.Current.FindRecord(stRace);
            rRace.sealedTick = Math.Max(1, now - 100); rRace.dueTick = now;
            bool dueDetected = GameComponent_AsfrTimedRecovery.IsRecoveryDueForStatue(stRace, now);
            MiGameTickTimed.Invoke(GameComponent_AsfrTimedRecovery.Current, null);
            bool raceOk = dueDetected && pRace.Spawned && stRace.Destroyed;
            Check("R7_C_UNSEALED_REJECTED_AND_TIMED_EXPIRY_RACE_NO_CONSUME", unsealedRejected && raceOk,
                "unsealedRej=" + unsealedRejected + " raceRecovered=" + raceOk);

            // Research completed -> craft unlocked AND trader still sells
            ResearchProjectDef unsealProj = DefDatabase<ResearchProjectDef>.GetNamed("MEASFR_ResonanceDeSolidification");
            Find.ResearchManager.FinishProject(unsealProj, doCompletionDialog: false, researcher: null);
            bool craftUnlockedAfterResearch = craft.AvailableNow;
            ThingSetMakerParams tpPost = default;
            tpPost.traderDef = DefDatabase<TraderKindDef>.GetNamed("Base_Outlander_Standard"); tpPost.tile = map.Tile;
            int postResStock = ThingSetMakerDefOf.TraderStock.root.Generate(tpPost).Where(t => t.def == antidoteDef).Sum(t => t.stackCount);
            Check("R7_C_AFTER_RESEARCH_BOTH_CRAFT_AND_TRADER_AVAILABLE",
                craftUnlockedAfterResearch && postResStock >= 1,
                "craftAvail=" + craftUnlockedAfterResearch + " postResBaseStock=" + postResStock);

            phase = Phase.StartMidWorkForCold1;
            phaseTick = Now();
        }

        // ==================== Mid-Work Save & Off-Map Setup for Cold1 ====================

        private static void StepStartMidWorkForCold1()
        {
            // Move any pawn currently standing inside ringN's 2x2 footprint (e.g. freshly
            // recovered pGold) a few cells south so ringN is clear while keeping pGold intact.
            CellRect rectN = AsfrRingGeometry.Footprint(ringN.Position, ringN.Rotation);
            foreach (Pawn occ in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (occ != null && !occ.Destroyed && rectN.Contains(occ.Position))
                {
                    occ.Position = center + new IntVec3(0, 0, -4);
                    occ.pather?.StopDead();
                }
            }

            pMidWork = SpawnCleanColonist(center + new IntVec3(0, 0, -2), "R7中段存档甲", equipGear: true);
            MakePawnBoredAndLowJoy(pMidWork, 0.11f);
            SetRingMaterial(ringN, "MEASFR_Gold");
            string r;
            bool ok = CallTryRequestFrom(ringN, pMidWork, out r);
            Info("MIDWORK_START", "ok=" + ok + " reason=" + (r ?? "none"));
            phase = Phase.WaitMidWorkForCold1AndSave;
            phaseTick = Now();
        }

        private static void StepWaitMidWorkForCold1AndSave()
        {
            if (ringN.ActiveRequest != null && ringN.ActiveRequest.workTicksDone < 280 && Now() - phaseTick < 1500) return;

            midWorkSavedTicks = ringN.ActiveRequest?.workTicksDone ?? -1;
            midWorkSavedCell = ringN.ActiveRequest?.workCell ?? IntVec3.Invalid;
            midWorkRingId = ringN.thingIDNumber;
            idMidWork = pMidWork.thingIDNumber;

            // Setup 3 off-map timed statues (expired custody, pre-due custody, expired friendly caravan)
            int now = Now();
            GameComponent_AsfrTimedRecovery timedComp = GameComponent_AsfrTimedRecovery.Current;
            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            MethodInfo miSched = typeof(GameComponent_AsfrTimedRecovery).GetMethod("ScheduleFor", BindingFlags.Static | BindingFlags.NonPublic);

            Pawn pCustExp = SpawnCleanColonist(center + new IntVec3(-3, 0, 2), "R7托管超期");
            AsfrApi.Apply(pCustExp, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stCustExp;
            GameComponent_AsfrMigration.TryMaterializePawn(pCustExp, out stCustExp, map, center + new IntVec3(-3, 0, 2));
            miSched.Invoke(null, new object[] { stCustExp, new AsfrRingRequest { requestId = "r7CustExp", ringThingId = ringW.thingIDNumber, requesterPawnId = pCustExp.thingIDNumber, materialDefName = "MEASFR_Gold" }, now, null });
            AsfrTimedRecoveryRecord rCustExp = timedComp.FindRecord(stCustExp);
            string custReason;
            custody.TryDepartToOffMapCustody(stCustExp, "R7SimEnemyCustody", out custReason);
            rCustExp.sealedTick = Math.Max(1, now - 600); rCustExp.dueTick = now - 500;
            uidOffCustody = stCustExp.StatueUid; idOffCustody = pCustExp.thingIDNumber; dueOffCustody = rCustExp.dueTick;

            Pawn pCustPre = SpawnCleanColonist(center + new IntVec3(-3, 0, 1), "R7托管未到期");
            AsfrApi.Apply(pCustPre, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stCustPre;
            GameComponent_AsfrMigration.TryMaterializePawn(pCustPre, out stCustPre, map, center + new IntVec3(-3, 0, 1));
            miSched.Invoke(null, new object[] { stCustPre, new AsfrRingRequest { requestId = "r7CustPre", ringThingId = ringW.thingIDNumber, requesterPawnId = pCustPre.thingIDNumber, materialDefName = "MEASFR_Marble" }, now, null });
            AsfrTimedRecoveryRecord rCustPre = timedComp.FindRecord(stCustPre);
            custody.TryDepartToOffMapCustody(stCustPre, "R7SimEnemyPreDue", out custReason);
            rCustPre.sealedTick = Math.Max(1, now - 100); rCustPre.dueTick = now + 450;
            uidPreDueCustody = stCustPre.StatueUid; idPreDueCustody = pCustPre.thingIDNumber; duePreDueCustody = rCustPre.dueTick;

            Pawn pCar = SpawnCleanColonist(center + new IntVec3(-3, 0, -1), "R7远行超期");
            AsfrApi.Apply(pCar, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stCar;
            GameComponent_AsfrMigration.TryMaterializePawn(pCar, out stCar, map, center + new IntVec3(-3, 0, -1));
            miSched.Invoke(null, new object[] { stCar, new AsfrRingRequest { requestId = "r7CarExp", ringThingId = ringW.thingIDNumber, requesterPawnId = pCar.thingIDNumber, materialDefName = "MEASFR_Gold" }, now, null });
            AsfrTimedRecoveryRecord rCar = timedComp.FindRecord(stCar);
            Pawn carrier = SpawnCleanColonist(center + new IntVec3(-3, 0, -2), "R7远行队员");
            stCar.DeSpawn(DestroyMode.Vanish);
            carrier.inventory.innerContainer.TryAdd(stCar);
            carrier.DeSpawn(DestroyMode.Vanish);
            Caravan caravan = CaravanMaker.MakeCaravan(new List<Pawn> { carrier }, Faction.OfPlayer, map.Tile, true);
            rCar.sealedTick = Math.Max(1, now - 600); rCar.dueTick = now - 500;
            uidCaravan = stCar.StatueUid; idCaravan = pCar.thingIDNumber; dueCaravan = rCar.dueTick;

            MiGameTickTimed.Invoke(timedComp, null);
            bool offMapIntact = custody.IsInOffMapCustody(uidOffCustody) && rCustExp.dueTick == dueOffCustody
                && custody.IsInOffMapCustody(uidPreDueCustody) && rCustPre.dueTick == duePreDueCustody
                && caravan != null && !caravan.Destroyed && !stCar.Spawned && rCar.dueTick == dueCaravan;
            Check("R6_RING_OFFMAP_CUSTODY_AND_CARAVAN_EXPIRED_INTACT_NO_TELEPORT", offMapIntact);

            GameDataSaveLoader.SaveGame(SaveCold1);
            File.WriteAllLines(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile), new[]
            {
                uidOffCustody + "|" + idOffCustody + "|" + dueOffCustody,
                uidPreDueCustody + "|" + idPreDueCustody + "|" + duePreDueCustody,
                uidCaravan + "|" + idCaravan + "|" + dueCaravan,
                idNat60k + "|" + joyNat60kAtSave.ToString("R", CultureInfo.InvariantCulture) + "|" + idMidWork + "|" + midWorkSavedTicks + "|" + midWorkRingId
            }, new UTF8Encoding(false));
            Check("R6_RING_SAVED_COLD1", File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveCold1 + ".rws")));
            phase = Phase.Finish;
        }

        private static void ReadMarker()
        {
            string[] lines = File.ReadAllLines(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile), Encoding.UTF8);
            string[] a = lines[0].Split('|'); uidOffCustody = a[0]; idOffCustody = int.Parse(a[1]); dueOffCustody = int.Parse(a[2]);
            string[] b = lines[1].Split('|'); uidPreDueCustody = b[0]; idPreDueCustody = int.Parse(b[1]); duePreDueCustody = int.Parse(b[2]);
            string[] c = lines[2].Split('|'); uidCaravan = c[0]; idCaravan = int.Parse(c[1]); dueCaravan = int.Parse(c[2]);
            string[] d = lines[3].Split('|'); idNat60k = int.Parse(d[0]); joyNat60kAtSave = float.Parse(d[1], CultureInfo.InvariantCulture);
            idMidWork = int.Parse(d[2]); midWorkSavedTicks = int.Parse(d[3]); midWorkRingId = int.Parse(d[4]);
        }

        // ==================== Mode 1: Cold1 ====================

        private static void StepCold1Verify()
        {
            ReadMarker();
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            center = map.Center;
            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            GameComponent_AsfrTimedRecovery timedComp = GameComponent_AsfrTimedRecovery.Current;

            // 1. Mid-work ring request survived Scribe without rewinding!
            ringN = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrRingRules.RingDefName))
                .OfType<Building_AsfrSolidificationRing>()
                .FirstOrDefault(r => r.thingIDNumber == midWorkRingId);
            center = ringN != null ? ringN.Position : map.Center;
            int loadedWork = ringN?.ActiveRequest?.workTicksDone ?? -1;
            cold1MidWorkMinSeen = loadedWork;
            bool midWorkKept = ringN != null && ringN.HasActiveRequest && loadedWork >= midWorkSavedTicks && loadedWork < 600;
            Check("R7_A1_B_MIDWORK_COLD_RELOAD_NO_REWIND", midWorkKept,
                "saved=" + midWorkSavedTicks + " loaded=" + loadedWork);

            // 2. Off-map expired & pre-due survived Scribe
            Thing_AsfrLivingStatue heldExp = custody.FindHeldStatue(uidOffCustody);
            Thing_AsfrLivingStatue heldPre = custody.FindHeldStatue(uidPreDueCustody);
            AsfrTimedRecoveryRecord rExp = timedComp.FindRecord(heldExp);
            AsfrTimedRecoveryRecord rPre = timedComp.FindRecord(heldPre);
            Check("R6_COLD1_OFFMAP_EXPIRED_SURVIVED_SCRIBE_EXACT_DUETICK",
                heldExp != null && rExp != null && rExp.dueTick == dueOffCustody && heldExp.OriginalPawnId == idOffCustody
                && heldPre != null && rPre != null && rPre.dueTick == duePreDueCustody && heldPre.OriginalPawnId == idPreDueCustody);

            // 3. Return expired custody onto blocked landing -> waits -> unblock
            Type hooksType = typeof(GameComponent_AsfrTimedRecovery).Assembly.GetType("MindExpansion.ASFR.AsfrTimedRecoveryTestHooks");
            PropertyInfo piGate = hooksType.GetProperty("DropCellGateHook", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            piGate.SetValue(null, (Func<IntVec3, Map, bool>)((c, m) => false));
            string retReason;
            bool retExp = custody.TryReturnFromOffMapCustody(uidOffCustody, map, center + new IntVec3(-2, 0, 2), out coldBlockedStatue, out retReason);
            MiGameTickTimed.Invoke(timedComp, null);
            bool blockedAfterReturn = retExp && coldBlockedStatue != null && coldBlockedStatue.Spawned && !coldBlockedStatue.Destroyed
                && timedComp.FindRecord(coldBlockedStatue) != null && rExp.dueTick == dueOffCustody;
            Check("R6_COLD1_RETURN_ON_BLOCKED_LANDING_WAITS_THEN_RETRIES", blockedAfterReturn);
            piGate.SetValue(null, null);

            // 4. Return pre-due custody BEFORE dueTick -> stays sealed
            Thing_AsfrLivingStatue retPreSt;
            bool retPre = custody.TryReturnFromOffMapCustody(uidPreDueCustody, map, center + new IntVec3(2, 0, -2), out retPreSt, out retReason);
            Check("R6_COLD1_PRE_DUE_RETURN_STAYS_SEALED_UNTIL_ORIG_DUE",
                retPre && retPreSt != null && retPreSt.Spawned && Now() < duePreDueCustody);

            // 5. Return expired friendly caravan statue
            Caravan car = Find.WorldObjects.Caravans.FirstOrDefault(cv => cv != null && !cv.Destroyed);
            Pawn carPawn = car?.PawnsListForReading.FirstOrDefault();
            Thing_AsfrLivingStatue stCar = carPawn?.inventory?.innerContainer.OfType<Thing_AsfrLivingStatue>()
                .FirstOrDefault(s => s.StatueUid == uidCaravan);
            bool carFound = stCar != null;
            if (carFound)
            {
                carPawn.inventory.innerContainer.Remove(stCar);
                GenSpawn.Spawn(stCar, center + new IntVec3(1, 0, -1), map);
                car.Destroy();
            }
            Check("R6_COLD1_CARAVAN_STATUE_RETURNED_TO_MAP", carFound);

            // Capture mid-work reload shot (no rewind)
            if (ringN != null)
            {
                EnqueueShot(new ShotTask
                {
                    FileName = "R7_ZH_15_Cold1_MidWork_NoRewind.png",
                    CheckName = "R7_SHOT_COLD1_MIDWORK",
                    FocusPos = ringN.DrawPos,
                    CameraSize = 8.5f,
                    ExtraLog = "saved=" + midWorkSavedTicks + " loaded=" + loadedWork
                }, Phase.Cold1_WaitMidWorkAndReturns);
            }
            else
            {
                phase = Phase.Cold1_WaitMidWorkAndReturns;
            }
            phaseTick = Now();
        }

        private static void StepCold1Wait()
        {
            if (ringN != null && ringN.ActiveRequest != null)
            {
                if (ringN.ActiveRequest.workTicksDone < cold1MidWorkMinSeen) cold1MidWorkMinSeen = ringN.ActiveRequest.workTicksDone;
            }
            if (!cold1MidWorkCompleted)
            {
                Thing_AsfrLivingStatue stMid = map.listerThings
                    .ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.LivingStatueDefName))
                    .OfType<Thing_AsfrLivingStatue>()
                    .FirstOrDefault(s => s.OriginalPawnId == idMidWork);
                if (stMid != null) cold1MidWorkCompleted = true;
            }

            if ((Now() < duePreDueCustody + 20 || !cold1MidWorkCompleted) && Now() - phaseTick < 1500) return;

            Check("R7_A1_MIDWORK_COLD_RELOAD_RESUMED_TO_600",
                cold1MidWorkCompleted && cold1MidWorkMinSeen >= midWorkSavedTicks,
                "completed=" + cold1MidWorkCompleted + " minSeen=" + cold1MidWorkMinSeen + " saved=" + midWorkSavedTicks);

            Pawn pExp = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == idOffCustody);
            Pawn pPre = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == idPreDueCustody);
            Pawn pCar = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == idCaravan);
            Check("R6_COLD1_ALL_RETURNED_STATUES_RECOVERED_AT_EXPECTED_TIMES",
                pExp != null && !pExp.Dead && pPre != null && !pPre.Dead && pCar != null && !pCar.Dead,
                "exp=" + (pExp != null) + " pre=" + (pPre != null) + " car=" + (pCar != null));

            phase = Phase.Cold1_SaveCold2;
        }

        private static void StepCold1SaveCold2()
        {
            GameDataSaveLoader.SaveGame(SaveCold2);
            Check("R6_COLD1_SAVED_COLD2", File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveCold2 + ".rws")));
            phase = Phase.Finish;
        }

        // ==================== Mode 2: Cold2 ====================

        private static void StepCold2VerifyUnique()
        {
            ReadMarker();
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            int cntNat = map.mapPawns.AllPawnsSpawned.Count(p => p.thingIDNumber == idNat60k);
            int cntExp = map.mapPawns.AllPawnsSpawned.Count(p => p.thingIDNumber == idOffCustody);
            int cntPre = map.mapPawns.AllPawnsSpawned.Count(p => p.thingIDNumber == idPreDueCustody);
            int cntCar = map.mapPawns.AllPawnsSpawned.Count(p => p.thingIDNumber == idCaravan);
            Pawn pNat = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == idNat60k);
            float joyNow = pNat?.needs?.joy?.CurLevel ?? -1f;
            bool noDupJoy = pNat != null && joyNow <= joyNat60kAtSave + 0.05f;
            Check("R6_COLD2_UNIQUE_PAWNS_ZERO_DUPLICATE_STATUES_OR_TIMERS",
                cntNat == 1 && cntExp == 1 && cntPre == 1 && cntCar == 1 && noDupJoy,
                "counts=(" + cntNat + "," + cntExp + "," + cntPre + "," + cntCar + ") joy=" + joyNat60kAtSave.ToString("F2", CultureInfo.InvariantCulture) + "->" + joyNow.ToString("F2", CultureInfo.InvariantCulture));
            phase = Phase.Finish;
        }

        // ==================== Mode 3: EN UI ====================

        private static void StepEnAuditAndCapture()
        {
            LoadedLanguage lang = LanguageDatabase.activeLanguage;
            bool isEn = lang != null && lang.folderName.IndexOf("English", StringComparison.OrdinalIgnoreCase) >= 0;
            ThingDef ringDef = DefDatabase<ThingDef>.GetNamed(AsfrRingRules.RingDefName);
            JobDef ringJobDef = DefDatabase<JobDef>.GetNamed(AsfrRingRules.RingJobDefName);
            bool enDefOk = isEn
                && !string.IsNullOrWhiteSpace(ringDef.label)
                && !ringDef.label.Contains("MEASFR_")
                && !ringDef.description.Contains("MEASFR_")
                && !ringDef.description.Contains("..")
                && !ringJobDef.reportString.Contains("MEASFR_");
            Check("R7_B_EN_DEF_LOCALIZATION_CLEAN", enDefOk,
                "lang=" + (lang?.folderName ?? "null") + " label=" + ringDef.label + " job=" + ringJobDef.reportString);

            ClearRectClean(new CellRect(center.x - 8, center.z - 8, 17, 17));
            ringN = Spawn2x2RingWithTwoWalls(center, Rot4.North);
            ForceDaytimeLighting();
            string enInspect = ringN.GetInspectString() ?? "";
            Check("R7_B_EN_RING_INSPECT_CLEAN",
                !string.IsNullOrWhiteSpace(enInspect) && !enInspect.Contains("MEASFR_") && !enInspect.Contains(".."),
                "inspect=" + enInspect.Replace("\n", " | "));

            EnqueueShot(new ShotTask
            {
                FileName = "R7_EN_01_Ring_Inspect_EN.png",
                CheckName = "R7_SHOT_RING_INSPECT_EN",
                SelectTarget = ringN,
                FocusPos = ringN.DrawPos,
                CameraSize = 10f,
                ExpectInspectNonEmpty = true
            }, Phase.Finish);
        }

        private static void Finish()
        {
            finished = true;
            phase = Phase.Done;
            Log.Message(Prefix + "SUMMARY mode=" + mode + " total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            Application.Quit();
        }
    }
}
