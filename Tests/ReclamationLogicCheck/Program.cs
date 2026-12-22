using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MindExpansion.ASFR;

// Offline M3.4 #35 check. It never launches RimWorld and never touches DefDatabase:
//  - reads the actual Asfr XML defs in MindExpansion_ASFR/Defs;
//  - evaluates every one of the 72 rows of 35-Material-Cases.csv through the same
//    pure table/output functions the runtime uses;
//  - checks that breaking a material mapping is rejected (never defaults to Marble);
//  - checks the statue def still disables normal smelting/recipe burning;
//  - checks both language files carry the same new keys/placeholders.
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
        DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "MaterialDefs", "Asfr_Materials.xml")))
            {
                return dir.FullName;
            }
        }

        dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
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

    private static string ChildValue(XElement element, string childName)
    {
        XElement child = element.Element(childName);
        return child != null ? child.Value.Trim() : null;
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
            csv = Path.Combine(repo, "Tests", "ReclamationLogicCheck", "Cases", "35-Material-Cases.csv");
            if (!File.Exists(csv))
            {
                string sibling = Path.GetFullPath(Path.Combine(repo, "..", "..", "Review-M33", "35-Material-Cases.csv"));
                if (File.Exists(sibling))
                {
                    csv = sibling;
                }
            }
        }

        Check("material cases csv found", File.Exists(csv), csv ?? "null");
        if (!File.Exists(csv))
        {
            return Finish();
        }

        Console.WriteLine("cases.sha256=" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(csv))));

        XDocument materialsDoc = XDocument.Load(Path.Combine(
            repo, "MindExpansion_ASFR", "Defs", "MaterialDefs", "Asfr_Materials.xml"));
        XDocument statueDoc = XDocument.Load(Path.Combine(
            repo, "MindExpansion_ASFR", "Defs", "Things", "Asfr_Statue.xml"));
        XDocument jobsDoc = XDocument.Load(Path.Combine(
            repo, "MindExpansion_ASFR", "Defs", "Jobs", "Asfr_Jobs.xml"));
        XDocument workGiversDoc = XDocument.Load(Path.Combine(
            repo, "MindExpansion_ASFR", "Defs", "WorkGivers", "Asfr_WorkGivers.xml"));

        Dictionary<string, string> xmlStuff = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement materialElement in materialsDoc.Descendants("MindExpansion.ASFR.AsfrMaterialDef"))
        {
            string defName = ChildValue(materialElement, "defName");
            string stuff = ChildValue(materialElement, "stuffDefName");
            if (!string.IsNullOrEmpty(defName))
            {
                xmlStuff[defName] = stuff ?? string.Empty;
            }
        }

        Check("12 material defs parsed from actual XML", xmlStuff.Count == 12, "count=" + xmlStuff.Count);

        // Statue definition must keep the original safety switches: never a normal smelt recipe.
        XElement statueDef = statueDoc.Descendants("ThingDef")
            .FirstOrDefault(e => ChildValue(e, "defName") == "MEASFR_LivingStatue");
        Check("living statue ThingDef exists", statueDef != null);
        Check("living statue smeltable=false", statueDef != null && ChildValue(statueDef, "smeltable") == "false");
        Check("living statue burnableByRecipe=false", statueDef != null && ChildValue(statueDef, "burnableByRecipe") == "false");
        Check("living statue class unchanged", statueDef != null && ChildValue(statueDef, "thingClass") == "MindExpansion.ASFR.Thing_AsfrLivingStatue");

        XElement reclaimJob = jobsDoc.Descendants("JobDef")
            .FirstOrDefault(e => ChildValue(e, "defName") == "MEASFR_ReclaimStatue");
        Check("MEASFR_ReclaimStatue JobDef exists", reclaimJob != null);
        Check("MEASFR_ReclaimStatue driver class", reclaimJob != null && ChildValue(reclaimJob, "driverClass") == "MindExpansion.ASFR.JobDriver_ReclaimStatue");
        Check("no automatic WorkGiverDef references reclaim",
            !workGiversDoc.Descendants("WorkGiverDef").Any(e =>
                (ChildValue(e, "giverClass") ?? string.Empty).Contains("Reclaim")));

        string[] lines = File.ReadAllLines(csv);
        Check("csv header matches expected columns", lines.Length > 1
            && lines[0].Trim() == "\"Material\",\"Station\",\"Stuff\",\"Crafting\",\"ExpectedStackDelta\"",
            lines[0]);

        int rowCount = 0;
        int validRows = 0;
        int blockedRows = 0;
        HashSet<string> seenMaterials = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> validMaterials = new HashSet<string>(StringComparer.Ordinal);
        foreach (string rawLine in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            List<string> fields = ParseCsvLine(rawLine.Trim());
            if (fields.Count < 5)
            {
                Check("csv row has 5 fields", false, rawLine);
                continue;
            }

            rowCount++;
            string material = fields[0].Trim();
            string station = fields[1].Trim();
            string stuff = fields[2].Trim();
            int skill = int.Parse(fields[3].Trim(), CultureInfo.InvariantCulture);
            int expected = int.Parse(fields[4].Trim(), CultureInfo.InvariantCulture);
            seenMaterials.Add(material);

            string xmlStuffName;
            bool hasXmlMaterial = xmlStuff.TryGetValue(material, out xmlStuffName);
            Check("row " + rowCount + " material exists in XML", hasXmlMaterial, material);
            if (!hasXmlMaterial)
            {
                continue;
            }

            if (station == "BLOCK")
            {
                blockedRows++;
                Check("row " + rowCount + " " + material + " skill " + skill + " is refused by table",
                    !AsfrReclamationRules.TryGetSpecForMaterial(material, out AsfrReclamationMaterialSpec _));
                Check("row " + rowCount + " " + material + " XML has no stuffDefName",
                    string.IsNullOrEmpty(xmlStuffName), "stuff='" + xmlStuffName + "'");
                Check("row " + rowCount + " " + material + " expected delta is 0", expected == 0);
                Check("row " + rowCount + " " + material + " refuses even if caller supplies BlocksMarble",
                    !AsfrReclamationRules.IsMaterialMappingAllowed(material, "BlocksMarble"));
                Check("row " + rowCount + " " + material + " refuses empty stuff",
                    !AsfrReclamationRules.IsMaterialMappingAllowed(material, string.Empty));
            }
            else
            {
                validRows++;
                validMaterials.Add(material);
                AsfrReclamationMaterialSpec spec;
                bool found = AsfrReclamationRules.TryGetSpecForMaterial(material, out spec);
                Check("row " + rowCount + " " + material + " has table spec", found);
                if (!found)
                {
                    continue;
                }

                Check("row " + rowCount + " " + material + " station=" + station,
                    spec.StationDefName == station, spec.StationDefName);
                Check("row " + rowCount + " " + material + " stuff=" + stuff,
                    spec.StuffDefName == stuff, spec.StuffDefName);
                Check("row " + rowCount + " " + material + " XML stuff=" + stuff,
                    xmlStuffName == stuff, xmlStuffName);
                Check("row " + rowCount + " " + material + " power requirement",
                    spec.RequiresPower == (station == "ElectricSmelter"));
                Check("row " + rowCount + " " + material + " smelt/decompose kind",
                    (station == "ElectricSmelter" && spec.Kind == AsfrReclamationKind.Smelt)
                    || (station == "TableStonecutter" && spec.Kind == AsfrReclamationKind.Decompose));
                int actual = AsfrReclamationRules.ComputeOutputCount(skill);
                Check("row " + rowCount + " " + material + " skill=" + skill + " output=" + expected,
                    actual == expected, "actual=" + actual);
                Check("row " + rowCount + " " + material + " mapping accepted",
                    AsfrReclamationRules.IsMaterialMappingAllowed(material, stuff));
                if (spec.StuffDefName != "BlocksMarble")
                {
                    Check("row " + rowCount + " " + material + " cannot map to BlocksMarble",
                        !AsfrReclamationRules.IsMaterialMappingAllowed(material, "BlocksMarble"));
                }
            }
        }

        Check("csv has 72 data rows", rowCount == 72, "rows=" + rowCount);
        Check("csv has 60 valid material rows", validRows == 60, "rows=" + validRows);
        Check("csv has 12 blocked rows", blockedRows == 12, "rows=" + blockedRows);
        Check("csv covers 12 material defs", seenMaterials.Count == 12, "count=" + seenMaterials.Count);
        Check("csv covers 10 valid material defs", validMaterials.Count == 10, "count=" + validMaterials.Count);

        // Extra "break one mapping" probes: must reject and never fall back to Marble.
        foreach (string material in validMaterials.OrderBy(m => m, StringComparer.Ordinal))
        {
            string realStuff = xmlStuff[material];
            Check("broken mapping " + material + " -> MissingStuffDef is refused",
                !AsfrReclamationRules.IsMaterialMappingAllowed(material, "MissingStuffDef"));
            Check("broken mapping " + material + " -> empty is refused",
                !AsfrReclamationRules.IsMaterialMappingAllowed(material, string.Empty));
            Check("broken mapping " + material + " -> uppercase variant is refused",
                !AsfrReclamationRules.IsMaterialMappingAllowed(material, realStuff.ToUpperInvariant()));
        }
        Check("unknown material with valid marble stuff is refused",
            !AsfrReclamationRules.IsMaterialMappingAllowed("MEASFR_NotAMaterial", "BlocksMarble"));

        // Output boundaries, including non-boundary and out-of-range skills.
        Check("skill -5 clamps to 10", AsfrReclamationRules.ComputeOutputCount(-5) == 10);
        Check("skill 0 yields 10", AsfrReclamationRules.ComputeOutputCount(0) == 10);
        Check("skill 15 yields 40", AsfrReclamationRules.ComputeOutputCount(15) == 40);
        Check("skill 16 caps at 40", AsfrReclamationRules.ComputeOutputCount(16) == 40);
        Check("skill 100 caps at 40", AsfrReclamationRules.ComputeOutputCount(100) == 40);

        // The runtime table must contain exactly the 10 CSV members.
        Check("table contains 10 specs", AsfrReclamationRules.AllSpecs.Length == 10,
            "count=" + AsfrReclamationRules.AllSpecs.Length);
        foreach (AsfrReclamationMaterialSpec spec in AsfrReclamationRules.AllSpecs)
        {
            Check("table spec " + spec.MaterialDefName + " XML stuff matches",
                xmlStuff.ContainsKey(spec.MaterialDefName)
                && xmlStuff[spec.MaterialDefName] == spec.StuffDefName,
                xmlStuff.ContainsKey(spec.MaterialDefName)
                    ? xmlStuff[spec.MaterialDefName]
                    : "missing");
        }

        // Language: same new keys and same placeholders in both files.
        Dictionary<string, string> zh = ReadLanguage(Path.Combine(
            repo, "MindExpansion_ASFR", "Languages", "ChineseSimplified", "Keyed", "Asfr_Keys.xml"));
        Dictionary<string, string> en = ReadLanguage(Path.Combine(
            repo, "MindExpansion_ASFR", "Languages", "English", "Keyed", "Asfr_Keys.xml"));
        Func<string, bool> isNewKey = k =>
            k.StartsWith("MEASFR_Reclamation_", StringComparison.Ordinal)
            || k.StartsWith("MEASFR_Float_ReclaimStatue_", StringComparison.Ordinal)
            || k == "MEASFR_Job_ReclaimStatue";
        List<string> zhNew = zh.Keys.Where(isNewKey).OrderBy(k => k, StringComparer.Ordinal).ToList();
        List<string> enNew = en.Keys.Where(isNewKey).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Check("new language keys count > 40", zhNew.Count > 40, "count=" + zhNew.Count);
        Check("zh/en new key sets equal", zhNew.SequenceEqual(enNew, StringComparer.Ordinal),
            "zh=" + zhNew.Count + " en=" + enNew.Count);
        foreach (string key in zhNew)
        {
            string zhValue;
            string enValue;
            zh.TryGetValue(key, out zhValue);
            en.TryGetValue(key, out enValue);
            if (!string.IsNullOrEmpty(zhValue) && !string.IsNullOrEmpty(enValue))
            {
                SortedSet<string> zhP = Placeholders(zhValue);
                SortedSet<string> enP = Placeholders(enValue);
                if (!zhP.SetEquals(enP))
                {
                    Check("placeholders match " + key, false,
                        "zh=" + string.Join("", zhP) + " en=" + string.Join("", enP));
                }
            }
        }

        Check("zh permanent-death confirmation wording",
            zh.ContainsKey("MEASFR_Reclamation_Confirm_Smelt")
            && zh["MEASFR_Reclamation_Confirm_Smelt"] == "熔炼将使{0}永久死亡，无法再解封。");
        Check("zh decompose permanent-death confirmation wording",
            zh.ContainsKey("MEASFR_Reclamation_Confirm_Decompose")
            && zh["MEASFR_Reclamation_Confirm_Decompose"] == "分解将使{0}永久死亡，无法再解封。");
        Check("en permanent-death confirmation wording",
            en.ContainsKey("MEASFR_Reclamation_Confirm_Smelt")
            && en["MEASFR_Reclamation_Confirm_Smelt"].Contains("permanently kill")
            && en["MEASFR_Reclamation_Confirm_Smelt"].Contains("never be unsealed"));
        Check("zh success wording example material",
            zh.ContainsKey("MEASFR_Reclamation_Succeeded_Smelt")
            && zh["MEASFR_Reclamation_Succeeded_Smelt"] == "{0}的{1}雕像已熔炼，获得{2} {3}。");
        Check("zh no recoverable material wording",
            zh.ContainsKey("MEASFR_Reclamation_Reason_NoRecoverableMaterial")
            && zh["MEASFR_Reclamation_Reason_NoRecoverableMaterial"] == "暂无可回收材料");

        CheckAnimalYield(repo);
        return Finish();
    }

    private static List<Dictionary<string, string>> ReadCsvRows(string path)
    {
        string[] lines = File.ReadAllLines(path);
        List<string> headers = ParseCsvLine(lines[0]);
        List<Dictionary<string, string>> rows = new List<Dictionary<string, string>>();
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                continue;
            }

            List<string> fields = ParseCsvLine(lines[i]);
            Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int c = 0; c < headers.Count; c++)
            {
                row[headers[c]] = c < fields.Count ? fields[c] : string.Empty;
            }

            rows.Add(row);
        }

        return rows;
    }

    private static void CheckAnimalYield(string repo)
    {
        string animalsCsv = Path.Combine(repo, "Tests", "AnimalLogicCheck", "Cases", "36-Animals.csv");
        Check("B 36-2 animal sample table found", File.Exists(animalsCsv), animalsCsv);
        if (!File.Exists(animalsCsv))
        {
            return;
        }

        List<Dictionary<string, string>> rows = ReadCsvRows(animalsCsv);
        List<Dictionary<string, string>> regular = rows
            .Where(r => r["研究分组"] == "常规候选")
            .ToList();
        Check("B animal table has 61 rows / 56 regular formula candidates",
            rows.Count == 61 && regular.Count == 56,
            "rows=" + rows.Count + " regular=" + regular.Count);
        int[] skills = { 0, 5, 10, 15, 20 };
        string[] columns = { "技能0试算", "技能5试算", "技能10试算", "技能15试算", "技能20试算" };
        int cellFailures = 0;
        int cells = 0;
        foreach (Dictionary<string, string> row in regular)
        {
            float bodySize = float.Parse(row["基础体型"], CultureInfo.InvariantCulture);
            for (int i = 0; i < skills.Length; i++)
            {
                int expected = int.Parse(row[columns[i]], CultureInfo.InvariantCulture);
                int direct = AsfrReclamationRules.ComputeAnimalOutputCount(skills[i], bodySize);
                int unified = AsfrReclamationRules.ComputeReclamationOutputCount(
                    skills[i],
                    AsfrReclamationTargetKind.Animal,
                    bodySize);
                bool ok = direct == expected && unified == expected;
                cells++;
                if (!ok)
                {
                    cellFailures++;
                }

                Check(
                    "B CSV " + row["DefName"] + " skill=" + skills[i] + " output=" + expected,
                    ok,
                    "bodySize=" + row["基础体型"] + " direct=" + direct + " unified=" + unified);
            }
        }

        Check("B 56 regular samples x 5 skill tiers = 280 exact animal yield cells",
            cells == 280 && cellFailures == 0,
            "cells=" + cells + " failures=" + cellFailures);

        Check("B representative Rat 0/10/15 = 2/6/8",
            AsfrReclamationRules.ComputeAnimalOutputCount(0, 0.2f) == 2
            && AsfrReclamationRules.ComputeAnimalOutputCount(10, 0.2f) == 6
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, 0.2f) == 8);
        Check("B representative Hare 0/10/15 = 2/6/8",
            AsfrReclamationRules.ComputeAnimalOutputCount(0, 0.2f) == 2
            && AsfrReclamationRules.ComputeAnimalOutputCount(10, 0.2f) == 6
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, 0.2f) == 8);
        Check("B representative Megasloth/Thrumbo 0/10/15 = 25/35/40",
            AsfrReclamationRules.ComputeAnimalOutputCount(0, 4f) == 25
            && AsfrReclamationRules.ComputeAnimalOutputCount(10, 4f) == 35
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, 4f) == 40);
        Check("B representative humanlike 0/10/15 = 10/30/40 and ignores body size",
            AsfrReclamationRules.ComputeReclamationOutputCount(0, AsfrReclamationTargetKind.Humanlike, float.NaN) == 10
            && AsfrReclamationRules.ComputeReclamationOutputCount(10, AsfrReclamationTargetKind.Humanlike, 0.2f) == 30
            && AsfrReclamationRules.ComputeReclamationOutputCount(15, AsfrReclamationTargetKind.Humanlike, 4f) == 40);
        Check("B representative Muffalo 0/10/15 = 17/32/40",
            AsfrReclamationRules.ComputeAnimalOutputCount(0, 2.4f) == 17
            && AsfrReclamationRules.ComputeAnimalOutputCount(10, 2.4f) == 32
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, 2.4f) == 40);
        Check("B representative Cobra 0/10/15 = 2/7/10",
            AsfrReclamationRules.ComputeAnimalOutputCount(0, 0.25f) == 2
            && AsfrReclamationRules.ComputeAnimalOutputCount(10, 0.25f) == 7
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, 0.25f) == 10);

        int[] allSkills = { -100, -5, 0, 1, 5, 10, 15, 16, 100 };
        int humanMismatches = 0;
        foreach (int skill in allSkills)
        {
            int oldWay = AsfrReclamationRules.ComputeOutputCount(skill);
            foreach (float ignored in new[] { 0f, 0.2f, 4f, float.NaN, float.PositiveInfinity })
            {
                if (AsfrReclamationRules.ComputeReclamationOutputCount(
                        skill,
                        AsfrReclamationTargetKind.Humanlike,
                        ignored) != oldWay)
                {
                    humanMismatches++;
                }
            }
        }
        Check("B humanlike fixed formula remains old ComputeOutputCount for all skill clamps and any body field",
            humanMismatches == 0, "mismatches=" + humanMismatches);

        float[] invalidSizes = { 0f, -0.0001f, float.NaN, float.PositiveInfinity, float.NegativeInfinity };
        bool invalidZero = invalidSizes.All(s => AsfrReclamationRules.ComputeAnimalOutputCount(15, s) == 0);
        Check("B zero/negative/NaN/infinite body sizes yield zero and are invalid",
            invalidZero && invalidSizes.All(s => !AsfrAnimalPolicy.IsValidBodySize(s)));
        Check("B positive tiny size that floors to zero is rejected as an order output",
            AsfrReclamationRules.ComputeAnimalOutputCount(0, 0.001f) == 0
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, float.Epsilon) == 0
            && !AsfrReclamationRules.IsValidReclamationOutput(
                0, AsfrReclamationTargetKind.Animal, 1, 0.001f, 0));
        Check("B extreme finite large size and S>=7 cap at 40",
            AsfrReclamationRules.ComputeAnimalOutputCount(0, 7f) == 40
            && AsfrReclamationRules.ComputeAnimalOutputCount(0, 1e20f) == 40
            && AsfrReclamationRules.ComputeAnimalOutputCount(0, float.MaxValue) == 40
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, float.MaxValue) == 40);
        Check("B skill clamps below 0 and above 15",
            AsfrReclamationRules.ComputeAnimalOutputCount(-100, 4f)
                == AsfrReclamationRules.ComputeAnimalOutputCount(0, 4f)
            && AsfrReclamationRules.ComputeAnimalOutputCount(16, 4f)
                == AsfrReclamationRules.ComputeAnimalOutputCount(15, 4f));
        Check("B float boundary samples match decimal-table intent (not 6.9999999 -> 6)",
            AsfrReclamationRules.ComputeAnimalOutputCount(5, 0.35f) == 7
            && AsfrReclamationRules.ComputeAnimalOutputCount(5, 0.45f) == 9
            && AsfrReclamationRules.ComputeAnimalOutputCount(0, 0.7f) == 7
            && AsfrReclamationRules.ComputeAnimalOutputCount(0, 1.4f) == 12
            && AsfrReclamationRules.ComputeAnimalOutputCount(0, 0.2f) == 2);
        Check("B S=1 boundary keeps H; tiny positive boundary can yield one at H=40",
            AsfrReclamationRules.ComputeAnimalOutputCount(0, 1f) == 10
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, 1f) == 40
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, 0.025f) == 1
            && AsfrReclamationRules.ComputeAnimalOutputCount(0, 0.025f) == 0);
        Check("B S>1 interpolation reaches exactly the 40 cap at S=7",
            AsfrReclamationRules.ComputeAnimalOutputCount(0, 4f) == 25
            && AsfrReclamationRules.ComputeAnimalOutputCount(5, 4f) == 30
            && AsfrReclamationRules.ComputeAnimalOutputCount(10, 4f) == 35
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, 4f) == 40);

        Check("B formula versions: legacy 0 and current 1 humanlike accepted; animals require 1",
            AsfrReclamationRules.IsSupportedFormulaVersion(AsfrReclamationTargetKind.Humanlike, 0)
            && AsfrReclamationRules.IsSupportedFormulaVersion(AsfrReclamationTargetKind.Humanlike, 1)
            && AsfrReclamationRules.IsSupportedFormulaVersion(AsfrReclamationTargetKind.Animal, 1)
            && !AsfrReclamationRules.IsSupportedFormulaVersion(AsfrReclamationTargetKind.Animal, 0)
            && !AsfrReclamationRules.IsSupportedFormulaVersion(AsfrReclamationTargetKind.Animal, 2)
            && !AsfrReclamationRules.IsSupportedFormulaVersion((AsfrReclamationTargetKind)0, 1));
        Check("B old pre-#36-2 humanlike order validates unchanged with no size snapshot",
            AsfrReclamationRules.IsValidReclamationOutput(
                10, AsfrReclamationTargetKind.Humanlike, 0, 0f, 30)
            && AsfrReclamationRules.IsValidReclamationOutput(
                15, AsfrReclamationTargetKind.Humanlike, 1, 0f, 40));
        Check("B humanlike orders are not loosened to animal low-yield outputs",
            AsfrReclamationRules.ComputeReclamationOutputCount(
                0, AsfrReclamationTargetKind.Humanlike, 0.2f) == 10
            && !AsfrReclamationRules.IsValidReclamationOutput(
                0, AsfrReclamationTargetKind.Humanlike, 1, 0.2f, 2)
            && !AsfrReclamationRules.IsOutputCountAllowed(AsfrReclamationTargetKind.Humanlike, 9));
        Check("B animal orders legitimately allow 1..40 while humanlike stays 10..40",
            AsfrReclamationRules.IsValidReclamationOutput(
                0, AsfrReclamationTargetKind.Animal, 1, 0.2f, 2)
            && AsfrReclamationRules.IsValidReclamationOutput(
                15, AsfrReclamationTargetKind.Animal, 1, 4f, 40)
            && AsfrReclamationRules.IsOutputCountAllowed(AsfrReclamationTargetKind.Animal, 1)
            && !AsfrReclamationRules.IsOutputCountAllowed(AsfrReclamationTargetKind.Animal, 0)
            && !AsfrReclamationRules.IsOutputCountAllowed(AsfrReclamationTargetKind.Animal, 41)
            && !AsfrReclamationRules.IsValidReclamationOutput(
                0, AsfrReclamationTargetKind.Animal, 1, 0.2f, 3)
            && !AsfrReclamationRules.IsValidReclamationOutput(
                0, AsfrReclamationTargetKind.Animal, 1, 0.2f, 5)
            && !AsfrReclamationRules.IsValidReclamationOutput(
                0, AsfrReclamationTargetKind.Animal, 0, 0.2f, 2)
            && !AsfrReclamationRules.IsValidReclamationOutput(
                0, (AsfrReclamationTargetKind)99, 1, 0.2f, 2));
        Check("B zero-yield and >40 orders are refused",
            !AsfrReclamationRules.IsValidReclamationOutput(
                0, AsfrReclamationTargetKind.Animal, 1, 0.01f, 0)
            && AsfrReclamationRules.ComputeAnimalOutputCount(15, 100f) == 40
            && !AsfrReclamationRules.IsValidReclamationOutput(
                15, AsfrReclamationTargetKind.Animal, 1, 100f, 41));

        AsfrReclamationOrder legacyOrder = new AsfrReclamationOrder();
        Check("B old humanlike orders default to Humanlike/formulaVersion 0 and no body snapshot",
            legacyOrder.targetKind == AsfrReclamationTargetKind.Humanlike
            && legacyOrder.formulaVersion == 0
            && legacyOrder.targetBodySizeSnapshot == 0f
            && legacyOrder.bodySizeSnapshotVersion == 0
            && string.IsNullOrEmpty(legacyOrder.bodySizeSnapshotSource)
            && string.IsNullOrEmpty(legacyOrder.targetRaceDefNameSnapshot));
        string modelSource = File.ReadAllText(Path.Combine(
            repo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", "Reclamation", "AsfrReclamationModel.cs"));
        Check("B order persists target category, formula version and full body-size snapshot identity",
            modelSource.Contains("MEASFR_ReclamationOrder_TargetKind", StringComparison.Ordinal)
            && modelSource.Contains("MEASFR_ReclamationOrder_FormulaVersion", StringComparison.Ordinal)
            && modelSource.Contains("MEASFR_ReclamationOrder_TargetBodySize", StringComparison.Ordinal)
            && modelSource.Contains("MEASFR_ReclamationOrder_BodySizeVersion", StringComparison.Ordinal)
            && modelSource.Contains("MEASFR_ReclamationOrder_BodySizeSource", StringComparison.Ordinal)
            && modelSource.Contains("MEASFR_ReclamationOrder_TargetRace", StringComparison.Ordinal));
    }

    private static Dictionary<string, string> ReadLanguage(string path)
    {
        Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
        XDocument doc = XDocument.Load(path);
        foreach (XElement element in doc.Root.Elements())
        {
            result[element.Name.LocalName] = element.Value;
        }

        return result;
    }

    private static int Finish()
    {
        Console.WriteLine("SUMMARY passed=" + passed + " failed=" + failed);
        if (failed > 0)
        {
            Console.WriteLine("FAILED: " + string.Join(" ; ", failures));
            return 1;
        }

        return 0;
    }
}
