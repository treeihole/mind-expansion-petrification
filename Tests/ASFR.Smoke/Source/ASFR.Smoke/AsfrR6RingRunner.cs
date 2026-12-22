using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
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
    /// M3.4 R6 38-1 Solidification Ring & Timed Recovery Integrated Live QA Runner:
    ///   -me-asfr-r6-ring-live  : Isolated ChineseSimplified full 38-1 live checks + UI screenshots + 0-project-error translation audit + save Cold1
    ///   -me-asfr-r6-ring-cold1 : Cold reload off-map expired custody/caravan, blocked landing retry, pre-due return, save Cold2
    ///   -me-asfr-r6-ring-cold2 : 2nd cold reload verifying unique recovered pawns, zero duplicate joy/statues
    /// </summary>
    public static class AsfrR6RingRunner
    {
        private const string Prefix = "[ASFR-R6-RING] ";
        public const string SaveCold1 = "ME_R6_Ring_Cold1";
        public const string SaveCold2 = "ME_R6_Ring_Cold2";
        private const string MarkerFile = "ASFR_R6_Ring_Marker.txt";

        private enum Phase
        {
            WaitReady,
            AuditLangDefPlacementAndBuild,
            WaitPowerReady,
            ShotRings4Dir,
            RunEligibilityWillingnessAndInterrupts,
            WaitInterruptChecks,
            StartRealChain1Gold,
            WaitRealChain1Gold,
            ShotTimedStatue,
            StartRealChain2Marble,
            WaitRealChain2Marble,
            RunRecoveryLocationsAndMutex,
            WaitBlockedRecoveryUnblock,
            RunOffMapSetupAndSaveCold1,

            Cold1_VerifyAndTriggerReturns,
            Cold1_WaitBlockedUnblockAndPreDue,
            Cold1_SaveCold2,

            Cold2_VerifyUnique,
            Finish,
            Done
        }

        private static bool started;
        private static bool finished;
        private static int mode; // 0=live, 1=cold1, 2=cold2
        private static bool coldLoaded;
        private static int pass;
        private static int fail;
        private static Phase phase;
        private static int phaseTick;
        private static int shotFrames;
        private static string shotsDir;
        private static Map map;
        private static IntVec3 center;

        private static Building_AsfrSolidificationRing ringN;
        private static Building_AsfrSolidificationRing ringE;
        private static Building_AsfrSolidificationRing ringS;
        private static Building_AsfrSolidificationRing ringW;
        private static Building_AsfrDisplayStand stand;
        private static Building smelter;

        private static Pawn pChain1;
        private static Thing_AsfrLivingStatue stChain1;
        private static Pawn pChain2;
        private static Thing_AsfrLivingStatue stChain2;
        private static List<Building> blockWalls = new List<Building>();

        // Cold1/Cold2 marker fields
        private static string uidOffCustody;
        private static int idOffCustody;
        private static int dueOffCustody;
        private static string uidPreDueCustody;
        private static int idPreDueCustody;
        private static int duePreDueCustody;
        private static string uidCaravan;
        private static int idCaravan;
        private static int dueCaravan;
        private static int idRecovered1;
        private static int idRecovered2;
        private static float joyRecovered1AtSave;
        private static Thing_AsfrLivingStatue coldBlockedStatue;

        // Reflection helpers for internal production APIs
        private static readonly MethodInfo MiTryRequestFrom = typeof(Building_AsfrSolidificationRing)
            .GetMethod("TryRequestFrom", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo MiCancelActiveRequest = typeof(Building_AsfrSolidificationRing)
            .GetMethod("CancelActiveRequest", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo FiSelectedMaterial = typeof(Building_AsfrSolidificationRing)
            .GetField("selectedMaterialDefName", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo MiGameTickTimed = typeof(GameComponent_AsfrTimedRecovery)
            .GetMethod("GameComponentTick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiScrollPos = typeof(InspectPaneFiller)
            .GetField("inspectStringScrollPos", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        private static int Now() => Find.TickManager != null ? Find.TickManager.TicksGame : 0;

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok) pass++; else fail++;
            string line = Prefix + (ok ? "CHECK PASS " : "CHECK FAIL ") + name
                + (string.IsNullOrEmpty(detail) ? "" : " | " + detail);
            if (ok) Log.Message(line); else Log.Error(line);
        }

        private static void Info(string tag, string detail)
        {
            Log.Message(Prefix + "INFO " + tag + " | " + detail);
        }

        public static bool CanAutoLoadCold1()
        {
            return File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveCold1 + ".rws"))
                && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile));
        }

        public static bool CanAutoLoadCold2()
        {
            return File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveCold2 + ".rws"))
                && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile));
        }

        public static void BeginLive()
        {
            started = true; finished = false; mode = 0; coldLoaded = false;
            pass = 0; fail = 0;
            phase = Phase.WaitReady;
            phaseTick = Now();
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R6RingShots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=R6-Ring-ZH-Live lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
        }

        public static void BeginCold1()
        {
            started = true; finished = false; mode = 1; coldLoaded = false;
            pass = 0; fail = 0;
            phase = Phase.Cold1_VerifyAndTriggerReturns;
            phaseTick = Now();
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R6RingShots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=R6-Ring-ZH-Cold1 lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
        }

        public static void BeginCold2()
        {
            started = true; finished = false; mode = 2; coldLoaded = false;
            pass = 0; fail = 0;
            phase = Phase.Cold2_VerifyUnique;
            phaseTick = Now();
            Log.Message(Prefix + "START mode=R6-Ring-ZH-Cold2 lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
        }

        public static void OnColdLoaded()
        {
            if (mode == 0 || finished) return;
            coldLoaded = true;
            phaseTick = Now();
            Log.Message(Prefix + "COLD_LOADED mode=" + mode + " tick=" + phaseTick);
        }

        public static void Update()
        {
            if (!started || finished || Find.TickManager == null) return;
            if (phase == Phase.ShotRings4Dir || phase == Phase.ShotTimedStatue)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                if (FiScrollPos != null) FiScrollPos.SetValue(null, new Vector2(0f, 0f));
                shotFrames++;
                string fileName = phase == Phase.ShotRings4Dir
                    ? "R6_ZH_Ring_4Dir_And_Inspect.png"
                    : "R6_ZH_TimedStatue_Inspect.png";
                string fullPath = Path.Combine(shotsDir, fileName);
                if (shotFrames == 10)
                {
                    ScreenCapture.CaptureScreenshot(fullPath);
                }
                else if (shotFrames >= 22)
                {
                    bool ready = File.Exists(fullPath) && new FileInfo(fullPath).Length > 2000;
                    if (ready || shotFrames >= 90)
                    {
                        Check("R6_RING_SHOT_" + phase.ToString().ToUpperInvariant(), ready,
                            "file=" + fileName + " bytes=" + (ready ? new FileInfo(fullPath).Length : 0));
                        shotFrames = 0;
                        if (Find.Selector != null) Find.Selector.ClearSelection();
                        phase = phase == Phase.ShotRings4Dir
                            ? Phase.RunEligibilityWillingnessAndInterrupts
                            : Phase.StartRealChain2Marble;
                        phaseTick = Now();
                    }
                }
                return;
            }
            Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
        }

        public static void Tick()
        {
            if (!started || finished) return;
            if (mode != 0 && !coldLoaded) return;
            try
            {
                switch (phase)
                {
                    case Phase.WaitReady:
                        if (Now() - phaseTick < 15) return;
                        phase = Phase.AuditLangDefPlacementAndBuild;
                        break;
                    case Phase.AuditLangDefPlacementAndBuild: StepAuditLangDefPlacementAndBuild(); break;
                    case Phase.WaitPowerReady:
                        CompPowerTrader rpt = ringN != null ? ringN.GetComp<CompPowerTrader>() : null;
                        if (Now() - phaseTick < 400 && (rpt == null || !rpt.PowerOn)) return;
                        SetRingMaterial(ringN, "MEASFR_Gold");
                        FocusAndSelect(ringN);
                        Info("R6_ZH_RING_INSPECT", (ringN.GetInspectString() ?? "").Replace("\n", " | "));
                        shotFrames = 0;
                        phase = Phase.ShotRings4Dir;
                        break;
                    case Phase.RunEligibilityWillingnessAndInterrupts: StepEligibilityWillingnessAndInterrupts(); break;
                    case Phase.WaitInterruptChecks:
                        if (Now() - phaseTick < 15) return;
                        phase = Phase.StartRealChain1Gold;
                        phaseTick = Now();
                        break;
                    case Phase.StartRealChain1Gold: StepStartRealChain1Gold(); break;
                    case Phase.WaitRealChain1Gold: StepWaitRealChain1Gold(); break;
                    case Phase.StartRealChain2Marble: StepStartRealChain2Marble(); break;
                    case Phase.WaitRealChain2Marble: StepWaitRealChain2Marble(); break;
                    case Phase.RunRecoveryLocationsAndMutex: StepRecoveryLocationsAndMutex(); break;
                    case Phase.WaitBlockedRecoveryUnblock: StepWaitBlockedRecoveryUnblock(); break;
                    case Phase.RunOffMapSetupAndSaveCold1: StepOffMapSetupAndSaveCold1(); break;

                    case Phase.Cold1_VerifyAndTriggerReturns:
                        if (Now() - phaseTick < 20) return;
                        StepCold1VerifyAndTriggerReturns();
                        break;
                    case Phase.Cold1_WaitBlockedUnblockAndPreDue: StepCold1WaitBlockedUnblockAndPreDue(); break;
                    case Phase.Cold1_SaveCold2: StepCold1SaveCold2(); break;

                    case Phase.Cold2_VerifyUnique:
                        if (Now() - phaseTick < 20) return;
                        StepCold2VerifyUnique();
                        break;
                    case Phase.Finish: Finish(); break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL EXCEPTION phase=" + phase + " | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        private static bool CallTryRequestFrom(Building_AsfrSolidificationRing ring, Pawn p, out string reason)
        {
            object[] args = new object[] { p, null };
            bool ok = (bool)MiTryRequestFrom.Invoke(ring, args);
            reason = args[1] as string;
            return ok;
        }

        private static bool CallCancelActiveRequest(Building_AsfrSolidificationRing ring, string reasonKey)
        {
            return (bool)MiCancelActiveRequest.Invoke(ring, new object[] { reasonKey, true, true });
        }

        private static void SetRingMaterial(Building_AsfrSolidificationRing ring, string matDefName)
        {
            FiSelectedMaterial.SetValue(ring, matDefName);
        }

        private static void FocusAndSelect(Thing target)
        {
            if (target == null || !target.Spawned) return;
            if (Find.CameraDriver != null)
            {
                Find.CameraDriver.JumpToCurrentMapLoc(target.Position.ToVector3Shifted());
                Find.CameraDriver.SetRootPosAndSize(target.Position.ToVector3Shifted(), 8.5f);
            }
            if (Find.Selector != null)
            {
                Find.Selector.ClearSelection();
                Find.Selector.Select(target, false, false);
            }
        }

        private static Pawn SpawnCleanColonist(IntVec3 cell, string nick, float age = 28f, Faction fac = null)
        {
            Pawn p = null;
            for (int t = 0; t < 20; t++)
            {
                Pawn cand = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, fac ?? Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    map.Tile, fixedBiologicalAge: age));
                if (!cand.WorkTypeIsDisabled(WorkTypeDefOf.Crafting) && !cand.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))
                {
                    p = cand;
                    break;
                }
            }
            if (p == null)
            {
                p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist, fac ?? Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    map.Tile, fixedBiologicalAge: age));
            }
            p.Name = new NameTriple(nick, nick, nick);
            if (p.health != null && p.health.hediffSet != null)
            {
                foreach (Hediff h in p.health.hediffSet.hediffs.ToList()) p.health.RemoveHediff(h);
            }
            if (p.workSettings != null && (fac == null || fac == Faction.OfPlayer))
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                p.workSettings.DisableAll();
                p.workSettings.SetPriority(WorkTypeDefOf.Crafting, 1);
                p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
                p.workSettings.SetPriority(WorkTypeDefOf.Construction, 1);
            }
            if (p.skills != null)
            {
                SkillRecord cr = p.skills.GetSkill(SkillDefOf.Crafting);
                if (cr != null) cr.Level = 10;
            }
            GenSpawn.Spawn(p, cell, map);
            if (p.needs != null)
            {
                if (p.needs.food != null) p.needs.food.CurLevel = 1f;
                if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
                if (p.needs.joy != null) p.needs.joy.CurLevel = 0.80f;
            }
            return p;
        }

        private static void MakePawnBoredOfOrdinaryJoyAndLowJoy(Pawn p)
        {
            if (p.needs == null || p.needs.joy == null) return;
            p.needs.joy.CurLevel = 0.12f;
            if (p.needs.joy.tolerances != null)
            {
                foreach (JoyKindDef jk in DefDatabase<JoyKindDef>.AllDefsListForReading)
                {
                    p.needs.joy.tolerances.Notify_JoyGained(10f, jk);
                }
            }
        }

        private static void AuditZhTranslationsZeroProjectErrors()
        {
            LoadedLanguage lang = LanguageDatabase.activeLanguage;
            bool isZh = lang != null && lang.folderName.IndexOf("Chinese", StringComparison.OrdinalIgnoreCase) >= 0;
            Check("R6_RING_ZH_LANG_ACTIVE", isZh, "lang=" + (lang != null ? lang.folderName : "null"));

            int total = 0, coreErrs = 0, asfrErrs = 0;
            if (lang != null)
            {
                FieldInfo fErr = typeof(LoadedLanguage).GetField("loadErrors", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (fErr != null && fErr.GetValue(lang) is List<string> le)
                {
                    foreach (string s in le)
                    {
                        total++;
                        string u = (s ?? "").ToUpperInvariant();
                        if (u.Contains("MEASFR") || u.Contains("ASFR")) asfrErrs++;
                        else if (u.Contains("MINDEXPANSION")) coreErrs++;
                    }
                }
                FieldInfo fDef = typeof(LoadedLanguage).GetField("defInjections", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (fDef != null && fDef.GetValue(lang) is IEnumerable pkgs)
                {
                    foreach (object pkg in pkgs)
                    {
                        if (pkg == null) continue;
                        FieldInfo fpe = pkg.GetType().GetField("loadErrors", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (fpe != null && fpe.GetValue(pkg) is List<string> pe)
                        {
                            foreach (string s in pe)
                            {
                                total++;
                                string u = (s ?? "").ToUpperInvariant();
                                if (u.Contains("MEASFR") || u.Contains("ASFR")) asfrErrs++;
                                else if (u.Contains("MINDEXPANSION")) coreErrs++;
                            }
                        }
                    }
                }
            }
            Check("R6_RING_ZH_TRANSLATION_ZERO_PROJECT_ERRORS", coreErrs == 0 && asfrErrs == 0,
                "total=" + total + " core=" + coreErrs + " asfr=" + asfrErrs);
        }

        private static void StepAuditLangDefPlacementAndBuild()
        {
            AuditZhTranslationsZeroProjectErrors();

            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            center = map.Center;
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                p.health.AddHediff(HediffDefOf.Anesthetic);
            }

            // 1. Live ThingDef & 15-material costList verification
            ThingDef ringDef = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_SolidificationRing");
            bool defOk = ringDef != null
                && ringDef.costList != null && ringDef.costList.Count == 15
                && ringDef.costList.Select(c => c.thingDef.defName).Distinct().Count() == 15
                && ringDef.costList.Any(c => c.thingDef.defName == "Steel" && c.count == 80)
                && ringDef.costList.Any(c => c.thingDef.defName == "Plasteel" && c.count == 30)
                && ringDef.costList.Any(c => c.thingDef.defName == "AIPersonaCore" && c.count == 1)
                && ringDef.costList.Any(c => c.thingDef.defName == "ComponentSpacer" && c.count == 4)
                && ringDef.costList.Any(c => c.thingDef.defName == "MEASFR_PetrifyingResin" && c.count == 100)
                && ringDef.costList.Any(c => c.thingDef.defName == "MEASFR_CatalystVial" && c.count == 1)
                && ringDef.costList.Any(c => c.thingDef.defName == "MEASFR_CatalystVial_Steel" && c.count == 1)
                && ringDef.costList.Any(c => c.thingDef.defName == "MEASFR_CatalystVial_Plasteel" && c.count == 1)
                && Math.Abs(ringDef.GetStatValueAbstract(StatDefOf.WorkToBuild) - 24000f) < 0.1f
                && ringDef.building != null && !ringDef.building.isEdifice && ringDef.building.isAttachment
                && ringDef.passability == Traversability.Standable;
            Check("R6_RING_DEF_AND_15_COSTLIST_EXACT", defOk,
                "found=" + (ringDef != null) + " costCount=" + (ringDef != null && ringDef.costList != null ? ringDef.costList.Count : -1));

            // Clear & build 13x13 walled concrete room with 4 cardinal walls + east door + power
            ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            int half = 6;
            for (int dz = -half - 4; dz <= half + 4; dz++)
            {
                for (int dx = -half - 4; dx <= half + 4; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    foreach (Thing t in c.GetThingList(map).ToList())
                    {
                        if (t is Pawn) continue;
                        if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                    }
                    map.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                    if (Math.Abs(dx) <= half && Math.Abs(dz) <= half)
                        map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                    else if (map.roofGrid != null && map.roofGrid.Roofed(c))
                        map.roofGrid.SetRoof(c, null);
                }
            }
            for (int dz = -half; dz <= half; dz++)
            {
                for (int dx = -half; dx <= half; dx++)
                {
                    if (Math.Abs(dx) != half && Math.Abs(dz) != half) continue;
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    bool isDoor = dx == half && dz == 0;
                    Thing b = ThingMaker.MakeThing(isDoor ? ThingDefOf.Door : ThingDefOf.Wall, marbleBlocks);
                    b.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(b, c, map);
                }
            }
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();

            // Power grid covering the whole gallery (4x VanometricPowerCell = 4000W > 4*400W rings + 700W smelter)
            // Conduits kept clear of ring placement cells (cellN/E/S/W) so rings connect wirelessly within 6 tiles
            ThingDef vano = DefDatabase<ThingDef>.GetNamedSilentFail("VanometricPowerCell") ?? DefDatabase<ThingDef>.GetNamed("WoodFiredGenerator");
            int[] pwrZs = new[] { -4, -1, 2, 5 };
            for (int i = 0; i < pwrZs.Length; i++)
            {
                Thing pwr = ThingMaker.MakeThing(vano); pwr.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(pwr, center + new IntVec3(-9, 0, pwrZs[i]), map);
            }
            ThingDef conduit = DefDatabase<ThingDef>.GetNamed("PowerConduit");
            for (int z = -4; z <= 5; z++)
            {
                Thing cd = ThingMaker.MakeThing(conduit); cd.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(cd, center + new IntVec3(-8, 0, z), map);
            }
            for (int x = -7; x <= 3; x++)
            {
                Thing cd = ThingMaker.MakeThing(conduit); cd.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(cd, center + new IntVec3(x, 0, 0), map);
            }
            for (int z = -3; z <= 3; z++)
            {
                if (z == 0) continue;
                Thing cd = ThingMaker.MakeThing(conduit); cd.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(cd, center + new IntVec3(0, 0, z), map);
            }

            // 2. Placement rules: 4 cardinal walls OK; door, no-wall, wrong-facing, overlap stand/ring rejected
            PlaceWorker pw = ringDef.PlaceWorkers.FirstOrDefault(w => w is PlaceWorker_AsfrSolidificationRing);
            IntVec3 cellN = center + new IntVec3(0, 0, half - 1);
            IntVec3 cellE = center + new IntVec3(half - 1, 0, 2);
            IntVec3 cellS = center + new IntVec3(0, 0, -(half - 1));
            IntVec3 cellW = center + new IntVec3(-(half - 1), 0, 2);
            IntVec3 cellDoor = center + new IntVec3(half - 1, 0, 0);
            bool okN = pw.AllowsPlacing(ringDef, cellN, Rot4.North, map).Accepted;
            bool okE = pw.AllowsPlacing(ringDef, cellE, Rot4.East, map).Accepted;
            bool okS = pw.AllowsPlacing(ringDef, cellS, Rot4.South, map).Accepted;
            bool okW = pw.AllowsPlacing(ringDef, cellW, Rot4.West, map).Accepted;
            bool rejDoor = !pw.AllowsPlacing(ringDef, cellDoor, Rot4.East, map).Accepted;
            bool rejNoWall = !pw.AllowsPlacing(ringDef, center, Rot4.North, map).Accepted;
            bool rejWrongRot = !pw.AllowsPlacing(ringDef, cellN, Rot4.South, map).Accepted;

            // Spawn stand & verify overlap rejection
            Thing standT = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand"), marbleBlocks);
            standT.SetFaction(Faction.OfPlayer);
            stand = GenSpawn.Spawn(standT, center + new IntVec3(2, 0, half - 1), map) as Building_AsfrDisplayStand;
            bool rejOverlapStand = !pw.AllowsPlacing(ringDef, stand.Position, Rot4.North, map).Accepted;

            // 3. Real Blueprint -> Frame -> 15-item shortage controls + complete delivery -> Real Ring!
            Blueprint_Build bp = GenConstruct.PlaceBlueprintForBuild(ringDef, cellN, map, Rot4.North, Faction.OfPlayer, null);
            bool bpPlaced = bp != null && bp.Spawned;
            // Shortage check: Steel 79, Plasteel 29, missing PersonaCore, 10x same-material Marble vial
            Frame frame = null;
            bool frameCreated = false;
            bool steel79Incomplete = false;
            bool plasteel29Incomplete = false;
            bool noCoreIncomplete = false;
            bool same10VialsIncomplete = false;
            bool full15Complete = false;
            if (bpPlaced)
            {
                Pawn builder = SpawnCleanColonist(center + new IntVec3(0, 0, 3), "R6建造者");
                // Deliver 79 steel -> blueprint converts to Frame, Steel still needed (1)
                frame = ThingMaker.MakeThing(ringDef.frameDef) as Frame;
                frame.SetFaction(Faction.OfPlayer);
                bp.Destroy(DestroyMode.Vanish);
                GenSpawn.Spawn(frame, cellN, map, Rot4.North);
                frameCreated = frame != null && frame.Spawned;

                // Test shortage: deliver all EXCEPT 1 Steel (79), 1 Plasteel (29), 0 PersonaCore, and 10x Marble vial instead of other 9
                Thing st79 = ThingMaker.MakeThing(ThingDefOf.Steel); st79.stackCount = 79;
                frame.resourceContainer.TryAdd(st79);
                steel79Incomplete = frame.TotalMaterialCost().Any(c => c.thingDef == ThingDefOf.Steel && frame.ThingCountNeeded(c.thingDef) == 1);

                Thing pl29 = ThingMaker.MakeThing(ThingDefOf.Plasteel); pl29.stackCount = 29;
                frame.resourceContainer.TryAdd(pl29);
                plasteel29Incomplete = frame.ThingCountNeeded(ThingDefOf.Plasteel) == 1;

                noCoreIncomplete = frame.ThingCountNeeded(DefDatabase<ThingDef>.GetNamed("AIPersonaCore")) == 1;

                Thing v10 = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial")); v10.stackCount = 10;
                frame.resourceContainer.TryAdd(v10);
                same10VialsIncomplete = frame.ThingCountNeeded(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial_Gold")) == 1
                    && frame.ThingCountNeeded(DefDatabase<ThingDef>.GetNamed("MEASFR_CatalystVial_Steel")) == 1;

                // Now complete ALL remaining exact 15 items (including Steel/Plasteel +1, Core, Resin 100, Spacer 4, remaining 9 vials)
                foreach (ThingDefCountClass req in frame.TotalMaterialCost())
                {
                    int need = frame.ThingCountNeeded(req.thingDef);
                    if (need > 0)
                    {
                        Thing item = ThingMaker.MakeThing(req.thingDef);
                        item.stackCount = need;
                        frame.resourceContainer.TryAdd(item);
                    }
                }
                bool zeroNeededNow = frame.TotalMaterialCost().All(c => frame.ThingCountNeeded(c.thingDef) <= 0);
                frame.CompleteConstruction(builder);
                ringN = cellN.GetThingList(map).OfType<Building_AsfrSolidificationRing>().FirstOrDefault();
                full15Complete = zeroNeededNow && ringN != null && ringN.Spawned;
                builder.Destroy(DestroyMode.Vanish);
            }

            bool rejOverlapRing = ringN != null && !pw.AllowsPlacing(ringDef, cellN, Rot4.North, map).Accepted;
            Check("R6_RING_PLACEMENT_4DIRS_AND_NEGATIVES",
                okN && okE && okS && okW && rejDoor && rejNoWall && rejWrongRot && rejOverlapStand && rejOverlapRing,
                "4dirs=" + (okN && okE && okS && okW) + " door=" + rejDoor + " noWall=" + rejNoWall
                + " wrongRot=" + rejWrongRot + " stand=" + rejOverlapStand + " ring=" + rejOverlapRing);
            Check("R6_RING_BUILD_SHORTAGES_AND_FULL_15_COMPLETION",
                bpPlaced && frameCreated && steel79Incomplete && plasteel29Incomplete && noCoreIncomplete && same10VialsIncomplete && full15Complete,
                "bp=" + bpPlaced + " st79=" + steel79Incomplete + " pl29=" + plasteel29Incomplete
                + " core=" + noCoreIncomplete + " same10=" + same10VialsIncomplete + " built=" + full15Complete);

            // Spawn E, S, W rings for 4-direction visual verification & secondary chains
            Thing rE = ThingMaker.MakeThing(ringDef); rE.SetFaction(Faction.OfPlayer);
            ringE = GenSpawn.Spawn(rE, cellE, map, Rot4.East) as Building_AsfrSolidificationRing;
            Thing rS = ThingMaker.MakeThing(ringDef); rS.SetFaction(Faction.OfPlayer);
            ringS = GenSpawn.Spawn(rS, cellS, map, Rot4.South) as Building_AsfrSolidificationRing;
            Thing rW = ThingMaker.MakeThing(ringDef); rW.SetFaction(Faction.OfPlayer);
            ringW = GenSpawn.Spawn(rW, cellW, map, Rot4.West) as Building_AsfrSolidificationRing;

            // Spawn smelter for reclamation mutual-exclusion tests
            Thing smT = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("ElectricSmelter"));
            smT.SetFaction(Faction.OfPlayer);
            smelter = GenSpawn.Spawn(smT, center + new IntVec3(-2, 0, -2), map, Rot4.South) as Building;

            map.powerNetManager.UpdatePowerNetsAndConnections_First();
            phase = Phase.WaitPowerReady;
            phaseTick = Now();
        }

        private static void StepEligibilityWillingnessAndInterrupts()
        {
            // 1. All 10 materials selectable + Gizmos & FloatMenu exist
            bool all10Ok = true;
            foreach (string mat in AsfrRingRules.SupportedMaterialDefNames)
            {
                SetRingMaterial(ringN, mat);
                if (!string.Equals(ringN.SelectedMaterialDefName, mat, StringComparison.Ordinal)) all10Ok = false;
            }
            SetRingMaterial(ringN, "MEASFR_Gold");
            int gizmoCount = ringN.GetGizmos().Count();
            Pawn probePawn = SpawnCleanColonist(center + new IntVec3(0, 0, 2), "R6测试员");
            bool hasFloatMenu = ringN.GetFloatMenuOptions(probePawn).Any();
            Check("R6_RING_ALL_10_MATERIALS_AND_PLAYER_ENTRY_UI",
                all10Ok && gizmoCount >= 2 && hasFloatMenu,
                "all10=" + all10Ok + " gizmos=" + gizmoCount + " floatMenu=" + hasFloatMenu);

            // 2. Hard eligibility rejections: juvenile, anesthetized, drafted, hostile, already solidifying
            string reason;
            Pawn juv = SpawnCleanColonist(center + new IntVec3(-1, 0, 2), "R6幼年", 8f);
            bool rejJuv = !CallTryRequestFrom(ringN, juv, out reason);
            juv.Destroy(DestroyMode.Vanish);

            probePawn.health.AddHediff(HediffDefOf.Anesthetic);
            bool rejAnes = !CallTryRequestFrom(ringN, probePawn, out reason);
            foreach (Hediff h in probePawn.health.hediffSet.hediffs.ToList()) probePawn.health.RemoveHediff(h);

            if (probePawn.drafter != null) probePawn.drafter.Drafted = true;
            bool rejDraft = !CallTryRequestFrom(ringN, probePawn, out reason);
            if (probePawn.drafter != null) probePawn.drafter.Drafted = false;

            Pawn hostile = SpawnCleanColonist(center + new IntVec3(1, 0, 2), "R6敌对", 28f, Faction.OfPirates);
            bool rejHostile = !CallTryRequestFrom(ringN, hostile, out reason);
            hostile.Destroy(DestroyMode.Vanish);

            AsfrApi.Apply(probePawn, "MEASFR_Marble", 0.30f, AsfrSolidificationRules.SourceDebugKey, true);
            bool rejAlready = !CallTryRequestFrom(ringN, probePawn, out reason);
            foreach (Hediff h in probePawn.health.hediffSet.hediffs.ToList()) probePawn.health.RemoveHediff(h);

            Check("R6_RING_HARD_ELIGIBILITY_REJECTIONS",
                rejJuv && rejAnes && rejDraft && rejHostile && rejAlready && !ringN.HasActiveRequest,
                "juv=" + rejJuv + " anes=" + rejAnes + " draft=" + rejDraft + " hostile=" + rejHostile + " already=" + rejAlready);

            // 3. Independent willingness rules: high Joy rejected; low Joy with ordinary joy rejected; low Joy bored accepted & deterministic
            probePawn.needs.joy.CurLevel = 0.85f;
            string rHigh;
            bool rejHighJoy = !CallTryRequestFrom(ringN, probePawn, out rHigh) && rHigh == AsfrRingRules.WhyAlreadySatisfied;

            // Repeat click deterministic check
            string rHigh2;
            bool detHigh = !CallTryRequestFrom(ringN, probePawn, out rHigh2) && rHigh2 == rHigh;

            // Low Joy with ChessTable available in room -> PrefersOrdinaryJoy
            Thing chess = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("ChessTable"), ThingDefOf.Steel);
            chess.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(chess, center + new IntVec3(-2, 0, 2), map);
            probePawn.needs.joy.CurLevel = 0.10f;
            string rOrd;
            bool rejOrd = !CallTryRequestFrom(ringN, probePawn, out rOrd) && rOrd == AsfrRingRules.WhyPrefersOrdinaryJoy;
            chess.Destroy(DestroyMode.Vanish);

            // Low Joy + bored of ordinary joy -> Accepts! Then test withdrawal + drafted + power cut clean rollback
            MakePawnBoredOfOrdinaryJoyAndLowJoy(probePawn);
            string rAcc;
            bool accWithdraw = CallTryRequestFrom(ringN, probePawn, out rAcc) && ringN.HasActiveRequest;
            bool withdrawnOk = accWithdraw && CallCancelActiveRequest(ringN, AsfrRingRules.ReasonWithdrawn) && !ringN.HasActiveRequest;

            // Test power cut cancellation
            bool accPower = CallTryRequestFrom(ringN, probePawn, out rAcc) && ringN.HasActiveRequest;
            CompPowerTrader cpt = ringN.GetComp<CompPowerTrader>();
            if (cpt != null) cpt.PowerOn = false;
            // Tick ring once
            typeof(Building_AsfrSolidificationRing).GetMethod("Tick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(ringN, null);
            bool powerCancelOk = accPower && !ringN.HasActiveRequest;
            if (cpt != null) cpt.PowerOn = true;

            // Verify zero residual hediff / history after all rejections & cancellations
            Hediff_AsfrSolidification resSolid;
            bool cleanAfterCancels = !AsfrApi.TryGet(probePawn, out resSolid);
            Check("R6_RING_WILLINGNESS_DETERMINISM_AND_PRECOMMIT_CANCELS",
                rejHighJoy && detHigh && rejOrd && withdrawnOk && powerCancelOk && cleanAfterCancels,
                "high=" + rejHighJoy + "(" + rHigh + ") det=" + detHigh + " ord=" + rejOrd + "(" + rOrd
                + ") withdraw=" + withdrawnOk + " pwrCancel=" + powerCancelOk + " clean=" + cleanAfterCancels);
            probePawn.Destroy(DestroyMode.Vanish);

            phase = Phase.WaitInterruptChecks;
            phaseTick = Now();
        }

        private static void StepStartRealChain1Gold()
        {
            pChain1 = SpawnCleanColonist(center + new IntVec3(0, 0, 2), "R6环体验甲");
            MakePawnBoredOfOrdinaryJoyAndLowJoy(pChain1);
            SetRingMaterial(ringN, "MEASFR_Gold");
            string reason;
            bool reqOk = CallTryRequestFrom(ringN, pChain1, out reason);
            // Switch ring selected material to Marble mid-job to verify active request stays Gold (no cross-order contamination)
            SetRingMaterial(ringN, "MEASFR_Marble");
            bool snapshotKept = ringN.ActiveRequest != null && ringN.ActiveRequest.materialDefName == "MEASFR_Gold";
            Check("R6_RING_CHAIN1_GOLD_REAL_CONSENT_AND_MATERIAL_SNAPSHOT",
                reqOk && snapshotKept,
                "req=" + reqOk + " reason=" + (reason ?? "none") + " snap=" + (ringN.ActiveRequest != null ? ringN.ActiveRequest.materialDefName : "null"));
            phase = Phase.WaitRealChain1Gold;
            phaseTick = Now();
        }

        private static int chain1MaxWorkDone = -1;

        private static string DumpRecentMessages()
        {
            FieldInfo fi = typeof(Messages).GetField("liveMessages", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (fi == null) return "noField";
            var list = fi.GetValue(null) as System.Collections.IEnumerable;
            if (list == null) return "null";
            List<string> texts = new List<string>();
            foreach (object m in list)
            {
                if (m == null) continue;
                FieldInfo ft = m.GetType().GetField("text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (ft != null) texts.Add(ft.GetValue(m) as string ?? "");
            }
            return string.Join(" || ", texts);
        }

        private static void StepWaitRealChain1Gold()
        {
            if (ringN.ActiveRequest != null && ringN.ActiveRequest.workTicksDone > chain1MaxWorkDone)
            {
                chain1MaxWorkDone = ringN.ActiveRequest.workTicksDone;
            }
            if (Now() - phaseTick < 1500 && ringN.HasActiveRequest) return;

            Info("CHAIN1_DIAG", "elapsed=" + (Now() - phaseTick)
                + " hasReq=" + ringN.HasActiveRequest
                + " maxWorkDone=" + chain1MaxWorkDone
                + " pPos=" + (pChain1 != null ? pChain1.Position.ToString() : "null")
                + " rPos=" + ringN.Position.ToString()
                + " pSpawned=" + (pChain1 != null && pChain1.Spawned)
                + " pJob=" + (pChain1 != null && pChain1.CurJob != null ? pChain1.CurJob.def.defName : "null")
                + " msgs=" + DumpRecentMessages());

            bool matFound = Thing_AsfrLivingStatue.TryGetStatueForPawn(pChain1, out stChain1);
            AsfrTimedRecoveryRecord rec = GameComponent_AsfrTimedRecovery.Current != null
                ? GameComponent_AsfrTimedRecovery.Current.FindRecord(stChain1) : null;
            bool exactCell = matFound && stChain1 != null && stChain1.Spawned && stChain1.Position == ringN.Position;
            bool goldMat = matFound && stChain1.StoredMaterialDefName == "MEASFR_Gold";
            bool timedOk = rec != null && rec.dueTick == rec.sealedTick + 60000 && rec.originalPawnId == pChain1.thingIDNumber;

            // Wall removal behind ringN AFTER completion must NOT destroy stChain1!
            IntVec3 wallCell = ringN.Position + new IntVec3(0, 0, 1);
            Building wall = wallCell.GetEdifice(map);
            if (wall != null && !wall.Destroyed) wall.Destroy(DestroyMode.Deconstruct);
            bool statueSurvivedWallRemoval = stChain1 != null && !stChain1.Destroyed && stChain1.Spawned && stChain1.HasInnerPawn;

            string timedInspect = stChain1 != null ? (stChain1.GetInspectString() ?? "") : "";
            bool noUidLeak = !timedInspect.Contains("MEASFR-ST-") && !timedInspect.Contains("{0}");
            Info("R6_ZH_TIMED_STATUE_INSPECT", timedInspect.Replace("\n", " | "));

            Check("R6_RING_CHAIN1_EXACT_CELL_TIMED_60000_AND_WALL_SURVIVAL",
                exactCell && goldMat && timedOk && statueSurvivedWallRemoval && noUidLeak,
                "exactCell=" + exactCell + " gold=" + goldMat + " due=" + (rec != null ? rec.dueTick : -1)
                + " wallSurv=" + statueSurvivedWallRemoval + " noLeak=" + noUidLeak);

            FocusAndSelect(stChain1);
            shotFrames = 0;
            phase = Phase.ShotTimedStatue;
        }

        private static void StepStartRealChain2Marble()
        {
            pChain2 = SpawnCleanColonist(center + new IntVec3(2, 0, 2), "R6环体验乙");
            MakePawnBoredOfOrdinaryJoyAndLowJoy(pChain2);
            SetRingMaterial(ringE, "MEASFR_Marble");
            string reason;
            bool reqOk = CallTryRequestFrom(ringE, pChain2, out reason);
            Check("R6_RING_CHAIN2_MARBLE_REAL_REQUEST", reqOk, "reason=" + (reason ?? "none"));
            phase = Phase.WaitRealChain2Marble;
            phaseTick = Now();
        }

        private static void StepWaitRealChain2Marble()
        {
            if (Now() - phaseTick < 1500 && ringE.HasActiveRequest) return;

            Info("CHAIN2_DIAG", "elapsed=" + (Now() - phaseTick)
                + " hasReq=" + ringE.HasActiveRequest
                + " workDone=" + (ringE.ActiveRequest != null ? ringE.ActiveRequest.workTicksDone : -1)
                + " pPos=" + (pChain2 != null ? pChain2.Position.ToString() : "null")
                + " rPos=" + ringE.Position.ToString()
                + " pSpawned=" + (pChain2 != null && pChain2.Spawned)
                + " pJob=" + (pChain2 != null && pChain2.CurJob != null ? pChain2.CurJob.def.defName : "null")
                + " ringInspect=" + (ringE.GetInspectString() ?? "").Replace("\n", " | "));

            bool matFound = Thing_AsfrLivingStatue.TryGetStatueForPawn(pChain2, out stChain2);
            AsfrTimedRecoveryRecord rec2 = GameComponent_AsfrTimedRecovery.Current.FindRecord(stChain2);
            Check("R6_RING_CHAIN2_MARBLE_COMPLETED_EXACT_CELL",
                matFound && stChain2.Spawned && stChain2.Position == ringE.Position
                && stChain2.StoredMaterialDefName == "MEASFR_Marble"
                && rec2 != null && rec2.dueTick == rec2.sealedTick + 60000,
                "mat=" + (stChain2 != null ? stChain2.StoredMaterialDefName : "null") + " due=" + (rec2 != null ? rec2.dueTick : -1));

            phase = Phase.RunRecoveryLocationsAndMutex;
            phaseTick = Now();
        }

        private static void StepRecoveryLocationsAndMutex()
        {
            GameComponent_AsfrTimedRecovery timedComp = GameComponent_AsfrTimedRecovery.Current;
            int now = Now();

            // 1. Ordinary statue control: NO timed record!
            Pawn pOrd = SpawnCleanColonist(center + new IntVec3(-3, 0, -3), "R6普通像");
            if (pOrd.apparel != null) pOrd.apparel.DestroyAll(DestroyMode.Vanish);
            AsfrApi.Apply(pOrd, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stOrd;
            GameComponent_AsfrMigration.TryMaterializePawn(pOrd, out stOrd, map, center + new IntVec3(-3, 0, -3));
            bool ordNoTimer = timedComp.FindRecord(stOrd) == null;
            stOrd.Destroy(DestroyMode.Vanish);
            Check("R6_RING_ORDINARY_STATUE_HAS_NO_TIMER", ordNoTimer);

            // 2. Boundary injection: mount timed statue on DisplayStand, test dueTick-1 (not yet) -> dueTick (recovers, unbinds stand, +Joy once!)
            bool standFallback = false;
            if (stChain1 == null || stChain1.Destroyed)
            {
                standFallback = true;
                if (pChain1.apparel != null) pChain1.apparel.DestroyAll(DestroyMode.Vanish);
                AsfrApi.Apply(pChain1, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
                GameComponent_AsfrMigration.TryMaterializePawn(pChain1, out stChain1, map, stand.Position);
                AsfrRingRequest fbReq1 = new AsfrRingRequest { requestId = "fb1", ringThingId = ringN.thingIDNumber, requesterPawnId = pChain1.thingIDNumber, materialDefName = "MEASFR_Gold" };
                typeof(GameComponent_AsfrTimedRecovery).GetMethod("ScheduleFor", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { stChain1, fbReq1, now, null });
                Info("R6_ZH_TIMED_STATUE_INSPECT_FALLBACK", (stChain1.GetInspectString() ?? "").Replace("\n", " | "));
            }
            stChain1.Position = stand.Position;
            stand.BindDisplayedStatue(stChain1, "R6展台定时测试");
            AsfrTimedRecoveryRecord rec1 = timedComp.FindRecord(stChain1);
            rec1.sealedTick = Math.Max(1, now - 100);
            rec1.dueTick = now + 2;
            bool notYetAtMinus1 = !GameComponent_AsfrTimedRecovery.IsRecoveryDueForStatue(stChain1, now + 1);
            // Set dueTick = now (keeping 0 < sealedTick < dueTick well-formed) and tick timedComp
            rec1.dueTick = now;
            float joyBefore = pChain1.needs != null && pChain1.needs.joy != null ? pChain1.needs.joy.CurLevel : -1f;
            MiGameTickTimed.Invoke(timedComp, null);
            bool rec1Done = pChain1.Spawned && !pChain1.Dead && stChain1.Destroyed
                && !stand.HasDisplayedStatue && timedComp.FindRecord(stChain1) == null;
            float joyAfter = pChain1.needs != null && pChain1.needs.joy != null ? pChain1.needs.joy.CurLevel : -1f;
            Hediff_AsfrSolidification hAfter1;
            bool noHediff1 = !AsfrApi.TryGet(pChain1, out hAfter1);
            idRecovered1 = pChain1.thingIDNumber;
            joyRecovered1AtSave = joyAfter;
            Check("R6_RING_STAND_BOUNDARY_DUE_RECOVERY_AND_JOY_ONCE",
                notYetAtMinus1 && rec1Done && noHediff1 && joyAfter > joyBefore + 0.35f,
                "source=" + (standFallback ? "DirectScheduleFallback" : "RealChain1") + " minus1=" + notYetAtMinus1 + " recDone=" + rec1Done + " noHediff=" + noHediff1
                + " joy=" + joyBefore.ToString("F2", CultureInfo.InvariantCulture) + "->" + joyAfter.ToString("F2", CultureInfo.InvariantCulture));

            // 3. Same-tick Reclamation vs TimedRecovery mutual exclusion (recovery wins!)
            Pawn pMux = SpawnCleanColonist(center + new IntVec3(-2, 0, 0), "R6互斥甲");
            if (pMux.apparel != null) pMux.apparel.DestroyAll(DestroyMode.Vanish);
            AsfrApi.Apply(pMux, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stMux;
            GameComponent_AsfrMigration.TryMaterializePawn(pMux, out stMux, map, center + new IntVec3(-2, 0, 0));
            AsfrRingRequest fakeReq = new AsfrRingRequest { requestId = "mux1", ringThingId = ringS.thingIDNumber, requesterPawnId = pMux.thingIDNumber, materialDefName = "MEASFR_Gold" };
            string terr;
            typeof(GameComponent_AsfrTimedRecovery).GetMethod("ScheduleFor", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { stMux, fakeReq, now, null });
            AsfrTimedRecoveryRecord recMux = timedComp.FindRecord(stMux);
            recMux.sealedTick = Math.Max(1, now - 100);
            recMux.dueTick = now; // Due right now!
            AsfrReclamationOrder muxOrd;
            string muxReason;
            AsfrReclamationMaterialSpec muxSpec;
            AsfrReclamationRules.TryResolveStatueSpec(stMux, out muxSpec, out muxReason);
            bool reclaimRefused = !AsfrReclamationUi.TryCreateOrder(pChain1, stMux, muxSpec, out muxOrd, out muxReason)
                && muxReason == AsfrReclamationReasons.TimedRecoveryDue;
            MiGameTickTimed.Invoke(timedComp, null);
            bool muxRecoveredAlive = pMux.Spawned && !pMux.Dead && stMux.Destroyed;
            Check("R6_RING_SAME_TICK_EXPIRED_RECOVERY_WINS_OVER_RECLAMATION",
                reclaimRefused && muxRecoveredAlive,
                "reclaimRefused=" + reclaimRefused + "(" + muxReason + ") alive=" + muxRecoveredAlive);
            pMux.Destroy(DestroyMode.Vanish);

            // 4. Post-death (DeathCommitted) across dueTick NEVER resurrects!
            IntVec3 deadCell = center + new IntVec3(3, 0, -3);
            Pawn pDead = SpawnCleanColonist(deadCell, "R6已死不复活");
            if (pDead.apparel != null) pDead.apparel.DestroyAll(DestroyMode.Vanish);
            AsfrApi.Apply(pDead, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stDead;
            GameComponent_AsfrMigration.TryMaterializePawn(pDead, out stDead, map, deadCell);
            AsfrRingRequest reqDead = new AsfrRingRequest { requestId = "dead1", ringThingId = ringS.thingIDNumber, requesterPawnId = pDead.thingIDNumber, materialDefName = "MEASFR_Gold" };
            typeof(GameComponent_AsfrTimedRecovery).GetMethod("ScheduleFor", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { stDead, reqDead, now, null });
            AsfrReclamationOrder ordDead;
            AsfrReclamationMaterialSpec specDead;
            AsfrReclamationRules.TryResolveStatueSpec(stDead, out specDead, out terr);
            AsfrReclamationUi.TryCreateOrder(pChain1, stDead, specDead, out ordDead, out terr);
            AsfrReclamationRecord rDead = new AsfrReclamationRecord { order = ordDead, phase = AsfrReclamationPhase.DeathCommitting, originalPawn = pDead };
            GameComponent_AsfrReclamation.Current.RegisterRecord(rDead);
            GameComponent_AsfrReclamation.Current.BeginDeathCommit(rDead, pChain1, stDead);
            MiGameTickTimed.Invoke(timedComp, null);
            bool stayedDead = pDead.Dead && rDead.phase == AsfrReclamationPhase.Completed && timedComp.FindRecord(stDead) == null;
            Check("R6_RING_POST_DEATH_COMMIT_CANCELS_TIMER_NEVER_RESURRECTS",
                stayedDead, "dead=" + pDead.Dead + " phase=" + rDead.phase);

            // 5. Blocked landing cell: surround stChain2 (3x3 walls) -> dueTick = now -> WaitForSafeLanding -> unblock next phase!
            IntVec3 blkCenter = center + new IntVec3(0, 0, -3);
            if (stChain2 == null || stChain2.Destroyed)
            {
                if (pChain2.apparel != null) pChain2.apparel.DestroyAll(DestroyMode.Vanish);
                AsfrApi.Apply(pChain2, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
                GameComponent_AsfrMigration.TryMaterializePawn(pChain2, out stChain2, map, blkCenter);
                AsfrRingRequest fbReq2 = new AsfrRingRequest { requestId = "fb2", ringThingId = ringE.thingIDNumber, requesterPawnId = pChain2.thingIDNumber, materialDefName = "MEASFR_Marble" };
                typeof(GameComponent_AsfrTimedRecovery).GetMethod("ScheduleFor", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { stChain2, fbReq2, now, null });
            }
            stChain2.Position = blkCenter;
            ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            blockWalls.Clear();
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    IntVec3 wc = blkCenter + new IntVec3(dx, 0, dz);
                    if (wc.GetEdifice(map) == null)
                    {
                        Building w = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, marbleBlocks), wc, map) as Building;
                        if (w != null) blockWalls.Add(w);
                    }
                }
            }
            // Also block blkCenter itself with a wall? No, statue is on blkCenter; use DropCellGateHook OR surround 3x3 + verify WaitForSafeLanding!
            // Set DropCellGateHook to false for 1 tick to simulate fully blocked landing cleanly
            Type hooksType = typeof(GameComponent_AsfrTimedRecovery).Assembly.GetType("MindExpansion.ASFR.AsfrTimedRecoveryTestHooks");
            PropertyInfo piGate = hooksType.GetProperty("DropCellGateHook", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            piGate.SetValue(null, (Func<IntVec3, Map, bool>)((c, m) => false));
            AsfrTimedRecoveryRecord rec2 = timedComp.FindRecord(stChain2);
            int origDue2 = now;
            rec2.sealedTick = Math.Max(1, origDue2 - 100);
            rec2.dueTick = origDue2;
            MiGameTickTimed.Invoke(timedComp, null);
            bool waitedOnBlock = stChain2.Spawned && !stChain2.Destroyed && timedComp.FindRecord(stChain2) != null && rec2.dueTick == origDue2;
            Check("R6_RING_BLOCKED_LANDING_WAITS_AND_PRESERVES_DUETICK", waitedOnBlock,
                "spawned=" + stChain2.Spawned + " dueKept=" + (rec2.dueTick == origDue2));

            // Release gate -> should recover immediately next phase!
            piGate.SetValue(null, null);
            foreach (Building w in blockWalls) if (w != null && !w.Destroyed) w.Destroy(DestroyMode.Vanish);
            blockWalls.Clear();
            phase = Phase.WaitBlockedRecoveryUnblock;
            phaseTick = Now();
        }

        private static void StepWaitBlockedRecoveryUnblock()
        {
            if (Now() - phaseTick < 10) return;
            bool rec2Done = pChain2.Spawned && !pChain2.Dead && stChain2.Destroyed
                && GameComponent_AsfrTimedRecovery.Current.FindRecord(stChain2) == null;
            idRecovered2 = pChain2.thingIDNumber;
            Check("R6_RING_UNBLOCKED_LANDING_RECOVERS_IMMEDIATELY", rec2Done,
                "spawned=" + pChain2.Spawned + " dead=" + pChain2.Dead + " stDestroyed=" + stChain2.Destroyed);
            phase = Phase.RunOffMapSetupAndSaveCold1;
            phaseTick = Now();
        }

        private static void StepOffMapSetupAndSaveCold1()
        {
            int now = Now();
            GameComponent_AsfrTimedRecovery timedComp = GameComponent_AsfrTimedRecovery.Current;
            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            MethodInfo miSched = typeof(GameComponent_AsfrTimedRecovery).GetMethod("ScheduleFor", BindingFlags.Static | BindingFlags.NonPublic);

            // 1. Expired off-map in WorldComponent_AsfrCustody
            Pawn pCustExp = SpawnCleanColonist(center + new IntVec3(-3, 0, 2), "R6托管超期");
            if (pCustExp.apparel != null) pCustExp.apparel.DestroyAll(DestroyMode.Vanish);
            AsfrApi.Apply(pCustExp, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stCustExp;
            GameComponent_AsfrMigration.TryMaterializePawn(pCustExp, out stCustExp, map, center + new IntVec3(-3, 0, 2));
            miSched.Invoke(null, new object[] { stCustExp, new AsfrRingRequest { requestId = "custExp", ringThingId = ringW.thingIDNumber, requesterPawnId = pCustExp.thingIDNumber, materialDefName = "MEASFR_Gold" }, now, null });
            AsfrTimedRecoveryRecord rCustExp = timedComp.FindRecord(stCustExp);
            string custReason;
            custody.TryDepartToOffMapCustody(stCustExp, "R6SimEnemyCustody", out custReason);
            rCustExp.sealedTick = Math.Max(1, now - 600);
            rCustExp.dueTick = now - 500; // Already expired off-map (well-formed: 0 < sealedTick < dueTick)!
            uidOffCustody = stCustExp.StatueUid; idOffCustody = pCustExp.thingIDNumber; dueOffCustody = rCustExp.dueTick;

            // 2. Pre-due off-map in WorldComponent_AsfrCustody
            Pawn pCustPre = SpawnCleanColonist(center + new IntVec3(-3, 0, 1), "R6托管未到期");
            if (pCustPre.apparel != null) pCustPre.apparel.DestroyAll(DestroyMode.Vanish);
            AsfrApi.Apply(pCustPre, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stCustPre;
            GameComponent_AsfrMigration.TryMaterializePawn(pCustPre, out stCustPre, map, center + new IntVec3(-3, 0, 1));
            miSched.Invoke(null, new object[] { stCustPre, new AsfrRingRequest { requestId = "custPre", ringThingId = ringW.thingIDNumber, requesterPawnId = pCustPre.thingIDNumber, materialDefName = "MEASFR_Marble" }, now, null });
            AsfrTimedRecoveryRecord rCustPre = timedComp.FindRecord(stCustPre);
            custody.TryDepartToOffMapCustody(stCustPre, "R6SimEnemyPreDue", out custReason);
            rCustPre.sealedTick = Math.Max(1, now - 100);
            rCustPre.dueTick = now + 200; // Will return BEFORE dueTick in Cold1!
            uidPreDueCustody = stCustPre.StatueUid; idPreDueCustody = pCustPre.thingIDNumber; duePreDueCustody = rCustPre.dueTick;

            // 3. Expired off-map in friendly player Caravan
            Pawn pCar = SpawnCleanColonist(center + new IntVec3(-3, 0, -1), "R6远行超期");
            if (pCar.apparel != null) pCar.apparel.DestroyAll(DestroyMode.Vanish);
            AsfrApi.Apply(pCar, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue stCar;
            GameComponent_AsfrMigration.TryMaterializePawn(pCar, out stCar, map, center + new IntVec3(-3, 0, -1));
            miSched.Invoke(null, new object[] { stCar, new AsfrRingRequest { requestId = "carExp", ringThingId = ringW.thingIDNumber, requesterPawnId = pCar.thingIDNumber, materialDefName = "MEASFR_Gold" }, now, null });
            AsfrTimedRecoveryRecord rCar = timedComp.FindRecord(stCar);
            Pawn carrier = SpawnCleanColonist(center + new IntVec3(-3, 0, -2), "R6远行队员");
            stCar.DeSpawn(DestroyMode.Vanish);
            carrier.inventory.innerContainer.TryAdd(stCar);
            carrier.DeSpawn(DestroyMode.Vanish);
            Caravan caravan = CaravanMaker.MakeCaravan(new List<Pawn> { carrier }, Faction.OfPlayer, map.Tile, true);
            rCar.sealedTick = Math.Max(1, now - 600);
            rCar.dueTick = now - 500;
            uidCaravan = stCar.StatueUid; idCaravan = pCar.thingIDNumber; dueCaravan = rCar.dueTick;

            // Tick timed recovery once to verify NONE of the off-map expired statues teleported home or reset dueTick!
            MiGameTickTimed.Invoke(timedComp, null);
            bool offMapIntact = custody.IsInOffMapCustody(uidOffCustody) && rCustExp.dueTick == dueOffCustody
                && custody.IsInOffMapCustody(uidPreDueCustody) && rCustPre.dueTick == duePreDueCustody
                && caravan != null && !caravan.Destroyed && !stCar.Spawned && rCar.dueTick == dueCaravan;
            Check("R6_RING_OFFMAP_CUSTODY_AND_CARAVAN_EXPIRED_INTACT_NO_TELEPORT", offMapIntact,
                "custExp=" + custody.IsInOffMapCustody(uidOffCustody) + " custPre=" + custody.IsInOffMapCustody(uidPreDueCustody)
                + " carHeld=" + (caravan != null && !stCar.Spawned));

            // Save Cold1 + marker
            GameDataSaveLoader.SaveGame(SaveCold1);
            string markerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile);
            File.WriteAllLines(markerPath, new[]
            {
                uidOffCustody + "|" + idOffCustody + "|" + dueOffCustody,
                uidPreDueCustody + "|" + idPreDueCustody + "|" + duePreDueCustody,
                uidCaravan + "|" + idCaravan + "|" + dueCaravan,
                idRecovered1 + "|" + idRecovered2 + "|" + joyRecovered1AtSave.ToString("R", CultureInfo.InvariantCulture)
            }, new UTF8Encoding(false));
            Check("R6_RING_SAVED_COLD1", File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveCold1 + ".rws")));
            phase = Phase.Finish;
        }

        private static void ReadMarker()
        {
            string[] lines = File.ReadAllLines(Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFile), Encoding.UTF8);
            string[] a = lines[0].Split('|'); uidOffCustody = a[0]; idOffCustody = int.Parse(a[1]); dueOffCustody = int.Parse(a[2]);
            string[] b = lines[1].Split('|'); uidPreDueCustody = b[0]; idPreDueCustody = int.Parse(b[1]); duePreDueCustody = int.Parse(b[2]);
            string[] c = lines[2].Split('|'); uidCaravan = c[0]; idCaravan = int.Parse(c[1]); dueCaravan = int.Parse(c[2]);
            string[] d = lines[3].Split('|'); idRecovered1 = int.Parse(d[0]); idRecovered2 = int.Parse(d[1]);
            joyRecovered1AtSave = float.Parse(d[2], CultureInfo.InvariantCulture);
        }

        private static void StepCold1VerifyAndTriggerReturns()
        {
            ReadMarker();
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            center = map.Center;
            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            GameComponent_AsfrTimedRecovery timedComp = GameComponent_AsfrTimedRecovery.Current;

            Thing_AsfrLivingStatue heldExp = custody.FindHeldStatue(uidOffCustody);
            Thing_AsfrLivingStatue heldPre = custody.FindHeldStatue(uidPreDueCustody);
            AsfrTimedRecoveryRecord rExp = timedComp.FindRecord(heldExp);
            AsfrTimedRecoveryRecord rPre = timedComp.FindRecord(heldPre);
            Check("R6_COLD1_OFFMAP_EXPIRED_SURVIVED_SCRIBE_EXACT_DUETICK",
                heldExp != null && rExp != null && rExp.dueTick == dueOffCustody && heldExp.OriginalPawnId == idOffCustody
                && heldPre != null && rPre != null && rPre.dueTick == duePreDueCustody && heldPre.OriginalPawnId == idPreDueCustody,
                "expDue=" + (rExp != null ? rExp.dueTick : -1) + "/" + dueOffCustody
                + " preDue=" + (rPre != null ? rPre.dueTick : -1) + "/" + duePreDueCustody);

            // 1. Return expired custody statue onto blocked landing -> waits -> will unblock!
            Type hooksType = typeof(GameComponent_AsfrTimedRecovery).Assembly.GetType("MindExpansion.ASFR.AsfrTimedRecoveryTestHooks");
            PropertyInfo piGate = hooksType.GetProperty("DropCellGateHook", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            piGate.SetValue(null, (Func<IntVec3, Map, bool>)((c, m) => false));
            string retReason;
            bool retExp = custody.TryReturnFromOffMapCustody(uidOffCustody, map, center + new IntVec3(-2, 0, 2), out coldBlockedStatue, out retReason);
            MiGameTickTimed.Invoke(timedComp, null);
            bool blockedAfterReturn = retExp && coldBlockedStatue != null && coldBlockedStatue.Spawned && !coldBlockedStatue.Destroyed
                && timedComp.FindRecord(coldBlockedStatue) != null && rExp.dueTick == dueOffCustody;
            Check("R6_COLD1_RETURN_ON_BLOCKED_LANDING_WAITS_THEN_RETRIES", blockedAfterReturn,
                "ret=" + retExp + " spawned=" + (coldBlockedStatue != null && coldBlockedStatue.Spawned));
            piGate.SetValue(null, null);

            // 2. Return pre-due custody statue BEFORE dueTick -> stays sealed until orig dueTick!
            Thing_AsfrLivingStatue retPreSt;
            bool retPre = custody.TryReturnFromOffMapCustody(uidPreDueCustody, map, center + new IntVec3(2, 0, -2), out retPreSt, out retReason);
            bool stillSealedBeforeDue = retPre && retPreSt != null && retPreSt.Spawned && Now() < duePreDueCustody;
            Check("R6_COLD1_PRE_DUE_RETURN_STAYS_SEALED_UNTIL_ORIG_DUE", stillSealedBeforeDue,
                "ret=" + retPre + " now=" + Now() + " due=" + duePreDueCustody);

            // 3. Return expired friendly caravan statue to home map -> recovers immediately!
            Caravan car = Find.WorldObjects.Caravans.FirstOrDefault(cv => cv != null && !cv.Destroyed);
            Pawn carPawn = car != null ? car.PawnsListForReading.FirstOrDefault() : null;
            Thing_AsfrLivingStatue stCar = carPawn != null && carPawn.inventory != null
                ? carPawn.inventory.innerContainer.OfType<Thing_AsfrLivingStatue>().FirstOrDefault(s => s.StatueUid == uidCaravan) : null;
            bool carFound = stCar != null;
            if (carFound)
            {
                carPawn.inventory.innerContainer.Remove(stCar);
                GenSpawn.Spawn(stCar, center + new IntVec3(1, 0, -1), map);
                car.Destroy();
            }
            Check("R6_COLD1_CARAVAN_STATUE_RETURNED_TO_MAP", carFound, "found=" + carFound);

            phase = Phase.Cold1_WaitBlockedUnblockAndPreDue;
            phaseTick = Now();
        }

        private static void StepCold1WaitBlockedUnblockAndPreDue()
        {
            if (Now() < duePreDueCustody + 15) return;
            Pawn pExp = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == idOffCustody);
            Pawn pPre = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == idPreDueCustody);
            Pawn pCar = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == idCaravan);
            bool all3Recovered = pExp != null && !pExp.Dead && pPre != null && !pPre.Dead && pCar != null && !pCar.Dead
                && GameComponent_AsfrTimedRecovery.Current.Records.Count == 0;
            Check("R6_COLD1_ALL_RETURNED_STATUES_RECOVERED_AT_EXPECTED_TIMES", all3Recovered,
                "exp=" + (pExp != null) + " pre=" + (pPre != null) + " car=" + (pCar != null)
                + " remRecords=" + GameComponent_AsfrTimedRecovery.Current.Records.Count);
            phase = Phase.Cold1_SaveCold2;
        }

        private static void StepCold1SaveCold2()
        {
            GameDataSaveLoader.SaveGame(SaveCold2);
            Check("R6_COLD1_SAVED_COLD2", File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveCold2 + ".rws")));
            phase = Phase.Finish;
        }

        private static void StepCold2VerifyUnique()
        {
            ReadMarker();
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            int cnt1 = map.mapPawns.AllPawnsSpawned.Count(p => p.thingIDNumber == idRecovered1);
            int cnt2 = map.mapPawns.AllPawnsSpawned.Count(p => p.thingIDNumber == idRecovered2);
            int cntExp = map.mapPawns.AllPawnsSpawned.Count(p => p.thingIDNumber == idOffCustody);
            int cntPre = map.mapPawns.AllPawnsSpawned.Count(p => p.thingIDNumber == idPreDueCustody);
            int cntCar = map.mapPawns.AllPawnsSpawned.Count(p => p.thingIDNumber == idCaravan);
            int remRecords = GameComponent_AsfrTimedRecovery.Current.Records.Count;
            int remStatues = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.LivingStatueDefName)).Count;
            Check("R6_COLD2_UNIQUE_PAWNS_ZERO_DUPLICATE_STATUES_OR_TIMERS",
                cnt1 == 1 && cnt2 == 1 && cntExp == 1 && cntPre == 1 && cntCar == 1 && remRecords == 0 && remStatues == 0,
                "counts=(" + cnt1 + "," + cnt2 + "," + cntExp + "," + cntPre + "," + cntCar + ") remRec=" + remRecords + " remStatues=" + remStatues);
            phase = Phase.Finish;
        }

        private static void Finish()
        {
            finished = true;
            phase = Phase.Done;
            Log.Message(Prefix + "SUMMARY mode=" + mode + " total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            Application.Quit();
        }
    }
}
