using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace ASFR.Smoke
{
    /// <summary>
    /// M34-Alpha-RC2-Fix targeted live verification runner.
    /// Dormant unless ASFR_RC2FIX_CASE is set in the environment.
    /// Covers:
    ///   Item 1: Second builder preemption fix (auto, right-click menu, stale job, handoff after cancel).
    ///   Item 2: Deterministic damaged success & legal failure via isolated QA AsfrUnsealRiskRuntime.UnitRollHook,
    ///           fail save/load retry, cancel zero-cost control, full-HP no-roll control, full timeout snapshots.
    ///   Item 3: Single-throw grenade cooldown mid/post save-load warning vs vanilla Gun_DoomsdayRocket control.
    /// </summary>
    [StaticConstructorOnStartup]
    internal static class AsfrRc2FixBootstrap
    {
        internal static readonly string CaseName;
        internal static readonly string LoadSaveName;
        internal static readonly string OutDir;
        private static bool patched;

        static AsfrRc2FixBootstrap()
        {
            CaseName = Environment.GetEnvironmentVariable("ASFR_RC2FIX_CASE") ?? string.Empty;
            LoadSaveName = Environment.GetEnvironmentVariable("ASFR_RC2FIX_LOAD") ?? string.Empty;
            OutDir = Environment.GetEnvironmentVariable("ASFR_RC2FIX_OUT") ?? string.Empty;
            if (string.IsNullOrEmpty(CaseName))
            {
                return;
            }

            if (!patched)
            {
                patched = true;
                try
                {
                    var h = new Harmony("xp.mindexpansion.asfr.smoke.rc2fix");
                    if (!string.IsNullOrEmpty(LoadSaveName))
                    {
                        MethodInfo target = AccessTools.Method(typeof(MainMenuDrawer), nameof(MainMenuDrawer.MainMenuOnGUI));
                        MethodInfo postfix = AccessTools.Method(typeof(AsfrRc2FixMainMenuLoadPatch), nameof(AsfrRc2FixMainMenuLoadPatch.Postfix));
                        if (target != null && postfix != null)
                        {
                            h.Patch(target, postfix: new HarmonyMethod(postfix));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("[RC2FIX] Bootstrap patch failed: " + ex);
                }
            }
        }
    }

    internal static class AsfrRc2FixMainMenuLoadPatch
    {
        private static bool attempted;

        internal static void Postfix()
        {
            if (attempted || string.IsNullOrEmpty(AsfrRc2FixBootstrap.LoadSaveName))
            {
                return;
            }

            attempted = true;
            string saveName = AsfrRc2FixBootstrap.LoadSaveName;
            Log.Message("[RC2FIX] Auto-loading save " + saveName);
            try
            {
                GameDataSaveLoader.LoadGame(saveName);
            }
            catch (Exception ex)
            {
                Log.Error("[RC2FIX] LoadGame threw: " + ex);
                Root.Shutdown();
            }
        }
    }

    public class GameComponent_AsfrRc2Fix : GameComponent
    {
        private bool finished;
        private int waitTicks;
        private int step;
        private int subTick;
        private int passed;
        private int failed;
        private readonly List<string> lines = new List<string>();

        // Reflection access to internal AsfrUnsealRiskRuntime
        private static Type riskRuntimeType;
        private static PropertyInfo unitRollHookProp;
        private static PropertyInfo rollsDrawnCountProp;
        private static PropertyInfo lastOutcomeProp;
        private static MethodInfo resetTestStateMethod;
        private float? controlledRollSample;

        // Track C (R6) state
        private Pawn statueVictim;
        private Thing_AsfrLivingStatue targetStatue;
        private Pawn doctor1;
        private Pawn doctor2;
        private Pawn builder1;
        private Pawn builder2;
        private int origPawnId;
        private int hpMaxObserved;
        private int hpBeforeRepair;
        private int hpLastAlive;
        private int hpPeak;
        private int b1JobId;
        private int b2JobId;
        private bool b1AutoObserved;
        private bool b2BlockedImmediate;
        private int staleJobId;
        private string statueIdObserved = string.Empty;

        // Track G (Item 3 Grenade / Vanilla One-Use Cooldown Control) state
        private Pawn thrower;
        private IntVec3 throwTargetCell;
        private IntVec3 moveTargetCell;
        private string equippedWeaponId = string.Empty;
        private int initialCooldownTicks = -1;
        private int secondThrowStartTick = -1;

        public GameComponent_AsfrRc2Fix(Game game)
        {
        }

        public override void GameComponentTick()
        {
            if (finished || string.IsNullOrEmpty(AsfrRc2FixBootstrap.CaseName))
            {
                return;
            }

            if (Find.CurrentMap == null)
            {
                return;
            }

            waitTicks++;
            if (waitTicks < 20)
            {
                return;
            }

            if (waitTicks == 20)
            {
                InitRiskRuntimeReflection();
                ResetRiskTestState();
                LogLine("START case=" + AsfrRc2FixBootstrap.CaseName + " load=" + AsfrRc2FixBootstrap.LoadSaveName + " tick=" + Find.TickManager.TicksGame);
                LogAssemblyFingerprints();
            }

            try
            {
                switch (AsfrRc2FixBootstrap.CaseName)
                {
                    case "RC2FIX_C0_PAUSED_SAVE": TickC0PausedSave(); break;
                    case "RC2FIX_C1_AUTO_SUCCESS": TickC1AutoSuccess(); break;
                    case "RC2FIX_C2_AUTO_FAIL_SAVE": TickC2AutoFailSave(); break;
                    case "RC2FIX_C2B_FAIL_RELOAD_RETRY": TickC2bFailReloadRetry(); break;
                    case "RC2FIX_C3_FORCE_HANDOFF": TickC3ForceHandoff(); break;
                    case "RC2FIX_C4_CANCEL_FULL_NOROLL": TickC4CancelFullNoRoll(); break;
                    case "RC2FIX_G1_MOD_COOLDOWN_SAVE": TickG1ModCooldownSave(); break;
                    case "RC2FIX_G1_MOD_COOLDOWN_LOAD": TickG1ModCooldownLoad(); break;
                    case "RC2FIX_G1_MOD_POST_LOAD": TickG1ModPostLoad(); break;
                    case "RC2FIX_G2_MOD_POSTCOOL_SAVE": TickG2ModPostCoolSave(); break;
                    case "RC2FIX_G2_MOD_POSTCOOL_LOAD": TickG2ModPostCoolLoad(); break;
                    case "RC2FIX_G3_VANILLA_COOLDOWN_SAVE": TickG3VanillaCooldownSave(); break;
                    case "RC2FIX_G3_VANILLA_COOLDOWN_LOAD": TickG3VanillaCooldownLoad(); break;
                    default:
                        Check("UnknownCase", false, AsfrRc2FixBootstrap.CaseName);
                        Finish();
                        break;
                }
            }
            catch (Exception ex)
            {
                Check("UnhandledException", false, ex.GetType().Name + ": " + ex.Message + " | " + ex.StackTrace);
                Finish();
            }
        }

        // =========================================================================
        // RISK RUNTIME REFLECTION HELPERS (ISOLATED QA ONLY, ALWAYS RESTORED)
        // =========================================================================
        private static void InitRiskRuntimeReflection()
        {
            if (riskRuntimeType != null)
            {
                return;
            }

            riskRuntimeType = typeof(Thing_AsfrLivingStatue).Assembly.GetType("MindExpansion.ASFR.AsfrUnsealRiskRuntime", true);
            BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            unitRollHookProp = riskRuntimeType.GetProperty("UnitRollHook", flags);
            rollsDrawnCountProp = riskRuntimeType.GetProperty("RollsDrawnCount", flags);
            lastOutcomeProp = riskRuntimeType.GetProperty("LastOutcome", flags);
            resetTestStateMethod = riskRuntimeType.GetMethod("ResetTestState", flags);
        }

        private void ResetRiskTestState()
        {
            controlledRollSample = null;
            if (resetTestStateMethod != null)
            {
                resetTestStateMethod.Invoke(null, null);
            }
        }

        private void SetControlledRoll(float? sample)
        {
            controlledRollSample = sample;
            if (unitRollHookProp == null)
            {
                return;
            }

            if (sample.HasValue)
            {
                float captured = sample.Value;
                Func<float> hook = () => captured;
                unitRollHookProp.SetValue(null, hook);
            }
            else
            {
                unitRollHookProp.SetValue(null, null);
            }
        }

        private int GetRollsDrawnCount()
        {
            return rollsDrawnCountProp != null ? (int)rollsDrawnCountProp.GetValue(null) : -1;
        }

        private string GetLastOutcome()
        {
            return lastOutcomeProp != null ? (string)lastOutcomeProp.GetValue(null) : string.Empty;
        }

        private string DescribeR6Scene(Map map)
        {
            string docDrv = doctor1 != null && doctor1.jobs != null && doctor1.jobs.curDriver != null
                ? doctor1.jobs.curDriver.GetType().Name : "null";
            var uDrv = doctor1 != null && doctor1.jobs != null ? doctor1.jobs.curDriver as JobDriver_UnsealStatue : null;
            bool docPaused = uDrv != null && uDrv.IsPausedForRisk;
            bool docCarry = IsCarryingAntidote(doctor1);
            string b1Drv = builder1 != null && builder1.jobs != null && builder1.jobs.curDriver != null
                ? builder1.jobs.curDriver.GetType().Name : "null";
            string b2Drv = builder2 != null && builder2.jobs != null && builder2.jobs.curDriver != null
                ? builder2.jobs.curDriver.GetType().Name : "null";
            Pawn res = (map != null && targetStatue != null && !targetStatue.Destroyed && builder1 != null)
                ? map.reservationManager.FirstRespectedReserver(targetStatue, builder1) : null;
            string hpStr = targetStatue != null && !targetStatue.Destroyed
                ? (targetStatue.HitPoints + "/" + targetStatue.EffectiveMaxHitPoints) : ("destroyed(last=" + hpLastAlive + ")");
            return "tick=" + Find.TickManager.TicksGame
                + " statue=" + statueIdObserved
                + " origPawnId=" + origPawnId
                + " hp=" + hpStr
                + " destroyed=" + (targetStatue == null || targetStatue.Destroyed)
                + " hasInner=" + (targetStatue != null && !targetStatue.Destroyed && targetStatue.HasInnerPawn)
                + " desig=" + (targetStatue != null && !targetStatue.Destroyed && targetStatue.UnsealDesignated)
                + " canAttempt=" + (targetStatue != null && !targetStatue.Destroyed && targetStatue.CanAttemptUnsealNow)
                + " docDriver=" + docDrv
                + " docPaused=" + docPaused
                + " docCarry=" + docCarry
                + " b1Driver=" + b1Drv
                + " b2Driver=" + b2Drv
                + " reserver=" + (res != null ? res.ThingID : "null")
                + " antidotes=" + (map != null ? CountAntidotesOnMapAndCarried(map) : -1)
                + " controlledRoll=" + controlledRollSample.HasValue
                + " sample=" + (controlledRollSample.HasValue ? controlledRollSample.Value.ToString("F4", CultureInfo.InvariantCulture) : "none")
                + " rolls=" + GetRollsDrawnCount()
                + " lastOutcome=" + GetLastOutcome();
        }

        // =========================================================================
        // ITEM 1 & ITEM 2: C0 - BUILD COLD-LOAD PAUSED SAVE
        // =========================================================================
        private void TickC0PausedSave()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                // Remove unrelated quicktest colonists so they cannot interfere with reservations or hauling.
                List<Pawn> preexisting = new List<Pawn>(map.mapPawns.FreeColonistsSpawned);
                for (int i = 0; i < preexisting.Count; i++)
                {
                    if (preexisting[i] != null && !preexisting[i].Destroyed)
                    {
                        preexisting[i].Destroy(DestroyMode.Vanish);
                    }
                }
                IntVec3 basePos = FindOpenCell(map, 6);
                ClearArena(map, basePos, 6);
                statueVictim = SpawnHumanWithFaction(map, basePos, 26f, "FixVictim", Faction.OfPlayer);
                origPawnId = statueVictim.thingIDNumber;
                AsfrApi.Apply(statueVictim, "MEASFR_Steel", 1.0f, AsfrSolidificationRules.SourceOtherKey, false);
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                targetStatue = FindStatueForOriginal(map, origPawnId);
                if (targetStatue == null)
                {
                    if (subTick > 90) { Check("C0_Materialize", false, "Timeout waiting for statue"); Finish(); }
                    return;
                }

                statueIdObserved = targetStatue.ThingID;
                hpMaxObserved = targetStatue.EffectiveMaxHitPoints;
                targetStatue.TakeDamage(new DamageInfo(DamageDefOf.Blunt, Mathf.RoundToInt(hpMaxObserved * 0.30f)));
                hpLastAlive = targetStatue.HitPoints;

                ThingDef antDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName, true);
                Thing a1 = ThingMaker.MakeThing(antDef); a1.stackCount = 1; GenSpawn.Spawn(a1, targetStatue.Position + new IntVec3(3, 0, 0), map);
                Thing a2 = ThingMaker.MakeThing(antDef); a2.stackCount = 1; GenSpawn.Spawn(a2, targetStatue.Position + new IntVec3(4, 0, 0), map);

                doctor1 = SpawnCapableHuman(map, targetStatue.Position + new IntVec3(5, 0, 0), 30f, "FixDoc1", WorkTags.Caring, Faction.OfPlayer);
                ConfigureOnlyWork(doctor1, WorkTypeDefOf.Doctor, SkillDefOf.Medicine, 14);
                doctor2 = SpawnCapableHuman(map, targetStatue.Position + new IntVec3(6, 0, 0), 31f, "FixDoc2", WorkTags.Caring, Faction.OfPlayer);
                ConfigureOnlyWork(doctor2, WorkTypeDefOf.Doctor, SkillDefOf.Medicine, 14);
                builder1 = SpawnCapableHuman(map, targetStatue.Position + new IntVec3(-2, 0, 0), 29f, "FixBuilder1", WorkTags.ManualSkilled, Faction.OfPlayer);
                ConfigureOnlyWork(builder1, WorkTypeDefOf.Construction, SkillDefOf.Construction, 14);
                builder2 = SpawnCapableHuman(map, targetStatue.Position + new IntVec3(-3, 0, 0), 29f, "FixBuilder2", WorkTags.ManualSkilled, Faction.OfPlayer);
                ConfigureOnlyWork(builder2, WorkTypeDefOf.Construction, SkillDefOf.Construction, 14);

                if (builder1.drafter != null) builder1.drafter.Drafted = true;
                if (builder2.drafter != null) builder2.drafter.Drafted = true;
                if (doctor2.drafter != null) doctor2.drafter.Drafted = true;

                targetStatue.GrantCurrentUnsealRiskConsent();
                targetStatue.UnsealDesignated = true;
                WorkGiverDef unsealWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_UnsealStatueWork", true);
                Job uJob = ((WorkGiver_Scanner)unsealWg.Worker).JobOnThing(doctor1, targetStatue, false);
                bool took = uJob != null && doctor1.jobs.TryTakeOrderedJob(uJob, JobTag.Misc);
                Check("C0_DocStartRealUnseal", took && CountAntidotesOnMapAndCarried(map) == 2,
                    "statue=" + statueIdObserved + " origPawnId=" + origPawnId + " hp=" + targetStatue.HitPoints + "/" + hpMaxObserved + " antidotes=2");
                step = 2;
                subTick = 0;
                return;
            }

            if (step == 2)
            {
                subTick++;
                var drv = doctor1.jobs.curDriver as JobDriver_UnsealStatue;
                if (drv != null && IsCarryingAntidote(doctor1) && doctor1.Position.AdjacentTo8WayOrInside(targetStatue.Position) && drv.CurToilIndex >= 3)
                {
                    targetStatue.TakeDamage(new DamageInfo(DamageDefOf.Blunt, 30f));
                    hpLastAlive = targetStatue.HitPoints;
                    step = 3;
                    subTick = 0;
                    return;
                }

                if (subTick > 600) { Check("C0_DocReachWait", false, "Timeout " + DescribeR6Scene(map)); Finish(); }
                return;
            }

            if (step == 3)
            {
                subTick++;
                var drv = doctor1.jobs.curDriver as JobDriver_UnsealStatue;
                if (drv != null && drv.IsPausedForRisk)
                {
                    Pawn res = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                    Check("C0_PausedSaveReady",
                        drv.IsPausedForRisk && IsCarryingAntidote(doctor1) && ReferenceEquals(res, doctor1) && CountAntidotesOnMapAndCarried(map) == 2,
                        DescribeR6Scene(map));
                    WriteMeta("RC2Fix_C_OrigPawnId", origPawnId.ToString(CultureInfo.InvariantCulture));
                    WriteMeta("RC2Fix_C_StatueId", statueIdObserved);
                    GameDataSaveLoader.SaveGame("RC2Fix_C_Paused");
                    Finish();
                    return;
                }

                if (subTick > 40) { Check("C0_PausedSaveReady", false, "Did not pause " + DescribeR6Scene(map)); Finish(); }
            }
        }

        // =========================================================================
        // ITEM 1 (Builder1 AUTO) + ITEM 2 (CONTROLLED DAMAGED SUCCESS)
        // =========================================================================
        private void TickC1AutoSuccess()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                if (!LoadR6Actors(map)) { Check("C1_ColdLoadPaused", false, "Missing actors " + DescribeR6Scene(map)); Finish(); return; }
                var drv = doctor1.jobs.curDriver as JobDriver_UnsealStatue;
                Pawn res = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                Check("C1_ColdLoadPaused",
                    drv != null && drv.IsPausedForRisk && IsCarryingAntidote(doctor1) && ReferenceEquals(res, doctor1) && CountAntidotesOnMapAndCarried(map) == 2,
                    DescribeR6Scene(map));
                if (drv == null || !drv.IsPausedForRisk) { Finish(); return; }

                // Verify second doctor excluded (auto & forced)
                WorkGiverDef unsWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_UnsealStatueWork", true);
                Job d2Auto = ((WorkGiver_Scanner)unsWg.Worker).JobOnThing(doctor2, targetStatue, false);
                Job d2Forced = ((WorkGiver_Scanner)unsWg.Worker).JobOnThing(doctor2, targetStatue, true);
                Check("C1_SecondDoctorExcluded", d2Auto == null && d2Forced == null,
                    "d2Auto=" + (d2Auto == null ? "null" : d2Auto.def.defName) + " d2Forced=" + (d2Forced == null ? "null" : d2Forced.def.defName));

                // Controlled roll for deterministic damaged success (0.10 < ~0.70)
                SetControlledRoll(0.10f);
                hpBeforeRepair = targetStatue.HitPoints;
                hpPeak = hpBeforeRepair;
                hpLastAlive = hpBeforeRepair;

                if (builder1.drafter != null) builder1.drafter.Drafted = false;
                if (builder2.drafter != null) builder2.drafter.Drafted = true;
                if (doctor2.drafter != null) doctor2.drafter.Drafted = true;
                builder1.jobs.EndCurrentJob(JobCondition.InterruptForced, false);
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                if (targetStatue != null && !targetStatue.Destroyed)
                {
                    hpLastAlive = targetStatue.HitPoints;
                    if (hpLastAlive > hpPeak) hpPeak = hpLastAlive;
                }

                if (!b1AutoObserved && builder1.CurJobDef != null && builder1.CurJobDef.defName == AsfrSolidificationRules.RepairStatueJobDefName)
                {
                    b1AutoObserved = true;
                    b1JobId = builder1.CurJob.loadID;
                    Pawn res = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                    Check("C1_Builder1AutoRepairStarted",
                        !builder1.CurJob.playerForced && ReferenceEquals(res, doctor1) && IsCarryingAntidote(doctor1),
                        "b1JobId=" + b1JobId + " playerForced=" + builder1.CurJob.playerForced + " " + DescribeR6Scene(map));

                    // Test Builder2 preemption via ALL 3 entry points: auto, actual right-click menu, stale pre-built job
                    if (builder2.drafter != null) builder2.drafter.Drafted = false;
                    WorkGiverDef repWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_RepairStatueWork", true);
                    Job b2Auto = ((WorkGiver_Scanner)repWg.Worker).JobOnThing(builder2, targetStatue, false);
                    Job b2ForcedWg = ((WorkGiver_Scanner)repWg.Worker).JobOnThing(builder2, targetStatue, true);
                    FloatMenuOption b2MenuOpt = FindPrioritizeRepairMenuOption(builder2, targetStatue);

                    JobDef repDef = DefDatabase<JobDef>.GetNamed(AsfrSolidificationRules.RepairStatueJobDefName, true);
                    Job staleJob = JobMaker.MakeJob(repDef, targetStatue);
                    staleJob.playerForced = true;
                    staleJobId = staleJob.loadID;
                    builder2.jobs.TryTakeOrderedJob(staleJob, JobTag.Misc);
                    bool b2StartedRepair = builder2.CurJobDef != null && builder2.CurJobDef.defName == AsfrSolidificationRules.RepairStatueJobDefName;
                    b2BlockedImmediate = b2Auto == null && b2ForcedWg == null && b2MenuOpt == null && !b2StartedRepair;

                    Pawn resAfterProbe = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                    Check("C1_Builder2AllEntriesBlockedImmediate",
                        b2BlockedImmediate && ReferenceEquals(resAfterProbe, doctor1) && doctor1.jobs.curDriver is JobDriver_UnsealStatue,
                        "b2Auto=" + (b2Auto == null ? "null" : b2Auto.def.defName)
                        + " b2ForcedWg=" + (b2ForcedWg == null ? "null" : b2ForcedWg.def.defName)
                        + " b2Menu=" + (b2MenuOpt == null ? "null" : b2MenuOpt.Label)
                        + " staleJobId=" + staleJobId + " b2Started=" + b2StartedRepair
                        + " " + DescribeR6Scene(map));
                    step = 2;
                    subTick = 0;
                    return;
                }

                if (subTick > 400) { Check("C1_Builder1AutoRepairStarted", false, "Timeout " + DescribeR6Scene(map)); Finish(); }
                return;
            }

            if (step == 2)
            {
                subTick++;
                if (targetStatue != null && !targetStatue.Destroyed)
                {
                    hpLastAlive = targetStatue.HitPoints;
                    if (hpLastAlive > hpPeak) hpPeak = hpLastAlive;
                }

                if (subTick == 15)
                {
                    Pawn res15 = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                    bool b1Repairing15 = builder1.jobs.curDriver is JobDriver_AsfrRepairStatue;
                    bool b2NotRepairing15 = !(builder2.jobs.curDriver is JobDriver_AsfrRepairStatue);
                    bool docIntact15 = doctor1.jobs.curDriver is JobDriver_UnsealStatue && IsCarryingAntidote(doctor1) && ReferenceEquals(res15, doctor1);
                    Check("C1_After15TicksStateIntact",
                        b1Repairing15 && b2NotRepairing15 && docIntact15,
                        "b1JobId=" + b1JobId + " " + DescribeR6Scene(map));
                    step = 3;
                    subTick = 0;
                    return;
                }
                return;
            }

            if (step == 3)
            {
                subTick++;
                if (targetStatue != null && !targetStatue.Destroyed)
                {
                    hpLastAlive = targetStatue.HitPoints;
                    if (hpLastAlive > hpPeak) hpPeak = hpLastAlive;
                }

                if (targetStatue == null || targetStatue.Destroyed)
                {
                    int relCnt = CountSpawnedPawnsWithId(map, origPawnId);
                    Pawn rel = FindSpawnedPawnById(map, origPawnId);
                    int antLeft = CountAntidotesOnMapAndCarried(map);
                    int rolls = GetRollsDrawnCount();
                    string outcome = GetLastOutcome();
                    Check("C1_DamagedSuccessControlledRollVerified",
                        hpPeak > hpBeforeRepair && hpLastAlive < hpMaxObserved
                        && rolls == 1 && outcome == "RiskPassed"
                        && relCnt == 1 && rel != null && AsfrApi.IsRecovering(rel) && antLeft == 1,
                        "controlledRoll=True sample=0.1000 commitHp=" + hpLastAlive + "/" + hpMaxObserved
                        + " hpBefore=" + hpBeforeRepair + " hpPeak=" + hpPeak
                        + " rolls=" + rolls + " outcome=" + outcome
                        + " statue=" + statueIdObserved + " origPawnId=" + origPawnId
                        + " relCnt=" + relCnt + " relId=" + (rel != null ? rel.ThingID : "null")
                        + " recovering=" + (rel != null && AsfrApi.IsRecovering(rel))
                        + " antidotes=2->" + antLeft);
                    Finish();
                    return;
                }

                if (subTick > 4500)
                {
                    Check("C1_DamagedSuccessControlledRollVerified", false, "Timeout " + DescribeR6Scene(map));
                    Finish();
                }
            }
        }

        // =========================================================================
        // ITEM 2: CONTROLLED LEGAL FAILURE AFTER AUTO-REPAIR + SAVE FOR RETRY
        // =========================================================================
        private void TickC2AutoFailSave()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                if (!LoadR6Actors(map)) { Check("C2_ColdLoadPaused", false, "Missing actors " + DescribeR6Scene(map)); Finish(); return; }
                var drv = doctor1.jobs.curDriver as JobDriver_UnsealStatue;
                Pawn res = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                Check("C2_ColdLoadPaused",
                    drv != null && drv.IsPausedForRisk && IsCarryingAntidote(doctor1) && ReferenceEquals(res, doctor1) && CountAntidotesOnMapAndCarried(map) == 2,
                    DescribeR6Scene(map));
                if (drv == null || !drv.IsPausedForRisk) { Finish(); return; }

                // Controlled roll for deterministic legal failure (0.99 >= ~0.71)
                SetControlledRoll(0.99f);
                hpBeforeRepair = targetStatue.HitPoints;
                hpPeak = hpBeforeRepair;
                hpLastAlive = hpBeforeRepair;

                if (builder1.drafter != null) builder1.drafter.Drafted = false;
                if (builder2.drafter != null) builder2.drafter.Drafted = true;
                if (doctor2.drafter != null) doctor2.drafter.Drafted = true;
                builder1.jobs.EndCurrentJob(JobCondition.InterruptForced, false);
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                if (targetStatue != null && !targetStatue.Destroyed)
                {
                    hpLastAlive = targetStatue.HitPoints;
                    if (hpLastAlive > hpPeak) hpPeak = hpLastAlive;
                }

                if (!b1AutoObserved && builder1.CurJobDef != null && builder1.CurJobDef.defName == AsfrSolidificationRules.RepairStatueJobDefName)
                {
                    b1AutoObserved = true;
                    b1JobId = builder1.CurJob.loadID;
                }

                string outcome = GetLastOutcome();
                if (outcome == "RiskFailedConsumedOne")
                {
                    if (builder1.drafter != null) builder1.drafter.Drafted = true;
                    int relCnt = CountSpawnedPawnsWithId(map, origPawnId);
                    int antLeft = CountAntidotesOnMapAndCarried(map);
                    int rolls = GetRollsDrawnCount();
                    Pawn res = targetStatue != null && !targetStatue.Destroyed
                        ? map.reservationManager.FirstRespectedReserver(targetStatue, builder1) : null;
                    Check("C2_LegalFailureConsumedOneShellIntact",
                        b1AutoObserved && hpPeak > hpBeforeRepair && hpLastAlive < hpMaxObserved
                        && rolls == 1 && antLeft == 1
                        && targetStatue != null && !targetStatue.Destroyed && targetStatue.HasInnerPawn
                        && targetStatue.OriginalPawnId == origPawnId && !targetStatue.UnsealDesignated
                        && relCnt == 0,
                        "controlledRoll=True sample=0.9900 commitHp=" + hpLastAlive + "/" + hpMaxObserved
                        + " hpBefore=" + hpBeforeRepair + " hpPeak=" + hpPeak
                        + " rolls=" + rolls + " outcome=" + outcome
                        + " statue=" + statueIdObserved + " origPawnId=" + origPawnId
                        + " relCnt=" + relCnt + " antidotes=2->" + antLeft
                        + " reserver=" + (res != null ? res.ThingID : "null"));
                    step = 2;
                    subTick = 0;
                    return;
                }

                if (targetStatue == null || targetStatue.Destroyed)
                {
                    Check("C2_LegalFailureConsumedOneShellIntact", false, "Unexpected destruction " + DescribeR6Scene(map));
                    Finish();
                    return;
                }

                if (subTick > 4500)
                {
                    Check("C2_LegalFailureConsumedOneShellIntact", false, "Timeout " + DescribeR6Scene(map));
                    Finish();
                }
                return;
            }

            if (step == 2)
            {
                subTick++;
                if (subTick == 30)
                {
                    int rolls = GetRollsDrawnCount();
                    int antLeft = CountAntidotesOnMapAndCarried(map);
                    int relCnt = CountSpawnedPawnsWithId(map, origPawnId);
                    Pawn res = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                    Check("C2_NoDuplicateSettlementAndSave",
                        rolls == 1 && antLeft == 1 && relCnt == 0
                        && !targetStatue.Destroyed && targetStatue.HasInnerPawn && res == null,
                        DescribeR6Scene(map));
                    GameDataSaveLoader.SaveGame("RC2Fix_C_AfterFail");
                    Finish();
                }
            }
        }

        // =========================================================================
        // ITEM 2: RELOAD AFTER LEGAL FAILURE & RETRY TO SUCCESS
        // =========================================================================
        private void TickC2bFailReloadRetry()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                if (!LoadR6Actors(map)) { Check("C2b_ColdLoadAfterFail", false, "Missing actors " + DescribeR6Scene(map)); Finish(); return; }
                Pawn res = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                int antLeft = CountAntidotesOnMapAndCarried(map);
                int relCnt = CountSpawnedPawnsWithId(map, origPawnId);
                Check("C2b_ColdLoadAfterFail",
                    targetStatue != null && !targetStatue.Destroyed && targetStatue.HasInnerPawn
                    && targetStatue.OriginalPawnId == origPawnId && !targetStatue.UnsealDesignated
                    && res == null && antLeft == 1 && relCnt == 0,
                    DescribeR6Scene(map));

                if (builder1.drafter != null) builder1.drafter.Drafted = true;
                if (builder2.drafter != null) builder2.drafter.Drafted = true;
                if (doctor2.drafter != null) doctor2.drafter.Drafted = true;
                if (doctor1.drafter != null) doctor1.drafter.Drafted = false;

                SetControlledRoll(0.10f);
                hpLastAlive = targetStatue.HitPoints;
                targetStatue.GrantCurrentUnsealRiskConsent();
                targetStatue.UnsealDesignated = true;
                WorkGiverDef unsealWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_UnsealStatueWork", true);
                Job retryJob = ((WorkGiver_Scanner)unsealWg.Worker).JobOnThing(doctor1, targetStatue, false);
                bool took = retryJob != null && doctor1.jobs.TryTakeOrderedJob(retryJob, JobTag.Misc);
                Check("C2b_RetryJobDispatched", took,
                    "job=" + (retryJob != null ? retryJob.def.defName + "#" + retryJob.loadID : "null") + " " + DescribeR6Scene(map));
                if (!took) { Finish(); return; }
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                if (targetStatue != null && !targetStatue.Destroyed)
                {
                    hpLastAlive = targetStatue.HitPoints;
                }

                if (targetStatue == null || targetStatue.Destroyed)
                {
                    int relCnt = CountSpawnedPawnsWithId(map, origPawnId);
                    Pawn rel = FindSpawnedPawnById(map, origPawnId);
                    int antLeft = CountAntidotesOnMapAndCarried(map);
                    int rolls = GetRollsDrawnCount();
                    string outcome = GetLastOutcome();
                    Check("C2b_RetrySucceededUnique",
                        rolls == 1 && outcome == "RiskPassed"
                        && relCnt == 1 && rel != null && AsfrApi.IsRecovering(rel) && antLeft == 0,
                        "controlledRoll=True sample=0.1000 commitHp=" + hpLastAlive + "/" + hpMaxObserved
                        + " rolls=" + rolls + " outcome=" + outcome
                        + " relCnt=" + relCnt + " relId=" + (rel != null ? rel.ThingID : "null")
                        + " antidotes=1->" + antLeft);
                    Finish();
                    return;
                }

                if (subTick > 2500)
                {
                    Check("C2b_RetrySucceededUnique", false, "Timeout " + DescribeR6Scene(map));
                    Finish();
                }
            }
        }

        // =========================================================================
        // ITEM 1: BUILDER1 RIGHT-CLICK PRIORITY + BUILDER2 BLOCKED + CANCEL HANDOFF
        // =========================================================================
        private void TickC3ForceHandoff()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                if (!LoadR6Actors(map)) { Check("C3_ColdLoadPaused", false, "Missing actors " + DescribeR6Scene(map)); Finish(); return; }
                var drv = doctor1.jobs.curDriver as JobDriver_UnsealStatue;
                Pawn res = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                Check("C3_ColdLoadPaused",
                    drv != null && drv.IsPausedForRisk && IsCarryingAntidote(doctor1) && ReferenceEquals(res, doctor1) && CountAntidotesOnMapAndCarried(map) == 2,
                    DescribeR6Scene(map));
                if (drv == null || !drv.IsPausedForRisk) { Finish(); return; }

                SetControlledRoll(0.10f);
                hpBeforeRepair = targetStatue.HitPoints;
                hpPeak = hpBeforeRepair;
                hpLastAlive = hpBeforeRepair;

                // Disable auto-Construction on Builder1 and keep Builder2 drafted until Builder1 clicks the menu
                // so neither builder auto-starts before the explicit right-click Prioritize Repair action.
                if (builder1.workSettings != null) builder1.workSettings.SetPriority(WorkTypeDefOf.Construction, 0);
                if (builder1.drafter != null) builder1.drafter.Drafted = false;
                if (builder2.drafter != null) builder2.drafter.Drafted = true;
                if (doctor2.drafter != null) doctor2.drafter.Drafted = true;

                // Builder1 via actual right-click menu
                FloatMenuOption b1Opt = FindPrioritizeRepairMenuOption(builder1, targetStatue);
                bool b1Invoked = false;
                if (b1Opt != null && b1Opt.action != null)
                {
                    b1Opt.action();
                    b1Invoked = builder1.CurJobDef != null && builder1.CurJobDef.defName == AsfrSolidificationRules.RepairStatueJobDefName;
                }
                b1JobId = builder1.CurJob != null ? builder1.CurJob.loadID : -1;
                Pawn resAfterB1 = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                Check("C3_Builder1RightClickPriorityNoSteal",
                    b1Opt != null && b1Invoked && builder1.CurJob.playerForced
                    && ReferenceEquals(resAfterB1, doctor1) && doctor1.jobs.curDriver is JobDriver_UnsealStatue && IsCarryingAntidote(doctor1),
                    "b1JobId=" + b1JobId + " playerForced=" + (builder1.CurJob != null && builder1.CurJob.playerForced) + " " + DescribeR6Scene(map));
                if (builder2.drafter != null) builder2.drafter.Drafted = false;

                // Second doctor excluded
                WorkGiverDef unsWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_UnsealStatueWork", true);
                Job d2Auto = ((WorkGiver_Scanner)unsWg.Worker).JobOnThing(doctor2, targetStatue, false);
                Job d2Forced = ((WorkGiver_Scanner)unsWg.Worker).JobOnThing(doctor2, targetStatue, true);
                Check("C3_SecondDoctorExcluded", d2Auto == null && d2Forced == null, "d2Auto=null d2Forced=null");

                // Builder2 blocked via auto, right-click menu, and stale pre-built job
                WorkGiverDef repWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_RepairStatueWork", true);
                Job b2Auto = ((WorkGiver_Scanner)repWg.Worker).JobOnThing(builder2, targetStatue, false);
                Job b2ForcedWg = ((WorkGiver_Scanner)repWg.Worker).JobOnThing(builder2, targetStatue, true);
                FloatMenuOption b2Menu = FindPrioritizeRepairMenuOption(builder2, targetStatue);
                JobDef repDef = DefDatabase<JobDef>.GetNamed(AsfrSolidificationRules.RepairStatueJobDefName, true);
                Job staleJob = JobMaker.MakeJob(repDef, targetStatue);
                staleJob.playerForced = true;
                staleJobId = staleJob.loadID;
                builder2.jobs.TryTakeOrderedJob(staleJob, JobTag.Misc);
                bool b2Started = builder2.CurJobDef != null && builder2.CurJobDef.defName == AsfrSolidificationRules.RepairStatueJobDefName;
                Pawn resAfterB2 = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                Check("C3_Builder2BlockedWhileB1Priority",
                    b2Auto == null && b2ForcedWg == null && b2Menu == null && !b2Started
                    && ReferenceEquals(resAfterB2, doctor1) && doctor1.jobs.curDriver is JobDriver_UnsealStatue,
                    "b2Auto=" + (b2Auto == null ? "null" : b2Auto.def.defName)
                    + " b2ForcedWg=" + (b2ForcedWg == null ? "null" : b2ForcedWg.def.defName)
                    + " b2Menu=" + (b2Menu == null ? "null" : b2Menu.Label)
                    + " staleJobId=" + staleJobId + " b2Started=" + b2Started
                    + " " + DescribeR6Scene(map));

                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                if (targetStatue != null && !targetStatue.Destroyed)
                {
                    hpLastAlive = targetStatue.HitPoints;
                    if (hpLastAlive > hpPeak) hpPeak = hpLastAlive;
                }

                if (subTick == 15)
                {
                    Pawn res15 = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                    Check("C3_B1PriorityAfter15TicksIntact",
                        builder1.jobs.curDriver is JobDriver_AsfrRepairStatue
                        && !(builder2.jobs.curDriver is JobDriver_AsfrRepairStatue)
                        && doctor1.jobs.curDriver is JobDriver_UnsealStatue
                        && IsCarryingAntidote(doctor1)
                        && ReferenceEquals(res15, doctor1),
                        "b1JobId=" + b1JobId + " " + DescribeR6Scene(map));

                    // Cancel Builder1 repair and draft Builder1 so Builder2 can take over
                    builder1.jobs.EndCurrentJob(JobCondition.InterruptForced, false);
                    if (builder1.drafter != null) builder1.drafter.Drafted = true;
                    step = 2;
                    subTick = 0;
                    return;
                }
                return;
            }

            if (step == 2)
            {
                subTick++;
                if (subTick == 2)
                {
                    FloatMenuOption b2TakeoverOpt = FindPrioritizeRepairMenuOption(builder2, targetStatue);
                    bool b2Took = false;
                    if (b2TakeoverOpt != null && b2TakeoverOpt.action != null)
                    {
                        b2TakeoverOpt.action();
                        b2Took = builder2.CurJobDef != null && builder2.CurJobDef.defName == AsfrSolidificationRules.RepairStatueJobDefName;
                    }
                    b2JobId = builder2.CurJob != null ? builder2.CurJob.loadID : -1;
                    Pawn resTakeover = map.reservationManager.FirstRespectedReserver(targetStatue, builder2);
                    Check("C3_Builder2HandoffAfterB1Cancel",
                        b2TakeoverOpt != null && b2Took
                        && !(builder1.jobs.curDriver is JobDriver_AsfrRepairStatue)
                        && doctor1.jobs.curDriver is JobDriver_UnsealStatue
                        && IsCarryingAntidote(doctor1)
                        && ReferenceEquals(resTakeover, doctor1),
                        "b2JobId=" + b2JobId + " " + DescribeR6Scene(map));
                    step = 3;
                    subTick = 0;
                    return;
                }
                return;
            }

            if (step == 3)
            {
                subTick++;
                if (targetStatue != null && !targetStatue.Destroyed)
                {
                    hpLastAlive = targetStatue.HitPoints;
                    if (hpLastAlive > hpPeak) hpPeak = hpLastAlive;
                }

                if (subTick == 15)
                {
                    Pawn res15 = map.reservationManager.FirstRespectedReserver(targetStatue, builder2);
                    Check("C3_Builder2HandoffAfter15TicksIntact",
                        builder2.jobs.curDriver is JobDriver_AsfrRepairStatue
                        && doctor1.jobs.curDriver is JobDriver_UnsealStatue
                        && IsCarryingAntidote(doctor1)
                        && ReferenceEquals(res15, doctor1),
                        "b2JobId=" + b2JobId + " " + DescribeR6Scene(map));
                    step = 4;
                    subTick = 0;
                    return;
                }
                return;
            }

            if (step == 4)
            {
                subTick++;
                if (targetStatue != null && !targetStatue.Destroyed)
                {
                    hpLastAlive = targetStatue.HitPoints;
                    if (hpLastAlive > hpPeak) hpPeak = hpLastAlive;
                }

                if (targetStatue == null || targetStatue.Destroyed)
                {
                    int relCnt = CountSpawnedPawnsWithId(map, origPawnId);
                    Pawn rel = FindSpawnedPawnById(map, origPawnId);
                    int antLeft = CountAntidotesOnMapAndCarried(map);
                    Check("C3_HandoffCompletedUnsealUnique",
                        hpPeak > hpBeforeRepair && relCnt == 1 && rel != null && AsfrApi.IsRecovering(rel) && antLeft == 1,
                        "controlledRoll=True sample=0.1000 b1JobId=" + b1JobId + " b2JobId=" + b2JobId
                        + " hpBefore=" + hpBeforeRepair + " hpFinal=" + hpLastAlive + " hpPeak=" + hpPeak
                        + " relCnt=" + relCnt + " antidotes=2->" + antLeft);
                    Finish();
                    return;
                }

                if (subTick > 4500)
                {
                    Check("C3_HandoffCompletedUnsealUnique", false, "Timeout " + DescribeR6Scene(map));
                    Finish();
                }
            }
        }

        // =========================================================================
        // ITEM 2: CANCEL ZERO-COST CONTROL + NORMAL REPAIR + FULL-HP NO-ROLL CONTROL
        // =========================================================================
        private void TickC4CancelFullNoRoll()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                if (!LoadR6Actors(map)) { Check("C4_ColdLoadPaused", false, "Missing actors " + DescribeR6Scene(map)); Finish(); return; }
                if (builder1.drafter != null) builder1.drafter.Drafted = true;
                if (builder2.drafter != null) builder2.drafter.Drafted = true;
                if (doctor2.drafter != null) doctor2.drafter.Drafted = true;
                targetStatue.CancelUnsealOrderAndConsent();
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                if (!(doctor1.jobs.curDriver is JobDriver_UnsealStatue) && subTick >= 5)
                {
                    Pawn res = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                    Check("C4_CancelZeroAntidoteCostAndRelease",
                        res == null && CountAntidotesOnMapAndCarried(map) == 2 && targetStatue.HasInnerPawn,
                        DescribeR6Scene(map));

                    // Keep doctors drafted while Builder1 performs normal uncontested repair to 100% HP
                    if (doctor1.drafter != null) doctor1.drafter.Drafted = true;
                    if (builder1.drafter != null) builder1.drafter.Drafted = false;
                    if (builder2.drafter != null) builder2.drafter.Drafted = false;
                    FloatMenuOption b1Opt = FindPrioritizeRepairMenuOption(builder1, targetStatue);
                    bool started = false;
                    if (b1Opt != null && b1Opt.action != null)
                    {
                        b1Opt.action();
                        started = builder1.CurJobDef != null && builder1.CurJobDef.defName == AsfrSolidificationRules.RepairStatueJobDefName;
                    }

                    // Normal uncontested repair should also exclude Builder2
                    FloatMenuOption b2Menu = FindPrioritizeRepairMenuOption(builder2, targetStatue);
                    WorkGiverDef repWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_RepairStatueWork", true);
                    Job b2Auto = ((WorkGiver_Scanner)repWg.Worker).JobOnThing(builder2, targetStatue, false);
                    Pawn resNormal = map.reservationManager.FirstRespectedReserver(targetStatue, builder2);
                    Check("C4_NormalRepairReservedByB1AndBlocksB2",
                        started && ReferenceEquals(resNormal, builder1) && b2Menu == null && b2Auto == null,
                        "reserver=" + (resNormal != null ? resNormal.ThingID : "null") + " b2Menu=" + (b2Menu == null ? "null" : b2Menu.Label) + " " + DescribeR6Scene(map));
                    step = 2;
                    subTick = 0;
                    return;
                }

                if (subTick > 100) { Check("C4_CancelZeroAntidoteCostAndRelease", false, "Timeout " + DescribeR6Scene(map)); Finish(); }
                return;
            }

            if (step == 2)
            {
                subTick++;
                if (targetStatue.HitPoints >= targetStatue.EffectiveMaxHitPoints)
                {
                    hpLastAlive = targetStatue.HitPoints;
                    // Deliberately set UnitRollHook to 0.99f: full-HP shell MUST NOT draw a roll!
                    ResetRiskTestState();
                    SetControlledRoll(0.99f);
                    if (doctor1.drafter != null) doctor1.drafter.Drafted = false;
                    targetStatue.UnsealDesignated = true;
                    WorkGiverDef unsealWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_UnsealStatueWork", true);
                    Job fullJob = ((WorkGiver_Scanner)unsealWg.Worker).JobOnThing(doctor1, targetStatue, false);
                    bool took = fullJob != null && doctor1.jobs.TryTakeOrderedJob(fullJob, JobTag.Misc);
                    Check("C4_FullHpRepairReachedAndUnsealDispatched",
                        targetStatue.HitPoints == targetStatue.EffectiveMaxHitPoints && took,
                        "hp=" + targetStatue.HitPoints + "/" + targetStatue.EffectiveMaxHitPoints + " " + DescribeR6Scene(map));
                    step = 3;
                    subTick = 0;
                    return;
                }

                if (subTick > 6000) { Check("C4_FullHpRepairReachedAndUnsealDispatched", false, "Timeout " + DescribeR6Scene(map)); Finish(); }
                return;
            }

            if (step == 3)
            {
                subTick++;
                if (targetStatue != null && !targetStatue.Destroyed)
                {
                    hpLastAlive = targetStatue.HitPoints;
                }

                if (targetStatue == null || targetStatue.Destroyed)
                {
                    int relCnt = CountSpawnedPawnsWithId(map, origPawnId);
                    Pawn rel = FindSpawnedPawnById(map, origPawnId);
                    int antLeft = CountAntidotesOnMapAndCarried(map);
                    int rolls = GetRollsDrawnCount();
                    Check("C4_FullHpZeroRollGuaranteedSuccess",
                        hpLastAlive == hpMaxObserved && rolls == 0
                        && relCnt == 1 && rel != null && AsfrApi.IsRecovering(rel) && antLeft == 1,
                        "controlledRoll=True trapSample=0.9900 commitHp=" + hpLastAlive + "/" + hpMaxObserved
                        + " rolls=" + rolls + " relCnt=" + relCnt + " antidotes=2->" + antLeft);
                    Finish();
                    return;
                }

                if (subTick > 2500) { Check("C4_FullHpZeroRollGuaranteedSuccess", false, "Timeout " + DescribeR6Scene(map)); Finish(); }
            }
        }

        // =========================================================================
        // ITEM 3: SINGLE-THROW GRENADE COOLDOWN MID/POST VS VANILLA DOOMSDAY ROCKET
        // =========================================================================
        private void SetupSingleThrowArena(Map map, string defName, int targetOffsetX, string nick)
        {
            IntVec3 center = FindOpenCell(map, 14);
            IntVec3 shooterPos = center + new IntVec3(-8, 0, 0);
            throwTargetCell = shooterPos + new IntVec3(targetOffsetX, 0, 0);
            moveTargetCell = shooterPos + new IntVec3(0, 0, 3);
            ClearArena(map, shooterPos, 5);
            ClearArena(map, throwTargetCell, 5);
            foreach (IntVec3 cell in GenSight.PointsOnLineOfSight(shooterPos, throwTargetCell))
            {
                ClearArena(map, cell, 2);
            }
            ClearArena(map, moveTargetCell, 2);

            thrower = SpawnCapableHuman(map, shooterPos, 28f, nick, WorkTags.Violent, Faction.OfPlayer);
            if (thrower.drafter != null) thrower.drafter.Drafted = true;
            if (thrower.equipment.Primary != null) thrower.equipment.DestroyEquipment(thrower.equipment.Primary);

            ThingDef weaponDef = DefDatabase<ThingDef>.GetNamed(defName, true);
            ThingWithComps weapon = (ThingWithComps)ThingMaker.MakeThing(weaponDef);
            equippedWeaponId = weapon.ThingID;
            thrower.equipment.AddEquipment(weapon);

            Verb verb = thrower.equipment.PrimaryEq.PrimaryVerb;
            verb.OrderForceTarget(new LocalTargetInfo(throwTargetCell));
            if (thrower.CurJob != null && thrower.CurJobDef == JobDefOf.AttackStatic)
            {
                thrower.CurJob.maxNumStaticAttacks = 1;
            }
            LogLine("SINGLE_THROW_ORDER nick=" + nick + " pawn=" + thrower.ThingID + " weapon=" + equippedWeaponId + " target=" + throwTargetCell);
        }

        private void TickG1ModCooldownSave()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                SetupSingleThrowArena(map, AsfrSolidificationRules.GrenadeDefName, 8, "FixGrenMid");
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                var cd = thrower.stances != null ? thrower.stances.curStance as Stance_Cooldown : null;
                if (thrower.equipment.Primary != null && thrower.equipment.Primary.ThingID == equippedWeaponId && cd != null && cd.ticksLeft > 40)
                {
                    Check("G1_ReusableThrowKeptEquipmentInCooldown", true,
                        "pawn=" + thrower.ThingID + " weapon=" + equippedWeaponId
                        + " retained=True stance=" + cd.GetType().Name + " ticksLeft=" + cd.ticksLeft
                        + " verbRef=" + (cd.verb != null ? cd.verb.GetUniqueLoadID() : "null"));
                    WriteMeta("RC2Fix_G1_PawnId", thrower.ThingID);
                    WriteMeta("RC2Fix_G1_WeaponId", equippedWeaponId);
                    WriteMeta("RC2Fix_G1_MoveX", moveTargetCell.x.ToString(CultureInfo.InvariantCulture));
                    WriteMeta("RC2Fix_G1_MoveZ", moveTargetCell.z.ToString(CultureInfo.InvariantCulture));
                    WriteMeta("RC2Fix_G1_TargetX", throwTargetCell.x.ToString(CultureInfo.InvariantCulture));
                    WriteMeta("RC2Fix_G1_TargetZ", throwTargetCell.z.ToString(CultureInfo.InvariantCulture));
                    GameDataSaveLoader.SaveGame("RC2Fix_G1_Mid");
                    Finish();
                    return;
                }

                if (subTick > 400)
                {
                    Check("G1_ReusableThrowKeptEquipmentInCooldown", false, "Timeout primary=" + (thrower.equipment.Primary != null ? thrower.equipment.Primary.ThingID : "null")
                        + " stance=" + (thrower.stances.curStance != null ? thrower.stances.curStance.GetType().Name : "null"));
                    Finish();
                }
            }
        }

        private void TickG1ModCooldownLoad()
        {
            RunPostLoadCooldownControl("G1", "RC2Fix_G1_PawnId", "FixGrenMid", "RC2Fix_G1_MoveX", "RC2Fix_G1_MoveZ", "RC2Fix_G1_TargetX", "RC2Fix_G1_TargetZ", true, "RC2Fix_G1_Post", true);
        }

        private void TickG1ModPostLoad()
        {
            Map map = Find.CurrentMap;
            string pawnId = ReadMeta("RC2Fix_G1_PawnId");
            thrower = FindColonistByIdOrNick(map, pawnId, "FixGrenMid");
            string stanceName = thrower != null && thrower.stances != null && thrower.stances.curStance != null
                ? thrower.stances.curStance.GetType().Name : "null";
            Check("G1_SecondSaveReloadClean",
                thrower != null && !thrower.Dead && !(thrower.stances.curStance is Stance_Cooldown),
                "pawn=" + (thrower != null ? thrower.ThingID : "null") + " stance=" + stanceName
                + " primary=" + (thrower != null && thrower.equipment.Primary != null ? thrower.equipment.Primary.ThingID : "null"));
            Finish();
        }

        private void TickG2ModPostCoolSave()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                SetupSingleThrowArena(map, AsfrSolidificationRules.GrenadeDefName, 8, "FixGrenPostCool");
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                var cd = thrower.stances != null ? thrower.stances.curStance as Stance_Cooldown : null;
                if (thrower.equipment.Primary != null && thrower.equipment.Primary.ThingID == equippedWeaponId && cd != null)
                {
                    initialCooldownTicks = cd.ticksLeft;
                    step = 2;
                    subTick = 0;
                    return;
                }

                if (subTick > 400) { Check("G2_EnterCooldown", false, "Timeout waiting for throw"); Finish(); }
                return;
            }

            if (step == 2)
            {
                subTick++;
                if (!(thrower.stances.curStance is Stance_Cooldown))
                {
                    Check("G2_CooldownEndedEquipmentRetainedBeforeSave",
                        thrower.equipment.Primary != null && thrower.equipment.Primary.ThingID == equippedWeaponId,
                        "pawn=" + thrower.ThingID + " weapon=" + equippedWeaponId
                        + " initialCd=" + initialCooldownTicks + " stance=" + thrower.stances.curStance.GetType().Name);
                    WriteMeta("RC2Fix_G2_PawnId", thrower.ThingID);
                    WriteMeta("RC2Fix_G2_WeaponId", equippedWeaponId);
                    WriteMeta("RC2Fix_G2_MoveX", moveTargetCell.x.ToString(CultureInfo.InvariantCulture));
                    WriteMeta("RC2Fix_G2_MoveZ", moveTargetCell.z.ToString(CultureInfo.InvariantCulture));
                    WriteMeta("RC2Fix_G2_TargetX", throwTargetCell.x.ToString(CultureInfo.InvariantCulture));
                    WriteMeta("RC2Fix_G2_TargetZ", throwTargetCell.z.ToString(CultureInfo.InvariantCulture));
                    GameDataSaveLoader.SaveGame("RC2Fix_G2_PostCool");
                    Finish();
                    return;
                }

                if (subTick > 500) { Check("G2_CooldownEndedEquipmentRetainedBeforeSave", false, "Timeout waiting for cooldown end"); Finish(); }
            }
        }

        private void TickG2ModPostCoolLoad()
        {
            RunPostLoadCooldownControl("G2", "RC2Fix_G2_PawnId", "FixGrenPostCool", "RC2Fix_G2_MoveX", "RC2Fix_G2_MoveZ", "RC2Fix_G2_TargetX", "RC2Fix_G2_TargetZ", false, "RC2Fix_G2_Post", true);
        }

        private void TickG3VanillaCooldownSave()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                SetupSingleThrowArena(map, "Gun_DoomsdayRocket", 18, "FixVanillaMid");
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                var cd = thrower.stances != null ? thrower.stances.curStance as Stance_Cooldown : null;
                if (thrower.equipment.Primary == null && cd != null && cd.ticksLeft > 40)
                {
                    Check("G3_VanillaSingleShotConsumedInCooldown", true,
                        "pawn=" + thrower.ThingID + " weapon=" + equippedWeaponId
                        + " stance=" + cd.GetType().Name + " ticksLeft=" + cd.ticksLeft
                        + " verbRef=" + (cd.verb != null ? cd.verb.GetUniqueLoadID() : "null"));
                    WriteMeta("RC2Fix_G3_PawnId", thrower.ThingID);
                    WriteMeta("RC2Fix_G3_MoveX", moveTargetCell.x.ToString(CultureInfo.InvariantCulture));
                    WriteMeta("RC2Fix_G3_MoveZ", moveTargetCell.z.ToString(CultureInfo.InvariantCulture));
                    WriteMeta("RC2Fix_G3_TargetX", throwTargetCell.x.ToString(CultureInfo.InvariantCulture));
                    WriteMeta("RC2Fix_G3_TargetZ", throwTargetCell.z.ToString(CultureInfo.InvariantCulture));
                    GameDataSaveLoader.SaveGame("RC2Fix_G3_VanillaMid");
                    Finish();
                    return;
                }

                if (subTick > 600)
                {
                    Check("G3_VanillaSingleShotConsumedInCooldown", false, "Timeout primary=" + (thrower.equipment.Primary != null ? thrower.equipment.Primary.ThingID : "null")
                        + " stance=" + (thrower.stances.curStance != null ? thrower.stances.curStance.GetType().Name : "null"));
                    Finish();
                }
            }
        }

        private void TickG3VanillaCooldownLoad()
        {
            RunPostLoadCooldownControl("G3", "RC2Fix_G3_PawnId", "FixVanillaMid", "RC2Fix_G3_MoveX", "RC2Fix_G3_MoveZ", "RC2Fix_G3_TargetX", "RC2Fix_G3_TargetZ", true, "RC2Fix_G3_VanillaPost", false);
        }

        private void RunPostLoadCooldownControl(
            string tag,
            string pawnIdMeta,
            string nick,
            string moveXMeta,
            string moveZMeta,
            string targetXMeta,
            string targetZMeta,
            bool expectCooldownAtLoad,
            string postSaveName,
            bool isReusableModGrenade)
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                string pawnId = ReadMeta(pawnIdMeta);
                thrower = FindColonistByIdOrNick(map, pawnId, nick);
                moveTargetCell = new IntVec3(int.Parse(ReadMeta(moveXMeta), CultureInfo.InvariantCulture), 0, int.Parse(ReadMeta(moveZMeta), CultureInfo.InvariantCulture));
                throwTargetCell = new IntVec3(int.Parse(ReadMeta(targetXMeta), CultureInfo.InvariantCulture), 0, int.Parse(ReadMeta(targetZMeta), CultureInfo.InvariantCulture));

                var cd = thrower != null && thrower.stances != null ? thrower.stances.curStance as Stance_Cooldown : null;
                bool equipOk = isReusableModGrenade
                    ? (thrower != null && thrower.equipment.Primary != null && thrower.equipment.Primary.def.defName == AsfrSolidificationRules.GrenadeDefName)
                    : (thrower != null && thrower.equipment.Primary == null);
                bool stanceOk = expectCooldownAtLoad
                    ? (cd != null && cd.ticksLeft > 0 && (!isReusableModGrenade || cd.verb != null))
                    : (cd == null);
                Check(tag + "_LoadedState", equipOk && stanceOk,
                    "pawn=" + (thrower != null ? thrower.ThingID : "null")
                    + " primary=" + (thrower != null && thrower.equipment.Primary != null ? thrower.equipment.Primary.ThingID : "null")
                    + " stance=" + (thrower != null && thrower.stances.curStance != null ? thrower.stances.curStance.GetType().Name : "null")
                    + " ticksLeft=" + (cd != null ? cd.ticksLeft : 0)
                    + " verbNull=" + (cd != null && cd.verb == null));
                if (thrower == null) { Finish(); return; }
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                if (!(thrower.stances.curStance is Stance_Cooldown))
                {
                    if (thrower.drafter != null) thrower.drafter.Drafted = true;
                    Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, moveTargetCell);
                    bool tookMove = thrower.jobs.TryTakeOrderedJob(gotoJob, JobTag.Misc);
                    Check(tag + "_CooldownEndedAndMoveOrdered", tookMove, "elapsed=" + subTick + " dest=" + moveTargetCell);
                    step = 2;
                    subTick = 0;
                    return;
                }

                if (subTick > 500) { Check(tag + "_CooldownEndedAndMoveOrdered", false, "Timeout waiting for cooldown to expire"); Finish(); }
                return;
            }

            if (step == 2)
            {
                subTick++;
                if (thrower.Position == moveTargetCell)
                {
                    if (isReusableModGrenade)
                    {
                        // Reuse the SAME equipped petrifying grenade for a 2nd throw (multi-throw + cooldown)
                        equippedWeaponId = thrower.equipment.Primary.ThingID;
                        Verb gv = thrower.equipment.PrimaryEq.PrimaryVerb;
                        gv.OrderForceTarget(new LocalTargetInfo(throwTargetCell));
                        if (thrower.CurJob != null && thrower.CurJobDef == JobDefOf.AttackStatic) thrower.CurJob.maxNumStaticAttacks = 1;
                        secondThrowStartTick = Find.TickManager.TicksGame;
                        Check(tag + "_MovedAndOrderedSecondThrowSameWeapon",
                            thrower.equipment.Primary != null && thrower.equipment.Primary.ThingID == equippedWeaponId,
                            "pos=" + thrower.Position + " primary=" + equippedWeaponId);
                        step = 3;
                        subTick = 0;
                        return;
                    }

                    ThingDef pistolDef = DefDatabase<ThingDef>.GetNamed("Gun_Autopistol", true);
                    ThingWithComps gun = (ThingWithComps)ThingMaker.MakeThing(pistolDef);
                    thrower.equipment.AddEquipment(gun);
                    Verb v = thrower.equipment.PrimaryEq.PrimaryVerb;
                    v.OrderForceTarget(new LocalTargetInfo(throwTargetCell));
                    if (thrower.CurJob != null && thrower.CurJobDef == JobDefOf.AttackStatic) thrower.CurJob.maxNumStaticAttacks = 1;
                    Check(tag + "_MovedAndReequippedPistol",
                        thrower.equipment.Primary != null && thrower.equipment.Primary.def == pistolDef,
                        "pos=" + thrower.Position + " primary=" + (thrower.equipment.Primary != null ? thrower.equipment.Primary.ThingID : "null"));
                    step = 3;
                    subTick = 0;
                    return;
                }

                if (subTick > 400) { Check(tag + "_Moved", false, "Timeout moving pos=" + thrower.Position); Finish(); }
                return;
            }

            if (step == 3)
            {
                subTick++;
                if (thrower.stances.curStance is Stance_Cooldown)
                {
                    if (isReusableModGrenade)
                    {
                        Check(tag + "_SecondThrowCooldownAndWeaponRetained",
                            thrower.equipment.Primary != null && thrower.equipment.Primary.ThingID == equippedWeaponId,
                            "tick=" + Find.TickManager.TicksGame + " primary=" + (thrower.equipment.Primary != null ? thrower.equipment.Primary.ThingID : "null"));
                    }
                    else
                    {
                        Check(tag + "_PistolAttackFired", true, "tick=" + Find.TickManager.TicksGame + " pistolIntact=" + (thrower.equipment.Primary != null));
                    }
                    step = 4;
                    subTick = 0;
                    return;
                }

                if (subTick > 400) { Check(tag + "_SecondAttackCooldown", false, "Timeout waiting for cooldown"); Finish(); }
                return;
            }

            if (step == 4)
            {
                subTick++;
                if (thrower.stances.curStance is Stance_Cooldown) return;

                if (isReusableModGrenade)
                {
                    // Swap to Gun_Autopistol, fire once, then save cleanly
                    ThingDef pistolDef = DefDatabase<ThingDef>.GetNamed("Gun_Autopistol", true);
                    if (thrower.equipment.Primary != null) thrower.equipment.DestroyEquipment(thrower.equipment.Primary);
                    ThingWithComps gun = (ThingWithComps)ThingMaker.MakeThing(pistolDef);
                    thrower.equipment.AddEquipment(gun);
                    Verb pv = thrower.equipment.PrimaryEq.PrimaryVerb;
                    pv.OrderForceTarget(new LocalTargetInfo(throwTargetCell));
                    if (thrower.CurJob != null && thrower.CurJobDef == JobDefOf.AttackStatic) thrower.CurJob.maxNumStaticAttacks = 1;
                    step = 5;
                    subTick = 0;
                    return;
                }

                GameDataSaveLoader.SaveGame(postSaveName);
                Check(tag + "_PostActionSaveCreated", true, "save=" + postSaveName);
                Finish();
                return;
            }

            if (step == 5)
            {
                subTick++;
                if (subTick > 10 && !(thrower.stances.curStance is Stance_Cooldown) && !(thrower.stances.curStance is Stance_Warmup))
                {
                    Check(tag + "_SwapPistolFiredAndPostSave",
                        thrower.equipment.Primary != null && thrower.equipment.Primary.def.defName == "Gun_Autopistol",
                        "primary=" + (thrower.equipment.Primary != null ? thrower.equipment.Primary.ThingID : "null") + " save=" + postSaveName);
                    GameDataSaveLoader.SaveGame(postSaveName);
                    Finish();
                    return;
                }

                if (subTick > 800) { Check(tag + "_SwapPistolFiredAndPostSave", false, "Timeout waiting for pistol swap fire"); Finish(); }
            }
        }

        // =========================================================================
        // SHARED HELPERS
        // =========================================================================
        private bool LoadR6Actors(Map map)
        {
            string idStr = ReadMeta("RC2Fix_C_OrigPawnId");
            if (string.IsNullOrEmpty(idStr)) return false;
            origPawnId = int.Parse(idStr, CultureInfo.InvariantCulture);
            targetStatue = FindStatueForOriginal(map, origPawnId);
            statueIdObserved = targetStatue != null ? targetStatue.ThingID : ReadMeta("RC2Fix_C_StatueId");
            hpMaxObserved = targetStatue != null ? targetStatue.EffectiveMaxHitPoints : 1500;
            doctor1 = FindColonistByIdOrNick(map, null, "FixDoc1");
            doctor2 = FindColonistByIdOrNick(map, null, "FixDoc2");
            builder1 = FindColonistByIdOrNick(map, null, "FixBuilder1");
            builder2 = FindColonistByIdOrNick(map, null, "FixBuilder2");
            return targetStatue != null && doctor1 != null && doctor2 != null && builder1 != null && builder2 != null;
        }

        private static bool IsCarryingAntidote(Pawn p)
        {
            return p != null
                && p.carryTracker != null
                && p.carryTracker.CarriedThing != null
                && p.carryTracker.CarriedThing.def.defName == AsfrSolidificationRules.AntidoteItemDefName;
        }

        private static FloatMenuOption FindPrioritizeRepairMenuOption(Pawn worker, Thing_AsfrLivingStatue statue)
        {
            if (worker == null || statue == null) return null;
            string expectedLabel = MindExpansionText.T("MEASFR_Float_PrioritizeRepairStatue", statue.LabelShort);
            foreach (FloatMenuOption opt in statue.GetFloatMenuOptions(worker))
            {
                if (opt != null && opt.action != null && opt.Label == expectedLabel)
                {
                    return opt;
                }
            }
            return null;
        }

        private static Pawn SpawnHumanWithFaction(Map map, IntVec3 cell, float bioAge, string nick, Faction faction)
        {
            PawnKindDef kind = faction == Faction.OfPlayer ? PawnKindDefOf.Colonist : PawnKindDefOf.Pirate;
            var req = new PawnGenerationRequest(
                kind, faction, PawnGenerationContext.NonPlayer,
                fixedBiologicalAge: bioAge, fixedChronologicalAge: bioAge,
                allowAddictions: false, forceGenerateNewPawn: true, canGeneratePawnRelations: false, allowFood: false);
            Pawn p = PawnGenerator.GeneratePawn(req);
            p.Name = new NameTriple(nick, nick, "Fix");
            GenSpawn.Spawn(p, cell, map);
            return p;
        }

        private static Pawn SpawnCapableHuman(Map map, IntVec3 cell, float bioAge, string nick, WorkTags requiredTag, Faction faction)
        {
            for (int i = 0; i < 12; i++)
            {
                Pawn p = SpawnHumanWithFaction(map, cell, bioAge, nick, faction);
                if (!p.WorkTagIsDisabled(requiredTag)) return p;
                p.Destroy(DestroyMode.Vanish);
            }
            return SpawnHumanWithFaction(map, cell, bioAge, nick, faction);
        }

        private static void ConfigureOnlyWork(Pawn p, WorkTypeDef wt, SkillDef skill, int level)
        {
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitialize();
                foreach (WorkTypeDef d in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                {
                    p.workSettings.SetPriority(d, 0);
                }
                p.workSettings.SetPriority(wt, 1);
            }
            if (p.skills != null)
            {
                SkillRecord rec = p.skills.GetSkill(skill);
                if (rec != null) rec.Level = level;
            }
        }

        private static IntVec3 FindOpenCell(Map map, int radius)
        {
            IntVec3 center = map.Center;
            for (int r = 0; r < 60; r += 3)
            {
                foreach (IntVec3 c in GenRadial.RadialCellsAround(center, r, true))
                {
                    if (!c.InBounds(map) || c.x < radius + 4 || c.z < radius + 4 || c.x >= map.Size.x - radius - 4 || c.z >= map.Size.z - radius - 4)
                    {
                        continue;
                    }
                    bool ok = true;
                    for (int dx = -radius; dx <= radius && ok; dx += 2)
                    {
                        for (int dz = -radius; dz <= radius; dz += 2)
                        {
                            IntVec3 p = new IntVec3(c.x + dx, 0, c.z + dz);
                            if (!p.Standable(map) || p.Roofed(map)) { ok = false; break; }
                        }
                    }
                    if (ok) return c;
                }
            }
            return center;
        }

        private static void ClearArena(Map map, IntVec3 center, int radius)
        {
            foreach (IntVec3 c in GenRadial.RadialCellsAround(center, radius, true))
            {
                if (!c.InBounds(map)) continue;
                List<Thing> things = new List<Thing>(c.GetThingList(map));
                foreach (Thing t in things)
                {
                    if (t is Pawn) continue;
                    if (t.def.destroyable) t.Destroy(DestroyMode.Vanish);
                }
            }
        }

        private static Thing_AsfrLivingStatue FindStatueForOriginal(Map map, int originalId)
        {
            IReadOnlyList<Thing_AsfrLivingStatue> list = Thing_AsfrLivingStatue.GetStatuesOnMap(map);
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && list[i].OriginalPawnId == originalId) return list[i];
            }
            return null;
        }

        private static int CountSpawnedPawnsWithId(Map map, int pawnId)
        {
            int c = 0;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p != null && p.thingIDNumber == pawnId) c++;
            }
            return c;
        }

        private static Pawn FindSpawnedPawnById(Map map, int pawnId)
        {
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p != null && p.thingIDNumber == pawnId) return p;
            }
            return null;
        }

        private static Pawn FindColonistByIdOrNick(Map map, string thingId, string nick)
        {
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p == null) continue;
                if (!string.IsNullOrEmpty(thingId) && p.ThingID == thingId) return p;
                if (!string.IsNullOrEmpty(nick) && p.Name is NameTriple nt && nt.Nick == nick) return p;
            }
            return null;
        }

        private static int CountAntidotesOnMapAndCarried(Map map)
        {
            int total = 0;
            ThingDef antDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.AntidoteItemDefName);
            if (antDef == null) return 0;
            foreach (Thing t in map.listerThings.ThingsOfDef(antDef))
            {
                if (t != null && !t.Destroyed) total += t.stackCount;
            }
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p != null && p.carryTracker != null && p.carryTracker.CarriedThing != null && p.carryTracker.CarriedThing.def == antDef)
                {
                    total += p.carryTracker.CarriedThing.stackCount;
                }
            }
            return total;
        }

        private static int CountThingsOfDefOnMap(Map map, string defName)
        {
            ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (d == null) return 0;
            int total = 0;
            foreach (Thing t in map.listerThings.ThingsOfDef(d))
            {
                if (t != null && !t.Destroyed) total += t.stackCount;
            }
            return total;
        }

        private void WriteMeta(string key, string value)
        {
            if (string.IsNullOrEmpty(AsfrRc2FixBootstrap.OutDir)) return;
            Directory.CreateDirectory(AsfrRc2FixBootstrap.OutDir);
            File.WriteAllText(Path.Combine(AsfrRc2FixBootstrap.OutDir, key + ".txt"), value ?? string.Empty, Encoding.UTF8);
        }

        private string ReadMeta(string key)
        {
            if (string.IsNullOrEmpty(AsfrRc2FixBootstrap.OutDir)) return string.Empty;
            string path = Path.Combine(AsfrRc2FixBootstrap.OutDir, key + ".txt");
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8).Trim() : string.Empty;
        }

        private void LogAssemblyFingerprints()
        {
            string[] names = { "0Harmony", "MindExpansion.Core", "MindExpansion.ASFR", "ASFR.Smoke" };
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = asm.GetName().Name;
                if (Array.IndexOf(names, n) < 0) continue;
                string loc = string.Empty;
                string sha = "unknown";
                try
                {
                    loc = asm.Location;
                    if (!string.IsNullOrEmpty(loc) && File.Exists(loc))
                    {
                        using (var fs = File.OpenRead(loc))
                        using (var h = SHA256.Create())
                        {
                            sha = BitConverter.ToString(h.ComputeHash(fs)).Replace("-", string.Empty);
                        }
                    }
                }
                catch { }
                LogLine("ASM name=" + n + " ver=" + asm.GetName().Version + " sha256=" + sha + " path=" + loc);
            }
        }

        private void Check(string id, bool ok, string detail)
        {
            if (ok) passed++; else failed++;
            LogLine((ok ? "[PASS] " : "[FAIL] ") + id + " | " + detail);
        }

        private void LogLine(string line)
        {
            lines.Add(line);
            Log.Message("[RC2FIX] " + line);
        }

        private void Finish()
        {
            if (finished) return;
            finished = true;

            // ALWAYS restore UnitRollHook to null on exit!
            try { SetControlledRoll(null); } catch { }

            string summary = "SUMMARY case=" + AsfrRc2FixBootstrap.CaseName + " passed=" + passed + " failed=" + failed + " overall=" + (failed == 0 ? "PASS" : "FAIL");
            LogLine(summary);
            try
            {
                if (!string.IsNullOrEmpty(AsfrRc2FixBootstrap.OutDir))
                {
                    Directory.CreateDirectory(AsfrRc2FixBootstrap.OutDir);
                    File.WriteAllLines(Path.Combine(AsfrRc2FixBootstrap.OutDir, "RC2FIX_" + AsfrRc2FixBootstrap.CaseName + "_Result.txt"), lines, Encoding.UTF8);
                }
            }
            catch (Exception ex)
            {
                Log.Error("[RC2FIX] Failed writing result: " + ex);
            }
            Root.Shutdown();
        }
    }
}
