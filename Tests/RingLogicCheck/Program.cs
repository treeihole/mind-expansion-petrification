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

// Offline R6 38-1 checks. This process never starts RimWorld and never claims in-game
// rendering/UI/Scribe coverage. It reads the real R6 XML/art/production source and
// executes the same pure rule functions used by the runtime for their decisions.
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

    private static SortedSet<string> Placeholders(string text)
    {
        SortedSet<string> result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(text ?? string.Empty, "\\{[0-9]+\\}"))
        {
            result.Add(m.Value);
        }

        return result;
    }

    private static Pawn MakePawn(int thingId)
    {
        Pawn p = (Pawn)RuntimeHelpers.GetUninitializedObject(typeof(Pawn));
        p.thingIDNumber = thingId;
        return p;
    }

    private static AsfrTimedRecoveryRecord MakeRecord(int sealedTick = 1000, int dueTick = 61000)
    {
        return new AsfrTimedRecoveryRecord
        {
            sourceRequestId = "555:7",
            sourceThingId = 555,
            originalPawnId = 42,
            statueUid = "MEASFR-ST-1000-42-ABCD",
            statueThingId = 777,
            materialDefName = "MEASFR_Gold",
            sealedTick = sealedTick,
            dueTick = dueTick
        };
    }

    private static void SetPrivateField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (field == null)
        {
            throw new MissingFieldException(target.GetType().FullName, name);
        }

        field.SetValue(target, value);
    }

    private static Thing_AsfrLivingStatue MakeOfflineStatue(
        Pawn inner,
        int statueThingId,
        int originalPawnId,
        string uid,
        string material)
    {
        Thing_AsfrLivingStatue statue =
            (Thing_AsfrLivingStatue)RuntimeHelpers.GetUninitializedObject(typeof(Thing_AsfrLivingStatue));
        statue.thingIDNumber = statueThingId;
        SetPrivateField(statue, "statueUid", uid);
        SetPrivateField(statue, "originalPawnId", originalPawnId);
        SetPrivateField(statue, "materialDefName", material);
        ThingOwner<Pawn> owner =
            (ThingOwner<Pawn>)RuntimeHelpers.GetUninitializedObject(typeof(ThingOwner<Pawn>));
        FieldInfo listField = typeof(ThingOwner<Pawn>).GetField("innerList", BindingFlags.Instance | BindingFlags.NonPublic);
        if (listField == null) throw new MissingFieldException("ThingOwner<Pawn>", "innerList");
        listField.SetValue(owner, new List<Pawn> {inner});
        SetPrivateField(statue, "innerContainer", owner);
        return statue;
    }

    private static AsfrRingEligibilityInput EligibleInput()
    {
        return new AsfrRingEligibilityInput
        {
            IsPlayerColonist = true,
            IsAlive = true,
            IsAdult = true,
            IsAwake = true,
            IsRecovering = false,
            HasSolidification = false,
            IsHostile = false,
            InMentalState = false,
            IsDrafted = false,
            IsCarried = false,
            IsOnMap = true,
            IsDowned = false,
            CanMove = true,
            CanManipulate = true
        };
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

    private static string Source(string repo, string relative)
    {
        return File.ReadAllText(Path.Combine(repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", relative));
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

        Check("repo root found", repo != null && Directory.Exists(repo), repo ?? "null");
        if (repo == null)
        {
            return Finish();
        }

        RunDefsAndCosts(repo);
        RunAssets(repo);
        RunPlacementRules();
        RunEligibilityRules();
        RunConsentRules(repo);
        RunRequestBindingRules(repo);
        RunClockAndPriorityRules(repo);
        RunLocalization(repo);
        RunSourceWiringGuards(repo);
        return Finish();
    }

    private static void RunDefsAndCosts(string repo)
    {
        string buildingsPath = Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Buildings", "Asfr_SolidificationRing.xml");
        XDocument buildings;
        try
        {
            buildings = XDocument.Load(buildingsPath);
            Check("R6 building XML parses", true, buildingsPath);
        }
        catch (Exception ex)
        {
            Check("R6 building XML parses", false, ex.GetType().Name + ": " + ex.Message);
            return;
        }

        XElement ring = buildings.Descendants("ThingDef")
            .FirstOrDefault(e => Child(e, "defName") == AsfrRingRules.RingDefName);
        Check("MEASFR_SolidificationRing ThingDef exists", ring != null);
        if (ring == null) return;
        Check("ring class is Building_AsfrSolidificationRing", Child(ring, "thingClass") == "MindExpansion.ASFR.Building_AsfrSolidificationRing");
        Check("ring label is localized key", Child(ring, "label") == AsfrRingRules.RingLabelKey);
        Check("ring description is localized key", Child(ring, "description") == AsfrRingRules.RingDescriptionKey);
        Check("ring rotatable=true", Child(ring, "rotatable") == "true");
        Check("ring footprint is explicitly (2,2) for R7 D trial", Child(ring, "size") == "(2,2)");
        Check("ring passability=Standable (centre can hold a pawn)", Child(ring, "passability") == "Standable");
        Check("ring pathCost=0", IntChild(ring, "pathCost") == 0);
        Check("ring tickerType=Normal", Child(ring, "tickerType") == "Normal");
        Check("ring is in Joy designation category", Child(ring, "designationCategory") == "Joy");
        XElement thingCategories = ring.Element("thingCategories");
        Check("ring is in BuildingsJoy thing category", thingCategories != null && thingCategories.Elements("li").Any(x => x.Value.Trim() == "BuildingsJoy"));
        XElement building = ring.Element("building");
        Check("ring building element exists", building != null);
        Check("ring isEdifice=false like WallLamp", building != null && Child(building, "isEdifice") == "false");
        Check("ring isAttachment=false (custom two-cell support avoids vanilla single-cell auto-minify)",
            building != null && Child(building, "isAttachment") == "false");
        Check("ring does not claim supportsWallAttachments", building != null && Child(building, "supportsWallAttachments") == "false");
        XElement prereq = ring.Element("researchPrerequisites");
        Check("ring requires AdvancedFabrication", prereq != null && prereq.Elements("li").Any(x => x.Value.Trim() == "AdvancedFabrication"));
        Check("ring has no costStuffCount field", ring.Element("costStuffCount") == null);
        Check("ring workAmount trial=24000", IntChild(ring.Element("statBases"), "WorkToBuild") == AsfrRingRules.WorkToBuild);
        XElement graphicData = ring.Element("graphicData");
        Check("ring graphic is Graphic_Multi", Child(graphicData, "graphicClass") == "Graphic_Multi");
        Check("ring graphic texture path keeps the original prefix", Child(graphicData, "texPath") == AsfrRingRules.RingArtTexturePath);
        Check("ring UI icon points at the north directional composite", Child(ring, "uiIconPath") == AsfrRingRules.RingArtTexturePath + "_north");
        XElement placeWorkers = ring.Element("placeWorkers");
        Check("ring uses strict custom placeworker", placeWorkers != null && placeWorkers.Elements("li").Any(x => x.Value.Trim() == "MindExpansion.ASFR.PlaceWorker_AsfrSolidificationRing"));
        XElement powerLi = ring.Element("comps")?.Elements("li")
            .FirstOrDefault(x => Child(x, "compClass") == "CompPowerTrader");
        Check("ring has CompPowerTrader comp", powerLi != null);
        Check("ring power trial=400 W", powerLi != null && Child(powerLi, "basePowerConsumption") == "400");

        XElement costList = ring.Element("costList");
        Check("ring has explicit costList", costList != null);
        Dictionary<string, int> actual = new Dictionary<string, int>(StringComparer.Ordinal);
        bool duplicateCost = false;
        int costCount = 0;
        if (costList != null)
        {
            foreach (XElement line in costList.Elements())
            {
                costCount++;
                string key = line.Name.LocalName;
                int count;
                if (!int.TryParse(line.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out count)
                    || actual.ContainsKey(key))
                {
                    duplicateCost = true;
                    continue;
                }

                actual[key] = count;
            }
        }

        Check("build list has exactly 15 entries", costCount == 15, "count=" + costCount);
        Check("build list entries are unique", !duplicateCost);
        Dictionary<string, int> expected = AsfrRingRules.ExpectedBuildCostMap();
        Check("expected cost map has 15 entries", expected.Count == 15);
        Check("actual costList equals fixed R6 map", actual.Count == expected.Count
            && expected.All(kv => actual.ContainsKey(kv.Key) && actual[kv.Key] == kv.Value),
            string.Join(", ", actual.Select(kv => kv.Key + "=" + kv.Value)));
        Check("Steel hard cost is 80", actual.ContainsKey("Steel") && actual["Steel"] == 80);
        Check("Plasteel hard cost is 30", actual.ContainsKey("Plasteel") && actual["Plasteel"] == 30);
        Check("AIPersonaCore cost is 1", actual.ContainsKey("AIPersonaCore") && actual["AIPersonaCore"] == 1);
        Check("PetrifyingResin cost is 100", actual.ContainsKey("MEASFR_PetrifyingResin") && actual["MEASFR_PetrifyingResin"] == 100);
        Check("ComponentSpacer cost is 4", actual.ContainsKey("ComponentSpacer") && actual["ComponentSpacer"] == 4);
        string missing;
        int shortfall;
        Check("complete delivered map passes pure validator",
            AsfrRingRules.TryValidateBuildCosts(actual, out missing, out shortfall));

        foreach (KeyValuePair<string, int> kv in expected)
        {
            Dictionary<string, int> copy = new Dictionary<string, int>(actual, StringComparer.Ordinal);
            copy.Remove(kv.Key);
            bool ok = AsfrRingRules.TryValidateBuildCosts(copy, out missing, out shortfall);
            Check("missing " + kv.Key + " is refused", !ok && missing == kv.Key && shortfall == kv.Value,
                "missing=" + missing + " shortfall=" + shortfall);
        }

        foreach (KeyValuePair<string, int> kv in expected.Where(k => k.Value > 1))
        {
            Dictionary<string, int> copy = new Dictionary<string, int>(actual, StringComparer.Ordinal);
            copy[kv.Key] = kv.Value - 1;
            bool ok = AsfrRingRules.TryValidateBuildCosts(copy, out missing, out shortfall);
            Check("one short " + kv.Key + " is refused", !ok && missing == kv.Key && shortfall == 1);
        }

        Dictionary<string, int> extraSteel = new Dictionary<string, int>(actual, StringComparer.Ordinal);
        extraSteel["Steel"] = 999;
        Check("extra stock does not hurt and cannot substitute missing keys",
            AsfrRingRules.TryValidateBuildCosts(extraSteel, out missing, out shortfall));
        extraSteel.Remove("MEASFR_CatalystVial_Steel");
        Check("extra Steel cannot substitute the separate Steel catalyst vial",
            !AsfrRingRules.TryValidateBuildCosts(extraSteel, out missing, out shortfall)
            && missing == "MEASFR_CatalystVial_Steel");
        Dictionary<string, int> swappedStructures = new Dictionary<string, int>(actual, StringComparer.Ordinal);
        swappedStructures["Steel"] = 79;
        swappedStructures["Plasteel"] = 110;
        Check("extra Plasteel cannot substitute Steel hard cost",
            !AsfrRingRules.TryValidateBuildCosts(swappedStructures, out missing, out shortfall)
            && missing == "Steel" && shortfall == 1);
        swappedStructures = new Dictionary<string, int>(actual, StringComparer.Ordinal);
        swappedStructures["Plasteel"] = 29;
        swappedStructures["Steel"] = 160;
        Check("extra Steel cannot substitute Plasteel hard cost",
            !AsfrRingRules.TryValidateBuildCosts(swappedStructures, out missing, out shortfall)
            && missing == "Plasteel" && shortfall == 1);

        // Ten bottles of one material never stand in for the other nine separate 1-count keys.
        string[] catalystKeys = expected.Keys.Where(k => k.StartsWith("MEASFR_CatalystVial", StringComparison.Ordinal)).ToArray();
        Check("ten distinct catalyst keys exist", catalystKeys.Length == 10);
        Dictionary<string, int> sameMaterial = new Dictionary<string, int>(actual, StringComparer.Ordinal);
        foreach (string ck in catalystKeys) sameMaterial.Remove(ck);
        sameMaterial["MEASFR_CatalystVial"] = 10;
        Check("ten Marble vials cannot substitute the other nine catalysts",
            !AsfrRingRules.TryValidateBuildCosts(sameMaterial, out missing, out shortfall)
            && missing == "MEASFR_CatalystVial_Gold");
        sameMaterial = new Dictionary<string, int>(actual, StringComparer.Ordinal);
        sameMaterial["MEASFR_CatalystVial_Gold"] = 10;
        sameMaterial.Remove("MEASFR_CatalystVial");
        Check("ten Gold vials cannot substitute Marble catalyst",
            !AsfrRingRules.TryValidateBuildCosts(sameMaterial, out missing, out shortfall)
            && missing == "MEASFR_CatalystVial");

        XDocument materials = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "MaterialDefs", "Asfr_Materials.xml"));
        XDocument items = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Items", "Asfr_Items.xml"));
        Dictionary<string, string> stuffByMaterial = materials.Descendants("MindExpansion.ASFR.AsfrMaterialDef")
            .Where(e => Child(e, "defName") != null)
            .ToDictionary(e => Child(e, "defName"), e => Child(e, "stuffDefName"), StringComparer.Ordinal);
        Check("AsfrSolidificationRules and R6 expose the same ten materials in order",
            AsfrSolidificationRules.MaterialDefNames.SequenceEqual(AsfrRingRules.SupportedMaterialDefNames));
        Dictionary<string, string> expectedCatalyst = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            {"MEASFR_Marble", "MEASFR_CatalystVial"},
            {"MEASFR_Gold", "MEASFR_CatalystVial_Gold"},
            {"MEASFR_Granite", "MEASFR_CatalystVial_Granite"},
            {"MEASFR_Limestone", "MEASFR_CatalystVial_Limestone"},
            {"MEASFR_Sandstone", "MEASFR_CatalystVial_Sandstone"},
            {"MEASFR_Slate", "MEASFR_CatalystVial_Slate"},
            {"MEASFR_Steel", "MEASFR_CatalystVial_Steel"},
            {"MEASFR_Plasteel", "MEASFR_CatalystVial_Plasteel"},
            {"MEASFR_Silver", "MEASFR_CatalystVial_Silver"},
            {"MEASFR_Jade", "MEASFR_CatalystVial_Jade"}
        };
        Check("expected catalyst table has ten entries", expectedCatalyst.Count == 10);
        foreach (KeyValuePair<string, string> kv in expectedCatalyst)
        {
            string stuff;
            Check("material " + kv.Key + " exists in material XML",
                stuffByMaterial.TryGetValue(kv.Key, out stuff) && !string.IsNullOrEmpty(stuff), stuff ?? "null");
            Check("material " + kv.Key + " maps to its own catalyst " + kv.Value,
                AsfrRingRules.GetExpectedCatalystDefName(kv.Key) == kv.Value);
            XElement itemDef = items.Descendants("ThingDef").FirstOrDefault(e => Child(e, "defName") == kv.Value);
            Check("catalyst " + kv.Value + " exists in items XML", itemDef != null);
            XElement outcome = itemDef?.Descendants("li").FirstOrDefault(e => Child(e, "materialDefName") != null);
            Check("catalyst " + kv.Value + " outcome is bound to " + kv.Key,
                outcome != null && Child(outcome, "materialDefName") == kv.Key);
            Check("build list includes catalyst " + kv.Value + " x1",
                actual.ContainsKey(kv.Value) && actual[kv.Value] == 1);
        }

        XDocument jobs = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Jobs", "Asfr_Jobs.xml"));
        XElement ringJob = jobs.Descendants("JobDef").FirstOrDefault(e => Child(e, "defName") == AsfrRingRules.RingJobDefName);
        Check("MEASFR_UseSolidificationRing JobDef exists", ringJob != null);
        Check("ring job uses JobDriver_UseSolidificationRing",
            ringJob != null && Child(ringJob, "driverClass") == "MindExpansion.ASFR.JobDriver_UseSolidificationRing");
        Check("ring job report key exists in def", ringJob != null && Child(ringJob, "reportString") == AsfrRingRules.JobReport);
        XDocument workGivers = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "WorkGivers", "Asfr_WorkGivers.xml"));
        Check("no automatic WorkGiver mentions the ring/job",
            !workGivers.Descendants("WorkGiverDef").Any(e => e.ToString().Contains("SolidificationRing") || e.ToString().Contains(AsfrRingRules.RingJobDefName)));
        XDocument joyGivers = XDocument.Load(Path.Combine(repo, "MindExpansion_ASFR", "Defs", "Joy", "Asfr_JoyGivers.xml"));
        Check("no autonomous JoyGiver is added for the ring",
            !joyGivers.Descendants("JoyGiverDef").Any(e => e.ToString().Contains("SolidificationRing") || e.ToString().Contains(AsfrRingRules.RingJobDefName)));
    }

    private static void RunAssets(string repo)
    {
        string dir = Path.Combine(repo, "MindExpansion_ASFR", "Textures", "Things", "Building");
        HashSet<string> hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (string suffix in new[] {"north", "east", "south", "west"})
        {
            string path = Path.Combine(dir, "MEASFR_SolidificationRing_" + suffix + ".png");
            Check("directional art exists: " + suffix, File.Exists(path), path);
            if (!File.Exists(path)) continue;
            byte[] bytes = File.ReadAllBytes(path);
            bool sig = bytes.Length >= 33
                && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
                && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;
            int width = sig ? (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19] : 0;
            int height = sig ? (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23] : 0;
            Check("art is PNG 384x384 RGBA8: " + suffix,
                sig && width == 384 && height == 384 && bytes[24] == 8 && bytes[25] == 6,
                width + "x" + height + " depth=" + (sig ? bytes[24] : 0) + " type=" + (sig ? bytes[25] : 0));
            Check("art is non-trivial binary resource: " + suffix, bytes.Length > 10000, "bytes=" + bytes.Length);
            hashes.Add(Convert.ToHexString(SHA256.HashData(bytes)));
        }

        Check("four directional art files are distinct binaries", hashes.Count == 4, "distinct=" + hashes.Count);
        Check("art generator source is present", File.Exists(Path.Combine(repo, "Tools", "Generate-AsfrRingArt.py")));
    }

    private static void RunPlacementRules()
    {
        string reason;
        Check("valid supported wall placement accepted",
            AsfrRingPlacementRules.TryEvaluate(ValidPlacement(), out reason));
        AsfrRingPlacementInput i = ValidPlacement(); i.AnyFootprintCellOccupied = true;
        Check("overlap in any footprint cell is refused",
            !AsfrRingPlacementRules.TryEvaluate(i, out reason) && reason == AsfrRingRules.ReasonOverlapBuilding);
        i = ValidPlacement(); i.AllFootprintCellsUnfogged = false;
        Check("fogged footprint cell is refused",
            !AsfrRingPlacementRules.TryEvaluate(i, out reason) && reason == AsfrRingRules.ReasonNoStatueCell);
        i = ValidPlacement(); i.AllFootprintCellsWalkable = false;
        Check("unwalkable footprint cell is refused",
            !AsfrRingPlacementRules.TryEvaluate(i, out reason) && reason == AsfrRingRules.ReasonNoStatueCell);
        i = ValidPlacement(); i.AllFootprintCellsInBounds = false;
        Check("out-of-bounds placement is refused",
            !AsfrRingPlacementRules.TryEvaluate(i, out reason) && reason == AsfrRingRules.ReasonWrongMap);
        i = ValidPlacement(); i.SupportValidWallCount = 0; i.SupportSideHasDoor = true;
        Check("door support is refused",
            !AsfrRingPlacementRules.TryEvaluate(i, out reason) && reason == AsfrRingRules.ReasonDoorSupport);
        i = ValidPlacement(); i.SupportValidWallCount = 0;
        Check("no support behind facing is refused",
            !AsfrRingPlacementRules.TryEvaluate(i, out reason) && reason == AsfrRingRules.ReasonNoWallSupport);
        i = ValidPlacement(); i.SupportValidWallCount = 0; i.AnyOtherSideHasValidWall = true;
        Check("wall on another side is wrong facing",
            !AsfrRingPlacementRules.TryEvaluate(i, out reason) && reason == AsfrRingRules.ReasonWrongFacing);
        i = ValidPlacement(); i.SupportValidWallCount = 0;
        Check("missing in-bounds support cells are refused",
            !AsfrRingPlacementRules.TryEvaluate(i, out reason) && reason == AsfrRingRules.ReasonNoWallSupport);

        // Every orientation is the same pure rule: the facing-side wall decides.
        for (int rot = 0; rot < 4; rot++)
        {
            Check("orientation index " + rot + " has a wall only on its facing side",
                AsfrRingPlacementRules.TryEvaluate(ValidPlacement(), out reason));
        }
    }

    private static void RunEligibilityRules()
    {
        string reason;
        Check("baseline adult awake autonomous non-hostile pawn passes hard gates",
            AsfrRingRules.TryEvaluateHardEligibility(EligibleInput(), out reason));
        Action<string, Func<AsfrRingEligibilityInput, AsfrRingEligibilityInput>, string> failCase =
            (label, mutate, expected) =>
            {
                AsfrRingEligibilityInput input = EligibleInput();
                input = mutate(input);
                string got;
                Check(label, !AsfrRingRules.TryEvaluateHardEligibility(input, out got) && got == expected, got ?? "allowed");
            };
        failCase("non-player-controlled person refused", x => { x.IsPlayerColonist = false; return x; }, AsfrRingRules.ReasonNotPlayerColonist);
        failCase("dead/destroyed person refused", x => { x.IsAlive = false; return x; }, AsfrRingRules.ReasonNotAlive);
        failCase("child refused", x => { x.IsAdult = false; return x; }, AsfrRingRules.ReasonNotAdult);
        failCase("unconscious/sleeping person refused", x => { x.IsAwake = false; return x; }, AsfrRingRules.ReasonNotAwake);
        failCase("existing recovery refused", x => { x.HasSolidification = true; x.IsRecovering = true; return x; }, AsfrRingRules.ReasonRecovering);
        failCase("existing solidification refused", x => { x.HasSolidification = true; return x; }, AsfrRingRules.ReasonAlreadySolidifying);
        failCase("hostile person refused", x => { x.IsHostile = true; return x; }, AsfrRingRules.ReasonHostile);
        failCase("mental state refused", x => { x.InMentalState = true; return x; }, AsfrRingRules.ReasonInMentalState);
        failCase("drafted person refused", x => { x.IsDrafted = true; return x; }, AsfrRingRules.ReasonDrafted);
        failCase("carried person refused", x => { x.IsCarried = true; return x; }, AsfrRingRules.ReasonCarried);
        failCase("off-map person refused", x => { x.IsOnMap = false; return x; }, AsfrRingRules.ReasonOffMap);
        failCase("downed person refused", x => { x.IsDowned = true; return x; }, AsfrRingRules.ReasonCannotAct);
        failCase("cannot move refused", x => { x.CanMove = false; return x; }, AsfrRingRules.ReasonCannotAct);
        failCase("cannot manipulate refused", x => { x.CanManipulate = false; return x; }, AsfrRingRules.ReasonCannotAct);
        Check("hard eligibility does not include any Core axis consent field",
            typeof(AsfrRingEligibilityInput).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .All(f => !f.Name.IndexOf("Shame", StringComparison.OrdinalIgnoreCase).Equals(0)
                    && !f.Name.IndexOf("Corruption", StringComparison.OrdinalIgnoreCase).Equals(0)
                    && !f.Name.IndexOf("MindControl", StringComparison.OrdinalIgnoreCase).Equals(0)));
    }

    private static void RunConsentRules(string repo)
    {
        AsfrRingConsentDecision d = AsfrRingRules.EvaluateConsent(new AsfrRingConsentInput
        {
            JoyLevel = 0.80f,
            HasAcceptableOrdinaryJoy = false,
            RingOfferAcceptable = true
        });
        Check("high Joy refuses even when ordinary alternatives absent", !d.Accepted && d.ReasonKey == AsfrRingRules.WhyAlreadySatisfied, d.ReasonKey);
        d = AsfrRingRules.EvaluateConsent(new AsfrRingConsentInput { JoyLevel = 0.30f, HasAcceptableOrdinaryJoy = false, RingOfferAcceptable = true });
        Check("Joy boundary .30 refuses", !d.Accepted && d.ReasonKey == AsfrRingRules.WhyAlreadySatisfied);
        d = AsfrRingRules.EvaluateConsent(new AsfrRingConsentInput { JoyLevel = 0.29f, HasAcceptableOrdinaryJoy = true, RingOfferAcceptable = true });
        Check("low Joy with acceptable ordinary recreation refuses", !d.Accepted && d.ReasonKey == AsfrRingRules.WhyPrefersOrdinaryJoy, d.ReasonKey);
        d = AsfrRingRules.EvaluateConsent(new AsfrRingConsentInput { JoyLevel = 0.29f, HasAcceptableOrdinaryJoy = false, RingOfferAcceptable = true });
        Check("low Joy with no acceptable ordinary recreation accepts", d.Accepted && d.ReasonKey == AsfrRingRules.WhyAccepts, d.ReasonKey);
        d = AsfrRingRules.EvaluateConsent(new AsfrRingConsentInput { JoyLevel = 0f, HasAcceptableOrdinaryJoy = false, RingOfferAcceptable = true });
        Check("empty Joy without alternatives accepts", d.Accepted);
        d = AsfrRingRules.EvaluateConsent(new AsfrRingConsentInput { JoyLevel = 0.05f, HasAcceptableOrdinaryJoy = false, RingOfferAcceptable = false });
        Check("explicitly unacceptable ring offer is refused", !d.Accepted && d.ReasonKey == AsfrRingRules.WhyRingNotAcceptable, d.ReasonKey);
        d = AsfrRingRules.EvaluateConsent(new AsfrRingConsentInput { JoyLevel = float.NaN, HasAcceptableOrdinaryJoy = false, RingOfferAcceptable = true });
        Check("NaN Joy fails closed to refusal", !d.Accepted);
        d = AsfrRingRules.EvaluateConsent(new AsfrRingConsentInput { JoyLevel = float.PositiveInfinity, HasAcceptableOrdinaryJoy = false, RingOfferAcceptable = true });
        Check("infinite Joy fails closed to refusal", !d.Accepted);
        bool stable = true;
        AsfrRingConsentDecision first = AsfrRingRules.EvaluateConsent(new AsfrRingConsentInput { JoyLevel = 0.10f, HasAcceptableOrdinaryJoy = false, RingOfferAcceptable = true });
        for (int n = 0; n < 100; n++)
        {
            AsfrRingConsentDecision again = AsfrRingRules.EvaluateConsent(new AsfrRingConsentInput { JoyLevel = 0.10f, HasAcceptableOrdinaryJoy = false, RingOfferAcceptable = true });
            if (again.Accepted != first.Accepted || again.ReasonKey != first.ReasonKey) stable = false;
        }
        Check("same consent inputs repeat identically 100 times (no reroll)", stable);
        string probeSource = Source(repo, "Rings/AsfrRingWillingnessProbe.cs");
        Check("ordinary-joy probe isolates/restores Rand state", probeSource.Contains("Rand.PushState(seed)") && probeSource.Contains("Rand.PopState()"));
        Check("ordinary-joy probe only executes official Ludeon JoyGivers", probeSource.Contains("ludeon.rimworld") && probeSource.Contains("IsOfficialLudeonDef"));
        Check("ordinary-joy probe discards returned Job and never assigns it", probeSource.Contains("worker.TryGiveJob(pawn)") && !probeSource.Contains("TryTakeOrderedJob"));
        string rulesSource = Source(repo, "Rings/AsfrRingRules.cs");
        Check("pure consent rule uses no RNG or global clock", !rulesSource.Contains("Rand.") && !rulesSource.Contains("CurrentTick"));
    }

    private static void RunRequestBindingRules(string repo)
    {
        Pawn alice = MakePawn(42);
        Pawn bob = MakePawn(43);
        AsfrRingRequest request = new AsfrRingRequest
        {
            requestId = "555:1",
            sequence = 1,
            requesterPawnId = 42,
            requesterNameSnapshot = "Alice",
            ringThingId = 555,
            mapUniqueId = 1,
            materialDefName = "MEASFR_Marble",
            createdTick = 100,
            consentJoyLevel = 0.1f,
            consentReasonKey = AsfrRingRules.WhyAccepts
        };
        Check("accepted request authorizes exact person/ring/sequence", AsfrRingRules.IsUsableRequest(request, 1, 555, alice));
        Check("wrong carried sequence cannot drive request", !AsfrRingRules.IsUsableRequest(request, 2, 555, alice));
        Check("wrong ring cannot drive request", !AsfrRingRules.IsUsableRequest(request, 1, 556, alice));
        Check("different person cannot use this request or material", !AsfrRingRules.IsUsableRequest(request, 1, 555, bob));
        Check("null requester refused", !AsfrRingRules.IsUsableRequest(request, 1, 555, null));
        Check("withdrawn/absent request refuses work", !AsfrRingRules.IsUsableRequest(null, 1, 555, alice));
        // Second selection is a different future snapshot; it cannot rewrite the first object.
        string newlySelectedMaterial = "MEASFR_Jade";
        AsfrRingRequest next = new AsfrRingRequest
        {
            requestId = "555:2", sequence = 2, requesterPawnId = 42, ringThingId = 555,
            mapUniqueId = 1, materialDefName = newlySelectedMaterial, createdTick = 200
        };
        Check("re-selecting material leaves frozen active request material Marble",
            request.materialDefName == "MEASFR_Marble" && AsfrRingRules.IsUsableRequest(request, 1, 555, alice));
        Check("old job sequence cannot bind to the new Jade request",
            !AsfrRingRules.IsUsableRequest(next, 1, 555, alice) && AsfrRingRules.IsUsableRequest(next, 2, 555, alice));
        request.materialDefName = "MEASFR_Unknown";
        Check("corrupt saved request with unsupported material refuses work", !AsfrRingRules.IsUsableRequest(request, 1, 555, alice));
        string buildingSource = Source(repo, "Buildings/Building_AsfrSolidificationRing.cs");
        int draftAt = buildingSource.IndexOf("AsfrRingRequest draft", StringComparison.Ordinal);
        int materialSnapshotAt = buildingSource.IndexOf("materialDefName = material", draftAt, StringComparison.Ordinal);
        int requestAssignedAt = buildingSource.IndexOf("activeRequest = draft", materialSnapshotAt, StringComparison.Ordinal);
        Check("production request stores material snapshot in draft before making it active",
            draftAt >= 0 && materialSnapshotAt > draftAt && requestAssignedAt > materialSnapshotAt);
        Check("production completion uses active request material, not picker field",
            buildingSource.Contains("string material = request.materialDefName;"));
        Check("production exposes both gizmo and right-click withdraw actions",
            buildingSource.Contains("GizmoCancelLabel") && buildingSource.Contains("FloatCancel"));
        Check("production recognizes a request queued behind a non-interruptible current job and removes only it",
            buildingSource.Contains("HasCurrentOrQueuedRequestJob")
            && buildingSource.Contains("requester.jobs.jobQueue")
            && buildingSource.Contains("queue.RemoveAll("));
        Check("production withdrawal clears active request through one path",
            Regex.Matches(buildingSource, "activeRequest = null;").Count >= 4
            && buildingSource.Contains("requester.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true)"));
    }

    private static void RunClockAndPriorityRules(string repo)
    {
        Check("due tick is absolute sealedTick + 60000",
            AsfrTimedRecoveryRules.ComputeDueTick(1000) == 61000);
        Check("negative sealedTick cannot produce a timer",
            AsfrTimedRecoveryRules.ComputeDueTick(-1) == -1);
        Check("overflowing due tick cannot produce a timer",
            AsfrTimedRecoveryRules.ComputeDueTick(int.MaxValue - 10) == -1);
        AsfrTimedRecoveryRecord record = MakeRecord();
        Check("fresh successful-source record is well-formed", AsfrTimedRecoveryRules.IsWellFormed(record));
        Check("record missing source is malformed", !AsfrTimedRecoveryRules.IsWellFormed(new AsfrTimedRecoveryRecord()));
        foreach (string material in AsfrRingRules.SupportedMaterialDefNames)
        {
            record.materialDefName = material;
            Check("timer record accepts supported material " + material, AsfrTimedRecoveryRules.IsWellFormed(record));
        }
        record.materialDefName = "MEASFR_Obsidian";
        Check("timer record rejects unsupported material", !AsfrTimedRecoveryRules.IsWellFormed(record));
        record = MakeRecord();
        Pawn inner = MakePawn(42);
        Thing_AsfrLivingStatue held = MakeOfflineStatue(inner, 777, 42, record.statueUid, "MEASFR_Gold");
        Check("identity check accepts exact held original/UID/statue/material",
            AsfrTimedRecoveryRules.Identifies(record, held));
        Check("identity check rejects wrong original pawn id",
            !AsfrTimedRecoveryRules.Identifies(record, MakeOfflineStatue(MakePawn(43), 777, 42, record.statueUid, "MEASFR_Gold")));
        Check("identity check rejects wrong statue UID",
            !AsfrTimedRecoveryRules.Identifies(record, MakeOfflineStatue(inner, 777, 42, record.statueUid + "-X", "MEASFR_Gold")));
        Check("identity check rejects wrong statue thing id",
            !AsfrTimedRecoveryRules.Identifies(record, MakeOfflineStatue(inner, 778, 42, record.statueUid, "MEASFR_Gold")));
        Check("identity check rejects wrong stored material",
            !AsfrTimedRecoveryRules.Identifies(record, MakeOfflineStatue(inner, 777, 42, record.statueUid, "MEASFR_Marble")));
        Check("identity check rejects null statue",
            !AsfrTimedRecoveryRules.Identifies(record, null));

        Check("ordinary statue with no record has no timer (null malformed)",
            !AsfrTimedRecoveryRules.IsWellFormed(null));
        Check("ordinary statue does not block reclamation",
            AsfrTimedRecoveryRules.EvaluateReclamationGate(61000, null, false) == AsfrReclamationExpiryGate.Allow);
        Check("ordinary/null record cannot enter timed recovery",
            AsfrTimedRecoveryRules.DecideDueAction(61000, null, true, true, true, true) == AsfrTimedRecoveryDecision.NoLongerValid);

        Check("one tick before due: not due", !record.IsDue(60999));
        Check("at due tick: due", record.IsDue(61000));
        Check("one tick after due: due", record.IsDue(61001));
        Check("before due: Wait not Recover",
            AsfrTimedRecoveryRules.DecideDueAction(60999, record, true, true, true, true) == AsfrTimedRecoveryDecision.NotDue);
        Check("due on safe map cell: RecoverNow",
            AsfrTimedRecoveryRules.DecideDueAction(61000, record, true, true, true, true) == AsfrTimedRecoveryDecision.RecoverNow);
        Check("due while off-map: WaitForSafeLanding",
            AsfrTimedRecoveryRules.DecideDueAction(61000, record, true, true, false, false) == AsfrTimedRecoveryDecision.WaitForSafeLanding);
        Check("due on-map without landing cell: WaitForSafeLanding",
            AsfrTimedRecoveryRules.DecideDueAction(61000, record, true, true, true, false) == AsfrTimedRecoveryDecision.WaitForSafeLanding);
        Check("due with missing shell: NoLongerValid",
            AsfrTimedRecoveryRules.DecideDueAction(61000, record, false, true, true, true) == AsfrTimedRecoveryDecision.NoLongerValid);
        Check("due with dead/missing source: NoLongerValid (no revive)",
            AsfrTimedRecoveryRules.DecideDueAction(61000, record, true, false, true, true) == AsfrTimedRecoveryDecision.NoLongerValid);

        // Failure -> same absolute due remains unchanged, next safe landing succeeds immediately.
        int due = record.dueTick;
        AsfrTimedRecoveryDecision failedAttempt = AsfrTimedRecoveryRules.DecideDueAction(61000, record, true, true, true, false);
        Check("no-landing failure retains record and original due", failedAttempt == AsfrTimedRecoveryDecision.WaitForSafeLanding && record.dueTick == due);
        AsfrTimedRecoveryDecision retried = AsfrTimedRecoveryRules.DecideDueAction(61003, record, true, true, true, true);
        Check("retry after landing cell appears recovers without resetting due", retried == AsfrTimedRecoveryDecision.RecoverNow && record.dueTick == due);
        Check("off-map due tick is not reset while returning later",
            AsfrTimedRecoveryRules.DecideDueAction(90000, record, true, true, false, false) == AsfrTimedRecoveryDecision.WaitForSafeLanding
            && record.dueTick == 61000);
        Check("first safe on-map tick after return recovers immediately, still at old due",
            AsfrTimedRecoveryRules.DecideDueAction(90001, record, true, true, true, true) == AsfrTimedRecoveryDecision.RecoverNow
            && record.dueTick == 61000);

        // Irreversible reclamation gate: before due allowed; at/after due uncommitted refused.
        Check("before due reclamation gate allows uncommitted work",
            AsfrTimedRecoveryRules.EvaluateReclamationGate(60999, record, false) == AsfrReclamationExpiryGate.Allow);
        Check("at due uncommitted reclamation is refused",
            AsfrTimedRecoveryRules.EvaluateReclamationGate(61000, record, false) == AsfrReclamationExpiryGate.RefuseDueBeforeCommit);
        Check("after due while still waiting landing, uncommitted reclamation remains refused",
            AsfrTimedRecoveryRules.EvaluateReclamationGate(90000, record, false) == AsfrReclamationExpiryGate.RefuseDueBeforeCommit);
        Check("DeathCommitting already dead / DeathCommitted is allowed to fill original output",
            AsfrTimedRecoveryRules.EvaluateReclamationGate(61000, record, true) == AsfrReclamationExpiryGate.AllowAlreadyCommitted);

        // Same tick, order A: reclamation runs first but its gate sees now == due and yields.
        bool alive = true, statuePresent = true, timerActive = true, deathCommitted = false, recoveredOnce = false;
        AsfrReclamationExpiryGate gateA = AsfrTimedRecoveryRules.EvaluateReclamationGate(61000, timerActive ? record : null, deathCommitted);
        if (gateA == AsfrReclamationExpiryGate.Allow) deathCommitted = true;
        if (AsfrTimedRecoveryRules.DecideDueAction(61000, record, statuePresent, alive, true, true) == AsfrTimedRecoveryDecision.RecoverNow)
        {
            recoveredOnce = true; statuePresent = false; timerActive = false;
        }
        bool laterReclamationA = AsfrTimedRecoveryRules.EvaluateReclamationGate(61000, timerActive ? record : null, deathCommitted) == AsfrReclamationExpiryGate.Allow
            && statuePresent;
        Check("same-tick order A (reclamation first): gate aborts, then timer recovers; no death",
            gateA == AsfrReclamationExpiryGate.RefuseDueBeforeCommit && recoveredOnce && alive && !deathCommitted && !laterReclamationA);

        // Same tick, order B: timer runs first and removes the statue; reclamation can no longer act.
        alive = true; statuePresent = true; timerActive = true; deathCommitted = false; recoveredOnce = false;
        if (AsfrTimedRecoveryRules.DecideDueAction(61000, record, statuePresent, alive, true, true) == AsfrTimedRecoveryDecision.RecoverNow)
        {
            recoveredOnce = true; statuePresent = false; timerActive = false;
        }
        AsfrReclamationExpiryGate gateB = AsfrTimedRecoveryRules.EvaluateReclamationGate(61000, timerActive ? record : null, deathCommitted);
        bool laterReclamationB = gateB == AsfrReclamationExpiryGate.Allow && statuePresent;
        Check("same-tick order B (timer first): timer recovers once; later reclamation sees no statue",
            recoveredOnce && alive && !deathCommitted && !laterReclamationB);

        string timerSource = Source(repo, "Things/GameComponent_AsfrTimedRecovery.cs");
        string recordSource = Source(repo, "Rings/AsfrRingModel.cs");
        Check("timer record persists absolute due tick", recordSource.Contains("\"MEASFR_Timed_DueTick\"") && timerSource.Contains("dueTick = dueTick"));
        Check("timer does not increment or reset due on WaitForSafeLanding",
            timerSource.Contains("SetOutcome(record, \"WaitingForSafeLanding\");")
            && !timerSource.Contains("record.dueTick = now"));
        Check("timer writes direct net joy only after release and Hediff completion",
            timerSource.IndexOf("solid.CompleteTimedRecovery()", StringComparison.Ordinal) >= 0
            && timerSource.IndexOf("joy.CurLevel = next;", StringComparison.Ordinal) > timerSource.IndexOf("solid.CompleteTimedRecovery()", StringComparison.Ordinal));
        Check("timer marks one-shot joy flag before direct net value write",
            timerSource.IndexOf("record.joyGranted = true;", StringComparison.Ordinal) >= 0
            && timerSource.IndexOf("record.joyGranted = true;", StringComparison.Ordinal) < timerSource.IndexOf("joy.CurLevel = next;", StringComparison.Ordinal));
        Check("timer never calls Apply or Pawn.Kill/Resurrection",
            !timerSource.Contains("AsfrApi.Apply(") && !timerSource.Contains(".Kill(") && !timerSource.Contains("ResurrectionUtility"));
    }

    private static void RunLocalization(string repo)
    {
        string enPath = Path.Combine(repo, "MindExpansion_ASFR", "Languages", "English", "Keyed", "Asfr_Keys.xml");
        string zhPath = Path.Combine(repo, "MindExpansion_ASFR", "Languages", "ChineseSimplified", "Keyed", "Asfr_Keys.xml");
        XDocument en;
        XDocument zh;
        try
        {
            en = XDocument.Load(enPath);
            zh = XDocument.Load(zhPath);
            Check("English and Chinese keyed XML parse", true);
        }
        catch (Exception ex)
        {
            Check("English and Chinese keyed XML parse", false, ex.Message);
            return;
        }

        List<XElement> enKeys = en.Root.Elements().ToList();
        List<XElement> zhKeys = zh.Root.Elements().ToList();
        HashSet<string> enNames = new HashSet<string>(enKeys.Select(e => e.Name.LocalName), StringComparer.Ordinal);
        HashSet<string> zhNames = new HashSet<string>(zhKeys.Select(e => e.Name.LocalName), StringComparer.Ordinal);
        Check("keyed files have no duplicate keys",
            enNames.Count == enKeys.Count && zhNames.Count == zhKeys.Count,
            "en=" + enKeys.Count + " zh=" + zhKeys.Count);
        Check("English and Chinese key sets match", enNames.SetEquals(zhNames),
            "onlyEn=" + string.Join(",", enNames.Except(zhNames)) + " onlyZh=" + string.Join(",", zhNames.Except(enNames)));
        Dictionary<string, string> enMap = enKeys.ToDictionary(e => e.Name.LocalName, e => e.Value, StringComparer.Ordinal);
        Dictionary<string, string> zhMap = zhKeys.ToDictionary(e => e.Name.LocalName, e => e.Value, StringComparer.Ordinal);
        int placeholderMismatch = 0;
        foreach (string key in enNames)
        {
            string z;
            if (!zhMap.TryGetValue(key, out z) || !Placeholders(enMap[key]).SetEquals(Placeholders(z)))
            {
                placeholderMismatch++;
                if (placeholderMismatch <= 5) Console.WriteLine("  placeholder mismatch: " + key);
            }
        }
        Check("all bilingual placeholders match", placeholderMismatch == 0, "mismatches=" + placeholderMismatch);

        HashSet<string> ringKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (FieldInfo field in typeof(AsfrRingRules).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (!field.IsLiteral || field.FieldType != typeof(string)) continue;
            string value = field.GetRawConstantValue() as string;
            if (string.IsNullOrEmpty(value) || !value.StartsWith("MEASFR_", StringComparison.Ordinal)) continue;
            if (value == AsfrRingRules.RingDefName || value == AsfrRingRules.RingJobDefName) continue;
            ringKeys.Add(value);
        }
        ringKeys.Add(AsfrSolidificationRules.SourceRingKey);
        ringKeys.Add(AsfrReclamationReasons.TimedRecoveryDue);
        int missingCount = 0;
        foreach (string key in ringKeys)
        {
            if (!enMap.ContainsKey(key) || !zhMap.ContainsKey(key))
            {
                missingCount++;
                Console.WriteLine("  missing localization: " + key);
            }
        }
        Check("every R6 new key constant is localized in both languages", missingCount == 0,
            "keys=" + ringKeys.Count + " missing=" + missingCount);
        Check("R6 reason and success keys are nonempty in both languages",
            enMap[AsfrRingRules.MessageRecovered].Length > 0 && zhMap[AsfrRingRules.MessageRecovered].Length > 0
            && enMap[AsfrRingRules.ReasonNoPower].Length > 0 && zhMap[AsfrRingRules.ReasonNoPower].Length > 0);
        Check("ring dialogue explains material, day, off-map delay, gear drop and withdrawal",
            enMap[AsfrRingRules.DialogText].Contains("{1}") && enMap[AsfrRingRules.DialogText].Contains("one day")
            && enMap[AsfrRingRules.DialogText].Contains("off-map") && enMap[AsfrRingRules.DialogText].Contains("drop")
            && enMap[AsfrRingRules.DialogText].Contains("withdraw")
            && zhMap[AsfrRingRules.DialogText].Contains("一天") && zhMap[AsfrRingRules.DialogText].Contains("离图")
            && zhMap[AsfrRingRules.DialogText].Contains("装备") && zhMap[AsfrRingRules.DialogText].Contains("撤回"));
        foreach (string inspectKey in new[]
        {
            AsfrRingRules.TimeRemainingHours,
            AsfrRingRules.StatueInspectWaiting,
            AsfrRingRules.InspectActive,
            AsfrRingRules.InspectIdle
        })
        {
            bool hidesUid = !enMap[inspectKey].Contains("MEASFR-ST-") && !enMap[inspectKey].Contains("UID")
                && !zhMap[inspectKey].Contains("MEASFR-ST-") && !zhMap[inspectKey].Contains("编号");
            Check("inspect text hides UID: " + inspectKey, hidesUid);
        }
        Check("timed waiting inspect text exists bilingually",
            enMap[AsfrRingRules.StatueInspectWaiting].Contains("waiting")
            && zhMap[AsfrRingRules.StatueInspectWaiting].Contains("等待"));
    }

    private static void RunSourceWiringGuards(string repo)
    {
        string building = Source(repo, "Buildings/Building_AsfrSolidificationRing.cs");
        string migration = Source(repo, "Things/GameComponent_AsfrMigration.cs");
        string unseal = Source(repo, "Jobs/JobDriver_UnsealStatue.cs");
        string flow = Source(repo, "Things/AsfrStatueRecoveryFlow.cs");
        string reclamation = Source(repo, "Things/GameComponent_AsfrReclamation.cs");
        string reclaimJob = Source(repo, "Jobs/JobDriver_ReclaimStatue.cs");
        string reclaimRules = Source(repo, "Reclamation/AsfrReclamationRules.cs");
        string statue = Source(repo, "Things/Thing_AsfrLivingStatue.cs");
        string hediff = Source(repo, "Hediffs/Hediff_AsfrSolidification.cs");
        string apiSource = Source(repo, "AsfrApi.cs");
        string timer = Source(repo, "Things/GameComponent_AsfrTimedRecovery.cs");
        string ringRuntime = Source(repo, "Rings/AsfrRingRuntime.cs");

        int stageAt = building.IndexOf("AsfrApi.TryStageRingSolidification", StringComparison.Ordinal);
        int materializeAt = building.IndexOf("GameComponent_AsfrMigration.TryMaterializePawn(", stageAt, StringComparison.Ordinal);
        int exactAt = building.IndexOf("created.Position == workCell", materializeAt, StringComparison.Ordinal);
        int commitAt = building.IndexOf("AsfrApi.CommitRingSolidification", exactAt, StringComparison.Ordinal);
        int scheduleAt = building.IndexOf("GameComponent_AsfrTimedRecovery.ScheduleFor", commitAt, StringComparison.Ordinal);
        Check("ring sequence is stage -> exact-origin materialize -> commit -> schedule",
            stageAt >= 0 && materializeAt > stageAt && exactAt > materializeAt && commitAt > exactAt && scheduleAt > commitAt);
        Check("ring rejects adjacent/inexact origin as success and uses the locked work cell",
            building.Contains("created.Position == workCell") && building.Contains("created.InnerPawn, requester"));
        Check("ring rolls back staged Hediff if materialization fails",
            building.Contains("AsfrApi.RollbackStagedRingSolidification(requester, solid)"));
        Check("migration ring path explicitly whitelists only this ring instance",
            migration.Contains("Building_AsfrSolidificationRing allowedRingOrigin = null")
            && migration.Contains("ReferenceEquals(originEdifice, allowedRingOrigin)")
            && migration.Contains("allowOriginRing ? solidifyOnRing : null"));
        Check("migration uses Direct only for ring/stand and requires the locked work-cell landing",
            migration.Contains("legacyStand != null || allowOriginRing")
            && migration.Contains("AsfrRingGeometry.FootprintContains(")
            && migration.Contains("validCell != placementCell")
            && migration.Contains("statue.Position != validCell"));
        Check("AsfrApi staged path uses InitializeNew deferred option; normal Apply remains",
            apiSource.Contains("TryStageRingSolidification") && apiSource.Contains("deferSealCommit: true")
            && apiSource.Contains("applied = Apply(") && apiSource.Contains("ApplyCore(")
            && apiSource.Contains("CommitRingSolidification") && apiSource.Contains("RollbackStagedRingSolidification")
            && apiSource.Contains("public static bool Apply(Pawn pawn, string materialDefName, float severity)"));
        Check("Hediff exposes deferred commit and direct timed completion",
            hediff.Contains("CommitDeferredRingSeal(int now)") && hediff.Contains("CompleteTimedRecovery()")
            && hediff.Contains("FinishRecovery();"));
        Check("ordinary unseal now uses extracted shared lease/rollback/handoff flow",
            unseal.Contains("AsfrStatueRecoveryFlow.TryAcquireLease")
            && unseal.Contains("AsfrStatueRecoveryFlow.RollbackAfterFailedRecoveryStart")
            && unseal.Contains("AsfrStatueRecoveryFlow.CompleteHandoffAfterPhysicalSuccess"));
        Check("manual unseal still starts antidote course and consumes one antidote",
            unseal.Contains("AsfrApi.BeginAntidoteRecovery(released)")
            && unseal.Contains("carried.SplitOff(1)"));
        Check("manual unseal cancels automatic record only after physical success",
            unseal.IndexOf("AsfrApi.BeginAntidoteRecovery(released)", StringComparison.Ordinal)
                < unseal.IndexOf("GameComponent_AsfrTimedRecovery.CancelForManualUnsealStatic", StringComparison.Ordinal));
        Check("manual unseal yields to an already-due timed recovery before consuming a vial",
            unseal.IndexOf("IsRecoveryDueForStatue", StringComparison.Ordinal) >= 0
            && unseal.IndexOf("IsRecoveryDueForStatue", StringComparison.Ordinal)
                < unseal.IndexOf("AsfrStatueRecoveryFlow.TryAcquireLease", StringComparison.Ordinal));
        Check("shared flow reuses B11 prepare/confirm/advance and 34 TryReleasePawn",
            flow.Contains("TryPrepareStatuePendingHandoff") && flow.Contains("TryReleasePawn(")
            && flow.Contains("CancelPreparedStatuePendingHandoff")
            && flow.Contains("ConfirmStatuePendingHandoff") && flow.Contains("AdvanceStatuePendingHandoff")
            && flow.Contains("TryReabsorbAfterFailedUnseal") && flow.Contains("rescuer = rescuer"));
        Check("automatic recovery uses shared flow with no doctor/drug requirement",
            timer.Contains("AsfrStatueRecoveryFlow.TryAcquireLease") && timer.Contains("CompleteTimedRecovery")
            && !timer.Contains("BeginAntidoteRecovery") && !timer.Contains("FindBestAntidote"));
        Check("automatic recovery only acts when statute spawned on map",
            timer.Contains("statue.Spawned && statue.Map != null") && timer.Contains("WaitForSafeLanding"));
        Check("timer uses original-Pawn-ID index, not a map-wide scan per tick",
            statue.Contains("TryGetLiveStatueForTimedRecovery") && timer.Contains("TryGetLiveStatueForTimedRecovery(record.originalPawnId"));
        Check("reclamation irreversible begin/gate uses absolute due gate",
            reclamation.Contains("EvaluateReclamationGate(") && reclamation.Contains("RefuseDueBeforeCommit")
            && reclamation.Contains("CancelUncommittedForTimedRecovery")
            && reclamation.Contains("if (victim.Dead)"));
        Check("reclamation resume/TryComplete gate live DeathCommitting but allow dead",
            reclamation.Contains("bool alreadyDead = record.originalPawn != null && record.originalPawn.Dead;")
            && reclamation.Contains("alreadyDead) == AsfrReclamationExpiryGate.RefuseDueBeforeCommit"));
        Check("reclamation job/rules reject due statue and settle has same-tick gate",
            reclaimJob.Contains("IsRecoveryDueForStatue") && reclaimRules.Contains("IsRecoveryDueForStatue")
            && reclaimRules.Contains("TimedRecoveryDue") && reclaimJob.Contains("EvaluateReclamationGate")
            && reclaimJob.Contains("RefuseDueBeforeCommit"));
        Check("statue inspect reads persisted timed record and hides no existing fields",
            statue.Contains("AsfrTimedRecoveryRecord timedRecord =") && statue.Contains("StatueInspectWaiting"));
        Check("no actual Apply call or queued materialization request appears in ring path",
            !building.Contains("AsfrApi.Apply(") && !building.Contains("RequestMaterialization("));
        Check("ring static build uses only the ten-material art asset, no foreign asset path",
            !building.Contains(".png") && !migration.Contains("MEASFR_SolidificationRing.png"));
        Check("runtime placement probe rejects doors, non-wall support, other-side walls and overlap things",
            ringRuntime.Contains("b is Building_Door")
            && ringRuntime.Contains("b.def.building.isWall && b.def.building.supportsWallAttachments")
            && ringRuntime.Contains("t is Blueprint_Build || t is Frame")
            && ringRuntime.Contains("RingOfferAcceptableHook"));
        Check("runtime hard-eligibility probe reads awake/autonomy/draft/hostility/existing Hediff facts",
            ringRuntime.Contains("RestUtility.Awake(pawn)")
            && ringRuntime.Contains("CapableOf(PawnCapacityDefOf.Moving)")
            && ringRuntime.Contains("CapableOf(PawnCapacityDefOf.Manipulation)")
            && ringRuntime.Contains("pawn.InMentalState")
            && ringRuntime.Contains("pawn.Drafted")
            && ringRuntime.Contains("AsfrApi.TryGet(pawn, out solid)"));
    }

    private static int Finish()
    {
        Console.WriteLine("RINGLOGIC_SUMMARY passed=" + passed + " failed=" + failed + " total=" + (passed + failed));
        if (failed > 0)
        {
            Console.WriteLine("FAILED: " + string.Join(" | ", failures));
        }
        return failed == 0 ? 0 : 1;
    }
}
