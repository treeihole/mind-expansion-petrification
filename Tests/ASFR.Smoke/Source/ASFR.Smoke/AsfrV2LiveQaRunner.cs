using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using MindExpansion;
using MindExpansion.ASFR;
using MindExpansion.Bridge;
using RimWorld;
using UnityEngine;
using Verse;

namespace ASFR.Smoke
{
    /// <summary>
    /// Live QA runner for Public Alpha Phase 2 (02-Optimize-V2.txt).
    /// Dormant unless ASFR_V2_QA_GROUP is set in the environment.
    /// Supports groups: A2 (no RJW), B (RJW disabled), C (RJW enabled, bridge off),
    /// D (RJW enabled, bridge on), and optional cold-load old-save check (ASFR_V2_QA_OLDSAVE=1).
    /// </summary>
    public class GameComponent_AsfrV2LiveQa : GameComponent
    {
        private bool started;
        private bool finished;
        private int waitTicks;
        private int phase;
        private Pawn visualPawn;
        private int passed;
        private int failed;
        private readonly List<string> lines = new List<string>();
        private string group;
        private string outDir;
        private bool runGameplay;
        private bool isOldSave;

        public GameComponent_AsfrV2LiveQa(Game game)
        {
        }

        public override void GameComponentTick()
        {
            if (finished)
            {
                return;
            }

            if (!started)
            {
                group = Environment.GetEnvironmentVariable("ASFR_V2_QA_GROUP") ?? string.Empty;
                if (string.IsNullOrEmpty(group))
                {
                    finished = true;
                    return;
                }

                outDir = Environment.GetEnvironmentVariable("ASFR_V2_QA_OUT") ?? string.Empty;
                runGameplay = string.Equals(Environment.GetEnvironmentVariable("ASFR_V2_QA_GAMEPLAY"), "1", StringComparison.Ordinal);
                isOldSave = string.Equals(Environment.GetEnvironmentVariable("ASFR_V2_QA_OLDSAVE"), "1", StringComparison.Ordinal);
                started = true;
                waitTicks = 0;
                phase = 0;
                LogLine("START group=" + group + " gameplay=" + runGameplay + " oldSave=" + isOldSave);
            }

            waitTicks++;
            if (Find.CurrentMap == null || waitTicks < 60)
            {
                return;
            }

            try
            {
                if (phase == 0)
                {
                    if (group == "DEMO")
                    {
                        LaunchInteractiveDemo();
                        finished = true;
                        return;
                    }

                    RunRjwConfigChecks();
                    if (isOldSave)
                    {
                        RunOldSaveChecks();
                    }

                    if (!runGameplay)
                    {
                        FinishAndShutdown();
                        return;
                    }

                    SetupVisualAndCurveChecks();
                    phase = 1;
                    waitTicks = 0;
                    return;
                }

                if (phase == 1 && waitTicks >= 20)
                {
                    FocusVisualPawn();
                    CaptureShot("V2_Visual_40pct.png");
                    AdvanceVisualTo80();
                    phase = 2;
                    waitTicks = 0;
                    return;
                }

                if (phase == 2 && waitTicks >= 20)
                {
                    FocusVisualPawn();
                    CaptureShot("V2_Visual_80pct.png");
                    RunRemainingGameplayChecks();
                    FinishAndShutdown();
                }
            }
            catch (Exception ex)
            {
                Check("Unhandled exception in V2 Live QA", false, ex.GetType().Name + ": " + ex.Message);
                FinishAndShutdown();
            }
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
            string msg = "[ASFR-V2-QA] " + text;
            lines.Add(msg);
            Log.Message(msg);
        }

