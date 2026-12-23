using System;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Alpha.3 Task B: pure + runtime default-forbid decision for newly materialized statues.
    /// Applies ONLY when a brand-new statue is placed onto a map by TryMaterializePawn;
    /// never runs on load/reload, caravan unload, trader delivery, or legacy alpha.2 statues.
    /// </summary>
    public static class AsfrStatueForbidRules
    {
        public static bool IsEnvironmentalSource(string sourceKey)
        {
            return string.Equals(sourceKey, AsfrSolidificationRules.SourceFloraKey, StringComparison.Ordinal);
        }

        public static bool IsAlwaysAllowedSource(string sourceKey)
        {
            return string.Equals(sourceKey, AsfrSosRules.SourceKey, StringComparison.Ordinal)
                || string.Equals(sourceKey, AsfrTradeRules.SourceTraderStockKey, StringComparison.Ordinal);
        }

        /// <summary>
        /// Pure truth table usable by offline logic checks without RimWorld runtime.
        /// Priority order:
        /// 1. Only on player home maps (non-home maps do not auto-haul to colony stockpiles).
        /// 2. Explicit always-allow origins (TraderPurchased, SettlementBuyback, SOS) -> Allow.
        /// 3. Player-related inner Pawn (colonist, slave, prisoner, tamed animal, hosted guest) -> Allow
        ///    (takes priority over environmental source so player rescues are never obstructed).
        /// 4. Non-player inner Pawn from environmental source (e.g., petrifying flora) -> Forbid,
        ///    even if landing inside/on the edge of the home area.
        /// 5. Non-player inner Pawn outside the home area -> Forbid.
        /// 6. Non-player inner Pawn inside the home area from player-initiated means -> Allow.
        /// </summary>
        public static bool ShouldDefaultForbidOnMaterialization(
            bool isPlayerHomeMap,
            bool isPlayerRelatedPawn,
            bool isInHomeArea,
            string sourceKey,
            AsfrStatueTradeOrigin tradeOrigin)
        {
            if (!isPlayerHomeMap)
            {
                return false;
            }

            if (tradeOrigin == AsfrStatueTradeOrigin.TraderPurchased
                || tradeOrigin == AsfrStatueTradeOrigin.SettlementBuyback)
            {
                return false;
            }

            if (IsAlwaysAllowedSource(sourceKey))
            {
                return false;
            }

            if (isPlayerRelatedPawn)
            {
                return false;
            }

            if (IsEnvironmentalSource(sourceKey))
            {
                return true;
            }

            return !isInHomeArea;
        }

        public static bool IsPlayerRelatedPawn(Pawn pawn)
        {
            if (pawn == null)
            {
                return false;
            }

            Faction player = Faction.OfPlayerSilentFail;
            if (player == null)
            {
                return false;
            }

            if (pawn.Faction == player)
            {
                return true;
            }

            if (pawn.HostFaction == player)
            {
                return true;
            }

            return pawn.IsColonist
                || pawn.IsSlaveOfColony
                || pawn.IsPrisonerOfColony;
        }

        public static bool IsCellInHomeArea(Map map, IntVec3 cell)
        {
            if (map == null || map.areaManager == null || map.areaManager.Home == null || !cell.InBounds(map))
            {
                return false;
            }

            return map.areaManager.Home[cell];
        }

        /// <summary>
        /// Evaluates and sets initial forbidden state on a freshly placed statue after its final
        /// landing cell is known. Never touches legacy statues or statues arriving from caravans/traders.
        /// </summary>
        internal static bool ApplyInitialForbidOnMaterialization(
            Thing_AsfrLivingStatue statue,
            Pawn innerPawn,
            Map map)
        {
            if (statue == null || statue.Destroyed || !statue.Spawned || map == null)
            {
                return false;
            }

            bool isPlayerHome = map.IsPlayerHome;
            bool isPlayerRelated = IsPlayerRelatedPawn(innerPawn);
            bool inHome = IsCellInHomeArea(map, statue.Position);
            bool shouldForbid = ShouldDefaultForbidOnMaterialization(
                isPlayerHome,
                isPlayerRelated,
                inHome,
                statue.SourceKey,
                statue.TradeOrigin);

            if (shouldForbid)
            {
                statue.SetForbidden(true, false);
                return true;
            }

            return false;
        }
    }
}
