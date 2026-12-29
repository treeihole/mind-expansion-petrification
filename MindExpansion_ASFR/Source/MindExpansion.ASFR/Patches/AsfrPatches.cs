using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    [HarmonyPatch(typeof(ResearchProjectDef), nameof(ResearchProjectDef.PrerequisitesCompleted), MethodType.Getter)]
    internal static class Patch_AsfrResearchPrerequisites
    {
        [HarmonyPostfix]
        private static void Postfix(ResearchProjectDef __instance, ref bool __result)
        {
            if (__result
                || __instance == null
                || __instance.defName != AsfrSolidificationRules.ResearchDefName
                || __instance.prerequisites == null)
            {
                return;
            }

            for (int i = 0; i < __instance.prerequisites.Count; i++)
            {
                ResearchProjectDef prerequisite = __instance.prerequisites[i];
                if (prerequisite != null && prerequisite.IsFinished)
                {
                    __result = true;
                    return;
                }
            }
        }
    }

    [HarmonyPatch(typeof(Pawn), "Kill")]
    internal static class Patch_AsfrPawnKill
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn __instance)
        {
            if (__instance == null
                || !__instance.Dead
                || __instance.health == null
                || __instance.health.hediffSet == null)
            {
                return;
            }

            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(
                AsfrSolidificationRules.HediffDefName);
            if (def == null)
            {
                return;
            }

            Hediff found = __instance.health.hediffSet.GetFirstHediffOfDef(def, false);
            if (found != null)
            {
                __instance.health.RemoveHediff(found);
            }
        }
    }

    [HarmonyPatch(
        typeof(FloatMenuOptionProvider_Ingest),
        "GetSingleOptionFor",
        new[] { typeof(Thing), typeof(FloatMenuContext) })]
    internal static class Patch_AsfrCatalystIngestOption
    {
        [HarmonyPostfix]
        private static void Postfix(
            Thing clickedThing,
            FloatMenuContext context,
            ref FloatMenuOption __result)
        {
            if (__result == null
                || clickedThing == null
                || !AsfrSolidificationRules.IsCatalystVialDef(clickedThing.def))
            {
                return;
            }

            Pawn pawn = context != null ? context.FirstSelectedPawn : null;
            if (pawn == null)
            {
                return;
            }

            if (!AsfrCatalystSurgeryRules.CanHumanSelfDrinkCatalyst(pawn))
            {
                __result = null;
            }
        }
    }

    [HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob))]
    internal static class Patch_AsfrCatalystIngestStartJob
    {
        private static readonly FieldInfo PawnField = AccessTools.Field(
            typeof(Pawn_JobTracker),
            "pawn");

        [HarmonyPrefix]
        private static bool Prefix(Pawn_JobTracker __instance, Job newJob)
        {
            if (__instance == null
                || newJob == null
                || newJob.def != JobDefOf.Ingest)
            {
                return true;
            }

            Thing target = newJob.targetA.Thing;
            if (target == null)
            {
                target = newJob.targetB.Thing;
            }

            if (target == null)
            {
                target = newJob.targetC.Thing;
            }

            if (target == null
                || !AsfrSolidificationRules.IsCatalystVialDef(target.def))
            {
                return true;
            }

            Pawn pawn = PawnField != null
                ? PawnField.GetValue(__instance) as Pawn
                : null;
            if (pawn == null)
            {
                return true;
            }

            if (!newJob.playerForced)
            {
                return false;
            }

            if (!AsfrCatalystSurgeryRules.CanHumanSelfDrinkCatalyst(pawn))
            {
                Messages.Message(
                    MindExpansionText.T("MEASFR_Catalyst_NotEligible"),
                    MessageTypeDefOf.RejectInput,
                    false);
                return false;
            }

            return true;
        }
    }

    [HarmonyPatch(
        typeof(FoodUtility),
        "WillEat",
        new[] { typeof(Pawn), typeof(ThingDef), typeof(Pawn), typeof(bool), typeof(bool) })]
    internal static class Patch_AsfrCatalystIsNotFood
    {
        [HarmonyPostfix]
        private static void Postfix(ThingDef food, ref bool __result)
        {
            if (__result && AsfrSolidificationRules.IsCatalystVialDef(food))
            {
                __result = false;
            }
        }
    }

    /// <summary>
    /// Prevents growing zones from automatically dispatching harvesters into armed petrifying flora
    /// or flora covered by an armed neighbor.
    /// </summary>
    [HarmonyPatch(typeof(WorkGiver_GrowerHarvest), nameof(WorkGiver_GrowerHarvest.HasJobOnCell))]
    internal static class Patch_AsfrGrowerHarvestGuard
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn pawn, IntVec3 c, bool forced, ref bool __result)
        {
            if (!__result || pawn == null || pawn.Map == null)
            {
                return;
            }

            Plant plant = c.GetPlant(pawn.Map);
            if (plant == null || !AsfrSolidificationRules.IsPetrifyingFloraDef(plant.def))
            {
                return;
            }

            Comp_AsfrPetrifyingFlora comp = plant.GetComp<Comp_AsfrPetrifyingFlora>();
            if (comp != null && !comp.IsSafeToHarvestNow)
            {
                __result = false;
            }
        }
    }

    /// <summary>
    /// Enforces the safe harvest window for manual Harvest designations on petrifying flora.
    /// </summary>
    [HarmonyPatch(typeof(WorkGiver_PlantsCut), nameof(WorkGiver_PlantsCut.JobOnThing))]
    internal static class Patch_AsfrPlantsHarvestGuard
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn pawn, Thing t, bool forced, ref Job __result)
        {
            if (t == null || t.Map == null || !AsfrSolidificationRules.IsPetrifyingFloraDef(t.def))
            {
                return true;
            }

            Designation harvestDes = t.Map.designationManager != null
                ? t.Map.designationManager.DesignationOn(t, DesignationDefOf.HarvestPlant)
                : null;
            if (harvestDes == null)
            {
                return true;
            }

            Comp_AsfrPetrifyingFlora comp = t.TryGetComp<Comp_AsfrPetrifyingFlora>();
            if (comp != null && !comp.IsSafeToHarvestNow)
            {
                if (forced)
                {
                    string reasonKey = comp.IsArmed
                        ? "MEASFR_Harvest_BlockedArmed"
                        : "MEASFR_Harvest_BlockedNeighbor";
                    JobFailReason.Is(MindExpansionText.T(reasonKey));
                }

                __result = null;
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Prevents the Harvest designator from blindly queueing armed petrifying flora,
    /// giving an explicit reason why a safe window is required first.
    /// </summary>
    [HarmonyPatch(typeof(Designator_PlantsHarvest), nameof(Designator_PlantsHarvest.CanDesignateThing))]
    internal static class Patch_AsfrDesignatorHarvestGuard
    {
        [HarmonyPostfix]
        private static void Postfix(Thing t, ref AcceptanceReport __result)
        {
            if (!__result.Accepted || t == null || !AsfrSolidificationRules.IsPetrifyingFloraDef(t.def))
            {
                return;
            }

            Comp_AsfrPetrifyingFlora comp = t.TryGetComp<Comp_AsfrPetrifyingFlora>();
            if (comp != null && !comp.IsSafeToHarvestNow)
            {
                string reasonKey = comp.IsArmed
                    ? "MEASFR_Harvest_BlockedArmed"
                    : "MEASFR_Harvest_BlockedNeighbor";
                __result = new AcceptanceReport(MindExpansionText.T(reasonKey));
            }
        }
    }

    /// <summary>
    /// If a petrifying flora's safe harvest window expires while a harvester is approaching or working,
    /// cleanly abort the harvest job instead of letting the harvester stay unaware inside an armed patch.
    /// </summary>
    [HarmonyPatch(typeof(JobDriver_PlantWork), "MakeNewToils")]
    internal static class Patch_AsfrPlantHarvestRuntimeGuard
    {
        [HarmonyPostfix]
        private static IEnumerable<Toil> Postfix(IEnumerable<Toil> __result, JobDriver_PlantWork __instance)
        {
            bool isHarvest = __instance is JobDriver_PlantHarvest;
            foreach (Toil toil in __result)
            {
                if (isHarvest && toil != null)
                {
                    JobDriver_PlantWork driver = __instance;
                    toil.AddFailCondition(delegate
                    {
                        Thing target = driver != null && driver.job != null
                            ? driver.job.targetA.Thing
                            : null;
                        if (target == null || !AsfrSolidificationRules.IsPetrifyingFloraDef(target.def))
                        {
                            return false;
                        }

                        Comp_AsfrPetrifyingFlora comp = target.TryGetComp<Comp_AsfrPetrifyingFlora>();
                        return comp != null && !comp.IsSafeToHarvestNow;
                    });
                }

                yield return toil;
            }
        }
    }

    /// <summary>
    /// Ensures legacy M2 growing zones assigned to MEASFR_PetrifyingFlora do not sow new plants
    /// until MEASFR_PetrifyingFloraCultivation is researched, while preserving existing plants.
    /// </summary>
    [HarmonyPatch(typeof(WorkGiver_GrowerSow), nameof(WorkGiver_GrowerSow.JobOnCell))]
    internal static class Patch_AsfrGrowerSowResearchGuard
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn pawn, IntVec3 c, ref Job __result)
        {
            if (pawn == null || pawn.Map == null)
            {
                return true;
            }

            ThingDef wanted = WorkGiver_Grower.CalculateWantedPlantDef(c, pawn.Map);
            if (wanted == null)
            {
                return true;
            }

            if (AsfrSolidificationRules.IsPetrifyingFloraDef(wanted))
            {
                __result = null;
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Shows a clear transition note on legacy M2/M3 growing zones still assigned to
    /// MEASFR_PetrifyingFlora now that artificial cultivation is cancelled.
    /// </summary>
    [HarmonyPatch(typeof(Zone_Growing), nameof(Zone_Growing.GetInspectString))]
    internal static class Patch_AsfrGrowingZoneTransitionHint
    {
        [HarmonyPostfix]
        private static void Postfix(Zone_Growing __instance, ref string __result)
        {
            if (__instance == null)
            {
                return;
            }

            ThingDef plantDef = __instance.GetPlantDefToGrow();
            if (plantDef == null || !AsfrSolidificationRules.IsPetrifyingFloraDef(plantDef))
            {
                return;
            }

            string hint = MindExpansionText.T("MEASFR_Zone_LockedCultivation");
            if (string.IsNullOrEmpty(__result))
            {
                __result = hint;
            }
            else
            {
                __result = __result + "\n" + hint;
            }
        }
    }

    /// <summary>
    /// Hides the deprecated cultivation research project from the Research Tree while
    /// keeping its Def intact so legacy saves load without missing-reference errors.
    /// </summary>
    [HarmonyPatch(typeof(MainTabWindow_Research), "get_VisibleResearchProjects")]
    internal static class Patch_AsfrHideDeprecatedCultivationResearch
    {
        [HarmonyPostfix]
        private static void Postfix(List<ResearchProjectDef> __result)
        {
            if (__result == null || __result.Count == 0)
            {
                return;
            }

            for (int i = __result.Count - 1; i >= 0; i--)
            {
                ResearchProjectDef def = __result[i];
                if (def != null && def.defName == AsfrSolidificationRules.CultivationResearchDefName)
                {
                    __result.RemoveAt(i);
                }
            }
        }
    }

    [HarmonyPatch(typeof(ResearchProjectDef), "get_CanStartNow")]
    internal static class Patch_AsfrBlockDeprecatedCultivationStart
    {
        [HarmonyPostfix]
        private static void Postfix(ResearchProjectDef __instance, ref bool __result)
        {
            if (__result
                && __instance != null
                && __instance.defName == AsfrSolidificationRules.CultivationResearchDefName)
            {
                __result = false;
            }
        }
    }

    /// <summary>
    /// Tracks completed harvests on wild petrifying flora so harvest exhaustion count
    /// persists accurately and interrupted harvests never double-drop or consume charges.
    /// </summary>
    [HarmonyPatch(typeof(Plant), nameof(Plant.PlantCollected))]
    internal static class Patch_AsfrFloraHarvestExhaustion
    {
        [HarmonyPostfix]
        private static void Postfix(Plant __instance)
        {
            if (__instance == null || !AsfrSolidificationRules.IsPetrifyingFloraDef(__instance.def))
            {
                return;
            }

            Comp_AsfrPetrifyingFlora comp = __instance.GetComp<Comp_AsfrPetrifyingFlora>();
            if (comp != null)
            {
                comp.NotifyHarvestCompleted();
            }
        }
    }

    /// <summary>
    /// Refreshes colonist bar / character card portraits immediately when hats, helmets,
    /// or eyewear are equipped or removed on a solidified pawn.
    /// </summary>
    [HarmonyPatch(typeof(Pawn_ApparelTracker), nameof(Pawn_ApparelTracker.Notify_ApparelAdded))]
    internal static class Patch_AsfrApparelAddedPortraitRefresh
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn_ApparelTracker __instance)
        {
            if (__instance == null || __instance.pawn == null || Scribe.mode != LoadSaveMode.Inactive)
            {
                return;
            }

            Hediff_AsfrSolidification existing;
            if (AsfrApi.TryGet(__instance.pawn, out existing) && UnityData.IsInMainThread)
            {
                PortraitsCache.SetDirty(__instance.pawn);
            }
        }
    }

    [HarmonyPatch(typeof(Pawn_ApparelTracker), nameof(Pawn_ApparelTracker.Notify_ApparelRemoved))]
    internal static class Patch_AsfrApparelRemovedPortraitRefresh
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn_ApparelTracker __instance)
        {
            if (__instance == null || __instance.pawn == null || Scribe.mode != LoadSaveMode.Inactive)
            {
                return;
            }

            Hediff_AsfrSolidification existing;
            if (AsfrApi.TryGet(__instance.pawn, out existing) && UnityData.IsInMainThread)
            {
                PortraitsCache.SetDirty(__instance.pawn);
            }
        }
    }

    /// <summary>
    /// Freezes explicitly designated biological/comfort needs (Food, Rest, Joy, Beauty)
    /// strictly at 100% fully sealed state (never at 99% or during recovery).
    /// Mood, Core psychology, RJW, and third-party needs remain unfrozen.
    /// </summary>
    [HarmonyPatch(typeof(Need), "get_IsFrozen")]
    internal static class Patch_AsfrFreezeSealedNeeds
    {
        private static readonly FieldInfo NeedPawnField = AccessTools.Field(typeof(Need), "pawn");

        [HarmonyPostfix]
        private static void Postfix(Need __instance, ref bool __result)
        {
            if (__result || __instance == null || NeedPawnField == null)
            {
                return;
            }

            if (!(__instance is Need_Food
                || __instance is Need_Rest
                || __instance is Need_Joy
                || __instance is Need_Beauty))
            {
                return;
            }

            Pawn pawn = NeedPawnField.GetValue(__instance) as Pawn;
            if (pawn != null && AsfrApi.IsFullySealed(pawn))
            {
                __result = true;
            }
        }
    }

    [HarmonyPatch(typeof(Need_Food), "get_IsFrozen")]
    internal static class Patch_AsfrFreezeSealedFoodNeed
    {
        private static readonly FieldInfo NeedPawnField = AccessTools.Field(typeof(Need), "pawn");

        [HarmonyPostfix]
        private static void Postfix(Need_Food __instance, ref bool __result)
        {
            if (__result || __instance == null || NeedPawnField == null)
            {
                return;
            }

            Pawn pawn = NeedPawnField.GetValue(__instance) as Pawn;
            if (pawn != null && AsfrApi.IsFullySealed(pawn))
            {
                __result = true;
            }
        }
    }

    /// <summary>
    /// Visually displays a fully sealed pawn upright ONLY while explicitly mounted on a
    /// Building_AsfrDisplayStand, without globally cancelling Downed or altering health/AI.
    /// </summary>
    [HarmonyPatch(typeof(PawnRenderer), nameof(PawnRenderer.BodyAngle))]
    internal static class Patch_AsfrDisplayBodyAngle
    {
        private static readonly FieldInfo RendererPawnField = AccessTools.Field(typeof(PawnRenderer), "pawn");

        [HarmonyPostfix]
        private static void Postfix(PawnRenderer __instance, ref float __result)
        {
            if (__instance == null || RendererPawnField == null)
            {
                return;
            }

            Pawn pawn = RendererPawnField.GetValue(__instance) as Pawn;
            if (pawn != null
                && (Building_AsfrDisplayStand.IsPawnDisplayedOnStand(pawn)
                    || pawn.ParentHolder is Thing_AsfrLivingStatue))
            {
                __result = 0f;
            }
        }
    }

    [HarmonyPatch(typeof(PawnRenderer), nameof(PawnRenderer.LayingFacing))]
    internal static class Patch_AsfrDisplayFacing
    {
        private static readonly FieldInfo RendererPawnField = AccessTools.Field(typeof(PawnRenderer), "pawn");

        [HarmonyPostfix]
        private static void Postfix(PawnRenderer __instance, ref Rot4 __result)
        {
            if (__instance == null || RendererPawnField == null)
            {
                return;
            }

            Pawn pawn = RendererPawnField.GetValue(__instance) as Pawn;
            if (pawn != null)
            {
                Thing_AsfrLivingStatue statue = pawn.ParentHolder as Thing_AsfrLivingStatue;
                if (statue != null)
                {
                    __result = statue.Rotation;
                    return;
                }

                Building_AsfrDisplayStand stand;
                if (Building_AsfrDisplayStand.TryGetStandForPawn(pawn, out stand))
                {
                    __result = pawn.Rotation.IsValid ? pawn.Rotation : Rot4.South;
                }
            }
        }
    }

    [HarmonyPatch(typeof(PawnRenderer), "GetDrawParms")]
    internal static class Patch_AsfrDisplayDrawParms
    {
        private static readonly FieldInfo RendererPawnField = AccessTools.Field(typeof(PawnRenderer), "pawn");

        [HarmonyPostfix]
        private static void Postfix(PawnRenderer __instance, ref PawnDrawParms __result)
        {
            if (__instance == null || RendererPawnField == null)
            {
                return;
            }

            Pawn pawn = RendererPawnField.GetValue(__instance) as Pawn;
            if (pawn != null)
            {
                Thing_AsfrLivingStatue statue = pawn.ParentHolder as Thing_AsfrLivingStatue;
                if (statue != null)
                {
                    __result.posture = PawnPosture.Standing;
                    __result.facing = statue.Rotation;
                    __result.tint = UnityEngine.Color.white;
                    return;
                }

                Building_AsfrDisplayStand stand;
                if (Building_AsfrDisplayStand.TryGetStandForPawn(pawn, out stand))
                {
                    __result.posture = PawnPosture.Standing;
                    __result.facing = pawn.Rotation.IsValid ? pawn.Rotation : Rot4.South;
                }
            }
        }
    }

    // PortraitParams rotates downed pawns independently of the map's BodyAngle.
    // Use the portrait-only override, preserving explicit requests and the real health state.
    [HarmonyPatch(typeof(PortraitsCache), nameof(PortraitsCache.Get))]
    internal static class Patch_AsfrMountedPortrait
    {
        [HarmonyPrefix]
        private static void Prefix(Pawn pawn, ref PawnHealthState? healthStateOverride)
        {
            if (!healthStateOverride.HasValue && pawn != null && !pawn.Dead && pawn.Downed
                && (Building_AsfrDisplayStand.IsPawnDisplayedOnStand(pawn)
                    || pawn.ParentHolder is Thing_AsfrLivingStatue))
            {
                healthStateOverride = PawnHealthState.Mobile;
            }
        }
    }

    // The alert and the rescue work giver have different entry points in RimWorld 1.6.
    [HarmonyPatch(typeof(Alert_ColonistNeedsRescuing), nameof(Alert_ColonistNeedsRescuing.NeedsRescue))]
    internal static class Patch_AsfrDisplayRescueAlert
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn __0, ref bool __result)
        {
            if (__result
                && (AsfrAnimalRules.IsSealedAnimalWaitingForMaterialization(__0)
                    || __0 != null && Thing_AsfrLivingStatue.IsPawnMaterialized(__0)
                    || Patch_AsfrDisplayStandAutoRescueGuard.SafeToLeaveDisplayed(__0)))
            {
                __result = false;
            }
        }
    }

    [HarmonyPatch(typeof(HealthAIUtility), nameof(HealthAIUtility.CanRescueNow))]
    internal static class Patch_AsfrDisplayStandAutoRescueGuard
    {
        internal static bool SafeToLeaveDisplayed(Pawn patient)
        {
            return patient != null && !patient.Dead
                && Building_AsfrDisplayStand.IsPawnDisplayedOnStand(patient)
                && !patient.IsBurning()
                && patient.health.hediffSet.BleedRateTotal <= 0f
                && !HealthAIUtility.ShouldHaveSurgeryDoneNow(patient)
                && !HealthAIUtility.ShouldBeTendedNowByPlayerUrgent(patient);
        }

        [HarmonyPostfix]
        private static void Postfix(Pawn patient, bool forced, ref bool __result)
        {
            if (__result
                && !forced
                && (AsfrAnimalRules.IsSealedAnimalWaitingForMaterialization(patient)
                    || SafeToLeaveDisplayed(patient)))
            {
                __result = false;
            }
        }
    }

    /// <summary>
    /// Settles a real RescueCompleted experience ONLY when RestUtility.TuckIntoBed completes
    /// with rescued == true (never on job assignment or interrupted carry).
    /// </summary>
    [HarmonyPatch(typeof(RestUtility), nameof(RestUtility.TuckIntoBed))]
    internal static class Patch_AsfrRescueCompleted
    {
        [HarmonyPostfix]
        private static void Postfix(Building_Bed bed, Pawn taker, Pawn takee, bool rescued)
        {
            if (!rescued || taker == null || takee == null || taker == takee)
            {
                return;
            }

            Hediff_AsfrSolidification existing;
            if (!AsfrApi.TryGet(takee, out existing))
            {
                return;
            }

            Comp_AsfrSocialExperience social = takee.GetComp<Comp_AsfrSocialExperience>();
            if (social != null)
            {
                Room room = bed != null ? bed.GetRoom() : takee.GetRoom();
                social.RecordExperience(taker, AsfrVisitKind.RescueCompleted, room);
            }
        }
    }

    /// <summary>
    /// Applies real, traceable post-unseal social interaction weight differences toward actual
    /// visitors/caretakers/rescuers without altering vanilla eligibility or movement.
    /// </summary>
    [HarmonyPatch(typeof(InteractionWorker_Chitchat), nameof(InteractionWorker_Chitchat.RandomSelectionWeight))]
    internal static class Patch_AsfrChitchatSocialWeight
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn initiator, Pawn recipient, ref float __result)
        {
            if (__result <= 0f || initiator == null || recipient == null)
            {
                return;
            }

            Comp_AsfrSocialExperience social = initiator.GetComp<Comp_AsfrSocialExperience>();
            if (social == null)
            {
                return;
            }

            string _;
            float factor = social.GetChitchatWeightFactor(recipient, out _);
            if (factor != 1f)
            {
                __result *= factor;
            }
        }
    }

    /// <summary>
    /// Adds the displayed statue's vanilla-aligned material beauty contribution to its display stand.
    /// </summary>
    [HarmonyPatch(typeof(StatWorker), nameof(StatWorker.GetValueUnfinalized))]
    internal static class Patch_AsfrDisplayStandBeauty
    {
        private static readonly FieldInfo StatField = AccessTools.Field(typeof(StatWorker), "stat");

        [HarmonyPostfix]
        private static void Postfix(StatWorker __instance, StatRequest req, ref float __result)
        {
            if (__instance == null || StatField == null || !req.HasThing)
            {
                return;
            }

            Building_AsfrDisplayStand stand = req.Thing as Building_AsfrDisplayStand;
            if (stand != null && stand.HasDisplayedSealedPawn && !stand.HasDisplayedStatue)
            {
                StatDef stat = StatField.GetValue(__instance) as StatDef;
                if (stat == StatDefOf.Beauty)
                {
                    __result += stand.GetDisplayedBeautyBonus();
                }

                return;
            }

            Thing_AsfrLivingStatue statue = req.Thing as Thing_AsfrLivingStatue;
            if (statue != null && statue.HasInnerPawn)
            {
                StatDef stat = StatField.GetValue(__instance) as StatDef;
                if (stat == StatDefOf.Beauty)
                {
                    __result = statue.GetMaterialBeautyValue();
                }
                else if (stat == StatDefOf.Mass)
                {
                    __result = statue.EffectiveMass;
                }
                else if (stat == StatDefOf.MarketValue || stat == StatDefOf.MarketValueIgnoreHp)
                {
                    __result = AsfrStatueValueRules.GetUnfinalizedMarketValue(statue);
                }
            }
            else if (statue != null)
            {
                StatDef stat = StatField.GetValue(__instance) as StatDef;
                if (stat == StatDefOf.Mass)
                {
                    __result = statue.EffectiveMass;
                }
            }
        }
    }

    /// <summary>
    /// Aligns the InfoCard Mass explanation with the per-instance material mass
    /// without modifying the shared ThingDef's BaseMass.
    /// </summary>
    [HarmonyPatch(typeof(StatWorker), nameof(StatWorker.GetExplanationUnfinalized))]
    internal static class Patch_AsfrStatueMassExplanation
    {
        private static readonly FieldInfo StatField = AccessTools.Field(typeof(StatWorker), "stat");

        [HarmonyPrefix]
        private static bool Prefix(StatWorker __instance, StatRequest req, ref string __result)
        {
            if (__instance == null || StatField == null || !req.HasThing)
            {
                return true;
            }

            Thing_AsfrLivingStatue statue = req.Thing as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return true;
            }

            StatDef stat = StatField.GetValue(__instance) as StatDef;
            if (stat != StatDefOf.Mass)
            {
                return true;
            }

            string matLabel = MindExpansionText.T(
                AsfrSolidificationRules.MaterialLabelKey(statue.MaterialDefName));
            __result = MindExpansionText.T(
                "MEASFR_Stat_MassBreakdown",
                matLabel,
                statue.EffectiveMass.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
            return false;
        }
    }

    /// <summary>
    /// Excludes Pawns materialized inside a Thing_AsfrLivingStatue from MapPawns.AllPawnsUnspawned
    /// so ColonistBar, Work/Schedule/Assign tabs, WealthPawns, and live-colonist event pickers
    /// treat the statue cleanly as an inanimate item while ordinary wounded/downed colonists
    /// keep 100% vanilla UI and alerts.
    /// </summary>
    [HarmonyPatch(typeof(MapPawns), "get_AllPawnsUnspawned")]
    internal static class Patch_AsfrExcludeMaterializedFromMapPawns
    {
        [HarmonyPostfix]
        private static void Postfix(List<Pawn> __result)
        {
            if (__result == null || __result.Count == 0)
            {
                return;
            }

            for (int i = __result.Count - 1; i >= 0; i--)
            {
                Pawn p = __result[i];
                if (p != null && p.ParentHolder is Thing_AsfrLivingStatue)
                {
                    __result.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>
    /// Prevents WealthWatcher.CalculateWealthItems from recursing into Thing_AsfrLivingStatue
    /// and double-counting the sealed Pawn's worn gear on top of the statue's MarketValue.
    /// </summary>
    [HarmonyPatch(typeof(WealthWatcher), "WealthItemsFilter")]
    internal static class Patch_AsfrWealthExcludeStatueInner
    {
        [HarmonyPostfix]
        private static void Postfix(IThingHolder x, ref bool __result)
        {
            if (__result && x is Thing_AsfrLivingStatue)
            {
                __result = false;
            }
        }
    }

    /// <summary>
    /// Defensive WorldPawnGC protection: guarantees any Pawn materialized inside a
    /// Thing_AsfrLivingStatue (whether on a map, in RecoveryCustody, or in off-map
    /// WorldComponent_AsfrCustody) can never be garbage-collected by WorldPawnGC.
    /// </summary>
    [HarmonyPatch(typeof(RimWorld.Planet.WorldPawnGC), "GetCriticalPawnReason")]
    internal static class Patch_AsfrWorldPawnGCProtect
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn pawn, ref string __result)
        {
            if (!string.IsNullOrEmpty(__result) || pawn == null)
            {
                return;
            }

            if (Thing_AsfrLivingStatue.IsPawnMaterialized(pawn)
                || IsHeldInsideLivingStatueChain(pawn)
                || (WorldComponent_AsfrCustody.Current != null && WorldComponent_AsfrCustody.Current.ContainsPawn(pawn)))
            {
                __result = "ASFR_LivingStatue";
            }
        }

        private static bool IsHeldInsideLivingStatueChain(Thing thing)
        {
            IThingHolder holder = thing != null ? thing.ParentHolder : null;
            int guard = 0;
            while (holder != null && guard++ < 12)
            {
                Thing_AsfrLivingStatue statue = holder as Thing_AsfrLivingStatue;
                if (statue != null && !statue.Destroyed)
                {
                    return true;
                }

                holder = holder.ParentHolder;
            }

            return false;
        }
    }

    /// <summary>
    /// Alpha.3 Task C: suppresses vanilla CleanupCurrentJob's premature TryDropCarriedThing
    /// during the exact TryAcceptPawn EndCurrentJob/DeSpawn scope so the carried thing enters
    /// the persistent AsfrGearRelease ledger (respecting questTags, destroyOnDrop, display-stand
    /// avoidance, and Pending retry on no-drop-cell).
    /// </summary>
    [HarmonyPatch(
        typeof(Pawn_CarryTracker),
        nameof(Pawn_CarryTracker.TryDropCarriedThing),
        new[] { typeof(IntVec3), typeof(ThingPlaceMode), typeof(Thing), typeof(System.Action<Thing, int>) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out, ArgumentType.Normal })]
    internal static class Patch_AsfrSuppressCarryDropWhole
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn_CarryTracker __instance, out Thing resultingThing, ref bool __result)
        {
            resultingThing = null;
            if (__instance != null
                && AsfrGearRelease.ShouldDeferCarryDropToStatueLedger(__instance.pawn))
            {
                __result = false;
                return false;
            }

            return true;
        }
    }

    [HarmonyPatch(
        typeof(Pawn_CarryTracker),
        nameof(Pawn_CarryTracker.TryDropCarriedThing),
        new[] { typeof(IntVec3), typeof(int), typeof(ThingPlaceMode), typeof(Thing), typeof(System.Action<Thing, int>) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out, ArgumentType.Normal })]
    internal static class Patch_AsfrSuppressCarryDropCount
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn_CarryTracker __instance, out Thing resultingThing, ref bool __result)
        {
            resultingThing = null;
            if (__instance != null
                && AsfrGearRelease.ShouldDeferCarryDropToStatueLedger(__instance.pawn))
            {
                __result = false;
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Preserves legacy overlapped saves (such as a wall + display stand saved on the same cell
    /// before isEdifice=true was restored) during Map.FinalizeLoading without refunding/destroying
    /// either building, while new runtime placements still enforce standard edifice rejection.
    /// </summary>
    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.SpawnBuildingAsPossible))]
    internal static class Patch_AsfrPreserveLegacyOverlapOnLoad
    {
        [HarmonyPrefix]
        private static bool Prefix(Building building, Map map, bool respawningAfterLoad)
        {
            if (!respawningAfterLoad || building == null || map == null || !building.OccupiedRect().InBounds(map))
            {
                return true;
            }

            bool buildingIsStand = building is Building_AsfrDisplayStand;
            bool hasStandOverlap = false;
            foreach (IntVec3 c in building.OccupiedRect())
            {
                List<Thing> things = c.GetThingList(map);
                for (int i = 0; i < things.Count; i++)
                {
                    Thing existing = things[i];
                    if (existing == null || existing == building) continue;
                    if (GenSpawn.SpawningWipes(building.def, existing.def))
                    {
                        if (buildingIsStand || existing is Building_AsfrDisplayStand)
                        {
                            hasStandOverlap = true;
                        }
                        else
                        {
                            return true;
                        }
                    }
                }
            }

            if (!hasStandOverlap)
            {
                return true;
            }

            // SpawnSetup directly without WipeExistingThings so both the legacy overlapped
            // wall and display stand survive load intact, and the wall keeps its EdificeGrid slot.
            building.SpawnSetup(map, true);
            return false;
        }
    }

    /// <summary>
    /// Re-registers non-overlapped Building_AsfrDisplayStand instances into Map.edificeGrid
    /// after Map.FinalizeLoading has spawned all buildings, preserving legacy overlapped walls
    /// without destroying either building.
    /// </summary>
    [HarmonyPatch(typeof(Map), nameof(Map.FinalizeLoading))]
    internal static class Patch_AsfrFinalizeDisplayStandEdifice
    {
        [HarmonyPostfix]
        private static void Postfix(Map __instance)
        {
            if (__instance == null || __instance.edificeGrid == null)
            {
                return;
            }

            IReadOnlyList<Building_AsfrDisplayStand> stands = Building_AsfrDisplayStand.GetStandsOnMap(__instance);
            for (int i = 0; i < stands.Count; i++)
            {
                Building_AsfrDisplayStand stand = stands[i];
                if (stand != null
                    && stand.Spawned
                    && stand.def != null
                    && stand.def.building != null
                    && stand.def.building.isEdifice
                    && stand.Position.InBounds(__instance)
                    && __instance.edificeGrid[stand.Position] == null)
                {
                    __instance.edificeGrid.Register(stand);
                }
            }
        }
    }

    /// <summary>
    /// Plan B safety net for display-stand storage: skips automatic hauling (!forced) of a
    /// living statue registered on a display stand unless a strictly higher-priority storage
    /// (above Important, e.g. Critical) is available. Manual haul commands (forced=true) are
    /// always preserved.
    /// </summary>
    [HarmonyPatch(typeof(HaulAIUtility), nameof(HaulAIUtility.PawnCanAutomaticallyHaulFast))]
    internal static class Patch_AsfrDisplayStandAutoHaulGuard
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn p, Thing t, bool forced, ref bool __result)
        {
            if (!__result || forced)
            {
                return;
            }

            Thing_AsfrLivingStatue statue = t as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return;
            }

            Building_AsfrDisplayStand stand;
            if (!Building_AsfrDisplayStand.TryGetStandForStatue(statue, out stand) || stand == null)
            {
                return;
            }

            if (!Building_AsfrDisplayStand.HasStrictlyHigherPriorityStorageFor(statue, stand, p))
            {
                __result = false;
            }
        }
    }
}
