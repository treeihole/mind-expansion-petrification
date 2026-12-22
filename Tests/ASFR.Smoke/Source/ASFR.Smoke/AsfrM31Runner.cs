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
    /// <summary>
    /// M3.1 acceptance suite:
    /// A. Two general catalyst recipes at benches, exact material matching and old-bill support.
    /// B. No procedural pedestal on materialized statues (ground/carry/stand/off-stand/reload).
    /// C. Real old-style displayed-pawn migration with an intact Spouse relation, followed by
    ///    a no-companion/no-man-in-black persistence check and unseal after a newcomer arrives.
    /// </summary>
    public static class AsfrM31Runner
    {
        public const string Prefix = "[ASFR-M31] ";
        public const string ReloadPrefix = "[ASFR-M31Reload] ";
        public const string SaveName = "ME_ASFR_M31";
        public const string MarkerFileName = "ME_ASFR_M31.marker";

        private const float TimeoutSeconds = 600f;
        private const int CraftTimeoutTicks = 15000;
        private const int PedestalWaitTimeoutTicks = 2000;
        private const int NoCompanionWaitTicks = 150;
        private const int UnsealTimeoutTicks = 18000;

        public static bool Active;

        private enum Phase
        {
            Setup,
            VerifyRecipes,
            VerifyCounterAndNegatives,
            Crafting,
            StartPedestal,
            WaitPedestal,
            Done
        }

        private sealed class CraftTask
        {
            public string Label;
            public string RecipeDefName;
            public string MaterialDefName;
            public int MaterialCount;
            public int ResinCount;
            public int NeutroamineCount;
            public string ProductDefName;
            public int ProductCount;
            public bool Refined;
            public bool SplitStacks;
            public bool Legacy;
        }

        private static bool finished;
        private static int passCount;
        private static int failCount;
        private static float startReal;
        private static Phase phase;
        private static Map map;
        private static IntVec3 workOrigin;
        private static Building_WorkTable craftingSpot;
        private static Building_WorkTable drugLab;
        private static Building_AsfrDisplayStand goldStand;
        private static Building_AsfrDisplayStand legacyStand;
        private static Zone_Stockpile counterStockpile;
        private static Pawn workerPawn;
        private static readonly List<CraftTask> CraftTasks = new List<CraftTask>();
        private static int craftIndex;
        private static bool craftWaiting;
        private static int craftStartTick;
        private static int craftRetryCount;
        private static string lastEvaluationError = string.Empty;

        private static Pawn marbleStatuePawn;
        private static Pawn goldStatuePawn;
        private static Pawn jadeStatuePawn;
        private static Thing_AsfrLivingStatue marbleStatue;
        private static Thing_AsfrLivingStatue goldStatue;
        private static Thing_AsfrLivingStatue jadeStatue;
        private static Pawn legacyPawn;
        private static Pawn legacyKinPawn;
        private static int pedestalStartTick;
        private static bool preMaterializationPedestalBaseline;

        public static string SavePath { get { return GenFilePaths.FilePathForSavedGame(SaveName); } }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                return SmokeRunner.Enabled
                    && SmokeRunner.M31ReloadEnabled
                    && SmokeRunner.IsSandboxSavePathForVisual()
                    && File.Exists(SavePath)
                    && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName));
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
            passCount = 0;
            failCount = 0;
            startReal = Time.realtimeSinceStartup;
            craftIndex = 0;
            craftWaiting = false;
            CraftTasks.Clear();
            phase = Phase.Setup;
            Info("begin M3.1 catalyst menus/crafting + pedestal + migration/no-companion verification");
        }

        public static void Tick()
        {
            if (!Active || finished)
            {
                return;
            }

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
                    case Phase.Setup:
                        StepSetup();
                        break;
                    case Phase.VerifyRecipes:
                        StepVerifyRecipes();
                        break;
                    case Phase.VerifyCounterAndNegatives:
                        StepVerifyCounterAndNegatives();
                        break;
                    case Phase.Crafting:
                        StepCrafting();
                        break;
                    case Phase.StartPedestal:
                        StepStartPedestal();
                        break;
                    case Phase.WaitPedestal:
                        StepWaitPedestal();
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
            if (Active && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        // ==================== LIVE SETUP ====================

        private static void StepSetup()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null || map.mapPawns == null || map.listerThings == null)
            {
                return;
            }

            if (!CellFinder.TryFindRandomCellNear(
                map.Center,
                map,
                35,
                c => IsClearArea(c, map),
                out workOrigin))
            {
                workOrigin = map.Center;
            }

            // Clean only our test item families so every count is deterministic.
            ClearAllOfDefs(AllCraftItemDefNames());

            IntVec3 spotCell = workOrigin + new IntVec3(0, 0, 3);
            IntVec3 labCell = workOrigin + new IntVec3(4, 0, 3);
            IntVec3 goldStandCell = workOrigin + new IntVec3(8, 0, 3);
            IntVec3 legacyStandCell = workOrigin + new IntVec3(11, 0, 3);
            ClearItemsForBuilding(spotCell);
            ClearItemsForBuilding(labCell);
            ClearItemsForBuilding(goldStandCell);
            ClearItemsForBuilding(legacyStandCell);

            craftingSpot = GenSpawn.Spawn(
                ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("CraftingSpot")),
                spotCell,
                map) as Building_WorkTable;
            if (craftingSpot != null)
            {
                craftingSpot.SetFaction(Faction.OfPlayer);
            }

            drugLab = GenSpawn.Spawn(
                ThingMaker.MakeThing(
                    DefDatabase<ThingDef>.GetNamed("DrugLab"),
                    ThingDefOf.Steel),
                labCell,
                map) as Building_WorkTable;
            if (drugLab != null)
            {
                drugLab.SetFaction(Faction.OfPlayer);
                CompPowerTrader power = drugLab.GetComp<CompPowerTrader>();
                if (power != null)
                {
                    power.PowerOn = true;
                }
            }

            ThingDef standDef = DefDatabase<ThingDef>.GetNamed(
                AsfrSolidificationRules.DisplayStandDefName);
            goldStand = GenSpawn.Spawn(
                ThingMaker.MakeThing(standDef, DefDatabase<ThingDef>.GetNamed("BlocksMarble")),
                goldStandCell,
                map,
                Rot4.South) as Building_AsfrDisplayStand;
            legacyStand = GenSpawn.Spawn(
                ThingMaker.MakeThing(standDef, DefDatabase<ThingDef>.GetNamed("BlocksMarble")),
                legacyStandCell,
                map,
                Rot4.South) as Building_AsfrDisplayStand;
            if (goldStand != null)
            {
                goldStand.SetFaction(Faction.OfPlayer);
            }

            if (legacyStand != null)
            {
                legacyStand.SetFaction(Faction.OfPlayer);
            }

            // A real stockpile is required for RimWorld's ResourceCounter fast path;
            // loose floor items are intentionally not "stockpiled inventory" counted
            // by vanilla's RecipeWorkerCounter / do-until-have logic.
            counterStockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
            map.zoneManager.RegisterZone(counterStockpile);
            for (int dz = 0; dz <= 1; dz++)
            {
                for (int dx = 0; dx <= 4; dx++)
                {
                    counterStockpile.AddCell(workOrigin + new IntVec3(dx, 0, dz));
                }
            }

            List<Pawn> existing = map.mapPawns.FreeColonistsSpawned
                .Where(IsHealthyAdult)
                .ToList();
            workerPawn = existing.FirstOrDefault();
            if (workerPawn == null)
            {
                workerPawn = SpawnAdultNear(workOrigin + new IntVec3(1, 0, 1));
            }

            if (workerPawn == null)
            {
                Fail("could not create a worker colonist for M3.1 suite");
                Finish();
                return;
            }

            PrepareWorker(workOrigin + new IntVec3(1, 0, 2));
            DisableWorkForOtherColonists(workerPawn);
            StopAllColonistJobs();

            Check("setup: CraftingSpot + DrugLab + two display stands spawned",
                craftingSpot != null && drugLab != null && goldStand != null && legacyStand != null);
            phase = Phase.VerifyRecipes;
        }

        // ==================== RECIPE CONTRACT AND DIRECT HOOK CHECK ====================

        private static void StepVerifyRecipes()
        {
            RecipeDef crude = DefDatabase<RecipeDef>.GetNamedSilentFail(
                AsfrSolidificationRules.CatalystGeneralRecipeDefName);
            RecipeDef refined = DefDatabase<RecipeDef>.GetNamedSilentFail(
                AsfrSolidificationRules.CatalystRefinedGeneralRecipeDefName);
            Check("two general catalyst recipe Defs exist", crude != null && refined != null);
            if (crude == null || refined == null)
            {
                Finish();
                return;
            }

            List<RecipeDef> drugLabCatalysts = CatalystRecipesOn(
                DefDatabase<ThingDef>.GetNamed("DrugLab"));
            List<RecipeDef> craftingSpotCatalysts = CatalystRecipesOn(
                DefDatabase<ThingDef>.GetNamed("CraftingSpot"));
            Check("DrugLab lists exactly 2 catalyst main entries: General crude + General refined",
                drugLabCatalysts.Count == 2
                && drugLabCatalysts.Contains(crude)
                && drugLabCatalysts.Contains(refined));
            Check("CraftingSpot lists exactly 1 catalyst main entry: General crude",
                craftingSpotCatalysts.Count == 1 && craftingSpotCatalysts[0] == crude);

            List<RecipeDef> legacy = DefDatabase<RecipeDef>.AllDefsListForReading
                .Where(x => x != null
                    && x.defName != null
                    && x.defName.StartsWith("MEASFR_CatalystVial", StringComparison.Ordinal)
                    && !AsfrCatalystRecipeRules.IsGeneralCatalystRecipe(x))
                .ToList();
            Check("all 20 legacy per-material catalyst recipes retained",
                legacy.Count == 20);
            Check("all 20 legacy recipes have empty recipeUsers and never appear on any bench",
                legacy.All(x => x.recipeUsers.NullOrEmpty())
                && legacy.All(x => !DrugLabListsRecipe(x) && !CraftingSpotListsRecipe(x)));
            Check("legacy Marble crude/refined DefNames still resolve to their original products",
                LegacyProductIs("MEASFR_CatalystVialRecipe", "MEASFR_CatalystVial", 1)
                && LegacyProductIs("MEASFR_CatalystVialRefinedRecipe", "MEASFR_CatalystVial", 3));

            Check("general crude recipe: allowMixingIngredients=false, ExactCount getter, our counter class",
                !crude.allowMixingIngredients
                && crude.IngredientValueGetter is IngredientValueGetter_ExactCount
                && crude.workerCounterClass == typeof(RecipeWorkerCounter_AsfrCatalyst)
                && crude.WorkerCounter is RecipeWorkerCounter_AsfrCatalyst);
            Check("general refined recipe: allowMixingIngredients=false, ExactCount getter, our counter class",
                !refined.allowMixingIngredients
                && refined.IngredientValueGetter is IngredientValueGetter_ExactCount
                && refined.workerCounterClass == typeof(RecipeWorkerCounter_AsfrCatalyst)
                && refined.WorkerCounter is RecipeWorkerCounter_AsfrCatalyst);
            Check("general recipes keep inherited work settings and users",
                crude.workAmount == 2200f
                && refined.workAmount == 3600f
                && RecipeUsersContain(crude, "CraftingSpot")
                && RecipeUsersContain(crude, "DrugLab")
                && RecipeUsersContain(refined, "DrugLab")
                && !RecipeUsersContain(refined, "CraftingSpot"));
            Check("general crude input contract: 4 resin + 10 from exactly the 10 allowed vanilla materials",
                CheckGeneralIngredients(crude, 4f, 10f, false));
            Check("general refined input contract: 6 resin + 3 neutroamine + 30 from exactly the 10 allowed vanilla materials",
                CheckGeneralIngredients(refined, 6f, 30f, true));
            Check("general crude/research prerequisites: none / DrugProduction",
                crude.researchPrerequisite == null
                && refined.researchPrerequisite != null
                && refined.researchPrerequisite.defName == "DrugProduction");
            Check("both general recipes keep Marble placeholder products (1 / 3)",
                ProductCountMatches(crude, "MEASFR_CatalystVial", 1)
                && ProductCountMatches(refined, "MEASFR_CatalystVial", 3));

            Check("both fixedIngredientFilter and defaultIngredientFilter permit exactly the intended material slots",
                FilterContractMatches(crude.fixedIngredientFilter, 11)
                && FilterContractMatches(crude.defaultIngredientFilter, 11)
                && FilterContractMatches(refined.fixedIngredientFilter, 12)
                && FilterContractMatches(refined.defaultIngredientFilter, 12));

            ResearchProjectDef drugProduction = DefDatabase<ResearchProjectDef>.GetNamed("DrugProduction");
            EnsureProjectCanBeTestedUnfinished(drugProduction);
            Info("research availability probe (before): drugFinished=" + drugProduction.IsFinished
                + " refinedAvailableNow=" + refined.AvailableNow
                + " refinedAvailableOnDrugLab=" + refined.AvailableOnNow(drugLab, null)
                + " prereq=" + (refined.researchPrerequisite != null ? refined.researchPrerequisite.defName : "(none)"));
            Check("without DrugProduction the refined General recipe is unavailable",
                !drugProduction.IsFinished
                && !refined.AvailableNow);
            Find.ResearchManager.FinishProject(drugProduction, false, null, false);
            Info("research availability probe (after): drugFinished=" + drugProduction.IsFinished
                + " refinedAvailableNow=" + refined.AvailableNow);
            Check("after DrugProduction the refined General recipe is available",
                drugProduction.IsFinished
                && refined.AvailableNow);

            VerifyDirectMappingForAllTenMaterials(crude, refined);
            phase = Phase.VerifyCounterAndNegatives;
        }

        private static void VerifyDirectMappingForAllTenMaterials(RecipeDef crude, RecipeDef refined)
        {
            ThingDef resin = DefDatabase<ThingDef>.GetNamed("MEASFR_PetrifyingResin");
            ThingDef neutro = DefDatabase<ThingDef>.GetNamed("Neutroamine");
            int mapped = 0;
            string failures = string.Empty;
            for (int i = 0; i < AsfrCatalystRecipeRules.VanillaIngredientDefNames.Length; i++)
            {
                string materialDefName = AsfrSolidificationRules.MaterialDefNames[i];
                string vialDefName = AsfrSolidificationRules.GetCatalystVialDefName(materialDefName);
                ThingDef materialDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                    AsfrCatalystRecipeRules.VanillaIngredientDefNames[i]);
                if (materialDef == null)
                {
                    failures += "missing " + materialDefName + "; ";
                    continue;
                }

                Thing material = ThingMaker.MakeThing(materialDef);
                material.stackCount = 10;
                Thing resinCrude = ThingMaker.MakeThing(resin);
                resinCrude.stackCount = 4;
                List<Thing> crudeIngredients = new List<Thing> { resinCrude, material };
                Thing wrongDominant = ThingMaker.MakeThing(
                    DefDatabase<ThingDef>.GetNamed(
                        materialDef.defName == "Gold" ? "BlocksMarble" : "Gold"));

                List<Thing> crudeProducts;
                List<Thing> refinedProducts;
                try
                {
                    crudeProducts = GenRecipe.MakeRecipeProducts(
                        crude,
                        workerPawn,
                        crudeIngredients,
                        wrongDominant,
                        craftingSpot,
                        null,
                        null,
                        null).ToList();
                    Thing refinedMaterial = ThingMaker.MakeThing(materialDef);
                    refinedMaterial.stackCount = 30;
                    Thing refinedResin = ThingMaker.MakeThing(resin);
                    refinedResin.stackCount = 6;
                    Thing refinedNeutro = ThingMaker.MakeThing(neutro);
                    refinedNeutro.stackCount = 3;
                    refinedProducts = GenRecipe.MakeRecipeProducts(
                        refined,
                        workerPawn,
                        new List<Thing> { refinedResin, refinedNeutro, refinedMaterial },
                        wrongDominant,
                        drugLab,
                        null,
                        null,
                        null).ToList();
                }
                catch (Exception ex)
                {
                    failures += materialDefName + " threw " + ex.GetType().Name + "; ";
                    continue;
                }

                bool crudeOk = crudeProducts.Count == 1
                    && crudeProducts[0].def.defName == vialDefName
                    && crudeProducts[0].stackCount == 1;
                bool refinedOk = refinedProducts.Count == 1
                    && refinedProducts[0].def.defName == vialDefName
                    && refinedProducts[0].stackCount == 3;
                if (crudeOk && refinedOk)
                {
                    mapped++;
                }
                else
                {
                    failures += materialDefName
                        + "(crude=" + (crudeProducts.Count > 0 ? crudeProducts[0].def.defName + "x" + crudeProducts[0].stackCount : "none")
                        + ",refined=" + (refinedProducts.Count > 0 ? refinedProducts[0].def.defName + "x" + refinedProducts[0].stackCount : "none")
                        + "); ";
                }
            }

            Check("direct GenRecipe output maps all 10 materials for crude x1 and refined x3 even with a wrong dominantIngredient: " + failures.Trim(),
                mapped == 10);

            // Malformed ingredient lists must never throw and must leave vanilla's
            // placeholder product as the safe fallback.
            bool missingSafe = false;
            bool mixedSafe = false;
            try
            {
                Thing resinOnly = ThingMaker.MakeThing(resin);
                List<Thing> missingProducts = GenRecipe.MakeRecipeProducts(
                    crude,
                    workerPawn,
                    new List<Thing> { resinOnly },
                    null,
                    craftingSpot,
                    null,
                    null,
                    null).ToList();
                missingSafe = missingProducts.Count == 1
                    && missingProducts[0].def.defName == "MEASFR_CatalystVial";

                List<Thing> mixedProducts = GenRecipe.MakeRecipeProducts(
                    crude,
                    workerPawn,
                    new List<Thing>
                    {
                        ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Gold")),
                        ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("BlocksMarble"))
                    },
                    null,
                    craftingSpot,
                    null,
                    null,
                    null).ToList();
                mixedSafe = mixedProducts.Count == 1
                    && mixedProducts[0].def.defName == "MEASFR_CatalystVial";
            }
            catch (Exception ex)
            {
                Info("fallback probe threw " + ex.GetType().Name + ": " + ex.Message);
            }

            Check("missing material safely falls back without exception (placeholder Marble vial)",
                missingSafe);
            Check("ambiguous mixed material safely falls back without exception (placeholder Marble vial)",
                mixedSafe);
        }

        // ==================== COUNTER AND NEGATIVE JOBS ====================

        private static void StepVerifyCounterAndNegatives()
        {
            RecipeDef crude = DefDatabase<RecipeDef>.GetNamed(
                AsfrSolidificationRules.CatalystGeneralRecipeDefName);
            RecipeDef refined = DefDatabase<RecipeDef>.GetNamed(
                AsfrSolidificationRules.CatalystRefinedGeneralRecipeDefName);
            StopAllColonistJobs();
            ClearAllOfDefs(AllCraftItemDefNames());
            SpawnStack("MEASFR_CatalystVial", 2, workOrigin + new IntVec3(0, 0, 0));
            SpawnStack("MEASFR_CatalystVial_Gold", 3, workOrigin + new IntVec3(1, 0, 0));
            SpawnStack("MEASFR_CatalystVial_Silver", 4, workOrigin + new IntVec3(2, 0, 0));
            map.resourceCounter.UpdateResourceCounts();

            craftingSpot.BillStack.Clear();
            Bill_Production counterBill = MakeBill(crude, craftingSpot, 5);
            counterBill.repeatMode = BillRepeatModeDefOf.TargetCount;
            counterBill.targetCount = 5;
            RecipeWorkerCounter counter = counterBill.recipe.WorkerCounter as RecipeWorkerCounter_AsfrCatalyst;
            Check("general recipe bill resolves to RecipeWorkerCounter_AsfrCatalyst",
                counter != null && counter.CanCountProducts(counterBill));
            int countAllAllowed = counter != null ? counter.CountProducts(counterBill) : -1;
            Info("counter probe (default): countProducts=" + countAllAllowed
                + " marbleVials=" + CountAll("MEASFR_CatalystVial")
                + " goldVials=" + CountAll("MEASFR_CatalystVial_Gold")
                + " silverVials=" + CountAll("MEASFR_CatalystVial_Silver")
                + " resourceCounterMarble=" + map.resourceCounter.GetCount(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial"))
                + " countAsResource=" + DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial").CountAsResource
                + " filterGold=" + counterBill.ingredientFilter.Allows(DefDatabase<ThingDef>.GetNamed("Gold"))
                + " filterSilver=" + counterBill.ingredientFilter.Allows(DefDatabase<ThingDef>.GetNamed("Silver")));
            Check("counter with default filter counts all allowed-material vials (2 Marble + 3 Gold + 4 Silver = 9; actual="
                + countAllAllowed + ")",
                counter != null && countAllAllowed == 9);

            ThingDef goldDef = DefDatabase<ThingDef>.GetNamed("Gold");
            ThingDef silverDef = DefDatabase<ThingDef>.GetNamed("Silver");
            counterBill.ingredientFilter.SetAllow(goldDef, false);
            counterBill.ingredientFilter.SetAllow(silverDef, false);
            int countMarbleOnly = counter != null ? counter.CountProducts(counterBill) : -1;
            Info("counter probe (filtered): countProducts=" + countMarbleOnly
                + " filterGold=" + counterBill.ingredientFilter.Allows(goldDef)
                + " filterSilver=" + counterBill.ingredientFilter.Allows(silverDef));
            Check("counter follows current ingredientFilter (disallowing Gold+Silver leaves only 2 Marble vials; actual="
                + countMarbleOnly + ")",
                counter != null && countMarbleOnly == 2);
            craftingSpot.BillStack.Clear();
            ClearAllOfDefs(AllCraftItemDefNames());
            map.resourceCounter.UpdateResourceCounts();

            // Negative 1: generic crude requires exact 10 of one material.
            SpawnStack("MEASFR_PetrifyingResin", 4, craftingSpot.Position + IntVec3.South);
            SpawnStack("Gold", 9, craftingSpot.Position + IntVec3.East);
            MakeBill(crude, craftingSpot, 1);
            PrepareWorker(craftingSpot.InteractionCell);
            Job nineGold = FindBillGiver(craftingSpot.def).JobOnThing(workerPawn, craftingSpot, true);
            Check("general crude rejects 9 Gold + 4 Resin (exact 10 required)", nineGold == null);
            craftingSpot.BillStack.Clear();

            // Negative 2: 5 Gold + 5 Marble cannot be mixed even though both are allowed.
            ClearAllOfDefs("Gold", "BlocksMarble", "MEASFR_PetrifyingResin");
            SpawnStack("MEASFR_PetrifyingResin", 4, craftingSpot.Position + IntVec3.South);
            SpawnStack("Gold", 5, craftingSpot.Position + IntVec3.East);
            SpawnStack("BlocksMarble", 5, craftingSpot.Position + IntVec3.North);
            MakeBill(crude, craftingSpot, 1);
            PrepareWorker(craftingSpot.InteractionCell);
            Job mixedCrude = FindBillGiver(craftingSpot.def).JobOnThing(workerPawn, craftingSpot, true);
            Check("general crude rejects mixed 5 Gold + 5 Marble (allowMixingIngredients=false, no cross-material batch)",
                mixedCrude == null);
            craftingSpot.BillStack.Clear();

            // Negative 3: refined batch also rejects mixed 15 Gold + 15 Marble and stays exact-30.
            ClearAllOfDefs(AllCraftItemDefNames());
            SpawnStack("MEASFR_PetrifyingResin", 6, drugLab.Position + IntVec3.South);
            SpawnStack("Neutroamine", 3, drugLab.Position + IntVec3.West);
            SpawnStack("Gold", 15, drugLab.Position + IntVec3.East);
            SpawnStack("BlocksMarble", 15, drugLab.Position + IntVec3.North);
            MakeBill(refined, drugLab, 1);
            PrepareWorker(drugLab.InteractionCell);
            Job mixedRefined = FindBillGiver(drugLab.def).JobOnThing(workerPawn, drugLab, true);
            Check("general refined rejects mixed 15 Gold + 15 Marble (no cross-material batch)",
                mixedRefined == null);
            drugLab.BillStack.Clear();
            ClearAllOfDefs(AllCraftItemDefNames());

            BuildCraftTasks();
            phase = Phase.Crafting;
        }

        private static void BuildCraftTasks()
        {
            CraftTasks.Clear();
            CraftTasks.Add(new CraftTask
            {
                Label = "General crude Gold (split 5+5)",
                RecipeDefName = AsfrSolidificationRules.CatalystGeneralRecipeDefName,
                MaterialDefName = "Gold",
                MaterialCount = 10,
                ResinCount = 4,
                ProductDefName = "MEASFR_CatalystVial_Gold",
                ProductCount = 1,
                SplitStacks = true
            });
            CraftTasks.Add(new CraftTask
            {
                Label = "General crude Marble",
                RecipeDefName = AsfrSolidificationRules.CatalystGeneralRecipeDefName,
                MaterialDefName = "BlocksMarble",
                MaterialCount = 10,
                ResinCount = 4,
                ProductDefName = "MEASFR_CatalystVial",
                ProductCount = 1
            });
            CraftTasks.Add(new CraftTask
            {
                Label = "General crude Silver",
                RecipeDefName = AsfrSolidificationRules.CatalystGeneralRecipeDefName,
                MaterialDefName = "Silver",
                MaterialCount = 10,
                ResinCount = 4,
                ProductDefName = "MEASFR_CatalystVial_Silver",
                ProductCount = 1
            });
            CraftTasks.Add(new CraftTask
            {
                Label = "General crude Granite",
                RecipeDefName = AsfrSolidificationRules.CatalystGeneralRecipeDefName,
                MaterialDefName = "BlocksGranite",
                MaterialCount = 10,
                ResinCount = 4,
                ProductDefName = "MEASFR_CatalystVial_Granite",
                ProductCount = 1
            });
            CraftTasks.Add(new CraftTask
            {
                Label = "Legacy old-save Marble bill still runs despite empty recipeUsers",
                RecipeDefName = AsfrSolidificationRules.CatalystRecipeDefName,
                MaterialDefName = "BlocksMarble",
                MaterialCount = 10,
                ResinCount = 4,
                ProductDefName = "MEASFR_CatalystVial",
                ProductCount = 1,
                Legacy = true
            });
            CraftTasks.Add(new CraftTask
            {
                Label = "General refined Gold x3 (split 15+15, exact 30; post-DrugProduction)",
                RecipeDefName = AsfrSolidificationRules.CatalystRefinedGeneralRecipeDefName,
                MaterialDefName = "Gold",
                MaterialCount = 30,
                ResinCount = 6,
                NeutroamineCount = 3,
                ProductDefName = "MEASFR_CatalystVial_Gold",
                ProductCount = 3,
                Refined = true,
                SplitStacks = true
            });
            CraftTasks.Add(new CraftTask
            {
                Label = "General refined Marble x3",
                RecipeDefName = AsfrSolidificationRules.CatalystRefinedGeneralRecipeDefName,
                MaterialDefName = "BlocksMarble",
                MaterialCount = 30,
                ResinCount = 6,
                NeutroamineCount = 3,
                ProductDefName = "MEASFR_CatalystVial",
                ProductCount = 3,
                Refined = true
            });
            CraftTasks.Add(new CraftTask
            {
                Label = "General refined Silver x3",
                RecipeDefName = AsfrSolidificationRules.CatalystRefinedGeneralRecipeDefName,
                MaterialDefName = "Silver",
                MaterialCount = 30,
                ResinCount = 6,
                NeutroamineCount = 3,
                ProductDefName = "MEASFR_CatalystVial_Silver",
                ProductCount = 3,
                Refined = true
            });
            CraftTasks.Add(new CraftTask
            {
                Label = "General refined Granite x3",
                RecipeDefName = AsfrSolidificationRules.CatalystRefinedGeneralRecipeDefName,
                MaterialDefName = "BlocksGranite",
                MaterialCount = 30,
                ResinCount = 6,
                NeutroamineCount = 3,
                ProductDefName = "MEASFR_CatalystVial_Granite",
                ProductCount = 3,
                Refined = true
            });
            craftIndex = 0;
            craftWaiting = false;
        }

        // ==================== REAL CRAFTING LOOP ====================

        private static void StepCrafting()
        {
            if (craftIndex >= CraftTasks.Count)
            {
                craftWaiting = false;
                phase = Phase.StartPedestal;
                return;
            }

            CraftTask task = CraftTasks[craftIndex];
            if (!craftWaiting)
            {
                StartCraft(task);
                return;
            }

            int expected = task.ProductCount;
            int produced = CountAll(task.ProductDefName);
            int totalVials = TotalCatalystVialCount();
            if (totalVials >= expected)
            {
                if (produced < expected)
                {
                    Fail("wrong catalyst Def produced for " + task.Label
                        + ": expected=" + task.ProductDefName + " count=" + expected
                        + " produced=" + produced + " totalVials=" + totalVials);
                    Finish();
                    return;
                }

                int materialLeft = CountAll(task.MaterialDefName);
                int resinLeft = CountAll("MEASFR_PetrifyingResin");
                int neutroLeft = task.Refined ? CountAll("Neutroamine") : 0;
                Check(task.Label + ": produced " + expected + " x " + task.ProductDefName
                    + " and consumed exact " + task.MaterialCount + " " + task.MaterialDefName
                    + " + " + task.ResinCount + " Resin"
                    + (task.Refined ? " + " + task.NeutroamineCount + " Neutroamine" : string.Empty),
                    produced == expected
                    && totalVials == expected
                    && materialLeft == 0
                    && resinLeft == 0
                    && (!task.Refined || neutroLeft == 0));
                Info("craft PASS " + task.Label
                    + " product=" + task.ProductDefName + "x" + produced
                    + " materialLeft=" + materialLeft
                    + " resinLeft=" + resinLeft
                    + " neutroLeft=" + neutroLeft);
                craftWaiting = false;
                craftIndex++;
                if (craftIndex >= CraftTasks.Count)
                {
                    phase = Phase.StartPedestal;
                }

                return;
            }

            if (workerPawn != null
                && workerPawn.CurJobDef != JobDefOf.DoBill
                && Now() - craftStartTick > 180
                && craftRetryCount < 2)
            {
                craftRetryCount++;
                Building_WorkTable bench = task.Refined ? drugLab : craftingSpot;
                PrepareWorker(bench.InteractionCell);
                Job retry = FindBillGiver(bench.def).JobOnThing(workerPawn, bench, true);
                if (retry != null)
                {
                    workerPawn.jobs.TryTakeOrderedJob(retry, JobTag.Misc);
                    craftStartTick = Now();
                    Info("retried " + task.Label + " job (attempt " + (craftRetryCount + 1) + ")");
                    return;
                }
            }

            if (Now() - craftStartTick > CraftTimeoutTicks)
            {
                Fail("craft timed out: " + task.Label
                    + " produced=" + produced + " totalVials=" + totalVials
                    + " materialLeft=" + CountAll(task.MaterialDefName)
                    + " resinLeft=" + CountAll("MEASFR_PetrifyingResin")
                    + " workerJob=" + (workerPawn != null && workerPawn.CurJobDef != null ? workerPawn.CurJobDef.defName : "(none)"));
                Finish();
            }
        }

        private static void StartCraft(CraftTask task)
        {
            Building_WorkTable bench = task.Refined ? drugLab : craftingSpot;
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamed(task.RecipeDefName);
            StopAllColonistJobs();
            ClearAllOfDefs(AllCraftItemDefNames());
            map.resourceCounter.UpdateResourceCounts();
            craftRetryCount = 0;

            IntVec3 origin = bench.Position;
            SpawnStack("MEASFR_PetrifyingResin", task.ResinCount, origin + IntVec3.South);
            if (task.Refined)
            {
                SpawnStack("Neutroamine", task.NeutroamineCount, origin + IntVec3.West);
            }

            if (task.SplitStacks)
            {
                SpawnStack(task.MaterialDefName, task.MaterialCount / 2, origin + IntVec3.East);
                SpawnStack(
                    task.MaterialDefName,
                    task.MaterialCount - (task.MaterialCount / 2),
                    origin + IntVec3.North);
            }
            else
            {
                SpawnStack(task.MaterialDefName, task.MaterialCount, origin + IntVec3.East);
            }

            bench.BillStack.Clear();
            MakeBill(recipe, bench, 1);
            PrepareWorker(bench.InteractionCell);
            Job job = FindBillGiver(bench.def).JobOnThing(workerPawn, bench, true);
            if (job == null)
            {
                Fail("could not create real WorkGiver_DoBill job for " + task.Label);
                Finish();
                return;
            }

            workerPawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            craftStartTick = Now();
            craftWaiting = true;
            Info("start craft " + task.Label + " recipe=" + task.RecipeDefName
                + " mats=" + task.MaterialCount + "x" + task.MaterialDefName);
        }

        // ==================== PEDESTAL, LEGACY STAND MIGRATION AND SAVE ====================

        private static void StepStartPedestal()
        {
            StopAllColonistJobs();
            ClearAllOfDefs(AllCraftItemDefNames());
            map.resourceCounter.UpdateResourceCounts();

            marbleStatuePawn = SpawnAdultNear(workOrigin + new IntVec3(2, 0, 6));
            goldStatuePawn = SpawnAdultNear(workOrigin + new IntVec3(5, 0, 6));
            jadeStatuePawn = SpawnAdultNear(workOrigin + new IntVec3(8, 0, 6));
            if (marbleStatuePawn == null || goldStatuePawn == null || jadeStatuePawn == null)
            {
                Fail("could not spawn materialized-statue test subjects");
                Finish();
                return;
            }

            AsfrApi.Apply(marbleStatuePawn, "MEASFR_Marble", 1.00f,
                AsfrSolidificationRules.SourceDebugKey, true);
            preMaterializationPedestalBaseline = EvaluatePedestalCanDraw(
                marbleStatuePawn,
                out string baselineDiag);
            Check("control: fully sealed pawn BEFORE materialization still reports procedural pedestal drawable ("
                + baselineDiag + ")",
                string.IsNullOrEmpty(lastEvaluationError) && preMaterializationPedestalBaseline);

            AsfrApi.Apply(goldStatuePawn, "MEASFR_Gold", 1.00f,
                AsfrSolidificationRules.SourceDebugKey, true);
            AsfrApi.Apply(jadeStatuePawn, "MEASFR_Jade", 1.00f,
                AsfrSolidificationRules.SourceDebugKey, true);
            pedestalStartTick = Now();
            phase = Phase.WaitPedestal;
        }

        private static void StepWaitPedestal()
        {
            if (Now() - pedestalStartTick < 6)
            {
                return;
            }

            bool marbleOk = Thing_AsfrLivingStatue.TryGetStatueForPawn(marbleStatuePawn, out marbleStatue)
                && marbleStatue != null && marbleStatue.Spawned;
            bool goldOk = Thing_AsfrLivingStatue.TryGetStatueForPawn(goldStatuePawn, out goldStatue)
                && goldStatue != null && goldStatue.Spawned;
            bool jadeOk = Thing_AsfrLivingStatue.TryGetStatueForPawn(jadeStatuePawn, out jadeStatue)
                && jadeStatue != null && jadeStatue.Spawned;
            if (!marbleOk || !goldOk || !jadeOk)
            {
                if (Now() - pedestalStartTick > PedestalWaitTimeoutTicks)
                {
                    Fail("materialization of Marble/Gold/Jade test pawns timed out");
                    Finish();
                }

                return;
            }

            VerifyPedestalAndSave();
        }

        private static void VerifyPedestalAndSave()
        {
            Check("materialized Marble/Gold/Jade statues preserve exact inner IDs and noble materials",
                marbleStatue.InnerPawn == marbleStatuePawn && marbleStatue.MaterialDefName == "MEASFR_Marble"
                && goldStatue.InnerPawn == goldStatuePawn && goldStatue.MaterialDefName == "MEASFR_Gold"
                && jadeStatue.InnerPawn == jadeStatuePawn && jadeStatue.MaterialDefName == "MEASFR_Jade"
                && !marbleStatuePawn.Dead && !goldStatuePawn.Dead && !jadeStatuePawn.Dead);

            // 1. Ground: no pawn pedestal node for old/new materials.
            CheckPedestalHidden("ground Marble statue has no procedural pedestal",
                marbleStatuePawn, marbleStatue);
            CheckPedestalHidden("ground Jade (new material) statue has no procedural pedestal",
                jadeStatuePawn, jadeStatue);

            // 2. Ground Gold before mounting.
            CheckPedestalHidden("ground Gold statue has no procedural pedestal",
                goldStatuePawn, goldStatue);

            // 3. On display stand: pawn pedestal still hidden; building's own pedestal intact.
            goldStatue.Position = goldStand.Position;
            goldStand.BindDisplayedStatue(goldStatue, "M31");
            Check("Gold statue bound/accepted by its display stand",
                goldStand.HasDisplayedStatue
                && goldStand.DisplayedStatue == goldStatue
                && goldStatue.Spawned
                && Thing_AsfrLivingStatue.IsPawnOnDisplayStand(goldStatuePawn));
            CheckPedestalHidden("on-stand Gold statue has no procedural pawn pedestal",
                goldStatuePawn, goldStatue);
            Check("Building_AsfrDisplayStand keeps its own building graphic pedestal",
                goldStand.Spawned
                && goldStand.def.graphicData != null
                && goldStand.Graphic != null
                && goldStand.def.defName == AsfrSolidificationRules.DisplayStandDefName);

            // 4. Off display stand: still materialized, still no pawn pedestal.
            goldStand.ReleaseDisplayedStatue();
            Check("after releasing from stand Gold statue remains materialized and has no pawn pedestal",
                !goldStand.HasDisplayedStatue
                && goldStatue.Spawned
                && goldStatue.InnerPawn == goldStatuePawn
                && !Thing_AsfrLivingStatue.IsPawnOnDisplayStand(goldStatuePawn));
            CheckPedestalHidden("off-stand Gold statue has no procedural pedestal",
                goldStatuePawn, goldStatue);

            // 5. Carry: the statue is held by an awake carrier; its inner pawn must not draw its old pedestal.
            Pawn carrier = SpawnAdultNear(
                CellFinder.StandableCellNear(goldStatue.Position + IntVec3.South, map, 4f));
            int taken = carrier != null && carrier.carryTracker != null
                ? carrier.carryTracker.TryStartCarry(goldStatue, 1, false)
                : 0;
            bool started = taken == 1;
            Info("carrier probe: carrier=" + (carrier != null ? carrier.LabelShort : "(null)")
                + " dead=" + (carrier != null && carrier.Dead)
                + " downed=" + (carrier != null && carrier.Downed)
                + " started=" + started
                + " taken=" + taken
                + " parentHolder=" + (goldStatue.ParentHolder != null ? goldStatue.ParentHolder.GetType().Name : "(null)")
                + " carried=" + (carrier != null && carrier.carryTracker != null && carrier.carryTracker.CarriedThing != null
                    ? carrier.carryTracker.CarriedThing.def.defName : "(none)")
                + " statueSpawned=" + goldStatue.Spawned
                + " statuePos=" + goldStatue.Position
                + " carrierPos=" + (carrier != null ? carrier.Position.ToString() : "(none)"));
            Check("test carrier picked up the materialized Gold statue",
                started
                && goldStatue.ParentHolder is Pawn_CarryTracker
                && carrier.carryTracker.CarriedThing == goldStatue
                && goldStatue.InnerPawn == goldStatuePawn);
            CheckPedestalHidden("carried Gold statue has no procedural pedestal",
                goldStatuePawn, goldStatue);
            Thing dropped = null;
            bool droppedOk = carrier != null
                && carrier.carryTracker != null
                && carrier.carryTracker.TryDropCarriedThing(
                    goldStand.Position,
                    ThingPlaceMode.Near,
                    out dropped);
            Check("carrier dropped the Gold statue back onto the map",
                droppedOk && dropped != null && dropped.Spawned && dropped is Thing_AsfrLivingStatue);
            if (droppedOk && dropped is Thing_AsfrLivingStatue)
            {
                goldStatue = (Thing_AsfrLivingStatue)dropped;
            }

            CheckPedestalHidden("dropped Gold statue has no procedural pedestal",
                goldStatuePawn, goldStatue);

            // Rebind to stand for cold reload check.
            if (goldStatue.Spawned)
            {
                goldStatue.Position = goldStand.Position;
                goldStand.BindDisplayedStatue(goldStatue, "M31ReloadPrep");
            }
            Check("Gold statue re-bound to display stand before save/reload",
                goldStand.HasDisplayedStatue && goldStand.DisplayedStatue == goldStatue);

            // 6. Simulated old-style displayed pawn: fully sealed but never materialized yet,
            //    with a real Spouse relation and bound to its legacy stand. Saving now and
            //    cold-loading lets GameComponent_AsfrMigration perform the real migration.
            legacyPawn = SpawnAdultNear(workOrigin + new IntVec3(12, 0, 5));
            legacyKinPawn = SpawnAdultNear(workOrigin + new IntVec3(12, 0, 7));
            if (legacyPawn == null || legacyKinPawn == null)
            {
                Fail("could not spawn legacy stand migration fixture pawns");
                Finish();
                return;
            }

            legacyPawn.relations.AddDirectRelation(PawnRelationDefOf.Spouse, legacyKinPawn);
            Check("legacy stand fixture starts with intact Spouse relationship",
                legacyPawn.relations.DirectRelationExists(PawnRelationDefOf.Spouse, legacyKinPawn));

            FieldInfo suppressField = typeof(GameComponent_AsfrMigration).GetField(
                "SuppressMaterializationForPawnId",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (suppressField == null || suppressField.FieldType != typeof(int))
            {
                Fail("could not find materialization suppression field for legacy fixture");
                Finish();
                return;
            }

            suppressField.SetValue(null, legacyPawn.thingIDNumber);
            try
            {
                AsfrApi.Apply(
                    legacyPawn,
                    "MEASFR_Gold",
                    1.00f,
                    AsfrSolidificationRules.SourceDebugKey,
                    true);
                Thing_AsfrLivingStatue unexpectedStatue;
                Check("legacy stand fixture is fully sealed and intentionally pre-materialization",
                    AsfrApi.IsFullySealed(legacyPawn)
                    && !Thing_AsfrLivingStatue.TryGetStatueForPawn(legacyPawn, out unexpectedStatue));
                legacyPawn.Position = legacyStand.Position;
                legacyPawn.pather.StopDead();
                legacyStand.BindDisplayedPawn(legacyPawn);
                Check("legacy display stand holds the sealed pawn through its legacy displayedPawn link",
                    legacyStand.HasDisplayedSealedPawn
                    && legacyStand.DisplayedPawn == legacyPawn
                    && legacyPawn.Spawned
                    && legacyPawn.Position == legacyStand.Position
                    && legacyPawn.ParentHolder != null
                    && !(legacyPawn.ParentHolder is Thing_AsfrLivingStatue));
            }
            finally
            {
                suppressField.SetValue(null, -1);
            }

            StopAllColonistJobs();
            // Forbid test statues before saving so idle colonists do not haul them away
            // into Pawn_CarryTracker during the cold-reload settle window.
            if (marbleStatue != null && marbleStatue.Spawned) marbleStatue.SetForbidden(true, false);
            if (goldStatue != null && goldStatue.Spawned) goldStatue.SetForbidden(true, false);
            if (jadeStatue != null && jadeStatue.Spawned) jadeStatue.SetForbidden(true, false);
            string marker = marbleStatuePawn.thingIDNumber.ToString(CultureInfo.InvariantCulture)
                + "|" + goldStatuePawn.thingIDNumber.ToString(CultureInfo.InvariantCulture)
                + "|" + jadeStatuePawn.thingIDNumber.ToString(CultureInfo.InvariantCulture)
                + "|" + legacyPawn.thingIDNumber.ToString(CultureInfo.InvariantCulture)
                + "|" + legacyKinPawn.thingIDNumber.ToString(CultureInfo.InvariantCulture)
                + "|" + goldStand.thingIDNumber.ToString(CultureInfo.InvariantCulture)
                + "|" + legacyStand.thingIDNumber.ToString(CultureInfo.InvariantCulture);
            GameDataSaveLoader.SaveGame(SaveName);
            File.WriteAllText(
                Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName),
                marker);
            Check("saved ME_ASFR_M31.rws + marker for cold reload pedestal and legacy-stand migration checks",
                File.Exists(SavePath));
            Finish();
        }

        // ==================== RELOAD RUNNER ====================

        private static bool reloadLoaded;
        private static bool reloadFinished;
        private static int reloadStartTick;
        private static int reloadPass;
        private static int reloadFail;
        private static ReloadPhase reloadPhase;
        private static int reloadPhaseStartTick;
        private static int reloadMarbleId;
        private static int reloadGoldId;
        private static int reloadJadeId;
        private static int reloadLegacyId;
        private static int reloadKinId;
        private static int reloadGoldStandId;
        private static int reloadLegacyStandId;
        private static Map reloadMap;
        private static Thing_AsfrLivingStatue reloadMarbleStatue;
        private static Thing_AsfrLivingStatue reloadGoldStatue;
        private static Thing_AsfrLivingStatue reloadJadeStatue;
        private static Thing_AsfrLivingStatue reloadLegacyStatue;
        private static Pawn reloadMarblePawn;
        private static Pawn reloadGoldPawn;
        private static Pawn reloadJadePawn;
        private static Pawn reloadLegacyPawn;
        private static Pawn reloadKinPawn;
        private static Building_AsfrDisplayStand reloadGoldStand;
        private static Building_AsfrDisplayStand reloadLegacyStand;
        private static Pawn reloadNewcomer;
        private static Thing reloadAntidote;
        private static int reloadUnsealStartTick;
        private static bool reloadSawStrangerInBlack;
        private static bool reloadSawQueuedStrangerInBlack;
        private static int reloadUnsealRetryCount;

        private enum ReloadPhase
        {
            WaitSettle,
            VerifyReloadAndMigrate,
            WaitNoCompanionScenario,
            WaitNewcomerUnseal,
            Done
        }

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadFinished = false;
            reloadPass = 0;
            reloadFail = 0;
            reloadStartTick = Now();
            reloadPhase = ReloadPhase.WaitSettle;
            InfoReload("loaded " + SaveName + " tick=" + reloadStartTick);
        }

        public static void TickReload()
        {
            if (!reloadLoaded || reloadFinished)
            {
                return;
            }

            try
            {
                switch (reloadPhase)
                {
                    case ReloadPhase.WaitSettle:
                        if (Now() - reloadStartTick < 35)
                        {
                            return;
                        }

                        BeginReloadVerification();
                        break;
                    case ReloadPhase.VerifyReloadAndMigrate:
                        VerifyReloadAndMigrate();
                        break;
                    case ReloadPhase.WaitNoCompanionScenario:
                        TickNoCompanionScenario();
                        break;
                    case ReloadPhase.WaitNewcomerUnseal:
                        TickNewcomerUnseal();
                        break;
                }
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL exception in " + reloadPhase
                    + ": " + ex.GetType().Name + ": " + ex.Message);
                FinishReload();
            }
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !reloadFinished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void BeginReloadVerification()
        {
            reloadMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (reloadMap == null)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL no map after reload");
                FinishReload();
                return;
            }

            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
            string[] parts = File.ReadAllText(markerPath).Trim().Split('|');
            reloadMarbleId = int.Parse(parts[0], CultureInfo.InvariantCulture);
            reloadGoldId = int.Parse(parts[1], CultureInfo.InvariantCulture);
            reloadJadeId = int.Parse(parts[2], CultureInfo.InvariantCulture);
            reloadLegacyId = int.Parse(parts[3], CultureInfo.InvariantCulture);
            reloadKinId = int.Parse(parts[4], CultureInfo.InvariantCulture);
            reloadGoldStandId = int.Parse(parts[5], CultureInfo.InvariantCulture);
            reloadLegacyStandId = int.Parse(parts[6], CultureInfo.InvariantCulture);
            reloadPhase = ReloadPhase.VerifyReloadAndMigrate;
        }

        private static void VerifyReloadAndMigrate()
        {
            IReadOnlyList<Thing_AsfrLivingStatue> statues =
                Thing_AsfrLivingStatue.GetStatuesOnMap(reloadMap);
            CheckReload("cold reload: exactly 4 living statues survived (Marble + Gold + Jade + migrated legacy)",
                statues.Count == 4);

            reloadMarbleStatue = FindStatueByOriginalPawn(statues, reloadMarbleId);
            reloadGoldStatue = FindStatueByOriginalPawn(statues, reloadGoldId);
            reloadJadeStatue = FindStatueByOriginalPawn(statues, reloadJadeId);
            reloadLegacyStatue = FindStatueByOriginalPawn(statues, reloadLegacyId);
            reloadMarblePawn = reloadMarbleStatue != null ? reloadMarbleStatue.InnerPawn : null;
            reloadGoldPawn = reloadGoldStatue != null ? reloadGoldStatue.InnerPawn : null;
            reloadJadePawn = reloadJadeStatue != null ? reloadJadeStatue.InnerPawn : null;
            reloadLegacyPawn = reloadLegacyStatue != null ? reloadLegacyStatue.InnerPawn : null;
            if (reloadMarblePawn == null || reloadGoldPawn == null || reloadJadePawn == null || reloadLegacyPawn == null)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL missing reloaded statue/inner pawn IDs");
                FinishReload();
                return;
            }

            CheckReload("cold reload: four inner pawns match preserved IDs and are alive with sole statue ownership",
                reloadMarblePawn.thingIDNumber == reloadMarbleId
                && reloadGoldPawn.thingIDNumber == reloadGoldId
                && reloadJadePawn.thingIDNumber == reloadJadeId
                && reloadLegacyPawn.thingIDNumber == reloadLegacyId
                && statues.All(s => s.InnerPawn != null && !s.InnerPawn.Dead
                    && !s.InnerPawn.Destroyed && s.InnerPawn.ParentHolder == s
                    && s.InnerPawn.Corpse == null));
            CheckReload("cold reload: material names survived (Marble/Gold/Jade + legacy Gold)",
                reloadMarbleStatue.MaterialDefName == "MEASFR_Marble"
                && reloadGoldStatue.MaterialDefName == "MEASFR_Gold"
                && reloadJadeStatue.MaterialDefName == "MEASFR_Jade"
                && reloadLegacyStatue.MaterialDefName == "MEASFR_Gold");

            reloadGoldStand = FindStandById(reloadGoldStandId);
            reloadLegacyStand = FindStandById(reloadLegacyStandId);
            CheckReload("cold reload: both display stands and their own building graphics survived",
                reloadGoldStand != null && reloadLegacyStand != null
                && reloadGoldStand.Spawned && reloadLegacyStand.Spawned
                && reloadGoldStand.Graphic != null && reloadLegacyStand.Graphic != null);

            CheckPedestalHiddenReload("cold reload ground Marble statue has no procedural pawn pedestal",
                reloadMarblePawn, reloadMarbleStatue);
            CheckPedestalHiddenReload("cold reload ground Jade statue has no procedural pawn pedestal",
                reloadJadePawn, reloadJadeStatue);
            CheckReload("cold reload: Gold statue still accepted by its persisted display stand",
                reloadGoldStand != null
                && reloadGoldStand.HasDisplayedStatue
                && reloadGoldStand.DisplayedStatue == reloadGoldStatue
                && Thing_AsfrLivingStatue.IsPawnOnDisplayStand(reloadGoldPawn));
            CheckPedestalHiddenReload("cold reload on-stand Gold statue has no procedural pawn pedestal",
                reloadGoldPawn, reloadGoldStatue);

            if (reloadGoldStand != null)
            {
                reloadGoldStand.ReleaseDisplayedStatue();
            }

            CheckReload("cold reload: off-stand Gold statue remains intact and has no procedural pedestal",
                reloadGoldStatue.Spawned
                && reloadGoldStand != null
                && !reloadGoldStand.HasDisplayedStatue
                && !Thing_AsfrLivingStatue.IsPawnOnDisplayStand(reloadGoldPawn));
            CheckPedestalHiddenReload("cold reload off-stand Gold statue has no procedural pedestal",
                reloadGoldPawn, reloadGoldStatue);

            Pawn reloadCarrier = SpawnAdultNear(
                CellFinder.StandableCellNear(reloadGoldStatue.Position + IntVec3.South, reloadMap, 4f));
            int reloadTaken = reloadCarrier != null && reloadCarrier.carryTracker != null
                ? reloadCarrier.carryTracker.TryStartCarry(reloadGoldStatue, 1, false)
                : 0;
            bool started = reloadTaken == 1;
            InfoReload("reload carry probe: carrier=" + (reloadCarrier != null ? reloadCarrier.LabelShort : "(null)")
                + " carrierPos=" + (reloadCarrier != null ? reloadCarrier.Position.ToString() : "(none)")
                + " dead=" + (reloadCarrier != null && reloadCarrier.Dead)
                + " downed=" + (reloadCarrier != null && reloadCarrier.Downed)
                + " statuePos=" + reloadGoldStatue.Position
                + " taken=" + reloadTaken
                + " parentHolder=" + (reloadGoldStatue.ParentHolder != null ? reloadGoldStatue.ParentHolder.GetType().Name : "(null)")
                + " carried=" + (reloadCarrier != null && reloadCarrier.carryTracker != null && reloadCarrier.carryTracker.CarriedThing != null
                    ? reloadCarrier.carryTracker.CarriedThing.def.defName : "(none)"));
            CheckReload("cold reload: statue can be carried by a fresh pawn and remains materialized",
                started
                && reloadGoldStatue.ParentHolder is Pawn_CarryTracker
                && reloadGoldStatue.InnerPawn == reloadGoldPawn);
            CheckPedestalHiddenReload("cold reload carried Gold statue has no procedural pedestal",
                reloadGoldPawn, reloadGoldStatue);
            Thing dropped = null;
            bool droppedOk = reloadCarrier != null
                && reloadCarrier.carryTracker != null
                && reloadCarrier.carryTracker.TryDropCarriedThing(
                    reloadGoldStand.Position,
                    ThingPlaceMode.Near,
                    out dropped);
            if (droppedOk && dropped is Thing_AsfrLivingStatue)
            {
                reloadGoldStatue = (Thing_AsfrLivingStatue)dropped;
                reloadGoldPawn = reloadGoldStatue.InnerPawn;
            }

            CheckReload("cold reload: dropped Gold statue remains materialized without procedural pedestal",
                droppedOk && reloadGoldStatue.Spawned && reloadGoldStatue.InnerPawn == reloadGoldPawn);
            CheckPedestalHiddenReload("cold reload dropped Gold statue has no procedural pedestal",
                reloadGoldPawn, reloadGoldStatue);
            if (reloadGoldStand != null && reloadGoldStatue != null && reloadGoldStatue.Spawned)
            {
                reloadGoldStatue.Position = reloadGoldStand.Position;
                reloadGoldStand.BindDisplayedStatue(reloadGoldStatue, "M31Reload");
            }

            // Legacy stand migration + intact kinship.
            reloadKinPawn = reloadMap.mapPawns.AllPawnsSpawned
                .FirstOrDefault(p => p.thingIDNumber == reloadKinId);
            CheckReload("legacy stand migration: sealed pre-materialization pawn migrated onto same display stand",
                reloadLegacyStand != null
                && reloadLegacyStand.HasDisplayedStatue
                && reloadLegacyStand.DisplayedStatue == reloadLegacyStatue
                && reloadLegacyStand.HasDisplayedStatue
                && reloadLegacyStatue.Spawned
                && reloadLegacyStatue.Position == reloadLegacyStand.Position);
            CheckReload("legacy stand migration: Spouse relation is fully resolved on BOTH sides after cold load",
                reloadKinPawn != null
                && !reloadKinPawn.Dead
                && reloadLegacyPawn.relations != null
                && reloadKinPawn.relations != null
                && reloadLegacyPawn.relations.DirectRelationExists(
                    PawnRelationDefOf.Spouse, reloadKinPawn)
                && reloadKinPawn.relations.DirectRelationExists(
                    PawnRelationDefOf.Spouse, reloadLegacyPawn));
            CheckPedestalHiddenReload("legacy migrated on-stand Gold statue has no procedural pedestal",
                reloadLegacyPawn, reloadLegacyStatue);

            // Enter the no-companion / no-man-in-black scenario using the reloaded Jade statue.
            if (!PrepareNoCompanionScenario())
            {
                FinishReload();
            }
        }

        private static bool PrepareNoCompanionScenario()
        {
            if (reloadJadeStatue == null || reloadJadePawn == null || !reloadJadeStatue.Spawned)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL no-valid-Jade-statue for no-companion scenario");
                return false;
            }

            // Isolate the scenario from any pending ambient man-in-black incident that
            // earlier test activity may have queued. We never spawn or force a rescuer.
            ClearQueuedStrangerInBlack();
            foreach (Pawn col in reloadMap.mapPawns.AllPawnsSpawned.ToList())
            {
                if (col == null || col.Dead || col.Destroyed
                    || !col.RaceProps.Humanlike
                    || col.Faction != Faction.OfPlayer)
                {
                    continue;
                }

                if (col.jobs != null && col.CurJob != null)
                {
                    col.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                }

                col.Destroy(DestroyMode.Vanish);
            }

            // Destroying companions can emit downed-related optional events; clear only
            // the external black-man queue so this is a true no-rescuer scenario.
            ClearQueuedStrangerInBlack();
            if (Find.ColonistBar != null)
            {
                Find.ColonistBar.MarkColonistsDirty();
            }

            reloadSawStrangerInBlack = false;
            reloadSawQueuedStrangerInBlack = false;
            reloadPhaseStartTick = Now();
            reloadPhase = ReloadPhase.WaitNoCompanionScenario;
            InfoReload("no-companion scenario start: freeColonists="
                + reloadMap.mapPawns.FreeColonistsSpawned.Count
                + " targetId=" + reloadJadeId
                + " queuedStrangerInBlack=" + QueueContainsStrangerInBlack());
            CheckReload("no-companion scenario: zero free player colonists on map and no queued man-in-black",
                reloadMap.mapPawns.FreeColonistsSpawned.Count == 0
                && reloadMap.mapPawns.FreeColonistsSpawnedOrInPlayerEjectablePodsCount == 0
                && !QueueContainsStrangerInBlack());
            return true;
        }

        private static void TickNoCompanionScenario()
        {
            int elapsed = Now() - reloadPhaseStartTick;
            if (elapsed < NoCompanionWaitTicks)
            {
                if (AnyStrangerInBlackSpawned())
                {
                    reloadSawStrangerInBlack = true;
                }

                if (QueueContainsStrangerInBlack())
                {
                    reloadSawQueuedStrangerInBlack = true;
                }

                return;
            }

            if (reloadJadePawn != null && !reloadJadePawn.Dead)
            {
                if (AnyStrangerInBlackSpawned())
                {
                    reloadSawStrangerInBlack = true;
                }

                if (QueueContainsStrangerInBlack())
                {
                    reloadSawQueuedStrangerInBlack = true;
                }
            }

            Alert_ColonistNeedsRescuing rescueAlert = new Alert_ColonistNeedsRescuing();
            List<Pawn> rescueCulprits = rescueAlert.GetReport().culpritsPawns
                ?? new List<Pawn>();
            bool intact = reloadJadeStatue != null
                && !reloadJadeStatue.Destroyed
                && reloadJadeStatue.Spawned
                && reloadJadeStatue.InnerPawn == reloadJadePawn
                && reloadJadePawn != null
                && !reloadJadePawn.Dead
                && !reloadJadePawn.Destroyed
                && reloadJadePawn.Corpse == null
                && reloadJadePawn.thingIDNumber == reloadJadeId
                && reloadJadePawn.ParentHolder == reloadJadeStatue;
            CheckReload("no companion: inner Jade character stays alive/intact (no fake death, no corpse, sole statue ownership)",
                intact);
            CheckReload("no companion: statue inner character does not trigger a false rescue alert",
                !Alert_ColonistNeedsRescuing.NeedsRescue(reloadJadePawn)
                && !rescueCulprits.Contains(reloadJadePawn));
            CheckReload("no companion: no man-in-black spawned and no StrangerInBlackJoin was queued during wait ("
                + NoCompanionWaitTicks + " ticks)",
                !reloadSawStrangerInBlack
                && !reloadSawQueuedStrangerInBlack
                && !AnyStrangerInBlackSpawned());

            // Now a regular newcomer arrives via the normal pawn generator; never a forced
            // rescuer/man-in-black. The original sealed pawn must still be unsealable.
            if (reloadJadeStatue == null || !reloadJadeStatue.Spawned)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL no Jade statue left for newcomer unseal");
                FinishReload();
                return;
            }

            reloadNewcomer = SpawnAdultNear(
                CellFinder.StandableCellNear(reloadJadeStatue.Position + IntVec3.South, reloadMap, 5f));
            if (reloadNewcomer == null)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL could not spawn newcomer for post-no-companion unseal (jadePos="
                    + reloadJadeStatue.Position + ", map=" + reloadMap.Index
                    + ", nearby=" + CellFinder.StandableCellNear(
                        reloadJadeStatue.Position + IntVec3.South, reloadMap, 12f).ToString() + ")");
                FinishReload();
                return;
            }

            CheckReload("after newcomer arrives the colony again has a live free colonist",
                reloadMap.mapPawns.FreeColonistsSpawned.Contains(reloadNewcomer));
            StartNewcomerUnsealJob();
            reloadPhase = ReloadPhase.WaitNewcomerUnseal;
        }

        private static void StartNewcomerUnsealJob()
        {
            if (reloadJadeStatue == null || reloadNewcomer == null)
            {
                return;
            }

            StopPawnJob(reloadNewcomer);
            ResearchProjectDef research = DefDatabase<ResearchProjectDef>.GetNamed(
                AsfrSolidificationRules.ResearchDefName);
            if (!research.IsFinished)
            {
                Find.ResearchManager.FinishProject(research, false, null, false);
            }

            if (reloadAntidote == null || reloadAntidote.Destroyed)
            {
                reloadAntidote = ThingMaker.MakeThing(
                    DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName));
                reloadAntidote.stackCount = 1;
                IntVec3 vialCell = CellFinder.StandableCellNear(
                    reloadNewcomer.Position,
                    reloadMap,
                    3f);
                GenPlace.TryPlaceThing(
                    reloadAntidote,
                    vialCell,
                    reloadMap,
                    ThingPlaceMode.Near);
                reloadAntidote.SetForbidden(false, false);
            }

            PrepareNeeds(reloadNewcomer);
            IntVec3 near = CellFinder.StandableCellNear(
                reloadJadeStatue.Position,
                reloadMap,
                2f);
            if (near.IsValid)
            {
                reloadNewcomer.Position = near;
                reloadNewcomer.pather.StopDead();
            }

            if (reloadJadeStatue != null)
            {
                reloadJadeStatue.SetForbidden(false, false);
            }

            Job unseal = JobMaker.MakeJob(
                DefDatabase<JobDef>.GetNamed(AsfrSolidificationRules.UnsealStatueJobDefName),
                reloadJadeStatue,
                reloadAntidote);
            unseal.count = 1;
            unseal.playerForced = true;
            reloadNewcomer.jobs.TryTakeOrderedJob(unseal, JobTag.Misc);
            reloadUnsealStartTick = Now();
            InfoReload("newcomer dispatched to unseal Jade statue id=" + reloadJadeId);
        }

        private static void TickNewcomerUnseal()
        {
            if (reloadJadePawn != null && reloadJadePawn.Spawned && AsfrApi.IsRecovering(reloadJadePawn))
            {
                CheckReload("after newcomer arrives original Jade pawn unseals normally (preserved ID, alive, spawned, recovering)",
                    reloadJadePawn.thingIDNumber == reloadJadeId
                    && !reloadJadePawn.Dead
                    && reloadJadePawn.Corpse == null
                    && reloadJadePawn.Spawned
                    && AsfrApi.IsRecovering(reloadJadePawn)
                    && reloadJadeStatue != null
                    && (!reloadJadeStatue.Spawned || reloadJadeStatue.InnerPawn != reloadJadePawn));
                FinishReload();
                return;
            }

            PrepareNeeds(reloadNewcomer);
            if (reloadNewcomer != null
                && reloadNewcomer.CurJobDef != DefDatabase<JobDef>.GetNamed(
                    AsfrSolidificationRules.UnsealStatueJobDefName)
                && reloadJadeStatue != null
                && reloadJadeStatue.Spawned
                && Now() - reloadUnsealStartTick > 160
                && reloadUnsealRetryCount < 2)
            {
                reloadUnsealRetryCount++;
                StartNewcomerUnsealJob();
                InfoReload("retried newcomer unseal job (attempt " + (reloadUnsealRetryCount + 1) + ")");
                return;
            }

            if (Now() - reloadUnsealStartTick > UnsealTimeoutTicks)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL newcomer unseal timed out (newcomerJob="
                    + (reloadNewcomer != null && reloadNewcomer.CurJobDef != null
                        ? reloadNewcomer.CurJobDef.defName : "(none)")
                    + ", statueSpawned=" + (reloadJadeStatue != null && reloadJadeStatue.Spawned)
                    + ", innerSpawned=" + (reloadJadePawn != null && reloadJadePawn.Spawned) + ")");
                FinishReload();
            }
        }

        // ==================== CHECK HELPERS ====================

        private static void CheckPedestalHidden(
            string label,
            Pawn pawn,
            Thing_AsfrLivingStatue statue)
        {
            bool drawable = EvaluatePedestalCanDraw(pawn, out string diag);
            Check(label + " [" + diag + "]", string.IsNullOrEmpty(lastEvaluationError)
                && !drawable
                && statue != null
                && !statue.Destroyed
                && statue.InnerPawn == pawn);
        }

        private static void CheckPedestalHiddenReload(
            string label,
            Pawn pawn,
            Thing_AsfrLivingStatue statue)
        {
            bool drawable = EvaluatePedestalCanDraw(pawn, out string diag);
            CheckReload(label + " [" + diag + "]", string.IsNullOrEmpty(lastEvaluationError)
                && !drawable
                && statue != null
                && !statue.Destroyed
                && statue.InnerPawn == pawn);
        }

        private static bool EvaluatePedestalCanDraw(Pawn pawn, out string diagnostic)
        {
            lastEvaluationError = string.Empty;
            diagnostic = string.Empty;
            try
            {
                HediffDef def = DefDatabase<HediffDef>.GetNamed(AsfrSolidificationRules.HediffDefName);
                Hediff_AsfrSolidification solid = pawn != null
                    && pawn.health != null
                    && pawn.health.hediffSet != null
                    ? pawn.health.hediffSet.GetFirstHediffOfDef(def, false)
                        as Hediff_AsfrSolidification
                    : null;
                if (solid == null)
                {
                    lastEvaluationError = "missing MEASFR_Solidification hediff";
                    diagnostic = lastEvaluationError;
                    return false;
                }

                PawnRenderNodeProperties props = new PawnRenderNodeProperties();
                props.skipFlag = RenderSkipFlagDefOf.None;
                props.rotDrawMode = RotDrawMode.Fresh;
                AsfrRenderNode_Pedestal node = new AsfrRenderNode_Pedestal(pawn, props, null);
                node.hediff = solid;

                PawnDrawParms parms = new PawnDrawParms();
                parms.pawn = pawn;
                parms.facing = Rot4.South;
                parms.rotDrawMode = RotDrawMode.Fresh;
                parms.posture = PawnPosture.Standing;
                parms.flags = PawnRenderFlags.None;
                parms.tint = Color.white;

                bool drawable = new AsfrRenderNodeWorker_Pedestal().CanDrawNow(node, parms);
                diagnostic = "materialized=" + Thing_AsfrLivingStatue.IsPawnMaterialized(pawn)
                    + ",parentStatue=" + (pawn.ParentHolder is Thing_AsfrLivingStatue)
                    + ",parentCarry=" + (pawn.ParentHolder is Pawn_CarryTracker)
                    + ",sealed=" + solid.IsFullySealed
                    + ",onStand=" + Thing_AsfrLivingStatue.IsPawnOnDisplayStand(pawn);
                return drawable;
            }
            catch (Exception ex)
            {
                lastEvaluationError = ex.GetType().Name + ": " + ex.Message;
                diagnostic = lastEvaluationError;
                return false;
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

        private static void CheckReload(string label, bool condition)
        {
            if (condition)
            {
                reloadPass++;
                InfoReload("PASS " + label);
            }
            else
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL " + label);
            }
        }

        private static void Fail(string message)
        {
            failCount++;
            Log.Error(Prefix + "FAIL " + message);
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

            SmokeRunner.EndM31();
        }

        private static void FinishReload()
        {
            if (reloadFinished)
            {
                return;
            }

            reloadFinished = true;
            reloadPhase = ReloadPhase.Done;
            InfoReload("SUMMARY pass=" + reloadPass + " fail=" + reloadFail);
            if (reloadFail == 0)
            {
                Log.Message(ReloadPrefix + "RESULT=PASS");
            }
            else
            {
                Log.Error(ReloadPrefix + "RESULT=FAIL");
            }

            SmokeRunner.EndM31Reload();
        }

        // ==================== GENERAL HELPERS ====================

        private static bool IsHealthyAdult(Pawn p)
        {
            return p != null
                && !p.Dead
                && !p.Downed
                && MindExpansionEligibility.IsEligibleAdult(p)
                && p.Faction == Faction.OfPlayer;
        }

        private static void PrepareWorker(IntVec3 cell)
        {
            if (workerPawn == null)
            {
                return;
            }

            PrepareNeeds(workerPawn);
            if (workerPawn.workSettings != null)
            {
                workerPawn.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                workerPawn.workSettings.SetPriority(WorkTypeDefOf.Crafting, 1);
                workerPawn.workSettings.SetPriority(WorkTypeDefOf.Doctor, 1);
                workerPawn.workSettings.SetPriority(WorkTypeDefOf.Hauling, 3);
            }

            if (workerPawn.skills != null)
            {
                workerPawn.skills.GetSkill(SkillDefOf.Crafting).Level = 15;
                workerPawn.skills.GetSkill(SkillDefOf.Intellectual).Level = 14;
                workerPawn.skills.GetSkill(SkillDefOf.Medicine).Level = 12;
            }

            if (cell.IsValid && cell.InBounds(map) && cell.Standable(map))
            {
                workerPawn.Position = cell;
            }

            if (workerPawn.pather != null)
            {
                workerPawn.pather.StopDead();
            }
        }

        private static void PrepareNeeds(Pawn pawn)
        {
            if (pawn == null || pawn.needs == null)
            {
                return;
            }

            if (pawn.needs.food != null) pawn.needs.food.CurLevel = 1f;
            if (pawn.needs.rest != null) pawn.needs.rest.CurLevel = 1f;
            if (pawn.needs.joy != null) pawn.needs.joy.CurLevel = 1f;
            if (pawn.needs.mood != null) pawn.needs.mood.CurLevel = 1f;
        }

        private static void DisableWorkForOtherColonists(Pawn keep)
        {
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
            {
                if (p == null || p == keep || p.workSettings == null)
                {
                    continue;
                }

                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                {
                    if (wt != null && wt.visible)
                    {
                        p.workSettings.SetPriority(wt, 0);
                    }
                }
            }
        }

        private static void StopAllColonistJobs()
        {
            if (map == null)
            {
                return;
            }

            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                StopPawnJob(p);
            }
        }

        private static void StopPawnJob(Pawn p)
        {
            if (p == null)
            {
                return;
            }

            if (p.jobs != null && p.CurJob != null)
            {
                p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            }

            if (p.pather != null)
            {
                p.pather.StopDead();
            }
        }

        private static Pawn SpawnAdultNear(IntVec3 cell)
        {
            // Reload runs in a separate game process where the live-run `map`
            // static has never been assigned; use the reload map in that mode.
            Map activeMap = reloadLoaded ? reloadMap : map;
            if (activeMap == null)
            {
                Log.Warning(Prefix + "SpawnAdultNear failed: map is null");
                return null;
            }

            IntVec3 place = cell;
            if (!place.IsValid || !place.InBounds(activeMap) || !place.Standable(activeMap))
            {
                place = CellFinder.StandableCellNear(cell, activeMap, 12f);
            }

            if (!place.IsValid)
            {
                Log.Warning(Prefix + "SpawnAdultNear failed: no valid/standable cell near " + cell + " on map " + activeMap.Index);
                return null;
            }

            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                activeMap.Tile,
                fixedBiologicalAge: 28f,
                allowAddictions: false,
                allowDead: false,
                allowDowned: false));
            if (p == null)
            {
                Log.Warning(Prefix + "SpawnAdultNear failed: PawnGenerator returned null at " + place);
                return null;
            }

            if (p.health != null && p.health.hediffSet != null)
            {
                foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
                {
                    p.health.RemoveHediff(h);
                }
            }

            GenSpawn.Spawn(p, place, activeMap);
            PrepareNeeds(p);
            if (p.pather != null)
            {
                p.pather.StopDead();
            }

            return p;
        }

        private static void SpawnStack(string defName, int count, IntVec3 near)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamed(defName);
            Thing t = ThingMaker.MakeThing(def);
            t.stackCount = count;
            GenPlace.TryPlaceThing(t, near, map, ThingPlaceMode.Near);
            t.SetForbidden(false, false);
        }

        private static void ClearAllOfDefs(params string[] defNames)
        {
            if (map == null || defNames == null)
            {
                return;
            }

            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (p == null || p.carryTracker == null || p.carryTracker.CarriedThing == null)
                {
                    continue;
                }

                if (defNames.Contains(p.carryTracker.CarriedThing.def.defName))
                {
                    Thing dropped;
                    p.carryTracker.TryDropCarriedThing(
                        p.Position,
                        ThingPlaceMode.Near,
                        out dropped);
                }
            }

            for (int i = 0; i < defNames.Length; i++)
            {
                ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(defNames[i]);
                if (d == null)
                {
                    continue;
                }

                foreach (Thing t in map.listerThings.ThingsOfDef(d).ToList())
                {
                    map.reservationManager.ReleaseAllForTarget(t);
                    t.Destroy(DestroyMode.Vanish);
                }
            }
        }

        private static int CountAll(string defName)
        {
            ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (d == null)
            {
                return 0;
            }

            int total = map.listerThings.ThingsOfDef(d).Sum(t => t.stackCount);
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p != null
                    && p.carryTracker != null
                    && p.carryTracker.CarriedThing != null
                    && p.carryTracker.CarriedThing.def == d)
                {
                    total += p.carryTracker.CarriedThing.stackCount;
                }
            }

            return total;
        }

        private static int TotalCatalystVialCount()
        {
            int total = 0;
            for (int i = 0; i < AsfrSolidificationRules.MaterialDefNames.Length; i++)
            {
                total += CountAll(
                    AsfrSolidificationRules.GetCatalystVialDefName(
                        AsfrSolidificationRules.MaterialDefNames[i]));
            }

            return total;
        }

        private static string[] CatalystVialDefNames()
        {
            return AsfrSolidificationRules.MaterialDefNames
                .Select(AsfrSolidificationRules.GetCatalystVialDefName)
                .ToArray();
        }

        private static string[] AllCraftItemDefNames()
        {
            List<string> names = new List<string>
            {
                "MEASFR_PetrifyingResin",
                "Neutroamine",
                "MEASFR_ResonanceAntidote"
            };
            names.AddRange(AsfrCatalystRecipeRules.VanillaIngredientDefNames);
            names.AddRange(CatalystVialDefNames());
            return names.Distinct().ToArray();
        }

        private static Building_WorkTable FindBench(ThingDef benchDef)
        {
            return map.listerBuildings.allBuildingsColonist
                .OfType<Building_WorkTable>()
                .FirstOrDefault(b => b.def == benchDef);
        }

        private static WorkGiver_DoBill FindBillGiver(ThingDef benchDef)
        {
            foreach (WorkGiverDef wg in DefDatabase<WorkGiverDef>.AllDefsListForReading)
            {
                if (wg != null
                    && wg.giverClass == typeof(WorkGiver_DoBill)
                    && wg.fixedBillGiverDefs != null
                    && wg.fixedBillGiverDefs.Contains(benchDef))
                {
                    return wg.Worker as WorkGiver_DoBill;
                }
            }

            return null;
        }

        private static Bill_Production MakeBill(
            RecipeDef recipe,
            Building_WorkTable bench,
            int repeatCount)
        {
            Bill_Production b = (Bill_Production)recipe.MakeNewBill();
            b.repeatMode = BillRepeatModeDefOf.RepeatCount;
            b.repeatCount = repeatCount;
            b.SetStoreMode(BillStoreModeDefOf.DropOnFloor);
            bench.BillStack.AddBill(b);
            return b;
        }

        private static bool IsClearArea(IntVec3 origin, Map m)
        {
            for (int dz = -4; dz <= 10; dz++)
            {
                for (int dx = -4; dx <= 16; dx++)
                {
                    IntVec3 c = origin + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m)
                        || c.Fogged(m)
                        || !c.Standable(m)
                        || c.GetEdifice(m) != null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static void ClearItemsForBuilding(IntVec3 cell)
        {
            if (!cell.InBounds(map))
            {
                return;
            }

            foreach (Thing t in cell.GetThingList(map).ToList())
            {
                if (t == null)
                {
                    continue;
                }

                if (t is Plant || t.def.category == ThingCategory.Item)
                {
                    t.Destroy(DestroyMode.Vanish);
                }
            }
        }

        private static bool IsCatalystRecipe(RecipeDef recipe)
        {
            return recipe != null
                && !string.IsNullOrEmpty(recipe.defName)
                && recipe.defName.StartsWith("MEASFR_CatalystVial", StringComparison.Ordinal);
        }

        private static List<RecipeDef> CatalystRecipesOn(ThingDef benchDef)
        {
            if (benchDef == null || benchDef.AllRecipes == null)
            {
                return new List<RecipeDef>();
            }

            return benchDef.AllRecipes.Where(IsCatalystRecipe).ToList();
        }

        private static bool DrugLabListsRecipe(RecipeDef recipe)
        {
            return CatalystRecipesOn(DefDatabase<ThingDef>.GetNamed("DrugLab")).Contains(recipe);
        }

        private static bool CraftingSpotListsRecipe(RecipeDef recipe)
        {
            return CatalystRecipesOn(DefDatabase<ThingDef>.GetNamed("CraftingSpot")).Contains(recipe);
        }

        private static bool RecipeUsersContain(RecipeDef recipe, string defName)
        {
            return recipe != null
                && recipe.recipeUsers != null
                && recipe.recipeUsers.Any(u => u != null && u.defName == defName);
        }

        private static bool ProductCountMatches(RecipeDef recipe, string defName, int count)
        {
            return recipe != null
                && recipe.products != null
                && recipe.products.Any(p => p != null
                    && p.thingDef != null
                    && p.thingDef.defName == defName
                    && p.count == count);
        }

        private static bool LegacyProductIs(string recipeDefName, string productDefName, int count)
        {
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(recipeDefName);
            return recipe != null
                && recipe.recipeUsers.NullOrEmpty()
                && ProductCountMatches(recipe, productDefName, count);
        }

        private static bool CheckGeneralIngredients(
            RecipeDef recipe,
            float resinCount,
            float materialCount,
            bool refined)
        {
            if (recipe == null || recipe.ingredients == null)
            {
                return false;
            }

            int expectedCount = refined ? 3 : 2;
            if (recipe.ingredients.Count != expectedCount)
            {
                return false;
            }

            IngredientCount resin = recipe.ingredients.FirstOrDefault(
                i => i != null && i.filter != null
                    && i.filter.Allows(DefDatabase<ThingDef>.GetNamed("MEASFR_PetrifyingResin")));
            IngredientCount material = recipe.ingredients.FirstOrDefault(
                i => i != null && i.filter != null
                    && i.filter.Allows(DefDatabase<ThingDef>.GetNamed("Gold")));
            if (resin == null
                || material == null
                || Math.Abs(resin.GetBaseCount() - resinCount) > 0.001f
                || Math.Abs(material.GetBaseCount() - materialCount) > 0.001f)
            {
                return false;
            }

            for (int i = 0; i < AsfrCatalystRecipeRules.VanillaIngredientDefNames.Length; i++)
            {
                ThingDef accepted = DefDatabase<ThingDef>.GetNamed(
                    AsfrCatalystRecipeRules.VanillaIngredientDefNames[i]);
                if (!material.filter.Allows(accepted))
                {
                    return false;
                }
            }

            ThingDef wood = DefDatabase<ThingDef>.GetNamedSilentFail("WoodLog");
            if (wood != null && material.filter.Allows(wood))
            {
                return false;
            }

            if (refined)
            {
                IngredientCount neutro = recipe.ingredients.FirstOrDefault(
                    i => i != null && i.filter != null
                        && i.filter.Allows(DefDatabase<ThingDef>.GetNamed("Neutroamine")));
                if (neutro == null || Math.Abs(neutro.GetBaseCount() - 3f) > 0.001f)
                {
                    return false;
                }
            }
            else
            {
                int neutroCount = recipe.ingredients.Count(
                    i => i != null && i.filter != null
                        && i.filter.Allows(DefDatabase<ThingDef>.GetNamed("Neutroamine")));
                if (neutroCount != 0)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool FilterContractMatches(ThingFilter filter, int expectedAllowedCount)
        {
            if (filter == null)
            {
                return false;
            }

            for (int i = 0; i < AsfrCatalystRecipeRules.VanillaIngredientDefNames.Length; i++)
            {
                ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(
                    AsfrCatalystRecipeRules.VanillaIngredientDefNames[i]);
                if (d == null || !filter.Allows(d))
                {
                    return false;
                }
            }

            if (!filter.Allows(DefDatabase<ThingDef>.GetNamed("MEASFR_PetrifyingResin")))
            {
                return false;
            }

            ThingDef wood = DefDatabase<ThingDef>.GetNamedSilentFail("WoodLog");
            if (wood != null && filter.Allows(wood))
            {
                return false;
            }

            int allowed = DefDatabase<ThingDef>.AllDefsListForReading.Count(d => d != null && filter.Allows(d));
            return allowed == expectedAllowedCount;
        }

        private static void EnsureProjectCanBeTestedUnfinished(ResearchProjectDef project)
        {
            if (project == null || !project.IsFinished)
            {
                return;
            }

            try
            {
                FieldInfo progressField = typeof(ResearchManager).GetField(
                    "progress",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Dictionary<ResearchProjectDef, float> progress =
                    progressField != null
                        ? progressField.GetValue(Find.ResearchManager)
                            as Dictionary<ResearchProjectDef, float>
                        : null;
                if (progress != null)
                {
                    progress[project] = 0f;
                }

                FieldInfo currentField = typeof(ResearchManager).GetField(
                    "currentProj",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (currentField != null
                    && currentField.GetValue(Find.ResearchManager) == project)
                {
                    currentField.SetValue(Find.ResearchManager, null);
                }

                Info("DrugProduction was prefinished in this sandbox; reset its progress for the negative availability check");
            }
            catch (Exception ex)
            {
                Info("could not reset prefinished DrugProduction: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static Thing_AsfrLivingStatue FindStatueByOriginalPawn(
            IReadOnlyList<Thing_AsfrLivingStatue> statues,
            int pawnId)
        {
            return statues.FirstOrDefault(s => s != null
                && s.InnerPawn != null
                && s.InnerPawn.thingIDNumber == pawnId);
        }

        private static Building_AsfrDisplayStand FindStandById(int id)
        {
            return Building_AsfrDisplayStand.GetStandsOnMap(reloadMap)
                .FirstOrDefault(s => s != null && s.thingIDNumber == id);
        }

        private static void ClearQueuedStrangerInBlack()
        {
            if (Find.Storyteller == null || Find.Storyteller.incidentQueue == null)
            {
                return;
            }

            // IncidentQueue only exposes Clear(), so clear only while the rest of the
            // live scenarios are finished (this is done after save/reload verification).
            Find.Storyteller.incidentQueue.Clear();
        }

        private static bool QueueContainsStrangerInBlack()
        {
            if (Find.Storyteller == null || Find.Storyteller.incidentQueue == null)
            {
                return false;
            }

            foreach (object obj in Find.Storyteller.incidentQueue)
            {
                QueuedIncident queued = obj as QueuedIncident;
                if (queued != null
                    && queued.FiringIncident != null
                    && queued.FiringIncident.def != null
                    && queued.FiringIncident.def.defName == "StrangerInBlackJoin")
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AnyStrangerInBlackSpawned()
        {
            Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (m == null || m.mapPawns == null)
            {
                return false;
            }

            return m.mapPawns.AllPawnsSpawned.Any(p => p != null
                && p.kindDef != null
                && p.kindDef.defName == "StrangerInBlack");
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static string Format(float value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        public static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        public static void InfoReload(string message)
        {
            Log.Message(ReloadPrefix + message);
        }
    }
}
