using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// Next Batch 4 verification suite:
    /// 1. Reversible off-map custody round-trip via WorldComponent_AsfrCustody (IThingHolder):
    ///    - Transport interrupt rollback (TransitGateHook) -> stays intact on map, 0 ledger drift.
    ///    - Off-map departure -> Save -> Exit -> Cold Reload #1 -> sole ownership preserved, NOT in WorldPawns.
    ///    - WorldPawnGC.RunGC() + temporary WorldObject destruction -> custody statue & InnerPawn immune.
    ///    - Destination map loss fallback (preferredMap=null) -> returns exact same statue to home map.
    ///    - Duplicate return attempt -> cleanly rejected, 0 duplication.
    ///    - Real JobDriver_UnsealStatue on returned statue -> exact original Pawn restored with Cut scar & Lover relation.
    ///    - Save -> Exit -> Cold Reload #2 -> repeated cold reload stability.
    /// 2. Capture visual regression screenshots under the isolated save directory.
    ///    - 08_next_b4_visual_matrix.png (4 facings S/E/N/W, Marble & Gold, DisplayStand, hair/beard/glasses, apparel,
    ///      early 25% & late 80% live, bedridden live, carried live, ordinary wounded control with ColonistBar & rescue alert).
    ///    - 09_next_b4_infocard_and_unseal.png (returned statue unsealing + read-only Dialog_InfoCard on statue InnerPawn + apparel swap).
    ///    - 10_next_b4_post_reload2.png (post 2nd cold reload visual consistency check).
    /// </summary>
    public static class AsfrNextBatch4Runner
    {
        public const string Prefix = "[ASFR-NextB4] ";
        public const string ReloadPrefix = "[ASFR-NextB4Reload] ";
        public const string Reload2Prefix = "[ASFR-NextB4Reload2] ";
        public const string SaveName = "ME_Next_B4";
        public const string MarkerFileName = "ME_Next_B4.marker";
        public const string Save2Name = "ME_Next_B4_R2";
        public const string Marker2FileName = "ME_Next_B4_R2.marker";

        // Each process must produce a fresh image. Never count an archived PNG as a pass.
        private static readonly string ScreenshotDir = Path.Combine(
            GenFilePaths.SaveDataFolderPath, "ASFR-Screenshots", Guid.NewGuid().ToString("N"));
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
        private static IntVec3 showcaseCenter;

        private static Pawn doctorPawn, carrierPawn, woundedControl;
        private static Pawn earlyLive, lateLive, bedLive, carriedLive;
        private static Pawn sSouthPawn, sEastPawn, sNorthPawn, sWestPawn, custodyPawn;
        private static Building_AsfrDisplayStand standSouth;
        private static Building_Bed showcaseBed;
        private static Thing_AsfrLivingStatue statueSouth, statueEast, statueNorth, statueWest, custodyStatue;

        private static bool pendingShot1;
        private static int shot1FramesLeft;

        // Reload 1 state
        private static bool reloadArmed;
        private static bool reloadLoaded;
        private static int reloadSealCount;
        private static int reloadStartTick;
        private static int reloadPass;
        private static int reloadFail;
        private static R1Phase r1Phase;
        private static string r1CustodyUid;
        private static int r1CustodyPawnId, r1DoctorId, r1EarlyId, r1WoundedId;
        private static string r1SouthUid, r1EastUid, r1NorthUid, r1WestUid;
        private static Thing_AsfrLivingStatue r1ReturnedStatue;
        private static Pawn r1Doctor, r1CustodyPawn;
        private static int r1WaitStart;
        private static bool pendingShot2;
        private static int shot2FramesLeft;
        private static Dialog_InfoCard r1InfoDialog;
        // Wound baseline recorded at creation (live) and carried via the marker file (reload);
        // -1 means a legacy marker without baseline fields.
        private static int custodyCutBaselineCount = -1;
        private static float custodyCutBaselineSeverity = -1f;
        private static int r1CutBaselineCount = -1;
        private static float r1CutBaselineSeverity = -1f;
        // Bounded unseal-order retry state (Reload #1).
        private const int R1UnsealMaxAttempts = 4;
        private const int R1UnsealRetryGraceTicks = 160;
        private static Thing r1Vial;
        private static int r1UnsealAttempts;
        private static int r1UnsealAttemptStartTick;
        private static int r1UnsealLastDiagTick;
        private static bool r1SawUnsealJob;
        private static bool r1UnsealOrderChecked;

        // Reload 2 state
        private static bool reload2Loaded;
        private static int reload2StartTick;
        private static int reload2Pass;
        private static int reload2Fail;
        private static bool pendingShot3;
        private static int shot3FramesLeft;

        private enum Phase
        {
            SetupVisualAndCustody,
            WaitMaterializationsAndPosition,
            WaitShot1,
            DepartCustodyAndSave,
            Done
        }

        private enum R1Phase
        {
            WaitSettle,
            VerifyCustodyAndReturn,
            UnsealReturnedWait,
            WaitShot2,
            SaveReload2,
            Done
        }

        public static string SavePath { get { return GenFilePaths.FilePathForSavedGame(SaveName); } }
        public static string Save2Path { get { return GenFilePaths.FilePathForSavedGame(Save2Name); } }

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
                if (!SmokeRunner.Enabled || !SmokeRunner.NextBatch4ReloadEnabled || !SmokeRunner.IsSandboxSavePathForVisual())
                {
                    return false;
                }

                return File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName)) && File.Exists(SavePath);
            }
            catch { return false; }
        }

        public static bool CanAutoLoadReload2Save()
        {
            try
            {
                if (!SmokeRunner.Enabled || !SmokeRunner.NextBatch4Reload2Enabled || !SmokeRunner.IsSandboxSavePathForVisual())
                {
                    return false;
                }

                return File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, Marker2FileName)) && File.Exists(Save2Path);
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
            phase = Phase.SetupVisualAndCustody;
            SetTransitGate(null);
            Info("begin Next Batch 4 off-map reversible custody & visual regression suite");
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
                    case Phase.SetupVisualAndCustody: StepSetupVisualAndCustody(); break;
                    case Phase.WaitMaterializationsAndPosition: StepWaitMaterializationsAndPosition(); break;
                    case Phase.DepartCustodyAndSave: StepDepartCustodyAndSave(); break;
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
            if (!Active || finished) return;
            if (pendingShot1)
            {
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                if (shot1FramesLeft == 30)
                {
                    CaptureScreenshot("08_next_b4_visual_matrix.png");
                }

                string s1Path = Path.Combine(ScreenshotDir, "08_next_b4_visual_matrix.png");
                if (shot1FramesLeft > 0 && (shot1FramesLeft >= 30 || !File.Exists(s1Path)))
                {
                    shot1FramesLeft--;
                    return;
                }

                pendingShot1 = false;
                Check("captured visual regression screenshot 08_next_b4_visual_matrix.png", File.Exists(s1Path));
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                phase = Phase.DepartCustodyAndSave;
                return;
            }

            if (Find.TickManager != null && phase != Phase.WaitShot1)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void StepSetupVisualAndCustody()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null || Now() < 25) return;

            // Advance to midday 12:00 for crisp, bright visual screenshots
            int curHour = GenLocalDate.HourOfDay(map);
            if (curHour < 10 || curHour > 15)
            {
                int deltaH = ((12 - curHour) + 24) % 24;
                Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + deltaH * 2500);
            }

            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 25, c => IsClearBox(c, map, 12, 10), out showcaseCenter))
            {
                showcaseCenter = map.Center;
            }

            // Lay clean Marble tiles under the showcase courtyard for crisp contrast
            TerrainDef marbleTile = DefDatabase<TerrainDef>.GetNamed("TileMarble");
            for (int dz = -4; dz <= 4; dz++)
                for (int dx = -6; dx <= 6; dx++)
                {
                    IntVec3 c = showcaseCenter + new IntVec3(dx, 0, dz);
                    if (c.InBounds(map))
                    {
                        foreach (Thing t in c.GetThingList(map).ToList())
                        {
                            if (t is Plant || t.def.category == ThingCategory.Item) t.Destroy(DestroyMode.Vanish);
                        }

                        map.roofGrid.SetRoof(c, null);
                        map.terrainGrid.SetTerrain(c, marbleTile);
                    }
                }

            List<Pawn> existing = map.mapPawns.FreeColonistsSpawned
                .Where(p => MindExpansionEligibility.IsEligibleAdult(p) && !p.Dead && !p.Downed)
                .ToList();
            while (existing.Count < 12)
            {
                existing.Add(SpawnAdult(showcaseCenter + new IntVec3(0, 0, -3)));
            }

            doctorPawn = existing[0];
            carrierPawn = existing[1];
            woundedControl = existing[2];
            earlyLive = existing[3];
            lateLive = existing[4];
            bedLive = existing[5];
            carriedLive = existing[6];
            sSouthPawn = existing[7];
            sEastPawn = existing[8];
            sNorthPawn = existing[9];
            sWestPawn = existing[10];
            custodyPawn = existing[11];

            doctorPawn.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
            doctorPawn.workSettings.SetPriority(WorkTypeDefOf.Doctor, 1);
            doctorPawn.skills.GetSkill(SkillDefOf.Medicine).Level = 12;

            // Equip distinct hair, beard, hat, and jacket across visual subjects!
            StylePawn(sSouthPawn, true, "Apparel_CowboyHat", "Apparel_Jacket");
            StylePawn(sEastPawn, false, "Apparel_SimpleHelmet", "Apparel_FlakVest");
            StylePawn(sNorthPawn, false, null, "Apparel_Duster");
            StylePawn(sWestPawn, true, "Apparel_Tuque", "Apparel_Parka");
            StylePawn(earlyLive, false, null, "Apparel_Jacket");
            StylePawn(lateLive, true, "Apparel_CowboyHat", "Apparel_Duster");

            // Give custodyPawn a permanent old Cut scar + Lover relation with doctorPawn!
            BodyPartRecord torso = custodyPawn.RaceProps.body.corePart;
            DamageInfo cutDinfo = new DamageInfo(DamageDefOf.Cut, 3f, 0f, -1f, null, torso);
            custodyPawn.TakeDamage(cutDinfo);
            // Baseline for the post-unseal wound assertion: one 3f Cut TakeDamage is NOT
            // deterministic in count/severity (vanilla splits it across body parts and apparel
            // armor can shave it; observed 3 Cuts on a fresh save vs 2 on an older one), so
            // record what actually landed and assert preservation against that, never a
            // hardcoded count/severity.
            List<Hediff> landedCuts = custodyPawn.health.hediffSet.hediffs
                .Where(h => h != null && h.def == HediffDefOf.Cut).ToList();
            custodyCutBaselineCount = landedCuts.Count;
            custodyCutBaselineSeverity = landedCuts.Sum(h => h.Severity);
            Info("custody wound baseline after Cut TakeDamage: cuts=" + custodyCutBaselineCount
                + " totalSeverity=" + custodyCutBaselineSeverity.ToString("F3", CultureInfo.InvariantCulture)
                + " [" + string.Join(",", landedCuts.Select(h => h.def.defName + ":"
                    + h.Severity.ToString("F3", CultureInfo.InvariantCulture)).ToArray()) + "]");
            Check("custody pawn actually carries Cut wound(s) before sealing (baseline for post-unseal assertion)",
                custodyCutBaselineCount >= 1 && custodyCutBaselineSeverity > 0f);
            custodyPawn.relations.AddDirectRelation(PawnRelationDefOf.Lover, doctorPawn);

            // Spawn DisplayStand for statueSouth and Bed for bedLive
            IntVec3 standPos = showcaseCenter + new IntVec3(-4, 0, 2);
            standSouth = GenSpawn.Spawn(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.DisplayStandDefName), DefDatabase<ThingDef>.GetNamed("BlocksMarble")), standPos, map) as Building_AsfrDisplayStand;
            standSouth.SetFaction(Faction.OfPlayer);
            standSouth.Rotation = Rot4.South;

            IntVec3 bedPos = showcaseCenter + new IntVec3(-2, 0, -2);
            showcaseBed = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog), bedPos, map) as Building_Bed;
            showcaseBed.SetFaction(Faction.OfPlayer);
            showcaseBed.Medical = true;

            // Place pawns neatly in the courtyard
            PlaceQuiet(sSouthPawn, standPos, Rot4.South);
            PlaceQuiet(sEastPawn, showcaseCenter + new IntVec3(-2, 0, 2), Rot4.East);
            PlaceQuiet(sNorthPawn, showcaseCenter + new IntVec3(0, 0, 2), Rot4.North);
            PlaceQuiet(sWestPawn, showcaseCenter + new IntVec3(2, 0, 2), Rot4.West);
            PlaceQuiet(custodyPawn, showcaseCenter + new IntVec3(4, 0, 2), Rot4.South);

            PlaceQuiet(earlyLive, showcaseCenter + new IntVec3(-4, 0, 0), Rot4.South);
            PlaceQuiet(lateLive, showcaseCenter + new IntVec3(-2, 0, 0), Rot4.South);
            PlaceQuiet(doctorPawn, showcaseCenter + new IntVec3(4, 0, 0), Rot4.South);
            PlaceQuiet(woundedControl, showcaseCenter + new IntVec3(2, 0, -2), Rot4.South);

            // Apply ASFR states:
            // Live pre-100% controls (MUST stay Pawns on map & in ColonistBar!)
            AsfrApi.Apply(earlyLive, "MEASFR_Marble", 0.25f, AsfrSolidificationRules.SourceCatalystKey, true);
            AsfrApi.Apply(lateLive, "MEASFR_Gold", 0.80f, AsfrSolidificationRules.SourceCatalystKey, true);
            AsfrApi.Apply(bedLive, "MEASFR_Granite", 0.55f, AsfrSolidificationRules.SourceCatalystKey, true);
            AsfrApi.Apply(carriedLive, "MEASFR_Marble", 0.75f, AsfrSolidificationRules.SourceCatalystKey, true);

            // Put bedLive in bed
            bedLive.Position = showcaseBed.Position;
            bedLive.pather.StopDead();
            Job layJob = JobMaker.MakeJob(JobDefOf.LayDown, showcaseBed);
            layJob.forceSleep = true;
            bedLive.jobs.StartJob(layJob, JobCondition.InterruptForced, null, false, true);
            bedLive.jobs.posture = PawnPosture.LayingInBed;

            // Have carrierPawn visibly carry carriedLive in courtyard
            PlaceQuiet(carrierPawn, showcaseCenter + new IntVec3(0, 0, -2), Rot4.South);
            PlaceQuiet(carriedLive, showcaseCenter + new IntVec3(0, 0, -2), Rot4.South);
            carriedLive.DeSpawn(DestroyMode.Vanish);
            carrierPawn.carryTracker.TryStartCarry(carriedLive);

            // Ordinary wounded control (anesthetic -> downed WITHOUT ASFR -> MUST stay in ColonistBar + trigger rescue alert!)
            Hediff anes = HediffMaker.MakeHediff(HediffDefOf.Anesthetic, woundedControl);
            anes.Severity = 0.8f;
            woundedControl.health.AddHediff(anes);

            // Materialize 5 pawns into statues (4-facing visual matrix + custody subject)!
            AsfrApi.Apply(sSouthPawn, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
            AsfrApi.Apply(sEastPawn, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
            AsfrApi.Apply(sNorthPawn, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
            AsfrApi.Apply(sWestPawn, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);
            AsfrApi.Apply(custodyPawn, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceCatalystKey, true);

            stepStartTick = Now();
            phase = Phase.WaitMaterializationsAndPosition;
        }

        private static void StepWaitMaterializationsAndPosition()
        {
            bool ok = Thing_AsfrLivingStatue.TryGetStatueForPawn(sSouthPawn, out statueSouth)
                && Thing_AsfrLivingStatue.TryGetStatueForPawn(sEastPawn, out statueEast)
                && Thing_AsfrLivingStatue.TryGetStatueForPawn(sNorthPawn, out statueNorth)
                && Thing_AsfrLivingStatue.TryGetStatueForPawn(sWestPawn, out statueWest)
                && Thing_AsfrLivingStatue.TryGetStatueForPawn(custodyPawn, out custodyStatue);

            if (!ok)
            {
                if (Now() - stepStartTick > StepTimeoutTicks)
                {
                    Fail("visual & custody materializations timed out");
                    Finish();
                }

                return;
            }

            // Position 4-facing showcase cleanly & mount statueSouth onto standSouth!
            MoveStatue(statueSouth, standSouth.Position, Rot4.South);
            standSouth.BindDisplayedStatue(statueSouth, "Showcase");
            MoveStatue(statueEast, showcaseCenter + new IntVec3(-2, 0, 2), Rot4.East);
            MoveStatue(statueNorth, showcaseCenter + new IntVec3(0, 0, 2), Rot4.North);
            MoveStatue(statueWest, showcaseCenter + new IntVec3(2, 0, 2), Rot4.West);
            MoveStatue(custodyStatue, showcaseCenter + new IntVec3(4, 0, 2), Rot4.South);

            Find.ColonistBar.MarkColonistsDirty();
            List<Pawn> barPawns = Find.ColonistBar.Entries.Select(e => e.pawn).Where(p => p != null).ToList();
            Check("materialized statues are ALL excluded from top ColonistBar",
                !barPawns.Contains(sSouthPawn) && !barPawns.Contains(sEastPawn)
                && !barPawns.Contains(sNorthPawn) && !barPawns.Contains(sWestPawn) && !barPawns.Contains(custodyPawn));
            Check("live pre-100% colonists (early/late/bed/carried) & ordinary wounded control ALL remain in top ColonistBar",
                barPawns.Contains(earlyLive) && barPawns.Contains(lateLive)
                && barPawns.Contains(bedLive) && barPawns.Contains(woundedControl));

            Alert_ColonistNeedsRescuing rescueAlert = new Alert_ColonistNeedsRescuing();
            AlertReport report = rescueAlert.GetReport();
            bool woundedInAlert = report.active && report.culpritsPawns != null && report.culpritsPawns.Contains(woundedControl);
            bool anyStatueInAlert = report.culpritsPawns != null && (report.culpritsPawns.Contains(sSouthPawn) || report.culpritsPawns.Contains(sEastPawn));
            Check("ordinary wounded control keeps vanilla red rescue alert while statues are excluded",
                woundedInAlert && !anyStatueInAlert);

            // Frame camera nicely on the showcase courtyard and select statueSouth
            if (Find.CameraDriver != null)
            {
                Find.CameraDriver.JumpToCurrentMapLoc(showcaseCenter.ToVector3Shifted());
                Find.CameraDriver.SetRootPosAndSize(showcaseCenter.ToVector3Shifted(), 11.5f);
            }

            if (Find.Selector != null)
            {
                Find.Selector.ClearSelection();
                Find.Selector.Select(statueSouth, false, false);
            }

            pendingShot1 = true;
            shot1FramesLeft = 45;
            phase = Phase.WaitShot1;
        }

        private static void StepDepartCustodyAndSave()
        {
            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            Check("WorldComponent_AsfrCustody exists on Find.World", custody != null);
            if (custody == null) { Finish(); return; }

            string uid = custodyStatue.StatueUid;
            int origId = custodyPawn.thingIDNumber;

            // 1. Simulate transport interrupt via TransitGateHook -> MUST abort cleanly with zero mutation!
            SetTransitGate((st, dest) => false);
            string failReason;
            bool blockedDepart = custody.TryDepartToOffMapCustody(custodyStatue, "Vault:ExhibitionOutpost", out failReason);
            SetTransitGate(null);
            Check("transport interrupt cleanly rejected off-map departure (statue remains on map, custody=0)",
                !blockedDepart && failReason == "TransitInterrupted" && custodyStatue.Spawned
                && custody.OffMapStatueCount == 0 && custody.GetRecord(uid) == null);

            // 2. Real off-map custody departure!
            bool departed = custody.TryDepartToOffMapCustody(custodyStatue, "Vault:ExhibitionOutpost", out failReason);
            AsfrCustodyRecord rec = custody.GetRecord(uid);
            Check("real off-map departure moved exact statue off map into WorldComponent_AsfrCustody",
                departed && !custodyStatue.Spawned && custodyStatue.ParentHolder == custody
                && custody.IsInOffMapCustody(uid) && custody.OffMapStatueCount == 1);
            Check("sole ownership invariant: inner Pawn is NOT duplicated in Find.WorldPawns",
                custodyStatue.InnerPawn == custodyPawn && !Find.WorldPawns.Contains(custodyPawn));
            Check("custody ledger registered single location and objective departure handoff event",
                rec != null && rec.state == AsfrCustodyState.InOffMapCustody
                && rec.originalPawnId == origId && rec.destinationTag == "Vault:ExhibitionOutpost"
                && rec.handoffLog.Count == 1
                && custodyStatue.ObjectiveHistory.Any(e => e.eventKey == "MEASFR_StatueEvt_OffMapDepart"));

            // Ensure unseal research is ready for Reload #1 unseal test
            ResearchProjectDef res = DefDatabase<ResearchProjectDef>.GetNamed(AsfrSolidificationRules.ResearchDefName);
            Find.ResearchManager.FinishProject(res, false, null, false);

            GameDataSaveLoader.SaveGame(SaveName);
            string marker = string.Join("|", new[]
            {
                uid,
                origId.ToString(CultureInfo.InvariantCulture),
                doctorPawn.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                statueSouth.StatueUid,
                statueEast.StatueUid,
                statueNorth.StatueUid,
                statueWest.StatueUid,
                earlyLive.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                woundedControl.thingIDNumber.ToString(CultureInfo.InvariantCulture),
                showcaseCenter.x.ToString(CultureInfo.InvariantCulture),
                showcaseCenter.z.ToString(CultureInfo.InvariantCulture),
                custodyCutBaselineCount.ToString(CultureInfo.InvariantCulture),
                custodyCutBaselineSeverity.ToString("F4", CultureInfo.InvariantCulture)
            });
            File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName), marker);
            Check("saved ME_Next_B4.rws with off-map custody statue for Cold Reload #1", File.Exists(SavePath));
            Finish();
        }

        // ==================== RELOAD #1: WORLD GC + DEST LOSS + DUP RETURN + UNSEAL ====================

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadStartTick = Now();
            reloadPass = 0;
            reloadFail = 0;
            r1Phase = R1Phase.WaitSettle;
            InfoReload("loaded " + SaveName + " tick=" + reloadStartTick + " sealDuringLoad=" + reloadSealCount);
            CheckReload("Reload #1 zero duplicate seal on load", reloadSealCount == 0);
        }

        public static void TickReload()
        {
            if (!reloadLoaded || finished) return;
            try
            {
                if (r1Phase == R1Phase.WaitSettle)
                {
                    if (Now() - reloadStartTick >= 20) r1Phase = R1Phase.VerifyCustodyAndReturn;
                    return;
                }

                if (r1Phase == R1Phase.VerifyCustodyAndReturn)
                {
                    string[] parts = File.ReadAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName)).Trim().Split('|');
                    r1CustodyUid = parts[0];
                    r1CustodyPawnId = int.Parse(parts[1], CultureInfo.InvariantCulture);
                    r1DoctorId = int.Parse(parts[2], CultureInfo.InvariantCulture);
                    r1SouthUid = parts[3];
                    r1EastUid = parts[4];
                    r1NorthUid = parts[5];
                    r1WestUid = parts[6];
                    r1EarlyId = int.Parse(parts[7], CultureInfo.InvariantCulture);
                    r1WoundedId = int.Parse(parts[8], CultureInfo.InvariantCulture);
                    showcaseCenter = new IntVec3(int.Parse(parts[9], CultureInfo.InvariantCulture), 0, int.Parse(parts[10], CultureInfo.InvariantCulture));
                    // Wound baseline fields were appended after the original 11 marker fields;
                    // markers written before this fixture fix lack them (-1 = legacy fallback).
                    r1CutBaselineCount = parts.Length > 11 ? int.Parse(parts[11], CultureInfo.InvariantCulture) : -1;
                    r1CutBaselineSeverity = parts.Length > 12 ? float.Parse(parts[12], CultureInfo.InvariantCulture) : -1f;

                    Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                    WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
                    Thing_AsfrLivingStatue held = custody != null ? custody.FindHeldStatue(r1CustodyUid) : null;

                    CheckReload("off-map custody statue survived Cold Reload #1 with exact StatueUid and InnerPawn ID",
                        held != null && held.HasInnerPawn && held.InnerPawn.thingIDNumber == r1CustodyPawnId
                        && custody.OffMapStatueCount == 1 && !Find.WorldPawns.Contains(held.InnerPawn));

                    // Simulate WorldPawnGC.RunGC() + temporary WorldObject cleanup!
                    Find.WorldPawns.gc.RunGC();
                    WorldObjectDef peaceDef = DefDatabase<WorldObjectDef>.GetNamedSilentFail("PeaceTalks")
                        ?? DefDatabase<WorldObjectDef>.AllDefsListForReading.FirstOrDefault(d => d.worldObjectClass == typeof(WorldObject));
                    if (peaceDef != null)
                    {
                        WorldObject tempWo = WorldObjectMaker.MakeWorldObject(peaceDef);
                        tempWo.Tile = m.Tile;
                        Find.WorldObjects.Add(tempWo);
                        tempWo.Destroy();
                    }

                    Thing_AsfrLivingStatue afterGc = custody.FindHeldStatue(r1CustodyUid);
                    CheckReload("off-map custody statue & InnerPawn immune to WorldPawnGC.RunGC() and WorldObject destruction",
                        afterGc != null && afterGc == held && afterGc.HasInnerPawn && afterGc.InnerPawn.thingIDNumber == r1CustodyPawnId);

                    // Simulate destination map loss (preferredMap = null) -> MUST safely fallback to home map!
                    string reason;
                    bool retOk = custody.TryReturnFromOffMapCustody(r1CustodyUid, null, IntVec3.Invalid, out r1ReturnedStatue, out reason);
                    AsfrCustodyRecord rec = custody.GetRecord(r1CustodyUid);
                    CheckReload("destination-loss fallback returned exact same statue to active home map",
                        retOk && r1ReturnedStatue != null && r1ReturnedStatue.Spawned
                        && r1ReturnedStatue.StatueUid == r1CustodyUid
                        && r1ReturnedStatue.InnerPawn.thingIDNumber == r1CustodyPawnId
                        && custody.OffMapStatueCount == 0
                        && rec != null && rec.state == AsfrCustodyState.Returned
                        && r1ReturnedStatue.ObjectiveHistory.Any(e => e.eventKey == "MEASFR_StatueEvt_OffMapReturn"));

                    // Simulate duplicate return -> MUST reject cleanly with ZERO duplication!
                    Thing_AsfrLivingStatue dupStatue;
                    string dupReason;
                    bool dupOk = custody.TryReturnFromOffMapCustody(r1CustodyUid, m, showcaseCenter, out dupStatue, out dupReason);
                    int matchingOnMap = Thing_AsfrLivingStatue.GetStatuesOnMap(m).Count(s => s.StatueUid == r1CustodyUid);
                    CheckReload("duplicate return cleanly rejected with zero statue cloning",
                        !dupOk && dupReason == "AlreadyReturnedOrNotFound" && dupStatue == null && matchingOnMap == 1);

                    // Move returned statue cleanly into courtyard right of statueWest & perform apparel swap on earlyLive!
                    // The showcase cell can fall inside rock when the clear-box search fell back to
                    // map.Center; never park the statue (or, below, the doctor) on an unwalkable cell.
                    IntVec3 statueCell = showcaseCenter + new IntVec3(4, 0, 2);
                    if (!statueCell.InBounds(m) || !statueCell.Standable(m) || statueCell.GetEdifice(m) != null)
                    {
                        IntVec3 nearStatueCell = CellFinder.StandableCellNear(statueCell, m, 6f);
                        InfoReload("returned statue showcase cell " + statueCell
                            + " not standable; using nearby standable cell " + nearStatueCell);
                        if (nearStatueCell.IsValid) statueCell = nearStatueCell;
                    }

                    MoveStatue(r1ReturnedStatue, statueCell, Rot4.South);

                    Pawn pEarly = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == r1EarlyId);
                    if (pEarly != null && pEarly.apparel != null)
                    {
                        ThingDef hatDef = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_CowboyHat");
                        if (hatDef != null)
                        {
                            Apparel hat = ThingMaker.MakeThing(hatDef, ThingDefOf.Cloth) as Apparel;
                            if (hat != null) pEarly.apparel.Wear(hat, false);
                        }

                        CheckReload("apparel swap on live solidified pawn succeeded cleanly", pEarly.apparel.WornApparelCount > 0);
                    }

                    // Order real JobDriver_UnsealStatue on returned off-map statue! The doctor is
                    // placed on a validated standable/reachable cell and the order result is
                    // checked, logged and retried (bounded) instead of bare-assigning the east
                    // cell (which can be rock) and discarding TryTakeOrderedJob's return value.
                    r1Doctor = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == r1DoctorId);
                    r1CustodyPawn = r1ReturnedStatue.InnerPawn;
                    r1Vial = null;
                    r1UnsealAttempts = 0;
                    r1SawUnsealJob = false;
                    r1UnsealOrderChecked = false;
                    r1WaitStart = Now();
                    r1UnsealLastDiagTick = r1WaitStart;
                    TryOrderUnsealReload(m, "initial");

                    r1Phase = R1Phase.UnsealReturnedWait;
                    return;
                }

                if (r1Phase == R1Phase.UnsealReturnedWait)
                {
                    if (r1CustodyPawn != null && r1CustodyPawn.Spawned && AsfrApi.IsRecovering(r1CustodyPawn))
                    {
                        List<Hediff> cuts = r1CustodyPawn.health.hediffSet.hediffs
                            .Where(h => h != null && h.def == HediffDefOf.Cut).ToList();
                        float cutSeverity = cuts.Sum(h => h.Severity);
                        // Preservation, not a hardcoded count: with a recorded baseline the exact
                        // Cut count must survive custody/reload/unseal and total severity must not
                        // drop beyond a small healing allowance (catches lost/weakened wounds).
                        // Legacy markers (no baseline) fall back to the observed floor from the
                        // single 3f hit (2-3 Cuts) so a lost/weakened wound still fails there too.
                        bool woundsPreserved = r1CutBaselineCount >= 0
                            ? cuts.Count == r1CutBaselineCount
                                && cutSeverity >= r1CutBaselineSeverity - 0.25f
                            : cuts.Count >= 2 && cutSeverity >= 0.5f;
                        InfoReload("unseal wound detail: cuts=" + cuts.Count
                            + " totalSeverity=" + cutSeverity.ToString("F3", CultureInfo.InvariantCulture)
                            + " baselineCount=" + r1CutBaselineCount
                            + " baselineSeverity=" + r1CutBaselineSeverity.ToString("F3", CultureInfo.InvariantCulture)
                            + " [" + string.Join(",", cuts.Select(h => h.def.defName + ":"
                                + h.Severity.ToString("F3", CultureInfo.InvariantCulture)).ToArray()) + "]"
                            + " attempts=" + r1UnsealAttempts);
                        bool hasLover = r1CustodyPawn.relations.DirectRelationExists(PawnRelationDefOf.Lover, r1Doctor);
                        CheckReload("unsealed off-map-returned statue restored exact original Pawn alive (Cut wounds preserved count+severity vs baseline + Lover relation intact, 0 deaths)",
                            r1ReturnedStatue.Destroyed && r1CustodyPawn.thingIDNumber == r1CustodyPawnId
                            && !r1CustodyPawn.Dead && woundsPreserved && hasLover);

                        Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                        Thing_AsfrLivingStatue south = Thing_AsfrLivingStatue.GetStatuesOnMap(m).FirstOrDefault(s => s.StatueUid == r1SouthUid);
                        if (Find.CameraDriver != null)
                        {
                            Find.CameraDriver.JumpToCurrentMapLoc(showcaseCenter.ToVector3Shifted());
                            Find.CameraDriver.SetRootPosAndSize(showcaseCenter.ToVector3Shifted(), 11.5f);
                        }

                        if (south != null && south.InnerPawn != null)
                        {
                            r1InfoDialog = new Dialog_InfoCard(south.InnerPawn);
                            Find.WindowStack.Add(r1InfoDialog);
                        }

                        pendingShot2 = true;
                        shot2FramesLeft = 45;
                        r1Phase = R1Phase.WaitShot2;
                        return;
                    }

                    Map waitMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                    bool onUnsealJob = r1Doctor != null && r1Doctor.CurJobDef != null
                        && r1Doctor.CurJobDef.defName == AsfrSolidificationRules.UnsealStatueJobDefName;
                    if (onUnsealJob) r1SawUnsealJob = true;

                    // Bounded retry: a job that was refused, died on pathing/reservation, or ended
                    // in a settle rollback (statue still spawned with inner pawn, antidote not
                    // consumed -- production code only shows a message there) must not burn the
                    // whole 12000-tick budget in silence. Log the state that distinguishes those
                    // cases, reposition the doctor on a fresh standable/reachable cell, re-order.
                    bool statueAwaitingUnseal = r1ReturnedStatue != null && !r1ReturnedStatue.Destroyed
                        && r1ReturnedStatue.Spawned && r1ReturnedStatue.HasInnerPawn;
                    if (!onUnsealJob && statueAwaitingUnseal
                        && Now() - r1UnsealAttemptStartTick > R1UnsealRetryGraceTicks
                        && r1UnsealAttempts < R1UnsealMaxAttempts
                        && Now() - r1WaitStart <= StepTimeoutTicks)
                    {
                        InfoReload("unseal job not running (sawUnsealJob=" + r1SawUnsealJob
                            + "); retrying. " + UnsealDiagReload());
                        r1SawUnsealJob = false;
                        TryOrderUnsealReload(waitMap, "retry");
                        return;
                    }

                    if (Now() - r1UnsealLastDiagTick >= 600)
                    {
                        r1UnsealLastDiagTick = Now();
                        InfoReload("unseal wait diag elapsed=" + (Now() - r1WaitStart)
                            + " onUnsealJob=" + onUnsealJob + " " + UnsealDiagReload());
                    }

                    if (Now() - r1WaitStart > StepTimeoutTicks)
                    {
                        reloadFail++;
                        Log.Error(ReloadPrefix + "FAIL unseal of returned off-map statue timed out "
                            + UnsealDiagReload());
                        FinishReload1();
                    }
                }

                if (r1Phase == R1Phase.SaveReload2)
                {
                    if (r1InfoDialog != null)
                    {
                        Find.WindowStack.TryRemove(r1InfoDialog, false);
                        r1InfoDialog = null;
                    }

                    GameDataSaveLoader.SaveGame(Save2Name);
                    string m2 = string.Join("|", new[]
                    {
                        r1CustodyPawnId.ToString(CultureInfo.InvariantCulture),
                        r1SouthUid, r1EastUid, r1NorthUid, r1WestUid,
                        r1WoundedId.ToString(CultureInfo.InvariantCulture),
                        showcaseCenter.x.ToString(CultureInfo.InvariantCulture),
                        showcaseCenter.z.ToString(CultureInfo.InvariantCulture)
                    });
                    File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, Marker2FileName), m2);
                    CheckReload("saved ME_Next_B4_R2.rws for repeated Cold Reload #2 verification", File.Exists(Save2Path));
                    FinishReload1();
                }
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL exception: " + ex.GetType().Name + ": " + ex.Message);
                FinishReload1();
            }
        }

        public static void UpdateReload()
        {
            if (!reloadLoaded || finished) return;
            if (pendingShot2)
            {
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                if (shot2FramesLeft == 30)
                {
                    CaptureScreenshot("09_next_b4_infocard_and_unseal.png");
                }

                string s2Path = Path.Combine(ScreenshotDir, "09_next_b4_infocard_and_unseal.png");
                if (shot2FramesLeft > 0 && (shot2FramesLeft >= 30 || !File.Exists(s2Path)))
                {
                    shot2FramesLeft--;
                    return;
                }

                pendingShot2 = false;
                CheckReload("captured screenshot 09_next_b4_infocard_and_unseal.png (InfoCard + unsealing pawn)", File.Exists(s2Path));
                // Close the info card HERE, frame-driven: Dialog_InfoCard force-pauses, so while
                // it is open TickReload (which used to close it in SaveReload2) may never run
                // again -- a structural deadlock. ScreenshotDir is a fresh per-process Guid
                // folder, so the PNG existing above means this capture already wrote it; closing
                // now cannot affect the saved image. SaveReload2 keeps its TryRemove as a
                // tick-driven fallback. This also unblocks the shot-failed path (frames exhausted).
                if (Find.WindowStack != null)
                {
                    if (r1InfoDialog != null) Find.WindowStack.TryRemove(r1InfoDialog, false);
                    else if (Find.WindowStack.IsOpen(typeof(Dialog_InfoCard))) Find.WindowStack.TryRemove(typeof(Dialog_InfoCard), false);
                }

                r1InfoDialog = null;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                r1Phase = R1Phase.SaveReload2;
                return;
            }

            if (Find.TickManager != null && r1Phase != R1Phase.WaitShot2)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        // One unseal order attempt: legal doctor stand cell + checked, logged job order.
        // Never bare-assigns an unchecked cell (the old east cell could be rock, the game
        // teleported the doctor away, the job died early and the wait burned 12000 ticks).
        private static void TryOrderUnsealReload(Map m, string why)
        {
            r1UnsealAttempts++;
            r1UnsealAttemptStartTick = Now();
            if (m == null || r1Doctor == null || r1ReturnedStatue == null || !r1ReturnedStatue.Spawned)
            {
                InfoReload("unseal order attempt " + r1UnsealAttempts + " (" + why
                    + ") aborted: map/doctor/statue unavailable. " + UnsealDiagReload());
                return;
            }

            // Stop whatever the doctor is doing (also releases stale statue/vial reservations
            // from a dead attempt) before teleporting.
            if (r1Doctor.jobs != null) r1Doctor.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            if (r1Doctor.pather != null) r1Doctor.pather.StopDead();
            r1ReturnedStatue.SetForbidden(false, false);

            // A settle rollback leaves the antidote in the doctor's hands; drop it so the fresh
            // job can reserve/carry a vial normally instead of targeting a carried thing.
            if (r1Doctor.carryTracker != null && r1Doctor.carryTracker.CarriedThing != null
                && r1Doctor.carryTracker.CarriedThing.def.defName == AsfrSolidificationRules.AntidoteItemDefName)
            {
                Thing dropped;
                r1Doctor.carryTracker.TryDropCarriedThing(r1Doctor.Position, ThingPlaceMode.Near, out dropped);
                if (dropped != null)
                {
                    r1Vial = dropped;
                    dropped.SetForbidden(false, false);
                }
            }

            if (r1Vial == null || r1Vial.Destroyed || !r1Vial.Spawned)
            {
                r1Vial = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName));
                r1Vial.stackCount = 1;
                GenPlace.TryPlaceThing(r1Vial, r1ReturnedStatue.Position + IntVec3.South, m, ThingPlaceMode.Near);
                r1Vial.SetForbidden(false, false);
            }
            else
            {
                r1Vial.SetForbidden(false, false);
            }

            // Legal doctor stand cell: standable, no edifice, not fogged, and path-reachable to
            // BOTH the vial (ClosestTouch, first toil) and the statue (Touch, second goto).
            // Candidates are the radial ring around the statue, rotated by attempt so a retry
            // tries a different cell; reachability is validated after teleporting because
            // CanReach paths from the pawn's current cell.
            IntVec3 chosen = IntVec3.Invalid;
            bool canReachStatue = false;
            bool canReachVial = false;
            IntVec3 fallback = IntVec3.Invalid;
            bool fallbackReachStatue = false;
            bool fallbackReachVial = false;
            int radial = GenRadial.NumCellsInRadius(2.9f);
            for (int k = 0; k < radial - 1; k++)
            {
                int i = 1 + ((k + (r1UnsealAttempts - 1) * 7) % (radial - 1));
                IntVec3 c = r1ReturnedStatue.Position + GenRadial.RadialPattern[i];
                if (!c.InBounds(m) || c.Fogged(m) || !c.Standable(m) || c.GetEdifice(m) != null) continue;
                r1Doctor.Position = c;
                r1Doctor.pather.StopDead();
                bool reachVial = r1Vial != null && r1Vial.Spawned
                    && r1Doctor.CanReach(r1Vial, PathEndMode.ClosestTouch, Danger.Some);
                bool reachStatue = r1Doctor.CanReach(r1ReturnedStatue, PathEndMode.Touch, Danger.Some);
                if (reachVial && reachStatue)
                {
                    chosen = c;
                    canReachVial = true;
                    canReachStatue = true;
                    break;
                }

                if (!fallback.IsValid)
                {
                    fallback = c;
                    fallbackReachVial = reachVial;
                    fallbackReachStatue = reachStatue;
                }
            }

            if (!chosen.IsValid)
            {
                if (!fallback.IsValid)
                {
                    fallback = CellFinder.StandableCellNear(r1ReturnedStatue.Position, m, 6f);
                    if (fallback.IsValid)
                    {
                        r1Doctor.Position = fallback;
                        r1Doctor.pather.StopDead();
                        fallbackReachVial = r1Vial != null && r1Vial.Spawned
                            && r1Doctor.CanReach(r1Vial, PathEndMode.ClosestTouch, Danger.Some);
                        fallbackReachStatue = r1Doctor.CanReach(r1ReturnedStatue, PathEndMode.Touch, Danger.Some);
                    }
                }

                chosen = fallback;
                canReachVial = fallbackReachVial;
                canReachStatue = fallbackReachStatue;
                if (chosen.IsValid && r1Doctor.Position != chosen)
                {
                    r1Doctor.Position = chosen;
                    r1Doctor.pather.StopDead();
                }
            }

            Job unsealJob = JobDriver_UnsealStatue.CreateJob(r1ReturnedStatue, r1Vial);
            bool took = unsealJob != null && r1Doctor.jobs.TryTakeOrderedJob(unsealJob, JobTag.Misc);
            InfoReload("unseal order attempt " + r1UnsealAttempts + "/" + R1UnsealMaxAttempts
                + " (" + why + ") doctorCell=" + chosen
                + " standable=" + (chosen.IsValid && chosen.Standable(m))
                + " canReachStatueTouch=" + canReachStatue
                + " canReachVialClosestTouch=" + canReachVial
                + " vialCell=" + (r1Vial != null && r1Vial.Spawned ? r1Vial.Position.ToString() : "(unspawned)")
                + " statueCell=" + r1ReturnedStatue.Position
                + " jobCreated=" + (unsealJob != null)
                + " tookOrderedJob=" + took
                + " curJob=" + (r1Doctor.CurJobDef != null ? r1Doctor.CurJobDef.defName : "(none)"));
            if (took && !r1UnsealOrderChecked)
            {
                r1UnsealOrderChecked = true;
                CheckReload("doctor on standable cell accepted ordered unseal job (attempt "
                    + r1UnsealAttempts + ")", chosen.IsValid && chosen.Standable(m));
            }
        }

        // Test-side state snapshot for the settle-failure diagnostic blind spot (production
        // unseal settle failures only show a message): job/carried/statue/inner/vial state
        // distinguishes refused order vs pathing death vs settle rollback in the log.
        private static string UnsealDiagReload()
        {
            string doctorJob = r1Doctor != null && r1Doctor.CurJobDef != null
                ? r1Doctor.CurJobDef.defName : "(none)";
            string carried = r1Doctor != null && r1Doctor.carryTracker != null
                && r1Doctor.carryTracker.CarriedThing != null
                ? r1Doctor.carryTracker.CarriedThing.def.defName : "(none)";
            return "attempts=" + r1UnsealAttempts
                + " doctorPos=" + (r1Doctor != null ? r1Doctor.Position.ToString() : "(null)")
                + " doctorJob=" + doctorJob
                + " doctorCarried=" + carried
                + " doctorDowned=" + (r1Doctor != null && r1Doctor.Downed)
                + " statueSpawned=" + (r1ReturnedStatue != null && r1ReturnedStatue.Spawned)
                + " statueDestroyed=" + (r1ReturnedStatue != null && r1ReturnedStatue.Destroyed)
                + " statueHasInner=" + (r1ReturnedStatue != null && r1ReturnedStatue.HasInnerPawn)
                + " innerSpawned=" + (r1CustodyPawn != null && r1CustodyPawn.Spawned)
                + " innerRecovering=" + (r1CustodyPawn != null && AsfrApi.IsRecovering(r1CustodyPawn))
                + " vialSpawned=" + (r1Vial != null && r1Vial.Spawned)
                + " vialDestroyed=" + (r1Vial != null && r1Vial.Destroyed);
        }

        private static void FinishReload1()
        {
            finished = true;
            InfoReload("SUMMARY pass=" + reloadPass + " fail=" + reloadFail);
            if (reloadFail == 0) Log.Message(ReloadPrefix + "RESULT=PASS");
            else Log.Error(ReloadPrefix + "RESULT=FAIL");
            SmokeRunner.EndNextBatch4Reload();
        }

        // ==================== RELOAD #2: REPEATED COLD RELOAD VISUAL & STATE STABILITY ====================

        public static void OnLoadedGame2()
        {
            reload2Loaded = true;
            reload2StartTick = Now();
            reload2Pass = 0;
            reload2Fail = 0;
            InfoReload2("loaded " + Save2Name + " tick=" + reload2StartTick + " sealDuringLoad=" + reloadSealCount);
            CheckReload2("Reload #2 zero duplicate seal on load", reloadSealCount == 0);
        }

        public static void TickReload2()
        {
            if (!reload2Loaded || finished || pendingShot3) return;
            if (Now() - reload2StartTick < 25) return;

            try
            {
                string[] parts = File.ReadAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, Marker2FileName)).Trim().Split('|');
                int restoredId = int.Parse(parts[0], CultureInfo.InvariantCulture);
                string sUid = parts[1], eUid = parts[2], nUid = parts[3], wUid = parts[4];
                int woundedId = int.Parse(parts[5], CultureInfo.InvariantCulture);
                showcaseCenter = new IntVec3(int.Parse(parts[6], CultureInfo.InvariantCulture), 0, int.Parse(parts[7], CultureInfo.InvariantCulture));

                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                IReadOnlyList<Thing_AsfrLivingStatue> onMap = Thing_AsfrLivingStatue.GetStatuesOnMap(m);
                Thing_AsfrLivingStatue stS = onMap.FirstOrDefault(s => s.StatueUid == sUid);
                Thing_AsfrLivingStatue stE = onMap.FirstOrDefault(s => s.StatueUid == eUid);
                Thing_AsfrLivingStatue stN = onMap.FirstOrDefault(s => s.StatueUid == nUid);
                Thing_AsfrLivingStatue stW = onMap.FirstOrDefault(s => s.StatueUid == wUid);

                CheckReload2("all 4-facing statues preserved exact rotations (S/E/N/W) and materials across 2nd cold reload",
                    stS != null && stS.Rotation == Rot4.South && stS.MaterialDefName == "MEASFR_Marble"
                    && stE != null && stE.Rotation == Rot4.East && stE.MaterialDefName == "MEASFR_Gold"
                    && stN != null && stN.Rotation == Rot4.North && stN.MaterialDefName == "MEASFR_Marble"
                    && stW != null && stW.Rotation == Rot4.West && stW.MaterialDefName == "MEASFR_Gold");

                Pawn restored = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == restoredId);
                Pawn wounded = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == woundedId);
                List<Pawn> barPawns = Find.ColonistBar.Entries.Select(e => e.pawn).Where(p => p != null).ToList();

                CheckReload2("unsealed off-map-returned pawn continues recovery after 2nd cold reload and stays in ColonistBar",
                    restored != null && !restored.Dead && AsfrApi.IsRecovering(restored) && barPawns.Contains(restored));
                CheckReload2("statues stay excluded from ColonistBar while ordinary wounded control stays present after 2nd reload",
                    wounded != null && barPawns.Contains(wounded)
                    && !barPawns.Contains(stS.InnerPawn) && !barPawns.Contains(stE.InnerPawn));

                if (Find.CameraDriver != null)
                {
                    Find.CameraDriver.JumpToCurrentMapLoc(showcaseCenter.ToVector3Shifted());
                    Find.CameraDriver.SetRootPosAndSize(showcaseCenter.ToVector3Shifted(), 11.5f);
                }

                pendingShot3 = true;
                shot3FramesLeft = 45;
            }
            catch (Exception ex)
            {
                reload2Fail++;
                Log.Error(Reload2Prefix + "FAIL exception: " + ex.GetType().Name + ": " + ex.Message);
                FinishReload2();
            }
        }

        public static void UpdateReload2()
        {
            if (!reload2Loaded || finished) return;
            if (pendingShot3)
            {
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                if (shot3FramesLeft == 30)
                {
                    CaptureScreenshot("10_next_b4_post_reload2.png");
                }

                string s3Path = Path.Combine(ScreenshotDir, "10_next_b4_post_reload2.png");
                if (shot3FramesLeft > 0 && (shot3FramesLeft >= 30 || !File.Exists(s3Path)))
                {
                    shot3FramesLeft--;
                    return;
                }

                pendingShot3 = false;
                CheckReload2("captured post-2nd-reload screenshot 10_next_b4_post_reload2.png", File.Exists(s3Path));
                FinishReload2();
                return;
            }

            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void FinishReload2()
        {
            finished = true;
            InfoReload2("SUMMARY pass=" + reload2Pass + " fail=" + reload2Fail);
            if (reload2Fail == 0) Log.Message(Reload2Prefix + "RESULT=PASS");
            else Log.Error(Reload2Prefix + "RESULT=FAIL");
            SmokeRunner.EndNextBatch4Reload2();
        }

        // ==================== HELPERS ====================

        private static void CaptureScreenshot(string fileName)
        {
            try
            {
                Directory.CreateDirectory(ScreenshotDir);
                string path = Path.Combine(ScreenshotDir, fileName);
                ScreenCapture.CaptureScreenshot(path);
                // Also synchronously wait 1 render capture? ScreenCapture writes on end-of-frame; Unity writes immediately on next frame.
                // Let's also force RenderTexture grab if ScreenCapture is async, OR grab directly from main camera + GUI?
                // ScreenCapture.CaptureScreenshot works reliably in windowed mode when we wait a few frames before quit!
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR-NextB4] screenshot error: " + ex.Message);
            }
        }

        private static Pawn SpawnAdult(IntVec3 cell)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                map.Tile, fixedBiologicalAge: 28f, allowAddictions: false, allowDead: false, allowDowned: false));
            GenSpawn.Spawn(p, CellFinder.StandableCellNear(cell, map, 6f), map);
            return p;
        }

        private static void StylePawn(Pawn p, bool withBeard, string headApparelDef, string bodyApparelDef)
        {
            if (p == null || p.style == null) return;
            HairDef hair = DefDatabase<HairDef>.AllDefsListForReading.FirstOrDefault(h => h.defName != "Bald");
            if (hair != null) p.story.hairDef = hair;
            if (withBeard)
            {
                BeardDef beard = DefDatabase<BeardDef>.AllDefsListForReading.FirstOrDefault(b => b.defName != "NoBeard");
                if (beard != null) p.style.beardDef = beard;
            }

            if (p.apparel != null)
            {
                foreach (Apparel a in p.apparel.WornApparel.ToList()) p.apparel.Remove(a);
                Equip(p, headApparelDef);
                Equip(p, bodyApparelDef);
            }

            if (p.Drawer != null && p.Drawer.renderer != null) p.Drawer.renderer.SetAllGraphicsDirty();
        }

        private static void Equip(Pawn p, string defName)
        {
            if (string.IsNullOrEmpty(defName)) return;
            ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (d == null) return;
            ThingDef stuff = d.MadeFromStuff ? (GenStuff.DefaultStuffFor(d) ?? ThingDefOf.Cloth) : null;
            Apparel a = ThingMaker.MakeThing(d, stuff) as Apparel;
            if (a != null) p.apparel.Wear(a, false);
        }

        private static void PlaceQuiet(Pawn p, IntVec3 pos, Rot4 rot)
        {
            if (p == null || !p.Spawned) return;
            p.Position = pos;
            p.Rotation = rot;
            p.pather.StopDead();
            if (p.jobs != null) p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
        }

        private static void MoveStatue(Thing_AsfrLivingStatue st, IntVec3 pos, Rot4 rot)
        {
            if (st == null || !st.Spawned) return;
            st.Position = pos;
            st.Rotation = rot;
            if (st.InnerPawn != null && st.InnerPawn.Drawer != null && st.InnerPawn.Drawer.renderer != null)
            {
                st.InnerPawn.Drawer.renderer.SetAllGraphicsDirty();
            }
        }

        private static bool IsClearBox(IntVec3 origin, Map m, int halfW, int halfH)
        {
            for (int dz = -halfH; dz <= halfH; dz++)
                for (int dx = -halfW; dx <= halfW; dx++)
                {
                    IntVec3 c = origin + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m) || c.Fogged(m) || !c.Standable(m) || c.GetEdifice(m) != null) return false;
                }

            return true;
        }

        private static void SetTransitGate(Func<Thing_AsfrLivingStatue, string, bool> fn)
        {
            PropertyInfo pi = typeof(WorldComponent_AsfrCustody).GetProperty("TransitGateHook", BindingFlags.Static | BindingFlags.NonPublic);
            if (pi != null) pi.SetValue(null, fn);
        }

        private static void Check(string label, bool cond) { if (cond) { passCount++; Info("PASS " + label); } else { failCount++; Log.Error(Prefix + "FAIL " + label); } }
        private static void Fail(string msg) { failCount++; Log.Error(Prefix + "FAIL " + msg); }
        private static void CheckReload(string label, bool cond) { if (cond) { reloadPass++; InfoReload("PASS " + label); } else { reloadFail++; Log.Error(ReloadPrefix + "FAIL " + label); } }
        private static void CheckReload2(string label, bool cond) { if (cond) { reload2Pass++; InfoReload2("PASS " + label); } else { reload2Fail++; Log.Error(Reload2Prefix + "FAIL " + label); } }

        private static void Finish()
        {
            if (finished) return;
            finished = true; Active = false; phase = Phase.Done;
            Info("SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0) Log.Message(Prefix + "RESULT=PASS");
            else Log.Error(Prefix + "RESULT=FAIL");
            SmokeRunner.EndNextBatch4();
        }

        public static void Info(string msg) { Log.Message(Prefix + msg); }
        public static void InfoReload(string msg) { Log.Message(ReloadPrefix + msg); }
        public static void InfoReload2(string msg) { Log.Message(Reload2Prefix + msg); }
        private static int Now() { return Find.TickManager != null ? Find.TickManager.TicksGame : 0; }
    }
}
