using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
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
    /// Alpha.3 comprehensive deterministic verification suite (Phase 1 Tasks A-E + Phase 2 Task F):
    ///   -me-asfr-alpha3               : Full live suite covering Tasks A-F, real GetFloatMenuOptions,
    ///                                   wild forbid, CarryTracker drops, value rework, selling/precepts/
    ///                                   gifts, trader stock generation/buying/unsealing/killed-trader,
    ///                                   optional UI/map screenshots, and saving ME_ASFR_Alpha3.rws.
    ///   -me-asfr-alpha3-reload        : Cold reload of ME_ASFR_Alpha3.rws covering all 8 Section 9
    ///                                   save/reload invariants (caravan, TradeShip, Settlement restock,
    ///                                   pending join unseal, buyback anti-dup SoldSlave, pending carry
    ///                                   release, WorldPawnGC, ActiveByPawnId).
    ///   -me-asfr-alpha3-legacy-reload : Cold reload of a real alpha.2 save (ME_ASFR_Alpha2.rws) to verify
    ///                                   backward compatibility (zero forced forbid, zero gear strip,
    ///                                   default trade fields, clean MarketValue).
    /// </summary>
    public static class AsfrAlpha3Runner
    {
        public const string Prefix = "[ASFR-Alpha3] ";
        public const string ReloadPrefix = "[ASFR-Alpha3Reload] ";
        public const string LegacyPrefix = "[ASFR-Alpha3Legacy] ";
        public const string SaveName = "ME_ASFR_Alpha3";
        public const string MarkerFileName = "ME_ASFR_Alpha3.marker";
        public const string LegacySaveName = "ME_ASFR_Alpha2";

        private const int JobTimeoutTicks = 12000;
        private const float OverallTimeoutSeconds = 420f;

        private enum Phase
        {
            Idle,
            SetupAndTaskA,
            WaitAnimalReclaim,
            TaskBWildForbid,
            TaskCCarryDrop,
            TaskDValueRework,
            TaskEPlayerSellAndPrecepts,
            TaskFTraderStockAndBuy,
            WaitOrbitalDropPodLand,
            WaitBoughtHumanUnseal,
            WaitBuybackAnimalUnseal,
            PrepareColdReloadState,
            CaptureScreenshots,
            SaveAndQuit,
            Done
        }

        private enum ReloadPhase
        {
            Idle,
            VerifyLoaded,
            WaitPendingCarryRetry,
            WaitReloadedUnseal,
            VerifyDisposalAndGc,
            Done
        }

        private static bool active;
        private static bool finished;
        private static bool reloadMode;
        private static bool legacyMode;
        private static Phase phase;
        private static ReloadPhase reloadPhase;
        private static float startReal;
        private static int passCount;
        private static int failCount;
        private static int phaseStartTick;
        private static int lastHeartbeatTick;
        private static string screenshotDir;
        private static int screenshotStep;
        private static int screenshotWaitFrames;

        private static Map map;
        private static IntVec3 origin;
        private static Pawn worker;
        private static Pawn negotiator;
        private static Building stonecutterTable;

        // Task A live refs
        private static Thing_AsfrLivingStatue reclaimAnimalStatue;
        private static Pawn reclaimAnimalPawn;
        private static int reclaimAnimalBlocksBefore;

        // Task F live refs
        private static Thing_AsfrLivingStatue boughtHumanStatue;
        private static Pawn boughtHumanPawn;
        private static Thing_AsfrLivingStatue buybackAnimalStatue;
        private static Pawn buybackAnimalPawn;

        // Reload marker IDs
        private static int savedShipStatuePawnId = -1;
        private static int savedSettlementId = -1;
        private static int savedSettlementStatuePawnId = -1;
        private static int savedCaravanTraderPawnId = -1;
        private static int savedCaravanStatuePawnId = -1;
        private static int savedPendingBuyStatueId = -1;
        private static int savedPendingBuyPawnId = -1;
        private static int savedBuybackSoldStatueId = -1;
        private static int savedStillSoldShipStatuePawnId = -1;
        private static int savedSoldDepartedPawnId = -1;
        private static int savedPendingCarryStatueId = -1;
        private static int savedPendingCarryItemId = -1;
        private static int savedPendingCarryBlockedTick = -1;

        // Reload runtime refs
        private static Thing_AsfrLivingStatue reloadPendingCarryStatue;
        private static AsfrGearReleasePhase pendingCarryPhaseAtLoad;
        private static Thing_AsfrLivingStatue reloadPendingBuyStatue;
        private static Pawn reloadPendingBuyPawn;
        private static int reloadTicks;

        // Reflection helpers for internal hooks/fields
        private static readonly Type GearReleaseType = AccessTools.TypeByName("MindExpansion.ASFR.AsfrGearRelease");
        private static readonly PropertyInfo GearDropGateProp = GearReleaseType != null ? AccessTools.Property(GearReleaseType, "GearDropGateHook") : null;
        private static readonly PropertyInfo StockRollHookProp = AccessTools.Property(typeof(StockGenerator_AsfrLivingStatues), "RollOverrideHook");
        private static readonly PropertyInfo StockLastChanceProp = AccessTools.Property(typeof(StockGenerator_AsfrLivingStatues), "LastComputedEffectiveChance");
        private static readonly PropertyInfo FactoryFailHookProp = AccessTools.Property(typeof(AsfrLivingStatueOffMapFactory), "InjectPostPawnGenerationFailureHook");
        private static readonly PropertyInfo SoldSlaveCountProp = AccessTools.Property(typeof(AsfrTradeSettlement), "SoldSlaveSettledEventCount");
        private static readonly PropertyInfo PendingJoinCountProp = AccessTools.Property(typeof(AsfrTradeSettlement), "PendingJoinAppliedEventCount");
        private static readonly FieldInfo ActiveByPawnIdField = AccessTools.Field(typeof(Thing_AsfrLivingStatue), "ActiveByPawnId");
        private static readonly FieldInfo TradeShipThingsField = AccessTools.Field(typeof(TradeShip), "things");
        private static readonly MethodInfo WorldPawnGcCriticalMethod = AccessTools.Method(typeof(WorldPawnGC), "GetCriticalPawnReason");

        public static string SavePath { get { return GenFilePaths.FilePathForSavedGame(SaveName); } }
        public static string LegacySavePath { get { return GenFilePaths.FilePathForSavedGame(LegacySaveName); } }

        public static bool CanAutoLoadReload()
        {
            return File.Exists(SavePath)
                && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName));
        }

        public static bool CanAutoLoadLegacy()
        {
            return File.Exists(LegacySavePath);
        }

        public static void BeginLive()
        {
            Reset();
            active = true;
            reloadMode = false;
            legacyMode = false;
            phase = Phase.SetupAndTaskA;
            startReal = Time.realtimeSinceStartup;
            screenshotDir = ParseArgValue("-me-asfr-alpha3-shots=");
            Info("begin Alpha.3 Live suite; activeDLCs="
                + "Royalty=" + ModsConfig.RoyaltyActive
                + ",Ideology=" + ModsConfig.IdeologyActive
                + ",Biotech=" + ModsConfig.BiotechActive
                + ",Anomaly=" + ModsConfig.AnomalyActive
                + ",Odyssey=" + ModsConfig.OdysseyActive);
        }

        public static void BeginReload()
        {
            Reset();
            active = true;
            reloadMode = true;
            legacyMode = false;
            reloadPhase = ReloadPhase.VerifyLoaded;
            startReal = Time.realtimeSinceStartup;
        }

        public static void BeginLegacyReload()
        {
            Reset();
            active = true;
            reloadMode = false;
            legacyMode = true;
            startReal = Time.realtimeSinceStartup;
        }

        private static void Reset()
        {
            active = false;
            finished = false;
            phase = Phase.Idle;
            reloadPhase = ReloadPhase.Idle;
            passCount = 0;
            failCount = 0;
            phaseStartTick = 0;
            lastHeartbeatTick = 0;
            screenshotDir = null;
            screenshotStep = 0;
            screenshotWaitFrames = 0;
            map = null;
            worker = null;
            negotiator = null;
            stonecutterTable = null;
            reclaimAnimalStatue = null;
            reclaimAnimalPawn = null;
            boughtHumanStatue = null;
            boughtHumanPawn = null;
            buybackAnimalStatue = null;
            buybackAnimalPawn = null;
            reloadPendingCarryStatue = null;
            pendingCarryPhaseAtLoad = default(AsfrGearReleasePhase);
            reloadPendingBuyStatue = null;
            reloadPendingBuyPawn = null;
            reloadTicks = 0;
            SetGearDropGate(null);
            SetStockRollHook(null);
            SetFactoryFailHook(null);
        }

        public static void OnColdLoaded()
        {
            if (legacyMode)
            {
                reloadTicks = 0;
                return;
            }

            if (reloadMode)
            {
                LoadMarker();
                Map loadedMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                if (loadedMap != null && savedPendingCarryStatueId > 0)
                {
                    Thing_AsfrLivingStatue pc = loadedMap.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>()
                        .FirstOrDefault(s => s.thingIDNumber == savedPendingCarryStatueId);
                    pendingCarryPhaseAtLoad = pc != null ? pc.GearReleasePhase : default(AsfrGearReleasePhase);
                }
                reloadPhase = ReloadPhase.VerifyLoaded;
                reloadTicks = 0;
            }
        }

        public static void Update()
        {
            if (!active || finished)
            {
                return;
            }

            if (Time.realtimeSinceStartup - startReal > OverallTimeoutSeconds)
            {
                Fail("OVERALL_TIMEOUT phase=" + phase + " reloadPhase=" + reloadPhase);
                Finish();
                return;
            }

            if (!reloadMode && !legacyMode && phase == Phase.CaptureScreenshots)
            {
                StepScreenshots();
            }
        }

        public static void Tick()
        {
            if (!active || finished)
            {
                return;
            }

            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }

            if (legacyMode)
            {
                reloadTicks++;
                if (reloadTicks >= 5)
                {
                    RunLegacyAlpha2Check();
                }
                return;
            }

            if (reloadMode)
            {
                TickReload();
                return;
            }

            TickLive();
        }

        private static void TickLive()
        {
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (now - lastHeartbeatTick >= 500)
            {
                lastHeartbeatTick = now;
                Info("heartbeat phase=" + phase + " tick=" + now + " pass=" + passCount + " fail=" + failCount);
            }

            try
            {
                switch (phase)
                {
                    case Phase.SetupAndTaskA:
                        RunSetupAndTaskA();
                        break;
                    case Phase.WaitAnimalReclaim:
                        PollAnimalReclaim();
                        break;
                    case Phase.TaskBWildForbid:
                        RunTaskBWildForbid();
                        break;
                    case Phase.TaskCCarryDrop:
                        RunTaskCCarryDrop();
                        break;
                    case Phase.TaskDValueRework:
                        RunTaskDValueRework();
                        break;
                    case Phase.TaskEPlayerSellAndPrecepts:
                        RunTaskEPlayerSellAndPrecepts();
                        break;
                    case Phase.TaskFTraderStockAndBuy:
                        RunTaskFTraderStockAndBuy();
                        break;
                    case Phase.WaitOrbitalDropPodLand:
                        PollOrbitalDropPodLand();
                        break;
                    case Phase.WaitBoughtHumanUnseal:
                        PollBoughtHumanUnseal();
                        break;
                    case Phase.WaitBuybackAnimalUnseal:
                        PollBuybackAnimalUnseal();
                        break;
                    case Phase.PrepareColdReloadState:
                        RunPrepareColdReloadState();
                        break;
                    case Phase.CaptureScreenshots:
                        // Driven by Update()
                        break;
                    case Phase.SaveAndQuit:
                        RunSaveAndQuit();
                        break;
                }
            }
            catch (Exception ex)
            {
                Fail("EXCEPTION in " + phase + ": " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        // =========================================================================
        // Setup + Task A: Animal Reclamation FloatMenuOptions & Real Job Execution
        // =========================================================================
        private static void RunSetupAndTaskA()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null)
            {
                return;
            }

            origin = map.Center;
            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned.ToList();
            worker = colonists.FirstOrDefault(IsCapableCraftAndSocial);
            if (worker == null)
            {
                worker = GenerateCapableAdultColonist(map, origin + new IntVec3(1, 0, 0));
            }

            negotiator = colonists.FirstOrDefault(p => p != worker && IsCapableCraftAndSocial(p));
            if (negotiator == null)
            {
                negotiator = GenerateCapableAdultColonist(map, origin + new IntVec3(2, 0, 0));
            }

            EnsureCapableWorker(worker);
            EnsureCapableWorker(negotiator);

            // Clear a generous flat work plaza around origin inside Home area
            for (int dx = -12; dx <= 12; dx++)
            {
                for (int dz = -12; dz <= 12; dz++)
                {
                    IntVec3 c = origin + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    ClearCellForTest(c);
                    if (dx >= -6 && dx <= 6 && dz >= -6 && dz <= 6)
                    {
                        map.areaManager.Home[c] = true;
                    }
                    else
                    {
                        map.areaManager.Home[c] = false;
                    }
                }
            }

            // Ensure Research for unsealing is finished
            ResearchProjectDef unsealResearch = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ResearchDefName);
            if (unsealResearch != null && !unsealResearch.IsFinished && Find.ResearchManager != null)
            {
                Find.ResearchManager.FinishProject(unsealResearch, false, null, false);
            }

            // Remove any existing TableStonecutter on map first to test "no station" disabled reason
            foreach (Building b in map.listerBuildings.AllBuildingsColonistOfDef(
                DefDatabase<ThingDef>.GetNamed("TableStonecutter")).ToList())
            {
                b.Destroy(DestroyMode.Vanish);
            }

            // Create animal statue (Muffalo, Marble) inside home area
            reclaimAnimalPawn = SpawnAnimal("Muffalo", origin + new IntVec3(2, 0, 0), Faction.OfPlayer);
            reclaimAnimalStatue = MaterializeNow(reclaimAnimalPawn, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            Check(reclaimAnimalStatue != null && reclaimAnimalStatue.Spawned, "TASK_A_ANIMAL_STATUE_CREATED");
            reclaimAnimalStatue.SetForbidden(false, false);

            // A2a: No TableStonecutter -> real GetFloatMenuOptions must show disabled option with NoStation
            List<FloatMenuOption> optsNoBench = reclaimAnimalStatue.GetFloatMenuOptions(worker).ToList();
            FloatMenuOption noBenchOpt = FindReclaimOption(optsNoBench);
            Check(noBenchOpt != null && noBenchOpt.Disabled, "TASK_A_MENU_DISABLED_NO_STONECUTTER",
                "label=" + (noBenchOpt != null ? noBenchOpt.Label : "null"));

            // Build TableStonecutter
            ThingDef stonecutterDef = DefDatabase<ThingDef>.GetNamed("TableStonecutter");
            stonecutterTable = (Building)GenSpawn.Spawn(
                ThingMaker.MakeThing(stonecutterDef, ThingDefOf.WoodLog),
                origin + new IntVec3(-2, 0, 2),
                map,
                Rot4.South);
            stonecutterTable.SetFaction(Faction.OfPlayer);
            ClearCellForTest(stonecutterTable.InteractionCell);

            // A2b: Worker Crafting disabled -> disabled option
            int origCraftPrio = worker.workSettings.GetPriority(WorkTypeDefOf.Crafting);
            worker.workSettings.SetPriority(WorkTypeDefOf.Crafting, 0);
            FloatMenuOption noCraftOpt = FindReclaimOption(reclaimAnimalStatue.GetFloatMenuOptions(worker).ToList());
            Check(noCraftOpt != null && noCraftOpt.Disabled, "TASK_A_MENU_DISABLED_CRAFTING_OFF",
                "label=" + (noCraftOpt != null ? noCraftOpt.Label : "null"));
            worker.workSettings.SetPriority(WorkTypeDefOf.Crafting, Math.Max(1, origCraftPrio));

            // A2c: Forbidden statue -> disabled option
            reclaimAnimalStatue.SetForbidden(true, false);
            FloatMenuOption forbOpt = FindReclaimOption(reclaimAnimalStatue.GetFloatMenuOptions(worker).ToList());
            Check(forbOpt != null && forbOpt.Disabled, "TASK_A_MENU_DISABLED_FORBIDDEN",
                "label=" + (forbOpt != null ? forbOpt.Label : "null"));
            reclaimAnimalStatue.SetForbidden(false, false);

            // A2d: On display stand -> disabled option
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.DisplayStandDefName);
            Building_AsfrDisplayStand tempStand = (Building_AsfrDisplayStand)GenSpawn.Spawn(
                ThingMaker.MakeThing(standDef, DefDatabase<ThingDef>.GetNamed("BlocksMarble")),
                origin + new IntVec3(4, 0, 2),
                map,
                Rot4.South);
            tempStand.SetFaction(Faction.OfPlayer);
            reclaimAnimalStatue.Position = tempStand.Position;
            tempStand.BindDisplayedStatue(reclaimAnimalStatue, "Alpha3Test");
            FloatMenuOption standOpt = FindReclaimOption(reclaimAnimalStatue.GetFloatMenuOptions(worker).ToList());
            Check(standOpt != null && standOpt.Disabled, "TASK_A_MENU_DISABLED_ON_STAND",
                "label=" + (standOpt != null ? standOpt.Label : "null"));
            tempStand.ReleaseDisplayedStatue();
            reclaimAnimalStatue.Position = origin + new IntVec3(2, 0, 0);
            tempStand.Destroy(DestroyMode.Vanish);

            // A2e: Unseal queued -> disabled option
            reclaimAnimalStatue.UnsealDesignated = true;
            FloatMenuOption unsealOpt = FindReclaimOption(reclaimAnimalStatue.GetFloatMenuOptions(worker).ToList());
            Check(unsealOpt != null && unsealOpt.Disabled, "TASK_A_MENU_DISABLED_UNSEAL_QUEUED",
                "label=" + (unsealOpt != null ? unsealOpt.Label : "null"));
            reclaimAnimalStatue.UnsealDesignated = false;

            // A5: Human adult statue still shows reclaim option (no regression)
            Pawn adultHuman = GenerateAdultColonist(map, origin + new IntVec3(3, 0, -2));
            Thing_AsfrLivingStatue adultHumanStatue = MaterializeNow(adultHuman, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            adultHumanStatue.SetForbidden(false, false);
            FloatMenuOption humanOpt = FindReclaimOption(adultHumanStatue.GetFloatMenuOptions(worker).ToList());
            Check(humanOpt != null && !humanOpt.Disabled, "TASK_A_HUMAN_STATUE_RECLAIM_PRESENT",
                "label=" + (humanOpt != null ? humanOpt.Label : "null"));

            // A6: Ineligible subjects (insect, child if Biotech, mech if Biotech) have NO reclaim option
            // Test insect (Megascarab) wrapped via low-level check
            Pawn insect = PawnGenerator.GeneratePawn(PawnKindDefOf.Megascarab, null);
            Check(!AsfrReclamationRules.IsReclamationSubjectKindEligible(insect), "TASK_A_INSECT_EXCLUDED");
            insect.Destroy(DestroyMode.Vanish);

            if (ModsConfig.BiotechActive)
            {
                PawnGenerationRequest childReq = new PawnGenerationRequest(
                    PawnKindDefOf.Colonist,
                    Faction.OfPlayer,
                    PawnGenerationContext.NonPlayer,
                    -1,
                    forceGenerateNewPawn: true);
                childReq.FixedBiologicalAge = 8f;
                childReq.AllowedDevelopmentalStages = DevelopmentalStage.Child;
                Pawn child = PawnGenerator.GeneratePawn(childReq);
                GenSpawn.Spawn(child, origin + new IntVec3(4, 0, -2), map);
                Thing_AsfrLivingStatue childStatue = MaterializeNow(child, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
                if (childStatue != null)
                {
                    childStatue.SetForbidden(false, false);
                    FloatMenuOption childOpt = FindReclaimOption(childStatue.GetFloatMenuOptions(worker).ToList());
                    Check(childOpt == null, "TASK_A_CHILD_NO_RECLAIM_MENU");
                    childStatue.Destroy(DestroyMode.Vanish);
                }

                PawnKindDef lifterKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Mech_Lifter");
                if (lifterKind != null)
                {
                    Pawn mech = PawnGenerator.GeneratePawn(lifterKind, Faction.OfPlayer);
                    Check(!AsfrReclamationRules.IsReclamationSubjectKindEligible(mech), "TASK_A_MECH_EXCLUDED");
                    mech.Destroy(DestroyMode.Vanish);
                }
            }

            // A1 + A3 + A4: Animal statue real GetFloatMenuOptions -> enabled -> invoke action -> confirm dialog -> execute real Job!
            List<FloatMenuOption> optsReady = reclaimAnimalStatue.GetFloatMenuOptions(worker).ToList();
            FloatMenuOption readyOpt = FindReclaimOption(optsReady);
            Check(readyOpt != null && !readyOpt.Disabled && readyOpt.action != null,
                "TASK_A_ANIMAL_MENU_ENABLED_REAL",
                "label=" + (readyOpt != null ? readyOpt.Label : "null"));

            reclaimAnimalBlocksBefore = CountMapThings(DefDatabase<ThingDef>.GetNamed("BlocksMarble"));

            // Trigger real menu action, which opens Dialog_MessageBox confirmation, then click confirm!
            int windowCountBefore = Find.WindowStack.Count;
            readyOpt.action();
            Dialog_MessageBox confirmDlg = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
            Check(confirmDlg != null && confirmDlg.buttonAAction != null, "TASK_A_CONFIRM_DIALOG_OPENED",
                "windowsBefore=" + windowCountBefore + " after=" + Find.WindowStack.Count);
            if (confirmDlg != null && confirmDlg.buttonAAction != null)
            {
                confirmDlg.buttonAAction();
                confirmDlg.Close(false);
            }

            bool jobStarted = worker.CurJobDef != null
                && worker.CurJobDef.defName == AsfrSolidificationRules.ReclaimStatueJobDefName;
            Check(jobStarted, "TASK_A_REAL_RECLAIM_JOB_STARTED",
                "curJob=" + (worker.CurJobDef != null ? worker.CurJobDef.defName : "null"));

            phase = Phase.WaitAnimalReclaim;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        private static void PollAnimalReclaim()
        {
            if (reclaimAnimalStatue == null || reclaimAnimalStatue.Destroyed)
            {
                int blocksAfter = CountMapThings(DefDatabase<ThingDef>.GetNamed("BlocksMarble"));
                Check(blocksAfter > reclaimAnimalBlocksBefore, "TASK_A_ANIMAL_BLOCKS_PRODUCED",
                    "before=" + reclaimAnimalBlocksBefore + " after=" + blocksAfter);
                Check(reclaimAnimalPawn != null && reclaimAnimalPawn.Dead, "TASK_A_INNER_ANIMAL_DEAD");
                Check(!Thing_AsfrLivingStatue.IsPawnMaterialized(reclaimAnimalPawn), "TASK_A_NOT_MATERIALIZED_AFTER_RECLAIM");
                phase = Phase.TaskBWildForbid;
                phaseStartTick = Find.TickManager.TicksGame;
                return;
            }

            if (Find.TickManager.TicksGame - phaseStartTick > JobTimeoutTicks)
            {
                Fail("TASK_A_RECLAIM_TIMEOUT workerJob=" + (worker.CurJobDef != null ? worker.CurJobDef.defName : "null"));
                phase = Phase.TaskBWildForbid;
                phaseStartTick = Find.TickManager.TicksGame;
            }
        }

        // =========================================================================
        // Task B: Wild New Statues Default Forbid
        // =========================================================================
        private static void RunTaskBWildForbid()
        {
            IntVec3 outsideHome = origin + new IntVec3(10, 0, 0);
            IntVec3 insideHome = origin + new IntVec3(0, 0, -3);
            map.areaManager.Home[outsideHome] = false;
            map.areaManager.Home[insideHome] = true;

            // B1: Wild non-player animal outside home -> forbidden
            Pawn wildAnimal = SpawnAnimal("Muffalo", outsideHome, null);
            Thing_AsfrLivingStatue sWildAnimal = MaterializeNow(wildAnimal, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            Check(sWildAnimal != null && sWildAnimal.IsForbidden(Faction.OfPlayer), "TASK_B_WILD_ANIMAL_OUTSIDE_FORBIDDEN");

            // B2: Non-player human raider outside home -> forbidden
            Faction hostile = FindNonPlayerHumanFaction();
            Pawn raiderOutside = GenerateNonPlayerHuman(map, outsideHome + new IntVec3(0, 0, 1), hostile);
            Thing_AsfrLivingStatue sRaiderOut = MaterializeNow(raiderOutside, "MEASFR_Steel", AsfrSolidificationRules.SourceSteelificationLanceKey);
            Check(sRaiderOut != null && sRaiderOut.IsForbidden(Faction.OfPlayer), "TASK_B_NONPLAYER_HUMAN_OUTSIDE_FORBIDDEN");

            // B3: Non-player from flora INSIDE/edge of home -> forbidden
            Pawn floraWildAnimal = SpawnAnimal("Hare", insideHome, null);
            Thing_AsfrLivingStatue sFloraInHome = MaterializeNow(floraWildAnimal, "MEASFR_Marble", AsfrSolidificationRules.SourceFloraKey);
            Check(sFloraInHome != null && sFloraInHome.IsForbidden(Faction.OfPlayer), "TASK_B_FLORA_NONPLAYER_EDGE_HOME_FORBIDDEN");

            // B4: Player-related objects (colonist, prisoner, tamed animal) outside home even from flora -> ALLOWED
            Pawn tamedOutside = SpawnAnimal("Muffalo", outsideHome + new IntVec3(0, 0, -1), Faction.OfPlayer);
            Thing_AsfrLivingStatue sTamedOut = MaterializeNow(tamedOutside, "MEASFR_Marble", AsfrSolidificationRules.SourceFloraKey);
            Check(sTamedOut != null && !sTamedOut.IsForbidden(Faction.OfPlayer), "TASK_B_TAMED_ANIMAL_OUTSIDE_ALLOWED");

            Pawn prisonerOutside = GenerateNonPlayerHuman(map, outsideHome + new IntVec3(0, 0, 2), hostile);
            prisonerOutside.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            Thing_AsfrLivingStatue sPrisonerOut = MaterializeNow(prisonerOutside, "MEASFR_Marble", AsfrSolidificationRules.SourceFloraKey);
            Check(sPrisonerOut != null && !sPrisonerOut.IsForbidden(Faction.OfPlayer), "TASK_B_PRISONER_OUTSIDE_ALLOWED");

            Pawn colonistOutside = GenerateAdultColonist(map, outsideHome + new IntVec3(0, 0, -2));
            Thing_AsfrLivingStatue sColonistOut = MaterializeNow(colonistOutside, "MEASFR_Marble", AsfrSolidificationRules.SourceFloraKey);
            Check(sColonistOut != null && !sColonistOut.IsForbidden(Faction.OfPlayer), "TASK_B_COLONIST_OUTSIDE_ALLOWED");

            // B5: Non-player inside home from player catalyst -> ALLOWED
            Pawn raiderInHome = GenerateNonPlayerHuman(map, insideHome + new IntVec3(1, 0, 0), hostile);
            Thing_AsfrLivingStatue sRaiderInHome = MaterializeNow(raiderInHome, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            Check(sRaiderInHome != null && !sRaiderInHome.IsForbidden(Faction.OfPlayer), "TASK_B_NONPLAYER_INSIDE_CATALYST_ALLOWED");

            // B6: SOS source outside home -> ALLOWED
            Pawn sosPawn = GenerateNonPlayerHuman(map, outsideHome + new IntVec3(1, 0, 0), hostile);
            Thing_AsfrLivingStatue sSos = MaterializeNow(sosPawn, "MEASFR_Marble", AsfrSosRules.SourceKey);
            Check(sSos != null && !sSos.IsForbidden(Faction.OfPlayer), "TASK_B_SOS_SOURCE_ALLOWED");

            // B7: Unforbidding a wild statue makes it sellable
            sWildAnimal.SetForbidden(false, false);
            Check(!sWildAnimal.IsForbidden(Faction.OfPlayer), "TASK_B_UNFORBID_CLAIM_OK");

            // Cleanup temporary Task B statues
            DestroyTestStatueClean(sRaiderOut);
            DestroyTestStatueClean(sFloraInHome);
            DestroyTestStatueClean(sTamedOut);
            DestroyTestStatueClean(sPrisonerOut);
            DestroyTestStatueClean(sColonistOut);
            DestroyTestStatueClean(sRaiderInHome);
            DestroyTestStatueClean(sSos);
            DestroyTestStatueClean(sWildAnimal);

            phase = Phase.TaskCCarryDrop;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        // =========================================================================
        // Task C: Pawn_CarryTracker.CarriedThing Release
        // =========================================================================
        private static void RunTaskCCarryDrop()
        {
            IntVec3 spot = origin + new IntVec3(-4, 0, -4);

            // C1: Carrying stackable Steel x25
            Pawn p1 = GenerateAdultColonist(map, spot);
            Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
            steel.stackCount = 25;
            p1.carryTracker.TryStartCarry(steel, 25, false);
            int steelId = steel.thingIDNumber;
            Thing_AsfrLivingStatue st1 = MaterializeNow(p1, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            Check(st1 != null && p1.carryTracker.CarriedThing == null && steel.Spawned && steel.Map == map && steel.stackCount == 25,
                "TASK_C_STACKABLE_ITEM_DROPPED", "id=" + steelId + " spawned=" + steel.Spawned);
            DestroyTestStatueClean(st1);
            if (steel.Spawned) steel.Destroy(DestroyMode.Vanish);

            // C2: Carrying a Corpse
            Pawn deadAnimal = SpawnAnimal("Hare", spot, null);
            deadAnimal.Kill(null);
            Corpse corpse = deadAnimal.Corpse;
            Pawn p2 = GenerateAdultColonist(map, spot);
            p2.carryTracker.TryStartCarry(corpse, 1, false);
            Thing_AsfrLivingStatue st2 = MaterializeNow(p2, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            Check(st2 != null && p2.carryTracker.CarriedThing == null && corpse != null && corpse.Spawned && corpse.Map == map,
                "TASK_C_CORPSE_DROPPED");
            DestroyTestStatueClean(st2);
            if (corpse != null && corpse.Spawned) corpse.Destroy(DestroyMode.Vanish);

            // C3: Carrying a live Pawn
            Pawn carriedLive = SpawnAnimal("Hare", spot, Faction.OfPlayer);
            Pawn p3 = GenerateAdultColonist(map, spot);
            p3.carryTracker.TryStartCarry(carriedLive, 1, false);
            Thing_AsfrLivingStatue st3 = MaterializeNow(p3, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            Check(st3 != null && p3.carryTracker.CarriedThing == null && carriedLive.Spawned && carriedLive.Map == map && !carriedLive.Dead,
                "TASK_C_LIVE_PAWN_DROPPED");
            DestroyTestStatueClean(st3);
            if (carriedLive.Spawned) carriedLive.Destroy(DestroyMode.Vanish);

            // C4: Carrying another Thing_AsfrLivingStatue
            Pawn innerOther = SpawnAnimal("Hare", spot, Faction.OfPlayer);
            Thing_AsfrLivingStatue carriedStatue = MaterializeNow(innerOther, "MEASFR_Granite", AsfrSolidificationRules.SourceCatalystKey);
            carriedStatue.SetForbidden(false, false);
            Pawn p4 = GenerateAdultColonist(map, spot);
            p4.carryTracker.TryStartCarry(carriedStatue, 1, false);
            Thing_AsfrLivingStatue st4 = MaterializeNow(p4, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            Check(st4 != null && p4.carryTracker.CarriedThing == null && carriedStatue.Spawned && carriedStatue.HasInnerPawn && ReferenceEquals(carriedStatue.InnerPawn, innerOther),
                "TASK_C_OTHER_STATUE_DROPPED");
            DestroyTestStatueClean(st4);
            DestroyTestStatueClean(carriedStatue);

            // C5: Carrying questTags item -> RETAINED
            Pawn p5 = GenerateAdultColonist(map, spot);
            Thing questSteel = ThingMaker.MakeThing(ThingDefOf.Steel);
            questSteel.stackCount = 5;
            questSteel.questTags = new List<string> { "Alpha3_TestQuestTag" };
            p5.carryTracker.TryStartCarry(questSteel, 5, false);
            Thing_AsfrLivingStatue st5 = MaterializeNow(p5, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            Check(st5 != null && ReferenceEquals(p5.carryTracker.CarriedThing, questSteel) && !questSteel.Spawned,
                "TASK_C_QUEST_TAG_RETAINED");
            DestroyTestStatueClean(st5);

            // C6: Carrying destroyOnDrop item -> RETAINED (not destroyed)
            ThingDef destroyOnDropDef = DefDatabase<ThingDef>.AllDefsListForReading
                .FirstOrDefault(d => d != null && d.category == ThingCategory.Item && d.destroyOnDrop && !d.MadeFromStuff);
            if (destroyOnDropDef != null)
            {
                Pawn p6 = GenerateAdultColonist(map, spot);
                Thing dodThing = ThingMaker.MakeThing(destroyOnDropDef);
                p6.carryTracker.TryStartCarry(dodThing, 1, false);
                Thing_AsfrLivingStatue st6 = MaterializeNow(p6, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
                Check(st6 != null && !dodThing.Destroyed && ReferenceEquals(p6.carryTracker.CarriedThing, dodThing),
                    "TASK_C_DESTROY_ON_DROP_RETAINED", "def=" + destroyOnDropDef.defName);
                DestroyTestStatueClean(st6);
            }
            else
            {
                // Fallback synthetic ThingDef with destroyOnDrop=true for check
                ThingDef synthetic = new ThingDef { defName = "ASFR_TestDod", category = ThingCategory.Item, destroyOnDrop = true };
                Thing synthThing = new ThingWithComps { def = synthetic, stackCount = 1 };
                bool eligible = (bool)AccessTools.Method(GearReleaseType, "IsEligible").Invoke(null, new object[] { synthThing, worker, "carry" });
                Check(!eligible, "TASK_C_DESTROY_ON_DROP_RETAINED_SYNTH");
            }

            // C7: Blocked drop -> materialization STILL succeeds, Pending -> unblock -> retries & drops ONCE
            Pawn p7 = GenerateAdultColonist(map, spot);
            Thing retrySteel = ThingMaker.MakeThing(ThingDefOf.Silver);
            retrySteel.stackCount = 17;
            p7.carryTracker.TryStartCarry(retrySteel, 17, false);
            SetGearDropGate((thing, src) => false);
            Thing_AsfrLivingStatue st7 = MaterializeNow(p7, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            Check(st7 != null && st7.Spawned && st7.GearReleasePhase == AsfrGearReleasePhase.Pending
                && ReferenceEquals(p7.carryTracker.CarriedThing, retrySteel) && !retrySteel.Spawned,
                "TASK_C_PENDING_ON_BLOCKED_DROP");
            SetGearDropGate(null);
            bool retried = st7.TryContinuePendingGearRelease();
            Check(retried && st7.GearReleasePhase == AsfrGearReleasePhase.Completed
                && p7.carryTracker.CarriedThing == null && retrySteel.Spawned && retrySteel.stackCount == 17,
                "TASK_C_PENDING_RETRY_DROPS_ONCE");
            // Calling retry again must be a clean no-op without cloning
            bool secondRetry = st7.TryContinuePendingGearRelease();
            Check(!secondRetry && retrySteel.stackCount == 17, "TASK_C_NO_DUPLICATE_ON_SECOND_RETRY");
            DestroyTestStatueClean(st7);
            if (retrySteel.Spawned) retrySteel.Destroy(DestroyMode.Vanish);

            phase = Phase.TaskDValueRework;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        // =========================================================================
        // Task D: Statue Value Rework & Info Disclosure
        // =========================================================================
        private static void RunTaskDValueRework()
        {
            IntVec3 spot = origin + new IntVec3(-3, 0, -2);

            // Pure formula sanity checks
            AsfrStatueValueBreakdown pureHumanFull = AsfrStatueValueRules.ComputePure(268f, 1400f, false, 0f, 180, 180);
            Check(Mathf.Abs(pureHumanFull.finalEstimatedValue - 1108f) < 0.01f, "TASK_D_PURE_HUMAN_FORMULA",
                "val=" + pureHumanFull.finalEstimatedValue);
            AsfrStatueValueBreakdown pureAnimalFull = AsfrStatueValueRules.ComputePure(268f, 400f, true, 0f, 180, 180);
            Check(Mathf.Abs(pureAnimalFull.finalEstimatedValue - 568f) < 0.01f, "TASK_D_PURE_ANIMAL_FORMULA",
                "val=" + pureAnimalFull.finalEstimatedValue);
            AsfrStatueValueBreakdown pureLowHp = AsfrStatueValueRules.ComputePure(200f, 1000f, false, 100f, 18, 180);
            Check(Mathf.Abs(pureLowHp.durabilityFactor - 0.35f) < 0.001f
                && Mathf.Abs(pureLowHp.finalEstimatedValue - (200f + 600f + 75f) * 0.35f) < 0.1f,
                "TASK_D_PURE_DURABILITY_FLOOR_035", "dur=" + pureLowHp.durabilityFactor);

            // Live statues: High-skill bionic human vs low-skill human vs animal of SAME Marble material
            Pawn highHuman = GenerateAdultColonist(map, spot);
            foreach (SkillRecord sr in highHuman.skills.skills) sr.Level = 16;
            HediffDef bionicArm = DefDatabase<HediffDef>.GetNamedSilentFail("BionicArm");
            if (bionicArm != null)
            {
                BodyPartRecord arm = highHuman.RaceProps.body.AllParts.FirstOrDefault(p => p.def.defName == "Arm");
                if (arm != null) highHuman.health.AddHediff(bionicArm, arm);
            }
            highHuman.apparel.DestroyAll();
            highHuman.equipment.DestroyAllEquipment();
            highHuman.inventory.DestroyAll();
            Thing_AsfrLivingStatue stHigh = MaterializeNow(highHuman, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);

            Pawn lowHuman = GenerateAdultColonist(map, spot + new IntVec3(1, 0, 0));
            foreach (SkillRecord sr in lowHuman.skills.skills) sr.Level = 1;
            lowHuman.apparel.DestroyAll();
            lowHuman.equipment.DestroyAllEquipment();
            lowHuman.inventory.DestroyAll();
            Thing_AsfrLivingStatue stLow = MaterializeNow(lowHuman, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);

            Pawn animal = SpawnAnimal("Muffalo", spot + new IntVec3(2, 0, 0), Faction.OfPlayer);
            Thing_AsfrLivingStatue stAnimal = MaterializeNow(animal, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);

            AsfrStatueValueBreakdown bHigh = AsfrStatueValueRules.ComputeBreakdown(stHigh);
            AsfrStatueValueBreakdown bLow = AsfrStatueValueRules.ComputeBreakdown(stLow);
            AsfrStatueValueBreakdown bAnim = AsfrStatueValueRules.ComputeBreakdown(stAnimal);

            Check(stHigh.MarketValue > stLow.MarketValue && bHigh.innerPawnRawValue > bLow.innerPawnRawValue,
                "TASK_D_SKILL_IMPLANT_VALUE_DIFF",
                "high=" + stHigh.MarketValue + " low=" + stLow.MarketValue);
            Check(bHigh.residualGearRawValue == 0f && bHigh.residualGearContribution == 0f,
                "TASK_D_BIONIC_NOT_DOUBLE_COUNTED_AS_GEAR");
            Check(Mathf.Abs(bHigh.subjectFactor - 0.60f) < 0.001f && Mathf.Abs(bAnim.subjectFactor - 0.75f) < 0.001f,
                "TASK_D_SUBJECT_FACTORS_60_75");

            // Damage durability floor check: damage stLow to 10% HP -> factor must be clamped at 0.35
            float fullMv = stLow.MarketValue;
            stLow.HitPoints = Math.Max(1, Mathf.RoundToInt(stLow.EffectiveMaxHitPoints * 0.10f));
            float damagedDur = AsfrStatueValueRules.GetDurabilityMarketValueFactor(stLow);
            float damagedMv = stLow.MarketValue;
            Check(Mathf.Abs(damagedDur - 0.35f) < 0.001f && damagedMv >= fullMv * 0.33f && damagedMv <= fullMv * 0.38f,
                "TASK_D_LIVE_DURABILITY_FLOOR_035",
                "full=" + fullMv + " damaged=" + damagedMv + " dur=" + damagedDur);
            stLow.HitPoints = stLow.EffectiveMaxHitPoints;

            // Retained gear check (quest-tagged silver x200 stays inside innerPawn): counted ONCE at x0.75
            Thing retainedSilver = ThingMaker.MakeThing(ThingDefOf.Silver);
            retainedSilver.stackCount = 200;
            retainedSilver.questTags = new List<string> { "Alpha3_ValueGear" };
            lowHuman.inventory.innerContainer.TryAdd(retainedSilver, false);
            AsfrStatueValueBreakdown bWithGear = AsfrStatueValueRules.ComputeBreakdown(stLow);
            Check(Mathf.Abs(bWithGear.residualGearRawValue - 200f) < 0.5f
                && Mathf.Abs(bWithGear.residualGearContribution - 150f) < 0.5f,
                "TASK_D_RETAINED_GEAR_075",
                "raw=" + bWithGear.residualGearRawValue + " contrib=" + bWithGear.residualGearContribution);

            // WealthWatcher consistency: WealthItemsFilter excludes Thing_AsfrLivingStatue inner items
            map.wealthWatcher.ForceRecount();
            float wealthWithStatue = map.wealthWatcher.WealthItems;
            float mvBeforeDestroy = stLow.MarketValue;
            DestroyTestStatueClean(stLow);
            map.wealthWatcher.ForceRecount();
            float wealthWithoutStatue = map.wealthWatcher.WealthItems;
            float delta = wealthWithStatue - wealthWithoutStatue;
            Check(Mathf.Abs(delta - mvBeforeDestroy) < 2f, "TASK_D_WEALTH_NO_DOUBLE_COUNT",
                "delta=" + delta + " mv=" + mvBeforeDestroy);

            // Info disclosure + Unwaveringly Loyal display (must use a non-player pawn, because
            // vanilla Pawn_GuestTracker.Recruitable is always true for player-faction colonists)
            Faction loyalFac = FindNonPlayerHumanFaction();
            Pawn loyalVictim = GenerateNonPlayerHuman(map, spot + new IntVec3(0, 0, 2), loyalFac);
            loyalVictim.apparel.DestroyAll();
            loyalVictim.equipment.DestroyAllEquipment();
            loyalVictim.inventory.DestroyAll();
            loyalVictim.guest.Recruitable = false;
            Thing_AsfrLivingStatue stLoyal = MaterializeNow(loyalVictim, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            string detailedDesc = stLoyal.DescriptionDetailed;
            List<StatDrawEntry> specialStats = stLoyal.SpecialDisplayStats().ToList();
            string loyalShort = MindExpansionText.T("MEASFR_TradeInfo_UnwaveringlyLoyalShort");
            Check(stLoyal.IsInnerPawnUnwaveringlyLoyal
                && detailedDesc.Contains(loyalShort)
                && specialStats.Any(s => s.ValueString != null && s.ValueString.Contains(loyalShort)),
                "TASK_D_UNWAVERINGLY_LOYAL_DISCLOSED");
            DestroyTestStatueClean(stLoyal);

            DestroyTestStatueClean(stHigh);
            DestroyTestStatueClean(stAnimal);

            phase = Phase.TaskEPlayerSellAndPrecepts;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        // =========================================================================
        // Task E: Player Selling, Trader Pools, Precepts, Gifts, Buyback, Disposal
        // =========================================================================
        private static void RunTaskEPlayerSellAndPrecepts()
        {
            ThingDef statueDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.LivingStatueDefName);

            // E1: Tag, stealable, Art exclusion, quest reward exclusion, trader pools
            Check(statueDef.tradeability == Tradeability.All
                && statueDef.tradeNeverStack
                && !statueDef.genericMarketSellable
                && !statueDef.stealable
                && statueDef.tradeTags != null
                && statueDef.tradeTags.Contains(AsfrTradeRules.LivingStatueTradeTag)
                && !statueDef.tradeTags.Contains("Art")
                && Mathf.Abs(statueDef.GetStatValueAbstract(StatDefOf.SellPriceFactor) - 1.1f) < 0.001f,
                "TASK_E_STATUE_DEF_CONSTRAINTS");

            // Allowed buyer TraderKindDefs (exactly 5, including Caravan_Neolithic_Slaver)
            string[] allowedTraders =
            {
                "Orbital_Exotic",
                "Base_Outlander_Standard",
                "Orbital_PirateMerchant",
                "Caravan_Outlander_PirateMerchant",
                "Caravan_Neolithic_Slaver"
            };
            foreach (string defName in allowedTraders)
            {
                TraderKindDef tk = DefDatabase<TraderKindDef>.GetNamedSilentFail(defName);
                Check(tk != null && tk.WillTrade(statueDef), "TASK_E_TRADER_WILL_BUY_" + defName);
            }

            // Fix1: Explicit Neolithic Slaver checks (buy-only tag present, NO stock generator)
            TraderKindDef slaverDef = DefDatabase<TraderKindDef>.GetNamedSilentFail("Caravan_Neolithic_Slaver");
            bool slaverHasBuyTag = slaverDef != null
                && slaverDef.stockGenerators != null
                && slaverDef.stockGenerators.OfType<StockGenerator_BuyTradeTag>()
                    .Any(g => g.tag == AsfrTradeRules.LivingStatueTradeTag);
            Check(slaverHasBuyTag, "TASK_E_NEOLITHIC_SLAVER_BUY_TAG_PRESENT");

            bool slaverHasStockGen = slaverDef != null
                && slaverDef.stockGenerators != null
                && slaverDef.stockGenerators.OfType<StockGenerator_AsfrLivingStatues>().Any();
            bool slaverGeneratesAnyStatue = false;
            if (slaverDef != null && slaverDef.stockGenerators != null)
            {
                foreach (StockGenerator sg in slaverDef.stockGenerators)
                {
                    if (sg is StockGenerator_AsfrLivingStatues || sg.HandlesThingDef(statueDef))
                    {
                        // StockGenerator_BuyTradeTag returns empty from GenerateThings; verify none generated
                        if (sg.GenerateThings(map.Tile, null).OfType<Thing_AsfrLivingStatue>().Any())
                        {
                            slaverGeneratesAnyStatue = true;
                        }
                    }
                }
            }
            Check(!slaverHasStockGen && !slaverGeneratesAnyStatue, "TASK_E_NEOLITHIC_SLAVER_NO_STOCK_GENERATOR");

            // Disallowed TraderKindDefs (10 excluded)
            string[] disallowedTraders =
            {
                "Orbital_BulkGoods",
                "Orbital_CombatSupplier",
                "Caravan_Outlander_BulkGoods",
                "Caravan_Outlander_CombatSupplier",
                "Caravan_Outlander_Exotic",
                "Base_Neolithic_Standard",
                "Caravan_Neolithic_BulkGoods",
                "Caravan_Neolithic_WarMerchant",
                "Caravan_Neolithic_ShamanMerchant",
                "Base_Empire_Standard"
            };
            foreach (string defName in disallowedTraders)
            {
                TraderKindDef tk = DefDatabase<TraderKindDef>.GetNamedSilentFail(defName);
                if (tk != null)
                {
                    Check(!tk.WillTrade(statueDef), "TASK_E_TRADER_EXCLUDED_" + defName);
                }
            }

            // Verify NOT in generic Art StockGenerators or Quest Reward ThingSetMakers
            bool inAnyArtGen = DefDatabase<TraderKindDef>.AllDefsListForReading
                .SelectMany(t => t.stockGenerators ?? Enumerable.Empty<StockGenerator>())
                .Where(g => (g is StockGenerator_MarketValue mv && mv.tradeTag == "Art")
                    || (g is StockGenerator_Tag tg && tg.tradeTag == "Art"))
                .Any(g => g.HandlesThingDef(statueDef));
            Check(!inAnyArtGen, "TASK_E_EXCLUDED_FROM_ART_POOL");

            bool inRewardSets = statueDef.thingSetMakerTags != null
                && statueDef.thingSetMakerTags.Any(t => t.IndexOf("Reward", StringComparison.OrdinalIgnoreCase) >= 0);
            Check(!inRewardSets, "TASK_E_EXCLUDED_FROM_QUEST_REWARDS");

            // E2: Sellability gates (display stand, forbidden, gear pending, unseal queued, gift mode)
            IntVec3 beaconPos = origin + new IntVec3(-2, 0, -4);
            ThingDef beaconDef = DefDatabase<ThingDef>.GetNamed("OrbitalTradeBeacon");
            Building beacon = (Building)GenSpawn.Spawn(ThingMaker.MakeThing(beaconDef), beaconPos, map);
            beacon.SetFaction(Faction.OfPlayer);
            // Supply power to beacon via self-powered solar/vanometric or comp toggle
            CompPowerTrader beaconPower = beacon.GetComp<CompPowerTrader>();
            if (beaconPower != null) beaconPower.PowerOn = true;

            Pawn sellColonist = GenerateAdultColonist(map, beaconPos + new IntVec3(1, 0, 0));
            sellColonist.apparel.DestroyAll();
            sellColonist.equipment.DestroyAllEquipment();
            sellColonist.inventory.DestroyAll();
            Thing_AsfrLivingStatue stHuman = MaterializeNow(sellColonist, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            stHuman.SetForbidden(false, false);

            // Ensure orbitalExotic has plenty of silver so TradeDeal never runs short on high-value statues
            TradeShip orbitalExotic = new TradeShip(DefDatabase<TraderKindDef>.GetNamed("Orbital_Exotic"), null);
            map.passingShipManager.AddShip(orbitalExotic);
            orbitalExotic.GenerateThings();
            ThingOwner shipThings = TradeShipThingsField != null ? TradeShipThingsField.GetValue(orbitalExotic) as ThingOwner : null;
            if (shipThings != null)
            {
                Thing shipSilver = ThingMaker.MakeThing(ThingDefOf.Silver);
                shipSilver.stackCount = 15000;
                shipThings.TryAdd(shipSilver, false);
            }
            EnsureCapableWorker(worker);
            EnsureCapableWorker(negotiator);

            Check(TradeUtility.PlayerSellableNow(stHuman, orbitalExotic), "TASK_E_SELLABLE_NORMAL");

            // On display stand -> NOT sellable
            Building_AsfrDisplayStand stand = (Building_AsfrDisplayStand)GenSpawn.Spawn(
                ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.DisplayStandDefName), DefDatabase<ThingDef>.GetNamed("BlocksMarble")),
                beaconPos + new IntVec3(2, 0, 0),
                map);
            stand.SetFaction(Faction.OfPlayer);
            stHuman.Position = stand.Position;
            stand.BindDisplayedStatue(stHuman, "Alpha3SellTest");
            Check(!TradeUtility.PlayerSellableNow(stHuman, orbitalExotic), "TASK_E_NOT_SELLABLE_ON_STAND");
            stand.ReleaseDisplayedStatue();
            stHuman.Position = beaconPos + new IntVec3(1, 0, 0);
            stand.Destroy(DestroyMode.Vanish);

            // Forbidden -> NOT sellable
            stHuman.SetForbidden(true, false);
            Check(!TradeUtility.PlayerSellableNow(stHuman, orbitalExotic), "TASK_E_NOT_SELLABLE_FORBIDDEN");
            stHuman.SetForbidden(false, false);

            // Unseal queued -> NOT sellable
            stHuman.UnsealDesignated = true;
            Check(!TradeUtility.PlayerSellableNow(stHuman, orbitalExotic), "TASK_E_NOT_SELLABLE_UNSEAL_QUEUED");
            stHuman.UnsealDesignated = false;

            // Gear Pending -> NOT sellable
            Pawn pGearPend = GenerateAdultColonist(map, beaconPos + new IntVec3(-1, 0, 0));
            Thing carryTmp = ThingMaker.MakeThing(ThingDefOf.Steel);
            carryTmp.stackCount = 5;
            pGearPend.carryTracker.TryStartCarry(carryTmp, 5, false);
            SetGearDropGate((t, s) => false);
            Thing_AsfrLivingStatue stGearPend = MaterializeNow(pGearPend, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            stGearPend.SetForbidden(false, false);
            Check(!TradeUtility.PlayerSellableNow(stGearPend, orbitalExotic), "TASK_E_NOT_SELLABLE_GEAR_PENDING");
            SetGearDropGate(null);
            stGearPend.TryContinuePendingGearRelease();
            Check(TradeUtility.PlayerSellableNow(stGearPend, orbitalExotic), "TASK_E_SELLABLE_AFTER_GEAR_COMPLETED");
            DestroyTestStatueClean(stGearPend);
            if (carryTmp.Spawned) carryTmp.Destroy(DestroyMode.Vanish);

            // Orbital beacon collects stHuman
            bool inBeaconList = TradeUtility.AllLaunchableThingsForTrade(map, orbitalExotic).Contains(stHuman);
            Check(inBeaconList, "TASK_E_ORBITAL_BEACON_FINDS_STATUE");

            // E3: Gift blocking (both TradeSession.giftMode AND transport pod TransportersArrivalAction_GiveGift)
            Settlement outlanderBase = FindOrEnsureOutlanderSettlement(allowAntiSlavery: false);
            Check(outlanderBase != null, "TASK_E_OUTLANDER_SETTLEMENT_FOUND");
            if (outlanderBase != null)
            {
                ActiveTransporterInfo pod = new ActiveTransporterInfo();
                pod.innerContainer.TryAdd(stHuman.SplitOff(1), false);
                FloatMenuAcceptanceReport podGiftReport = TransportersArrivalAction_GiveGift.CanGiveGiftTo(
                    new IThingHolder[] { pod },
                    outlanderBase);
                Check(!podGiftReport.Accepted, "TASK_E_POD_GIFT_BLOCKED",
                    "reason=" + podGiftReport.FailReason);
                // Put stHuman back on map
                Thing restoredFromPod;
                pod.innerContainer.TryDrop(stHuman, beaconPos + new IntVec3(1, 0, 0), map, ThingPlaceMode.Near, out restoredFromPod);

                // Gift mode in TradeSession
                TradeSession.SetupWith(orbitalExotic, negotiator, giftMode: true);
                Check(!TradeUtility.PlayerSellableNow(stHuman, orbitalExotic), "TASK_E_GIFT_MODE_EXCLUDES_STATUE");
                TradeSession.Close();
            }

            // E4: Ideology precept check (Slavery_Abhorrent blocks human sale, allows animal sale)
            Pawn sellAnimalPawn = SpawnAnimal("Muffalo", beaconPos + new IntVec3(0, 0, 1), Faction.OfPlayer);
            Thing_AsfrLivingStatue stAnimal = MaterializeNow(sellAnimalPawn, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            stAnimal.SetForbidden(false, false);

            if (ModsConfig.IdeologyActive && negotiator.Ideo != null)
            {
                PreceptDef abhorrentDef = DefDatabase<PreceptDef>.GetNamedSilentFail("Slavery_Abhorrent");
                PreceptDef acceptableDef = DefDatabase<PreceptDef>.GetNamedSilentFail("Slavery_Acceptable");
                PreceptDef horribleDef = DefDatabase<PreceptDef>.GetNamedSilentFail("Slavery_Horrible");
                if (abhorrentDef != null && horribleDef != null)
                {
                    Precept origSlavery = SetIdeoSlaveryPrecept(negotiator.Ideo, abhorrentDef);

                    // Anti-slavery trader check (temporarily set outlanderBase faction to Abhorrent)
                    Faction baseFaction = outlanderBase != null ? outlanderBase.Faction : null;
                    Precept origFactionSlavery = baseFaction != null && baseFaction.ideos != null && baseFaction.ideos.PrimaryIdeo != null
                        ? SetIdeoSlaveryPrecept(baseFaction.ideos.PrimaryIdeo, abhorrentDef)
                        : null;
                    if (outlanderBase != null && baseFaction != null && baseFaction.ideos != null && baseFaction.ideos.PrimaryIdeo != null)
                    {
                        Check(AsfrTradeRules.IsAntiSlaveryFaction(baseFaction), "TASK_E_ANTI_SLAVERY_FACTION_DETECTED");
                        Check(!TradeUtility.PlayerSellableNow(stHuman, outlanderBase), "TASK_E_ANTI_SLAVERY_TRADER_REFUSES_BUY");

                        StockGenerator_AsfrLivingStatues genCheck = new StockGenerator_AsfrLivingStatues
                        {
                            baseChance = 1f,
                            maxCount = 1,
                            respectPopulationIntent = false
                        };
                        SetStockRollHook((tk, ch) => true);
                        List<Thing> antiStock = genCheck.GenerateThings(outlanderBase.Tile, baseFaction).ToList();
                        SetStockRollHook(null);
                        Check(antiStock.Count == 0, "TASK_F_ANTI_SLAVERY_TRADER_GENERATES_ZERO");

                        if (acceptableDef != null)
                        {
                            SetIdeoSlaveryPrecept(baseFaction.ideos.PrimaryIdeo, origFactionSlavery != null ? origFactionSlavery.def : acceptableDef);
                        }
                    }

                    // Negotiator with Slavery_Abhorrent cannot sell human statue via TradeDeal.TryExecute
                    TradeSession.SetupWith(orbitalExotic, negotiator, giftMode: false);
                    Tradeable humanTrad = TransferableUtility.TradeableMatching(stHuman, TradeSession.deal.AllTradeables);
                    Tradeable animalTrad = TransferableUtility.TradeableMatching(stAnimal, TradeSession.deal.AllTradeables);
                    Check(humanTrad != null && TransferableUIUtility.TradeIsPlayerSellingToSlavery(humanTrad, orbitalExotic.Faction),
                        "TASK_E_UI_MARKS_HUMAN_AS_SLAVE_SALE");
                    Check(animalTrad != null && !TransferableUIUtility.TradeIsPlayerSellingToSlavery(animalTrad, orbitalExotic.Faction),
                        "TASK_E_UI_ANIMAL_NOT_SLAVE_SALE");

                    humanTrad.AdjustTo(humanTrad.GetMinimumToTransfer());
                    bool tradedBlocked;
                    bool execBlocked = TradeSession.deal.TryExecute(out tradedBlocked);
                    Check(!execBlocked && !tradedBlocked && stHuman.Spawned, "TASK_E_ABHORRENT_BLOCKS_HUMAN_SALE");
                    TradeSession.Close();

                    // Switch negotiator to Slavery_Horrible -> sale succeeds and records SoldSlave ONCE
                    SetIdeoSlaveryPrecept(negotiator.Ideo, horribleDef);
                    int soldCountBefore = GetSoldSlaveCount();
                    bool okSellOrbital = ExecuteDirectSell(orbitalExotic, negotiator, stHuman);
                    int soldCountAfter = GetSoldSlaveCount();
                    Check(okSellOrbital && !stHuman.Spawned && soldCountAfter == soldCountBefore + 1,
                        "TASK_E_ORBITAL_HUMAN_SALE_SETTLED_ONCE",
                        "before=" + soldCountBefore + " after=" + soldCountAfter);
                    Check(Find.WorldPawns != null && !Find.WorldPawns.Contains(sellColonist),
                        "TASK_E_SOLD_HUMAN_NOT_IN_WORLDPAWNS");
                    Check(negotiator.needs.mood.thoughts.memories.GetFirstMemoryOfDef(
                        DefDatabase<ThoughtDef>.GetNamed("SoldSlave_Horrible")) != null,
                        "TASK_E_IDEOLOGY_SOLD_SLAVE_THOUGHT_APPLIED");

                    // Selling animal statue does NOT trigger SoldSlave
                    int soldBeforeAnimal = GetSoldSlaveCount();
                    bool okSellAnimal = ExecuteDirectSell(orbitalExotic, negotiator, stAnimal);
                    Check(okSellAnimal && GetSoldSlaveCount() == soldBeforeAnimal,
                        "TASK_E_ANIMAL_SALE_NO_SLAVE_EVENT");

                    // Restore negotiator ideo to Slavery_Acceptable so subsequent caravan & settlement tests can sell freely
                    if (acceptableDef != null)
                    {
                        SetIdeoSlaveryPrecept(negotiator.Ideo, acceptableDef);
                    }
                    else if (origSlavery != null)
                    {
                        SetIdeoSlaveryPrecept(negotiator.Ideo, origSlavery.def);
                    }
                }
            }
            else
            {
                // Non-Ideology path: sell human statue -> triggers SoldSlave + KnowPrisonerSold ONCE; animal -> 0 SoldSlave
                int soldCountBefore = GetSoldSlaveCount();
                bool okSellOrbital = ExecuteDirectSell(orbitalExotic, negotiator, stHuman);
                int soldCountAfter = GetSoldSlaveCount();
                Check(okSellOrbital && !stHuman.Spawned && soldCountAfter == soldCountBefore + 1,
                    "TASK_E_NO_IDEO_ORBITAL_HUMAN_SALE_ONCE");
                ThoughtDef knowPrisonerSold = DefDatabase<ThoughtDef>.GetNamedSilentFail("KnowPrisonerSold");
                Check(knowPrisonerSold != null && worker.needs.mood.thoughts.memories.GetFirstMemoryOfDef(knowPrisonerSold) != null,
                    "TASK_E_NO_IDEO_KNOW_PRISONER_SOLD_THOUGHT");

                int soldBeforeAnimal = GetSoldSlaveCount();
                bool okSellAnimal = ExecuteDirectSell(orbitalExotic, negotiator, stAnimal);
                Check(okSellAnimal && GetSoldSlaveCount() == soldBeforeAnimal,
                    "TASK_E_NO_IDEO_ANIMAL_SALE_NO_SLAVE_EVENT");
            }

            // Depart orbitalExotic -> cleanly disposes BOTH sold statues with 0 WorldPawns & 0 ActiveByPawnId!
            int soldHumanId = sellColonist.thingIDNumber;
            int soldAnimalId = sellAnimalPawn.thingIDNumber;
            savedSoldDepartedPawnId = soldHumanId;
            // Same-transaction duplicate callback guard BEFORE buyback must NOT double-fire SoldSlave
            int soldCountDupBefore = GetSoldSlaveCount();
            stHuman.PreTraded(TradeAction.PlayerSells, negotiator, orbitalExotic);
            Check(GetSoldSlaveCount() == soldCountDupBefore, "TASK_E_SAME_SALE_DUPLICATE_CALLBACK_NO_DUP");
            orbitalExotic.Depart();
            Check(Find.WorldPawns != null && !Find.WorldPawns.Contains(sellColonist) && !Find.WorldPawns.Contains(sellAnimalPawn),
                "TASK_E_TRADESHIP_DEPART_ZERO_WORLDPAWNS");
            Check(!IsInActiveByPawnId(soldHumanId) && !IsInActiveByPawnId(soldAnimalId),
                "TASK_E_TRADESHIP_DEPART_ZERO_ACTIVE_ID");

            // E5: Visiting caravan trader sell test (stockpile / map venue)
            Faction outlanderFaction = outlanderBase != null ? outlanderBase.Faction : FindNonPlayerHumanFaction();
            EnsureFactionAllowsSlavery(outlanderFaction);
            Pawn caravanTrader = GenerateVisitingCaravanTrader(map, origin + new IntVec3(-5, 0, 4), outlanderFaction);
            Pawn caravanSellVictim = GenerateAdultColonist(map, origin + new IntVec3(-4, 0, 4));
            caravanSellVictim.apparel.DestroyAll();
            caravanSellVictim.equipment.DestroyAllEquipment();
            caravanSellVictim.inventory.DestroyAll();
            Thing_AsfrLivingStatue stCaravanSell = MaterializeNow(caravanSellVictim, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            stCaravanSell.SetForbidden(false, false);
            bool okCaravanSell = ExecuteDirectSell(caravanTrader, negotiator, stCaravanSell);
            Check(okCaravanSell && !stCaravanSell.Spawned && caravanTrader.Goods.Contains(stCaravanSell),
                "TASK_E_VISITING_CARAVAN_SALE_OK");
            CleanupTestTraderPawn(caravanTrader);

            // E5b (Fix1): Visiting Caravan_Neolithic_Slaver buys BOTH human and animal statues, and refuses under anti-slavery ideo
            Pawn slaverTrader = GenerateVisitingCaravanTrader(map, origin + new IntVec3(-6, 0, 4), outlanderFaction);
            slaverTrader.trader.traderKind = DefDatabase<TraderKindDef>.GetNamed("Caravan_Neolithic_Slaver");
            Pawn slaverHumanVictim = GenerateAdultColonist(map, origin + new IntVec3(-5, 0, 3));
            slaverHumanVictim.apparel.DestroyAll();
            slaverHumanVictim.equipment.DestroyAllEquipment();
            slaverHumanVictim.inventory.DestroyAll();
            Thing_AsfrLivingStatue stSlaverHuman = MaterializeNow(slaverHumanVictim, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            stSlaverHuman.SetForbidden(false, false);
            Pawn slaverAnimalVictim = SpawnAnimal("Muffalo", origin + new IntVec3(-4, 0, 3), Faction.OfPlayer);
            Thing_AsfrLivingStatue stSlaverAnimal = MaterializeNow(slaverAnimalVictim, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            stSlaverAnimal.SetForbidden(false, false);

            Check(TradeUtility.PlayerSellableNow(stSlaverHuman, slaverTrader)
                && TradeUtility.PlayerSellableNow(stSlaverAnimal, slaverTrader),
                "TASK_E_NEOLITHIC_SLAVER_SELLABLE_HUMAN_AND_ANIMAL");

            if (ModsConfig.IdeologyActive && outlanderFaction != null && outlanderFaction.ideos != null && outlanderFaction.ideos.PrimaryIdeo != null)
            {
                PreceptDef abhorrentDefSlv = DefDatabase<PreceptDef>.GetNamedSilentFail("Slavery_Abhorrent");
                PreceptDef acceptableDefSlv = DefDatabase<PreceptDef>.GetNamedSilentFail("Slavery_Acceptable");
                if (abhorrentDefSlv != null && acceptableDefSlv != null)
                {
                    Precept prevSlv = SetIdeoSlaveryPrecept(outlanderFaction.ideos.PrimaryIdeo, abhorrentDefSlv);
                    Check(!TradeUtility.PlayerSellableNow(stSlaverHuman, slaverTrader)
                        && !TradeUtility.PlayerSellableNow(stSlaverAnimal, slaverTrader),
                        "TASK_E_NEOLITHIC_SLAVER_ANTI_SLAVERY_REFUSES");
                    SetIdeoSlaveryPrecept(outlanderFaction.ideos.PrimaryIdeo, prevSlv != null ? prevSlv.def : acceptableDefSlv);
                }
            }

            int soldPreSlaver = GetSoldSlaveCount();
            bool soldHumanToSlaver = ExecuteDirectSell(slaverTrader, negotiator, stSlaverHuman);
            int soldMidSlaver = GetSoldSlaveCount();
            bool soldAnimalToSlaver = ExecuteDirectSell(slaverTrader, negotiator, stSlaverAnimal);
            int soldPostSlaver = GetSoldSlaveCount();
            Check(soldHumanToSlaver && soldAnimalToSlaver
                && soldMidSlaver == soldPreSlaver + 1
                && soldPostSlaver == soldMidSlaver,
                "TASK_E_NEOLITHIC_SLAVER_BUYS_HUMAN_AND_ANIMAL");
            CleanupTestTraderPawn(slaverTrader);

            // E6: Player caravan at Settlement: sell human + tamed animal -> buy back -> resell human (no dup SoldSlave!)
            if (outlanderBase != null)
            {
                EnsureFactionAllowsSlavery(outlanderBase.Faction);
                // Force initial stock generation before topping up settlement silver
                int _preStockCount = outlanderBase.Goods.Count();
                ThingOwner settlementStock = outlanderBase.trader.GetDirectlyHeldThings();
                if (settlementStock != null)
                {
                    Thing baseSilver = ThingMaker.MakeThing(ThingDefOf.Silver);
                    baseSilver.stackCount = 15000;
                    settlementStock.TryAdd(baseSilver, false);
                }

                Pawn cHuman = GenerateAdultColonist(map, origin + new IntVec3(0, 0, -5));
                cHuman.apparel.DestroyAll();
                cHuman.equipment.DestroyAllEquipment();
                cHuman.inventory.DestroyAll();
                Thing_AsfrLivingStatue stSettlementHuman = MaterializeNow(cHuman, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
                stSettlementHuman.SetForbidden(false, false);

                buybackAnimalPawn = SpawnAnimal("Muffalo", origin + new IntVec3(1, 0, -5), Faction.OfPlayer);
                buybackAnimalStatue = MaterializeNow(buybackAnimalPawn, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
                buybackAnimalStatue.SetForbidden(false, false);

                // Create a temporary player caravan at outlanderBase.Tile with silver + both statues
                Pawn carPawn = GenerateAdultColonist(map, origin + new IntVec3(2, 0, -5));
                carPawn.DeSpawn(DestroyMode.Vanish);
                Caravan caravan = CaravanMaker.MakeCaravan(new[] { carPawn }, Faction.OfPlayer, outlanderBase.Tile, true);
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = 15000;
                carPawn.inventory.innerContainer.TryAdd(silver, false);
                stSettlementHuman.DeSpawn(DestroyMode.Vanish);
                carPawn.inventory.innerContainer.TryAdd(stSettlementHuman, false);
                buybackAnimalStatue.DeSpawn(DestroyMode.Vanish);
                carPawn.inventory.innerContainer.TryAdd(buybackAnimalStatue, false);

                // Sell both to settlement
                int soldCountPre = GetSoldSlaveCount();
                bool soldSetHuman = ExecuteDirectSell(outlanderBase, carPawn, stSettlementHuman);
                bool soldSetAnim = ExecuteDirectSell(outlanderBase, carPawn, buybackAnimalStatue);
                Check(soldSetHuman && soldSetAnim && GetSoldSlaveCount() == soldCountPre + 1,
                    "TASK_E_SETTLEMENT_CARAVAN_SELL_OK");
                Check(stSettlementHuman.SoldSlaveSettled && buybackAnimalStatue.AnimalPlayerOwnedBeforeSale
                    && buybackAnimalPawn.Faction != Faction.OfPlayer,
                    "TASK_E_SETTLEMENT_OWNERSHIP_TRANSFERRED");

                // Buy BOTH back before restock -> SoldSlave count unchanged and SoldSlaveSettled resets to false!
                int soldCountPreBuyback = GetSoldSlaveCount();
                bool boughtBackHuman = ExecuteDirectBuy(outlanderBase, carPawn, stSettlementHuman);
                bool boughtBackAnim = ExecuteDirectBuy(outlanderBase, carPawn, buybackAnimalStatue);
                Check(boughtBackHuman && boughtBackAnim
                    && GetSoldSlaveCount() == soldCountPreBuyback
                    && !stSettlementHuman.SoldSlaveSettled
                    && stSettlementHuman.TradeOrigin == AsfrStatueTradeOrigin.SettlementBuyback
                    && buybackAnimalStatue.TradeOrigin == AsfrStatueTradeOrigin.SettlementBuyback
                    && buybackAnimalStatue.PendingJoinIdentity == AsfrPendingJoinIdentity.PlayerAnimal,
                    "TASK_E_SETTLEMENT_BUYBACK_OK");

                // Fix1: Reselling after buyback is a NEW sale transaction -> SoldSlave MUST fire +1 again!
                if (!ModsConfig.IdeologyActive)
                {
                    ThoughtDef kpsDef = DefDatabase<ThoughtDef>.GetNamedSilentFail("KnowPrisonerSold");
                    if (kpsDef != null && worker.needs != null && worker.needs.mood != null && worker.needs.mood.thoughts != null)
                    {
                        worker.needs.mood.thoughts.memories.RemoveMemoriesOfDef(kpsDef);
                    }
                }
                int soldCountPreResell = GetSoldSlaveCount();
                bool resoldHuman = ExecuteDirectSell(outlanderBase, carPawn, stSettlementHuman);
                Check(resoldHuman && GetSoldSlaveCount() == soldCountPreResell + 1 && stSettlementHuman.SoldSlaveSettled,
                    "TASK_E_BUYBACK_RESELL_SETTLES_AGAIN");

                if (!ModsConfig.IdeologyActive)
                {
                    ThoughtDef kpsDef = DefDatabase<ThoughtDef>.GetNamedSilentFail("KnowPrisonerSold");
                    Check(kpsDef != null && worker.needs.mood.thoughts.memories.GetFirstMemoryOfDef(kpsDef) != null,
                        "TASK_E_NO_IDEO_RESELL_REGAINS_KNOW_PRISONER_SOLD");
                }

                // Second buyback + third sale proves state machine repeats cleanly!
                bool boughtBackHuman2 = ExecuteDirectBuy(outlanderBase, carPawn, stSettlementHuman);
                int soldCountPreThird = GetSoldSlaveCount();
                bool thirdSellHuman = ExecuteDirectSell(outlanderBase, carPawn, stSettlementHuman);
                Check(boughtBackHuman2 && thirdSellHuman && GetSoldSlaveCount() == soldCountPreThird + 1,
                    "TASK_E_SECOND_BUYBACK_THIRD_SALE_SETTLES_AGAIN");

                // Unload buybackAnimalStatue back onto home map (caravan unload -> must NOT be forbidden!)
                carPawn.inventory.innerContainer.Remove(buybackAnimalStatue);
                GenPlace.TryPlaceThing(buybackAnimalStatue, origin + new IntVec3(2, 0, -4), map, ThingPlaceMode.Near);
                Check(!buybackAnimalStatue.IsForbidden(Faction.OfPlayer), "TASK_B_CARAVAN_UNLOAD_ALLOWED");

                // Clean up temporary caravan (carPawn back to map or discard)
                caravan.RemovePawn(carPawn);
                caravan.Destroy();
                if (Find.WorldPawns != null && Find.WorldPawns.Contains(carPawn)) Find.WorldPawns.RemovePawn(carPawn);
                if (!carPawn.Destroyed) carPawn.Destroy(DestroyMode.Vanish);
                if (Find.WorldPawns != null && Find.WorldPawns.Contains(carPawn)) Find.WorldPawns.RemovePawn(carPawn);
                if (!carPawn.Discarded) carPawn.Discard(true);
                if (Find.WorldPawns != null && Find.WorldPawns.Contains(carPawn)) Find.WorldPawns.RemovePawn(carPawn);
            }

            phase = Phase.TaskFTraderStockAndBuy;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        // =========================================================================
        // Task F: Trader Stock Generation (Phase 2), Buying, Unsealing, Killed Trader
        // =========================================================================
        private static void RunTaskFTraderStockAndBuy()
        {
            // F1: Pure PopulationIntent chance formula check
            Check(Mathf.Abs(AsfrTradeRules.ComputeEffectiveStockChance(0.35f, 0.0f, true) - 0.35f * 0.15f) < 0.0001f,
                "TASK_F_POP_INTENT_CLAMP_MIN");
            Check(Mathf.Abs(AsfrTradeRules.ComputeEffectiveStockChance(0.35f, 2.5f, true) - 0.35f) < 0.0001f,
                "TASK_F_POP_INTENT_CLAMP_MAX");
            Check(Mathf.Abs(AsfrTradeRules.ComputeEffectiveStockChance(0.25f, 0.5f, true) - 0.125f) < 0.0001f,
                "TASK_F_POP_INTENT_MID");

            // F2: Material weight distribution check (sum=100, no Ice/Obsidian)
            Check(AsfrTradeRules.TotalTraderMaterialWeight() == 100
                && !AsfrTradeRules.TraderMaterialWeights.Any(w => w.MaterialDefName == "MEASFR_Ice" || w.MaterialDefName == "MEASFR_Obsidian"),
                "TASK_F_MATERIAL_WEIGHTS_VALID");

            // F3: Failure-cleanup check in off-map factory (0 WorldPawns, 0 ActiveByPawnId, 0 empty statue)
            int worldPawnsBeforeFail = Find.WorldPawns.AllPawnsAliveOrDead.Count;
            int activeCountBeforeFail = GetActiveByPawnIdCount();
            SetFactoryFailHook(p => true);
            Thing_AsfrLivingStatue failedStatue;
            string failReason;
            bool createdOnFail = AsfrLivingStatueOffMapFactory.TryCreateTraderStatue(
                DefDatabase<TraderKindDef>.GetNamed("Orbital_Exotic"),
                map.Tile,
                null,
                out failedStatue,
                out failReason);
            SetFactoryFailHook(null);
            Check(!createdOnFail && failedStatue == null
                && Find.WorldPawns.AllPawnsAliveOrDead.Count <= worldPawnsBeforeFail
                && GetActiveByPawnIdCount() == activeCountBeforeFail,
                "TASK_F_FACTORY_FAILURE_ZERO_LEAK", "reason=" + failReason);

            // F4: Real StockGenerator_AsfrLivingStatues on Orbital_Exotic
            TraderKindDef orbitalExoticDef = DefDatabase<TraderKindDef>.GetNamed("Orbital_Exotic");
            StockGenerator_AsfrLivingStatues orbitalGen = orbitalExoticDef.stockGenerators
                .OfType<StockGenerator_AsfrLivingStatues>().FirstOrDefault();
            Check(orbitalGen != null && Mathf.Abs(orbitalGen.baseChance - 0.35f) < 0.001f && orbitalGen.maxCount == 1,
                "TASK_F_ORBITAL_EXOTIC_GENERATOR_PRESENT");

            SetStockRollHook((tk, effChance) => true);
            TradeShip exoticShip = new TradeShip(orbitalExoticDef, null);
            map.passingShipManager.AddShip(exoticShip);
            exoticShip.GenerateThings();
            SetStockRollHook(null);

            List<Thing_AsfrLivingStatue> shipStatues = exoticShip.Goods.OfType<Thing_AsfrLivingStatue>().ToList();
            Check(shipStatues.Count == 1, "TASK_F_ORBITAL_GENERATED_EXACTLY_ONE", "count=" + shipStatues.Count);
            if (shipStatues.Count == 1)
            {
                Thing_AsfrLivingStatue genSt = shipStatues[0];
                ValidateGeneratedTraderStatue(genSt, "ORBITAL");

                // Buy from Orbital TradeShip -> drops via drop pod on map, unforbidden, pending join recorded!
                Thing silverForBuy = ThingMaker.MakeThing(ThingDefOf.Silver);
                silverForBuy.stackCount = 15000;
                GenPlace.TryPlaceThing(silverForBuy, origin + new IntVec3(-2, 0, -4), map, ThingPlaceMode.Near);

                Pawn genInner = genSt.InnerPawn;
                Faction factionBeforeBuy = genInner.Faction;
                bool boughtOrbital = ExecuteDirectBuy(exoticShip, negotiator, genSt);
                Check(boughtOrbital, "TASK_F_ORBITAL_BUY_EXECUTED");
                Check(genInner.Faction == factionBeforeBuy,
                    "TASK_F_BUY_DOES_NOT_CHANGE_FACTION_PREMATURELY");
                AsfrPendingJoinIdentity expectedIdentity = ModsConfig.IdeologyActive
                    ? AsfrPendingJoinIdentity.Slave
                    : AsfrPendingJoinIdentity.Colonist;
                Check(genSt.PendingJoinIdentity == expectedIdentity,
                    "TASK_F_BUY_PENDING_JOIN_RECORDED",
                    "expected=" + expectedIdentity + " actual=" + genSt.PendingJoinIdentity);

                boughtHumanStatue = genSt;
                boughtHumanPawn = genInner;
            }
            exoticShip.Depart();

            // F5: Real StockGenerator_AsfrLivingStatues on Base_Outlander_Standard
            TraderKindDef outlanderBaseDef = DefDatabase<TraderKindDef>.GetNamed("Base_Outlander_Standard");
            StockGenerator_AsfrLivingStatues baseGen = outlanderBaseDef.stockGenerators
                .OfType<StockGenerator_AsfrLivingStatues>().FirstOrDefault();
            Check(baseGen != null && Mathf.Abs(baseGen.baseChance - 0.25f) < 0.001f && baseGen.maxCount == 1,
                "TASK_F_OUTLANDER_BASE_GENERATOR_PRESENT");

            Settlement outlanderBase = FindOrEnsureOutlanderSettlement(allowAntiSlavery: false);
            if (outlanderBase != null)
            {
                EnsureFactionAllowsSlavery(outlanderBase.Faction);
                SetStockRollHook((tk, effChance) => true);
                outlanderBase.trader.TryDestroyStock();
                List<Thing> baseGoods = outlanderBase.Goods.ToList();
                SetStockRollHook(null);

                List<Thing_AsfrLivingStatue> baseStatues = baseGoods.OfType<Thing_AsfrLivingStatue>().ToList();
                Check(baseStatues.Count == 1, "TASK_F_OUTLANDER_BASE_GENERATED_EXACTLY_ONE", "count=" + baseStatues.Count);
                if (baseStatues.Count == 1)
                {
                    ValidateGeneratedTraderStatue(baseStatues[0], "BASE");
                }
            }

            // F6: Attacked / killed trader drops statue intact with WorldDropped ownership, no pending join, no dup Pawn
            Faction hostFac = outlanderBase != null ? outlanderBase.Faction : FindNonPlayerHumanFaction();
            Pawn killedTrader = GenerateVisitingCaravanTrader(map, origin + new IntVec3(5, 0, 5), hostFac);
            Thing_AsfrLivingStatue dropLootStatue;
            string dropLootReason;
            bool madeLoot = AsfrLivingStatueOffMapFactory.TryCreateTraderStatue(
                orbitalExoticDef, map.Tile, hostFac, out dropLootStatue, out dropLootReason);
            Check(madeLoot && dropLootStatue != null, "TASK_F_KILLED_TRADER_STATUE_CREATED");
            if (madeLoot && dropLootStatue != null)
            {
                Pawn lootInner = dropLootStatue.InnerPawn;
                killedTrader.inventory.innerContainer.TryAdd(dropLootStatue, false);
                killedTrader.Kill(null);
                Check(dropLootStatue.Spawned
                    && dropLootStatue.Map == map
                    && dropLootStatue.HasInnerPawn
                    && ReferenceEquals(dropLootStatue.InnerPawn, lootInner)
                    && dropLootStatue.TradeOwnership == AsfrStatueTradeOwnership.WorldDropped
                    && dropLootStatue.PendingJoinIdentity == AsfrPendingJoinIdentity.None
                    && !Find.WorldPawns.Contains(lootInner),
                    "TASK_F_KILLED_TRADER_STATUE_DROPPED_INTACT");
                DestroyTestStatueClean(dropLootStatue);
                if (killedTrader.Corpse != null && killedTrader.Corpse.Spawned)
                {
                    killedTrader.Corpse.Destroy(DestroyMode.Vanish);
                }
                CleanupTestTraderPawn(killedTrader);
            }

            // F7: Wait for the real vanilla drop pod carrying boughtHumanStatue to land on map!
            if (boughtHumanStatue != null)
            {
                phase = Phase.WaitOrbitalDropPodLand;
                phaseStartTick = Find.TickManager.TicksGame;
                return;
            }

            phase = Phase.PrepareColdReloadState;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        private static void PollOrbitalDropPodLand()
        {
            if (boughtHumanStatue != null && boughtHumanStatue.Spawned && boughtHumanStatue.Map == map)
            {
                Check(!boughtHumanStatue.IsForbidden(Faction.OfPlayer), "TASK_F_ORBITAL_BUY_LANDED_ALLOWED");
                boughtHumanStatue.Position = origin + new IntVec3(0, 0, 2);
                Thing antidote = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName));
                antidote.stackCount = 4;
                GenPlace.TryPlaceThing(antidote, origin + new IntVec3(0, 0, 1), map, ThingPlaceMode.Near);

                Job unsealJob = JobDriver_UnsealStatue.CreateJob(boughtHumanStatue, antidote);
                boughtHumanStatue.UnsealDesignated = true;
                bool took = worker.jobs.TryTakeOrderedJob(unsealJob, JobTag.Misc);
                Check(took, "TASK_F_BOUGHT_HUMAN_UNSEAL_JOB_STARTED");
                phase = Phase.WaitBoughtHumanUnseal;
                phaseStartTick = Find.TickManager.TicksGame;
                return;
            }

            if (Find.TickManager.TicksGame - phaseStartTick > 1200)
            {
                Fail("TASK_F_ORBITAL_BUY_LANDED_ALLOWED timeout waiting for drop pod");
                phase = Phase.PrepareColdReloadState;
                phaseStartTick = Find.TickManager.TicksGame;
            }
        }

        private static void PollBoughtHumanUnseal()
        {
            if (boughtHumanPawn != null && boughtHumanPawn.Spawned && (boughtHumanStatue == null || boughtHumanStatue.Destroyed))
            {
                if (ModsConfig.IdeologyActive)
                {
                    Check(boughtHumanPawn.IsSlaveOfColony && boughtHumanPawn.Faction == Faction.OfPlayer,
                        "TASK_F_BOUGHT_HUMAN_UNSEALED_AS_SLAVE",
                        "isSlave=" + boughtHumanPawn.IsSlaveOfColony + " faction=" + boughtHumanPawn.Faction);
                }
                else
                {
                    Check(boughtHumanPawn.Faction == Faction.OfPlayer && !boughtHumanPawn.IsSlaveOfColony,
                        "TASK_F_BOUGHT_HUMAN_UNSEALED_AS_COLONIST_NO_IDEO",
                        "faction=" + boughtHumanPawn.Faction);
                }

                // Now unseal buybackAnimalStatue to verify animal restores Faction.OfPlayer
                if (buybackAnimalStatue != null && buybackAnimalStatue.Spawned)
                {
                    Thing antidote = map.listerThings.ThingsOfDef(
                        DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName)).FirstOrDefault();
                    if (antidote == null)
                    {
                        antidote = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName));
                        antidote.stackCount = 2;
                        GenPlace.TryPlaceThing(antidote, origin + new IntVec3(1, 0, -3), map, ThingPlaceMode.Near);
                    }

                    Job animalUnseal = JobDriver_UnsealStatue.CreateJob(buybackAnimalStatue, antidote);
                    buybackAnimalStatue.UnsealDesignated = true;
                    worker.jobs.TryTakeOrderedJob(animalUnseal, JobTag.Misc);
                    phase = Phase.WaitBuybackAnimalUnseal;
                    phaseStartTick = Find.TickManager.TicksGame;
                    return;
                }

                phase = Phase.PrepareColdReloadState;
                phaseStartTick = Find.TickManager.TicksGame;
                return;
            }

            if (Find.TickManager.TicksGame - phaseStartTick > JobTimeoutTicks)
            {
                Fail("TASK_F_BOUGHT_HUMAN_UNSEAL_TIMEOUT");
                phase = Phase.PrepareColdReloadState;
                phaseStartTick = Find.TickManager.TicksGame;
            }
        }

        private static void PollBuybackAnimalUnseal()
        {
            if (buybackAnimalPawn != null && buybackAnimalPawn.Spawned && (buybackAnimalStatue == null || buybackAnimalStatue.Destroyed))
            {
                Check(buybackAnimalPawn.Faction == Faction.OfPlayer,
                    "TASK_E_BUYBACK_ANIMAL_RESTORED_PLAYER_FACTION");
                phase = Phase.PrepareColdReloadState;
                phaseStartTick = Find.TickManager.TicksGame;
                return;
            }

            if (Find.TickManager.TicksGame - phaseStartTick > JobTimeoutTicks)
            {
                Fail("TASK_E_BUYBACK_ANIMAL_UNSEAL_TIMEOUT");
                phase = Phase.PrepareColdReloadState;
                phaseStartTick = Find.TickManager.TicksGame;
            }
        }

        // =========================================================================
        // Prepare ALL 8 Cold Reload Scenarios for ME_ASFR_Alpha3.rws
        // =========================================================================
        private static void RunPrepareColdReloadState()
        {
            TraderKindDef orbitalExoticDef = DefDatabase<TraderKindDef>.GetNamed("Orbital_Exotic");
            Settlement outlanderBase = FindOrEnsureOutlanderSettlement(allowAntiSlavery: false);
            Faction outlanderFaction = outlanderBase != null ? outlanderBase.Faction : FindNonPlayerHumanFaction();
            EnsureFactionAllowsSlavery(outlanderFaction);

            // 1. Live TradeShip holding a generated statue
            SetStockRollHook((tk, ch) => true);
            TradeShip reloadShip = new TradeShip(orbitalExoticDef, null);
            map.passingShipManager.AddShip(reloadShip);
            reloadShip.GenerateThings();
            SetStockRollHook(null);
            Thing_AsfrLivingStatue shipSt = reloadShip.Goods.OfType<Thing_AsfrLivingStatue>().FirstOrDefault();
            savedShipStatuePawnId = shipSt != null ? shipSt.OriginalPawnId : -1;
            Check(savedShipStatuePawnId > 0, "RELOAD_PREP_TRADESHIP_STATUE");

            // 2. Settlement stock holding a generated statue (will restock after reload!)
            if (outlanderBase != null)
            {
                savedSettlementId = outlanderBase.ID;
                SetStockRollHook((tk, ch) => true);
                outlanderBase.trader.TryDestroyStock();
                Thing_AsfrLivingStatue setSt = outlanderBase.Goods.OfType<Thing_AsfrLivingStatue>().FirstOrDefault();
                SetStockRollHook(null);
                savedSettlementStatuePawnId = setSt != null ? setSt.OriginalPawnId : -1;
                Check(savedSettlementStatuePawnId > 0, "RELOAD_PREP_SETTLEMENT_STATUE");
            }

            // 3. Visiting caravan trader holding a generated statue in inventory
            Pawn reloadCaravanTrader = GenerateVisitingCaravanTrader(map, origin + new IntVec3(-6, 0, 5), outlanderFaction);
            Thing_AsfrLivingStatue carSt;
            string _;
            if (AsfrLivingStatueOffMapFactory.TryCreateTraderStatue(orbitalExoticDef, map.Tile, outlanderFaction, out carSt, out _) && carSt != null)
            {
                reloadCaravanTrader.inventory.innerContainer.TryAdd(carSt, false);
                savedCaravanTraderPawnId = reloadCaravanTrader.thingIDNumber;
                savedCaravanStatuePawnId = carSt.OriginalPawnId;
            }
            Check(savedCaravanStatuePawnId > 0, "RELOAD_PREP_CARAVAN_STATUE");

            // 4. Bought-but-unsealed human statue on map (will unseal AFTER reload!)
            Thing_AsfrLivingStatue pendingBuySt;
            if (AsfrLivingStatueOffMapFactory.TryCreateTraderStatue(orbitalExoticDef, map.Tile, outlanderFaction, out pendingBuySt, out _) && pendingBuySt != null)
            {
                pendingBuySt.PreTraded(TradeAction.PlayerBuys, negotiator, reloadShip);
                GenPlace.TryPlaceThing(pendingBuySt, origin + new IntVec3(-1, 0, 0), map, ThingPlaceMode.Near);
                savedPendingBuyStatueId = pendingBuySt.thingIDNumber;
                savedPendingBuyPawnId = pendingBuySt.OriginalPawnId;
            }
            Check(savedPendingBuyStatueId > 0, "RELOAD_PREP_BOUGHT_UNSEALED_STATUE");

            // 5a. Still-sold human statue held inside reloadShip (soldSlaveSettled == true persists; duplicate callback after reload does NOT re-fire!)
            Pawn stillSoldPawn = GenerateAdultColonist(map, origin + new IntVec3(2, 0, 0));
            stillSoldPawn.apparel.DestroyAll();
            stillSoldPawn.equipment.DestroyAllEquipment();
            stillSoldPawn.inventory.DestroyAll();
            Thing_AsfrLivingStatue stillSoldSt = MaterializeNow(stillSoldPawn, "MEASFR_Slate", AsfrSolidificationRules.SourceCatalystKey);
            stillSoldSt.SetForbidden(false, false);
            ExecuteDirectSell(reloadShip, negotiator, stillSoldSt);
            savedStillSoldShipStatuePawnId = stillSoldSt.OriginalPawnId;
            Check(stillSoldSt.SoldSlaveSettled && reloadShip.Goods.Contains(stillSoldSt), "RELOAD_PREP_STILL_SOLD_STATUE");

            // 5b. Sold-then-bought-back statue on map (buyback reset soldSlaveSettled == false; persists across reload and settles AGAIN when resold!)
            Pawn bbPawn = GenerateAdultColonist(map, origin + new IntVec3(1, 0, 0));
            bbPawn.apparel.DestroyAll();
            bbPawn.equipment.DestroyAllEquipment();
            bbPawn.inventory.DestroyAll();
            Thing_AsfrLivingStatue bbSt = MaterializeNow(bbPawn, "MEASFR_Gold", AsfrSolidificationRules.SourceCatalystKey);
            bbSt.SetForbidden(false, false);
            bbSt.PreTraded(TradeAction.PlayerSells, negotiator, reloadShip);
            bbSt.PreTraded(TradeAction.PlayerBuys, negotiator, reloadShip);
            savedBuybackSoldStatueId = bbSt.thingIDNumber;
            Check(!bbSt.SoldSlaveSettled, "RELOAD_PREP_BUYBACK_RESET_SOLD_FLAG");

            // 6. Pending carry-release statue saved while blocked -> will release ONCE after reload!
            Pawn pcPawn = GenerateAdultColonist(map, origin + new IntVec3(0, 0, -1));
            pcPawn.apparel.DestroyAll();
            pcPawn.equipment.DestroyAllEquipment();
            pcPawn.inventory.DestroyAll();
            Thing pcItem = ThingMaker.MakeThing(ThingDefOf.Gold);
            pcItem.stackCount = 12;
            pcPawn.carryTracker.TryStartCarry(pcItem, 12, false);
            SetGearDropGate((t, s) => false);
            Thing_AsfrLivingStatue pcSt = MaterializeNow(pcPawn, "MEASFR_Marble", AsfrSolidificationRules.SourceCatalystKey);
            pcSt.SetForbidden(false, false);
            // Keep gate blocked until save completes!
            savedPendingCarryStatueId = pcSt.thingIDNumber;
            savedPendingCarryItemId = pcItem.thingIDNumber;
            savedPendingCarryBlockedTick = Find.TickManager.TicksGame;
            Check(pcSt.GearReleasePhase == AsfrGearReleasePhase.Pending, "RELOAD_PREP_PENDING_CARRY_STATUE");

            // Also ensure antidote is ready on map for reload unseal
            Thing antiReload = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName));
            antiReload.stackCount = 4;
            GenPlace.TryPlaceThing(antiReload, origin + new IntVec3(-2, 0, 0), map, ThingPlaceMode.Near);

            if (!string.IsNullOrEmpty(screenshotDir))
            {
                Directory.CreateDirectory(screenshotDir);
                screenshotStep = 0;
                screenshotWaitFrames = 15;
                phase = Phase.CaptureScreenshots;
            }
            else
            {
                phase = Phase.SaveAndQuit;
            }
        }

        private static void StepScreenshots()
        {
            if (screenshotWaitFrames > 0)
            {
                screenshotWaitFrames--;
                return;
            }

            Thing_AsfrLivingStatue showcase = map != null
                ? map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>()
                    .FirstOrDefault(s => s.thingIDNumber == savedPendingBuyStatueId)
                : null;

            if (screenshotStep == 0)
            {
                Find.WindowStack.TryRemove(typeof(LudeonTK.EditWindow_Log), false);
                Messages.Clear();
                if (showcase != null && Find.CameraDriver != null)
                {
                    Find.CameraDriver.JumpToCurrentMapLoc(showcase.DrawPos);
                    Find.CameraDriver.SetRootSize(12f);
                    Find.Selector.ClearSelection();
                    Find.Selector.Select(showcase, false, false);
                }
                screenshotStep = 1;
                screenshotWaitFrames = 10;
            }
            else if (screenshotStep == 1)
            {
                // Capture clean map + inspect pane BEFORE opening InfoCard (never mutate UI in same frame as CaptureScreenshot!)
                Find.WindowStack.TryRemove(typeof(LudeonTK.EditWindow_Log), false);
                Messages.Clear();
                string shot1 = Path.Combine(screenshotDir, "Alpha3_01_StatueMapAndInspect.png");
                ScreenCapture.CaptureScreenshot(shot1);
                Info("captured screenshot " + shot1);
                screenshotStep = 2;
                screenshotWaitFrames = 6;
            }
            else if (screenshotStep == 2)
            {
                Find.WindowStack.TryRemove(typeof(LudeonTK.EditWindow_Log), false);
                Messages.Clear();
                if (showcase != null)
                {
                    Find.WindowStack.Add(new Dialog_InfoCard(showcase));
                }
                screenshotStep = 3;
                screenshotWaitFrames = 8;
            }
            else if (screenshotStep == 3)
            {
                // Select MarketValue stat entry so right-hand explanation pane displays full price breakdown!
                Find.WindowStack.TryRemove(typeof(LudeonTK.EditWindow_Log), false);
                Messages.Clear();
                StatsReportUtility.SelectEntry(StatDefOf.MarketValue, false);
                screenshotStep = 4;
                screenshotWaitFrames = 8;
            }
            else if (screenshotStep == 4)
            {
                // Capture clean, unobstructed InfoCard with expanded MarketValue breakdown
                Find.WindowStack.TryRemove(typeof(LudeonTK.EditWindow_Log), false);
                Messages.Clear();
                string shot3 = Path.Combine(screenshotDir, "Alpha3_03_StatueInfoCardValueBreakdownClean.png");
                ScreenCapture.CaptureScreenshot(shot3);
                Info("captured screenshot " + shot3);
                screenshotStep = 5;
                screenshotWaitFrames = 6;
            }
            else if (screenshotStep == 5)
            {
                Find.WindowStack.TryRemove(typeof(Dialog_InfoCard), false);
                screenshotStep = 6;
                screenshotWaitFrames = 6;
            }
            else
            {
                phase = Phase.SaveAndQuit;
            }
        }

        private static void RunSaveAndQuit()
        {
            WriteMarker();
            GameDataSaveLoader.SaveGame(SaveName);
            SetGearDropGate(null);
            Check(File.Exists(SavePath), "SAVE_FILE_WRITTEN", SavePath);
            phase = Phase.Done;
            Finish();
        }

        // =========================================================================
        // Cold Reload Suite (-me-asfr-alpha3-reload)
        // =========================================================================
        private static void TickReload()
        {
            reloadTicks++;
            try
            {
                switch (reloadPhase)
                {
                    case ReloadPhase.VerifyLoaded:
                        RunReloadVerifyLoaded();
                        break;
                    case ReloadPhase.WaitPendingCarryRetry:
                        PollReloadPendingCarry();
                        break;
                    case ReloadPhase.WaitReloadedUnseal:
                        PollReloadedUnseal();
                        break;
                    case ReloadPhase.VerifyDisposalAndGc:
                        RunReloadDisposalAndGc();
                        break;
                }
            }
            catch (Exception ex)
            {
                Fail("RELOAD_EXCEPTION in " + reloadPhase + ": " + ex.GetType().Name + ": " + ex.Message);
                Finish();
            }
        }

        private static void RunReloadVerifyLoaded()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null) return;

            worker = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(IsCapableCraftAndSocial)
                ?? map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            EnsureCapableWorker(worker);

            // 1. TradeShip statue survived save/reload
            TradeShip ship = map.passingShipManager.passingShips.OfType<TradeShip>()
                .FirstOrDefault(s => s.Goods.OfType<Thing_AsfrLivingStatue>().Any(st => st.OriginalPawnId == savedShipStatuePawnId));
            Check(ship != null, "RELOAD_1_TRADESHIP_STATUE_SURVIVED", "pawnId=" + savedShipStatuePawnId);

            // 2. Settlement statue survived save/reload
            Settlement settlement = Find.WorldObjects.Settlements.FirstOrDefault(s => s.ID == savedSettlementId);
            Thing_AsfrLivingStatue setStatue = settlement != null
                ? settlement.Goods.OfType<Thing_AsfrLivingStatue>().FirstOrDefault(st => st.OriginalPawnId == savedSettlementStatuePawnId)
                : null;
            Check(setStatue != null && setStatue.HasInnerPawn, "RELOAD_2_SETTLEMENT_STATUE_SURVIVED",
                "pawnId=" + savedSettlementStatuePawnId);

            // 3. Caravan trader statue survived save/reload
            Pawn carTrader = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == savedCaravanTraderPawnId);
            Thing_AsfrLivingStatue carStatue = carTrader != null && carTrader.inventory != null
                ? carTrader.inventory.innerContainer.OfType<Thing_AsfrLivingStatue>()
                    .FirstOrDefault(st => st.OriginalPawnId == savedCaravanStatuePawnId)
                : null;
            Check(carStatue != null && carStatue.HasInnerPawn, "RELOAD_3_CARAVAN_STATUE_SURVIVED");

            // 4. Bought-but-unsealed statue retained PendingJoinIdentity
            reloadPendingBuyStatue = map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>()
                .FirstOrDefault(s => s.thingIDNumber == savedPendingBuyStatueId);
            AsfrPendingJoinIdentity expectedId = ModsConfig.IdeologyActive
                ? AsfrPendingJoinIdentity.Slave
                : AsfrPendingJoinIdentity.Colonist;
            Check(reloadPendingBuyStatue != null
                && reloadPendingBuyStatue.HasInnerPawn
                && reloadPendingBuyStatue.PendingJoinIdentity == expectedId
                && !reloadPendingBuyStatue.PendingJoinApplied,
                "RELOAD_4_BOUGHT_UNSEALED_PENDING_IDENTITY_SURVIVED");
            reloadPendingBuyPawn = reloadPendingBuyStatue != null ? reloadPendingBuyStatue.InnerPawn : null;

            // 2b. Previously sold & departed human statue pawn has zero WorldPawn/ActiveByPawnId residue after cold reload
            if (savedSoldDepartedPawnId > 0)
            {
                Check(!IsInActiveByPawnId(savedSoldDepartedPawnId)
                    && !Find.WorldPawns.AllPawnsAliveOrDead.Any(p => p.thingIDNumber == savedSoldDepartedPawnId),
                    "RELOAD_2B_SOLD_DEPARTED_PAWN_ZERO_LEAK",
                    "pawnId=" + savedSoldDepartedPawnId);
            }

            // 5a. Still-sold human statue in reloadShip kept soldSlaveSettled == true; duplicate callback after reload does NOT re-fire!
            Thing_AsfrLivingStatue stillSoldSt = ship != null
                ? ship.Goods.OfType<Thing_AsfrLivingStatue>()
                    .FirstOrDefault(st => st.OriginalPawnId == savedStillSoldShipStatuePawnId)
                : null;
            Check(stillSoldSt != null && stillSoldSt.SoldSlaveSettled, "RELOAD_5A_STILL_SOLD_FLAG_SURVIVED");
            if (stillSoldSt != null && ship != null)
            {
                int soldBeforeDup = GetSoldSlaveCount();
                stillSoldSt.PreTraded(TradeAction.PlayerSells, worker, ship);
                Check(GetSoldSlaveCount() == soldBeforeDup, "RELOAD_5A_STILL_SOLD_NO_DUP_AFTER_RELOAD");
            }

            // 5b. Sold-then-bought-back statue kept soldSlaveSettled == false across reload; reselling settles SoldSlave +1 again!
            Thing_AsfrLivingStatue bbSt = map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>()
                .FirstOrDefault(s => s.thingIDNumber == savedBuybackSoldStatueId);
            Check(bbSt != null && !bbSt.SoldSlaveSettled, "RELOAD_5B_BUYBACK_RESET_SURVIVED");
            if (bbSt != null && ship != null)
            {
                int soldBefore = GetSoldSlaveCount();
                bbSt.PreTraded(TradeAction.PlayerSells, worker, ship);
                Check(GetSoldSlaveCount() == soldBefore + 1 && bbSt.SoldSlaveSettled,
                    "RELOAD_5B_BUYBACK_RESELL_SETTLES_AFTER_RELOAD");
            }

            // 6. Pending carry-release statue survived as Pending -> let periodic retry drop it ONCE!
            reloadPendingCarryStatue = map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>()
                .FirstOrDefault(s => s.thingIDNumber == savedPendingCarryStatueId);
            Check(reloadPendingCarryStatue != null
                && (pendingCarryPhaseAtLoad == AsfrGearReleasePhase.Pending
                    || reloadPendingCarryStatue.GearReleasePhase == AsfrGearReleasePhase.Pending),
                "RELOAD_6_PENDING_CARRY_SURVIVED_AS_PENDING",
                "atLoad=" + pendingCarryPhaseAtLoad + " now=" + (reloadPendingCarryStatue != null ? reloadPendingCarryStatue.GearReleasePhase.ToString() : "null"));

            // 7. WorldPawnGC protects inner Pawns (and carried items)
            if (reloadPendingBuyPawn != null && WorldPawnGcCriticalMethod != null && Find.WorldPawns != null && Find.WorldPawns.gc != null)
            {
                string reason = WorldPawnGcCriticalMethod.Invoke(Find.WorldPawns.gc, new object[] { reloadPendingBuyPawn }) as string;
                Check(!string.IsNullOrEmpty(reason), "RELOAD_7_WORLDPWNGC_PROTECTS_INNER_PAWN", "reason=" + reason);
            }

            reloadPhase = ReloadPhase.WaitPendingCarryRetry;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        private static void PollReloadPendingCarry()
        {
            if (reloadPendingCarryStatue != null && reloadPendingCarryStatue.GearReleasePhase == AsfrGearReleasePhase.Completed)
            {
                Thing droppedGold = map.listerThings.AllThings.FirstOrDefault(t => t.thingIDNumber == savedPendingCarryItemId);
                Check(droppedGold != null && droppedGold.Spawned && droppedGold.stackCount == 12
                    && reloadPendingCarryStatue.InnerPawn.carryTracker.CarriedThing == null,
                    "RELOAD_6_PENDING_CARRY_RELEASED_ONCE_AFTER_RELOAD");

                // Start unseal on reloadPendingBuyStatue
                if (reloadPendingBuyStatue != null && reloadPendingBuyStatue.Spawned)
                {
                    Thing antidote = map.listerThings.ThingsOfDef(
                        DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName)).FirstOrDefault();
                    if (antidote == null)
                    {
                        antidote = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName));
                        antidote.stackCount = 2;
                        GenPlace.TryPlaceThing(antidote, worker.Position, map, ThingPlaceMode.Near);
                    }

                    Job unseal = JobDriver_UnsealStatue.CreateJob(reloadPendingBuyStatue, antidote);
                    reloadPendingBuyStatue.UnsealDesignated = true;
                    worker.jobs.TryTakeOrderedJob(unseal, JobTag.Misc);
                    reloadPhase = ReloadPhase.WaitReloadedUnseal;
                    phaseStartTick = Find.TickManager.TicksGame;
                    return;
                }

                reloadPhase = ReloadPhase.VerifyDisposalAndGc;
                return;
            }

            if (Find.TickManager.TicksGame - phaseStartTick > 600)
            {
                Fail("RELOAD_6_PENDING_CARRY_RETRY_TIMEOUT");
                reloadPhase = ReloadPhase.VerifyDisposalAndGc;
            }
        }

        private static void PollReloadedUnseal()
        {
            if (reloadPendingBuyPawn != null && reloadPendingBuyPawn.Spawned
                && (reloadPendingBuyStatue == null || reloadPendingBuyStatue.Destroyed))
            {
                bool idOk = ModsConfig.IdeologyActive
                    ? reloadPendingBuyPawn.IsSlaveOfColony && reloadPendingBuyPawn.Faction == Faction.OfPlayer
                    : reloadPendingBuyPawn.Faction == Faction.OfPlayer && !reloadPendingBuyPawn.IsSlaveOfColony;
                Check(idOk && GetPendingJoinAppliedCount() == 1,
                    "RELOAD_4_UNSEAL_APPLIED_IDENTITY_EXACTLY_ONCE",
                    "appliedCount=" + GetPendingJoinAppliedCount());
                reloadPhase = ReloadPhase.VerifyDisposalAndGc;
                return;
            }

            if (Find.TickManager.TicksGame - phaseStartTick > JobTimeoutTicks)
            {
                Fail("RELOAD_4_UNSEAL_TIMEOUT");
                reloadPhase = ReloadPhase.VerifyDisposalAndGc;
            }
        }

        private static void RunReloadDisposalAndGc()
        {
            // Depart TradeShip -> verify 0 WorldPawn & 0 ActiveByPawnId for savedShipStatuePawnId
            TradeShip ship = map.passingShipManager.passingShips.OfType<TradeShip>()
                .FirstOrDefault(s => s.Goods.OfType<Thing_AsfrLivingStatue>().Any(st => st.OriginalPawnId == savedShipStatuePawnId));
            if (ship != null)
            {
                ship.Depart();
            }
            Check(!IsInActiveByPawnId(savedShipStatuePawnId)
                && !Find.WorldPawns.AllPawnsAliveOrDead.Any(p => p.thingIDNumber == savedShipStatuePawnId),
                "RELOAD_8_TRADESHIP_DEPART_CLEAN");

            // Restock Settlement -> verify old statue's inner pawn has 0 WorldPawn & 0 ActiveByPawnId
            Settlement settlement = Find.WorldObjects.Settlements.FirstOrDefault(s => s.ID == savedSettlementId);
            if (settlement != null)
            {
                settlement.trader.TryDestroyStock();
                List<Thing> _ = settlement.Goods.ToList();
            }
            Check(!IsInActiveByPawnId(savedSettlementStatuePawnId)
                && !Find.WorldPawns.AllPawnsAliveOrDead.Any(p => p.thingIDNumber == savedSettlementStatuePawnId),
                "RELOAD_8_SETTLEMENT_RESTOCK_CLEAN");

            reloadPhase = ReloadPhase.Done;
            Finish();
        }

        // =========================================================================
        // Legacy Alpha.2 Save Compatibility Check (-me-asfr-alpha3-legacy-reload)
        // =========================================================================
        private static void RunLegacyAlpha2Check()
        {
            Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            List<Thing_AsfrLivingStatue> statues = new List<Thing_AsfrLivingStatue>();
            foreach (Map mp in Find.Maps)
            {
                statues.AddRange(mp.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>());
            }

            Check(statues.Count > 0, "LEGACY_ALPHA2_STATUES_FOUND", "count=" + statues.Count);
            bool allClean = true;
            for (int i = 0; i < statues.Count; i++)
            {
                Thing_AsfrLivingStatue st = statues[i];
                bool defaultsOk = st.TradeOrigin == AsfrStatueTradeOrigin.PlayerCreated
                    && st.TradeOwnership == AsfrStatueTradeOwnership.Player
                    && st.PendingJoinIdentity == AsfrPendingJoinIdentity.None
                    && !st.PendingJoinApplied
                    && !st.SoldSlaveSettled
                    && !st.IsForbidden(Faction.OfPlayer)
                    && st.HasInnerPawn
                    && st.MarketValue > 0f;
                if (!defaultsOk)
                {
                    allClean = false;
                    Fail("LEGACY_ALPHA2_STATUE_MISMATCH uid=" + st.StatueUid
                        + " origin=" + st.TradeOrigin
                        + " forbidden=" + st.IsForbidden(Faction.OfPlayer)
                        + " mv=" + st.MarketValue);
                }
            }

            Check(allClean, "LEGACY_ALPHA2_ALL_DEFAULTS_AND_UNFORBID_PRESERVED", "checked=" + statues.Count);
            Finish();
        }

        // =========================================================================
        // Helpers
        // =========================================================================
        private static void ValidateGeneratedTraderStatue(Thing_AsfrLivingStatue st, string tag)
        {
            Pawn inner = st.InnerPawn;
            Check(st.HasInnerPawn && inner != null && !inner.Dead && !inner.Destroyed,
                "TASK_F_" + tag + "_REAL_INNER_PAWN");
            Check(!string.IsNullOrEmpty(st.StatueUid) && st.HasValidBodySizeSnapshot,
                "TASK_F_" + tag + "_UID_AND_SNAPSHOT");
            Check(inner.RaceProps.Humanlike && inner.ageTracker.Adult
                && inner.ageTracker.AgeBiologicalYears >= 18 && inner.ageTracker.AgeBiologicalYears <= 55,
                "TASK_F_" + tag + "_ADULT_18_55",
                "age=" + inner.ageTracker.AgeBiologicalYears);
            Check(st.MaterialDefName != "MEASFR_Ice" && st.MaterialDefName != "MEASFR_Obsidian",
                "TASK_F_" + tag + "_ALLOWED_MATERIAL", "mat=" + st.MaterialDefName);
            int gearCount;
            float gearVal = AsfrStatueValueRules.ComputeResidualGearMarketValue(inner, out gearCount);
            Check(gearCount == 0 && gearVal == 0f, "TASK_F_" + tag + "_ZERO_EXTERNAL_GEAR");
            Check(Find.WorldPawns != null && !Find.WorldPawns.Contains(inner),
                "TASK_F_" + tag + "_NOT_IN_WORLDPAWNS");
            Check(st.TradeOrigin == AsfrStatueTradeOrigin.TraderGenerated
                && st.TradeOwnership == AsfrStatueTradeOwnership.Trader,
                "TASK_F_" + tag + "_TRADER_METADATA");
        }

        private static bool ExecuteDirectSell(ITrader trader, Pawn neg, Thing_AsfrLivingStatue statue)
        {
            TradeSession.SetupWith(trader, neg, giftMode: false);
            try
            {
                Tradeable trad = TransferableUtility.TradeableMatching(statue, TradeSession.deal.AllTradeables);
                if (trad == null || !trad.TraderWillTrade)
                {
                    return false;
                }

                trad.AdjustTo(trad.GetMinimumToTransfer());
                bool actuallyTraded;
                return TradeSession.deal.TryExecute(out actuallyTraded) && actuallyTraded;
            }
            finally
            {
                TradeSession.Close();
            }
        }

        private static bool ExecuteDirectBuy(ITrader trader, Pawn neg, Thing_AsfrLivingStatue statue)
        {
            TradeSession.SetupWith(trader, neg, giftMode: false);
            try
            {
                Tradeable trad = TransferableUtility.TradeableMatching(statue, TradeSession.deal.AllTradeables);
                if (trad == null || !trad.TraderWillTrade)
                {
                    return false;
                }

                trad.AdjustTo(trad.GetMaximumToTransfer());
                bool actuallyTraded;
                return TradeSession.deal.TryExecute(out actuallyTraded) && actuallyTraded;
            }
            finally
            {
                TradeSession.Close();
            }
        }

        private static FloatMenuOption FindReclaimOption(List<FloatMenuOption> opts)
        {
            if (opts == null) return null;
            string decompPrefix = MindExpansionText.T("MEASFR_Float_ReclaimStatue_Decompose", "").Trim();
            string smeltPrefix = MindExpansionText.T("MEASFR_Float_ReclaimStatue_Smelt", "").Trim();
            for (int i = 0; i < opts.Count; i++)
            {
                FloatMenuOption o = opts[i];
                if (o == null || string.IsNullOrEmpty(o.Label)) continue;
                if ((!string.IsNullOrEmpty(decompPrefix) && o.Label.Contains(decompPrefix))
                    || (!string.IsNullOrEmpty(smeltPrefix) && o.Label.Contains(smeltPrefix))
                    || o.Label.IndexOf("Decompose", StringComparison.OrdinalIgnoreCase) >= 0
                    || o.Label.IndexOf("Smelt", StringComparison.OrdinalIgnoreCase) >= 0
                    || o.Label.Contains("分解")
                    || o.Label.Contains("熔炼"))
                {
                    return o;
                }
            }

            return null;
        }

        private static Thing_AsfrLivingStatue MaterializeNow(Pawn target, string materialDefName, string sourceKey)
        {
            AsfrApi.Apply(target, materialDefName, AsfrSolidificationRules.SealedSeverity, sourceKey, true);
            Thing_AsfrLivingStatue created;
            GameComponent_AsfrMigration.TryMaterializePawn(target, out created);
            return created;
        }

        private static bool IsCapableCraftAndSocial(Pawn p)
        {
            if (p == null || p.Dead || p.Destroyed || p.Downed || p.skills == null)
            {
                return false;
            }

            SkillRecord craft = p.skills.GetSkill(SkillDefOf.Crafting);
            SkillRecord social = p.skills.GetSkill(SkillDefOf.Social);
            return craft != null && !craft.TotallyDisabled
                && social != null && !social.TotallyDisabled
                && !p.WorkTagIsDisabled(WorkTags.Crafting)
                && !p.WorkTagIsDisabled(WorkTags.Social)
                && !p.WorkTagIsDisabled(WorkTags.Caring)
                && !p.WorkTagIsDisabled(WorkTags.ManualDumb);
        }

        private static Pawn GenerateCapableAdultColonist(Map m, IntVec3 pos)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                Pawn p = GenerateAdultColonist(m, pos);
                if (IsCapableCraftAndSocial(p))
                {
                    return p;
                }

                p.DeSpawn(DestroyMode.Vanish);
                p.Destroy(DestroyMode.Vanish);
                if (Find.WorldPawns != null && Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
                if (!p.Discarded) p.Discard(true);
            }

            return GenerateAdultColonist(m, pos);
        }

        private static Pawn GenerateAdultColonist(Map m, IntVec3 pos)
        {
            PawnGenerationRequest req = new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                m.Tile,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false);
            req.AllowedDevelopmentalStages = DevelopmentalStage.Adult;
            req.BiologicalAgeRange = new FloatRange(22f, 38f);
            Pawn p = PawnGenerator.GeneratePawn(req);
            GenSpawn.Spawn(p, pos, m);
            return p;
        }

        private static Pawn GenerateNonPlayerHuman(Map m, IntVec3 pos, Faction fac)
        {
            PawnGenerationRequest req = new PawnGenerationRequest(
                PawnKindDefOf.Villager,
                fac,
                PawnGenerationContext.NonPlayer,
                m.Tile,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false);
            req.AllowedDevelopmentalStages = DevelopmentalStage.Adult;
            req.BiologicalAgeRange = new FloatRange(22f, 40f);
            Pawn p = PawnGenerator.GeneratePawn(req);
            GenSpawn.Spawn(p, pos, m);
            return p;
        }

        private static Pawn SpawnAnimal(string kindDefName, IntVec3 pos, Faction fac)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamed(kindDefName);
            PawnGenerationRequest req = new PawnGenerationRequest(
                kind,
                fac,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false);
            req.AllowedDevelopmentalStages = DevelopmentalStage.Adult;
            Pawn p = PawnGenerator.GeneratePawn(req);
            GenSpawn.Spawn(p, pos, map);
            return p;
        }

        private static Pawn GenerateVisitingCaravanTrader(Map m, IntVec3 pos, Faction fac)
        {
            Pawn trader = GenerateNonPlayerHuman(m, pos, fac);
            if (trader.trader == null)
            {
                trader.trader = new Pawn_TraderTracker(trader);
            }
            trader.trader.traderKind = DefDatabase<TraderKindDef>.GetNamed("Caravan_Outlander_PirateMerchant");
            if (trader.mindState != null)
            {
                trader.mindState.wantsToTradeWithColony = true;
            }
            Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = 8000;
            trader.inventory.innerContainer.TryAdd(silver, false);
            return trader;
        }

        private static Faction FindNonPlayerHumanFaction()
        {
            return Find.FactionManager.AllFactionsVisible
                .FirstOrDefault(f => f != null && !f.IsPlayer && f.def.humanlikeFaction && !f.Hidden)
                ?? Find.FactionManager.AllFactions.FirstOrDefault(f => f != null && !f.IsPlayer && f.def.humanlikeFaction);
        }

        private static Settlement FindOrEnsureOutlanderSettlement(bool allowAntiSlavery)
        {
            return Find.WorldObjects.Settlements
                .FirstOrDefault(s => s != null
                    && s.Faction != null
                    && !s.Faction.IsPlayer
                    && s.trader != null
                    && s.TraderKind != null
                    && s.TraderKind.defName == "Base_Outlander_Standard");
        }

        private static void EnsureFactionAllowsSlavery(Faction fac)
        {
            if (!ModsConfig.IdeologyActive || fac == null || fac.ideos == null || fac.ideos.PrimaryIdeo == null)
            {
                return;
            }

            if (AsfrTradeRules.IsAntiSlaveryFaction(fac))
            {
                PreceptDef acceptable = DefDatabase<PreceptDef>.GetNamedSilentFail("Slavery_Acceptable");
                if (acceptable != null)
                {
                    SetIdeoSlaveryPrecept(fac.ideos.PrimaryIdeo, acceptable);
                }
            }
        }

        private static Precept SetIdeoSlaveryPrecept(Ideo ideo, PreceptDef newDef)
        {
            if (ideo == null || newDef == null) return null;
            Precept existing = ideo.PreceptsListForReading
                .FirstOrDefault(p => p != null && p.def != null && p.def.issue != null && p.def.issue.defName == "Slavery");
            if (existing != null)
            {
                ideo.RemovePrecept(existing, false);
            }

            ideo.AddPrecept(PreceptMaker.MakePrecept(newDef), true, null, null);
            return existing;
        }

        private static void EnsureCapableWorker(Pawn p)
        {
            if (p == null) return;
            if (p.story != null && p.story.traits != null)
            {
                p.story.traits.allTraits.Clear();
            }
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                if (!p.WorkTypeIsDisabled(WorkTypeDefOf.Crafting)) p.workSettings.SetPriority(WorkTypeDefOf.Crafting, 1);
                if (!p.WorkTypeIsDisabled(WorkTypeDefOf.Hauling)) p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
                if (!p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)) p.workSettings.SetPriority(WorkTypeDefOf.Doctor, 1);
            }
            if (p.skills != null)
            {
                SkillRecord craft = p.skills.GetSkill(SkillDefOf.Crafting);
                if (craft != null) craft.Level = 10;
                SkillRecord social = p.skills.GetSkill(SkillDefOf.Social);
                if (social != null) social.Level = 10;
            }
            if (p.needs != null)
            {
                if (p.needs.food != null) p.needs.food.CurLevel = 1f;
                if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
                if (p.needs.mood != null) p.needs.mood.CurLevel = 0.8f;
            }
        }

        private static void ClearCellForTest(IntVec3 c)
        {
            if (!c.InBounds(map)) return;
            // Clear overhead roof BEFORE destroying rock walls so mountain roofs never collapse onto the arena.
            if (map.roofGrid != null)
            {
                map.roofGrid.SetRoof(c, null);
            }
            List<Thing> things = c.GetThingList(map).ToList();
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t == null || t is Pawn || t is Building_AsfrDisplayStand || t == stonecutterTable) continue;
                t.Destroy(DestroyMode.Vanish);
            }
            TerrainDef ter = c.GetTerrain(map);
            if (ter != null && (ter.passability == Traversability.Impassable || ter.IsWater))
            {
                map.terrainGrid.SetTerrain(c, TerrainDefOf.Soil);
            }
        }

        private static void CleanupTestTraderPawn(Pawn trader)
        {
            if (trader == null) return;
            if (trader.inventory != null && trader.inventory.innerContainer != null)
            {
                List<Thing_AsfrLivingStatue> heldStatues = trader.inventory.innerContainer
                    .OfType<Thing_AsfrLivingStatue>().ToList();
                for (int i = 0; i < heldStatues.Count; i++)
                {
                    trader.inventory.innerContainer.Remove(heldStatues[i]);
                    DestroyTestStatueClean(heldStatues[i]);
                }
            }
            if (trader.Spawned) trader.DeSpawn(DestroyMode.Vanish);
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(trader)) Find.WorldPawns.RemovePawn(trader);
            if (!trader.Destroyed) trader.Destroy(DestroyMode.Vanish);
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(trader)) Find.WorldPawns.RemovePawn(trader);
            if (!trader.Discarded) trader.Discard(true);
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(trader)) Find.WorldPawns.RemovePawn(trader);
        }

        private static int CountMapThings(ThingDef def)
        {
            if (map == null || def == null) return 0;
            int sum = 0;
            List<Thing> list = map.listerThings.ThingsOfDef(def);
            for (int i = 0; i < list.Count; i++) sum += list[i].stackCount;
            return sum;
        }

        private static void DestroyTestStatueClean(Thing_AsfrLivingStatue st)
        {
            if (st == null || st.Destroyed) return;
            Pawn inner = st.InnerPawn;
            if (inner != null)
            {
                ThingOwner held = st.GetDirectlyHeldThings();
                if (held != null && held.Contains(inner)) held.Remove(inner);
                if (Find.WorldPawns != null && Find.WorldPawns.Contains(inner)) Find.WorldPawns.RemovePawn(inner);
                if (!inner.Destroyed) inner.Destroy(DestroyMode.Vanish);
                if (Find.WorldPawns != null && Find.WorldPawns.Contains(inner)) Find.WorldPawns.RemovePawn(inner);
                if (!inner.Discarded) inner.Discard(true);
                if (Find.WorldPawns != null && Find.WorldPawns.Contains(inner)) Find.WorldPawns.RemovePawn(inner);
            }
            st.Destroy(DestroyMode.Vanish);
        }

        private static void SetGearDropGate(Func<Thing, string, bool> hook)
        {
            if (GearDropGateProp != null) GearDropGateProp.SetValue(null, hook);
        }

        private static void SetStockRollHook(Func<TraderKindDef, float, bool> hook)
        {
            if (StockRollHookProp != null) StockRollHookProp.SetValue(null, hook);
        }

        private static void SetFactoryFailHook(Func<Pawn, bool> hook)
        {
            if (FactoryFailHookProp != null) FactoryFailHookProp.SetValue(null, hook);
        }

        private static int GetSoldSlaveCount()
        {
            return SoldSlaveCountProp != null ? (int)SoldSlaveCountProp.GetValue(null) : 0;
        }

        private static int GetPendingJoinAppliedCount()
        {
            return PendingJoinCountProp != null ? (int)PendingJoinCountProp.GetValue(null) : 0;
        }

        private static bool IsInActiveByPawnId(int pawnId)
        {
            if (ActiveByPawnIdField == null || pawnId < 0) return false;
            var dict = ActiveByPawnIdField.GetValue(null) as System.Collections.IDictionary;
            return dict != null && dict.Contains(pawnId);
        }

        private static int GetActiveByPawnIdCount()
        {
            if (ActiveByPawnIdField == null) return 0;
            var dict = ActiveByPawnIdField.GetValue(null) as System.Collections.IDictionary;
            return dict != null ? dict.Count : 0;
        }

        private static void WriteMarker()
        {
            string path = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
            string[] lines =
            {
                "shipPawnId=" + savedShipStatuePawnId,
                "settlementId=" + savedSettlementId,
                "settlementPawnId=" + savedSettlementStatuePawnId,
                "caravanTraderId=" + savedCaravanTraderPawnId,
                "caravanPawnId=" + savedCaravanStatuePawnId,
                "pendingBuyStatueId=" + savedPendingBuyStatueId,
                "pendingBuyPawnId=" + savedPendingBuyPawnId,
                "buybackSoldStatueId=" + savedBuybackSoldStatueId,
                "stillSoldShipPawnId=" + savedStillSoldShipStatuePawnId,
                "soldDepartedPawnId=" + savedSoldDepartedPawnId,
                "pendingCarryStatueId=" + savedPendingCarryStatueId,
                "pendingCarryItemId=" + savedPendingCarryItemId,
                "pendingCarryBlockedTick=" + savedPendingCarryBlockedTick
            };
            File.WriteAllLines(path, lines);
        }

        private static void LoadMarker()
        {
            string path = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
            if (!File.Exists(path)) return;
            foreach (string line in File.ReadAllLines(path))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                int v;
                if (!int.TryParse(line.Substring(eq + 1).Trim(), out v)) continue;
                switch (k)
                {
                    case "shipPawnId": savedShipStatuePawnId = v; break;
                    case "settlementId": savedSettlementId = v; break;
                    case "settlementPawnId": savedSettlementStatuePawnId = v; break;
                    case "caravanTraderId": savedCaravanTraderPawnId = v; break;
                    case "caravanPawnId": savedCaravanStatuePawnId = v; break;
                    case "pendingBuyStatueId": savedPendingBuyStatueId = v; break;
                    case "pendingBuyPawnId": savedPendingBuyPawnId = v; break;
                    case "buybackSoldStatueId": savedBuybackSoldStatueId = v; break;
                    case "stillSoldShipPawnId": savedStillSoldShipStatuePawnId = v; break;
                    case "soldDepartedPawnId": savedSoldDepartedPawnId = v; break;
                    case "pendingCarryStatueId": savedPendingCarryStatueId = v; break;
                    case "pendingCarryItemId": savedPendingCarryItemId = v; break;
                    case "pendingCarryBlockedTick": savedPendingCarryBlockedTick = v; break;
                }
            }
        }

        private static string ParseArgValue(string prefix)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] != null && args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i].Substring(prefix.Length).Trim('"');
                }
            }
            return null;
        }

        private static string CurrentPrefix
        {
            get
            {
                if (legacyMode) return LegacyPrefix;
                if (reloadMode) return ReloadPrefix;
                return Prefix;
            }
        }

        private static void Info(string msg)
        {
            Log.Message(CurrentPrefix + msg);
        }

        private static void Check(bool cond, string name, string detail = "")
        {
            if (cond)
            {
                passCount++;
                Log.Message(CurrentPrefix + "PASS " + name + (string.IsNullOrEmpty(detail) ? "" : " " + detail));
            }
            else
            {
                failCount++;
                Log.Error(CurrentPrefix + "FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " " + detail));
            }
        }

        private static void Fail(string msg)
        {
            failCount++;
            Log.Error(CurrentPrefix + "FAIL " + msg);
        }

        private static void Finish()
        {
            if (finished) return;
            finished = true;
            active = false;
            SetGearDropGate(null);
            SetStockRollHook(null);
            SetFactoryFailHook(null);
            string verdict = failCount == 0 ? "PASS" : "FAIL";
            Log.Message(CurrentPrefix + "RESULT=" + verdict + " pass=" + passCount + " fail=" + failCount);
            Application.Quit();
        }
    }
}
