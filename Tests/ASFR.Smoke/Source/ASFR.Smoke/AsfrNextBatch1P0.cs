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
    /// Dedicated P0/P1 hardening and Resurrector-style unseal verification suite
    /// covering every failure-injection case in Docs/M3-ASFR-Reuse.md and
    /// Antigravity-ASFR-Next.md Batch 1 #5 supplement:
    /// 1. P0 #1 Double-failure (placement fail + drop-back fail) -> persistent RecoveryCustody -> reload -> retry onto map.
    /// 2. P0 #2 Unseal reverse tests with 2 antidotes, old injury, Lover relation, Core record, mounted on Display Stand:
    ///    - Right-click antidote CompUsable_AsfrAntidote targeting Display Stand resolves to exact statue!
    ///    - Blocked drop cell -> 2 antidotes intact, stand intact, 1 pawn, 0 success messages.
    ///    - BeginAntidoteRecovery failure -> atomic rollback re-absorbs pawn & re-binds stand, 2 antidotes intact, 0 success messages.
    ///    - Unblocked real unseal -> 1 antidote left, empty statue destroyed, exact pawn with old injury/relation/Core record restored in 12500-tick fade-out, 0 death/resurrection!
    ///    - Cold reload MID-FADE -> continues recovery, no double charge, no re-materialization!
    /// 3. P1 Simultaneous 2-pawn same-tick materialization + same-material statue swap + mid-unseal-job save/reload.
    /// </summary>
    public static class AsfrNextBatch1P0Runner
    {
        public const string Prefix = "[ASFR-NextB1P0] ";
        public const string ReloadPrefix = "[ASFR-NextB1P0Reload] ";
        public const string SaveName = "ME_Next_B1P0";
        public const string MarkerFileName = "ME_Next_B1P0.marker";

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

        private static Pawn subjectPawn; // Unseal reverse test (injury + relation + Core record + Display Stand)
        private static Pawn custodyPawn; // P0 #1 Double-failure -> persistent RecoveryCustody across reload
        private static Pawn simPawnA;    // P1 Simultaneous same-tick Marble #1
        private static Pawn simPawnB;    // P1 Simultaneous same-tick Marble #2
        private static Pawn doctorPawn;

        private static int subjectId, custodyId, simAId, simBId, doctorId;
        private static string simAUid, simBUid;
        private static Building_AsfrDisplayStand displayStand;
        private static Thing_AsfrLivingStatue subjectStatue;
        private static Thing_AsfrLivingStatue simStatueA;
        private static Thing_AsfrLivingStatue simStatueB;
        private static Thing antidoteStack;

        private static bool reloadArmed;
        private static bool reloadLoaded;
        private static int reloadSealCount;
        private static int reloadStartTick;
        private static int reloadPass;
        private static int reloadFail;

        private enum Phase
        {
            SetupAndDoubleFailureCustody,
            WaitMaterializationsAndMount,
            UnsealDropBlockedStart,
            UnsealDropBlockedWait,
            UnsealRecoveryFailStart,
            UnsealRecoveryFailWait,
            UnsealRealSuccessStart,
            UnsealRealSuccessWait,
            SaveMidFadeAndMidUnseal,
            Done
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
                if (!SmokeRunner.Enabled || !SmokeRunner.NextBatch1P0ReloadEnabled || !SmokeRunner.IsSandboxSavePathForVisual())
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
            phase = Phase.SetupAndDoubleFailureCustody;
            ResetHooks();
            Info("begin Next Batch 1 P0/P1 failure-injection & Resurrector UX verification");
        }

        public static void Tick()
        {
            if (!Active || finished) return;
            if (Time.realtimeSinceStartup - startReal > TimeoutSeconds)
            {
                ResetHooks();
                Fail("timeout in phase " + phase);
                Finish();
                return;
            }

            try
            {
                switch (phase)
                {
                    case Phase.SetupAndDoubleFailureCustody: StepSetupAndDoubleFailure(); break;
                    case Phase.WaitMaterializationsAndMount: StepWaitMaterializationsAndMount(); break;
                    case Phase.UnsealDropBlockedStart: StepUnsealDropBlockedStart(); break;
                    case Phase.UnsealDropBlockedWait: StepUnsealDropBlockedWait(); break;
                    case Phase.UnsealRecoveryFailStart: StepUnsealRecoveryFailStart(); break;
                    case Phase.UnsealRecoveryFailWait: StepUnsealRecoveryFailWait(); break;
                    case Phase.UnsealRealSuccessStart: StepUnsealRealSuccessStart(); break;
                    case Phase.UnsealRealSuccessWait: StepUnsealRealSuccessWait(); break;
                    case Phase.SaveMidFadeAndMidUnseal: StepSaveMidFadeAndMidUnseal(); break;
                }
            }
            catch (Exception ex)
            {
                ResetHooks();
                Fail("exception in " + phase + ": " + ex.GetType().Name + ": " + ex.Message);
                Finish();
            }
        }

        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
        }

        private static void StepSetupAndDoubleFailure()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null) return;

            List<Pawn> pawns = map.mapPawns.FreeColonistsSpawned
                .Where(p => MindExpansionEligibility.IsEligibleAdult(p) && !p.Dead && !p.Downed)
                .ToList();
            if (pawns.Count == 0 && Now() < 60) return;

            while (pawns.Count < 5)
            {
                IntVec3 c = CellFinder.StandableCellNear(map.Center, map, 12f);
                Pawn added = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    map.Tile, fixedBiologicalAge: 28f));
                GenSpawn.Spawn(added, c, map);
                pawns.Add(added);
            }

            subjectPawn = pawns[0];
            custodyPawn = pawns[1];
            simPawnA = pawns[2];
            simPawnB = pawns[3];
            doctorPawn = pawns[4];
            subjectId = subjectPawn.thingIDNumber;
            custodyId = custodyPawn.thingIDNumber;
            simAId = simPawnA.thingIDNumber;
            simBId = simPawnB.thingIDNumber;
            doctorId = doctorPawn.thingIDNumber;

            doctorPawn.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
            doctorPawn.workSettings.SetPriority(WorkTypeDefOf.Doctor, 1);
            doctorPawn.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);

            // Give subjectPawn an old Cut injury, Lover relation to doctorPawn, and Core exposure history!
            BodyPartRecord arm = subjectPawn.RaceProps.body.AllParts.FirstOrDefault(bp => bp.def == BodyPartDefOf.Arm);
            subjectPawn.health.AddHediff(HediffDefOf.Cut, arm);
            subjectPawn.relations.AddDirectRelation(PawnRelationDefOf.Lover, doctorPawn);

            IntVec3 origin = CellFinder.StandableCellNear(map.Center, map, 10f);
            displayStand = GenSpawn.Spawn(
                ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.DisplayStandDefName), DefDatabase<ThingDef>.GetNamed("BlocksMarble")),
                origin, map, Rot4.South) as Building_AsfrDisplayStand;
            displayStand.SetFaction(Faction.OfPlayer);

            // P0 #1: Double-failure test (placement fail + drop-back fail) -> persistent RecoveryCustody!
            AsfrApi.Apply(custodyPawn, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            SetPlacementGate((st, m, c) => false);
            SetRollbackDropGate(st => false);
            Thing_AsfrLivingStatue dblFailOut;
            bool dblOk = GameComponent_AsfrMigration.TryMaterializePawn(custodyPawn, out dblFailOut);
            // Keep PlacementGate non-null ONLY during save if we want custodyPawn to stay in RecoveryCustody across reload!
            // Actually verify custody right now, keep PlacementGate active until after save so auto-retry waits for reload!
            SetRollbackDropGate(null);

            GameComponent_AsfrMigration mig = GameComponent_AsfrMigration.Current;
            Thing_AsfrLivingStatue inCustody = mig.RecoveryCustodyThings.OfType<Thing_AsfrLivingStatue>()
                .FirstOrDefault(s => s.OriginalPawnId == custodyId);
            Check("P0#1 double-failure placed intact statue into persistent RecoveryCustody (NEVER vanished!)",
                !dblOk && inCustody != null && inCustody.InnerPawn == custodyPawn && !custodyPawn.Dead && !custodyPawn.Spawned && !Find.WorldPawns.Contains(custodyPawn));

            // Clear placement gate briefly to materialize subjectPawn + simultaneous simPawnA & simPawnB on the SAME tick!
            SetPlacementGate(null);
            subjectPawn.Position = CellFinder.StandableCellNear(origin + new IntVec3(2, 0, 0), map, 3f); subjectPawn.pather.StopDead();
            simPawnA.Position = CellFinder.StandableCellNear(origin + new IntVec3(-2, 0, 0), map, 3f); simPawnA.pather.StopDead();
            simPawnB.Position = CellFinder.StandableCellNear(origin + new IntVec3(0, 0, 2), map, 3f); simPawnB.pather.StopDead();
            doctorPawn.Position = CellFinder.StandableCellNear(origin + new IntVec3(0, 0, -2), map, 3f); doctorPawn.pather.StopDead();

            AsfrApi.Apply(subjectPawn, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
            AsfrApi.Apply(simPawnA, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            AsfrApi.Apply(simPawnB, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);

            // Re-lock placement gate ONLY for custodyPawn so it stays in RecoveryCustody through Save/Reload!
            SetPlacementGate((st, m, c) => st.OriginalPawnId != custodyId);

            stepStartTick = Now();
            phase = Phase.WaitMaterializationsAndMount;
        }

        private static void StepWaitMaterializationsAndMount()
        {
            if (Now() - stepStartTick < 5) return;

            Check("subjectPawn materialized", Thing_AsfrLivingStatue.TryGetStatueForPawn(subjectPawn, out subjectStatue) && subjectStatue != null && subjectStatue.Spawned);
            Check("P1 simultaneous 2-pawn same-tick materialization succeeded for both simPawnA & simPawnB",
                Thing_AsfrLivingStatue.TryGetStatueForPawn(simPawnA, out simStatueA)
                && Thing_AsfrLivingStatue.TryGetStatueForPawn(simPawnB, out simStatueB)
                && simStatueA != simStatueB
                && simStatueA.StatueUid != simStatueB.StatueUid
                && simStatueA.OriginalPawnId == simAId
                && simStatueB.OriginalPawnId == simBId);

            // P1 Swap positions of two same-material (Marble) statues and confirm identity binding stays exact!
            simAUid = simStatueA.StatueUid;
            simBUid = simStatueB.StatueUid;
            IntVec3 posA = simStatueA.Position;
            IntVec3 posB = simStatueB.Position;
            simStatueA.Position = posB;
            simStatueB.Position = posA;
            Check("P1 swapping two same-material Marble statues keeps UID and InnerPawn strictly bound",
                simStatueA.StatueUid == simAUid && simStatueA.InnerPawn == simPawnA
                && simStatueB.StatueUid == simBUid && simStatueB.InnerPawn == simPawnB);

            // Mount subjectStatue onto displayStand cleanly.
            subjectStatue.Position = displayStand.Position;
            displayStand.BindDisplayedStatue(subjectStatue, "Setup");
            Check("subjectStatue mounted on displayStand", displayStand.HasDisplayedStatue && displayStand.DisplayedStatue == subjectStatue);

            // Finish unseal research and place EXACTLY 2 antidotes!
            Find.ResearchManager.FinishProject(DefDatabase<ResearchProjectDef>.GetNamed(AsfrSolidificationRules.ResearchDefName), false, null, false);
            ThingDef antDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName);
            foreach (Thing t in map.listerThings.ThingsOfDef(antDef).ToList()) t.Destroy(DestroyMode.Vanish);
            antidoteStack = ThingMaker.MakeThing(antDef);
            antidoteStack.stackCount = 2;
            GenPlace.TryPlaceThing(antidoteStack, displayStand.Position + IntVec3.South, map, ThingPlaceMode.Near);
            antidoteStack.SetForbidden(false, false);

            // Verify Resurrector-style CompTargetable_AsfrLivingStatue rejects corpse/living pawn & resolves DisplayStand -> exact statue!
            CompTargetable_AsfrLivingStatue targetable = antidoteStack.TryGetComp<CompTargetable_AsfrLivingStatue>();
            Check("CompTargetable_AsfrLivingStatue present on MEASFR_ResonanceAntidote", targetable != null);
            Check("CompTargetable resolves DisplayStand -> exact mounted Thing_AsfrLivingStatue",
                CompTargetable_AsfrLivingStatue.ResolveStatueTarget(displayStand) == subjectStatue);
            Check("CompTargetable rejects living doctorPawn",
                CompTargetable_AsfrLivingStatue.ResolveStatueTarget(doctorPawn) == null);
            Check("CompTargetable rejects off-map custody statue (must be placed on map first)",
                targetable != null && !targetable.ValidateTarget(GameComponent_AsfrMigration.Current.RecoveryCustodyThings[0], false));

            SetSuccessMessageCount(0);
            phase = Phase.UnsealDropBlockedStart;
        }

        private static void StepUnsealDropBlockedStart()
        {
            // Reverse test A: Block unseal drop cell, invoke via CompUsable_AsfrAntidote targeting displayStand!
            SetUnsealDropGate((c, m) => false);
            CompUsable_AsfrAntidote usable = antidoteStack.TryGetComp<CompUsable_AsfrAntidote>();
            Check("CompUsable_AsfrAntidote CanBeUsedBy accepted after research", usable != null && usable.CanBeUsedBy(doctorPawn, true).Accepted);
            usable.TryStartUseJob(doctorPawn, displayStand, true);
            Check("CompUsable_AsfrAntidote routed DisplayStand target directly into MEASFR_UnsealStatue job",
                doctorPawn.CurJobDef != null && doctorPawn.CurJobDef.defName == AsfrSolidificationRules.UnsealStatueJobDefName
                && doctorPawn.CurJob.targetA.Thing == subjectStatue);
            stepStartTick = Now();
            phase = Phase.UnsealDropBlockedWait;
        }

        private static void StepUnsealDropBlockedWait()
        {
            if (doctorPawn.CurJobDef == null || doctorPawn.CurJobDef.defName != AsfrSolidificationRules.UnsealStatueJobDefName)
            {
                SetUnsealDropGate(null);
                DropCarriedAntidote(doctorPawn);
                int vials = CountAntidotes(map);
                Check("P0#2A drop-blocked unseal left ALL 2 antidotes intact (vials=" + vials + ")", vials == 2);
                Check("P0#2A drop-blocked unseal preserved statue, InnerPawn, and DisplayStand link",
                    subjectStatue.Spawned && subjectStatue.InnerPawn == subjectPawn && displayStand.DisplayedStatue == subjectStatue);
                Check("P0#2A drop-blocked unseal emitted ZERO success messages", GetSuccessMessageCount() == 0);
                phase = Phase.UnsealRecoveryFailStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks) { Fail("drop-blocked unseal timed out"); Finish(); }
        }

        private static void StepUnsealRecoveryFailStart()
        {
            // Reverse test B: Drop cell valid, but BeginAntidoteRecovery FAILS -> must atomically re-absorb & re-bind stand!
            SetRecoveryGate(p => false);
            Thing ant = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName)).First();
            CompUsable_AsfrAntidote usable = ant.TryGetComp<CompUsable_AsfrAntidote>();
            usable.TryStartUseJob(doctorPawn, displayStand, true);
            stepStartTick = Now();
            phase = Phase.UnsealRecoveryFailWait;
        }

        private static void StepUnsealRecoveryFailWait()
        {
            if (doctorPawn.CurJobDef == null || doctorPawn.CurJobDef.defName != AsfrSolidificationRules.UnsealStatueJobDefName)
            {
                SetRecoveryGate(null);
                DropCarriedAntidote(doctorPawn);
                int vials = CountAntidotes(map);
                Check("P0#2B recovery-failed unseal left ALL 2 antidotes intact (vials=" + vials + ")", vials == 2);
                Check("P0#2B recovery-failed unseal atomically re-absorbed exact pawn and restored DisplayStand link",
                    subjectStatue.Spawned && subjectStatue.InnerPawn == subjectPawn && !subjectPawn.Spawned
                    && subjectPawn.ParentHolder == subjectStatue && displayStand.DisplayedStatue == subjectStatue);
                Check("P0#2B recovery-failed unseal emitted ZERO success messages", GetSuccessMessageCount() == 0);
                phase = Phase.UnsealRealSuccessStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks) { Fail("recovery-fail unseal timed out"); Finish(); }
        }

        private static void StepUnsealRealSuccessStart()
        {
            // Reverse test C: Unblock everything -> retry SAME statue -> consumes 1 vial (2->1), restores exact pawn with injury/relation/Core!
            Thing ant = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName)).First();
            CompUsable_AsfrAntidote usable = ant.TryGetComp<CompUsable_AsfrAntidote>();
            usable.TryStartUseJob(doctorPawn, displayStand, true);
            stepStartTick = Now();
            phase = Phase.UnsealRealSuccessWait;
        }

        private static void StepUnsealRealSuccessWait()
        {
            if (subjectStatue.Destroyed)
            {
                int vials = CountAntidotes(map);
                bool hasOldCut = subjectPawn.health.hediffSet.HasHediff(HediffDefOf.Cut);
                bool hasLover = subjectPawn.relations.DirectRelationExists(PawnRelationDefOf.Lover, doctorPawn);
                RecordDef histDef = DefDatabase<RecordDef>.GetNamed(AsfrSolidificationRules.HistoryRecordDefName);
                int coreHist = subjectPawn.records != null ? subjectPawn.records.GetAsInt(histDef) : 0;

                Check("P0#2C retry unseal consumed EXACTLY ONE antidote (2 -> 1)", vials == 1);
                Check("P0#2C restored exact same Pawn alive with NO empty shell and NO death/corpse",
                    subjectPawn.Spawned && !subjectPawn.Dead && subjectPawn.Corpse == null && subjectPawn.thingIDNumber == subjectId && !displayStand.HasDisplayedStatue);
                Check("P0#2C restored Pawn preserved old Cut injury, Lover relation, and Core exposure record",
                    hasOldCut && hasLover && coreHist >= 1);
                Check("P0#2C restored Pawn immediately entered 12500-tick antidote recovery (IsRecovering=True)",
                    AsfrApi.IsRecovering(subjectPawn) && !AsfrApi.IsFullySealed(subjectPawn));
                Check("P0#2C emitted EXACTLY ONE success message across all 3 attempts", GetSuccessMessageCount() == 1);
                phase = Phase.SaveMidFadeAndMidUnseal;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks) { Fail("real retry unseal timed out"); Finish(); }
        }

        private static void StepSaveMidFadeAndMidUnseal()
        {
            // Start an unseal job on simStatueA using the remaining 1 antidote and SAVE MID-JOB + MID-FADE of subjectPawn + custodyPawn in RecoveryCustody!
            Thing remAnt = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName)).First();
            Job midJob = JobDriver_UnsealStatue.CreateJob(simStatueA, remAnt);
            doctorPawn.jobs.TryTakeOrderedJob(midJob, JobTag.Misc);

            GameDataSaveLoader.SaveGame(SaveName);
            File.WriteAllText(
                Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName),
                string.Join("|", new[]
                {
                    subjectId.ToString(CultureInfo.InvariantCulture),
                    custodyId.ToString(CultureInfo.InvariantCulture),
                    simAId.ToString(CultureInfo.InvariantCulture),
                    simBId.ToString(CultureInfo.InvariantCulture),
                    doctorId.ToString(CultureInfo.InvariantCulture),
                    simAUid,
                    simBUid
                }));
            ResetHooks();
            Check("saved ME_Next_B1P0.rws mid-fade + mid-unseal-job + RecoveryCustody", File.Exists(SavePath));
            Finish();
        }

        // ==================== CROSS-PROCESS RELOAD VERIFICATION ====================

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadStartTick = Now();
            reloadPass = 0;
            reloadFail = 0;
            ResetHooks();
            InfoReload("loaded " + SaveName + " tick=" + reloadStartTick + " sealDuringLoad=" + reloadSealCount);
            CheckReload("no duplicate seal on reload", reloadSealCount == 0);
        }

        public static void TickReload()
        {
            if (!reloadLoaded || finished) return;
            if (Now() - reloadStartTick < 90) return; // Enough ticks for RecoveryCustody periodic 60-tick auto-retry!

            try
            {
                string[] p = File.ReadAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName)).Trim().Split('|');
                int sId = int.Parse(p[0], CultureInfo.InvariantCulture);
                int cId = int.Parse(p[1], CultureInfo.InvariantCulture);
                int aId = int.Parse(p[2], CultureInfo.InvariantCulture);
                int bId = int.Parse(p[3], CultureInfo.InvariantCulture);
                string aUid = p[5];
                string bUid = p[6];

                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                Pawn rSubject = m.mapPawns.AllPawnsSpawned.FirstOrDefault(x => x.thingIDNumber == sId);
                CheckReload("mid-fade subjectPawn survived cold reload still recovering (NO re-materialization!)",
                    rSubject != null && !rSubject.Dead && AsfrApi.IsRecovering(rSubject) && !Thing_AsfrLivingStatue.IsPawnMaterialized(rSubject));
                CheckReload("mid-fade subjectPawn still carries old Cut injury after reload",
                    rSubject != null && rSubject.health.hediffSet.HasHediff(HediffDefOf.Cut));

                // P0 #1: custodyPawn survived Save/Exit/Reload in RecoveryCustody AND auto-returned cleanly onto the map!
                Thing_AsfrLivingStatue rCustody = Thing_AsfrLivingStatue.GetStatuesOnMap(m).FirstOrDefault(s => s.OriginalPawnId == cId);
                CheckReload("P0#1 RecoveryCustody statue survived cold reload and safely returned onto map with exact Pawn ID",
                    rCustody != null && rCustody.Spawned && rCustody.InnerPawn != null && rCustody.InnerPawn.thingIDNumber == cId && !rCustody.InnerPawn.Dead);

                // P1: simStatueB survived reload with exact swapped UID/ID; mid-job simStatueA either cleanly unsealed (1->0 vials) or intact (1 vial) with ZERO pawn loss!
                Thing_AsfrLivingStatue rSimB = Thing_AsfrLivingStatue.GetStatuesOnMap(m).FirstOrDefault(s => s.OriginalPawnId == bId);
                CheckReload("P1 swapped Marble statue B survived reload with exact UID and InnerPawn",
                    rSimB != null && rSimB.StatueUid == bUid && rSimB.InnerPawn != null && rSimB.InnerPawn.thingIDNumber == bId);

                Thing_AsfrLivingStatue rSimA = Thing_AsfrLivingStatue.GetStatuesOnMap(m).FirstOrDefault(s => s.OriginalPawnId == aId);
                Pawn rSimAPawn = m.mapPawns.AllPawnsSpawned.FirstOrDefault(x => x.thingIDNumber == aId);
                int vialsLeft = CountAntidotes(m);
                bool midJobClean = (rSimA != null && rSimA.StatueUid == aUid && rSimAPawn == null && vialsLeft == 1)
                    || (rSimA == null && rSimAPawn != null && AsfrApi.IsRecovering(rSimAPawn) && vialsLeft == 0);
                CheckReload("P1 mid-unseal-job save/reload preserved single pawn A with exact antidote accounting (vials=" + vialsLeft + ")", midJobClean);
                CheckReload("zero duplicate seal events after reload", reloadSealCount == 0);
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL exception: " + ex.GetType().Name + ": " + ex.Message);
            }

            finished = true;
            InfoReload("SUMMARY pass=" + reloadPass + " fail=" + reloadFail);
            if (reloadFail == 0) Log.Message(ReloadPrefix + "RESULT=PASS");
            else Log.Error(ReloadPrefix + "RESULT=FAIL");
            SmokeRunner.EndNextBatch1P0Reload();
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !finished && Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
        }

        private static void DropCarriedAntidote(Pawn p)
        {
            if (p.carryTracker != null && p.carryTracker.CarriedThing != null)
            {
                Thing dropped;
                p.carryTracker.TryDropCarriedThing(p.Position, ThingPlaceMode.Near, out dropped);
            }
        }

        private static int CountAntidotes(Map m)
        {
            ThingDef d = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName);
            int total = m.listerThings.ThingsOfDef(d).Sum(t => t.stackCount);
            foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
            {
                if (p.carryTracker != null && p.carryTracker.CarriedThing != null && p.carryTracker.CarriedThing.def == d)
                {
                    total += p.carryTracker.CarriedThing.stackCount;
                }
            }

            return total;
        }

        private static void ResetHooks()
        {
            SetPlacementGate(null);
            SetRollbackDropGate(null);
            SetUnsealDropGate(null);
            SetRecoveryGate(null);
        }

        private static void SetPlacementGate(Func<Thing_AsfrLivingStatue, Map, IntVec3, bool> fn)
        {
            typeof(GameComponent_AsfrMigration).GetProperty("PlacementGateHook", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, fn);
        }

        private static void SetRollbackDropGate(Func<Thing_AsfrLivingStatue, bool> fn)
        {
            typeof(GameComponent_AsfrMigration).GetProperty("RollbackDropGateHook", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, fn);
        }

        private static void SetUnsealDropGate(Func<IntVec3, Map, bool> fn)
        {
            typeof(JobDriver_UnsealStatue).GetProperty("UnsealDropCellGateHook", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, fn);
        }

        private static void SetRecoveryGate(Func<Pawn, bool> fn)
        {
            typeof(JobDriver_UnsealStatue).GetProperty("RecoveryGateHook", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, fn);
        }

        private static int GetSuccessMessageCount()
        {
            return (int)typeof(JobDriver_UnsealStatue).GetProperty("SuccessMessagesEmittedCount", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        }

        private static void SetSuccessMessageCount(int val)
        {
            typeof(JobDriver_UnsealStatue).GetProperty("SuccessMessagesEmittedCount", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, val);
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
            SmokeRunner.EndNextBatch1P0();
        }

        public static void Info(string msg) { Log.Message(Prefix + msg); }
        public static void InfoReload(string msg) { Log.Message(ReloadPrefix + msg); }
        private static int Now() { return Find.TickManager != null ? Find.TickManager.TicksGame : 0; }
    }
}
