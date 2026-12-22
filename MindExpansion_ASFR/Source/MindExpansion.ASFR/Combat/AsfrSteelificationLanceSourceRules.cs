using System;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// The 38-3A item is deliberately NOT tagged with Artifact, RewardStandard*,
    /// ApparelUtility or any other shared stock/reward category. Its only normal
    /// entrances are:
    ///   1. two explicit exotic trader kinds (vanilla SingleDef stock generators);
    ///   2. one explicit option inside MapGen_AncientTempleContents;
    ///   3. a postfix on the standard quest Reward_Items.InitFromValue path.
    /// The pure helpers below hold the rarity/budget rules so offline tests can
    /// exercise every boundary without loading RimWorld.
    /// </summary>
    public static class AsfrSteelificationLanceSourceRules
    {
        public const string CaravanExoticTraderDefName = "Caravan_Outlander_Exotic";
        public const string OrbitalExoticTraderDefName = "Orbital_Exotic";
        public const string AncientTempleThingSetDefName = "MapGen_AncientTempleContents";

        // StockGenerator_SingleDef rolls uniformly over IntRange(min..max);
        // non-positive rolls yield no Thing. -24~1 therefore has 26 equally
        // likely outcomes and one of them (1) yields exactly one lance.
        public const string CaravanExoticCountRange = "-24~1";
        public const string OrbitalExoticCountRange = "-24~1";
        public const float TradeAppearanceChance = 1f / 26f;

        // The ancient-temple option is a 4% ThingSetMaker_Sum chance, once per
        // generated temple content set. No trade tag or Artifacts category is used.
        public const float TempleOptionChance = 0.04f;

        // Standard quest reward item offers only. The gun is added to a reward
        // offer only when its own item budget is at least twice its 1500 value,
        // at a 4% roll; its value is then reserved from that budget before the
        // vanilla Reward_ItemsStandard pool fills the remainder.
        public const float QuestRewardChance = 0.04f;
        public const float QuestRewardMinimumBudget = 3000f;
        public const float QuestRewardReservedValue = AsfrSteelificationLanceRules.MarketValue;

        public static bool ShouldOfferTempleLance(float roll01)
        {
            return !float.IsNaN(roll01)
                && !float.IsInfinity(roll01)
                && roll01 >= 0f
                && roll01 < TempleOptionChance;
        }

        public static bool IsQuestRewardBudgetEligible(
            float rewardBudget,
            bool itemIsDisallowed)
        {
            if (itemIsDisallowed)
            {
                return false;
            }

            if (float.IsNaN(rewardBudget)
                || float.IsInfinity(rewardBudget)
                || rewardBudget < QuestRewardMinimumBudget)
            {
                return false;
            }

            return true;
        }

        public static bool ShouldInjectQuestReward(
            float rewardBudget,
            bool itemIsDisallowed,
            float roll01)
        {
            if (!IsQuestRewardBudgetEligible(rewardBudget, itemIsDisallowed))
            {
                return false;
            }

            return !float.IsNaN(roll01)
                && !float.IsInfinity(roll01)
                && roll01 >= 0f
                && roll01 < QuestRewardChance;
        }

        /// <summary>
        /// Budget handed to the vanilla Reward_ItemsStandard pool after reserving
        /// one lance's market value. Call only when ShouldInjectQuestReward is true.
        /// </summary>
        public static float TrimQuestRewardBudget(float rewardBudget)
        {
            return Math.Max(0f, rewardBudget - QuestRewardReservedValue);
        }

        /// <summary>
        /// Probability that a vanilla StockGenerator_SingleDef countRange yields a
        /// positive count. Used only for the handoff's rarity table and tests.
        /// </summary>
        public static float PositiveRollChance(int minInclusive, int maxInclusive)
        {
            if (maxInclusive < minInclusive)
            {
                return 0f;
            }

            int total = maxInclusive - minInclusive + 1;
            if (total <= 0)
            {
                return 0f;
            }

            int lowestPositive = Math.Max(1, minInclusive);
            int positive = maxInclusive >= lowestPositive
                ? maxInclusive - lowestPositive + 1
                : 0;
            return positive / (float)total;
        }
    }
}
