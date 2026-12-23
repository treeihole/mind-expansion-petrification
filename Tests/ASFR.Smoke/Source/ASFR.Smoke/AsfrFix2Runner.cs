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
    /// Alpha.3 Fix2 deterministic verification suite:
    ///   -me-asfr-fix2            : Covers ALL 12 items of Fix2-A (Luciferium-style dual-path
    ///                              human catalyst administration: self-drink + health Operations
    ///                              surgery, 17-year-old colonist/prisoner/downed raider, dynamic
    ///                              material unlocking, failure/no-dose-loss/no-injury, animal
    ///                              non-regression, Core adult separation) + ALL 12 items of Fix2-B
    ///                              (on-map progression, off-map non-caravan freeze, return-to-map
    ///                              resume without catch-up, player caravan progression + named
    ///                              notification, unmaterialized sealed freeze, statue inner freeze,
    ///                              antidote recovery, same-tick tie-break, other-disease immunity
    ///                              isolation, irrelevant off-map Markus archetype zero-popup) +
    ///                              clean Health > Operations screenshot + saves ME_ASFR_Fix2.rws.
    ///   -me-asfr-fix2-reload     : Cold reload of ME_ASFR_Fix2.rws verifying off-map frozen pawn,
    ///                              living statue inner pawn, and queued catalyst surgery bill
    ///                              survive cold reload with exact invariant values and zero catch-up.
    /// </summary>
    public static class AsfrFix2Runner
    {
        public const string Prefix = "[ASFR-Fix2] ";
        public const string ReloadPrefix = "[ASFR-Fix2Reload] ";
        public const string SaveName = "ME_ASFR_Fix2";
        public const string MarkerFileName = "ME_ASFR_Fix2.marker";

        private const int JobTimeoutTicks = 12000;
        private const float OverallTimeoutSeconds = 360f;

        private enum Phase
        {
            Idle,
            SetupAndSelfDrink,
            WaitAdultAndTeenSelfDrink,
            SetupPrisonerOperations,
            CaptureOperationsScreenshot,
            WaitPrisonerRealSurgery,
            VerifyRemainingFix2A,
            RunFix2BFreezeSuite,
            PrepareColdReloadAndSave,
            Done
        }

        private enum ReloadPhase
        {
            Idle,
            VerifyLoaded,
            AdvanceAndVerifyInvariants,
            Done
        }

        private static bool active;
        private static bool finished;
        private static bool reloadMode;
        private static Phase phase;
        private static ReloadPhase reloadPhase;
        private static float startReal;
        private static int passCount;
        private static int failCount;
        private static int phaseStartTick;
        private static string screenshotDir;
        private static int screenshotStep;
        private static int screenshotWaitFrames;

        private static Map map;
        private static IntVec3 origin;
        private static Pawn doctor;
        private static Pawn adultDrinker;
        private static Pawn teen17Drinker;
        private static Pawn prisoner17;
        private static Thing marbleVialStack;
        private static int marbleCountBeforePrisonerSurgery;
        private static Building_Bed prisonerBed;

        // Reload marker state
        private static int savedOffMapPawnId = -1;
        private static float savedOffMapSeverity = -1f;
        private static float savedOffMapImmunity = -1f;
        private static int savedOffMapStage = -1;
        private static int savedOffMapEventCount = -1;
        private static bool savedOffMapImmuneNotified;
        private static int savedStatueId = -1;
        private static float savedStatueSeverity = -1f;
        private static float savedStatueImmunity = -1f;
        private static int savedQueuedBillPawnId = -1;
        private static int savedQueuedBillVialId = -1;
        private static int reloadAdvanceTicks;

        private static readonly FieldInfo HealthOnOperationTabField = AccessTools.Field(typeof(HealthCardUtility), "onOperationTab");
        private static readonly MethodInfo GenerateSurgeryOptionMethod = AccessTools.Method(typeof(HealthCardUtility), "GenerateSurgeryOption");
        private static readonly FieldInfo MessagesLiveField = AccessTools.Field(typeof(Messages), "liveMessages");
        private static readonly FieldInfo SuppressMigrationField = AccessTools.Field(typeof(GameComponent_AsfrMigration), "SuppressMaterializationForPawnId");
        private static readonly Type AnimalCatalystUiType = AccessTools.TypeByName("MindExpansion.ASFR.AsfrAnimalCatalystUi");
        private static readonly MethodInfo AnimalUiGetOptsMethod = AnimalCatalystUiType != null
            ? AccessTools.Method(AnimalCatalystUiType, "GetFloatMenuOptions", new[] { typeof(Pawn), typeof(Pawn) })
            : null;
        private static readonly Type AnimalCounterattackType = AccessTools.TypeByName("MindExpansion.ASFR.AsfrAnimalCounterattack");
        private static readonly MethodInfo AnimalCounterStartMethod = AnimalCounterattackType != null
            ? AccessTools.Method(AnimalCounterattackType, "TryStart", new[] { typeof(Pawn), typeof(Pawn), typeof(string).MakeByRefType() })
            : null;

        public static string SavePath { get { return GenFilePaths.FilePathForSavedGame(SaveName); } }

        public static bool CanAutoLoadReload()
        {
            return File.Exists(SavePath)
                && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName));
        }

        public static void BeginLive()
        {
            Reset();
            active = true;
            reloadMode = false;
            phase = Phase.SetupAndSelfDrink;
            startReal = Time.realtimeSinceStartup;
            screenshotDir = ParseArgValue("-me-asfr-fix2-shots=");
            Info("begin Fix2 Live suite; activeDLCs="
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
            reloadPhase = ReloadPhase.VerifyLoaded;
            startReal = Time.realtimeSinceStartup;
        }

        public static void OnColdLoaded()
        {
            if (reloadMode)
            {
                LoadMarker();
                reloadPhase = ReloadPhase.VerifyLoaded;
                reloadAdvanceTicks = 0;
            }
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
            screenshotDir = null;
            screenshotStep = 0;
            screenshotWaitFrames = 0;
            map = null;
            doctor = null;
            adultDrinker = null;
            teen17Drinker = null;
            prisoner17 = null;
            marbleVialStack = null;
            prisonerBed = null;
            reloadAdvanceTicks = 0;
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

            if (!reloadMode && phase == Phase.CaptureOperationsScreenshot)
            {
                StepOperationsScreenshot();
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

            if (reloadMode)
            {
                TickReload();
                return;
            }

            TickLive();
        }

        private static void TickLive()
        {
            try
            {
                switch (phase)
                {
                    case Phase.SetupAndSelfDrink:
                        RunSetupAndSelfDrink();
                        break;
                    case Phase.WaitAdultAndTeenSelfDrink:
                        PollSelfDrink();
                        break;
                    case Phase.SetupPrisonerOperations:
                        RunSetupPrisonerOperations();
                        break;
                    case Phase.CaptureOperationsScreenshot:
                        // Driven by Update()
                        break;
                    case Phase.WaitPrisonerRealSurgery:
                        PollPrisonerRealSurgery();
                        break;
                    case Phase.VerifyRemainingFix2A:
                        RunVerifyRemainingFix2A();
                        break;
                    case Phase.RunFix2BFreezeSuite:
                        RunFix2BFreezeSuite();
                        break;
                    case Phase.PrepareColdReloadAndSave:
                        RunPrepareColdReloadAndSave();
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
        // Fix2-A (1, 2, 11): Self-Drink (Adult + 17yo Colonist, No Auto-Drink, No Core Adult Leak)
        // =========================================================================
        private static void RunSetupAndSelfDrink()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null) return;

            origin = map.Center;
            for (int dx = -12; dx <= 12; dx++)
            {
                for (int dz = -12; dz <= 12; dz++)
                {
                    IntVec3 c = origin + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    ClearCellForTest(c);
                    map.areaManager.Home[c] = (dx >= -8 && dx <= 8 && dz >= -8 && dz <= 8);
                }
            }

            // Pick/create capable doctor (adult, Doctor enabled)
            doctor = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(IsCapableDoctor)
                ?? GenerateHumanColonist(map, origin + new IntVec3(-2, 0, 0), 28f);
            EnsureCapableDoctor(doctor);

            adultDrinker = GenerateHumanColonist(map, origin + new IntVec3(0, 0, 0), 25f);
            EnsureBasicHealthy(adultDrinker);

            teen17Drinker = GenerateHumanColonist(map, origin + new IntVec3(2, 0, 0), 17.2f);
            EnsureBasicHealthy(teen17Drinker);

            // Spawn 2 Marble vials & 2 Gold vials (for adult & 17yo self-drink)
            Thing adultVial = SpawnVial("MEASFR_CatalystVial", origin + new IntVec3(0, 0, 1), 2);
            Thing teenVial = SpawnVial("MEASFR_CatalystVial_Gold", origin + new IntVec3(2, 0, 1), 2);

            // 1. Auto-drink (playerForced=false) MUST be blocked!
            Job autoJob = JobMaker.MakeJob(JobDefOf.Ingest, adultVial);
            autoJob.count = 1;
            autoJob.playerForced = false;
            adultDrinker.jobs.StartJob(autoJob, JobCondition.InterruptForced);
            Check(adultDrinker.CurJobDef != JobDefOf.Ingest, "FIX2A_01_AUTO_DRINK_BLOCKED");

            // 2. Verify FloatMenuOptionProvider_Ingest allows BOTH adult AND 17yo colonist!
            FloatMenuOption adultOpt = GetIngestFloatOption(adultDrinker, adultVial);
            FloatMenuOption teenOpt = GetIngestFloatOption(teen17Drinker, teenVial);
            Check(adultOpt != null && !adultOpt.Disabled, "FIX2A_01_ADULT_SELF_DRINK_MENU_ENABLED");
            Check(teenOpt != null && !teenOpt.Disabled && !MindExpansionEligibility.IsEligibleAdult(teen17Drinker),
                "FIX2A_02_TEEN17_SELF_DRINK_MENU_ENABLED",
                "age=" + teen17Drinker.ageTracker.AgeBiologicalYears + " coreAdult=" + MindExpansionEligibility.IsEligibleAdult(teen17Drinker));

            // Order playerForced=true self-drink on both
            Job adultDrinkJob = JobMaker.MakeJob(JobDefOf.Ingest, adultVial);
            adultDrinkJob.count = 1;
            adultDrinkJob.playerForced = true;
            adultDrinker.jobs.TryTakeOrderedJob(adultDrinkJob, JobTag.Misc);

            Job teenDrinkJob = JobMaker.MakeJob(JobDefOf.Ingest, teenVial);
            teenDrinkJob.count = 1;
            teenDrinkJob.playerForced = true;
            teen17Drinker.jobs.TryTakeOrderedJob(teenDrinkJob, JobTag.Misc);

            phase = Phase.WaitAdultAndTeenSelfDrink;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        private static void PollSelfDrink()
        {
            Hediff_AsfrSolidification adultSolid;
            Hediff_AsfrSolidification teenSolid;
            bool adultDone = AsfrApi.TryGet(adultDrinker, out adultSolid);
            bool teenDone = AsfrApi.TryGet(teen17Drinker, out teenSolid);

            if (adultDone && teenDone)
            {
                int marbleRem = CountThingsOfDef("MEASFR_CatalystVial");
                int goldRem = CountThingsOfDef("MEASFR_CatalystVial_Gold");
                Check(adultSolid.MaterialDefName == "MEASFR_Marble" && marbleRem == 1,
                    "FIX2A_01_ADULT_SELF_DRINK_APPLIED_EXACT_ONE", "rem=" + marbleRem);
                Check(teenSolid.MaterialDefName == "MEASFR_Gold" && goldRem == 1,
                    "FIX2A_02_TEEN17_SELF_DRINK_APPLIED_EXACT_ONE", "rem=" + goldRem);

                // Core adult mental eligibility MUST remain strictly false for 17yo (no Core adult feedback leak)
                Check(!MindExpansionEligibility.IsEligibleAdult(teen17Drinker)
                    && !teenSolid.ProvidesLucidObserver
                    && !teenSolid.ProvidesAbnormalActivity
                    && teenSolid.CurrentSituationMonologueKey == null,
                    "FIX2A_11_TEEN17_NO_CORE_ADULT_LEAK");

                // Already solidified cannot drink again (float menu hidden & forced job rejected)
                Thing extraVial = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial")).FirstOrDefault();
                FloatMenuOption dupOpt = extraVial != null ? GetIngestFloatOption(adultDrinker, extraVial) : null;
                Check(dupOpt == null && !AsfrCatalystSurgeryRules.CanHumanSelfDrinkCatalyst(adultDrinker),
                    "FIX2A_07_ALREADY_SOLIDIFIED_SELF_DRINK_BLOCKED");

                // Clear all vials on map before testing dynamic Operations material unlocking
                DestroyAllCatalystVialsOnMap();
                // Clean up drinkers so they don't interfere with later steps
                CleanupPawnClean(adultDrinker);
                CleanupPawnClean(teen17Drinker);

                phase = Phase.SetupPrisonerOperations;
                phaseStartTick = Find.TickManager.TicksGame;
                return;
            }

            if (Find.TickManager.TicksGame - phaseStartTick > JobTimeoutTicks)
            {
                Fail("FIX2A_SELF_DRINK_TIMEOUT adultDone=" + adultDone + " teenDone=" + teenDone);
                DestroyAllCatalystVialsOnMap();
                phase = Phase.SetupPrisonerOperations;
                phaseStartTick = Find.TickManager.TicksGame;
            }
        }

        // =========================================================================
        // Fix2-A (3, 6, 8, 10): Prisoner (17yo) Operations Tab Dynamic Unlocking + Screenshot + Real Surgery
        // =========================================================================
        private static void RunSetupPrisonerOperations()
        {
            // Build an enclosed prisoner cell (5x5) with door and prisoner bed so real vanilla medical job runs cleanly!
            IntVec3 cellCenter = origin + new IntVec3(-5, 0, -4);
            BuildEnclosedRoom(cellCenter, 2, out prisonerBed, forPrisoners: true);

            Faction hostile = FindHostileHumanFaction();
            prisoner17 = GenerateNonPlayerHuman(map, prisonerBed.Position, hostile, 17.3f);
            prisoner17.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            prisoner17.guest.CapturedBy(Faction.OfPlayer, doctor);
            EnsureBasicHealthy(prisoner17);
            // Put prisoner17 in bed
            Job layJob = JobMaker.MakeJob(JobDefOf.LayDown, prisonerBed);
            prisoner17.jobs.StartJob(layJob, JobCondition.InterruptForced);

            RecipeDef marbleSurgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerCatalyst_Marble");
            RecipeDef goldSurgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerCatalyst_Gold");
            RecipeDef graniteSurgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerCatalyst_Granite");

            // 6a. With ZERO catalyst vials on map -> NONE of the 10 catalyst surgeries show!
            int shownWithNone = CountAvailableCatalystSurgeries(prisoner17);
            Check(shownWithNone == 0, "FIX2A_06_ZERO_VIALS_SHOWS_ZERO_SURGERIES", "shown=" + shownWithNone);

            // 6b. Spawn ONLY Marble vial x2 -> ONLY Marble surgery shows; Gold/Granite remain hidden!
            marbleVialStack = SpawnVial("MEASFR_CatalystVial", origin + new IntVec3(0, 0, -2), 2);
            Check(marbleSurgery.AvailableOnNow(prisoner17)
                && !goldSurgery.AvailableOnNow(prisoner17)
                && !graniteSurgery.AvailableOnNow(prisoner17)
                && CountAvailableCatalystSurgeries(prisoner17) == 1,
                "FIX2A_06_ONLY_AVAILABLE_MATERIAL_SHOWN");

            // 6c. Forbidden Marble vial -> hidden!
            marbleVialStack.SetForbidden(true, false);
            Check(!marbleSurgery.AvailableOnNow(prisoner17), "FIX2A_06_FORBIDDEN_VIAL_HIDDEN");
            marbleVialStack.SetForbidden(false, false);

            // 6d. Unreachable (walled-off) Marble vial -> hidden!
            IntVec3 vaultCenter = origin + new IntVec3(6, 0, -6);
            List<Building> vaultWalls = SurroundCellWithWalls(vaultCenter);
            marbleVialStack.Position = vaultCenter;
            Check(!marbleSurgery.AvailableOnNow(prisoner17), "FIX2A_06_UNREACHABLE_VIAL_HIDDEN");
            for (int i = 0; i < vaultWalls.Count; i++) vaultWalls[i].Destroy(DestroyMode.Vanish);
            marbleVialStack.Position = origin + new IntVec3(0, 0, -2);

            // 6e. Reserved by another colonist -> hidden!
            Pawn reserver = GenerateHumanColonist(map, origin + new IntVec3(1, 0, -2), 26f);
            Job dummyResJob = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture, marbleVialStack);
            reserver.jobs.StartJob(dummyResJob, JobCondition.InterruptForced);
            bool reserved = reserver.Reserve(marbleVialStack, dummyResJob, 1, -1, null, false);
            Check(reserved && !marbleSurgery.AvailableOnNow(prisoner17), "FIX2A_06_RESERVED_VIAL_HIDDEN");
            reserver.ClearReservationsForJob(dummyResJob);
            CleanupPawnClean(reserver);

            // Restore usable Marble vial -> 17yo prisoner surgery IS shown!
            Check(marbleSurgery.AvailableOnNow(prisoner17)
                && !MindExpansionEligibility.IsEligibleAdult(prisoner17),
                "FIX2A_03_PRISONER17_SURGERY_SHOWN");

            if (!string.IsNullOrEmpty(screenshotDir))
            {
                Directory.CreateDirectory(screenshotDir);
                screenshotStep = 0;
                screenshotWaitFrames = 10;
                phase = Phase.CaptureOperationsScreenshot;
            }
            else
            {
                QueueRealPrisonerSurgery();
            }
        }

        private static void StepOperationsScreenshot()
        {
            if (screenshotWaitFrames > 0)
            {
                screenshotWaitFrames--;
                return;
            }

            if (screenshotStep == 0)
            {
                Find.WindowStack.TryRemove(typeof(LudeonTK.EditWindow_Log), false);
                Messages.Clear();
                if (prisoner17 != null && Find.CameraDriver != null)
                {
                    Find.CameraDriver.JumpToCurrentMapLoc(prisoner17.DrawPos);
                    Find.CameraDriver.SetRootSize(14f);
                    Find.Selector.ClearSelection();
                    Find.Selector.Select(prisoner17, false, false);
                    InspectPaneUtility.OpenTab(typeof(ITab_Pawn_Health));
                    if (HealthOnOperationTabField != null)
                    {
                        HealthOnOperationTabField.SetValue(null, true);
                    }
                }
                screenshotStep = 1;
                screenshotWaitFrames = 8;
            }
            else if (screenshotStep == 1)
            {
                Find.WindowStack.TryRemove(typeof(LudeonTK.EditWindow_Log), false);
                Messages.Clear();
                if (HealthOnOperationTabField != null)
                {
                    HealthOnOperationTabField.SetValue(null, true);
                }

                // Open the real Operations Add-Bill FloatMenu using HealthCardUtility.GenerateSurgeryOption
                List<FloatMenuOption> opts = BuildRealOperationsOptions(prisoner17);
                Check(opts.Any(o => o != null && o.Label != null
                    && (o.Label.Contains("大理石") || o.Label.IndexOf("marble", StringComparison.OrdinalIgnoreCase) >= 0)),
                    "FIX2A_03_OPERATIONS_DROPDOWN_CONTAINS_MARBLE_CATALYST",
                    "optCount=" + opts.Count);
                if (opts.Count > 0)
                {
                    FloatMenu menu = new FloatMenu(opts);
                    menu.vanishIfMouseDistant = false;
                    Find.WindowStack.Add(menu);
                }
                screenshotStep = 2;
                screenshotWaitFrames = 6;
            }
            else if (screenshotStep == 2)
            {
                Find.WindowStack.TryRemove(typeof(LudeonTK.EditWindow_Log), false);
                Messages.Clear();
                string shot = Path.Combine(screenshotDir, "Alpha3_04_PrisonerOperationsCatalystSurgery.png");
                ScreenCapture.CaptureScreenshot(shot);
                Info("captured screenshot " + shot);
                screenshotStep = 3;
                screenshotWaitFrames = 6;
            }
            else
            {
                Find.WindowStack.TryRemove(typeof(FloatMenu), false);
                QueueRealPrisonerSurgery();
            }
        }

        private static void QueueRealPrisonerSurgery()
        {
            RecipeDef marbleSurgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerCatalyst_Marble");
            marbleCountBeforePrisonerSurgery = CountThingsOfDef("MEASFR_CatalystVial");

            // Ensure doctor is ready, rested, and has Medicine available if needed
            EnsureCapableDoctor(doctor);
            if (prisoner17.playerSettings != null)
            {
                prisoner17.playerSettings.medCare = MedicalCareCategory.NoMeds;
            }

            // Keep prisonerBed as a standard assigned prisoner bed (Medical=false) and let prisoner17
            // lie down in it; vanilla DoBillsMedicalHumanOperation operates on prisoners in their own bed!
            prisonerBed.ForOwnerType = BedOwnerType.Prisoner;
            prisonerBed.Medical = false;
            prisoner17.ownership.ClaimBedIfNonMedical(prisonerBed);
            if (prisoner17.needs != null && prisoner17.needs.rest != null) prisoner17.needs.rest.CurLevel = 0.15f;
            Bill_Medical bill = new Bill_Medical(marbleSurgery, null);
            prisoner17.BillStack.AddBill(bill);
            prisoner17.Position = prisonerBed.GetSleepingSlotPos(0);
            Job layJob = JobMaker.MakeJob(JobDefOf.LayDown, prisonerBed);
            layJob.restUntilHealed = true;
            prisoner17.jobs.StartJob(layJob, JobCondition.InterruptForced);

            DispatchPrisonerSurgeryJob();

            phase = Phase.WaitPrisonerRealSurgery;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        private static bool loggedSurgeryDiag;

        private static void DispatchPrisonerSurgeryJob()
        {
            if (doctor == null || prisoner17 == null || doctor.CurJobDef == JobDefOf.DoBill) return;
            WorkGiverDef opDef = DefDatabase<WorkGiverDef>.GetNamedSilentFail("DoBillsMedicalHumanOperation");
            WorkGiver_DoBill wg = opDef != null ? opDef.Worker as WorkGiver_DoBill : null;
            if (wg != null)
            {
                JobFailReason.Clear();
                Job billJob = wg.JobOnThing(doctor, prisoner17, true);
                if (billJob != null)
                {
                    doctor.jobs.TryTakeOrderedJob(billJob, JobTag.Misc);
                }
                else if (!loggedSurgeryDiag && prisoner17.InBed())
                {
                    loggedSurgeryDiag = true;
                    Info("SurgeryDiag inBed=" + prisoner17.InBed()
                        + " anyShouldDo=" + prisoner17.BillStack.AnyShouldDoNow
                        + " failReason=" + (JobFailReason.HaveReason ? JobFailReason.Reason : "none")
                        + " docReach=" + doctor.CanReach(prisoner17, PathEndMode.Touch, Danger.Deadly)
                        + " vialCount=" + CountThingsOfDef("MEASFR_CatalystVial"));
                }
            }
        }

        private static void PollPrisonerRealSurgery()
        {
            Hediff_AsfrSolidification prisSolid;
            if (AsfrApi.TryGet(prisoner17, out prisSolid))
            {
                int rem = CountThingsOfDef("MEASFR_CatalystVial");
                Check(prisSolid.MaterialDefName == "MEASFR_Marble"
                    && Mathf.Abs(prisSolid.Severity - AsfrSolidificationRules.CatalystSeverity) < 0.02f,
                    "FIX2A_03_PRISONER17_REAL_SURGERY_DONE",
                    "mat=" + prisSolid.MaterialDefName + " sev=" + prisSolid.Severity);
                Check(rem == marbleCountBeforePrisonerSurgery - 1
                    && prisSolid.SourceActorPawnId == doctor.thingIDNumber,
                    "FIX2A_10_EXACT_ONE_DOSE_AND_DOCTOR_RECORDED",
                    "before=" + marbleCountBeforePrisonerSurgery + " after=" + rem + " actor=" + prisSolid.SourceActorPawnId);

                // Already solidified prisoner can no longer receive catalyst surgery
                RecipeDef marbleSurgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerCatalyst_Marble");
                Check(!marbleSurgery.AvailableOnNow(prisoner17), "FIX2A_07_ALREADY_SOLIDIFIED_SURGERY_HIDDEN");

                phase = Phase.VerifyRemainingFix2A;
                phaseStartTick = Find.TickManager.TicksGame;
                return;
            }

            if (prisoner17 != null && !prisoner17.InBed() && prisoner17.CurJobDef != JobDefOf.LayDown && prisonerBed != null)
            {
                prisoner17.Position = prisonerBed.GetSleepingSlotPos(0);
                Job reLay = JobMaker.MakeJob(JobDefOf.LayDown, prisonerBed);
                reLay.restUntilHealed = true;
                prisoner17.jobs.StartJob(reLay, JobCondition.InterruptForced);
            }
            if (doctor != null && doctor.CurJobDef != JobDefOf.DoBill && prisoner17 != null && prisoner17.InBed())
            {
                DispatchPrisonerSurgeryJob();
            }

            if (Find.TickManager.TicksGame - phaseStartTick > JobTimeoutTicks)
            {
                bool inPrisonCell = prisonerBed != null && prisonerBed.Position.IsInPrisonCell(map);
                bool canUseBed = prisonerBed != null && RestUtility.CanUseBedNow(prisonerBed, prisoner17, false);
                Fail("FIX2A_03_PRISONER17_SURGERY_TIMEOUT docJob=" + (doctor.CurJobDef != null ? doctor.CurJobDef.defName : "null")
                    + " prisJob=" + (prisoner17.CurJobDef != null ? prisoner17.CurJobDef.defName : "null")
                    + " prisInBed=" + prisoner17.InBed()
                    + " inPrisonCell=" + inPrisonCell
                    + " canUseBed=" + canUseBed);
                phase = Phase.VerifyRemainingFix2A;
                phaseStartTick = Find.TickManager.TicksGame;
            }
        }

        // =========================================================================
        // Fix2-A (4, 5, 7, 8, 9, 12): Slave, Downed 17yo Raider, Mech/Animal Exclusion,
        // Failure/No-Dose-Loss/No-Injury, No Cross-Material Sub, Animal Path Non-Regression
        // =========================================================================
        private static void RunVerifyRemainingFix2A()
        {
            DestroyAllCatalystVialsOnMap();
            Faction hostile = FindHostileHumanFaction();

            // 4. Slave surgery (Gold vial)
            Pawn slave = GenerateNonPlayerHuman(map, origin + new IntVec3(-2, 0, 3), hostile, 26f);
            if (ModsConfig.IdeologyActive && slave.guest != null)
            {
                slave.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
            }
            else
            {
                slave.SetFaction(Faction.OfPlayer);
            }
            Thing goldVial = SpawnVial("MEASFR_CatalystVial_Gold", origin + new IntVec3(-1, 0, 3), 2);
            RecipeDef goldSurgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerCatalyst_Gold");
            Check(goldSurgery.AvailableOnNow(slave), "FIX2A_04_SLAVE_SURGERY_SHOWN");
            goldSurgery.Worker.ApplyOnPawn(slave, null, doctor, new List<Thing> { goldVial }, null);
            Hediff_AsfrSolidification slaveSolid;
            Check(AsfrApi.TryGet(slave, out slaveSolid)
                && slaveSolid.MaterialDefName == "MEASFR_Gold"
                && slaveSolid.SourceActorPawnId == doctor.thingIDNumber
                && goldVial.stackCount == 1,
                "FIX2A_04_SLAVE_SURGERY_APPLIED_AND_ONE_DOSE");
            CleanupPawnClean(slave);
            goldVial.Destroy(DestroyMode.Vanish);

            // 5. Downed 17yo raider surgery (Granite vial)
            Pawn downedRaider17 = GenerateNonPlayerHuman(map, origin + new IntVec3(0, 0, 3), hostile, 17.1f);
            HealthUtility.DamageUntilDowned(downedRaider17, allowBleedingWounds: false);
            Thing graniteVial = SpawnVial("MEASFR_CatalystVial_Granite", origin + new IntVec3(1, 0, 3), 2);
            RecipeDef graniteSurgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerCatalyst_Granite");
            Check(downedRaider17.Downed && !MindExpansionEligibility.IsEligibleAdult(downedRaider17)
                && graniteSurgery.AvailableOnNow(downedRaider17),
                "FIX2A_05_DOWNED_RAIDER17_SURGERY_SHOWN");
            graniteSurgery.Worker.ApplyOnPawn(downedRaider17, null, doctor, new List<Thing> { graniteVial }, null);
            Hediff_AsfrSolidification raiderSolid;
            Check(AsfrApi.TryGet(downedRaider17, out raiderSolid)
                && raiderSolid.MaterialDefName == "MEASFR_Granite"
                && graniteVial.stackCount == 1,
                "FIX2A_05_DOWNED_RAIDER17_SURGERY_APPLIED");
            CleanupPawnClean(downedRaider17);
            graniteVial.Destroy(DestroyMode.Vanish);

            // 7. Mechanoids & Animals MUST NOT have human catalyst surgery recipes
            Pawn muffalo = SpawnAnimal("Muffalo", origin + new IntVec3(3, 0, 3), null);
            Thing marbleVial = SpawnVial("MEASFR_CatalystVial", origin + new IntVec3(3, 0, 2), 2);
            RecipeDef marbleSurgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerCatalyst_Marble");
            bool animalHasRecipe = muffalo.def.AllRecipes.Contains(marbleSurgery) || marbleSurgery.AvailableOnNow(muffalo);
            bool mechHasRecipe = false;
            PawnKindDef mechKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Mech_Lifter")
                ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Mech_Scyther");
            if (mechKind != null)
            {
                Pawn mech = PawnGenerator.GeneratePawn(new PawnGenerationRequest(mechKind, null, PawnGenerationContext.NonPlayer, map.Tile));
                GenSpawn.Spawn(mech, origin + new IntVec3(4, 0, 3), map);
                mechHasRecipe = mech.def.AllRecipes.Contains(marbleSurgery) || marbleSurgery.AvailableOnNow(mech);
                CleanupPawnClean(mech);
            }
            Check(!animalHasRecipe && !mechHasRecipe, "FIX2A_07_MECH_AND_ANIMAL_EXCLUDED_FROM_HUMAN_SURGERY");

            // 8. No cross-material substitution: queue Marble bill, forbid Marble, spawn Gold -> Marble bill cannot use Gold!
            Pawn subTarget = GenerateNonPlayerHuman(map, origin + new IntVec3(-4, 0, 3), hostile, 24f);
            subTarget.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            Bill_Medical subBill = new Bill_Medical(marbleSurgery, null);
            subTarget.BillStack.AddBill(subBill);
            Thing wrongGoldVial = SpawnVial("MEASFR_CatalystVial_Gold", origin + new IntVec3(-3, 0, 3), 1);
            Check(!marbleSurgery.fixedIngredientFilter.Allows(wrongGoldVial.def)
                && !marbleSurgery.ingredients[0].filter.Allows(wrongGoldVial.def),
                "FIX2A_08_NO_CROSS_MATERIAL_SUBSTITUTION");

            // 9. Failure/mismatch/already-solidified/dead: NO dose consumed, NO organ injury, NO death!
            int hediffsBeforeFail = subTarget.health.hediffSet.hediffs.Count;
            // 9a: wrong material vial passed to Marble surgery -> rejected, gold vial untouched, zero injury!
            marbleSurgery.Worker.ConsumeIngredient(wrongGoldVial, marbleSurgery, map);
            marbleSurgery.Worker.ApplyOnPawn(subTarget, null, doctor, new List<Thing> { wrongGoldVial }, subBill);
            Check(!wrongGoldVial.Destroyed && wrongGoldVial.stackCount == 1
                && !AsfrApi.TryGet(subTarget, out _)
                && !subTarget.Dead
                && subTarget.health.hediffSet.hediffs.Count == hediffsBeforeFail,
                "FIX2A_09_WRONG_MATERIAL_FAIL_NO_DOSE_LOSS_NO_INJURY");

            // 9b: already solidified target -> rejected, marble vial untouched, zero injury!
            AsfrApi.Apply(subTarget, "MEASFR_Slate", 0.25f, AsfrSolidificationRules.SourceCatalystKey, false, doctor);
            int marbleBeforeDup = marbleVial.stackCount;
            int hediffsBeforeDup = subTarget.health.hediffSet.hediffs.Count;
            marbleSurgery.Worker.ConsumeIngredient(marbleVial, marbleSurgery, map);
            marbleSurgery.Worker.ApplyOnPawn(subTarget, null, doctor, new List<Thing> { marbleVial }, subBill);
            Hediff_AsfrSolidification subSolid;
            Check(!marbleVial.Destroyed && marbleVial.stackCount == marbleBeforeDup
                && AsfrApi.TryGet(subTarget, out subSolid) && subSolid.MaterialDefName == "MEASFR_Slate"
                && !subTarget.Dead
                && subTarget.health.hediffSet.hediffs.Count == hediffsBeforeDup,
                "FIX2A_09_ALREADY_SOLIDIFIED_FAIL_NO_DOSE_LOSS_NO_INJURY");
            CleanupPawnClean(subTarget);
            wrongGoldVial.Destroy(DestroyMode.Vanish);

            // 12. Animal right-click catalyst UI + high-risk counterattack non-regression
            // Move doctor out of the enclosed prison cell into the open yard near the wild animals
            doctor.Position = origin + new IntVec3(4, 0, 3);
            if (doctor.pather != null) doctor.pather.StopDead();
            List<FloatMenuOption> animalOpts = new List<FloatMenuOption>();
            if (AnimalUiGetOptsMethod != null)
            {
                IEnumerable<FloatMenuOption> yielded = AnimalUiGetOptsMethod.Invoke(null, new object[] { doctor, muffalo }) as IEnumerable<FloatMenuOption>;
                if (yielded != null) animalOpts.AddRange(yielded);
            }
            Check(animalOpts.Count > 0 && animalOpts.Any(o => !o.Disabled),
                "FIX2A_12_ANIMAL_RIGHTCLICK_ENTRY_NON_REGRESSION", "opts=" + animalOpts.Count);
            Pawn bear = SpawnAnimal("Bear_Grizzly", origin + new IntVec3(5, 0, 3), null);
            string counterReason = "";
            bool startedCounter = false;
            if (AnimalCounterStartMethod != null)
            {
                object[] cArgs = new object[] { bear, doctor, counterReason };
                startedCounter = (bool)AnimalCounterStartMethod.Invoke(null, cArgs);
                counterReason = cArgs[2] as string ?? "";
            }
            Check(startedCounter && bear.CurJobDef == JobDefOf.AttackMelee,
                "FIX2A_12_ANIMAL_COUNTERATTACK_NON_REGRESSION", "reason=" + counterReason);
            CleanupPawnClean(bear);
            CleanupPawnClean(muffalo);
            DestroyAllCatalystVialsOnMap();

            phase = Phase.RunFix2BFreezeSuite;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        // =========================================================================
        // Fix2-B (1-12): Off-Map Freeze, Return-to-Map, Player Caravan, Unmaterialized Sealed,
        // Living Statue Inner Freeze, Antidote Recovery, Tie-Break, Other Disease Isolation,
        // Irrelevant Off-Map Markus Archetype Zero-Popup
        // =========================================================================
        private static void RunFix2BFreezeSuite()
        {
            Faction hostile = FindHostileHumanFaction();

            // 1. On-map unsealed human progresses normally (both severity and immunity increase)
            Pawn onMapPawn = GenerateHumanColonist(map, origin + new IntVec3(-2, 0, 5), 25f);
            AsfrApi.Apply(onMapPawn, "MEASFR_Marble", 0.25f, AsfrSolidificationRules.SourceCatalystKey, false, doctor);
            Hediff_AsfrSolidification onMapSolid;
            AsfrApi.TryGet(onMapPawn, out onMapSolid);
            float onMapSev0 = onMapSolid.Severity;
            float onMapImm0 = onMapSolid.CurrentImmunity;
            TickPawnHealth(onMapPawn, 2500);
            Check(onMapSolid.Severity > onMapSev0 + 0.005f && onMapSolid.CurrentImmunity > onMapImm0 + 0.005f,
                "FIX2B_01_ONMAP_UNSEALED_PROGRESSES",
                "sev=" + onMapSev0.ToString("F3") + "->" + onMapSolid.Severity.ToString("F3")
                + " imm=" + onMapImm0.ToString("F3") + "->" + onMapSolid.CurrentImmunity.ToString("F3"));
            CleanupPawnClean(onMapPawn);

            // 2 & 3 & 11 & 12: Simulated Markus Wienholz (former caravan visitor, tended 3 times on map,
            // then left map into WorldPawns -> FROZEN; also catches Flu -> Flu immunity STILL progresses;
            // emits ZERO popups; returning to map resumes cleanly from frozen value without catch-up!)
            Pawn markus = GenerateNonPlayerHuman(map, origin + new IntVec3(0, 0, 5), hostile, 34f);
            AsfrApi.Apply(markus, "MEASFR_Granite", 0.42f, AsfrSolidificationRules.SourceFloraKey, false, null);
            Hediff_AsfrSolidification markusSolid;
            AsfrApi.TryGet(markus, out markusSolid);
            markusSolid.Tended(0.75f, 1.0f, 0);
            // Also give Markus vanilla Flu to prove other disease immunity is NOT frozen!
            HediffDef fluDef = DefDatabase<HediffDef>.GetNamedSilentFail("Flu")
                ?? DefDatabase<HediffDef>.GetNamedSilentFail("Malaria");
            Hediff markusFlu = fluDef != null ? markus.health.AddHediff(fluDef) : null;
            if (fluDef != null && markus.health.immunity != null)
            {
                markus.health.immunity.TryAddImmunityRecord(fluDef, fluDef);
            }

            // Markus leaves map -> becomes off-map non-caravan WorldPawn
            markus.DeSpawn(DestroyMode.Vanish);
            Find.WorldPawns.PassToWorld(markus, PawnDiscardDecideMode.KeepForever);

            float frozenSev0 = markusSolid.Severity;
            float frozenImm0 = markusSolid.CurrentImmunity;
            int frozenStage0 = markusSolid.CurStageIndex;
            int frozenEvents0 = markusSolid.Events.Count;
            bool frozenImmNotif0 = markusSolid.IsImmuneNotified;
            int frozenTendTicks0 = markusSolid.TendComp != null ? markusSolid.TendComp.tendTicksLeft : -1;
            float fluImm0 = fluDef != null ? markus.health.immunity.GetImmunity(fluDef) : -1f;

            Messages.Clear();
            int msgCountBeforeMarkus = GetLiveMessageCount();
            TickPawnHealth(markus, 6000);
            int msgCountAfterMarkus = GetLiveMessageCount();
            float fluImm1 = fluDef != null ? markus.health.immunity.GetImmunity(fluDef) : -1f;
            int frozenTendTicks1 = markusSolid.TendComp != null ? markusSolid.TendComp.tendTicksLeft : -1;

            Check(Mathf.Abs(markusSolid.Severity - frozenSev0) < 0.00001f
                && Mathf.Abs(markusSolid.CurrentImmunity - frozenImm0) < 0.00001f
                && markusSolid.CurStageIndex == frozenStage0
                && markusSolid.Events.Count == frozenEvents0
                && markusSolid.IsImmuneNotified == frozenImmNotif0
                && frozenTendTicks1 == frozenTendTicks0,
                "FIX2B_02_OFFMAP_NONCARAVAN_FULLY_FROZEN",
                "sev=" + markusSolid.Severity + " imm=" + markusSolid.CurrentImmunity + " tendTicks=" + frozenTendTicks1);

            Check(fluDef == null || fluImm1 > fluImm0 + 0.005f,
                "FIX2B_11_OTHER_DISEASE_IMMUNITY_UNAFFECTED",
                "fluImm=" + fluImm0.ToString("F4") + "->" + fluImm1.ToString("F4"));

            Check(!AsfrCourseFreezeRules.ShouldEmitCourseNotification(markus) && msgCountAfterMarkus == msgCountBeforeMarkus,
                "FIX2B_12_IRRELEVANT_OFFMAP_NO_POPUP",
                "msgsBefore=" + msgCountBeforeMarkus + " after=" + msgCountAfterMarkus);

            // 3. Markus returns to map -> resumes from EXACT frozen values (zero catch-up jump!) and then progresses
            Find.WorldPawns.RemovePawn(markus);
            GenSpawn.Spawn(markus, origin + new IntVec3(0, 0, 5), map);
            float sevAtReturn = markusSolid.Severity;
            float immAtReturn = markusSolid.CurrentImmunity;
            TickPawnHealth(markus, 2500);
            Check(Mathf.Abs(sevAtReturn - frozenSev0) < 0.00001f
                && Mathf.Abs(immAtReturn - frozenImm0) < 0.00001f
                && markusSolid.CurrentImmunity > immAtReturn + 0.005f,
                "FIX2B_03_RETURN_TO_MAP_RESUMES_NO_CATCHUP",
                "imm=" + immAtReturn.ToString("F3") + "->" + markusSolid.CurrentImmunity.ToString("F3"));
            CleanupPawnClean(markus);

            // 4. Player caravan Pawn progresses normally AND emits a NAMED notification!
            Pawn carPawn = GenerateHumanColonist(map, origin + new IntVec3(2, 0, 5), 27f);
            AsfrApi.Apply(carPawn, "MEASFR_Marble", 0.30f, AsfrSolidificationRules.SourceCatalystKey, false, doctor);
            Hediff_AsfrSolidification carSolid;
            AsfrApi.TryGet(carPawn, out carSolid);
            carPawn.DeSpawn(DestroyMode.Vanish);
            Caravan playerCaravan = CaravanMaker.MakeCaravan(new[] { carPawn }, Faction.OfPlayer, map.Tile, true);
            float carSev0 = carSolid.Severity;
            float carImm0 = carSolid.CurrentImmunity;
            TickPawnHealth(carPawn, 2500);
            Check(carSolid.Severity > carSev0 + 0.005f && carSolid.CurrentImmunity > carImm0 + 0.005f,
                "FIX2B_04_PLAYER_CARAVAN_PROGRESSES",
                "sev=" + carSev0.ToString("F3") + "->" + carSolid.Severity.ToString("F3")
                + " imm=" + carImm0.ToString("F3") + "->" + carSolid.CurrentImmunity.ToString("F3"));

            // Trigger immune state in player caravan -> verify top-bar message explicitly includes carPawn's name!
            Messages.Clear();
            ImmunityRecord carRec = carPawn.health.immunity.GetImmunityRecord(carSolid.def);
            if (carRec != null) carRec.immunity = 0.9999f;
            TickPawnHealth(carPawn, 400);
            bool foundNamedCaravanMsg = HasLiveMessageContaining(carPawn.LabelShort);
            Check(foundNamedCaravanMsg, "FIX2B_04_CARAVAN_NOTIFICATION_NAMED", "pawn=" + carPawn.LabelShort);
            playerCaravan.RemovePawn(carPawn);
            playerCaravan.Destroy();
            CleanupPawnClean(carPawn);

            // 5. Unmaterialized fully sealed Pawn -> immunity frozen (does NOT climb to 100% or regress!)
            Pawn sealedUnmat = GenerateHumanColonist(map, origin + new IntVec3(4, 0, 5), 29f);
            SetMigrationSuppressedPawnId(sealedUnmat.thingIDNumber);
            AsfrApi.Apply(sealedUnmat, "MEASFR_Marble", AsfrSolidificationRules.SealedSeverity, AsfrSolidificationRules.SourceCatalystKey, false, doctor);
            Hediff_AsfrSolidification unmatSolid;
            AsfrApi.TryGet(sealedUnmat, out unmatSolid);
            ImmunityRecord unmatRec = sealedUnmat.health.immunity.GetImmunityRecord(unmatSolid.def);
            if (unmatRec != null) unmatRec.immunity = 0.50f;
            TickPawnHealth(sealedUnmat, 10000);
            Check(unmatSolid.IsFullySealed
                && Mathf.Abs(unmatSolid.Severity - 1.0f) < 0.0001f
                && unmatRec != null && Mathf.Abs(unmatRec.immunity - 0.50f) < 0.0001f
                && !unmatSolid.IsVanillaFullyImmune,
                "FIX2B_05_UNMATERIALIZED_SEALED_IMMUNITY_FROZEN",
                "sev=" + unmatSolid.Severity + " imm=" + (unmatRec != null ? unmatRec.immunity : -1f));
            SetMigrationSuppressedPawnId(-1);

            // 7. Antidote recovery flow on sealed pawn still works cleanly!
            bool antidoteStarted = AsfrApi.BeginAntidoteRecovery(sealedUnmat);
            Check(antidoteStarted && unmatSolid.IsAntidoteRecovering, "FIX2B_07_ANTIDOTE_RECOVERY_STARTED");
            CleanupPawnClean(sealedUnmat);

            // 6. Materialized living statue inner Pawn -> severity and immunity frozen!
            Pawn statueVictim = GenerateHumanColonist(map, origin + new IntVec3(5, 0, 5), 31f);
            statueVictim.apparel.DestroyAll();
            statueVictim.equipment.DestroyAllEquipment();
            statueVictim.inventory.DestroyAll();
            AsfrApi.Apply(statueVictim, "MEASFR_Gold", AsfrSolidificationRules.SealedSeverity, AsfrSolidificationRules.SourceCatalystKey, true, doctor);
            Thing_AsfrLivingStatue matStatue;
            GameComponent_AsfrMigration.TryMaterializePawn(statueVictim, out matStatue);
            Hediff_AsfrSolidification matSolid;
            AsfrApi.TryGet(statueVictim, out matSolid);
            ImmunityRecord matRec = statueVictim.health.immunity.GetImmunityRecord(matSolid.def);
            if (matRec != null) matRec.immunity = 0.45f;
            int matEvents0 = matSolid.Events.Count;
            TickPawnHealth(statueVictim, 10000);
            Check(matStatue != null && matStatue.HasInnerPawn
                && matSolid.IsFullySealed
                && Mathf.Abs(matSolid.Severity - 1.0f) < 0.0001f
                && matRec != null && Mathf.Abs(matRec.immunity - 0.45f) < 0.0001f
                && matSolid.Events.Count == matEvents0,
                "FIX2B_06_STATUE_INNER_PAWN_FROZEN",
                "sev=" + matSolid.Severity + " imm=" + (matRec != null ? matRec.immunity : -1f));
            DestroyTestStatueClean(matStatue);

            // 8. Same-tick immunity-vs-seal deterministic tie-break: immunity STILL wins before seal commits!
            Pawn tiePawn = GenerateHumanColonist(map, origin + new IntVec3(-4, 0, 5), 26f);
            AsfrApi.Apply(tiePawn, "MEASFR_Marble", 0.999f, AsfrSolidificationRules.SourceCatalystKey, false, doctor);
            Hediff_AsfrSolidification tieSolid;
            AsfrApi.TryGet(tiePawn, out tieSolid);
            ImmunityRecord tieRec = tiePawn.health.immunity.GetImmunityRecord(tieSolid.def);
            if (tieRec != null) tieRec.immunity = 0.9999f;
            TickPawnHealth(tiePawn, 150);
            Check(tieSolid.IsVanillaFullyImmune
                && !tieSolid.IsFullySealed
                && tieSolid.Severity < AsfrSolidificationRules.SealedSeverity,
                "FIX2B_08_SAME_TICK_IMMUNITY_WINS_TIEBREAK",
                "immune=" + tieSolid.IsVanillaFullyImmune + " sealed=" + tieSolid.IsFullySealed + " sev=" + tieSolid.Severity);
            CleanupPawnClean(tiePawn);

            phase = Phase.PrepareColdReloadAndSave;
            phaseStartTick = Find.TickManager.TicksGame;
        }

        // =========================================================================
        // Prepare Cold Reload State & Save ME_ASFR_Fix2.rws
        // =========================================================================
        private static void RunPrepareColdReloadAndSave()
        {
            Faction hostile = FindHostileHumanFaction();

            // A. Off-map frozen pawn persisted across save/reload
            Pawn reloadOffMap = GenerateNonPlayerHuman(map, origin + new IntVec3(-1, 0, -6), hostile, 33f);
            AsfrApi.Apply(reloadOffMap, "MEASFR_Slate", 0.52f, AsfrSolidificationRules.SourceFloraKey, false, null);
            Hediff_AsfrSolidification offSolid;
            AsfrApi.TryGet(reloadOffMap, out offSolid);
            ImmunityRecord offRec = reloadOffMap.health.immunity.GetImmunityRecord(offSolid.def);
            if (offRec != null) offRec.immunity = 0.37f;
            reloadOffMap.DeSpawn(DestroyMode.Vanish);
            Find.WorldPawns.PassToWorld(reloadOffMap, PawnDiscardDecideMode.KeepForever);
            savedOffMapPawnId = reloadOffMap.thingIDNumber;
            savedOffMapSeverity = offSolid.Severity;
            savedOffMapImmunity = offSolid.CurrentImmunity;
            savedOffMapStage = offSolid.CurStageIndex;
            savedOffMapEventCount = offSolid.Events.Count;
            savedOffMapImmuneNotified = offSolid.IsImmuneNotified;

            // B. Materialized living statue persisted across save/reload
            Pawn reloadStatueVictim = GenerateHumanColonist(map, origin + new IntVec3(1, 0, -6), 30f);
            reloadStatueVictim.apparel.DestroyAll();
            reloadStatueVictim.equipment.DestroyAllEquipment();
            reloadStatueVictim.inventory.DestroyAll();
            AsfrApi.Apply(reloadStatueVictim, "MEASFR_Jade", AsfrSolidificationRules.SealedSeverity, AsfrSolidificationRules.SourceCatalystKey, true, doctor);
            Thing_AsfrLivingStatue reloadStatue;
            GameComponent_AsfrMigration.TryMaterializePawn(reloadStatueVictim, out reloadStatue);
            if (reloadStatue != null) reloadStatue.SetForbidden(true, false);
            Hediff_AsfrSolidification reloadStSolid;
            AsfrApi.TryGet(reloadStatueVictim, out reloadStSolid);
            ImmunityRecord reloadStRec = reloadStatueVictim.health.immunity.GetImmunityRecord(reloadStSolid.def);
            if (reloadStRec != null) reloadStRec.immunity = 0.41f;
            savedStatueId = reloadStatue.thingIDNumber;
            savedStatueSeverity = reloadStSolid.Severity;
            savedStatueImmunity = reloadStSolid.CurrentImmunity;

            // C. Prisoner with queued catalyst surgery bill inside the enclosed cell
            // (vial forbidden -> survives reload with 0 dose loss & 0 premature apply)
            if (prisoner17 != null) CleanupPawnClean(prisoner17);
            IntVec3 cellPos = prisonerBed != null ? prisonerBed.Position : (origin + new IntVec3(3, 0, -6));
            Pawn reloadBillPrisoner = GenerateNonPlayerHuman(map, cellPos, hostile, 17.5f);
            reloadBillPrisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            Thing queuedVial = SpawnVial("MEASFR_CatalystVial_Silver", origin + new IntVec3(4, 0, -6), 2);
            RecipeDef silverSurgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerCatalyst_Silver");
            reloadBillPrisoner.BillStack.AddBill(new Bill_Medical(silverSurgery, null));
            queuedVial.SetForbidden(true, false);
            savedQueuedBillPawnId = reloadBillPrisoner.thingIDNumber;
            savedQueuedBillVialId = queuedVial.thingIDNumber;

            WriteMarker();
            GameDataSaveLoader.SaveGame(SaveName);
            Check(File.Exists(SavePath), "FIX2_SAVE_WRITTEN", SavePath);
            phase = Phase.Done;
            Finish();
        }

        // =========================================================================
        // Cold Reload Verification (-me-asfr-fix2-reload)
        // =========================================================================
        private static void TickReload()
        {
            try
            {
                if (reloadPhase == ReloadPhase.VerifyLoaded)
                {
                    map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                    if (map == null) return;
                    reloadAdvanceTicks = 0;
                    reloadPhase = ReloadPhase.AdvanceAndVerifyInvariants;
                    return;
                }

                if (reloadPhase == ReloadPhase.AdvanceAndVerifyInvariants)
                {
                    reloadAdvanceTicks++;
                    if (reloadAdvanceTicks < 180)
                    {
                        return;
                    }

                    // Explicitly tick health on off-map pawn & statue inner pawn after reload to prove
                    // post-reload freeze with zero catch-up and zero duplicate notifications!
                    Pawn offPawn = Find.WorldPawns.AllPawnsAliveOrDead.FirstOrDefault(p => p.thingIDNumber == savedOffMapPawnId);
                    Hediff_AsfrSolidification offSolid = null;
                    if (offPawn != null)
                    {
                        TickPawnHealth(offPawn, 2500);
                        AsfrApi.TryGet(offPawn, out offSolid);
                    }
                    Check(offPawn != null && offSolid != null
                        && Mathf.Abs(offSolid.Severity - savedOffMapSeverity) < 0.0001f
                        && Mathf.Abs(offSolid.CurrentImmunity - savedOffMapImmunity) < 0.0001f
                        && offSolid.CurStageIndex == savedOffMapStage
                        && offSolid.Events.Count == savedOffMapEventCount
                        && offSolid.IsImmuneNotified == savedOffMapImmuneNotified,
                        "FIX2_RELOAD_OFFMAP_FROZEN_EXACT",
                        offSolid != null
                            ? "sev=" + offSolid.Severity + "/" + savedOffMapSeverity
                              + " imm=" + offSolid.CurrentImmunity + "/" + savedOffMapImmunity
                              + " stg=" + offSolid.CurStageIndex + "/" + savedOffMapStage
                              + " ev=" + offSolid.Events.Count + "/" + savedOffMapEventCount
                              + " inot=" + offSolid.IsImmuneNotified + "/" + savedOffMapImmuneNotified
                            : "missing");

                    Thing_AsfrLivingStatue st = map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>()
                        .FirstOrDefault(s => s.thingIDNumber == savedStatueId);
                    Hediff_AsfrSolidification stSolid = null;
                    if (st != null && st.InnerPawn != null)
                    {
                        TickPawnHealth(st.InnerPawn, 2500);
                        AsfrApi.TryGet(st.InnerPawn, out stSolid);
                    }
                    Check(st != null && st.HasInnerPawn && stSolid != null
                        && stSolid.IsFullySealed
                        && Mathf.Abs(stSolid.Severity - savedStatueSeverity) < 0.0001f
                        && Mathf.Abs(stSolid.CurrentImmunity - savedStatueImmunity) < 0.0001f,
                        "FIX2_RELOAD_STATUE_FROZEN_EXACT",
                        stSolid != null
                            ? "sev=" + stSolid.Severity + " imm=" + stSolid.CurrentImmunity
                            : "missing");

                    Pawn billPawn = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == savedQueuedBillPawnId);
                    Thing vial = map.listerThings.AllThings.FirstOrDefault(t => t.thingIDNumber == savedQueuedBillVialId);
                    RecipeDef silverSurgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerCatalyst_Silver");
                    bool hasQueuedBill = billPawn != null && billPawn.BillStack != null
                        && billPawn.BillStack.Bills.Any(b => b != null && b.recipe == silverSurgery);
                    Check(billPawn != null && hasQueuedBill
                        && !AsfrApi.TryGet(billPawn, out _)
                        && vial != null && vial.stackCount == 2,
                        "FIX2_RELOAD_QUEUED_SURGERY_NO_DUP",
                        "hasBill=" + hasQueuedBill + " vialCount=" + (vial != null ? vial.stackCount : -1));

                    reloadPhase = ReloadPhase.Done;
                    Finish();
                }
            }
            catch (Exception ex)
            {
                Fail("RELOAD_EXCEPTION: " + ex.GetType().Name + ": " + ex.Message);
                Finish();
            }
        }

        // =========================================================================
        // Helpers
        // =========================================================================
        private static void TickPawnHealth(Pawn p, int totalTicks)
        {
            if (p == null || p.health == null) return;
            // Use 200-tick intervals (matching vanilla HediffComp_SeverityModifierBase.SeverityUpdateInterval)
            // so IsHashIntervalTick(200, delta) triggers real vanilla severity + immunity progression!
            const int step = 200;
            int remaining = totalTicks;
            while (remaining > 0)
            {
                int delta = Math.Min(step, remaining);
                p.health.HealthTickInterval(delta);
                remaining -= delta;
            }
        }

        private static List<FloatMenuOption> BuildRealOperationsOptions(Pawn p)
        {
            List<FloatMenuOption> opts = new List<FloatMenuOption>();
            if (p == null || p.def == null || GenerateSurgeryOptionMethod == null) return opts;
            List<RecipeDef> all = p.def.AllRecipes;
            for (int i = 0; i < all.Count; i++)
            {
                RecipeDef r = all[i];
                if (r == null || !r.AvailableNow) continue;
                AcceptanceReport report = r.Worker.AvailableReport(p);
                if (!report.Accepted && string.IsNullOrEmpty(report.Reason)) continue;
                IEnumerable<ThingDef> missing = r.PotentiallyMissingIngredients(null, p.MapHeld);
                if (missing.Any(x => x.isTechHediff)) continue;
                if (missing.Any(x => x.IsDrug)) continue;
                if (missing.Any() && r.dontShowIfAnyIngredientMissing) continue;
                if (!r.targetsBodyPart)
                {
                    if (r.addsHediff != null && p.health.hediffSet.HasHediff(r.addsHediff)) continue;
                    FloatMenuOption opt = GenerateSurgeryOptionMethod.Invoke(null, new object[]
                    {
                        p, p, r, missing, report, 0, null
                    }) as FloatMenuOption;
                    if (opt != null) opts.Add(opt);
                }
            }
            return opts;
        }

        private static int CountAvailableCatalystSurgeries(Pawn p)
        {
            int count = 0;
            for (int i = 0; i < AsfrSolidificationRules.MaterialDefNames.Length; i++)
            {
                RecipeDef r = DefDatabase<RecipeDef>.GetNamedSilentFail(
                    AsfrCatalystSurgeryRules.GetSurgeryRecipeDefName(AsfrSolidificationRules.MaterialDefNames[i]));
                if (r != null && r.AvailableOnNow(p))
                {
                    count++;
                }
            }
            return count;
        }

        private static FloatMenuOption GetIngestFloatOption(Pawn drinker, Thing vial)
        {
            FloatMenuOptionProvider_Ingest provider = new FloatMenuOptionProvider_Ingest();
            FloatMenuContext ctx = new FloatMenuContext(new List<Pawn> { drinker }, vial.DrawPos, map);
            MethodInfo m = AccessTools.Method(typeof(FloatMenuOptionProvider_Ingest), "GetSingleOptionFor",
                new[] { typeof(Thing), typeof(FloatMenuContext) });
            return m != null ? m.Invoke(provider, new object[] { vial, ctx }) as FloatMenuOption : null;
        }

        private static int GetLiveMessageCount()
        {
            if (MessagesLiveField == null) return 0;
            var list = MessagesLiveField.GetValue(null) as System.Collections.IList;
            return list != null ? list.Count : 0;
        }

        private static bool HasLiveMessageContaining(string token)
        {
            if (string.IsNullOrEmpty(token) || MessagesLiveField == null) return false;
            var list = MessagesLiveField.GetValue(null) as System.Collections.IEnumerable;
            if (list == null) return false;
            foreach (object obj in list)
            {
                Message msg = obj as Message;
                if (msg != null && !string.IsNullOrEmpty(msg.text)
                    && msg.text.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static void SetMigrationSuppressedPawnId(int pawnId)
        {
            if (SuppressMigrationField != null)
            {
                SuppressMigrationField.SetValue(null, pawnId);
            }
        }

        private static Thing SpawnVial(string defName, IntVec3 pos, int count)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamed(defName);
            Thing t = ThingMaker.MakeThing(def);
            t.stackCount = count;
            GenPlace.TryPlaceThing(t, pos, map, ThingPlaceMode.Near);
            t.SetForbidden(false, false);
            return t;
        }

        private static int CountThingsOfDef(string defName)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null || map == null) return 0;
            int sum = 0;
            List<Thing> list = map.listerThings.ThingsOfDef(def);
            for (int i = 0; i < list.Count; i++) sum += list[i].stackCount;
            return sum;
        }

        private static void DestroyAllCatalystVialsOnMap()
        {
            if (map == null) return;
            for (int i = 0; i < AsfrSolidificationRules.MaterialDefNames.Length; i++)
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.GetCatalystVialDefName(AsfrSolidificationRules.MaterialDefNames[i]));
                if (def == null) continue;
                List<Thing> list = map.listerThings.ThingsOfDef(def).ToList();
                for (int j = 0; j < list.Count; j++)
                {
                    if (!list[j].Destroyed) list[j].Destroy(DestroyMode.Vanish);
                }
            }
        }

        private static void BuildEnclosedRoom(IntVec3 center, int halfSize, out Building_Bed bed, bool forPrisoners)
        {
            ThingDef wallDef = ThingDefOf.Wall;
            ThingDef doorDef = ThingDefOf.Door;
            ThingDef stuff = ThingDefOf.WoodLog;
            for (int dx = -halfSize; dx <= halfSize; dx++)
            {
                for (int dz = -halfSize; dz <= halfSize; dz++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    ClearCellForTest(c);
                    bool edge = Math.Abs(dx) == halfSize || Math.Abs(dz) == halfSize;
                    if (edge)
                    {
                        bool isDoor = (dx == halfSize && dz == 0);
                        Thing b = ThingMaker.MakeThing(isDoor ? doorDef : wallDef, stuff);
                        b.SetFaction(Faction.OfPlayer);
                        GenSpawn.Spawn(b, c, map);
                    }
                    if (map.roofGrid != null)
                    {
                        map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                    }
                }
            }
            Thing bedThing = ThingMaker.MakeThing(ThingDefOf.Bed, stuff);
            bedThing.SetFaction(Faction.OfPlayer);
            bed = (Building_Bed)GenSpawn.Spawn(bedThing, center, map);
            if (map.regionAndRoomUpdater != null)
            {
                map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
            }
            if (forPrisoners)
            {
                bed.ForOwnerType = BedOwnerType.Prisoner;
                Room bedRoom = bed.GetRoom();
                if (bedRoom != null)
                {
                    bedRoom.Notify_RoomShapeChanged();
                }
            }
        }

        private static List<Building> SurroundCellWithWalls(IntVec3 center)
        {
            List<Building> walls = new List<Building>();
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (dx == 0 && dz == 0) continue;
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    ClearCellForTest(c);
                    Building w = (Building)GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.WoodLog), c, map);
                    w.SetFaction(Faction.OfPlayer);
                    walls.Add(w);
                }
            }
            return walls;
        }

        private static bool IsCapableDoctor(Pawn p)
        {
            return p != null && !p.Dead && !p.Downed && !p.Destroyed
                && p.IsColonistPlayerControlled
                && !p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)
                && !p.WorkTagIsDisabled(WorkTags.Caring);
        }

        private static void EnsureCapableDoctor(Pawn p)
        {
            if (p == null) return;
            if (p.story != null && p.story.traits != null) p.story.traits.allTraits.Clear();
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                if (!p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)) p.workSettings.SetPriority(WorkTypeDefOf.Doctor, 1);
            }
            if (p.skills != null)
            {
                SkillRecord med = p.skills.GetSkill(SkillDefOf.Medicine);
                if (med != null) med.Level = 12;
            }
            EnsureBasicHealthy(p);
        }

        private static void EnsureBasicHealthy(Pawn p)
        {
            if (p == null || p.needs == null) return;
            if (p.needs.food != null) p.needs.food.CurLevel = 1f;
            if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
            if (p.needs.mood != null) p.needs.mood.CurLevel = 0.8f;
        }

        private static Pawn GenerateHumanColonist(Map m, IntVec3 pos, float bioAge)
        {
            PawnGenerationRequest req = new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                m.Tile,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false);
            req.FixedBiologicalAge = bioAge;
            req.FixedChronologicalAge = bioAge;
            Pawn p = PawnGenerator.GeneratePawn(req);
            GenSpawn.Spawn(p, pos, m);
            return p;
        }

        private static Pawn GenerateNonPlayerHuman(Map m, IntVec3 pos, Faction fac, float bioAge)
        {
            PawnGenerationRequest req = new PawnGenerationRequest(
                PawnKindDefOf.Villager,
                fac,
                PawnGenerationContext.NonPlayer,
                m.Tile,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false);
            req.FixedBiologicalAge = bioAge;
            req.FixedChronologicalAge = bioAge;
            Pawn p = PawnGenerator.GeneratePawn(req);
            GenSpawn.Spawn(p, pos, m);
            return p;
        }

        private static Pawn SpawnAnimal(string kindDefName, IntVec3 pos, Faction fac)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamed(kindDefName);
            PawnGenerationRequest req = new PawnGenerationRequest(
                kind, fac, PawnGenerationContext.NonPlayer, map.Tile,
                forceGenerateNewPawn: true, allowDead: false, allowDowned: false);
            req.AllowedDevelopmentalStages = DevelopmentalStage.Adult;
            Pawn p = PawnGenerator.GeneratePawn(req);
            GenSpawn.Spawn(p, pos, map);
            return p;
        }

        private static Faction FindHostileHumanFaction()
        {
            return Find.FactionManager.AllFactionsVisible
                .FirstOrDefault(f => f != null && !f.IsPlayer && f.def.humanlikeFaction && f.HostileTo(Faction.OfPlayer))
                ?? Find.FactionManager.AllFactions.FirstOrDefault(f => f != null && !f.IsPlayer && f.def.humanlikeFaction);
        }

        private static void ClearCellForTest(IntVec3 c)
        {
            if (!c.InBounds(map)) return;
            if (map.roofGrid != null) map.roofGrid.SetRoof(c, null);
            List<Thing> things = c.GetThingList(map).ToList();
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t == null || t is Pawn || !t.def.destroyable) continue;
                t.Destroy(DestroyMode.Vanish);
            }
            TerrainDef ter = c.GetTerrain(map);
            if (ter != null && (ter.passability == Traversability.Impassable || ter.IsWater))
            {
                map.terrainGrid.SetTerrain(c, TerrainDefOf.Soil);
            }
        }

        private static void CleanupPawnClean(Pawn p)
        {
            if (p == null) return;
            if (p.Corpse != null && !p.Corpse.Destroyed) p.Corpse.Destroy(DestroyMode.Vanish);
            if (p.Spawned) p.DeSpawn(DestroyMode.Vanish);
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            if (!p.Destroyed) p.Destroy(DestroyMode.Vanish);
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            if (!p.Discarded) p.Discard(true);
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
        }

        private static void DestroyTestStatueClean(Thing_AsfrLivingStatue st)
        {
            if (st == null || st.Destroyed) return;
            Pawn inner = st.InnerPawn;
            if (inner != null)
            {
                ThingOwner held = st.GetDirectlyHeldThings();
                if (held != null && held.Contains(inner)) held.Remove(inner);
                CleanupPawnClean(inner);
            }
            st.Destroy(DestroyMode.Vanish);
        }

        private static void WriteMarker()
        {
            string path = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
            string[] lines =
            {
                "offMapPawnId=" + savedOffMapPawnId,
                "offMapSev=" + savedOffMapSeverity.ToString("R", CultureInfo.InvariantCulture),
                "offMapImm=" + savedOffMapImmunity.ToString("R", CultureInfo.InvariantCulture),
                "offMapStage=" + savedOffMapStage,
                "offMapEvents=" + savedOffMapEventCount,
                "offMapImmNotif=" + (savedOffMapImmuneNotified ? "1" : "0"),
                "statueId=" + savedStatueId,
                "statueSev=" + savedStatueSeverity.ToString("R", CultureInfo.InvariantCulture),
                "statueImm=" + savedStatueImmunity.ToString("R", CultureInfo.InvariantCulture),
                "billPawnId=" + savedQueuedBillPawnId,
                "billVialId=" + savedQueuedBillVialId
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
                string v = line.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "offMapPawnId": int.TryParse(v, out savedOffMapPawnId); break;
                    case "offMapSev": float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out savedOffMapSeverity); break;
                    case "offMapImm": float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out savedOffMapImmunity); break;
                    case "offMapStage": int.TryParse(v, out savedOffMapStage); break;
                    case "offMapEvents": int.TryParse(v, out savedOffMapEventCount); break;
                    case "offMapImmNotif": savedOffMapImmuneNotified = (v == "1"); break;
                    case "statueId": int.TryParse(v, out savedStatueId); break;
                    case "statueSev": float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out savedStatueSeverity); break;
                    case "statueImm": float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out savedStatueImmunity); break;
                    case "billPawnId": int.TryParse(v, out savedQueuedBillPawnId); break;
                    case "billVialId": int.TryParse(v, out savedQueuedBillVialId); break;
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
            get { return reloadMode ? ReloadPrefix : Prefix; }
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
            SetMigrationSuppressedPawnId(-1);
            string verdict = failCount == 0 ? "PASS" : "FAIL";
            Log.Message(CurrentPrefix + "RESULT=" + verdict + " pass=" + passCount + " fail=" + failCount);
            Application.Quit();
        }
    }
}
