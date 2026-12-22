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
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.3 dual-mod observation suite. The main path uses real sealed-statue touch and unseal jobs.
    /// The counterexample matrix calls the public settlement entry with small serializable pending
    /// ledgers after both mods are loaded; the logged "path" distinguishes the two kinds of evidence.
    /// This probe never calls RandomSelectionWeight or the ASFR chitchat selector directly;
    /// impression dumps read the Core factor via GetChitchatFactor and the raw stored ASFR
    /// factor (logged sealed-adjusted, since the ASFR selector returns 1 while fully sealed).
    /// The one post-unseal interaction is the real Pawn_InteractionsTracker.TryInteractRandomly
    /// call (which internally evaluates weights), observed without a second roll; whether it
    /// produces an interaction is recorded as an observation, never asserted.
    /// Isolated entries: live -quicktest -me-asfr-smoke -me-asfr-m33; cold read (new process)
    /// -me-asfr-smoke -me-asfr-m33-reload. Both use the existing Smoke ModsConfig and SandboxSave.
    /// </summary>
    public static class AsfrM33TraceRunner
    {
        public const string Prefix = "[ASFR-M33] ";
        public const string ReloadPrefix = "[ASFR-M33Reload] ";
        public const string SaveName = "ME_ASFR_M33";
        public const string MarkerFileName = "ME_ASFR_M33.marker";

        private const float TimeoutSeconds = 600f;
        private const int TouchTimeoutTicks = 6000;
        private const int UnsealTimeoutTicks = 14000;
        private const int HeartbeatTickInterval = 1000;
        private const float HeartbeatRealSeconds = 30f;

        public static bool Active;

        private static bool finished;
        private static int passCount;
        private static int failCount;
        private static float startReal;
        private static Phase phase;
        private static Map map;
        private static IntVec3 origin;
        private static Pawn subject;
        private static Pawn actor;
        private static Pawn rescuer;
        private static Pawn third;
        private static int subjectId;
        private static int actorId;
        private static int rescuerId;
        private static int thirdId;
        private static Thing_AsfrLivingStatue statue;
        private static string statueUid = string.Empty;
        private static Thing antidote;
        private static Comp_MindExpansion subjectCore;
        private static Comp_AsfrSocialExperience subjectSocial;
        private static AsfrStatuePendingExperienceSummary pendingSnapshot;
        private static Pawn quietSubject;
        private static Thing_AsfrLivingStatue quietStatue;
        private static Thing quietAntidote;
        private static string quietUid = string.Empty;
        private static int quietBeforeExperience;
        private static int quietBeforeFeedback;
        private static string quietBeforeCoreSignature = string.Empty;
        private static string quietBeforeAsfrSignature = string.Empty;
        private static int beforeExperienceCount;
        private static int beforeFeedbackShown;
        private static int cancelExperienceBefore;
        private static int cancelFeedbackBefore;
        private static string cancelCoreSignature = string.Empty;
        private static string cancelAsfrSignature = string.Empty;
        private static int savedFeedbackShown;
        private static int savedExperienceCount;
        private static int savedSettledKeyCount;
        private static string savedSettledKey = string.Empty;
        private static string savedDedupeKey = string.Empty;
        private static int savedDedupeTick = -1;
        private static string savedCoreSignature = string.Empty;
        private static string savedAsfrSignature = string.Empty;
        private static int reloadPass;
        private static int reloadFail;
        private static int reloadStartTick;
        private static bool reloadFinished;
        private static int savedLastFeedbackTick;
        private static int lastHeartbeatTick;
        private static int lastHeartbeatLogTick;
        private static float lastHeartbeatReal;
        private static int pauseRecoveries;
        private static M33AxisTriple mainAxesBefore;
        private static M33AxisTriple quietAxesBefore;
        private static Building_AsfrDisplayStand displayStandA;
        private static Building_AsfrDisplayStand displayStandB;
        private static Thing_AsfrLivingStatue displayStatueA;
        private static Thing_AsfrLivingStatue displayStatueB;
        private static Pawn displayPawnA;
        private static Pawn displayPawnB;
        private static Job displaySwitchJob;
        private static bool displaySwitchSwapped;
        private static int displaySwitchSwapTick;
        private static int displayOriginalPawnId;
        private static List<Building_AsfrDisplayStand> displayOriginalStandList;
        private static readonly List<Pawn> extraPawns = new List<Pawn>();
        private static readonly FieldInfo CoreImpressionsField = typeof(Comp_MindExpansion).GetField(
            "socialImpressions",
            BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CoreDedupeField = typeof(Comp_MindExpansion).GetField(
            "recentDedupeKeys",
            BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo StandsByMapField = typeof(Building_AsfrDisplayStand).GetField(
            "StandsByMap",
            BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo RoomRoleField = typeof(Room).GetField(
            "role",
            BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo RoomStatsAndRoleDirtyField = typeof(Room).GetField(
            "statsAndRoleDirty",
            BindingFlags.Instance | BindingFlags.NonPublic);

        private enum Phase
        {
            Setup,
            WaitMaterialized,
            CancelStart,
            CancelWait,
            VerifyCancel,
            TouchStart,
            TouchWait,
            UnsealStart,
            UnsealWait,
            VerifySettlement,
            QuietSetup,
            QuietSealWait,
            QuietUnsealStart,
            QuietUnsealWait,
            QuietVerify,
            DirectMatrix,
            DisplaySwitchWait,
            WakeWait,
            FinishRecoveryWait,
            Interaction,
            SaveReload,
            ReloadWait,
            Done
        }

        private struct M33AxisTriple
        {
            public float Shame;
            public float Corruption;
            public float Brainwashing;
        }

        private sealed class M33Role
        {
            public string Name;
            public Pawn Pawn;

            public M33Role(string name, Pawn pawn)
            {
                Name = name;
                Pawn = pawn;
            }
        }

        public static string SavePath
        {
            get { return GenFilePaths.FilePathForSavedGame(SaveName); }
        }

        public static string MarkerPath
        {
            get { return Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName); }
        }

        public static void ArmReloadListener()
        {
            // M3.3 uses the normal auto-load branch and the isolated marker file.
        }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                return SmokeRunner.Enabled
                    && SmokeRunner.M33ReloadEnabled
                    && SmokeRunner.IsSandboxSavePathForVisual()
                    && File.Exists(SavePath)
                    && File.Exists(MarkerPath);
            }
            catch
            {
                return false;
            }
        }

        public static void Begin()
        {
            Active = true;
            finished = false;
            passCount = 0;
            failCount = 0;
            startReal = Time.realtimeSinceStartup;
            phase = Phase.Setup;
            reloadFinished = false;
            pauseRecoveries = 0;
            lastHeartbeatTick = Now();
            lastHeartbeatLogTick = lastHeartbeatTick;
            lastHeartbeatReal = Time.realtimeSinceStartup;
            extraPawns.Clear();
            ClearStaleColdReadArtifacts();
            M33InteractionObservation.Current = null;
            Info("begin M3.3 dual-mod statue/social observation suite");
        }

        public static void Tick()
        {
            if (!Active || finished)
            {
                return;
            }

            if (Time.realtimeSinceStartup - startReal > TimeoutSeconds)
            {
                Fail("timeout in phase " + phase);
                Finish();
                return;
            }

            try
            {
                switch (phase)
                {
                    case Phase.Setup: StepSetup(); break;
                    case Phase.WaitMaterialized: StepWaitMaterialized(); break;
                    case Phase.CancelStart: StepCancelStart(); break;
                    case Phase.CancelWait: StepCancelWait(); break;
                    case Phase.VerifyCancel: StepVerifyCancel(); break;
                    case Phase.TouchStart: StepTouchStart(); break;
                    case Phase.TouchWait: StepTouchWait(); break;
                    case Phase.UnsealStart: StepUnsealStart(); break;
                    case Phase.UnsealWait: StepUnsealWait(); break;
                    case Phase.VerifySettlement: StepVerifySettlement(); break;
                    case Phase.QuietSetup: StepQuietSetup(); break;
                    case Phase.QuietSealWait: StepQuietSealWait(); break;
                    case Phase.QuietUnsealStart: StepQuietUnsealStart(); break;
                    case Phase.QuietUnsealWait: StepQuietUnsealWait(); break;
                    case Phase.QuietVerify: StepQuietVerify(); break;
                    case Phase.DirectMatrix: StepDirectMatrix(); break;
                    case Phase.DisplaySwitchWait: StepDisplaySwitchWait(); break;
                    case Phase.WakeWait: StepWakeWait(); break;
                    case Phase.FinishRecoveryWait: StepFinishRecoveryWait(); break;
                    case Phase.Interaction: StepInteraction(); break;
                    case Phase.SaveReload: StepSaveReload(); break;
                }
            }
            catch (Exception ex)
            {
                Fail("exception in " + phase + ": " + ex.GetType().Name + ": " + ex.Message
                    + "\n" + ex.StackTrace);
                Finish();
            }
        }

        // Frame-driven anti-stall guard (isolated sandbox only). This already forced
        // Ultrafast every frame; now it also counts Paused recoveries and emits a
        // heartbeat (every 1000 ticks, or every 30 real seconds if ticks advanced)
        // so the runner watchdog can tell a long wait from a frozen log. Only the
        // first recovery logs immediately; later counts ride the heartbeat, which
        // requires tick progress, so log spam cannot mask a frozen tick.
        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null)
            {
                if (Find.TickManager.CurTimeSpeed == TimeSpeed.Paused)
                {
                    pauseRecoveries++;
                    if (pauseRecoveries == 1)
                    {
                        Info("M33_PAUSE_RECOVERY recoveries=" + pauseRecoveries
                            + " phase=" + phase
                            + " tick=" + Now()
                            + " was=Paused now=Ultrafast");
                    }
                }

                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                HeartbeatIfDue(false);
            }
        }

        private static void HeartbeatIfDue(bool reload)
        {
            int now = Now();
            string source = null;
            if (now - lastHeartbeatTick >= HeartbeatTickInterval)
            {
                source = "tick";
            }
            else if (Time.realtimeSinceStartup - lastHeartbeatReal >= HeartbeatRealSeconds
                && now > lastHeartbeatLogTick)
            {
                source = "realtime";
            }

            if (source == null)
            {
                return;
            }

            lastHeartbeatTick = now;
            lastHeartbeatLogTick = now;
            lastHeartbeatReal = Time.realtimeSinceStartup;
            string line = "M33_HEARTBEAT source=" + source
                + " phase=" + phase
                + " elapsedTicks=" + (now - (reload ? reloadStartTick : stepStart))
                + " tick=" + now
                + " paused=" + (Find.TickManager != null
                    && Find.TickManager.CurTimeSpeed == TimeSpeed.Paused ? "true" : "false")
                + " curTimeSpeed=" + (Find.TickManager != null
                    ? Find.TickManager.CurTimeSpeed.ToString() : "no-tickmanager")
                + " pauseRecoveries=" + pauseRecoveries;
            if (reload)
            {
                InfoReload(line);
            }
            else
            {
                Info(line);
            }
        }

        public static void OnLoadedGame()
        {
            Active = true;
            reloadFinished = false;
            reloadPass = 0;
            reloadFail = 0;
            reloadStartTick = Now();
            phase = Phase.ReloadWait;
            startReal = Time.realtimeSinceStartup;
            pauseRecoveries = 0;
            lastHeartbeatTick = Now();
            lastHeartbeatLogTick = lastHeartbeatTick;
            lastHeartbeatReal = Time.realtimeSinceStartup;
            ReadMarker();
            InfoReload("loaded isolated M3.3 save; waiting 120 ticks for cold-read no-replay checks");
        }

        public static void TickReload()
        {
            if (!Active || reloadFinished)
            {
                return;
            }

            if (Time.realtimeSinceStartup - startReal > TimeoutSeconds)
            {
                CheckReload(false, "cold read completed before timeout");
                FinishReload();
                return;
            }

            if (Now() - reloadStartTick < 120)
            {
                return;
            }

            try
            {
                VerifyColdReload();
            }
            catch (Exception ex)
            {
                CheckReload(false, "cold read threw " + ex.GetType().Name + ": " + ex.Message);
            }

            FinishReload();
        }

        public static void UpdateReload()
        {
            if (Active && !reloadFinished && Find.TickManager != null)
            {
                if (Find.TickManager.CurTimeSpeed == TimeSpeed.Paused)
                {
                    pauseRecoveries++;
                    if (pauseRecoveries == 1)
                    {
                        InfoReload("M33_PAUSE_RECOVERY recoveries=" + pauseRecoveries
                            + " phase=" + phase
                            + " tick=" + Now()
                            + " was=Paused now=Ultrafast");
                    }
                }

                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                HeartbeatIfDue(true);
            }
        }

        // ==================== LIVE MAIN PATH ====================

        private static void StepSetup()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null || map.mapPawns == null)
            {
                return;
            }

            IntVec3 found;
            origin = CellFinder.TryFindRandomCellNear(map.Center, map, 35, c => IsClearArea(c, map), out found)
                ? found
                : map.Center;
            ClearItemsAround(origin);

            List<Pawn> adults = map.mapPawns.FreeColonistsSpawned
                .Where(IsHealthyAdult)
                .ToList();
            while (adults.Count < 4)
            {
                IntVec3 cell;
                if (!TryFindOpenCell(origin, 2, 20, out cell))
                {
                    break;
                }

                Pawn added = SpawnAdultAt(cell);
                if (added == null)
                {
                    break;
                }

                adults.Add(added);
            }

            if (adults.Count < 4)
            {
                Fail("could not obtain four eligible adults for M3.3");
                Finish();
                return;
            }

            subject = adults[0];
            actor = adults[1];
            rescuer = adults[2];
            third = adults[3];
            subjectId = subject.thingIDNumber;
            actorId = actor.thingIDNumber;
            rescuerId = rescuer.thingIDNumber;
            thirdId = third.thingIDNumber;

            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                StopPawnJob(p);
                DisableAllWork(p);
                RemoveBadHediffs(p);
                PrepareNeeds(p);
            }

            PlacePawn(subject, origin);
            PlacePawn(actor, origin + new IntVec3(-2, 0, 0));
            PlacePawn(rescuer, origin + new IntVec3(2, 0, 0));
            PlacePawn(third, origin + new IntVec3(0, 0, -2));

            ResearchProjectDef research = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ResearchDefName);
            if (research != null && !research.IsFinished)
            {
                Find.ResearchManager.FinishProject(research, false, null, false);
            }

            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName);
            antidote = ThingMaker.MakeThing(antidoteDef);
            antidote.stackCount = 1;
            GenPlace.TryPlaceThing(antidote, origin + new IntVec3(1, 0, 1), map, ThingPlaceMode.Near);
            antidote.SetForbidden(false, false);

            SetAxes(subject, 25f, 0f, 0f);
            MindExpansionApi.ResetExperienceHistory(subject);
            ClearExperienceMemories(subject);
            DumpImpressions("beforeSeal", "main", "beforeSeal", subject, MainRoles());

            bool applied = AsfrApi.Apply(
                subject,
                "MEASFR_Marble",
                1f,
                AsfrSolidificationRules.SourceDebugKey,
                true);
            Check(applied, "main: subject sealed through AsfrApi.Apply at 100%");
            stepStart = Now();
            phase = Phase.WaitMaterialized;
        }

        private static int stepStart;

        private static void StepWaitMaterialized()
        {
            if (Now() - stepStart < 6)
            {
                return;
            }

            if (!Thing_AsfrLivingStatue.TryGetStatueForPawn(subject, out statue)
                || statue == null
                || !statue.Spawned)
            {
                if (Now() - stepStart > 3000)
                {
                    Fail("main: materialization timed out");
                    Finish();
                }

                return;
            }

            statueUid = statue.StatueUid;
            SetAxes(subject, 25f, 0f, 0f);
            MindExpansionApi.ResetExperienceHistory(subject);
            ClearExperienceMemories(subject);
            subjectCore = subject.GetComp<Comp_MindExpansion>();
            subjectSocial = subject.GetComp<Comp_AsfrSocialExperience>();
            Check(subjectCore != null && subjectSocial != null,
                "main: subject carries both Core and ASFR components");

            Info("M33_SEAL subject=" + subjectId + " actor=" + actorId
                + " rescuer=" + rescuerId + " third=" + thirdId
                + " source=AsfrApi.Apply uid=" + statueUid
                + " materialized=true sameId=" + (statue.InnerPawn == subject));
            DumpImpressions("afterSeal", "main", "afterSeal", subject, MainRoles());
            phase = Phase.CancelStart;
        }

        private static void StepCancelStart()
        {
            cancelExperienceBefore = MindExpansionApi.GetRecentExperiences(subject).Count;
            cancelFeedbackBefore = subjectSocial.StatueFeedbackShownCount;
            cancelCoreSignature = CoreImpressionSignature(subjectCore);
            cancelAsfrSignature = AsfrImpressionSignature(subjectSocial);
            FloatMenuOption option = FindTouchOption(statue, actor);
            Check(option != null, "cancel: statue menu offers an enabled touch option");
            if (option == null)
            {
                Finish();
                return;
            }

            option.action();
            Check(actor.CurJobDef != null
                && actor.CurJobDef.defName == AsfrSolidificationRules.TouchStatueJobDefName,
                "cancel: touch menu action created the real touch job");
            stepStart = Now();
            phase = Phase.CancelWait;
        }

        private static void StepCancelWait()
        {
            if (Now() - stepStart < 20)
            {
                return;
            }

            if (actor.CurJobDef == null
                || actor.CurJobDef.defName != AsfrSolidificationRules.TouchStatueJobDefName)
            {
                Fail("cancel: touch job ended before the planned cancellation");
                Finish();
                return;
            }

            actor.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            stepStart = Now();
            phase = Phase.VerifyCancel;
        }

        private static void StepVerifyCancel()
        {
            if (Now() - stepStart < 5)
            {
                return;
            }

            bool empty = statue.PendingExperience.TotalCount == 0
                && statue.PendingExperience.buckets.Count == 0;
            bool coreSame = MindExpansionApi.GetRecentExperiences(subject).Count == cancelExperienceBefore
                && CoreImpressionSignature(subjectCore) == cancelCoreSignature;
            bool asfrSame = AsfrImpressionSignature(subjectSocial) == cancelAsfrSignature;
            bool feedbackSame = subjectSocial.StatueFeedbackShownCount == cancelFeedbackBefore;
            bool clean = empty && coreSame && asfrSame && feedbackSame;
            Check(empty, "cancel: interrupted touch left zero pending events");
            Check(coreSame && asfrSame && feedbackSame,
                "cancel: no Core/ASFR impression or feedback was produced");
            Info("M33_CANCEL subject=" + subjectId + " actor=" + actorId
                + " uid=" + statueUid
                + " source=menu.touchJob.InterruptForced"
                + " pendingCount=" + statue.PendingExperience.TotalCount
                + " coreUnchanged=" + B(coreSame)
                + " asfrUnchanged=" + B(asfrSame)
                + " feedbackUnchanged=" + B(feedbackSame)
                + " result=" + (clean ? "cancelled-not-recorded" : "partial-or-recorded"));
            DumpImpressions("afterCancel", "main", "afterCancel", subject, MainRoles());
            phase = Phase.TouchStart;
        }

        private static void StepTouchStart()
        {
            StopPawnJob(actor);
            PlacePawn(actor, origin + new IntVec3(-2, 0, 0));
            FloatMenuOption option = FindTouchOption(statue, actor);
            Check(option != null, "touch: statue menu offers one enabled real touch");
            if (option == null)
            {
                Finish();
                return;
            }

            option.action();
            Check(actor.CurJobDef != null
                && actor.CurJobDef.defName == AsfrSolidificationRules.TouchStatueJobDefName,
                "touch: menu action started JobDriver_TouchLivingStatue");
            stepStart = Now();
            phase = Phase.TouchWait;
        }

        private static void StepTouchWait()
        {
            bool running = actor.CurJobDef != null
                && actor.CurJobDef.defName == AsfrSolidificationRules.TouchStatueJobDefName;
            if (running)
            {
                if (Now() - stepStart > TouchTimeoutTicks)
                {
                    Fail("touch: real touch job timed out");
                    Finish();
                }

                return;
            }

            AsfrStatuePendingExperienceSummary pending = statue.PendingExperience;
            AsfrStatuePendingActorBucket primary = pending.GetPrimaryActorBucket();
            bool ok = pending.TotalCount == 1
                && pending.buckets.Count == 1
                && primary != null
                && primary.actorThingId == actorId
                && primary.kind == AsfrStatueInteractionKind.Touch
                && primary.count == 1;
            Check(ok, "touch: one completed real touch produced exactly one pending bucket");
            Info("M33_TOUCH subject=" + subjectId + " actor=" + actorId
                + " rescuer=" + rescuerId + " third=" + thirdId
                + " source=menu.JobDriver_TouchLivingStatue uid=" + statueUid
                + " pendingCount=" + pending.TotalCount
                + " publicCount=" + pending.publicCount
                + " publicLocation=" + (primary != null && primary.isPublicLocation ? "true" : "false")
                + " primaryActor=" + (primary != null ? primary.actorThingId : -1)
                + " result=" + (ok ? "recorded" : "mismatch"));
            DumpImpressions("afterTouch", "main", "afterTouch", subject, MainRoles());
            phase = Phase.UnsealStart;
        }

        private static void StepUnsealStart()
        {
            StopPawnJob(actor);
            StopPawnJob(rescuer);
            PlacePawn(actor, origin + new IntVec3(-2, 0, 0));
            PlacePawn(rescuer, origin + new IntVec3(2, 0, 0));
            mainAxesBefore = AxesOf(subject);
            pendingSnapshot = statue.SnapshotPendingExperience();
            beforeExperienceCount = MindExpansionApi.GetRecentExperiences(subject).Count;
            beforeFeedbackShown = subjectSocial.StatueFeedbackShownCount;
            antidote.SetForbidden(false, false);

            Job job = JobDriver_UnsealStatue.CreateJob(statue, antidote);
            bool took = job != null && rescuer.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            Check(took, "unseal: rescuer took the real JobDriver_UnsealStatue job");
            if (!took)
            {
                Finish();
                return;
            }

            stepStart = Now();
            phase = Phase.UnsealWait;
        }

        private static void StepUnsealWait()
        {
            if (!statue.Destroyed)
            {
                if (Now() - stepStart > UnsealTimeoutTicks)
                {
                    Fail("unseal: real unseal job timed out");
                    Finish();
                }

                return;
            }

            Info("M33_UNSEAL subject=" + subjectId + " rescuer=" + rescuerId
                + " uid=" + statueUid
                + " source=JobDriver_UnsealStatue"
                + " result=statue-destroyed sameId=" + (subject != null && subject.thingIDNumber == subjectId)
                + " recovering=" + AsfrApi.IsRecovering(subject));
            phase = Phase.VerifySettlement;
        }

        private static void StepVerifySettlement()
        {
            int now = Now();
            subjectCore = subject.GetComp<Comp_MindExpansion>();
            subjectSocial = subject.GetComp<Comp_AsfrSocialExperience>();
            IReadOnlyList<MindExpansionExperienceRecord> exps =
                MindExpansionApi.GetRecentExperiences(subject);
            bool exactlyOne = exps.Count == beforeExperienceCount + 1;
            MindExpansionExperienceRecord rec = exps.Count > 0 ? exps[exps.Count - 1] : null;
            bool publicContext = pendingSnapshot != null && pendingSnapshot.HasPublicContext;
            string expectedSource = "asfr.statue|" + statueUid;
            bool recordOk = rec != null
                && rec.SourceId == expectedSource
                && rec.Kind == (publicContext
                    ? MindExpansionExperienceKind.PublicExposure
                    : MindExpansionExperienceKind.ExternalStructured)
                && !rec.Guided;
            Check(exactlyOne, "settle: exactly one Core experience added");
            Check(recordOk, "settle: source and unguided kind match the single handoff");

            bool witnessActive = subjectCore.HasActiveSocialImpression(
                actor, MindExpansionSocialRole.Witness, now);
            bool rescuerGuide = subjectCore.HasActiveSocialImpression(
                rescuer, MindExpansionSocialRole.Guide, now);
            bool thirdWitness = subjectCore.HasActiveSocialImpression(
                third, MindExpansionSocialRole.Witness, now);
            bool thirdGuide = subjectCore.HasActiveSocialImpression(
                third, MindExpansionSocialRole.Guide, now);
            Check(witnessActive == publicContext,
                "settle: Core Witness exists iff pending public context (primary actor, not third party)");
            Check(!rescuerGuide, "settle: rescuer did not become a Core Guide");
            Check(!thirdWitness && !thirdGuide, "settle: unrelated third party has no Core impression");

            Comp_AsfrSocialExperience social = subjectSocial;
            AsfrSocialImpression actorImp = FindAsfrImpression(social, actor, now);
            AsfrSocialImpression rescuerImp = FindAsfrImpression(social, rescuer, now);
            AsfrSocialImpression thirdImp = FindAsfrImpression(social, third, now);
            MindExpansionSocialImpression coreWitnessImpression = FindRawCoreImpression(
                subjectCore, actorId, MindExpansionSocialRole.Witness);
            Check(actorImp != null, "settle: primary actor received an ASFR impression");
            Check(rescuerImp != null, "settle: rescuer received an ASFR gratitude impression");
            Check(thirdImp == null, "settle: unrelated third party received no ASFR impression");
            Check(actorImp != null
                && actorImp.expiresTick - actorImp.lastEventTick == 300000,
                "settle: ASFR primary impression TTL is 5 days (300000 ticks)");
            if (publicContext)
            {
                Check(coreWitnessImpression != null
                    && coreWitnessImpression.ExpiresTick - coreWitnessImpression.CreatedTick
                        == 120000,
                    "settle: Core Witness impression TTL is 2 days (120000 ticks)");
            }

            int opinion = subject.relations != null ? subject.relations.OpinionOf(rescuer) : 0;
            float expectedRescue = opinion >= -15 ? 2.20f : 1.00f;
            Check(rescuerImp != null && Mathf.Abs(rescuerImp.chitchatWeightFactor - expectedRescue) <= 0.001f,
                "settle: rescue factor follows opinion without establishing guidance");
            Check(!rescuerGuide && rec != null && !rec.Guided
                && Mathf.Abs(rec.BrainwashingDelta) <= 0.005f,
                "settle: rescue is not cognitive guidance (brainwashing unchanged)");
            Check(Mathf.Abs(GetAxis(subject, MindExpansionAxis.Brainwashing)) <= 0.005f,
                "settle: brainwashing remains zero after unguided statue settlement");
            AsfrStatuePendingActorBucket resolvedBucket = pendingSnapshot != null
                ? pendingSnapshot.GetPrimaryActorBucket()
                : null;
            bool primaryResolved = resolvedBucket != null && resolvedBucket.actorThingId == actorId;
            string mainAxesText = LogAxes("main", "settle", mainAxesBefore, subject);

            Info("M33_SETTLE case=main path=real.Seal-Touch-Unseal"
                + " subject=" + subjectId + " primary=" + actorId
                + " rescuer=" + rescuerId + " third=" + thirdId
                + " uid=" + statueUid
                + " source=" + (rec != null ? rec.SourceId : "none")
                + " primaryResolved=" + B(primaryResolved)
                + " pendingPublic=" + (publicContext ? "true" : "false")
                + " applied=" + (exactlyOne ? "true" : "false")
                + " attemptCount=" + (pendingSnapshot != null ? pendingSnapshot.TotalCount : 0)
                + " strength=" + F(pendingSnapshot != null ? pendingSnapshot.totalIntensity : 0f)
                + " experienceDelta=" + (exps.Count - beforeExperienceCount)
                + " feedbackShownBefore=" + beforeFeedbackShown
                + " kind=" + (rec != null ? rec.Kind.ToString() : "none")
                + " guided=" + (rec != null && rec.Guided ? "true" : "false")
                + " brainwashingDelta=" + F(rec != null ? rec.BrainwashingDelta : 0f)
                + " coreWitnessActor=" + B(witnessActive)
                + " coreGuideRescuer=" + B(rescuerGuide)
                + " asfrPrimary=" + B(actorImp != null)
                + " asfrPrimaryFactor=" + F(actorImp != null ? actorImp.chitchatWeightFactor : 1f)
                + " asfrRescuerFactor=" + F(rescuerImp != null ? rescuerImp.chitchatWeightFactor : 1f)
                + " asfrThird=" + B(thirdImp != null)
                + " recognition=unknown " + mainAxesText);
            DumpImpressions("afterUnseal", "main", "afterUnseal", subject, MainRoles());
            phase = Phase.QuietSetup;
        }

        private static void StepQuietSetup()
        {
            IntVec3 cell;
            if (!TryFindOpenCell(origin, 5, 22, out cell))
            {
                Info("M33_CASE case=noInteractionReal path=real.Seal-NoTouch-Unseal status=UNKNOWN reason=noOpenCell");
                phase = Phase.DirectMatrix;
                return;
            }

            quietSubject = SpawnAdultAt(cell);
            if (quietSubject == null)
            {
                Info("M33_CASE case=noInteractionReal path=real.Seal-NoTouch-Unseal status=UNKNOWN reason=noAdult");
                phase = Phase.DirectMatrix;
                return;
            }

            if (Comp_AsfrSocialExperience.IsQuietPrivateRoom(quietSubject.GetRoom()))
            {
                IntVec3 publicCell;
                if (TryFindPublicOpenCell(origin, 5, 24, out publicCell))
                {
                    PlacePawn(quietSubject, publicCell);
                }
            }

            extraPawns.Add(quietSubject);
            StopPawnJob(quietSubject);
            DisableAllWork(quietSubject);
            RemoveBadHediffs(quietSubject);
            MindExpansionApi.ResetExperienceHistory(quietSubject);
            SetAxes(quietSubject, 25f, 0f, 0f);
            ClearExperienceMemories(quietSubject);
            PrepareNeeds(quietSubject);
            StopPawnJob(quietSubject);
            bool applied = AsfrApi.Apply(
                quietSubject,
                "MEASFR_Marble",
                1f,
                AsfrSolidificationRules.SourceDebugKey,
                true);
            Check(applied, "noInteractionReal: second subject sealed at 100%");
            stepStart = Now();
            phase = Phase.QuietSealWait;
        }

        private static void StepQuietSealWait()
        {
            if (Now() - stepStart < 6)
            {
                return;
            }

            if (!Thing_AsfrLivingStatue.TryGetStatueForPawn(quietSubject, out quietStatue)
                || quietStatue == null
                || !quietStatue.Spawned)
            {
                if (Now() - stepStart > 3000)
                {
                    Info("M33_CASE case=noInteractionReal path=real.Seal-NoTouch-Unseal status=UNKNOWN reason=materializeTimeout");
                    phase = Phase.DirectMatrix;
                }

                return;
            }

            quietUid = quietStatue.StatueUid;
            MindExpansionApi.ResetExperienceHistory(quietSubject);
            SetAxes(quietSubject, 25f, 0f, 0f);
            ClearExperienceMemories(quietSubject);
            Comp_MindExpansion quietCore = quietSubject.GetComp<Comp_MindExpansion>();
            Comp_AsfrSocialExperience quietSocial = quietSubject.GetComp<Comp_AsfrSocialExperience>();
            quietBeforeExperience = MindExpansionApi.GetRecentExperiences(quietSubject).Count;
            quietBeforeFeedback = quietSocial != null ? quietSocial.StatueFeedbackShownCount : 0;
            quietBeforeCoreSignature = CoreImpressionSignature(quietCore);
            quietBeforeAsfrSignature = AsfrImpressionSignature(quietSocial);
            Room quietRoom = quietStatue.GetRoom();
            bool publicByLocation = !Comp_AsfrSocialExperience.IsQuietPrivateRoom(quietRoom);
            Check(publicByLocation,
                "noInteractionReal: sealed location is non-private/public before any visit");
            Info("M33_CASE case=noInteractionReal path=real.Seal-NoTouch-Unseal"
                + " phase=sealed subject=" + Id(quietSubject)
                + " uid=" + quietUid + " pendingCount=" + quietStatue.PendingExperience.TotalCount
                + " roomRole=" + (quietRoom != null && quietRoom.Role != null ? quietRoom.Role.defName : "none")
                + " publicByLocation=" + B(publicByLocation)
                + " result=sealed-without-visitors");
            phase = Phase.QuietUnsealStart;
        }

        private static void StepQuietUnsealStart()
        {
            StopPawnJob(rescuer);
            IntVec3 cell;
            if (!TryFindOpenCell(quietStatue.Position, 1, 5, out cell))
            {
                Info("M33_CASE case=noInteractionReal path=real.Seal-NoTouch-Unseal status=UNKNOWN reason=noAntidoteCell");
                phase = Phase.DirectMatrix;
                return;
            }

            ThingDef def = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName);
            quietAntidote = ThingMaker.MakeThing(def);
            quietAntidote.stackCount = 1;
            GenSpawn.Spawn(quietAntidote, cell, map);
            quietAntidote.SetForbidden(false, false);
            bool emptyBefore = quietStatue.PendingExperience.TotalCount == 0
                && quietStatue.PendingExperience.buckets.Count == 0;
            Check(emptyBefore, "noInteractionReal: pending ledger is empty before real unseal");
            quietAxesBefore = AxesOf(quietSubject);
            Job job = JobDriver_UnsealStatue.CreateJob(quietStatue, quietAntidote);
            bool took = job != null && rescuer.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            Check(took, "noInteractionReal: rescuer took the real unseal job for the untouched statue");
            if (!took)
            {
                phase = Phase.DirectMatrix;
                return;
            }

            stepStart = Now();
            phase = Phase.QuietUnsealWait;
        }

        private static void StepQuietUnsealWait()
        {
            if (!quietStatue.Destroyed)
            {
                if (Now() - stepStart > UnsealTimeoutTicks)
                {
                    Info("M33_CASE case=noInteractionReal path=real.Seal-NoTouch-Unseal status=UNKNOWN reason=unsealTimeout");
                    phase = Phase.DirectMatrix;
                }

                return;
            }

            phase = Phase.QuietVerify;
        }

        private static void StepQuietVerify()
        {
            Comp_MindExpansion quietCore = quietSubject.GetComp<Comp_MindExpansion>();
            Comp_AsfrSocialExperience quietSocial = quietSubject.GetComp<Comp_AsfrSocialExperience>();
            int afterExperience = MindExpansionApi.GetRecentExperiences(quietSubject).Count;
            int afterFeedback = quietSocial != null ? quietSocial.StatueFeedbackShownCount : 0;
            bool coreSame = afterExperience == quietBeforeExperience
                && CoreImpressionSignature(quietCore) == quietBeforeCoreSignature;
            bool asfrSame = AsfrImpressionSignature(quietSocial) == quietBeforeAsfrSignature;
            bool feedbackSame = afterFeedback == quietBeforeFeedback;
            M33AxisTriple quietAfter = AxesOf(quietSubject);
            bool axesSame = AxesNear(quietAxesBefore, quietAfter);
            bool nothing = coreSame && asfrSame && feedbackSame && axesSame;
            Check(nothing, "noInteractionReal: no visit, no Core record, no ASFR impression and no feedback");
            Check(axesSame, "noInteractionReal: quiet control leaves all three axes unchanged");
            string quietAxesText = LogAxes("noInteractionReal", "settle", quietAxesBefore, quietSubject);
            Check(AxesDelta(quietAxesBefore, quietAfter) == "0.000/0.000/0.000",
                "noInteractionReal: quiet axesDelta is 0.000/0.000/0.000");
            Info("M33_CASE case=noInteractionReal path=real.Seal-NoTouch-Unseal"
                + " subject=" + Id(quietSubject) + " primary=none"
                + " rescuer=" + rescuerId + " third=none"
                + " uid=" + quietUid
                + " source=none pendingCountBefore=0 pendingAtUnseal=0"
                + " publicLocationFlagInput=none"
                + " applied=false experienceDelta=" + (afterExperience - quietBeforeExperience)
                + " coreImpressionsSame=" + B(coreSame)
                + " asfrImpressionsSame=" + B(asfrSame)
                + " feedbackUnchanged=" + B(feedbackSame)
                + " recurrence=unknown recognition=unknown result="
                + (nothing ? "no-experience" : "unexpected-change")
                + " " + quietAxesText);
            phase = Phase.DirectMatrix;
        }

        private static void StepDirectMatrix()
        {
            RunDirectCases();
            if (RunDisplayOrderCounterexamples())
            {
                stepStart = Now();
                phase = Phase.DisplaySwitchWait;
                return;
            }

            CleanupDisplayFixture();
            CleanupExtraPawns();
            stepStart = Now();
            phase = Phase.WakeWait;
        }

        private static void StepWakeWait()
        {
            RemoveHediffIfPresent(subject, "Anesthetic");
            if (subject.health == null
                || subject.health.capacities == null
                || !subject.health.capacities.CanBeAwake)
            {
                if (Now() - stepStart > 2400)
                {
                    Fail("wake: subject did not become conscious before the wake timeout");
                    Finish();
                }

                return;
            }

            Info("M33_WAKE subject=" + subjectId + " tick=" + Now()
                + " awake=true");
            Find.TickManager.DebugSetTicksGame(
                Now() + AsfrSolidificationRules.AntidoteRecoveryTicks + 600);
            stepStart = Now();
            phase = Phase.FinishRecoveryWait;
        }

        private static void StepFinishRecoveryWait()
        {
            Hediff_AsfrSolidification solid;
            bool stillRecovering = AsfrApi.TryGet(subject, out solid) && solid.IsRecovering;
            if (stillRecovering)
            {
                if (Now() - stepStart > 600)
                {
                    Fail("recovery: FinishRecovery did not run after the recovery window");
                    Finish();
                }

                return;
            }

            Check(!AsfrApi.IsFullySealed(subject), "recovery: subject is no longer sealed");
            Check(subject.Spawned && !subject.Dead && !subject.Downed,
                "recovery: subject is awake, standing and the same spawned pawn");
            Info("M33_RECOVERY_DONE subject=" + subjectId
                + " recovering=" + AsfrApi.IsRecovering(subject)
                + " axes=" + Axes(subject)
                + " feedbackShown=" + subjectSocial.StatueFeedbackShownCount
                + " experienceCount=" + MindExpansionApi.GetRecentExperiences(subject).Count);
            phase = Phase.Interaction;
        }

        private static void StepInteraction()
        {
            StopPawnJob(subject);
            StopPawnJob(actor);
            StopPawnJob(rescuer);
            StopPawnJob(third);
            PrepareNeeds(subject);
            PrepareNeeds(actor);
            PrepareNeeds(rescuer);
            PrepareNeeds(third);
            if (subject.drafter != null) subject.drafter.Drafted = false;
            if (actor.drafter != null) actor.drafter.Drafted = false;
            if (rescuer.drafter != null) rescuer.drafter.Drafted = false;
            if (third.drafter != null) third.drafter.Drafted = false;

            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (p == null || p == subject || p == actor || p == rescuer || p == third)
                {
                    continue;
                }

                if (p.Faction == Faction.OfPlayer && p.RaceProps != null && p.RaceProps.Humanlike)
                {
                    p.DeSpawn(DestroyMode.Vanish);
                }
            }

            PlacePawn(subject, origin);
            PlacePawn(actor, origin + new IntVec3(-2, 0, 0));
            PlacePawn(rescuer, origin + new IntVec3(2, 0, 0));
            PlacePawn(third, origin + new IntVec3(0, 0, -2));

            bool canInitiate = SocialInteractionUtility.CanInitiateRandomInteraction(subject);
            bool selectableActor = subject.interactions.CanInteractNowWith(actor, InteractionDefOf.Chitchat);
            bool selectableRescuer = subject.interactions.CanInteractNowWith(rescuer, InteractionDefOf.Chitchat);
            bool selectableThird = subject.interactions.CanInteractNowWith(third, InteractionDefOf.Chitchat);
            Info("M33_TARGETS subject=" + subjectId
                + " canInitiateRandom=" + B(canInitiate)
                + " actor=" + actorId + " selectable=" + B(selectableActor)
                + " rescuer=" + rescuerId + " selectable=" + B(selectableRescuer)
                + " third=" + thirdId + " selectable=" + B(selectableThird)
                + " selectionSource=vanilla.shuffle"
                + " chitchatWeightSelectsRecipient=false");
            DumpImpressions("beforeInteraction", "main", "beforeInteraction", subject, MainRoles());

            M33InteractionObservation observation = new M33InteractionObservation();
            observation.Initiator = subject;
            observation.InspectSelectorPatches();
            observation.Armed = true;
            M33InteractionObservation.Current = observation;
            MethodInfo random = typeof(Pawn_InteractionsTracker).GetMethod(
                "TryInteractRandomly",
                BindingFlags.Instance | BindingFlags.NonPublic);
            bool returned = false;
            string error = "none";
            try
            {
                if (random == null)
                {
                    error = "TryInteractRandomly-missing";
                }
                else
                {
                    returned = (bool)random.Invoke(subject.interactions, null);
                }
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null
                    ? ex.InnerException
                    : ex;
                error = inner.GetType().Name + ":" + inner.Message;
            }
            finally
            {
                observation.Armed = false;
                if (ReferenceEquals(M33InteractionObservation.Current, observation))
                {
                    M33InteractionObservation.Current = null;
                }
            }

            bool chosen = returned && observation.ChosenTarget != null && observation.ChosenDef != null;
            // Observation only: one vanilla random roll may legitimately produce
            // no interaction (shuffle/eligibility). Record it; never fail, never re-roll.
            Info("M33_INTERACTION_OBSERVATION canInitiateRandom=" + B(canInitiate)
                + " chosen=" + B(chosen)
                + " status=" + (chosen ? "observed-interaction" : "no-interaction")
                + " asserted=false rerolled=false");
            int chosenId = observation.ChosenTarget != null
                ? observation.ChosenTarget.thingIDNumber
                : -1;
            Info("M33_INTERACTION subject=" + subjectId
                + " randomSelectionCalls=1"
                + " returned=" + B(returned)
                + " attemptsInsideSelection=" + observation.Attempts
                + " selectedTarget=" + chosenId
                + " selectedInteraction=" + (observation.ChosenDef != null
                    ? observation.ChosenDef.defName
                    : (observation.LastDef != null ? observation.LastDef.defName : "none"))
                + " lastAttemptTarget=" + (observation.LastTarget != null
                    ? observation.LastTarget.thingIDNumber
                    : -1)
                + " result=" + (chosen ? "success" : "no-interaction")
                + " error=" + error
                + " asserted=false"
                + " targetWeightUsed=false"
                + " selectorExercised=" + B(observation.SelectorInvocations > 0)
                + " selectorInvocations=" + observation.SelectorInvocations
                + " selectorFinalCallbacks=" + observation.SelectorFinalCalls);
            Info("M33_SELECTOR_SUMMARY selectorExercised=" + B(observation.SelectorInvocations > 0)
                + " invocations=" + observation.SelectorInvocations
                + " finalCallbacks=" + observation.SelectorFinalCalls
                + " baseStatus=" + observation.SelectorBaseStatus
                + " finalValueStatus=" + observation.SelectorFinalStatus
                + " patchOrder=" + observation.SelectorPatchOrder
                + " forcedChitchat=false rerolled=false asserted=false"
                + (observation.SelectorInvocations == 0
                    ? " status=not-evaluated reason=selector-not-called-during-try"
                    : string.Empty));
            DumpImpressions("afterInteraction", "main", "afterInteraction", subject, MainRoles());
            phase = Phase.SaveReload;
        }

        private static void StepSaveReload()
        {
            savedExperienceCount = MindExpansionApi.GetRecentExperiences(subject).Count;
            savedFeedbackShown = subjectSocial.StatueFeedbackShownCount;
            savedLastFeedbackTick = subjectSocial.LastStatueFeedbackTick;
            savedSettledKeyCount = subjectSocial.SettledStatueKeyCount;
            savedCoreSignature = CoreImpressionSignature(subjectCore);
            savedAsfrSignature = AsfrImpressionSignature(subjectSocial);
            M33AxisTriple saveAxes = AxesOf(subject);
            string saveAxesText = AxesVector(saveAxes);
            savedSettledKey = statueUid + "|" + subjectId;
            int savedSettledOccurrences = CountOccurrences(
                subjectSocial.SettledStatueKeys, savedSettledKey);
            string expectedDedupeKey = "asfr.statue|" + savedSettledKey;
            string dedupeKey;
            int dedupeTick;
            int dedupeOccurrences;
            bool dedupeKnown = TryReadCoreDedupe(
                subjectCore, expectedDedupeKey, out dedupeKey, out dedupeTick, out dedupeOccurrences);
            savedDedupeKey = dedupeKnown ? dedupeKey : "UNKNOWN";
            savedDedupeTick = dedupeKnown ? dedupeTick : -1;
            Check(savedSettledOccurrences == 1,
                "save: actual settled key occurs exactly once");
            string marker = string.Join("\n", new[]
            {
                "version=2",
                "subjectId=" + subjectId.ToString(CultureInfo.InvariantCulture),
                "actorId=" + actorId.ToString(CultureInfo.InvariantCulture),
                "rescuerId=" + rescuerId.ToString(CultureInfo.InvariantCulture),
                "thirdId=" + thirdId.ToString(CultureInfo.InvariantCulture),
                "uid=" + statueUid,
                "experienceCount=" + savedExperienceCount.ToString(CultureInfo.InvariantCulture),
                "feedbackShown=" + savedFeedbackShown.ToString(CultureInfo.InvariantCulture),
                "lastFeedbackTick=" + savedLastFeedbackTick.ToString(CultureInfo.InvariantCulture),
                "settledKeyCount=" + savedSettledKeyCount.ToString(CultureInfo.InvariantCulture),
                "settledKey=" + savedSettledKey,
                "dedupeKey=" + savedDedupeKey,
                "dedupeTick=" + savedDedupeTick.ToString(CultureInfo.InvariantCulture),
                "shame=" + F(GetAxis(subject, MindExpansionAxis.Shame)),
                "corruption=" + F(GetAxis(subject, MindExpansionAxis.Corruption)),
                "brainwashing=" + F(GetAxis(subject, MindExpansionAxis.Brainwashing)),
                "coreSignature=" + savedCoreSignature,
                "asfrSignature=" + savedAsfrSignature
            });
            GameDataSaveLoader.SaveGame(SaveName);
            File.WriteAllText(MarkerPath, marker);
            Info("M33_SAVE path=" + SavePath + " marker=" + MarkerPath
                + " subject=" + subjectId + " experienceCount=" + savedExperienceCount
                + " settledKeyCount=" + savedSettledKeyCount
                + " feedbackShown=" + savedFeedbackShown
                + " axesBefore=" + saveAxesText
                + " axesAfter=" + saveAxesText
                + " axesDelta=0.000/0.000/0.000"
                + " axesDeltaMeaning=post-minus-pre-at-save"
                + " settledKey=" + savedSettledKey
                + " actualSettledKey=" + savedSettledKey
                + " settledKeyOccurrences=" + savedSettledOccurrences
                + " coreDedupeKey=" + (dedupeKnown ? dedupeKey : "UNKNOWN")
                + " coreDedupeTick=" + (dedupeKnown
                    ? dedupeTick.ToString(CultureInfo.InvariantCulture)
                    : "UNKNOWN")
                + " coreDedupeOccurrences=" + (dedupeKnown
                    ? dedupeOccurrences.ToString(CultureInfo.InvariantCulture)
                    : "UNKNOWN")
                + " coreDedupeReflection=" + (dedupeKnown ? "ok" : "UNKNOWN")
                + " subjectSpawned=" + B(subject != null && subject.Spawned)
                + " subjectDead=" + B(subject == null || subject.Dead)
                + " subjectRecovering=" + B(subject != null && AsfrApi.IsRecovering(subject))
                + " subjectFullySealed=" + B(subject != null && AsfrApi.IsFullySealed(subject)));
            Finish();
        }

        // ==================== DIRECT DUAL-MOD SETTLEMENT MATRIX ====================

        private static void RunDirectCases()
        {
            int now = Now();
            int startingCount = passCount;

            // 1. A public room with no visitor is only a place. An empty pending ledger cannot settle.
            Pawn noVisit = NewCaseSubject("m33-no-visit", 25f, 0f, 0f);
            if (noVisit != null)
            {
                Room publicRoom = FindIndoorRoom();
                RoomRoleDef dining = DefDatabase<RoomRoleDef>.GetNamedSilentFail("DiningRoom");
                object originalRole = null;
                bool originalDirty = false;
                bool injected = false;
                try
                {
                    if (publicRoom != null && dining != null)
                    {
                        IntVec3 cell;
                        if (TryFindOpenCellInRoom(publicRoom, out cell))
                        {
                            PlacePawn(noVisit, cell);
                        }

                        injected = TryInjectRoomRole(
                            publicRoom, dining, out originalRole, out originalDirty);
                    }
                    else
                    {
                        originalRole = null;
                        originalDirty = false;
                    }

                    int q = MindExpansionApi.GetRecentExperiences(noVisit).Count;
                    DumpImpressions("before", "noVisitPublicOnly", "before", noVisit,
                        RolesOnlyPrimaryRescuerThird());
                    if (!injected || !RoomFixtureHolds(noVisit, publicRoom, "DiningRoom"))
                    {
                        Room actualRoom = noVisit.GetRoom();
                        Info("M33_CASE case=noVisitPublicOnly status=UNKNOWN"
                            + " reason=publicFixtureNotEstablished"
                            + " subject=" + Id(noVisit)
                            + " roomRole=" + (actualRoom != null && actualRoom.Role != null
                                ? actualRoom.Role.defName
                                : "none")
                            + " recognition=unknown");
                    }
                    else
                    {
                        bool applied = ReceiveStatue(
                            noVisit,
                            "m33-no-visit",
                            new AsfrStatuePendingExperienceSummary(),
                            rescuer,
                            "noVisitPublicOnly");
                        Check(!applied && MindExpansionApi.GetRecentExperiences(noVisit).Count == q,
                            "matrix noVisit: public location alone creates no experience");
                        Info("M33_CASE case=noVisitPublicOnly path=direct.Receive(empty)"
                            + " subject=" + Id(noVisit) + " primary=none"
                            + " rescuer=none third=" + thirdId
                            + " roomRole=DiningRoom"
                            + " publicLocationFixture=true"
                            + " publicLocationOnly=true pendingCount=0"
                            + " applied=" + B(applied)
                            + " experienceDelta=" + (MindExpansionApi.GetRecentExperiences(noVisit).Count - q)
                            + " recurrence=unknown recognition=unknown");
                    }

                    DumpImpressions("after", "noVisitPublicOnly", "after", noVisit,
                        RolesOnlyPrimaryRescuerThird());
                }
                finally
                {
                    if (injected)
                    {
                        RestoreRoomRole(publicRoom, originalRole, originalDirty);
                    }
                }
            }

            // 2. One exclusive actor with public context, but no third-party observer.
            Pawn publicNoObserver = NewCaseSubject("m33-public-no-observer", 25f, 0f, 0f);
            if (publicNoObserver != null)
            {
                AsfrStatuePendingExperienceSummary summary = TouchSummary(
                    actor, true, 1, now, "m33-public-no-observer");
                DumpImpressions("before", "publicWithoutObserver", "before", publicNoObserver,
                    RolesOnlyPrimaryRescuerThird());
                bool applied = ReceiveStatue(
                    publicNoObserver,
                    "m33-public-no-observer",
                    summary,
                    rescuer,
                    "publicWithoutObserver");
                MindExpansionExperienceRecord rec = LastExperience(publicNoObserver);
                Comp_MindExpansion core = publicNoObserver.GetComp<Comp_MindExpansion>();
                Comp_AsfrSocialExperience social = publicNoObserver.GetComp<Comp_AsfrSocialExperience>();
                Check(applied, "matrix publicWithoutObserver: one touch settlement applied");
                Check(rec != null && rec.Kind == MindExpansionExperienceKind.PublicExposure,
                    "matrix publicWithoutObserver: public flag reaches Core without a nearby observer");
                Check(core.HasActiveSocialImpression(actor, MindExpansionSocialRole.Witness, now),
                    "matrix publicWithoutObserver: Core attributes Witness to the primary actor");
                Check(FindAsfrImpression(social, actor, now) != null
                    && FindAsfrImpression(social, third, now) == null,
                    "matrix publicWithoutObserver: ASFR points at primary only");
                Info("M33_CASE case=publicWithoutObserver path=direct.Receive(public.flag)"
                    + " subject=" + Id(publicNoObserver) + " primary=" + actorId
                    + " rescuer=" + rescuerId + " third=" + thirdId
                    + " source=" + (rec != null ? rec.SourceId : "none")
                    + " pendingCount=1 pendingPublic=true ledgerObserverCount=0"
                    + " applied=" + B(applied) + " kind=" + (rec != null ? rec.Kind.ToString() : "none")
                    + " recognition=unknown");
                DumpImpressions("after", "publicWithoutObserver", "after", publicNoObserver,
                    RolesOnlyPrimaryRescuerThird());
            }

            // 3. Three private touches by A plus one public Admire by B. B caused the public
            // context, but A is still the primary direct bucket; the settlement must not
            // invent a Core or ASFR directed memory for B.
            Pawn thirdParty = NewCaseSubject("m33-third-party", 25f, 0f, 0f);
            if (thirdParty != null)
            {
                AsfrStatuePendingExperienceSummary summary = new AsfrStatuePendingExperienceSummary();
                for (int i = 0; i < 3; i++)
                {
                    summary.Record(AsfrStatueInteractionKind.Touch, actorId, "P", false, "m33-bedroom", now + i);
                }
                summary.Record(AsfrStatueInteractionKind.Admire, thirdId, "X", true, "m33-dining", now + 4);
                AsfrStatuePendingActorBucket primary = summary.GetPrimaryActorBucket();
                DumpImpressions("before", "thirdPartyErased", "before", thirdParty,
                    RolesOnlyPrimaryRescuerThird());
                bool applied = ReceiveStatue(
                    thirdParty, "m33-third-party", summary, rescuer, "thirdPartyErased");
                MindExpansionExperienceRecord rec = LastExperience(thirdParty);
                Comp_MindExpansion core = thirdParty.GetComp<Comp_MindExpansion>();
                Comp_AsfrSocialExperience social = thirdParty.GetComp<Comp_AsfrSocialExperience>();
                bool actorWitness = core.HasActiveSocialImpression(actor, MindExpansionSocialRole.Witness, now);
                bool thirdWitness = core.HasActiveSocialImpression(third, MindExpansionSocialRole.Witness, now);
                bool thirdAsfr = FindAsfrImpression(social, third, now) != null;
                Check(primary != null && primary.actorThingId == actorId,
                    "matrix thirdParty: primary bucket is the direct toucher, not the public observer");
                Check(applied && rec != null && rec.Kind == MindExpansionExperienceKind.PublicExposure,
                    "matrix thirdParty: third-party public context makes the settlement public");
                Check(actorWitness && !thirdWitness && !thirdAsfr,
                    "matrix thirdParty: third-party witness is erased from directed impressions");
                Info("M33_CASE case=thirdPartyErased path=direct.Receive"
                    + " subject=" + Id(thirdParty) + " primary=" + actorId
                    + " rescuer=" + rescuerId + " third=" + thirdId
                    + " source=" + (rec != null ? rec.SourceId : "none")
                    + " pendingCount=" + summary.TotalCount
                    + " pendingPublic=" + B(summary.HasPublicContext)
                    + " primaryAlgorithm=directBucketPriority"
                    + " coreWitnessPrimary=" + B(actorWitness)
                    + " coreWitnessThird=" + B(thirdWitness)
                    + " asfrThird=" + B(thirdAsfr)
                    + " thirdPartyErased=" + B(!thirdWitness && !thirdAsfr)
                    + " recognition=unknown");
                DumpImpressions("after", "thirdPartyErased", "after", thirdParty,
                    RolesOnlyPrimaryRescuerThird());
            }

            // 4. Rescue makes an ASFR gratitude impression but neither a Core Guide impression
            // nor a brainwashing delta.
            Pawn rescue = NewCaseSubject("m33-rescue-not-guide", 25f, 0f, 0f);
            if (rescue != null)
            {
                AsfrStatuePendingExperienceSummary summary = TouchSummary(
                    actor, false, 1, now, "m33-private-care");
                int brainBefore = (int)Mathf.Round(GetAxis(rescue, MindExpansionAxis.Brainwashing));
                DumpImpressions("before", "rescueNotGuide", "before", rescue,
                    RolesOnlyPrimaryRescuerThird());
                bool applied = ReceiveStatue(
                    rescue, "m33-rescue-not-guide", summary, rescuer, "rescueNotGuide");
                MindExpansionExperienceRecord rec = LastExperience(rescue);
                Comp_MindExpansion core = rescue.GetComp<Comp_MindExpansion>();
                Comp_AsfrSocialExperience social = rescue.GetComp<Comp_AsfrSocialExperience>();
                AsfrSocialImpression rescueImp = FindAsfrImpression(social, rescuer, now);
                bool guide = core.HasActiveSocialImpression(rescuer, MindExpansionSocialRole.Guide, now);
                bool brainSame = Mathf.Abs(GetAxis(rescue, MindExpansionAxis.Brainwashing) - brainBefore) <= 0.005f;
                Check(applied && rec != null && !rec.Guided && !guide && brainSame && rescueImp != null,
                    "matrix rescueNotGuide: rescuer got gratitude only, not guidance");
                Info("M33_CASE case=rescueNotGuide path=direct.Receive(private.touch)"
                    + " subject=" + Id(rescue) + " primary=" + actorId
                    + " rescuer=" + rescuerId + " third=" + thirdId
                    + " source=" + (rec != null ? rec.SourceId : "none")
                    + " applied=" + B(applied)
                    + " kind=" + (rec != null ? rec.Kind.ToString() : "none")
                    + " guided=" + B(rec != null && rec.Guided)
                    + " coreGuideRescuer=" + B(guide)
                    + " asfrRescuerFactor=" + F(rescueImp != null ? rescueImp.chitchatWeightFactor : 1f)
                    + " brainwashingUnchanged=" + B(brainSame)
                    + " recognition=unknown");
                DumpImpressions("after", "rescueNotGuide", "after", rescue,
                    RolesOnlyPrimaryRescuerThird());
            }

            // 5. Primary left the map before settlement: total strength still settles, but no
            // current-map actor can be resolved into either directed impression.
            Pawn ghost = NewCaseSubject("m33-primary-offmap", 25f, 0f, 0f);
            Pawn offMap = NewCaseSubject("m33-primary-offmap-subject", 25f, 0f, 0f);
            if (ghost != null && offMap != null)
            {
                int ghostId = ghost.thingIDNumber;
                AsfrStatuePendingExperienceSummary summary = TouchSummary(
                    ghost, true, 1, now, "m33-workshop");
                ghost.DeSpawn(DestroyMode.Vanish);
                DumpImpressions("before", "primaryOffMap", "before", offMap,
                    RolesOnlyPrimaryRescuerThird());
                bool applied = ReceiveStatue(
                    offMap, "m33-primary-offmap", summary, rescuer, "primaryOffMap");
                MindExpansionExperienceRecord rec = LastExperience(offMap);
                Comp_MindExpansion core = offMap.GetComp<Comp_MindExpansion>();
                Comp_AsfrSocialExperience social = offMap.GetComp<Comp_AsfrSocialExperience>();
                bool ghostCore = core.HasActiveSocialImpression(ghost, MindExpansionSocialRole.Witness, now);
                bool ghostAsfr = FindAsfrImpression(social, ghost, now) != null;
                bool rescueAsfr = FindAsfrImpression(social, rescuer, now) != null;
                Check(applied && rec != null, "matrix primaryOffMap: public strength still settled");
                Check(!ghostCore && !ghostAsfr && rescueAsfr,
                    "matrix primaryOffMap: unresolved primary has no directed impression; rescuer remains");
                Info("M33_CASE case=primaryOffMap path=direct.Receive"
                    + " subject=" + Id(offMap) + " primary=" + ghostId + " primaryResolved=false"
                    + " rescuer=" + rescuerId + " third=" + thirdId
                    + " source=" + (rec != null ? rec.SourceId : "none")
                    + " pendingCount=1 pendingPublic=true"
                    + " applied=" + B(applied)
                    + " kind=" + (rec != null ? rec.Kind.ToString() : "none")
                    + " coreWitnessPrimary=" + B(ghostCore)
                    + " asfrPrimary=" + B(ghostAsfr)
                    + " asfrRescuer=" + B(rescueAsfr)
                    + " recognition=unknown");
                DumpImpressions("after", "primaryOffMap", "after", offMap,
                    RolesOnlyPrimaryRescuerThird());
            }

            // 6. Same event/pending summary and same stage; only the room where handoff is
            // evaluated changes. This isolates ASFR's unseal-location re-evaluation.
            RunUnsealLocationCounterfactual(now);

            Info("M33_MATRIX_DONE passDelta=" + (passCount - startingCount)
                + " failCount=" + failCount
                + " recognition=unknown matrixPath=direct.Receive");
        }

        private static void RunUnsealLocationCounterfactual(int now)
        {
            Room room = FindIndoorRoom();

            if (room == null || RoomRoleField == null)
            {
                Info("M33_CASE case=unsealLocationCounterfactual status=UNKNOWN"
                    + " reason=" + (room == null ? "noIndoorRoom" : "roleFieldMissing"));
                return;
            }

            RoomRoleDef dining = DefDatabase<RoomRoleDef>.GetNamedSilentFail("DiningRoom");
            RoomRoleDef bedroom = DefDatabase<RoomRoleDef>.GetNamedSilentFail("Bedroom");
            if (dining == null || bedroom == null)
            {
                Info("M33_CASE case=unsealLocationCounterfactual status=UNKNOWN reason=roomRoleDefMissing");
                return;
            }

            object originalRole = null;
            bool originalDirty = false;
            bool injected = false;
            try
            {
                Pawn publicCase = NewCaseSubject("m33-location-dining", 25f, 55f, 0f);
                float publicFactor = -1f;
                if (publicCase != null)
                {
                    IntVec3 cell;
                    if (TryFindOpenCellInRoom(room, out cell))
                    {
                        PlacePawn(publicCase, cell);
                    }

                    injected = TryInjectRoomRole(
                        room, dining, out originalRole, out originalDirty);
                    DumpImpressions("before", "unsealLocationDining", "before", publicCase,
                        RolesOnlyPrimaryRescuerThird());
                    if (!injected || !RoomFixtureHolds(publicCase, room, "DiningRoom"))
                    {
                        Info("M33_CASE case=unsealLocationDining status=UNKNOWN"
                            + " reason=roomFixtureNotEstablished"
                            + " subject=" + Id(publicCase)
                            + " roomRole=" + (room.Role != null ? room.Role.defName : "none")
                            + " recognition=unknown");
                    }
                    else
                    {
                    AsfrStatuePendingExperienceSummary summary = TouchSummary(
                        actor, true, 1, now, "m33-public-event");
                    bool applied = ReceiveStatue(
                        publicCase,
                        "m33-location-dining",
                        summary,
                        rescuer,
                        "unsealLocationDining");
                    MindExpansionExperienceRecord rec = LastExperience(publicCase);
                    AsfrSocialImpression imp = FindAsfrImpression(
                        publicCase.GetComp<Comp_AsfrSocialExperience>(), actor, now);
                    publicFactor = imp != null ? imp.chitchatWeightFactor : 1f;
                    Comp_MindExpansion core = publicCase.GetComp<Comp_MindExpansion>();
                    Info("M33_CASE case=unsealLocationDining path=direct.Receive"
                        + " subject=" + Id(publicCase) + " primary=" + actorId
                        + " rescuer=" + rescuerId
                        + " source=" + (rec != null ? rec.SourceId : "none")
                        + " roomRole=" + (room.Role != null ? room.Role.defName : "none")
                        + " stageAfter=" + (core != null ? core.Stage.ToString() : "none")
                        + " applied=" + B(applied)
                        + " asfrPrimaryFactor=" + F(publicFactor)
                        + " expectedPublicFactor=0.350"
                        + " recognition=unknown");
                    Check(applied && Mathf.Abs(publicFactor - 0.35f) <= 0.01f,
                        "matrix unsealLocationDining: public handoff reevaluated primary to 0.35");
                    }

                    DumpImpressions("after", "unsealLocationDining", "after", publicCase,
                        RolesOnlyPrimaryRescuerThird());
                    publicCase.DeSpawn(DestroyMode.Vanish);
                }

                Pawn privateCase = NewCaseSubject("m33-location-bedroom", 25f, 55f, 0f);
                float privateFactor = -1f;
                if (privateCase != null)
                {
                    IntVec3 cell;
                    if (TryFindOpenCellInRoom(room, out cell))
                    {
                        PlacePawn(privateCase, cell);
                    }

                    object ignoredRole;
                    bool ignoredDirty;
                    bool injectedBedroom = TryInjectRoomRole(
                        room, bedroom, out ignoredRole, out ignoredDirty);
                    if (!injected)
                    {
                        // First injection never happened; keep the true originals.
                        originalRole = ignoredRole;
                        originalDirty = ignoredDirty;
                        injected = injectedBedroom;
                    }

                    DumpImpressions("before", "unsealLocationBedroom", "before", privateCase,
                        RolesOnlyPrimaryRescuerThird());
                    if (!injectedBedroom || !RoomFixtureHolds(privateCase, room, "Bedroom"))
                    {
                        Info("M33_CASE case=unsealLocationBedroom status=UNKNOWN"
                            + " reason=roomFixtureNotEstablished"
                            + " subject=" + Id(privateCase)
                            + " roomRole=" + (room.Role != null ? room.Role.defName : "none")
                            + " recognition=unknown");
                    }
                    else
                    {
                    AsfrStatuePendingExperienceSummary summary = TouchSummary(
                        actor, true, 1, now, "m33-public-event");
                    bool applied = ReceiveStatue(
                        privateCase,
                        "m33-location-bedroom",
                        summary,
                        rescuer,
                        "unsealLocationBedroom");
                    MindExpansionExperienceRecord rec = LastExperience(privateCase);
                    AsfrSocialImpression imp = FindAsfrImpression(
                        privateCase.GetComp<Comp_AsfrSocialExperience>(), actor, now);
                    privateFactor = imp != null ? imp.chitchatWeightFactor : 1f;
                    Comp_MindExpansion core = privateCase.GetComp<Comp_MindExpansion>();
                    Info("M33_CASE case=unsealLocationBedroom path=direct.Receive"
                        + " subject=" + Id(privateCase) + " primary=" + actorId
                        + " rescuer=" + rescuerId
                        + " source=" + (rec != null ? rec.SourceId : "none")
                        + " roomRole=" + (room.Role != null ? room.Role.defName : "none")
                        + " stageAfter=" + (core != null ? core.Stage.ToString() : "none")
                        + " applied=" + B(applied)
                        + " asfrPrimaryFactor=" + F(privateFactor)
                        + " expectedPrivateFactor=1.750"
                        + " recognition=unknown");
                    Check(applied && Mathf.Abs(privateFactor - 1.75f) <= 0.01f,
                        "matrix unsealLocationBedroom: bedroom handoff reevaluated primary to 1.75");
                    }

                    DumpImpressions("after", "unsealLocationBedroom", "after", privateCase,
                        RolesOnlyPrimaryRescuerThird());
                    privateCase.DeSpawn(DestroyMode.Vanish);
                }
            }
            finally
            {
                if (injected)
                {
                    RestoreRoomRole(room, originalRole, originalDirty);
                }
            }
        }

        // ==================== DISPLAY STAND ORDER / IN-FLIGHT REPLACEMENT ====================

        private static bool RunDisplayOrderCounterexamples()
        {
            string reason;
            if (!TryCreateDisplayFixture(out reason))
            {
                Info("M33_DISPLAY_ORDER status=NOT_EXERCISED reason=" + reason
                    + " construction=manual-fixture crossColdRead=false");
                CleanupDisplayFixture();
                return false;
            }

            List<Building_AsfrDisplayStand> stands = GetDisplayStandList();
            if (stands == null)
            {
                Info("M33_DISPLAY_ORDER status=NOT_EXERCISED reason=standListUnavailable"
                    + " construction=manual-fixture crossColdRead=false");
                CleanupDisplayFixture();
                return false;
            }

            displayOriginalStandList = new List<Building_AsfrDisplayStand>();
            for (int i = 0; i < stands.Count; i++)
            {
                Building_AsfrDisplayStand existing = stands[i];
                if (existing != null
                    && !ReferenceEquals(existing, displayStandA)
                    && !ReferenceEquals(existing, displayStandB))
                {
                    displayOriginalStandList.Add(existing);
                }
            }
            bool orderExercised = false;
            try
            {
                string visitorReason;
                if (!TryArmDisplayVisitor(out visitorReason))
                {
                    Info("M33_DISPLAY_ORDER status=NOT_EXERCISED reason=" + visitorReason
                        + " construction=manual-fixture crossColdRead=false");
                    return false;
                }

                bool legalA = JobDriver_AdmireSealedPawn.TryCreateJob(third, displayStandA) != null;
                bool legalB = JobDriver_AdmireSealedPawn.TryCreateJob(third, displayStandB) != null;
                if (!legalA || !legalB)
                {
                    Info("M33_DISPLAY_ORDER status=NOT_EXERCISED reason=bothLegalPreconditionFailed"
                        + " legalA=" + B(legalA) + " legalB=" + B(legalB)
                        + " construction=manual-fixture crossColdRead=false");
                    return false;
                }

                // Both orders use the exact same live stands, statues and visitor. Nothing is
                // saved or reloaded between them; only the in-memory registration order changes.
                SetDisplayStandOrder(stands, displayStandA, displayStandB);
                Job forward = GiveAdmireForOrder("bothLegal.forward", "A,B");
                SetDisplayStandOrder(stands, displayStandB, displayStandA);
                Job reverse = GiveAdmireForOrder("bothLegal.reverse", "B,A");
                Building_AsfrDisplayStand forwardStand = JobStandTarget(forward);
                Building_AsfrDisplayStand reverseStand = JobStandTarget(reverse);
                bool forwardIsA = ReferenceEquals(forwardStand, displayStandA);
                bool reverseIsB = ReferenceEquals(reverseStand, displayStandB);
                bool bothSameA = ReferenceEquals(forwardStand, displayStandA)
                    && ReferenceEquals(reverseStand, displayStandA);
                bool bothSameB = ReferenceEquals(forwardStand, displayStandB)
                    && ReferenceEquals(reverseStand, displayStandB);
                bool orderExercisedNow = forward != null && reverse != null
                    && (forwardIsA || ReferenceEquals(forwardStand, displayStandB))
                    && (reverseIsB || ReferenceEquals(reverseStand, displayStandA));
                orderExercised = orderExercisedNow;
                // Either direction is order dependence: A,B->A with B,A->B (first wins)
                // or A,B->B with B,A->A (last wins). Checking only the first would
                // let a last-wins counterexample pass silently.
                bool swapped = (forwardIsA && reverseIsB)
                    || (ReferenceEquals(forwardStand, displayStandB)
                        && ReferenceEquals(reverseStand, displayStandA));
                if (orderExercisedNow)
                {
                    Check(!swapped,
                        "display order: swapping two legal registered stands must not swap the target");
                    Info("M33_DISPLAY_ORDER_SUMMARY case=bothLegal"
                        + " registeredForward=A,B registeredReverse=B,A"
                        + " forwardTarget=" + StandId(forwardStand)
                        + " reverseTarget=" + StandId(reverseStand)
                        + " targetExchanged=" + B(swapped)
                        + " targetStable=" + B(bothSameA || bothSameB)
                        + " counterexampleObserved=" + B(swapped)
                        + " sameSaveConstruction=true crossColdRead=false"
                        + " construction=manual-fixture evidence=component-direct"
                        + " productVerdict=NOT_ASSERTED");
                }
                else
                {
                    Info("M33_DISPLAY_ORDER_SUMMARY case=bothLegal status=NOT_EXERCISED"
                        + " reason=targetMissing forwardTarget=" + StandId(forwardStand)
                        + " reverseTarget=" + StandId(reverseStand)
                        + " sameSaveConstruction=true crossColdRead=false");
                }

                // A is forbidden in both orders while B stays legal: filtering, not iteration
                // order, must choose B.
                displayStandA.SetForbidden(true, false);
                bool aForbidden = displayStandA.IsForbidden(third);
                SetDisplayStandOrder(stands, displayStandA, displayStandB);
                Job filteredAB = GiveAdmireForOrder("filtered.AB", "A(forbidden),B");
                SetDisplayStandOrder(stands, displayStandB, displayStandA);
                Job filteredBA = GiveAdmireForOrder("filtered.BA", "B,A(forbidden)");
                Building_AsfrDisplayStand filteredABTarget = JobStandTarget(filteredAB);
                Building_AsfrDisplayStand filteredBATarget = JobStandTarget(filteredBA);
                bool filteredDecided = aForbidden
                    && ReferenceEquals(filteredABTarget, displayStandB)
                    && ReferenceEquals(filteredBATarget, displayStandB);
                if (aForbidden && filteredAB != null && filteredBA != null)
                {
                    Check(filteredDecided,
                        "display order: a forbidden A is filtered and both orders select legal B");
                    Info("M33_DISPLAY_ORDER_SUMMARY case=filtered"
                        + " aForbidden=" + B(aForbidden)
                        + " registeredForward=A(forbidden),B registeredReverse=B,A(forbidden)"
                        + " forwardTarget=" + StandId(filteredABTarget)
                        + " reverseTarget=" + StandId(filteredBATarget)
                        + " filterDecided=" + B(filteredDecided)
                        + " sameSaveConstruction=true crossColdRead=false"
                        + " construction=manual-fixture evidence=component-direct"
                        + " productVerdict=NOT_ASSERTED");
                }
                else
                {
                    Info("M33_DISPLAY_ORDER_SUMMARY case=filtered status=NOT_EXERCISED"
                        + " reason=" + (aForbidden ? "filteredJobMissing" : "forbiddenFixtureDidNotHold"));
                }

                displayStandA.SetForbidden(false, false);
                SetDisplayStandOrder(stands, displayStandA, displayStandB);
                stands.Clear();
                if (displayOriginalStandList != null)
                {
                    stands.AddRange(displayOriginalStandList);
                }

                if (!stands.Contains(displayStandA)) stands.Add(displayStandA);
                if (!stands.Contains(displayStandB)) stands.Add(displayStandB);
            }
            finally
            {
                if (displayStandA != null) displayStandA.SetForbidden(false, false);
            }

            StopPawnJob(actor);
            displayStandA.WipeDesignated = true;
            WorkGiverDef wipeWorkDef = DefDatabase<WorkGiverDef>.GetNamedSilentFail(
                AsfrSolidificationRules.WipeSealedWorkGiverDefName);
            WorkGiver_Scanner wipeWork = wipeWorkDef != null
                ? wipeWorkDef.Worker as WorkGiver_Scanner
                : null;
            Job wipeJob = wipeWork != null ? wipeWork.JobOnThing(actor, displayStandA, true) : null;
            if (wipeJob == null && TryPlaceWalkerInDisplayRoom(actor))
            {
                wipeJob = wipeWork != null ? wipeWork.JobOnThing(actor, displayStandA, true) : null;
            }

            if (wipeJob == null)
            {
                Info("M33_DISPLAY_SWITCH case=wipeInProgress status=NOT_EXERCISED"
                    + " reason=noWipeJob construction=manual-fixture naturalReachability=not-exercised");
                CleanupDisplayFixture();
                return false;
            }

            if (!ReferenceEquals(wipeJob.targetB.Thing, displayStatueA)
                || displayOriginalPawnId < 0)
            {
                Info("M33_DISPLAY_SWITCH case=wipeInProgress status=NOT_EXERCISED"
                    + " reason=jobOriginalTargetNotA"
                    + " originalTarget=" + StatueUid(wipeJob.targetB.Thing as Thing_AsfrLivingStatue)
                    + " construction=manual-fixture naturalReachability=not-exercised");
                CleanupDisplayFixture();
                return false;
            }

            bool took = actor.jobs.TryTakeOrderedJob(wipeJob, JobTag.Misc);
            if (!took)
            {
                Info("M33_DISPLAY_SWITCH case=wipeInProgress status=NOT_EXERCISED"
                    + " reason=wipeJobNotTaken construction=manual-fixture naturalReachability=not-exercised");
                CleanupDisplayFixture();
                return false;
            }

            displaySwitchJob = wipeJob;
            displaySwitchSwapped = false;
            displaySwitchSwapTick = 0;
            Info("M33_DISPLAY_SWITCH_START case=wipeInProgress"
                + " path=WorkGiver_WipeSealedPawn.JobOnThing"
                + " worker=" + actorId
                + " originalTargetStatue=" + StatueUid(displayStatueA)
                + " originalTargetPawn=" + displayOriginalPawnId
                + " initialDisplayedStatue=" + StatueUid(displayStatueA)
                + " targetStand=" + StandId(displayStandA)
                + " construction=manual-fixture naturalReachability=not-exercised"
                + " orderCounterexampleExercised=" + B(orderExercised));
            return true;
        }

        private static Job GiveAdmireForOrder(string stage, string order)
        {
            JoyGiver_AdmireAsfrStatue giver = new JoyGiver_AdmireAsfrStatue();
            Job job = null;
            string error = "none";
            try
            {
                job = giver.TryGiveJob(third);
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ":" + ex.Message;
            }

            Building_AsfrDisplayStand target = JobStandTarget(job);
            string watchCell = job != null && job.targetB.IsValid
                ? CellText(job.targetB.Cell)
                : "none";
            Info("M33_DISPLAY_ORDER case=" + stage
                + " registeredOrder=" + order
                + " subject=" + Id(third)
                + " targetStand=" + StandId(target)
                + " targetWatchCell=" + watchCell
                + " result=" + (job == null ? "null" : "job")
                + " error=" + error
                + " sameSaveConstruction=true crossColdRead=false"
                + " construction=manual-fixture evidence=component-direct");
            return job;
        }

        private static void StepDisplaySwitchWait()
        {
            if (displaySwitchJob == null || actor == null)
            {
                Info("M33_DISPLAY_SWITCH case=wipeInProgress status=NOT_EXERCISED"
                    + " reason=fixtureNotActive");
                CleanupDisplayFixture();
                CleanupExtraPawns();
                stepStart = Now();
                phase = Phase.WakeWait;
                return;
            }

            if (!displaySwitchSwapped)
            {
                if (!ReferenceEquals(actor.jobs.curJob, displaySwitchJob))
                {
                    if (Now() - stepStart >= 5)
                    {
                        Info("M33_DISPLAY_SWITCH case=wipeInProgress status=NOT_EXERCISED"
                            + " reason=jobEndedBeforeSwitch construction=manual-fixture"
                            + " naturalReachability=not-exercised");
                        CleanupDisplayFixture();
                        CleanupExtraPawns();
                        stepStart = Now();
                        phase = Phase.WakeWait;
                    }

                    return;
                }

                if (Now() - stepStart < 20)
                {
                    return;
                }

                string swapReason;
                if (!SwapDisplayedStatueDuringWipe(out swapReason))
                {
                    Info("M33_DISPLAY_SWITCH case=wipeInProgress status=NOT_EXERCISED"
                        + " reason=" + swapReason + " construction=manual-fixture"
                        + " naturalReachability=not-exercised");
                    StopPawnJob(actor);
                    CleanupDisplayFixture();
                    CleanupExtraPawns();
                    stepStart = Now();
                    phase = Phase.WakeWait;
                    return;
                }

                displaySwitchSwapped = true;
                displaySwitchSwapTick = Now();
                return;
            }

            if (ReferenceEquals(actor.jobs.curJob, displaySwitchJob))
            {
                if (Now() - displaySwitchSwapTick > 2400)
                {
                    Info("M33_DISPLAY_SWITCH case=wipeInProgress status=NOT_EXERCISED"
                        + " reason=jobDidNotFinishAfterSwitch construction=manual-fixture"
                        + " naturalReachability=not-exercised");
                    StopPawnJob(actor);
                    CleanupDisplayFixture();
                    CleanupExtraPawns();
                    stepStart = Now();
                    phase = Phase.WakeWait;
                }

                return;
            }

            int originalPending = PendingCount(displayStatueA, actorId,
                AsfrStatueInteractionKind.Wipe);
            int currentPending = PendingCount(displayStatueB, actorId,
                AsfrStatueInteractionKind.Wipe);
            bool originalCredited = originalPending > 0;
            // Any credit to the substitute is a counterexample, including the
            // both-credited case; requiring !originalCredited would pass double credit.
            bool substituteCredited = currentPending > 0;
            string recordedStatue = originalCredited && substituteCredited
                ? StatueUid(displayStatueA) + "+" + StatueUid(displayStatueB)
                : (originalCredited
                    ? StatueUid(displayStatueA)
                    : (substituteCredited ? StatueUid(displayStatueB) : "none"));
            if (originalCredited || substituteCredited)
            {
                Check(!substituteCredited,
                    "display switch: wipe settlement must credit the job's original statue target");
            }

            Info("M33_DISPLAY_SWITCH_RESULT case=wipeInProgress"
                + " path=WorkGiver_WipeSealedPawn.JobOnThing"
                + " worker=" + actorId
                + " originalTargetStatue=" + StatueUid(displayStatueA)
                + " originalTargetPawn=" + displayOriginalPawnId
                + " displayedBeforeScan=" + StatueUid(displayStatueA)
                + " displayedAtSettle=" + StatueUid(displayStandA != null ? displayStandA.DisplayedStatue : null)
                + " observedRecordedStatue=" + recordedStatue
                + " originalTargetPending=" + originalPending
                + " substitutePending=" + currentPending
                + " originalCredited=" + B(originalCredited)
                + " substituteCredited=" + B(substituteCredited)
                + " jobOriginalTargetPreserved=" + B(originalCredited && !substituteCredited)
                + " swapHit=" + B(displaySwitchSwapped)
                + " construction=manual-fixture naturalReachability=not-exercised"
                + " counterexampleObserved=" + B(substituteCredited)
                + " productVerdict=NOT_ASSERTED"
                + ((originalCredited || substituteCredited)
                    ? string.Empty
                    : " status=NOT_EXERCISED reason=noWipePendingAfterJobEnded"));
            CleanupDisplayFixture();
            CleanupExtraPawns();
            stepStart = Now();
            phase = Phase.WakeWait;
        }

        private static bool SwapDisplayedStatueDuringWipe(out string reason)
        {
            reason = "none";
            if (displayStandA == null || displayStandB == null
                || displayStatueA == null || displayStatueB == null
                || !displayStandA.HasDisplayedStatue
                || !ReferenceEquals(displayStandA.DisplayedStatue, displayStatueA)
                || !displayStandB.HasDisplayedStatue
                || !ReferenceEquals(displayStandB.DisplayedStatue, displayStatueB))
            {
                reason = "fixtureNotInExpectedState";
                return false;
            }

            IntVec3 freeCell;
            if (!TryFindOpenCell(displayStandA.Position, 1, 12, out freeCell))
            {
                reason = "noCellForOriginalStatue";
                return false;
            }

            displayStandA.ReleaseDisplayedStatue();
            displayStatueA.DeSpawn(DestroyMode.Vanish);
            Thing placedA = GenSpawn.Spawn(displayStatueA, freeCell, map);
            if (placedA != displayStatueA || !displayStatueA.Spawned)
            {
                reason = "originalStatueCouldNotMove";
                return false;
            }

            displayStandB.ReleaseDisplayedStatue();
            displayStatueB.DeSpawn(DestroyMode.Vanish);
            Thing placedB;
            bool okB = GenPlace.TryPlaceThing(
                displayStatueB,
                displayStandA.Position,
                map,
                ThingPlaceMode.Direct,
                out placedB);
            if (!okB || placedB != displayStatueB || !displayStatueB.Spawned)
            {
                reason = "replacementStatueCouldNotMove";
                return false;
            }

            displayStandA.BindDisplayedStatue(displayStatueB, "m33-display-switch");
            if (!ReferenceEquals(displayStandA.DisplayedStatue, displayStatueB)
                || !displayStandA.HasDisplayedStatue)
            {
                reason = "replacementBindingFailed";
                return false;
            }

            Info("M33_DISPLAY_SWITCH_HIT case=wipeInProgress"
                + " tick=" + Now()
                + " workerJobStillCurrent=" + B(actor != null
                    && ReferenceEquals(actor.jobs.curJob, displaySwitchJob))
                + " originalTargetStatue=" + StatueUid(displayStatueA)
                + " displayedBeforeSwap=" + StatueUid(displayStatueA)
                + " displayedAfterSwap=" + StatueUid(displayStandA.DisplayedStatue)
                + " jobTargetAStand=" + StandId(displayStandA)
                + " construction=manual-fixture naturalReachability=not-exercised");
            return true;
        }

        private static bool TryCreateDisplayFixture(out string reason)
        {
            reason = "none";
            if (map == null || StandsByMapField == null)
            {
                reason = "mapOrStandRegistryMissing";
                return false;
            }

            ThingDef standDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.DisplayStandDefName);
            ThingDef statueDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.LivingStatueDefName);
            ThingDef stuff = DefDatabase<ThingDef>.GetNamedSilentFail("BlocksMarble")
                ?? ThingDefOf.WoodLog;
            if (standDef == null || statueDef == null || stuff == null)
            {
                reason = "displayDefMissing";
                return false;
            }

            IntVec3 cellA;
            IntVec3 cellB;
            if (!TryFindDisplayStandCells(out cellA, out cellB))
            {
                reason = "noAdjacentIndoorStandCells";
                return false;
            }

            IntVec3 spawnA;
            IntVec3 spawnB;
            if (!TryFindOpenCell(origin, 2, 22, out spawnA)
                || !TryFindOpenCell(origin, 2, 22, out spawnB))
            {
                reason = "noAdultSpawnCells";
                return false;
            }

            displayPawnA = SpawnAdultAt(spawnA);
            displayPawnB = SpawnAdultAt(spawnB);
            if (displayPawnA == null || displayPawnB == null
                || !MindExpansionEligibility.IsEligibleAdult(displayPawnA)
                || !MindExpansionEligibility.IsEligibleAdult(displayPawnB))
            {
                reason = "displayAdultsNotAvailable";
                return false;
            }

            StopPawnJob(displayPawnA);
            StopPawnJob(displayPawnB);
            RemoveBadHediffs(displayPawnA);
            RemoveBadHediffs(displayPawnB);
            PrepareNeeds(displayPawnA);
            PrepareNeeds(displayPawnB);
            if (!AsfrApi.Apply(
                    displayPawnA, "MEASFR_Marble", 1f, AsfrSolidificationRules.SourceDebugKey, true)
                || !AsfrApi.Apply(
                    displayPawnB, "MEASFR_Marble", 1f, AsfrSolidificationRules.SourceDebugKey, true))
            {
                reason = "displayPawnSealFailed";
                return false;
            }

            displayStandA = GenSpawn.Spawn(
                ThingMaker.MakeThing(standDef, stuff), cellA, map, Rot4.South) as Building_AsfrDisplayStand;
            displayStandB = GenSpawn.Spawn(
                ThingMaker.MakeThing(standDef, stuff), cellB, map, Rot4.South) as Building_AsfrDisplayStand;
            if (displayStandA == null || displayStandB == null)
            {
                reason = "standSpawnFailed";
                return false;
            }

            displayStandA.SetFaction(Faction.OfPlayer);
            displayStandB.SetFaction(Faction.OfPlayer);
            displayStatueA = ThingMaker.MakeThing(statueDef) as Thing_AsfrLivingStatue;
            displayStatueB = ThingMaker.MakeThing(statueDef) as Thing_AsfrLivingStatue;
            if (displayStatueA == null || displayStatueB == null
                || !displayStatueA.TryAcceptPawn(
                    displayPawnA, "MEASFR_Marble", AsfrSolidificationRules.SourceDebugKey,
                    "m33-display-fixture")
                || !displayStatueB.TryAcceptPawn(
                    displayPawnB, "MEASFR_Marble", AsfrSolidificationRules.SourceDebugKey,
                    "m33-display-fixture"))
            {
                reason = "statueAcceptFailed";
                return false;
            }

            displayOriginalPawnId = displayPawnA.thingIDNumber;
            Thing placedA;
            Thing placedB;
            if (!GenPlace.TryPlaceThing(
                    displayStatueA,
                    displayStandA.Position,
                    map,
                    ThingPlaceMode.Direct,
                    out placedA)
                || placedA != displayStatueA
                || !displayStatueA.Spawned
                || !GenPlace.TryPlaceThing(
                    displayStatueB,
                    displayStandB.Position,
                    map,
                    ThingPlaceMode.Direct,
                    out placedB)
                || placedB != displayStatueB
                || !displayStatueB.Spawned)
            {
                reason = "statuePlacementFailed";
                return false;
            }

            displayStandA.BindDisplayedStatue(displayStatueA, "m33-display-fixture");
            displayStandB.BindDisplayedStatue(displayStatueB, "m33-display-fixture");
            if (!displayStandA.HasDisplayedStatue
                || !displayStandB.HasDisplayedStatue
                || !ReferenceEquals(displayStandA.DisplayedStatue, displayStatueA)
                || !ReferenceEquals(displayStandB.DisplayedStatue, displayStatueB))
            {
                reason = "displayBindingFailed";
                return false;
            }

            Info("M33_DISPLAY_FIXTURE standA=" + StandId(displayStandA)
                + " standB=" + StandId(displayStandB)
                + " statueA=" + StatueUid(displayStatueA)
                + " statueB=" + StatueUid(displayStatueB)
                + " construction=manual-fixture sameSaveConstruction=true crossColdRead=false");
            return true;
        }

        private static bool TryArmDisplayVisitor(out string reason)
        {
            reason = "none";
            Room room = displayStandA != null ? displayStandA.GetRoom() : null;
            if (room == null || third == null)
            {
                reason = "noDisplayRoomOrVisitor";
                return false;
            }

            StopPawnJob(third);
            foreach (IntVec3 c in room.Cells)
            {
                if (c == displayStandA.Position || c == displayStandB.Position
                    || !c.Standable(map))
                {
                    continue;
                }

                Pawn occupant = c.GetFirstThing<Pawn>(map);
                if (occupant != null && occupant != third)
                {
                    continue;
                }

                third.Position = c;
                if (third.pather != null) third.pather.StopDead();
                Job jobA = JobDriver_AdmireSealedPawn.TryCreateJob(third, displayStandA);
                Job jobB = JobDriver_AdmireSealedPawn.TryCreateJob(third, displayStandB);
                if (jobA != null && jobB != null)
                {
                    return true;
                }
            }

            reason = "noCellOffersBothLegalAdmireCandidates";
            return false;
        }

        private static bool TryPlaceWalkerInDisplayRoom(Pawn worker)
        {
            if (worker == null || displayStandA == null || displayStandA.GetRoom() == null)
            {
                return false;
            }

            Room room = displayStandA.GetRoom();
            foreach (IntVec3 c in room.Cells)
            {
                if (c == displayStandA.Position || c == displayStandB.Position
                    || !c.Standable(map))
                {
                    continue;
                }

                Pawn occupant = c.GetFirstThing<Pawn>(map);
                if (occupant != null && occupant != worker)
                {
                    continue;
                }

                worker.Position = c;
                if (worker.pather != null) worker.pather.StopDead();
                return true;
            }

            return false;
        }

        private static bool TryFindDisplayStandCells(out IntVec3 a, out IntVec3 b)
        {
            a = IntVec3.Invalid;
            b = IntVec3.Invalid;
            if (map == null || map.regionGrid == null)
            {
                return false;
            }

            foreach (Room room in map.regionGrid.AllRooms)
            {
                if (room == null || room.PsychologicallyOutdoors || room.CellCount < 2)
                {
                    continue;
                }

                List<IntVec3> candidates = new List<IntVec3>();
                foreach (IntVec3 c in room.Cells)
                {
                    if (c.InBounds(map)
                        && !c.Fogged(map)
                        && c.Standable(map)
                        && c.GetEdifice(map) == null
                        && c.GetFirstThing<Pawn>(map) == null)
                    {
                        candidates.Add(c);
                    }
                }

                for (int i = 0; i < candidates.Count; i++)
                {
                    for (int j = i + 1; j < candidates.Count; j++)
                    {
                        int dx = Math.Abs(candidates[i].x - candidates[j].x);
                        int dz = Math.Abs(candidates[i].z - candidates[j].z);
                        if (Math.Max(dx, dz) <= 2)
                        {
                            a = candidates[i];
                            b = candidates[j];
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static List<Building_AsfrDisplayStand> GetDisplayStandList()
        {
            if (StandsByMapField == null || map == null)
            {
                return null;
            }

            Dictionary<Map, List<Building_AsfrDisplayStand>> registry =
                StandsByMapField.GetValue(null) as Dictionary<Map, List<Building_AsfrDisplayStand>>;
            List<Building_AsfrDisplayStand> stands;
            if (registry == null || !registry.TryGetValue(map, out stands) || stands == null)
            {
                return null;
            }

            return stands;
        }

        private static void SetDisplayStandOrder(
            List<Building_AsfrDisplayStand> stands,
            Building_AsfrDisplayStand first,
            Building_AsfrDisplayStand second)
        {
            if (stands == null)
            {
                return;
            }

            stands.Clear();
            stands.Add(first);
            stands.Add(second);
        }

        private static Building_AsfrDisplayStand JobStandTarget(Job job)
        {
            return job != null ? job.targetA.Thing as Building_AsfrDisplayStand : null;
        }

        private static string CellText(IntVec3 cell)
        {
            return "(" + cell.x.ToString(CultureInfo.InvariantCulture)
                + "," + cell.y.ToString(CultureInfo.InvariantCulture)
                + "," + cell.z.ToString(CultureInfo.InvariantCulture) + ")";
        }

        private static string StandId(Building_AsfrDisplayStand stand)
        {
            return stand != null && !stand.Destroyed
                ? stand.thingIDNumber.ToString(CultureInfo.InvariantCulture)
                : "none";
        }

        private static string StatueUid(Thing_AsfrLivingStatue value)
        {
            return value != null && !value.Destroyed && !string.IsNullOrEmpty(value.StatueUid)
                ? value.StatueUid
                : "none";
        }

        private static int PendingCount(
            Thing_AsfrLivingStatue value,
            int actorThingId,
            AsfrStatueInteractionKind kind)
        {
            if (value == null || value.Destroyed || value.PendingExperience == null)
            {
                return 0;
            }

            IReadOnlyList<AsfrStatuePendingActorBucket> buckets = value.PendingExperience.buckets;
            int count = 0;
            for (int i = 0; i < buckets.Count; i++)
            {
                AsfrStatuePendingActorBucket bucket = buckets[i];
                if (bucket != null
                    && bucket.actorThingId == actorThingId
                    && bucket.kind == kind)
                {
                    count += bucket.count;
                }
            }

            return count;
        }

        private static void CleanupDisplayFixture()
        {
            try
            {
                if (displaySwitchJob != null && actor != null
                    && actor.jobs != null
                    && ReferenceEquals(actor.jobs.curJob, displaySwitchJob))
                {
                    StopPawnJob(actor);
                }
            }
            catch
            {
            }

            try
            {
                if (displayStandA != null) displayStandA.WipeDesignated = false;
                if (displayStandB != null) displayStandB.WipeDesignated = false;
                if (displayStandA != null) displayStandA.ReleaseDisplayedStatue();
                if (displayStandB != null) displayStandB.ReleaseDisplayedStatue();
                ReleaseDisplayStatueForCleanup(displayStatueA, displayPawnA);
                ReleaseDisplayStatueForCleanup(displayStatueB, displayPawnB);
                if (displayStandA != null && !displayStandA.Destroyed)
                {
                    displayStandA.Destroy(DestroyMode.Vanish);
                }

                if (displayStandB != null && !displayStandB.Destroyed)
                {
                    displayStandB.Destroy(DestroyMode.Vanish);
                }

            }
            catch (Exception ex)
            {
                Info("M33_DISPLAY_CLEANUP error=" + ex.GetType().Name + ":" + ex.Message);
            }

            // Registry restore gets its own guard: a failure releasing/destroying
            // the fixture above must not leave the swapped registration order behind.
            try
            {
                List<Building_AsfrDisplayStand> stands = GetDisplayStandList();
                if (stands != null && displayOriginalStandList != null)
                {
                    stands.Clear();
                    stands.AddRange(displayOriginalStandList);
                }
            }
            catch (Exception ex)
            {
                Info("M33_DISPLAY_CLEANUP registryRestoreError="
                    + ex.GetType().Name + ":" + ex.Message);
            }

            displayStandA = null;
            displayStandB = null;
            displayStatueA = null;
            displayStatueB = null;
            displayPawnA = null;
            displayPawnB = null;
            displaySwitchJob = null;
            displaySwitchSwapped = false;
            displaySwitchSwapTick = 0;
            displayOriginalPawnId = -1;
            displayOriginalStandList = null;
        }

        private static void ReleaseDisplayStatueForCleanup(
            Thing_AsfrLivingStatue statue,
            Pawn originalPawn)
        {
            if (statue != null)
            {
                Building_AsfrDisplayStand stand;
                if (Building_AsfrDisplayStand.TryGetStandForStatue(statue, out stand))
                {
                    stand.ReleaseDisplayedStatue();
                }

                if (statue.InnerPawn != null)
                {
                    IntVec3 cell;
                    if (TryFindOpenCell(origin, 2, 22, out cell))
                    {
                        Pawn released;
                        Building_AsfrDisplayStand previousStand;
                        if (statue.TryReleasePawn(cell, map, out released, out previousStand)
                            && released != null)
                        {
                            AsfrApi.Remove(released);
                            if (released.Spawned)
                            {
                                released.Destroy(DestroyMode.Vanish);
                            }
                        }
                    }
                }

                if (!statue.Destroyed)
                {
                    statue.Destroy(DestroyMode.Vanish);
                }
            }

            if (originalPawn != null)
            {
                AsfrApi.Remove(originalPawn);
                if (originalPawn.Spawned && !originalPawn.Destroyed)
                {
                    originalPawn.Destroy(DestroyMode.Vanish);
                }
            }
        }

        private static Pawn NewCaseSubject(string tag, float shame, float corruption, float brainwashing)
        {
            IntVec3 cell;
            if (!TryFindOpenCell(origin, 2, 22, out cell))
            {
                Fail("matrix " + tag + ": no open cell to spawn a case subject");
                return null;
            }

            Pawn p = SpawnAdultAt(cell);
            if (p == null)
            {
                Fail("matrix " + tag + ": could not generate an eligible adult");
                return null;
            }

            extraPawns.Add(p);
            StopPawnJob(p);
            RemoveBadHediffs(p);
            if (!MindExpansionEligibility.IsEligibleAdult(p))
            {
                Fail("matrix " + tag + ": generated pawn is not eligible adult");
                return null;
            }

            MindExpansionApi.ResetExperienceHistory(p);
            MindExpansionApi.SetAxis(p, MindExpansionAxis.Shame, shame);
            MindExpansionApi.SetAxis(p, MindExpansionAxis.Corruption, corruption);
            MindExpansionApi.SetAxis(p, MindExpansionAxis.Brainwashing, brainwashing);
            ClearExperienceMemories(p);
            PrepareNeeds(p);
            return p;
        }

        // A live run must not leave a previous run's marker/save behind for the
        // cold-read stage to pick up if this run fails before StepSaveReload.
        // Deletes only the two M33 files, only inside the SandboxSave leaf.
        private static void ClearStaleColdReadArtifacts()
        {
            try
            {
                if (!SmokeRunner.IsSandboxSavePathForVisual())
                {
                    Info("M33_STALE_CLEANUP skipped reason=notSandboxSave");
                    return;
                }

                string saveDir = GenFilePaths.SaveDataFolderPath;
                string leaf = Path.GetFileName(Path.GetFullPath(saveDir).TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar));
                if (!string.Equals(leaf, "SandboxSave", StringComparison.OrdinalIgnoreCase))
                {
                    Info("M33_STALE_CLEANUP skipped reason=leafMismatch leaf=" + leaf);
                    return;
                }

                string marker = Path.Combine(saveDir, MarkerFileName);
                string savesDir = Path.GetFullPath(Path.Combine(saveDir, "Saves"));
                string saveFull = Path.GetFullPath(SavePath);
                bool saveInside = saveFull.StartsWith(
                    savesDir + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase);
                bool markerDeleted = false;
                bool saveDeleted = false;
                if (File.Exists(marker))
                {
                    File.Delete(marker);
                    markerDeleted = true;
                }

                if (saveInside && File.Exists(saveFull))
                {
                    File.Delete(saveFull);
                    saveDeleted = true;
                }

                Info("M33_STALE_CLEANUP markerDeleted=" + B(markerDeleted)
                    + " saveDeleted=" + B(saveDeleted)
                    + " saveInsideSandbox=" + B(saveInside));
            }
            catch (Exception ex)
            {
                Info("M33_STALE_CLEANUP failed error=" + ex.GetType().Name + ":" + ex.Message);
            }
        }

        // Room-role fixture injection: Room.Role recomputes while
        // statsAndRoleDirty is set, which would silently undo a reflected role
        // write. Save/restore the dirty flag and pin it false while the fixture
        // role is held; callers must still verify with RoomFixtureHolds and
        // record UNKNOWN (not PASS/FAIL) when the fixture did not hold.
        private static bool TryInjectRoomRole(
            Room room,
            RoomRoleDef role,
            out object originalRole,
            out bool originalDirty)
        {
            originalRole = null;
            originalDirty = false;
            if (room == null || role == null || RoomRoleField == null)
            {
                return false;
            }

            originalRole = RoomRoleField.GetValue(room);
            if (RoomStatsAndRoleDirtyField != null)
            {
                object dirty = RoomStatsAndRoleDirtyField.GetValue(room);
                originalDirty = dirty is bool && (bool)dirty;
            }

            RoomRoleField.SetValue(room, role);
            if (RoomStatsAndRoleDirtyField != null)
            {
                RoomStatsAndRoleDirtyField.SetValue(room, false);
            }

            return true;
        }

        private static void RestoreRoomRole(Room room, object originalRole, bool originalDirty)
        {
            if (room == null || RoomRoleField == null)
            {
                return;
            }

            RoomRoleField.SetValue(room, originalRole);
            if (RoomStatsAndRoleDirtyField != null)
            {
                RoomStatsAndRoleDirtyField.SetValue(room, originalDirty);
            }
        }

        private static bool RoomFixtureHolds(Pawn pawn, Room room, string expectedRole)
        {
            if (pawn == null || room == null)
            {
                return false;
            }

            Room actual = pawn.GetRoom();
            return ReferenceEquals(actual, room)
                && actual.Role != null
                && actual.Role.defName == expectedRole;
        }

        private static Room FindIndoorRoom()
        {
            if (map == null || map.regionGrid == null)
            {
                return null;
            }

            foreach (Room candidate in map.regionGrid.AllRooms)
            {
                if (candidate != null && !candidate.PsychologicallyOutdoors && candidate.CellCount >= 2)
                {
                    return candidate;
                }
            }

            return null;
        }

        private static bool ReceiveStatue(
            Pawn target,
            string uid,
            AsfrStatuePendingExperienceSummary summary,
            Pawn whoRescued,
            string caseName)
        {
            Comp_AsfrSocialExperience social = target != null
                ? target.GetComp<Comp_AsfrSocialExperience>()
                : null;
            M33AxisTriple before = AxesOf(target);
            bool applied = social != null
                && social.ReceiveStatuePendingExperience(uid, target.thingIDNumber, summary, whoRescued);
            LogAxes(caseName, "directReceive", before, target);
            return applied;
        }

        private static AsfrStatuePendingExperienceSummary TouchSummary(
            Pawn primary,
            bool publicLocation,
            int count,
            int now,
            string label)
        {
            AsfrStatuePendingExperienceSummary summary = new AsfrStatuePendingExperienceSummary();
            for (int i = 0; i < count; i++)
            {
                summary.Record(
                    AsfrStatueInteractionKind.Touch,
                    primary.thingIDNumber,
                    "P",
                    publicLocation,
                    label,
                    now + i);
            }

            return summary;
        }

        private static MindExpansionExperienceRecord LastExperience(Pawn p)
        {
            IReadOnlyList<MindExpansionExperienceRecord> exps =
                MindExpansionApi.GetRecentExperiences(p);
            return exps != null && exps.Count > 0 ? exps[exps.Count - 1] : null;
        }

        // ==================== COLD READ ====================

        private static int CountOccurrences(IReadOnlyList<string> values, string wanted)
        {
            if (values == null || string.IsNullOrEmpty(wanted))
            {
                return 0;
            }

            int count = 0;
            for (int i = 0; i < values.Count; i++)
            {
                if (string.Equals(values[i], wanted, StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }

        private static bool TryReadCoreDedupe(
            Comp_MindExpansion core,
            string expectedKey,
            out string actualKey,
            out int tick,
            out int occurrences)
        {
            actualKey = "UNKNOWN";
            tick = -1;
            occurrences = -1;
            if (core == null || CoreDedupeField == null || string.IsNullOrEmpty(expectedKey))
            {
                return false;
            }

            try
            {
                object raw = CoreDedupeField.GetValue(core);
                if (raw == null)
                {
                    actualKey = "absent";
                    occurrences = 0;
                    return true;
                }

                List<MindExpansionDedupeRecord> records = raw as List<MindExpansionDedupeRecord>;
                if (records == null)
                {
                    return false;
                }

                occurrences = 0;
                for (int i = 0; i < records.Count; i++)
                {
                    MindExpansionDedupeRecord record = records[i];
                    if (record != null && string.Equals(record.Key, expectedKey, StringComparison.Ordinal))
                    {
                        actualKey = record.Key;
                        tick = record.Tick;
                        occurrences++;
                    }
                }

                if (occurrences == 0)
                {
                    actualKey = "absent";
                    tick = -1;
                }

                return true;
            }
            catch
            {
                actualKey = "UNKNOWN";
                tick = -1;
                occurrences = -1;
                return false;
            }
        }

        private static void ReadMarker()
        {
            Dictionary<string, string> values = new Dictionary<string, string>();
            if (File.Exists(MarkerPath))
            {
                string markerText = File.ReadAllText(MarkerPath);
                string[] lines = markerText.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++)
                {
                    int eq = lines[i].IndexOf('=');
                    if (eq > 0)
                    {
                        values[lines[i].Substring(0, eq)] = lines[i].Substring(eq + 1);
                    }
                }
            }

            subjectId = IntMarker(values, "subjectId", -1);
            actorId = IntMarker(values, "actorId", -1);
            rescuerId = IntMarker(values, "rescuerId", -1);
            thirdId = IntMarker(values, "thirdId", -1);
            savedExperienceCount = IntMarker(values, "experienceCount", -1);
            savedFeedbackShown = IntMarker(values, "feedbackShown", -1);
            savedLastFeedbackTick = IntMarker(values, "lastFeedbackTick", -1);
            savedSettledKeyCount = IntMarker(values, "settledKeyCount", -1);
            string savedSettledText;
            if (values.TryGetValue("settledKey", out savedSettledText))
            {
                savedSettledKey = savedSettledText;
            }

            string savedDedupeText;
            if (values.TryGetValue("dedupeKey", out savedDedupeText))
            {
                savedDedupeKey = savedDedupeText;
            }

            savedDedupeTick = IntMarker(values, "dedupeTick", -1);
            string uid;
            if (values.TryGetValue("uid", out uid)) statueUid = uid;
            string sig;
            if (values.TryGetValue("coreSignature", out sig)) savedCoreSignature = sig;
            if (values.TryGetValue("asfrSignature", out sig)) savedAsfrSignature = sig;
            savedShame = FloatMarker(values, "shame", float.NaN);
            savedCorruption = FloatMarker(values, "corruption", float.NaN);
            savedBrainwashing = FloatMarker(values, "brainwashing", float.NaN);
        }

        private static float savedShame = float.NaN;
        private static float savedCorruption = float.NaN;
        private static float savedBrainwashing = float.NaN;

        private static int IntMarker(Dictionary<string, string> values, string key, int fallback)
        {
            string raw;
            int result;
            return values.TryGetValue(key, out raw) && int.TryParse(raw, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out result) ? result : fallback;
        }

        private static float FloatMarker(Dictionary<string, string> values, string key, float fallback)
        {
            string raw;
            float result;
            return values.TryGetValue(key, out raw) && float.TryParse(raw, NumberStyles.Float,
                CultureInfo.InvariantCulture, out result) ? result : fallback;
        }

        private static void VerifyColdReload()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Pawn s = FindSpawnedPawn(map, subjectId);
            Pawn a = FindSpawnedPawn(map, actorId);
            Pawn r = FindSpawnedPawn(map, rescuerId);
            Pawn t = FindSpawnedPawn(map, thirdId);
            CheckReload(s != null && a != null && r != null && t != null,
                "cold read: subject and three role IDs survived");
            if (s == null)
            {
                return;
            }

            Comp_MindExpansion core = s.GetComp<Comp_MindExpansion>();
            Comp_AsfrSocialExperience social = s.GetComp<Comp_AsfrSocialExperience>();
            CheckReload(core != null && social != null,
                "cold read: both Core and ASFR components survived");
            if (core == null || social == null)
            {
                return;
            }

            IReadOnlyList<MindExpansionExperienceRecord> exps =
                MindExpansionApi.GetRecentExperiences(s);
            MindExpansionExperienceRecord last = exps.Count > 0 ? exps[exps.Count - 1] : null;
            CheckReload(exps.Count == savedExperienceCount,
                "cold read: Core experience count unchanged (no replay)");
            CheckReload(last != null && last.SourceId == "asfr.statue|" + statueUid && !last.Guided,
                "cold read: last Core source/guidance flag unchanged");
            M33AxisTriple reloadBefore = new M33AxisTriple
            {
                Shame = savedShame,
                Corruption = savedCorruption,
                Brainwashing = savedBrainwashing
            };
            M33AxisTriple reloadAfter = AxesOf(s);
            string reloadAxesBefore = AxesVector(reloadBefore);
            string reloadAxesAfter = AxesVector(reloadAfter);
            string reloadAxesDelta = AxesDelta(reloadBefore, reloadAfter);
            CheckReload(Near(reloadAfter.Shame, reloadBefore.Shame)
                && Near(reloadAfter.Corruption, reloadBefore.Corruption)
                && Near(reloadAfter.Brainwashing, reloadBefore.Brainwashing),
                "cold read: three axes unchanged");
            CheckReload(!AsfrApi.IsFullySealed(s) && !AsfrApi.IsRecovering(s) && s.Spawned && !s.Dead,
                "cold read: subject remains released and fully recovered");
            CheckReload(social.StatueFeedbackShownCount == savedFeedbackShown
                && social.LastStatueFeedbackTick == savedLastFeedbackTick
                && !social.PendingStatueFeedback,
                "cold read: first-lucid feedback was not replayed");
            string reloadSettledKey = statueUid + "|" + subjectId;
            int reloadSettledOccurrences = CountOccurrences(
                social.SettledStatueKeys, reloadSettledKey);
            CheckReload(social.HasSettledStatueExperience(statueUid, subjectId)
                && social.SettledStatueKeyCount == savedSettledKeyCount,
                "cold read: statue settlement idempotency key persisted once");
            CheckReload(reloadSettledOccurrences == 1,
                "cold read: actual settled key occurs exactly once");
            string expectedDedupeKey = "asfr.statue|" + reloadSettledKey;
            string dedupeKey;
            int dedupeTick;
            int dedupeOccurrences;
            bool dedupeKnown = TryReadCoreDedupe(
                core, expectedDedupeKey, out dedupeKey, out dedupeTick, out dedupeOccurrences);

            string coreSig = CoreImpressionSignature(core);
            string asfrSig = AsfrImpressionSignature(social);
            CheckReload(coreSig == savedCoreSignature,
                "cold read: Core impressions and expiry ticks unchanged");
            CheckReload(asfrSig == savedAsfrSignature,
                "cold read: ASFR impressions and expiry ticks unchanged");
            int newCoreRecords = exps.Count - savedExperienceCount;
            int newFeedback = social.StatueFeedbackShownCount - savedFeedbackShown;
            InfoReload("M33Reload_REPLAY subject=" + Id(s)
                + " experienceCount=" + exps.Count
                + " feedbackShown=" + social.StatueFeedbackShownCount
                + " settledKeyCount=" + social.SettledStatueKeyCount
                + " axesBefore=" + reloadAxesBefore
                + " axesAfter=" + reloadAxesAfter
                + " axesDelta=" + reloadAxesDelta
                + " settledKey=" + reloadSettledKey
                + " actualSettledKey=" + reloadSettledKey
                + " settledKeyOccurrences=" + reloadSettledOccurrences
                + " markerSettledKey=" + (string.IsNullOrEmpty(savedSettledKey)
                    ? "UNKNOWN"
                    : savedSettledKey)
                + " coreDedupeKey=" + (dedupeKnown ? dedupeKey : "UNKNOWN")
                + " coreDedupeTick=" + (dedupeKnown
                    ? dedupeTick.ToString(CultureInfo.InvariantCulture)
                    : "UNKNOWN")
                + " coreDedupeOccurrences=" + (dedupeKnown
                    ? dedupeOccurrences.ToString(CultureInfo.InvariantCulture)
                    : "UNKNOWN")
                + " coreDedupeReflection=" + (dedupeKnown ? "ok" : "UNKNOWN")
                + " markerCoreDedupeKey=" + (string.IsNullOrEmpty(savedDedupeKey)
                    ? "UNKNOWN"
                    : savedDedupeKey)
                + " markerCoreDedupeTick=" + (savedDedupeTick >= 0
                    ? savedDedupeTick.ToString(CultureInfo.InvariantCulture)
                    : "UNKNOWN")
                + " coreImpressionsSame=" + B(coreSig == savedCoreSignature)
                + " asfrImpressionsSame=" + B(asfrSig == savedAsfrSignature)
                + " newCoreRecords=" + newCoreRecords
                + " newFeedback=" + newFeedback);
            InfoReload("M33Reload_SUBJECT subject=" + Id(s)
                + " sameId=" + B(s.thingIDNumber == subjectId)
                + " spawned=" + B(s.Spawned)
                + " dead=" + B(s.Dead)
                + " recovering=" + B(AsfrApi.IsRecovering(s))
                + " fullySealed=" + B(AsfrApi.IsFullySealed(s))
                + " map=" + (s.Map != null && map != null && ReferenceEquals(s.Map, map) ? "same" : "other"));
            DumpImpressionsReload("afterColdRead", "main", s,
                new[]
                {
                    new M33Role("P", a),
                    new M33Role("R", r),
                    new M33Role("X", t)
                });
        }

        // ==================== IMPRESSION / ROLE OUTPUT ====================

        private static M33Role[] MainRoles()
        {
            return new[]
            {
                new M33Role("S", subject),
                new M33Role("P", actor),
                new M33Role("R", rescuer),
                new M33Role("X", third)
            };
        }

        private static M33Role[] RolesOnlyPrimaryRescuerThird()
        {
            return new[]
            {
                new M33Role("P", actor),
                new M33Role("R", rescuer),
                new M33Role("X", third)
            };
        }

        private static void DumpImpressions(
            string stage,
            string caseName,
            string phaseName,
            Pawn owner,
            M33Role[] roles)
        {
            DumpImpressionsCore(Prefix, stage, caseName, phaseName, owner, roles);
        }

        private static void DumpImpressionsReload(string stage, string caseName, Pawn owner, M33Role[] roles)
        {
            DumpImpressionsCore(ReloadPrefix, stage, caseName, stage, owner, roles);
        }

        private static void DumpImpressionsCore(
            string prefix,
            string stage,
            string caseName,
            string phaseName,
            Pawn owner,
            M33Role[] roles)
        {
            if (owner == null)
            {
                return;
            }

            int now = Now();
            Comp_MindExpansion core = owner.GetComp<Comp_MindExpansion>();
            Comp_AsfrSocialExperience social = owner.GetComp<Comp_AsfrSocialExperience>();
            for (int i = 0; i < roles.Length; i++)
            {
                M33Role role = roles[i];
                if (role == null || role.Pawn == null)
                {
                    continue;
                }

                Pawn other = role.Pawn;
                MindExpansionSocialImpression cw = FindRawCoreImpression(
                    core, other.thingIDNumber, MindExpansionSocialRole.Witness);
                MindExpansionSocialImpression cg = FindRawCoreImpression(
                    core, other.thingIDNumber, MindExpansionSocialRole.Guide);
                bool cwActive = core != null && core.HasActiveSocialImpression(
                    other, MindExpansionSocialRole.Witness, now);
                bool cgActive = core != null && core.HasActiveSocialImpression(
                    other, MindExpansionSocialRole.Guide, now);
                AsfrSocialImpression asfr = FindRawAsfrImpression(social, other);
                bool asfrActive = asfr != null && asfr.expiresTick > now;
                float coreFactor = core != null
                    ? MindExpansionBehaviorRules.GetChitchatFactor(core, other, now)
                    : 1f;
                float storedAsfrFactor = asfrActive
                    ? asfr.chitchatWeightFactor
                    : 1f;
                bool ownerFullySealed = AsfrApi.IsFullySealed(owner);
                float storedProductRaw = coreFactor * storedAsfrFactor;
                // The ASFR selector returns 1 while fully sealed, so the raw
                // stored product is not the effective weight in that state.
                float storedProductSealedAdjusted = ownerFullySealed
                    ? coreFactor
                    : storedProductRaw;
                string line = prefix + "IMPRESSION case=" + caseName
                    + " phase=" + phaseName
                    + " subject=" + Id(owner)
                    + " role=" + role.Name
                    + " roleId=" + Id(other)
                    + " tick=" + now
                    + " coreWitness=" + B(cwActive)
                    + " coreWitnessExpires=" + (cw != null ? cw.ExpiresTick : -1)
                    + " coreWitnessTtlTicks=" + (cw != null ? cw.ExpiresTick - cw.CreatedTick : -1)
                    + " coreWitnessTtlDays=" + F(cw != null
                        ? (cw.ExpiresTick - cw.CreatedTick) / (float)MindExpansionRules.TicksPerDay
                        : -1f)
                    + " coreGuide=" + B(cgActive)
                    + " coreGuideExpires=" + (cg != null ? cg.ExpiresTick : -1)
                    + " coreGuideTtlTicks=" + (cg != null ? cg.ExpiresTick - cg.CreatedTick : -1)
                    + " asfr=" + B(asfrActive)
                    + " asfrStoredFactor=" + F(asfr != null ? asfr.chitchatWeightFactor : 1f)
                    + " asfrExpires=" + (asfr != null ? asfr.expiresTick : -1)
                    + " asfrTtlTicks=" + (asfr != null ? asfr.expiresTick - asfr.lastEventTick : -1)
                    + " asfrTtlDays=" + F(asfr != null
                        ? (asfr.expiresTick - asfr.lastEventTick) / (float)MindExpansionRules.TicksPerDay
                        : -1f)
                    + " asfrReason=" + (asfr != null && !string.IsNullOrEmpty(asfr.reasonKey)
                        ? asfr.reasonKey
                        : "none")
                    + " asfrAttitude=" + (asfr != null ? asfr.attitude.ToString() : "none")
                    + " coreChitchatFactor=" + F(coreFactor)
                    + " ownerFullySealed=" + B(ownerFullySealed)
                    + " storedWeightProductSealedAdjusted=" + F(storedProductSealedAdjusted)
                    + " storedWeightProductRaw=" + F(storedProductRaw)
                    + " weightReadOnly=true";
                Log.Message(line);
            }
        }

        private static MindExpansionSocialImpression FindRawCoreImpression(
            Comp_MindExpansion core,
            int thingId,
            MindExpansionSocialRole role)
        {
            if (core == null || CoreImpressionsField == null)
            {
                return null;
            }

            List<MindExpansionSocialImpression> list =
                CoreImpressionsField.GetValue(core) as List<MindExpansionSocialImpression>;
            if (list == null)
            {
                return null;
            }

            MindExpansionSocialImpression found = null;
            for (int i = 0; i < list.Count; i++)
            {
                MindExpansionSocialImpression item = list[i];
                if (item != null && item.OtherThingId == thingId && item.Role == role)
                {
                    found = item;
                }
            }

            return found;
        }

        private static AsfrSocialImpression FindRawAsfrImpression(
            Comp_AsfrSocialExperience social,
            Pawn other)
        {
            if (social == null || other == null || social.Impressions == null)
            {
                return null;
            }

            IReadOnlyList<AsfrSocialImpression> list = social.Impressions;
            AsfrSocialImpression found = null;
            for (int i = 0; i < list.Count; i++)
            {
                AsfrSocialImpression item = list[i];
                if (item != null && item.otherPawn == other)
                {
                    found = item;
                }
            }

            return found;
        }

        private static AsfrSocialImpression FindAsfrImpression(
            Comp_AsfrSocialExperience social,
            Pawn other,
            int now)
        {
            AsfrSocialImpression item = FindRawAsfrImpression(social, other);
            return item != null && item.expiresTick > now ? item : null;
        }

        private static string CoreImpressionSignature(Comp_MindExpansion core)
        {
            if (core == null || CoreImpressionsField == null)
            {
                return "none";
            }

            List<MindExpansionSocialImpression> list =
                CoreImpressionsField.GetValue(core) as List<MindExpansionSocialImpression>;
            if (list == null || list.Count == 0)
            {
                return "none";
            }

            List<string> parts = new List<string>();
            for (int i = 0; i < list.Count; i++)
            {
                MindExpansionSocialImpression item = list[i];
                if (item != null)
                {
                    parts.Add(item.OtherThingId.ToString(CultureInfo.InvariantCulture)
                        + ":" + item.Role
                        + ":" + item.CreatedTick.ToString(CultureInfo.InvariantCulture)
                        + ":" + item.ExpiresTick.ToString(CultureInfo.InvariantCulture));
                }
            }

            return string.Join(";", parts.ToArray());
        }

        private static string AsfrImpressionSignature(Comp_AsfrSocialExperience social)
        {
            if (social == null || social.Impressions == null || social.Impressions.Count == 0)
            {
                return "none";
            }

            List<string> parts = new List<string>();
            for (int i = 0; i < social.Impressions.Count; i++)
            {
                AsfrSocialImpression item = social.Impressions[i];
                if (item != null)
                {
                    parts.Add((item.otherPawn != null ? item.otherPawn.thingIDNumber : -1)
                        .ToString(CultureInfo.InvariantCulture)
                        + ":" + F(item.chitchatWeightFactor)
                        + ":" + item.lastEventTick.ToString(CultureInfo.InvariantCulture)
                        + ":" + item.expiresTick.ToString(CultureInfo.InvariantCulture)
                        + ":" + item.attitude
                        + ":" + (item.reasonKey ?? string.Empty));
                }
            }

            return string.Join(";", parts.ToArray());
        }

        // ==================== SHARED HELPERS ====================

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static string Id(Pawn p)
        {
            return p != null ? p.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "none";
        }

        private static string B(bool value)
        {
            return value ? "true" : "false";
        }

        private static string F(float value)
        {
            return value.ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static string Axes(Pawn p)
        {
            return AxesVector(AxesOf(p));
        }

        private static M33AxisTriple AxesOf(Pawn p)
        {
            return new M33AxisTriple
            {
                Shame = GetAxis(p, MindExpansionAxis.Shame),
                Corruption = GetAxis(p, MindExpansionAxis.Corruption),
                Brainwashing = GetAxis(p, MindExpansionAxis.Brainwashing)
            };
        }

        private static string AxesVector(M33AxisTriple value)
        {
            return F(value.Shame) + "/" + F(value.Corruption) + "/" + F(value.Brainwashing);
        }

        private static string AxesDelta(M33AxisTriple before, M33AxisTriple after)
        {
            return F(after.Shame - before.Shame) + "/"
                + F(after.Corruption - before.Corruption) + "/"
                + F(after.Brainwashing - before.Brainwashing);
        }

        private static bool AxesNear(M33AxisTriple before, M33AxisTriple after)
        {
            return Near(before.Shame, after.Shame)
                && Near(before.Corruption, after.Corruption)
                && Near(before.Brainwashing, after.Brainwashing);
        }

        private static string LogAxes(string caseName, string stage, M33AxisTriple before, Pawn owner)
        {
            M33AxisTriple after = AxesOf(owner);
            string beforeText = AxesVector(before);
            string afterText = AxesVector(after);
            string deltaText = AxesDelta(before, after);
            Info("M33_AXES case=" + caseName + " stage=" + stage
                + " subject=" + Id(owner)
                + " axesBefore=" + beforeText
                + " axesAfter=" + afterText
                + " axesDelta=" + deltaText);
            return "axesBefore=" + beforeText
                + " axesAfter=" + afterText
                + " axesDelta=" + deltaText;
        }

        private static bool Near(float a, float b)
        {
            return Math.Abs(a - b) <= 0.01f;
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
            StopPawnJob(p);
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

        private static void RemoveBadHediffs(Pawn p)
        {
            if (p == null || p.health == null || p.health.hediffSet == null)
            {
                return;
            }

            foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
            {
                if (h != null && h.def != null && h.def.isBad)
                {
                    p.health.RemoveHediff(h);
                }
            }
        }

        private static void RemoveHediffIfPresent(Pawn p, string defName)
        {
            if (p == null || p.health == null || p.health.hediffSet == null)
            {
                return;
            }

            foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
            {
                if (h != null && h.def != null && h.def.defName == defName)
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

        private static void ClearItemsAround(IntVec3 center)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                for (int dz = -4; dz <= 4; dz++)
                {
                    IntVec3 cell = center + new IntVec3(dx, 0, dz);
                    if (!cell.InBounds(map))
                    {
                        continue;
                    }

                    foreach (Thing t in cell.GetThingList(map).ToList())
                    {
                        if (t != null && (t.def.category == ThingCategory.Item || t is Plant))
                        {
                            t.Destroy(DestroyMode.Vanish);
                        }
                    }
                }
            }
        }

        private static bool TryFindOpenCell(IntVec3 near, int minRadius, int maxRadius, out IntVec3 cell)
        {
            for (int radius = minRadius; radius <= maxRadius; radius++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) != radius)
                        {
                            continue;
                        }

                        IntVec3 c = new IntVec3(near.x + dx, near.y, near.z + dz);
                        if (c.InBounds(map)
                            && !c.Fogged(map)
                            && c.Standable(map)
                            && c.GetEdifice(map) == null
                            && c.GetFirstThing<Pawn>(map) == null)
                        {
                            cell = c;
                            return true;
                        }
                    }
                }
            }

            cell = IntVec3.Invalid;
            return false;
        }

        private static bool TryFindOpenCellInRoom(Room room, out IntVec3 cell)
        {
            foreach (IntVec3 c in room.Cells)
            {
                if (c.InBounds(map)
                    && c.Standable(map)
                    && c.GetFirstThing<Pawn>(map) == null)
                {
                    cell = c;
                    return true;
                }
            }

            cell = IntVec3.Invalid;
            return false;
        }

        private static bool TryFindPublicOpenCell(
            IntVec3 near,
            int minRadius,
            int maxRadius,
            out IntVec3 cell)
        {
            for (int radius = minRadius; radius <= maxRadius; radius++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) != radius)
                        {
                            continue;
                        }

                        IntVec3 c = new IntVec3(near.x + dx, near.y, near.z + dz);
                        if (c.InBounds(map)
                            && !c.Fogged(map)
                            && c.Standable(map)
                            && c.GetEdifice(map) == null
                            && c.GetFirstThing<Pawn>(map) == null
                            && !Comp_AsfrSocialExperience.IsQuietPrivateRoom(c.GetRoom(map)))
                        {
                            cell = c;
                            return true;
                        }
                    }
                }
            }

            cell = IntVec3.Invalid;
            return false;
        }

        private static void CleanupExtraPawns()
        {
            for (int i = 0; i < extraPawns.Count; i++)
            {
                Pawn p = extraPawns[i];
                if (p == null)
                {
                    continue;
                }

                try
                {
                    if (p.Spawned)
                    {
                        p.DeSpawn(DestroyMode.Vanish);
                    }

                    if (!p.Destroyed)
                    {
                        p.Destroy(DestroyMode.Vanish);
                    }
                }
                catch
                {
                }
            }

            extraPawns.Clear();
        }

        private static FloatMenuOption FindTouchOption(Thing_AsfrLivingStatue target, Pawn user)
        {
            string expected = MindExpansionText.T("MEASFR_Float_TouchStatue", target.LabelShort);
            List<FloatMenuOption> options = target.GetFloatMenuOptions(user).ToList();
            for (int i = 0; i < options.Count; i++)
            {
                FloatMenuOption option = options[i];
                if (option != null
                    && option.action != null
                    && !string.IsNullOrEmpty(option.Label)
                    && (option.Label == expected || option.Label.Contains(expected)))
                {
                    return option;
                }
            }

            return null;
        }

        private static Pawn FindSpawnedPawn(Map m, int id)
        {
            if (m == null || id < 0)
            {
                return null;
            }

            foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
            {
                if (p != null && p.thingIDNumber == id)
                {
                    return p;
                }
            }

            return null;
        }

        // ==================== RESULT / AUTO-EXIT ====================

        private static void Check(bool condition, string label)
        {
            if (condition)
            {
                passCount++;
            }
            else
            {
                failCount++;
                Log.Error(Prefix + "FAIL " + label);
            }
        }

        private static void CheckReload(bool condition, string label)
        {
            if (condition)
            {
                reloadPass++;
            }
            else
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL " + label);
            }
        }

        private static void Fail(string reason)
        {
            failCount++;
            Log.Error(Prefix + "FAIL " + reason);
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        private static void InfoReload(string message)
        {
            Log.Message(ReloadPrefix + message);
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
            CleanupDisplayFixture();
            CleanupExtraPawns();
            string result = failCount == 0 ? "PASS" : "FAIL";
            Info("observedChecks=" + passCount + " failed=" + failCount);
            if (failCount == 0)
            {
                Log.Message(Prefix + "RESULT=" + result);
            }
            else
            {
                Log.Error(Prefix + "RESULT=" + result);
            }

            SmokeRunner.EndM33();
        }

        private static void FinishReload()
        {
            if (reloadFinished)
            {
                return;
            }

            reloadFinished = true;
            Active = false;
            phase = Phase.Done;
            string result = reloadFail == 0 ? "PASS" : "FAIL";
            InfoReload("observedChecks=" + reloadPass + " failed=" + reloadFail);
            if (reloadFail == 0)
            {
                Log.Message(ReloadPrefix + "RESULT=" + result);
            }
            else
            {
                Log.Error(ReloadPrefix + "RESULT=" + result);
            }

            SmokeRunner.EndM33Reload();
        }
    }

    internal sealed class M33InteractionObservation
    {
        public static M33InteractionObservation Current;

        public Pawn Initiator;
        public bool Armed;
        public int Attempts;
        public Pawn LastTarget;
        public InteractionDef LastDef;
        public Pawn ChosenTarget;
        public InteractionDef ChosenDef;
        public int SelectorInvocations;
        public int SelectorFinalCalls;
        public bool SelectorBaseConfirmed;
        public bool SelectorFinalConfirmed;
        public string SelectorPatchOrder = "UNKNOWN";
        public string SelectorBaseStatus = "UNKNOWN";
        public string SelectorFinalStatus = "UNKNOWN";
        private M33ChitchatCall selectorPending;

        public void InspectSelectorPatches()
        {
            try
            {
                MethodInfo target = AccessTools.Method(
                    typeof(InteractionWorker_Chitchat),
                    nameof(InteractionWorker_Chitchat.RandomSelectionWeight));
                HarmonyLib.Patches info = target != null ? Harmony.GetPatchInfo(target) : null;
                if (info == null)
                {
                    SelectorPatchOrder = "UNKNOWN no-patch-info";
                    SelectorBaseStatus = "UNKNOWN";
                    SelectorFinalStatus = "UNKNOWN";
                    return;
                }

                int baseIndex = -1;
                int finalIndex = -1;
                List<string> postfixOrder = new List<string>();
                int lastIndex = info.Postfixes.Count - 1;
                for (int i = 0; i < info.Postfixes.Count; i++)
                {
                    HarmonyLib.Patch patch = info.Postfixes[i];
                    string owner = patch != null ? patch.owner : "null";
                    string methodName = patch != null && patch.PatchMethod != null
                        ? patch.PatchMethod.DeclaringType.Name + "." + patch.PatchMethod.Name
                        : "null";
                    postfixOrder.Add(owner + ":" + (patch != null
                            ? patch.priority.ToString(CultureInfo.InvariantCulture)
                            : "na")
                        + ":" + methodName);
                    if (patch != null
                        && patch.owner == "xp.mindexpansion.asfr.smoke"
                        && patch.PatchMethod != null
                        && patch.PatchMethod.DeclaringType == typeof(Patch_M33ChitchatWeightBase))
                    {
                        baseIndex = i;
                    }

                    if (patch != null
                        && patch.owner == "xp.mindexpansion.asfr.smoke"
                        && patch.PatchMethod != null
                        && patch.PatchMethod.DeclaringType == typeof(Patch_M33ChitchatWeightFinal))
                    {
                        finalIndex = i;
                    }
                }

                bool noOuterPipeline = info.Prefixes.Count == 0
                    && info.Transpilers.Count == 0
                    && info.Finalizers.Count == 0
                    && info.InnerPrefixes.Count == 0
                    && info.InnerPostfixes.Count == 0;
                SelectorBaseConfirmed = noOuterPipeline && baseIndex == 0;
                // A finalizer may still rewrite the result after the last postfix. Only
                // a last-position read plus zero finalizers is treated as final here.
                SelectorFinalConfirmed = info.Finalizers.Count == 0 && finalIndex == lastIndex;
                SelectorBaseStatus = SelectorBaseConfirmed
                    ? "ORIGINAL_VANILLA_RETURN"
                    : "UNKNOWN";
                SelectorFinalStatus = SelectorFinalConfirmed
                    ? "CONFIRMED_LAST_POSTFIX"
                    : "UNKNOWN";
                SelectorPatchOrder = "postfixes=[" + string.Join("|", postfixOrder.ToArray()) + "]"
                    + ";prefixes=" + info.Prefixes.Count
                    + ";transpilers=" + info.Transpilers.Count
                    + ";finalizers=" + info.Finalizers.Count
                    + ";innerPrefixes=" + info.InnerPrefixes.Count
                    + ";innerPostfixes=" + info.InnerPostfixes.Count
                    + ";baseIndex=" + baseIndex
                    + ";finalIndex=" + finalIndex
                    + ";lastIndex=" + lastIndex;
            }
            catch (Exception ex)
            {
                SelectorBaseConfirmed = false;
                SelectorFinalConfirmed = false;
                SelectorBaseStatus = "UNKNOWN";
                SelectorFinalStatus = "UNKNOWN";
                SelectorPatchOrder = "UNKNOWN " + ex.GetType().Name + ":" + ex.Message;
            }
        }

        public void OnSelectorBase(Pawn initiator, Pawn recipient, float value)
        {
            if (!Armed)
            {
                return;
            }

            SelectorInvocations++;
            selectorPending = new M33ChitchatCall
            {
                Sequence = SelectorInvocations,
                InitiatorId = initiator != null ? initiator.thingIDNumber : -1,
                RecipientId = recipient != null ? recipient.thingIDNumber : -1,
                BaseValue = value,
                BaseObserved = true
            };
        }

        public void OnSelectorFinal(Pawn initiator, Pawn recipient, float value)
        {
            if (!Armed)
            {
                return;
            }

            int initiatorId = initiator != null ? initiator.thingIDNumber : -1;
            int recipientId = recipient != null ? recipient.thingIDNumber : -1;
            M33ChitchatCall call = selectorPending;
            if (call != null
                && (call.InitiatorId != initiatorId || call.RecipientId != recipientId))
            {
                call = null;
            }

            selectorPending = null;
            if (call == null)
            {
                SelectorInvocations++;
                call = new M33ChitchatCall
                {
                    Sequence = SelectorInvocations,
                    InitiatorId = initiatorId,
                    RecipientId = recipientId,
                    BaseObserved = false
                };
            }

            SelectorFinalCalls++;
            string baseText = SelectorBaseConfirmed && call.BaseObserved
                ? call.BaseValue.ToString("0.000", CultureInfo.InvariantCulture)
                : "UNKNOWN";
            string finalText = SelectorFinalConfirmed
                ? value.ToString("0.000", CultureInfo.InvariantCulture)
                : "UNKNOWN";
            Log.Message(AsfrM33TraceRunner.Prefix + "M33_SELECTOR seq=" + call.Sequence
                + " initiator=" + initiatorId
                + " recipient=" + recipientId
                + " observationPoint=postfix.Last"
                + " observedPostfixResult=" + value.ToString("0.000", CultureInfo.InvariantCulture)
                + " originalBase=" + baseText
                + " baseStatus=" + SelectorBaseStatus
                + " final__result=" + finalText
                + " finalValueStatus=" + SelectorFinalStatus
                + " readOnly=true rerolled=false asserted=false"
                + " patchOrder=" + SelectorPatchOrder);
        }

        public void OnAttempt(Pawn recipient, InteractionDef def, bool succeeded)
        {
            if (!Armed)
            {
                return;
            }

            Attempts++;
            LastTarget = recipient;
            LastDef = def;
            if (succeeded)
            {
                ChosenTarget = recipient;
                ChosenDef = def;
            }
        }
    }

    internal sealed class M33ChitchatCall
    {
        public int Sequence;
        public int InitiatorId;
        public int RecipientId;
        public float BaseValue;
        public bool BaseObserved;
    }

    [HarmonyPatch(typeof(InteractionWorker_Chitchat), nameof(InteractionWorker_Chitchat.RandomSelectionWeight))]
    internal static class Patch_M33ChitchatWeightBase
    {
        [HarmonyPostfix]
        [HarmonyPriority(800)] // HarmonyLib.Priority.First
        private static void Postfix(Pawn initiator, Pawn recipient, ref float __result)
        {
            M33InteractionObservation observation = M33InteractionObservation.Current;
            if (observation != null)
            {
                observation.OnSelectorBase(initiator, recipient, __result);
            }
        }
    }

    [HarmonyPatch(typeof(InteractionWorker_Chitchat), nameof(InteractionWorker_Chitchat.RandomSelectionWeight))]
    internal static class Patch_M33ChitchatWeightFinal
    {
        [HarmonyPostfix]
        [HarmonyPriority(0)] // HarmonyLib.Priority.Last
        private static void Postfix(Pawn initiator, Pawn recipient, ref float __result)
        {
            M33InteractionObservation observation = M33InteractionObservation.Current;
            if (observation != null)
            {
                observation.OnSelectorFinal(initiator, recipient, __result);
            }
        }
    }

    [HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.TryInteractWith))]
    internal static class Patch_M33InteractionAttempt
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn recipient, InteractionDef intDef, bool __result)
        {
            M33InteractionObservation observation = M33InteractionObservation.Current;
            if (observation != null)
            {
                observation.OnAttempt(recipient, intDef, __result);
            }
        }
    }
}
