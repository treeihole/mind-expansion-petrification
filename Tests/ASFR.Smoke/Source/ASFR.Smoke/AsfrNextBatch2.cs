using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    public static class AsfrNextBatch2Runner
    {
        public const string Prefix = "[ASFR-NextB2] ";
        public const string ReloadPrefix = "[ASFR-NextB2Reload] ";
        public const string SaveName = "ME_Next_B2";
        public const string MarkerFileName = "ME_Next_B2.marker";

        private const float TimeoutSeconds = 300f;
        private const int StepTimeoutTicks = 15000;

        public static bool Active;

        private static bool finished;
        private static int passCount;
        private static int failCount;
        private static float startReal;
        private static int stepStartTick;
        private static Phase phase;
        private static Map map;

        private static Pawn pawn0, pawn1, pawn2;
        private static Plant harvestTarget;
        private static Building_WorkTable craftingSpot;
        private static Building_WorkTable drugLab;
        private static IntVec3 workOrigin;

        private static bool reloadArmed;
        private static bool reloadLoaded;
        private static int reloadSealCount;
        private static int reloadStartTick;
        private static int reloadPass;
        private static int reloadFail;
        private static ReloadPhase reloadPhase;
        private static Pawn rP0, rP1, rP2;
        private static int reloadWaitStart;

        private enum Phase
        {
            VerifyNoSowingAndRockSiteSelection,
            VerifyGrowthAndPerCellMaterial,
            TestHarvestInterruptStart,
            TestHarvestInterruptWait,
            TestHarvestCompleteStart,
            TestHarvestCompleteWait,
            TestCraftingNegativesAndCancelStart,
            TestCraftingCancelWait,
            CraftGoldCrudeStart,
            CraftGoldCrudeWait,
            CraftMarbleCrudeStart,
            CraftMarbleCrudeWait,
            CraftGraniteCrudeStart,
            CraftGraniteCrudeWait,
            CraftGoldRefinedStart,
            CraftGoldRefinedWait,
            VerifyStackSplitAndSave,
            Done
        }

        private enum ReloadPhase
        {
            WaitSettle,
            IngestAllThree,
            VerifyIngestedMaterials,
            Done
        }

        public static string SavePath { get { return GenFilePaths.FilePathForSavedGame(SaveName); } }

        public static void ArmReloadListener()
        {
            if (!reloadArmed)
            {
                MindExpansionEvents.OnSurfaceSealed += delegate { reloadSealCount++; };
                reloadArmed = true;
            }

            reloadSealCount = 0;
        }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                if (!SmokeRunner.Enabled || !SmokeRunner.NextBatch2ReloadEnabled || !SmokeRunner.IsSandboxSavePathForVisual())
                {
                    return false;
                }

                return File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName)) && File.Exists(SavePath);
            }
            catch { return false; }
        }

        public static void Begin()
        {
            Active = true;
            finished = false;
            passCount = 0;
            failCount = 0;
            startReal = Time.realtimeSinceStartup;
            phase = Phase.VerifyNoSowingAndRockSiteSelection;
            Info("begin Next Batch 2 natural rock flora and exact 10-material catalyst crafting verification");
        }

        public static void Tick()
        {
            if (!Active || finished) return;
            if (Time.realtimeSinceStartup - startReal > TimeoutSeconds)
            {
                Fail("timeout in phase " + phase);
                Finish();
                return;
            }

            try
            {
                switch (phase)
                {
                    case Phase.VerifyNoSowingAndRockSiteSelection: StepVerifyNoSowingAndRockSiteSelection(); break;
                    case Phase.VerifyGrowthAndPerCellMaterial: StepVerifyGrowthAndPerCellMaterial(); break;
                    case Phase.TestHarvestInterruptStart: StepHarvestInterruptStart(); break;
                    case Phase.TestHarvestInterruptWait: StepHarvestInterruptWait(); break;
                    case Phase.TestHarvestCompleteStart: StepHarvestCompleteStart(); break;
                    case Phase.TestHarvestCompleteWait: StepHarvestCompleteWait(); break;
                    case Phase.TestCraftingNegativesAndCancelStart: StepCraftingNegativesAndCancelStart(); break;
                    case Phase.TestCraftingCancelWait: StepCraftingCancelWait(); break;
                    case Phase.CraftGoldCrudeStart: StepCraftStart("MEASFR_CatalystVialRecipe_Gold", "Gold", 10, true, Phase.CraftGoldCrudeWait); break;
                    case Phase.CraftGoldCrudeWait: StepCraftWait("MEASFR_CatalystVial_Gold", 1, "Gold", 0, Phase.CraftMarbleCrudeStart); break;
                    case Phase.CraftMarbleCrudeStart: StepCraftStart("MEASFR_CatalystVialRecipe", "BlocksMarble", 10, false, Phase.CraftMarbleCrudeWait); break;
                    case Phase.CraftMarbleCrudeWait: StepCraftWait("MEASFR_CatalystVial", 1, "BlocksMarble", 0, Phase.CraftGraniteCrudeStart); break;
                    case Phase.CraftGraniteCrudeStart: StepCraftStart("MEASFR_CatalystVialRecipe_Granite", "BlocksGranite", 10, false, Phase.CraftGraniteCrudeWait); break;
                    case Phase.CraftGraniteCrudeWait: StepCraftWait("MEASFR_CatalystVial_Granite", 1, "BlocksGranite", 0, Phase.CraftGoldRefinedStart); break;
                    case Phase.CraftGoldRefinedStart: StepCraftRefinedGoldStart(); break;
                    case Phase.CraftGoldRefinedWait: StepCraftRefinedGoldWait(); break;
                    case Phase.VerifyStackSplitAndSave: StepVerifyStackSplitAndSave(); break;
                }
            }
            catch (Exception ex)
            {
                Fail("exception in " + phase + ": " + ex.GetType().Name + ": " + ex.Message);
                Finish();
            }
        }

        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void StepVerifyNoSowingAndRockSiteSelection()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null) return;

            List<Pawn> pawns = map.mapPawns.FreeColonistsSpawned
                .Where(p => MindExpansionEligibility.IsEligibleAdult(p) && !p.Dead && !p.Downed)
                .ToList();
            if (pawns.Count == 0 && Now() < 60) return;

            while (pawns.Count < 3)
            {
                IntVec3 c = CellFinder.StandableCellNear(map.Center, map, 12f);
                Pawn added = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    map.Tile, fixedBiologicalAge: 28f));
                GenSpawn.Spawn(added, c, map);
                pawns.Add(added);
            }

            pawn0 = pawns[0]; pawn1 = pawns[1]; pawn2 = pawns[2];
            foreach (Pawn p in pawns)
            {
                if (p.workSettings != null)
                {
                    p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                    p.workSettings.SetPriority(WorkTypeDefOf.PlantCutting, 1);
                    p.workSettings.SetPriority(WorkTypeDefOf.Crafting, 1);
                    p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 3);
                }

                if (p.skills != null)
                {
                    p.skills.GetSkill(SkillDefOf.Plants).Level = 10;
                    p.skills.GetSkill(SkillDefOf.Crafting).Level = 10;
                    p.skills.GetSkill(SkillDefOf.Intellectual).Level = 10;
                }
            }

            // 1. Verify ALL public sowing entries & cultivation research are cancelled!
            ThingDef wildDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.WildFloraDefName);
            ThingDef legacyDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.FloraDefName);
            Check("wild flora has NO sowTags", wildDef.plant.sowTags == null || wildDef.plant.sowTags.Count == 0);
            Check("legacy flora has NO sowTags (no GrowingZone / PlantPot / Hydroponics)", legacyDef.plant.sowTags == null || legacyDef.plant.sowTags.Count == 0);
            Check("wild flora completelyIgnoresFertility on rock ground", wildDef.plant.completelyIgnoreFertility && wildDef.plant.fertilityMin <= 0f && wildDef.plant.fertilitySensitivity <= 0f);

            ResearchProjectDef cultRes = DefDatabase<ResearchProjectDef>.GetNamed(AsfrSolidificationRules.CultivationResearchDefName);
            MainTabWindow_Research resWin = new MainTabWindow_Research();
            List<ResearchProjectDef> vis = resWin.VisibleResearchProjects;
            Check("deprecated cultivation research hidden from VisibleResearchProjects and cannot start",
                !vis.Contains(cultRes) && !cultRes.CanStartNow);

            // Legacy growing zone with MEASFR_PetrifyingFlora blocked from sowing + shows transition hint!
            IntVec3 zoneCell = CellFinder.StandableCellNear(map.Center, map, 10f);
            Zone_Growing gz = new Zone_Growing(map.zoneManager);
            map.zoneManager.RegisterZone(gz);
            gz.AddCell(zoneCell);
            gz.SetPlantDefToGrow(legacyDef);
            WorkGiverDef sowWgDef = DefDatabase<WorkGiverDef>.AllDefsListForReading.First(w => w.giverClass == typeof(WorkGiver_GrowerSow));
            WorkGiver_GrowerSow sowWg = sowWgDef.Worker as WorkGiver_GrowerSow;
            Job sowJob = sowWg.JobOnCell(pawn0, zoneCell, true);
            string zoneInspect = gz.GetInspectString();
            Check("legacy growing zone blocks sowing MEASFR_PetrifyingFlora permanently", sowJob == null);
            Check("legacy growing zone displays retired-cultivation transition hint", !string.IsNullOrEmpty(zoneInspect) && zoneInspect.Contains(MindExpansionText.T("MEASFR_Zone_LockedCultivation")));
            gz.Delete();

            // 2. Measure natural exposed rough rock cells on this normal map!
            int naturalRockCells = IncidentWorker_WildPetrifyingFloraSprout.CountValidNaturalRockCells(map);
            Info("normal map exposed natural rough rock cell count=" + naturalRockCells);

            // 3. Test EVERY terrain acceptance/rejection rule explicitly!
            IntVec3 probeOrigin;
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 25, c => IsClearBox(c, map, 12, 8), out probeOrigin))
            {
                probeOrigin = map.Center;
            }

            workOrigin = probeOrigin;
            TerrainDef marbleRough = DefDatabase<TerrainDef>.GetNamed("Marble_Rough");
            TerrainDef graniteRough = DefDatabase<TerrainDef>.GetNamed("Granite_Rough");
            TerrainDef limestoneRough = DefDatabase<TerrainDef>.GetNamed("Limestone_Rough");
            TerrainDef marbleRoughHewn = DefDatabase<TerrainDef>.GetNamed("Marble_RoughHewn");
            TerrainDef marbleSmooth = DefDatabase<TerrainDef>.GetNamed("Marble_Smooth");
            TerrainDef tileMarble = DefDatabase<TerrainDef>.GetNamed("TileMarble");
            TerrainDef soil = TerrainDefOf.Soil;

            IntVec3 cMarble = probeOrigin + new IntVec3(0, 0, 0);
            IntVec3 cGranite = probeOrigin + new IntVec3(1, 0, 0);
            IntVec3 cLimestone = probeOrigin + new IntVec3(2, 0, 0);
            IntVec3 cRoughHewn = probeOrigin + new IntVec3(3, 0, 0);
            IntVec3 cSmooth = probeOrigin + new IntVec3(4, 0, 0);
            IntVec3 cTile = probeOrigin + new IntVec3(5, 0, 0);
            IntVec3 cSoil = probeOrigin + new IntVec3(6, 0, 0);
            IntVec3 cWall = probeOrigin + new IntVec3(7, 0, 0);
            IntVec3 cOccupied = probeOrigin + new IntVec3(8, 0, 0);

            foreach (IntVec3 c in new[] { cMarble, cGranite, cLimestone, cRoughHewn, cSmooth, cTile, cSoil, cWall, cOccupied })
            {
                foreach (Thing t in c.GetThingList(map).ToList())
                {
                    if (t is Plant || t.def.category == ThingCategory.Item) t.Destroy(DestroyMode.Vanish);
                }

                map.roofGrid.SetRoof(c, null);
            }

            map.terrainGrid.SetTerrain(cMarble, marbleRough);
            map.terrainGrid.SetTerrain(cGranite, graniteRough);
            map.terrainGrid.SetTerrain(cLimestone, limestoneRough);
            map.terrainGrid.SetTerrain(cRoughHewn, marbleRoughHewn);
            map.terrainGrid.SetTerrain(cSmooth, marbleSmooth);
            map.terrainGrid.SetTerrain(cTile, tileMarble);
            map.terrainGrid.SetTerrain(cSoil, soil);
            map.terrainGrid.SetTerrain(cWall, marbleRough);
            Thing rockWall = GenSpawn.Spawn(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Marble")), cWall, map);
            map.terrainGrid.SetTerrain(cOccupied, marbleRough);
            Thing occBuilding = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.WoodLog), cOccupied, map);

            Check("Marble_Rough accepted as natural rock site", IncidentWorker_WildPetrifyingFloraSprout.IsValidNaturalRockCell(cMarble, map, wildDef));
            Check("Granite_Rough accepted as natural rock site", IncidentWorker_WildPetrifyingFloraSprout.IsValidNaturalRockCell(cGranite, map, wildDef));
            Check("Limestone_Rough accepted as natural rock site", IncidentWorker_WildPetrifyingFloraSprout.IsValidNaturalRockCell(cLimestone, map, wildDef));
            Check("Marble_RoughHewn (mined rough-hewn) REJECTED in v1",
                AsfrSolidificationRules.IsRoughHewnStoneTerrain(marbleRoughHewn)
                && !IncidentWorker_WildPetrifyingFloraSprout.IsValidNaturalRockCell(cRoughHewn, map, wildDef));
            Check("Marble_Smooth REJECTED", !IncidentWorker_WildPetrifyingFloraSprout.IsValidNaturalRockCell(cSmooth, map, wildDef));
            Check("TileMarble (constructed tile) REJECTED", !IncidentWorker_WildPetrifyingFloraSprout.IsValidNaturalRockCell(cTile, map, wildDef));
            Check("Soil REJECTED (never falls back to soil)", !IncidentWorker_WildPetrifyingFloraSprout.IsValidNaturalRockCell(cSoil, map, wildDef));
            Check("unmined Marble rock wall REJECTED", !IncidentWorker_WildPetrifyingFloraSprout.IsValidNaturalRockCell(cWall, map, wildDef));
            Check("occupied Marble_Rough cell REJECTED", !IncidentWorker_WildPetrifyingFloraSprout.IsValidNaturalRockCell(cOccupied, map, wildDef));

            rockWall.Destroy(DestroyMode.Vanish);
            occBuilding.Destroy(DestroyMode.Vanish);

            // 4. Fire REAL IncidentWorker_WildPetrifyingFloraSprout!
            IncidentDef incDef = DefDatabase<IncidentDef>.GetNamed(AsfrSolidificationRules.WildSproutIncidentDefName);
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(incDef.category, map);
            parms.forced = true;
            // Ensure at least one valid cluster of 6 rough stone cells exists if map rolled flat soil.
            if (naturalRockCells < 6)
            {
                IntVec3 far = probeOrigin + new IntVec3(0, 0, 12);
                for (int dz = 0; dz < 3; dz++)
                    for (int dx = 0; dx < 3; dx++)
                    {
                        IntVec3 rc = far + new IntVec3(dx, 0, dz);
                        if (rc.InBounds(map) && rc.Standable(map) && rc.GetEdifice(map) == null)
                        {
                            map.roofGrid.SetRoof(rc, null);
                            map.terrainGrid.SetTerrain(rc, graniteRough);
                        }
                    }
            }

            bool fired = incDef.Worker.TryExecute(parms);
            List<Plant> wildSpawned = map.listerThings.ThingsOfDef(wildDef).OfType<Plant>().ToList();
            Check("real IncidentWorker_WildPetrifyingFloraSprout fired on natural rock", fired && wildSpawned.Count >= 3);
            Check("ALL incident-spawned wild flora sit strictly on natural rough stone",
                wildSpawned.All(p => { string _; return AsfrSolidificationRules.TryGetNaturalRoughRockMaterial(p.Position.GetTerrain(map), out _); }));

            phase = Phase.VerifyGrowthAndPerCellMaterial;
        }

        private static void StepVerifyGrowthAndPerCellMaterial()
        {
            ThingDef wildDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.WildFloraDefName);
            IntVec3 cMarble = workOrigin + new IntVec3(0, 0, 0);
            IntVec3 cGranite = workOrigin + new IntVec3(1, 0, 0);

            // Place one plant on Granite_Rough and one on Marble_Rough on the SAME map!
            // Advance time to midday (12:00) so outdoor light/resting do not block real growth measurement.
            int curHour = GenLocalDate.HourOfDay(map);
            if (curHour < 10 || curHour > 16)
            {
                int deltaHours = ((12 - curHour) + 24) % 24;
                Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + deltaHours * 2500);
            }

            if (map.mapTemperature.OutdoorTemp < 12f)
            {
                // Advance to warmer summer midday if quicktest rolled a chilly early morning.
                Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 15 * 60000);
            }

            Plant granitePlant = GenSpawn.Spawn(wildDef, cGranite, map) as Plant;
            granitePlant.Growth = 0.25f;
            float fertAtGranite = map.fertilityGrid.FertilityAt(cGranite);
            float growthBefore = granitePlant.Growth;
            // Ensure real outdoor sunlight glow & growth rate on zero-fertility natural rock!
            float lightFactor = granitePlant.GrowthRateFactor_Light;
            float tempFactor = granitePlant.GrowthRateFactor_Temperature;
            float growthRate = granitePlant.GrowthRate;
            float fertFactor = granitePlant.GrowthRateFactor_Fertility;
            for (int i = 0; i < 30 && granitePlant.Growth <= growthBefore + 0.005f; i++)
            {
                granitePlant.TickLong();
            }
            Info("Granite_Rough growth check: hour=" + GenLocalDate.HourOfDay(map) + " temp=" + F(map.mapTemperature.OutdoorTemp)
                + " cellFert=" + F(fertAtGranite) + " fertFactor=" + F(fertFactor) + " lightFactor=" + F(lightFactor)
                + " tempFactor=" + F(tempFactor) + " growthRate=" + F(growthRate) + " growth=" + F(growthBefore) + "->" + F(granitePlant.Growth));
            Check("natural rock cell has fertility == 0 (global fertility untouched)", fertAtGranite <= 0.001f);
            Check("wild flora GrowthRateFactor_Fertility == 1.0 on zero-fertility rock", Math.Abs(fertFactor - 1f) < 0.01f);
            Check("wild flora genuinely grows via real TickLong() on natural rock", granitePlant.Growth > growthBefore + 0.005f);

            // Per-cell material test: Granite_Rough plant -> MEASFR_Granite EVEN WITH Marble_Rough next to it!
            granitePlant.Growth = 0.85f;
            Comp_AsfrPetrifyingFlora gComp = granitePlant.GetComp<Comp_AsfrPetrifyingFlora>();
            Check("Granite_Rough plant binds MEASFR_Granite (not overridden by map Marble)", gComp.EffectiveMaterialDefName == "MEASFR_Granite");

            pawn1.Position = cGranite + IntVec3.North; pawn1.pather.StopDead();
            gComp.CompTickLong();
            Hediff_AsfrSolidification h1;
            Check("pawn1 triggered by Granite_Rough plant received MEASFR_Granite",
                AsfrApi.TryGet(pawn1, out h1) && h1.MaterialDefName == "MEASFR_Granite");
            AsfrApi.Remove(pawn1);

            Plant marblePlant = GenSpawn.Spawn(wildDef, cMarble, map) as Plant;
            marblePlant.Growth = 0.85f;
            Comp_AsfrPetrifyingFlora mComp = marblePlant.GetComp<Comp_AsfrPetrifyingFlora>();
            Check("Marble_Rough plant binds MEASFR_Marble", mComp.EffectiveMaterialDefName == "MEASFR_Marble");

            pawn2.Position = cMarble + IntVec3.North; pawn2.pather.StopDead();
            mComp.CompTickLong();
            Hediff_AsfrSolidification h2;
            Check("pawn2 triggered by Marble_Rough plant received MEASFR_Marble",
                AsfrApi.TryGet(pawn2, out h2) && h2.MaterialDefName == "MEASFR_Marble");
            AsfrApi.Remove(pawn2);

            // Use granitePlant (now in safe cooldown window and mature 0.85f) for single-harvest exhaustion test!
            harvestTarget = granitePlant;
            // Remove marblePlant so it cannot interfere or cover granitePlant.
            marblePlant.Destroy(DestroyMode.Vanish);

            phase = Phase.TestHarvestInterruptStart;
        }

        private static void StepHarvestInterruptStart()
        {
            ThingDef resinDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.ResinItemDefName);
            foreach (Thing t in map.listerThings.ThingsOfDef(resinDef).ToList()) t.Destroy(DestroyMode.Vanish);

            pawn0.Position = harvestTarget.Position + IntVec3.South;
            pawn0.pather.StopDead();
            map.designationManager.AddDesignation(new Designation(harvestTarget, DesignationDefOf.HarvestPlant));
            Job j = JobMaker.MakeJob(JobDefOf.Harvest, harvestTarget);
            pawn0.jobs.TryTakeOrderedJob(j, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TestHarvestInterruptWait;
        }

        private static void StepHarvestInterruptWait()
        {
            if (Now() - stepStartTick < 60) return;
            pawn0.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            ThingDef resinDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.ResinItemDefName);
            int resinNow = map.listerThings.ThingsOfDef(resinDef).Sum(t => t.stackCount);
            Comp_AsfrPetrifyingFlora comp = harvestTarget.GetComp<Comp_AsfrPetrifyingFlora>();
            Check("interrupted harvest yielded ZERO resin and did NOT increment harvestCount",
                resinNow == 0 && harvestTarget.Spawned && comp.HarvestCount == 0);
            phase = Phase.TestHarvestCompleteStart;
        }

        private static void StepHarvestCompleteStart()
        {
            Job j = JobMaker.MakeJob(JobDefOf.Harvest, harvestTarget);
            pawn0.jobs.TryTakeOrderedJob(j, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TestHarvestCompleteWait;
        }

        private static void StepHarvestCompleteWait()
        {
            if (harvestTarget.Destroyed)
            {
                ThingDef resinDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.ResinItemDefName);
                int resinNow = map.listerThings.ThingsOfDef(resinDef).Sum(t => t.stackCount);
                Check("single completed harvest yielded resin and exhausted plant (maxHarvests=1)", resinNow >= 2);
                phase = Phase.TestCraftingNegativesAndCancelStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("single-harvest completion timed out");
                Finish();
            }
        }

        private static void StepCraftingNegativesAndCancelStart()
        {
            // Clear nearby ground and spawn CraftingSpot + DrugLab.
            IntVec3 spotCell = workOrigin + new IntVec3(2, 0, 3);
            IntVec3 labCell = workOrigin + new IntVec3(6, 0, 3);
            craftingSpot = GenSpawn.Spawn(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("CraftingSpot")), spotCell, map) as Building_WorkTable;
            craftingSpot.SetFaction(Faction.OfPlayer);
            drugLab = GenSpawn.Spawn(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("DrugLab"), ThingDefOf.Steel), labCell, map) as Building_WorkTable;
            drugLab.SetFaction(Faction.OfPlayer);

            // Clear all map Gold / BlocksMarble / BlocksGranite / Resin / Catalyst vials so counts are exact!
            ClearAllOfDefs("MEASFR_PetrifyingResin", "Gold", "BlocksMarble", "BlocksGranite",
                "MEASFR_CatalystVial", "MEASFR_CatalystVial_Gold", "MEASFR_CatalystVial_Granite", "Neutroamine");

            // Check recipe defs: NO duplicate Steel on Marble/Gold/Granite crude recipes!
            RecipeDef goldCrude = DefDatabase<RecipeDef>.GetNamed("MEASFR_CatalystVialRecipe_Gold");
            RecipeDef marbleCrude = DefDatabase<RecipeDef>.GetNamed("MEASFR_CatalystVialRecipe");
            Check("crude Gold recipe does NOT double-count Steel", !goldCrude.fixedIngredientFilter.Allows(ThingDefOf.Steel));
            Check("crude Marble recipe does NOT double-count Steel", !marbleCrude.fixedIngredientFilter.Allows(ThingDefOf.Steel));

            // Negative 1: Only 9 Gold + 4 Resin -> REJECTED!
            SpawnStack("MEASFR_PetrifyingResin", 4, spotCell + IntVec3.South);
            SpawnStack("Gold", 9, spotCell + IntVec3.East);
            Bill_Production goldBill = MakeBill(goldCrude, craftingSpot);
            WorkGiver_DoBill wg = FindBillGiver(craftingSpot.def);
            pawn0.Position = spotCell + IntVec3.West; pawn0.pather.StopDead();
            Job j9 = wg.JobOnThing(pawn0, craftingSpot, true);
            Check("only 9 Gold REJECTED for Gold catalyst (exact 10 required)", j9 == null);

            // Negative 2: Mixed 5 Gold + 5 BlocksMarble -> REJECTED by BOTH Gold and Marble recipes!
            ClearAllOfDefs("Gold", "BlocksMarble");
            SpawnStack("Gold", 5, spotCell + IntVec3.East);
            SpawnStack("BlocksMarble", 5, spotCell + IntVec3.North);
            Job jMixGold = wg.JobOnThing(pawn0, craftingSpot, true);
            craftingSpot.BillStack.Clear();
            MakeBill(marbleCrude, craftingSpot);
            Job jMixMarble = wg.JobOnThing(pawn0, craftingSpot, true);
            Check("mixed 5 Gold + 5 Marble REJECTED (no cross-material mixing)", jMixGold == null && jMixMarble == null);

            // Negative 3: Same-material split stacks 5 Gold + 5 Gold = 10 -> starts job -> CANCEL mid-craft -> ZERO consumed!
            ClearAllOfDefs("Gold", "BlocksMarble");
            SpawnStack("Gold", 5, spotCell + IntVec3.East);
            SpawnStack("Gold", 5, spotCell + IntVec3.North);
            craftingSpot.BillStack.Clear();
            MakeBill(goldCrude, craftingSpot);
            Job jSplit = wg.JobOnThing(pawn0, craftingSpot, true);
            Check("same-material split stacks 5+5 Gold accepted", jSplit != null);
            if (jSplit == null) { Finish(); return; }
            pawn0.jobs.TryTakeOrderedJob(jSplit, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TestCraftingCancelWait;
        }

        private static void StepCraftingCancelWait()
        {
            if (Now() - stepStartTick < 100) return;
            pawn0.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            int goldNow = CountAll("Gold");
            int resinNow = CountAll("MEASFR_PetrifyingResin");
            int goldVials = CountAll("MEASFR_CatalystVial_Gold");
            Check("cancelled craft consumed ZERO Gold/Resin and produced ZERO vial (gold=" + goldNow + ", resin=" + resinNow + ")",
                goldNow == 10 && resinNow == 4 && goldVials == 0);
            phase = Phase.CraftGoldCrudeStart;
        }

        private static void StepCraftStart(string recipeDefName, string matDefName, int matCount, bool splitTwoStacks, Phase nextWait)
        {
            StopOtherColonists();
            ClearAllOfDefs("MEASFR_PetrifyingResin", matDefName);
            IntVec3 spotCell = craftingSpot.Position;
            SpawnStack("MEASFR_PetrifyingResin", 4, spotCell + IntVec3.South);
            if (splitTwoStacks)
            {
                SpawnStack(matDefName, matCount / 2, spotCell + IntVec3.East);
                SpawnStack(matDefName, matCount - (matCount / 2), spotCell + IntVec3.North);
            }
            else
            {
                SpawnStack(matDefName, matCount, spotCell + IntVec3.East);
            }

            craftingSpot.BillStack.Clear();
            MakeBill(DefDatabase<RecipeDef>.GetNamed(recipeDefName), craftingSpot);
            pawn0.Position = spotCell + IntVec3.West; pawn0.pather.StopDead();
            Job j = FindBillGiver(craftingSpot.def).JobOnThing(pawn0, craftingSpot, true);
            Check("started real crude craft " + recipeDefName, j != null);
            if (j == null) { Finish(); return; }
            pawn0.jobs.TryTakeOrderedJob(j, JobTag.Misc);
            stepStartTick = Now();
            phase = nextWait;
        }

        private static void StepCraftWait(string productDefName, int expectedCount, string matDefName, int expectedMatLeft, Phase nextPhase)
        {
            DropCarriedIfDef(pawn0, productDefName);
            if (CountAll(productDefName) >= expectedCount)
            {
                int matLeft = CountAll(matDefName);
                int resinLeft = CountAll("MEASFR_PetrifyingResin");
                Check("completed crude craft produced " + productDefName + " consuming exact 10 " + matDefName + " + 4 Resin",
                    matLeft == expectedMatLeft && resinLeft == 0);
                phase = nextPhase;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("crude craft timed out for " + productDefName);
                Finish();
            }
        }

        private static void StepCraftRefinedGoldStart()
        {
            StopOtherColonists();
            if (pawn0 != null && pawn0.needs != null)
            {
                if (pawn0.needs.food != null) pawn0.needs.food.CurLevel = 1f;
                if (pawn0.needs.rest != null) pawn0.needs.rest.CurLevel = 1f;
                if (pawn0.needs.joy != null) pawn0.needs.joy.CurLevel = 1f;
                if (pawn0.needs.mood != null) pawn0.needs.mood.CurLevel = 1f;
            }

            ResearchProjectDef drugProd = DefDatabase<ResearchProjectDef>.GetNamed("DrugProduction");
            Find.ResearchManager.FinishProject(drugProd, false, null, false);

            ClearAllOfDefs("MEASFR_PetrifyingResin", "Gold", "Neutroamine");
            IntVec3 c = drugLab.Position;
            SpawnStack("MEASFR_PetrifyingResin", 6, c + IntVec3.South);
            SpawnStack("Neutroamine", 3, c + IntVec3.West);
            SpawnStack("Gold", 15, c + IntVec3.East);
            SpawnStack("Gold", 15, c + IntVec3.North);

            drugLab.BillStack.Clear();
            MakeBill(DefDatabase<RecipeDef>.GetNamed("MEASFR_CatalystVialRefinedRecipe_Gold"), drugLab);
            // M3.1 stabilization: pin the worker right at the bench with all needs
            // topped up before dispatching, so starvation/mental-state/path noise
            // cannot abort the refined Gold x3 job and look like a craft timeout.
            pawn0.Position = drugLab.InteractionCell;
            pawn0.pather.StopDead();
            Job j = FindBillGiver(drugLab.def).JobOnThing(pawn0, drugLab, true);
            Check("started real refined Gold x3 craft (6 Resin + 3 Neutroamine + 30 Gold)", j != null);
            if (j == null) { Finish(); return; }
            pawn0.jobs.TryTakeOrderedJob(j, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.CraftGoldRefinedWait;
        }

        private static void StepCraftRefinedGoldWait()
        {
            DropCarriedIfDef(pawn0, "MEASFR_CatalystVial_Gold");
            // 1 from crude + 3 from refined = 4 Gold vials total!
            if (CountAll("MEASFR_CatalystVial_Gold") >= 4)
            {
                int goldLeft = CountAll("Gold");
                int resinLeft = CountAll("MEASFR_PetrifyingResin");
                int neutroLeft = CountAll("Neutroamine");
                Check("refined Gold x3 consumed EXACTLY 30 Gold + 6 Resin + 3 Neutroamine (not 600 Gold!)",
                    goldLeft == 0 && resinLeft == 0 && neutroLeft == 0);
                phase = Phase.VerifyStackSplitAndSave;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("refined Gold x3 craft timed out");
                Finish();
            }
        }

        private static void StepVerifyStackSplitAndSave()
        {
            Thing marbleVial = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial")).FirstOrDefault();
            Thing goldVial = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial_Gold")).OrderByDescending(t => t.stackCount).FirstOrDefault();
            Thing graniteVial = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial_Granite")).FirstOrDefault();

            Check("cross-material stacking IMPOSSIBLE (Marble vs Gold vs Granite)",
                marbleVial != null && goldVial != null && graniteVial != null
                && !marbleVial.CanStackWith(goldVial)
                && !marbleVial.CanStackWith(graniteVial)
                && !goldVial.CanStackWith(graniteVial));

            // Split gold vial stack and confirm split half keeps exact Gold material!
            Thing splitHalf = goldVial.SplitOff(1);
            GenPlace.TryPlaceThing(splitHalf, goldVial.Position + IntVec3.South, map, ThingPlaceMode.Near);
            Check("splitting Gold catalyst stack preserves exact MEASFR_CatalystVial_Gold def",
                splitHalf.def.defName == "MEASFR_CatalystVial_Gold" && goldVial.def.defName == "MEASFR_CatalystVial_Gold");

            // Seed a simulated legacy MEASFR_CatalystVialRecipe bill (old Steel=true, BlocksMarble=false)
            // onto craftingSpot BEFORE saving so real LoadedGame() migration is verified on cold reload!
            craftingSpot.BillStack.Clear();
            RecipeDef marbleCrude = DefDatabase<RecipeDef>.GetNamed("MEASFR_CatalystVialRecipe");
            Bill_Production legacyBill = MakeBill(marbleCrude, craftingSpot);
            legacyBill.ingredientFilter.SetAllow(ThingDefOf.Steel, true);
            legacyBill.ingredientFilter.SetAllow(DefDatabase<ThingDef>.GetNamed("BlocksMarble"), false);

            GameDataSaveLoader.SaveGame(SaveName);
            File.WriteAllText(
                Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName),
                pawn0.thingIDNumber + "|" + pawn1.thingIDNumber + "|" + pawn2.thingIDNumber);
            Check("saved ME_Next_B2.rws for cold reload + ingestion + legacy-bill migration verification", File.Exists(SavePath));

            // Zero-rock map honest refusal verification (performed AFTER saving so save stays pristine!):
            ThingDef wildDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.WildFloraDefName);
            foreach (Thing wf in map.listerThings.ThingsOfDef(wildDef).ToList())
            {
                wf.Destroy(DestroyMode.Vanish);
            }

            int replacedRock = 0;
            foreach (IntVec3 c in map.AllCells)
            {
                string _;
                if (AsfrSolidificationRules.TryGetNaturalRoughRockMaterial(c.GetTerrain(map), out _))
                {
                    map.terrainGrid.SetTerrain(c, TerrainDefOf.Soil);
                    replacedRock++;
                }
            }

            int remainingRock = IncidentWorker_WildPetrifyingFloraSprout.CountValidNaturalRockCells(map);
            IncidentDef incDef = DefDatabase<IncidentDef>.GetNamed(AsfrSolidificationRules.WildSproutIncidentDefName);
            IncidentParms zeroParms = StorytellerUtility.DefaultParmsNow(incDef.category, map);
            bool canFireZero = incDef.Worker.CanFireNow(zeroParms);
            bool execZero = incDef.Worker.TryExecute(zeroParms);
            int wildAfterZero = map.listerThings.ThingsOfDef(wildDef).Count;
            Info("zero-rock refusal check: replacedRock=" + replacedRock + " remaining=" + remainingRock
                + " canFire=" + canFireZero + " exec=" + execZero + " spawned=" + wildAfterZero);
            Check("zero-rock map honestly refuses WildPetrifyingFloraSprout without falling back to soil",
                remainingRock == 0 && !canFireZero && !execZero && wildAfterZero == 0);

            Finish();
        }

        // ==================== RELOAD + INGESTION VERIFICATION ====================

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadStartTick = Now();
            reloadPass = 0;
            reloadFail = 0;
            reloadPhase = ReloadPhase.WaitSettle;
            InfoReload("loaded " + SaveName + " tick=" + reloadStartTick + " sealDuringLoad=" + reloadSealCount);
            CheckReload("no duplicate seal on reload", reloadSealCount == 0);
        }

        public static void TickReload()
        {
            if (!reloadLoaded || finished) return;
            try
            {
                if (reloadPhase == ReloadPhase.WaitSettle)
                {
                    if (Now() - reloadStartTick >= 20) reloadPhase = ReloadPhase.IngestAllThree;
                    return;
                }

                if (reloadPhase == ReloadPhase.IngestAllThree)
                {
                    string[] parts = File.ReadAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName)).Trim().Split('|');
                    int i0 = int.Parse(parts[0], CultureInfo.InvariantCulture);
                    int i1 = int.Parse(parts[1], CultureInfo.InvariantCulture);
                    int i2 = int.Parse(parts[2], CultureInfo.InvariantCulture);

                    Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                    rP0 = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == i0);
                    rP1 = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == i1);
                    rP2 = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == i2);

                    Thing vMarble = m.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial")).FirstOrDefault();
                    Thing vGold = m.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial_Gold")).FirstOrDefault();
                    Thing vGranite = m.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial_Granite")).FirstOrDefault();

                    CheckReload("all 3 typed catalyst vials survived cold reload intact", vMarble != null && vGold != null && vGranite != null);

                    // Verify real LoadedGame() migrated the legacy catalyst bill on CraftingSpot!
                    Building_WorkTable reloadedSpot = m.listerBuildings.allBuildingsColonist
                        .OfType<Building_WorkTable>()
                        .FirstOrDefault(b => b.def.defName == "CraftingSpot" && b.BillStack != null && b.BillStack.Count > 0);
                    Bill migratedBill = reloadedSpot != null
                        ? reloadedSpot.BillStack.Bills.FirstOrDefault(b => b.recipe != null && b.recipe.defName == "MEASFR_CatalystVialRecipe")
                        : null;
                    ThingDef blocksMarble = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
                    CheckReload("cold reload migrated legacy catalyst bill (BlocksMarble=true, Steel=false)",
                        migratedBill != null
                        && migratedBill.ingredientFilter != null
                        && migratedBill.ingredientFilter.Allows(blocksMarble)
                        && !migratedBill.ingredientFilter.Allows(ThingDefOf.Steel));

                    OrderIngest(rP0, vMarble);
                    OrderIngest(rP1, vGold);
                    OrderIngest(rP2, vGranite);
                    reloadWaitStart = Now();
                    reloadPhase = ReloadPhase.VerifyIngestedMaterials;
                    return;
                }

                if (reloadPhase == ReloadPhase.VerifyIngestedMaterials)
                {
                    Hediff_AsfrSolidification h0, h1, h2;
                    bool ok0 = AsfrApi.TryGet(rP0, out h0);
                    bool ok1 = AsfrApi.TryGet(rP1, out h1);
                    bool ok2 = AsfrApi.TryGet(rP2, out h2);
                    if (ok0 && ok1 && ok2)
                    {
                        CheckReload("ingested Marble vial applied MEASFR_Marble", h0.MaterialDefName == "MEASFR_Marble");
                        CheckReload("ingested Gold vial applied MEASFR_Gold", h1.MaterialDefName == "MEASFR_Gold");
                        CheckReload("ingested Granite vial applied MEASFR_Granite", h2.MaterialDefName == "MEASFR_Granite");
                        FinishReload();
                        return;
                    }

                    if (Now() - reloadWaitStart > StepTimeoutTicks)
                    {
                        reloadFail++;
                        Log.Error(ReloadPrefix + "FAIL ingestion timed out");
                        FinishReload();
                    }
                }
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL exception: " + ex.GetType().Name + ": " + ex.Message);
                FinishReload();
            }
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void OrderIngest(Pawn p, Thing vial)
        {
            if (p == null || vial == null) return;
            AsfrApi.Remove(p);
            vial.SetForbidden(false, false);
            p.Position = CellFinder.StandableCellNear(vial.Position, vial.Map, 2f);
            p.pather.StopDead();
            Job j = JobMaker.MakeJob(JobDefOf.Ingest, vial);
            j.count = 1;
            j.playerForced = true;
            p.jobs.TryTakeOrderedJob(j, JobTag.Misc);
        }

        private static void FinishReload()
        {
            finished = true;
            InfoReload("SUMMARY pass=" + reloadPass + " fail=" + reloadFail);
            if (reloadFail == 0) Log.Message(ReloadPrefix + "RESULT=PASS");
            else Log.Error(ReloadPrefix + "RESULT=FAIL");
            SmokeRunner.EndNextBatch2Reload();
        }

        private static void StopOtherColonists()
        {
            foreach (Pawn c in map.mapPawns.FreeColonistsSpawned)
            {
                if (c != pawn0 && c.jobs != null && c.CurJob != null)
                {
                    c.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                }
            }
        }

        private static void ClearAllOfDefs(params string[] defNames)
        {
            for (int i = 0; i < defNames.Length; i++)
            {
                ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(defNames[i]);
                if (d == null) continue;
                foreach (Thing t in map.listerThings.ThingsOfDef(d).ToList())
                {
                    map.reservationManager.ReleaseAllForTarget(t);
                    t.Destroy(DestroyMode.Vanish);
                }
            }
        }

        private static void SpawnStack(string defName, int count, IntVec3 cell)
        {
            ThingDef d = DefDatabase<ThingDef>.GetNamed(defName);
            Thing t = ThingMaker.MakeThing(d);
            t.stackCount = count;
            GenPlace.TryPlaceThing(t, cell, map, ThingPlaceMode.Near);
            t.SetForbidden(false, false);
        }

        private static int CountAll(string defName)
        {
            ThingDef d = DefDatabase<ThingDef>.GetNamed(defName);
            int total = map.listerThings.ThingsOfDef(d).Sum(t => t.stackCount);
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p.carryTracker != null && p.carryTracker.CarriedThing != null && p.carryTracker.CarriedThing.def == d)
                {
                    total += p.carryTracker.CarriedThing.stackCount;
                }
            }

            return total;
        }

        private static void DropCarriedIfDef(Pawn p, string defName)
        {
            if (p.carryTracker != null && p.carryTracker.CarriedThing != null && p.carryTracker.CarriedThing.def.defName == defName)
            {
                Thing dropped;
                p.carryTracker.TryDropCarriedThing(p.Position, ThingPlaceMode.Near, out dropped);
            }
        }

        private static Bill_Production MakeBill(RecipeDef recipe, Building_WorkTable bench)
        {
            Bill_Production b = (Bill_Production)recipe.MakeNewBill();
            b.repeatMode = BillRepeatModeDefOf.RepeatCount;
            b.repeatCount = 1;
            b.SetStoreMode(BillStoreModeDefOf.DropOnFloor);
            bench.BillStack.AddBill(b);
            return b;
        }

        private static WorkGiver_DoBill FindBillGiver(ThingDef benchDef)
        {
            foreach (WorkGiverDef wg in DefDatabase<WorkGiverDef>.AllDefsListForReading)
            {
                if (wg != null && wg.giverClass == typeof(WorkGiver_DoBill) && wg.fixedBillGiverDefs != null && wg.fixedBillGiverDefs.Contains(benchDef))
                {
                    return wg.Worker as WorkGiver_DoBill;
                }
            }

            return null;
        }

        private static bool IsClearBox(IntVec3 origin, Map m, int w, int h)
        {
            for (int dz = -2; dz <= h; dz++)
                for (int dx = -2; dx <= w; dx++)
                {
                    IntVec3 c = origin + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m) || c.Fogged(m) || !c.Standable(m) || c.GetEdifice(m) != null) return false;
                }

            return true;
        }

        private static void Check(string label, bool cond) { if (cond) { passCount++; Info("PASS " + label); } else { failCount++; Log.Error(Prefix + "FAIL " + label); } }
        private static void Fail(string msg) { failCount++; Log.Error(Prefix + "FAIL " + msg); }
        private static void CheckReload(string label, bool cond) { if (cond) { reloadPass++; InfoReload("PASS " + label); } else { reloadFail++; Log.Error(ReloadPrefix + "FAIL " + label); } }

        private static void Finish()
        {
            if (finished) return;
            finished = true; Active = false; phase = Phase.Done;
            Info("SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0) Log.Message(Prefix + "RESULT=PASS");
            else Log.Error(Prefix + "RESULT=FAIL");
            SmokeRunner.EndNextBatch2();
        }

        public static void Info(string msg) { Log.Message(Prefix + msg); }
        public static void InfoReload(string msg) { Log.Message(ReloadPrefix + msg); }
        private static int Now() { return Find.TickManager != null ? Find.TickManager.TicksGame : 0; }
        private static string F(float v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
    }
}
