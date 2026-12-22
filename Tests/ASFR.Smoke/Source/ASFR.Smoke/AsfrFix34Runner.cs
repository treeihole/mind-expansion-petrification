using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// Work Order 34 opt-in isolated verification runner (Items A & B).
    /// Active ONLY when -me-asfr-smoke and one of the -me-asfr-fix34-* flags are passed
    /// inside a SandboxSave folder. Never runs in normal play.
    /// </summary>
    public static class AsfrFix34Runner
    {
        public const string Prefix = "[ASFR-Fix34] ";
        public const string SaveA = "Fix34_A_Reload";
        public const string SaveARepro = "Fix34_Repro_Display1";
        public const string SaveAReproAfter = "Fix34_A_Repro_AfterRemove";
        public const string SaveBRepro = "Fix34_Repro_Hair";

        private static readonly Type ScalpTintType = AccessTools.TypeByName("MindExpansion.ASFR.AsfrScalpTint");
        private static readonly Type RenderCacheSyncType = AccessTools.TypeByName("MindExpansion.ASFR.AsfrRenderCacheSync");
        private static readonly Type RenderColorType = AccessTools.TypeByName("MindExpansion.ASFR.AsfrRenderColor");
        private static readonly FieldInfo ScalpTintEnabledField =
            ScalpTintType != null ? AccessTools.Field(ScalpTintType, "ScalpTintEnabled") : null;
        private static readonly FieldInfo EnhancedSyncEnabledField =
            RenderCacheSyncType != null ? AccessTools.Field(RenderCacheSyncType, "EnhancedSyncEnabled") : null;
        private static readonly MethodInfo RefreshPawnMethod =
            RenderCacheSyncType != null ? AccessTools.Method(RenderCacheSyncType, "RefreshPawn") : null;
        private static readonly MethodInfo ResolveColorMethod =
            RenderColorType != null ? AccessTools.Method(RenderColorType, "Resolve", new[] { typeof(AsfrMaterialDef) }) : null;

        private static bool active;
        private static bool finished;
        private static int checkTotal;
        private static int checkOk;
        private static int checkFailed;
        private static readonly List<string> failures = new List<string>();
        private static float startReal;
        private static string modeTag = string.Empty;
        private static string shotsDir = string.Empty;

        // Shared screenshot state machine (separated state-change & capture frames)
        private static string pendingShotPath;
        private static int pendingShotFrames;
        private static bool waitingShotFile;
        private static float shotRequestedAt;
        private static Action afterShotAction;

        // Mode A state
        private static int aPhase;
        private static int aTickTarget;
        private static Building_AsfrDisplayStand aStand;
        private static Thing_AsfrLivingStatue aStatue;
        private static Pawn aVisitor;
        private static int aInitialHistoryCount;
        private static int aInitialPendingCount;

        // Mode A-Repro state
        private static int reproPhase;
        private static int reproTickTarget;
        private static Thing_AsfrLivingStatue reproStatue152770;
        private static Building_AsfrDisplayStand reproStand153034;

        // Mode B state
        private static int bPhase;
        private static bool bPendingMainThreadInit;
        private static int bTickTarget;
        private static Pawn bTargetPawn;
        private static Color bOrigSkinColor;
        private static Color bOrigHairColor;
        private static Pawn bHealthyControl;
        private static Color bHealthyOrigSkin;

        public static bool CanAutoLoad(string saveName)
        {
            try
            {
                return SmokeRunner.Enabled
                    && SmokeRunner.IsSandboxSavePathForVisual()
                    && File.Exists(GenFilePaths.FilePathForSavedGame(saveName));
            }
            catch
            {
                return false;
            }
        }

        private static void ResetState(string tag)
        {
            active = true;
            finished = false;
            checkTotal = 0;
            checkOk = 0;
            checkFailed = 0;
            failures.Clear();
            startReal = Time.realtimeSinceStartup;
            modeTag = tag;
            pendingShotPath = null;
            pendingShotFrames = 0;
            waitingShotFile = false;
            afterShotAction = null;
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "Fix34Shots");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=" + tag + " shotsDir=" + shotsDir);
        }

        private static void Check(bool cond, string id, string detail)
        {
            checkTotal++;
            if (cond)
            {
                checkOk++;
                Log.Message(Prefix + "CHECK PASS " + id + " " + detail);
            }
            else
            {
                checkFailed++;
                string msg = id + " " + detail;
                failures.Add(msg);
                Log.Error(Prefix + "CHECK FAIL " + msg);
            }
        }

        private static void Finish()
        {
            if (finished) return;
            finished = true;
            active = false;
            // Restore default production flags before exit.
            SetBFlags(true, true);
            string verdict = checkFailed == 0 && checkTotal > 0 ? "PASS" : "FAIL";
            Log.Message(Prefix + "SUMMARY mode=" + modeTag + " total=" + checkTotal + " ok=" + checkOk + " fail=" + checkFailed);
            if (verdict == "FAIL")
            {
                for (int i = 0; i < failures.Count; i++)
                {
                    Log.Error(Prefix + "FAILURE_DETAIL " + failures[i]);
                }
                Log.Error(Prefix + "RESULT=FAIL");
            }
            else
            {
                Log.Message(Prefix + "RESULT=PASS");
            }

            SmokeRunner.EndFix34();
        }

        private static void FocusCamera(IntVec3 cell, float size = 4.5f)
        {
            if (Find.CameraDriver != null)
            {
                Find.CameraDriver.JumpToCurrentMapLoc(cell);
                Find.CameraDriver.SetRootPosAndSize(cell.ToVector3Shifted(), size);
            }
        }

        private static void QueueShot(string filename, int waitFrames, Action onDone)
        {
            pendingShotPath = Path.Combine(shotsDir, filename);
            if (File.Exists(pendingShotPath))
            {
                try { File.Delete(pendingShotPath); } catch { }
            }

            pendingShotFrames = Math.Max(4, waitFrames);
            waitingShotFile = false;
            afterShotAction = onDone;
            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            }
        }

        private static bool PumpShotInUpdate()
        {
            if (string.IsNullOrEmpty(pendingShotPath))
            {
                return false;
            }

            if (Find.TickManager != null && Find.TickManager.CurTimeSpeed != TimeSpeed.Paused)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            }

            if (!waitingShotFile)
            {
                pendingShotFrames--;
                if (pendingShotFrames <= 0)
                {
                    ScreenCapture.CaptureScreenshot(pendingShotPath);
                    waitingShotFile = true;
                    shotRequestedAt = Time.realtimeSinceStartup;
                    Log.Message(Prefix + "SHOT_REQ " + Path.GetFileName(pendingShotPath));
                }
                return true;
            }

            float elapsed = Time.realtimeSinceStartup - shotRequestedAt;
            if (File.Exists(pendingShotPath) && new FileInfo(pendingShotPath).Length > 1024 && elapsed >= 0.2f)
            {
                Log.Message(Prefix + "SHOT_OK " + Path.GetFileName(pendingShotPath) + " bytes=" + new FileInfo(pendingShotPath).Length);
                Action next = afterShotAction;
                pendingShotPath = null;
                waitingShotFile = false;
                afterShotAction = null;
                if (next != null) next();
                return true;
            }

            if (elapsed > 15f)
            {
                Check(false, "SHOT_TIMEOUT", Path.GetFileName(pendingShotPath));
                Action next = afterShotAction;
                pendingShotPath = null;
                waitingShotFile = false;
                afterShotAction = null;
                if (next != null) next();
                return true;
            }

            return true;
        }

        private static void SetBFlags(bool scalpTint, bool enhancedSync)
        {
            if (ScalpTintEnabledField != null) ScalpTintEnabledField.SetValue(null, scalpTint);
            if (EnhancedSyncEnabledField != null) EnhancedSyncEnabledField.SetValue(null, enhancedSync);
        }

        private static void InvokeRefresh(Pawn pawn)
        {
            if (RefreshPawnMethod != null && pawn != null)
            {
                RefreshPawnMethod.Invoke(null, new object[] { pawn });
            }
        }

        private static Color ResolveMaterialColor(AsfrMaterialDef mat)
        {
            if (ResolveColorMethod != null && mat != null)
            {
                return (Color)ResolveColorMethod.Invoke(null, new object[] { mat });
            }
            return Color.magenta;
        }

        private static Color ProbeHeadNodeColor(Pawn pawn, out bool foundNode)
        {
            foundNode = false;
            if (pawn == null || pawn.Drawer == null || pawn.Drawer.renderer == null || pawn.Drawer.renderer.renderTree == null)
            {
                return Color.magenta;
            }

            PawnRenderTree tree = pawn.Drawer.renderer.renderTree;
            tree.EnsureInitialized(PawnRenderFlags.None);
            if (tree.rootNode != null)
            {
                PawnRenderNode_Head head = FindHeadNode(tree.rootNode);
                if (head != null)
                {
                    foundNode = true;
                    return head.ColorFor(pawn);
                }
            }

            return Color.magenta;
        }

        private static PawnRenderNode_Head FindHeadNode(PawnRenderNode node)
        {
            if (node == null) return null;
            if (node.GetType() == typeof(PawnRenderNode_Head))
            {
                return (PawnRenderNode_Head)node;
            }

            if (node.children != null)
            {
                for (int i = 0; i < node.children.Length; i++)
                {
                    PawnRenderNode_Head found = FindHeadNode(node.children[i]);
                    if (found != null) return found;
                }
            }

            return null;
        }

        private static bool ColorNear(Color a, Color b, float eps = 0.03f)
        {
            return Math.Abs(a.r - b.r) <= eps
                && Math.Abs(a.g - b.g) <= eps
                && Math.Abs(a.b - b.b) <= eps;
        }

        private static string CStr(Color c)
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:0.00},{1:0.00},{2:0.00})", c.r, c.g, c.b);
        }

        // =========================================================================
        // MODE A: Fresh map Display Stand placement, rotation, migration, B3 admire
        // =========================================================================
        public static void BeginA()
        {
            ResetState("Fix34-A");
            aPhase = 0;
            if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
        }

        public static void TickA()
        {
            if (!active || finished || !string.IsNullOrEmpty(pendingShotPath)) return;
            try
            {
                Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                if (map == null) return;

                if (aPhase == 0)
                {
                    RunAChecksPart1(map);
                }
                else if (aPhase == 2)
                {
                    if (Find.TickManager.TicksGame >= aTickTarget)
                    {
                        RunAChecksPart2(map);
                    }
                }
            }
            catch (Exception ex)
            {
                Check(false, "A_EXCEPTION", ex.GetType().Name + ": " + ex.Message);
                Finish();
            }
        }

        private static void RunAChecksPart1(Map map)
        {
            aPhase = 1;
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand", true);
            ThingDef wallDef = ThingDefOf.Wall;
            ThingDef conduitDef = ThingDefOf.PowerConduit;
            ThingDef stuff = ThingDefOf.BlocksGranite ?? ThingDefOf.Steel;

            // 1. Def properties
            Check(standDef.building != null && standDef.building.isEdifice, "A1_DEF_ISEDIFICE", "isEdifice=" + (standDef.building != null && standDef.building.isEdifice));
            Check(!standDef.rotatable, "A1_DEF_NOT_ROTATABLE", "rotatable=" + standDef.rotatable);
            Check(standDef.passability == Traversability.PassThroughOnly, "A1_DEF_PASSABLE", "passability=" + standDef.passability);
            Check(standDef.graphicData != null && !standDef.graphicData.drawRotated, "A1_DEF_DRAWROTATED_FALSE", "drawRotated=" + (standDef.graphicData != null && standDef.graphicData.drawRotated));

            // Find an open 9x9 area
            IntVec3 baseCell = IntVec3.Invalid;
            for (int r = 0; r < 30 && !baseCell.IsValid; r++)
            {
                IntVec3 cand = map.Center + new IntVec3(r - 15, 0, 0);
                if (cand.InBounds(map) && IsOpenArea(map, cand, 5))
                {
                    baseCell = cand;
                }
            }

            if (!baseCell.IsValid)
            {
                baseCell = map.Center;
            }

            // Clear a small patch cleanly
            for (int dx = -4; dx <= 4; dx++)
            {
                for (int dz = -4; dz <= 4; dz++)
                {
                    IntVec3 c = baseCell + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    List<Thing> list = new List<Thing>(c.GetThingList(map));
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] is Pawn) continue;
                        if (list[i].def.destroyable) list[i].Destroy(DestroyMode.Vanish);
                    }
                    if (!c.GetTerrain(map).affordances.Contains(TerrainAffordanceDefOf.Heavy))
                    {
                        map.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                    }
                }
            }

            // 2. Wall <-> Stand bidirectional placement rejection across built / blueprint / frame
            IntVec3 cWallBuilt = baseCell + new IntVec3(-3, 0, 2);
            Thing wallBuilt = ThingMaker.MakeThing(wallDef, stuff);
            wallBuilt.SetFactionDirect(Faction.OfPlayer);
            GenSpawn.Spawn(wallBuilt, cWallBuilt, map, Rot4.North);
            AcceptanceReport repStandOnWall = GenConstruct.CanPlaceBlueprintAt(standDef, cWallBuilt, Rot4.North, map, false, null, null, stuff);
            Check(!repStandOnWall.Accepted, "A2_REJECT_STAND_ON_WALL", "accepted=" + repStandOnWall.Accepted + " reason=" + repStandOnWall.Reason);

            IntVec3 cWallBp = baseCell + new IntVec3(-2, 0, 2);
            GenConstruct.PlaceBlueprintForBuild(wallDef, cWallBp, map, Rot4.North, Faction.OfPlayer, stuff);
            AcceptanceReport repStandOnWallBp = GenConstruct.CanPlaceBlueprintAt(standDef, cWallBp, Rot4.North, map, false, null, null, stuff);
            Check(!repStandOnWallBp.Accepted, "A2_REJECT_STAND_ON_WALL_BP", "accepted=" + repStandOnWallBp.Accepted + " reason=" + repStandOnWallBp.Reason);

            IntVec3 cWallFrame = baseCell + new IntVec3(-1, 0, 2);
            Frame wallFrame = (Frame)ThingMaker.MakeThing(wallDef.frameDef, stuff);
            wallFrame.SetFactionDirect(Faction.OfPlayer);
            GenSpawn.Spawn(wallFrame, cWallFrame, map, Rot4.North);
            AcceptanceReport repStandOnWallFrame = GenConstruct.CanPlaceBlueprintAt(standDef, cWallFrame, Rot4.North, map, false, null, null, stuff);
            Check(!repStandOnWallFrame.Accepted, "A2_REJECT_STAND_ON_WALL_FRAME", "accepted=" + repStandOnWallFrame.Accepted + " reason=" + repStandOnWallFrame.Reason);

            IntVec3 cStandBuilt = baseCell + new IntVec3(1, 0, 2);
            Building_AsfrDisplayStand standBuilt = (Building_AsfrDisplayStand)ThingMaker.MakeThing(standDef, stuff);
            standBuilt.SetFactionDirect(Faction.OfPlayer);
            GenSpawn.Spawn(standBuilt, cStandBuilt, map, Rot4.North);
            AcceptanceReport repWallOnStand = GenConstruct.CanPlaceBlueprintAt(wallDef, cStandBuilt, Rot4.North, map, false, null, null, stuff);
            Check(!repWallOnStand.Accepted, "A2_REJECT_WALL_ON_STAND", "accepted=" + repWallOnStand.Accepted + " reason=" + repWallOnStand.Reason);

            IntVec3 cStandBp = baseCell + new IntVec3(2, 0, 2);
            GenConstruct.PlaceBlueprintForBuild(standDef, cStandBp, map, Rot4.North, Faction.OfPlayer, stuff);
            AcceptanceReport repWallOnStandBp = GenConstruct.CanPlaceBlueprintAt(wallDef, cStandBp, Rot4.North, map, false, null, null, stuff);
            Check(!repWallOnStandBp.Accepted, "A2_REJECT_WALL_ON_STAND_BP", "accepted=" + repWallOnStandBp.Accepted + " reason=" + repWallOnStandBp.Reason);

            IntVec3 cStandFrame = baseCell + new IntVec3(3, 0, 2);
            Frame standFrame = (Frame)ThingMaker.MakeThing(standDef.frameDef, stuff);
            standFrame.SetFactionDirect(Faction.OfPlayer);
            GenSpawn.Spawn(standFrame, cStandFrame, map, Rot4.North);
            AcceptanceReport repWallOnStandFrame = GenConstruct.CanPlaceBlueprintAt(wallDef, cStandFrame, Rot4.North, map, false, null, null, stuff);
            Check(!repWallOnStandFrame.Accepted, "A2_REJECT_WALL_ON_STAND_FRAME", "accepted=" + repWallOnStandFrame.Accepted + " reason=" + repWallOnStandFrame.Reason);

            // 3. Floor + PowerConduit coexistence
            IntVec3 cCoexist = baseCell + new IntVec3(0, 0, 2);
            map.terrainGrid.SetTerrain(cCoexist, TerrainDefOf.WoodPlankFloor);
            Thing conduit = ThingMaker.MakeThing(conduitDef);
            conduit.SetFactionDirect(Faction.OfPlayer);
            GenSpawn.Spawn(conduit, cCoexist, map, Rot4.North);
            AcceptanceReport repStandOnConduit = GenConstruct.CanPlaceBlueprintAt(standDef, cCoexist, Rot4.North, map, false, null, null, stuff);
            Check(repStandOnConduit.Accepted, "A3_ALLOW_STAND_ON_FLOOR_CONDUIT", "accepted=" + repStandOnConduit.Accepted);

            // 4. Statue mount + independent rotation + screenshots + 120-tick stability + B3 admire + unseal cell + migration overrideCell
            IntVec3 standCell = baseCell;
            aStand = (Building_AsfrDisplayStand)ThingMaker.MakeThing(standDef, stuff);
            aStand.SetFactionDirect(Faction.OfPlayer);
            GenSpawn.Spawn(aStand, standCell, map, Rot4.North);

            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned.Where(p => MindExpansionEligibility.IsEligibleAdult(p) && !p.Dead && !p.Downed).ToList();
            Pawn subject = colonists.Count > 0 ? colonists[0] : null;
            aVisitor = colonists.Count > 1 ? colonists[1] : null;
            Check(subject != null, "A4_HAS_SUBJECT", "subject=" + (subject != null ? subject.LabelShort : "null"));
            if (subject == null) { Finish(); return; }

            // Materialize directly onto standCell via overrideCell to verify TryFindValidStatueDropCell narrow stand allowance!
            AsfrApi.Apply(subject, "MEASFR_Ice", 1.0f, AsfrSolidificationRules.SourceOtherKey, true);
            subject.Rotation = Rot4.West;
            Thing_AsfrLivingStatue statue;
            bool matOk = GameComponent_AsfrMigration.TryMaterializePawn(subject, out statue, map, standCell);
            Check(matOk && statue != null && statue.Spawned && statue.Position == standCell, "A4_MATERIALIZE_ON_STAND",
                "matOk=" + matOk + " pos=" + (statue != null ? statue.Position.ToString() : "null"));
            aStatue = statue;
            if (aStatue == null) { Finish(); return; }

            // Verify unseal drop cell works on isEdifice=true stand (drops onto adjacent standable cell or stand cell)
            IntVec3 unsealCell;
            bool unsealCellOk = JobDriver_UnsealStatue.TryFindValidUnsealCell(standCell, map, out unsealCell);
            Check(unsealCellOk && unsealCell.DistanceToSquared(standCell) <= 2, "A4_UNSEAL_CELL_ON_STAND", "ok=" + unsealCellOk + " cell=" + unsealCell + " stand=" + standCell);

            // Capture empty stand first (temporarily move statue off stand)
            aStatue.Position = baseCell + new IntVec3(2, 0, 0);
            FocusCamera(standCell, 4.0f);
            QueueShot("Fix34A_01_empty_stand.png", 6, delegate
            {
                // Mount statue with pre-mount rotation = West!
                aStatue.Position = standCell;
                aStatue.Rotation = Rot4.West;
                aStand.BindDisplayedStatue(aStatue, "Fix34Test");
                Check(aStatue.Rotation == Rot4.West, "A5_KEEP_PREMOUNT_ROT", "statueRot=" + aStatue.Rotation + " standRot=" + aStand.Rotation);
                Check(aStand.Rotation == Rot4.North, "A5_STAND_FIXED_NORTH", "standRot=" + aStand.Rotation);

                aInitialHistoryCount = aStatue.ObjectiveHistory != null ? aStatue.ObjectiveHistory.Count : 0;
                aInitialPendingCount = aStatue.PendingExperience != null ? aStatue.PendingExperience.totalCount : 0;

                // Find rotate gizmo on statue and invoke 4 times: West -> North -> East -> South -> West
                Command_Action rotGizmo = aStatue.GetGizmos().OfType<Command_Action>()
                    .FirstOrDefault(g => g.defaultLabel == MindExpansionText.T("MEASFR_Gizmo_RotateStatue_Label"));
                Check(rotGizmo != null, "A5_HAS_ROTATE_GIZMO", "found=" + (rotGizmo != null));
                if (rotGizmo == null) { Finish(); return; }

                rotGizmo.action(); // North
                Check(aStatue.Rotation == Rot4.North && aStand.Rotation == Rot4.North, "A5_ROT1_NORTH", "statue=" + aStatue.Rotation + " stand=" + aStand.Rotation);
                QueueShot("Fix34A_02_statue_N.png", 6, delegate
                {
                    rotGizmo.action(); // East
                    Check(aStatue.Rotation == Rot4.East && aStand.Rotation == Rot4.North, "A5_ROT2_EAST", "statue=" + aStatue.Rotation + " stand=" + aStand.Rotation);
                    QueueShot("Fix34A_03_statue_E.png", 6, delegate
                    {
                        rotGizmo.action(); // South
                        Check(aStatue.Rotation == Rot4.South && aStand.Rotation == Rot4.North, "A5_ROT3_SOUTH", "statue=" + aStatue.Rotation + " stand=" + aStand.Rotation);
                        QueueShot("Fix34A_04_statue_S.png", 6, delegate
                        {
                            rotGizmo.action(); // West
                            Check(aStatue.Rotation == Rot4.West && aStand.Rotation == Rot4.North, "A5_ROT4_WEST", "statue=" + aStatue.Rotation + " stand=" + aStand.Rotation);
                            QueueShot("Fix34A_05_statue_W.png", 6, delegate
                            {
                                // Set final rotation to East for 120-tick + cold-reload verification
                                aStatue.Rotation = Rot4.East;
                                int histAfterRot = aStatue.ObjectiveHistory != null ? aStatue.ObjectiveHistory.Count : 0;
                                int pendAfterRot = aStatue.PendingExperience != null ? aStatue.PendingExperience.totalCount : 0;
                                Check(histAfterRot == aInitialHistoryCount && pendAfterRot == aInitialPendingCount, "A5_NO_EXTRA_EXP_ON_ROTATE",
                                    "hist=" + aInitialHistoryCount + "->" + histAfterRot + " pend=" + aInitialPendingCount + "->" + pendAfterRot);

                                // Unmount & remount preserves rotation
                                aStand.ReleaseDisplayedStatue();
                                aStand.BindDisplayedStatue(aStatue, "Fix34Remount");
                                Check(aStatue.Rotation == Rot4.East && aStand.Rotation == Rot4.North, "A5_REMOUNT_KEEPS_ROT",
                                    "statue=" + aStatue.Rotation + " stand=" + aStand.Rotation);

                                // B3 admire job creation on isEdifice=true stand
                                if (aVisitor != null)
                                {
                                    Job admireJob = JobDriver_AdmireSealedPawn.TryCreateJob(aVisitor, aStand);
                                    Check(admireJob != null, "A6_ADMIRE_JOB_ON_EDIFICE_STAND", "job=" + (admireJob != null ? admireJob.def.defName : "null"));
                                }

                                // Advance 120 ticks to confirm zero snap-back
                                aTickTarget = Find.TickManager.TicksGame + 120;
                                aPhase = 2;
                                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                            });
                        });
                    });
                });
            });
        }

        private static void RunAChecksPart2(Map map)
        {
            aPhase = 3;
            Check(aStatue != null && aStatue.Rotation == Rot4.East, "A7_AFTER_120TICKS_NO_SNAPBACK",
                "statueRot=" + (aStatue != null ? aStatue.Rotation.ToString() : "null"));
            Check(aStand != null && aStand.Rotation == Rot4.North && aStand.DisplayedStatue == aStatue, "A7_STAND_STILL_BOUND_NORTH",
                "standRot=" + (aStand != null ? aStand.Rotation.ToString() : "null"));

            GameDataSaveLoader.SaveGame(SaveA);
            Log.Message(Prefix + "SAVED " + SaveA);
            Finish();
        }

        private static bool IsOpenArea(Map map, IntVec3 center, int radius)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                for (int dz = -radius; dz <= radius; dz++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map) || c.Fogged(map) || !c.Standable(map)) return false;
                }
            }
            return true;
        }

        // =========================================================================
        // MODE A-RELOAD: Cold reload of Fix34_A_Reload
        // =========================================================================
        public static void OnLoadedAReload()
        {
            ResetState("Fix34-A-Reload");
            try
            {
                Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                Building_AsfrDisplayStand boundStand = Building_AsfrDisplayStand.GetStandsOnMap(map)
                    .FirstOrDefault(s => s != null && s.HasDisplayedStatue);
                Check(boundStand != null, "ARELOAD_FOUND_BOUND_STAND", "found=" + (boundStand != null));
                if (boundStand != null)
                {
                    Check(boundStand.Rotation == Rot4.North, "ARELOAD_STAND_NORTH", "standRot=" + boundStand.Rotation);
                    Check(boundStand.DisplayedStatue.Rotation == Rot4.East, "ARELOAD_STATUE_KEPT_EAST", "statueRot=" + boundStand.DisplayedStatue.Rotation);
                }
            }
            catch (Exception ex)
            {
                Check(false, "ARELOAD_EXCEPTION", ex.GetType().Name + ": " + ex.Message);
            }
            Finish();
        }

        // =========================================================================
        // MODE A-REPRO: Real repro save Display 1.rws (copied as Fix34_Repro_Display1)
        // =========================================================================
        public static void OnLoadedARepro()
        {
            ResetState("Fix34-A-Repro");
            reproPhase = 0;
            try
            {
                Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                Check(map != null, "REPROA_MAP_LOADED", "map=" + (map != null));
                if (map == null) { Finish(); return; }

                // (107,121): stand 153163 + wall 153176
                IntVec3 c107 = new IntVec3(107, 0, 121);
                List<Thing> t107 = c107.GetThingList(map);
                Building_AsfrDisplayStand stand153163 = t107.OfType<Building_AsfrDisplayStand>().FirstOrDefault();
                Building wall153176 = t107.OfType<Building>().FirstOrDefault(b => b.def == ThingDefOf.Wall);
                Check(stand153163 != null && wall153176 != null, "REPROA_107_121_NO_AUTO_DELETE",
                    "stand=" + (stand153163 != null ? stand153163.thingIDNumber.ToString() : "null")
                    + " wall=" + (wall153176 != null ? wall153176.thingIDNumber.ToString() : "null"));
                Check(map.edificeGrid[c107] == wall153176, "REPROA_107_121_WALL_IN_EDIFICEGRID",
                    "edifice=" + (map.edificeGrid[c107] != null ? map.edificeGrid[c107].def.defName : "null"));

                // (110,121): stand 153034 (old rot=1) bound to statue 152770 (rot=2 South)
                IntVec3 c110 = new IntVec3(110, 0, 121);
                List<Thing> t110 = c110.GetThingList(map);
                reproStand153034 = t110.OfType<Building_AsfrDisplayStand>().FirstOrDefault();
                reproStatue152770 = t110.OfType<Thing_AsfrLivingStatue>().FirstOrDefault();
                Check(reproStand153034 != null && reproStatue152770 != null, "REPROA_110_121_FOUND",
                    "stand=" + (reproStand153034 != null) + " statue=" + (reproStatue152770 != null));
                if (reproStand153034 != null && reproStatue152770 != null)
                {
                    Check(reproStand153034.Rotation == Rot4.North, "REPROA_110_121_STAND_NORMALIZED_NORTH", "standRot=" + reproStand153034.Rotation);
                    Check(reproStatue152770.Rotation == Rot4.South, "REPROA_110_121_STATUE_KEPT_SOUTH", "statueRot=" + reproStatue152770.Rotation);
                }

                // Remove overlapped stand 153163 cleanly -> wall 153176 must stay intact and registered in EdificeGrid
                if (stand153163 != null)
                {
                    stand153163.Destroy(DestroyMode.Deconstruct);
                    Check(wall153176 != null && !wall153176.Destroyed && wall153176.Spawned, "REPROA_REMOVE_OVERLAP_WALL_INTACT",
                        "wallSpawned=" + (wall153176 != null && wall153176.Spawned));
                    Check(map.edificeGrid[c107] == wall153176, "REPROA_REMOVE_OVERLAP_EDIFICEGRID_OK",
                        "edifice=" + (map.edificeGrid[c107] != null ? map.edificeGrid[c107].def.defName : "null"));
                }

                FocusCamera(c110, 4.5f);
                QueueShot("Fix34A_Repro_110_121.png", 6, delegate
                {
                    reproTickTarget = Find.TickManager.TicksGame + 120;
                    reproPhase = 1;
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                });
            }
            catch (Exception ex)
            {
                Check(false, "REPROA_EXCEPTION", ex.GetType().Name + ": " + ex.Message);
                Finish();
            }
        }

        public static void TickARepro()
        {
            if (!active || finished || !string.IsNullOrEmpty(pendingShotPath)) return;
            if (reproPhase == 1 && Find.TickManager.TicksGame >= reproTickTarget)
            {
                reproPhase = 2;
                Check(reproStatue152770 != null && reproStatue152770.Rotation == Rot4.South, "REPROA_110_121_120TICKS_STILL_SOUTH",
                    "statueRot=" + (reproStatue152770 != null ? reproStatue152770.Rotation.ToString() : "null"));
                GameDataSaveLoader.SaveGame(SaveAReproAfter);
                Log.Message(Prefix + "SAVED " + SaveAReproAfter);
                Finish();
            }
        }

        public static void OnLoadedAReproReload()
        {
            ResetState("Fix34-A-Repro-Reload");
            try
            {
                Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                IntVec3 c107 = new IntVec3(107, 0, 121);
                Building wall = c107.GetThingList(map).OfType<Building>().FirstOrDefault(b => b.def == ThingDefOf.Wall);
                Building_AsfrDisplayStand stand107 = c107.GetThingList(map).OfType<Building_AsfrDisplayStand>().FirstOrDefault();
                Check(wall != null && stand107 == null && map.edificeGrid[c107] == wall, "REPROA_RELOAD_107_CLEAN",
                    "wall=" + (wall != null) + " stand=" + (stand107 != null));

                IntVec3 c110 = new IntVec3(110, 0, 121);
                Thing_AsfrLivingStatue st = c110.GetThingList(map).OfType<Thing_AsfrLivingStatue>().FirstOrDefault();
                Check(st != null && st.Rotation == Rot4.South, "REPROA_RELOAD_110_SOUTH",
                    "statueRot=" + (st != null ? st.Rotation.ToString() : "null"));
            }
            catch (Exception ex)
            {
                Check(false, "REPROA_RELOAD_EXCEPTION", ex.GetType().Name + ": " + ex.Message);
            }
            Finish();
        }

        // =========================================================================
        // MODE B: Real repro save 蓝色荒原氏族公约 2.rws (copied as Fix34_Repro_Hair)
        // =========================================================================
        public static void OnLoadedBRepro()
        {
            ResetState("Fix34-B-Repro");
            bPhase = 0;
            bPendingMainThreadInit = true;
            // Keep game PAUSED on first frame to verify paused-first-frame sync!
            if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        }

        private static void RunBFirstFrameOnMainThread()
        {
            bPendingMainThreadInit = false;
            if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;

            try
            {
                Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                Check(map != null, "B_MAP_LOADED", "map=" + (map != null));
                if (map == null) { Finish(); return; }

                // Locate Human327 (Shaved, Ice Crystal ~78.3%)
                bTargetPawn = map.mapPawns.AllPawns.FirstOrDefault(p => p.thingIDNumber == 327)
                    ?? map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p =>
                    {
                        Hediff_AsfrSolidification s;
                        return AsfrApi.TryGet(p, out s) && s.CurStageIndex >= 2;
                    });
                Check(bTargetPawn != null, "B_FOUND_HUMAN327", "pawn=" + (bTargetPawn != null ? bTargetPawn.LabelShort + " id=" + bTargetPawn.thingIDNumber : "null"));
                if (bTargetPawn == null) { Finish(); return; }

                Hediff_AsfrSolidification solid;
                bool hasSolid = AsfrApi.TryGet(bTargetPawn, out solid);
                Check(hasSolid && solid.CurStageIndex >= 2, "B_TARGET_STAGE2_PLUS",
                    "hasSolid=" + hasSolid + " stage=" + (solid != null ? solid.CurStageIndex.ToString() : "null")
                    + " sev=" + (solid != null ? solid.Severity.ToString("0.000", CultureInfo.InvariantCulture) : "null")
                    + " mat=" + (solid != null ? solid.MaterialDefName : "null")
                    + " hair=" + (bTargetPawn.story != null && bTargetPawn.story.hairDef != null ? bTargetPawn.story.hairDef.defName : "null"));

                bOrigSkinColor = bTargetPawn.story.SkinColor;
                bOrigHairColor = bTargetPawn.story.HairColor;

                // Healthy non-solidified control pawn
                bHealthyControl = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p =>
                {
                    Hediff_AsfrSolidification tmp;
                    return p != bTargetPawn && !p.Dead && p.story != null && !AsfrApi.TryGet(p, out tmp);
                });
                if (bHealthyControl != null)
                {
                    bHealthyOrigSkin = bHealthyControl.story.SkinColor;
                    bool hFound;
                    Color hColor = ProbeHeadNodeColor(bHealthyControl, out hFound);
                    Check(hFound && ColorNear(hColor, bHealthyOrigSkin), "B_HEALTHY_CONTROL_UNTOUCHED",
                        "control=" + bHealthyControl.LabelShort + " head=" + CStr(hColor) + " skin=" + CStr(bHealthyOrigSkin));
                }

                // 1. PAUSED FIRST FRAME check (zero ticks advanced since load!)
                Color expectedIce = ResolveMaterialColor(solid.MaterialDef);
                bool foundNode;
                Color pausedHeadColor = ProbeHeadNodeColor(bTargetPawn, out foundNode);
                Check(foundNode && ColorNear(pausedHeadColor, expectedIce), "B1_PAUSED_FIRST_FRAME_SCALP_TINT",
                    "head=" + CStr(pausedHeadColor) + " expected=" + CStr(expectedIce));
                Check(ColorNear(bTargetPawn.story.SkinColor, bOrigSkinColor) && ColorNear(bTargetPawn.story.HairColor, bOrigHairColor),
                    "B1_PAWN_COLORS_UNMUTATED", "skin=" + CStr(bTargetPawn.story.SkinColor));

                FocusCamera(bTargetPawn.Position, 4.0f);
                QueueShot("Fix34B_01_paused_first_frame_both.png", 6, delegate
                {
                    // 2. Controlled 4-state comparison on same pawn, separated frames:
                    // State 1: Formal baseline (tint=false, enhancedSync=false)
                    SetBFlags(false, false);
                    InvokeRefresh(bTargetPawn);
                    bool f1;
                    Color c1 = ProbeHeadNodeColor(bTargetPawn, out f1);
                    Check(f1 && ColorNear(c1, bOrigSkinColor), "B2_STATE1_BASELINE_SKIN", "head=" + CStr(c1) + " skin=" + CStr(bOrigSkinColor));
                    QueueShot("Fix34B_02_baseline.png", 6, delegate
                    {
                        // State 2: Tint only (tint=true, enhancedSync=false)
                        SetBFlags(true, false);
                        InvokeRefresh(bTargetPawn);
                        bool f2;
                        Color c2 = ProbeHeadNodeColor(bTargetPawn, out f2);
                        Check(f2 && ColorNear(c2, expectedIce), "B2_STATE2_TINT_ONLY", "head=" + CStr(c2));
                        QueueShot("Fix34B_03_tint_only.png", 6, delegate
                        {
                            // State 3: Refresh only (tint=false, enhancedSync=true)
                            SetBFlags(false, true);
                            InvokeRefresh(bTargetPawn);
                            bool f3;
                            Color c3 = ProbeHeadNodeColor(bTargetPawn, out f3);
                            Check(f3 && ColorNear(c3, bOrigSkinColor), "B2_STATE3_REFRESH_ONLY", "head=" + CStr(c3));
                            QueueShot("Fix34B_04_refresh_only.png", 6, delegate
                            {
                                // State 4: Tint + Refresh (full formal fix)
                                SetBFlags(true, true);
                                InvokeRefresh(bTargetPawn);
                                bool f4;
                                Color c4 = ProbeHeadNodeColor(bTargetPawn, out f4);
                                Check(f4 && ColorNear(c4, expectedIce), "B2_STATE4_TINT_AND_REFRESH", "head=" + CStr(c4));
                                QueueShot("Fix34B_05_tint_and_refresh.png", 6, delegate
                                {
                                    // Unpause 60 ticks -> settled frame
                                    bTickTarget = Find.TickManager.TicksGame + 60;
                                    bPhase = 1;
                                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                                });
                            });
                        });
                    });
                });
            }
            catch (Exception ex)
            {
                Check(false, "B_EXCEPTION", ex.GetType().Name + ": " + ex.Message);
                Finish();
            }
        }

        public static void TickBRepro()
        {
            if (!active || finished || !string.IsNullOrEmpty(pendingShotPath)) return;
            if (bPhase == 1 && Find.TickManager.TicksGame >= bTickTarget)
            {
                bPhase = 2;
                try
                {
                    FocusCamera(bTargetPawn.Position, 4.0f);
                    QueueShot("Fix34B_06_settled_ice.png", 6, delegate
                    {
                        // Material switch to Gold
                        Hediff_AsfrSolidification solid;
                        AsfrApi.TryGet(bTargetPawn, out solid);
                        solid.AdjustExisting("MEASFR_Gold", 0.783f, AsfrSolidificationRules.SourceOtherKey, Find.TickManager.TicksGame);
                        Color expectedGold = ResolveMaterialColor(solid.MaterialDef);
                        bool fg;
                        Color cg = ProbeHeadNodeColor(bTargetPawn, out fg);
                        Check(fg && ColorNear(cg, expectedGold), "B3_GOLD_SWITCH_SCALP_TINT",
                            "head=" + CStr(cg) + " expected=" + CStr(expectedGold));
                        QueueShot("Fix34B_07_settled_gold.png", 6, delegate
                        {
                            // Stage crossing down to Stage 1 (0.50) -> tint must turn OFF
                            solid.AdjustExisting("MEASFR_Ice", 0.50f, AsfrSolidificationRules.SourceOtherKey, Find.TickManager.TicksGame);
                            bool fDown;
                            Color cDown = ProbeHeadNodeColor(bTargetPawn, out fDown);
                            Check(fDown && ColorNear(cDown, bOrigSkinColor), "B4_STAGE1_TINT_OFF",
                                "stage=" + solid.CurStageIndex + " head=" + CStr(cDown) + " skin=" + CStr(bOrigSkinColor));

                            // Stage crossing back up to Stage 2 (0.78) -> tint turns ON
                            solid.AdjustExisting("MEASFR_Ice", 0.78f, AsfrSolidificationRules.SourceOtherKey, Find.TickManager.TicksGame);
                            Color expectedIce = ResolveMaterialColor(solid.MaterialDef);
                            bool fUp;
                            Color cUp = ProbeHeadNodeColor(bTargetPawn, out fUp);
                            Check(fUp && ColorNear(cUp, expectedIce), "B4_STAGE2_TINT_ON",
                                "stage=" + solid.CurStageIndex + " head=" + CStr(cUp) + " expected=" + CStr(expectedIce));

                            // Normal-hair (non-Shaved) solidified control check
                            HairDef normalHair = DefDatabase<HairDef>.AllDefsListForReading
                                .FirstOrDefault(h => !h.noGraphic && h.defName != "Shaved" && h.defName != "Bald");
                            if (normalHair != null && bHealthyControl != null)
                            {
                                bHealthyControl.story.hairDef = normalHair;
                                AsfrApi.Apply(bHealthyControl, "MEASFR_Gold", 0.80f, AsfrSolidificationRules.SourceOtherKey, true);
                                Hediff_AsfrSolidification hSolid;
                                AsfrApi.TryGet(bHealthyControl, out hSolid);
                                bool fNorm;
                                Color cNorm = ProbeHeadNodeColor(bHealthyControl, out fNorm);
                                Check(fNorm && hSolid != null && ColorNear(cNorm, ResolveMaterialColor(hSolid.MaterialDef)),
                                    "B5_NORMAL_HAIR_SOLIDIFIED", "hair=" + normalHair.defName + " head=" + CStr(cNorm));
                                bHealthyControl.health.RemoveHediff(hSolid);
                                bool fNormRem;
                                Color cNormRem = ProbeHeadNodeColor(bHealthyControl, out fNormRem);
                                Check(fNormRem && ColorNear(cNormRem, bHealthyOrigSkin), "B5_NORMAL_HAIR_REMOVED_RESTORED",
                                    "head=" + CStr(cNormRem) + " skin=" + CStr(bHealthyOrigSkin));
                            }

                            // Removal on Human327 -> original skin/hair intact
                            bTargetPawn.health.RemoveHediff(solid);
                            bool fRem;
                            Color cRem = ProbeHeadNodeColor(bTargetPawn, out fRem);
                            Check(fRem && ColorNear(cRem, bOrigSkinColor), "B6_REMOVED_HEAD_RESTORED",
                                "head=" + CStr(cRem) + " skin=" + CStr(bOrigSkinColor));
                            Check(ColorNear(bTargetPawn.story.SkinColor, bOrigSkinColor) && ColorNear(bTargetPawn.story.HairColor, bOrigHairColor),
                                "B6_ORIGINAL_COLORS_NEVER_MUTATED",
                                "skin=" + CStr(bTargetPawn.story.SkinColor) + " hair=" + CStr(bTargetPawn.story.HairColor));

                            Finish();
                        });
                    });
                }
                catch (Exception ex)
                {
                    Check(false, "B_TICK_EXCEPTION", ex.GetType().Name + ": " + ex.Message);
                    Finish();
                }
            }
        }

        public static void Update()
        {
            if (!active || finished) return;
            if (Time.realtimeSinceStartup - startReal > 240f)
            {
                Check(false, "TIMEOUT", "mode=" + modeTag);
                Finish();
                return;
            }

            if (bPendingMainThreadInit)
            {
                RunBFirstFrameOnMainThread();
                return;
            }

            if (PumpShotInUpdate())
            {
                return;
            }

            if ((reproPhase == 1 || aPhase == 2 || bPhase == 1)
                && Find.TickManager != null
                && Find.TickManager.CurTimeSpeed == TimeSpeed.Paused)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }
        }
    }
}
