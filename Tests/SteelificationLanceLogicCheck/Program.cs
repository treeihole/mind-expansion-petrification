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
using System.Xml.XPath;
using MindExpansion.ASFR;

// Offline R8 checks for DSH 38-3A: admission rules (preview/selection/warm-up
// share one rule), the single-use steelification transaction, attribution,
// three restricted sources, XML/localisation/texture integrity, and the R8
// hardening of the R7 ring pre-scan strip. This console never starts RimWorld.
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

    private static bool Near(double a, double b, double epsilon = 0.00001d)
    {
        return Math.Abs(a - b) <= epsilon;
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "Items", "Asfr_SteelificationLance.xml")))
            {
                return dir.FullName;
            }
        }

        dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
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

    private static string FieldValue(XElement e, string name)
    {
        XElement c = e.Element(name);
        return c != null ? c.Value.Trim() : null;
    }

    private static bool HasToken(string code, string token)
    {
        return Norm(code).Contains(Norm(token), StringComparison.Ordinal);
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

        Check("R8 repo root found", repo != null && Directory.Exists(repo), repo ?? "null");
        if (repo == null)
        {
            return Finish();
        }

        RunAdmissionRules(repo);
        RunDefAndLocalisation(repo);
        RunTexture(repo, rimworld);
        RunSourceIsolation(repo, rimworld);
        RunTransactionAndAttributionGuards(repo);
        RunR7StripAndBoundaryGuards(repo);
        return Finish();
    }

    private static int Finish()
    {
        Console.WriteLine("STEELIFICATION_LANCE_LOGIC_SUMMARY passed=" + passed + " failed=" + failed + " total=" + (passed + failed));
        if (failed > 0)
        {
            Console.WriteLine("FAILED: " + string.Join(" | ", failures));
        }

        return failed == 0 ? 0 : 1;
    }

    private static AsfrSteelificationTargetInput ValidTarget()
    {
        return new AsfrSteelificationTargetInput
        {
            CasterValid = true,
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

    private static void ExpectReject(string label, AsfrSteelificationTargetInput input, string expectedReason)
    {
        string reason;
        bool ok = AsfrSteelificationLanceRules.TryEvaluateTarget(input, out reason);
        Check(label, !ok && reason == expectedReason, "ok=" + ok + " reason=" + reason);
    }

    private static void RunAdmissionRules(string repo)
    {
        Check("lance DefName constant", AsfrSteelificationLanceRules.DefName == "MEASFR_SteelificationLance");
        Check("lance category is dedicated (not Artifacts/ApparelUtility)",
            AsfrSteelificationLanceRules.CategoryDefName == "MEASFR_SteelificationLanceCat");
        Check("trial range is 41.9", Near(AsfrSteelificationLanceRules.RangeCells, 41.9f));
        Check("trial warmup is 2.2 seconds", Near(AsfrSteelificationLanceRules.WarmupSeconds, 2.2f));
        Check("trial base value is 1500", Near(AsfrSteelificationLanceRules.MarketValue, 1500f));
        Check("one single charge", AsfrSteelificationLanceRules.MaxCharges == 1);
        Check("steel material constant", AsfrSteelificationLanceRules.SteelMaterialDefName == "MEASFR_Steel");
        Check("independent source key added without replacing old keys",
            AsfrSolidificationRules.SourceSteelificationLanceKey == "MEASFR_Source_SteelificationLance"
            && AsfrSolidificationRules.SourceRingKey == "MEASFR_Source_SolidificationRing"
            && AsfrSolidificationRules.SourceGrenadeKey == "MEASFR_Source_Grenade");
        Check("steel is an existing supported ASFR material", AsfrSolidificationRules.MaterialDefNames.Contains("MEASFR_Steel"));
        Check("regular grenade unchanged as marble source", AsfrSolidificationRules.GrenadeMaterialDefName == "MEASFR_Marble"
            && AsfrSolidificationRules.GrenadeDefName == "MEASFR_PetrifyingGrenade");
        Check("sealed severity remains exactly 1.00", Near(AsfrSolidificationRules.SealedSeverity, 1.0f));

        string reason;
        AsfrSteelificationTargetInput baseline = ValidTarget();
        Check("baseline eligible adult humanlike accepted", AsfrSteelificationLanceRules.TryEvaluateTarget(baseline, out reason) && reason == null, reason ?? "");

        AsfrSteelificationTargetInput zero = ValidTarget();
        zero.PsychicSensitivityIsZero = true;
        Check("zero psychic sensitivity still accepted (positive case)", AsfrSteelificationLanceRules.TryEvaluateTarget(zero, out reason), reason ?? "");

        AsfrSteelificationTargetInput x = ValidTarget();
        x.CasterValid = false;
        ExpectReject("reject invalid caster", x, AsfrSteelificationLanceRules.ReasonInvalidCaster);
        x = ValidTarget();
        x.HasPawnTarget = false;
        ExpectReject("reject non-pawn / missing target", x, AsfrSteelificationLanceRules.ReasonInvalidTarget);
        x = ValidTarget();
        x.IsSelf = true;
        ExpectReject("reject self", x, AsfrSteelificationLanceRules.ReasonSelf);
        x = ValidTarget();
        x.IsAlive = false;
        ExpectReject("reject dead/destroyed target", x, AsfrSteelificationLanceRules.ReasonNotAlive);
        x = ValidTarget();
        x.IsRecovering = true;
        ExpectReject("reject recovering target", x, AsfrSteelificationLanceRules.ReasonRecovering);
        x = ValidTarget();
        x.IsRecovering = true;
        x.HasExistingSolidification = true;
        ExpectReject("recovering precedence over already-solid", x, AsfrSteelificationLanceRules.ReasonRecovering);
        x = ValidTarget();
        x.HasExistingSolidification = true;
        ExpectReject("reject partial or full existing solidification", x, AsfrSteelificationLanceRules.ReasonAlreadySolidified);
        x = ValidTarget();
        x.HasMaterializedStatue = true;
        ExpectReject("reject already materialized statue", x, AsfrSteelificationLanceRules.ReasonAlreadySolidified);
        x = ValidTarget();
        x.IsSpawnedOnCasterMap = false;
        ExpectReject("reject off-map / other-map target", x, AsfrSteelificationLanceRules.ReasonOffMap);
        x = ValidTarget();
        x.IsEligibleAdultHuman = false;
        ExpectReject("8.6-R B: reject non-humanlike animal target", x, AsfrSteelificationLanceRules.ReasonNotEligibleAdultHuman);
        x = ValidTarget();
        x.IsEligibleAdultHuman = false;
        ExpectReject("8.6-R B: reject mechanoid target", x, AsfrSteelificationLanceRules.ReasonNotEligibleAdultHuman);
        x = ValidTarget();
        x.IsEligibleAdultHuman = true;
        string minorReason;
        Check("8.6-R B: accept living minor humanlike without age immunity", AsfrSteelificationLanceRules.TryEvaluateTarget(x, out minorReason) && minorReason == null);
        x = ValidTarget();
        x.IsSpawnedOnCasterMap = false;
        x.IsEligibleAdultHuman = false;
        ExpectReject("off-map precedence over eligibility", x, AsfrSteelificationLanceRules.ReasonOffMap);
        x = ValidTarget();
        x.IsDowned = true;
        ExpectReject("reject downed target", x, AsfrSteelificationLanceRules.ReasonDowned);
        x = ValidTarget();
        x.IsBoss = true;
        ExpectReject("reject boss target", x, AsfrSteelificationLanceRules.ReasonBoss);
        x = ValidTarget();
        x.IsDowned = true;
        x.IsBoss = true;
        ExpectReject("downed precedence over boss", x, AsfrSteelificationLanceRules.ReasonDowned);

        // Negative values for nullable / numeric robustness: the pure value rule accepts none of these.
        x = ValidTarget();
        ExpectReject("reject missing caster even if target otherwise valid", new AsfrSteelificationTargetInput { HasPawnTarget = true, IsAlive = true, IsSpawnedOnCasterMap = true, IsEligibleAdultHuman = true }, AsfrSteelificationLanceRules.ReasonInvalidCaster);

        // Source-rule constants and boundaries.
        Check("source constants: only the two exotic trader defs and ancient temple are named",
            AsfrSteelificationLanceSourceRules.CaravanExoticTraderDefName == "Caravan_Outlander_Exotic"
            && AsfrSteelificationLanceSourceRules.OrbitalExoticTraderDefName == "Orbital_Exotic"
            && AsfrSteelificationLanceSourceRules.AncientTempleThingSetDefName == "MapGen_AncientTempleContents");
        Check("temple rule boundaries: 0 yes, 0.0399 yes, 0.04 no", AsfrSteelificationLanceSourceRules.ShouldOfferTempleLance(0f)
            && AsfrSteelificationLanceSourceRules.ShouldOfferTempleLance(0.0399f)
            && !AsfrSteelificationLanceSourceRules.ShouldOfferTempleLance(0.04f));
        Check("temple rule rejects negative/NaN/Infinity/1",
            !AsfrSteelificationLanceSourceRules.ShouldOfferTempleLance(-0.001f)
            && !AsfrSteelificationLanceSourceRules.ShouldOfferTempleLance(float.NaN)
            && !AsfrSteelificationLanceSourceRules.ShouldOfferTempleLance(float.PositiveInfinity)
            && !AsfrSteelificationLanceSourceRules.ShouldOfferTempleLance(float.NegativeInfinity)
            && !AsfrSteelificationLanceSourceRules.ShouldOfferTempleLance(1f));
        Check("quest rule boundary budget 3000 and roll 0.04",
            AsfrSteelificationLanceSourceRules.IsQuestRewardBudgetEligible(3000f, false)
            && !AsfrSteelificationLanceSourceRules.IsQuestRewardBudgetEligible(2999.999f, false)
            && AsfrSteelificationLanceSourceRules.ShouldInjectQuestReward(3000f, false, 0f)
            && AsfrSteelificationLanceSourceRules.ShouldInjectQuestReward(3000f, false, 0.0399f)
            && !AsfrSteelificationLanceSourceRules.ShouldInjectQuestReward(3000f, false, 0.04f)
            && !AsfrSteelificationLanceSourceRules.ShouldInjectQuestReward(3000f, false, 0.5f));
        Check("quest rule rejects disallowed / NaN / infinite budget / invalid roll",
            !AsfrSteelificationLanceSourceRules.ShouldInjectQuestReward(5000f, true, 0f)
            && !AsfrSteelificationLanceSourceRules.IsQuestRewardBudgetEligible(float.NaN, false)
            && !AsfrSteelificationLanceSourceRules.IsQuestRewardBudgetEligible(float.PositiveInfinity, false)
            && !AsfrSteelificationLanceSourceRules.ShouldInjectQuestReward(5000f, false, float.NaN)
            && !AsfrSteelificationLanceSourceRules.ShouldInjectQuestReward(5000f, false, -0.01f));
        Check("quest budget trim reserves exactly 1500 and never goes negative",
            Near(AsfrSteelificationLanceSourceRules.TrimQuestRewardBudget(3000f), 1500f)
            && Near(AsfrSteelificationLanceSourceRules.TrimQuestRewardBudget(4500f), 3000f)
            && Near(AsfrSteelificationLanceSourceRules.TrimQuestRewardBudget(1000f), 0f));
        Check("trim + reserved value equals original budget at boundary",
            Near(AsfrSteelificationLanceSourceRules.TrimQuestRewardBudget(3000f) + AsfrSteelificationLanceSourceRules.QuestRewardReservedValue, 3000f));
        Check("vanilla negative SingleDef countRange probability: -24..1 = 1/26",
            Near(AsfrSteelificationLanceSourceRules.PositiveRollChance(-24, 1), 1.0 / 26.0)
            && Near(AsfrSteelificationLanceSourceRules.TradeAppearanceChance, 1.0 / 26.0));
        Check("positive-roll helper: -3..1 = 1/5, 0..1 = 1/2, 2..4 = 1, inverted = 0",
            Near(AsfrSteelificationLanceSourceRules.PositiveRollChance(-3, 1), 0.2)
            && Near(AsfrSteelificationLanceSourceRules.PositiveRollChance(0, 1), 0.5)
            && Near(AsfrSteelificationLanceSourceRules.PositiveRollChance(2, 4), 1.0)
            && Near(AsfrSteelificationLanceSourceRules.PositiveRollChance(4, 2), 0.0));
        Check("trade countRange constants are -24~1", AsfrSteelificationLanceSourceRules.CaravanExoticCountRange == "-24~1"
            && AsfrSteelificationLanceSourceRules.OrbitalExoticCountRange == "-24~1");

        // The pure rule itself must not read psychic sensitivity (zero and non-zero both accepted).
        AsfrSteelificationTargetInput nonzero = ValidTarget();
        Check("non-zero psychic sensitivity also accepted", AsfrSteelificationLanceRules.TryEvaluateTarget(nonzero, out reason));
    }

    private static XDocument LoadDef(string repo, string relative)
    {
        return XDocument.Load(DefPath(repo, relative));
    }

    private static Dictionary<string, string> LoadLanguage(string repo, string lang)
    {
        XDocument doc = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Languages", lang, "Keyed", "Asfr_Keys.xml"));
        Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement e in doc.Root.Elements())
        {
            map[e.Name.LocalName] = e.Value;
        }

        return map;
    }

    private static void RunDefAndLocalisation(string repo)
    {
        string defXml = File.ReadAllText(DefPath(repo, "Items/Asfr_SteelificationLance.xml"));
        XDocument doc = XDocument.Parse(defXml);
        Check("new def XML parses with root Defs", doc.Root != null && doc.Root.Name.LocalName == "Defs");
        List<XElement> cats = doc.Root.Elements("ThingCategoryDef").ToList();
        Check("one dedicated ThingCategoryDef with Root parent and localised label",
            cats.Count == 1
            && cats[0].Element("defName")?.Value == AsfrSteelificationLanceRules.CategoryDefName
            && cats[0].Element("parent")?.Value == "Root"
            && cats[0].Element("label")?.Value == "MEASFR_Category_SteelificationLance_Label");
        List<XElement> thingDefs = doc.Root.Elements("ThingDef").ToList();
        Check("exactly one lance ThingDef", thingDefs.Count == 1);
        XElement lance = thingDefs.FirstOrDefault(e => e.Element("defName")?.Value == AsfrSteelificationLanceRules.DefName);
        Check("lance ThingDef present with ApparelNoQualityBase parent",
            lance != null && lance.Attribute("ParentName")?.Value == "ApparelNoQualityBase");
        if (lance == null)
        {
            return;
        }

        Check("generateAllowChance=0 keeps random pawn apparel generation out",
            FieldValue(lance, "generateAllowChance") == "0");
        Check("no shared tradeTags / thingSetMakerTags / recipeMaker / recipes",
            lance.Element("tradeTags") == null
            && lance.Element("thingSetMakerTags") == null
            && lance.Element("recipeMaker") == null
            && lance.Element("recipes") == null);
        Check("thin shared tags absent: no Artifact trade tag or Artifacts category",
            !lance.Descendants("li").Any(e => e.Value.Trim() == "Artifact" || e.Value.Trim() == "Artifacts")
            && !defXml.Contains("<tradeTags>") && !defXml.Contains("<thingSetMakerTags>"));
        Check("thingCategories contains only the dedicated category",
            lance.Element("thingCategories") != null
            && lance.Element("thingCategories").Elements("li").Select(e => e.Value.Trim()).SequenceEqual(new[] { AsfrSteelificationLanceRules.CategoryDefName }));
        Check("techLevel is Archotech artifact; smelt/burn disabled",
            FieldValue(lance, "techLevel") == "Archotech"
            && FieldValue(lance, "smeltable") == "false"
            && FieldValue(lance, "burnableByRecipe") == "false");
        XElement stats = lance.Element("statBases");
        Check("statBases: MarketValue=1500, Mass=0.5, EquipDelay=1, MaxHitPoints=80",
            stats != null && FieldValue(stats, "MarketValue") == "1500"
            && FieldValue(stats, "Mass") == "0.5"
            && FieldValue(stats, "EquipDelay") == "1"
            && FieldValue(stats, "MaxHitPoints") == "80");
        XElement apparel = lance.Element("apparel");
        Check("apparel: waist / belt only, not nudity clothing, no wear damage",
            apparel != null
            && apparel.Element("bodyPartGroups")?.Elements("li").Select(e => e.Value.Trim()).SequenceEqual(new[] { "Waist" }) == true
            && apparel.Element("layers")?.Elements("li").Select(e => e.Value.Trim()).SequenceEqual(new[] { "Belt" }) == true
            && FieldValue(apparel, "countsAsClothingForNudity") == "false"
            && FieldValue(apparel, "wearPerDay") == "0"
            && FieldValue(apparel, "careIfDamaged") == "false");
        string texPath = "Things/Item/Equipment/MEASFR_SteelificationLance/MEASFR_SteelificationLance";
        Check("graphic and worn graphic use the new texture path",
            FieldValue(lance.Element("graphicData"), "texPath") == texPath
            && FieldValue(lance.Element("graphicData"), "graphicClass") == "Graphic_Single"
            && FieldValue(lance.Element("graphicData"), "drawSize") == "0.92"
            && FieldValue(apparel, "wornGraphicPath") == texPath
            && FieldValue(apparel.Element("wornGraphicData"), "renderUtilityAsPack") == "true");
        Check("verb list contains exactly one manually cast target-effect verb",
            lance.Element("verbs")?.Elements("li").Count() == 1);
        XElement verb = lance.Element("verbs").Elements("li").First();
        Check("verb class is the ASFR verb (not vanilla Verb_CastTargetEffectLances)",
            FieldValue(verb, "verbClass") == AsfrSteelificationLanceRules.VerbClassName);
        Check("verb is manual, targetable, standard command, range 41.9, warmup 2.2",
            FieldValue(verb, "hasStandardCommand") == "true"
            && FieldValue(verb, "targetable") == "true"
            && FieldValue(verb, "onlyManualCast") == "True"
            && FieldValue(verb, "range") == "41.9"
            && FieldValue(verb, "warmupTime") == "2.2");
        Check("verb has localised label and invalidTargetPawn and no defaultProjectile",
            FieldValue(verb, "label") == "MEASFR_Lance_Verb_Label"
            && FieldValue(verb, "invalidTargetPawn") == "MEASFR_Lance_InvalidTargetPawn"
            && verb.Element("defaultProjectile") == null);
        XElement tp = verb.Element("targetParams");
        Check("targetParams: no buildings, no downed; no canTargetLocations override",
            tp != null && FieldValue(tp, "canTargetBuildings") == "false"
            && FieldValue(tp, "neverTargetIncapacitated") == "true"
            && tp.Element("canTargetLocations") == null
            && tp.Element("canTargetSelf") == null
            && !tp.Elements().Any(e => e.Value.Trim() == "true" && e.Name.LocalName == "onlyTargetIncapacitatedPawns"));
        Check("line of sight is not disabled on the verb",
            FieldValue(verb, "requireLineOfSight") == null || FieldValue(verb, "requireLineOfSight") != "false");
        List<XElement> comps = lance.Element("comps")?.Elements("li").ToList() ?? new List<XElement>();
        Check("exactly two comps: reloadable charge owner and vanilla goodwill impact", comps.Count == 2);
        XElement reload = comps.FirstOrDefault(e => e.Attribute("Class")?.Value == "CompProperties_ApparelReloadable");
        Check("charge comp: maxCharges=1, destroyOnEmpty, hotkey, chargeNoun, no undrafted gizmo",
            reload != null && FieldValue(reload, "maxCharges") == "1"
            && FieldValue(reload, "destroyOnEmpty") == "true"
            && FieldValue(reload, "hotKey") == "Misc4"
            && FieldValue(reload, "chargeNoun") == "charge"
            && FieldValue(reload, "displayGizmoWhileUndrafted") == "false");
        Check("no ammoDef / replenish / reload ticks on the comp (no resupply path)",
            reload != null && reload.Element("ammoDef") == null
            && reload.Element("replenishAfterCooldown") == null
            && reload.Element("baseReloadTicks") == null
            && reload.Element("ammoCountToRefill") == null);
        XElement goodwill = comps.FirstOrDefault(e => e.Attribute("Class")?.Value == "CompProperties_TargetEffect_GoodwillImpact");
        Check("only target-effect comp is vanilla GoodwillImpact -200", goodwill != null && FieldValue(goodwill, "goodwillImpact") == "-200");
        string allComps = string.Join("|", comps.Select(e => e.Attribute("Class")?.Value + ":" + e.Element("compClass")?.Value));
        Check("no PsychicShock / BrainDamageChance / psychic sensitivity comp anywhere",
            !allComps.Contains("PsychicShock") && !allComps.Contains("BrainDamage") && !allComps.Contains("PsychicSensitivity")
            && !defXml.Contains("CompTargetEffect_PsychicShock") && !defXml.Contains("BrainDamageChance"));
        Check("no forced AI / drafting bypass comps like Pawn_JobTracker/JobGiver",
            !allComps.Contains("JobGiver") && !allComps.Contains("Harmony"));

        // No recipe or other Defs reference the lance (only its own new Def file).
        string defsDir = Path.Combine(repo, "MindExpansion_ASFR", "Defs");
        List<string> otherHits = new List<string>();
        foreach (string f in Directory.GetFiles(defsDir, "*.xml", SearchOption.AllDirectories))
        {
            if (Path.GetFullPath(f).Equals(Path.GetFullPath(DefPath(repo, "Items/Asfr_SteelificationLance.xml")), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (File.ReadAllText(f).Contains(AsfrSteelificationLanceRules.DefName))
            {
                otherHits.Add(Path.GetFileName(f));
            }
        }

        Check("no other ASFR Defs XML mentions the lance (no recipe/ingredient/other def leak)", otherHits.Count == 0, string.Join(",", otherHits));
        XDocument allDefsCheck = new XDocument();
        bool anyRecipe = false;
        foreach (string f in Directory.GetFiles(defsDir, "*.xml", SearchOption.AllDirectories))
        {
            XDocument d = XDocument.Load(f);
            if (d.Root.Elements("RecipeDef").Any(r => r.ToString().Contains(AsfrSteelificationLanceRules.DefName)))
            {
                anyRecipe = true;
            }
        }

        Check("no RecipeDef in ASFR mentions the lance", !anyRecipe);

        Dictionary<string, string> en = LoadLanguage(repo, "English");
        Dictionary<string, string> zh = LoadLanguage(repo, "ChineseSimplified");
        Check("bilingual key sets are identical and both 564 keys (V2 temp petrification keys added)",
            en.Count == 564 && zh.Count == 564
            && en.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(zh.Keys.OrderBy(k => k, StringComparer.Ordinal)),
            "en=" + en.Count + " zh=" + zh.Count);
        string[] requiredKeys =
        {
            "MEASFR_Item_SteelificationLance_Label", "MEASFR_Item_SteelificationLance_Desc",
            "MEASFR_Lance_Verb_Label", "MEASFR_Lance_InvalidTargetPawn", "MEASFR_Category_SteelificationLance_Label",
            "MEASFR_Source_SteelificationLance", "MEASFR_Lance_Message_Hit", "MEASFR_Lance_Message_Rejected",
            AsfrSteelificationLanceRules.ReasonInvalidCaster, AsfrSteelificationLanceRules.ReasonInvalidTarget,
            AsfrSteelificationLanceRules.ReasonSelf, AsfrSteelificationLanceRules.ReasonNotAlive,
            AsfrSteelificationLanceRules.ReasonOffMap, AsfrSteelificationLanceRules.ReasonNotEligibleAdultHuman,
            AsfrSteelificationLanceRules.ReasonDowned, AsfrSteelificationLanceRules.ReasonBoss,
            AsfrSteelificationLanceRules.ReasonAlreadySolidified, AsfrSteelificationLanceRules.ReasonRecovering,
            AsfrSteelificationLanceRules.ReasonBusy, AsfrSteelificationLanceRules.ReasonNoCharge,
            AsfrSteelificationLanceRules.ReasonNoSafePlacement, AsfrSteelificationLanceRules.ReasonInternalFailure,
            AsfrRingRules.ReasonStripForbiddenGear, AsfrRingRules.ReasonStripFailed
        };
        Check("all 24 new EN keys present and non-empty", requiredKeys.All(k => en.ContainsKey(k) && !string.IsNullOrWhiteSpace(en[k])));
        Check("all 24 new ZH keys present and non-empty", requiredKeys.All(k => zh.ContainsKey(k) && !string.IsNullOrWhiteSpace(zh[k])));
        Check("English description states effect, range, warmup, antidote, limits, zero sensitivity, no brain shock",
            en["MEASFR_Item_SteelificationLance_Desc"].Contains("41.9")
            && en["MEASFR_Item_SteelificationLance_Desc"].Contains("2.2")
            && en["MEASFR_Item_SteelificationLance_Desc"].Contains("resonance antidote")
            && en["MEASFR_Item_SteelificationLance_Desc"].Contains("zero psychic sensitivity")
            && en["MEASFR_Item_SteelificationLance_Desc"].Contains("brain damage")
            && en["MEASFR_Item_SteelificationLance_Desc"].Contains("psychic shock")
            && en["MEASFR_Item_SteelificationLance_Desc"].Contains("permanently sealed as a steel statue")
            && en["MEASFR_Item_SteelificationLance_Desc"].Contains("non-hostile faction"));
        Check("Chinese description states effect, range, warmup, antidote, limits, zero sensitivity, no brain shock",
            zh["MEASFR_Item_SteelificationLance_Desc"].Contains("41.9")
            && zh["MEASFR_Item_SteelificationLance_Desc"].Contains("2.2")
            && zh["MEASFR_Item_SteelificationLance_Desc"].Contains("谐振解封针剂")
            && zh["MEASFR_Item_SteelificationLance_Desc"].Contains("心灵敏感度为零")
            && zh["MEASFR_Item_SteelificationLance_Desc"].Contains("脑损伤")
            && zh["MEASFR_Item_SteelificationLance_Desc"].Contains("心灵休克")
            && zh["MEASFR_Item_SteelificationLance_Desc"].Contains("永久封存为钢铁雕像")
            && zh["MEASFR_Item_SteelificationLance_Desc"].Contains("非敌对派系"));
        Check("source labels localised (source key is not shown raw)", en["MEASFR_Source_SteelificationLance"].Length > 0
            && zh["MEASFR_Source_SteelificationLance"].Length > 0
            && en["MEASFR_Source_SteelificationLance"] != "MEASFR_Source_SteelificationLance"
            && zh["MEASFR_Source_SteelificationLance"] != "MEASFR_Source_SteelificationLance");
        Check("hit message mentions spent lance in both languages",
            en["MEASFR_Lance_Message_Hit"].Contains("spent") && zh["MEASFR_Lance_Message_Hit"].Contains("耗尽"));
        string rules = Source(repo, "Combat/AsfrSteelificationLanceRules.cs");
        HashSet<string> referencedKeys = new HashSet<string>(
            Regex.Matches(rules, "\"(MEASFR_(?:Lance_Reason_[A-Za-z]+|Lance_Message_[A-Za-z]+))\"")
                .Cast<Match>().Select(m => m.Groups[1].Value));
        Check("every reason/message constant in the rules source exists in both languages",
            referencedKeys.Count >= 16 && referencedKeys.All(k => en.ContainsKey(k) && zh.ContainsKey(k)),
            "keys=" + referencedKeys.Count);
        string bootstrap = Source(repo, "AsfrBootstrap.cs");
        Check("bootstrap localises the lance def, category, verb label and invalidTargetPawn",
            bootstrap.Contains("AsfrSteelificationLanceRules.DefName")
            && bootstrap.Contains("\"MEASFR_Item_SteelificationLance_Label\"")
            && bootstrap.Contains("\"MEASFR_Item_SteelificationLance_Desc\"")
            && bootstrap.Contains("AsfrSteelificationLanceRules.CategoryDefName")
            && bootstrap.Contains("\"MEASFR_Lance_Verb_Label\"")
            && bootstrap.Contains("\"MEASFR_Lance_InvalidTargetPawn\""));
    }

    private static bool InspectPng(
        byte[] bytes,
        out int width, out int height, out int bitDepth, out int colorType,
        out int minAlpha, out int maxAlpha, out int transparentPixels, out int opaquePixels,
        out double averageChannelSpread)
    {
        width = height = bitDepth = colorType = minAlpha = maxAlpha = transparentPixels = opaquePixels = 0;
        averageChannelSpread = 0d;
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

        const int bpp = 4;
        int stride = checked(width * bpp);
        if (raw.Length != checked((stride + 1) * height)) return false;
        byte[] prev = new byte[stride];
        byte[] cur = new byte[stride];
        minAlpha = 255;
        maxAlpha = 0;
        double spreadSum = 0d;
        for (int y = 0; y < height; y++)
        {
            int source = y * (stride + 1);
            int filter = raw[source++];
            for (int xx = 0; xx < stride; xx++)
            {
                int rawByte = raw[source + xx];
                int left = xx >= bpp ? cur[xx - bpp] : 0;
                int up = prev[xx];
                int upLeft = xx >= bpp ? prev[xx - bpp] : 0;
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

                cur[xx] = (byte)(value & 0xFF);
            }

            for (int xx = 0; xx < stride; xx += 4)
            {
                int alpha = cur[xx + 3];
                if (alpha < minAlpha) minAlpha = alpha;
                if (alpha > maxAlpha) maxAlpha = alpha;
                if (alpha < 255) transparentPixels++;
                if (alpha >= 200)
                {
                    opaquePixels++;
                    int r = cur[xx];
                    int g = cur[xx + 1];
                    int b = cur[xx + 2];
                    spreadSum += Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                }
            }

            byte[] swap = prev;
            prev = cur;
            cur = swap;
        }

        averageChannelSpread = opaquePixels > 0 ? spreadSum / opaquePixels : 0d;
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

    private static void RunTexture(string repo, string rimworld)
    {
        string path = Path.Combine(repo, "MindExpansion_ASFR", "Textures", "Things", "Item", "Equipment",
            "MEASFR_SteelificationLance", "MEASFR_SteelificationLance.png");
        Check("lance PNG deployed at its texPath", File.Exists(path));
        if (!File.Exists(path)) return;
        byte[] bytes = File.ReadAllBytes(path);
        string sha = Convert.ToHexString(SHA256.HashData(bytes));
        Check("lance PNG SHA-256 locked to reviewed original asset",
            string.Equals(sha, "A807EE0630A83B360DF496E87711B6AB2071616C90EB85E442C41F70E8DBA70D", StringComparison.OrdinalIgnoreCase), sha);
        int w, h, depth, type, minA, maxA, transparent, opaque;
        double spread;
        bool ok = InspectPng(bytes, out w, out h, out depth, out type, out minA, out maxA, out transparent, out opaque, out spread);
        Check("lance PNG is 256x256 RGBA8 with real transparency and opaque pixels",
            ok && w == 256 && h == 256 && depth == 8 && type == 6 && minA == 0 && maxA == 255
            && transparent > 1000 && opaque > 1000,
            "ok=" + ok + " " + w + "x" + h + " depth=" + depth + " type=" + type + " alpha=" + minA + ".." + maxA + " transparent=" + transparent + " opaque=" + opaque);
        Check("lance PNG is predominantly neutral grey steel (average channel spread < 40)",
            ok && spread < 40d, "avgSpread=" + spread.ToString("F2", CultureInfo.InvariantCulture));
        Check("lance PNG is non-trivial (compressed payload > 4000 bytes)", bytes.Length > 4000, "bytes=" + bytes.Length);
        if (!string.IsNullOrEmpty(rimworld))
        {
            string artifactDir = Path.Combine(rimworld, "Data", "Core", "Textures", "Things", "Item", "Artifact");
            bool identicalToVanilla = false;
            if (Directory.Exists(artifactDir))
            {
                foreach (string f in Directory.GetFiles(artifactDir, "*.png", SearchOption.AllDirectories))
                {
                    if (string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), sha, StringComparison.OrdinalIgnoreCase))
                    {
                        identicalToVanilla = true;
                        break;
                    }
                }
            }

            Check("lance PNG is not byte-identical to any vanilla artifact texture", !identicalToVanilla);
            Check("Core 1.6.4871 Assembly-CSharp present for reference", File.Exists(Path.Combine(rimworld, "RimWorldWin64_Data", "Managed", "Assembly-CSharp.dll")));
        }
        else
        {
            Check("RimWorldDir available for vanilla comparison", false, "RimWorldDir is empty");
        }
    }

    private static void RunSourceIsolation(string repo, string rimworld)
    {
        string patchPath = Path.Combine(repo, "MindExpansion_ASFR", "Patches", "Asfr_SteelificationLanceSources.xml");
        Check("source patch XML exists", File.Exists(patchPath));
        XDocument patch = XDocument.Load(patchPath);
        List<XElement> ops = patch.Root.Elements("Operation").ToList();
        Check("patch has exactly three conditional operations", ops.Count == 3 && ops.All(o => o.Attribute("Class")?.Value == "PatchOperationConditional"));
        List<XElement> nomatch = ops.Select(o => o.Element("nomatch")).ToList();
        List<XElement> xpaths = nomatch.Select(n => n.Element("xpath")).ToList();
        Check("trader xpaths target exactly Caravan_Outlander_Exotic and Orbital_Exotic stockGenerators",
            xpaths.Count(x => x != null && x.Value.Contains("/stockGenerators")) == 2
            && xpaths.Any(x => x.Value == "Defs/TraderKindDef[defName=\"Caravan_Outlander_Exotic\"]/stockGenerators")
            && xpaths.Any(x => x.Value == "Defs/TraderKindDef[defName=\"Orbital_Exotic\"]/stockGenerators")
            && !xpaths.Any(x => x.Value.Contains("Base_Outlander_Standard") || x.Value.Contains("Caravan_Outlander_BulkGoods")
                || x.Value.Contains("Caravan_Outlander_CombatSupplier") || x.Value.Contains("Visitor") || x.Value.Contains("Orbital_PirateMerchant")));
        XElement templeAdd = nomatch.FirstOrDefault(n => n.Element("xpath")?.Value.Contains("MapGen_AncientTempleContents") == true);
        Check("temple operation targets only MapGen_AncientTempleContents root/options",
            templeAdd != null && templeAdd.Element("xpath").Value == "Defs/ThingSetMakerDef[defName=\"MapGen_AncientTempleContents\"]/root/options");
        Check("patch contains no modification of Reward_ItemsStandard or shared tags",
            !ops.Any(o => o.ToString().Contains("Reward_ItemsStandard"))
            && !patch.Root.ToString().Contains("StockGenerator_Tag")
            && !patch.Root.ToString().Contains("<tradeTag>"));
        foreach (XElement nm in nomatch.Where(n => n.Element("xpath")?.Value.Contains("/stockGenerators") == true))
        {
            XElement value = nm.Element("value");
            List<XElement> lis = value?.Elements("li").ToList() ?? new List<XElement>();
            string trader = Regex.Match(nm.Element("xpath").Value, "defName=\"([^\"]+)\"").Groups[1].Value;
            Check("trader " + trader + ": one SingleDef generator only, countRange -24~1",
                lis.Count == 1 && lis[0].Attribute("Class")?.Value == "StockGenerator_SingleDef"
                && lis[0].Element("thingDef")?.Value == AsfrSteelificationLanceRules.DefName
                && lis[0].Element("countRange")?.Value == AsfrSteelificationLanceSourceRules.CaravanExoticCountRange);
        }

        XElement tvalue = templeAdd?.Element("value");
        XElement topt = tvalue?.Element("li");
        Check("temple option: chance 0.04, ThingSetMaker_Count, fixed one exact lance, countRange 1~1",
            topt != null && topt.Element("chance")?.Value == "0.04"
            && topt.Element("thingSetMaker")?.Attribute("Class")?.Value == "ThingSetMaker_Count"
            && topt.Element("thingSetMaker").Element("fixedParams").Element("filter").Element("thingDefs").Elements("li").Select(e => e.Value.Trim()).SequenceEqual(new[] { AsfrSteelificationLanceRules.DefName })
            && topt.Element("thingSetMaker").Element("fixedParams").Element("countRange")?.Value == "1~1"
            && topt.Element("thingSetMaker").Element("fixedParams").Element("filter").Descendants("categories").Count() == 0);

        if (string.IsNullOrEmpty(rimworld))
        {
            Check("RimWorldDir required for real-def patch simulation", false);
            return;
        }

        string coreDefs = Path.Combine(rimworld, "Data", "Core", "Defs");
        Check("Core 1.6.4871 Defs available", Directory.Exists(coreDefs));
        if (!Directory.Exists(coreDefs)) return;

        // --- load all vanilla trader kinds and simulate our two additions ----
        Dictionary<string, XElement> traders = new Dictionary<string, XElement>(StringComparer.Ordinal);
        List<XDocument> traderDocs = new List<XDocument>();
        foreach (string f in Directory.GetFiles(Path.Combine(coreDefs, "TraderKindDefs"), "*.xml"))
        {
            XDocument d = XDocument.Load(f);
            traderDocs.Add(d);
            foreach (XElement td in d.Root.Elements("TraderKindDef"))
            {
                string name = td.Element("defName")?.Value;
                if (!string.IsNullOrEmpty(name)) traders[name] = td;
            }
        }

        Func<XElement, int> directLanceGenerators = td => td.Element("stockGenerators") == null
            ? 0
            : td.Element("stockGenerators").Elements("li").Count(li => li.Element("thingDef")?.Value == AsfrSteelificationLanceRules.DefName);
        Check("vanilla baseline: no trader sells the lance before patching",
            traders.Count > 10 && traders.Values.All(td => directLanceGenerators(td) == 0), "traders=" + traders.Count);
        foreach (XElement nm in nomatch.Where(n => n.Element("xpath")?.Value.Contains("/stockGenerators") == true))
        {
            string trader = Regex.Match(nm.Element("xpath").Value, "defName=\"([^\"]+)\"").Groups[1].Value;
            traders[trader].Element("stockGenerators").Add(new XElement(nm.Element("value").Element("li")));
        }

        Check("after patch exactly two explicit exotic trader kinds carry the lance; no other trader does",
            traders.Values.Count(td => directLanceGenerators(td) > 0) == 2
            && directLanceGenerators(traders["Caravan_Outlander_Exotic"]) == 1
            && directLanceGenerators(traders["Orbital_Exotic"]) == 1
            && traders.Where(kv => kv.Key != "Caravan_Outlander_Exotic" && kv.Key != "Orbital_Exotic").All(kv => directLanceGenerators(kv.Value) == 0));
        // Re-running the conditional on the modified tree finds the node, so no duplicate would be added.
        XDocument modifiedTraderDoc = XDocument.Parse(traders["Caravan_Outlander_Exotic"].Document.ToString());
        Check("trader conditional finds its added generator on second evaluation (idempotent)",
            modifiedTraderDoc.XPathSelectElements("//TraderKindDef[defName=\"Caravan_Outlander_Exotic\"]/stockGenerators/li[thingDef=\"MEASFR_SteelificationLance\"]").Any());
        // No trade tag generator can pick the lance: item has no tradeTags at all.
        XElement lance = LoadDef(repo, "Items/Asfr_SteelificationLance.xml").Root.Elements("ThingDef").First(e => e.Element("defName")?.Value == AsfrSteelificationLanceRules.DefName);
        Check("no tradeTags means StockGenerator_Tag (Artifact/Apparel/etc.) cannot select the lance",
            lance.Element("tradeTags") == null
            && traders.Values.SelectMany(td => td.Element("stockGenerators")?.Elements("li") ?? Enumerable.Empty<XElement>())
                .Where(li => li.Attribute("Class")?.Value == "StockGenerator_Tag")
                .All(li => li.ToString().Contains("MEASFR_SteelificationLance") == false));

        // Vanilla quest/reward/generic pools contain no reference before our isolated quest hook.
        string rewardXml = File.ReadAllText(Path.Combine(coreDefs, "ThingSetMakerDefs", "ThingSetMakers_Reward.xml"));
        Check("shared Reward_ItemsStandard XML remains vanilla (no lance in reward pool)",
            !rewardXml.Contains(AsfrSteelificationLanceRules.DefName)
            && rewardXml.Contains("<defName>Reward_ItemsStandard</defName>"));
        string mapGenXml = File.ReadAllText(Path.Combine(coreDefs, "ThingSetMakerDefs", "ThingSetMakers_MapGen.xml"));
        Check("vanilla mapgen pools do not contain the lance before our temple patch", !mapGenXml.Contains(AsfrSteelificationLanceRules.DefName));

        // --- simulated ancient-temple addition on real vanilla Defs ----------
        XDocument mapGen = XDocument.Parse(mapGenXml);
        XElement temple = mapGen.Root.Elements("ThingSetMakerDef").First(d => d.Element("defName")?.Value == AsfrSteelificationLanceSourceRules.AncientTempleThingSetDefName);
        Check("MapGen_AncientTempleContents root is ThingSetMaker_Sum", temple.Element("root")?.Attribute("Class")?.Value == "ThingSetMaker_Sum");
        int before = temple.Descendants("li").Count(e => e.Value.Trim() == AsfrSteelificationLanceRules.DefName);
        temple.Element("root").Element("options").Add(new XElement(topt));
        Check("after temple patch exactly one thingDefs entry for the lance exists in the designated temple pool",
            before == 0 && temple.Descendants("li").Count(e => e.Value.Trim() == AsfrSteelificationLanceRules.DefName) == 1);
        XDocument modifiedTempleDoc = XDocument.Parse(temple.Document.ToString());
        Check("temple conditional finds its added option on second evaluation (idempotent)",
            modifiedTempleDoc.XPathSelectElements("//ThingSetMakerDef[defName=\"MapGen_AncientTempleContents\"]/root/options/li[thingSetMaker/fixedParams/filter/thingDefs/li=\"MEASFR_SteelificationLance\"]").Any());
        Check("temple patch never touches any other ThingSetMakerDef",
            !ops.Any(o => o.Element("nomatch")?.Element("xpath")?.Value.Contains("ThingSetMakerDef[defName=\"Reward") == true));

        // All vanilla Core Defs XML: only our own def file/patch may introduce it; Core has zero occurrences.
        int vanillaHits = 0;
        foreach (string f in Directory.GetFiles(coreDefs, "*.xml", SearchOption.AllDirectories))
        {
            if (File.ReadAllText(f).Contains(AsfrSteelificationLanceRules.DefName)) vanillaHits++;
        }

        Check("vanilla Core Defs XML has zero occurrences of MEASFR_SteelificationLance", vanillaHits == 0, "hits=" + vanillaHits);

        // --- quest reward Harmony patch source checks ------------------------
        string questPatch = StripComments(Source(repo, "Patches/AsfrSteelificationLanceSourcePatches.cs"));
        string questNorm = Norm(questPatch);
        Check("quest Harmony patch targets exactly Reward_Items.InitFromValue",
            questNorm.Contains("[HarmonyPatch(typeof(Reward_Items), nameof(Reward_Items.InitFromValue))]")
            && Regex.Matches(questNorm, "\\[HarmonyPatch\\(").Count == 1
            && !questNorm.Contains("HarmonyPatch(typeof(ThingSetMaker"));
        Check("quest prefix/postfix signatures carry rewardValue/parms/out state/valueActuallyUsed",
            questNorm.Contains("[HarmonyPrefix]") && questNorm.Contains("[HarmonyPostfix]")
            && questNorm.Contains("ref float rewardValue") && questNorm.Contains("RewardsGeneratorParams parms")
            && questNorm.Contains("out bool __state") && questNorm.Contains("ref float valueActuallyUsed"));
        Check("quest prefix checks disallowed defs + budget eligibility before rolling",
            questNorm.Contains("parms.disallowedThingDefs != null") && questNorm.Contains("Contains(lanceDef)")
            && questNorm.Contains("IsQuestRewardBudgetEligible(") && questNorm.Contains("ShouldInjectQuestReward(")
            && questNorm.Contains("TrimQuestRewardBudget(rewardValue)")
            && questNorm.Contains("__state = true"));
        Check("quest postfix appends one Thing to ItemsListForReading and syncs valueActuallyUsed",
            questNorm.Contains("Thing lance = ThingMaker.MakeThing(lanceDef, null);")
            && questNorm.Contains("__instance.ItemsListForReading.Add(lance);")
            && questNorm.Contains("valueActuallyUsed = __instance.TotalMarketValue;"));
        Check("quest hook has no code path touching shared pools, mapgen, drop pods, traders or incidents",
            !questNorm.Contains("Reward_ItemsStandard") && !questNorm.Contains("LayoutWorkerComplex")
            && !questNorm.Contains("SpawnRoomRewards") && !questNorm.Contains("PeaceTalks")
            && !questNorm.Contains("ThingSetMakerDef") && !questNorm.Contains("DropPod")
            && !questNorm.Contains("Incident") && !questNorm.Contains("StockGenerator")
            && !questNorm.Contains("PawnApparelGenerator"));
        Check("quest hook fails closed when def missing; exceptions logged and state reset",
            questNorm.Contains("if (__instance == null) { return; }")
            && questNorm.Contains("GetNamedSilentFail( AsfrSteelificationLanceRules.DefName)")
            && questNorm.Contains("if (lanceDef == null) { return; }")
            && questNorm.Contains("catch (Exception ex)") && questNorm.Contains("__state = false;"));

        // No generic generation tags / recipes that other systems could see.
        Check("lance has no thingSetMakerTags, so RewardStandard* / generic thing-set tags never select it",
            lance.Element("thingSetMakerTags") == null);
        Check("lance has no recipeMaker and no RecipeDef; crafting is closed", lance.Element("recipeMaker") == null && !anyRecipeInAsfrDefs(defsDir(repo)));

        // No normal random-drop, opening-kit, visitor-gift or generic-loot source is patched by DSH.
        string allNewPatchText = Norm(StripComments(File.ReadAllText(patchPath) + "\n" + questPatch));
        Check("new source code never references DropPod / Incident / visitor gift / starting kit / PawnApparelGenerator",
            !allNewPatchText.Contains("DropPod") && !allNewPatchText.Contains("IncidentDef")
            && !allNewPatchText.Contains("VisitorGift") && !allNewPatchText.Contains("StartingApparel")
            && !allNewPatchText.Contains("StockGenerator_Buy"));
    }

    private static string defsDir(string repo)
    {
        return Path.Combine(repo, "MindExpansion_ASFR", "Defs");
    }

    private static bool anyRecipeInAsfrDefs(string dir)
    {
        foreach (string f in Directory.GetFiles(dir, "*.xml", SearchOption.AllDirectories))
        {
            XDocument d = XDocument.Load(f);
            if (d.Root.Elements("RecipeDef").Any(r => r.ToString().Contains(AsfrSteelificationLanceRules.DefName)))
            {
                return true;
            }
        }

        return false;
    }

    private static void RunTransactionAndAttributionGuards(string repo)
    {
        string serviceRaw = Source(repo, "Combat/AsfrSteelificationLanceService.cs");
        string service = StripComments(serviceRaw);
        string s = Norm(service);
        string verbRaw = Source(repo, "Combat/Verb_AsfrSteelificationLance.cs");
        string verb = Norm(StripComments(verbRaw));
        string rulesRaw = Source(repo, "Combat/AsfrSteelificationLanceRules.cs");
        string rules = Norm(StripComments(rulesRaw));
        string apiRaw = Source(repo, "AsfrApi.cs");
        string api = Norm(apiRaw);
        string hediff = Norm(Source(repo, "Hediffs/Hediff_AsfrSolidification.cs"));
        string migration = Norm(Source(repo, "Things/GameComponent_AsfrMigration.cs"));

        int setSuppress = s.IndexOf("SuppressMaterializationForPawnId = pawnId;", StringComparison.Ordinal);
        int stage = s.IndexOf("TryStageSteelificationLanceSolidification(", StringComparison.Ordinal);
        int restore = s.IndexOf("SuppressMaterializationForPawnId = priorSuppress;", stage, StringComparison.Ordinal);
        int materialize = s.IndexOf("TryMaterializePawn(", StringComparison.Ordinal);
        int lastRestore = s.LastIndexOf("SuppressMaterializationForPawnId = priorSuppress;", StringComparison.Ordinal);
        Check("suppression is set only around staging, restored strictly before TryMaterializePawn, finally restores too",
            setSuppress >= 0 && stage > setSuppress && restore > stage && materialize > restore && lastRestore > materialize,
            "set=" + setSuppress + " stage=" + stage + " restore=" + restore + " materialize=" + materialize + " finally=" + lastRestore);
        int finallyPos = s.LastIndexOf("finally", StringComparison.Ordinal);
        Check("outer finally still encloses suppression restore and target guard exit",
            finallyPos > materialize && s.Contains("AsfrSteelificationLanceCastGuard.Exit(pawnId);")
            && lastRestore > finallyPos);

        Check("materialization uses the normal path without override map/cell/ring",
            s.Contains("TryMaterializePawn( target, out created )")
            || s.Contains("TryMaterializePawn( target, out created);"));
        Check("exact original commit requires InnerPawn==target, OriginalPawnId and Spawned",
            s.Contains("ReferenceEquals(holder.InnerPawn, target)")
            && s.Contains("holder.OriginalPawnId == pawnId")
            && s.Contains("holder.HasInnerPawn")
            && s.Contains("holder.Spawned"));
        int exactCheck = s.IndexOf("bool exactOriginal", StringComparison.Ordinal);
        int commit = s.IndexOf("AsfrApi.CommitSteelificationLanceSolidification(", StringComparison.Ordinal);
        Check("unique commit call occurs only after exact-original/holder verification",
            exactCheck >= 0 && commit > exactCheck);
        Check("recovery-custody double-failure fallback accepts only the exact statue owner and is recorded",
            s.Contains("TryGetStatueForPawn(target, out held)") && s.Contains("heldInPersistentStatue = true")
            && s.Contains("LastRecoveryCustodyFallback = heldInPersistentStatue;"));
        Check("no placement failure leaves half solidification: rollback only when not materialized",
            s.Contains("if (!Thing_AsfrLivingStatue.IsPawnMaterialized(target)) { AsfrApi.RollbackStagedSolidification(target, solid); }")
            && s.Contains("return Reject(AsfrSteelificationLanceRules.ReasonNoSafePlacement);"));
        Check("exception path rolls back staged hediff only if not committed and not materialized",
            s.Contains("if (staged && !committed && target != null && !Thing_AsfrLivingStatue.IsPawnMaterialized(target)) { AsfrApi.RollbackStagedSolidification(target, solid); }"));
        Check("commit happens before LastCommitted/CommittedCount diagnostics are set",
            commit >= 0 && s.LastIndexOf("LastCommitted = true;", StringComparison.Ordinal) > commit
            && s.LastIndexOf("CommittedCount++;", StringComparison.Ordinal) > commit);
        Check("service catches staging and materialization exceptions without swallowing global AI",
            Regex.Matches(s, "catch \\(Exception ex\\)").Count >= 3 && !s.Contains("JobGiver") && !s.Contains("Pawn_JobTracker"));
        Check("service has a per-target reentrancy guard (HashSet TryEnter/Exit)",
            service.Contains("HashSet<int> ActiveTargetPawnIds") && s.Contains("TryEnter(pawnId)")
            && s.Contains("AsfrSteelificationLanceCastGuard.Exit(pawnId);")
            && s.Contains("return Reject(AsfrSteelificationLanceRules.ReasonBusy);"));
        Check("service re-validates the shared live rule before staging",
            s.Contains("AsfrSteelificationLanceRules.TryEvaluateLiveTarget(") && s.Contains("ReasonNoCharge"));
        Check("no ring timer, joy reward, entertainment or ring strip is invoked by the gun path",
            !s.Contains("GameComponent_AsfrTimedRecovery") && !s.Contains("ScheduleFor")
            && !s.Contains("Need_Joy") && !s.Contains("GainJoy") && !s.Contains("joyGranted")
            && !s.Contains("StripBeforeRingScan") && !s.Contains("TryStrip("));

        // --- Verb: single decide-then-consume order ---------------------------
        Check("verb overrides CanHitTarget, CanHitTargetFrom, ValidateTarget, OnGUI and TryCastShot",
            verb.Contains("public override bool CanHitTarget(LocalTargetInfo targ)")
            && verb.Contains("public override bool CanHitTargetFrom(IntVec3 root, LocalTargetInfo targ)")
            && verb.Contains("public override bool ValidateTarget(LocalTargetInfo target, bool showMessages)")
            && verb.Contains("public override void OnGUI(LocalTargetInfo target)")
            && verb.Contains("protected override bool TryCastShot()"));
        Check("verb never calls vanilla Verb_CastTargetEffect.TryCastShot (no unconditional UsedOnce)",
            !verb.Contains("base.TryCastShot(") && !verb.Contains("base.UsedOnce") && !verb.Contains("DoEffectOn(caster, targetThing)"));
        Check("all preview/selection/warm-up/final paths call the same IsEligibleTarget -> TryEvaluateLiveTarget",
            Regex.Matches(verb, "IsEligibleTarget\\(").Count >= 6
            && verb.Contains("AsfrSteelificationLanceRules.TryEvaluateLiveTarget(")
            && verb.Contains("verbProps.targetParams.CanTarget("));
        Check("CanHitTarget / CanHitTargetFrom / ValidateTarget still call vanilla base after ASFR rule",
            verb.Contains("return base.CanHitTarget(targ);")
            && verb.Contains("return base.CanHitTargetFrom(root, targ);")
            && verb.Contains("return base.ValidateTarget(target, showMessages);"));
        Check("TryCastShot rechecks eligibility + ValidateTarget + CanHitTarget + remaining charge before commit",
            verb.Contains("!IsEligibleTarget(targetInfo, out reasonKey) || !ValidateTarget(targetInfo, true) || !CanHitTarget(targetInfo)")
            && verb.Contains("reloadable == null || reloadable.RemainingCharges <= 0"));
        int exec = verb.IndexOf("AsfrSteelificationLanceService.TryExecute(", StringComparison.Ordinal);
        int committedCheck = verb.IndexOf("if (!committed)", StringComparison.Ordinal);
        int consumeCall = verb.IndexOf("ConsumeSpentEquipment(equipment);", StringComparison.Ordinal);
        int postEffects = verb.IndexOf("RunPostCommitEffects(postEffects, caster, target);", StringComparison.Ordinal);
        int notifyHit = verb.IndexOf("NotifyHit(caster, target, statue);", StringComparison.Ordinal);
        Check("only order is TryExecute -> confirmed -> ConsumeSpentEquipment -> post effects -> hit message",
            exec >= 0 && committedCheck > exec && consumeCall > committedCheck && postEffects > consumeCall && notifyHit > postEffects,
            "exec=" + exec + " check=" + committedCheck + " consume=" + consumeCall + " effects=" + postEffects + " notify=" + notifyHit);
        Check("post effects are only run after commit and only captured components are invoked",
            verb.Contains("List<CompTargetEffect> postEffects = new List<CompTargetEffect>();")
            && verb.Contains("equipment.GetComps<CompTargetEffect>()")
            && verb.Contains("effects[i].DoEffectOn(caster, target);"));
        Check("consumption uses CompApparelReloadable.UsedOnce and falls back to destroying the exact item once",
            verb.Contains("reloadable.UsedOnce();") && verb.Contains("equipment.Destroy(DestroyMode.Vanish);")
            && verb.Contains("AsfrSteelificationLanceDiagnostics.LastChargeConsumedCount++;"));
        Check("Verb reentrancy guard and finally reset exist",
            verb.Contains("if (castInProgress)") && verb.Contains("castInProgress = false;")
            && verb.Contains("finally { castInProgress = false; }"));
        Check("Verb has no psychic sensitivity / brain damage / shock code",
            !Norm(StripComments(rulesRaw)).Contains("GetStatValue( PsychicSensitivity")
            && !Norm(StripComments(rulesRaw)).Contains("CompTargetEffect_PsychicShock")
            && !Norm(StripComments(rulesRaw)).Contains("BrainDamageChance"));
        Check("Verb catches post-commit reporting faults and returns true (cannot retry for a second statue)",
            verb.Contains("Steelification lance post-commit handling threw") && verb.Contains("return true;"));

        // --- AsfrApi staged path ---------------------------------------------
        string apiNoComments = Norm(StripComments(apiRaw));
        int newStage = apiNoComments.IndexOf("TryStageSteelificationLanceSolidification(", StringComparison.Ordinal);
        int newApply = apiNoComments.IndexOf("applied = Apply(", newStage, StringComparison.Ordinal);
        int newGuardEnter = apiNoComments.IndexOf("AsfrRingStagingGuard.Enter(pawn.thingIDNumber)", newStage, StringComparison.Ordinal);
        int newGuardExit = apiNoComments.IndexOf("AsfrRingStagingGuard.Exit(priorStagingGuard);", newStage, StringComparison.Ordinal);
        Check("gun staging uses the same narrow guard only around Apply and exits in finally",
            newGuardEnter > newStage && newApply > newGuardEnter && newGuardExit > newApply);
        Check("gun staging reuses Apply with MEASFR_Steel, SealedSeverity, own source key, no overwrite, caster actor, deferred commit",
            apiNoComments.Contains("AsfrSteelificationLanceRules.SteelMaterialDefName, AsfrSolidificationRules.SealedSeverity, AsfrSolidificationRules.SourceSteelificationLanceKey, false, sourceActor, deferSealCommit: true")
            && !apiNoComments.Substring(newStage, Math.Min(apiNoComments.Length - newStage, 5000)).Contains("overwriteExisting: true"));
        Check("8.6-R B: gun staging uses IsOrdinaryHumanSolidificationSubject (rejects animal/mech, no age immunity) and checks existing hediff before Apply",
            apiNoComments.Substring(newStage, Math.Min(apiNoComments.Length - newStage, 1200)).Contains("!AsfrAnimalRules.IsOrdinaryHumanSolidificationSubject(pawn)")
            && apiNoComments.Contains("GetFirstHediffOfDef(def, false)")
            && apiNoComments.Contains("ReasonRecovering") && apiNoComments.Contains("ReasonAlreadySolidified"));
        Dictionary<string, string> zhRc2 = LoadLanguage(repo, "ChineseSimplified");
        Dictionary<string, string> enRc2 = LoadLanguage(repo, "English");
        Check("8.6-R B: lance live rules adapter uses IsOrdinaryHumanSolidificationSubject and physical reason copy no longer claims adult-only",
            Norm(StripComments(rulesRaw)).Contains("AsfrAnimalRules.IsOrdinaryHumanSolidificationSubject(pawn)")
            && !zhRc2[AsfrSteelificationLanceRules.ReasonNotEligibleAdultHuman].Contains("成年")
            && !enRc2[AsfrSteelificationLanceRules.ReasonNotEligibleAdultHuman].Contains("adult"));
        Check("gun staging validates fully sealed, steel material and own source key after Apply",
            apiNoComments.Contains("!solid.IsFullySealed") && apiNoComments.Contains("solid.SourceKey != AsfrSolidificationRules.SourceSteelificationLanceKey")
            && apiNoComments.Contains("solid.MaterialDefName != AsfrSteelificationLanceRules.SteelMaterialDefName"));
        Check("AsfrApi exposes generic rollback for gun and keeps ring rollback/commit API unchanged",
            apiNoComments.Contains("internal static void RollbackStagedSolidification(")
            && apiNoComments.Contains("internal static void RollbackStagedRingSolidification(")
            && apiNoComments.Contains("internal static void CommitRingSolidification("));
        Check("gun commit calls the same deferred seal commit + history + symptom notification, no timer/joy",
            apiNoComments.Contains("solid.CommitDeferredRingSeal(AsfrSolidificationRules.CurrentTick);")
            && apiNoComments.Contains("pawn.records.Increment(history);")
            && apiNoComments.Contains("NotifySymptomStateChanged(pawn);"));
        Check("actual source actor is recorded from ApplyCore and persisted with sourceKey",
            apiNoComments.Contains("solid.RecordSourceActor(sourceActor);")
            && hediff.Contains("sourceActorPawnId = actor.thingIDNumber;")
            && hediff.Contains("sourceActorName = actor.LabelShort")
            && hediff.Contains("Scribe_Values.Look(ref sourceActorPawnId")
            && hediff.Contains("Scribe_Values.Look(ref sourceActorName")
            && hediff.Contains("Scribe_Values.Look(ref sourceKey"));
        Check("new source key is an independent key, not ring/grenade/debug/other",
            apiNoComments.Contains("SourceSteelificationLanceKey")
            && AsfrSolidificationRules.SourceSteelificationLanceKey != AsfrSolidificationRules.SourceRingKey
            && AsfrSolidificationRules.SourceSteelificationLanceKey != AsfrSolidificationRules.SourceGrenadeKey
            && AsfrSolidificationRules.SourceSteelificationLanceKey != AsfrSolidificationRules.SourceDebugKey);
        Check("statue TryAcceptPawn copies the solid's material and sourceKey (not a hardcoded ring key)",
            migration.Contains("statue.TryAcceptPawn(pawn, solid.MaterialDefName, solid.SourceKey, locationLabel)")
            && Norm(Source(repo, "Things/Thing_AsfrLivingStatue.cs")).Contains("sourceKey = string.IsNullOrEmpty(srcKey) ? AsfrSolidificationRules.SourceOtherKey : srcKey;"));
        int acceptAt = migration.IndexOf("statue.TryAcceptPawn(pawn,", StringComparison.Ordinal);
        int gearPlanAt = migration.IndexOf("statue.InitializeGearReleasePlan(pawn);", StringComparison.Ordinal);
        int placeAt = migration.IndexOf("GenPlace.TryPlaceThing(statue", StringComparison.Ordinal);
        int releaseAt = placeAt >= 0
            ? migration.IndexOf("statue.NotifyMaterializationPlacedOnMap();", placeAt, StringComparison.Ordinal)
            : -1;
        Check("normal gear release plan is initialized after exact TryAcceptPawn and released after placement",
            acceptAt >= 0 && gearPlanAt > acceptAt && placeAt > gearPlanAt && releaseAt > placeAt,
            "accept=" + acceptAt + " ledger=" + gearPlanAt + " place=" + placeAt + " release=" + releaseAt);
        Check("ordinary grenade path isolated from steelification lance (V2 temporary petrification)",
            !Norm(Source(repo, "Combat/Projectile_AsfrPetrifyingGrenade.cs")).Contains("SteelificationLance")
            && Norm(Source(repo, "Combat/Projectile_AsfrPetrifyingGrenade.cs")).Contains("AsfrTempPetrificationRules"));
        Check("no global cancellation added: ASFR patches only skip MakeDowned for exact staging guard and StartJob for materialized pawn",
            Norm(Source(repo, "Patches/AsfrRingStagingPatches.cs")).Contains("AsfrRingStagingGuard.IsActiveFor(")
            && !Norm(Source(repo, "Patches/AsfrRingStagingPatches.cs")).Contains("MakeDowned\", Prefix"));
        Check("new Harmony code only adds the quest reward hook (no AI/save/electricity suffocator)",
            Regex.Matches(Norm(StripComments(Source(repo, "Patches/AsfrSteelificationLanceSourcePatches.cs"))), "\\[HarmonyPatch\\(").Count == 1
            && !verb.Contains("HarmonyPatch") && !service.Contains("HarmonyPatch"));
    }

    private static void RunR7StripAndBoundaryGuards(string repo)
    {
        string jobRaw = Source(repo, "Jobs/JobDriver_UseSolidificationRing.cs");
        string job = Norm(StripComments(jobRaw));
        string building = Norm(StripComments(Source(repo, "Buildings/Building_AsfrSolidificationRing.cs")));
        string stripRaw = Source(repo, "Rings/AsfrRingStripService.cs");
        string strip = Norm(StripComments(stripRaw));
        string ringRules = Norm(StripComments(Source(repo, "Rings/AsfrRingRules.cs")));

        Check("old unsafe strip methods are gone from the ring job",
            !job.Contains("StripBeforeRingScan") && !job.Contains("FindStripDropCellOutsideRing"));
        Check("ring enter calls hardened AsfrRingStripService.TryStrip before scan; failure cancels with reason and ends job",
            job.Contains("AsfrRingStripService.TryStrip(pawn, ring, out stripReason, out strippedCount)")
            && job.Contains("if (!AsfrRingStripService.TryStrip(")
            && job.Contains("AsfrRingRules.ReasonStripFailed")
            && job.Contains("ring.CancelActiveRequest(") && job.Contains("EndJobWith(JobCondition.Incompletable);"));
        int enterStrip = job.IndexOf("AsfrRingStripService.TryStrip(", StringComparison.Ordinal);
        int workToil = job.IndexOf("ToilMaker.MakeToil(\"AsfrRingWork\")", StringComparison.Ordinal);
        Check("strip happens in enter before work toil is even created; no fallback to scan",
            enterStrip > 0 && workToil > enterStrip && job.Contains("return;"));
        Check("TryRequestFrom runs strip preflight before willingness (prefer preflight at request time)",
            building.Contains("AsfrRingRuntime.TryPreflightGear(requester, Map, workCell, out reasonKey)")
            && building.Contains("AsfrRingStripService.TryPreflight(requester, this, out reasonKey)")
            && building.IndexOf("AsfrRingStripService.TryPreflight(requester, this, out reasonKey)", StringComparison.Ordinal)
                < building.IndexOf("AsfrRingRuntime.TryEvaluateWillingness(", StringComparison.Ordinal));
        Check("ValidateForApproach rechecks strip preflight continuously (environment/locked gear changes cancel)",
            building.IndexOf("if (!AsfrRingStripService.TryPreflight(requester, this, out reasonKey))", StringComparison.Ordinal)
                > building.IndexOf("if (!AsfrRingRuntime.IsFootprintOpen(this, requester, out reasonKey))", StringComparison.Ordinal)
            && building.IndexOf("if (!AsfrRingStripService.TryPreflight(requester, this, out reasonKey))", StringComparison.Ordinal)
                < building.IndexOf("internal bool ValidateForWork(", StringComparison.Ordinal));
        Check("strip service searches 4.5 radius, rejects footprint, unwalkable, fogged, edifice and non-filth occupants",
            strip.Contains("DropSearchRadius = 4.5f")
            && strip.Contains("!c.InBounds(map) || footprint.Contains(c)")
            && strip.Contains("!c.Standable(map) || c.Fogged(map) || c.GetEdifice(map) != null")
            && strip.Contains("HasNonFilthOccupant(map, c)")
            && strip.Contains("t is Filth"));
        Check("strip finder never returns pawn/root/fallback cell", !strip.Contains("return fallback;") && !strip.Contains("return origin;"));
        int preflightStart = strip.IndexOf("internal static bool TryPreflight(", StringComparison.Ordinal);
        int stripStart = strip.IndexOf("internal static bool TryStrip(", StringComparison.Ordinal);
        string preflightBody = preflightStart >= 0 && stripStart > preflightStart
            ? strip.Substring(preflightStart, stripStart - preflightStart) : string.Empty;
        Check("preflight itself drops nothing and destroys nothing",
            preflightBody.Length > 0 && !preflightBody.Contains("TryDrop") && !preflightBody.Contains("SetForbidden")
            && !preflightBody.Contains("Destroy") && !preflightBody.Contains("Spawn("));
        Check("preflight explicitly rejects locked apparel and destroyOnDrop gear before any drop",
            preflightBody.Contains("pawn.apparel.IsLocked(ap)") && preflightBody.Contains("destroyOnDrop")
            && preflightBody.Contains("AsfrRingRules.ReasonStripForbiddenGear"));
        Check("preflight returns NoGearDropCell when no clean outside cell; no fallback",
            preflightBody.Contains("ReasonNoGearDropCell") && preflightBody.Contains("TryFindDropCell(map, footprint, pawn.Position, out dropCell)"));
        Check("actual strip uses ThingOwner.Direct on apparel/equipment (not Near fallback into ring)",
            strip.Contains("ThingOwner<Apparel> owner = pawn.apparel.GetDirectlyHeldThings() as ThingOwner<Apparel>")
            && strip.Contains("ThingOwner<ThingWithComps> owner = pawn.equipment.GetDirectlyHeldThings() as ThingOwner<ThingWithComps>")
            && Regex.Matches(strip, "ThingPlaceMode.Direct").Count >= 2
            && !strip.Contains("pawn.apparel.TryDrop(") && !strip.Contains("pawn.equipment.TryDropEquipment("));
        Check("every dropped item is verified unique/spawned/on same map/outside footprint",
            strip.Contains("private static bool IsValidDroppedOriginal(Thing dropped, Map map, CellRect footprint)")
            && strip.Contains("dropped.Spawned") && strip.Contains("dropped.Map == map") && strip.Contains("!footprint.Contains(dropped.Position)")
            && strip.Contains("if (!IsValidDroppedOriginal(dropped, map, footprint))"));
        Check("strip failure returns StripFailed immediately; already dropped originals are never destroyed/re-created",
            strip.Contains("reasonKey = AsfrRingRules.ReasonStripFailed;") && strip.Contains("return false;")
            && !strip.Contains(".Destroy(") && !strip.Contains("ThingMaker.MakeThing") && !strip.Contains("GenSpawn.Spawn"));
        Check("strip does not re-spawn or re-drop after success; final ownership check enforces equipped lists empty",
            strip.Contains("SnapshotWornApparel(pawn).Count > 0 || SnapshotEquipment(pawn).Count > 0")
            && strip.Contains("SetAllGraphicsDirty()"));
        Check("no re-equip/re-drop of already landed gear: strip reads only live worn/equipment lists and a pawn with none is a preflight no-op",
            strip.Contains("pawn.apparel.WornApparel")
            && strip.Contains("pawn.equipment.AllEquipmentListForReading")
            && strip.Contains("if (worn.Count == 0 && equipment.Count == 0) { return true; }")
            && !strip.Contains("Despawn") && !strip.Contains("RecordGearRelease") && !strip.Contains(".InnerPawn"));
        Check("new ring reasons are distinct localised keys",
            AsfrRingRules.ReasonStripForbiddenGear == "MEASFR_Ring_Reason_StripForbiddenGear"
            && AsfrRingRules.ReasonStripFailed == "MEASFR_Ring_Reason_StripFailed"
            && ringRules.Contains("ReasonStripForbiddenGear") && ringRules.Contains("ReasonStripFailed"));

        // R7 accepted behaviour must remain in place.
        Check("work setup still pins original Pawn to ring.Rotation.Opposite and keeps progress bar offset -0.85",
            job.Contains("pawn.Rotation = ring.Rotation.Opposite;")
            && job.Contains("-0.85f")
            && !job.Contains("FaceTarget(job.GetTarget(RingInd))"));
        Check("600-tick unique commit invariants remain: in-flight guard at start, set after validation, cleared in finally",
            building.Contains("if (requestCommitInProgress) { return false; }")
            && building.Contains("requestCommitInProgress = true;")
            && building.Contains("activeRequest = null;")
            && building.Contains("finally { requestCommitInProgress = false;")
            && building.Contains("GameComponent_AsfrMigration.SuppressMaterializationForPawnId = priorSuppress;"));
        Check("599 still validates identity/position/workCell and power/support/hostility before commit",
            building.Contains("requester.Position != request.workCell")
            && building.Contains("if (!ValidateForWork(requester, sequence, out reasonKey))")
            && building.Contains("TryValidateRingMaterializationCell(")
            && building.Contains("AsfrRingRules.ReasonNotEnoughWork")
            && building.Contains("if (!AsfrRingRuntime.ValidateSite(this, out reasonKey, requester))")
            && building.Contains("TryGetHardEligibilityReason(requester, out reasonKey)"));
        Check("pure 599 boundary still reaches exactly 600 on the next effective tick only",
            AsfrRingRules.AdvanceEffectiveWork(598, 1) == 599 && AsfrRingRules.AdvanceEffectiveWork(599, 1) == 600
            && AsfrRingRules.AdvanceEffectiveWork(599, 0) == 599 && AsfrRingRules.AdvanceEffectiveWork(600, 5) == 600);
        Check("R7 narrow MakeDowned staging prefix remains exact-pawn only (not global AI/health)",
            Norm(Source(repo, "Patches/AsfrRingStagingPatches.cs")).Contains("AsfrRingStagingGuard.IsActiveFor(")
            && Norm(Source(repo, "Rings/AsfrRingStagingGuard.cs")).Contains("pawn.thingIDNumber == ActivePawnId")
            && Norm(Source(repo, "Rings/AsfrRingStagingGuard.cs")).Contains("ActivePawnId = previous;"));
        Check("gun path itself does not install any additional MakeDowned/StartJob Harmony patch",
            !Norm(StripComments(Source(repo, "Combat/Verb_AsfrSteelificationLance.cs"))).Contains("HarmonyPatch")
            && !Norm(StripComments(Source(repo, "Combat/AsfrSteelificationLanceService.cs"))).Contains("MakeDowned")
            && !Norm(StripComments(Source(repo, "Combat/AsfrSteelificationLanceService.cs"))).Contains("StartJob"));
    }
}
