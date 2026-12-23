using System;
using System.Collections.Generic;
using System.Text;
using MindExpansion;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Alpha.3 Tasks D, E, F: persisted trade metadata, PreTraded lifecycle hook,
    /// InfoCard/trade disclosure stats, and safe trader-stock disposal.
    /// Old alpha.2 saves deserialize all trade fields to PlayerCreated / Player / None / false
    /// without altering the inner Pawn, gear release phase, or forbidden state.
    /// </summary>
    public sealed partial class Thing_AsfrLivingStatue
    {
        private AsfrStatueTradeOrigin tradeOrigin = AsfrStatueTradeOrigin.PlayerCreated;
        private AsfrStatueTradeOwnership tradeOwnership = AsfrStatueTradeOwnership.Player;
        private Faction sellerFaction;
        private Faction originalFaction;
        private string sellerTraderKindDefName = string.Empty;
        private AsfrPendingJoinIdentity pendingJoinIdentity = AsfrPendingJoinIdentity.None;
        private bool pendingJoinApplied;
        private int lastTradedTick = -1;
        private int lastTradedPrice = -1;
        private bool soldSlaveSettled;
        private int soldSlaveSettledTick = -1;
        private bool animalPlayerOwnedBeforeSale;
        private int lastSoldToSettlementId = -1;

        public AsfrStatueTradeOrigin TradeOrigin
        {
            get { return tradeOrigin; }
        }

        public AsfrStatueTradeOwnership TradeOwnership
        {
            get { return tradeOwnership; }
        }

        public bool IsCurrentlyOwnedByTrader
        {
            get { return tradeOwnership == AsfrStatueTradeOwnership.Trader; }
        }

        public Faction SellerFaction
        {
            get { return sellerFaction; }
        }

        public Faction OriginalFaction
        {
            get { return originalFaction; }
        }

        public string SellerTraderKindDefName
        {
            get { return sellerTraderKindDefName ?? string.Empty; }
        }

        public AsfrPendingJoinIdentity PendingJoinIdentity
        {
            get { return pendingJoinIdentity; }
        }

        public bool PendingJoinApplied
        {
            get { return pendingJoinApplied; }
        }

        public int LastTradedTick
        {
            get { return lastTradedTick; }
        }

        public int LastTradedPrice
        {
            get { return lastTradedPrice; }
        }

        public bool SoldSlaveSettled
        {
            get { return soldSlaveSettled; }
        }

        public int SoldSlaveSettledTick
        {
            get { return soldSlaveSettledTick; }
        }

        public bool AnimalPlayerOwnedBeforeSale
        {
            get { return animalPlayerOwnedBeforeSale; }
        }

        public int LastSoldToSettlementId
        {
            get { return lastSoldToSettlementId; }
        }

        public bool IsInnerPawnUnwaveringlyLoyal
        {
            get
            {
                Pawn inner = InnerPawn;
                return inner != null
                    && !AsfrAnimalRules.IsAnimalSubject(inner)
                    && inner.guest != null
                    && !inner.guest.Recruitable;
            }
        }

        internal void InitializeTraderStockMetadata(
            TraderKindDef traderKind,
            Faction traderFaction,
            Faction pawnOriginFaction,
            string traderHistoryLabel)
        {
            tradeOrigin = AsfrStatueTradeOrigin.TraderGenerated;
            tradeOwnership = AsfrStatueTradeOwnership.Trader;
            sellerFaction = traderFaction;
            originalFaction = pawnOriginFaction;
            sellerTraderKindDefName = traderKind != null ? traderKind.defName : string.Empty;
            pendingJoinIdentity = AsfrPendingJoinIdentity.None;
            pendingJoinApplied = false;
            lastTradedTick = -1;
            lastTradedPrice = -1;
            soldSlaveSettled = false;
            soldSlaveSettledTick = -1;
            animalPlayerOwnedBeforeSale = false;
            lastSoldToSettlementId = -1;

            // Trader-generated statues have all external gear stripped beforehand.
            MarkGearReleaseCompletedNoItems();

            // Section 8.3: Trader statue description/history records ONLY the trader provenance;
            // never fabricate a pre-petrification backstory.
            string matLabel = MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(MaterialDefName));
            string soldBy = !string.IsNullOrEmpty(traderHistoryLabel)
                ? traderHistoryLabel
                : MindExpansionText.T("MEASFR_Source_TraderStock");
            artDescription = MindExpansionText.T(
                "MEASFR_Statue_TraderArtDesc",
                originalPawnNameSnapshot,
                matLabel,
                soldBy,
                statueUid);
        }

        internal void EnsureOriginalFactionRecorded(Faction faction)
        {
            if (originalFaction == null && faction != null)
            {
                originalFaction = faction;
            }
        }

        internal void RecordTradeTransaction(
            AsfrStatueTradeOwnership newOwnership,
            AsfrStatueTradeOrigin newOrigin,
            Faction newSellerFaction,
            string traderKindDefName,
            int tick,
            int price,
            int settlementId)
        {
            tradeOwnership = newOwnership;
            tradeOrigin = newOrigin;
            if (newSellerFaction != null)
            {
                sellerFaction = newSellerFaction;
            }

            if (!string.IsNullOrEmpty(traderKindDefName))
            {
                sellerTraderKindDefName = traderKindDefName;
            }

            lastTradedTick = tick;
            lastTradedPrice = price;
            lastSoldToSettlementId = settlementId;
        }

        internal void MarkSoldSlaveSettled(int tick)
        {
            soldSlaveSettled = true;
            soldSlaveSettledTick = tick;
        }

        internal void ResetSoldSlaveSettledForBuyback()
        {
            soldSlaveSettled = false;
            soldSlaveSettledTick = -1;
        }

        internal void SetAnimalPlayerOwnedBeforeSale(bool owned)
        {
            animalPlayerOwnedBeforeSale = owned;
        }

        internal void SetPendingJoinIdentity(AsfrPendingJoinIdentity identity)
        {
            pendingJoinIdentity = identity;
            pendingJoinApplied = false;
        }

        internal void ClearPendingJoinIdentity()
        {
            pendingJoinIdentity = AsfrPendingJoinIdentity.None;
            pendingJoinApplied = false;
        }

        internal void MarkPendingJoinApplied()
        {
            pendingJoinApplied = true;
            pendingJoinIdentity = AsfrPendingJoinIdentity.None;
        }

        internal void MarkWorldDroppedFromTrader()
        {
            if (tradeOwnership == AsfrStatueTradeOwnership.Trader)
            {
                tradeOwnership = AsfrStatueTradeOwnership.WorldDropped;
            }
        }

        internal void MarkGearReleaseCompletedNoItems()
        {
            if (gearReleaseLedger != null)
            {
                gearReleaseLedger.Clear();
            }

            gearReleasePhase = AsfrGearReleasePhase.Completed;
        }

        private void ExposeTradeData()
        {
            Scribe_Values.Look(ref tradeOrigin, "MEASFR_TradeOrigin", AsfrStatueTradeOrigin.PlayerCreated);
            Scribe_Values.Look(ref tradeOwnership, "MEASFR_TradeOwnership", AsfrStatueTradeOwnership.Player);
            Scribe_References.Look(ref sellerFaction, "MEASFR_TradeSellerFaction");
            Scribe_References.Look(ref originalFaction, "MEASFR_TradeOriginalFaction");
            Scribe_Values.Look(ref sellerTraderKindDefName, "MEASFR_TradeSellerKind", string.Empty);
            Scribe_Values.Look(ref pendingJoinIdentity, "MEASFR_TradePendingJoin", AsfrPendingJoinIdentity.None);
            Scribe_Values.Look(ref pendingJoinApplied, "MEASFR_TradePendingJoinApplied", false);
            Scribe_Values.Look(ref lastTradedTick, "MEASFR_TradeLastTick", -1);
            Scribe_Values.Look(ref lastTradedPrice, "MEASFR_TradeLastPrice", -1);
            Scribe_Values.Look(ref soldSlaveSettled, "MEASFR_TradeSoldSlaveSettled", false);
            Scribe_Values.Look(ref soldSlaveSettledTick, "MEASFR_TradeSoldSlaveSettledTick", -1);
            Scribe_Values.Look(ref animalPlayerOwnedBeforeSale, "MEASFR_TradeAnimalOwnedBeforeSale", false);
            Scribe_Values.Look(ref lastSoldToSettlementId, "MEASFR_TradeLastSoldSettlementId", -1);

            if (Scribe.mode == LoadSaveMode.PostLoadInit && sellerTraderKindDefName == null)
            {
                sellerTraderKindDefName = string.Empty;
            }
        }

        public override void PreTraded(TradeAction action, Pawn playerNegotiator, ITrader trader)
        {
            base.PreTraded(action, playerNegotiator, trader);
            AsfrTradeSettlement.HandlePreTraded(this, action, playerNegotiator, trader);
        }

        public override string DescriptionDetailed
        {
            get
            {
                StringBuilder sb = new StringBuilder(base.DescriptionDetailed);
                string tradeDetails = BuildTradeDisclosureSummary(
                    TradeSession.Active && IsCurrentlyOwnedByTrader,
                    TradeSession.Active && !IsCurrentlyOwnedByTrader);
                if (!string.IsNullOrEmpty(tradeDetails))
                {
                    if (sb.Length > 0)
                    {
                        sb.AppendLine();
                        sb.AppendLine();
                    }

                    sb.Append(tradeDetails);
                }

                return sb.ToString().TrimEnd();
            }
        }

        public override IEnumerable<StatDrawEntry> SpecialDisplayStats()
        {
            foreach (StatDrawEntry entry in base.SpecialDisplayStats())
            {
                yield return entry;
            }

            if (!HasInnerPawn || InnerPawn == null)
            {
                yield break;
            }

            Pawn inner = InnerPawn;
            bool isAnimal = AsfrAnimalRules.IsAnimalSubject(inner);
            AsfrStatueValueBreakdown b = AsfrStatueValueRules.ComputeBreakdown(this);

            StringBuilder valReport = new StringBuilder();
            valReport.AppendLine(MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Total",
                Mathf.RoundToInt(this.MarketValue).ToString("N0")));
            valReport.AppendLine(MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Material",
                Mathf.RoundToInt(b.materialValue).ToString("N0")));
            valReport.AppendLine(MindExpansionText.T(
                isAnimal ? "MEASFR_Stat_ValueBreakdown_InnerAnimal" : "MEASFR_Stat_ValueBreakdown_InnerHuman",
                Mathf.RoundToInt(b.innerPawnContribution).ToString("N0"),
                Mathf.RoundToInt(b.innerPawnRawValue).ToString("N0"),
                Mathf.RoundToInt(b.subjectFactor * 100f)));
            valReport.AppendLine(MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Gear",
                Mathf.RoundToInt(b.residualGearContribution).ToString("N0")));
            valReport.Append(MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Durability",
                Mathf.RoundToInt(b.durabilityFactor * 100f)));

            yield return new StatDrawEntry(
                StatCategoryDefOf.BasicsImportant,
                MindExpansionText.T("MEASFR_Stat_ValueBreakdown_Label"),
                Mathf.RoundToInt(this.MarketValue).ToString("N0"),
                valReport.ToString(),
                2505);

            string speciesLabel = inner.def != null && !string.IsNullOrEmpty(inner.def.label)
                ? inner.def.LabelCap.ToString()
                : "?";
            string healthSummary = BuildInnerHealthSummary(inner);
            string identitySummary = GetPostUnsealIdentityLabel(forPreviewBuy: TradeSession.Active && IsCurrentlyOwnedByTrader);

            StringBuilder subjectReport = new StringBuilder();
            subjectReport.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_InnerName", inner.LabelShort ?? originalPawnNameSnapshot));
            subjectReport.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_Species", speciesLabel));
            subjectReport.AppendLine(MindExpansionText.T(
                "MEASFR_TradeInfo_Material",
                MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(MaterialDefName))));
            subjectReport.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_Health", healthSummary));
            if (IsInnerPawnUnwaveringlyLoyal)
            {
                subjectReport.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_UnwaveringlyLoyal"));
            }

            subjectReport.Append(MindExpansionText.T("MEASFR_TradeInfo_PostUnsealIdentity", identitySummary));

            yield return new StatDrawEntry(
                StatCategoryDefOf.BasicsImportant,
                MindExpansionText.T("MEASFR_Stat_InnerSubject_Label"),
                (inner.LabelShort ?? originalPawnNameSnapshot) + " (" + speciesLabel + ", " + healthSummary + ")",
                subjectReport.ToString(),
                2504);

            if (IsInnerPawnUnwaveringlyLoyal)
            {
                yield return new StatDrawEntry(
                    StatCategoryDefOf.BasicsImportant,
                    MindExpansionText.T("MEASFR_Stat_Loyalty_Label"),
                    MindExpansionText.T("MEASFR_TradeInfo_UnwaveringlyLoyalShort"),
                    MindExpansionText.T("MEASFR_TradeInfo_UnwaveringlyLoyal"),
                    2503);
            }

            if (pendingJoinIdentity != AsfrPendingJoinIdentity.None || tradeOrigin != AsfrStatueTradeOrigin.PlayerCreated)
            {
                yield return new StatDrawEntry(
                    StatCategoryDefOf.BasicsImportant,
                    MindExpansionText.T("MEASFR_Stat_PostUnsealIdentity_Label"),
                    identitySummary,
                    MindExpansionText.T("MEASFR_TradeInfo_PostUnsealIdentity", identitySummary),
                    2502);
            }
        }

        internal string BuildTradeDisclosureSummary(bool previewBuyFromTrader, bool previewSellToTrader)
        {
            Pawn inner = InnerPawn;
            if (inner == null)
            {
                return string.Empty;
            }

            bool isAnimal = AsfrAnimalRules.IsAnimalSubject(inner);
            AsfrStatueValueBreakdown b = AsfrStatueValueRules.ComputeBreakdown(this);
            string speciesLabel = inner.def != null && !string.IsNullOrEmpty(inner.def.label)
                ? inner.def.LabelCap.ToString()
                : "?";
            string matLabel = MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(MaterialDefName));
            string healthSummary = BuildInnerHealthSummary(inner);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_InnerName", inner.LabelShort ?? originalPawnNameSnapshot));
            sb.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_Species", speciesLabel));
            sb.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_Material", matLabel));
            sb.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_Health", healthSummary));

            if (IsInnerPawnUnwaveringlyLoyal)
            {
                sb.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_UnwaveringlyLoyal"));
            }

            string identityText = GetPostUnsealIdentityLabel(previewBuyFromTrader);
            sb.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_PostUnsealIdentity", identityText));

            if (previewSellToTrader && !isAnimal)
            {
                sb.AppendLine(MindExpansionText.T("MEASFR_TradeInfo_SellHumanConsequence"));
            }

            sb.AppendLine(MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Total",
                Mathf.RoundToInt(this.MarketValue).ToString("N0")));
            sb.AppendLine(MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Material",
                Mathf.RoundToInt(b.materialValue).ToString("N0")));
            sb.AppendLine(MindExpansionText.T(
                isAnimal ? "MEASFR_Stat_ValueBreakdown_InnerAnimal" : "MEASFR_Stat_ValueBreakdown_InnerHuman",
                Mathf.RoundToInt(b.innerPawnContribution).ToString("N0"),
                Mathf.RoundToInt(b.innerPawnRawValue).ToString("N0"),
                Mathf.RoundToInt(b.subjectFactor * 100f)));
            sb.AppendLine(MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Gear",
                Mathf.RoundToInt(b.residualGearContribution).ToString("N0")));
            sb.Append(MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Durability",
                Mathf.RoundToInt(b.durabilityFactor * 100f)));
            return sb.ToString().TrimEnd();
        }

        internal string GetPostUnsealIdentityLabel(bool forPreviewBuy)
        {
            Pawn inner = InnerPawn;
            if (inner == null)
            {
                return MindExpansionText.T("MEASFR_TradeIdentity_None");
            }

            AsfrPendingJoinIdentity effective = pendingJoinIdentity;
            if (forPreviewBuy && effective == AsfrPendingJoinIdentity.None)
            {
                if (!AsfrAnimalRules.IsAnimalSubject(inner))
                {
                    effective = AsfrTradeRules.ResolvePurchaseHumanJoinIdentity(ModsConfig.IdeologyActive);
                }
                else if (animalPlayerOwnedBeforeSale)
                {
                    effective = AsfrPendingJoinIdentity.PlayerAnimal;
                }
            }

            switch (effective)
            {
                case AsfrPendingJoinIdentity.Slave:
                    return MindExpansionText.T("MEASFR_TradeIdentity_Slave");
                case AsfrPendingJoinIdentity.Colonist:
                    return MindExpansionText.T("MEASFR_TradeIdentity_Colonist");
                case AsfrPendingJoinIdentity.Prisoner:
                    return MindExpansionText.T("MEASFR_TradeIdentity_Prisoner");
                case AsfrPendingJoinIdentity.PlayerAnimal:
                    return MindExpansionText.T("MEASFR_TradeIdentity_PlayerAnimal");
                default:
                    if (AsfrAnimalRules.IsAnimalSubject(inner))
                    {
                        return inner.Faction == Faction.OfPlayerSilentFail
                            ? MindExpansionText.T("MEASFR_TradeIdentity_PlayerAnimal")
                            : MindExpansionText.T("MEASFR_TradeIdentity_WildAnimal");
                    }

                    if (inner.IsSlaveOfColony)
                    {
                        return MindExpansionText.T("MEASFR_TradeIdentity_Slave");
                    }

                    if (inner.IsPrisonerOfColony)
                    {
                        return MindExpansionText.T("MEASFR_TradeIdentity_Prisoner");
                    }

                    if (inner.Faction == Faction.OfPlayerSilentFail)
                    {
                        return MindExpansionText.T("MEASFR_TradeIdentity_Colonist");
                    }

                    return MindExpansionText.T("MEASFR_TradeIdentity_OriginalFaction");
            }
        }

        internal static string BuildInnerHealthSummary(Pawn inner)
        {
            if (inner == null || inner.health == null || inner.health.summaryHealth == null)
            {
                return "?";
            }

            int pct = Mathf.RoundToInt(Mathf.Clamp01(inner.health.summaryHealth.SummaryHealthPercent) * 100f);
            int permanentCount = 0;
            int implantCount = 0;
            if (inner.health.hediffSet != null && inner.health.hediffSet.hediffs != null)
            {
                List<Hediff> hediffs = inner.health.hediffSet.hediffs;
                for (int i = 0; i < hediffs.Count; i++)
                {
                    Hediff h = hediffs[i];
                    if (h == null || h.def == null || h is Hediff_AsfrSolidification)
                    {
                        continue;
                    }

                    if (h is Hediff_AddedPart || h is Hediff_Implant)
                    {
                        implantCount++;
                    }
                    else if (h is Hediff_MissingPart || h.IsPermanent())
                    {
                        permanentCount++;
                    }
                }
            }

            if (permanentCount == 0 && implantCount == 0)
            {
                return pct + "%";
            }

            return MindExpansionText.T("MEASFR_TradeInfo_HealthDetail", pct, permanentCount, implantCount);
        }

        /// <summary>
        /// Cleanly discards the inner Pawn during trader departure / settlement restock disposal
        /// so neither WorldPawns nor ActiveByPawnId retains leaked entries.
        /// </summary>
        private void DiscardInnerPawnForTraderStockDisposal(Pawn trapped)
        {
            if (trapped == null)
            {
                return;
            }

            try
            {
                if (innerContainer != null && innerContainer.Contains(trapped))
                {
                    innerContainer.Remove(trapped);
                }

                if (originalPawnId >= 0)
                {
                    Thing_AsfrLivingStatue mapped;
                    if (ActiveByPawnId.TryGetValue(originalPawnId, out mapped) && mapped == this)
                    {
                        ActiveByPawnId.Remove(originalPawnId);
                    }
                }

                if (Find.WorldPawns != null && Find.WorldPawns.Contains(trapped))
                {
                    Find.WorldPawns.RemovePawn(trapped);
                }

                if (!trapped.Destroyed)
                {
                    trapped.Destroy(DestroyMode.Vanish);
                }

                if (Find.WorldPawns != null && Find.WorldPawns.Contains(trapped))
                {
                    Find.WorldPawns.RemovePawn(trapped);
                }

                if (!trapped.Discarded)
                {
                    trapped.Discard(true);
                }

                // Pawn.Destroy inside Discard can re-add to WorldPawns; strip cleanly if so.
                if (Find.WorldPawns != null && Find.WorldPawns.Contains(trapped))
                {
                    Find.WorldPawns.RemovePawn(trapped);
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR] Trader stock inner pawn disposal encountered "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