        private void RunRjwConfigChecks()
        {
            bool avail = RjwBridge.IsAvailable;
            bool enabledSetting = MindExpansionMod.Settings != null && MindExpansionMod.Settings.EnableRjwBridge;
            string statusKey = RjwBridge.StatusReasonKey;
            LogLine("RJW_STATE avail=" + avail + " setting=" + enabledSetting + " statusKey=" + statusKey);

            if (group == "A2" || group == "B")
            {
                Check("Group " + group + ": RjwBridge.IsAvailable is false", !avail);
                Check("Group " + group + ": StatusReasonKey is NotLoaded", statusKey == "ME_Settings_RjwStatus_NotLoaded", statusKey);
            }
            else if (group == "C")
            {
                Check("Group C: RjwBridge.IsAvailable is true", avail);
                Check("Group C: EnableRjwBridge setting is false", !enabledSetting);
                Check("Group C: StatusReasonKey is Disabled", statusKey == "ME_Settings_RjwStatus_Disabled", statusKey);
            }
            else if (group == "D")
            {
                Check("Group D: RjwBridge.IsAvailable is true", avail);
                Check("Group D: EnableRjwBridge setting is true", enabledSetting);
                Check("Group D: StatusReasonKey is Active", statusKey == "ME_Settings_RjwStatus_Active", statusKey);
            }

            WorkGiverDef repairWg = DefDatabase<WorkGiverDef>.GetNamedSilentFail("MEASFR_RepairStatueWork");
            Check("Track F 8.7: MEASFR_RepairStatueWork resolves WorkTypeDef Construction",
                repairWg != null && repairWg.workType == WorkTypeDefOf.Construction,
                repairWg != null && repairWg.workType != null ? repairWg.workType.defName : "null");
        }

        private void RunOldSaveChecks()
        {
            Map map = Find.CurrentMap;
            int pawnsCount = map != null && map.mapPawns != null ? map.mapPawns.AllPawnsSpawnedCount : 0;
            Check("Group D OldSave: cold-loaded R2 save has active map and spawned pawns",
                map != null && pawnsCount > 0, "pawns=" + pawnsCount);
        }

        private void LaunchInteractiveDemo()
        {
            Map map = Find.CurrentMap;
            IntVec3 cell = map.Center;
            if (!cell.Standable(map))
            {
                CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map) && !c.Fogged(map), out cell);
            }

