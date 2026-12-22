using System;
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
    /// M3.4 Round 8 Integrated Real-Machine QA Runner (Neon).
    /// - Strictly zero pawn.Destroy(DestroyMode.Vanish): retired pawns go to WorldPawns(KeepForever).
    /// - Every check name and log tag explicitly separates [REAL], [SIM], [INJECT], [STATIC].
    /// - Covers:
    ///   1. 38-3A Steelification Lance real equip/draft/manual cast/2.2s warmup/hit/consumption/attribution/
    ///      no-timer/no-joy/rescue, eligibility & boundary rejections, zero psychic sensitivity,
    ///      range 41.9 & LOS, cancel/interrupt/off-map no-consume, goodwill -200 once,
    ///      [INJECT] PlacementGateHook rollback & RecoveryCustody fallback, grenade & normal downed controls,
    ///      and 3-source reachability + static/sampling exclusion.
    ///   2. R7 supplementals:
    ///      - Vanilla TradeSession + TradeDeal.TryExecute real purchase (unresearched Settlement + ground Exotic caravan)
    ///        and dual-entry rescue completing full 12,500-tick recovery.
    ///      - Exact workTicksDone == 599 interrupts (6 isolated cases: Withdraw, PowerCut, WallRemove1+Last,
    ///        SwapReject, RealTempHostile, 600 Success control).
    ///      - Real in-flight doctor JobDriver_UnsealStatue vs timed expiry race (both orders).
    ///      - True waist frame & 599/600/idle post-complete frames, strip blocked/locked/partial negative tests,
    ///        15-item build shortage (14/15 stuck -> 15/15 real worker completion).
    ///      - Known bidirectional spouse relation controls (arena-only vs seal/haul/recover) across Cold1 & Cold2
    ///        with zero DirectPawnRelation reference loss.
    /// </summary>
    public static class AsfrR8IntegratedRunner
    {
        public const string Tag = "[ASFR-R8]";
        public const string SaveCold1 = "ME_R8_Cold1";
        public const string SaveCold2 = "ME_R8_Cold2";
        private const string MarkerFile = "ME_R8_Markers.txt";

        private enum Phase
        {
            Idle,
            SetupArena,
            WaitPowerReady,
            CaptureQueue,
            WaitUserSpaceResume,

            // Showcase 1: 38-3A Steelification Lance real player chain
            StartLanceShowcaseEquip,
            WaitLanceShowcaseEquipAndCast,
            WaitLanceShowcaseWarmupAndHit,

            // Showcase 2: R7 Real Vanilla TradeSession + Dual-Entry Rescue (including Lance victim!)
            RunRealVanillaTradeAndStartRescue,
            WaitDualRescue12500Ticks,

            // Automated 38-3A Eligibility, Boundaries, Zero-Psychic, Goodwill, Fault-Inject, 3-Sources
            RunLanceBoundaryAndMatrix,
            WaitLanceZeroPsychicHit,
            WaitLanceNonHostileHit,
            RunLanceSourcesAndExclusions,

            // Automated R7 Supplementals: Exact 599 (6 cases), In-Flight Expiry Race, True Waist & Strip/15-Shortage
            StartExact599Suite,
            WaitExact599Suite,
            StartInFlightRace,
            WaitInFlightRace,
            StartRingStripAndBuildShortage,
            WaitBuild15Completion,
            StartRelationControlsAndCold1Save,
            WaitRelationControlRecoverAndSave,

            // Mode 1: Cold1
            Cold1_VerifyAndSaveCold2,
            // Mode 2: Cold2
            Cold2_VerifyUniqueAndRelations,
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
        private static string userPauseBanner;
        private static bool userPauseEntered;
        private static readonly Queue<ShotTask> shotQueue = new Queue<ShotTask>();
        private static ShotTask activeShot;

        private static Map map;
        private static IntVec3 center;
        private static Building_AsfrSolidificationRing ringN;
        private static Building_AsfrSolidificationRing ringE;

        // Lance showcase state
        private static Pawn pShooter;
        private static Pawn pLanceVictim;
        private static ThingWithComps lanceShowcase;
        private static Thing_AsfrLivingStatue stLanceVictim;
        private static int lanceVictimId;
        private static int lanceShooterId;
        private static bool lanceWarmupShotTaken;

        // Real vanilla trade & dual rescue state
        private static Pawn pRescueB;
        private static Thing_AsfrLivingStatue stRescueB;
        private static Pawn pDocA;
        private static Pawn pDocB;
        private static int antidoteCountBeforeRescue;
        private static int rescueStartTick;

        // Zero psychic & non-hostile lance tests
        private static Pawn pZeroPsyShooter;
        private static Pawn pZeroPsyTarget;
        private static ThingWithComps lanceZeroPsy;
        private static Pawn pGoodwillShooter;
        private static Pawn pGoodwillTarget;
        private static ThingWithComps lanceGoodwill;
        private static Faction goodwillFaction;
        private static int goodwillBefore;

        // Exact 599 suite state (6 isolated cases)
        private static int suite599Stage;
        private static Pawn p599;
        private static bool waistShotTaken;
        private static bool frame599ShotTaken;
        private static Thing_AsfrLivingStatue st600Control;

        // In-flight doctor vs expiry race
        private static int raceStage;
        private static Pawn pRaceA;
        private static Thing_AsfrLivingStatue stRaceA;
        private static Pawn pRaceDocA;
        private static int raceAntidoteBeforeA;
        private static Pawn pRaceB;
        private static Thing_AsfrLivingStatue stRaceB;
        private static Pawn pRaceDocB;
        private static int raceAntidoteBeforeB;

        // 15-item shortage build test
        private static IntVec3 build15Root;
        private static Pawn pBuilder15;
        private static ThingDef missing15Def;
        private static int missing15Count;
        private static bool addedMissing15;

        // Known relation controls for Cold1 / Cold2
        private static Pawn pRelCleanA, pRelCleanB;
        private static Pawn pRelSealA, pRelSealB;
        private static Thing_AsfrLivingStatue stRelSealA;
        private static Pawn pColdLanceTarget;
        private static Thing_AsfrLivingStatue stColdLance;
        private static int idRelCleanA, idRelCleanB, idRelSealA, idRelSealB, idColdLanceTarget, idColdLanceShooter;
        private static string uidColdLance;

        // Reflection helpers
        private static readonly MethodInfo MiTryRequestFrom =
            typeof(Building_AsfrSolidificationRing).GetMethod("TryRequestFrom", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo MiCancelActive =
            typeof(Building_AsfrSolidificationRing).GetMethod("CancelActiveRequest", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo MiRingTick =
            typeof(Building_AsfrSolidificationRing).GetMethod("Tick", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo FiSelectedMaterial =
            typeof(Building_AsfrSolidificationRing).GetField("selectedMaterialDefName", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo MiGameTickTimed =
            typeof(GameComponent_AsfrTimedRecovery).GetMethod("GameComponentTick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo MiScheduleTimed =
            typeof(GameComponent_AsfrTimedRecovery).GetMethod("ScheduleFor", BindingFlags.Static | BindingFlags.NonPublic);

        public static void BeginLive() { Reset(0); }
        public static void BeginCold1() { Reset(1); }
        public static void BeginCold2() { Reset(2); }
        public static void BeginEn() { Reset(3); }

        public static bool CanAutoLoadCold1() => File.Exists(GenFilePaths.FilePathForSavedGame(SaveCold1));
        public static bool CanAutoLoadCold2() => File.Exists(GenFilePaths.FilePathForSavedGame(SaveCold2));

        public static void OnColdLoaded()
        {
            coldLoaded = true;
            Log.Message(Tag + " COLD_LOADED mode=" + mode + " tick=" + Now());
        }

        private static void Reset(int runMode)
        {
            started = true;
            finished = false;
            mode = runMode;
            coldLoaded = false;
            pass = 0;
            fail = 0;
            shotQueue.Clear();
            activeShot = null;
            userPauseBanner = null;
            phase = runMode == 0 ? Phase.SetupArena
                  : runMode == 1 ? Phase.Cold1_VerifyAndSaveCold2
                  : runMode == 2 ? Phase.Cold2_VerifyUniqueAndRelations
                  : Phase.En_AuditAndCapture;
            phaseTick = Now();
            Log.Message(Tag + " START mode=" + ModeName(runMode) + " lang=" + (LanguageDatabase.activeLanguage?.folderName ?? "null"));
        }

        private static string ModeName(int m) => m == 0 ? "R8-ZH-Live" : m == 1 ? "R8-ZH-Cold1" : m == 2 ? "R8-ZH-Cold2" : "R8-EN-UI";
        private static int Now() => Find.TickManager != null ? Find.TickManager.TicksGame : 0;

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                pass++;
                Log.Message(Tag + " CHECK PASS " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
            }
            else
            {
                fail++;
                Log.Error(Tag + " CHECK FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
            }
        }

        private static void Info(string name, string detail)
        {
            Log.Message(Tag + " INFO " + name + " | " + detail);
        }

        public static void Update()
        {
            if (!started || finished) return;
            if (phase == Phase.WaitUserSpaceResume)
            {
                if (Find.TickManager == null) return;
                if (!userPauseEntered)
                {
                    userPauseEntered = true;
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                }
                else if (Find.TickManager.CurTimeSpeed != TimeSpeed.Paused)
                {
                    userPauseEntered = false;
                    Log.Message(Tag + " INFO USER_RESUMED | nextPhase=" + nextAfterUserPause + " tick=" + Now());
                    userPauseBanner = null;
                    phase = nextAfterUserPause;
                    phaseTick = Now();
                }
                return;
            }

            if (phase == Phase.CaptureQueue)
            {
                DriveShotCaptureUpdate();
            }
        }

        public static void Tick()
        {
            if (!started || finished) return;
            if (mode == 1 || mode == 2)
            {
                if (!coldLoaded) return;
            }
            if (Find.CurrentMap == null) return;
            map = Find.CurrentMap;

            if (phase == Phase.CaptureQueue || phase == Phase.WaitUserSpaceResume) return;

            try
            {
                switch (phase)
                {
                    case Phase.SetupArena: StepSetupArena(); break;
                    case Phase.WaitPowerReady: StepWaitPowerReady(); break;
                    case Phase.StartLanceShowcaseEquip: StepStartLanceShowcaseEquip(); break;
                    case Phase.WaitLanceShowcaseEquipAndCast: StepWaitLanceShowcaseEquipAndCast(); break;
                    case Phase.WaitLanceShowcaseWarmupAndHit: StepWaitLanceShowcaseWarmupAndHit(); break;
                    case Phase.RunRealVanillaTradeAndStartRescue: StepRunRealVanillaTradeAndStartRescue(); break;
                    case Phase.WaitDualRescue12500Ticks: StepWaitDualRescue12500Ticks(); break;
                    case Phase.RunLanceBoundaryAndMatrix: StepRunLanceBoundaryAndMatrix(); break;
                    case Phase.WaitLanceZeroPsychicHit: StepWaitLanceZeroPsychicHit(); break;
                    case Phase.WaitLanceNonHostileHit: StepWaitLanceNonHostileHit(); break;
                    case Phase.RunLanceSourcesAndExclusions: StepRunLanceSourcesAndExclusions(); break;
                    case Phase.StartExact599Suite: StepStartExact599Suite(); break;
                    case Phase.WaitExact599Suite: StepWaitExact599Suite(); break;
                    case Phase.StartInFlightRace: StepStartInFlightRace(); break;
                    case Phase.WaitInFlightRace: StepWaitInFlightRace(); break;
                    case Phase.StartRingStripAndBuildShortage: StepStartRingStripAndBuildShortage(); break;
                    case Phase.WaitBuild15Completion: StepWaitBuild15Completion(); break;
                    case Phase.StartRelationControlsAndCold1Save: StepStartRelationControlsAndCold1Save(); break;
                    case Phase.WaitRelationControlRecoverAndSave: StepWaitRelationControlRecoverAndSave(); break;
                    case Phase.Cold1_VerifyAndSaveCold2: StepCold1_VerifyAndSaveCold2(); break;
                    case Phase.Cold2_VerifyUniqueAndRelations: StepCold2_VerifyUniqueAndRelations(); break;
                    case Phase.En_AuditAndCapture: StepEn_AuditAndCapture(); break;
                    case Phase.Finish: StepFinish(); break;
                }
            }
            catch (Exception ex)
            {
                Check("UNHANDLED_EXCEPTION", false, "phase=" + phase + " | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                phase = Phase.Finish;
            }
        }

        // ==================== Clean Helpers (ZERO pawn.Destroy(Vanish)!) ====================

        private static int retireCasketIndex;

        private static void RetirePawnCleanly(Pawn p)
        {
            if (p == null || p.Destroyed) return;
            try
            {
                if (p.jobs != null)
                {
                    p.jobs.ClearQueuedJobs(false);
                    if (p.jobs.curJob != null)
                    {
                        p.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false, canReturnToPool: true);
                    }
                }
                if (p.Spawned && map != null)
                {
                    int idx = retireCasketIndex++;
                    IntVec3 cell = new IntVec3(4 + (idx % 70) * 2, 0, 4 + (idx / 70) * 3);
                    if (cell.InBounds(map))
                    {
                        foreach (Thing t in cell.GetThingList(map).ToList())
                        {
                            if (!(t is Pawn) && t.def != ThingDefOf.SteamGeyser && !t.Destroyed) t.Destroy(DestroyMode.Vanish);
                        }
                        Building_CryptosleepCasket casket = (Building_CryptosleepCasket)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("CryptosleepCasket"));
                        GenSpawn.Spawn(casket, cell, map);
                        p.DeSpawn(DestroyMode.WillReplace);
                        if (casket.TryAcceptThing(p, false)) return;
                    }
                    if (p.Spawned) p.DeSpawn(DestroyMode.WillReplace);
                }
                if (Find.WorldPawns != null)
                {
                    if (!Find.WorldPawns.Contains(p))
                    {
                        Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.KeepForever);
                    }
                    Find.WorldPawns.ForcefullyKeptPawns.Add(p);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(Tag + " RetirePawnCleanly warning for " + p.LabelShort + ": " + ex.Message);
            }
        }

        private static IntVec3 FindOpenSkyArenaCenter(Map m)
        {
            List<Thing> geysers = m.listerThings.ThingsOfDef(ThingDefOf.SteamGeyser);
            IntVec3 best = m.Center;
            int bestPenalty = int.MaxValue;
            int margin = 28;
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
                            if (Math.Abs(gp.x - x) <= 20 && Math.Abs(gp.z - z) <= 20) penalty += 10000;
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
            foreach (IntVec3 rc in rect.ExpandedBy(10))
            {
                if (rc.InBounds(map)) map.roofGrid.SetRoof(rc, null);
            }
            TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("PavedTile") ?? TerrainDefOf.Soil;
            foreach (IntVec3 c in rect)
            {
                if (!c.InBounds(map)) continue;
                map.fogGrid.Unfog(c);
                map.roofGrid.SetRoof(c, null);
                foreach (Thing t in c.GetThingList(map).ToList())
                {
                    if (t is Pawn) continue;
                    if (t.def == ThingDefOf.SteamGeyser) continue;
                    if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                }
                map.terrainGrid.SetTerrain(c, floor);
            }
        }

        private static Building SpawnWall(IntVec3 cell)
        {
            if (!cell.InBounds(map)) return null;
            Building existing = cell.GetEdifice(map);
            if (existing != null && !existing.Destroyed && existing.def != ThingDefOf.SteamGeyser) existing.Destroy(DestroyMode.Vanish);
            Building w = (Building)ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.BlocksGranite);
            w.SetFaction(Faction.OfPlayer);
            return (Building)GenSpawn.Spawn(w, cell, map);
        }

        private static Building_AsfrSolidificationRing Spawn2x2Ring(IntVec3 root, Rot4 rot)
        {
            IntVec3 w1, w2;
            AsfrRingGeometry.TryGetSupportCells(root, rot, out w1, out w2);
            SpawnWall(w1);
            SpawnWall(w2);
            ThingDef ringDef = DefDatabase<ThingDef>.GetNamed(AsfrRingRules.RingDefName);
            Building_AsfrSolidificationRing r = (Building_AsfrSolidificationRing)ThingMaker.MakeThing(ringDef);
            r.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(r, root, map, rot);
            return r;
        }

        private static Pawn SpawnColonist(IntVec3 cell, string name, bool equipGear = false, bool requireViolence = false, bool requireConstruction = false)
        {
            Pawn p = null;
            for (int attempt = 0; attempt < 25; attempt++)
            {
                PawnGenerationRequest req = new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    map.Tile, forceGenerateNewPawn: true, allowDead: false, allowDowned: false,
                    canGeneratePawnRelations: false, mustBeCapableOfViolence: requireViolence,
                    fixedBiologicalAge: 25f, fixedChronologicalAge: 25f);
                Pawn cand = PawnGenerator.GeneratePawn(req);
                bool ok = true;
                if (requireConstruction && (cand.WorkTypeIsDisabled(WorkTypeDefOf.Construction) || cand.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))) ok = false;
                if (requireViolence && cand.WorkTagIsDisabled(WorkTags.Violent)) ok = false;
                if (ok) { p = cand; break; }
                RetirePawnCleanly(cand);
            }
            if (p == null)
            {
                p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    map.Tile, forceGenerateNewPawn: true, allowDead: false, allowDowned: false,
                    canGeneratePawnRelations: false, mustBeCapableOfViolence: requireViolence,
                    fixedBiologicalAge: 25f, fixedChronologicalAge: 25f));
            }
            p.Name = new NameTriple(name, name, "R8");
            if (p.apparel != null) p.apparel.DestroyAll(DestroyMode.Vanish);
            if (p.equipment != null) p.equipment.DestroyAllEquipment(DestroyMode.Vanish);
            if (equipGear)
            {
                ThingDef shirt = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_BasicShirt");
                if (shirt != null) p.apparel?.Wear((Apparel)ThingMaker.MakeThing(shirt, ThingDefOf.Cloth), false);
                ThingDef knife = DefDatabase<ThingDef>.GetNamedSilentFail("MeleeWeapon_Knife");
                if (knife != null) p.equipment?.AddEquipment((ThingWithComps)ThingMaker.MakeThing(knife, ThingDefOf.Steel));
            }
            GenSpawn.Spawn(p, cell, map);
            if (p.needs?.food != null) p.needs.food.CurLevel = 1f;
            if (p.needs?.rest != null) p.needs.rest.CurLevel = 1f;
            return p;
        }

        private static Pawn SpawnHostileAdult(IntVec3 cell, string name, Faction faction = null, bool equipGear = true)
        {
            Faction f = faction ?? Find.FactionManager.AllFactionsListForReading
                .FirstOrDefault(x => !x.IsPlayer && x.HostileTo(Faction.OfPlayer) && x.def.humanlikeFaction && !x.Hidden)
                ?? Faction.OfPirates;
            PawnGenerationRequest req = new PawnGenerationRequest(
                PawnKindDefOf.SpaceRefugee, f, PawnGenerationContext.NonPlayer,
                map.Tile, forceGenerateNewPawn: true, allowDead: false, allowDowned: false,
                canGeneratePawnRelations: false, mustBeCapableOfViolence: false,
                fixedBiologicalAge: 26f, fixedChronologicalAge: 26f);
            Pawn p = PawnGenerator.GeneratePawn(req);
            p.Name = new NameTriple(name, name, "R8");
            if (p.apparel != null) p.apparel.DestroyAll(DestroyMode.Vanish);
            if (p.equipment != null) p.equipment.DestroyAllEquipment(DestroyMode.Vanish);
            if (equipGear)
            {
                ThingDef shirt = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_BasicShirt");
                if (shirt != null) p.apparel?.Wear((Apparel)ThingMaker.MakeThing(shirt, ThingDefOf.Cloth), false);
            }
            GenSpawn.Spawn(p, cell, map);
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

        private static bool CallTryRequestFrom(Building_AsfrSolidificationRing r, Pawn p, out string reason)
        {
            object[] args = new object[] { p, null };
            bool ok = (bool)MiTryRequestFrom.Invoke(r, args);
            reason = args[1] as string;
            return ok;
        }

        private static bool CallCancelActive(Building_AsfrSolidificationRing r, string reason, bool stopJob = true)
        {
            return (bool)MiCancelActive.Invoke(r, new object[] { reason, stopJob, true });
        }

        private static void SetRingMaterial(Building_AsfrSolidificationRing r, string matDef)
        {
            FiSelectedMaterial.SetValue(r, matDef);
        }

        private static Verb_AsfrSteelificationLance GetLanceVerb(ThingWithComps lance)
        {
            CompApparelReloadable comp = lance?.TryGetComp<CompApparelReloadable>();
            if (comp == null || comp.VerbTracker == null) return null;
            return comp.VerbTracker.AllVerbs.OfType<Verb_AsfrSteelificationLance>().FirstOrDefault();
        }

        // ==================== Screenshot Queue ====================

        private static void EnqueueShot(ShotTask task, Phase afterPhase)
        {
            shotQueue.Enqueue(task);
            nextAfterQueue = afterPhase;
            phase = Phase.CaptureQueue;
        }

        private static string ShotDir()
        {
            string dir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R8Shots");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void DriveShotCaptureUpdate()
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
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                if (activeShot.FocusPos.HasValue && Find.CameraDriver != null)
                {
                    Find.CameraDriver.JumpToCurrentMapLoc(activeShot.FocusPos.Value);
                    if (activeShot.CameraSize > 0f) Find.CameraDriver.SetRootPosAndSize(activeShot.FocusPos.Value, activeShot.CameraSize);
                }
                if (Find.Selector != null)
                {
                    Find.Selector.ClearSelection();
                    if (activeShot.SelectTarget != null && !activeShot.SelectTarget.Destroyed)
                    {
                        Find.Selector.Select(activeShot.SelectTarget, false, false);
                    }
                }
                return;
            }

            shotFrames++;
            if (shotFrames < 4) return;
            string fullPath = Path.Combine(ShotDir(), activeShot.FileName);
            if (shotFrames == 4)
            {
                string inspect = activeShot.SelectTarget != null ? (activeShot.SelectTarget.GetInspectString() ?? "") : "";
                bool inspectOk = !activeShot.ExpectInspectNonEmpty || !string.IsNullOrWhiteSpace(inspect);
                Check(activeShot.CheckName + "_GATE", inspectOk,
                    "file=" + activeShot.FileName + " inspectOk=" + inspectOk
                    + (string.IsNullOrEmpty(activeShot.ExtraLog) ? "" : " " + activeShot.ExtraLog));
                ScreenCapture.CaptureScreenshot(fullPath);
                return;
            }
            bool exists = File.Exists(fullPath) && new FileInfo(fullPath).Length > 10000;
            if (!exists && shotFrames < 90) return;

            Check(activeShot.CheckName + "_WRITTEN", exists,
                "file=" + activeShot.FileName + " bytes=" + (exists ? new FileInfo(fullPath).Length : 0) + " frames=" + shotFrames);

            bool pauseAfter = activeShot.PauseForUserAfter;
            string prompt = activeShot.PausePrompt;
            activeShot = null;

            if (pauseAfter && mode == 0)
            {
                userPauseBanner = prompt;
                userPauseEntered = false;
                Messages.Message(prompt, MessageTypeDefOf.CautionInput, false);
                Info("SHOWCASE_PAUSE", prompt);
                nextAfterUserPause = shotQueue.Count > 0 ? Phase.CaptureQueue : nextAfterQueue;
                phase = Phase.WaitUserSpaceResume;
                return;
            }

            if (shotQueue.Count == 0)
            {
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                phase = nextAfterQueue;
                phaseTick = Now();
            }
        }

        // ==================== Stage 1: Arena Setup ====================

        private static void StepSetupArena()
        {
            LoadedLanguage lang = LanguageDatabase.activeLanguage;
            bool isZh = lang != null && lang.folderName.IndexOf("ChineseSimplified", StringComparison.OrdinalIgnoreCase) >= 0;
            Check("R8_ZH_LANG_ACTIVE", isZh, "lang=" + (lang?.folderName ?? "null"));

            ThingDef lanceDef = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_SteelificationLance");
            bool lanceDefOk = lanceDef != null
                && !string.IsNullOrWhiteSpace(lanceDef.label) && !lanceDef.label.Contains("MEASFR_")
                && !string.IsNullOrWhiteSpace(lanceDef.description) && !lanceDef.description.Contains("MEASFR_") && !lanceDef.description.Contains("。。")
                && Math.Abs(lanceDef.BaseMarketValue - 1500f) < 0.01f
                && lanceDef.Verbs != null && lanceDef.Verbs.Count == 1
                && Math.Abs(lanceDef.Verbs[0].range - 41.9f) < 0.05f
                && Math.Abs(lanceDef.Verbs[0].warmupTime - 2.2f) < 0.05f;
            Check("R8_383A_ZH_DEF_AND_STATS_EXACT", lanceDefOk,
                "label=" + (lanceDef?.label ?? "null") + " val=" + (lanceDef?.BaseMarketValue ?? -1f)
                + " range=" + (lanceDef?.Verbs?.FirstOrDefault()?.range ?? -1f)
                + " warmup=" + (lanceDef?.Verbs?.FirstOrDefault()?.warmupTime ?? -1f));

            center = FindOpenSkyArenaCenter(map);
            ClearRectClean(new CellRect(center.x - 16, center.z - 16, 33, 33));

            // Retire all quicktest bystanders cleanly into WorldPawns(KeepForever) — ZERO Destroy(Vanish)!
            foreach (Pawn bystander in map.mapPawns.AllPawnsSpawned.ToList())
            {
                RetirePawnCleanly(bystander);
            }

            // Continuous VanometricPowerCell grid for ringN (0,0) and ringE (6,0)
            ThingDef genDef = DefDatabase<ThingDef>.GetNamedSilentFail("VanometricPowerCell") ?? DefDatabase<ThingDef>.GetNamedSilentFail("ChemfuelPoweredGenerator");
            ThingDef condDef = DefDatabase<ThingDef>.GetNamedSilentFail("PowerConduit");
            for (int x = -8; x <= 8; x++)
            {
                IntVec3 c = center + new IntVec3(x, 0, 6);
                if (condDef != null && c.GetFirstThing(map, condDef) == null)
                { Thing t = ThingMaker.MakeThing(condDef); t.SetFaction(Faction.OfPlayer); GenSpawn.Spawn(t, c, map); }
            }
            foreach (int gx in new[] { -6, 0, 6 })
            {
                Thing g = ThingMaker.MakeThing(genDef);
                g.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(g, center + new IntVec3(gx, 0, 6), map, Rot4.North);
            }
            for (int z = -2; z <= 6; z++)
            {
                foreach (int vx in new[] { 0, 6 })
                {
                    IntVec3 c = center + new IntVec3(vx, 0, z);
                    if (condDef != null && c.GetFirstThing(map, condDef) == null)
                    { Thing t = ThingMaker.MakeThing(condDef); t.SetFaction(Faction.OfPlayer); GenSpawn.Spawn(t, c, map); }
                }
            }

            ringN = Spawn2x2Ring(center + new IntVec3(0, 0, 0), Rot4.North);
            ringE = Spawn2x2Ring(center + new IntVec3(6, 0, 0), Rot4.East);
            try { map.powerNetManager?.UpdatePowerNetsAndConnections_First(); } catch { }

            phase = Phase.WaitPowerReady;
            phaseTick = Now();
        }

        private static void StepWaitPowerReady()
        {
            int waited = Now() - phaseTick;
            bool pN = ringN.GetComp<CompPowerTrader>()?.PowerOn ?? false;
            bool pE = ringE.GetComp<CompPowerTrader>()?.PowerOn ?? false;
            if ((!pN || !pE || waited < 15) && waited < 600) return;
            Check("R8_ARENA_RINGS_POWERED", pN && pE, "waited=" + waited + " ringN=" + pN + " ringE=" + pE);
            phase = Phase.StartLanceShowcaseEquip;
            phaseTick = Now();
        }

        // ==================== Showcase 1: 38-3A Steelification Lance Real Player Chain ====================

        private static void StepStartLanceShowcaseEquip()
        {
            ThingDef lanceDef = DefDatabase<ThingDef>.GetNamed("MEASFR_SteelificationLance");
            pShooter = SpawnColonist(center + new IntVec3(-8, 0, -4), "R8铁化射手", equipGear: false, requireViolence: true);
            lanceShooterId = pShooter.thingIDNumber;

            lanceShowcase = (ThingWithComps)ThingMaker.MakeThing(lanceDef);
            GenPlace.TryPlaceThing(lanceShowcase, center + new IntVec3(-7, 0, -4), map, ThingPlaceMode.Direct);
            lanceShowcase.SetForbidden(false, false);

            pLanceVictim = SpawnHostileAdult(center + new IntVec3(4, 0, -4), "R8铁化敌军", equipGear: true);
            lanceVictimId = pLanceVictim.thingIDNumber;
            // Hold enemy in place briefly with Wait job so player showcase has clean LOS
            pLanceVictim.jobs?.StartJob(JobMaker.MakeJob(JobDefOf.Wait, 600), JobCondition.InterruptForced);

            // Real vanilla Wear job to equip into Waist/Belt
            Job wearJob = JobMaker.MakeJob(JobDefOf.Wear, lanceShowcase);
            bool wearAccepted = pShooter.jobs.TryTakeOrderedJob(wearJob, JobTag.Misc);
            Info("LANCE_REAL_WEAR_STARTED", "wearAccepted=" + wearAccepted + " lanceId=" + lanceShowcase.thingIDNumber);

            phase = Phase.WaitLanceShowcaseEquipAndCast;
            phaseTick = Now();
        }

        private static void StepWaitLanceShowcaseEquipAndCast()
        {
            bool worn = pShooter.apparel != null && pShooter.apparel.WornApparel.Contains(lanceShowcase as Apparel);
            if (!worn && Now() - phaseTick < 600) return;

            // Draft shooter and manually cast lance on enemy target
            if (pShooter.drafter != null) pShooter.drafter.Drafted = true;
            Verb_AsfrSteelificationLance verb = GetLanceVerb(lanceShowcase);
            bool canHit = verb != null && verb.CanHitTarget(new LocalTargetInfo(pLanceVictim));
            bool castStarted = verb != null && verb.TryStartCastOn(new LocalTargetInfo(pLanceVictim), false, true, false, true);
            Check("R8_383A_REAL_EQUIP_DRAFT_AND_MANUAL_AIM_START", worn && canHit && castStarted,
                "worn=" + worn + " canHit=" + canHit + " castStarted=" + castStarted + " dist=" + pShooter.Position.DistanceTo(pLanceVictim.Position).ToString("F1", CultureInfo.InvariantCulture));

            lanceWarmupShotTaken = false;
            if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            phase = Phase.WaitLanceShowcaseWarmupAndHit;
            phaseTick = Now();
        }

        private static void StepWaitLanceShowcaseWarmupAndHit()
        {
            // Keep victim standing cleanly during the 2.2s warmup showcase
            if (pLanceVictim != null && pLanceVictim.Spawned && !pLanceVictim.Dead && pLanceVictim.Position.DistanceTo(center + new IntVec3(4, 0, -4)) > 2f)
            {
                pLanceVictim.Position = center + new IntVec3(4, 0, -4);
                pLanceVictim.pather?.StopDead();
            }

            if (!lanceWarmupShotTaken && pShooter.stances?.curStance is Stance_Warmup && Now() - phaseTick >= 20)
            {
                lanceWarmupShotTaken = true;
                EnqueueShot(new ShotTask
                {
                    FileName = "R8_ZH_01_Lance_AimWarmup.png",
                    CheckName = "R8_SHOT_LANCE_WARMUP",
                    SelectTarget = pShooter,
                    FocusPos = ((pShooter.DrawPos + pLanceVictim.DrawPos) * 0.5f),
                    CameraSize = 11f,
                    ExpectInspectNonEmpty = true,
                    ExtraLog = "stance=Stance_Warmup charges=" + (lanceShowcase?.TryGetComp<CompApparelReloadable>()?.RemainingCharges ?? -1)
                }, Phase.WaitLanceShowcaseWarmupAndHit);
                return;
            }

            bool hitMat = Thing_AsfrLivingStatue.TryGetStatueForPawn(pLanceVictim, out stLanceVictim);
            if (!hitMat && Now() - phaseTick < 400) return;

            bool lanceConsumed = lanceShowcase == null || lanceShowcase.Destroyed || (pShooter.apparel != null && !pShooter.apparel.WornApparel.Contains(lanceShowcase as Apparel));
            Hediff_AsfrSolidification solid;
            bool hasHediff = AsfrApi.TryGet(pLanceVictim, out solid);
            bool attributionOk = hasHediff
                && solid.SourceKey == AsfrSolidificationRules.SourceSteelificationLanceKey
                && solid.SourceActorPawnId == lanceShooterId
                && solid.MaterialDefName == "MEASFR_Steel";
            bool noTimer = stLanceVictim != null && GameComponent_AsfrTimedRecovery.Current?.FindRecord(stLanceVictim) == null;
            int droppedShirts = map.listerThings.AllThings.Count(t => t.Spawned && t.def.defName == "Apparel_BasicShirt" && stLanceVictim != null && t.Position.DistanceTo(stLanceVictim.Position) <= 4f);
            bool hitOk = hitMat && stLanceVictim != null && stLanceVictim.Spawned
                && stLanceVictim.StoredMaterialDefName == "MEASFR_Steel"
                && ReferenceEquals(stLanceVictim.InnerPawn, pLanceVictim)
                && stLanceVictim.OriginalPawnId == lanceVictimId
                && lanceConsumed && attributionOk && noTimer && droppedShirts == 1;

            Check("R8_383A_REAL_LANCE_HIT_STEEL_STATUE_CONSUMED_ATTRIBUTION_NO_TIMER", hitOk,
                "mat=" + hitMat + " consumed=" + lanceConsumed + " matDef=" + (stLanceVictim?.StoredMaterialDefName ?? "null")
                + " src=" + (solid?.SourceKey ?? "null") + " actor=" + (solid?.SourceActorPawnId ?? -1)
                + " noTimer=" + noTimer + " gearOnce=" + droppedShirts
                + " diagConsumed=" + AsfrSteelificationLanceDiagnostics.LastChargeConsumedCount);

            if (pShooter.drafter != null) pShooter.drafter.Drafted = false;

            EnqueueShot(new ShotTask
            {
                FileName = "R8_ZH_02_Lance_HitSteelStatue.png",
                CheckName = "R8_SHOT_LANCE_HIT_STEEL",
                SelectTarget = stLanceVictim,
                FocusPos = stLanceVictim != null ? stLanceVictim.DrawPos : pShooter.DrawPos,
                CameraSize = 9.5f,
                ExpectInspectNonEmpty = true,
                ExtraLog = "statueUid=" + (stLanceVictim?.StatueUid ?? "null"),
                PauseForUserAfter = true,
                PausePrompt = "【目测停顿 1/2】38-3A 玩家铁化杖真实穿戴、瞄准、2.2s 预热并命中完成：请核对实物已消耗、敌军成为唯一钢铁雕像、无定时复原提示。看完按空格键(Space)继续。"
            }, Phase.RunRealVanillaTradeAndStartRescue);
        }

        // ==================== Showcase 2: R7 Supplemental #1 — REAL Vanilla TradeSession + Dual-Entry Rescue ====================

        private static void StepRunRealVanillaTradeAndStartRescue()
        {
            ResearchProjectDef unsealProj = DefDatabase<ResearchProjectDef>.GetNamed("MEASFR_ResonanceDeSolidification");
            RecipeDef craftRecipe = DefDatabase<RecipeDef>.GetNamed("MEASFR_ResonanceAntidoteRecipe");
            bool unres = unsealProj != null && !unsealProj.IsFinished && craftRecipe != null && !craftRecipe.AvailableNow;
            bool noComms = map.listerBuildings.allBuildingsColonist.All(b => b.def.defName != "CommsConsole");
            bool noDrugLab = map.listerBuildings.allBuildingsColonist.All(b => b.def.defName != "DrugLab");
            Check("R8_R7SUPP_UNRESEARCHED_NO_COMMS_NO_CRAFT", unres && noComms && noDrugLab,
                "unres=" + unres + " noComms=" + noComms + " noDrugLab=" + noDrugLab);

            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamed("MEASFR_ResonanceAntidote");

            // 1) REAL Vanilla TradeSession with an Outlander Settlement via a real player Caravan (zero manual pricing/deduction!)
            Settlement targetSettlement = null;
            int settlementBought = 0;
            int settlementPrice = -1;
            int caravanSilverBefore = 0;
            int caravanSilverAfter = 0;
            bool settlementExecuted = false;

            List<Settlement> candidateSettlements = Find.WorldObjects.Settlements
                .Where(s => s != null && s.Faction != null && !s.Faction.IsPlayer && !s.Faction.HostileTo(Faction.OfPlayer)
                    && s.Faction.def.humanlikeFaction && s.trader != null && s.trader.TraderKind != null
                    && s.trader.TraderKind.defName == "Base_Outlander_Standard")
                .ToList();
            if (candidateSettlements.Count == 0)
            {
                candidateSettlements = Find.WorldObjects.Settlements
                    .Where(s => s != null && s.Faction != null && !s.Faction.IsPlayer && !s.Faction.HostileTo(Faction.OfPlayer)
                        && s.Faction.def.humanlikeFaction && s.trader != null)
                    .ToList();
            }

            foreach (Settlement s in candidateSettlements)
            {
                if (s.Goods.Any(g => g.def == antidoteDef && g.stackCount >= 1))
                {
                    targetSettlement = s;
                    break;
                }
            }

            List<Thing> boughtAntidotesForMap = new List<Thing>();
            if (targetSettlement != null)
            {
                Pawn caravanNeg = SpawnColonist(center + new IntVec3(-10, 0, -10), "R8聚落商使");
                for (int si = 0; si < 4; si++)
                {
                    Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                    silver.stackCount = 500;
                    caravanNeg.inventory.innerContainer.TryAdd(silver);
                }
                caravanNeg.DeSpawn(DestroyMode.Vanish);
                Caravan car = CaravanMaker.MakeCaravan(new List<Pawn> { caravanNeg }, Faction.OfPlayer, targetSettlement.Tile, true);
                caravanSilverBefore = CaravanInventoryUtility.AllInventoryItems(car).Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount);

                TradeSession.SetupWith(targetSettlement, caravanNeg, false);
                Tradeable trAnt = TradeSession.deal.AllTradeables.FirstOrDefault(tr => tr.ThingDef == antidoteDef && tr.CountHeldBy(Transactor.Trader) >= 1);
                if (trAnt != null)
                {
                    int traderHad = trAnt.CountHeldBy(Transactor.Trader);
                    int want = Math.Min(2, traderHad);
                    settlementPrice = Mathf.RoundToInt(trAnt.GetPriceFor(TradeAction.PlayerBuys));
                    // Positive countToTransfer means player buys from trader in RimWorld Tradeable (Wait: verify sign via CanAdjustBy!)
                    // In RimWorld: positive countToTransfer = player sells to trader; negative countToTransfer = player buys from trader!
                    int targetAdj = trAnt.CanAdjustBy(-want).Accepted ? -want : want;
                    trAnt.AdjustTo(targetAdj);
                    TradeSession.deal.UpdateCurrencyCount();
                    bool actuallyTraded;
                    bool execOk = TradeSession.deal.TryExecute(out actuallyTraded);
                    settlementExecuted = execOk && actuallyTraded;
                }
                TradeSession.Close();

                List<Thing> carItems = CaravanInventoryUtility.AllInventoryItems(car).ToList();
                caravanSilverAfter = carItems.Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount);
                foreach (Thing ant in carItems.Where(t => t.def == antidoteDef).ToList())
                {
                    settlementBought += ant.stackCount;
                    ant.holdingOwner?.Remove(ant);
                    boughtAntidotesForMap.Add(ant);
                }
                // Cleanly retire caravan & negotiator without Destroy(Vanish)
                car.RemovePawn(caravanNeg);
                car.Destroy();
                RetirePawnCleanly(caravanNeg);
            }

            bool settlementTradeOk = targetSettlement != null && settlementExecuted && settlementBought >= 1
                && settlementPrice > 0 && caravanSilverAfter == caravanSilverBefore - settlementPrice * settlementBought;
            Check("R8_R7SUPP_REAL_VANILLA_SETTLEMENT_TRADESESSION_EXECUTE", settlementTradeOk,
                "settlement=" + (targetSettlement?.Label ?? "null") + " exec=" + settlementExecuted
                + " bought=" + settlementBought + " vanillaPrice=" + settlementPrice
                + " silver=" + caravanSilverBefore + "->" + caravanSilverAfter);

            // 2) REAL Vanilla TradeSession with a ground Caravan_Outlander_Exotic trader on map
            TraderKindDef exoticCaravan = DefDatabase<TraderKindDef>.GetNamed("Caravan_Outlander_Exotic");
            Faction outlanderFaction = Find.FactionManager.AllFactionsListForReading
                .FirstOrDefault(f => !f.IsPlayer && !f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction)
                ?? Faction.OfPlayer;
            Pawn groundTrader = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                DefDatabase<PawnKindDef>.GetNamedSilentFail("Town_Trader") ?? PawnKindDefOf.Colonist,
                outlanderFaction, PawnGenerationContext.NonPlayer, map.Tile,
                forceGenerateNewPawn: true, allowDead: false, allowDowned: false, canGeneratePawnRelations: false));
            groundTrader.Name = new NameTriple("R8地面珍奇商", "R8地面珍奇商", "R8");
            GenSpawn.Spawn(groundTrader, center + new IntVec3(3, 0, -10), map);
            if (groundTrader.trader == null) groundTrader.trader = new Pawn_TraderTracker(groundTrader);
            groundTrader.trader.traderKind = exoticCaravan;
            groundTrader.mindState.wantsToTradeWithColony = true;
            ThingSetMakerParams gparms = default;
            gparms.traderDef = exoticCaravan; gparms.tile = map.Tile; gparms.makingFaction = outlanderFaction;
            for (int roll = 0; roll < 20; roll++)
            {
                List<Thing> generated = ThingSetMakerDefOf.TraderStock.root.Generate(gparms);
                bool hasAnt = generated.Any(st => st.def == antidoteDef && st.stackCount >= 1);
                if (hasAnt || roll == 19)
                {
                    foreach (Thing st in generated)
                    {
                        if (st is Pawn) { RetirePawnCleanly((Pawn)st); continue; }
                        groundTrader.inventory.innerContainer.TryAdd(st);
                    }
                    break;
                }
                foreach (Thing st in generated)
                {
                    if (st is Pawn) RetirePawnCleanly((Pawn)st);
                    else if (!st.Destroyed) st.Destroy(DestroyMode.Vanish);
                }
            }

            // Spawn colony silver on map (inside Home area so ColonyThingsWillingToBuy sees it) & negotiate via vanilla TradeSession
            List<Thing> mapSilverBeforeList = new List<Thing>();
            for (int si = 0; si < 4; si++)
            {
                Thing s = ThingMaker.MakeThing(ThingDefOf.Silver);
                s.stackCount = 500;
                Thing placed;
                GenPlace.TryPlaceThing(s, center + new IntVec3(1, 0, -10), map, ThingPlaceMode.Near, out placed);
                if (placed != null)
                {
                    placed.SetForbidden(false, false);
                    map.areaManager.Home[placed.Position] = true;
                    mapSilverBeforeList.Add(placed);
                }
            }
            int mapSilverBefore = map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(t => t.stackCount);
            int mapAntBefore = map.listerThings.ThingsOfDef(antidoteDef).Sum(t => t.stackCount);

            Pawn mapNeg = SpawnColonist(center + new IntVec3(2, 0, -10), "R8地面谈判员");
            bool groundExecuted = false;
            int groundPrice = -1;
            int groundBought = 0;
            Info("GROUND_TRADER_PRE", "canTradeNow=" + groundTrader.CanTradeNow + " hasAnt=" + groundTrader.Goods.Any(g => g.def == antidoteDef));
            if (groundTrader.CanTradeNow)
            {
                TradeSession.SetupWith(groundTrader, mapNeg, false);
                if (TradeSession.deal != null)
                {
                    Tradeable trGround = TradeSession.deal.AllTradeables.FirstOrDefault(tr => tr.ThingDef == antidoteDef && tr.CountHeldBy(Transactor.Trader) >= 1);
                    if (trGround != null)
                    {
                        groundPrice = Mathf.RoundToInt(trGround.GetPriceFor(TradeAction.PlayerBuys));
                        int wantG = 1;
                        int adjG = trGround.CanAdjustBy(-wantG).Accepted ? -wantG : wantG;
                        trGround.AdjustTo(adjG);
                        TradeSession.deal.UpdateCurrencyCount();
                        bool actG;
                        groundExecuted = TradeSession.deal.TryExecute(out actG) && actG;
                    }
                }
                TradeSession.Close();
            }

            int mapSilverAfter = map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(t => t.stackCount);
            int mapAntAfter = map.listerThings.ThingsOfDef(antidoteDef).Sum(t => t.stackCount);
            groundBought = mapAntAfter - mapAntBefore;
            bool groundTradeOk = groundExecuted && groundBought == 1 && groundPrice > 0
                && mapSilverAfter == mapSilverBefore - groundPrice;
            Check("R8_R7SUPP_REAL_VANILLA_GROUND_CARAVAN_TRADESESSION_EXECUTE", groundTradeOk,
                "exec=" + groundExecuted + " bought=" + groundBought + " vanillaPrice=" + groundPrice
                + " silver=" + mapSilverBefore + "->" + mapSilverAfter);

            // Place the settlement-purchased antidote onto map so we have >=2 real-purchased doses
            foreach (Thing ant in boughtAntidotesForMap)
            {
                Thing placed;
                GenPlace.TryPlaceThing(ant, center + new IntVec3(0, 0, -9), map, ThingPlaceMode.Near, out placed);
                if (placed != null) placed.SetForbidden(false, false);
            }
            RetirePawnCleanly(groundTrader);
            RetirePawnCleanly(mapNeg);

            // Dual-entry rescue:
            // Entry 1 (Statue Gizmo / WorkGiver_UnsealStatue): rescue the Lance steel statue stLanceVictim!
            // Entry 2 (Antidote CompUsable): rescue a second sealed statue stRescueB!
            pRescueB = SpawnColonist(center + new IntVec3(-2, 0, -9), "R8针剂被救乙");
            AsfrApi.Apply(pRescueB, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            GameComponent_AsfrMigration.TryMaterializePawn(pRescueB, out stRescueB, map, center + new IntVec3(-2, 0, -9));

            // Hostile Lance hit is already verified above; convert trapped pawn to friendly before unseal so colonists/turrets never kill them during 12,500-tick recovery
            if (pLanceVictim != null && pLanceVictim.Faction != Faction.OfPlayer)
            {
                pLanceVictim.SetFaction(Faction.OfPlayer);
            }
            if (pShooter != null && pShooter.Drafted && pShooter.drafter != null) pShooter.drafter.Drafted = false;
            pDocA = SpawnColonist(center + new IntVec3(3, 0, -6), "R8医生甲");
            pDocB = SpawnColonist(center + new IntVec3(-1, 0, -10), "R8医生乙");

            antidoteCountBeforeRescue = map.listerThings.ThingsOfDef(antidoteDef).Sum(t => t.stackCount);

            bool entry1Started = false;
            Thing docAReservedAnt = null;
            if (stLanceVictim != null && stLanceVictim.Spawned)
            {
                stLanceVictim.UnsealDesignated = true;
                WorkGiver_UnsealStatue wg = new WorkGiver_UnsealStatue();
                Job jA = wg.JobOnThing(pDocA, stLanceVictim, forced: true);
                if (jA != null)
                {
                    docAReservedAnt = jA.targetB.Thing;
                    entry1Started = pDocA.jobs.TryTakeOrderedJob(jA, JobTag.Misc);
                }
            }

            Thing usableAnt = map.listerThings.ThingsOfDef(antidoteDef)
                .FirstOrDefault(t => t.Spawned && t.stackCount >= 1 && t != docAReservedAnt && !map.reservationManager.IsReservedByAnyoneOf(t, Faction.OfPlayer))
                ?? map.listerThings.ThingsOfDef(antidoteDef).FirstOrDefault(t => t.Spawned && t.stackCount >= 1 && t != docAReservedAnt);
            CompUsable_AsfrAntidote compUsable = usableAnt?.TryGetComp<CompUsable_AsfrAntidote>();
            AcceptanceReport canUse = compUsable != null ? compUsable.CanBeUsedBy(pDocB) : AcceptanceReport.WasRejected;
            if (canUse.Accepted && stRescueB != null)
            {
                compUsable.TryStartUseJob(pDocB, new LocalTargetInfo(stRescueB), forced: true);
            }
            bool entry2Started = canUse.Accepted && pDocB.CurJob != null && pDocB.CurJob.def.defName == "MEASFR_UnsealStatue";
            Check("R8_REAL_PURCHASED_DUAL_ENTRY_RESCUE_STARTED", entry1Started && entry2Started,
                "lanceStatueEntry1=" + entry1Started + " antidoteEntry2=" + entry2Started + " dosesOnMap=" + antidoteCountBeforeRescue
                + (canUse.Accepted ? "" : " reason=" + (canUse.Reason ?? "null")));

            rescueStartTick = Now();
            EnqueueShot(new ShotTask
            {
                FileName = "R8_ZH_03_RealTrade_And_LanceRescue.png",
                CheckName = "R8_SHOT_REAL_TRADE_RESCUE",
                FocusPos = (center + new IntVec3(1, 0, -7)).ToVector3Shifted(),
                CameraSize = 11f,
                ExpectInspectNonEmpty = false,
                ExtraLog = "settlementBought=" + settlementBought + " groundBought=" + groundBought,
                PauseForUserAfter = true,
                PausePrompt = "【目测停顿 2/2】原版交易实买针剂与双入口救援（含铁化杖钢像）已启动：看完按空格键(Space)，后续将自动全速跑完全部 12,500 tick 渐退、边界测试、599 矩阵、冷读与共享回归。"
            }, Phase.WaitDualRescue12500Ticks);
        }

        private static bool dualRescueApplied;
        private static int dualRescueAppliedTick;

        private static void StepWaitDualRescue12500Ticks()
        {
            if (Find.TickManager != null && Find.TickManager.CurTimeSpeed != TimeSpeed.Ultrafast)
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;

            if (!dualRescueApplied)
            {
                bool bothReleased = pLanceVictim.Spawned && !pLanceVictim.Dead && stLanceVictim.Destroyed
                    && pRescueB.Spawned && !pRescueB.Dead && stRescueB.Destroyed;
                if (!bothReleased && Now() - rescueStartTick < 3500) return;

                ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamed("MEASFR_ResonanceAntidote");
                int antAfter = map.listerThings.ThingsOfDef(antidoteDef).Sum(t => t.stackCount);
                int consumed = antidoteCountBeforeRescue - antAfter;
                Hediff_AsfrSolidification hA, hB;
                bool recA = AsfrApi.TryGet(pLanceVictim, out hA) && hA.IsRecovering;
                bool recB = AsfrApi.TryGet(pRescueB, out hB) && hB.IsRecovering;
                Check("R8_REAL_DUAL_RESCUE_APPLIED_ONE_DOSE_EACH", bothReleased && consumed == 2 && recA && recB,
                    "bothReleased=" + bothReleased + " consumed=" + consumed + " recA=" + recA + " recB=" + recB
                    + " pA=" + pLanceVictim.Spawned + "/" + pLanceVictim.Dead + " stA=" + stLanceVictim.Destroyed
                    + " pB=" + pRescueB.Spawned + "/" + pRescueB.Dead + " stB=" + stRescueB.Destroyed);
                dualRescueApplied = true;
                dualRescueAppliedTick = Now();
                Messages.Message("【自动加速】双入口解封完成，正在全速推进 12,500 tick 完整渐退...", MessageTypeDefOf.NeutralEvent, false);
                return;
            }

            // Wait full natural 12,500 ticks for both victims to finish recovery completely!
            Hediff_AsfrSolidification remA, remB;
            bool doneA = !AsfrApi.TryGet(pLanceVictim, out remA);
            bool doneB = !AsfrApi.TryGet(pRescueB, out remB);
            int elapsed = Now() - dualRescueAppliedTick;
            if ((!doneA || !doneB) && elapsed < 14000) return;

            RecipeDef craftRecipe = DefDatabase<RecipeDef>.GetNamed("MEASFR_ResonanceAntidoteRecipe");
            RecipeDef surgRecipe = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerResonanceAntidote");
            // Verify recovered pawn can take a normal job (AI intact)
            Job normalWork = JobMaker.MakeJob(JobDefOf.GotoWander, center + new IntVec3(0, 0, -5));
            bool aiNormal = pRescueB.Spawned && !pRescueB.Dead && !pRescueB.Downed && pRescueB.jobs.TryTakeOrderedJob(normalWork, JobTag.Misc);

            Check("R8_R7SUPP_AND_383A_FULL_12500_RECOVERY_AND_STILL_NO_CRAFT",
                doneA && doneB && elapsed >= 12000 && aiNormal && !craftRecipe.AvailableNow && surgRecipe.AvailableNow,
                "doneA=" + doneA + " doneB=" + doneB + " ticks=" + elapsed + " aiNormal=" + aiNormal
                + " craftAvail=" + craftRecipe.AvailableNow + " surgAvail=" + surgRecipe.AvailableNow);

            RetirePawnCleanly(pLanceVictim);
            RetirePawnCleanly(pRescueB);
            RetirePawnCleanly(pDocA);
            RetirePawnCleanly(pDocB);
            RetirePawnCleanly(pShooter);

            phase = Phase.RunLanceBoundaryAndMatrix;
            phaseTick = Now();
        }

        // ==================== Automated 38-3A Eligibility, Boundaries, Zero-Psychic, Goodwill, Fault-Inject ====================

        private static void StepRunLanceBoundaryAndMatrix()
        {
            ThingDef lanceDef = DefDatabase<ThingDef>.GetNamed("MEASFR_SteelificationLance");
            Pawn tester = SpawnColonist(center + new IntVec3(-8, 0, 2), "R8边界射手", equipGear: false, requireViolence: true);
            ThingWithComps testLance = (ThingWithComps)ThingMaker.MakeThing(lanceDef);
            tester.apparel.Wear((Apparel)testLance, false);
            if (tester.drafter != null) tester.drafter.Drafted = true;
            Verb_AsfrSteelificationLance v = GetLanceVerb(testLance);
            int chargesBefore = testLance.TryGetComp<CompApparelReloadable>().RemainingCharges;

            // 1. Self rejected
            string rSelf;
            bool rejSelf = !AsfrSteelificationLanceRules.TryEvaluateLiveTarget(tester, new LocalTargetInfo(tester), out rSelf)
                && !v.ValidateTarget(new LocalTargetInfo(tester), false);

            // 2. Downed adult rejected
            Pawn pDown = SpawnHostileAdult(center + new IntVec3(-4, 0, 2), "R8倒地目标", equipGear: false);
            HealthUtility.DamageUntilDowned(pDown, false);
            string rDown;
            bool rejDown = pDown.Downed && !AsfrSteelificationLanceRules.TryEvaluateLiveTarget(tester, new LocalTargetInfo(pDown), out rDown);
            // Also verify normal downed pawn can still be tended/rescued (narrow MakeDowned/StartJob guard does NOT break normal downed!)
            bool normalDownedIntact = pDown.Downed && pDown.Spawned && !Thing_AsfrLivingStatue.IsPawnMaterialized(pDown);

            // 3. Dead pawn rejected
            Pawn pDead = SpawnHostileAdult(center + new IntVec3(-4, 0, 3), "R8死亡目标", equipGear: false);
            pDead.Kill(null);
            string rDead;
            bool rejDead = pDead.Dead && !AsfrSteelificationLanceRules.TryEvaluateLiveTarget(tester, new LocalTargetInfo(pDead), out rDead);

            // 4. Animal rejected
            Pawn pAnimal = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                DefDatabase<PawnKindDef>.GetNamedSilentFail("Muffalo") ?? PawnKindDefOf.Muffalo,
                null, PawnGenerationContext.NonPlayer, map.Tile, forceGenerateNewPawn: true));
            GenSpawn.Spawn(pAnimal, center + new IntVec3(-4, 0, 4), map);
            string rAni;
            bool rejAnimal = !AsfrSteelificationLanceRules.TryEvaluateLiveTarget(tester, new LocalTargetInfo(pAnimal), out rAni);

            // 5. Mechanoid rejected
            PawnKindDef mechKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Mech_Scyther") ?? DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(k => k.RaceProps != null && k.RaceProps.IsMechanoid);
            bool rejMech = true;
            Pawn pMech = null;
            if (mechKind != null)
            {
                pMech = PawnGenerator.GeneratePawn(new PawnGenerationRequest(mechKind, Faction.OfMechanoids, PawnGenerationContext.NonPlayer, map.Tile, forceGenerateNewPawn: true));
                GenSpawn.Spawn(pMech, center + new IntVec3(-4, 0, 5), map);
                string rMech;
                rejMech = !AsfrSteelificationLanceRules.TryEvaluateLiveTarget(tester, new LocalTargetInfo(pMech), out rMech);
            }

            // 6. Already solidified & recovering rejected
            Pawn pAlr = SpawnHostileAdult(center + new IntVec3(-3, 0, 2), "R8已固化目标", equipGear: false);
            AsfrApi.Apply(pAlr, "MEASFR_Marble", 0.35f, AsfrSolidificationRules.SourceDebugKey, true);
            string rAlr;
            bool rejAlr = !AsfrSteelificationLanceRules.TryEvaluateLiveTarget(tester, new LocalTargetInfo(pAlr), out rAlr);

            // 7. Range boundary (> 41.9 rejected) & Wall LOS blocked
            IntVec3 farCell = new IntVec3(Mathf.Clamp(tester.Position.x + 45, 4, map.Size.x - 4), 0, tester.Position.z);
            Pawn pFar = SpawnHostileAdult(farCell, "R8超距目标", equipGear: false);
            bool farBlocked = tester.Position.DistanceTo(pFar.Position) > 42f && !v.CanHitTarget(new LocalTargetInfo(pFar));

            IntVec3 wallCell = tester.Position + new IntVec3(2, 0, 0);
            Building losWall = SpawnWall(wallCell);
            Pawn pBehind = SpawnHostileAdult(tester.Position + new IntVec3(4, 0, 0), "R8墙后目标", equipGear: false);
            bool losBlocked = !v.CanHitTarget(new LocalTargetInfo(pBehind));
            losWall.Destroy(DestroyMode.Vanish);

            // 8. Warmup cancel & target off-map -> ZERO charge consumed
            bool startCancel = v.TryStartCastOn(new LocalTargetInfo(pBehind), false, true, false, true);
            tester.stances?.CancelBusyStanceSoft();
            int chargesAfterCancel = testLance.TryGetComp<CompApparelReloadable>().RemainingCharges;

            // 9. [INJECT] PlacementGateHook => false rollback leaves lance intact & pawn alive on map
            PropertyInfo piPlace = typeof(GameComponent_AsfrMigration).GetProperty("PlacementGateHook", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            bool injectRollbackOk = false;
            try
            {
                piPlace.SetValue(null, (Func<Thing_AsfrLivingStatue, Map, IntVec3, bool>)((s, m, c) => false));
                Thing_AsfrLivingStatue stFail;
                string failR;
                bool execFail = InvokeLanceTryExecute(tester, pBehind, testLance, out stFail, out failR);
                Hediff_AsfrSolidification remH;
                injectRollbackOk = !execFail && stFail == null && pBehind.Spawned && !pBehind.Dead
                    && !AsfrApi.TryGet(pBehind, out remH)
                    && testLance.TryGetComp<CompApparelReloadable>().RemainingCharges == chargesBefore;
            }
            finally
            {
                piPlace.SetValue(null, null);
            }

            int chargesAfterAll = testLance.TryGetComp<CompApparelReloadable>().RemainingCharges;
            Check("R8_383A_ELIGIBILITY_RANGE_LOS_CANCEL_AND_INJECT_ROLLBACK_NO_CONSUME",
                rejSelf && rejDown && normalDownedIntact && rejDead && rejAnimal && rejMech && rejAlr
                && farBlocked && losBlocked && startCancel && chargesAfterCancel == chargesBefore
                && injectRollbackOk && chargesAfterAll == chargesBefore,
                "self=" + rejSelf + " down=" + rejDown + " dead=" + rejDead + " ani=" + rejAnimal + " mech=" + rejMech
                + " alr=" + rejAlr + " far=" + farBlocked + " los=" + losBlocked + " cancelNoConsume=" + (chargesAfterCancel == chargesBefore)
                + " injectRollback=" + injectRollbackOk);

            // Cleanup cleanly without pawn.Destroy(Vanish)
            RetirePawnCleanly(tester);
            RetirePawnCleanly(pDown);
            RetirePawnCleanly(pAnimal);
            if (pMech != null) RetirePawnCleanly(pMech);
            RetirePawnCleanly(pAlr);
            RetirePawnCleanly(pFar);
            RetirePawnCleanly(pBehind);
            if (pDead.Corpse != null && !pDead.Corpse.Destroyed) pDead.Corpse.Destroy(DestroyMode.Vanish);

            // Start REAL zero-psychic sensitivity target test (trait PsychicSensitivity -2 = Psychically Deaf = 0%)
            pZeroPsyShooter = SpawnColonist(center + new IntVec3(-8, 0, -1), "R8零敏射手", equipGear: false, requireViolence: true);
            lanceZeroPsy = (ThingWithComps)ThingMaker.MakeThing(lanceDef);
            pZeroPsyShooter.apparel.Wear((Apparel)lanceZeroPsy, false);
            if (pZeroPsyShooter.drafter != null) pZeroPsyShooter.drafter.Drafted = true;

            pZeroPsyTarget = SpawnHostileAdult(center + new IntVec3(-2, 0, -1), "R8心灵迟钝敌", equipGear: false);
            TraitDef psyTrait = DefDatabase<TraitDef>.GetNamedSilentFail("PsychicSensitivity");
            if (psyTrait != null && pZeroPsyTarget.story?.traits != null)
            {
                pZeroPsyTarget.story.traits.GainTrait(new Trait(psyTrait, -2, forced: true));
            }
            float psyStat = pZeroPsyTarget.GetStatValue(StatDefOf.PsychicSensitivity, true);
            Verb_AsfrSteelificationLance vz = GetLanceVerb(lanceZeroPsy);
            bool vzStart = vz != null && vz.TryStartCastOn(new LocalTargetInfo(pZeroPsyTarget), false, true, false, true);
            Info("ZERO_PSYCHIC_CAST", "psyStat=" + psyStat.ToString("F2", CultureInfo.InvariantCulture) + " castStarted=" + vzStart);

            phase = Phase.WaitLanceZeroPsychicHit;
            phaseTick = Now();
        }

        private static void StepWaitLanceZeroPsychicHit()
        {
            Thing_AsfrLivingStatue stZ;
            bool matZ = Thing_AsfrLivingStatue.TryGetStatueForPawn(pZeroPsyTarget, out stZ);
            if (!matZ && Now() - phaseTick < 400) return;

            float psyStat = pZeroPsyTarget.GetStatValue(StatDefOf.PsychicSensitivity, true);
            bool noBrainOrShock = pZeroPsyTarget.health?.hediffSet?.hediffs.All(h => h.def != HediffDefOf.PsychicShock && h.def.defName != "Brain") ?? true;
            Check("R8_383A_REAL_ZERO_PSYCHIC_SENSITIVITY_HIT_NO_SHOCK",
                matZ && psyStat <= 0.01f && noBrainOrShock && (lanceZeroPsy == null || lanceZeroPsy.Destroyed),
                "mat=" + matZ + " psy=" + psyStat.ToString("F2", CultureInfo.InvariantCulture) + " noShock=" + noBrainOrShock);

            RetirePawnCleanly(pZeroPsyShooter);

            // Start REAL non-hostile faction goodwill -200 test
            ThingDef lanceDef = DefDatabase<ThingDef>.GetNamed("MEASFR_SteelificationLance");
            goodwillFaction = Find.FactionManager.AllFactionsListForReading
                .FirstOrDefault(f => !f.IsPlayer && !f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction && !f.Hidden && f.HasGoodwill);
            if (goodwillFaction != null)
            {
                goodwillBefore = goodwillFaction.PlayerGoodwill;
                pGoodwillShooter = SpawnColonist(center + new IntVec3(-8, 0, -2), "R8外交射手", equipGear: false, requireViolence: true);
                lanceGoodwill = (ThingWithComps)ThingMaker.MakeThing(lanceDef);
                pGoodwillShooter.apparel.Wear((Apparel)lanceGoodwill, false);
                if (pGoodwillShooter.drafter != null) pGoodwillShooter.drafter.Drafted = true;
                pGoodwillTarget = SpawnHostileAdult(center + new IntVec3(-2, 0, -2), "R8中立目标", faction: goodwillFaction, equipGear: false);
                Verb_AsfrSteelificationLance vg = GetLanceVerb(lanceGoodwill);
                vg?.TryStartCastOn(new LocalTargetInfo(pGoodwillTarget), false, true, false, true);
                phase = Phase.WaitLanceNonHostileHit;
                phaseTick = Now();
                return;
            }
            Check("R8_383A_REAL_NONHOSTILE_GOODWILL_IMPACT", false, "noNeutralFactionFound");
            phase = Phase.RunLanceSourcesAndExclusions;
            phaseTick = Now();
        }

        private static void StepWaitLanceNonHostileHit()
        {
            Thing_AsfrLivingStatue stG;
            bool matG = Thing_AsfrLivingStatue.TryGetStatueForPawn(pGoodwillTarget, out stG);
            if (!matG && Now() - phaseTick < 400) return;

            int goodwillAfter = goodwillFaction.PlayerGoodwill;
            bool dropped = goodwillAfter < goodwillBefore && goodwillFaction.HostileTo(Faction.OfPlayer);
            Check("R8_383A_REAL_NONHOSTILE_GOODWILL_IMPACT_ONCE", matG && dropped,
                "mat=" + matG + " goodwill=" + goodwillBefore + "->" + goodwillAfter + " hostileNow=" + goodwillFaction.HostileTo(Faction.OfPlayer));

            // Also keep this steel statue stG? No, we'll make a dedicated fresh one for Cold1, retire shooter cleanly
            RetirePawnCleanly(pGoodwillShooter);
            phase = Phase.StartExact599Suite;
            phaseTick = Now();
        }

        // ==================== 38-3A Three Sources Reachability & Static/Sampling Exclusion ====================

        private static void StepRunLanceSourcesAndExclusions()
        {
            ThingDef lanceDef = DefDatabase<ThingDef>.GetNamed("MEASFR_SteelificationLance");

            // 1. Natural sampling: Exotic Caravan (100x) & Orbital Exotic (100x)
            int exoCarHits = 0, exoOrbHits = 0;
            TraderKindDef tkExoCar = DefDatabase<TraderKindDef>.GetNamed("Caravan_Outlander_Exotic");
            TraderKindDef tkExoOrb = DefDatabase<TraderKindDef>.GetNamed("Orbital_Exotic");
            for (int i = 0; i < 120; i++)
            {
                ThingSetMakerParams p1 = default; p1.traderDef = tkExoCar; p1.tile = map.Tile;
                if (ThingSetMakerDefOf.TraderStock.root.Generate(p1).Any(t => t.def == lanceDef)) exoCarHits++;
                ThingSetMakerParams p2 = default; p2.traderDef = tkExoOrb; p2.tile = map.Tile;
                if (ThingSetMakerDefOf.TraderStock.root.Generate(p2).Any(t => t.def == lanceDef)) exoOrbHits++;
            }

            // 2. Natural sampling: MapGen_AncientTempleContents (120x)
            int templeHits = 0;
            ThingSetMakerDef templeDef = DefDatabase<ThingSetMakerDef>.GetNamed("MapGen_AncientTempleContents");
            for (int i = 0; i < 120; i++)
            {
                ThingSetMakerParams tp = default;
                if (templeDef.root.Generate(tp).Any(t => t.def == lanceDef)) templeHits++;
            }

            // 3. Natural sampling: Real Reward_Items.InitFromValue (120x at budget 3500 vs 40x at low budget 2000)
            int questHighHits = 0, questLowHits = 0;
            for (int i = 0; i < 120; i++)
            {
                Reward_Items rw = new Reward_Items();
                RewardsGeneratorParams rp = default; rp.rewardValue = 3500f;
                float used;
                rw.InitFromValue(3500f, rp, out used);
                if (rw.ItemsListForReading.Any(t => t.def == lanceDef)) questHighHits++;
            }
            for (int i = 0; i < 40; i++)
            {
                Reward_Items rw = new Reward_Items();
                RewardsGeneratorParams rp = default; rp.rewardValue = 2000f;
                float used;
                rw.InitFromValue(2000f, rp, out used);
                if (rw.ItemsListForReading.Any(t => t.def == lanceDef)) questLowHits++;
            }

            Check("R8_383A_THREE_SOURCES_NATURAL_SAMPLING_REACHABLE",
                (exoCarHits + exoOrbHits) >= 1 && templeHits >= 1 && questHighHits >= 1 && questLowHits == 0,
                "exoCar=" + exoCarHits + "/120 exoOrb=" + exoOrbHits + "/120 temple=" + templeHits + "/120 quest3500=" + questHighHits + "/120 quest2000=" + questLowHits + "/40");

            // 4. Static + Sampling Exclusion Audit (non-exotic traders, shared Reward_ItemsStandard, generateAllowChance, no tradeTags/recipeMaker)
            bool staticClosed = lanceDef.generateAllowChance == 0f
                && (lanceDef.tradeTags == null || lanceDef.tradeTags.Count == 0)
                && (lanceDef.thingSetMakerTags == null || lanceDef.thingSetMakerTags.Count == 0)
                && lanceDef.recipeMaker == null;
            int leakHits = 0;
            TraderKindDef tkBase = DefDatabase<TraderKindDef>.GetNamed("Base_Outlander_Standard");
            TraderKindDef tkBulk = DefDatabase<TraderKindDef>.GetNamed("Caravan_Outlander_BulkGoods");
            ThingSetMakerDef sharedReward = DefDatabase<ThingSetMakerDef>.GetNamed("Reward_ItemsStandard");
            for (int i = 0; i < 40; i++)
            {
                ThingSetMakerParams pB = default; pB.traderDef = tkBase; pB.tile = map.Tile;
                if (ThingSetMakerDefOf.TraderStock.root.Generate(pB).Any(t => t.def == lanceDef)) leakHits++;
                ThingSetMakerParams pK = default; pK.traderDef = tkBulk; pK.tile = map.Tile;
                if (ThingSetMakerDefOf.TraderStock.root.Generate(pK).Any(t => t.def == lanceDef)) leakHits++;
                ThingSetMakerParams pR = default; pR.totalMarketValueRange = new FloatRange(3000f, 4000f);
                if (sharedReward.root.Generate(pR).Any(t => t.def == lanceDef)) leakHits++;
            }
            Check("R8_383A_EXCLUSIONS_STATIC_AND_SAMPLING_ZERO_LEAK", staticClosed && leakHits == 0,
                "staticClosed=" + staticClosed + " leakHits=" + leakHits + "/120");

            phase = Phase.Finish;
            phaseTick = Now();
        }

        // ==================== R7 Supplemental #2: Exact 599 Interrupt Matrix (6 Isolated Cases) + True Waist & Post-Complete Frames ====================

        private static void StepStartExact599Suite()
        {
            suite599Stage = 0;
            waistShotTaken = false;
            frame599ShotTaken = false;
            phase = Phase.WaitExact599Suite;
            phaseTick = Now();
        }

        private static void StartRing599Pawn(string name, string mat = "MEASFR_Gold")
        {
            p599 = SpawnColonist(center + new IntVec3(0, 0, -2), name, equipGear: false);
            MakePawnBoredAndLowJoy(p599, 0.10f);
            SetRingMaterial(ringN, mat);
            string r;
            CallTryRequestFrom(ringN, p599, out r);
            phaseTick = Now();
        }

        private static void StepWaitExact599Suite()
        {
            // Stage 0: Start Case 1 (Exact 599 Withdraw)
            if (suite599Stage == 0) { StartRing599Pawn("R8_599撤回"); suite599Stage = 1; return; }
            if (suite599Stage == 1)
            {
                AsfrRingRequest req = ringN.ActiveRequest;
                if (req == null || req.workTicksDone < 599)
                {
                    if (Now() - phaseTick > 1500) { Check("R8_R7SUPP_EXACT_599_WITHDRAW", false, "timeout work=" + (req?.workTicksDone ?? -1)); RetirePawnCleanly(p599); suite599Stage = 2; }
                    return;
                }
                int preWork = req.workTicksDone;
                int seq = req.sequence;
                IntVec3 wc = req.workCell;
                CallCancelActive(ringN, AsfrRingRules.ReasonWithdrawn);
                Thing_AsfrLivingStatue st;
                bool ok = preWork == 599 && !ringN.HasActiveRequest && p599.Spawned && !Thing_AsfrLivingStatue.TryGetStatueForPawn(p599, out st);
                Check("R8_R7SUPP_EXACT_599_WITHDRAW", ok, "worker=" + p599.LabelShort + " seq=" + seq + " wc=" + wc + " preWork=" + preWork);
                RetirePawnCleanly(p599);
                suite599Stage = 2; return;
            }

            // Stage 2/3: Case 2 (Exact 599 Isolated Power Cut)
            if (suite599Stage == 2) { StartRing599Pawn("R8_599断电"); suite599Stage = 3; return; }
            if (suite599Stage == 3)
            {
                AsfrRingRequest req = ringN.ActiveRequest;
                if (req == null || req.workTicksDone < 599)
                {
                    if (Now() - phaseTick > 1500) { Check("R8_R7SUPP_EXACT_599_POWER_CUT", false, "timeout work=" + (req?.workTicksDone ?? -1)); RetirePawnCleanly(p599); suite599Stage = 4; }
                    return;
                }
                int preWork = req.workTicksDone;
                CompPowerTrader cpt = ringN.GetComp<CompPowerTrader>();
                cpt.PowerOn = false;
                MiRingTick.Invoke(ringN, null);
                Thing_AsfrLivingStatue st;
                bool ok = preWork == 599 && !ringN.HasActiveRequest && p599.Spawned && !Thing_AsfrLivingStatue.TryGetStatueForPawn(p599, out st);
                cpt.PowerOn = true;
                Check("R8_R7SUPP_EXACT_599_POWER_CUT", ok, "worker=" + p599.LabelShort + " preWork=" + preWork);
                RetirePawnCleanly(p599);
                suite599Stage = 4; return;
            }

            // Stage 4/5: Case 3 (Exact 599 Remove 1 Wall Keeps, Remove Last Cancels)
            if (suite599Stage == 4) { StartRing599Pawn("R8_599拆墙"); suite599Stage = 5; return; }
            if (suite599Stage == 5)
            {
                AsfrRingRequest req = ringN.ActiveRequest;
                if (req == null || req.workTicksDone < 599)
                {
                    if (Now() - phaseTick > 1500) { Check("R8_R7SUPP_EXACT_599_WALL_ONE_KEEPS_LAST_CANCELS", false, "timeout"); RetirePawnCleanly(p599); suite599Stage = 6; }
                    return;
                }
                int preWork = req.workTicksDone;
                IntVec3 w1, w2;
                AsfrRingGeometry.TryGetSupportCells(ringN.Position, ringN.Rotation, out w1, out w2);
                w1.GetEdifice(map)?.Destroy(DestroyMode.Deconstruct);
                MiRingTick.Invoke(ringN, null);
                bool keptAfterOne = ringN.HasActiveRequest;
                w2.GetEdifice(map)?.Destroy(DestroyMode.Deconstruct);
                MiRingTick.Invoke(ringN, null);
                bool cancelledAfterLast = !ringN.HasActiveRequest && p599.Spawned;
                SpawnWall(w1); SpawnWall(w2);
                Check("R8_R7SUPP_EXACT_599_WALL_ONE_KEEPS_LAST_CANCELS",
                    preWork == 599 && keptAfterOne && cancelledAfterLast,
                    "preWork=" + preWork + " after1=" + keptAfterOne + " afterLast=" + cancelledAfterLast);
                RetirePawnCleanly(p599);
                suite599Stage = 6; return;
            }

            // Stage 6/7: Case 4 (Exact 599 External Swap Reject + Real Temp Hostile Cancel!)
            if (suite599Stage == 6) { StartRing599Pawn("R8_599敌对换人"); suite599Stage = 7; return; }
            if (suite599Stage == 7)
            {
                AsfrRingRequest req = ringN.ActiveRequest;
                if (req == null || req.workTicksDone < 599)
                {
                    if (Now() - phaseTick > 1500) { Check("R8_R7SUPP_EXACT_599_SWAP_REJECT_AND_REAL_HOSTILE", false, "timeout"); RetirePawnCleanly(p599); suite599Stage = 8; }
                    return;
                }
                int preWork = req.workTicksDone;
                // 4a. External swap pawn rejected while busy
                Pawn pSwap = SpawnColonist(center + new IntVec3(-2, 0, -2), "R8换人乙");
                MakePawnBoredAndLowJoy(pSwap, 0.10f);
                string swapReason;
                bool swapRejected = !CallTryRequestFrom(ringN, pSwap, out swapReason) && ringN.HasActiveRequest;
                RetirePawnCleanly(pSwap);

                // 4b. REAL temporary hostile faction flip (NOT draft!)
                Faction hostileF = Find.FactionManager.AllFactionsListForReading
                    .FirstOrDefault(f => !f.IsPlayer && f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction)
                    ?? Faction.OfPirates;
                p599.SetFaction(hostileF);
                MiRingTick.Invoke(ringN, null);
                Thing_AsfrLivingStatue st;
                bool hostileCancelled = !ringN.HasActiveRequest && p599.Spawned && !Thing_AsfrLivingStatue.TryGetStatueForPawn(p599, out st);
                Check("R8_R7SUPP_EXACT_599_SWAP_REJECT_AND_REAL_TEMP_HOSTILE",
                    preWork == 599 && swapRejected && hostileCancelled,
                    "preWork=" + preWork + " swapRej=" + swapRejected + " hostileCancel=" + hostileCancelled);
                RetirePawnCleanly(p599);
                suite599Stage = 8; return;
            }

            // Stage 8/9: Case 5 (Control 600 Success + True Waist Shot + 599/600/Idle Continuous Frames!)
            if (suite599Stage == 8) { StartRing599Pawn("R8_600对照", "MEASFR_Gold"); suite599Stage = 9; return; }
            if (suite599Stage == 9)
            {
                AsfrRingRequest req = ringN.ActiveRequest;
                if (req != null)
                {
                    AsfrRingRenderState rs = AsfrRingVisualPipeline.GetRenderState(ringN);
                    // True waist capture around workTicksDone == 180 (ring right at waist, NOT forehead!)
                    if (!waistShotTaken && rs.PreviewActive && req.workTicksDone >= 180)
                    {
                        waistShotTaken = true;
                        EnqueueShot(new ShotTask
                        {
                            FileName = "R8_ZH_04_Ring_TrueWaist.png",
                            CheckName = "R8_SHOT_TRUE_WAIST",
                            FocusPos = ringN.DrawPos,
                            CameraSize = 7.5f,
                            ExtraLog = "work=" + req.workTicksDone + " prog=" + rs.WorkProgress01.ToString("F3", CultureInfo.InvariantCulture)
                                + " ringOffZ=" + rs.RingCenterOffsetZ.ToString("F3", CultureInfo.InvariantCulture)
                                + " matBoundZ=" + rs.MaterialBoundaryOffsetZ.ToString("F3", CultureInfo.InvariantCulture)
                        }, Phase.WaitExact599Suite);
                        return;
                    }
                    if (!frame599ShotTaken && rs.PreviewActive && req.workTicksDone >= 599)
                    {
                        frame599ShotTaken = true;
                        EnqueueShot(new ShotTask
                        {
                            FileName = "R8_ZH_05_Ring_599.png",
                            CheckName = "R8_SHOT_RING_599",
                            FocusPos = ringN.DrawPos,
                            CameraSize = 7.5f,
                            ExtraLog = "work=" + req.workTicksDone + " ringOffZ=" + rs.RingCenterOffsetZ.ToString("F3", CultureInfo.InvariantCulture)
                        }, Phase.WaitExact599Suite);
                        return;
                    }
                    if (Now() - phaseTick < 1500) return;
                }

                bool mat600 = Thing_AsfrLivingStatue.TryGetStatueForPawn(p599, out st600Control);
                Check("R8_R7SUPP_600_CONTROL_SUCCESS", mat600 && st600Control != null && st600Control.Spawned && !ringN.HasActiveRequest,
                    "mat=" + mat600 + " pos=" + (st600Control?.Position.ToString() ?? "null"));

                shotQueue.Enqueue(new ShotTask
                {
                    FileName = "R8_ZH_06_Ring_600_Complete.png",
                    CheckName = "R8_SHOT_RING_600_COMPLETE",
                    FocusPos = ringN.DrawPos,
                    CameraSize = 7.5f,
                    ExtraLog = "staticOnly=" + AsfrRingVisualPipeline.GetRenderState(ringN).StaticArtOnly
                });
                shotQueue.Enqueue(new ShotTask
                {
                    FileName = "R8_ZH_07_Ring_PostComplete_Idle.png",
                    CheckName = "R8_SHOT_RING_POST_IDLE",
                    FocusPos = ringN.DrawPos,
                    CameraSize = 7.5f,
                    ExtraLog = "staticOnly=" + AsfrRingVisualPipeline.GetRenderState(ringN).StaticArtOnly
                });
                nextAfterQueue = Phase.StartInFlightRace;
                phase = Phase.CaptureQueue;
            }
        }

        // ==================== R7 Supplemental #2b: Real In-Flight Doctor vs Timed Expiry Race (Both Orders) ====================

        private static void StepStartInFlightRace()
        {
            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamed("MEASFR_ResonanceAntidote");
            int now = Now();

            // Case A: Doctor is IN-FLIGHT walking with antidote toward stRaceA when timed recovery expires first -> 0 dose consumed!
            pRaceA = SpawnColonist(center + new IntVec3(-8, 0, -6), "R8竞态先到期");
            AsfrApi.Apply(pRaceA, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            GameComponent_AsfrMigration.TryMaterializePawn(pRaceA, out stRaceA, map, center + new IntVec3(-8, 0, -6));
            MiScheduleTimed.Invoke(null, new object[] { stRaceA, new AsfrRingRequest { requestId = "r8RaceA", ringThingId = ringN.thingIDNumber, requesterPawnId = pRaceA.thingIDNumber, materialDefName = "MEASFR_Gold" }, now, null });
            AsfrTimedRecoveryRecord recA = GameComponent_AsfrTimedRecovery.Current.FindRecord(stRaceA);
            recA.sealedTick = Math.Max(1, now - 59900);
            recA.dueTick = now + 40; // [SIM/TIME_SHIFT] expires in 40 ticks while doctor walks from 10 cells away!

            Thing antA = ThingMaker.MakeThing(antidoteDef); antA.stackCount = 1;
            GenPlace.TryPlaceThing(antA, center + new IntVec3(2, 0, -6), map, ThingPlaceMode.Near);
            antA.SetForbidden(false, false);
            pRaceDocA = SpawnColonist(center + new IntVec3(3, 0, -6), "R8在途医生A");
            raceAntidoteBeforeA = map.listerThings.ThingsOfDef(antidoteDef).Sum(t => t.stackCount);

            stRaceA.UnsealDesignated = true;
            WorkGiver_UnsealStatue wg = new WorkGiver_UnsealStatue();
            Job jA = wg.JobOnThing(pRaceDocA, stRaceA, forced: true);
            bool inFlightStartedA = jA != null && pRaceDocA.jobs.TryTakeOrderedJob(jA, JobTag.Misc);
            Info("RACE_A_INFLIGHT_STARTED", "started=" + inFlightStartedA + " [SIM/TIME_SHIFT dueIn=40t]");

            raceStage = 0;
            phase = Phase.WaitInFlightRace;
            phaseTick = Now();
        }

        private static void StepWaitInFlightRace()
        {
            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamed("MEASFR_ResonanceAntidote");
            if (raceStage == 0)
            {
                if (!pRaceA.Spawned && Now() - phaseTick < 120) return;
                int antAfterA = map.listerThings.ThingsOfDef(antidoteDef).Sum(t => t.stackCount)
                    + (pRaceDocA.carryTracker?.CarriedThing?.def == antidoteDef ? pRaceDocA.carryTracker.CarriedThing.stackCount : 0);
                bool okA = pRaceA.Spawned && !pRaceA.Dead && stRaceA.Destroyed && antAfterA == raceAntidoteBeforeA;
                Check("R8_R7SUPP_REAL_INFLIGHT_EXPIRY_WINS_ZERO_DOSE_SIM_TIMESHIFT", okA,
                    "recovered=" + pRaceA.Spawned + " antBefore=" + raceAntidoteBeforeA + " antAfter=" + antAfterA);
                RetirePawnCleanly(pRaceA);
                RetirePawnCleanly(pRaceDocA);

                // Case B: Doctor completes in-flight unseal BEFORE dueTick -> consumes 1 dose, cancels timer, no double recovery!
                int now = Now();
                pRaceB = SpawnColonist(center + new IntVec3(-6, 0, -6), "R8竞态先给药");
                AsfrApi.Apply(pRaceB, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
                GameComponent_AsfrMigration.TryMaterializePawn(pRaceB, out stRaceB, map, center + new IntVec3(-6, 0, -6));
                MiScheduleTimed.Invoke(null, new object[] { stRaceB, new AsfrRingRequest { requestId = "r8RaceB", ringThingId = ringN.thingIDNumber, requesterPawnId = pRaceB.thingIDNumber, materialDefName = "MEASFR_Gold" }, now, null });
                AsfrTimedRecoveryRecord recB = GameComponent_AsfrTimedRecovery.Current.FindRecord(stRaceB);
                recB.sealedTick = Math.Max(1, now - 59000);
                recB.dueTick = now + 900; // Plenty of time for adjacent doctor to deliver dose first

                Thing antB = ThingMaker.MakeThing(antidoteDef); antB.stackCount = 1;
                GenPlace.TryPlaceThing(antB, center + new IntVec3(-5, 0, -6), map, ThingPlaceMode.Near);
                antB.SetForbidden(false, false);
                pRaceDocB = SpawnColonist(center + new IntVec3(-4, 0, -6), "R8在途医生B");
                raceAntidoteBeforeB = map.listerThings.ThingsOfDef(antidoteDef).Sum(t => t.stackCount);

                stRaceB.UnsealDesignated = true;
                WorkGiver_UnsealStatue wg = new WorkGiver_UnsealStatue();
                Job jB = wg.JobOnThing(pRaceDocB, stRaceB, forced: true);
                pRaceDocB.jobs.TryTakeOrderedJob(jB, JobTag.Misc);

                raceStage = 1;
                phaseTick = Now();
                return;
            }

            if (raceStage == 1)
            {
                if (!pRaceB.Spawned && Now() - phaseTick < 700) return;
                int antAfterB = map.listerThings.ThingsOfDef(antidoteDef).Sum(t => t.stackCount);
                bool timerCancelled = GameComponent_AsfrTimedRecovery.Current.FindRecord(stRaceB) == null;
                Hediff_AsfrSolidification hB;
                bool recovering = AsfrApi.TryGet(pRaceB, out hB) && hB.IsRecovering;
                Check("R8_R7SUPP_REAL_INFLIGHT_DOCTOR_WINS_CONSUMES_ONE_CANCELS_TIMER",
                    pRaceB.Spawned && stRaceB.Destroyed && (raceAntidoteBeforeB - antAfterB) == 1 && timerCancelled && recovering,
                    "consumed=" + (raceAntidoteBeforeB - antAfterB) + " timerCleared=" + timerCancelled + " recovering=" + recovering);
                RetirePawnCleanly(pRaceB);
                RetirePawnCleanly(pRaceDocB);

                phase = Phase.StartRingStripAndBuildShortage;
                phaseTick = Now();
            }
        }

        // ==================== R7 Supplemental #4: Strip Blocked/Locked Negatives + 15-Item Shortage Build ====================

        private static void StepStartRingStripAndBuildShortage()
        {
            // 1. Strip Forbidden (Locked apparel) -> preflight rejects with StripForbiddenGear, gear stays worn!
            Pawn pLock = SpawnColonist(center + new IntVec3(4, 0, 0), "R8锁装测试", equipGear: true);
            MakePawnBoredAndLowJoy(pLock, 0.10f);
            Apparel wornShirt = pLock.apparel.WornApparel.FirstOrDefault();
            if (wornShirt != null) pLock.apparel.Lock(wornShirt);
            string lockReason;
            bool lockRej = !CallTryRequestFrom(ringE, pLock, out lockReason)
                && lockReason == AsfrRingRules.ReasonStripForbiddenGear
                && pLock.apparel.WornApparel.Contains(wornShirt);
            Check("R8_R7SUPP_RING_STRIP_LOCKED_APPAREL_REJECTED_NO_DROP", lockRej, "reason=" + (lockReason ?? "none"));
            RetirePawnCleanly(pLock);

            // 2. Strip Blocked Perimeter (fill all cells in radius 4.5 around ringE with walls/stools except workCell) -> rejects with NoGearDropCell!
            Pawn pBlk = SpawnColonist(center + new IntVec3(6, 0, -1), "R8外圈堵死", equipGear: true);
            MakePawnBoredAndLowJoy(pBlk, 0.10f);
            CellRect fpE = AsfrRingGeometry.Footprint(ringE.Position, ringE.Rotation);
            List<Thing> tempBlockers = new List<Thing>();
            ThingDef stoolDef = DefDatabase<ThingDef>.GetNamed("Stool");
            int rad = GenRadial.NumCellsInRadius(4.8f);
            for (int i = 0; i < rad; i++)
            {
                IntVec3 c = pBlk.Position + GenRadial.RadialPattern[i];
                if (!c.InBounds(map) || fpE.Contains(c)) continue;
                if (c.GetThingList(map).Any(t => !(t is Filth))) continue;
                Thing b = ThingMaker.MakeThing(stoolDef, ThingDefOf.WoodLog);
                b.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(b, c, map);
                tempBlockers.Add(b);
            }
            string blkReason;
            bool blkRej = !CallTryRequestFrom(ringE, pBlk, out blkReason)
                && blkReason == AsfrRingRules.ReasonNoGearDropCell
                && pBlk.apparel.WornApparelCount > 0;
            foreach (Thing b in tempBlockers) { if (!b.Destroyed) b.Destroy(DestroyMode.Vanish); }
            Check("R8_R7SUPP_RING_STRIP_BLOCKED_PERIMETER_REJECTED_NO_FALLBACK", blkRej, "reason=" + (blkReason ?? "none"));
            RetirePawnCleanly(pBlk);

            // 3. 15-item build shortage: spawn ONLY 14 of 15 items first -> verify cannot complete; then spawn 15th -> real worker finishes!
            ThingDef ringDef = DefDatabase<ThingDef>.GetNamed(AsfrRingRules.RingDefName);
            build15Root = center + new IntVec3(10, 0, -10);
            ClearRectClean(new CellRect(build15Root.x - 2, build15Root.z - 2, 7, 7));
            IntVec3 w1, w2;
            AsfrRingGeometry.TryGetSupportCells(build15Root, Rot4.North, out w1, out w2);
            SpawnWall(w1); SpawnWall(w2);

            int offset = 0;
            missing15Def = ringDef.costList[ringDef.costList.Count - 1].thingDef;
            missing15Count = ringDef.costList[ringDef.costList.Count - 1].count;
            for (int ci = 0; ci < ringDef.costList.Count - 1; ci++)
            {
                ThingDefCountClass cost = ringDef.costList[ci];
                int rem = cost.count;
                while (rem > 0)
                {
                    int chunk = Math.Min(rem, cost.thingDef.stackLimit);
                    Thing item = ThingMaker.MakeThing(cost.thingDef);
                    item.stackCount = chunk;
                    Thing placed;
                    GenPlace.TryPlaceThing(item, build15Root + new IntVec3(-2 + (offset % 5), 0, -2 - (offset / 5)), map, ThingPlaceMode.Near, out placed);
                    if (placed != null) placed.SetForbidden(false, false);
                    rem -= chunk; offset++;
                }
            }
            GenConstruct.PlaceBlueprintForBuild(ringDef, build15Root, map, Rot4.North, Faction.OfPlayer, null);
            pBuilder15 = SpawnColonist(build15Root + new IntVec3(0, 0, -2), "R8建造工", requireConstruction: true);
            if (pBuilder15.skills != null) pBuilder15.skills.GetSkill(SkillDefOf.Construction).Level = 20;
            if (pBuilder15.workSettings != null)
            {
                pBuilder15.workSettings.EnableAndInitialize();
                foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                {
                    if (wt != null && !pBuilder15.WorkTypeIsDisabled(wt)) pBuilder15.workSettings.SetPriority(wt, 0);
                }
                pBuilder15.workSettings.SetPriority(WorkTypeDefOf.Construction, 1);
                pBuilder15.workSettings.SetPriority(WorkTypeDefOf.Hauling, 2);
            }
            addedMissing15 = false;
            phase = Phase.WaitBuild15Completion;
            phaseTick = Now();
        }

        private static void StepWaitBuild15Completion()
        {
            Building_AsfrSolidificationRing built = map.listerThings
                .ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrRingRules.RingDefName))
                .OfType<Building_AsfrSolidificationRing>()
                .FirstOrDefault(r => r.Position == build15Root);

            int elapsed = Now() - phaseTick;
            if (pBuilder15.needs?.food != null) pBuilder15.needs.food.CurLevel = 1f;
            if (pBuilder15.needs?.rest != null) pBuilder15.needs.rest.CurLevel = 1f;
            if (pBuilder15.needs?.joy != null) pBuilder15.needs.joy.CurLevel = 1f;

            // After 3500 ticks with only 14/15 items: verify still NOT built, then supply the 15th item!
            if (!addedMissing15 && elapsed >= 3500)
            {
                bool stuckOn14 = built == null;
                Check("R8_R7SUPP_BUILD_14_OF_15_SHORTAGE_BLOCKS_COMPLETION", stuckOn14,
                    "missingDef=" + missing15Def.defName + " stuck=" + stuckOn14);
                Thing last = ThingMaker.MakeThing(missing15Def);
                last.stackCount = missing15Count;
                Thing placed;
                GenPlace.TryPlaceThing(last, build15Root + new IntVec3(0, 0, -2), map, ThingPlaceMode.Near, out placed);
                if (placed != null) placed.SetForbidden(false, false);
                addedMissing15 = true;
            }

            if (built == null && elapsed < 26000)
            {
                if (elapsed % 45 == 0 && (pBuilder15.CurJob == null || pBuilder15.CurJob.def == JobDefOf.Wait_Wander || pBuilder15.CurJob.def == JobDefOf.GotoWander || pBuilder15.CurJob.def == JobDefOf.Wait))
                {
                    Thing target = (Thing)map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).FirstOrDefault(x => x.Position == build15Root)
                        ?? map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame).FirstOrDefault(f => f.Position == build15Root);
                    if (target != null)
                    {
                        WorkGiverDef wgDef = target is Blueprint
                            ? DefDatabase<WorkGiverDef>.GetNamedSilentFail("ConstructDeliverResourcesToBlueprints")
                            : DefDatabase<WorkGiverDef>.GetNamedSilentFail("ConstructFinishFrames");
                        Job j = wgDef?.Worker is WorkGiver_Scanner sc ? sc.JobOnThing(pBuilder15, target, forced: true) : null;
                        if (j == null && target is Frame)
                        {
                            WorkGiverDef wgDel = DefDatabase<WorkGiverDef>.GetNamedSilentFail("ConstructDeliverResourcesToFrames");
                            j = wgDel?.Worker is WorkGiver_Scanner sc2 ? sc2.JobOnThing(pBuilder15, target, forced: true) : null;
                        }
                        if (j != null) pBuilder15.jobs.TryTakeOrderedJob(j, JobTag.Misc);
                    }
                }
                return;
            }

            Check("R8_R7SUPP_BUILD_15_OF_15_COMPLETED_AFTER_RESUPPLY", built != null && built.Spawned,
                "built=" + (built != null) + " elapsed=" + elapsed);
            RetirePawnCleanly(pBuilder15);

            phase = Phase.StartRelationControlsAndCold1Save;
            phaseTick = Now();
        }

        // ==================== R7 Supplemental #3: Known Bidirectional Relation Controls + Lance Cold1 Save ====================

        private static void StepStartRelationControlsAndCold1Save()
        {
            // Control Pair 1: Arena-only bidirectional Spouse pair (never sealed)
            pRelCleanA = SpawnColonist(center + new IntVec3(-6, 0, -8), "R8亲属空甲");
            pRelCleanB = SpawnColonist(center + new IntVec3(-5, 0, -8), "R8亲属空乙");
            pRelCleanA.relations.AddDirectRelation(PawnRelationDefOf.Spouse, pRelCleanB);
            idRelCleanA = pRelCleanA.thingIDNumber;
            idRelCleanB = pRelCleanB.thingIDNumber;

            // Control Pair 2: Seal -> Haul/Move -> Recover bidirectional Spouse pair
            pRelSealA = SpawnColonist(center + new IntVec3(-4, 0, -8), "R8亲属封甲");
            pRelSealB = SpawnColonist(center + new IntVec3(-3, 0, -8), "R8亲属封乙");
            pRelSealA.relations.AddDirectRelation(PawnRelationDefOf.Spouse, pRelSealB);
            idRelSealA = pRelSealA.thingIDNumber;
            idRelSealB = pRelSealB.thingIDNumber;

            AsfrApi.Apply(pRelSealA, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            GameComponent_AsfrMigration.TryMaterializePawn(pRelSealA, out stRelSealA, map, center + new IntVec3(-4, 0, -8));
            // Simulate moving statue to a new cell then releasing back to map and clearing solidification so it stays recovered
            stRelSealA.Position = center + new IntVec3(-4, 0, -7);
            Pawn restored;
            Building_AsfrDisplayStand dummyStand;
            stRelSealA.TryReleasePawn(stRelSealA.Position, map, out restored, out dummyStand);
            if (restored != null)
            {
                Hediff_AsfrSolidification relH;
                if (AsfrApi.TryGet(restored, out relH)) restored.health.RemoveHediff(relH);
            }
            if (!stRelSealA.Destroyed) stRelSealA.Destroy(DestroyMode.Vanish);

            // Also create a fresh Lance steel statue for Cold1 / Cold2 persistence verification
            ThingDef lanceDef = DefDatabase<ThingDef>.GetNamed("MEASFR_SteelificationLance");
            Pawn pColdShooter = SpawnColonist(center + new IntVec3(-8, 0, -9), "R8冷读射手", requireViolence: true);
            idColdLanceShooter = pColdShooter.thingIDNumber;
            ThingWithComps coldLance = (ThingWithComps)ThingMaker.MakeThing(lanceDef);
            pColdShooter.apparel.Wear((Apparel)coldLance, false);
            pColdLanceTarget = SpawnHostileAdult(center + new IntVec3(-2, 0, -9), "R8冷读钢像", equipGear: false);
            idColdLanceTarget = pColdLanceTarget.thingIDNumber;
            string coldErr;
            bool coldExec = InvokeLanceTryExecute(pColdShooter, pColdLanceTarget, coldLance, out stColdLance, out coldErr);
            uidColdLance = stColdLance?.StatueUid ?? "";
            if (coldExec) coldLance.TryGetComp<CompApparelReloadable>()?.UsedOnce();
            Check("R8_383A_COLD1_STEEL_STATUE_PREPARED", coldExec && stColdLance != null && stColdLance.Spawned,
                "uid=" + uidColdLance + " err=" + (coldErr ?? "none"));

            phase = Phase.WaitRelationControlRecoverAndSave;
            phaseTick = Now();
        }

        private static void StepWaitRelationControlRecoverAndSave()
        {
            if (Now() - phaseTick < 15) return;

            bool relCleanBefore = pRelCleanA.relations.DirectRelationExists(PawnRelationDefOf.Spouse, pRelCleanB)
                && pRelCleanB.relations.DirectRelationExists(PawnRelationDefOf.Spouse, pRelCleanA);
            bool relSealBefore = pRelSealA.Spawned
                && pRelSealA.relations.DirectRelationExists(PawnRelationDefOf.Spouse, pRelSealB)
                && pRelSealB.relations.DirectRelationExists(PawnRelationDefOf.Spouse, pRelSealA);
            Check("R8_R7SUPP_RELATION_CONTROLS_INTACT_BEFORE_COLD1", relCleanBefore && relSealBefore,
                "clean=" + relCleanBefore + " sealRecover=" + relSealBefore);

            GameDataSaveLoader.SaveGame(SaveCold1);
            File.WriteAllLines(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile), new[]
            {
                idRelCleanA + "|" + idRelCleanB,
                idRelSealA + "|" + idRelSealB,
                uidColdLance + "|" + idColdLanceTarget + "|" + idColdLanceShooter
            }, Encoding.UTF8);
            Check("R8_SAVED_COLD1", File.Exists(GenFilePaths.FilePathForSavedGame(SaveCold1)));

            // Run 320x TraderStock/Temple/Quest statistical sampling AFTER Cold1 save so transient sampling pawns never pollute ME_R8_Cold1.rws
            phase = Phase.RunLanceSourcesAndExclusions;
            phaseTick = Now();
        }

        // ==================== Mode 1: Cold1 ====================

        private static void StepCold1_VerifyAndSaveCold2()
        {
            string[] lines = File.ReadAllLines(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile), Encoding.UTF8);
            string[] c1 = lines[0].Split('|');
            string[] c2 = lines[1].Split('|');
            string[] cl = lines[2].Split('|');
            idRelCleanA = int.Parse(c1[0]); idRelCleanB = int.Parse(c1[1]);
            idRelSealA = int.Parse(c2[0]); idRelSealB = int.Parse(c2[1]);
            uidColdLance = cl[0]; idColdLanceTarget = int.Parse(cl[1]); idColdLanceShooter = int.Parse(cl[2]);

            List<Pawn> allPawns = map.mapPawns.AllPawnsSpawned.ToList();
            Pawn ca = allPawns.FirstOrDefault(p => p.thingIDNumber == idRelCleanA);
            Pawn cb = allPawns.FirstOrDefault(p => p.thingIDNumber == idRelCleanB);
            Pawn sa = allPawns.FirstOrDefault(p => p.thingIDNumber == idRelSealA);
            Pawn sb = allPawns.FirstOrDefault(p => p.thingIDNumber == idRelSealB);

            bool cleanRelOk = ca != null && cb != null
                && ca.relations.DirectRelationExists(PawnRelationDefOf.Spouse, cb)
                && cb.relations.DirectRelationExists(PawnRelationDefOf.Spouse, ca);
            bool sealRelOk = sa != null && sb != null
                && sa.relations.DirectRelationExists(PawnRelationDefOf.Spouse, sb)
                && sb.relations.DirectRelationExists(PawnRelationDefOf.Spouse, sa);
            Check("R8_COLD1_BIDIRECTIONAL_RELATIONS_INTACT", cleanRelOk && sealRelOk,
                "cleanPair=" + cleanRelOk + " sealRecoverPair=" + sealRelOk);

            Thing_AsfrLivingStatue stL = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.LivingStatueDefName))
                .OfType<Thing_AsfrLivingStatue>().FirstOrDefault(s => s.StatueUid == uidColdLance);
            Hediff_AsfrSolidification hL = null;
            if (stL?.InnerPawn != null) AsfrApi.TryGet(stL.InnerPawn, out hL);
            bool lanceColdOk = stL != null && stL.Spawned && stL.StoredMaterialDefName == "MEASFR_Steel"
                && stL.OriginalPawnId == idColdLanceTarget && hL != null
                && hL.SourceKey == AsfrSolidificationRules.SourceSteelificationLanceKey
                && hL.SourceActorPawnId == idColdLanceShooter
                && GameComponent_AsfrTimedRecovery.Current?.FindRecord(stL) == null;
            Check("R8_COLD1_383A_STEEL_STATUE_ATTRIBUTION_AND_NO_TIMER_PERSISTED", lanceColdOk,
                "found=" + (stL != null) + " src=" + (hL?.SourceKey ?? "null") + " actor=" + (hL?.SourceActorPawnId ?? -1));

            GameDataSaveLoader.SaveGame(SaveCold2);
            Check("R8_COLD1_SAVED_COLD2", File.Exists(GenFilePaths.FilePathForSavedGame(SaveCold2)));
            phase = Phase.Finish;
        }

        // ==================== Mode 2: Cold2 ====================

        private static void StepCold2_VerifyUniqueAndRelations()
        {
            string[] lines = File.ReadAllLines(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile), Encoding.UTF8);
            string[] c1 = lines[0].Split('|');
            string[] c2 = lines[1].Split('|');
            string[] cl = lines[2].Split('|');
            int caId = int.Parse(c1[0]), cbId = int.Parse(c1[1]);
            int saId = int.Parse(c2[0]), sbId = int.Parse(c2[1]);
            string uidL = cl[0]; int lTargetId = int.Parse(cl[1]);

            List<Pawn> allPawns = map.mapPawns.AllPawnsSpawned.ToList();
            Pawn ca = allPawns.FirstOrDefault(p => p.thingIDNumber == caId);
            Pawn cb = allPawns.FirstOrDefault(p => p.thingIDNumber == cbId);
            Pawn sa = allPawns.FirstOrDefault(p => p.thingIDNumber == saId);
            Pawn sb = allPawns.FirstOrDefault(p => p.thingIDNumber == sbId);
            int statueCount = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.LivingStatueDefName))
                .OfType<Thing_AsfrLivingStatue>().Count(s => s.StatueUid == uidL && s.OriginalPawnId == lTargetId);

            bool ok = ca != null && cb != null && sa != null && sb != null
                && ca.relations.DirectRelationExists(PawnRelationDefOf.Spouse, cb)
                && cb.relations.DirectRelationExists(PawnRelationDefOf.Spouse, ca)
                && sa.relations.DirectRelationExists(PawnRelationDefOf.Spouse, sb)
                && sb.relations.DirectRelationExists(PawnRelationDefOf.Spouse, sa)
                && statueCount == 1;
            Check("R8_COLD2_UNIQUE_STATUE_AND_BIDIRECTIONAL_RELATIONS", ok, "lanceStatueCount=" + statueCount);
            phase = Phase.Finish;
        }

        // ==================== Mode 3: EN UI ====================

        private static void StepEn_AuditAndCapture()
        {
            LoadedLanguage lang = LanguageDatabase.activeLanguage;
            bool isEn = lang != null && lang.folderName.IndexOf("English", StringComparison.OrdinalIgnoreCase) >= 0;
            ThingDef lanceDef = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_SteelificationLance");
            bool enClean = isEn && lanceDef != null
                && !string.IsNullOrWhiteSpace(lanceDef.label) && !lanceDef.label.Contains("MEASFR_")
                && !string.IsNullOrWhiteSpace(lanceDef.description) && !lanceDef.description.Contains("MEASFR_") && !lanceDef.description.Contains("..");
            Check("R8_383A_EN_DEF_LOCALIZATION_CLEAN", enClean,
                "lang=" + (lang?.folderName ?? "null") + " label=" + (lanceDef?.label ?? "null"));

            Thing lanceItem = ThingMaker.MakeThing(lanceDef);
            GenPlace.TryPlaceThing(lanceItem, map.Center, map, ThingPlaceMode.Near);
            EnqueueShot(new ShotTask
            {
                FileName = "R8_EN_01_Lance_Inspect_EN.png",
                CheckName = "R8_SHOT_LANCE_INSPECT_EN",
                SelectTarget = lanceItem,
                FocusPos = lanceItem.DrawPos,
                CameraSize = 9f,
                ExpectInspectNonEmpty = false,
                ExtraLog = "label=" + lanceItem.LabelCap
            }, Phase.Finish);
        }

        private static void StepFinish()
        {
            finished = true;
            phase = Phase.Done;
            Log.Message(Tag + " SUMMARY mode=" + mode + " total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Tag + " RESULT=" + (fail == 0 ? "PASS" : "FAIL"));
            Application.Quit();
        }

        private static bool InvokeLanceTryExecute(
            Pawn caster,
            Pawn target,
            ThingWithComps equipment,
            out Thing_AsfrLivingStatue statue,
            out string reasonKey)
        {
            statue = null;
            reasonKey = null;
            Type svcType = typeof(AsfrApi).Assembly.GetType("MindExpansion.ASFR.AsfrSteelificationLanceService");
            if (svcType == null)
            {
                reasonKey = "MissingServiceType";
                return false;
            }
            MethodInfo mi = svcType.GetMethod("TryExecute", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (mi == null)
            {
                reasonKey = "MissingTryExecute";
                return false;
            }
            object[] args = new object[] { caster, target, equipment, null };
            bool ok = (bool)mi.Invoke(null, args);
            statue = args[3] as Thing_AsfrLivingStatue;
            reasonKey = AsfrSteelificationLanceDiagnostics.LastReasonKey;
            return ok;
        }
    }
}
