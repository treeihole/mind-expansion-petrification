using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// 38-3A quest-reward entrance. Reward_ItemsStandard is a SHARED pool with
    /// non-quest callers (ancient complex room rewards, peace-talks triumph and
    /// direct quest-node generation), so it is intentionally NOT modified. Only the
    /// standard quest reward choice path Reward_Items.InitFromValue is decorated.
    ///
    /// When the item offer's own budget is at least 3000 and a 4% roll succeeds,
    /// the lance's 1500 market value is reserved from the budget passed to the
    /// vanilla pool; after vanilla generation this same Reward_Items receives the
    /// one physical Thing. The normal quest delivery (including transport pods)
    /// then carries it as part of the quest reward, never as a random drop pod.
    /// </summary>
    [HarmonyPatch(typeof(Reward_Items), nameof(Reward_Items.InitFromValue))]
    internal static class Patch_AsfrSteelificationLanceQuestReward
    {
        [HarmonyPrefix]
        private static void Prefix(
            Reward_Items __instance,
            ref float rewardValue,
            RewardsGeneratorParams parms,
            out bool __state)
        {
            __state = false;
            try
            {
                if (__instance == null)
                {
                    return;
                }

                ThingDef lanceDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                    AsfrSteelificationLanceRules.DefName);
                if (lanceDef == null)
                {
                    return;
                }

                bool disallowed = parms.disallowedThingDefs != null
                    && parms.disallowedThingDefs.Contains(lanceDef);
                if (!AsfrSteelificationLanceSourceRules.IsQuestRewardBudgetEligible(
                        rewardValue,
                        disallowed))
                {
                    return;
                }

                if (!AsfrSteelificationLanceSourceRules.ShouldInjectQuestReward(
                        rewardValue,
                        disallowed,
                        Rand.Value))
                {
                    return;
                }

                rewardValue = AsfrSteelificationLanceSourceRules.TrimQuestRewardBudget(rewardValue);
                __state = true;
            }
            catch (Exception ex)
            {
                __state = false;
                Log.Error("[ASFR] Steelification lance quest-reward prefix threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        [HarmonyPostfix]
        private static void Postfix(
            Reward_Items __instance,
            bool __state,
            ref float valueActuallyUsed)
        {
            if (!__state || __instance == null)
            {
                return;
            }

            try
            {
                ThingDef lanceDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                    AsfrSteelificationLanceRules.DefName);
                if (lanceDef == null)
                {
                    return;
                }

                Thing lance = ThingMaker.MakeThing(lanceDef, null);
                if (lance == null)
                {
                    return;
                }

                __instance.ItemsListForReading.Add(lance);
                // Keep the vanilla out-value in sync with the actual item list.
                valueActuallyUsed = __instance.TotalMarketValue;
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Steelification lance quest-reward postfix threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
