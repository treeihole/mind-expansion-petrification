using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 Round 2 Neon Supplement Runner (-me-asfr-smoke -me-asfr-r2-neon-supp):
    ///   Part 1 (36-E Trade Delivery Supplement):
    ///     - Legal Silver stacks (500 + 500 = 1000) + 15 MEASFR_PetrifyingResin in powered OrbitalTradeBeacon (Battery).
    ///     - Transaction 1: Real Player SELL 10 resin -> wait until vanilla orbital drop pod lands -> verify exact Silver & Resin delta.
    ///     - Transaction 2: Real Player BUY 5 resin from real generated stock -> wait until vanilla orbital drop pod lands -> verify exact Silver & Resin delta.
    ///   Part 2 (36-1 Animal Supplement):
    ///     - Real float menu on Rat/Thrumbo/Hare/Tame/Juvenile/AlreadyAffected/NoVial.
    ///     - Real JobDriver_AdministerAnimalCatalyst interrupt before settlement (0 vials consumed) & duplicate guard.
    ///     - Anesthesia / Downed / Sleeping Thrumbo no-forced-attack matrix.
    ///     - Patch_AsfrAnimalSealedDownedGuard safety (normal lethal damage still kills wild Rat & early ASFR Rat).
    ///     - TimeSpeed.Normal real-speed disease course observation (360 real ticks at Normal speed).
    ///     - Map screenshot of small (Rat) + giant (Thrumbo) materialized statues (ground & display stands).
    /// Strictly test-layer only; zero production modifications.
    /// </summary>
    internal static class AsfrR2NeonSuppRunner
    {
        private const string Prefix = "[ASFR-R2-SUPP] ";

        private static bool started;
        private static bool finished;
        private static int pass;
        private static int fail;
        private static int phaseTick;
        private static string shotsDir;

        private enum Phase
        {
            WaitReady,
            TradeSetupAndSell,
            TradeWaitSellDropPod,
            TradeBuy,
            TradeWaitBuyDropPod,
            AnimalFloatMenuAndGuards,
            AnimalInterruptJobWait,
            AnimalSleepAndStatesWait,
            AnimalNormalSpeedStart,
            AnimalNormalSpeedWait,
            AnimalScreenshotSetup,
            AnimalScreenshotWait,
            Done
        }

        private static Phase phase;
        private static Map map;
        private static Pawn operatorPawn;
        private static ThingDef resinDef;

        // 36-E trade state
        private static IntVec3 tradeOrigin;
        private static TradeShip liveShip;
        private static int sellSilverBefore, sellResinBefore, sellExpectedSilver;
        private static float sellUnitPrice;
        private static bool sellRet, sellActuallyTraded;
        private static int buySilverBefore, buyResinBefore, buyExpectedSilverPaid, buyQty;
        private static float buyUnitPrice;
        private static bool buyRet, buyActuallyTraded;

        // 36-1 supplement state
        private static IntVec3 animalOrigin;
        private static Pawn interruptRat;
        private static Thing interruptVial;
        private static int interruptVialBefore;
        private static Pawn anesthThrumbo, downedThrumbo, sleepThrumbo;
        private static int sleepStateStep;
        private static bool sleepWasAwakeBefore;
        private static Pawn normalSpeedRat;
        private static float normalSpeedSevBefore;
        private static int normalSpeedStartTick;
        private static bool normalSpeedHeldNormal;
        private static int shotWaitFrames;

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

        private static int CountMapDef(Map m, ThingDef td)
        {
            if (m == null || td == null || m.listerThings == null) return 0;
            return m.listerThings.ThingsOfDef(td).Where(t => t != null && t.Spawned && !t.Destroyed).Sum(t => t.stackCount);
        }

        private static bool HasPendingDropPods(Map m)
        {
            if (m == null || m.listerThings == null) return false;
            if (m.listerThings.ThingsInGroup(ThingRequestGroup.ActiveTransporter).Any(t => t != null && t.Spawned && !t.Destroyed)) return true;
            if (m.listerThings.AllThings.OfType<Skyfaller>().Any(sf => sf != null && sf.Spawned && !sf.Destroyed)) return true;
            return false;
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

        private static Pawn SpawnAdultColonist(Map m, IntVec3 cell, string nick)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                m.Tile, fixedBiologicalAge: 28f));
            p.Name = new NameTriple(nick, nick, nick);
            if (p.skills != null)
            {
                SkillRecord soc = p.skills.GetSkill(SkillDefOf.Social);
                if (soc != null && !soc.TotallyDisabled) soc.Level = 10;
            }
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                p.workSettings.DisableAll();
                p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
            }
            GenSpawn.Spawn(p, cell, m);
            return p;
        }

        private static Pawn SpawnWildAnimal(Map m, string kindDefName, IntVec3 cell, float age = 10f, Faction fac = null)
        {
            PawnKindDef kd = DefDatabase<PawnKindDef>.GetNamed(kindDefName);
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                kd, fac, PawnGenerationContext.NonPlayer, m.Tile, fixedBiologicalAge: age));
            GenSpawn.Spawn(p, cell, m);
            return p;
        }

        public static void Begin()
        {
            started = true;
            finished = false;
            pass = 0;
            fail = 0;
            phaseTick = Now();
            phase = Phase.WaitReady;
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R2Shots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=R2-Neon-Supp shotsDir=" + shotsDir);
        }

        public static void Update()
        {
            if (!started || finished) return;
            if (Find.TickManager != null)
            {
                if (phase == Phase.AnimalNormalSpeedWait)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }
                else if (phase == Phase.AnimalScreenshotWait)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                    shotWaitFrames++;
                    string shotPath = Path.Combine(shotsDir, "M36_01_rat_and_thrumbo_statues.png");
                    if (shotWaitFrames == 4)
                    {
                        ScreenCapture.CaptureScreenshot(shotPath);
                        Info("M36_SHOT_CAPTURED", "path=" + shotPath);
                    }
                    else if (shotWaitFrames >= 12)
                    {
                        bool ready = File.Exists(shotPath) && new FileInfo(shotPath).Length > 2000;
                        if (ready || shotWaitFrames >= 90)
                        {
                            Check("M36_SCREENSHOT_RAT_AND_THRUMBO_SAVED", ready,
                                "exists=" + File.Exists(shotPath) + " frames=" + shotWaitFrames);
                            Finish();
                        }
                    }
                }
                else
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                }
            }
        }

        public static void Tick()
        {
            if (!started || finished) return;
            try
            {
                switch (phase)
                {
                    case Phase.WaitReady:
                        if (Now() - phaseTick < 15) return;
                        phase = Phase.TradeSetupAndSell;
                        break;
                    case Phase.TradeSetupAndSell:
                        StepTradeSetupAndSell();
                        break;
                    case Phase.TradeWaitSellDropPod:
                        StepTradeWaitSellDropPod();
                        break;
                    case Phase.TradeBuy:
                        StepTradeBuy();
                        break;
                    case Phase.TradeWaitBuyDropPod:
                        StepTradeWaitBuyDropPod();
                        break;
                    case Phase.AnimalFloatMenuAndGuards:
                        StepAnimalFloatMenuAndGuards();
                        break;
                    case Phase.AnimalInterruptJobWait:
                        StepAnimalInterruptJobWait();
                        break;
                    case Phase.AnimalSleepAndStatesWait:
                        StepAnimalSleepAndStatesWait();
                        break;
                    case Phase.AnimalNormalSpeedStart:
                        StepAnimalNormalSpeedStart();
                        break;
                    case Phase.AnimalNormalSpeedWait:
                        StepAnimalNormalSpeedWait();
                        break;
                    case Phase.AnimalScreenshotSetup:
                        StepAnimalScreenshotSetup();
                        break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL EXCEPTION phase=" + phase + " | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        // ==================== PART 1: 36-E TRADE DELIVERY SUPPLEMENT ====================

        private static void StepTradeSetupAndSell()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("R2_MAP_READY", map != null);
            if (map == null) { Finish(); return; }

            // Anesthetize ALL starter colonists so zero hauling contaminates trade inventory!
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                p.health.AddHediff(HediffDefOf.Anesthetic);
            }
            // Clear any pre-existing Silver / Resin anywhere on the map so net deltas are 100% isolated!
            resinDef = DefDatabase<ThingDef>.GetNamed("MEASFR_PetrifyingResin");
            foreach (Thing t in map.listerThings.ThingsOfDef(ThingDefOf.Silver).ToList())
            {
                if (t != null && !t.Destroyed) t.Destroy(DestroyMode.Vanish);
            }
            foreach (Thing t in map.listerThings.ThingsOfDef(resinDef).ToList())
            {
                if (t != null && !t.Destroyed) t.Destroy(DestroyMode.Vanish);
            }

            tradeOrigin = map.Center;
            ClearArea(map, tradeOrigin, 9, 9);
            operatorPawn = SpawnAdultColonist(map, tradeOrigin + new IntVec3(-4, 0, 0), "验收员");
            if (operatorPawn.workSettings != null) operatorPawn.workSettings.DisableAll();

            // Powered OrbitalTradeBeacon using full-charged Battery (per Mr.G's advice!)
            ThingDef batDef = DefDatabase<ThingDef>.GetNamed("Battery");
            ThingDef beaconDef = DefDatabase<ThingDef>.GetNamed("OrbitalTradeBeacon");
            ThingDef condDef = DefDatabase<ThingDef>.GetNamed("PowerConduit");
            for (int dx = -2; dx <= 0; dx++)
            {
                Thing cond = ThingMaker.MakeThing(condDef);
                cond.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(cond, tradeOrigin + new IntVec3(dx, 0, 0), map);
            }
            Thing batThing = ThingMaker.MakeThing(batDef);
            batThing.SetFaction(Faction.OfPlayer);
            Building bat = GenSpawn.Spawn(batThing, tradeOrigin + new IntVec3(-2, 0, 0), map) as Building;
            CompPowerBattery cpb = bat.TryGetComp<CompPowerBattery>();
            if (cpb != null) cpb.SetStoredEnergyPct(1f);

            Thing beaconThing = ThingMaker.MakeThing(beaconDef);
            beaconThing.SetFaction(Faction.OfPlayer);
            Building beacon = GenSpawn.Spawn(beaconThing, tradeOrigin, map) as Building;
            map.powerNetManager.UpdatePowerNetsAndConnections_First();
            CompPowerTrader bpt = beacon.TryGetComp<CompPowerTrader>();
            if (bpt != null && bpt.PowerNet != null) { bpt.PowerOn = true; bpt.PowerNet.PowerNetTick(); }

            // Spawn LEGAL Silver stacks (500 + 500 = 1000, respecting stackLimit=500!) + 15 Resin inside beacon range
            int silverLimit = ThingDefOf.Silver.stackLimit;
            Thing s1 = ThingMaker.MakeThing(ThingDefOf.Silver);
            s1.stackCount = Math.Min(500, silverLimit);
            GenSpawn.Spawn(s1, tradeOrigin + new IntVec3(1, 0, 0), map);
            Thing s2 = ThingMaker.MakeThing(ThingDefOf.Silver);
            s2.stackCount = Math.Min(500, silverLimit);
            GenSpawn.Spawn(s2, tradeOrigin + new IntVec3(2, 0, 0), map);

            Thing r1 = ThingMaker.MakeThing(resinDef);
            r1.stackCount = 15;
            GenSpawn.Spawn(r1, tradeOrigin + new IntVec3(0, 0, 1), map);

            // Prepare real Orbital_BulkGoods ship with real generated resin stock (seed 366000..366099 hit)
            TraderKindDef bulkOrbital = DefDatabase<TraderKindDef>.GetNamed("Orbital_BulkGoods");
            liveShip = new TradeShip(bulkOrbital, null);
            map.passingShipManager.AddShip(liveShip);
            // Legal silver stacks on ship
            for (int i = 0; i < 6; i++)
            {
                Thing ss = ThingMaker.MakeThing(ThingDefOf.Silver);
                ss.stackCount = 500;
                liveShip.GetDirectlyHeldThings().TryAdd(ss, false);
            }
            int shipResinStock = 0;
            for (int seed = 366000; seed < 366100 && shipResinStock <= 0; seed++)
            {
                Rand.PushState(seed);
                try
                {
                    foreach (StockGenerator sg in bulkOrbital.stockGenerators)
                    {
                        if (sg != null && sg.HandlesThingDef(resinDef) && !(sg is StockGenerator_BuyExpensiveSimple))
                        {
                            foreach (Thing gi in sg.GenerateThings(map.Tile, null).ToList())
                            {
                                if (gi.def == resinDef)
                                {
                                    shipResinStock += gi.stackCount;
                                    liveShip.GetDirectlyHeldThings().TryAdd(gi, false);
                                }
                                else if (!gi.Destroyed) gi.Destroy(DestroyMode.Vanish);
                            }
                        }
                    }
                }
                finally { Rand.PopState(); }
            }
            Check("T36E_LEGAL_SILVER_AND_SHIP_STOCK_READY",
                CountMapDef(map, ThingDefOf.Silver) == 1000 && CountMapDef(map, resinDef) == 15 && shipResinStock >= 5,
                "mapSilver=" + CountMapDef(map, ThingDefOf.Silver) + " mapResin=" + CountMapDef(map, resinDef) + " shipResin=" + shipResinStock);

            // TRANSACTION 1: REAL PLAYER SELL 10 RESIN
            sellSilverBefore = CountMapDef(map, ThingDefOf.Silver);
            sellResinBefore = CountMapDef(map, resinDef);
            TradeSession.SetupWith(liveShip, operatorPawn, false);
            try
            {
                Tradeable tr = TradeSession.deal.AllTradeables.FirstOrDefault(x => x != null && x.ThingDef == resinDef);
                if (tr != null)
                {
                    sellUnitPrice = tr.GetPriceFor(TradeAction.PlayerSells);
                    tr.AdjustTo(-10);
                    TradeSession.deal.UpdateCurrencyCount();
                    sellExpectedSilver = Math.Abs(TradeSession.deal.CurrencyTradeable.CountToTransfer);
                    sellRet = TradeSession.deal.TryExecute(out sellActuallyTraded);
                }
            }
            finally { TradeSession.Close(); }

            Info("T36E_SELL_EXECUTED", string.Format(CultureInfo.InvariantCulture,
                "ret={0} actuallyTraded={1} unitSell={2:F2} expectedSilverGain={3} resinImmediate={4}->{5} pendingPods={6}",
                sellRet, sellActuallyTraded, sellUnitPrice, sellExpectedSilver,
                sellResinBefore, CountMapDef(map, resinDef), HasPendingDropPods(map)));

            phaseTick = Now();
            phase = Phase.TradeWaitSellDropPod;
        }

        private static void StepTradeWaitSellDropPod()
        {
            if (HasPendingDropPods(map) && Now() - phaseTick < 900)
            {
                return;
            }
            // Wait 10 extra ticks after last skyfaller despawns so spawned things settle cleanly
            if (Now() - phaseTick < 25) return;

            int silverAfter = CountMapDef(map, ThingDefOf.Silver);
            int resinAfter = CountMapDef(map, resinDef);
            int silverGain = silverAfter - sellSilverBefore;
            int resinSent = sellResinBefore - resinAfter;
            Check("T36E_REAL_SELL_DELIVERED_AND_VERIFIED",
                sellRet && sellActuallyTraded && !HasPendingDropPods(map)
                && resinSent == 10 && silverGain == sellExpectedSilver && sellExpectedSilver > 0,
                string.Format(CultureInfo.InvariantCulture,
                    "ret={0} traded={1} unitSell={2:F2} resin={3}->{4} (-{5}) silver={6}->{7} (+{8} expected=+{9}) podsLeft={10}",
                    sellRet, sellActuallyTraded, sellUnitPrice, sellResinBefore, resinAfter, resinSent,
                    sellSilverBefore, silverAfter, silverGain, sellExpectedSilver, HasPendingDropPods(map)));

            phaseTick = Now();
            phase = Phase.TradeBuy;
        }

        private static void StepTradeBuy()
        {
            // TRANSACTION 2: REAL PLAYER BUY 5 RESIN (only after Sell delivery completely settled!)
            buySilverBefore = CountMapDef(map, ThingDefOf.Silver);
            buyResinBefore = CountMapDef(map, resinDef);
            buyQty = 5;
            TradeSession.SetupWith(liveShip, operatorPawn, false);
            try
            {
                Tradeable tr = TradeSession.deal.AllTradeables.FirstOrDefault(x => x != null && x.ThingDef == resinDef);
                if (tr != null)
                {
                    buyUnitPrice = tr.GetPriceFor(TradeAction.PlayerBuys);
                    tr.AdjustTo(buyQty);
                    TradeSession.deal.UpdateCurrencyCount();
                    buyExpectedSilverPaid = Math.Abs(TradeSession.deal.CurrencyTradeable.CountToTransfer);
                    buyRet = TradeSession.deal.TryExecute(out buyActuallyTraded);
                }
            }
            finally { TradeSession.Close(); }

            Info("T36E_BUY_EXECUTED", string.Format(CultureInfo.InvariantCulture,
                "ret={0} actuallyTraded={1} unitBuy={2:F2} buyQty={3} expectedSilverPaid={4} silverImmediate={5}->{6} pendingPods={7}",
                buyRet, buyActuallyTraded, buyUnitPrice, buyQty, buyExpectedSilverPaid,
                buySilverBefore, CountMapDef(map, ThingDefOf.Silver), HasPendingDropPods(map)));

            phaseTick = Now();
            phase = Phase.TradeWaitBuyDropPod;
        }

        private static void StepTradeWaitBuyDropPod()
        {
            if (HasPendingDropPods(map) && Now() - phaseTick < 900)
            {
                return;
            }
            if (Now() - phaseTick < 25) return;

            int silverAfter = CountMapDef(map, ThingDefOf.Silver);
            int resinAfter = CountMapDef(map, resinDef);
            int silverPaid = buySilverBefore - silverAfter;
            int resinReceived = resinAfter - buyResinBefore;
            Check("T36E_REAL_BUY_DELIVERED_AND_VERIFIED",
                buyRet && buyActuallyTraded && !HasPendingDropPods(map)
                && resinReceived == buyQty && silverPaid == buyExpectedSilverPaid && buyExpectedSilverPaid > 0,
                string.Format(CultureInfo.InvariantCulture,
                    "ret={0} traded={1} unitBuy={2:F2} resin={3}->{4} (+{5}) silver={6}->{7} (-{8} expected=-{9}) podsLeft={10}",
                    buyRet, buyActuallyTraded, buyUnitPrice, buyResinBefore, resinAfter, resinReceived,
                    buySilverBefore, silverAfter, silverPaid, buyExpectedSilverPaid, HasPendingDropPods(map)));

            // Clean up trade ship and area ONLY after both deliveries are verified!
            map.passingShipManager.RemoveShip(liveShip);
            ClearArea(map, tradeOrigin, 9, 9);
            phaseTick = Now();
            phase = Phase.AnimalFloatMenuAndGuards;
        }

        // ==================== PART 2: 36-1 NEON SUPPLEMENT ====================

        private static List<FloatMenuOption> GetRealFloatOptionsForAnimal(Pawn actor, Pawn animal)
        {
            return FloatMenuMakerMap.GetOptions(new List<Pawn> { actor }, animal.Position.ToVector3Shifted(), out _);
        }

        private static void StepAnimalFloatMenuAndGuards()
        {
            animalOrigin = map.Center;
            ClearArea(map, animalOrigin, 12, 12);
            operatorPawn.Position = animalOrigin + new IntVec3(-3, 0, 0);
            if (operatorPawn.pather != null) operatorPawn.pather.StopDead();

            // 1) No-vial disabled option on wild Rat
            Pawn menuRat = SpawnWildAnimal(map, "Rat", animalOrigin + new IntVec3(0, 0, 0), 3f, null);
            List<FloatMenuOption> noVialOpts = GetRealFloatOptionsForAnimal(operatorPawn, menuRat);
            bool hasNoVialDisabled = noVialOpts.Any(o => o != null && o.Disabled
                && (o.Label.IndexOf("catalyst", StringComparison.OrdinalIgnoreCase) >= 0 || o.Label.Contains("催化") || o.Label.Contains("Rat") || o.Label.Contains("老鼠")));
            Check("M36_MENU_NO_VIAL_DISABLED", hasNoVialDisabled,
                "labels=" + string.Join(";", noVialOpts.Where(o => o != null).Select(o => (o.Disabled ? "[D]" : "[E]") + o.Label).ToArray()));

            // Spawn a real Marble catalyst vial stack (count=3)
            ThingDef marbleVialDef = DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial");
            interruptVial = ThingMaker.MakeThing(marbleVialDef);
            interruptVial.stackCount = 3;
            GenSpawn.Spawn(interruptVial, animalOrigin + new IntVec3(-2, 0, 1), map);

            // 2) Enabled option on wild Rat (low-risk) and wild Thrumbo (high-risk)
            List<FloatMenuOption> ratOpts = GetRealFloatOptionsForAnimal(operatorPawn, menuRat);
            FloatMenuOption ratApplyOpt = ratOpts.FirstOrDefault(o => o != null && !o.Disabled && o.action != null
                && (o.Label.Contains("催化") || o.Label.IndexOf("Apply", StringComparison.OrdinalIgnoreCase) >= 0 || o.Label.IndexOf("catalyst", StringComparison.OrdinalIgnoreCase) >= 0));
            Check("M36_MENU_WILD_RAT_ENABLED_LOW_RISK", ratApplyOpt != null,
                "opt=" + (ratApplyOpt != null ? ratApplyOpt.Label : "null"));

            Pawn menuThrumbo = SpawnWildAnimal(map, "Thrumbo", animalOrigin + new IntVec3(2, 0, 0), 30f, null);
            List<FloatMenuOption> thrOpts = GetRealFloatOptionsForAnimal(operatorPawn, menuThrumbo);
            FloatMenuOption thrApplyOpt = thrOpts.FirstOrDefault(o => o != null && !o.Disabled && o.action != null
                && (o.Label.Contains("催化") || o.Label.IndexOf("Apply", StringComparison.OrdinalIgnoreCase) >= 0 || o.Label.IndexOf("catalyst", StringComparison.OrdinalIgnoreCase) >= 0));
            Check("M36_MENU_WILD_THRUMBO_ENABLED_HIGH_RISK", thrApplyOpt != null,
                "opt=" + (thrApplyOpt != null ? thrApplyOpt.Label : "null"));

            // 3) Invalid targets: unopened Hare, Tame Rat, Juvenile Rat, Already-Affected Rat
            Pawn hare = SpawnWildAnimal(map, "Hare", animalOrigin + new IntVec3(4, 0, 0), 3f, null);
            List<FloatMenuOption> hareOpts = GetRealFloatOptionsForAnimal(operatorPawn, hare);
            bool hareNoCatalyst = !hareOpts.Any(o => o != null && !o.Disabled && (o.Label.Contains("催化") || o.Label.IndexOf("catalyst", StringComparison.OrdinalIgnoreCase) >= 0));
            Check("M36_MENU_UNOPENED_HARE_NO_ENABLED_OPT", hareNoCatalyst);

            Pawn tameRat = SpawnWildAnimal(map, "Rat", animalOrigin + new IntVec3(4, 0, 2), 3f, Faction.OfPlayer);
            List<FloatMenuOption> tameOpts = GetRealFloatOptionsForAnimal(operatorPawn, tameRat);
            bool tameBlocked = !tameOpts.Any(o => o != null && !o.Disabled && (o.Label.Contains("催化") || o.Label.IndexOf("catalyst", StringComparison.OrdinalIgnoreCase) >= 0));
            Check("M36_MENU_TAME_RAT_BLOCKED", tameBlocked);

            Pawn juvRat = SpawnWildAnimal(map, "Rat", animalOrigin + new IntVec3(4, 0, -2), 0.05f, null);
            List<FloatMenuOption> juvOpts = GetRealFloatOptionsForAnimal(operatorPawn, juvRat);
            bool juvBlocked = !juvOpts.Any(o => o != null && !o.Disabled && (o.Label.Contains("催化") || o.Label.IndexOf("catalyst", StringComparison.OrdinalIgnoreCase) >= 0));
            Check("M36_MENU_JUVENILE_RAT_BLOCKED", juvBlocked);

            AsfrApi.Apply(menuRat, "MEASFR_Marble", 0.20f, AsfrSolidificationRules.SourceCatalystKey, false);
            List<FloatMenuOption> dupOpts = GetRealFloatOptionsForAnimal(operatorPawn, menuRat);
            bool dupBlocked = !dupOpts.Any(o => o != null && !o.Disabled && (o.Label.Contains("催化") || o.Label.IndexOf("catalyst", StringComparison.OrdinalIgnoreCase) >= 0));
            Check("M36_MENU_ALREADY_AFFECTED_RAT_BLOCKED", dupBlocked);

            // 4) Patch_AsfrAnimalSealedDownedGuard safety: lethal damage MUST still kill normal Rat & early-stage ASFR Rat!
            Pawn killNormalRat = SpawnWildAnimal(map, "Rat", animalOrigin + new IntVec3(6, 0, 0), 3f, null);
            killNormalRat.Kill(new DamageInfo(DamageDefOf.ExecutionCut, 999f, 999f));
            menuRat.Kill(new DamageInfo(DamageDefOf.ExecutionCut, 999f, 999f));
            Check("M36_FORCE_DOWNED_GUARD_DOES_NOT_BLOCK_NORMAL_DEATH",
                killNormalRat.Dead && menuRat.Dead,
                "normalDead=" + killNormalRat.Dead + " earlyAsfrDead=" + menuRat.Dead);

            // Clean up menu test animals
            foreach (Pawn tmp in new[] { menuThrumbo, hare, tameRat, juvRat })
            {
                if (tmp != null && !tmp.Destroyed) tmp.Destroy(DestroyMode.Vanish);
            }
            foreach (Corpse c in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>().ToList())
            {
                if (!c.Destroyed) c.Destroy(DestroyMode.Vanish);
            }

            // 5) Real JobDriver_AdministerAnimalCatalyst MID-JOB INTERRUPT -> 0 vials consumed!
            interruptRat = SpawnWildAnimal(map, "Rat", animalOrigin + new IntVec3(6, 0, 0), 3f, null);
            interruptVialBefore = CountMapDef(map, marbleVialDef);
            string failKey;
            Job intJob = JobDriver_AdministerAnimalCatalyst.CreateJob(operatorPawn, interruptRat, interruptVial, out failKey);
            bool startedInt = intJob != null && operatorPawn.jobs.TryTakeOrderedJob(intJob, JobTag.Misc);
            Check("M36_INTERRUPT_JOB_STARTED", startedInt, "failKey=" + (failKey ?? ""));
            phaseTick = Now();
            phase = Phase.AnimalInterruptJobWait;
        }

        private static void StepAnimalInterruptJobWait()
        {
            if (Now() - phaseTick < 35) return;
            // Interrupt BEFORE settlement!
            operatorPawn.jobs.EndCurrentJob(JobCondition.InterruptForced, false);
            ThingDef marbleVialDef = DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial");
            int vialsNow = CountMapDef(map, marbleVialDef)
                + (operatorPawn.carryTracker != null && operatorPawn.carryTracker.CarriedThing != null && operatorPawn.carryTracker.CarriedThing.def == marbleVialDef
                    ? operatorPawn.carryTracker.CarriedThing.stackCount : 0);
            Hediff_AsfrSolidification existing;
            bool hasHediff = AsfrApi.TryGet(interruptRat, out existing);
            Check("M36_INTERRUPT_CONSUMES_ZERO_VIALS_AND_NO_HEDIFF",
                vialsNow == interruptVialBefore && !hasHediff,
                "vials=" + interruptVialBefore + "->" + vialsNow + " hasHediff=" + hasHediff);
            if (interruptRat != null && !interruptRat.Destroyed) interruptRat.Destroy(DestroyMode.Vanish);

            // 6) Prepare Anesthesia / Downed / Sleeping Thrumbo matrix!
            // Drop any carried vial cleanly
            if (operatorPawn.carryTracker != null && operatorPawn.carryTracker.CarriedThing != null)
            {
                Thing _;
                operatorPawn.carryTracker.TryDropCarriedThing(operatorPawn.Position, ThingPlaceMode.Near, out _);
            }
            Thing extraVials = ThingMaker.MakeThing(marbleVialDef);
            extraVials.stackCount = 5;
            GenSpawn.Spawn(extraVials, operatorPawn.Position + new IntVec3(0, 0, 1), map);

            anesthThrumbo = SpawnWildAnimal(map, "Thrumbo", operatorPawn.Position + new IntVec3(2, 0, 0), 30f, null);
            anesthThrumbo.health.AddHediff(HediffDefOf.Anesthetic);

            downedThrumbo = SpawnWildAnimal(map, "Thrumbo", operatorPawn.Position + new IntVec3(2, 0, 2), 30f, null);
            // Down via extreme shock/anesthetic-equivalent non-lethal pain hediff
            HediffDef shockDef = DefDatabase<HediffDef>.GetNamedSilentFail("PsychicShock") ?? HediffDefOf.Anesthetic;
            downedThrumbo.health.AddHediff(shockDef);

            sleepThrumbo = SpawnWildAnimal(map, "Thrumbo", operatorPawn.Position + new IntVec3(2, 0, -2), 30f, null);
            if (sleepThrumbo.needs != null && sleepThrumbo.needs.rest != null) sleepThrumbo.needs.rest.CurLevel = 0.01f;
            Job sleepJob = JobMaker.MakeJob(JobDefOf.LayDown, sleepThrumbo.Position);
            sleepJob.forceSleep = true;
            sleepThrumbo.jobs.StartJob(sleepJob, JobCondition.InterruptForced);

            sleepStateStep = 0;
            phaseTick = Now();
            phase = Phase.AnimalSleepAndStatesWait;
        }

        private static void StepAnimalSleepAndStatesWait()
        {
            ThingDef marbleVialDef = DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial");
            if (sleepStateStep == 0)
            {
                if (Now() - phaseTick < 15) return;
                // Apply via real Job to Anesthetized Thrumbo
                Thing v = map.listerThings.ThingsOfDef(marbleVialDef).FirstOrDefault(t => t != null && t.Spawned && !t.Destroyed);
                Job j = JobDriver_AdministerAnimalCatalyst.CreateJob(operatorPawn, anesthThrumbo, v, out _);
                if (j != null) operatorPawn.jobs.TryTakeOrderedJob(j, JobTag.Misc);
                sleepStateStep = 1;
                phaseTick = Now();
                return;
            }
            if (sleepStateStep == 1)
            {
                Hediff_AsfrSolidification h;
                if (!AsfrApi.TryGet(anesthThrumbo, out h) && Now() - phaseTick < 600) return;
                bool atk = anesthThrumbo.CurJobDef == JobDefOf.AttackMelee;
                Check("M36_ANESTH_THRUMBO_APPLIED_NO_FORCED_ATTACK", h != null && !atk,
                    "applied=" + (h != null) + " job=" + (anesthThrumbo.CurJobDef != null ? anesthThrumbo.CurJobDef.defName : "null"));
                // Now apply to Downed Thrumbo
                Thing v = map.listerThings.ThingsOfDef(marbleVialDef).FirstOrDefault(t => t != null && t.Spawned && !t.Destroyed);
                Job j = JobDriver_AdministerAnimalCatalyst.CreateJob(operatorPawn, downedThrumbo, v, out _);
                if (j != null) operatorPawn.jobs.TryTakeOrderedJob(j, JobTag.Misc);
                sleepStateStep = 2;
                phaseTick = Now();
                return;
            }
            if (sleepStateStep == 2)
            {
                Hediff_AsfrSolidification h;
                if (!AsfrApi.TryGet(downedThrumbo, out h) && Now() - phaseTick < 600) return;
                bool atk = downedThrumbo.CurJobDef == JobDefOf.AttackMelee;
                Check("M36_DOWNED_THRUMBO_APPLIED_NO_FORCED_ATTACK", h != null && !atk,
                    "applied=" + (h != null) + " job=" + (downedThrumbo.CurJobDef != null ? downedThrumbo.CurJobDef.defName : "null"));
                // Now apply to Sleeping Thrumbo
                sleepWasAwakeBefore = RestUtility.Awake(sleepThrumbo);
                Thing v = map.listerThings.ThingsOfDef(marbleVialDef).FirstOrDefault(t => t != null && t.Spawned && !t.Destroyed);
                Job j = JobDriver_AdministerAnimalCatalyst.CreateJob(operatorPawn, sleepThrumbo, v, out _);
                if (j != null) operatorPawn.jobs.TryTakeOrderedJob(j, JobTag.Misc);
                sleepStateStep = 3;
                phaseTick = Now();
                return;
            }
            if (sleepStateStep == 3)
            {
                Hediff_AsfrSolidification h;
                if (!AsfrApi.TryGet(sleepThrumbo, out h) && Now() - phaseTick < 600) return;
                bool awakeAfter = RestUtility.Awake(sleepThrumbo);
                bool atk = sleepThrumbo.CurJobDef == JobDefOf.AttackMelee;
                // Consistent rule: if still asleep after contact, MUST NOT force AttackMelee; if woken up, AttackMelee is valid!
                bool consistent = (h != null) && (awakeAfter || !atk);
                Check("M36_SLEEPING_THRUMBO_STATE_CONSISTENT", consistent,
                    "applied=" + (h != null) + " awakeBefore=" + sleepWasAwakeBefore + " awakeAfter=" + awakeAfter
                    + " attackMelee=" + atk + " job=" + (sleepThrumbo.CurJobDef != null ? sleepThrumbo.CurJobDef.defName : "null"));

                foreach (Pawn t in new[] { anesthThrumbo, downedThrumbo, sleepThrumbo })
                {
                    if (t != null && !t.Destroyed) t.Destroy(DestroyMode.Vanish);
                }
                phase = Phase.AnimalNormalSpeedStart;
                phaseTick = Now();
            }
        }

        private static void StepAnimalNormalSpeedStart()
        {
            normalSpeedRat = SpawnWildAnimal(map, "Rat", animalOrigin + new IntVec3(0, 0, -4), 3f, null);
            AsfrApi.Apply(normalSpeedRat, "MEASFR_Marble", 0.15f, AsfrSolidificationRules.SourceCatalystKey, false);
            Hediff_AsfrSolidification h;
            AsfrApi.TryGet(normalSpeedRat, out h);
            normalSpeedSevBefore = h != null ? h.Severity : 0f;
            normalSpeedStartTick = Now();
            normalSpeedHeldNormal = true;
            if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            phase = Phase.AnimalNormalSpeedWait;
        }

        private static void StepAnimalNormalSpeedWait()
        {
            if (Find.TickManager != null && Find.TickManager.CurTimeSpeed != TimeSpeed.Normal)
            {
                normalSpeedHeldNormal = false;
            }
            if (Now() - normalSpeedStartTick < 360) return;

            Hediff_AsfrSolidification h;
            AsfrApi.TryGet(normalSpeedRat, out h);
            float sevAfter = h != null ? h.Severity : 0f;
            Check("M36_NORMAL_SPEED_REAL_PROGRESSION_OBSERVED",
                normalSpeedHeldNormal && h != null && sevAfter > normalSpeedSevBefore,
                string.Format(CultureInfo.InvariantCulture,
                    "speed=Normal ticks={0} sev={1:F5}->{2:F5} (+{3:F5})",
                    Now() - normalSpeedStartTick, normalSpeedSevBefore, sevAfter, sevAfter - normalSpeedSevBefore));

            if (normalSpeedRat != null && !normalSpeedRat.Destroyed) normalSpeedRat.Destroy(DestroyMode.Vanish);
            phase = Phase.AnimalScreenshotSetup;
            phaseTick = Now();
        }

        private static void StepAnimalScreenshotSetup()
        {
            IntVec3 camOrigin = map.Center;
            ClearArea(map, camOrigin, 8, 8);
            operatorPawn.Position = camOrigin + new IntVec3(-4, 0, 0);

            // Spawn & materialize 2 small Rats (ground + stand) and 2 giant Thrumbos (ground + stand) side-by-side!
            Pawn rG = SpawnWildAnimal(map, "Rat", camOrigin + new IntVec3(-2, 0, -1), 3f, null);
            AsfrApi.Apply(rG, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
            Thing_AsfrLivingStatue stRatG;
            GameComponent_AsfrMigration.TryMaterializePawn(rG, out stRatG, map, camOrigin + new IntVec3(-2, 0, -1));

            Pawn rS = SpawnWildAnimal(map, "Rat", camOrigin + new IntVec3(-2, 0, 2), 3f, null);
            AsfrApi.Apply(rS, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceFloraKey, true);
            Thing_AsfrLivingStatue stRatS;
            GameComponent_AsfrMigration.TryMaterializePawn(rS, out stRatS, map, camOrigin + new IntVec3(-2, 0, 2));

            Pawn tG = SpawnWildAnimal(map, "Thrumbo", camOrigin + new IntVec3(2, 0, -1), 30f, null);
            AsfrApi.Apply(tG, "MEASFR_Silver", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
            Thing_AsfrLivingStatue stThrG;
            GameComponent_AsfrMigration.TryMaterializePawn(tG, out stThrG, map, camOrigin + new IntVec3(2, 0, -1));

            Pawn tS = SpawnWildAnimal(map, "Thrumbo", camOrigin + new IntVec3(2, 0, 2), 30f, null);
            AsfrApi.Apply(tS, "MEASFR_Granite", 1.00f, AsfrSolidificationRules.SourceFloraKey, true);
            Thing_AsfrLivingStatue stThrS;
            GameComponent_AsfrMigration.TryMaterializePawn(tS, out stThrS, map, camOrigin + new IntVec3(2, 0, 2));

            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand");
            Building_AsfrDisplayStand sRat = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, ThingDefOf.WoodLog), camOrigin + new IntVec3(-2, 0, 2), map) as Building_AsfrDisplayStand;
            sRat.SetFaction(Faction.OfPlayer);
            sRat.BindDisplayedStatue(stRatS, "Gallery");

            Building_AsfrDisplayStand sThr = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, ThingDefOf.WoodLog), camOrigin + new IntVec3(2, 0, 2), map) as Building_AsfrDisplayStand;
            sThr.SetFaction(Faction.OfPlayer);
            sThr.BindDisplayedStatue(stThrS, "Gallery");

            Check("M36_SMALL_AND_GIANT_STATUES_MATERIALIZED_FOR_SHOT",
                stRatG != null && stRatS != null && stThrG != null && stThrS != null
                && stRatG.HasValidBodySizeSnapshot && stRatG.BodySizeSnapshotIsAnimal
                && stThrG.HasValidBodySizeSnapshot && stThrG.BodySizeSnapshotIsAnimal
                && sRat.HasDisplayedStatue && sThr.HasDisplayedStatue,
                string.Format(CultureInfo.InvariantCulture,
                    "ratSize={0:F2} thrumboSize={1:F2}",
                    stRatG != null ? stRatG.BodySizeSnapshot : 0f,
                    stThrG != null ? stThrG.BodySizeSnapshot : 0f));

            if (Find.CameraDriver != null)
            {
                Find.CameraDriver.JumpToCurrentMapLoc(camOrigin);
                Find.CameraDriver.SetRootPosAndSize(camOrigin.ToVector3Shifted(), 14f);
            }
            shotWaitFrames = 0;
            phase = Phase.AnimalScreenshotWait;
        }

        private static void Finish()
        {
            finished = true;
            phase = Phase.Done;
            Log.Message(Prefix + "SUMMARY mode=R2-Neon-Supp total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndR2NeonSupp();
        }
    }
}
