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
    /// M3.3 B1-0 unseal fault verification tool and its read-only cold-read counterpart.
    /// Live:  -quicktest -me-asfr-smoke -me-asfr-b10
    /// Reload: -me-asfr-smoke -me-asfr-b10-reload
    /// The live runner executes real seal -> touch -> unseal jobs, uses only a small set of
    /// target-gated test Harmony prefixes (never installed by M33 or old Smoke), saves the
    /// dedicated M33_B10 sandbox save and logs one B10_CASE terminal line per case. The
    /// reload runner only reads that save/marker; it never arms an injection or settles.
    /// </summary>
    public static class AsfrB10Runner
    {
        public const string Prefix = "[ASFR-B10] ";
        public const string ReloadPrefix = "[ASFR-B10Reload] ";
        public const string SaveName = "M33_B10";
        public const string MarkerFileName = "M33_B10.marker";

        private const float TimeoutSeconds = 600f;
        // Cold read only waits 120 ticks then verifies; its in-game timeout must fire
        // (emitting every B10_CASE terminal) before the QA script's 300s stage kill.
        private const float ReloadTimeoutSeconds = 240f;
        private const int HeartbeatTickInterval = 1000;
        private const float HeartbeatRealSeconds = 30f;
        private const int MaterializeTimeoutTicks = 3000;
        private const int TouchTimeoutTicks = 6000;
        private const int UnsealTimeoutTicks = 14000;
        private const int F8TimeoutTicks = 3000;
        private const int F8StableTicks = 60;
        private const int ColdReadWaitTicks = 120;

        // Execution order follows the work order priority: real baselines first.
        private static readonly string[] CaseOrder =
        {
            "F2", "F4", "F5", "F7", "F1", "F3", "F6", "F8"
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
            "asfrImpressionCount",
            "asfrImpressions",
            "asfrPrimary",
            "asfrRescuer",
            "pendingFeedback",
            "feedbackPendingCount",
            "feedbackPendingUid",
            "feedbackShown",
            "feedbackLastTick",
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

        // Core/ASFR fields are read ONLY through reflection; production access modifiers stay
        // untouched. Null reflection field => "UNKNOWN", never a synthetic zero.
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
        private static int lastHeartbeatTick;
        private static int lastHeartbeatLogTick;
        private static float lastHeartbeatReal;

        private static Phase phase;
        private static Map map;
        private static IntVec3 origin;
        private static int currentIndex;
        private static int stepStart;
        private static CaseContext current;
        private static int fixtureSerial;

        private static readonly HashSet<IntVec3> reservedCells = new HashSet<IntVec3>();
        private static readonly Dictionary<string, CaseRecord> records =
            new Dictionary<string, CaseRecord>(StringComparer.Ordinal);
        private static readonly Dictionary<string, CaseContext> contexts =
            new Dictionary<string, CaseContext>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> liveStatusCounts =
            new Dictionary<string, int>(StringComparer.Ordinal);

        private static readonly HashSet<string> reloadEmitted =
            new HashSet<string>(StringComparer.Ordinal);
        private static int reloadConfirmed;
        private static int reloadMismatch;
        private static int reloadPartial;
        private static int reloadNotTested;
        private static int reloadTimeout;
        private static readonly Dictionary<string, string> reloadStatuses =
            new Dictionary<string, string>(StringComparer.Ordinal);

        private enum Phase
        {
            Setup,
            NextCase,
            WaitMaterialized,
            TouchWait,
            UnsealWait,
            Verify,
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
            public string InjectionPoint = "UNKNOWN";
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
            public Dictionary<string, string> Extra =
                new Dictionary<string, string>(StringComparer.Ordinal);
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
            public Dictionary<string, string> SuppressedObs;
            public Dictionary<string, string> SaveObs;

            public int PendingTotalBefore;
            public int PendingBucketsBefore;
            public int PendingPublicBefore;
            public int PendingPrimaryBefore = -1;
            public float PendingIntensityBefore;
            public int DrugTotalBefore;
            public int DrugGroundBefore;
            public int DrugCarriedBefore;

            public int TouchPendingTotal;
            public int TouchPendingBuckets;
            public int TouchPendingPublic;
            public int TouchPendingPrimary = -1;
            public float TouchPendingIntensity;

            public bool AnestheticApplied;
            public Func<Pawn, bool> PreviousRecoveryGate;
            public Func<Pawn, bool> InstalledRecoveryGate;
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
            public int F8FirstHitTick = -1;
            public int F8ShownTick = -1;
            public F8Stage F8Stage;

            public bool SawUnsealJob;
            public int UnsealStartTick;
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
            // Uses the existing main-menu auto-load branch and the dedicated B10 marker.
        }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                return SmokeRunner.Enabled
                    && SmokeRunner.B10ReloadEnabled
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
            reservedCells.Clear();
            records.Clear();
            contexts.Clear();
            liveStatusCounts.Clear();
            reloadEmitted.Clear();
            reloadConfirmed = 0;
            reloadMismatch = 0;
            reloadPartial = 0;
            reloadNotTested = 0;
            reloadTimeout = 0;
            reloadStatuses.Clear();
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

            ClearStaleColdReadArtifacts();
            AsfrB10Faults.Install();
            Info("B10 begin save=" + SavePath + " marker=" + MarkerPath
                + " liveOnlyInjection=true coldReadInjection=false"
                + " F5=" + (AsfrB10Faults.F5Available ? "available" : "notTested:" + AsfrB10Faults.F5Unavailable)
                + " F6=" + (AsfrB10Faults.F6Available
                    ? "available:" + AsfrB10Faults.F6InjectionPoint
                    : "notTested:" + AsfrB10Faults.F6Unavailable)
                + " F7=" + (AsfrB10Faults.F7Available ? "available" : "notTested:" + AsfrB10Faults.F7Unavailable)
                + " F8=" + (AsfrB10Faults.F8Available ? "available" : "notTested:" + AsfrB10Faults.F8Unavailable));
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
                    case Phase.UnsealWait: StepUnsealWait(); break;
                    case Phase.Verify: StepVerify(); break;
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
                    Log.Error(Prefix + "B10_FIXTURE outerException in phase=" + phase
                        + " " + ex.GetType().Name + ": " + ex.Message);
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
            reloadConfirmed = 0;
            reloadMismatch = 0;
            reloadPartial = 0;
            reloadNotTested = 0;
            reloadTimeout = 0;
            reloadEmitted.Clear();
            reloadStatuses.Clear();
            ResetHeartbeat();
            InfoReload("loaded isolated M3.3 B10 save; waiting " + ColdReadWaitTicks
                + " ticks; readOnly=true injectionArmed=false");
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

            if (Now() - reloadStartTick < ColdReadWaitTicks)
            {
                return;
            }

            try
            {
                VerifyColdReload();
            }
            catch (Exception ex)
            {
                Log.Error(ReloadPrefix + "FAIL cold read threw " + ex.GetType().Name + ": " + ex.Message);
                string[] order = ReadCaseOrderOrDefault();
                for (int i = 0; i < order.Length; i++)
                {
                    if (!reloadEmitted.Contains(order[i]))
                    {
                        EmitReloadMinimal(order[i], "RELOAD_MISMATCH",
                            "coldReadException_" + ex.GetType().Name);
                    }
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
            lastHeartbeatLogTick = lastHeartbeatTick;
            lastHeartbeatReal = Time.realtimeSinceStartup;
        }

        private static void HeartbeatIfDue(bool reload)
        {
            int now = Now();
            if (now - lastHeartbeatTick < HeartbeatTickInterval
                && !(Time.realtimeSinceStartup - lastHeartbeatReal >= HeartbeatRealSeconds
                    && now > lastHeartbeatLogTick))
            {
                return;
            }

            lastHeartbeatTick = now;
            lastHeartbeatLogTick = now;
            lastHeartbeatReal = Time.realtimeSinceStartup;
            string line = "B10_HEARTBEAT phase=" + phase
                + " case=" + (reload ? "coldRead" : (current != null ? current.Case : "none"))
                + " tick=" + now
                + " saved=" + (reload ? "false" : (records.Count > 0 ? "pending" : "pending"));
            if (reload)
            {
                InfoReload(line);
            }
            else
            {
                Info(line);
            }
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
            // Prefer an outdoor stand site. Building_AsfrDisplayStand samples nearby idle
            // observers in enclosed rooms every 60 ticks and adds PublicDisplay pending after
            // three samples; that would mutate F4's preserved ledger during the long suite.
            // A psychologically outdoor/roomless site returns before sampling in product Tick,
            // so every case can keep an untouched display-binding fixture.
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

            Info("B10_SETUP map=" + map.uniqueID + " origin=" + CellText(origin)
                + " caseOrder=" + string.Join(",", CaseOrder)
                + " harmonyOwner=xp.mindexpansion.asfr.b10.live");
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
            AsfrB10Faults.DisarmAll();
            string unavailable = UnavailableReason(caseId);
            if (!string.IsNullOrEmpty(unavailable))
            {
                Info("B10_NOT_TESTED case=" + caseId + " reason=" + SafeToken(unavailable));
                CommitCase(caseId, "NOT_TESTED", "injectionPointUnavailable:" + SafeToken(unavailable), null);
                AdvanceAfterCommit();
                return;
            }

            CaseContext ctx;
            string error;
            if (!TryCreateCase(caseId, out ctx, out error))
            {
                Log.Warning(Prefix + "B10_NOT_EXERCISED case=" + caseId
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
            if (caseId == "F4" && RecoveryGateProperty == null)
            {
                return "RecoveryGateHookPropertyMissing";
            }

            if (caseId == "F5") return AsfrB10Faults.F5Available ? null : AsfrB10Faults.F5Unavailable;
            if (caseId == "F6") return AsfrB10Faults.F6Available ? null : AsfrB10Faults.F6Unavailable;
            if (caseId == "F7") return AsfrB10Faults.F7Available ? null : AsfrB10Faults.F7Unavailable;
            if (caseId == "F8") return AsfrB10Faults.F8Available ? null : AsfrB10Faults.F8Unavailable;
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
                        if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != radius)
                        {
                            continue;
                        }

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
                                    if (Math.Max(Math.Abs(ox), Math.Abs(oz)) != r)
                                    {
                                        continue;
                                    }

                                    IntVec3 neighbor = new IntVec3(
                                        candidate.x + ox,
                                        candidate.y,
                                        candidate.z + oz);
                                    if (neighbor == candidate
                                        || reservedCells.Contains(neighbor)
                                        || !IsVacantCell(neighbor))
                                    {
                                        continue;
                                    }

                                    found.Add(neighbor);
                                }
                            }
                        }

                        if (found.Count < 4)
                        {
                            continue;
                        }

                        site = candidate;
                        neighbors = found.Take(4).ToArray();
                        reservedCells.Add(site);
                        for (int i = 0; i < neighbors.Length; i++)
                        {
                            reservedCells.Add(neighbors[i]);
                        }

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
                if (t == null || t.def == null)
                {
                    continue;
                }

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

        private static void StepWaitMaterialized()
        {
            if (Now() - stepStart < 6)
            {
                return;
            }

            CaseContext ctx = current;
            if (ctx == null)
            {
                return;
            }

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
            // Apply materializes the statue at the pawn's old open cell; the display fixture
            // is at the reserved site. Mount first, then bind so HasDisplayedStatue's
            // Position == Position invariant holds (same fixture shape as M3.2).
            statue.Position = ctx.Stand.Position;
            ctx.Stand.BindDisplayedStatue(statue, "B10Fixture");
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
            Info("B10_FIXTURE case=" + ctx.Case
                + " serial=" + fixtureSerial
                + " subject=" + ctx.SubjectId
                + " actor=" + ctx.ActorId
                + " rescuer=" + ctx.RescuerId
                + " uid=" + ctx.Uid
                + " standId=" + ctx.StandId
                + " site=" + CellText(ctx.Stand.Position)
                + " construction=real-AsfrApi.Apply+test-stand-binding"
                + " axesBaseline=25.000/0.000/0.000");

            if (ctx.Case == "F1")
            {
                StartUnseal();
                return;
            }

            StartTouch();
        }

        private static void StartTouch()
        {
            CaseContext ctx = current;
            if (ctx == null || ctx.Statue == null)
            {
                return;
            }

            StopPawnJob(ctx.Actor);
            StopPawnJob(ctx.Rescuer);
            PlacePawn(ctx.Actor, ctx.ActorCell);
            PlacePawn(ctx.Rescuer, ctx.RescuerCell);
            FloatMenuOption option = FindTouchOption(ctx.Statue, ctx.Actor);
            if (option == null || option.action == null)
            {
                AbortCurrent("touchMenuOptionMissing", false);
                return;
            }

            option.action();
            if (ctx.Actor.CurJobDef == null
                || ctx.Actor.CurJobDef.defName != AsfrSolidificationRules.TouchStatueJobDefName)
            {
                AbortCurrent("touchMenuDidNotCreateJob", false);
                return;
            }

            stepStart = Now();
            phase = Phase.TouchWait;
        }

        private static void StepTouchWait()
        {
            CaseContext ctx = current;
            if (ctx == null)
            {
                return;
            }

            bool running = ctx.Actor.CurJobDef != null
                && ctx.Actor.CurJobDef.defName == AsfrSolidificationRules.TouchStatueJobDefName;
            if (running)
            {
                if (Now() - stepStart > TouchTimeoutTicks)
                {
                    AbortCurrent("touchJobTimeout", true);
                }

                return;
            }

            AsfrStatuePendingExperienceSummary pending = ctx.Statue.PendingExperience;
            AsfrStatuePendingActorBucket primary = pending.GetPrimaryActorBucket();
            ctx.TouchPendingTotal = pending.TotalCount;
            ctx.TouchPendingBuckets = pending.buckets.Count;
            ctx.TouchPendingPublic = pending.publicCount;
            ctx.TouchPendingIntensity = pending.TotalIntensity;
            ctx.TouchPendingPrimary = primary != null ? primary.actorThingId : -1;
            bool exactlyOne = pending.TotalCount == 1
                && pending.buckets.Count == 1
                && primary != null
                && primary.actorThingId == ctx.ActorId
                && primary.kind == AsfrStatueInteractionKind.Touch
                && primary.count == 1;
            if (!exactlyOne)
            {
                AbortCurrent("touchPendingMismatch_total" + pending.TotalCount
                    + "_buckets" + pending.buckets.Count
                    + "_primary" + ctx.TouchPendingPrimary, false);
                return;
            }

            Info("B10_INPUT case=" + ctx.Case
                + " path=real.JobDriver_TouchLivingStatue"
                + " subject=" + ctx.SubjectId
                + " primaryActor=" + ctx.ActorId
                + " pendingTotal=" + pending.TotalCount
                + " pendingBuckets=" + pending.buckets.Count
                + " pendingIntensity=" + F(pending.TotalIntensity)
                + " publicCount=" + pending.publicCount
                + " primaryKind=" + primary.kind
                + " primaryCount=" + primary.count
                + " effectiveInput=true");
            StartUnseal();
        }

        private static void StartUnseal()
        {
            CaseContext ctx = current;
            if (ctx == null)
            {
                return;
            }

            try
            {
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
                ctx.DrugGroundBefore = before.Ground;
                ctx.DrugCarriedBefore = before.Carried;
                ctx.BeforeObs = Observe(ctx);
                ctx.PendingSnapshot = ctx.Statue.PendingExperience.Clone();
                AsfrStatuePendingExperienceSummary pending = ctx.Statue.PendingExperience;
                AsfrStatuePendingActorBucket primary = pending.GetPrimaryActorBucket();
                ctx.PendingTotalBefore = pending.TotalCount;
                ctx.PendingBucketsBefore = pending.buckets.Count;
                ctx.PendingPublicBefore = pending.publicCount;
                ctx.PendingIntensityBefore = pending.TotalIntensity;
                ctx.PendingPrimaryBefore = primary != null ? primary.actorThingId : -1;
                ctx.FeedbackShownBefore = IntFromObs(ctx.BeforeObs, "feedbackShown");

                Info("B10_BEFORE case=" + ctx.Case
                    + " subject=" + ctx.SubjectId + " actor=" + ctx.ActorId + " rescuer=" + ctx.RescuerId
                    + " uid=" + ctx.Uid
                    + " " + ObsToText(ctx.BeforeObs));

                if (NeedsFeedbackHold(ctx.Case))
                {
                    HediffDef anesthetic = DefDatabase<HediffDef>.GetNamedSilentFail("Anesthetic");
                    if (anesthetic != null
                        && ctx.Subject.health != null
                        && ctx.Subject.health.hediffSet != null
                        && !ctx.Subject.health.hediffSet.HasHediff(anesthetic, false))
                    {
                        ctx.Subject.health.AddHediff(anesthetic, null);
                        ctx.AnestheticApplied = true;
                    }
                }

                if (ctx.Case == "F4")
                {
                    InstallRecoveryGate(ctx);
                }
                else if (ctx.Case == "F5")
                {
                    AsfrB10Faults.ArmF5(ctx.SubjectId, ctx.Uid);
                }
                else if (ctx.Case == "F6")
                {
                    ctx.InjectionPoint = AsfrB10Faults.F6InjectionPoint;
                    string source = "asfr.statue|" + ctx.Uid;
                    string dedupe = source + "|" + ctx.SubjectId;
                    AsfrB10Faults.ArmF6(ctx.Core, ctx.SubjectId, ctx.Uid, source, dedupe);
                }
                else if (ctx.Case == "F7")
                {
                    AsfrB10Faults.ArmF7(ctx.SubjectId, ctx.ActorId);
                }
                else if (ctx.Case == "F8")
                {
                    AsfrB10Faults.ArmF8(ctx.Social, ctx.SubjectId);
                }

                Info("B10_ARM case=" + ctx.Case
                    + " injectionPoint=" + ctx.InjectionPoint
                    + " subject=" + ctx.SubjectId
                    + " actor=" + ctx.ActorId
                    + " uid=" + ctx.Uid
                    + " feedbackHold=" + B(ctx.AnestheticApplied)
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

        private static bool NeedsFeedbackHold(string caseId)
        {
            return caseId == "F2" || caseId == "F3" || caseId == "F5"
                || caseId == "F6" || caseId == "F7";
        }

        private static void InstallRecoveryGate(CaseContext ctx)
        {
            if (RecoveryGateProperty == null)
            {
                return;
            }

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
            ctx.InstalledRecoveryGate = gate;
            RecoveryGateProperty.SetValue(null, gate);
            ctx.RecoveryGateInstalled = true;
        }

        private static void ResetRecoveryGate(CaseContext ctx)
        {
            if (ctx == null || !ctx.RecoveryGateInstalled || RecoveryGateProperty == null)
            {
                return;
            }

            try
            {
                RecoveryGateProperty.SetValue(null, ctx.PreviousRecoveryGate);
            }
            catch
            {
            }

            ctx.RecoveryGateInstalled = false;
            ctx.InstalledRecoveryGate = null;
        }

        private static void StepUnsealWait()
        {
            CaseContext ctx = current;
            if (ctx == null)
            {
                return;
            }

            bool onUnseal = ctx.Rescuer.CurJobDef != null
                && ctx.Rescuer.CurJobDef.defName == AsfrSolidificationRules.UnsealStatueJobDefName;
            if (onUnseal)
            {
                ctx.SawUnsealJob = true;
            }

            int elapsed = Now() - ctx.UnsealStartTick;
            if (ctx.Case == "F4")
            {
                if (onUnseal || (!ctx.SawUnsealJob && elapsed < 120))
                {
                    if (elapsed > UnsealTimeoutTicks)
                    {
                        AbortCurrent("recoveryDeniedJobTimeout", true);
                    }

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
                    if (elapsed > UnsealTimeoutTicks)
                    {
                        AbortCurrent("unsealJobTimeout", true);
                    }

                    return;
                }

                // Job ended without destroying the shell: let Verify record the product
                // observation instead of fabricating a timeout.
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
                AsfrB10Faults.DisarmAll();
            }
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

        // ==================== LIVE: VERIFY AND TERMINAL RECORDS ====================

        private static void StepVerify()
        {
            CaseContext ctx = current;
            if (ctx == null)
            {
                return;
            }

            if (ctx.Case == "F8")
            {
                StepVerifyF8(ctx);
                return;
            }

            EndInjectionWindows(ctx, false);
            SyncHitCount(ctx);
            try
            {
                Dictionary<string, string> observed = Observe(ctx);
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
                    observed = afterDuplicate;
                    Info("B10_DUPLICATE case=F3 path=component.ReceiveStatuePendingExperience"
                        + " callCount=1 returnValue=" + B(ctx.DuplicateReturned)
                        + " sameKey=" + (ctx.Uid + "|" + ctx.SubjectId)
                        + " unchanged=" + B(ctx.DuplicateUnchanged)
                        + " exception=" + ctx.DuplicateException
                        + " note=component-evidence-not-abnormal-replay");
                }

                ctx.AfterObs = observed;
            }
            catch (Exception ex)
            {
                AbortCurrent("observeException_" + ex.GetType().Name, false);
                return;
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
                ctx.F8SuppressHits = AsfrB10Faults.F8HitCount;
                if (ctx.F8SuppressHits > 0)
                {
                    ctx.SuppressedObs = ctx.AfterObs;
                    if (ctx.F8FirstHitTick < 0) ctx.F8FirstHitTick = Now();
                    AsfrB10Faults.ReleaseF8Hold();
                    ctx.F8Stage = F8Stage.AwaitingDisplay;
                    stepStart = Now();
                    Info("B10_F8_CONTROL case=F8 stage=suppressed pending="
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
                if (AsfrB10Faults.F8HitCount > 0)
                {
                    ctx.F8SuppressHits = AsfrB10Faults.F8HitCount;
                    ctx.SuppressedObs = Observe(ctx);
                    if (ctx.F8FirstHitTick < 0) ctx.F8FirstHitTick = Now();
                    AsfrB10Faults.ReleaseF8Hold();
                    ctx.F8Stage = F8Stage.AwaitingDisplay;
                    stepStart = Now();
                    Info("B10_F8_CONTROL case=F8 stage=suppressed pending="
                        + Get(ctx.SuppressedObs, "pendingFeedback")
                        + " shown=" + Get(ctx.SuppressedObs, "feedbackShown")
                        + " suppressionHits=" + ctx.F8SuppressHits
                        + " exceptionEvidence=false");
                    return;
                }

                if (Now() - stepStart > F8TimeoutTicks)
                {
                    AsfrB10Faults.DisarmAll();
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
                    Info("B10_F8_CONTROL case=F8 stage=released shown="
                        + ctx.Social.StatueFeedbackShownCount
                        + " pending=" + B(ctx.Social.PendingStatueFeedback)
                        + " shownTick=" + ctx.F8ShownTick
                        + " suppressionHits=" + ctx.F8SuppressHits);
                    return;
                }

                if (Now() - stepStart > F8TimeoutTicks)
                {
                    AsfrB10Faults.DisarmAll();
                    ctx.AfterObs = Observe(ctx);
                    CommitCurrent("DELAY_CONTROL_UNEXPECTED", "delayedFeedbackDidNotShowAfterRelease");
                }

                return;
            }

            if (ctx.F8Stage == F8Stage.AwaitingStable)
            {
                if (Now() - stepStart < F8StableTicks)
                {
                    return;
                }

                AsfrB10Faults.DisarmAll();
                ctx.AfterObs = Observe(ctx);
                string status;
                string reason;
                EvaluateCase(ctx, out status, out reason);
                CommitCurrent(status, reason);
            }
        }

        private static void SyncHitCount(CaseContext ctx)
        {
            if (ctx == null)
            {
                return;
            }

            if (ctx.Case == "F4")
            {
                ctx.FaultHitCount = ctx.RecoveryGateTargetCalls;
                ctx.FaultHit = ctx.FaultHitCount > 0;
            }
            else if (ctx.Case == "F5")
            {
                ctx.FaultHitCount = AsfrB10Faults.F5HitCount;
                ctx.FaultHit = ctx.FaultHitCount > 0;
            }
            else if (ctx.Case == "F6")
            {
                ctx.FaultHitCount = AsfrB10Faults.F6HitCount;
                ctx.FaultHit = ctx.FaultHitCount > 0;
            }
            else if (ctx.Case == "F7")
            {
                ctx.FaultHitCount = AsfrB10Faults.F7HitCount;
                ctx.FaultHit = ctx.FaultHitCount > 0;
            }
            else if (ctx.Case == "F8")
            {
                ctx.FaultHitCount = ctx.F8SuppressHits;
                ctx.FaultHit = false;
            }
        }

        private static void EvaluateCase(CaseContext ctx, out string status, out string reason)
        {
            SyncHitCount(ctx);
            Dictionary<string, string> b = ctx.BeforeObs ?? UnknownObs();
            Dictionary<string, string> a = ctx.AfterObs ?? UnknownObs();
            Dictionary<string, string> h = ctx.HitObs;
            List<string> failures = new List<string>();

            Expect(failures, b["antidoteTotal"] != "UNKNOWN"
                && a["antidoteTotal"] != "UNKNOWN"
                && IntVal(a, "antidoteTotal") - IntVal(b, "antidoteTotal")
                    == (ctx.Case == "F4" ? 0 : -1), "antidoteDelta");
            Expect(failures, a["identityCopiesOnMap"] == "1", "singleOriginalIdentity");
            Expect(failures, IsTrue(a, "standPresent"), "standSurvived");

            if (ctx.Case == "F4")
            {
                Expect(failures, ctx.RecoveryGateTargetCalls == 1 && ctx.RecoveryGateOtherCalls == 0,
                    "recoveryGateOnlyTargetOnce");
                Expect(failures, IsTrue(a, "statuePresent") && a["statueInnerId"] == ctx.SubjectId.ToString(
                    CultureInfo.InvariantCulture), "statueStillOwnsOriginalPawn");
                Expect(failures, IsFalse(a, "subjectSpawned") && IsTrue(a, "fullySealed"),
                    "subjectStillSealed");
                Expect(failures, IsTrue(a, "standBound")
                    && string.Equals(a["standStatueUid"], ctx.Uid, StringComparison.Ordinal),
                    "displayBindingRestored");
                Expect(failures, b["statuePendingTotal"] != "UNKNOWN"
                    && b["statuePendingTotal"] != "0"
                    && b["statuePendingTotal"] == a["statuePendingTotal"]
                    && b["statuePendingIntensity"] == a["statuePendingIntensity"]
                    && b["statuePendingBuckets"] == a["statuePendingBuckets"]
                    && b["statuePendingPublic"] == a["statuePendingPublic"]
                    && a["statuePendingPrimary"] == ctx.ActorId.ToString(CultureInfo.InvariantCulture),
                    "originalPendingLedgerPreserved");
                Expect(failures, a["experienceCount"] == b["experienceCount"]
                    && a["memoryCount"] == b["memoryCount"]
                    && a["coreLogCount"] == b["coreLogCount"], "noCoreSettlement");
                Expect(failures, Unchanged(b, a, "axes", "dailyDayStamp", "dailyShame",
                    "dailyCorruption", "dailyBrainwashing"), "noAxisOrDailyChange");
                Expect(failures, IsTrue(a, "dedupeKeyPresent") == false
                    && a["dedupeOccurrences"] == "0" && a["settledKeyOccurrences"] == "0"
                    && a["settledKeyCount"] == "0", "noSettlementKeys");
                Expect(failures, IsFalse(a, "pendingFeedback") && a["feedbackShown"] == "0"
                    && a["asfrImpressionCount"] == "0" && a["coreImpressionCount"] == "0",
                    "noFeedbackOrImpressions");

                bool gateHit = ctx.RecoveryGateTargetCalls > 0;
                status = !gateHit ? "NOT_EXERCISED"
                    : (failures.Count == 0 ? "CONTROL_OK" : "UNEXPECTED_CONTROL");
                reason = !gateHit ? "recoveryGateNotHit:"
                    : (failures.Count == 0 ? "recoveryDenied-rollback-kept-pawn-stand-ledger-drug"
                        : FailReason(failures));
                return;
            }

            Expect(failures, IsTrue(a, "subjectSpawned") && IsFalse(a, "subjectDead"),
                "subjectReleasedSpawnedAlive");
            Expect(failures, IsFalse(a, "fullySealed") && IsTrue(a, "subjectRecovering"),
                "subjectRecoveringNotSealed");
            Expect(failures, IsFalse(a, "statuePresent") && IsFalse(a, "standBound"),
                "shellDestroyedStandReleased");

            if (ctx.Case == "F1")
            {
                Expect(failures, b["statuePendingTotal"] == "0" && b["statuePendingBuckets"] == "0",
                    "emptyLedgerBeforeUnseal");
                Expect(failures, a["experienceCount"] == b["experienceCount"]
                    && a["memoryCount"] == b["memoryCount"]
                    && a["coreLogCount"] == b["coreLogCount"], "emptyLedgerNoCoreSettlement");
                Expect(failures, a["dedupeOccurrences"] == "0" && a["settledKeyOccurrences"] == "0"
                    && a["settledKeyCount"] == "0", "emptyLedgerNoKeys");
                Expect(failures, Unchanged(b, a, "axes", "dailyDayStamp", "dailyShame",
                    "dailyCorruption", "dailyBrainwashing"), "emptyLedgerNoAxisOrDailyChange");
                Expect(failures, IsFalse(a, "pendingFeedback") && a["feedbackShown"] == "0"
                    && a["asfrImpressionCount"] == "0" && a["coreImpressionCount"] == "0",
                    "emptyLedgerNoFeedbackOrImpressions");
                status = failures.Count == 0 ? "CONTROL_OK" : "UNEXPECTED_CONTROL";
                reason = failures.Count == 0
                    ? "empty-ledger-released-without-settlement-or-false-fault"
                    : FailReason(failures);
                return;
            }

            if (ctx.Case == "F5")
            {
                Expect(failures, ctx.FaultHitCount == 1 && ctx.FaultHit && ctx.HitObs != null,
                    "singleSnapshotFaultHit");
                Expect(failures, b["statuePendingTotal"] != "UNKNOWN"
                    && b["statuePendingTotal"] != "0", "pendingExistedBeforeHandoff");
                Expect(failures, a["experienceCount"] == b["experienceCount"]
                    && a["memoryCount"] == b["memoryCount"]
                    && a["coreLogCount"] == b["coreLogCount"], "handoffThrowNoCoreSettlement");
                Expect(failures, Unchanged(b, a, "axes", "dailyDayStamp", "dailyShame",
                    "dailyCorruption", "dailyBrainwashing"), "handoffThrowNoAxisChange");
                Expect(failures, a["dedupeOccurrences"] == "0" && a["settledKeyOccurrences"] == "0"
                    && a["settledKeyCount"] == "0", "handoffThrowNoKeys");
                Expect(failures, IsFalse(a, "pendingFeedback") && a["feedbackShown"] == "0"
                    && a["asfrImpressionCount"] == "0" && a["coreImpressionCount"] == "0",
                    "handoffThrowNoFeedbackOrImpressions");
                if (ctx.FaultHitCount != 1)
                {
                    status = ctx.FaultHitCount == 0 ? "NOT_EXERCISED" : "FAULT_HIT_UNEXPECTED";
                    reason = ctx.FaultHitCount == 0
                        ? "snapshotFaultNotHit:" + FailReason(failures)
                        : "snapshotHitCount_" + ctx.FaultHitCount;
                }
                else
                {
                    status = failures.Count == 0 ? "FAULT_REPRODUCED" : "FAULT_HIT_UNEXPECTED";
                    reason = failures.Count == 0
                        ? "snapshot-throw-after-recovery-before-receive-lost-pending-ledger"
                        : FailReason(failures);
                }

                return;
            }

            if (ctx.Case == "F6")
            {
                Expect(failures, ctx.FaultHitCount == 1 && ctx.FaultHit && ctx.HitObs != null,
                    "singleMemorySelectionFaultHit");
                Expect(failures, AxisChanged(b, a), "axesChangedAfterCoreWrite");
                Expect(failures, DailyChanged(b, a), "dailyPositiveQuotaChanged");
                Expect(failures, a["experienceCount"] == b["experienceCount"]
                    && a["memoryCount"] == b["memoryCount"]
                    && a["coreLogCount"] == b["coreLogCount"], "noExperienceMemoryOrLogAfterThrow");
                Expect(failures, a["dedupeOccurrences"] == "0" && a["settledKeyOccurrences"] == "0"
                    && a["settledKeyCount"] == "0", "dedupeKeyAndAsfrSettledKeyAbsent");
                Expect(failures, IsFalse(a, "pendingFeedback") && a["feedbackShown"] == "0"
                    && a["asfrImpressionCount"] == "0" && a["coreImpressionCount"] == "0",
                    "noFeedbackOrImpressionsAfterPartiallyAppliedCore");
                Expect(failures, h != null
                    && h["axes"] == a["axes"]
                    && h["experienceCount"] == b["experienceCount"]
                    && h["memoryCount"] == b["memoryCount"]
                    && h["dedupeOccurrences"] == "0"
                    && h["settledKeyOccurrences"] == "0"
                    && IsFalse(h, "pendingFeedback"), "hitSnapshotProvesPostAxisPreKeyWindow");
                if (ctx.FaultHitCount != 1)
                {
                    status = ctx.FaultHitCount == 0 ? "NOT_EXERCISED" : "FAULT_HIT_UNEXPECTED";
                    reason = ctx.FaultHitCount == 0
                        ? "memorySelectionFaultNotHit:" + FailReason(failures)
                        : "memorySelectionHitCount_" + ctx.FaultHitCount;
                }
                else
                {
                    status = failures.Count == 0 ? "FAULT_REPRODUCED" : "FAULT_HIT_UNEXPECTED";
                    reason = failures.Count == 0
                        ? "post-axis-pre-memory-pre-dedupe-exception-left-axes-without-key"
                        : FailReason(failures);
                }

                return;
            }

            if (ctx.Case == "F7")
            {
                Expect(failures, ctx.FaultHitCount == 1 && ctx.FaultHit && ctx.HitObs != null,
                    "singleEvaluateImpressionFaultHit");
                Expect(failures, IsTrue(h, "actorSpawned") && IsTrue(h, "actorEligible")
                    && IsTrue(h, "rescuerSpawned") && IsTrue(h, "rescuerEligible"),
                    "bothImpressionTargetsOnMapAndEligibleAtHit");
                Expect(failures, h != null
                    && IntVal(h, "experienceCount") == IntVal(b, "experienceCount") + 1
                    && h["memoryCount"] != b["memoryCount"]
                    && h["dedupeOccurrences"] == "1"
                    && h["settledKeyOccurrences"] == "1"
                    && IsTrue(h, "pendingFeedback")
                    && h["feedbackShown"] == "0", "hitAfterCoreSuccessSettledAndFeedbackPending");
                Expect(failures, h != null
                    && h["asfrImpressionCount"] == "0"
                    && IsFalse(h, "asfrPrimary")
                    && IsFalse(h, "asfrRescuer"), "hitBeforeFirstAsfrImpression");
                Expect(failures, AxisChanged(b, a) && DailyChanged(b, a),
                    "coreAxisAndDailyWritePersisted");
                Expect(failures, IntVal(a, "experienceCount") == IntVal(b, "experienceCount") + 1
                    && IntVal(a, "memoryCount") == IntVal(b, "memoryCount") + 1
                    && a["dedupeOccurrences"] == "1"
                    && a["settledKeyOccurrences"] == "1", "coreSuccessAndAsfrSettledPersisted");
                Expect(failures, a["asfrImpressionCount"] == "0"
                    && IsFalse(a, "asfrPrimary") && IsFalse(a, "asfrRescuer"),
                    "asfrImpressionsMissingAfterThrow");
                Expect(failures, IsTrue(a, "pendingFeedback") && a["feedbackShown"] == "0",
                    "feedbackStayedPendingWhileImpressionsMissing");
                bool f2Control = records.ContainsKey("F2")
                    && records["F2"].LiveStatus == "CONTROL_OK"
                    && Get(records["F2"].Obs, "asfrPrimary") == "true"
                    && Get(records["F2"].Obs, "asfrRescuer") == "true";
                Expect(failures, f2Control, "normalControlF2ShowsPrimaryAndRescuerImpressions");
                if (ctx.FaultHitCount != 1)
                {
                    status = ctx.FaultHitCount == 0 ? "NOT_EXERCISED" : "FAULT_HIT_UNEXPECTED";
                    reason = ctx.FaultHitCount == 0
                        ? "evaluateFaultNotHit:" + FailReason(failures)
                        : "evaluateHitCount_" + ctx.FaultHitCount;
                }
                else
                {
                    status = failures.Count == 0 ? "FAULT_REPRODUCED" : "FAULT_HIT_UNEXPECTED";
                    reason = failures.Count == 0
                        ? "core-and-settled-success-persisted-but-asfr-impressions-missing"
                        : FailReason(failures);
                }

                return;
            }

            if (ctx.Case == "F8")
            {
                Expect(failures, ctx.F8SuppressHits > 0 && ctx.SuppressedObs != null,
                    "displaySuppressionHit");
                Expect(failures, ctx.SuppressedObs != null
                    && IsTrue(ctx.SuppressedObs, "pendingFeedback")
                    && Get(ctx.SuppressedObs, "feedbackShown") == ctx.FeedbackShownBefore.ToString(
                        CultureInfo.InvariantCulture), "pendingRemainedWhileSuppressed");
                Expect(failures, IsFalse(a, "pendingFeedback")
                    && a["feedbackShown"] == (ctx.FeedbackShownBefore + 1).ToString(
                        CultureInfo.InvariantCulture)
                    && ctx.F8ShownTick > 0
                    && IntVal(a, "feedbackLastTick") == ctx.F8ShownTick,
                    "firstLucidFeedbackShownExactlyOnceAfterRelease");
                Expect(failures, AxisChanged(b, a) && DailyChanged(b, a),
                    "coreAxisAndDailyWritePresent");
                Expect(failures, IntVal(a, "experienceCount") == IntVal(b, "experienceCount") + 1
                    && IntVal(a, "memoryCount") == IntVal(b, "memoryCount") + 1
                    && a["dedupeOccurrences"] == "1"
                    && a["settledKeyOccurrences"] == "1", "normalCoreSettlementIntact");
                Expect(failures, IsTrue(a, "asfrPrimary") && IsTrue(a, "asfrRescuer"),
                    "normalAsfrImpressionsIntact");
                if (ctx.F8SuppressHits == 0)
                {
                    status = "NOT_EXERCISED";
                    reason = "displaySuppressionNotHit:" + FailReason(failures);
                }
                else
                {
                    status = failures.Count == 0 ? "DELAY_CONTROL_OK" : "DELAY_CONTROL_UNEXPECTED";
                    reason = failures.Count == 0
                        ? "delay-display-control-pending-held-then-shown-once-exceptionEvidence=false"
                        : FailReason(failures);
                }

                return;
            }

            // F2/F3 normal real-touch baselines.
            Expect(failures, IsTrue(a, "actorSpawned") && IsTrue(a, "actorEligible")
                && IsTrue(a, "rescuerSpawned") && IsTrue(a, "rescuerEligible"),
                "bothImpressionTargetsOnMapAndEligible");
            Expect(failures, b["statuePendingTotal"] != "UNKNOWN"
                && b["statuePendingTotal"] != "0"
                && b["statuePendingPrimary"] == ctx.ActorId.ToString(CultureInfo.InvariantCulture),
                "realTouchPendingBelongsToPrimaryActor");
            Expect(failures, IntVal(a, "experienceCount") == IntVal(b, "experienceCount") + 1
                && IntVal(a, "memoryCount") == IntVal(b, "memoryCount") + 1,
                "oneCoreExperienceAndMemoryGranted");
            Expect(failures, AxisChanged(b, a), "axesChangedFromEffectiveTouchInput");
            Expect(failures, DailyChanged(b, a), "dailyPositiveQuotaUpdated");
            Expect(failures, a["dedupeOccurrences"] == "1" && a["settledKeyOccurrences"] == "1"
                && a["settledKeyCount"] == "1" && IsTrue(a, "settledKeyPresent"),
                "coreDedupeAndAsfrSettledKeyEachOnce");
            Expect(failures, IsTrue(a, "asfrPrimary") && IsTrue(a, "asfrRescuer"),
                "primaryAndRescuerAsfrImpressionsCreated");
            if (ctx.AnestheticApplied)
            {
                Expect(failures, IsTrue(a, "pendingFeedback") && a["feedbackShown"] == "0",
                    "firstLucidFeedbackHeldPendingForBaseline");
            }

            if (ctx.Case == "F3")
            {
                Expect(failures, ctx.DuplicateCallCount == 1
                    && !ctx.DuplicateReturned
                    && ctx.DuplicateUnchanged
                    && ctx.DuplicateException == "none", "controlledSameKeyDuplicateRejectedUnchanged");
                status = failures.Count == 0 ? "CONTROL_OK" : "UNEXPECTED_CONTROL";
                reason = failures.Count == 0
                    ? "normal-success-plus-component-duplicate-false-with-zero-side-effects"
                    : FailReason(failures);
            }
            else
            {
                status = failures.Count == 0 ? "CONTROL_OK" : "UNEXPECTED_CONTROL";
                reason = failures.Count == 0 ? "normal-touch-unseal-positive-baseline"
                    : FailReason(failures);
            }
        }

        private static void AbortCurrent(string reason, bool timeout)
        {
            CaseContext ctx = current;
            if (ctx == null || IsLiveCommitted(ctx.Case))
            {
                return;
            }

            try
            {
                EndInjectionWindows(ctx, false);
                ctx.AfterObs = Observe(ctx);
            }
            catch
            {
                ctx.AfterObs = UnknownObs();
            }

            string status = timeout ? "TIMEOUT" : "FIXTURE_ERROR";
            CommitCurrent(status, SafeToken(reason));
        }

        private static void CommitCurrent(string status, string reason)
        {
            CaseContext ctx = current;
            if (ctx == null)
            {
                return;
            }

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
            if (!records.TryGetValue(caseId, out rec) || rec.LiveDone)
            {
                return;
            }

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
                rec.Observable = ctx.Subject != null
                    && !string.IsNullOrEmpty(ctx.Uid)
                    && ctx.AfterObs != null;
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
            if (status == "UNEXPECTED_CONTROL" || status == "FAULT_HIT_UNEXPECTED"
                || status == "DELAY_CONTROL_UNEXPECTED")
            {
                Log.Error(Prefix + "B10_DEFECT case=" + caseId + " status=" + status
                    + " reason=" + rec.LiveReason);
            }
            else if (status == "FIXTURE_ERROR" || status == "TIMEOUT")
            {
                Log.Error(Prefix + "B10_FIXTURE case=" + caseId + " status=" + status
                    + " reason=" + rec.LiveReason);
            }
            else if (status == "NOT_TESTED" || status == "NOT_EXERCISED")
            {
                Log.Warning(Prefix + "B10_" + status + " case=" + caseId
                    + " reason=" + rec.LiveReason);
            }
        }

        private static string BuildCaseLine(CaseRecord rec)
        {
            StringBuilder line = new StringBuilder();
            line.Append("B10_CASE phase=live case=").Append(rec.Case)
                .Append(" path=").Append(SafeToken(rec.Path))
                .Append(" subject=").Append(IdText(rec.SubjectId))
                .Append(" actor=").Append(IdText(rec.ActorId))
                .Append(" rescuer=").Append(IdText(rec.RescuerId))
                .Append(" uid=").Append(SafeToken(rec.Uid))
                .Append(" standId=").Append(IdText(rec.StandId))
                .Append(" hitCount=")
                .Append(rec.HitCount < 0 ? "UNKNOWN" : rec.HitCount.ToString(CultureInfo.InvariantCulture))
                .Append(" status=").Append(SafeToken(rec.LiveStatus))
                .Append(" reason=").Append(SafeToken(rec.LiveReason));
            List<string> extraKeys = rec.Extra.Keys.ToList();
            extraKeys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < extraKeys.Count; i++)
            {
                line.Append(' ').Append(extraKeys[i]).Append('=')
                    .Append(SafeToken(rec.Extra[extraKeys[i]]));
            }

            if (rec.Observable)
            {
                for (int i = 0; i < ObsKeys.Length; i++)
                {
                    line.Append(' ').Append(ObsKeys[i]).Append('=')
                        .Append(SafeToken(Get(rec.Obs, ObsKeys[i])));
                }
            }

            return line.ToString();
        }

        private static void FillRecordExtras(CaseRecord rec, CaseContext ctx, string status)
        {
            rec.Extra.Clear();
            rec.Extra["evidenceClass"] = EvidenceClass(rec.Case);
            rec.Extra["faultHit"] = B(rec.FaultHit);
            rec.Extra["injectionPoint"] = rec.InjectionPoint ?? "none";
            rec.Extra["exceptionEvidence"] = B(
                rec.FaultHit && (rec.Case == "F5" || rec.Case == "F6" || rec.Case == "F7"));
            rec.Extra["caseStatus"] = status ?? "UNKNOWN";
            if (ctx == null)
            {
                return;
            }

            if (ctx.BeforeObs != null)
            {
                rec.Extra["axesBefore"] = Get(ctx.BeforeObs, "axes");
                rec.Extra["dailyBefore"] = DailyText(ctx.BeforeObs);
                rec.Extra["experienceBefore"] = Get(ctx.BeforeObs, "experienceCount");
                rec.Extra["memoryBefore"] = Get(ctx.BeforeObs, "memoryCount");
                rec.Extra["dedupeBefore"] = Get(ctx.BeforeObs, "dedupeOccurrences");
                rec.Extra["settledBefore"] = Get(ctx.BeforeObs, "settledKeyOccurrences");
                rec.Extra["drugTotalBefore"] = Get(ctx.BeforeObs, "antidoteTotal");
                rec.Extra["drugGroundBefore"] = Get(ctx.BeforeObs, "antidoteGround");
                rec.Extra["drugCarriedBefore"] = Get(ctx.BeforeObs, "antidoteCarried");
            }

            if (ctx.AfterObs != null)
            {
                rec.Extra["axesAfter"] = Get(ctx.AfterObs, "axes");
                rec.Extra["axesDelta"] = AxesDeltaText(
                    Get(ctx.BeforeObs ?? UnknownObs(), "axes"),
                    Get(ctx.AfterObs, "axes"));
                rec.Extra["dailyAfter"] = DailyText(ctx.AfterObs);
                rec.Extra["experienceAfter"] = Get(ctx.AfterObs, "experienceCount");
                rec.Extra["memoryAfter"] = Get(ctx.AfterObs, "memoryCount");
                rec.Extra["dedupeAfter"] = Get(ctx.AfterObs, "dedupeOccurrences");
                rec.Extra["settledAfter"] = Get(ctx.AfterObs, "settledKeyOccurrences");
                rec.Extra["drugTotalAfter"] = Get(ctx.AfterObs, "antidoteTotal");
                rec.Extra["drugGroundAfter"] = Get(ctx.AfterObs, "antidoteGround");
                rec.Extra["drugCarriedAfter"] = Get(ctx.AfterObs, "antidoteCarried");
                if (ctx.BeforeObs != null)
                {
                    if (Get(ctx.BeforeObs, "antidoteTotal") != "UNKNOWN"
                        && Get(ctx.AfterObs, "antidoteTotal") != "UNKNOWN")
                    {
                        rec.Extra["drugDelta"] = (IntVal(ctx.AfterObs, "antidoteTotal")
                            - IntVal(ctx.BeforeObs, "antidoteTotal")).ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        rec.Extra["drugDelta"] = "UNKNOWN";
                    }
                }
            }

            rec.Extra["anestheticHold"] = B(ctx.AnestheticApplied);
            if (ctx.Case == "F2" || ctx.Case == "F3")
            {
                bool touchKnown = ctx.TouchPendingTotal > 0;
                rec.Extra["touchPendingTotal"] = touchKnown
                    ? ctx.TouchPendingTotal.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                rec.Extra["touchPendingIntensity"] = touchKnown ? F(ctx.TouchPendingIntensity) : "UNKNOWN";
                rec.Extra["touchPendingBuckets"] = touchKnown
                    ? ctx.TouchPendingBuckets.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                rec.Extra["touchPendingPublic"] = touchKnown
                    ? ctx.TouchPendingPublic.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                rec.Extra["touchPrimaryActor"] = touchKnown ? IdText(ctx.TouchPendingPrimary) : "UNKNOWN";
            }

            if (ctx.Case == "F3")
            {
                rec.Extra["duplicateCallCount"] = ctx.DuplicateCallCount.ToString(CultureInfo.InvariantCulture);
                rec.Extra["duplicateReturnValue"] = B(ctx.DuplicateReturned);
                rec.Extra["duplicateUnchanged"] = B(ctx.DuplicateUnchanged);
                rec.Extra["duplicateException"] = ctx.DuplicateException ?? "none";
                rec.Extra["duplicateEvidence"] = "component-direct-not-abnormal-replay";
            }

            if (ctx.Case == "F4")
            {
                rec.Extra["observedOrder"] =
                    "TryReleasePawn>RecoveryGateHook-false-only-target>rollback>ledger-kept>zero-drug-use";
                rec.Extra["gateTargetCalls"] = ctx.RecoveryGateTargetCalls.ToString(CultureInfo.InvariantCulture);
                rec.Extra["gateOtherCalls"] = ctx.RecoveryGateOtherCalls.ToString(CultureInfo.InvariantCulture);
                rec.Extra["gateOnlyTargetReturnedFalse"] = B(
                    ctx.RecoveryGateTargetCalls == 1 && ctx.RecoveryGateOtherCalls == 0);
            }

            if (ctx.Case == "F6")
            {
                rec.Extra["writePhase"] = "after-axes-and-daily-before-memory-and-dedupe";
                rec.Extra["observedOrder"] = "RecordExperience-entry>axes+daily-write>"
                    + ctx.InjectionPoint + "-hit>throw>handoff-catch>consume+destroy";
                rec.Extra["selectedInjectionPoint"] = ctx.InjectionPoint;
                rec.Extra["axisWriteObserved"] = B(AxisChanged(ctx.BeforeObs ?? UnknownObs(),
                    ctx.AfterObs ?? UnknownObs()));
                rec.Extra["dedupeKeyAbsent"] = B((ctx.AfterObs ?? UnknownObs())["dedupeOccurrences"] == "0");
                rec.Extra["writeBeforeRejectControl"] = "not-injected-core-rejected-path-not-this-case";
                CopyHitExtra(rec, ctx, "hitAxes", "axes");
                CopyHitExtra(rec, ctx, "hitDaily", "dailyShame");
                CopyHitExtra(rec, ctx, "hitExperienceCount", "experienceCount");
                CopyHitExtra(rec, ctx, "hitMemoryCount", "memoryCount");
                CopyHitExtra(rec, ctx, "hitDedupeOccurrences", "dedupeOccurrences");
                CopyHitExtra(rec, ctx, "hitSettledKeyOccurrences", "settledKeyOccurrences");
            }

            if (ctx.Case == "F7")
            {
                rec.Extra["writePhase"] = "after-core-applied-and-asfr-settled-before-first-asfr-impression";
                rec.Extra["observedOrder"] = "Core-return-applied>ASFR-settled-key>pending-feedback-queue>"
                    + "EvaluateSubjectiveReaction-hit>throw>handoff-catch>consume+destroy";
                rec.Extra["normalControl"] = "F2";
                CaseRecord f2;
                if (records.TryGetValue("F2", out f2))
                {
                    rec.Extra["normalControlStatus"] = f2.LiveStatus;
                    rec.Extra["normalControlPrimaryAsfr"] = Get(f2.Obs, "asfrPrimary");
                    rec.Extra["normalControlRescuerAsfr"] = Get(f2.Obs, "asfrRescuer");
                }

                CopyHitExtra(rec, ctx, "hitAxes", "axes");
                CopyHitExtra(rec, ctx, "hitExperienceCount", "experienceCount");
                CopyHitExtra(rec, ctx, "hitMemoryCount", "memoryCount");
                CopyHitExtra(rec, ctx, "hitDedupeOccurrences", "dedupeOccurrences");
                CopyHitExtra(rec, ctx, "hitSettledKeyOccurrences", "settledKeyOccurrences");
                CopyHitExtra(rec, ctx, "hitPendingFeedback", "pendingFeedback");
                CopyHitExtra(rec, ctx, "hitAsfrImpressionCount", "asfrImpressionCount");
                CopyHitExtra(rec, ctx, "hitAsfrPrimary", "asfrPrimary");
                CopyHitExtra(rec, ctx, "hitAsfrRescuer", "asfrRescuer");
            }

            if (ctx.Case == "F8")
            {
                rec.Extra["delayDisplayControl"] = "true";
                rec.Extra["exceptionEvidence"] = "false";
                rec.Extra["displaySuppressionHits"] = ctx.F8SuppressHits.ToString(CultureInfo.InvariantCulture);
                rec.Extra["suppressedPending"] = Get(ctx.SuppressedObs ?? UnknownObs(), "pendingFeedback");
                rec.Extra["suppressedShown"] = Get(ctx.SuppressedObs ?? UnknownObs(), "feedbackShown");
                rec.Extra["shownTick"] = ctx.F8ShownTick >= 0
                    ? ctx.F8ShownTick.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                rec.Extra["firstSuppressionHitTick"] = ctx.F8FirstHitTick >= 0
                    ? ctx.F8FirstHitTick.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
                rec.Extra["observedOrder"] = "unseal-queues-feedback>CompTick-ShowPendingStatueFeedback-"
                    + "suppressed>release-test-hold>shown-once>stable";
            }

            if (ctx.Case == "F5")
            {
                rec.Extra["observedOrder"] =
                    "TryReleasePawn+BeginAntidoteRecovery>SnapshotPendingExperience-hit>throw>"
                    + "handoff-catch>consume+destroy";
            }

            if (ctx.HitObs != null)
            {
                rec.Extra["hitObserved"] = "true";
            }

            if (ctx.HitExceptionType != null && ctx.HitExceptionType != "none")
            {
                rec.Extra["injectedExceptionType"] = ctx.HitExceptionType;
            }

            if (!string.IsNullOrEmpty(ctx.HitRecordingError) && ctx.HitRecordingError != "none")
            {
                rec.Extra["hitRecordingError"] = ctx.HitRecordingError;
            }
        }

        private static void CopyHitExtra(CaseRecord rec, CaseContext ctx, string outKey, string obsKey)
        {
            if (ctx.HitObs == null || !ctx.HitObs.ContainsKey(obsKey))
            {
                return;
            }

            rec.Extra[outKey] = Get(ctx.HitObs, obsKey);
        }

        // ==================== LIVE: SAVE AND EXIT ====================

        private static void StepSaveAndFinish()
        {
            AsfrB10Faults.DisarmAll();
            foreach (CaseContext ctx in contexts.Values)
            {
                ResetRecoveryGate(ctx);
            }

            bool savedOk = false;
            int driftCases = 0;
            try
            {
                if (!SmokeRunner.IsSandboxSavePathForVisual())
                {
                    throw new InvalidOperationException("save path is not the isolated SandboxSave leaf");
                }

                GameDataSaveLoader.SaveGame(SaveName);
                // PostExposeData may normalize the in-memory state while scribing. Observe
                // after SaveGame so the marker describes exactly the state most recently saved.
                foreach (string caseId in CaseOrder)
                {
                    CaseRecord rec = records[caseId];
                    CaseContext ctx;
                    if (!rec.Observable || !contexts.TryGetValue(caseId, out ctx))
                    {
                        continue;
                    }

                    Dictionary<string, string> savedObs = Observe(ctx);
                    ctx.SaveObs = savedObs;
                    if (ctx.AfterObs != null
                        && !ObsEqualExcluding(ctx.AfterObs, savedObs, DrugObsKeys))
                    {
                        driftCases++;
                        Info("B10_SAVE_DRIFT case=" + caseId
                            + " changed=" + ChangedKeys(ctx.AfterObs, savedObs, DrugObsKeys));
                    }

                    rec.Obs = new Dictionary<string, string>(savedObs, StringComparer.Ordinal);
                }

                DrugCounts finalDrugs = CountAntidotes();
                WriteMarker(finalDrugs.Known
                    ? finalDrugs.Total.ToString(CultureInfo.InvariantCulture)
                    : "UNKNOWN");
                savedOk = true;
                Info("B10_SAVE path=" + SavePath + " marker=" + MarkerPath
                    + " caseCount=" + CaseOrder.Length
                    + " antidoteTotal=" + (finalDrugs.Known
                        ? finalDrugs.Total.ToString(CultureInfo.InvariantCulture) : "UNKNOWN")
                    + " antidoteGround=" + (finalDrugs.Known
                        ? finalDrugs.Ground.ToString(CultureInfo.InvariantCulture) : "UNKNOWN")
                    + " antidoteCarried=" + (finalDrugs.Known
                        ? finalDrugs.Carried.ToString(CultureInfo.InvariantCulture) : "UNKNOWN")
                    + " driftCases=" + driftCases
                    + " markerIsTestMetadataOnly=true");
            }
            catch (Exception ex)
            {
                Log.Error(Prefix + "B10_SAVE_FAILED " + ex.GetType().Name + ": " + ex.Message);
            }

            FinishLive(savedOk);
        }

        private static void WriteMarker(string finalAntidoteTotal)
        {
            StringBuilder sb = new StringBuilder();
            AppendMarker(sb, "version", "1");
            AppendMarker(sb, "caseCount", CaseOrder.Length.ToString(CultureInfo.InvariantCulture));
            AppendMarker(sb, "caseOrder", string.Join(",", CaseOrder));
            AppendMarker(sb, "finalAntidoteTotal", finalAntidoteTotal);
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
                if (!rec.Observable)
                {
                    continue;
                }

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
            if (finished)
            {
                return;
            }

            finished = true;
            Active = false;
            phase = Phase.Done;
            AsfrB10Faults.DisarmAll();
            foreach (CaseContext ctx in contexts.Values)
            {
                ResetRecoveryGate(ctx);
            }

            AsfrB10Faults.Uninstall();
            int expected = 0;
            int unexpected = 0;
            int notTested = 0;
            int notExercised = 0;
            int fixtureError = 0;
            int timeout = 0;
            int faultReproduced = 0;
            int delayControlOk = 0;
            int faultHits = 0;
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
                    case "FAULT_REPRODUCED": faultReproduced++; expected++; break;
                    case "DELAY_CONTROL_OK": delayControlOk++; expected++; break;
                    case "UNEXPECTED_CONTROL":
                    case "FAULT_HIT_UNEXPECTED":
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
                && fixtureError == 0 && timeout == 0 && savedOk;
            string summary = "B10_SUMMARY phase=live total=" + CaseOrder.Length
                + " expected=" + expected
                + " controlOk=" + Count("CONTROL_OK")
                + " faultReproduced=" + faultReproduced
                + " delayControlOk=" + delayControlOk
                + " unexpected=" + unexpected
                + " notTested=" + notTested
                + " notExercised=" + notExercised
                + " fixtureError=" + fixtureError
                + " timeout=" + timeout
                + " faultHits=" + faultHits
                + " saved=" + B(savedOk)
                + " cases=" + string.Join(",", perCase.ToArray());
            Info(summary);
            string resultLine = Prefix + "RESULT=" + (resultOk ? "PASS" : "FAIL");
            if (resultOk)
            {
                Log.Message(resultLine);
            }
            else
            {
                Log.Error(resultLine);
            }

            SmokeRunner.EndB10();
        }

        private static int Count(string status)
        {
            int value;
            return liveStatusCounts.TryGetValue(status, out value) ? value : 0;
        }

        private static void TimeoutLive()
        {
            if (current != null && !IsLiveCommitted(current.Case))
            {
                AbortCurrent("suiteTimeoutInPhase_" + phase, true);
            }

            for (int i = 0; i < CaseOrder.Length; i++)
            {
                CaseRecord rec = records[CaseOrder[i]];
                if (!rec.LiveDone)
                {
                    CommitCase(CaseOrder[i], "NOT_EXERCISED", "suiteTimeoutBeforeCase", null);
                }
            }

            FinishLive(false);
        }

        private static bool IsLiveCommitted(string caseId)
        {
            CaseRecord rec;
            return records.TryGetValue(caseId, out rec) && rec.LiveDone;
        }

        // ==================== COLD READ (OBSERVE ONLY) ====================

        private static void VerifyColdReload()
        {
            Dictionary<string, string> marker = ReadMarkerFile();
            string[] order = ReadOrderFromMarker(marker);
            if (marker.Count == 0)
            {
                for (int i = 0; i < order.Length; i++)
                {
                    EmitReloadMinimal(order[i], "RELOAD_NOT_TESTED", "markerMissingOrEmpty");
                }

                return;
            }

            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null)
            {
                for (int i = 0; i < order.Length; i++)
                {
                    EmitReloadMinimal(order[i], "RELOAD_MISMATCH", "noLoadedMap");
                }

                return;
            }

            ThingDef standDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.DisplayStandDefName);
            ThingDef statueDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.LivingStatueDefName);
            InfoReload("B10_MARKER path=" + MarkerPath + " caseCount=" + order.Length
                + " markerCaseCount=" + MarkerGet(marker, "caseCount", "UNKNOWN")
                + " finalAntidoteTotal=" + MarkerGet(marker, "finalAntidoteTotal", "UNKNOWN"));
            for (int i = 0; i < order.Length; i++)
            {
                string caseId = order[i];
                string prefix = "case." + caseId + ".";
                string liveStatus = MarkerGet(marker, prefix + "liveStatus", "UNKNOWN");
                string liveReason = MarkerGet(marker, prefix + "liveReason", "UNKNOWN");
                bool observable = string.Equals(
                    MarkerGet(marker, prefix + "observable", "false"),
                    "true",
                    StringComparison.OrdinalIgnoreCase);
                string path = MarkerGet(marker, prefix + "path", "UNKNOWN");
                int hitCount = MarkerInt(marker, prefix + "hitCount", -1);
                if (!observable)
                {
                    EmitReloadTerminal(caseId, path, -1, -1, -1, "UNKNOWN", -1, hitCount,
                        "RELOAD_NOT_TESTED",
                        "liveStatus_" + liveStatus,
                        liveStatus,
                        null,
                        "liveReason=" + SafeToken(liveReason));
                    continue;
                }

                int subjectId = MarkerInt(marker, prefix + "subjectId", -1);
                int actorId = MarkerInt(marker, prefix + "actorId", -1);
                int rescuerId = MarkerInt(marker, prefix + "rescuerId", -1);
                int standId = MarkerInt(marker, prefix + "standId", -1);
                string uid = MarkerGet(marker, prefix + "uid", "UNKNOWN");
                Thing_AsfrLivingStatue statue = FindStatueByUid(map, statueDef, uid);
                Building_AsfrDisplayStand stand = FindStandById(map, standDef, standId);
                Pawn actor = FindSpawnedPawn(map, actorId);
                Pawn rescuer = FindSpawnedPawn(map, rescuerId);
                bool expectedSubjectSpawned = !string.Equals(
                    MarkerGet(marker, prefix + "obs.subjectSpawned", "UNKNOWN"),
                    "false",
                    StringComparison.OrdinalIgnoreCase);
                Pawn subject = expectedSubjectSpawned
                    ? FindSpawnedPawn(map, subjectId)
                    : (statue != null && statue.InnerPawn != null
                        && statue.InnerPawn.thingIDNumber == subjectId
                        ? statue.InnerPawn
                        : null);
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

                Dictionary<string, string> actual = Observe(ctx);
                List<string> mismatches = new List<string>();
                List<string> unverified = new List<string>();
                for (int k = 0; k < ObsKeys.Length; k++)
                {
                    string key = ObsKeys[k];
                    if (NonPersistentObsKeys.Contains(key))
                    {
                        continue;
                    }

                    string expectedValue = MarkerGet(marker, prefix + "obs." + key, "UNKNOWN");
                    string actualValue = Get(actual, key);
                    if (expectedValue == "UNKNOWN")
                    {
                        unverified.Add(key);
                    }
                    else if (!string.Equals(expectedValue, actualValue, StringComparison.Ordinal))
                    {
                        mismatches.Add(key);
                    }
                }

                string status;
                string reason;
                if (mismatches.Count > 0)
                {
                    status = "RELOAD_MISMATCH";
                    reason = "mismatchFields=" + string.Join(",", mismatches.ToArray());
                    DebugReloadDiff(marker, prefix, actual, mismatches);
                }
                else if (unverified.Count > 0)
                {
                    status = "RELOAD_PARTIAL";
                    reason = "unknownExpectedFields=" + string.Join(",", unverified.ToArray());
                }
                else
                {
                    status = "RELOAD_CONFIRMED";
                    reason = "allPersistedFieldsMatch-noSettlementNoReplay";
                }

                EmitReloadTerminal(caseId, path, subjectId, actorId, rescuerId, uid, standId, hitCount,
                    status, reason, liveStatus, actual, "markerLiveReason=" + SafeToken(liveReason));
            }
        }

        private static void DebugReloadDiff(
            Dictionary<string, string> marker,
            string prefix,
            Dictionary<string, string> actual,
            List<string> mismatches)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(ReloadPrefix).Append("B10_RELOAD_DIFF case=")
                .Append(prefix.Split('.').Length > 1 ? prefix.Split('.')[1] : "UNKNOWN");
            for (int i = 0; i < mismatches.Count; i++)
            {
                string key = mismatches[i];
                sb.Append(' ').Append(key).Append("Expected=")
                    .Append(SafeToken(MarkerGet(marker, prefix + "obs." + key, "UNKNOWN")))
                    .Append(' ').Append(key).Append("Actual=")
                    .Append(SafeToken(Get(actual, key)));
            }

            Log.Message(sb.ToString());
        }

        private static void EmitReloadMinimal(string caseId, string status, string reason)
        {
            EmitReloadTerminal(caseId, "UNKNOWN", -1, -1, -1, "UNKNOWN", -1, -1,
                status, reason, "UNKNOWN", null, null);
        }

        private static void EmitReloadTerminal(
            string caseId,
            string path,
            int subjectId,
            int actorId,
            int rescuerId,
            string uid,
            int standId,
            int hitCount,
            string status,
            string reason,
            string liveStatus,
            Dictionary<string, string> actual,
            string extraNote)
        {
            if (reloadEmitted.Contains(caseId))
            {
                return;
            }

            reloadEmitted.Add(caseId);
            reloadStatuses[caseId] = status;
            if (status == "RELOAD_CONFIRMED") reloadConfirmed++;
            else if (status == "RELOAD_MISMATCH") reloadMismatch++;
            else if (status == "RELOAD_PARTIAL") reloadPartial++;
            else if (status == "RELOAD_TIMEOUT") reloadTimeout++;
            else reloadNotTested++;

            StringBuilder line = new StringBuilder();
            line.Append("B10_CASE phase=reload case=").Append(caseId)
                .Append(" path=").Append(SafeToken(path))
                .Append(" subject=").Append(IdText(subjectId))
                .Append(" actor=").Append(IdText(actorId))
                .Append(" rescuer=").Append(IdText(rescuerId))
                .Append(" uid=").Append(SafeToken(uid))
                .Append(" standId=").Append(IdText(standId))
                .Append(" hitCount=").Append(hitCount < 0 ? "UNKNOWN" : hitCount.ToString(
                    CultureInfo.InvariantCulture))
                .Append(" status=").Append(SafeToken(status))
                .Append(" reason=").Append(SafeToken(reason))
                .Append(" liveStatus=").Append(SafeToken(liveStatus))
                .Append(" injectionArmed=false readOnly=true");
            if (!string.IsNullOrEmpty(extraNote))
            {
                line.Append(' ').Append(extraNote);
            }

            if (actual != null)
            {
                for (int i = 0; i < ObsKeys.Length; i++)
                {
                    line.Append(' ').Append(ObsKeys[i]).Append('=')
                        .Append(SafeToken(Get(actual, ObsKeys[i])));
                }
            }

            InfoReload(line.ToString());
            if (status == "RELOAD_MISMATCH" || status == "RELOAD_TIMEOUT")
            {
                Log.Error(ReloadPrefix + "B10_RELOAD_FAIL case=" + caseId
                    + " status=" + status + " reason=" + SafeToken(reason));
            }
        }

        private static void TimeoutReload()
        {
            string[] order = ReadCaseOrderOrDefault();
            for (int i = 0; i < order.Length; i++)
            {
                if (!reloadEmitted.Contains(order[i]))
                {
                    EmitReloadTerminal(order[i], "UNKNOWN", -1, -1, -1, "UNKNOWN", -1, -1,
                        "RELOAD_TIMEOUT", "coldReadTimeout", "UNKNOWN", null,
                        null);
                }
            }

            FinishReload();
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
            string[] order = ReadCaseOrderOrDefault();
            List<string> perCase = new List<string>();
            for (int i = 0; i < order.Length; i++)
            {
                string status;
                if (!reloadStatuses.TryGetValue(order[i], out status))
                {
                    status = "RELOAD_NOT_RUN";
                }

                perCase.Add(order[i] + "=" + status);
            }

            int total = reloadConfirmed + reloadMismatch + reloadPartial + reloadNotTested + reloadTimeout;
            bool ok = reloadConfirmed == order.Length
                && reloadMismatch == 0 && reloadPartial == 0 && reloadNotTested == 0
                && reloadTimeout == 0;
            InfoReload("B10_SUMMARY phase=reload total=" + total
                + " expected=" + order.Length
                + " confirmed=" + reloadConfirmed
                + " mismatch=" + reloadMismatch
                + " partial=" + reloadPartial
                + " notTested=" + reloadNotTested
                + " timeout=" + reloadTimeout
                + " injectionArmed=false readOnly=true cases=" + string.Join(",", perCase.ToArray()));
            string line = ReloadPrefix + "RESULT=" + (ok ? "PASS" : "FAIL");
            if (ok)
            {
                Log.Message(line);
            }
            else
            {
                Log.Error(line);
            }

            SmokeRunner.EndB10Reload();
        }

        // ==================== OBSERVATION (PURE READS) ====================

        private static Dictionary<string, string> Observe(CaseContext ctx)
        {
            Dictionary<string, string> d = UnknownObs();
            if (ctx == null)
            {
                return d;
            }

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
            Comp_AsfrSocialExperience social = ctx.Social
                ?? (s != null ? s.GetComp<Comp_AsfrSocialExperience>() : null);
            int subjectId = ctx.SubjectId >= 0 ? ctx.SubjectId : (s != null ? s.thingIDNumber : -1);
            string uid = ctx.Uid ?? string.Empty;

            d["subjectSpawned"] = s != null ? B(s.Spawned) : "UNKNOWN";
            d["subjectDead"] = s != null ? B(s.Dead) : "UNKNOWN";
            d["subjectRecovering"] = s != null ? B(AsfrApi.IsRecovering(s)) : "UNKNOWN";
            d["fullySealed"] = s != null ? B(AsfrApi.IsFullySealed(s)) : "UNKNOWN";
            d["subjectContainer"] = s == null ? "UNKNOWN" : ContainerText(s);
            d["worldPawnContains"] = s != null && Find.WorldPawns != null
                ? B(Find.WorldPawns.Contains(s))
                : "UNKNOWN";
            d["axes"] = s != null ? AxesText(s) : "UNKNOWN";
            d["identityCopiesOnMap"] = subjectId >= 0 && map != null
                ? CountIdentityCopies(subjectId).ToString(CultureInfo.InvariantCulture)
                : "UNKNOWN";
            d["actorSpawned"] = ctx.Actor != null ? B(ctx.Actor.Spawned) : "UNKNOWN";
            d["actorEligible"] = ctx.Actor != null
                ? B(MindExpansionEligibility.IsEligibleAdult(ctx.Actor)) : "UNKNOWN";
            d["rescuerSpawned"] = ctx.Rescuer != null ? B(ctx.Rescuer.Spawned) : "UNKNOWN";
            d["rescuerEligible"] = ctx.Rescuer != null
                ? B(MindExpansionEligibility.IsEligibleAdult(ctx.Rescuer)) : "UNKNOWN";

            if (core != null)
            {
                d["dailyDayStamp"] = ReflectionInt(core, CoreDayStampField);
                d["dailyShame"] = ReflectionFloat(core, CoreShameTodayField);
                d["dailyCorruption"] = ReflectionFloat(core, CoreCorruptionTodayField);
                d["dailyBrainwashing"] = ReflectionFloat(core, CoreBrainwashingTodayField);
                IReadOnlyList<MindExpansionExperienceRecord> exps =
                    MindExpansionApi.GetRecentExperiences(s);
                d["experienceCount"] = exps != null
                    ? exps.Count.ToString(CultureInfo.InvariantCulture)
                    : "UNKNOWN";
                d["coreLogCount"] = core.RecentLogs != null
                    ? core.RecentLogs.Count.ToString(CultureInfo.InvariantCulture)
                    : "UNKNOWN";
                FillDedupe(d, core, uid, subjectId);
                FillCoreImpressions(d, core, ctx.ActorId, ctx.RescuerId);
            }

            if (core == null)
            {
                d["experienceCount"] = "UNKNOWN";
                d["coreLogCount"] = "UNKNOWN";
            }

            FillMemories(d, s);

            if (social != null)
            {
                FillSettled(d, social, uid, subjectId);
                FillAsfrImpressions(d, social, ctx.ActorId, ctx.RescuerId);
                d["pendingFeedback"] = B(social.PendingStatueFeedback);
                d["feedbackShown"] = social.StatueFeedbackShownCount.ToString(CultureInfo.InvariantCulture);
                d["feedbackLastTick"] = social.LastStatueFeedbackTick.ToString(CultureInfo.InvariantCulture);
                d["feedbackPendingCount"] = ReflectionInt(social, SocialPendingCountField);
                d["feedbackPendingUid"] = ReflectionString(social, SocialPendingUidField);
            }

            bool statuePresent = ctx.Statue != null && !ctx.Statue.Destroyed && ctx.Statue.Spawned;
            d["statuePresent"] = B(statuePresent);
            if (statuePresent)
            {
                Thing_AsfrLivingStatue statue = ctx.Statue;
                d["statueInnerId"] = statue.InnerPawn != null
                    ? statue.InnerPawn.thingIDNumber.ToString(CultureInfo.InvariantCulture)
                    : "none";
                d["statueOriginalId"] = statue.OriginalPawnId.ToString(CultureInfo.InvariantCulture);
                AsfrStatuePendingExperienceSummary pending = statue.PendingExperience;
                d["statuePendingTotal"] = pending.TotalCount.ToString(CultureInfo.InvariantCulture);
                d["statuePendingIntensity"] = F(pending.TotalIntensity);
                d["statuePendingBuckets"] = pending.buckets.Count.ToString(CultureInfo.InvariantCulture);
                d["statuePendingPublic"] = pending.publicCount.ToString(CultureInfo.InvariantCulture);
                AsfrStatuePendingActorBucket primary = pending.GetPrimaryActorBucket();
                d["statuePendingPrimary"] = primary != null
                    ? primary.actorThingId.ToString(CultureInfo.InvariantCulture)
                    : "none";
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
            }

            bool standPresent = ctx.Stand != null && !ctx.Stand.Destroyed && ctx.Stand.Spawned;
            d["standPresent"] = B(standPresent);
            if (standPresent)
            {
                d["standBound"] = B(ctx.Stand.HasDisplayedStatue);
                d["standStatueUid"] = ctx.Stand.HasDisplayedStatue && ctx.Stand.DisplayedStatue != null
                    ? ctx.Stand.DisplayedStatue.StatueUid
                    : "none";
            }
            else
            {
                d["standBound"] = "UNKNOWN";
                d["standStatueUid"] = "UNKNOWN";
            }

            DrugCounts drugs = CountAntidotes();
            d["antidoteTotal"] = drugs.Known
                ? drugs.Total.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
            d["antidoteGround"] = drugs.Known
                ? drugs.Ground.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
            d["antidoteCarried"] = drugs.Known
                ? drugs.Carried.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
        }

        private static void FillDedupe(
            Dictionary<string, string> d,
            Comp_MindExpansion core,
            string uid,
            int subjectId)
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

        private static void FillSettled(
            Dictionary<string, string> d,
            Comp_AsfrSocialExperience social,
            string uid,
            int subjectId)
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
                        if (string.Equals(keys[i], key, StringComparison.Ordinal))
                        {
                            occurrences++;
                        }
                    }
                }

                d["settledKeyCount"] = keys != null
                    ? keys.Count.ToString(CultureInfo.InvariantCulture)
                    : "UNKNOWN";
                d["settledKeyOccurrences"] = keys != null
                    ? occurrences.ToString(CultureInfo.InvariantCulture)
                    : "UNKNOWN";
                d["settledKeyPresent"] = keys != null ? B(occurrences > 0) : "UNKNOWN";
            }
            catch
            {
                d["settledKeyCount"] = "UNKNOWN";
                d["settledKeyOccurrences"] = "UNKNOWN";
                d["settledKeyPresent"] = "UNKNOWN";
            }
        }

        private static void FillCoreImpressions(
            Dictionary<string, string> d,
            Comp_MindExpansion core,
            int primaryId,
            int rescuerId)
        {
            if (core == null || CoreImpressionsField == null)
            {
                d["coreImpressionCount"] = "UNKNOWN";
                d["coreImpressions"] = "UNKNOWN";
                d["coreWitnessPrimary"] = "UNKNOWN";
                d["coreGuideRescuer"] = "UNKNOWN";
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
                    return;
                }

                int count = list != null ? list.Count : 0;
                List<string> parts = new List<string>();
                bool witnessPrimary = false;
                bool guideRescuer = false;
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        MindExpansionSocialImpression item = list[i];
                        if (item == null) continue;
                        parts.Add(item.OtherThingId.ToString(CultureInfo.InvariantCulture)
                            + ":" + item.Role
                            + ":" + item.CreatedTick.ToString(CultureInfo.InvariantCulture)
                            + ":" + item.ExpiresTick.ToString(CultureInfo.InvariantCulture));
                        if (primaryId >= 0 && item.OtherThingId == primaryId
                            && item.Role == MindExpansionSocialRole.Witness)
                        {
                            witnessPrimary = true;
                        }

                        if (rescuerId >= 0 && item.OtherThingId == rescuerId
                            && item.Role == MindExpansionSocialRole.Guide)
                        {
                            guideRescuer = true;
                        }
                    }
                }

                d["coreImpressionCount"] = count.ToString(CultureInfo.InvariantCulture);
                d["coreImpressions"] = count == 0 ? "none" : string.Join(";", parts.ToArray());
                d["coreWitnessPrimary"] = primaryId >= 0 ? B(witnessPrimary) : "UNKNOWN";
                d["coreGuideRescuer"] = rescuerId >= 0 ? B(guideRescuer) : "UNKNOWN";
            }
            catch
            {
                d["coreImpressionCount"] = "UNKNOWN";
                d["coreImpressions"] = "UNKNOWN";
                d["coreWitnessPrimary"] = "UNKNOWN";
                d["coreGuideRescuer"] = "UNKNOWN";
            }
        }

        private static void FillAsfrImpressions(
            Dictionary<string, string> d,
            Comp_AsfrSocialExperience social,
            int primaryId,
            int rescuerId)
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
                    return;
                }

                List<string> parts = new List<string>();
                bool primary = false;
                bool rescuer = false;
                for (int i = 0; i < list.Count; i++)
                {
                    AsfrSocialImpression item = list[i];
                    if (item == null) continue;
                    int otherId = item.otherPawn != null ? item.otherPawn.thingIDNumber : -1;
                    parts.Add(otherId.ToString(CultureInfo.InvariantCulture)
                        + ":" + F(item.chitchatWeightFactor)
                        + ":" + item.lastEventTick.ToString(CultureInfo.InvariantCulture)
                        + ":" + item.expiresTick.ToString(CultureInfo.InvariantCulture)
                        + ":" + item.attitude
                        + ":" + (item.reasonKey ?? string.Empty));
                    if (primaryId >= 0 && otherId == primaryId) primary = true;
                    if (rescuerId >= 0 && otherId == rescuerId) rescuer = true;
                }

                d["asfrImpressionCount"] = list.Count.ToString(CultureInfo.InvariantCulture);
                d["asfrImpressions"] = list.Count == 0 ? "none" : string.Join(";", parts.ToArray());
                d["asfrPrimary"] = primaryId >= 0 ? B(primary) : "UNKNOWN";
                d["asfrRescuer"] = rescuerId >= 0 ? B(rescuer) : "UNKNOWN";
            }
            catch
            {
                d["asfrImpressionCount"] = "UNKNOWN";
                d["asfrImpressions"] = "UNKNOWN";
                d["asfrPrimary"] = "UNKNOWN";
                d["asfrRescuer"] = "UNKNOWN";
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
                // A known empty string (e.g. no pending feedback uid) is evidence, not
                // UNKNOWN; emitting UNKNOWN here would force every such case to
                // RELOAD_PARTIAL in the cold read.
                return string.IsNullOrEmpty(text) ? "none" : SafeToken(text);
            }
            catch
            {
                return "UNKNOWN";
            }
        }

        // ==================== MAP/PAWN HELPERS ====================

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

        private static Thing_AsfrLivingStatue FindStatueByUid(
            Map m,
            ThingDef statueDef,
            string uid)
        {
            if (m == null || string.IsNullOrEmpty(uid)) return null;
            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(m);
            if (statues != null)
            {
                for (int i = 0; i < statues.Count; i++)
                {
                    Thing_AsfrLivingStatue s = statues[i];
                    if (s != null && !s.Destroyed && s.Spawned
                        && string.Equals(s.StatueUid, uid, StringComparison.Ordinal))
                    {
                        return s;
                    }
                }
            }

            if (statueDef != null && m.listerThings != null)
            {
                List<Thing> things = m.listerThings.ThingsOfDef(statueDef);
                for (int i = 0; i < things.Count; i++)
                {
                    Thing_AsfrLivingStatue s = things[i] as Thing_AsfrLivingStatue;
                    if (s != null && !s.Destroyed && s.Spawned
                        && string.Equals(s.StatueUid, uid, StringComparison.Ordinal))
                    {
                        return s;
                    }
                }
            }

            return null;
        }

        private static Building_AsfrDisplayStand FindStandById(
            Map m,
            ThingDef standDef,
            int standId)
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

            if (standDef != null && m.listerThings != null)
            {
                List<Thing> things = m.listerThings.ThingsOfDef(standDef);
                for (int i = 0; i < things.Count; i++)
                {
                    Building_AsfrDisplayStand s = things[i] as Building_AsfrDisplayStand;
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

        private static void PlacePawn(Pawn p, IntVec3 desired)
        {
            if (p == null || p.Map != map) return;
            IntVec3 cell = desired;
            Pawn occupant = cell.InBounds(map) ? cell.GetFirstThing<Pawn>(map) : null;
            if (!cell.InBounds(map) || !cell.Standable(map)
                || (occupant != null && occupant != p))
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
            if (p.jobs != null && p.CurJob != null)
            {
                p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            }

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
                || p.needs.mood.thoughts == null || p.needs.mood.thoughts.memories == null)
            {
                return;
            }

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

        private static DrugCounts CountAntidotes()
        {
            DrugCounts counts = new DrugCounts();
            if (map == null || map.listerThings == null) return counts;
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.AntidoteItemDefName);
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
                if (p != null && p.carryTracker != null
                    && p.carryTracker.CarriedThing != null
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

        // ==================== EVIDENCE / FORMAT HELPERS ====================

        private static Dictionary<string, string> UnknownObs()
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < ObsKeys.Length; i++) d[ObsKeys[i]] = "UNKNOWN";
            return d;
        }

        private static bool ObsEqual(
            Dictionary<string, string> a,
            Dictionary<string, string> b,
            bool excludeTransient)
        {
            for (int i = 0; i < ObsKeys.Length; i++)
            {
                string key = ObsKeys[i];
                if (excludeTransient && NonPersistentObsKeys.Contains(key)) continue;
                if (!string.Equals(Get(a, key), Get(b, key), StringComparison.Ordinal)) return false;
            }

            return true;
        }

        private static bool ObsEqualExcluding(
            Dictionary<string, string> a,
            Dictionary<string, string> b,
            HashSet<string> excluded)
        {
            for (int i = 0; i < ObsKeys.Length; i++)
            {
                string key = ObsKeys[i];
                if (NonPersistentObsKeys.Contains(key) || excluded.Contains(key)) continue;
                if (!string.Equals(Get(a, key), Get(b, key), StringComparison.Ordinal)) return false;
            }

            return true;
        }

        private static string ChangedKeys(
            Dictionary<string, string> a,
            Dictionary<string, string> b,
            HashSet<string> excluded)
        {
            List<string> changed = new List<string>();
            for (int i = 0; i < ObsKeys.Length; i++)
            {
                string key = ObsKeys[i];
                if (NonPersistentObsKeys.Contains(key) || excluded.Contains(key)) continue;
                if (!string.Equals(Get(a, key), Get(b, key), StringComparison.Ordinal))
                {
                    changed.Add(key);
                }
            }

            return changed.Count == 0 ? "none" : string.Join(",", changed.ToArray());
        }

        private static string Get(Dictionary<string, string> d, string key)
        {
            string value;
            if (d != null && d.TryGetValue(key, out value) && !string.IsNullOrEmpty(value))
            {
                return value;
            }

            return "UNKNOWN";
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
            return int.TryParse(Get(d, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                ? value : -1;
        }

        private static int IntFromObs(Dictionary<string, string> d, string key)
        {
            int value;
            return int.TryParse(Get(d, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                ? value : -1;
        }

        private static bool AxisChanged(Dictionary<string, string> b, Dictionary<string, string> a)
        {
            string before = Get(b, "axes");
            string after = Get(a, "axes");
            return before != "UNKNOWN" && after != "UNKNOWN"
                && !string.Equals(before, after, StringComparison.Ordinal);
        }

        private static bool DailyChanged(Dictionary<string, string> b, Dictionary<string, string> a)
        {
            return DifferentKnown(b, a, "dailyShame")
                || DifferentKnown(b, a, "dailyCorruption")
                || DifferentKnown(b, a, "dailyBrainwashing");
        }

        private static bool DifferentKnown(
            Dictionary<string, string> b,
            Dictionary<string, string> a,
            string key)
        {
            string before = Get(b, key);
            string after = Get(a, key);
            return before != "UNKNOWN" && after != "UNKNOWN"
                && !string.Equals(before, after, StringComparison.Ordinal);
        }

        private static bool Unchanged(
            Dictionary<string, string> b,
            Dictionary<string, string> a,
            params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                string before = Get(b, keys[i]);
                string after = Get(a, keys[i]);
                if (before == "UNKNOWN" || after == "UNKNOWN"
                    || !string.Equals(before, after, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static void Expect(List<string> failures, bool condition, string label)
        {
            if (!condition) failures.Add(label);
        }

        private static string FailReason(List<string> failures)
        {
            return "failedChecks=" + string.Join("+", failures.ToArray());
        }

        private static string DailyText(Dictionary<string, string> obs)
        {
            return Get(obs, "dailyDayStamp") + "/" + Get(obs, "dailyShame") + "/"
                + Get(obs, "dailyCorruption") + "/" + Get(obs, "dailyBrainwashing");
        }

        private static string AxesDeltaText(string before, string after)
        {
            if (before == "UNKNOWN" || after == "UNKNOWN") return "UNKNOWN";
            string[] b = before.Split('/');
            string[] a = after.Split('/');
            if (b.Length != 3 || a.Length != 3) return "UNKNOWN";
            float[] bv = new float[3];
            float[] av = new float[3];
            for (int i = 0; i < 3; i++)
            {
                float parsedBefore;
                float parsedAfter;
                if (!float.TryParse(b[i], NumberStyles.Float, CultureInfo.InvariantCulture, out parsedBefore)
                    || !float.TryParse(a[i], NumberStyles.Float, CultureInfo.InvariantCulture, out parsedAfter))
                {
                    return "UNKNOWN";
                }

                bv[i] = parsedBefore;
                av[i] = parsedAfter;
            }

            return F(av[0] - bv[0]) + "/" + F(av[1] - bv[1]) + "/" + F(av[2] - bv[2]);
        }

        private static string ObsToText(Dictionary<string, string> obs)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < ObsKeys.Length; i++)
            {
                string key = ObsKeys[i];
                if (i > 0) sb.Append(' ');
                sb.Append(key).Append('=').Append(SafeToken(Get(obs, key)));
            }

            return sb.ToString();
        }

        private static string DefaultPath(string caseId)
        {
            switch (caseId)
            {
                case "F1": return "real-job.empty-ledger-unseal";
                case "F2": return "real-job.touch-unseal";
                case "F3": return "real-job.touch-unseal+component-duplicate";
                case "F4": return "real-job.touch-unseal+RecoveryGateHook-false";
                case "F5": return "real-job.touch-unseal+Harmony.SnapshotPendingExperience";
                case "F6": return "real-job.touch-unseal+Harmony."
                    + (AsfrB10Faults.F6Available ? AsfrB10Faults.F6InjectionPoint : "SelectMemoryDefName");
                case "F7": return "real-job.touch-unseal+Harmony.EvaluateSubjectiveReaction";
                case "F8": return "real-job.touch-unseal+test-display-suppression";
                default: return "UNKNOWN";
            }
        }

        private static string DefaultInjectionPoint(string caseId)
        {
            switch (caseId)
            {
                case "F4": return "RecoveryGateHook";
                case "F5": return "SnapshotPendingExperience";
                case "F6": return AsfrB10Faults.F6InjectionPoint;
                case "F7": return "EvaluateSubjectiveReaction";
                case "F8": return "ShowPendingStatueFeedback";
                default: return "none";
            }
        }

        private static string EvidenceClass(string caseId)
        {
            switch (caseId)
            {
                case "F1":
                case "F2": return "real-job";
                case "F3": return "real-job+component-direct";
                case "F4": return "real-job+existing-test-hook";
                case "F5":
                case "F6":
                case "F7": return "real-job+Harmony-test-injection";
                case "F8": return "real-job+test-display-suppression";
                default: return "UNKNOWN";
            }
        }

        private static void ClearStaleColdReadArtifacts()
        {
            try
            {
                if (!SmokeRunner.IsSandboxSavePathForVisual())
                {
                    Info("B10_STALE_CLEANUP skipped reason=notSandboxSave");
                    return;
                }

                string saveDir = GenFilePaths.SaveDataFolderPath;
                string leaf = Path.GetFileName(Path.GetFullPath(saveDir).TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.Equals(leaf, "SandboxSave", StringComparison.OrdinalIgnoreCase))
                {
                    Info("B10_STALE_CLEANUP skipped reason=leafMismatch leaf=" + leaf);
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

                Info("B10_STALE_CLEANUP markerDeleted=" + B(markerDeleted)
                    + " saveDeleted=" + B(saveDeleted)
                    + " saveInsideSandbox=" + B(saveInside)
                    + " onlyDedicatedB10Files=true");
            }
            catch (Exception ex)
            {
                Info("B10_STALE_CLEANUP failed error=" + ex.GetType().Name + ":" + SafeToken(ex.Message));
            }
        }

        private static Dictionary<string, string> ReadMarkerFile()
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!File.Exists(MarkerPath)) return values;
            string text = File.ReadAllText(MarkerPath);
            string[] lines = text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                int eq = lines[i].IndexOf('=');
                if (eq > 0)
                {
                    values[lines[i].Substring(0, eq)] = lines[i].Substring(eq + 1);
                }
            }

            return values;
        }

        private static string[] ReadCaseOrderOrDefault()
        {
            Dictionary<string, string> marker = ReadMarkerFile();
            return ReadOrderFromMarker(marker);
        }

        private static string[] ReadOrderFromMarker(Dictionary<string, string> marker)
        {
            string raw = MarkerGet(marker, "caseOrder", string.Empty);
            if (string.IsNullOrEmpty(raw))
            {
                return (string[])CaseOrder.Clone();
            }

            string[] parts = raw.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? parts : (string[])CaseOrder.Clone();
        }

        private static string MarkerGet(
            Dictionary<string, string> marker,
            string key,
            string fallback)
        {
            string value;
            return marker != null && marker.TryGetValue(key, out value) && !string.IsNullOrEmpty(value)
                ? value : fallback;
        }

        private static int MarkerInt(Dictionary<string, string> marker, string key, int fallback)
        {
            int value;
            return int.TryParse(MarkerGet(marker, key, string.Empty),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private static string SafeMarkerValue(string value)
        {
            if (string.IsNullOrEmpty(value)) return "UNKNOWN";
            return value.Replace('\r', ' ').Replace('\n', ' ');
        }

        private static string SafeToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return "UNKNOWN";
            StringBuilder sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                sb.Append(char.IsWhiteSpace(c) || c == '=' ? '_' : c);
            }

            return sb.ToString();
        }

        private static string IdText(int id)
        {
            return id >= 0 ? id.ToString(CultureInfo.InvariantCulture) : "UNKNOWN";
        }

        private static string CellText(IntVec3 cell)
        {
            return cell.x.ToString(CultureInfo.InvariantCulture) + ","
                + cell.z.ToString(CultureInfo.InvariantCulture);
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
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        private static void InfoReload(string message)
        {
            Log.Message(ReloadPrefix + message);
        }

        // Called by test-side Harmony prefixes immediately before they throw the dedicated
        // exception. This method must never replace that exception; the prefix rethrows it
        // after this snapshot attempt.
        internal static void OnFaultHit(
            string caseId,
            string point,
            string exceptionType,
            Thing_AsfrLivingStatue statue,
            Comp_MindExpansion core,
            MindExpansionExperienceRequest request)
        {
            try
            {
                CaseContext ctx = current;
                if (ctx == null || !string.Equals(ctx.Case, caseId, StringComparison.Ordinal))
                {
                    return;
                }

                ctx.FaultHit = true;
                ctx.HitExceptionType = exceptionType ?? "UNKNOWN";
                ctx.InjectionPoint = point ?? ctx.InjectionPoint;
                ctx.HitObs = Observe(ctx);
                Info("B10_HIT case=" + caseId + " point=" + point
                    + " exception=" + (exceptionType ?? "UNKNOWN")
                    + " subject=" + IdText(ctx.SubjectId) + " uid=" + SafeToken(ctx.Uid)
                    + " " + ObsToText(ctx.HitObs));
                if (caseId == "F6")
                {
                    Info("B10_HIT_WINDOW case=F6 point=" + point
                        + " writePhase=after-axes-and-daily-before-memory-dedupe"
                        + " axes=" + Get(ctx.HitObs, "axes")
                        + " daily=" + DailyText(ctx.HitObs)
                        + " experienceCount=" + Get(ctx.HitObs, "experienceCount")
                        + " memoryCount=" + Get(ctx.HitObs, "memoryCount")
                        + " dedupeOccurrences=" + Get(ctx.HitObs, "dedupeOccurrences")
                        + " settledKeyOccurrences=" + Get(ctx.HitObs, "settledKeyOccurrences")
                        + " pendingFeedback=" + Get(ctx.HitObs, "pendingFeedback"));
                }
                else if (caseId == "F7")
                {
                    Info("B10_HIT_WINDOW case=F7 point=" + point
                        + " writePhase=after-core-success-and-asfr-settled-before-first-asfr-impression"
                        + " experienceCount=" + Get(ctx.HitObs, "experienceCount")
                        + " memoryCount=" + Get(ctx.HitObs, "memoryCount")
                        + " dedupeOccurrences=" + Get(ctx.HitObs, "dedupeOccurrences")
                        + " settledKeyOccurrences=" + Get(ctx.HitObs, "settledKeyOccurrences")
                        + " pendingFeedback=" + Get(ctx.HitObs, "pendingFeedback")
                        + " asfrImpressionCount=" + Get(ctx.HitObs, "asfrImpressionCount")
                        + " asfrPrimary=" + Get(ctx.HitObs, "asfrPrimary"));
                }
            }
            catch (Exception ex)
            {
                CaseContext ctx = current;
                if (ctx != null)
                {
                    ctx.HitRecordingError = SafeToken(ex.GetType().Name + "_" + ex.Message);
                }
            }
        }

        internal static void OnFaultSnapshotFailure(string caseId, Exception exception)
        {
            CaseContext ctx = current;
            if (ctx != null)
            {
                ctx.HitRecordingError = SafeToken(
                    exception == null ? "null" : exception.GetType().Name + "_" + exception.Message);
            }

            Log.Warning(Prefix + "B10_HIT_RECORD_ERROR case=" + caseId + " error="
                + (ctx != null ? ctx.HitRecordingError : "noCurrentCase"));
        }

        internal static void OnF8SuppressionHit(Pawn owner)
        {
            CaseContext ctx = current;
            if (ctx != null && ctx.Case == "F8" && ctx.F8FirstHitTick < 0)
            {
                ctx.F8FirstHitTick = Now();
            }
        }
    }
}
