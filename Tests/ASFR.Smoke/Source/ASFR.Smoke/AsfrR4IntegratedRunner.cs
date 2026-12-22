using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MindExpansion;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 R4 Final Integrated Real-Machine QA Runner (Same-DLL):
    ///   -me-asfr-r4-int-live  : 36-2D tabletop + 35 same-material swap/cancel + 35 Spouse death memory (exact def/otherPawn/age)
    ///                           + 35 PostDeathPreOutput breakpoint (save before payout)
    ///                           + 37-A viewing eligibility (normal, blind, real sleep, anesthetic, mid-watch blind interrupt, joy, silence)
    ///                           + 37-B dwell deduplication, protected milestones, inspect string hygiene
    ///                           + 37-C room beauty check on integrated DLL
    ///   -me-asfr-r4-int-cold1 : Cold reload #1 -> 35 pending payout completes once (+35), 37-B dwell dedup survives Scribe,
    ///                           37-B leave-and-return records 2nd Observed -> saves Cold2
    ///   -me-asfr-r4-int-cold2 : Cold reload #2 -> 35 zero duplicate payout (delta=0), zero empty shell
    /// </summary>
    public static class AsfrR4IntegratedRunner
    {
        private const string Prefix = "[ASFR-R4-INT] ";
        public const string SaveCold1 = "ME_R4_Int_Cold1";
        public const string SaveCold2 = "ME_R4_Int_Cold2";
        private const string MarkerFile = "ASFR_R4_Int_Marker.txt";

        private static bool started;
        private static bool finished;
        private static string modeTag = "Live";
        private static bool coldLoaded;
        private static int pass;
        private static int fail;
        private static Map map;
        private static IntVec3 origin;
        private static string shotsDir;

        private enum Phase
        {
            WaitReady,
            SetupWorkshop,
            PowerWarmup,
            R35_SwapAndSpouseStart,
            R35_WaitSpouseReclaim,
            R35_PostDeathHookStart,
            R35_WaitPostDeathHook,

            R37_SetupRoom,
            R37_WaitSleeperAsleep,
            R37_NormalAdmireStart,
            R37_NormalAdmireWait,
            R37_InterruptAdmireStart,
            R37_InterruptAdmireWait,
            R37_DwellWaitFirst,
            R37_DwellWaitDedup,
            R37_MilestonesAndInspect,
            R37_ShotWait,
            Live_SaveCold1,

            Cold1_VerifyStart,
            Cold1_WaitDedupAndPayout,
            Cold1_LeaveRoomWait,
            Cold1_ReturnRoomWait,
            Cold1_SaveCold2,

            Cold2_VerifyZeroDup,

            Finish,
            Done
        }

        private static Phase phase = Phase.WaitReady;
        private static int phaseTick;
        private static int shotFrames;

        // Workshop / 35 state
        private static Pawn crafter;
        private static Pawn spousePawn;
        private static Building smelter;
        private static Building stonecutter;
        private static Pawn spouseVictim;
        private static Thing_AsfrLivingStatue spouseStatue;
        private static int goldBeforeSpouse;
        private static int spouseStartTick;

        private static Pawn bpVictim;
        private static Thing_AsfrLivingStatue bpStatue;
        private static string bpOrderId;
        private static int bpMarbleBefore;
        private static bool bpHookHit;

        // 37 Room state
        private static IntVec3 roomCenter;
        private static Building_AsfrDisplayStand stand;
        private static Thing_AsfrLivingStatue standStatue;
        private static Pawn blindPawn;
        private static Pawn sleepPawn;
        private static Pawn anesthPawn;
        private static Pawn normalAdmirer;
        private static float normalJoyBefore;
        private static int normalAdmireCountBefore;
        private static Pawn interruptAdmirer;
        private static bool interruptBlinded;
        private static float interruptJoyAtBlind;
        private static int interruptAdmireCountBefore;
        private static Pawn dwellObserver;
        private static int dwellObsBefore;

        // Cold state
        private static string mBpOrderId;
        private static int mBpVictimId;
        private static int mBpMarbleBefore;
        private static string mStandStatueUid;
        private static int mDwellObsAtSave;

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok) pass++; else fail++;
            string line = Prefix + (ok ? "CHECK PASS " : "CHECK FAIL ") + name
                + (string.IsNullOrEmpty(detail) ? "" : " | " + detail);
            if (ok) Log.Message(line); else Log.Error(line);
        }

        private static void Info(string name, string detail)
        {
            Log.Message(Prefix + "INFO " + name + " | " + detail);
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        public static void BeginLive()
        {
            Reset("Live");
            phase = Phase.WaitReady;
            Log.Message(Prefix + "START mode=R4-Int-Live shotsDir=" + shotsDir);
        }

        public static void BeginCold1()
        {
            Reset("Cold1");
            coldLoaded = false;
            phase = Phase.Cold1_VerifyStart;
            Log.Message(Prefix + "START mode=R4-Int-Cold1");
        }

        public static void BeginCold2()
        {
            Reset("Cold2");
            coldLoaded = false;
            phase = Phase.Cold2_VerifyZeroDup;
            Log.Message(Prefix + "START mode=R4-Int-Cold2");
        }

        public static void OnColdLoaded()
        {
            if (modeTag == "Live" || finished) return;
            coldLoaded = true;
            phaseTick = Now();
            Log.Message(Prefix + "COLD_LOADED mode=" + modeTag + " tick=" + phaseTick);
        }

        private static void Reset(string tag)
        {
            started = true;
            finished = false;
            modeTag = tag;
            pass = 0;
            fail = 0;
            phaseTick = Now();
            AsfrAnimalVisualPipeline.ActiveMode = AsfrAnimalVisualMode.SculptedMaterialC;
            SetPostDeathPreOutputHook(null);
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R4IntShots");
            Directory.CreateDirectory(shotsDir);
        }

        private static void SetPostDeathPreOutputHook(Action<AsfrReclamationRecord> hook)
        {
            Type t = typeof(GameComponent_AsfrReclamation).Assembly.GetType("MindExpansion.ASFR.AsfrReclamationTestHooks");
            if (t == null) return;
            PropertyInfo pi = t.GetProperty("PostDeathPreOutputHook", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (pi != null) pi.SetValue(null, hook);
        }

        public static void Update()
        {
            if (!started || finished || Find.TickManager == null) return;
            if (phase == Phase.R37_ShotWait)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                shotFrames++;
                string shotPath = Path.Combine(shotsDir, "R4_Integrated_37_Exhibition.png");
                if (shotFrames == 6) ScreenCapture.CaptureScreenshot(shotPath);
                else if (shotFrames >= 16)
                {
                    bool ready = File.Exists(shotPath) && new FileInfo(shotPath).Length > 2000;
                    if (ready || shotFrames >= 90)
                    {
                        Check("R37_EXHIBITION_SHOT", ready, "bytes=" + (ready ? new FileInfo(shotPath).Length : 0));
                        phase = Phase.Live_SaveCold1;
                        phaseTick = Now();
                    }
                }
            }
            else
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void Tick()
        {
            if (!started || finished) return;
            if (modeTag != "Live" && !coldLoaded) return;
            try
            {
                switch (phase)
                {
                    case Phase.WaitReady:
                        if (Now() - phaseTick < 15) return;
                        phase = Phase.SetupWorkshop;
                        break;
                    case Phase.SetupWorkshop: StepSetupWorkshop(); break;
                    case Phase.PowerWarmup: StepPowerWarmup(); break;
                    case Phase.R35_SwapAndSpouseStart: StepR35SwapAndSpouseStart(); break;
                    case Phase.R35_WaitSpouseReclaim: StepR35WaitSpouseReclaim(); break;
                    case Phase.R35_PostDeathHookStart: StepR35PostDeathHookStart(); break;
                    case Phase.R35_WaitPostDeathHook: StepR35WaitPostDeathHook(); break;

                    case Phase.R37_SetupRoom: StepR37SetupRoom(); break;
                    case Phase.R37_WaitSleeperAsleep: StepR37WaitSleeperAsleep(); break;
                    case Phase.R37_NormalAdmireStart: StepR37NormalAdmireStart(); break;
                    case Phase.R37_NormalAdmireWait: StepR37NormalAdmireWait(); break;
                    case Phase.R37_InterruptAdmireStart: StepR37InterruptAdmireStart(); break;
                    case Phase.R37_InterruptAdmireWait: StepR37InterruptAdmireWait(); break;
                    case Phase.R37_DwellWaitFirst: StepR37DwellWaitFirst(); break;
                    case Phase.R37_DwellWaitDedup: StepR37DwellWaitDedup(); break;
                    case Phase.R37_MilestonesAndInspect: StepR37MilestonesAndInspect(); break;
                    case Phase.Live_SaveCold1: StepLiveSaveCold1(); break;

                    case Phase.Cold1_VerifyStart:
                        if (Now() - phaseTick < 20) return;
                        StepCold1VerifyStart();
                        break;
                    case Phase.Cold1_WaitDedupAndPayout: StepCold1WaitDedupAndPayout(); break;
                    case Phase.Cold1_LeaveRoomWait: StepCold1LeaveRoomWait(); break;
                    case Phase.Cold1_ReturnRoomWait: StepCold1ReturnRoomWait(); break;
                    case Phase.Cold1_SaveCold2: StepCold1SaveCold2(); break;

                    case Phase.Cold2_VerifyZeroDup:
                        if (Now() - phaseTick < 120) return;
                        StepCold2VerifyZeroDup();
                        break;

                    case Phase.Finish: StepFinish(); break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "EXCEPTION in phase=" + phase + ": " + ex);
                SetPostDeathPreOutputHook(null);
                StepFinish();
            }
        }

        // ==================== HELPERS ====================

        private static void LockNoonClear()
        {
            if (map == null || Find.TickManager == null) return;
            float curHour = GenLocalDate.HourFloat(map);
            if (Mathf.Abs(curHour - 12f) > 0.4f)
            {
                float delta = 12f - curHour;
                if (delta < 0f) delta += 24f;
                int add = Mathf.RoundToInt(delta * 2500f);
                if (add > 0) Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + add);
            }
            WeatherDef clear = DefDatabase<WeatherDef>.GetNamedSilentFail("Clear");
            if (clear != null && map.weatherManager != null) map.weatherManager.TransitionTo(clear);
        }

        private static void ClearArea(IntVec3 center, int rx, int rz, bool layFloor)
        {
            TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("TileGranite") ?? TerrainDefOf.Concrete;
            for (int dx = -rx; dx <= rx; dx++)
            {
                for (int dz = -rz; dz <= rz; dz++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    foreach (Thing t in c.GetThingList(map).ToList())
                    {
                        if (t is Pawn) continue;
                        if (t.def != null && !t.def.destroyable) continue;
                        if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                    }
                    if (map.roofGrid.Roofed(c)) map.roofGrid.SetRoof(c, null);
                    if (layFloor) map.terrainGrid.SetTerrain(c, floor);
                }
            }
        }

        private static Pawn SpawnColonist(IntVec3 cell, string name, int craftingSkill)
        {
            PawnGenerationRequest req = new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                map.Tile, forceGenerateNewPawn: true, allowDead: false, allowDowned: false,
                canGeneratePawnRelations: false, mustBeCapableOfViolence: false,
                fixedBiologicalAge: 28f, fixedChronologicalAge: 28f);
            Pawn p = PawnGenerator.GeneratePawn(req);
            p.Name = new NameSingle(name);
            if (p.skills != null)
            {
                SkillRecord cr = p.skills.GetSkill(SkillDefOf.Crafting);
                if (cr != null && !cr.TotallyDisabled) cr.Level = craftingSkill;
            }
            if (p.needs != null)
            {
                if (p.needs.food != null) p.needs.food.CurLevel = 1f;
                if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
                if (p.needs.joy != null) p.needs.joy.CurLevel = 0.5f;
            }
            GenSpawn.Spawn(p, cell, map);
            return p;
        }

        private static Pawn SpawnCrafter(IntVec3 cell, string name, int skill)
        {
            for (int i = 0; i < 30; i++)
            {
                Pawn c = SpawnColonist(cell, name, skill);
                SkillRecord cr = c.skills != null ? c.skills.GetSkill(SkillDefOf.Crafting) : null;
                if (!c.WorkTagIsDisabled(WorkTags.Crafting) && !c.WorkTypeIsDisabled(WorkTypeDefOf.Crafting)
                    && !c.WorkTypeIsDisabled(WorkTypeDefOf.Hauling) && cr != null && !cr.TotallyDisabled)
                {
                    c.workSettings.SetPriority(WorkTypeDefOf.Crafting, 1);
                    c.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
                    cr.Level = skill;
                    return c;
                }
                c.DeSpawn(DestroyMode.Vanish);
                c.Destroy(DestroyMode.Vanish);
            }
            throw new InvalidOperationException("No capable crafter");
        }

        private static Thing_AsfrLivingStatue CreateStatue(string animalKindOrNull, string matDef, IntVec3 cell, string humanName, out Pawn victim)
        {
            if (!string.IsNullOrEmpty(animalKindOrNull))
            {
                PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamed(animalKindOrNull);
                PawnGenerationRequest req = new PawnGenerationRequest(
                    kind, null, PawnGenerationContext.NonPlayer, map.Tile,
                    forceGenerateNewPawn: true, allowDead: false, allowDowned: false,
                    canGeneratePawnRelations: false, fixedBiologicalAge: 10f, fixedChronologicalAge: 10f);
                victim = PawnGenerator.GeneratePawn(req);
                GenSpawn.Spawn(victim, cell, map);
            }
            else
            {
                victim = SpawnColonist(cell, humanName, 5);
                if (victim.apparel != null) victim.apparel.DestroyAll();
                if (victim.equipment != null) victim.equipment.DestroyAllEquipment();
                if (victim.inventory != null) victim.inventory.DestroyAll();
            }
            AsfrApi.Apply(victim, matDef, 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
            Thing_AsfrLivingStatue st;
            bool ok = GameComponent_AsfrMigration.TryMaterializePawn(victim, out st, map, cell);
            if (!ok || st == null) throw new InvalidOperationException("Materialize failed");
            st.SetForbidden(false, false);
            return st;
        }

        private static bool TryDispatchReclaim(Pawn worker, Thing_AsfrLivingStatue st, out AsfrReclamationOrder order, out string reason)
        {
            order = null;
            AsfrReclamationMaterialSpec spec;
            if (!AsfrReclamationRules.TryResolveStatueSpec(st, out spec, out reason)) return false;
            if (!AsfrReclamationUi.TryCreateOrder(worker, st, spec, out order, out reason)) return false;
            Building accSt;
            if (!AsfrReclamationUi.TryAcceptOrder(order, worker, st, out accSt, out reason)) return false;
            Job job = JobDriver_ReclaimStatue.CreateJob(order, st, accSt);
            if (job == null || !worker.jobs.TryTakeOrderedJob(job, JobTag.Misc)) { reason = "JobStartFailed"; return false; }
            return true;
        }

        private static int CountDef(ThingDef def)
        {
            return map.listerThings.ThingsOfDef(def).Sum(t => t.stackCount);
        }

        private static void BlindPawn(Pawn p)
        {
            List<BodyPartRecord> eyes = p.health.hediffSet.GetNotMissingParts()
                .Where(bp => bp.def != null && bp.def.defName == "Eye").ToList();
            foreach (BodyPartRecord eye in eyes)
            {
                p.health.AddHediff(HediffDefOf.MissingBodyPart, eye);
            }
            p.health.capacities.Notify_CapacityLevelsDirty();
        }

        private static int CountHistoryKey(Thing_AsfrLivingStatue st, string eventKey)
        {
            if (st == null || st.ObjectiveHistory == null) return 0;
            return st.ObjectiveHistory.Count(e => e != null && string.Equals(e.eventKey, eventKey, StringComparison.Ordinal));
        }

        // ==================== WORKSHOP + 36-2D + 35 ====================

        private static void StepSetupWorkshop()
        {
            map = Find.CurrentMap;
            if (map == null) return;
            origin = map.Center;
            LockNoonClear();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (!p.Destroyed) p.Destroy(DestroyMode.Vanish);
            }
            ClearArea(origin, 12, 10, true);

            ThingDef vanoDef = DefDatabase<ThingDef>.GetNamed("VanometricPowerCell");
            ThingDef conduitDef = DefDatabase<ThingDef>.GetNamed("PowerConduit");
            ThingDef smeltDef = DefDatabase<ThingDef>.GetNamed("ElectricSmelter");
            ThingDef stoneDef = DefDatabase<ThingDef>.GetNamed("TableStonecutter");

            Building v1 = GenSpawn.Spawn(ThingMaker.MakeThing(vanoDef), origin + new IntVec3(-5, 0, -4), map) as Building;
            v1.SetFaction(Faction.OfPlayer);
            Building v2 = GenSpawn.Spawn(ThingMaker.MakeThing(vanoDef), origin + new IntVec3(-4, 0, -4), map) as Building;
            v2.SetFaction(Faction.OfPlayer);
            for (int x = -5; x <= 1; x++)
            {
                Building c = GenSpawn.Spawn(ThingMaker.MakeThing(conduitDef), origin + new IntVec3(x, 0, -5), map) as Building;
                c.SetFaction(Faction.OfPlayer);
            }
            smelter = GenSpawn.Spawn(ThingMaker.MakeThing(smeltDef), origin + new IntVec3(0, 0, -4), map, Rot4.North) as Building;
            smelter.SetFaction(Faction.OfPlayer);
            stonecutter = GenSpawn.Spawn(ThingMaker.MakeThing(stoneDef, ThingDefOf.WoodLog), origin + new IntVec3(4, 0, -4), map, Rot4.North) as Building;
            stonecutter.SetFaction(Faction.OfPlayer);
            map.powerNetManager.UpdatePowerNetsAndConnections_First();

            crafter = SpawnCrafter(origin + new IntVec3(2, 0, -2), "R4集成工匠", 10);
            spousePawn = SpawnColonist(origin + new IntVec3(-3, 0, -2), "R4配偶", 5);

            phase = Phase.PowerWarmup;
            phaseTick = Now();
        }

        private static void StepPowerWarmup()
        {
            CompPowerTrader cpt = smelter.GetComp<CompPowerTrader>();
            if (cpt != null && !cpt.PowerOn && Now() - phaseTick < 300) return;
            Check("INT_SMELTER_POWERED", cpt != null && cpt.PowerOn, "powerOn=" + (cpt != null && cpt.PowerOn));
            phase = Phase.R35_SwapAndSpouseStart;
            phaseTick = Now();
        }

        private static void StepR35SwapAndSpouseStart()
        {
            // 1. Same-material swap rejection test
            Pawn pA, pB;
            Thing_AsfrLivingStatue sA = CreateStatue(null, "MEASFR_Gold", origin + new IntVec3(0, 0, -1), "R4换件A", out pA);
            Thing_AsfrLivingStatue sB = CreateStatue(null, "MEASFR_Gold", origin + new IntVec3(1, 0, -1), "R4换件B", out pB);
            AsfrReclamationMaterialSpec spec;
            string reason;
            AsfrReclamationRules.TryResolveStatueSpec(sA, out spec, out reason);
            AsfrReclamationOrder orderA;
            bool builtA = AsfrReclamationUi.TryCreateOrder(crafter, sA, spec, out orderA, out reason);
            Building dummySt;
            string swapReason = null;
            bool swapAccepted = builtA && AsfrReclamationUi.TryAcceptOrder(orderA, crafter, sB, out dummySt, out swapReason);
            Check("R35_SAME_MATERIAL_SWAP_REJECTED", builtA && !swapAccepted, "swapAccepted=" + swapAccepted + " reason=" + swapReason);
            sA.Destroy(DestroyMode.Vanish); sB.Destroy(DestroyMode.Vanish);
            if (!pA.Destroyed) pA.Destroy(DestroyMode.Vanish);
            if (!pB.Destroyed) pB.Destroy(DestroyMode.Vanish);

            // 2. 36-2D tabletop + 35 Spouse death memory (exact ThoughtDefOf.MySpouseDied + otherPawn + age)
            spouseVictim = SpawnColonist(origin + new IntVec3(2, 0, -1), "R4人形35原件", 5);
            if (spouseVictim.apparel != null) spouseVictim.apparel.DestroyAll();
            if (spouseVictim.equipment != null) spouseVictim.equipment.DestroyAllEquipment();
            if (spouseVictim.inventory != null) spouseVictim.inventory.DestroyAll();
            spousePawn.relations.AddDirectRelation(PawnRelationDefOf.Spouse, spouseVictim);
            AsfrApi.Apply(spouseVictim, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
            GameComponent_AsfrMigration.TryMaterializePawn(spouseVictim, out spouseStatue, map, origin + new IntVec3(2, 0, -1));
            spouseStatue.SetForbidden(false, false);

            goldBeforeSpouse = CountDef(ThingDefOf.Gold);
            spouseStartTick = Now();
            AsfrReclamationOrder orderSpouse;
            bool accepted = TryDispatchReclaim(crafter, spouseStatue, out orderSpouse, out reason);
            bool onTable = orderSpouse != null && GenAdj.CellsOccupiedBy(smelter).Contains(orderSpouse.workCell);
            Check("R362D_INT_SMELTER_TABLETOP_SELECTED", accepted && onTable,
                "workCell=" + (orderSpouse != null ? orderSpouse.workCell.ToString() : "null") + " reason=" + (reason ?? "ok"));
            phase = Phase.R35_WaitSpouseReclaim;
            phaseTick = Now();
        }

        private static void StepR35WaitSpouseReclaim()
        {
            if (Now() - phaseTick > 3000)
            {
                Check("R35_SPOUSE_RECLAIM_COMPLETED", false, "timeout");
                phase = Phase.R35_PostDeathHookStart;
                return;
            }
            if (spouseVictim.Dead && (spouseStatue == null || spouseStatue.Destroyed))
            {
                int goldDelta = CountDef(ThingDefOf.Gold) - goldBeforeSpouse;
                bool noEmptyShell = !map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>().Any(s => !s.HasInnerPawn);
                ThoughtDef expectedSpouseThought = PawnRelationDefOf.Spouse.GetGenderSpecificDiedThought(spouseVictim);
                List<Thought_Memory> mems = spousePawn.needs?.mood?.thoughts?.memories?.Memories ?? new List<Thought_Memory>();
                Thought_Memory spouseDeathMem = mems.FirstOrDefault(m =>
                    m != null && m.def == expectedSpouseThought
                    && m.otherPawn != null && m.otherPawn.thingIDNumber == spouseVictim.thingIDNumber);
                string memSummary = string.Join(",", mems.Select(m => m.def.defName + "(other=" + (m.otherPawn != null ? m.otherPawn.thingIDNumber : -1) + ",age=" + m.age + ")").ToArray());
                Check("R35_SPOUSE_GOLD_YIELD_30_AND_NO_EMPTY_SHELL", goldDelta == 30 && noEmptyShell,
                    "goldDelta=" + goldDelta + " noEmptyShell=" + noEmptyShell);
                Check("R35_SPOUSE_EXACT_VANILLA_DEATH_THOUGHT",
                    spouseDeathMem != null && spouseDeathMem.age <= 120,
                    "matched=" + (spouseDeathMem != null ? spouseDeathMem.def.defName + " age=" + spouseDeathMem.age : "null") + " all=[" + memSummary + "]");
                phase = Phase.R35_PostDeathHookStart;
                phaseTick = Now();
            }
        }

        private static void StepR35PostDeathHookStart()
        {
            bpMarbleBefore = CountDef(DefDatabase<ThingDef>.GetNamed("BlocksMarble"));
            bpStatue = CreateStatue("Megasloth", "MEASFR_Marble", origin + new IntVec3(2, 0, -1), null, out bpVictim);
            bpHookHit = false;
            // Inject PostDeathPreOutputHook to halt right after real Pawn.Kill and BEFORE material payout
            SetPostDeathPreOutputHook(delegate(AsfrReclamationRecord rec)
            {
                bpHookHit = true;
                throw new InvalidOperationException("R4_INJECTED_POST_DEATH_PRE_OUTPUT_BREAKPOINT");
            });

            AsfrReclamationOrder order;
            string reason;
            bool accepted = TryDispatchReclaim(crafter, bpStatue, out order, out reason);
            bpOrderId = order != null ? order.orderId : string.Empty;
            Check("R35_POSTDEATH_BP_ORDER_ACCEPTED", accepted && !string.IsNullOrEmpty(bpOrderId),
                "orderId=" + bpOrderId + " workCell=" + (order != null ? order.workCell.ToString() : "null"));
            phase = Phase.R35_WaitPostDeathHook;
            phaseTick = Now();
        }

        private static void StepR35WaitPostDeathHook()
        {
            if (Now() - phaseTick > 3000)
            {
                SetPostDeathPreOutputHook(null);
                Check("R35_POSTDEATH_BP_REACHED", false, "timeout");
                phase = Phase.R37_SetupRoom;
                return;
            }
            if (bpHookHit && bpVictim.Dead)
            {
                AsfrReclamationRecord rec = GameComponent_AsfrReclamation.Current?.FindByOrderId(bpOrderId);
                int marbleDelta = CountDef(DefDatabase<ThingDef>.GetNamed("BlocksMarble")) - bpMarbleBefore;
                bool ok = rec != null && rec.phase == AsfrReclamationPhase.DeathCommitted && rec.outputDeliveredCount == 0 && marbleDelta == 0;
                Check("R35_POSTDEATH_PREOUTPUT_STATE_FROZEN", ok,
                    "phase=" + (rec != null ? rec.phase.ToString() : "null") + " delivered=" + (rec != null ? rec.outputDeliveredCount : -1) + " mapDelta=" + marbleDelta);
                // Keep hook active until we save Cold1 so tick won't flush payout before save!
                phase = Phase.R37_SetupRoom;
                phaseTick = Now();
            }
        }

        // ==================== 37-A / 37-B / 37-C ROOM ====================

        private static void StepR37SetupRoom()
        {
            roomCenter = origin + new IntVec3(0, 0, 12);
            ClearArea(roomCenter, 6, 6, false);

            TerrainDef marbleTile = DefDatabase<TerrainDef>.GetNamed("TileMarble");
            ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            for (int dx = -4; dx <= 4; dx++)
            {
                for (int dz = -4; dz <= 4; dz++)
                {
                    IntVec3 c = roomCenter + new IntVec3(dx, 0, dz);
                    map.terrainGrid.SetTerrain(c, marbleTile);
                    map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                    if (Math.Abs(dx) == 4 || Math.Abs(dz) == 4)
                    {
                        ThingDef def = (dx == 0 && dz == -4) ? ThingDefOf.Door : ThingDefOf.Wall;
                        Building b = GenSpawn.Spawn(ThingMaker.MakeThing(def, marbleBlocks), c, map) as Building;
                        b.SetFaction(Faction.OfPlayer);
                    }
                }
            }

            // Mount Gold Human living statue on Marble Display Stand at roomCenter
            stand = (Building_AsfrDisplayStand)GenSpawn.Spawn(
                ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand"), marbleBlocks),
                roomCenter, map);
            stand.SetFaction(Faction.OfPlayer);

            Pawn exhibitVictim;
            standStatue = CreateStatue(null, "MEASFR_Gold", roomCenter, "R4展台人形", out exhibitVictim);
            stand.BindDisplayedStatue(standStatue, "R4Setup");

            // 37-C Integrated Beauty Check (same room, zero double-counting)
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
            Room room = roomCenter.GetRoom(map);
            float cellB = BeautyUtility.CellBeauty(roomCenter, map);
            float roomB = room != null ? room.GetStat(RoomStatDefOf.Beauty) : float.NaN;
            Check("R37C_INTEGRATED_STAND_BEAUTY_NO_DOUBLECOUNT",
                Mathf.Abs(cellB - 229f) < 0.01f && roomB > 6.0f && roomB < 6.5f,
                string.Format(CultureInfo.InvariantCulture, "cellBeauty={0:F2} roomBeauty={1:F2}", cellB, roomB));

            // 37-A Ineligible Spectators: Blind + Anesthetized + Real Sleeper in Bed
            blindPawn = SpawnColonist(roomCenter + new IntVec3(-2, 0, -2), "R4失明者", 5);
            BlindPawn(blindPawn);
            Check("R37A_BLIND_ADMIRER_BLOCKED",
                !AsfrAdmireRules.IsEligibleAdmirer(blindPawn)
                && JobDriver_AdmireSealedPawn.TryCreateJobForStatue(blindPawn, standStatue) == null,
                "sightCapable=" + blindPawn.health.capacities.CapableOf(PawnCapacityDefOf.Sight));

            anesthPawn = SpawnColonist(roomCenter + new IntVec3(-3, 0, -2), "R4麻醉者", 5);
            anesthPawn.health.AddHediff(HediffDefOf.Anesthetic);
            anesthPawn.health.capacities.Notify_CapacityLevelsDirty();
            Check("R37A_ANESTHETIZED_ADMIRER_BLOCKED",
                !AsfrAdmireRules.IsEligibleAdmirer(anesthPawn)
                && JobDriver_AdmireSealedPawn.TryCreateJobForStatue(anesthPawn, standStatue) == null,
                "downed=" + anesthPawn.Downed + " canBeAwake=" + anesthPawn.health.capacities.CanBeAwake);

            // Real Bed + Sleeper inside room
            Building_Bed bed = (Building_Bed)GenSpawn.Spawn(
                ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog),
                roomCenter + new IntVec3(3, 0, 2), map);
            bed.SetFaction(Faction.OfPlayer);
            sleepPawn = SpawnColonist(roomCenter + new IntVec3(2, 0, 2), "R4睡眠者", 5);
            if (sleepPawn.needs?.rest != null) sleepPawn.needs.rest.CurLevel = 0.05f;
            sleepPawn.jobs.StartJob(JobMaker.MakeJob(JobDefOf.LayDown, bed), JobCondition.InterruptForced);

            phase = Phase.R37_WaitSleeperAsleep;
            phaseTick = Now();
        }

        private static void StepR37WaitSleeperAsleep()
        {
            if (RestUtility.Awake(sleepPawn) && Now() - phaseTick < 400) return;
            bool actuallyAsleep = !RestUtility.Awake(sleepPawn);
            bool blocked = !AsfrAdmireRules.IsEligibleAdmirer(sleepPawn)
                && JobDriver_AdmireSealedPawn.TryCreateJobForStatue(sleepPawn, standStatue) == null;
            Check("R37A_REAL_SLEEPER_ADMIRER_BLOCKED", actuallyAsleep && blocked,
                "asleep=" + actuallyAsleep + " canBeAwake=" + sleepPawn.health.capacities.CanBeAwake + " blocked=" + blocked);
            // Clean up sleeper/blind/anesth so they don't interfere with dwell observer
            sleepPawn.Destroy(DestroyMode.Vanish);
            blindPawn.Destroy(DestroyMode.Vanish);
            anesthPawn.Destroy(DestroyMode.Vanish);

            phase = Phase.R37_NormalAdmireStart;
            phaseTick = Now();
        }

        private static void StepR37NormalAdmireStart()
        {
            normalAdmirer = SpawnColonist(roomCenter + new IntVec3(0, 0, -2), "R4观者正常", 5);
            normalAdmirer.needs.joy.CurLevel = 0.25f;
            normalJoyBefore = normalAdmirer.needs.joy.CurLevel;
            normalAdmireCountBefore = CountHistoryKey(standStatue, "MEASFR_StatueEvt_Admired");
            Job job = JobDriver_AdmireSealedPawn.TryCreateJobForStatue(normalAdmirer, standStatue);
            Check("R37A_NORMAL_ADMIRE_JOB_CREATED", job != null, "job=" + (job != null ? job.def.defName : "null"));
            if (job == null) { phase = Phase.R37_InterruptAdmireStart; return; }
            normalAdmirer.jobs.StartJob(job, JobCondition.InterruptForced);
            phase = Phase.R37_NormalAdmireWait;
            phaseTick = Now();
        }

        private static void StepR37NormalAdmireWait()
        {
            if (Now() - phaseTick > 900)
            {
                Check("R37A_NORMAL_ADMIRE_COMPLETED", false, "timeout");
                phase = Phase.R37_InterruptAdmireStart;
                return;
            }
            if (!(normalAdmirer.jobs?.curDriver is JobDriver_AdmireSealedPawn))
            {
                int admireAfter = CountHistoryKey(standStatue, "MEASFR_StatueEvt_Admired");
                float joyAfter = normalAdmirer.needs.joy.CurLevel;
                int pendingTotal = standStatue.PendingExperience != null ? standStatue.PendingExperience.TotalCount : -1;
                Check("R37A_NORMAL_ADMIRE_JOY_AND_SINGLE_RECORD_AND_SILENT",
                    joyAfter > normalJoyBefore + 0.005f
                    && (admireAfter - normalAdmireCountBefore) == 1
                    && pendingTotal == 0,
                    string.Format(CultureInfo.InvariantCulture, "joy={0:F4}->{1:F4} admireDelta={2} pendingTotal={3}",
                        normalJoyBefore, joyAfter, admireAfter - normalAdmireCountBefore, pendingTotal));
                normalAdmirer.Destroy(DestroyMode.Vanish);
                phase = Phase.R37_InterruptAdmireStart;
                phaseTick = Now();
            }
        }

        private static void StepR37InterruptAdmireStart()
        {
            interruptAdmirer = SpawnColonist(roomCenter + new IntVec3(0, 0, -2), "R4观者中断", 5);
            interruptAdmirer.needs.joy.CurLevel = 0.25f;
            interruptAdmireCountBefore = CountHistoryKey(standStatue, "MEASFR_StatueEvt_Admired");
            interruptBlinded = false;
            Job job = JobDriver_AdmireSealedPawn.TryCreateJobForStatue(interruptAdmirer, standStatue);
            if (job == null) { Check("R37A_MIDWATCH_INTERRUPT_STARTED", false, "null job"); phase = Phase.R37_DwellWaitFirst; return; }
            interruptAdmirer.jobs.StartJob(job, JobCondition.InterruptForced);
            phase = Phase.R37_InterruptAdmireWait;
            phaseTick = Now();
        }

        private static void StepR37InterruptAdmireWait()
        {
            if (!interruptBlinded && interruptAdmirer.needs.joy.CurLevel > 0.26f)
            {
                BlindPawn(interruptAdmirer);
                interruptJoyAtBlind = interruptAdmirer.needs.joy.CurLevel;
                interruptBlinded = true;
                phaseTick = Now();
            }
            if (Now() - phaseTick > 600)
            {
                Check("R37A_MIDWATCH_BLIND_ABORT_NO_RECORD", false, "timeout blinded=" + interruptBlinded);
                interruptAdmirer.Destroy(DestroyMode.Vanish);
                StartDwellObserver();
                return;
            }
            if (interruptBlinded
                && !(interruptAdmirer.jobs?.curDriver is JobDriver_AdmireSealedPawn))
            {
                int admireDelta = CountHistoryKey(standStatue, "MEASFR_StatueEvt_Admired") - interruptAdmireCountBefore;
                float joyNow = interruptAdmirer.needs.joy.CurLevel;
                Check("R37A_MIDWATCH_BLIND_ABORT_NO_RECORD",
                    admireDelta == 0 && joyNow <= interruptJoyAtBlind + 0.01f,
                    string.Format(CultureInfo.InvariantCulture, "admireDelta={0} joyAtBlind={1:F4} joyNow={2:F4}", admireDelta, interruptJoyAtBlind, joyNow));
                interruptAdmirer.Destroy(DestroyMode.Vanish);
                StartDwellObserver();
            }
        }

        private static void StartDwellObserver()
        {
            if (crafter != null && crafter.Spawned && !crafter.Dead) crafter.health.AddHediff(HediffDefOf.Anesthetic);
            if (spousePawn != null && spousePawn.Spawned && !spousePawn.Dead) spousePawn.health.AddHediff(HediffDefOf.Anesthetic);
            dwellObserver = SpawnColonist(roomCenter + new IntVec3(0, 0, -2), "R4驻足者", 5);
            if (dwellObserver.drafter != null) dwellObserver.drafter.Drafted = true;
            dwellObsBefore = CountHistoryKey(standStatue, "MEASFR_StatueEvt_Observed");
            phase = Phase.R37_DwellWaitFirst;
            phaseTick = Now();
        }

        private static void StepR37DwellWaitFirst()
        {
            if (Now() - phaseTick < 260) return;
            int obsNow = CountHistoryKey(standStatue, "MEASFR_StatueEvt_Observed");
            Check("R37B_DWELL_FIRST_OBSERVED_RECORDED", (obsNow - dwellObsBefore) == 1,
                "obsBefore=" + dwellObsBefore + " obsNow=" + obsNow);
            dwellObsBefore = obsNow;
            phase = Phase.R37_DwellWaitDedup;
            phaseTick = Now();
        }

        private static void StepR37DwellWaitDedup()
        {
            if (Now() - phaseTick < 260) return;
            int obsNow = CountHistoryKey(standStatue, "MEASFR_StatueEvt_Observed");
            Check("R37B_DWELL_DEDUP_NO_SECOND_IN_SAME_VISIT", obsNow == dwellObsBefore,
                "obsExpected=" + dwellObsBefore + " obsNow=" + obsNow);
            phase = Phase.R37_MilestonesAndInspect;
            phaseTick = Now();
        }

        private static void StepR37MilestonesAndInspect()
        {
            // 1. Check real live standStatue & stand FULL inspect strings (4 real facts: Materialized, MountedOnStand, Admired, Observed).
            string liveStInspect = standStatue.GetInspectString() ?? string.Empty;
            string liveStandInspect = stand.GetInspectString() ?? string.Empty;
            bool liveFullClean = !liveStInspect.Contains("MEASFR-ST-")
                && !liveStandInspect.Contains("MEASFR-ST-")
                && !liveStInspect.Contains("{0}") && !liveStInspect.Contains("{1}")
                && !liveStandInspect.Contains("{0}") && !liveStandInspect.Contains("{1}")
                && !liveStInspect.Contains("Custody") && !liveStandInspect.Contains("Custody");
            bool liveFourFactsVisible =
                (liveStInspect.Contains("Was sealed into a living statue.") || liveStInspect.Contains("物化封存"))
                && (liveStInspect.Contains("Was placed on a display stand.") || liveStInspect.Contains("曾被安放在展台上"))
                && (liveStInspect.Contains("Someone studied it at length.") || liveStInspect.Contains("曾有人凝神端详"))
                && (liveStInspect.Contains("Someone paused to look.") || liveStInspect.Contains("曾有人驻足观看"))
                && (liveStandInspect.Contains("Was sealed into a living statue.") || liveStandInspect.Contains("物化封存"))
                && (liveStandInspect.Contains("Was placed on a display stand.") || liveStandInspect.Contains("曾被安放在展台上"))
                && (liveStandInspect.Contains("Someone studied it at length.") || liveStandInspect.Contains("曾有人凝神端详"))
                && (liveStandInspect.Contains("Someone paused to look.") || liveStandInspect.Contains("曾有人驻足观看"));
            bool liveUidPreserved = !string.IsNullOrEmpty(standStatue.StatueUid)
                && standStatue.StatueUid.StartsWith("MEASFR-ST-", StringComparison.Ordinal);

            // 2. Direct injection: round-trip FIRST (Materialized + OffMapDepart + OffMapReturn), THEN 30x Observed.
            Pawn mPawn;
            Thing_AsfrLivingStatue mSt = CreateStatue(null, "MEASFR_Marble", roomCenter + new IntVec3(-2, 0, 2), "R4履历测试", out mPawn);
            mSt.RecordObjectiveEvent("MEASFR_StatueEvt_OffMapDepart", "System", "Map#1", "Custody");
            mSt.RecordObjectiveEvent("MEASFR_StatueEvt_OffMapReturn", "System", "Map#1", "Custody");
            for (int i = 0; i < 30; i++) mSt.RecordObjectiveEvent("MEASFR_StatueEvt_Observed", "Visitor" + i, "Room", "");

            bool histCapped = mSt.ObjectiveHistory.Count == Thing_AsfrLivingStatue.MaxHistoryEntries;
            bool milestonePinned = mSt.MilestoneHistory != null
                && mSt.MilestoneHistory.Any(e => e.eventKey == "MEASFR_StatueEvt_Materialized")
                && mSt.MilestoneHistory.Any(e => e.eventKey == "MEASFR_StatueEvt_OffMapDepart")
                && mSt.MilestoneHistory.Any(e => e.eventKey == "MEASFR_StatueEvt_OffMapReturn");
            int histBeforeInspect = mSt.ObjectiveHistory.Count;
            int mileBeforeInspect = mSt.MilestoneHistory.Count;
            int pendBeforeInspect = mSt.PendingExperience != null ? mSt.PendingExperience.TotalCount : 0;
            string uidBeforeInspect = mSt.StatueUid;
            string stInspect = mSt.GetInspectString() ?? string.Empty;
            string stInspect2 = mSt.GetInspectString() ?? string.Empty;
            bool repeatNoSideEffects = stInspect == stInspect2
                && mSt.ObjectiveHistory.Count == histBeforeInspect
                && mSt.MilestoneHistory.Count == mileBeforeInspect
                && (mSt.PendingExperience != null ? mSt.PendingExperience.TotalCount : 0) == pendBeforeInspect
                && mSt.StatueUid == uidBeforeInspect;

            // Check FULL inspect string (NOT only substring after History:)
            bool noInternalLeak = liveFullClean
                && !stInspect.Contains("Custody") && !stInspect.Contains("Map#")
                && !stInspect.Contains("System") && !stInspect.Contains("MEASFR-ST-")
                && !stInspect.Contains("{0}") && !stInspect.Contains("{1}")
                && (stInspect.Contains("History:") || stInspect.Contains("履历："));
            Check("R37B_MILESTONES_PINNED_AND_INSPECT_CLEAN",
                histCapped && milestonePinned && noInternalLeak && liveFourFactsVisible && liveUidPreserved && repeatNoSideEffects,
                "histCount=" + mSt.ObjectiveHistory.Count + " milestoneCount=" + (mSt.MilestoneHistory?.Count ?? 0)
                + " noLeak=" + noInternalLeak + " live4Facts=" + liveFourFactsVisible
                + " uidKept=" + liveUidPreserved + " repeatStable=" + repeatNoSideEffects);
            Info("R37B_INSPECT_SAMPLE", "statue=[" + stInspect.Replace("\n", " | ") + "] stand=[" + liveStandInspect.Replace("\n", " | ") + "]");
            mSt.Destroy(DestroyMode.Vanish);
            if (!mPawn.Destroyed) mPawn.Destroy(DestroyMode.Vanish);

            // Take noon exhibition screenshot
            LockNoonClear();
            if (Find.CameraDriver != null)
            {
                Find.CameraDriver.JumpToCurrentMapLoc(roomCenter.ToVector3Shifted());
                Find.CameraDriver.SetRootPosAndSize(roomCenter.ToVector3Shifted(), 6.8f);
            }
            shotFrames = 0;
            phase = Phase.R37_ShotWait;
        }

        private static void StepLiveSaveCold1()
        {
            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile);
            File.WriteAllText(markerPath, string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2}|{3}|{4}",
                bpOrderId,
                bpVictim.thingIDNumber,
                bpMarbleBefore,
                standStatue.StatueUid,
                CountHistoryKey(standStatue, "MEASFR_StatueEvt_Observed")));
            GameDataSaveLoader.SaveGame(SaveCold1);
            SetPostDeathPreOutputHook(null);
            Check("LIVE_SAVED_COLD1", true, "save=" + SaveCold1);
            phase = Phase.Finish;
        }

        // ==================== COLD1 ====================

        private static void StepCold1VerifyStart()
        {
            map = Find.CurrentMap;
            origin = map.Center;
            roomCenter = origin + new IntVec3(0, 0, 12);
            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile);
            string[] parts = File.ReadAllText(markerPath).Trim().Split('|');
            mBpOrderId = parts[0];
            mBpVictimId = int.Parse(parts[1], CultureInfo.InvariantCulture);
            mBpMarbleBefore = int.Parse(parts[2], CultureInfo.InvariantCulture);
            mStandStatueUid = parts[3];
            mDwellObsAtSave = int.Parse(parts[4], CultureInfo.InvariantCulture);

            standStatue = map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>().FirstOrDefault(s => s.StatueUid == mStandStatueUid);
            dwellObserver = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.Name != null && p.Name.ToStringShort == "R4驻足者");
            Check("COLD1_ACTORS_RESTORED", standStatue != null && dwellObserver != null,
                "statue=" + (standStatue != null) + " obs=" + (dwellObserver != null));
            phase = Phase.Cold1_WaitDedupAndPayout;
            phaseTick = Now();
        }

        private static void StepCold1WaitDedupAndPayout()
        {
            if (Now() - phaseTick < 260) return;
            // 1. 35 PostDeathPreOutput must have resumed & paid out +35 BlocksMarble ONCE
            int marbleDelta = CountDef(DefDatabase<ThingDef>.GetNamed("BlocksMarble")) - mBpMarbleBefore;
            AsfrReclamationRecord rec = GameComponent_AsfrReclamation.Current?.FindByOrderId(mBpOrderId);
            bool noEmptyShell = !map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>().Any(s => !s.HasInnerPawn);
            Check("COLD1_R35_PENDING_PAYOUT_COMPLETED_ONCE",
                marbleDelta == 35 && rec != null && rec.phase == AsfrReclamationPhase.Completed && noEmptyShell,
                "marbleDelta=" + marbleDelta + " phase=" + (rec != null ? rec.phase.ToString() : "null") + " noEmptyShell=" + noEmptyShell);

            // 2. 37-B Dwell dedup must survive real Scribe cold reload
            int obsNow = CountHistoryKey(standStatue, "MEASFR_StatueEvt_Observed");
            Check("COLD1_R37B_DWELL_DEDUP_SURVIVED_SCRIBE", obsNow == mDwellObsAtSave,
                "saved=" + mDwellObsAtSave + " now=" + obsNow);

            // 3. Move dwellObserver OUT of room to clear visit state
            dwellObserver.Position = origin + new IntVec3(-8, 0, 0);
            dwellObserver.Notify_Teleported(true, true);
            phase = Phase.Cold1_LeaveRoomWait;
            phaseTick = Now();
        }

        private static void StepCold1LeaveRoomWait()
        {
            if (Now() - phaseTick < 180) return;
            // Bring dwellObserver BACK into room
            dwellObserver.Position = roomCenter + new IntVec3(0, 0, -2);
            dwellObserver.Notify_Teleported(true, true);
            if (dwellObserver.drafter != null) dwellObserver.drafter.Drafted = true;
            phase = Phase.Cold1_ReturnRoomWait;
            phaseTick = Now();
        }

        private static void StepCold1ReturnRoomWait()
        {
            if (Now() - phaseTick < 320) return;
            int obsNow = CountHistoryKey(standStatue, "MEASFR_StatueEvt_Observed");
            Check("COLD1_R37B_LEAVE_AND_RETURN_RECORDS_SECOND", obsNow == mDwellObsAtSave + 1,
                "expected=" + (mDwellObsAtSave + 1) + " actual=" + obsNow);
            phase = Phase.Cold1_SaveCold2;
        }

        private static void StepCold1SaveCold2()
        {
            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile);
            int marbleAfterCold1 = CountDef(DefDatabase<ThingDef>.GetNamed("BlocksMarble"));
            File.WriteAllText(markerPath, string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}", mBpOrderId, marbleAfterCold1));
            GameDataSaveLoader.SaveGame(SaveCold2);
            Check("COLD1_SAVED_COLD2", true, "save=" + SaveCold2 + " marbleNow=" + marbleAfterCold1);
            phase = Phase.Finish;
        }

        // ==================== COLD2 ====================

        private static void StepCold2VerifyZeroDup()
        {
            map = Find.CurrentMap;
            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile);
            string[] parts = File.ReadAllText(markerPath).Trim().Split('|');
            string ordId = parts[0];
            int marbleBefore = int.Parse(parts[1], CultureInfo.InvariantCulture);
            int marbleNow = CountDef(DefDatabase<ThingDef>.GetNamed("BlocksMarble"));
            AsfrReclamationRecord rec = GameComponent_AsfrReclamation.Current?.FindByOrderId(ordId);
            bool noEmptyShell = !map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>().Any(s => !s.HasInnerPawn);
            Check("COLD2_R35_ZERO_DUPLICATE_PAYOUT",
                marbleNow == marbleBefore && rec != null && rec.phase == AsfrReclamationPhase.Completed && noEmptyShell,
                "marbleBefore=" + marbleBefore + " marbleNow=" + marbleNow + " phase=" + (rec != null ? rec.phase.ToString() : "null"));
            phase = Phase.Finish;
        }

        private static void StepFinish()
        {
            if (finished) return;
            finished = true;
            phase = Phase.Done;
            SetPostDeathPreOutputHook(null);
            Log.Message(Prefix + "SUMMARY mode=" + modeTag + " pass=" + pass + " fail=" + fail);
            if (fail == 0 && pass > 0) Log.Message(Prefix + "RESULT=PASS");
            else Log.Error(Prefix + "RESULT=FAIL");
            Application.Quit();
        }
    }
}
