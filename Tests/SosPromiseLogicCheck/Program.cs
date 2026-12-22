using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MindExpansion.ASFR;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using Verse;

// Offline 39-1 checks only. This process never starts RimWorld and does not claim
// live-map, Scribe round-trip, caravan holding-chain or UI evidence. It verifies
// the independent Def contract, bilingual injection shape, pure promise-record
// transitions and the narrow source/reflection wiring.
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
        for (int i = 0; i < 14 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "Quests", "Asfr_SosQuest.xml")))
            {
                return dir.FullName;
            }
        }

        dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 14 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MindExpansion_ASFR", "Defs", "Quests", "Asfr_SosQuest.xml")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    private static List<string> Rules(XElement container)
    {
        XElement list = container.Element("rulesStrings");
        return list == null
            ? new List<string>()
            : list.Elements("li").Select(e => e.Value.Trim()).ToList();
    }

    private static string Child(XElement e, string name)
    {
        XElement c = e.Element(name);
        return c != null ? c.Value.Trim() : null;
    }

    private static List<string> Tokens(string text)
    {
        return Regex.Matches(text ?? string.Empty, @"\[([A-Za-z][A-Za-z0-9_]*)\]")
            .Cast<Match>()
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
    }

    private static bool SameTokenSet(string a, string b)
    {
        return Tokens(a).SequenceEqual(Tokens(b), StringComparer.Ordinal);
    }

    private static bool HasCjk(string text)
    {
        return !string.IsNullOrEmpty(text) && text.Any(c => c >= '\u4e00' && c <= '\u9fff');
    }

    private static Dictionary<string, string> LoadInjectedOrKeyed(string path)
    {
        XDocument doc = XDocument.Load(path);
        return doc.Root.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value, StringComparer.Ordinal);
    }

    private static string StripComments(string source)
    {
        return Regex.Replace(source, @"//[^\r\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);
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

    private static AsfrSosPromiseRecord NewRecord(int questId, int pawnId, int tile)
    {
        return new AsfrSosPromiseRecord
        {
            questId = questId,
            originalPawnId = pawnId,
            originalPawnNameSnapshot = "Same Original",
            originTile = tile,
            registeredTick = 100,
            state = AsfrSosPromiseState.Registered
        };
    }

    private static AsfrSosPromiseRecord ClonePersistent(AsfrSosPromiseRecord r)
    {
        return new AsfrSosPromiseRecord
        {
            questId = r.questId,
            originalPawnId = r.originalPawnId,
            originalPawnNameSnapshot = r.originalPawnNameSnapshot,
            originTile = r.originTile,
            originMapUniqueId = r.originMapUniqueId,
            statueUid = r.statueUid,
            state = r.state,
            registeredTick = r.registeredTick,
            sealedTick = r.sealedTick,
            materializedTick = r.materializedTick,
            fulfilledTick = r.fulfilledTick,
            fulfilledByPawnId = r.fulfilledByPawnId,
            sealAttempts = r.sealAttempts,
            joinAttempts = r.joinAttempts,
            joinNotificationCount = r.joinNotificationCount,
            lastError = r.lastError
        };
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

        Check("repo root found", repo != null && Directory.Exists(repo), repo ?? "null");
        if (repo == null)
        {
            return Finish();
        }

        RunDefinitionsAndIsolation(repo, rimworld);
        RunBilingualText(repo);
        RunRecordStateMachine(repo);
        RunSourceWiring(repo);
        RunReflectionContract();
        return Finish();
    }

    private static void RunDefinitionsAndIsolation(string repo, string rimworld)
    {
        Console.WriteLine("[SOS] definitions / vanilla isolation");
        string modRoot = Path.Combine(repo, "MindExpansion_ASFR");
        XDocument questDoc = XDocument.Load(Path.Combine(modRoot, "Defs", "Quests", "Asfr_SosQuest.xml"));
        XDocument siteDoc = XDocument.Load(Path.Combine(modRoot, "Defs", "Quests", "Asfr_SosSite.xml"));
        XElement quest = questDoc.Descendants("QuestScriptDef")
            .SingleOrDefault(e => Child(e, "defName") == AsfrSosRules.QuestScriptDefName);
        Check("independent QuestScriptDef exists once", quest != null, AsfrSosRules.QuestScriptDefName);
        if (quest == null)
        {
            return;
        }

        Check("quest follows vanilla population/min-points/auto-accept flags",
            Child(quest, "rootSelectionWeight") == "1"
            && Child(quest, "rootMinPoints") == "0"
            && Child(quest, "rootIncreasesPopulation") == "true"
            && Child(quest, "autoAccept") == "true");
        List<string> names = Rules(quest.Element("questNameRules"));
        List<string> descs = Rules(quest.Element("questDescriptionRules"));
        Check("quest has four authored name rules", names.Count == 4, "count=" + names.Count);
        Check("quest has main description plus optional related-pawn helpers", descs.Count == 3, "count=" + descs.Count);
        Check("quest is always the self-caller path (no asker generator/description)",
            !questDoc.ToString().Contains("asker")
            && !questDoc.Descendants().Any(e => e.Name.LocalName.Contains("GetPawn")));

        XElement root = quest.Element("root");
        Check("root is vanilla-style QuestNode_Sequence", root != null && (string)root.Attribute("Class") == "QuestNode_Sequence");
        List<XElement> top = root.Element("nodes").Elements("li").ToList();
        int registerIndex = top.FindIndex(e => ((string)e.Attribute("Class") ?? "").EndsWith("QuestNode_RegisterAsfrSosPromise", StringComparison.Ordinal));
        int generateIndex = top.FindIndex(e =>
            top.IndexOf(e) >= 0
            && ((string)e.Attribute("Class") ?? "") == "QuestNode_SubScript"
            && Child(e, "def") == "Util_GenerateSite");
        int spawnIndex = top.FindIndex(e => ((string)e.Attribute("Class") ?? "") == "QuestNode_SpawnWorldObjects");
        Check("ASFR registration node appears exactly once", top.Count(e => ((string)e.Attribute("Class") ?? "").Contains("QuestNode_RegisterAsfrSosPromise")) == 1 && registerIndex >= 0);
        Check("registration runs after vanilla Util_GenerateSite and before world spawn",
            generateIndex >= 0 && registerIndex > generateIndex && spawnIndex > registerIndex,
            "generate=" + generateIndex + " register=" + registerIndex + " spawn=" + spawnIndex);

        string[] reusedTopNodes =
        {
            "QuestNode_GetMap", "QuestNode_GetSiteTile", "QuestNode_ViolentQuestsAllowed",
            "QuestNode_GetSitePartDefsByTagsAndFaction", "QuestNode_GetDefaultSitePartsParams",
            "QuestNode_WorldObjectTimeout", "QuestNode_AddPawnReward", "QuestNode_NoWorldObject"
        };
        foreach (string cls in reusedTopNodes)
        {
            Check("reuses vanilla top node " + cls, top.Count(e => ((string)e.Attribute("Class") ?? "") == cls) == 1);
        }

        string[] reusedSubScripts =
        {
            "Util_RandomizePointsChallengeRating", "Util_GetDefaultRewardValueFromPoints",
            "Util_AdjustPointsForDistantFight", "Util_GenerateSite"
        };
        foreach (string def in reusedSubScripts)
        {
            Check("reuses vanilla subscript " + def,
                top.Any(e => ((string)e.Attribute("Class") ?? "") == "QuestNode_SubScript" && Child(e, "def") == def));
        }

        XElement timeout = top.Single(e => ((string)e.Attribute("Class") ?? "") == "QuestNode_WorldObjectTimeout");
        Check("timeout: same 7-15 day rule and map-generation disable signal",
            Child(timeout, "isQuestTimeout") == "true"
            && Child(timeout, "delayTicks") == "$(randInt(7,15)*60000)"
            && Child(timeout, "inSignalDisable") == "site.MapGenerated"
            && Child(timeout, "worldObject") == "$site");
        XElement timeoutSeq = timeout.Element("node");
        string[] timeoutClasses = timeoutSeq.Element("nodes").Elements("li")
            .Select(e => (string)e.Attribute("Class") ?? "").ToArray();
        Check("timeout: letter then QuestNode_End Fail (vanilla expiry rules)",
            timeoutSeq.Attribute("Class") != null
            && (string)timeoutSeq.Attribute("Class") == "QuestNode_Sequence"
            && timeoutClasses.Contains("QuestNode_Letter")
            && timeoutClasses.Contains("QuestNode_End")
            && Child(timeoutSeq.Descendants("li").Last(), "outcome") == "Fail");
        Check("timeout letter uses ASFR bilingual keys, not vanilla text replacement",
            timeout.Descendants().Any(e => (string)e.Attribute("TKey") == "MEASFR_Sos_ExpiredLabel")
            && timeout.Descendants().Any(e => (string)e.Attribute("TKey") == "MEASFR_Sos_ExpiredText"));

        XElement reward = top.Single(e => ((string)e.Attribute("Class") ?? "") == "QuestNode_AddPawnReward");
        Check("reward preview still uses same refugee and arrival-used signal only",
            Child(reward, "pawn") == "$refugee"
            && Child(reward, "inSignalChoiceUsed") == "site.MapGenerated"
            && Child(reward, "rewardDetailsHidden") == "true");
        XElement noObject = top.Single(e => ((string)e.Attribute("Class") ?? "") == "QuestNode_NoWorldObject");
        Check("vanilla NoWorldObject still ends the quest on site removal",
            Child(noObject, "worldObject") == "$site"
            && noObject.Element("node") != null
            && (string)noObject.Element("node").Attribute("Class") == "QuestNode_End");

        XElement tagNode = top.Single(e => ((string)e.Attribute("Class") ?? "") == "QuestNode_GetSitePartDefsByTagsAndFaction");
        List<XElement> tagEntries = tagNode.Element("sitePartsTags").Elements("li").ToList();
        Check("quest candidate tags: only ASFR tag plus vanilla threat tag",
            tagEntries.Count == 2
            && Child(tagEntries[0], "tag") == AsfrSosRules.SitePartTag
            && Child(tagEntries[1], "tag") == "DownedRefugeeQuestThreat"
            && Child(tagEntries[1], "chance") == "$siteThreatChance",
            "tags=" + string.Join(",", tagEntries.Select(e => Child(e, "tag"))));
        Check("new main candidate tag is not vanilla DownedRefugee",
            tagEntries.All(e => Child(e, "tag") != "DownedRefugee"));

        XElement sitePart = siteDoc.Descendants("SitePartDef")
            .SingleOrDefault(e => Child(e, "defName") == AsfrSosRules.SitePartDefName);
        XElement genStep = siteDoc.Descendants("GenStepDef")
            .SingleOrDefault(e => Child(e, "defName") == AsfrSosRules.GenStepDefName);
        Check("independent SitePartDef exists once", sitePart != null);
        Check("independent GenStepDef exists once", genStep != null);
        if (sitePart != null)
        {
            List<string> tags = sitePart.Element("tags").Elements("li").Select(e => e.Value.Trim()).ToList();
            Check("SitePartDef reuses vanilla DownedRefugee site worker",
                Child(sitePart, "workerClass") == "SitePartWorker_DownedRefugee");
            Check("SitePartDef carries exactly the own tag, never vanilla DownedRefugee",
                tags.Count == 1 && tags[0] == AsfrSosRules.SitePartTag,
                string.Join(",", tags));
            Check("SitePartDef retains vanilla population/countdown/inspect/GravShip fields",
                Child(sitePart, "increasesPopulation") == "true"
                && Child(sitePart, "forceExitAndRemoveMapCountdownDurationDays") == "16"
                && Child(sitePart, "handlesWorldObjectTimeoutInspectString") == "true"
                && Child(sitePart, "gravShipsCanLandOn") == "true");
        }

        if (genStep != null)
        {
            XElement gen = genStep.Element("genStep");
            Check("GenStepDef links only to ASFR SitePartDef and ASFR gen class",
                Child(genStep, "linkWithSite") == AsfrSosRules.SitePartDefName
                && gen != null
                && (string)gen.Attribute("Class") == "MindExpansion.ASFR.GenStep_AsfrSosRefugee"
                && Child(gen, "count") == "1"
                && Child(gen, "nearMapCenter") == "true");
            Check("GenStep order matches vanilla 1600", Child(genStep, "order") == "1600");
        }

        // Scan every Def in our mod copy for shadowing or accidentally popping the new tag.
        List<XElement> modDefs = new List<XElement>();
        foreach (string xml in Directory.GetFiles(modRoot, "*.xml", SearchOption.AllDirectories))
        {
            string rel = xml.Substring(modRoot.Length).Replace('\\', '/');
            if (!rel.StartsWith("/Defs/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            XDocument doc = XDocument.Load(xml);
            if (doc.Root != null && doc.Root.Name.LocalName == "Defs")
            {
                modDefs.AddRange(doc.Root.Elements());
            }
        }

        Check("ASFR mod never defines/replaces vanilla OpportunitySite_DownedRefugee",
            !modDefs.Any(e => e.Name.LocalName == "QuestScriptDef" && Child(e, "defName") == "OpportunitySite_DownedRefugee"));
        Check("ASFR mod never defines/replaces vanilla DownedRefugee SitePartDef or GenStepDef",
            !modDefs.Any(e => (e.Name.LocalName == "SitePartDef" || e.Name.LocalName == "GenStepDef") && Child(e, "defName") == "DownedRefugee"));
        Check("ASFR mod defines each new quest/site/gen DefName exactly once",
            modDefs.Count(e => e.Name.LocalName == "QuestScriptDef" && Child(e, "defName") == AsfrSosRules.QuestScriptDefName) == 1
            && modDefs.Count(e => e.Name.LocalName == "SitePartDef" && Child(e, "defName") == AsfrSosRules.SitePartDefName) == 1
            && modDefs.Count(e => e.Name.LocalName == "GenStepDef" && Child(e, "defName") == AsfrSosRules.GenStepDefName) == 1);
        Check("no mod SitePartDef is tagged with vanilla candidate tag or threat tag",
            !modDefs.Where(e => e.Name.LocalName == "SitePartDef")
                .SelectMany(e => e.Element("tags") != null ? e.Element("tags").Elements("li") : Enumerable.Empty<XElement>())
                .Any(e => e.Value.Trim() == "DownedRefugee" || e.Value.Trim() == "DownedRefugeeQuestThreat"));

        if (string.IsNullOrEmpty(rimworld))
        {
            Check("RimWorldDir supplied for vanilla non-replacement comparison", false, "RimWorldDir missing");
            return;
        }

        string core = Path.Combine(rimworld, "Data", "Core", "Defs");
        XDocument vanillaQuestDoc = XDocument.Load(Path.Combine(core, "QuestScriptDefs", "Script_DownedRefugee.xml"));
        XDocument vanillaSiteDoc = XDocument.Load(Path.Combine(core, "Sites", "Parts", "DownedRefugee.xml"));
        XElement vanillaQuest = vanillaQuestDoc.Descendants("QuestScriptDef")
            .SingleOrDefault(e => Child(e, "defName") == "OpportunitySite_DownedRefugee");
        XElement vanillaSite = vanillaSiteDoc.Descendants("SitePartDef")
            .SingleOrDefault(e => Child(e, "defName") == "DownedRefugee");
        Check("RimWorld 1.6.4871 vanilla DownedRefugee quest and part are present",
            vanillaQuest != null && vanillaSite != null);
        if (vanillaQuest != null && vanillaSite != null)
        {
            Check("vanilla DownedRefugee keeps its own worker, dummies GenStep, candidate tag and timer shape",
                Child(vanillaSite, "workerClass") == "SitePartWorker_DownedRefugee"
                && vanillaSiteDoc.Descendants("GenStepDef").Any(e => (string)e.Element("genStep").Attribute("Class") == "GenStep_DownedRefugee")
                && vanillaSite.Element("tags").Elements("li").Select(e => e.Value.Trim()).SequenceEqual(new[] { "DownedRefugee" })
                && Child(vanillaQuest, "rootSelectionWeight") == "1"
                && Child(vanillaQuest, "rootIncreasesPopulation") == "true"
                && Child(vanillaQuest, "autoAccept") == "true"
                && vanillaQuest.Descendants().Single(e => (string)e.Attribute("Class") == "QuestNode_WorldObjectTimeout")
                    .Element("delayTicks").Value.Trim() == "$(randInt(7,15)*60000)");
            Check("vanilla DownedRefugee was not retagged or given the ASFR candidate tag",
                !vanillaQuestDoc.ToString().Contains(AsfrSosRules.SitePartTag)
                && !vanillaSiteDoc.ToString().Contains(AsfrSosRules.SitePartTag)
                && !vanillaSiteDoc.ToString().Contains("GenStep_AsfrSosRefugee"));
        }
    }

    private static void RunBilingualText(string repo)
    {
        Console.WriteLine("[SOS] bilingual rules, lab/join/expiry text");
        string root = Path.Combine(repo, "MindExpansion_ASFR");
        XDocument questDoc = XDocument.Load(Path.Combine(root, "Defs", "Quests", "Asfr_SosQuest.xml"));
        XElement quest = questDoc.Descendants("QuestScriptDef")
            .Single(e => Child(e, "defName") == AsfrSosRules.QuestScriptDefName);
        List<string> enNames = Rules(quest.Element("questNameRules"));
        List<string> enDesc = Rules(quest.Element("questDescriptionRules"));

        string zhInjectPath = Path.Combine(root, "Languages", "ChineseSimplified", "DefInjected", "QuestScriptDef", "Asfr_SosQuest.xml");
        Dictionary<string, string> zh = LoadInjectedOrKeyed(zhInjectPath);
        string prefix = AsfrSosRules.QuestScriptDefName;
        List<string> zhNames = new List<string>();
        for (int i = 0; i < enNames.Count; i++)
        {
            string value;
            Check("Chinese questNameRules index " + i + " injected", zh.TryGetValue(prefix + ".questNameRules.rulesStrings." + i, out value) && !string.IsNullOrWhiteSpace(value));
            Check("Chinese name has questName rule head " + i, 
                value != null && value.StartsWith("questName->", StringComparison.Ordinal));
            zhNames.Add(value ?? "");
        }

        List<string> zhDesc = new List<string>();
        for (int i = 0; i < enDesc.Count; i++)
        {
            string value;
            Check("Chinese questDescriptionRules index " + i + " injected", zh.TryGetValue(prefix + ".questDescriptionRules.rulesStrings." + i, out value) && !string.IsNullOrWhiteSpace(value));
            zhDesc.Add(value ?? "");
        }

        Check("Chinese description has questDescription rule head",
                zhDesc[0].StartsWith("questDescription->", StringComparison.Ordinal));
        Check("no unexpected quest rule injection keys", zh.Count == enNames.Count + enDesc.Count, "keys=" + zh.Count);
        Check("all four Chinese quest names contain Chinese text", zhNames.Count == 4 && zhNames.All(HasCjk));
        Check("main English description conveys radio call + stiffness + joining promise + site/time",
            enDesc[0].Contains("radio call")
            && enDesc[0].Contains("stiffness")
            && enDesc[0].Contains("promises to join")
            && enDesc[0].Contains("[allSitePartsDescriptionsExceptFirst]")
            && enDesc[0].Contains("before the signal is lost")
            && !enDesc[0].Contains("wounded"));
        Check("main Chinese description is original Chinese text with matching grammar tokens",
            HasCjk(zhDesc[0])
            && zhDesc[0].Contains("电台")
            && zhDesc[0].Contains("承诺")
            && Tokens(zhDesc[0]).All(t => Tokens(enDesc[0]).Contains(t))
            && new[] { "refugee_nameDef", "refugee_age", "refugee_title", "refugee_pronoun", "refugee_objective", "allSitePartsDescriptionsExceptFirst", "pawnInvolvedInQuestInfo" }
                .All(t => Tokens(zhDesc[0]).Contains(t)),
            "en=" + string.Join(",", Tokens(enDesc[0])) + " zh=" + string.Join(",", Tokens(zhDesc[0])));
        Check("optional related-pawn helper remains structurally identical in both languages",
            enDesc.Count == 3 && zhDesc.Count == 3 && enDesc[1] == zhDesc[1] && enDesc[2] == zhDesc[2]);
        Check("Chinese names preserve both Pawn-name grammar tokens where English uses them",
            SameTokenSet(enNames[2], zhNames[2]) && SameTokenSet(enNames[3], zhNames[3]));

        string enSiteInject = Path.Combine(root, "Defs", "Quests", "Asfr_SosSite.xml");
        Dictionary<string, string> siteZh = LoadInjectedOrKeyed(Path.Combine(root, "Languages", "ChineseSimplified", "DefInjected", "SitePartDef", "Asfr_SosSite.xml"));
        XElement siteDef = XDocument.Load(enSiteInject).Descendants("SitePartDef").Single(e => Child(e, "defName") == AsfrSosRules.SitePartDefName);
        Check("Chinese site label and description are injected and original",
            siteZh.ContainsKey(AsfrSosRules.SitePartDefName + ".label")
            && HasCjk(siteZh[AsfrSosRules.SitePartDefName + ".label"])
            && siteZh.ContainsKey(AsfrSosRules.SitePartDefName + ".description")
            && HasCjk(siteZh[AsfrSosRules.SitePartDefName + ".description"])
            && Child(siteDef, "label") != siteZh[AsfrSosRules.SitePartDefName + ".label"]
            && Child(siteDef, "description") != siteZh[AsfrSosRules.SitePartDefName + ".description"]);

        Dictionary<string, string> enKeyed = LoadInjectedOrKeyed(Path.Combine(root, "Languages", "English", "Keyed", "Asfr_Sos_Keys.xml"));
        Dictionary<string, string> zhKeyed = LoadInjectedOrKeyed(Path.Combine(root, "Languages", "ChineseSimplified", "Keyed", "Asfr_Sos_Keys.xml"));
        string[] requiredKeys =
        {
            AsfrSosRules.SourceKey, "MEASFR_Sos_JoinLetterLabel", "MEASFR_Sos_JoinLetterText",
            "MEASFR_Sos_ExpiredLabel", "MEASFR_Sos_ExpiredText"
        };
        foreach (string key in requiredKeys)
        {
            Check("new keyed text exists in English and Chinese: " + key,
                enKeyed.ContainsKey(key) && zhKeyed.ContainsKey(key)
                && !string.IsNullOrWhiteSpace(enKeyed[key]) && HasCjk(zhKeyed[key]));
        }

        Check("source provenance label is bilingual",
            enKeyed[AsfrSosRules.SourceKey] == "SOS distress signal"
            && enKeyed[AsfrSosRules.SourceKey] != zhKeyed[AsfrSosRules.SourceKey]);
        Check("join letter format placeholder matches in both languages and is a post-success message",
            enKeyed["MEASFR_Sos_JoinLetterLabel"].Contains("{0}")
            && zhKeyed["MEASFR_Sos_JoinLetterLabel"].Contains("{0}")
            && enKeyed["MEASFR_Sos_JoinLetterText"].Contains("{0}")
            && zhKeyed["MEASFR_Sos_JoinLetterText"].Contains("{0}")
            && enKeyed["MEASFR_Sos_JoinLetterText"].Contains("has kept the promise")
            && enKeyed["MEASFR_Sos_JoinLetterText"].Contains("recovery continues"));
        Check("expiry letter is localized and keeps all three vanilla grammar tokens",
            SameTokenSet(enKeyed["MEASFR_Sos_ExpiredLabel"], zhKeyed["MEASFR_Sos_ExpiredLabel"])
            && SameTokenSet(enKeyed["MEASFR_Sos_ExpiredText"], zhKeyed["MEASFR_Sos_ExpiredText"])
            && Tokens(enKeyed["MEASFR_Sos_ExpiredText"]).SequenceEqual(new[] { "refugee_nameDef", "refugee_objective", "resolvedQuestName" }));
    }

    private static void RunRecordStateMachine(string repo)
    {
        Console.WriteLine("[SOS] persistent record transitions / truth tables");
        for (int mask = 0; mask < 8; mask++)
        {
            bool alive = (mask & 1) != 0;
            bool recovering = (mask & 2) != 0;
            bool rescuer = (mask & 4) != 0;
            Check("post-commit gate truth " + mask.ToString("X2"),
                AsfrSosRules.CanSettleAfterOrdinaryUnseal(alive, recovering, rescuer) == (alive && recovering && rescuer));
        }

        foreach (AsfrSosPromiseState state in Enum.GetValues(typeof(AsfrSosPromiseState)).Cast<AsfrSosPromiseState>())
        {
            foreach (int noticeCount in new[] { 0, 1, 2 })
            {
                Check("letter-once gate " + state + " count=" + noticeCount,
                    AsfrSosRules.ShouldSendJoinLetter(state, noticeCount)
                        == (state == AsfrSosPromiseState.Fulfilled && noticeCount == 0));
            }
        }

        AsfrSosPromiseRecord r = NewRecord(391, 7001, 77);
        Check("new record is registered metadata only", r.state == AsfrSosPromiseState.Registered
            && r.questId == 391 && r.originalPawnId == 7001 && r.originTile == 77
            && r.statueUid.Length == 0 && r.joinNotificationCount == 0 && r.fulfilledByPawnId < 0);
        Check("unsealed promise is not join-letter eligible", !AsfrSosRules.ShouldSendJoinLetter(r.state, r.joinNotificationCount));
        Check("registered record refuses statue binding", !r.TryBindStatue(7001, "MEASFR-ST-A", 110));
        r.sealAttempts = 1;
        r.MarkSealQueued(110, 44, 77);
        Check("seal queues with map/tile/tick, still no UID guessed",
            r.state == AsfrSosPromiseState.SealQueued
            && r.sealedTick == 110 && r.originMapUniqueId == 44 && r.originTile == 77
            && r.statueUid.Length == 0);
        r.MarkSealQueued(999, 9999, 9999);
        Check("repeat MarkSealQueued is a no-op after leaving Registered",
            r.state == AsfrSosPromiseState.SealQueued && r.sealedTick == 110 && r.originMapUniqueId == 44);
        Check("queued pre-reconciliation record matches exact Pawn and accepts the committed lease UID for binding",
            r.MatchesUnsealSettlement(7001, "MEASFR-ST-A")
            && !r.MatchesUnsealSettlement(7002, "MEASFR-ST-A")
            && r.MatchesUnsealSettlement(7001, "MEASFR-ST-B")
            && !r.MatchesUnsealSettlement(7001, ""));
        r.originalPawnNameSnapshot = "A Completely Different Renamed Label";
        Check("display-name snapshot is never an identity key", r.MatchesUnsealSettlement(7001, "MEASFR-ST-A"));
        Check("reentry: wrong Pawn cannot bind", !r.TryBindStatue(7002, "MEASFR-ST-A", 120) && r.state == AsfrSosPromiseState.SealQueued);
        Check("reentry: empty UID cannot bind", !r.TryBindStatue(7001, "", 120) && r.statueUid.Length == 0);
        Check("exact materialization binds UID and becomes entrusted", r.TryBindStatue(7001, "MEASFR-ST-A", 120)
            && r.state == AsfrSosPromiseState.Entrusted && r.statueUid == "MEASFR-ST-A" && r.materializedTick == 120);
        Check("repeat identical bind is idempotent", r.TryBindStatue(7001, "MEASFR-ST-A", 999) && r.state == AsfrSosPromiseState.Entrusted && r.materializedTick == 120);
        Check("reentry: different statue UID refused without mutating binding", !r.TryBindStatue(7001, "MEASFR-ST-B", 130)
            && r.statueUid == "MEASFR-ST-A" && r.state == AsfrSosPromiseState.Entrusted);
        Check("entrusted settlement matches only exact Pawn and existing UID",
            r.MatchesUnsealSettlement(7001, "MEASFR-ST-A")
            && !r.MatchesUnsealSettlement(7002, "MEASFR-ST-A")
            && !r.MatchesUnsealSettlement(7001, "MEASFR-ST-B")
            && !r.MatchesUnsealSettlement(7001, ""));

        AsfrSosPromiseRecord cold = ClonePersistent(r);
        Check("cold-loaded copy keeps ID/UID/entrusted metadata", cold.state == AsfrSosPromiseState.Entrusted
            && cold.originalPawnId == 7001 && cold.statueUid == "MEASFR-ST-A"
            && cold.MatchesUnsealSettlement(7001, "MEASFR-ST-A"));
        Check("cold-load name change still matches by Pawn ID + statue UID",
            cold.originalPawnNameSnapshot == "A Completely Different Renamed Label"
            && cold.MatchesUnsealSettlement(7001, "MEASFR-ST-A"));
        var decoyName = new AsfrSosPromiseRecord { originalPawnId = 7001, originalPawnNameSnapshot = "Same Original", state = AsfrSosPromiseState.Entrusted, statueUid = "MEASFR-ST-A" };
        Check("same name on wrong Pawn ID is refused", !decoyName.MatchesUnsealSettlement(7002, "MEASFR-ST-A"));
        Check("before successful unseal the record stays owed, not fulfilled", cold.state == AsfrSosPromiseState.Entrusted && !AsfrSosRules.IsTerminal(cold.state));
        cold.MarkJoinFailed("none such test");
        Check("join-failure path is terminal and never sends a promise-kept notice",
            cold.state == AsfrSosPromiseState.JoinFailed && !AsfrSosRules.ShouldSendJoinLetter(cold.state, 0));

        // Fresh full success path, including a cold copy after the terminal state.
        AsfrSosPromiseRecord success = ClonePersistent(r);
        success.MarkFulfilled(9001, 60000);
        Check("fulfillment requires Entrusted and records rescuer/tick",
            success.state == AsfrSosPromiseState.Fulfilled && success.fulfilledTick == 60000 && success.fulfilledByPawnId == 9001);
        Check("one post-success letter is owed before it is emitted", AsfrSosRules.ShouldSendJoinLetter(success.state, success.joinNotificationCount));
        success.joinNotificationCount = 1;
        Check("the same fulfilled record never sends a second notice", !AsfrSosRules.ShouldSendJoinLetter(success.state, success.joinNotificationCount));
        AsfrSosPromiseRecord afterReload = ClonePersistent(success);
        Check("fulfilled state + notice count survive cold copy; no duplicate eligibility",
            afterReload.state == AsfrSosPromiseState.Fulfilled
            && afterReload.joinNotificationCount == 1
            && !afterReload.MatchesUnsealSettlement(7001, "MEASFR-ST-A")
            && !AsfrSosRules.ShouldSendJoinLetter(afterReload.state, afterReload.joinNotificationCount));
        Check("terminal fulfilled record refuses rebinding and all late failure transitions",
            !afterReload.TryBindStatue(7001, "MEASFR-ST-A", 70000)
            && afterReload.state == AsfrSosPromiseState.Fulfilled);
        afterReload.MarkSealFailed("late");
        afterReload.MarkJoinFailed("late");
        afterReload.MarkFulfilled(9002, 70001);
        Check("fulfilled record is immutable under late seal/join/fill calls",
            afterReload.state == AsfrSosPromiseState.Fulfilled
            && afterReload.fulfilledTick == 60000 && afterReload.fulfilledByPawnId == 9001
            && afterReload.lastError.Length == 0);

        AsfrSosPromiseRecord sealFail = ClonePersistent(r);
        sealFail.state = AsfrSosPromiseState.Registered;
        sealFail.statueUid = "";
        sealFail.MarkSealFailed("ApplyRejected");
        sealFail.MarkFulfilled(9001, 1);
        Check("seal failure is terminal, unforgeable as fulfilled, not letter-eligible",
            sealFail.state == AsfrSosPromiseState.SealFailed && sealFail.fulfilledTick < 0
            && !sealFail.MatchesUnsealSettlement(7001, "MEASFR-ST-A")
            && !sealFail.TryBindStatue(7001, "MEASFR-ST-A", 1)
            && !AsfrSosRules.ShouldSendJoinLetter(sealFail.state, 0));

        AsfrSosPromiseRecord queuedFail = ClonePersistent(r);
        queuedFail.state = AsfrSosPromiseState.SealQueued;
        queuedFail.statueUid = "";
        queuedFail.MarkSealFailed("ApplyRejected");
        Check("seal failure from queued state also terminal", queuedFail.state == AsfrSosPromiseState.SealFailed);

        Check("durable model has no timer or entertainment fields",
            !typeof(AsfrSosPromiseRecord).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Any(f => f.Name.IndexOf("timer", StringComparison.OrdinalIgnoreCase) >= 0
                    || f.Name.IndexOf("joy", StringComparison.OrdinalIgnoreCase) >= 0
                    || f.Name.IndexOf("due", StringComparison.OrdinalIgnoreCase) >= 0));
    }

    private static void RunSourceWiring(string repo)
    {
        Console.WriteLine("[SOS] single-hook wiring and non-replacement source assertions");
        string job = StripComments(Source(repo, Path.Combine("Jobs", "JobDriver_UnsealStatue.cs")));
        string hook = "AsfrSosPromiseRuntime.NotifyOrdinaryUnsealSucceeded(";
        int hookCount = Regex.Matches(job, Regex.Escape(hook)).Count;
        int hookIndex = job.IndexOf(hook, StringComparison.Ordinal);
        int beginRecovery = job.IndexOf("AsfrApi.BeginAntidoteRecovery(released)", StringComparison.Ordinal);
        int rollback = job.IndexOf("RollbackAfterFailedRecoveryStart(lease)", StringComparison.Ordinal);
        int split = job.IndexOf("carried.SplitOff(1)", StringComparison.Ordinal);
        int destroy = job.IndexOf("targetStatue.Destroy(DestroyMode.Vanish)", StringComparison.Ordinal);
        int unsealMessage = job.IndexOf("MEASFR_Statue_UnsealSucceeded", StringComparison.Ordinal);
        Check("exactly one ASFR SOS success hook in the ordinary unseal job", hookCount == 1 && hookIndex >= 0, "count=" + hookCount);
        Check("hook is after BeginAntidoteRecovery check and rollback branch",
            beginRecovery >= 0 && rollback >= 0 && hookIndex > beginRecovery && hookIndex > rollback);
        Check("hook is after irreversible success: one vial split, statue destroy and unseal success message",
            split >= 0 && destroy >= 0 && unsealMessage >= 0 && hookIndex > split && hookIndex > destroy && hookIndex > unsealMessage,
            "split=" + split + " destroy=" + destroy + " message=" + unsealMessage + " hook=" + hookIndex);
        Check("hook receives lease identities, never target statue after destruction",
            job.Contains("lease.releasedPawn,") && job.Contains("lease.rescuer,")
            && job.Contains("lease.statueUid,") && job.Contains("lease.originalPawn != null ? lease.originalPawn.thingIDNumber : -1"));

        string runtime = StripComments(Source(repo, Path.Combine("Quests", "AsfrSosPromiseRuntime.cs")));
        Check("runtime calls vanilla recruitment helper only after success gate",
            runtime.Contains("AsfrSosRules.CanSettleAfterOrdinaryUnseal(")
            && runtime.Contains("InteractionWorker_RecruitAttempt.DoRecruit(rescuer, releasedPawn, false)"));
        int recruitCall = runtime.IndexOf("InteractionWorker_RecruitAttempt.DoRecruit", StringComparison.Ordinal);
        string afterRecruit = recruitCall >= 0 ? runtime.Substring(recruitCall) : "";
        int recruitFailedLog = afterRecruit.IndexOf("rec.MarkJoinFailed(\"RecruitDidNotJoinPlayerFaction\")", StringComparison.Ordinal);
        int recruitSucceededMark = afterRecruit.IndexOf("rec.MarkFulfilled(rescuer.thingIDNumber, now);", StringComparison.Ordinal);
        int fulfilledLog = afterRecruit.IndexOf("Log.Message(AsfrSosRules.LogPrefix + \"fulfilled", StringComparison.Ordinal);
        Check("runtime verifies vanilla outcome before fulfilled state",
            runtime.Contains("releasedPawn.Faction != Faction.OfPlayer")
            && runtime.Contains("|| !releasedPawn.IsColonist)")
            && recruitCall >= 0 && recruitFailedLog > 0 && recruitSucceededMark > recruitFailedLog
            && fulfilledLog > recruitSucceededMark);
        Check("runtime never releases, rolls back, consumes or heals", !runtime.Contains("TryReleasePawn")
            && !runtime.Contains("BeginAntidoteRecovery") && !runtime.Contains("Rollback") && !runtime.Contains("SplitOff")
            && !runtime.Contains("RemoveHediff") && !runtime.Contains("Heal"));
        Check("runtime never spawns or creates a substitute pawn", !runtime.Contains("GeneratePawn")
            && !runtime.Contains("GenSpawn") && !runtime.Contains("ThingMaker.MakeThing"));
        Check("settlement is gated by recovering source + live exact Pawn",
            runtime.Contains("recovery.IsRecovering") && runtime.Contains("recovery.SourceKey")
            && runtime.Contains("releasedPawn.thingIDNumber == originalPawnId")
            && runtime.Contains("!releasedPawn.Dead") && runtime.Contains("releasedPawn.Spawned"));

        string gen = StripComments(Source(repo, Path.Combine("Quests", "GenStep_AsfrSosRefugee.cs")));
        Check("ASFR GenStep specializes vanilla scatter step, not a replacement class name",
            gen.Contains("class GenStep_AsfrSosRefugee : GenStep_DownedRefugee"));
        Check("GenStep takes exact single Pawn from sitePart.things once",
            gen.Contains("part.things.Count != 1") && Regex.Matches(gen, Regex.Escape("part.things.Take(original)")).Count == 1);
        Check("GenStep cannot generate replacement/dummy/damage/join-flag", !gen.Contains("GenerateRefugee")
            && !gen.Contains("GeneratePawn") && !gen.Contains("WillJoinColonyIfRescued")
            && !gen.Contains("DamageUntilDowned") && !gen.Contains("DamageLegsUntilIncapableOfMoving"));
        Check("GenStep applies existing ASFR API exactly once per seal", Regex.Matches(gen, Regex.Escape("AsfrApi.Apply(")).Count == 1);
        Check("GenStep does not directly materialize or place a statue inside map generation",
            !gen.Contains("TryMaterializePawn") && !gen.Contains("GenPlace") && !gen.Contains("ThingMaker.MakeThing"));
        Check("GenStep queues the existing migration component and handles failure/duplicate",
            gen.Contains("GameComponent_AsfrMigration.RequestMaterialization(original)")
            && gen.Contains("rec.state != AsfrSosPromiseState.Registered")
            && gen.Contains("rec.MarkSealFailed") && gen.Contains("TryRestoreToSitePart"));

        string world = StripComments(Source(repo, Path.Combine("Quests", "WorldComponent_AsfrSosPromise.cs")));
        int expose = world.IndexOf("public override void ExposeData()", StringComparison.Ordinal);
        string exposeTail = expose >= 0 ? world.Substring(expose) : "";
        Check("world promise component serializes only metadata list, never a deep Pawn/statue",
            world.Contains("Scribe_Collections.Look(ref records, AsfrSosRules.RecordsSaveKey, LookMode.Deep)")
            && !world.Contains("Scribe_Deep") && Regex.Matches(exposeTail, @"Scribe_\w+\.Look\(").Count == 1
            && !world.Contains("ThingOwner"));
        Check("world promise component keeps quest/site failure separate from fulfillment",
            world.Contains("ReconcileSealQueued") && world.Contains("TryBindStatue")
            && !world.Contains("MarkSealQueued(") && !world.Contains("MarkFulfilled("));
        Check("world component uses no timed/joy recovery state",
            !world.Contains("GameComponent_AsfrTimedRecovery") && !world.Contains("AsfrTimedRecoveryRecord")
            && !world.Contains("TimedRecovery") && !world.Contains("Need_Joy") && !world.Contains("Joy"));

        string rules = StripComments(Source(repo, Path.Combine("Quests", "AsfrSosRules.cs")));
        Check("promise record exposes no Pawn/Thing/ThingOwner field",
            !rules.Contains("public Pawn ") && !rules.Contains("public Thing") && !rules.Contains("ThingOwner"));
        Check("no automatic join/tick path exists in the promise runtime",
            !runtime.Contains("MarkFulfilled") || !runtime.Contains("GameComponentTick"));
    }

    private static void RunReflectionContract()
    {
        Console.WriteLine("[SOS] compiled assembly reflection");
        Assembly asm = typeof(AsfrSosRules).Assembly;
        Check("new contract is compiled into MindExpansion.ASFR", asm.GetName().Name == "MindExpansion.ASFR");
        Type gen = asm.GetType("MindExpansion.ASFR.GenStep_AsfrSosRefugee", false);
        Type node = asm.GetType("MindExpansion.ASFR.QuestNode_RegisterAsfrSosPromise", false);
        Type world = asm.GetType("MindExpansion.ASFR.WorldComponent_AsfrSosPromise", false);
        Type runtime = asm.GetType("MindExpansion.ASFR.AsfrSosPromiseRuntime", false);
        Check("GenStep_AsfrSosRefugee inherits vanilla GenStep_DownedRefugee", gen != null && typeof(GenStep_DownedRefugee).IsAssignableFrom(gen));
        Check("QuestNode_RegisterAsfrSosPromise inherits QuestNode", node != null && typeof(QuestNode).IsAssignableFrom(node));
        Check("WorldComponent_AsfrSosPromise inherits WorldComponent", world != null && typeof(WorldComponent).IsAssignableFrom(world));
        Check("AsfrSosPromiseRuntime is internal static bridge", runtime != null && runtime.IsAbstract && runtime.IsSealed && !runtime.IsPublic);
        MethodInfo hook = runtime != null ? runtime.GetMethod("NotifyOrdinaryUnsealSucceeded", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) : null;
        Check("internal success notification method exists with four expected parameters",
            hook != null && hook.ReturnType == typeof(void) && hook.GetParameters().Length == 4
            && hook.GetParameters()[0].ParameterType == typeof(Pawn)
            && hook.GetParameters()[1].ParameterType == typeof(Pawn)
            && hook.GetParameters()[2].ParameterType == typeof(string)
            && hook.GetParameters()[3].ParameterType == typeof(int));
        FieldInfo[] fields = typeof(AsfrSosPromiseRecord).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        bool metadataOnly = fields.Length > 0 && fields.All(f => f.FieldType == typeof(string) || f.FieldType.IsEnum || f.FieldType.IsPrimitive);
        Check("all persistent record fields are scalar metadata (int/string/enum only)", metadataOnly,
            string.Join(",", fields.Select(f => f.FieldType.Name + " " + f.Name)));
        Check("record field count/schema includes expected identity and state names",
            new[] { "questId", "originalPawnId", "statueUid", "state", "fulfilledTick", "joinNotificationCount", "lastError" }
                .All(n => fields.Any(f => f.Name == n)));
        FieldInfo[] worldFields = world != null
            ? world.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            : new FieldInfo[0];
        Check("world component has no direct Pawn/Thing/ThingOwner field",
            !worldFields.Any(f => typeof(Pawn).IsAssignableFrom(f.FieldType)
                || typeof(Thing).IsAssignableFrom(f.FieldType)
                || typeof(ThingOwner).IsAssignableFrom(f.FieldType)));
        Check("promise list field is List<AsfrSosPromiseRecord>",
            worldFields.Any(f => f.FieldType.IsGenericType
                && f.FieldType.GetGenericTypeDefinition() == typeof(List<>)
                && f.FieldType.GetGenericArguments()[0] == typeof(AsfrSosPromiseRecord)));
    }

    private static int Finish()
    {
        Console.WriteLine("SOS_LOGIC_SUMMARY passed=" + passed + " failed=" + failed + " total=" + (passed + failed));
        if (failed > 0)
        {
            Console.WriteLine("FAILED: " + string.Join(" | ", failures));
        }

        Console.WriteLine("SOS_LOGIC_RESULT=" + (failed == 0 ? "PASS" : "FAIL"));
        return failed == 0 ? 0 : 1;
    }
}
