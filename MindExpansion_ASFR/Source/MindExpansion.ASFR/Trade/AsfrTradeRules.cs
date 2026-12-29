using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    public enum AsfrStatueTradeOrigin
    {
        PlayerCreated = 0,
        TraderGenerated = 1,
        TraderPurchased = 2,
        SettlementBuyback = 3
    }

    public enum AsfrStatueTradeOwnership
    {
        Player = 0,
        Trader = 1,
        WorldDropped = 2
    }

    public enum AsfrPendingJoinIdentity
    {
        None = 0,
        Colonist = 1,
        Slave = 2,
        Prisoner = 3,
        PlayerAnimal = 4
    }

    public struct AsfrTraderMaterialWeight
    {
        public readonly string MaterialDefName;
        public readonly int Weight;

        public AsfrTraderMaterialWeight(string materialDefName, int weight)
        {
            MaterialDefName = materialDefName;
            Weight = weight;
        }
    }

    /// <summary>
    /// Alpha.3 Tasks E & F: shared constants, pure rules, anti-slavery checks,
    /// sellability gating, population-intent chance math, and weighted trader material table.
    /// </summary>
    public static class AsfrTradeRules
    {
        public const string LivingStatueTradeTag = "MEASFR_LivingStatue";
        public const string SourceTraderStockKey = "MEASFR_Source_TraderStock";

        public const float OrbitalExoticBaseChance = 0.35f;
        public const float OutlanderBaseChance = 0.25f;
        public const float MinPopulationIntentMultiplier = 0.15f;
        public const float MaxPopulationIntentMultiplier = 1.00f;

        /// <summary>
        /// Material weight table for trader-generated living statues (sum = 105; original ten
        /// materials retain exact relative weights, Uranium added at weight 5 = 4.76%).
        /// Ice and Obsidian are strictly excluded.
        /// </summary>
        public static readonly AsfrTraderMaterialWeight[] TraderMaterialWeights =
        {
            new AsfrTraderMaterialWeight("MEASFR_Marble", 25),
            new AsfrTraderMaterialWeight("MEASFR_Granite", 15),
            new AsfrTraderMaterialWeight("MEASFR_Limestone", 10),
            new AsfrTraderMaterialWeight("MEASFR_Sandstone", 10),
            new AsfrTraderMaterialWeight("MEASFR_Slate", 10),
            new AsfrTraderMaterialWeight("MEASFR_Steel", 10),
            new AsfrTraderMaterialWeight("MEASFR_Silver", 8),
            new AsfrTraderMaterialWeight("MEASFR_Jade", 6),
            new AsfrTraderMaterialWeight("MEASFR_Uranium", 5),
            new AsfrTraderMaterialWeight("MEASFR_Plasteel", 4),
            new AsfrTraderMaterialWeight("MEASFR_Gold", 2)
        };

        /// <summary>
        /// Pure population-intent adjusted appearance rate:
        ///   effectiveChance = baseChance * clamp(populationIntent, 0.15, 1.0)
        /// </summary>
        public static float ComputeEffectiveStockChance(
            float baseChance,
            float populationIntent,
            bool respectPopulationIntent)
        {
            if (float.IsNaN(baseChance) || float.IsInfinity(baseChance) || baseChance <= 0f)
            {
                return 0f;
            }

            float mult = 1f;
            if (respectPopulationIntent)
            {
                float intent = float.IsNaN(populationIntent) || float.IsInfinity(populationIntent)
                    ? 1f
                    : populationIntent;
                mult = Mathf.Clamp(intent, MinPopulationIntentMultiplier, MaxPopulationIntentMultiplier);
            }

            return Mathf.Clamp01(baseChance * mult);
        }

        public static string PickTraderMaterialByRoll(int rollZeroToTotalMinusOne)
        {
            int totalWeight = TotalTraderMaterialWeight();
            if (totalWeight <= 0)
            {
                return AsfrSolidificationRules.DefaultMaterialDefName;
            }

            int r = rollZeroToTotalMinusOne % totalWeight;
            if (r < 0)
            {
                r += totalWeight;
            }

            int acc = 0;
            for (int i = 0; i < TraderMaterialWeights.Length; i++)
            {
                acc += TraderMaterialWeights[i].Weight;
                if (r < acc)
                {
                    return TraderMaterialWeights[i].MaterialDefName;
                }
            }

            return AsfrSolidificationRules.DefaultMaterialDefName;
        }

        public static int TotalTraderMaterialWeight()
        {
            int sum = 0;
            for (int i = 0; i < TraderMaterialWeights.Length; i++)
            {
                sum += TraderMaterialWeights[i].Weight;
            }

            return sum;
        }

        public static string PickRandomTraderMaterial()
        {
            int total = TotalTraderMaterialWeight();
            int roll = Rand.Range(0, total);
            string mat = PickTraderMaterialByRoll(roll);
            if (DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(mat) != null)
            {
                return mat;
            }

            return AsfrSolidificationRules.DefaultMaterialDefName;
        }

        public static AsfrPendingJoinIdentity ResolvePurchaseHumanJoinIdentity(bool ideologyActive)
        {
            return ideologyActive
                ? AsfrPendingJoinIdentity.Slave
                : AsfrPendingJoinIdentity.Colonist;
        }

        /// <summary>
        /// Returns true when Ideology is active and the faction's primary ideology disapproves of
        /// slavery (Slavery_Abhorrent, Slavery_Horrible, or Slavery_Disapproved; i.e. any Slavery
        /// precept with approvesOfSlavery == false).
        /// </summary>
        public static bool IsAntiSlaveryFaction(Faction faction)
        {
            if (!ModsConfig.IdeologyActive
                || faction == null
                || faction.ideos == null
                || faction.ideos.PrimaryIdeo == null)
            {
                return false;
            }

            Ideo ideo = faction.ideos.PrimaryIdeo;
            List<Precept> precepts = ideo.PreceptsListForReading;
            if (precepts == null)
            {
                return false;
            }

            for (int i = 0; i < precepts.Count; i++)
            {
                Precept precept = precepts[i];
                if (precept == null || precept.def == null)
                {
                    continue;
                }

                if (precept.def.issue != null
                    && string.Equals(precept.def.issue.defName, "Slavery", StringComparison.Ordinal))
                {
                    return !precept.def.approvesOfSlavery;
                }
            }

            return false;
        }

        public static bool IsHumanStatue(Thing_AsfrLivingStatue statue)
        {
            return statue != null
                && statue.HasInnerPawn
                && statue.InnerPawn != null
                && !AsfrAnimalRules.IsAnimalSubject(statue.InnerPawn);
        }

        public static bool IsAnimalStatue(Thing_AsfrLivingStatue statue)
        {
            return statue != null
                && statue.HasInnerPawn
                && statue.InnerPawn != null
                && AsfrAnimalRules.IsAnimalSubject(statue.InnerPawn);
        }

        public static bool IsNegotiatorUnwillingToSellHumanStatue(Pawn negotiator)
        {
            if (!ModsConfig.IdeologyActive || negotiator == null)
            {
                return false;
            }

            HistoryEvent ev = new HistoryEvent(
                HistoryEventDefOf.SoldSlave,
                negotiator.Named(HistoryEventArgsNames.Doer));
            return !IdeoUtility.DoerWillingToDo(ev);
        }

        /// <summary>
        /// Pure sellability evaluation (for both runtime PlayerSellableNow and offline tests).
        /// </summary>
        public static bool CanPlayerSellPure(
            bool validInnerPawn,
            bool onDisplayStand,
            bool forbidden,
            AsfrGearReleasePhase gearPhase,
            bool unsealDesignated,
            bool giftMode,
            bool traderIsAntiSlavery,
            out string reasonKey)
        {
            reasonKey = null;
            if (giftMode)
            {
                reasonKey = "MEASFR_Trade_CannotGift";
                return false;
            }

            if (!validInnerPawn)
            {
                reasonKey = "MEASFR_Trade_InvalidState";
                return false;
            }

            if (onDisplayStand)
            {
                reasonKey = "MEASFR_Trade_OnDisplayStand";
                return false;
            }

            if (forbidden)
            {
                reasonKey = "MEASFR_Trade_Forbidden";
                return false;
            }

            if (gearPhase == AsfrGearReleasePhase.AwaitingPlacement
                || gearPhase == AsfrGearReleasePhase.Pending)
            {
                reasonKey = "MEASFR_Trade_GearReleasePending";
                return false;
            }

            if (unsealDesignated)
            {
                reasonKey = "MEASFR_Trade_UnsealQueued";
                return false;
            }

            if (traderIsAntiSlavery)
            {
                reasonKey = "MEASFR_Trade_TraderAntiSlavery";
                return false;
            }

            return true;
        }

        public static bool IsValidStatueForTrade(Thing_AsfrLivingStatue statue)
        {
            if (statue == null || statue.Destroyed || !statue.HasInnerPawn)
            {
                return false;
            }

            Pawn inner = statue.InnerPawn;
            return inner != null
                && !inner.Dead
                && !inner.Destroyed
                && inner.thingIDNumber == statue.OriginalPawnId
                && statue.OriginalPawnId >= 0
                && !string.IsNullOrEmpty(statue.StatueUid);
        }

        public static bool CanPlayerSellStatue(
            Thing_AsfrLivingStatue statue,
            ITrader trader,
            bool giftMode,
            out string reasonKey)
        {
            if (statue == null)
            {
                reasonKey = "MEASFR_Trade_InvalidState";
                return false;
            }

            bool validInner = IsValidStatueForTrade(statue);
            Building_AsfrDisplayStand _;
            bool onStand = statue.Spawned && Building_AsfrDisplayStand.TryGetStandForStatue(statue, out _);
            bool forbidden = statue.Spawned && statue.IsForbidden(Faction.OfPlayer);
            bool antiSlavery = trader != null && IsAntiSlaveryFaction(trader.Faction);

            return CanPlayerSellPure(
                validInner,
                onStand,
                forbidden,
                statue.GearReleasePhase,
                statue.UnsealDesignated,
                giftMode,
                antiSlavery,
                out reasonKey);
        }
    }
}
