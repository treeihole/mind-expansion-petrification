using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    [StaticConstructorOnStartup]
    internal static class AsfrBootstrap
    {
        private const string HarmonyId = "xp.mindexpansion.asfr";

        static AsfrBootstrap()
        {
            try
            {
                AddSurgeryRecipeToHumanlikes();
            }
            catch (Exception ex)
            {
                Log.Error(MindExpansionText.T(
                    "MEASFR_Log_BootstrapFailed",
                    "recipe",
                    ex.GetType().Name,
                    ex.Message));
            }

            try
            {
                LocalizeDefs();
            }
            catch (Exception ex)
            {
                Log.Error(MindExpansionText.T(
                    "MEASFR_Log_BootstrapFailed",
                    "labels",
                    ex.GetType().Name,
                    ex.Message));
            }

            try
            {
                AsfrMaterialDef.PrewarmAllStuffInfo();
                AsfrSolidificationRules.PrewarmNaturalRockTerrains();
            }
            catch (Exception ex)
            {
                Log.Error(MindExpansionText.T(
                    "MEASFR_Log_BootstrapFailed",
                    "materials",
                    ex.GetType().Name,
                    ex.Message));
            }

            try
            {
                AsfrProceduralTextures.PrewarmAll();
            }
            catch (Exception ex)
            {
                Log.Error(MindExpansionText.T(
                    "MEASFR_Log_BootstrapFailed",
                    "textures",
                    ex.GetType().Name,
                    ex.Message));
            }

            try
            {
                new Harmony(HarmonyId).PatchAll(Assembly.GetExecutingAssembly());
            }
            catch (Exception ex)
            {
                Log.Error(MindExpansionText.T(
                    "MEASFR_Log_BootstrapFailed",
                    "harmony",
                    ex.GetType().Name,
                    ex.Message));
            }
        }

        private static void AddSurgeryRecipeToHumanlikes()
        {
            List<RecipeDef> surgeries = new List<RecipeDef>();
            RecipeDef antidoteRecipe = DefDatabase<RecipeDef>.GetNamedSilentFail(
                "MEASFR_AdministerResonanceAntidote");
            if (antidoteRecipe != null)
            {
                surgeries.Add(antidoteRecipe);
            }

            for (int m = 0; m < AsfrSolidificationRules.MaterialDefNames.Length; m++)
            {
                RecipeDef catSurgery = DefDatabase<RecipeDef>.GetNamedSilentFail(
                    AsfrCatalystSurgeryRules.GetSurgeryRecipeDefName(
                        AsfrSolidificationRules.MaterialDefNames[m]));
                if (catSurgery != null)
                {
                    surgeries.Add(catSurgery);
                }
            }

            if (surgeries.Count == 0)
            {
                return;
            }

            IReadOnlyList<ThingDef> defs = DefDatabase<ThingDef>.AllDefsListForReading;
            FieldInfo allRecipesCache = typeof(ThingDef).GetField(
                "allRecipesCached",
                BindingFlags.Instance | BindingFlags.NonPublic);
            for (int i = 0; i < defs.Count; i++)
            {
                ThingDef def = defs[i];
                if (def == null
                    || def.category != ThingCategory.Pawn
                    || def.race == null
                    || !def.race.Humanlike
                    || def.race.IsMechanoid)
                {
                    continue;
                }

                if (def.recipes == null)
                {
                    def.recipes = new List<RecipeDef>();
                }

                for (int r = 0; r < surgeries.Count; r++)
                {
                    if (!def.recipes.Contains(surgeries[r]))
                    {
                        def.recipes.Add(surgeries[r]);
                    }
                }

                if (allRecipesCache != null)
                {
                    allRecipesCache.SetValue(def, null);
                }

                if (def.comps == null)
                {
                    def.comps = new List<CompProperties>();
                }

                bool hasSocialComp = false;
                for (int c = 0; c < def.comps.Count; c++)
                {
                    if (def.comps[c] != null && def.comps[c].compClass == typeof(Comp_AsfrSocialExperience))
                    {
                        hasSocialComp = true;
                        break;
                    }
                }

                if (!hasSocialComp)
                {
                    def.comps.Add(new CompProperties_AsfrSocialExperience());
                }
            }

            FieldInfo surgeryCache = typeof(RecipeDef).GetField(
                "isSurgeryCached",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (surgeryCache != null)
            {
                for (int r = 0; r < surgeries.Count; r++)
                {
                    surgeryCache.SetValue(surgeries[r], null);
                }
            }
        }

        private static void LocalizeDefs()
        {
            LocalizeDef<HediffDef>(
                "MEASFR_Solidification",
                "MEASFR_Hediff_DefLabel",
                "MEASFR_Hediff_Desc");
            LocalizeDef<ThingDef>(
                "MEASFR_PetrifyingResin",
                "MEASFR_Item_Resin_Label",
                "MEASFR_Item_Resin_Desc");
            LocalizeDef<ThingDef>(
                "MEASFR_CatalystVial",
                "MEASFR_Item_Catalyst_Label",
                "MEASFR_Item_Catalyst_Desc");
            ThingDef catalyst = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.CatalystItemDefName);
            if (catalyst != null && catalyst.ingestible != null)
            {
                catalyst.ingestible.ingestCommandString = MindExpansionText.T(
                    "MEASFR_Item_Catalyst_IngestCommand");
                catalyst.ingestible.ingestReportString = MindExpansionText.T(
                    "MEASFR_Item_Catalyst_IngestReport");
            }
            LocalizeDef<ThingDef>(
                "MEASFR_ResonanceAntidote",
                "MEASFR_Item_Antidote_Label",
                "MEASFR_Item_Antidote_Desc");
            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.AntidoteItemDefName);
            if (antidoteDef != null && antidoteDef.comps != null)
            {
                for (int i = 0; i < antidoteDef.comps.Count; i++)
                {
                    CompProperties_Usable usable = antidoteDef.comps[i] as CompProperties_Usable;
                    if (usable != null)
                    {
                        usable.useLabel = MindExpansionText.T("MEASFR_Antidote_UseOnStatue");
                    }
                }
            }
            LocalizeDef<ThingDef>(
                AsfrSolidificationRules.GrenadeDefName,
                "MEASFR_Item_Grenade_Label",
                "MEASFR_Item_Grenade_Desc");
            ThingDef grenadeDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.GrenadeDefName);
            if (grenadeDef != null && grenadeDef.Verbs != null)
            {
                for (int i = 0; i < grenadeDef.Verbs.Count; i++)
                {
                    VerbProperties verb = grenadeDef.Verbs[i];
                    if (verb != null)
                    {
                        verb.label = MindExpansionText.T("MEASFR_Grenade_Verb_Label");
                    }
                }
            }
            LocalizeDef<ThingDef>(
                AsfrSolidificationRules.GrenadeProjectileDefName,
                "MEASFR_Proj_Grenade_Label",
                "MEASFR_Proj_Grenade_Desc");
            LocalizeDef<ThingDef>(
                AsfrSteelificationLanceRules.DefName,
                "MEASFR_Item_SteelificationLance_Label",
                "MEASFR_Item_SteelificationLance_Desc");
            ThingCategoryDef lanceCategory = DefDatabase<ThingCategoryDef>.GetNamedSilentFail(
                AsfrSteelificationLanceRules.CategoryDefName);
            if (lanceCategory != null)
            {
                lanceCategory.label = MindExpansionText.T(
                    "MEASFR_Category_SteelificationLance_Label");
            }
            ThingDef lanceDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSteelificationLanceRules.DefName);
            if (lanceDef != null && lanceDef.Verbs != null)
            {
                for (int i = 0; i < lanceDef.Verbs.Count; i++)
                {
                    VerbProperties verb = lanceDef.Verbs[i];
                    if (verb != null)
                    {
                        verb.label = MindExpansionText.T("MEASFR_Lance_Verb_Label");
                        verb.invalidTargetPawn = MindExpansionText.T(
                            "MEASFR_Lance_InvalidTargetPawn");
                    }
                }
            }
            LocalizeRecipe(
                AsfrSolidificationRules.GrenadeRecipeDefName,
                "MEASFR_Recipe_Grenade_Label",
                "MEASFR_Recipe_Grenade_Desc",
                "MEASFR_Recipe_Grenade_Job");
            LocalizeDef<ThingDef>(
                "MEASFR_PetrifyingFlora",
                "MEASFR_Plant_Label",
                "MEASFR_Plant_Desc");
            LocalizeDef<ThingDef>(
                "MEASFR_PetrifyingFloraWild",
                "MEASFR_PlantWild_Label",
                "MEASFR_PlantWild_Desc");
            LocalizeDef<ResearchProjectDef>(
                "MEASFR_PetrifyingFloraCultivation",
                "MEASFR_Research_Cultivation_Label",
                "MEASFR_Research_Cultivation_Desc");
            LocalizeDef<ResearchProjectDef>(
                "MEASFR_ResonanceDeSolidification",
                "MEASFR_Research_Label",
                "MEASFR_Research_Desc");
            LocalizeDef<RecordDef>(
                "MEASFR_ExposureHistory",
                "MEASFR_Record_Label",
                "MEASFR_Record_Desc");
            IReadOnlyList<AsfrMaterialDef> allMaterials = DefDatabase<AsfrMaterialDef>.AllDefsListForReading;
            if (allMaterials != null)
            {
                for (int i = 0; i < allMaterials.Count; i++)
                {
                    AsfrMaterialDef mat = allMaterials[i];
                    if (mat != null && !string.IsNullOrEmpty(mat.labelKey))
                    {
                        mat.label = MindExpansionText.T(mat.labelKey);
                    }

                    if (mat != null && !string.IsNullOrEmpty(mat.descriptionKey))
                    {
                        mat.description = MindExpansionText.T(mat.descriptionKey);
                    }
                }
            }

            LocalizeTypedCatalystsAndRecipes();
            LocalizeRecipe(
                AsfrSolidificationRules.CatalystGeneralRecipeDefName,
                "MEASFR_Recipe_CatalystGeneral_Label",
                "MEASFR_Recipe_CatalystGeneral_Desc",
                "MEASFR_Recipe_CatalystGeneral_Job");
            LocalizeRecipe(
                AsfrSolidificationRules.CatalystRefinedGeneralRecipeDefName,
                "MEASFR_Recipe_CatalystRefinedGeneral_Label",
                "MEASFR_Recipe_CatalystRefinedGeneral_Desc",
                "MEASFR_Recipe_CatalystRefinedGeneral_Job");
            LocalizeRecipe(
                "MEASFR_ResonanceAntidoteRecipe",
                "MEASFR_Recipe_Antidote_Label",
                "MEASFR_Recipe_Antidote_Desc",
                "MEASFR_Recipe_Antidote_Job");
            LocalizeRecipe(
                "MEASFR_AdministerResonanceAntidote",
                "MEASFR_Recipe_Surgery_Label",
                "MEASFR_Recipe_Surgery_Desc",
                "MEASFR_Recipe_Surgery_Job");

            IncidentDef wildIncident = DefDatabase<IncidentDef>.GetNamedSilentFail(
                AsfrSolidificationRules.WildSproutIncidentDefName);
            if (wildIncident != null)
            {
                wildIncident.label = MindExpansionText.T("MEASFR_Incident_WildFlora_Label");
                wildIncident.letterLabel = MindExpansionText.T("MEASFR_Incident_WildFlora_LetterLabel");
                wildIncident.letterText = MindExpansionText.T("MEASFR_Incident_WildFlora_LetterText", 4);
            }

            JobDef provokeJob = DefDatabase<JobDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ProvokeFloraJobDefName);
            if (provokeJob != null)
            {
                provokeJob.reportString = MindExpansionText.T("MEASFR_Job_ProvokeFlora");
            }

            WorkGiverDef provokeWork = DefDatabase<WorkGiverDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ProvokeFloraWorkGiverDefName);
            if (provokeWork != null)
            {
                provokeWork.label = MindExpansionText.T("MEASFR_WorkGiver_ProvokeFlora_Label");
                provokeWork.verb = MindExpansionText.T("MEASFR_WorkGiver_ProvokeFlora_Verb");
                provokeWork.gerund = MindExpansionText.T("MEASFR_WorkGiver_ProvokeFlora_Gerund");
            }

            LocalizeDef<ThingDef>(
                AsfrSolidificationRules.DisplayStandDefName,
                "MEASFR_Building_DisplayStand_Label",
                "MEASFR_Building_DisplayStand_Desc");
            LocalizeDef<ThingDef>(
                AsfrSolidificationRules.LivingStatueDefName,
                "MEASFR_Statue_Base_Label",
                "MEASFR_Statue_Base_Desc");
            ThingCategoryDef statueCat = DefDatabase<ThingCategoryDef>.GetNamedSilentFail(
                AsfrSolidificationRules.LivingStatueCategoryDefName);
            if (statueCat != null)
            {
                statueCat.label = MindExpansionText.T("MEASFR_Category_LivingStatues_Label");
            }

            LocalizeJob(AsfrSolidificationRules.CarryToStandJobDefName, "MEASFR_Job_CarryToStand");
            LocalizeJob(AsfrSolidificationRules.CarryStatueToStandJobDefName, "MEASFR_Job_CarryStatueToStand");
            LocalizeJob(AsfrSolidificationRules.UnsealStatueJobDefName, "MEASFR_Job_UnsealStatue");
            LocalizeJob(AsfrSolidificationRules.AdministerAnimalCatalystJobDefName, "MEASFR_Job_AdministerAnimalCatalyst");
            LocalizeJob(AsfrSolidificationRules.ReclaimStatueJobDefName, "MEASFR_Job_ReclaimStatue");
            LocalizeJob(AsfrSolidificationRules.AdmireSealedJobDefName, "MEASFR_Job_AdmireSealed");
            LocalizeJob(AsfrSolidificationRules.WipeSealedJobDefName, "MEASFR_Job_WipeSealed");
            LocalizeDef<ThingDef>(
                AsfrRingRules.RingDefName,
                AsfrRingRules.RingLabelKey,
                AsfrRingRules.RingDescriptionKey);
            LocalizeJob(AsfrRingRules.RingJobDefName, AsfrRingRules.JobReport);
            LocalizeWorkGiver(
                AsfrSolidificationRules.CarryToStandWorkGiverDefName,
                "MEASFR_WorkGiver_CarryToStand_Label",
                "MEASFR_WorkGiver_CarryToStand_Verb",
                "MEASFR_WorkGiver_CarryToStand_Gerund");
            LocalizeWorkGiver(
                AsfrSolidificationRules.CarryStatueToStandWorkGiverDefName,
                "MEASFR_WorkGiver_CarryStatueToStand_Label",
                "MEASFR_WorkGiver_CarryStatueToStand_Verb",
                "MEASFR_WorkGiver_CarryStatueToStand_Gerund");
            LocalizeWorkGiver(
                AsfrSolidificationRules.UnsealStatueWorkGiverDefName,
                "MEASFR_WorkGiver_UnsealStatue_Label",
                "MEASFR_WorkGiver_UnsealStatue_Verb",
                "MEASFR_WorkGiver_UnsealStatue_Gerund");
            LocalizeWorkGiver(
                AsfrSolidificationRules.WipeSealedWorkGiverDefName,
                "MEASFR_WorkGiver_WipeSealed_Label",
                "MEASFR_WorkGiver_WipeSealed_Verb",
                "MEASFR_WorkGiver_WipeSealed_Gerund");

            ThoughtDef thought = DefDatabase<ThoughtDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ThoughtDefName);
            if (thought != null && thought.stages != null)
            {
                if (thought.stages.Count > 0)
                {
                    thought.stages[0].label = MindExpansionText.T("MEASFR_Thought_Stage0");
                    thought.stages[0].description = MindExpansionText.T("MEASFR_Thought_Stage0_Desc");
                }

                if (thought.stages.Count > 1)
                {
                    thought.stages[1].label = MindExpansionText.T("MEASFR_Thought_Stage1");
                    thought.stages[1].description = MindExpansionText.T("MEASFR_Thought_Stage1_Desc");
                }
            }
        }

        private static void LocalizeDef<T>(
            string defName,
            string labelKey,
            string descriptionKey) where T : Def
        {
            T def = DefDatabase<T>.GetNamedSilentFail(defName);
            if (def != null)
            {
                def.label = MindExpansionText.T(labelKey);
                def.description = MindExpansionText.T(descriptionKey);
            }
        }

        private static void LocalizeRecipe(
            string defName,
            string labelKey,
            string descriptionKey,
            string jobKey)
        {
            RecipeDef def = DefDatabase<RecipeDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                return;
            }

            def.label = MindExpansionText.T(labelKey);
            def.description = MindExpansionText.T(descriptionKey);
            def.jobString = MindExpansionText.T(jobKey);
        }

        private static void LocalizeTypedCatalystsAndRecipes()
        {
            string ingestCmd = MindExpansionText.T("MEASFR_Item_Catalyst_IngestCommand");
            string ingestRep = MindExpansionText.T("MEASFR_Item_Catalyst_IngestReport");

            for (int i = 0; i < AsfrSolidificationRules.MaterialDefNames.Length; i++)
            {
                string matDefName = AsfrSolidificationRules.MaterialDefNames[i];
                string matLabel = MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(matDefName));

                ThingDef vialDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.GetCatalystVialDefName(matDefName));
                if (vialDef != null)
                {
                    vialDef.label = MindExpansionText.T("MEASFR_Item_CatalystTyped_Label", matLabel);
                    vialDef.description = MindExpansionText.T("MEASFR_Item_CatalystTyped_Desc", matLabel);
                    if (vialDef.ingestible != null)
                    {
                        vialDef.ingestible.ingestCommandString = ingestCmd;
                        vialDef.ingestible.ingestReportString = ingestRep;
                    }
                }

                RecipeDef crude = DefDatabase<RecipeDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.GetCatalystRecipeDefName(matDefName, false));
                if (crude != null)
                {
                    crude.label = MindExpansionText.T("MEASFR_Recipe_CatalystTyped_Label", matLabel);
                    crude.description = MindExpansionText.T("MEASFR_Recipe_CatalystTyped_Desc", matLabel);
                    crude.jobString = MindExpansionText.T("MEASFR_Recipe_CatalystTyped_Job", matLabel);
                }

                RecipeDef refined = DefDatabase<RecipeDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.GetCatalystRecipeDefName(matDefName, true));
                if (refined != null)
                {
                    refined.label = MindExpansionText.T("MEASFR_Recipe_CatalystRefinedTyped_Label", matLabel);
                    refined.description = MindExpansionText.T("MEASFR_Recipe_CatalystRefinedTyped_Desc", matLabel);
                    refined.jobString = MindExpansionText.T("MEASFR_Recipe_CatalystRefinedTyped_Job", matLabel);
                }

                RecipeDef adminSurgery = DefDatabase<RecipeDef>.GetNamedSilentFail(
                    AsfrCatalystSurgeryRules.GetSurgeryRecipeDefName(matDefName));
                if (adminSurgery != null)
                {
                    adminSurgery.label = MindExpansionText.T("MEASFR_Recipe_AdministerCatalyst_Label", matLabel);
                    adminSurgery.description = MindExpansionText.T("MEASFR_Recipe_AdministerCatalyst_Desc", matLabel);
                    adminSurgery.jobString = MindExpansionText.T("MEASFR_Recipe_AdministerCatalyst_Job", matLabel);
                }
            }
        }

        private static void LocalizeJob(string defName, string reportKey)
        {
            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(defName);
            if (def != null)
            {
                def.reportString = MindExpansionText.T(reportKey);
            }
        }

        private static void LocalizeWorkGiver(string defName, string labelKey, string verbKey, string gerundKey)
        {
            WorkGiverDef def = DefDatabase<WorkGiverDef>.GetNamedSilentFail(defName);
            if (def != null)
            {
                def.label = MindExpansionText.T(labelKey);
                def.verb = MindExpansionText.T(verbKey);
                def.gerund = MindExpansionText.T(gerundKey);
            }
        }
    }
}
