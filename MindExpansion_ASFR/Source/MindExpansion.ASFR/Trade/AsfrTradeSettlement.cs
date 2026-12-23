using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Scoped lifecycle flags for trader stock disposal (TradeShip.Depart,
    /// Settlement_TraderTracker.TryDestroyStock, etc.) so trader-owned statues
    /// discard their inner Pawn cleanly without leaking KeepForever WorldPawns.
    /// </summary>
    internal static class AsfrTradeLifecycle
    {
        [ThreadStatic]
        private static int traderDisposalDepth;

        public static bool InTraderStockDisposal
        {
            get { return traderDisposalDepth > 0; }
        }

        public static void EnterTraderStockDisposal()
        {
            traderDisposalDepth++;
        }

        public static void ExitTraderStockDisposal()
        {
            if (traderDisposalDepth > 0)
            {
                traderDisposalDepth--;
            }
        }
    }

    /// <summary>
    /// Alpha.3 Tasks E & F: trade execution settlement (selling human/animal statues,
    /// anti-duplicate SoldSlave history/mood handling, animal ownership transfer & buyback,
    /// and one-shot pending-join application after physical unseal succeeds).
    /// </summary>
    public static class AsfrTradeSettlement
    {
        internal static int SoldSlaveSettledEventCount { get; set; }
        internal static int PendingJoinAppliedEventCount { get; set; }

        [ThreadStatic]
        private static Dictionary<int, int> activeDealPricesByStatueId;

        internal static void ResetDiagnostics()
        {
            SoldSlaveSettledEventCount = 0;
            PendingJoinAppliedEventCount = 0;
        }

        /// <summary>
        /// Snapshots negotiated deal prices for all living statues involved in a TradeDeal
        /// BEFORE Tradeable.ResolveTrade() empties tradeNeverStack Tradeable thing lists.
        /// Calling TransferableUtility.TradeableMatching during PreTraded would touch emptied
        /// Tradeables and trigger RimWorld's "Tradeable lacks AnyThing" error.
        /// </summary>
        internal static void BeginDealPriceSnapshot(TradeDeal deal)
        {
            if (activeDealPricesByStatueId == null)
            {
                activeDealPricesByStatueId = new Dictionary<int, int>();
            }
            else
            {
                activeDealPricesByStatueId.Clear();
            }

            if (deal == null || deal.AllTradeables == null)
            {
                return;
            }

            List<Tradeable> list = deal.AllTradeables;
            for (int i = 0; i < list.Count; i++)
            {
                Tradeable trad = list[i];
                if (trad == null || trad.ActionToDo == TradeAction.None)
                {
                    continue;
                }

                Thing candidate = null;
                if (trad.thingsColony != null && trad.thingsColony.Count > 0)
                {
                    candidate = trad.thingsColony[0];
                }
                else if (trad.thingsTrader != null && trad.thingsTrader.Count > 0)
                {
                    candidate = trad.thingsTrader[0];
                }

                Thing_AsfrLivingStatue statue = candidate as Thing_AsfrLivingStatue;
                if (statue == null)
                {
                    continue;
                }

                try
                {
                    activeDealPricesByStatueId[statue.thingIDNumber] = Mathf.RoundToInt(trad.GetPriceFor(trad.ActionToDo));
                }
                catch (Exception)
                {
                }
            }
        }

        internal static void EndDealPriceSnapshot()
        {
            if (activeDealPricesByStatueId != null)
            {
                activeDealPricesByStatueId.Clear();
            }
        }

        public static void HandlePreTraded(
            Thing_AsfrLivingStatue statue,
            TradeAction action,
            Pawn playerNegotiator,
            ITrader trader)
        {
            if (statue == null || statue.Destroyed || !statue.HasInnerPawn)
            {
                return;
            }

            Pawn inner = statue.InnerPawn;
            if (inner == null || inner.Destroyed)
            {
                return;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            int dealPrice = ResolveCurrentTradePrice(statue, action);
            int settlementId = GetSettlementId(trader);
            Faction traderFaction = trader != null ? trader.Faction : null;
            string traderLabel = ResolveTraderDisplayLabel(trader);

            if (action == TradeAction.PlayerSells)
            {
                HandlePlayerSells(statue, inner, playerNegotiator, trader, traderFaction, settlementId, traderLabel, now, dealPrice);
            }
            else if (action == TradeAction.PlayerBuys)
            {
                HandlePlayerBuys(statue, inner, trader, traderFaction, settlementId, traderLabel, now, dealPrice);
            }
        }

        private static void HandlePlayerSells(
            Thing_AsfrLivingStatue statue,
            Pawn inner,
            Pawn playerNegotiator,
            ITrader trader,
            Faction traderFaction,
            int settlementId,
            string traderLabel,
            int now,
            int dealPrice)
        {
            statue.EnsureOriginalFactionRecorded(inner.HomeFaction ?? inner.Faction);
            statue.RecordTradeTransaction(
                AsfrStatueTradeOwnership.Trader,
                statue.TradeOrigin,
                traderFaction,
                trader != null && trader.TraderKind != null ? trader.TraderKind.defName : string.Empty,
                now,
                dealPrice,
                settlementId);

            // Selling clears any unapplied pending join from an earlier purchase.
            statue.ClearPendingJoinIdentity();

            bool isAnimal = AsfrAnimalRules.IsAnimalSubject(inner);
            if (!isAnimal)
            {
                // Section 7.3 + Fix1: Selling a humanlike living statue triggers vanilla SoldSlave
                // once per sale transaction (duplicate callbacks or reloads while still sold do not
                // double-fire; buying the statue back resets the lock so a new sale settles again).
                if (!statue.SoldSlaveSettled)
                {
                    statue.MarkSoldSlaveSettled(now);
                    SoldSlaveSettledEventCount++;

                    if (Find.HistoryEventsManager != null && HistoryEventDefOf.SoldSlave != null)
                    {
                        HistoryEvent ev = playerNegotiator != null
                            ? new HistoryEvent(
                                HistoryEventDefOf.SoldSlave,
                                playerNegotiator.Named(HistoryEventArgsNames.Doer))
                            : new HistoryEvent(HistoryEventDefOf.SoldSlave);
                        Find.HistoryEventsManager.RecordEvent(ev);
                    }

                    if (!ModsConfig.IdeologyActive)
                    {
                        GiveVanillaKnowPrisonerSoldThought(inner);
                    }

                    // Fix1: Do NOT record TaleDefOf.SoldPrisoner referencing inner, because trader
                    // departure / settlement restock discards inner (Destroy + Discard), which would
                    // leave a dangling "otherPawn" reference in TaleManager on save/reload.
                    if (inner.relations != null && playerNegotiator != null)
                    {
                        inner.relations.Notify_PawnSold(playerNegotiator);
                    }
                }

                // Transfer ownership out of player colony so the sold human never lingers
                // in player lists, while staying solely inside statue.innerContainer.
                if (inner.ownership != null)
                {
                    inner.ownership.UnclaimAll();
                }

                Faction player = Faction.OfPlayerSilentFail;
                if (player != null
                    && (inner.Faction == player
                        || inner.IsPrisonerOfColony
                        || inner.IsSlaveOfColony
                        || inner.HostFaction == player))
                {
                    if (inner.guest != null)
                    {
                        inner.guest.SetGuestStatus(null);
                    }

                    Faction buyerFaction = traderFaction != null && traderFaction != player
                        ? traderFaction
                        : null;
                    if (inner.Faction != buyerFaction)
                    {
                        inner.SetFaction(buyerFaction, null);
                    }
                }
            }
            else
            {
                // Section 7.4: Animal sales NEVER trigger SoldSlave. Record pre-sale ownership
                // so a same-settlement buyback + unseal restores player ownership cleanly.
                Faction player = Faction.OfPlayerSilentFail;
                bool wasPlayerOwned = player != null && inner.Faction == player;
                if (wasPlayerOwned)
                {
                    statue.SetAnimalPlayerOwnedBeforeSale(true);
                }
                else if (settlementId < 0)
                {
                    statue.SetAnimalPlayerOwnedBeforeSale(false);
                }

                if (inner.relations != null && playerNegotiator != null)
                {
                    inner.relations.Notify_PawnSold(playerNegotiator);
                }

                Faction buyerFaction = traderFaction != null && traderFaction != player
                    ? traderFaction
                    : null;
                if (inner.Faction != buyerFaction)
                {
                    inner.SetFaction(buyerFaction, null);
                }
            }

            // Sole ownership invariant: inner Pawn stays inside statue.innerContainer, never in WorldPawns.
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(inner))
            {
                Find.WorldPawns.RemovePawn(inner);
            }

            statue.RecordObjectiveEvent(
                "MEASFR_StatueEvt_SoldToTrader",
                playerNegotiator != null ? playerNegotiator.LabelShort : "Player",
                traderLabel,
                dealPrice + " silver");

            if (Find.ColonistBar != null)
            {
                Find.ColonistBar.MarkColonistsDirty();
            }
        }

        private static void HandlePlayerBuys(
            Thing_AsfrLivingStatue statue,
            Pawn inner,
            ITrader trader,
            Faction traderFaction,
            int settlementId,
            string traderLabel,
            int now,
            int dealPrice)
        {
            bool isSameSettlementBuyback = settlementId >= 0
                && statue.LastSoldToSettlementId == settlementId;

            AsfrStatueTradeOrigin newOrigin = isSameSettlementBuyback
                ? AsfrStatueTradeOrigin.SettlementBuyback
                : AsfrStatueTradeOrigin.TraderPurchased;

            statue.RecordTradeTransaction(
                AsfrStatueTradeOwnership.Player,
                newOrigin,
                traderFaction ?? statue.SellerFaction,
                trader != null && trader.TraderKind != null
                    ? trader.TraderKind.defName
                    : statue.SellerTraderKindDefName,
                now,
                dealPrice,
                statue.LastSoldToSettlementId);

            // Fix1: Buying / buying back resets the per-sale SoldSlave anti-duplicate lock
            // so a subsequent new sale transaction settles SoldSlave and mood again.
            statue.ResetSoldSlaveSettledForBuyback();

            // Section 8.5: Do NOT change inner Pawn's faction on purchase; record pending join
            // identity to be applied once upon successful unsealing.
            if (!AsfrAnimalRules.IsAnimalSubject(inner))
            {
                statue.SetPendingJoinIdentity(
                    AsfrTradeRules.ResolvePurchaseHumanJoinIdentity(ModsConfig.IdeologyActive));
            }
            else
            {
                if (isSameSettlementBuyback && statue.AnimalPlayerOwnedBeforeSale)
                {
                    statue.SetPendingJoinIdentity(AsfrPendingJoinIdentity.PlayerAnimal);
                }
                else
                {
                    statue.ClearPendingJoinIdentity();
                }
            }

            // Section 4.1: Trader-bought statues must always be allowed (not forbidden).
            statue.SetForbidden(false, false);

            statue.RecordObjectiveEvent(
                "MEASFR_StatueEvt_BoughtFromTrader",
                "Player",
                traderLabel,
                dealPrice + " silver");
        }

        /// <summary>
        /// Applies the statue's pending post-unseal join identity EXACTLY ONCE, only after
        /// physical unsealing (TryReleasePawn + recovery start) has irrevocably committed.
        /// Never called on rolled-back unseal attempts.
        /// </summary>
        public static bool ApplyPendingJoinAfterUnseal(Thing_AsfrLivingStatue statue, Pawn releasedPawn)
        {
            if (statue == null
                || releasedPawn == null
                || releasedPawn.Dead
                || releasedPawn.Destroyed
                || statue.PendingJoinApplied
                || statue.PendingJoinIdentity == AsfrPendingJoinIdentity.None)
            {
                return false;
            }

            AsfrPendingJoinIdentity identity = statue.PendingJoinIdentity;
            // Mark applied immediately before mutating Pawn state so exceptions or reloads
            // can never apply this join identity a second time.
            statue.MarkPendingJoinApplied();

            Faction player = Faction.OfPlayerSilentFail;
            if (player == null)
            {
                return false;
            }

            try
            {
                switch (identity)
                {
                    case AsfrPendingJoinIdentity.Slave:
                        ApplyHumanSlaveOrColonistJoin(statue, releasedPawn, player, preferSlave: ModsConfig.IdeologyActive);
                        break;

                    case AsfrPendingJoinIdentity.Colonist:
                        ApplyHumanSlaveOrColonistJoin(statue, releasedPawn, player, preferSlave: false);
                        break;

                    case AsfrPendingJoinIdentity.Prisoner:
                        if (releasedPawn.guest != null)
                        {
                            if (releasedPawn.Faction == player)
                            {
                                Faction nonPlayer = FindNonPlayerOriginFaction(statue, player);
                                releasedPawn.SetFaction(nonPlayer, null);
                            }

                            releasedPawn.guest.SetGuestStatus(player, GuestStatus.Prisoner);
                        }
                        break;

                    case AsfrPendingJoinIdentity.PlayerAnimal:
                        if (releasedPawn.Faction != player)
                        {
                            releasedPawn.SetFaction(player, null);
                        }
                        break;

                    default:
                        return false;
                }

                PendingJoinAppliedEventCount++;
                if (Find.ColonistBar != null)
                {
                    Find.ColonistBar.MarkColonistsDirty();
                }

                return true;
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Failed to apply pending join identity (" + identity + ") for pawn "
                    + releasedPawn.LabelShort + ": " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        private static void ApplyHumanSlaveOrColonistJoin(
            Thing_AsfrLivingStatue statue,
            Pawn releasedPawn,
            Faction player,
            bool preferSlave)
        {
            if (preferSlave && releasedPawn.guest != null)
            {
                // Vanilla Pawn_GuestTracker.SetGuestStatus(OfPlayer, Slave) requires
                // pawn.Faction != Faction.OfPlayer so slaveFactionInt records the origin faction.
                if (releasedPawn.Faction == player || releasedPawn.Faction == null)
                {
                    Faction originFaction = FindNonPlayerOriginFaction(statue, player);
                    if (originFaction != null && releasedPawn.Faction != originFaction)
                    {
                        releasedPawn.SetFaction(originFaction, null);
                    }
                }

                if (releasedPawn.Faction != player)
                {
                    releasedPawn.guest.SetGuestStatus(player, GuestStatus.Slave);
                    return;
                }
            }

            // Without Ideology (or if no non-player origin faction exists), join as colonist.
            if (releasedPawn.guest != null)
            {
                releasedPawn.guest.SetGuestStatus(null);
            }

            if (releasedPawn.Faction != player)
            {
                releasedPawn.SetFaction(player, null);
            }
        }

        private static Faction FindNonPlayerOriginFaction(Thing_AsfrLivingStatue statue, Faction player)
        {
            if (statue != null)
            {
                if (statue.OriginalFaction != null && statue.OriginalFaction != player)
                {
                    return statue.OriginalFaction;
                }

                if (statue.SellerFaction != null && statue.SellerFaction != player)
                {
                    return statue.SellerFaction;
                }
            }

            if (Find.FactionManager != null)
            {
                foreach (Faction f in Find.FactionManager.AllFactions)
                {
                    if (f != null && f != player && f.def != null && f.def.humanlikeFaction && !f.def.hidden)
                    {
                        return f;
                    }
                }
            }

            return null;
        }

        private static void GiveVanillaKnowPrisonerSoldThought(Pawn soldPawn)
        {
            ThoughtDef knowPrisonerSold = DefDatabase<ThoughtDef>.GetNamedSilentFail("KnowPrisonerSold");
            if (knowPrisonerSold == null)
            {
                return;
            }

            List<Pawn> colonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists;
            if (colonists == null)
            {
                return;
            }

            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn c = colonists[i];
                if (c == null
                    || c == soldPawn
                    || c.Dead
                    || c.needs == null
                    || c.needs.mood == null
                    || c.needs.mood.thoughts == null
                    || c.needs.mood.thoughts.memories == null)
                {
                    continue;
                }

                c.needs.mood.thoughts.memories.TryGainMemory(knowPrisonerSold);
            }
        }

        private static int ResolveCurrentTradePrice(Thing_AsfrLivingStatue statue, TradeAction action)
        {
            int snapshotPrice;
            if (statue != null
                && activeDealPricesByStatueId != null
                && activeDealPricesByStatueId.TryGetValue(statue.thingIDNumber, out snapshotPrice))
            {
                return snapshotPrice;
            }

            return statue != null ? Mathf.RoundToInt(statue.MarketValue) : 0;
        }

        internal static int GetSettlementId(ITrader trader)
        {
            Settlement settlement = trader as Settlement;
            if (settlement != null)
            {
                return settlement.ID;
            }

            Settlement_TraderTracker tracker = trader as Settlement_TraderTracker;
            if (tracker != null && tracker.settlement != null)
            {
                return tracker.settlement.ID;
            }

            return -1;
        }

        internal static string ResolveTraderDisplayLabel(ITrader trader)
        {
            if (trader == null)
            {
                return MindExpansionText.T("MEASFR_Source_TraderStock");
            }

            if (trader.TraderKind != null && !string.IsNullOrEmpty(trader.TraderKind.label))
            {
                return trader.TraderKind.LabelCap;
            }

            if (!string.IsNullOrEmpty(trader.TraderName))
            {
                return trader.TraderName;
            }

            return MindExpansionText.T("MEASFR_Source_TraderStock");
        }
    }
}
