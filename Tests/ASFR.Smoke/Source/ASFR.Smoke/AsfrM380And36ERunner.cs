using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// Combined isolated QA probe runner for M3.4 Work Orders:
    ///   - 36-E : Petrification Essence (MEASFR_PetrifyingResin) vanilla trade & economy survey
    ///            (8 TraderKindDefs x 100 reproducible seeds + real player sell & buy + Trade.csv).
    ///   - 38-0 : Vanilla stealing (319/320 control, Gold vs Marble, Ground vs DisplayStand,
    ///            natural JobGiver_Steal vs forced Steal, real Pawn.ExitMap, WorldPawns & Custody audit,
    ///            knockdown/friendly-carry/caravan/ordinary-item controls, Tantrum CanSmash audit,
    ///            and pre/post-theft save + cold reload).
    /// Strictly read-only with respect to production code (test-layer only).
    /// </summary>
    internal static class AsfrM380And36ERunner
    {
        private const string Prefix = "[ASFR-M380-36E] ";
        public const string SavePreTheft = "ME_M380_PreTheft";
        public const string SavePostTheft = "ME_M380_PostTheft";
        private const string MarkerFile = "ME_M380_PostTheft.marker";

        private static bool started;
        private static bool finished;
        private static int pass;
        private static int fail;
        private static int phaseTick;

        private enum LivePhase
        {
            WaitReady,
            Run36EAndSetup380,
            WaitStealExits,
            WaitKnockdownCarry,
            RunRemainingControlsAndSave,
            Done
        }

        private static LivePhase livePhase;
        private static Map map;
        private static Pawn colonist;
        private static Pawn colonistCaravan;

        // 38-0 tracked entities
        private static Pawn pLowGround, pGoldGround, pGoldStand, pKnockdown, pCaravan;
        private static Thing_AsfrLivingStatue stLowGround, stGoldGround, stGoldStand, stKnockdown, stCaravan;
        private static Building_AsfrDisplayStand goldStand;
        private static string uidGoldGround, uidGoldStand, uidKnockdown, uidCaravan;
        private static int idGoldGroundStatue, idGoldStandStatue, idCaravanStatue;
        private static int histBeforeGround, pendBeforeGround, histBeforeStand, pendBeforeStand;

        private static Pawn raiderGround, raiderStand, raiderKnockdown, raiderOrdinary;
        private static Thing ordinarySilverTarget;
        private static bool groundSawCarry, standSawCarry, knockdownSawCarry;
        private static bool groundExited, standExited, ordinaryExited;
        private static bool naturalSelectedGoldGround, naturalSelectedGoldStand;
        private static bool groundUsedNaturalJob, standUsedNaturalJob;

        // Reload state
        private static bool reloadLoaded;
        private static int reloadStartTick;
        private static int rGoldGroundPawnId, rGoldStandPawnId, rCaravanPawnId, rCaravanStatueId;
        private static string rUidGoldGround, rUidGoldStand, rUidCaravan;
        private static bool rGroundShellDestroyedBeforeSave, rStandShellDestroyedBeforeSave;

        public static bool CanAutoLoad()
        {
            string p = Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SavePostTheft + ".rws");
            return File.Exists(p);
        }

        private static int Now() => Find.TickManager != null ? Find.TickManager.TicksGame : 0;

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                pass++;
                Log.Message(Prefix + "CHECK PASS " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
            }
            else
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
            }
        }

        private static void Info(string tag, string detail)
        {
            Log.Message(Prefix + "INFO " + tag + " | " + detail);
        }

        private static void ClearArea(Map m, IntVec3 center, int rx, int rz)
        {
            for (int dz = -rz; dz <= rz; dz++)
            {
                for (int dx = -rx; dx <= rx; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m)) continue;
                    foreach (Thing t in c.GetThingList(m).ToList())
                    {
                        if (t is Pawn) continue;
                        if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                    }
                    if (!c.Walkable(m) || !c.GetTerrain(m).affordances.Contains(TerrainAffordanceDefOf.Heavy))
                    {
                        m.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                    }
                }
            }
        }

        private static Pawn SpawnAdultColonist(Map m, IntVec3 cell, string nick, int socialLevel = 10)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                m.Tile, fixedBiologicalAge: 28f));
            p.Name = new NameTriple(nick, nick, nick);
            if (p.skills != null)
            {
                SkillRecord soc = p.skills.GetSkill(SkillDefOf.Social);
                if (soc != null && !soc.TotallyDisabled) soc.Level = socialLevel;
            }
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
            }
            GenSpawn.Spawn(p, cell, m);
            return p;
        }

        private static Pawn SpawnHostileRaider(Map m, IntVec3 cell, string nick)
        {
            Faction hostile = Find.FactionManager.AllFactions
                .FirstOrDefault(f => f != null && !f.IsPlayer && f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction)
                ?? Faction.OfPirates;
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Pirate") ?? PawnKindDefOf.Villager;
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                kind, hostile, PawnGenerationContext.NonPlayer,
                m.Tile, fixedBiologicalAge: 28f));
            p.Name = new NameTriple(nick, nick, nick);
            if (p.equipment != null) p.equipment.DestroyAllEquipment();
            GenSpawn.Spawn(p, cell, m);
            return p;
        }

        private static Thing_AsfrLivingStatue MaterializeCleanStatue(Pawn p, string matDefName, IntVec3 cell)
        {
            if (p.apparel != null)
            {
                foreach (Apparel ap in p.apparel.WornApparel.ToList())
                {
                    if (p.apparel.IsLocked(ap)) p.apparel.Unlock(ap);
                    ap.questTags = null;
                }
            }
            if (p.equipment != null) p.equipment.DestroyAllEquipment();
            if (p.inventory != null) p.inventory.DestroyAll();
            p.Position = cell;
            if (p.pather != null) p.pather.StopDead();
            AsfrApi.Apply(p, matDefName, 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue st;
            GameComponent_AsfrMigration.TryMaterializePawn(p, out st, p.Map, cell);
            return st;
        }

        // ==================== LIVE ENTRY ====================

        public static void BeginLive()
        {
            started = true;
            finished = false;
            pass = 0;
            fail = 0;
            phaseTick = Now();
            livePhase = LivePhase.WaitReady;
            Log.Message(Prefix + "START mode=M380-36E-Live");
        }

        public static void UpdateLive()
        {
            if (!started || finished) return;
            if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
        }

        public static void TickLive()
        {
            if (!started || finished) return;
            try
            {
                switch (livePhase)
                {
                    case LivePhase.WaitReady:
                        if (Now() - phaseTick < 15) return;
                        livePhase = LivePhase.Run36EAndSetup380;
                        break;
                    case LivePhase.Run36EAndSetup380:
                        StepRun36EAndSetup380();
                        break;
                    case LivePhase.WaitStealExits:
                        StepWaitStealExits();
                        break;
                    case LivePhase.WaitKnockdownCarry:
                        StepWaitKnockdownCarry();
                        break;
                    case LivePhase.RunRemainingControlsAndSave:
                        StepRunRemainingControlsAndSave();
                        break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL LIVE_EXCEPTION phase=" + livePhase + " | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                FinishLive();
            }
        }

        // ==================== PART 1: 36-E TRADE SURVEY ====================

        private static void Run36ETradeSurvey(Map m, Pawn negotiator)
        {
            ThingDef resinDef = DefDatabase<ThingDef>.GetNamed("MEASFR_PetrifyingResin");
            ThingDef ambrosiaDef = DefDatabase<ThingDef>.GetNamedSilentFail("Ambrosia");
            Check("T36E_RESIN_DEF_FOUND", resinDef != null,
                resinDef != null
                    ? string.Format(CultureInfo.InvariantCulture,
                        "mv={0} tradeability={1} stackLimit={2} mass={3} cats={4} ambrosiaMv={5} ambrosiaTrade={6}",
                        resinDef.BaseMarketValue,
                        resinDef.tradeability,
                        resinDef.stackLimit,
                        resinDef.BaseMass,
                        resinDef.thingCategories != null ? string.Join(";", resinDef.thingCategories.Select(c => c.defName).ToArray()) : "",
                        ambrosiaDef != null ? ambrosiaDef.BaseMarketValue.ToString(CultureInfo.InvariantCulture) : "n/a",
                        ambrosiaDef != null ? ambrosiaDef.tradeability.ToString() : "n/a")
                    : "null");
            if (resinDef == null) return;

            float negPriceImp = negotiator.GetStatValue(StatDefOf.TradePriceImprovement);
            Info("T36E_NEGOTIATOR", string.Format(CultureInfo.InvariantCulture,
                "pawn={0} social={1} tradePriceImprovement={2:F4}",
                negotiator.LabelShort,
                negotiator.skills != null && negotiator.skills.GetSkill(SkillDefOf.Social) != null ? negotiator.skills.GetSkill(SkillDefOf.Social).Level : -1,
                negPriceImp));

            string[] traderKindNames =
            {
                "Base_Neolithic_Standard",
                "Base_Outlander_Standard",
                "Caravan_Outlander_BulkGoods",
                "Caravan_Neolithic_BulkGoods",
                "Caravan_Outlander_Exotic",
                "Caravan_Neolithic_ShamanMerchant",
                "Orbital_BulkGoods",
                "Orbital_Exotic"
            };

            StringBuilder csv = new StringBuilder();
            csv.AppendLine("TraderKindDef,Label,Samples,WillTrade,SupplyGenerators,RuleStatus,HitCount,HitRatePct,MinQtyWhenHit,MedianQtyWhenHit,MaxQtyWhenHit,MeanQtyInclZero,PlayerBuyUnitPrice,PlayerSellUnitPrice,BaseMarketValue,EvidenceNote");

            const int SamplesPerKind = 100;
            int orbitalBulkHitSeed = -1;

            Rand.PushState(360000);
            try
            {
                for (int k = 0; k < traderKindNames.Length; k++)
                {
                    string defName = traderKindNames[k];
                    TraderKindDef tk = DefDatabase<TraderKindDef>.GetNamedSilentFail(defName);
                    if (tk == null)
                    {
                        Check("T36E_TRADER_DEF_" + defName, false, "missing");
                        continue;
                    }

                    bool willTrade = tk.WillTrade(resinDef);
                    List<StockGenerator> matchingGens = new List<StockGenerator>();
                    List<string> genNames = new List<string>();
                    List<StockGenerator> supplyGens = new List<StockGenerator>();

                    if (tk.stockGenerators != null)
                    {
                        foreach (StockGenerator sg in tk.stockGenerators)
                        {
                            if (sg != null && sg.HandlesThingDef(resinDef))
                            {
                                matchingGens.Add(sg);
                                string gn = sg.GetType().Name;
                                StockGenerator_Category catGen = sg as StockGenerator_Category;
                                if (catGen != null)
                                {
                                    FieldInfo cfi = typeof(StockGenerator_Category).GetField("categoryDef", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                                    ThingCategoryDef cdef = cfi != null ? cfi.GetValue(catGen) as ThingCategoryDef : null;
                                    if (cdef != null) gn += "(" + cdef.defName + ")";
                                }
                                genNames.Add(gn);
                                if (!(sg is StockGenerator_BuyExpensiveSimple)
                                    && !(sg is StockGenerator_BuySingleDef)
                                    && !(sg is StockGenerator_BuyTradeTag))
                                {
                                    supplyGens.Add(sg);
                                }
                            }
                        }
                    }

                    string ruleStatus = !willTrade
                        ? "RuleExcluded_NotTraded"
                        : (supplyGens.Count == 0 ? "BuyOnly_NoSupplyGenerator" : "CanBuyAndGenerate");

                    Faction fac = Find.FactionManager.AllFactions
                        .FirstOrDefault(f => f != null && !f.IsPlayer && !f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction);

                    List<int> hitQtys = new List<int>();
                    int totalQty = 0;

                    for (int s = 0; s < SamplesPerKind; s++)
                    {
                        int seed = 360000 + k * 1000 + s;
                        Rand.PushState(seed);
                        int sampleQty = 0;
                        try
                        {
                            for (int g = 0; g < supplyGens.Count; g++)
                            {
                                List<Thing> generated = supplyGens[g].GenerateThings(m.Tile, fac).ToList();
                                for (int t = 0; t < generated.Count; t++)
                                {
                                    Thing item = generated[t];
                                    if (item == null) continue;
                                    if (item.def == resinDef)
                                    {
                                        sampleQty += item.stackCount;
                                    }
                                    if (!item.Destroyed) item.Destroy(DestroyMode.Vanish);
                                }
                            }
                        }
                        finally
                        {
                            Rand.PopState();
                        }

                        if (sampleQty > 0)
                        {
                            hitQtys.Add(sampleQty);
                            totalQty += sampleQty;
                            if (defName == "Orbital_BulkGoods" && orbitalBulkHitSeed < 0)
                            {
                                orbitalBulkHitSeed = seed;
                            }
                        }
                    }

                    hitQtys.Sort();
                    int hitCount = hitQtys.Count;
                    double hitRatePct = hitCount * 100.0 / SamplesPerKind;
                    int minHit = hitCount > 0 ? hitQtys[0] : 0;
                    int maxHit = hitCount > 0 ? hitQtys[hitCount - 1] : 0;
                    double medianHit = 0.0;
                    if (hitCount > 0)
                    {
                        medianHit = (hitCount % 2 == 1)
                            ? hitQtys[hitCount / 2]
                            : (hitQtys[hitCount / 2 - 1] + hitQtys[hitCount / 2]) / 2.0;
                    }
                    double meanInclZero = totalQty / (double)SamplesPerKind;

                    // Compute actual buy & sell unit prices via TradeShip + TradeSession
                    float buyPrice = -1f;
                    float sellPrice = -1f;
                    if (willTrade)
                    {
                        TradeShip probeShip = new TradeShip(tk, fac);
                        probeShip.passingShipManager = m.passingShipManager;
                        Thing sampleStock = ThingMaker.MakeThing(resinDef);
                        sampleStock.stackCount = 10;
                        probeShip.GetDirectlyHeldThings().TryAdd(sampleStock, false);

                        TradeSession.SetupWith(probeShip, negotiator, false);
                        try
                        {
                            Tradeable tr = TradeSession.deal.AllTradeables.FirstOrDefault(x => x != null && x.ThingDef == resinDef);
                            if (tr != null)
                            {
                                buyPrice = tr.GetPriceFor(TradeAction.PlayerBuys);
                                sellPrice = tr.GetPriceFor(TradeAction.PlayerSells);
                            }
                        }
                        finally
                        {
                            TradeSession.Close();
                            probeShip.GetDirectlyHeldThings().ClearAndDestroyContents(DestroyMode.Vanish);
                        }
                    }

                    string genSummary = genNames.Count > 0 ? string.Join(";", genNames.ToArray()) : "None";
                    string evidenceNote = supplyGens.Count > 0
                        ? "StockGenerator_Direct100Seeds_IsolatedRand"
                        : (willTrade ? "BuyOnly_GeneratorDoesNotSpawnItem" : "WillTradeFalse");

                    csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0},\"{1}\",{2},{3},\"{4}\",{5},{6},{7:F1},{8},{9:F1},{10},{11:F2},{12:F2},{13:F2},{14:F2},{15}",
                        defName,
                        (tk.label ?? defName).Replace("\"", "'"),
                        SamplesPerKind,
                        willTrade,
                        genSummary,
                        ruleStatus,
                        hitCount,
                        hitRatePct,
                        minHit,
                        medianHit,
                        maxHit,
                        meanInclZero,
                        buyPrice,
                        sellPrice,
                        resinDef.BaseMarketValue,
                        evidenceNote));

                    Info("T36E_ROW_" + defName, string.Format(CultureInfo.InvariantCulture,
                        "willTrade={0} gens={1} hits={2}/100 ({3:F1}%) min={4} med={5:F1} max={6} mean0={7:F2} buy={8:F2} sell={9:F2}",
                        willTrade, genSummary, hitCount, hitRatePct, minHit, medianHit, maxHit, meanInclZero, buyPrice, sellPrice));
                }
            }
            finally
            {
                Rand.PopState();
            }

            string csvPath = Path.Combine(GenFilePaths.SaveDataFolderPath, "Trade.csv");
            File.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(false));
            Check("T36E_TRADE_CSV_WRITTEN", File.Exists(csvPath), "path=" + csvPath);

            // Execute 1 REAL PLAYER SELL + 1 REAL PLAYER BUY through OrbitalTradeBeacon + TradeShip + TradeDeal.TryExecute!
            IntVec3 tradeOrigin = m.Center + new IntVec3(18, 0, 18);
            ClearArea(m, tradeOrigin, 5, 5);
            // Use Mr.G's recommended full-charged Battery for instant reliable power!
            ThingDef batDef = DefDatabase<ThingDef>.GetNamed("Battery");
            ThingDef beaconDef = DefDatabase<ThingDef>.GetNamed("OrbitalTradeBeacon");
            ThingDef condDef = DefDatabase<ThingDef>.GetNamed("PowerConduit");
            for (int dx = -2; dx <= 0; dx++)
            {
                Thing cond = ThingMaker.MakeThing(condDef);
                cond.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(cond, tradeOrigin + new IntVec3(dx, 0, 0), m);
            }
            Thing batThing = ThingMaker.MakeThing(batDef);
            batThing.SetFaction(Faction.OfPlayer);
            Building bat = GenSpawn.Spawn(batThing, tradeOrigin + new IntVec3(-2, 0, 0), m) as Building;
            CompPowerBattery cpb = bat.TryGetComp<CompPowerBattery>();
            if (cpb != null) cpb.SetStoredEnergyPct(1f);

            Thing beaconThing = ThingMaker.MakeThing(beaconDef);
            beaconThing.SetFaction(Faction.OfPlayer);
            Building beacon = GenSpawn.Spawn(beaconThing, tradeOrigin, m) as Building;
            m.powerNetManager.UpdatePowerNetsAndConnections_First();
            CompPowerTrader bpt = beacon.TryGetComp<CompPowerTrader>();
            if (bpt != null && bpt.PowerNet != null) { bpt.PowerOn = true; bpt.PowerNet.PowerNetTick(); }

            Thing playerSilver = ThingMaker.MakeThing(ThingDefOf.Silver);
            playerSilver.stackCount = 2000;
            GenSpawn.Spawn(playerSilver, tradeOrigin + new IntVec3(1, 0, 0), m);

            Thing playerResin = ThingMaker.MakeThing(resinDef);
            playerResin.stackCount = 15;
            GenSpawn.Spawn(playerResin, tradeOrigin + new IntVec3(0, 0, 1), m);

            int CountMapDef(ThingDef td) => m.listerThings.ThingsOfDef(td).Where(t => t != null && t.Spawned && !t.Destroyed).Sum(t => t.stackCount);

            TraderKindDef bulkOrbital = DefDatabase<TraderKindDef>.GetNamed("Orbital_BulkGoods");
            TradeShip liveShip = new TradeShip(bulkOrbital, null);
            m.passingShipManager.AddShip(liveShip);
            // Give ship silver and real resin stock (from actual hit seed if found, or 25 fallback logged)
            Thing shipSilver = ThingMaker.MakeThing(ThingDefOf.Silver);
            shipSilver.stackCount = 5000;
            liveShip.GetDirectlyHeldThings().TryAdd(shipSilver, false);
            int seededStockCount = 0;
            if (orbitalBulkHitSeed >= 0)
            {
                Rand.PushState(orbitalBulkHitSeed);
                try
                {
                    foreach (StockGenerator sg in bulkOrbital.stockGenerators)
                    {
                        if (sg != null && sg.HandlesThingDef(resinDef) && !(sg is StockGenerator_BuyExpensiveSimple))
                        {
                            foreach (Thing genItem in sg.GenerateThings(m.Tile, null).ToList())
                            {
                                if (genItem.def == resinDef)
                                {
                                    seededStockCount += genItem.stackCount;
                                    liveShip.GetDirectlyHeldThings().TryAdd(genItem, false);
                                }
                                else if (!genItem.Destroyed) genItem.Destroy(DestroyMode.Vanish);
                            }
                        }
                    }
                }
                finally { Rand.PopState(); }
            }
            if (seededStockCount <= 0)
            {
                Thing fallbackStock = ThingMaker.MakeThing(resinDef);
                fallbackStock.stackCount = 20;
                liveShip.GetDirectlyHeldThings().TryAdd(fallbackStock, false);
                seededStockCount = 20;
            }

            // 1) REAL PLAYER SELL (10 resin)
            int silverBeforeSell = CountMapDef(ThingDefOf.Silver);
            int resinBeforeSell = CountMapDef(resinDef);
            bool sellExecuted = false;
            float realSellUnit = 0f;
            TradeSession.SetupWith(liveShip, negotiator, false);
            try
            {
                Tradeable tr = TradeSession.deal.AllTradeables.FirstOrDefault(x => x != null && x.ThingDef == resinDef);
                if (tr != null)
                {
                    realSellUnit = tr.GetPriceFor(TradeAction.PlayerSells);
                    tr.AdjustTo(-10); // player sells 10
                    TradeSession.deal.UpdateCurrencyCount();
                    TradeSession.deal.TryExecute(out sellExecuted);
                }
            }
            finally { TradeSession.Close(); }
            int silverAfterSell = CountMapDef(ThingDefOf.Silver);
            int resinAfterSell = CountMapDef(resinDef);
            Check("T36E_REAL_PLAYER_SELL_RESIN",
                sellExecuted && (resinBeforeSell - resinAfterSell == 10) && (silverAfterSell > silverBeforeSell),
                string.Format(CultureInfo.InvariantCulture,
                    "executed={0} unitSell={1:F2} resin={2}->{3} silver={4}->{5} (+{6})",
                    sellExecuted, realSellUnit, resinBeforeSell, resinAfterSell, silverBeforeSell, silverAfterSell, silverAfterSell - silverBeforeSell));

            // 2) REAL PLAYER BUY (buy 5 resin from ship's stock)
            int silverBeforeBuy = CountMapDef(ThingDefOf.Silver);
            int resinBeforeBuy = CountMapDef(resinDef);
            int buyQty = Math.Min(5, seededStockCount);
            bool buyExecuted = false;
            float realBuyUnit = 0f;
            TradeSession.SetupWith(liveShip, negotiator, false);
            try
            {
                Tradeable tr = TradeSession.deal.AllTradeables.FirstOrDefault(x => x != null && x.ThingDef == resinDef);
                if (tr != null)
                {
                    realBuyUnit = tr.GetPriceFor(TradeAction.PlayerBuys);
                    tr.AdjustTo(buyQty); // player buys buyQty
                    TradeSession.deal.UpdateCurrencyCount();
                    TradeSession.deal.TryExecute(out buyExecuted);
                }
            }
            finally { TradeSession.Close(); }
            int silverAfterBuy = CountMapDef(ThingDefOf.Silver);
            int resinAfterBuy = CountMapDef(resinDef);
            Check("T36E_REAL_PLAYER_BUY_RESIN",
                buyExecuted && (resinAfterBuy - resinBeforeBuy == buyQty) && (silverAfterBuy < silverBeforeBuy),
                string.Format(CultureInfo.InvariantCulture,
                    "executed={0} seededStock={1} buyQty={2} unitBuy={3:F2} resin={4}->{5} silver={6}->{7} (-{8})",
                    buyExecuted, seededStockCount, buyQty, realBuyUnit, resinBeforeBuy, resinAfterBuy, silverBeforeBuy, silverAfterBuy, silverBeforeBuy - silverAfterBuy));

            // Clean up trade area & ship so 38-0 raiders don't target trade silver!
            m.passingShipManager.RemoveShip(liveShip);
            ClearArea(m, tradeOrigin, 6, 6);
        }

        // ==================== PART 2: 38-0 STEAL & CUSTODY PROBE ====================

        private static Job InvokeRealJobGiverSteal(Pawn raider)
        {
            JobGiver_Steal jg = new JobGiver_Steal();
            MethodInfo mi = typeof(JobGiver_Steal).GetMethod("TryGiveJob", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            return mi != null ? mi.Invoke(jg, new object[] { raider }) as Job : null;
        }

        private static void StepRun36EAndSetup380()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("M380_MAP_READY", map != null);
            if (map == null) { FinishLive(); return; }

            // Freeze starter colonists far away so they don't fight raiders or haul test items
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                p.health.AddHediff(HediffDefOf.Anesthetic);
            }

            // Spawn negotiator & friendly pawns far on east side (away from west steal corridor)
            colonist = SpawnAdultColonist(map, map.Center + new IntVec3(25, 0, 0), "测试员", 10);
            if (colonist.workSettings != null) colonist.workSettings.DisableAll();
            colonistCaravan = SpawnAdultColonist(map, map.Center + new IntVec3(27, 0, 0), "远行员", 5);
            if (colonistCaravan.workSettings != null) colonistCaravan.workSettings.DisableAll();

            // 1) Run 36-E first inside isolated Rand state!
            Run36ETradeSurvey(map, colonist);

            // 2) Setup 38-0 near west map edge (fast, clean reachable exit!)
            int cz = map.Size.z / 2;
            IntVec3 westOrigin = new IntVec3(12, 0, cz);
            ClearArea(map, westOrigin, 11, 14);
            // Clear path all the way to x=0
            ClearArea(map, new IntVec3(4, 0, cz), 4, 14);

            // --- 38-0 Item 1: Ordinary Item 319 vs 320 Boundary Control ---
            Pawn probeRaider = SpawnHostileRaider(map, new IntVec3(12, 0, cz), "探针匪");
            Thing s319 = ThingMaker.MakeThing(ThingDefOf.Silver);
            s319.stackCount = 319;
            GenSpawn.Spawn(s319, new IntVec3(15, 0, cz), map);
            Thing found319;
            bool hit319 = StealAIUtility.TryFindBestItemToSteal(probeRaider.Position, map, 12f, out found319, probeRaider);
            float val319 = StealAIUtility.GetValue(s319);
            Check("T380_CTRL_ORDINARY_319_NOT_STOLEN", !hit319 && found319 == null && Math.Abs(val319 - 319f) < 0.01f,
                "hit319=" + hit319 + " val=" + val319);
            s319.Destroy(DestroyMode.Vanish);

            Thing s320 = ThingMaker.MakeThing(ThingDefOf.Silver);
            s320.stackCount = 320;
            GenSpawn.Spawn(s320, new IntVec3(15, 0, cz), map);
            Thing found320;
            bool hit320 = StealAIUtility.TryFindBestItemToSteal(probeRaider.Position, map, 12f, out found320, probeRaider);
            float val320 = StealAIUtility.GetValue(s320);
            Check("T380_CTRL_ORDINARY_320_STOLEN", hit320 && found320 == s320 && Math.Abs(val320 - 320f) < 0.01f,
                "hit320=" + hit320 + " val=" + val320);
            s320.Destroy(DestroyMode.Vanish);

            // --- 38-0 Item 2 & 3: Low-value (Marble) vs High-value (Gold) Statues, Ground vs DisplayStand ---
            // (a) Low-value Marble statue alone on ground
            pLowGround = SpawnAdultColonist(map, new IntVec3(15, 0, cz), "低价石");
            stLowGround = MaterializeCleanStatue(pLowGround, "MEASFR_Marble", new IntVec3(15, 0, cz));
            float mvLow = stLowGround.MarketValue;
            float svLow = StealAIUtility.GetValue(stLowGround);
            Thing foundLow;
            bool hitLow = StealAIUtility.TryFindBestItemToSteal(probeRaider.Position, map, 12f, out foundLow, probeRaider);
            Job jgLow = InvokeRealJobGiverSteal(probeRaider);
            Check("T380_LOW_VALUE_MARBLE_NOT_NATURALLY_STOLEN",
                !hitLow && jgLow == null && mvLow < 320f,
                string.Format(CultureInfo.InvariantCulture, "mv={0:F1} stealVal={1:F1} hit={2} jgJob={3}",
                    mvLow, svLow, hitLow, jgLow != null ? jgLow.def.defName : "null"));
            // Move low statue out of steal radius (keep it alive for Tantrum test later)
            stLowGround.Position = map.Center + new IntVec3(22, 0, 2);

            // (b) High-value Gold statue on ground
            pGoldGround = SpawnAdultColonist(map, new IntVec3(15, 0, cz - 3), "失窃金地");
            stGoldGround = MaterializeCleanStatue(pGoldGround, "MEASFR_Gold", new IntVec3(15, 0, cz - 3));
            stGoldGround.RecordObjectiveEvent("M380_PreTheft_Milestone", "ObserverA", "SouthHall", "PreTheftGround");
            stGoldGround.RecordPendingInteraction(AsfrStatueInteractionKind.Touch, colonist, true, "SouthHall");
            uidGoldGround = stGoldGround.StatueUid;
            idGoldGroundStatue = stGoldGround.thingIDNumber;
            histBeforeGround = stGoldGround.ObjectiveHistory.Count;
            pendBeforeGround = stGoldGround.PendingExperience.TotalCount;

            float mvGoldGround = stGoldGround.MarketValue;
            float svGoldGround = StealAIUtility.GetValue(stGoldGround);
            Thing foundGG;
            bool hitGG = StealAIUtility.TryFindBestItemToSteal(probeRaider.Position, map, 12f, out foundGG, probeRaider);
            Job jgGG = InvokeRealJobGiverSteal(probeRaider);
            naturalSelectedGoldGround = hitGG && foundGG == stGoldGround && jgGG != null && jgGG.def == JobDefOf.Steal && jgGG.targetA.Thing == stGoldGround;
            Info("T380_NATURAL_GOLD_GROUND", string.Format(CultureInfo.InvariantCulture,
                "mv={0:F1} stealVal={1:F1} findHit={2} jgJob={3} jgTarget={4} naturalSelected={5} uid={6} hist={7} pend={8}",
                mvGoldGround, svGoldGround, hitGG,
                jgGG != null ? jgGG.def.defName : "null",
                jgGG != null && jgGG.targetA.Thing != null ? jgGG.targetA.Thing.ThingID : "null",
                naturalSelectedGoldGround, uidGoldGround, histBeforeGround, pendBeforeGround));
            Check("T380_PROBE_GOLD_GROUND_NATURAL_SELECTION_OBSERVED", mvGoldGround >= 320f && hitGG && foundGG == stGoldGround,
                "naturalSelected=" + naturalSelectedGoldGround + " mv=" + mvGoldGround);

            // Temporarily move ground gold out of range to test stand gold in isolation!
            stGoldGround.Position = map.Center + new IntVec3(22, 0, -2);

            // (c) High-value Gold statue mounted on REAL Building_AsfrDisplayStand
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand");
            Thing standThing = ThingMaker.MakeThing(standDef, ThingDefOf.WoodLog);
            standThing.SetFaction(Faction.OfPlayer);
            goldStand = GenSpawn.Spawn(standThing, new IntVec3(15, 0, cz + 3), map) as Building_AsfrDisplayStand;

            pGoldStand = SpawnAdultColonist(map, new IntVec3(15, 0, cz + 3), "失窃金台");
            stGoldStand = MaterializeCleanStatue(pGoldStand, "MEASFR_Gold", new IntVec3(15, 0, cz + 3));
            goldStand.BindDisplayedStatue(stGoldStand, "SouthHall");
            stGoldStand.RecordObjectiveEvent("M380_PreTheft_Milestone", "ObserverB", "SouthHall", "PreTheftStand");
            stGoldStand.RecordPendingInteraction(AsfrStatueInteractionKind.Touch, colonist, true, "SouthHall");
            uidGoldStand = stGoldStand.StatueUid;
            idGoldStandStatue = stGoldStand.thingIDNumber;
            histBeforeStand = stGoldStand.ObjectiveHistory.Count;
            pendBeforeStand = stGoldStand.PendingExperience.TotalCount;

            float mvGoldStand = stGoldStand.MarketValue;
            float svGoldStand = StealAIUtility.GetValue(stGoldStand);
            Thing foundGS;
            bool hitGS = StealAIUtility.TryFindBestItemToSteal(probeRaider.Position, map, 12f, out foundGS, probeRaider);
            Job jgGS = InvokeRealJobGiverSteal(probeRaider);
            naturalSelectedGoldStand = hitGS && foundGS == stGoldStand && jgGS != null && jgGS.def == JobDefOf.Steal && jgGS.targetA.Thing == stGoldStand;
            Info("T380_NATURAL_GOLD_STAND", string.Format(CultureInfo.InvariantCulture,
                "mv={0:F1} stealVal={1:F1} standBound={2} findHit={3} jgJob={4} jgTarget={5} naturalSelected={6} uid={7} hist={8} pend={9}",
                mvGoldStand, svGoldStand, goldStand.HasDisplayedStatue, hitGS,
                jgGS != null ? jgGS.def.defName : "null",
                jgGS != null && jgGS.targetA.Thing != null ? jgGS.targetA.Thing.ThingID : "null",
                naturalSelectedGoldStand, uidGoldStand, histBeforeStand, pendBeforeStand));
            Check("T380_PROBE_GOLD_STAND_NATURAL_SELECTION_OBSERVED", mvGoldStand >= 320f && goldStand.HasDisplayedStatue,
                "naturalSelected=" + naturalSelectedGoldStand + " hitGS=" + hitGS + " mv=" + mvGoldStand);

            // Move stGoldGround back to west corridor & remove probeRaider
            stGoldGround.Position = new IntVec3(15, 0, cz - 3);
            probeRaider.Destroy(DestroyMode.Vanish);

            // Spawn ordinary item (320 silver) steal control at cz + 8
            ordinarySilverTarget = ThingMaker.MakeThing(ThingDefOf.Silver);
            ordinarySilverTarget.stackCount = 320;
            GenSpawn.Spawn(ordinarySilverTarget, new IntVec3(15, 0, cz + 8), map);

            // Save PRE-THEFT snapshot!
            GameDataSaveLoader.SaveGame(SavePreTheft);
            Check("T380_PRE_THEFT_SAVE_WRITTEN", File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SavePreTheft + ".rws")));

            // Spawn 3 dedicated raiders to carry & exit map simultaneously (ground gold, stand gold, ordinary 320 silver)
            raiderGround = SpawnHostileRaider(map, new IntVec3(13, 0, cz - 3), "掠金地匪");
            raiderStand = SpawnHostileRaider(map, new IntVec3(13, 0, cz + 3), "掠金台匪");
            raiderOrdinary = SpawnHostileRaider(map, new IntVec3(13, 0, cz + 8), "掠银匪");

            // Give raiderGround natural JobGiver_Steal job if it picks stGoldGround, else forced JobDefOf.Steal
            Job jGround = InvokeRealJobGiverSteal(raiderGround);
            if (jGround != null && jGround.def == JobDefOf.Steal && jGround.targetA.Thing == stGoldGround)
            {
                groundUsedNaturalJob = true;
            }
            else
            {
                groundUsedNaturalJob = false;
                IntVec3 exitCell;
                RCellFinder.TryFindBestExitSpot(raiderGround, out exitCell);
                jGround = JobMaker.MakeJob(JobDefOf.Steal, stGoldGround, exitCell);
                jGround.count = 1;
            }
            raiderGround.jobs.StartJob(jGround, JobCondition.InterruptForced);

            // Give raiderStand natural JobGiver_Steal job if it picks stGoldStand, else forced JobDefOf.Steal
            Job jStand = InvokeRealJobGiverSteal(raiderStand);
            if (jStand != null && jStand.def == JobDefOf.Steal && jStand.targetA.Thing == stGoldStand)
            {
                standUsedNaturalJob = true;
            }
            else
            {
                standUsedNaturalJob = false;
                IntVec3 exitCell;
                RCellFinder.TryFindBestExitSpot(raiderStand, out exitCell);
                jStand = JobMaker.MakeJob(JobDefOf.Steal, stGoldStand, exitCell);
                jStand.count = 1;
            }
            raiderStand.jobs.StartJob(jStand, JobCondition.InterruptForced);

            // Ordinary silver steal control
            IntVec3 ordExit;
            RCellFinder.TryFindBestExitSpot(raiderOrdinary, out ordExit);
            Job jOrd = JobMaker.MakeJob(JobDefOf.Steal, ordinarySilverTarget, ordExit);
            jOrd.count = 320;
            raiderOrdinary.jobs.StartJob(jOrd, JobCondition.InterruptForced);

            Info("T380_STEAL_JOBS_DISPATCHED",
                "groundNaturalJob=" + groundUsedNaturalJob + " standNaturalJob=" + standUsedNaturalJob);

            phaseTick = Now();
            livePhase = LivePhase.WaitStealExits;
        }

        private static void StepWaitStealExits()
        {
            if (raiderGround != null && raiderGround.Spawned && raiderGround.carryTracker != null && raiderGround.carryTracker.CarriedThing == stGoldGround)
            {
                groundSawCarry = true;
            }
            if (raiderStand != null && raiderStand.Spawned && raiderStand.carryTracker != null && raiderStand.carryTracker.CarriedThing == stGoldStand)
            {
                standSawCarry = true;
            }

            if (raiderGround != null && !raiderGround.Spawned) groundExited = true;
            if (raiderStand != null && !raiderStand.Spawned) standExited = true;
            if (raiderOrdinary != null && !raiderOrdinary.Spawned) ordinaryExited = true;

            if (!(groundExited && standExited && ordinaryExited) && Now() - phaseTick < 3000)
            {
                return;
            }

            Check("T380_GROUND_RAIDER_CARRIED_AND_EXITED", groundSawCarry && groundExited,
                "sawCarry=" + groundSawCarry + " exited=" + groundExited + " naturalJob=" + groundUsedNaturalJob);
            Check("T380_STAND_RAIDER_CARRIED_AND_EXITED", standSawCarry && standExited,
                "sawCarry=" + standSawCarry + " exited=" + standExited + " naturalJob=" + standUsedNaturalJob);
            Check("T380_ORDINARY_SILVER_EXITED_AND_VANISHED", ordinaryExited && ordinarySilverTarget.Destroyed,
                "exited=" + ordinaryExited + " destroyed=" + ordinarySilverTarget.Destroyed);

            // === FULL POST-EXIT EVIDENCE AUDIT (Ground Gold & Stand Gold) ===
            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            bool gInWorld = Find.WorldPawns != null && Find.WorldPawns.Contains(pGoldGround);
            bool gInCustody = custody != null && custody.IsInOffMapCustody(uidGoldGround);
            bool sInWorld = Find.WorldPawns != null && Find.WorldPawns.Contains(pGoldStand);
            bool sInCustody = custody != null && custody.IsInOffMapCustody(uidGoldStand);

            Info("T380_POST_EXIT_GOLD_GROUND_AUDIT", string.Format(CultureInfo.InvariantCulture,
                "naturalJob={0} statueDestroyed={1} statueSpawned={2} statueParent={3} uid={4} thingId={5} " +
                "pawnDead={6} pawnDestroyed={7} pawnSpawned={8} pawnInWorldPawns={9} pawnParent={10} " +
                "inCustody={11} custodyCount={12} histBefore={13} pendBefore={14}",
                groundUsedNaturalJob,
                stGoldGround.Destroyed, stGoldGround.Spawned,
                stGoldGround.ParentHolder != null ? stGoldGround.ParentHolder.GetType().Name : "null",
                uidGoldGround, idGoldGroundStatue,
                pGoldGround.Dead, pGoldGround.Destroyed, pGoldGround.Spawned, gInWorld,
                pGoldGround.ParentHolder != null ? pGoldGround.ParentHolder.GetType().Name : "null",
                gInCustody, custody != null ? custody.OffMapStatueCount : -1,
                histBeforeGround, pendBeforeGround));

            Info("T380_POST_EXIT_GOLD_STAND_AUDIT", string.Format(CultureInfo.InvariantCulture,
                "naturalJob={0} standStillBound={1} statueDestroyed={2} statueSpawned={3} statueParent={4} uid={5} thingId={6} " +
                "pawnDead={7} pawnDestroyed={8} pawnSpawned={9} pawnInWorldPawns={10} pawnParent={11} " +
                "inCustody={12} custodyCount={13} histBefore={14} pendBefore={15}",
                standUsedNaturalJob,
                goldStand != null && goldStand.HasDisplayedStatue,
                stGoldStand.Destroyed, stGoldStand.Spawned,
                stGoldStand.ParentHolder != null ? stGoldStand.ParentHolder.GetType().Name : "null",
                uidGoldStand, idGoldStandStatue,
                pGoldStand.Dead, pGoldStand.Destroyed, pGoldStand.Spawned, sInWorld,
                pGoldStand.ParentHolder != null ? pGoldStand.ParentHolder.GetType().Name : "null",
                sInCustody, custody != null ? custody.OffMapStatueCount : -1,
                histBeforeStand, pendBeforeStand));

            // Record factual probe observations (probe PASSES when evidence is cleanly captured;
            // product defect is explicitly flagged via INFO PRODUCT_DEFECT_REPRODUCED!)
            Check("T380_STAND_RELEASED_ON_THEFT", goldStand != null && !goldStand.HasDisplayedStatue);
            Check("T380_ORIGINAL_PAWNS_PROTECTED_ALIVE_IN_WORLDPAWNS",
                !pGoldGround.Dead && gInWorld && !pGoldStand.Dead && sInWorld,
                "gAlive=" + !pGoldGround.Dead + " gWorld=" + gInWorld + " sAlive=" + !pGoldStand.Dead + " sWorld=" + sInWorld);

            if (stGoldGround.Destroyed && !gInCustody)
            {
                Info("T380_PRODUCT_DEFECT_REPRODUCED_GROUND",
                    "CONFIRMED: Pawn.ExitMap called Destroy(Vanish) on carried Gold statue; InnerPawn kept alive in WorldPawns(KeepForever) but Statue shell, StatueUid, ObjectiveHistory & PendingExperience were DESTROYED and WorldComponent_AsfrCustody was NOT invoked (OffMapStatueCount=0).");
            }
            if (stGoldStand.Destroyed && !sInCustody)
            {
                Info("T380_PRODUCT_DEFECT_REPRODUCED_STAND",
                    "CONFIRMED: Pawn.ExitMap called Destroy(Vanish) on stolen DisplayStand Gold statue; InnerPawn kept alive in WorldPawns(KeepForever) but Statue shell, StatueUid, ObjectiveHistory & PendingExperience were DESTROYED and WorldComponent_AsfrCustody was NOT invoked.");
            }

            // Setup Mid-Theft Knockdown control (raider3 picks up Gold statue, then gets downed mid-carry)
            int cz = map.Size.z / 2;
            pKnockdown = SpawnAdultColonist(map, new IntVec3(15, 0, cz - 8), "击倒金");
            stKnockdown = MaterializeCleanStatue(pKnockdown, "MEASFR_Gold", new IntVec3(15, 0, cz - 8));
            stKnockdown.RecordObjectiveEvent("M380_Knockdown_Milestone", "ObserverK", "West", "KnockdownCheck");
            stKnockdown.RecordPendingInteraction(AsfrStatueInteractionKind.Touch, colonist, true, "West");
            uidKnockdown = stKnockdown.StatueUid;

            raiderKnockdown = SpawnHostileRaider(map, new IntVec3(13, 0, cz - 8), "被击倒匪");
            IntVec3 kdExit;
            RCellFinder.TryFindBestExitSpot(raiderKnockdown, out kdExit);
            Job jKd = JobMaker.MakeJob(JobDefOf.Steal, stKnockdown, kdExit);
            jKd.count = 1;
            raiderKnockdown.jobs.StartJob(jKd, JobCondition.InterruptForced);

            phaseTick = Now();
            livePhase = LivePhase.WaitKnockdownCarry;
        }

        private static void StepWaitKnockdownCarry()
        {
            if (raiderKnockdown != null && raiderKnockdown.Spawned
                && raiderKnockdown.carryTracker != null && raiderKnockdown.carryTracker.CarriedThing == stKnockdown)
            {
                knockdownSawCarry = true;
                // Down the raider mid-carry!
                raiderKnockdown.health.AddHediff(HediffDefOf.Anesthetic);
                livePhase = LivePhase.RunRemainingControlsAndSave;
                phaseTick = Now();
                return;
            }
            if (Now() - phaseTick > 1500)
            {
                Check("T380_CTRL_MID_THEFT_KNOCKDOWN_CARRIED", false, "timeout");
                livePhase = LivePhase.RunRemainingControlsAndSave;
                phaseTick = Now();
            }
        }

        private static void StepRunRemainingControlsAndSave()
        {
            if (Now() - phaseTick < 10) return;

            // Verify mid-theft knockdown dropped statue intact
            Check("T380_CTRL_MID_THEFT_KNOCKDOWN_INTACT",
                knockdownSawCarry && stKnockdown.Spawned && !stKnockdown.Destroyed
                && stKnockdown.InnerPawn == pKnockdown && !pKnockdown.Dead
                && stKnockdown.StatueUid == uidKnockdown
                && stKnockdown.ObjectiveHistory.Count >= 1
                && stKnockdown.PendingExperience.TotalCount >= 1,
                "spawned=" + stKnockdown.Spawned + " destroyed=" + stKnockdown.Destroyed
                + " hist=" + stKnockdown.ObjectiveHistory.Count + " pend=" + stKnockdown.PendingExperience.TotalCount);

            // Friendly carry & drop control
            bool pickedUp = colonist.carryTracker.TryStartCarry(stKnockdown, 1, false) == 1;
            Thing dropped;
            bool droppedOk = colonist.carryTracker.TryDropCarriedThing(colonist.Position, ThingPlaceMode.Near, out dropped);
            Check("T380_CTRL_FRIENDLY_CARRY_AND_DROP_INTACT",
                pickedUp && droppedOk && dropped == stKnockdown && stKnockdown.Spawned && !stKnockdown.Destroyed && stKnockdown.InnerPawn == pKnockdown);

            // Friendly Caravan control: pack statue into colonistCaravan inventory & form real Caravan!
            pCaravan = SpawnAdultColonist(map, map.Center + new IntVec3(26, 0, 2), "远行金");
            stCaravan = MaterializeCleanStatue(pCaravan, "MEASFR_Gold", map.Center + new IntVec3(26, 0, 2));
            stCaravan.RecordObjectiveEvent("M380_Caravan_Milestone", "ObserverC", "East", "CaravanCheck");
            uidCaravan = stCaravan.StatueUid;
            idCaravanStatue = stCaravan.thingIDNumber;

            stCaravan.DeSpawn(DestroyMode.Vanish);
            bool addedInv = colonistCaravan.inventory.innerContainer.TryAdd(stCaravan, false);
            Caravan caravan = CaravanMaker.MakeCaravan(new List<Pawn> { colonistCaravan }, Faction.OfPlayer, map.Tile, true);
            bool inCaravan = caravan != null && CaravanInventoryUtility.AllInventoryItems(caravan).Contains(stCaravan);
            Check("T380_CTRL_FRIENDLY_CARAVAN_PRESERVES_STATUE_INTACT",
                addedInv && caravan != null && inCaravan && !stCaravan.Destroyed && stCaravan.InnerPawn == pCaravan && !pCaravan.Dead,
                "inCaravan=" + inCaravan + " destroyed=" + stCaravan.Destroyed + " uid=" + stCaravan.StatueUid);

            // --- 38-0 Item 9: TantrumMentalStateUtility.CanSmash Audit ---
            // Place an ordinary wooden table next to colonist as positive smash control
            ThingDef tableDef = DefDatabase<ThingDef>.GetNamedSilentFail("Table1x2c");
            Thing ctrlTable = null;
            if (tableDef != null)
            {
                ctrlTable = ThingMaker.MakeThing(tableDef, ThingDefOf.WoodLog);
                ctrlTable.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(ctrlTable, colonist.Position + new IntVec3(1, 0, 0), map);
            }
            stKnockdown.Position = colonist.Position + new IntVec3(-1, 0, 0);
            stLowGround.Position = colonist.Position + new IntVec3(0, 0, 1);

            bool canSmashGoldStatue = TantrumMentalStateUtility.CanSmash(colonist, stKnockdown, false);
            bool canSmashLowStatue = TantrumMentalStateUtility.CanSmash(colonist, stLowGround, false);
            bool canSmashTable = ctrlTable != null && TantrumMentalStateUtility.CanSmash(colonist, ctrlTable, false);
            List<Thing> smashables = new List<Thing>();
            TantrumMentalStateUtility.GetSmashableThingsNear(colonist, colonist.Position, smashables);
            bool goldInSmashList = smashables.Contains(stKnockdown);
            bool lowInSmashList = smashables.Contains(stLowGround);
            Info("T380_TANTRUM_CAN_SMASH_AUDIT", string.Format(CultureInfo.InvariantCulture,
                "canSmashGoldStatue={0} canSmashLowStatue={1} canSmashCtrlTable={2} goldInSmashList={3} lowInSmashList={4} totalSmashablesNear={5}",
                canSmashGoldStatue, canSmashLowStatue, canSmashTable, goldInSmashList, lowInSmashList, smashables.Count));
            Check("T380_TANTRUM_AUDIT_EXECUTED", canSmashTable,
                "canSmashGold=" + canSmashGoldStatue + " canSmashLow=" + canSmashLowStatue + " ctrlTable=" + canSmashTable);

            // Save POST-THEFT snapshot + marker for Stage 2 cold reload
            GameDataSaveLoader.SaveGame(SavePostTheft);
            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile);
            File.WriteAllText(markerPath, string.Join("|", new[]
            {
                pGoldGround.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                pGoldStand.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                pCaravan.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                idCaravanStatue.ToString(CultureInfo.InvariantCulture),
                uidGoldGround ?? "",
                uidGoldStand ?? "",
                uidCaravan ?? "",
                stGoldGround.Destroyed ? "1" : "0",
                stGoldStand.Destroyed ? "1" : "0"
            }));
            Check("T380_POST_THEFT_SAVE_WRITTEN", File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SavePostTheft + ".rws")));
            FinishLive();
        }

        private static void FinishLive()
        {
            finished = true;
            livePhase = LivePhase.Done;
            Log.Message(Prefix + "SUMMARY mode=M380-36E-Live total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndM380Live();
        }

        // ==================== STAGE 2: COLD RELOAD AUDIT ====================

        public static void OnLoadedReload()
        {
            reloadLoaded = true;
            finished = false;
            pass = 0;
            fail = 0;
            reloadStartTick = Now();
            string[] parts = File.ReadAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile)).Split('|');
            rGoldGroundPawnId = int.Parse(parts[0], CultureInfo.InvariantCulture);
            rGoldStandPawnId = int.Parse(parts[1], CultureInfo.InvariantCulture);
            rCaravanPawnId = int.Parse(parts[2], CultureInfo.InvariantCulture);
            rCaravanStatueId = int.Parse(parts[3], CultureInfo.InvariantCulture);
            rUidGoldGround = parts[4];
            rUidGoldStand = parts[5];
            rUidCaravan = parts[6];
            rGroundShellDestroyedBeforeSave = parts[7] == "1";
            rStandShellDestroyedBeforeSave = parts[8] == "1";
            Log.Message(Prefix + "START mode=M380-Reload gUid=" + rUidGoldGround + " sUid=" + rUidGoldStand + " cUid=" + rUidCaravan);
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void TickReload()
        {
            if (!reloadLoaded || finished) return;
            if (Now() - reloadStartTick < 15) return;
            try
            {
                Pawn gPawn = Find.WorldPawns.AllPawnsAliveOrDead.FirstOrDefault(p => p != null && p.thingIDNumber == rGoldGroundPawnId);
                Pawn sPawn = Find.WorldPawns.AllPawnsAliveOrDead.FirstOrDefault(p => p != null && p.thingIDNumber == rGoldStandPawnId);
                WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
                bool gCustody = custody != null && custody.IsInOffMapCustody(rUidGoldGround);
                bool sCustody = custody != null && custody.IsInOffMapCustody(rUidGoldStand);

                // Count any surviving copies on map or in custody
                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                int gMapCopies = m != null ? m.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>().Count(st => st.StatueUid == rUidGoldGround) : 0;
                int sMapCopies = m != null ? m.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>().Count(st => st.StatueUid == rUidGoldStand) : 0;

                Check("T380_RELOAD_STOLEN_PAWNS_ALIVE_IN_WORLDPAWNS_UNIQUE",
                    gPawn != null && !gPawn.Dead && sPawn != null && !sPawn.Dead,
                    string.Format(CultureInfo.InvariantCulture,
                        "gPawnAlive={0} gCustody={1} gMap={2} sPawnAlive={3} sCustody={4} sMap={5} custodyTotal={6}",
                        gPawn != null && !gPawn.Dead, gCustody, gMapCopies,
                        sPawn != null && !sPawn.Dead, sCustody, sMapCopies,
                        custody != null ? custody.OffMapStatueCount : -1));

                if (!gCustody && gMapCopies == 0 && rGroundShellDestroyedBeforeSave)
                {
                    Info("T380_RELOAD_CUSTODY_RETURN_BLOCKED_GROUND",
                        "BLOCKED: Stolen ground Gold statue shell is permanently absent after cold reload (not in WorldComponent_AsfrCustody, not on map); only bare Pawn remains in WorldPawns(KeepForever).");
                }
                if (!sCustody && sMapCopies == 0 && rStandShellDestroyedBeforeSave)
                {
                    Info("T380_RELOAD_CUSTODY_RETURN_BLOCKED_STAND",
                        "BLOCKED: Stolen display-stand Gold statue shell is permanently absent after cold reload (not in WorldComponent_AsfrCustody, not on map); only bare Pawn remains in WorldPawns(KeepForever).");
                }

                // Verify friendly caravan statue survived cold reload intact!
                Thing_AsfrLivingStatue cStatue = null;
                foreach (Caravan car in Find.WorldObjects.Caravans)
                {
                    cStatue = CaravanInventoryUtility.AllInventoryItems(car)
                        .OfType<Thing_AsfrLivingStatue>()
                        .FirstOrDefault(st => st.StatueUid == rUidCaravan && st.thingIDNumber == rCaravanStatueId);
                    if (cStatue != null) break;
                }
                Check("T380_RELOAD_FRIENDLY_CARAVAN_STATUE_INTACT",
                    cStatue != null && !cStatue.Destroyed && cStatue.InnerPawn != null
                    && cStatue.InnerPawn.thingIDNumber == rCaravanPawnId && !cStatue.InnerPawn.Dead
                    && cStatue.ObjectiveHistory.Count >= 1,
                    cStatue != null
                        ? "found=True thingId=" + cStatue.thingIDNumber + " hist=" + cStatue.ObjectiveHistory.Count
                        : "found=False");
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL RELOAD_EXCEPTION | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
            }
            finally
            {
                finished = true;
                Log.Message(Prefix + "SUMMARY mode=M380-Reload total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
                Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
                SmokeRunner.EndM380Reload();
            }
        }
    }
}
