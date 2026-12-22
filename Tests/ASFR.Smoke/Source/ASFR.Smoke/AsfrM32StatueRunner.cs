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
    /// M3.2 acceptance suite: statue touch interaction, independent pending ledger, unseal
    /// success-only one-time Core settlement, cold reload pending summary / feedback and the
    /// seven-day observable vanilla joy weight difference with no statues left in the scene.
    ///
    /// Three processes are used:
    ///   1. -quicktest -me-asfr-smoke -me-asfr-m32        (live setup + touch + caps, save stage 1)
    ///   2. -me-asfr-smoke -me-asfr-m32-reload            (verify pending reload, rollback,
    ///                                                      real unseal settlement, save stage 2)
    ///   3. -me-asfr-smoke -me-asfr-m32-reload            (stage 2: wake feedback once,
    ///                                                      FinishRecovery, 7 day behavior contrast)
    /// </summary>
    public static class AsfrM32StatueRunner
    {
        public const string Prefix = "[ASFR-M32] ";
        public const string ReloadPrefix = "[ASFR-M32Reload] ";
        public const string SaveName = "ME_ASFR_M32";
        public const string MarkerFileName = "ME_ASFR_M32.marker";

        private const float TimeoutSeconds = 900f;
        private const int StepTimeoutTicks = 12000;
        private const float BaselineShame = 25f;
        private const float Eps = 0.001f;

        public static bool Active;

        private static bool finished;
        private static int passCount;
        private static int failCount;
        private static float startReal;
        private static Phase phase;
        private static int stepStartTick;
        private static Map map;
        private static IntVec3 origin;
        private static Building_AsfrDisplayStand stand;
        private static Thing_AsfrLivingStatue statue;
        private static Pawn subject;
        private static Pawn actor;
        private static Pawn rescuer;
        private static Pawn control;
        private static Pawn visitor;
        private static Pawn child;
        private static int subjectId;
        private static int actorId;
        private static int rescuerId;
        private static int controlId;
        private static int visitorId;
        private static int childId;
        private static string statueUid;
        private static int expectedTotalCount;
        private static float expectedTotalIntensity;
        private static int expectedBucketCount;
        private static int expectedTouchCount;
        private static int expectedPublicCount;
        private static bool expectedTouchPublic;
        private static float afterFirstTouch;
        private static float afterSecondTouch;
        private static float afterThirdTouch;
        private static int historyBaseline;

        // Decay setting preservation (test-only sandbox mutation, restored on finish).
        private static bool decaySaved;
        private static float savedDecayShame;
        private static float savedDecayCorruption;
        private static float savedDecayBrainwashing;

        // ==================== RELOAD STATE ====================

        private static bool reloadLoaded;
        private static bool reloadFinished;
        private static float reloadStartReal;
        private static int reloadPass;
        private static int reloadFail;
        private static ReloadPhase reloadPhase;
        private static int reloadStage;
        private static int reloadPhaseStartTick;

        private static Map rMap;
        private static Pawn rSubject;
        private static Pawn rActor;
        private static Pawn rRescuer;
        private static Pawn rControl;
        private static Pawn rVisitor;
        private static int rSubjectId;
        private static int rActorId;
        private static int rRescuerId;
        private static int rControlId;
        private static int rVisitorId;
        private static string rUid;
        private static Thing_AsfrLivingStatue rStatue;
        private static Building_AsfrDisplayStand rStand;
        private static Comp_AsfrSocialExperience rSocial;
        private static Comp_MindExpansion rCore;
        private static AsfrStatuePendingExperienceSummary rSnapshot;

        // Stage 1 marker expectations.
        private static int rExpectedTotalCount;
        private static float rExpectedTotalIntensity;
        private static int rExpectedBucketCount;
        private static int rExpectedTouchCount;
        private static int rExpectedPublicCount;
        private static bool rExpectedTouchPublic;

        // Stage 2 marker expectations.
        private static int rExpectedFeedbackCount;
        private static float rExpectedShame;
        private static float rExpectedCorruption;
        private static float rExpectedBrainwashing;
        private static float rExpectedControlShame;
        private static float rExpectedControlCorruption;
        private static float rExpectedControlBrainwashing;
        private static int rExpectedExperienceCount;
        private static int rExpectedLogEntryCount;
        private static int rExpectedMemoryCount;

        private static float rBeforeShame;
        private static float rBeforeCorruption;
        private static float rBeforeBrainwashing;
        private static int rBeforeLogEntries;
        private static int rBeforeMemoryCount;
        private static int rBeforeExperienceCount;
        private static int rBeforeFeedbackShown;
        private static int rAntidoteCountBefore;
        private static bool rSawUnsealJob;
        private static int rAwakeTick;
        private static bool rFeedbackChecked;

        private enum Phase
        {
            Setup,
            WaitMaterialized,
            MenuAndInterrupt,
            WaitAndInterrupt,
            WaitInterruptSettled,
            FirstTouchStart,
            FirstTouchWait,
            SecondTouchStart,
            SecondTouchWait,
            ThirdTouchStart,
            ThirdTouchWait,
            CapsAndHistory,
            SaveStage1,
            Done
        }

        private enum ReloadPhase
        {
            WaitSettle,
            R1_VerifySummary,
            R1_RollbackStart,
            R1_RollbackWait,
            R1_UnsealStart,
            R1_UnsealWait,
            R1_VerifySettlement,
            R1_SaveStage2,
            R2_VerifyLoaded,
            R2_Wake,
            R2_WakeWait,
            R2_VerifyFeedback,
            R2_WaitFinish,
            R2_VerifyFinishRecovery,
            R2_BehaviorSetup,
            R2_BehaviorCheck,
            Done
        }

        public static string SavePath
        {
            get { return GenFilePaths.FilePathForSavedGame(SaveName); }
        }

        private static string MarkerPath
        {
            get { return Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName); }
        }

        public static void ArmReloadListener()
        {
            // No game event subscription is required for M3.2; the marker selects the stage.
        }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                return SmokeRunner.Enabled
                    && SmokeRunner.M32ReloadEnabled
                    && SmokeRunner.IsSandboxSavePathForVisual()
                    && File.Exists(SavePath)
                    && File.Exists(MarkerPath);
            }
            catch
            {
                return false;
            }
        }

        // ==================== LIVE RUN ====================

        public static void Begin()
        {
            Active = true;
            finished = false;
            passCount = 0;
            failCount = 0;
            startReal = Time.realtimeSinceStartup;
            phase = Phase.Setup;
            ResetHooks();
            Info("begin M3.2 statue touch + pending ledger + unseal settlement verification");
        }

        public static void Tick()
        {
            if (!Active || finished)
            {
                return;
            }

            if (Time.realtimeSinceStartup - startReal > TimeoutSeconds)
            {
                ResetHooks();
                Fail("timeout in phase " + phase);
                Finish();
                return;
            }

            try
            {
                switch (phase)
                {
                    case Phase.Setup: StepSetupLive(); break;
                    case Phase.WaitMaterialized: StepWaitMaterialized(); break;
                    case Phase.MenuAndInterrupt: StepMenuAndInterrupt(); break;
                    case Phase.WaitAndInterrupt: StepWaitAndInterrupt(); break;
                    case Phase.WaitInterruptSettled: StepWaitInterruptSettled(); break;
                    case Phase.FirstTouchStart: StepFirstTouchStart(); break;
                    case Phase.FirstTouchWait: StepFirstTouchWait(); break;
                    case Phase.SecondTouchStart: StepSecondTouchStart(); break;
                    case Phase.SecondTouchWait: StepSecondTouchWait(); break;
                    case Phase.ThirdTouchStart: StepThirdTouchStart(); break;
                    case Phase.ThirdTouchWait: StepThirdTouchWait(); break;
                    case Phase.CapsAndHistory: StepCapsAndHistory(); break;
                    case Phase.SaveStage1: StepSaveStage1(); break;
                }
            }
            catch (Exception ex)
            {
                ResetHooks();
                Fail("exception in " + phase + ": " + ex.GetType().Name + ": " + ex.Message);
                Finish();
            }
        }

        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void StepSetupLive()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null || map.mapPawns == null || map.listerThings == null)
            {
                return;
            }

            EnsureDecaySettingsZero();

            IntVec3 found;
            if (CellFinder.TryFindRandomCellNear(map.Center, map, 35, c => IsClearArea(c, map), out found))
            {
                origin = found;
            }
            else
            {
                origin = map.Center;
            }

            for (int dx = -2; dx <= 2; dx++)
            {
                for (int dz = -2; dz <= 2; dz++)
                {
                    ClearItemsAt(origin + new IntVec3(dx, 0, dz));
                }
            }

            ThingDef standDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.DisplayStandDefName);
            ThingDef blocksMarble = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            stand = GenSpawn.Spawn(
                ThingMaker.MakeThing(standDef, blocksMarble),
                origin,
                map,
                Rot4.South) as Building_AsfrDisplayStand;
            if (stand != null)
            {
                stand.SetFaction(Faction.OfPlayer);
            }

            List<Pawn> adults = map.mapPawns.FreeColonistsSpawned.Where(IsHealthyAdult).ToList();
            while (adults.Count < 5)
            {
                IntVec3 c = CellFinder.StandableCellNear(origin + new IntVec3(3, 0, 3), map, 8f);
                if (!c.IsValid)
                {
                    break;
                }

                Pawn added = SpawnAdultAt(c);
                if (added == null)
                {
                    break;
                }

                adults.Add(added);
            }

            if (adults.Count < 5)
            {
                Fail("could not obtain 5 healthy adult colonists for M3.2 suite");
                Finish();
                return;
            }

            subject = adults[0];
            actor = adults[1];
            rescuer = adults[2];
            control = adults[3];
            visitor = adults[4];
            subjectId = subject.thingIDNumber;
            actorId = actor.thingIDNumber;
            rescuerId = rescuer.thingIDNumber;
            controlId = control.thingIDNumber;
            visitorId = visitor.thingIDNumber;

            child = SpawnChildAt(CellFinder.StandableCellNear(origin + new IntVec3(-3, 0, -3), map, 6f));
            childId = child != null ? child.thingIDNumber : -1;

            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                StopPawnJob(p);
                DisableAllWork(p);
            }

            Pawn[] testPawns = { subject, actor, rescuer, control, visitor };
            for (int i = 0; i < testPawns.Length; i++)
            {
                ClearAllHediffs(testPawns[i]);
            }

            PlacePawn(actor, origin + new IntVec3(0, 0, 2));
            PlacePawn(rescuer, origin + new IntVec3(2, 0, 0));
            PlacePawn(subject, origin + new IntVec3(-2, 0, 0));
            PlacePawn(control, origin + new IntVec3(0, 0, -2));
            PlacePawn(visitor, origin + new IntVec3(-2, 0, 2));
            if (child != null)
            {
                PlacePawn(child, origin + new IntVec3(2, 0, 2));
            }

            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                PrepareNeeds(p);
            }

            ResearchProjectDef research = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ResearchDefName);
            if (research != null && !research.IsFinished)
            {
                Find.ResearchManager.FinishProject(research, false, null, false);
            }

            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName);
            Thing antidoteStack = ThingMaker.MakeThing(antidoteDef);
            antidoteStack.stackCount = 1;
            GenPlace.TryPlaceThing(antidoteStack, origin + new IntVec3(1, 0, 1), map, ThingPlaceMode.Near);
            antidoteStack.SetForbidden(false, false);

            Check("setup: display stand spawned and 5 adults + 1 child identified",
                stand != null && subject != null && actor != null && rescuer != null
                && control != null && visitor != null && child != null
                && adultEligible(subject) && adultEligible(actor) && adultEligible(rescuer)
                && adultEligible(control) && adultEligible(visitor)
                && !MindExpansionEligibility.IsEligibleAdult(child));

            // Baseline axes for the sealed subject and the untouched control share the same
            // starting point. FirstContact feedback from sealing is overwritten just after
            // materialization, before the statue interaction begins.
            SetAxes(control, BaselineShame, 0f, 0f);
            SetAxes(subject, BaselineShame, 0f, 0f);
            MindExpansionApi.ResetExperienceHistory(control);
            MindExpansionApi.ResetExperienceHistory(subject);
            ClearExperienceMemories(control);
            ClearExperienceMemories(subject);

            bool applied = AsfrApi.Apply(
                subject,
                "MEASFR_Marble",
                1.00f,
                AsfrSolidificationRules.SourceDebugKey,
                true);
            Check("setup: AsfrApi.Apply sealed the subject at 100%", applied);
            stepStartTick = Now();
            phase = Phase.WaitMaterialized;
        }

        private static void StepWaitMaterialized()
        {
            if (Now() - stepStartTick < 6)
            {
                return;
            }

            bool ok = Thing_AsfrLivingStatue.TryGetStatueForPawn(subject, out statue)
                && statue != null
                && statue.Spawned;
            if (!ok)
            {
                if (Now() - stepStartTick > 3000)
                {
                    Fail("materialization of the subject timed out");
                    Finish();
                }

                return;
            }

            Check("subject materialized with exact identity inside statue",
                statue.InnerPawn == subject
                && statue.OriginalPawnId == subjectId
                && !string.IsNullOrEmpty(statue.StatueUid));
            statueUid = statue.StatueUid;

            statue.Position = stand.Position;
            stand.BindDisplayedStatue(statue, "M32Setup");
            Check("materialized statue mounted on the display stand",
                stand.HasDisplayedStatue && stand.DisplayedStatue == statue);

            // Now that sealing's own FirstContact feedback has happened, reset BOTH the subject
            // and its untouched control to the same clean baseline (shame 25, corruption 0,
            // brainwashing 0) and clear all accumulated experience state.
            MindExpansionApi.ResetExperienceHistory(subject);
            MindExpansionApi.ResetExperienceHistory(control);
            SetAxes(subject, BaselineShame, 0f, 0f);
            SetAxes(control, BaselineShame, 0f, 0f);
            ClearExperienceMemories(subject);
            ClearExperienceMemories(control);
            Check("baseline axes reset to 25/0/0 for subject and control",
                Near(GetAxis(subject, MindExpansionAxis.Shame), BaselineShame)
                && Near(GetAxis(subject, MindExpansionAxis.Corruption), 0f)
                && Near(GetAxis(subject, MindExpansionAxis.Brainwashing), 0f)
                && Near(GetAxis(control, MindExpansionAxis.Shame), BaselineShame)
                && Near(GetAxis(control, MindExpansionAxis.Corruption), 0f)
                && Near(GetAxis(control, MindExpansionAxis.Brainwashing), 0f));
            Check("baseline: no Core experience/log/memory carried by subject before interaction",
                MindExpansionApi.GetRecentExperiences(subject).Count == 0
                && CountStatueLogEntries(subject) == 0
                && CountExperienceMemories(subject) == 0);

            stepStartTick = Now();
            phase = Phase.MenuAndInterrupt;
        }

        private static void StepMenuAndInterrupt()
        {
            string touchLabel = MindExpansionText.T("MEASFR_Float_TouchStatue", statue.LabelShort);
            List<FloatMenuOption> statueOptions = statue.GetFloatMenuOptions(actor).ToList();
            FloatMenuOption fromStatue = FindEnabledTouchOption(statueOptions, touchLabel);
            Check("statue GetFloatMenuOptions offers enabled touch option",
                fromStatue != null && fromStatue.action != null);

            List<FloatMenuOption> standOptions = stand.GetFloatMenuOptions(actor).ToList();
            FloatMenuOption fromStand = FindEnabledTouchOption(standOptions, touchLabel);
            Check("display stand GetFloatMenuOptions offers enabled touch option for mounted statue",
                fromStand != null && fromStand.action != null);

            string childReason = JobDriver_TouchLivingStatue.GetUnavailableReason(child, statue);
            Check("ineligible child actor receives a clear unavailable reason",
                !string.IsNullOrEmpty(childReason)
                && childReason == MindExpansionText.T("MEASFR_Touch_ActorNotEligible"));
            List<FloatMenuOption> childOptions = statue.GetFloatMenuOptions(child).ToList();
            FloatMenuOption disabledOption = FindDisabledOptionWithReason(childOptions, childReason);
            Check("ineligible child menu option is disabled and displays the clear reason",
                disabledOption != null && disabledOption.action == null);

            Check("eligible adult actor has no unavailable reason",
                string.IsNullOrEmpty(JobDriver_TouchLivingStatue.GetUnavailableReason(actor, statue)));

            // Reservation check through the real availability helper.
            Job reserveDummy = JobMaker.MakeJob(JobDefOf.Goto, statue.Position);
            bool reserved = visitor.Reserve(statue, reserveDummy, 1, -1, null, false);
            string reservedReason = JobDriver_TouchLivingStatue.GetUnavailableReason(actor, statue);
            Check("reserved statue yields the clear reserved reason",
                reserved && reservedReason == MindExpansionText.T("MEASFR_Touch_Reserved"));
            map.reservationManager.ReleaseAllForTarget(statue);

            int historyBefore = statue.ObjectiveHistory.Count;
            historyBaseline = historyBefore;
            Check("baseline ObjectiveHistory holds the materialization event",
                historyBefore >= 1
                && statue.ObjectiveHistory.Any(e => e.eventKey == "MEASFR_StatueEvt_Materialized")
                && statue.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_Touched") == 0);
            if (fromStatue == null || fromStatue.action == null)
            {
                Fail("no enabled statue-menu touch option to invoke");
                Finish();
                return;
            }

            fromStatue.action();
            Check("statue-menu action generated the MEASFR_TouchLivingStatue job",
                actor.CurJob != null
                && actor.CurJobDef != null
                && actor.CurJobDef.defName == AsfrSolidificationRules.TouchStatueJobDefName);
            Check("touch job uses JobDriver_TouchLivingStatue",
                actor.jobs.curDriver is JobDriver_TouchLivingStatue);
            Check("selecting the option alone records nothing",
                statue.PendingExperience.TotalCount == 0
                && statue.ObjectiveHistory.Count == historyBefore);

            stepStartTick = Now();
            phase = Phase.WaitAndInterrupt;
        }

        private static void StepWaitAndInterrupt()
        {
            int elapsed = Now() - stepStartTick;
            if (elapsed < 3)
            {
                return;
            }

            if (actor.CurJobDef == null
                || actor.CurJobDef.defName != AsfrSolidificationRules.TouchStatueJobDefName)
            {
                Fail("touch job ended before the planned interruption at elapsed=" + elapsed
                    + " curJob=" + (actor.CurJobDef != null ? actor.CurJobDef.defName : "null"));
                Finish();
                return;
            }

            if (elapsed < 20)
            {
                return;
            }

            Check("mid-progress touch has not yet been accounted",
                statue.PendingExperience.TotalCount == 0
                && statue.ObjectiveHistory.Count == historyBaseline
                && !statue.ObjectiveHistory.Any(e => e.eventKey == "MEASFR_StatueEvt_Touched"));

            actor.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            stepStartTick = Now();
            phase = Phase.WaitInterruptSettled;
        }

        private static void StepWaitInterruptSettled()
        {
            if (Now() - stepStartTick < 5)
            {
                return;
            }

            Check("interrupted touch wrote no ObjectiveHistory entry and no pending summary",
                statue.ObjectiveHistory.Count == historyBaseline
                && statue.PendingExperience.TotalCount == 0
                && statue.PendingExperience.buckets.Count == 0
                && !statue.ObjectiveHistory.Any(e => e.eventKey == "MEASFR_StatueEvt_Touched"));
            Check("interrupted actor left the touch job",
                actor.CurJobDef == null
                || actor.CurJobDef.defName != AsfrSolidificationRules.TouchStatueJobDefName);

            phase = Phase.FirstTouchStart;
        }

        private static void StepFirstTouchStart()
        {
            string touchLabel = MindExpansionText.T("MEASFR_Float_TouchStatue", statue.LabelShort);
            List<FloatMenuOption> standOptions = stand.GetFloatMenuOptions(actor).ToList();
            FloatMenuOption option = FindEnabledTouchOption(standOptions, touchLabel);
            if (option == null || option.action == null)
            {
                Fail("stand-menu touch option not available for first real touch");
                Finish();
                return;
            }

            option.action();
            if (actor.CurJobDef == null
                || actor.CurJobDef.defName != AsfrSolidificationRules.TouchStatueJobDefName)
            {
                Fail("stand-menu action did not start the touch job");
                Finish();
                return;
            }

            stepStartTick = Now();
            phase = Phase.FirstTouchWait;
        }

        private static void StepFirstTouchWait()
        {
            bool running = actor.CurJobDef != null
                && actor.CurJobDef.defName == AsfrSolidificationRules.TouchStatueJobDefName;
            if (running)
            {
                if (Now() - stepStartTick > 3000)
                {
                    Fail("first real touch job timed out");
                    Finish();
                }

                return;
            }

            AsfrStatuePendingExperienceSummary pending = statue.PendingExperience;
            AsfrStatuePendingActorBucket bucket = pending.FindBucket(
                AsfrStatueInteractionKind.Touch,
                actorId);
            Check("completed touch writes exactly one pending summary bucket",
                pending.TotalCount == 1
                && pending.buckets.Count == 1
                && bucket != null
                && bucket.count == 1
                && bucket.actorThingId == actorId
                && bucket.actorNameSnapshot == actor.LabelShort
                && Near(pending.totalIntensity, AsfrStatuePendingExperienceSummary.TouchBaseIntensity));
            Check("completed touch writes exactly one objective event MEASFR_StatueEvt_Touched",
                statue.ObjectiveHistory.Count == historyBaseline + 1
                && statue.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_Touched") == 1
                && statue.ObjectiveHistory[statue.ObjectiveHistory.Count - 1].eventKey == "MEASFR_StatueEvt_Touched");
            afterFirstTouch = pending.totalIntensity;
            stepStartTick = Now();
            phase = Phase.SecondTouchStart;
        }

        private static void StepSecondTouchStart()
        {
            string touchLabel = MindExpansionText.T("MEASFR_Float_TouchStatue", statue.LabelShort);
            List<FloatMenuOption> options = statue.GetFloatMenuOptions(actor).ToList();
            FloatMenuOption option = FindEnabledTouchOption(options, touchLabel);
            if (option == null || option.action == null)
            {
                Fail("statue-menu touch option not available for second real touch");
                Finish();
                return;
            }

            option.action();
            if (actor.CurJobDef == null
                || actor.CurJobDef.defName != AsfrSolidificationRules.TouchStatueJobDefName)
            {
                Fail("second touch job did not start");
                Finish();
                return;
            }

            stepStartTick = Now();
            phase = Phase.SecondTouchWait;
        }

        private static void StepSecondTouchWait()
        {
            bool running = actor.CurJobDef != null
                && actor.CurJobDef.defName == AsfrSolidificationRules.TouchStatueJobDefName;
            if (running)
            {
                if (Now() - stepStartTick > 3000)
                {
                    Fail("second real touch job timed out");
                    Finish();
                }

                return;
            }

            AsfrStatuePendingExperienceSummary pending = statue.PendingExperience;
            AsfrStatuePendingActorBucket bucket = pending.FindBucket(
                AsfrStatueInteractionKind.Touch,
                actorId);
            afterSecondTouch = pending.totalIntensity;
            float delta = afterSecondTouch - afterFirstTouch;
            Check("second same-actor touch merged into the single bucket with reduced weight",
                pending.TotalCount == 2
                && pending.buckets.Count == 1
                && bucket != null
                && bucket.count == 2
                && delta > 0.01f
                && delta < AsfrStatuePendingExperienceSummary.TouchBaseIntensity - 0.01f);
            Check("second completed touch appended one more objective event",
                statue.ObjectiveHistory.Count == historyBaseline + 2
                && statue.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_Touched") == 2);
            stepStartTick = Now();
            phase = Phase.ThirdTouchStart;
        }

        private static void StepThirdTouchStart()
        {
            string touchLabel = MindExpansionText.T("MEASFR_Float_TouchStatue", statue.LabelShort);
            List<FloatMenuOption> options = stand.GetFloatMenuOptions(actor).ToList();
            FloatMenuOption option = FindEnabledTouchOption(options, touchLabel);
            if (option == null || option.action == null)
            {
                Fail("stand-menu touch option not available for third real touch");
                Finish();
                return;
            }

            option.action();
            if (actor.CurJobDef == null
                || actor.CurJobDef.defName != AsfrSolidificationRules.TouchStatueJobDefName)
            {
                Fail("third touch job did not start");
                Finish();
                return;
            }

            stepStartTick = Now();
            phase = Phase.ThirdTouchWait;
        }

        private static void StepThirdTouchWait()
        {
            bool running = actor.CurJobDef != null
                && actor.CurJobDef.defName == AsfrSolidificationRules.TouchStatueJobDefName;
            if (running)
            {
                if (Now() - stepStartTick > 3000)
                {
                    Fail("third real touch job timed out");
                    Finish();
                }

                return;
            }

            AsfrStatuePendingExperienceSummary pending = statue.PendingExperience;
            AsfrStatuePendingActorBucket bucket = pending.FindBucket(
                AsfrStatueInteractionKind.Touch,
                actorId);
            afterThirdTouch = pending.totalIntensity;
            float secondDelta = afterSecondTouch - afterFirstTouch;
            float thirdDelta = afterThirdTouch - afterSecondTouch;
            Check("third same-actor touch keeps diminishing marginal weight",
                pending.TotalCount == 3
                && pending.buckets.Count == 1
                && bucket != null
                && bucket.count == 3
                && thirdDelta > 0.01f
                && thirdDelta < secondDelta - 0.01f);
            Check("third completed touch appended one more objective event",
                statue.ObjectiveHistory.Count == historyBaseline + 3
                && statue.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_Touched") == 3);

            phase = Phase.CapsAndHistory;
        }

        private static void StepCapsAndHistory()
        {
            // Unit-level cooldown / cap checks on fresh value objects (no live state touched).
            AsfrStatuePendingExperienceSummary unit = new AsfrStatuePendingExperienceSummary();
            bool u1 = unit.Record(AsfrStatueInteractionKind.Touch, 101, "UnitA", false, "loc", 1000);
            float ua1 = unit.totalIntensity;
            bool u2 = unit.Record(AsfrStatueInteractionKind.Touch, 101, "UnitA", false, "loc", 1100);
            float ua2 = unit.totalIntensity - ua1;
            bool u3 = unit.Record(AsfrStatueInteractionKind.Touch, 101, "UnitA", false, "loc", 1100 + 6001);
            float ua3 = unit.totalIntensity - ua1 - ua2;
            Check("unit: same actor+kind inside cooldown merges with diminishing increments",
                u1 && u2 && ua2 > 0f && ua2 < ua1 - 0.01f);
            Check("unit: outside cooldown the full base weight is restored",
                u3 && ua3 > ua2 && Near(ua3, AsfrStatuePendingExperienceSummary.TouchBaseIntensity));

            AsfrStatuePendingExperienceSummary capped = new AsfrStatuePendingExperienceSummary();
            int accepted = 0;
            int refused = 0;
            for (int i = 0; i < 120; i++)
            {
                if (capped.Record(AsfrStatueInteractionKind.PublicDisplay, 202, "UnitB", true, "loc", 5000))
                {
                    accepted++;
                }
                else
                {
                    refused++;
                }
            }

            Check("unit: overall event cap refuses further records",
                accepted == AsfrStatuePendingExperienceSummary.MaxTotalCount
                && refused > 0
                && capped.totalCount == AsfrStatuePendingExperienceSummary.MaxTotalCount
                && capped.totalIntensity <= AsfrStatuePendingExperienceSummary.MaxTotalIntensity + Eps
                && capped.totalIntensity > AsfrStatuePendingExperienceSummary.PublicDisplayBaseIntensity);

            AsfrStatuePendingExperienceSummary manyActors = new AsfrStatuePendingExperienceSummary();
            for (int i = 0; i < 40; i++)
            {
                manyActors.Record(AsfrStatueInteractionKind.Admire, 5000 + i, "Unit" + i, false, "loc", 2000);
            }

            Check("unit: bucket table remains bounded at MaxBuckets",
                manyActors.buckets.Count == AsfrStatuePendingExperienceSummary.MaxBuckets);

            // Now live-state checks: high-frequency same-actor touches keep ObjectiveHistory at
            // its 24-entry cap while the independent pending summary keeps accumulating.
            int now = AsfrSolidificationRules.CurrentTick;
            string loc = "M32Caps";
            for (int i = 0; i < 28; i++)
            {
                statue.RecordObjectiveEvent("MEASFR_StatueEvt_Touched", actor.LabelShort, loc);
                statue.RecordPendingInteraction(AsfrStatueInteractionKind.Touch, actor, true, loc);
            }

            AsfrStatuePendingExperienceSummary p = statue.PendingExperience;
            AsfrStatuePendingActorBucket touchBucket = p.FindBucket(AsfrStatueInteractionKind.Touch, actorId);
            Check("ObjectiveHistory stays capped at 24 after 31 real/recorded touches",
                statue.ObjectiveHistory.Count == Thing_AsfrLivingStatue.MaxHistoryEntries
                && statue.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_Touched") == 24);
            Check("pending summary does not share the 24-entry ObjectiveHistory cap",
                p.TotalCount == 31
                && touchBucket != null
                && touchBucket.count == 31
                && p.totalIntensity > 1.4f
                && p.totalIntensity < 1.6f);
            Check("ObjectiveHistory trimming leaves pending summary totals untouched",
                p.TotalCount == 31 && p.buckets.Count == 1);

            // High-frequency public display buckets from two observers drive the combined
            // intensity to its overall cap.
            statue.RecordPendingInteraction(AsfrStatueInteractionKind.PublicDisplay, visitor, true, loc);
            statue.RecordPendingInteraction(AsfrStatueInteractionKind.PublicDisplay, actor, true, loc);
            Check("public display records are kept in their own category buckets",
                p.FindBucket(AsfrStatueInteractionKind.PublicDisplay, visitorId) != null
                && p.FindBucket(AsfrStatueInteractionKind.PublicDisplay, actorId) != null
                && p.TotalCount == 33
                && p.HasPublicContext
                && Near(p.totalIntensity, AsfrStatuePendingExperienceSummary.MaxTotalIntensity));

            int guard = 0;
            while (p.TotalCount < AsfrStatuePendingExperienceSummary.MaxTotalCount && guard < 200)
            {
                statue.RecordPendingInteraction(AsfrStatueInteractionKind.PublicDisplay, visitor, true, loc);
                guard++;
            }

            int countAtCap = p.TotalCount;
            float intensityAtCap = p.totalIntensity;
            bool extraAccepted = statue.RecordPendingInteraction(
                AsfrStatueInteractionKind.PublicDisplay,
                visitor,
                true,
                loc);
            Check("live overall count+intensity caps stop further growth",
                countAtCap == AsfrStatuePendingExperienceSummary.MaxTotalCount
                && !extraAccepted
                && p.TotalCount == countAtCap
                && Near(p.totalIntensity, intensityAtCap)
                && Near(p.totalIntensity, AsfrStatuePendingExperienceSummary.MaxTotalIntensity)
                && p.buckets.Count <= AsfrStatuePendingExperienceSummary.MaxBuckets);
            Check("pending summary types store no Pawn/Thing references (no deep copied Pawn)",
                SummaryTypesHaveNoPawnFields());
            Check("pending summary buckets carry only ThingID + name snapshot for the actor",
                touchBucket.actorThingId == actorId
                && touchBucket.actorNameSnapshot == actor.LabelShort
                && p.FindBucket(AsfrStatueInteractionKind.PublicDisplay, visitorId).actorThingId == visitorId);

            expectedTotalCount = p.TotalCount;
            expectedTotalIntensity = p.totalIntensity;
            expectedBucketCount = p.buckets.Count;
            expectedTouchCount = touchBucket.count;
            expectedPublicCount = p.publicCount;
            expectedTouchPublic = touchBucket.isPublicLocation;

            Check("31 same-actor touches merge to 31 without an extra bucket; 17 public display events hit the overall cap ("
                + expectedTotalCount + "/" + expectedTotalIntensity.ToString("0.00", CultureInfo.InvariantCulture) + ")",
                expectedTotalCount == AsfrStatuePendingExperienceSummary.MaxTotalCount);

            phase = Phase.SaveStage1;
        }

        private static void StepSaveStage1()
        {
            string marker = string.Join("|", new[]
            {
                "1",
                subjectId.ToString(CultureInfo.InvariantCulture),
                actorId.ToString(CultureInfo.InvariantCulture),
                rescuerId.ToString(CultureInfo.InvariantCulture),
                controlId.ToString(CultureInfo.InvariantCulture),
                visitorId.ToString(CultureInfo.InvariantCulture),
                statueUid,
                expectedTotalCount.ToString(CultureInfo.InvariantCulture),
                expectedTotalIntensity.ToString("R", CultureInfo.InvariantCulture),
                expectedBucketCount.ToString(CultureInfo.InvariantCulture),
                expectedTouchCount.ToString(CultureInfo.InvariantCulture),
                expectedPublicCount.ToString(CultureInfo.InvariantCulture),
                expectedTouchPublic ? "1" : "0"
            });

            GameDataSaveLoader.SaveGame(SaveName);
            File.WriteAllText(MarkerPath, marker);
            Check("stage 1 save written: " + SaveName + ".rws + marker",
                File.Exists(SavePath) && File.Exists(MarkerPath));
            Finish();
        }

        private static void Finish()
        {
            if (finished)
            {
                return;
            }

            finished = true;
            Active = false;
            phase = Phase.Done;
            Info("SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0)
            {
                Log.Message(Prefix + "RESULT=PASS");
            }
            else
            {
                Log.Error(Prefix + "RESULT=FAIL");
            }

            RestoreDecaySettings();
            SmokeRunner.EndM32();
        }

        // ==================== RELOAD RUNS ====================

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadFinished = false;
            reloadStartReal = Time.realtimeSinceStartup;
            reloadPass = 0;
            reloadFail = 0;
            reloadPhaseStartTick = Now();
            ResetHooks();
            EnsureDecaySettingsZero();

            try
            {
                string[] p = File.ReadAllText(MarkerPath).Trim().Split('|');
                reloadStage = int.Parse(p[0], CultureInfo.InvariantCulture);
                rSubjectId = int.Parse(p[1], CultureInfo.InvariantCulture);
                rActorId = int.Parse(p[2], CultureInfo.InvariantCulture);
                rRescuerId = int.Parse(p[3], CultureInfo.InvariantCulture);
                rControlId = int.Parse(p[4], CultureInfo.InvariantCulture);
                rVisitorId = int.Parse(p[5], CultureInfo.InvariantCulture);
                rUid = p[6];
                if (reloadStage == 1)
                {
                    rExpectedTotalCount = int.Parse(p[7], CultureInfo.InvariantCulture);
                    rExpectedTotalIntensity = float.Parse(p[8], CultureInfo.InvariantCulture);
                    rExpectedBucketCount = int.Parse(p[9], CultureInfo.InvariantCulture);
                    rExpectedTouchCount = int.Parse(p[10], CultureInfo.InvariantCulture);
                    rExpectedPublicCount = int.Parse(p[11], CultureInfo.InvariantCulture);
                    rExpectedTouchPublic = p[12] == "1";
                }
                else
                {
                    rExpectedFeedbackCount = int.Parse(p[7], CultureInfo.InvariantCulture);
                    rExpectedShame = float.Parse(p[8], CultureInfo.InvariantCulture);
                    rExpectedCorruption = float.Parse(p[9], CultureInfo.InvariantCulture);
                    rExpectedBrainwashing = float.Parse(p[10], CultureInfo.InvariantCulture);
                    rExpectedControlShame = float.Parse(p[11], CultureInfo.InvariantCulture);
                    rExpectedControlCorruption = float.Parse(p[12], CultureInfo.InvariantCulture);
                    rExpectedControlBrainwashing = float.Parse(p[13], CultureInfo.InvariantCulture);
                    rExpectedExperienceCount = int.Parse(p[14], CultureInfo.InvariantCulture);
                    rExpectedLogEntryCount = int.Parse(p[15], CultureInfo.InvariantCulture);
                    rExpectedMemoryCount = int.Parse(p[16], CultureInfo.InvariantCulture);
                }
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL marker parse: " + ex.GetType().Name + ": " + ex.Message);
            }

            reloadPhase = ReloadPhase.WaitSettle;
            InfoReload("loaded " + SaveName + " stage=" + reloadStage + " tick=" + Now());
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !reloadFinished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void TickReload()
        {
            if (!reloadLoaded || reloadFinished)
            {
                return;
            }

            if (Time.realtimeSinceStartup - reloadStartReal > TimeoutSeconds)
            {
                ResetHooks();
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL timeout in phase " + reloadPhase);
                FinishReload();
                return;
            }

            try
            {
                switch (reloadPhase)
                {
                    case ReloadPhase.WaitSettle: StepReloadWaitSettle(); break;
                    case ReloadPhase.R1_VerifySummary: StepR1VerifySummary(); break;
                    case ReloadPhase.R1_RollbackStart: StepR1RollbackStart(); break;
                    case ReloadPhase.R1_RollbackWait: StepR1RollbackWait(); break;
                    case ReloadPhase.R1_UnsealStart: StepR1UnsealStart(); break;
                    case ReloadPhase.R1_UnsealWait: StepR1UnsealWait(); break;
                    case ReloadPhase.R1_VerifySettlement: StepR1VerifySettlement(); break;
                    case ReloadPhase.R1_SaveStage2: StepR1SaveStage2(); break;
                    case ReloadPhase.R2_VerifyLoaded: StepR2VerifyLoaded(); break;
                    case ReloadPhase.R2_Wake: StepR2Wake(); break;
                    case ReloadPhase.R2_WakeWait: StepR2WakeWait(); break;
                    case ReloadPhase.R2_VerifyFeedback: StepR2VerifyFeedback(); break;
                    case ReloadPhase.R2_WaitFinish: StepR2WaitFinish(); break;
                    case ReloadPhase.R2_VerifyFinishRecovery: StepR2VerifyFinishRecovery(); break;
                    case ReloadPhase.R2_BehaviorSetup: StepR2BehaviorSetup(); break;
                    case ReloadPhase.R2_BehaviorCheck: StepR2BehaviorCheck(); break;
                }
            }
            catch (Exception ex)
            {
                ResetHooks();
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL exception in " + reloadPhase + ": "
                    + ex.GetType().Name + ": " + ex.Message);
                FinishReload();
            }
        }

        private static void StepReloadWaitSettle()
        {
            if (Now() - reloadPhaseStartTick < 30)
            {
                return;
            }

            reloadPhase = reloadStage == 1
                ? ReloadPhase.R1_VerifySummary
                : ReloadPhase.R2_VerifyLoaded;
        }

        private static Pawn FindSpawnedPawn(Map m, int id)
        {
            if (m == null || m.mapPawns == null)
            {
                return null;
            }

            IReadOnlyList<Pawn> all = m.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < all.Count; i++)
            {
                Pawn p = all[i];
                if (p != null && p.thingIDNumber == id)
                {
                    return p;
                }
            }

            return null;
        }

        // -------- first reload: pending summary survives cold reload --------

        private static void StepR1VerifySummary()
        {
            rMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (rMap == null)
            {
                CheckReload("reload map available", false);
                FinishReload();
                return;
            }

            rActor = FindSpawnedPawn(rMap, rActorId);
            rRescuer = FindSpawnedPawn(rMap, rRescuerId);
            rControl = FindSpawnedPawn(rMap, rControlId);
            rVisitor = FindSpawnedPawn(rMap, rVisitorId);

            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(rMap);
            rStatue = statues.FirstOrDefault(s => s != null && s.OriginalPawnId == rSubjectId);
            rSubject = rStatue != null && rStatue.HasInnerPawn ? rStatue.InnerPawn : null;

            CheckReload("cold reload: exactly one statue for the subject survived with preserved UID",
                rStatue != null && rStatue.Spawned && rStatue.StatueUid == rUid && rSubject != null);
            if (rStatue == null || rSubject == null)
            {
                FinishReload();
                return;
            }

            Building_AsfrDisplayStand s;
            if (Building_AsfrDisplayStand.TryGetStandForStatue(rStatue, out s))
            {
                rStand = s;
            }

            CheckReload("cold reload: subject is still solely owned by the statue (no duplicate spawned copy)",
                rSubject.thingIDNumber == rSubjectId
                && !rSubject.Spawned
                && rSubject.ParentHolder == rStatue
                && rStatue.InnerPawn == rSubject
                && FindSpawnedPawn(rMap, rSubjectId) == null
                && !Find.WorldPawns.Contains(rSubject)
                && IsPawnInStatue(rSubject, rStatue));
            CheckReload("cold reload: display stand binding restored",
                rStand != null && rStand.HasDisplayedStatue && rStand.DisplayedStatue == rStatue);

            AsfrStatuePendingExperienceSummary pending = rStatue.PendingExperience;
            AsfrStatuePendingActorBucket touchBucket = pending.FindBucket(
                AsfrStatueInteractionKind.Touch,
                rActorId);
            CheckReload("cold reload: pending summary fully preserved (count=" + pending.totalCount
                + " intensity=" + pending.totalIntensity.ToString("0.000", CultureInfo.InvariantCulture)
                + " buckets=" + pending.buckets.Count + ")",
                pending.totalCount == rExpectedTotalCount
                && Near(pending.totalIntensity, rExpectedTotalIntensity)
                && pending.buckets.Count == rExpectedBucketCount
                && pending.publicCount == rExpectedPublicCount
                && touchBucket != null
                && touchBucket.count == rExpectedTouchCount
                && touchBucket.isPublicLocation == rExpectedTouchPublic);
            CheckReload("cold reload: actor identity keeps only ThingID + name snapshot (no Pawn copy)",
                rActor != null
                && touchBucket.actorThingId == rActorId
                && touchBucket.actorNameSnapshot == rActor.LabelShort
                && SummaryTypesHaveNoPawnFields());
            CheckReload("cold reload: ObjectiveHistory still capped at 24 and independent",
                rStatue.ObjectiveHistory.Count == Thing_AsfrLivingStatue.MaxHistoryEntries
                && rStatue.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_Touched") == 24);

            rSocial = rSubject.GetComp<Comp_AsfrSocialExperience>();
            rCore = rSubject.GetComp<Comp_MindExpansion>();
            CheckReload("cold reload: no settlement happened before unseal (axes baseline, no experience/log/memory)",
                Near(GetAxis(rSubject, MindExpansionAxis.Shame), BaselineShame)
                && Near(GetAxis(rSubject, MindExpansionAxis.Corruption), 0f)
                && Near(GetAxis(rSubject, MindExpansionAxis.Brainwashing), 0f)
                && MindExpansionApi.GetRecentExperiences(rSubject).Count == 0
                && CountStatueLogEntries(rSubject) == 0
                && CountExperienceMemories(rSubject) == 0
                && rSocial != null
                && rSocial.SettledStatueKeyCount == 0
                && !rSocial.PendingStatueFeedback
                && rSocial.StatueFeedbackShownCount == 0);
            CheckReload("cold reload: control still at the same untouched baseline",
                rControl != null
                && Near(GetAxis(rControl, MindExpansionAxis.Shame), BaselineShame)
                && Near(GetAxis(rControl, MindExpansionAxis.Corruption), 0f)
                && Near(GetAxis(rControl, MindExpansionAxis.Brainwashing), 0f)
                && MindExpansionApi.GetRecentExperiences(rControl).Count == 0);

            // Normalize our own pawns before the unseal job.
            StopPawnJob(rActor);
            StopPawnJob(rRescuer);
            StopPawnJob(rVisitor);
            StopPawnJob(rControl);
            PrepareNeeds(rActor);
            PrepareNeeds(rRescuer);
            PrepareNeeds(rControl);

            reloadPhase = ReloadPhase.R1_RollbackStart;
        }

        private static void StepR1RollbackStart()
        {
            Thing antidote;
            if (!TryFindAntidote(rMap, out antidote))
            {
                CheckReload("rollback: antidote available after reload", false);
                FinishReload();
                return;
            }

            antidote.SetForbidden(false, false);
            rAntidoteCountBefore = CountAntidotes(rMap);
            SetSuccessMessageCount(0);
            SetRecoveryGate(delegate(Pawn p) { return false; });

            StopPawnJob(rRescuer);
            Job job = JobDriver_UnsealStatue.CreateJob(rStatue, antidote);
            bool took = job != null && rRescuer.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            CheckReload("rollback: unseal job created and taken with RecoveryGateHook=false", took);
            rSawUnsealJob = false;
            stepStartTick = Now();
            reloadPhase = ReloadPhase.R1_RollbackWait;
        }

        private static void StepR1RollbackWait()
        {
            bool onUnseal = rRescuer.CurJobDef != null
                && rRescuer.CurJobDef.defName == AsfrSolidificationRules.UnsealStatueJobDefName;
            if (onUnseal)
            {
                rSawUnsealJob = true;
            }

            int elapsed = Now() - stepStartTick;
            if (onUnseal || (!rSawUnsealJob && elapsed < 120))
            {
                if (elapsed > StepTimeoutTicks)
                {
                    CheckReload("rollback: unseal job did not time out", false);
                    FinishReload();
                }

                return;
            }

            ResetRecoveryGate();
            DropCarriedAntidote(rRescuer);

            CheckReload("rollback: BeginAntidoteRecovery failure left statue + InnerPawn + stand binding intact",
                rStatue != null && !rStatue.Destroyed && rStatue.Spawned
                && rStatue.InnerPawn == rSubject
                && rSubject.ParentHolder == rStatue
                && !rSubject.Spawned
                && rStand != null && rStand.DisplayedStatue == rStatue);
            CheckReload("rollback: no settlement happened (zero Core axis / experience / log / memory change)",
                Near(GetAxis(rSubject, MindExpansionAxis.Shame), BaselineShame)
                && Near(GetAxis(rSubject, MindExpansionAxis.Corruption), 0f)
                && Near(GetAxis(rSubject, MindExpansionAxis.Brainwashing), 0f)
                && MindExpansionApi.GetRecentExperiences(rSubject).Count == 0
                && CountStatueLogEntries(rSubject) == 0
                && CountExperienceMemories(rSubject) == 0
                && rSocial.SettledStatueKeyCount == 0
                && !rSocial.PendingStatueFeedback
                && rSocial.StatueFeedbackShownCount == 0);
            AsfrStatuePendingExperienceSummary pending = rStatue.PendingExperience;
            AsfrStatuePendingActorBucket touchBucket = pending.FindBucket(
                AsfrStatueInteractionKind.Touch,
                rActorId);
            CheckReload("rollback: pending summary kept fully (not cleared, not double counted)",
                pending.totalCount == rExpectedTotalCount
                && Near(pending.totalIntensity, rExpectedTotalIntensity)
                && pending.buckets.Count == rExpectedBucketCount
                && touchBucket != null && touchBucket.count == rExpectedTouchCount
                && pending.publicCount == rExpectedPublicCount);
            CheckReload("rollback: antidote count unchanged and zero success messages",
                CountAntidotes(rMap) == rAntidoteCountBefore
                && GetSuccessMessageCount() == 0);

            reloadPhase = ReloadPhase.R1_UnsealStart;
        }

        private static void StepR1UnsealStart()
        {
            Thing antidote;
            if (!TryFindAntidote(rMap, out antidote))
            {
                CheckReload("success: antidote available for real unseal", false);
                FinishReload();
                return;
            }

            antidote.SetForbidden(false, false);
            StopPawnJob(rRescuer);

            // Keep the released subject unconscious BEFORE the real unseal so the one-shot
            // first-lucid feedback stays queued across save/cold reload.
            HediffDef anesthetic = DefDatabase<HediffDef>.GetNamedSilentFail("Anesthetic");
            if (anesthetic != null && rSubject.health != null)
            {
                rSubject.health.AddHediff(anesthetic, null);
            }

            CheckReload("success: subject is unconscious (CanBeAwake==false) before the unseal transaction",
                rSubject.health != null && rSubject.health.capacities != null
                && !rSubject.health.capacities.CanBeAwake);

            rBeforeShame = GetAxis(rSubject, MindExpansionAxis.Shame);
            rBeforeCorruption = GetAxis(rSubject, MindExpansionAxis.Corruption);
            rBeforeBrainwashing = GetAxis(rSubject, MindExpansionAxis.Brainwashing);
            rBeforeExperienceCount = MindExpansionApi.GetRecentExperiences(rSubject).Count;
            rBeforeLogEntries = CountStatueLogEntries(rSubject);
            rBeforeMemoryCount = CountExperienceMemories(rSubject);
            rBeforeFeedbackShown = rSocial.StatueFeedbackShownCount;
            rSnapshot = rStatue.SnapshotPendingExperience();
            rAntidoteCountBefore = CountAntidotes(rMap);
            SetSuccessMessageCount(0);
            SetRecoveryGate(null);

            Job job = JobDriver_UnsealStatue.CreateJob(rStatue, antidote);
            bool took = job != null && rRescuer.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            CheckReload("success: real unseal job created and taken", took);
            stepStartTick = Now();
            reloadPhase = ReloadPhase.R1_UnsealWait;
        }

        private static void StepR1UnsealWait()
        {
            if (!rStatue.Destroyed)
            {
                if (Now() - stepStartTick > StepTimeoutTicks)
                {
                    CheckReload("success: real unseal job timed out", false);
                    FinishReload();
                }

                return;
            }

            reloadPhase = ReloadPhase.R1_VerifySettlement;
        }

        private static void StepR1VerifySettlement()
        {
            CheckReload("success: statue emptied and destroyed; subject is the exact released Pawn, spawned and recovering",
                rStatue.Destroyed
                && !Thing_AsfrLivingStatue.IsPawnMaterialized(rSubject)
                && rSubject.Spawned && !rSubject.Dead
                && rSubject.thingIDNumber == rSubjectId
                && AsfrApi.IsRecovering(rSubject)
                && !AsfrApi.IsFullySealed(rSubject));
            CheckReload("success: still unconscious right after unseal (feedback not shown yet)",
                rSubject.health != null && rSubject.health.capacities != null
                && !rSubject.health.capacities.CanBeAwake
                && rSocial.PendingStatueFeedback
                && rSocial.StatueFeedbackShownCount == rBeforeFeedbackShown);

            IReadOnlyList<MindExpansionExperienceRecord> exps = MindExpansionApi.GetRecentExperiences(rSubject);
            float afterShame = GetAxis(rSubject, MindExpansionAxis.Shame);
            float afterCorruption = GetAxis(rSubject, MindExpansionAxis.Corruption);
            float afterBrainwashing = GetAxis(rSubject, MindExpansionAxis.Brainwashing);
            float dShame = afterShame - rBeforeShame;
            float dCorr = afterCorruption - rBeforeCorruption;
            float dBrain = afterBrainwashing - rBeforeBrainwashing;

            CheckReload("success: exactly ONE Core experience record submitted (" + exps.Count + ")",
                exps.Count == rBeforeExperienceCount + 1);
            MindExpansionExperienceRecord rec = exps.Count > 0 ? exps[exps.Count - 1] : null;
            bool recOk = rec != null
                && rec.SourceId == "asfr.statue|" + rUid
                && rec.Kind == MindExpansionExperienceKind.PublicExposure
                && !rec.Guided;
            CheckReload("success: Core record is the statue source, public exposure kind, unguided", recOk);
            if (rec != null)
            {
                CheckReload("success: Core three-axis delta equals the single record (shame+, corruption+, brainwashing 0)",
                    Near(rec.ShameDelta, dShame) && Near(rec.CorruptionDelta, dCorr)
                    && Near(rec.BrainwashingDelta, dBrain)
                    && dShame > 1f && dCorr > 0.5f && Near(dBrain, 0f));
            }

            CheckReload("success: Core axes increased from the 25/0/0 baseline ("
                + afterShame.ToString("0.00", CultureInfo.InvariantCulture) + "/"
                + afterCorruption.ToString("0.00", CultureInfo.InvariantCulture) + "/"
                + afterBrainwashing.ToString("0.00", CultureInfo.InvariantCulture) + ")",
                afterShame > BaselineShame + 1f && afterCorruption > 0.5f && Near(afterBrainwashing, 0f));

            Thought_Memory memory = FindExperienceMemory(rSubject);
            CheckReload("success: exactly one short-term Core Thought_Memory granted (ME_Mem_ExposedAftermath)",
                memory != null
                && memory.def.defName == MindExpansionDefNames.MemExposedAftermath
                && CountExperienceMemories(rSubject) == 1
                && rBeforeMemoryCount == 0);

            CheckReload("success: exactly one readable Core experience log entry appended",
                CountStatueLogEntries(rSubject) == rBeforeLogEntries + 1);
            string reasonText = MindExpansionText.T("MEASFR_Reason_StatueTouch");
            string newestLog = rCore != null && rCore.RecentLogs != null && rCore.RecentLogs.Count > 0
                ? rCore.RecentLogs[rCore.RecentLogs.Count - 1]
                : string.Empty;
            CheckReload("success: newest Core log is the statue experience with its reason text",
                newestLog.StartsWith("ME_Log_Experience|", StringComparison.Ordinal)
                && newestLog.Contains(reasonText));

            CheckReload("success: ASFR idempotency key recorded (statueUid|pawnId), first feedback queued",
                rSocial.HasSettledStatueExperience(rUid, rSubjectId)
                && rSocial.SettledStatueKeyCount == 1
                && rSocial.SettledStatueKeys[0] == rUid + "|" + rSubjectId
                && rSocial.PendingStatueFeedback);

            AsfrSocialImpression rescuerImp = rSocial.GetActiveImpressionFor(rRescuer);
            AsfrSocialImpression actorImp = rSocial.GetActiveImpressionFor(rActor);
            CheckReload("success: ASFR social impressions updated for rescuer and primary contact actor",
                rescuerImp != null && rescuerImp.attitude == AsfrSocialAttitude.Reassured
                && rescuerImp.chitchatWeightFactor > 1.5f
                && actorImp != null);

            // ---- idempotent repeat submit #1: same ASFR handoff again -> skipped ----
            int beforeRepeatExp = exps.Count;
            bool repeated = rSocial.ReceiveStatuePendingExperience(rUid, rSubjectId, rSnapshot, rRescuer);
            CheckReload("idempotency: repeated ASFR handoff with the same key is skipped",
                !repeated
                && MindExpansionApi.GetRecentExperiences(rSubject).Count == beforeRepeatExp
                && Near(GetAxis(rSubject, MindExpansionAxis.Shame), afterShame)
                && Near(GetAxis(rSubject, MindExpansionAxis.Corruption), afterCorruption)
                && Near(GetAxis(rSubject, MindExpansionAxis.Brainwashing), afterBrainwashing)
                && CountStatueLogEntries(rSubject) == rBeforeLogEntries + 1
                && CountExperienceMemories(rSubject) == 1
                && rSocial.StatueFeedbackShownCount == rBeforeFeedbackShown
                && rSocial.SettledStatueKeyCount == 1);

            // ---- idempotent repeat submit #2: Core's own deterministic DedupeKey also skips ----
            MindExpansionExperienceRequest duplicateRequest = new MindExpansionExperienceRequest
            {
                SourceId = "asfr.statue|" + rUid,
                ExperienceKind = MindExpansionExperienceKind.PublicExposure,
                Intensity = rSnapshot.GetSettlementIntensity(),
                IsPublicOrWitnessed = rSnapshot.HasPublicContext,
                WitnessPawn = rActor,
                PartnerOrGuidePawn = rRescuer,
                HasCognitiveGuidanceEvidence = false,
                DedupeKey = "asfr.statue|" + rUid + "|" + rSubjectId,
                ReasonKey = "MEASFR_Reason_StatueTouch"
            };
            MindExpansionExperienceResult dupResult = MindExpansionApi.RecordExperience(rSubject, duplicateRequest);
            CheckReload("idempotency: Core RecordExperience with the same DedupeKey returns DuplicateSkipped with zero delta",
                dupResult.DuplicateSkipped && !dupResult.Applied
                && Near(GetAxis(rSubject, MindExpansionAxis.Shame), afterShame)
                && Near(GetAxis(rSubject, MindExpansionAxis.Corruption), afterCorruption)
                && Near(GetAxis(rSubject, MindExpansionAxis.Brainwashing), afterBrainwashing)
                && MindExpansionApi.GetRecentExperiences(rSubject).Count == beforeRepeatExp
                && CountStatueLogEntries(rSubject) == rBeforeLogEntries + 1);

            CheckReload("success: exactly one antidote consumed and one success message emitted",
                CountAntidotes(rMap) == rAntidoteCountBefore - 1
                && GetSuccessMessageCount() == 1);

            reloadPhase = ReloadPhase.R1_SaveStage2;
        }

        private static void StepR1SaveStage2()
        {
            float shame = GetAxis(rSubject, MindExpansionAxis.Shame);
            float corruption = GetAxis(rSubject, MindExpansionAxis.Corruption);
            float brain = GetAxis(rSubject, MindExpansionAxis.Brainwashing);
            float cShame = rControl != null ? GetAxis(rControl, MindExpansionAxis.Shame) : 0f;
            float cCorr = rControl != null ? GetAxis(rControl, MindExpansionAxis.Corruption) : 0f;
            float cBrain = rControl != null ? GetAxis(rControl, MindExpansionAxis.Brainwashing) : 0f;

            string marker = string.Join("|", new[]
            {
                "2",
                rSubjectId.ToString(CultureInfo.InvariantCulture),
                rActorId.ToString(CultureInfo.InvariantCulture),
                rRescuerId.ToString(CultureInfo.InvariantCulture),
                rControlId.ToString(CultureInfo.InvariantCulture),
                rVisitorId.ToString(CultureInfo.InvariantCulture),
                rUid,
                rSnapshot.totalCount.ToString(CultureInfo.InvariantCulture),
                shame.ToString("R", CultureInfo.InvariantCulture),
                corruption.ToString("R", CultureInfo.InvariantCulture),
                brain.ToString("R", CultureInfo.InvariantCulture),
                cShame.ToString("R", CultureInfo.InvariantCulture),
                cCorr.ToString("R", CultureInfo.InvariantCulture),
                cBrain.ToString("R", CultureInfo.InvariantCulture),
                MindExpansionApi.GetRecentExperiences(rSubject).Count.ToString(CultureInfo.InvariantCulture),
                CountStatueLogEntries(rSubject).ToString(CultureInfo.InvariantCulture),
                CountExperienceMemories(rSubject).ToString(CultureInfo.InvariantCulture)
            });

            GameDataSaveLoader.SaveGame(SaveName);
            File.WriteAllText(MarkerPath, marker);
            CheckReload("stage 2 save written while subject is still unconscious (pending feedback persisted)",
                File.Exists(SavePath) && File.Exists(MarkerPath) && rSocial.PendingStatueFeedback);
            FinishReload();
        }

        // -------- second reload: wake feedback once, recovery finish, 7-day behavior --------

        private static void StepR2VerifyLoaded()
        {
            rMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (rMap == null)
            {
                CheckReload("stage2 reload map available", false);
                FinishReload();
                return;
            }

            rSubject = FindSpawnedPawn(rMap, rSubjectId);
            rActor = FindSpawnedPawn(rMap, rActorId);
            rRescuer = FindSpawnedPawn(rMap, rRescuerId);
            rControl = FindSpawnedPawn(rMap, rControlId);
            if (rSubject == null || rControl == null)
            {
                CheckReload("stage2 reload: subject and control survived", false);
                FinishReload();
                return;
            }

            rSocial = rSubject.GetComp<Comp_AsfrSocialExperience>();
            rCore = rSubject.GetComp<Comp_MindExpansion>();

            CheckReload("stage2 reload: zero living statues remain in the scene",
                Thing_AsfrLivingStatue.GetStatuesOnMap(rMap).Count == 0
                && !Thing_AsfrLivingStatue.IsPawnMaterialized(rSubject));
            CheckReload("stage2 reload: subject is still recovering and still unconscious",
                AsfrApi.IsRecovering(rSubject)
                && rSubject.health != null && rSubject.health.capacities != null
                && !rSubject.health.capacities.CanBeAwake);
            CheckReload("stage2 reload: pending first-lucid feedback flag survived, not shown yet",
                rSocial.PendingStatueFeedback
                && rSocial.StatueFeedbackShownCount == 0
                && string.IsNullOrEmpty(rSocial.LastStatueFeedbackText));
            CheckReload("stage2 reload: settled idempotency key survived exactly once",
                rSocial.HasSettledStatueExperience(rUid, rSubjectId)
                && rSocial.SettledStatueKeyCount == 1);

            float shame = GetAxis(rSubject, MindExpansionAxis.Shame);
            float corr = GetAxis(rSubject, MindExpansionAxis.Corruption);
            float brain = GetAxis(rSubject, MindExpansionAxis.Brainwashing);
            CheckReload("stage2 reload: Core axes persisted without recompute ("
                + shame.ToString("0.00", CultureInfo.InvariantCulture) + "/"
                + corr.ToString("0.00", CultureInfo.InvariantCulture) + ")",
                Near(shame, rExpectedShame) && Near(corr, rExpectedCorruption) && Near(brain, rExpectedBrainwashing));
            CheckReload("stage2 reload: exactly one Core experience, one log entry, one short-term memory persisted",
                MindExpansionApi.GetRecentExperiences(rSubject).Count == rExpectedExperienceCount
                && CountStatueLogEntries(rSubject) == rExpectedLogEntryCount
                && CountExperienceMemories(rSubject) == rExpectedMemoryCount);
            CheckReload("stage2 reload: control persisted at the untouched baseline",
                Near(GetAxis(rControl, MindExpansionAxis.Shame), rExpectedControlShame)
                && Near(GetAxis(rControl, MindExpansionAxis.Corruption), rExpectedControlCorruption)
                && Near(GetAxis(rControl, MindExpansionAxis.Brainwashing), rExpectedControlBrainwashing)
                && MindExpansionApi.GetRecentExperiences(rControl).Count == 0);

            StopPawnJob(rSubject);
            StopPawnJob(rControl);
            reloadPhase = ReloadPhase.R2_Wake;
        }

        private static void StepR2Wake()
        {
            List<Hediff> toRemove = new List<Hediff>();
            if (rSubject.health != null && rSubject.health.hediffSet != null)
            {
                foreach (Hediff h in rSubject.health.hediffSet.hediffs)
                {
                    if (h != null && h.def != null && h.def.defName == "Anesthetic")
                    {
                        toRemove.Add(h);
                    }
                }
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                rSubject.health.RemoveHediff(toRemove[i]);
            }

            stepStartTick = Now();
            reloadPhase = ReloadPhase.R2_WakeWait;
        }

        private static void StepR2WakeWait()
        {
            if (rSubject.health == null || rSubject.health.capacities == null)
            {
                return;
            }

            if (!rSubject.health.capacities.CanBeAwake)
            {
                if (Now() - stepStartTick > 600)
                {
                    CheckReload("wake: subject became conscious after anesthesia removal", false);
                    FinishReload();
                }

                return;
            }

            rAwakeTick = Now();
            stepStartTick = Now();
            reloadPhase = ReloadPhase.R2_VerifyFeedback;
        }

        private static void StepR2VerifyFeedback()
        {
            if (Now() - stepStartTick < 3)
            {
                return;
            }

            if (rFeedbackChecked)
            {
                // Give it ample real ticks to prove the one-shot flag is not repeated (120 ticks).
                if (Now() - stepStartTick < 120)
                {
                    return;
                }

                CheckReload("wake: after 120 more ticks feedback is still shown exactly once",
                    rSocial.StatueFeedbackShownCount == 1 && !rSocial.PendingStatueFeedback);

                // Jump to the end of antidote recovery so FinishRecovery runs without a real-time wait.
                int target = Now() + AsfrSolidificationRules.AntidoteRecoveryTicks + 600;
                Find.TickManager.DebugSetTicksGame(target);
                stepStartTick = Now();
                reloadPhase = ReloadPhase.R2_WaitFinish;
                return;
            }

            rFeedbackChecked = true;
            string expectedText = MindExpansionText.T(
                "MEASFR_StatueFeedback_FirstLucid",
                rExpectedFeedbackCount);
            CheckReload("wake: first-lucid subjective feedback shown exactly once after becoming awake",
                rSocial.StatueFeedbackShownCount == 1
                && !rSocial.PendingStatueFeedback
                && rSocial.LastStatueFeedbackText == expectedText
                && rSocial.LastStatueFeedbackTick >= rAwakeTick);
            CheckReload("wake: feedback display did not recompute Core axes or add a second experience/log/memory",
                Near(GetAxis(rSubject, MindExpansionAxis.Shame), rExpectedShame)
                && Near(GetAxis(rSubject, MindExpansionAxis.Corruption), rExpectedCorruption)
                && Near(GetAxis(rSubject, MindExpansionAxis.Brainwashing), rExpectedBrainwashing)
                && MindExpansionApi.GetRecentExperiences(rSubject).Count == rExpectedExperienceCount
                && CountStatueLogEntries(rSubject) == rExpectedLogEntryCount
                && CountExperienceMemories(rSubject) == rExpectedMemoryCount);

            InfoReload("FEEDBACK text=\"" + rSocial.LastStatueFeedbackText + "\" count="
                + rSocial.StatueFeedbackShownCount);
        }

        private static void StepR2WaitFinish()
        {
            Hediff_AsfrSolidification solid;
            bool stillRecovering = AsfrApi.TryGet(rSubject, out solid) && solid.IsRecovering;
            if (stillRecovering)
            {
                if (Now() - stepStartTick > 600)
                {
                    CheckReload("recovery: FinishRecovery ran after the recovery window elapsed", false);
                    FinishReload();
                }

                return;
            }

            reloadPhase = ReloadPhase.R2_VerifyFinishRecovery;
        }

        private static void StepR2VerifyFinishRecovery()
        {
            Hediff_AsfrSolidification solid;
            CheckReload("recovery: solidification hediff removed by FinishRecovery",
                !AsfrApi.TryGet(rSubject, out solid));
            CheckReload("recovery: FinishRecovery did NOT double-charge Core axes, experience, log or memory",
                Near(GetAxis(rSubject, MindExpansionAxis.Shame), rExpectedShame)
                && Near(GetAxis(rSubject, MindExpansionAxis.Corruption), rExpectedCorruption)
                && Near(GetAxis(rSubject, MindExpansionAxis.Brainwashing), rExpectedBrainwashing)
                && MindExpansionApi.GetRecentExperiences(rSubject).Count == rExpectedExperienceCount
                && CountStatueLogEntries(rSubject) == rExpectedLogEntryCount
                && CountExperienceMemories(rSubject) == rExpectedMemoryCount
                && rSocial.PendingStatueFeedback == false
                && rSocial.StatueFeedbackShownCount == 1);
            CheckReload("recovery: no statues remain after recovery finished",
                Thing_AsfrLivingStatue.GetStatuesOnMap(rMap).Count == 0);

            reloadPhase = ReloadPhase.R2_BehaviorSetup;
        }

        private static void StepR2BehaviorSetup()
        {
            // Seven days pass with no statue left in the scene.
            int sevenDays = 7 * AsfrSolidificationRules.TicksPerDay;
            int target = Now() + sevenDays;
            Find.TickManager.DebugSetTicksGame(target);

            // Simulate the natural expiry of the one-day short-term memory thoughts so the
            // observed difference cannot come from the immediate mood thought.
            ExpireExperienceMemories(rSubject);
            ExpireExperienceMemories(rControl);

            // Prepared idle context for both the exposed subject and the untouched control.
            PrepareForBehaviorProbe(rSubject);
            PrepareForBehaviorProbe(rControl);
            PrepareNeeds(rSubject);
            PrepareNeeds(rControl);

            bool subjectIdle = MindExpansionBehaviorRules.IsNormalIdleContext(rSubject);
            bool controlIdle = MindExpansionBehaviorRules.IsNormalIdleContext(rControl);
            CheckReload("7-day: both exposed subject and control are in normal idle context",
                subjectIdle && controlIdle);
            CheckReload("7-day: no statue exists and subject is not materialized",
                Thing_AsfrLivingStatue.GetStatuesOnMap(rMap).Count == 0
                && !Thing_AsfrLivingStatue.IsPawnMaterialized(rSubject));
            CheckReload("7-day: short-term Core memory thoughts have expired; only axes persist",
                CountExperienceMemories(rSubject) == 0
                && CountExperienceMemories(rControl) == 0);
            CheckReload("7-day: exposed subject still carries elevated axes while control stays at baseline",
                Near(GetAxis(rSubject, MindExpansionAxis.Shame), rExpectedShame)
                && Near(GetAxis(rSubject, MindExpansionAxis.Corruption), rExpectedCorruption)
                && Near(GetAxis(rControl, MindExpansionAxis.Shame), rExpectedControlShame)
                && Near(GetAxis(rControl, MindExpansionAxis.Corruption), rExpectedControlCorruption));

            reloadPhase = ReloadPhase.R2_BehaviorCheck;
        }

        private static void StepR2BehaviorCheck()
        {
            float sShame = GetAxis(rSubject, MindExpansionAxis.Shame);
            float sCorr = GetAxis(rSubject, MindExpansionAxis.Corruption);
            float sBrain = GetAxis(rSubject, MindExpansionAxis.Brainwashing);
            float cShame = GetAxis(rControl, MindExpansionAxis.Shame);
            float cCorr = GetAxis(rControl, MindExpansionAxis.Corruption);
            float cBrain = GetAxis(rControl, MindExpansionAxis.Brainwashing);

            float subjectSocial = RealJoyChance(rSubject, "SocialRelax");
            float subjectMed = RealJoyChance(rSubject, "Meditate");
            float controlSocial = RealJoyChance(rControl, "SocialRelax");
            float controlMed = RealJoyChance(rControl, "Meditate");

            // Baseline-normalized contrast on the same pawns: temporarily give both pawns the
            // common 25/0/0 baseline, read vanilla chances, then restore their real axes.
            SetAxes(rSubject, BaselineShame, 0f, 0f);
            SetAxes(rControl, BaselineShame, 0f, 0f);
            float subjectBaseSocial = RealJoyChance(rSubject, "SocialRelax");
            float subjectBaseMed = RealJoyChance(rSubject, "Meditate");
            float controlBaseSocial = RealJoyChance(rControl, "SocialRelax");
            float controlBaseMed = RealJoyChance(rControl, "Meditate");
            SetAxes(rSubject, sShame, sCorr, sBrain);
            SetAxes(rControl, cShame, cCorr, cBrain);

            float socialRatio = subjectBaseSocial > 0.0001f ? subjectSocial / subjectBaseSocial : 0f;
            float medRatio = subjectBaseMed > 0.0001f ? subjectMed / subjectBaseMed : 0f;
            float controlSocialRatio = controlBaseSocial > 0.0001f ? controlSocial / controlBaseSocial : 0f;
            float controlMedRatio = controlBaseMed > 0.0001f ? controlMed / controlBaseMed : 0f;

            InfoReload("BEHAVIOR 7d axes subject=" + F(sShame) + "/" + F(sCorr) + "/" + F(sBrain)
                + " control=" + F(cShame) + "/" + F(cCorr) + "/" + F(cBrain));
            InfoReload("BEHAVIOR 7d real JoyGiver.GetChance SocialRelax subject=" + F(subjectSocial)
                + " base=" + F(subjectBaseSocial) + " ratio=" + F(socialRatio)
                + " control=" + F(controlSocial) + " base=" + F(controlBaseSocial)
                + " ratio=" + F(controlSocialRatio));
            InfoReload("BEHAVIOR 7d real JoyGiver.GetChance Meditate subject=" + F(subjectMed)
                + " base=" + F(subjectBaseMed) + " ratio=" + F(medRatio)
                + " control=" + F(controlMed) + " base=" + F(controlBaseMed)
                + " ratio=" + F(controlMedRatio));

            CheckReload("7-day: real vanilla JoyGiver.GetChance(SocialRelax) is lower for the exposed subject than its own baseline (ratio="
                + F(socialRatio) + " < 1)",
                subjectBaseSocial > 0.0001f && socialRatio < 0.98f);
            CheckReload("7-day: real vanilla JoyGiver.GetChance(Meditate) is higher for the exposed subject than its own baseline (ratio="
                + F(medRatio) + " > 1)",
                subjectBaseMed > 0.0001f && medRatio > 1.02f);
            CheckReload("7-day: untouched control's real vanilla joy chances stay at its baseline (ratio==1)",
                Near(controlSocialRatio, 1f) && Near(controlMedRatio, 1f));
            CheckReload("7-day: the exposed subject differs from the control in real vanilla joy weights (Social "
                + F(subjectSocial) + " vs " + F(controlSocial) + "; Meditate "
                + F(subjectMed) + " vs " + F(controlMed) + ")",
                subjectSocial < controlSocial && subjectMed > controlMed);

            // Also verify Core's behavioral rule factors read the same axes (observable authored rule).
            float subjectSocialFactor = MindExpansionBehaviorRules.GetJoyFactor(
                rSubject.GetComp<Comp_MindExpansion>(), JoyKindDefOf.Social, false);
            float controlSocialFactor = MindExpansionBehaviorRules.GetJoyFactor(
                rControl.GetComp<Comp_MindExpansion>(), JoyKindDefOf.Social, false);
            CheckReload("7-day: Core joy behavior factor is lower for the exposed subject than the control ("
                + F(subjectSocialFactor) + " < " + F(controlSocialFactor) + ")",
                subjectSocialFactor < controlSocialFactor - 0.02f);

            // Real vanilla JobGiver_GetJoy.TryGiveJob allocation sample for the same released
            // pawn: actual post-settlement axes vs the common 25/0/0 baseline. A campfire and a
            // small (roofed, see EnsureJoyFixtures) sculpture are provided so SocialRelax and
            // the meditative givers genuinely compete. 1600 rounds per state (was 400): the
            // strict-inequality allocation check below had a ~6-7% noise-flip rate at 400;
            // quadrupling the sample halves the standard error. Cost is one synchronous
            // burst of 3200 TryGiveJob calls in this tick (each is a GetChance sweep over
            // the joy givers plus one or two giver TryGiveJob calls), i.e. a one-time
            // hitch of the same kind the previous 800 calls already caused; no tick-based
            // timeout is consumed while it runs.
            EnsureJoyFixtures(rSubject);
            LogJoyEnvironmentAndAssertMedGiverAvailable(rSubject);
            int actualSocial;
            int actualMed;
            int actualOther;
            int actualSelected;
            SampleRealJobGiverGetJoy(rSubject, 1600, out actualSocial, out actualMed, out actualOther, out actualSelected);
            SetAxes(rSubject, BaselineShame, 0f, 0f);
            int baseSocial;
            int baseMed;
            int baseOther;
            int baseSelected;
            SampleRealJobGiverGetJoy(rSubject, 1600, out baseSocial, out baseMed, out baseOther, out baseSelected);
            SetAxes(rSubject, sShame, sCorr, sBrain);
            InfoReload("BEHAVIOR 7d real JobGiver_GetJoy.TryGiveJob allocation actual="
                + actualSocial + " social/" + actualMed + " med/" + actualOther + " other/"
                + actualSelected + " selected; baseline="
                + baseSocial + " social/" + baseMed + " med/" + baseOther + " other/"
                + baseSelected + " selected");
            CheckReload("7-day: real JobGiver_GetJoy.TryGiveJob produced real candidate jobs in both states",
                actualSelected > 0 && baseSelected > 0);
            // Selected-count floor scaled with the sample size (300/400 -> 1200/1600,
            // same 75% of rounds) so the larger sample does not dilute the assertion.
            CheckReload("7-day: real vanilla JobGiver_GetJoy.TryGiveJob allocation shifts away from social and toward meditative for the exposed subject vs its own baseline",
                actualSelected >= 1200 && baseSelected >= 1200
                && actualSocial < baseSocial && actualMed > baseMed);

            FinishReload();
        }

        private static void EnsureJoyFixtures(Pawn anchor)
        {
            if (anchor == null || anchor.Map == null)
            {
                return;
            }

            Map m = anchor.Map;
            IntVec3 cell;
            ThingDef campfireDef = DefDatabase<ThingDef>.GetNamedSilentFail("Campfire");
            if (campfireDef != null && TryFindEmptyCellNear(m, anchor.Position, 14f, out cell))
            {
                Thing campfire = ThingMaker.MakeThing(campfireDef, null);
                campfire.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(campfire, cell, m);
                InfoReload("joy fixtures: campfire at " + cell);
            }

            ThingDef artDef = DefDatabase<ThingDef>.GetNamedSilentFail("SculptureSmall");
            ThingDef marble = DefDatabase<ThingDef>.GetNamedSilentFail("BlocksMarble");
            if (artDef != null && marble != null && TryFindEmptyCellNear(m, anchor.Position, 14f, out cell))
            {
                Thing art = ThingMaker.MakeThing(artDef, marble);
                art.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(art, cell, m);

                // Fixture hardening (2026-12-18): JoyGiver_ViewArt only accepts an
                // unroofed sculpture while JoyUtility.EnjoyableOutsideNow(pawn)
                // holds (rain-rate / outdoor-temperature gate); a roofed sculpture
                // is accepted regardless of weather. Without a roof, a rainy or
                // out-of-comfort-temperature sampling moment structurally zeroes
                // every meditative giver in this no-DLC scene (Meditate/Pray need
                // a private room; Skygaze/GoForWalk/ViewArt share the weather
                // gate), which failed the allocation check at 400/0 vs 400/0 on
                // 2026-12-17 even though the GetChance weights were exactly
                // right. Roofing only the sculpture cell decouples ViewArt from
                // the weather without touching any assertion: a single roofed
                // cell forms no room (no enclosing walls), so temperature and
                // room-role behaviour are unchanged, and no later check reads
                // this cell. Only add a roof where none exists so an
                // already-roofed (e.g. mountain) cell is never overwritten.
                if (m.roofGrid != null && !cell.Roofed(m))
                {
                    m.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
                }

                InfoReload("joy fixtures: sculpture at " + cell + " roofed=" + cell.Roofed(m)
                    + " (ViewArt weather-decoupled)");
            }
        }

        /// <summary>
        /// Environment diagnostics plus a precondition assertion for the joy
        /// allocation sample (2026-12-18). Logs the weather gate inputs (weather,
        /// rain rate, outdoor temperature, EnjoyableOutsideNow and its reason)
        /// and, for every joy giver, its GetChance weight and whether its
        /// TryGiveJob actually produces a job for this pawn right now. Then
        /// asserts at least one meditative giver is genuinely available. This is
        /// a precondition, not a skip: if the environment structurally zeroes
        /// every meditative giver (the 2026-12-17 failure mode), the run FAILs
        /// here with the probe table in the log instead of producing a
        /// meaningless 1600/0 vs 1600/0 allocation comparison. Probing is the
        /// same operation the sampler already performs hundreds of times
        /// (giver TryGiveJob constructors; jobs are created, never started, and
        /// nothing is reserved).
        /// </summary>
        private static void LogJoyEnvironmentAndAssertMedGiverAvailable(Pawn p)
        {
            Map m = p != null ? p.Map : null;
            if (m != null)
            {
                System.Text.StringBuilder reason = new System.Text.StringBuilder();
                bool enjoyable = JoyUtility.EnjoyableOutsideNow(p, reason);
                InfoReload("joy environment: weather="
                    + (m.weatherManager != null && m.weatherManager.curWeather != null
                        ? m.weatherManager.curWeather.defName : "(null)")
                    + " rainRate=" + F(m.weatherManager != null ? m.weatherManager.RainRate : -1f)
                    + " outdoorTemp=" + F(m.mapTemperature != null ? m.mapTemperature.OutdoorTemp : -999f)
                    + " enjoyableOutsideNow=" + enjoyable
                    + (reason.Length > 0 ? " reason=" + reason.ToString() : "")
                    + " pawnPos=" + p.Position + " pawnRoofed=" + p.Position.Roofed(m));
            }

            if (p != null && p.needs != null && p.needs.joy != null)
            {
                // Mirror the sampler's per-round joy level so the probe runs under
                // the same conditions as the allocation sample.
                p.needs.joy.CurLevel = 0.2f;
            }

            int medAvailable = 0;
            List<JoyGiverDef> givers = DefDatabase<JoyGiverDef>.AllDefsListForReading;
            for (int i = 0; i < givers.Count; i++)
            {
                JoyGiverDef def = givers[i];
                if (def == null || def.Worker == null || p == null)
                {
                    continue;
                }

                float chance;
                string probe;
                try
                {
                    chance = def.Worker.GetChance(p);
                    Job job = def.Worker.TryGiveJob(p);
                    probe = job != null && job.def != null ? job.def.defName : "(null)";
                    if (job != null && def.joyKind == JoyKindDefOf.Meditative)
                    {
                        medAvailable++;
                    }
                }
                catch (Exception ex)
                {
                    chance = -1f;
                    probe = "EXCEPTION " + ex.GetType().Name;
                }

                InfoReload("joy giver probe: " + def.defName
                    + " kind=" + (def.joyKind != null ? def.joyKind.defName : "(null)")
                    + " getChance=" + F(chance)
                    + " tryGiveJob=" + probe);
            }

            CheckReload("7-day precondition: at least one meditative joy giver can actually produce a job for the subject in this environment (available=" + medAvailable + ")",
                medAvailable >= 1);
        }

        private static bool TryFindEmptyCellNear(Map m, IntVec3 center, float radius, out IntVec3 result)
        {
            result = IntVec3.Invalid;
            int n = GenRadial.NumCellsInRadius(radius);
            for (int i = 1; i < n; i++)
            {
                IntVec3 c = center + GenRadial.RadialPattern[i];
                if (!c.InBounds(m) || c.Fogged(m) || !c.Standable(m) || c.GetEdifice(m) != null)
                {
                    continue;
                }

                bool occupied = false;
                List<Thing> things = m.thingGrid.ThingsListAt(c);
                for (int j = 0; j < things.Count; j++)
                {
                    Thing t = things[j];
                    if (t is Pawn || (t.def != null && t.def.category == ThingCategory.Item))
                    {
                        occupied = true;
                        break;
                    }
                }

                if (!occupied)
                {
                    result = c;
                    return true;
                }
            }

            return false;
        }

        private static void SampleRealJobGiverGetJoy(
            Pawn p,
            int rounds,
            out int social,
            out int meditative,
            out int other,
            out int selected)
        {
            social = 0;
            meditative = 0;
            other = 0;
            selected = 0;
            if (p == null || p.needs == null || p.needs.joy == null)
            {
                return;
            }

            MethodInfo tryGive = typeof(JobGiver_GetJoy).GetMethod(
                "TryGiveJob",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (tryGive == null)
            {
                return;
            }

            JobGiver_GetJoy giver = new JobGiver_GetJoy();
            giver.ResolveReferences();

            FieldInfo tolerancesField = typeof(Need_Joy).GetField(
                "tolerances",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo toleranceMapField = typeof(JoyToleranceSet).GetField(
                "tolerances",
                BindingFlags.Instance | BindingFlags.NonPublic);
            DefMap<JoyKindDef, float> toleranceMap = null;
            if (tolerancesField != null)
            {
                JoyToleranceSet tol = tolerancesField.GetValue(p.needs.joy) as JoyToleranceSet;
                if (tol != null && toleranceMapField != null)
                {
                    toleranceMap = toleranceMapField.GetValue(tol) as DefMap<JoyKindDef, float>;
                }
            }

            for (int round = 0; round < rounds; round++)
            {
                p.needs.joy.CurLevel = 0.2f;
                if (toleranceMap != null)
                {
                    toleranceMap.SetAll(0f);
                }

                Job job = null;
                try
                {
                    job = tryGive.Invoke(giver, new object[] { p }) as Job;
                }
                catch
                {
                    break;
                }

                if (job == null)
                {
                    continue;
                }

                selected++;
                JoyKindDef kind = JoyKindForJob(job);
                if (kind == JoyKindDefOf.Social)
                {
                    social++;
                }
                else if (kind == JoyKindDefOf.Meditative)
                {
                    meditative++;
                }
                else
                {
                    other++;
                }
            }
        }

        private static JoyKindDef JoyKindForJob(Job job)
        {
            if (job == null || job.def == null)
            {
                return null;
            }

            List<JoyGiverDef> givers = DefDatabase<JoyGiverDef>.AllDefsListForReading;
            for (int i = 0; i < givers.Count; i++)
            {
                JoyGiverDef giver = givers[i];
                if (giver != null && giver.jobDef == job.def)
                {
                    return giver.joyKind;
                }
            }

            return null;
        }

        private static void FinishReload()
        {
            if (reloadFinished)
            {
                return;
            }

            reloadFinished = true;
            reloadPhase = ReloadPhase.Done;
            ResetHooks();
            InfoReload("SUMMARY pass=" + reloadPass + " fail=" + reloadFail);
            if (reloadFail == 0)
            {
                Log.Message(ReloadPrefix + "RESULT=PASS");
            }
            else
            {
                Log.Error(ReloadPrefix + "RESULT=FAIL");
            }

            RestoreDecaySettings();
            SmokeRunner.EndM32Reload();
        }

        // ==================== SHARED HELPERS ====================

        private static bool adultEligible(Pawn p)
        {
            return MindExpansionEligibility.IsEligibleAdult(p);
        }

        private static float GetAxis(Pawn p, MindExpansionAxis axis)
        {
            return MindExpansionApi.GetAxis(p, axis);
        }

        private static void SetAxes(Pawn p, float shame, float corruption, float brainwashing)
        {
            MindExpansionApi.SetAxis(p, MindExpansionAxis.Shame, shame);
            MindExpansionApi.SetAxis(p, MindExpansionAxis.Corruption, corruption);
            MindExpansionApi.SetAxis(p, MindExpansionAxis.Brainwashing, brainwashing);
        }

        private static bool Near(float a, float b)
        {
            return Math.Abs(a - b) <= 0.002f;
        }

        private static string F(float v)
        {
            return v.ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static void EnsureDecaySettingsZero()
        {
            try
            {
                MindExpansionSettings s = MindExpansionMod.Settings;
                if (s == null)
                {
                    return;
                }

                if (!decaySaved)
                {
                    savedDecayShame = s.ShameDecayPerHour;
                    savedDecayCorruption = s.CorruptionDecayPerDay;
                    savedDecayBrainwashing = s.BrainwashingDecayPerDay;
                    decaySaved = true;
                }

                s.ShameDecayPerHour = 0f;
                s.CorruptionDecayPerDay = 0f;
                s.BrainwashingDecayPerDay = 0f;
            }
            catch
            {
                // Settings access is best effort in the sandbox; axes remain unchanged with default 0.
            }
        }

        private static void RestoreDecaySettings()
        {
            if (!decaySaved)
            {
                return;
            }

            try
            {
                MindExpansionSettings s = MindExpansionMod.Settings;
                if (s != null)
                {
                    s.ShameDecayPerHour = savedDecayShame;
                    s.CorruptionDecayPerDay = savedDecayCorruption;
                    s.BrainwashingDecayPerDay = savedDecayBrainwashing;
                }
            }
            catch
            {
            }

            decaySaved = false;
        }

        private static bool IsHealthyAdult(Pawn p)
        {
            return p != null
                && !p.Dead
                && !p.Downed
                && p.IsColonistPlayerControlled
                && p.Faction == Faction.OfPlayer
                && MindExpansionEligibility.IsEligibleAdult(p);
        }

        private static Pawn SpawnAdultAt(IntVec3 cell)
        {
            if (map == null || !cell.IsValid || !cell.InBounds(map) || !cell.Standable(map))
            {
                return null;
            }

            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                fixedBiologicalAge: 28f,
                allowAddictions: false,
                allowDead: false,
                allowDowned: false));
            if (p == null)
            {
                return null;
            }

            GenSpawn.Spawn(p, cell, map);
            if (p.pather != null)
            {
                p.pather.StopDead();
            }

            return p;
        }

        private static Pawn SpawnChildAt(IntVec3 cell)
        {
            if (map == null || !cell.IsValid || !cell.InBounds(map) || !cell.Standable(map))
            {
                cell = CellFinder.StandableCellNear(origin, map, 12f);
            }

            if (!cell.IsValid)
            {
                return null;
            }

            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                fixedBiologicalAge: 10f,
                allowAddictions: false,
                allowDead: false,
                allowDowned: false));
            if (p == null)
            {
                return null;
            }

            GenSpawn.Spawn(p, cell, map);
            if (p.pather != null)
            {
                p.pather.StopDead();
            }

            return p;
        }

        private static void PlacePawn(Pawn p, IntVec3 desired)
        {
            if (p == null || p.Map != map)
            {
                return;
            }

            IntVec3 cell = desired;
            if (!cell.InBounds(map) || !cell.Standable(map))
            {
                cell = CellFinder.StandableCellNear(desired, map, 6f);
            }

            if (cell.IsValid && cell.InBounds(map) && cell.Standable(map))
            {
                p.Position = cell;
            }

            if (p.pather != null)
            {
                p.pather.StopDead();
            }
        }

        private static void StopPawnJob(Pawn p)
        {
            if (p == null)
            {
                return;
            }

            if (p.jobs != null && p.CurJob != null)
            {
                p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            }

            if (p.pather != null)
            {
                p.pather.StopDead();
            }
        }

        private static void DisableAllWork(Pawn p)
        {
            if (p == null || p.workSettings == null)
            {
                return;
            }

            p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
            foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
            {
                if (wt != null && wt.visible)
                {
                    p.workSettings.SetPriority(wt, 0);
                }
            }
        }

        private static void ClearAllHediffs(Pawn p)
        {
            if (p == null || p.health == null || p.health.hediffSet == null)
            {
                return;
            }

            foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
            {
                if (h != null)
                {
                    p.health.RemoveHediff(h);
                }
            }
        }

        private static void PrepareNeeds(Pawn p)
        {
            if (p == null || p.needs == null)
            {
                return;
            }

            if (p.needs.food != null) p.needs.food.CurLevel = 1f;
            if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
            if (p.needs.joy != null) p.needs.joy.CurLevel = 1f;
            if (p.needs.mood != null) p.needs.mood.CurLevel = 1f;
        }

        private static void PrepareForBehaviorProbe(Pawn p)
        {
            if (p == null)
            {
                return;
            }

            StopPawnJob(p);
            if (p.InMentalState
                && p.mindState != null
                && p.mindState.mentalStateHandler != null
                && p.mindState.mentalStateHandler.CurState != null)
            {
                p.mindState.mentalStateHandler.CurState.RecoverFromState();
            }

            PrepareNeeds(p);
            if (p.pather != null)
            {
                p.pather.StopDead();
            }
        }

        private static float RealJoyChance(Pawn p, string giverDefName)
        {
            JoyGiverDef def = DefDatabase<JoyGiverDef>.GetNamedSilentFail(giverDefName);
            if (def == null || def.Worker == null || p == null)
            {
                return 0f;
            }

            return def.Worker.GetChance(p);
        }

        private static void ClearExperienceMemories(Pawn p)
        {
            if (p == null || p.needs == null || p.needs.mood == null || p.needs.mood.thoughts == null)
            {
                return;
            }

            MemoryThoughtHandler memories = p.needs.mood.thoughts.memories;
            if (memories == null || memories.Memories == null)
            {
                return;
            }

            foreach (Thought_Memory m in memories.Memories.ToList())
            {
                if (m != null && m.def != null && m.def.defName != null
                    && m.def.defName.StartsWith("ME_Mem_", StringComparison.Ordinal))
                {
                    memories.RemoveMemory(m);
                }
            }
        }

        private static void ExpireExperienceMemories(Pawn p)
        {
            if (p == null || p.needs == null || p.needs.mood == null || p.needs.mood.thoughts == null)
            {
                return;
            }

            MemoryThoughtHandler memories = p.needs.mood.thoughts.memories;
            if (memories == null || memories.Memories == null)
            {
                return;
            }

            foreach (Thought_Memory m in memories.Memories.ToList())
            {
                if (m != null && m.def != null && m.def.defName != null
                    && m.def.defName.StartsWith("ME_Mem_", StringComparison.Ordinal))
                {
                    memories.RemoveMemory(m);
                }
            }
        }

        private static int CountExperienceMemories(Pawn p)
        {
            if (p == null || p.needs == null || p.needs.mood == null || p.needs.mood.thoughts == null)
            {
                return 0;
            }

            MemoryThoughtHandler memories = p.needs.mood.thoughts.memories;
            if (memories == null || memories.Memories == null)
            {
                return 0;
            }

            int n = 0;
            for (int i = 0; i < memories.Memories.Count; i++)
            {
                Thought_Memory m = memories.Memories[i];
                if (m != null && m.def != null && m.def.defName != null
                    && m.def.defName.StartsWith("ME_Mem_", StringComparison.Ordinal))
                {
                    n++;
                }
            }

            return n;
        }

        private static Thought_Memory FindExperienceMemory(Pawn p)
        {
            if (p == null || p.needs == null || p.needs.mood == null || p.needs.mood.thoughts == null)
            {
                return null;
            }

            MemoryThoughtHandler memories = p.needs.mood.thoughts.memories;
            if (memories == null || memories.Memories == null)
            {
                return null;
            }

            for (int i = 0; i < memories.Memories.Count; i++)
            {
                Thought_Memory m = memories.Memories[i];
                if (m != null && m.def != null && m.def.defName != null
                    && m.def.defName.StartsWith("ME_Mem_", StringComparison.Ordinal))
                {
                    return m;
                }
            }

            return null;
        }

        private static int CountStatueLogEntries(Pawn p)
        {
            if (p == null)
            {
                return 0;
            }

            Comp_MindExpansion c = p.GetComp<Comp_MindExpansion>();
            if (c == null || c.RecentLogs == null)
            {
                return 0;
            }

            string reasonText = MindExpansionText.T("MEASFR_Reason_StatueTouch");
            int n = 0;
            for (int i = 0; i < c.RecentLogs.Count; i++)
            {
                string entry = c.RecentLogs[i];
                if (entry != null
                    && entry.StartsWith("ME_Log_Experience|", StringComparison.Ordinal)
                    && entry.Contains(reasonText))
                {
                    n++;
                }
            }

            return n;
        }

        private static bool SummaryTypesHaveNoPawnFields()
        {
            Type[] types =
            {
                typeof(AsfrStatuePendingExperienceSummary),
                typeof(AsfrStatuePendingActorBucket)
            };
            for (int t = 0; t < types.Length; t++)
            {
                FieldInfo[] fields = types[t].GetFields(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                for (int i = 0; i < fields.Length; i++)
                {
                    FieldInfo f = fields[i];
                    if (typeof(Thing).IsAssignableFrom(f.FieldType)
                        || typeof(Pawn).IsAssignableFrom(f.FieldType))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static FloatMenuOption FindEnabledTouchOption(
            List<FloatMenuOption> options,
            string expectedLabel)
        {
            for (int i = 0; i < options.Count; i++)
            {
                FloatMenuOption o = options[i];
                if (o == null || o.action == null || string.IsNullOrEmpty(o.Label))
                {
                    continue;
                }

                if (o.Label == expectedLabel || o.Label.Contains(expectedLabel))
                {
                    return o;
                }
            }

            return null;
        }

        private static FloatMenuOption FindDisabledOptionWithReason(
            List<FloatMenuOption> options,
            string reasonFragment)
        {
            if (string.IsNullOrEmpty(reasonFragment))
            {
                return null;
            }

            for (int i = 0; i < options.Count; i++)
            {
                FloatMenuOption o = options[i];
                if (o != null
                    && o.action == null
                    && !string.IsNullOrEmpty(o.Label)
                    && o.Label.Contains(reasonFragment))
                {
                    return o;
                }
            }

            return null;
        }

        private static bool IsClearArea(IntVec3 center, Map m)
        {
            for (int dz = -3; dz <= 4; dz++)
            {
                for (int dx = -3; dx <= 4; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m)
                        || c.Fogged(m)
                        || !c.Standable(m)
                        || c.GetEdifice(m) != null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static void ClearItemsAt(IntVec3 cell)
        {
            if (map == null || !cell.InBounds(map))
            {
                return;
            }

            foreach (Thing t in cell.GetThingList(map).ToList())
            {
                if (t == null)
                {
                    continue;
                }

                if (t.def.category == ThingCategory.Item || t is Plant)
                {
                    t.Destroy(DestroyMode.Vanish);
                }
            }
        }

        private static bool TryFindAntidote(Map m, out Thing result)
        {
            result = null;
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.AntidoteItemDefName);
            if (m == null || def == null)
            {
                return false;
            }

            result = m.listerThings.ThingsOfDef(def)
                .FirstOrDefault(t => t != null && !t.Destroyed && t.stackCount > 0);
            return result != null;
        }

        private static bool IsPawnInStatue(Pawn p, Thing_AsfrLivingStatue expected)
        {
            Thing_AsfrLivingStatue current;
            return expected != null
                && Thing_AsfrLivingStatue.TryGetStatueForPawn(p, out current)
                && current == expected;
        }

        private static int CountAntidotes(Map m)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.AntidoteItemDefName);
            if (m == null || def == null)
            {
                return 0;
            }

            int total = m.listerThings.ThingsOfDef(def)
                .Where(t => t != null && !t.Destroyed)
                .Sum(t => t.stackCount);
            IReadOnlyList<Pawn> pawns = m.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p != null
                    && p.carryTracker != null
                    && p.carryTracker.CarriedThing != null
                    && p.carryTracker.CarriedThing.def == def)
                {
                    total += p.carryTracker.CarriedThing.stackCount;
                }
            }

            return total;
        }

        private static void DropCarriedAntidote(Pawn p)
        {
            if (p == null || p.carryTracker == null || p.carryTracker.CarriedThing == null)
            {
                return;
            }

            Thing dropped;
            p.carryTracker.TryDropCarriedThing(p.Position, ThingPlaceMode.Near, out dropped);
        }

        private static void SetRecoveryGate(Func<Pawn, bool> fn)
        {
            typeof(JobDriver_UnsealStatue)
                .GetProperty("RecoveryGateHook", BindingFlags.Static | BindingFlags.NonPublic)
                .SetValue(null, fn);
        }

        private static void ResetRecoveryGate()
        {
            SetRecoveryGate(null);
        }

        private static void ResetHooks()
        {
            ResetRecoveryGate();
        }

        private static int GetSuccessMessageCount()
        {
            return (int)typeof(JobDriver_UnsealStatue)
                .GetProperty("SuccessMessagesEmittedCount", BindingFlags.Static | BindingFlags.NonPublic)
                .GetValue(null);
        }

        private static void SetSuccessMessageCount(int value)
        {
            typeof(JobDriver_UnsealStatue)
                .GetProperty("SuccessMessagesEmittedCount", BindingFlags.Static | BindingFlags.NonPublic)
                .SetValue(null, value);
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static void Check(string label, bool condition)
        {
            if (condition)
            {
                passCount++;
                Info("PASS " + label);
            }
            else
            {
                failCount++;
                Log.Error(Prefix + "FAIL " + label);
            }
        }

        private static void Fail(string message)
        {
            failCount++;
            Log.Error(Prefix + "FAIL " + message);
        }

        private static void CheckReload(string label, bool condition)
        {
            if (condition)
            {
                reloadPass++;
                InfoReload("PASS " + label);
            }
            else
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL " + label);
            }
        }

        public static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        public static void InfoReload(string message)
        {
            Log.Message(ReloadPrefix + message);
        }
    }
}
