using System;
using System.Collections.Generic;
using System.Linq;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    public static class AsfrR6AnimalReclaimProbe
    {
        private const string Prefix = "[ASFR-R6-ANIMAL-RECLAIM] ";

        private enum Phase
        {
            WaitReady,
            SetupRoomAndStations,
            WaitPowerReady,
            RunCase1,
            WaitCase1,
            RunCase2,
            WaitCase2,
            RunCase3,
            WaitCase3,
            RunCase4,
            WaitCase4,
            Finish,
            Done
        }

        private static bool started;
        private static bool finished;
        private static int pass;
        private static int fail;
        private static Phase phase;
        private static int phaseTick;
        private static Map map;
        private static IntVec3 center;
        private static Pawn crafter;
        private static Building smelter;
        private static Building stonecutter;
        private static Building_AsfrDisplayStand stand;

        private static Pawn curAnimal;
        private static Thing_AsfrLivingStatue curStatue;
        private static string curOrderId;
        private static int curExpectedOut;
        private static int curMatBefore;
        private static ThingDef curMatDef;
        private static int curStandsBefore;

        private static int Now() => Find.TickManager != null ? Find.TickManager.TicksGame : 0;

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok) pass++; else fail++;
            string line = Prefix + (ok ? "CHECK PASS " : "CHECK FAIL ") + name
                + (string.IsNullOrEmpty(detail) ? "" : " | " + detail);
            if (ok) Log.Message(line); else Log.Error(line);
        }

        private static void Info(string tag, string detail)
        {
            Log.Message(Prefix + "INFO " + tag + " | " + detail);
        }

        public static void Begin()
        {
            started = true; finished = false;
            pass = 0; fail = 0;
            phase = Phase.WaitReady;
            phaseTick = Now();
            Log.Message(Prefix + "START mode=R6-Animal-Reclaim-Audit");
        }

        public static void Update()
        {
            if (started && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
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
                        phase = Phase.SetupRoomAndStations;
                        break;
                    case Phase.SetupRoomAndStations: StepSetup(); break;
                    case Phase.WaitPowerReady:
                        CompPowerTrader scpt = smelter != null ? smelter.GetComp<CompPowerTrader>() : null;
                        if (Now() - phaseTick < 400 && (scpt == null || !scpt.PowerOn)) return;
                        Info("SMELTER_POWER", "powerOn=" + (scpt != null && scpt.PowerOn) + " waited=" + (Now() - phaseTick));
                        phase = Phase.RunCase1;
                        phaseTick = Now();
                        break;
                    case Phase.RunCase1:
                        StartAnimalCase("CASE1_MUFFALO_GOLD_SMELT", "Muffalo", false, "MEASFR_Gold", false);
                        phase = Phase.WaitCase1;
                        phaseTick = Now();
                        break;
                    case Phase.WaitCase1:
                        if (WaitCaseDone("CASE1_MUFFALO_GOLD_SMELT"))
                        {
                            phase = Phase.RunCase2;
                            phaseTick = Now();
                        }
                        break;
                    case Phase.RunCase2:
                        StartAnimalCase("CASE2_THRUMBO_MARBLE_DECOMPOSE", "Thrumbo", false, "MEASFR_Marble", false);
                        phase = Phase.WaitCase2;
                        phaseTick = Now();
                        break;
                    case Phase.WaitCase2:
                        if (WaitCaseDone("CASE2_THRUMBO_MARBLE_DECOMPOSE"))
                        {
                            phase = Phase.RunCase3;
                            phaseTick = Now();
                        }
                        break;
                    case Phase.RunCase3:
                        StartAnimalCase("CASE3_RAT_GOLD_SMELT", "Rat", false, "MEASFR_Gold", false);
                        phase = Phase.WaitCase3;
                        phaseTick = Now();
                        break;
                    case Phase.WaitCase3:
                        if (WaitCaseDone("CASE3_RAT_GOLD_SMELT"))
                        {
                            phase = Phase.RunCase4;
                            phaseTick = Now();
                        }
                        break;
                    case Phase.RunCase4:
                        StartAnimalCase("CASE4_THRUMBO_STAND_RELEASE_THEN_SMELT", "Thrumbo", false, "MEASFR_Gold", true);
                        phase = Phase.WaitCase4;
                        phaseTick = Now();
                        break;
                    case Phase.WaitCase4:
                        if (WaitCaseDone("CASE4_THRUMBO_STAND_RELEASE_THEN_SMELT"))
                        {
                            phase = Phase.Finish;
                            phaseTick = Now();
                        }
                        break;
                    case Phase.Finish:
                        Finish();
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

        private static int CountThingOnMap(ThingDef def)
        {
            if (map == null || def == null || map.listerThings == null) return 0;
            return map.listerThings.ThingsOfDef(def).Sum(t => t != null && !t.Destroyed ? t.stackCount : 0);
        }

        private static int CountAllStatuesOnMap()
        {
            ThingDef stDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.LivingStatueDefName);
            if (map == null || stDef == null || map.listerThings == null) return 0;
            return map.listerThings.ThingsOfDef(stDef).Count(t => t != null && !t.Destroyed);
        }

        private static int CountAllStandsOnMap()
        {
            ThingDef sd = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_LivingDisplayStand");
            if (map == null || sd == null || map.listerThings == null) return 0;
            return map.listerThings.ThingsOfDef(sd).Count(t => t != null && !t.Destroyed);
        }

        private static void StepSetup()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            center = map.Center;
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                p.health.AddHediff(HediffDefOf.Anesthetic);
            }

            for (int dz = -9; dz <= 9; dz++)
            {
                for (int dx = -9; dx <= 9; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    foreach (Thing t in c.GetThingList(map).ToList())
                    {
                        if (t is Pawn) continue;
                        if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                    }
                    map.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                }
            }
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();

            ThingDef vano = DefDatabase<ThingDef>.GetNamedSilentFail("VanometricPowerCell") ?? DefDatabase<ThingDef>.GetNamed("WoodFiredGenerator");
            for (int i = 0; i < 2; i++)
            {
                Thing power = ThingMaker.MakeThing(vano);
                power.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(power, center + new IntVec3(-6 + i * 2, 0, 5), map);
            }
            ThingDef conduit = DefDatabase<ThingDef>.GetNamed("PowerConduit");
            for (int x = -6; x <= 4; x++)
            {
                Thing cd = ThingMaker.MakeThing(conduit);
                cd.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(cd, center + new IntVec3(x, 0, 4), map);
            }
            Thing smT = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("ElectricSmelter"));
            smT.SetFaction(Faction.OfPlayer);
            smelter = GenSpawn.Spawn(smT, center + new IntVec3(-2, 0, 2), map, Rot4.South) as Building;

            Thing stT = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("TableStonecutter"), ThingDefOf.Steel);
            stT.SetFaction(Faction.OfPlayer);
            stonecutter = GenSpawn.Spawn(stT, center + new IntVec3(3, 0, 2), map, Rot4.South) as Building;

            Thing sdT = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand"), DefDatabase<ThingDef>.GetNamed("BlocksMarble"));
            sdT.SetFaction(Faction.OfPlayer);
            stand = GenSpawn.Spawn(sdT, center + new IntVec3(0, 0, -4), map) as Building_AsfrDisplayStand;

            map.powerNetManager.UpdatePowerNetsAndConnections_First();

            for (int tries = 0; tries < 25; tries++)
            {
                Pawn cand = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    map.Tile, fixedBiologicalAge: 28f));
                if (!cand.WorkTypeIsDisabled(WorkTypeDefOf.Crafting) && !cand.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))
                {
                    crafter = cand;
                    break;
                }
            }
            crafter.Name = new NameTriple("R6工匠", "R6工匠", "R6工匠");
            if (crafter.health != null && crafter.health.hediffSet != null)
            {
                foreach (Hediff h in crafter.health.hediffSet.hediffs.ToList()) crafter.health.RemoveHediff(h);
            }
            if (crafter.workSettings != null)
            {
                crafter.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                crafter.workSettings.DisableAll();
                crafter.workSettings.SetPriority(WorkTypeDefOf.Crafting, 1);
                crafter.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
            }
            if (crafter.skills != null)
            {
                SkillRecord cr = crafter.skills.GetSkill(SkillDefOf.Crafting);
                if (cr != null) cr.Level = 10;
            }
            GenSpawn.Spawn(crafter, center + new IntVec3(0, 0, -1), map);
            if (crafter.needs != null)
            {
                if (crafter.needs.food != null) crafter.needs.food.CurLevel = 1f;
                if (crafter.needs.rest != null) crafter.needs.rest.CurLevel = 1f;
                if (crafter.needs.joy != null) crafter.needs.joy.CurLevel = 0.8f;
            }

            phase = Phase.WaitPowerReady;
            phaseTick = Now();
        }

        private static void StartAnimalCase(string tag, string kindName, bool tamed, string matDefName, bool mountOnStandFirst)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamed(kindName);
            Faction fac = tamed ? Faction.OfPlayer : null;
            curAnimal = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                kind, fac, PawnGenerationContext.NonPlayer, map.Tile, fixedBiologicalAge: 10f));
            IntVec3 spawnCell = center + new IntVec3(-2, 0, -2);
            GenSpawn.Spawn(curAnimal, spawnCell, map);
            bool applied = AsfrApi.Apply(curAnimal, matDefName, 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            bool matOk = GameComponent_AsfrMigration.TryMaterializePawn(curAnimal, out curStatue, map, spawnCell);
            Info(tag + "_MAT", "tamed=" + tamed + " kind=" + kindName + " applied=" + applied + " matOk=" + matOk + " statue=" + (curStatue != null));

            if (mountOnStandFirst && stand != null && curStatue != null)
            {
                curStatue.Position = stand.Position;
                stand.BindDisplayedStatue(curStatue, "TestStand");
                AsfrReclamationOrder blockedOrder;
                string blockedReason;
                bool blocked = !AsfrReclamationUi.TryCreateOrder(crafter, curStatue, null, out blockedOrder, out blockedReason);
                Check(tag + "_BLOCKED_WHILE_ON_STAND", blocked && blockedReason == AsfrReclamationReasons.OnStand,
                    "blocked=" + blocked + " reason=" + (blockedReason ?? "null"));
                stand.ReleaseDisplayedStatue();
                curStatue.Position = spawnCell;
            }

            curStandsBefore = CountAllStandsOnMap();
            curMatDef = matDefName == "MEASFR_Gold" ? ThingDefOf.Gold : DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            curMatBefore = CountThingOnMap(curMatDef);

            AsfrReclamationMaterialSpec spec;
            string reason;
            AsfrReclamationRules.TryResolveStatueSpec(curStatue, out spec, out reason);
            AsfrReclamationOrder order;
            bool built = AsfrReclamationUi.TryCreateOrder(crafter, curStatue, spec, out order, out reason);
            curOrderId = order != null ? order.orderId : string.Empty;
            curExpectedOut = order != null ? order.outputCount : -1;
            Check(tag + "_ORDER_BUILT", built && order != null && order.targetKind == AsfrReclamationTargetKind.Animal,
                "built=" + built + " reason=" + (reason ?? "none") + " expectedOut=" + curExpectedOut
                + " workCell=" + (order != null ? order.workCell.ToString() : "null"));

            if (built && order != null)
            {
                Building stn;
                bool accepted = AsfrReclamationUi.TryAcceptOrder(order, crafter, curStatue, out stn, out reason);
                Check(tag + "_ORDER_ACCEPTED", accepted, "accepted=" + accepted + " reason=" + (reason ?? "none"));
                if (accepted)
                {
                    Job job = JobDriver_ReclaimStatue.CreateJob(order, curStatue, stn);
                    if (job != null)
                    {
                        crafter.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                    }
                }
            }
        }

        private static bool WaitCaseDone(string tag)
        {
            if (Now() - phaseTick < 30) return false;
            if (Now() - phaseTick < 2500 && crafter.jobs != null && crafter.jobs.curDriver is JobDriver_ReclaimStatue)
            {
                return false;
            }

            if (Now() - phaseTick < 40) return false;

            GameComponent_AsfrReclamation comp = GameComponent_AsfrReclamation.Current;
            AsfrReclamationRecord rec = comp != null && !string.IsNullOrEmpty(curOrderId) ? comp.FindByOrderId(curOrderId) : null;
            int statuesLeft = CountAllStatuesOnMap();
            int standsAfter = CountAllStandsOnMap();
            int matAfter = CountThingOnMap(curMatDef);
            int matDelta = matAfter - curMatBefore;
            int corpsesLeft = map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse)
                .Count(c => c is Corpse cp && !cp.Destroyed && cp.InnerPawn == curAnimal);

            bool animalDead = curAnimal != null && curAnimal.Dead;
            bool animalNotSpawned = curAnimal != null && !curAnimal.Spawned;
            bool statueDestroyed = curStatue != null && curStatue.Destroyed;
            bool noEmptyShellOnMap = statuesLeft == 0;
            bool noExtraStand = standsAfter == curStandsBefore;
            bool outputOk = matDelta == curExpectedOut && curExpectedOut > 0;
            bool recCompleted = rec != null && rec.phase == AsfrReclamationPhase.Completed;

            Info(tag + "_AUDIT",
                "phase=" + (rec != null ? rec.phase.ToString() : "null")
                + " lastOutcome=" + (rec != null ? rec.lastOutcome : "null")
                + " animalDead=" + animalDead + " animalSpawned=" + (curAnimal != null && curAnimal.Spawned)
                + " statueDestroyed=" + statueDestroyed + " statuesLeftOnMap=" + statuesLeft
                + " corpsesLeft=" + corpsesLeft + " stands=" + curStandsBefore + "->" + standsAfter
                + " matDelta=" + matDelta + "/" + curExpectedOut);

            Check(tag + "_CONSUMED_NO_SHELL_NO_LIVE_ANIMAL",
                recCompleted && animalDead && animalNotSpawned && statueDestroyed && noEmptyShellOnMap && corpsesLeft == 0 && noExtraStand && outputOk,
                "rec=" + (rec != null ? rec.phase.ToString() : "null")
                + " dead=" + animalDead + " spawned=" + (curAnimal != null && curAnimal.Spawned)
                + " statuesLeft=" + statuesLeft + " corpses=" + corpsesLeft
                + " stands=" + curStandsBefore + "->" + standsAfter + " matDelta=" + matDelta + "/" + curExpectedOut);

            return true;
        }

        private static void Finish()
        {
            finished = true;
            phase = Phase.Done;
            Log.Message(Prefix + "SUMMARY mode=R6-Animal-Reclaim total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            Application.Quit();
        }
    }
}
