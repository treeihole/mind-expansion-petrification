using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using MindExpansion;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 R3 Final Integrated Real-Machine QA Runner:
    ///   -me-asfr-r3-live  : A1/A2/A3 (36-2A pre-commit counterattack & interrupt)
    ///                       + B1/B2 (36-2B animal reclamation + 35 human regression)
    ///                       + C1 (36-2C 45-species sample + exclusions + 0->0 pending)
    ///                       + V1 (36-V Mode C final integrated build noon screenshot)
    ///   -me-asfr-r3-cold1 : Cold reload verification of saved statues, dead reclaimed pawns,
    ///                       and Cobra/Hare unseal back to wild original identities.
    /// </summary>
    public static class AsfrR3IntegratedRunner
    {
        private const string Prefix = "[ASFR-R3] ";
        private const string SaveName = "ME_R3_Integrated";
        private const string MarkerFile = "ASFR_R3_Marker.txt";

        private static bool started;
        private static bool finished;
        private static bool coldMode;
        private static bool coldLoaded;
        private static int pass;
        private static int fail;
        private static Map map;
        private static IntVec3 origin;
        private static string shotsDir;

        private enum Phase
        {
            WaitReady,
            SetupArena,
            A1_StartAttempt,
            A1_WaitOutcome,
            A1_WaitPostInterrupt,
            A2_SuccessControlsStart,
            A2_SuccessControlsWait,
            A3_BoundaryChecksStart,
            A3_CancelWait,
            A3_WakeMidWorkWait,
            B1_ReclamationSetup,
            B1_PowerWarmup,
            B1_ReclamationWait,
            C1_SpeciesAndVisualSetup,
            V1_ScreenshotWait,
            SaveAndFinish,
            Cold1_VerifyAndUnseal,
            Cold1_WaitUnseal,
            Done
        }

        private static Phase phase = Phase.WaitReady;
        private static int phaseTick;
        private static int shotFrames;

        // A1 state
        private static int a1Attempt;
        private static Pawn a1Op;
        private static Pawn a1Thrumbo;
        private static Thing a1Vial;
        private static int a1VialsBefore;
        private static int a1MissCount;

        // A2 state
        private static Pawn a2Op;
        private static Pawn a2Rat;
        private static Pawn a2ThrAnesth;
        private static Pawn a2ThrSleep;
        private static Thing a2Vials;
        private static int a2Step;

        // A3 state
        private static Pawn a3Op;
        private static Pawn a3Hare;
        private static Thing a3Vials;
        private static Pawn a3WakeThr;
        private static bool a3WakeTriggered;
        private static bool a3WakeAttackSeen;

        // B1/B2 state
        private static Pawn b1Crafter;
        private static Pawn b1HumanSister;
        private static Building b1Smelter;
        private static Building b1Stonecutter;
        private static int b1CaseIdx;
        private static readonly List<ReclaimCase> reclaimCases = new List<ReclaimCase>();
        private static readonly List<int> deadReclaimedPawnIds = new List<int>();
        private static readonly List<SavedStatueRec> savedStatues = new List<SavedStatueRec>();

        // Cold1 state
        private static Pawn coldOp;
        private static Thing_AsfrLivingStatue coldUnsealStatue;
        private static Pawn coldUnsealPawn;
        private static int coldUnsealIdx;
        private static readonly List<SavedStatueRec> coldLoadedStatues = new List<SavedStatueRec>();
        private static readonly List<int> coldLoadedDeadIds = new List<int>();

        private sealed class ReclaimCase
        {
            public string label;
            public string kindDefName; // null for human
            public string materialDefName;
            public ThingDef expectedYieldDef;
            public int craftingSkill;
            public int expectedYield;
            public Pawn pawn;
            public Thing_AsfrLivingStatue statue;
            public int yieldBefore;
            public bool jobStarted;
        }

        private sealed class SavedStatueRec
        {
            public string species;
            public int pawnId;
            public string uid;
            public float bodySize;
        }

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
            started = true;
            finished = false;
            coldMode = false;
            pass = 0;
            fail = 0;
            phase = Phase.WaitReady;
            phaseTick = Now();
            AsfrAnimalCatalystTrace.Enabled = true;
            AsfrAnimalVisualPipeline.ActiveMode = AsfrAnimalVisualMode.SculptedMaterialC;
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R3Shots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=R3-Live shotsDir=" + shotsDir);
        }

        public static void BeginCold1()
        {
            started = true;
            finished = false;
            coldMode = true;
            coldLoaded = false;
            pass = 0;
            fail = 0;
            phase = Phase.Cold1_VerifyAndUnseal;
            phaseTick = Now();
            AsfrAnimalVisualPipeline.ActiveMode = AsfrAnimalVisualMode.SculptedMaterialC;
            Log.Message(Prefix + "START mode=R3-Cold1");
        }

        public static void OnCold1Loaded()
        {
            if (!coldMode || finished) return;
            coldLoaded = true;
            phaseTick = Now();
            Log.Message(Prefix + "COLD1_LOADED tick=" + phaseTick);
        }

        public static void Update()
        {
            if (!started || finished) return;
            if (Find.TickManager == null) return;
            if (phase == Phase.V1_ScreenshotWait)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                shotFrames++;
                string shotPath = Path.Combine(shotsDir, "V1_R3_Integrated_NewSpecies_ModeC.png");
                if (shotFrames == 5)
                {
                    ScreenCapture.CaptureScreenshot(shotPath);
                }
                else if (shotFrames >= 14)
                {
                    bool ready = File.Exists(shotPath) && new FileInfo(shotPath).Length > 2000;
                    if (ready || shotFrames >= 90)
                    {
                        Check("V1_INTEGRATED_NEW_SPECIES_MODE_C_SHOT", ready,
                            "bytes=" + (ready ? new FileInfo(shotPath).Length : 0) + " frames=" + shotFrames);
                        phase = Phase.SaveAndFinish;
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
            if (coldMode && !coldLoaded) return;
            try
            {
                switch (phase)
                {
                    case Phase.WaitReady:
                        if (Now() - phaseTick < 15) return;
                        phase = Phase.SetupArena;
                        break;
                    case Phase.SetupArena:
                        StepSetupArena();
                        break;
                    case Phase.A1_StartAttempt:
                        StepA1StartAttempt();
                        break;
                    case Phase.A1_WaitOutcome:
                        StepA1WaitOutcome();
                        break;
                    case Phase.A1_WaitPostInterrupt:
                        StepA1WaitPostInterrupt();
                        break;
                    case Phase.A2_SuccessControlsStart:
                        StepA2Start();
                        break;
                    case Phase.A2_SuccessControlsWait:
                        StepA2Wait();
                        break;
                    case Phase.A3_BoundaryChecksStart:
                        StepA3Start();
                        break;
                    case Phase.A3_CancelWait:
                        StepA3CancelWait();
                        break;
                    case Phase.A3_WakeMidWorkWait:
                        StepA3WakeMidWorkWait();
                        break;
                    case Phase.B1_ReclamationSetup:
                        StepB1Setup();
                        break;
                    case Phase.B1_PowerWarmup:
                        CompPowerTrader cpt = b1Smelter != null ? b1Smelter.GetComp<CompPowerTrader>() : null; if (cpt != null && !cpt.PowerOn && Now() - phaseTick < 90) { map.powerNetManager.UpdatePowerNetsAndConnections_First(); return; } if (Now() - phaseTick < 5) return;
                        StartReclaimCase(0);
                        phase = Phase.B1_ReclamationWait;
                        phaseTick = Now();
                        break;
                    case Phase.B1_ReclamationWait:
                        StepB1Wait();
                        break;
                    case Phase.C1_SpeciesAndVisualSetup:
                        StepC1AndV1Setup();
                        break;
                    case Phase.SaveAndFinish:
                        StepSaveAndFinish();
                        break;
                    case Phase.Cold1_VerifyAndUnseal:
                        if (Now() - phaseTick < 25) return;
                        StepCold1VerifyAndStartUnseal();
                        break;
                    case Phase.Cold1_WaitUnseal:
                        StepCold1WaitUnseal();
                        break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL EXCEPTION phase=" + phase + " | "
                    + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        // ==================== HELPERS ====================

        private static void StabilizeMap()
        {
            if (map == null || map.mapPawns == null) return;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (p == null || p.Destroyed || p.Dead) continue;
                if (p.Faction == Faction.OfPlayer)
                {
                    if (p.needs != null)
                    {
                        if (p.needs.food != null) p.needs.food.CurLevel = p.needs.food.MaxLevel;
                        if (p.needs.rest != null) p.needs.rest.CurLevel = p.needs.rest.MaxLevel;
                        if (p.needs.mood != null) p.needs.mood.CurLevel = p.needs.mood.MaxLevel;
                        if (p.needs.joy != null) p.needs.joy.CurLevel = p.needs.joy.MaxLevel;
                    }
                    if (p.InMentalState && p.mindState != null && p.mindState.mentalStateHandler != null)
                    {
                        p.mindState.mentalStateHandler.Reset();
                    }
                }
            }
        }

        private static void ClearArea(IntVec3 center, int rx, int rz)
        {
            TerrainDef tile = DefDatabase<TerrainDef>.GetNamedSilentFail("TileSlate") ?? TerrainDefOf.Soil;
            for (int dx = -rx; dx <= rx; dx++)
            {
                for (int dz = -rz; dz <= rz; dz++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    map.roofGrid.SetRoof(c, null);
                    map.terrainGrid.SetTerrain(c, tile);
                    foreach (Thing t in c.GetThingList(map).ToList())
                    {
                        if (t is Pawn) continue;
                        if (t.def != null && t.def.destroyable) t.Destroy(DestroyMode.Vanish);
                    }
                }
            }
        }

        private static Pawn SpawnColonist(IntVec3 cell, string name, int craftingSkill = 10)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, map.Tile,
                fixedBiologicalAge: 28f, allowAddictions: false, allowDead: false, allowDowned: false));
            foreach (Hediff h in p.health.hediffSet.hediffs.ToList()) p.health.RemoveHediff(h);
            p.Name = new NameSingle(name);
            GenSpawn.Spawn(p, cell, map);
            p.Position = cell;
            if (p.pather != null) p.pather.StopDead();
            if (p.playerSettings != null) p.playerSettings.hostilityResponse = HostilityResponseMode.Ignore;
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 0);
                p.workSettings.SetPriority(WorkTypeDefOf.Doctor, 0);
            }
            if (p.skills != null)
            {
                SkillRecord cr = p.skills.GetSkill(SkillDefOf.Crafting);
                if (cr != null) cr.Level = craftingSkill;
            }
            RestUtility.WakeUp(p, false);
            return p;
        }

        private static Pawn SpawnWildAnimal(string kindDefName, IntVec3 cell, float ageYears = 5f, Faction fac = null, bool juvenile = false)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(kindDefName);
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                kind, fac, PawnGenerationContext.NonPlayer, map.Tile,
                fixedBiologicalAge: juvenile ? 0.05f : ageYears, allowAddictions: false, allowDead: false, allowDowned: false));
            foreach (Hediff h in p.health.hediffSet.hediffs.ToList()) p.health.RemoveHediff(h);
            if (!juvenile && p.ageTracker != null && !p.ageTracker.Adult)
            {
                p.ageTracker.DebugSetAge((long)((p.ageTracker.AdultMinAge + 1f) * 3600000f));
            }
            GenSpawn.Spawn(p, cell, map);
            p.Position = cell;
            p.Rotation = Rot4.East;
            if (p.pather != null) p.pather.StopDead();
            return p;
        }

        private static Thing SpawnItem(string defName, IntVec3 cell, int count)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamed(defName);
            Thing t = ThingMaker.MakeThing(def);
            t.stackCount = count;
            GenSpawn.Spawn(t, cell, map);
            return t;
        }

        private static int CountMapDef(ThingDef def)
        {
            int total = 0;
            foreach (Thing t in map.listerThings.ThingsOfDef(def))
            {
                if (t != null && !t.Destroyed) total += t.stackCount;
            }
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p != null && p.carryTracker != null && p.carryTracker.CarriedThing != null
                    && p.carryTracker.CarriedThing.def == def)
                {
                    total += p.carryTracker.CarriedThing.stackCount;
                }
            }
            return total;
        }

        private static Hediff_AsfrSolidification SolidOf(Pawn p)
        {
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(AsfrSolidificationRules.HediffDefName);
            return p != null && def != null && p.health != null && p.health.hediffSet != null
                ? p.health.hediffSet.GetFirstHediffOfDef(def) as Hediff_AsfrSolidification
                : null;
        }

        private static bool FindMeleeLog(Pawn attacker, Pawn victim, int windowTicks, out int logId, out string ruleDefName, out bool isMissOrDodge)
        {
            logId = -1;
            ruleDefName = "none";
            isMissOrDodge = false;
            if (attacker == null || victim == null || Find.BattleLog == null) return false;
            FieldInfo rf = typeof(BattleLogEntry_MeleeCombat).GetField(
                "ruleDef", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            foreach (Battle b in Find.BattleLog.Battles)
            {
                if (b == null || b.Entries == null) continue;
                foreach (LogEntry le in b.Entries)
                {
                    if (le is BattleLogEntry_MeleeCombat mc
                        && le.Age <= windowTicks
                        && mc.Concerns(attacker) && mc.Concerns(victim))
                    {
                        logId = le.LogID;
                        RulePackDef rpd = rf != null ? rf.GetValue(mc) as RulePackDef : null;
                        ruleDefName = rpd != null ? rpd.defName : "unknown";
                        isMissOrDodge = ruleDefName.IndexOf("Miss", StringComparison.OrdinalIgnoreCase) >= 0
                            || ruleDefName.IndexOf("Dodge", StringComparison.OrdinalIgnoreCase) >= 0;
                        return true;
                    }
                }
            }
            return false;
        }

        // ==================== SETUP ====================

        private static void StepSetupArena()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("R3_MAP_READY", map != null);
            if (map == null) { Finish(); return; }

            map.fogGrid.ClearAllFog();
            // Lock 12:00 noon clear daylight
            if (Find.TickManager != null)
            {
                float curHour = GenLocalDate.HourFloat(map);
                int delta = Mathf.RoundToInt(((12f - curHour + 24f) % 24f) * 2500f);
                if (delta > 0) Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + delta);
            }
            if (map.weatherManager != null)
            {
                WeatherDef clear = DefDatabase<WeatherDef>.GetNamedSilentFail("Clear");
                if (clear != null) map.weatherManager.TransitionTo(clear);
            }

            // Clear all wild animals and anesthetize starter colonists out of the way
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (p == null || p.Destroyed) continue;
                if (p.Faction == null && p.RaceProps != null && p.RaceProps.Animal)
                {
                    p.Destroy(DestroyMode.Vanish);
                }
                else if (p.Faction == Faction.OfPlayer)
                {
                    p.Position = new IntVec3(5, 0, 5);
                    if (p.pather != null) p.pather.StopDead();
                    HealthUtility.TryAnesthetize(p);
                }
            }

            // Unlock unseal research for later COLD1 unseal test
            ResearchProjectDef unsealRes = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(AsfrSolidificationRules.ResearchDefName);
            if (unsealRes != null && !unsealRes.IsFinished && Find.ResearchManager != null)
            {
                Find.ResearchManager.FinishProject(unsealRes, false, null, false);
            }

            origin = map.Center;
            ClearArea(origin, 14, 12);
            a1Attempt = 0;
            a1MissCount = 0;
            phase = Phase.A1_StartAttempt;
            phaseTick = Now();
        }

        // ==================== A1: PRE-COMMIT COUNTERATTACK & REAL INTERRUPT ====================

        private static void StepA1StartAttempt()
        {
            a1Attempt++;
            if (a1Op != null && !a1Op.Destroyed) { if (a1Op.Spawned) a1Op.DeSpawn(DestroyMode.Vanish); a1Op.Destroy(DestroyMode.Vanish); }
            if (a1Thrumbo != null && !a1Thrumbo.Destroyed) { if (a1Thrumbo.Spawned) a1Thrumbo.DeSpawn(DestroyMode.Vanish); a1Thrumbo.Destroy(DestroyMode.Vanish); }

            ThingDef goldVialDef = DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial_Gold");
            foreach (Thing t in map.listerThings.ThingsOfDef(goldVialDef).ToList()) t.Destroy(DestroyMode.Vanish);

            a1Op = SpawnColonist(origin + new IntVec3(-2, 0, 0), "R3A1施药" + a1Attempt, 10);
            a1Thrumbo = SpawnWildAnimal("Thrumbo", origin + new IntVec3(0, 0, 0), 30f);
            a1Vial = SpawnItem("MEASFR_CatalystVial_Gold", origin + new IntVec3(-3, 0, 0), 3);
            a1VialsBefore = CountMapDef(goldVialDef);

            // Check high-risk float menu wording on attempt 1
            if (a1Attempt == 1)
            {
                List<FloatMenuOption> opts = new List<FloatMenuOption>();
                InvokeAnimalFloatMenu(a1Op, a1Thrumbo, opts);
                FloatMenuOption enabledOpt = opts.FirstOrDefault(o => o != null && o.action != null);
                bool mentionsInterrupt = enabledOpt != null && enabledOpt.Label != null
                    && (enabledOpt.Label.IndexOf("interrupt", StringComparison.OrdinalIgnoreCase) >= 0
                        || enabledOpt.Label.IndexOf("打断", StringComparison.Ordinal) >= 0);
                Check("A1_HIGH_RISK_MENU_WARNS_PRE_COMMIT_INTERRUPT", mentionsInterrupt,
                    "label=" + (enabledOpt != null ? enabledOpt.Label : "null"));
            }

            string failKey;
            Job job = JobDriver_AdministerAnimalCatalyst.CreateJob(a1Op, a1Thrumbo, a1Vial, out failKey);
            if (job == null)
            {
                Check("A1_JOB_CREATED_ATTEMPT_" + a1Attempt, false, "failKey=" + failKey);
                phase = Phase.A2_SuccessControlsStart;
                return;
            }
            a1Op.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            phase = Phase.A1_WaitOutcome;
            phaseTick = Now();
        }

        private static void StepA1WaitOutcome()
        {
            if (Now() - phaseTick < 15) return;
            bool jobRunning = a1Op != null && !a1Op.Dead && a1Op.CurJobDef != null
                && a1Op.CurJobDef.defName == AsfrSolidificationRules.AdministerAnimalCatalystJobDefName;

            if (jobRunning && Now() - phaseTick < 600) return;

            ThingDef goldVialDef = DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial_Gold");
            int vialsNow = CountMapDef(goldVialDef);
            bool applied = SolidOf(a1Thrumbo) != null;
            int logId;
            string rule;
            bool isMiss;
            bool sawSwing = FindMeleeLog(a1Thrumbo, a1Op, Now() - phaseTick + 20, out logId, out rule, out isMiss);
            bool opDamaged = a1Op == null || a1Op.Dead
                || a1Op.health.summaryHealth.SummaryHealthPercent < 0.999f
                || a1Op.health.hediffSet.BleedRateTotal > 0f;

            Info("A1_ATTEMPT_" + a1Attempt + "_RESULT", string.Format(CultureInfo.InvariantCulture,
                "applied={0} vials={1}->{2} sawSwing={3} logId={4} rule={5} isMiss={6} opDamaged={7}",
                applied, a1VialsBefore, vialsNow, sawSwing, logId, rule, isMiss, opDamaged));

            if (!applied && vialsNow == a1VialsBefore && sawSwing && !isMiss && opDamaged)
            {
                Check("A1_PRE_COMMIT_COUNTERATTACK_INTERRUPTED_INJECTION", true,
                    "attempt=" + a1Attempt + " logId=" + logId + " rule=" + rule
                    + " vials=" + a1VialsBefore + "->" + vialsNow + " applied=False");
                // Stop Thrumbo so it doesn't kill operator while we observe 150 post-interrupt ticks
                if (a1Thrumbo != null && a1Thrumbo.CurJobDef == JobDefOf.AttackMelee)
                {
                    a1Thrumbo.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                }
                phase = Phase.A1_WaitPostInterrupt;
                phaseTick = Now();
                return;
            }

            if (isMiss) a1MissCount++;
            if (a1Attempt < 4)
            {
                phase = Phase.A1_StartAttempt;
                phaseTick = Now();
                return;
            }

            Check("A1_PRE_COMMIT_COUNTERATTACK_INTERRUPTED_INJECTION", false,
                "attempts=" + a1Attempt + " misses=" + a1MissCount + " lastRule=" + rule + " applied=" + applied);
            phase = Phase.A2_SuccessControlsStart;
            phaseTick = Now();
        }

        private static void StepA1WaitPostInterrupt()
        {
            // Observe > 120 ticks (150 ticks) after interruption: no new solidification, vials conserved, no auto re-inject
            if (Now() - phaseTick < 150) return;
            ThingDef goldVialDef = DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial_Gold");
            int vialsAfter = CountMapDef(goldVialDef);
            bool stillNoHediff = SolidOf(a1Thrumbo) == null;
            bool noAutoReinject = a1Op == null || a1Op.Dead || a1Op.CurJobDef == null
                || a1Op.CurJobDef.defName != AsfrSolidificationRules.AdministerAnimalCatalystJobDefName;
            bool targetUnreserved = a1Thrumbo == null || !map.reservationManager.IsReserved(a1Thrumbo);

            Check("A1_POST_INTERRUPT_150T_CONSERVED_NO_REINJECT",
                stillNoHediff && vialsAfter == a1VialsBefore && noAutoReinject && targetUnreserved,
                "noHediff=" + stillNoHediff + " vials=" + a1VialsBefore + "->" + vialsAfter
                + " noReinject=" + noAutoReinject + " unreserved=" + targetUnreserved);

            if (a1Op != null && !a1Op.Destroyed) { if (a1Op.Spawned) a1Op.DeSpawn(DestroyMode.Vanish); a1Op.Destroy(DestroyMode.Vanish); }
            if (a1Thrumbo != null && !a1Thrumbo.Destroyed) { if (a1Thrumbo.Spawned) a1Thrumbo.DeSpawn(DestroyMode.Vanish); a1Thrumbo.Destroy(DestroyMode.Vanish); }
            phase = Phase.A2_SuccessControlsStart;
            phaseTick = Now();
        }

        // ==================== A2: SUCCESS CONTROLS (LOW-RISK, ANESTHETIZED, SLEEPING) ====================

        private static void StepA2Start()
        {
            StabilizeMap();
            ThingDef marbleVialDef = DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial");
            foreach (Thing t in map.listerThings.ThingsOfDef(marbleVialDef).ToList()) t.Destroy(DestroyMode.Vanish);

            a2Op = SpawnColonist(origin + new IntVec3(-2, 0, 2), "R3A2对照", 10);
            a2Rat = SpawnWildAnimal("Rat", origin + new IntVec3(0, 0, 2), 3f);
            a2ThrAnesth = SpawnWildAnimal("Thrumbo", origin + new IntVec3(0, 0, -2), 30f);
            HealthUtility.TryAnesthetize(a2ThrAnesth);
            a2ThrSleep = SpawnWildAnimal("Thrumbo", origin + new IntVec3(3, 0, -2), 30f);
            if (a2ThrSleep.needs != null && a2ThrSleep.needs.rest != null) a2ThrSleep.needs.rest.CurLevel = 0.01f;
            a2ThrSleep.jobs.StartJob(JobMaker.MakeJob(JobDefOf.LayDown, a2ThrSleep.Position), JobCondition.InterruptForced);

            a2Vials = SpawnItem("MEASFR_CatalystVial", origin + new IntVec3(-3, 0, 2), 5);
            a2Step = 0;
            string fk;
            Job j = JobDriver_AdministerAnimalCatalyst.CreateJob(a2Op, a2Rat, a2Vials, out fk);
            a2Op.jobs.TryTakeOrderedJob(j, JobTag.Misc);
            phase = Phase.A2_SuccessControlsWait;
            phaseTick = Now();
        }

        private static void StepA2Wait()
        {
            Pawn curTarget = a2Step == 0 ? a2Rat : (a2Step == 1 ? a2ThrAnesth : a2ThrSleep);
            Hediff_AsfrSolidification h = SolidOf(curTarget);
            if (h == null && Now() - phaseTick < 700) return;

            ThingDef marbleVialDef = DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial");
            int vialsNow = CountMapDef(marbleVialDef);
            int expectedVials = 5 - (a2Step + 1);
            bool noAttack = curTarget != null && curTarget.CurJobDef != JobDefOf.AttackMelee;

            if (a2Step == 0)
            {
                Check("A2_LOW_RISK_RAT_SUCCEEDS_NO_COUNTERATTACK",
                    h != null && vialsNow == expectedVials && noAttack,
                    "sev=" + (h != null ? h.Severity.ToString("F2", CultureInfo.InvariantCulture) : "null") + " vials=" + vialsNow);
                a2Step = 1;
                string fk;
                a2Op.jobs.TryTakeOrderedJob(JobDriver_AdministerAnimalCatalyst.CreateJob(a2Op, a2ThrAnesth, a2Vials, out fk), JobTag.Misc);
                phaseTick = Now();
                return;
            }
            if (a2Step == 1)
            {
                Check("A2_ANESTHETIZED_THRUMBO_SUCCEEDS_NO_COUNTERATTACK",
                    h != null && vialsNow == expectedVials && noAttack,
                    "sev=" + (h != null ? h.Severity.ToString("F2", CultureInfo.InvariantCulture) : "null") + " vials=" + vialsNow);
                a2Step = 2;
                if (a2ThrSleep.needs != null && a2ThrSleep.needs.rest != null) a2ThrSleep.needs.rest.CurLevel = 0.01f;
                if (RestUtility.Awake(a2ThrSleep)) a2ThrSleep.jobs.StartJob(JobMaker.MakeJob(JobDefOf.LayDown, a2ThrSleep.Position), JobCondition.InterruptForced);
                string fk;
                a2Op.jobs.TryTakeOrderedJob(JobDriver_AdministerAnimalCatalyst.CreateJob(a2Op, a2ThrSleep, a2Vials, out fk), JobTag.Misc);
                phaseTick = Now();
                return;
            }

            Check("A2_SLEEPING_THRUMBO_SUCCEEDS_STAYS_ASLEEP",
                h != null && vialsNow == expectedVials && noAttack && !RestUtility.Awake(a2ThrSleep),
                "sev=" + (h != null ? h.Severity.ToString("F2", CultureInfo.InvariantCulture) : "null")
                + " vials=" + vialsNow + " awake=" + RestUtility.Awake(a2ThrSleep));

            foreach (Pawn p in new[] { a2Op, a2Rat, a2ThrAnesth, a2ThrSleep })
            {
                if (p != null && !p.Destroyed) { if (p.Spawned) p.DeSpawn(DestroyMode.Vanish); p.Destroy(DestroyMode.Vanish); }
            }
            phase = Phase.A3_BoundaryChecksStart;
            phaseTick = Now();
        }

        // ==================== A3: BOUNDARIES (CANCEL + WAKE MID-WORK) ====================

        private static void StepA3Start()
        {
            StabilizeMap();
            ThingDef marbleVialDef = DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial");
            foreach (Thing t in map.listerThings.ThingsOfDef(marbleVialDef).ToList()) t.Destroy(DestroyMode.Vanish);

            a3Op = SpawnColonist(origin + new IntVec3(-2, 0, 0), "R3A3边界", 10);
            a3Hare = SpawnWildAnimal("Hare", origin + new IntVec3(0, 0, 0), 2f);
            a3Vials = SpawnItem("MEASFR_CatalystVial", origin + new IntVec3(-3, 0, 0), 3);
            string fk;
            Job j = JobDriver_AdministerAnimalCatalyst.CreateJob(a3Op, a3Hare, a3Vials, out fk);
            Check("A3_NEWLY_OPENED_HARE_JOB_CREATED", j != null, "failKey=" + fk);
            if (j != null) a3Op.jobs.TryTakeOrderedJob(j, JobTag.Misc);
            phase = Phase.A3_CancelWait;
            phaseTick = Now();
        }

        private static void StepA3CancelWait()
        {
            if (Now() - phaseTick < 40) return;
            // Cancel mid-job
            a3Op.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            ThingDef marbleVialDef = DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial");
            int vialsAfter = CountMapDef(marbleVialDef);
            Check("A3_CANCEL_CONSERVES_VIALS_AND_RELEASES_TARGET",
                vialsAfter == 3 && SolidOf(a3Hare) == null && !map.reservationManager.IsReserved(a3Hare),
                "vials=" + vialsAfter + " hediff=" + (SolidOf(a3Hare) != null));

            // Next: Mid-work wake-up on anesthetized Thrumbo
            a3Hare.DeSpawn(DestroyMode.Vanish); a3Hare.Destroy(DestroyMode.Vanish);
            a3WakeThr = SpawnWildAnimal("Thrumbo", origin + new IntVec3(0, 0, 0), 30f);
            HealthUtility.TryAnesthetize(a3WakeThr);
            a3WakeTriggered = false;
            a3WakeAttackSeen = false;
            Thing freshVial = map.listerThings.ThingsOfDef(marbleVialDef).FirstOrDefault();
            string fk;
            Job j2 = JobDriver_AdministerAnimalCatalyst.CreateJob(a3Op, a3WakeThr, freshVial, out fk);
            if (j2 != null) a3Op.jobs.TryTakeOrderedJob(j2, JobTag.Misc);
            phase = Phase.A3_WakeMidWorkWait;
            phaseTick = Now();
        }

        private static void StepA3WakeMidWorkWait()
        {
            // Once operator is adjacent and in work toil, wake up the Thrumbo mid-work!
            if (!a3WakeTriggered && a3Op.Position.DistanceTo(a3WakeThr.Position) <= 1.9f && Now() - phaseTick >= 35)
            {
                Hediff anesth = a3WakeThr.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Anesthetic);
                if (anesth != null) a3WakeThr.health.RemoveHediff(anesth);
                a3WakeTriggered = true;
                Info("A3_MID_WORK_WAKEUP_TRIGGERED", "tick=" + Now());
            }
            if (a3WakeTriggered && a3WakeThr.CurJobDef == JobDefOf.AttackMelee
                && a3WakeThr.CurJob != null && ReferenceEquals(a3WakeThr.CurJob.targetA.Thing, a3Op))
            {
                a3WakeAttackSeen = true;
            }
            if (!a3WakeAttackSeen && Now() - phaseTick < 400) return;

            Check("A3_MID_WORK_WAKEUP_TRIGGERS_COUNTERATTACK", a3WakeTriggered && a3WakeAttackSeen,
                "woke=" + a3WakeTriggered + " attackSeen=" + a3WakeAttackSeen);

            if (a3Op != null && !a3Op.Destroyed) { if (a3Op.Spawned) a3Op.DeSpawn(DestroyMode.Vanish); a3Op.Destroy(DestroyMode.Vanish); }
            if (a3WakeThr != null && !a3WakeThr.Destroyed) { if (a3WakeThr.Spawned) a3WakeThr.DeSpawn(DestroyMode.Vanish); a3WakeThr.Destroy(DestroyMode.Vanish); }
            phase = Phase.B1_ReclamationSetup;
            phaseTick = Now();
        }

        // ==================== B1 & B2: ANIMAL RECLAMATION + HUMAN #35 REGRESSION ====================

        private static void StepB1Setup()
        {
            StabilizeMap();
            ClearArea(origin, 14, 12);

            // Spawn full-charged Battery + ElectricSmelter + TableStonecutter on same power net (NO wood generator!)
            ThingDef vanoDef = DefDatabase<ThingDef>.GetNamed("VanometricPowerCell");
            ThingDef smeltDef = DefDatabase<ThingDef>.GetNamed("ElectricSmelter");
            ThingDef stoneDef = DefDatabase<ThingDef>.GetNamed("TableStonecutter");
            ThingDef conduitDef = DefDatabase<ThingDef>.GetNamed("PowerConduit");

            Building v1 = GenSpawn.Spawn(ThingMaker.MakeThing(vanoDef), origin + new IntVec3(-4, 0, -4), map) as Building;
            v1.SetFaction(Faction.OfPlayer);
            Building v2 = GenSpawn.Spawn(ThingMaker.MakeThing(vanoDef), origin + new IntVec3(-5, 0, -4), map) as Building;
            v2.SetFaction(Faction.OfPlayer);

            for (int x = -5; x <= 4; x++)
            {
                Building c = GenSpawn.Spawn(ThingMaker.MakeThing(conduitDef), origin + new IntVec3(x, 0, -4), map) as Building;
                c.SetFaction(Faction.OfPlayer);
            }

            b1Smelter = GenSpawn.Spawn(ThingMaker.MakeThing(smeltDef), origin + new IntVec3(0, 0, -4), map) as Building;
            b1Smelter.SetFaction(Faction.OfPlayer);
            b1Stonecutter = GenSpawn.Spawn(ThingMaker.MakeThing(stoneDef, ThingDefOf.WoodLog), origin + new IntVec3(4, 0, -4), map) as Building;
            b1Stonecutter.SetFaction(Faction.OfPlayer);

            for (int attempt = 0; attempt < 25; attempt++) { Pawn cand = SpawnColonist(origin + new IntVec3(-2, 0, -2), "R3工匠", 0); SkillRecord cr = cand.skills != null ? cand.skills.GetSkill(SkillDefOf.Crafting) : null; if (!cand.WorkTagIsDisabled(WorkTags.Crafting) && !cand.WorkTypeIsDisabled(WorkTypeDefOf.Crafting) && cr != null && !cr.TotallyDisabled) { cand.workSettings.SetPriority(WorkTypeDefOf.Crafting, 1); b1Crafter = cand; break; } cand.DeSpawn(DestroyMode.Vanish); cand.Destroy(DestroyMode.Vanish); }
            b1HumanSister = SpawnColonist(origin + new IntVec3(-5, 0, -2), "R3亲友妹", 5);

            reclaimCases.Clear();
            deadReclaimedPawnIds.Clear();

            // 1. Small animal loss: Rat (S=0.20) Gold, Skill 0 -> 2 Gold
            reclaimCases.Add(new ReclaimCase
            {
                label = "RAT_GOLD_SK0_LOSS",
                kindDefName = "Rat",
                materialDefName = "MEASFR_Gold",
                expectedYieldDef = ThingDefOf.Gold,
                craftingSkill = 0,
                expectedYield = 2
            });
            // 2. Giant animal cap profit: Thrumbo (S=4.00) Gold, Skill 15 -> 40 Gold
            reclaimCases.Add(new ReclaimCase
            {
                label = "THRUMBO_GOLD_SK15_PROFIT",
                kindDefName = "Thrumbo",
                materialDefName = "MEASFR_Gold",
                expectedYieldDef = ThingDefOf.Gold,
                craftingSkill = 15,
                expectedYield = 40
            });
            // 3. Stone giant animal: Megasloth (S=4.00) Marble, Skill 10 -> 35 BlocksMarble
            reclaimCases.Add(new ReclaimCase
            {
                label = "MEGASLOTH_MARBLE_SK10",
                kindDefName = "Megasloth",
                materialDefName = "MEASFR_Marble",
                expectedYieldDef = DefDatabase<ThingDef>.GetNamed("BlocksMarble"),
                craftingSkill = 10,
                expectedYield = 35
            });
            // 4. Human #35 regression: Adult Colonist Gold, Skill 10 -> 30 Gold + relative reaction
            reclaimCases.Add(new ReclaimCase
            {
                label = "HUMAN35_GOLD_SK10_REGRESSION",
                kindDefName = null,
                materialDefName = "MEASFR_Gold",
                expectedYieldDef = ThingDefOf.Gold,
                craftingSkill = 10,
                expectedYield = 30
            });

            b1CaseIdx = 0;
            phase = Phase.B1_PowerWarmup;
            phaseTick = Now();
        }

        private static void StartReclaimCase(int idx)
        {
            ReclaimCase rc = reclaimCases[idx];
            if (b1Crafter.skills != null)
            {
                b1Crafter.skills.GetSkill(SkillDefOf.Crafting).Level = rc.craftingSkill;
            }
            IntVec3 stCell = origin + new IntVec3(0, 0, -1);
            if (rc.kindDefName != null)
            {
                rc.pawn = SpawnWildAnimal(rc.kindDefName, stCell, 10f);
            }
            else
            {
                rc.pawn = SpawnColonist(stCell, "R3人形35回归", 5);
                if (b1HumanSister != null && b1HumanSister.relations != null)
                {
                    b1HumanSister.relations.AddDirectRelation(PawnRelationDefOf.Spouse, rc.pawn);
                }
            }

            AsfrApi.Apply(rc.pawn, rc.materialDefName, 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
            Thing_AsfrLivingStatue st;
            GameComponent_AsfrMigration.TryMaterializePawn(rc.pawn, out st, map, stCell);
            rc.statue = st;
            rc.yieldBefore = CountMapDef(rc.expectedYieldDef);

            AsfrReclamationOrder order;
            string reason;
            bool created = AsfrReclamationUi.TryCreateOrder(b1Crafter, st, null, out order, out reason);
            Building station = null;
            bool accepted = created && AsfrReclamationUi.TryAcceptOrder(order, b1Crafter, st, out station, out reason);
            if (accepted && order != null && station != null)
            {
                Job job = JobDriver_ReclaimStatue.CreateJob(order, st, station);
                if (job != null)
                {
                    b1Crafter.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                    rc.jobStarted = true;
                }
            }
            Check("B1_" + rc.label + "_ORDER_ACCEPTED", created && accepted && rc.jobStarted && order != null && order.outputCount == rc.expectedYield,
                "created=" + created + " accepted=" + accepted + " reason=" + reason
                + " out=" + (order != null ? order.outputCount : -1) + "/" + rc.expectedYield);
        }

        private static void StepB1Wait()
        {
            ReclaimCase rc = reclaimCases[b1CaseIdx];
            bool done = rc.pawn != null && rc.pawn.Dead && (rc.statue == null || rc.statue.Destroyed);
            if (!done && Now() - phaseTick < 2400) return;

            int yieldAfter = CountMapDef(rc.expectedYieldDef);
            int delta = yieldAfter - rc.yieldBefore;
            bool noCorpse = rc.pawn == null || rc.pawn.Corpse == null || rc.pawn.Corpse.Destroyed;
            bool noMeatOrLeather = !map.listerThings.AllThings.Any(t =>
                t != null && !t.Destroyed && t.Position.DistanceTo(origin) < 10f
                && t.def != null && (t.def.IsMeat || t.def.IsLeather || t.def.defName == "ThrumboHorn"));

            if (rc.kindDefName != null)
            {
                Check("B1_" + rc.label + "_DEAD_EXACT_YIELD_NO_BUTCHER",
                    done && delta == rc.expectedYield && noCorpse && noMeatOrLeather,
                    "dead=" + (rc.pawn != null && rc.pawn.Dead) + " yield=+" + delta + "/" + rc.expectedYield
                    + " noCorpse=" + noCorpse + " noButcher=" + noMeatOrLeather);
            }
            else
            {
                bool sisterReacted = b1HumanSister != null && b1HumanSister.needs != null
                    && b1HumanSister.needs.mood != null && b1HumanSister.needs.mood.thoughts != null
                    && b1HumanSister.needs.mood.thoughts.memories.Memories.Any(m => m != null && m.otherPawn == rc.pawn);
                Check("B2_HUMAN35_DEAD_EXACT_YIELD_AND_RELATIVE_REACTION",
                    done && delta == rc.expectedYield && noCorpse && sisterReacted,
                    "dead=" + (rc.pawn != null && rc.pawn.Dead) + " yield=+" + delta + "/" + rc.expectedYield
                    + " sisterReacted=" + sisterReacted);
            }

            if (rc.pawn != null) deadReclaimedPawnIds.Add(rc.pawn.thingIDNumber);

            b1CaseIdx++;
            if (b1CaseIdx < reclaimCases.Count)
            {
                StartReclaimCase(b1CaseIdx);
                phaseTick = Now();
                return;
            }

            phase = Phase.C1_SpeciesAndVisualSetup;
            phaseTick = Now();
        }

        // ==================== C1: 45-SPECIES SAMPLE + EXCLUSIONS + V1 NOON VISUAL ====================

        private static void StepC1AndV1Setup()
        {
            StabilizeMap();
            ClearArea(origin, 14, 10);
            if (b1Crafter != null && !b1Crafter.Destroyed) { b1Crafter.Position = origin + new IntVec3(-10, 0, -6); }
            if (b1HumanSister != null && !b1HumanSister.Destroyed) { b1HumanSister.Position = origin + new IntVec3(-10, 0, -5); }

            // 1. Verify exclusions (Chicken wildness=0, Megaspider insect, Boomalope special death, Tamed Rat, Juvenile Rat)
            Pawn pChicken = SpawnWildAnimal("Chicken", origin + new IntVec3(-8, 0, 5), 2f);
            Pawn pSpider = SpawnWildAnimal("Megaspider", origin + new IntVec3(-7, 0, 5), 5f);
            Pawn pBoom = SpawnWildAnimal("Boomalope", origin + new IntVec3(-6, 0, 5), 5f);
            Pawn pTame = SpawnWildAnimal("Rat", origin + new IntVec3(-5, 0, 5), 3f, Faction.OfPlayer);
            Pawn pJuv = SpawnWildAnimal("Rat", origin + new IntVec3(-4, 0, 5), 0.05f, null, true);

            bool allExcluded = !IsEligibleAnimal(pChicken)
                && !IsEligibleAnimal(pSpider)
                && !IsEligibleAnimal(pBoom)
                && !IsEligibleAnimal(pTame)
                && !IsEligibleAnimal(pJuv);
            Check("C1_EXCLUSIONS_CHICKEN_INSECT_BOOMALOPE_TAME_JUVENILE_REJECTED", allExcluded);
            foreach (Pawn p in new[] { pChicken, pSpider, pBoom, pTame, pJuv })
            {
                if (p != null && !p.Destroyed) { if (p.Spawned) p.DeSpawn(DestroyMode.Vanish); p.Destroy(DestroyMode.Vanish); }
            }

            // 2. Materialize 8 priority opened species side-by-side for C1 verification + V1 Mode C Noon Screenshot!
            string[] species = { "Cobra", "Hare", "Rat", "Wolf_Timber", "Muffalo", "Megasloth", "Elephant", "Thrumbo" };
            string[] mats = { "MEASFR_Gold", "MEASFR_Marble", "MEASFR_Gold", "MEASFR_Granite", "MEASFR_Silver", "MEASFR_Marble", "MEASFR_Granite", "MEASFR_Marble" };
            savedStatues.Clear();
            bool allEligibleAndEmpty = true;
            bool publicTouchBlocked = true;

            for (int i = 0; i < species.Length; i++)
            {
                int row = i < 4 ? 2 : -2;
                int col = -6 + (i % 4) * 4;
                IntVec3 cell = origin + new IntVec3(col, 0, row);
                Pawn a = SpawnWildAnimal(species[i], cell, 8f);
                bool elig = IsEligibleAnimal(a);
                AsfrApi.Apply(a, mats[i], 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
                Thing_AsfrLivingStatue st;
                bool matOk = GameComponent_AsfrMigration.TryMaterializePawn(a, out st, map, cell);
                if (st != null)
                {
                    // Test that public RecordPendingInteraction refuses to write subjective pending onto animal statue!
                    st.RecordPendingInteraction(AsfrStatueInteractionKind.Touch, b1Crafter, true, "R3Test");
                    if (st.PendingExperience.TotalCount != 0) publicTouchBlocked = false;
                    savedStatues.Add(new SavedStatueRec
                    {
                        species = species[i],
                        pawnId = a.thingIDNumber,
                        uid = st.StatueUid,
                        bodySize = st.BodySizeSnapshot
                    });
                }
                if (!elig || !matOk || st == null || !st.HasValidBodySizeSnapshot || !st.BodySizeSnapshotIsAnimal || st.PendingExperience.HasAny)
                {
                    allEligibleAndEmpty = false;
                    Info("C1_SPECIES_ISSUE_" + species[i], "elig=" + elig + " matOk=" + matOk);
                }
            }

            Check("C1_EIGHT_PRIORITY_SPECIES_MATERIALIZED_VALID_SNAPSHOT_EMPTY_PENDING",
                allEligibleAndEmpty && savedStatues.Count == 8, "count=" + savedStatues.Count);
            Check("C1_PUBLIC_RECORD_PENDING_REJECTED_ON_ANIMAL_STATUES", publicTouchBlocked);

            // Frame camera for V1 final integrated build Mode C noon-daylight screenshot
            if (Find.CameraDriver != null)
            {
                Find.CameraDriver.JumpToCurrentMapLoc(origin);
                Find.CameraDriver.SetRootPosAndSize(origin.ToVector3Shifted(), 11.5f);
            }
            shotFrames = 0;
            phase = Phase.V1_ScreenshotWait;
            phaseTick = Now();
        }

        private static void StepSaveAndFinish()
        {
            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile);
            List<string> lines = new List<string>();
            foreach (SavedStatueRec r in savedStatues)
            {
                lines.Add("STATUE|" + r.species + "|" + r.pawnId + "|" + r.uid + "|" + r.bodySize.ToString("R", CultureInfo.InvariantCulture));
            }
            foreach (int id in deadReclaimedPawnIds)
            {
                lines.Add("DEAD|" + id);
            }
            File.WriteAllLines(markerPath, lines.ToArray(), new UTF8Encoding(false));
            GameDataSaveLoader.SaveGame(SaveName);
            string savePath = GenFilePaths.FilePathForSavedGame(SaveName);
            Check("R3_INTEGRATED_SAVE_WRITTEN", File.Exists(savePath) && File.Exists(markerPath));
            Finish();
        }

        // ==================== COLD1: VERIFY PERSISTENCE + DEAD RECLAIMED + UNSEAL COBRA & HARE ====================

        private static void StepCold1VerifyAndStartUnseal()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile);
            coldLoadedStatues.Clear();
            coldLoadedDeadIds.Clear();
            if (File.Exists(markerPath))
            {
                foreach (string line in File.ReadAllLines(markerPath))
                {
                    string[] p = line.Split('|');
                    if (p.Length >= 5 && p[0] == "STATUE")
                    {
                        coldLoadedStatues.Add(new SavedStatueRec
                        {
                            species = p[1],
                            pawnId = int.Parse(p[2], CultureInfo.InvariantCulture),
                            uid = p[3],
                            bodySize = float.Parse(p[4], CultureInfo.InvariantCulture)
                        });
                    }
                    else if (p.Length >= 2 && p[0] == "DEAD")
                    {
                        coldLoadedDeadIds.Add(int.Parse(p[1], CultureInfo.InvariantCulture));
                    }
                }
            }

            Check("COLD1_MARKER_LOADED", coldLoadedStatues.Count == 8 && coldLoadedDeadIds.Count == 4,
                "statues=" + coldLoadedStatues.Count + " dead=" + coldLoadedDeadIds.Count);

            int persistedOk = 0;
            foreach (SavedStatueRec r in coldLoadedStatues)
            {
                Thing_AsfrLivingStatue st = map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>()
                    .FirstOrDefault(s => !s.Destroyed && s.StatueUid == r.uid);
                if (st != null && st.HasInnerPawn && st.InnerPawn.thingIDNumber == r.pawnId
                    && st.HasValidBodySizeSnapshot && Math.Abs(st.BodySizeSnapshot - r.bodySize) < 0.001f
                    && !st.PendingExperience.HasAny)
                {
                    persistedOk++;
                }
            }
            Check("COLD1_ALL_8_SPECIES_STATUES_PERSISTED_EMPTY_PENDING", persistedOk == 8, "ok=" + persistedOk + "/8");

            int deadStillNoShell = 0;
            foreach (int deadId in coldLoadedDeadIds)
            {
                bool anyShell = map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>()
                    .Any(s => !s.Destroyed && s.OriginalPawnId == deadId);
                if (!anyShell) deadStillNoShell++;
            }
            Check("COLD1_RECLAIMED_PAWNS_REMAIN_DEAD_ZERO_SHELLS", deadStillNoShell == 4, "ok=" + deadStillNoShell + "/4");

            // Unseal Cobra (idx 0) and Hare (idx 1) via real JobDriver_UnsealStatue
            coldUnsealIdx = 0;
            StartColdUnseal(coldUnsealIdx);
            phase = Phase.Cold1_WaitUnseal;
            phaseTick = Now();
        }

        private static void StartColdUnseal(int idx)
        {
            SavedStatueRec r = coldLoadedStatues[idx];
            coldUnsealStatue = map.listerThings.AllThings.OfType<Thing_AsfrLivingStatue>()
                .FirstOrDefault(s => !s.Destroyed && s.StatueUid == r.uid);
            coldUnsealPawn = coldUnsealStatue != null ? coldUnsealStatue.InnerPawn : null;
            if (coldOp == null || coldOp.Destroyed)
            {
                coldOp = SpawnColonist(coldUnsealStatue.Position + new IntVec3(1, 0, 0), "R3解封员", 10);
            }
            else
            {
                coldOp.Position = coldUnsealStatue.Position + new IntVec3(1, 0, 0);
            }
            Thing antidote = SpawnItem(AsfrSolidificationRules.AntidoteItemDefName, coldUnsealStatue.Position + new IntVec3(2, 0, 0), 1);
            Job j = JobDriver_UnsealStatue.CreateJob(coldUnsealStatue, antidote);
            if (j != null) coldOp.jobs.TryTakeOrderedJob(j, JobTag.Misc);
        }

        private static void StepCold1WaitUnseal()
        {
            bool released = coldUnsealStatue != null && coldUnsealStatue.Destroyed
                && coldUnsealPawn != null && coldUnsealPawn.Spawned && coldUnsealPawn.Map == map;
            if (!released && Now() - phaseTick < 1500) return;

            SavedStatueRec r = coldLoadedStatues[coldUnsealIdx];
            Check("COLD1_UNSEAL_" + r.species.ToUpperInvariant() + "_RESTORES_WILD_ORIGINAL_ID",
                released && coldUnsealPawn.thingIDNumber == r.pawnId && coldUnsealPawn.Faction == null,
                "pawn=" + (coldUnsealPawn != null ? coldUnsealPawn.thingIDNumber : -1) + "/" + r.pawnId
                + " faction=" + (coldUnsealPawn != null && coldUnsealPawn.Faction != null ? coldUnsealPawn.Faction.Name : "null"));

            coldUnsealIdx++;
            if (coldUnsealIdx < 2)
            {
                StartColdUnseal(coldUnsealIdx);
                phaseTick = Now();
                return;
            }

            Finish();
        }

        private static bool IsEligibleAnimal(Pawn p)
        {
            Type t = typeof(AsfrApi).Assembly.GetType("MindExpansion.ASFR.AsfrAnimalRules");
            MethodInfo m = t != null ? t.GetMethod("IsEligibleOpenAnimal", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static) : null;
            return m != null && (bool)m.Invoke(null, new object[] { p });
        }

        private static void InvokeAnimalFloatMenu(Pawn actor, Pawn animal, List<FloatMenuOption> opts)
        {
            Type t = typeof(AsfrApi).Assembly.GetType("MindExpansion.ASFR.AsfrAnimalCatalystUi");
            MethodInfo m = t != null ? t.GetMethod("GetFloatMenuOptions", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static) : null;
            IEnumerable<FloatMenuOption> res = m != null ? m.Invoke(null, new object[] { actor, animal }) as IEnumerable<FloatMenuOption> : null; if (res != null) opts.AddRange(res);
        }

        private static void Finish()
        {
            finished = true;
            phase = Phase.Done;
            AsfrAnimalCatalystTrace.Enabled = false;
            Log.Message(Prefix + "SUMMARY mode=" + (coldMode ? "R3-Cold1" : "R3-Live")
                + " total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            if (coldMode) SmokeRunner.EndR3Cold1(); else SmokeRunner.EndR3Live();
        }
    }
}
