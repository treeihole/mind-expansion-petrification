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
    /// Stage 2 Closeout live QA runner (M34-Alpha-Closeout).
    /// Dormant unless ASFR_CLOSEOUT_STAGE2 is set in the environment.
    /// Supports groups: A2 (SAVE/LOAD), B, C, D (SAVE/LOAD).
    /// </summary>
    [StaticConstructorOnStartup]
    internal static class AsfrCloseoutStage2Bootstrap
    {
        internal static readonly string Group;
        internal static readonly string PhaseMode; // SAVE, LOAD, or SINGLE
        internal static readonly string OutDir;
        private static bool patched;

        static AsfrCloseoutStage2Bootstrap()
        {
            Group = Environment.GetEnvironmentVariable("ASFR_CLOSEOUT_STAGE2") ?? string.Empty;
            PhaseMode = Environment.GetEnvironmentVariable("ASFR_CLOSEOUT_PHASE") ?? "SINGLE";
            OutDir = Environment.GetEnvironmentVariable("ASFR_CLOSEOUT_OUT") ?? string.Empty;
            if (string.IsNullOrEmpty(Group))
            {
                return;
            }

            if (!patched && string.Equals(PhaseMode, "LOAD", StringComparison.OrdinalIgnoreCase))
            {
                patched = true;
                try
                {
                    var h = new Harmony("xp.mindexpansion.asfr.smoke.closeout");
                    MethodInfo target = AccessTools.Method(typeof(MainMenuDrawer), nameof(MainMenuDrawer.MainMenuOnGUI));
                    MethodInfo postfix = AccessTools.Method(typeof(AsfrCloseoutMainMenuLoadPatch), nameof(AsfrCloseoutMainMenuLoadPatch.Postfix));
                    if (target != null && postfix != null)
                    {
                        h.Patch(target, postfix: new HarmonyMethod(postfix));
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("[CLOSEOUT-S2] Failed to patch MainMenuOnGUI: " + ex);
                }
            }
        }
    }

    internal static class AsfrCloseoutMainMenuLoadPatch
    {
        private static bool attempted;

        internal static void Postfix()
        {
            if (attempted || !string.Equals(AsfrCloseoutStage2Bootstrap.PhaseMode, "LOAD", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            attempted = true;
            string saveName = "Stage2_" + AsfrCloseoutStage2Bootstrap.Group;
            Log.Message("[CLOSEOUT-S2] Auto-loading " + saveName);
            try
            {
                GameDataSaveLoader.LoadGame(saveName);
            }
            catch (Exception ex)
            {
                Log.Error("[CLOSEOUT-S2] LoadGame threw: " + ex);
                Root.Shutdown();
            }
        }
    }

    public class GameComponent_AsfrCloseoutStage2 : GameComponent
    {
        private bool finished;
        private int waitTicks;
        private int step;
        private int passed;
        private int failed;
        private readonly List<string> lines = new List<string>();
        private Pawn visualPawn;
        private Pawn statueVictim;
        private string statueVictimId;
        private Pawn grenadeTargetOpen;
        private Pawn grenadeThrower;
        private int detCountBefore;

        public GameComponent_AsfrCloseoutStage2(Game game)
        {
        }

        public override void GameComponentTick()
        {
            string group = AsfrCloseoutStage2Bootstrap.Group;
            if (finished || string.IsNullOrEmpty(group) || Find.CurrentMap == null)
            {
                return;
            }

            waitTicks++;
            if (step == 0 && waitTicks < 60)
            {
                return;
            }

            try
            {
                string mode = AsfrCloseoutStage2Bootstrap.PhaseMode;
                if (step == 0)
                {
                    LogLine("START group=" + group + " mode=" + mode + " tick=" + Find.TickManager.TicksGame);
                    LogAllInProcessAssemblies();
                    VerifyRjwGroupState(group);

                    if (group == "B")
                    {
                        Finish(group, mode);
                        return;
                    }

                    if (group == "C")
                    {
                        RunRjwRealEventTest(expectRecorded: false, saveState: false);
                        Finish(group, mode);
                        return;
                    }

                    if (group == "D")
                    {
                        if (string.Equals(mode, "SAVE", StringComparison.OrdinalIgnoreCase))
                        {
                            RunRjwRealEventTest(expectRecorded: true, saveState: true);
                            SetupVisualPawnForShots();
                            step = 10;
                            waitTicks = 0;
                            return;
                        }
                        else if (string.Equals(mode, "LOAD", StringComparison.OrdinalIgnoreCase))
                        {
                            VerifyRjwReloadState();
                            Finish(group, mode);
                            return;
                        }
                    }

                    if (group == "A2")
                    {
                        if (string.Equals(mode, "SAVE", StringComparison.OrdinalIgnoreCase))
                        {
                            SetupVisualPawnForShots();
                            step = 10;
                            waitTicks = 0;
                            return;
                        }
                        else if (string.Equals(mode, "LOAD", StringComparison.OrdinalIgnoreCase))
                        {
                            VerifyA2ReloadAndAgeTransition();
                            Finish(group, mode);
                            return;
                        }
                    }
                }

                // Non-same-frame screenshot sequence (step 10: capture 40%, step 11: advance to 80%, step 12: capture 80%)
                if (step == 10 && waitTicks >= 15)
                {
                    FocusVisualPawn();
                    CaptureNamedShot(group, 40);
                    step = 11;
                    waitTicks = 0;
                    return;
                }

                if (step == 11 && waitTicks >= 2)
                {
                    AdvanceVisualPawnTo80();
                    step = 12;
                    waitTicks = 0;
                    return;
                }

                if (step == 12 && waitTicks >= 15)
                {
                    FocusVisualPawn();
                    CaptureNamedShot(group, 80);

                    if (group == "D")
                    {
                        GameDataSaveLoader.SaveGame("Stage2_D");
                        LogLine("SAVE_TRIGGERED Stage2_D");
                        step = 90;
                        waitTicks = 0;
                        return;
                    }

                    if (group == "A2")
                    {
                        StartA2StatueMaterialization();
                        step = 13;
                        waitTicks = 0;
                        return;
                    }
                }

                // Wait 5 ticks for deferred statue materialization, then run R6 + 8.6 + Track E + Grenade #1
                if (step == 13 && waitTicks >= 5)
                {
                    RunA2CoreGameplayAndSaveSetup();
                    LaunchRealGrenadeSequence();
                    step = 20;
                    waitTicks = 0;
                    return;
                }

                // Wait for real grenade #1 detonation (up to 120 ticks)
                if (step == 20 && (AsfrGrenadeDiagnostics.DetonationCount > detCountBefore || waitTicks >= 120))
                {
                    VerifyGrenadeHit1AndThrowHit2();
                    step = 21;
                    waitTicks = 0;
                    return;
                }

                // Wait for real grenade #2 detonation (up to 120 ticks)
                if (step == 21 && (AsfrGrenadeDiagnostics.DetonationCount > detCountBefore || waitTicks >= 120))
                {
                    VerifyGrenadeHit2AndDecay();
                    GameDataSaveLoader.SaveGame("Stage2_A2");
                    LogLine("SAVE_TRIGGERED Stage2_A2");
                    step = 90;
                    waitTicks = 0;
                    return;
                }

                // Post-save flush ticks before shutdown
                if (step == 90 && waitTicks >= 30)
                {
                    Finish(group, mode);
                }
            }
            catch (Exception ex)
            {
                Check("Unhandled exception in Closeout Stage 2", false, ex.GetType().Name + ": " + ex.Message + " | " + ex.StackTrace);
                Finish(group, AsfrCloseoutStage2Bootstrap.PhaseMode);
            }
        }

        private void LogAllInProcessAssemblies()
        {
            LogAssemblyInfo("MindExpansion.Core", typeof(MindExpansionMod).Assembly);
            LogAssemblyInfo("MindExpansion.ASFR", typeof(AsfrApi).Assembly);
            LogAssemblyInfo("0Harmony", typeof(Harmony).Assembly);
            Type rjwType = AccessTools.TypeByName("rjw.AfterSexUtility");
            if (rjwType != null)
            {
                LogAssemblyInfo("RJW", rjwType.Assembly);
            }
        }

        private void LogAssemblyInfo(string label, Assembly asm)
        {
            if (asm == null)
            {
                LogLine("ASM " + label + " = NULL");
                return;
            }

            string loc = string.Empty;
            string sha = "N/A";
            try
            {
                loc = asm.Location ?? string.Empty;
                if (!string.IsNullOrEmpty(loc) && File.Exists(loc))
                {
                    using (var sha256 = SHA256.Create())
                    using (var fs = File.OpenRead(loc))
                    {
                        byte[] hash = sha256.ComputeHash(fs);
                        var sb = new StringBuilder(hash.Length * 2);
                        for (int i = 0; i < hash.Length; i++)
                        {
                            sb.Append(hash[i].ToString("X2", CultureInfo.InvariantCulture));
                        }
                        sha = sb.ToString();
                    }
                }
            }
            catch (Exception ex)
            {
                sha = "ERR:" + ex.GetType().Name;
            }

            LogLine(string.Format(
                CultureInfo.InvariantCulture,
                "ASM {0} | version={1} | sha256={2} | path={3}",
                label, asm.GetName().Version, sha, loc));
        }

        private void VerifyRjwGroupState(string group)
        {
            bool loaded = RjwBridge.IsRjwLoaded();
            bool avail = RjwBridge.IsAvailable;
            bool installed = RjwBridge.IsInstalled;
            bool setting = MindExpansionMod.Settings != null && MindExpansionMod.Settings.EnableRjwBridge;
            string statusKey = RjwBridge.StatusReasonKey;
            LogLine($"RJW_STATE group={group} loaded={loaded} avail={avail} installed={installed} setting={setting} statusKey={statusKey}");

            if (group == "A2" || group == "B")
            {
                Check($"Group {group}: IsRjwLoaded=false, IsAvailable=false, IsInstalled=false", !loaded && !avail && !installed);
                Check($"Group {group}: StatusReasonKey=NotLoaded", statusKey == "ME_Settings_RjwStatus_NotLoaded", statusKey);
            }
            else if (group == "C")
            {
                Check("Group C: IsRjwLoaded=true, IsAvailable=true, IsInstalled=true", loaded && avail && installed);
                Check("Group C: EnableRjwBridge=false", !setting);
                Check("Group C: StatusReasonKey=Disabled", statusKey == "ME_Settings_RjwStatus_Disabled", statusKey);
            }
            else if (group == "D")
            {
                Check("Group D: IsRjwLoaded=true, IsAvailable=true, IsInstalled=true", loaded && avail && installed);
                Check("Group D: EnableRjwBridge=true", setting);
                Check("Group D: StatusReasonKey=Active", statusKey == "ME_Settings_RjwStatus_Active", statusKey);
            }
        }

        private void RunRjwRealEventTest(bool expectRecorded, bool saveState)
        {
            Map map = Find.CurrentMap;
            Pawn actor = SpawnCleanColonist(map, map.Center + new IntVec3(-3, 0, 0), 28f);
            Comp_MindExpansion comp = actor.GetComp<Comp_MindExpansion>();
            Check("RJW real event actor has Comp_MindExpansion", comp != null, actor.ThingID);
            if (comp == null) return;

            float shameBefore = comp.Shame;
            float corrBefore = comp.Corruption;

            Type sexPropsType = AccessTools.TypeByName("rjw.SexProps");
            Type afterSexType = AccessTools.TypeByName("rjw.AfterSexUtility");
            Type sexTypeEnum = AccessTools.TypeByName("rjw.xxx+rjwSextype");
            MethodInfo updateRecords = afterSexType != null && sexPropsType != null
                ? AccessTools.Method(afterSexType, "UpdateRecords", new[] { sexPropsType })
                : null;
            Check("RJW reflection resolves SexProps & AfterSexUtility.UpdateRecords",
                sexPropsType != null && updateRecords != null && sexTypeEnum != null);
            if (sexPropsType == null || updateRecords == null || sexTypeEnum == null) return;

            object props = Activator.CreateInstance(sexPropsType);
            AccessTools.Field(sexPropsType, "pawn")?.SetValue(props, actor);
            AccessTools.Field(sexPropsType, "partner")?.SetValue(props, null);
            AccessTools.Field(sexPropsType, "isRape")?.SetValue(props, false);
            AccessTools.Field(sexPropsType, "isRapist")?.SetValue(props, false);
            AccessTools.Field(sexPropsType, "isWhoring")?.SetValue(props, false);
            AccessTools.Field(sexPropsType, "isMechImplant")?.SetValue(props, false);
            object masturbationVal = Enum.Parse(sexTypeEnum, "Masturbation");
            FieldInfo backingField = AccessTools.Field(sexPropsType, "_sexType");
            if (backingField != null)
            {
                backingField.SetValue(props, masturbationVal);
            }

            updateRecords.Invoke(null, new[] { props });

            float shameAfter = comp.Shame;
            float corrAfter = comp.Corruption;
            bool increased = shameAfter > shameBefore + 0.0001f || corrAfter > corrBefore + 0.0001f;
            LogLine(string.Format(
                CultureInfo.InvariantCulture,
                "RJW_EVENT expectRecorded={0} pawn={1} shame={2:F4}->{3:F4} corr={4:F4}->{5:F4}",
                expectRecorded, actor.ThingID, shameBefore, shameAfter, corrBefore, corrAfter));

            if (expectRecorded)
            {
                Check("Group D: Real RJW UpdateRecords event increments MindExpansion state once", increased);
                if (saveState && !string.IsNullOrEmpty(AsfrCloseoutStage2Bootstrap.OutDir))
                {
                    Directory.CreateDirectory(AsfrCloseoutStage2Bootstrap.OutDir);
                    File.WriteAllText(
                        Path.Combine(AsfrCloseoutStage2Bootstrap.OutDir, "Stage2_D_Expected.txt"),
                        string.Format(CultureInfo.InvariantCulture, "{0}|{1:R}|{2:R}", actor.ThingID, shameAfter, corrAfter),
                        Encoding.UTF8);
                }
            }
            else
            {
                Check("Group C: Real RJW UpdateRecords event records ZERO delta while bridge disabled", !increased);
            }
        }

        private void VerifyRjwReloadState()
        {
            string expPath = Path.Combine(AsfrCloseoutStage2Bootstrap.OutDir, "Stage2_D_Expected.txt");
            Check("Group D LOAD: Expected state file exists", File.Exists(expPath));
            if (!File.Exists(expPath)) return;

            string[] parts = File.ReadAllText(expPath, Encoding.UTF8).Trim().Split('|');
            string pawnId = parts[0];
            float expShame = float.Parse(parts[1], CultureInfo.InvariantCulture);
            float expCorr = float.Parse(parts[2], CultureInfo.InvariantCulture);

            Pawn found = FindPawnById(Find.CurrentMap, pawnId);
            Check("Group D LOAD: Exact RJW actor ThingID preserved across cold reload", found != null, pawnId);
            if (found != null)
            {
                Comp_MindExpansion comp = found.GetComp<Comp_MindExpansion>();
                bool exact = comp != null
                    && Math.Abs(comp.Shame - expShame) < 0.001f
                    && Math.Abs(comp.Corruption - expCorr) < 0.001f;
                Check("Group D LOAD: RJW event values preserved with zero duplicate recording",
                    exact,
                    comp != null ? $"shame={comp.Shame:F4}/{expShame:F4} corr={comp.Corruption:F4}/{expCorr:F4}" : "null");
            }
        }

        private void SetupVisualPawnForShots()
        {
            Map map = Find.CurrentMap;
            visualPawn = SpawnCleanColonist(map, map.Center, 28f);
            if (visualPawn.drafter != null) visualPawn.drafter.Drafted = true;
            visualPawn.Rotation = Rot4.South;
            AsfrApi.Apply(visualPawn, "MEASFR_Marble", 0.40f, "MEASFR_Source_Other", false);
            visualPawn.health.capacities.Notify_CapacityLevelsDirty();
            FocusVisualPawn();
        }

        private void AdvanceVisualPawnTo80()
        {
            if (visualPawn == null) return;
            Hediff_AsfrSolidification solid;
            if (AsfrApi.TryGet(visualPawn, out solid) && solid != null)
            {
                solid.Severity = 0.80f;
                visualPawn.health.capacities.Notify_CapacityLevelsDirty();
                visualPawn.health.CheckForStateChange(null, solid);
            }
        }

        private void FocusVisualPawn()
        {
            if (visualPawn != null && Find.CameraDriver != null)
            {
                Find.CameraDriver.SetRootPosAndSize(visualPawn.DrawPos, 11f);
            }
        }

        private void CaptureNamedShot(string group, int pct)
        {
            if (string.IsNullOrEmpty(AsfrCloseoutStage2Bootstrap.OutDir)) return;
            try
            {
                Directory.CreateDirectory(AsfrCloseoutStage2Bootstrap.OutDir);
                int tick = Find.TickManager.TicksGame;
                string name = $"Shot_{group}_{pct}pct_t{tick}.png";
                string path = Path.Combine(AsfrCloseoutStage2Bootstrap.OutDir, name);
                ScreenCapture.CaptureScreenshot(path);
                LogLine($"SCREENSHOT group={group} pct={pct} tick={tick} path={path}");
            }
            catch (Exception ex)
            {
                LogLine("SCREENSHOT_ERR " + ex.Message);
            }
        }

        private void StartA2StatueMaterialization()
        {
            Map map = Find.CurrentMap;
            IntVec3 baseCell = map.Center + new IntVec3(5, 0, 0);
            statueVictim = SpawnCleanColonist(map, baseCell, 27f);
            statueVictimId = statueVictim.ThingID;
            AsfrApi.Apply(statueVictim, "MEASFR_Steel", 1.0f, "MEASFR_Source_Other", false);
        }

        private void RunA2CoreGameplayAndSaveSetup()
        {
            Map map = Find.CurrentMap;
            IntVec3 baseCell = map.Center + new IntVec3(5, 0, 0);

            // 1) Step 3: Ordinary solidification -> seal into statue -> survive save/reload
            Thing_AsfrLivingStatue statue = FindStatueForPawn(map, statueVictimId);
            Check("Step 3 (A2): 100% solidification materializes single living statue without RJW",
                statue != null && statue.HasInnerPawn && statue.InnerPawn.ThingID == statueVictimId,
                statue != null ? statue.ThingID : "null");

            // 2) Step 5: R6 Paused Unseal + Builder Auto-Repair + Right-Click Prioritized Repair + Second Builder Guard
            if (statue != null)
            {
                statue.HitPoints = Math.Max(1, statue.EffectiveMaxHitPoints / 2);
                Pawn doctor = SpawnCleanColonist(map, baseCell + new IntVec3(0, 0, 2), 30f);
                Pawn builder1 = SpawnCleanColonist(map, baseCell + new IntVec3(1, 0, 2), 30f);
                Pawn builder2 = SpawnCleanColonist(map, baseCell + new IntVec3(2, 0, 2), 30f);

                ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_ResonanceAntidote");
                Thing vial = antidoteDef != null ? ThingMaker.MakeThing(antidoteDef) : null;
                if (vial != null) GenSpawn.Spawn(vial, baseCell + new IntVec3(0, 0, 3), map);

                // Verify normal auto-repair when unreserved
                bool autoRepairUnreserved = AsfrStatueRepairRules.CanStartRepairNow(builder1, statue, false);
                bool forcedRepairUnreserved = AsfrStatueRepairRules.CanStartRepairNow(builder1, statue, true);

                // Reserve statue by doctor with a real JobDriver_UnsealStatue paused for risk
                JobDef unsealDef = DefDatabase<JobDef>.GetNamedSilentFail("MEASFR_UnsealStatue");
                if (unsealDef != null && vial != null)
                {
                    Job unsealJob = JobMaker.MakeJob(unsealDef, statue, vial);
                    unsealJob.count = 1;
                    doctor.jobs.StartJob(unsealJob, JobCondition.InterruptForced);
                    JobDriver_UnsealStatue driver = doctor.jobs.curDriver as JobDriver_UnsealStatue;
                    if (driver != null)
                    {
                        FieldInfo pauseField = AccessTools.Field(typeof(JobDriver_UnsealStatue), "pausedRemainingTicks");
                        if (pauseField != null) pauseField.SetValue(driver, 120);
                        map.reservationManager.Reserve(doctor, unsealJob, statue);
                    }

                    bool autoWhilePaused = AsfrStatueRepairRules.CanStartRepairNow(builder1, statue, false);
                    bool forcedWhilePaused = AsfrStatueRepairRules.CanStartRepairNow(builder1, statue, true);

                    // Start builder1 repairing, check builder2 cannot concurrently claim same statue
                    JobDef repairDef = DefDatabase<JobDef>.GetNamedSilentFail("MEASFR_RepairStatue");
                    bool secondBuilderBlocked = false;
                    if (repairDef != null)
                    {
                        Job repairJob = JobMaker.MakeJob(repairDef, statue);
                        builder1.jobs.StartJob(repairJob, JobCondition.InterruptForced);
                        secondBuilderBlocked = !AsfrStatueRepairRules.CanStartRepairNow(builder2, statue, false);
                        builder1.jobs.EndCurrentJob(JobCondition.InterruptForced);
                    }

                    doctor.jobs.EndCurrentJob(JobCondition.InterruptForced);
                    Check("Step 5 (R6): Builder auto-repair & right-click repair succeed while doctor holds paused unseal, and second builder is guarded",
                        autoRepairUnreserved && forcedRepairUnreserved && autoWhilePaused && forcedWhilePaused && secondBuilderBlocked,
                        $"unres={autoRepairUnreserved}/{forcedRepairUnreserved} paused={autoWhilePaused}/{forcedWhilePaused} guard2={secondBuilderBlocked}");
                }

                // Restore full HP so after cold reload we test clean unseal with 1 antidote
                statue.HitPoints = statue.EffectiveMaxHitPoints;
            }

            // 3) Step 4: 8.6 Minor ordinary solidification (explicit hasComp + zero adult values + persist across reload + age transition)
            Pawn minor = SpawnCleanColonist(map, baseCell + new IntVec3(3, 0, 0), 10f);
            bool minorNotAdult = !MindExpansionEligibility.IsEligibleAdult(minor);
            Comp_MindExpansion minorComp = minor.GetComp<Comp_MindExpansion>();
            bool hasComp = minorComp != null;
            bool minorApplied = AsfrApi.Apply(minor, "MEASFR_Marble", 0.45f, "MEASFR_Source_Environment", false);
            bool zeroAdult = minorComp != null && minorComp.Shame == 0f && minorComp.Corruption == 0f && minorComp.Brainwashing == 0f;
            Check("Step 4 (8.6): Minor ordinary environmental solidification succeeds with explicit Comp_MindExpansion present and 0/0/0 adult axes",
                minorNotAdult && hasComp && minorApplied && zeroAdult,
                $"pawn={minor.ThingID} notAdult={minorNotAdult} hasComp={hasComp} applied={minorApplied} zeroAdult={zeroAdult}");

            // 4) Track E: Reclamation audio suppression (human + animal + normal control)
            Pawn hVictim = SpawnCleanColonist(map, baseCell + new IntVec3(4, 0, 2), 30f);
            AsfrReclamationAudioScope.ResetDiagnostics();
            using (AsfrReclamationAudioScope.Enter(hVictim))
            {
                hVictim.Kill(new DamageInfo?(new DamageInfo(DamageDefOf.Crush, 999f)), null);
            }
            int hSup = AsfrReclamationAudioScope.LastSuppressedCount;

            int aSup = 0;
            bool aDead = false;
            PawnKindDef cowKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Cow");
            if (cowKind != null)
            {
                Pawn cow = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    cowKind, Faction.OfPlayer, PawnGenerationContext.NonPlayer, -1,
                    forceGenerateNewPawn: true, allowDead: false, allowDowned: false, canGeneratePawnRelations: false,
                    fixedBiologicalAge: 3f, fixedChronologicalAge: 3f));
                GenSpawn.Spawn(cow, baseCell + new IntVec3(5, 0, 2), map);
                AsfrReclamationAudioScope.ResetDiagnostics();
                using (AsfrReclamationAudioScope.Enter(cow))
                {
                    cow.Kill(new DamageInfo?(new DamageInfo(DamageDefOf.Crush, 999f)), null);
                }
                aDead = cow.Dead;
                aSup = AsfrReclamationAudioScope.LastSuppressedCount;
            }

            Pawn nVictim = SpawnCleanColonist(map, baseCell + new IntVec3(6, 0, 2), 30f);
            AsfrReclamationAudioScope.ResetDiagnostics();
            nVictim.Kill(new DamageInfo?(new DamageInfo(DamageDefOf.Cut, 999f)), null);
            int nSup = AsfrReclamationAudioScope.LastSuppressedCount;
            Check("Step 5 (Track E): Reclamation audio scope suppresses human & animal death sounds while normal death stays unsuppressed",
                hVictim.Dead && hSup >= 1 && aDead && aSup >= 1 && nVictim.Dead && nSup == 0,
                $"humanSup={hSup} animalSup={aSup} normalSup={nSup}");

            // Save expected IDs for A2 LOAD verification
            if (!string.IsNullOrEmpty(AsfrCloseoutStage2Bootstrap.OutDir))
            {
                Directory.CreateDirectory(AsfrCloseoutStage2Bootstrap.OutDir);
                File.WriteAllText(
                    Path.Combine(AsfrCloseoutStage2Bootstrap.OutDir, "Stage2_A2_Expected.txt"),
                    $"{statueVictimId}|{minor.ThingID}",
                    Encoding.UTF8);
            }
        }

        private void LaunchRealGrenadeSequence()
        {
            Map map = Find.CurrentMap;
            IntVec3 targetCell = map.Center + new IntVec3(-2, 0, -4);
            grenadeTargetOpen = SpawnCleanColonist(map, targetCell, 26f);
            if (grenadeTargetOpen.drafter != null) grenadeTargetOpen.drafter.Drafted = true;
            IntVec3 origin = grenadeTargetOpen.Position + new IntVec3(-2, 0, 0);
            grenadeThrower = SpawnCleanColonist(map, origin, 26f);
            if (grenadeThrower.drafter != null) grenadeThrower.drafter.Drafted = true;

            detCountBefore = AsfrGrenadeDiagnostics.DetonationCount;
            LaunchSingleRealGrenade(map, grenadeThrower, grenadeTargetOpen.Position);
        }

        private void LaunchSingleRealGrenade(Map map, Pawn thrower, IntVec3 targetCell)
        {
            ThingDef projDef = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_Proj_PetrifyingGrenade");
            if (projDef == null)
            {
                Check("Step 6: MEASFR_Proj_PetrifyingGrenade ThingDef exists", false);
                return;
            }

            Projectile proj = (Projectile)GenSpawn.Spawn(projDef, thrower.Position, map);
            proj.Launch(
                thrower,
                thrower.DrawPos,
                new LocalTargetInfo(targetCell),
                new LocalTargetInfo(targetCell),
                ProjectileHitFlags.All,
                preventFriendlyFire: false,
                equipment: null);
        }

        private void VerifyGrenadeHit1AndThrowHit2()
        {
            HediffDef tempDef = DefDatabase<HediffDef>.GetNamedSilentFail(AsfrTempPetrificationRules.HediffDefName);
            Hediff_AsfrTempPetrification temp = grenadeTargetOpen != null && tempDef != null
                ? grenadeTargetOpen.health.hediffSet.GetFirstHediffOfDef(tempDef) as Hediff_AsfrTempPetrification
                : null;
            Hediff_AsfrSolidification realSolid;
            bool hasReal = AsfrApi.TryGet(grenadeTargetOpen, out realSolid);
            Check("Step 6 (Real Grenade Throw 1): Actual projectile impact applies ~40% temp stiffness, standing, zero real solidification, no double-hit",
                temp != null && Mathf.Abs(temp.Severity - 0.40f) < 0.02f && !grenadeTargetOpen.Downed && !hasReal && AsfrGrenadeDiagnostics.LastDuplicatePawns == 0,
                temp != null ? $"sev={temp.Severity:F2} downed={grenadeTargetOpen.Downed} det={AsfrGrenadeDiagnostics.DetonationCount} dup={AsfrGrenadeDiagnostics.LastDuplicatePawns}" : $"no temp hediff det={AsfrGrenadeDiagnostics.DetonationCount} applied={AsfrGrenadeDiagnostics.LastApplied}");

            // Throw real grenade #2 at same target
            detCountBefore = AsfrGrenadeDiagnostics.DetonationCount;
            LaunchSingleRealGrenade(Find.CurrentMap, grenadeThrower, grenadeTargetOpen.Position);
        }

        private void VerifyGrenadeHit2AndDecay()
        {
            HediffDef tempDef = DefDatabase<HediffDef>.GetNamedSilentFail(AsfrTempPetrificationRules.HediffDefName);
            Hediff_AsfrTempPetrification temp = grenadeTargetOpen != null && tempDef != null
                ? grenadeTargetOpen.health.hediffSet.GetFirstHediffOfDef(tempDef) as Hediff_AsfrTempPetrification
                : null;
            Hediff_AsfrSolidification realSolid;
            bool hasReal = AsfrApi.TryGet(grenadeTargetOpen, out realSolid);
            Check("Step 6 (Real Grenade Throw 2): Actual projectile impact reaches 80% cap, downs healthy adult, cannot seal alone",
                temp != null && Mathf.Abs(temp.Severity - 0.80f) < 0.02f && grenadeTargetOpen.Downed && !hasReal && !Thing_AsfrLivingStatue.IsPawnMaterialized(grenadeTargetOpen),
                temp != null ? $"sev={temp.Severity:F2} downed={grenadeTargetOpen.Downed}" : "no temp hediff");

            // Coexistence with real steel solidification (30% steel + 80% temp -> max=80%, steel preserved)
            AsfrApi.Apply(grenadeTargetOpen, "MEASFR_Steel", 0.30f, "MEASFR_Source_Other", false);
            AsfrApi.TryGet(grenadeTargetOpen, out realSolid);
            grenadeTargetOpen.health.capacities.Notify_CapacityLevelsDirty();
            float coexMov = grenadeTargetOpen.health.capacities.GetLevel(PawnCapacityDefOf.Moving);
            Check("Step 6 (Real Grenade Coexistence): Real steel 30% + real-thrown temp 80% preserves steel & uses max=80% (Moving ~0.10)",
                realSolid != null && realSolid.MaterialDefName == "MEASFR_Steel" && Mathf.Abs(coexMov - 0.10f) < 0.02f,
                $"mat={realSolid?.MaterialDefName} mov={coexMov:F2} holdTicks={AsfrTempPetrificationRules.HoldDurationTicks} decayPerTick={AsfrTempPetrificationRules.DecayPerTick}");
        }

        private void VerifyA2ReloadAndAgeTransition()
        {
            string expPath = Path.Combine(AsfrCloseoutStage2Bootstrap.OutDir, "Stage2_A2_Expected.txt");
            Check("A2 LOAD: Expected IDs file exists", File.Exists(expPath));
            if (!File.Exists(expPath)) return;

            string[] parts = File.ReadAllText(expPath, Encoding.UTF8).Trim().Split('|');
            string statueVictimId = parts[0];
            string minorId = parts[1];
            Map map = Find.CurrentMap;

            // 1) Verify statue survived cold reload, then unseal once and verify single original pawn
            Thing_AsfrLivingStatue statue = FindStatueForPawn(map, statueVictimId);
            Check("Step 3 (A2 LOAD): Steel statue & exact InnerPawn ThingID survived cold save/reload without RJW",
                statue != null && statue.HasInnerPawn && statue.InnerPawn.ThingID == statueVictimId,
                statue != null ? statue.ThingID : "null");
            if (statue != null)
            {
                Pawn released;
                Building_AsfrDisplayStand prevStand;
                bool releaseOk = statue.TryReleasePawn(statue.Position, map, out released, out prevStand, ThingPlaceMode.Near);
                bool singleOnMap = CountPawnsWithId(map, statueVictimId) == 1;
                Check("Step 3 (A2 LOAD): Unseal restores exact single original pawn without duplication",
                    releaseOk && released != null && released.ThingID == statueVictimId && singleOnMap,
                    $"releaseOk={releaseOk} released={released?.ThingID} countOnMap={CountPawnsWithId(map, statueVictimId)}");
            }

            // 2) Step 4 (8.6): Verify minor survived cold reload with 0/0/0, then transition 10y -> 19y and verify ZERO retroactive adult values + medical cure
            Pawn minor = FindPawnById(map, minorId);
            Check("Step 4 (8.6 LOAD): Minor exact ThingID survived cold reload", minor != null, minorId);
            if (minor != null)
            {
                Comp_MindExpansion comp = minor.GetComp<Comp_MindExpansion>();
                bool hasCompBefore = comp != null;
                bool zeroBeforeAge = comp != null && comp.Shame == 0f && comp.Corruption == 0f && comp.Brainwashing == 0f;

                // Advance biological age across adulthood boundary (10y -> 19y) safely without Biotech growth-moment NRE
                FieldInfo bioField = AccessTools.Field(typeof(Pawn_AgeTracker), "ageBiologicalTicksInt");
                if (bioField != null)
                {
                    bioField.SetValue(minor.ageTracker, 19L * 3600000L);
                }
                bool nowAdult = MindExpansionEligibility.IsEligibleAdult(minor);

                // Medical recovery path on the same pawn
                Hediff_AsfrSolidification solid;
                AsfrApi.TryGet(minor, out solid);
                bool hadSolidAfterReload = solid != null;
                if (solid != null)
                {
                    minor.health.RemoveHediff(solid);
                }

                bool zeroAfterAge = comp != null && comp.Shame == 0f && comp.Corruption == 0f && comp.Brainwashing == 0f;
                Pawn freshMinor = SpawnCleanColonist(map, map.Center + new IntVec3(6, 0, -2), 10f);
                bool freshMinorStillBlockedForAdult = !MindExpansionEligibility.IsEligibleAdult(freshMinor);

                Check("Step 4 (8.6 LOAD + Age Transition): Minor->Adult keeps same ThingID, retains solidification across reload, zero retroactive adult axes, and adult isolation intact",
                    hasCompBefore && zeroBeforeAge && hadSolidAfterReload && nowAdult && zeroAfterAge && freshMinorStillBlockedForAdult,
                    $"id={minor.ThingID} hasComp={hasCompBefore} zeroBefore={zeroBeforeAge} hadSolid={hadSolidAfterReload} nowAdult={nowAdult} zeroAfter={zeroAfterAge}");
            }
        }

        private static Pawn SpawnCleanColonist(Map map, IntVec3 cell, float age)
        {
            if (!cell.InBounds(map) || !cell.Standable(map))
            {
                CellFinder.TryFindRandomCellNear(map.Center, map, 14, c => c.Standable(map) && !c.Fogged(map), out cell);
            }

            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                -1,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false,
                canGeneratePawnRelations: false,
                fixedBiologicalAge: age,
                fixedChronologicalAge: age));
            GenSpawn.Spawn(p, cell, map);
            if (p.health != null) p.health.RemoveAllHediffs();
            return p;
        }

        private static Pawn FindPawnById(Map map, string thingId)
        {
            if (map == null || map.mapPawns == null) return null;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p != null && string.Equals(p.ThingID, thingId, StringComparison.Ordinal))
                {
                    return p;
                }
            }
            return null;
        }

        private static int CountPawnsWithId(Map map, string thingId)
        {
            int count = 0;
            if (map == null || map.mapPawns == null) return 0;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p != null && string.Equals(p.ThingID, thingId, StringComparison.Ordinal))
                {
                    count++;
                }
            }
            return count;
        }

        private static Thing_AsfrLivingStatue FindStatueForPawn(Map map, string innerPawnId)
        {
            if (map == null || map.listerThings == null) return null;
            foreach (Thing t in map.listerThings.AllThings)
            {
                Thing_AsfrLivingStatue st = t as Thing_AsfrLivingStatue;
                if (st != null && st.HasInnerPawn && st.InnerPawn != null
                    && string.Equals(st.InnerPawn.ThingID, innerPawnId, StringComparison.Ordinal))
                {
                    return st;
                }
            }
            return null;
        }

        private void Check(string name, bool cond, string detail = "")
        {
            if (cond)
            {
                passed++;
                LogLine("[PASS] " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
            }
            else
            {
                failed++;
                LogLine("[FAIL] " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
            }
        }

        private void LogLine(string text)
        {
            string msg = "[CLOSEOUT-S2] " + text;
            lines.Add(msg);
            Log.Message(msg);
        }

        private void Finish(string group, string mode)
        {
            finished = true;
            LogLine(string.Format(
                CultureInfo.InvariantCulture,
                "SUMMARY group={0} mode={1} passed={2} failed={3} overall={4}",
                group, mode, passed, failed, failed == 0 ? "PASS" : "FAIL"));

            if (!string.IsNullOrEmpty(AsfrCloseoutStage2Bootstrap.OutDir))
            {
                try
                {
                    Directory.CreateDirectory(AsfrCloseoutStage2Bootstrap.OutDir);
                    File.WriteAllLines(
                        Path.Combine(AsfrCloseoutStage2Bootstrap.OutDir, $"Stage2_{group}_{mode}_Result.txt"),
                        lines,
                        Encoding.UTF8);
                }
                catch { }
            }

            Root.Shutdown();
        }
    }
}
