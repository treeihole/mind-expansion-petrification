using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using MindExpansion.ASFR;

namespace MindExpansion.ASFR
{
    public static class AsfrSolidificationRules
    {
        public const string DefaultMaterialDefName = "MEASFR_Marble";
        public static readonly string[] MaterialDefNames = { "MEASFR_Marble", "MEASFR_Gold", "MEASFR_Steel", "MEASFR_Ice", "MEASFR_Glass", "MEASFR_Jade" };
        public static string GetCatalystVialDefName(string materialDefName) => "MEASFR_Catalyst_" + materialDefName;
    }
}

internal static class Program
{
    private static int passed;
    private static int failed;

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
            Console.WriteLine("[FAIL] " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
        }
    }

    private static bool Near(float actual, float expected, float tol = 0.0005f)
    {
        return Math.Abs(actual - expected) <= tol;
    }

    private static int Main()
    {
        string asfrRepo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        if (!Directory.Exists(Path.Combine(asfrRepo, "MindExpansion_ASFR")))
        {
            asfrRepo = Directory.GetCurrentDirectory();
        }
        string devRoot = Path.GetFullPath(Path.Combine(asfrRepo, ".."));
        string coreRepo = Path.Combine(devRoot, "mind-expansion");

        // 1. Track B: Exact 9-node V2 curve
        var expectedNodes = new (float p, float mov, float man, float talk, float pain)[]
        {
            (0.00f, 1.00f, 1.00f, 1.00f, 1.00f),
            (0.20f, 0.75f, 1.00f, 1.00f, 0.80f),
            (0.40f, 0.45f, 0.85f, 1.00f, 0.60f),
            (0.60f, 0.26f, 0.55f, 1.00f, 0.40f),
            (0.70f, 0.16f, 0.35f, 0.95f, 0.30f),
            (0.71f, 0.15f, 0.33f, 0.93f, 0.29f),
            (0.80f, 0.10f, 0.15f, 0.75f, 0.20f),
            (0.90f, 0.05f, 0.06f, 0.40f, 0.20f),
            (1.00f, 0.00f, 0.00f, 0.00f, 0.20f),
        };

        foreach (var n in expectedNodes)
        {
            AsfrV2CurveSample s = AsfrV2CurveRules.Evaluate(n.p);
            Check("V2 curve node " + (int)Math.Round(n.p * 100f) + "%",
                Near(s.MovingFactor, n.mov)
                && Near(s.ManipulationFactor, n.man)
                && Near(s.TalkingFactor, n.talk)
                && Near(s.PainFactor, n.pain),
                $"mov={s.MovingFactor:0.000} man={s.ManipulationFactor:0.000} talk={s.TalkingFactor:0.000} pain={s.PainFactor:0.000}");
        }

        // Midpoint interpolation & reversibility
        AsfrV2CurveSample mid10 = AsfrV2CurveRules.Evaluate(0.10f);
        Check("V2 midpoint 10% linear interpolation",
            Near(mid10.MovingFactor, 0.875f) && Near(mid10.ManipulationFactor, 1.00f)
            && Near(mid10.TalkingFactor, 1.00f) && Near(mid10.PainFactor, 0.90f));
        AsfrV2CurveSample mid50 = AsfrV2CurveRules.Evaluate(0.50f);
        Check("V2 midpoint 50% linear interpolation",
            Near(mid50.MovingFactor, 0.355f) && Near(mid50.ManipulationFactor, 0.70f)
            && Near(mid50.TalkingFactor, 1.00f) && Near(mid50.PainFactor, 0.50f));
        AsfrV2CurveSample rev40 = AsfrV2CurveRules.Evaluate(0.40f);
        AsfrV2CurveSample rev20 = AsfrV2CurveRules.Evaluate(0.20f);
        Check("V2 curve is strictly reversible on decay",
            rev20.MovingFactor > rev40.MovingFactor && rev20.PainFactor > rev40.PainFactor);

        // Downed threshold checks (vanilla <= 0.15)
        Check("Healthy adult standing at 70%, downed at 71%",
            1.00f * AsfrV2CurveRules.Evaluate(0.70f).MovingFactor > 0.15f
            && 1.00f * AsfrV2CurveRules.Evaluate(0.71f).MovingFactor <= 0.15f);
        Check("Enhanced adult (1.25x Moving) still standing at 71%, downed at 80%",
            1.25f * AsfrV2CurveRules.Evaluate(0.71f).MovingFactor > 0.15f
            && 1.25f * AsfrV2CurveRules.Evaluate(0.80f).MovingFactor <= 0.15f);
        Check("Injured adult (0.70x Moving) standing at 60%, downed by 66%",
            0.70f * AsfrV2CurveRules.Evaluate(0.60f).MovingFactor > 0.15f
            && 0.70f * AsfrV2CurveRules.Evaluate(0.66f).MovingFactor <= 0.15f);

        // XML no double deduction
        string hediffXmlPath = Path.Combine(asfrRepo, "MindExpansion_ASFR", "Defs", "HediffDefs", "Asfr_Hediffs.xml");
        XDocument hediffDoc = XDocument.Load(hediffXmlPath);
        XElement solidDef = hediffDoc.Descendants("HediffDef").FirstOrDefault(e => (string)e.Element("defName") == "MEASFR_Solidification");
        Check("MEASFR_Solidification XML has 4 stages and 0 static capMods/painFactor (no double deduction)",
            solidDef != null
            && solidDef.Element("stages").Elements("li").Count() == 4
            && !solidDef.Element("stages").Descendants("capMods").Any()
            && !solidDef.Element("stages").Descendants("painFactor").Any());
        XElement tempDef = hediffDoc.Descendants("HediffDef").FirstOrDefault(e => (string)e.Element("defName") == "MEASFR_TemporaryPetrification");
        Check("MEASFR_TemporaryPetrification XML def exists with maxSeverity 0.80",
            tempDef != null && (string)tempDef.Element("maxSeverity") == "0.80");

        // 2. Track C: Petrifying Grenade Temporary Stiffness
        int holdUntil = 0;
        float s1 = AsfrTempPetrificationRules.ApplyHit(0f, 1000, ref holdUntil);
        Check("Grenade hit 1 adds +40% temp stiffness and sets hold timer",
            Near(s1, 0.40f) && holdUntil == 1000 + AsfrTempPetrificationRules.HoldDurationTicks);
        float s2 = AsfrTempPetrificationRules.ApplyHit(s1, 1200, ref holdUntil);
        Check("Grenade hit 2 reaches 80% cap (downed on healthy adult) and refreshes hold timer",
            Near(s2, 0.80f) && holdUntil == 1200 + AsfrTempPetrificationRules.HoldDurationTicks
            && AsfrV2CurveRules.Evaluate(s2).MovingFactor <= 0.15f);
        float s3 = AsfrTempPetrificationRules.ApplyHit(s2, 1300, ref holdUntil);
        Check("Grenade hit 3 never exceeds 80% cap (cannot seal into statue alone)",
            Near(s3, 0.80f) && s3 < 1.00f);
        float held = AsfrTempPetrificationRules.AdvanceDecay(s3, holdUntil - 1, holdUntil, 500);
        Check("Temp stiffness holds steady before holdUntilTick", Near(held, 0.80f));
        float decayedMid = AsfrTempPetrificationRules.AdvanceDecay(s3, holdUntil + 1000, holdUntil, 1000);
        Check("Temp stiffness decays after hold expires", decayedMid < 0.80f && decayedMid > 0.0f);
        float decayedEnd = AsfrTempPetrificationRules.AdvanceDecay(decayedMid, holdUntil + 10000, holdUntil, 9000);
        Check("Temp stiffness decays cleanly to 0 for removal", decayedEnd == 0f);
        Check("Coexistence max(real, temp) without double multiplication",
            Near(AsfrV2CurveRules.CombineProgress(0.30f, 0.40f), 0.40f)
            && Near(AsfrV2CurveRules.CombineProgress(0.90f, 0.40f), 0.90f));

        // 3. Track D: Animal Eligibility
        AsfrAnimalCandidate dom = new AsfrAnimalCandidate
        {
            defName = "Cow", isAnimal = true, isSpawnedOnMap = true, hasHealth = true,
            ageDataReady = true, adultAge = false, adultLifeStage = false,
            hasFactionOrOwner = true, hasQuestProtection = true, nonWildSpecies = true, bodySize = 0.45f
        };
        Check("Track D allows tamed juvenile quest-tagged domestic Cow",
            AsfrAnimalPolicy.Evaluate(dom) == AsfrAnimalRejection.None);
        AsfrAnimalCandidate modBeast = dom;
        modBeast.defName = "Mod_Dragon";
        Check("Track D still rejects unlisted mod creatures",
            AsfrAnimalPolicy.Evaluate(modBeast) == AsfrAnimalRejection.SpeciesNotOpen);
        AsfrAnimalCandidate boom = dom;
        boom.defName = "Boomalope";
        boom.specialDeath = true;
        Check("Track D still rejects special-death Boomalope",
            AsfrAnimalPolicy.Evaluate(boom) == AsfrAnimalRejection.SpeciesNotOpen);

        // 4. Track A: RJW Optional Checks
        foreach (string aboutPath in new[]
        {
            Path.Combine(coreRepo, "MindExpansion_Core", "About", "About.xml"),
            Path.Combine(asfrRepo, "MindExpansion_ASFR", "About", "About.xml")
        })
        {
            XDocument about = XDocument.Load(aboutPath);
            bool inDeps = about.Descendants("modDependencies").Descendants("packageId").Any(e => e.Value == "rim.job.world");
            bool inLoadAfter = about.Descendants("loadAfter").Descendants("li").Any(e => e.Value == "rim.job.world");
            Check("About.xml RJW optional (" + Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(aboutPath))) + ")",
                !inDeps && inLoadAfter);
        }

        string coreDll = Path.Combine(coreRepo, "MindExpansion_Core", "1.6", "Assemblies", "MindExpansion.Core.dll");
        string asfrDll = Path.Combine(asfrRepo, "MindExpansion_ASFR", "1.6", "Assemblies", "MindExpansion.ASFR.dll");
        Check("MindExpansion.Core.dll has zero RJW compile-time reference",
            File.Exists(coreDll) && !Encoding.ASCII.GetString(File.ReadAllBytes(coreDll)).Contains("RJW"));
        Check("MindExpansion.ASFR.dll has zero RJW compile-time reference",
            File.Exists(asfrDll) && !Encoding.ASCII.GetString(File.ReadAllBytes(asfrDll)).Contains("RJW"));

        // 5. Track F: WorkGiver Construction fix
        string wgPath = Path.Combine(asfrRepo, "MindExpansion_ASFR", "Defs", "WorkGivers", "Asfr_WorkGivers.xml");
        XDocument wgDoc = XDocument.Load(wgPath);
        XElement repairWg = wgDoc.Descendants("WorkGiverDef").FirstOrDefault(e => (string)e.Element("defName") == "MEASFR_RepairStatueWork");
        Check("MEASFR_RepairStatueWork uses valid WorkTypeDef Construction",
            repairWg != null && (string)repairWg.Element("workType") == "Construction");

        // 6. 8.6-R Option B: Physical splash / lance have no age immunity (no 13yo threshold), while Core adult gate stays 18+
        string grenProjPath = Path.Combine(asfrRepo, "MindExpansion_ASFR", "Source", "MindExpansion.ASFR", "Combat", "Projectile_AsfrPetrifyingGrenade.cs");
        string grenProjSrc = File.ReadAllText(grenProjPath);
        Check("8.6-R B: Projectile_AsfrPetrifyingGrenade uses IsOrdinaryHumanSolidificationSubject (no age immunity)",
            grenProjSrc.Contains("IsOrdinaryHumanSolidificationSubject(pawn)")
            && !grenProjSrc.Contains("!MindExpansionEligibility.IsEligibleAdult(pawn)"));

        string coreTypesPath = Path.Combine(coreRepo, "MindExpansion_Core", "Source", "MindExpansion.Core", "MindExpansionTypes.cs");
        string coreTypesSrc = File.ReadAllText(coreTypesPath);
        Check("8.6-R B: Core MindExpansionEligibility retains strict 18f adult threshold (no 13yo threshold)",
            coreTypesSrc.Contains("public const float MinimumBiologicalAge = 18f;"));

        Console.WriteLine($"V2LOGIC_SUMMARY passed={passed} failed={failed} total={passed + failed}");
        return failed == 0 ? 0 : 1;
    }
}
