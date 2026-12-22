using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
    /// Alpha.2 verification suite:
    ///   -me-asfr-alpha2               : Plan A/B display-stand storage fix (full 60,000-tick day
    ///                                   stay check + Critical pull), Core seal/touch/unseal path,
    ///                                   all 5 DLC probes (Royalty, Ideology, Biotech child & mech,
    ///                                   Anomaly entity, Odyssey gravship takeoff/landing), save.
    ///   -me-asfr-alpha2-reload        : Fresh-process cold reload of ME_ASFR_Alpha2.rws (stand
    ///                                   registry + storage settings + slave + no-replay).
    ///   -me-asfr-alpha2-legacy-reload : Fresh-process cold reload of a real v0.4.0-alpha.1 save
    ///                                   (ME_ASFR_M31.rws without Building_Storage settings XML) to
    ///                                   verify stand settings auto-init and registration survival.
    /// </summary>
    public static class AsfrAlpha2Runner
    {
        public const string Prefix = "[ASFR-Alpha2] ";
        public const string ReloadPrefix = "[ASFR-Alpha2Reload] ";
        public const string LegacyPrefix = "[ASFR-Alpha2Legacy] ";
        public const string SaveName = "ME_ASFR_Alpha2";
        public const string MarkerFileName = "ME_ASFR_Alpha2.marker";
        public const string LegacySaveName = "ME_ASFR_M31";

        private const int FullDayTicks = 60000;
        private const int JobTimeoutTicks = 12000;
        private const float OverallTimeoutSeconds = 480f;

        private enum Phase
        {
            Idle,
            Setup,
            WaitFullDayStay,
            StartCriticalPull,
            WaitCriticalPull,
            StartTouch,
            WaitTouch,
            StartUnseal,
            WaitUnseal,
            RunDlcProbes,
            StartSlaveUnseal,
            WaitSlaveUnseal,
            StartRoyaltyUnseal,
            WaitRoyaltyUnseal,
            RunGravshipProbe,
            SaveAndQuit,
            Done
        }

        private static bool active;
        private static bool finished;
        private static bool reloadMode;
        private static bool legacyMode;
        private static Phase phase;
        private static float startReal;
        private static int passCount;
        private static int failCount;
        private static int phaseStartTick;
        private static int lastHeartbeatTick;

        private static Map map;
        private static IntVec3 origin;
        private static Pawn hauler;
        private static Pawn coreSubject;
        private static Pawn rescuer;
        private static Pawn animalTarget;
        private static Thing_AsfrLivingStatue animalStatue;
        private static Thing_AsfrLivingStatue humanStatue;
        private static Building_AsfrDisplayStand animalStand;
        private static Building_AsfrDisplayStand humanStand;
        private static Zone_Stockpile normalStockpile;
        private static Zone_Stockpile preferredStockpile;
        private static Thing looseSteelControl;
        private static int coreExpBefore;

        // DLC probe refs
        private static Pawn slavePawn;
        private static Thing_AsfrLivingStatue slaveStatue;
        private static Pawn royaltyPawn;
        private static Thing_AsfrLivingStatue royaltyStatue;
        private static RoyalTitleDef royaltyExpectedTitle;
        private static Building_AsfrDisplayStand gravStand;
        private static Thing_AsfrLivingStatue gravStatue;
        private static Pawn gravInnerPawn;

        // Cold reload state
        private static int reloadStartTick;
        private static int expectedStandId;
        private static int expectedStatueId;
        private static int expectedCoreSubjectId;
        private static int expectedCoreExpCount;
        private static int expectedSlaveId;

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
            phase = Phase.Setup;
            startReal = Time.realtimeSinceStartup;
            Info("begin Alpha.2 5-DLC + DisplayStand suite; activeDLCs="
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

        public static void OnColdLoaded()
        {
            reloadStartTick = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }

            if (reloadMode)
            {
                ReadMarker();
                RInfo("loaded " + SaveName + " tick=" + reloadStartTick + "; waiting 120 ticks");
            }
            else if (legacyMode)
            {
                LInfo("loaded legacy alpha.1 save " + LegacySaveName + " tick=" + reloadStartTick + "; waiting 60 ticks");
            }
        }

        private static void Reset()
        {
            active = false;
            finished = false;
            reloadMode = false;
            legacyMode = false;
            phase = Phase.Idle;
            passCount = 0;
            failCount = 0;
            phaseStartTick = 0;
            lastHeartbeatTick = 0;
            map = null;
            hauler = null;
            coreSubject = null;
            rescuer = null;
            animalTarget = null;
            animalStatue = null;
            humanStatue = null;
            animalStand = null;
            humanStand = null;
            normalStockpile = null;
            preferredStockpile = null;
            looseSteelControl = null;
            slavePawn = null;
            slaveStatue = null;
            royaltyPawn = null;
            royaltyStatue = null;
            royaltyExpectedTitle = null;
            gravStand = null;
            gravStatue = null;
            gravInnerPawn = null;
        }

        public static void Update()
        {
            if (!active || finished)
            {
                return;
            }

            if (Find.TickManager != null && Find.TickManager.CurTimeSpeed != TimeSpeed.Ultrafast)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }

            if (Time.realtimeSinceStartup - startReal > OverallTimeoutSeconds)
            {
                Check("OVERALL_TIMEOUT", false, "exceeded " + OverallTimeoutSeconds + "s in phase=" + phase);
                Finish();
            }
        }

        public static void Tick()
        {
            if (!active || finished || Find.TickManager == null)
            {
                return;
            }

            try
            {
                int now = Find.TickManager.TicksGame;
                if (reloadMode)
                {
                    if (now - reloadStartTick >= 120)
                    {
                        VerifyColdReload();
                        Finish();
                    }
                    return;
                }

                if (legacyMode)
                {
                    if (now - reloadStartTick >= 60)
                    {
                        VerifyLegacyAlpha1Reload();
                        Finish();
                    }
                    return;
                }

                switch (phase)
                {
                    case Phase.Setup:
                        if (now < 15) return;
                        DoSetup();
                        break;
                    case Phase.WaitFullDayStay:
                        DoWaitFullDayStay(now);
                        break;
                    case Phase.StartCriticalPull:
                        DoStartCriticalPull(now);
                        break;
                    case Phase.WaitCriticalPull:
                        DoWaitCriticalPull(now);
                        break;
                    case Phase.StartTouch:
                        DoStartTouch(now);
                        break;
                    case Phase.WaitTouch:
                        DoWaitTouch(now);
                        break;
                    case Phase.StartUnseal:
                        DoStartUnseal(now);
                        break;
                    case Phase.WaitUnseal:
                        DoWaitUnseal(now);
                        break;
                    case Phase.RunDlcProbes:
                        DoRunDlcProbes(now);
                        break;
                    case Phase.StartSlaveUnseal:
                        DoStartSlaveUnseal(now);
                        break;
                    case Phase.WaitSlaveUnseal:
                        DoWaitSlaveUnseal(now);
                        break;
                    case Phase.StartRoyaltyUnseal:
                        DoStartRoyaltyUnseal(now);
                        break;
                    case Phase.WaitRoyaltyUnseal:
                        DoWaitRoyaltyUnseal(now);
                        break;
                    case Phase.RunGravshipProbe:
                        DoRunGravshipProbe();
                        break;
                    case Phase.SaveAndQuit:
                        DoSaveAndQuit();
                        break;
                }
            }
            catch (Exception ex)
            {
                Check("UNHANDLED_EXCEPTION_" + phase, false, ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        private static void DoSetup()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("MAP_READY", map != null);
            if (map == null) { Finish(); return; }

            origin = map.Center;
            ClearOpenArea(origin, 14);

            // Spawn dedicated healthy adult pawns (hauler, rescuer, coreSubject)
            hauler = SpawnHealthyColonist(origin + new IntVec3(-2, 0, 0), "AlphaHauler");
            rescuer = SpawnHealthyColonist(origin + new IntVec3(-2, 0, 2), "AlphaRescuer");
            coreSubject = SpawnHealthyColonist(origin + new IntVec3(0, 0, 2), "AlphaSubject");

            // Give hauler top Hauling priority and disable distractions
            SetWorkPriority(hauler, WorkTypeDefOf.Hauling, 1);
            SetWorkPriority(rescuer, WorkTypeDefOf.Doctor, 1);
            SetWorkPriority(rescuer, WorkTypeDefOf.Hauling, 2);

            // Complete unseal research so antidote / unseal work is available
            ResearchProjectDef unsealResearch = DefDatabase<ResearchProjectDef>.GetNamedSilentFail("MEASFR_ResonanceUnsealing");
            if (unsealResearch != null && Find.ResearchManager != null && !unsealResearch.IsFinished)
            {
                Find.ResearchManager.FinishProject(unsealResearch, false, null, false);
            }

            // Spawn two Display Stands
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand", true);
            ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble", true);
            animalStand = (Building_AsfrDisplayStand)GenSpawn.Spawn(
                ThingMaker.MakeThing(standDef, marbleBlocks),
                origin + new IntVec3(0, 0, 0),
                map);
            animalStand.SetFaction(Faction.OfPlayer);

            humanStand = (Building_AsfrDisplayStand)GenSpawn.Spawn(
                ThingMaker.MakeThing(standDef, marbleBlocks),
                origin + new IntVec3(2, 0, 0),
                map);
            humanStand.SetFaction(Faction.OfPlayer);

            // Materialize an animal statue (the exact reported bug case!) + a human statue
            PawnKindDef animalKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Muffalo")
                ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("YorkshireTerrier")
                ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("LabradorRetriever");
            animalTarget = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                animalKind, null, PawnGenerationContext.NonPlayer, map.Tile,
                fixedBiologicalAge: 4f, allowDead: false, allowDowned: false));
            GenSpawn.Spawn(animalTarget, origin + new IntVec3(0, 0, -2), map);
            bool animalApplied = AsfrApi.Apply(animalTarget, "MEASFR_Marble", 1f, AsfrSolidificationRules.SourceCatalystKey, true);
            bool animalMat = GameComponent_AsfrMigration.TryMaterializePawn(
                animalTarget, out animalStatue, map, animalStand.Position);
            Check("SETUP_ANIMAL_STATUE", animalApplied && animalMat && animalStatue != null && animalStatue.Spawned,
                "applied=" + animalApplied + " mat=" + animalMat);
            if (animalStatue != null)
            {
                animalStand.BindDisplayedStatue(animalStatue, "Alpha2Setup");
            }

            Comp_MindExpansion subjCore = coreSubject.GetComp<Comp_MindExpansion>();
            coreExpBefore = subjCore != null ? subjCore.RecentExperiences.Count : 0;
            bool humanApplied = AsfrApi.Apply(coreSubject, "MEASFR_Gold", 1f, AsfrSolidificationRules.SourceCatalystKey, true);
            bool humanMat = GameComponent_AsfrMigration.TryMaterializePawn(
                coreSubject, out humanStatue, map, humanStand.Position);
            Check("SETUP_HUMAN_STATUE", humanApplied && humanMat && humanStatue != null && humanStatue.Spawned,
                "applied=" + humanApplied + " mat=" + humanMat);
            if (humanStatue != null)
            {
                humanStand.BindDisplayedStatue(humanStatue, "Alpha2Setup");
            }

            // Verify Plan A storage contract on Building_AsfrDisplayStand
            Check("STAND_IS_BUILDING_STORAGE", animalStand is Building_Storage);
            StorageSettings stSettings = animalStand.GetStoreSettings();
            Check("STAND_DEFAULT_PRIORITY_IMPORTANT", stSettings != null && stSettings.Priority == StoragePriority.Important,
                "priority=" + (stSettings != null ? stSettings.Priority.ToString() : "null"));
            Check("STAND_MAX_ITEMS_IN_CELL_1", animalStand.def.building != null && animalStand.def.building.maxItemsInCell == 1);
            Check("STAND_KEEP_STORED_BEAUTY", animalStand.def.building != null && !animalStand.def.building.ignoreStoredThingsBeauty);
            Check("STAND_ACCEPTS_MOUNTED_STATUE", animalStatue != null && animalStand.Accepts(animalStatue));
            Thing woodProbe = ThingMaker.MakeThing(ThingDefOf.WoodLog);
            Check("STAND_REJECTS_NON_STATUE", !animalStand.Accepts(woodProbe));
            woodProbe.Destroy(DestroyMode.Vanish);

            // Create Normal and Preferred stockpiles with plenty of free space allowing living statues
            normalStockpile = CreateStockpile(origin + new IntVec3(-6, 0, -4), 3, 3, StoragePriority.Normal, true);
            preferredStockpile = CreateStockpile(origin + new IntVec3(-6, 0, 2), 3, 3, StoragePriority.Preferred, true);

            // Place loose steel nearby as a positive control proving the hauler really hauls ordinary items
            looseSteelControl = ThingMaker.MakeThing(ThingDefOf.Steel);
            looseSteelControl.stackCount = 15;
            GenPlace.TryPlaceThing(looseSteelControl, origin + new IntVec3(4, 0, -2), map, ThingPlaceMode.Direct);

            // Verify Plan B auto-haul guard & manual haul preservation
            bool autoAnimal = HaulAIUtility.PawnCanAutomaticallyHaulFast(hauler, animalStatue, false);
            bool autoHuman = HaulAIUtility.PawnCanAutomaticallyHaulFast(hauler, humanStatue, false);
            bool manualAnimal = HaulAIUtility.PawnCanAutomaticallyHaulFast(hauler, animalStatue, true);
            Check("STAND_PLANB_SKIPS_AUTO_HAUL_ANIMAL", !autoAnimal, "autoAnimal=" + autoAnimal);
            Check("STAND_PLANB_SKIPS_AUTO_HAUL_HUMAN", !autoHuman, "autoHuman=" + autoHuman);
            Check("STAND_PLANB_KEEPS_MANUAL_HAUL", manualAnimal, "manualAnimal=" + manualAnimal);

            phaseStartTick = Find.TickManager.TicksGame;
            lastHeartbeatTick = phaseStartTick;
            phase = Phase.WaitFullDayStay;
            Info("entering 60,000-tick (1 full day) stand stay verification with Normal+Preferred stockpiles");
        }

        private static void DoWaitFullDayStay(int now)
        {
            // Keep hauler fed/rested so it stays awake and available to haul all day
            if (now % 1000 == 0)
            {
                KeepPawnReady(hauler);
                KeepPawnReady(rescuer);
            }

            if (now - lastHeartbeatTick >= 15000)
            {
                lastHeartbeatTick = now;
                Info("full-day stay progress elapsed=" + (now - phaseStartTick) + "/" + FullDayTicks
                    + " animalOnStand=" + animalStand.HasDisplayedStatue
                    + " humanOnStand=" + humanStand.HasDisplayedStatue
                    + " steelInNormal=" + (looseSteelControl != null && looseSteelControl.Spawned && normalStockpile.Cells.Contains(looseSteelControl.Position)));
            }

            if (now - phaseStartTick < FullDayTicks)
            {
                return;
            }

            Building_AsfrDisplayStand foundAnimalStand;
            Building_AsfrDisplayStand foundHumanStand;
            bool animalStillOnStand = animalStand.HasDisplayedStatue
                && animalStand.DisplayedStatue == animalStatue
                && animalStatue.Spawned
                && animalStatue.Position == animalStand.Position
                && Building_AsfrDisplayStand.TryGetStandForStatue(animalStatue, out foundAnimalStand)
                && foundAnimalStand == animalStand;
            bool humanStillOnStand = humanStand.HasDisplayedStatue
                && humanStand.DisplayedStatue == humanStatue
                && humanStatue.Spawned
                && humanStatue.Position == humanStand.Position
                && Building_AsfrDisplayStand.TryGetStandForStatue(humanStatue, out foundHumanStand)
                && foundHumanStand == humanStand;

            Check("STAND_ANIMAL_STAYED_FULL_DAY_60K", animalStillOnStand,
                "pos=" + animalStatue.Position + " standPos=" + animalStand.Position + " has=" + animalStand.HasDisplayedStatue);
            Check("STAND_HUMAN_STAYED_FULL_DAY_60K", humanStillOnStand,
                "pos=" + humanStatue.Position + " standPos=" + humanStand.Position + " has=" + humanStand.HasDisplayedStatue);

            bool steelHauled = looseSteelControl != null && looseSteelControl.Spawned
                && (normalStockpile.Cells.Contains(looseSteelControl.Position)
                    || preferredStockpile.Cells.Contains(looseSteelControl.Position));
            Check("HAULER_CONTROL_MOVED_LOOSE_STEEL", steelHauled,
                "steelPos=" + (looseSteelControl != null ? looseSteelControl.Position.ToString() : "null"));

            phase = Phase.StartCriticalPull;
        }

        private static void DoStartCriticalPull(int now)
        {
            KeepPawnReady(hauler);
            preferredStockpile.settings.Priority = StoragePriority.Critical;

            bool canAutoNow = HaulAIUtility.PawnCanAutomaticallyHaulFast(hauler, animalStatue, false);
            Check("STAND_CRITICAL_ALLOWS_AUTO_HAUL", canAutoNow, "canAutoNow=" + canAutoNow);

            WorkGiver_HaulGeneral wg = new WorkGiver_HaulGeneral();
            Job haulJob = wg.JobOnThing(hauler, animalStatue, false);
            Check("STAND_CRITICAL_WORKGIVER_CREATES_JOB", haulJob != null, "job=" + (haulJob != null ? haulJob.def.defName : "null"));

            if (haulJob != null)
            {
                hauler.jobs.StartJob(haulJob, JobCondition.InterruptForced);
                phaseStartTick = now;
                phase = Phase.WaitCriticalPull;
            }
            else
            {
                preferredStockpile.settings.Priority = StoragePriority.Normal;
                phase = Phase.StartTouch;
            }
        }

        private static void DoWaitCriticalPull(int now)
        {
            bool inCritical = animalStatue.Spawned && preferredStockpile.Cells.Contains(animalStatue.Position);
            if (inCritical)
            {
                Check("STAND_CRITICAL_PULLED_OFF_STAND", !animalStand.HasDisplayedStatue && inCritical,
                    "statuePos=" + animalStatue.Position + " standHas=" + animalStand.HasDisplayedStatue);
                preferredStockpile.settings.Priority = StoragePriority.Normal;
                phase = Phase.StartTouch;
                return;
            }

            if (now - phaseStartTick > JobTimeoutTicks)
            {
                Check("STAND_CRITICAL_PULLED_OFF_STAND", false,
                    "timeout; statueSpawned=" + animalStatue.Spawned + " pos=" + animalStatue.Position + " haulerJob=" + hauler.CurJobDef);
                preferredStockpile.settings.Priority = StoragePriority.Normal;
                phase = Phase.StartTouch;
            }
        }

        private static void DoStartTouch(int now)
        {
            KeepPawnReady(hauler);
            KeepPawnReady(rescuer);
            JobDef touchDef = DefDatabase<JobDef>.GetNamedSilentFail("MEASFR_TouchLivingStatue");
            Check("CORE_TOUCH_JOBDEF_EXISTS", touchDef != null);
            if (touchDef == null || humanStatue == null || !humanStatue.Spawned)
            {
                phase = Phase.StartUnseal;
                return;
            }

            Job touchJob = JobMaker.MakeJob(touchDef, humanStatue);
            hauler.jobs.StartJob(touchJob, JobCondition.InterruptForced);
            phaseStartTick = now;
            phase = Phase.WaitTouch;
        }

        private static void DoWaitTouch(int now)
        {
            if (humanStatue.PendingExperience != null && humanStatue.PendingExperience.TotalCount > 0)
            {
                Check("CORE_TOUCH_RECORDED_PENDING", true, "pendingCount=" + humanStatue.PendingExperience.TotalCount);
                phase = Phase.StartUnseal;
                return;
            }

            if (now - phaseStartTick > JobTimeoutTicks)
            {
                Check("CORE_TOUCH_RECORDED_PENDING", false,
                    "timeout; pendingCount=" + (humanStatue.PendingExperience != null ? humanStatue.PendingExperience.TotalCount : -1)
                    + " haulerJob=" + hauler.CurJobDef);
                phase = Phase.StartUnseal;
            }
        }

        private static void DoStartUnseal(int now)
        {
            KeepPawnReady(rescuer);
            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_ResonanceAntidote");
            Thing antidote = antidoteDef != null ? ThingMaker.MakeThing(antidoteDef) : null;
            if (antidote != null)
            {
                GenPlace.TryPlaceThing(antidote, rescuer.Position, map, ThingPlaceMode.Near);
            }

            JobDef unsealDef = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.UnsealStatueJobDefName);
            Check("CORE_UNSEAL_JOB_SETUP", unsealDef != null && antidote != null && humanStatue != null);
            if (unsealDef == null || antidote == null || humanStatue == null)
            {
                phase = Phase.RunDlcProbes;
                return;
            }

            Job job = JobMaker.MakeJob(unsealDef, humanStatue, antidote);
            job.count = 1;
            rescuer.jobs.StartJob(job, JobCondition.InterruptForced);
            phaseStartTick = now;
            phase = Phase.WaitUnseal;
        }

        private static void DoWaitUnseal(int now)
        {
            if (coreSubject != null && coreSubject.Spawned && !coreSubject.Dead && (humanStatue == null || humanStatue.Destroyed))
            {
                Comp_MindExpansion subjCore = coreSubject.GetComp<Comp_MindExpansion>();
                int expAfter = subjCore != null ? subjCore.RecentExperiences.Count : -1;
                Check("CORE_UNSEAL_RESTORED_SAME_PAWN", !Thing_AsfrLivingStatue.IsPawnMaterialized(coreSubject),
                    "id=" + coreSubject.thingIDNumber + " expBefore=" + coreExpBefore + " expAfter=" + expAfter);
                Check("CORE_UNSEAL_SETTLED_EXPERIENCE", expAfter == coreExpBefore + 1,
                    "expBefore=" + coreExpBefore + " expAfter=" + expAfter);
                phase = Phase.RunDlcProbes;
                return;
            }

            if (now - phaseStartTick > JobTimeoutTicks)
            {
                Check("CORE_UNSEAL_RESTORED_SAME_PAWN", false,
                    "timeout; spawned=" + (coreSubject != null && coreSubject.Spawned) + " rescuerJob=" + rescuer.CurJobDef);
                phase = Phase.RunDlcProbes;
            }
        }

        private static void DoRunDlcProbes(int now)
        {
            // 1. Biotech Child probe
            if (ModsConfig.BiotechActive)
            {
                Pawn child = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, map.Tile,
                    fixedBiologicalAge: 8f, allowDead: false, allowDowned: false));
                GenSpawn.Spawn(child, origin + new IntVec3(5, 0, 2), map);
                Comp_MindExpansion childComp = child.GetComp<Comp_MindExpansion>();
                bool childExcludedFromAdultCore = !MindExpansionEligibility.IsEligibleAdult(child)
                    && (childComp == null || !childComp.IsEligible);
                bool childPhysicalOk = AsfrApi.Apply(child, "MEASFR_Marble", 0.4f, AsfrSolidificationRules.SourceCatalystKey, true);
                bool childNoAdultFeedback = (childComp == null
                    || (!childComp.IsEligible
                        && childComp.RecentExperiences.Count == 0
                        && childComp.Shame <= 0.001f
                        && childComp.Corruption <= 0.001f
                        && childComp.Brainwashing <= 0.001f));
                AsfrApi.Remove(child);
                Check("DLC_BIOTECH_CHILD_VANILLA_ALIGNED",
                    child.DevelopmentalStage == DevelopmentalStage.Child
                    && childExcludedFromAdultCore
                    && childPhysicalOk
                    && childNoAdultFeedback,
                    "stage=" + child.DevelopmentalStage + " age=" + child.ageTracker.AgeBiologicalYears
                    + " coreEligible=" + (childComp != null && childComp.IsEligible)
                    + " physicalOk=" + childPhysicalOk + " noAdultFeedback=" + childNoAdultFeedback);
            }
            else
            {
                Info("SKIP DLC_BIOTECH_CHILD (Biotech inactive)");
            }

            // 2. Biotech Mechanoid probe (not a carry/solidification candidate)
            if (ModsConfig.BiotechActive)
            {
                PawnKindDef lifterKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Mech_Lifter")
                    ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Mech_Constructoid");
                Check("DLC_BIOTECH_MECH_DEF_FOUND", lifterKind != null);
                if (lifterKind != null)
                {
                    Pawn mech = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                        lifterKind, Faction.OfPlayer, PawnGenerationContext.NonPlayer, map.Tile));
                    GenSpawn.Spawn(mech, origin + new IntVec3(5, 0, 0), map);

                    bool mechNotTarget = !MindExpansionEligibility.IsEligibleAdult(mech)
                        && !AsfrApi.Apply(mech, "MEASFR_Marble", 0.5f, AsfrSolidificationRules.SourceCatalystKey, true);
                    Check("DLC_BIOTECH_MECH_NOT_SOLIDIFICATION_TARGET", mechNotTarget);

                    WorkGiverDef carryStatueWg = DefDatabase<WorkGiverDef>.GetNamedSilentFail("MEASFR_CarryStatueToStandWork");
                    WorkGiverDef carrySealedWg = DefDatabase<WorkGiverDef>.GetNamedSilentFail("MEASFR_CarryToDisplayStandWork");
                    bool wgBlocksMechs = carryStatueWg != null && !carryStatueWg.canBeDoneByMechs
                        && carrySealedWg != null && !carrySealedWg.canBeDoneByMechs;
                    Check("DLC_BIOTECH_MECH_WORKGIVER_EXCLUDED", wgBlocksMechs);

                    // Assign animalStatue to empty animalStand and verify WorkGiver_CarryStatueToStand returns null for mech
                    animalStand.SetAssignedStatue(animalStatue);
                    WorkGiver_CarryStatueToStand wgInst = new WorkGiver_CarryStatueToStand();
                    Job mechCarryJob = wgInst.JobOnThing(mech, animalStand, false);
                    animalStand.SetAssignedStatue(null);
                    Check("DLC_BIOTECH_MECH_NO_STAND_CARRY_JOB", mechCarryJob == null,
                        "mechCarryJob=" + (mechCarryJob != null ? mechCarryJob.def.defName : "null"));

                    // Mount animalStatue briefly on animalStand to verify Mech_Lifter auto-haul skips it
                    if (animalStatue.Spawned) animalStatue.DeSpawn(DestroyMode.Vanish);
                    GenPlace.TryPlaceThing(animalStatue, animalStand.Position, map, ThingPlaceMode.Direct);
                    animalStand.BindDisplayedStatue(animalStatue, "MechProbe");
                    bool mechAutoHaul = HaulAIUtility.PawnCanAutomaticallyHaulFast(mech, animalStatue, false);
                    Check("DLC_BIOTECH_MECH_NO_AUTO_HAUL_STAND_STATUE", !mechAutoHaul, "mechAutoHaul=" + mechAutoHaul);
                }
            }
            else
            {
                Info("SKIP DLC_BIOTECH_MECH (Biotech inactive)");
            }

            // 3. Anomaly Entity probe
            if (ModsConfig.AnomalyActive)
            {
                PawnKindDef anomKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Sightstealer")
                    ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Toughspike")
                    ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Fingerspike");
                Check("DLC_ANOMALY_ENTITY_DEF_FOUND", anomKind != null);
                if (anomKind != null)
                {
                    Pawn entity = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                        anomKind, Faction.OfEntities, PawnGenerationContext.NonPlayer, map.Tile));
                    GenSpawn.Spawn(entity, origin + new IntVec3(8, 0, 8), map);
                    bool rejectedCleanly = !MindExpansionEligibility.IsEligibleAdult(entity)
                        && !AsfrApi.Apply(entity, "MEASFR_Marble", 0.5f, AsfrSolidificationRules.SourceCatalystKey, true);
                    Check("DLC_ANOMALY_ENTITY_NO_ERROR_AND_SAFE", rejectedCleanly,
                        "kind=" + anomKind.defName + " isAnomaly=" + entity.RaceProps.IsAnomalyEntity);
                    // Vanish hostile entity immediately after probe so it does not attack colonists during remaining phases
                    if (entity.Spawned) entity.DeSpawn(DestroyMode.Vanish);
                    entity.Destroy(DestroyMode.Vanish);
                }
            }
            else
            {
                Info("SKIP DLC_ANOMALY_ENTITY (Anomaly inactive)");
            }

            // 4. Ideology Slave probe (seal -> statue -> unseal -> ownership intact)
            if (ModsConfig.IdeologyActive)
            {
                Faction nonPlayer = Find.FactionManager.AllFactionsListForReading
                    .FirstOrDefault(f => !f.IsPlayer && f.def.humanlikeFaction);
                slavePawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, nonPlayer ?? Faction.OfPlayer, PawnGenerationContext.NonPlayer, map.Tile,
                    fixedBiologicalAge: 26f, allowDead: false, allowDowned: false));
                GenSpawn.Spawn(slavePawn, origin + new IntVec3(4, 0, 4), map);
                slavePawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
                Faction expectedSlaveOrigFaction = nonPlayer;
                Check("DLC_IDEOLOGY_SLAVE_SETUP",
                    slavePawn.IsSlaveOfColony
                    && slavePawn.Faction == Faction.OfPlayer
                    && slavePawn.guest != null
                    && slavePawn.guest.GuestStatus == GuestStatus.Slave
                    && (expectedSlaveOrigFaction == null || slavePawn.guest.SlaveFaction == expectedSlaveOrigFaction),
                    "isSlave=" + slavePawn.IsSlaveOfColony
                    + " faction=" + (slavePawn.Faction != null ? slavePawn.Faction.Name : "null")
                    + " slaveFaction=" + (slavePawn.guest != null && slavePawn.guest.SlaveFaction != null ? slavePawn.guest.SlaveFaction.Name : "null"));

                bool slaveApplied = AsfrApi.Apply(slavePawn, "MEASFR_Marble", 1f, AsfrSolidificationRules.SourceCatalystKey, true);
                bool slaveMat = GameComponent_AsfrMigration.TryMaterializePawn(slavePawn, out slaveStatue, map, origin + new IntVec3(4, 0, 4));
                Check("DLC_IDEOLOGY_SLAVE_SEALED_OWNERSHIP",
                    slaveApplied && slaveMat && slaveStatue != null && slaveStatue.InnerPawn == slavePawn
                    && slavePawn.IsSlaveOfColony
                    && slavePawn.Faction == Faction.OfPlayer
                    && slavePawn.guest != null
                    && slavePawn.guest.GuestStatus == GuestStatus.Slave
                    && (expectedSlaveOrigFaction == null || slavePawn.guest.SlaveFaction == expectedSlaveOrigFaction),
                    "applied=" + slaveApplied + " mat=" + slaveMat + " isSlave=" + slavePawn.IsSlaveOfColony
                    + " slaveFaction=" + (slavePawn.guest != null && slavePawn.guest.SlaveFaction != null ? slavePawn.guest.SlaveFaction.Name : "null"));
                phase = Phase.StartSlaveUnseal;
                return;
            }
            else
            {
                Info("SKIP DLC_IDEOLOGY_SLAVE (Ideology inactive)");
            }

            phase = Phase.StartRoyaltyUnseal;
        }

        private static void DoStartSlaveUnseal(int now)
        {
            if (slaveStatue == null || !slaveStatue.Spawned)
            {
                phase = Phase.StartRoyaltyUnseal;
                return;
            }

            KeepPawnReady(rescuer);
            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_ResonanceAntidote");
            Thing antidote = ThingMaker.MakeThing(antidoteDef);
            GenPlace.TryPlaceThing(antidote, rescuer.Position, map, ThingPlaceMode.Near);
            JobDef unsealDef = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.UnsealStatueJobDefName);
            Job job = JobMaker.MakeJob(unsealDef, slaveStatue, antidote);
            job.count = 1;
            rescuer.jobs.StartJob(job, JobCondition.InterruptForced);
            phaseStartTick = now;
            phase = Phase.WaitSlaveUnseal;
        }

        private static void DoWaitSlaveUnseal(int now)
        {
            if (slavePawn != null && slavePawn.Spawned && !slavePawn.Dead && (slaveStatue == null || slaveStatue.Destroyed))
            {
                Check("DLC_IDEOLOGY_SLAVE_UNSEALED_OWNERSHIP",
                    slavePawn.IsSlaveOfColony
                    && slavePawn.Faction == Faction.OfPlayer
                    && slavePawn.guest != null
                    && slavePawn.guest.GuestStatus == GuestStatus.Slave,
                    "id=" + slavePawn.thingIDNumber + " isSlave=" + slavePawn.IsSlaveOfColony
                    + " faction=" + (slavePawn.Faction != null ? slavePawn.Faction.Name : "null")
                    + " slaveFaction=" + (slavePawn.guest != null && slavePawn.guest.SlaveFaction != null ? slavePawn.guest.SlaveFaction.Name : "null"));
                phase = Phase.StartRoyaltyUnseal;
                return;
            }

            if (now - phaseStartTick > JobTimeoutTicks)
            {
                Check("DLC_IDEOLOGY_SLAVE_UNSEALED_OWNERSHIP", false, "timeout waiting for slave unseal");
                phase = Phase.StartRoyaltyUnseal;
            }
        }

        private static void DoStartRoyaltyUnseal(int now)
        {
            if (!ModsConfig.RoyaltyActive)
            {
                Info("SKIP DLC_ROYALTY_NOBLE (Royalty inactive)");
                phase = Phase.RunGravshipProbe;
                return;
            }

            Faction empire = Faction.OfEmpire;
            royaltyExpectedTitle = DefDatabase<RoyalTitleDef>.GetNamedSilentFail("Acolyte")
                ?? DefDatabase<RoyalTitleDef>.AllDefsListForReading.FirstOrDefault(t => t.seniority > 0);
            if (empire == null || royaltyExpectedTitle == null)
            {
                Info("SKIP DLC_ROYALTY_NOBLE (no Empire faction or title def)");
                phase = Phase.RunGravshipProbe;
                return;
            }

            royaltyPawn = SpawnHealthyColonist(origin + new IntVec3(4, 0, -4), "AlphaNoble");
            royaltyPawn.royalty.SetTitle(empire, royaltyExpectedTitle, false, false, false);
            HediffDef psyDef = DefDatabase<HediffDef>.GetNamedSilentFail("PsychicAmplifier");
            if (psyDef != null && royaltyPawn.health.hediffSet.GetFirstHediffOfDef(psyDef) == null)
            {
                BodyPartRecord brain = royaltyPawn.health.hediffSet.GetBrain();
                if (brain != null)
                {
                    royaltyPawn.health.AddHediff(psyDef, brain);
                }
            }

            bool applied = AsfrApi.Apply(royaltyPawn, "MEASFR_Gold", 1f, AsfrSolidificationRules.SourceCatalystKey, true);
            bool mat = GameComponent_AsfrMigration.TryMaterializePawn(royaltyPawn, out royaltyStatue, map, origin + new IntVec3(4, 0, -4));
            Check("DLC_ROYALTY_NOBLE_SEALED", applied && mat && royaltyStatue != null && royaltyStatue.Spawned);
            if (!mat || royaltyStatue == null)
            {
                phase = Phase.RunGravshipProbe;
                return;
            }

            KeepPawnReady(rescuer);
            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_ResonanceAntidote");
            Thing antidote = ThingMaker.MakeThing(antidoteDef);
            GenPlace.TryPlaceThing(antidote, rescuer.Position, map, ThingPlaceMode.Near);
            JobDef unsealDef = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.UnsealStatueJobDefName);
            Job job = JobMaker.MakeJob(unsealDef, royaltyStatue, antidote);
            job.count = 1;
            rescuer.jobs.StartJob(job, JobCondition.InterruptForced);
            phaseStartTick = now;
            phase = Phase.WaitRoyaltyUnseal;
        }

        private static void DoWaitRoyaltyUnseal(int now)
        {
            if (royaltyPawn != null && royaltyPawn.Spawned && !royaltyPawn.Dead && (royaltyStatue == null || royaltyStatue.Destroyed))
            {
                Faction empire = Faction.OfEmpire;
                RoyalTitleDef curTitle = empire != null && royaltyPawn.royalty != null
                    ? royaltyPawn.royalty.GetCurrentTitle(empire)
                    : null;
                HediffDef psyDef = DefDatabase<HediffDef>.GetNamedSilentFail("PsychicAmplifier");
                bool hasPsy = psyDef == null || royaltyPawn.health.hediffSet.GetFirstHediffOfDef(psyDef) != null;
                Check("DLC_ROYALTY_NOBLE_UNSEALED_PRESERVED",
                    curTitle == royaltyExpectedTitle && hasPsy,
                    "title=" + (curTitle != null ? curTitle.defName : "null") + " hasPsy=" + hasPsy);
                phase = Phase.RunGravshipProbe;
                return;
            }

            if (now - phaseStartTick > JobTimeoutTicks)
            {
                Check("DLC_ROYALTY_NOBLE_UNSEALED_PRESERVED", false, "timeout waiting for royalty unseal");
                phase = Phase.RunGravshipProbe;
            }
        }

        private static void DoRunGravshipProbe()
        {
            if (!ModsConfig.OdysseyActive)
            {
                Info("SKIP DLC_ODYSSEY_GRAVSHIP (Odyssey inactive)");
                phase = Phase.SaveAndQuit;
                return;
            }

            IntVec3 shipOrigin = origin + new IntVec3(-22, 0, -22);
            IntVec3 landOrigin = origin + new IntVec3(22, 0, -22);
            ClearOpenArea(shipOrigin, 8);
            ClearOpenArea(landOrigin, 8);

            // Lay 11x11 Gravship Substructure foundation (plenty of clearance for GravEngine + 3x2 PilotConsole + Stand)
            for (int dx = -5; dx <= 5; dx++)
            {
                for (int dz = -5; dz <= 5; dz++)
                {
                    IntVec3 c = shipOrigin + new IntVec3(dx, 0, dz);
                    if (c.InBounds(map))
                    {
                        map.terrainGrid.SetTerrain(c, TerrainDefOf.Soil);
                        map.terrainGrid.SetFoundation(c, TerrainDefOf.Substructure);
                    }
                }
            }

            Building_GravEngine engine = (Building_GravEngine)GenSpawn.Spawn(
                ThingMaker.MakeThing(ThingDefOf.GravEngine), shipOrigin, map);
            engine.SetFaction(Faction.OfPlayer);

            ThingDef consoleDef = DefDatabase<ThingDef>.GetNamedSilentFail("PilotConsole");
            if (consoleDef != null)
            {
                Thing console = GenSpawn.Spawn(
                    ThingMaker.MakeThing(consoleDef), shipOrigin + new IntVec3(-3, 0, 0), map, Rot4.North);
                console.SetFaction(Faction.OfPlayer);
            }

            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand", true);
            ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble", true);
            IntVec3 standCell = shipOrigin + new IntVec3(3, 0, 0);
            gravStand = (Building_AsfrDisplayStand)GenSpawn.Spawn(
                ThingMaker.MakeThing(standDef, marbleBlocks), standCell, map);
            gravStand.SetFaction(Faction.OfPlayer);

            gravInnerPawn = SpawnHealthyColonist(shipOrigin + new IntVec3(3, 0, 3), "AlphaGravSubject");
            bool applied = AsfrApi.Apply(gravInnerPawn, "MEASFR_Jade", 1f, AsfrSolidificationRules.SourceCatalystKey, true);
            bool mat = GameComponent_AsfrMigration.TryMaterializePawn(gravInnerPawn, out gravStatue, map, standCell);
            if (mat && gravStatue != null)
            {
                gravStand.BindDisplayedStatue(gravStatue, "GravSetup");
            }

            engine.ForceSubstructureDirty();
            bool onSubstructure = engine.ValidSubstructure != null && engine.ValidSubstructure.Contains(standCell);
            Check("DLC_ODYSSEY_GRAVSHIP_SETUP",
                applied && mat && gravStatue != null && gravStand.HasDisplayedStatue && onSubstructure,
                "onSubstructure=" + onSubstructure + " hasDisplayed=" + gravStand.HasDisplayedStatue);

            if (!onSubstructure || gravStatue == null)
            {
                phase = Phase.SaveAndQuit;
                return;
            }

            int standIdBefore = gravStand.thingIDNumber;
            int statueIdBefore = gravStatue.thingIDNumber;
            int innerIdBefore = gravInnerPawn.thingIDNumber;

            // Real Odyssey Gravship takeoff!
            Gravship gravship = GravshipUtility.GenerateGravship(engine);
            bool capturedBoth = gravship != null
                && gravship.Things.Contains(gravStand)
                && gravship.Things.Contains(gravStatue);
            bool survivedTakeoffDespawn = gravStand.DisplayedStatue == gravStatue;
            Check("DLC_ODYSSEY_GRAVSHIP_TAKEOFF_CAPTURED", capturedBoth && survivedTakeoffDespawn,
                "capturedStand=" + (gravship != null && gravship.Things.Contains(gravStand))
                + " capturedStatue=" + (gravship != null && gravship.Things.Contains(gravStatue))
                + " displayedIntact=" + survivedTakeoffDespawn);

            // Real Odyssey Gravship landing at shifted site!
            List<Thing> spawnedThings;
            GravshipPlacementUtility.PlaceGravshipInMap(gravship, landOrigin, map, out spawnedThings);

            Building_AsfrDisplayStand foundStand;
            Thing_AsfrLivingStatue foundStatue;
            bool landedOk = gravStand.Spawned
                && gravStatue.Spawned
                && gravStand.Map == map
                && gravStatue.Map == map
                && gravStand.Position == gravStatue.Position
                && gravStand.thingIDNumber == standIdBefore
                && gravStatue.thingIDNumber == statueIdBefore
                && gravStatue.InnerPawn == gravInnerPawn
                && gravInnerPawn.thingIDNumber == innerIdBefore;
            bool registryIntact = gravStand.HasDisplayedStatue
                && gravStand.DisplayedStatue == gravStatue
                && Building_AsfrDisplayStand.TryGetStandForStatue(gravStatue, out foundStand)
                && foundStand == gravStand
                && Building_AsfrDisplayStand.GetStandsOnMap(map).Contains(gravStand)
                && Thing_AsfrLivingStatue.GetStatuesOnMap(map).Contains(gravStatue)
                && Thing_AsfrLivingStatue.TryGetStatueForPawn(gravInnerPawn, out foundStatue)
                && foundStatue == gravStatue;
            Check("DLC_ODYSSEY_GRAVSHIP_LANDING_REGISTRY_INTACT", landedOk && registryIntact,
                "landedOk=" + landedOk + " registryIntact=" + registryIntact
                + " standPos=" + gravStand.Position + " statuePos=" + gravStatue.Position);

            phase = Phase.SaveAndQuit;
        }

        private static void DoSaveAndQuit()
        {
            // Choose persisted stand/statue for cold reload verification
            Building_AsfrDisplayStand persistStand = gravStand != null && gravStand.HasDisplayedStatue
                ? gravStand
                : animalStand;
            Thing_AsfrLivingStatue persistStatue = persistStand != null ? persistStand.DisplayedStatue : null;
            Comp_MindExpansion subjCore = coreSubject != null ? coreSubject.GetComp<Comp_MindExpansion>() : null;

            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
            List<string> lines = new List<string>
            {
                "standId=" + (persistStand != null ? persistStand.thingIDNumber : -1),
                "statueId=" + (persistStatue != null ? persistStatue.thingIDNumber : -1),
                "coreSubjectId=" + (coreSubject != null ? coreSubject.thingIDNumber : -1),
                "coreExpCount=" + (subjCore != null ? subjCore.RecentExperiences.Count : -1),
                "slaveId=" + (slavePawn != null ? slavePawn.thingIDNumber : -1)
            };
            File.WriteAllLines(markerPath, lines.ToArray());

            GameDataSaveLoader.SaveGame(SaveName);
            Check("SAVE_ALPHA2_WRITTEN", File.Exists(SavePath), "path=" + SavePath);
            Finish();
        }

        private static void VerifyColdReload()
        {
            Map rMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("RELOAD_MAP_READY", rMap != null);
            if (rMap == null) return;

            IReadOnlyList<Building_AsfrDisplayStand> stands = Building_AsfrDisplayStand.GetStandsOnMap(rMap);
            Building_AsfrDisplayStand stand = stands.FirstOrDefault(s => s.thingIDNumber == expectedStandId);
            Check("RELOAD_STAND_FOUND", stand != null, "expectedStandId=" + expectedStandId + " standsOnMap=" + stands.Count);
            if (stand != null)
            {
                StorageSettings ss = stand.GetStoreSettings();
                Check("RELOAD_STAND_STORAGE_IMPORTANT", ss != null && ss.Priority == StoragePriority.Important,
                    "priority=" + (ss != null ? ss.Priority.ToString() : "null"));
                Thing_AsfrLivingStatue st = stand.DisplayedStatue;
                Building_AsfrDisplayStand reverseStand;
                Check("RELOAD_STAND_STATUE_REGISTRY_INTACT",
                    stand.HasDisplayedStatue
                    && st != null
                    && st.thingIDNumber == expectedStatueId
                    && Building_AsfrDisplayStand.TryGetStandForStatue(st, out reverseStand)
                    && reverseStand == stand,
                    "expectedStatueId=" + expectedStatueId + " actual=" + (st != null ? st.thingIDNumber : -1));
                Thing wood = ThingMaker.MakeThing(ThingDefOf.WoodLog);
                Check("RELOAD_STAND_FILTER_STILL_STATUE_ONLY", st != null && stand.Accepts(st) && !stand.Accepts(wood));
                wood.Destroy(DestroyMode.Vanish);
            }

            Pawn subj = rMap.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == expectedCoreSubjectId);
            Comp_MindExpansion subjCore = subj != null ? subj.GetComp<Comp_MindExpansion>() : null;
            Check("RELOAD_CORE_NO_REPLAY",
                subj != null && subjCore != null && subjCore.RecentExperiences.Count == expectedCoreExpCount,
                "expected=" + expectedCoreExpCount + " actual=" + (subjCore != null ? subjCore.RecentExperiences.Count : -1));

            if (expectedSlaveId >= 0)
            {
                Pawn slave = rMap.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == expectedSlaveId);
                Check("RELOAD_SLAVE_OWNERSHIP_INTACT",
                    slave != null
                    && slave.IsSlaveOfColony
                    && slave.Faction == Faction.OfPlayer
                    && slave.guest != null
                    && slave.guest.GuestStatus == GuestStatus.Slave,
                    "slaveId=" + expectedSlaveId + " isSlave=" + (slave != null && slave.IsSlaveOfColony));
            }
        }

        private static void VerifyLegacyAlpha1Reload()
        {
            Map rMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("LEGACY_MAP_READY", rMap != null);
            if (rMap == null) return;

            IReadOnlyList<Building_AsfrDisplayStand> stands = Building_AsfrDisplayStand.GetStandsOnMap(rMap);
            Check("LEGACY_ALPHA1_STANDS_FOUND", stands.Count >= 2, "standsCount=" + stands.Count);

            int displayedCount = 0;
            int validStorageCount = 0;
            Thing wood = ThingMaker.MakeThing(ThingDefOf.WoodLog);
            for (int i = 0; i < stands.Count; i++)
            {
                Building_AsfrDisplayStand st = stands[i];
                StorageSettings ss = st.GetStoreSettings();
                bool storageOk = ss != null
                    && ss.Priority == StoragePriority.Important
                    && !st.Accepts(wood);
                if (storageOk) validStorageCount++;

                if (st.HasDisplayedStatue && st.DisplayedStatue != null)
                {
                    Building_AsfrDisplayStand rev;
                    if (Building_AsfrDisplayStand.TryGetStandForStatue(st.DisplayedStatue, out rev)
                        && rev == st
                        && st.Accepts(st.DisplayedStatue))
                    {
                        displayedCount++;
                    }
                }
            }
            wood.Destroy(DestroyMode.Vanish);

            Check("LEGACY_ALPHA1_SETTINGS_AUTO_INIT_IMPORTANT", validStorageCount == stands.Count,
                "validStorage=" + validStorageCount + "/" + stands.Count);
            Check("LEGACY_ALPHA1_STAND_REGISTRATIONS_SURVIVED", displayedCount >= 2,
                "displayedAndBound=" + displayedCount + "/" + stands.Count);
        }

        private static void ReadMarker()
        {
            expectedStandId = -1;
            expectedStatueId = -1;
            expectedCoreSubjectId = -1;
            expectedCoreExpCount = -1;
            expectedSlaveId = -1;
            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
            if (!File.Exists(markerPath)) return;
            foreach (string line in File.ReadAllLines(markerPath))
            {
                int idx = line.IndexOf('=');
                if (idx <= 0) continue;
                string k = line.Substring(0, idx).Trim();
                int v;
                if (!int.TryParse(line.Substring(idx + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) continue;
                if (k == "standId") expectedStandId = v;
                else if (k == "statueId") expectedStatueId = v;
                else if (k == "coreSubjectId") expectedCoreSubjectId = v;
                else if (k == "coreExpCount") expectedCoreExpCount = v;
                else if (k == "slaveId") expectedSlaveId = v;
            }
        }

        private static void ClearOpenArea(IntVec3 center, int radius)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                for (int dz = -radius; dz <= radius; dz++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    map.fogGrid.Unfog(c);
                    map.roofGrid.SetRoof(c, null);
                    if (map.terrainGrid.TerrainAt(c).affordances == null
                        || !map.terrainGrid.TerrainAt(c).affordances.Contains(TerrainAffordanceDefOf.Heavy))
                    {
                        map.terrainGrid.SetTerrain(c, TerrainDefOf.Soil);
                    }

                    List<Thing> things = c.GetThingList(map);
                    for (int i = things.Count - 1; i >= 0; i--)
                    {
                        Thing t = things[i];
                        if (t is Pawn) continue;
                        if (t.def != null && t.def.destroyable)
                        {
                            t.Destroy(DestroyMode.Vanish);
                        }
                    }
                }
            }
        }

        private static Pawn SpawnHealthyColonist(IntVec3 cell, string nick)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, map.Tile,
                fixedBiologicalAge: 28f, allowAddictions: false, allowDead: false, allowDowned: false));
            foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
            {
                p.health.RemoveHediff(h);
            }
            if (p.story != null && p.story.traits != null)
            {
                p.story.traits.allTraits.Clear();
            }
            p.Name = new NameSingle(nick);
            GenSpawn.Spawn(p, cell, map);
            KeepPawnReady(p);
            return p;
        }

        private static void KeepPawnReady(Pawn p)
        {
            if (p == null || p.needs == null) return;
            if (p.needs.food != null) p.needs.food.CurLevelPercentage = 1f;
            if (p.needs.rest != null) p.needs.rest.CurLevelPercentage = 1f;
            if (p.needs.joy != null) p.needs.joy.CurLevelPercentage = 1f;
        }

        private static void SetWorkPriority(Pawn p, WorkTypeDef wt, int prio)
        {
            if (p == null || p.workSettings == null || wt == null) return;
            if (!p.WorkTypeIsDisabled(wt))
            {
                p.workSettings.SetPriority(wt, prio);
            }
        }

        private static Zone_Stockpile CreateStockpile(IntVec3 corner, int width, int height, StoragePriority prio, bool allowStatues)
        {
            Zone_Stockpile zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
            map.zoneManager.RegisterZone(zone);
            for (int dx = 0; dx < width; dx++)
            {
                for (int dz = 0; dz < height; dz++)
                {
                    IntVec3 c = corner + new IntVec3(dx, 0, dz);
                    if (c.InBounds(map) && map.zoneManager.ZoneAt(c) == null)
                    {
                        zone.AddCell(c);
                    }
                }
            }
            zone.settings.Priority = prio;
            ThingCategoryDef statueCat = DefDatabase<ThingCategoryDef>.GetNamedSilentFail("MEASFR_LivingStatues");
            if (statueCat != null)
            {
                zone.settings.filter.SetAllow(statueCat, allowStatues);
            }
            zone.settings.filter.SetAllow(ThingDefOf.Steel, true);
            return zone;
        }

        private static void Check(string name, bool ok, string detail = "")
        {
            string pfx = legacyMode ? LegacyPrefix : (reloadMode ? ReloadPrefix : Prefix);
            if (ok)
            {
                passCount++;
                Log.Message(pfx + "PASS " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail));
            }
            else
            {
                failCount++;
                Log.Error(pfx + "FAIL " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail));
            }
        }

        private static void Finish()
        {
            if (finished) return;
            finished = true;
            active = false;
            phase = Phase.Done;
            string pfx = legacyMode ? LegacyPrefix : (reloadMode ? ReloadPrefix : Prefix);
            Log.Message(pfx + "SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0)
            {
                Log.Message(pfx + "RESULT=PASS");
            }
            else
            {
                Log.Error(pfx + "RESULT=FAIL");
            }
            Application.Quit();
        }

        private static void Info(string msg) { Log.Message(Prefix + msg); }
        private static void RInfo(string msg) { Log.Message(ReloadPrefix + msg); }
        private static void LInfo(string msg) { Log.Message(LegacyPrefix + msg); }
    }
}
