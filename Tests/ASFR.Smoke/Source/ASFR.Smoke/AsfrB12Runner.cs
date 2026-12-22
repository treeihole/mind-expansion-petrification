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
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.3 B1-1 acceptance runner (ASFR side, F5/F7 and the ASFR view of F6) plus its
    /// two-pass cold-read counterpart.
/// Live:   -quicktest -me-asfr-smoke -me-asfr-b12
/// Reload: -me-asfr-smoke -me-asfr-b12-reload   (run twice: first confirms & saves,
    ///         second only confirms that a further cold read adds nothing).
    /// The live runner executes real seal -> touch -> unseal jobs, arms one-shot test-only
    /// Harmony faults for exactly the target case and saves M33_B12. The reload runner
    /// never arms anything; the product tick path itself finishes an unfinished pending
    /// handoff on the first cold read. B10 files and expectations are left untouched.
    /// </summary>
    public static class AsfrB12Runner
    {
        public const string Prefix = "[ASFR-B12] ";
        public const string ReloadPrefix = "[ASFR-B12Reload] ";
        public const string SaveName = "M33_B12";
        public const string MarkerFileName = "M33_B12.marker";

        private const float TimeoutSeconds = 600f;
        private const float ReloadTimeoutSeconds = 240f;
        private const int HeartbeatTickInterval = 1000;
        private const int MaterializeTimeoutTicks = 3000;
        private const int TouchTimeoutTicks = 6000;
        private const int UnsealTimeoutTicks = 14000;
        private const int WaitRecoveryTimeoutTicks = 6000;
        private const int F8TimeoutTicks = 3000;
        private const int F8StableTicks = 60;
        private const int ReloadWaitTicks = 1400;
        private const int ReloadConfirmWaitTicks = 120;

        private static readonly string[] CaseOrder =
        {
            // B1-2 real-task cases. B11 remains the F5-F7 fault/remediation regression.
            "A1", "A2", "A3", "N2"
        };

        private static readonly string[] ObsKeys =
        {
            "axes",
            "dailyDayStamp",
            "dailyShame",
            "dailyCorruption",
            "dailyBrainwashing",
            "experienceCount",
            "coreLogCount",
            "memoryCount",
            "memoryNames",
            "dedupeOccurrences",
            "dedupeTick",
            "dedupeKeyPresent",
            "settledKeyCount",
            "settledKeyOccurrences",
            "settledKeyPresent",
            "coreImpressionCount",
            "coreImpressions",
            "coreWitnessPrimary",
            "coreGuideRescuer",
            "coreWitnessIds",
            "asfrImpressionCount",
            "asfrImpressions",
            "asfrRoleSignature",
            "asfrImpressionTicks",
            "asfrPrimary",
            "asfrRescuer",
            "pendingFeedback",
            "feedbackPendingCount",
            "feedbackPendingUid",
            "feedbackShown",
            "feedbackLastTick",
            "pendingHandoffCount",
            "handoffPhase",
            "handoffCoreState",
            "handoffFeedbackState",
            "handoffPrimaryState",
            "handoffRescuerState",
            "handoffFailures",
            "handoffAttempts",
            "handoffEventTick",
            "handoffError",
            "handoffSnapshotTotal",
            "handoffSnapshotIntensity",
            "handoffSnapshotBuckets",
            "activeHandoffCount",
            "handoffPollScans",
            "feedbackQueueCount",
            "handoffDiagnosticDropped",
            "pendingCoreFollowUpCount",
            "coreFollowUpOverflow",
            "subjectSpawned",
            "subjectDead",
            "subjectRecovering",
            "fullySealed",
            "subjectContainer",
            "identityCopiesOnMap",
            "actorSpawned",
            "actorEligible",
            "rescuerSpawned",
            "rescuerEligible",
            "statuePresent",
            "statueInnerId",
            "statueOriginalId",
            "statuePendingTotal",
            "statuePendingIntensity",
            "statuePendingBuckets",
            "statuePendingPublic",
            "statuePendingPrimary",
            "statuePendingSchema",
            "statuePendingKindMask",
            "statuePendingOmittedFragments",
            "statuePendingOmittedEvents",
            "statuePendingActorKnowledge",
            "statuePendingRisk",
            "statuePendingExposure",
            "statuePendingWitnessStatus",
            "statuePendingWitnessId",
            "statuePendingWitnessKnowledge",
            "statuePendingRecognizedActor",
            "statuePendingRecognizedWitness",
            "statuePendingCount",
            "statuePendingFirstTick",
            "statuePendingLastTick",
            "statueObjectiveCount",
            "statueLastObjectiveKey",
            "feedbackMatchesKindOnly",
            "standPresent",
            "standBound",
            "standStatueUid",
            "antidoteTotal",
            "antidoteGround",
            "antidoteCarried",
            "worldPawnContains"
        };

        private static readonly HashSet<string> NonPersistentObsKeys = new HashSet<string>(
            StringComparer.Ordinal)
        {
            "subjectRecovering",
            "worldPawnContains"
        };

        private static readonly HashSet<string> DrugObsKeys = new HashSet<string>(
            StringComparer.Ordinal)
        {
            "antidoteTotal",
            "antidoteGround",
            "antidoteCarried"
        };

        // F7W reload1 volatile keys (explicit, exhaustive): the primary actor is
        // deliberately despawned live, so after save/load the reload context cannot
        // resolve it (FindSpawnedPawn returns null) and Observe reports UNKNOWN for
        // these two keys. The live->reload transition for them is asserted explicitly
        // in VerifyReload1 instead of by equality; every other persistent key is
        // compared in full, exactly like the generic reload1 path.
        private static readonly HashSet<string> F7wReloadVolatileObsKeys = new HashSet<string>(
            StringComparer.Ordinal)
        {
            "actorSpawned",
            "actorEligible"
        };

        private static readonly FieldInfo CoreImpressionsField = typeof(Comp_MindExpansion).GetField(
            "socialImpressions", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CoreDedupeField = typeof(Comp_MindExpansion).GetField(
            "recentDedupeKeys", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CoreDayStampField = typeof(Comp_MindExpansion).GetField(
            "experienceDayStamp", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CoreShameTodayField = typeof(Comp_MindExpansion).GetField(
            "shamePositiveToday", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CoreCorruptionTodayField = typeof(Comp_MindExpansion).GetField(
            "corruptionPositiveToday", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CoreBrainwashingTodayField = typeof(Comp_MindExpansion).GetField(
            "brainwashingPositiveToday", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SocialPendingCountField =
            typeof(Comp_AsfrSocialExperience).GetField(
                "pendingStatueFeedbackCount", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SocialPendingUidField =
            typeof(Comp_AsfrSocialExperience).GetField(
                "pendingStatueFeedbackUid", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly PropertyInfo RecoveryGateProperty = typeof(JobDriver_UnsealStatue)
            .GetProperty("RecoveryGateHook", BindingFlags.Static | BindingFlags.NonPublic);

        public static bool Active;

        private static bool finished;
        private static bool reloadFinished;
        private static float startReal;
        private static int reloadStartTick;
        private static int reloadStage;
        private static int lastHeartbeatTick;

        private static Phase phase;
        private static Map map;
        private static IntVec3 origin;
        private static int currentIndex;
        private static int stepStart;
        private static CaseContext current;
        private static int fixtureSerial;
        private static Dictionary<string, string> baselineObs;
        private static Pawn edgePawn;
        private static int edgeOk;
        private static int edgeFailed;
        private static readonly List<string> edgeReasons = new List<string>();
        private static int edgeE1Applied;
        private static float edgeE1ExpectedShame;
        private static float edgeE1ExpectedCorruption;
        private static float edgeE1ExpectedBrainwashing;
        private static int edgeE4StartTick;
        private static int edgeE3BaseShown;
        private static List<string> edgeE3SetupErrors = new List<string>();
        private static List<string> edgeE4SetupErrors = new List<string>();
        private static List<string> edgeE2SetupErrors = new List<string>();
        private static bool edgeSetupFailed;
        private static string edgeSetupError = "none";
        private static int liveDriftCases;
        private static readonly List<string> liveDriftDetails = new List<string>();
        private static int b12CheckTotal;
        private static int b12CheckOk;
        private static int b12CheckFailed;
        private static readonly List<string> b12CheckFailures = new List<string>();

        private static readonly HashSet<IntVec3> reservedCells = new HashSet<IntVec3>();
        private static readonly Dictionary<string, CaseRecord> records =
            new Dictionary<string, CaseRecord>(StringComparer.Ordinal);
        private static readonly Dictionary<string, CaseContext> contexts =
            new Dictionary<string, CaseContext>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> liveStatusCounts =
            new Dictionary<string, int>(StringComparer.Ordinal);

        private enum Phase
        {
            Setup,
            NextCase,
            WaitMaterialized,
            TouchWait,
            TouchCancelWait,
            AdmireWait,
            UnsealWait,
            Verify,
            WaitRecovery,
            EdgeWait,
            SaveAndFinish,
            Done
        }

        private enum F8Stage
        {
            None,
            AwaitingSuppression,
            AwaitingDisplay,
            AwaitingStable
        }

        private sealed class CaseRecord
        {
            public string Case;
            public string Path = "UNKNOWN";
            public string LiveStatus = "PENDING";
            public string LiveReason = "UNKNOWN";
            public string Uid = "UNKNOWN";
            public string InjectionPoint = "none";
            public string HitException = "none";
            public int SubjectId = -1;
            public int ActorId = -1;
            public int RescuerId = -1;
            public int StandId = -1;
            public int HitCount = -1;
            public bool FaultHit;
            public bool Observable;
            public bool LiveDone;
            public Dictionary<string, string> Obs = new Dictionary<string, string>(StringComparer.Ordinal);
            public Dictionary<string, string> Extra = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private sealed class CaseContext
        {
            public string Case;
            public string Path = "UNKNOWN";
            public string InjectionPoint = "none";
            public Pawn Subject;
            public Pawn Actor;
            public Pawn Rescuer;
            public int SubjectId = -1;
            public int ActorId = -1;
            public int RescuerId = -1;
            public IntVec3 SubjectCell;
            public IntVec3 ActorCell;
            public IntVec3 RescuerCell;
            public IntVec3 DrugCell;
            public Thing_AsfrLivingStatue Statue;
            public Building_AsfrDisplayStand Stand;
            public Thing Antidote;
            public string Uid = string.Empty;
            public int StandId = -1;
            public Comp_MindExpansion Core;
            public Comp_AsfrSocialExperience Social;
            public AsfrStatuePendingExperienceSummary PendingSnapshot;

            public Dictionary<string, string> BeforeObs;
            public Dictionary<string, string> AfterObs;
            public Dictionary<string, string> HitObs;
            public bool HitSnapshotAttempted;
            public Dictionary<string, string> SuppressedObs;
            public Dictionary<string, string> SaveObs;

            public int PendingTotalBefore;
            public int PendingBucketsBefore;
            public int PendingPrimaryBefore = -1;
            public int DrugTotalBefore;

            public Func<Pawn, bool> PreviousRecoveryGate;
            public bool RecoveryGateInstalled;
            public int RecoveryGateTargetCalls;
            public int RecoveryGateOtherCalls;

            public int FaultHitCount;
            public bool FaultHit;
            public string HitExceptionType = "none";
            public string HitRecordingError = "none";

            public int DuplicateCallCount;
            public bool DuplicateReturned;
            public bool DuplicateUnchanged;
            public string DuplicateException = "none";

            public int FeedbackShownBefore;
            public int F8SuppressHits;
            public int F8ShownTick = -1;
            public F8Stage F8Stage;

            public bool SawUnsealJob;
            public int UnsealStartTick;
            public int TouchActorId = -1;
            public int TouchCancelStage;
            public int TouchCancelTick = -1;
            public int ObjectiveCountBefore;
            public string LastObjectiveKeyBefore = string.Empty;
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
        }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                return SmokeRunner.Enabled
            && SmokeRunner.B12ReloadEnabled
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
            reloadFinished = false;
            currentIndex = 0;
            current = null;
            stepStart = 0;
            fixtureSerial = 0;
            startReal = Time.realtimeSinceStartup;
            phase = Phase.Setup;
            map = null;
            origin = IntVec3.Invalid;
            baselineObs = null;
            liveDriftCases = 0;
            liveDriftDetails.Clear();
            b12CheckTotal = 0;
            b12CheckOk = 0;
            b12CheckFailed = 0;
            b12CheckFailures.Clear();
            reservedCells.Clear();
            records.Clear();
            contexts.Clear();
            liveStatusCounts.Clear();
            ResetHeartbeat();
            for (int i = 0; i < CaseOrder.Length; i++)
            {
                records[CaseOrder[i]] = new CaseRecord
                {
                    Case = CaseOrder[i],
                    Path = DefaultPath(CaseOrder[i]),
                    InjectionPoint = DefaultInjectionPoint(CaseOrder[i])
                };
            }

            try
            {
                if (File.Exists(SavePath)) File.Delete(SavePath);
                if (File.Exists(MarkerPath)) File.Delete(MarkerPath);
            }
            catch (Exception ex)
            {
                Log.Warning(Prefix + "stale artifact cleanup failed: " + ex.Message);
            }

            AsfrB11Faults.Install();
            Info("B11 begin save=" + SavePath + " marker=" + MarkerPath
                + " liveOnlyInjection=true coldReadInjection=false"
                + " F5A=" + (AsfrB11Faults.F5aAvailable ? "available" : "notTested:" + AsfrB11Faults.F5aUnavailable)
                + " F5B=" + (AsfrB11Faults.F5bAvailable ? "available" : "notTested:" + AsfrB11Faults.F5bUnavailable)
                + " F6A=" + (AsfrB11Faults.F6aAvailable ? "available:" + AsfrB11Faults.F6aInjectionPoint : "notTested:" + AsfrB11Faults.F6aUnavailable)
                + " F6B=" + (AsfrB11Faults.F6bAvailable ? "available:" + AsfrB11Faults.F6bInjectionPoint : "notTested:" + AsfrB11Faults.F6bUnavailable)
                + " F7A=" + (AsfrB11Faults.F7aAvailable ? "available" : "notTested:" + AsfrB11Faults.F7aUnavailable)
                + " F7B=" + (AsfrB11Faults.F7bAvailable ? "available" : "notTested:" + AsfrB11Faults.F7bUnavailable)
                + " F8=" + (AsfrB11Faults.F8Available ? "available" : "notTested:" + AsfrB11Faults.F8Unavailable));
        }

        public static void Tick()
        {
            if (!Active || finished)
            {
                return;
            }

            if (Time.realtimeSinceStartup - startReal > TimeoutSeconds)
            {
                TimeoutLive();
                return;
            }

            try
            {
                switch (phase)
                {
                    case Phase.Setup: StepSetup(); break;
                    case Phase.NextCase: StepNextCase(); break;
                    case Phase.WaitMaterialized: StepWaitMaterialized(); break;
                    case Phase.TouchWait: StepTouchWait(); break;
                    case Phase.TouchCancelWait: StepTouchCancelWait(); break;
                    case Phase.AdmireWait: StepAdmireWait(); break;
                    case Phase.UnsealWait: StepUnsealWait(); break;
                    case Phase.Verify: StepVerify(); break;
                    case Phase.WaitRecovery: StepWaitRecovery(); break;
                    case Phase.EdgeWait: StepEdgeWait(); break;
                    case Phase.SaveAndFinish: StepSaveAndFinish(); break;
                }
            }
            catch (Exception ex)
            {
                if (current != null && !IsLiveCommitted(current.Case))
                {
                    AbortCurrent("runnerException_" + ex.GetType().Name + "_" + SafeToken(ex.Message), false);
                }
                else
                {
                    Log.Error(Prefix + "B12_FIXTURE outerException in phase=" + phase
                        + " " + ex.GetType().Name + ": " + ex.Message);
                    if (phase == Phase.EdgeWait)
                    {
                        // Edge-gate exceptions must not be swallowed: count the failure and
                        // move on so the suite result becomes FAIL instead of masking it.
                        edgeFailed++;
                        edgeReasons.Add("EDGE_EXCEPTION:" + ex.GetType().Name + "_" + SafeToken(ex.Message));
                        Log.Error(Prefix + "B12_EDGE_EXCEPTION " + ex.GetType().Name + ": " + ex.Message);
                        phase = Phase.NextCase;
                        return;
                    }

                    if (phase == Phase.NextCase || phase == Phase.SaveAndFinish)
                    {
                        FinishLive(false);
                    }
                }
            }
        }

        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                HeartbeatIfDue(false);
            }
        }

        public static void OnLoadedGame()
        {
            Active = true;
            reloadFinished = false;
            reloadStartTick = Now();
            startReal = Time.realtimeSinceStartup;
            reloadStage = 0;
            Dictionary<string, string> marker = ReadMarkerFile();
            string stage = MarkerGet(marker, "stage", "missing");
            if (stage == "live") reloadStage = 1;
            else if (stage == "reloaded") reloadStage = 2;
            ResetHeartbeat();
            InfoReload("loaded isolated M3.3 B11 save; markerStage=" + stage
                + " reloadStage=" + reloadStage
                + " readOnly=" + B(reloadStage == 2) + " injectionArmed=false");
        }

        public static void TickReload()
        {
            if (!Active || reloadFinished)
            {
                return;
            }

            if (Time.realtimeSinceStartup - startReal > ReloadTimeoutSeconds)
            {
                TimeoutReload();
                return;
            }

            int wait = reloadStage == 2 ? ReloadConfirmWaitTicks : ReloadWaitTicks;
            if (Now() - reloadStartTick < wait)
            {
                return;
            }

            try
            {
                if (reloadStage == 1)
                {
                    VerifyReload1();
                }
                else if (reloadStage == 2)
                {
                    VerifyReload2();
                }
                else
                {
                    Dictionary<string, string> marker = ReadMarkerFile();
                    string[] order = ReadOrderFromMarker(marker);
                    for (int i = 0; i < order.Length; i++)
                    {
                        EmitReloadTerminal(order[i], "RELOAD_NOT_TESTED",
                            "reloadStageUnavailable_markerStage_" + SafeToken(MarkerGet(marker, "stage", "missing")),
                            null);
                    }

                    InfoReload("B12_SUMMARY phase=reload result=FAIL reason=markerStageUnavailable");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ReloadPrefix + "FAIL cold read threw " + ex.GetType().Name + ": " + ex.Message);
                Dictionary<string, string> marker = ReadMarkerFile();
                string[] order = ReadOrderFromMarker(marker);
                for (int i = 0; i < order.Length; i++)
                {
                    EmitReloadTerminal(order[i], "RELOAD_MISMATCH",
                        "coldReadException_" + ex.GetType().Name, null);
                }
            }

            FinishReload();
        }

        public static void UpdateReload()
        {
            if (Active && !reloadFinished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                HeartbeatIfDue(true);
            }
        }

        private static void ResetHeartbeat()
        {
            lastHeartbeatTick = Now();
        }

        private static void HeartbeatIfDue(bool reload)
        {
            int now = Now();
            if (now - lastHeartbeatTick < HeartbeatTickInterval)
            {
                return;
            }

            lastHeartbeatTick = now;
            string line = "B12_HEARTBEAT phase=" + phase
                + " case=" + (reload ? "coldRead" : (current != null ? current.Case : "none"))
                + " tick=" + now + " reloadStage=" + reloadStage;
            if (reload) InfoReload(line);
            else Info(line);
        }

        // ==================== LIVE: SETUP AND FIXTURES ====================

        private static void StepSetup()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null || map.mapPawns == null)
            {
                return;
            }

            IntVec3 found;
            if (CellFinder.TryFindRandomCellNear(map.Center, map, 80,
                    c => IsOutdoorStandable(c), out found))
            {
                origin = found;
            }
            else
            {
                origin = CellFinder.TryFindRandomCellNear(map.Center, map, 35,
                    c => IsClearArea(c, map), out found) ? found : map.Center;
            }

            ResearchProjectDef research = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ResearchDefName);
            if (research != null && !research.IsFinished)
            {
                Find.ResearchManager.FinishProject(research, false, null, false);
            }

            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                StopPawnJob(p);
                DisableAllWork(p);
                RemoveBadHediffs(p);
                PrepareNeeds(p);
            }

            Info("B12_SETUP map=" + map.uniqueID + " origin=" + CellText(origin)
                + " caseOrder=" + string.Join(",", CaseOrder)
                + " harmonyOwner=xp.mindexpansion.asfr.b11.live");
            StartComponentEdges();
            RunB12ComponentChecks();
            stepStart = Now();
            phase = Phase.EdgeWait;
        }

        // ==================== COMPONENT-LEVEL EDGE CHECKS ====================
        // These cover the areas the case matrix cannot reach: same-tick consecutive Core
        // settlements, Core active-store saturation, multi-entry ASFR feedback queue and
        // the bounded terminal wait for an off-map dependency. Evidence class: component.

        private static void StartComponentEdges()
        {
            edgeOk = 0;
            edgeFailed = 0;
            edgeReasons.Clear();
            edgeSetupFailed = false;
            edgeSetupError = "none";
            edgeE3SetupErrors = new List<string>();
            edgeE4SetupErrors = new List<string>();
            edgeE2SetupErrors = new List<string>();
            try
            {
                IntVec3 cell = CellFinder.StandableCellNear(origin, map, 12f);
                edgePawn = SpawnAdultAt(cell);
                if (edgePawn == null)
                {
                    edgeSetupFailed = true;
                    edgeSetupError = "edgePawnSpawnFailed";
                    return;
                }

                StopPawnJob(edgePawn);
                DisableAllWork(edgePawn);
                RemoveBadHediffs(edgePawn);
                PrepareNeeds(edgePawn);
                MindExpansionApi.ResetExperienceHistory(edgePawn);
                SetAxes(edgePawn, 25f, 0f, 0f);
                ClearExperienceMemories(edgePawn);
                Comp_MindExpansion core = edgePawn.GetComp<Comp_MindExpansion>();
                Comp_AsfrSocialExperience social = edgePawn.GetComp<Comp_AsfrSocialExperience>();
                if (core == null || social == null)
                {
                    edgeSetupFailed = true;
                    edgeSetupError = "edgePawnComponentsMissing";
                    return;
                }

                // ---- E1: 20 consecutive settlements in ONE tick (no fault). Completed
                // follow-ups must not occupy the active store; 21st same-tick still tracked.
                List<string> e1 = new List<string>();
                edgeE1Applied = 0;
                float expShame = 25f, expCorruption = 0f, expBrainwashing = 0f;
                for (int i = 0; i < 20; i++)
                {
                    MindExpansionExperienceRequest req = new MindExpansionExperienceRequest
                    {
                        SourceId = "b11.edge1." + i,
                        ExperienceKind = MindExpansionExperienceKind.ExternalStructured,
                        Intensity = 0.5f,
                        DedupeKey = "b11-edge1|key|" + i,
                        ReasonKey = "MEASFR_Reason_StatueTouch"
                    };
                    MindExpansionExperienceResult res = MindExpansionApi.RecordExperience(edgePawn, req);
                    if (res.Applied)
                    {
                        edgeE1Applied++;
                        expShame += res.ShameDelta;
                        expCorruption += res.CorruptionDelta;
                        expBrainwashing += res.BrainwashingDelta;
                    }
                }
                edgeE1ExpectedShame = expShame;
                edgeE1ExpectedCorruption = expCorruption;
                edgeE1ExpectedBrainwashing = expBrainwashing;
                if (edgeE1Applied != 20) e1.Add("applied=" + edgeE1Applied);
                if (core.ActiveExperienceFollowUpCount != 0) e1.Add("activeAfterSameTickBatch=" + core.ActiveExperienceFollowUpCount);
                if (core.ExperienceFollowUpDiagnosticCount != 0) e1.Add("diagnostics=" + core.ExperienceFollowUpDiagnosticCount);
                if (core.ExperienceFollowUpOverflowCount != 0) e1.Add("overflow=" + core.ExperienceFollowUpOverflowCount);
                if (core.PendingExperienceFollowUpCount != 0) e1.Add("pending=" + core.PendingExperienceFollowUpCount);
                int e1Memories = CountExperienceMemories(edgePawn);
                if (e1Memories < 1) e1.Add("noMoodGranted=" + e1Memories);
                IReadOnlyList<MindExpansionExperienceRecord> exps = MindExpansionApi.GetRecentExperiences(edgePawn);
                if (exps == null || exps.Count != 20) e1.Add("experiences=" + (exps != null ? exps.Count : -1));
                if (Math.Abs(GetAxisValue(edgePawn, MindExpansionAxis.Shame) - expShame) > 0.002f
                    || Math.Abs(GetAxisValue(edgePawn, MindExpansionAxis.Corruption) - expCorruption) > 0.002f
                    || Math.Abs(GetAxisValue(edgePawn, MindExpansionAxis.Brainwashing) - expBrainwashing) > 0.002f)
                {
                    e1.Add("axesSumMismatch");
                }

                MindExpansionExperienceResult extra = MindExpansionApi.RecordExperience(edgePawn, new MindExpansionExperienceRequest
                {
                    SourceId = "b11.edge1.extra",
                    ExperienceKind = MindExpansionExperienceKind.ExternalStructured,
                    Intensity = 0.25f,
                    DedupeKey = "b11-edge1|key|extra",
                    ReasonKey = "MEASFR_Reason_StatueTouch"
                });
                if (!extra.Applied) e1.Add("extraNotApplied");
                if (extra.FollowUpPending) e1.Add("extraFollowUpPending");
                if (core.PendingExperienceFollowUpCount != 0) e1.Add("pendingAfterExtra=" + core.PendingExperienceFollowUpCount);
                if (core.ExperienceFollowUpOverflowCount != 0) e1.Add("overflowAfterExtra=" + core.ExperienceFollowUpOverflowCount);
                if (e1.Count == 0) { edgeOk++; edgeReasons.Add("E1=EDGE_OK"); }
                else { edgeFailed++; edgeReasons.Add("E1=EDGE_FAIL[" + string.Join("|", e1.ToArray()) + "]"); }

                // ---- E2: active-store saturation with a persistent fault at the separated
                // follow-up entry for 20 same-tick settlements.
                List<string> e2 = new List<string>();
                if (!AsfrB11Faults.F6cAvailable)
                {
                    edgeReasons.Add("E2=NOT_TESTED:" + AsfrB11Faults.F6cUnavailable);
                    edgeFailed++;
                }
                else
                {
                    AsfrB11Faults.ArmF6c("b11-edge2|");
                    int thrown = 0;
                    for (int i = 0; i < 20; i++)
                    {
                        MindExpansionExperienceRequest req = new MindExpansionExperienceRequest
                        {
                            SourceId = "b11.edge2." + i,
                            ExperienceKind = MindExpansionExperienceKind.ExternalStructured,
                            Intensity = 0.5f,
                            DedupeKey = "b11-edge2|key|" + i,
                            ReasonKey = "MEASFR_Reason_StatueTouch"
                        };
                        try
                        {
                            MindExpansionApi.RecordExperience(edgePawn, req);
                        }
                        catch (B11InjectedFaultException)
                        {
                            thrown++;
                        }
                        catch (Exception ex)
                        {
                            e2.Add("unexpected_" + ex.GetType().Name);
                        }
                    }

                    AsfrB11Faults.DisarmF6c();
                    if (thrown != 20) e2.Add("faultThrown=" + thrown);
                    int activeAfterBatch = core.ActiveExperienceFollowUpCount;
                    int diagAfterBatch = core.ExperienceFollowUpDiagnosticCount;
                    if (activeAfterBatch > 16 || activeAfterBatch < 1) e2.Add("active=" + activeAfterBatch);
                    if (diagAfterBatch != 20 - activeAfterBatch) e2.Add("diag=" + diagAfterBatch + "active=" + activeAfterBatch);
                    if (core.ExperienceFollowUpOverflowCount != diagAfterBatch)
                        e2.Add("overflow=" + core.ExperienceFollowUpOverflowCount + "diag=" + diagAfterBatch);
                    if (core.PendingExperienceFollowUpCount != 20) e2.Add("pendingAllTracked=" + core.PendingExperienceFollowUpCount);
                    edgeE2SetupErrors = e2;
                    edgeReasons.Add("E2.setup[" + (e2.Count == 0 ? "OK" : string.Join("|", e2.ToArray())) + "]");
                }

                // ---- E3: two feedback entries queued for one Pawn while asleep. Neither may
                // overwrite the other; both must be shown exactly once after waking.
                List<string> e3 = new List<string>();
                HediffDef anesthetic = DefDatabase<HediffDef>.GetNamedSilentFail("Anesthetic");
                if (anesthetic != null && edgePawn.health != null && edgePawn.health.hediffSet != null
                    && !edgePawn.health.hediffSet.HasHediff(anesthetic, false))
                {
                    edgePawn.health.AddHediff(anesthetic, null);
                }

                edgeE3BaseShown = social.StatueFeedbackShownCount;
                int edgePawnId = edgePawn.thingIDNumber;
                for (int i = 0; i < 2; i++)
                {
                    AsfrStatuePendingExperienceSummary snap = new AsfrStatuePendingExperienceSummary();
                    snap.Record(AsfrStatueInteractionKind.Touch, edgePawnId, edgePawn.LabelShort ?? "edge", false, "edge", Now());
                    if (i == 1)
                    {
                        snap.Record(AsfrStatueInteractionKind.Touch, edgePawnId, edgePawn.LabelShort ?? "edge", false, "edge", Now());
                    }

                    AsfrHandoffPrepareResult pr;
                    string rr;
                    string uid = "B11-EDGE-FB-" + i;
                    bool prep = social.TryPrepareStatuePendingHandoff(uid, edgePawnId, snap, null, out pr, out rr);
                    bool conf = prep && social.ConfirmStatuePendingHandoff(uid, edgePawnId);
                    bool adv = conf && social.AdvanceStatuePendingHandoff(uid, edgePawnId);
                    if (!prep) e3.Add("prep" + i + "=" + rr);
                    if (!conf) e3.Add("confirm" + i + "=false");
                    if (!adv) e3.Add("advance" + i + "=false");
                }

                if (social.PendingStatueFeedbackQueueCount != 2) e3.Add("queue=" + social.PendingStatueFeedbackQueueCount);
                if (!social.PendingStatueFeedback) e3.Add("pendingFlagFalse");
                if (social.StatueFeedbackShownCount != edgeE3BaseShown) e3.Add("shownWhileAsleep=" + social.StatueFeedbackShownCount);
                if (social.PendingStatueHandoffCount != 0) e3.Add("recordsLeft=" + social.PendingStatueHandoffCount);
                if (anesthetic != null && edgePawn.health != null && edgePawn.health.hediffSet != null)
                {
                    foreach (Hediff h in edgePawn.health.hediffSet.hediffs.ToList())
                    {
                        if (h != null && h.def == anesthetic) edgePawn.health.RemoveHediff(h);
                    }
                }

                e3.AddRange(edgeE3SetupErrors);
                edgeE3SetupErrors = e3;
                edgeReasons.Add("E3.setup[" + (e3.Count == 0 ? "OK" : string.Join("|", e3.ToArray())) + "]");

                // ---- E4: dependency (actor id that is not on the map) waits boundedly,
                // polls throttled, then ends as a terminal diagnostic without blocking new
                // handoffs (active capacity freed).
                List<string> e4 = new List<string>();
                AsfrStatuePendingExperienceSummary waitSnap = new AsfrStatuePendingExperienceSummary();
                waitSnap.Record(
                    AsfrStatueInteractionKind.Touch,
                    999999,
                    "GhostActor",
                    "edge",
                    AsfrPendingContactEvidence.ForRecognizedContact(
                        "b11_edge_e4_explicit_recognition_fixture",
                        AsfrEvidenceState.Unknown,
                        string.Empty,
                        string.Empty),
                    Now());
                AsfrHandoffPrepareResult wpr;
                string wrr;
                string waitUid = "B11-EDGE-WAIT-1";
                bool wprep = social.TryPrepareStatuePendingHandoff(waitUid, edgePawnId, waitSnap, null, out wpr, out wrr);
                if (!wprep) e4.Add("prep=" + wrr);
                bool wconf = wprep && social.ConfirmStatuePendingHandoff(waitUid, edgePawnId);
                if (!wconf) e4.Add("confirm=false");
                if (wconf) social.AdvanceStatuePendingHandoff(waitUid, edgePawnId);
                AsfrStatuePendingHandoff rec = social.FindPendingStatueHandoff(waitUid, edgePawnId);
                if (rec == null) e4.Add("recordMissing");
                else if (rec.phase != AsfrHandoffPhase.Active) e4.Add("phaseAfterFirstAdvance=" + rec.phase);
                edgeE4StartTick = Now();
                edgeE4SetupErrors = e4;
                edgeReasons.Add("E4.setup[" + (e4.Count == 0 ? "OK" : string.Join("|", e4.ToArray())) + "]");
            }
            catch (Exception ex)
            {
                edgeSetupFailed = true;
                edgeSetupError = ex.GetType().Name + "_" + SafeToken(ex.Message);
            }
        }

        private static void RecordB12Check(string name, List<string> failures)
        {
            b12CheckTotal++;
            if (failures.Count == 0)
            {
                b12CheckOk++;
                Info("B12_CHECK name=" + name + " result=PASS");
                return;
            }

            b12CheckFailed++;
            string detail = SafeToken(string.Join("|", failures.ToArray()));
            b12CheckFailures.Add(name + ":" + detail);
            Log.Error(Prefix + "B12_CHECK_FAIL name=" + name + " failures=" + detail);
        }

        private static Pawn SpawnB12PawnNearOrigin(int serial)
        {
            IntVec3 cell;
            if (!CellFinder.TryFindRandomCellNear(
                    origin,
                    map,
                    30,
                    c => c != origin && c.Standable(map) && !c.Fogged(map) && c.GetFirstThing<Pawn>(map) == null,
                    out cell))
            {
                return null;
            }

            Pawn p = SpawnAdultAt(cell);
            if (p != null)
            {
                p.rotationTracker.FaceCell(origin);
                DisableAllWork(p);
                RemoveBadHediffs(p);
                PrepareNeeds(p);
            }

            Info("B12_CHECK_PAWN serial=" + serial + " id=" + (p != null ? p.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "none"));
            return p;
        }

        private static void ResetB12Owner(Pawn owner, float shame, float corruption, float brainwashing)
        {
            StopPawnJob(owner);
            DisableAllWork(owner);
            RemoveBadHediffs(owner);
            PrepareNeeds(owner);
            MindExpansionApi.ResetExperienceHistory(owner);
            SetAxes(owner, shame, corruption, brainwashing);
            ClearExperienceMemories(owner);
        }

        private static List<MindExpansionSocialImpression> ReadB12CoreImpressions(Pawn owner)
        {
            Comp_MindExpansion core = owner.GetComp<Comp_MindExpansion>();
            if (core == null || CoreImpressionsField == null) return new List<MindExpansionSocialImpression>();
            return CoreImpressionsField.GetValue(core) as List<MindExpansionSocialImpression>
                ?? new List<MindExpansionSocialImpression>();
        }

        private static AsfrSocialImpression FindB12AsfrImpression(
            Comp_AsfrSocialExperience social,
            Pawn other,
            AsfrImpressionRole role)
        {
            IReadOnlyList<AsfrSocialImpression> list = social.Impressions;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                AsfrSocialImpression item = list[i];
                if (item != null && item.otherPawn == other && item.role == role) return item;
            }

            return null;
        }

        /// <summary>
        /// B1-2 component-level matrix: pure bounded-ledger invariants plus direct ASFR
        /// handoff calls with explicitly constructed evidence. This is COMPONENT evidence,
        /// not a natural gameplay path and not a substitute for the real JobDriver cases.
        /// </summary>
        private static void RunB12ComponentChecks()
        {
            try
            {
                // ---- pure summary: old/unknown, silence, adjacency/evidence merge ----
                List<string> f = new List<string>();
                AsfrStatuePendingExperienceSummary legacy = new AsfrStatuePendingExperienceSummary();
                legacy.buckets.Add(new AsfrStatuePendingActorBucket
                {
                    kind = AsfrStatueInteractionKind.Touch,
                    actorThingId = 901,
                    actorNameSnapshot = "Legacy",
                    count = 1,
                    intensity = 0.75f,
                    mergedInWindow = 1
                });
                legacy.totalCount = 1;
                legacy.totalIntensity = 0.75f;
                if (legacy.perceptionSchema != 0) f.Add("legacyDefaultSchemaNotUnknown");
                if (legacy.HasAny) f.Add("legacyTotalsTreatedAsPerception");
                if (legacy.GetSettlementIntensity() != 0f) f.Add("legacyForcedMinimum");
                RecordB12Check("legacy_unknown_not_settled", f);

                f = new List<string>();
                AsfrStatuePendingExperienceSummary silent = new AsfrStatuePendingExperienceSummary();
                int t0 = Now();
                if (silent.Record(AsfrStatueInteractionKind.Admire, 902, "Admirer", false, "x", t0)) f.Add("admireReturnedTrue");
                if (silent.Record(AsfrStatueInteractionKind.PublicDisplay, 903, "Dweller", true, "x", t0 + 1)) f.Add("displayReturnedTrue");
                if (silent.HasAny || silent.TotalCount != 0 || silent.buckets.Count != 0) f.Add("silentTouchedLedger");
                for (int i = 0; i < 80; i++)
                {
                    silent.Record(AsfrStatueInteractionKind.Admire, 910 + i, "Admirer", true, "x", t0 + 2 + i);
                    silent.Record(AsfrStatueInteractionKind.PublicDisplay, 1200 + i, "Dweller", false, "x", t0 + 82 + i);
                }

                if (silent.TotalCount != 0 || silent.buckets.Count != 0) f.Add("silentConsumedSlots");
                if (!silent.Record(AsfrStatueInteractionKind.Touch, 904, "Toucher", false, "x", t0 + 200)) f.Add("touchRejectedAfterSilence");
                if (silent.TotalCount != 1 || silent.buckets.Count != 1 || silent.PerceivedKindMask != 1) f.Add("touchNotFirstSubjectiveSlot");
                RecordB12Check("silent_never_consumes_subjective_slots", f);

                f = new List<string>();
                AsfrStatuePendingExperienceSummary merge = new AsfrStatuePendingExperienceSummary();
                if (!merge.Record(AsfrStatueInteractionKind.Touch, 1101, "A", false, "loc", 1000)) f.Add("firstRejected");
                if (!merge.Record(AsfrStatueInteractionKind.Touch, 1101, "A", false, "loc", 1100)) f.Add("secondRejected");
                if (merge.buckets.Count != 1 || merge.buckets[0].count != 2 || merge.TotalCount != 2) f.Add("adjacentCompatibleNotMerged");
                if (Math.Abs(merge.TotalIntensity - 1.125f) > 0.0001f) f.Add("diminishingWeight=" + F(merge.TotalIntensity));
                merge.Record(AsfrStatueInteractionKind.Wipe, 1101, "A", false, "loc", 1200);
                merge.Record(AsfrStatueInteractionKind.Touch, 1101, "A", false, "loc", 1300);
                if (merge.buckets.Count != 3 || merge.buckets[0].count != 2
                    || merge.buckets[1].kind != AsfrStatueInteractionKind.Wipe || merge.buckets[1].count != 1
                    || merge.buckets[2].kind != AsfrStatueInteractionKind.Touch || merge.buckets[2].count != 1)
                    f.Add("nonAdjacentOrDifferentKindMerged");
                if ((merge.PerceivedKindMask & 3) != 3) f.Add("kindMask=" + merge.PerceivedKindMask);
                RecordB12Check("adjacent_compatible_merge_only", f);

                f = new List<string>();
                AsfrStatuePendingExperienceSummary places = new AsfrStatuePendingExperienceSummary();
                places.Record(AsfrStatueInteractionKind.Touch, 1201, "B", false, "bedA", 2000);
                places.Record(AsfrStatueInteractionKind.Touch, 1201, "B", true, "dining", 2100);
                places.Record(AsfrStatueInteractionKind.Touch, 1201, "B", false, "bedB", 2200);
                if (places.buckets.Count != 3 || places.TotalCount != 3) f.Add("crossPlaceMerged=" + places.buckets.Count);
                if (places.buckets[0].locationRisk != AsfrEvidenceState.No
                    || places.buckets[1].locationRisk != AsfrEvidenceState.Yes
                    || places.buckets[2].locationKey != "label:bedB") f.Add("locationEvidenceLost");
                RecordB12Check("cross_location_never_merged", f);

                f = new List<string>();
                AsfrStatuePendingExperienceSummary identity = new AsfrStatuePendingExperienceSummary();
                identity.Record(AsfrStatueInteractionKind.Touch, 1301, "C", false, "loc", 3000);
                identity.Record(
                    AsfrStatueInteractionKind.Touch,
                    1301,
                    "C",
                    "loc",
                    AsfrPendingContactEvidence.ForRecognizedContact(
                        "explicit_voice_name_fixture", AsfrEvidenceState.No, string.Empty, "label:loc"),
                    3100);
                if (identity.buckets.Count != 2 || identity.buckets[0].actorKnowledge != AsfrKnowledgeState.Anonymous
                    || identity.buckets[1].actorKnowledge != AsfrKnowledgeState.Recognized)
                    f.Add("anonymousThenRecognizedBackfilledOrMerged=" + identity.buckets.Count);
                AsfrStatuePendingActorBucket named = identity.GetPrimaryRecognizedContactBucket();
                if (named == null || named.actorThingId != 1301 || named.count != 1) f.Add("recognizedSelectionWrong");
                identity.Record(
                    AsfrStatueInteractionKind.Touch,
                    1302,
                    "D",
                    "loc",
                    AsfrPendingContactEvidence.ForRecognizedContact(
                        "explicit_then_anonymous", AsfrEvidenceState.No, string.Empty, "label:loc"),
                    3200);
                identity.Record(AsfrStatueInteractionKind.Touch, 1302, "D", false, "loc", 3300);
                if (identity.buckets.Count != 4) f.Add("recognizedThenAnonymousMerged");
                RecordB12Check("identity_basis_never_backfilled", f);

                f = new List<string>();
                AsfrStatuePendingExperienceSummary cap = new AsfrStatuePendingExperienceSummary();
                for (int i = 0; i < 48; i++)
                {
                    if (!cap.Record(AsfrStatueInteractionKind.Touch, 2000 + i, "N" + i, false, "cap", 5000 + i))
                        f.Add("rejectedEarlyAt" + i);
                }

                if (cap.TotalCount != 48) f.Add("total=" + cap.TotalCount);
                if (cap.buckets.Count != AsfrStatuePendingExperienceSummary.MaxBuckets) f.Add("buckets=" + cap.buckets.Count);
                if (cap.omittedPerceptionFragments != 24 || cap.omittedPerceptionEvents != 24)
                    f.Add("omitted=" + cap.omittedPerceptionFragments + "/" + cap.omittedPerceptionEvents);
                if (cap.Record(AsfrStatueInteractionKind.Touch, 9999, "Overflow", false, "cap", 5100)) f.Add("49thAccepted");
                if (cap.PerceivedKindMask != 1) f.Add("kindMask=" + cap.PerceivedKindMask);
                if (Math.Abs(cap.TotalIntensity - AsfrStatuePendingExperienceSummary.MaxTotalIntensity) > 0.0001f)
                    f.Add("intensityCap=" + F(cap.TotalIntensity));
                if (Math.Abs(cap.GetSettlementIntensity() - AsfrStatuePendingExperienceSummary.MaxTotalIntensity) > 0.0001f)
                    f.Add("settlementIntensityCap=" + F(cap.GetSettlementIntensity()));
                if (cap.Record(AsfrStatueInteractionKind.Admire, 9999, "SilentAfterCap", false, "cap", 5101)
                    || cap.TotalCount != 48) f.Add("silentChangedFullLedger");
                if (!cap.HasOmittedDetails) f.Add("noOmissionMarker");
                // The 49th completed contact is rejected at the 48-event cap: it increments
                // omittedPerceptionEvents (24 -> 25) but not omittedPerceptionFragments (stays 24).
                // Clone must copy both counters faithfully (24/25, item-by-item equal to cap).
                if (cap.omittedPerceptionFragments != 24 || cap.omittedPerceptionEvents != 25)
                    f.Add("omittedAfter49th=" + cap.omittedPerceptionFragments + "/" + cap.omittedPerceptionEvents);
                AsfrStatuePendingExperienceSummary capClone = cap.Clone();
                if (capClone.TotalCount != 48 || capClone.TotalCount != cap.TotalCount
                    || capClone.buckets.Count != 24 || capClone.buckets.Count != cap.buckets.Count
                    || capClone.omittedPerceptionFragments != 24 || capClone.omittedPerceptionEvents != 25
                    || capClone.omittedPerceptionFragments != cap.omittedPerceptionFragments
                    || capClone.omittedPerceptionEvents != cap.omittedPerceptionEvents
                    || capClone.GetSettlementIntensity() != cap.GetSettlementIntensity()
                    || capClone.buckets[23].actorKnowledge != cap.buckets[23].actorKnowledge)
                    f.Add("cloneLostPerceptionEvidence");
                RecordB12Check("bounded_cap_omission_and_clone", f);

                f = new List<string>();
                AsfrStatuePendingExperienceSummary attribution = new AsfrStatuePendingExperienceSummary();
                attribution.Record(AsfrStatueInteractionKind.Touch, 1401, "Toucher", true, "Dining", 6000);
                if (attribution.publicCount != 1) f.Add("publicRiskNotRecorded");
                if (attribution.HasSubjectivePublicExposure) f.Add("roomRiskAloneBecameSubjectivePublicExposure");
                if (attribution.Record(AsfrStatueInteractionKind.Admire, 1402, "OtherTimeObserver", true, "Dining", 6001))
                    f.Add("otherEventObserverEnteredLedger");
                if (attribution.Record(AsfrStatueInteractionKind.PublicDisplay, 1402, "OtherTimeObserver", true, "Dining", 6002))
                    f.Add("displayObserverEnteredLedger");
                if (attribution.buckets.Count != 1 || attribution.buckets[0].actualThirdPartyWitness != AsfrEvidenceState.Unknown)
                    f.Add("otherEventObserverBecameTouchWitness");
                if (attribution.HasSubjectivePublicExposure) f.Add("otherEventObserverMadeTouchPublic");

                AsfrPendingContactEvidence witnessed = AsfrPendingContactEvidence.ForRecognizedContact(
                    "explicit_same_event_witness", AsfrEvidenceState.Yes, "DiningRoom", "room:same");
                witnessed.actualThirdPartyWitness = AsfrEvidenceState.Yes;
                witnessed.witnessThingId = 1403;
                witnessed.witnessNameSnapshot = "Witness";
                witnessed.witnessKnowledge = AsfrKnowledgeState.Recognized;
                witnessed.exposureKnowledge = AsfrExposureKnowledge.PerceivedAtTime;
                if (!attribution.Record(AsfrStatueInteractionKind.Touch, 1404, "Toucher2", "Dining", witnessed, 6003))
                    f.Add("witnessedTouchRejected");
                if (!attribution.HasSubjectivePublicExposure || attribution.publicExposureEvidenceCount != 1)
                    f.Add("sameEventWitnessAndAwarenessNotPublic");
                AsfrStatuePendingActorBucket recognizedWitness = attribution.GetPrimaryRecognizedWitnessBucket();
                if (recognizedWitness == null || recognizedWitness.witnessThingId != 1403)
                    f.Add("recognizedSameEventWitnessMissing");
                RecordB12Check("public_three_layers_and_same_event_binding", f);

                f = new List<string>();
                AsfrStatuePendingExperienceSummary selfWitness = new AsfrStatuePendingExperienceSummary();
                AsfrPendingContactEvidence invalidWitness = AsfrPendingContactEvidence.ForRecognizedContact(
                    "explicit_but_actor_as_witness", AsfrEvidenceState.Yes, "DiningRoom", "room:same");
                invalidWitness.actualThirdPartyWitness = AsfrEvidenceState.Yes;
                invalidWitness.witnessThingId = 1501;
                invalidWitness.witnessNameSnapshot = "ActorNotWitness";
                invalidWitness.witnessKnowledge = AsfrKnowledgeState.Recognized;
                invalidWitness.exposureKnowledge = AsfrExposureKnowledge.PerceivedAtTime;
                selfWitness.Record(AsfrStatueInteractionKind.Touch, 1501, "Actor", "Dining", invalidWitness, 6100);
                if (selfWitness.buckets.Count != 1)
                    f.Add("bucketCount=" + selfWitness.buckets.Count);
                else
                {
                    AsfrStatuePendingActorBucket b = selfWitness.buckets[0];
                    if (b.actualThirdPartyWitness != AsfrEvidenceState.Unknown || b.witnessThingId != -1
                        || b.witnessKnowledge != AsfrKnowledgeState.Unknown) f.Add("actorAcceptedAsThirdPartyWitness");
                }

                if (selfWitness.HasSubjectivePublicExposure) f.Add("actorAsWitnessMadePublic");
                RecordB12Check("primary_actor_never_witness", f);

                // ---- direct component handoff: anonymity, role/kind, no double weight ----
                Pawn owner = SpawnB12PawnNearOrigin(1);
                Pawn actorTouch = SpawnB12PawnNearOrigin(2);
                Pawn actorWipe = SpawnB12PawnNearOrigin(3);
                Pawn actorCoexist = SpawnB12PawnNearOrigin(4);
                Pawn actorPublic = SpawnB12PawnNearOrigin(5);
                Pawn witness = SpawnB12PawnNearOrigin(6);
                Pawn actorPlain = SpawnB12PawnNearOrigin(7);
                Pawn actorNeutral = SpawnB12PawnNearOrigin(8);
                if (owner == null || actorTouch == null || actorWipe == null || actorCoexist == null
                    || actorPublic == null || witness == null || actorPlain == null || actorNeutral == null)
                {
                    f = new List<string> { "pawnSpawnFailed" };
                    RecordB12Check("component_fixture_spawn", f);
                    return;
                }

                Comp_AsfrSocialExperience social = owner.GetComp<Comp_AsfrSocialExperience>();
                if (social == null)
                {
                    f = new List<string> { "socialCompMissing" };
                    RecordB12Check("component_social_comp", f);
                    return;
                }

                f = new List<string>();
                ResetB12Owner(owner, 25f, 0f, 0f);
                AsfrStatuePendingExperienceSummary anonymous = new AsfrStatuePendingExperienceSummary();
                anonymous.Record(AsfrStatueInteractionKind.Touch, actorTouch.thingIDNumber, actorTouch.LabelShort, false, "bedroom", Now());
                int shownBefore = social.StatueFeedbackShownCount;
                bool anonApplied = social.ReceiveStatuePendingExperience(
                    "B12-C-ANON", owner.thingIDNumber, anonymous, null);
                if (!anonApplied) f.Add("receiveNotApplied");
                if (MindExpansionApi.GetRecentExperiences(owner).Count != 1) f.Add("experienceCount=" + MindExpansionApi.GetRecentExperiences(owner).Count);
                if (FindB12AsfrImpression(social, actorTouch, AsfrImpressionRole.Contact) != null)
                    f.Add("anonymousCreatedNamedContact");
                if (ReadB12CoreImpressions(owner).Count != 0) f.Add("anonymousCreatedCoreImpression");
                social.CompTick();
                if (social.StatueFeedbackShownCount != shownBefore + 1) f.Add("feedbackNotShownOnce");
                if (!string.Equals(social.LastStatueFeedbackText, MindExpansionText.T("MEASFR_StatueFeedback_TouchOnly"), StringComparison.Ordinal))
                    f.Add("feedbackText=" + SafeToken(social.LastStatueFeedbackText));
                RecordB12Check("component_anonymous_touch_no_name", f);

                f = new List<string>();
                ResetB12Owner(owner, 25f, 0f, 0f);
                AsfrStatuePendingExperienceSummary touchNamed = new AsfrStatuePendingExperienceSummary();
                touchNamed.Record(
                    AsfrStatueInteractionKind.Touch,
                    actorTouch.thingIDNumber,
                    actorTouch.LabelShort,
                    "bedroom",
                    AsfrPendingContactEvidence.ForRecognizedContact(
                        "component_explicit_recognition_touch", AsfrEvidenceState.No, "Bedroom", "room:test:bedroom"),
                    Now());
                bool touchApplied = social.ReceiveStatuePendingExperience(
                    "B12-C-TOUCH", owner.thingIDNumber, touchNamed, null);
                AsfrSocialImpression touchImp = FindB12AsfrImpression(social, actorTouch, AsfrImpressionRole.Contact);
                if (!touchApplied) f.Add("touchNotApplied");
                if (touchImp == null || touchImp.role != AsfrImpressionRole.Contact
                    || touchImp.reasonKey == null || !touchImp.reasonKey.StartsWith("MEASFR_Social_React_Touch", StringComparison.Ordinal))
                    f.Add("touchRoleOrReason=" + (touchImp != null ? touchImp.reasonKey : "missing"));
                if (ReadB12CoreImpressions(owner).Count != 0) f.Add("namedContactBecameCoreWitness");
                RecordB12Check("component_recognized_touch_keeps_original_kind", f);

                f = new List<string>();
                ResetB12Owner(owner, 25f, 0f, 0f);
                AsfrStatuePendingExperienceSummary wipeNamed = new AsfrStatuePendingExperienceSummary();
                wipeNamed.Record(
                    AsfrStatueInteractionKind.Wipe,
                    actorWipe.thingIDNumber,
                    actorWipe.LabelShort,
                    "bedroom",
                    AsfrPendingContactEvidence.ForRecognizedContact(
                        "component_explicit_recognition_wipe", AsfrEvidenceState.No, "Bedroom", "room:test:bedroom"),
                    Now());
                bool wipeApplied = social.ReceiveStatuePendingExperience(
                    "B12-C-WIPE", owner.thingIDNumber, wipeNamed, null);
                AsfrSocialImpression wipeImp = FindB12AsfrImpression(social, actorWipe, AsfrImpressionRole.Contact);
                if (!wipeApplied) f.Add("wipeNotApplied");
                if (wipeImp == null || wipeImp.role != AsfrImpressionRole.Contact
                    || wipeImp.reasonKey == null || !wipeImp.reasonKey.StartsWith("MEASFR_Social_React_Wipe", StringComparison.Ordinal))
                    f.Add("wipeRoleOrReason=" + (wipeImp != null ? wipeImp.reasonKey : "missing"));
                if (ReadB12CoreImpressions(owner).Count != 0) f.Add("wipeContactBecameCoreWitness");
                RecordB12Check("component_recognized_wipe_not_admire", f);

                f = new List<string>();
                ResetB12Owner(owner, 25f, 0f, 0f);
                AsfrStatuePendingExperienceSummary samePerson = new AsfrStatuePendingExperienceSummary();
                samePerson.Record(
                    AsfrStatueInteractionKind.Touch,
                    actorCoexist.thingIDNumber,
                    actorCoexist.LabelShort,
                    "bedroom",
                    AsfrPendingContactEvidence.ForRecognizedContact(
                        "component_explicit_recognition_coexist", AsfrEvidenceState.No, "Bedroom", "room:test:bedroom"),
                    Now());
                bool coexistApplied = social.ReceiveStatuePendingExperience(
                    "B12-C-COEXIST", owner.thingIDNumber, samePerson, actorCoexist);
                AsfrSocialImpression asContact = FindB12AsfrImpression(social, actorCoexist, AsfrImpressionRole.Contact);
                AsfrSocialImpression asRescuer = FindB12AsfrImpression(social, actorCoexist, AsfrImpressionRole.Rescuer);
                if (!coexistApplied || asContact == null || asRescuer == null)
                    f.Add("rolesNotCoexisting=" + (asContact != null) + "/" + (asRescuer != null));
                else
                {
                    string reason;
                    float combined = social.GetChitchatWeightFactor(actorCoexist, out reason);
                    bool contactStrong = asContact.attitude != AsfrSocialAttitude.Neutral;
                    bool rescuerStrong = asRescuer.attitude != AsfrSocialAttitude.Neutral;
                    AsfrSocialImpression expectedImp;
                    if (contactStrong != rescuerStrong) expectedImp = contactStrong ? asContact : asRescuer;
                    else if (Math.Abs(asContact.chitchatWeightFactor - asRescuer.chitchatWeightFactor) > 0.0001f)
                        expectedImp = asContact.chitchatWeightFactor > asRescuer.chitchatWeightFactor ? asContact : asRescuer;
                    else expectedImp = asRescuer; // same factor/tick: explicit role priority Rescuer > Contact
                    float expected = Mathf.Clamp(expectedImp.chitchatWeightFactor, 0.2f, 3f);
                    if (Math.Abs(combined - expected) > 0.0001f)
                        f.Add("weightNotSingleSalient=" + F(combined) + "expected=" + F(expected));
                    AsfrSocialImpression active = social.GetActiveImpressionFor(actorCoexist);
                    if (active == null || !ReferenceEquals(active, expectedImp)
                        || active.role != expectedImp.role || reason != expectedImp.reasonKey)
                        f.Add("selectedRoleNotHighest");
                    if (Math.Abs(combined - (asContact.chitchatWeightFactor * asRescuer.chitchatWeightFactor)) < 0.0001f)
                        f.Add("rolesMultiplied");
                }

                if (ReadB12CoreImpressions(owner).Count != 0) f.Add("contactOrRescuerBecameCoreImpressions");
                RecordB12Check("component_same_person_roles_coexist_weight_once", f);

                f = new List<string>();
                ResetB12Owner(owner, 25f, 0f, 0f);
                AsfrStatuePendingExperienceSummary publicSnap = new AsfrStatuePendingExperienceSummary();
                AsfrPendingContactEvidence publicEvidence = AsfrPendingContactEvidence.ForRecognizedContact(
                    "component_explicit_public_evidence", AsfrEvidenceState.Yes, "DiningRoom", "room:test:dining");
                publicEvidence.actualThirdPartyWitness = AsfrEvidenceState.Yes;
                publicEvidence.witnessThingId = witness.thingIDNumber;
                publicEvidence.witnessNameSnapshot = witness.LabelShort;
                publicEvidence.witnessKnowledge = AsfrKnowledgeState.Recognized;
                publicEvidence.exposureKnowledge = AsfrExposureKnowledge.PerceivedAtTime;
                publicSnap.Record(
                    AsfrStatueInteractionKind.Touch,
                    actorPublic.thingIDNumber,
                    actorPublic.LabelShort,
                    "Dining",
                    publicEvidence,
                    Now());
                bool publicApplied = social.ReceiveStatuePendingExperience(
                    "B12-C-PUBLIC", owner.thingIDNumber, publicSnap, null);
                IReadOnlyList<MindExpansionExperienceRecord> pubExps = MindExpansionApi.GetRecentExperiences(owner);
                if (!publicApplied || pubExps.Count != 1
                    || pubExps[0].Kind != MindExpansionExperienceKind.PublicExposure)
                    f.Add("coreKindNotPublicExposureOrNotApplied");
                List<MindExpansionSocialImpression> corePub = ReadB12CoreImpressions(owner);
                if (corePub.Count != 1 || corePub[0].Role != MindExpansionSocialRole.Witness
                    || corePub[0].OtherThingId != witness.thingIDNumber)
                    f.Add("coreWitnessNotExactThirdParty=" + corePub.Count);
                AsfrSocialImpression contactPub = FindB12AsfrImpression(social, actorPublic, AsfrImpressionRole.Contact);
                AsfrSocialImpression witnessPub = FindB12AsfrImpression(social, witness, AsfrImpressionRole.Witness);
                if (contactPub == null || contactPub.reasonKey != "MEASFR_Social_React_TouchPublicExposed")
                    f.Add("recognizedContactPublicReason=" + (contactPub != null ? contactPub.reasonKey : "missing"));
                if (witnessPub == null || witnessPub.role != AsfrImpressionRole.Witness)
                    f.Add("witnessRoleMissing");
                RecordB12Check("component_actual_witness_plus_awareness_is_public", f);

                f = new List<string>();
                ResetB12Owner(owner, 25f, 0f, 0f);
                AsfrStatuePendingExperienceSummary roomOnly = new AsfrStatuePendingExperienceSummary();
                roomOnly.Record(
                    AsfrStatueInteractionKind.Touch,
                    actorPlain.thingIDNumber,
                    actorPlain.LabelShort,
                    "Dining",
                    AsfrPendingContactEvidence.ForRecognizedContact(
                        "component_explicit_room_only", AsfrEvidenceState.Yes, "DiningRoom", "room:test:dining"),
                    Now());
                bool roomOnlyApplied = social.ReceiveStatuePendingExperience(
                    "B12-C-ROOMONLY", owner.thingIDNumber, roomOnly, null);
                IReadOnlyList<MindExpansionExperienceRecord> roomExps = MindExpansionApi.GetRecentExperiences(owner);
                AsfrSocialImpression roomContact = FindB12AsfrImpression(social, actorPlain, AsfrImpressionRole.Contact);
                if (!roomOnlyApplied || roomExps.Count != 1
                    || roomExps[0].Kind != MindExpansionExperienceKind.ExternalStructured)
                    f.Add("roomRiskGeneratedPublicCoreExperience");
                if (roomContact == null || !roomContact.reasonKey.StartsWith("MEASFR_Social_React_Touch", StringComparison.Ordinal)
                    || roomContact.reasonKey.Contains("PublicExposed") || roomContact.reasonKey.Contains("PublicIndulgent"))
                    f.Add("roomRiskGeneratedPublicReaction=" + (roomContact != null ? roomContact.reasonKey : "missing"));
                if (ReadB12CoreImpressions(owner).Count != 0) f.Add("roomRiskGeneratedCoreWitness");
                RecordB12Check("component_room_risk_alone_not_public_shame", f);

                f = new List<string>();
                ResetB12Owner(owner, 25f, 60f, 0f);
                AsfrStatuePendingExperienceSummary strongSnap = new AsfrStatuePendingExperienceSummary();
                strongSnap.Record(
                    AsfrStatueInteractionKind.Wipe,
                    actorNeutral.thingIDNumber,
                    actorNeutral.LabelShort,
                    "bedroom",
                    AsfrPendingContactEvidence.ForRecognizedContact(
                        "component_explicit_neutral_first_wipe", AsfrEvidenceState.No, "Bedroom", "room:test:bedroom"),
                    Now());
                bool strongApplied = social.ReceiveStatuePendingExperience(
                    "B12-C-STRONG", owner.thingIDNumber, strongSnap, null);
                AsfrSocialImpression strongImp = FindB12AsfrImpression(social, actorNeutral, AsfrImpressionRole.Contact);
                if (!strongApplied || strongImp == null || strongImp.attitude != AsfrSocialAttitude.Reassured
                    || Math.Abs(strongImp.chitchatWeightFactor - 1.85f) > 0.0001f)
                {
                    f.Add("strongSetupFailed=" + (strongImp != null ? strongImp.reasonKey + "/" + F(strongImp.chitchatWeightFactor) : "missing"));
                }
                else
                {
                    int originalTick = strongImp.lastEventTick;
                    int originalExpiry = strongImp.expiresTick;
                    float originalWeight = strongImp.chitchatWeightFactor;
                    string originalReason = strongImp.reasonKey;
                    AsfrStatuePendingExperienceSummary neutralSnap = new AsfrStatuePendingExperienceSummary();
                    neutralSnap.Record(
                        AsfrStatueInteractionKind.Touch,
                        actorNeutral.thingIDNumber,
                        actorNeutral.LabelShort,
                        "unknown-place",
                        AsfrPendingContactEvidence.ForRecognizedContact(
                            "component_explicit_neutral_second_touch", AsfrEvidenceState.Unknown, string.Empty, string.Empty),
                        Now());
                    bool neutralApplied = social.ReceiveStatuePendingExperience(
                        "B12-C-NEUTRAL", owner.thingIDNumber, neutralSnap, null);
                    AsfrSocialImpression after = FindB12AsfrImpression(social, actorNeutral, AsfrImpressionRole.Contact);
                    if (!neutralApplied || after == null) f.Add("neutralAttemptNotCompleted");
                    else
                    {
                        if (after.lastEventTick != originalTick || after.expiresTick != originalExpiry
                            || after.reasonKey != originalReason
                            || Math.Abs(after.chitchatWeightFactor - originalWeight) > 0.0001f
                            || after.attitude != AsfrSocialAttitude.Reassured)
                            f.Add("neutralOverwroteOrRenewedStrong=" + after.reasonKey + "/" + after.lastEventTick + "/" + after.expiresTick);
                    }
                }

                RecordB12Check("component_neutral_does_not_override_or_renew_strong", f);

                // Despawn all direct-test pawns so they cannot wander into later real Job cases.
                Pawn[] temp = { owner, actorTouch, actorWipe, actorCoexist, actorPublic, witness, actorPlain, actorNeutral };
                for (int i = 0; i < temp.Length; i++)
                {
                    if (temp[i] != null && temp[i].Spawned) temp[i].DeSpawn(DestroyMode.Vanish);
                }
            }
            catch (Exception ex)
            {
                List<string> fatal = new List<string> { "exception_" + ex.GetType().Name + "_" + SafeToken(ex.Message) };
                RecordB12Check("component_matrix_exception", fatal);
                Log.Error(Prefix + "B12_COMPONENT_EXCEPTION " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                Info("B12_CHECK_SUMMARY ok=" + b12CheckOk + " failed=" + b12CheckFailed + " total=" + b12CheckTotal
                    + " failures=" + (b12CheckFailures.Count == 0 ? "none" : SafeToken(string.Join(";", b12CheckFailures.ToArray()))));
            }
        }

        private static int CountExperienceMemories(Pawn p)
        {
            if (p == null || p.needs == null || p.needs.mood == null
                || p.needs.mood.thoughts == null || p.needs.mood.thoughts.memories == null
                || p.needs.mood.thoughts.memories.Memories == null)
            {
                return -1;
            }

            int count = 0;
            foreach (Thought_Memory m in p.needs.mood.thoughts.memories.Memories)
            {
                if (m != null && m.def != null && m.def.defName != null
                    && MindExpansionDefNames.IsExperienceMemory(m.def.defName))
                {
                    count++;
                }
            }

            return count;
        }

        private static void StepEdgeWait()
        {
            Pawn pawn = edgePawn;
            Comp_MindExpansion core = pawn != null ? pawn.GetComp<Comp_MindExpansion>() : null;
            Comp_AsfrSocialExperience social = pawn != null ? pawn.GetComp<Comp_AsfrSocialExperience>() : null;
            if (edgeSetupFailed || pawn == null || core == null || social == null)
            {
                edgeFailed++;
                edgeReasons.Add("EDGE_SETUP_FAIL[" + edgeSetupError + "]");
                Log.Error(Prefix + "B12_EDGE_SETUP_FAIL " + edgeSetupError);
                phase = Phase.NextCase;
                return;
            }

            int now = Now();
            AsfrStatuePendingHandoff waitRec = social.FindPendingStatueHandoff("B11-EDGE-WAIT-1", pawn.thingIDNumber);
            bool e2done = core.ActiveExperienceFollowUpCount == 0;
            int expectedShown = edgeE3BaseShown + 3;
            bool e3done = social.StatueFeedbackShownCount >= expectedShown && social.PendingStatueFeedbackQueueCount == 0;
            bool e4done = waitRec != null && waitRec.phase == AsfrHandoffPhase.Failed;
            bool timedOut = now - stepStart > 5000;
            if (!(e2done && e3done && e4done) && !timedOut)
            {
                return;
            }

            // ---- evaluate E2 final state after tick retries ----
            List<string> e2 = new List<string>(edgeE2SetupErrors);
            if (core.ActiveExperienceFollowUpCount != 0) e2.Add("active=" + core.ActiveExperienceFollowUpCount);
            int diagFinal = core.ExperienceFollowUpDiagnosticCount;
            if (diagFinal < 1) e2.Add("diagTooSmall=" + diagFinal);
            if (core.ExperienceFollowUpOverflowCount != diagFinal) e2.Add("overflow=" + core.ExperienceFollowUpOverflowCount + "diag=" + diagFinal);
            if (core.PendingExperienceFollowUpCount != diagFinal) e2.Add("pendingDiagOnly=" + core.PendingExperienceFollowUpCount);
            if (core.ExperienceFollowUpDiagnosticsDroppedCount != 0) e2.Add("diagDropped=" + core.ExperienceFollowUpDiagnosticsDroppedCount);
            // E1: 21 numeric settlements; E2: 20 numeric settlements; E3: 2; E4: 1
            IReadOnlyList<MindExpansionExperienceRecord> exps = MindExpansionApi.GetRecentExperiences(pawn);
            if (exps == null || exps.Count != 44) e2.Add("experiences=" + (exps != null ? exps.Count : -1));
            int memories = CountExperienceMemories(pawn);
            if (memories < 1) e2.Add("noMoodGranted=" + memories);
            if (e2.Count == 0) { edgeOk++; edgeReasons.Add("E2=EDGE_OK"); }
            else { edgeFailed++; edgeReasons.Add("E2=EDGE_FAIL[" + string.Join("|", e2.ToArray()) + "]"); }

            // ---- evaluate E3 final shown count ----
            List<string> e3 = new List<string>(edgeE3SetupErrors);
            if (social.StatueFeedbackShownCount != expectedShown)
                e3.Add("shown=" + social.StatueFeedbackShownCount + "expected=" + expectedShown);
            if (social.PendingStatueFeedbackQueueCount != 0) e3.Add("queueLeft=" + social.PendingStatueFeedbackQueueCount);
            if (social.PendingStatueFeedback) e3.Add("pendingFlagStillTrue");
            if (e3.Count == 0) { edgeOk++; edgeReasons.Add("E3=EDGE_OK"); }
            else { edgeFailed++; edgeReasons.Add("E3=EDGE_FAIL[" + string.Join("|", e3.ToArray()) + "]"); }

            // ---- evaluate E4 terminal diagnostic + capacity not bricked ----
            List<string> e4 = new List<string>(edgeE4SetupErrors);
            waitRec = social.FindPendingStatueHandoff("B11-EDGE-WAIT-1", pawn.thingIDNumber);
            if (waitRec == null) e4.Add("recordMissing");
            else
            {
                if (waitRec.phase != AsfrHandoffPhase.Failed) e4.Add("phase=" + waitRec.phase);
                if (waitRec.lastError == null || !waitRec.lastError.StartsWith("dependencyUnavailable:primary:", StringComparison.Ordinal))
                    e4.Add("error=" + (waitRec.lastError ?? "null"));
                if (waitRec.dependencyPolls < 2 || waitRec.dependencyPolls > 12)
                    e4.Add("polls=" + waitRec.dependencyPolls);
                if (waitRec.attemptCount > 16) e4.Add("attempts=" + waitRec.attemptCount);
                if (now - edgeE4StartTick < AsfrStatuePendingHandoff.MaxActorWaitTicks)
                    e4.Add("endedTooEarly_" + (now - edgeE4StartTick));
            }

            if (social.ActiveStatueHandoffCount != 0) e4.Add("activeLeft=" + social.ActiveStatueHandoffCount);
            if (social.DiagnosticStatueHandoffCount != 1) e4.Add("diagCount=" + social.DiagnosticStatueHandoffCount);
            if (social.PendingStatueHandoffCount != 1) e4.Add("pendingCount=" + social.PendingStatueHandoffCount);
            if (social.StatueHandoffDiagnosticsDroppedCount != 0) e4.Add("diagDropped=" + social.StatueHandoffDiagnosticsDroppedCount);

            // Capacity after a terminal diagnostic: a new handoff for the same Pawn must be preparable.
            AsfrStatuePendingExperienceSummary probeSnap = new AsfrStatuePendingExperienceSummary();
            probeSnap.Record(AsfrStatueInteractionKind.Touch, pawn.thingIDNumber, "probe", false, "edge", Now());
            AsfrHandoffPrepareResult ppr;
            string prr;
            bool canPrepare = social.TryPrepareStatuePendingHandoff("B11-EDGE-AFTERFAIL-1", pawn.thingIDNumber, probeSnap, null, out ppr, out prr);
            if (!canPrepare) e4.Add("notBrickedPrepareFailed=" + prr);
            else social.CancelPreparedStatuePendingHandoff("B11-EDGE-AFTERFAIL-1", pawn.thingIDNumber);

            // Same-key terminal diagnostic must NOT block a new physical unseal attempt for an
            // existing statue: the new attempt supersedes the old diagnostic (logged).
            AsfrHandoffPrepareResult sameKeyRes;
            string sameKeyReason;
            bool sameKeyPrepared = social.TryPrepareStatuePendingHandoff(
                "B11-EDGE-WAIT-1",
                pawn.thingIDNumber,
                probeSnap,
                null,
                out sameKeyRes,
                out sameKeyReason);
            if (!sameKeyPrepared) e4.Add("sameKeyDiagnosticBlockedNewUnseal=" + sameKeyReason);
            else social.CancelPreparedStatuePendingHandoff("B11-EDGE-WAIT-1", pawn.thingIDNumber);

            if (e4.Count == 0) { edgeOk++; edgeReasons.Add("E4=EDGE_OK"); }
            else { edgeFailed++; edgeReasons.Add("E4=EDGE_FAIL[" + string.Join("|", e4.ToArray()) + "]"); }

            // ---- E5: ShowPendingStatueFeedback throwing from its message path must NOT lose
            // the pending entry: CompTick catches it, the queue stays intact, the next
            // successful tick shows it exactly once. ----
            if (!AsfrB11Faults.F8xAvailable)
            {
                edgeFailed++;
                edgeReasons.Add("E5=NOT_TESTED:" + AsfrB11Faults.F8xUnavailable);
            }
            else if (timedOut)
            {
                // Not evaluated because the edge wait timed out; the timeout itself is
                // counted as a failure below, so this must never read as a pass.
                edgeReasons.Add("E5=NOT_TESTED:edgeTimeout");
            }
            else
            {
                List<string> e5 = new List<string>();
                try
                {
                    int shownBefore = social.StatueFeedbackShownCount;
                    AsfrStatuePendingExperienceSummary fbSnap = new AsfrStatuePendingExperienceSummary();
                    fbSnap.Record(AsfrStatueInteractionKind.Touch, edgePawn.thingIDNumber, edgePawn.LabelShort ?? "edge", false, "edge", Now());
                    AsfrHandoffPrepareResult fpr;
                    string frr;
                    bool fp = social.TryPrepareStatuePendingHandoff("B11-EDGE-FB5-1", edgePawn.thingIDNumber, fbSnap, null, out fpr, out frr);
                    bool fc = fp && social.ConfirmStatuePendingHandoff("B11-EDGE-FB5-1", edgePawn.thingIDNumber);
                    bool fa = fc && social.AdvanceStatuePendingHandoff("B11-EDGE-FB5-1", edgePawn.thingIDNumber);
                    if (!fp) e5.Add("prep=" + frr);
                    if (!fc) e5.Add("confirm=false");
                    if (!fa) e5.Add("advance=false");
                    if (social.PendingStatueFeedbackQueueCount != 1) e5.Add("queueBefore=" + social.PendingStatueFeedbackQueueCount);
                    AsfrB11Faults.ArmF8x(social, edgePawn.thingIDNumber);
                    social.CompTick();
                    if (AsfrB11Faults.F8xHits != 1) e5.Add("faultHits=" + AsfrB11Faults.F8xHits);
                    if (social.StatueFeedbackShownCount != shownBefore) e5.Add("shownAfterThrow=" + social.StatueFeedbackShownCount);
                    if (social.PendingStatueFeedbackQueueCount != 1) e5.Add("queueLostAfterThrow=" + social.PendingStatueFeedbackQueueCount);
                    if (!social.PendingStatueFeedback) e5.Add("pendingFlagLostAfterThrow");
                    social.CompTick();
                    if (social.StatueFeedbackShownCount != shownBefore + 1) e5.Add("shownAfterRetry=" + social.StatueFeedbackShownCount + "expected=" + (shownBefore + 1));
                    if (social.PendingStatueFeedbackQueueCount != 0) e5.Add("queueLeft=" + social.PendingStatueFeedbackQueueCount);
                    if (social.PendingStatueFeedback) e5.Add("pendingFlagStillTrue");
                    if (social.StatueHandoffDiagnosticsDroppedCount != 0) e5.Add("diagDropped=" + social.StatueHandoffDiagnosticsDroppedCount);
                }
                catch (Exception ex)
                {
                    e5.Add("exception_" + ex.GetType().Name);
                }

                if (e5.Count == 0) { edgeOk++; edgeReasons.Add("E5=EDGE_OK"); }
                else { edgeFailed++; edgeReasons.Add("E5=EDGE_FAIL[" + string.Join("|", e5.ToArray()) + "]"); }
            }

            if (timedOut)
            {
                // A timeout is a gate failure even if E2-E4 happen to be complete on the
                // timeout tick and E5 was skipped: resultOk requires edgeFailed == 0.
                edgeFailed++;
                edgeReasons.Add("EDGE_TIMEOUT_waited_" + (now - stepStart));
                Log.Error(Prefix + "B12_EDGE_TIMEOUT waited=" + (now - stepStart));
            }

            Info("B12_EDGE_SUMMARY ok=" + edgeOk + " failed=" + edgeFailed
                + " timedOut=" + B(timedOut)
                + " details=" + SafeToken(string.Join(";", edgeReasons.ToArray())));

            phase = Phase.NextCase;
        }

        private static void StepNextCase()
        {
            if (currentIndex >= CaseOrder.Length)
            {
                phase = Phase.SaveAndFinish;
                return;
            }

            string caseId = CaseOrder[currentIndex];
            current = null;
            AsfrB11Faults.DisarmAll();
            string unavailable = UnavailableReason(caseId);
            if (!string.IsNullOrEmpty(unavailable))
            {
                Info("B12_NOT_TESTED case=" + caseId + " reason=" + SafeToken(unavailable));
                CommitCase(caseId, "NOT_TESTED", "injectionPointUnavailable:" + SafeToken(unavailable), null);
                AdvanceAfterCommit();
                return;
            }

            CaseContext ctx;
            string error;
            if (!TryCreateCase(caseId, out ctx, out error))
            {
                Log.Warning(Prefix + "B12_NOT_EXERCISED case=" + caseId
                    + " reason=fixtureSetup_" + SafeToken(error));
                CommitCase(caseId, "NOT_EXERCISED", "fixtureSetupFailed:" + SafeToken(error), null);
                AdvanceAfterCommit();
                return;
            }

            current = ctx;
            contexts[caseId] = ctx;
            stepStart = Now();
            phase = Phase.WaitMaterialized;
        }

        private static string UnavailableReason(string caseId)
        {
            if (caseId == "F4" && RecoveryGateProperty == null) return "RecoveryGateHookPropertyMissing";
            if (caseId == "F5A") return AsfrB11Faults.F5aAvailable ? null : AsfrB11Faults.F5aUnavailable;
            if (caseId == "F5B") return AsfrB11Faults.F5bAvailable ? null : AsfrB11Faults.F5bUnavailable;
            if (caseId == "F6A") return AsfrB11Faults.F6aAvailable ? null : AsfrB11Faults.F6aUnavailable;
            if (caseId == "F6B") return AsfrB11Faults.F6bAvailable ? null : AsfrB11Faults.F6bUnavailable;
            if (caseId == "F7A") return AsfrB11Faults.F7aAvailable ? null : AsfrB11Faults.F7aUnavailable;
            if (caseId == "F7B") return AsfrB11Faults.F7bAvailable ? null : AsfrB11Faults.F7bUnavailable;
            if (caseId == "F8") return AsfrB11Faults.F8Available ? null : AsfrB11Faults.F8Unavailable;
            if (caseId == "F5C") return AsfrB11Faults.F5cAvailable ? null : AsfrB11Faults.F5cUnavailable;
            return null;
        }

        private static bool TryCreateCase(string caseId, out CaseContext ctx, out string error)
        {
            ctx = new CaseContext
            {
                Case = caseId,
                Path = DefaultPath(caseId),
                InjectionPoint = DefaultInjectionPoint(caseId)
            };
            error = "none";
            try
            {
                IntVec3 site;
                IntVec3[] neighbors;
                if (!TryFindCaseSite(out site, out neighbors))
                {
                    error = "noIsolatedCaseSite";
                    return false;
                }

                ctx.SubjectCell = neighbors[0];
                ctx.ActorCell = neighbors[1];
                ctx.RescuerCell = neighbors[2];
                ctx.DrugCell = neighbors[3];
                ctx.Subject = SpawnAdultAt(ctx.SubjectCell);
                ctx.Actor = SpawnAdultAt(ctx.ActorCell);
                ctx.Rescuer = SpawnAdultAt(ctx.RescuerCell);
                if (ctx.Subject == null || ctx.Actor == null || ctx.Rescuer == null)
                {
                    error = "adultSpawnFailed";
                    return false;
                }

                ctx.SubjectId = ctx.Subject.thingIDNumber;
                ctx.ActorId = ctx.Actor.thingIDNumber;
                ctx.RescuerId = ctx.Rescuer.thingIDNumber;
                Pawn[] roles = { ctx.Subject, ctx.Actor, ctx.Rescuer };
                for (int i = 0; i < roles.Length; i++)
                {
                    StopPawnJob(roles[i]);
                    DisableAllWork(roles[i]);
                    RemoveBadHediffs(roles[i]);
                    PrepareNeeds(roles[i]);
                    if (!MindExpansionEligibility.IsEligibleAdult(roles[i]))
                    {
                        error = "generatedRoleNotEligibleAdult";
                        return false;
                    }
                }

                ThingDef standDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.DisplayStandDefName);
                ThingDef stuff = DefDatabase<ThingDef>.GetNamedSilentFail("BlocksMarble")
                    ?? ThingDefOf.WoodLog;
                if (standDef == null || stuff == null)
                {
                    error = "displayStandDefsMissing";
                    return false;
                }

                ctx.Stand = GenSpawn.Spawn(
                    ThingMaker.MakeThing(standDef, stuff),
                    site,
                    map,
                    Rot4.South) as Building_AsfrDisplayStand;
                if (ctx.Stand == null)
                {
                    error = "displayStandSpawnFailed";
                    return false;
                }

                ctx.Stand.SetFaction(Faction.OfPlayer);
                ctx.StandId = ctx.Stand.thingIDNumber;
                MindExpansionApi.ResetExperienceHistory(ctx.Subject);
                SetAxes(ctx.Subject, 25f, 0f, 0f);
                ClearExperienceMemories(ctx.Subject);
                PrepareNeeds(ctx.Subject);
                bool applied = AsfrApi.Apply(
                    ctx.Subject,
                    "MEASFR_Marble",
                    1f,
                    AsfrSolidificationRules.SourceDebugKey,
                    true);
                if (!applied)
                {
                    error = "AsfrApiApplyFailed";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = "exception_" + ex.GetType().Name + "_" + SafeToken(ex.Message);
                return false;
            }
        }

        private static bool TryFindCaseSite(out IntVec3 site, out IntVec3[] neighbors)
        {
            site = IntVec3.Invalid;
            neighbors = null;
            for (int radius = 4; radius <= 50; radius++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != radius) continue;
                        IntVec3 candidate = new IntVec3(origin.x + dx, origin.y, origin.z + dz);
                        if (!IsVacantCell(candidate)
                            || !IsOutdoorStandable(candidate)
                            || reservedCells.Contains(candidate))
                        {
                            continue;
                        }

                        List<IntVec3> found = new List<IntVec3>();
                        for (int r = 1; r <= 3 && found.Count < 4; r++)
                        {
                            for (int ox = -r; ox <= r && found.Count < 4; ox++)
                            {
                                for (int oz = -r; oz <= r && found.Count < 4; oz++)
                                {
                                    if (Math.Max(Math.Abs(ox), Math.Abs(oz)) != r) continue;
                                    if (ox == 0 && oz == 0) continue;
                                    IntVec3 neighbor = new IntVec3(candidate.x + ox, candidate.y, candidate.z + oz);
                                    if (neighbor == candidate
                                        || reservedCells.Contains(neighbor)
                                        || !IsVacantCell(neighbor))
                                    {
                                        continue;
                                    }

                                    found.Add(neighbor);
                                    if (found.Count >= 4) break;
                                }
                            }
                        }

                        if (found.Count < 4) continue;
                        site = candidate;
                        neighbors = found.Take(4).ToArray();
                        reservedCells.Add(site);
                        for (int i = 0; i < neighbors.Length; i++) reservedCells.Add(neighbors[i]);
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsVacantCell(IntVec3 c)
        {
            if (!c.IsValid || map == null || !c.InBounds(map) || c.Fogged(map) || !c.Standable(map))
            {
                return false;
            }

            if (c.GetEdifice(map) != null || c.GetFirstThing<Pawn>(map) != null)
            {
                return false;
            }

            List<Thing> things = c.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t == null || t.def == null) continue;
                if (t is Plant || t is Building || t is Pawn || t.def.category == ThingCategory.Item)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsOutdoorStandable(IntVec3 c)
        {
            if (map == null || !c.IsValid || !c.InBounds(map) || c.Fogged(map) || !c.Standable(map))
            {
                return false;
            }

            Room room = c.GetRoom(map);
            return room == null || room.PsychologicallyOutdoors;
        }

        private static bool IsClearArea(IntVec3 center, Map m)
        {
            for (int dz = -2; dz <= 2; dz++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m) || c.Fogged(m) || !c.Standable(m) || c.GetEdifice(m) != null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static void StepWaitMaterialized()
        {
            if (Now() - stepStart < 6)
            {
                return;
            }

            CaseContext ctx = current;
            if (ctx == null) return;

            Thing_AsfrLivingStatue statue;
            if (!Thing_AsfrLivingStatue.TryGetStatueForPawn(ctx.Subject, out statue)
                || statue == null
                || !statue.Spawned)
            {
                if (Now() - stepStart > MaterializeTimeoutTicks)
                {
                    AbortCurrent("materializationTimeout", true);
                }

                return;
            }

            if (statue.InnerPawn != ctx.Subject
                || statue.OriginalPawnId != ctx.SubjectId
                || string.IsNullOrEmpty(statue.StatueUid))
            {
                AbortCurrent("materializedIdentityMismatch", false);
                return;
            }

            ctx.Statue = statue;
            ctx.Uid = statue.StatueUid;
            statue.Position = ctx.Stand.Position;
            ctx.Stand.BindDisplayedStatue(statue, "B11Fixture");
            if (!ctx.Stand.HasDisplayedStatue
                || !ReferenceEquals(ctx.Stand.DisplayedStatue, statue))
            {
                AbortCurrent("displayStandBindFailed", false);
                return;
            }

            MindExpansionApi.ResetExperienceHistory(ctx.Subject);
            SetAxes(ctx.Subject, 25f, 0f, 0f);
            ClearExperienceMemories(ctx.Subject);
            PrepareNeeds(ctx.Subject);
            ctx.Core = ctx.Subject.GetComp<Comp_MindExpansion>();
            ctx.Social = ctx.Subject.GetComp<Comp_AsfrSocialExperience>();
            if (ctx.Core == null || ctx.Social == null)
            {
                AbortCurrent("subjectComponentsMissing", false);
                return;
            }

            fixtureSerial++;
            Info("B12_FIXTURE case=" + ctx.Case
                + " serial=" + fixtureSerial
                + " subject=" + ctx.SubjectId
                + " actor=" + ctx.ActorId
                + " rescuer=" + ctx.RescuerId
                + " uid=" + ctx.Uid
                + " standId=" + ctx.StandId
                + " site=" + CellText(ctx.Stand.Position)
                + " construction=real-AsfrApi.Apply+test-stand-binding"
                + " axesBaseline=25.000/0.000/0.000");

            if (ctx.Case == "A2")
            {
                StartAdmire();
                return;
            }

            // A1 = real anonymous Touch -> normal unseal.
            // A3 = real Touch cancelled before completion -> empty unseal.
            // N2 = real anonymous Touch kept pending in the sealed statue across save/reload.
            StartTouch();
        }

        private static void StartTouch()
        {
            CaseContext ctx = current;
            if (ctx == null || ctx.Statue == null) return;

            Pawn toucher = ctx.Actor;
            ctx.TouchActorId = toucher != null ? toucher.thingIDNumber : -1;
            StopPawnJob(ctx.Actor);
            StopPawnJob(ctx.Rescuer);
            PlacePawn(ctx.Actor, ctx.ActorCell);
            PlacePawn(ctx.Rescuer, ctx.RescuerCell);
            ctx.ObjectiveCountBefore = ctx.Statue.ObjectiveHistory != null ? ctx.Statue.ObjectiveHistory.Count : 0;
            ctx.LastObjectiveKeyBefore = ctx.Statue.ObjectiveHistory != null && ctx.Statue.ObjectiveHistory.Count > 0
                ? (ctx.Statue.ObjectiveHistory[ctx.Statue.ObjectiveHistory.Count - 1].eventKey ?? string.Empty)
                : "none";
            FloatMenuOption option = FindTouchOption(ctx.Statue, toucher);
            if (option == null || option.action == null)
            {
                AbortCurrent("touchMenuOptionMissing", false);
                return;
            }

            option.action();
            if (toucher.CurJobDef == null
                || toucher.CurJobDef.defName != AsfrSolidificationRules.TouchStatueJobDefName)
            {
                AbortCurrent("touchMenuDidNotCreateJob", false);
                return;
            }

            stepStart = Now();
            phase = ctx.Case == "A3" ? Phase.TouchCancelWait : Phase.TouchWait;
        }

        private static void StartAdmire()
        {
            CaseContext ctx = current;
            if (ctx == null || ctx.Statue == null) return;
            StopPawnJob(ctx.Actor);
            StopPawnJob(ctx.Rescuer);
            PlacePawn(ctx.Actor, ctx.ActorCell);
            ctx.ObjectiveCountBefore = ctx.Statue.ObjectiveHistory != null ? ctx.Statue.ObjectiveHistory.Count : 0;
            ctx.LastObjectiveKeyBefore = ctx.Statue.ObjectiveHistory != null && ctx.Statue.ObjectiveHistory.Count > 0
                ? (ctx.Statue.ObjectiveHistory[ctx.Statue.ObjectiveHistory.Count - 1].eventKey ?? string.Empty)
                : "none";
            Job job = JobDriver_AdmireSealedPawn.TryCreateJobForStatue(ctx.Actor, ctx.Statue);
            if (job == null)
            {
                job = JobDriver_AdmireSealedPawn.TryCreateJob(ctx.Actor, ctx.Stand);
            }

            if (job == null)
            {
                AbortCurrent("admireJobCreationFailed", false);
                return;
            }

            ctx.TouchActorId = ctx.Actor.thingIDNumber;
            if (!ctx.Actor.jobs.TryTakeOrderedJob(job, JobTag.Misc))
            {
                AbortCurrent("admireJobRejected", false);
                return;
            }

            stepStart = Now();
            phase = Phase.AdmireWait;
        }

        private static void StepAdmireWait()
        {
            CaseContext ctx = current;
            if (ctx == null) return;
            bool running = ctx.Actor != null && ctx.Actor.CurJobDef != null
                && ctx.Actor.CurJobDef.defName == AsfrSolidificationRules.AdmireSealedJobDefName;
            if (running)
            {
                if (Now() - stepStart > TouchTimeoutTicks) AbortCurrent("admireJobTimeout", true);
                return;
            }

            // Let the end-of-job settle action run before reading the ledger.
            if (Now() - stepStart < 5)
            {
                return;
            }

            AsfrStatuePendingExperienceSummary pending = ctx.Statue.PendingExperience;
            if (pending.HasAny || pending.TotalCount != 0 || pending.buckets.Count != 0
                || pending.GetPrimaryRecognizedContactBucket() != null)
            {
                AbortCurrent("silentAdmireCreatedSubjectivePending", false);
                return;
            }

            Info("B12_INPUT case=" + ctx.Case
                + " path=real.JobDriver_AdmireSealedPawn"
                + " subject=" + ctx.SubjectId
                + " actor=" + ctx.ActorId
                + " pendingTotal=" + pending.TotalCount
                + " perceivedKindMask=" + pending.PerceivedKindMask
                + " objectiveEvents=" + ctx.Statue.ObjectiveHistory.Count
                + " effectiveSubjectiveInput=false");
            StartUnseal();
        }

        private static void StepTouchCancelWait()
        {
            CaseContext ctx = current;
            if (ctx == null) return;
            int now = Now();
            if (ctx.TouchCancelStage == 0)
            {
                // Cancel well after the real job starts walking/working but well before
                // the 150-tick progress bar can complete.
                if (now - stepStart < 20) return;
                if (ctx.Actor == null || ctx.Actor.CurJobDef == null
                    || ctx.Actor.CurJobDef.defName != AsfrSolidificationRules.TouchStatueJobDefName)
                {
                    AbortCurrent("touchJobEndedBeforeControlledCancel", false);
                    return;
                }

                StopPawnJob(ctx.Actor);
                ctx.TouchCancelStage = 1;
                ctx.TouchCancelTick = now;
                return;
            }

            if (ctx.TouchCancelStage == 1)
            {
                if (now - ctx.TouchCancelTick < 3) return;
                AsfrStatuePendingExperienceSummary pending = ctx.Statue.PendingExperience;
                if (pending.HasAny || pending.TotalCount != 0 || pending.buckets.Count != 0
                    || pending.PerceivedKindMask != 0
                    || (ctx.Statue.ObjectiveHistory != null ? ctx.Statue.ObjectiveHistory.Count : 0) != ctx.ObjectiveCountBefore)
                {
                    AbortCurrent("cancelledTouchStillAccounted", false);
                    return;
                }

                ctx.TouchCancelStage = 2;
                Info("B12_INPUT case=" + ctx.Case
                    + " path=real.JobDriver_TouchLivingStatue.cancelled"
                    + " subject=" + ctx.SubjectId
                    + " actor=" + ctx.ActorId
                    + " pendingTotal=0 objectiveCount=" + ctx.ObjectiveCountBefore
                    + " objectiveDelta=0 cancelledBeforeCompletion=true");
                StartUnseal();
            }
        }

        private static void StepTouchWait()
        {
            CaseContext ctx = current;
            if (ctx == null) return;

            Pawn toucher = ctx.TouchActorId == ctx.RescuerId ? ctx.Rescuer : ctx.Actor;
            bool running = toucher != null && toucher.CurJobDef != null
                && toucher.CurJobDef.defName == AsfrSolidificationRules.TouchStatueJobDefName;
            if (running)
            {
                if (Now() - stepStart > TouchTimeoutTicks) AbortCurrent("touchJobTimeout", true);
                return;
            }

            AsfrStatuePendingExperienceSummary pending = ctx.Statue.PendingExperience;
            AsfrStatuePendingActorBucket primary = pending.GetPrimaryActorBucket();
            bool exactlyOne = pending.TotalCount == 1
                && pending.buckets.Count == 1
                && primary != null
                && primary.actorThingId == ctx.TouchActorId
                && primary.kind == AsfrStatueInteractionKind.Touch
                && primary.count == 1;
            if (!exactlyOne)
            {
                AbortCurrent("touchPendingMismatch_total" + pending.TotalCount
                    + "_buckets" + pending.buckets.Count, false);
                return;
            }

            if (primary.actorKnowledge != AsfrKnowledgeState.Anonymous
                || pending.GetPrimaryRecognizedContactBucket() != null
                || pending.perceptionSchema != AsfrStatuePendingExperienceSummary.CurrentPerceptionSchema
                || pending.GetSettlementIntensity() <= 0f)
            {
                AbortCurrent("realTouchNotAnonymousPerception", false);
                return;
            }

            Info("B12_INPUT case=" + ctx.Case
                + " path=real.JobDriver_TouchLivingStatue"
                + " subject=" + ctx.SubjectId
                + " primaryActor=" + ctx.TouchActorId
                + " pendingTotal=" + pending.TotalCount
                + " pendingBuckets=" + pending.buckets.Count
                + " pendingIntensity=" + F(pending.TotalIntensity)
                + " publicCount=" + pending.publicCount
                + " primaryKind=" + primary.kind
                + " primaryCount=" + primary.count
                + " actorKnowledge=" + primary.actorKnowledge
                + " locationRisk=" + primary.locationRisk
                + " exposureKnowledge=" + primary.exposureKnowledge
                + " actualThirdPartyWitness=" + primary.actualThirdPartyWitness
                + " perceptionSchema=" + pending.perceptionSchema
                + " effectiveInput=true");

            if (ctx.Case == "N2")
            {
                if (primary.actualThirdPartyWitness != AsfrEvidenceState.Unknown
                    || primary.witnessThingId >= 0
                    || primary.witnessKnowledge != AsfrKnowledgeState.Unknown
                    || primary.exposureKnowledge != AsfrExposureKnowledge.Unknown
                    || pending.publicExposureEvidenceCount != 0
                    || pending.PerceivedKindMask != (1 << (int)AsfrStatueInteractionKind.Touch))
                {
                    AbortCurrent("n2LedgerContentMismatch", false);
                    return;
                }

                // Persist the still-sealed statue and its bounded anonymous perception
                // ledger for an independent cold read; do not unseal it in live.
                ctx.AfterObs = Observe(ctx);
                CommitCurrent("PENDING_LEDGER_AT_SAVE", "real-anonymous-touch-ledger-retained-in-sealed-statue");
                return;
            }

            StartUnseal();
        }

        private static void StartUnseal()
        {
            CaseContext ctx = current;
            if (ctx == null) return;

            try
            {
                if (ctx.Case == "F7W" && ctx.Actor != null && ctx.Actor.Spawned)
                {
                    // F7W: the primary toucher leaves the map before the handoff; the primary
                    // impression dependency must wait boundedly and end as a terminal diagnostic
                    // (no per-tick map scan forever).
                    ctx.Actor.DeSpawn(DestroyMode.Vanish);
                }

                StopPawnJob(ctx.Rescuer);
                PlacePawn(ctx.Rescuer, ctx.RescuerCell);
                PlacePawn(ctx.Actor, ctx.ActorCell);
                ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.AntidoteItemDefName);
                if (antidoteDef == null)
                {
                    AbortCurrent("antidoteDefMissing", false);
                    return;
                }

                Thing stack = ThingMaker.MakeThing(antidoteDef);
                stack.stackCount = 1;
                Thing placed;
                if (!GenPlace.TryPlaceThing(stack, ctx.DrugCell, map, ThingPlaceMode.Near, out placed)
                    || placed == null
                    || placed.Destroyed)
                {
                    AbortCurrent("antidotePlacementFailed", false);
                    return;
                }

                placed.SetForbidden(false, false);
                ctx.Antidote = placed;
                DrugCounts before = CountAntidotes();
                ctx.DrugTotalBefore = before.Total;
                ctx.BeforeObs = Observe(ctx);
                ctx.PendingSnapshot = ctx.Statue.PendingExperience.Clone();
                AsfrStatuePendingExperienceSummary pending = ctx.Statue.PendingExperience;
                ctx.PendingTotalBefore = pending.TotalCount;
                ctx.PendingBucketsBefore = pending.buckets.Count;
                AsfrStatuePendingActorBucket primary = pending.GetPrimaryActorBucket();
                ctx.PendingPrimaryBefore = primary != null ? primary.actorThingId : -1;
                ctx.FeedbackShownBefore = IntFromObs(ctx.BeforeObs, "feedbackShown");

                Info("B12_BEFORE case=" + ctx.Case
                    + " subject=" + ctx.SubjectId + " actor=" + ctx.ActorId + " rescuer=" + ctx.RescuerId
                    + " uid=" + ctx.Uid
                    + " " + ObsToText(ctx.BeforeObs));

                string source = "asfr.statue|" + ctx.Uid;
                string dedupe = source + "|" + ctx.SubjectId;
                if (ctx.Case == "F4")
                {
                    InstallRecoveryGate(ctx);
                }
                else if (ctx.Case == "F5A")
                {
                    AsfrB11Faults.ArmF5a(ctx.SubjectId, ctx.Uid);
                }
                else if (ctx.Case == "F5B")
                {
                    AsfrB11Faults.ArmF5b(ctx.Social, ctx.SubjectId);
                }
                else if (ctx.Case == "F6A")
                {
                    ctx.InjectionPoint = AsfrB11Faults.F6aInjectionPoint;
                    AsfrB11Faults.ArmF6a(ctx.Core, source, dedupe);
                }
                else if (ctx.Case == "F6B")
                {
                    ctx.InjectionPoint = AsfrB11Faults.F6bInjectionPoint;
                    AsfrB11Faults.ArmF6b(ctx.Core, dedupe);
                }
                else if (ctx.Case == "F7A")
                {
                    AsfrB11Faults.ArmF7a(ctx.SubjectId, ctx.ActorId);
                }
                else if (ctx.Case == "F7B")
                {
                    AsfrB11Faults.ArmF7b(ctx.Social, ctx.RescuerId);
                }
                else if (ctx.Case == "F8")
                {
                    AsfrB11Faults.ArmF8(ctx.Social, ctx.SubjectId);
                }
                else if (ctx.Case == "F5C")
                {
                    AsfrB11Faults.ArmF5c(ctx.Social, ctx.SubjectId);
                }

                Info("B12_ARM case=" + ctx.Case
                    + " injectionPoint=" + ctx.InjectionPoint
                    + " subject=" + ctx.SubjectId
                    + " actor=" + ctx.ActorId
                    + " rescuer=" + ctx.RescuerId
                    + " uid=" + ctx.Uid
                    + " f8DisplayHold=" + B(ctx.Case == "F8")
                    + " liveOnly=true");

                Job job = JobDriver_UnsealStatue.CreateJob(ctx.Statue, ctx.Antidote);
                bool took = job != null && ctx.Rescuer.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                if (!took)
                {
                    AbortCurrent("unsealJobNotTaken", false);
                    return;
                }

                ctx.SawUnsealJob = ctx.Rescuer.CurJobDef != null
                    && ctx.Rescuer.CurJobDef.defName == AsfrSolidificationRules.UnsealStatueJobDefName;
                ctx.UnsealStartTick = Now();
                stepStart = Now();
                phase = Phase.UnsealWait;
            }
            catch (Exception ex)
            {
                AbortCurrent("startUnsealException_" + ex.GetType().Name + "_" + SafeToken(ex.Message), false);
            }
        }

        private static void InstallRecoveryGate(CaseContext ctx)
        {
            if (RecoveryGateProperty == null) return;
            ctx.PreviousRecoveryGate = RecoveryGateProperty.GetValue(null) as Func<Pawn, bool>;
            Func<Pawn, bool> previous = ctx.PreviousRecoveryGate;
            Func<Pawn, bool> gate = delegate(Pawn p)
            {
                if (p != null && p.thingIDNumber == ctx.SubjectId)
                {
                    ctx.RecoveryGateTargetCalls++;
                    return false;
                }

                ctx.RecoveryGateOtherCalls++;
                return previous == null || previous(p);
            };
            RecoveryGateProperty.SetValue(null, gate);
            ctx.RecoveryGateInstalled = true;
        }

        private static void ResetRecoveryGate(CaseContext ctx)
        {
            if (ctx == null || !ctx.RecoveryGateInstalled || RecoveryGateProperty == null) return;
            try
            {
                RecoveryGateProperty.SetValue(null, ctx.PreviousRecoveryGate);
            }
            catch
            {
            }

            ctx.RecoveryGateInstalled = false;
        }

        private static void StepUnsealWait()
        {
            CaseContext ctx = current;
            if (ctx == null) return;

            bool onUnseal = ctx.Rescuer.CurJobDef != null
                && ctx.Rescuer.CurJobDef.defName == AsfrSolidificationRules.UnsealStatueJobDefName;
            if (onUnseal) ctx.SawUnsealJob = true;
            int elapsed = Now() - ctx.UnsealStartTick;

            if (ctx.Case == "F4" || ctx.Case == "F5A")
            {
                if (onUnseal || (!ctx.SawUnsealJob && elapsed < 120))
                {
                    if (elapsed > UnsealTimeoutTicks) AbortCurrent("refusedUnsealJobTimeout", true);
                    return;
                }

                EndInjectionWindows(ctx, false);
                DropCarriedAntidote(ctx.Rescuer);
                phase = Phase.Verify;
                return;
            }

            if (ctx.Statue != null && !ctx.Statue.Destroyed)
            {
                if (onUnseal || (!ctx.SawUnsealJob && elapsed < 120))
                {
                    if (elapsed > UnsealTimeoutTicks) AbortCurrent("unsealJobTimeout", true);
                    return;
                }

                EndInjectionWindows(ctx, ctx.Case == "F8");
                phase = Phase.Verify;
                return;
            }

            EndInjectionWindows(ctx, ctx.Case == "F8");
            phase = Phase.Verify;
        }

        private static void EndInjectionWindows(CaseContext ctx, bool keepF8Hold)
        {
            ResetRecoveryGate(ctx);
            if (!keepF8Hold)
            {
                AsfrB11Faults.DisarmAll();
            }
        }

        private static void DropCarriedAntidote(Pawn p)
        {
            if (p == null || p.carryTracker == null || p.carryTracker.CarriedThing == null) return;
            Thing dropped;
            p.carryTracker.TryDropCarriedThing(p.Position, ThingPlaceMode.Near, out dropped);
        }

        // ==================== LIVE: VERIFY ====================

        private static void StepVerify()
        {
            CaseContext ctx = current;
            if (ctx == null) return;

            if (ctx.Case == "F8")
            {
                StepVerifyF8(ctx);
                return;
            }

            EndInjectionWindows(ctx, false);
            SyncHitCount(ctx);

            if (ctx.Case == "F7A")
            {
                try
                {
                    ctx.AfterObs = Observe(ctx);
                }
                catch (Exception ex)
                {
                    AbortCurrent("observeException_" + ex.GetType().Name, false);
                    return;
                }

                string statusA;
                string reasonA;
                EvaluateCase(ctx, out statusA, out reasonA);
                CommitCurrent(statusA, reasonA);
                return;
            }

            if (NeedsRecoveryWait(ctx.Case))
            {
                // Wait for the product's own tick path to finish the pending work (or for a
                // normal case to show its queued feedback exactly once).
                ctx.AfterObs = Observe(ctx);
                stepStart = Now();
                bool ready = IsRecoverySettled(ctx);
                if (!ready)
                {
                    phase = Phase.WaitRecovery;
                    return;
                }
            }
            else
            {
                try
                {
                    ctx.AfterObs = Observe(ctx);
                }
                catch (Exception ex)
                {
                    AbortCurrent("observeException_" + ex.GetType().Name, false);
                    return;
                }
            }

            FinalizeVerify(ctx);
        }

        private static bool IsRecoverySettled(CaseContext ctx)
        {
            if (ctx.Social == null) return false;
            if (ctx.Case == "F7W")
            {
                AsfrStatuePendingHandoff rec = ctx.Social.FindPendingStatueHandoff(ctx.Uid, ctx.SubjectId);
                return rec != null && rec.phase == AsfrHandoffPhase.Failed
                    && !ctx.Social.PendingStatueFeedback
                    && ctx.Social.StatueFeedbackShownCount == ctx.FeedbackShownBefore + 1;
            }

            if (ctx.Social.PendingStatueHandoffCount > 0) return false;
            if (ctx.Social.PendingStatueFeedback) return false;
            return ctx.Social.StatueFeedbackShownCount == ctx.FeedbackShownBefore + 1;
        }

        private static void StepWaitRecovery()
        {
            CaseContext ctx = current;
            if (ctx == null) return;
            if (IsRecoverySettled(ctx))
            {
                ctx.AfterObs = Observe(ctx);
                FinalizeVerify(ctx);
                return;
            }

            if (Now() - stepStart > WaitRecoveryTimeoutTicks)
            {
                try
                {
                    ctx.AfterObs = Observe(ctx);
                }
                catch
                {
                    ctx.AfterObs = UnknownObs();
                }

                CommitCurrent("TIMEOUT", "waitRecoveryTimeout_pendingHandoffs_"
                    + ctx.Social.PendingStatueHandoffCount
                    + "_pendingFeedback_" + B(ctx.Social.PendingStatueFeedback)
                    + "_feedbackShown_" + ctx.Social.StatueFeedbackShownCount);
            }
        }

        private static void FinalizeVerify(CaseContext ctx)
        {
            EndInjectionWindows(ctx, false);
            SyncHitCount(ctx);
            if (ctx.Case == "F3" && ctx.PendingSnapshot != null)
            {
                Dictionary<string, string> beforeDuplicate = Observe(ctx);
                ctx.DuplicateCallCount++;
                try
                {
                    ctx.DuplicateReturned = ctx.Social.ReceiveStatuePendingExperience(
                        ctx.Uid,
                        ctx.SubjectId,
                        ctx.PendingSnapshot,
                        ctx.Rescuer);
                }
                catch (Exception duplicateException)
                {
                    ctx.DuplicateReturned = false;
                    ctx.DuplicateException = duplicateException.GetType().Name + "_"
                        + SafeToken(duplicateException.Message);
                }

                Dictionary<string, string> afterDuplicate = Observe(ctx);
                ctx.DuplicateUnchanged = ObsEqual(beforeDuplicate, afterDuplicate, false);
                ctx.AfterObs = afterDuplicate;
                Info("B12_DUPLICATE case=F3 path=component.ReceiveStatuePendingExperience"
                    + " callCount=1 returnValue=" + B(ctx.DuplicateReturned)
                    + " sameKey=" + (ctx.Uid + "|" + ctx.SubjectId)
                    + " unchanged=" + B(ctx.DuplicateUnchanged)
                    + " exception=" + ctx.DuplicateException
                    + " note=component-evidence-not-abnormal-replay");
            }

            string status;
            string reason;
            EvaluateCase(ctx, out status, out reason);
            CommitCurrent(status, reason);
        }

        private static void StepVerifyF8(CaseContext ctx)
        {
            if (ctx.F8Stage == F8Stage.None)
            {
                ctx.AfterObs = Observe(ctx);
                ctx.F8SuppressHits = AsfrB11Faults.F8Hits;
                if (ctx.F8SuppressHits > 0)
                {
                    ctx.SuppressedObs = ctx.AfterObs;
                    AsfrB11Faults.ReleaseF8Hold();
                    ctx.F8Stage = F8Stage.AwaitingDisplay;
                    stepStart = Now();
                    Info("B12_F8_CONTROL case=F8 stage=suppressed pending="
                        + Get(ctx.AfterObs, "pendingFeedback")
                        + " shown=" + Get(ctx.AfterObs, "feedbackShown")
                        + " suppressionHits=" + ctx.F8SuppressHits
                        + " exceptionEvidence=false");
                }
                else
                {
                    ctx.F8Stage = F8Stage.AwaitingSuppression;
                    stepStart = Now();
                }

                return;
            }

            if (ctx.F8Stage == F8Stage.AwaitingSuppression)
            {
                if (AsfrB11Faults.F8Hits > 0)
                {
                    ctx.F8SuppressHits = AsfrB11Faults.F8Hits;
                    ctx.SuppressedObs = Observe(ctx);
                    AsfrB11Faults.ReleaseF8Hold();
                    ctx.F8Stage = F8Stage.AwaitingDisplay;
                    stepStart = Now();
                    Info("B12_F8_CONTROL case=F8 stage=suppressed pending="
                        + Get(ctx.SuppressedObs, "pendingFeedback")
                        + " shown=" + Get(ctx.SuppressedObs, "feedbackShown")
                        + " suppressionHits=" + ctx.F8SuppressHits
                        + " exceptionEvidence=false");
                    return;
                }

                if (Now() - stepStart > F8TimeoutTicks)
                {
                    AsfrB11Faults.DisarmAll();
                    ctx.AfterObs = Observe(ctx);
                    ctx.F8SuppressHits = 0;
                    ctx.FaultHitCount = 0;
                    CommitCurrent("NOT_EXERCISED", "displaySuppressionNotHitConditionNotMet");
                }

                return;
            }

            if (ctx.F8Stage == F8Stage.AwaitingDisplay)
            {
                if (!ctx.Social.PendingStatueFeedback
                    && ctx.Social.StatueFeedbackShownCount == ctx.FeedbackShownBefore + 1)
                {
                    ctx.F8ShownTick = ctx.Social.LastStatueFeedbackTick;
                    ctx.F8Stage = F8Stage.AwaitingStable;
                    stepStart = Now();
                    Info("B12_F8_CONTROL case=F8 stage=released shown="
                        + ctx.Social.StatueFeedbackShownCount
                        + " pending=" + B(ctx.Social.PendingStatueFeedback)
                        + " shownTick=" + ctx.F8ShownTick
                        + " suppressionHits=" + ctx.F8SuppressHits);
                    return;
                }

                if (Now() - stepStart > F8TimeoutTicks)
                {
                    AsfrB11Faults.DisarmAll();
                    ctx.AfterObs = Observe(ctx);
                    CommitCurrent("DELAY_CONTROL_UNEXPECTED", "delayedFeedbackDidNotShowAfterRelease");
                }

                return;
            }

            if (ctx.F8Stage == F8Stage.AwaitingStable)
            {
                if (Now() - stepStart < F8StableTicks) return;
                AsfrB11Faults.DisarmAll();
                ctx.AfterObs = Observe(ctx);
                string status;
                string reason;
                EvaluateCase(ctx, out status, out reason);
                CommitCurrent(status, reason);
            }
        }

        private static void SyncHitCount(CaseContext ctx)
        {
            if (ctx == null) return;
            if (ctx.Case == "F4")
            {
                ctx.FaultHitCount = ctx.RecoveryGateTargetCalls;
                ctx.FaultHit = ctx.FaultHitCount > 0;
            }
            else if (ctx.Case == "F5A") { ctx.FaultHitCount = AsfrB11Faults.F5aHits; ctx.FaultHit = ctx.FaultHitCount > 0; }
            else if (ctx.Case == "F5B") { ctx.FaultHitCount = AsfrB11Faults.F5bHits; ctx.FaultHit = ctx.FaultHitCount > 0; }
            else if (ctx.Case == "F6A") { ctx.FaultHitCount = AsfrB11Faults.F6aHits; ctx.FaultHit = ctx.FaultHitCount > 0; }
            else if (ctx.Case == "F6B") { ctx.FaultHitCount = AsfrB11Faults.F6bHits; ctx.FaultHit = ctx.FaultHitCount > 0; }
            else if (ctx.Case == "F7A") { ctx.FaultHitCount = AsfrB11Faults.F7aHits; ctx.FaultHit = ctx.FaultHitCount > 0; }
            else if (ctx.Case == "F7B") { ctx.FaultHitCount = AsfrB11Faults.F7bHits; ctx.FaultHit = ctx.FaultHitCount > 0; }
            else if (ctx.Case == "F5C") { ctx.FaultHitCount = AsfrB11Faults.F5cHits; ctx.FaultHit = ctx.FaultHitCount > 0; }
            else if (ctx.Case == "F8") { ctx.FaultHitCount = ctx.F8SuppressHits; ctx.FaultHit = false; }
            else { ctx.FaultHitCount = 0; ctx.FaultHit = false; }
        }

        private static bool NeedsRecoveryWait(string caseId)
        {
            return caseId == "F2" || caseId == "F3" || caseId == "F5B"
                || caseId == "F6A" || caseId == "F6B" || caseId == "F7B"
                || caseId == "F5C" || caseId == "F7R" || caseId == "F7W";
        }

        // ==================== EVALUATION ====================

        private static void Expect(List<string> failures, bool condition, string label)
        {
            if (!condition && !failures.Contains(label)) failures.Add(label);
        }

        private static void ExpectBaseline(List<string> failures, Dictionary<string, string> a)
        {
            if (baselineObs == null)
            {
                Expect(failures, false, "baselineMissing");
                return;
            }

            string[] keys =
            {
                "axes", "dailyShame", "dailyCorruption", "dailyBrainwashing",
                "experienceCount", "memoryCount", "memoryNames",
                "dedupeOccurrences", "settledKeyCount", "settledKeyOccurrences",
                "settledKeyPresent", "asfrImpressionCount", "asfrPrimary", "asfrRescuer",
                "coreImpressionCount", "coreWitnessPrimary"
            };
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                Expect(failures, string.Equals(Get(a, key), Get(baselineObs, key), StringComparison.Ordinal),
                    "baselineCore." + key + ":" + Get(a, key) + "!=" + Get(baselineObs, key));
            }
        }

        private static string ImpressionPart(string impressions, int otherId)
        {
            if (string.IsNullOrEmpty(impressions) || impressions == "UNKNOWN" || impressions == "none")
            {
                return "absent";
            }

            string[] parts = impressions.Split(';');
            string prefix = otherId.ToString(CultureInfo.InvariantCulture) + ":";
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].StartsWith(prefix, StringComparison.Ordinal)) return parts[i];
            }

            return "absent";
        }

        private static string PartField(string part, int index)
        {
            if (string.IsNullOrEmpty(part) || part == "absent") return "absent";
            string[] fields = part.Split(':');
            return index < fields.Length ? fields[index] : "absent";
        }

        private static void EvaluateCase(CaseContext ctx, out string status, out string reason)
        {
            SyncHitCount(ctx);
            Dictionary<string, string> b = ctx.BeforeObs ?? UnknownObs();
            Dictionary<string, string> a = ctx.AfterObs ?? UnknownObs();
            Dictionary<string, string> h = ctx.HitObs;
            List<string> failures = new List<string>();

            if (ctx.Case != "F4" && ctx.Case != "F5A" && ctx.Case != "N2")
            {
                Expect(failures, b["antidoteTotal"] != "UNKNOWN" && a["antidoteTotal"] != "UNKNOWN"
                    && IntVal(a, "antidoteTotal") - IntVal(b, "antidoteTotal") == -1, "antidoteDeltaMinusOne");
                Expect(failures, a["identityCopiesOnMap"] == "1", "singleOriginalIdentity");
                Expect(failures, IsTrue(a, "subjectSpawned") && IsFalse(a, "subjectDead"), "subjectReleasedSpawnedAlive");
                Expect(failures, IsFalse(a, "fullySealed") && IsTrue(a, "subjectRecovering"), "subjectRecoveringNotSealed");
                Expect(failures, IsFalse(a, "statuePresent") && IsFalse(a, "standBound") && IsTrue(a, "standPresent"),
                    "shellDestroyedStandReleased");
            }

            if (ctx.Case == "A1")
            {
                Expect(failures, b["statuePendingSchema"] == "1"
                    && b["statuePendingTotal"] == "1" && b["statuePendingBuckets"] == "1"
                    && b["statuePendingPrimary"] == ctx.ActorId.ToString(CultureInfo.InvariantCulture)
                    && b["statuePendingRecognizedActor"] == "none"
                    && b["statuePendingActorKnowledge"] == ((int)AsfrKnowledgeState.Anonymous).ToString(CultureInfo.InvariantCulture)
                    && b["statuePendingKindMask"] == "1"
                    && b["statuePendingWitnessStatus"] == ((int)AsfrEvidenceState.Unknown).ToString(CultureInfo.InvariantCulture)
                    && b["statuePendingExposure"] == ((int)AsfrExposureKnowledge.Unknown).ToString(CultureInfo.InvariantCulture),
                    "realTouchIsAnonymousTouchOnly_NoRecognitionWitnessOrExposure");
                Expect(failures, IntVal(a, "experienceCount") == IntVal(b, "experienceCount") + 1
                    && IntVal(a, "memoryCount") == IntVal(b, "memoryCount") + 1
                    && AxisChanged(b, a) && DailyChanged(b, a),
                    "anonymousTouchStillSettlesOneFeelingAndMemory");
                Expect(failures, a["dedupeOccurrences"] == "1" && a["settledKeyOccurrences"] == "1"
                    && a["settledKeyCount"] == "1", "oneDedupeAndSettledKey");
                Expect(failures, IsFalse(a, "asfrPrimary") && IsTrue(a, "asfrRescuer")
                    && a["asfrImpressionCount"] == "1"
                    && a["asfrRoleSignature"].StartsWith(
                        ctx.RescuerId.ToString(CultureInfo.InvariantCulture) + ":"
                            + ((int)AsfrImpressionRole.Rescuer).ToString(CultureInfo.InvariantCulture)
                            + ":MEASFR_Social_React_Rescued",
                        StringComparison.Ordinal),
                    "anonymousTouchNamesNobody_rescuerRoleKept");
                Expect(failures, a["coreImpressionCount"] == "0" && IsFalse(a, "coreWitnessPrimary")
                    && IsFalse(a, "coreGuideRescuer"), "anonymousTouchIsNotCoreWitnessAndRescueIsNotGuide");
                Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent"
                    && a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(CultureInfo.InvariantCulture)
                    && IsFalse(a, "pendingFeedback"), "handoffCompleteSingleFeedback");
                Expect(failures, IsTrue(a, "feedbackMatchesKindOnly"),
                    "feedbackUsesTouchOnlyAnonymousWordingWithoutExactCount");
                status = failures.Count == 0 ? "CONTROL_ANONYMOUS_OK" : "UNEXPECTED_CONTROL";
                reason = failures.Count == 0
                    ? "real-touch-anonymous-feeling-no-named-contact-no-core-witness"
                    : FailReason(failures);
                return;
            }

            if (ctx.Case == "A2" || ctx.Case == "A3")
            {
                int expectedObjectiveCount = ctx.Case == "A2" ? ctx.ObjectiveCountBefore + 1 : ctx.ObjectiveCountBefore;
                string expectedObjectiveKey = ctx.Case == "A2" ? "MEASFR_StatueEvt_Admired" : ctx.LastObjectiveKeyBefore;
                Expect(failures, b["statuePendingSchema"] == "0" && b["statuePendingTotal"] == "0"
                    && b["statuePendingBuckets"] == "0" && b["statuePendingKindMask"] == "0"
                    && b["statuePendingRecognizedActor"] == "none",
                    "noSubjectiveLedgerFromSilenceOrCancellation");
                Expect(failures, b["statueObjectiveCount"] == expectedObjectiveCount.ToString(CultureInfo.InvariantCulture)
                    && b["statueLastObjectiveKey"] == expectedObjectiveKey,
                    ctx.Case == "A2" ? "objectiveAdmireStillRecordedIndependently" : "cancelledJobHasNoNewObjectiveOrSubjectiveEvent");
                Expect(failures, a["experienceCount"] == b["experienceCount"] && a["memoryCount"] == b["memoryCount"]
                    && a["coreLogCount"] == b["coreLogCount"], "emptyNoCoreSettlement");
                Expect(failures, a["dedupeOccurrences"] == "0" && a["settledKeyOccurrences"] == "0"
                    && a["settledKeyCount"] == "0", "emptyNoKeys");
                Expect(failures, Unchanged(b, a, "axes", "dailyDayStamp", "dailyShame", "dailyCorruption", "dailyBrainwashing"),
                    "emptyNoAxisOrDailyChange");
                Expect(failures, IsFalse(a, "pendingFeedback") && a["feedbackShown"] == "0"
                    && a["asfrImpressionCount"] == "0" && a["coreImpressionCount"] == "0",
                    "emptyNoFeedbackOrImpressions");
                Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent",
                    "emptyNoHandoffRecord");
                status = failures.Count == 0
                    ? (ctx.Case == "A2" ? "CONTROL_SILENT_OK" : "CONTROL_CANCEL_OK")
                    : "UNEXPECTED_CONTROL";
                reason = failures.Count == 0
                    ? (ctx.Case == "A2"
                        ? "real-silent-admire-objective-only-no-subjective-experience"
                        : "real-touch-cancelled-before-completion-zero-accounting")
                    : FailReason(failures);
                return;
            }

            if (ctx.Case == "F1")
            {
                Expect(failures, b["statuePendingTotal"] == "0" && b["statuePendingBuckets"] == "0", "emptyLedgerBeforeUnseal");
                Expect(failures, a["experienceCount"] == b["experienceCount"] && a["memoryCount"] == b["memoryCount"]
                    && a["coreLogCount"] == b["coreLogCount"], "emptyNoCoreSettlement");
                Expect(failures, a["dedupeOccurrences"] == "0" && a["settledKeyOccurrences"] == "0"
                    && a["settledKeyCount"] == "0", "emptyNoKeys");
                Expect(failures, Unchanged(b, a, "axes", "dailyDayStamp", "dailyShame", "dailyCorruption", "dailyBrainwashing"),
                    "emptyNoAxisOrDailyChange");
                Expect(failures, IsFalse(a, "pendingFeedback") && a["feedbackShown"] == "0"
                    && a["asfrImpressionCount"] == "0" && a["coreImpressionCount"] == "0", "emptyNoFeedbackOrImpressions");
                Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent", "emptyNoHandoffRecord");
                status = failures.Count == 0 ? "CONTROL_OK" : "UNEXPECTED_CONTROL";
                reason = failures.Count == 0 ? "empty-ledger-released-without-settlement-or-false-fault" : FailReason(failures);
                return;
            }

            if (ctx.Case == "F4")
            {
                Expect(failures, b["statuePendingTotal"] != "UNKNOWN" && b["statuePendingTotal"] != "0", "pendingExisted");
                Expect(failures, ctx.RecoveryGateTargetCalls == 1 && ctx.RecoveryGateOtherCalls == 0, "recoveryGateOnlyTargetOnce");
                Expect(failures, b["antidoteTotal"] != "UNKNOWN" && a["antidoteTotal"] == b["antidoteTotal"], "antidoteUnchanged");
                Expect(failures, a["identityCopiesOnMap"] == "1", "singleOriginalIdentity");
                Expect(failures, IsTrue(a, "statuePresent") && a["statueInnerId"] == ctx.SubjectId.ToString(CultureInfo.InvariantCulture),
                    "statueStillOwnsOriginalPawn");
                Expect(failures, IsFalse(a, "subjectSpawned") && IsTrue(a, "fullySealed"), "subjectStillSealed");
                Expect(failures, IsTrue(a, "standBound") && string.Equals(a["standStatueUid"], ctx.Uid, StringComparison.Ordinal),
                    "displayBindingRestored");
                Expect(failures, b["statuePendingTotal"] == a["statuePendingTotal"]
                    && b["statuePendingIntensity"] == a["statuePendingIntensity"]
                    && b["statuePendingBuckets"] == a["statuePendingBuckets"]
                    && a["statuePendingPrimary"] == ctx.ActorId.ToString(CultureInfo.InvariantCulture),
                    "originalPendingLedgerPreserved");
                Expect(failures, a["experienceCount"] == b["experienceCount"] && a["memoryCount"] == b["memoryCount"]
                    && a["coreLogCount"] == b["coreLogCount"], "noCoreSettlement");
                Expect(failures, Unchanged(b, a, "axes", "dailyDayStamp", "dailyShame", "dailyCorruption", "dailyBrainwashing"),
                    "noAxisOrDailyChange");
                Expect(failures, a["dedupeOccurrences"] == "0" && a["settledKeyOccurrences"] == "0"
                    && a["settledKeyCount"] == "0" && a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent",
                    "noKeysAndPreparedRecordCancelled");
                Expect(failures, IsFalse(a, "pendingFeedback") && a["feedbackShown"] == "0"
                    && a["asfrImpressionCount"] == "0" && a["coreImpressionCount"] == "0", "noFeedbackOrImpressions");
                status = ctx.RecoveryGateTargetCalls == 0 ? "NOT_EXERCISED"
                    : (failures.Count == 0 ? "CONTROL_OK" : "UNEXPECTED_CONTROL");
                reason = ctx.RecoveryGateTargetCalls == 0 ? "recoveryGateNotHit:" + FailReason(failures)
                    : (failures.Count == 0 ? "recoveryDenied-rollback-kept-pawn-stand-ledger-drug-preparedCancelled" : FailReason(failures));
                return;
            }

            if (ctx.Case == "F5A")
            {
                Expect(failures, ctx.FaultHitCount == 1 && ctx.FaultHit && h != null, "singlePrecheckSnapshotFaultHit");
                Expect(failures, b["statuePendingTotal"] != "UNKNOWN" && b["statuePendingTotal"] != "0", "pendingExisted");
                Expect(failures, b["antidoteTotal"] != "UNKNOWN" && a["antidoteTotal"] == b["antidoteTotal"], "antidoteUnchangedZeroConsumed");
                Expect(failures, a["identityCopiesOnMap"] == "1", "singleOriginalIdentity");
                Expect(failures, IsTrue(a, "statuePresent") && a["statueInnerId"] == ctx.SubjectId.ToString(CultureInfo.InvariantCulture),
                    "statueStillOwnsOriginalPawn");
                Expect(failures, IsFalse(a, "subjectSpawned") && IsTrue(a, "fullySealed"), "subjectStillSealed");
                Expect(failures, IsTrue(a, "standBound") && string.Equals(a["standStatueUid"], ctx.Uid, StringComparison.Ordinal),
                    "displayBindingPreserved");
                Expect(failures, b["statuePendingTotal"] == a["statuePendingTotal"]
                    && b["statuePendingIntensity"] == a["statuePendingIntensity"]
                    && b["statuePendingBuckets"] == a["statuePendingBuckets"]
                    && a["statuePendingPrimary"] == ctx.ActorId.ToString(CultureInfo.InvariantCulture),
                    "originalPendingLedgerPreserved");
                Expect(failures, a["experienceCount"] == b["experienceCount"] && a["memoryCount"] == b["memoryCount"]
                    && a["coreLogCount"] == b["coreLogCount"], "noCoreSettlement");
                Expect(failures, Unchanged(b, a, "axes", "dailyDayStamp", "dailyShame", "dailyCorruption", "dailyBrainwashing"),
                    "noAxisOrDailyChange");
                Expect(failures, a["dedupeOccurrences"] == "0" && a["settledKeyOccurrences"] == "0"
                    && a["settledKeyCount"] == "0" && a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent",
                    "noKeysOrHandoffRecord");
                Expect(failures, IsFalse(a, "pendingFeedback") && a["feedbackShown"] == "0"
                    && a["asfrImpressionCount"] == "0" && a["coreImpressionCount"] == "0", "noFeedbackOrImpressions");
                if (ctx.FaultHitCount == 0)
                {
                    status = "NOT_EXERCISED";
                    reason = "precheckSnapshotFaultNotHit:" + FailReason(failures);
                }
                else
                {
                    status = ctx.FaultHitCount == 1 && failures.Count == 0 ? "CONTROL_OK" : "UNEXPECTED_CONTROL";
                    reason = failures.Count == 0
                        ? "fault-before-release-refused-zero-drug-original-intact"
                        : FailReason(failures);
                    if (ctx.FaultHitCount != 1) reason = "hitCount_" + ctx.FaultHitCount + ":" + reason;
                }

                return;
            }

            if (ctx.Case == "F5B")
            {
                Expect(failures, ctx.FaultHitCount == 1 && ctx.FaultHit && h != null, "singlePostRecoveryHandoffFaultHit");
                Expect(failures, h != null && AxisUnchanged(b, h) && DailyUnchanged(b, h)
                    && h["experienceCount"] == b["experienceCount"] && h["memoryCount"] == b["memoryCount"]
                    && h["pendingHandoffCount"] == "1" && h["handoffPhase"] == "1"
                    && h["handoffCoreState"] == "0" && h["settledKeyOccurrences"] == "0"
                    && h["dedupeOccurrences"] == "0" && h["asfrImpressionCount"] == "0"
                    && IsTrue(h, "subjectSpawned") && IsFalse(h, "fullySealed"),
                    "hitAfterPhysicalSuccessBeforeFirstPsychologicalStage");
                Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent", "pendingRecordCompletedRemoved");
                Expect(failures, a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(CultureInfo.InvariantCulture)
                    && IsFalse(a, "pendingFeedback"), "firstLucidFeedbackShownExactlyOnce");
                ExpectBaseline(failures, a);
                status = ctx.FaultHitCount == 0 ? "NOT_EXERCISED" : (failures.Count == 0 ? "PASS_FIXED" : "UNEXPECTED_CONTROL");
                reason = ctx.FaultHitCount == 0 ? "postRecoveryHandoffFaultNotHit:" + FailReason(failures)
                    : (failures.Count == 0 ? "physical-success-kept-record-on-pawn-and-tick-resumed-without-reUnseal" : FailReason(failures));
                if (ctx.FaultHitCount > 1) reason = "hitCount_" + ctx.FaultHitCount + ":" + reason;
                return;
            }

            if (ctx.Case == "F5C")
            {
                // The job calls Confirm once, honours the forced false, and its immediate
                // re-prepare fallback calls Confirm a second time (also forced false)
                // before the tick self-heal completes the record after disarm. Exactly
                // two hits is the designed evidence; one hit means the fallback never
                // ran, more than two means Confirm is being retried unboundedly.
                Expect(failures, ctx.FaultHitCount == 2 && ctx.FaultHit && h != null,
                    "exactlyTwoConfirmForcedFalseFaultHits");
                Expect(failures, h != null && h["pendingHandoffCount"] == "1" && h["handoffPhase"] == "0"
                    && h["handoffCoreState"] == "0", "firstHitWithPreparedRecordStillPending");
                Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent"
                    && a["activeHandoffCount"] == "0", "preparedRecordSelfHealedAndCompleted");
                Expect(failures, a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(CultureInfo.InvariantCulture)
                    && IsFalse(a, "pendingFeedback"), "firstLucidFeedbackShownExactlyOnce");
                Expect(failures, a["pendingCoreFollowUpCount"] == "0", "coreFollowUpCompleteNoPending");
                ExpectBaseline(failures, a);
                status = ctx.FaultHitCount == 0 ? "NOT_EXERCISED" : (failures.Count == 0 ? "PASS_FIXED" : "UNEXPECTED_CONTROL");
                reason = ctx.FaultHitCount == 0 ? "confirmFaultNotHit:" + FailReason(failures)
                    : (failures.Count == 0 ? "confirm-result-honoured-prepared-record-self-healed-then-completed" : FailReason(failures));
                if (ctx.FaultHitCount != 0 && ctx.FaultHitCount != 2)
                    reason = "hitCount_" + ctx.FaultHitCount + ":" + reason;
                return;
            }

            if (ctx.Case == "F6A")
            {
                Expect(failures, ctx.FaultHitCount == 1 && ctx.FaultHit && h != null, "singlePreCommitMemorySelectionFaultHit");
                Expect(failures, h != null && AxisUnchanged(b, h) && DailyUnchanged(b, h)
                    && h["experienceCount"] == b["experienceCount"] && h["memoryCount"] == b["memoryCount"]
                    && h["dedupeOccurrences"] == "0" && h["settledKeyOccurrences"] == "0"
                    && h["pendingHandoffCount"] == "1" && h["handoffCoreState"] == "0"
                    && h["pendingCoreFollowUpCount"] == "0",
                    "hitBeforeNumericWriteNumericRolledBack");
                Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent", "pendingRecordCompletedRemoved");
                Expect(failures, a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(CultureInfo.InvariantCulture)
                    && IsFalse(a, "pendingFeedback"), "firstLucidFeedbackShownExactlyOnce");
                Expect(failures, a["pendingCoreFollowUpCount"] == "0", "noCoreFollowUpLeft");
                ExpectBaseline(failures, a);
                status = ctx.FaultHitCount == 0 ? "NOT_EXERCISED" : (failures.Count == 0 ? "PASS_FIXED" : "UNEXPECTED_CONTROL");
                reason = ctx.FaultHitCount == 0 ? "preCommitFaultNotHit:" + FailReason(failures)
                    : (failures.Count == 0 ? "pre-move-fault-rolled-back-then-retry-applied-exactly-once" : FailReason(failures));
                if (ctx.FaultHitCount > 1) reason = "hitCount_" + ctx.FaultHitCount + ":" + reason;
                return;
            }

            if (ctx.Case == "F6B")
            {
                Expect(failures, ctx.FaultHitCount == 1 && ctx.FaultHit && h != null, "singlePostCommitFollowUpFaultHit");
                Expect(failures, h != null && AxisChanged(b, h) && DailyChanged(b, h)
                    && IntVal(h, "experienceCount") == IntVal(b, "experienceCount") + 1
                    && h["dedupeOccurrences"] == "1" && h["memoryCount"] == b["memoryCount"]
                    && h["settledKeyOccurrences"] == "0" && h["pendingHandoffCount"] == "1"
                    && h["handoffCoreState"] == "0"
                    && h["pendingCoreFollowUpCount"] == "1" && h["asfrImpressionCount"] == "0"
                    && h["coreImpressionCount"] == "0",
                    "hitAfterNumericCommitBeforeMoodAndSocialEffects");
                Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent", "pendingRecordCompletedRemoved");
                Expect(failures, a["pendingCoreFollowUpCount"] == "0", "coreFollowUpExactCompletionNoPending");
                Expect(failures, a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(CultureInfo.InvariantCulture)
                    && IsFalse(a, "pendingFeedback"), "firstLucidFeedbackShownExactlyOnce");
                ExpectBaseline(failures, a);
                status = ctx.FaultHitCount == 0 ? "NOT_EXERCISED" : (failures.Count == 0 ? "PASS_FIXED" : "UNEXPECTED_CONTROL");
                reason = ctx.FaultHitCount == 0 ? "postCommitFaultNotHit:" + FailReason(failures)
                    : (failures.Count == 0 ? "post-commit-failure-followedUp-exactly-once-no-axis-replay" : FailReason(failures));
                if (ctx.FaultHitCount > 1) reason = "hitCount_" + ctx.FaultHitCount + ":" + reason;
                return;
            }

            if (ctx.Case == "F7R")
            {
                string rescuerIdText = ctx.RescuerId.ToString(CultureInfo.InvariantCulture);
                Expect(failures, b["statuePendingPrimary"] == rescuerIdText, "touchPendingBelongsToRescuer");
                Expect(failures, b["statuePendingTotal"] != "UNKNOWN" && b["statuePendingTotal"] != "0", "pendingExisted");
                Expect(failures, IntVal(a, "experienceCount") == IntVal(b, "experienceCount") + 1
                    && IntVal(a, "memoryCount") == IntVal(b, "memoryCount") + 1, "oneCoreExperienceAndMemoryGranted");
                Expect(failures, AxisChanged(b, a) && DailyChanged(b, a), "axisAndDailyChanged");
                Expect(failures, a["dedupeOccurrences"] == "1" && a["settledKeyOccurrences"] == "1"
                    && a["settledKeyCount"] == "1", "coreDedupeAndSettledKeyEachOnce");
                // B1-2: Contact and Rescuer are separate coexisting roles for the same
                // person; the touch actor is never promoted to Core Witness.
                Expect(failures, a["asfrImpressionCount"] == "2" && IsTrue(a, "asfrRescuer")
                    && a["asfrImpressions"].Contains("RescuedGrateful")
                    && a["asfrImpressions"].Contains("Touch"),
                    "contactAndRescuerRolesCoexistForSamePerson");
                Expect(failures, a["coreImpressionCount"] == "0" && IsFalse(a, "coreWitnessPrimary")
                    && IsFalse(a, "coreGuideRescuer"), "toucherIsNotCoreWitnessAndRescueIsNotGuide");
                Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent"
                    && a["pendingCoreFollowUpCount"] == "0", "handoffCompletedRemoved");
                Expect(failures, a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(CultureInfo.InvariantCulture)
                    && IsFalse(a, "pendingFeedback"), "firstLucidFeedbackShownExactlyOnce");
                status = failures.Count == 0 ? "CONTROL_OK" : "UNEXPECTED_CONTROL";
                reason = failures.Count == 0 ? "toucher-is-rescuer-rescuer-grateful-impression-kept-once"
                    : FailReason(failures);
                return;
            }

            if (ctx.Case == "F7W")
            {
                Expect(failures, a["pendingHandoffCount"] == "1" && a["handoffPhase"] == "3"
                    && a["activeHandoffCount"] == "0", "actorDependencyEndedAsTerminalDiagnostic");
                Expect(failures, a["handoffError"].StartsWith("dependencyUnavailable:primary:", StringComparison.Ordinal),
                    "diagnosticErrorNamesMissingDependency");
                int polls = IntVal(a, "handoffPollScans");
                Expect(failures, polls >= 2 && polls <= 12 && IntVal(a, "handoffAttempts") <= 16,
                    "boundedThrottledDependencyPolls");
                int waitedTicks = ParseWaitedTicks(a["handoffError"]);
                Expect(failures, waitedTicks >= AsfrStatuePendingHandoff.MaxActorWaitTicks,
                    "actorWaitDurationAtLeastMaxActorWaitTicks_waited_" + waitedTicks
                    + "_max_" + AsfrStatuePendingHandoff.MaxActorWaitTicks);
                string rescuerPart = ImpressionPart(a["asfrImpressions"], ctx.RescuerId);
                Expect(failures, a["asfrImpressionCount"] == "1" && IsTrue(a, "asfrRescuer")
                    && rescuerPart.EndsWith("RescuedGrateful", StringComparison.Ordinal)
                    && PartField(rescuerPart, 2) == a["handoffEventTick"],
                    "rescuerImpressionWrittenIndependentlyWithOriginalTickWhilePrimaryWaits");
                Expect(failures, a["settledKeyOccurrences"] == "0"
                    && a["settledKeyCount"] == "0", "noFalseCompletionSettledKey");
                Expect(failures, IntVal(a, "experienceCount") == IntVal(b, "experienceCount") + 1
                    && IntVal(a, "memoryCount") == IntVal(b, "memoryCount") + 1
                    && a["dedupeOccurrences"] == "1", "coreNumericSettledOnce");
                Expect(failures, a["pendingCoreFollowUpCount"] == "0", "coreFollowUpComplete");
                Expect(failures, a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(CultureInfo.InvariantCulture)
                    && IsFalse(a, "pendingFeedback"), "feedbackShownOnce");
                status = failures.Count == 0 ? "DIAGNOSTIC_TERMINAL_OK" : "UNEXPECTED_CONTROL";
                reason = failures.Count == 0
                    ? "actor-offmap-primary-wait-bounded-throttled-ended-terminal-diagnostic-rescuer-impression-still-written"
                    : FailReason(failures);
                return;
            }

            if (ctx.Case == "F7B")
            {
                Expect(failures, ctx.FaultHitCount == 1 && ctx.FaultHit && h != null, "singleBetweenImpressionsFaultHit");
                Expect(failures, h != null && h["asfrImpressionCount"] == "1" && IsTrue(h, "asfrPrimary") && IsFalse(h, "asfrRescuer")
                    && h["pendingHandoffCount"] == "1" && h["handoffCoreState"] == "1"
                    && h["handoffFeedbackState"] == "1" && h["handoffPrimaryState"] == "1"
                    && h["handoffRescuerState"] == "0"
                    && IsTrue(h, "pendingFeedback") && h["feedbackShown"] == b["feedbackShown"]
                    && IntVal(h, "experienceCount") == IntVal(b, "experienceCount") + 1
                    && IntVal(h, "memoryCount") == IntVal(b, "memoryCount") + 1
                    && h["dedupeOccurrences"] == "1" && h["settledKeyOccurrences"] == "0",
                    "hitAfterFirstImpressionDoneSecondPending");
                string primaryHitPart = h != null ? ImpressionPart(h["asfrImpressions"], ctx.ActorId) : "absent";
                string primaryAfterPart = ImpressionPart(a["asfrImpressions"], ctx.ActorId);
                string rescuerAfterPart = ImpressionPart(a["asfrImpressions"], ctx.RescuerId);
                Expect(failures, primaryHitPart != "absent" && primaryHitPart == primaryAfterPart,
                    "firstImpressionNotOverwrittenOrRenewed");
                Expect(failures, rescuerAfterPart != "absent"
                    && PartField(primaryAfterPart, 2) == PartField(rescuerAfterPart, 2)
                    && PartField(primaryAfterPart, 3) == PartField(rescuerAfterPart, 3),
                    "secondImpressionUsesOriginalEventTick");
                Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent", "pendingRecordCompletedRemoved");
                Expect(failures, a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(CultureInfo.InvariantCulture)
                    && IsFalse(a, "pendingFeedback"), "firstLucidFeedbackShownExactlyOnce");
                ExpectBaseline(failures, a);
                status = ctx.FaultHitCount == 0 ? "NOT_EXERCISED" : (failures.Count == 0 ? "PASS_FIXED" : "UNEXPECTED_CONTROL");
                reason = ctx.FaultHitCount == 0 ? "betweenImpressionsFaultNotHit:" + FailReason(failures)
                    : (failures.Count == 0 ? "first-impression-kept-second-completed-with-original-tick" : FailReason(failures));
                if (ctx.FaultHitCount > 1) reason = "hitCount_" + ctx.FaultHitCount + ":" + reason;
                return;
            }

            if (ctx.Case == "F7A")
            {
                Expect(failures, ctx.FaultHitCount == 1 && ctx.FaultHit && h != null, "singleBeforeFirstImpressionFaultHit");
                Expect(failures, h != null && IsTrue(h, "pendingFeedback") && h["feedbackShown"] == "0"
                    && h["asfrImpressionCount"] == "0" && IsFalse(h, "asfrPrimary") && IsFalse(h, "asfrRescuer")
                    && h["pendingHandoffCount"] == "1" && h["handoffCoreState"] == "1"
                    && h["handoffFeedbackState"] == "1" && h["handoffPrimaryState"] == "0"
                    && h["handoffRescuerState"] == "0"
                    && AxisChanged(b, h) && DailyChanged(b, h)
                    && IntVal(h, "experienceCount") == IntVal(b, "experienceCount") + 1
                    && IntVal(h, "memoryCount") == IntVal(b, "memoryCount") + 1
                    && h["dedupeOccurrences"] == "1" && h["settledKeyOccurrences"] == "0",
                    "hitAfterCoreAndFeedbackQueueBeforeFirstImpression");
                Expect(failures, a["pendingHandoffCount"] == "1" && a["handoffPhase"] == "1"
                    && a["handoffCoreState"] == "1" && a["handoffFeedbackState"] == "1"
                    && a["handoffPrimaryState"] == "0" && a["handoffRescuerState"] == "1"
                    && IntVal(a, "handoffFailures") >= 1,
                    "pendingRecordPrimaryUnwrittenRescuerDoneAtSaveTime");
                string f7aRescuerPart = ImpressionPart(a["asfrImpressions"], ctx.RescuerId);
                Expect(failures, a["asfrImpressionCount"] == "1" && IsFalse(a, "asfrPrimary") && IsTrue(a, "asfrRescuer")
                    && f7aRescuerPart.EndsWith("RescuedGrateful", StringComparison.Ordinal)
                    && PartField(f7aRescuerPart, 2) == a["handoffEventTick"]
                    && a["settledKeyOccurrences"] == "0"
                    && IntVal(a, "experienceCount") == IntVal(b, "experienceCount") + 1
                    && IntVal(a, "memoryCount") == IntVal(b, "memoryCount") + 1
                    && a["dedupeOccurrences"] == "1", "coreSettledRescuerWrittenPrimaryStillPendingAtSave");
                status = ctx.FaultHitCount == 0 ? "NOT_EXERCISED"
                    : (failures.Count == 0 ? "PENDING_RESUME_AT_SAVE" : "UNEXPECTED_CONTROL");
                reason = ctx.FaultHitCount == 0 ? "beforeFirstImpressionFaultNotHit:" + FailReason(failures)
                    : (failures.Count == 0 ? "fault-hit-core-committed-feedback-queued-impressions-pending-for-cold-resume" : FailReason(failures));
                if (ctx.FaultHitCount > 1) reason = "hitCount_" + ctx.FaultHitCount + ":" + reason;
                return;
            }

            if (ctx.Case == "F8")
            {
                Expect(failures, ctx.F8SuppressHits > 0 && ctx.SuppressedObs != null, "displaySuppressionHit");
                Expect(failures, ctx.SuppressedObs != null && IsTrue(ctx.SuppressedObs, "pendingFeedback")
                    && Get(ctx.SuppressedObs, "feedbackShown") == ctx.FeedbackShownBefore.ToString(CultureInfo.InvariantCulture),
                    "pendingRemainedWhileSuppressed");
                Expect(failures, IsFalse(a, "pendingFeedback")
                    && a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(CultureInfo.InvariantCulture)
                    && ctx.F8ShownTick > 0 && IntVal(a, "feedbackLastTick") == ctx.F8ShownTick,
                    "firstLucidFeedbackShownExactlyOnceAfterRelease");
                Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent", "handoffCompletedWhileDelayed");
                ExpectBaseline(failures, a);
                status = ctx.F8SuppressHits == 0 ? "NOT_EXERCISED"
                    : (failures.Count == 0 ? "DELAY_CONTROL_OK" : "DELAY_CONTROL_UNEXPECTED");
                reason = ctx.F8SuppressHits == 0 ? "displaySuppressionNotHit:" + FailReason(failures)
                    : (failures.Count == 0 ? "delay-display-control-pending-held-then-shown-once-exceptionEvidence=false" : FailReason(failures));
                return;
            }

            // F2 normal baseline, F3 normal + controlled duplicate.
            Expect(failures, IsTrue(a, "actorSpawned") && IsTrue(a, "actorEligible")
                && IsTrue(a, "rescuerSpawned") && IsTrue(a, "rescuerEligible"), "bothImpressionTargetsOnMapAndEligible");
            Expect(failures, b["statuePendingTotal"] != "UNKNOWN" && b["statuePendingTotal"] != "0"
                && b["statuePendingPrimary"] == ctx.ActorId.ToString(CultureInfo.InvariantCulture),
                "realTouchPendingBelongsToPrimaryActor");
            Expect(failures, IntVal(a, "experienceCount") == IntVal(b, "experienceCount") + 1
                && IntVal(a, "memoryCount") == IntVal(b, "memoryCount") + 1, "oneCoreExperienceAndMemoryGranted");
            Expect(failures, AxisChanged(b, a) && DailyChanged(b, a), "axisAndDailyChangedFromEffectiveTouchInput");
            Expect(failures, a["dedupeOccurrences"] == "1" && a["settledKeyOccurrences"] == "1"
                && a["settledKeyCount"] == "1" && IsTrue(a, "settledKeyPresent"), "coreDedupeAndAsfrSettledKeyEachOnce");
            Expect(failures, IsTrue(a, "asfrPrimary") && IsTrue(a, "asfrRescuer") && a["asfrImpressionCount"] == "2",
                "primaryAndRescuerAsfrImpressionsCreated");
            Expect(failures, IsFalse(a, "coreWitnessPrimary") && a["coreImpressionCount"] == "0"
                && IsFalse(a, "coreGuideRescuer"), "contactIsNotCoreWitnessAndRescueIsNotGuide");
            Expect(failures, a["asfrImpressionCount"] == "2"
                && PartField(ImpressionPart(a["asfrImpressions"], ctx.ActorId), 2)
                    == PartField(ImpressionPart(a["asfrImpressions"], ctx.RescuerId), 2),
                "bothImpressionsShareOriginalEventTick");
            Expect(failures, a["pendingHandoffCount"] == "0" && a["handoffPhase"] == "absent", "handoffCompletedRemoved");
            Expect(failures, a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(CultureInfo.InvariantCulture)
                && IsFalse(a, "pendingFeedback"), "firstLucidFeedbackShownExactlyOnce");

            if (ctx.Case == "F3")
            {
                Expect(failures, ctx.DuplicateCallCount == 1 && !ctx.DuplicateReturned
                    && ctx.DuplicateUnchanged && ctx.DuplicateException == "none", "controlledSameKeyDuplicateRejectedUnchanged");
                status = failures.Count == 0 ? "CONTROL_OK" : "UNEXPECTED_CONTROL";
                reason = failures.Count == 0
                    ? "normal-success-plus-component-duplicate-false-with-zero-side-effects"
                    : FailReason(failures);
            }
            else
            {
                if (ctx.Case == "F2" && failures.Count == 0)
                {
                    baselineObs = new Dictionary<string, string>(a, StringComparer.Ordinal);
                }

                status = failures.Count == 0 ? "CONTROL_OK" : "UNEXPECTED_CONTROL";
                reason = failures.Count == 0 ? "normal-touch-unseal-positive-baseline" : FailReason(failures);
            }
        }

        private static string FailReason(List<string> failures)
        {
            return string.Join("|", failures.ToArray());
        }

        private static bool AxisUnchanged(Dictionary<string, string> b, Dictionary<string, string> a)
        {
            return b != null && a != null && b["axes"] == a["axes"];
        }

        private static bool AxisChanged(Dictionary<string, string> b, Dictionary<string, string> a)
        {
            return b != null && a != null && b["axes"] != a["axes"];
        }

        private static bool DailyUnchanged(Dictionary<string, string> b, Dictionary<string, string> a)
        {
            return b != null && a != null && b["dailyDayStamp"] == a["dailyDayStamp"]
                && b["dailyShame"] == a["dailyShame"] && b["dailyCorruption"] == a["dailyCorruption"]
                && b["dailyBrainwashing"] == a["dailyBrainwashing"];
        }

        private static bool DailyChanged(Dictionary<string, string> b, Dictionary<string, string> a)
        {
            return !DailyUnchanged(b, a);
        }

        private static bool Unchanged(Dictionary<string, string> b, Dictionary<string, string> a, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                if (Get(b, key) != Get(a, key)) return false;
            }

            return true;
        }

        private static void AbortCurrent(string reason, bool timeout)
        {
            CaseContext ctx = current;
            if (ctx == null || IsLiveCommitted(ctx.Case)) return;
            try
            {
                EndInjectionWindows(ctx, false);
                ctx.AfterObs = Observe(ctx);
            }
            catch
            {
                ctx.AfterObs = UnknownObs();
            }

            CommitCurrent(timeout ? "TIMEOUT" : "FIXTURE_ERROR", SafeToken(reason));
        }

        private static void CommitCurrent(string status, string reason)
        {
            CaseContext ctx = current;
            if (ctx == null) return;
            CommitCase(ctx.Case, status, reason, ctx);
            AdvanceAfterCommit();
        }

        private static void AdvanceAfterCommit()
        {
            current = null;
            currentIndex++;
            phase = Phase.NextCase;
        }

        private static void CommitCase(string caseId, string status, string reason, CaseContext ctx)
        {
            CaseRecord rec;
            if (!records.TryGetValue(caseId, out rec) || rec.LiveDone) return;
            SyncHitCount(ctx);
            rec.LiveStatus = status ?? "UNKNOWN";
            rec.LiveReason = SafeToken(reason ?? "UNKNOWN");
            if (ctx != null)
            {
                rec.Path = ctx.Path ?? DefaultPath(caseId);
                rec.SubjectId = ctx.SubjectId;
                rec.ActorId = ctx.ActorId;
                rec.RescuerId = ctx.RescuerId;
                rec.Uid = string.IsNullOrEmpty(ctx.Uid) ? "UNKNOWN" : ctx.Uid;
                rec.StandId = ctx.StandId;
                rec.HitException = ctx.HitExceptionType ?? "none";
                rec.InjectionPoint = ctx.InjectionPoint ?? DefaultInjectionPoint(caseId);
                rec.Observable = ctx.Subject != null && !string.IsNullOrEmpty(ctx.Uid) && ctx.AfterObs != null;
                rec.Obs = ctx.AfterObs != null
                    ? new Dictionary<string, string>(ctx.AfterObs, StringComparer.Ordinal)
                    : UnknownObs();
                rec.HitCount = caseId == "F8" ? ctx.F8SuppressHits : ctx.FaultHitCount;
                rec.FaultHit = ctx.FaultHit;
            }
            else
            {
                rec.Path = DefaultPath(caseId);
                rec.Obs = UnknownObs();
                rec.InjectionPoint = DefaultInjectionPoint(caseId);
                rec.FaultHit = false;
            }

            FillRecordExtras(rec, ctx, status);
            rec.LiveDone = true;
            int count;
            liveStatusCounts.TryGetValue(status, out count);
            liveStatusCounts[status] = count + 1;
            Info(BuildCaseLine(rec));
            if (status == "UNEXPECTED_CONTROL" || status == "DELAY_CONTROL_UNEXPECTED")
            {
                Log.Error(Prefix + "B12_DEFECT case=" + caseId + " status=" + status + " reason=" + rec.LiveReason);
            }
            else if (status == "FIXTURE_ERROR" || status == "TIMEOUT")
            {
                Log.Error(Prefix + "B12_FIXTURE case=" + caseId + " status=" + status + " reason=" + rec.LiveReason);
            }
            else if (status == "NOT_TESTED" || status == "NOT_EXERCISED")
            {
                Log.Warning(Prefix + "B12_" + status + " case=" + caseId + " reason=" + rec.LiveReason);
            }
        }

        private static void FillRecordExtras(CaseRecord rec, CaseContext ctx, string status)
        {
            rec.Extra.Clear();
            rec.Extra["evidenceClass"] = EvidenceClass(rec.Case);
            rec.Extra["faultHit"] = B(rec.FaultHit);
            rec.Extra["hitException"] = rec.HitException;
            rec.Extra["injectionPoint"] = rec.InjectionPoint;
            if (ctx != null)
            {
                if (ctx.HitObs != null)
                {
                    rec.Extra["hitAxes"] = Get(ctx.HitObs, "axes");
                    rec.Extra["hitExperienceCount"] = Get(ctx.HitObs, "experienceCount");
                    rec.Extra["hitMemoryCount"] = Get(ctx.HitObs, "memoryCount");
                    rec.Extra["hitDedupeOccurrences"] = Get(ctx.HitObs, "dedupeOccurrences");
                    rec.Extra["hitSettledKeyOccurrences"] = Get(ctx.HitObs, "settledKeyOccurrences");
                    rec.Extra["hitPendingHandoffCount"] = Get(ctx.HitObs, "pendingHandoffCount");
                    rec.Extra["hitHandoffCoreState"] = Get(ctx.HitObs, "handoffCoreState");
                    rec.Extra["hitPendingFeedback"] = Get(ctx.HitObs, "pendingFeedback");
                    rec.Extra["hitFeedbackShown"] = Get(ctx.HitObs, "feedbackShown");
                    rec.Extra["hitAsfrImpressionCount"] = Get(ctx.HitObs, "asfrImpressionCount");
                    rec.Extra["hitCoreFollowUpPending"] = Get(ctx.HitObs, "pendingCoreFollowUpCount");
                }

                rec.Extra["hitRecordingError"] = SafeToken(ctx.HitRecordingError);
                rec.Extra["beforeAxes"] = ctx.BeforeObs != null ? Get(ctx.BeforeObs, "axes") : "UNKNOWN";
                rec.Extra["beforeStatuePendingTotal"] = ctx.BeforeObs != null ? Get(ctx.BeforeObs, "statuePendingTotal") : "UNKNOWN";
                rec.Extra["feedbackShownBefore"] = ctx.FeedbackShownBefore.ToString(CultureInfo.InvariantCulture);
                rec.Extra["recoveryGateCalls"] = ctx.RecoveryGateTargetCalls.ToString(CultureInfo.InvariantCulture);
                rec.Extra["duplicateCallCount"] = ctx.DuplicateCallCount.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string BuildCaseLine(CaseRecord rec)
        {
            StringBuilder line = new StringBuilder();
            line.Append("B12_CASE phase=live case=").Append(rec.Case)
                .Append(" path=").Append(SafeToken(rec.Path))
                .Append(" subject=").Append(IdText(rec.SubjectId))
                .Append(" actor=").Append(IdText(rec.ActorId))
                .Append(" rescuer=").Append(IdText(rec.RescuerId))
                .Append(" uid=").Append(SafeToken(rec.Uid))
                .Append(" standId=").Append(IdText(rec.StandId))
                .Append(" hitCount=").Append(rec.HitCount < 0 ? "UNKNOWN" : rec.HitCount.ToString(CultureInfo.InvariantCulture))
                .Append(" status=").Append(SafeToken(rec.LiveStatus))
                .Append(" reason=").Append(SafeToken(rec.LiveReason));
            List<string> extraKeys = rec.Extra.Keys.ToList();
            extraKeys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < extraKeys.Count; i++)
            {
                line.Append(' ').Append(extraKeys[i]).Append('=').Append(SafeToken(rec.Extra[extraKeys[i]]));
            }

            if (rec.Observable)
            {
                for (int i = 0; i < ObsKeys.Length; i++)
                {
                    line.Append(' ').Append(ObsKeys[i]).Append('=').Append(SafeToken(Get(rec.Obs, ObsKeys[i])));
                }
            }

            return line.ToString();
        }

        // ==================== LIVE: SAVE AND EXIT ====================

        private static void StepSaveAndFinish()
        {
            AsfrB11Faults.DisarmAll();
            foreach (CaseContext ctx in contexts.Values) ResetRecoveryGate(ctx);

            bool savedOk = false;
            int driftCases = 0;
            liveDriftCases = 0;
            liveDriftDetails.Clear();
            try
            {
                if (!SmokeRunner.IsSandboxSavePathForVisual())
                {
                    throw new InvalidOperationException("save path is not the isolated SandboxSave leaf");
                }

                GameDataSaveLoader.SaveGame(SaveName);
                foreach (string caseId in CaseOrder)
                {
                    CaseRecord rec = records[caseId];
                    CaseContext ctx;
                    if (!rec.Observable || !contexts.TryGetValue(caseId, out ctx)) continue;
                    Dictionary<string, string> savedObs = Observe(ctx);
                    ctx.SaveObs = savedObs;
                    List<string> driftKeys = ctx.AfterObs != null
                        ? PersistentObsDriftKeys(ctx.AfterObs, savedObs)
                        : new List<string> { "afterObsMissing" };
                    if (driftKeys.Count > 0)
                    {
                        driftCases++;
                        string detail = caseId + ":" + string.Join("+", driftKeys.ToArray());
                        liveDriftDetails.Add(detail);
                        Log.Error(Prefix + "B12_LIVE_DRIFT case=" + caseId
                            + " keys=" + string.Join("+", driftKeys.ToArray()));
                    }

                    // The marker records the post-save observation as evidence, but any
                    // drift from the verified AfterObs fails the live gate below and is
                    // written into the marker, so reload1 cannot silently adopt the
                    // drifted state as its baseline.
                    rec.Obs = new Dictionary<string, string>(savedObs, StringComparer.Ordinal);
                }

                liveDriftCases = driftCases;
                DrugCounts finalDrugs = CountAntidotes();
                WriteMarker(finalDrugs.Known ? finalDrugs.Total.ToString(CultureInfo.InvariantCulture) : "UNKNOWN");
                savedOk = true;
                Info("B12_SAVE path=" + SavePath + " marker=" + MarkerPath
                    + " caseCount=" + CaseOrder.Length
                    + " antidoteTotal=" + (finalDrugs.Known ? finalDrugs.Total.ToString(CultureInfo.InvariantCulture) : "UNKNOWN")
                    + " driftCases=" + driftCases
                    + " driftDetails=" + (liveDriftDetails.Count == 0
                        ? "none" : SafeToken(string.Join(";", liveDriftDetails.ToArray())))
                    + " markerIsTestMetadataOnly=true");
            }
            catch (Exception ex)
            {
                Log.Error(Prefix + "B12_SAVE_FAILED " + ex.GetType().Name + ": " + ex.Message);
            }

            FinishLive(savedOk);
        }

        private static void WriteMarker(string finalAntidoteTotal)
        {
            StringBuilder sb = new StringBuilder();
            AppendMarker(sb, "version", "1");
            AppendMarker(sb, "stage", "live");
            AppendMarker(sb, "caseCount", CaseOrder.Length.ToString(CultureInfo.InvariantCulture));
            AppendMarker(sb, "caseOrder", string.Join(",", CaseOrder));
            AppendMarker(sb, "finalAntidoteTotal", finalAntidoteTotal);
            AppendMarker(sb, "driftCases", liveDriftCases.ToString(CultureInfo.InvariantCulture));
            AppendMarker(sb, "driftDetails", liveDriftDetails.Count == 0
                ? "none" : string.Join(";", liveDriftDetails.ToArray()));
            for (int i = 0; i < CaseOrder.Length; i++)
            {
                string caseId = CaseOrder[i];
                CaseRecord rec = records[caseId];
                string prefix = "case." + caseId + ".";
                AppendMarker(sb, prefix + "liveStatus", rec.LiveStatus);
                AppendMarker(sb, prefix + "liveReason", rec.LiveReason);
                AppendMarker(sb, prefix + "path", rec.Path);
                AppendMarker(sb, prefix + "subjectId", rec.SubjectId.ToString(CultureInfo.InvariantCulture));
                AppendMarker(sb, prefix + "actorId", rec.ActorId.ToString(CultureInfo.InvariantCulture));
                AppendMarker(sb, prefix + "rescuerId", rec.RescuerId.ToString(CultureInfo.InvariantCulture));
                AppendMarker(sb, prefix + "standId", rec.StandId.ToString(CultureInfo.InvariantCulture));
                AppendMarker(sb, prefix + "uid", rec.Uid);
                AppendMarker(sb, prefix + "hitCount", rec.HitCount.ToString(CultureInfo.InvariantCulture));
                AppendMarker(sb, prefix + "injectionPoint", rec.InjectionPoint);
                AppendMarker(sb, prefix + "faultHit", B(rec.FaultHit));
                AppendMarker(sb, prefix + "observable", B(rec.Observable));
                if (!rec.Observable) continue;
                for (int k = 0; k < ObsKeys.Length; k++)
                {
                    AppendMarker(sb, prefix + "obs." + ObsKeys[k], Get(rec.Obs, ObsKeys[k]));
                }
            }

            File.WriteAllText(MarkerPath, sb.ToString());
        }

        private static void AppendMarker(StringBuilder sb, string key, string value)
        {
            sb.Append(key).Append('=').Append(SafeMarkerValue(value)).Append('\n');
        }

        private static void FinishLive(bool savedOk)
        {
            if (finished) return;
            finished = true;
            Active = false;
            phase = Phase.Done;
            AsfrB11Faults.DisarmAll();
            foreach (CaseContext ctx in contexts.Values) ResetRecoveryGate(ctx);
            AsfrB11Faults.Uninstall();

            int expected = 0, unexpected = 0, notTested = 0, notExercised = 0, fixtureError = 0, timeout = 0;
            int fixedCount = 0, pendingResume = 0, delayControlOk = 0, faultHits = 0, diagnosticTerminalOk = 0;
            int anonymousOk = 0, silentOk = 0, cancelOk = 0, pendingLedger = 0;
            List<string> perCase = new List<string>();
            for (int i = 0; i < CaseOrder.Length; i++)
            {
                string caseId = CaseOrder[i];
                CaseRecord rec = records[caseId];
                perCase.Add(caseId + "=" + rec.LiveStatus);
                if (rec.HitCount > 0) faultHits += rec.HitCount;
                switch (rec.LiveStatus)
                {
                    case "CONTROL_OK": expected++; break;
                    case "PASS_FIXED": expected++; fixedCount++; break;
                    case "PENDING_RESUME_AT_SAVE": expected++; pendingResume++; break;
                    case "DELAY_CONTROL_OK": expected++; delayControlOk++; break;
                    case "DIAGNOSTIC_TERMINAL_OK": expected++; diagnosticTerminalOk++; break;
                    case "CONTROL_ANONYMOUS_OK": expected++; anonymousOk++; break;
                    case "CONTROL_SILENT_OK": expected++; silentOk++; break;
                    case "CONTROL_CANCEL_OK": expected++; cancelOk++; break;
                    case "PENDING_LEDGER_AT_SAVE": expected++; pendingLedger++; break;
                    case "UNEXPECTED_CONTROL":
                    case "DELAY_CONTROL_UNEXPECTED": unexpected++; break;
                    case "NOT_TESTED": notTested++; break;
                    case "NOT_EXERCISED": notExercised++; break;
                    case "TIMEOUT": timeout++; break;
                    case "PENDING":
                    case "FIXTURE_ERROR": fixtureError++; break;
                    default: unexpected++; break;
                }
            }

            bool allExpected = expected == CaseOrder.Length;
            bool resultOk = allExpected && unexpected == 0 && notTested == 0 && notExercised == 0
                && fixtureError == 0 && timeout == 0 && savedOk && pendingResume == 0
                && edgeFailed == 0 && edgeOk == 5 && !edgeSetupFailed
                && b12CheckFailed == 0 && b12CheckTotal > 0 && b12CheckOk == b12CheckTotal
                && liveDriftCases == 0;
            string summary = "B12_SUMMARY phase=live total=" + CaseOrder.Length
                + " expected=" + expected
                + " controlOk=" + Count("CONTROL_OK")
                + " fixed=" + fixedCount
                + " pendingResume=" + pendingResume
                + " delayControlOk=" + delayControlOk
                + " diagnosticTerminalOk=" + diagnosticTerminalOk
                + " anonymousOk=" + anonymousOk
                + " silentOk=" + silentOk
                + " cancelOk=" + cancelOk
                + " pendingLedger=" + pendingLedger
                + " b12ChecksOk=" + b12CheckOk
                + " b12ChecksFailed=" + b12CheckFailed
                + " b12ChecksTotal=" + b12CheckTotal
                + " edgeOk=" + edgeOk
                + " edgeFailed=" + edgeFailed
                + " unexpected=" + unexpected
                + " notTested=" + notTested
                + " notExercised=" + notExercised
                + " fixtureError=" + fixtureError
                + " timeout=" + timeout
                + " faultHits=" + faultHits
                + " driftCases=" + liveDriftCases
                + " driftDetails=" + (liveDriftDetails.Count == 0
                    ? "none" : SafeToken(string.Join(";", liveDriftDetails.ToArray())))
                + " saved=" + B(savedOk)
                + " cases=" + string.Join(",", perCase.ToArray());
            Info(summary);
            string resultLine = Prefix + "RESULT=" + (resultOk ? "PASS" : "FAIL");
            if (resultOk) Log.Message(resultLine);
            else Log.Error(resultLine);
            SmokeRunner.EndB12();
        }

        private static int Count(string status)
        {
            int value;
            return liveStatusCounts.TryGetValue(status, out value) ? value : 0;
        }

        private static void TimeoutLive()
        {
            if (current != null && !IsLiveCommitted(current.Case)) AbortCurrent("suiteTimeoutInPhase_" + phase, true);
            for (int i = 0; i < CaseOrder.Length; i++)
            {
                CaseRecord rec = records[CaseOrder[i]];
                if (!rec.LiveDone) CommitCase(CaseOrder[i], "NOT_EXERCISED", "suiteTimeoutBeforeCase", null);
            }

            FinishLive(false);
        }

        private static bool IsLiveCommitted(string caseId)
        {
            CaseRecord rec;
            return records.TryGetValue(caseId, out rec) && rec.LiveDone;
        }

        // ==================== COLD READ (reload1 = resume+verify+save, reload2 = confirm only) ====================

        private static CaseContext BuildReloadContext(
            Dictionary<string, string> marker,
            Map m,
            string caseId,
            ThingDef standDef,
            ThingDef statueDef,
            out int hitCount,
            out string liveStatus,
            out string liveReason,
            out bool observable)
        {
            string prefix = "case." + caseId + ".";
            liveStatus = MarkerGet(marker, prefix + "liveStatus", "UNKNOWN");
            liveReason = MarkerGet(marker, prefix + "liveReason", "UNKNOWN");
            observable = string.Equals(MarkerGet(marker, prefix + "observable", "false"), "true", StringComparison.OrdinalIgnoreCase);
            hitCount = MarkerInt(marker, prefix + "hitCount", -1);
            if (!observable) return null;
            int subjectId = MarkerInt(marker, prefix + "subjectId", -1);
            int actorId = MarkerInt(marker, prefix + "actorId", -1);
            int rescuerId = MarkerInt(marker, prefix + "rescuerId", -1);
            int standId = MarkerInt(marker, prefix + "standId", -1);
            string uid = MarkerGet(marker, prefix + "uid", "UNKNOWN");
            string path = MarkerGet(marker, prefix + "path", "UNKNOWN");
            Thing_AsfrLivingStatue statue = FindStatueByUid(m, statueDef, uid);
            Building_AsfrDisplayStand stand = FindStandById(m, standDef, standId);
            Pawn actor = FindSpawnedPawn(m, actorId);
            Pawn rescuer = FindSpawnedPawn(m, rescuerId);
            bool expectedSubjectSpawned = !string.Equals(
                MarkerGet(marker, prefix + "obs.subjectSpawned", "UNKNOWN"), "false", StringComparison.OrdinalIgnoreCase);
            Pawn subject = expectedSubjectSpawned
                ? FindSpawnedPawn(m, subjectId)
                : (statue != null && statue.InnerPawn != null && statue.InnerPawn.thingIDNumber == subjectId ? statue.InnerPawn : null);
            CaseContext ctx = new CaseContext
            {
                Case = caseId,
                Path = path,
                Uid = uid,
                Subject = subject,
                Actor = actor,
                Rescuer = rescuer,
                SubjectId = subjectId,
                ActorId = actorId,
                RescuerId = rescuerId,
                Statue = statue,
                Stand = stand,
                StandId = standId
            };
            if (subject != null)
            {
                ctx.Core = subject.GetComp<Comp_MindExpansion>();
                ctx.Social = subject.GetComp<Comp_AsfrSocialExperience>();
            }

            return ctx;
        }

        private static void VerifyReload1()
        {
            Dictionary<string, string> marker = ReadMarkerFile();
            string[] order = ReadOrderFromMarker(marker);
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (marker.Count == 0 || map == null)
            {
                for (int i = 0; i < order.Length; i++)
                    EmitReloadTerminal(order[i], "RELOAD_NOT_TESTED", "markerMissingOrNoLoadedMap", null);
                WriteSummary("reload1", 0, 0, order.Length, false);
                return;
            }

            ThingDef standDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.DisplayStandDefName);
            ThingDef statueDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.LivingStatueDefName);
            InfoReload("B12_MARKER path=" + MarkerPath + " caseCount=" + order.Length
                + " markerCaseCount=" + MarkerGet(marker, "caseCount", "UNKNOWN")
                + " stage=" + MarkerGet(marker, "stage", "UNKNOWN")
                + " driftCases=" + MarkerGet(marker, "driftCases", "UNKNOWN"));
            if (MarkerGet(marker, "driftCases", "UNKNOWN") != "0")
            {
                // The live marker baseline is the post-save observation; if live state
                // drifted from the verified AfterObs, that baseline is not evidence.
                // Refuse to confirm against it (and do not save/advance the marker).
                for (int i = 0; i < order.Length; i++)
                {
                    EmitReloadTerminal(order[i], "RELOAD_MISMATCH",
                        "liveDriftGateFailed_driftCases_" + MarkerGet(marker, "driftCases", "UNKNOWN")
                        + "_" + MarkerGet(marker, "driftDetails", "UNKNOWN"), null);
                }

                WriteSummary("reload1", 0, 0, Math.Max(1, order.Length), false);
                return;
            }

            List<string> summaryParts = new List<string>();
            int confirmed = 0, resumedOk = 0, mismatch = 0, notTested = 0;
            Dictionary<string, Dictionary<string, string>> reload1Obs =
                new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

            for (int i = 0; i < order.Length; i++)
            {
                string caseId = order[i];
                int hitCount;
                string liveStatus;
                string liveReason;
                bool observable;
                CaseContext ctx = BuildReloadContext(marker, map, caseId, standDef, statueDef,
                    out hitCount, out liveStatus, out liveReason, out observable);
                if (!observable || ctx == null)
                {
                    EmitReloadTerminal(caseId, "RELOAD_NOT_TESTED", "liveNotObservable_" + liveStatus, null);
                    summaryParts.Add(caseId + "=RELOAD_NOT_TESTED");
                    notTested++;
                    continue;
                }

                Dictionary<string, string> actual = Observe(ctx);
                reload1Obs[caseId] = actual;
                List<string> mismatches = new List<string>();
                string markerStageNote = SafeToken(liveReason);
                bool liveAcceptable = liveStatus == "CONTROL_OK" || liveStatus == "PASS_FIXED"
                    || liveStatus == "PENDING_RESUME_AT_SAVE" || liveStatus == "DELAY_CONTROL_OK"
                    || liveStatus == "DIAGNOSTIC_TERMINAL_OK"
                    || liveStatus == "CONTROL_ANONYMOUS_OK" || liveStatus == "CONTROL_SILENT_OK"
                    || liveStatus == "CONTROL_CANCEL_OK" || liveStatus == "PENDING_LEDGER_AT_SAVE";
                if (!liveAcceptable)
                {
                    // A cold read of an unexpected live outcome must never count as PASS.
                    mismatch++;
                    EmitReloadTerminal(caseId, "RELOAD_MISMATCH", "liveStatusNotAcceptable:" + liveStatus, actual);
                    summaryParts.Add(caseId + "=RELOAD_MISMATCH");
                    continue;
                }

                if (string.Equals(liveStatus, "PENDING_RESUME_AT_SAVE", StringComparison.Ordinal))
                {
                    string eventTick = MarkerGet(marker, "case." + caseId + ".obs.handoffEventTick", "UNKNOWN");
                    string primaryPart = ImpressionPart(Get(actual, "asfrImpressions"), ctx.ActorId);
                    string rescuerPart = ImpressionPart(Get(actual, "asfrImpressions"), ctx.RescuerId);
                    if (Get(actual, "pendingHandoffCount") != "0") mismatches.Add("pendingHandoffCount=" + Get(actual, "pendingHandoffCount"));
                    if (Get(actual, "handoffPhase") != "absent") mismatches.Add("handoffPhase=" + Get(actual, "handoffPhase"));
                    if (!IsTrue(actual, "asfrPrimary") || !IsTrue(actual, "asfrRescuer")) mismatches.Add("asfrImpressionsMissing");
                    if (primaryPart == "absent" || rescuerPart == "absent") mismatches.Add("asfrImpressionPartsMissing");
                    else
                    {
                        if (PartField(primaryPart, 2) != eventTick) mismatches.Add("primaryTick_" + PartField(primaryPart, 2) + "!=" + eventTick);
                        if (PartField(rescuerPart, 2) != eventTick) mismatches.Add("rescuerTick_" + PartField(rescuerPart, 2) + "!=" + eventTick);
                        if (PartField(primaryPart, 2) != PartField(rescuerPart, 2)) mismatches.Add("impressionTicksDiffer");
                    }

                    if (Get(actual, "settledKeyOccurrences") != "1") mismatches.Add("settledKeyOccurrences=" + Get(actual, "settledKeyOccurrences"));
                    if (Get(actual, "dedupeOccurrences") != "1") mismatches.Add("dedupeOccurrences=" + Get(actual, "dedupeOccurrences"));
                    if (Get(actual, "experienceCount") != "1") mismatches.Add("experienceCount=" + Get(actual, "experienceCount"));
                    if (Get(actual, "memoryCount") != "1") mismatches.Add("memoryCount=" + Get(actual, "memoryCount"));
                    if (Get(actual, "asfrImpressionCount") != "2") mismatches.Add("asfrImpressionCount=" + Get(actual, "asfrImpressionCount"));
                    if (Get(actual, "feedbackShown") != "1") mismatches.Add("feedbackShown=" + Get(actual, "feedbackShown"));
                    if (IsTrue(actual, "pendingFeedback")) mismatches.Add("pendingFeedbackStillTrue");
                    if (Get(actual, "pendingCoreFollowUpCount") != "0") mismatches.Add("pendingCoreFollowUpCount=" + Get(actual, "pendingCoreFollowUpCount"));
                    if (Get(actual, "axes") != MarkerGet(marker, "case.F2.obs.axes", "UNKNOWN"))
                        mismatches.Add("axesNotBaseline_" + Get(actual, "axes"));
                    if (Get(actual, "dailyShame") != MarkerGet(marker, "case.F2.obs.dailyShame", "UNKNOWN")
                        || Get(actual, "dailyCorruption") != MarkerGet(marker, "case.F2.obs.dailyCorruption", "UNKNOWN")
                        || Get(actual, "dailyBrainwashing") != MarkerGet(marker, "case.F2.obs.dailyBrainwashing", "UNKNOWN"))
                        mismatches.Add("dailyNotBaseline");

                    if (mismatches.Count == 0)
                    {
                        resumedOk++;
                        EmitReloadTerminal(caseId, "RELOAD_RESUMED_OK",
                            "cold-read-product-tick-completed-pending-handoff-with-original-event-tick-and-single-feedback",
                            actual);
                        summaryParts.Add(caseId + "=RELOAD_RESUMED_OK");
                    }
                    else
                    {
                        mismatch++;
                        EmitReloadTerminal(caseId, "RELOAD_MISMATCH", FailReason(mismatches), actual);
                        summaryParts.Add(caseId + "=RELOAD_MISMATCH");
                    }

                    continue;
                }

                bool diagnosticTerminal = string.Equals(
                    liveStatus, "DIAGNOSTIC_TERMINAL_OK", StringComparison.Ordinal);
                if (diagnosticTerminal)
                {
                    // The bounded-wait terminal diagnostic must survive the cold read intact.
                    // These semantic checks are in addition to (not instead of) the
                    // full-key comparison below.
                    if (Get(actual, "pendingHandoffCount") != "1") mismatches.Add("pendingHandoffCount=" + Get(actual, "pendingHandoffCount"));
                    if (Get(actual, "handoffPhase") != "3") mismatches.Add("handoffPhase=" + Get(actual, "handoffPhase"));
                    if (Get(actual, "activeHandoffCount") != "0") mismatches.Add("activeHandoffCount=" + Get(actual, "activeHandoffCount"));
                    if (!Get(actual, "handoffError").StartsWith("dependencyUnavailable:primary:", StringComparison.Ordinal))
                        mismatches.Add("handoffError=" + Get(actual, "handoffError"));
                    if (Get(actual, "settledKeyOccurrences") != "0") mismatches.Add("settledKeyOccurrences=" + Get(actual, "settledKeyOccurrences"));
                    if (Get(actual, "asfrImpressionCount") != "1" || !IsTrue(actual, "asfrRescuer"))
                        mismatches.Add("rescuerImpressionMissing=" + Get(actual, "asfrImpressionCount"));
                    string f7wRescuerPart = ImpressionPart(Get(actual, "asfrImpressions"), ctx.RescuerId);
                    if (f7wRescuerPart == "absent"
                        || !f7wRescuerPart.EndsWith("RescuedGrateful", StringComparison.Ordinal)
                        || PartField(f7wRescuerPart, 2) != MarkerGet(marker, "case." + caseId + ".obs.handoffEventTick", "UNKNOWN"))
                        mismatches.Add("rescuerImpressionNotOriginal_" + f7wRescuerPart);
                    if (Get(actual, "dedupeOccurrences") != "1") mismatches.Add("dedupeOccurrences=" + Get(actual, "dedupeOccurrences"));
                    if (Get(actual, "experienceCount") != "1") mismatches.Add("experienceCount=" + Get(actual, "experienceCount"));
                    if (Get(actual, "pendingCoreFollowUpCount") != "0") mismatches.Add("pendingCoreFollowUpCount=" + Get(actual, "pendingCoreFollowUpCount"));
                    int waitedTicks = ParseWaitedTicks(Get(actual, "handoffError"));
                    if (waitedTicks < AsfrStatuePendingHandoff.MaxActorWaitTicks)
                        mismatches.Add("actorWaitTooShort_waited_" + waitedTicks);
                    // Explicit volatile transition (see F7wReloadVolatileObsKeys): live
                    // the despawned actor was still resolvable as not spawned; after
                    // save/load it is unresolvable, so both actor keys read UNKNOWN.
                    if (MarkerGet(marker, "case." + caseId + ".obs.actorSpawned", "UNKNOWN") != "false")
                        mismatches.Add("liveActorSpawnedNotFalse_"
                            + MarkerGet(marker, "case." + caseId + ".obs.actorSpawned", "UNKNOWN"));
                    if (Get(actual, "actorSpawned") != "UNKNOWN")
                        mismatches.Add("reloadActorSpawnedNotUnknown_" + Get(actual, "actorSpawned"));
                    if (Get(actual, "actorEligible") != "UNKNOWN")
                        mismatches.Add("reloadActorEligibleNotUnknown_" + Get(actual, "actorEligible"));
                }

                for (int k = 0; k < ObsKeys.Length; k++)
                {
                    string key = ObsKeys[k];
                    if (NonPersistentObsKeys.Contains(key) || DrugObsKeys.Contains(key)) continue;
                    if (diagnosticTerminal && F7wReloadVolatileObsKeys.Contains(key)) continue;
                    string expected = MarkerGet(marker, "case." + caseId + ".obs." + key, "UNKNOWN");
                    string now = Get(actual, key);
                    if (!string.Equals(expected, now, StringComparison.Ordinal))
                    {
                        mismatches.Add(key + ":" + expected + "->" + now);
                    }
                }

                if (mismatches.Count == 0)
                {
                    confirmed++;
                    EmitReloadTerminal(caseId, "RELOAD_CONFIRMED",
                        diagnosticTerminal
                            ? "terminal-diagnostic-persisted-fullKeyExceptExplicitActorVolatile"
                            : "persistentStateIdenticalIncludingPendingHandoffDiagnostics", actual);
                    summaryParts.Add(caseId + "=RELOAD_CONFIRMED");
                }
                else
                {
                    mismatch++;
                    EmitReloadTerminal(caseId, "RELOAD_MISMATCH", FailReason(mismatches), actual);
                    summaryParts.Add(caseId + "=RELOAD_MISMATCH");
                }
            }

            // Persist the post-resume state for the second cold read, then describe exactly
            // what was saved (marker is test metadata only; the product saved its own state).
            bool reloadSaveOk = SaveReloadState(reload1Obs, ctxProvider: order, standDef, statueDef, marker, caseIdProvider: null);
            if (reloadSaveOk)
            {
                WriteReload1Marker(marker, order, reload1Obs, resumedOk, confirmed, mismatch, notTested);
            }
            else
            {
                // Do NOT swallow a failed save: never advance the marker to "reloaded" (the
                // second cold read must not run against the stale live save and pretend).
                WriteReloadFailedMarker(marker, "reload1SaveFailed");
                Log.Error(ReloadPrefix + "B12_RELOAD1_SAVE_FAILED marker NOT advanced to reloaded");
            }

            int failureCount = mismatch + notTested + (reloadSaveOk ? 0 : 1);
            bool reload1Pass = reloadSaveOk && mismatch == 0 && notTested == 0
                && (confirmed + resumedOk == order.Length) && resumedOk == 0;
            WriteSummary("reload1", confirmed, resumedOk, failureCount, reload1Pass);
            InfoReload("B12_RELOAD1_SUMMARY confirmed=" + confirmed + " resumedOk=" + resumedOk
                + " mismatch=" + mismatch + " notTested=" + notTested + " saved=" + B(reloadSaveOk)
                + " cases=" + string.Join(",", summaryParts.ToArray()));
        }

        private static bool SaveReloadState(
            Dictionary<string, Dictionary<string, string>> reload1Obs,
            string[] ctxProvider,
            ThingDef standDef,
            ThingDef statueDef,
            Dictionary<string, string> marker,
            string caseIdProvider)
        {
            try
            {
                GameDataSaveLoader.SaveGame(SaveName);
            }
            catch (Exception ex)
            {
                Log.Error(ReloadPrefix + "reload1 save failed: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            // Re-observe after SaveGame (PostExposeData normalization) so the marker stores
            // the state actually written to disk.
            Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (m == null)
            {
                Log.Error(ReloadPrefix + "reload1 save verification failed: no loaded map after save");
                return false;
            }

            bool driftOk = true;
            for (int i = 0; i < ctxProvider.Length; i++)
            {
                string caseId = ctxProvider[i];
                int hitCount;
                string liveStatus;
                string liveReason;
                bool observable;
                CaseContext ctx = BuildReloadContext(marker, m, caseId, standDef, statueDef,
                    out hitCount, out liveStatus, out liveReason, out observable);
                if (ctx == null) continue;
                Dictionary<string, string> savedObs = Observe(ctx);
                Dictionary<string, string> verifiedObs;
                if (reload1Obs.TryGetValue(caseId, out verifiedObs))
                {
                    List<string> driftKeys = PersistentObsDriftKeys(verifiedObs, savedObs);
                    if (driftKeys.Count > 0)
                    {
                        driftOk = false;
                        Log.Error(ReloadPrefix + "B12_RELOAD1_SAVE_DRIFT case=" + caseId
                            + " keys=" + string.Join("+", driftKeys.ToArray()));
                    }
                }
                else
                {
                    driftOk = false;
                    Log.Error(ReloadPrefix + "B12_RELOAD1_SAVE_DRIFT case=" + caseId
                        + " keys=verifiedObsMissing");
                }

                reload1Obs[caseId] = savedObs;
            }

            // Returning false keeps the marker unadvanced and fails reload1, instead of
            // letting reload2 confirm against a silently drifted post-save baseline.
            return driftOk;
        }

        private static void WriteReloadFailedMarker(Dictionary<string, string> oldMarker, string reason)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in oldMarker)
            {
                if (kv.Key == "stage") continue;
                if (kv.Key == "reload1Summary") continue;
                AppendMarker(sb, kv.Key, kv.Value);
            }

            AppendMarker(sb, "stage", "reloadFailed");
            AppendMarker(sb, "reload1Summary", SafeToken(reason ?? "unknown"));
            File.WriteAllText(MarkerPath, sb.ToString());
        }

        private static void WriteReload1Marker(
            Dictionary<string, string> oldMarker,
            string[] order,
            Dictionary<string, Dictionary<string, string>> reload1Obs,
            int resumedOk,
            int confirmed,
            int mismatch,
            int notTested)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in oldMarker)
            {
                if (kv.Key == "stage") continue;
                if (kv.Key.StartsWith("reload1.", StringComparison.Ordinal)) continue;
                if (kv.Key == "reload1Summary") continue;
                AppendMarker(sb, kv.Key, kv.Value);
            }

            AppendMarker(sb, "stage", "reloaded");
            AppendMarker(sb, "reload1Summary", "confirmed=" + confirmed + ",resumedOk=" + resumedOk
                + ",mismatch=" + mismatch + ",notTested=" + notTested);
            for (int i = 0; i < order.Length; i++)
            {
                string caseId = order[i];
                Dictionary<string, string> obs;
                if (!reload1Obs.TryGetValue(caseId, out obs)) continue;
                for (int k = 0; k < ObsKeys.Length; k++)
                {
                    AppendMarker(sb, "reload1." + caseId + "." + ObsKeys[k], Get(obs, ObsKeys[k]));
                }
            }

            File.WriteAllText(MarkerPath, sb.ToString());
        }

        private static void VerifyReload2()
        {
            Dictionary<string, string> marker = ReadMarkerFile();
            string[] order = ReadOrderFromMarker(marker);
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (marker.Count == 0 || map == null
                || !string.Equals(MarkerGet(marker, "stage", "missing"), "reloaded", StringComparison.Ordinal))
            {
                for (int i = 0; i < order.Length; i++)
                    EmitReloadTerminal(order[i], "RELOAD_NOT_TESTED", "reload1DidNotCompleteOrMarkerMissing", null);
                WriteSummary("reload2", 0, 0, Math.Max(1, order.Length), false);
                return;
            }

            string reload1Summary = MarkerGet(marker, "reload1Summary", string.Empty);
            bool reload1GateOk = reload1Summary.Contains(",mismatch=0,")
                && reload1Summary.EndsWith("notTested=0", StringComparison.Ordinal);
            if (!reload1GateOk)
            {
                // The second cold read must not report PASS when the first cold read's gate
                // did not pass (mismatch / notTested / save failure).
                for (int i = 0; i < order.Length; i++)
                    EmitReloadTerminal(order[i], "RELOAD_MISMATCH", "reload1GateFailed:" + SafeToken(reload1Summary), null);
                WriteSummary("reload2", 0, 0, Math.Max(1, order.Length), false);
                return;
            }

            ThingDef standDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.DisplayStandDefName);
            ThingDef statueDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.LivingStatueDefName);
            int stable = 0, mismatch = 0, notTested = 0;
            List<string> summaryParts = new List<string>();
            for (int i = 0; i < order.Length; i++)
            {
                string caseId = order[i];
                int hitCount;
                string liveStatus;
                string liveReason;
                bool observable;
                CaseContext ctx = BuildReloadContext(marker, map, caseId, standDef, statueDef,
                    out hitCount, out liveStatus, out liveReason, out observable);
                if (!observable || ctx == null)
                {
                    EmitReloadTerminal(caseId, "RELOAD_NOT_TESTED", "notObservable", null);
                    summaryParts.Add(caseId + "=RELOAD_NOT_TESTED");
                    notTested++;
                    continue;
                }

                Dictionary<string, string> actual = Observe(ctx);
                List<string> mismatches = new List<string>();
                for (int k = 0; k < ObsKeys.Length; k++)
                {
                    string key = ObsKeys[k];
                    if (NonPersistentObsKeys.Contains(key) || DrugObsKeys.Contains(key)) continue;
                    string expected = MarkerGet(marker, "reload1." + caseId + "." + key, "UNKNOWN");
                    string now = Get(actual, key);
                    if (!string.Equals(expected, now, StringComparison.Ordinal))
                        mismatches.Add(key + ":" + expected + "->" + now);
                }

                string liveStatusForCase = MarkerGet(marker, "case." + caseId + ".liveStatus", "UNKNOWN");
                if (string.Equals(liveStatusForCase, "DIAGNOSTIC_TERMINAL_OK", StringComparison.Ordinal))
                {
                    // F7W keeps one terminal dependency diagnostic (never auto-completed).
                    if (Get(actual, "pendingHandoffCount") != "1")
                        mismatches.Add("pendingHandoffCount=" + Get(actual, "pendingHandoffCount"));
                    if (Get(actual, "handoffPhase") != "3")
                        mismatches.Add("handoffPhase=" + Get(actual, "handoffPhase"));
                }
                else if (Get(actual, "pendingHandoffCount") != "0")
                {
                    mismatches.Add("pendingHandoffCount=" + Get(actual, "pendingHandoffCount"));
                }
                if (mismatches.Count == 0)
                {
                    stable++;
                    EmitReloadTerminal(caseId, "RELOAD2_STABLE_OK", "secondColdReadAddedNothing", actual);
                    summaryParts.Add(caseId + "=RELOAD2_STABLE_OK");
                }
                else
                {
                    mismatch++;
                    EmitReloadTerminal(caseId, "RELOAD2_MISMATCH", FailReason(mismatches), actual);
                    summaryParts.Add(caseId + "=RELOAD2_MISMATCH");
                }
            }

            bool reload2Pass = reload1GateOk && mismatch == 0 && notTested == 0 && stable == order.Length;
            WriteSummary("reload2", stable, 0, mismatch + notTested + (reload2Pass ? 0 : 1), reload2Pass);
            InfoReload("B12_RELOAD2_SUMMARY stable=" + stable + " mismatch=" + mismatch
                + " notTested=" + notTested + " cases=" + string.Join(",", summaryParts.ToArray()));
        }

        private static void WriteSummary(string phaseName, int confirmed, int resumedOk, int mismatchOrNotTested, bool resultOk)
        {
            string summary = "B12_SUMMARY phase=" + phaseName
                + " confirmed=" + confirmed
                + " resumedOk=" + resumedOk
                + " mismatchOrNotTested=" + mismatchOrNotTested
                + " result=" + (resultOk ? "PASS" : "FAIL");
            InfoReload(summary);
            string resultLine = ReloadPrefix + "RESULT=" + (resultOk ? "PASS" : "FAIL");
            if (resultOk) Log.Message(resultLine);
            else Log.Error(resultLine);
        }

        private static void EmitReloadTerminal(
            string caseId,
            string status,
            string reason,
            Dictionary<string, string> obs)
        {
            StringBuilder line = new StringBuilder();
            line.Append("B12_CASE phase=").Append(reloadStage == 2 ? "reload2" : "reload1")
                .Append(" case=").Append(caseId)
                .Append(" status=").Append(SafeToken(status))
                .Append(" reason=").Append(SafeToken(reason));
            if (obs != null)
            {
                for (int i = 0; i < ObsKeys.Length; i++)
                {
                    line.Append(' ').Append(ObsKeys[i]).Append('=').Append(SafeToken(Get(obs, ObsKeys[i])));
                }
            }

            InfoReload(line.ToString());
        }

        private static void TimeoutReload()
        {
            Dictionary<string, string> marker = ReadMarkerFile();
            string[] order = ReadOrderFromMarker(marker);
            for (int i = 0; i < order.Length; i++)
                EmitReloadTerminal(order[i], "RELOAD_TIMEOUT", "reloadTimeout", null);
            WriteSummary(reloadStage == 2 ? "reload2" : "reload1", 0, 0, Math.Max(1, order.Length), false);
            FinishReload();
        }

        private static void FinishReload()
        {
            if (reloadFinished) return;
            reloadFinished = true;
            Active = false;
            SmokeRunner.EndB12Reload();
        }

        // ==================== OBSERVATION ====================

        private static Dictionary<string, string> Observe(CaseContext ctx)
        {
            Dictionary<string, string> d = UnknownObs();
            if (ctx == null) return d;
            try
            {
                FillObservation(d, ctx);
            }
            catch (Exception ex)
            {
                d["observationError"] = SafeToken(ex.GetType().Name + "_" + ex.Message);
            }

            return d;
        }

        private static void FillObservation(Dictionary<string, string> d, CaseContext ctx)
        {
            Pawn s = ctx.Subject;
            Comp_MindExpansion core = ctx.Core ?? (s != null ? s.GetComp<Comp_MindExpansion>() : null);
            Comp_AsfrSocialExperience social = ctx.Social ?? (s != null ? s.GetComp<Comp_AsfrSocialExperience>() : null);
            int subjectId = ctx.SubjectId >= 0 ? ctx.SubjectId : (s != null ? s.thingIDNumber : -1);
            string uid = ctx.Uid ?? string.Empty;

            d["subjectSpawned"] = s != null ? B(s.Spawned) : "UNKNOWN";
            d["subjectDead"] = s != null ? B(s.Dead) : "UNKNOWN";
            d["subjectRecovering"] = s != null ? B(AsfrApi.IsRecovering(s)) : "UNKNOWN";
            d["fullySealed"] = s != null ? B(AsfrApi.IsFullySealed(s)) : "UNKNOWN";
            d["subjectContainer"] = s == null ? "UNKNOWN" : ContainerText(s);
            d["worldPawnContains"] = s != null && Find.WorldPawns != null ? B(Find.WorldPawns.Contains(s)) : "UNKNOWN";
            d["axes"] = s != null ? AxesText(s) : "UNKNOWN";
            d["identityCopiesOnMap"] = subjectId >= 0 && map != null
                ? CountIdentityCopies(subjectId).ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
            d["actorSpawned"] = ctx.Actor != null ? B(ctx.Actor.Spawned) : "UNKNOWN";
            d["actorEligible"] = ctx.Actor != null ? B(MindExpansionEligibility.IsEligibleAdult(ctx.Actor)) : "UNKNOWN";
            d["rescuerSpawned"] = ctx.Rescuer != null ? B(ctx.Rescuer.Spawned) : "UNKNOWN";
            d["rescuerEligible"] = ctx.Rescuer != null ? B(MindExpansionEligibility.IsEligibleAdult(ctx.Rescuer)) : "UNKNOWN";

            if (core != null)
            {
                d["dailyDayStamp"] = ReflectionInt(core, CoreDayStampField);
                d["dailyShame"] = ReflectionFloat(core, CoreShameTodayField);
                d["dailyCorruption"] = ReflectionFloat(core, CoreCorruptionTodayField);
                d["dailyBrainwashing"] = ReflectionFloat(core, CoreBrainwashingTodayField);
                IReadOnlyList<MindExpansionExperienceRecord> exps = MindExpansionApi.GetRecentExperiences(s);
                d["experienceCount"] = exps != null ? exps.Count.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                d["coreLogCount"] = core.RecentLogs != null ? core.RecentLogs.Count.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                FillDedupe(d, core, uid, subjectId);
                FillCoreImpressions(d, core, ctx.ActorId, ctx.RescuerId);
                d["pendingCoreFollowUpCount"] = core.PendingExperienceFollowUpCount.ToString(CultureInfo.InvariantCulture);
                d["coreFollowUpOverflow"] = core.ExperienceFollowUpOverflowCount.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                d["experienceCount"] = "UNKNOWN";
                d["coreLogCount"] = "UNKNOWN";
                d["pendingCoreFollowUpCount"] = "UNKNOWN";
                d["coreFollowUpOverflow"] = "UNKNOWN";
            }

            FillMemories(d, s);

            if (social != null)
            {
                FillSettled(d, social, uid, subjectId);
                FillAsfrImpressions(d, social, ctx.ActorId, ctx.RescuerId);
                FillAsfrImpressionTicks(d, social);
                d["pendingFeedback"] = B(social.PendingStatueFeedback);
                d["feedbackShown"] = social.StatueFeedbackShownCount.ToString(CultureInfo.InvariantCulture);
                d["feedbackLastTick"] = social.LastStatueFeedbackTick.ToString(CultureInfo.InvariantCulture);
                d["feedbackMatchesKindOnly"] = B(string.Equals(
                    social.LastStatueFeedbackText ?? string.Empty,
                    MindExpansionText.T("MEASFR_StatueFeedback_TouchOnly"),
                    StringComparison.Ordinal));
                d["feedbackPendingCount"] = ReflectionInt(social, SocialPendingCountField);
                d["feedbackPendingUid"] = ReflectionString(social, SocialPendingUidField);
                FillHandoff(d, social, uid, subjectId);
            }

            bool statuePresent = ctx.Statue != null && !ctx.Statue.Destroyed && ctx.Statue.Spawned;
            d["statuePresent"] = B(statuePresent);
            if (statuePresent)
            {
                Thing_AsfrLivingStatue statue = ctx.Statue;
                d["statueInnerId"] = statue.InnerPawn != null ? statue.InnerPawn.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "none";
                d["statueOriginalId"] = statue.OriginalPawnId.ToString(CultureInfo.InvariantCulture);
                AsfrStatuePendingExperienceSummary pending = statue.PendingExperience;
                d["statuePendingTotal"] = pending.TotalCount.ToString(CultureInfo.InvariantCulture);
                d["statuePendingIntensity"] = F(pending.TotalIntensity);
                d["statuePendingBuckets"] = pending.buckets.Count.ToString(CultureInfo.InvariantCulture);
                d["statuePendingPublic"] = pending.publicCount.ToString(CultureInfo.InvariantCulture);
                AsfrStatuePendingActorBucket primary = pending.GetPrimaryActorBucket();
                d["statuePendingPrimary"] = primary != null ? primary.actorThingId.ToString(CultureInfo.InvariantCulture) : "none";
                d["statuePendingSchema"] = pending.perceptionSchema.ToString(CultureInfo.InvariantCulture);
                d["statuePendingKindMask"] = pending.PerceivedKindMask.ToString(CultureInfo.InvariantCulture);
                d["statuePendingOmittedFragments"] = pending.omittedPerceptionFragments.ToString(CultureInfo.InvariantCulture);
                d["statuePendingOmittedEvents"] = pending.omittedPerceptionEvents.ToString(CultureInfo.InvariantCulture);
                d["statuePendingCount"] = pending.totalCount.ToString(CultureInfo.InvariantCulture);
                d["statuePendingFirstTick"] = pending.firstTick.ToString(CultureInfo.InvariantCulture);
                d["statuePendingLastTick"] = pending.lastTick.ToString(CultureInfo.InvariantCulture);
                d["statuePendingActorKnowledge"] = primary != null
                    ? ((int)primary.actorKnowledge).ToString(CultureInfo.InvariantCulture) : "none";
                d["statuePendingRisk"] = primary != null
                    ? ((int)primary.locationRisk).ToString(CultureInfo.InvariantCulture) : "none";
                d["statuePendingExposure"] = primary != null
                    ? ((int)primary.exposureKnowledge).ToString(CultureInfo.InvariantCulture) : "none";
                d["statuePendingWitnessStatus"] = primary != null
                    ? ((int)primary.actualThirdPartyWitness).ToString(CultureInfo.InvariantCulture) : "none";
                d["statuePendingWitnessId"] = primary != null && primary.witnessThingId >= 0
                    ? primary.witnessThingId.ToString(CultureInfo.InvariantCulture) : "none";
                d["statuePendingWitnessKnowledge"] = primary != null
                    ? ((int)primary.witnessKnowledge).ToString(CultureInfo.InvariantCulture) : "none";
                AsfrStatuePendingActorBucket recognized = pending.GetPrimaryRecognizedContactBucket();
                AsfrStatuePendingActorBucket recognizedWitness = pending.GetPrimaryRecognizedWitnessBucket();
                d["statuePendingRecognizedActor"] = recognized != null
                    ? recognized.actorThingId.ToString(CultureInfo.InvariantCulture) : "none";
                d["statuePendingRecognizedWitness"] = recognizedWitness != null
                    ? recognizedWitness.witnessThingId.ToString(CultureInfo.InvariantCulture) : "none";
                d["statueObjectiveCount"] = statue.ObjectiveHistory != null
                    ? statue.ObjectiveHistory.Count.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                d["statueLastObjectiveKey"] = statue.ObjectiveHistory != null && statue.ObjectiveHistory.Count > 0
                    ? (statue.ObjectiveHistory[statue.ObjectiveHistory.Count - 1].eventKey ?? string.Empty) : "none";
            }
            else
            {
                d["statueInnerId"] = "absent";
                d["statueOriginalId"] = "absent";
                d["statuePendingTotal"] = "absent";
                d["statuePendingIntensity"] = "absent";
                d["statuePendingBuckets"] = "absent";
                d["statuePendingPublic"] = "absent";
                d["statuePendingPrimary"] = "absent";
                d["statuePendingSchema"] = "absent";
                d["statuePendingKindMask"] = "absent";
                d["statuePendingOmittedFragments"] = "absent";
                d["statuePendingOmittedEvents"] = "absent";
                d["statuePendingCount"] = "absent";
                d["statuePendingFirstTick"] = "absent";
                d["statuePendingLastTick"] = "absent";
                d["statuePendingActorKnowledge"] = "absent";
                d["statuePendingRisk"] = "absent";
                d["statuePendingExposure"] = "absent";
                d["statuePendingWitnessStatus"] = "absent";
                d["statuePendingWitnessId"] = "absent";
                d["statuePendingWitnessKnowledge"] = "absent";
                d["statuePendingRecognizedActor"] = "absent";
                d["statuePendingRecognizedWitness"] = "absent";
                d["statueObjectiveCount"] = "absent";
                d["statueLastObjectiveKey"] = "absent";
            }

            bool standPresent = ctx.Stand != null && !ctx.Stand.Destroyed && ctx.Stand.Spawned;
            d["standPresent"] = B(standPresent);
            if (standPresent)
            {
                d["standBound"] = B(ctx.Stand.HasDisplayedStatue);
                d["standStatueUid"] = ctx.Stand.HasDisplayedStatue && ctx.Stand.DisplayedStatue != null
                    ? ctx.Stand.DisplayedStatue.StatueUid : "none";
            }
            else
            {
                d["standBound"] = "UNKNOWN";
                d["standStatueUid"] = "UNKNOWN";
            }

            DrugCounts drugs = CountAntidotes();
            d["antidoteTotal"] = drugs.Known ? drugs.Total.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
            d["antidoteGround"] = drugs.Known ? drugs.Ground.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
            d["antidoteCarried"] = drugs.Known ? drugs.Carried.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
        }

        private static void FillHandoff(
            Dictionary<string, string> d,
            Comp_AsfrSocialExperience social,
            string uid,
            int subjectId)
        {
            try
            {
                d["pendingHandoffCount"] = social.PendingStatueHandoffCount.ToString(CultureInfo.InvariantCulture);
                d["activeHandoffCount"] = social.ActiveStatueHandoffCount.ToString(CultureInfo.InvariantCulture);
                d["handoffDiagnosticDropped"] = social.StatueHandoffDiagnosticsDroppedCount.ToString(CultureInfo.InvariantCulture);
                d["feedbackQueueCount"] = social.PendingStatueFeedbackQueueCount.ToString(CultureInfo.InvariantCulture);
                AsfrStatuePendingHandoff record = social.FindPendingStatueHandoff(uid, subjectId);
                if (record == null)
                {
                    d["handoffPhase"] = "absent";
                    d["handoffCoreState"] = "absent";
                    d["handoffFeedbackState"] = "absent";
                    d["handoffPrimaryState"] = "absent";
                    d["handoffRescuerState"] = "absent";
                    d["handoffFailures"] = "0";
                    d["handoffAttempts"] = "0";
                    d["handoffEventTick"] = "absent";
                    d["handoffError"] = "none";
                    d["handoffSnapshotTotal"] = "absent";
                    d["handoffSnapshotIntensity"] = "absent";
                    d["handoffSnapshotBuckets"] = "absent";
                    d["handoffPollScans"] = "0";
                    return;
                }

                d["handoffPhase"] = record.phase.ToString(CultureInfo.InvariantCulture);
                d["handoffCoreState"] = record.coreState.ToString(CultureInfo.InvariantCulture);
                d["handoffFeedbackState"] = record.feedbackState.ToString(CultureInfo.InvariantCulture);
                d["handoffPrimaryState"] = record.primary != null ? record.primary.state.ToString(CultureInfo.InvariantCulture) : "-1";
                d["handoffRescuerState"] = record.rescuer != null ? record.rescuer.state.ToString(CultureInfo.InvariantCulture) : "-1";
                d["handoffFailures"] = record.failureCount.ToString(CultureInfo.InvariantCulture);
                d["handoffAttempts"] = record.attemptCount.ToString(CultureInfo.InvariantCulture);
                d["handoffEventTick"] = record.eventTick.ToString(CultureInfo.InvariantCulture);
                d["handoffError"] = string.IsNullOrEmpty(record.lastError) ? "none" : SafeToken(record.lastError);
                d["handoffSnapshotTotal"] = record.snapshot != null ? record.snapshot.totalCount.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                d["handoffSnapshotIntensity"] = record.snapshot != null ? F(record.snapshot.totalIntensity) : "UNKNOWN";
                d["handoffSnapshotBuckets"] = record.snapshot != null && record.snapshot.buckets != null
                    ? record.snapshot.buckets.Count.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                d["handoffPollScans"] = record.dependencyPolls.ToString(CultureInfo.InvariantCulture);
            }
            catch
            {
                d["pendingHandoffCount"] = "UNKNOWN";
            }
        }

        private static void FillDedupe(Dictionary<string, string> d, Comp_MindExpansion core, string uid, int subjectId)
        {
            if (core == null || string.IsNullOrEmpty(uid) || subjectId < 0 || CoreDedupeField == null)
            {
                d["dedupeOccurrences"] = "UNKNOWN";
                d["dedupeTick"] = "UNKNOWN";
                d["dedupeKeyPresent"] = "UNKNOWN";
                return;
            }

            try
            {
                string key = "asfr.statue|" + uid + "|" + subjectId.ToString(CultureInfo.InvariantCulture);
                object raw = CoreDedupeField.GetValue(core);
                List<MindExpansionDedupeRecord> list = raw as List<MindExpansionDedupeRecord>;
                if (raw != null && list == null)
                {
                    d["dedupeOccurrences"] = "UNKNOWN";
                    d["dedupeTick"] = "UNKNOWN";
                    d["dedupeKeyPresent"] = "UNKNOWN";
                    return;
                }

                int occurrences = 0;
                int tick = -1;
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        MindExpansionDedupeRecord item = list[i];
                        if (item != null && string.Equals(item.Key, key, StringComparison.Ordinal))
                        {
                            occurrences++;
                            tick = item.Tick;
                        }
                    }
                }

                d["dedupeOccurrences"] = occurrences.ToString(CultureInfo.InvariantCulture);
                d["dedupeTick"] = occurrences > 0 ? tick.ToString(CultureInfo.InvariantCulture) : "absent";
                d["dedupeKeyPresent"] = B(occurrences > 0);
            }
            catch
            {
                d["dedupeOccurrences"] = "UNKNOWN";
                d["dedupeTick"] = "UNKNOWN";
                d["dedupeKeyPresent"] = "UNKNOWN";
            }
        }

        private static void FillSettled(Dictionary<string, string> d, Comp_AsfrSocialExperience social, string uid, int subjectId)
        {
            if (social == null || string.IsNullOrEmpty(uid) || subjectId < 0)
            {
                d["settledKeyCount"] = "UNKNOWN";
                d["settledKeyOccurrences"] = "UNKNOWN";
                d["settledKeyPresent"] = "UNKNOWN";
                return;
            }

            try
            {
                IReadOnlyList<string> keys = social.SettledStatueKeys;
                string key = uid + "|" + subjectId.ToString(CultureInfo.InvariantCulture);
                int occurrences = 0;
                if (keys != null)
                {
                    for (int i = 0; i < keys.Count; i++)
                    {
                        if (string.Equals(keys[i], key, StringComparison.Ordinal)) occurrences++;
                    }
                }

                d["settledKeyCount"] = keys != null ? keys.Count.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                d["settledKeyOccurrences"] = keys != null ? occurrences.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                d["settledKeyPresent"] = keys != null ? B(occurrences > 0) : "UNKNOWN";
            }
            catch
            {
                d["settledKeyCount"] = "UNKNOWN";
                d["settledKeyOccurrences"] = "UNKNOWN";
                d["settledKeyPresent"] = "UNKNOWN";
            }
        }

        private static void FillCoreImpressions(Dictionary<string, string> d, Comp_MindExpansion core, int primaryId, int rescuerId)
        {
            if (core == null || CoreImpressionsField == null)
            {
                d["coreImpressionCount"] = "UNKNOWN";
                d["coreImpressions"] = "UNKNOWN";
                d["coreWitnessPrimary"] = "UNKNOWN";
                d["coreGuideRescuer"] = "UNKNOWN";
                d["coreWitnessIds"] = "UNKNOWN";
                return;
            }

            try
            {
                object raw = CoreImpressionsField.GetValue(core);
                List<MindExpansionSocialImpression> list = raw as List<MindExpansionSocialImpression>;
                if (raw != null && list == null)
                {
                    d["coreImpressionCount"] = "UNKNOWN";
                    d["coreImpressions"] = "UNKNOWN";
                    d["coreWitnessPrimary"] = "UNKNOWN";
                    d["coreGuideRescuer"] = "UNKNOWN";
                    d["coreWitnessIds"] = "UNKNOWN";
                    return;
                }

                int count = list != null ? list.Count : 0;
                List<string> parts = new List<string>();
                List<string> witnessIds = new List<string>();
                bool witnessPrimary = false;
                bool guideRescuer = false;
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        MindExpansionSocialImpression item = list[i];
                        if (item == null) continue;
                        parts.Add(item.OtherThingId.ToString(CultureInfo.InvariantCulture) + ":" + item.Role
                            + ":" + item.CreatedTick.ToString(CultureInfo.InvariantCulture)
                            + ":" + item.ExpiresTick.ToString(CultureInfo.InvariantCulture));
                        if (primaryId >= 0 && item.OtherThingId == primaryId && item.Role == MindExpansionSocialRole.Witness)
                            witnessPrimary = true;
                        if (item.Role == MindExpansionSocialRole.Witness)
                            witnessIds.Add(item.OtherThingId.ToString(CultureInfo.InvariantCulture));
                        if (rescuerId >= 0 && item.OtherThingId == rescuerId && item.Role == MindExpansionSocialRole.Guide)
                            guideRescuer = true;
                    }
                }

                d["coreImpressionCount"] = count.ToString(CultureInfo.InvariantCulture);
                d["coreImpressions"] = count == 0 ? "none" : string.Join(";", parts.ToArray());
                d["coreWitnessPrimary"] = primaryId >= 0 ? B(witnessPrimary) : "UNKNOWN";
                d["coreGuideRescuer"] = rescuerId >= 0 ? B(guideRescuer) : "UNKNOWN";
                d["coreWitnessIds"] = witnessIds.Count == 0 ? "none" : string.Join(",", witnessIds.ToArray());
            }
            catch
            {
                d["coreImpressionCount"] = "UNKNOWN";
                d["coreImpressions"] = "UNKNOWN";
                d["coreWitnessPrimary"] = "UNKNOWN";
                d["coreGuideRescuer"] = "UNKNOWN";
                d["coreWitnessIds"] = "UNKNOWN";
            }
        }

        private static void FillAsfrImpressions(Dictionary<string, string> d, Comp_AsfrSocialExperience social, int primaryId, int rescuerId)
        {
            try
            {
                IReadOnlyList<AsfrSocialImpression> list = social.Impressions;
                if (list == null)
                {
                    d["asfrImpressionCount"] = "UNKNOWN";
                    d["asfrImpressions"] = "UNKNOWN";
                    d["asfrPrimary"] = "UNKNOWN";
                    d["asfrRescuer"] = "UNKNOWN";
                    d["asfrRoleSignature"] = "UNKNOWN";
                    return;
                }

                List<string> parts = new List<string>();
                List<string> roleParts = new List<string>();
                bool primary = false;
                bool rescuer = false;
                for (int i = 0; i < list.Count; i++)
                {
                    AsfrSocialImpression item = list[i];
                    if (item == null) continue;
                    int otherId = item.otherPawn != null ? item.otherPawn.thingIDNumber : -1;
                    parts.Add(otherId.ToString(CultureInfo.InvariantCulture) + ":" + F(item.chitchatWeightFactor)
                        + ":" + item.lastEventTick.ToString(CultureInfo.InvariantCulture)
                        + ":" + item.expiresTick.ToString(CultureInfo.InvariantCulture)
                        + ":" + item.attitude + ":" + (item.reasonKey ?? string.Empty));
                    roleParts.Add(otherId.ToString(CultureInfo.InvariantCulture) + ":"
                        + ((int)item.role).ToString(CultureInfo.InvariantCulture) + ":"
                        + (item.reasonKey ?? string.Empty));
                    if (primaryId >= 0 && otherId == primaryId) primary = true;
                    if (rescuerId >= 0 && otherId == rescuerId) rescuer = true;
                }

                d["asfrImpressionCount"] = list.Count.ToString(CultureInfo.InvariantCulture);
                d["asfrImpressions"] = list.Count == 0 ? "none" : string.Join(";", parts.ToArray());
                d["asfrPrimary"] = primaryId >= 0 ? B(primary) : "UNKNOWN";
                d["asfrRescuer"] = rescuerId >= 0 ? B(rescuer) : "UNKNOWN";
                d["asfrRoleSignature"] = roleParts.Count == 0 ? "none" : string.Join(";", roleParts.ToArray());
            }
            catch
            {
                d["asfrImpressionCount"] = "UNKNOWN";
                d["asfrImpressions"] = "UNKNOWN";
                d["asfrPrimary"] = "UNKNOWN";
                d["asfrRescuer"] = "UNKNOWN";
                d["asfrRoleSignature"] = "UNKNOWN";
            }
        }

        private static void FillAsfrImpressionTicks(Dictionary<string, string> d, Comp_AsfrSocialExperience social)
        {
            try
            {
                IReadOnlyList<AsfrSocialImpression> list = social.Impressions;
                if (list == null)
                {
                    d["asfrImpressionTicks"] = "UNKNOWN";
                    return;
                }

                List<string> parts = new List<string>();
                for (int i = 0; i < list.Count; i++)
                {
                    AsfrSocialImpression item = list[i];
                    if (item == null) continue;
                    int otherId = item.otherPawn != null ? item.otherPawn.thingIDNumber : -1;
                    parts.Add(otherId.ToString(CultureInfo.InvariantCulture) + ":"
                        + item.lastEventTick.ToString(CultureInfo.InvariantCulture) + ":"
                        + item.expiresTick.ToString(CultureInfo.InvariantCulture));
                }

                d["asfrImpressionTicks"] = parts.Count == 0 ? "none" : string.Join(";", parts.ToArray());
            }
            catch
            {
                d["asfrImpressionTicks"] = "UNKNOWN";
            }
        }

        private static void FillMemories(Dictionary<string, string> d, Pawn s)
        {
            if (s == null || s.needs == null || s.needs.mood == null
                || s.needs.mood.thoughts == null || s.needs.mood.thoughts.memories == null
                || s.needs.mood.thoughts.memories.Memories == null)
            {
                d["memoryCount"] = "UNKNOWN";
                d["memoryNames"] = "UNKNOWN";
                return;
            }

            List<string> names = new List<string>();
            List<Thought_Memory> memories = s.needs.mood.thoughts.memories.Memories;
            for (int i = 0; i < memories.Count; i++)
            {
                Thought_Memory memory = memories[i];
                if (memory != null && memory.def != null && memory.def.defName != null
                    && MindExpansionDefNames.IsExperienceMemory(memory.def.defName))
                {
                    names.Add(memory.def.defName);
                }
            }

            d["memoryCount"] = names.Count.ToString(CultureInfo.InvariantCulture);
            d["memoryNames"] = names.Count == 0 ? "none" : string.Join(",", names.ToArray());
        }

        private static Dictionary<string, string> UnknownObs()
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < ObsKeys.Length; i++) d[ObsKeys[i]] = "UNKNOWN";
            return d;
        }

        // Keys that must not change between verification and save, or across a cold
        // read: every ObsKey except the explicitly non-persistent keys and the drug
        // counts (other cases consume/place antidotes). This is the same exclusion
        // set the generic reload1/reload2 full-key comparisons use.
        private static List<string> PersistentObsDriftKeys(
            Dictionary<string, string> before, Dictionary<string, string> after)
        {
            List<string> drift = new List<string>();
            if (before == null || after == null)
            {
                drift.Add("obsMissing");
                return drift;
            }

            for (int i = 0; i < ObsKeys.Length; i++)
            {
                string key = ObsKeys[i];
                if (NonPersistentObsKeys.Contains(key) || DrugObsKeys.Contains(key)) continue;
                if (Get(before, key) != Get(after, key)) drift.Add(key);
            }

            return drift;
        }

        // handoffError is SafeToken-encoded, so "waited=1500" arrives as "waited_1500".
        private static int ParseWaitedTicks(string handoffError)
        {
            if (string.IsNullOrEmpty(handoffError)) return -1;
            int start = handoffError.IndexOf(":waited_", StringComparison.Ordinal);
            if (start < 0) return -1;
            start += ":waited_".Length;
            int end = start;
            while (end < handoffError.Length && char.IsDigit(handoffError[end])) end++;
            int waited;
            return end > start
                && int.TryParse(handoffError.Substring(start, end - start),
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out waited)
                ? waited
                : -1;
        }

        private static bool ObsEqual(Dictionary<string, string> before, Dictionary<string, string> after, bool ignoreDrugs)
        {
            if (before == null || after == null) return false;
            for (int i = 0; i < ObsKeys.Length; i++)
            {
                string key = ObsKeys[i];
                if (ignoreDrugs && DrugObsKeys.Contains(key)) continue;
                string a = Get(before, key);
                string b = Get(after, key);
                if (a != b) return false;
            }

            return true;
        }

        private static string Get(Dictionary<string, string> d, string key)
        {
            if (d == null || key == null) return "UNKNOWN";
            string value;
            return d.TryGetValue(key, out value) && value != null ? value : "UNKNOWN";
        }

        private static bool IsTrue(Dictionary<string, string> d, string key)
        {
            return string.Equals(Get(d, key), "true", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsFalse(Dictionary<string, string> d, string key)
        {
            return string.Equals(Get(d, key), "false", StringComparison.OrdinalIgnoreCase);
        }

        private static int IntVal(Dictionary<string, string> d, string key)
        {
            int value;
            return int.TryParse(Get(d, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : int.MinValue;
        }

        private static int IntFromObs(Dictionary<string, string> d, string key)
        {
            return IntVal(d, key);
        }

        private static string DailyText(Dictionary<string, string> obs)
        {
            return obs == null ? "UNKNOWN" : obs["dailyDayStamp"];
        }

        private static string ObsToText(Dictionary<string, string> obs)
        {
            if (obs == null) return "obs=null";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < ObsKeys.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(ObsKeys[i]).Append('=').Append(SafeToken(Get(obs, ObsKeys[i])));
            }

            return sb.ToString();
        }

        private static string DefaultPath(string caseId)
        {
            if (caseId == "A1") return "real.JobDriver_TouchLivingStatue(anonymous)+real.JobDriver_UnsealStatue";
            if (caseId == "A2") return "real.JobDriver_AdmireSealedPawn(silent)+real.JobDriver_UnsealStatue";
            if (caseId == "A3") return "real.JobDriver_TouchLivingStatue(cancelled before completion)+real.JobDriver_UnsealStatue";
            if (caseId == "N2") return "real.JobDriver_TouchLivingStatue(anonymous, sealed ledger kept for cold read)";
            if (caseId == "F1") return "real.JobDriver_UnsealStatue(empty-ledger)";
            if (caseId == "F3") return "real.JobDriver_TouchLivingStatue+Unseal, then component.ReceiveStatuePendingExperience duplicate";
            if (caseId == "F4") return "real.JobDriver_TouchLivingStatue+Unseal(RecoveryGateHook=false)";
            if (caseId == "F8") return "real.JobDriver_TouchLivingStatue+Unseal(delayed-feedback-control)";
            if (caseId.StartsWith("F", StringComparison.Ordinal) && caseId.Length == 3 && caseId[2] >= 'A' && caseId[2] <= 'Z')
                return "real.JobDriver_TouchLivingStatue+Unseal(with-test-only-fault-" + caseId + ")";
            return "real.JobDriver_TouchLivingStatue+Unseal";
        }

        private static string DefaultInjectionPoint(string caseId)
        {
            switch (caseId)
            {
                case "F4": return "RecoveryGateHook";
                case "F5A": return "SnapshotPendingExperience";
                case "F5B": return "AdvanceStatuePendingHandoff";
                case "F6A": return "SelectMemoryDefName";
                case "F6B": return "ProcessExperienceFollowUpEntry";
                case "F7A": return "EvaluateHandoffImpressionReaction";
                case "F7B": return "UpsertImpression";
                case "F8": return "ShowPendingStatueFeedback";
                default: return "none";
            }
        }

        private static string EvidenceClass(string caseId)
        {
            if (caseId == "A1" || caseId == "A2" || caseId == "A3" || caseId == "N2") return "real-job";
            if (caseId == "F3") return "real-job+component-duplicate";
            if (caseId == "F4") return "real-job+existing-gate-hook";
            if (caseId == "F8") return "delay-control-real-job+test-hold";
            if (caseId == "F1") return "real-job-empty-ledger";
            if (caseId.Length == 3 && caseId[2] >= 'A' && caseId[2] <= 'Z') return "real-job+test-only-harmony-fault";
            return "real-job";
        }

        // ==================== FAULT CALLBACKS ====================

        internal static void OnFaultHit(string caseId, string point, string exceptionType)
        {
            CaseContext ctx = current;
            if (ctx == null || !string.Equals(ctx.Case, caseId, StringComparison.Ordinal))
            {
                Log.Warning(Prefix + "B12_FAULT_IGNORED case=" + caseId + " point=" + point
                    + " currentCase=" + (ctx != null ? ctx.Case : "none"));
                return;
            }

            ctx.InjectionPoint = point;
            ctx.HitExceptionType = exceptionType ?? "none";
            // Preserve the FIRST hit snapshot: later hits (F5C's second forced-false
            // Confirm) must not overwrite the state the assertions judge. If the first
            // Observe throws, HitObs stays null and the case fails on that evidence
            // instead of being rescued by a later snapshot.
            bool firstHit = !ctx.HitSnapshotAttempted;
            if (firstHit)
            {
                ctx.HitSnapshotAttempted = true;
                try
                {
                    ctx.HitObs = Observe(ctx);
                }
                catch (Exception ex)
                {
                    ctx.HitRecordingError = ex.GetType().Name + "_" + SafeToken(ex.Message);
                }
            }

            SyncHitCount(ctx);
            Info("B12_HIT case=" + caseId + " point=" + point + " exceptionType=" + ctx.HitExceptionType
                + " hitCount=" + ctx.FaultHitCount
                + " firstHitSnapshot=" + B(firstHit)
                + " subject=" + ctx.SubjectId + " uid=" + ctx.Uid
                + " " + (ctx.HitObs != null ? ObsToText(ctx.HitObs) : "hitObs=UNKNOWN"));
        }

        internal static void OnFaultSnapshotFailure(string caseId, Exception exception)
        {
            CaseContext ctx = current;
            if (ctx == null || !string.Equals(ctx.Case, caseId, StringComparison.Ordinal)) return;
            ctx.HitRecordingError = exception != null
                ? exception.GetType().Name + "_" + SafeToken(exception.Message) : "unknown";
        }

        internal static void OnF8SuppressionHit(Pawn owner)
        {
            CaseContext ctx = current;
            if (ctx != null && string.Equals(ctx.Case, "F8", StringComparison.Ordinal))
            {
                ctx.F8SuppressHits = AsfrB11Faults.F8Hits;
            }
        }

        // ==================== REFLECTION AND SMALL HELPERS ====================

        private static string ReflectionInt(object target, FieldInfo field)
        {
            if (target == null || field == null) return "UNKNOWN";
            try
            {
                object value = field.GetValue(target);
                return value == null ? "UNKNOWN" : Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return "UNKNOWN";
            }
        }

        private static string ReflectionFloat(object target, FieldInfo field)
        {
            if (target == null || field == null) return "UNKNOWN";
            try
            {
                object value = field.GetValue(target);
                if (value == null) return "UNKNOWN";
                return F(Convert.ToSingle(value, CultureInfo.InvariantCulture));
            }
            catch
            {
                return "UNKNOWN";
            }
        }

        private static string ReflectionString(object target, FieldInfo field)
        {
            if (target == null || field == null) return "UNKNOWN";
            try
            {
                object value = field.GetValue(target);
                if (value == null) return "UNKNOWN";
                string text = Convert.ToString(value, CultureInfo.InvariantCulture);
                return string.IsNullOrEmpty(text) ? "none" : SafeToken(text);
            }
            catch
            {
                return "UNKNOWN";
            }
        }

        private static string[] ReadOrderFromMarker(Dictionary<string, string> marker)
        {
            string raw = MarkerGet(marker, "caseOrder", string.Empty);
            if (!string.IsNullOrEmpty(raw))
            {
                string[] parsed = raw.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                // Pin the expected case set: a truncated marker must not shrink the gate.
                return parsed.Length == CaseOrder.Length ? parsed : CaseOrder;
            }

            return CaseOrder;
        }

        private static Dictionary<string, string> ReadMarkerFile()
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                if (!File.Exists(MarkerPath)) return d;
                string[] lines = File.ReadAllLines(MarkerPath);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line)) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    d[line.Substring(0, eq)] = line.Substring(eq + 1);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ReloadPrefix + "marker read failed: " + ex.Message);
            }

            return d;
        }

        private static string MarkerGet(Dictionary<string, string> marker, string key, string fallback)
        {
            string value;
            return marker != null && marker.TryGetValue(key, out value) && value != null ? value : fallback;
        }

        private static int MarkerInt(Dictionary<string, string> marker, string key, int fallback)
        {
            int value;
            return int.TryParse(MarkerGet(marker, key, string.Empty), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                ? value : fallback;
        }

        private static string SafeMarkerValue(string value)
        {
            if (value == null) return "UNKNOWN";
            return value.Replace("\r", " ").Replace("\n", " ");
        }

        private static string SafeToken(string value)
        {
            if (value == null) return "UNKNOWN";
            StringBuilder sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                sb.Append(char.IsWhiteSpace(c) || c == '=' ? '_' : c);
            }

            string s = sb.ToString();
            return s.Length > 800 ? s.Substring(0, 800) : s;
        }

        private static string IdText(int id)
        {
            return id >= 0 ? id.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
        }

        private static string CellText(IntVec3 cell)
        {
            return cell.x + "," + cell.y + "," + cell.z;
        }

        private static string B(bool value)
        {
            return value ? "true" : "false";
        }

        private static string F(float value)
        {
            return value.ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static int Now()
        {
            try
            {
                return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            }
            catch
            {
                return 0;
            }
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        private static void InfoReload(string message)
        {
            Log.Message(ReloadPrefix + message);
        }

        // ==================== MAP / PAWN HELPERS ====================

        private static int CountIdentityCopies(int id)
        {
            if (map == null) return 0;
            int copies = 0;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p != null && p.thingIDNumber == id) copies++;
            }

            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(map);
            if (statues != null)
            {
                for (int i = 0; i < statues.Count; i++)
                {
                    Thing_AsfrLivingStatue s = statues[i];
                    if (s != null && s.InnerPawn != null && s.InnerPawn.thingIDNumber == id) copies++;
                }
            }

            return copies;
        }

        private static string ContainerText(Pawn p)
        {
            if (p.Spawned) return "map";
            Thing_AsfrLivingStatue statue = p.ParentHolder as Thing_AsfrLivingStatue;
            if (statue != null) return "statue:" + statue.StatueUid;
            if (p.ParentHolder != null) return "holder:" + p.ParentHolder.GetType().Name;
            return "none";
        }

        private static Thing_AsfrLivingStatue FindStatueByUid(Map m, ThingDef statueDef, string uid)
        {
            if (m == null || string.IsNullOrEmpty(uid)) return null;
            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(m);
            if (statues != null)
            {
                for (int i = 0; i < statues.Count; i++)
                {
                    Thing_AsfrLivingStatue s = statues[i];
                    if (s != null && !s.Destroyed && s.Spawned && string.Equals(s.StatueUid, uid, StringComparison.Ordinal))
                        return s;
                }
            }

            return null;
        }

        private static Building_AsfrDisplayStand FindStandById(Map m, ThingDef standDef, int standId)
        {
            if (m == null || standId < 0) return null;
            IReadOnlyList<Building_AsfrDisplayStand> stands = Building_AsfrDisplayStand.GetStandsOnMap(m);
            if (stands != null)
            {
                for (int i = 0; i < stands.Count; i++)
                {
                    Building_AsfrDisplayStand s = stands[i];
                    if (s != null && s.thingIDNumber == standId) return s;
                }
            }

            return null;
        }

        private static Pawn FindSpawnedPawn(Map m, int id)
        {
            if (m == null || id < 0) return null;
            foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
            {
                if (p != null && p.thingIDNumber == id) return p;
            }

            return null;
        }

        private static Pawn SpawnAdultAt(IntVec3 cell)
        {
            if (map == null || !cell.IsValid || !cell.InBounds(map) || !cell.Standable(map)) return null;
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                fixedBiologicalAge: 28f,
                allowAddictions: false,
                allowDead: false,
                allowDowned: false));
            if (p == null) return null;
            GenSpawn.Spawn(p, cell, map);
            StopPawnJob(p);
            return p;
        }

        private static FloatMenuOption FindTouchOption(Thing_AsfrLivingStatue target, Pawn user)
        {
            string expected = MindExpansionText.T("MEASFR_Float_TouchStatue", target.LabelShort);
            List<FloatMenuOption> options = target.GetFloatMenuOptions(user).ToList();
            for (int i = 0; i < options.Count; i++)
            {
                FloatMenuOption option = options[i];
                if (option != null && option.action != null && !string.IsNullOrEmpty(option.Label)
                    && (option.Label == expected || option.Label.Contains(expected)))
                {
                    return option;
                }
            }

            return null;
        }

        private static void PlacePawn(Pawn p, IntVec3 desired)
        {
            if (p == null || p.Map != map) return;
            IntVec3 cell = desired;
            Pawn occupant = cell.InBounds(map) ? cell.GetFirstThing<Pawn>(map) : null;
            if (!cell.InBounds(map) || !cell.Standable(map) || (occupant != null && occupant != p))
            {
                cell = CellFinder.StandableCellNear(desired, map, 6f);
            }

            if (cell.IsValid && cell.InBounds(map) && cell.Standable(map))
            {
                p.Position = cell;
            }

            if (p.pather != null) p.pather.StopDead();
        }

        private static void StopPawnJob(Pawn p)
        {
            if (p == null) return;
            if (p.jobs != null && p.CurJob != null) p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            if (p.pather != null) p.pather.StopDead();
        }

        private static void DisableAllWork(Pawn p)
        {
            if (p == null || p.workSettings == null) return;
            p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
            foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
            {
                if (wt != null && wt.visible) p.workSettings.SetPriority(wt, 0);
            }
        }

        private static void RemoveBadHediffs(Pawn p)
        {
            if (p == null || p.health == null || p.health.hediffSet == null) return;
            foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
            {
                if (h != null && h.def != null && h.def.isBad) p.health.RemoveHediff(h);
            }
        }

        private static void PrepareNeeds(Pawn p)
        {
            if (p == null || p.needs == null) return;
            if (p.needs.food != null) p.needs.food.CurLevel = 1f;
            if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
            if (p.needs.joy != null) p.needs.joy.CurLevel = 1f;
            if (p.needs.mood != null) p.needs.mood.CurLevel = 1f;
        }

        private static void ClearExperienceMemories(Pawn p)
        {
            if (p == null || p.needs == null || p.needs.mood == null
                || p.needs.mood.thoughts == null || p.needs.mood.thoughts.memories == null) return;
            MemoryThoughtHandler memories = p.needs.mood.thoughts.memories;
            if (memories.Memories == null) return;
            foreach (Thought_Memory m in memories.Memories.ToList())
            {
                if (m != null && m.def != null && m.def.defName != null
                    && MindExpansionDefNames.IsExperienceMemory(m.def.defName))
                {
                    memories.RemoveMemory(m);
                }
            }
        }

        private static void SetAxes(Pawn p, float shame, float corruption, float brainwashing)
        {
            MindExpansionApi.SetAxis(p, MindExpansionAxis.Shame, shame);
            MindExpansionApi.SetAxis(p, MindExpansionAxis.Corruption, corruption);
            MindExpansionApi.SetAxis(p, MindExpansionAxis.Brainwashing, brainwashing);
        }

        private static float GetAxisValue(Pawn p, MindExpansionAxis axis)
        {
            return MindExpansionApi.GetAxis(p, axis);
        }

        private static string AxesText(Pawn p)
        {
            if (p == null) return "UNKNOWN";
            return F(GetAxisValue(p, MindExpansionAxis.Shame)) + "/"
                + F(GetAxisValue(p, MindExpansionAxis.Corruption)) + "/"
                + F(GetAxisValue(p, MindExpansionAxis.Brainwashing));
        }

        private static DrugCounts CountAntidotes()
        {
            DrugCounts counts = new DrugCounts();
            if (map == null || map.listerThings == null) return counts;
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.AntidoteItemDefName);
            if (def == null) return counts;
            counts.Known = true;
            List<Thing> ground = map.listerThings.ThingsOfDef(def);
            for (int i = 0; i < ground.Count; i++)
            {
                Thing t = ground[i];
                if (t != null && !t.Destroyed) counts.Ground += t.stackCount;
            }

            IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p != null && p.carryTracker != null && p.carryTracker.CarriedThing != null
                    && p.carryTracker.CarriedThing.def == def)
                {
                    counts.Carried += p.carryTracker.CarriedThing.stackCount;
                }
            }

            counts.Total = counts.Ground + counts.Carried;
            return counts;
        }

        private struct DrugCounts
        {
            public bool Known;
            public int Ground;
            public int Carried;
            public int Total;
        }
    }
}
