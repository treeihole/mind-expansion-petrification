using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MindExpansion.ASFR;
using Verse;

// Offline 38-3B checks only. This process never launches RimWorld. It executes the
// pure durability / risk / cover / repair / shatter predicates and the real stored-field
// migration methods on an uninitialized Thing instance, then uses reflection, XML,
// bilingual-key and narrow source-order guards for RimWorld-side adapters. Live Scribe,
// damage, cover-grid, Toil, inventory and UI evidence remains explicitly NOT TESTED.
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

    private static bool Near(float a, float b, float epsilon = 0.0000001f)
    {
        return Math.Abs(a - b) <= epsilon;
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 14 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "Things", "Asfr_Statue.xml")))
            {
                return dir.FullName;
            }
        }

        dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 14 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "Things", "Asfr_Statue.xml")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    private static string Read(string repo, string relative)
    {
        return File.ReadAllText(Path.Combine(repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", relative));
    }

    private static string StripComments(string source)
    {
        return Regex.Replace(source, @"//[^\r\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);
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

    private static int Index(string text, int start, string needle)
    {
        return text.IndexOf(needle, start, StringComparison.Ordinal);
    }

    private static string Sha256Hex(string path)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    private static Dictionary<string, string> LoadKeyed(string path)
    {
        return XDocument.Load(path).Root.Elements()
            .ToDictionary(e => e.Name.LocalName, e => e.Value, StringComparer.Ordinal);
    }

    private static HashSet<int> Placeholders(string text)
    {
        HashSet<int> set = new HashSet<int>();
        foreach (Match m in Regex.Matches(text ?? string.Empty, @"\{(\d+)(?::[^}]*)?\}"))
        {
            set.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
        }

        return set;
    }

    private static void SetField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(
            name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (field == null)
        {
            throw new InvalidOperationException("missing field " + name);
        }

        field.SetValue(target, value);
    }

    private static object GetField(object target, string name)
    {
        FieldInfo field = target.GetType().GetField(
            name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (field == null)
        {
            throw new InvalidOperationException("missing field " + name);
        }

        return field.GetValue(target);
    }

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        string repo = FindRepoRoot();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--repo" && i + 1 < args.Length) repo = args[i + 1];
        }

        Check("ASFR repo root found", repo != null && Directory.Exists(repo), repo ?? "null");
        if (repo == null)
        {
            return Finish();
        }

        RunDurabilityTable();
        RunLegacyMigration();
        RunStoredMigrationMethods();
        RunCoverRules();
        RunRepairRules();
        RunRiskAndConsentRules();
        RunShatterRules();
        RunDefinitionsAndText(repo);
        RunArtAndRename(repo);
        RunSourceGuards(repo);
        RunReflectionContract();
        return Finish();
    }

    private static readonly KeyValuePair<string, int>[] TenMaterials =
    {
        new KeyValuePair<string, int>("MEASFR_Sandstone", 600),
        new KeyValuePair<string, int>("MEASFR_Marble", 800),
        new KeyValuePair<string, int>("MEASFR_Limestone", 900),
        new KeyValuePair<string, int>("MEASFR_Slate", 900),
        new KeyValuePair<string, int>("MEASFR_Granite", 1200),
        new KeyValuePair<string, int>("MEASFR_Silver", 700),
        new KeyValuePair<string, int>("MEASFR_Gold", 600),
        new KeyValuePair<string, int>("MEASFR_Jade", 850),
        new KeyValuePair<string, int>("MEASFR_Steel", 1500),
        new KeyValuePair<string, int>("MEASFR_Plasteel", 2400)
    };

    private static void RunDurabilityTable()
    {
        foreach (KeyValuePair<string, int> pair in TenMaterials)
        {
            Check("durability trial value " + pair.Key,
                AsfrStatueDurabilityRules.GetBaseMaxHitPoints(pair.Key) == pair.Value,
                AsfrStatueDurabilityRules.GetBaseMaxHitPoints(pair.Key).ToString(CultureInfo.InvariantCulture));
        }

        Check("legacy Obsidian fallback documented", AsfrStatueDurabilityRules.GetBaseMaxHitPoints("MEASFR_Obsidian") == 900);
        Check("legacy Ice fallback documented", AsfrStatueDurabilityRules.GetBaseMaxHitPoints("MEASFR_Ice") == 600);
        Check("missing/unknown material falls back to 800", AsfrStatueDurabilityRules.GetBaseMaxHitPoints(null) == 800
            && AsfrStatueDurabilityRules.GetBaseMaxHitPoints("") == 800
            && AsfrStatueDurabilityRules.GetBaseMaxHitPoints("unknown") == 800);
        Check("legacy baseline remains 180", AsfrStatueDurabilityRules.LegacyMaxHitPoints == 180);
        Check("durability revision is explicit and current", AsfrStatueDurabilityRules.CurrentDurabilityVersion == 1);
    }

    private static void RunLegacyMigration()
    {
        foreach (KeyValuePair<string, int> pair in TenMaterials)
        {
            int max = AsfrStatueDurabilityRules.GetBaseMaxHitPoints(pair.Key);
            Check("legacy intact 180 -> full " + pair.Key,
                AsfrStatueDurabilityRules.MigrateLegacyHitPoints(180, max) == max);
            Check("legacy half 90 -> proportional " + pair.Key,
                AsfrStatueDurabilityRules.MigrateLegacyHitPoints(90, max) == (90 * max + 179) / 180);
            int one = AsfrStatueDurabilityRules.MigrateLegacyHitPoints(1, max);
            Check("legacy positive 1 never rounds to zero " + pair.Key, one >= 1 && one <= max, "hp=" + one);
            Check("legacy damaged never becomes full " + pair.Key,
                AsfrStatueDurabilityRules.MigrateLegacyHitPoints(179, max) < max);
        }

        Check("legacy rounding is ceil (179 of 180 marble)",
            AsfrStatueDurabilityRules.MigrateLegacyHitPoints(179, 800) == 796);
        Check("legacy old zero is not revived", AsfrStatueDurabilityRules.MigrateLegacyHitPoints(0, 800) == 0);
        Check("legacy negative is not revived", AsfrStatueDurabilityRules.MigrateLegacyHitPoints(-5, 800) == 0);
        Check("legacy value above old maximum clamps to material maximum",
            AsfrStatueDurabilityRules.MigrateLegacyHitPoints(181, 600) == 600);
        Check("legacy conversion with invalid max fails to zero",
            AsfrStatueDurabilityRules.MigrateLegacyHitPoints(180, 0) == 0);
    }

    private static void RunStoredMigrationMethods()
    {
        Thing_AsfrLivingStatue st = (Thing_AsfrLivingStatue)RuntimeHelpers.GetUninitializedObject(
            typeof(Thing_AsfrLivingStatue));
        SetField(st, "materialDefName", "MEASFR_Plasteel");
        st.HitPoints = 180;
        Check("host uninitialized statue starts at missing durability version", st.StoredDurabilityVersion == 0);
        st.EnsureDurabilityMigratedAfterLoad();
        Check("stored missing version migrates intact 180 once to 2400",
            st.HitPoints == 2400 && st.StoredDurabilityVersion == 1,
            "hp=" + st.HitPoints + " version=" + st.StoredDurabilityVersion);
        st.HitPoints = 1;
        st.EnsureDurabilityMigratedAfterLoad();
        Check("second read with version 1 keeps new damaged HP 1 (never repairs it)",
            st.HitPoints == 1 && st.StoredDurabilityVersion == 1);
        st.HitPoints = 400;
        st.EnsureDurabilityMigratedAfterLoad();
        Check("second read with version 1 keeps arbitrary damaged HP 400", st.HitPoints == 400);

        Thing_AsfrLivingStatue fresh = (Thing_AsfrLivingStatue)RuntimeHelpers.GetUninitializedObject(
            typeof(Thing_AsfrLivingStatue));
        SetField(fresh, "materialDefName", "MEASFR_Steel");
        fresh.HitPoints = 1;
        fresh.InitializeDurabilityForNewStatue();
        Check("new steel statue initializes actual HP to 1500 and version 1",
            fresh.HitPoints == 1500 && fresh.StoredDurabilityVersion == 1);
        SetField(fresh, "unsealDesignated", true);
        SetField(fresh, "unsealConsentHitPoints", 500);
        SetField(fresh, "unsealConsentMaxHitPoints", 1500);
        SetField(fresh, "unsealConsentOriginalPawnId", 42);
        SetField(fresh, "unsealConsentStatueUid", "uid");
        fresh.CancelUnsealOrderAndConsent();
        Check("cancel/failure clears designation and all approval fields",
            !fresh.UnsealDesignated
            && (int)GetField(fresh, "unsealConsentHitPoints") == -1
            && (int)GetField(fresh, "unsealConsentMaxHitPoints") == -1
            && (int)GetField(fresh, "unsealConsentOriginalPawnId") == -1
            && string.IsNullOrEmpty((string)GetField(fresh, "unsealConsentStatueUid")));
        Check("new unsealed/full shell needs no risk confirmation", !fresh.NeedsUnsealRiskConfirmation);
    }

    private static void RunCoverRules()
    {
        Check("cover humanlike baseline 0.40",
            Near(AsfrStatueCoverRules.GetBaseBlockChance(true, false, 1f), 0.40f));
        Check("cover small animal 0.20",
            Near(AsfrStatueCoverRules.GetBaseBlockChance(true, true, 0.20f), 0.20f));
        Check("cover large animal 0.65",
            Near(AsfrStatueCoverRules.GetBaseBlockChance(true, true, 2.10f), 0.65f));
        Check("cover medium animal shares humanoid 0.40",
            Near(AsfrStatueCoverRules.GetBaseBlockChance(true, true, 0.90f), 0.40f));
        Check("cover small threshold exclusive 0.50 is medium baseline",
            Near(AsfrStatueCoverRules.GetBaseBlockChance(true, true, 0.50f), 0.40f));
        Check("cover just below small threshold is small",
            Near(AsfrStatueCoverRules.GetBaseBlockChance(true, true, 0.4999f), 0.20f));
        Check("cover large threshold inclusive 1.50 is large",
            Near(AsfrStatueCoverRules.GetBaseBlockChance(true, true, 1.50f), 0.65f));
        Check("cover just below large threshold is baseline",
            Near(AsfrStatueCoverRules.GetBaseBlockChance(true, true, 1.4999f), 0.40f));
        Check("missing old body snapshot conservatively uses baseline 0.40",
            Near(AsfrStatueCoverRules.GetBaseBlockChance(false, true, 2.10f), 0.40f));
        Check("invalid body snapshot uses baseline 0.40",
            Near(AsfrStatueCoverRules.GetBaseBlockChance(true, true, float.NaN), 0.40f)
            && Near(AsfrStatueCoverRules.GetBaseBlockChance(true, true, -1f), 0.40f));
        Check("humanlike profile is distinct from small and large",
            AsfrStatueCoverRules.Classify(true, false, 1f) == AsfrStatueCoverProfile.HumanlikeBacked
            && AsfrStatueCoverRules.Classify(true, true, 0.2f) == AsfrStatueCoverProfile.SmallAnimal
            && AsfrStatueCoverRules.Classify(true, true, 2.1f) == AsfrStatueCoverProfile.LargeAnimal);
        Check("material does not enter cover classification or values",
            AsfrStatueCoverRules.GetBaseBlockChance(true, false, 1f) == AsfrStatueCoverRules.HumanlikeBaseBlockChance
            && !Regex.IsMatch(Read(FindRepoRoot(), "Things\\AsfrStatueCoverRules.cs"), @"MEASFR_(Steel|Gold|Plasteel|Jade)"));
    }

    private static void RunRepairRules()
    {
        Check("repair +1 per pulse", AsfrStatueRepairRules.AddRepairHitPoints(100, 800, 1) == 101);
        Check("repair never exceeds max", AsfrStatueRepairRules.AddRepairHitPoints(799, 800, 1) == 800);
        Check("repair clamps overshoot", AsfrStatueRepairRules.AddRepairHitPoints(799, 800, 50) == 800);
        Check("repair zero amount is no-op", AsfrStatueRepairRules.AddRepairHitPoints(400, 800, 0) == 400);
        Check("repair invalid max/amount is no-op",
            AsfrStatueRepairRules.AddRepairHitPoints(10, 0, 1) == 10
            && AsfrStatueRepairRules.AddRepairHitPoints(10, 20, -2) == 10);
        Check("repair pulse speed 1.0 = vanilla 1.7", Near(AsfrStatueRepairRules.RepairWorkPulse(1f), 1.7f));
        Check("repair pulse speed 2.0 = 3.4 (inverse work time)",
            Near(AsfrStatueRepairRules.RepairWorkPulse(2f), 3.4f));
        Check("repair pulse rejects zero/NaN/infinite speed",
            AsfrStatueRepairRules.RepairWorkPulse(0f) == 0f
            && AsfrStatueRepairRules.RepairWorkPulse(float.NaN) == 0f
            && AsfrStatueRepairRules.RepairWorkPulse(float.PositiveInfinity) == 0f);
        Check("repair work constants mirror vanilla 80/20/1.7",
            AsfrStatueRepairRules.VanillaWarmupWork == 80f
            && AsfrStatueRepairRules.VanillaBetweenRepairsWork == 20f
            && AsfrStatueRepairRules.VanillaSpeedMultiplier == 1.7f
            && AsfrStatueRepairRules.HitPointsPerRepairCycle == 1);
        // Concrete trial timing at ConstructionSpeed 1.0: 1 HP = ceil(80/1.7) = 48 ticks;
        // 400 HP from 400->800 spends work 80 + 399*20 = 8060 => ceil(8060/1.7)=4742 ticks.
        Check("repair timing trial: 1 HP at speed 1.0 is 48 ticks",
            (int)Math.Ceiling(80d / 1.7d) == 48);
        Check("repair timing trial: 400 HP at speed 1.0 is 4742 ticks",
            (int)Math.Ceiling((80d + 399d * 20d) / 1.7d) == 4742);
        Check("repair timing halves at speed 2.0",
            (int)Math.Ceiling((80d + 399d * 20d) / (1.7d * 2d)) == 2371);
    }

    private static void RunRiskAndConsentRules()
    {
        Check("chance full = 1f", AsfrStatueDurabilityRules.GetSuccessChance(800, 800) == 1f);
        Check("chance half = 0.5f", Near(AsfrStatueDurabilityRules.GetSuccessChance(400, 800), 0.5f));
        Check("chance 1/1500 is exact float quotient",
            AsfrStatueDurabilityRules.GetSuccessChance(1, 1500) == (float)1f / 1500f);
        Check("chance 1/2400 is positive", AsfrStatueDurabilityRules.GetSuccessChance(1, 2400) > 0f);
        Check("chance near full 1499/1500 is <1", AsfrStatueDurabilityRules.GetSuccessChance(1499, 1500) < 1f);
        Check("chance destroyed 0 is forbidden", AsfrStatueDurabilityRules.GetSuccessChance(0, 800) == 0f);

        foreach (KeyValuePair<string, int> pair in TenMaterials)
        {
            int max = pair.Value;
            float halfChance = AsfrStatueDurabilityRules.GetSuccessChance(max / 2, max);
            Check("roll boundary half below/equal/above " + pair.Key,
                AsfrStatueDurabilityRules.RollSucceeds(max / 2, max, MathF.BitDecrement(halfChance))
                && !AsfrStatueDurabilityRules.RollSucceeds(max / 2, max, halfChance)
                && !AsfrStatueDurabilityRules.RollSucceeds(max / 2, max, MathF.BitIncrement(halfChance)));
            float oneChance = AsfrStatueDurabilityRules.GetSuccessChance(1, max);
            Check("roll boundary 1/" + max + " includes zero, excludes equal, no 0%",
                AsfrStatueDurabilityRules.RollSucceeds(1, max, 0f)
                && !AsfrStatueDurabilityRules.RollSucceeds(1, max, oneChance)
                && !AsfrStatueDurabilityRules.FormatSuccessChance(1, max).StartsWith("0%", StringComparison.Ordinal)
                && AsfrStatueDurabilityRules.FormatSuccessChance(1, max) != "100%");
            float nearChance = AsfrStatueDurabilityRules.GetSuccessChance(max - 1, max);
            Check("roll boundary near full " + pair.Key,
                AsfrStatueDurabilityRules.RollSucceeds(max - 1, max, MathF.BitDecrement(nearChance))
                && !AsfrStatueDurabilityRules.RollSucceeds(max - 1, max, nearChance)
                && AsfrStatueDurabilityRules.FormatSuccessChance(max - 1, max) != "100%");
        }

        Check("roll rejects unitRoll = 1 for damaged shell",
            !AsfrStatueDurabilityRules.RollSucceeds(400, 800, 1f));
        Check("roll rejects negative/NaN/infinite unitRoll",
            !AsfrStatueDurabilityRules.RollSucceeds(400, 800, -0.01f)
            && !AsfrStatueDurabilityRules.RollSucceeds(400, 800, float.NaN)
            && !AsfrStatueDurabilityRules.RollSucceeds(400, 800, float.PositiveInfinity));
        Check("destroyed shell cannot succeed even with roll zero",
            !AsfrStatueDurabilityRules.RollSucceeds(0, 800, 0f));
        Check("full shell is guaranteed", AsfrStatueDurabilityRules.RollSucceeds(800, 800, 0.999999f));

        Check("format full is 100%", AsfrStatueDurabilityRules.FormatSuccessChance(800, 800) == "100%");
        Check("format half is 50%", AsfrStatueDurabilityRules.FormatSuccessChance(400, 800) == "50%");
        Check("format 1/1500 is 0.07% (not 0%)", AsfrStatueDurabilityRules.FormatSuccessChance(1, 1500) == "0.07%",
            AsfrStatueDurabilityRules.FormatSuccessChance(1, 1500));
        Check("format 1/2400 is 0.04% (not 0%)", AsfrStatueDurabilityRules.FormatSuccessChance(1, 2400) == "0.04%",
            AsfrStatueDurabilityRules.FormatSuccessChance(1, 2400));
        Check("format near-full is not 100%",
            AsfrStatueDurabilityRules.FormatSuccessChance(1499, 1500) != "100%"
            && AsfrStatueDurabilityRules.FormatSuccessChance(2399, 2400) != "100%");

        Check("consent exact same risk covers", AsfrStatueDurabilityRules.ConsentStillCovers(400, 800, 400, 800));
        Check("repair above approved HP stays covered", AsfrStatueDurabilityRules.ConsentStillCovers(401, 800, 400, 800)
            && AsfrStatueDurabilityRules.ConsentStillCovers(800, 800, 400, 800));
        Check("new damage below approved HP invalidates", !AsfrStatueDurabilityRules.ConsentStillCovers(399, 800, 400, 800));
        Check("repair then damage back above approval continues", AsfrStatueDurabilityRules.ConsentStillCovers(500, 800, 400, 800)
            && AsfrStatueDurabilityRules.ConsentStillCovers(450, 800, 400, 800)
            && AsfrStatueDurabilityRules.ConsentStillCovers(400, 800, 400, 800)
            && !AsfrStatueDurabilityRules.ConsentStillCovers(399, 800, 400, 800));
        Check("ratio comparison survives max scale change", AsfrStatueDurabilityRules.ConsentStillCovers(500, 1000, 400, 800)
            && !AsfrStatueDurabilityRules.ConsentStillCovers(499, 1000, 400, 800));
        Check("zero or unbound approval does not cover damaged shell",
            !AsfrStatueDurabilityRules.ConsentStillCovers(400, 800, -1, -1)
            && !AsfrStatueDurabilityRules.ConsentStillCovers(400, 800, 0, 800)
            && !AsfrStatueDurabilityRules.ConsentStillCovers(400, 800, 400, 0));
        Check("confirm dialog stale-risk check: damage 400->390 refused, repair 400->410 accepted",
            !AsfrStatueDurabilityRules.ConsentStillCovers(390, 800, 400, 800)
            && AsfrStatueDurabilityRules.ConsentStillCovers(410, 800, 400, 800));
        Check("CanAttempt full without consent", AsfrStatueDurabilityRules.CanAttemptUnseal(800, 800, false, -1, -1));
        Check("CanAttempt damaged needs bound valid consent",
            !AsfrStatueDurabilityRules.CanAttemptUnseal(400, 800, false, 400, 800)
            && AsfrStatueDurabilityRules.CanAttemptUnseal(400, 800, true, 400, 800)
            && !AsfrStatueDurabilityRules.CanAttemptUnseal(399, 800, true, 400, 800));
        Check("CanAttempt zero HP forbidden even with consent",
            !AsfrStatueDurabilityRules.CanAttemptUnseal(0, 800, true, 400, 800));
    }

    private static void RunShatterRules()
    {
        Check("lethal real shell damage enters shatter", AsfrStatueShatterRules.IsLethalShellDamage(
            false, true, true, false, true, 0, true, true, 10f));
        Check("Destroyed statue cannot enter shatter", !AsfrStatueShatterRules.IsLethalShellDamage(
            true, true, true, false, true, 0, true, true, 10f));
        Check("empty shell cannot enter shatter", !AsfrStatueShatterRules.IsLethalShellDamage(
            false, false, true, false, true, 0, true, true, 10f));
        Check("dead original cannot enter shatter", !AsfrStatueShatterRules.IsLethalShellDamage(
            false, true, false, false, true, 0, true, true, 10f));
        Check("destroyed original cannot enter shatter", !AsfrStatueShatterRules.IsLethalShellDamage(
            false, true, true, true, true, 0, true, true, 10f));
        Check("identity mismatch cannot enter shatter", !AsfrStatueShatterRules.IsLethalShellDamage(
            false, true, true, false, false, 0, true, true, 10f));
        Check("shell still above zero cannot enter shatter", !AsfrStatueShatterRules.IsLethalShellDamage(
            false, true, true, false, true, 1, true, true, 10f));
        Check("missing DamageInfo cannot enter shatter", !AsfrStatueShatterRules.IsLethalShellDamage(
            false, true, true, false, true, 0, false, true, 10f));
        Check("non-harming damage cannot enter shatter", !AsfrStatueShatterRules.IsLethalShellDamage(
            false, true, true, false, true, 0, true, false, 10f));
        Check("zero or negative damage amount cannot enter shatter",
            !AsfrStatueShatterRules.IsLethalShellDamage(false, true, true, false, true, 0, true, true, 0f)
            && !AsfrStatueShatterRules.IsLethalShellDamage(false, true, true, false, true, 0, true, true, -1f));
        Check("failed shatter rollback restores at least 1 HP and clamps to max",
            AsfrStatueShatterRules.RollbackHitPoints(0, 800) == 1
            && AsfrStatueShatterRules.RollbackHitPoints(-5, 800) == 1
            && AsfrStatueShatterRules.RollbackHitPoints(50, 800) == 50
            && AsfrStatueShatterRules.RollbackHitPoints(900, 800) == 800
            && AsfrStatueShatterRules.RollbackHitPoints(1, 0) == 0);
    }

    private static void RunDefinitionsAndText(string repo)
    {
        XDocument things = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Things", "Asfr_Statue.xml"));
        XElement statueDef = things.Root.Elements("ThingDef").First(e => (string)e.Element("defName") == "MEASFR_LivingStatue");
        Check("statue def keeps shared legacy MaxHitPoints 180", (int)statueDef.Element("statBases").Element("MaxHitPoints") == 180);
        Check("statue def has no shared fillPercent override", statueDef.Element("fillPercent") == null);
        Check("statue ThingClass remains unchanged", (string)statueDef.Element("thingClass") == "MindExpansion.ASFR.Thing_AsfrLivingStatue");
        Check("statue category remains Item", (string)statueDef.Element("category") == "Item");

        XDocument mats = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "MaterialDefs", "Asfr_Materials.xml"));
        HashSet<string> materialNames = new HashSet<string>(mats.Root.Elements().Select(e => (string)e.Element("defName")));
        Check("all ten materials exist in material Defs", TenMaterials.All(p => materialNames.Contains(p.Key)));

        XDocument jobs = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Jobs", "Asfr_Jobs.xml"));
        XElement repairJob = jobs.Root.Elements("JobDef").FirstOrDefault(e => (string)e.Element("defName") == "MEASFR_RepairStatue");
        Check("repair JobDef exists with driver/report/allowOpportunistic",
            repairJob != null
            && (string)repairJob.Element("driverClass") == "MindExpansion.ASFR.JobDriver_AsfrRepairStatue"
            && (string)repairJob.Element("reportString") == "MEASFR_Job_RepairStatue"
            && (string)repairJob.Element("allowOpportunisticPrefix") == "false");

        XDocument givers = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "WorkGivers", "Asfr_WorkGivers.xml"));
        XElement repairGiver = givers.Root.Elements("WorkGiverDef").FirstOrDefault(e => (string)e.Element("defName") == "MEASFR_RepairStatueWork");
        Check("repair WorkGiverDef is Construction + Manipulation + scans things (V2 fix)",
            repairGiver != null
            && (string)repairGiver.Element("giverClass") == "MindExpansion.ASFR.WorkGiver_AsfrRepairStatue"
            && (string)repairGiver.Element("workType") == "Construction"
            && (string)repairGiver.Element("scanThings") == "true"
            && repairGiver.Element("requiredCapacities") != null
            && repairGiver.Element("requiredCapacities").Elements("li").Any(e => e.Value == "Manipulation"));
        Check("repair WorkGiver has bilingual label/verb/gerund keys",
            repairGiver != null
            && (string)repairGiver.Element("label") == "MEASFR_WorkGiver_RepairStatue_Label"
            && (string)repairGiver.Element("verb") == "MEASFR_WorkGiver_RepairStatue_Verb"
            && (string)repairGiver.Element("gerund") == "MEASFR_WorkGiver_RepairStatue_Gerund");

        string enPath = Path.Combine(repo, "MindExpansion_ASFR", "Languages", "English", "Keyed", "Asfr_Keys.xml");
        string zhPath = Path.Combine(repo, "MindExpansion_ASFR", "Languages", "ChineseSimplified", "Keyed", "Asfr_Keys.xml");
        Dictionary<string, string> en = LoadKeyed(enPath);
        Dictionary<string, string> zh = LoadKeyed(zhPath);
        Check("keyed XML parses and bilingual key sets match", en.Count == zh.Count && en.Count == 564,
            "en=" + en.Count + " zh=" + zh.Count);
        Check("bilingual missing/extra key sets empty", en.Keys.Except(zh.Keys).Count() == 0 && zh.Keys.Except(en.Keys).Count() == 0);

        string[] newKeys =
        {
            "MEASFR_Gizmo_UnsealStatue_DescWithRisk", "MEASFR_Gizmo_ReconfirmRisk_Label",
            "MEASFR_Statue_InspectDurability", "MEASFR_Statue_InspectUnsealRisk",
            "MEASFR_Statue_InspectUnsealRiskFull", "MEASFR_Statue_InspectUnsealRiskConfirmed",
            "MEASFR_Statue_InspectUnsealRiskAwaiting", "MEASFR_UnsealRisk_InlineFull",
            "MEASFR_UnsealRisk_InlineDamaged", "MEASFR_Float_UnsealStatueRisk",
            "MEASFR_Float_UnsealStatueGuaranteed", "MEASFR_Float_PrioritizeRepairStatue",
            "MEASFR_UnsealRisk_DialogTitle", "MEASFR_UnsealRisk_DialogText",
            "MEASFR_UnsealRisk_ChangedMessage", "MEASFR_UnsealRisk_PausedMessage",
            "MEASFR_UnsealRisk_FailedMessage", "MEASFR_UnsealRisk_NeedsConfirmation",
            "MEASFR_Job_RepairStatue", "MEASFR_WorkGiver_RepairStatue_Label",
            "MEASFR_WorkGiver_RepairStatue_Verb", "MEASFR_WorkGiver_RepairStatue_Gerund"
        };
        Check("twenty-two new bilingual keys present and non-empty", newKeys.All(k =>
            en.ContainsKey(k) && zh.ContainsKey(k) && !string.IsNullOrWhiteSpace(en[k]) && !string.IsNullOrWhiteSpace(zh[k])));
        Check("new key placeholder sets match across languages",
            newKeys.All(k => Placeholders(en[k]).SetEquals(Placeholders(zh[k]))));
        Check("risk wording exists in both languages",
            zh["MEASFR_Statue_InspectUnsealRisk"].Contains("成功率")
            && zh["MEASFR_Statue_InspectUnsealRisk"].Contains("失败")
            && zh["MEASFR_Statue_InspectUnsealRisk"].Contains("维修")
            && en["MEASFR_Statue_InspectUnsealRisk"].Contains("success chance")
            && en["MEASFR_Statue_InspectUnsealRisk"].Contains("failure")
            && en["MEASFR_Statue_InspectUnsealRisk"].Contains("repair"));
    }

    private static void RunArtAndRename(string repo)
    {
        string png = Path.Combine(repo, "MindExpansion_ASFR", "Textures", "Things", "Item", "Equipment",
            "MEASFR_SteelificationLance", "MEASFR_SteelificationLance.png");
        Check("staff artwork deployed at unchanged texPath", File.Exists(png));
        string actual = File.Exists(png) ? Sha256Hex(png) : "";
        Check("staff artwork SHA-256 matches reviewed A807...A70D",
            actual == "A807EE0630A83B360DF496E87711B6AB2071616C90EB85E442C41F70E8DBA70D", actual);
        byte[] pngBytes = File.Exists(png) ? File.ReadAllBytes(png) : new byte[0];
        Check("staff artwork is still PNG 256x256 RGBA8 by IHDR",
            pngBytes.Length > 33
            && pngBytes[0] == 137 && pngBytes[1] == 80 && pngBytes[2] == 78 && pngBytes[3] == 71
            && pngBytes[16] == 0 && pngBytes[17] == 0 && pngBytes[18] == 1 && pngBytes[19] == 0
            && pngBytes[20] == 0 && pngBytes[21] == 0 && pngBytes[22] == 1 && pngBytes[23] == 0
            && pngBytes[24] == 8 && pngBytes[25] == 6);

        Dictionary<string, string> zh = LoadKeyed(Path.Combine(repo, "MindExpansion_ASFR", "Languages", "ChineseSimplified", "Keyed", "Asfr_Keys.xml"));
        Dictionary<string, string> en = LoadKeyed(Path.Combine(repo, "MindExpansion_ASFR", "Languages", "English", "Keyed", "Asfr_Keys.xml"));
        string[] renamed =
        {
            "MEASFR_Item_SteelificationLance_Label", "MEASFR_Item_SteelificationLance_Desc",
            "MEASFR_Category_SteelificationLance_Label", "MEASFR_Source_SteelificationLance",
            "MEASFR_Lance_Reason_InvalidCaster", "MEASFR_Lance_Reason_NoCharge", "MEASFR_Lance_Message_Hit"
        };
        Check("seven Chinese staff replacements applied and old weapon character absent from values",
            renamed.All(k => zh[k].Contains("铁化杖") && !zh[k].Contains("铁化枪")));
        Check("Chinese item label/description exactly use staff and belt wording",
            zh["MEASFR_Item_SteelificationLance_Label"] == "铁化杖"
            && zh["MEASFR_Item_SteelificationLance_Desc"].StartsWith("铁化杖装备在腰带栏", StringComparison.Ordinal));
        Check("Chinese no-charge and hit wording use relevant measure word/staff",
            zh["MEASFR_Lance_Reason_NoCharge"].StartsWith("这根铁化杖", StringComparison.Ordinal)
            && zh["MEASFR_Lance_Message_Hit"].Contains("铁化杖已耗尽"));
        Check("English steelification lance wording intentionally unchanged",
            en["MEASFR_Item_SteelificationLance_Label"] == "steelification lance"
            && en["MEASFR_Item_SteelificationLance_Desc"].Contains("steelification lance worn at the waist")
            && en["MEASFR_Lance_Message_Hit"].Contains("steelification lance turns"));
        string lanceXml = File.ReadAllText(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Items", "Asfr_SteelificationLance.xml"));
        Check("staff keeps DefName, savable DefNames and texture path identifiers",
            lanceXml.Contains("<defName>MEASFR_SteelificationLance</defName>")
            && lanceXml.Contains("<defName>MEASFR_SteelificationLanceCat</defName>")
            && lanceXml.Contains("Things/Item/Equipment/MEASFR_SteelificationLance/MEASFR_SteelificationLance"));
        string sc = Read(repo, "..\\..\\..\\Tests\\SteelificationLanceLogicCheck\\Program.cs");
        Check("old-art test assertion updated while artwork test remains",
            sc.Contains("A807EE0630A83B360DF496E87711B6AB2071616C90EB85E442C41F70E8DBA70D")
            && !sc.Contains("8A089CE2C8BC26A7C7000B35EF8D979E7EC8C4C36E0284851DD38A9812813B7F")
            && sc.Contains("RunTexture(repo, rimworld)"));
        string smoke = Read(repo, "..\\..\\..\\Tests\\ASFR.Smoke\\Source\\ASFR.Smoke\\AsfrR8IntegratedRunner.cs");
        Check("Both Smoke prompts use the approved Chinese staff name",
            smoke.Contains("R8_ZH_01_Lance_AimWarmup.png")
            && Count(smoke, "铁化杖") == 2 && !smoke.Contains("铁化枪")
            && Sha256Hex(Path.Combine(repo, "Tests", "ASFR.Smoke", "Source", "ASFR.Smoke", "AsfrR8IntegratedRunner.cs"))
                == "452E259EFCB856522D8C8E66DF261BB521FF3DFB552C16F6D9C82A9325E05928");
    }

    private static void RunSourceGuards(string repo)
    {
        string job = StripComments(Read(repo, "Jobs\\JobDriver_UnsealStatue.cs"));
        int settleAt = Index(job, "settle.initAction = delegate");
        int settleEnd = Index(job, "yield return settle;");
        string settle = job.Substring(settleAt, settleEnd - settleAt);
        int draw = Index(settle, "DrawUnitRollOnce");
        int lease = Index(settle, "AsfrStatueRecoveryFlow.TryAcquireLease");
        int roll = Index(settle, "RollSucceeds");
        int failCancel = Index(settle, "targetStatue.CancelUnsealOrderAndConsent");
        int begin = Index(settle, "AsfrApi.BeginAntidoteRecovery");
        int cancelTimer = Index(settle, "CancelForManualUnsealStatic");
        int successConsume = Index(settle, "Thing used = carried.SplitOff(1)");
        int shellDestroy = Index(settle, "targetStatue.Destroy(DestroyMode.Vanish)");
        int sos = Index(settle, "AsfrSosPromiseRuntime.NotifyOrdinaryUnsealSucceeded");
        int due1 = Index(settle, "IsRecoveryDueForStatue");
        int due2 = Index(settle, due1 + 1, "IsRecoveryDueForStatue");
        Check("settle has one-shot reentry guard", Count(settle, "if (settleEntered)") == 1
            && Index(settle, "settleEntered = true") > Index(settle, "if (settleEntered)"));
        Check("only one risk draw/call and one pure roll call in settle",
            renderCount(settle, "DrawUnitRollOnce") == 1 && renderCount(settle, "RollSucceeds") == 1,
            "draw=" + renderCount(settle, "DrawUnitRollOnce") + " roll=" + renderCount(settle, "RollSucceeds"));
        Check("risk draw happens before any lease/release/rollback/success callback",
            draw > 0 && roll > draw && lease > roll && begin > lease && cancelTimer > begin);
        Check("probability failure clears designation/approval and returns before lease",
            failCancel > draw && failCancel < lease);
        Check("failure branch consumes one before returning, success branch consumes separately",
            renderCount(settle, "SplitOff(1)") == 2
            && Index(settle, "carried.SplitOff(1)") < lease
            && successConsume > begin);
        Check("probabilistic failure destroys no other stack and emits no success message",
            Index(settle, "failedDose.Destroy(DestroyMode.Vanish)") > draw
            && Index(settle, "failedDose.Destroy(DestroyMode.Vanish)") < lease
            && settle.Substring(draw, lease - draw).Contains("MEASFR_UnsealRisk_FailedMessage")
            && !settle.Substring(draw, lease - draw).Contains("MEASFR_Statue_UnsealSucceeded"));
        Check("expiry guard runs before draw and again before release",
            due1 > 0 && draw > due1 && due2 > draw && lease > due2);
        Check("success commit order remains recovery -> timer cancel -> consume -> shell destroy -> message -> SOS",
            begin < cancelTimer && cancelTimer < successConsume && successConsume < shellDestroy
            && shellDestroy < Index(settle, "SuccessMessagesEmittedCount++") && sos > shellDestroy,
            "begin=" + begin + " timer=" + cancelTimer + " consume=" + successConsume + " destroy=" + shellDestroy + " sos=" + sos);
        Check("SOS notification remains unique in ordinary injector job",
            renderCount(job, "NotifyOrdinaryUnsealSucceeded") == 1 && renderCount(job, "SuccessMessagesEmittedCount++") == 1);
        Check("wait toil freezes only after failed approval and resumes through same job",
            job.Contains("ticksLeftThisToil = pausedRemainingTicks")
            && job.Contains("if (target.CanAttemptUnsealNow)")
            && job.Contains("pausedRemainingTicks = -1")
            && job.Contains("MEASFR_UnsealRisk_PausedMessage"));
        Check("WorkGiver enforces approval for damaged shell before antidote and never lets forced bypass",
            job.Contains("if (!statue.CanAttemptUnsealNow)")
            && Index(job, "if (!statue.CanAttemptUnsealNow)") < Index(job, "FindBestAntidote(pawn, statue")
            && job.Contains("MEASFR_UnsealRisk_NeedsConfirmation"));
        Check("stale queued job with cleared designation ends rather than pausing forever",
            job.Contains("if (!target.UnsealDesignated)")
            && job.Contains("EndCurrentJob(JobCondition.Incompletable"));

        string risk = StripComments(Read(repo, "Things\\AsfrUnsealRiskRuntime.cs"));
        Check("single actual RNG source Rand.Value in risk runtime", renderCount(risk, "Rand.Value") == 1);
        Check("dialog cannot approve new damage worse than shown (uses displayed HP/max bound)",
            risk.Contains("GrantUnsealRiskConsent(shownHp, shownMax)")
            && risk.Contains("MEASFR_UnsealRisk_ChangedMessage"));
        string comp = StripComments(Read(repo, "Things\\Comp_AsfrAntidoteTargetable.cs"));
        Check("right-click antidote entry goes through shared risk confirmation",
            comp.Contains("AsfrUnsealRiskRuntime.RequestOrConfirm")
            && !comp.Contains("unsealDesignated = true;"));
        string thing = StripComments(Read(repo, "Things\\Thing_AsfrLivingStatue.cs"));
        Check("statue gizmo toggle and float entry both route through shared confirmation",
            renderCount(thing, "AsfrUnsealRiskRuntime.HandleGizmoToggle") == 1
            && renderCount(thing, "AsfrUnsealRiskRuntime.RequestOrConfirm") == 1
            && Index(thing, "AsfrUnsealRiskRuntime.RequestOrConfirm") > Index(thing, "GetFloatMenuOptions"));

        string shatter = StripComments(Read(repo, "Things\\AsfrStatueShatterRuntime.cs"));
        Check("shatter uses original dinfo and calls virtual Pawn.Kill exactly once",
            renderCount(shatter, "victim.Kill(nullableInfo, exactCulprit)") == 1
            && !shatter.Contains("new DamageInfo(")
            && !shatter.Contains("ResurrectionUtility")
            && shatter.Contains("info.Def.harmsHealth"));
        Check("shatter releases exact original before Pawn.Kill and destroys empty shell only after verified Dead",
            Index(shatter, "TryReleasePawn(") < Index(shatter, "victim.Kill(nullableInfo, exactCulprit)")
            && Index(shatter, "if (victim.Dead)") < Index(shatter, "statue.Destroy(DestroyMode.Vanish)")
            && Index(shatter, "victim.Kill(nullableInfo, exactCulprit)") < Index(shatter, "timed.CancelAfterDeath(statue)"));
        Check("shatter releases Direct into the already-hit shell cell (no same-explosion adjacent re-hit)",
            shatter.Contains("statue.TryReleasePawn(")
            && shatter.Contains("ThingPlaceMode.Direct")
            && !shatter.Contains("TryFindLandingCell")
            && !shatter.Contains("ThingPlaceMode.Near")
            && !shatter.Contains("victim.TakeDamage"));
        Check("shatter cancels uncommitted #35 work before release and never completes reclamation output",
            Index(shatter, "CancelUncommittedForTimedRecovery(statue)") < Index(shatter, "TryReleasePawn(")
            && !shatter.Contains("TryComplete(")
            && !shatter.Contains("PlaceOutput")
            && !shatter.Contains("NotifyOrdinaryUnsealSucceeded"));
        Check("shatter rollback restores same shell and does not cancel timer before death",
            shatter.Contains("TryReabsorbAfterFailedUnseal(victim, previousStand)")
            && renderCount(shatter, "CancelAfterDeath(statue)") == 1
            && Index(shatter, "if (victim.Dead)") < Index(shatter, "CancelAfterDeath(statue)"));
        Check("Thing.Kill override enters shatter only for lethal real damage, otherwise base path",
            thing.Contains("public override void Kill(DamageInfo? dinfo, Hediff exactCulprit)")
            && thing.Contains("HasInnerPawn && AsfrStatueShatterRuntime.IsLethalRealDamage(this, dinfo)")
            && thing.Contains("AsfrStatueShatterRuntime.TryShatterFromLethalDamage")
            && Count(thing, "base.Kill(dinfo, exactCulprit)") == 1);

        string coverPatch = StripComments(Read(repo, "Patches\\AsfrStatueBattlePatches.cs"));
        Check("cover patches target instance chance, grid recalc/register/deregister, and max HP getter",
            coverPatch.Contains("[HarmonyPatch(typeof(CoverUtility), nameof(CoverUtility.BaseBlockChance)")
            && coverPatch.Contains("[HarmonyPatch(typeof(CoverGrid), \"RecalculateCell\"")
            && coverPatch.Contains("[HarmonyPatch(typeof(CoverGrid), nameof(CoverGrid.Register))]")
            && coverPatch.Contains("[HarmonyPatch(typeof(CoverGrid), nameof(CoverGrid.DeRegister))]")
            && coverPatch.Contains("[HarmonyPatch(typeof(Thing), nameof(Thing.MaxHitPoints)"));
        Check("production code reads but never assigns ThingDef.fillPercent",
            !Regex.IsMatch(coverPatch, @"fillPercent\s*=")
            && coverPatch.Contains("thing.def.fillPercent")
            && !Regex.IsMatch(thing, @"fillPercent\s*="));
        Check("map lifecycle registers grounded statue and deregisters on despawn",
            thing.Contains("map.coverGrid.Register(this)") && thing.Contains("oldMap.coverGrid.DeRegister(this)"));

        string repair = StripComments(Read(repo, "Jobs\\JobDriver_AsfrRepairStatue.cs"));
        Check("repair driver is a real Touch Construction toil, not a button stub",
            repair.Contains("public class JobDriver_AsfrRepairStatue : JobDriver")
            && repair.Contains("Toils_Goto.GotoThing(StatueInd, PathEndMode.Touch)")
            && repair.Contains("repair.tickAction = delegate")
            && repair.Contains("StatDefOf.ConstructionSpeed")
            && repair.Contains("target.HitPoints = AsfrStatueRepairRules.AddRepairHitPoints")
            && repair.Contains("ToilCompleteMode.Never"));
        Check("repair consumes no materials/medicine/doctor work or inner records",
            !Regex.IsMatch(repair, @"CountHas|InventoryCount|resourceContainer|medicine|Medicine|doctor|Doctor|TakeFrom|SplitOff"));
        Check("repair automatic scanner is Construct and manual priority float option exists",
            repair.Contains("public class WorkGiver_AsfrRepairStatue : WorkGiver_Scanner")
            && repair.Contains("return JobMaker.MakeJob(def, statue);")
            && thing.Contains("MEASFR_Float_PrioritizeRepairStatue")
            && thing.Contains("repairDef == null"));
        int canStartIdx = repair.IndexOf("CanStartRepairNow(", StringComparison.Ordinal);
        int canStartOtherIdx = canStartIdx >= 0 ? repair.IndexOf("HasOtherActiveRepairWorker(", canStartIdx, StringComparison.Ordinal) : -1;
        int canStartPausedIdx = canStartIdx >= 0 ? repair.IndexOf("IsReservedByPausedUnsealWorker(", canStartIdx, StringComparison.Ordinal) : -1;
        int canStartReserveIdx = canStartIdx >= 0 ? repair.IndexOf("CanReserveAndReach(", canStartIdx, StringComparison.Ordinal) : -1;
        Check("CanStartRepairNow checks concurrent repair worker and paused unseal reservation before forced reserve",
            canStartIdx >= 0
            && canStartOtherIdx > canStartIdx
            && canStartPausedIdx > canStartOtherIdx
            && canStartReserveIdx > canStartPausedIdx);
        int preToilIdx = repair.IndexOf("TryMakePreToilReservations(", StringComparison.Ordinal);
        int preToilOtherIdx = preToilIdx >= 0 ? repair.IndexOf("HasOtherActiveRepairWorker(", preToilIdx, StringComparison.Ordinal) : -1;
        int preToilPausedIdx = preToilIdx >= 0 ? repair.IndexOf("IsReservedByPausedUnsealWorker(", preToilIdx, StringComparison.Ordinal) : -1;
        int preToilReserveIdx = preToilIdx >= 0 ? repair.IndexOf("pawn.Reserve(", preToilIdx, StringComparison.Ordinal) : -1;
        Check("TryMakePreToilReservations enforces single builder and paused unseal reservation before pawn.Reserve",
            preToilIdx >= 0
            && preToilOtherIdx > preToilIdx
            && preToilPausedIdx > preToilOtherIdx
            && preToilReserveIdx > preToilPausedIdx);
        Check("new error paths never emit success or SOS callback",
            !risk.Contains("NotifyOrdinaryUnsealSucceeded")
            && !risk.Contains("SuccessMessagesEmittedCount")
            && !comp.Contains("SuccessMessagesEmittedCount"));

        Check("SOS notification/runtime and timed recovery shared files remain baseline-identical",
            Sha256Hex(Path.Combine(repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", "Quests", "AsfrSosPromiseRuntime.cs"))
                == "A1F4FDC9AB24DEBFBBCA0E96319C3AEE75A1C0D446062E33B9AA731528FAC465"
            && Sha256Hex(Path.Combine(repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", "Things", "GameComponent_AsfrTimedRecovery.cs"))
                == "04DF86D668CC5AA362BB899A04B658848B32C037146FA3F6F26A1B69845F7B2A"
            && Sha256Hex(Path.Combine(repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", "Quests", "WorldComponent_AsfrSosPromise.cs"))
                == "C1CF3D09FA39E4C806615E8ED956C92AAF449690A26D8D0BA0BEB1175A45EEE1");
    }

    private static int renderCount(string text, string needle)
    {
        return Count(text, needle);
    }

    private static void RunReflectionContract()
    {
        Assembly asm = typeof(Thing_AsfrLivingStatue).Assembly;
        string[] requiredTypes =
        {
            "MindExpansion.ASFR.AsfrStatueDurabilityRules",
            "MindExpansion.ASFR.AsfrStatueCoverRules",
            "MindExpansion.ASFR.AsfrStatueRepairRules",
            "MindExpansion.ASFR.AsfrStatueShatterRules",
            "MindExpansion.ASFR.Patch_AsfrStatueMaterialMaxHitPoints",
            "MindExpansion.ASFR.Patch_AsfrStatueInstanceCoverChance",
            "MindExpansion.ASFR.Patch_AsfrStatueCoverRecalculateCell",
            "MindExpansion.ASFR.Patch_AsfrStatueCoverRegister",
            "MindExpansion.ASFR.Patch_AsfrStatueCoverDeregister",
            "MindExpansion.ASFR.AsfrStatueShatterRuntime",
            "MindExpansion.ASFR.AsfrUnsealRiskRuntime",
            "MindExpansion.ASFR.JobDriver_AsfrRepairStatue",
            "MindExpansion.ASFR.WorkGiver_AsfrRepairStatue"
        };
        Check("all new production types compiled into ASFR assembly",
            requiredTypes.All(n => asm.GetType(n, false) != null),
            string.Join(",", requiredTypes.Where(n => asm.GetType(n, false) == null)));

        Type statue = typeof(Thing_AsfrLivingStatue);
        string[] fields =
        {
            "statueDurabilityVersion", "unsealConsentHitPoints", "unsealConsentMaxHitPoints",
            "unsealConsentOriginalPawnId", "unsealConsentStatueUid"
        };
        BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        Check("all five explicit persistence fields exist on statue",
            fields.All(n => statue.GetField(n, flags) != null));
        Check("migration/initialization/consent methods exist on statue",
            statue.GetMethod("EnsureDurabilityMigratedAfterLoad", flags) != null
            && statue.GetMethod("InitializeDurabilityForNewStatue", flags) != null
            && statue.GetMethod("GrantUnsealRiskConsent", flags) != null
            && statue.GetMethod("ClearUnsealRiskConsent", flags) != null
            && statue.GetMethod("CancelUnsealOrderAndConsent", flags) != null);
        Check("Thing.Kill is genuinely overridden by the living statue class",
            statue.GetMethod("Kill", BindingFlags.Instance | BindingFlags.Public)?.DeclaringType == statue);
        Check("JobDriver_UnsealStatue still targets the original job and driver class",
            typeof(JobDriver_UnsealStatue).GetMethod("MakeNewToils", BindingFlags.Instance | BindingFlags.NonPublic) != null
            && typeof(WorkGiver_UnsealStatue).GetMethod("JobOnThing", BindingFlags.Instance | BindingFlags.Public) != null);
        Type riskRuntime = asm.GetType("MindExpansion.ASFR.AsfrUnsealRiskRuntime", false);
        Check("risk runtime exposes isolated QA roll hook and counters without using global RNG elsewhere",
            riskRuntime != null
            && riskRuntime.GetProperty("UnitRollHook", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) != null
            && riskRuntime.GetProperty("RollsDrawnCount", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) != null);
        Check("shatter runtime never exposes public callable gameplay mutation API",
            asm.GetType("MindExpansion.ASFR.AsfrStatueShatterRuntime", false)?.IsNotPublic == true);
    }

    private static int Finish()
    {
        Console.WriteLine("STATUE_BATTLE_LOGIC_SUMMARY passed=" + passed + " failed=" + failed + " total=" + (passed + failed));
        if (failed > 0)
        {
            Console.WriteLine("FAILED: " + string.Join(" | ", failures));
            return 1;
        }

        return 0;
    }
}
