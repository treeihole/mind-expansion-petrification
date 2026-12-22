using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using HarmonyLib;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR.QA
{
    [StaticConstructorOnStartup]
    public static class AsfrQaBootstrap
    {
        static AsfrQaBootstrap()
        {
            AsfrQaRunner.Initialize();
        }
    }

    public static class AsfrQaRunner
    {
        public const string Prefix = "[ME-ASFR-QA] ";
        private const string QuickSwitch = "-quicktest";
        private const string QaSwitch = "-me-asfr-qa";
        private const string HarmonyId = "xp.mindexpansion.asfr.qa";
        private const int SelectionTimeoutTicks = 600;
        private const float CapacityTolerance = 0.01f;
        private const float StageTolerance = 0.02f;

        public static bool Enabled;
        private static bool initialized;
        private static bool started;
        private static bool active;
        private static bool finished;
        private static bool failed;
        private static bool subscribedSeal;
        private static int quitFrames = -1;
        private static int selectionDeadline;
        private static int sealedCount;
        private static Pawn pawn;
        private static Comp_MindExpansion comp;
        private static Hediff_AsfrSolidification hediff;
        private static float baseMoving;
        private static float baseManipulation;
        private static float baseTalking;
        private static float baseConsciousness;
        private static bool baseDowned;
        private static bool baseCanTalk;
        private static float initShame;
        private static float initCorruption;
        private static float initBrainwashing;
        private static readonly Queue<QaStep> Steps = new Queue<QaStep>();

        private sealed class QaStep
        {
            public int Delay;
            public Action Run;
        }

        public static void Initialize()
        {
            if (initialized)
            {
                return;
            }

            initialized = true;
            string[] args = Environment.GetCommandLineArgs();
            bool hasQuicktest = HasArg(args, QuickSwitch);
            bool hasQaSwitch = HasArg(args, QaSwitch);
            if (!hasQuicktest || !hasQaSwitch || !IsSandboxSavePath())
            {
                return;
            }

            Enabled = true;
            try
            {
                MethodInfo target = AccessTools.Method(typeof(Game), "FinalizeInit");
                MethodInfo prefixMethod = AccessTools.Method(typeof(AsfrQaRunner), nameof(FinalizeInitPrefix));
                if (target == null || prefixMethod == null)
                {
                    throw new MissingMethodException("Game.FinalizeInit or FinalizeInitPrefix was not found");
                }

                Harmony harmony = new Harmony(HarmonyId);
                harmony.Patch(target, prefix: new HarmonyMethod(prefixMethod));
            }
            catch (Exception ex)
            {
                HandleUnhandled(ex, "Harmony init");
                Application.Quit();
            }
        }

        public static void HandleUnhandled(Exception ex, string context)
        {
            if (ex == null)
            {
                return;
            }

            failed = true;
            Log.Error(Prefix + "EXCEPTION " + context + ": " + ex.GetType().FullName + ": " + ex.Message);
            Log.Error(Prefix + "STACK " + (ex.StackTrace ?? "(none)"));
            if (!finished)
            {
                Finish("FAIL");
            }
        }

        public static void FinalizeInitPrefix()
        {
            if (!Enabled)
            {
                return;
            }

            Game game = Current.Game;
            if (game == null)
            {
                return;
            }

            if (game.components == null)
            {
                game.components = new List<GameComponent>();
            }

            for (int i = 0; i < game.components.Count; i++)
            {
                if (game.components[i] is AsfrQaGameComponent)
                {
                    return;
                }
            }

            game.components.Add(new AsfrQaGameComponent(game));
        }

        public static void BeginNewGame()
        {
            if (!Enabled || started)
            {
                return;
            }

            started = true;
            active = true;
            finished = false;
            failed = false;
            sealedCount = 0;
            quitFrames = -1;
            Steps.Clear();
            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                selectionDeadline = Find.TickManager.TicksGame + SelectionTimeoutTicks;
            }
            else
            {
                selectionDeadline = -1;
            }

            Info("new game armed; looking for a healthy awake eligible adult colonist");
            Schedule(5, WaitForPawn);
        }

        public static void Tick()
        {
            if (!Enabled || !active || finished || Steps.Count == 0)
            {
                return;
            }

            QaStep head = Steps.Peek();
            if (head.Delay > 0)
            {
                head.Delay--;
                if (head.Delay > 0)
                {
                    return;
                }
            }

            Steps.Dequeue();
            try
            {
                if (head.Run != null)
                {
                    head.Run();
                }
            }
            catch (Exception ex)
            {
                HandleUnhandled(ex, "tick");
            }
        }

        public static void Update()
        {
            if (!Enabled)
            {
                return;
            }

            if (active
                && Find.TickManager != null
                && Find.TickManager.CurTimeSpeed == TimeSpeed.Paused)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }

            if (quitFrames >= 0)
            {
                if (quitFrames-- == 0)
                {
                    quitFrames = -1;
                    Application.Quit();
                }
            }
        }

        private static void Schedule(int delayTicks, Action run)
        {
            Steps.Enqueue(new QaStep
            {
                Delay = Math.Max(0, delayTicks),
                Run = run
            });
        }

        private static void WaitForPawn()
        {
            if (Find.TickManager == null)
            {
                Schedule(10, WaitForPawn);
                return;
            }

            int now = Find.TickManager.TicksGame;
            if (selectionDeadline <= 0)
            {
                selectionDeadline = now + SelectionTimeoutTicks;
            }

            Pawn found = FindPawn();
            if (found == null)
            {
                if (now >= selectionDeadline)
                {
                    Info("SKIP: no healthy awake eligible adult colonist found");
                    Finish("SKIP");
                    return;
                }

                Schedule(10, WaitForPawn);
                return;
            }

            pawn = found;
            Comp_MindExpansion foundComp;
            MindExpansionApi.TryGetComponent(pawn, out foundComp);
            comp = foundComp;
            baseMoving = Level(PawnCapacityDefOf.Moving);
            baseManipulation = Level(PawnCapacityDefOf.Manipulation);
            baseTalking = Level(PawnCapacityDefOf.Talking);
            baseConsciousness = Level(PawnCapacityDefOf.Consciousness);
            baseDowned = pawn.Downed;
            baseCanTalk = pawn.health.capacities.CapableOf(PawnCapacityDefOf.Talking);
            initShame = MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Shame);
            initCorruption = MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Corruption);
            initBrainwashing = MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Brainwashing);
            Info("selected " + pawn.LabelShort
                + " moving=" + F(baseMoving)
                + " manipulation=" + F(baseManipulation)
                + " talking=" + F(baseTalking)
                + " consciousness=" + F(baseConsciousness)
                + " downed=" + baseDowned
                + " canTalk=" + baseCanTalk
                + " axes(shame=" + F(initShame)
                + ",corruption=" + F(initCorruption)
                + ",brainwashing=" + F(initBrainwashing) + ")");
            AssertCheck(!baseDowned, "baseline Downed is false", "downed=" + baseDowned);
            AssertCheck(baseCanTalk, "baseline CapableOf(Talking) is true", "canTalk=" + baseCanTalk);
            Schedule(0, BeginAxisChecks);
        }

        private static Pawn FindPawn()
        {
            Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null || map.mapPawns == null)
            {
                return null;
            }

            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
            if (colonists == null)
            {
                return null;
            }

            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn candidate = colonists[i];
                if (candidate == null || !candidate.IsColonist)
                {
                    continue;
                }

                if (candidate.Dead || candidate.Downed || candidate.InMentalState)
                {
                    continue;
                }

                if (!MindExpansionApi.IsEligible(candidate))
                {
                    continue;
                }

                Comp_MindExpansion candidateComp;
                if (!MindExpansionApi.TryGetComponent(candidate, out candidateComp) || candidateComp == null)
                {
                    continue;
                }

                if (candidate.health == null
                    || candidate.health.capacities == null
                    || candidate.health.hediffSet == null)
                {
                    continue;
                }

                if (!candidate.health.capacities.CanBeAwake || candidate.health.InPainShock)
                {
                    continue;
                }

                if (candidate.health.capacities.GetLevel(PawnCapacityDefOf.Moving) < 0.99f
                    || candidate.health.capacities.GetLevel(PawnCapacityDefOf.Manipulation) < 0.99f
                    || candidate.health.capacities.GetLevel(PawnCapacityDefOf.Talking) < 0.99f
                    || candidate.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness) < 0.99f)
                {
                    continue;
                }

                if (AsfrApi.TryGet(candidate, out _) || HasMindExpansionSymptom(candidate))
                {
                    continue;
                }

                if (candidateComp.IsManualLucidObserver || candidateComp.IsActionRestricted)
                {
                    continue;
                }

                return candidate;
            }

            return null;
        }

        private static bool HasMindExpansionSymptom(Pawn candidate)
        {
            List<Hediff> hediffs = candidate.health.hediffSet.hediffs;
            if (hediffs == null)
            {
                return false;
            }

            for (int i = 0; i < hediffs.Count; i++)
            {
                if (hediffs[i] is IMindExpansionSymptom)
                {
                    return true;
                }
            }

            return false;
        }

        private static void BeginAxisChecks()
        {
            bool present = AsfrApi.TryGet(pawn, out _);
            AssertCheck(!present, "no MEASFR_Solidification before axis checks", "present=" + present);
            Schedule(0, () => SetAxisHigh(MindExpansionAxis.Shame));
        }

        private static void SetAxisHigh(MindExpansionAxis axis)
        {
            bool accepted = MindExpansionApi.SetAxis(pawn, axis, 100f);
            AssertCheck(accepted, "axis " + axis + " SetAxis(100) accepted", "returned=" + accepted);
            Schedule(6, () => CheckAxisHigh(axis));
        }

        private static void CheckAxisHigh(MindExpansionAxis axis)
        {
            LogReadout("axis " + axis + " at 100");
            MindExpansionDiagnostics diagnostics = MindExpansionApi.GetDiagnostics(pawn);
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            bool present = AsfrApi.TryGet(pawn, out _);
            float axisValue = MindExpansionApi.GetAxis(pawn, axis);
            AssertNear(moving, baseMoving, CapacityTolerance, "axis " + axis + " at 100: Moving matches baseline");
            AssertNear(manipulation, baseManipulation, CapacityTolerance, "axis " + axis + " at 100: Manipulation matches baseline");
            AssertNear(talking, baseTalking, CapacityTolerance, "axis " + axis + " at 100: Talking matches baseline");
            AssertNear(consciousness, baseConsciousness, CapacityTolerance, "axis " + axis + " at 100: Consciousness matches baseline");
            AssertCheck(!pawn.Downed, "axis " + axis + " at 100: not Downed", "downed=" + pawn.Downed);
            AssertCheck(!diagnostics.ActionRestricted, "axis " + axis + " at 100: ActionRestricted is false", "actionRestricted=" + diagnostics.ActionRestricted);
            AssertCheck(!diagnostics.LucidObserver, "axis " + axis + " at 100: LucidObserver is false", "lucidObserver=" + diagnostics.LucidObserver);
            AssertCheck(!present, "axis " + axis + " at 100: no MEASFR_Solidification", "present=" + present);
            AssertCheck(axisValue >= 99.5f, "axis " + axis + " at 100: GetAxis >= 99.5", "axisValue=" + F(axisValue));

            float restoreValue = InitAxisValue(axis);
            bool restored = MindExpansionApi.SetAxis(pawn, axis, restoreValue);
            AssertCheck(restored, "axis " + axis + " SetAxis restore accepted", "returned=" + restored + " target=" + F(restoreValue));
            Schedule(6, () => CheckAxisRestored(axis));
        }

        private static void CheckAxisRestored(MindExpansionAxis axis)
        {
            LogReadout("axis " + axis + " restored");
            MindExpansionDiagnostics diagnostics = MindExpansionApi.GetDiagnostics(pawn);
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            bool present = AsfrApi.TryGet(pawn, out _);
            float axisValue = MindExpansionApi.GetAxis(pawn, axis);
            AssertNear(moving, baseMoving, CapacityTolerance, "axis " + axis + " restored: Moving matches baseline");
            AssertNear(manipulation, baseManipulation, CapacityTolerance, "axis " + axis + " restored: Manipulation matches baseline");
            AssertNear(talking, baseTalking, CapacityTolerance, "axis " + axis + " restored: Talking matches baseline");
            AssertNear(consciousness, baseConsciousness, CapacityTolerance, "axis " + axis + " restored: Consciousness matches baseline");
            AssertCheck(!pawn.Downed, "axis " + axis + " restored: not Downed", "downed=" + pawn.Downed);
            AssertCheck(!diagnostics.ActionRestricted, "axis " + axis + " restored: ActionRestricted is false", "actionRestricted=" + diagnostics.ActionRestricted);
            AssertCheck(!diagnostics.LucidObserver, "axis " + axis + " restored: LucidObserver is false", "lucidObserver=" + diagnostics.LucidObserver);
            AssertCheck(!present, "axis " + axis + " restored: no MEASFR_Solidification", "present=" + present);
            AssertNear(axisValue, InitAxisValue(axis), CapacityTolerance, "axis " + axis + " restored: GetAxis matches initial value");

            if (axis == MindExpansionAxis.Shame)
            {
                Schedule(0, () => SetAxisHigh(MindExpansionAxis.Corruption));
            }
            else if (axis == MindExpansionAxis.Corruption)
            {
                Schedule(0, () => SetAxisHigh(MindExpansionAxis.Brainwashing));
            }
            else
            {
                Schedule(0, SetAllAxesHigh);
            }
        }

        private static void SetAllAxesHigh()
        {
            bool shameOk = MindExpansionApi.SetAxis(pawn, MindExpansionAxis.Shame, 100f);
            bool corruptionOk = MindExpansionApi.SetAxis(pawn, MindExpansionAxis.Corruption, 100f);
            bool brainwashingOk = MindExpansionApi.SetAxis(pawn, MindExpansionAxis.Brainwashing, 100f);
            bool allOk = shameOk && corruptionOk && brainwashingOk;
            AssertCheck(allOk, "SetAxis all three axes to 100 accepted", "shame=" + shameOk + " corruption=" + corruptionOk + " brainwashing=" + brainwashingOk);
            Schedule(6, CheckAllAxesHigh);
        }

        private static void CheckAllAxesHigh()
        {
            LogReadout("all axes at 100");
            MindExpansionDiagnostics diagnostics = MindExpansionApi.GetDiagnostics(pawn);
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            bool present = AsfrApi.TryGet(pawn, out _);
            float shame = MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Shame);
            float corruption = MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Corruption);
            float brainwashing = MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Brainwashing);
            AssertNear(moving, baseMoving, CapacityTolerance, "all axes at 100: Moving matches baseline");
            AssertNear(manipulation, baseManipulation, CapacityTolerance, "all axes at 100: Manipulation matches baseline");
            AssertNear(talking, baseTalking, CapacityTolerance, "all axes at 100: Talking matches baseline");
            AssertNear(consciousness, baseConsciousness, CapacityTolerance, "all axes at 100: Consciousness matches baseline");
            AssertCheck(!pawn.Downed, "all axes at 100: not Downed", "downed=" + pawn.Downed);
            AssertCheck(!diagnostics.ActionRestricted, "all axes at 100: ActionRestricted is false", "actionRestricted=" + diagnostics.ActionRestricted);
            AssertCheck(!diagnostics.LucidObserver, "all axes at 100: LucidObserver is false", "lucidObserver=" + diagnostics.LucidObserver);
            AssertCheck(!present, "all axes at 100: no MEASFR_Solidification", "present=" + present);
            AssertCheck(shame >= 99.5f && corruption >= 99.5f && brainwashing >= 99.5f, "all axes at 100: GetAxis >= 99.5",
                "shame=" + F(shame) + " corruption=" + F(corruption) + " brainwashing=" + F(brainwashing));

            bool shameOk = MindExpansionApi.SetAxis(pawn, MindExpansionAxis.Shame, initShame);
            bool corruptionOk = MindExpansionApi.SetAxis(pawn, MindExpansionAxis.Corruption, initCorruption);
            bool brainwashingOk = MindExpansionApi.SetAxis(pawn, MindExpansionAxis.Brainwashing, initBrainwashing);
            bool allOk = shameOk && corruptionOk && brainwashingOk;
            AssertCheck(allOk, "SetAxis all three axes restore accepted", "shame=" + shameOk + " corruption=" + corruptionOk + " brainwashing=" + brainwashingOk);
            Schedule(6, CheckAllAxesRestored);
        }

        private static void CheckAllAxesRestored()
        {
            LogReadout("all axes restored");
            MindExpansionDiagnostics diagnostics = MindExpansionApi.GetDiagnostics(pawn);
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            bool present = AsfrApi.TryGet(pawn, out _);
            float shame = MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Shame);
            float corruption = MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Corruption);
            float brainwashing = MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Brainwashing);
            AssertNear(moving, baseMoving, CapacityTolerance, "all axes restored: Moving matches baseline");
            AssertNear(manipulation, baseManipulation, CapacityTolerance, "all axes restored: Manipulation matches baseline");
            AssertNear(talking, baseTalking, CapacityTolerance, "all axes restored: Talking matches baseline");
            AssertNear(consciousness, baseConsciousness, CapacityTolerance, "all axes restored: Consciousness matches baseline");
            AssertCheck(!pawn.Downed, "all axes restored: not Downed", "downed=" + pawn.Downed);
            AssertCheck(!diagnostics.ActionRestricted, "all axes restored: ActionRestricted is false", "actionRestricted=" + diagnostics.ActionRestricted);
            AssertCheck(!diagnostics.LucidObserver, "all axes restored: LucidObserver is false", "lucidObserver=" + diagnostics.LucidObserver);
            AssertCheck(!present, "all axes restored: no MEASFR_Solidification", "present=" + present);
            AssertNear(shame, initShame, CapacityTolerance, "all axes restored: Shame matches initial value");
            AssertNear(corruption, initCorruption, CapacityTolerance, "all axes restored: Corruption matches initial value");
            AssertNear(brainwashing, initBrainwashing, CapacityTolerance, "all axes restored: Brainwashing matches initial value");
            Schedule(0, BeginSolidificationStages);
        }

        private static void BeginSolidificationStages()
        {
            sealedCount = 0;
            subscribedSeal = true;
            MindExpansionEvents.OnSurfaceSealed += OnSurfaceSealed;
            Info("AsfrApi check: provides Apply / TryGet / Remove / IsFullySealed; missing independent SetSeverity(Pawn, float); 3-arg Apply returns false when solidification already exists, so 15% uses 3-arg Apply and 60%/80%/100% use 5-arg Apply(..., overwriteExisting: true)");

            bool applied = AsfrApi.Apply(
                pawn,
                AsfrSolidificationRules.DefaultMaterialDefName,
                0.15f);
            AssertCheck(applied, "15% Apply(pawn, material, 0.15) accepted", "returned=" + applied);
            Schedule(10, CheckStage15);
        }

        private static void CheckStage15()
        {
            LogReadout("stage 15%");
            Hediff_AsfrSolidification current;
            bool present = AsfrApi.TryGet(pawn, out current);
            if (present)
            {
                hediff = current;
            }

            AssertCheck(present, "15% MEASFR_Solidification present", "present=" + present);
            if (present && hediff != null)
            {
                AssertNear(hediff.Severity, 0.15f, StageTolerance, "15% Severity near 0.15");
                AssertCheck(hediff.CurStageIndex == 0, "15% CurStageIndex is 0", "curStageIndex=" + hediff.CurStageIndex);
                AssertCheck(!hediff.ProvidesLucidObserver, "15% ProvidesLucidObserver is false", "providesLucidObserver=" + hediff.ProvidesLucidObserver);
                AssertCheck(!hediff.RestrictsAutonomousActions, "15% RestrictsAutonomousActions is false", "restrictsAutonomousActions=" + hediff.RestrictsAutonomousActions);
            }

            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            bool canTalk = pawn.health.capacities.CapableOf(PawnCapacityDefOf.Talking);
            AssertNear(moving, RoundedExpected(baseMoving, 0.85f), StageTolerance, "15% Moving matches factor 0.85");
            AssertNear(manipulation, RoundedExpected(baseManipulation, 0.90f), StageTolerance, "15% Manipulation matches factor 0.90");
            AssertNear(talking, RoundedExpected(baseTalking, 1.00f), StageTolerance, "15% Talking matches factor 1.00");
            AssertNear(consciousness, baseConsciousness, StageTolerance, "15% Consciousness unchanged");
            AssertCheck(!pawn.Downed, "15% Downed is false", "downed=" + pawn.Downed);
            AssertCheck(canTalk, "15% CapableOf(Talking) is true", "canTalk=" + canTalk + " talking=" + F(talking));
            AssertCheck(!comp.IsActionRestricted, "15% IsActionRestricted is false", "actionRestricted=" + comp.IsActionRestricted);
            AssertCheck(!comp.IsLucidObserver, "15% IsLucidObserver is false", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(sealedCount == 0, "15% sealedCount is 0", "sealedCount=" + sealedCount);

            bool applied = AsfrApi.Apply(
                pawn,
                AsfrSolidificationRules.DefaultMaterialDefName,
                0.60f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            AssertCheck(applied, "60% Apply overwriteExisting accepted", "returned=" + applied);
            Schedule(10, CheckStage60);
        }

        private static void CheckStage60()
        {
            LogReadout("stage 60%");
            Hediff_AsfrSolidification current;
            bool present = AsfrApi.TryGet(pawn, out current);
            if (present)
            {
                hediff = current;
            }

            AssertCheck(present, "60% MEASFR_Solidification present", "present=" + present);
            if (present && hediff != null)
            {
                AssertNear(hediff.Severity, 0.60f, StageTolerance, "60% Severity near 0.60");
                AssertCheck(hediff.CurStageIndex == 1, "60% CurStageIndex is 1", "curStageIndex=" + hediff.CurStageIndex);
            }

            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            bool canTalk = pawn.health.capacities.CapableOf(PawnCapacityDefOf.Talking);
            AssertNear(moving, RoundedExpected(baseMoving, 0.45f), StageTolerance, "60% Moving matches factor 0.45");
            AssertNear(manipulation, RoundedExpected(baseManipulation, 0.55f), StageTolerance, "60% Manipulation matches factor 0.55");
            AssertNear(talking, RoundedExpected(baseTalking, 0.75f), StageTolerance, "60% Talking matches factor 0.75");
            AssertNear(consciousness, baseConsciousness, StageTolerance, "60% Consciousness unchanged");
            AssertCheck(!pawn.Downed, "60% Downed is false", "downed=" + pawn.Downed);
            AssertCheck(canTalk, "60% CapableOf(Talking) is true", "canTalk=" + canTalk + " talking=" + F(talking));
            AssertCheck(!comp.IsActionRestricted, "60% IsActionRestricted is false", "actionRestricted=" + comp.IsActionRestricted);
            AssertCheck(!comp.IsLucidObserver, "60% IsLucidObserver is false", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(sealedCount == 0, "60% sealedCount is 0", "sealedCount=" + sealedCount);

            bool applied = AsfrApi.Apply(
                pawn,
                AsfrSolidificationRules.DefaultMaterialDefName,
                0.80f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            AssertCheck(applied, "80% Apply overwriteExisting accepted", "returned=" + applied);
            Schedule(10, CheckStage80);
        }

        private static void CheckStage80()
        {
            LogReadout("stage 80%");
            Hediff_AsfrSolidification current;
            bool present = AsfrApi.TryGet(pawn, out current);
            if (present)
            {
                hediff = current;
            }

            AssertCheck(present, "80% MEASFR_Solidification present", "present=" + present);
            if (present && hediff != null)
            {
                AssertNear(hediff.Severity, 0.80f, StageTolerance, "80% Severity near 0.80");
                AssertCheck(hediff.CurStageIndex == 2, "80% CurStageIndex is 2", "curStageIndex=" + hediff.CurStageIndex);
                AssertCheck(!hediff.ProvidesLucidObserver, "80% ProvidesLucidObserver is false", "providesLucidObserver=" + hediff.ProvidesLucidObserver);
                AssertCheck(!hediff.RestrictsAutonomousActions, "80% RestrictsAutonomousActions is false", "restrictsAutonomousActions=" + hediff.RestrictsAutonomousActions);
            }

            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            bool canTalk = pawn.health.capacities.CapableOf(PawnCapacityDefOf.Talking);
            Info("80% talking percent=" + F(talking * 100f) + " canTalk=" + canTalk + " downed=" + pawn.Downed);
            AssertNear(moving, RoundedExpected(baseMoving, 0.10f), StageTolerance, "80% Moving matches factor 0.10");
            AssertNear(manipulation, RoundedExpected(baseManipulation, 0.15f), StageTolerance, "80% Manipulation matches factor 0.15");
            AssertNear(talking, RoundedExpected(baseTalking, 0.30f), StageTolerance, "80% Talking matches factor 0.30");
            AssertNear(consciousness, baseConsciousness, StageTolerance, "80% Consciousness unchanged");
            AssertCheck(pawn.Downed, "80% Downed is true", "downed=" + pawn.Downed + " moving=" + F(moving));
            AssertCheck(canTalk, "80% CapableOf(Talking) is true despite Downed", "canTalk=" + canTalk + " talking=" + F(talking));
            AssertCheck(!AsfrApi.IsFullySealed(pawn), "80% IsFullySealed is false", "fullySealed=" + AsfrApi.IsFullySealed(pawn));
            AssertCheck(!comp.IsActionRestricted, "80% IsActionRestricted is false", "actionRestricted=" + comp.IsActionRestricted);
            AssertCheck(!comp.IsLucidObserver, "80% IsLucidObserver is false", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(sealedCount == 0, "80% sealedCount is 0", "sealedCount=" + sealedCount);

            bool applied = AsfrApi.Apply(
                pawn,
                AsfrSolidificationRules.DefaultMaterialDefName,
                1.00f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            AssertCheck(applied, "100% Apply overwriteExisting accepted", "returned=" + applied);
            Schedule(10, CheckStage100);
        }

        private static void CheckStage100()
        {
            LogReadout("stage 100%");
            Hediff_AsfrSolidification current;
            bool present = AsfrApi.TryGet(pawn, out current);
            if (present)
            {
                hediff = current;
            }

            AssertCheck(present, "100% MEASFR_Solidification present", "present=" + present);
            if (present && hediff != null)
            {
                AssertCheck(hediff.CurStageIndex == 3, "100% CurStageIndex is 3", "curStageIndex=" + hediff.CurStageIndex);
                AssertCheck(hediff.ProvidesLucidObserver, "100% ProvidesLucidObserver is true", "providesLucidObserver=" + hediff.ProvidesLucidObserver);
                AssertCheck(hediff.RestrictsAutonomousActions, "100% RestrictsAutonomousActions is true", "restrictsAutonomousActions=" + hediff.RestrictsAutonomousActions);
            }

            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            bool canTalk = pawn.health.capacities.CapableOf(PawnCapacityDefOf.Talking);
            AssertNear(moving, RoundedExpected(baseMoving, 0.00f), StageTolerance, "100% Moving matches factor 0.00");
            AssertNear(manipulation, RoundedExpected(baseManipulation, 0.00f), StageTolerance, "100% Manipulation matches factor 0.00");
            AssertNear(talking, RoundedExpected(baseTalking, 0.00f), StageTolerance, "100% Talking matches factor 0.00");
            AssertNear(consciousness, baseConsciousness, StageTolerance, "100% Consciousness unchanged");
            AssertCheck(pawn.Downed, "100% Downed is true", "downed=" + pawn.Downed);
            AssertCheck(!canTalk, "100% CapableOf(Talking) is false", "canTalk=" + canTalk + " talking=" + F(talking));
            AssertCheck(AsfrApi.IsFullySealed(pawn), "100% IsFullySealed is true", "fullySealed=" + AsfrApi.IsFullySealed(pawn));
            AssertCheck(comp.IsActionRestricted, "100% IsActionRestricted is true", "actionRestricted=" + comp.IsActionRestricted);
            AssertCheck(comp.IsLucidObserver, "100% IsLucidObserver is true", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(!comp.IsManualLucidObserver, "100% IsManualLucidObserver is false", "manualLucidObserver=" + comp.IsManualLucidObserver);
            AssertCheck(sealedCount == 1, "100% sealedCount is 1", "sealedCount=" + sealedCount);
            Schedule(15, ApplySealAgain);
        }

        private static void ApplySealAgain()
        {
            bool applied = AsfrApi.Apply(
                pawn,
                AsfrSolidificationRules.DefaultMaterialDefName,
                1.00f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            AssertCheck(applied, "100% idempotent Apply overwriteExisting accepted", "returned=" + applied);
            AssertCheck(sealedCount == 1, "sealedCount stays 1 after repeated 1.00 Apply", "sealedCount=" + sealedCount);
            Schedule(10, CheckSealIdempotent);
        }

        private static void CheckSealIdempotent()
        {
            bool fullySealed = AsfrApi.IsFullySealed(pawn);
            AssertCheck(fullySealed, "sealed state remains after idempotent Apply and wait", "fullySealed=" + fullySealed);
            AssertCheck(sealedCount == 1, "sealedCount remains strictly 1 after wait", "sealedCount=" + sealedCount);

            bool removed = AsfrApi.Remove(pawn);
            AssertCheck(removed, "Remove after 100% stage accepted", "returned=" + removed);
            Schedule(10, CheckAfterStage3Remove);
        }

        private static void CheckAfterStage3Remove()
        {
            LogReadout("after stage 3 Remove");
            bool present = AsfrApi.TryGet(pawn, out _);
            AssertCheck(!present, "after stage 3 Remove: no MEASFR_Solidification", "present=" + present);
            AssertCheck(!pawn.Downed, "after stage 3 Remove: not Downed", "downed=" + pawn.Downed);
            AssertNear(Level(PawnCapacityDefOf.Moving), baseMoving, StageTolerance, "after stage 3 Remove: Moving restored");
            AssertNear(Level(PawnCapacityDefOf.Manipulation), baseManipulation, StageTolerance, "after stage 3 Remove: Manipulation restored");
            AssertNear(Level(PawnCapacityDefOf.Talking), baseTalking, StageTolerance, "after stage 3 Remove: Talking restored");
            AssertNear(Level(PawnCapacityDefOf.Consciousness), baseConsciousness, StageTolerance, "after stage 3 Remove: Consciousness restored");
            AssertCheck(!comp.IsActionRestricted, "after stage 3 Remove: IsActionRestricted is false", "actionRestricted=" + comp.IsActionRestricted);
            AssertCheck(!comp.IsLucidObserver, "after stage 3 Remove: IsLucidObserver is false", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(!comp.IsManualLucidObserver, "after stage 3 Remove: IsManualLucidObserver is false", "manualLucidObserver=" + comp.IsManualLucidObserver);
            Schedule(0, BeginOrder1);
        }

        private static void BeginOrder1()
        {
            bool accepted = MindExpansionApi.SetLucidObserver(pawn, true);
            AssertCheck(accepted, "order1 SetLucidObserver(true) accepted", "returned=" + accepted);
            Schedule(6, CheckOrder1ManualOn);
        }

        private static void CheckOrder1ManualOn()
        {
            LogReadout("order1 manual lucid on");
            bool present = AsfrApi.TryGet(pawn, out _);
            AssertCheck(comp.IsManualLucidObserver, "order1 after SetLucidObserver(true): IsManualLucidObserver is true", "manualLucidObserver=" + comp.IsManualLucidObserver);
            AssertCheck(comp.IsLucidObserver, "order1 after SetLucidObserver(true): IsLucidObserver is true", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(comp.IsActionRestricted, "order1 after SetLucidObserver(true): IsActionRestricted is true", "actionRestricted=" + comp.IsActionRestricted);
            AssertCheck(!present, "order1 after SetLucidObserver(true): no MEASFR_Solidification", "present=" + present);

            bool applied = AsfrApi.Apply(
                pawn,
                AsfrSolidificationRules.DefaultMaterialDefName,
                1.00f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            AssertCheck(applied, "order1 full seal Apply accepted", "returned=" + applied);
            Schedule(10, CheckOrder1SealedWithManual);
        }

        private static void CheckOrder1SealedWithManual()
        {
            LogReadout("order1 sealed with manual lucid");
            bool fullySealed = AsfrApi.IsFullySealed(pawn);
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            AssertCheck(fullySealed, "order1 full seal: IsFullySealed is true", "fullySealed=" + fullySealed);
            AssertCheck(comp.IsManualLucidObserver, "order1 full seal: IsManualLucidObserver is true", "manualLucidObserver=" + comp.IsManualLucidObserver);
            AssertCheck(comp.IsLucidObserver, "order1 full seal: IsLucidObserver is true", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(comp.IsActionRestricted, "order1 full seal: IsActionRestricted is true", "actionRestricted=" + comp.IsActionRestricted);
            AssertNear(moving, 0f, StageTolerance, "order1 full seal: Moving is 0");
            AssertNear(manipulation, 0f, StageTolerance, "order1 full seal: Manipulation is 0");
            AssertNear(talking, 0f, StageTolerance, "order1 full seal: Talking is 0");
            AssertCheck(pawn.Downed, "order1 full seal: Downed is true", "downed=" + pawn.Downed);

            bool removed = AsfrApi.Remove(pawn);
            AssertCheck(removed, "order1 Remove accepted", "returned=" + removed);
            Schedule(10, CheckOrder1AfterRemove);
        }

        private static void CheckOrder1AfterRemove()
        {
            LogReadout("order1 after Remove");
            bool present = AsfrApi.TryGet(pawn, out _);
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            Info("order1 after Remove curJobDef=" + CurJobDefName());
            AssertCheck(!present, "order1 after Remove: no MEASFR_Solidification", "present=" + present);
            AssertCheck(!pawn.Downed, "order1 after Remove: not Downed", "downed=" + pawn.Downed);
            AssertNear(moving, baseMoving, StageTolerance, "order1 after Remove: Moving restored to baseline");
            AssertNear(manipulation, baseManipulation, StageTolerance, "order1 after Remove: Manipulation restored to baseline");
            AssertNear(talking, baseTalking, StageTolerance, "order1 after Remove: Talking restored to baseline");
            AssertNear(consciousness, baseConsciousness, StageTolerance, "order1 after Remove: Consciousness restored to baseline");
            AssertCheck(comp.IsManualLucidObserver, "order1 after Remove: IsManualLucidObserver is still true", "manualLucidObserver=" + comp.IsManualLucidObserver);
            AssertCheck(comp.IsLucidObserver, "order1 after Remove: IsLucidObserver is still true", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(comp.IsActionRestricted, "order1 after Remove: IsActionRestricted is still true", "actionRestricted=" + comp.IsActionRestricted);

            bool accepted = MindExpansionApi.SetLucidObserver(pawn, false);
            AssertCheck(accepted, "order1 SetLucidObserver(false) accepted", "returned=" + accepted);
            Schedule(6, CheckOrder1ManualOff);
        }

        private static void CheckOrder1ManualOff()
        {
            LogReadout("order1 manual lucid off");
            AssertCheck(!comp.IsManualLucidObserver, "order1 reset: IsManualLucidObserver is false", "manualLucidObserver=" + comp.IsManualLucidObserver);
            AssertCheck(!comp.IsActionRestricted, "order1 reset: IsActionRestricted is false", "actionRestricted=" + comp.IsActionRestricted);
            Schedule(0, BeginOrder2);
        }

        private static void BeginOrder2()
        {
            bool applied = AsfrApi.Apply(
                pawn,
                AsfrSolidificationRules.DefaultMaterialDefName,
                1.00f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            AssertCheck(applied, "order2 full seal Apply accepted", "returned=" + applied);
            Schedule(10, CheckOrder2Sealed);
        }

        private static void CheckOrder2Sealed()
        {
            LogReadout("order2 full seal");
            bool fullySealed = AsfrApi.IsFullySealed(pawn);
            AssertCheck(fullySealed, "order2 full seal: IsFullySealed is true", "fullySealed=" + fullySealed);
            AssertCheck(!comp.IsManualLucidObserver, "order2 full seal starts with IsManualLucidObserver false", "manualLucidObserver=" + comp.IsManualLucidObserver);
            AssertNear(Level(PawnCapacityDefOf.Moving), 0f, StageTolerance, "order2 full seal: Moving is 0");
            AssertNear(Level(PawnCapacityDefOf.Manipulation), 0f, StageTolerance, "order2 full seal: Manipulation is 0");
            AssertNear(Level(PawnCapacityDefOf.Talking), 0f, StageTolerance, "order2 full seal: Talking is 0");
            AssertCheck(pawn.Downed, "order2 full seal: Downed is true", "downed=" + pawn.Downed);
            AssertCheck(comp.IsLucidObserver, "order2 full seal: IsLucidObserver is true from symptom", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(comp.IsActionRestricted, "order2 full seal: IsActionRestricted is true from symptom", "actionRestricted=" + comp.IsActionRestricted);

            bool offWhileOff = MindExpansionApi.SetLucidObserver(pawn, false);
            AssertCheck(offWhileOff, "order2 SetLucidObserver(false) while already manual off accepted", "returned=" + offWhileOff);
            AssertCheck(AsfrApi.IsFullySealed(pawn), "order2 SetLucidObserver(false) leaves IsFullySealed true", "fullySealed=" + AsfrApi.IsFullySealed(pawn));
            AssertNear(Level(PawnCapacityDefOf.Moving), 0f, StageTolerance, "order2 SetLucidObserver(false): Moving stays 0");
            AssertNear(Level(PawnCapacityDefOf.Manipulation), 0f, StageTolerance, "order2 SetLucidObserver(false): Manipulation stays 0");
            AssertNear(Level(PawnCapacityDefOf.Talking), 0f, StageTolerance, "order2 SetLucidObserver(false): Talking stays 0");
            AssertCheck(pawn.Downed, "order2 SetLucidObserver(false): Downed stays true", "downed=" + pawn.Downed);

            bool on = MindExpansionApi.SetLucidObserver(pawn, true);
            AssertCheck(on, "order2 SetLucidObserver(true) accepted", "returned=" + on);
            Schedule(6, Order2ManualOff);
        }

        private static void Order2ManualOff()
        {
            bool off = MindExpansionApi.SetLucidObserver(pawn, false);
            AssertCheck(off, "order2 SetLucidObserver(false) accepted", "returned=" + off);
            Schedule(10, CheckOrder2AfterToggleOff);
        }

        private static void CheckOrder2AfterToggleOff()
        {
            LogReadout("order2 after manual toggle off");
            Hediff_AsfrSolidification current;
            bool present = AsfrApi.TryGet(pawn, out current);
            if (present)
            {
                hediff = current;
            }

            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            AssertCheck(!comp.IsManualLucidObserver, "order2 after toggle off: IsManualLucidObserver is false", "manualLucidObserver=" + comp.IsManualLucidObserver);
            AssertCheck(present, "order2 after toggle off: MEASFR_Solidification still present", "present=" + present);
            bool fullySealed = AsfrApi.IsFullySealed(pawn);
            AssertCheck(fullySealed, "order2 after toggle off: IsFullySealed is true", "fullySealed=" + fullySealed);
            if (present && hediff != null)
            {
                AssertNear(hediff.Severity, 1.00f, StageTolerance, "order2 after toggle off: Severity near 1.00");
            }
            AssertCheck(comp.IsLucidObserver, "order2 after toggle off: IsLucidObserver is true from symptom", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(comp.IsActionRestricted, "order2 after toggle off: IsActionRestricted is true from symptom", "actionRestricted=" + comp.IsActionRestricted);
            AssertNear(moving, 0f, StageTolerance, "order2 after toggle off: Moving stays 0");
            AssertNear(manipulation, 0f, StageTolerance, "order2 after toggle off: Manipulation stays 0");
            AssertNear(talking, 0f, StageTolerance, "order2 after toggle off: Talking stays 0");
            AssertCheck(pawn.Downed, "order2 after toggle off: Downed stays true", "downed=" + pawn.Downed);

            bool removed = AsfrApi.Remove(pawn);
            AssertCheck(removed, "final Remove accepted", "returned=" + removed);
            Schedule(10, CheckFinalRecovery);
        }

        private static void CheckFinalRecovery()
        {
            LogReadout("final recovery");
            bool present = AsfrApi.TryGet(pawn, out _);
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            bool canTalk = pawn.health.capacities.CapableOf(PawnCapacityDefOf.Talking);
            AssertCheck(!present, "final recovery: no MEASFR_Solidification", "present=" + present);
            AssertCheck(!comp.IsManualLucidObserver, "final recovery: IsManualLucidObserver is false", "manualLucidObserver=" + comp.IsManualLucidObserver);
            AssertCheck(!comp.IsLucidObserver, "final recovery: IsLucidObserver is false", "lucidObserver=" + comp.IsLucidObserver);
            AssertCheck(!comp.IsActionRestricted, "final recovery: IsActionRestricted is false", "actionRestricted=" + comp.IsActionRestricted);
            AssertCheck(!pawn.Downed, "final recovery: not Downed", "downed=" + pawn.Downed);
            AssertNear(moving, baseMoving, StageTolerance, "final recovery: Moving restored to baseline");
            AssertNear(manipulation, baseManipulation, StageTolerance, "final recovery: Manipulation restored to baseline");
            AssertNear(talking, baseTalking, StageTolerance, "final recovery: Talking restored to baseline");
            AssertNear(consciousness, baseConsciousness, StageTolerance, "final recovery: Consciousness restored to baseline");
            AssertCheck(canTalk == baseCanTalk, "final recovery: CapableOf(Talking) equals baseline", "canTalk=" + canTalk + " baseCanTalk=" + baseCanTalk);
            Finish(failed ? "FAIL" : "PASS");
        }

        private static void OnSurfaceSealed(Pawn sealedPawn)
        {
            if (sealedPawn == pawn)
            {
                sealedCount++;
            }
        }

        private static void LogReadout(string context)
        {
            if (pawn == null)
            {
                Info(context + " pawn=(null)");
                return;
            }

            MindExpansionDiagnostics diagnostics = MindExpansionApi.GetDiagnostics(pawn);
            bool present = AsfrApi.TryGet(pawn, out _);
            Info(context
                + " moving=" + F(Level(PawnCapacityDefOf.Moving))
                + " manipulation=" + F(Level(PawnCapacityDefOf.Manipulation))
                + " talking=" + F(Level(PawnCapacityDefOf.Talking))
                + " consciousness=" + F(Level(PawnCapacityDefOf.Consciousness))
                + " downed=" + pawn.Downed
                + " actionRestricted=" + diagnostics.ActionRestricted
                + " lucidObserver=" + diagnostics.LucidObserver
                + " manualLucid=" + diagnostics.ManualLucidObserver
                + " solidification=" + present
                + " axes(shame=" + F(MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Shame))
                + ",corruption=" + F(MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Corruption))
                + ",brainwashing=" + F(MindExpansionApi.GetAxis(pawn, MindExpansionAxis.Brainwashing))
                + ") sealedCount=" + sealedCount);
        }

        private static void AssertCheck(bool condition, string assertion, string actualDetail)
        {
            if (!condition)
            {
                failed = true;
            }

            string line = Prefix + (condition ? "PASS " : "FAIL ") + assertion + " | " + actualDetail;
            if (condition)
            {
                Log.Message(line);
            }
            else
            {
                Log.Error(line);
            }
        }

        private static void AssertNear(float actual, float expected, float tolerance, string assertion)
        {
            AssertCheck(
                Near(actual, expected, tolerance),
                assertion,
                "actual=" + F(actual) + " expected=" + F(expected) + " tol=" + F(tolerance));
        }

        private static float Level(PawnCapacityDef capacity)
        {
            return pawn.health.capacities.GetLevel(capacity);
        }

        private static float RoundedExpected(float baseline, float factor)
        {
            return GenMath.RoundedHundredth(baseline * factor);
        }

        private static float InitAxisValue(MindExpansionAxis axis)
        {
            switch (axis)
            {
                case MindExpansionAxis.Shame:
                    return initShame;
                case MindExpansionAxis.Corruption:
                    return initCorruption;
                default:
                    return initBrainwashing;
            }
        }

        private static string CurJobDefName()
        {
            if (pawn == null
                || pawn.jobs == null
                || pawn.jobs.curJob == null
                || pawn.jobs.curJob.def == null)
            {
                return "(null)";
            }

            return pawn.jobs.curJob.def.defName;
        }

        private static bool Near(float actual, float expected, float tolerance)
        {
            return !float.IsNaN(actual) && Math.Abs((double)actual - expected) <= tolerance;
        }

        private static string F(float value)
        {
            return value.ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        private static void Finish(string result)
        {
            if (finished)
            {
                return;
            }

            finished = true;
            active = false;
            Steps.Clear();
            if (subscribedSeal)
            {
                MindExpansionEvents.OnSurfaceSealed -= OnSurfaceSealed;
                subscribedSeal = false;
            }

            string line = Prefix + "RESULT=" + result;
            if (result == "FAIL")
            {
                Log.Error(line);
            }
            else
            {
                Log.Message(line);
            }

            quitFrames = 10;
        }

        private static bool HasArg(string[] args, string flag)
        {
            if (args == null)
            {
                return false;
            }

            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsSandboxSavePath()
        {
            try
            {
                string path = GenFilePaths.SaveDataFolderPath;
                if (string.IsNullOrEmpty(path))
                {
                    return false;
                }

                string full = Path.GetFullPath(path).TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                return string.Equals(
                    Path.GetFileName(full),
                    "SandboxSave",
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    public class AsfrQaGameComponent : GameComponent
    {
        public AsfrQaGameComponent(Game game)
        {
        }

        public override void StartedNewGame()
        {
            if (!AsfrQaRunner.Enabled)
            {
                return;
            }

            try
            {
                AsfrQaRunner.BeginNewGame();
            }
            catch (Exception ex)
            {
                AsfrQaRunner.HandleUnhandled(ex, "start game");
            }
        }

        public override void GameComponentTick()
        {
            if (!AsfrQaRunner.Enabled)
            {
                return;
            }

            try
            {
                AsfrQaRunner.Tick();
            }
            catch (Exception ex)
            {
                AsfrQaRunner.HandleUnhandled(ex, "game tick");
            }
        }

        public override void GameComponentUpdate()
        {
            if (!AsfrQaRunner.Enabled)
            {
                return;
            }

            try
            {
                AsfrQaRunner.Update();
            }
            catch (Exception ex)
            {
                AsfrQaRunner.HandleUnhandled(ex, "game update");
            }
        }
    }
}
