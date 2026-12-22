using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MindExpansion.ASFR;

// Offline M3.4 #36-1 checks. Never launches RimWorld or touches DefDatabase.
// Exercises the exact pure policy called by runtime eligibility, catalyst commit,
// dose conservation, XML/language pairing and the 61-row supplied animal table.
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
            Console.WriteLine("[PASS] " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail));
        }
        else
        {
            failed++;
            failures.Add(name);
            Console.WriteLine("[FAIL] " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail));
        }
    }

    private static string FindRepoRoot()
    {
        for (DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "MaterialDefs", "Asfr_Materials.xml")))
            {
                return dir.FullName;
            }
        }

        for (DirectoryInfo dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "MaterialDefs", "Asfr_Materials.xml")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    private static List<string> ParseCsvLine(string line)
    {
        List<string> fields = new List<string>();
        System.Text.StringBuilder current = new System.Text.StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == ',' && !inQuotes)
            {
                fields.Add(current.ToString());
                current.Length = 0;
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return fields;
    }

    private static List<Dictionary<string, string>> ReadCsv(string path)
    {
        string[] lines = File.ReadAllLines(path);
        List<string> headers = ParseCsvLine(lines[0]);
        List<Dictionary<string, string>> result = new List<Dictionary<string, string>>();
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                continue;
            }

            List<string> values = ParseCsvLine(lines[i]);
            Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int c = 0; c < headers.Count; c++)
            {
                row[headers[c]] = c < values.Count ? values[c] : string.Empty;
            }

            result.Add(row);
        }

        return result;
    }

    private static AsfrAnimalCandidate ValidCandidate(string defName)
    {
        return new AsfrAnimalCandidate
        {
            defName = defName,
            isAnimal = true,
            isInsect = false,
            isMutant = false,
            isHumanlikeOrToolUser = false,
            hasFactionOrOwner = false,
            hasQuestProtection = false,
            isSpawnedOnMap = true,
            hasHealth = true,
            isDead = false,
            ageDataReady = true,
            adultAge = true,
            adultLifeStage = true,
            specialDeath = false,
            bodySize = 1f
        };
    }

    private static AsfrAnimalCatalystAttemptState CopyAttemptState(AsfrAnimalCatalystAttemptState source)
    {
        return new AsfrAnimalCatalystAttemptState
        {
            jobLoadId = source.jobLoadId,
            animalId = source.animalId,
            workerId = source.workerId,
            workStartedTick = source.workStartedTick,
            lastWorkTick = source.lastWorkTick,
            counterattackObserved = source.counterattackObserved,
            counterattackStartedNew = source.counterattackStartedNew,
            counterattackStartedTick = source.counterattackStartedTick,
            interrupted = source.interrupted,
            interruptedTick = source.interruptedTick,
            commitStarted = source.commitStarted,
            applied = source.applied,
            appliedTick = source.appliedTick,
            doseBefore = source.doseBefore,
            doseAfter = source.doseAfter,
            doseConserved = source.doseConserved
        };
    }

    private static SortedSet<string> Placeholders(string text)
    {
        SortedSet<string> result = new SortedSet<string>(StringComparer.Ordinal);
        if (text == null)
        {
            return result;
        }

        foreach (Match match in Regex.Matches(text, "\\{[0-9]+\\}"))
        {
            result.Add(match.Value);
        }

        return result;
    }

    private static Dictionary<string, string> ReadKeyedXml(string path, out int duplicates)
    {
        XDocument doc = XDocument.Load(path);
        Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
        duplicates = 0;
        foreach (XElement element in doc.Root.Elements())
        {
            string key = element.Name.LocalName;
            if (result.ContainsKey(key))
            {
                duplicates++;
            }

            result[key] = element.Value;
        }

        return result;
    }

    private static string ChildValue(XElement element, string childName)
    {
        XElement child = element.Element(childName);
        return child != null ? child.Value.Trim() : string.Empty;
    }

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string repo = null;
        string csv = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--repo" && i + 1 < args.Length)
            {
                repo = args[++i];
            }
            else if (args[i] == "--csv" && i + 1 < args.Length)
            {
                csv = args[++i];
            }
        }

        if (string.IsNullOrEmpty(repo))
        {
            repo = FindRepoRoot();
        }

        Check("repo root found", repo != null && Directory.Exists(repo), repo ?? "null");
        if (repo == null)
        {
            return Finish();
        }

        if (string.IsNullOrEmpty(csv))
        {
            csv = Path.Combine(repo, "Tests", "AnimalLogicCheck", "Cases", "36-Animals.csv");
        }

        Check("36 animal table found", File.Exists(csv), csv);
        if (!File.Exists(csv))
        {
            return Finish();
        }

        string[] openSpecies = AsfrAnimalPolicy.OpenSpecies;
        Check("open species list contains 56 unique vanilla ordinary defNames (V2 Track D)",
            openSpecies.Length == 56 && openSpecies.Distinct(StringComparer.Ordinal).Count() == 56,
            string.Join(",", openSpecies));
        Check("priority ordinary species are opened",
            new[] { "Hare", "Megasloth", "Elephant", "Muffalo", "Wolf_Timber", "Cobra" }
                .All(AsfrAnimalPolicy.IsOpenSpecies));
        Check("Rat and Thrumbo remain opened",
            AsfrAnimalPolicy.IsOpenSpecies("Rat") && AsfrAnimalPolicy.IsOpenSpecies("Thrumbo"));
        Check("ordinary vanilla domestic species are opened (V2 Track D)",
            AsfrAnimalPolicy.IsOpenSpecies("Chicken") && AsfrAnimalPolicy.IsOpenSpecies("Cat")
            && AsfrAnimalPolicy.IsOpenSpecies("Cow") && AsfrAnimalPolicy.IsOpenSpecies("Husky"));
        Check("special-death and insect species stay closed",
            !AsfrAnimalPolicy.IsOpenSpecies("Boomrat") && !AsfrAnimalPolicy.IsOpenSpecies("Boomalope")
            && !AsfrAnimalPolicy.IsOpenSpecies("Megaspider"));
        Check("unlisted third-party or DLC defNames stay closed",
            !AsfrAnimalPolicy.IsOpenSpecies("Hare_SomeMod") && !AsfrAnimalPolicy.IsOpenSpecies("DLC_Animal"));
        Check("generic species policy rejects Megaspider", !AsfrAnimalPolicy.IsOpenSpecies("Megaspider"));

        List<Dictionary<string, string>> rows = ReadCsv(csv);
        Check("supplied animal table has 61 rows", rows.Count == 61, "rows=" + rows.Count);

        string wildnessPath = Path.Combine(repo, "Tests", "AnimalLogicCheck", "Cases", "36-Vanilla-Wildness.csv");
        Check("vanilla wildness reference table exists", File.Exists(wildnessPath), wildnessPath);
        List<Dictionary<string, string>> wildnessRows = File.Exists(wildnessPath)
            ? ReadCsv(wildnessPath)
            : new List<Dictionary<string, string>>();
        Dictionary<string, float> wildnessByDef = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (Dictionary<string, string> wr in wildnessRows)
        {
            float value;
            if (wildnessByDef.ContainsKey(wr["DefName"])
                || !float.TryParse(wr["Wildness"], NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                wildnessByDef[wr["DefName"]] = float.NaN;
            }
            else
            {
                wildnessByDef[wr["DefName"]] = value;
            }
        }

        Check("vanilla wildness reference covers all 61 supplied rows",
            wildnessRows.Count == 61 && rows.All(r => wildnessByDef.ContainsKey(r["DefName"])),
            "wildness=" + wildnessRows.Count);
        Check("vanilla wildness reference has 11 domestic-only (Wildness 0) candidates",
            rows.Count(r => wildnessByDef.ContainsKey(r["DefName"]) && wildnessByDef[r["DefName"]] == 0f) == 11);

        int regularRows = 0;
        int ordinaryRows = 0;
        int insectRows = 0;
        int specialDeathRows = 0;
        int domesticOnlyRows = 0;
        int openRows = 0;
        int badCsvRows = 0;
        foreach (Dictionary<string, string> row in rows)
        {
            string defName = row["DefName"];
            string group = row["研究分组"];
            string deathAction = row["死亡动作"];
            bool isInsect = group.Contains("虫族");
            bool specialDeath = !string.IsNullOrEmpty(deathAction);
            float wildness = wildnessByDef.ContainsKey(defName) ? wildnessByDef[defName] : float.NaN;
            bool domesticOnly = !AsfrAnimalPolicy.IsWildnessEligible(wildness);
            float bodySize = float.Parse(row["基础体型"], CultureInfo.InvariantCulture);
            float combatPower = float.Parse(row["同名PawnKind战力"], CultureInfo.InvariantCulture);
            float manhunterChance = float.Parse(row["受伤激怒基础值"].TrimEnd('%'), CultureInfo.InvariantCulture) / 100f;
            if (isInsect)
            {
                insectRows++;
            }
            else
            {
                regularRows++;
            }

            if (specialDeath)
            {
                specialDeathRows++;
            }

            if (domesticOnly)
            {
                domesticOnlyRows++;
            }

            if (!isInsect && !specialDeath)
            {
                ordinaryRows++;
            }

            AsfrAnimalCandidate candidate = ValidCandidate(defName);
            candidate.isInsect = isInsect;
            candidate.specialDeath = specialDeath;
            candidate.nonWildSpecies = domesticOnly;
            candidate.bodySize = bodySize;
            AsfrAnimalRejection result = AsfrAnimalPolicy.Evaluate(candidate);
            bool shouldOpen = !isInsect && !specialDeath;
            AsfrAnimalRejection expectedReject = shouldOpen
                ? AsfrAnimalRejection.None
                : (isInsect
                    ? AsfrAnimalRejection.Insect
                    : AsfrAnimalRejection.SpeciesNotOpen);
            if (shouldOpen)
            {
                openRows++;
            }

            if (result != expectedReject || AsfrAnimalPolicy.IsOpenSpecies(defName) != shouldOpen)
            {
                badCsvRows++;
                Console.WriteLine("  unexpected policy result " + defName + ": " + result
                    + " expected=" + expectedReject + " open=" + AsfrAnimalPolicy.IsOpenSpecies(defName));
            }

            bool risk = AsfrAnimalPolicy.IsHighRisk(combatPower, manhunterChance);
            bool expectedRisk = combatPower >= AsfrAnimalPolicy.HighRiskCombatPower
                || manhunterChance >= AsfrAnimalPolicy.HighRiskManhunterChance;
            Check("CSV risk " + defName, risk == expectedRisk,
                "combat=" + combatPower.ToString(CultureInfo.InvariantCulture)
                + " manhunter=" + manhunterChance.ToString(CultureInfo.InvariantCulture)
                + " high=" + risk);
        }

        Check("CSV audit: 61 rows, 56 ordinary candidates opened and classified (V2 Track D)",
            rows.Count == 61 && openRows == 56 && badCsvRows == 0,
            "open=" + openRows + " bad=" + badCsvRows);
        Check("CSV composition: 56 ordinary candidates, 3 insects, 2 special deaths",
            ordinaryRows == 56 && regularRows == 58 && insectRows == 3 && specialDeathRows == 2,
            "ordinary=" + ordinaryRows + " nonInsect=" + regularRows
            + " insects=" + insectRows + " specialDeaths=" + specialDeathRows);
        Check("CSV exclusion: only insects and special-death animals stay closed (V2 Track D)",
            domesticOnlyRows == 11 && rows.Where(r => !AsfrAnimalPolicy.IsOpenSpecies(r["DefName"]))
                .All(r => r["研究分组"].Contains("虫族") || !string.IsNullOrEmpty(r["死亡动作"])));
        Check("OpenSpecies equals the 56 ordinary CSV rows (V2 Track D)",
            new HashSet<string>(openSpecies, StringComparer.Ordinal).SetEquals(
                rows.Where(r => !r["研究分组"].Contains("虫族") && string.IsNullOrEmpty(r["死亡动作"])).Select(r => r["DefName"])));
        Check("Rat and Thrumbo are the low/high counterattack-risk samples",
            !AsfrAnimalPolicy.IsHighRisk(30f, 0f) && AsfrAnimalPolicy.IsHighRisk(500f, 1f));

        AsfrAnimalCandidate probe;
        probe = ValidCandidate("Rat");
        Check("Rat adult wild ordinary animal accepted", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.None);
        probe = ValidCandidate("Thrumbo");
        Check("Thrumbo adult wild ordinary animal accepted", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.None);
        probe = ValidCandidate("Hare");
        Check("Hare adult wild candidate accepted", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.None);
        probe = ValidCandidate("Chicken");
        Check("ordinary domestic species accepted (V2 Track D)", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.None);
        probe = ValidCandidate("Rat");
        probe.nonWildSpecies = true;
        Check("non-wild species attribute accepted for open species (V2 Track D)",
            AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.None);
        probe = ValidCandidate("Boomrat");
        Check("special-death species remains outside the open policy",
            AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.SpeciesNotOpen);
        Check("wildness attribute gate: positive finite only",
            AsfrAnimalPolicy.IsWildnessEligible(0.01f)
            && !AsfrAnimalPolicy.IsWildnessEligible(0f)
            && !AsfrAnimalPolicy.IsWildnessEligible(-0.5f)
            && !AsfrAnimalPolicy.IsWildnessEligible(float.NaN)
            && !AsfrAnimalPolicy.IsWildnessEligible(float.PositiveInfinity));
        Check("subjective participant predicate allows only non-animal humanlikes",
            AsfrAnimalPolicy.IsSubjectiveParticipant(true, false)
            && !AsfrAnimalPolicy.IsSubjectiveParticipant(true, true)
            && !AsfrAnimalPolicy.IsSubjectiveParticipant(false, false)
            && !AsfrAnimalPolicy.IsSubjectiveParticipant(false, true));
        probe = ValidCandidate("Rat");
        probe.isInsect = true;
        Check("insect rejected even with open name", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.Insect);
        probe = ValidCandidate("Rat");
        probe.adultAge = false;
        Check("juvenile age accepted (V2 Track D)", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.None);
        probe = ValidCandidate("Rat");
        probe.adultLifeStage = false;
        Check("juvenile life stage accepted (V2 Track D)", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.None);
        probe = ValidCandidate("Rat");
        probe.ageDataReady = false;
        Check("unknown age rejected", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.AgeUnknown);
        probe = ValidCandidate("Rat");
        probe.isDead = true;
        Check("dead animal rejected", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.Dead);
        probe = ValidCandidate("Rat");
        probe.hasHealth = false;
        Check("missing health rejected", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.MissingHealth);
        probe = ValidCandidate("Rat");
        probe.isSpawnedOnMap = false;
        Check("off-map statue/pawn rejected", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.NotSpawned);
        probe = ValidCandidate("Rat");
        probe.hasFactionOrOwner = true;
        Check("tamed or owned animal accepted (V2 Track D)", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.None);
        probe = ValidCandidate("Rat");
        probe.hasQuestProtection = true;
        Check("quest-protected animal accepted (V2 Track D)", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.None);
        probe = ValidCandidate("Rat");
        probe.specialDeath = true;
        Check("special death worker rejected", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.SpecialDeath);
        probe = ValidCandidate("Rat");
        probe.isMutant = true;
        Check("mutant rejected", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.Mutant);
        probe = ValidCandidate("Rat");
        probe.isAnimal = false;
        Check("non-animal rejected", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.NotAnimal);
        probe = ValidCandidate("Rat");
        probe.isAnimal = false;
        probe.isHumanlikeOrToolUser = true;
        Check("humanlike/tool user never enters animal policy", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.NotAnimal);
        probe = new AsfrAnimalCandidate();
        Check("null/empty candidate rejected", AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.NullTarget);

        float[] invalidSizes = { 0f, -0.2f, float.NaN, float.PositiveInfinity, float.NegativeInfinity };
        for (int i = 0; i < invalidSizes.Length; i++)
        {
            probe = ValidCandidate("Rat");
            probe.bodySize = invalidSizes[i];
            Check("invalid body size rejected #" + i,
                AsfrAnimalPolicy.Evaluate(probe) == AsfrAnimalRejection.InvalidBodySize,
                invalidSizes[i].ToString(CultureInfo.InvariantCulture));
        }

        Check("small real body size valid", AsfrAnimalPolicy.IsValidBodySize(0.2f));
        Check("giant real body size valid", AsfrAnimalPolicy.IsValidBodySize(4.0f));

        Check("risk low below both thresholds", !AsfrAnimalPolicy.IsHighRisk(199.999f, 0.499f));
        Check("risk combat boundary 200", AsfrAnimalPolicy.IsHighRisk(200f, 0f));
        Check("risk manhunter boundary 0.50", AsfrAnimalPolicy.IsHighRisk(0f, 0.5f));
        Check("risk NaN is fail-closed", !AsfrAnimalPolicy.IsHighRisk(float.NaN, 1f));

        // 36-2A pure attempt state: first work tick, one targeted attempt, real hit interrupt,
        // last-tick race, re-approach/reload idempotence and one-vial conservation.
        AsfrAnimalCatalystCommitAbort abort;
        AsfrAnimalCatalystAttemptState blank = new AsfrAnimalCatalystAttemptState();
        Check("A blank/old attempt state fails closed",
            !blank.IsBound && blank.GetPreCommitAbort() == AsfrAnimalCatalystCommitAbort.WorkNotStarted
            && !blank.TryBeginCommit(0, out abort) && abort == AsfrAnimalCatalystCommitAbort.WorkNotStarted
            && !blank.RecordWorkTick(0) && !blank.RecordValidImpact(1, 2, 0) && !blank.RecordApplied(0, 1, 0));

        AsfrAnimalCatalystAttemptState asleep = new AsfrAnimalCatalystAttemptState();
        Check("A attempt binds exact job/animal/worker identities",
            asleep.Bind(101, 11, 22) && asleep.Matches(101, 11, 22) && !asleep.Bind(102, 11, 22)
            && !asleep.Bind(101, 12, 22) && !asleep.Bind(101, 11, 23));
        Check("A first effective work tick opens the window and later work only advances lastTick",
            asleep.RecordWorkTick(100) && asleep.workStartedTick == 100 && asleep.lastWorkTick == 100
            && asleep.CanAttemptCounterattack && asleep.RecordWorkTick(101)
            && asleep.workStartedTick == 100 && asleep.lastWorkTick == 101);
        Check("A asleep/anesthetized/downed unavailable result consumes no attempt",
            !asleep.RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome.Unavailable, 102)
            && asleep.CanAttemptCounterattack && !asleep.counterattackObserved);
        Check("A wake on a later work tick records exactly one new targeted attempt",
            asleep.RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome.StartedNew, 105)
            && asleep.counterattackObserved && asleep.counterattackStartedNew
            && asleep.counterattackStartedTick == 105 && !asleep.CanAttemptCounterattack);
        Check("A second attack attempt for the same job is rejected",
            !asleep.RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome.StartedNew, 106)
            && asleep.counterattackStartedTick == 105);
        Check("A third-party impact is not this animal's counterattack",
            !asleep.RecordValidImpact(99, 22, 107) && !asleep.RecordValidImpact(11, 99, 107)
            && !asleep.interrupted);
        Check("A actual animal->worker impact locks this attempt immediately",
            asleep.RecordValidImpact(11, 22, 108) && asleep.interrupted && asleep.interruptedTick == 108);
        Check("A repeated impact callback is idempotent",
            !asleep.RecordValidImpact(11, 22, 109) && asleep.interruptedTick == 108);
        Check("A locked interruption blocks commit and preserves the dose",
            !asleep.TryBeginCommit(120, out abort)
            && abort == AsfrAnimalCatalystCommitAbort.RetaliationImpact
            && !asleep.commitStarted && !asleep.applied
            && AsfrAnimalPolicy.VialCountAfterCommit(
                5,
                AsfrAnimalPolicy.DecideCatalystCommit(true, true, true, true, true, 5))
                == AsfrAnimalPolicy.VialCountAfterCommit(5, AsfrAnimalCatalystCommitDecision.ConsumeOne)
            && AsfrAnimalPolicy.VialCountAfterCommit(5, AsfrAnimalCatalystCommitDecision.PreserveDose) == 5
            && !asleep.RecordApplied(120, 5, 4) && !asleep.applied);
        AsfrAnimalCatalystAttemptState interruptedReload = CopyAttemptState(asleep);
        Check("A reload after impact remains interrupted and still cannot commit/apply",
            interruptedReload.interrupted && interruptedReload.Matches(101, 11, 22)
            && !interruptedReload.TryBeginCommit(121, out abort)
            && abort == AsfrAnimalCatalystCommitAbort.RetaliationImpact
            && !interruptedReload.RecordApplied(121, 5, 5));

        AsfrAnimalCatalystAttemptState exact = new AsfrAnimalCatalystAttemptState();
        exact.Bind(201, 12, 23);
        exact.RecordWorkTick(1000);
        exact.RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome.StartedNew, 1001);
        exact.RecordWorkTick(1002);
        Check("A attack has a real work window before settlement",
            exact.GetPreCommitAbort() == AsfrAnimalCatalystCommitAbort.None
            && exact.lastWorkTick == 1002 && exact.counterattackStartedTick == 1001);
        Check("A finalization gate starts commit exactly once",
            exact.TryBeginCommit(1120, out abort) && abort == AsfrAnimalCatalystCommitAbort.None
            && exact.commitStarted && !exact.TryBeginCommit(1120, out abort)
            && abort == AsfrAnimalCatalystCommitAbort.AlreadyFinalized);
        int exactAfter = AsfrAnimalPolicy.VialCountAfterCommit(
            3,
            AsfrAnimalPolicy.DecideCatalystCommit(true, true, true, true, true, 3));
        Check("A success consumes exactly one vial and records it once",
            exactAfter == 2 && exact.RecordApplied(1120, 3, exactAfter)
            && exact.applied && exact.appliedTick == 1120 && exact.doseConserved
            && exact.doseBefore == 3 && exact.doseAfter == 2);
        Check("A replay after Apply cannot deduct or apply again",
            !exact.RecordApplied(1121, 3, 1) && exact.doseAfter == 2
            && !exact.RecordValidImpact(12, 23, 1121) && exact.applied);
        Check("A impact arriving after commit start is ignored",
            !exact.RecordValidImpact(12, 23, 1120) && !exact.interrupted);

        AsfrAnimalCatalystAttemptState lastTick = new AsfrAnimalCatalystAttemptState();
        lastTick.Bind(301, 13, 24);
        lastTick.RecordWorkTick(190);
        lastTick.RecordWorkTick(199);
        lastTick.RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome.StartedNew, 199);
        Check("A first successful attack on the final work tick aborts this dose",
            lastTick.GetPreCommitAbort() == AsfrAnimalCatalystCommitAbort.NoCounterattackWindow
            && !lastTick.TryBeginCommit(199, out abort)
            && abort == AsfrAnimalCatalystCommitAbort.NoCounterattackWindow
            && !lastTick.commitStarted && !lastTick.RecordApplied(199, 4, 3));

        AsfrAnimalCatalystAttemptState lateSettlement = new AsfrAnimalCatalystAttemptState();
        lateSettlement.Bind(302, 14, 25);
        lateSettlement.RecordWorkTick(300);
        lateSettlement.RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome.StartedNew, 301);
        Check("A settle-tick-only first attack is also aborted without a same-tick Apply",
            lateSettlement.GetPreCommitAbort() == AsfrAnimalCatalystCommitAbort.NoCounterattackWindow
            && !lateSettlement.TryBeginCommit(301, out abort)
            && !lateSettlement.commitStarted);

        AsfrAnimalCatalystAttemptState already = new AsfrAnimalCatalystAttemptState();
        already.Bind(303, 15, 26);
        already.RecordWorkTick(400);
        Check("A pre-existing same-target vanilla attack is observed without creating a new job",
            already.RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome.AlreadyAttacking, 400)
            && already.counterattackObserved && !already.counterattackStartedNew);
        already.RecordWorkTick(401);
        Check("A pre-existing attack already had its window and does not get a duplicate launch",
            already.GetPreCommitAbort() == AsfrAnimalCatalystCommitAbort.None
            && !already.CanAttemptCounterattack && already.TryBeginCommit(401, out abort));

        AsfrAnimalCatalystAttemptState reapproach = new AsfrAnimalCatalystAttemptState();
        reapproach.Bind(501, 16, 27);
        reapproach.RecordWorkTick(500);
        reapproach.RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome.StartedNew, 501);
        reapproach.RecordWorkTick(502);
        reapproach.RecordWorkTick(503);
        Check("A natural movement re-approach cannot re-roll or restart counterattack",
            !reapproach.CanAttemptCounterattack
            && !reapproach.RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome.StartedNew, 504)
            && reapproach.counterattackStartedTick == 501 && reapproach.workStartedTick == 500);
        AsfrAnimalCatalystAttemptState reapproachReload = CopyAttemptState(reapproach);
        Check("A reload during/after re-approach preserves one-attempt state",
            reapproachReload.Matches(501, 16, 27) && !reapproachReload.CanAttemptCounterattack
            && reapproachReload.counterattackStartedTick == 501
            && !reapproachReload.RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome.StartedNew, 505));
        AsfrAnimalCatalystAttemptState beforeWork = new AsfrAnimalCatalystAttemptState();
        beforeWork.Bind(601, 17, 28);
        Check("A cancellation/damage before the first valid work tick never commits or interrupts work",
            !beforeWork.RecordValidImpact(17, 28, 0)
            && beforeWork.GetPreCommitAbort() == AsfrAnimalCatalystCommitAbort.WorkNotStarted
            && !beforeWork.TryBeginCommit(1, out abort) && !beforeWork.commitStarted);

        MethodInfo notifyMethod = typeof(JobDriver_AdministerAnimalCatalyst).GetMethod(
            "Notify_DamageTaken",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        Check("A JobDriver overrides vanilla JobDriver.Notify_DamageTaken (no global damage patch)",
            notifyMethod != null
            && notifyMethod.GetBaseDefinition().DeclaringType != null
            && notifyMethod.GetBaseDefinition().DeclaringType.FullName == "Verse.AI.JobDriver"
            && notifyMethod.GetParameters().Length == 1
            && notifyMethod.GetParameters()[0].ParameterType.FullName == "Verse.DamageInfo");
        Check("A detailed QA trace exists and is opt-in",
            typeof(AsfrAnimalCatalystTrace).GetProperty("Enabled", BindingFlags.Public | BindingFlags.Static) != null
            && !AsfrAnimalCatalystTrace.Enabled);
        string rulesSource = File.ReadAllText(Path.Combine(
            repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", "Animals", "AsfrAnimalRules.cs"));
        int settleStart = rulesSource.IndexOf("public static bool TryAdministerCatalyst(", StringComparison.Ordinal);
        int counterattackStart = rulesSource.IndexOf("internal static class AsfrAnimalCounterattack", StringComparison.Ordinal);
        string settlementBody = settleStart >= 0 && counterattackStart > settleStart
            ? rulesSource.Substring(settleStart, counterattackStart - settleStart)
            : string.Empty;
        Check("A settlement contains no post-Apply counterattack launch",
            settleStart >= 0 && counterattackStart > settleStart
            && !settlementBody.Contains("AsfrAnimalCounterattack.TryStart", StringComparison.Ordinal));
        string animalPatchesSource = File.ReadAllText(Path.Combine(
            repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", "Patches", "AsfrAnimalPatches.cs"));
        Check("A animal patches add no global damage surveillance",
            !animalPatchesSource.Contains("Notify_DamageTaken", StringComparison.Ordinal)
            && !animalPatchesSource.Contains("PreApplyDamage", StringComparison.Ordinal)
            && !animalPatchesSource.Contains("PostApplyDamage", StringComparison.Ordinal));

        XDocument items = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Items", "Asfr_Items.xml"));
        List<XElement> itemDefs = items.Root.Elements("ThingDef").ToList();
        int materialFailures = 0;
        string[] materials = AsfrSolidificationRules.MaterialDefNames;
        Check("ten supported catalyst materials", materials.Length == 10, "count=" + materials.Length);
        foreach (string material in materials)
        {
            string expectedVial = AsfrSolidificationRules.GetCatalystVialDefName(material);
            XElement vialDef = itemDefs.FirstOrDefault(d => ChildValue(d, "defName") == expectedVial);
            XElement outcome = vialDef == null
                ? null
                : vialDef.Descendants("li").FirstOrDefault(e =>
                    ((string)e.Attribute("Class") ?? string.Empty).EndsWith("IngestionOutcomeDoer_AsfrCatalyst", StringComparison.Ordinal));
            string declared = outcome != null ? ChildValue(outcome, "materialDefName") : string.Empty;
            string resolved;
            bool ok = vialDef != null
                && outcome != null
                && declared == material
                && AsfrAnimalPolicy.TryResolveCatalystMaterial(expectedVial, true, declared, out resolved)
                && resolved == material;
            Check("vial/material round trip " + material, ok,
                expectedVial + " declared=" + declared);
            if (!ok)
            {
                materialFailures++;
            }
        }

        string outMaterial;
        Check("legacy marble catalyst defName resolves",
            AsfrAnimalPolicy.TryResolveCatalystMaterial("MEASFR_CatalystVial", true, "MEASFR_Marble", out outMaterial)
            && outMaterial == "MEASFR_Marble");
        Check("empty declared material falls back to marble only for marble vial",
            AsfrAnimalPolicy.TryResolveCatalystMaterial("MEASFR_CatalystVial", true, string.Empty, out outMaterial)
            && outMaterial == "MEASFR_Marble");
        Check("empty declared material rejects gold vial",
            !AsfrAnimalPolicy.TryResolveCatalystMaterial("MEASFR_CatalystVial_Gold", true, string.Empty, out outMaterial));
        Check("gold vial with marble outcome rejected",
            !AsfrAnimalPolicy.TryResolveCatalystMaterial("MEASFR_CatalystVial_Gold", true, "MEASFR_Marble", out outMaterial));
        Check("unknown nonempty declared material rejected",
            !AsfrAnimalPolicy.TryResolveCatalystMaterial("MEASFR_CatalystVial_Gold", false, "MEASFR_Unknown", out outMaterial));
        Check("obsidian legacy material not a supported catalyst",
            !AsfrAnimalPolicy.TryResolveCatalystMaterial("MEASFR_CatalystVial_Obsidian", true, "MEASFR_Obsidian", out outMaterial));
        Check("ice legacy material not a supported catalyst",
            !AsfrAnimalPolicy.TryResolveCatalystMaterial("MEASFR_CatalystVial_Ice", true, "MEASFR_Ice", out outMaterial));
        Check("unrelated vial defName rejected",
            !AsfrAnimalPolicy.TryResolveCatalystMaterial("MEASFR_PetrifyingResin", true, "MEASFR_Marble", out outMaterial));

        int truthTableCases = 0;
        int truthTableFailures = 0;
        int[] stackCounts = { -1, 0, 1, 2, 10 };
        for (int mask = 0; mask < 32; mask++)
        {
            for (int s = 0; s < stackCounts.Length; s++)
            {
                bool operatorValid = (mask & 1) != 0;
                bool targetValid = (mask & 2) != 0;
                bool eligibleUnsealed = (mask & 4) != 0;
                bool carrying = (mask & 8) != 0;
                bool materialMatches = (mask & 16) != 0;
                int count = stackCounts[s];
                AsfrAnimalCatalystCommitDecision actual = AsfrAnimalPolicy.DecideCatalystCommit(
                    operatorValid, targetValid, eligibleUnsealed, carrying, materialMatches, count);
                AsfrAnimalCatalystCommitDecision expected =
                    mask == 31 && count >= 1
                        ? AsfrAnimalCatalystCommitDecision.ConsumeOne
                        : AsfrAnimalCatalystCommitDecision.PreserveDose;
                truthTableCases++;
                if (actual != expected)
                {
                    truthTableFailures++;
                    Console.WriteLine("  decision mismatch mask=" + mask + " count=" + count + " actual=" + actual);
                }
            }
        }

        Check("catalyst commit truth table (32 states x 5 counts)", truthTableFailures == 0,
            "cases=" + truthTableCases + " failures=" + truthTableFailures);
        Check("dose deduction is exactly one on commit",
            AsfrAnimalPolicy.VialCountAfterCommit(1, AsfrAnimalCatalystCommitDecision.ConsumeOne) == 0
            && AsfrAnimalPolicy.VialCountAfterCommit(2, AsfrAnimalCatalystCommitDecision.ConsumeOne) == 1
            && AsfrAnimalPolicy.VialCountAfterCommit(10, AsfrAnimalCatalystCommitDecision.ConsumeOne) == 9);
        Check("dose deduction preserves count on interrupted/refused states",
            AsfrAnimalPolicy.VialCountAfterCommit(1, AsfrAnimalCatalystCommitDecision.PreserveDose) == 1
            && AsfrAnimalPolicy.VialCountAfterCommit(10, AsfrAnimalCatalystCommitDecision.PreserveDose) == 10
            && AsfrAnimalPolicy.VialCountAfterCommit(0, AsfrAnimalCatalystCommitDecision.PreserveDose) == 0
            && AsfrAnimalPolicy.VialCountAfterCommit(-1, AsfrAnimalCatalystCommitDecision.PreserveDose) == 0);

        XDocument jobs = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Jobs", "Asfr_Jobs.xml"));
        List<XElement> matchingJobs = jobs.Root.Elements("JobDef")
            .Where(e => ChildValue(e, "defName") == AsfrSolidificationRules.AdministerAnimalCatalystJobDefName)
            .ToList();
        Check("one animal catalyst JobDef exists", matchingJobs.Count == 1, "count=" + matchingJobs.Count);
        if (matchingJobs.Count == 1)
        {
            XElement job = matchingJobs[0];
            Check("animal catalyst JobDef driver class",
                ChildValue(job, "driverClass") == "MindExpansion.ASFR.JobDriver_AdministerAnimalCatalyst");
            Check("animal catalyst JobDef report key",
                ChildValue(job, "reportString") == "MEASFR_Job_AdministerAnimalCatalyst");
            Check("animal catalyst JobDef not opportunistic prefix",
                ChildValue(job, "allowOpportunisticPrefix") == "false");
            Check("animal catalyst JobDef user interruptible",
                ChildValue(job, "casualInterruptible") == "true");
        }

        XDocument workGivers = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "WorkGivers", "Asfr_WorkGivers.xml"));
        Check("no autonomous WorkGiver added for animal catalyst",
            !workGivers.ToString().Contains("AdministerAnimalCatalyst", StringComparison.Ordinal));

        XDocument hediffs = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "HediffDefs", "Asfr_Hediffs.xml"));
        XElement solidDef = hediffs.Root.Elements("HediffDef").FirstOrDefault(e => ChildValue(e, "defName") == "MEASFR_Solidification");
        List<XElement> renderNodes = solidDef == null
            ? new List<XElement>()
            : solidDef.Element("renderNodeProperties").Elements("li").ToList();
        List<XElement> animalNodes = renderNodes.Where(e =>
            ChildValue(e, "nodeClass") == "MindExpansion.ASFR.AsfrRenderNode_AnimalPart").ToList();
        Check("one non-humanlike animal render node declared", animalNodes.Count == 1, "count=" + animalNodes.Count);
        if (animalNodes.Count == 1)
        {
            XElement node = animalNodes[0];
            Check("animal render node uses original PawnRenderNode_AnimalPart subclass",
                ChildValue(node, "nodeClass") == "MindExpansion.ASFR.AsfrRenderNode_AnimalPart");
            Check("animal render worker class",
                ChildValue(node, "workerClass") == "MindExpansion.ASFR.AsfrRenderNodeWorker_AnimalPart");
            Check("animal render node restricted to NonHumanlikeOnly",
                ChildValue(node, "pawnType") == "NonHumanlikeOnly");
            Check("animal overlay uses CutoutComplex",
                ChildValue(node, "shaderTypeDef") == "CutoutComplex");
        }

        Check("humanlike AF body overlay remains present",
            renderNodes.Any(e => ChildValue(e, "nodeClass") == "MindExpansion.ASFR.AsfrRenderNode_Body"));
        Check("humanlike render nodes are not NonHumanlikeOnly",
            renderNodes.Count(e => ChildValue(e, "pawnType") == "NonHumanlikeOnly") == 1);
        Check("humanlike render nodes do not reference animal nodes",
            renderNodes.Where(e => ChildValue(e, "nodeClass") != "MindExpansion.ASFR.AsfrRenderNode_AnimalPart")
                .All(e => !ChildValue(e, "nodeClass").Contains("AnimalPart", StringComparison.Ordinal)));

        XDocument statue = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Things", "Asfr_Statue.xml"));
        XElement statueDef = statue.Root.Elements("ThingDef")
            .FirstOrDefault(e => ChildValue(e, "defName") == "MEASFR_LivingStatue");
        Check("living statue def still present and non-smeltable",
            statueDef != null
            && ChildValue(statueDef, "smeltable") == "false"
            && ChildValue(statueDef, "burnableByRecipe") == "false");
        Check("no permanent animal processing def added",
            !statue.ToString().Contains("AnimalReclaim", StringComparison.OrdinalIgnoreCase));

        string livedStatueSource = File.ReadAllText(Path.Combine(
            repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", "Things", "Thing_AsfrLivingStatue.cs"))
            .Replace("\r\n", "\n");
        int pendingInterfaceStart = livedStatueSource.IndexOf(
            "public bool RecordPendingInteraction(\n            AsfrStatueInteractionKind kind,\n            Pawn actor,\n            string locationLabel,",
            StringComparison.Ordinal);
        int pendingInterfaceEnd = pendingInterfaceStart >= 0
            ? livedStatueSource.IndexOf("public AsfrStatuePendingExperienceSummary SnapshotPendingExperience", pendingInterfaceStart, StringComparison.Ordinal)
            : -1;
        string pendingInterfaceBody = pendingInterfaceStart >= 0 && pendingInterfaceEnd > pendingInterfaceStart
            ? livedStatueSource.Substring(pendingInterfaceStart, pendingInterfaceEnd - pendingInterfaceStart)
            : string.Empty;
        Check("C public pending-experience write rejects non-humanlike actors and animal subjects",
            pendingInterfaceBody.Contains("IsHumanlikeSubjectiveParticipant(actor)", StringComparison.Ordinal)
            && pendingInterfaceBody.Contains("IsHumanSubject(InnerPawn)", StringComparison.Ordinal)
            && pendingInterfaceBody.Contains("PendingExperience.Record", StringComparison.Ordinal));
        Check("C legacy pending history is loaded without an animal purge/backfill",
            livedStatueSource.Contains("pendingExperience == null", StringComparison.Ordinal)
            && !livedStatueSource.Contains("pendingExperience.buckets.RemoveAll", StringComparison.Ordinal)
            && !livedStatueSource.Contains("pendingExperience = new AsfrStatuePendingExperienceSummary();\n                pendingExperience.totalCount", StringComparison.Ordinal));
        string carryPerceptionSource = File.ReadAllText(Path.Combine(
            repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", "Social", "AsfrStatueCarryPerception.cs"));
        Check("C direct whisper/carry pending writers also require humanlike participants",
            carryPerceptionSource.Contains("IsHumanlikeSubjectiveParticipant(speaker)", StringComparison.Ordinal)
            && carryPerceptionSource.Contains("IsHumanlikeSubjectiveParticipant(holder)", StringComparison.Ordinal));

        string cnPath = Path.Combine(repo, "MindExpansion_ASFR", "Languages", "ChineseSimplified", "Keyed", "Asfr_Keys.xml");
        string enPath = Path.Combine(repo, "MindExpansion_ASFR", "Languages", "English", "Keyed", "Asfr_Keys.xml");
        int cnDuplicates;
        int enDuplicates;
        Dictionary<string, string> cn = ReadKeyedXml(cnPath, out cnDuplicates);
        Dictionary<string, string> en = ReadKeyedXml(enPath, out enDuplicates);
        Check("keyed XML has no duplicate keys", cnDuplicates == 0 && enDuplicates == 0,
            "cn=" + cnDuplicates + " en=" + enDuplicates);
        List<string> onlyCn = cn.Keys.Except(en.Keys, StringComparer.Ordinal).OrderBy(k => k).ToList();
        List<string> onlyEn = en.Keys.Except(cn.Keys, StringComparer.Ordinal).OrderBy(k => k).ToList();
        Check("Chinese and English key sets match",
            onlyCn.Count == 0 && onlyEn.Count == 0,
            "onlyCn=" + string.Join(",", onlyCn.Take(5)) + " onlyEn=" + string.Join(",", onlyEn.Take(5)));
        List<string> placeholderMismatch = new List<string>();
        foreach (string key in cn.Keys.Intersect(en.Keys, StringComparer.Ordinal))
        {
            if (!Placeholders(cn[key]).SetEquals(Placeholders(en[key])))
            {
                placeholderMismatch.Add(key);
            }
        }

        Check("all Chinese/English placeholders match", placeholderMismatch.Count == 0,
            placeholderMismatch.Count == 0 ? "all keys" : string.Join(",", placeholderMismatch.Take(10)));

        string[] newKeys =
        {
            "MEASFR_Job_AdministerAnimalCatalyst",
            "MEASFR_Float_AdministerAnimalCatalyst",
            "MEASFR_Float_AdministerAnimalCatalyst_Blocked",
            "MEASFR_Animal_Risk_High",
            "MEASFR_Animal_Risk_Low",
            "MEASFR_Animal_Apply_ActorIncapable",
            "MEASFR_Animal_Apply_TargetIneligible",
            "MEASFR_Animal_Apply_AlreadyAffected",
            "MEASFR_Animal_Apply_NeedVial",
            "MEASFR_Animal_Apply_Interrupted",
            "MEASFR_Animal_Apply_OutOfContact",
            "MEASFR_Animal_Apply_NoTargetPath",
            "MEASFR_Animal_Apply_NoVialPath",
            "MEASFR_Animal_Apply_Failed",
            "MEASFR_Message_AnimalCatalystApplied",
            "MEASFR_Hint_AnimalSealed",
            "MEASFR_Event_AdministeredBy",
            "MEASFR_AnimalStatue_ArtDesc",
            "MEASFR_Flora_Triggered_MultiTargets"
        };
        Check("all new animal bilingual keys present",
            newKeys.All(k => cn.ContainsKey(k) && en.ContainsKey(k) && !string.IsNullOrEmpty(cn[k]) && !string.IsNullOrEmpty(en[k])),
            "keys=" + newKeys.Length);
        Check("A high-risk menu text tells the player retaliation may interrupt the injection",
            cn.ContainsKey("MEASFR_Animal_Risk_High")
            && en.ContainsKey("MEASFR_Animal_Risk_High")
            && cn["MEASFR_Animal_Risk_High"].Contains("打断注射")
            && en["MEASFR_Animal_Risk_High"].IndexOf("interrupt", StringComparison.OrdinalIgnoreCase) >= 0);

        Console.WriteLine("SUMMARY passed=" + passed + " failed=" + failed);
        return Finish();
    }

    private static int Finish()
    {
        if (failed > 0)
        {
            Console.WriteLine("FAILED: " + string.Join(" | ", failures));
            return 1;
        }

        return 0;
    }
}
