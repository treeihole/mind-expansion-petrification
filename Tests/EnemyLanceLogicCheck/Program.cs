using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MindExpansion.ASFR;
using Mono.Cecil;
using Mono.Cecil.Cil;
using RimWorld;
using Verse;

// Offline only. This process never launches RimWorld. It executes the 38-3C
// raid ledger / candidate / AI decision state machines, then inspects the
// pinned 1.6.4871 Assembly-CSharp IL and the compiled ASFR patch bodies.
// Natural raid generation, live AI warm-up, capture and repair remain NOT TESTED.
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

    private static bool Near(double a, double b, double epsilon = 0.0000001d)
    {
        return Math.Abs(a - b) <= epsilon;
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 14 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "Items", "Asfr_SteelificationLance.xml")))
            {
                return dir.FullName;
            }
        }

        dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 14 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "Items", "Asfr_SteelificationLance.xml")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    private static string Source(string repo, string relative)
    {
        return File.ReadAllText(Path.Combine(
            repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", relative));
    }

    private static string DefPath(string repo, string relative)
    {
        return Path.Combine(repo, "MindExpansion_ASFR", "Defs", relative);
    }

    private static string Norm(string text)
    {
        return Regex.Replace(text ?? string.Empty, "\\s+", " ");
    }

    private static string StripComments(string text)
    {
        if (text == null) return string.Empty;
        string noBlock = Regex.Replace(text, "/\\*.*?\\*/", " ", RegexOptions.Singleline);
        return Regex.Replace(noBlock, "//[^\\r\\n]*", " ");
    }

    private static int Count(string text, string needle)
    {
        int count = 0;
        int at = 0;
        while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }

        return count;
    }

    private static int Index(string text, string needle)
    {
        return text.IndexOf(needle, StringComparison.Ordinal);
    }

    private static int Index(string text, string needle, int start)
    {
        return text.IndexOf(needle, start, StringComparison.Ordinal);
    }

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        string repo = FindRepoRoot();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--repo") repo = args[i + 1];
        }

        Check("38-3C repo root found", repo != null && Directory.Exists(repo), repo ?? "null");
        if (repo == null)
        {
            return Finish();
        }

        RunConstantsAndPointBoundaries();
        RunCandidateQualificationMatrix();
        RunRaidLedgerZeroOneMany();
        RunRaidProbabilityBoundaries();
        RunRaidScopeNestingAndReset();
        RunSameScopeNonParticipantsRegression();
        RunAiDecisionMatrixAndPrimaryWeaponCoexistence();
        RunNullTargetBattlefieldProbeMatrix();
        RunSharedTargetAndWarmupInterruptionRules(repo);
        RunXmlAndSourceGuards(repo);
        RunCompiledAssemblyChecks();
        RunPinnedRimWorldIlChecks();
        return Finish();
    }

    private static int Finish()
    {
        Console.WriteLine("ENEMY_LANCE_LOGIC_SUMMARY passed=" + passed + " failed=" + failed + " total=" + (passed + failed));
        if (failed > 0)
        {
            Console.WriteLine("FAILED: " + string.Join(" | ", failures));
        }

        return failed == 0 ? 0 : 1;
    }

    private static AsfrEnemyLanceCandidateInput Candidate()
    {
        return new AsfrEnemyLanceCandidateInput
        {
            RaidIncidentActive = true,
            RaidPoints = 2500f,
            FactionMatchesRaid = true,
            IsRaidParticipant = true,
            HostileToPlayer = true,
            PlayerControlled = false,
            Humanlike = true,
            ToolUser = true,
            IsFlesh = true,
            IsMechanoid = false,
            IsAnomalyEntity = false,
            KindIsFighter = true,
            FactionTechLevel = TechLevel.Spacer,
            AlreadyWearsSteelificationLance = false,
            BeltSlotCompatibleWithoutReplacement = true
        };
    }

    private static AsfrEnemyLanceAiInput Ai()
    {
        return new AsfrEnemyLanceAiInput
        {
            IsHostileToPlayer = true,
            IsPlayerControlled = false,
            SpawnedOnMap = true,
            IsAlive = true,
            Downed = false,
            InMentalState = false,
            HasWornSteelificationLance = true,
            LanceHasCharge = true,
            HasUsableLanceVerb = true,
            HasTarget = true,
            TargetIsEligibleBySharedRule = true,
            TargetIsHostileToCaster = true,
            TargetIsVisible = true,
            TargetCanStartCastNow = true,
            AnyVisibleCastableEligibleTargetExists = false,
            HasPrimaryWeapon = true
        };
    }

    private static AsfrSteelificationTargetInput ValidTarget()
    {
        return new AsfrSteelificationTargetInput
        {
            CasterValid = true,
            CasterDowned = false,
            HasPawnTarget = true,
            IsSelf = false,
            IsAlive = true,
            IsSpawnedOnCasterMap = true,
            IsEligibleAdultHuman = true,
            IsDowned = false,
            IsBoss = false,
            HasMaterializedStatue = false,
            HasExistingSolidification = false,
            IsRecovering = false,
            PsychicSensitivityIsZero = false
        };
    }

    private static void RunConstantsAndPointBoundaries()
    {
        Check("minimum raid points is exactly 2500", Near(AsfrEnemySteelificationRules.MinimumRaidPoints, 2500f));
        Check("per-raid chance is midpoint 10% inside the ordered 8%-12% band",
            Near(AsfrEnemySteelificationRules.PerRaidAppearanceChance, 0.10f)
            && AsfrEnemySteelificationRules.PerRaidAppearanceChance > 0.08f
            && AsfrEnemySteelificationRules.PerRaidAppearanceChance < 0.12f);
        Check("maximum one lance per raid", AsfrEnemySteelificationRules.MaximumLancesPerRaid == 1);
        Check("2499 points rejected", !AsfrEnemySteelificationRules.IsRaidPointEligible(2499f));
        Check("2500 points accepted", AsfrEnemySteelificationRules.IsRaidPointEligible(2500f));
        Check("2499.999 points rejected (no rounding up)", !AsfrEnemySteelificationRules.IsRaidPointEligible(2499.999f));
        Check("2500.001 points accepted", AsfrEnemySteelificationRules.IsRaidPointEligible(2500.001f));
        Check("zero/negative raid points rejected", !AsfrEnemySteelificationRules.IsRaidPointEligible(0f)
            && !AsfrEnemySteelificationRules.IsRaidPointEligible(-1f));
        Check("NaN/positive infinity/negative infinity points rejected",
            !AsfrEnemySteelificationRules.IsRaidPointEligible(float.NaN)
            && !AsfrEnemySteelificationRules.IsRaidPointEligible(float.PositiveInfinity)
            && !AsfrEnemySteelificationRules.IsRaidPointEligible(float.NegativeInfinity));
        Check("only Spacer/Ultra/Archotech are high-tech bands",
            AsfrEnemySteelificationRules.IsHighTechFaction(TechLevel.Spacer)
            && AsfrEnemySteelificationRules.IsHighTechFaction(TechLevel.Ultra)
            && AsfrEnemySteelificationRules.IsHighTechFaction(TechLevel.Archotech));
        Check("Undefined/Animal/Neolithic/Medieval/Industrial are not high-tech",
            !AsfrEnemySteelificationRules.IsHighTechFaction(TechLevel.Undefined)
            && !AsfrEnemySteelificationRules.IsHighTechFaction(TechLevel.Animal)
            && !AsfrEnemySteelificationRules.IsHighTechFaction(TechLevel.Neolithic)
            && !AsfrEnemySteelificationRules.IsHighTechFaction(TechLevel.Medieval)
            && !AsfrEnemySteelificationRules.IsHighTechFaction(TechLevel.Industrial));
    }

    private static void RunCandidateQualificationMatrix()
    {
        AsfrEnemyLanceCandidateInput baseline = Candidate();
        Check("qualified hostile Spacer fighter baseline accepted", AsfrEnemySteelificationRules.IsCandidate(baseline));

        Action<string, Func<AsfrEnemyLanceCandidateInput, AsfrEnemyLanceCandidateInput>> reject = (label, change) =>
        {
            AsfrEnemyLanceCandidateInput x = change(Candidate());
            Check("reject candidate: " + label, !AsfrEnemySteelificationRules.IsCandidate(x));
        };

        reject("outside raid incident (visitors/traders/quest callbacks)", x => { x.RaidIncidentActive = false; return x; });
        reject("raid below 2500", x => { x.RaidPoints = 2499.9f; return x; });
        reject("NaN raid points", x => { x.RaidPoints = float.NaN; return x; });
        reject("faction differs from parms.faction (cross-faction relative/world Pawn)", x => { x.FactionMatchesRaid = false; return x; });
        reject("not a member of the final actual-participant list (off-map world Pawn)", x => { x.IsRaidParticipant = false; return x; });
        reject("non-hostile/friendly visitor", x => { x.HostileToPlayer = false; return x; });
        reject("player-controlled ally", x => { x.PlayerControlled = true; return x; });
        reject("non-humanlike", x => { x.Humanlike = false; return x; });
        reject("not a tool user", x => { x.ToolUser = false; return x; });
        reject("non-flesh", x => { x.IsFlesh = false; return x; });
        reject("mechanoid even if fighter/spacer", x => { x.IsMechanoid = true; return x; });
        reject("anomaly entity", x => { x.IsAnomalyEntity = true; return x; });
        reject("non-fighter (trader/civilian/child kind)", x => { x.KindIsFighter = false; return x; });
        reject("Industrial outlander or similar", x => { x.FactionTechLevel = TechLevel.Industrial; return x; });
        reject("tribal Neolithic", x => { x.FactionTechLevel = TechLevel.Neolithic; return x; });
        reject("medieval", x => { x.FactionTechLevel = TechLevel.Medieval; return x; });
        reject("unknown tech level fails closed", x => { x.FactionTechLevel = TechLevel.Undefined; return x; });
        reject("animal tech level fails closed", x => { x.FactionTechLevel = TechLevel.Animal; return x; });
        reject("already wears a steelification lance", x => { x.AlreadyWearsSteelificationLance = true; return x; });
        reject("belt/gear conflict preflight fails", x => { x.BeltSlotCompatibleWithoutReplacement = false; return x; });

        AsfrEnemyLanceCandidateInput ultra = Candidate();
        ultra.FactionTechLevel = TechLevel.Ultra;
        Check("Ultra hostile human fighter accepted (e.g. qualifying imperial elite)", AsfrEnemySteelificationRules.IsCandidate(ultra));
        AsfrEnemyLanceCandidateInput arch = Candidate();
        arch.FactionTechLevel = TechLevel.Archotech;
        Check("Archotech hostile human fighter accepted", AsfrEnemySteelificationRules.IsCandidate(arch));
    }

    private static void RunRaidLedgerZeroOneMany()
    {
        int draws = 0;
        AsfrEnemyLanceRaidLedger zero = new AsfrEnemyLanceRaidLedger();
        AsfrEnemyLanceCandidateInput bad = Candidate();
        bad.HostileToPlayer = false;
        AsfrEnemyLanceGrantOutcome no = zero.ConsiderCandidate(bad, () => { draws++; return 0f; });
        Check("zero qualified candidates: NoQualifiedCandidate and zero RNG calls",
            no == AsfrEnemyLanceGrantOutcome.NoQualifiedCandidate
            && draws == 0 && zero.QualifiedCandidateCount == 0 && zero.RollAttempts == 0
            && zero.IsOpen && zero.GrantedCount == 0);

        draws = 0;
        AsfrEnemyLanceRaidLedger one = new AsfrEnemyLanceRaidLedger();
        AsfrEnemyLanceGrantOutcome win = one.ConsiderCandidate(Candidate(), () => { draws++; return 0.05f; });
        Check("one qualified candidate: single draw reserves exactly one",
            win == AsfrEnemyLanceGrantOutcome.GrantedReserved && draws == 1
            && one.RollAttempts == 1 && one.QualifiedCandidateCount == 1
            && one.HasReservation && !one.HasSettled && one.GrantedCount == 0);
        Check("reservation is not a committed grant before Wear confirmation",
            one.CommitReservedGrant() && one.GrantedCount == 1 && one.HasSettled && !one.HasReservation);
        Check("second commit on same raid refuses to create a second grant", !one.CommitReservedGrant() && one.GrantedCount == 1);

        draws = 0;
        AsfrEnemyLanceRaidLedger manyMiss = new AsfrEnemyLanceRaidLedger();
        AsfrEnemyLanceGrantOutcome firstMiss = manyMiss.ConsiderCandidate(Candidate(), () => { draws++; return 0.10f; });
        AsfrEnemyLanceGrantOutcome secondMiss = manyMiss.ConsiderCandidate(Candidate(), () => { draws++; return 0f; });
        AsfrEnemyLanceGrantOutcome thirdMiss = manyMiss.ConsiderCandidate(Candidate(), () => { draws++; return 0f; });
        Check("many qualified candidates losing: one draw total, no later candidate re-rolls",
            firstMiss == AsfrEnemyLanceGrantOutcome.Miss
            && secondMiss == AsfrEnemyLanceGrantOutcome.AlreadySettled
            && thirdMiss == AsfrEnemyLanceGrantOutcome.AlreadySettled
            && draws == 1 && manyMiss.RollAttempts == 1 && manyMiss.GrantedCount == 0
            && manyMiss.QualifiedCandidateCount == 3 && manyMiss.HasSettled);

        draws = 0;
        AsfrEnemyLanceRaidLedger manyWin = new AsfrEnemyLanceRaidLedger();
        AsfrEnemyLanceGrantOutcome firstWin = manyWin.ConsiderCandidate(Candidate(), () => { draws++; return 0f; });
        AsfrEnemyLanceGrantOutcome secondAfterWin = manyWin.ConsiderCandidate(Candidate(), () => { draws++; return 0f; });
        Check("many qualified candidates winning: one draw, only first is reserved",
            firstWin == AsfrEnemyLanceGrantOutcome.GrantedReserved
            && secondAfterWin == AsfrEnemyLanceGrantOutcome.AlreadySettled
            && draws == 1 && manyWin.RollAttempts == 1 && manyWin.GrantedCount == 0
            && manyWin.QualifiedCandidateCount == 2 && manyWin.HasReservation);
        Check("winning raid commit yields exactly one granted item", manyWin.CommitReservedGrant() && manyWin.GrantedCount == 1);

        draws = 0;
        AsfrEnemyLanceRaidLedger failedWear = new AsfrEnemyLanceRaidLedger();
        AsfrEnemyLanceGrantOutcome reserved = failedWear.ConsiderCandidate(Candidate(), () => { draws++; return 0.05f; });
        failedWear.AbandonReservedGrant();
        AsfrEnemyLanceGrantOutcome afterFailure = failedWear.ConsiderCandidate(Candidate(), () => { draws++; return 0f; });
        Check("reserved win whose creation/Wear fails stays settled: no retry, no second Pawn grant",
            reserved == AsfrEnemyLanceGrantOutcome.GrantedReserved
            && afterFailure == AsfrEnemyLanceGrantOutcome.AlreadySettled
            && failedWear.RollAttempts == 1 && failedWear.GrantedCount == 0
            && draws == 1 && failedWear.HasSettled && !failedWear.HasReservation);
        Check("abandoned reservation cannot later be committed", !failedWear.CommitReservedGrant() && failedWear.GrantedCount == 0);

        draws = 0;
        AsfrEnemyLanceRaidLedger conflict = new AsfrEnemyLanceRaidLedger();
        AsfrEnemyLanceCandidateInput incompatible = Candidate();
        incompatible.BeltSlotCompatibleWithoutReplacement = false;
        AsfrEnemyLanceGrantOutcome conflictOutcome = conflict.ConsiderCandidate(incompatible, () => { draws++; return 0f; });
        Check("equipment conflict is not a qualified candidate and consumes no roll",
            conflictOutcome == AsfrEnemyLanceGrantOutcome.NoQualifiedCandidate
            && draws == 0 && conflict.IsOpen && conflict.QualifiedCandidateCount == 0);
        AsfrEnemyLanceGrantOutcome laterCompatible = conflict.ConsiderCandidate(Candidate(), () => { draws++; return 0f; });
        Check("incompatible Pawn does not steal the one roll from a later compatible qualified Pawn",
            laterCompatible == AsfrEnemyLanceGrantOutcome.GrantedReserved && draws == 1
            && conflict.QualifiedCandidateCount == 1 && conflict.CommitReservedGrant());

        AsfrEnemyLanceRaidLedger throwing = new AsfrEnemyLanceRaidLedger();
        bool threw = false;
        try
        {
            throwing.ConsiderCandidate(Candidate(), () => { throw new InvalidOperationException("RNG fault"); });
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        draws = 0;
        AsfrEnemyLanceGrantOutcome afterThrow = throwing.ConsiderCandidate(Candidate(), () => { draws++; return 0f; });
        Check("RNG callback exception spends the raid's only draw and cannot re-roll",
            threw && afterThrow == AsfrEnemyLanceGrantOutcome.AlreadySettled
            && throwing.RollAttempts == 1 && throwing.GrantedCount == 0
            && throwing.HasSettled && draws == 0);
    }

    private static void RunRaidProbabilityBoundaries()
    {
        Check("roll 0.00 grants", AsfrEnemySteelificationRules.ShouldGrantRoll(0f));
        Check("roll 0.05 grants", AsfrEnemySteelificationRules.ShouldGrantRoll(0.05f));
        Check("roll 0.099999 grants", AsfrEnemySteelificationRules.ShouldGrantRoll(0.099999f));
        Check("roll exactly 0.10 does not grant (half-open upper bound)", !AsfrEnemySteelificationRules.ShouldGrantRoll(0.10f));
        Check("roll 0.100001 does not grant", !AsfrEnemySteelificationRules.ShouldGrantRoll(0.100001f));
        Check("roll 0.5 and 1.0 do not grant", !AsfrEnemySteelificationRules.ShouldGrantRoll(0.5f)
            && !AsfrEnemySteelificationRules.ShouldGrantRoll(1f));
        Check("negative/NaN/infinite rolls do not grant",
            !AsfrEnemySteelificationRules.ShouldGrantRoll(-0.0001f)
            && !AsfrEnemySteelificationRules.ShouldGrantRoll(float.NaN)
            && !AsfrEnemySteelificationRules.ShouldGrantRoll(float.PositiveInfinity)
            && !AsfrEnemySteelificationRules.ShouldGrantRoll(float.NegativeInfinity));

        AsfrEnemyLanceRaidLedger atBoundary = new AsfrEnemyLanceRaidLedger();
        Check("ledger boundary 0.099999 reserves", atBoundary.ConsiderCandidate(Candidate(), () => 0.099999f)
            == AsfrEnemyLanceGrantOutcome.GrantedReserved);
        AsfrEnemyLanceRaidLedger above = new AsfrEnemyLanceRaidLedger();
        Check("ledger boundary 0.10 misses", above.ConsiderCandidate(Candidate(), () => 0.10f)
            == AsfrEnemyLanceGrantOutcome.Miss && above.GrantedCount == 0);
        AsfrEnemyLanceRaidLedger zeroRoll = new AsfrEnemyLanceRaidLedger();
        Check("ledger boundary 0.00 reserves", zeroRoll.ConsiderCandidate(Candidate(), () => 0f)
            == AsfrEnemyLanceGrantOutcome.GrantedReserved);
        AsfrEnemyLanceRaidLedger nullDraw = new AsfrEnemyLanceRaidLedger();
        Check("missing draw callback fails closed as miss without retry",
            nullDraw.ConsiderCandidate(Candidate(), null) == AsfrEnemyLanceGrantOutcome.Miss
            && nullDraw.RollAttempts == 1 && nullDraw.HasSettled);
    }

    private static void RunRaidScopeNestingAndReset()
    {
        AsfrEnemyLanceRaidScope.ResetForOfflineChecks();
        Check("scope starts inactive/current null", !AsfrEnemyLanceRaidScope.IsActive && AsfrEnemyLanceRaidScope.Current == null);

        float livePoints = 2499f;
        AsfrEnemyLanceRaidScope.Enter(() => livePoints);
        AsfrEnemyLanceRaidSession root = AsfrEnemyLanceRaidScope.Current;
        AsfrEnemyLanceCandidateInput atEntry = Candidate();
        atEntry.RaidPoints = root.ReadRaidPoints();
        int draws = 0;
        AsfrEnemyLanceGrantOutcome beforeAdjusted = root.Ledger.ConsiderCandidate(atEntry, () => { draws++; return 0f; });
        Check("points provider reads live IncidentParms value, not entry snapshot: 2499 no draw",
            beforeAdjusted == AsfrEnemyLanceGrantOutcome.NoQualifiedCandidate && draws == 0 && root.Ledger.IsOpen);

        livePoints = 2500f;
        AsfrEnemyLanceRaidScope.Enter(9999f);
        Check("nested raid/group callback increments depth but keeps same root session/ledger/provider",
            AsfrEnemyLanceRaidScope.IsActive && ReferenceEquals(AsfrEnemyLanceRaidScope.Current, root)
            && root.NestDepth == 2 && root.ReadRaidPoints() == 2500f);
        AsfrEnemyLanceCandidateInput firstGroup = Candidate();
        firstGroup.RaidPoints = root.ReadRaidPoints();
        AsfrEnemyLanceGrantOutcome groupOne = root.Ledger.ConsiderCandidate(firstGroup, () => { draws++; return 0.04f; });
        AsfrEnemyLanceRaidScope.Exit();
        Check("first nested exit does not close outer raid or replace its ledger",
            AsfrEnemyLanceRaidScope.IsActive && ReferenceEquals(AsfrEnemyLanceRaidScope.Current, root)
            && root.NestDepth == 1 && root.Ledger.HasReservation && draws == 1);

        AsfrEnemyLanceRaidScope.Enter(5000f);
        AsfrEnemyLanceCandidateInput secondGroup = Candidate();
        secondGroup.RaidPoints = root.ReadRaidPoints();
        AsfrEnemyLanceGrantOutcome groupTwo = root.Ledger.ConsiderCandidate(secondGroup, () => { draws++; return 0f; });
        Check("later group in same incident cannot draw or reserve a second lance",
            groupTwo == AsfrEnemyLanceGrantOutcome.AlreadySettled && draws == 1
            && root.Ledger.QualifiedCandidateCount == 2 && root.Ledger.RollAttempts == 1
            && root.Ledger.CommitReservedGrant() && root.Ledger.GrantedCount == 1);
        Check("second nested exit keeps outer raid active", !AsfrEnemyLanceRaidScope.Exit() && AsfrEnemyLanceRaidScope.IsActive);
        Check("outer exit closes and clears scope", AsfrEnemyLanceRaidScope.Exit() && !AsfrEnemyLanceRaidScope.IsActive
            && AsfrEnemyLanceRaidScope.Current == null);

        draws = 0;
        AsfrEnemyLanceRaidLedger outsideLedger = new AsfrEnemyLanceRaidLedger();
        AsfrEnemyLanceCandidateInput outside = Candidate();
        outside.RaidIncidentActive = AsfrEnemyLanceRaidScope.IsActive;
        AsfrEnemyLanceGrantOutcome outOfScope = outsideLedger.ConsiderCandidate(outside, () => { draws++; return 0f; });
        Check("after raid scope closes the same candidate facts cannot draw outside a raid",
            outOfScope == AsfrEnemyLanceGrantOutcome.NoQualifiedCandidate && draws == 0 && outsideLedger.IsOpen);

        livePoints = 2600f;
        AsfrEnemyLanceRaidScope.Enter(() => livePoints);
        AsfrEnemyLanceRaidSession nextRaid = AsfrEnemyLanceRaidScope.Current;
        AsfrEnemyLanceCandidateInput next = Candidate();
        next.RaidPoints = nextRaid.ReadRaidPoints();
        AsfrEnemyLanceGrantOutcome independent = nextRaid.Ledger.ConsiderCandidate(next, () => { draws++; return 0f; });
        Check("a later independent enemy raid gets a fresh ledger and its own one draw",
            !ReferenceEquals(nextRaid, root) && independent == AsfrEnemyLanceGrantOutcome.GrantedReserved
            && draws == 1 && nextRaid.Ledger.CommitReservedGrant());
        Check("final cleanup closes test raid scope", AsfrEnemyLanceRaidScope.Exit() && !AsfrEnemyLanceRaidScope.IsActive);
        AsfrEnemyLanceRaidScope.Exit();
        AsfrEnemyLanceRaidScope.ResetForOfflineChecks();
    }

    private static void RunSameScopeNonParticipantsRegression()
    {
        AsfrEnemyLanceRaidScope.ResetForOfflineChecks();
        object raidContext = new object();
        AsfrEnemyLanceRaidScope.Enter(3000f, raidContext);
        AsfrEnemyLanceRaidSession session = AsfrEnemyLanceRaidScope.Current;
        AsfrEnemyLanceRaidLedger ledger = session.Ledger;
        int draws = 0;
        AsfrEnemyLanceRaidScope.Enter(9999f, new object());
        Check("R2 defect1: nested same-scope entry keeps root IncidentParms context/ledger",
            AsfrEnemyLanceRaidScope.Current == session && session.NestDepth == 2
            && ReferenceEquals(session.RaidContext, raidContext));
        Check("R2 defect1: nested exit leaves root raid context intact",
            !AsfrEnemyLanceRaidScope.Exit() && AsfrEnemyLanceRaidScope.Current == session
            && ReferenceEquals(session.RaidContext, raidContext) && session.NestDepth == 1);

        AsfrEnemyLanceCandidateInput crossFactionRelative = Candidate();
        crossFactionRelative.FactionMatchesRaid = false;
        AsfrEnemyLanceGrantOutcome crossOutcome = ledger.ConsiderCandidate(
            crossFactionRelative, () => { draws++; return 0f; });
        Check("R2 defect1: cross-faction relative inside same raid scope is not a qualified candidate",
            crossOutcome == AsfrEnemyLanceGrantOutcome.NoQualifiedCandidate
            && ledger.QualifiedCandidateCount == 0 && ledger.RollAttempts == 0
            && ledger.GrantedCount == 0 && draws == 0 && ledger.IsOpen);

        AsfrEnemyLanceCandidateInput offMapSameFactionWorldPawn = Candidate();
        offMapSameFactionWorldPawn.FactionMatchesRaid = true;
        offMapSameFactionWorldPawn.IsRaidParticipant = false;
        AsfrEnemyLanceGrantOutcome worldOutcome = ledger.ConsiderCandidate(
            offMapSameFactionWorldPawn, () => { draws++; return 0f; });
        Check("R2 defect1: same-faction off-map world relative cannot consume the raid's chance/grant",
            worldOutcome == AsfrEnemyLanceGrantOutcome.NoQualifiedCandidate
            && ledger.QualifiedCandidateCount == 0 && ledger.RollAttempts == 0
            && ledger.GrantedCount == 0 && draws == 0 && ledger.IsOpen);

        Check("R2 defect1: session carries the same IncidentParms-shaped context for participant-list binding",
            ReferenceEquals(session.RaidContext, raidContext)
            && ReferenceEquals(AsfrEnemyLanceRaidScope.Current, session) && session.NestDepth == 1);

        AsfrEnemyLanceCandidateInput actualParticipant = Candidate();
        actualParticipant.RaidPoints = session.ReadRaidPoints();
        actualParticipant.FactionMatchesRaid = true;
        actualParticipant.IsRaidParticipant = true;
        AsfrEnemyLanceGrantOutcome actualOutcome = ledger.ConsiderCandidate(
            actualParticipant, () => { draws++; return 0.05f; });
        Check("R2 defect1: only the actual matching-faction final participant rolls and reserves the one item",
            actualOutcome == AsfrEnemyLanceGrantOutcome.GrantedReserved
            && ledger.QualifiedCandidateCount == 1 && ledger.RollAttempts == 1
            && ledger.GrantedCount == 0 && ledger.HasReservation && draws == 1);
        Check("R2 defect1: actual participant commit gives one carrier grant; prior world relatives granted nothing",
            ledger.CommitReservedGrant() && ledger.GrantedCount == 1 && draws == 1);
        Check("R2 defect1: cleanup closes the regression raid scope",
            AsfrEnemyLanceRaidScope.Exit() && !AsfrEnemyLanceRaidScope.IsActive);
        AsfrEnemyLanceRaidScope.ResetForOfflineChecks();
    }

    private static void RunAiDecisionMatrixAndPrimaryWeaponCoexistence()
    {
        Check("AI baseline lance choice accepted", AsfrEnemyLanceAiRules.ShouldUseLance(Ai()));
        AsfrEnemyLanceAiInput armed = Ai();
        armed.HasPrimaryWeapon = true;
        AsfrEnemyLanceAiInput unarmed = Ai();
        unarmed.HasPrimaryWeapon = false;
        Check("primary weapon co-exists: same lance decision with and without primary",
            AsfrEnemyLanceAiRules.ShouldUseLance(armed) && AsfrEnemyLanceAiRules.ShouldUseLance(unarmed));

        Action<string, Func<AsfrEnemyLanceAiInput, AsfrEnemyLanceAiInput>> reject = (label, change) =>
        {
            AsfrEnemyLanceAiInput x = change(Ai());
            Check("AI falls back (no lance override): " + label, !AsfrEnemyLanceAiRules.ShouldUseLance(x));
        };

        reject("non-hostile/friendly/visitor", x => { x.IsHostileToPlayer = false; return x; });
        reject("player-controlled colonist", x => { x.IsPlayerControlled = true; return x; });
        reject("unspawned/off-map caster", x => { x.SpawnedOnMap = false; return x; });
        reject("dead/destroyed caster", x => { x.IsAlive = false; return x; });
        reject("downed caster", x => { x.Downed = true; return x; });
        reject("caster in mental state", x => { x.InMentalState = true; return x; });
        reject("no worn steelification lance", x => { x.HasWornSteelificationLance = false; return x; });
        reject("worn lance has no charge", x => { x.LanceHasCharge = false; return x; });
        reject("worn lance verb unavailable", x => { x.HasUsableLanceVerb = false; return x; });
        reject("no battlefield target", x => { x.HasTarget = false; return x; });
        reject("target fails shared admissible-target rule", x => { x.TargetIsEligibleBySharedRule = false; return x; });
        reject("target not hostile to caster", x => { x.TargetIsHostileToCaster = false; return x; });
        reject("target has no visible line of sight (blocked/invisible)", x => { x.TargetIsVisible = false; return x; });
        reject("target out of lance range or blocked for this Verb (fallback primary)", x => { x.TargetCanStartCastNow = false; return x; });
    }

    private static void RunNullTargetBattlefieldProbeMatrix()
    {
        AsfrEnemyLanceAiInput wargOrChildAsPreferredTarget = Ai();
        wargOrChildAsPreferredTarget.HasTarget = false;
        wargOrChildAsPreferredTarget.TargetIsEligibleBySharedRule = false;
        wargOrChildAsPreferredTarget.TargetIsHostileToCaster = false;
        wargOrChildAsPreferredTarget.TargetIsVisible = false;
        wargOrChildAsPreferredTarget.TargetCanStartCastNow = false;
        wargOrChildAsPreferredTarget.AnyVisibleCastableEligibleTargetExists = true;
        Check("R2 defect2: null-target call is not locked by ineligible enemyTarget (Warg/child/turret/mech)",
            AsfrEnemyLanceAiRules.ShouldUseLanceForCurrentBattlefield(wargOrChildAsPreferredTarget));
        Check("R2 defect2: explicit-target rule still rejects non-eligible provided target",
            !AsfrEnemyLanceAiRules.ShouldUseLance(wargOrChildAsPreferredTarget));

        AsfrEnemyLanceAiInput armed = wargOrChildAsPreferredTarget;
        armed.HasPrimaryWeapon = true;
        AsfrEnemyLanceAiInput unarmed = wargOrChildAsPreferredTarget;
        unarmed.HasPrimaryWeapon = false;
        Check("R2 defect2: grenade/rifle/melee primary presence does not change null-target battlefield choice",
            AsfrEnemyLanceAiRules.ShouldUseLanceForCurrentBattlefield(armed)
            && AsfrEnemyLanceAiRules.ShouldUseLanceForCurrentBattlefield(unarmed));

        AsfrEnemyLanceAiInput noCastableAdult = wargOrChildAsPreferredTarget;
        noCastableAdult.AnyVisibleCastableEligibleTargetExists = false;
        Check("R2 defect2: with no visible/castable eligible adult, null-target call falls back to vanilla primary",
            !AsfrEnemyLanceAiRules.ShouldUseLanceForCurrentBattlefield(noCastableAdult));

        Action<string, Func<AsfrEnemyLanceAiInput, AsfrEnemyLanceAiInput>> rejectProbe = (label, change) =>
        {
            AsfrEnemyLanceAiInput x = change(wargOrChildAsPreferredTarget);
            Check("R2 null-target probe falls back: " + label,
                !AsfrEnemyLanceAiRules.ShouldUseLanceForCurrentBattlefield(x));
        };

        rejectProbe("non-hostile/friendly/visitor", x => { x.IsHostileToPlayer = false; return x; });
        rejectProbe("player-controlled pawn", x => { x.IsPlayerControlled = true; return x; });
        rejectProbe("off-map/dead caster", x => { x.SpawnedOnMap = false; x.IsAlive = false; return x; });
        rejectProbe("downed caster", x => { x.Downed = true; return x; });
        rejectProbe("mental-state caster", x => { x.InMentalState = true; return x; });
        rejectProbe("no worn steelification lance", x => { x.HasWornSteelificationLance = false; return x; });
        rejectProbe("worn lance has no charge", x => { x.LanceHasCharge = false; return x; });
        rejectProbe("worn lance Verb unavailable", x => { x.HasUsableLanceVerb = false; return x; });
        rejectProbe("bounded probe found no visible/castable eligible adult", x => { x.AnyVisibleCastableEligibleTargetExists = false; return x; });
    }

    private static void RunSharedTargetAndWarmupInterruptionRules(string repo)
    {
        string reason;
        Check("shared target baseline accepted", AsfrSteelificationLanceRules.TryEvaluateTarget(ValidTarget(), out reason) && reason == null);

        AsfrSteelificationTargetInput casterDowned = ValidTarget();
        casterDowned.CasterDowned = true;
        bool downedOk = AsfrSteelificationLanceRules.TryEvaluateTarget(casterDowned, out reason);
        Check("warm-up interruption: downed caster rejected by shared rule",
            !downedOk && reason == AsfrSteelificationLanceRules.ReasonInvalidCaster);

        AsfrSteelificationTargetInput casterOffMap = ValidTarget();
        casterOffMap.CasterValid = false;
        Check("warm-up interruption: off-map/dead caster rejected",
            !AsfrSteelificationLanceRules.TryEvaluateTarget(casterOffMap, out reason)
            && reason == AsfrSteelificationLanceRules.ReasonInvalidCaster);

        AsfrSteelificationTargetInput targetGone = ValidTarget();
        targetGone.IsAlive = false;
        Check("warm-up interruption: target dies before commit",
            !AsfrSteelificationLanceRules.TryEvaluateTarget(targetGone, out reason)
            && reason == AsfrSteelificationLanceRules.ReasonNotAlive);

        AsfrSteelificationTargetInput targetOffMap = ValidTarget();
        targetOffMap.IsSpawnedOnCasterMap = false;
        Check("warm-up interruption: target leaves map/other map",
            !AsfrSteelificationLanceRules.TryEvaluateTarget(targetOffMap, out reason)
            && reason == AsfrSteelificationLanceRules.ReasonOffMap);

        AsfrSteelificationTargetInput targetDowned = ValidTarget();
        targetDowned.IsDowned = true;
        Check("warm-up interruption: target falls down before commit",
            !AsfrSteelificationLanceRules.TryEvaluateTarget(targetDowned, out reason)
            && reason == AsfrSteelificationLanceRules.ReasonDowned);

        AsfrSteelificationTargetInput targetAlready = ValidTarget();
        targetAlready.HasExistingSolidification = true;
        Check("warm-up interruption: target already becomes solid elsewhere",
            !AsfrSteelificationLanceRules.TryEvaluateTarget(targetAlready, out reason)
            && reason == AsfrSteelificationLanceRules.ReasonAlreadySolidified);

        AsfrSteelificationTargetInput targetRecovering = ValidTarget();
        targetRecovering.IsRecovering = true;
        Check("warm-up interruption: target enters recovery before commit",
            !AsfrSteelificationLanceRules.TryEvaluateTarget(targetRecovering, out reason)
            && reason == AsfrSteelificationLanceRules.ReasonRecovering);

        string rules = StripComments(Source(repo, "Combat/AsfrSteelificationLanceRules.cs"));
        Check("live adapter populates CasterDowned from Pawn.Downed",
            rules.Contains("input.CasterDowned = caster != null && caster.Downed;"));
        int live = Index(rules, "TryEvaluateLiveTarget(");
        int assignments = Index(rules, "input.CasterDowned = caster != null && caster.Downed;", live);
        Check("CasterDowned assignment remains inside the live shared-rule adapter", live >= 0 && assignments > live);

        string verb = StripComments(Source(repo, "Combat/Verb_AsfrSteelificationLance.cs"));
        int eligible = Index(verb, "private bool IsEligibleTarget(");
        int worn = Index(verb, "Apparel wornEquipment = EquipmentSource as Apparel;", eligible);
        int wearing = Index(verb, "!caster.apparel.Wearing(wornEquipment)", eligible);
        int targetParams = Index(verb, "verbProps.targetParams.CanTarget(", eligible);
        Check("stripped/unworn lance invalidates the old warm-up Verb before target-parameter checks",
            eligible >= 0 && worn > eligible && wearing > worn && targetParams > wearing
            && verb.Contains("reasonKey = AsfrSteelificationLanceRules.ReasonInvalidCaster;"));
        Check("interruption uses the same IsEligibleTarget shared by preview/warm-up/final shot",
            Count(verb, "IsEligibleTarget(") >= 6 && Count(verb, "AsfrSteelificationLanceRules.TryEvaluateLiveTarget(") == 1);
        Check("final shot still calls unique service commit and one consumption point",
            Count(StripComments(verb), "AsfrSteelificationLanceService.TryExecute(") == 1
            && Count(StripComments(verb), "ConsumeSpentEquipment(equipment);") == 1
            && Index(StripComments(verb), "if (!committed)") < Index(StripComments(verb), "ConsumeSpentEquipment(equipment);"));
    }

    private static void RunXmlAndSourceGuards(string repo)
    {
        string xml = File.ReadAllText(DefPath(repo, "Items/Asfr_SteelificationLance.xml"));
        XDocument doc = XDocument.Parse(xml);
        XNamespace none = XNamespace.None;
        XElement def = doc.Root.Elements("ThingDef")
            .FirstOrDefault(e => (string)e.Element("defName") == AsfrSteelificationLanceRules.DefName);
        Check("lance def exists and remains isolated from vanilla shared generation",
            def != null && (string)def.Element("generateAllowChance") == "0"
            && def.Element("tradeTags") == null && def.Element("thingSetMakerTags") == null
            && !xml.Contains("Artifacts</"));
        XElement verb = def != null ? def.Element("verbs")?.Elements("li").FirstOrDefault() : null;
        Check("existing lance Verb/range/warmup/sounds unchanged and still single-use",
            verb != null
            && (string)verb.Element("verbClass") == AsfrSteelificationLanceRules.VerbClassName
            && Near((double)verb.Element("range"), 41.9)
            && Near((double)verb.Element("warmupTime"), 2.2)
            && (string)verb.Element("onlyManualCast") == "True"
            && (string)verb.Element("soundCast") == "PsychicShockLanceCast"
            && (string)verb.Element("soundAiming") == "PsychicArtifactWarmupSustained");
        XElement reloadable = def != null
            ? def.Element("comps")?.Elements("li").FirstOrDefault(e => (string)e.Attribute("Class") == "CompProperties_ApparelReloadable")
            : null;
        Check("reloadable comp remains maxCharges=1 destroyOnEmpty=true, belt waist layer untouched",
            reloadable != null && (string)reloadable.Element("maxCharges") == "1"
            && (string)reloadable.Element("destroyOnEmpty") == "true"
            && def.Element("apparel")?.Element("layers")?.Value.Contains("Belt") == true
            && def.Element("apparel")?.Element("bodyPartGroups")?.Value.Contains("Waist") == true);

        string rules = StripComments(Source(repo, "Combat/AsfrEnemySteelificationRules.cs"));
        string patches = StripComments(Source(repo, "Patches/AsfrEnemySteelificationPatches.cs"));
        string lanceRules = StripComments(Source(repo, "Combat/AsfrSteelificationLanceRules.cs"));
        string lanceVerb = StripComments(Source(repo, "Combat/Verb_AsfrSteelificationLance.cs"));
        string bootstrap = StripComments(Source(repo, "AsfrBootstrap.cs"));

        Check("four new Harmony patch classes are declared",
            Regex.Matches(patches, "\\[HarmonyPatch\\(").Count == 4);
        Check("raid scope patch wraps only IncidentWorker_RaidEnemy.TryExecuteWorker",
            patches.Contains("[HarmonyPatch(typeof(IncidentWorker_RaidEnemy), \"TryExecuteWorker\")]")
            && !patches.Contains("RaidFriendly") && !patches.Contains("IncidentWorker_Raid.TryExecuteWorker")
            && patches.Contains("AsfrEnemyLanceRaidScope.Enter(")
            && Norm(patches).Contains(Norm("() => raidParms != null ? raidParms.points : float.NaN, raidParms);"))
            && patches.Contains("AsfrEnemyLanceRaidScope.Exit();"));
        Check("raid scope uses a finalizer for balanced cleanup, never an HTTP-like postfix-only leak",
            patches.Contains("[HarmonyFinalizer]") && patches.Contains("private static Exception Finalizer(bool __state, Exception __exception)"));
        Check("R2 defect1: global PawnApparelGenerator postfix is gone; no Pawn generation hook remains",
            !patches.Contains("PawnApparelGenerator") && !patches.Contains("GenerateStartingApparelFor")
            && !patches.Contains("AfterStartingApparel"));
        Check("R2 defect1: only successful non-debug final TryGenerateRaidInfo list invokes grant runtime",
            patches.Contains("[HarmonyPatch(typeof(IncidentWorker_Raid), \"TryGenerateRaidInfo\")]")
            && Norm(patches).Contains(Norm("private static void Postfix( bool __result, IncidentParms parms, ref List<Pawn> pawns, bool debugTest)"))
            && patches.Contains("if (!__result || debugTest)")
            && patches.Contains("AsfrEnemySteelificationRuntime.GrantToRaidParticipants(parms, pawns);"));
        Check("AI patch prefixes only Pawn.TryGetAttackVerb and returns original on every non-selected state",
            patches.Contains("[HarmonyPatch(typeof(Pawn), nameof(Pawn.TryGetAttackVerb))]")
            && patches.Contains("if (!allowManualCastWeapons || __instance == null)")
            && patches.Contains("__result = lance;")
            && patches.Contains("return false;")
            && patches.Contains("AsfrEnemySteelificationRuntime.TryChooseAiLanceVerb(__instance, target, out lance)"));
        Check("R2 defect2: AttackTargetFinder.BestAttackTarget is prefixed with caller validator ref, preserving originals by AND",
            patches.Contains("[HarmonyPatch(typeof(AttackTargetFinder), nameof(AttackTargetFinder.BestAttackTarget))]")
            && Norm(patches).Contains(Norm("private static void Prefix(IAttackTargetSearcher searcher, ref Predicate<Thing> validator)"))
            && patches.Contains("RestrictAiTargetScan(searcher, ref validator);")
            && patches.Contains("originalValidator != null && !originalValidator(thing)")
            && patches.Contains("IsAiLanceTargetNow(caster, thing as Pawn, usableLance)"));
        Check("no JobGiver/JobDef/overall ThinkTree replacement or new job loop was introduced",
            !patches.Contains("JobGiver") && !patches.Contains("JobDriver") && !patches.Contains("StartJob")
            && !patches.Contains("JobDefOf"));
        Check("existing Harmony PatchAll auto-discovers the new assembly-local patches without bootstrap edits",
            bootstrap.Contains("new Harmony(HarmonyId).PatchAll(Assembly.GetExecutingAssembly())"));

        int participantMethod = Index(patches, "internal static void GrantToRaidParticipants(");
        int contextBind = Index(patches, "!ReferenceEquals(session.RaidContext, parms)", participantMethod);
        int factionVar = Index(patches, "Faction raidFaction = parms.faction;", contextBind);
        int factionLoopGuard = Index(patches, "pawn.Faction != raidFaction", factionVar);
        int canWear = Index(patches, "bool canWear = !alreadyWears && CanWearNewLance(pawn, lanceDef);", factionLoopGuard);
        int consider = Index(patches, "ledger.ConsiderCandidate(input, () => Rand.Value)", canWear);
        int reservedGate = Index(patches, "if (outcome != AsfrEnemyLanceGrantOutcome.GrantedReserved)", consider);
        int create = Index(patches, "worn = TryCreateAndWearNewLance(pawn, lanceDef);", reservedGate);
        int commit = Index(patches, "ledger.CommitReservedGrant()", create);
        int abandon = Index(patches, "ledger.AbandonReservedGrant();", create);
        Check("R2 defect1: same parms context -> actual list loop -> explicit faction equality -> preflight -> one roll -> raw item",
            participantMethod >= 0 && contextBind > participantMethod && factionVar > contextBind
            && factionLoopGuard > factionVar && canWear > factionLoopGuard && consider > canWear
            && reservedGate > consider && create > reservedGate && commit > create && abandon > create,
            "method=" + participantMethod + " context=" + contextBind + " faction=" + factionLoopGuard
            + " canWear=" + canWear + " consider=" + consider + " create=" + create + " commit=" + commit);
        Check("R2 defect1: loop source is final participants List<Pawn>; no global generation/relative callback path exists",
            patches.Contains("for (int i = 0; i < pawns.Count; i++)")
            && patches.Contains("pawn.Faction != raidFaction")
            && patches.Contains("!seenPawnIds.Add(pawn.thingIDNumber)")
            && !patches.Contains("WorldPawns") && !patches.Contains("GeneratePawn(")
            && !patches.Contains("Thing_AsfrLivingStatue"));
        string candidateDecision = BraceSection(rules, "public static bool IsCandidate(");
        Check("R2 defect1 pure candidate requires same raid faction and membership in actual participants",
            candidateDecision.Contains("input.FactionMatchesRaid")
            && candidateDecision.Contains("input.IsRaidParticipant")
            && patches.Contains("FactionMatchesRaid = raidFaction != null && faction == raidFaction,")
            && patches.Contains("IsRaidParticipant = isRaidParticipant,")
            && patches.Contains("AlreadyWearsSteelificationLance = alreadyWears,"));
        Check("postfix has an explicit non-delivery settle path and no retry/second candidate loop",
            patches.Contains("if (!worn)") && patches.Contains("ledger.AbandonReservedGrant();")
            && !patches.Contains("foreach") && !patches.Contains("while ("));
        string canWearBody = Section(patches, "private static bool CanWearNewLance(", "private static bool TryCreateAndWearNewLance(");
        Check("preflight checks body parts, PawnCanWear(gender/stage) and all-layer compatibility without replacement",
            canWearBody.Contains("ApparelUtility.HasPartsToWear(pawn, lanceDef)")
            && canWearBody.Contains("lanceDef.apparel.PawnCanWear(pawn, false)")
            && canWearBody.Contains("pawn.apparel.CanWearWithoutDroppingAnything(lanceDef)"));
        string makeWearBody = Section(patches, "private static bool TryCreateAndWearNewLance(", "private static void DestroyUndeliveredLance(");
        Check("new Apparel is created once, compatibility rechecked, then Wear(dropReplacedApparel:false) only",
            Count(makeWearBody, "ThingMaker.MakeThing(lanceDef, null) as Apparel") == 1
            && Count(makeWearBody, "CanWearNewLance(pawn, lanceDef)") >= 2
            && Count(makeWearBody, "pawn.apparel.Wear(newLance, false, false);") == 1
            && Index(makeWearBody, "CanWearNewLance(pawn, lanceDef)") < Index(makeWearBody, "ThingMaker.MakeThing")
            && Index(makeWearBody, "ThingMaker.MakeThing") < Index(makeWearBody, "pawn.apparel.Wear"));
        Check("Wear success is confirmed by Wearing before commit; failure destroys only the new undelivered object",
            patches.Contains("bool worn = pawn.apparel.Wearing(newLance);")
            && patches.Contains("if (!worn)") && patches.Contains("DestroyUndeliveredLance(newLance);")
            && patches.Contains("lance.Destroy(DestroyMode.Vanish);"));
        Check("enemy injection never drops/replaces/world-spawns loot and never calls generateAllowChance",
            !Regex.IsMatch(patches, @"\.TryDrop\s*\(|\.DropAll\s*\(|\.DropAllOrMoveAllToInventory\s*\(|GenSpawn\.|GenPlace\." )
            && !patches.Contains("generateAllowChance")
            && patches.Contains("ThingMaker.MakeThing(lanceDef, null) as Apparel")
            && Count(patches, "ThingMaker.MakeThing(") == 1);
        Check("runtime never strips or destroys an existing worn belt",
            !patches.Contains("DestroyAll") && !patches.Contains("apparel.Remove(")
            && !patches.Contains("Wear(newLance, true,"));

        string aiChoose = BraceSection(patches, "internal static bool TryChooseAiLanceVerb(");
        string targetNow = BraceSection(patches, "private static bool IsAiLanceTargetNow(");
        string targetProbe = BraceSection(patches, "private static bool HasUsableLanceTargetNow(");
        string targetScan = BraceSection(patches, "internal static void RestrictAiTargetScan(");
        Check("R2 defect2: null-target call probes any visible/castable eligible adult instead of reading enemyTarget",
            aiChoose.Contains("if (passedTarget == null)")
            && aiChoose.Contains("input.AnyVisibleCastableEligibleTargetExists = HasUsableLanceTargetNow(caster, usableLance);")
            && aiChoose.Contains("AsfrEnemyLanceAiRules.ShouldUseLanceForCurrentBattlefield(input)")
            && !patches.Contains("mindState.enemyTarget")
            && !patches.Contains("selectedTarget"));
        Check("R2 defect2: probe uses vanilla BestAttackTarget with auto-attack flags/range and a recursion guard",
            targetProbe.Contains("AttackTargetFinder.BestAttackTarget(")
            && targetProbe.Contains("(TargetScanFlags)291")
            && targetProbe.Contains("usableLance.EffectiveRange")
            && targetProbe.Contains("lanceTargetProbeDepth++")
            && targetProbe.Contains("finally")
            && targetProbe.Contains("lanceTargetProbeDepth--")
            && targetProbe.Contains("IsInsideLanceTargetProbe()")
            && aiChoose.Contains("if (IsInsideLanceTargetProbe(caster))"));
        Check("R2 defect2: target scan restricts to eligible adults only when a currently castable one exists; original validator ANDed",
            targetScan.Contains("if (IsInsideLanceTargetProbe())")
            && targetScan.Contains("TryBuildCarrierInput(caster, out carrierInput, out usableLance)")
            && targetScan.Contains("if (!HasUsableLanceTargetNow(caster, usableLance))")
            && targetScan.Contains("Predicate<Thing> originalValidator = validator;")
            && targetScan.Contains("originalValidator != null && !originalValidator(thing)")
            && targetScan.Contains("IsAiLanceTargetNow(caster, thing as Pawn, usableLance)"));
        Check("AI target check uses shared target rule, hostility, visibility and exact Verb CanHitTarget; no hidden data",
            targetNow.Contains("GenHostility.HostileTo(caster, target)")
            && targetNow.Contains("AsfrSteelificationLanceRules.TryEvaluateLiveTarget(")
            && targetNow.Contains("InvisibilityUtility.IsPsychologicallyInvisible(target)")
            && targetNow.Contains("GenSight.LineOfSight(caster.Position, target.Position, caster.Map, true)")
            && targetNow.Contains("usableLance.CanHitTarget(new LocalTargetInfo(target))")
            && !Regex.IsMatch(aiChoose, @"\.health\b|Doctor|WorkType|\.skills\b|relations|RoyalTitle|\bIdeo\b|RCellFinder")
            && !Regex.IsMatch(targetNow, @"\.health\b|Doctor|WorkType|\.skills\b|relations|RoyalTitle|\bIdeo\b|RCellFinder")
            && !Regex.IsMatch(targetScan, @"\.health\b|Doctor|WorkType|\.skills\b|relations|RoyalTitle|\bIdeo\b|RCellFinder"));
        string aiDecision = BraceSection(rules, "public static bool ShouldUseLance(");
        Check("AI pure decision ignores HasPrimaryWeapon, so lance is eligible alongside any firearm",
            !aiDecision.Contains("HasPrimaryWeapon"));
        string aiProbeDecision = BraceSection(rules, "public static bool ShouldUseLanceForCurrentBattlefield(");
        Check("R2 pure null-target decision depends on carrier readiness + any eligible target, never primary/range of primary/enemyTarget",
            aiProbeDecision.Contains("IsCarrierReady(input)")
            && aiProbeDecision.Contains("input.AnyVisibleCastableEligibleTargetExists")
            && !aiProbeDecision.Contains("HasPrimaryWeapon")
            && !aiProbeDecision.Contains("HasTarget"));
        Check("AI finds exact worn lance Verb, not arbitrary FirstApparelVerb",
            patches.Contains("candidate is Verb_AsfrSteelificationLance && candidate.Available()")
            && !patches.Contains("FirstApparelVerb"));

        Check("existing shared target rules gained a downed-caster rejection without removing old checks",
            lanceRules.Contains("if (input.CasterDowned)")
            && lanceRules.Contains("reasonKey = ReasonInvalidCaster;")
            && lanceRules.Contains("input.CasterDowned = caster != null && caster.Downed;")
            && lanceRules.Contains("if (!input.CasterValid)"));
        int exec = Index(lanceVerb, "AsfrSteelificationLanceService.TryExecute(");
        Check("existing single transaction/consume order remains: TryExecute -> committed check -> Consume equipment",
            exec >= 0
            && Index(lanceVerb, "if (!committed)", exec) > exec
            && Index(lanceVerb, "ConsumeSpentEquipment(equipment);", exec) > Index(lanceVerb, "if (!committed)", exec)
            && Index(lanceVerb, "NotifyHit(caster, target, statue);") > Index(lanceVerb, "ConsumeSpentEquipment(equipment);"));
        Check("new production code mentions neither Core-source references nor V2/global refactor hooks",
            !rules.Contains("MindExpansion.Core") && !patches.Contains("MindExpansion.Core")
            && !rules.Contains("Global") && !patches.Contains("SaveGameData"));
    }

    private static string Section(string text, string startNeedle, string endNeedle)
    {
        int start = Index(text, startNeedle);
        if (start < 0) return string.Empty;
        int end = Index(text, endNeedle, start + startNeedle.Length);
        if (end < 0) end = text.Length;
        return text.Substring(start, end - start);
    }

    private static string BraceSection(string text, string startNeedle)
    {
        int start = Index(text, startNeedle);
        if (start < 0) return string.Empty;
        int open = text.IndexOf('{', start);
        if (open < 0) return string.Empty;
        int depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0) return text.Substring(start, i - start + 1);
            }
        }

        return string.Empty;
    }

    private static void RunCompiledAssemblyChecks()
    {
        string asfrPath = typeof(AsfrEnemySteelificationRules).Assembly.Location;
        using (ModuleDefinition module = ModuleDefinition.ReadModule(
            asfrPath, new ReaderParameters { ReadSymbols = false, InMemory = true }))
        {
            TypeDefinition rules = FindType(module, "MindExpansion.ASFR.AsfrEnemySteelificationRules");
            TypeDefinition candidate = FindType(module, "MindExpansion.ASFR.AsfrEnemyLanceCandidateInput");
            TypeDefinition ledger = FindType(module, "MindExpansion.ASFR.AsfrEnemyLanceRaidLedger");
            TypeDefinition session = FindType(module, "MindExpansion.ASFR.AsfrEnemyLanceRaidSession");
            TypeDefinition scope = FindType(module, "MindExpansion.ASFR.AsfrEnemyLanceRaidScope");
            TypeDefinition aiRules = FindType(module, "MindExpansion.ASFR.AsfrEnemyLanceAiRules");
            TypeDefinition runtime = FindType(module, "MindExpansion.ASFR.AsfrEnemySteelificationRuntime");
            Check("compiled ASFR contains all new pure types (candidate, ledger, session, scope, AI rules)",
                candidate != null && ledger != null && session != null && scope != null && rules != null && aiRules != null
                && HasMethod(rules, "IsCandidate", 1) && HasMethod(rules, "ShouldGrantRoll", 1)
                && HasMethod(rules, "IsRaidPointEligible", 1)
                && HasMethod(aiRules, "IsCarrierReady", 1)
                && HasMethod(aiRules, "ShouldUseLance", 1)
                && HasMethod(aiRules, "ShouldUseLanceForCurrentBattlefield", 1)
                && HasMethod(ledger, "ConsiderCandidate", 2)
                && HasMethod(ledger, "CommitReservedGrant", 0)
                && HasMethod(ledger, "AbandonReservedGrant", 0));
            Check("compiled raid scope has Enter overloads with context, Exit and offline reset",
                HasMethod(scope, "Enter", 2) && HasMethod(scope, "Exit", 0)
                && HasMethod(scope, "ResetForOfflineChecks", 0));
            Check("compiled runtime has final-participant / AI adapters", runtime != null
                && HasMethod(runtime, "GrantToRaidParticipants", 2)
                && HasMethod(runtime, "TryChooseAiLanceVerb", 3));

            TypeDefinition raidPatch = FindType(module, "MindExpansion.ASFR.Patch_AsfrEnemyLanceRaidScope");
            TypeDefinition participantsPatch = FindType(module, "MindExpansion.ASFR.Patch_AsfrEnemyLanceRaidParticipants");
            TypeDefinition aiPatch = FindType(module, "MindExpansion.ASFR.Patch_AsfrEnemyLanceAiChooseVerb");
            TypeDefinition targetScanPatch = FindType(module, "MindExpansion.ASFR.Patch_AsfrEnemyLanceAiTargetScan");
            Check("compiled assembly carries the four expected R2 HarmonyPatch types",
                raidPatch != null && participantsPatch != null && aiPatch != null && targetScanPatch != null
                && HasAttribute(raidPatch, "HarmonyPatch") && HasAttribute(participantsPatch, "HarmonyPatch")
                && HasAttribute(aiPatch, "HarmonyPatch") && HasAttribute(targetScanPatch, "HarmonyPatch"));
            Check("compiled HarmonyPatch args bind enemy raid, final participant list, attack verb and BestAttackTarget",
                HarmonyTargets(raidPatch, "RimWorld.IncidentWorker_RaidEnemy", "TryExecuteWorker")
                && HarmonyTargets(participantsPatch, "RimWorld.IncidentWorker_Raid", "TryGenerateRaidInfo")
                && HarmonyTargets(aiPatch, "Verse.Pawn", "TryGetAttackVerb")
                && HarmonyTargets(targetScanPatch, "Verse.AI.AttackTargetFinder", "BestAttackTarget"));
            MethodDefinition raidPrefix = FindMethod(raidPatch, "Prefix");
            MethodDefinition raidFinalizer = FindMethod(raidPatch, "Finalizer");
            MethodDefinition participantsPostfix = FindMethod(participantsPatch, "Postfix");
            MethodDefinition aiPrefix = FindMethod(aiPatch, "Prefix");
            MethodDefinition targetScanPrefix = FindMethod(targetScanPatch, "Prefix");
            Check("compiled patch methods carry correct prefix/finalizer/postfix attributes",
                raidPrefix != null && HasAttribute(raidPrefix, "HarmonyPrefix")
                && raidFinalizer != null && HasAttribute(raidFinalizer, "HarmonyFinalizer")
                && participantsPostfix != null && HasAttribute(participantsPostfix, "HarmonyPostfix")
                && aiPrefix != null && HasAttribute(aiPrefix, "HarmonyPrefix")
                && targetScanPrefix != null && HasAttribute(targetScanPrefix, "HarmonyPrefix"));
            Check("compiled raid prefix enters scope and finalizer exits it",
                UsesCall(raidPrefix, "AsfrEnemyLanceRaidScope", "Enter")
                && UsesCall(raidFinalizer, "AsfrEnemyLanceRaidScope", "Exit"));
            Check("compiled participant postfix/AI prefix/target-scan prefix invoke only their runtime handlers",
                UsesCall(participantsPostfix, "AsfrEnemySteelificationRuntime", "GrantToRaidParticipants")
                && UsesCall(aiPrefix, "AsfrEnemySteelificationRuntime", "TryChooseAiLanceVerb")
                && UsesCall(targetScanPrefix, "AsfrEnemySteelificationRuntime", "RestrictAiTargetScan")
                && participantsPostfix != null && participantsPostfix.Parameters.Count >= 3
                && participantsPostfix.Parameters[2].ParameterType.IsByReference);

            MethodDefinition after = FindMethod(runtime, "GrantToRaidParticipants");
            MethodDefinition create = FindMethod(runtime, "TryCreateAndWearNewLance");
            MethodDefinition canWear = FindMethod(runtime, "CanWearNewLance");
            MethodDefinition aiChoose = FindMethod(runtime, "TryChooseAiLanceVerb");
            Check("compiled GrantToRaidParticipants IL orders ConsiderCandidate -> TryCreateAndWear -> Commit",
                CallIndex(after, "AsfrEnemyLanceRaidLedger", "ConsiderCandidate") >= 0
                && CallIndex(after, "AsfrEnemySteelificationRuntime", "TryCreateAndWearNewLance")
                    > CallIndex(after, "AsfrEnemyLanceRaidLedger", "ConsiderCandidate")
                && CallIndex(after, "AsfrEnemyLanceRaidLedger", "CommitReservedGrant")
                    > CallIndex(after, "AsfrEnemySteelificationRuntime", "TryCreateAndWearNewLance")
                && UsesCall(after, "AsfrEnemyLanceRaidLedger", "AbandonReservedGrant"));
            Check("compiled preflight IL calls HasPartsToWear, PawnCanWear and CanWearWithoutDroppingAnything",
                UsesCall(canWear, "ApparelUtility", "HasPartsToWear")
                && UsesCall(canWear, "ApparelProperties", "PawnCanWear")
                && UsesCall(canWear, "Pawn_ApparelTracker", "CanWearWithoutDroppingAnything"));
            Check("compiled create/wear IL calls preflight -> ThingMaker.MakeThing -> Wear -> Wearing",
                CallIndex(create, "AsfrEnemySteelificationRuntime", "CanWearNewLance") >= 0
                && CallIndex(create, "ThingMaker", "MakeThing")
                    > CallIndex(create, "AsfrEnemySteelificationRuntime", "CanWearNewLance")
                && CallIndex(create, "Pawn_ApparelTracker", "Wear")
                    > CallIndex(create, "ThingMaker", "MakeThing")
                && CallIndex(create, "Pawn_ApparelTracker", "Wearing") > CallIndex(create, "Pawn_ApparelTracker", "Wear"));
            Check("compiled enemy runtime calls MakeThing exactly once and Wear exactly once across the whole type",
                CountCalls(runtime, "ThingMaker", "MakeThing") == 1
                && CountCalls(runtime, "Pawn_ApparelTracker", "Wear") == 1);
            Check("compiled enemy runtime has no TryDrop/DropAll/GenSpawn/GenPlace call sites",
                CountCalls(runtime, "Pawn_ApparelTracker", "TryDrop") == 0
                && CountCalls(runtime, "Pawn_ApparelTracker", "DropAll") == 0
                && CountCalls(runtime, "Pawn_ApparelTracker", "DropAllOrMoveAllToInventory") == 0
                && CountCalls(runtime, "GenSpawn", "Spawn") == 0
                && CountCalls(runtime, "GenPlace", "TryPlaceThing") == 0);
            Check("compiled explicit-target AI chooser uses shared target rule/visibility, never FirstApparelVerb",
                UsesCall(aiChoose, "AsfrSteelificationLanceRules", "TryEvaluateLiveTarget")
                && UsesCall(aiChoose, "GenHostility", "HostileTo")
                && UsesCall(aiChoose, "GenSight", "LineOfSight")
                && UsesCall(aiChoose, "Verb", "CanHitTarget")
                && UsesCall(aiChoose, "AsfrEnemyLanceAiRules", "ShouldUseLance")
                && CountCalls(runtime, "Pawn_ApparelTracker", "get_FirstApparelVerb") == 0);
            Check("compiled R2 null-target path calls bounded BestAttackTarget probe and battlefield pure decision",
                UsesCall(aiChoose, "AsfrEnemySteelificationRuntime", "HasUsableLanceTargetNow")
                && UsesCall(aiChoose, "AsfrEnemyLanceAiRules", "ShouldUseLanceForCurrentBattlefield"));
            MethodDefinition targetProbe = FindMethod(runtime, "HasUsableLanceTargetNow");
            MethodDefinition targetScan = FindMethod(runtime, "RestrictAiTargetScan");
            MethodDefinition targetNow = FindMethod(runtime, "IsAiLanceTargetNow");
            Check("compiled target probe uses AttackTargetFinder.BestAttackTarget + worn lance EffectiveRange + recursion guard",
                UsesCall(targetProbe, "AttackTargetFinder", "BestAttackTarget")
                && UsesCall(targetProbe, "Verb", "get_EffectiveRange")
                && UsesCall(targetScan, "AsfrEnemySteelificationRuntime", "TryBuildCarrierInput")
                && UsesCall(targetScan, "AsfrEnemySteelificationRuntime", "HasUsableLanceTargetNow")
                && targetScan.Body.Instructions.Any(i => i.Operand is MethodReference mr
                    && mr.Name == ".ctor" && mr.DeclaringType.FullName.StartsWith("System.Predicate`1", StringComparison.Ordinal)));
            Check("compiled target eligibility helper uses shared rule, hostility, sight and exact Verb CanHitTarget",
                UsesCall(targetNow, "AsfrSteelificationLanceRules", "TryEvaluateLiveTarget")
                && UsesCall(targetNow, "GenHostility", "HostileTo")
                && UsesCall(targetNow, "GenSight", "LineOfSight")
                && UsesCall(targetNow, "Verb", "CanHitTarget"));

            TypeDefinition sharedRules = FindType(module, "MindExpansion.ASFR.AsfrSteelificationLanceRules");
            MethodDefinition live = FindMethod(sharedRules, "TryEvaluateLiveTarget");
            Check("compiled shared live-target adapter reads Pawn.Downed",
                UsesCall(live, "Pawn", "get_Downed"));
        }
    }

    private static void RunPinnedRimWorldIlChecks()
    {
        string gameAsm = typeof(Pawn).Assembly.Location;
        using (ModuleDefinition module = ModuleDefinition.ReadModule(
            gameAsm, new ReaderParameters { ReadSymbols = false, InMemory = true }))
        {
            Check("pinned RimWorld assembly is the expected 1.6-era Assembly-CSharp with required entrypoints",
                module.Name == "Assembly-CSharp.dll"
                && FindType(module, "RimWorld.PawnApparelGenerator") != null
                && FindType(module, "RimWorld.IncidentWorker_RaidEnemy") != null
                && FindType(module, "RimWorld.JobGiver_AIFightEnemy") != null);

            MethodDefinition tryVerb = FindMethod(FindType(module, "Verse.Pawn"), "TryGetAttackVerb");
            int primary = CallIndex(tryVerb, "Pawn_EquipmentTracker", "get_Primary");
            int primaryEq = CallIndex(tryVerb, "Pawn_EquipmentTracker", "get_PrimaryEq");
            int apparel = CallIndex(tryVerb, "Pawn_ApparelTracker", "get_FirstApparelVerb");
            int firstReturn = FirstRetIndex(tryVerb);
            Check("vanilla Pawn.TryGetAttackVerb checks primary equipment first and returns before FirstApparelVerb",
                primary >= 0 && primaryEq > primary && apparel > firstReturn && firstReturn >= 0 && primaryEq < apparel,
                "primary=" + primary + " firstRet=" + firstReturn + " apparel=" + apparel);
            Check("vanilla TryGetAttackVerb still consults FirstApparelVerb only as later fallback",
                apparel >= 0 && UsesCall(tryVerb, "Pawn_ApparelTracker", "get_FirstApparelVerb"));
            MethodDefinition firstApparel = FindMethod(FindType(module, "RimWorld.Pawn_ApparelTracker"), "get_FirstApparelVerb");
            Check("vanilla FirstApparelVerb walks WornApparel and returns AllVerbs[0] of first CompApparelVerbOwner",
                UsesCall(firstApparel, "Pawn_ApparelTracker", "get_WornApparel")
                && UsesCall(firstApparel, "ThingWithComps", "GetComp")
                && UsesCall(firstApparel, "CompApparelVerbOwner", "get_AllVerbs"));

            MethodDefinition canUse = FindMethod(FindType(module, "RimWorld.PawnApparelGenerator"), "CanUsePair");
            Check("vanilla CanUsePair checks price, headgear, PawnCanWear, apparel tags and generateAllowChance",
                UsesCall(canUse, "ThingStuffPair", "get_Price")
                && UsesCall(canUse, "PawnApparelGenerator", "IsHeadgear")
                && UsesCall(canUse, "ApparelProperties", "PawnCanWear")
                && UsesCall(canUse, "Rand", "ChanceSeeded")
                && canUse.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == "generateAllowChance"));
            MethodDefinition generate = FindMethod(FindType(module, "RimWorld.PawnApparelGenerator"), "GenerateStartingApparelFor");
            Check("vanilla GenerateStartingApparelFor builds ordinary set; R2 no longer hooks global starting-apparel generation",
                CallIndex(generate, "Pawn_ApparelTracker", "DestroyAll") >= 0
                && CallIndex(generate, "PossibleApparelSet", "GiveToPawn") >= 0
                && CallIndex(generate, "PawnApparelGenerator", "PostProcessApparel") >= 0);

            MethodDefinition fight = FindMethod(FindType(module, "RimWorld.JobGiver_AIFightEnemy"), "TryGiveJob");
            int update = CallIndex(fight, "JobGiver_AIFightEnemy", "UpdateEnemyTarget");
            int fightTryVerb = CallIndex(fight, "Pawn", "TryGetAttackVerb");
            Check("vanilla AI FightEnemy updates real target first, then asks Pawn.TryGetAttackVerb",
                update >= 0 && fightTryVerb > update);
            MethodDefinition findIf = FindMethod(FindType(module, "RimWorld.JobGiver_AIFightEnemy"), "FindAttackTargetIfPossible");
            Check("vanilla target acquisition gate calls TryGetAttackVerb(pawn,null) before FindAttackTarget",
                CallIndex(findIf, "Pawn", "TryGetAttackVerb") >= 0
                && CallIndex(findIf, "JobGiver_AIFightEnemy", "FindAttackTarget")
                    > CallIndex(findIf, "Pawn", "TryGetAttackVerb"));
            MethodDefinition auto = FindMethod(FindType(module, "Verse.AI.JobDriver_Wait"), "CheckForAutoAttack");
            Check("vanilla Wait_Combat auto attack uses CurrentEffectiveVerb then BestShootTargetFromCurrentPosition then TryStartAttack",
                CallIndex(auto, "Pawn", "get_CurrentEffectiveVerb") >= 0
                && CallIndex(auto, "AttackTargetFinder", "BestShootTargetFromCurrentPosition")
                    > CallIndex(auto, "Pawn", "get_CurrentEffectiveVerb")
                && CallIndex(auto, "Pawn", "TryStartAttack")
                    > CallIndex(auto, "AttackTargetFinder", "BestShootTargetFromCurrentPosition"));
            MethodDefinition currentEffective = FindType(module, "Verse.Pawn").Methods
                .FirstOrDefault(m => m.Name == "get_CurrentEffectiveVerb" && m.HasBody);
            int currentTryVerb = CallIndex(currentEffective, "Pawn", "TryGetAttackVerb");
            Check("vanilla CurrentEffectiveVerb passes null target to TryGetAttackVerb (R2 probe entry)",
                currentTryVerb >= 0
                && currentEffective.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldnull && i.Offset < currentEffective.Body.Instructions[currentTryVerb].Offset));
            MethodDefinition bestShoot = FindMethod(FindType(module, "Verse.AI.AttackTargetFinder"), "BestShootTargetFromCurrentPosition");
            int bestShootVerb = CallIndex(bestShoot, "IAttackTargetSearcher", "get_CurrentEffectiveVerb");
            int bestShootFind = CallIndex(bestShoot, "AttackTargetFinder", "BestAttackTarget");
            Check("vanilla BestShootTarget reads CurrentEffectiveVerb and passes its EffectiveRange into BestAttackTarget",
                bestShootVerb >= 0 && bestShootFind > bestShootVerb
                && UsesCall(bestShoot, "Verb", "get_EffectiveRange"));
            MethodDefinition bestAttack = FindMethod(FindType(module, "Verse.AI.AttackTargetFinder"), "BestAttackTarget");
            Check("vanilla BestAttackTarget also reads searcher.CurrentEffectiveVerb and its EffectiveRange",
                UsesCall(bestAttack, "IAttackTargetSearcher", "get_CurrentEffectiveVerb")
                && UsesCall(bestAttack, "Verb", "get_EffectiveRange"));
            MethodDefinition tryStart = FindMethod(FindType(module, "Verse.Pawn"), "TryStartAttack");
            Check("vanilla TryStartAttack returns early on FullBodyBusy then starts the chosen Verb",
                CallIndex(tryStart, "Pawn_StanceTracker", "get_FullBodyBusy") >= 0
                && CallIndex(tryStart, "Verb", "TryStartCastOn") > CallIndex(tryStart, "Pawn_StanceTracker", "get_FullBodyBusy")
                && tryStart.Body.Instructions.Any(i => i.OpCode == OpCodes.Ret
                    && i.Offset < tryStart.Body.Instructions[CallIndex(tryStart, "Verb", "TryStartCastOn")].Offset));
            MethodDefinition cast = FindType(module, "Verse.Verb").Methods
                .FirstOrDefault(m => m.Name == "TryStartCastOn" && UsesNewobj(m, "Stance_Warmup"));
            Check("vanilla Verb.TryStartCastOn constructs Stance_Warmup and sets it on the stance tracker",
                cast != null && UsesNewobj(cast, "Stance_Warmup")
                && UsesCall(cast, "Pawn_StanceTracker", "SetStance"));
            MethodDefinition warmupTick = FindMethod(FindType(module, "Verse.Stance_Warmup"), "StanceTick");
            int cancelCall = CallIndex(warmupTick, "Verb", "CanHitTargetFrom");
            int mobile = FirstNewobjIndexAfter(warmupTick, "Stance_Mobile", cancelCall);
            Check("vanilla Stance_Warmup ticks CanHitTargetFrom every tick and cancels to Stance_Mobile on false",
                cancelCall >= 0 && mobile > cancelCall && UsesCall(warmupTick, "Stance_Busy", "StanceTick"));
            MethodDefinition warmExpire = FindMethod(FindType(module, "Verse.Stance_Warmup"), "Expire");
            MethodDefinition warmComplete = FindMethod(FindType(module, "Verse.Verb"), "WarmupComplete");
            MethodDefinition nextBurst = FindMethod(FindType(module, "Verse.Verb"), "TryCastNextBurstShot");
            Check("vanilla warm-up expiry -> WarmupComplete -> TryCastNextBurstShot -> TryCastShot",
                UsesCall(warmExpire, "Verb", "WarmupComplete")
                && UsesCall(warmComplete, "Verb", "TryCastNextBurstShot")
                && UsesCall(nextBurst, "Verb", "TryCastShot"));

            MethodDefinition chargedUse = FindMethod(FindType(module, "RimWorld.CompApparelVerbOwner_Charged"), "UsedOnce");
            Check("vanilla one-charge UsedOnce decrements then destroys the original parent when destroyOnEmpty",
                chargedUse != null && UsesCall(chargedUse, "Thing", "Destroy")
                && chargedUse.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == "destroyOnEmpty"));
            MethodDefinition dropAll = FindType(module, "RimWorld.Pawn_ApparelTracker").Methods
                .FirstOrDefault(m => m.Name == "DropAll" && m.HasBody);
            Check("vanilla Strip's DropAll moves/drops existing worn Apparel, it does not manufacture a replacement lance",
                dropAll != null && UsesCall(dropAll, "Pawn_ApparelTracker", "TryDrop")
                && !UsesCall(dropAll, "ThingMaker", "MakeThing"));
            MethodDefinition wear = FindMethod(FindType(module, "RimWorld.Pawn_ApparelTracker"), "Wear");
            MethodDefinition canWear = FindMethod(FindType(module, "RimWorld.Pawn_ApparelTracker"), "CanWearWithoutDroppingAnything");
            Check("vanilla Wear can remove/drop incompatible apparel; our final-participant injection preflights compatibility first",
                UsesCall(wear, "ApparelUtility", "CanWearTogether")
                && UsesCall(wear, "Pawn_ApparelTracker", "TryDrop")
                && UsesCall(canWear, "ApparelUtility", "CanWearTogether")
                && canWear.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == "wornApparel"));

            MethodDefinition enemyRaid = FindMethod(FindType(module, "RimWorld.IncidentWorker_RaidEnemy"), "TryExecuteWorker");
            MethodDefinition raid = FindMethod(FindType(module, "RimWorld.IncidentWorker_Raid"), "TryExecuteWorker");
            MethodDefinition raidInfo = FindMethod(FindType(module, "RimWorld.IncidentWorker_Raid"), "TryGenerateRaidInfo");
            Check("enemy raid override delegates to base raid TryExecuteWorker, which calls TryGenerateRaidInfo",
                UsesCall(enemyRaid, "IncidentWorker_Raid", "TryExecuteWorker")
                && UsesCall(raid, "IncidentWorker_Raid", "TryGenerateRaidInfo"));
            Check("vanilla raid generation resolves/adjusts points then generates groups or strategy threats inside same call",
                UsesCall(raidInfo, "PawnGroupMakerUtility", "GeneratePawns")
                && UsesCall(raidInfo, "RaidStrategyWorker", "SpawnThreats")
                && UsesCall(raidInfo, "IncidentWorker_Raid", "AdjustedRaidPoints")
                && CallIndex(raidInfo, "IncidentWorker_Raid", "AdjustedRaidPoints")
                    < CallIndex(raidInfo, "RaidStrategyWorker", "SpawnThreats")
                && CallIndex(raidInfo, "IncidentWorker_Raid", "AdjustedRaidPoints")
                    < CallIndex(raidInfo, "PawnGroupMakerUtility", "GeneratePawns"));
            List<TypeDefinition> strategyTypes = module.Types
                .Where(t => InheritsFrom(t, "RimWorld.RaidStrategyWorker", module)).ToList();
            List<MethodDefinition> earlyPawnThreatGenerators = strategyTypes
                .SelectMany(t => t.Methods)
                .Where(m => m.Name == "TryGenerateThreats" && m.HasBody
                    && (UsesCall(m, "PawnGroupMakerUtility", "GeneratePawns")
                        || UsesCall(m, "PawnGenerator", "GeneratePawn")))
                .ToList();
            MethodDefinition onlyEarlyThreatOverride = FindType(module, "RimWorld.RaidStrategyWorker_SiegeMechanoid")
                ?.Methods.FirstOrDefault(m => m.Name == "TryGenerateThreats" && m.HasBody);
            Check("only SiegeMechanoid prepares a pre-adjust points mech sketch (no Pawns); no strategy generates raid Pawns before adjusted points",
                strategyTypes.Count >= 8 && earlyPawnThreatGenerators.Count == 0
                && onlyEarlyThreatOverride != null
                && UsesCall(onlyEarlyThreatOverride, "MechClusterGenerator", "GenerateClusterSketch"));
        }
    }

    private static TypeDefinition FindType(ModuleDefinition module, string fullName)
    {
        TypeDefinition type = module.GetType(fullName);
        if (type == null)
        {
            Console.WriteLine("[INFO] missing type " + fullName);
        }
        return type;
    }

    private static MethodDefinition FindMethod(TypeDefinition type, string name)
    {
        if (type == null) return null;
        return type.Methods.FirstOrDefault(m => m.Name == name && m.HasBody);
    }

    private static bool HasMethod(TypeDefinition type, string name, int parameterCount)
    {
        return type != null && type.Methods.Any(m => m.Name == name && m.Parameters.Count == parameterCount);
    }

    private static bool HasAttribute(ICustomAttributeProvider provider, string shortOrFullName)
    {
        return provider != null && provider.HasCustomAttributes
            && provider.CustomAttributes.Any(a => a.AttributeType.Name == shortOrFullName
                || a.AttributeType.FullName == shortOrFullName);
    }

    private static bool HarmonyTargets(ICustomAttributeProvider provider, string targetType, string targetMethod)
    {
        if (provider == null || !provider.HasCustomAttributes) return false;
        foreach (CustomAttribute attr in provider.CustomAttributes)
        {
            if (attr.AttributeType.Name != "HarmonyPatch" || attr.ConstructorArguments.Count < 2) continue;
            TypeReference typeArg = attr.ConstructorArguments[0].Value as TypeReference;
            string methodArg = attr.ConstructorArguments[1].Value as string;
            if (typeArg != null && typeArg.FullName == targetType && methodArg == targetMethod)
            {
                return true;
            }
        }

        return false;
    }

    private static bool InheritsFrom(TypeDefinition type, string baseFullName, ModuleDefinition module)
    {
        TypeReference current = type.BaseType;
        while (current != null)
        {
            if (current.FullName == baseFullName) return true;
            // Stay inside this module: Resolve() would try to load unrelated
            // Assembly-CSharp dependencies (for example NAudio) at test time.
            TypeDefinition resolved = current as TypeDefinition ?? module.GetType(current.FullName);
            current = resolved != null ? resolved.BaseType : null;
        }

        return false;
    }

    private static int CallIndex(MethodDefinition method, string declaringTypeSuffix, string name)
    {
        if (method == null || !method.HasBody) return -1;
        for (int i = 0; i < method.Body.Instructions.Count; i++)
        {
            Instruction ins = method.Body.Instructions[i];
            if (!(ins.OpCode == OpCodes.Call || ins.OpCode == OpCodes.Callvirt || ins.OpCode == OpCodes.Newobj))
            {
                continue;
            }

            MethodReference mr = ins.Operand as MethodReference;
            if (mr != null && mr.Name == name
                && DeclaringTypeMatches(mr.DeclaringType.FullName, declaringTypeSuffix))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool UsesCall(MethodDefinition method, string declaringTypeSuffix, string name)
    {
        return CallIndex(method, declaringTypeSuffix, name) >= 0;
    }

    private static int CountCalls(TypeDefinition type, string declaringTypeSuffix, string name)
    {
        int count = 0;
        if (type == null) return 0;
        foreach (MethodDefinition method in type.Methods)
        {
            if (!method.HasBody) continue;
            foreach (Instruction ins in method.Body.Instructions)
            {
                if (!(ins.OpCode == OpCodes.Call || ins.OpCode == OpCodes.Callvirt || ins.OpCode == OpCodes.Newobj))
                {
                    continue;
                }

                MethodReference mr = ins.Operand as MethodReference;
                if (mr != null && mr.Name == name
                    && DeclaringTypeMatches(mr.DeclaringType.FullName, declaringTypeSuffix))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static int FirstRetIndex(MethodDefinition method)
    {
        if (method == null || !method.HasBody) return -1;
        for (int i = 0; i < method.Body.Instructions.Count; i++)
        {
            if (method.Body.Instructions[i].OpCode == OpCodes.Ret) return i;
        }

        return -1;
    }

    private static bool UsesNewobj(MethodDefinition method, string typeSuffix)
    {
        return FirstNewobjIndex(method, typeSuffix) >= 0;
    }

    private static int FirstNewobjIndex(MethodDefinition method, string typeSuffix)
    {
        return FirstNewobjIndexAfter(method, typeSuffix, -1);
    }

    private static int FirstNewobjIndexAfter(MethodDefinition method, string typeSuffix, int instructionIndex)
    {
        if (method == null || !method.HasBody) return -1;
        for (int i = instructionIndex + 1; i < method.Body.Instructions.Count; i++)
        {
            Instruction ins = method.Body.Instructions[i];
            if (ins.OpCode != OpCodes.Newobj) continue;
            MethodReference mr = ins.Operand as MethodReference;
            if (mr != null && (mr.DeclaringType.FullName == typeSuffix
                || mr.DeclaringType.FullName.EndsWith("." + typeSuffix, StringComparison.Ordinal)))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool DeclaringTypeMatches(string actual, string suffix)
    {
        return actual == suffix
            || actual.EndsWith("." + suffix, StringComparison.Ordinal)
            || actual.EndsWith("/" + suffix, StringComparison.Ordinal);
    }
}
