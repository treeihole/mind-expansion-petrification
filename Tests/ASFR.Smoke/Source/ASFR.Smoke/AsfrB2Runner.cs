using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
    /// M3.3 B2 opt-in isolation runner. Never active unless BOTH -quicktest and
    /// -me-asfr-smoke and -me-asfr-b2 (live) or -me-asfr-smoke -me-asfr-b2-reload are
    /// passed on the command line inside the sandbox save path. The existing B10/B11/B12
    /// runners are untouched.
    ///
    /// Live:   -quicktest -me-asfr-smoke -me-asfr-b2
    /// Reload: -me-asfr-smoke -me-asfr-b2-reload   (run twice: reload1 verifies the open
    ///         carry survived and performs one real drop; reload2 verifies no replay)
    ///
    /// Evidence class: component/fixture checks inside the real game process. They do not
    /// prove ordinary play or the ordinary work-giver path; see the handoff document.
    /// </summary>
    public static class AsfrB2Runner
    {
        public const string Prefix = "[ASFR-B2] ";
        public const string ReloadPrefix = "[ASFR-B2Reload] ";
        public const string SaveName = "M33_B2";
        public const string MarkerFileName = "M33_B2.marker";

        private const float LiveTimeoutSeconds = 300f;
        private const float ReloadTimeoutSeconds = 240f;
        private const int ReloadWaitTicks = 240;

        public static bool Active;
        private static bool finished;
        private static bool reloadFinished;
        private static int livePhase; // 0 setup+start real whisper jobs, 1 wait real whisper jobs, 2 checks+save+done
        private static int reloadStage; // 1 after live, 2 after reload1
        private static float startReal;
        private static int reloadStartTick;
        private static Map map;
        private static IntVec3 origin;

        // Real JobDriver_WhisperToLivingStatue phase fixtures (complete + cancel)
        private static Pawn whisperJobSpeaker;
        private static Thing_AsfrLivingStatue whisperJobStatue;
        private static Pawn whisperCancelSpeaker;
        private static Thing_AsfrLivingStatue whisperCancelStatue;
        private static int whisperJobStartTick;
        private static bool whisperCancelIssued;

        private static int checkTotal;
        private static int checkOk;
        private static int checkFailed;
        private static readonly List<string> checkFailures = new List<string>();
        private static int reloadCheckTotal;
        private static int reloadCheckOk;
        private static int reloadCheckFailed;
        private static readonly List<string> reloadCheckFailures = new List<string>();
        private static string coldExpectedSummary = string.Empty;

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
                    && SmokeRunner.B2ReloadEnabled
                    && SmokeRunner.IsSandboxSavePathForVisual()
                    && File.Exists(SavePath)
                    && File.Exists(MarkerPath);
            }
            catch
            {
                return false;
            }
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static string B(bool value)
        {
            return value ? "true" : "false";
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        private static void InfoReload(string message)
        {
            Log.Message(ReloadPrefix + message);
        }

        private static void Check(string name, bool ok, string detail = "")
        {
            checkTotal++;
            if (ok)
            {
                checkOk++;
                Log.Message(Prefix + "B2_CHECK name=" + name + " status=PASS");
            }
            else
            {
                checkFailed++;
                string line = name + (string.IsNullOrEmpty(detail) ? string.Empty : "(" + detail + ")");
                checkFailures.Add(line);
                Log.Error(Prefix + "B2_CHECK name=" + name + " status=FAIL detail=" + SafeToken(detail));
            }
        }

        private static void ReloadCheck(string name, bool ok, string detail = "")
        {
            reloadCheckTotal++;
            if (ok)
            {
                reloadCheckOk++;
                Log.Message(ReloadPrefix + "B2_CHECK name=" + name + " status=PASS");
            }
            else
            {
                reloadCheckFailed++;
                string line = name + (string.IsNullOrEmpty(detail) ? string.Empty : "(" + detail + ")");
                reloadCheckFailures.Add(line);
                Log.Error(ReloadPrefix + "B2_CHECK name=" + name + " status=FAIL detail=" + SafeToken(detail));
            }
        }

        public static void Begin()
        {
            Active = true;
            finished = false;
            reloadFinished = false;
            livePhase = 0;
            whisperJobSpeaker = null;
            whisperJobStatue = null;
            whisperCancelSpeaker = null;
            whisperCancelStatue = null;
            whisperJobStartTick = 0;
            whisperCancelIssued = false;
            startReal = Time.realtimeSinceStartup;
            checkTotal = checkOk = checkFailed = 0;
            checkFailures.Clear();
            try
            {
                if (File.Exists(SavePath)) File.Delete(SavePath);
                if (File.Exists(MarkerPath)) File.Delete(MarkerPath);
            }
            catch (Exception ex)
            {
                Log.Warning(Prefix + "stale artifact cleanup failed: " + ex.Message);
            }

            Info("begin save=" + SavePath + " marker=" + MarkerPath);
        }

        public static void Tick()
        {
            if (!Active || finished) return;
            if (Time.realtimeSinceStartup - startReal > LiveTimeoutSeconds)
            {
                Check("live_timeout", false, "phase=" + livePhase);
                FinishLive(false);
                return;
            }

            try
            {
                if (livePhase == 0)
                {
                    map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                    if (map == null || map.mapPawns == null) return;
                    IntVec3 found;
                    origin = CellFinder.TryFindRandomCellNear(map.Center, map, 50,
                        c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map), out found)
                        ? found
                        : map.Center;
                    StartRealWhisperJobFixtures();
                    livePhase = 1;
                    return;
                }

                if (livePhase == 1)
                {
                    int elapsed = Now() - whisperJobStartTick;
                    if (!whisperCancelIssued && elapsed >= 25)
                    {
                        whisperCancelIssued = true;
                        if (whisperCancelSpeaker != null && whisperCancelSpeaker.jobs != null)
                        {
                            whisperCancelSpeaker.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                        }
                    }

                    bool completeDone = whisperJobStatue == null
                        || (whisperJobStatue.CarryLedger != null && whisperJobStatue.CarryLedger.notices.Count >= 1);
                    if (completeDone && whisperCancelIssued && elapsed >= 40)
                    {
                        VerifyRealWhisperJobFixtures();
                        livePhase = 2;
                        RunLiveChecks();
                        FinishLive(SaveColdFixture());
                        return;
                    }

                    if (elapsed > 1500)
                    {
                        VerifyRealWhisperJobFixtures();
                        livePhase = 2;
                        RunLiveChecks();
                        FinishLive(SaveColdFixture());
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(Prefix + "run exception " + ex.GetType().Name + ": " + ex.Message);
                Check("runner_exception", false, ex.GetType().Name + ":" + ex.Message);
                FinishLive(false);
            }
        }

        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void UpdateReload()
        {
            if (Active && !reloadFinished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void FinishLive(bool savedOk)
        {
            if (finished) return;
            finished = true;
            Active = false;
            bool ok = checkFailed == 0 && checkTotal > 0 && savedOk;
            Info("B2_SUMMARY phase=live checksTotal=" + checkTotal + " checksOk=" + checkOk
                + " checksFailed=" + checkFailed + " saved=" + B(savedOk)
                + " failures=" + (checkFailures.Count == 0 ? "none" : SafeToken(string.Join(";", checkFailures.ToArray()))));
            string resultLine = Prefix + "RESULT=" + (ok ? "PASS" : "FAIL");
            if (ok) Log.Message(resultLine); else Log.Error(resultLine);
            SmokeRunner.EndB2();
        }

        private static void FinishReload()
        {
            if (reloadFinished) return;
            reloadFinished = true;
            Active = false;
            bool ok = reloadCheckFailed == 0 && reloadCheckTotal > 0;
            InfoReload("B2_SUMMARY phase=reload stage=" + reloadStage + " checksTotal=" + reloadCheckTotal
                + " checksOk=" + reloadCheckOk + " checksFailed=" + reloadCheckFailed
                + " failures=" + (reloadCheckFailures.Count == 0 ? "none" : SafeToken(string.Join(";", reloadCheckFailures.ToArray()))));
            string resultLine = ReloadPrefix + "RESULT=" + (ok ? "PASS" : "FAIL");
            if (ok) Log.Message(resultLine); else Log.Error(resultLine);
            SmokeRunner.EndB2Reload();
        }

        public static void OnLoadedGame()
        {
            Active = true;
            reloadFinished = false;
            reloadStartTick = Now();
            startReal = Time.realtimeSinceStartup;
            reloadCheckTotal = reloadCheckOk = reloadCheckFailed = 0;
            reloadCheckFailures.Clear();
            Dictionary<string, string> marker = ReadMarkerFile();
            string stage = MarkerGet(marker, "stage", "missing");
            if (stage == "live") reloadStage = 1;
            else if (stage == "reloaded1") reloadStage = 2;
            else reloadStage = 0;
            InfoReload("loaded isolated M3.3 B2 save stage=" + stage + " reloadStage=" + reloadStage);
        }

        public static void TickReload()
        {
            if (!Active || reloadFinished) return;
            if (Time.realtimeSinceStartup - startReal > ReloadTimeoutSeconds)
            {
                ReloadCheck("reload_timeout", false, "stage=" + reloadStage);
                FinishReload();
                return;
            }

            if (Now() - reloadStartTick < ReloadWaitTicks) return;

            try
            {
                if (reloadStage == 1) VerifyReload1();
                else if (reloadStage == 2) VerifyReload2();
                else ReloadCheck("marker_stage_known", false, "stage=" + reloadStage);
            }
            catch (Exception ex)
            {
                Log.Error(ReloadPrefix + "cold read exception " + ex.GetType().Name + ": " + ex.Message);
                ReloadCheck("cold_read_exception", false, ex.GetType().Name + ":" + ex.Message);
            }

            FinishReload();
        }

        // ==================== FIXTURES ====================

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
                allowDowned: false,
                canGeneratePawnRelations: false));
            if (p == null) return null;
            GenSpawn.Spawn(p, cell, map);
            StopPawnJob(p);
            return p;
        }

        private static bool AddVerifiedSocialMemory(Pawn subject, Pawn other, string thoughtDefName)
        {
            if (subject == null || other == null || subject.needs == null || subject.needs.mood == null
                || subject.needs.mood.thoughts == null || subject.needs.mood.thoughts.memories == null)
            {
                return false;
            }

            ThoughtDef def = DefDatabase<ThoughtDef>.GetNamedSilentFail(thoughtDefName);
            if (def == null) return false;
            Thought_MemorySocial mem = ThoughtMaker.MakeThought(def) as Thought_MemorySocial;
            if (mem == null) return false;
            mem.otherPawn = other;
            subject.needs.mood.thoughts.memories.TryGainMemory(mem, other);
            return true;
        }

        private static void StartRealWhisperJobFixtures()
        {
            whisperJobStartTick = Now();
            Pawn subj1 = SpawnFixturePawn("real-whisper-job-subj");
            whisperJobSpeaker = SpawnFixturePawn("real-whisper-job-actor");
            if (subj1 != null && whisperJobSpeaker != null)
            {
                AddVerifiedSocialMemory(subj1, whisperJobSpeaker, "Chitchat");
                whisperJobStatue = MakeStatueFrom(subj1);
                if (whisperJobStatue != null)
                {
                    IntVec3 adj = CellFinder.StandableCellNear(whisperJobStatue.Position, map, 2f);
                    if (adj.IsValid) whisperJobSpeaker.Position = adj;
                    string failReason;
                    Job job = JobDriver_WhisperToLivingStatue.TryCreateJob(whisperJobSpeaker, whisperJobStatue, out failReason);
                    bool ordered = job != null && whisperJobSpeaker.jobs != null
                        && whisperJobSpeaker.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                    Check("real_job_whisper_ordered", ordered, "failReason=" + SafeToken(failReason));
                }
                else
                {
                    Check("real_job_whisper_ordered", false, "statueFailed");
                }
            }
            else
            {
                Check("real_job_whisper_ordered", false, "spawnFailed");
            }

            Pawn subj2 = SpawnFixturePawn("real-whisper-cancel-subj");
            whisperCancelSpeaker = SpawnFixturePawn("real-whisper-cancel-actor");
            if (subj2 != null && whisperCancelSpeaker != null)
            {
                AddVerifiedSocialMemory(subj2, whisperCancelSpeaker, "Chitchat");
                whisperCancelStatue = MakeStatueFrom(subj2);
                if (whisperCancelStatue != null)
                {
                    IntVec3 adj2 = CellFinder.StandableCellNear(whisperCancelStatue.Position, map, 2f);
                    if (adj2.IsValid) whisperCancelSpeaker.Position = adj2;
                    string failReason2;
                    Job job2 = JobDriver_WhisperToLivingStatue.TryCreateJob(whisperCancelSpeaker, whisperCancelStatue, out failReason2);
                    bool ordered2 = job2 != null && whisperCancelSpeaker.jobs != null
                        && whisperCancelSpeaker.jobs.TryTakeOrderedJob(job2, JobTag.Misc);
                    Check("real_job_whisper_cancel_ordered", ordered2, "failReason=" + SafeToken(failReason2));
                }
                else
                {
                    Check("real_job_whisper_cancel_ordered", false, "statueFailed");
                }
            }
            else
            {
                Check("real_job_whisper_cancel_ordered", false, "spawnFailed");
            }
        }

        private static void VerifyRealWhisperJobFixtures()
        {
            bool completeOk = whisperJobStatue != null
                && whisperJobStatue.CarryLedger != null
                && whisperJobStatue.CarryLedger.notices.Count == 1
                && whisperJobStatue.CarryLedger.notices[0].voiceEvidence == (int)AsfrVoiceEvidence.RecognizedVoice
                && whisperJobStatue.PendingExperience.totalCount == 1
                && whisperJobStatue.PendingExperience.buckets.Count == 1
                && whisperJobStatue.PendingExperience.buckets[0].kind == AsfrStatueInteractionKind.Whisper;
            Check("real_job_whisper_completed_end_to_end", completeOk,
                "evidenceClass=real-job notices=" + (whisperJobStatue != null && whisperJobStatue.CarryLedger != null ? whisperJobStatue.CarryLedger.notices.Count : -1)
                + " pending=" + (whisperJobStatue != null ? whisperJobStatue.PendingExperience.totalCount : -1));

            bool cancelOk = whisperCancelStatue != null
                && whisperCancelStatue.CarryLedger != null
                && whisperCancelStatue.CarryLedger.notices.Count == 0
                && whisperCancelStatue.PendingExperience.totalCount == 0;
            Check("real_job_whisper_cancelled_zero_accounting", cancelOk,
                "evidenceClass=real-job notices=" + (whisperCancelStatue != null && whisperCancelStatue.CarryLedger != null ? whisperCancelStatue.CarryLedger.notices.Count : -1)
                + " pending=" + (whisperCancelStatue != null ? whisperCancelStatue.PendingExperience.totalCount : -1));
        }

        private static void StopPawnJob(Pawn p)
        {
            if (p == null) return;
            if (p.jobs != null && p.CurJob != null) p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            if (p.pather != null) p.pather.StopDead();
        }

        private static Pawn SpawnFixturePawn(string role)
        {
            IntVec3 cell;
            Pawn p = null;
            if (CellFinder.TryFindRandomCellNear(origin, map, 20,
                    c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && c.GetFirstPawn(map) == null, out cell))
            {
                p = SpawnAdultAt(cell);
            }

            if (p == null)
            {
                cell = CellFinder.StandableCellNear(origin, map, 18f);
                p = SpawnAdultAt(cell);
            }

            if (p == null) return null;
            MindExpansionApi.ResetExperienceHistory(p);
            return p;
        }

        /// <summary>
        /// Deterministically neutralizes opinion modifiers between a fixture pair (traits,
        /// disfiguring hediffs, direct relations, and social memories) without re-rolling pawns.
        /// </summary>
        private static void NeutralizeOpinionFixturePair(Pawn a, Pawn b)
        {
            Pawn[] pair = new[] { a, b };
            for (int pIdx = 0; pIdx < pair.Length; pIdx++)
            {
                Pawn p = pair[pIdx];
                if (p == null) continue;
                if (p.story != null && p.story.traits != null && p.story.traits.allTraits != null)
                {
                    List<Trait> traits = new List<Trait>(p.story.traits.allTraits);
                    for (int i = 0; i < traits.Count; i++)
                    {
                        p.story.traits.RemoveTrait(traits[i]);
                    }
                }
                if (p.health != null)
                {
                    p.health.RemoveAllHediffs();
                }
                if (p.relations != null)
                {
                    p.relations.ClearAllRelations();
                }
                if (p.needs != null && p.needs.mood != null
                    && p.needs.mood.thoughts != null && p.needs.mood.thoughts.memories != null)
                {
                    p.needs.mood.thoughts.memories.Memories.Clear();
                }
            }
        }

        private static Thing_AsfrLivingStatue MakeStatueFrom(Pawn subject)
        {
            if (subject == null || map == null) return null;
            ThingDef statueDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.LivingStatueDefName);
            if (statueDef == null) return null;
            IntVec3 cell;
            if (!CellFinder.TryFindRandomCellNear(origin, map, 24,
                    c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map), out cell))
            {
                return null;
            }

            Thing_AsfrLivingStatue statue = ThingMaker.MakeThing(statueDef) as Thing_AsfrLivingStatue;
            if (statue == null) return null;
            GenSpawn.Spawn(statue, cell, map, Rot4.South);
            if (!statue.TryAcceptPawn(subject, "MEASFR_Marble", AsfrSolidificationRules.SourceDebugKey, "DiningRoom"))
            {
                statue.Destroy(DestroyMode.Vanish);
                return null;
            }

            return statue;
        }

        private static void TriggerFeedback(Comp_AsfrSocialExperience social)
        {
            try
            {
                social.CompTick();
            }
            catch (Exception ex)
            {
                Log.Warning(Prefix + "feedback tick exception " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // Real vanilla pickup of a SPAWNED statue. The bool TryStartCarry(Thing)
        // overload TryAdds the item directly and fails ("already in another
        // container", owner=Map) while the statue is still spawned on the map;
        // the count overload SplitOffs it out of the map container first (the
        // same entry the M3.1 runner proved in-game on a materialized statue).
        // reserve=false: the fixture pawn has no CurJob to bind a reservation to
        // (a real haul job supplies one); reservation is not asserted here.
        private static bool TryRealPickup(Pawn holder, Thing_AsfrLivingStatue statue)
        {
            if (holder == null || holder.carryTracker == null || statue == null) return false;
            return holder.carryTracker.TryStartCarry(statue, 1, false) == 1
                && holder.carryTracker.CarriedThing == statue;
        }

        // ==================== LIVE COMPONENT CHECKS ====================

        private static void RunLiveChecks()
        {
            SafeCheck("ledger_rules", CheckLedgerRules);
            SafeCheck("handoff_truthful_feedback", CheckHandoffTruthfulFeedback);
            SafeCheck("legacy_stand_sealed_silent", CheckLegacyStandSealedSilent);
            SafeCheck("real_carry_drop", CheckRealCarryDrop);
            SafeCheck("carrier_map_exit_return", CheckCarrierMapExitReturn);
            SafeCheck("real_whisper_bind", CheckRealWhisperBinding);
            SafeCheck("voice_recognition_and_attitude", CheckVoiceRecognitionAndAttitude);
            SafeCheck("impression_conflict_abs_log", CheckImpressionConflictAbsLog);
            SafeCheck("p08_material_boundary", CheckP08MaterialBoundary);
        }

        private static void SafeCheck(string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Check(name + "_exception", false, ex.GetType().Name + ":" + ex.Message);
            }
        }

        private static void CheckLedgerRules()
        {
            var s = new AsfrStatuePendingExperienceSummary();
            bool ok = s.Record(AsfrStatueInteractionKind.Carry, 1001, "H", "carry",
                AsfrPendingContactEvidence.ForCarry(false, "", AsfrSubjectiveTimeFeel.Brief), 1000);
            Check("in_game_carry_ledger", ok && s.HasAny && s.buckets.Count == 1
                && s.buckets[0].kind == AsfrStatueInteractionKind.Carry
                && s.buckets[0].subjectiveTimeFeel == (int)AsfrSubjectiveTimeFeel.Brief
                && s.buckets[0].actorKnowledge == AsfrKnowledgeState.Anonymous);

            var v = new AsfrStatuePendingExperienceSummary();
            v.Record(AsfrStatueInteractionKind.Whisper, 1002, "S", "",
                AsfrPendingContactEvidence.ForVoice(true, "verified_social_interaction:Chitchat"), 2000);
            Check("in_game_recognized_voice_ledger", v.buckets.Count == 1
                && v.buckets[0].voiceEvidence == AsfrVoiceEvidence.RecognizedVoice
                && v.GetPrimaryRecognizedVoiceBucket() != null
                && v.GetPrimaryRecognizedContactBucket() == null);

            // Mixed 0.75 public + 0.55 private ledger + real Core settlement
            var mixed = new AsfrStatuePendingExperienceSummary();
            var publicEvidence = new AsfrPendingContactEvidence
            {
                actorKnowledge = AsfrKnowledgeState.Anonymous,
                locationRisk = AsfrEvidenceState.Yes,
                actualThirdPartyWitness = AsfrEvidenceState.Yes,
                witnessThingId = 5555,
                witnessNameSnapshot = "W",
                witnessKnowledge = AsfrKnowledgeState.Unknown,
                exposureKnowledge = AsfrExposureKnowledge.PerceivedAtTime
            };
            mixed.Record(AsfrStatueInteractionKind.Touch, 1101, "PublicT", "DiningRoom", publicEvidence, 3000);
            mixed.Record(AsfrStatueInteractionKind.Wipe, 1102, "PrivateW", "Bedroom",
                AsfrPendingContactEvidence.ForContactInRoom(null), 3001);
            Check("in_game_mixed_shares_kept", mixed.HasMixedPublicPrivateExposure
                && Math.Abs(mixed.GetPublicExposureShareIntensity() - 0.75f) < 0.0001f
                && Math.Abs(mixed.GetPrivateExposureShareIntensity() - 0.55f) < 0.0001f);

            // Negative control: old single-request algorithm (entire 1.30 as PublicExposure) overcounts.
            float oldS, oldC, oldB;
            MindExpansionExperienceRules.ComputeRawDeltas(MindExpansionExperienceKind.PublicExposure, mixed.GetSettlementIntensity(), true,
                false, 0f, false, 0f, false, 10f, 20f, 0f, 0, MindExpansionTemperament.Default, out oldS, out oldC, out oldB);
            bool oldGapExists = Math.Abs(oldS - 5.2153f) < 0.002f && Math.Abs(oldC - 2.2291f) < 0.002f;
            Info("B2_NEG_CONTROL old_single_request shame=" + oldS.ToString("0.0000", CultureInfo.InvariantCulture)
                + " corruption=" + oldC.ToString("0.0000", CultureInfo.InvariantCulture));
            Check("neg_control_old_single_request_overcounts", oldGapExists);

            // Real Core settlement through ASFR handoff: 0.75 public + 0.55 private -> Shame ~3.8759, Corruption ~1.7807
            Pawn mixOwner = SpawnFixturePawn("mixed-owner");
            if (mixOwner != null)
            {
                Comp_MindExpansion core = mixOwner.GetComp<Comp_MindExpansion>();
                Comp_AsfrSocialExperience social = mixOwner.GetComp<Comp_AsfrSocialExperience>();
                if (core != null && social != null)
                {
                    MindExpansionApi.SetAxis(mixOwner, MindExpansionAxis.Shame, 10f);
                    MindExpansionApi.SetAxis(mixOwner, MindExpansionAxis.Corruption, 20f);
                    MindExpansionApi.SetAxis(mixOwner, MindExpansionAxis.Brainwashing, 0f);
                    MindExpansionApi.ResetExperienceHistory(mixOwner);
                    float expLiveS, expLiveC, expLiveB;
                    MindExpansionExperienceRules.ComputeMixedRawDeltas(0.75f, 0.55f, false, 0f, 10f, 20f, 0f, 0,
                        core.Temperament, out expLiveS, out expLiveC, out expLiveB);
                    float expDefS, expDefC, expDefB;
                    MindExpansionExperienceRules.ComputeMixedRawDeltas(0.75f, 0.55f, false, 0f, 10f, 20f, 0f, 0,
                        MindExpansionTemperament.Default, out expDefS, out expDefC, out expDefB);
                    bool applied = social.ReceiveStatuePendingExperience("B2-MIX-075-055", mixOwner.thingIDNumber, mixed, null);
                    float dShame = core.Shame - 10f;
                    float dCorr = core.Corruption - 20f;
                    float dBw = core.Brainwashing;
                    Info("B2_MIXED_SETTLE sample=0.75+0.55 temperament=" + core.Temperament + " applied=" + B(applied)
                        + " actualShameDelta=" + dShame.ToString("0.0000", CultureInfo.InvariantCulture)
                        + " actualCorrDelta=" + dCorr.ToString("0.0000", CultureInfo.InvariantCulture)
                        + " expectedForPawn=" + expLiveS.ToString("0.0000", CultureInfo.InvariantCulture) + "/" + expLiveC.ToString("0.0000", CultureInfo.InvariantCulture)
                        + " defaultExpected=" + expDefS.ToString("0.0000", CultureInfo.InvariantCulture) + "/" + expDefC.ToString("0.0000", CultureInfo.InvariantCulture));
                    Check("in_game_mixed_settlement_075_055_real_write",
                        applied && Math.Abs(dShame - expLiveS) < 0.002f && Math.Abs(dCorr - expLiveC) < 0.002f && Math.Abs(dBw) < 0.0001f
                        && Math.Abs(expDefS - 3.8759f) < 0.002f && Math.Abs(expDefC - 1.7807f) < 0.002f,
                        "dS=" + dShame.ToString("0.0000", CultureInfo.InvariantCulture) + " dC=" + dCorr.ToString("0.0000", CultureInfo.InvariantCulture));
                }
                else
                {
                    Check("in_game_mixed_settlement_075_055_real_write", false, "compMissing");
                }
            }

            // Equal 0.75 + 0.75 sample
            float eqS, eqC, eqB;
            MindExpansionExperienceRules.ComputeMixedRawDeltas(0.75f, 0.75f, false, 0f, 10f, 20f, 0f, 0,
                MindExpansionTemperament.Default, out eqS, out eqC, out eqB);
            Check("in_game_mixed_075_075_equal",
                Math.Abs(eqS - 4.1912f) < 0.002f && Math.Abs(eqC - 1.9606f) < 0.002f && Math.Abs(eqB) < 0.0001f,
                "eqS=" + eqS.ToString("0.0000", CultureInfo.InvariantCulture) + " eqC=" + eqC.ToString("0.0000", CultureInfo.InvariantCulture));

            // Order-independent cap 4.50 + 1.50 -> 2.25 + 0.75 (6 distinct public Touches + 2 distinct private Touches)
            var capA = new AsfrStatuePendingExperienceSummary();
            for (int i = 0; i < 6; i++)
                capA.Record(AsfrStatueInteractionKind.Touch, 2100 + i, "P" + i, "DiningRoom", publicEvidence, 4000 + i * 10);
            for (int i = 0; i < 2; i++)
                capA.Record(AsfrStatueInteractionKind.Touch, 2200 + i, "R" + i, "Bedroom", AsfrPendingContactEvidence.ForContactInRoom(null), 4100 + i * 10);

            var capB = new AsfrStatuePendingExperienceSummary();
            for (int i = 0; i < 2; i++)
                capB.Record(AsfrStatueInteractionKind.Touch, 2200 + i, "R" + i, "Bedroom", AsfrPendingContactEvidence.ForContactInRoom(null), 4000 + i * 10);
            for (int i = 0; i < 6; i++)
                capB.Record(AsfrStatueInteractionKind.Touch, 2100 + i, "P" + i, "DiningRoom", publicEvidence, 4100 + i * 10);

            Check("in_game_cap_450_150_order_independent",
                Math.Abs(capA.RawPublicExposureIntensity - 4.50f) < 0.001f
                && Math.Abs(capA.RawPrivateExposureIntensity - 1.50f) < 0.001f
                && Math.Abs(capA.GetPublicExposureShareIntensity() - 2.25f) < 0.001f
                && Math.Abs(capA.GetPrivateExposureShareIntensity() - 0.75f) < 0.001f
                && Math.Abs(capB.GetPublicExposureShareIntensity() - 2.25f) < 0.001f
                && Math.Abs(capB.GetPrivateExposureShareIntensity() - 0.75f) < 0.001f,
                "capA=" + capA.GetPublicExposureShareIntensity().ToString("0.00", CultureInfo.InvariantCulture)
                + "+" + capA.GetPrivateExposureShareIntensity().ToString("0.00", CultureInfo.InvariantCulture));
        }

        private static void CheckHandoffTruthfulFeedback()
        {
            // 甲 anonymous touch, 乙 recognised voice, 丙 rescuer: three different people,
            // three different roles, no identity leakage into the touch.
            Pawn owner = SpawnFixturePawn("owner-truth");
            Pawn anonymousTouch = SpawnFixturePawn("anon-touch");
            Pawn speaker = SpawnFixturePawn("speaker");
            Pawn rescuer = SpawnFixturePawn("rescuer");
            Pawn sealedPawn = SpawnFixturePawn("sealed-voice");
            if (owner == null || anonymousTouch == null || speaker == null || rescuer == null || sealedPawn == null)
            {
                Check("handoff_fixture_spawn", false, "pawnSpawnFailed");
                return;
            }

            Comp_AsfrSocialExperience social = owner.GetComp<Comp_AsfrSocialExperience>();
            if (social == null)
            {
                Check("handoff_social_comp", false, "missing");
                return;
            }

            // Deterministically neutralize owner <-> speaker so total OpinionOf is guaranteed
            // inside the Neutral band [-14, 24] before handoff (no random re-rolling).
            NeutralizeOpinionFixturePair(owner, speaker);
            int opinionBeforeHandoff = owner.relations != null ? owner.relations.OpinionOf(speaker) : int.MinValue;
            Check("handoff_speaker_opinion_precondition_neutral",
                opinionBeforeHandoff >= -14 && opinionBeforeHandoff <= 24,
                "ownerId=" + owner.thingIDNumber + " speakerId=" + speaker.thingIDNumber + " opinion=" + opinionBeforeHandoff);

            // A verified prior vocal social interaction (Chitchat) establishes voice familiarity.
            AddVerifiedSocialMemory(sealedPawn, speaker, "Chitchat");
            Thing_AsfrLivingStatue voiceStatue = MakeStatueFrom(sealedPawn);
            if (voiceStatue == null)
            {
                Check("handoff_voice_statue", false, "makeFailed");
                return;
            }

            int now = Now();
            AsfrVoiceNotice notice;
            bool voiceOk = AsfrStatueCarryPerception.RecordWhisperCompleted(
                voiceStatue, speaker, now, out notice);
            Check("handoff_voice_fixture_recorded", voiceOk && notice != null && notice.voiceEvidence == (int)AsfrVoiceEvidence.RecognizedVoice);
            if (!voiceOk) return;

            // A real whisper completion added the voice fragment to that statue's ledger.
            // Add the separate anonymous touch fact to the same snapshot for this handoff.
            AsfrStatuePendingExperienceSummary combined = voiceStatue.PendingExperience.Clone();
            combined.Record(AsfrStatueInteractionKind.Touch, anonymousTouch.thingIDNumber, anonymousTouch.LabelShort, "Bedroom",
                AsfrPendingContactEvidence.ForContactInRoom(null), now + 1);

            int shownBefore = social.StatueFeedbackShownCount;
            bool applied = social.ReceiveStatuePendingExperience(
                "B2-C-TRUTH", owner.thingIDNumber, combined, rescuer);
            Check("handoff_truth_applied", applied);
            TriggerFeedback(social);
            string expected = MindExpansionText.T("MEASFR_StatueFeedback_B2_AnonymousContact")
                + " " + MindExpansionText.T("MEASFR_StatueFeedback_B2_RecognizedVoice", speaker.LabelShort);
            Check("handoff_feedback_mixed_truthful",
                social.StatueFeedbackShownCount == shownBefore + 1
                && string.Equals(social.LastStatueFeedbackText, expected, StringComparison.Ordinal),
                "got=" + SafeToken(social.LastStatueFeedbackText));

            bool foundSpeaker = false;
            bool speakerNotForcedReassured = false;
            string speakerAttitudeName = "none";
            float speakerWeight = -1f;
            bool foundContactTouch = false;
            bool foundRescuer = false;
            for (int i = 0; i < social.Impressions.Count; i++)
            {
                AsfrSocialImpression imp = social.Impressions[i];
                if (imp == null || imp.otherPawn == null) continue;
                if (imp.otherPawn == speaker && imp.role == AsfrImpressionRole.Speaker)
                {
                    foundSpeaker = true;
                    speakerAttitudeName = imp.attitude.ToString();
                    speakerWeight = imp.chitchatWeightFactor;
                    speakerNotForcedReassured = imp.attitude == AsfrSocialAttitude.Neutral
                        && Math.Abs(imp.chitchatWeightFactor - 1.0f) < 0.001f;
                }
                if (imp.otherPawn == anonymousTouch && imp.role == AsfrImpressionRole.Contact) foundContactTouch = true;
                if (imp.otherPawn == rescuer && imp.role == AsfrImpressionRole.Rescuer) foundRescuer = true;
            }

            Info("B2_HANDOFF_SPEAKER ownerId=" + owner.thingIDNumber
                + " speakerId=" + speaker.thingIDNumber
                + " opinionBefore=" + opinionBeforeHandoff
                + " attitude=" + speakerAttitudeName
                + " weight=" + speakerWeight.ToString("F2", CultureInfo.InvariantCulture));
            Check("handoff_roles_do_not_cross", foundSpeaker && foundRescuer && !foundContactTouch,
                "speaker=" + B(foundSpeaker) + " rescuer=" + B(foundRescuer) + " namedAnonymousTouch=" + B(foundContactTouch));
            Check("handoff_speaker_neutral_without_trust_basis", foundSpeaker && speakerNotForcedReassured,
                "ownerId=" + owner.thingIDNumber + " speakerId=" + speaker.thingIDNumber
                + " opinion=" + opinionBeforeHandoff + " attitude=" + speakerAttitudeName
                + " weight=" + speakerWeight.ToString("F2", CultureInfo.InvariantCulture));
            var core = owner.GetComp<Comp_MindExpansion>();
            bool coreWitness = core != null && core.HasActiveSocialImpression(speaker, MindExpansionSocialRole.Witness)
                || core != null && core.HasActiveSocialImpression(rescuer, MindExpansionSocialRole.Witness);
            bool coreGuide = core != null && core.HasActiveSocialImpression(rescuer, MindExpansionSocialRole.Guide);
            Check("handoff_rescue_not_guide", !coreGuide && !coreWitness);
        }

        private static void CheckLegacyStandSealedSilent()
        {
            Pawn subject = SpawnFixturePawn("legacy-subject");
            Pawn visitor = SpawnFixturePawn("legacy-visitor");
            if (subject == null || visitor == null)
            {
                Check("legacy_fixture_spawn", false, "pawnSpawnFailed");
                return;
            }

            if (!AsfrApi.Apply(subject, "MEASFR_Marble", 1f, AsfrSolidificationRules.SourceDebugKey, true))
            {
                Check("legacy_fixture_seal", false, "applyFailed");
                return;
            }

            Hediff_AsfrSolidification solid;
            if (!AsfrApi.TryGet(subject, out solid) || !solid.IsFullySealed)
            {
                Check("legacy_fixture_fully_sealed", false, "notFullySealed");
                return;
            }

            Comp_AsfrSocialExperience social = subject.GetComp<Comp_AsfrSocialExperience>();
            if (social == null)
            {
                Check("legacy_social_comp", false, "missing");
                return;
            }

            int visitsBefore = social.RecentVisits.Count;
            int impressionsBefore = social.Impressions.Count;
            bool admire = social.RecordExperience(visitor, AsfrVisitKind.Admire, null);
            bool dwell = social.RecordExperience(visitor, AsfrVisitKind.DwellWitness, null);
            bool wipe = social.RecordExperience(visitor, AsfrVisitKind.Wipe, null);
            Check("legacy_sealed_silent_no_subjective_record",
                !admire && !dwell && social.RecentVisits.Count == visitsBefore + (wipe ? 1 : 0)
                && social.Impressions.Count == impressionsBefore,
                "admire=" + B(admire) + " dwell=" + B(dwell) + " wipe=" + B(wipe)
                + " impressionsBefore=" + impressionsBefore + " after=" + social.Impressions.Count);
            Check("legacy_sealed_wipe_anonymous_no_named_impression",
                wipe && social.RecentVisits.Count > 0
                && social.RecentVisits[social.RecentVisits.Count - 1].perceived
                && social.RecentVisits[social.RecentVisits.Count - 1].reactionKey == "MEASFR_Social_React_SealedAnonymousContact"
                && social.Impressions.Count == impressionsBefore);

            // B2-Fix 6.5: Unconscious (!CanBeAwake) sealed pawn on legacy stand Wipe MUST record
            // objective visit only (perceived == false, MEASFR_Social_Unperceived, zero impression).
            Pawn unconsciousSubj = SpawnFixturePawn("legacy-unconscious");
            Pawn visitor2 = SpawnFixturePawn("legacy-visitor-2");
            if (unconsciousSubj != null && visitor2 != null
                && AsfrApi.Apply(unconsciousSubj, "MEASFR_Marble", 1f, AsfrSolidificationRules.SourceDebugKey, true))
            {
                unconsciousSubj.health.AddHediff(HediffDefOf.Anesthetic);
                Comp_AsfrSocialExperience unSoc = unconsciousSubj.GetComp<Comp_AsfrSocialExperience>();
                int impBefore2 = unSoc != null ? unSoc.Impressions.Count : 0;
                bool uWipe = unSoc != null && unSoc.RecordExperience(visitor2, AsfrVisitKind.Wipe, null);
                AsfrVisitRecord lastU = unSoc != null && unSoc.RecentVisits.Count > 0
                    ? unSoc.RecentVisits[unSoc.RecentVisits.Count - 1]
                    : null;
                Check("legacy_sealed_unconscious_wipe_not_perceived",
                    uWipe && lastU != null && !lastU.perceived
                    && lastU.reactionKey == "MEASFR_Social_Unperceived"
                    && unSoc.Impressions.Count == impBefore2,
                    "uWipe=" + B(uWipe) + " perceived=" + B(lastU != null && lastU.perceived)
                    + " key=" + (lastU != null ? lastU.reactionKey : "null"));
            }
            else
            {
                Check("legacy_sealed_unconscious_wipe_not_perceived", false, "fixtureFailed");
            }
        }

        private static void CheckRealCarryDrop()
        {
            Pawn subject = SpawnFixturePawn("carry-subject");
            Pawn holder = SpawnFixturePawn("carry-holder");
            if (subject == null || holder == null)
            {
                Check("carry_fixture_spawn", false, "pawnSpawnFailed");
                return;
            }

            Thing_AsfrLivingStatue statue = MakeStatueFrom(subject);
            if (statue == null)
            {
                Check("carry_fixture_statue", false, "makeFailed");
                return;
            }

            bool picked = TryRealPickup(holder, statue);
            Check("real_pickup_recorded_open_segment",
                picked && statue.CarryLedger.HasOpenEpisode
                && statue.CarryLedger.ongoing.holderThingId == holder.thingIDNumber
                && statue.PendingExperience.totalCount == 0,
                "picked=" + B(picked) + " open=" + B(statue.CarryLedger.HasOpenEpisode));
            if (!picked) return;

            Thing dropped;
            bool dropOk = holder.carryTracker.TryDropCarriedThing(holder.Position, ThingPlaceMode.Near, out dropped);
            Check("real_drop_closes_once",
                dropOk && statue.Spawned && !statue.CarryLedger.HasOpenEpisode
                && statue.PendingExperience.totalCount == 1
                && statue.PendingExperience.buckets.Count == 1
                && statue.PendingExperience.buckets[0].kind == AsfrStatueInteractionKind.Carry
                && statue.PendingExperience.buckets[0].actorKnowledge == AsfrKnowledgeState.Anonymous
                && statue.CarryLedger.closedEpisodeCount == 1,
                "dropOk=" + B(dropOk) + " total=" + statue.PendingExperience.totalCount
                + " buckets=" + statue.PendingExperience.buckets.Count
                + " open=" + B(statue.CarryLedger.HasOpenEpisode));
        }

        private static void CheckCarrierMapExitReturn()
        {
            // B2-Fix 6.1: Carried statue is already despawned; carrier leaving map (DeSpawn) MUST
            // close the open carry episode at departure, leave off-map blank, and re-entry opens a
            // fresh episode only on real on-map carry.
            Pawn subject = SpawnFixturePawn("exit-subject");
            Pawn holder = SpawnFixturePawn("exit-holder");
            if (subject == null || holder == null)
            {
                Check("carrier_exit_fixture_spawn", false, "pawnSpawnFailed");
                return;
            }

            IntVec3 returnCell = holder.Position;
            Thing_AsfrLivingStatue statue = MakeStatueFrom(subject);
            if (statue == null || !TryRealPickup(holder, statue))
            {
                Check("carrier_exit_pickup", false, "pickupFailed");
                return;
            }

            int ep1Id = statue.CarryLedger.ongoing.episodeId;
            holder.DeSpawn(DestroyMode.Vanish);
            Check("carrier_exit_closes_open_carry_episode",
                !holder.Spawned
                && !statue.CarryLedger.HasOpenEpisode
                && statue.CarryLedger.closedEpisodeCount == 1
                && statue.PendingExperience.totalCount == 1,
                "open=" + B(statue.CarryLedger.HasOpenEpisode)
                + " closed=" + statue.CarryLedger.closedEpisodeCount
                + " pending=" + statue.PendingExperience.totalCount);

            // Re-enter map (respawningAfterLoad=false) while still holding statue -> new episode opens
            GenSpawn.Spawn(holder, returnCell, map);
            Check("carrier_reentry_opens_fresh_episode",
                holder.Spawned
                && statue.CarryLedger.HasOpenEpisode
                && statue.CarryLedger.ongoing.episodeId != ep1Id
                && statue.PendingExperience.totalCount == 1,
                "open=" + B(statue.CarryLedger.HasOpenEpisode)
                + " epId=" + (statue.CarryLedger.ongoing != null ? statue.CarryLedger.ongoing.episodeId : -1)
                + " ep1=" + ep1Id);

            Thing dropped;
            holder.carryTracker.TryDropCarriedThing(holder.Position, ThingPlaceMode.Near, out dropped);
        }

        private static void CheckRealWhisperBinding()
        {
            Pawn subject = SpawnFixturePawn("whisper-subject");
            Pawn friend = SpawnFixturePawn("whisper-friend");
            Pawn stranger = SpawnFixturePawn("whisper-stranger");
            if (subject == null || friend == null || stranger == null)
            {
                Check("whisper_fixture_spawn", false, "pawnSpawnFailed");
                return;
            }

            AddVerifiedSocialMemory(subject, friend, "Chitchat");
            Thing_AsfrLivingStatue statue = MakeStatueFrom(subject);
            if (statue == null)
            {
                Check("whisper_fixture_statue", false, "makeFailed");
                return;
            }

            int now = Now();
            AsfrVoiceNotice notice;
            bool whisperOk = AsfrStatueCarryPerception.RecordWhisperCompleted(statue, friend, now, out notice);
            Check("real_whisper_recognized_voice",
                whisperOk && notice != null
                && notice.voiceEvidence == (int)AsfrVoiceEvidence.RecognizedVoice
                && statue.PendingExperience.buckets.Count == 1
                && statue.PendingExperience.buckets[0].kind == AsfrStatueInteractionKind.Whisper
                && statue.PendingExperience.buckets[0].actorKnowledge == AsfrKnowledgeState.Recognized,
                "whisperOk=" + B(whisperOk) + " buckets=" + statue.PendingExperience.buckets.Count);
            if (!whisperOk) return;

            bool picked = TryRealPickup(friend, statue);
            Check("whisper_same_actor_pickup_binds",
                picked && statue.CarryLedger.HasOpenEpisode
                && statue.CarryLedger.ongoing.attributed
                && statue.CarryLedger.ongoing.boundNoticeId == notice.noticeId,
                "picked=" + B(picked) + " attributed=" + B(statue.CarryLedger.HasOpenEpisode && statue.CarryLedger.ongoing.attributed));
            if (!picked) return;

            Thing dropped;
            bool dropOk = friend.carryTracker.TryDropCarriedThing(friend.Position, ThingPlaceMode.Near, out dropped);
            Check("whisper_bound_carry_recognized",
                dropOk && statue.PendingExperience.totalCount == 2
                && statue.PendingExperience.buckets[1].kind == AsfrStatueInteractionKind.Carry
                && statue.PendingExperience.buckets[1].actorKnowledge == AsfrKnowledgeState.Recognized
                && statue.PendingExperience.GetPrimaryRecognizedCarrierBucket() != null,
                "dropOk=" + B(dropOk) + " total=" + statue.PendingExperience.totalCount
                + " carrierRecognized=" + B(statue.PendingExperience.GetPrimaryRecognizedCarrierBucket() != null));

            // Stranger's claim never becomes recognition.
            Pawn s2 = SpawnFixturePawn("whisper-subject-2");
            if (s2 == null) { Check("stranger_fixture_subject", false, "spawn failed"); return; }
            Thing_AsfrLivingStatue statue2 = MakeStatueFrom(s2);
            if (statue2 == null) { Check("stranger_fixture_statue", false, "make statue failed"); return; }
            AsfrVoiceNotice strangerNotice;
            bool strangerSpoke = AsfrStatueCarryPerception.RecordWhisperCompleted(statue2, stranger, Now(), out strangerNotice);
            bool strangerPicked = strangerSpoke && TryRealPickup(stranger, statue2);
            Check("stranger_claim_never_grants_recognition",
                strangerSpoke && strangerNotice.voiceEvidence == (int)AsfrVoiceEvidence.HeardOnly
                && strangerPicked && statue2.CarryLedger.HasOpenEpisode && !statue2.CarryLedger.ongoing.attributed);
            if (strangerPicked)
            {
                Thing dropped2;
                stranger.carryTracker.TryDropCarriedThing(stranger.Position, ThingPlaceMode.Near, out dropped2);
            }
        }

        private static void CheckVoiceRecognitionAndAttitude()
        {
            // B2-Fix 6.2 & 6.3: Negative vocal interaction (Insulted) proves familiarity without
            // becoming affection/reassurance; bare OtherPawn / old notice / generalized impression do NOT.
            Pawn subj = SpawnFixturePawn("neg-fam-subj");
            Pawn foe = SpawnFixturePawn("neg-fam-foe");
            Pawn bare = SpawnFixturePawn("bare-mem-pawn");
            if (subj == null || foe == null || bare == null)
            {
                Check("neg_familiarity_fixture", false, "spawnFailed");
                return;
            }

            AddVerifiedSocialMemory(subj, foe, "Insulted");
            // Bare Thought_MemorySocial without verified vocal ThoughtDef must NOT grant recognition.
            // Clean up immediately after probing so RimWorld mood ticks never see a def==null test stub.
            Thought_MemorySocial bareMem = new Thought_MemorySocial { otherPawn = bare };
            subj.needs.mood.thoughts.memories.Memories.Add(bareMem);
            string foeBasis;
            bool foeRec;
            string bareBasis;
            bool bareRec;
            try
            {
                foeRec = AsfrVoiceRecognition.HasPriorVerifiedInteraction(subj, foe, null, Now(), out foeBasis);
                bareRec = AsfrVoiceRecognition.HasPriorVerifiedInteraction(subj, bare, null, Now(), out bareBasis);
            }
            finally
            {
                subj.needs.mood.thoughts.memories.Memories.Remove(bareMem);
            }

            Check("negative_vocal_memory_grants_familiarity",
                foeRec && foeBasis.StartsWith("verified_social_interaction_negative:", StringComparison.Ordinal),
                "rec=" + B(foeRec) + " basis=" + foeBasis);
            Check("bare_otherpawn_memory_rejected_for_voice", !bareRec, "rec=" + B(bareRec) + " basis=" + bareBasis);

            // Attitude separation check (opinion -30 -> Embarrassed 0.50; opinion 0 -> Neutral 1.00; +40 -> Reassured 1.60)
            AsfrSocialAttitude attNeg, attNeu, attPos;
            float wNeg, wNeu, wPos;
            string kNeg, kNeu, kPos;
            Comp_AsfrSocialExperience.EvaluateRecognizedVoiceReactionForOpinion(-30, out attNeg, out wNeg, out kNeg);
            Comp_AsfrSocialExperience.EvaluateRecognizedVoiceReactionForOpinion(0, out attNeu, out wNeu, out kNeu);
            Comp_AsfrSocialExperience.EvaluateRecognizedVoiceReactionForOpinion(40, out attPos, out wPos, out kPos);
            Check("voice_reaction_separates_recognition_from_trust",
                attNeg == AsfrSocialAttitude.Embarrassed && Math.Abs(wNeg - 0.50f) < 0.001f
                && attNeu == AsfrSocialAttitude.Neutral && Math.Abs(wNeu - 1.00f) < 0.001f
                && attPos == AsfrSocialAttitude.Reassured && Math.Abs(wPos - 1.60f) < 0.001f);

            // Exact boundary checks at -15, -14, 24, 25
            AsfrSocialAttitude attM15, attM14, attP24, attP25;
            float wM15, wM14, wP24, wP25;
            string kM15, kM14, kP24, kP25;
            Comp_AsfrSocialExperience.EvaluateRecognizedVoiceReactionForOpinion(-15, out attM15, out wM15, out kM15);
            Comp_AsfrSocialExperience.EvaluateRecognizedVoiceReactionForOpinion(-14, out attM14, out wM14, out kM14);
            Comp_AsfrSocialExperience.EvaluateRecognizedVoiceReactionForOpinion(24, out attP24, out wP24, out kP24);
            Comp_AsfrSocialExperience.EvaluateRecognizedVoiceReactionForOpinion(25, out attP25, out wP25, out kP25);
            Check("voice_reaction_boundary_minus15",
                attM15 == AsfrSocialAttitude.Embarrassed && Math.Abs(wM15 - 0.50f) < 0.001f
                && string.Equals(kM15, "MEASFR_Social_React_RecognizedVoiceUneasy", StringComparison.Ordinal),
                "att=" + attM15 + " w=" + wM15.ToString("F2", CultureInfo.InvariantCulture) + " key=" + kM15);
            Check("voice_reaction_boundary_minus14",
                attM14 == AsfrSocialAttitude.Neutral && Math.Abs(wM14 - 1.00f) < 0.001f
                && string.Equals(kM14, "MEASFR_Social_React_RecognizedVoice", StringComparison.Ordinal),
                "att=" + attM14 + " w=" + wM14.ToString("F2", CultureInfo.InvariantCulture) + " key=" + kM14);
            Check("voice_reaction_boundary_plus24",
                attP24 == AsfrSocialAttitude.Neutral && Math.Abs(wP24 - 1.00f) < 0.001f
                && string.Equals(kP24, "MEASFR_Social_React_RecognizedVoice", StringComparison.Ordinal),
                "att=" + attP24 + " w=" + wP24.ToString("F2", CultureInfo.InvariantCulture) + " key=" + kP24);
            Check("voice_reaction_boundary_plus25",
                attP25 == AsfrSocialAttitude.Reassured && Math.Abs(wP25 - 1.60f) < 0.001f
                && string.Equals(kP25, "MEASFR_Social_React_RecognizedVoiceReassured", StringComparison.Ordinal),
                "att=" + attP25 + " w=" + wP25.ToString("F2", CultureInfo.InvariantCulture) + " key=" + kP25);
        }

        private static void CheckImpressionConflictAbsLog()
        {
            // B2-Fix 6.4: 0.35 avoidance (|ln|=1.0498) MUST beat 1.60 reassurance (|ln|=0.4700).
            Pawn owner = SpawnFixturePawn("imp-owner");
            Pawn other = SpawnFixturePawn("imp-other");
            if (owner == null || other == null)
            {
                Check("impression_conflict_fixture", false, "spawnFailed");
                return;
            }

            int now = Now();
            var list = new List<AsfrSocialImpression>
            {
                new AsfrSocialImpression
                {
                    otherPawn = other,
                    otherLabel = other.LabelShort,
                    role = AsfrImpressionRole.Speaker,
                    attitude = AsfrSocialAttitude.Reassured,
                    chitchatWeightFactor = 1.60f,
                    lastEventTick = now,
                    expiresTick = now + 10000,
                    reasonKey = "MEASFR_Social_React_RecognizedVoiceReassured"
                },
                new AsfrSocialImpression
                {
                    otherPawn = other,
                    otherLabel = other.LabelShort,
                    role = AsfrImpressionRole.Contact,
                    attitude = AsfrSocialAttitude.Embarrassed,
                    chitchatWeightFactor = 0.35f,
                    lastEventTick = now - 10,
                    expiresTick = now + 10000,
                    reasonKey = "MEASFR_Social_React_TouchPublicExposed"
                }
            };
            AsfrSocialImpression best = Comp_AsfrSocialExperience.SelectStrongestActiveImpressionFromList(list, other, now, false);
            Check("impression_avoidance_035_beats_reassured_160",
                best != null && Math.Abs(best.chitchatWeightFactor - 0.35f) < 0.001f && best.role == AsfrImpressionRole.Contact,
                "picked=" + (best != null ? best.chitchatWeightFactor.ToString("0.00", CultureInfo.InvariantCulture) : "null"));

            list.Add(new AsfrSocialImpression
            {
                otherPawn = other,
                otherLabel = other.LabelShort,
                role = AsfrImpressionRole.Witness,
                attitude = AsfrSocialAttitude.Embarrassed,
                chitchatWeightFactor = 0f,
                lastEventTick = now - 100,
                expiresTick = now + 10000,
                reasonKey = "explicit_zero_block"
            });
            AsfrSocialImpression zeroBest = Comp_AsfrSocialExperience.SelectStrongestActiveImpressionFromList(list, other, now, false);
            Check("impression_explicit_zero_block_beats_positive",
                zeroBest != null && zeroBest.chitchatWeightFactor <= 0f && zeroBest.role == AsfrImpressionRole.Witness);
        }

        private static void CheckP08MaterialBoundary()
        {
            Pawn subject = SpawnFixturePawn("p08-subject");
            if (subject == null) { Check("p08_fixture_subject", false, "spawn failed"); return; }
            Thing_AsfrLivingStatue statue = MakeStatueFrom(subject);
            if (statue == null) { Check("p08_fixture_statue", false, "make statue failed"); return; }
            string materialLabel = MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(statue.MaterialDefName));
            string objectiveLabel = statue.LabelNoCount ?? string.Empty;
            Check("p08_objective_shows_real_material",
                !string.IsNullOrEmpty(materialLabel) && objectiveLabel.Contains(materialLabel),
                "label=" + SafeToken(objectiveLabel));

            var summary = new AsfrStatuePendingExperienceSummary();
            summary.Record(AsfrStatueInteractionKind.Touch, 7001, "T", "Bedroom",
                AsfrPendingContactEvidence.ForContactInRoom(null), 7000);
            Pawn owner = SpawnFixturePawn("p08-owner");
            if (owner == null) { Check("p08_fixture_owner", false, "spawn failed"); return; }
            Comp_AsfrSocialExperience social = owner.GetComp<Comp_AsfrSocialExperience>();
            if (social == null) { Check("p08_fixture_social", false, "comp missing"); return; }
            social.ReceiveStatuePendingExperience("B2-P08", owner.thingIDNumber, summary, null);
            TriggerFeedback(social);
            string text = social.LastStatueFeedbackText ?? string.Empty;
            Check("p08_unknown_material_not_named_in_subjective_feedback",
                text.Length > 0 && !text.Contains(materialLabel)
                && summary.buckets[0].subjectMaterialKnowledge == AsfrEvidenceState.Unknown);
            Info("P08_CANDIDATES not_implemented_in_B2 (no preference/visitor-candidate entry; no weight/balance touched)");
        }

        // ==================== COLD READ ====================

        private static bool SaveColdFixture()
        {
            try
            {
                if (!SmokeRunner.IsSandboxSavePathForVisual())
                {
                    Check("cold_sandbox_path", false, "notSandbox");
                    return false;
                }

                Pawn subject = SpawnFixturePawn("cold-subject");
                Pawn holder = SpawnFixturePawn("cold-holder");
                if (subject == null || holder == null)
                {
                    Check("cold_fixture_spawn", false, "pawnSpawnFailed");
                    return false;
                }

                Thing_AsfrLivingStatue statue = MakeStatueFrom(subject);
                if (statue == null)
                {
                    Check("cold_fixture_statue", false, "makeFailed");
                    return false;
                }

                bool picked = TryRealPickup(holder, statue);
                Check("cold_fixture_pickup", picked && statue.CarryLedger.HasOpenEpisode,
                    "picked=" + B(picked) + " open=" + B(statue.CarryLedger.HasOpenEpisode));
                if (!picked) return false;
                // Keep the holder standing still while the save is loaded in the next process.
                try
                {
                    if (holder.drafter != null) holder.drafter.Drafted = true;
                    if (holder.jobs != null) holder.jobs.StopAll();
                    if (holder.workSettings != null)
                    {
                        holder.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                        foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                        {
                            if (wt != null && wt.visible) holder.workSettings.SetPriority(wt, 0);
                        }
                    }
                }
                catch (Exception freezeError)
                {
                    Log.Warning(Prefix + "freeze holder warning: " + freezeError.Message);
                }

                StringBuilder sb = new StringBuilder();
                AppendMarker(sb, "stage", "live");
                AppendMarker(sb, "coldUid", statue.StatueUid ?? string.Empty);
                AppendMarker(sb, "coldHolderId", holder.thingIDNumber.ToString(CultureInfo.InvariantCulture));
                AppendMarker(sb, "coldEpisodeId", statue.CarryLedger.ongoing.episodeId.ToString(CultureInfo.InvariantCulture));
                AppendMarker(sb, "coldPendingBefore", statue.PendingExperience.totalCount.ToString(CultureInfo.InvariantCulture));
                AppendMarker(sb, "coldClosedBefore", statue.CarryLedger.closedEpisodeCount.ToString(CultureInfo.InvariantCulture));
                AppendMarker(sb, "liveChecksFailed", checkFailed.ToString(CultureInfo.InvariantCulture));
                File.WriteAllText(MarkerPath, sb.ToString());

                GameDataSaveLoader.SaveGame(SaveName);
                Info("B2_COLD_FIXTURE uid=" + statue.StatueUid + " holder=" + holder.thingIDNumber
                    + " episodeId=" + statue.CarryLedger.ongoing.episodeId
                    + " pendingBefore=" + statue.PendingExperience.totalCount
                    + " saved=true");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(Prefix + "B2_COLD_FIXTURE_FAILED " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        private static Thing_AsfrLivingStatue FindStatueByUid(string uid)
        {
            if (map == null || string.IsNullOrEmpty(uid)) return null;
            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(map);
            for (int i = 0; i < statues.Count; i++)
            {
                Thing_AsfrLivingStatue s = statues[i];
                if (s != null && string.Equals(s.StatueUid, uid, StringComparison.Ordinal)) return s;
            }

            return null;
        }

        private static Pawn FindSpawnedPawn(int id)
        {
            if (map == null || map.mapPawns == null) return null;
            IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                if (pawns[i] != null && pawns[i].thingIDNumber == id) return pawns[i];
            }

            return null;
        }

        private static void VerifyReload1()
        {
            Dictionary<string, string> marker = ReadMarkerFile();
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null)
            {
                ReloadCheck("reload_map_present", false, "noMap");
                return;
            }

            string uid = MarkerGet(marker, "coldUid", string.Empty);
            int holderId = MarkerInt(marker, "coldHolderId", -1);
            int episodeId = MarkerInt(marker, "coldEpisodeId", -1);
            int pendingBefore = MarkerInt(marker, "coldPendingBefore", -1);

            // FindStatueByUid gets statues spawned on the map; the carried statue is NOT
            // spawned. Locate it through the holder's carryTracker instead.
            Pawn holder = FindSpawnedPawn(holderId);
            ReloadCheck("reload_holder_present", holder != null, "holderId=" + holderId);
            if (holder == null) return;
            Thing_AsfrLivingStatue statue = holder.carryTracker.CarriedThing as Thing_AsfrLivingStatue;
            ReloadCheck("reload_statue_still_carried_by_same_holder",
                statue != null && string.Equals(statue.StatueUid, uid, StringComparison.Ordinal),
                "uid=" + uid);
            if (statue == null) return;

            ReloadCheck("reload_open_segment_survived_cold_read",
                statue.CarryLedger.HasOpenEpisode
                && statue.CarryLedger.ongoing.episodeId == episodeId
                && statue.CarryLedger.ongoing.holderThingId == holderId,
                "open=" + B(statue.CarryLedger.HasOpenEpisode)
                + " episodeId=" + statue.CarryLedger.ongoing.episodeId + " expected=" + episodeId);
            ReloadCheck("reload_no_fragment_added_on_load",
                statue.PendingExperience.totalCount == pendingBefore,
                "total=" + statue.PendingExperience.totalCount + " expected=" + pendingBefore);

            Thing dropped;
            bool dropOk = holder.carryTracker.TryDropCarriedThing(holder.Position, ThingPlaceMode.Near, out dropped);
            ReloadCheck("reload_real_drop_succeeds", dropOk && statue.Spawned, "dropOk=" + B(dropOk));
            ReloadCheck("reload_drop_closes_same_segment_once",
                !statue.CarryLedger.HasOpenEpisode
                && statue.CarryLedger.closedEpisodeCount == 1
                && statue.PendingExperience.totalCount == pendingBefore + 1
                && statue.PendingExperience.buckets.Count > 0
                && statue.PendingExperience.buckets[statue.PendingExperience.buckets.Count - 1].kind == AsfrStatueInteractionKind.Carry,
                "total=" + statue.PendingExperience.totalCount + " expected=" + (pendingBefore + 1)
                + " closed=" + statue.CarryLedger.closedEpisodeCount);
            // Keep idle colonists from hauling the cold-read fixture before the second load.
            try
            {
                CompForbiddable forbiddable = statue.TryGetComp<CompForbiddable>();
                if (forbiddable != null) forbiddable.Forbidden = true;
            }
            catch (Exception forbidError)
            {
                Log.Warning(ReloadPrefix + "forbid warning: " + forbidError.Message);
            }

            // Save again for reload2: the marker records the post-drop counts only.
            StringBuilder sb = new StringBuilder();
            AppendMarker(sb, "stage", "reloaded1");
            AppendMarker(sb, "coldUid", statue.StatueUid ?? string.Empty);
            AppendMarker(sb, "coldHolderId", holderId.ToString(CultureInfo.InvariantCulture));
            AppendMarker(sb, "coldPendingAfterDrop", statue.PendingExperience.totalCount.ToString(CultureInfo.InvariantCulture));
            AppendMarker(sb, "coldClosedAfterDrop", statue.CarryLedger.closedEpisodeCount.ToString(CultureInfo.InvariantCulture));
            AppendMarker(sb, "reload1ChecksFailed", reloadCheckFailed.ToString(CultureInfo.InvariantCulture));
            File.WriteAllText(MarkerPath, sb.ToString());
            try
            {
                GameDataSaveLoader.SaveGame(SaveName);
                InfoReload("saved stage=reloaded1 total=" + statue.PendingExperience.totalCount);
            }
            catch (Exception ex)
            {
                ReloadCheck("reload1_resave", false, ex.GetType().Name + ":" + ex.Message);
            }
        }

        private static void VerifyReload2()
        {
            Dictionary<string, string> marker = ReadMarkerFile();
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null)
            {
                ReloadCheck("reload2_map_present", false, "noMap");
                return;
            }

            string uid = MarkerGet(marker, "coldUid", string.Empty);
            int pendingAfterDrop = MarkerInt(marker, "coldPendingAfterDrop", -1);
            int closedAfterDrop = MarkerInt(marker, "coldClosedAfterDrop", -1);
            Thing_AsfrLivingStatue statue = FindStatueByUid(uid);
            ReloadCheck("reload2_statue_present", statue != null, "uid=" + uid);
            if (statue == null) return;
            ReloadCheck("reload2_no_replay_no_new_fragment",
                statue.PendingExperience.totalCount == pendingAfterDrop
                && statue.CarryLedger.closedEpisodeCount == closedAfterDrop
                && !statue.CarryLedger.HasOpenEpisode,
                "total=" + statue.PendingExperience.totalCount + " expected=" + pendingAfterDrop
                + " closed=" + statue.CarryLedger.closedEpisodeCount + " expected " + closedAfterDrop);
        }

        // ==================== MARKER IO ====================

        private static string SafeToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Replace('\r', '_').Replace('\n', '_').Replace(' ', '_');
        }

        private static void AppendMarker(StringBuilder sb, string key, string value)
        {
            sb.Append(key).Append('=').Append(SafeToken(value)).Append('\n');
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
                    int idx = line != null ? line.IndexOf('=') : -1;
                    if (idx <= 0) continue;
                    d[line.Substring(0, idx).Trim()] = line.Substring(idx + 1).Trim();
                }
            }
            catch
            {
            }

            return d;
        }

        private static string MarkerGet(Dictionary<string, string> marker, string key, string fallback)
        {
            string v;
            return marker != null && marker.TryGetValue(key, out v) && v != null ? v : fallback;
        }

        private static int MarkerInt(Dictionary<string, string> marker, string key, int fallback)
        {
            int v;
            string s = MarkerGet(marker, key, string.Empty);
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }
}
