using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Alpha.3 Phase 2 (Task F): Custom StockGenerator for adult humanlike living statues.
    /// Assigned ONLY to Orbital_Exotic (baseChance=0.35, maxCount=1) and
    /// Base_Outlander_Standard (baseChance=0.25, maxCount=1).
    /// Respects anti-slavery ideology and PopulationIntent multiplier clamp(PopulationIntent, 0.15, 1.0).
    /// </summary>
    public class StockGenerator_AsfrLivingStatues : StockGenerator
    {
        public float baseChance = AsfrTradeRules.OutlanderBaseChance;
        public int maxCount = 1;
        public bool respectPopulationIntent = true;

        /// <summary>
        /// Optional test-only override hook for deterministic QA runs (always null in play).
        /// Receives (traderKind, computedEffectiveChance) and returns whether to generate.
        /// </summary>
        internal static Func<TraderKindDef, float, bool> RollOverrideHook { get; set; }

        /// <summary>Read-only diagnostic fields capturing the latest generation check.</summary>
        internal static float LastComputedEffectiveChance { get; private set; }
        internal static int LastGeneratedCount { get; private set; }

        public override bool HandlesThingDef(ThingDef thingDef)
        {
            return thingDef != null
                && thingDef.tradeTags != null
                && thingDef.tradeTags.Contains(AsfrTradeRules.LivingStatueTradeTag);
        }

        public override IEnumerable<Thing> GenerateThings(PlanetTile forTile, Faction faction = null)
        {
            LastGeneratedCount = 0;
            if (AsfrTradeRules.IsAntiSlaveryFaction(faction))
            {
                LastComputedEffectiveChance = 0f;
                yield break;
            }

            float popIntent = StorytellerUtilityPopulation.PopulationIntent;
            float effectiveChance = AsfrTradeRules.ComputeEffectiveStockChance(
                baseChance,
                popIntent,
                respectPopulationIntent);
            LastComputedEffectiveChance = effectiveChance;

            int cap = Mathf.Clamp(maxCount, 0, 1);
            if (cap <= 0 || effectiveChance <= 0f)
            {
                yield break;
            }

            bool shouldGenerate = RollOverrideHook != null
                ? RollOverrideHook(trader, effectiveChance)
                : Rand.Chance(effectiveChance);
            if (!shouldGenerate)
            {
                yield break;
            }

            Thing_AsfrLivingStatue statue;
            string failReason;
            if (AsfrLivingStatueOffMapFactory.TryCreateTraderStatue(
                    trader,
                    forTile,
                    faction,
                    out statue,
                    out failReason)
                && statue != null
                && statue.HasInnerPawn)
            {
                LastGeneratedCount = 1;
                yield return statue;
            }
            else
            {
                Log.Warning("[ASFR][TraderStock] Skipped living statue generation for "
                    + (trader != null ? trader.defName : "unknown") + ": " + failReason);
            }
        }
    }
}
