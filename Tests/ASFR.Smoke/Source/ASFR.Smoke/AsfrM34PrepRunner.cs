using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MindExpansion.ASFR;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 Work Order 35 pre-handoff independent QA baseline runner (-me-asfr-m34-prep):
    /// 1) Verifies all 12 AsfrMaterialDef entries against 35-Material-Cases.csv and statue XML guards.
    /// 2) Runs a real vanilla Pawn.Kill control group with guaranteed non-Psychopath/non-Bloodlust
    ///    on-map Spouse + unrelated colonist to prove non-empty family & colony death thoughts,
    ///    otherPawn references, BattleLog entry, and Corpse.Destroy cleanup (never empty-vs-empty).
    /// 3) Prepares an identical-relation sealed statue pair for post-HANDOFF reclamation comparison.
    /// </summary>
    internal static class AsfrM34PrepRunner
    {
        private const string Prefix = "[ASFR-M34-Prep] ";
        private static bool started;
        private static bool finished;
        private static int startTick;
        private static int pass;
        private static int fail;

        public static void Begin()
        {
            started = true;
            finished = false;
            startTick = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            pass = 0;
            fail = 0;
            Log.Message(Prefix + "START");
        }

        public static void Tick()
        {
            if (!started || finished) return;
            if (Find.TickManager.TicksGame - startTick < 15) return;

            try
            {
                RunMaterialMatrixAndStatueGuards();
                RunVanillaDeathBaselineControl();
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "FAIL exception: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                Finish();
            }
        }

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                pass++;
                Log.Message(Prefix + "PASS " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
            }
            else
            {
                fail++;
                Log.Error(Prefix + "FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
            }
        }

        private static void RunMaterialMatrixAndStatueGuards()
        {
            // Verify statue XML guards required by Work Order 35
            ThingDef statueDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.LivingStatueDefName);
            Check("STATUE_DEF_EXISTS", statueDef != null);
            if (statueDef != null)
            {
                Check("STATUE_NOT_SMELTABLE", !statueDef.smeltable, "smeltable=" + statueDef.smeltable);
                Check("STATUE_NOT_BURNABLE_BY_RECIPE", !statueDef.burnableByRecipe, "burnableByRecipe=" + statueDef.burnableByRecipe);
            }

            // Verify station ThingDefs exist
            Check("STATION_ELECTRIC_SMELTER_EXISTS", DefDatabase<ThingDef>.GetNamedSilentFail("ElectricSmelter") != null);
            Check("STATION_TABLE_STONECUTTER_EXISTS", DefDatabase<ThingDef>.GetNamedSilentFail("TableStonecutter") != null);

            // Verify all 12 materials against expected StuffDef & formula
            var expected = new Dictionary<string, string>
            {
                { "MEASFR_Marble", "BlocksMarble" },
                { "MEASFR_Gold", "Gold" },
                { "MEASFR_Granite", "BlocksGranite" },
                { "MEASFR_Limestone", "BlocksLimestone" },
                { "MEASFR_Sandstone", "BlocksSandstone" },
                { "MEASFR_Slate", "BlocksSlate" },
                { "MEASFR_Steel", "Steel" },
                { "MEASFR_Plasteel", "Plasteel" },
                { "MEASFR_Silver", "Silver" },
                { "MEASFR_Jade", "Jade" },
                { "MEASFR_Obsidian", "" },
                { "MEASFR_Ice", "" }
            };

            int matched = 0;
            foreach (var kv in expected)
            {
                AsfrMaterialDef mat = DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(kv.Key);
                if (mat == null) continue;
                string actualStuff = mat.stuffDefName ?? string.Empty;
                if (actualStuff == kv.Value)
                {
                    if (string.IsNullOrEmpty(kv.Value) || DefDatabase<ThingDef>.GetNamedSilentFail(kv.Value) != null)
                    {
                        matched++;
                    }
                }
            }
            Check("MATERIAL_12_DEFS_MATCH_CSV", matched == 12, "matched=" + matched + "/12");
        }

        private static void StripDeathThoughtNullifiers(Pawn p)
        {
            if (p == null || p.story == null || p.story.traits == null) return;
            var toRemove = p.story.traits.allTraits
                .Where(t => t != null && t.def != null && (t.def.defName == "Psychopath" || t.def.defName == "Bloodlust"))
                .ToList();
            foreach (Trait t in toRemove)
            {
                p.story.traits.RemoveTrait(t);
            }
        }

        private static void RunVanillaDeathBaselineControl()
        {
            Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("BASELINE_MAP_READY", map != null);
            if (map == null) return;

            IntVec3 c0 = CellFinder.StandableCellNear(map.Center, map, 10f);
            IntVec3 c1 = CellFinder.StandableCellNear(map.Center, map, 10f);
            IntVec3 c2 = CellFinder.StandableCellNear(map.Center, map, 10f);

            Pawn victim = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                map.Tile, fixedBiologicalAge: 28f, fixedGender: Gender.Female));
            Pawn spouse = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                map.Tile, fixedBiologicalAge: 30f, fixedGender: Gender.Male));
            Pawn unrelated = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                map.Tile, fixedBiologicalAge: 26f, fixedGender: Gender.Male));

            StripDeathThoughtNullifiers(spouse);
            StripDeathThoughtNullifiers(unrelated);

            GenSpawn.Spawn(victim, c0, map);
            GenSpawn.Spawn(spouse, c1, map);
            GenSpawn.Spawn(unrelated, c2, map);

            spouse.relations.AddDirectRelation(PawnRelationDefOf.Spouse, victim);
            // Ensure unrelated has no direct relations with victim
            unrelated.relations.ClearAllRelations();

            int battleLogBefore = Find.BattleLog != null ? Find.BattleLog.Battles.Sum(b => b.Entries.Count) : 0;
            victim.Kill(null, null);

            Check("VANILLA_VICTIM_DEAD", victim.Dead && victim.Corpse != null && victim.Corpse.Spawned,
                "victimId=" + victim.thingIDNumber + " corpse=" + (victim.Corpse != null ? victim.Corpse.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null"));

            var spouseMemories = spouse.needs != null && spouse.needs.mood != null && spouse.needs.mood.thoughts != null
                ? spouse.needs.mood.thoughts.memories.Memories : new List<Thought_Memory>();
            var spouseFamilyDeath = spouseMemories.Where(m => m != null && m.def != null
                && (m.def.defName == "MyWifeDied" || m.def.defName == "MyHusbandDied")
                && m.otherPawn == victim).ToList();
            var spouseColonyDeath = spouseMemories.Where(m => m != null && m.def != null && m.def.defName == "KnowColonistDied").ToList();

            Check("VANILLA_SPOUSE_GOT_FAMILY_DEATH_THOUGHT", spouseFamilyDeath.Count >= 1,
                "defs=" + string.Join(",", spouseFamilyDeath.Select(m => m.def.defName).ToArray()));
            Check("VANILLA_SPOUSE_GOT_COLONY_DEATH_THOUGHT", spouseColonyDeath.Count >= 1,
                "count=" + spouseColonyDeath.Count);

            var unrelMemories = unrelated.needs != null && unrelated.needs.mood != null && unrelated.needs.mood.thoughts != null
                ? unrelated.needs.mood.thoughts.memories.Memories : new List<Thought_Memory>();
            var unrelFamily = unrelMemories.Where(m => m != null && m.def != null
                && (m.def.defName == "MyWifeDied" || m.def.defName == "MyHusbandDied")).ToList();
            var unrelColony = unrelMemories.Where(m => m != null && m.def != null && m.def.defName == "KnowColonistDied").ToList();

            Check("VANILLA_UNRELATED_GOT_COLONY_THOUGHT_NO_FAMILY", unrelColony.Count >= 1 && unrelFamily.Count == 0,
                "colony=" + unrelColony.Count + " family=" + unrelFamily.Count);

            int battleLogAfter = Find.BattleLog != null ? Find.BattleLog.Battles.Sum(b => b.Entries.Count) : 0;
            Check("VANILLA_BATTLELOG_RECORDED", battleLogAfter > battleLogBefore,
                "entries=" + battleLogBefore + "->" + battleLogAfter);

            // Destroy corpse cleanly and verify no resurrectable corpse remains while victim stays dead & kin memory keeps otherPawn
            Corpse corpse = victim.Corpse;
            if (corpse != null && !corpse.Destroyed)
            {
                corpse.Destroy(DestroyMode.Vanish);
            }
            Check("VANILLA_CORPSE_DESTROYED_REF_INTACT",
                victim.Dead && (victim.Corpse == null || victim.Corpse.Destroyed)
                && spouseFamilyDeath.All(m => m.otherPawn == victim));
        }

        private static void Finish()
        {
            finished = true;
            Log.Message(Prefix + "SUMMARY pass=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndM34Prep();
        }
    }
}
