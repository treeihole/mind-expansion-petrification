using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using MindExpansion;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Alpha.3 Task D: Clamps StatPart_Health durability discount for living statues to >= 0.35
    /// and formats the durability line in MarketValue explanation.
    /// </summary>
    [HarmonyPatch(typeof(StatPart_Curve), nameof(StatPart_Curve.TransformValue))]
    internal static class Patch_AsfrStatueMarketValueHealthTransform
    {
        [HarmonyPrefix]
        private static bool Prefix(StatPart_Curve __instance, StatRequest req, ref float val)
        {
            if (!(__instance is StatPart_Health) || !req.HasThing)
            {
                return true;
            }

            Thing_AsfrLivingStatue statue = req.Thing as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return true;
            }

            val *= AsfrStatueValueRules.GetDurabilityMarketValueFactor(statue);
            return false;
        }
    }

    [HarmonyPatch(typeof(StatPart_Curve), nameof(StatPart_Curve.ExplanationPart))]
    internal static class Patch_AsfrStatueMarketValueHealthExplanation
    {
        [HarmonyPrefix]
        private static bool Prefix(StatPart_Curve __instance, StatRequest req, ref string __result)
        {
            if (!(__instance is StatPart_Health) || !req.HasThing)
            {
                return true;
            }

            Thing_AsfrLivingStatue statue = req.Thing as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return true;
            }

            float factor = AsfrStatueValueRules.GetDurabilityMarketValueFactor(statue);
            __result = MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Durability",
                Mathf.RoundToInt(factor * 100f));
            return false;
        }
    }

    /// <summary>
    /// Alpha.3 Task D: Replaces the unfinalized MarketValue explanation on living statues with
    /// the exact component breakdown (material + inner subject + residual gear).
    /// </summary>
    [HarmonyPatch(typeof(StatWorker_MarketValue), nameof(StatWorker_MarketValue.GetExplanationUnfinalized))]
    internal static class Patch_AsfrStatueMarketValueBreakdownExplanation
    {
        [HarmonyPrefix]
        private static bool Prefix(StatRequest req, ref string __result)
        {
            if (!req.HasThing)
            {
                return true;
            }

            Thing_AsfrLivingStatue statue = req.Thing as Thing_AsfrLivingStatue;
            if (statue == null || !statue.HasInnerPawn)
            {
                return true;
            }

            AsfrStatueValueBreakdown b = AsfrStatueValueRules.ComputeBreakdown(statue);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Material",
                Mathf.RoundToInt(b.materialValue).ToString("N0")));
            sb.AppendLine(MindExpansionText.T(
                b.isAnimal ? "MEASFR_Stat_ValueBreakdown_InnerAnimal" : "MEASFR_Stat_ValueBreakdown_InnerHuman",
                Mathf.RoundToInt(b.innerPawnContribution).ToString("N0"),
                Mathf.RoundToInt(b.innerPawnRawValue).ToString("N0"),
                Mathf.RoundToInt(b.subjectFactor * 100f)));
            sb.Append(MindExpansionText.T(
                "MEASFR_Stat_ValueBreakdown_Gear",
                Mathf.RoundToInt(b.residualGearContribution).ToString("N0")));
            __result = sb.ToString();
            return false;
        }
    }

    /// <summary>
    /// Alpha.3 Task E: Enforces living-statue sellability rules across stockpile, orbital beacon,
    /// and player caravan trade venues (excludes display stand, forbidden, pending gear release,
    /// unseal queued, invalid shell, gift mode, and anti-slavery ideology traders).
    /// </summary>
    [HarmonyPatch(typeof(TradeUtility), nameof(TradeUtility.PlayerSellableNow))]
    internal static class Patch_AsfrStatuePlayerSellableNow
    {
        [HarmonyPostfix]
        private static void Postfix(Thing t, ITrader trader, ref bool __result)
        {
            if (!__result)
            {
                return;
            }

            Thing_AsfrLivingStatue statue = t as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return;
            }

            bool giftMode = TradeSession.Active && TradeSession.giftMode;
            string _;
            if (!AsfrTradeRules.CanPlayerSellStatue(statue, trader, giftMode, out _))
            {
                __result = false;
            }
        }
    }

    /// <summary>
    /// Alpha.3 Task E: Anti-slavery ideology traders neither buy nor sell living statues,
    /// and gift mode never accepts living statues.
    /// </summary>
    [HarmonyPatch(typeof(Tradeable), nameof(Tradeable.TraderWillTrade), MethodType.Getter)]
    internal static class Patch_AsfrTradeableTraderWillTrade
    {
        [HarmonyPostfix]
        private static void Postfix(Tradeable __instance, ref bool __result)
        {
            if (!__result || __instance == null || !__instance.HasAnyThing)
            {
                return;
            }

            Thing_AsfrLivingStatue statue = __instance.AnyThing as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return;
            }

            if (TradeSession.Active && TradeSession.giftMode)
            {
                __result = false;
                return;
            }

            if (TradeSession.Active
                && TradeSession.trader != null
                && AsfrTradeRules.IsAntiSlaveryFaction(TradeSession.trader.Faction))
            {
                __result = false;
            }
        }
    }

    /// <summary>
    /// Alpha.3 Task D/E: Opens the per-instance Dialog_InfoCard(statue) in the trade dialog so
    /// players inspect the actual inner Pawn, loyalty, health, and price breakdown rather than
    /// the generic ThingDef.
    /// </summary>
    [HarmonyPatch(typeof(Tradeable), nameof(Tradeable.NewInfoDialog), MethodType.Getter)]
    internal static class Patch_AsfrTradeableInfoDialog
    {
        [HarmonyPrefix]
        private static bool Prefix(Tradeable __instance, ref Window __result)
        {
            if (__instance == null || !__instance.HasAnyThing)
            {
                return true;
            }

            Thing_AsfrLivingStatue statue = __instance.AnyThing as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return true;
            }

            __result = new Dialog_InfoCard(statue);
            return false;
        }
    }

    /// <summary>
    /// Alpha.3 Task E: Connects selling a humanlike living statue to vanilla TradeUI's
    /// NegotiatorWillNotTradeSlaves disable bar and tooltip when the negotiator's ideology
    /// forbids SoldSlave. Animal statues are unaffected by slavery precepts.
    /// </summary>
    [HarmonyPatch(typeof(TransferableUIUtility), nameof(TransferableUIUtility.TradeIsPlayerSellingToSlavery))]
    internal static class Patch_AsfrStatueSellingToSlaveryUi
    {
        [HarmonyPostfix]
        private static void Postfix(Tradeable trad, Faction traderFaction, ref bool __result)
        {
            if (__result || trad == null || !trad.HasAnyThing)
            {
                return;
            }

            if (trad.CountHeldBy(Transactor.Colony) <= 0)
            {
                return;
            }

            Thing_AsfrLivingStatue statue = trad.AnyThing as Thing_AsfrLivingStatue;
            if (statue != null && AsfrTradeRules.IsHumanStatue(statue))
            {
                // Section 7.3: Even if buyer is the inner Pawn's original faction, do not treat
                // as a ransom exception; always apply slavery sale rules.
                __result = true;
            }
        }
    }

    /// <summary>
    /// Alpha.3 Tasks D/E/F: Draws compact trade-row badges for living statues (slave sale icon
    /// when selling human statue, post-unseal join status & unwaveringly loyal warning when buying).
    /// </summary>
    [HarmonyPatch(typeof(TransferableUIUtility), nameof(TransferableUIUtility.DrawCaptiveTradeInfo))]
    internal static class Patch_AsfrStatueCaptiveTradeInfo
    {
        [HarmonyPostfix]
        private static void Postfix(Transferable trad, ITrader trader, Rect rect, ref float curX)
        {
            Tradeable tradeable = trad as Tradeable;
            if (tradeable == null || !tradeable.HasAnyThing)
            {
                return;
            }

            Thing_AsfrLivingStatue statue = tradeable.AnyThing as Thing_AsfrLivingStatue;
            if (statue == null || !statue.HasInnerPawn)
            {
                return;
            }

            bool fromColony = tradeable.CountHeldBy(Transactor.Colony) > 0;
            bool fromTrader = tradeable.CountHeldBy(Transactor.Trader) > 0;

            if (fromColony && AsfrTradeRules.IsHumanStatue(statue))
            {
                Rect iconRect = new Rect(curX - 24f, (rect.height - 24f) / 2f, 24f, 24f);
                curX -= 24f;
                GUI.DrawTexture(iconRect, GuestUtility.SlaveIcon);
                if (Mouse.IsOver(iconRect))
                {
                    TooltipHandler.TipRegion(iconRect, MindExpansionText.T("MEASFR_TradeInfo_SellHumanConsequence"));
                }
            }

            if (fromTrader)
            {
                string joinLabel = statue.GetPostUnsealIdentityLabel(forPreviewBuy: true);
                if (statue.IsInnerPawnUnwaveringlyLoyal)
                {
                    joinLabel = joinLabel + " · " + MindExpansionText.T("MEASFR_TradeInfo_UnwaveringlyLoyalShort");
                }

                float width = Mathf.Min(190f, Text.CalcSize(joinLabel).x + 8f);
                Rect badgeRect = new Rect(curX - width, 0f, width, rect.height);
                curX -= width;
                Widgets.Label(badgeRect, joinLabel);
                if (Mouse.IsOver(badgeRect))
                {
                    Widgets.DrawHighlight(badgeRect);
                    TooltipHandler.TipRegion(
                        badgeRect,
                        statue.BuildTradeDisclosureSummary(previewBuyFromTrader: true, previewSellToTrader: false));
                }
            }
        }
    }

    /// <summary>
    /// Alpha.3 Task E: Hard deal-execution guard blocking:
    /// 1) Any gift-mode transfer of a living statue;
    /// 2) Any sale of a humanlike living statue when the negotiator's ideology forbids SoldSlave;
    /// 3) Any sale of a living statue that became unsellable before clicking Accept.
    /// </summary>
    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.TryExecute))]
    internal static class Patch_AsfrTradeDealExecuteGuard
    {
        [HarmonyPrefix]
        private static bool Prefix(TradeDeal __instance, ref bool actuallyTraded, ref bool __result)
        {
            if (__instance == null || __instance.AllTradeables == null || !TradeSession.Active)
            {
                return true;
            }

            List<Tradeable> list = __instance.AllTradeables;
            for (int i = 0; i < list.Count; i++)
            {
                Tradeable trad = list[i];
                if (trad == null || !trad.HasAnyThing || trad.ActionToDo == TradeAction.None)
                {
                    continue;
                }

                Thing_AsfrLivingStatue statue = trad.AnyThing as Thing_AsfrLivingStatue;
                if (statue == null)
                {
                    continue;
                }

                if (TradeSession.giftMode)
                {
                    Messages.Message(
                        MindExpansionText.T("MEASFR_Trade_CannotGift"),
                        MessageTypeDefOf.RejectInput,
                        false);
                    actuallyTraded = false;
                    __result = false;
                    return false;
                }

                if (TradeSession.trader != null && AsfrTradeRules.IsAntiSlaveryFaction(TradeSession.trader.Faction))
                {
                    Messages.Message(
                        MindExpansionText.T("MEASFR_Trade_TraderAntiSlavery"),
                        MessageTypeDefOf.RejectInput,
                        false);
                    actuallyTraded = false;
                    __result = false;
                    return false;
                }

                if (trad.ActionToDo == TradeAction.PlayerSells)
                {
                    string reasonKey;
                    if (!AsfrTradeRules.CanPlayerSellStatue(statue, TradeSession.trader, false, out reasonKey))
                    {
                        Messages.Message(
                            MindExpansionText.T(reasonKey ?? "MEASFR_Trade_InvalidState"),
                            MessageTypeDefOf.RejectInput,
                            false);
                        actuallyTraded = false;
                        __result = false;
                        return false;
                    }

                    if (AsfrTradeRules.IsHumanStatue(statue)
                        && AsfrTradeRules.IsNegotiatorUnwillingToSellHumanStatue(TradeSession.playerNegotiator))
                    {
                        Messages.Message(
                            MindExpansionText.T(
                                "MEASFR_Trade_NegotiatorRefusesSlaveSale",
                                TradeSession.playerNegotiator != null ? TradeSession.playerNegotiator.LabelShort : "?"),
                            MessageTypeDefOf.RejectInput,
                            false);
                        actuallyTraded = false;
                        __result = false;
                        return false;
                    }
                }
            }

            AsfrTradeSettlement.BeginDealPriceSnapshot(__instance);
            return true;
        }

        [HarmonyFinalizer]
        private static void Finalizer()
        {
            AsfrTradeSettlement.EndDealPriceSnapshot();
        }
    }

    /// <summary>
    /// Alpha.3 Task E (Section 7.5): Blocks transport-pod / shuttle gifting when any pod carries
    /// a living statue, preventing gifts from bypassing SoldSlave precepts and mood consequences.
    /// </summary>
    [HarmonyPatch(typeof(TransportersArrivalAction_GiveGift), nameof(TransportersArrivalAction_GiveGift.CanGiveGiftTo))]
    internal static class Patch_AsfrBlockTransportPodStatueGift
    {
        [HarmonyPostfix]
        private static void Postfix(IEnumerable<IThingHolder> pods, Settlement settlement, ref FloatMenuAcceptanceReport __result)
        {
            if (!__result.Accepted || pods == null)
            {
                return;
            }

            if (ContainsLivingStatue(pods))
            {
                __result = FloatMenuAcceptanceReport.WithFailReason(
                    MindExpansionText.T("MEASFR_Trade_CannotGift"));
            }
        }

        internal static bool ContainsLivingStatue(IEnumerable<IThingHolder> holders)
        {
            if (holders == null)
            {
                return false;
            }

            foreach (IThingHolder holder in holders)
            {
                if (holder == null)
                {
                    continue;
                }

                ThingOwner things = holder.GetDirectlyHeldThings();
                if (things == null)
                {
                    continue;
                }

                for (int i = 0; i < things.Count; i++)
                {
                    if (things[i] is Thing_AsfrLivingStatue)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Defensive gift-execution guards on FactionGiftUtility so no caller (caravan gift, pod
    /// gift, or scripted call) can ever gift or destroy a living statue for goodwill.
    /// </summary>
    [HarmonyPatch(typeof(FactionGiftUtility), nameof(FactionGiftUtility.GiveGift), new[] { typeof(List<ActiveTransporterInfo>), typeof(Settlement) })]
    internal static class Patch_AsfrGuardPodGiveGift
    {
        [HarmonyPrefix]
        private static bool Prefix(List<ActiveTransporterInfo> pods)
        {
            if (pods == null)
            {
                return true;
            }

            for (int i = 0; i < pods.Count; i++)
            {
                ActiveTransporterInfo pod = pods[i];
                if (pod == null || pod.innerContainer == null)
                {
                    continue;
                }

                for (int j = 0; j < pod.innerContainer.Count; j++)
                {
                    if (pod.innerContainer[j] is Thing_AsfrLivingStatue)
                    {
                        Messages.Message(
                            MindExpansionText.T("MEASFR_Trade_CannotGift"),
                            MessageTypeDefOf.RejectInput,
                            false);
                        return false;
                    }
                }
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(FactionGiftUtility), nameof(FactionGiftUtility.GiveGift), new[] { typeof(List<Tradeable>), typeof(Faction), typeof(GlobalTargetInfo) })]
    internal static class Patch_AsfrGuardTradeableGiveGift
    {
        [HarmonyPrefix]
        private static bool Prefix(List<Tradeable> tradeables)
        {
            if (tradeables == null)
            {
                return true;
            }

            for (int i = 0; i < tradeables.Count; i++)
            {
                Tradeable trad = tradeables[i];
                if (trad != null
                    && trad.ActionToDo == TradeAction.PlayerSells
                    && trad.HasAnyThing
                    && trad.AnyThing is Thing_AsfrLivingStatue)
                {
                    Messages.Message(
                        MindExpansionText.T("MEASFR_Trade_CannotGift"),
                        MessageTypeDefOf.RejectInput,
                        false);
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Marks TradeShip.Depart and Settlement_TraderTracker.TryDestroyStock as clean trader-stock
    /// disposal scopes so unsold or sold statues discard their inner Pawn cleanly with zero
    /// WorldPawn or ActiveByPawnId residue.
    /// </summary>
    [HarmonyPatch(typeof(TradeShip), nameof(TradeShip.Depart))]
    internal static class Patch_AsfrTradeShipDepartDisposalScope
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            AsfrTradeLifecycle.EnterTraderStockDisposal();
        }

        [HarmonyFinalizer]
        private static void Finalizer()
        {
            AsfrTradeLifecycle.ExitTraderStockDisposal();
        }
    }

    [HarmonyPatch(typeof(Settlement_TraderTracker), nameof(Settlement_TraderTracker.TryDestroyStock))]
    internal static class Patch_AsfrSettlementDestroyStockDisposalScope
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            AsfrTradeLifecycle.EnterTraderStockDisposal();
        }

        [HarmonyFinalizer]
        private static void Finalizer()
        {
            AsfrTradeLifecycle.ExitTraderStockDisposal();
        }
    }
}
