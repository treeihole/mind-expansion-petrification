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
using MindExpansion.Bridge;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace ASFR.Smoke
{
    /// <summary>
    /// M34-Alpha-RC2 merged 8.6-R Option B + Delta verification runner.
    /// Dormant unless ASFR_RC2_CASE is set in the environment.
    /// </summary>
    [StaticConstructorOnStartup]
    internal static class AsfrRc2Bootstrap
    {
        internal static readonly string CaseName;
        internal static readonly string LoadSaveName;
        internal static readonly string OutDir;
        private static bool patched;

        static AsfrRc2Bootstrap()
        {
            CaseName = Environment.GetEnvironmentVariable("ASFR_RC2_CASE") ?? string.Empty;
            LoadSaveName = Environment.GetEnvironmentVariable("ASFR_RC2_LOAD") ?? string.Empty;
            OutDir = Environment.GetEnvironmentVariable("ASFR_RC2_OUT") ?? string.Empty;
            if (string.IsNullOrEmpty(CaseName))
            {
                return;
            }

            if (!patched)
            {
                patched = true;
                try
                {
                    var h = new Harmony("xp.mindexpansion.asfr.smoke.rc2");
                    if (!string.IsNullOrEmpty(LoadSaveName))
                    {
                        MethodInfo target = AccessTools.Method(typeof(MainMenuDrawer), nameof(MainMenuDrawer.MainMenuOnGUI));
                        MethodInfo postfix = AccessTools.Method(typeof(AsfrRc2MainMenuLoadPatch), nameof(AsfrRc2MainMenuLoadPatch.Postfix));
                        if (target != null && postfix != null)
                        {
                            h.Patch(target, postfix: new HarmonyMethod(postfix));
                        }
                    }

                    if (CaseName == "RC2_B_RJW_OFF" || CaseName == "RC2_B_RJW_ON")
                    {
                        Type afterSexType = AccessTools.TypeByName("rjw.AfterSexUtility");
                        MethodInfo upd = afterSexType != null ? AccessTools.Method(afterSexType, "UpdateRecords") : null;
                        MethodInfo post = AccessTools.Method(typeof(AsfrRc2RjwCounter), nameof(AsfrRc2RjwCounter.OnUpdateRecordsPostfix));
                        if (upd != null && post != null)
                        {
                            h.Patch(upd, postfix: new HarmonyMethod(post));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("[RC2] Bootstrap patch failed: " + ex);
                }
            }
        }
    }

    internal static class AsfrRc2MainMenuLoadPatch
    {
        private static bool attempted;

        internal static void Postfix()
        {
            if (attempted || string.IsNullOrEmpty(AsfrRc2Bootstrap.LoadSaveName))
            {
                return;
            }

            attempted = true;
            string saveName = AsfrRc2Bootstrap.LoadSaveName;
            Log.Message("[RC2] Auto-loading save " + saveName);
            try
            {
                GameDataSaveLoader.LoadGame(saveName);
            }
            catch (Exception ex)
            {
                Log.Error("[RC2] LoadGame threw: " + ex);
                Root.Shutdown();
            }
        }
    }

    internal static class AsfrRc2RjwCounter
    {
        internal static int UpdateRecordsCallCount;
        internal static void OnUpdateRecordsPostfix()
        {
            UpdateRecordsCallCount++;
        }
    }

    public class GameComponent_AsfrRc2 : GameComponent
    {
        private bool finished;
        private int waitTicks;
        private int step;
        private int subTick;
        private int passed;
        private int failed;
        private readonly List<string> lines = new List<string>();

        // Track A (Lance) state
        private Pawn lanceCaster;
        private Pawn hostileMinor16;
        private Pawn hostileAdult26;
        private Pawn enemyRaider;
        private Pawn defMinor17;

        // Track A+D (Grenade) state
        private Pawn thrower;
        private Pawn grenMinor16;
        private Pawn grenAdult26;
        private Pawn grenAnimal;
        private Pawn grenWall;
        private Pawn ctrlSteel;
        private Pawn ctrlRecov;
        private Pawn ctrlSeal;
        private int detBefore;
        private int holdAfter1;
        private int holdAfter2;
        private int holdAfter3;
        private int tickLoadStart;
        private int tickFirstDecayMinor = -1;
        private int tickStandingMinor = -1;
        private int tickZeroMinor = -1;
        private int tickStandingAdult = -1;
        private int tickZeroAdult = -1;

        // Track B (8.6) state
        private Pawn minorA;
        private Pawn doctor1;
        private Plant floraPlant;
        private float sevBeforeTend;
        private float immBeforeTend;
        private Pawn sealedMinor;
        private Thing_AsfrLivingStatue sealedMinorStatue;

        // Track C (R6) state
        private Pawn statueVictim;
        private Thing_AsfrLivingStatue targetStatue;
        private Pawn doctor2;
        private Pawn builder1;
        private Pawn builder2;
        private int origPawnId;
        private int hpAtPause;
        private int hpMaxObserved;
        private int hpBeforeRepair;
        private int hpAfterRepair;
        private int repairJobId;
        private bool repairObserved;
        private bool secondBuilderChecked;
        private bool retryPauseTriggered;

        public GameComponent_AsfrRc2(Game game)
        {
        }

        public override void GameComponentTick()
        {
            string caseName = AsfrRc2Bootstrap.CaseName;
            if (finished || string.IsNullOrEmpty(caseName) || Find.CurrentMap == null)
            {
                return;
            }

            waitTicks++;
            if (step == 0 && waitTicks < 45)
            {
                return;
            }

            try
            {
                if (step == 0)
                {
                    LogLine("START case=" + caseName + " load=" + AsfrRc2Bootstrap.LoadSaveName + " tick=" + Find.TickManager.TicksGame);
                    LogInProcessAssemblies();
                    if (Find.TickManager != null)
                    {
                        Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                    }
                }

                switch (caseName)
                {
                    case "RC2_A_LANCE_PLAYER": TickALancePlayer(); break;
                    case "RC2_A_LANCE_ENEMY": TickALanceEnemy(); break;
                    case "RC2_AD_GRENADE_SAVE": TickADGrenadeSave(); break;
                    case "RC2_AD_GRENADE_LOAD": TickADGrenadeLoad(); break;
                    case "RC2_B_FLORA_SAVE": TickBFloraSave(); break;
                    case "RC2_B1_TEND_UNSEAL": TickB1TendAndUnseal(); break;
                    case "RC2_B2_AGEUP": TickB2AgeUp(); break;
                    case "RC2_B2_LOAD": TickB2Load(); break;
                    case "RC2_B_RJW_OFF": RunBRjwControl(false); break;
                    case "RC2_B_RJW_ON": RunBRjwControl(true); break;
                    case "RC2_C_PAUSED_SAVE": TickCPausedSave(); break;
                    case "RC2_C_B1_AUTO_LOAD": TickCB1AutoLoad(); break;
                    case "RC2_C_B2_FORCE_CANCEL": TickCB2ForceCancel(); break;
                    default:
                        Check("UnknownCase", false, "case=" + caseName);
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
        // TRACK A1: Player Steelification Lance (16yo Hostile vs Adult vs Negatives)
        // =========================================================================
        private void TickALancePlayer()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                IntVec3 center = FindOpenCell(map, 10);
                ClearArena(map, center, 10);
                Faction hostileFac = FindHostileHumanFaction();

                lanceCaster = SpawnCapableHuman(map, center + new IntVec3(-6, 0, 0), 28f, "Rc2PlayerCaster", WorkTags.Violent, Faction.OfPlayer);
                if (lanceCaster.drafter != null) lanceCaster.drafter.Drafted = true;
                Verb lanceVerb = EquipSteelificationLance(lanceCaster);

                hostileMinor16 = SpawnHumanWithFaction(map, center, 16f, "Rc2Hostile16", hostileFac);
                hostileAdult26 = SpawnHumanWithFaction(map, center + new IntVec3(0, 0, 3), 26f, "Rc2Hostile26", hostileFac);
                Pawn cowNeg = SpawnCow(map, center + new IntVec3(0, 0, -3), hostileFac);
                Pawn downedNeg = SpawnHumanWithFaction(map, center + new IntVec3(2, 0, -3), 25f, "Rc2DownedNeg", hostileFac);
                HealthUtility.DamageUntilDowned(downedNeg, false);

                string r16, r26, rCow, rDown;
                bool ok16 = AsfrSteelificationLanceRules.TryEvaluateLiveTarget(lanceCaster, new LocalTargetInfo(hostileMinor16), out r16);
                bool ok26 = AsfrSteelificationLanceRules.TryEvaluateLiveTarget(lanceCaster, new LocalTargetInfo(hostileAdult26), out r26);
                bool okCow = AsfrSteelificationLanceRules.TryEvaluateLiveTarget(lanceCaster, new LocalTargetInfo(cowNeg), out rCow);
                bool okDown = AsfrSteelificationLanceRules.TryEvaluateLiveTarget(lanceCaster, new LocalTargetInfo(downedNeg), out rDown);

                bool verbVal16 = lanceVerb != null && lanceVerb.ValidateTarget(new LocalTargetInfo(hostileMinor16), false) && lanceVerb.CanHitTarget(new LocalTargetInfo(hostileMinor16));
                bool verbVal26 = lanceVerb != null && lanceVerb.ValidateTarget(new LocalTargetInfo(hostileAdult26), false) && lanceVerb.CanHitTarget(new LocalTargetInfo(hostileAdult26));
                bool verbValCow = lanceVerb != null && lanceVerb.ValidateTarget(new LocalTargetInfo(cowNeg), false);

                string cowReasonText = MindExpansionText.T(AsfrSteelificationLanceRules.ReasonNotEligibleAdultHuman);
                Check("RC2_A1_PlayerLanceTargetRulesConsistent",
                    ok16 && ok26 && !okCow && !okDown && verbVal16 && verbVal26 && !verbValCow
                    && !MindExpansionEligibility.IsEligibleAdult(hostileMinor16)
                    && rCow == AsfrSteelificationLanceRules.ReasonNotEligibleAdultHuman
                    && rDown == AsfrSteelificationLanceRules.ReasonDowned
                    && !cowReasonText.Contains("成年") && !cowReasonText.ToLowerInvariant().Contains("adult"),
                    "ok16=" + ok16 + " verb16=" + verbVal16 + " ok26=" + ok26 + " verb26=" + verbVal26
                    + " cowRej=" + rCow + " downRej=" + rDown + " reasonText=" + cowReasonText);

                AsfrSteelificationLanceDiagnostics.Reset();
                lanceVerb.OrderForceTarget(new LocalTargetInfo(hostileMinor16));
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                Thing_AsfrLivingStatue s16 = FindStatueForOriginal(map, hostileMinor16.thingIDNumber);
                if (s16 != null)
                {
                    var comp = hostileMinor16.GetComp<Comp_MindExpansion>();
                    bool zeroAdult = comp != null && comp.Shame == 0f && comp.Corruption == 0f && comp.Brainwashing == 0f
                        && (comp.RecentLogs == null || comp.RecentLogs.Count == 0)
                        && (comp.RecentExperiences == null || comp.RecentExperiences.Count == 0);

                    Check("RC2_A1_PlayerLanceHits16yoZeroAdultData",
                        s16.StoredMaterialDefName == "MEASFR_Steel"
                        && AsfrSteelificationLanceDiagnostics.CommittedCount == 1
                        && AsfrSteelificationLanceDiagnostics.LastChargeConsumedCount == 1
                        && !MindExpansionEligibility.IsEligibleAdult(hostileMinor16)
                        && comp != null && zeroAdult,
                        "tick=" + Find.TickManager.TicksGame + " statue=" + s16.ThingID
                        + " mat=" + s16.StoredMaterialDefName
                        + " minorId=" + hostileMinor16.ThingID + " ageY=" + hostileMinor16.ageTracker.AgeBiologicalYears
                        + " chargesSpent=" + AsfrSteelificationLanceDiagnostics.LastChargeConsumedCount
                        + " hasComp=" + (comp != null) + " zeroAdult=" + zeroAdult);

                    // Now equip 2nd lance and cast at 26yo adult control
                    Verb lanceVerb2 = EquipSteelificationLance(lanceCaster);
                    AsfrSteelificationLanceDiagnostics.Reset();
                    lanceVerb2.OrderForceTarget(new LocalTargetInfo(hostileAdult26));
                    step = 2;
                    subTick = 0;
                    return;
                }

                if (subTick > 400)
                {
                    Check("RC2_A1_PlayerLanceHits16yoZeroAdultData", false, "Timeout waiting for 16yo steelification; casterJob=" + (lanceCaster.CurJobDef != null ? lanceCaster.CurJobDef.defName : "null"));
                    Finish();
                }
                return;
            }

            if (step == 2)
            {
                subTick++;
                Thing_AsfrLivingStatue s26 = FindStatueForOriginal(map, hostileAdult26.thingIDNumber);
                if (s26 != null)
                {
                    Check("RC2_A1_PlayerLanceHitsAdultControl",
                        s26.StoredMaterialDefName == "MEASFR_Steel" && AsfrSteelificationLanceDiagnostics.CommittedCount == 1,
                        "tick=" + Find.TickManager.TicksGame + " statue=" + s26.ThingID + " adultId=" + hostileAdult26.ThingID);
                    Finish();
                    return;
                }

                if (subTick > 400)
                {
                    Check("RC2_A1_PlayerLanceHitsAdultControl", false, "Timeout waiting for 26yo adult control hit");
                    Finish();
                }
            }
        }

        // =========================================================================
        // TRACK A2: Enemy AI Steelification Lance (Sole 17yo / Mixed / Fallback)
        // =========================================================================
        private void TickALanceEnemy()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                IntVec3 center = FindOpenCell(map, 10);
                ClearArena(map, center, 10);
                Faction hostileFac = FindHostileHumanFaction();

                // Remove existing map colonists far away or draft/despawn? Better: keep test pawns close & isolated
                // Case 1: Sole eligible target = 17yo defending colonist
                enemyRaider = SpawnCapableHuman(map, center + new IntVec3(-6, 0, 0), 29f, "Rc2EnemyRaider1", WorkTags.Violent, hostileFac);
                EquipPrimaryAutopistol(enemyRaider);
                EquipSteelificationLance(enemyRaider);

                defMinor17 = SpawnHumanWithFaction(map, center, 17f, "Rc2DefMinor17", Faction.OfPlayer);
                if (defMinor17.drafter != null) defMinor17.drafter.Drafted = true;

                Verb aiVerbExplicit = enemyRaider.TryGetAttackVerb(defMinor17, true);
                Verb aiVerbNull = enemyRaider.TryGetAttackVerb(null, true);
                Check("RC2_A2_EnemyAiSelectsLanceFor17yoColonist",
                    aiVerbExplicit is Verb_AsfrSteelificationLance && aiVerbNull is Verb_AsfrSteelificationLance
                    && !MindExpansionEligibility.IsEligibleAdult(defMinor17),
                    "explicitVerb=" + (aiVerbExplicit != null ? aiVerbExplicit.GetType().Name : "null")
                    + " nullTargetVerb=" + (aiVerbNull != null ? aiVerbNull.GetType().Name : "null")
                    + " targetAge=" + defMinor17.ageTracker.AgeBiologicalYears);

                // Let enemy raider actually cast lance on 17yo colonist
                AsfrSteelificationLanceDiagnostics.Reset();
                if (aiVerbExplicit != null)
                {
                    aiVerbExplicit.OrderForceTarget(new LocalTargetInfo(defMinor17));
                }
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                Thing_AsfrLivingStatue s17 = FindStatueForOriginal(map, defMinor17.thingIDNumber);
                if (s17 != null)
                {
                    var comp = defMinor17.GetComp<Comp_MindExpansion>();
                    bool zeroAdult = comp != null && comp.Shame == 0f && comp.Corruption == 0f && comp.Brainwashing == 0f
                        && (comp.RecentLogs == null || comp.RecentLogs.Count == 0)
                        && (comp.RecentExperiences == null || comp.RecentExperiences.Count == 0);
                    Check("RC2_A2_EnemyLanceCommitsOn17yoZeroAdult",
                        s17.StoredMaterialDefName == "MEASFR_Steel" && comp != null && zeroAdult,
                        "statue=" + s17.ThingID + " minor17=" + defMinor17.ThingID + " zeroAdult=" + zeroAdult);

                    // Case 2 & Case 3: Mixed targets & No eligible target fallback (isolated raiders)
                    IntVec3 c2 = enemyRaider.Position + new IntVec3(0, 0, 12);
                    ClearArena(map, c2, 8);
                    Faction hostileFac = enemyRaider.Faction;

                    // Case 2: Mixed (16yo + adult + Cow)
                    Pawn raiderMix = SpawnCapableHuman(map, c2 + new IntVec3(-5, 0, 0), 28f, "Rc2RaiderMix", WorkTags.Violent, hostileFac);
                    EquipPrimaryAutopistol(raiderMix);
                    EquipSteelificationLance(raiderMix);
                    Pawn col16 = SpawnHumanWithFaction(map, c2, 16f, "Rc2Mix16", Faction.OfPlayer);
                    Pawn cow = SpawnCow(map, c2 + new IntVec3(-2, 0, 0), Faction.OfPlayer);
                    Verb mixVerbNull = raiderMix.TryGetAttackVerb(null, true);
                    Verb mixVerbCow = raiderMix.TryGetAttackVerb(cow, true);
                    Verb mixVerb16 = raiderMix.TryGetAttackVerb(col16, true);
                    Check("RC2_A2_EnemyMixedTargetSelectsLanceNotCow",
                        mixVerbNull is Verb_AsfrSteelificationLance
                        && mixVerb16 is Verb_AsfrSteelificationLance
                        && !(mixVerbCow is Verb_AsfrSteelificationLance),
                        "null=" + (mixVerbNull != null ? mixVerbNull.GetType().Name : "null")
                        + " on16=" + (mixVerb16 != null ? mixVerb16.GetType().Name : "null")
                        + " onCow=" + (mixVerbCow != null ? mixVerbCow.GetType().Name : "null"));

                    // Case 3: Fallback when NO eligible humanlike exists in range/LOS (only Cow + downed)
                    // Build wall box around raiderFallback + cow so no other map colonist is in LOS!
                    IntVec3 c3 = c2 + new IntVec3(0, 0, 12);
                    ClearArena(map, c3, 5);
                    for (int dx = -4; dx <= 4; dx++)
                    {
                        for (int dz = -4; dz <= 4; dz++)
                        {
                            if (Math.Abs(dx) == 4 || Math.Abs(dz) == 4)
                            {
                                Thing w = ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.BlocksGranite);
                                GenSpawn.Spawn(w, c3 + new IntVec3(dx, 0, dz), map);
                            }
                        }
                    }
                    Pawn raiderFb = SpawnCapableHuman(map, c3 + new IntVec3(-2, 0, 0), 28f, "Rc2RaiderFb", WorkTags.Violent, hostileFac);
                    EquipPrimaryAutopistol(raiderFb);
                    EquipSteelificationLance(raiderFb);
                    Pawn cowOnly = SpawnCow(map, c3 + new IntVec3(2, 0, 0), Faction.OfPlayer);
                    Verb fbVerbNull = raiderFb.TryGetAttackVerb(null, true);
                    Verb fbVerbCow = raiderFb.TryGetAttackVerb(cowOnly, true);
                    Check("RC2_A2_EnemyNoEligibleTargetFallsBackToPrimary",
                        fbVerbNull != null && !(fbVerbNull is Verb_AsfrSteelificationLance)
                        && fbVerbCow != null && !(fbVerbCow is Verb_AsfrSteelificationLance),
                        "fbNull=" + (fbVerbNull != null ? fbVerbNull.GetType().Name : "null")
                        + " fbCow=" + (fbVerbCow != null ? fbVerbCow.GetType().Name : "null"));

                    Finish();
                    return;
                }

                if (subTick > 400)
                {
                    Check("RC2_A2_EnemyLanceCommitsOn17yoZeroAdult", false, "Timeout waiting for enemy lance commit on 17yo");
                    Finish();
                }
            }
        }

        // =========================================================================
        // TRACK A+D: Petrifying Grenade Equipped Throw + Mixed-Age Blast + Recovery
        // =========================================================================
        private void TickADGrenadeSave()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                IntVec3 center = FindOpenCell(map, 10);
                ClearArena(map, center, 8);
                ClearArena(map, center + new IntVec3(4, 0, 12), 8);

                for (int dz = -2; dz <= 2; dz++)
                {
                    Thing wall = ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.BlocksGranite);
                    wall.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(wall, center + new IntVec3(2, 0, dz), map);
                }

                thrower = SpawnCapableHuman(map, center + new IntVec3(-5, 0, 0), 28f, "Rc2Thrower", WorkTags.Violent, Faction.OfPlayer);
                if (thrower.drafter != null) thrower.drafter.Drafted = true;

                // Same blast zone: 16yo minor + 26yo adult + Cow + behind-wall colonist
                grenMinor16 = SpawnHumanWithFaction(map, center, 16f, "Rc2GrenMinor16", Faction.OfPlayer);
                if (grenMinor16.drafter != null) grenMinor16.drafter.Drafted = true;

                grenAdult26 = SpawnHumanWithFaction(map, center + new IntVec3(0, 0, 1), 26f, "Rc2GrenAdult26", Faction.OfPlayer);
                if (grenAdult26.drafter != null) grenAdult26.drafter.Drafted = true;

                grenAnimal = SpawnCow(map, center + new IntVec3(0, 0, -1), Faction.OfPlayer);

                grenWall = SpawnHumanWithFaction(map, center + new IntVec3(3, 0, 0), 25f, "Rc2GrenWall", Faction.OfPlayer);
                if (grenWall.drafter != null) grenWall.drafter.Drafted = true;

                // Controls far from center
                IntVec3 ctrlPos = center + new IntVec3(0, 0, 12);
                ctrlSteel = SpawnHumanWithFaction(map, ctrlPos, 25f, "Rc2CtrlSteel", Faction.OfPlayer);
                if (ctrlSteel.drafter != null) ctrlSteel.drafter.Drafted = true;
                AsfrApi.Apply(ctrlSteel, "MEASFR_Steel", 0.30f, AsfrSolidificationRules.SourceOtherKey, false);

                ctrlRecov = SpawnHumanWithFaction(map, ctrlPos + new IntVec3(4, 0, 0), 25f, "Rc2CtrlRecov", Faction.OfPlayer);
                if (ctrlRecov.drafter != null) ctrlRecov.drafter.Drafted = true;
                AsfrApi.Apply(ctrlRecov, "MEASFR_Marble", 1.0f, AsfrSolidificationRules.SourceOtherKey, false);
                AsfrApi.BeginAntidoteRecovery(ctrlRecov);

                ctrlSeal = SpawnHumanWithFaction(map, ctrlPos + new IntVec3(8, 0, 0), 25f, "Rc2CtrlSeal", Faction.OfPlayer);
                AsfrApi.Apply(ctrlSeal, "MEASFR_Marble", 1.0f, AsfrSolidificationRules.SourceOtherKey, false);

                AsfrGrenadeDiagnostics.Reset();
                EquipAndThrowGrenade(thrower, grenMinor16.Position);
                detBefore = AsfrGrenadeDiagnostics.DetonationCount;
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                if (AsfrGrenadeDiagnostics.DetonationCount > detBefore)
                {
                    var t16 = GetTempHediff(grenMinor16);
                    var t26 = GetTempHediff(grenAdult26);
                    var tCow = GetTempHediff(grenAnimal);
                    var tWall = GetTempHediff(grenWall);
                    var comp16 = grenMinor16.GetComp<Comp_MindExpansion>();
                    bool zero16 = comp16 != null && comp16.Shame == 0f && comp16.Corruption == 0f && comp16.Brainwashing == 0f;
                    holdAfter1 = t16 != null ? t16.HoldUntilTick : -1;
                    bool weaponConsumed = thrower.equipment.Primary == null;

                    Check("RC2_AD_Throw1MixedAge40ConsistentAndFilters",
                        weaponConsumed
                        && t16 != null && Mathf.Abs(t16.Severity - 0.40f) < 0.01f && !grenMinor16.Downed
                        && t26 != null && Mathf.Abs(t26.Severity - 0.40f) < 0.01f && !grenAdult26.Downed
                        && tCow == null && tWall == null
                        && !MindExpansionEligibility.IsEligibleAdult(grenMinor16) && zero16,
                        "tick=" + Find.TickManager.TicksGame + " consumed=" + weaponConsumed
                        + " minor16Sev=" + (t16 != null ? t16.Severity.ToString("F3", CultureInfo.InvariantCulture) : "0")
                        + " adult26Sev=" + (t26 != null ? t26.Severity.ToString("F3", CultureInfo.InvariantCulture) : "0")
                        + " animalNull=" + (tCow == null) + " wallNull=" + (tWall == null) + " minorZeroAdult=" + zero16);

                    detBefore = AsfrGrenadeDiagnostics.DetonationCount;
                    EquipAndThrowGrenade(thrower, grenMinor16.Position);
                    step = 2;
                    subTick = 0;
                    return;
                }
                if (subTick > 400) { Check("RC2_AD_Throw1MixedAge40ConsistentAndFilters", false, "Timeout waiting for throw 1"); Finish(); }
                return;
            }

            if (step == 2)
            {
                subTick++;
                if (AsfrGrenadeDiagnostics.DetonationCount > detBefore)
                {
                    var t16 = GetTempHediff(grenMinor16);
                    var t26 = GetTempHediff(grenAdult26);
                    holdAfter2 = t16 != null ? t16.HoldUntilTick : -1;
                    Hediff_AsfrSolidification r16, r26;
                    bool noSeal = !AsfrApi.TryGet(grenMinor16, out r16) && !AsfrApi.TryGet(grenAdult26, out r26);

                    Check("RC2_AD_Throw2MixedAge80DownedNoSeal",
                        t16 != null && Mathf.Abs(t16.Severity - 0.80f) < 0.01f && grenMinor16.Downed
                        && t26 != null && Mathf.Abs(t26.Severity - 0.80f) < 0.01f && grenAdult26.Downed
                        && noSeal,
                        "tick=" + Find.TickManager.TicksGame
                        + " minor16=" + (t16 != null ? t16.Severity.ToString("F3", CultureInfo.InvariantCulture) : "0") + "/down=" + grenMinor16.Downed
                        + " adult26=" + (t26 != null ? t26.Severity.ToString("F3", CultureInfo.InvariantCulture) : "0") + "/down=" + grenAdult26.Downed
                        + " holdUntil2=" + holdAfter2);
                    step = 3;
                    subTick = 0;
                    return;
                }
                if (subTick > 400) { Check("RC2_AD_Throw2MixedAge80DownedNoSeal", false, "Timeout waiting for throw 2"); Finish(); }
                return;
            }

            if (step == 3)
            {
                subTick++;
                if (subTick == 300)
                {
                    detBefore = AsfrGrenadeDiagnostics.DetonationCount;
                    EquipAndThrowGrenade(thrower, grenMinor16.Position);
                }
                if (subTick > 300 && AsfrGrenadeDiagnostics.DetonationCount > detBefore)
                {
                    var t16 = GetTempHediff(grenMinor16);
                    holdAfter3 = t16 != null ? t16.HoldUntilTick : -1;
                    Check("RC2_AD_Throw3CapRefreshHold",
                        t16 != null && Mathf.Abs(t16.Severity - 0.80f) < 0.01f && holdAfter3 > holdAfter2,
                        "tick=" + Find.TickManager.TicksGame + " hold2=" + holdAfter2 + " hold3=" + holdAfter3 + " delta=" + (holdAfter3 - holdAfter2));

                    thrower.Position = ctrlSteel.Position + new IntVec3(-4, 0, 0);
                    thrower.Notify_Teleported(true, false);
                    detBefore = AsfrGrenadeDiagnostics.DetonationCount;
                    EquipAndThrowGrenade(thrower, ctrlSteel.Position);
                    step = 4;
                    subTick = 0;
                    return;
                }
                if (subTick > 800) { Check("RC2_AD_Throw3CapRefreshHold", false, "Timeout waiting for throw 3"); Finish(); }
                return;
            }

            if (step == 4)
            {
                subTick++;
                if (AsfrGrenadeDiagnostics.DetonationCount > detBefore)
                {
                    Hediff_AsfrSolidification steelHed;
                    bool hasSteel = AsfrApi.TryGet(ctrlSteel, out steelHed);
                    var steelTemp = GetTempHediff(ctrlSteel);
                    Check("RC2_AD_CoexistenceKeepsSteel",
                        hasSteel && steelHed.MaterialDefName == "MEASFR_Steel" && steelTemp != null,
                        "mat=" + (hasSteel ? steelHed.MaterialDefName : "none")
                        + " realSev=" + (hasSteel ? steelHed.Severity.ToString("F2", CultureInfo.InvariantCulture) : "0")
                        + " tempSev=" + (steelTemp != null ? steelTemp.Severity.ToString("F2", CultureInfo.InvariantCulture) : "0"));

                    thrower.Position = ctrlRecov.Position + new IntVec3(-4, 0, 0);
                    thrower.Notify_Teleported(true, false);
                    detBefore = AsfrGrenadeDiagnostics.DetonationCount;
                    EquipAndThrowGrenade(thrower, ctrlRecov.Position);
                    step = 5;
                    subTick = 0;
                    return;
                }
                if (subTick > 400) { Check("RC2_AD_CoexistenceKeepsSteel", false, "Timeout steel throw"); Finish(); }
                return;
            }

            if (step == 5)
            {
                subTick++;
                if (AsfrGrenadeDiagnostics.DetonationCount > detBefore)
                {
                    var recovTemp = GetTempHediff(ctrlRecov);
                    int sealCount = CountStatuesForOriginal(map, ctrlSeal.thingIDNumber);
                    Check("RC2_AD_RecoveryImmuneAndRealSealUnique",
                        AsfrApi.IsRecovering(ctrlRecov) && recovTemp == null && sealCount == 1,
                        "recovering=" + AsfrApi.IsRecovering(ctrlRecov) + " recovTempNull=" + (recovTemp == null) + " sealStatues=" + sealCount);

                    WriteMeta("RC2_GrenMinor16Id", grenMinor16.ThingID);
                    WriteMeta("RC2_GrenAdult26Id", grenAdult26.ThingID);
                    WriteMeta("RC2_HoldAfter3", holdAfter3.ToString(CultureInfo.InvariantCulture));
                    GameDataSaveLoader.SaveGame("RC2_AD_Mid");
                    Check("RC2_AD_MidSaveCreated", true, "save=RC2_AD_Mid minor=" + grenMinor16.ThingID + " adult=" + grenAdult26.ThingID + " holdUntil=" + holdAfter3);
                    Finish();
                    return;
                }
                if (subTick > 400) { Check("RC2_AD_RecoveryImmuneAndRealSealUnique", false, "Timeout recovery throw"); Finish(); }
            }
        }

        private void TickADGrenadeLoad()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                string id16 = ReadMeta("RC2_GrenMinor16Id");
                string id26 = ReadMeta("RC2_GrenAdult26Id");
                int expectedHold = int.Parse(ReadMeta("RC2_HoldAfter3"), CultureInfo.InvariantCulture);
                grenMinor16 = FindColonistByIdOrNick(map, id16, "Rc2GrenMinor16");
                grenAdult26 = FindColonistByIdOrNick(map, id26, "Rc2GrenAdult26");
                var t16 = grenMinor16 != null ? GetTempHediff(grenMinor16) : null;
                var t26 = grenAdult26 != null ? GetTempHediff(grenAdult26) : null;
                tickLoadStart = Find.TickManager.TicksGame;

                Check("RC2_ADLoad_MidRestoredBothAges",
                    grenMinor16 != null && grenAdult26 != null && t16 != null && t26 != null
                    && Mathf.Abs(t16.Severity - 0.80f) < 0.02f && grenMinor16.Downed
                    && Mathf.Abs(t26.Severity - 0.80f) < 0.02f && grenAdult26.Downed
                    && t16.HoldUntilTick == expectedHold,
                    "loadTick=" + tickLoadStart + " minor16=" + (grenMinor16 != null ? grenMinor16.ThingID : "null")
                    + " adult26=" + (grenAdult26 != null ? grenAdult26.ThingID : "null")
                    + " holdUntil=" + (t16 != null ? t16.HoldUntilTick : -1)
                    + " ruleConstHold=" + AsfrTempPetrificationRules.HoldDurationTicks
                    + " ruleConstDecay=" + AsfrTempPetrificationRules.DecayPerTick.ToString("F4", CultureInfo.InvariantCulture));
                if (grenMinor16 == null || grenAdult26 == null || t16 == null) { Finish(); return; }
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                int now = Find.TickManager.TicksGame;
                var t16 = GetTempHediff(grenMinor16);
                var t26 = GetTempHediff(grenAdult26);
                if (tickFirstDecayMinor < 0 && (t16 == null || t16.Severity < 0.799f)) tickFirstDecayMinor = now;
                if (tickStandingMinor < 0 && !grenMinor16.Downed) tickStandingMinor = now;
                if (tickZeroMinor < 0 && t16 == null) tickZeroMinor = now;
                if (tickStandingAdult < 0 && !grenAdult26.Downed) tickStandingAdult = now;
                if (tickZeroAdult < 0 && t26 == null) tickZeroAdult = now;

                if (t16 == null && t26 == null)
                {
                    var comp16 = grenMinor16.GetComp<Comp_MindExpansion>();
                    bool zero16 = comp16 != null && comp16.Shame == 0f && comp16.Corruption == 0f && comp16.Brainwashing == 0f
                        && (comp16.RecentLogs == null || comp16.RecentLogs.Count == 0);
                    Check("RC2_ADLoad_NaturalRecoveryBothAgesZeroAdult",
                        tickFirstDecayMinor > tickLoadStart && tickStandingMinor >= tickFirstDecayMinor
                        && tickZeroMinor > tickStandingMinor && tickZeroAdult > tickStandingAdult
                        && zero16 && CountStatuesForOriginal(map, grenMinor16.thingIDNumber) == 0,
                        "loadTick=" + tickLoadStart + " firstDecay=" + tickFirstDecayMinor
                        + " minorStand=" + tickStandingMinor + " minorZero=" + tickZeroMinor
                        + " adultStand=" + tickStandingAdult + " adultZero=" + tickZeroAdult
                        + " minorZeroAdult=" + zero16);
                    Finish();
                    return;
                }

                if (subTick > 6500)
                {
                    Check("RC2_ADLoad_NaturalRecoveryBothAgesZeroAdult", false, "Timeout waiting for natural recovery");
                    Finish();
                }
            }
        }

        // =========================================================================
        // TRACK B: 8.6 Real Flora + Minor Tend & Full-Sealed Unseal + Natural AgeUp
        // =========================================================================
        private void TickBFloraSave()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                IntVec3 pos = FindOpenCell(map, 4);
                minorA = SpawnHumanWithFaction(map, pos, 17.9995f, "Rc2MinorA", Faction.OfPlayer);
                ThingDef floraDef = DefDatabase<ThingDef>.GetNamed("MEASFR_PetrifyingFloraWild", true);
                floraPlant = (Plant)ThingMaker.MakeThing(floraDef);
                floraPlant.Growth = 1.0f;
                GenSpawn.Spawn(floraPlant, pos + new IntVec3(1, 0, 0), map);
                if (minorA.drafter != null) minorA.drafter.Drafted = true;
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                Hediff_AsfrSolidification hed;
                if (AsfrApi.TryGet(minorA, out hed) && hed != null)
                {
                    var comp = minorA.GetComp<Comp_MindExpansion>();
                    bool zeroAdult = comp != null && comp.Shame == 0f && comp.Corruption == 0f && comp.Brainwashing == 0f
                        && (comp.RecentLogs == null || comp.RecentLogs.Count == 0)
                        && (comp.RecentExperiences == null || comp.RecentExperiences.Count == 0);
                    RecipeDef antRec = DefDatabase<RecipeDef>.GetNamedSilentFail("MEASFR_AdministerAntidote");
                    bool sealedAvail = antRec != null && antRec.Worker != null && antRec.Worker.AvailableOnNow(minorA, null);

                    Check("RC2_B_FloraNaturalTrigger",
                        hed.SourceKey == AsfrSolidificationRules.SourceFloraKey && hed.Severity > 0f && !sealedAvail && hed.TendableNow(false),
                        "tick=" + Find.TickManager.TicksGame + " id=" + minorA.ThingID + " ageY=" + minorA.ageTracker.AgeBiologicalYears
                        + " source=" + hed.SourceKey + " mat=" + hed.MaterialDefName
                        + " sev=" + hed.Severity.ToString("F4", CultureInfo.InvariantCulture)
                        + " sealedRecipeAvail=" + sealedAvail + " events=" + string.Join(";", hed.Events));

                    Check("RC2_B_MinorCompAndZeroAdult",
                        comp != null && zeroAdult && !MindExpansionEligibility.IsEligibleAdult(minorA),
                        "hasComp=" + (comp != null) + " zeroAdult=" + zeroAdult + " eligible=" + MindExpansionEligibility.IsEligibleAdult(minorA));

                    if (floraPlant != null && !floraPlant.Destroyed) floraPlant.Destroy(DestroyMode.Vanish);
                    if (minorA.drafter != null) minorA.drafter.Drafted = false;
                    WriteMeta("RC2_B_MinorId", minorA.ThingID);
                    GameDataSaveLoader.SaveGame("RC2_B_Mid");
                    Finish();
                    return;
                }
                if (subTick > 450) { Check("RC2_B_FloraNaturalTrigger", false, "Timeout waiting for flora trigger"); Finish(); }
            }
        }

        private void TickB1TendAndUnseal()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                string expectedId = ReadMeta("RC2_B_MinorId");
                minorA = FindColonistByIdOrNick(map, expectedId, "Rc2MinorA");
                Hediff_AsfrSolidification hed = null;
                bool hasHed = minorA != null && AsfrApi.TryGet(minorA, out hed) && hed != null;
                Check("RC2_B1_ColdLoadMinor", minorA != null && hasHed && !MindExpansionEligibility.IsEligibleAdult(minorA),
                    "id=" + (minorA != null ? minorA.ThingID : "null") + " sev=" + (hed != null ? hed.Severity.ToString("F4", CultureInfo.InvariantCulture) : "0"));
                if (minorA == null || !hasHed) { Finish(); return; }

                sevBeforeTend = hed.Severity;
                immBeforeTend = hed.CurrentImmunity;

                IntVec3 basePos = FindOpenCell(map, 6);
                ClearArena(map, basePos, 6);
                Building_Bed bed = (Building_Bed)ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.Steel);
                bed.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(bed, basePos, map);
                bed.Medical = true;
                minorA.Position = basePos;
                minorA.Notify_Teleported(true, false);
                minorA.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.LayDown, bed), JobTag.Misc);

                Thing med = ThingMaker.MakeThing(ThingDefOf.MedicineIndustrial);
                med.stackCount = 3;
                GenSpawn.Spawn(med, basePos + new IntVec3(2, 0, 0), map);

                doctor1 = SpawnCapableHuman(map, basePos + new IntVec3(3, 0, 0), 28f, "Rc2DocB1", WorkTags.Caring, Faction.OfPlayer);
                ConfigureOnlyWork(doctor1, WorkTypeDefOf.Doctor, SkillDefOf.Medicine, 14);

                // Also prepare a separate fully-sealed 16yo minor statue to verify doctor normal unseal recovery!
                sealedMinor = SpawnHumanWithFaction(map, basePos + new IntVec3(-3, 0, 0), 16f, "Rc2SealedMinor16", Faction.OfPlayer);
                AsfrApi.Apply(sealedMinor, "MEASFR_Marble", 1.0f, AsfrSolidificationRules.SourceFloraKey, false);
                Thing ant = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName, true));
                ant.stackCount = 1;
                GenSpawn.Spawn(ant, basePos + new IntVec3(-2, 0, 0), map);

                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                if (subTick == 5)
                {
                    WorkGiverDef wgDef = DefDatabase<WorkGiverDef>.GetNamed("DoctorTendToHumanlikes", true);
                    Job tendJob = ((WorkGiver_Scanner)wgDef.Worker).JobOnThing(doctor1, minorA, true);
                    bool took = tendJob != null && doctor1.jobs.TryTakeOrderedJob(tendJob, JobTag.Misc);
                    Check("RC2_B1_TendDispatched", took, "job=" + (tendJob != null ? tendJob.def.defName + "#" + tendJob.loadID : "null"));
                }

                Hediff_AsfrSolidification hed;
                if (AsfrApi.TryGet(minorA, out hed) && hed != null && hed.TendComp != null && hed.TendComp.IsTended)
                {
                    var comp = minorA.GetComp<Comp_MindExpansion>();
                    bool zeroAdult = comp != null && comp.Shame == 0f && comp.Corruption == 0f && comp.Brainwashing == 0f;
                    Check("RC2_B1_MinorTendedZeroAdult",
                        hed.TendComp.IsTended && !MindExpansionEligibility.IsEligibleAdult(minorA) && zeroAdult,
                        "quality=" + hed.TendComp.tendQuality.ToString("F3", CultureInfo.InvariantCulture)
                        + " imm=" + immBeforeTend.ToString("F4", CultureInfo.InvariantCulture) + "->" + hed.CurrentImmunity.ToString("F4", CultureInfo.InvariantCulture)
                        + " zeroAdult=" + zeroAdult);

                    // Now dispatch Doctor1 to unseal the fully-sealed 16yo minor statue!
                    sealedMinorStatue = FindStatueForOriginal(map, sealedMinor.thingIDNumber);
                    if (sealedMinorStatue != null)
                    {
                        sealedMinorStatue.UnsealDesignated = true;
                        WorkGiverDef unsWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_UnsealStatueWork", true);
                        Job unsJob = ((WorkGiver_Scanner)unsWg.Worker).JobOnThing(doctor1, sealedMinorStatue, true);
                        bool tookUns = unsJob != null && doctor1.jobs.TryTakeOrderedJob(unsJob, JobTag.Misc);
                        LogLine("RC2_B1_UNSEAL_DISPATCH statue=" + sealedMinorStatue.ThingID + " took=" + tookUns);
                    }
                    step = 2;
                    subTick = 0;
                    return;
                }
                if (subTick > 1200) { Check("RC2_B1_MinorTendedZeroAdult", false, "Timeout waiting for TendPatient"); Finish(); }
                return;
            }

            if (step == 2)
            {
                subTick++;
                if (sealedMinorStatue != null && sealedMinorStatue.Destroyed)
                {
                    Pawn rel = FindSpawnedPawnById(map, sealedMinor.thingIDNumber);
                    var comp = rel != null ? rel.GetComp<Comp_MindExpansion>() : null;
                    bool zeroAdult = comp != null && comp.Shame == 0f && comp.Corruption == 0f && comp.Brainwashing == 0f
                        && (comp.RecentLogs == null || comp.RecentLogs.Count == 0);
                    Check("RC2_B1_FullSealedMinorDoctorUnsealRecovery",
                        rel != null && AsfrApi.IsRecovering(rel) && !MindExpansionEligibility.IsEligibleAdult(rel)
                        && comp != null && zeroAdult && CountAntidotesOnMapAndCarried(map) == 0,
                        "releasedId=" + (rel != null ? rel.ThingID : "null") + " recovering=" + (rel != null && AsfrApi.IsRecovering(rel))
                        + " ageY=" + (rel != null ? rel.ageTracker.AgeBiologicalYears : -1) + " zeroAdult=" + zeroAdult);
                    Finish();
                    return;
                }
                if (subTick > 1200) { Check("RC2_B1_FullSealedMinorDoctorUnsealRecovery", false, "Timeout waiting for sealed minor unseal"); Finish(); }
            }
        }

        private void TickB2AgeUp()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                string expectedId = ReadMeta("RC2_B_MinorId");
                minorA = FindColonistByIdOrNick(map, expectedId, "Rc2MinorA");
                Hediff_AsfrSolidification hed = null;
                bool hasHed = minorA != null && AsfrApi.TryGet(minorA, out hed) && hed != null;
                Check("RC2_B2_ColdLoadMinor", minorA != null && hasHed && !MindExpansionEligibility.IsEligibleAdult(minorA),
                    "id=" + (minorA != null ? minorA.ThingID : "null") + " ageF=" + (minorA != null ? minorA.ageTracker.AgeBiologicalYearsFloat.ToString("F6", CultureInfo.InvariantCulture) : "0"));
                if (minorA == null || !hasHed) { Finish(); return; }
                sevBeforeTend = hed.Severity;
                step = 1;
                subTick = 0;
                return;
            }

            if (step == 1)
            {
                subTick++;
                if (MindExpansionEligibility.IsEligibleAdult(minorA))
                {
                    Hediff_AsfrSolidification hed;
                    bool hasHed = AsfrApi.TryGet(minorA, out hed) && hed != null;
                    var comp = minorA.GetComp<Comp_MindExpansion>();
                    bool zeroAdult = comp != null && comp.Shame == 0f && comp.Corruption == 0f && comp.Brainwashing == 0f
                        && (comp.RecentLogs == null || comp.RecentLogs.Count == 0);
                    Check("RC2_B2_NaturalAgeCrossedZeroRetroactive",
                        minorA.ageTracker.AgeBiologicalYears >= 18 && hasHed && hed.Severity > sevBeforeTend && zeroAdult,
                        "tick=" + Find.TickManager.TicksGame + " elapsed=" + subTick + " ageY=" + minorA.ageTracker.AgeBiologicalYears
                        + " sev=" + sevBeforeTend.ToString("F4", CultureInfo.InvariantCulture) + "->" + (hed != null ? hed.Severity.ToString("F4", CultureInfo.InvariantCulture) : "0")
                        + " zeroAdult=" + zeroAdult);

                    IntVec3 basePos = FindOpenCell(map, 4);
                    ClearArena(map, basePos, 5);
                    Building_Bed bed = (Building_Bed)ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.Steel);
                    bed.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(bed, basePos, map);
                    bed.Medical = true;
                    minorA.Position = basePos;
                    minorA.Notify_Teleported(true, false);
                    minorA.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.LayDown, bed), JobTag.Misc);
                    Thing med = ThingMaker.MakeThing(ThingDefOf.MedicineIndustrial);
                    med.stackCount = 3;
                    GenSpawn.Spawn(med, basePos + new IntVec3(2, 0, 0), map);
                    doctor1 = SpawnCapableHuman(map, basePos + new IntVec3(3, 0, 0), 28f, "Rc2DocB2", WorkTags.Caring, Faction.OfPlayer);
                    ConfigureOnlyWork(doctor1, WorkTypeDefOf.Doctor, SkillDefOf.Medicine, 14);
                    step = 2;
                    subTick = 0;
                    return;
                }
                if (subTick > 3500) { Check("RC2_B2_NaturalAgeCrossedZeroRetroactive", false, "Timeout waiting for natural birthday"); Finish(); }
                return;
            }

            if (step == 2)
            {
                subTick++;
                if (subTick == 5)
                {
                    WorkGiverDef wgDef = DefDatabase<WorkGiverDef>.GetNamed("DoctorTendToHumanlikes", true);
                    Job tendJob = ((WorkGiver_Scanner)wgDef.Worker).JobOnThing(doctor1, minorA, true);
                    if (tendJob != null) doctor1.jobs.TryTakeOrderedJob(tendJob, JobTag.Misc);
                }
                Hediff_AsfrSolidification hed;
                if (AsfrApi.TryGet(minorA, out hed) && hed != null && hed.TendComp != null && hed.TendComp.IsTended)
                {
                    var comp = minorA.GetComp<Comp_MindExpansion>();
                    bool zeroAdult = comp != null && comp.Shame == 0f && comp.Corruption == 0f && comp.Brainwashing == 0f;
                    Check("RC2_B2_PostBirthdayTendAndSave", hed.TendComp.IsTended && zeroAdult,
                        "ageY=" + minorA.ageTracker.AgeBiologicalYears + " quality=" + hed.TendComp.tendQuality.ToString("F3", CultureInfo.InvariantCulture) + " zeroAdult=" + zeroAdult);
                    GameDataSaveLoader.SaveGame("RC2_B2_Adult");
                    Finish();
                    return;
                }
                if (subTick > 1200) { Check("RC2_B2_PostBirthdayTendAndSave", false, "Timeout adult tend"); Finish(); }
            }
        }

        private void TickB2Load()
        {
            Map map = Find.CurrentMap;
            string expectedId = ReadMeta("RC2_B_MinorId");
            minorA = FindColonistByIdOrNick(map, expectedId, "Rc2MinorA");
            Hediff_AsfrSolidification hed = null;
            bool hasHed = minorA != null && AsfrApi.TryGet(minorA, out hed) && hed != null;
            var comp = minorA != null ? minorA.GetComp<Comp_MindExpansion>() : null;
            bool zeroAdult = comp != null && comp.Shame == 0f && comp.Corruption == 0f && comp.Brainwashing == 0f
                && (comp.RecentLogs == null || comp.RecentLogs.Count == 0);
            Check("RC2_B2_PostAdultColdReloadContinuity",
                minorA != null && MindExpansionEligibility.IsEligibleAdult(minorA) && hasHed
                && hed.SourceKey == AsfrSolidificationRules.SourceFloraKey && hed.TendComp != null && hed.TendComp.IsTended && zeroAdult,
                "id=" + (minorA != null ? minorA.ThingID : "null") + " ageY=" + (minorA != null ? minorA.ageTracker.AgeBiologicalYears : -1)
                + " zeroAdult=" + zeroAdult + " events=" + (hed != null ? string.Join(";", hed.Events) : ""));
            Finish();
        }

        private void RunBRjwControl(bool expectActive)
        {
            Map map = Find.CurrentMap;
            IntVec3 pos = FindOpenCell(map, 4);
            Pawn minor = SpawnHumanWithFaction(map, pos, 15f, "Rc2MinorPassive", Faction.OfPlayer);
            var mComp = minor.GetComp<Comp_MindExpansion>();
            bool mZero = mComp != null && mComp.Shame == 0f && mComp.Corruption == 0f && mComp.Brainwashing == 0f;
            Check("RC2_B_RjwMinorPassiveIsolation",
                !MindExpansionEligibility.IsEligibleAdult(minor) && mComp != null && mZero,
                "expectActive=" + expectActive + " isInstalled=" + RjwBridge.IsInstalled + " status=" + RjwBridge.StatusReasonKey + " minorZero=" + mZero);

            Pawn adultCtrl = SpawnHumanWithFaction(map, pos + new IntVec3(2, 0, 0), 25f, "Rc2AdultCtrl", Faction.OfPlayer);
            var aComp = adultCtrl.GetComp<Comp_MindExpansion>();
            float s0 = aComp.Shame; float c0 = aComp.Corruption;
            AsfrRc2RjwCounter.UpdateRecordsCallCount = 0;

            Type propsType = AccessTools.TypeByName("rjw.SexProps");
            Type afterSexType = AccessTools.TypeByName("rjw.AfterSexUtility");
            Type sexTypeEnum = AccessTools.TypeByName("rjw.xxx+rjwSextype");
            MethodInfo upd = afterSexType != null && propsType != null ? AccessTools.Method(afterSexType, "UpdateRecords", new[] { propsType }) : null;
            bool invoked = false;
            if (propsType != null && upd != null && sexTypeEnum != null)
            {
                object props = Activator.CreateInstance(propsType);
                AccessTools.Field(propsType, "pawn")?.SetValue(props, adultCtrl);
                AccessTools.Field(propsType, "partner")?.SetValue(props, null);
                AccessTools.Field(propsType, "isRape")?.SetValue(props, false);
                AccessTools.Field(propsType, "isRapist")?.SetValue(props, false);
                AccessTools.Field(propsType, "isWhoring")?.SetValue(props, false);
                AccessTools.Field(propsType, "isMechImplant")?.SetValue(props, false);
                AccessTools.Field(propsType, "_sexType")?.SetValue(props, Enum.Parse(sexTypeEnum, "Masturbation"));
                upd.Invoke(null, new[] { props });
                invoked = true;
            }
            float s1 = aComp.Shame; float c1 = aComp.Corruption;
            bool delta = (s1 > s0) || (c1 > c0);
            Check("RC2_B_RjwAdultControlCount",
                invoked && AsfrRc2RjwCounter.UpdateRecordsCallCount == 1 && (expectActive ? delta : !delta),
                "calls=" + AsfrRc2RjwCounter.UpdateRecordsCallCount + " adultId=" + adultCtrl.ThingID
                + " shame=" + s0.ToString("F4", CultureInfo.InvariantCulture) + "->" + s1.ToString("F4", CultureInfo.InvariantCulture)
                + " corr=" + c0.ToString("F4", CultureInfo.InvariantCulture) + "->" + c1.ToString("F4", CultureInfo.InvariantCulture));
            Finish();
        }

        // =========================================================================
        // TRACK C: R6 Real Doctor Carry Pause + Auto/RightClick Repair + Cancel/Retry
        // =========================================================================
        private void TickCPausedSave()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                IntVec3 basePos = FindOpenCell(map, 6);
                ClearArena(map, basePos, 6);
                statueVictim = SpawnHumanWithFaction(map, basePos, 26f, "Rc2StatueVictim", Faction.OfPlayer);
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
                if (targetStatue == null) { if (subTick > 90) { Check("RC2_C_Materialize", false, "Timeout"); Finish(); } return; }
                hpMaxObserved = targetStatue.EffectiveMaxHitPoints;
                targetStatue.TakeDamage(new DamageInfo(DamageDefOf.Blunt, Mathf.RoundToInt(hpMaxObserved * 0.30f)));
                ThingDef antDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName, true);
                Thing a1 = ThingMaker.MakeThing(antDef); a1.stackCount = 1; GenSpawn.Spawn(a1, targetStatue.Position + new IntVec3(3, 0, 0), map);
                Thing a2 = ThingMaker.MakeThing(antDef); a2.stackCount = 1; GenSpawn.Spawn(a2, targetStatue.Position + new IntVec3(4, 0, 0), map);

                doctor1 = SpawnCapableHuman(map, targetStatue.Position + new IntVec3(5, 0, 0), 30f, "Rc2Doc1", WorkTags.Caring, Faction.OfPlayer);
                ConfigureOnlyWork(doctor1, WorkTypeDefOf.Doctor, SkillDefOf.Medicine, 14);
                doctor2 = SpawnCapableHuman(map, targetStatue.Position + new IntVec3(6, 0, 0), 31f, "Rc2Doc2", WorkTags.Caring, Faction.OfPlayer);
                ConfigureOnlyWork(doctor2, WorkTypeDefOf.Doctor, SkillDefOf.Medicine, 14);
                builder1 = SpawnHumanWithFaction(map, targetStatue.Position + new IntVec3(-2, 0, 0), 29f, "Rc2Builder1", Faction.OfPlayer);
                ConfigureOnlyWork(builder1, WorkTypeDefOf.Construction, SkillDefOf.Construction, 14);
                builder2 = SpawnHumanWithFaction(map, targetStatue.Position + new IntVec3(-3, 0, 0), 29f, "Rc2Builder2", Faction.OfPlayer);
                ConfigureOnlyWork(builder2, WorkTypeDefOf.Construction, SkillDefOf.Construction, 14);

                if (builder1.drafter != null) builder1.drafter.Drafted = true;
                if (builder2.drafter != null) builder2.drafter.Drafted = true;
                if (doctor2.drafter != null) doctor2.drafter.Drafted = true;

                targetStatue.GrantCurrentUnsealRiskConsent();
                targetStatue.UnsealDesignated = true;
                WorkGiverDef unsealWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_UnsealStatueWork", true);
                Job uJob = ((WorkGiver_Scanner)unsealWg.Worker).JobOnThing(doctor1, targetStatue, false);
                bool took = uJob != null && doctor1.jobs.TryTakeOrderedJob(uJob, JobTag.Misc);
                Check("RC2_C_DocStartRealUnseal", took && CountAntidotesOnMapAndCarried(map) == 2,
                    "statue=" + targetStatue.ThingID + " origPawnId=" + origPawnId + " hp=" + targetStatue.HitPoints + "/" + hpMaxObserved);
                step = 2; subTick = 0; return;
            }
            if (step == 2)
            {
                subTick++;
                var drv = doctor1.jobs.curDriver as JobDriver_UnsealStatue;
                bool carrying = doctor1.carryTracker != null && doctor1.carryTracker.CarriedThing != null
                    && doctor1.carryTracker.CarriedThing.def.defName == AsfrSolidificationRules.AntidoteItemDefName;
                if (drv != null && carrying && doctor1.Position.AdjacentTo8WayOrInside(targetStatue.Position) && drv.CurToilIndex >= 3)
                {
                    targetStatue.TakeDamage(new DamageInfo(DamageDefOf.Blunt, 30f));
                    step = 3; subTick = 0; return;
                }
                if (subTick > 600) { Check("RC2_C_DocReachWait", false, "Timeout"); Finish(); }
                return;
            }
            if (step == 3)
            {
                subTick++;
                var drv = doctor1.jobs.curDriver as JobDriver_UnsealStatue;
                if (drv != null && drv.IsPausedForRisk)
                {
                    Pawn res = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                    Check("RC2_C_NaturalRiskPauseVerified",
                        drv.IsPausedForRisk && ReferenceEquals(res, doctor1) && CountAntidotesOnMapAndCarried(map) == 2,
                        "statue=" + targetStatue.ThingID + " hp=" + targetStatue.HitPoints + "/" + hpMaxObserved + " reserver=" + res.ThingID);
                    if (builder1.drafter != null) builder1.drafter.Drafted = false;
                    if (doctor2.drafter != null) doctor2.drafter.Drafted = false;
                    WriteMeta("RC2_C_OrigPawnId", origPawnId.ToString(CultureInfo.InvariantCulture));
                    GameDataSaveLoader.SaveGame("RC2_C_Paused");
                    Finish();
                    return;
                }
                if (subTick > 40) { Check("RC2_C_NaturalRiskPauseVerified", false, "Did not pause"); Finish(); }
            }
        }

        private void TickCB1AutoLoad()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                origPawnId = int.Parse(ReadMeta("RC2_C_OrigPawnId"), CultureInfo.InvariantCulture);
                targetStatue = FindStatueForOriginal(map, origPawnId);
                doctor1 = FindColonistByIdOrNick(map, null, "Rc2Doc1");
                doctor2 = FindColonistByIdOrNick(map, null, "Rc2Doc2");
                builder1 = FindColonistByIdOrNick(map, null, "Rc2Builder1");
                builder2 = FindColonistByIdOrNick(map, null, "Rc2Builder2");

                var drv = doctor1 != null ? doctor1.jobs.curDriver as JobDriver_UnsealStatue : null;
                Pawn res = targetStatue != null ? map.reservationManager.FirstRespectedReserver(targetStatue, builder1) : null;
                Check("RC2_CB1_ColdLoadPaused", targetStatue != null && drv != null && drv.IsPausedForRisk && ReferenceEquals(res, doctor1) && CountAntidotesOnMapAndCarried(map) == 2,
                    "statue=" + (targetStatue != null ? targetStatue.ThingID : "null") + " hp=" + (targetStatue != null ? targetStatue.HitPoints.ToString() : "0"));
                if (targetStatue == null || drv == null) { Finish(); return; }

                WorkGiverDef unsWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_UnsealStatueWork", true);
                Check("RC2_CB1_SecondDoctorExcluded",
                    ((WorkGiver_Scanner)unsWg.Worker).JobOnThing(doctor2, targetStatue, false) == null
                    && ((WorkGiver_Scanner)unsWg.Worker).JobOnThing(doctor2, targetStatue, true) == null, "d2Auto=null d2Forced=null");

                hpBeforeRepair = targetStatue.HitPoints;
                if (builder1.drafter != null) builder1.drafter.Drafted = false;
                if (builder2.drafter != null) builder2.drafter.Drafted = true;
                builder1.jobs.EndCurrentJob(JobCondition.InterruptForced, false);
                step = 1; subTick = 0; return;
            }
            if (step == 1)
            {
                subTick++;
                if (!repairObserved && builder1.CurJobDef != null && builder1.CurJobDef.defName == AsfrSolidificationRules.RepairStatueJobDefName)
                {
                    repairObserved = true;
                    repairJobId = builder1.CurJob.loadID;
                    Check("RC2_CB1_Builder1AutoRepair", !builder1.CurJob.playerForced,
                        "builder=" + builder1.ThingID + " loadID=" + repairJobId + " playerForced=" + builder1.CurJob.playerForced);

                    // Auto exclusion of Builder2 (without breaking Doctor1's reservation via forced bug; forced bug is already documented separately)
                    if (builder2.drafter != null) builder2.drafter.Drafted = false;
                    WorkGiverDef repWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_RepairStatueWork", true);
                    Job b2Auto = ((WorkGiver_Scanner)repWg.Worker).JobOnThing(builder2, targetStatue, false);
                    Check("RC2_CB1_SecondBuilderAutoExcluded", b2Auto == null, "b2Auto=" + (b2Auto == null ? "null" : b2Auto.def.defName));
                    secondBuilderChecked = true;
                }
                if (targetStatue != null && !targetStatue.Destroyed && targetStatue.HitPoints > hpAfterRepair) hpAfterRepair = targetStatue.HitPoints;
                if (targetStatue.Destroyed)
                {
                    int relCnt = CountSpawnedPawnsWithId(map, origPawnId);
                    Pawn rel = FindSpawnedPawnById(map, origPawnId);
                    int antLeft = CountAntidotesOnMapAndCarried(map);
                    Check("RC2_CB1_AutoRepairResumedUnsealUnique",
                        repairObserved && secondBuilderChecked && hpAfterRepair > hpBeforeRepair && relCnt == 1 && rel != null && AsfrApi.IsRecovering(rel) && antLeft == 1,
                        "hpBefore=" + hpBeforeRepair + " hpPeak=" + hpAfterRepair + " relCnt=" + relCnt + " antLeft=" + antLeft);
                    Finish();
                    return;
                }
                if (subTick > 4500) { Check("RC2_CB1_AutoRepairResumedUnsealUnique", false, "Timeout"); Finish(); }
            }
        }

        private void TickCB2ForceCancel()
        {
            Map map = Find.CurrentMap;
            if (step == 0)
            {
                origPawnId = int.Parse(ReadMeta("RC2_C_OrigPawnId"), CultureInfo.InvariantCulture);
                targetStatue = FindStatueForOriginal(map, origPawnId);
                doctor1 = FindColonistByIdOrNick(map, null, "Rc2Doc1");
                doctor2 = FindColonistByIdOrNick(map, null, "Rc2Doc2");
                builder1 = FindColonistByIdOrNick(map, null, "Rc2Builder1");
                builder2 = FindColonistByIdOrNick(map, null, "Rc2Builder2");
                if (builder1.drafter != null) builder1.drafter.Drafted = true;
                if (builder2.drafter != null) builder2.drafter.Drafted = true;
                if (doctor2.drafter != null) doctor2.drafter.Drafted = true;
                targetStatue.CancelUnsealOrderAndConsent();
                step = 1; subTick = 0; return;
            }
            if (step == 1)
            {
                subTick++;
                if (!(doctor1.jobs.curDriver is JobDriver_UnsealStatue) && subTick >= 5)
                {
                    Pawn res = map.reservationManager.FirstRespectedReserver(targetStatue, builder1);
                    Check("RC2_CB2_CancelNoLossAndRelease", res == null && CountAntidotesOnMapAndCarried(map) == 2 && targetStatue.HasInnerPawn,
                        "reserver=" + (res == null ? "null" : res.ThingID) + " antidotes=" + CountAntidotesOnMapAndCarried(map));
                    targetStatue.GrantCurrentUnsealRiskConsent();
                    targetStatue.UnsealDesignated = true;
                    WorkGiverDef unsealWg = DefDatabase<WorkGiverDef>.GetNamed("MEASFR_UnsealStatueWork", true);
                    Job retryJob = ((WorkGiver_Scanner)unsealWg.Worker).JobOnThing(doctor1, targetStatue, false);
                    bool took = retryJob != null && doctor1.jobs.TryTakeOrderedJob(retryJob, JobTag.Misc);
                    Check("RC2_CB2_RetryStarted", took, "job=" + (retryJob != null ? retryJob.def.defName + "#" + retryJob.loadID : "null"));
                    step = 2; subTick = 0; return;
                }
                if (subTick > 100) { Check("RC2_CB2_CancelNoLossAndRelease", false, "Timeout"); Finish(); }
                return;
            }
            if (step == 2)
            {
                subTick++;
                var drv = doctor1.jobs.curDriver as JobDriver_UnsealStatue;
                bool carrying = doctor1.carryTracker != null && doctor1.carryTracker.CarriedThing != null
                    && doctor1.carryTracker.CarriedThing.def.defName == AsfrSolidificationRules.AntidoteItemDefName;
                if (!retryPauseTriggered && drv != null && carrying && doctor1.Position.AdjacentTo8WayOrInside(targetStatue.Position) && drv.CurToilIndex >= 3)
                {
                    retryPauseTriggered = true;
                    targetStatue.TakeDamage(new DamageInfo(DamageDefOf.Blunt, 30f));
                    subTick = 0; return;
                }
                if (retryPauseTriggered && drv != null && drv.IsPausedForRisk)
                {
                    hpBeforeRepair = targetStatue.HitPoints;
                    if (builder1.drafter != null) builder1.drafter.Drafted = false;
                    string expectedPrefix = MindExpansionText.T("MEASFR_Float_PrioritizeRepairStatue", targetStatue.LabelShort);
                    FloatMenuOption repairOpt = null;
                    foreach (FloatMenuOption opt in targetStatue.GetFloatMenuOptions(builder1))
                    {
                        if (opt != null && opt.action != null && opt.Label == expectedPrefix) { repairOpt = opt; break; }
                    }
                    bool invoked = false;
                    if (repairOpt != null)
                    {
                        repairOpt.action();
                        invoked = builder1.CurJobDef != null && builder1.CurJobDef.defName == AsfrSolidificationRules.RepairStatueJobDefName;
                    }
                    Check("RC2_CB2_RightClickRepairDispatched", repairOpt != null && invoked,
                        "job=" + (builder1.CurJob != null ? builder1.CurJobDef.defName + "#" + builder1.CurJob.loadID : "null") + " hpBefore=" + hpBeforeRepair);
                    step = 3; subTick = 0; return;
                }
                if (subTick > 600) { Check("RC2_CB2_RightClickRepairDispatched", false, "Timeout"); Finish(); }
                return;
            }
            if (step == 3)
            {
                subTick++;
                if (!targetStatue.Destroyed && targetStatue.HitPoints > hpAfterRepair) hpAfterRepair = targetStatue.HitPoints;
                if (targetStatue.Destroyed)
                {
                    int relCnt = CountSpawnedPawnsWithId(map, origPawnId);
                    Pawn rel = FindSpawnedPawnById(map, origPawnId);
                    int antLeft = CountAntidotesOnMapAndCarried(map);
                    Check("RC2_CB2_RightClickRepairResumedUnsealUnique",
                        hpAfterRepair > hpBeforeRepair && relCnt == 1 && rel != null && AsfrApi.IsRecovering(rel) && antLeft == 1,
                        "hpBefore=" + hpBeforeRepair + " hpPeak=" + hpAfterRepair + " relCnt=" + relCnt + " antLeft=" + antLeft);
                    Finish();
                    return;
                }
                if (subTick > 4500) { Check("RC2_CB2_RightClickRepairResumedUnsealUnique", false, "Timeout"); Finish(); }
            }
        }

        // =========================================================================
        // HELPERS
        // =========================================================================
        private static Faction FindHostileHumanFaction()
        {
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (f != null && !f.IsPlayer && f.HostileTo(Faction.OfPlayer) && f.def != null && f.def.humanlikeFaction)
                {
                    return f;
                }
            }
            return Faction.OfPirates;
        }

        private static Verb EquipSteelificationLance(Pawn p)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamed(AsfrSteelificationLanceRules.DefName, true);
            Apparel lance = (Apparel)ThingMaker.MakeThing(def);
            p.apparel.Wear(lance, false, false);
            var reload = lance.TryGetComp<CompApparelReloadable>();
            if (reload != null && reload.AllVerbs != null && reload.AllVerbs.Count > 0)
            {
                return reload.AllVerbs[0];
            }
            return null;
        }

        private static void EquipPrimaryAutopistol(Pawn p)
        {
            ThingDef pistolDef = DefDatabase<ThingDef>.GetNamed("Gun_Autopistol", true);
            ThingWithComps gun = (ThingWithComps)ThingMaker.MakeThing(pistolDef);
            if (p.equipment.Primary != null) p.equipment.DestroyEquipment(p.equipment.Primary);
            p.equipment.AddEquipment(gun);
        }

        private void EquipAndThrowGrenade(Pawn p, IntVec3 targetCell)
        {
            if (p.CurJob != null) p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            ThingDef grenDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.GrenadeDefName, true);
            ThingWithComps gren = (ThingWithComps)ThingMaker.MakeThing(grenDef);
            if (p.equipment.Primary != null) p.equipment.DestroyEquipment(p.equipment.Primary);
            p.equipment.AddEquipment(gren);
            Verb verb = p.equipment.PrimaryEq.PrimaryVerb;
            verb.OrderForceTarget(new LocalTargetInfo(targetCell));
            if (p.CurJob != null && p.CurJobDef == JobDefOf.AttackStatic) p.CurJob.maxNumStaticAttacks = 1;
            LogLine("RC2_THROW_ORDER tick=" + Find.TickManager.TicksGame + " verb=" + verb.GetType().Name + " target=" + targetCell);
        }

        private static Hediff_AsfrTempPetrification GetTempHediff(Pawn p)
        {
            if (p == null || p.health == null || p.health.hediffSet == null) return null;
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(AsfrTempPetrificationRules.HediffDefName);
            return def != null ? p.health.hediffSet.GetFirstHediffOfDef(def) as Hediff_AsfrTempPetrification : null;
        }

        private static Pawn SpawnHumanWithFaction(Map map, IntVec3 cell, float bioAge, string nick, Faction faction)
        {
            PawnKindDef kind = faction == Faction.OfPlayer ? PawnKindDefOf.Colonist : PawnKindDefOf.Pirate;
            var req = new PawnGenerationRequest(
                kind, faction, PawnGenerationContext.NonPlayer,
                fixedBiologicalAge: bioAge, fixedChronologicalAge: bioAge,
                allowAddictions: false, forceGenerateNewPawn: true, canGeneratePawnRelations: false, allowFood: false);
            Pawn p = PawnGenerator.GeneratePawn(req);
            p.Name = new NameTriple(nick, nick, "Rc2");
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

        private static Pawn SpawnCow(Map map, IntVec3 cell, Faction faction)
        {
            PawnKindDef cowKind = DefDatabase<PawnKindDef>.GetNamed("Cow", true);
            var req = new PawnGenerationRequest(cowKind, faction, PawnGenerationContext.NonPlayer, fixedBiologicalAge: 3f, forceGenerateNewPawn: true);
            Pawn p = PawnGenerator.GeneratePawn(req);
            GenSpawn.Spawn(p, cell, map);
            return p;
        }

        private static void ConfigureOnlyWork(Pawn p, WorkTypeDef wt, SkillDef skill, int level)
        {
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitialize();
                foreach (WorkTypeDef def in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                {
                    p.workSettings.SetPriority(def, def == wt ? 1 : 0);
                }
            }
            if (p.skills != null && skill != null)
            {
                var sr = p.skills.GetSkill(skill);
                if (sr != null) sr.Level = level;
            }
        }

        private static void ClearArena(Map map, IntVec3 center, int radius)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                for (int dz = -radius; dz <= radius; dz++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    List<Thing> things = new List<Thing>(c.GetThingList(map));
                    for (int i = 0; i < things.Count; i++)
                    {
                        Thing t = things[i];
                        if (t == null || t.Destroyed || t is Pawn) continue;
                        if (t.def.category == ThingCategory.Building || t.def.category == ThingCategory.Plant || t.def.category == ThingCategory.Item)
                        {
                            t.Destroy(DestroyMode.Vanish);
                        }
                    }
                }
            }
        }

        private static IntVec3 FindOpenCell(Map map, int radius)
        {
            IntVec3 c = map.Center;
            for (int r = 0; r < 30; r++)
            {
                IntVec3 cand = c + new IntVec3(r, 0, 0);
                if (cand.InBounds(map) && cand.Standable(map) && !cand.Fogged(map)) return cand;
            }
            return c;
        }

        private static Thing_AsfrLivingStatue FindStatueForOriginal(Map map, int originalPawnId)
        {
            IReadOnlyList<Thing_AsfrLivingStatue> list = Thing_AsfrLivingStatue.GetStatuesOnMap(map);
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && !list[i].Destroyed && list[i].OriginalPawnId == originalPawnId) return list[i];
            }
            return null;
        }

        private static int CountStatuesForOriginal(Map map, int originalPawnId)
        {
            int count = 0;
            IReadOnlyList<Thing_AsfrLivingStatue> list = Thing_AsfrLivingStatue.GetStatuesOnMap(map);
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && !list[i].Destroyed && list[i].OriginalPawnId == originalPawnId) count++;
            }
            return count;
        }

        private static int CountSpawnedPawnsWithId(Map map, int pawnId)
        {
            int count = 0;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned) { if (p != null && p.thingIDNumber == pawnId) count++; }
            return count;
        }

        private static Pawn FindSpawnedPawnById(Map map, int pawnId)
        {
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned) { if (p != null && p.thingIDNumber == pawnId) return p; }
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
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.AntidoteItemDefName);
            if (def == null) return 0;
            foreach (Thing t in map.listerThings.ThingsOfDef(def)) { if (t != null && !t.Destroyed) total += t.stackCount; }
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p != null && p.carryTracker != null && p.carryTracker.CarriedThing != null && p.carryTracker.CarriedThing.def == def)
                {
                    total += p.carryTracker.CarriedThing.stackCount;
                }
            }
            return total;
        }

        private void WriteMeta(string key, string val)
        {
            if (string.IsNullOrEmpty(AsfrRc2Bootstrap.OutDir)) return;
            Directory.CreateDirectory(AsfrRc2Bootstrap.OutDir);
            File.WriteAllText(Path.Combine(AsfrRc2Bootstrap.OutDir, key + ".txt"), val, Encoding.UTF8);
        }

        private string ReadMeta(string key)
        {
            if (string.IsNullOrEmpty(AsfrRc2Bootstrap.OutDir)) return string.Empty;
            string p = Path.Combine(AsfrRc2Bootstrap.OutDir, key + ".txt");
            return File.Exists(p) ? File.ReadAllText(p, Encoding.UTF8).Trim() : string.Empty;
        }

        private void LogInProcessAssemblies()
        {
            string[] names = { "MindExpansion.Core", "MindExpansion.ASFR", "ASFR.Smoke", "0Harmony", "RJW" };
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = a.GetName().Name;
                for (int i = 0; i < names.Length; i++)
                {
                    if (string.Equals(n, names[i], StringComparison.OrdinalIgnoreCase))
                    {
                        string loc = string.Empty; string hash = "N/A";
                        try
                        {
                            loc = a.Location;
                            if (!string.IsNullOrEmpty(loc) && File.Exists(loc))
                            {
                                using (var sha = SHA256.Create())
                                using (var fs = File.OpenRead(loc))
                                {
                                    hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", string.Empty);
                                }
                            }
                        }
                        catch { }
                        LogLine("ASM name=" + n + " ver=" + a.GetName().Version + " sha256=" + hash + " path=" + loc);
                    }
                }
            }
        }

        private void Check(string name, bool ok, string detail)
        {
            if (ok) passed++; else failed++;
            string line = (ok ? "[PASS] " : "[FAIL] ") + name + " | " + detail;
            lines.Add(line);
            Log.Message("[RC2] " + line);
        }

        private void LogLine(string msg)
        {
            lines.Add("[INFO] " + msg);
            Log.Message("[RC2] " + msg);
        }

        private void Finish()
        {
            if (finished) return;
            finished = true;
            string summary = "[RC2] SUMMARY case=" + AsfrRc2Bootstrap.CaseName
                + " passed=" + passed + " failed=" + failed
                + " overall=" + (failed == 0 ? "PASS" : "FAIL");
            lines.Add(summary);
            Log.Message(summary);

            try
            {
                if (!string.IsNullOrEmpty(AsfrRc2Bootstrap.OutDir))
                {
                    Directory.CreateDirectory(AsfrRc2Bootstrap.OutDir);
                    File.WriteAllLines(Path.Combine(AsfrRc2Bootstrap.OutDir, "RC2_" + AsfrRc2Bootstrap.CaseName + "_Result.txt"), lines.ToArray(), Encoding.UTF8);
                }
            }
            catch (Exception ex) { Log.Error("[RC2] Failed writing result: " + ex); }

            Root.Shutdown();
        }
    }
}
