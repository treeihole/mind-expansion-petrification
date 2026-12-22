using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    public static class AsfrM3Batch1Runner
    {
        public const string Prefix = "[ASFR-M3B1] ";
        public const string ReloadPrefix = "[ASFR-M3B1Reload] ";
        public const string SaveName = "ME_M3_B1";
        public const string MarkerFileName = "ME_M3_B1.marker";

        private const float TimeoutSeconds = 300f;
        private const int StepTimeoutTicks = 15000;

        public static bool Active;

        private static bool finished;
        private static int failCount;
        private static int passCount;
        private static float startReal;
        private static int stepStartTick;
        private static Phase phase;
        private static Map map;
        private static Pawn pawn0;
        private static Pawn pawn1;
        private static Pawn pawn2;
        private static List<Plant> wildPlants = new List<Plant>();
        private static int provokeIndex;
        private static Plant harvestTarget;
        private static int harvestCountDone;
        private static Plant expiryPlant;
        private static Building_WorkTable craftingSpot;
        private static Bill_Production catalystBill;
        private static Thing craftedVial;
        private static Building_Bed bed0;
        private static Building_Bed bed1;
        private static Pawn tribalDoctor;
        private static Pawn skilledDoctor;
        private static Pawn extraAdult;
        private static int expectedResinBeforeCraft;
        private static int expectedSteelBeforeCraft;
        private static int reloadSealCount;
        private static bool reloadArmed;
        private static bool reloadLoaded;
        private static int reloadStartTick;
        private static int reloadFailCount;
        private static int reloadPassCount;

        private enum Phase
        {
            Select,
            VerifyDefsAndIncident,
            TestProvokeInterruptStart,
            TestProvokeInterruptWait,
            ProvokePatchNext,
            ProvokePatchWait,
            HarvestWildNext,
            HarvestWildWait,
            TestCooldownExpiryStart,
            TestCooldownExpiryWait,
            CraftStart,
            CraftWait,
            IngestStart,
            IngestWait,
            TendLowStart,
            TendLowWait,
            TendHighStart,
            TendHighWait,
            MultiPawnAndSave,
            Done
        }

        public static string SavePath
        {
            get { return GenFilePaths.FilePathForSavedGame(SaveName); }
        }

        public static void ArmReloadListener()
        {
            if (!reloadArmed)
            {
                MindExpansionEvents.OnSurfaceSealed += OnReloadSurfaceSealed;
                reloadArmed = true;
            }

            reloadSealCount = 0;
        }

        private static void OnReloadSurfaceSealed(Pawn _)
        {
            reloadSealCount++;
        }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                if (!SmokeRunner.Enabled
                    || !SmokeRunner.M3Batch1ReloadEnabled
                    || !SmokeRunner.IsSandboxSavePathForVisual())
                {
                    return false;
                }

                string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
                return File.Exists(marker) && File.Exists(SavePath);
            }
            catch
            {
                return false;
            }
        }

        public static void Begin()
        {
            Active = true;
            finished = false;
            failCount = 0;
            passCount = 0;
            startReal = Time.realtimeSinceStartup;
            phase = Phase.Select;
            wildPlants.Clear();
            provokeIndex = 0;
            harvestCountDone = 0;
            Info("begin Batch 1 end-to-end verification");
        }

        public static void Tick()
        {
            if (!Active || finished)
            {
                return;
            }

            if (Time.realtimeSinceStartup - startReal > TimeoutSeconds)
            {
                Fail("global timeout in phase " + phase);
                Finish();
                return;
            }

            try
            {
                switch (phase)
                {
                    case Phase.Select:
                        StepSelect();
                        break;
                    case Phase.VerifyDefsAndIncident:
                        StepVerifyDefsAndIncident();
                        break;
                    case Phase.TestProvokeInterruptStart:
                        StepProvokeInterruptStart();
                        break;
                    case Phase.TestProvokeInterruptWait:
                        StepProvokeInterruptWait();
                        break;
                    case Phase.ProvokePatchNext:
                        StepProvokePatchNext();
                        break;
                    case Phase.ProvokePatchWait:
                        StepProvokePatchWait();
                        break;
                    case Phase.HarvestWildNext:
                        StepHarvestWildNext();
                        break;
                    case Phase.HarvestWildWait:
                        StepHarvestWildWait();
                        break;
                    case Phase.TestCooldownExpiryStart:
                        StepCooldownExpiryStart();
                        break;
                    case Phase.TestCooldownExpiryWait:
                        StepCooldownExpiryWait();
                        break;
                    case Phase.CraftStart:
                        StepCraftStart();
                        break;
                    case Phase.CraftWait:
                        StepCraftWait();
                        break;
                    case Phase.IngestStart:
                        StepIngestStart();
                        break;
                    case Phase.IngestWait:
                        StepIngestWait();
                        break;
                    case Phase.TendLowStart:
                        StepTendLowStart();
                        break;
                    case Phase.TendLowWait:
                        StepTendLowWait();
                        break;
                    case Phase.TendHighStart:
                        StepTendHighStart();
                        break;
                    case Phase.TendHighWait:
                        StepTendHighWait();
                        break;
                    case Phase.MultiPawnAndSave:
                        StepMultiPawnAndSave();
                        break;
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
            if (!Active || finished)
            {
                return;
            }

            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadStartTick = Now();
            reloadFailCount = 0;
            reloadPassCount = 0;
            InfoReload("loaded " + SaveName + " at tick=" + reloadStartTick + " sealDuringLoad=" + reloadSealCount);
            CheckReload("no duplicate seal during load", reloadSealCount == 0);
        }

        public static void TickReload()
        {
            if (!reloadLoaded || finished)
            {
                return;
            }

            if (Now() - reloadStartTick < 30)
            {
                return;
            }

            try
            {
                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                CheckReload("map present", m != null);
                if (m != null)
                {
                    List<Thing> wilds = m.listerThings.ThingsOfDef(
                        DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.WildFloraDefName));
                    CheckReload("wild flora survived reload", wilds != null && wilds.Count >= 1);

                    bool foundProvokeDesignated = false;
                    bool foundCooldown = false;
                    if (wilds != null)
                    {
                        for (int i = 0; i < wilds.Count; i++)
                        {
                            Comp_AsfrPetrifyingFlora c = wilds[i].TryGetComp<Comp_AsfrPetrifyingFlora>();
                            if (c == null)
                            {
                                continue;
                            }

                            if (c.ProvokeDesignated)
                            {
                                foundProvokeDesignated = true;
                            }

                            if (c.IsInCooldown)
                            {
                                foundCooldown = true;
                            }
                        }
                    }

                    CheckReload("provokeDesignated survived reload", foundProvokeDesignated);
                    CheckReload("cooldown survived reload", foundCooldown);

                    bool foundTendedPatient = false;
                    foreach (Pawn p in m.mapPawns.FreeColonistsSpawned)
                    {
                        Hediff_AsfrSolidification h;
                        if (AsfrApi.TryGet(p, out h) && h.LastTendTick >= 0)
                        {
                            foundTendedPatient = true;
                            AsfrTendPrognosis prog = h.GetTendPrognosis();
                            CheckReload("tended prognosis persisted", prog.HasTendRecord && prog.RecordedQuality > 0f);
                            break;
                        }
                    }

                    CheckReload("tended patient persisted", foundTendedPatient);

                    bool foundZoneHint = false;
                    if (m.zoneManager != null)
                    {
                        foreach (Zone z in m.zoneManager.AllZones)
                        {
                            Zone_Growing gz = z as Zone_Growing;
                            if (gz != null && gz.GetPlantDefToGrow() != null
                                && gz.GetPlantDefToGrow().defName == AsfrSolidificationRules.FloraDefName)
                            {
                                string inspect = gz.GetInspectString() ?? string.Empty;
                                foundZoneHint = inspect.Contains(MindExpansionText.T("MEASFR_Zone_LockedCultivation"));
                            }
                        }
                    }

                    CheckReload("legacy growing zone transition hint persisted", foundZoneHint);
                }

                CheckReload("no seal fired during reload settle", reloadSealCount == 0);
            }
            catch (Exception ex)
            {
                reloadFailCount++;
                Log.Error(ReloadPrefix + "FAIL exception " + ex.GetType().Name + ": " + ex.Message);
            }

            finished = true;
            InfoReload("SUMMARY pass=" + reloadPassCount + " fail=" + reloadFailCount);
            if (reloadFailCount == 0)
            {
                Log.Message(ReloadPrefix + "RESULT=PASS");
            }
            else
            {
                Log.Error(ReloadPrefix + "RESULT=FAIL");
            }

            SmokeRunner.EndM3Batch1Reload();
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }
        }

        private static void StepSelect()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null)
            {
                return;
            }

            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned
                .Where(p => MindExpansionEligibility.IsEligibleAdult(p)
                    && !p.Dead && !p.Downed
                    && !p.WorkTypeIsDisabled(WorkTypeDefOf.PlantCutting)
                    && !p.WorkTypeIsDisabled(WorkTypeDefOf.Crafting)
                    && !p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor))
                .ToList();
            if (colonists.Count == 0 && Now() < 60)
            {
                return;
            }

            // Ensure 3 capable adult colonists exist deterministically regardless of random quicktest rolls.
            int attempts = 0;
            while (colonists.Count < 3 && attempts < 12)
            {
                attempts++;
                IntVec3 spawnCell = colonists.Count > 0
                    ? CellFinder.StandableCellNear(colonists[0].Position, map, 8f)
                    : DropCellFinder.TradeDropSpot(map);
                if (!spawnCell.IsValid)
                {
                    spawnCell = CellFinder.RandomClosewalkCellNear(map.Center, map, 12);
                }

                Pawn added = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist,
                    Faction.OfPlayer,
                    PawnGenerationContext.NonPlayer,
                    map.Tile,
                    fixedBiologicalAge: 28f));
                if (added.WorkTypeIsDisabled(WorkTypeDefOf.PlantCutting)
                    || added.WorkTypeIsDisabled(WorkTypeDefOf.Crafting)
                    || added.WorkTypeIsDisabled(WorkTypeDefOf.Doctor))
                {
                    continue;
                }

                GenSpawn.Spawn(added, spawnCell, map);
                colonists.Add(added);
            }

            pawn0 = colonists[0];
            pawn1 = colonists[1];
            pawn2 = colonists[2];
            PrepareColonistForWork(pawn0, 8, 8, 8);
            PrepareColonistForWork(pawn1, 6, 6, 6);
            PrepareColonistForWork(pawn2, 6, 6, 6);
            Info("selected pawns: " + pawn0.LabelShort + ", " + pawn1.LabelShort + ", " + pawn2.LabelShort);
            phase = Phase.VerifyDefsAndIncident;
        }

        private static void StepVerifyDefsAndIncident()
        {
            ThingDef wildDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.WildFloraDefName);
            ThingDef cultDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.FloraDefName);
            ThingDef resinDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.ResinItemDefName);
            ResearchProjectDef cultRes = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(AsfrSolidificationRules.CultivationResearchDefName);
            RecipeDef crudeRecipe = DefDatabase<RecipeDef>.GetNamedSilentFail(AsfrSolidificationRules.CatalystRecipeDefName);
            RecipeDef refinedRecipe = DefDatabase<RecipeDef>.GetNamedSilentFail(AsfrSolidificationRules.CatalystRefinedRecipeDefName);
            RecipeDef antidoteRecipe = DefDatabase<RecipeDef>.GetNamedSilentFail(AsfrSolidificationRules.AntidoteItemDefName + "Recipe");
            IncidentDef incidentDef = DefDatabase<IncidentDef>.GetNamedSilentFail(AsfrSolidificationRules.WildSproutIncidentDefName);

            Check("wild flora def exists", wildDef != null && wildDef.plant != null);
            Check("wild flora NOT sowable", wildDef != null && wildDef.plant != null && !wildDef.plant.Sowable);
            Check("wild flora yields resin", wildDef != null && wildDef.plant != null && wildDef.plant.harvestedThingDef == resinDef);
            Check("cultivated flora exists and sowable", cultDef != null && cultDef.plant != null && cultDef.plant.Sowable);
            Check("cultivated flora requires cultivation research",
                cultDef != null && cultDef.plant != null && cultDef.plant.sowResearchPrerequisites != null
                && cultDef.plant.sowResearchPrerequisites.Contains(cultRes));
            Check("cultivation research unfinished initially", cultRes != null && !cultRes.IsFinished);

            Check("crude catalyst recipe requires resin",
                crudeRecipe != null && crudeRecipe.ingredients != null
                && crudeRecipe.ingredients.Any(i => i.filter != null && i.filter.Allows(resinDef)));
            ThingDef neutroDef = DefDatabase<ThingDef>.GetNamedSilentFail("Neutroamine");
            Check("crude catalyst recipe removed neutroamine shortcut",
                crudeRecipe != null && crudeRecipe.ingredients != null && neutroDef != null
                && !crudeRecipe.ingredients.Any(i => i.filter != null && i.filter.Allows(neutroDef)));
            Check("refined catalyst recipe locked by cultivation research",
                refinedRecipe != null && refinedRecipe.researchPrerequisite == cultRes && !refinedRecipe.AvailableNow);
            Check("antidote recipe does not require petrifying resin",
                antidoteRecipe != null && antidoteRecipe.ingredients != null
                && !antidoteRecipe.ingredients.Any(i => i.filter != null && i.filter.Allows(resinDef)));

            // Verify legacy growing zone transition behavior when cultivation research is unfinished.
            IntVec3 zoneOrigin;
            if (CellFinder.TryFindRandomCellNear(pawn0.Position, map, 12,
                c => c.Standable(map) && map.fertilityGrid.FertilityAt(c) >= 0.7f && c.GetZone(map) == null && c.GetEdifice(map) == null,
                out zoneOrigin))
            {
                Zone_Growing testZone = new Zone_Growing(map.zoneManager);
                map.zoneManager.RegisterZone(testZone);
                testZone.AddCell(zoneOrigin);
                testZone.SetPlantDefToGrow(cultDef);
                string zoneInspect = testZone.GetInspectString() ?? string.Empty;
                Check("legacy growing zone shows unfinished research transition hint",
                    zoneInspect.Contains(MindExpansionText.T("MEASFR_Zone_LockedCultivation")));
                WorkGiverDef sowDef = DefDatabase<WorkGiverDef>.AllDefsListForReading
                    .FirstOrDefault(w => w != null && w.giverClass == typeof(WorkGiver_GrowerSow));
                WorkGiver_GrowerSow sowGiver = sowDef != null
                    ? sowDef.Worker as WorkGiver_GrowerSow
                    : new WorkGiver_GrowerSow();
                Check("unfinished research blocks sowing cultivated flora",
                    sowGiver != null && sowGiver.JobOnCell(pawn0, zoneOrigin, false) == null);
            }
            else
            {
                Fail("could not place legacy transition test growing zone");
            }

            // Invoke the real wild incident through its standard IncidentWorker entry.
            int lettersBefore = Find.LetterStack.LettersListForReading.Count;
            IncidentParms parms = new IncidentParms { target = map, forced = true };
            bool fired = incidentDef != null && incidentDef.Worker != null && incidentDef.Worker.TryExecute(parms);
            Check("wild flora incident fired through real IncidentWorker", fired);

            wildPlants = map.listerThings.ThingsOfDef(wildDef).OfType<Plant>().ToList();
            Check("wild incident spawned 3-5 plants (actual=" + wildPlants.Count + ")",
                wildPlants.Count >= 3 && wildPlants.Count <= 5);
            Check("wild incident delivered warning letter",
                Find.LetterStack.LettersListForReading.Count > lettersBefore);

            // Ensure at least 3 wild plants are mature enough for harvest tests (two to harvest >= 4 resin, one for cooldown expiry test).
            for (int i = 0; i < wildPlants.Count && i < 3; i++)
            {
                if (wildPlants[i].Growth < 0.85f)
                {
                    wildPlants[i].Growth = 0.88f;
                }
            }

            Plant sampleArmed = wildPlants.FirstOrDefault(p => p.HarvestableNow);
            Check("armed mature wild plant present", sampleArmed != null);
            if (sampleArmed != null)
            {
                Comp_AsfrPetrifyingFlora comp = sampleArmed.GetComp<Comp_AsfrPetrifyingFlora>();
                Check("armed plant is armed and unsafe to harvest", comp != null && comp.IsArmed && !comp.IsSafeToHarvestNow);
                Designator_PlantsHarvest des = new Designator_PlantsHarvest();
                AcceptanceReport report = des.CanDesignateThing(sampleArmed);
                Check("Designator_PlantsHarvest rejects armed plant with reason",
                    !report.Accepted && !string.IsNullOrEmpty(report.Reason));
                WorkGiver_GrowerHarvest growerHarvest = new WorkGiver_GrowerHarvest();
                Check("WorkGiver_GrowerHarvest skips armed plant",
                    !growerHarvest.HasJobOnCell(pawn0, sampleArmed.Position, false));
                map.designationManager.AddDesignation(new Designation(sampleArmed, DesignationDefOf.HarvestPlant));
                WorkGiver_PlantsCut cutGiver = new WorkGiver_PlantsCut();
                Check("WorkGiver_PlantsCut blocks forced harvest on armed plant",
                    cutGiver.JobOnThing(pawn0, sampleArmed, true) == null);
                map.designationManager.RemoveAllDesignationsOn(sampleArmed);
            }

            phase = Phase.TestProvokeInterruptStart;
        }

        private static void StepProvokeInterruptStart()
        {
            Plant target = wildPlants.FirstOrDefault(p => p != null && p.Spawned && p.GetComp<Comp_AsfrPetrifyingFlora>().IsArmed);
            if (target == null)
            {
                Fail("no armed wild plant for interrupt test");
                Finish();
                return;
            }

            WorkGiver_ProvokePetrifyingFlora provokeGiver = new WorkGiver_ProvokePetrifyingFlora();
            Job job = provokeGiver.JobOnThing(pawn0, target, true);
            Check("provoke job created for interrupt test", job != null);
            if (job == null)
            {
                Finish();
                return;
            }

            pawn0.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TestProvokeInterruptWait;
        }

        private static void StepProvokeInterruptWait()
        {
            if (Now() - stepStartTick < 40)
            {
                return;
            }

            Plant target = wildPlants.FirstOrDefault(p => p != null && p.Spawned);
            pawn0.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            Comp_AsfrPetrifyingFlora comp = target != null ? target.GetComp<Comp_AsfrPetrifyingFlora>() : null;
            Hediff_AsfrSolidification h;
            Check("interrupted provoke kept plant armed", comp != null && comp.IsArmed);
            Check("interrupted provoke did not solidify pawn0", !AsfrApi.TryGet(pawn0, out h));
            provokeIndex = 0;
            phase = Phase.ProvokePatchNext;
        }

        private static void StepProvokePatchNext()
        {
            while (provokeIndex < wildPlants.Count)
            {
                Plant p = wildPlants[provokeIndex];
                if (p == null || !p.Spawned)
                {
                    provokeIndex++;
                    continue;
                }

                Comp_AsfrPetrifyingFlora comp = p.GetComp<Comp_AsfrPetrifyingFlora>();
                if (comp == null || !comp.IsArmed)
                {
                    provokeIndex++;
                    continue;
                }

                WorkGiver_ProvokePetrifyingFlora provokeGiver = new WorkGiver_ProvokePetrifyingFlora();
                comp.ProvokeDesignated = true;
                Job job = provokeGiver.JobOnThing(pawn0, p, true);
                if (job == null)
                {
                    // Dense center plant might need outer plants provoked first; try next armed plant with a safe cell.
                    Plant reachable = wildPlants.FirstOrDefault(cand =>
                        cand != null && cand.Spawned
                        && cand.GetComp<Comp_AsfrPetrifyingFlora>().IsArmed
                        && provokeGiver.JobOnThing(pawn0, cand, true) != null);
                    if (reachable == null)
                    {
                        Fail("could not find safe standoff cell for any remaining armed wild plant");
                        Finish();
                        return;
                    }

                    p = reachable;
                    comp = p.GetComp<Comp_AsfrPetrifyingFlora>();
                    comp.ProvokeDesignated = true;
                    job = provokeGiver.JobOnThing(pawn0, p, true);
                }

                Check("standoff cell is outside 3.5 danger radius",
                    job.targetB.Cell.DistanceTo(p.Position) > AsfrSolidificationRules.FloraRadius);
                pawn0.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                stepStartTick = Now();
                phase = Phase.ProvokePatchWait;
                return;
            }

            Hediff_AsfrSolidification affected;
            Check("entire wild patch pacified without solidifying pawn0", !AsfrApi.TryGet(pawn0, out affected));
            harvestCountDone = 0;
            phase = Phase.HarvestWildNext;
        }

        private static void StepProvokePatchWait()
        {
            bool anyStillInJob = pawn0.CurJobDef != null
                && pawn0.CurJobDef.defName == AsfrSolidificationRules.ProvokeFloraJobDefName;
            if (anyStillInJob)
            {
                if (Now() - stepStartTick > StepTimeoutTicks)
                {
                    Fail("provoke job timed out");
                    Finish();
                }

                return;
            }

            // Re-scan from 0 in case we provoked out-of-order from outer edge inward.
            provokeIndex = 0;
            phase = Phase.ProvokePatchNext;
        }

        private static void StepHarvestWildNext()
        {
            if (harvestCountDone >= 2)
            {
                ThingDef resinDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.ResinItemDefName);
                int totalResin = map.listerThings.ThingsOfDef(resinDef).Sum(t => t.stackCount);
                Info("total real harvested resin=" + totalResin);
                Check("real wild harvesting yielded >= 4 petrifying resin", totalResin >= 4);
                phase = Phase.TestCooldownExpiryStart;
                return;
            }

            harvestTarget = wildPlants.FirstOrDefault(p =>
                p != null && p.Spawned
                && p.GetComp<Comp_AsfrPetrifyingFlora>() != null
                && p.GetComp<Comp_AsfrPetrifyingFlora>().IsSafeToHarvestNow);
            if (harvestTarget == null)
            {
                Fail("no safe mature wild plant available for harvest #" + (harvestCountDone + 1));
                Finish();
                return;
            }

            Designator_PlantsHarvest des = new Designator_PlantsHarvest();
            Check("Designator_PlantsHarvest accepts safe mature plant", des.CanDesignateThing(harvestTarget).Accepted);
            map.designationManager.AddDesignation(new Designation(harvestTarget, DesignationDefOf.HarvestPlant));
            Job harvestJob = JobMaker.MakeJob(JobDefOf.Harvest, harvestTarget);
            pawn0.jobs.TryTakeOrderedJob(harvestJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.HarvestWildWait;
        }

        private static void StepHarvestWildWait()
        {
            if (pawn0.CurJobDef == JobDefOf.Harvest)
            {
                if (Now() - stepStartTick > StepTimeoutTicks)
                {
                    Fail("harvest job timed out");
                    Finish();
                }

                return;
            }

            Check("harvested plant regrows from ~25% growth", harvestTarget != null && harvestTarget.Growth <= 0.35f);
            harvestCountDone++;
            phase = Phase.HarvestWildNext;
        }

        private static void StepCooldownExpiryStart()
        {
            expiryPlant = wildPlants.FirstOrDefault(p =>
                p != null && p.Spawned
                && p.GetComp<Comp_AsfrPetrifyingFlora>() != null
                && p.GetComp<Comp_AsfrPetrifyingFlora>().IsSafeToHarvestNow);
            if (expiryPlant == null)
            {
                Fail("no 3rd safe mature plant for cooldown expiry abort test");
                Finish();
                return;
            }

            Comp_AsfrPetrifyingFlora comp = expiryPlant.GetComp<Comp_AsfrPetrifyingFlora>();
            FieldInfo nttField = typeof(Comp_AsfrPetrifyingFlora).GetField("nextTriggerTick", BindingFlags.Instance | BindingFlags.NonPublic);
            nttField.SetValue(comp, Now() + 15);
            map.designationManager.AddDesignation(new Designation(expiryPlant, DesignationDefOf.HarvestPlant));
            Job harvestJob = JobMaker.MakeJob(JobDefOf.Harvest, expiryPlant);
            pawn0.jobs.TryTakeOrderedJob(harvestJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TestCooldownExpiryWait;
        }

        private static void StepCooldownExpiryWait()
        {
            if (Now() - stepStartTick < 30)
            {
                return;
            }

            Comp_AsfrPetrifyingFlora comp = expiryPlant.GetComp<Comp_AsfrPetrifyingFlora>();
            Check("cooldown expired and plant re-armed", comp != null && comp.IsArmed);
            Check("harvest job aborted cleanly when safe window expired", pawn0.CurJobDef != JobDefOf.Harvest);
            map.designationManager.RemoveAllDesignationsOn(expiryPlant);
            // Leave this plant marked provokeDesignated for reload verification later.
            if (comp != null)
            {
                comp.ProvokeDesignated = true;
            }

            phase = Phase.CraftStart;
        }

        private static void StepCraftStart()
        {
            IntVec3 spotCell;
            if (!CellFinder.TryFindRandomCellNear(pawn0.Position, map, 10,
                c => c.Standable(map) && c.GetEdifice(map) == null && !c.Fogged(map),
                out spotCell))
            {
                Fail("could not find cell for CraftingSpot");
                Finish();
                return;
            }

            ThingDef spotDef = DefDatabase<ThingDef>.GetNamed("CraftingSpot");
            craftingSpot = GenSpawn.Spawn(ThingMaker.MakeThing(spotDef), spotCell, map) as Building_WorkTable;
            craftingSpot.SetFaction(Faction.OfPlayer);

            // Gather harvested resin & ensure at least 10 steel are right next to the CraftingSpot.
            ThingDef resinDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.ResinItemDefName);
            foreach (Pawn col in map.mapPawns.FreeColonistsSpawned)
            {
                if (col != pawn0 && col.jobs != null && col.CurJob != null)
                {
                    col.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                }
            }

            List<Thing> resins = map.listerThings.ThingsOfDef(resinDef).ToList();
            for (int i = 0; i < resins.Count; i++)
            {
                map.reservationManager.ReleaseAllForTarget(resins[i]);
                resins[i].SetForbidden(false, false);
                IntVec3 nearSpot = CellFinder.StandableCellNear(spotCell, map, 3f);
                if (nearSpot.IsValid)
                {
                    resins[i].Position = nearSpot;
                }
            }

            Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
            steel.stackCount = 15;
            GenPlace.TryPlaceThing(steel, spotCell + IntVec3.East, map, ThingPlaceMode.Near);

            expectedResinBeforeCraft = map.listerThings.ThingsOfDef(resinDef).Sum(t => t.stackCount);
            expectedSteelBeforeCraft = map.listerThings.ThingsOfDef(ThingDefOf.Steel).Sum(t => t.stackCount);

            RecipeDef catalystRecipe = DefDatabase<RecipeDef>.GetNamed(AsfrSolidificationRules.CatalystRecipeDefName);
            catalystBill = (Bill_Production)catalystRecipe.MakeNewBill();
            catalystBill.repeatMode = BillRepeatModeDefOf.RepeatCount;
            catalystBill.repeatCount = 1;
            catalystBill.SetStoreMode(BillStoreModeDefOf.DropOnFloor);
            craftingSpot.BillStack.AddBill(catalystBill);

            if (pawn0.needs != null)
            {
                if (pawn0.needs.food != null) pawn0.needs.food.CurLevel = 1f;
                if (pawn0.needs.rest != null) pawn0.needs.rest.CurLevel = 1f;
            }

            // Teleport pawn0 nearby to avoid long cross-map walks.
            pawn0.Position = CellFinder.StandableCellNear(spotCell, map, 2f);
            pawn0.pather.StopDead();
            WorkGiver_DoBill billGiver = FindCraftingSpotBillGiver(craftingSpot.def);
            Job craftJob = billGiver != null ? billGiver.JobOnThing(pawn0, craftingSpot, true) : null;
            Check("real WorkGiver_DoBill created catalyst crafting job", craftJob != null);
            if (craftJob == null)
            {
                Finish();
                return;
            }

            pawn0.jobs.TryTakeOrderedJob(craftJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.CraftWait;
        }

        private static void StepCraftWait()
        {
            ThingDef vialDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.CatalystItemDefName);
            List<Thing> vials = map.listerThings.ThingsOfDef(vialDef);
            Thing carriedVial = pawn0.carryTracker != null && pawn0.carryTracker.CarriedThing != null
                && pawn0.carryTracker.CarriedThing.def == vialDef
                ? pawn0.carryTracker.CarriedThing
                : null;
            if (carriedVial != null)
            {
                Thing dropped;
                pawn0.carryTracker.TryDropCarriedThing(pawn0.Position, ThingPlaceMode.Near, out dropped);
                vials = map.listerThings.ThingsOfDef(vialDef);
            }

            if (vials.Count > 0)
            {
                craftedVial = vials[0];
                ThingDef resinDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.ResinItemDefName);
                int resinAfter = map.listerThings.ThingsOfDef(resinDef).Sum(t => t.stackCount);
                int steelAfter = map.listerThings.ThingsOfDef(ThingDefOf.Steel).Sum(t => t.stackCount);
                Info("crafted vial id=" + craftedVial.thingIDNumber
                    + " resin=" + expectedResinBeforeCraft + "->" + resinAfter
                    + " steel=" + expectedSteelBeforeCraft + "->" + steelAfter);
                Check("crafting consumed 4 petrifying resin", expectedResinBeforeCraft - resinAfter == 4);
                Check("crafting consumed 5 steel", expectedSteelBeforeCraft - steelAfter == 5);
                phase = Phase.IngestStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("catalyst crafting job timed out");
                Finish();
                return;
            }

            if (pawn0.CurJobDef != JobDefOf.DoBill && catalystBill.repeatCount > 0)
            {
                WorkGiver_DoBill billGiver = FindCraftingSpotBillGiver(craftingSpot.def);
                Job retry = billGiver != null ? billGiver.JobOnThing(pawn0, craftingSpot, true) : null;
                if (retry != null)
                {
                    pawn0.jobs.TryTakeOrderedJob(retry, JobTag.Misc);
                }
            }
        }

        private static void StepIngestStart()
        {
            // Clear any accidental flora solidification triggered during the preceding safe-window-expiry proximity test.
            AsfrApi.Remove(pawn0);
            craftedVial.SetForbidden(false, false);
            Job ingestJob = JobMaker.MakeJob(JobDefOf.Ingest, craftedVial);
            ingestJob.count = 1;
            ingestJob.playerForced = true;
            pawn0.jobs.TryTakeOrderedJob(ingestJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.IngestWait;
        }

        private static void StepIngestWait()
        {
            Hediff_AsfrSolidification h;
            if (AsfrApi.TryGet(pawn0, out h))
            {
                AsfrTendPrognosis untendedProg = h.GetTendPrognosis();
                string inspect = h.GetInspectString() ?? string.Empty;
                Info("ingested crafted catalyst severity=" + F(h.Severity)
                    + " source=" + h.SourceKey
                    + " untendedHours=" + untendedProg.UntendedHoursToSeal
                    + " inspect=" + inspect.Replace("\n", " | "));
                Check("ingested catalyst severity ~15%", Math.Abs(h.Severity - 0.15f) <= 0.03f);
                Check("ingested catalyst source is Catalyst", h.SourceKey == AsfrSolidificationRules.SourceCatalystKey);
                Check("untended prognosis has HasTendRecord=false", !untendedProg.HasTendRecord);
                Check("untended health hint shows source", inspect.Contains(MindExpansionText.T(AsfrSolidificationRules.SourceCatalystKey)));
                Check("untended health hint does not fabricate tend quality",
                    inspect.Contains(MindExpansionText.T("MEASFR_Hint_PrognosisNoTend", untendedProg.UntendedHoursToSeal)));
                phase = Phase.TendLowStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("catalyst ingest timed out");
                Finish();
            }
        }

        private static void StepTendLowStart()
        {
            // Spawn two beds & real doctors: low-medical tribal doctor vs high-quality doctor.
            IntVec3 bedCell0 = CellFinder.StandableCellNear(craftingSpot.Position + new IntVec3(3, 0, 0), map, 5f);
            IntVec3 bedCell1 = CellFinder.StandableCellNear(craftingSpot.Position + new IntVec3(-3, 0, 0), map, 5f);
            ThingDef spotBedDef = DefDatabase<ThingDef>.GetNamed("SleepingSpot");
            bed0 = GenSpawn.Spawn(ThingMaker.MakeThing(spotBedDef), bedCell0, map) as Building_Bed;
            bed0.SetFaction(Faction.OfPlayer);
            bed0.Medical = true;
            bed1 = GenSpawn.Spawn(ThingMaker.MakeThing(spotBedDef), bedCell1, map) as Building_Bed;
            bed1.SetFaction(Faction.OfPlayer);
            bed1.Medical = true;

            tribalDoctor = pawn1;
            tribalDoctor.skills.GetSkill(SkillDefOf.Medicine).Level = 2;
            pawn0.playerSettings.medCare = MedicalCareCategory.NoMeds;

            // Put pawn0 in medical bed0.
            pawn0.Position = bed0.Position;
            pawn0.pather.StopDead();
            Job layJob = JobMaker.MakeJob(JobDefOf.LayDown, bed0);
            layJob.restUntilHealed = true;
            pawn0.jobs.StartJob(layJob, JobCondition.InterruptForced);

            tribalDoctor.Position = CellFinder.StandableCellNear(bed0.Position, map, 2f);
            tribalDoctor.pather.StopDead();
            Job tendJob = JobMaker.MakeJob(JobDefOf.TendPatient, pawn0);
            tribalDoctor.jobs.TryTakeOrderedJob(tendJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TendLowWait;
        }

        private static void StepTendLowWait()
        {
            Hediff_AsfrSolidification h;
            if (AsfrApi.TryGet(pawn0, out h) && h.LastTendTick >= 0)
            {
                AsfrTendPrognosis prog = h.GetTendPrognosis();
                string inspect = h.GetInspectString() ?? string.Empty;
                Info("low-medical tribal tend quality=" + F(h.LastTendQuality)
                    + " resist=" + F(h.Resistance)
                    + " resistFirst=" + prog.ResistanceProjectedFirst
                    + " hours=" + prog.EstimatedHoursToOutcome
                    + " secPct=" + prog.ProjectedSecondaryPercent);
                Check("tribal tend recorded real quality > 0", h.LastTendQuality > 0f && h.LastTendQuality < 0.50f);
                Check("tribal tend raised resistance", h.Resistance > 0f);
                Check("tribal tend prognosis warns of sealing risk", prog.HasTendRecord && !prog.ResistanceProjectedFirst);
                Check("health hint shows conditional seal risk text",
                    inspect.Contains(MindExpansionText.T(
                        "MEASFR_Hint_PrognosisSealRisk",
                        AsfrSolidificationRules.Percent(prog.RecordedQuality),
                        prog.EstimatedHoursToOutcome,
                        prog.ProjectedSecondaryPercent)));
                phase = Phase.TendHighStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("low-medical tribal tend timed out");
                Finish();
                return;
            }

            if (tribalDoctor.CurJobDef != JobDefOf.TendPatient)
            {
                Job tendJob = JobMaker.MakeJob(JobDefOf.TendPatient, pawn0);
                tribalDoctor.jobs.TryTakeOrderedJob(tendJob, JobTag.Misc);
            }
        }

        private static void StepTendHighStart()
        {
            // Apply solidification to pawn1 (after it finished tribal tend), then tend with high-skill doctor + industrial med.
            AsfrApi.Apply(pawn1, AsfrSolidificationRules.DefaultMaterialDefName, 0.15f, AsfrSolidificationRules.SourceCatalystKey, false);
            skilledDoctor = pawn2;
            skilledDoctor.skills.GetSkill(SkillDefOf.Medicine).Level = 16;
            pawn1.playerSettings.medCare = MedicalCareCategory.NormalOrWorse;

            Thing med = ThingMaker.MakeThing(ThingDefOf.MedicineIndustrial);
            med.stackCount = 3;
            GenPlace.TryPlaceThing(med, bed1.Position + IntVec3.East, map, ThingPlaceMode.Near);

            pawn1.Position = bed1.Position;
            pawn1.pather.StopDead();
            Job layJob = JobMaker.MakeJob(JobDefOf.LayDown, bed1);
            layJob.restUntilHealed = true;
            pawn1.jobs.StartJob(layJob, JobCondition.InterruptForced);

            skilledDoctor.Position = CellFinder.StandableCellNear(bed1.Position, map, 2f);
            skilledDoctor.pather.StopDead();
            Job tendJob = JobMaker.MakeJob(JobDefOf.TendPatient, pawn1, med);
            tendJob.count = 1;
            skilledDoctor.jobs.TryTakeOrderedJob(tendJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TendHighWait;
        }

        private static void StepTendHighWait()
        {
            Hediff_AsfrSolidification h;
            if (AsfrApi.TryGet(pawn1, out h) && h.LastTendTick >= 0)
            {
                AsfrTendPrognosis prog = h.GetTendPrognosis();
                Comp_MindExpansion mind = pawn1.GetComp<Comp_MindExpansion>();
                Info("high-quality tend quality=" + F(h.LastTendQuality)
                    + " resist=" + F(h.Resistance)
                    + " resistFirst=" + prog.ResistanceProjectedFirst
                    + " hours=" + prog.EstimatedHoursToOutcome
                    + " secPct=" + prog.ProjectedSecondaryPercent);
                Check("high-quality tend recorded quality >= 0.55", h.LastTendQuality >= 0.55f);
                Check("high-quality tend prognosis predicts resistance first", prog.HasTendRecord && prog.ResistanceProjectedFirst);
                Check("mind/body separated: early solidification does not restrict actions",
                    mind != null && !mind.IsActionRestricted && !mind.IsLucidObserver);
                phase = Phase.MultiPawnAndSave;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("high-quality tend timed out");
                Finish();
                return;
            }

            if (skilledDoctor.CurJobDef != JobDefOf.TendPatient)
            {
                Thing med = map.listerThings.ThingsOfDef(ThingDefOf.MedicineIndustrial).FirstOrDefault();
                Job tendJob = med != null
                    ? JobMaker.MakeJob(JobDefOf.TendPatient, pawn1, med)
                    : JobMaker.MakeJob(JobDefOf.TendPatient, pawn1);
                tendJob.count = 1;
                skilledDoctor.jobs.TryTakeOrderedJob(tendJob, JobTag.Misc);
            }
        }

        private static void StepMultiPawnAndSave()
        {
            IntVec3 testCenter;
            if (!CellFinder.TryFindRandomCellNear(pawn2.Position, map, 15,
                c => c.Standable(map) && !c.Fogged(map) && c.GetEdifice(map) == null
                    && (c + IntVec3.North).Standable(map)
                    && (c + IntVec3.South).Standable(map)
                    && (c + IntVec3.East).Standable(map)
                    && (c + IntVec3.West).Standable(map),
                out testCenter))
            {
                Fail("could not find cell for multi-pawn flora test");
                Finish();
                return;
            }

            ThingDef wildDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.WildFloraDefName);
            Plant multiPlant = GenSpawn.Spawn(wildDef, testCenter, map) as Plant;
            multiPlant.Growth = 0.85f;
            Comp_AsfrPetrifyingFlora multiComp = multiPlant.GetComp<Comp_AsfrPetrifyingFlora>();

            // 1. A real permanently-ineligible species (domestic-only Chicken, vanilla
            // Wildness 0) must still not trigger or consume cooldown. #36-2 opens the 45
            // wild-capable ordinary candidates; it does not open domestic-only species.
            PawnKindDef animalKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Chicken");
            if (animalKind != null)
            {
                Pawn animal = PawnGenerator.GeneratePawn(new PawnGenerationRequest(animalKind, null, PawnGenerationContext.NonPlayer, map.Tile));
                GenSpawn.Spawn(animal, testCenter + IntVec3.North, map);
                multiComp.CompTickLong();
                Check("unopened animal candidate does not consume flora cooldown", multiComp.NextTriggerTick == 0 && multiComp.IsArmed);
                animal.Destroy(DestroyMode.Vanish);
            }

            // 2. Multiple adults approaching: pawn0 (already solidified), pawn2 (healthy), extraAdult (healthy).
            extraAdult = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                fixedBiologicalAge: 28f));
            GenSpawn.Spawn(extraAdult, testCenter + IntVec3.East, map);

            Hediff_AsfrSolidification pawn0Before;
            AsfrApi.TryGet(pawn0, out pawn0Before);
            float sev0Before = pawn0Before != null ? pawn0Before.Severity : 0f;

            // Ensure pawn2 starts healthy even if pawn2 wandered near wild flora earlier in the quicktest.
            AsfrApi.Remove(pawn2);

            pawn0.Position = testCenter + IntVec3.West;
            pawn0.pather.StopDead();
            pawn2.Position = testCenter + IntVec3.South;
            pawn2.pather.StopDead();

            int nowBefore = Now();
            multiComp.CompTickLong();

            Hediff_AsfrSolidification h0After, h2After, hExtraAfter;
            Check("already-solidified pawn0 did not stack",
                AsfrApi.TryGet(pawn0, out h0After) && Math.Abs(h0After.Severity - sev0Before) <= 0.02f);
            Check("healthy pawn2 solidified on multi-approach",
                AsfrApi.TryGet(pawn2, out h2After) && h2After.Severity >= 0.095f && h2After.Severity <= 0.21f);
            Check("healthy extraAdult solidified on multi-approach",
                AsfrApi.TryGet(extraAdult, out hExtraAfter) && hExtraAfter.Severity >= 0.095f && hExtraAfter.Severity <= 0.21f);
            Check("flora entered 72h cooldown after multi-approach",
                multiComp.NextTriggerTick >= nowBefore + AsfrSolidificationRules.FloraCooldownTicks);

            // Ensure an armed wild plant carries ProvokeDesignated=true right before saving for reload check.
            Plant armedForReload = wildPlants.FirstOrDefault(p =>
                p != null && p.Spawned && p.GetComp<Comp_AsfrPetrifyingFlora>() != null
                && p.GetComp<Comp_AsfrPetrifyingFlora>().IsArmed);
            if (armedForReload == null && wildPlants.Count > 0 && wildPlants[0] != null && wildPlants[0].Spawned)
            {
                armedForReload = wildPlants[0];
                armedForReload.Growth = 0.85f;
                Comp_AsfrPetrifyingFlora ac = armedForReload.GetComp<Comp_AsfrPetrifyingFlora>();
                FieldInfo nttField = typeof(Comp_AsfrPetrifyingFlora).GetField("nextTriggerTick", BindingFlags.Instance | BindingFlags.NonPublic);
                if (ac != null && nttField != null) nttField.SetValue(ac, 0);
            }

            if (armedForReload != null)
            {
                armedForReload.GetComp<Comp_AsfrPetrifyingFlora>().ProvokeDesignated = true;
            }

            // Save for cross-process reload verification.
            GameDataSaveLoader.SaveGame(SaveName);
            string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
            File.WriteAllText(marker, "M3B1=" + Now());
            Check("saved ME_M3_B1.rws for reload test", File.Exists(SavePath));

            Finish();
        }

        private static WorkGiver_DoBill FindCraftingSpotBillGiver(ThingDef benchDef)
        {
            if (benchDef == null)
            {
                return null;
            }

            foreach (WorkGiverDef wg in DefDatabase<WorkGiverDef>.AllDefsListForReading)
            {
                if (wg == null || wg.giverClass != typeof(WorkGiver_DoBill))
                {
                    continue;
                }

                if (wg.fixedBillGiverDefs != null && wg.fixedBillGiverDefs.Contains(benchDef))
                {
                    return wg.Worker as WorkGiver_DoBill;
                }
            }

            return null;
        }

        private static void PrepareColonistForWork(Pawn p, int plants, int crafting, int medicine)
        {
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                p.workSettings.SetPriority(WorkTypeDefOf.PlantCutting, 1);
                p.workSettings.SetPriority(WorkTypeDefOf.Growing, 1);
                p.workSettings.SetPriority(WorkTypeDefOf.Crafting, 1);
                p.workSettings.SetPriority(WorkTypeDefOf.Doctor, 1);
            }

            if (p.skills != null)
            {
                p.skills.GetSkill(SkillDefOf.Plants).Level = plants;
                p.skills.GetSkill(SkillDefOf.Crafting).Level = crafting;
                p.skills.GetSkill(SkillDefOf.Medicine).Level = medicine;
            }
        }

        private static void Check(string label, bool condition)
        {
            if (condition)
            {
                passCount++;
                Info("PASS " + label);
            }
            else
            {
                failCount++;
                Log.Error(Prefix + "FAIL " + label);
            }
        }

        private static void Fail(string msg)
        {
            failCount++;
            Log.Error(Prefix + "FAIL " + msg);
        }

        private static void CheckReload(string label, bool condition)
        {
            if (condition)
            {
                reloadPassCount++;
                InfoReload("PASS " + label);
            }
            else
            {
                reloadFailCount++;
                Log.Error(ReloadPrefix + "FAIL " + label);
            }
        }

        private static void Finish()
        {
            if (finished)
            {
                return;
            }

            finished = true;
            Active = false;
            phase = Phase.Done;
            Info("SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0)
            {
                Log.Message(Prefix + "RESULT=PASS");
            }
            else
            {
                Log.Error(Prefix + "RESULT=FAIL");
            }

            SmokeRunner.EndM3Batch1();
        }

        public static void Info(string msg)
        {
            Log.Message(Prefix + msg);
        }

        public static void InfoReload(string msg)
        {
            Log.Message(ReloadPrefix + msg);
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static string F(float v)
        {
            return v.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }
}
