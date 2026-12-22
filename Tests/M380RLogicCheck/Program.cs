using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using MindExpansion.ASFR;

internal static class Program
{
    private static int passed;
    private static int failed;

    private static void Check(string name, bool condition, string detail = "")
    {
        if (condition)
        {
            passed++;
            Console.WriteLine("[PASS] " + name);
        }
        else
        {
            failed++;
            Console.WriteLine("[FAIL] " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail));
        }
    }

    private static int Main()
    {
        Console.WriteLine("[M380R] policy truth tables + statue XML");

        int hostileCases = 0;
        for (int mask = 0; mask < 16; mask++)
        {
            bool actual = (mask & 1) != 0;
            bool hostile = (mask & 2) != 0;
            bool carriedEvidence = (mask & 4) != 0;
            bool stealJob = (mask & 8) != 0;
            bool expected = actual && hostile && (carriedEvidence || stealJob);
            bool got = AsfrM380RPolicy.IsConfirmedHostileTheft(actual, hostile, carriedEvidence, stealJob);
            Check("hostile_theft_" + mask.ToString("X2"), got == expected,
                "actual=" + actual + " hostile=" + hostile + " carriedEvidence=" + carriedEvidence
                + " stealJob=" + stealJob + " expected=" + expected);
            hostileCases++;
        }

        for (int mask = 0; mask < 8; mask++)
        {
            bool caravan = (mask & 1) != 0;
            bool vanish = (mask & 2) != 0;
            bool confirmed = (mask & 4) != 0;
            bool expected = !caravan && vanish && confirmed;
            Check("divert_" + mask.ToString("X2"),
                AsfrM380RPolicy.ShouldDivertExitToCustody(caravan, vanish, confirmed) == expected);
        }

        for (int mask = 0; mask < 8; mask++)
        {
            bool spawned = (mask & 1) != 0;
            bool carried = (mask & 2) != 0;
            bool stand = (mask & 4) != 0;
            bool expected = spawned || carried || stand;
            Check("materialization_site_" + mask.ToString("X2"),
                AsfrM380RPolicy.HasViableMaterializationSite(spawned, carried, stand) == expected);
        }

        for (int mask = 0; mask < 4; mask++)
        {
            bool inCustody = (mask & 1) != 0;
            bool restored = (mask & 2) != 0;
            Check("continue_exit_" + mask.ToString("X2"),
                AsfrM380RPolicy.ShouldContinueExitAfterFailedTransfer(inCustody, restored)
                    == (inCustody || restored));
        }

        string xmlPath = Path.Combine(
            Environment.CurrentDirectory, "MindExpansion_ASFR", "Defs", "Things", "Asfr_Statue.xml");
        Check("statue_xml_exists", File.Exists(xmlPath), xmlPath);
        if (File.Exists(xmlPath))
        {
            XDocument doc = XDocument.Load(xmlPath);
            XElement def = doc.Descendants("ThingDef")
                .FirstOrDefault(e => (string)e.Element("defName") == "MEASFR_LivingStatue");
            Check("living_statue_def_found", def != null);
            if (def != null)
            {
                XElement[] stealable = def.Elements("stealable").ToArray();
                Check("living_statue_stealable_false_exactly_once",
                    stealable.Length == 1 && (string)stealable[0] == "false",
                    "count=" + stealable.Length
                    + " value=" + (stealable.Length > 0 ? (string)stealable[0] : "(missing)"));
                Check("living_statue_keeps_general_haul_and_trade_semantics",
                    (string)def.Element("alwaysHaulable") == "true"
                    && (string)def.Element("tradeability") == "None"
                    && (string)def.Element("destroyOnDrop") == "false");
            }
        }

        Check("policy_assembly_is_asfr",
            typeof(AsfrM380RPolicy).Assembly.GetName().Name == "MindExpansion.ASFR");
        Check("policy_is_public_static",
            typeof(AsfrM380RPolicy).IsPublic && typeof(AsfrM380RPolicy).IsAbstract
            && typeof(AsfrM380RPolicy).IsSealed);

        Console.WriteLine("[M380R] SUMMARY passed=" + passed + " failed=" + failed
            + " total=" + (passed + failed));
        Console.WriteLine("[M380R] RESULT=" + (failed == 0 ? "PASS" : "FAIL"));
        return failed == 0 ? 0 : 1;
    }
}
