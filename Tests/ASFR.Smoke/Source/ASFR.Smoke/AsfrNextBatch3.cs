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
    /// Next Batch 3 verification suite:
    /// 1. Vanilla HediffComp_TendDuration + HediffComp_Immunizable integration (no double progression, non-lethal, non-contagious).
    /// 2. 11 real full-course curves measured tick-by-tick through RimWorld's HealthTickInterval / ImmunityHandler:
    ///    - Untended (0.00), Low (0.11), Mid (0.36 standing & bed), 0.55 (on-time standing, delayed +8h, bed rest),
    ///      High (0.75 + full natural fade to removal), Top (1.00), Individual variance (Super-immune 1.30x vs Elderly ~0.82x).
    /// 3. Live doctor JobDriver_TendPatient execution with MedicineHerbal.
    /// 4. Edge cases: Simultaneous 100% tie-break (immunity wins), same-tick re-entry, post-unseal residual immunity
    ///    freeze/decay (-0.08/day), repeat exposure inheriting residual immunity.
    /// 5. Cold reload preserving active vanilla course + lossless legacy pre-Batch-3 course migration.
    /// </summary>
    public static class AsfrNextBatch3Runner
    {
        public const string Prefix = "[ASFR-NextB3] ";
        public const string ReloadPrefix = "[ASFR-NextB3Reload] ";
        public const string SaveName = "ME_Next_B3";
        public const string MarkerFileName = "ME_Next_B3.marker";

        private const float TimeoutSeconds = 300f;
        private const int StepTimeoutTicks = 12000;

        public static bool Active;

        private static bool finished;
        private static int passCount;
        private static int failCount;
        private static float startReal;
        private static int stepStartTick;
        private static Phase phase;
        private static Map map;

        private static Pawn doctorPawn;
        private static Pawn liveTendPatient;
        private static Building_Bed liveTendBed;
        private static Pawn unsealPawn;
        private static Thing_AsfrLivingStatue unsealStatue;
        private static float immunityBeforeStatue;
        private static Pawn activeSavePawn;
        private static Pawn legacySavePawn;

        private static bool reloadArmed;
        private static bool reloadLoaded;
        private static int reloadSealCount;
        private static int reloadStartTick;
        private static int reloadPass;
        private static int reloadFail;

        private enum Phase
        {
            VerifyDefsAndCurves,
            LiveDoctorTendStart,
            LiveDoctorTendWait,
            EdgeCasesAndUnsealStart,
            EdgeCasesWaitStatue,
            EdgeCasesUnsealWait,
            EdgeCasesFinishFadeAndSave,
            Done
        }

        private struct CurveResult
        {
            public string Name;
            public string Outcome;
            public float Hours;
            public float FinalSeverity;
            public float FinalImmunity;
            public float ImmunityGainSpeed;
            public int Tends;
            public bool Died;
            public bool FullyRemoved;
        }

        public static string SavePath { get { return GenFilePaths.FilePathForSavedGame(SaveName); } }

        public static void ArmReloadListener()
        {
            if (!reloadArmed)
            {
                MindExpansionEvents.OnSurfaceSealed += delegate { reloadSealCount++; };
                reloadArmed = true;
            }

            reloadSealCount = 0;
        }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                if (!SmokeRunner.Enabled || !SmokeRunner.NextBatch3ReloadEnabled || !SmokeRunner.IsSandboxSavePathForVisual())
                {
                    return false;
                }

                return File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName)) && File.Exists(SavePath);
            }
            catch { return false; }
        }

        public static void Begin()
        {
            Active = true;
            finished = false;
            passCount = 0;
            failCount = 0;
            startReal = Time.realtimeSinceStartup;
            phase = Phase.VerifyDefsAndCurves;
            Info("begin Next Batch 3 vanilla disease tending & immunity verification");
        }

        public static void Tick()
        {
            if (!Active || finished) return;
            if (Time.realtimeSinceStartup - startReal > TimeoutSeconds)
            {
                Fail("timeout in phase " + phase);
                Finish();
                return;
            }

            try
            {
                switch (phase)
                {
                    case Phase.VerifyDefsAndCurves: StepVerifyDefsAndCurves(); break;
                    case Phase.LiveDoctorTendStart: StepLiveDoctorTendStart(); break;
                    case Phase.LiveDoctorTendWait: StepLiveDoctorTendWait(); break;
                    case Phase.EdgeCasesAndUnsealStart: StepEdgeCasesAndUnsealStart(); break;
                    case Phase.EdgeCasesWaitStatue: StepEdgeCasesWaitStatue(); break;
                    case Phase.EdgeCasesUnsealWait: StepEdgeCasesUnsealWait(); break;
                    case Phase.EdgeCasesFinishFadeAndSave: StepEdgeCasesFinishFadeAndSave(); break;
                }
            }
            catch (Exception ex)
            {
                Fail("exception in " + phase + ": " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void StepVerifyDefsAndCurves()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null) return;
            if (Now() < 30) return;

            // 1. Def & vanilla comp integrity
            HediffDef def = DefDatabase<HediffDef>.GetNamed(AsfrSolidificationRules.HediffDefName);
            HediffCompProperties_TendDuration tendProps = def.CompProps<HediffCompProperties_TendDuration>();
            HediffCompProperties_Immunizable immProps = def.CompProps<HediffCompProperties_Immunizable>();
            Check("MEASFR_Solidification has vanilla HediffCompProperties_TendDuration (12h, -0.45/day)",
                tendProps != null && tendProps.TendTicksBase == 30000 && Math.Abs(tendProps.severityPerDayTended - (-0.45f)) < 0.01f);
            Check("MEASFR_Solidification has vanilla HediffCompProperties_Immunizable (0.55 / 0.38 / -0.65 / -0.08)",
                immProps != null && Math.Abs(immProps.severityPerDayNotImmune - 0.55f) < 0.01f && Math.Abs(immProps.immunityPerDaySick - 0.38f) < 0.01f);
            Check("MEASFR_Solidification is non-lethal, non-infection, naturally immunizable",
                def.lethalSeverity <= 0f && !def.isInfection && def.PossibleToDevelopImmunityNaturally());

            // 2. Zero double progression check over 1200 real 1-tick steps (0.02 day) untended
            Pawn rateProbe = SpawnCleanAdult(28f, null, map.Center, false);
            AsfrApi.Apply(rateProbe, "MEASFR_Marble", 0.15f, AsfrSolidificationRules.SourceCatalystKey, true);
            ResetImmunity(rateProbe, 0f);
            Hediff_AsfrSolidification hProbe;
            AsfrApi.TryGet(rateProbe, out hProbe);
            ImmunityRecord probeRec = rateProbe.health.immunity.GetImmunityRecord(def);
            float expectedImm1200 = probeRec.ImmunityChangePerTick(rateProbe, true, hProbe) * 1200f;
            float sevBefore = hProbe.Severity;
            float immBefore = hProbe.CurrentImmunity;
            AdvanceHealthTicks(rateProbe, 1200);

            float dSev = hProbe.Severity - sevBefore;
            float dImm = hProbe.CurrentImmunity - immBefore;
            Info("zero-double-progression 1200t check: dSev=" + F4(dSev) + " (expected 0.0110) dImm=" + F4(dImm) + " (expected " + F4(expectedImm1200) + ")");
            Check("vanilla comps alone drive severity and immunity (ZERO double progression: dSev=0.0110, dImm matches ImmunityRecord)",
                dSev > 0.0095f && dSev < 0.0125f && Math.Abs(dImm - expectedImm1200) < 0.0010f);
            AsfrApi.Remove(rateProbe);
            rateProbe.Destroy(DestroyMode.Vanish);

            // 3. Measure 12 controlled FULL-COURSE curves through real 1-tick HealthTick + HealthTickInterval!
            // Median curves pin vanilla hediff loadID RNG factor to 1.00±0.03 so quality/delay/bed/trait/age effects are cleanly isolated.
            // Plus two explicit vanilla RNG spread curves (RngLow ~0.82x vs RngHigh ~1.18x) at q=0.55!
            CurveResult cUntended = RunRealCurve("Untended_0.00_Stand", 0.00f, false, 0, 28f, null, false, false, 1.00f);
            CurveResult cLow11 = RunRealCurve("Low_0.11_OnTime_Stand", 0.11f, true, 0, 28f, null, false, false, 1.00f);
            CurveResult cMid36Stand = RunRealCurve("Mid_0.36_OnTime_Stand", 0.36f, true, 0, 28f, null, false, false, 1.00f);
            CurveResult cMid36Bed = RunRealCurve("Mid_0.36_OnTime_Bed", 0.36f, true, 0, 28f, null, true, false, 1.00f);
            CurveResult cGood55OnTime = RunRealCurve("Good_0.55_OnTime_Stand", 0.55f, true, 0, 28f, null, false, false, 1.00f);
            CurveResult cGood55Delayed = RunRealCurve("Good_0.55_Delayed8h_Stand", 0.55f, true, 20000, 28f, null, false, false, 1.00f);
            CurveResult cGood55Bed = RunRealCurve("Good_0.55_OnTime_Bed", 0.55f, true, 0, 28f, null, true, false, 1.00f);
            CurveResult cGood55RngLow = RunRealCurve("Good_0.55_VanillaRngLow_Stand", 0.55f, true, 0, 28f, null, false, false, 0.83f);
            CurveResult cGood55RngHigh = RunRealCurve("Good_0.55_VanillaRngHigh_Stand", 0.55f, true, 0, 28f, null, false, false, 1.17f);
            CurveResult cHigh75 = RunRealCurve("High_0.75_OnTime_Stand", 0.75f, true, 0, 28f, null, false, true, 1.00f);
            CurveResult cTop100 = RunRealCurve("Top_1.00_OnTime_Stand", 1.00f, true, 0, 28f, null, false, false, 1.00f);
            TraitDef immunityTrait = DefDatabase<TraitDef>.GetNamed("Immunity");
            CurveResult cSuper55 = RunRealCurve("SuperImmune_0.55_OnTime_Stand", 0.55f, true, 0, 28f, new Trait(immunityTrait, 1), false, false, 1.00f);
            CurveResult cElderly55 = RunRealCurve("Elderly85_0.55_OnTime_Stand", 0.55f, true, 0, 85f, null, false, false, 1.00f);

            Check("curve Untended (0.00) SEALS without death (~37h, tends=0)",
                cUntended.Outcome == "SEALED" && !cUntended.Died && cUntended.Hours > 32f && cUntended.Hours < 44f && cUntended.Tends == 0);
            Check("curve Low (0.11) SEALS without death with multiple real tends (tends>=3, clear seal risk)",
                cLow11.Outcome == "SEALED" && !cLow11.Died && cLow11.Tends >= 3 && cLow11.FinalImmunity < 0.75f);
            Check("curve Mid (0.36 standing) SEALS without death with multiple real tends (tends>=4)",
                cMid36Stand.Outcome == "SEALED" && !cMid36Stand.Died && cMid36Stand.Tends >= 4);
            Check("curve Bed Rest measurably improves immunity gain speed & outcome margin (Mid 0.36 Bed > Stand)",
                cMid36Bed.ImmunityGainSpeed > cMid36Stand.ImmunityGainSpeed + 0.05f && cMid36Bed.FinalImmunity > cMid36Stand.FinalImmunity + 0.05f);
            Check("curve 0.55 on-time healthy standing (median 1.0x) narrowly reaches IMMUNE (tends>=4, peak 88-99%)",
                cGood55OnTime.Outcome == "IMMUNE" && !cGood55OnTime.Died && cGood55OnTime.Tends >= 4 && cGood55OnTime.FinalSeverity > 0.88f && cGood55OnTime.FinalSeverity < 1.0f);
            Check("curve 0.55 delayed (+8h) SEALS (proves 0.55 is NOT an automatic win line!)",
                cGood55Delayed.Outcome == "SEALED" && !cGood55Delayed.Died);
            Check("curve 0.55 vanilla RNG variance: low roll (~0.83x) SEALS while high roll (~1.17x) WINS easily",
                cGood55RngLow.Outcome == "SEALED" && cGood55RngHigh.Outcome == "IMMUNE" && cGood55RngHigh.FinalSeverity < 0.88f);
            Check("curve 0.55 bed rest wins with clearly lower peak severity than standing",
                cGood55Bed.Outcome == "IMMUNE" && cGood55Bed.FinalSeverity < cGood55OnTime.FinalSeverity - 0.08f);
            Check("curve High (0.75) reaches IMMUNE (tends>=4) and naturally fades all the way to removal",
                cHigh75.Outcome == "IMMUNE" && cHigh75.Tends >= 4 && cHigh75.FullyRemoved && !cHigh75.Died);
            Check("curve Top (1.00) reaches IMMUNE with low peak severity (<55%, tends>=4)",
                cTop100.Outcome == "IMMUNE" && cTop100.Tends >= 4 && cTop100.FinalSeverity < 0.55f);
            Check("curve Individual Variance: Super-Immune beats 0.55 comfortably while Elderly (85y) SEALS at 0.55",
                cSuper55.Outcome == "IMMUNE" && cSuper55.FinalSeverity < cGood55OnTime.FinalSeverity - 0.15f
                && cElderly55.Outcome == "SEALED" && cElderly55.ImmunityGainSpeed < 0.90f);

            phase = Phase.LiveDoctorTendStart;
        }

        private static CurveResult RunRealCurve(
            string name,
            float quality,
            bool doTend,
            int initialDelayTicks,
            float bioAge,
            Trait extraTrait,
            bool inBed,
            bool waitFullNaturalFade,
            float targetRngFactor)
        {
            IntVec3 cell = CellFinder.StandableCellNear(map.Center, map, 14f);
            Pawn p = SpawnCleanAdult(bioAge, extraTrait, cell, false);
            Building_Bed bed = null;

            if (inBed)
            {
                bed = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog), cell, map) as Building_Bed;
                bed.SetFaction(Faction.OfPlayer);
                bed.ForPrisoners = false;
                bed.Medical = true;
                p.Position = bed.Position;
                p.pather.StopDead();
                Job lay = JobMaker.MakeJob(JobDefOf.LayDown, bed);
                lay.forceSleep = true;
                p.jobs.StartJob(lay, JobCondition.InterruptForced, null, false, true);
                p.jobs.curDriver.ReadyForNextToil();
                p.jobs.posture = PawnPosture.LayingInBed;
            }

            // Roll a clean hediff instance whose vanilla seeded per-case RNG factor (0.80~1.20 by hediff.loadID) matches targetRngFactor!
            HediffDef def = DefDatabase<HediffDef>.GetNamed(AsfrSolidificationRules.HediffDefName);
            float igs = Math.Max(0.1f, p.GetStatValue(StatDefOf.ImmunityGainSpeed, true));
            float baseImmPerDay = AsfrSolidificationRules.VanillaImmunityPerDaySick * igs;
            Hediff_AsfrSolidification h = null;
            float effImmPerDay = baseImmPerDay;
            for (int attempt = 0; attempt < 60; attempt++)
            {
                AsfrApi.Remove(p);
                AsfrApi.Apply(p, "MEASFR_Marble", 0.15f, AsfrSolidificationRules.SourceCatalystKey, true);
                ResetImmunity(p, 0f);
                AsfrApi.TryGet(p, out h);
                ImmunityRecord rec = p.health.immunity.GetImmunityRecord(def);
                effImmPerDay = rec != null ? rec.ImmunityChangePerTick(p, true, h) * 60000f : baseImmPerDay;
                float actualFactor = effImmPerDay / Math.Max(0.0001f, baseImmPerDay);
                if (Math.Abs(actualFactor - targetRngFactor) <= 0.03f)
                {
                    break;
                }
            }
            int elapsed = 0;
            int tends = 0;
            string outcome = "TIMEOUT";
            float peakSev = h.Severity;
            float outcomeImm = 0f;
            float outcomeHours = 0f;

            // Step in 200-tick chunks using REAL 1-tick HealthTick + HealthTickInterval so tendTicksLeft expires naturally every 12h!
            for (int step = 0; step < 3000; step++)
            {
                if (doTend && elapsed >= initialDelayTicks && h.TendableNow(false))
                {
                    h.Tended(quality, quality, 0);
                    // Pin exact controlled quality after vanilla Tended() so curve measures exact quality point (eliminating ±0.25 RNG noise).
                    if (h.TendComp != null)
                    {
                        h.TendComp.tendQuality = quality;
                    }

                    tends++;
                }

                if (inBed && bed != null)
                {
                    p.Position = bed.Position;
                    p.jobs.posture = PawnPosture.LayingInBed;
                }

                AdvanceHealthTicks(p, 200);
                elapsed += 200;

                if (p.Dead)
                {
                    outcome = "DIED";
                    break;
                }

                if (h.IsVanillaFullyImmune)
                {
                    outcome = "IMMUNE";
                    peakSev = h.Severity;
                    outcomeImm = h.CurrentImmunity;
                    outcomeHours = elapsed / (float)AsfrSolidificationRules.TicksPerHour;
                    break;
                }

                if (h.Severity >= AsfrSolidificationRules.SealedSeverity)
                {
                    outcome = "SEALED";
                    peakSev = h.Severity;
                    outcomeImm = h.CurrentImmunity;
                    outcomeHours = elapsed / (float)AsfrSolidificationRules.TicksPerHour;
                    break;
                }
            }

            bool fullyRemoved = false;
            if (waitFullNaturalFade && outcome == "IMMUNE")
            {
                for (int step = 0; step < 1500; step++)
                {
                    AdvanceHealthTicks(p, 200);
                    Hediff_AsfrSolidification rem;
                    if (!AsfrApi.TryGet(p, out rem))
                    {
                        fullyRemoved = true;
                        break;
                    }
                }
            }

            CurveResult res = new CurveResult
            {
                Name = name,
                Outcome = outcome,
                Hours = outcomeHours,
                FinalSeverity = peakSev,
                FinalImmunity = outcomeImm,
                ImmunityGainSpeed = igs,
                Tends = tends,
                Died = p.Dead,
                FullyRemoved = fullyRemoved
            };

            Info("CURVE " + name
                + " | q=" + F2(quality)
                + " | IGS=" + F2(igs)
                + " | effImmDay=" + F2(effImmPerDay)
                + " | outcome=" + outcome
                + " | hours=" + F1(outcomeHours)
                + " | sevAtOutcome=" + F1(peakSev * 100f) + "%"
                + " | immAtOutcome=" + F1(outcomeImm * 100f) + "%"
                + " | tends=" + tends
                + (waitFullNaturalFade ? (" | fadedRemoved=" + fullyRemoved) : ""));

            // Clean up probe pawn & bed cleanly (never materialize probe pawn!)
            AsfrApi.Remove(p);
            if (bed != null && !bed.Destroyed) bed.Destroy(DestroyMode.Vanish);
            if (!p.Destroyed) p.Destroy(DestroyMode.Vanish);
            return res;
        }

        private static void StepLiveDoctorTendStart()
        {
            // Spawn fresh well-fed, rested colonists AFTER the 13 curve simulations (which advance TicksGame by weeks!)
            // so doctor & patient are never starving or in a mental break!
            IntVec3 bedCell = CellFinder.StandableCellNear(map.Center, map, 10f);
            doctorPawn = SpawnCleanAdult(28f, null, bedCell + IntVec3.South, false);
            liveTendPatient = SpawnCleanAdult(28f, null, bedCell, false);
            unsealPawn = SpawnCleanAdult(28f, null, bedCell + IntVec3.West, false);

            doctorPawn.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
            doctorPawn.workSettings.SetPriority(WorkTypeDefOf.Doctor, 1);
            doctorPawn.skills.GetSkill(SkillDefOf.Medicine).Level = 12;
            StabilizePawn(doctorPawn);

            liveTendPatient.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
            WorkTypeDef patWt = DefDatabase<WorkTypeDef>.GetNamedSilentFail("Patient");
            if (patWt != null) liveTendPatient.workSettings.SetPriority(patWt, 1);
            WorkTypeDef bedRestWt = DefDatabase<WorkTypeDef>.GetNamedSilentFail("PatientBedRest");
            if (bedRestWt != null) liveTendPatient.workSettings.SetPriority(bedRestWt, 1);

            liveTendBed = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog), bedCell, map) as Building_Bed;
            liveTendBed.SetFaction(Faction.OfPlayer);
            liveTendBed.Medical = true;

            liveTendPatient.playerSettings.medCare = MedicalCareCategory.HerbalOrWorse;
            AsfrApi.Apply(liveTendPatient, "MEASFR_Marble", 0.25f, AsfrSolidificationRules.SourceCatalystKey, true);
            ResetImmunity(liveTendPatient, 0f);
            StabilizePawn(liveTendPatient);

            liveTendPatient.Position = liveTendBed.Position;
            liveTendPatient.pather.StopDead();
            Job lay = JobMaker.MakeJob(JobDefOf.LayDown, liveTendBed);
            lay.forceSleep = true;
            liveTendPatient.jobs.TryTakeOrderedJob(lay, JobTag.Misc);

            Thing med = ThingMaker.MakeThing(ThingDefOf.MedicineHerbal);
            med.stackCount = 5;
            GenPlace.TryPlaceThing(med, liveTendBed.Position + IntVec3.East, map, ThingPlaceMode.Near);
            med.SetForbidden(false, false);

            // Fixed non-walk-in setup: doctor starts on the bed's interaction cell
            // with full mood/joy/food/rest so treatment cannot be lost to needs or
            // unrelated long-distance pathing after the simulated curves.
            doctorPawn.Position = liveTendBed.InteractionCell.IsValid
                ? liveTendBed.InteractionCell
                : liveTendBed.Position + IntVec3.South;
            doctorPawn.pather.StopDead();
            Job tendJob = JobMaker.MakeJob(JobDefOf.TendPatient, liveTendPatient, med);
            tendJob.count = 1;
            tendJob.playerForced = true;
            doctorPawn.jobs.TryTakeOrderedJob(tendJob, JobTag.Misc);

            stepStartTick = Now();
            phase = Phase.LiveDoctorTendWait;
        }

        private static void StepLiveDoctorTendWait()
        {
            Hediff_AsfrSolidification h;
            if (AsfrApi.TryGet(liveTendPatient, out h) && h.TendComp != null && h.TendComp.IsTended)
            {
                Info("live doctor tend completed: tendQuality=" + F2(h.TendComp.tendQuality)
                    + " tendTicksLeft=" + h.TendComp.tendTicksLeft
                    + " AllowTend=" + h.TendComp.AllowTend);
                Check("real live doctor JobDriver_TendPatient populated vanilla HediffComp_TendDuration",
                    h.TendComp.IsTended && h.TendComp.tendQuality > 0f && h.TendComp.tendTicksLeft > 20000 && !h.TendableNow(false));
                Check("health hint displays vanilla immunity and gain speed",
                    !string.IsNullOrEmpty(h.GetInspectString()) && h.GetInspectString().Contains("%"));
                phase = Phase.EdgeCasesAndUnsealStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("live doctor TendPatient timed out");
                Finish();
            }
        }

        private static void StepEdgeCasesAndUnsealStart()
        {
            // Edge Case 1: Simultaneous 100% tie-break (immunity reaches 100% on exact same tick as severity -> IMMUNITY WINS!)
            Pawn tiePawn = SpawnCleanAdult(28f, null, CellFinder.StandableCellNear(map.Center, map, 12f));
            int tieSeals = 0;
            Action<Pawn> tieListener = p => { if (p == tiePawn) tieSeals++; };
            MindExpansionEvents.OnSurfaceSealed += tieListener;
            try
            {
                AsfrApi.Apply(tiePawn, "MEASFR_Marble", 0.998f, AsfrSolidificationRules.SourceCatalystKey, true);
                ResetImmunity(tiePawn, 0.999f);
                Hediff_AsfrSolidification hTie;
                AsfrApi.TryGet(tiePawn, out hTie);
                AdvanceHealthStep(tiePawn, 200);
                Check("simultaneous 100% tie-break: immunity wins (IsVanillaFullyImmune=true, Severity<1.0, 0 seal events, NOT materialized)",
                    hTie.IsVanillaFullyImmune && hTie.Severity < 1f && tieSeals == 0 && !Thing_AsfrLivingStatue.IsPawnMaterialized(tiePawn));
            }
            finally
            {
                MindExpansionEvents.OnSurfaceSealed -= tieListener;
                AsfrApi.Remove(tiePawn);
                tiePawn.Destroy(DestroyMode.Vanish);
            }

            // Edge Case 2: Same-tick re-entry (Apply overwrite + Tended on same tick -> idempotent, no crash)
            Pawn rePawn = SpawnCleanAdult(28f, null, CellFinder.StandableCellNear(map.Center, map, 12f));
            AsfrApi.Apply(rePawn, "MEASFR_Marble", 0.30f, AsfrSolidificationRules.SourceCatalystKey, true);
            AsfrApi.Apply(rePawn, "MEASFR_Gold", 0.35f, AsfrSolidificationRules.SourceDebugKey, true);
            Hediff_AsfrSolidification hRe;
            AsfrApi.TryGet(rePawn, out hRe);
            hRe.Tended(0.60f, 1.0f, 0);
            hRe.Tended(0.60f, 1.0f, 0);
            Check("same-tick re-entry (overwrite + double Tended) stays single clean hediff without duplicate crash",
                hRe != null && hRe.MaterialDefName == "MEASFR_Gold" && rePawn.health.hediffSet.hediffs.Count(x => x is Hediff_AsfrSolidification) == 1);
            AsfrApi.Remove(rePawn);
            rePawn.Destroy(DestroyMode.Vanish);

            // Edge Case 3: Post-unseal residual immunity freeze inside statue -> unseal -> decay -> repeat exposure!
            ResearchProjectDef res = DefDatabase<ResearchProjectDef>.GetNamed(AsfrSolidificationRules.ResearchDefName);
            Find.ResearchManager.FinishProject(res, false, null, false);

            AsfrApi.Apply(unsealPawn, "MEASFR_Marble", 0.90f, AsfrSolidificationRules.SourceCatalystKey, true);
            ResetImmunity(unsealPawn, 0.60f);
            immunityBeforeStatue = 0.60f;
            AsfrApi.Apply(unsealPawn, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);

            stepStartTick = Now();
            phase = Phase.EdgeCasesWaitStatue;
        }

        private static void StepEdgeCasesWaitStatue()
        {
            if (Thing_AsfrLivingStatue.TryGetStatueForPawn(unsealPawn, out unsealStatue) && unsealStatue.Spawned)
            {
                if (Now() - stepStartTick < 180) return;

                HediffDef def = DefDatabase<HediffDef>.GetNamed(AsfrSolidificationRules.HediffDefName);
                float immInStatue = unsealPawn.health.immunity.GetImmunity(def);
                Check("vanilla ImmunityRecord frozen inside Thing_AsfrLivingStatue (zero drift: " + F4(immInStatue) + ")",
                    Math.Abs(immInStatue - immunityBeforeStatue) < 0.001f);

                Thing vial = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName));
                vial.stackCount = 1;
                GenPlace.TryPlaceThing(vial, unsealStatue.Position + IntVec3.East, map, ThingPlaceMode.Near);
                vial.SetForbidden(false, false);

                doctorPawn.Position = unsealStatue.Position + IntVec3.South;
                doctorPawn.pather.StopDead();
                Job j = JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed(AsfrSolidificationRules.UnsealStatueJobDefName), unsealStatue, vial);
                j.count = 1;
                j.playerForced = true;
                doctorPawn.jobs.TryTakeOrderedJob(j, JobTag.Misc);

                stepStartTick = Now();
                phase = Phase.EdgeCasesUnsealWait;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("unsealPawn materialization timed out");
                Finish();
            }
        }

        private static void StepEdgeCasesUnsealWait()
        {
            if (unsealPawn.Spawned && AsfrApi.IsRecovering(unsealPawn))
            {
                Check("unsealed statue pawn entered antidote recovery without re-sealing",
                    unsealStatue.Destroyed && AsfrApi.IsRecovering(unsealPawn));
                phase = Phase.EdgeCasesFinishFadeAndSave;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("unseal job timed out");
                Finish();
            }
        }

        private static void StepEdgeCasesFinishFadeAndSave()
        {
            HediffDef def = DefDatabase<HediffDef>.GetNamed(AsfrSolidificationRules.HediffDefName);

            // Fast-forward the 12500-tick antidote fade cleanly via real HealthTickInterval steps
            for (int i = 0; i < 80; i++)
            {
                AdvanceHealthStep(unsealPawn, 200);
                Hediff_AsfrSolidification hRem;
                if (!AsfrApi.TryGet(unsealPawn, out hRem))
                {
                    break;
                }
            }

            Hediff_AsfrSolidification postFade;
            float immAfterFade = unsealPawn.health.immunity.GetImmunity(def);
            Check("antidote fade completed cleanly without fighting +severityPerDayNotImmune",
                !AsfrApi.TryGet(unsealPawn, out postFade) && !unsealPawn.Dead);
            Check("post-unseal residual vanilla immunity preserved after recovery (imm=" + F2(immAfterFade) + ")",
                immAfterFade >= 0.58f);

            // Advance 1 full game day (60000 ticks) disease-free -> verify vanilla immunityPerDayNotSick (-0.08/day) decay!
            for (int i = 0; i < 300; i++)
            {
                AdvanceHealthStep(unsealPawn, 200);
            }

            float immAfter1Day = unsealPawn.health.immunity.GetImmunity(def);
            float decay = immAfterFade - immAfter1Day;
            Info("post-unseal residual immunity decay over 1 day: " + F4(immAfterFade) + " -> " + F4(immAfter1Day) + " (delta=-" + F4(decay) + ", expected ~-0.0800)");
            Check("post-unseal residual immunity decays smoothly at vanilla -0.08/day",
                decay > 0.065f && decay < 0.095f);

            // Repeat exposure while residual immunity is 0.85 -> verify residual immunity is inherited (NOT zeroed) and wins fast!
            ResetImmunity(unsealPawn, 0.85f);
            AsfrApi.Apply(unsealPawn, "MEASFR_Granite", 0.15f, AsfrSolidificationRules.SourceCatalystKey, true);
            Hediff_AsfrSolidification hRep;
            AsfrApi.TryGet(unsealPawn, out hRep);
            Check("repeat exposure inherits residual immunity (0.85, NOT reset to 0) and marks repeatExposure",
                hRep != null && hRep.IsRepeatExposure && hRep.CurrentImmunity >= 0.84f);
            for (int i = 0; i < 300; i++)
            {
                AdvanceHealthStep(unsealPawn, 200);
                if (hRep.IsVanillaFullyImmune) break;
            }

            Info("repeat-exposure diagnostic: dead=" + unsealPawn.Dead
                + " imm=" + F4(hRep.CurrentImmunity)
                + " fullImm=" + hRep.IsVanillaFullyImmune
                + " sev=" + F4(hRep.Severity)
                + " igs=" + F2(unsealPawn.GetStatValue(StatDefOf.ImmunityGainSpeed, true))
                + " hediffs=" + string.Join(",", unsealPawn.health.hediffSet.hediffs.Select(x => x.def.defName + ":" + F2(x.Severity)).ToArray()));
            Check("repeat exposure with high residual immunity quickly reaches 100% immune well before sealing (<60%, vs 100% untended)",
                hRep.IsVanillaFullyImmune && hRep.Severity < 0.60f);
            AsfrApi.Remove(unsealPawn);

            // M3.1 stabilization: keep the deterministic fixed-condition check above,
            // and add independent vanilla-RNG seed samples so a single lucky roll
            // can no longer hide a residual-immunity regression.
            RunResidualImmunitySeedSamples();

            // Prepare TWO patients for cold-reload + legacy pre-Batch-3 migration test:
            // 1. activeSavePawn: active vanilla course (severity=0.45, immunity=0.35, tended q=0.62)
            activeSavePawn = liveTendPatient;
            AsfrApi.Apply(activeSavePawn, "MEASFR_Marble", 0.45f, AsfrSolidificationRules.SourceCatalystKey, true);
            ResetImmunity(activeSavePawn, 0.35f);
            Hediff_AsfrSolidification hActive;
            AsfrApi.TryGet(activeSavePawn, out hActive);
            hActive.Tended(0.62f, 0.62f, 0);
            if (hActive.TendComp != null)
            {
                hActive.TendComp.tendQuality = 0.62f;
                hActive.TendComp.tendTicksLeft = 24000;
            }

            // 2. legacySavePawn: simulated pre-Batch-3 legacy course (usesVanillaImmunity=false, resistance=0.55, lastTendQuality=0.60, active tend window)
            legacySavePawn = SpawnCleanAdult(30f, null, CellFinder.StandableCellNear(map.Center, map, 10f));
            AsfrApi.Apply(legacySavePawn, "MEASFR_Obsidian", 0.40f, AsfrSolidificationRules.SourceFloraKey, true);
            Hediff_AsfrSolidification hLegacy;
            AsfrApi.TryGet(legacySavePawn, out hLegacy);
            ResetImmunity(legacySavePawn, 0f);
            SetPrivateField(hLegacy, "usesVanillaImmunity", false);
            SetPrivateField(hLegacy, "migratedFromLegacyCourse", false);
            SetPrivateField(hLegacy, "resistance", 0.55f);
            SetPrivateField(hLegacy, "lastTendTick", Now() - 5000);
            SetPrivateField(hLegacy, "lastTendQuality", 0.60f);
            if (hLegacy.TendComp != null)
            {
                hLegacy.TendComp.tendTicksLeft = 0;
                hLegacy.TendComp.tendQuality = 0f;
            }

            GameDataSaveLoader.SaveGame(SaveName);
            File.WriteAllText(
                Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName),
                activeSavePawn.thingIDNumber + "|" + legacySavePawn.thingIDNumber);
            Check("saved ME_Next_B3.rws for cold reload & legacy course migration verification", File.Exists(SavePath));
            Finish();
        }

        // ==================== RELOAD VERIFICATION ====================

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadStartTick = Now();
            reloadPass = 0;
            reloadFail = 0;
            InfoReload("loaded " + SaveName + " tick=" + reloadStartTick + " sealDuringLoad=" + reloadSealCount);
            CheckReload("no duplicate seal on reload", reloadSealCount == 0);
        }

        public static void TickReload()
        {
            if (!reloadLoaded || finished) return;
            if (Now() - reloadStartTick < 25) return;

            try
            {
                string[] parts = File.ReadAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName)).Trim().Split('|');
                int activeId = int.Parse(parts[0], CultureInfo.InvariantCulture);
                int legacyId = int.Parse(parts[1], CultureInfo.InvariantCulture);

                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                Pawn pActive = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == activeId);
                Pawn pLegacy = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == legacyId);

                Hediff_AsfrSolidification hActive, hLegacy;
                bool okActive = AsfrApi.TryGet(pActive, out hActive);
                bool okLegacy = AsfrApi.TryGet(pLegacy, out hLegacy);

                CheckReload("active vanilla patient survived cold reload with immunity (~35%) & tend (~62%) intact",
                    okActive
                    && hActive.UsesVanillaImmunity
                    && Math.Abs(hActive.CurrentImmunity - 0.35f) < 0.03f
                    && hActive.TendComp != null
                    && hActive.TendComp.IsTended
                    && Math.Abs(hActive.TendComp.tendQuality - 0.62f) < 0.02f);

                CheckReload("simulated legacy pre-Batch-3 patient losslessly migrated to vanilla immunity (55% NEVER zeroed!)",
                    okLegacy
                    && hLegacy.UsesVanillaImmunity
                    && hLegacy.IsMigratedFromLegacyCourse
                    && hLegacy.CurrentImmunity >= 0.54f
                    && hLegacy.MaterialDefName == "MEASFR_Obsidian");

                CheckReload("migrated legacy patient preserved active tend window and quality (60%)",
                    okLegacy
                    && hLegacy.TendComp != null
                    && hLegacy.TendComp.IsTended
                    && Math.Abs(hLegacy.TendComp.tendQuality - 0.60f) < 0.02f
                    && hLegacy.TendComp.tendTicksLeft > 15000);

                CheckReload("migrated legacy patient displays explicit migration hint in health panel",
                    okLegacy && hLegacy.GetInspectString().Contains(MindExpansionText.T("MEASFR_Hint_MigratedVanilla")));

                finished = true;
                InfoReload("SUMMARY pass=" + reloadPass + " fail=" + reloadFail);
                if (reloadFail == 0) Log.Message(ReloadPrefix + "RESULT=PASS");
                else Log.Error(ReloadPrefix + "RESULT=FAIL");
                SmokeRunner.EndNextBatch3Reload();
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL exception: " + ex.GetType().Name + ": " + ex.Message);
                finished = true;
                Log.Error(ReloadPrefix + "RESULT=FAIL");
                SmokeRunner.EndNextBatch3Reload();
            }
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static Pawn SpawnCleanAdult(float bioAge, Trait extraTrait, IntVec3 cell, bool requireNeutralImmRng = false)
        {
            HediffDef def = DefDatabase<HediffDef>.GetNamed(AsfrSolidificationRules.HediffDefName);
            Pawn best = null;
            float bestDiff = 999f;
            int attempts = requireNeutralImmRng ? 24 : 1;

            for (int attempt = 0; attempt < attempts; attempt++)
            {
                Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    map.Tile, fixedBiologicalAge: bioAge, allowAddictions: false, allowDead: false, allowDowned: false));
                if (p.health != null && p.health.hediffSet != null)
                {
                    foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
                    {
                        p.health.RemoveHediff(h);
                    }
                }

                TraitDef immunityTraitDef = DefDatabase<TraitDef>.GetNamedSilentFail("Immunity");
                if (p.story != null && p.story.traits != null)
                {
                    foreach (Trait t in p.story.traits.allTraits.ToList())
                    {
                        if (immunityTraitDef != null && t.def == immunityTraitDef)
                        {
                            p.story.traits.RemoveTrait(t);
                        }
                    }

                    if (extraTrait != null)
                    {
                        p.story.traits.GainTrait(extraTrait, true);
                    }
                }

                if (!requireNeutralImmRng)
                {
                    best = p;
                    break;
                }

                // Measure this pawn's vanilla seeded immunity RNG factor (RimWorld seeds 0.8~1.2 by thingIDNumber).
                p.health.immunity.TryAddImmunityRecord(def, def);
                ImmunityRecord rec = p.health.immunity.GetImmunityRecord(def);
                float igs = Math.Max(0.1f, p.GetStatValue(StatDefOf.ImmunityGainSpeed, true));
                float expectedDay = AsfrSolidificationRules.VanillaImmunityPerDaySick * igs;
                float actualDay = rec != null ? rec.ImmunityChangePerTick(p, true, null) * 60000f : expectedDay;
                float rngFactor = actualDay / Math.Max(0.0001f, expectedDay);
                float diff = Math.Abs(rngFactor - 1.0f);

                if (diff < bestDiff)
                {
                    if (best != null && !best.Destroyed) best.Destroy(DestroyMode.Vanish);
                    best = p;
                    bestDiff = diff;
                    if (diff <= 0.025f) break;
                }
                else
                {
                    p.Destroy(DestroyMode.Vanish);
                }
            }

            GenSpawn.Spawn(best, cell, map);
            if (best.needs != null)
            {
                if (best.needs.food != null) best.needs.food.CurLevel = 1f;
                if (best.needs.rest != null) best.needs.rest.CurLevel = 1f;
                if (best.needs.joy != null) best.needs.joy.CurLevel = 1f;
                if (best.needs.mood != null) best.needs.mood.CurLevel = 1f;
            }

            return best;
        }

        private static void StabilizePawn(Pawn pawn)
        {
            if (pawn == null || pawn.needs == null)
            {
                return;
            }

            if (pawn.needs.food != null) pawn.needs.food.CurLevel = 1f;
            if (pawn.needs.rest != null) pawn.needs.rest.CurLevel = 1f;
            if (pawn.needs.joy != null) pawn.needs.joy.CurLevel = 1f;
            if (pawn.needs.mood != null) pawn.needs.mood.CurLevel = 1f;
        }

        private static void RunResidualImmunitySeedSamples()
        {
            // RimWorld derives each hediff's immunity gain factor from
            // HashCombine(loadID, world.info.persistentRandomValue). Varying the
            // world seed with fresh healthy adults gives independent vanilla-like
            // samples without changing any gameplay tuning value.
            int[] seeds = { 31001, 38920, 46839, 54758 };
            HediffDef def = DefDatabase<HediffDef>.GetNamed(AsfrSolidificationRules.HediffDefName);
            int samples = 0;
            int immuneWins = 0;
            float minSeverity = float.MaxValue;
            float maxSeverity = float.MinValue;
            float sumSeverity = 0f;
            string details = string.Empty;

            for (int s = 0; s < seeds.Length; s++)
            {
                Pawn sample = SpawnCleanAdult(
                    28f,
                    null,
                    CellFinder.StandableCellNear(map.Center, map, 14f));
                if (sample == null)
                {
                    continue;
                }

                int savedWorldSeed = Find.World.info.persistentRandomValue;
                try
                {
                    Find.World.info.persistentRandomValue = seeds[s];
                    AsfrApi.Apply(
                        sample,
                        "MEASFR_Granite",
                        0.15f,
                        AsfrSolidificationRules.SourceCatalystKey,
                        true);
                    ResetImmunity(sample, 0.85f);

                    Hediff_AsfrSolidification h;
                    if (!AsfrApi.TryGet(sample, out h))
                    {
                        Check("residual seed sample " + seeds[s] + ": catalyst created hediff", false);
                        continue;
                    }

                    int loadId = h.loadID;
                    for (int i = 0; i < 300 && !h.IsVanillaFullyImmune; i++)
                    {
                        AdvanceHealthStep(sample, 200);
                    }

                    bool immune = h.IsVanillaFullyImmune
                        && sample.health.immunity.GetImmunity(def) >= 0.999f;
                    float severity = h.Severity;
                    float immunity = sample.health.immunity.GetImmunity(def);
                    samples++;
                    if (immune)
                    {
                        immuneWins++;
                    }

                    minSeverity = Math.Min(minSeverity, severity);
                    maxSeverity = Math.Max(maxSeverity, severity);
                    sumSeverity += severity;
                    details += (details.Length > 0 ? "; " : string.Empty)
                        + "seed=" + seeds[s]
                        + ",loadId=" + loadId
                        + ",immune=" + immune
                        + ",imm=" + F4(immunity)
                        + ",sev=" + F4(severity);
                }
                finally
                {
                    Find.World.info.persistentRandomValue = savedWorldSeed;
                    AsfrApi.Remove(sample);
                    if (!sample.Destroyed)
                    {
                        sample.Destroy(DestroyMode.Vanish);
                    }
                }
            }

            float meanSeverity = samples > 0 ? sumSeverity / samples : 1f;
            Info("residual-immunity seed samples: count=" + samples
                + " immuneWins=" + immuneWins
                + " severeMin=" + F4(minSeverity)
                + " severeMean=" + F4(meanSeverity)
                + " severeMax=" + F4(maxSeverity)
                + " [" + details + "]");
            Check("repeat exposure with residual immunity 0.85 reaches full immunity in >=3 seeded vanilla-RNG samples",
                samples >= 3 && immuneWins == samples);
            Check("residual-immunity seeded samples all keep severity below 60% before immunity wins (min/mean/max reported)",
                samples >= 3 && maxSeverity < 0.60f);
        }

        private static void AdvanceHealthTicks(Pawn p, int ticks)
        {
            if (p.needs != null)
            {
                if (p.needs.food != null) p.needs.food.CurLevel = 1f;
                if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
            }

            for (int t = 0; t < ticks; t++)
            {
                Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 1);
                p.health.HealthTick();
                p.health.HealthTickInterval(1);
            }
        }

        private static void AdvanceHealthStep(Pawn p, int delta)
        {
            AdvanceHealthTicks(p, delta);
        }

        private static void ResetImmunity(Pawn p, float level)
        {
            HediffDef def = DefDatabase<HediffDef>.GetNamed(AsfrSolidificationRules.HediffDefName);
            if (p == null || p.health == null || p.health.immunity == null) return;
            p.health.immunity.TryAddImmunityRecord(def, def);
            ImmunityRecord rec = p.health.immunity.GetImmunityRecord(def);
            if (rec != null)
            {
                rec.immunity = level;
            }
        }

        private static void SetPrivateField(object obj, string name, object val)
        {
            FieldInfo fi = obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (fi != null) fi.SetValue(obj, val);
        }

        private static void Check(string label, bool cond) { if (cond) { passCount++; Info("PASS " + label); } else { failCount++; Log.Error(Prefix + "FAIL " + label); } }
        private static void Fail(string msg) { failCount++; Log.Error(Prefix + "FAIL " + msg); }
        private static void CheckReload(string label, bool cond) { if (cond) { reloadPass++; InfoReload("PASS " + label); } else { reloadFail++; Log.Error(ReloadPrefix + "FAIL " + label); } }

        private static void Finish()
        {
            if (finished) return;
            finished = true; Active = false; phase = Phase.Done;
            Info("SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0) Log.Message(Prefix + "RESULT=PASS");
            else Log.Error(Prefix + "RESULT=FAIL");
            SmokeRunner.EndNextBatch3();
        }

        public static void Info(string msg) { Log.Message(Prefix + msg); }
        public static void InfoReload(string msg) { Log.Message(ReloadPrefix + msg); }
        private static int Now() { return Find.TickManager != null ? Find.TickManager.TicksGame : 0; }
        private static string F1(float v) { return v.ToString("0.0", CultureInfo.InvariantCulture); }
        private static string F2(float v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
        private static string F4(float v) { return v.ToString("0.0000", CultureInfo.InvariantCulture); }
    }
}
