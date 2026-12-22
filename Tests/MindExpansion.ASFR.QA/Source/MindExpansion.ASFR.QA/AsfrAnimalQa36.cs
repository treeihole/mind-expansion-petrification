using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.QA
{
    [StaticConstructorOnStartup]
    public static class AsfrAnimalQa36Bootstrap
    {
        static AsfrAnimalQa36Bootstrap()
        {
            AsfrAnimalQa36.Initialize();
        }
    }

    /// <summary>
    /// Opt-in Neon entry for M3.4 #36-1. It only runs inside a SandboxSave folder with
    /// -me-asfr-m36-animal (new sandbox game), -me-asfr-m36-reload (cold read #1) or
    /// -me-asfr-m36-reload2 (cold read #2). It creates its own arena, real wild animals,
    /// real flora, real vial items and uses the real production jobs for application,
    /// materialization, display carrying and unsealing. All IDs are logged and a marker
    /// file in the sandbox carries the expected IDs across processes.
    /// </summary>
    public static class AsfrAnimalQa36
    {
        public const string Prefix = "[ASFR36] ";
        public const string LiveSaveName = "ASFR36_AnimalLive";
        public const string FinalSaveName = "ASFR36_AnimalFinal";
        public const string MarkerFileName = "ASFR36-Animals.txt";
        private const int QuitFrames = 25;

        private enum RunMode { None, Live, Reload1, Reload2 }
        private enum TargetKind { RatNatural, ThrumboNatural, RatActive, ThrumboActive }

        private sealed class TargetSpec
        {
            public string key;
            public string defName;
            public int pawnId;
            public float bodySize;
            public string material;
            public string source;
            public int standThingId = -1;
        }

        private static RunMode mode;
        private static bool enabled;
        private static bool initialized;
        private static bool active;
        private static bool finished;
        private static int quitFrames = -1;
        private static int phase;
        private static int phaseTick;
        private static int checks;
        private static int checkFailures;
        private static bool counterattackJobSeen;
        private static bool counterattackHitSeen;

        private static Map map;
        private static IntVec3 arenaCenter;
        private static Pawn naturalRat;
        private static Pawn naturalThrumbo;
        private static Pawn activeRat;
        private static Pawn activeThrumbo;
        private static Pawn outsideRat;
        private static Pawn humanBystander;
        private static Pawn activeRatOperator;
        private static Pawn activeThrumboOperator;
        private static Pawn carryOperator;
        private static Thing goldVial;
        private static Thing silverVial;
        private static Thing_AsfrLivingStatue naturalRatStatue;
        private static Thing_AsfrLivingStatue naturalThrumboStatue;
        private static Thing_AsfrLivingStatue activeRatStatue;
        private static Thing_AsfrLivingStatue activeThrumboStatue;
        private static Building_AsfrDisplayStand ratStand;
        private static Building_AsfrDisplayStand thrumboStand;
        private static int liveMapId;
        private static int unsealIndex;
        private static Pawn unsealOriginal;
        private static Thing_AsfrLivingStatue unsealStatue;
        private static Thing unsealAntidote;
        private static List<TargetSpec> reloadTargets = new List<TargetSpec>();
        private static int ratStandId = -1;
        private static int thrumboStandId = -1;
        private static int reloadStartTick;

        public static bool Enabled { get { return enabled; } }

        public static void Initialize()
        {
            if (initialized)
            {
                return;
            }

            initialized = true;
            string[] args = Environment.GetCommandLineArgs();
            if (!IsSandboxSavePath())
            {
                return;
            }

            if (HasArg(args, "-me-asfr-m36-animal"))
            {
                mode = RunMode.Live;
            }
            else if (HasArg(args, "-me-asfr-m36-reload"))
            {
                mode = RunMode.Reload1;
            }
            else if (HasArg(args, "-me-asfr-m36-reload2"))
            {
                mode = RunMode.Reload2;
            }
            else
            {
                return;
            }

            enabled = true;
            try
            {
                Harmony harmony = new Harmony("xp.mindexpansion.asfr.animalqa36");
                MethodInfo finalize = AccessTools.Method(typeof(Game), "FinalizeInit");
                if (finalize != null)
                {
                    harmony.Patch(
                        finalize,
                        prefix: new HarmonyMethod(typeof(AsfrAnimalQa36), nameof(FinalizeInitPrefix)));
                }

                if (mode != RunMode.Live)
                {
                    MethodInfo menu = AccessTools.Method(typeof(MainMenuDrawer), "MainMenuOnGUI");
                    if (menu != null)
                    {
                        harmony.Patch(
                            menu,
                            postfix: new HarmonyMethod(typeof(AsfrAnimalQa36), nameof(MainMenuAutoLoadPostfix)));
                    }
                }

                Log.Message(Prefix + "entry armed mode=" + mode + " sandbox=" + GenFilePaths.SaveDataFolderPath);
            }
            catch (Exception ex)
            {
                enabled = false;
                Log.Error(Prefix + "RESULT=FAIL init " + ex);
                Application.Quit();
            }
        }

        public static void FinalizeInitPrefix()
        {
            if (!enabled || Current.Game == null)
            {
                return;
            }

            Game game = Current.Game;
            if (game.components == null)
            {
                game.components = new List<GameComponent>();
            }

            if (!game.components.OfType<AsfrAnimalQa36GameComponent>().Any())
            {
                game.components.Add(new AsfrAnimalQa36GameComponent(game));
            }
        }

        public static void MainMenuAutoLoadPostfix()
        {
            if (!enabled || mode == RunMode.Live || autoLoadAttempted)
            {
                return;
            }

            autoLoadAttempted = true;
            string saveName = mode == RunMode.Reload1 ? LiveSaveName : FinalSaveName;
            try
            {
                string path = GenFilePaths.FilePathForSavedGame(saveName);
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    Fail("missing save for auto-load: " + saveName + " path=" + path);
                    Finish();
                    return;
                }

                Log.Message(Prefix + "auto-loading " + saveName + " path=" + path);
                GameDataSaveLoader.LoadGame(saveName);
            }
            catch (Exception ex)
            {
                Fail("auto-load exception " + ex);
                Finish();
            }
        }

        private static bool autoLoadAttempted;

        public static void StartedNewGame()
        {
            if (!enabled || mode != RunMode.Live || active || finished)
            {
                return;
            }

            BeginRun();
            Info("new sandbox game started; mode=live");
        }

        public static void LoadedGame()
        {
            if (!enabled || mode == RunMode.Live || active || finished)
            {
                return;
            }

            BeginRun();
            reloadStartTick = Now();
            Info("cold read loaded mode=" + mode + " tick=" + reloadStartTick);
        }

        private static void BeginRun()
        {
            active = true;
            finished = false;
            quitFrames = -1;
            phase = 0;
            phaseTick = Now();
            checks = 0;
            checkFailures = 0;
            unsealIndex = 0;
            counterattackJobSeen = false;
            counterattackHitSeen = false;
            reloadTargets = new List<TargetSpec>();
            ratStandId = -1;
            thrumboStandId = -1;

            if (mode == RunMode.Live)
            {
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }
            }
            else if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }
        }

        public static void Tick()
        {
            if (!active || finished || Find.TickManager == null)
            {
                return;
            }

            try
            {
                int now = Now();
                if (mode == RunMode.Live)
                {
                    TickLive(now);
                }
                else if (mode == RunMode.Reload1)
                {
                    TickReload1(now);
                }
                else if (mode == RunMode.Reload2)
                {
                    TickReload2(now);
                }
            }
            catch (Exception ex)
            {
                Fail("unhandled " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        public static void Update()
        {
            if (quitFrames >= 0)
            {
                quitFrames--;
                if (quitFrames <= 0)
                {
                    quitFrames = -1;
                    Application.Quit();
                    return;
                }
            }

            if (active && !finished && Find.TickManager != null && Find.TickManager.CurTimeSpeed == TimeSpeed.Paused)
            {
                Find.TickManager.CurTimeSpeed =
                    mode == RunMode.Live && phase < 40 ? TimeSpeed.Normal : TimeSpeed.Ultrafast;
            }
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static bool HasArg(string[] args, string flag)
        {
            if (args == null)
            {
                return false;
            }

            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsSandboxSavePath()
        {
            try
            {
                string path = GenFilePaths.SaveDataFolderPath;
                if (string.IsNullOrEmpty(path))
                {
                    return false;
                }

                string full = Path.GetFullPath(path).TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                return string.Equals(
                    Path.GetFileName(full),
                    "SandboxSave",
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        private static void Check(string label, bool condition, string detail = "")
        {
            checks++;
            string line = Prefix + "CHECK " + label + " " + (condition ? "PASS" : "FAIL")
                + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail);
            if (condition)
            {
                Log.Message(line);
            }
            else
            {
                checkFailures++;
                Log.Error(line);
            }
        }

        private static void Fail(string message)
        {
            checks++;
            checkFailures++;
            Log.Error(Prefix + "CHECK harness " + "FAIL | " + message);
        }

        private static void Go(int nextPhase)
        {
            phase = nextPhase;
            phaseTick = Now();
        }

        private static void Finish()
        {
            if (finished)
            {
                return;
            }

            finished = true;
            active = false;
            string result = checkFailures == 0 && checks > 0 ? "PASS" : "FAIL";
            Info("SUMMARY mode=" + mode + " checks=" + checks + " failures=" + checkFailures);
            if (result == "PASS")
            {
                Log.Message(Prefix + "RESULT=" + result);
            }
            else
            {
                Log.Error(Prefix + "RESULT=" + result);
            }

            quitFrames = QuitFrames;
        }

        private static HediffDef SolidDef
        {
            get
            {
                return DefDatabase<HediffDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.HediffDefName);
            }
        }

        private static Hediff_AsfrSolidification SolidOf(Pawn pawn)
        {
            HediffDef def = SolidDef;
            return pawn != null && def != null && pawn.health != null && pawn.health.hediffSet != null
                ? pawn.health.hediffSet.GetFirstHediffOfDef(def, false) as Hediff_AsfrSolidification
                : null;
        }

        private static void ClearAllHediffs(Pawn pawn)
        {
            if (pawn == null || pawn.health == null || pawn.health.hediffSet == null)
            {
                return;
            }

            foreach (Hediff h in pawn.health.hediffSet.hediffs.ToList())
            {
                pawn.health.RemoveHediff(h);
            }
        }

        private static Pawn SpawnColonist(IntVec3 cell)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                fixedBiologicalAge: 28f,
                allowAddictions: false,
                allowDead: false,
                allowDowned: false));
            if (p == null)
            {
                return null;
            }

            ClearAllHediffs(p);
            GenSpawn.Spawn(p, cell, map);
            p.Position = cell;
            if (p.pather != null)
            {
                p.pather.StopDead();
            }

            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                p.workSettings.SetPriority(WorkTypeDefOf.Doctor, 0);
                p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 0);
            }

            RestUtility.WakeUp(p, false);
            Info("spawned colonist thing=" + p.thingIDNumber + " name=" + p.LabelShort
                + " cell=" + cell + " operator=" + p.IsColonistPlayerControlled);
            return p;
        }

        private static Pawn SpawnAnimal(string kindDefName, IntVec3 cell, float ageYears)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(kindDefName);
            if (kind == null)
            {
                Fail("missing PawnKindDef " + kindDefName);
                return null;
            }

            Pawn a = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                kind,
                null,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                fixedBiologicalAge: ageYears,
                allowAddictions: false,
                allowDead: false,
                allowDowned: false));
            if (a == null)
            {
                Fail("could not generate " + kindDefName);
                return null;
            }

            ClearAllHediffs(a);
            if (a.ageTracker != null && !a.ageTracker.Adult)
            {
                try
                {
                    a.ageTracker.DebugSetAge((long)((a.ageTracker.AdultMinAge + 1f) * 3600000f));
                }
                catch (Exception ex)
                {
                    Info("DebugSetAge failed for " + kindDefName + ": " + ex.GetType().Name);
                }
            }

            GenSpawn.Spawn(a, cell, map);
            a.Position = cell;
            a.Rotation = Rot4.South;
            if (a.pather != null)
            {
                a.pather.StopDead();
            }

            Info("spawned animal kind=" + kindDefName + " thing=" + a.thingIDNumber + " name=" + a.LabelShort
                + " cell=" + cell + " adult=" + (a.ageTracker != null && a.ageTracker.Adult)
                + " bodySize=" + F(a.BodySize) + " faction=" + (a.Faction != null ? a.Faction.GetUniqueLoadID() : "null"));
            return a;
        }

        private static Thing SpawnItem(string defName, IntVec3 cell, int count)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                Fail("missing item def " + defName);
                return null;
            }

            Thing t = ThingMaker.MakeThing(def);
            t.stackCount = count;
            GenSpawn.Spawn(t, cell, map);
            return t;
        }

        private static string F(float value)
        {
            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static bool TryFindArena(Map m, out IntVec3 center)
        {
            center = IntVec3.Invalid;
            int n = GenRadial.NumCellsInRadius(32f);
            for (int i = 0; i < n; i++)
            {
                IntVec3 candidate = m.Center + GenRadial.RadialPattern[i];
                if (!candidate.InBounds(m))
                {
                    continue;
                }

                bool ok = true;
                for (int dx = -8; dx <= 8 && ok; dx++)
                {
                    for (int dz = -8; dz <= 8 && ok; dz++)
                    {
                        IntVec3 c = candidate + new IntVec3(dx, 0, dz);
                        if (!c.InBounds(m) || c.GetEdifice(m) != null)
                        {
                            ok = false;
                            continue;
                        }

                        List<Thing> things = c.GetThingList(m);
                        for (int t = 0; t < things.Count; t++)
                        {
                            if (things[t] is Pawn)
                            {
                                ok = false;
                                break;
                            }
                        }
                    }
                }

                if (ok)
                {
                    center = candidate;
                    return true;
                }
            }

            return false;
        }

        private static void TickLive(int now)
        {
            if (phase == 0)
            {
                if (now - phaseTick < 20)
                {
                    return;
                }

                LiveSetup();
                if (!finished)
                {
                    Go(10);
                }

                return;
            }

            if (phase == 10)
            {
                Check("active_rat_real_job_started",
                    activeRatOperator != null && activeRatOperator.CurJobDef != null
                    && activeRatOperator.CurJobDef.defName == AsfrSolidificationRules.AdministerAnimalCatalystJobDefName
                    && activeRatOperator.CurJob != null
                    && ReferenceEquals(activeRatOperator.CurJob.targetA.Thing, activeRat),
                    activeRatOperator != null && activeRatOperator.CurJobDef != null
                        ? activeRatOperator.CurJobDef.defName : "null");
                Go(11);
                return;
            }

            if (phase == 11)
            {
                Hediff_AsfrSolidification h = SolidOf(activeRat);
                if (h == null)
                {
                    if (now - phaseTick > 900)
                    {
                        Check("active_rat_applied_in_time", false, "timed out");
                        Finish();
                    }

                    return;
                }

                Check("active_rat_applied_via_catalyst",
                    Math.Abs(h.Severity - AsfrSolidificationRules.CatalystSeverity) <= 0.03f
                    && h.MaterialDefName == "MEASFR_Gold"
                    && h.SourceKey == AsfrSolidificationRules.SourceCatalystKey,
                    "sev=" + F(h.Severity) + " material=" + h.MaterialDefName + " source=" + h.SourceKey);
                Check("active_applier_identity_persisted",
                    h.SourceActorPawnId == activeRatOperator.thingIDNumber
                    && h.SourceActorName == activeRatOperator.LabelShort,
                    "actorId=" + h.SourceActorPawnId + " name=" + h.SourceActorName);
                int goldAfter = goldVial != null && !goldVial.Destroyed ? goldVial.stackCount : 0;
                Check("active_rat_exactly_one_dose_consumed", goldAfter == 1, "originalStackAfter=" + goldAfter);
                Check("low_risk_rat_no_forged_counterattack",
                    activeRat != null && activeRat.CurJobDef != JobDefOf.AttackMelee && !activeRat.InMentalState);

                string reason;
                Job tJob = JobDriver_AdministerAnimalCatalyst.CreateJob(
                    activeThrumboOperator,
                    activeThrumbo,
                    silverVial,
                    out reason);
                Check("active_thrumbo_real_job_created", tJob != null, reason ?? string.Empty);
                if (tJob != null)
                {
                    activeThrumboOperator.jobs.TryTakeOrderedJob(tJob, JobTag.Misc);
                }
                Go(20);
                return;
            }

            if (phase == 20)
            {
                Check("active_thrumbo_real_job_started",
                    activeThrumboOperator != null && activeThrumboOperator.CurJobDef != null
                    && activeThrumboOperator.CurJobDef.defName == AsfrSolidificationRules.AdministerAnimalCatalystJobDefName
                    && activeThrumboOperator.CurJob != null
                    && ReferenceEquals(activeThrumboOperator.CurJob.targetA.Thing, activeThrumbo));
                Go(21);
                return;
            }

            if (phase == 21)
            {
                Hediff_AsfrSolidification h = SolidOf(activeThrumbo);
                if (h == null)
                {
                    if (now - phaseTick > 900)
                    {
                        Check("active_thrumbo_applied_in_time", false, "timed out");
                        Finish();
                    }

                    return;
                }

                Check("active_thrumbo_applied_via_catalyst",
                    Math.Abs(h.Severity - AsfrSolidificationRules.CatalystSeverity) <= 0.03f
                    && h.MaterialDefName == "MEASFR_Silver"
                    && h.SourceKey == AsfrSolidificationRules.SourceCatalystKey,
                    "sev=" + F(h.Severity) + " material=" + h.MaterialDefName + " source=" + h.SourceKey);
                int silverAfter = silverVial != null && !silverVial.Destroyed ? silverVial.stackCount : 0;
                Check("active_thrumbo_one_vial_consumed", silverAfter == 0, "originalStackAfter=" + silverAfter);
                counterattackHitSeen = activeThrumboOperator != null
                    && (activeThrumboOperator.Dead
                        || (activeThrumboOperator.health != null
                            && (activeThrumboOperator.health.hediffSet.BleedRateTotal > 0f
                                || activeThrumboOperator.health.summaryHealth.SummaryHealthPercent < 0.999f)));
                counterattackJobSeen = activeThrumbo.CurJobDef == JobDefOf.AttackMelee
                    && activeThrumbo.CurJob != null
                    && ReferenceEquals(activeThrumbo.CurJob.targetA.Thing, activeThrumboOperator)
                    && !activeThrumbo.InMentalState;
                Check("awake_high_risk_targets_real_applier_with_vanilla_melee_job",
                    counterattackJobSeen || counterattackHitSeen,
                    "animalJob=" + (activeThrumbo.CurJobDef != null ? activeThrumbo.CurJobDef.defName : "null")
                    + " target=" + (activeThrumbo.CurJob != null && activeThrumbo.CurJob.targetA.Thing != null
                        ? activeThrumbo.CurJob.targetA.Thing.thingIDNumber.ToString() : "null")
                    + " operator=" + activeThrumboOperator.thingIDNumber);
                Go(22);
                return;
            }

            if (phase == 22)
            {
                if (activeThrumboOperator != null && activeThrumboOperator.playerSettings != null)
                {
                    activeThrumboOperator.playerSettings.hostilityResponse = HostilityResponseMode.Ignore;
                }
                if (activeThrumboOperator != null && activeThrumboOperator.drafter != null && !activeThrumboOperator.Dead && !activeThrumboOperator.Downed)
                {
                    activeThrumboOperator.drafter.Drafted = true;
                }

                bool operatorDamaged = activeThrumboOperator == null || activeThrumboOperator.Dead
                    || activeThrumboOperator.health == null
                    || activeThrumboOperator.health.hediffSet.BleedRateTotal > 0f
                    || activeThrumboOperator.health.summaryHealth.SummaryHealthPercent < 0.999f;

                int matchedLogId = -1;
                string matchedRule = "none";
                bool swingObserved = false;
                bool isMissOrDodge = false;
                int windowTicks = Math.Max(1, now - phaseTick + 15);
                if (activeThrumbo != null && activeThrumboOperator != null && Find.BattleLog != null)
                {
                    foreach (Battle b in Find.BattleLog.Battles)
                    {
                        if (b == null || b.Entries == null) continue;
                        foreach (LogEntry le in b.Entries)
                        {
                            if (le is BattleLogEntry_MeleeCombat mc
                                && le.Age <= windowTicks
                                && mc.Concerns(activeThrumbo)
                                && mc.Concerns(activeThrumboOperator))
                            {
                                swingObserved = true;
                                matchedLogId = le.LogID;
                                System.Reflection.FieldInfo rf = typeof(BattleLogEntry_MeleeCombat).GetField(
                                    "ruleDef",
                                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                                RulePackDef rpd = rf != null ? rf.GetValue(mc) as RulePackDef : null;
                                matchedRule = rpd != null ? rpd.defName : "unknown";
                                isMissOrDodge = matchedRule.IndexOf("Miss", StringComparison.OrdinalIgnoreCase) >= 0
                                    || matchedRule.IndexOf("Dodge", StringComparison.OrdinalIgnoreCase) >= 0;
                                break;
                            }
                        }
                        if (swingObserved) break;
                    }
                }

                bool realHit = swingObserved && !isMissOrDodge && operatorDamaged;
                if (realHit)
                {
                    counterattackHitSeen = true;
                }

                if (now - phaseTick >= 480 || swingObserved || operatorDamaged)
                {
                    if (activeThrumboOperator != null && activeThrumboOperator.drafter != null && !activeThrumboOperator.Dead)
                    {
                        activeThrumboOperator.drafter.Drafted = false;
                    }
                    if (activeThrumbo != null && activeThrumbo.CurJobDef == JobDefOf.AttackMelee)
                    {
                        activeThrumbo.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                    }

                    string outcome = realHit ? "HitAndDamaged"
                        : (swingObserved && isMissOrDodge ? "SwingMissOrDodge"
                        : (swingObserved ? "SwingNoHpDelta" : "NoSwingObserved"));
                    // Strictly separate swing execution vs actual hit/damage (never misreport MeleeMiss as Hit).
                    Check("counterattack_real_melee_swing_executed", swingObserved,
                        "logId=" + matchedLogId + " rule=" + matchedRule + " outcome=" + outcome
                        + " realHit=" + realHit + " operatorDamaged=" + operatorDamaged
                        + " operatorHealth=" + (activeThrumboOperator != null
                            ? F(activeThrumboOperator.health.summaryHealth.SummaryHealthPercent) : "dead"));
                    Info("disease phase begins: TimeSpeed=Ultrafast (accelerated; not an ordinary-speed claim)");
                    if (Find.TickManager != null)
                    {
                        Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                    }
                    Go(40);
                }

                return;
            }

            if (phase == 40)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                if ((now - phaseTick) % 250 == 0)
                {
                    StabilizeSandboxMap();
                }
                if (now - phaseTick > 300000)
                {
                    Check("all_four_animals_materialized_in_time", false,
                        "ratNat=" + (naturalRat != null && SolidOf(naturalRat) != null)
                        + " thrumboNat=" + (naturalThrumbo != null && SolidOf(naturalThrumbo) != null)
                        + " ratActive=" + (activeRat != null && SolidOf(activeRat) != null)
                        + " thrumboActive=" + (activeThrumbo != null && SolidOf(activeThrumbo) != null));
                    Finish();
                    return;
                }

                if (naturalRat != null && naturalRat.Dead
                    || naturalThrumbo != null && naturalThrumbo.Dead
                    || activeRat != null && activeRat.Dead
                    || activeThrumbo != null && activeThrumbo.Dead)
                {
                    Check("no_target_died_before_materialization", false,
                        "natRatDead=" + (naturalRat != null && naturalRat.Dead)
                        + " natThrumboDead=" + (naturalThrumbo != null && naturalThrumbo.Dead)
                        + " actRatDead=" + (activeRat != null && activeRat.Dead)
                        + " actThrumboDead=" + (activeThrumbo != null && activeThrumbo.Dead));
                    Finish();
                    return;
                }

                if (Thing_AsfrLivingStatue.TryGetStatueForPawn(naturalRat, out naturalRatStatue)
                    && Thing_AsfrLivingStatue.TryGetStatueForPawn(naturalThrumbo, out naturalThrumboStatue)
                    && Thing_AsfrLivingStatue.TryGetStatueForPawn(activeRat, out activeRatStatue)
                    && Thing_AsfrLivingStatue.TryGetStatueForPawn(activeThrumbo, out activeThrumboStatue))
                {
                    VerifySealedTargets();
                    if (finished)
                    {
                        return;
                    }

                    PrepareDisplayStandsAndCarry();
                    Go(50);
                }

                return;
            }

            if (phase == 50)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Superfast;
                if (ratStand != null && ratStand.HasDisplayedStatue
                    && ReferenceEquals(ratStand.DisplayedStatue, naturalRatStatue))
                {
                    Check("small_rat_carried_and_displayed_by_real_job",
                        naturalRatStatue.Spawned && naturalRatStatue.Position == ratStand.Position
                        && ratStand.DisplayedStatue.Position == ratStand.Position,
                        "stand=" + ratStand.thingIDNumber + " statue=" + naturalRatStatue.thingIDNumber);
                    StartCarry(thrumboStand, activeThrumboStatue, true);
                    Go(60);
                    return;
                }

                if (now - phaseTick > 4500)
                {
                    Check("small_rat_carried_and_displayed_by_real_job", false, "timed out");
                    Finish();
                }

                return;
            }

            if (phase == 60)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Superfast;
                if (thrumboStand != null && thrumboStand.HasDisplayedStatue
                    && ReferenceEquals(thrumboStand.DisplayedStatue, activeThrumboStatue))
                {
                    Check("giant_thrumbo_carried_and_displayed_by_real_job",
                        activeThrumboStatue.Spawned && activeThrumboStatue.Position == thrumboStand.Position
                        && thrumboStand.DisplayedStatue.Position == thrumboStand.Position,
                        "stand=" + thrumboStand.thingIDNumber + " statue=" + activeThrumboStatue.thingIDNumber);
                    Go(70);
                    return;
                }

                if (now - phaseTick > 4500)
                {
                    Check("giant_thrumbo_carried_and_displayed_by_real_job", false, "timed out");
                    Finish();
                }

                return;
            }

            if (phase == 70)
            {
                SaveLiveState();
            }
        }

        private static void MovePawn(Pawn pawn, IntVec3 cell)
        {
            if (pawn == null || map == null || !pawn.Spawned || pawn.Map != map)
            {
                return;
            }

            pawn.Position = cell;
            if (pawn.pather != null)
            {
                pawn.pather.StopDead();
            }
        }

        private static void StabilizeSandboxMap()
        {
            if (map == null || map.mapPawns == null) return;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (p == null || p.Destroyed || p.Dead) continue;
                if (p.RaceProps != null && p.RaceProps.Animal && p.Faction == null)
                {
                    bool keep = p == naturalRat || p == naturalThrumbo || p == outsideRat || p == activeRat || p == activeThrumbo
                        || (reloadTargets != null && reloadTargets.Any(t => t.pawnId == p.thingIDNumber));
                    if (!keep)
                    {
                        p.Destroy(DestroyMode.Vanish);
                    }
                    continue;
                }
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

        private static void LiveSetup()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("live_sandbox_map_present", map != null);
            if (map == null)
            {
                Finish();
                return;
            }

            StabilizeSandboxMap();
            map.fogGrid.ClearAllFog();
            if (!TryFindArena(map, out arenaCenter))
            {
                Check("hash_arena_cell_found", false, "no clear 17x17 area near map center");
                Finish();
                return;
            }

            liveMapId = map.uniqueID;
            Info("arena center=" + arenaCenter + " map=" + liveMapId);
            TerrainDef soil = TerrainDefOf.Soil;
            TerrainDef marbleRough = DefDatabase<TerrainDef>.GetNamedSilentFail("Marble_Rough") ?? soil;
            TerrainDef graniteRough = DefDatabase<TerrainDef>.GetNamedSilentFail("Granite_Rough") ?? soil;

            for (int dx = -8; dx <= 8; dx++)
            {
                for (int dz = -8; dz <= 8; dz++)
                {
                    IntVec3 c = arenaCenter + new IntVec3(dx, 0, dz);
                    map.roofGrid.SetRoof(c, null);
                    map.terrainGrid.SetTerrain(c, soil);
                    foreach (Thing t in c.GetThingList(map).ToList())
                    {
                        if (!(t is Pawn))
                        {
                            t.Destroy(DestroyMode.Vanish);
                        }
                    }
                }
            }

            IntVec3 cPlant1 = arenaCenter;
            IntVec3 cPlant2 = arenaCenter + new IntVec3(0, 0, 5);
            map.terrainGrid.SetTerrain(cPlant1, marbleRough);
            map.terrainGrid.SetTerrain(cPlant2, graniteRough);
            ThingDef wildDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.WildFloraDefName);
            Plant plant1 = wildDef != null ? GenSpawn.Spawn(wildDef, cPlant1, map) as Plant : null;
            Plant plant2 = wildDef != null ? GenSpawn.Spawn(wildDef, cPlant2, map) as Plant : null;
            Comp_AsfrPetrifyingFlora comp1 = plant1 != null ? plant1.GetComp<Comp_AsfrPetrifyingFlora>() : null;
            Comp_AsfrPetrifyingFlora comp2 = plant2 != null ? plant2.GetComp<Comp_AsfrPetrifyingFlora>() : null;
            Check("two_real_armed_wild_flora_spawned", plant1 != null && plant2 != null && comp1 != null && comp2 != null);
            if (plant1 == null || plant2 == null || comp1 == null || comp2 == null)
            {
                Finish();
                return;
            }

            plant1.Growth = 0.85f;
            plant2.Growth = 0.85f;

            humanBystander = SpawnColonist(arenaCenter + new IntVec3(-1, 0, 0));
            naturalRat = SpawnAnimal("Rat", arenaCenter + new IntVec3(0, 0, 1), 1f);
            outsideRat = SpawnAnimal("Rat", arenaCenter + new IntVec3(0, 0, -4), 1f);
            Check("natural_control_pawns_spawned",
                humanBystander != null && naturalRat != null && outsideRat != null);
            if (humanBystander == null || naturalRat == null || outsideRat == null)
            {
                Finish();
                return;
            }

            int beforeP1 = Now();
            int plant1MaterialBound = comp1.EffectiveMaterialDefName == "MEASFR_Marble" ? 1 : 0;
            int plant2MaterialBound = comp2.EffectiveMaterialDefName == "MEASFR_Granite" ? 1 : 0;
            comp1.CompTickLong();
            Hediff_AsfrSolidification natRatSolid = SolidOf(naturalRat);
            Hediff_AsfrSolidification outsideSolid = SolidOf(outsideRat);
            Hediff_AsfrSolidification humanSolid = SolidOf(humanBystander);
            Check("natural_rat_hit_by_real_flora_tick",
                natRatSolid != null
                && natRatSolid.Severity >= 0.095f && natRatSolid.Severity <= 0.21f
                && natRatSolid.MaterialDefName == "MEASFR_Marble"
                && natRatSolid.SourceKey == AsfrSolidificationRules.SourceFloraKey
                && natRatSolid.SourceActorPawnId == -1,
                natRatSolid == null ? "no hediff" : "sev=" + F(natRatSolid.Severity)
                    + " material=" + natRatSolid.MaterialDefName
                    + " source=" + natRatSolid.SourceKey + " actor=" + natRatSolid.SourceActorPawnId);
            Check("natural_local_rock_material_binding",
                plant1MaterialBound == 1 && comp1.EffectiveMaterialDefName == "MEASFR_Marble",
                "p1=" + comp1.EffectiveMaterialDefName);
            Check("natural_out_of_range_rat_unaffected", outsideSolid == null);
            Check("natural_same_circle_adult_human_still_hit",
                humanSolid != null && humanSolid.Severity >= 0.095f && humanSolid.Severity <= 0.21f);
            Check("natural_flora_cooldown_set_once",
                comp1.NextTriggerTick >= beforeP1 + AsfrSolidificationRules.FloraCooldownTicks);
            Check("natural_flora_records_human_animal_and_neighbor_flora",
                comp1.LastTriggeredHumanCount == 1
                && comp1.LastTriggeredAnimalCount == 1
                && comp1.LastTriggeredNeighborFloraCount >= 1,
                "humans=" + comp1.LastTriggeredHumanCount + " animals=" + comp1.LastTriggeredAnimalCount
                + " herds=" + comp1.LastTriggeredHerdGroupCount
                + " neighbors=" + comp1.LastTriggeredNeighborFloraCount);

            MovePawn(naturalRat, arenaCenter + new IntVec3(1, 0, 5));
            naturalThrumbo = SpawnAnimal("Thrumbo", arenaCenter + new IntVec3(0, 0, 6), 8f);
            Check("natural_thrumbo_spawned", naturalThrumbo != null);
            if (naturalThrumbo == null)
            {
                Finish();
                return;
            }

            float ratSevBeforeP2 = natRatSolid != null ? natRatSolid.Severity : -1f;
            comp2.CompTickLong();
            Hediff_AsfrSolidification natThrumboSolid = SolidOf(naturalThrumbo);
            Hediff_AsfrSolidification natRatAfterP2 = SolidOf(naturalRat);
            Check("natural_thrumbo_hit_on_second_local_rock_cell",
                natThrumboSolid != null
                && natThrumboSolid.Severity >= 0.095f && natThrumboSolid.Severity <= 0.21f
                && natThrumboSolid.MaterialDefName == "MEASFR_Granite"
                && natThrumboSolid.SourceKey == AsfrSolidificationRules.SourceFloraKey
                && natThrumboSolid.SourceActorPawnId == -1,
                natThrumboSolid == null ? "no hediff" : "sev=" + F(natThrumboSolid.Severity)
                    + " material=" + natThrumboSolid.MaterialDefName);
            Check("second_local_rock_cell_is_granite", plant2MaterialBound == 1);
            Check("already_solidifying_natural_rat_does_not_stack_or_advance",
                natRatAfterP2 != null && Math.Abs(natRatAfterP2.Severity - ratSevBeforeP2) <= 0.001f,
                "before=" + F(ratSevBeforeP2) + " after=" + F(natRatAfterP2 != null ? natRatAfterP2.Severity : -1f));
            Check("second_flora_hits_animal_only_not_old_human_or_control",
                SolidOf(outsideRat) == null
                && Math.Abs(SolidOf(humanBystander).Severity - humanSolid.Severity) <= 0.001f
                && comp2.LastTriggeredAnimalCount == 1
                && comp2.LastTriggeredHumanCount == 0,
                "animals=" + comp2.LastTriggeredAnimalCount + " humans=" + comp2.LastTriggeredHumanCount);

            int next1 = comp1.NextTriggerTick;
            MovePawn(outsideRat, arenaCenter + new IntVec3(0, 0, 1));
            comp1.CompTickLong();
            Check("natural_cooldown_blocks_fresh_rat_and_does_not_consume_again",
                SolidOf(outsideRat) == null && comp1.NextTriggerTick == next1);
            MovePawn(outsideRat, arenaCenter + new IntVec3(0, 0, -4));

            Check("old_human_path_removable_after_natural_hit", AsfrApi.Remove(humanBystander));
            Check("old_human_cleared_for_clean_sandbox", SolidOf(humanBystander) == null);

            activeRat = SpawnAnimal("Rat", arenaCenter + new IntVec3(4, 0, -4), 1f);
            activeThrumbo = SpawnAnimal("Thrumbo", arenaCenter + new IntVec3(4, 0, 3), 8f);
            activeRatOperator = SpawnColonist(arenaCenter + new IntVec3(2, 0, -4));
            activeThrumboOperator = SpawnColonist(arenaCenter + new IntVec3(2, 0, 3));
            goldVial = SpawnItem(
                AsfrSolidificationRules.GetCatalystVialDefName("MEASFR_Gold"),
                arenaCenter + new IntVec3(3, 0, -4),
                2);
            silverVial = SpawnItem(
                AsfrSolidificationRules.GetCatalystVialDefName("MEASFR_Silver"),
                arenaCenter + new IntVec3(3, 0, 3),
                1);
            Check("active_test_items_and_operators_spawned",
                activeRat != null && activeThrumbo != null
                && activeRatOperator != null && activeThrumboOperator != null
                && goldVial != null && silverVial != null);
            Check("active_vial_counts_before_any_job",
                goldVial != null && goldVial.stackCount == 2
                && silverVial != null && silverVial.stackCount == 1,
                "gold=" + (goldVial != null ? goldVial.stackCount : -1)
                + " silver=" + (silverVial != null ? silverVial.stackCount : -1));
            if (activeRat == null || activeThrumbo == null
                || activeRatOperator == null || activeThrumboOperator == null
                || goldVial == null || silverVial == null)
            {
                Finish();
                return;
            }

            Info("IDS map=" + liveMapId
                + " naturalRat=" + naturalRat.thingIDNumber
                + " naturalThrumbo=" + naturalThrumbo.thingIDNumber
                + " outsideRat=" + outsideRat.thingIDNumber
                + " humanBystander=" + humanBystander.thingIDNumber
                + " activeRat=" + activeRat.thingIDNumber
                + " activeThrumbo=" + activeThrumbo.thingIDNumber
                + " operatorRat=" + activeRatOperator.thingIDNumber
                + " operatorThrumbo=" + activeThrumboOperator.thingIDNumber
                + " goldVial=" + goldVial.thingIDNumber + " silverVial=" + silverVial.thingIDNumber
                + " plant1=" + plant1.thingIDNumber + " plant2=" + plant2.thingIDNumber);

            string reason;
            Job job = JobDriver_AdministerAnimalCatalyst.CreateJob(
                activeRatOperator,
                activeRat,
                goldVial,
                out reason);
            Check("active_rat_job_created_from_targeted_production_api", job != null, reason ?? string.Empty);
            if (job == null)
            {
                Finish();
                return;
            }

            bool took = activeRatOperator.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            Check("active_rat_job_queued_for_real_colonist", took);
        }

        private static int CountStatuesForPawnId(int pawnId)
        {
            int count = 0;
            if (map == null)
            {
                return 0;
            }

            foreach (Thing thing in map.listerThings.AllThings)
            {
                Thing_AsfrLivingStatue statue = thing as Thing_AsfrLivingStatue;
                if (statue != null && !statue.Destroyed && statue.OriginalPawnId == pawnId)
                {
                    count++;
                }
            }

            return count;
        }

        private static Thing_AsfrLivingStatue FindStatueForId(Map m, int pawnId)
        {
            if (m == null)
            {
                return null;
            }

            foreach (Thing thing in m.listerThings.AllThings)
            {
                Thing_AsfrLivingStatue statue = thing as Thing_AsfrLivingStatue;
                if (statue != null && !statue.Destroyed && statue.OriginalPawnId == pawnId && statue.HasInnerPawn)
                {
                    return statue;
                }
            }

            return null;
        }

        private static void VerifySealed(
            string tag,
            Pawn pawn,
            Thing_AsfrLivingStatue statue,
            string expectedMaterial,
            string expectedSource)
        {
            if (pawn == null || statue == null)
            {
                Check("sealed_" + tag + "_present", false);
                return;
            }

            Check("sealed_" + tag + "_same_single_pawn_in_one_statue",
                ReferenceEquals(statue.InnerPawn, pawn)
                && statue.OriginalPawnId == pawn.thingIDNumber
                && !pawn.Spawned
                && pawn.holdingOwner == statue.GetDirectlyHeldThings()
                && statue.Spawned && statue.Map == map
                && CountStatuesForPawnId(pawn.thingIDNumber) == 1,
                "pawn=" + pawn.thingIDNumber + " statue=" + statue.thingIDNumber
                + " count=" + CountStatuesForPawnId(pawn.thingIDNumber));

            Hediff_AsfrSolidification h = SolidOf(pawn);
            Check("sealed_" + tag + "_material_source_and_severity",
                h != null && h.IsFullySealed && !h.IsRecovering
                && Math.Abs(h.Severity - 1f) <= 0.0001f
                && h.MaterialDefName == expectedMaterial
                && h.SourceKey == expectedSource,
                h == null ? "no hediff" : "sev=" + F(h.Severity) + " material=" + h.MaterialDefName
                    + " source=" + h.SourceKey);
            if (expectedSource == AsfrSolidificationRules.SourceCatalystKey)
            {
                Check("sealed_" + tag + "_real_applier_id_saved",
                    h != null && h.SourceActorPawnId > 0 && !string.IsNullOrEmpty(h.SourceActorName),
                    h != null ? "actor=" + h.SourceActorPawnId + ":" + h.SourceActorName : "no hediff");
            }

            Check("sealed_" + tag + "_valid_real_body_size_snapshot",
                statue.HasValidBodySizeSnapshot
                && statue.BodySizeSnapshotIsAnimal
                && statue.BodySizeSnapshot > 0f
                && Math.Abs(statue.BodySizeSnapshot - pawn.BodySize) <= 0.0001f
                && Math.Abs(statue.BodySizeRaceBaseSnapshot - pawn.RaceProps.baseBodySize) <= 0.0001f
                && Math.Abs(statue.BodySizeLifeStageFactorSnapshot
                    - pawn.ageTracker.CurLifeStage.bodySizeFactor) <= 0.0001f
                && statue.BodySizeRaceDefNameSnapshot == pawn.def.defName
                && !string.IsNullOrEmpty(statue.BodySizeSnapshotSource)
                && statue.BodySizeSnapshotVersion > 0,
                "snapshot=" + F(statue.BodySizeSnapshot) + " expected=" + F(pawn.BodySize)
                + " race=" + statue.BodySizeRaceDefNameSnapshot
                + " life=" + statue.BodySizeLifeStageDefNameSnapshot
                + " source=" + statue.BodySizeSnapshotSource);
            Check("sealed_" + tag + "_no_human_mental_three_axis_components",
                !pawn.RaceProps.Humanlike
                && pawn.GetComp<Comp_MindExpansion>() == null
                && !MindExpansionEligibility.IsEligibleAdult(pawn));

            IReadOnlyList<Pawn> spawned = map.mapPawns.AllPawnsSpawned;
            IReadOnlyList<Pawn> unspawned = map.mapPawns.AllPawnsUnspawned;
            Check("sealed_" + tag + "_excluded_from_both_map_pawn_lists",
                (spawned == null || !spawned.Contains(pawn))
                && (unspawned == null || !unspawned.Contains(pawn)));
            Info("SEALED " + tag + " originalPawn=" + pawn.thingIDNumber
                + " statueThing=" + statue.thingIDNumber
                + " material=" + statue.MaterialDefName + " source=" + statue.SourceKey
                + " bodySize=" + F(statue.BodySizeSnapshot)
                + " race=" + statue.BodySizeRaceDefNameSnapshot
                + " lifeStage=" + statue.BodySizeLifeStageDefNameSnapshot);
        }

        private static void VerifySealedTargets()
        {
            VerifySealed("natural_rat", naturalRat, naturalRatStatue, "MEASFR_Marble",
                AsfrSolidificationRules.SourceFloraKey);
            VerifySealed("natural_thrumbo", naturalThrumbo, naturalThrumboStatue, "MEASFR_Granite",
                AsfrSolidificationRules.SourceFloraKey);
            VerifySealed("active_rat", activeRat, activeRatStatue, "MEASFR_Gold",
                AsfrSolidificationRules.SourceCatalystKey);
            VerifySealed("active_thrumbo", activeThrumbo, activeThrumboStatue, "MEASFR_Silver",
                AsfrSolidificationRules.SourceCatalystKey);
            Check("outside_control_rat_still_has_no_solidification", SolidOf(outsideRat) == null);
            Check("four_primary_materialized_statues_exactly_once_each",
                CountStatuesForPawnId(naturalRat.thingIDNumber) == 1
                && CountStatuesForPawnId(naturalThrumbo.thingIDNumber) == 1
                && CountStatuesForPawnId(activeRat.thingIDNumber) == 1
                && CountStatuesForPawnId(activeThrumbo.thingIDNumber) == 1);
        }

        private static void PrepareDisplayStandsAndCarry()
        {
            carryOperator = SpawnColonist(arenaCenter + new IntVec3(5, 0, -2));
            Check("carry_operator_spawned", carryOperator != null);
            if (carryOperator == null)
            {
                Finish();
                return;
            }

            ThingDef standDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.DisplayStandDefName);
            if (standDef == null)
            {
                Check("display_stand_def_present", false);
                Finish();
                return;
            }

            ratStand = GenSpawn.Spawn(standDef, arenaCenter + new IntVec3(6, 0, -5), map)
                as Building_AsfrDisplayStand;
            thrumboStand = GenSpawn.Spawn(standDef, arenaCenter + new IntVec3(6, 0, 4), map)
                as Building_AsfrDisplayStand;
            Check("two_real_display_stands_spawned", ratStand != null && thrumboStand != null);
            if (ratStand == null || thrumboStand == null)
            {
                Finish();
                return;
            }

            ratStandId = ratStand.thingIDNumber;
            thrumboStandId = thrumboStand.thingIDNumber;
            ratStand.SetAssignedStatue(naturalRatStatue);
            thrumboStand.SetAssignedStatue(activeThrumboStatue);
            StartCarry(ratStand, naturalRatStatue, false);
        }

        private static void StartCarry(
            Building_AsfrDisplayStand stand,
            Thing_AsfrLivingStatue statue,
            bool second)
        {
            if (carryOperator == null || stand == null || statue == null)
            {
                Check("carry_job_" + (second ? "giant" : "small") + "_inputs", false);
                Finish();
                return;
            }

            if (carryOperator.CurJob != null)
            {
                carryOperator.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            }

            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(
                AsfrSolidificationRules.CarryStatueToStandJobDefName);
            Job job = def != null ? JobMaker.MakeJob(def, statue, stand) : null;
            if (job != null)
            {
                job.count = 1;
            }

            bool took = job != null && carryOperator.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            Check("carry_job_" + (second ? "giant" : "small") + "_started", took);
            if (!took)
            {
                Finish();
                return;
            }

            Info("CARRY_START operator=" + carryOperator.thingIDNumber + " statue=" + statue.thingIDNumber
                + " stand=" + stand.thingIDNumber + " kind=" + (second ? "Thrumbo" : "Rat"));
        }

        private static List<TargetSpec> BuildTargetSpecs()
        {
            return new List<TargetSpec>
            {
                new TargetSpec { key = "ratNat", defName = "Rat", pawnId = naturalRat.thingIDNumber, bodySize = naturalRat.BodySize, material = "MEASFR_Marble", source = AsfrSolidificationRules.SourceFloraKey, standThingId = ratStandId },
                new TargetSpec { key = "thrumboNat", defName = "Thrumbo", pawnId = naturalThrumbo.thingIDNumber, bodySize = naturalThrumbo.BodySize, material = "MEASFR_Granite", source = AsfrSolidificationRules.SourceFloraKey, standThingId = -1 },
                new TargetSpec { key = "ratActive", defName = "Rat", pawnId = activeRat.thingIDNumber, bodySize = activeRat.BodySize, material = "MEASFR_Gold", source = AsfrSolidificationRules.SourceCatalystKey, standThingId = -1 },
                new TargetSpec { key = "thrumboActive", defName = "Thrumbo", pawnId = activeThrumbo.thingIDNumber, bodySize = activeThrumbo.BodySize, material = "MEASFR_Silver", source = AsfrSolidificationRules.SourceCatalystKey, standThingId = thrumboStandId }
            };
        }

        private static string MarkerPath
        {
            get { return Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName); }
        }

        private static void WriteMarker(string state, IEnumerable<TargetSpec> targets)
        {
            List<string> lines = new List<string>();
            lines.Add("phase=" + state);
            lines.Add("map=" + liveMapId.ToString(CultureInfo.InvariantCulture));
            lines.Add("standRat=" + ratStandId.ToString(CultureInfo.InvariantCulture));
            lines.Add("standThrumbo=" + thrumboStandId.ToString(CultureInfo.InvariantCulture));
            foreach (TargetSpec spec in targets)
            {
                lines.Add(spec.key + "="
                    + spec.pawnId.ToString(CultureInfo.InvariantCulture) + "|"
                    + spec.bodySize.ToString("R", CultureInfo.InvariantCulture) + "|"
                    + spec.material + "|"
                    + spec.source + "|"
                    + spec.standThingId.ToString(CultureInfo.InvariantCulture) + "|"
                    + spec.defName);
            }

            File.WriteAllLines(MarkerPath, lines.ToArray(), new UTF8Encoding(false));
            Info("marker " + state + " -> " + MarkerPath);
        }

        private static bool ReadMarker(out string state, out Dictionary<string, TargetSpec> targets)
        {
            state = null;
            targets = new Dictionary<string, TargetSpec>(StringComparer.Ordinal);
            if (!File.Exists(MarkerPath))
            {
                Check("qa_marker_file_present", false, MarkerPath);
                return false;
            }

            try
            {
                string[] lines = File.ReadAllLines(MarkerPath);
                foreach (string line in lines)
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }

                    string key = line.Substring(0, eq);
                    string value = line.Substring(eq + 1);
                    if (key == "phase")
                    {
                        state = value;
                    }
                    else if (key == "map")
                    {
                        liveMapId = int.Parse(value, CultureInfo.InvariantCulture);
                    }
                    else if (key == "standRat")
                    {
                        ratStandId = int.Parse(value, CultureInfo.InvariantCulture);
                    }
                    else if (key == "standThrumbo")
                    {
                        thrumboStandId = int.Parse(value, CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        string[] parts = value.Split('|');
                        if (parts.Length == 6)
                        {
                            targets[key] = new TargetSpec
                            {
                                key = key,
                                pawnId = int.Parse(parts[0], CultureInfo.InvariantCulture),
                                bodySize = float.Parse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture),
                                material = parts[2],
                                source = parts[3],
                                standThingId = int.Parse(parts[4], CultureInfo.InvariantCulture),
                                defName = parts[5]
                            };
                        }
                    }
                }

                Check("qa_marker_loaded", !string.IsNullOrEmpty(state) && targets.Count == 4,
                    "state=" + state + " targets=" + targets.Count);
                return !string.IsNullOrEmpty(state) && targets.Count == 4;
            }
            catch (Exception ex)
            {
                Check("qa_marker_loaded", false, ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        private static void SaveLiveState()
        {
            TryGetMap();
            ResearchProjectDef unsealRes = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ResearchDefName);
            if (unsealRes != null && !unsealRes.IsFinished && Find.ResearchManager != null)
            {
                Find.ResearchManager.FinishProject(unsealRes, false, null, false);
            }
            List<TargetSpec> specs = BuildTargetSpecs();
            WriteMarker("live", specs);
            GameDataSaveLoader.SaveGame(LiveSaveName);
            string path = GenFilePaths.FilePathForSavedGame(LiveSaveName);
            Check("live_save_written", File.Exists(path), path);
            Info("IDS_FINAL_STATE map=" + liveMapId + " liveSave=" + LiveSaveName);
            foreach (TargetSpec spec in specs)
            {
                Info("IDS " + spec.key + " pawn=" + spec.pawnId + " bodySize=" + F(spec.bodySize)
                    + " material=" + spec.material + " source=" + spec.source + " stand=" + spec.standThingId);
            }
            Finish();
        }

        private static void TryGetMap()
        {
            map = Find.Maps != null
                ? Find.Maps.FirstOrDefault(m => m != null && m.uniqueID == liveMapId)
                : null;
            if (map == null)
            {
                map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            }
        }

        private static Pawn FindSpawnedPawnById(int pawnId)
        {
            if (map == null || map.mapPawns == null)
            {
                return null;
            }

            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p != null && p.thingIDNumber == pawnId)
                {
                    return p;
                }
            }

            return null;
        }

        private static IntVec3 FindFreeCellAround(IntVec3 origin, float radius)
        {
            int n = GenRadial.NumCellsInRadius(radius);
            for (int i = 1; i < n; i++)
            {
                IntVec3 c = origin + GenRadial.RadialPattern[i];
                if (!c.InBounds(map) || !c.Standable(map) || c.Fogged(map) || c.GetEdifice(map) != null)
                {
                    continue;
                }

                bool occupied = false;
                foreach (Thing thing in c.GetThingList(map))
                {
                    if (thing is Pawn)
                    {
                        occupied = true;
                        break;
                    }
                }

                if (!occupied)
                {
                    return c;
                }
            }

            return IntVec3.Invalid;
        }

        private static void TickReload1(int now)
        {
            if (phase == 0)
            {
                if (now - reloadStartTick < 30)
                {
                    return;
                }

                if (VerifyColdLoadedState())
                {
                    unsealIndex = 0;
                    StartUnseal(unsealIndex);
                    if (!finished)
                    {
                        Go(20);
                    }
                }
                else
                {
                    Finish();
                }

                return;
            }

            if (phase == 20)
            {
                if (unsealStatue == null || unsealOriginal == null)
                {
                    Check("current_unseal_target_valid", false);
                    Finish();
                    return;
                }

                Hediff_AsfrSolidification h = SolidOf(unsealOriginal);
                if (unsealStatue.Destroyed && unsealOriginal.Spawned && unsealOriginal.Map == map
                    && h != null && h.IsRecovering)
                {
                    VerifyJustReleased(unsealIndex);
                    unsealIndex++;
                    if (unsealIndex >= reloadTargets.Count)
                    {
                        unsealStatue = null;
                        unsealOriginal = null;
                        unsealAntidote = null;
                        Go(30);
                    }
                    else
                    {
                        StartUnseal(unsealIndex);
                        phaseTick = Now();
                    }

                    return;
                }

                if (now - phaseTick > 2200)
                {
                    Check("unseal_" + reloadTargets[unsealIndex].key + "_completed_in_time", false,
                        "statueDestroyed=" + unsealStatue.Destroyed
                        + " spawned=" + unsealOriginal.Spawned
                        + " recovering=" + (h != null && h.IsRecovering));
                    Finish();
                }

                return;
            }

            if (phase == 30)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                if ((now - phaseTick) % 250 == 0)
                {
                    StabilizeSandboxMap();
                }
                bool any = false;
                foreach (TargetSpec spec in reloadTargets)
                {
                    Pawn p = FindSpawnedPawnById(spec.pawnId);
                    if (p == null)
                    {
                        Check("recovery_pawn_still_on_map_" + spec.key, false);
                        Finish();
                        return;
                    }

                    if (SolidOf(p) != null)
                    {
                        any = true;
                    }
                }

                if (!any)
                {
                    FinalizeReloadOne();
                    return;
                }

                if (now - phaseTick > 30000)
                {
                    Check("all_four_antidote_recoveries_finished", false, "timed out");
                    Finish();
                }
            }
        }

        private static bool VerifyCommonStatue(TargetSpec spec, Thing_AsfrLivingStatue statue, bool checkDisplayed)
        {
            Pawn pawn = statue != null ? statue.InnerPawn : null;
            bool basic = statue != null && pawn != null
                && pawn.thingIDNumber == spec.pawnId
                && statue.OriginalPawnId == spec.pawnId
                && ReferenceEquals(pawn.ParentHolder, statue)
                && statue.Map == map && statue.Spawned
                && CountStatuesForPawnId(spec.pawnId) == 1;
            Check("cold_" + spec.key + "_same_pawn_single_statue", basic,
                statue == null ? "no statue" : "pawn=" + (pawn != null ? pawn.thingIDNumber : -1)
                    + " statue=" + statue.thingIDNumber + " map=" + (statue.Map != null ? statue.Map.uniqueID : -1));
            if (!basic)
            {
                return false;
            }

            Check("cold_" + spec.key + "_material_source_body_snapshot",
                statue.MaterialDefName == spec.material
                && statue.SourceKey == spec.source
                && statue.HasValidBodySizeSnapshot
                && statue.BodySizeSnapshotIsAnimal
                && Math.Abs(statue.BodySizeSnapshot - spec.bodySize) <= 0.0005f
                && statue.BodySizeRaceDefNameSnapshot == pawn.def.defName
                && !string.IsNullOrEmpty(statue.BodySizeSnapshotSource)
                && statue.PendingExperience != null && !statue.PendingExperience.HasAny,
                "material=" + statue.MaterialDefName + " source=" + statue.SourceKey
                + " body=" + F(statue.BodySizeSnapshot) + " expected=" + F(spec.bodySize)
                + " pending=" + (statue.PendingExperience != null && statue.PendingExperience.HasAny));

            Hediff_AsfrSolidification h = SolidOf(pawn);
            Check("cold_" + spec.key + "_sealed_hediff_and_no_mental_state",
                h != null && h.IsFullySealed
                && pawn.GetComp<Comp_MindExpansion>() == null
                && !MindExpansionEligibility.IsEligibleAdult(pawn));
            Check("cold_" + spec.key + "_absent_from_spawned_and_unspawned_lists",
                (map.mapPawns.AllPawnsSpawned == null || !map.mapPawns.AllPawnsSpawned.Contains(pawn))
                && (map.mapPawns.AllPawnsUnspawned == null || !map.mapPawns.AllPawnsUnspawned.Contains(pawn)));

            if (checkDisplayed && spec.standThingId >= 0)
            {
                Building_AsfrDisplayStand stand = map.listerThings.AllThings
                    .OfType<Building_AsfrDisplayStand>()
                    .FirstOrDefault(b => b.thingIDNumber == spec.standThingId);
                Check("cold_" + spec.key + "_display_binding_persisted",
                    stand != null && stand.HasDisplayedStatue
                    && ReferenceEquals(stand.DisplayedStatue, statue)
                    && !stand.IsHumanExhibitDisplayed,
                    stand == null ? "no stand" : "stand=" + stand.thingIDNumber
                        + " displayed=" + (stand.HasDisplayedStatue ? stand.DisplayedStatue.thingIDNumber : -1));
            }

            return true;
        }

        private static bool VerifyColdLoadedState()
        {
            string state;
            Dictionary<string, TargetSpec> targets;
            if (!ReadMarker(out state, out targets))
            {
                return false;
            }

            Check("cold1_marker_is_live_state", state == "live", "state=" + state);
            map = Find.Maps != null
                ? Find.Maps.FirstOrDefault(m => m != null && m.uniqueID == liveMapId)
                : null;
            Check("cold1_original_map_unique_id_present", map != null, "map=" + liveMapId);
            if (map == null)
            {
                return false;
            }

            reloadTargets = new List<TargetSpec>
            {
                targets["ratNat"], targets["thrumboNat"], targets["ratActive"], targets["thrumboActive"]
            };
            bool all = true;
            foreach (TargetSpec spec in reloadTargets)
            {
                Thing_AsfrLivingStatue statue = FindStatueForId(map, spec.pawnId);
                all &= VerifyCommonStatue(spec, statue, true);
                Info("COLD1 " + spec.key + " pawn=" + spec.pawnId
                    + " statue=" + (statue != null ? statue.thingIDNumber : -1)
                    + " material=" + spec.material + " source=" + spec.source);
            }

            Check("cold1_exactly_four_target_statues", reloadTargets.All(
                s => CountStatuesForPawnId(s.pawnId) == 1));
            Check("cold1_research_persisted", Thing_AsfrLivingStatue.IsUnsealResearched());
            return all && checkFailures == 0;
        }

        private static void StartUnseal(int index)
        {
            TargetSpec spec = reloadTargets[index];
            unsealStatue = FindStatueForId(map, spec.pawnId);
            if (unsealStatue == null || !unsealStatue.HasInnerPawn)
            {
                Check("unseal_statue_present_" + spec.key, false);
                Finish();
                return;
            }

            unsealOriginal = unsealStatue.InnerPawn;
            IntVec3 opCell = FindFreeCellAround(unsealStatue.Position, 4f);
            if (!opCell.IsValid)
            {
                Check("unseal_free_operator_cell_" + spec.key, false);
                Finish();
                return;
            }

            Pawn op = SpawnColonist(opCell);
            IntVec3 itemCell = FindFreeCellAround(unsealStatue.Position, 4f);
            unsealAntidote = itemCell.IsValid
                ? SpawnItem(AsfrSolidificationRules.AntidoteItemDefName, itemCell, 1)
                : null;
            Job job = unsealStatue != null && unsealAntidote != null
                ? JobDriver_UnsealStatue.CreateJob(unsealStatue, unsealAntidote)
                : null;
            Check("unseal_job_available_" + spec.key, op != null && job != null);
            if (op == null || job == null)
            {
                Finish();
                return;
            }

            bool took = op.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            Check("unseal_job_started_" + spec.key, took);
            if (!took)
            {
                Finish();
                return;
            }

            Info("UNSEAL_START " + spec.key + " originalPawn=" + unsealOriginal.thingIDNumber
                + " originalName=" + unsealOriginal.LabelShort
                + " statue=" + unsealStatue.thingIDNumber
                + " operator=" + op.thingIDNumber + " antidote=" + unsealAntidote.thingIDNumber);
        }

        private static void VerifyJustReleased(int index)
        {
            TargetSpec spec = reloadTargets[index];
            Hediff_AsfrSolidification h = SolidOf(unsealOriginal);
            Check("unseal_" + spec.key + "_same_original_pawn_restored",
                unsealOriginal != null && unsealOriginal.thingIDNumber == spec.pawnId
                && unsealOriginal.Spawned && unsealOriginal.Map == map
                && !unsealOriginal.Dead && !unsealStatue.Spawned
                && !Thing_AsfrLivingStatue.IsPawnMaterialized(unsealOriginal)
                && CountStatuesForPawnId(spec.pawnId) == 0,
                "pawn=" + (unsealOriginal != null ? unsealOriginal.thingIDNumber : -1));
            Check("unseal_" + spec.key + "_real_recovery_started",
                h != null && h.IsRecovering && AsfrApi.IsRecovering(unsealOriginal));
            Check("unseal_" + spec.key + "_antidote_exactly_one_consumed",
                unsealAntidote == null || unsealAntidote.Destroyed || unsealAntidote.stackCount == 0);
            Check("unseal_" + spec.key + "_still_wild_no_three_axis",
                unsealOriginal.Faction == null
                && unsealOriginal.HostFaction == null
                && unsealOriginal.GetComp<Comp_MindExpansion>() == null
                && unsealOriginal.RaceProps.Animal
                && !unsealOriginal.RaceProps.Humanlike);
            Info("UNSEAL_RELEASED " + spec.key + " pawn=" + unsealOriginal.thingIDNumber
                + " cell=" + unsealOriginal.Position + " recovering=" + (h != null && h.IsRecovering)
                + " faction=" + (unsealOriginal.Faction != null ? unsealOriginal.Faction.GetUniqueLoadID() : "null"));
        }

        private static void FinalizeReloadOne()
        {
            foreach (TargetSpec spec in reloadTargets)
            {
                Pawn p = FindSpawnedPawnById(spec.pawnId);
                bool ok = p != null && p.Spawned && p.Map == map && !p.Dead
                    && p.thingIDNumber == spec.pawnId
                    && p.def.defName == spec.defName
                    && p.RaceProps.Animal && !p.RaceProps.Humanlike
                    && p.Faction == null && p.HostFaction == null
                    && p.ageTracker != null && p.ageTracker.Adult
                    && Math.Abs(p.BodySize - spec.bodySize) <= 0.001f
                    && SolidOf(p) == null
                    && !AsfrApi.TryGet(p, out _)
                    && p.GetComp<Comp_MindExpansion>() == null
                    && !MindExpansionEligibility.IsEligibleAdult(p)
                    && !Thing_AsfrLivingStatue.IsPawnMaterialized(p)
                    && CountStatuesForPawnId(spec.pawnId) == 0;
                Check("final_" + spec.key + "_wild_same_identity_no_statue_no_hediff", ok,
                    p == null ? "pawn missing" : "pawn=" + p.thingIDNumber
                        + " faction=" + (p.Faction != null ? p.Faction.GetUniqueLoadID() : "null")
                        + " body=" + F(p.BodySize) + " expected=" + F(spec.bodySize)
                        + " hediff=" + (SolidOf(p) != null)
                        + " statues=" + CountStatuesForPawnId(spec.pawnId));
                Info("FINAL " + spec.key + " originalPawn=" + spec.pawnId
                    + " def=" + (p != null ? p.def.defName : "null")
                    + " bodySize=" + (p != null ? F(p.BodySize) : "null")
                    + " faction=" + (p != null && p.Faction != null ? p.Faction.GetUniqueLoadID() : "null")
                    + " statueCount=" + CountStatuesForPawnId(spec.pawnId)
                    + " hediff=" + (p != null && SolidOf(p) != null));
            }

            foreach (int standId in new[] { ratStandId, thrumboStandId })
            {
                Building_AsfrDisplayStand stand = map.listerThings.AllThings
                    .OfType<Building_AsfrDisplayStand>()
                    .FirstOrDefault(b => b.thingIDNumber == standId);
                Check("final_display_stand_" + standId + "_empty_after_unseal",
                    stand != null && !stand.HasDisplayedAny
                    && stand.DisplayedStatue == null && stand.DisplayedPawn == null);
            }

            WriteMarker("final", reloadTargets);
            GameDataSaveLoader.SaveGame(FinalSaveName);
            string path = GenFilePaths.FilePathForSavedGame(FinalSaveName);
            Check("final_save_written", File.Exists(path), path);
            Info("FINAL_STATE map=" + liveMapId + " finalSave=" + FinalSaveName);
            Finish();
        }

        private static void TickReload2(int now)
        {
            if (phase == 0)
            {
                if (now - reloadStartTick < 30)
                {
                    return;
                }

                VerifyFinalReload();
            }
        }

        private static void VerifyFinalReload()
        {
            string state;
            Dictionary<string, TargetSpec> targets;
            if (!ReadMarker(out state, out targets))
            {
                Finish();
                return;
            }

            Check("cold2_marker_is_final_state", state == "final", "state=" + state);
            map = Find.Maps != null
                ? Find.Maps.FirstOrDefault(m => m != null && m.uniqueID == liveMapId)
                : null;
            Check("cold2_original_map_unique_id_present", map != null, "map=" + liveMapId);
            if (map == null)
            {
                Finish();
                return;
            }

            string[] keys = { "ratNat", "thrumboNat", "ratActive", "thrumboActive" };
            foreach (string key in keys)
            {
                TargetSpec spec = targets[key];
                Pawn p = FindSpawnedPawnById(spec.pawnId);
                int presentById = map.mapPawns.AllPawnsSpawned.Count(
                    x => x != null && x.thingIDNumber == spec.pawnId);
                bool ok = p != null && presentById == 1
                    && p.Spawned && p.Map == map && !p.Dead && !p.Destroyed
                    && p.thingIDNumber == spec.pawnId
                    && p.def.defName == spec.defName
                    && p.RaceProps.Animal && !p.RaceProps.Humanlike
                    && p.Faction == null && p.HostFaction == null
                    && p.ageTracker != null && p.ageTracker.Adult
                    && Math.Abs(p.BodySize - spec.bodySize) <= 0.001f
                    && SolidOf(p) == null
                    && p.GetComp<Comp_MindExpansion>() == null
                    && !MindExpansionEligibility.IsEligibleAdult(p)
                    && !Thing_AsfrLivingStatue.IsPawnMaterialized(p)
                    && CountStatuesForPawnId(spec.pawnId) == 0;
                Check("cold2_" + key + "_exactly_one_wild_pawn_no_statue_no_hediff_no_three_axis", ok,
                    p == null ? "pawn missing" : "pawn=" + p.thingIDNumber + " present=" + presentById
                        + " faction=" + (p.Faction != null ? p.Faction.GetUniqueLoadID() : "null")
                        + " hediff=" + (SolidOf(p) != null)
                        + " statueCount=" + CountStatuesForPawnId(spec.pawnId));
            }

            foreach (int standId in new[] { ratStandId, thrumboStandId })
            {
                Building_AsfrDisplayStand stand = map.listerThings.AllThings
                    .OfType<Building_AsfrDisplayStand>()
                    .FirstOrDefault(b => b.thingIDNumber == standId);
                Check("cold2_display_stand_" + standId + "_remains_empty",
                    stand != null && !stand.HasDisplayedAny
                    && stand.DisplayedStatue == null && stand.DisplayedPawn == null);
            }

            Info("COLD2_DONE map=" + liveMapId + " targetCount=" + keys.Length);
            Finish();
        }
    }

    public class AsfrAnimalQa36GameComponent : GameComponent
    {
        public AsfrAnimalQa36GameComponent(Game game)
        {
        }

        public override void StartedNewGame()
        {
            AsfrAnimalQa36.StartedNewGame();
        }

        public override void LoadedGame()
        {
            AsfrAnimalQa36.LoadedGame();
        }

        public override void GameComponentTick()
        {
            AsfrAnimalQa36.Tick();
        }

        public override void GameComponentUpdate()
        {
            AsfrAnimalQa36.Update();
        }
    }
}
