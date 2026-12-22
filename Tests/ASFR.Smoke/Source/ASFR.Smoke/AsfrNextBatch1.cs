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
    public static class AsfrNextBatch1Runner
    {
        public const string Prefix = "[ASFR-NextB1] ";
        public const string ReloadPrefix = "[ASFR-NextB1Reload] ";
        public const string MigPrefix = "[ASFR-NextB1Mig] ";
        public const string SaveName = "ME_Next_B1";
        public const string MarkerFileName = "ME_Next_B1.marker";
        public const string MigSaveName = "ME_Next_Mig";
        public const string MigMarkerFileName = "ME_Next_Mig.marker";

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

        private static Pawn pawn0; // Ground -> Marble statue
        private static Pawn pawn1; // Bed -> Gold statue
        private static Pawn pawn2; // Mid-carry -> Granite statue
        private static Pawn pawn3; // Carrier / helper / doctor
        private static Pawn pawn4; // Rollback test -> Marble statue
        private static Pawn pawn5; // Ordinary wounded/downed control (NOT solidified!)

        private static int id0, id1, id2, id3, id4;
        private static int pawn0ApparelBefore;
        private static readonly List<int> pawn0DroppableApparelIds = new List<int>();
        private static readonly List<int> pawn0LockedApparelIds = new List<int>();
        private static int pawn0ShootingBefore;
        private static string statue0UidBefore;
        private static string statue0TitleBefore;
        private static string statue0DescBefore;

        private static float foodSnap, restSnap, joySnap, moodSnap, bleedSnap;
        private static long ageTicksSnap;

        private static Building_Bed testBed;
        private static Building_AsfrDisplayStand testStand;
        private static Thing_AsfrLivingStatue statue0;
        private static Thing_AsfrLivingStatue statue1;
        private static Thing_AsfrLivingStatue statue2;
        private static IntVec3 wallBlockedCell;

        private static int waitFrames;
        private static string shotPath;
        private static float fileWaitStart;
        private static long lastLen;
        private static float stableSince;

        // Reload state
        private static bool reloadArmed;
        private static bool reloadLoaded;
        private static int reloadSealCount;
        private static int reloadStartTick;
        private static int reloadPass;
        private static int reloadFail;
        private static ReloadPhase reloadPhase;
        private static int reloadId0, reloadId3, reloadApparel0, reloadShooting0;
        private static readonly List<int> reloadDroppableApparelIds = new List<int>();
        private static readonly List<int> reloadLockedApparelIds = new List<int>();
        private static string reloadUid0, reloadTitle0, reloadDesc0;
        private static Thing_AsfrLivingStatue reloadStatue0;
        private static Pawn reloadDoctor;
        private static int reloadWaitStart;

        // Migration state
        private static bool migLoaded;
        private static int migStartTick;
        private static int migPass;
        private static int migFail;

        private enum Phase
        {
            SetupPawnsAndRoom,
            StartCarryForPawn2,
            WaitCarryAndTriggerAllFour,
            VerifyMaterializedAndRollback,
            Wait600TicksSimulationAudit,
            TestCarryStatueInterruptStart,
            TestCarryStatueInterruptWait,
            MountStatueOnStandStart,
            MountStatueOnStandWait,
            CaptureShotFrames,
            CaptureShotFile,
            MinifyStandAndSave,
            Done
        }

        private enum ReloadPhase
        {
            WaitSettle,
            VerifyReloadAndNegatives,
            StartInterruptedUnseal,
            WaitInterruptUnseal,
            StartRealUnseal,
            WaitRealUnseal,
            VerifyUnsealedAndNoReseal,
            TestLastColonistGameEnder,
            Done
        }

        public static string SavePath { get { return GenFilePaths.FilePathForSavedGame(SaveName); } }
        public static string MigSavePath { get { return GenFilePaths.FilePathForSavedGame(MigSaveName); } }

        public static void ArmReloadListener()
        {
            if (!reloadArmed)
            {
                MindExpansionEvents.OnSurfaceSealed += OnReloadSeal;
                reloadArmed = true;
            }

            reloadSealCount = 0;
        }

        private static void OnReloadSeal(Pawn _)
        {
            reloadSealCount++;
        }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                if (!SmokeRunner.Enabled || !SmokeRunner.NextBatch1ReloadEnabled || !SmokeRunner.IsSandboxSavePathForVisual())
                {
                    return false;
                }

                string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
                return File.Exists(marker) && File.Exists(SavePath);
            }
            catch { return false; }
        }

        public static bool CanAutoLoadMigSave()
        {
            try
            {
                if (!SmokeRunner.Enabled || !SmokeRunner.NextBatch1MigEnabled || !SmokeRunner.IsSandboxSavePathForVisual())
                {
                    return false;
                }

                string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MigMarkerFileName);
                return File.Exists(marker) && File.Exists(MigSavePath);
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
            phase = Phase.SetupPawnsAndRoom;
            Info("begin Next Batch 1 reversible statue entity verification");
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
                    case Phase.SetupPawnsAndRoom: StepSetup(); break;
                    case Phase.StartCarryForPawn2: StepStartCarryPawn2(); break;
                    case Phase.WaitCarryAndTriggerAllFour: StepWaitCarryAndTriggerAllFour(); break;
                    case Phase.VerifyMaterializedAndRollback: StepVerifyMaterializedAndRollback(); break;
                    case Phase.Wait600TicksSimulationAudit: StepWait600TicksAudit(); break;
                    case Phase.TestCarryStatueInterruptStart: StepCarryStatueInterruptStart(); break;
                    case Phase.TestCarryStatueInterruptWait: StepCarryStatueInterruptWait(); break;
                    case Phase.MountStatueOnStandStart: StepMountStatueStart(); break;
                    case Phase.MountStatueOnStandWait: StepMountStatueWait(); break;
                    case Phase.MinifyStandAndSave: StepMinifyStandAndSave(); break;
                }
            }
            catch (Exception ex)
            {
                Fail("exception in " + phase + ": " + ex.GetType().Name + ": " + ex.Message);
                Finish();
            }
        }

        public static void Update()
        {
            if (!Active || finished) return;
            if (phase == Phase.CaptureShotFrames)
            {
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                waitFrames--;
                if (waitFrames <= 0)
                {
                    if (File.Exists(shotPath)) File.Delete(shotPath);
                    ScreenCapture.CaptureScreenshot(shotPath);
                    fileWaitStart = Time.realtimeSinceStartup;
                    lastLen = 0;
                    stableSince = 0f;
                    phase = Phase.CaptureShotFile;
                }

                return;
            }

            if (phase == Phase.CaptureShotFile)
            {
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                float now = Time.realtimeSinceStartup;
                if (now - fileWaitStart > 15f)
                {
                    Fail("screenshot timeout");
                    Finish();
                    return;
                }

                if (!File.Exists(shotPath)) return;
                long len = new FileInfo(shotPath).Length;
                if (len <= 0) return;
                if (len != lastLen) { lastLen = len; stableSince = now; return; }
                if (now - stableSince < 0.25f) return;

                Check("captured materialized statue screenshot (" + len + " bytes)", len > 2000);
                phase = Phase.MinifyStandAndSave;
                return;
            }

            if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
        }

        private static void StepSetup()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null) return;

            List<Pawn> pawns = map.mapPawns.FreeColonistsSpawned
                .Where(p => MindExpansionEligibility.IsEligibleAdult(p) && !p.Dead && !p.Downed)
                .ToList();
            if (pawns.Count == 0 && Now() < 60) return;

            while (pawns.Count < 6)
            {
                IntVec3 c = CellFinder.StandableCellNear(map.Center, map, 12f);
                Pawn added = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    map.Tile, fixedBiologicalAge: 28f));
                GenSpawn.Spawn(added, c, map);
                pawns.Add(added);
            }

            pawn0 = pawns[0];
            pawn1 = pawns[1];
            pawn2 = pawns[2];
            pawn3 = pawns[3];
            pawn4 = pawns[4];
            pawn5 = pawns[5];
            id0 = pawn0.thingIDNumber;
            id1 = pawn1.thingIDNumber;
            id2 = pawn2.thingIDNumber;
            id3 = pawn3.thingIDNumber;
            id4 = pawn4.thingIDNumber;

            // Fix34/35 gear-release re-baseline: guarantee at least one eligible droppable apparel
            // AND one locked (non-droppable) apparel on pawn0 so empty-sample green lights are impossible.
            pawn0DroppableApparelIds.Clear();
            pawn0LockedApparelIds.Clear();
            if (pawn0.apparel != null)
            {
                bool hasDroppable = pawn0.apparel.WornApparel.Any(ap => ap != null && !pawn0.apparel.IsLocked(ap) && !ap.def.destroyOnDrop && (ap.questTags == null || ap.questTags.Count == 0));
                if (!hasDroppable)
                {
                    ThingDef shirtDef = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_BasicShirt");
                    if (shirtDef != null)
                    {
                        Apparel shirt = ThingMaker.MakeThing(shirtDef, ThingDefOf.Cloth) as Apparel;
                        if (shirt != null) pawn0.apparel.Wear(shirt, false);
                    }
                }
                ThingDef hatDef = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_CowboyHat");
                if (hatDef != null)
                {
                    Apparel lockedHat = ThingMaker.MakeThing(hatDef, ThingDefOf.Cloth) as Apparel;
                    if (lockedHat != null)
                    {
                        pawn0.apparel.Wear(lockedHat, false);
                        pawn0.apparel.Lock(lockedHat);
                    }
                }
                foreach (Apparel ap in pawn0.apparel.WornApparel)
                {
                    if (ap == null) continue;
                    if (pawn0.apparel.IsLocked(ap) || ap.def.destroyOnDrop || (ap.questTags != null && ap.questTags.Count > 0))
                    {
                        pawn0LockedApparelIds.Add(ap.thingIDNumber);
                    }
                    else
                    {
                        pawn0DroppableApparelIds.Add(ap.thingIDNumber);
                    }
                }
            }
            pawn0ApparelBefore = pawn0.apparel != null ? pawn0.apparel.WornApparelCount : 0;
            Check("pawn0 has at least one droppable apparel and one locked apparel before seal",
                pawn0DroppableApparelIds.Count >= 1 && pawn0LockedApparelIds.Count >= 1);
            SkillRecord shootRec = pawn0.skills != null ? pawn0.skills.GetSkill(SkillDefOf.Shooting) : null;
            pawn0ShootingBefore = shootRec != null ? shootRec.Level : 0;

            // Give pawn0 a small cut injury so we verify injury does NOT progress/bleed while materialized!
            pawn0.health.AddHediff(HediffDefOf.Cut, pawn0.RaceProps.body.AllParts.FirstOrDefault(bp => bp.def == BodyPartDefOf.Arm));

            // Establish a real relation so we verify cross-references survive reload!
            pawn0.relations.AddDirectRelation(PawnRelationDefOf.Lover, pawn3);

            // Make pawn5 an ordinary wounded/downed control colonist (NEVER solidified!).
            pawn5.health.AddHediff(HediffDefOf.Anesthetic);

            for (int i = 0; i < pawns.Count; i++)
            {
                if (pawns[i].workSettings != null)
                {
                    pawns[i].workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                    pawns[i].workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
                    pawns[i].workSettings.SetPriority(WorkTypeDefOf.Doctor, 1);
                }
            }

            IntVec3 origin;
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 25, c => IsClearPlot(c, map), out origin))
            {
                origin = map.Center;
            }

            BuildRoom(origin, 7, 7, map);
            wallBlockedCell = origin; // Solid corner wall cell for strict rollback test!

            ThingDef bedDef = DefDatabase<ThingDef>.GetNamed("Bed");
            testBed = GenSpawn.Spawn(ThingMaker.MakeThing(bedDef, ThingDefOf.WoodLog), origin + new IntVec3(1, 0, 3), map) as Building_Bed;
            testBed.SetFaction(Faction.OfPlayer);

            ThingDef standDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.DisplayStandDefName);
            ThingDef marble = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            testStand = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, marble), origin + new IntVec3(5, 0, 3), map, Rot4.South) as Building_AsfrDisplayStand;
            testStand.SetFaction(Faction.OfPlayer);

            ThingDef torchDef = DefDatabase<ThingDef>.GetNamedSilentFail("TorchLamp");
            if (torchDef != null)
            {
                Thing t = GenSpawn.Spawn(ThingMaker.MakeThing(torchDef), origin + new IntVec3(3, 0, 5), map);
                t.SetFaction(Faction.OfPlayer);
            }

            // Place pawn0 on ground inside room; pawn1 in bed; pawn2 & pawn3 near bed; pawn4 & pawn5 outside.
            pawn0.Position = origin + new IntVec3(3, 0, 3); pawn0.pather.StopDead();
            pawn1.Position = testBed.Position; pawn1.pather.StopDead();
            RestUtility.TuckIntoBed(testBed, pawn3, pawn1, false);
            pawn2.Position = origin + new IntVec3(3, 0, -2); pawn2.pather.StopDead();
            pawn3.Position = origin + new IntVec3(2, 0, -2); pawn3.pather.StopDead();
            pawn4.Position = origin + new IntVec3(5, 0, -2); pawn4.pather.StopDead();
            pawn5.Position = origin + new IntVec3(1, 0, -2); pawn5.pather.StopDead();

            // Put pawn2 at 95% (or anesthetized) so pawn3 can pick pawn2 up for mid-carry materialization test!
            pawn2.health.AddHediff(HediffDefOf.Anesthetic);
            AsfrApi.Apply(pawn2, "MEASFR_Granite", 0.90f, AsfrSolidificationRules.SourceDebugKey, true);

            phase = Phase.StartCarryForPawn2;
        }

        private static void StepStartCarryPawn2()
        {
            ThingDef bedDef = DefDatabase<ThingDef>.GetNamed("Bed");
            Building_Bed carryDestBed = GenSpawn.Spawn(ThingMaker.MakeThing(bedDef, ThingDefOf.WoodLog), pawn2.Position + new IntVec3(0, 0, -4), map) as Building_Bed;
            carryDestBed.SetFaction(Faction.OfPlayer);
            Job rescue = JobMaker.MakeJob(JobDefOf.Rescue, pawn2, carryDestBed);
            rescue.count = 1;
            pawn3.jobs.TryTakeOrderedJob(rescue, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.WaitCarryAndTriggerAllFour;
        }

        private static void StepWaitCarryAndTriggerAllFour()
        {
            if (pawn3.carryTracker != null && pawn3.carryTracker.CarriedThing == pawn2)
            {
                // Now trigger 100% simultaneously on:
                // 1) pawn0 on ground (Marble)
                // 2) pawn1 in bed (Gold)
                // 3) pawn2 mid-carry inside pawn3.carryTracker (Granite)
                AsfrApi.Apply(pawn0, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
                AsfrApi.Apply(pawn1, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
                AsfrApi.Apply(pawn2, "MEASFR_Granite", 1.00f, AsfrSolidificationRules.SourceFloraKey, true);

                // Verify deferred safety: inside the SAME tick BEFORE GameComponentTick processes queue,
                // nothing crashed during Hediff mutation!
                stepStartTick = Now();
                phase = Phase.VerifyMaterializedAndRollback;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("timed out waiting for pawn3 to carry pawn2");
                Finish();
            }
        }

        private static void StepVerifyMaterializedAndRollback()
        {
            if (Now() - stepStartTick < 5) return;

            Check("ground pawn0 materialized into Thing_AsfrLivingStatue", Thing_AsfrLivingStatue.TryGetStatueForPawn(pawn0, out statue0) && statue0 != null && statue0.Spawned);
            Check("bed pawn1 materialized cleanly without bed collision", Thing_AsfrLivingStatue.TryGetStatueForPawn(pawn1, out statue1) && statue1 != null && statue1.Spawned);
            Check("mid-carry pawn2 materialized cleanly out of CarryTracker", Thing_AsfrLivingStatue.TryGetStatueForPawn(pawn2, out statue2) && statue2 != null && statue2.Spawned);

            Check("pawn0 sole owner is statue0 (not spawned, not WorldPawns, not dead, no corpse)",
                !pawn0.Spawned && !pawn0.Dead && pawn0.Corpse == null
                && !Find.WorldPawns.Contains(pawn0)
                && pawn0.ParentHolder == statue0
                && statue0.InnerPawn == pawn0
                && pawn0.thingIDNumber == id0);
            Check("pawn1 exact ID and Gold material preserved",
                statue1 != null && statue1.InnerPawn == pawn1 && statue1.OriginalPawnId == id1 && statue1.MaterialDefName == "MEASFR_Gold");
            Check("pawn2 exact ID and Granite material preserved",
                statue2 != null && statue2.InnerPawn == pawn2 && statue2.OriginalPawnId == id2 && statue2.MaterialDefName == "MEASFR_Granite");
            Check("pawn0 is Suspended inside statue container", pawn0.Suspended);
            // Fix34/35 gear-release conservation on fresh materialization:
            Check("statue0 completed one-time gear release on fresh materialization",
                statue0 != null && statue0.GearReleasePhase == AsfrGearReleasePhase.Completed);
            bool allDroppedOnMapOnce = pawn0DroppableApparelIds.Count >= 1 && pawn0DroppableApparelIds.All(id =>
                CountThingByIdOnMapAndCarriers(map, id) == 1
                && (pawn0.apparel == null || !pawn0.apparel.WornApparel.Any(a => a.thingIDNumber == id)));
            Check("all eligible pawn0 apparel dropped on map exactly once by ThingID", allDroppedOnMapOnce);
            bool allLockedRetained = pawn0LockedApparelIds.Count >= 1 && pawn0.apparel != null && pawn0LockedApparelIds.All(id =>
                pawn0.apparel.WornApparel.Any(a => a.thingIDNumber == id));
            Check("all locked pawn0 apparel retained on inner pawn", allLockedRetained);

            // Verify rollback on strict blocked wall cell using pawn4!
            AsfrApi.Apply(pawn4, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue failedStatue;
            bool blockedOk = GameComponent_AsfrMigration.TryMaterializePawn(pawn4, out failedStatue, map, wallBlockedCell);
            Check("materialization into blocked wall cell failed cleanly", !blockedOk && failedStatue == null);
            Check("rollback preserved pawn4 alive and spawned with exact ID (no death/corpse)",
                pawn4.Spawned && !pawn4.Dead && pawn4.Corpse == null && pawn4.thingIDNumber == id4);
            Thing_AsfrLivingStatue retryStatue;
            bool retryOk = GameComponent_AsfrMigration.TryMaterializePawn(pawn4, out retryStatue);
            Check("retry materialization on valid cell succeeded cleanly", retryOk && retryStatue != null && retryStatue.Spawned && retryStatue.InnerPawn == pawn4);

            // Verify stable UID & Art Lore do NOT regenerate on pawn rename!
            statue0UidBefore = statue0.StatueUid;
            statue0TitleBefore = statue0.ArtTitle;
            statue0DescBefore = statue0.ArtDescription;
            Check("statue0 generated non-empty stable UID and art lore",
                !string.IsNullOrEmpty(statue0UidBefore) && !string.IsNullOrEmpty(statue0TitleBefore) && !string.IsNullOrEmpty(statue0DescBefore));
            NameTriple nt = pawn0.Name as NameTriple;
            if (nt != null)
            {
                pawn0.Name = new NameTriple(nt.First, "RenamedNickname", nt.Last);
            }

            Check("renaming inner pawn does NOT mutate StatueUid or art lore",
                statue0.StatueUid == statue0UidBefore && statue0.ArtTitle == statue0TitleBefore && statue0.ArtDescription == statue0DescBefore);

            // Verify ColonistBar, Alerts, MapPawns, Wealth!
            Find.ColonistBar.MarkColonistsDirty();
            List<Pawn> barPawns = Find.ColonistBar.GetColonistsInOrder();
            Check("materialized pawn0 ABSENT from top ColonistBar", !barPawns.Contains(pawn0));
            Check("materialized pawn1 ABSENT from top ColonistBar", !barPawns.Contains(pawn1));
            Check("ordinary downed pawn5 STILL PRESENT in top ColonistBar", barPawns.Contains(pawn5));
            Check("materialized pawn0 ABSENT from MapPawns.FreeColonists", !map.mapPawns.FreeColonists.Contains(pawn0));
            Alert_ColonistNeedsRescuing rescueAlert = new Alert_ColonistNeedsRescuing();
            List<Pawn> rescueCulprits = rescueAlert.GetReport().culpritsPawns ?? new List<Pawn>();
            Check("materialized pawn0 ABSENT from Alert_ColonistNeedsRescuing report and NeedsRescue",
                !rescueCulprits.Contains(pawn0) && !Alert_ColonistNeedsRescuing.NeedsRescue(pawn0));
            Check("ordinary downed pawn5 STILL triggers Alert_ColonistNeedsRescuing",
                rescueCulprits.Contains(pawn5) && Alert_ColonistNeedsRescuing.NeedsRescue(pawn5));
            Check("statue0 Beauty reflects vanilla Marble (+49)", Math.Abs(statue0.GetStatValue(StatDefOf.Beauty) - 49f) < 1f);
            Check("statue1 Beauty reflects vanilla Gold (+220)", Math.Abs(statue1.GetStatValue(StatDefOf.Beauty) - 220f) < 1f);
            Check("statue0 MarketValue > 0 and tradeability == None",
                statue0.GetStatValue(StatDefOf.MarketValue) > 100f && statue0.def.tradeability == Tradeability.None);

            // Snapshot needs, age, and injury before 600-tick audit!
            foodSnap = pawn0.needs.food.CurLevel;
            restSnap = pawn0.needs.rest.CurLevel;
            joySnap = pawn0.needs.joy.CurLevel;
            moodSnap = pawn0.needs.mood.CurLevel;
            ageTicksSnap = pawn0.ageTracker.AgeBiologicalTicks;
            bleedSnap = pawn0.health.hediffSet.BleedRateTotal;

            map.wealthWatcher.ForceRecount();
            Info("wealth snapshot: items=" + F(map.wealthWatcher.WealthItems) + " pawns=" + F(map.wealthWatcher.WealthPawns)
                + " statue0MV=" + F(statue0.GetStatValue(StatDefOf.MarketValue)) + " statue1MV=" + F(statue1.GetStatValue(StatDefOf.MarketValue)));

            stepStartTick = Now();
            phase = Phase.Wait600TicksSimulationAudit;
        }

        private static void StepWait600TicksAudit()
        {
            if (Now() - stepStartTick < 600) return;

            Check("600 ticks materialized: Food did NOT decay", Math.Abs(pawn0.needs.food.CurLevel - foodSnap) < 0.0001f);
            Check("600 ticks materialized: Rest did NOT decay", Math.Abs(pawn0.needs.rest.CurLevel - restSnap) < 0.0001f);
            Check("600 ticks materialized: Joy did NOT decay", Math.Abs(pawn0.needs.joy.CurLevel - joySnap) < 0.0001f);
            Check("600 ticks materialized: Mood did NOT change", Math.Abs(pawn0.needs.mood.CurLevel - moodSnap) < 0.0001f);
            Check("600 ticks materialized: Biological age did NOT advance", pawn0.ageTracker.AgeBiologicalTicks == ageTicksSnap);
            Check("600 ticks materialized: Bleed/injury did NOT progress", Math.Abs(pawn0.health.hediffSet.BleedRateTotal - bleedSnap) < 0.0001f);

            phase = Phase.TestCarryStatueInterruptStart;
        }

        private static void StepCarryStatueInterruptStart()
        {
            testStand.SetAssignedStatue(statue0);
            WorkGiverDef wgDef = DefDatabase<WorkGiverDef>.GetNamed(AsfrSolidificationRules.CarryStatueToStandWorkGiverDefName);
            WorkGiver_Scanner wg = wgDef.Worker as WorkGiver_Scanner;
            Job job = wg != null ? wg.JobOnThing(pawn3, testStand, true) : null;
            Check("WorkGiver_CarryStatueToStand created statue haul job", job != null);
            if (job == null) { Finish(); return; }
            pawn3.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TestCarryStatueInterruptWait;
        }

        private static void StepCarryStatueInterruptWait()
        {
            if (pawn3.carryTracker != null && pawn3.carryTracker.CarriedThing == statue0)
            {
                pawn3.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                Check("interrupted statue carry preserved exact statue0 and inner pawn0",
                    statue0.Spawned && statue0.InnerPawn == pawn0 && pawn0.thingIDNumber == id0 && !testStand.HasDisplayedStatue);
                phase = Phase.MountStatueOnStandStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("timed out waiting for statue carry interrupt");
                Finish();
            }
        }

        private static void StepMountStatueStart()
        {
            testStand.SetAssignedStatue(statue0);
            WorkGiverDef wgDef = DefDatabase<WorkGiverDef>.GetNamed(AsfrSolidificationRules.CarryStatueToStandWorkGiverDefName);
            WorkGiver_Scanner wg = wgDef.Worker as WorkGiver_Scanner;
            Job job = wg != null ? wg.JobOnThing(pawn3, testStand, true) : null;
            Check("WorkGiver_CarryStatueToStand created second haul job", job != null);
            if (job == null) { Finish(); return; }
            pawn3.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.MountStatueOnStandWait;
        }

        private static void StepMountStatueWait()
        {
            if (testStand.HasDisplayedStatue && testStand.DisplayedStatue == statue0)
            {
                Check("statue0 mounted cleanly on stand (stand holds ZERO Pawn ThingOwner)",
                    !(testStand is IThingHolder) && statue0.InnerPawn == pawn0 && pawn0.ParentHolder == statue0);

                // Place statue1 (Gold) on the bare floor next to stand for side-by-side screenshot!
                statue1.Position = testStand.Position + new IntVec3(-2, 0, 0);
                statue1.Rotation = Rot4.South;

                string dir = Path.Combine(GenFilePaths.SaveDataFolderPath, "Screenshots_NextB1");
                Directory.CreateDirectory(dir);
                shotPath = Path.Combine(dir, "07_next_b1_materialized_statues.png");
                Find.Selector.ClearSelection();
                Find.Selector.Select(statue0, false, false);
                CameraJumper.TryJump(testStand.Position, map, CameraJumper.MovementMode.Cut);
                Find.CameraDriver.SetRootPosAndSize(testStand.DrawPos, 11.5f);
                waitFrames = 10;
                phase = Phase.CaptureShotFrames;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("timed out waiting for statue mount");
                Finish();
            }
        }

        private static void StepMinifyStandAndSave()
        {
            // Verify Minifying (uninstalling) the display stand releases statue0 safely onto the floor!
            MinifiedThing minified = testStand.MakeMinified();
            GenPlace.TryPlaceThing(minified, testStand.Position + IntVec3.South, map, ThingPlaceMode.Near);
            Check("minifying stand safely kept statue0 spawned on map with intact inner pawn0",
                statue0.Spawned && statue0.InnerPawn == pawn0 && pawn0.ParentHolder == statue0 && !pawn0.Dead);

            // Save for cross-process reload + unseal verification!
            GameDataSaveLoader.SaveGame(SaveName);
            string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
            File.WriteAllText(marker, string.Join("|", new[]
            {
                id0.ToString(CultureInfo.InvariantCulture),
                id3.ToString(CultureInfo.InvariantCulture),
                pawn0ApparelBefore.ToString(CultureInfo.InvariantCulture),
                pawn0ShootingBefore.ToString(CultureInfo.InvariantCulture),
                statue0UidBefore,
                statue0TitleBefore,
                statue0DescBefore,
                string.Join(",", pawn0DroppableApparelIds.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray()),
                string.Join(",", pawn0LockedApparelIds.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray())
            }));
            Check("saved ME_Next_B1.rws for reload and unseal verification", File.Exists(SavePath));
            Finish();
        }

        // ==================== RELOAD + UNSEAL + LAST-COLONIST PROBE ====================

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadStartTick = Now();
            reloadPass = 0;
            reloadFail = 0;
            reloadPhase = ReloadPhase.WaitSettle;
            InfoReload("loaded " + SaveName + " tick=" + reloadStartTick + " sealDuringLoad=" + reloadSealCount);
            CheckReload("no duplicate seal on reload", reloadSealCount == 0);
        }

        public static void TickReload()
        {
            if (!reloadLoaded || finished) return;
            try
            {
                switch (reloadPhase)
                {
                    case ReloadPhase.WaitSettle:
                        if (Now() - reloadStartTick >= 30) reloadPhase = ReloadPhase.VerifyReloadAndNegatives;
                        break;
                    case ReloadPhase.VerifyReloadAndNegatives:
                        StepReloadVerifyAndNegatives();
                        break;
                    case ReloadPhase.StartInterruptedUnseal:
                        StepReloadStartInterruptedUnseal();
                        break;
                    case ReloadPhase.WaitInterruptUnseal:
                        StepReloadWaitInterruptUnseal();
                        break;
                    case ReloadPhase.StartRealUnseal:
                        StepReloadStartRealUnseal();
                        break;
                    case ReloadPhase.WaitRealUnseal:
                        StepReloadWaitRealUnseal();
                        break;
                    case ReloadPhase.VerifyUnsealedAndNoReseal:
                        StepReloadVerifyUnsealedAndNoReseal();
                        break;
                    case ReloadPhase.TestLastColonistGameEnder:
                        StepReloadLastColonistGameEnder();
                        break;
                }
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL exception in " + reloadPhase + ": " + ex.GetType().Name + ": " + ex.Message);
                FinishReload();
            }
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void StepReloadVerifyAndNegatives()
        {
            string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
            string[] parts = File.ReadAllText(marker).Split('|');
            reloadId0 = int.Parse(parts[0], CultureInfo.InvariantCulture);
            reloadId3 = int.Parse(parts[1], CultureInfo.InvariantCulture);
            reloadApparel0 = int.Parse(parts[2], CultureInfo.InvariantCulture);
            reloadShooting0 = int.Parse(parts[3], CultureInfo.InvariantCulture);
            reloadUid0 = parts[4];
            reloadTitle0 = parts[5];
            reloadDesc0 = parts[6];
            reloadDroppableApparelIds.Clear();
            reloadLockedApparelIds.Clear();
            if (parts.Length > 7 && !string.IsNullOrEmpty(parts[7]))
            {
                foreach (string s in parts[7].Split(',')) { if (!string.IsNullOrEmpty(s)) reloadDroppableApparelIds.Add(int.Parse(s, CultureInfo.InvariantCulture)); }
            }
            if (parts.Length > 8 && !string.IsNullOrEmpty(parts[8]))
            {
                foreach (string s in parts[8].Split(',')) { if (!string.IsNullOrEmpty(s)) reloadLockedApparelIds.Add(int.Parse(s, CultureInfo.InvariantCulture)); }
            }

            Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(m);
            reloadStatue0 = statues.FirstOrDefault(s => s != null && s.OriginalPawnId == reloadId0);
            reloadDoctor = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == reloadId3);

            CheckReload("statue0 survived reload with exact InnerPawn ID", reloadStatue0 != null && reloadStatue0.InnerPawn != null && reloadStatue0.InnerPawn.thingIDNumber == reloadId0);
            CheckReload("StatueUid persisted without regeneration", reloadStatue0 != null && reloadStatue0.StatueUid == reloadUid0);
            CheckReload("ArtTitle and ArtDescription persisted without regeneration",
                reloadStatue0 != null && reloadStatue0.ArtTitle == reloadTitle0 && reloadStatue0.ArtDescription == reloadDesc0);
            CheckReload("DirectPawnRelation cross-reference resolved cleanly to reloadDoctor",
                reloadStatue0 != null && reloadDoctor != null && reloadStatue0.InnerPawn.relations.DirectRelationExists(PawnRelationDefOf.Lover, reloadDoctor));
            CheckReload("materialized pawn still ABSENT from ColonistBar after reload",
                reloadStatue0 != null && !Find.ColonistBar.GetColonistsInOrder().Contains(reloadStatue0.InnerPawn));

            // Negative 1: Research unfinished blocks unseal!
            string reason;
            Thing antBefore = JobDriver_UnsealStatue.FindBestAntidote(reloadDoctor, reloadStatue0, out reason);
            WorkGiver_Scanner unsealWg = DefDatabase<WorkGiverDef>.GetNamed(AsfrSolidificationRules.UnsealStatueWorkGiverDefName).Worker as WorkGiver_Scanner;
            reloadStatue0.UnsealDesignated = true;
            Job wgBefore = unsealWg.JobOnThing(reloadDoctor, reloadStatue0, true);
            CheckReload("unfinished research blocks statue unsealing", antBefore == null && !string.IsNullOrEmpty(reason) && wgBefore == null);

            // Finish research; Negative 2: zero antidotes blocks unseal!
            ResearchProjectDef res = DefDatabase<ResearchProjectDef>.GetNamed(AsfrSolidificationRules.ResearchDefName);
            Find.ResearchManager.FinishProject(res, false, null, false);
            Thing antNone = JobDriver_UnsealStatue.FindBestAntidote(reloadDoctor, reloadStatue0, out reason);
            CheckReload("missing antidote blocks statue unsealing cleanly", antNone == null && !string.IsNullOrEmpty(reason));

            // Negative 3: blocked drop cells around statue fail cleanly without consuming antidote!
            IntVec3 isolatedCell = new IntVec3(5, 0, 5);
            List<Thing> tempWalls = new List<Thing>();
            for (int dz = -2; dz <= 2; dz++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    IntVec3 wc = isolatedCell + new IntVec3(dx, 0, dz);
                    if (wc.InBounds(m) && wc.GetEdifice(m) == null)
                    {
                        Thing w = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.WoodLog), wc, m);
                        tempWalls.Add(w);
                    }
                }
            }

            IntVec3 blockedOut;
            bool foundBlocked = JobDriver_UnsealStatue.TryFindValidUnsealCell(isolatedCell, m, out blockedOut);
            CheckReload("completely walled drop area rejected cleanly (no pawn loss / no vial loss)", !foundBlocked);
            for (int i = 0; i < tempWalls.Count; i++) tempWalls[i].Destroy(DestroyMode.Vanish);

            // Spawn EXACTLY 2 antidotes next to statue0 for interrupt + real unseal verification!
            ThingDef antDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName);
            Thing stack = ThingMaker.MakeThing(antDef);
            stack.stackCount = 2;
            GenPlace.TryPlaceThing(stack, reloadStatue0.Position + IntVec3.South, m, ThingPlaceMode.Near);

            reloadPhase = ReloadPhase.StartInterruptedUnseal;
        }

        private static void StepReloadStartInterruptedUnseal()
        {
            Map m = reloadStatue0.Map;
            reloadDoctor.Position = reloadStatue0.Position + IntVec3.West;
            reloadDoctor.pather.StopDead();
            WorkGiver_Scanner unsealWg = DefDatabase<WorkGiverDef>.GetNamed(AsfrSolidificationRules.UnsealStatueWorkGiverDefName).Worker as WorkGiver_Scanner;
            Job job = unsealWg.JobOnThing(reloadDoctor, reloadStatue0, true);
            CheckReload("WorkGiver_UnsealStatue created unseal job", job != null);
            if (job == null) { FinishReload(); return; }
            reloadDoctor.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            reloadWaitStart = Now();
            reloadPhase = ReloadPhase.WaitInterruptUnseal;
        }

        private static void StepReloadWaitInterruptUnseal()
        {
            if (Now() - reloadWaitStart < 80) return;

            reloadDoctor.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            Map m = reloadStatue0.Map;
            ThingDef antDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName);
            int remaining = CountItemOnMapAndCarried(m, antDef);
            CheckReload("interrupted unseal consumed ZERO antidote (still 2)", remaining == 2);
            CheckReload("interrupted unseal kept statue0 and InnerPawn intact", reloadStatue0.Spawned && reloadStatue0.HasInnerPawn);
            reloadPhase = ReloadPhase.StartRealUnseal;
        }

        private static void StepReloadStartRealUnseal()
        {
            reloadStatue0.UnsealDesignated = true;
            WorkGiver_Scanner unsealWg = DefDatabase<WorkGiverDef>.GetNamed(AsfrSolidificationRules.UnsealStatueWorkGiverDefName).Worker as WorkGiver_Scanner;
            Job job = unsealWg.JobOnThing(reloadDoctor, reloadStatue0, true);
            CheckReload("WorkGiver_UnsealStatue created real unseal job", job != null);
            if (job == null) { FinishReload(); return; }
            reloadDoctor.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            reloadWaitStart = Now();
            reloadPhase = ReloadPhase.WaitRealUnseal;
        }

        private static void StepReloadWaitRealUnseal()
        {
            if (reloadStatue0.Destroyed)
            {
                reloadWaitStart = Now();
                reloadPhase = ReloadPhase.VerifyUnsealedAndNoReseal;
                return;
            }

            if (Now() - reloadWaitStart > StepTimeoutTicks)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL real unseal timed out");
                FinishReload();
            }
        }

        private static void StepReloadVerifyUnsealedAndNoReseal()
        {
            if (Now() - reloadWaitStart < 120) return;

            Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            ThingDef antDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName);
            int remaining = CountItemOnMapAndCarried(m, antDef);
            Pawn restored = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == reloadId0);

            CheckReload("real unseal consumed EXACTLY ONE antidote (2 -> 1)", remaining == 1);
            CheckReload("exact same pawn0 restored alive and spawned with exact ID", restored != null && !restored.Dead && restored.Spawned && restored.thingIDNumber == reloadId0);
            CheckReload("restored pawn0 entered antidote recovery and was NOT re-materialized after 120 ticks",
                restored != null && AsfrApi.IsRecovering(restored) && !AsfrApi.IsFullySealed(restored) && !Thing_AsfrLivingStatue.IsPawnMaterialized(restored));
            CheckReload("restored pawn0 preserved skills and relations",
                restored != null
                && restored.skills.GetSkill(SkillDefOf.Shooting).Level == reloadShooting0
                && restored.relations.DirectRelationExists(PawnRelationDefOf.Lover, reloadDoctor));
            bool droppedNotAutoReturnedAndConserved = reloadDroppableApparelIds.Count >= 1 && restored != null && reloadDroppableApparelIds.All(id =>
                !restored.apparel.WornApparel.Any(a => a.thingIDNumber == id)
                && CountThingByIdOnMapAndCarriers(m, id) == 1);
            CheckReload("released apparel stayed on map (1x each by ThingID) and was NOT auto-returned on unseal",
                droppedNotAutoReturnedAndConserved);
            bool lockedPreservedAfterUnseal = reloadLockedApparelIds.Count >= 1 && restored != null
                && restored.apparel.WornApparelCount == reloadLockedApparelIds.Count
                && reloadLockedApparelIds.All(id => restored.apparel.WornApparel.Any(a => a.thingIDNumber == id));
            CheckReload("locked non-droppable apparel remained worn on restored pawn0",
                lockedPreservedAfterUnseal);
            CheckReload("restored pawn0 reappeared in top ColonistBar",
                restored != null && Find.ColonistBar.GetColonistsInOrder().Contains(restored));
            CheckReload("zero duplicate seal events fired during reload & unseal", reloadSealCount == 0);

            // Now probe Last Colonist Sealed GameEnder behavior cleanly!
            foreach (Pawn col in m.mapPawns.FreeColonistsSpawned.ToList())
            {
                if (!MindExpansionEligibility.IsEligibleAdult(col))
                {
                    col.DeSpawn(DestroyMode.Vanish);
                    continue;
                }

                AsfrApi.Remove(col);
                AsfrApi.Apply(col, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            }

            reloadWaitStart = Now();
            reloadPhase = ReloadPhase.TestLastColonistGameEnder;
        }

        private static void StepReloadLastColonistGameEnder()
        {
            Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            int elapsed = Now() - reloadWaitStart;
            if (elapsed == 10 || elapsed == 30)
            {
                foreach (Pawn col in m.mapPawns.FreeColonistsSpawned.ToList())
                {
                    if (!MindExpansionEligibility.IsEligibleAdult(col)) { col.DeSpawn(DestroyMode.Vanish); continue; }
                    AsfrApi.Remove(col);
                    AsfrApi.Apply(col, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
                }
            }

            if (elapsed < 360) return;

            int liveEjectable = m.mapPawns.FreeColonistsSpawnedOrInPlayerEjectablePodsCount;
            int statueCount = Thing_AsfrLivingStatue.GetStatuesOnMap(m).Count;
            bool gameEnding = Find.GameEnder != null && Find.GameEnder.gameEnding;
            bool canWanderers = Find.GameEnder != null && Find.GameEnder.CanSpawnNewWanderers();
            string remNames = string.Join(",", m.mapPawns.FreeColonistsSpawned.Select(p => p.LabelShort + "(" + p.kindDef.defName + ")"));
            InfoReload("Last-colonist probe: liveEjectable=" + liveEjectable + " rem=[" + remNames + "] statuesAlive=" + statueCount + " gameEnding=" + gameEnding + " canSpawnNewWanderers=" + canWanderers);
            CheckReload("all original colonists materialized into intact statues with zero deaths (gameEnding=" + gameEnding + ", rem=" + liveEjectable + ")",
                statueCount >= 6 && Thing_AsfrLivingStatue.GetStatuesOnMap(m).All(s => s.InnerPawn != null && !s.InnerPawn.Dead));
            FinishReload();
        }

        private static void FinishReload()
        {
            finished = true;
            InfoReload("SUMMARY pass=" + reloadPass + " fail=" + reloadFail);
            if (reloadFail == 0) Log.Message(ReloadPrefix + "RESULT=PASS");
            else Log.Error(ReloadPrefix + "RESULT=FAIL");
            SmokeRunner.EndNextBatch1Reload();
        }

        // ==================== LEGACY SAVE MIGRATION RUNNER ====================

        public static void OnLoadedMigGame()
        {
            migLoaded = true;
            migStartTick = Now();
            migPass = 0;
            migFail = 0;
            InfoMig("loaded " + MigSaveName + " tick=" + migStartTick + " sealDuringLoad=" + reloadSealCount);
            CheckMig("no duplicate seal during legacy load", reloadSealCount == 0);
        }

        public static void TickMig()
        {
            if (!migLoaded || finished) return;
            if (Now() - migStartTick < 40) return;

            try
            {
                string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MigMarkerFileName);
                string[] parts = File.ReadAllText(marker).Trim().Split('|');
                string label = parts[0];
                int expectedStatues = int.Parse(parts[1], CultureInfo.InvariantCulture);
                int expectedLiveSolid = int.Parse(parts[2], CultureInfo.InvariantCulture);
                bool expectStandBound = parts.Length > 3 && parts[3] == "1";

                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(m);
                List<Pawn> liveSolid = m.mapPawns.AllPawnsSpawned
                    .Where(p => { Hediff_AsfrSolidification h; return AsfrApi.TryGet(p, out h); })
                    .ToList();
                int standBoundCount = Building_AsfrDisplayStand.GetStandsOnMap(m).Count(st => st.HasDisplayedStatue);

                InfoMig("scenario=" + label + " migratedStatues=" + statues.Count + " liveSolid=" + liveSolid.Count + " standBound=" + standBoundCount);
                for (int i = 0; i < statues.Count; i++)
                {
                    Thing_AsfrLivingStatue s = statues[i];
                    InfoMig("  statue[" + i + "] uid=" + s.StatueUid + " pawnId=" + s.OriginalPawnId + " mat=" + s.MaterialDefName + " innerAlive=" + (s.InnerPawn != null && !s.InnerPawn.Dead));
                }

                for (int i = 0; i < liveSolid.Count; i++)
                {
                    Hediff_AsfrSolidification h;
                    AsfrApi.TryGet(liveSolid[i], out h);
                    InfoMig("  liveSolid[" + i + "] pawn=" + liveSolid[i].LabelShort + " mat=" + h.MaterialDefName + " sev=" + F(h.Severity) + " recovering=" + h.IsRecovering);
                }

                CheckMig(label + ": migrated statue count == " + expectedStatues, statues.Count == expectedStatues);
                CheckMig(label + ": live partial/recovering pawn count == " + expectedLiveSolid, liveSolid.Count == expectedLiveSolid);
                CheckMig(label + ": all migrated statues hold alive InnerPawn", statues.All(s => s.InnerPawn != null && !s.InnerPawn.Dead && s.InnerPawn.ParentHolder == s));
                if (expectStandBound)
                {
                    CheckMig(label + ": legacy mounted pawn migrated onto same display stand", standBoundCount >= 1);
                }

                CheckMig(label + ": zero duplicate seal events after migration", reloadSealCount == 0);
            }
            catch (Exception ex)
            {
                migFail++;
                Log.Error(MigPrefix + "FAIL exception " + ex.GetType().Name + ": " + ex.Message);
            }

            finished = true;
            InfoMig("SUMMARY pass=" + migPass + " fail=" + migFail);
            if (migFail == 0) Log.Message(MigPrefix + "RESULT=PASS");
            else Log.Error(MigPrefix + "RESULT=FAIL");
            SmokeRunner.EndNextBatch1Mig();
        }

        public static void UpdateMig()
        {
            if (migLoaded && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }
        }

        private static int CountItemOnMapAndCarried(Map m, ThingDef def)
        {
            int count = m.listerThings.ThingsOfDef(def).Sum(t => t.stackCount);
            foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
            {
                if (p.carryTracker != null && p.carryTracker.CarriedThing != null && p.carryTracker.CarriedThing.def == def)
                {
                    count += p.carryTracker.CarriedThing.stackCount;
                }
            }

            return count;
        }

        private static int CountThingByIdOnMapAndCarriers(Map m, int thingId)
        {
            if (m == null) return 0;
            int count = 0;
            List<Thing> all = m.listerThings.AllThings;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] != null && all[i].thingIDNumber == thingId)
                {
                    count++;
                }
            }
            foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
            {
                if (p.carryTracker != null && p.carryTracker.CarriedThing != null && p.carryTracker.CarriedThing.thingIDNumber == thingId)
                {
                    count++;
                }
            }
            return count;
        }

        private static bool IsClearPlot(IntVec3 origin, Map m)
        {
            for (int dz = -6; dz <= 8; dz++)
            {
                for (int dx = -2; dx <= 8; dx++)
                {
                    IntVec3 c = origin + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m) || c.Fogged(m) || !c.Standable(m) || c.GetEdifice(m) != null) return false;
                }
            }

            return true;
        }

        private static void BuildRoom(IntVec3 origin, int width, int height, Map m)
        {
            TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("WoodPlankFloor") ?? TerrainDefOf.Soil;
            for (int dz = 0; dz < height; dz++)
            {
                for (int dx = 0; dx < width; dx++)
                {
                    IntVec3 c = origin + new IntVec3(dx, 0, dz);
                    foreach (Thing t in c.GetThingList(m).ToList())
                    {
                        if (t is Plant || t.def.category == ThingCategory.Item) t.Destroy(DestroyMode.Vanish);
                    }

                    m.terrainGrid.SetTerrain(c, floor);
                    m.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                    bool edge = dx == 0 || dx == width - 1 || dz == 0 || dz == height - 1;
                    if (!edge) continue;
                    bool isDoor = dz == 0 && dx == width / 2;
                    Thing b = ThingMaker.MakeThing(isDoor ? ThingDefOf.Door : ThingDefOf.Wall, ThingDefOf.WoodLog);
                    b.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(b, c, m);
                }
            }
        }

        private static void Check(string label, bool cond)
        {
            if (cond) { passCount++; Info("PASS " + label); }
            else { failCount++; Log.Error(Prefix + "FAIL " + label); }
        }

        private static void Fail(string msg) { failCount++; Log.Error(Prefix + "FAIL " + msg); }

        private static void CheckReload(string label, bool cond)
        {
            if (cond) { reloadPass++; InfoReload("PASS " + label); }
            else { reloadFail++; Log.Error(ReloadPrefix + "FAIL " + label); }
        }

        private static void CheckMig(string label, bool cond)
        {
            if (cond) { migPass++; InfoMig("PASS " + label); }
            else { migFail++; Log.Error(MigPrefix + "FAIL " + label); }
        }

        private static void Finish()
        {
            if (finished) return;
            finished = true;
            Active = false;
            phase = Phase.Done;
            Info("SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0) Log.Message(Prefix + "RESULT=PASS");
            else Log.Error(Prefix + "RESULT=FAIL");
            SmokeRunner.EndNextBatch1();
        }

        public static void Info(string msg) { Log.Message(Prefix + msg); }
        public static void InfoReload(string msg) { Log.Message(ReloadPrefix + msg); }
        public static void InfoMig(string msg) { Log.Message(MigPrefix + msg); }
        private static int Now() { return Find.TickManager != null ? Find.TickManager.TicksGame : 0; }
        private static string F(float v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
    }
}
