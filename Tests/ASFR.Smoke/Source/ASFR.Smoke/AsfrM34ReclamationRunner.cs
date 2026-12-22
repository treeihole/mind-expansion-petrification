using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 Work Order 35 Full Real-Machine QA Suite (Items 02..08):
    ///   -me-asfr-m34-main          : Real UI/Dialog/Job/1600-tick Gold & Marble, Vanilla Death vs Reclamation,
    ///                                Item 03 negatives, Item 05 gear/pending/implant, Item 08 regression guards,
    ///                                plus in-progress Steel job saved for cold reload.
    ///   -me-asfr-m34-reload        : Cold reload verification of dead pawn/kin memories (Item 06) + in-progress Steel job (Item 04).
    ///   -me-asfr-m34-faults        : Item 07 all 4 fault-injection breakpoints (PreDeath, PostDeathPreOutput,
    ///                                PostOutputPlacementAttempt on existing stack merge, PostOutputPreConfirm) + save.
    ///   -me-asfr-m34-faults-reload : Cold reload recovery of post-death breakpoints + zero-duplication verification.
    /// </summary>
    internal static class AsfrM34ReclamationRunner
    {
        private const string Prefix = "[ASFR-M34] ";
        public const string SaveMain = "ME_M34_Main";
        public const string SaveFaults = "ME_M34_Faults";
        private const string MarkerMain = "ME_M34_Main.marker";
        private const string MarkerFaults = "ME_M34_Faults.marker";

        private static bool started;
        private static bool finished;
        private static int pass;
        private static int fail;
        private static int phaseTick;
        private static string shotsDir;

        // Main live state
        private enum MainPhase
        {
            Setup,
            WaitPower,
            GoldOpenDialog,
            GoldShotWait,
            GoldConfirmAndWaitJob,
            GoldVerifyAndStartMarble,
            MarbleWaitJob,
            MarbleVerifyAndRunNegatives,
            StartInProgressSteel,
            WaitSteelProgressAndSave,
            Done
        }

        private static MainPhase mainPhase;
        private static Map map;
        private static Pawn worker;
        private static Pawn otherColonist;
        private static Building smelter;
        private static Building stonecutter;
        private static Building generator;

        // Control vs Reclamation death comparison
        private static Pawn ctrlVictim, ctrlSpouse, ctrlUnrelated;
        private static Pawn goldVictim, goldSpouse, goldUnrelated;
        private static Thing_AsfrLivingStatue goldStatue;
        private static int goldBeforeCount;
        private static Dialog_MessageBox activeDialog;
        private static int shotWaitFrames;
        private static string goldOrderId;
        private static int ctrlSpouseFamilyCount;

        // Marble
        private static Pawn marbleVictim;
        private static Thing_AsfrLivingStatue marbleStatue;
        private static int marbleBeforeCount;

        // In-progress Steel for reload
        private static Pawn steelVictim;
        private static Thing_AsfrLivingStatue steelStatue;
        private static int steelBeforeCount;
        private static string steelOrderId;

        // Reload state
        private static bool reloadLoaded;
        private static int reloadPhase;
        private static int reloadStartTick;
        private static int rGoldVictimId, rGoldSpouseId, rSteelVictimId, rSteelBefore, rSteelExpectedDelta, rWorkerId, rSteelStatueId;
        private static string rSteelOrderId;

        // Faults state
        private static int faultsPhase;
        private static int faultsStartTick;
        private static Pawn fPreVictim, fPostDeathVictim, fMergeVictim, fPreConfirmVictim;
        private static Thing_AsfrLivingStatue fPreStatue, fPostDeathStatue, fMergeStatue, fPreConfirmStatue;
        private static int fGoldBeforeAll, fMergeTargetId, fMergeTargetBefore;
        private static int fExpectedPostDeathDelta, fExpectedMergeDelta, fExpectedPreConfirmDelta;
        private static string fPreOrderId, fPostDeathOrderId, fMergeOrderId, fPreConfirmOrderId;

        // Faults reload state
        private static bool faultsReloadLoaded;
        private static int faultsReloadStartTick;
        private static int faultsReloadPhase;
        private static int frGoldBeforeAll, frExpectedTotalDelta, frMergeTargetId;
        private static int frPostDeathVictimId, frMergeVictimId, frPreConfirmVictimId;
        private static string frPostDeathOrderId, frMergeOrderId, frPreConfirmOrderId;

        public static bool CanAutoLoad(string saveName)
        {
            string p = Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", saveName + ".rws");
            return File.Exists(p);
        }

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

        private static int Now() => Find.TickManager != null ? Find.TickManager.TicksGame : 0;

        private static void InitShotsDir()
        {
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "M34Shots");
            Directory.CreateDirectory(shotsDir);
        }

        private static int CountStuffOnMap(Map m, string defName)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (m == null || def == null || m.listerThings == null) return 0;
            return m.listerThings.ThingsOfDef(def).Where(t => t != null && t.Spawned && !t.Destroyed).Sum(t => t.stackCount);
        }

        private static void StripDeathThoughtNullifiers(Pawn p)
        {
            if (p == null || p.story == null || p.story.traits == null) return;
            var rem = p.story.traits.allTraits
                .Where(t => t != null && t.def != null && (t.def.defName == "Psychopath" || t.def.defName == "Bloodlust"))
                .ToList();
            foreach (Trait t in rem) p.story.traits.RemoveTrait(t);
        }

        private static Pawn SpawnAdultColonist(Map m, IntVec3 cell, Gender gender, int craftingLevel = 10, string nick = null, bool requireCrafting = false)
        {
            Pawn p = null;
            for (int tries = 0; tries < 40; tries++)
            {
                Pawn cand = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    m.Tile, fixedBiologicalAge: 28f, fixedGender: gender));
                if (!requireCrafting
                    || (!cand.WorkTagIsDisabled(WorkTags.Crafting)
                        && !cand.WorkTagIsDisabled(WorkTags.Hauling)
                        && cand.skills != null
                        && cand.skills.GetSkill(SkillDefOf.Crafting) != null
                        && !cand.skills.GetSkill(SkillDefOf.Crafting).TotallyDisabled))
                {
                    p = cand;
                    break;
                }
                cand.Destroy(DestroyMode.Vanish);
            }
            if (p == null)
            {
                p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    m.Tile, fixedBiologicalAge: 28f, fixedGender: gender));
            }
            StripDeathThoughtNullifiers(p);
            if (!string.IsNullOrEmpty(nick))
            {
                p.Name = new NameTriple(nick, nick, nick);
            }
            if (p.skills != null)
            {
                SkillRecord rec = p.skills.GetSkill(SkillDefOf.Crafting);
                if (rec != null)
                {
                    rec.Level = craftingLevel;
                    rec.xpSinceLastLevel = 0f;
                }
            }
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                p.workSettings.SetPriority(WorkTypeDefOf.Crafting, 1);
                p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
            }
            GenSpawn.Spawn(p, cell, m);
            return p;
        }

        private static Thing_AsfrLivingStatue MaterializeCleanStatue(Pawn p, string matDefName, IntVec3 cell)
        {
            // Strip any locked/quest apparel so fresh materialization yields a clean gear-empty statue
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

        private static void ClearArea(Map m, IntVec3 center, int radius)
        {
            for (int dz = -radius; dz <= radius; dz++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m)) continue;
                    foreach (Thing t in c.GetThingList(m).ToList())
                    {
                        if (t is Pawn) continue;
                        if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                    }
                    if (!c.GetTerrain(m).affordances.Contains(TerrainAffordanceDefOf.Heavy))
                    {
                        m.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                    }
                }
            }
        }

        private static void BuildWorkshop(Map m, IntVec3 origin, out Building outSmelter, out Building outStonecutter, out Building outGen)
        {
            ClearArea(m, origin, 10);
            ThingDef genDef = DefDatabase<ThingDef>.GetNamed("WoodFiredGenerator");
            ThingDef smelterDef = DefDatabase<ThingDef>.GetNamed("ElectricSmelter");
            ThingDef cutterDef = DefDatabase<ThingDef>.GetNamed("TableStonecutter");

            ThingDef conduitDef = DefDatabase<ThingDef>.GetNamed("PowerConduit");
            for (int x = -5; x <= 1; x++)
            {
                IntVec3 cc = origin + new IntVec3(x, 0, 0);
                Thing cond = ThingMaker.MakeThing(conduitDef);
                cond.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(cond, cc, m);
            }

            Thing genThing = ThingMaker.MakeThing(genDef);
            genThing.SetFaction(Faction.OfPlayer);
            outGen = GenSpawn.Spawn(genThing, origin + new IntVec3(-4, 0, 0), m, Rot4.North) as Building;
            CompRefuelable refuel = outGen.TryGetComp<CompRefuelable>();
            if (refuel != null) refuel.Refuel(refuel.Props.fuelCapacity);
            CompPowerPlant pp = outGen.TryGetComp<CompPowerPlant>();
            if (pp != null)
            {
                pp.PowerOn = true;
                pp.UpdateDesiredPowerOutput();
            }

            Thing smelterThing = ThingMaker.MakeThing(smelterDef);
            smelterThing.SetFaction(Faction.OfPlayer);
            outSmelter = GenSpawn.Spawn(smelterThing, origin + new IntVec3(0, 0, 0), m, Rot4.South) as Building;
            CompPowerTrader pt = outSmelter.TryGetComp<CompPowerTrader>();

            Thing cutterThing = ThingMaker.MakeThing(cutterDef, ThingDefOf.WoodLog);
            cutterThing.SetFaction(Faction.OfPlayer);
            outStonecutter = GenSpawn.Spawn(cutterThing, origin + new IntVec3(0, 0, 4), m, Rot4.South) as Building;

            m.powerNetManager.UpdatePowerNetsAndConnections_First();
            if (pt != null && pt.PowerNet == null && pp != null)
            {
                pt.ConnectToTransmitter(pp);
                m.powerNetManager.UpdatePowerNetsAndConnections_First();
            }
            if (pp != null)
            {
                pp.PowerOn = true;
                pp.UpdateDesiredPowerOutput();
            }
            if (pt != null && pt.PowerNet != null)
            {
                pt.PowerOn = true;
                pt.PowerNet.PowerNetTick();
            }
        }

        private static void SetHook(string propName, object value)
        {
            Type t = typeof(GameComponent_AsfrReclamation).Assembly.GetType("MindExpansion.ASFR.AsfrReclamationTestHooks");
            PropertyInfo pi = t.GetProperty(propName, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            pi.SetValue(null, value);
        }

        private static void ResetHooks()
        {
            Type t = typeof(GameComponent_AsfrReclamation).Assembly.GetType("MindExpansion.ASFR.AsfrReclamationTestHooks");
            MethodInfo mi = t.GetMethod("ResetHooks", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (mi != null) mi.Invoke(null, null);
        }

        // ==================== STAGE M1: LIVE MAIN ====================

        public static void BeginMain()
        {
            started = true;
            finished = false;
            pass = 0;
            fail = 0;
            phaseTick = Now();
            mainPhase = MainPhase.Setup;
            InitShotsDir();
            ResetHooks();
            Log.Message(Prefix + "START mode=M34-Main shotsDir=" + shotsDir);
        }

        public static void Update()
        {
            if (!started || finished) return;
            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = mainPhase == MainPhase.GoldShotWait
                    ? TimeSpeed.Paused
                    : TimeSpeed.Ultrafast;
            }
            if (mainPhase == MainPhase.GoldShotWait)
            {
                shotWaitFrames++;
                if (shotWaitFrames >= 8)
                {
                    mainPhase = MainPhase.GoldConfirmAndWaitJob;
                    try
                    {
                        StepMainGoldConfirm();
                    }
                    catch (Exception ex)
                    {
                        fail++;
                        Log.Error(Prefix + "CHECK FAIL MAIN_CONFIRM_EXCEPTION | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                        FinishMain();
                    }
                }
            }
        }

        public static void TickMain()
        {
            if (!started || finished) return;
            try
            {
                switch (mainPhase)
                {
                    case MainPhase.Setup:
                        if (Now() - phaseTick < 15) return;
                        StepMainSetup();
                        break;
                    case MainPhase.WaitPower:
                        if (Now() - phaseTick < 10) return;
                        StepMainWaitPower();
                        break;
                    case MainPhase.GoldOpenDialog:
                        StepMainGoldOpenDialog();
                        break;
                    case MainPhase.GoldShotWait:
                    case MainPhase.GoldConfirmAndWaitJob:
                        break;
                    case MainPhase.GoldVerifyAndStartMarble:
                        StepMainWaitGoldDone();
                        break;
                    case MainPhase.MarbleWaitJob:
                        StepMainWaitMarbleDone();
                        break;
                    case MainPhase.MarbleVerifyAndRunNegatives:
                        StepMainRunNegativesAndGuards();
                        break;
                    case MainPhase.StartInProgressSteel:
                        StepMainStartInProgressSteel();
                        break;
                    case MainPhase.WaitSteelProgressAndSave:
                        StepMainWaitSteelAndSave();
                        break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL MAIN_EXCEPTION phase=" + mainPhase + " | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                FinishMain();
            }
        }

        private static void StepMainSetup()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("M1_MAP_READY", map != null);
            if (map == null) { FinishMain(); return; }

            // Freeze other starter colonists far away so they don't haul our test items
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                p.health.AddHediff(HediffDefOf.Anesthetic);
            }

            IntVec3 origin = map.Center;
            BuildWorkshop(map, origin, out smelter, out stonecutter, out generator);

            worker = SpawnAdultColonist(map, origin + new IntVec3(-2, 0, -2), Gender.Male, craftingLevel: 10, nick: "工匠甲", requireCrafting: true);
            otherColonist = SpawnAdultColonist(map, origin + new IntVec3(-6, 0, -6), Gender.Male, craftingLevel: 5, nick: "旁人乙");

            // Control Group (Vanilla Death)
            ctrlVictim = SpawnAdultColonist(map, origin + new IntVec3(-8, 0, 5), Gender.Female, craftingLevel: 3, nick: "对照林");
            ctrlSpouse = SpawnAdultColonist(map, origin + new IntVec3(-7, 0, 5), Gender.Male, craftingLevel: 3, nick: "对照夫");
            ctrlUnrelated = SpawnAdultColonist(map, origin + new IntVec3(-6, 0, 5), Gender.Male, craftingLevel: 3, nick: "对照无");
            ctrlSpouse.relations.ClearAllRelations();
            ctrlUnrelated.relations.ClearAllRelations();
            ctrlSpouse.relations.AddDirectRelation(PawnRelationDefOf.Spouse, ctrlVictim);

            // Gold Reclamation Group (matching relations)
            goldVictim = SpawnAdultColonist(map, origin + new IntVec3(3, 0, -2), Gender.Female, craftingLevel: 3, nick: "林岚");
            goldSpouse = SpawnAdultColonist(map, origin + new IntVec3(-7, 0, -5), Gender.Male, craftingLevel: 3, nick: "林夫");
            goldUnrelated = SpawnAdultColonist(map, origin + new IntVec3(-6, 0, -5), Gender.Male, craftingLevel: 3, nick: "林无");
            goldSpouse.relations.ClearAllRelations();
            goldUnrelated.relations.ClearAllRelations();
            goldSpouse.relations.AddDirectRelation(PawnRelationDefOf.Spouse, goldVictim);

            // Prevent spouses/unrelated from hauling
            foreach (Pawn idle in new[] { ctrlSpouse, ctrlUnrelated, goldSpouse, goldUnrelated })
            {
                if (idle.workSettings != null) idle.workSettings.DisableAll();
            }

            // Pre-place an existing Gold stack of 17 near smelter to prove merge & non-volume stackCount!
            Thing existingGold = ThingMaker.MakeThing(ThingDefOf.Gold);
            existingGold.stackCount = 17;
            GenSpawn.Spawn(existingGold, origin + new IntVec3(2, 0, 0), map);

            goldStatue = MaterializeCleanStatue(goldVictim, "MEASFR_Gold", origin + new IntVec3(3, 0, -2));
            Check("M1_GOLD_STATUE_READY", goldStatue != null && goldStatue.Spawned && goldStatue.InnerPawn == goldVictim);

            // Run Vanilla Death Control right now with same DamageInfo style (ExecutionCut + instigator=worker)
            int blBefore = Find.BattleLog.Battles.Sum(b => b.Entries.Count);
            DamageInfo ctrlDinfo = new DamageInfo(DamageDefOf.ExecutionCut, 9999f, 999f, -1f, worker);
            ctrlVictim.Kill(ctrlDinfo, null);
            var ctrlSpouseFamily = ctrlSpouse.needs.mood.thoughts.memories.Memories
                .Where(m => m != null && m.def != null && (m.def.defName == "MyWifeDied" || m.def.defName == "MyHusbandDied") && m.otherPawn == ctrlVictim)
                .ToList();
            ctrlSpouseFamilyCount = ctrlSpouseFamily.Count;
            int blAfter = Find.BattleLog.Battles.Sum(b => b.Entries.Count);
            Check("M1_CTRL_VANILLA_DEATH_HAS_FAMILY_THOUGHT", ctrlSpouseFamilyCount >= 1 && blAfter > blBefore,
                "family=" + ctrlSpouseFamilyCount + " bl=" + blBefore + "->" + blAfter);
            if (ctrlVictim.Corpse != null && !ctrlVictim.Corpse.Destroyed) ctrlVictim.Corpse.Destroy(DestroyMode.Vanish);

            phaseTick = Now();
            mainPhase = MainPhase.WaitPower;
        }

        private static void StepMainWaitPower()
        {
            CompPowerTrader pt = smelter.TryGetComp<CompPowerTrader>();
            if (pt != null && !pt.PowerOn && Now() - phaseTick < 300)
            {
                CompPowerPlant pp = generator.TryGetComp<CompPowerPlant>();
                if (pp != null) { pp.PowerOn = true; pp.UpdateDesiredPowerOutput(); }
                map.powerNetManager.UpdatePowerNetsAndConnections_First();
                if (pt.PowerNet != null) { pt.PowerOn = true; pt.PowerNet.PowerNetTick(); }
                return;
            }
            Check("M1_SMELTER_POWERED", pt != null && pt.PowerOn, "powerOn=" + (pt != null && pt.PowerOn));
            mainPhase = MainPhase.GoldOpenDialog;
        }

        private static void StepMainGoldOpenDialog()
        {
            goldBeforeCount = CountStuffOnMap(map, "Gold");
            List<FloatMenuOption> opts = goldStatue.GetFloatMenuOptions(worker).ToList();
            FloatMenuOption smeltOpt = opts.FirstOrDefault(o => o != null && !o.Disabled && o.action != null
                && (o.Label.Contains("熔炼") || o.Label.Contains("Smelt")));
            Check("M1_GOLD_FLOAT_MENU_ENABLED", smeltOpt != null,
                "labels=" + string.Join(";", opts.Where(o => o != null).Select(o => o.Label).ToArray()));
            if (smeltOpt == null) { FinishMain(); return; }

            // Open REAL Dialog_MessageBox via float menu action!
            smeltOpt.action();
            activeDialog = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
            Check("M1_GOLD_CONFIRM_DIALOG_OPENED", activeDialog != null);
            if (activeDialog == null) { FinishMain(); return; }

            string dlgTxt = activeDialog.text.ToString();
            bool hasName = dlgTxt.Contains("林岚");
            bool hasPermDeath = dlgTxt.Contains("永久死亡") || dlgTxt.IndexOf("permanently", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasCount30 = dlgTxt.Contains("30");
            Check("M1_GOLD_DIALOG_TEXT_VALID", hasName && hasPermDeath && hasCount30,
                "name=" + hasName + " permDeath=" + hasPermDeath + " count30=" + hasCount30);

            // Capture screenshot of real confirmation dialog!
            string shot1 = Path.Combine(shotsDir, "M34_01_gold_confirm_dialog.png");
            ScreenCapture.CaptureScreenshot(shot1);
            shotWaitFrames = 0;
            mainPhase = MainPhase.GoldShotWait;
        }

        private static void StepMainGoldConfirm()
        {
            // Click real confirm button
            Action confirm = activeDialog != null ? activeDialog.buttonAAction : null;
            if (activeDialog != null)
            {
                activeDialog.Close(false);
                activeDialog = null;
            }
            if (confirm != null)
            {
                confirm();
            }

            Job cur = worker.CurJob;
            bool tookJob = cur != null && cur.def != null && cur.def.defName == AsfrSolidificationRules.ReclaimStatueJobDefName;
            string diag = "job=" + (cur != null && cur.def != null ? cur.def.defName : "null");
            if (!tookJob)
            {
                AsfrReclamationMaterialSpec dSpec;
                Building dSt;
                IntVec3 dCell;
                int dSkill;
                string dReason;
                bool dValid = AsfrReclamationRules.TryValidateForOrder(worker, goldStatue, out dSpec, out dSt, out dCell, out dSkill, out dReason);
                CompPowerTrader pt = smelter != null ? smelter.TryGetComp<CompPowerTrader>() : null;
                diag += " valid=" + dValid + " reason=" + (dReason ?? "") + " powerOn=" + (pt != null && pt.PowerOn)
                    + " queue=" + (worker.jobs != null && worker.jobs.jobQueue != null ? worker.jobs.jobQueue.Count : -1);
            }
            Check("M1_GOLD_WORKER_TOOK_RECLAIM_JOB", tookJob, diag);
            JobDriver_ReclaimStatue drv = worker.jobs.curDriver as JobDriver_ReclaimStatue;
            goldOrderId = drv != null && drv.Order != null ? drv.Order.orderId : string.Empty;
            Check("M1_GOLD_ORDER_ATTACHED_TO_DRIVER", !string.IsNullOrEmpty(goldOrderId), "orderId=" + goldOrderId);
            phaseTick = Now();
            mainPhase = MainPhase.GoldVerifyAndStartMarble;
        }

        private static void StepMainWaitGoldDone()
        {
            if (Now() - phaseTick > 4000)
            {
                Check("M1_GOLD_JOB_COMPLETED_IN_TIME", false, "timeout curJob=" + (worker.CurJob != null ? worker.CurJob.def.defName : "null"));
                FinishMain();
                return;
            }
            AsfrReclamationRecord rec = GameComponent_AsfrReclamation.Current.FindByOrderId(goldOrderId);
            if (rec == null || rec.phase != AsfrReclamationPhase.Completed) return;

            int goldAfter = CountStuffOnMap(map, "Gold");
            int goldDelta = goldAfter - goldBeforeCount;
            Check("M1_GOLD_STACKCOUNT_EXACT_30_NO_VOLUME_MULT", goldDelta == 30,
                "before=" + goldBeforeCount + " after=" + goldAfter + " delta=" + goldDelta);
            Check("M1_GOLD_STATUE_AND_CORPSE_CONSUMED",
                goldStatue.Destroyed && goldVictim.Dead && (goldVictim.Corpse == null || goldVictim.Corpse.Destroyed)
                && !goldVictim.Spawned && Find.WorldPawns.Contains(goldVictim),
                "dead=" + goldVictim.Dead + " world=" + Find.WorldPawns.Contains(goldVictim));

            // Item 06: Kinship thoughts comparison vs vanilla control
            var gSpouseFamily = goldSpouse.needs.mood.thoughts.memories.Memories
                .Where(m => m != null && m.def != null && (m.def.defName == "MyWifeDied" || m.def.defName == "MyHusbandDied") && m.otherPawn == goldVictim)
                .ToList();
            var gUnrelFamily = goldUnrelated.needs.mood.thoughts.memories.Memories
                .Where(m => m != null && m.def != null && (m.def.defName == "MyWifeDied" || m.def.defName == "MyHusbandDied"))
                .ToList();
            Check("M1_GOLD_SPOUSE_GOT_FAMILY_DEATH_THOUGHT_MATCHING_VANILLA",
                gSpouseFamily.Count >= 1 && ctrlSpouseFamilyCount >= 1 && gUnrelFamily.Count == 0,
                "goldSpouseFamily=" + gSpouseFamily.Count + " ctrl=" + ctrlSpouseFamilyCount + " unrelFamily=" + gUnrelFamily.Count);

            // Item 03: Re-entry of same completed orderId must be no-op!
            int beforeReentry = CountStuffOnMap(map, "Gold");
            GameComponent_AsfrReclamation.Current.ResumeRecord(rec);
            Check("M1_REENTRY_SAME_ORDER_NO_DUP", CountStuffOnMap(map, "Gold") == beforeReentry && rec.phase == AsfrReclamationPhase.Completed);

            // Now start Marble Decompose with Crafting=15 -> expected +40 BlocksMarble!
            worker.skills.GetSkill(SkillDefOf.Crafting).Level = 15;
            marbleVictim = SpawnAdultColonist(map, map.Center + new IntVec3(3, 0, 4), Gender.Female, craftingLevel: 2, nick: "石岚");
            marbleStatue = MaterializeCleanStatue(marbleVictim, "MEASFR_Marble", map.Center + new IntVec3(3, 0, 4));
            marbleBeforeCount = CountStuffOnMap(map, "BlocksMarble");

            List<FloatMenuOption> mOpts = marbleStatue.GetFloatMenuOptions(worker).ToList();
            FloatMenuOption decompOpt = mOpts.FirstOrDefault(o => o != null && !o.Disabled && o.action != null
                && (o.Label.Contains("分解") || o.Label.Contains("Decompose")));
            Check("M1_MARBLE_FLOAT_MENU_ENABLED", decompOpt != null);
            if (decompOpt == null) { FinishMain(); return; }

            decompOpt.action();
            Dialog_MessageBox mDlg = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
            Check("M1_MARBLE_DIALOG_HAS_40", mDlg != null && mDlg.text.ToString().Contains("40") && mDlg.text.ToString().Contains("石岚"));
            if (mDlg != null)
            {
                Action mConfirm = mDlg.buttonAAction;
                mDlg.Close(false);
                mConfirm();
            }
            phaseTick = Now();
            mainPhase = MainPhase.MarbleWaitJob;
        }

        private static void StepMainWaitMarbleDone()
        {
            if (Now() - phaseTick > 4000)
            {
                Check("M1_MARBLE_JOB_COMPLETED_IN_TIME", false);
                FinishMain();
                return;
            }
            if (!marbleStatue.Destroyed) return;
            int marbleAfter = CountStuffOnMap(map, "BlocksMarble");
            int marbleDelta = marbleAfter - marbleBeforeCount;
            Check("M1_MARBLE_STACKCOUNT_EXACT_40", marbleDelta == 40,
                "before=" + marbleBeforeCount + " after=" + marbleAfter + " delta=" + marbleDelta);
            Check("M1_MARBLE_VICTIM_DEAD_NO_CORPSE",
                marbleVictim.Dead && (marbleVictim.Corpse == null || marbleVictim.Corpse.Destroyed) && Find.WorldPawns.Contains(marbleVictim));

            ScreenCapture.CaptureScreenshot(Path.Combine(shotsDir, "M34_02_after_gold_and_marble.png"));
            mainPhase = MainPhase.MarbleVerifyAndRunNegatives;
        }

        private static void StepMainRunNegativesAndGuards()
        {
            IntVec3 origin = map.Center;

            // --- Item 03: Cancel dialog ---
            Pawn pNeg = SpawnAdultColonist(map, origin + new IntVec3(5, 0, -2), Gender.Male, 2, "负测甲");
            Thing_AsfrLivingStatue stNeg = MaterializeCleanStatue(pNeg, "MEASFR_Gold", origin + new IntVec3(5, 0, -2));
            var optNeg = stNeg.GetFloatMenuOptions(worker).FirstOrDefault(o => o != null && !o.Disabled && o.action != null);
            optNeg.action();
            Dialog_MessageBox cancelDlg = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
            if (cancelDlg != null) cancelDlg.Close(false); // cancel without buttonAAction!
            Check("M1_NEG_CANCEL_DIALOG_NO_JOB",
                (worker.CurJob == null || worker.CurJob.def.defName != AsfrSolidificationRules.ReclaimStatueJobDefName)
                && !pNeg.Dead && stNeg.Spawned);

            // --- Item 03: Same-name same-material statue swap rejected ---
            Pawn pSwapA = SpawnAdultColonist(map, origin + new IntVec3(6, 0, -2), Gender.Female, 2, "同名岚");
            Pawn pSwapB = SpawnAdultColonist(map, origin + new IntVec3(7, 0, -2), Gender.Female, 2, "同名岚");
            Thing_AsfrLivingStatue stSwapA = MaterializeCleanStatue(pSwapA, "MEASFR_Gold", origin + new IntVec3(6, 0, -2));
            Thing_AsfrLivingStatue stSwapB = MaterializeCleanStatue(pSwapB, "MEASFR_Gold", origin + new IntVec3(7, 0, -2));
            AsfrReclamationOrder draftA;
            string reasonSwap;
            bool createdA = AsfrReclamationUi.TryCreateOrder(worker, stSwapA, null, out draftA, out reasonSwap);
            Building outSt;
            bool acceptedB = AsfrReclamationUi.TryAcceptOrder(draftA, worker, stSwapB, out outSt, out reasonSwap);
            Check("M1_NEG_SAME_NAME_STATUE_SWAP_REJECTED", createdA && !acceptedB && !pSwapA.Dead && !pSwapB.Dead, "reason=" + reasonSwap);

            // --- Item 03: On Display Stand rejected ---
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand");
            Building_AsfrDisplayStand stand = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, ThingDefOf.WoodLog), origin + new IntVec3(5, 0, 2), map) as Building_AsfrDisplayStand;
            stand.SetFaction(Faction.OfPlayer);
            stNeg.Position = stand.Position;
            stand.BindDisplayedStatue(stNeg, "Test");
            bool standRejected = !AsfrReclamationUi.TryCreateOrder(worker, stNeg, null, out _, out string rStand);
            Check("M1_NEG_ON_STAND_REJECTED", standRejected, "reason=" + rStand);
            stand.Destroy(DestroyMode.Vanish);

            // --- Item 03: UnsealDesignated rejected ---
            stNeg.UnsealDesignated = true;
            bool unsealRejected = !AsfrReclamationUi.TryCreateOrder(worker, stNeg, null, out _, out string rUnseal);
            Check("M1_NEG_UNSEAL_QUEUED_REJECTED", unsealRejected, "reason=" + rUnseal);
            stNeg.UnsealDesignated = false;

            // --- Item 03: Power cut rejected ---
            CompRefuelable genFuel = generator.TryGetComp<CompRefuelable>();
            if (genFuel != null) genFuel.ConsumeFuel(genFuel.Fuel);
            CompPowerTrader smPt = smelter.TryGetComp<CompPowerTrader>();
            if (smPt != null) smPt.PowerOn = false;
            bool powerRejected = !AsfrReclamationUi.TryCreateOrder(worker, stNeg, null, out _, out string rPow);
            Check("M1_NEG_UNPOWERED_SMELTER_REJECTED", powerRejected, "reason=" + rPow);
            if (genFuel != null) genFuel.Refuel(genFuel.Props.fuelCapacity);
            CompPowerPlant genPp = generator.TryGetComp<CompPowerPlant>();
            if (genPp != null) { genPp.PowerOn = true; genPp.UpdateDesiredPowerOutput(); }
            if (smPt != null) { smPt.PowerOn = true; if (smPt.PowerNet != null) smPt.PowerNet.PowerNetTick(); }

            // --- Item 03: Reserved by another pawn rejected ---
            Job holdJob = JobMaker.MakeJob(JobDefOf.Wait, stNeg);
            otherColonist.Reserve(stNeg, holdJob, 1, -1);
            bool resRejected = !AsfrReclamationUi.TryCreateOrder(worker, stNeg, null, out _, out string rRes);
            Check("M1_NEG_RESERVED_REJECTED", resRejected, "reason=" + rRes);
            map.reservationManager.ReleaseAllClaimedBy(otherColonist);

            // --- Item 03: Ice & Obsidian blocked ---
            Pawn pIce = SpawnAdultColonist(map, origin + new IntVec3(5, 0, -4), Gender.Male, 2, "冰块");
            Thing_AsfrLivingStatue stIce = MaterializeCleanStatue(pIce, "MEASFR_Ice", origin + new IntVec3(5, 0, -4));
            bool iceBlocked = !AsfrReclamationUi.TryCreateOrder(worker, stIce, null, out _, out string rIce);
            Check("M1_NEG_ICE_BLOCKED", iceBlocked, "reason=" + rIce);

            // --- Item 05: Locked apparel & Legacy worn apparel & Pending rejected ---
            Pawn pLock = SpawnAdultColonist(map, origin + new IntVec3(6, 0, -4), Gender.Male, 2, "锁装");
            Apparel lockedHat = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Apparel_CowboyHat"), ThingDefOf.Cloth) as Apparel;
            pLock.apparel.Wear(lockedHat, false);
            pLock.apparel.Lock(lockedHat);
            AsfrApi.Apply(pLock, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stLock;
            GameComponent_AsfrMigration.TryMaterializePawn(pLock, out stLock, map, origin + new IntVec3(6, 0, -4));
            bool lockBlocked = !AsfrReclamationUi.TryCreateOrder(worker, stLock, null, out _, out string rLock);
            Check("M1_ITEM05_LOCKED_APPAREL_BLOCKED_NO_STRIP", lockBlocked && pLock.apparel.Wearing(lockedHat), "reason=" + rLock);

            // Legacy statue still wearing apparel (NotApplicable phase)
            Pawn pLeg = SpawnAdultColonist(map, origin + new IntVec3(7, 0, -4), Gender.Male, 2, "旧档装");
            Apparel tribal = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Apparel_TribalA"), ThingDefOf.Cloth) as Apparel;
            pLeg.apparel.Wear(tribal, false);
            AsfrApi.Apply(pLeg, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stLeg = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.LivingStatueDefName)) as Thing_AsfrLivingStatue;
            stLeg.TryAcceptPawn(pLeg, "MEASFR_Gold", "Test", "TestMap");
            GenSpawn.Spawn(stLeg, origin + new IntVec3(7, 0, -4), map);
            bool legBlocked = !AsfrReclamationUi.TryCreateOrder(worker, stLeg, null, out _, out string rLeg);
            Check("M1_ITEM05_LEGACY_APPAREL_BLOCKED", legBlocked && stLeg.GearReleasePhase == AsfrGearReleasePhase.NotApplicable && pLeg.apparel.Wearing(tribal), "reason=" + rLeg);

            // Pure implant pawn allowed (no extra loot from implant!)
            Pawn pImp = SpawnAdultColonist(map, origin + new IntVec3(8, 0, -4), Gender.Male, 2, "植入体");
            BodyPartRecord legPart = pImp.RaceProps.body.AllParts.FirstOrDefault(bp => bp.def == BodyPartDefOf.Leg);
            HediffDef pegLegDef = DefDatabase<HediffDef>.GetNamedSilentFail("PegLeg");
            if (legPart != null && pegLegDef != null) pImp.health.AddHediff(pegLegDef, legPart);
            Thing_AsfrLivingStatue stImp = MaterializeCleanStatue(pImp, "MEASFR_Gold", origin + new IntVec3(8, 0, -4));
            bool impAllowed = AsfrReclamationUi.TryCreateOrder(worker, stImp, null, out _, out string rImp);
            Check("M1_ITEM05_PURE_IMPLANT_ALLOWED", impAllowed, "reason=" + rImp);

            // --- Item 08: Vanilla recipes cannot select statue & ordinary Destroy rescues pawn ---
            RecipeDef smeltWep = DefDatabase<RecipeDef>.GetNamedSilentFail("SmeltWeapon");
            RecipeDef destroyWep = DefDatabase<RecipeDef>.GetNamedSilentFail("DestroyWeapon");
            RecipeDef makeBlocks = DefDatabase<RecipeDef>.GetNamedSilentFail("Make_StoneBlocksAny");
            bool vanillaBillsReject = (smeltWep == null || !smeltWep.fixedIngredientFilter.Allows(stNeg))
                && (destroyWep == null || !destroyWep.fixedIngredientFilter.Allows(stNeg))
                && (makeBlocks == null || !makeBlocks.fixedIngredientFilter.Allows(stNeg));
            Check("M1_ITEM08_VANILLA_BILLS_CANNOT_SELECT_STATUE", vanillaBillsReject);

            stNeg.Destroy(DestroyMode.KillFinalize);
            Check("M1_ITEM08_ORDINARY_DESTROY_RESCUES_PAWN_NOT_KILL", !pNeg.Dead && (pNeg.Spawned || Find.WorldPawns.Contains(pNeg)));

            mainPhase = MainPhase.StartInProgressSteel;
        }

        private static void StepMainStartInProgressSteel()
        {
            worker.skills.GetSkill(SkillDefOf.Crafting).Level = 5; // expected Steel delta = 20
            steelVictim = SpawnAdultColonist(map, map.Center + new IntVec3(3, 0, -1), Gender.Male, 2, "钢岚");
            steelStatue = MaterializeCleanStatue(steelVictim, "MEASFR_Steel", map.Center + new IntVec3(3, 0, -1));
            steelBeforeCount = CountStuffOnMap(map, "Steel");

            var opt = steelStatue.GetFloatMenuOptions(worker).FirstOrDefault(o => o != null && !o.Disabled && o.action != null && (o.Label.Contains("熔炼") || o.Label.Contains("Smelt")));
            Check("M1_STEEL_MENU_ENABLED", opt != null);
            if (opt == null) { FinishMain(); return; }
            opt.action();
            Dialog_MessageBox dlg = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
            if (dlg != null)
            {
                Action confirm = dlg.buttonAAction;
                dlg.Close(false);
                confirm();
            }
            JobDriver_ReclaimStatue drv = worker.jobs.curDriver as JobDriver_ReclaimStatue;
            steelOrderId = drv != null && drv.Order != null ? drv.Order.orderId : string.Empty;
            Check("M1_STEEL_IN_PROGRESS_STARTED", !string.IsNullOrEmpty(steelOrderId));
            phaseTick = Now();
            mainPhase = MainPhase.WaitSteelProgressAndSave;
        }

        private static void StepMainWaitSteelAndSave()
        {
            if (Now() - phaseTick > 3000)
            {
                CompPowerTrader pt = smelter != null ? smelter.TryGetComp<CompPowerTrader>() : null;
                Check("M1_STEEL_REACHED_MID_WORK", false, "curJob=" + (worker.CurJob != null ? worker.CurJob.def.defName : "null") + " powerOn=" + (pt != null && pt.PowerOn));
                FinishMain();
                return;
            }
            JobDriver_ReclaimStatue drv = worker.jobs.curDriver as JobDriver_ReclaimStatue;
            if (drv == null) return;
            FieldInfo fi = typeof(JobDriver_ReclaimStatue).GetField("workTicksDone", BindingFlags.Instance | BindingFlags.NonPublic);
            int done = fi != null ? (int)fi.GetValue(drv) : 0;
            if (done < 300) return;

            Check("M1_STEEL_MID_WORK_SAVING", done >= 300 && !steelVictim.Dead, "workTicksDone=" + done);
            GameDataSaveLoader.SaveGame(SaveMain);
            string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerMain);
            File.WriteAllText(marker, string.Join("|", new[]
            {
                goldVictim.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                goldSpouse.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                steelVictim.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                steelBeforeCount.ToString(CultureInfo.InvariantCulture),
                "20",
                worker.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                steelStatue.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                steelOrderId
            }));
            Check("M1_SAVED_FOR_RELOAD", File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveMain + ".rws")));
            FinishMain();
        }

        private static void FinishMain()
        {
            finished = true;
            ResetHooks();
            Log.Message(Prefix + "SUMMARY mode=M34-Main total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndM34Main();
        }

        // ==================== STAGE M2: COLD RELOAD (Items 04 & 06) ====================

        public static void OnLoadedReload()
        {
            reloadLoaded = true;
            finished = false;
            pass = 0;
            fail = 0;
            reloadPhase = 0;
            reloadStartTick = Now();
            string[] parts = File.ReadAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerMain)).Split('|');
            rGoldVictimId = int.Parse(parts[0], CultureInfo.InvariantCulture);
            rGoldSpouseId = int.Parse(parts[1], CultureInfo.InvariantCulture);
            rSteelVictimId = int.Parse(parts[2], CultureInfo.InvariantCulture);
            rSteelBefore = int.Parse(parts[3], CultureInfo.InvariantCulture);
            rSteelExpectedDelta = int.Parse(parts[4], CultureInfo.InvariantCulture);
            rWorkerId = int.Parse(parts[5], CultureInfo.InvariantCulture);
            rSteelStatueId = int.Parse(parts[6], CultureInfo.InvariantCulture);
            rSteelOrderId = parts[7];
            Log.Message(Prefix + "START mode=M34-Reload steelOrder=" + rSteelOrderId);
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
            try
            {
                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                if (reloadPhase == 0)
                {
                    if (Now() - reloadStartTick < 15) return;
                    // Item 06: Verify dead Gold victim & kin memory survived cold reload!
                    Pawn deadGold = Find.WorldPawns.AllPawnsDead.FirstOrDefault(p => p.thingIDNumber == rGoldVictimId);
                    Pawn spouse = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == rGoldSpouseId);
                    bool spouseMemOk = spouse != null && deadGold != null && spouse.needs.mood.thoughts.memories.Memories
                        .Any(mem => mem != null && mem.def != null && (mem.def.defName == "MyWifeDied" || mem.def.defName == "MyHusbandDied") && mem.otherPawn == deadGold);
                    bool noAliveFallback = !m.mapPawns.AllPawnsSpawned.Any(p => p.thingIDNumber == rGoldVictimId);
                    Check("M2_ITEM06_DEAD_GOLD_PAWN_AND_KIN_MEMORY_PERSISTED",
                        deadGold != null && deadGold.Dead && spouseMemOk && noAliveFallback,
                        "deadFound=" + (deadGold != null) + " spouseMem=" + spouseMemOk);

                    // Item 04: Verify in-progress Steel job resumed same confirmed order (or safely cancelled)
                    Pawn w = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == rWorkerId);
                    JobDriver_ReclaimStatue drv = w != null && w.jobs != null ? w.jobs.curDriver as JobDriver_ReclaimStatue : null;
                    Check("M2_ITEM04_IN_PROGRESS_JOB_RESUMED_SAME_ORDER",
                        drv != null && drv.Order != null && drv.Order.orderId == rSteelOrderId && drv.Order.workerPawnId == rWorkerId && drv.Order.statueThingId == rSteelStatueId,
                        "resumedOrder=" + (drv != null && drv.Order != null ? drv.Order.orderId : "null"));
                    reloadStartTick = Now();
                    reloadPhase = 1;
                }
                else if (reloadPhase == 1)
                {
                    if (Now() - reloadStartTick > 3500)
                    {
                        Check("M2_ITEM04_RESUMED_STEEL_COMPLETED", false, "timeout");
                        FinishReload();
                        return;
                    }
                    AsfrReclamationRecord rec = GameComponent_AsfrReclamation.Current.FindByOrderId(rSteelOrderId);
                    if (rec == null || rec.phase != AsfrReclamationPhase.Completed) return;
                    int steelAfter = CountStuffOnMap(m, "Steel");
                    int delta = steelAfter - rSteelBefore;
                    Check("M2_ITEM04_RESUMED_STEEL_EXACT_20", delta == rSteelExpectedDelta,
                        "before=" + rSteelBefore + " after=" + steelAfter + " delta=" + delta);
                    FinishReload();
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL RELOAD_EXCEPTION | " + ex.GetType().Name + ": " + ex.Message);
                FinishReload();
            }
        }

        private static void FinishReload()
        {
            finished = true;
            Log.Message(Prefix + "SUMMARY mode=M34-Reload total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndM34Reload();
        }

        // ==================== STAGE M3: FAULT INJECTION (Item 07) ====================

        public static void BeginFaults()
        {
            started = true;
            finished = false;
            pass = 0;
            fail = 0;
            faultsPhase = 0;
            faultsStartTick = Now();
            ResetHooks();
            Log.Message(Prefix + "START mode=M34-Faults");
        }

        public static void UpdateFaults()
        {
            if (started && !finished && Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
        }

        private static AsfrReclamationRecord CreateDirectRecord(Pawn w, Thing_AsfrLivingStatue st, out AsfrReclamationOrder ord)
        {
            string reason;
            bool ok = AsfrReclamationUi.TryCreateOrder(w, st, null, out ord, out reason);
            if (!ok) throw new InvalidOperationException("TryCreateOrder failed: " + reason);
            AsfrReclamationRecord rec = new AsfrReclamationRecord
            {
                order = ord,
                phase = AsfrReclamationPhase.DeathCommitting,
                originalPawn = st.InnerPawn,
                deathTick = -1,
                completedTick = -1,
                outputDeliveredCount = 0,
                pendingOutputThingId = -1,
                pendingOutputCount = 0,
                pendingOutputTargetId = -1,
                pendingOutputTargetBefore = -1,
                blockedOutputTargetId = -1,
                outputPlacedTick = -1,
                outputThingId = -1
            };
            GameComponent_AsfrReclamation.Current.RegisterRecord(rec);
            return rec;
        }

        public static void TickFaults()
        {
            if (!started || finished) return;
            try
            {
                if (faultsPhase == 0)
                {
                    if (Now() - faultsStartTick < 15) return;
                    map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                    foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList()) p.health.AddHediff(HediffDefOf.Anesthetic);
                    BuildWorkshop(map, map.Center, out smelter, out stonecutter, out generator);
                    worker = SpawnAdultColonist(map, map.Center + new IntVec3(-2, 0, -2), Gender.Male, craftingLevel: 10, nick: "故障工匠", requireCrafting: true); // +30 each
                    faultsStartTick = Now();
                    faultsPhase = 1;
                    return;
                }

                if (faultsPhase == 1)
                {
                    CompPowerTrader fpt = smelter.TryGetComp<CompPowerTrader>();
                    if (fpt != null && !fpt.PowerOn && Now() - faultsStartTick < 300)
                    {
                        CompPowerPlant fpp = generator.TryGetComp<CompPowerPlant>();
                        if (fpp != null) { fpp.PowerOn = true; fpp.UpdateDesiredPowerOutput(); }
                        map.powerNetManager.UpdatePowerNetsAndConnections_First();
                        if (fpt.PowerNet != null) { fpt.PowerOn = true; fpt.PowerNet.PowerNetTick(); }
                        return;
                    }
                    IntVec3 origin = map.Center;

                    // Pre-place an existing Gold stack of 15 right beside smelter for Breakpoint 3 merge test!
                    Thing mergeGold = ThingMaker.MakeThing(ThingDefOf.Gold);
                    mergeGold.stackCount = 15;
                    GenSpawn.Spawn(mergeGold, origin + new IntVec3(1, 0, 1), map);
                    fMergeTargetId = mergeGold.thingIDNumber;
                    fMergeTargetBefore = mergeGold.stackCount;
                    fGoldBeforeAll = CountStuffOnMap(map, "Gold");

                    // --- Breakpoint 1: PreDeathHook throws -> Aborted, victim alive, 0 output ---
                    fPreVictim = SpawnAdultColonist(map, origin + new IntVec3(3, 0, -2), Gender.Female, 2, "断点一");
                    fPreStatue = MaterializeCleanStatue(fPreVictim, "MEASFR_Gold", origin + new IntVec3(3, 0, -2));
                    SetHook("PreDeathHook", (Action<AsfrReclamationRecord, Thing_AsfrLivingStatue, Pawn>)((r, s, p) =>
                    {
                        throw new InvalidOperationException("M34 injected PreDeathHook fault");
                    }));
                    AsfrReclamationOrder ord1;
                    AsfrReclamationRecord rec1 = CreateDirectRecord(worker, fPreStatue, out ord1);
                    fPreOrderId = ord1.orderId;
                    GameComponent_AsfrReclamation.Current.BeginDeathCommit(rec1, worker, fPreStatue);
                    ResetHooks();
                    Check("M3_BP1_PRE_DEATH_ABORTED_ALIVE_NO_OUTPUT",
                        rec1.phase == AsfrReclamationPhase.Aborted
                        && !fPreVictim.Dead && fPreStatue.Spawned && fPreStatue.InnerPawn == fPreVictim
                        && CountStuffOnMap(map, "Gold") == fGoldBeforeAll,
                        "phase=" + rec1.phase + " gold=" + CountStuffOnMap(map, "Gold"));

                    // --- Breakpoint 2: PostDeathPreOutputHook throws -> DeathCommitted, dead, 0 output yet ---
                    fPostDeathVictim = SpawnAdultColonist(map, origin + new IntVec3(4, 0, -2), Gender.Female, 2, "断点二");
                    fPostDeathStatue = MaterializeCleanStatue(fPostDeathVictim, "MEASFR_Gold", origin + new IntVec3(4, 0, -2));
                    SetHook("PostDeathPreOutputHook", (Action<AsfrReclamationRecord>)((r) =>
                    {
                        throw new InvalidOperationException("M34 injected PostDeathPreOutputHook fault");
                    }));
                    AsfrReclamationOrder ord2;
                    AsfrReclamationRecord rec2 = CreateDirectRecord(worker, fPostDeathStatue, out ord2);
                    fPostDeathOrderId = ord2.orderId;
                    fExpectedPostDeathDelta = ord2.outputCount;
                    GameComponent_AsfrReclamation.Current.BeginDeathCommit(rec2, worker, fPostDeathStatue);
                    Check("M3_BP2_POST_DEATH_PRE_OUTPUT_PAUSED",
                        rec2.phase == AsfrReclamationPhase.DeathCommitted
                        && fPostDeathVictim.Dead
                        && CountStuffOnMap(map, "Gold") == fGoldBeforeAll,
                        "phase=" + rec2.phase + " gold=" + CountStuffOnMap(map, "Gold"));

                    // --- Breakpoint 3: PostOutputPlacementAttemptHook throws AFTER merge into existing stack ---
                    ResetHooks();
                    fMergeVictim = SpawnAdultColonist(map, origin + new IntVec3(5, 0, -2), Gender.Female, 2, "断点三");
                    fMergeStatue = MaterializeCleanStatue(fMergeVictim, "MEASFR_Gold", origin + new IntVec3(5, 0, -2));
                    SetHook("PostOutputPlacementAttemptHook", (Action<AsfrReclamationRecord, Thing>)((r, t) =>
                    {
                        throw new InvalidOperationException("M34 injected PostOutputPlacementAttemptHook fault");
                    }));
                    AsfrReclamationOrder ord3;
                    AsfrReclamationRecord rec3 = CreateDirectRecord(worker, fMergeStatue, out ord3);
                    fMergeOrderId = ord3.orderId;
                    fExpectedMergeDelta = ord3.outputCount;
                    GameComponent_AsfrReclamation.Current.BeginDeathCommit(rec3, worker, fMergeStatue);
                    Check("M3_BP3_MERGE_RECEIPT_IN_FLIGHT_AFTER_THROW",
                        rec3.phase == AsfrReclamationPhase.DeathCommitted
                        && fMergeVictim.Dead
                        && rec3.pendingOutputThingId > 0
                        && CountStuffOnMap(map, "Gold") == fGoldBeforeAll + fExpectedMergeDelta,
                        "phase=" + rec3.phase + " delivered=" + rec3.outputDeliveredCount + " mapGold=" + CountStuffOnMap(map, "Gold"));

                    // --- Breakpoint 4: PostOutputPreConfirmHook throws -> OutputPlaced, output on map, not confirmed ---
                    ResetHooks();
                    fPreConfirmVictim = SpawnAdultColonist(map, origin + new IntVec3(6, 0, -2), Gender.Female, 2, "断点四");
                    fPreConfirmStatue = MaterializeCleanStatue(fPreConfirmVictim, "MEASFR_Gold", origin + new IntVec3(6, 0, -2));
                    SetHook("PostOutputPreConfirmHook", (Action<AsfrReclamationRecord>)((r) =>
                    {
                        throw new InvalidOperationException("M34 injected PostOutputPreConfirmHook fault");
                    }));
                    AsfrReclamationOrder ord4;
                    AsfrReclamationRecord rec4 = CreateDirectRecord(worker, fPreConfirmStatue, out ord4);
                    fPreConfirmOrderId = ord4.orderId;
                    fExpectedPreConfirmDelta = ord4.outputCount;
                    GameComponent_AsfrReclamation.Current.BeginDeathCommit(rec4, worker, fPreConfirmStatue);
                    Check("M3_BP4_POST_OUTPUT_PRE_CONFIRM_PAUSED",
                        rec4.phase == AsfrReclamationPhase.OutputPlaced
                        && fPreConfirmVictim.Dead
                        && CountStuffOnMap(map, "Gold") == fGoldBeforeAll + fExpectedMergeDelta + fExpectedPreConfirmDelta,
                        "phase=" + rec4.phase + " mapGold=" + CountStuffOnMap(map, "Gold"));

                    // Save IMMEDIATELY in this same tick BEFORE GameComponentTick clears the breakpoints!
                    ResetHooks();
                    GameDataSaveLoader.SaveGame(SaveFaults);
                    int expectedTotal = fExpectedPostDeathDelta + fExpectedMergeDelta + fExpectedPreConfirmDelta;
                    File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFaults), string.Join("|", new[]
                    {
                        fGoldBeforeAll.ToString(CultureInfo.InvariantCulture),
                        expectedTotal.ToString(CultureInfo.InvariantCulture),
                        fMergeTargetId.ToString(CultureInfo.InvariantCulture),
                        fPostDeathVictim.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                        fMergeVictim.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                        fPreConfirmVictim.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                        fPostDeathOrderId,
                        fMergeOrderId,
                        fPreConfirmOrderId
                    }));
                    Check("M3_SAVED_FAULTS_FOR_RELOAD", File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveFaults + ".rws")));
                    FinishFaults();
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL FAULTS_EXCEPTION | " + ex.GetType().Name + ": " + ex.Message);
                FinishFaults();
            }
        }

        private static void FinishFaults()
        {
            finished = true;
            ResetHooks();
            Log.Message(Prefix + "SUMMARY mode=M34-Faults total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndM34Faults();
        }

        // ==================== STAGE M4: FAULTS COLD RELOAD ====================

        public static void OnLoadedFaultsReload()
        {
            faultsReloadLoaded = true;
            finished = false;
            pass = 0;
            fail = 0;
            faultsReloadPhase = 0;
            faultsReloadStartTick = Now();
            ResetHooks();
            string[] parts = File.ReadAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFaults)).Split('|');
            frGoldBeforeAll = int.Parse(parts[0], CultureInfo.InvariantCulture);
            frExpectedTotalDelta = int.Parse(parts[1], CultureInfo.InvariantCulture);
            frMergeTargetId = int.Parse(parts[2], CultureInfo.InvariantCulture);
            frPostDeathVictimId = int.Parse(parts[3], CultureInfo.InvariantCulture);
            frMergeVictimId = int.Parse(parts[4], CultureInfo.InvariantCulture);
            frPreConfirmVictimId = int.Parse(parts[5], CultureInfo.InvariantCulture);
            frPostDeathOrderId = parts[6];
            frMergeOrderId = parts[7];
            frPreConfirmOrderId = parts[8];
            Log.Message(Prefix + "START mode=M34-Faults-Reload expectedTotalDelta=" + frExpectedTotalDelta);
        }

        public static void UpdateFaultsReload()
        {
            if (faultsReloadLoaded && !finished && Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
        }

        public static void TickFaultsReload()
        {
            if (!faultsReloadLoaded || finished) return;
            try
            {
                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                if (faultsReloadPhase == 0)
                {
                    if (Now() - faultsReloadStartTick < 30) return;
                    var comp = GameComponent_AsfrReclamation.Current;
                    var r2 = comp.FindByOrderId(frPostDeathOrderId);
                    var r3 = comp.FindByOrderId(frMergeOrderId);
                    var r4 = comp.FindByOrderId(frPreConfirmOrderId);
                    int goldNow = CountStuffOnMap(m, "Gold");
                    int delta = goldNow - frGoldBeforeAll;
                    Check("M4_ALL_3_POST_DEATH_RECORDS_COMPLETED",
                        r2 != null && r2.phase == AsfrReclamationPhase.Completed
                        && r3 != null && r3.phase == AsfrReclamationPhase.Completed
                        && r4 != null && r4.phase == AsfrReclamationPhase.Completed,
                        "r2=" + (r2 != null ? r2.phase.ToString() : "null")
                        + " r3=" + (r3 != null ? r3.phase.ToString() : "null")
                        + " r4=" + (r4 != null ? r4.phase.ToString() : "null"));
                    Check("M4_EXACT_TOTAL_GOLD_DELTA_NO_DUP_ON_MERGE_OR_RELOAD",
                        delta == frExpectedTotalDelta,
                        "before=" + frGoldBeforeAll + " now=" + goldNow + " delta=" + delta + " expected=" + frExpectedTotalDelta);

                    bool allDeadNoCorpse = new[] { frPostDeathVictimId, frMergeVictimId, frPreConfirmVictimId }.All(id =>
                    {
                        Pawn p = Find.WorldPawns.AllPawnsDead.FirstOrDefault(x => x.thingIDNumber == id);
                        return p != null && p.Dead && (p.Corpse == null || p.Corpse.Destroyed) && !m.mapPawns.AllPawnsSpawned.Any(x => x.thingIDNumber == id);
                    });
                    Check("M4_ALL_3_VICTIMS_DEAD_IN_WORLDPAWNS_NO_CORPSE", allDeadNoCorpse);

                    faultsReloadStartTick = Now();
                    faultsReloadPhase = 1;
                }
                else if (faultsReloadPhase == 1)
                {
                    if (Now() - faultsReloadStartTick < 60) return;
                    int goldAfterSettle = CountStuffOnMap(m, "Gold");
                    Check("M4_ZERO_EXTRA_DELTA_AFTER_60_TICKS", goldAfterSettle - frGoldBeforeAll == frExpectedTotalDelta,
                        "delta=" + (goldAfterSettle - frGoldBeforeAll));
                    FinishFaultsReload();
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL FAULTS_RELOAD_EXCEPTION | " + ex.GetType().Name + ": " + ex.Message);
                FinishFaultsReload();
            }
        }

        private static void FinishFaultsReload()
        {
            finished = true;
            Log.Message(Prefix + "SUMMARY mode=M34-Faults-Reload total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndM34FaultsReload();
        }
    }
}