            Pawn human = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                -1,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false,
                canGeneratePawnRelations: false,
                fixedBiologicalAge: 28f,
                fixedChronologicalAge: 28f));
            GenSpawn.Spawn(human, cell, map);
            if (human.health != null) human.health.RemoveAllHediffs();
            if (human.drafter != null) human.drafter.Drafted = true;
            human.Rotation = Rot4.South;

            Pawn cow = null;
            PawnKindDef cowKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Cow");
            if (cowKind != null)
            {
                IntVec3 cowCell = cell + new IntVec3(-2, 0, 0);
                if (!cowCell.Standable(map)) cowCell = cell;
                cow = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    cowKind,
                    Faction.OfPlayer,
                    PawnGenerationContext.NonPlayer,
                    -1,
                    forceGenerateNewPawn: true,
                    allowDead: false,
                    allowDowned: false,
                    canGeneratePawnRelations: false,
                    fixedBiologicalAge: 3f,
                    fixedChronologicalAge: 3f));
                GenSpawn.Spawn(cow, cowCell, map);
                cow.Rotation = Rot4.South;
            }

            Dialog_AsfrV2Demo dialog = new Dialog_AsfrV2Demo(human, cow);
            dialog.ApplyProgressToActivePawn();
            dialog.FocusCameraOnActive();
            Find.WindowStack.Add(dialog);
        }

        private void SetupVisualAndCurveChecks()
        {
            Map map = Find.CurrentMap;
            IntVec3 cell = map.Center;
            visualPawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                -1,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false,
                canGeneratePawnRelations: false,
                fixedBiologicalAge: 28f,
                fixedChronologicalAge: 28f));
            GenSpawn.Spawn(visualPawn, cell, map);
            if (visualPawn.health != null && visualPawn.health.hediffSet != null)
            {
                visualPawn.health.RemoveAllHediffs();
            }

            // Track B: V2 curve verification on healthy adult
            float baseCon = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness);
            float baseSight = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Sight);
            float baseHearing = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Hearing);

            bool applied = AsfrApi.Apply(visualPawn, "MEASFR_Marble", 0.40f, "MEASFR_Source_Other", false);
            Check("Track B: Apply 40% marble solidification succeeds", applied);
            Hediff_AsfrSolidification solid;
            AsfrApi.TryGet(visualPawn, out solid);
            visualPawn.health.capacities.Notify_CapacityLevelsDirty();
            float mov40 = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Moving);
            float man40 = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Manipulation);
            float talk40 = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Talking);
            Check("Track B: 40% capacities match V2 curve (Moving ~0.45, Manip ~0.85, Talk ~1.00)",
                Mathf.Abs(mov40 - 0.45f) < 0.03f && Mathf.Abs(man40 - 0.85f) < 0.03f && Mathf.Abs(talk40 - 1.00f) < 0.03f,
                $"mov={mov40:0.00} man={man40:0.00} talk={talk40:0.00}");
            Check("Track B: Consciousness/Sight/Hearing untouched at 40%",
                Mathf.Abs(visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness) - baseCon) < 0.01f
                && Mathf.Abs(visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Sight) - baseSight) < 0.01f
                && Mathf.Abs(visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Hearing) - baseHearing) < 0.01f);

            // Draft and hold pawn facing South so 40% screenshot is crisp and centered
            if (visualPawn.drafter != null)
            {
                visualPawn.drafter.Drafted = true;
            }
            visualPawn.Rotation = Rot4.South;
            FocusVisualPawn();
        }

        private void FocusVisualPawn()
        {
            if (visualPawn != null && Find.CameraDriver != null)
            {
                Find.CameraDriver.SetRootPosAndSize(visualPawn.DrawPos, 11f);
            }
        }

        private void AdvanceVisualTo80()
        {
            if (visualPawn == null) return;
            Hediff_AsfrSolidification solid;
            if (!AsfrApi.TryGet(visualPawn, out solid)) return;

            // Check 70% standing vs 71% downed
            solid.Severity = 0.70f;
            visualPawn.health.capacities.Notify_CapacityLevelsDirty();
            visualPawn.health.CheckForStateChange(null, solid);
            float mov70 = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Moving);
            bool down70 = visualPawn.Downed;
            Check("Track B: Healthy adult at 70% has Moving ~0.16 and is standing",
                Mathf.Abs(mov70 - 0.16f) < 0.02f && !down70, $"mov70={mov70:0.00} downed={down70}");

            solid.Severity = 0.71f;
            visualPawn.health.capacities.Notify_CapacityLevelsDirty();
            visualPawn.health.CheckForStateChange(null, solid);
            float mov71 = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Moving);
            bool down71 = visualPawn.Downed;
            Check("Track B: Healthy adult at 71% has Moving ~0.15 and is downed",
                mov71 <= 0.155f && down71, $"mov71={mov71:0.00} downed={down71}");

            // Set 80% for visual screenshot
            solid.Severity = 0.80f;
            visualPawn.health.capacities.Notify_CapacityLevelsDirty();
            float mov80 = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Moving);
            float talk80 = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Talking);
            Check("Track B: 80% capacities match V2 curve (Moving ~0.10, Talk ~0.75)",
                Mathf.Abs(mov80 - 0.10f) < 0.02f && Mathf.Abs(talk80 - 0.75f) < 0.03f,
                $"mov80={mov80:0.00} talk80={talk80:0.00}");

            // Reversibility check (temporarily test 20%, then back to 80% for screenshot)
            solid.Severity = 0.20f;
            visualPawn.health.capacities.Notify_CapacityLevelsDirty();
            float mov20 = visualPawn.health.capacities.GetLevel(PawnCapacityDefOf.Moving);
            Check("Track B: Recovery back to 20% restores Moving ~0.75",
                Mathf.Abs(mov20 - 0.75f) < 0.03f, $"mov20={mov20:0.00}");
            solid.Severity = 0.80f;
            visualPawn.health.capacities.Notify_CapacityLevelsDirty();
        }

        private void RunRemainingGameplayChecks()
        {
            Map map = Find.CurrentMap;
            IntVec3 baseCell = map.Center + new IntVec3(4, 0, 0);

            // Track C: Petrifying Grenade Temporary Stiffness
            Pawn grenTarget = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, -1,
                forceGenerateNewPawn: true, allowDead: false, allowDowned: false, canGeneratePawnRelations: false,
                fixedBiologicalAge: 25f, fixedChronologicalAge: 25f));
            GenSpawn.Spawn(grenTarget, baseCell, map);
            grenTarget.health.RemoveAllHediffs();

            HediffDef tempDef = DefDatabase<HediffDef>.GetNamedSilentFail(AsfrTempPetrificationRules.HediffDefName);
            Check("Track C: MEASFR_TemporaryPetrification HediffDef exists", tempDef != null);
            if (tempDef != null)
            {
                Hediff_AsfrTempPetrification temp = HediffMaker.MakeHediff(tempDef, grenTarget) as Hediff_AsfrTempPetrification;
                temp.Severity = 0.001f;
                grenTarget.health.AddHediff(temp);
                temp.Severity = 0f;
                int now = Find.TickManager.TicksGame;
                temp.ApplyGrenadeHit(now);
                Hediff_AsfrSolidification realCheck;
                Check("Track C: Grenade hit 1 -> 40% temp, standing, no real solidification",
                    Mathf.Abs(temp.Severity - 0.40f) < 0.01f && !grenTarget.Downed && !AsfrApi.TryGet(grenTarget, out realCheck),
                    $"sev={temp.Severity:0.00} downed={grenTarget.Downed}");
                temp.ApplyGrenadeHit(now + 10);
                Check("Track C: Grenade hit 2 -> 80% cap, downed, still no real solidification",
                    Mathf.Abs(temp.Severity - 0.80f) < 0.01f && grenTarget.Downed && !AsfrApi.TryGet(grenTarget, out realCheck),
                    $"sev={temp.Severity:0.00} downed={grenTarget.Downed}");
                temp.ApplyGrenadeHit(now + 20);
                Check("Track C: Grenade hit 3 -> capped at 80%, cannot seal into statue",
                    Mathf.Abs(temp.Severity - 0.80f) < 0.01f && !Thing_AsfrLivingStatue.IsPawnMaterialized(grenTarget));

                // Coexistence with real steel solidification (30% real + 80% temp -> max=80%, steel preserved)
                AsfrApi.Apply(grenTarget, "MEASFR_Steel", 0.30f, "MEASFR_Source_Other", false);
                Hediff_AsfrSolidification steelSolid;
                AsfrApi.TryGet(grenTarget, out steelSolid);
                grenTarget.health.capacities.Notify_CapacityLevelsDirty();
                float coexMov = grenTarget.health.capacities.GetLevel(PawnCapacityDefOf.Moving);
                Check("Track C: Coexistence preserves steel material & uses max(0.30,0.80)=0.80 without double deduction",
                    steelSolid != null && steelSolid.MaterialDefName == "MEASFR_Steel" && Mathf.Abs(coexMov - 0.10f) < 0.02f,
                    $"mat={steelSolid?.MaterialDefName} mov={coexMov:0.00}");
            }

            // Track D: Domestic + Tamed + Juvenile + Quest-tagged Animal
            PawnKindDef cowKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Cow");
            if (cowKind != null)
            {
                Pawn calf = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    cowKind, Faction.OfPlayer, PawnGenerationContext.NonPlayer, -1,
                    forceGenerateNewPawn: true, allowDead: false, allowDowned: false, canGeneratePawnRelations: false,
                    fixedBiologicalAge: 0.05f, fixedChronologicalAge: 0.05f));
                GenSpawn.Spawn(calf, baseCell + new IntVec3(2, 0, 0), map);
                QuestUtility.AddQuestTag(calf, "V2QaQuestTag");
                bool calfApplied = AsfrApi.Apply(calf, "MEASFR_Marble", 0.50f, "MEASFR_Source_Other", false);
                int calfYield = AsfrReclamationRules.ComputeAnimalOutputCount(10, calf.BodySize);
                int adultYield = AsfrReclamationRules.ComputeAnimalOutputCount(10, cowKind.RaceProps.baseBodySize);
                Check("Track D: Tamed juvenile quest-tagged Cow eligible & solidifies, juvenile yield < adult yield",
                    calfApplied && calf.BodySize < cowKind.RaceProps.baseBodySize && calfYield < adultYield,
                    $"applied={calfApplied} calfSize={calf.BodySize:0.00} calfYield={calfYield} adultYield={adultYield}");
            }

            // Track E: Reclamation Death Sound Suppression Scope (human + animal + unaffected normal death)
            Pawn reclaimVictim = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, -1,
                forceGenerateNewPawn: true, allowDead: false, allowDowned: false, canGeneratePawnRelations: false,
                fixedBiologicalAge: 30f, fixedChronologicalAge: 30f));
            GenSpawn.Spawn(reclaimVictim, baseCell + new IntVec3(4, 0, 0), map);
            AsfrReclamationAudioScope.ResetDiagnostics();
            DamageInfo humanDinfo = new DamageInfo(DamageDefOf.Crush, 999f);
            using (AsfrReclamationAudioScope.Enter(reclaimVictim))
            {
                reclaimVictim.Kill(new DamageInfo?(humanDinfo), null);
            }
            int humanSuppressed = AsfrReclamationAudioScope.LastSuppressedCount;

            int animalSuppressed = 0;
            bool animalDead = false;
            if (cowKind != null)
            {
                Pawn reclaimCow = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    cowKind, Faction.OfPlayer, PawnGenerationContext.NonPlayer, -1,
                    forceGenerateNewPawn: true, allowDead: false, allowDowned: false, canGeneratePawnRelations: false,
                    fixedBiologicalAge: 3f, fixedChronologicalAge: 3f));
                GenSpawn.Spawn(reclaimCow, baseCell + new IntVec3(5, 0, 0), map);
                AsfrReclamationAudioScope.ResetDiagnostics();
                DamageInfo animalDinfo = new DamageInfo(DamageDefOf.Crush, 999f);
                using (AsfrReclamationAudioScope.Enter(reclaimCow))
                {
                    reclaimCow.Kill(new DamageInfo?(animalDinfo), null);
                }
                animalDead = reclaimCow.Dead;
                animalSuppressed = AsfrReclamationAudioScope.LastSuppressedCount;
            }

            Pawn normalVictim = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, -1,
                forceGenerateNewPawn: true, allowDead: false, allowDowned: false, canGeneratePawnRelations: false,
                fixedBiologicalAge: 30f, fixedChronologicalAge: 30f));
            GenSpawn.Spawn(normalVictim, baseCell + new IntVec3(5, 0, 1), map);
            AsfrReclamationAudioScope.ResetDiagnostics();
            DamageInfo normalDinfo = new DamageInfo(DamageDefOf.Cut, 999f);
            normalVictim.Kill(new DamageInfo?(normalDinfo), null);
            int normalSuppressed = AsfrReclamationAudioScope.LastSuppressedCount;

            Check("Track E: Reclamation audio scope suppresses human & animal death sounds while leaving normal death untouched",
                reclaimVictim.Dead && humanSuppressed >= 1 && animalDead && animalSuppressed >= 1 && normalVictim.Dead && normalSuppressed == 0,
                $"humanSuppressed={humanSuppressed} animalSuppressed={animalSuppressed} normalSuppressed={normalSuppressed}");

            // Track F 8.6: Minor ordinary solidification trial fix (zero adult Core values)
            Pawn minor = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, -1,
                forceGenerateNewPawn: true, allowDead: false, allowDowned: false, canGeneratePawnRelations: false,
                fixedBiologicalAge: 10f, fixedChronologicalAge: 10f));
            GenSpawn.Spawn(minor, baseCell + new IntVec3(6, 0, 0), map);
            bool minorNotAdult = !MindExpansionEligibility.IsEligibleAdult(minor);
            bool minorApplied = AsfrApi.Apply(minor, "MEASFR_Marble", 0.50f, "MEASFR_Source_Other", false);
            Comp_MindExpansion minorComp = minor.GetComp<Comp_MindExpansion>();
            bool zeroAdultValues = minorComp == null
                || (minorComp.Shame == 0f && minorComp.Corruption == 0f && minorComp.Brainwashing == 0f);
            Check("Track F 8.6: Minor ordinary solidification succeeds with ZERO Core adult 3-axis values",
                minorNotAdult && minorApplied && zeroAdultValues,
                $"notAdult={minorNotAdult} applied={minorApplied} zeroAdult={zeroAdultValues}");
        }

        private void CaptureShot(string fileName)
        {
            if (string.IsNullOrEmpty(outDir))
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(outDir);
                string path = Path.Combine(outDir, fileName);
                ScreenCapture.CaptureScreenshot(path);
                LogLine("SCREENSHOT " + path);
            }
            catch (Exception ex)
            {
                LogLine("SCREENSHOT_ERR " + ex.Message);
            }
        }

        private void FinishAndShutdown()
        {
            finished = true;
            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "SUMMARY group={0} passed={1} failed={2} overall={3}",
                group,
                passed,
                failed,
                failed == 0 ? "PASS" : "FAIL");
            LogLine(summary);

            if (!string.IsNullOrEmpty(outDir))
            {
                try
                {
                    Directory.CreateDirectory(outDir);
                    File.WriteAllLines(Path.Combine(outDir, "V2_QA_" + group + ".txt"), lines, Encoding.UTF8);
                }
                catch { }
            }

            Root.Shutdown();
        }
    }
}
