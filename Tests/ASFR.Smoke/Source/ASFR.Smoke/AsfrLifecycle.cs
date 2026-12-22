using System;
using System.Globalization;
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
    public static class AsfrLifecycleRunner
    {
        public const string Prefix = "[ASFR-Lifecycle] ";
        private const int SelectionTimeoutTicks = 600;
        private const int Sub1TimeoutTicks = 600;
        private const int PostRemoveTimeoutTicks = 120;
        private const int Sub2SealTimeoutTicks = 600;
        private const int RecoveryTimeoutTicks = 20000;
        private const int SettleTimeoutTicks = 120;
        private const float OverallTimeoutSeconds = 420f;
        private static readonly int[] PostOffsets = { 1, 10, 60 };

        public static bool Active;
        public static bool HealthProbeAvailable;

        private static Phase phase;
        private static Pawn pawn;
        private static Pawn_HealthTracker targetHealth;
        private static Comp_MindExpansion comp;
        private static FieldInfo ownedWaitField;
        private static Thing catalyst;
        private static int sealedCount;
        private static int historyAtStart = -1;
        private static int selectionNextTick;
        private static int phaseStartTick;
        private static int downedStableTicks;
        private static int removeTick;
        private static int postIndex;
        private static int recoveryStartTick;
        private static int settleStartTick;
        private static float flowStartReal;
        private static float recoveryStartSeverity;
        private static float previousRecoverySeverity;
        private static int recoverySealCount;
        private static int sub1SealBefore;
        private static int sub1SealAfter;
        private static int sub2SealBefore;
        private static int sub2SealAfter;
        private static int sub2HistoryBefore = -1;
        private static int historyBeforeRecontact = -1;
        private static int historyAfterRecontact = -1;
        private static bool trackJobs;
        private static string lastJobSignature;
        private static bool waitingForHealthCallback;
        private static bool healthCallbackCaptured;
        private static bool hasPreRemove;
        private static bool hasHealthCallback;
        private static bool hasRemoveReturned;
        private static bool hasPost1;
        private static bool hasPost10;
        private static bool hasPost60;
        private static JobSnapshot preRemove;
        private static JobSnapshot healthCallback;
        private static JobSnapshot removeReturned;
        private static JobSnapshot post1;
        private static JobSnapshot post10;
        private static JobSnapshot post60;
        private static bool midSampled;
        private static bool nearSampled;
        private static bool sub1Failure;
        private static string sub1FailStep = "(none)";
        private static string sub1FailReason = "(none)";
        private static bool sub2Failure;
        private static string sub2FailStep = "(none)";
        private static string sub2FailReason = "(none)";
        private static string sub1Result = "SKIP";
        private static string sub1Reason = "not started";
        private static string sub2Result = "SKIP";
        private static string sub2Reason = "not started";
        private static bool sub1Reported;
        private static bool sub2Reported;
        private static bool finished;
        private static bool hasBaseCapacities;
        private static float baseMoving;
        private static float baseManipulation;
        private static float baseTalking;
        private static float baseConsciousness;

        private enum Phase
        {
            SelectPawn,
            Sub1WaitDowned,
            Sub1PostRemove,
            Sub1ManualOff,
            Sub2Prepare,
            Sub2WaitDowned,
            Sub2Recovery,
            Sub2Settle,
            Sub2Recontact,
            Done
        }

        private struct JobSnapshot
        {
            public bool Downed;
            public bool Manual;
            public bool Restricted;
            public bool Lucid;
            public bool NullJob;
            public bool OwnedWait;
            public bool StaleDowned;
            public bool LegalOther;
            public bool Illegal;
            public string JobDef;
            public int JobId;
            public bool PlayerForced;
            public int OwnedWaitId;
        }

        public static void Begin()
        {
            if (Active)
            {
                return;
            }

            Active = true;
            finished = false;
            pawn = null;
            targetHealth = null;
            comp = null;
            catalyst = null;
            sealedCount = 0;
            historyAtStart = -1;
            historyBeforeRecontact = -1;
            historyAfterRecontact = -1;
            sub2HistoryBefore = -1;
            sub1Failure = false;
            sub2Failure = false;
            sub1FailStep = "(none)";
            sub1FailReason = "(none)";
            sub2FailStep = "(none)";
            sub2FailReason = "(none)";
            sub1Result = "SKIP";
            sub1Reason = "not started";
            sub2Result = "SKIP";
            sub2Reason = "not started";
            sub1Reported = false;
            sub2Reported = false;
            trackJobs = false;
            waitingForHealthCallback = false;
            healthCallbackCaptured = false;
            hasPreRemove = false;
            hasHealthCallback = false;
            hasRemoveReturned = false;
            hasPost1 = false;
            hasPost10 = false;
            hasPost60 = false;
            hasBaseCapacities = false;
            ownedWaitField = AccessTools.Field(typeof(Comp_MindExpansion), "ownedWaitJobId");
            flowStartReal = Time.realtimeSinceStartup;
            phase = Phase.SelectPawn;
            phaseStartTick = Now();
            selectionNextTick = Now();
            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }

            Info("begin healthProbe=" + HealthProbeAvailable
                + " ownedWaitField=" + (ownedWaitField != null));
            if (!HealthProbeAvailable)
            {
                Info("GAP healthCallbackProbe=unavailable; post-removal samples will still be recorded");
            }

            if (ownedWaitField == null)
            {
                Info("GAP ownedWaitJobId=unavailable; ownership cannot be proven");
            }
        }

        public static void Tick()
        {
            if (!Active || finished)
            {
                return;
            }

            int now = Now();
            if (now < 0)
            {
                return;
            }

            if (trackJobs && pawn != null)
            {
                TrackJobChange(now);
            }

            try
            {
                switch (phase)
                {
                    case Phase.SelectPawn:
                        TickSelect(now);
                        break;
                    case Phase.Sub1WaitDowned:
                        TickSub1WaitDowned(now);
                        break;
                    case Phase.Sub1PostRemove:
                        TickSub1PostRemove(now);
                        break;
                    case Phase.Sub1ManualOff:
                        TickSub1ManualOff(now);
                        break;
                    case Phase.Sub2Prepare:
                        TickSub2Prepare(now);
                        break;
                    case Phase.Sub2WaitDowned:
                        TickSub2WaitDowned(now);
                        break;
                    case Phase.Sub2Recovery:
                        TickSub2Recovery(now);
                        break;
                    case Phase.Sub2Settle:
                        TickSub2Settle(now);
                        break;
                    case Phase.Sub2Recontact:
                        TickSub2Recontact(now);
                        break;
                    case Phase.Done:
                        break;
                }
            }
            catch (Exception ex)
            {
                HandleException(ex);
            }
        }

        public static void Update()
        {
            if (!Active || finished)
            {
                return;
            }

            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }

            if (Time.realtimeSinceStartup - flowStartReal > OverallTimeoutSeconds)
            {
                HandleOverallTimeout();
            }
        }

        public static void OnHealthStateChange(Pawn_HealthTracker changedHealth)
        {
            if (!Active
                || finished
                || !waitingForHealthCallback
                || healthCallbackCaptured
                || changedHealth == null
                || changedHealth != targetHealth)
            {
                return;
            }

            healthCallbackCaptured = true;
            hasHealthCallback = true;
            healthCallback = Snapshot();
            LogSnapshot("sub1.healthCallbackEnd", healthCallback, -1);
        }

        private static void TickSelect(int now)
        {
            if (now - phaseStartTick > SelectionTimeoutTicks)
            {
                sub1Result = "SKIP";
                sub1Reason = "no eligible pawn within selection timeout";
                sub2Result = "SKIP";
                sub2Reason = "no eligible pawn within selection timeout";
                Finish();
                return;
            }

            if (now < selectionNextTick)
            {
                return;
            }

            selectionNextTick = now + 10;
            Pawn found = SmokeRunner.FindPawnForLifecycle();
            if (found == null)
            {
                return;
            }

            pawn = found;
            targetHealth = pawn.health;
            comp = pawn.GetComp<Comp_MindExpansion>();
            if (comp == null)
            {
                sub1Result = "SKIP";
                sub1Reason = "selected pawn has no Comp_MindExpansion";
                sub2Result = "SKIP";
                sub2Reason = "selected pawn has no Comp_MindExpansion";
                Finish();
                return;
            }

            MindExpansionEvents.OnSurfaceSealed += OnSurfaceSealed;
            baseMoving = Level(PawnCapacityDefOf.Moving);
            baseManipulation = Level(PawnCapacityDefOf.Manipulation);
            baseTalking = Level(PawnCapacityDefOf.Talking);
            baseConsciousness = Level(PawnCapacityDefOf.Consciousness);
            hasBaseCapacities = true;
            historyAtStart = RecordCount();
            Info("selected " + pawn.LabelShort
                + " tick=" + now
                + " moving=" + F(baseMoving)
                + " manipulation=" + F(baseManipulation)
                + " talking=" + F(baseTalking)
                + " consciousness=" + F(baseConsciousness)
                + " history=" + historyAtStart
                + " manual=" + comp.IsManualLucidObserver
                + " restricted=" + comp.IsActionRestricted);

            bool manual = MindExpansionApi.SetLucidObserver(pawn, true);
            sub1SealBefore = sealedCount;
            bool applied = AsfrApi.Apply(
                pawn,
                AsfrSolidificationRules.DefaultMaterialDefName,
                1.00f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            sub1SealAfter = sealedCount;
            Info("sub1.started manualOn=" + manual
                + " applied=" + applied
                + " sealBefore=" + sub1SealBefore
                + " sealAfter=" + sub1SealAfter
                + " sealDelta=" + (sub1SealAfter - sub1SealBefore));
            if (!manual || !applied)
            {
                FailSub1(
                    "sub1.apply",
                    "manualOn=" + manual + " applied=" + applied,
                    Snapshot());
                EnterSub1ManualOff(now);
                return;
            }

            phase = Phase.Sub1WaitDowned;
            phaseStartTick = now;
            downedStableTicks = 0;
        }

        private static void TickSub1WaitDowned(int now)
        {
            if (now - phaseStartTick > Sub1TimeoutTicks)
            {
                FailSub1("sub1.awaitDowned", "timeout", Snapshot());
                EnterSub1ManualOff(now);
                return;
            }

            if (!pawn.Downed)
            {
                downedStableTicks = 0;
                return;
            }

            downedStableTicks++;
            if (downedStableTicks < 10)
            {
                return;
            }

            preRemove = Snapshot();
            hasPreRemove = true;
            LogSnapshot("sub1.preRemove", preRemove, -1);
            trackJobs = true;
            lastJobSignature = JobSignature(preRemove);
            waitingForHealthCallback = true;
            healthCallbackCaptured = false;
            bool removed = AsfrApi.Remove(pawn);
            waitingForHealthCallback = false;
            removeTick = now;
            postIndex = 0;
            phase = Phase.Sub1PostRemove;
            phaseStartTick = now;
            removeReturned = Snapshot();
            hasRemoveReturned = true;
            LogSnapshot("sub1.removeReturned removed=" + removed, removeReturned, 0);
            TrackJobChange(now);
            if (!removed)
            {
                FailSub1(
                    "sub1.remove",
                    "AsfrApi.Remove returned false; healthCallbackCaptured="
                    + healthCallbackCaptured,
                    removeReturned);
                EnterSub1ManualOff(now);
                return;
            }

            if (!healthCallbackCaptured)
            {
                Info("GAP healthCallbackEnd=notCaptured");
            }
        }

        private static void TickSub1PostRemove(int now)
        {
            int elapsed = now - removeTick;
            while (postIndex < PostOffsets.Length && elapsed >= PostOffsets[postIndex])
            {
                int expected = PostOffsets[postIndex];
                JobSnapshot snapshot = Snapshot();
                if (postIndex == 0)
                {
                    post1 = snapshot;
                    hasPost1 = true;
                    LogSnapshot("sub1.post" + expected, snapshot, elapsed);
                }
                else if (postIndex == 1)
                {
                    post10 = snapshot;
                    hasPost10 = true;
                    LogSnapshot("sub1.post" + expected, snapshot, elapsed);
                }
                else
                {
                    post60 = snapshot;
                    hasPost60 = true;
                    LogSnapshot("sub1.post" + expected, snapshot, elapsed);
                }

                postIndex++;
            }

            if (postIndex >= PostOffsets.Length)
            {
                EnterSub1ManualOff(now);
                return;
            }

            if (elapsed > PostRemoveTimeoutTicks)
            {
                FailSub1("sub1.postSamples", "timeout elapsed=" + elapsed, Snapshot());
                EnterSub1ManualOff(now);
            }
        }

        private static void EnterSub1ManualOff(int now)
        {
            phase = Phase.Sub1ManualOff;
            phaseStartTick = now;
        }

        private static void TickSub1ManualOff(int now)
        {
            Hediff_AsfrSolidification leftover;
            if (AsfrApi.TryGet(pawn, out leftover))
            {
                bool cleanupRemoved = AsfrApi.Remove(pawn);
                Info("sub1.cleanupRemove present=true removed=" + cleanupRemoved);
                if (!cleanupRemoved)
                {
                    FailSub1("sub1.cleanupRemove", "AsfrApi.Remove failed", Snapshot());
                }
            }

            JobSnapshot before = Snapshot();
            bool off = MindExpansionApi.SetLucidObserver(pawn, false);
            JobSnapshot after = Snapshot();
            bool manualCleared = !comp.IsManualLucidObserver && !comp.IsLucidObserver;
            bool releaseOkay;
            if (before.OwnedWait)
            {
                releaseOkay = off
                    && after.JobId != before.JobId
                    && after.OwnedWaitId == 0;
            }
            else if (before.LegalOther && !before.NullJob)
            {
                releaseOkay = off
                    && after.JobId == before.JobId
                    && after.PlayerForced == before.PlayerForced;
            }
            else
            {
                releaseOkay = off;
            }

            Info("sub1.manualOff off=" + off
                + " manualCleared=" + manualCleared
                + " releaseOkay=" + releaseOkay
                + " before=" + SnapshotText(before)
                + " after=" + SnapshotText(after));
            if (!off || !manualCleared || !releaseOkay)
            {
                FailSub1(
                    "sub1.manualOff",
                    "off=" + off + " manualCleared=" + manualCleared
                    + " releaseOkay=" + releaseOkay,
                    after);
            }

            EvaluateSub1();
            ReportSub1();
            trackJobs = false;

            bool asfrStillPresent = AsfrApi.TryGet(pawn, out leftover);
            if (asfrStillPresent)
            {
                bool cleaned = AsfrApi.Remove(pawn);
                Info("sub1.safeCleanup present=true removed=" + cleaned);
                if (!cleaned)
                {
                    sub2Result = "SKIP";
                    sub2Reason = "sub1 cleanup could not remove solidification";
                    Finish();
                    return;
                }
            }

            bool safe = !comp.IsManualLucidObserver
                && !comp.IsLucidObserver
                && !comp.IsActionRestricted
                && !AsfrApi.TryGet(pawn, out leftover);
            if (!safe)
            {
                sub2Result = "SKIP";
                sub2Reason = "sub1 restrictions were not safely cleared"
                    + " manual=" + comp.IsManualLucidObserver
                    + " lucid=" + comp.IsLucidObserver
                    + " restricted=" + comp.IsActionRestricted;
                Finish();
                return;
            }

            phase = Phase.Sub2Prepare;
            phaseStartTick = now;
            Info("sub1.complete continueSub2=true");
        }

        private static void EvaluateSub1()
        {
            Info("sub1.observations preRemove=" + hasPreRemove
                + " healthCallback=" + hasHealthCallback
                + " removeReturned=" + hasRemoveReturned
                + " post1=" + hasPost1
                + " post10=" + hasPost10
                + " post60=" + hasPost60);
            if (sub1Failure)
            {
                sub1Result = "FAIL";
                sub1Reason = sub1FailStep + ": " + sub1FailReason;
                return;
            }

            if (ownedWaitField == null)
            {
                sub1Result = "SKIP";
                sub1Reason = "GAP ownedWaitJobId unavailable";
                return;
            }

            if (!hasPost10 || !hasPost60)
            {
                FailSub1("sub1.evaluate", "missing post samples", Snapshot());
                sub1Result = "FAIL";
                sub1Reason = sub1FailStep + ": " + sub1FailReason;
                return;
            }

            if (post1.Illegal || post10.Illegal || post60.Illegal)
            {
                FailSub1("sub1.post", "illegal job under manual restriction", post10);
                sub1Result = "FAIL";
                sub1Reason = "illegal job under manual restriction";
                return;
            }

            if (post1.LegalOther || post10.LegalOther || post60.LegalOther)
            {
                sub1Result = "SKIP";
                sub1Reason = "legal other activity observed; preserved";
                return;
            }

            if (post10.Downed || post60.Downed)
            {
                sub1Result = "SKIP";
                sub1Reason = "pawn not standing at post samples";
                return;
            }

            if (post10.NullJob || post60.NullJob)
            {
                FailSub1("sub1.post", "persistent empty job at post samples", post10);
                sub1Result = "FAIL";
                sub1Reason = "persistent empty job at post samples";
                return;
            }

            if (post10.StaleDowned || post60.StaleDowned)
            {
                FailSub1("sub1.post", "stale Wait_Downed after standing", post60);
                sub1Result = "FAIL";
                sub1Reason = "stale Wait_Downed after standing";
                return;
            }

            if (post10.OwnedWait && post60.OwnedWait)
            {
                sub1Result = "PASS";
                sub1Reason = "owned Wait held at +10 and +60";
                if (!healthCallbackCaptured)
                {
                    sub1Reason += "; GAP healthCallbackEnd=notCaptured";
                }

                return;
            }

            FailSub1("sub1.post", "final job is not the owned Wait", post60);
            sub1Result = "FAIL";
            sub1Reason = "final job is not the owned Wait";
        }

        private static void TickSub2Prepare(int now)
        {
            if (now - phaseStartTick < 5)
            {
                return;
            }

            if (AsfrApi.TryGet(pawn, out Hediff_AsfrSolidification residual))
            {
                bool removed = AsfrApi.Remove(pawn);
                Info("sub2.prepare residual=true removed=" + removed);
                if (!removed)
                {
                    sub2Result = "SKIP";
                    sub2Reason = "residual solidification could not be removed before subtest 2";
                    Finish();
                    return;
                }
            }

            sub2SealBefore = sealedCount;
            sub2HistoryBefore = RecordCount();
            bool applied = AsfrApi.Apply(
                pawn,
                AsfrSolidificationRules.DefaultMaterialDefName,
                1.00f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            sub2SealAfter = sealedCount;
            Info("sub2.begin applied=" + applied
                + " sealBefore=" + sub2SealBefore
                + " sealAfter=" + sub2SealAfter
                + " sealDelta=" + (sub2SealAfter - sub2SealBefore)
                + " historyBefore=" + sub2HistoryBefore);
            if (!applied || !AsfrApi.IsFullySealed(pawn))
            {
                FailSub2("sub2.apply", "full seal was not established", Snapshot());
                Finish();
                return;
            }

            if (sub2SealAfter != sub2SealBefore + 1)
            {
                FailSub2(
                    "sub2.sealNotification",
                    "sealDelta=" + (sub2SealAfter - sub2SealBefore),
                    Snapshot());
            }

            phase = Phase.Sub2WaitDowned;
            phaseStartTick = now;
            downedStableTicks = 0;
        }

        private static void TickSub2WaitDowned(int now)
        {
            if (now - phaseStartTick > Sub2SealTimeoutTicks)
            {
                FailSub2("sub2.awaitDowned", "timeout", Snapshot());
                Finish();
                return;
            }

            if (!pawn.Downed || !AsfrApi.IsFullySealed(pawn))
            {
                downedStableTicks = 0;
                return;
            }

            downedStableTicks++;
            if (downedStableTicks < 10)
            {
                return;
            }

            bool first = AsfrApi.BeginAntidoteRecovery(pawn);
            bool recovering = AsfrApi.IsRecovering(pawn);
            bool second = AsfrApi.BeginAntidoteRecovery(pawn);
            Info("sub2.antidote first=" + first
                + " recovering=" + recovering
                + " second=" + second
                + " sealCount=" + sealedCount);
            if (!first || !recovering)
            {
                FailSub2(
                    "sub2.antidote",
                    "first=" + first + " recovering=" + recovering,
                    Snapshot());
                Finish();
                return;
            }

            if (second)
            {
                FailSub2("sub2.antidoteRepeat", "second request was accepted", Snapshot());
            }

            Hediff_AsfrSolidification h;
            if (!AsfrApi.TryGet(pawn, out h))
            {
                FailSub2("sub2.antidote", "hediff missing after recovery start", Snapshot());
                Finish();
                return;
            }

            recoveryStartTick = now;
            recoverySealCount = sealedCount;
            recoveryStartSeverity = h.Severity;
            previousRecoverySeverity = h.Severity;
            Info("sub2.recoveryStart severity=" + F(recoveryStartSeverity)
                + " sealCount=" + recoverySealCount);
            midSampled = false;
            nearSampled = false;
            phase = Phase.Sub2Recovery;
            phaseStartTick = now;
            LogRecoverySample("sub2.start", h, now - recoveryStartTick, false);
        }

        private static void TickSub2Recovery(int now)
        {
            int relative = now - recoveryStartTick;
            if (relative > RecoveryTimeoutTicks)
            {
                FailSub2("sub2.recoveryTimeout", "relative=" + relative, Snapshot());
                Finish();
                return;
            }

            Hediff_AsfrSolidification h;
            if (!AsfrApi.TryGet(pawn, out h))
            {
                LogRecoveryRemoved(now, relative);
                if (relative < AsfrSolidificationRules.AntidoteRecoveryTicks)
                {
                    FailSub2(
                        "sub2.recoveryRemovedEarly",
                        "relative=" + relative,
                        Snapshot());
                }

                phase = Phase.Sub2Settle;
                settleStartTick = now;
                downedStableTicks = 0;
                return;
            }

            int halfRecovery = AsfrSolidificationRules.AntidoteRecoveryTicks / 2;
            int nearRecovery = (AsfrSolidificationRules.AntidoteRecoveryTicks * 49) / 50;
            if (!midSampled && relative >= halfRecovery)
            {
                midSampled = true;
                LogRecoverySample("sub2.mid", h, relative, true);
            }

            if (!nearSampled && relative >= nearRecovery)
            {
                nearSampled = true;
                LogRecoverySample("sub2.near", h, relative, true);
            }
        }

        private static void LogRecoverySample(
            string label,
            Hediff_AsfrSolidification h,
            int relative,
            bool checkDecrease)
        {
            int sealDelta = sealedCount - recoverySealCount;
            int sealCycleDelta = sealedCount - sub2SealBefore;
            bool recovering = h.IsRecovering;
            bool sealedState = h.IsFullySealed;
            bool restricted = comp.IsActionRestricted;
            bool lucid = comp.IsLucidObserver;
            bool manual = comp.IsManualLucidObserver;
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            Info(label + " relative=" + relative
                + " severity=" + F(h.Severity)
                + " recovering=" + recovering
                + " sealed=" + sealedState
                + " sealDeltaSinceRecovery=" + sealDelta
                + " sealDeltaSinceCycleStart=" + sealCycleDelta
                + " restricted=" + restricted
                + " lucid=" + lucid
                + " manual=" + manual
                + " downed=" + pawn.Downed
                + " moving=" + F(moving)
                + " manipulation=" + F(manipulation)
                + " talking=" + F(talking)
                + " consciousness=" + F(consciousness));
            if (!recovering)
            {
                FailSub2("sub2.sample", "not recovering at " + label, Snapshot());
            }

            if (sealedState)
            {
                FailSub2("sub2.sample", "relocked at " + label, Snapshot());
            }

            if (sealDelta != 0)
            {
                FailSub2("sub2.sample", "sealDelta=" + sealDelta + " at " + label, Snapshot());
            }

            if (restricted || lucid || manual)
            {
                FailSub2(
                    "sub2.sample",
                    "residual restriction at " + label
                    + " restricted=" + restricted
                    + " lucid=" + lucid
                    + " manual=" + manual,
                    Snapshot());
            }

            if (checkDecrease && h.Severity >= previousRecoverySeverity - 0.0001f)
            {
                FailSub2(
                    "sub2.sample",
                    "severity did not decrease at " + label
                    + " previous=" + F(previousRecoverySeverity)
                    + " current=" + F(h.Severity),
                    Snapshot());
            }

            if (hasBaseCapacities && !Near(consciousness, baseConsciousness))
            {
                FailSub2("sub2.sample", "consciousness changed at " + label, Snapshot());
            }

            previousRecoverySeverity = h.Severity;
        }

        private static void LogRecoveryRemoved(int now, int relative)
        {
            bool restricted = comp.IsActionRestricted;
            bool lucid = comp.IsLucidObserver;
            bool manual = comp.IsManualLucidObserver;
            int sealDelta = sealedCount - recoverySealCount;
            int sealCycleDelta = sealedCount - sub2SealBefore;
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            Info("sub2.removed relative=" + relative
                + " actualTick=" + now
                + " hediffPresent=false"
                + " lock=false"
                + " sealDeltaSinceRecovery=" + sealDelta
                + " sealDeltaSinceCycleStart=" + sealCycleDelta
                + " restricted=" + restricted
                + " lucid=" + lucid
                + " manual=" + manual
                + " downed=" + pawn.Downed
                + " moving=" + F(moving)
                + " manipulation=" + F(manipulation)
                + " talking=" + F(talking)
                + " consciousness=" + F(consciousness));
            if (sealedCount != recoverySealCount)
            {
                FailSub2(
                    "sub2.removed",
                    "sealDelta=" + (sealedCount - recoverySealCount),
                    Snapshot());
            }

            if (restricted || lucid || manual)
            {
                FailSub2(
                    "sub2.removed",
                    "residual restriction restricted=" + restricted
                    + " lucid=" + lucid
                    + " manual=" + manual,
                    Snapshot());
            }
        }

        private static void TickSub2Settle(int now)
        {
            if (now - settleStartTick > SettleTimeoutTicks)
            {
                FailSub2("sub2.settleTimeout", "timeout", Snapshot());
                Finish();
                return;
            }

            if (now - settleStartTick < 20)
            {
                return;
            }

            Hediff_AsfrSolidification absent;
            bool present = AsfrApi.TryGet(pawn, out absent);
            bool restricted = comp.IsActionRestricted;
            bool lucid = comp.IsLucidObserver;
            bool manual = comp.IsManualLucidObserver;
            int sealDelta = sealedCount - recoverySealCount;
            int sealCycleDelta = sealedCount - sub2SealBefore;
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            Info("sub2.settled relative=" + (now - recoveryStartTick)
                + " present=" + present
                + " downed=" + pawn.Downed
                + " restricted=" + restricted
                + " lucid=" + lucid
                + " manual=" + manual
                + " sealDeltaSinceRecovery=" + sealDelta
                + " sealDeltaSinceCycleStart=" + sealCycleDelta
                + " moving=" + F(moving)
                + " manipulation=" + F(manipulation)
                + " talking=" + F(talking)
                + " consciousness=" + F(consciousness));
            if (present)
            {
                FailSub2("sub2.settle", "hediff still present", Snapshot());
                Finish();
                return;
            }

            if (restricted || lucid || manual)
            {
                FailSub2(
                    "sub2.settle",
                    "residual restriction restricted=" + restricted
                    + " lucid=" + lucid
                    + " manual=" + manual,
                    Snapshot());
            }

            if (sealDelta != 0)
            {
                FailSub2("sub2.settle", "sealDelta=" + sealDelta, Snapshot());
            }

            if (pawn.Downed)
            {
                FailSub2("sub2.settle", "still downed after recovery", Snapshot());
            }

            if (hasBaseCapacities
                && (!Near(moving, baseMoving)
                    || !Near(manipulation, baseManipulation)
                    || !Near(talking, baseTalking)
                    || !Near(consciousness, baseConsciousness)))
            {
                FailSub2("sub2.settle", "capacities did not return to baseline", Snapshot());
            }

            phase = Phase.Sub2Recontact;
            phaseStartTick = now;
        }

        private static void TickSub2Recontact(int now)
        {
            historyBeforeRecontact = RecordCount();
            ApplyCatalystOutcome();
            historyAfterRecontact = RecordCount();
            Hediff_AsfrSolidification h;
            bool present = AsfrApi.TryGet(pawn, out h);
            string monologue = h != null ? Monologue() : "(null)";
            Info("sub2.recontact historyBefore=" + historyBeforeRecontact
                + " historyAfter=" + historyAfterRecontact
                + " present=" + present
                + " severity=" + (h != null ? F(h.Severity) : "(null)")
                + " prior=" + (h != null ? h.PriorExposureCount.ToString(CultureInfo.InvariantCulture) : "(null)")
                + " repeat=" + (h != null && h.IsRepeatExposure)
                + " monologue=" + monologue);
            if (historyBeforeRecontact < 0
                || historyAfterRecontact != historyBeforeRecontact + 1)
            {
                FailSub2(
                    "sub2.recontact",
                    "history increment mismatch before=" + historyBeforeRecontact
                    + " after=" + historyAfterRecontact,
                    Snapshot());
            }

            if (!present || h == null)
            {
                FailSub2("sub2.recontact", "new hediff missing", Snapshot());
            }
            else
            {
                if (!Near(h.Severity, 0.15f))
                {
                    FailSub2(
                        "sub2.recontact",
                        "severity=" + F(h.Severity),
                        Snapshot());
                }

                if (!h.IsRepeatExposure)
                {
                    FailSub2("sub2.recontact", "Repeat flag false", Snapshot());
                }

                if (h.PriorExposureCount != historyBeforeRecontact)
                {
                    FailSub2(
                        "sub2.recontact",
                        "prior=" + h.PriorExposureCount
                        + " expected=" + historyBeforeRecontact,
                        Snapshot());
                }

                if (!monologue.Contains("_Repeat_"))
                {
                    FailSub2(
                        "sub2.recontact",
                        "monologue=" + monologue,
                        Snapshot());
                }
            }

            sub2Result = sub2Failure ? "FAIL" : "PASS";
            sub2Reason = sub2Failure
                ? sub2FailStep + ": " + sub2FailReason
                : "five-hour antidote recovery completed naturally and recontact is Repeat";
            if (present)
            {
                bool removed = AsfrApi.Remove(pawn);
                Info("sub2.cleanupRemove=" + removed);
            }

            ReportSub2();
            Finish();
        }

        private static void ApplyCatalystOutcome()
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_CatalystVial");
            if (def == null
                || def.ingestible == null
                || def.ingestible.outcomeDoers == null
                || def.ingestible.outcomeDoers.Count == 0)
            {
                throw new System.InvalidOperationException("catalyst vial outcome doers missing");
            }

            if (catalyst == null)
            {
                catalyst = ThingMaker.MakeThing(def);
            }

            for (int i = 0; i < def.ingestible.outcomeDoers.Count; i++)
            {
                IngestionOutcomeDoer doer = def.ingestible.outcomeDoers[i];
                if (doer != null)
                {
                    doer.DoIngestionOutcome(pawn, catalyst, 1);
                }
            }
        }

        private static int RecordCount()
        {
            RecordDef record = DefDatabase<RecordDef>.GetNamedSilentFail(
                AsfrSolidificationRules.HistoryRecordDefName);
            if (record == null || pawn.records == null)
            {
                return -1;
            }

            return pawn.records.GetAsInt(record);
        }

        private static void TrackJobChange(int now)
        {
            if (pawn == null)
            {
                return;
            }

            JobSnapshot snapshot = Snapshot();
            string signature = JobSignature(snapshot);
            if (signature == lastJobSignature)
            {
                return;
            }

            lastJobSignature = signature;
            Info("jobChange tick=" + now + " " + SnapshotText(snapshot));
        }

        private static string JobSignature(JobSnapshot s)
        {
            return (s.NullJob ? "null" : s.JobDef + "#" + s.JobId + "#" + s.PlayerForced)
                + "|owned=" + s.OwnedWaitId
                + "|downed=" + s.Downed;
        }

        private static JobSnapshot Snapshot()
        {
            JobSnapshot s = new JobSnapshot();
            s.OwnedWaitId = OwnedWaitId();
            s.JobDef = "(null)";
            s.JobId = -1;
            if (pawn == null)
            {
                s.NullJob = true;
                return s;
            }

            s.Downed = pawn.Downed;
            s.Manual = comp != null && comp.IsManualLucidObserver;
            s.Restricted = comp != null && comp.IsActionRestricted;
            s.Lucid = comp != null && comp.IsLucidObserver;
            Job job = pawn.jobs != null ? pawn.jobs.curJob : null;
            s.NullJob = job == null;
            if (job == null)
            {
                return s;
            }

            s.JobDef = job.def != null ? job.def.defName : "(noDef)";
            s.JobId = job.loadID;
            s.PlayerForced = job.playerForced;
            s.OwnedWait = job.def == JobDefOf.Wait
                && s.OwnedWaitId > 0
                && job.loadID == s.OwnedWaitId
                && !job.playerForced;
            s.StaleDowned = job.def == JobDefOf.Wait_Downed && !s.Downed;
            if (!s.OwnedWait && !s.StaleDowned)
            {
                s.Illegal = !MindExpansionLucidRules.IsAllowedWhileLucid(pawn, job);
                s.LegalOther = !s.Illegal;
            }

            return s;
        }

        private static int OwnedWaitId()
        {
            if (comp == null || ownedWaitField == null)
            {
                return -1;
            }

            object value = ownedWaitField.GetValue(comp);
            return value is int ? (int)value : -1;
        }

        private static string SnapshotText(JobSnapshot s)
        {
            return "downed=" + s.Downed
                + " manual=" + s.Manual
                + " restricted=" + s.Restricted
                + " lucid=" + s.Lucid
                + " job=" + (s.NullJob ? "(null)" : s.JobDef)
                + " jobId=" + s.JobId
                + " playerForced=" + s.PlayerForced
                + " ownedWaitId=" + s.OwnedWaitId
                + " kind=" + Kind(s);
        }

        private static string Kind(JobSnapshot s)
        {
            if (s.NullJob)
            {
                return "null";
            }

            if (s.OwnedWait)
            {
                return "ownedWait";
            }

            if (s.StaleDowned)
            {
                return "staleDowned";
            }

            if (s.Illegal)
            {
                return "illegal";
            }

            return "legalOther";
        }

        private static void LogSnapshot(string label, JobSnapshot s, int offset)
        {
            Info(label
                + " tick=" + Now()
                + (offset >= 0 ? " offset=" + offset : string.Empty)
                + " " + SnapshotText(s));
        }

        private static void FailSub1(string step, string reason, JobSnapshot s)
        {
            if (sub1Failure)
            {
                return;
            }

            sub1Failure = true;
            sub1FailStep = step;
            sub1FailReason = reason;
            sub1Result = "FAIL";
            sub1Reason = step + ": " + reason;
            Log.Error(Prefix + "FAIL sub1 step=" + step
                + " reason=" + reason
                + " tick=" + Now()
                + " " + SnapshotText(s));
        }

        private static void FailSub2(string step, string reason, JobSnapshot s)
        {
            if (sub2Failure)
            {
                return;
            }

            sub2Failure = true;
            sub2FailStep = step;
            sub2FailReason = reason;
            sub2Result = "FAIL";
            sub2Reason = step + ": " + reason;
            Log.Error(Prefix + "FAIL sub2 step=" + step
                + " reason=" + reason
                + " tick=" + Now()
                + " " + SnapshotText(s));
        }

        private static void ReportSub1()
        {
            if (sub1Reported)
            {
                return;
            }

            sub1Reported = true;
            Info("SUB1=" + sub1Result + " reason=" + sub1Reason);
        }

        private static void ReportSub2()
        {
            if (sub2Reported)
            {
                return;
            }

            sub2Reported = true;
            Info("SUB2=" + sub2Result + " reason=" + sub2Reason);
        }

        private static void Finish()
        {
            if (finished)
            {
                return;
            }

            finished = true;
            Active = false;
            if (pawn != null)
            {
                MindExpansionEvents.OnSurfaceSealed -= OnSurfaceSealed;
            }

            if (string.IsNullOrEmpty(sub1Result))
            {
                sub1Result = "SKIP";
                sub1Reason = "not completed";
            }

            if (string.IsNullOrEmpty(sub2Result))
            {
                sub2Result = "SKIP";
                sub2Reason = "not completed";
            }

            ReportSub1();
            ReportSub2();
            string overall = sub1Result == "FAIL" || sub2Result == "FAIL"
                ? "FAIL"
                : (sub1Result == "SKIP" || sub2Result == "SKIP" ? "SKIP" : "PASS");
            string line = Prefix + "RESULT=" + overall;
            if (overall == "FAIL")
            {
                Log.Error(line);
            }
            else
            {
                Log.Message(line);
            }

            SmokeRunner.EndLifecycle();
        }

        private static void HandleOverallTimeout()
        {
            if (phase == Phase.Sub1WaitDowned
                || phase == Phase.Sub1PostRemove
                || phase == Phase.Sub1ManualOff)
            {
                FailSub1("overallTimeout", "overall wall timeout", Snapshot());
                sub1Result = "FAIL";
                sub1Reason = sub1FailStep + ": " + sub1FailReason;
                sub2Result = "SKIP";
                sub2Reason = "overall wall timeout before subtest 2";
                Finish();
                return;
            }

            if (phase == Phase.Sub2Prepare
                || phase == Phase.Sub2WaitDowned
                || phase == Phase.Sub2Recovery
                || phase == Phase.Sub2Settle
                || phase == Phase.Sub2Recontact)
            {
                FailSub2("overallTimeout", "overall wall timeout", Snapshot());
                sub2Result = "FAIL";
                sub2Reason = sub2FailStep + ": " + sub2FailReason;
                Finish();
                return;
            }

            sub1Result = "SKIP";
            sub1Reason = "overall wall timeout before selection";
            sub2Result = "SKIP";
            sub2Reason = "overall wall timeout before selection";
            Finish();
        }

        private static void HandleException(Exception ex)
        {
            if (finished)
            {
                return;
            }

            string detail = ex.GetType().Name + ": " + ex.Message;
            bool inSub2 = phase == Phase.Sub2Prepare
                || phase == Phase.Sub2WaitDowned
                || phase == Phase.Sub2Recovery
                || phase == Phase.Sub2Settle
                || phase == Phase.Sub2Recontact;
            if (phase == Phase.SelectPawn)
            {
                sub1Result = "SKIP";
                sub1Reason = "exception before selection: " + detail;
                sub2Result = "SKIP";
                sub2Reason = "exception before selection: " + detail;
            }
            else if (inSub2)
            {
                FailSub2("exception", detail, Snapshot());
                sub2Result = "FAIL";
                sub2Reason = "exception: " + detail;
            }
            else
            {
                FailSub1("exception", detail, Snapshot());
                sub1Result = "FAIL";
                sub1Reason = "exception: " + detail;
                sub2Result = "SKIP";
                sub2Reason = "aborted after subtest 1 exception";
            }

            if (pawn != null && phase != Phase.Sub2Recovery)
            {
                try
                {
                    MindExpansionApi.SetLucidObserver(pawn, false);
                    Hediff_AsfrSolidification leftover;
                    if (AsfrApi.TryGet(pawn, out leftover))
                    {
                        AsfrApi.Remove(pawn);
                    }
                }
                catch (Exception cleanupException)
                {
                    Info("GAP exceptionCleanup=" + cleanupException.GetType().Name
                        + ": " + cleanupException.Message);
                }
            }

            Finish();
        }

        private static void OnSurfaceSealed(Pawn sealedPawn)
        {
            if (sealedPawn == pawn)
            {
                sealedCount++;
            }
        }

        private static float Level(PawnCapacityDef capacity)
        {
            return pawn.health.capacities.GetLevel(capacity);
        }

        private static string Monologue()
        {
            if (comp == null)
            {
                return "(null)";
            }

            string key = MindExpansionText.CurrentMonologueKey(comp);
            return string.IsNullOrEmpty(key) ? "(null)" : key;
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : -1;
        }

        private static string F(float value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private static bool Near(float actual, float expected)
        {
            return System.Math.Abs(actual - expected) <= 0.02f;
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }
    }

    internal static class Patch_LifecycleHealthCallback
    {
        public static void Postfix(Pawn_HealthTracker __instance)
        {
            if (__instance == null
                || !AsfrLifecycleRunner.Active
                || Scribe.mode != LoadSaveMode.Inactive)
            {
                return;
            }

            try
            {
                AsfrLifecycleRunner.OnHealthStateChange(__instance);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR-Lifecycle] healthProbeException="
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
