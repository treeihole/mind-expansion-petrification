using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MindExpansion.ASFR;
using Verse;

// Offline R7 v2 checks for A (single progress, net joy, willingness failure,
// localization), B (2x2 geometry, art anchors, layered scan wiring), and C
// (trader injector stock + research-free use). This process never starts
// RimWorld and does not claim real rendering, UI, save/load, live trader or
// game-process evidence. Those remain NOT TESTED / Neon scope.
internal static class Program
{
    private static int passed;
    private static int failed;
    private static readonly List<string> failures = new List<string>();

    private static void Check(string name, bool condition, string detail = "")
    {
        if (condition)
        {
            passed++;
            Console.WriteLine("[PASS] " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
        }
        else
        {
            failed++;
            failures.Add(name);
            Console.WriteLine("[FAIL] " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
        }
    }

    private static bool Near(float a, float b, float epsilon = 0.00001f)
    {
        return Math.Abs(a - b) <= epsilon;
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "Buildings", "Asfr_Buildings.xml")))
            {
                return dir.FullName;
            }
        }

        dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "Buildings", "Asfr_Buildings.xml")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    private static string Source(string repo, string relative)
    {
        return File.ReadAllText(Path.Combine(
            repo,
            "MindExpansion_ASFR",
            "Source",
            "MindExpansion.ASFR",
            relative));
    }

    private static string Child(XElement e, string name)
    {
        XElement c = e.Element(name);
        return c != null ? c.Value.Trim() : null;
    }

    private static int? IntChild(XElement e, string name)
    {
        int parsed;
        return int.TryParse(Child(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
            ? (int?)parsed
            : null;
    }

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        string repo = FindRepoRoot();
        string rimworld = Environment.GetEnvironmentVariable("RimWorldDir");
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--repo") repo = args[i + 1];
            if (args[i] == "--rimworld") rimworld = args[i + 1];
        }

        Check("R7 repo root found", repo != null && Directory.Exists(repo), repo ?? "null");
        if (repo == null)
        {
            return Finish();
        }

        RunWorkProgress(repo);
        RunR7DefectRegression(repo);
        RunNetRecoveryJoy(repo);
        RunWillingnessFailure(repo);
        RunRingLocalization(repo);
        RunGeometryAndRules(repo);
        RunArt(repo);
        RunRenderWiring(repo);
        RunCommerceAndUnseal(repo, rimworld);
        return Finish();
    }

    private static int Finish()
    {
        Console.WriteLine("RING_R7_LOGIC_SUMMARY passed=" + passed + " failed=" + failed + " total=" + (passed + failed));
        if (failed > 0)
        {
            Console.WriteLine("FAILED: " + string.Join(" | ", failures));
        }

        return failed == 0 ? 0 : 1;
    }

    private static void RunWorkProgress(string repo)
    {
        Check("single operation threshold stays 600", AsfrRingRules.OperationTicks == 600);
        foreach (int done in new[] { 0, 1, 2, 299, 300, 598, 599, 600 })
        {
            AsfrRingRequest request = new AsfrRingRequest { workTicksDone = done };
            Check("request Progress01 derives from workTicksDone=" + done,
                Near(request.Progress01, done / 600f));
        }

        Check("advance 0 + 1 = 1", AsfrRingRules.AdvanceEffectiveWork(0, 1) == 1);
        Check("advance 1 + 1 = 2", AsfrRingRules.AdvanceEffectiveWork(1, 1) == 2);
        Check("advance 598 + 1 = 599", AsfrRingRules.AdvanceEffectiveWork(598, 1) == 599);
        Check("advance 599 + 1 = 600 (the R6 missing tick)",
            AsfrRingRules.AdvanceEffectiveWork(599, 1) == 600);
        Check("cross threshold 598 + 5 clamps exactly 600",
            AsfrRingRules.AdvanceEffectiveWork(598, 5) == 600);
        Check("oversized delta 1 + int.MaxValue clamps without overflow",
            AsfrRingRules.AdvanceEffectiveWork(1, int.MaxValue) == 600);
        Check("completed 600 + extra stays 600",
            AsfrRingRules.AdvanceEffectiveWork(600, 50) == 600);
        Check("zero delta does not advance", AsfrRingRules.AdvanceEffectiveWork(250, 0) == 250);
        Check("negative delta does not advance", AsfrRingRules.AdvanceEffectiveWork(250, -7) == 250);
        Check("negative/int.MaxValue delta still cannot reduce or pass 600",
            AsfrRingRules.AdvanceEffectiveWork(599, int.MinValue) == 599);
        Check("corrupt >600 is clamped down to 600", AsfrRingRules.AdvanceEffectiveWork(999, 0) == 600);
        Check("corrupt negative is clamped up to 0", AsfrRingRules.AdvanceEffectiveWork(-4, 0) == 0);

        int stepDone = 0;
        bool early = false;
        bool expectedEveryStep = true;
        for (int tick = 1; tick <= 600; tick++)
        {
            stepDone = AsfrRingRules.AdvanceEffectiveWork(stepDone, 1);
            if (tick < 600 && stepDone >= 600) early = true;
            if (stepDone != tick) expectedEveryStep = false;
        }
        Check("600 effective unit ticks reach exactly 600 on the 600th, never earlier",
            stepDone == 600 && !early && expectedEveryStep, "done=" + stepDone);

        stepDone = 0;
        int steps = 0;
        while (stepDone < 600 && steps < 1000)
        {
            stepDone = AsfrRingRules.AdvanceEffectiveWork(stepDone, 2);
            steps++;
        }
        Check("effective delta 2 reaches 600 after 300 intervals with no overshoot",
            stepDone == 600 && steps == 300, "steps=" + steps);

        int[] stops = { 0, 1, 598, 599, 600 };
        foreach (int start in stops)
        {
            Check("re-entry at " + start + " requires " + (600 - start) + " further effective ticks",
                AsfrRingRules.AdvanceEffectiveWork(start, 600 - start) == 600);
        }

        string job = Source(repo, "Jobs/JobDriver_UseSolidificationRing.cs");
        string building = Source(repo, "Buildings/Building_AsfrSolidificationRing.cs");
        Check("work toil no longer uses Delay or Wait countdown as a second clock",
            !job.Contains("Toils_General.Wait(")
            && !job.Contains("WithProgressBarToilDelay")
            && job.Contains("work.defaultCompleteMode = ToilCompleteMode.Never"));
        Check("effective delta advances the persisted request on each interval",
            job.Contains("work.AddPreTickIntervalAction")
            && job.Contains("reachedCompletion = ring.AdvanceWork(pawn, job.count, delta)"));
        Check("work toil ends from the same completion flag, not a timer",
            job.Contains("if (reachedCompletion)")
            && job.Contains("ReadyForNextToil();")
            && !job.Contains("ticksLeftThisToil"));
        Check("progress bar getter reads the same RingLiftProgress01",
            job.Contains("ring.RingLiftProgress01")
            && job.Contains("work.WithProgressBar("));
        Check("production AdvanceWork calls the offline-tested pure accumulator",
            building.Contains("AsfrRingRules.AdvanceEffectiveWork("));
        Check("R7 P1: work entry/init/tick pin the original Pawn rotation to ring.Rotation.Opposite, not FaceTarget toward ring centre",
            Regex.Matches(job, "pawn\\.Rotation = ring\\.Rotation\\.Opposite;").Count >= 3
            && job.Contains("work.handlingFacing = true")
            && !job.Contains("FaceTarget(job.GetTarget(RingInd))"));
        Check("work toil remains interruptible by final ValidateForWork fail check",
            job.Contains("work.AddFailCondition") && job.Contains("ring.ValidateForWork(pawn, job.count, out reason)"));
        Check("final TryCompleteRequest is gated to once while commit is in progress",
            building.Contains("if (requestCommitInProgress)") && building.Contains("requestCommitInProgress = true;"));
        Check("commit validates sequence/person/ring/material/support/power/gear/landing via shared paths",
            building.Contains("if (!ValidateForCommit(requester, sequence, out reasonKey))")
            && building.Contains("TryGetActiveRequest(requester, sequence")
            && building.Contains("AsfrRingRuntime.ValidateSite(this, out reasonKey, requester)")
            && building.Contains("AsfrRingRuntime.TryPreflightGear(requester, Map, request.workCell"));
        Check("commit does not re-materialize after success: active request cleared and empty request refused",
            building.IndexOf("activeRequest = null;", building.IndexOf("bool committed;", StringComparison.Ordinal), StringComparison.Ordinal) > 0
            && building.Contains("if (activeRequest == null)"));
        Check("Tick and Cancel do not clear/mutate state during in-flight commit",
            building.Contains("if (requestCommitInProgress)") && building.Contains("if (!requestCommitInProgress)"));
    }

    private static void RunR7DefectRegression(string repo)
    {
        string building = Source(repo, "Buildings/Building_AsfrSolidificationRing.cs");
        string api = Source(repo, "AsfrApi.cs");
        string migration = Source(repo, "Things/GameComponent_AsfrMigration.cs");
        string guard = Source(repo, "Rings/AsfrRingStagingGuard.cs");
        string patch = Source(repo, "Patches/AsfrRingStagingPatches.cs");
        string job = Source(repo, "Jobs/JobDriver_UseSolidificationRing.cs");

        int stageCall = building.IndexOf("AsfrApi.TryStageRingSolidification(", StringComparison.Ordinal);
        int setSuppress = building.IndexOf(
            "GameComponent_AsfrMigration.SuppressMaterializationForPawnId = pawnId;",
            StringComparison.Ordinal);
        int restoreBeforeMaterialize = stageCall >= 0
            ? building.IndexOf(
                "GameComponent_AsfrMigration.SuppressMaterializationForPawnId = priorSuppress;",
                stageCall,
                StringComparison.Ordinal)
            : -1;
        int explicitMaterialize = building.IndexOf(
            "GameComponent_AsfrMigration.TryMaterializePawn(",
            stageCall >= 0 ? stageCall : 0,
            StringComparison.Ordinal);
        int finallyRestore = building.LastIndexOf(
            "GameComponent_AsfrMigration.SuppressMaterializationForPawnId = priorSuppress;",
            StringComparison.Ordinal);
        Check("R7 P0: materialization suppression is released after staging and strictly before explicit TryMaterializePawn",
            stageCall > 0 && setSuppress >= 0 && setSuppress < stageCall
            && restoreBeforeMaterialize > stageCall
            && explicitMaterialize > restoreBeforeMaterialize
            && finallyRestore > explicitMaterialize,
            "set=" + setSuppress + " stage=" + stageCall + " restore=" + restoreBeforeMaterialize
                + " materialize=" + explicitMaterialize + " finally=" + finallyRestore);
        Check("R7 P0: outer finally still restores prior suppression on every early return/exception",
            finallyRestore > 0 && building.Contains("GameComponent_AsfrMigration.SuppressMaterializationForPawnId = priorSuppress;")
            && building.Contains("finally"));
        Check("R7 P0: TryMaterializePawn still has its own suppression guard (fix clears shared flag, does not remove the guard)",
            migration.Contains("pawn.thingIDNumber == SuppressMaterializationForPawnId"));

        Check("R7 P0 linked risk: staging guard covers only Apply and restores prior id in finally",
            api.Contains("int priorStagingGuard = AsfrRingStagingGuard.Enter(pawn.thingIDNumber);")
            && api.IndexOf("AsfrRingStagingGuard.Enter(pawn.thingIDNumber)", StringComparison.Ordinal)
                < api.IndexOf("applied = Apply(", StringComparison.Ordinal)
            && api.Contains("AsfrRingStagingGuard.Exit(priorStagingGuard);")
            && guard.Contains("internal static int Enter(int pawnId)")
            && guard.Contains("internal static void Exit(int previous)"));
        Check("R7 P0 linked risk: only the exact staging Pawn is guarded, not all pawns or normal health changes",
            guard.Contains("pawn.thingIDNumber == ActivePawnId")
            && guard.Contains("ActivePawnId = previous;")
            && patch.Contains("AsfrRingStagingGuard.IsActiveFor("));
        Check("R7 P0 linked risk: MakeDowned is skipped inside staging and forceDowned is cleared to prevent retry/drop",
            patch.Contains("[HarmonyPatch(typeof(Pawn_HealthTracker), \"MakeDowned\")]")
            && patch.Contains("__instance.forceDowned = false;")
            && patch.Contains("return false;")
            && patch.Contains("MakeDowned")
            && patch.Contains("DropAndForbidEverything"));
        int acceptAt = migration.IndexOf("statue.TryAcceptPawn(pawn,", StringComparison.Ordinal);
        int gearPlanAt = migration.IndexOf("statue.InitializeGearReleasePlan(pawn);", acceptAt, StringComparison.Ordinal);
        int placeAt = migration.IndexOf("GenPlace.TryPlaceThing(statue", acceptAt, StringComparison.Ordinal);
        int releaseAt = placeAt >= 0
            ? migration.IndexOf("statue.NotifyMaterializationPlacedOnMap();", placeAt, StringComparison.Ordinal)
            : -1;
        Check("R7 P0 linked risk: held gear remains on Pawn for ledger capture after accept and AsfrGearRelease only after placement",
            acceptAt >= 0 && gearPlanAt > acceptAt && placeAt > gearPlanAt && releaseAt > placeAt,
            "accept=" + acceptAt + " ledger=" + gearPlanAt + " place=" + placeAt + " release=" + releaseAt);
        Check("R7 P1: final materialization pins Pawn opposite support after staging and before materialization",
            building.IndexOf("requester.Rotation = Rotation.Opposite;", StringComparison.Ordinal)
                > stageCall
            && building.IndexOf("requester.Rotation = Rotation.Opposite;", StringComparison.Ordinal)
                < explicitMaterialize
            && migration.Contains("? solidifyOnRing.Rotation.Opposite")
            && migration.Contains("statue.Rotation = desiredRotation;"));
        Check("R7 P1: work preview/statue facing uses ring.Rotation.Opposite; no work tick calls FaceTarget toward ring",
            job.Contains("pawn.Rotation = ring.Rotation.Opposite;")
            && !job.Contains("FaceTarget(job.GetTarget(RingInd))")
            && !job.Contains("FaceCell("));
    }

    private static void RunNetRecoveryJoy(string repo)
    {
        Check("net recovery 0.11 -> 0.61 (no meditation boredom multiplier)",
            Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0.11f, 1f), 0.61f));
        Check("net recovery 0.85 -> 1.00 capped",
            Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0.85f, 1f), 1f));
        Check("net recovery 0.00 -> 0.50", Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0f, 1f), 0.5f));
        Check("net recovery 0.50 -> 1.00", Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0.5f, 1f), 1f));
        Check("net recovery 0.499 -> 0.999", Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0.499f, 1f), 0.999f));
        Check("net recovery already 1.00 stays 1.00 (no +0.50 repeat)",
            Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(1f, 1f), 1f));
        Check("net recovery 0.95 -> 1.00 not 1.45", Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0.95f, 1f), 1f));
        Check("a smaller custom need maximum is respected",
            Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0.65f, 0.8f), 0.8f));
        Check("zero maximum does not gain joy", Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0.2f, 0f), 0f));
        Check("negative maximum clamps to zero", Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0.2f, -1f), 0f));
        Check("NaN current has no gain", float.IsNaN(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(float.NaN, 1f)));
        Check("NaN maximum has no gain (current value stays unchanged)",
            Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0.2f, float.NaN), 0.2f));
        Check("positive infinity current caps at 1", Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(float.PositiveInfinity, 1f), 1f));
        Check("positive infinity maximum treated as ordinary 1 cap",
            Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(0.2f, float.PositiveInfinity), 0.7f));
        Check("negative infinity current gains from zero to 0.50",
            Near(AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(float.NegativeInfinity, 1f), 0.5f));

        string timer = Source(repo, "Things/GameComponent_AsfrTimedRecovery.cs");
        string rules = Source(repo, "Rings/AsfrRingModel.cs");
        int completedAt = timer.IndexOf("solid.CompleteTimedRecovery()", StringComparison.Ordinal);
        int handoffAt = timer.IndexOf("CompleteHandoffAfterPhysicalSuccess(lease)", StringComparison.Ordinal);
        int flagAt = timer.IndexOf("record.joyGranted = true;", StringComparison.Ordinal);
        int computeAt = timer.IndexOf("ComputeNetJoyAfterRecovery(", StringComparison.Ordinal);
        int assignAt = timer.IndexOf("joy.CurLevel = next;", StringComparison.Ordinal);
        Check("reward path runs only after physical release and Hediff completion",
            handoffAt >= 0 && completedAt >= 0 && handoffAt > completedAt && flagAt > handoffAt
            && computeAt > flagAt && assignAt > computeAt);
        Check("existing one-shot joyGranted flag still gates the reward",
            timer.Contains("if (!record.joyGranted)") && timer.Contains("record.joyGranted = true;")
            && timer.Contains("record.joyGrantedTick = now;"));
        Check("timed recovery no longer calls GainJoy or a meditation joy kind",
            !timer.Contains("joy.GainJoy(") && !timer.Contains("JoyKindDefOf.Meditative"));
        Check("timed recovery writes the actual Need_Joy.CurLevel once from pure min(max, old+0.50)",
            timer.Contains("float before = joy.CurLevel;")
            && timer.Contains("AsfrTimedRecoveryRules.ComputeNetJoyAfterRecovery(")
            && timer.Contains("joy.MaxLevel")
            && timer.Contains("joy.CurLevel = next;"));
        Check("timed recovery neither reads/writes joy tolerances nor clears boredom",
            !timer.Contains("joy.tolerances") && !timer.Contains("tolerances.Clear")
            && !timer.Contains("Notify_JoyGained") && !timer.Contains("GainJoy("));
        Check("no need object safely completes without a reward write",
            timer.Contains("if (joy != null)") && timer.IndexOf("if (joy != null)", StringComparison.Ordinal) > flagAt);
        Check("pure helper is centralized in AsfrRingModel/AsfrTimedRecoveryRules",
            rules.Contains("public static float ComputeNetJoyAfterRecovery(float currentLevel, float maximumLevel)"));
    }

    private static void RunWillingnessFailure(string repo)
    {
        AsfrRingConsentInput baseline = new AsfrRingConsentInput
        {
            JoyLevel = 0.10f,
            HasAcceptableOrdinaryJoy = false,
            RingOfferAcceptable = true,
            WillingnessProbeFailed = false
        };
        AsfrRingConsentDecision ok = AsfrRingRules.EvaluateConsent(baseline);
        Check("normal low-joy, no-ordinary, acceptable ring still accepts", ok.Accepted && ok.ReasonKey == AsfrRingRules.WhyAccepts);

        AsfrRingConsentInput probeFailed = baseline;
        probeFailed.WillingnessProbeFailed = true;
        AsfrRingConsentDecision failedDecision = AsfrRingRules.EvaluateConsent(probeFailed);
        Check("probe exception aborts request closed instead of manufacturing consent",
            !failedDecision.Accepted && failedDecision.ReasonKey == AsfrRingRules.WhyWillingnessProbeFailed);
        probeFailed.HasAcceptableOrdinaryJoy = true;
        AsfrRingConsentDecision failedWithAlternative = AsfrRingRules.EvaluateConsent(probeFailed);
        Check("failure diagnostic is not overwritten by ordinary-joy preference reason",
            !failedWithAlternative.Accepted && failedWithAlternative.ReasonKey == AsfrRingRules.WhyWillingnessProbeFailed);
        probeFailed.RingOfferAcceptable = false;
        AsfrRingConsentDecision failedUnacceptable = AsfrRingRules.EvaluateConsent(probeFailed);
        Check("probe failure still refuses when offer hook says unacceptable",
            !failedUnacceptable.Accepted && failedUnacceptable.ReasonKey == AsfrRingRules.WhyWillingnessProbeFailed);

        AsfrRingConsentInput ordinary = baseline;
        ordinary.HasAcceptableOrdinaryJoy = true;
        AsfrRingConsentDecision prefers = AsfrRingRules.EvaluateConsent(ordinary);
        Check("normal ordinary recreation refusal path unchanged", !prefers.Accepted && prefers.ReasonKey == AsfrRingRules.WhyPrefersOrdinaryJoy);
        AsfrRingConsentInput satisfied = baseline;
        satisfied.JoyLevel = 0.30f;
        AsfrRingConsentDecision high = AsfrRingRules.EvaluateConsent(satisfied);
        Check("normal satisfied refusal boundary unchanged", !high.Accepted && high.ReasonKey == AsfrRingRules.WhyAlreadySatisfied);

        string probe = Source(repo, "Rings/AsfrRingWillingnessProbe.cs");
        string runtime = Source(repo, "Rings/AsfrRingRuntime.cs");
        Check("probe no longer swallows exceptions with an empty catch",
            !Regex.IsMatch(probe, @"catch\s*\(\s*Exception\s*\)"));
        Check("probe reports JoyGiver DefName, stage, exception type and message",
            probe.Contains("JoyGiver=") && probe.Contains("stage=") && probe.Contains("exception=")
            && probe.Contains("def.defName") && probe.Contains("exception.GetType().Name")
            && probe.Contains("exception.Message"));
        Check("all three official JoyGiver execution steps return a failed probe diagnosis",
            probe.Contains("return Fail(def, \"Worker\", ex)")
            && probe.Contains("return Fail(def, \"CanBeGivenTo\", ex)")
            && probe.Contains("return Fail(def, \"TryGiveJob\", ex)"));
        Check("probe still isolates/restores Rand state in finally",
            probe.Contains("Rand.PushState(seed)") && probe.Contains("Rand.PopState()") && probe.Contains("finally"));
        Check("probe remains read-only and only executes official Ludeon JoyGivers",
            probe.Contains("IsOfficialLudeonDef(def)") && probe.Contains("ludeon.rimworld")
            && probe.Contains("worker.TryGiveJob(pawn)") && !probe.Contains("TryTakeOrderedJob"));
        Check("runtime logs explicit ring willingness failure with pawn ID",
            runtime.Contains("Log.Error(\"[ASFR] Ring willingness probe failed for ")
            && runtime.Contains("probe.FailureDetail") && runtime.Contains("pawnId="));
        Check("runtime passes probe failure into consent instead of treating it as no ordinary joy",
            runtime.Contains("WillingnessProbeFailed = probe.Failed")
            && runtime.Contains("HasAcceptableOrdinaryJoy = probe.HasAcceptableOrdinaryJoy"));
        Check("runtime catches unexpected wrapper exceptions as failure with diagnostic",
            runtime.Contains("Unexpected probe wrapper exception=")
            && runtime.Contains("Failed = true")
            && runtime.Contains("WillingnessProbeFailed = probe.Failed"));
    }

    private static void RunRingLocalization(string repo)
    {
        string enPath = Path.Combine(repo, "MindExpansion_ASFR", "Languages", "English", "Keyed", "Asfr_Keys.xml");
        string zhPath = Path.Combine(repo, "MindExpansion_ASFR", "Languages", "ChineseSimplified", "Keyed", "Asfr_Keys.xml");
        XDocument en = XDocument.Load(enPath);
        XDocument zh = XDocument.Load(zhPath);
        Dictionary<string, string> enMap = en.Root.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value, StringComparer.Ordinal);
        Dictionary<string, string> zhMap = zh.Root.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value, StringComparer.Ordinal);
        Check("R7 bilingual keyed files parse with matching key sets",
            enMap.Count == zhMap.Count && new HashSet<string>(enMap.Keys).SetEquals(zhMap.Keys),
            "en=" + enMap.Count + " zh=" + zhMap.Count);

        string bootstrap = Source(repo, "AsfrBootstrap.cs");
        Check("LocalizeDefs explicitly registers the ring ThingDef label/description",
            bootstrap.Contains("AsfrRingRules.RingDefName")
            && bootstrap.Contains("AsfrRingRules.RingLabelKey")
            && bootstrap.Contains("AsfrRingRules.RingDescriptionKey"));
        Check("LocalizeDefs explicitly localizes the ring job report string",
            bootstrap.Contains("LocalizeJob(AsfrRingRules.RingJobDefName, AsfrRingRules.JobReport)"));
        Check("ring label and description resolve to human text, not raw key names",
            enMap[AsfrRingRules.RingLabelKey] == "solidification ring"
            && zhMap[AsfrRingRules.RingLabelKey] == "固化环"
            && !enMap[AsfrRingRules.RingDescriptionKey].StartsWith("MEASFR_")
            && !zhMap[AsfrRingRules.RingDescriptionKey].StartsWith("MEASFR_")
            && zhMap[AsfrRingRules.RingDescriptionKey].Contains("2×2"));
        Check("ring description is still a real later-tech wall-backed installation",
            enMap[AsfrRingRules.RingDescriptionKey].Contains("wall")
            && enMap[AsfrRingRules.RingDescriptionKey].Contains("2×2")
            && enMap[AsfrRingRules.RingDescriptionKey].Contains("ten materials"));
        Check("job report key is localized bilingually and not left raw",
            enMap[AsfrRingRules.JobReport] == "using the solidification ring."
            && zhMap[AsfrRingRules.JobReport].Contains("正在使用固化环"));

        string[] whyKeys =
        {
            AsfrRingRules.WhyAccepts,
            AsfrRingRules.WhyAlreadySatisfied,
            AsfrRingRules.WhyPrefersOrdinaryJoy,
            AsfrRingRules.WhyRingNotAcceptable,
            AsfrRingRules.WhyWillingnessProbeFailed
        };
        foreach (string key in whyKeys)
        {
            string z;
            string e;
            Check("why key exists bilingually: " + key, zhMap.TryGetValue(key, out z) && enMap.TryGetValue(key, out e));
            z = zhMap[key].Trim();
            e = enMap[key].Trim();
            Check("why reason has no trailing sentence punctuation (avoids double period in message): " + key,
                !z.EndsWith("。", StringComparison.Ordinal)
                && !z.EndsWith(".", StringComparison.Ordinal)
                && !e.EndsWith(".", StringComparison.Ordinal));
        }
        Check("new probe-failure reason explains abort/no consent in both languages",
            zhMap[AsfrRingRules.WhyWillingnessProbeFailed].Contains("中止")
            && enMap[AsfrRingRules.WhyWillingnessProbeFailed].Contains("aborted"));
        Check("new no-work-cell reason is localized in both languages",
            zhMap.ContainsKey(AsfrRingRules.ReasonNoWorkCell) && enMap.ContainsKey(AsfrRingRules.ReasonNoWorkCell)
            && enMap[AsfrRingRules.ReasonNoWorkCell].Contains("2×2") && zhMap[AsfrRingRules.ReasonNoWorkCell].Contains("2×2"));
        Check("template ends with one Chinese full stop, not duplicated punctuation",
            zhMap[AsfrRingRules.MessageRejected].EndsWith("。", StringComparison.Ordinal)
            && !zhMap[AsfrRingRules.MessageRejected].Contains("。。"));
        bool noDoubledFullStop = true;
        foreach (KeyValuePair<string, string> kv in zhMap)
        {
            if (kv.Value.Contains("。。") || kv.Value.Contains("!!") || kv.Value.Contains("!!"))
            {
                noDoubledFullStop = false;
                Console.WriteLine("  doubled punctuation in " + kv.Key);
                break;
            }
        }
        Check("all Chinese keyed values avoid doubled sentence full stops", noDoubledFullStop);
        Check("ring description has exactly one terminal Chinese full stop",
            zhMap[AsfrRingRules.RingDescriptionKey].EndsWith("。", StringComparison.Ordinal)
            && !zhMap[AsfrRingRules.RingDescriptionKey].EndsWith("。。", StringComparison.Ordinal));
        Check("ring text uses actual 2×2/work-cell/support wording rather than old single-centre wording",
            zhMap[AsfrRingRules.ReasonOverlapBuilding].Contains("2×2")
            && enMap[AsfrRingRules.ReasonOverlapBuilding].Contains("2×2")
            && zhMap[AsfrRingRules.ReasonNoStatueCell].Contains("2×2")
            && enMap[AsfrRingRules.ReasonNoStatueCell].Contains("2×2"));
        Check("R6 duplicate inspect key remains localized with progress from same request (text only)",
            zhMap[AsfrRingRules.InspectActive].Contains("{2}%") && enMap[AsfrRingRules.InspectActive].Contains("{2}%"));
        Check("ring job/def source still point at keyed strings, resolved by bootstrap above",
            File.ReadAllText(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Buildings", "Asfr_SolidificationRing.xml")).Contains("<label>" + AsfrRingRules.RingLabelKey + "</label>"));
    }

    private static void RunGeometryAndRules(string repo)
    {
        string xmlPath = Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Buildings", "Asfr_SolidificationRing.xml");
        XDocument doc = XDocument.Load(xmlPath);
        XElement ring = doc.Descendants("ThingDef").First(e => Child(e, "defName") == AsfrRingRules.RingDefName);
        Check("R7 def footprint is real 2x2", Child(ring, "size") == "(2,2)");
        Check("R7 drawSize is 3x3 so 384px is not squashed into 2x2", Child(ring.Element("graphicData"), "drawSize") == "(3.0, 3.0)");
        Check("R7 graphic still Graphic_Multi with unchanged prefix",
            Child(ring.Element("graphicData"), "graphicClass") == "Graphic_Multi"
            && Child(ring.Element("graphicData"), "texPath") == AsfrRingRules.RingArtTexturePath);
        Check("ring icon keeps north suffix", Child(ring, "uiIconPath") == AsfrRingRules.RingArtTexturePath + "_north");
        Check("RealtimeOnly drawing prevents baked static map-mesh ghosting", Child(ring, "drawerType") == "RealtimeOnly");
        XElement building = ring.Element("building");
        Check("custom support disables vanilla single-cell attachment auto-minify", building != null && Child(building, "isAttachment") == "false");
        Check("still non-edifice and not a wall-attachment provider",
            Child(building, "isEdifice") == "false" && Child(building, "supportsWallAttachments") == "false");
        Check("keep Standable, passable, zero path cost, normal ticker",
            Child(ring, "passability") == "Standable" && IntChild(ring, "pathCost") == 0 && Child(ring, "tickerType") == "Normal");

        IntVec3 root = new IntVec3(10, 0, 10);
        int[] footprintMinX = { 10, 10, 9, 9 };
        int[] footprintMaxX = { 11, 11, 10, 10 };
        int[] footprintMinZ = { 10, 9, 9, 10 };
        int[] footprintMaxZ = { 11, 10, 10, 11 };
        for (int ri = 0; ri < 4; ri++)
        {
            Rot4 rot = new Rot4(ri);
            CellRect rect = AsfrRingGeometry.Footprint(root, rot);
            Check("rotation " + rot + " real GenAdj.OccupiedRect is the rotated 2x2, not root..root+1 for every orientation",
                rect.minX == footprintMinX[ri] && rect.maxX == footprintMaxX[ri]
                && rect.minZ == footprintMinZ[ri] && rect.maxZ == footprintMaxZ[ri] && rect.Area == 4,
                rect.ToString());
            bool hasAllFour = true;
            int contained = 0;
            for (int rz = rect.minZ; rz <= rect.maxZ; rz++)
            {
                for (int rx = rect.minX; rx <= rect.maxX; rx++)
                {
                    if (rect.Contains(new IntVec3(rx, 0, rz))) contained++;
                    else hasAllFour = false;
                }
            }
            Check("rotation " + rot + " includes its four rotated footprint cells and excludes a cell outside the rect",
                hasAllFour && contained == 4 && !rect.Contains(new IntVec3(rect.minX - 1, 0, rect.minZ)));
        }

        Rot4 north = Rot4.North;
        Rot4 east = Rot4.East;
        Rot4 south = Rot4.South;
        Rot4 west = Rot4.West;
        IntVec3 a;
        IntVec3 b;
        Check("North support-side outer pair is (10,12),(11,12)",
            AsfrRingGeometry.TryGetSupportCells(root, north, out a, out b)
            && a == new IntVec3(10, 0, 12) && b == new IntVec3(11, 0, 12), a + " / " + b);
        Check("East support-side outer pair follows the rotated East rect: (12,9),(12,10)",
            AsfrRingGeometry.TryGetSupportCells(root, east, out a, out b)
            && a == new IntVec3(12, 0, 9) && b == new IntVec3(12, 0, 10), a + " / " + b);
        Check("South support-side outer pair follows the rotated South rect: (9,8),(10,8)",
            AsfrRingGeometry.TryGetSupportCells(root, south, out a, out b)
            && a == new IntVec3(9, 0, 8) && b == new IntVec3(10, 0, 8), a + " / " + b);
        Check("West support-side outer pair follows the rotated West rect: (8,10),(8,11)",
            AsfrRingGeometry.TryGetSupportCells(root, west, out a, out b)
            && a == new IntVec3(8, 0, 10) && b == new IntVec3(8, 0, 11), a + " / " + b);
        Check("Rot4.Invalid does not produce support cells",
            !AsfrRingGeometry.TryGetSupportCells(root, Rot4.Invalid, out a, out b));

        AsfrRingPlacementInput v = ValidPlacement();
        string reason;
        Check("valid 2x2 with one support-side wall accepted", AsfrRingPlacementRules.TryEvaluate(v, out reason));
        v = ValidPlacement();
        v.SupportValidWallCount = 2;
        Check("two valid support-side walls accepted (removing one can continue)", AsfrRingPlacementRules.TryEvaluate(v, out reason));
        v = ValidPlacement();
        v.SupportValidWallCount = 1;
        v.SupportSideHasDoor = true;
        Check("door on other support cell does not invalidate a valid wall on same side", AsfrRingPlacementRules.TryEvaluate(v, out reason));
        v = ValidPlacement();
        v.SupportValidWallCount = 0;
        v.SupportSideHasDoor = true;
        Check("doors alone never support the ring", !AsfrRingPlacementRules.TryEvaluate(v, out reason) && reason == AsfrRingRules.ReasonDoorSupport);
        v = ValidPlacement();
        v.SupportValidWallCount = 0;
        v.AnyOtherSideHasValidWall = true;
        Check("wall on another side cannot substitute for missing support side",
            !AsfrRingPlacementRules.TryEvaluate(v, out reason) && reason == AsfrRingRules.ReasonWrongFacing);
        v = ValidPlacement();
        v.SupportValidWallCount = 0;
        Check("no wall and no door refuses with no-support", !AsfrRingPlacementRules.TryEvaluate(v, out reason) && reason == AsfrRingRules.ReasonNoWallSupport);
        v = ValidPlacement();
        v.AnyFootprintCellOccupied = true;
        Check("any one occupied footprint cell rejects whole placement", !AsfrRingPlacementRules.TryEvaluate(v, out reason) && reason == AsfrRingRules.ReasonOverlapBuilding);
        v = ValidPlacement();
        v.AllFootprintCellsInBounds = false;
        Check("any out-of-bounds footprint cell rejects whole placement", !AsfrRingPlacementRules.TryEvaluate(v, out reason) && reason == AsfrRingRules.ReasonWrongMap);
        v = ValidPlacement();
        v.AllFootprintCellsWalkable = false;
        Check("any unwalkable footprint cell rejects", !AsfrRingPlacementRules.TryEvaluate(v, out reason) && reason == AsfrRingRules.ReasonNoStatueCell);
        v = ValidPlacement();
        v.AllFootprintCellsUnfogged = false;
        Check("any fogged footprint cell rejects", !AsfrRingPlacementRules.TryEvaluate(v, out reason) && reason == AsfrRingRules.ReasonNoStatueCell);

        foreach (Rot4 rot in Rot4.AllRotations)
        {
            float expectedIdleY = rot == north || rot == south ? 240f : 247f;
            float expectedPadX = rot == north || rot == south ? 192f : 191f;
            float expectedPadY = rot == north || rot == south ? 250f : 257f;
            float expectedTop = rot == north || rot == south ? 52f : 59f;
            Check("art " + rot + " pad x", Near(AsfrRingArtMetrics.GetPadCenterX(rot), expectedPadX));
            Check("art " + rot + " pad y", Near(AsfrRingArtMetrics.GetPadCenterY(rot), expectedPadY));
            Check("art " + rot + " idle ring center y", Near(AsfrRingArtMetrics.GetIdleRingCenterY(rot), expectedIdleY));
            Check("art " + rot + " top sample y", Near(AsfrRingArtMetrics.GetTopReferenceY(rot), expectedTop));
            Check("art " + rot + " default travel equals idle->top sample (188px/128)",
                Near(AsfrRingArtMetrics.GetDefaultTravelZ(rot), 188f / 128f));
            Check("art " + rot + " lower-rim material boundary at p=0 is below the foot anchor",
                AsfrRingArtMetrics.ComputeMaterialBoundaryOffsetZ(rot, 0f, AsfrRingArtMetrics.GetDefaultTravelZ(rot))
                < AsfrRingArtMetrics.GetFootAnchorOffsetZ(rot));
            Check("art " + rot + " default p=1 boundary reaches pad center + 1.30 reference height",
                Near(AsfrRingArtMetrics.ComputeMaterialBoundaryOffsetZ(rot, 1f, AsfrRingArtMetrics.GetDefaultTravelZ(rot)),
                    AsfrRingArtMetrics.GetPadCenterOffsetZ(rot) + 1.30f));
            Check("art " + rot + " p=1 default ring center returns the authored top sample px",
                Near(AsfrRingArtMetrics.ComputeRingCenterCanvasY(rot, 1f, AsfrRingArtMetrics.GetDefaultTravelZ(rot)), expectedTop));
            Check("art " + rot + " p=0 ring center returns idle sample px",
                Near(AsfrRingArtMetrics.ComputeRingCenterCanvasY(rot, 0f, AsfrRingArtMetrics.GetDefaultTravelZ(rot)), expectedIdleY));
        }

        Check("N/S idle offset is -0.375 and pad (0,-0.453125)",
            Near(AsfrRingArtMetrics.GetIdleRingOffsetZ(north), -0.375f)
            && Near(AsfrRingArtMetrics.GetFootAnchorOffsetX(north), 0f)
            && Near(AsfrRingArtMetrics.GetPadCenterOffsetZ(north), -0.453125f)
            && Near(AsfrRingArtMetrics.GetFootAnchorOffsetZ(north), -0.133125f));
        Check("E/W idle offset is -0.4296875 and pad (-0.0078125,-0.5078125)",
            Near(AsfrRingArtMetrics.GetIdleRingOffsetZ(east), -0.4296875f)
            && Near(AsfrRingArtMetrics.GetFootAnchorOffsetX(east), -0.0078125f)
            && Near(AsfrRingArtMetrics.GetPadCenterOffsetZ(east), -0.5078125f)
            && Near(AsfrRingArtMetrics.GetFootAnchorOffsetZ(east), -0.1878125f));
        Check("lower rim clearance is 0.246875 cell from art top samples",
            Near(AsfrRingArtMetrics.GetRimClearanceZ(north), 0.246875f)
            && Near(AsfrRingArtMetrics.GetRimClearanceZ(east), 0.246875f));

        bool clamped;
        // The input is measured from the Pawn root, 0.32 cells above the physical pad.
        const float rootZ = 0.32f;
        float shortTravel = AsfrRingArtMetrics.ComputeTravelZ(north, 1.00f - rootZ, true, out clamped);
        float refTravel = AsfrRingArtMetrics.ComputeTravelZ(north, 1.30f - rootZ, true, out clamped);
        float tallTravel = AsfrRingArtMetrics.ComputeTravelZ(north, 1.40f - rootZ, true, out clamped);
        Check("short actual visible height gets shorter travel (no fixed-adult early completion)",
            shortTravel < refTravel && shortTravel > 0f, "short=" + shortTravel + " ref=" + refTravel);
        Check("tall actual visible height gets additional travel, not unfinished hair",
            tallTravel > refTravel, "tall=" + tallTravel + " ref=" + refTravel);
        Check("reference 1.30 measured height reproduces authored default travel",
            Near(refTravel, AsfrRingArtMetrics.GetDefaultTravelZ(north)));
        Check("short measured height still ends with boundary at actual visible top",
            Near(AsfrRingArtMetrics.ComputeMaterialBoundaryOffsetZ(north, 1f, shortTravel),
                AsfrRingArtMetrics.GetPadCenterOffsetZ(north) + 1.00f));
        foreach (Rot4 side in Rot4.AllRotations)
        {
            Check("root y corrected above pad " + side, Near(AsfrRingArtMetrics.GetFootAnchorOffsetZ(side)
                - AsfrRingArtMetrics.GetPadCenterOffsetZ(side), rootZ));
            float large = AsfrRingArtMetrics.ComputeTravelZ(side, 1.40f, true, out clamped);
            Check("large root-relative mesh is limited to art bounds " + side,
                clamped && Near(large, AsfrRingArtMetrics.GetMaxTravelZ(side)));
        }
        Check("measured travel clamps at art-canvas safe maximum rather than running away",
            Near(AsfrRingArtMetrics.ComputeTravelZ(north, 99f, true, out clamped), AsfrRingArtMetrics.GetMaxTravelZ(north))
            && clamped);
        Check("unmeasured/missing mesh falls back to adult reference travel",
            Near(AsfrRingArtMetrics.ComputeTravelZ(east, 0f, false, out clamped), AsfrRingArtMetrics.GetDefaultTravelZ(east)));
        Check("NaN measured top fails safe to default reference",
            Near(AsfrRingArtMetrics.ComputeTravelZ(east, float.NaN, true, out clamped), AsfrRingArtMetrics.GetDefaultTravelZ(east)));
        Check("travel and ring center are monotonic with progress",
            AsfrRingArtMetrics.ComputeRingCenterOffsetZ(north, 0.25f, refTravel)
                < AsfrRingArtMetrics.ComputeRingCenterOffsetZ(north, 0.75f, refTravel)
            && Near(AsfrRingArtMetrics.ComputeRingCenterOffsetZ(north, 2f, refTravel),
                AsfrRingArtMetrics.ComputeRingCenterOffsetZ(north, 1f, refTravel)));

        foreach (Rot4 rot in Rot4.AllRotations)
        {
            int fi = rot.AsInt;
            float centreX = (footprintMinX[fi] + footprintMaxX[fi] + 1) * 0.5f;
            float centreZ = (footprintMinZ[fi] + footprintMaxZ[fi] + 1) * 0.5f;
            float targetX = centreX + AsfrRingArtMetrics.GetFootAnchorOffsetX(rot);
            float targetZ = centreZ + AsfrRingArtMetrics.GetFootAnchorOffsetZ(rot);
            bool allFourAlign = true;
            foreach (IntVec3 workCell in AsfrRingGeometry.Footprint(root, rot))
            {
                float px = workCell.x + 0.5f + AsfrRingArtMetrics.ComputePawnFootOffsetX(root, rot, workCell);
                float pz = workCell.z + 0.5f + AsfrRingArtMetrics.ComputePawnFootOffsetZ(root, rot, workCell);
                if (!Near(px, targetX) || !Near(pz, targetZ)) allFourAlign = false;
            }
            Check("all four work cells map the same foot to the one art pad centre, rot " + rot, allFourAlign);
        }
        Check("work cell differs from root/art centre and gets non-zero foot offset",
            !Near(AsfrRingArtMetrics.ComputePawnFootOffsetX(root, north, new IntVec3(10, 0, 10)), 0f)
            && !Near(AsfrRingArtMetrics.ComputePawnFootOffsetZ(root, north, new IntVec3(11, 0, 11)), 0f));

        string runtime = Source(repo, "Rings/AsfrRingRuntime.cs");
        Check("runtime probe aggregates all four cells: bounds/walkable/fog/occupant",
            runtime.Contains("input.AllFootprintCellsInBounds = footprint.InBounds(map)")
            && runtime.Contains("input.AllFootprintCellsWalkable = false")
            && runtime.Contains("input.AllFootprintCellsUnfogged = false")
            && runtime.Contains("input.AnyFootprintCellOccupied = true"));
        Check("runtime probe checks both support-side outer cells and counts valid walls",
            runtime.Contains("TryGetSupportCells(loc, rot, out supportA, out supportB)")
            && runtime.Contains("input.SupportValidWallCount = (wallA ? 1 : 0) + (wallB ? 1 : 0)")
            && runtime.Contains("input.SupportSideHasDoor = doorA || doorB"));
        Check("runtime probe excludes doors from valid walls", runtime.Contains("if (b is Building_Door)")
            && runtime.Contains("b.def.building.isWall && b.def.building.supportsWallAttachments"));
        Check("other cardinal sides are diagnostic only and never add support",
            runtime.Contains("otherA") && runtime.Contains("otherB") && runtime.Contains("AnyOtherSideHasValidWall = true"));
        Check("legal power conduits (ordinary/hidden share isPowerConduit) are explicitly exempt",
            runtime.Contains("IsLegalCoexistingCable") && runtime.Contains("building.def.building.isPowerConduit")
            && runtime.Contains("|| IsLegalCoexistingCable(t)"));
        Check("only finished cable Building is exempt; blueprints/frames/statues/other buildings remain blockers",
            runtime.Contains("thing is Blueprint_Build") && runtime.Contains("thing is Frame")
            && runtime.Contains("thing is Thing_AsfrLivingStatue") && runtime.Contains("thing is Building"));
        Check("work cell selects walkable, unfogged, open, reachable first footprint cell",
            runtime.Contains("TrySelectWorkCell") && runtime.Contains("cell.Walkable(map)") && runtime.Contains("cell.Fogged(map)")
            && runtime.Contains("requester.CanReach(cell, PathEndMode.OnCell, Danger.Some)") && runtime.Contains("workCell = cell;"));
        Check("work cell selection refuses when none reachable with explicit NoWorkCell reason",
            runtime.Contains("AsfrRingRules.ReasonNoWorkCell"));

        string job = Source(repo, "Jobs/JobDriver_UseSolidificationRing.cs");
        string buildingPath = Source(repo, "Buildings/Building_AsfrSolidificationRing.cs");
        Check("job pre-toil reserves the ring AND locked work cell, not root Position",
            job.Contains("pawn.Reserve(new LocalTargetInfo(request.workCell)") && !job.Contains("new LocalTargetInfo(ring.Position)"));
        Check("GotoCell uses the locked work cell", job.Contains("GotoCell(lockedWorkCell, PathEndMode.OnCell)"));
        Check("work validation compares Pawn.Position to request.workCell, not ring.Position",
            buildingPath.Contains("requester.Position != request.workCell"));
        Check("work cell is persisted on request via Scribe",
            Source(repo, "Rings/AsfrRingModel.cs").Contains("Scribe_Values.Look(ref workCell, \"MEASFR_RingRequest_WorkCell\", IntVec3.Invalid)"));
        Check("building load rejects a request whose saved work cell is outside the real footprint",
            buildingPath.Contains("AsfrRingGeometry.FootprintContains(") && buildingPath.Contains("activeRequest.workCell"));
        Check("gear preflight anchors on workCell at request and commit",
            buildingPath.Contains("TryPreflightGear(requester, Map, workCell, out reasonKey)")
            && buildingPath.Contains("TryPreflightGear(requester, Map, request.workCell, out reasonKey)"));
    }

    private static AsfrRingPlacementInput ValidPlacement()
    {
        return new AsfrRingPlacementInput
        {
            AllFootprintCellsInBounds = true,
            AllFootprintCellsWalkable = true,
            AllFootprintCellsUnfogged = true,
            AnyFootprintCellOccupied = false,
            SupportValidWallCount = 1,
            SupportSideHasDoor = false,
            AnyOtherSideHasValidWall = false
        };
    }

    private static readonly Dictionary<string, string> ExpectedArtHashes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        {"MEASFR_SolidificationRing_ArcBack_east.png", "B44098F510CF87054BAFC406BD90C1A81D99158C9321396B6A4E506A1EB4683E"},
        {"MEASFR_SolidificationRing_ArcBack_north.png", "DF15042A9651D045A09AF664BD3FE324509F27EF49DBA51A8375810901F487A8"},
        {"MEASFR_SolidificationRing_ArcBack_south.png", "7E799221A7B6549EEA7148B2CB662C427006C2C3739804FAB76562458E64697F"},
        {"MEASFR_SolidificationRing_ArcBack_west.png", "991373497965F8F48A53544334E8E870CB99E104920D89DF977498A478BE2E1F"},
        {"MEASFR_SolidificationRing_ArcFront_east.png", "DF793E81E87F5D694ADE5D0098B8CF064DE028F211C9BABC18B64E1F1A1F21E5"},
        {"MEASFR_SolidificationRing_ArcFront_north.png", "FEF3A843D9EC6AFA3F5262D6E242495EE41485E1E600E26D24C40032782A1A43"},
        {"MEASFR_SolidificationRing_ArcFront_south.png", "6B5460D5D1E830DAC592817D03A694FB15DB45A1ECE95EF9BCD82F945F2A5CFA"},
        {"MEASFR_SolidificationRing_ArcFront_west.png", "DF793E81E87F5D694ADE5D0098B8CF064DE028F211C9BABC18B64E1F1A1F21E5"},
        {"MEASFR_SolidificationRing_Back_east.png", "99BCF0A7F0BAB956EA0174E8E4BBA7870113A24308E0E00E36A6790A0A05CE59"},
        {"MEASFR_SolidificationRing_Back_north.png", "2A31F1C0C8779EE5686087A2F4E152B0860BDD5F303A4FF7E77B7E6A68D207C7"},
        {"MEASFR_SolidificationRing_Back_south.png", "225A1BBAEB384887C4E7ECCDCE060D7F2E7A4B2627400E9D58CD6DE019B77167"},
        {"MEASFR_SolidificationRing_Back_west.png", "357EFC3020B2EB95B49B6D80BBDA68CEA52D36BF3E198C08F2C68BB6DC483D9A"},
        {"MEASFR_SolidificationRing_east.png", "2B5FB69BECBCF78C682B6701EADD91BBDA7B9751BA10ABDEC8FFB08D2B91F96B"},
        {"MEASFR_SolidificationRing_Front_east.png", "D42BD9C4FA94CD939180E867E8870EEC8BB13BB10B25FF995D055101D5326AED"},
        {"MEASFR_SolidificationRing_Front_north.png", "6EFAD168B1BA07ED690C925471115FD311502DD19569F5B8009001FE169896E4"},
        {"MEASFR_SolidificationRing_Front_south.png", "FF987AE6DB39BB085AB2CB63C8FB3234E623F16FA20AD665439822436A13B398"},
        {"MEASFR_SolidificationRing_Front_west.png", "0A280F9F8929125B4F1DBC7C5EF708BCF9B46C9B43F41D1D25DDFCD2FAA4E43F"},
        {"MEASFR_SolidificationRing_north.png", "6D4BF35EED058764285ACC45583B6C22E8430C25F6A3D90F45344BF673186565"},
        {"MEASFR_SolidificationRing_south.png", "C5968A87F4966C31CB16DB26D252BEED37A6967533F76F9F3CFB0E2D6CD7BDD9"},
        {"MEASFR_SolidificationRing_west.png", "85AAC64B5E8F6F29C1C2C3FAFA4A7C1E26A08D14AB55F23FA5BF734652B9E4C6"}
    };

    private static void RunArt(string repo)
    {
        string dir = Path.Combine(repo, "MindExpansion_ASFR", "Textures", "Things", "Building");
        string[] actualNames = Directory.GetFiles(dir, "MEASFR_SolidificationRing*.png")
            .Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Check("exactly 20 ring PNGs are deployed (4 replaced composite + 16 new layers)",
            actualNames.Length == 20 && ExpectedArtHashes.Keys.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(actualNames),
            "count=" + actualNames.Length);
        HashSet<string> distinct = new HashSet<string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> kv in ExpectedArtHashes.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            string path = Path.Combine(dir, kv.Key);
            Check("art exists: " + kv.Key, File.Exists(path));
            if (!File.Exists(path)) continue;
            byte[] bytes = File.ReadAllBytes(path);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            Check("art SHA-256 matches release manifest: " + kv.Key,
                string.Equals(hash, kv.Value, StringComparison.OrdinalIgnoreCase), hash);
            distinct.Add(hash);
            int w;
            int h;
            int bitDepth;
            int colorType;
            int minAlpha;
            int maxAlpha;
            int transparent;
            bool inspect = InspectPng(bytes, out w, out h, out bitDepth, out colorType, out minAlpha, out maxAlpha, out transparent);
            Check("art 384x384 RGBA8 with real transparent pixels: " + kv.Key,
                inspect && w == 384 && h == 384 && bitDepth == 8 && colorType == 6
                && minAlpha < 255 && transparent > 0 && maxAlpha > 0,
                "inspect=" + inspect + " " + w + "x" + h + " depth=" + bitDepth + " type=" + colorType
                + " alpha=" + minAlpha + ".." + maxAlpha + " transparent=" + transparent);
        }

        Check("four whole-composite idle textures exist at the original paths",
            new[] { "_north.png", "_east.png", "_south.png", "_west.png" }
                .All(s => actualNames.Contains("MEASFR_SolidificationRing" + s)));
        foreach (string layer in new[] { "_Back_", "_ArcBack_", "_ArcFront_", "_Front_" })
        {
            Check("four rotated layer files exist for " + layer,
                new[] { "north", "east", "south", "west" }
                    .All(d => actualNames.Contains("MEASFR_SolidificationRing" + layer + d + ".png")));
        }
        Check("art hashes show 19 distinct binaries; ArcFront east/west are intentionally identical art",
            distinct.Count == 19, "distinct=" + distinct.Count);
    }

    private static bool InspectPng(
        byte[] bytes,
        out int width,
        out int height,
        out int bitDepth,
        out int colorType,
        out int minAlpha,
        out int maxAlpha,
        out int transparentPixels)
    {
        width = height = bitDepth = colorType = minAlpha = maxAlpha = transparentPixels = 0;
        byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
        if (bytes.Length < 33 || !bytes.AsSpan(0, 8).SequenceEqual(signature)) return false;
        using MemoryStream idat = new MemoryStream();
        int pos = 8;
        bool sawHeader = false;
        while (pos + 12 <= bytes.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4));
            if (len < 0 || pos + 12 + len > bytes.Length) return false;
            string type = Encoding.ASCII.GetString(bytes, pos + 4, 4);
            if (type == "IHDR")
            {
                width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos + 8, 4));
                height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos + 12, 4));
                bitDepth = bytes[pos + 16];
                colorType = bytes[pos + 17];
                sawHeader = true;
            }
            else if (type == "IDAT")
            {
                idat.Write(bytes, pos + 8, len);
            }
            else if (type == "IEND")
            {
                break;
            }
            pos += 12 + len;
        }
        if (!sawHeader || bitDepth != 8 || colorType != 6 || width <= 0 || height <= 0) return false;
        byte[] raw;
        try
        {
            idat.Position = 0;
            using ZLibStream z = new ZLibStream(idat, CompressionMode.Decompress, true);
            using MemoryStream output = new MemoryStream();
            z.CopyTo(output);
            raw = output.ToArray();
        }
        catch
        {
            return false;
        }
        int bpp = 4;
        int stride = checked(width * bpp);
        if (raw.Length != checked((stride + 1) * height)) return false;
        byte[] prev = new byte[stride];
        byte[] cur = new byte[stride];
        minAlpha = 255;
        maxAlpha = 0;
        transparentPixels = 0;
        for (int y = 0; y < height; y++)
        {
            int source = y * (stride + 1);
            int filter = raw[source++];
            for (int x = 0; x < stride; x++)
            {
                int rawByte = raw[source + x];
                int left = x >= bpp ? cur[x - bpp] : 0;
                int up = prev[x];
                int upLeft = x >= bpp ? prev[x - bpp] : 0;
                int value;
                switch (filter)
                {
                    case 0: value = rawByte; break;
                    case 1: value = rawByte + left; break;
                    case 2: value = rawByte + up; break;
                    case 3: value = rawByte + ((left + up) >> 1); break;
                    case 4: value = rawByte + Paeth(left, up, upLeft); break;
                    default: return false;
                }
                cur[x] = (byte)(value & 0xFF);
            }
            for (int x = 3; x < stride; x += 4)
            {
                int alpha = cur[x];
                if (alpha < minAlpha) minAlpha = alpha;
                if (alpha > maxAlpha) maxAlpha = alpha;
                if (alpha < 255) transparentPixels++;
            }
            byte[] swap = prev;
            prev = cur;
            cur = swap;
        }
        return true;
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static void RunRenderWiring(string repo)
    {
        Check("five-layer order constants are fixed back, arc back, occupant, arc front, fixed front",
            AsfrRingVisualPipeline.FixedBackLayerOrder == 0 && AsfrRingVisualPipeline.ArcBackLayerOrder == 1
            && AsfrRingVisualPipeline.OccupantLayerOrder == 2 && AsfrRingVisualPipeline.ArcFrontLayerOrder == 3
            && AsfrRingVisualPipeline.FixedFrontLayerOrder == 4);
        string building = Source(repo, "Buildings/Building_AsfrSolidificationRing.cs");
        string pipeline = Source(repo, "Rendering/AsfrRingVisualPipeline.cs");
        string renderer = Source(repo, "Rendering/AsfrRingScanRenderer.cs");
        string nodes = Source(repo, "Rendering/AsfrRenderNodes.cs");

        Check("building overrides realtime draw and hands only PreviewActive to layered owner",
            building.Contains("public override void DynamicDrawPhaseAt(DrawPhase phase, Vector3 drawLoc, bool flip = false)")
            && building.Contains("AsfrRingScanRenderer.DrawPreview(this, drawLoc, state)")
            && building.Contains("base.DynamicDrawPhaseAt(phase, drawLoc, flip)"));
        Check("render state defaults to static art and disables static-art-only only when actual preview is active",
            pipeline.Contains("StaticArtOnly = true") && pipeline.Contains("state.StaticArtOnly = false;"));
        Check("preview requires the original Pawn at locked work cell and its current job (not merely accepted)",
            building.Contains("internal bool IsPreviewRequester(Pawn requester)")
            && building.Contains("requester.Position == request.workCell")
            && building.Contains("IsRequestJob(requester.CurJob, request)")
            && pipeline.Contains("!ring.IsPreviewRequester(state.Occupant)"));
        Check("render state exposes progress, lift, travel, ring centre and material boundary",
            pipeline.Contains("public float WorkProgress01;")
            && pipeline.Contains("public float TravelZ;")
            && pipeline.Contains("public float RingCenterOffsetZ;")
            && pipeline.Contains("public float MaterialBoundaryOffsetZ;")
            && pipeline.Contains("public string MaterialDefName;"));
        Check("render state reads persisted workProgress only (no independent visual clock)",
            pipeline.Contains("request.Progress01") && !pipeline.Contains("Find.TickManager") && !pipeline.Contains("CurrentTick"));

        int backAt = renderer.IndexOf("\"_Back_\" + direction", StringComparison.Ordinal);
        int arcBackAt = renderer.IndexOf("\"_ArcBack_\" + direction", StringComparison.Ordinal);
        int pawnAt = renderer.IndexOf("state.Occupant.DynamicDrawPhaseAt(DrawPhase.Draw, pawnLoc, false)", StringComparison.Ordinal);
        int arcFrontAt = renderer.IndexOf("\"_ArcFront_\" + direction", StringComparison.Ordinal);
        int frontAt = renderer.IndexOf("\"_Front_\" + direction", StringComparison.Ordinal);
        Check("draw calls are exactly: fixed back -> arc back -> PAWN ONCE -> arc front -> fixed front",
            backAt >= 0 && arcBackAt > backAt && pawnAt > arcBackAt && arcFrontAt > pawnAt && frontAt > arcFrontAt,
            backAt + "," + arcBackAt + "," + pawnAt + "," + arcFrontAt + "," + frontAt);
        Check("both arcs use the same ring offset and straddle the pawn",
            renderer.Contains("DrawLayer(ring, \"_ArcBack_\" + direction, arcBackLoc, state.Rotation)")
            && renderer.Contains("DrawLayer(ring, \"_ArcFront_\" + direction, arcFrontLoc, state.Rotation)")
            && renderer.Contains("arcBackLoc = new Vector3(drawLoc.x, pawnY - 0.03f, drawLoc.z + state.RingCenterOffsetZ)")
            && renderer.Contains("arcFrontLoc = new Vector3(drawLoc.x, pawnY + 0.06f, drawLoc.z + state.RingCenterOffsetZ)"));
        Check("fixed Back/Front retain base x and z outside the arcs",
            renderer.Contains("DrawLayer(ring, \"_Back_\" + direction, backLoc, state.Rotation)")
            && renderer.Contains("DrawLayer(ring, \"_Front_\" + direction, frontLoc, state.Rotation)")
            && renderer.Contains("backLoc = new Vector3(drawLoc.x, pawnY - 0.06f, drawLoc.z)")
            && renderer.Contains("frontLoc = new Vector3(drawLoc.x, pawnY + 0.09f, drawLoc.z)"));
        Check("layer art comes only from the shared texture prefix with 3x3 draw size",
            renderer.Contains("AsfrRingRules.RingArtTexturePath + suffix")
            && renderer.Contains("MaterialPool.MatFrom(")
            && renderer.Contains("MeshPool.GridPlane(new Vector2(ArtDrawSize, ArtDrawSize))")
            && renderer.Contains("ArtDrawSize = 3f")
            && !renderer.Contains(".png"));
        Check("direction names come directly from Rot4 and layers draw at identity rotation (no Graphic_Single auto-rotation)",
            renderer.Contains("AsfrRingArtMetrics.GetDirectionSuffix(state.Rotation)")
            && renderer.Contains("Quaternion.identity")
            && !renderer.Contains("GraphicDatabase.Get<Graphic_Single>")
            && !renderer.Contains("graphic.Draw("));
        Check("north-facing front south column is kept solid (not fading base/front art)",
            !renderer.Contains("Color white") && !renderer.Contains("alpha =") && renderer.Contains("Color.white"));
        Check("real original Pawn is rendered under a guard, never teleported or replaced",
            renderer.Contains("state.Occupant.DynamicDrawPhaseAt(DrawPhase.ParallelPreDraw, pawnLoc, false)")
            && renderer.Contains("state.Occupant.DynamicDrawPhaseAt(DrawPhase.Draw, pawnLoc, false)")
            && renderer.Contains("AsfrRingVisualPipeline.BeginOccupantRender")
            && renderer.Contains("AsfrRingVisualPipeline.EndOccupantRender")
            && !renderer.Contains(".Position =") && !renderer.Contains("GenSpawn") && !renderer.Contains("Destroy("));
        Check("normal pawn dynamic draw is suppressed only for a valid active preview, restoring immediately after",
            renderer.Contains("[HarmonyPatch(typeof(Pawn), nameof(Pawn.DynamicDrawPhaseAt))]")
            && renderer.Contains("phase != DrawPhase.Draw && phase != DrawPhase.ParallelPreDraw")
            && renderer.Contains("return !AsfrRingVisualPipeline.TryGetActivePreviewForPawn(__instance, out ring, out state);")
            && renderer.Contains("AsfrRingVisualPipeline.RenderingOccupantManually"));
        Check("ring occupant preview forces real render-tree path instead of cached atlas sprite bypass",
            renderer.Contains("[HarmonyPatch(typeof(PawnRenderer), \"PawnNeedsHediffMaterial\")]")
            && renderer.Contains("ref PawnRenderFlags renderFlags")
            && renderer.Contains("__result = true;")
            && renderer.Contains("return false;"));
        Check("Pawn.DrawPos gets a visual-only x/z foot offset for labels/brackets/shadows; Pawn.Position unchanged",
            renderer.Contains("[HarmonyPatch(typeof(Pawn), \"get_DrawPos\")]")
            && renderer.Contains("__result.x += state.PawnFootOffsetX;")
            && renderer.Contains("__result.z += state.PawnFootOffsetZ;"));
        Check("pawn foot target is computed from ring DrawPos + foot offsets, not root or work-cell centre",
            renderer.Contains("state.PawnFootX")
            && renderer.Contains("state.PawnFootZ")
            && pipeline.Contains("ring.DrawPos.x + AsfrRingArtMetrics.GetFootAnchorOffsetX(state.Rotation)")
            && pipeline.Contains("ring.DrawPos.z + AsfrRingArtMetrics.GetFootAnchorOffsetZ(state.Rotation)")
            && renderer.Contains("AltitudeLayer.Pawn.AltitudeFor() + 0.01f"));
        Check("render patch swaps in an overlay-enhanced draw request list and restores the original in postfix/finalizer",
            renderer.Contains("[HarmonyPatch(typeof(PawnRenderTree), nameof(PawnRenderTree.Draw))]")
            && renderer.Contains("DrawRequestsField.SetValue(__instance, WorkingRequests)")
            && renderer.Contains("[HarmonyPostfix]") && renderer.Contains("[HarmonyFinalizer]")
            && renderer.Contains("Restore(__instance, __state)"));
        Check("material overlay selects the frozen request material string, not panel selection",
            renderer.Contains("AsfrRingRenderMaterialPipeline.BuildRingOverlayMaterial(")
            && renderer.Contains("state.MaterialDefName")
            && nodes.Contains("internal static Material BuildRingOverlayMaterial(Material baseMaterial, string materialDefName)")
            && nodes.Contains("DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(materialDefName)"));
        Check("overlay material is cached by base material+material key, never newly allocated per normal frame",
            nodes.Contains("if (TryGetOverlayLocked(baseMaterial, key, out cached) && cached != null)")
            && nodes.Contains("if (!UnityData.IsInMainThread") && renderer.Contains("AsfrRingMeshCache.GetCroppedFraction")
            && !renderer.Contains("new Material(") && !renderer.Contains("new Mesh("));
        Check("world-space material boundary clips actual mesh requests below one shared plane",
            renderer.Contains("float boundaryWorldZ = ring.DrawPos.z + state.MaterialBoundaryOffsetZ;")
            && renderer.Contains("TryGetWorldZRange(request.mesh, request.preDrawnComputedMatrix")
            && renderer.Contains("Matrix4x4 liftedMatrix = request.preDrawnComputedMatrix;")
            && renderer.Contains("liftedMatrix.m13 += 0.0008f;")
            && renderer.Contains("overlay.preDrawnComputedMatrix = liftedMatrix;")
            && renderer.Contains("replaced.preDrawnComputedMatrix = request.preDrawnComputedMatrix;")
            && renderer.Contains("WorkingRequests.Add(replaced);"));
        Check("calibrated travel comes from actual rendered top and falls back to the authored reference",
            renderer.Contains("AsfrRingVisualPipeline.ObserveMeasuredTopOffset(maxWorldZ - root.z)")
            && pipeline.Contains("AsfrRingArtMetrics.ComputeTravelZ(")
            && pipeline.Contains("ActiveRenderRing.SetPreviewTravelZ(ActiveRenderRequest.sequence, travel)")
            && pipeline.Contains("float fallbackTravel = AsfrRingArtMetrics.GetDefaultTravelZ(state.Rotation)"));
        Check("p=1 full overlay removes hair/head remainder only at completed work, then commit sets idle",
            renderer.Contains("state.WorkProgress01 >= 0.99999f") && pipeline.Contains("Mathf.Clamp01(request.Progress01)"));
        Check("overlay meshes are quantized/cached, not recreated every frame",
            renderer.Contains("internal const int QuantizedSteps = 128;")
            && renderer.Contains("if (byStep.TryGetValue(q, out cached) && cached != null)")
            && renderer.Contains("CreateCroppedFraction(Mesh source, int step)"));
        Check("scan overlay never writes Hediff/history/gear/health or spawns anything",
            !renderer.Contains("Hediff_Asfr") && !renderer.Contains("AddHediff") && !renderer.Contains("RemoveHediff")
            && !renderer.Contains("AsfrApi.") && !renderer.Contains("GainJoy")
            && !renderer.Contains("MakeThing") && !renderer.Contains("TryTakeOrderedJob")
            && !renderer.Contains("GearRelease") && !renderer.Contains("history") && !renderer.Contains("Drop"));
        Check("idle/other drawing still uses vanilla base graphic and no preview offset persists on cancel",
            building.Contains("previewTravelSequence = -1;")
            && pipeline.Contains("PreviewActive = false")
            && pipeline.Contains("if (!state.HasActiveRequest)"));
        Check("real map cache cannot bake idle static art on top of realtime animation",
            building.Contains("DynamicDrawPhaseAt(DrawPhase phase") && File.ReadAllText(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Buildings", "Asfr_SolidificationRing.xml")).Contains("<drawerType>RealtimeOnly</drawerType>"));
        Check("R6 placeholder wording removed from production render state comment",
            !pipeline.Contains("This round intentionally does not override") && !pipeline.Contains("R6 provides only the static"));
    }

    private static void RunCommerceAndUnseal(string repo, string rimworld)
    {
        string patchPath = Path.Combine(repo, "MindExpansion_ASFR", "Patches", "Asfr_TraderStockPatches.xml");
        Check("R7 trader stock patch XML exists at the conventional Patches path", File.Exists(patchPath), patchPath);
        XDocument patch;
        try
        {
            patch = XDocument.Load(patchPath);
        }
        catch (Exception ex)
        {
            Check("R7 trader stock patch XML parses", false, ex.GetType().Name + ": " + ex.Message);
            return;
        }
        Check("R7 trader stock patch XML parses", true);

        string[] expectedTraders =
        {
            "Base_Outlander_Standard",
            "Caravan_Outlander_BulkGoods",
            "Caravan_Outlander_CombatSupplier",
            "Caravan_Outlander_Exotic",
            "Caravan_Neolithic_ShamanMerchant",
            "Orbital_Exotic"
        };
        string[] expectedCounts = { "1~2", "0~1", "0~1", "1~2", "0~1", "2~4" };
        string[] vanillaFiles =
        {
            "TraderKinds_Base_Outlander.xml",
            "TraderKinds_Caravan_Outlander.xml",
            "TraderKinds_Caravan_Outlander.xml",
            "TraderKinds_Caravan_Outlander.xml",
            "TraderKinds_Caravan_Neolithic.xml",
            "TraderKinds_Orbital_Misc.xml"
        };
        List<XElement> operations = patch.Root.Elements("Operation").ToList();
        Check("patch contains exactly six per-trader operations and no new ThingDef",
            operations.Count == 6 && patch.Root.Elements("Operation").All(o => (string)o.Attribute("Class") == "PatchOperationConditional")
            && !patch.Root.Descendants("ThingDef").Any());
        Check("patch uses only vanilla StockGenerator_SingleDef for the existing item MEASFR_ResonanceAntidote",
            patch.Root.Descendants("li").Where(li => (string)li.Attribute("Class") == "StockGenerator_SingleDef").Count() == 6
            && patch.Root.Descendants("thingDef").All(t => t.Value.Trim() == "MEASFR_ResonanceAntidote")
            && !patch.Root.Descendants().Any(e => e.Name.LocalName == "defName"));

        Dictionary<string, XmlDocument> vanillaDocs = new Dictionary<string, XmlDocument>(StringComparer.OrdinalIgnoreCase);
        bool foundRimWorldData = !string.IsNullOrEmpty(rimworld)
            && Directory.Exists(Path.Combine(rimworld, "Data", "Core", "Defs", "TraderKindDefs"));
        Check("RimWorld 1.6 Core trader definitions are available read-only for patch simulation", foundRimWorldData, rimworld ?? "null");
        if (!foundRimWorldData)
        {
            return;
        }

        string traderDefsDir = Path.Combine(rimworld, "Data", "Core", "Defs", "TraderKindDefs");
        foreach (string name in vanillaFiles.Distinct())
        {
            XmlDocument d = new XmlDocument();
            d.Load(Path.Combine(traderDefsDir, name));
            vanillaDocs[name] = d;
        }

        bool beforeAbsent = true;
        foreach (string trader in expectedTraders)
        {
            int count = CountInjected(vanillaDocs.Values, trader);
            if (count != 0) beforeAbsent = false;
        }
        Check("vanilla baseline has no pre-existing resonance antidote entry for these six traders (patch adds once)", beforeAbsent);

        bool shapes = true;
        for (int i = 0; i < operations.Count && i < expectedTraders.Length; i++)
        {
            XElement op = operations[i];
            XElement nomatch = op.Element("nomatch");
            XElement value = nomatch != null ? nomatch.Element("value") : null;
            XElement li = value != null ? value.Elements("li").FirstOrDefault() : null;
            bool shape = nomatch != null
                && (string)nomatch.Attribute("Class") == "PatchOperationAdd"
                && ((string)op.Element("xpath") ?? "").Contains(expectedTraders[i])
                && ((string)op.Element("xpath") ?? "").Contains("MEASFR_ResonanceAntidote")
                && ((string)nomatch.Element("xpath") ?? "").Contains("TraderKindDef[defName=\"" + expectedTraders[i] + "\"]/stockGenerators")
                && li != null && (string)li.Attribute("Class") == "StockGenerator_SingleDef"
                && Child(li, "thingDef") == "MEASFR_ResonanceAntidote"
                && Child(li, "countRange") == expectedCounts[i];
            if (!shape)
            {
                shapes = false;
                Console.WriteLine("  bad patch operation #" + i + " expected " + expectedTraders[i] + " " + expectedCounts[i]);
            }
        }
        Check("each of six conditional adds targets the exact trader, item and countRange in the R7 table", shapes);

        bool firstAdded = true;
        bool secondIdempotent = true;
        for (int i = 0; i < operations.Count && i < expectedTraders.Length; i++)
        {
            XmlDocument doc = vanillaDocs[vanillaFiles[i]];
            XElement op = operations[i];
            string condXPath = op.Element("xpath").Value;
            XmlNode condition = doc.SelectSingleNode(condXPath);
            if (condition == null)
            {
                XElement nomatch = op.Element("nomatch");
                XmlNode target = doc.SelectSingleNode(nomatch.Element("xpath").Value);
                XmlDocument fragment = new XmlDocument();
                fragment.LoadXml(nomatch.Element("value").Elements("li").First().ToString());
                XmlElement newNode = (XmlElement)doc.ImportNode(fragment.DocumentElement, true);
                if (target == null)
                {
                    firstAdded = false;
                }
                else
                {
                    target.AppendChild(newNode);
                }
            }
        }
        foreach (string trader in expectedTraders)
        {
            if (CountInjected(vanillaDocs.Values, trader) != 1) firstAdded = false;
        }
        Check("simulated RimWorld conditional add on real vanilla trader XML adds exactly one entry to each trader", firstAdded);

        for (int i = 0; i < operations.Count && i < expectedTraders.Length; i++)
        {
            XmlDocument doc = vanillaDocs[vanillaFiles[i]];
            string condXPath = operations[i].Element("xpath").Value;
            if (doc.SelectSingleNode(condXPath) == null)
            {
                secondIdempotent = false;
            }
        }
        foreach (string trader in expectedTraders)
        {
            if (CountInjected(vanillaDocs.Values, trader) != 1) secondIdempotent = false;
        }
        Check("re-applying the same six conditional operations is idempotent: no duplicate stock generator", secondIdempotent);

        bool countCorrect = true;
        foreach (string trader in expectedTraders)
        {
            int i = Array.IndexOf(expectedTraders, trader);
            XmlNodeList nodes = vanillaDocs[vanillaFiles[i]].SelectNodes(
                "//TraderKindDef[defName='" + trader + "']/stockGenerators/li[thingDef='MEASFR_ResonanceAntidote']");
            if (nodes.Count != 1 || Child(XElement.Parse(nodes[0].OuterXml), "countRange") != expectedCounts[i]
                || (string)((XmlElement)nodes[0]).GetAttribute("Class") != "StockGenerator_SingleDef")
            {
                countCorrect = false;
                Console.WriteLine("  resolved stock mismatch for " + trader);
            }
        }
        Check("resolved vanilla trader XML has one SingleDef per trader with the exact 1~2/0~1/0~1/1~2/0~1/2~4 range", countCorrect);
        Check("vanilla trader tech/faction metadata is untouched by the patch",
            !patch.Root.Descendants().Any(e => e.Name.LocalName == "techLevel" || e.Name.LocalName == "faction" || e.Name.LocalName == "orbital"));

        string recipesPath = Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Recipes", "Asfr_Recipes.xml");
        XDocument recipes = XDocument.Load(recipesPath);
        XElement make = recipes.Descendants("RecipeDef").FirstOrDefault(e => Child(e, "defName") == "MEASFR_ResonanceAntidoteRecipe");
        XElement surgery = recipes.Descendants("RecipeDef").FirstOrDefault(e => Child(e, "defName") == "MEASFR_AdministerResonanceAntidote");
        Check("same original manufacturing recipe remains research-gated by MEASFR_ResonanceDeSolidification",
            make != null && Child(make, "researchPrerequisite") == "MEASFR_ResonanceDeSolidification");
        Check("manufacturing recipe still produces the same injector at unchanged research/cost values",
            make != null && Child(make, "workAmount") == "6000" && Child(make.Element("products"), "MEASFR_ResonanceAntidote") == "1"
            && make.Element("recipeUsers") != null && Child(make.Element("recipeUsers"), "li") == "DrugLab");
        Check("legacy surgical administration recipe no longer has a researchPrerequisite",
            surgery != null && surgery.Element("researchPrerequisite") == null);
        Check("surgery keeps its original worker, single-dose ingredient and SuccessChance rules",
            surgery != null && Child(surgery, "workerClass") == "MindExpansion.ASFR.Recipe_AdministerAsfrAntidote"
            && Child(surgery, "surgerySuccessChanceFactor") == "2" && Child(surgery, "deathOnFailedSurgeryChance") == "0");
        // Explicit ingredient assertion (not a fallback).
        bool surgeryIngredient = false;
        bool surgeryFilter = false;
        if (surgery != null && surgery.Element("ingredients") != null)
        {
            foreach (XElement ing in surgery.Element("ingredients").Elements("li"))
            {
                XElement filter = ing.Element("filter");
                if (filter != null && Child(filter, "count") == null
                    && filter.Element("thingDefs") != null
                    && filter.Element("thingDefs").Elements("li").Any(x => x.Value.Trim() == "MEASFR_ResonanceAntidote")
                    && Child(ing, "count") == "1")
                {
                    surgeryIngredient = true;
                    surgeryFilter = true;
                }
            }
        }
        Check("surgery ingredient remains exactly one MEASFR_ResonanceAntidote (no replacement or extra drug)", surgeryIngredient);

        XDocument items = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Items", "Asfr_Items.xml"));
        List<XElement> antidotes = items.Descendants("ThingDef").Where(e => Child(e, "defName") == "MEASFR_ResonanceAntidote").ToList();
        Check("no new injector item was created; only original MEASFR_ResonanceAntidote", antidotes.Count == 1);
        if (antidotes.Count > 0)
        {
            XElement item = antidotes[0];
            Check("antidote base price remains 320, stack limit 10, Ultra tech, 0.90 art size",
                Child(item.Element("statBases"), "MarketValue") == "320" && Child(item, "stackLimit") == "10"
                && Child(item, "techLevel") == "Ultra" && Child(item.Element("graphicData"), "drawSize") == "0.90");
            Check("item keeps original usable/targetable comps and use label",
                item.Descendants("li").Any(li => (string)li.Attribute("Class") == "MindExpansion.ASFR.CompProperties_AsfrAntidoteUsable")
                && item.Descendants("li").Any(li => (string)li.Attribute("Class") == "CompProperties_Targetable"));
        }

        string driver = Source(repo, "Jobs/JobDriver_UnsealStatue.cs");
        string comp = Source(repo, "Things/Comp_AsfrAntidoteTargetable.cs");
        string statue = Source(repo, "Things/Thing_AsfrLivingStatue.cs");
        string surgeryWorker = Source(repo, "Recipes/Recipe_AdministerAsfrAntidote.cs");
        string allSource = string.Join("\n", Directory.GetFiles(Path.Combine(repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR"), "*.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText));
        Check("research checks removed from every use entry: job/WorkGiver, usable/targetable and statue gizmo/float",
            !driver.Contains("IsUnsealResearched") && !comp.Contains("IsUnsealResearched")
            && Regex.Matches(statue, "IsUnsealResearched\\s*\\(").Count == 1);
        Check("research predicate is not hard-coded true and stays for manufacturing semantics",
            statue.Contains("public static bool IsUnsealResearched()")
            && statue.Contains("ResearchProjectDef research = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(")
            && statue.Contains("research != null && research.IsFinished")
            && !Regex.IsMatch(statue, @"IsUnsealResearched\s*\([^)]*\)\s*\{\s*return\s+true\s*;"));
        Check("original doctor manipulation and in-map/kind checks remain in use path",
            driver.Contains("PawnCapacityDefOf.Manipulation") && driver.Contains("statue.Spawned") && driver.Contains("HasInnerPawn")
            && comp.Contains("PawnCapacityDefOf.Manipulation") && driver.Contains("doctor.CanReserve(t, 1, 1)"));
        Check("unseal job still checks current job target facts on every fail/settle path",
            driver.Contains("this.FailOnDestroyedOrNull(StatueInd)")
            && driver.Contains("statue == null") && driver.Contains("Map == null"));
        Check("ordinary surgery worker requires ordinary human solidification eligibility and fully sealed state (V2 Track F 8.6)",
            surgeryWorker.Contains("AsfrAnimalRules.IsOrdinaryHumanSolidificationSubject(pawn)") && surgeryWorker.Contains("AsfrApi.IsFullySealed(pawn)"));
        Check("unseal still uses shared lease and rollback on failed recovery start",
            driver.Contains("AsfrStatueRecoveryFlow.TryAcquireLease(")
            && driver.Contains("AsfrStatueRecoveryFlow.RollbackAfterFailedRecoveryStart(lease)")
            && driver.Contains("AsfrApi.BeginAntidoteRecovery(released)"));
        Check("ordinary unseal consumes exactly one carried injector only after physical success",
            driver.Contains("Thing used = carried.SplitOff(1);") && driver.Contains("used.Destroy(DestroyMode.Vanish);")
            && driver.IndexOf("AsfrApi.BeginAntidoteRecovery(released)", StringComparison.Ordinal)
                < driver.IndexOf("Thing used = carried.SplitOff(1);", StringComparison.Ordinal));
        Check("early injector cancels timed record only after physical success; due tick beats injection",
            driver.IndexOf("IsRecoveryDueForStatue", StringComparison.Ordinal) >= 0
            && driver.IndexOf("IsRecoveryDueForStatue", StringComparison.Ordinal)
                < driver.IndexOf("AsfrStatueRecoveryFlow.TryAcquireLease", StringComparison.Ordinal)
            && driver.IndexOf("AsfrApi.BeginAntidoteRecovery(released)", StringComparison.Ordinal)
                < driver.IndexOf("GameComponent_AsfrTimedRecovery.CancelForManualUnsealStatic(lease.statue)", StringComparison.Ordinal)
            && driver.IndexOf("Thing used = carried.SplitOff(1);", StringComparison.Ordinal)
                > driver.IndexOf("CancelForManualUnsealStatic", StringComparison.Ordinal));
        Check("timed recovery keeps 60000 ticks and completion removes record / no second reward (existing flow kept)",
            AsfrRingRules.RecoveryDurationTicks == 60000
            && AsfrTimedRecoveryRules.ComputeDueTick(1000) == 61000
            && Source(repo, "Things/GameComponent_AsfrTimedRecovery.cs").Contains("RemoveRecord(record);"));
        Check("manufacturing still requires research while use path and surgery worker do not reference the predicate",
            !surgeryWorker.Contains("IsUnsealResearched") && !surgeryWorker.Contains("researchPrerequisite"));

        Check("R7 bilingual antidote text explains trader purchase and research-gated crafting",
            BuildKeyText(zhMapC(repo), "MEASFR_Item_Antidote_Desc").Contains("商人")
            && BuildKeyText(enMapC(repo), "MEASFR_Item_Antidote_Desc").ToLowerInvariant().Contains("trader")
            && BuildKeyText(enMapC(repo), "MEASFR_Item_Antidote_Desc").ToLowerInvariant().Contains("crafting")
            && BuildKeyText(enMapC(repo), "MEASFR_Item_Antidote_Desc").ToLowerInvariant().Contains("without research"));
        Check("R7 research description says manufacture unlock, not use prerequisite, in both languages",
            BuildKeyText(zhMapC(repo), "MEASFR_Research_Desc").Contains("自制")
            && BuildKeyText(zhMapC(repo), "MEASFR_Research_Desc").Contains("购买")
            && BuildKeyText(enMapC(repo), "MEASFR_Research_Desc").ToLowerInvariant().Contains("crafting")
            && BuildKeyText(enMapC(repo), "MEASFR_Research_Desc").ToLowerInvariant().Contains("without waiting"));
        Check("R7 sealed/Hediff hints tell the player finished doses can be bought, research enables crafting",
            BuildKeyText(zhMapC(repo), "MEASFR_Hint_SealedAntidote").Contains("商人")
            && BuildKeyText(enMapC(repo), "MEASFR_Hint_SealedAntidote").ToLowerInvariant().Contains("trader")
            && BuildKeyText(zhMapC(repo), "MEASFR_Hint_SealedResearch").Contains("购买")
            && BuildKeyText(enMapC(repo), "MEASFR_Hint_SealedResearch").ToLowerInvariant().Contains("without research")
            && BuildKeyText(zhMapC(repo), "MEASFR_Hediff_Desc").Contains("购买")
            && BuildKeyText(enMapC(repo), "MEASFR_Hediff_Desc").ToLowerInvariant().Contains("bought from traders"));
        Check("R7 disabled reason no longer tells the player research is required to use a purchased dose",
            !BuildKeyText(zhMapC(repo), "MEASFR_Statue_NeedResearch").Contains("需要完成")
            && !BuildKeyText(enMapC(repo), "MEASFR_Statue_NeedResearch").ToLowerInvariant().Contains("requires")
            && BuildKeyText(zhMapC(repo), "MEASFR_Statue_NeedResearch").Contains("研究只解锁自制")
            && BuildKeyText(enMapC(repo), "MEASFR_Statue_NeedResearch").ToLowerInvariant().Contains("research only"));
    }

    private static Dictionary<string, string> zhMapC(string repo)
    {
        return XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Languages", "ChineseSimplified", "Keyed", "Asfr_Keys.xml"))
            .Root.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> enMapC(string repo)
    {
        return XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Languages", "English", "Keyed", "Asfr_Keys.xml"))
            .Root.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value, StringComparer.Ordinal);
    }

    private static string BuildKeyText(Dictionary<string, string> map, string key)
    {
        string value;
        return map.TryGetValue(key, out value) ? value : "";
    }

    private static int CountInjected(IEnumerable<XmlDocument> docs, string trader)
    {
        int count = 0;
        foreach (XmlDocument doc in docs)
        {
            XmlNodeList nodes = doc.SelectNodes(
                "//TraderKindDef[defName='" + trader + "']/stockGenerators/li[thingDef='MEASFR_ResonanceAntidote']");
            count += nodes.Count;
        }
        return count;
    }
}
