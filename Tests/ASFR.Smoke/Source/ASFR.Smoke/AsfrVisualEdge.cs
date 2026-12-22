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
    public static class AsfrVisualEdgeRunner
    {
        public const string Prefix = "[ASFR-VisualEdge] ";
        private const string Marble = "MEASFR_Marble";
        private const string Obsidian = "MEASFR_Obsidian";
        private const string Ice = "MEASFR_Ice";
        private const int SelectionTimeoutTicks = 600;
        private const int RenderFrames = 8;
        private const float CameraRootSize = 11f;
        private const float OverallTimeoutSeconds = 240f;
        private const float ScreenshotTimeoutSeconds = 15f;
        private const float FileStableSeconds = 0.20f;
        private const float SeverityTolerance = 0.01f;
        private const int Shot01Index = 0;
        private const int Shot02Index = 1;
        private const int Shot03Index = 2;
        private const int Shot04Index = 3;
        private const int Shot05Index = 4;
        private const int Shot06Index = 5;
        private const int Shot07Index = 6;
        private const int Shot08Index = 7;

        private static readonly string[] Files =
        {
            "01_north_marble_60.png",
            "02_north_parka_ice_60.png",
            "03_fat_marble_100.png",
            "04_hulk_obsidian_100.png",
            "05_thin_ice_100.png",
            "06_male_hat_glasses_100.png",
            "07_inbed_sealed_no_pedestal.png",
            "08_cleaned.png"
        };

        private static readonly string[] Materials =
        {
            Marble,
            Ice,
            Marble,
            Obsidian,
            Ice,
            Marble,
            Marble,
            null
        };

        private static readonly float[] Severities =
        {
            0.60f,
            0.60f,
            1.00f,
            1.00f,
            1.00f,
            1.00f,
            1.00f,
            0f
        };

        private static readonly int[] TickWaits =
        {
            10,
            10,
            10,
            10,
            10,
            12,
            20,
            20
        };

        public static bool Active;

        private static Phase phase;
        private static Pawn pawn;
        private static string screenshotDir;
        private static string currentFile;
        private static int shotIndex = -1;
        private static int successCount;
        private static int selectionDeadline;
        private static int selectionNextTick;
        private static int ticksRemaining;
        private static int framesRemaining;
        private static float flowStartReal;
        private static float fileStartReal;
        private static float stableSinceReal;
        private static long lastFileLength;
        private static bool failed;
        private static bool finished;
        private static string failureStep;
        private static string failureReason;
        private static bool fallbackAttempted;
        private static bool stateSaved;
        private static int baseApparelCount;
        private static BodyTypeDef originalBodyType;
        private static Rot4 savedRotation;
        private static IntVec3 savedPosition;
        private static List<Apparel> originalApparel;
        private static Apparel temporaryShell;
        private static Apparel temporaryHat;
        private static Apparel temporaryGlasses;
        private static Building_Bed tempBed;
        private static FieldInfo renderTreeField;
        private static FieldInfo drawRequestsField;
        private static FieldInfo resultsField;
        private static FieldInfo useCachedField;
        private static FieldInfo resultsParmsField;
        private static FieldInfo oldParmsField;
        private static FieldInfo resultsValidField;

        private enum Phase
        {
            Select,
            WaitingTicks,
            WaitingFrames,
            WaitingFile,
            Done
        }

        private sealed class RenderSnapshot
        {
            public string Nodes = "(none)";
            public string CameraRootSize = "(none)";
            public string UseCached = "(none)";
            public bool HasPedestal;
            public bool HasBody;
            public bool HasHead;
            public bool HasGlassesGlint;
            public bool HasBodyLayer89;
            public float BodyLayer;
            public bool ParmsFound;
            public bool ParmsBed;
            public string ParmsFacing = "(null)";
        }

        public static void Begin()
        {
            if (Active || finished)
            {
                return;
            }

            phase = Phase.Select;
            pawn = null;
            screenshotDir = null;
            currentFile = null;
            shotIndex = -1;
            successCount = 0;
            selectionDeadline = 0;
            selectionNextTick = 0;
            ticksRemaining = 0;
            framesRemaining = 0;
            fileStartReal = 0f;
            stableSinceReal = 0f;
            lastFileLength = 0;
            failed = false;
            finished = false;
            failureStep = null;
            failureReason = null;
            fallbackAttempted = false;
            stateSaved = false;
            baseApparelCount = -1;
            originalBodyType = null;
            savedRotation = Rot4.North;
            savedPosition = IntVec3.Invalid;
            originalApparel = new List<Apparel>();
            temporaryShell = null;
            temporaryHat = null;
            temporaryGlasses = null;
            tempBed = null;
            flowStartReal = Time.realtimeSinceStartup;
            Active = true;
            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }

            Info("begin; looking for a standing, unroofed healthy adult colonist");
        }

        public static void Tick()
        {
            if (!Active || finished)
            {
                return;
            }

            try
            {
                if (Find.TickManager == null)
                {
                    return;
                }

                int now = Find.TickManager.TicksGame;
                if (phase == Phase.Select)
                {
                    TickSelect(now);
                }
                else if (phase == Phase.WaitingTicks)
                {
                    TickWait();
                }
            }
            catch (Exception ex)
            {
                Fail("tick", ex.GetType().Name + ": " + ex.Message);
            }
        }

        public static void Update()
        {
            if (!Active || finished)
            {
                return;
            }

            try
            {
                float real = Time.realtimeSinceStartup;
                if (real - flowStartReal > OverallTimeoutSeconds)
                {
                    Fail("overallTimeout", "exceeded " + F(OverallTimeoutSeconds) + "s");
                    return;
                }

                TickManager tickManager = Find.TickManager;
                if (tickManager != null)
                {
                    if (phase == Phase.Select || phase == Phase.WaitingTicks)
                    {
                        if (tickManager.CurTimeSpeed != TimeSpeed.Normal)
                        {
                            tickManager.CurTimeSpeed = TimeSpeed.Normal;
                        }
                    }
                    else if (phase == Phase.WaitingFrames || phase == Phase.WaitingFile)
                    {
                        if (tickManager.CurTimeSpeed != TimeSpeed.Paused)
                        {
                            tickManager.CurTimeSpeed = TimeSpeed.Paused;
                        }
                    }
                }

                if (phase == Phase.WaitingFrames)
                {
                    if ((shotIndex == Shot01Index || shotIndex == Shot02Index)
                        && pawn != null
                        && pawn.Spawned
                        && pawn.Rotation != Rot4.North)
                    {
                        pawn.Rotation = Rot4.North;
                    }

                    framesRemaining--;
                    if (framesRemaining <= 0)
                    {
                        RequestScreenshot();
                    }
                }
                else if (phase == Phase.WaitingFile)
                {
                    PollFile();
                }
            }
            catch (Exception ex)
            {
                Fail("update", ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void TickSelect(int now)
        {
            if (selectionDeadline <= 0)
            {
                selectionDeadline = now + SelectionTimeoutTicks;
            }

            if (now < selectionNextTick)
            {
                return;
            }

            selectionNextTick = now + 10;
            Pawn found = FindEdgeTarget();
            if (found == null && !fallbackAttempted)
            {
                fallbackAttempted = true;
                found = GenerateFallbackPawn();
                if (found != null)
                {
                    Info("generated fallback pawn " + Describe(found));
                }
            }

            if (found == null)
            {
                if (now >= selectionDeadline)
                {
                    Fail("select", "no standing unroofed healthy adult colonist available");
                }

                return;
            }

            if (!found.Spawned || found.Map == null)
            {
                Fail("select", "target candidate left the map before selection");
                return;
            }

            if (!IsStandingUnroofed(found))
            {
                Fail("select", "target is not standing unroofed: " + Describe(found));
                return;
            }

            pawn = found;
            if (Find.Selector != null)
            {
                Find.Selector.ClearSelection();
            }

            if (!ClearExistingAsfrState())
            {
                return;
            }

            if (!SaveOriginalState())
            {
                return;
            }

            if (!CreateDirectory())
            {
                return;
            }

            Info("selected " + pawn.LabelShort + " " + Describe(pawn));
            shotIndex = -1;
            successCount = 0;
            BeginNextShot();
        }

        private static void TickWait()
        {
            if (ticksRemaining > 0)
            {
                ticksRemaining--;
            }

            if (ticksRemaining <= 0)
            {
                if (!EnforceFacingAndVerify())
                {
                    return;
                }

                BeginFrameWait();
            }
        }

        private static bool ClearExistingAsfrState()
        {
            Hediff_AsfrSolidification existing;
            if (!AsfrApi.TryGet(pawn, out existing))
            {
                return true;
            }

            bool removed = AsfrApi.Remove(pawn);
            Info("initialHediff removed=" + removed);
            if (!removed)
            {
                Fail("initial", "target already has ASFR solidification and it could not be removed");
                return false;
            }

            return true;
        }

        private static bool SaveOriginalState()
        {
            if (pawn == null || pawn.story == null)
            {
                Fail("state", "pawn.story unavailable");
                return false;
            }

            originalBodyType = pawn.story.bodyType;
            savedRotation = pawn.Rotation;
            savedPosition = pawn.Position;
            baseApparelCount = ApparelCount(pawn);
            originalApparel = new List<Apparel>();
            if (pawn.apparel != null && pawn.apparel.WornApparel != null)
            {
                List<Apparel> worn = pawn.apparel.WornApparel;
                for (int i = 0; i < worn.Count; i++)
                {
                    Apparel apparel = worn[i];
                    if (apparel != null)
                    {
                        originalApparel.Add(apparel);
                    }
                }
            }

            stateSaved = true;
            Info("saved bodyType=" + BodyType(pawn)
                + " facing=" + Facing(pawn)
                + " apparel=" + baseApparelCount
                + " position=" + Position(pawn));
            return true;
        }

        private static Pawn FindEdgeTarget()
        {
            Pawn preferred = SmokeRunner.FindPawnForVisual();
            if (preferred != null
                && IsEligibleEdgePawn(preferred)
                && IsStandingUnroofed(preferred))
            {
                return preferred;
            }

            Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null || map.mapPawns == null)
            {
                return null;
            }

            IReadOnlyList<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
            if (colonists == null)
            {
                return null;
            }

            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn candidate = colonists[i];
                if (IsEligibleEdgePawn(candidate) && IsStandingUnroofed(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static bool IsEligibleEdgePawn(Pawn candidate)
        {
            if (candidate == null || !candidate.IsColonist)
            {
                return false;
            }

            if (!MindExpansionEligibility.IsEligibleAdult(candidate))
            {
                return false;
            }

            if (candidate.Dead || candidate.Downed || candidate.InMentalState)
            {
                return false;
            }

            if (candidate.health == null
                || candidate.health.hediffSet == null
                || candidate.health.capacities == null
                || !candidate.health.capacities.CanBeAwake)
            {
                return false;
            }

            var caps = candidate.health.capacities;
            if (candidate.health.InPainShock
                || caps.GetLevel(PawnCapacityDefOf.Moving) < 0.99f
                || caps.GetLevel(PawnCapacityDefOf.Manipulation) < 0.99f
                || caps.GetLevel(PawnCapacityDefOf.Talking) < 0.99f
                || caps.GetLevel(PawnCapacityDefOf.Consciousness) < 0.99f
                || candidate.health.hediffSet.hediffs.Any(h => h is IMindExpansionSymptom))
            {
                return false;
            }

            Comp_MindExpansion mind = candidate.GetComp<Comp_MindExpansion>();
            return mind != null && !mind.IsActionRestricted && !mind.IsLucidObserver;
        }

        private static bool IsStandingUnroofed(Pawn p)
        {
            if (p == null || !p.Spawned || p.Map == null)
            {
                return false;
            }

            if (PawnUtility.GetPosture(p) != PawnPosture.Standing)
            {
                return false;
            }

            if (RestUtility.InBed(p))
            {
                return false;
            }

            if (p.Map.roofGrid == null || p.Map.roofGrid.Roofed(p.Position))
            {
                return false;
            }

            return p.health != null && RestUtility.Awake(p);
        }

        private static Pawn GenerateFallbackPawn()
        {
            Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null)
            {
                return null;
            }

            IntVec3 anchor = map.Center;
            if (map.mapPawns != null
                && map.mapPawns.FreeColonistsSpawned != null
                && map.mapPawns.FreeColonistsSpawned.Count > 0)
            {
                Pawn first = map.mapPawns.FreeColonistsSpawned[0];
                if (first != null && first.Spawned)
                {
                    anchor = first.Position;
                }
            }

            for (int attempt = 0; attempt < 8; attempt++)
            {
                Pawn helper = null;
                try
                {
                    helper = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                        PawnKindDefOf.Colonist,
                        Faction.OfPlayer,
                        PawnGenerationContext.NonPlayer,
                        allowDowned: false,
                        canGeneratePawnRelations: false,
                        fixedBiologicalAge: 28f,
                        fixedChronologicalAge: 28f,
                        developmentalStages: DevelopmentalStage.Adult));
                }
                catch (Exception ex)
                {
                    Info("fallbackGenerate exception attempt=" + attempt
                        + " " + ex.GetType().Name + ": " + ex.Message);
                    helper = null;
                }

                if (helper == null)
                {
                    continue;
                }

                if (helper.Faction != Faction.OfPlayer)
                {
                    helper.SetFaction(Faction.OfPlayer);
                }

                IntVec3 cell = FindUnroofedSpawnCell(map, anchor);
                if (!cell.IsValid)
                {
                    if (!helper.Destroyed)
                    {
                        helper.Destroy(DestroyMode.Vanish);
                    }

                    Info("fallbackGenerate noCell");
                    return null;
                }

                GenSpawn.Spawn(helper, cell, map);
                helper.Rotation = Rot4.North;
                if (IsEligibleEdgePawn(helper) && IsStandingUnroofed(helper))
                {
                    Info("fallbackGenerate ok attempt=" + attempt + " pawn=" + Describe(helper));
                    return helper;
                }

                Info("fallbackGenerate reject attempt=" + attempt + " pawn=" + Describe(helper));
                if (!helper.Destroyed)
                {
                    helper.Destroy(DestroyMode.Vanish);
                }
            }

            return null;
        }

        private static IntVec3 FindUnroofedSpawnCell(Map map, IntVec3 anchor)
        {
            if (map == null)
            {
                return IntVec3.Invalid;
            }

            IntVec3 cell = FindUnroofedSpawnCellNear(map, anchor);
            if (cell.IsValid)
            {
                return cell;
            }

            if (anchor != map.Center)
            {
                cell = FindUnroofedSpawnCellNear(map, map.Center);
                if (cell.IsValid)
                {
                    return cell;
                }
            }

            return IntVec3.Invalid;
        }

        private static IntVec3 FindUnroofedSpawnCellNear(Map map, IntVec3 anchor)
        {
            for (int radius = 1; radius <= 12; radius++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        if (Math.Abs(dx) != radius && Math.Abs(dz) != radius)
                        {
                            continue;
                        }

                        IntVec3 cell = new IntVec3(anchor.x + dx, 0, anchor.z + dz);
                        if (IsUnroofedFreeCell(cell, map))
                        {
                            return cell;
                        }
                    }
                }
            }

            if (IsUnroofedFreeCell(anchor, map))
            {
                return anchor;
            }

            return IntVec3.Invalid;
        }

        private static bool IsUnroofedFreeCell(IntVec3 cell, Map map)
        {
            if (map == null || !cell.InBounds(map))
            {
                return false;
            }

            if (!cell.Standable(map) || cell.GetEdifice(map) != null)
            {
                return false;
            }

            if (map.roofGrid == null || map.roofGrid.Roofed(cell))
            {
                return false;
            }

            return !AnyPawnAt(cell, map);
        }

        private static bool AnyPawnAt(IntVec3 cell, Map map)
        {
            if (map == null || map.mapPawns == null)
            {
                return false;
            }

            IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
            if (pawns == null)
            {
                return false;
            }

            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p != null && p.Position == cell)
                {
                    return true;
                }
            }

            return false;
        }

        private static void BeginNextShot()
        {
            if (finished)
            {
                return;
            }

            shotIndex++;
            if (shotIndex >= Files.Length)
            {
                if (!failed && successCount == Files.Length)
                {
                    Finish("PASS");
                }
                else
                {
                    Finish("FAIL");
                }

                return;
            }

            if (!CheckTargetOnMap("before shot " + Num(shotIndex)))
            {
                return;
            }

            currentFile = Path.Combine(screenshotDir, Files[shotIndex]);
            if (File.Exists(currentFile))
            {
                Fail("overwrite", "file already exists: " + currentFile);
                return;
            }

            try
            {
                if (!PrepareShot(shotIndex))
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                Fail("prepare", ex.GetType().Name + ": " + ex.Message);
                return;
            }

            Info("shot=" + Num(shotIndex)
                + " file=" + Files[shotIndex]
                + " targetMaterial=" + (Materials[shotIndex] ?? "(none)")
                + " targetSeverity=" + F(Severities[shotIndex])
                + " bodyType=" + BodyType(pawn)
                + " facing=" + Facing(pawn)
                + " posture=" + Posture(pawn)
                + " apparel=" + ApparelCount(pawn)
                + " inBed=" + InBed(pawn));

            ticksRemaining = TickWaits[shotIndex];
            if (ticksRemaining > 0)
            {
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                phase = Phase.WaitingTicks;
                Info("shot=" + Num(shotIndex) + " waitingTicks=" + ticksRemaining);
                return;
            }

            if (!EnforceFacingAndVerify())
            {
                return;
            }

            BeginFrameWait();
        }

        private static bool PrepareShot(int index)
        {
            switch (index)
            {
                case Shot01Index:
                    StopCurrentJobForPreparation();
                    pawn.Rotation = Rot4.North;
                    Info("shot=" + Num(index) + " action=prepare case=north_marble_60");
                    return ApplyMaterial(Marble, 0.60f);
                case Shot02Index:
                    StopCurrentJobForPreparation();
                    pawn.Rotation = Rot4.North;
                    if (!EquipTemporaryShell())
                    {
                        return false;
                    }

                    return ApplyMaterial(Ice, 0.60f);
                case Shot03Index:
                    if (!RemoveTemporaryApparel(ref temporaryShell, "shell"))
                    {
                        return false;
                    }

                    if (!SetBodyType(BodyTypeDefOf.Fat, "Fat"))
                    {
                        return false;
                    }

                    return ApplyMaterial(Marble, 1.00f);
                case Shot04Index:
                    if (!SetBodyType(BodyTypeDefOf.Hulk, "Hulk"))
                    {
                        return false;
                    }

                    return ApplyMaterial(Obsidian, 1.00f);
                case Shot05Index:
                    if (!SetBodyType(BodyTypeDefOf.Thin, "Thin"))
                    {
                        return false;
                    }

                    return ApplyMaterial(Ice, 1.00f);
                case Shot06Index:
                    if (!SetBodyType(BodyTypeDefOf.Male, "Male"))
                    {
                        return false;
                    }

                    StopCurrentJobForPreparation();
                    pawn.Rotation = Rot4.South;
                    if (!EquipTemporaryHat())
                    {
                        return false;
                    }

                    if (!EquipTemporaryGlasses())
                    {
                        return false;
                    }

                    return ApplyMaterial(Marble, 1.00f);
                case Shot07Index:
                    if (!RemoveTemporaryApparel(ref temporaryHat, "hat"))
                    {
                        return false;
                    }

                    if (!RemoveTemporaryApparel(ref temporaryGlasses, "glasses"))
                    {
                        return false;
                    }

                    return SpawnBedAndLayPawn();
                case Shot08Index:
                    return CleanupAndRestore();
                default:
                    Fail("prepare", "unknown shot index " + index);
                    return false;
            }
        }

        private static void StopCurrentJobForPreparation()
        {
            if (pawn == null
                || pawn.Downed
                || pawn.jobs == null
                || pawn.CurJob == null)
            {
                return;
            }

            pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
        }

        private static bool ApplyMaterial(string material, float severity)
        {
            bool applied = AsfrApi.Apply(
                pawn,
                material,
                severity,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            Info("shot=" + Num(shotIndex)
                + " action=apply material=" + material
                + " targetSeverity=" + F(severity)
                + " ok=" + applied);
            if (!applied)
            {
                Fail("apply", "AsfrApi.Apply returned false material=" + material
                    + " severity=" + F(severity));
                return false;
            }

            return true;
        }

        private static bool SetBodyType(BodyTypeDef bodyType, string label)
        {
            if (pawn == null || pawn.story == null)
            {
                Fail("bodyType", "pawn.story unavailable");
                return false;
            }

            if (bodyType == null)
            {
                Fail("bodyType", "BodyTypeDefOf." + label + " unavailable");
                return false;
            }

            pawn.story.bodyType = bodyType;
            RefreshGraphics();
            Info("shot=" + Num(shotIndex) + " action=bodyType bodyType=" + bodyType.defName);
            return true;
        }

        private static void RefreshGraphics()
        {
            if (pawn == null || pawn.Drawer == null || pawn.Drawer.renderer == null)
            {
                return;
            }

            pawn.Drawer.renderer.SetAllGraphicsDirty();
            PawnRenderTree tree = pawn.Drawer.renderer.renderTree;
            if (tree != null)
            {
                tree.SetDirty();
            }
        }

        private static bool EquipTemporaryShell()
        {
            ThingDef def = FindShellApparelDef();
            if (def == null)
            {
                Fail("shell", "no vanilla Shell layer apparel def found");
                return false;
            }

            ThingDef stuff = ResolveClothStuff(def);
            return WearTemporaryApparel(def, stuff, "shell", out temporaryShell);
        }

        private static ThingDef FindShellApparelDef()
        {
            string[] names = { "Apparel_Parka", "Apparel_Duster" };
            for (int i = 0; i < names.Length; i++)
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(names[i]);
                if (def == null || def.apparel == null || def.apparel.layers == null)
                {
                    continue;
                }

                if (ApparelLayerDefOf.Shell != null
                    && def.apparel.layers.Contains(ApparelLayerDefOf.Shell))
                {
                    return def;
                }
            }

            return null;
        }

        private static bool EquipTemporaryHat()
        {
            ThingDef def = FindApparelDef("Apparel_CowboyHat", "Apparel_Tuque");
            if (def == null)
            {
                Fail("hat", "no vanilla hat apparel def found");
                return false;
            }

            ThingDef stuff = ResolveClothStuff(def);
            return WearTemporaryApparel(def, stuff, "hat", out temporaryHat);
        }

        private static bool EquipTemporaryGlasses()
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail("ASFR_SmokeTestGlasses");
            if (def == null)
            {
                Fail("glasses", "ASFR_SmokeTestGlasses def missing");
                return false;
            }

            return WearTemporaryApparel(def, null, "glasses", out temporaryGlasses);
        }

        private static ThingDef FindApparelDef(params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(names[i]);
                if (def != null && def.apparel != null)
                {
                    return def;
                }
            }

            return null;
        }

        private static ThingDef ResolveClothStuff(ThingDef def)
        {
            if (def == null || !def.MadeFromStuff)
            {
                return null;
            }

            ThingDef cloth = DefDatabase<ThingDef>.GetNamedSilentFail("Cloth");
            if (cloth != null)
            {
                return cloth;
            }

            return GenStuff.DefaultStuffFor(def);
        }

        private static bool WearTemporaryApparel(
            ThingDef def,
            ThingDef stuff,
            string role,
            out Apparel equipped)
        {
            equipped = null;
            if (pawn == null || pawn.apparel == null)
            {
                Fail("apparel", role + " pawn apparel tracker unavailable");
                return false;
            }

            if (def == null)
            {
                Fail("apparel", role + " apparel def unavailable");
                return false;
            }

            Thing made;
            try
            {
                made = ThingMaker.MakeThing(def, stuff);
            }
            catch (Exception ex)
            {
                Fail("apparel", role + " make failed "
                    + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            Apparel apparel = made as Apparel;
            if (apparel == null)
            {
                DestroyTemporaryThing(made);
                Fail("apparel", role + " def is not Apparel: " + def.defName);
                return false;
            }

            if (!apparel.PawnCanWear(pawn, true))
            {
                DestroyTemporaryThing(apparel);
                Fail("apparel", role + " PawnCanWear returned false def=" + def.defName);
                return false;
            }

            pawn.apparel.Wear(apparel, false);
            List<Apparel> worn = pawn.apparel.WornApparel;
            if (worn == null || !worn.Contains(apparel))
            {
                DestroyTemporaryThing(apparel);
                Fail("apparel", role + " Wear did not retain apparel def=" + def.defName);
                return false;
            }

            equipped = apparel;
            RefreshGraphics();
            Info("shot=" + Num(shotIndex)
                + " action=equip role=" + role
                + " def=" + def.defName
                + " stuff=" + (stuff != null ? stuff.defName : "(none)")
                + " apparel=" + ApparelCount(pawn));
            return true;
        }

        private static bool RemoveTemporaryApparel(ref Apparel field, string role)
        {
            try
            {
                if (field == null)
                {
                    return true;
                }

                Apparel apparel = field;
                string defName = apparel.def != null ? apparel.def.defName : "(null)";
                if (pawn != null && pawn.apparel != null)
                {
                    List<Apparel> worn = pawn.apparel.WornApparel;
                    if (worn != null && worn.Contains(apparel))
                    {
                        pawn.apparel.Remove(apparel);
                    }
                }

                if (!apparel.Destroyed)
                {
                    apparel.Destroy(DestroyMode.Vanish);
                }

                field = null;
                RefreshGraphics();
                Info("shot=" + Num(shotIndex)
                    + " action=unequip role=" + role
                    + " def=" + defName
                    + " apparel=" + ApparelCount(pawn));
                return true;
            }
            catch (Exception ex)
            {
                Fail("apparelRemove", role + " " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        private static void DestroyTemporaryThing(Thing thing)
        {
            if (thing == null || thing.Destroyed)
            {
                return;
            }

            thing.Destroy(DestroyMode.Vanish);
        }

        private static bool SpawnBedAndLayPawn()
        {
            if (pawn == null || !pawn.Spawned || pawn.Map == null)
            {
                Fail("bed", "pawn unavailable for bed setup");
                return false;
            }

            Map map = pawn.Map;
            IntVec3 bedCell = FindBedCell(pawn.Position, map);
            if (!bedCell.IsValid)
            {
                Fail("bed", "no free bed cell found near " + pawn.Position);
                return false;
            }

            ThingDef bedDef = ThingDefOf.Bed;
            if (bedDef == null)
            {
                Fail("bed", "ThingDefOf.Bed unavailable");
                return false;
            }

            Building_Bed bed = ThingMaker.MakeThing(bedDef, ThingDefOf.WoodLog) as Building_Bed;
            if (bed == null)
            {
                Fail("bed", "ThingMaker.MakeThing did not create Building_Bed");
                return false;
            }

            bed.SetFaction(Faction.OfPlayer);
            try
            {
                GenSpawn.Spawn(bed, bedCell, map);
            }
            catch (Exception ex)
            {
                DestroyTemporaryThing(bed);
                Fail("bed", "spawn failed " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            if (!bed.Spawned)
            {
                DestroyTemporaryThing(bed);
                Fail("bed", "bed did not spawn at " + bedCell);
                return false;
            }

            bed.Medical = true;
            if (!bed.Medical)
            {
                DestroyTemporaryThing(bed);
                Fail("bed", "bed.Medical did not become true");
                return false;
            }

            tempBed = bed;
            if (pawn.jobs == null)
            {
                Fail("bed", "pawn.jobs unavailable");
                return false;
            }

            if (pawn.CurJob != null)
            {
                pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            }

            IntVec3 sleepCell = bed.GetSleepingSlotPos(0);
            if (!sleepCell.IsValid || !sleepCell.InBounds(map))
            {
                Fail("bed", "invalid sleeping slot cell " + sleepCell);
                return false;
            }

            pawn.Position = sleepCell;
            pawn.Notify_Teleported(true, true);
            Job job = JobMaker.MakeJob(JobDefOf.LayDown, bed);
            job.playerForced = true;
            pawn.jobs.StartJob(
                job,
                JobCondition.InterruptForced,
                null,
                false,
                false,
                null,
                null,
                false,
                false,
                null,
                false,
                false,
                false);
            Info("shot=" + Num(shotIndex)
                + " action=bedSpawn def=" + bed.def.defName
                + " cell=" + bed.Position
                + " sleepCell=" + sleepCell
                + " medical=" + bed.Medical
                + " job=" + (pawn.CurJobDef != null ? pawn.CurJobDef.defName : "(none)")
                + " posture=" + Posture(pawn)
                + " inBed=" + InBed(pawn));
            return true;
        }

        private static IntVec3 FindBedCell(IntVec3 anchor, Map map)
        {
            if (map == null)
            {
                return IntVec3.Invalid;
            }

            for (int radius = 1; radius <= 6; radius++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        if (Math.Abs(dx) != radius && Math.Abs(dz) != radius)
                        {
                            continue;
                        }

                        IntVec3 cell = new IntVec3(anchor.x + dx, 0, anchor.z + dz);
                        if (IsBedFootprintFree(cell, map))
                        {
                            return cell;
                        }
                    }
                }
            }

            return IntVec3.Invalid;
        }

        private static bool IsBedFootprintFree(IntVec3 cell, Map map)
        {
            if (map == null || !cell.InBounds(map))
            {
                return false;
            }

            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    IntVec3 c = new IntVec3(cell.x + dx, 0, cell.z + dz);
                    if (!c.InBounds(map))
                    {
                        return false;
                    }

                    if (!c.Standable(map) || c.GetEdifice(map) != null)
                    {
                        return false;
                    }

                    if (AnyPawnAt(c, map))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool CleanupAndRestore()
        {
            if (!RemoveTemporaryApparel(ref temporaryHat, "hat"))
            {
                return false;
            }

            if (!RemoveTemporaryApparel(ref temporaryGlasses, "glasses"))
            {
                return false;
            }

            if (!RemoveTemporaryApparel(ref temporaryShell, "shell"))
            {
                return false;
            }

            bool removed = AsfrApi.Remove(pawn);
            Info("shot=" + Num(shotIndex) + " action=remove ok=" + removed);
            if (!removed)
            {
                Fail("remove", "AsfrApi.Remove returned false");
                return false;
            }

            if (pawn.health != null)
            {
                try
                {
                    pawn.health.CheckForStateChange(null, null);
                }
                catch
                {
                    // State refresh is best-effort; the explicit checks below verify result.
                }
            }

            if (!pawn.Downed)
            {
                try
                {
                    RestUtility.WakeUp(pawn, false);
                }
                catch
                {
                    // Fall through to EndCurrentJob below.
                }
            }

            if (pawn.jobs != null && pawn.CurJob != null)
            {
                try
                {
                    pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                }
                catch
                {
                    // Cleanup continues; shot 08 verifies posture explicitly.
                }
            }

            if (tempBed != null)
            {
                try
                {
                    IntVec3 bedCell = tempBed.Position;
                    if (!tempBed.Destroyed)
                    {
                        tempBed.Destroy(DestroyMode.Vanish);
                    }

                    Info("shot=" + Num(shotIndex)
                        + " action=bedDestroyed cell=" + bedCell);
                }
                catch (Exception ex)
                {
                    Fail("bedDestroy", ex.GetType().Name + ": " + ex.Message);
                    return false;
                }

                tempBed = null;
            }

            if (stateSaved && pawn.story != null && originalBodyType != null)
            {
                pawn.story.bodyType = originalBodyType;
            }

            if (stateSaved)
            {
                pawn.Rotation = savedRotation;
                if (savedPosition.IsValid
                    && pawn.Map != null
                    && savedPosition.InBounds(pawn.Map)
                    && savedPosition != pawn.Position
                    && savedPosition.Standable(pawn.Map)
                    && savedPosition.GetEdifice(pawn.Map) == null)
                {
                    pawn.Position = savedPosition;
                    pawn.Notify_Teleported(true, true);
                }
            }

            RefreshGraphics();
            Info("shot=" + Num(shotIndex)
                + " action=restore bodyType=" + BodyType(pawn)
                + " facing=" + Facing(pawn)
                + " position=" + Position(pawn)
                + " posture=" + Posture(pawn)
                + " inBed=" + InBed(pawn));
            return true;
        }

        private static bool EnforceFacingAndVerify()
        {
            try
            {
                EnforceFacingBeforeCapture();
            }
            catch (Exception ex)
            {
                Fail("facing", ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            return VerifyShotStateBeforeCapture();
        }

        private static void EnforceFacingBeforeCapture()
        {
            if (pawn == null || !pawn.Spawned)
            {
                return;
            }

            if (shotIndex == Shot07Index)
            {
                return;
            }

            if (pawn.jobs != null && pawn.CurJob != null && !pawn.Downed)
            {
                pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            }

            if (shotIndex == Shot08Index)
            {
                if (stateSaved && pawn.Rotation != savedRotation)
                {
                    pawn.Rotation = savedRotation;
                }
            }
            else if (shotIndex == Shot06Index)
            {
                if (pawn.Rotation != Rot4.South)
                {
                    pawn.Rotation = Rot4.South;
                }
            }
            else
            {
                if (pawn.Rotation != Rot4.North)
                {
                    pawn.Rotation = Rot4.North;
                }
            }
        }

        private static bool VerifyShotStateBeforeCapture()
        {
            if (!CheckTargetOnMap("before capture shot " + Num(shotIndex)))
            {
                return false;
            }

            if (shotIndex == Shot08Index)
            {
                return VerifyCleanedState();
            }

            Hediff_AsfrSolidification present;
            if (!AsfrApi.TryGet(pawn, out present) || present == null)
            {
                Fail("state", "hediff missing after apply");
                return false;
            }

            string expectedMaterial = Materials[shotIndex];
            float expectedSeverity = Severities[shotIndex];
            if (!string.Equals(present.MaterialDefName, expectedMaterial, StringComparison.Ordinal))
            {
                Fail("state", "material=" + present.MaterialDefName + " expected=" + expectedMaterial);
                return false;
            }

            if (Mathf.Abs(present.Severity - expectedSeverity) > SeverityTolerance)
            {
                Fail("state", "severity=" + F(present.Severity)
                    + " expected=" + F(expectedSeverity));
                return false;
            }

            if (expectedSeverity >= 1.00f && !present.IsFullySealed)
            {
                Fail("state", "100% hediff is not fully sealed");
                return false;
            }

            if (shotIndex == Shot01Index || shotIndex == Shot02Index)
            {
                if (PawnUtility.GetPosture(pawn) != PawnPosture.Standing)
                {
                    Fail("state", "pawn not standing for north shell shot posture=" + Posture(pawn));
                    return false;
                }

                if (pawn.Rotation != Rot4.North)
                {
                    Fail("state", "pawn not facing North for north shell shot facing=" + Facing(pawn));
                    return false;
                }
            }

            if (shotIndex == Shot07Index)
            {
                bool inBed = RestUtility.InBed(pawn);
                Building_Bed currentBed = pawn.CurrentBed();
                string bedLabel = currentBed != null
                    ? currentBed.def.defName + "@" + currentBed.Position + ":medical=" + currentBed.Medical
                    : "(none)";
                Info("state shot=" + Num(shotIndex)
                    + " material=" + present.MaterialDefName
                    + " severity=" + F(present.Severity)
                    + " fullySealed=" + present.IsFullySealed
                    + " inBed=" + inBed
                    + " currentBed=" + bedLabel);
                if (currentBed == null || !inBed)
                {
                    Fail("bed", "pawn is not in bed after wait: inBed=" + inBed
                        + " currentBed=" + bedLabel);
                    return false;
                }
            }
            else
            {
                Info("state shot=" + Num(shotIndex)
                    + " material=" + present.MaterialDefName
                    + " severity=" + F(present.Severity)
                    + " fullySealed=" + present.IsFullySealed
                    + " posture=" + Posture(pawn));
            }

            return true;
        }

        private static bool VerifyCleanedState()
        {
            Hediff_AsfrSolidification existing;
            if (AsfrApi.TryGet(pawn, out existing))
            {
                Fail("state", "hediff present after cleanup");
                return false;
            }

            if (stateSaved)
            {
                if (pawn.story == null
                    || originalBodyType == null
                    || pawn.story.bodyType != originalBodyType)
                {
                    Fail("state", "bodyType restore failed actual=" + BodyType(pawn)
                        + " expected=" + (originalBodyType != null ? originalBodyType.defName : "(null)"));
                    return false;
                }

                if (pawn.Rotation != savedRotation)
                {
                    Fail("state", "rotation restore failed actual=" + Facing(pawn)
                        + " expected=" + savedRotation);
                    return false;
                }
            }

            if (temporaryShell != null || temporaryHat != null || temporaryGlasses != null)
            {
                Fail("state", "temporary apparel reference still present");
                return false;
            }

            if (tempBed != null && !tempBed.Destroyed)
            {
                Fail("state", "temporary bed still spawned");
                return false;
            }

            int apparelNow = ApparelCount(pawn);
            bool originalApparelIntact = true;
            if (pawn.apparel != null && originalApparel != null)
            {
                List<Apparel> worn = pawn.apparel.WornApparel;
                for (int i = 0; i < originalApparel.Count; i++)
                {
                    Apparel original = originalApparel[i];
                    if (original != null && (worn == null || !worn.Contains(original)))
                    {
                        originalApparelIntact = false;
                        break;
                    }
                }
            }

            if (baseApparelCount >= 0 && apparelNow != baseApparelCount)
            {
                Fail("state", "apparel count residue=" + apparelNow
                    + " expected=" + baseApparelCount);
                return false;
            }

            if (!originalApparelIntact)
            {
                Fail("state", "original apparel not intact after cleanup");
                return false;
            }

            bool downed = pawn.Downed;
            bool inBed = RestUtility.InBed(pawn);
            PawnPosture posture = PawnUtility.GetPosture(pawn);
            if (downed)
            {
                Fail("state", "pawn still downed after cleanup");
                return false;
            }

            if (inBed || pawn.CurrentBed() != null)
            {
                Fail("state", "pawn still in bed after cleanup");
                return false;
            }

            if (posture != PawnPosture.Standing)
            {
                Fail("state", "pawn not standing after cleanup posture=" + posture);
                return false;
            }

            Info("state shot=" + Num(shotIndex)
                + " hediff=false bodyType=" + BodyType(pawn)
                + " facing=" + Facing(pawn)
                + " posture=" + posture
                + " downed=" + downed
                + " inBed=" + inBed
                + " apparel=" + apparelNow
                + " baselineApparel=" + baseApparelCount
                + " originalApparelIntact=" + originalApparelIntact
                + " tempShell=" + (temporaryShell == null)
                + " tempHat=" + (temporaryHat == null)
                + " tempGlasses=" + (temporaryGlasses == null)
                + " tempBed=" + (tempBed == null));
            return true;
        }

        private static void BeginFrameWait()
        {
            if (finished)
            {
                return;
            }

            if (!CheckTargetOnMap("before rendered-frame wait"))
            {
                return;
            }

            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            }

            if ((shotIndex == Shot01Index || shotIndex == Shot02Index) && pawn != null)
            {
                if (pawn.pather != null)
                {
                    pawn.pather.StopDead();
                }

                pawn.Rotation = Rot4.North;
            }

            Find.Selector.ClearSelection();
            CameraJumper.TryJump(pawn.Position, pawn.Map, CameraJumper.MovementMode.Cut);
            if (Find.CurrentMap != pawn.Map)
            {
                Fail("camera", "current map did not switch to target map");
                return;
            }

            CameraDriver driver = Find.CameraDriver;
            if (driver == null)
            {
                Fail("camera", "CameraDriver unavailable");
                return;
            }

            driver.SetRootPosAndSize(pawn.DrawPos, CameraRootSize);
            framesRemaining = RenderFrames;
            phase = Phase.WaitingFrames;
            Info("shot=" + Num(shotIndex)
                + " camera=ready size=" + F(CameraRootSize)
                + " frames=" + RenderFrames);
        }

        private static void RequestScreenshot()
        {
            if (!CheckTargetOnMap("before screenshot request"))
            {
                return;
            }

            if (File.Exists(currentFile))
            {
                Fail("overwrite", "file already exists: " + currentFile);
                return;
            }

            ScreenCapture.CaptureScreenshot(currentFile);
            fileStartReal = Time.realtimeSinceStartup;
            stableSinceReal = 0f;
            lastFileLength = 0;
            phase = Phase.WaitingFile;
            Info("shot=" + Num(shotIndex)
                + " requested file=" + Path.GetFileName(currentFile));
        }

        private static void PollFile()
        {
            float real = Time.realtimeSinceStartup;
            if (real - fileStartReal > ScreenshotTimeoutSeconds)
            {
                Fail("screenshotTimeout", "file not complete: " + Path.GetFileName(currentFile));
                return;
            }

            if (!File.Exists(currentFile))
            {
                return;
            }

            long length = new FileInfo(currentFile).Length;
            if (length <= 0)
            {
                return;
            }

            if (length != lastFileLength)
            {
                lastFileLength = length;
                stableSinceReal = real;
                return;
            }

            if (real - stableSinceReal < FileStableSeconds)
            {
                return;
            }

            Info("shot=" + Num(shotIndex)
                + " written file=" + Path.GetFileName(currentFile)
                + " bytes=" + length);
            successCount++;
            LogShot(shotIndex);
            if (!finished)
            {
                BeginNextShot();
            }
        }

        private static void LogShot(int index)
        {
            string material = "(none)";
            float severity = 0f;
            bool present = false;
            Hediff_AsfrSolidification hediff;
            if (pawn != null)
            {
                present = AsfrApi.TryGet(pawn, out hediff);
                if (present && hediff != null)
                {
                    material = hediff.MaterialDefName;
                    severity = hediff.Severity;
                }
            }

            Info("shot=" + Num(index)
                + " file=" + Path.GetFileName(currentFile)
                + " written=true"
                + " present=" + present
                + " material=" + material
                + " severity=" + F(severity)
                + " facing=" + Facing(pawn)
                + " bodyType=" + BodyType(pawn)
                + " posture=" + Posture(pawn)
                + " downed=" + Downed(pawn)
                + " inBed=" + InBed(pawn)
                + " currentBed=" + CurrentBedLabel(pawn)
                + " map=" + MapId(pawn)
                + " position=" + Position(pawn)
                + " apparel=" + ApparelCount(pawn)
                + " roofed=" + Roofed(pawn));
            LogRenderDiagnostics(index);
        }

        private static void LogRenderDiagnostics(int index)
        {
            try
            {
                RenderSnapshot snap = CaptureRenderSnapshot(pawn);
                bool expPedestal;
                bool expBody;
                bool expHead;
                bool expGlasses;
                bool expBody89;
                string label;
                if (!ExpectedNodesForShot(
                    index,
                    out expPedestal,
                    out expBody,
                    out expHead,
                    out expGlasses,
                    out expBody89,
                    out label))
                {
                    Fail("renderDiag", "unknown shot index " + index);
                    return;
                }

                string missing = string.Empty;
                string unexpected = string.Empty;
                if (expBody89)
                {
                    if (!snap.HasBody || !snap.HasBodyLayer89)
                    {
                        AddToken(ref missing, "AsfrRenderNode_Body@89(layer=" + F(snap.BodyLayer) + ")");
                    }
                }
                else if (expBody && !snap.HasBody)
                {
                    AddToken(ref missing, "AsfrRenderNode_Body");
                }

                if (expPedestal && !snap.HasPedestal)
                {
                    AddToken(ref missing, "AsfrRenderNode_Pedestal");
                }

                if (expHead && !snap.HasHead)
                {
                    AddToken(ref missing, "AsfrRenderNode_Head");
                }

                if (expGlasses && !snap.HasGlassesGlint)
                {
                    AddToken(ref missing, "AsfrRenderNode_GlassesGlint");
                }

                if (!expPedestal && snap.HasPedestal)
                {
                    AddToken(ref unexpected, "AsfrRenderNode_Pedestal");
                }

                if (!expBody && snap.HasBody)
                {
                    AddToken(ref unexpected, "AsfrRenderNode_Body");
                }

                if (!expHead && snap.HasHead)
                {
                    AddToken(ref unexpected, "AsfrRenderNode_Head");
                }

                if (!expGlasses && snap.HasGlassesGlint)
                {
                    AddToken(ref unexpected, "AsfrRenderNode_GlassesGlint");
                }

                if (index == Shot07Index && !snap.ParmsBed)
                {
                    AddToken(ref missing, "parms.bed");
                }

                bool expectedNodesOk = missing.Length == 0 && unexpected.Length == 0;
                Info("renderDiag shot=" + Num(index)
                    + " case=" + label
                    + " nodes=" + snap.Nodes
                    + " cameraRootSize=" + snap.CameraRootSize
                    + " useCached=" + snap.UseCached
                    + " parmsFound=" + snap.ParmsFound
                    + " parmsFacing=" + snap.ParmsFacing
                    + " parmsBed=" + snap.ParmsBed
                    + " inBed=" + InBed(pawn)
                    + " currentBed=" + CurrentBedLabel(pawn)
                    + " expectedNodesOk=" + expectedNodesOk);
                if (!expectedNodesOk)
                {
                    Fail("renderNode", "shot=" + Num(index)
                        + " missing=" + (missing.Length > 0 ? missing : "(none)")
                        + " unexpected=" + (unexpected.Length > 0 ? unexpected : "(none)"));
                }
            }
            catch (Exception ex)
            {
                Info("renderDiag shot=" + Num(index)
                    + " error=" + ex.GetType().Name + ": " + ex.Message);
                Fail("renderDiag", ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static bool ExpectedNodesForShot(
            int index,
            out bool pedestal,
            out bool body,
            out bool head,
            out bool glasses,
            out bool body89,
            out string label)
        {
            pedestal = false;
            body = false;
            head = false;
            glasses = false;
            body89 = false;
            switch (index)
            {
                case Shot01Index:
                    body = true;
                    body89 = true;
                    label = "north_marble_60";
                    return true;
                case Shot02Index:
                    body = true;
                    body89 = true;
                    label = "north_shell_ice_60";
                    return true;
                case Shot03Index:
                    body = true;
                    head = true;
                    label = "fat_marble_100";
                    return true;
                case Shot04Index:
                    body = true;
                    head = true;
                    label = "hulk_obsidian_100";
                    return true;
                case Shot05Index:
                    body = true;
                    head = true;
                    label = "thin_ice_100";
                    return true;
                case Shot06Index:
                    body = true;
                    head = true;
                    glasses = true;
                    label = "male_hat_glasses_100";
                    return true;
                case Shot07Index:
                    body = tempBed != null
                        && tempBed.def != null
                        && tempBed.def.building != null
                        && tempBed.def.building.bed_showSleeperBody;
                    head = true;
                    label = "inbed_sealed_no_pedestal";
                    return true;
                case Shot08Index:
                    label = "cleaned";
                    return true;
                default:
                    label = "unknown";
                    return false;
            }
        }

        private static RenderSnapshot CaptureRenderSnapshot(Pawn target)
        {
            RenderSnapshot snap = new RenderSnapshot();
            string nodes = "(none)";
            string cameraRootSize = "(none)";
            string useCached = "(none)";
            bool hasPedestal = false;
            bool hasBody = false;
            bool hasHead = false;
            bool hasGlassesGlint = false;
            bool hasBodyLayer89 = false;
            float bodyLayer = 0f;
            bool parmsFound = false;
            bool hasParms = false;
            PawnDrawParms parms = default(PawnDrawParms);

            if (target != null && target.Drawer != null)
            {
                PawnRenderer renderer = target.Drawer.renderer;
                if (renderer != null)
                {
                    if (renderTreeField == null)
                    {
                        renderTreeField = typeof(PawnRenderer).GetField(
                            "renderTree",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    }

                    PawnRenderTree tree = renderTreeField != null
                        ? renderTreeField.GetValue(renderer) as PawnRenderTree
                        : null;
                    if (oldParmsField == null)
                    {
                        oldParmsField = typeof(PawnRenderTree).GetField(
                            "oldParms",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    }

                    if (tree != null
                        && oldParmsField != null
                        && oldParmsField.FieldType == typeof(PawnDrawParms))
                    {
                        object oldParmsValue = oldParmsField.GetValue(tree);
                        if (oldParmsValue is PawnDrawParms)
                        {
                            parms = (PawnDrawParms)oldParmsValue;
                            hasParms = true;
                            parmsFound = true;
                        }
                    }

                    if (resultsField == null)
                    {
                        resultsField = typeof(PawnRenderer).GetField(
                            "results",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    }

                    object resultsObj = resultsField != null
                        ? resultsField.GetValue(renderer)
                        : null;
                    if (resultsObj != null)
                    {
                        Type resultsType = resultsObj.GetType();
                        if (useCachedField == null)
                        {
                            useCachedField = resultsType.GetField(
                                "useCached",
                                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        }

                        if (useCachedField != null)
                        {
                            object cachedValue = useCachedField.GetValue(resultsObj);
                            if (cachedValue is bool)
                            {
                                useCached = ((bool)cachedValue).ToString();
                            }
                        }

                        if (!hasParms)
                        {
                            if (resultsValidField == null)
                            {
                                resultsValidField = resultsType.GetField(
                                    "valid",
                                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            }

                            bool resultsValid = false;
                            if (resultsValidField != null)
                            {
                                object validValue = resultsValidField.GetValue(resultsObj);
                                if (validValue is bool)
                                {
                                    resultsValid = (bool)validValue;
                                }
                            }

                            if (resultsValid)
                            {
                                if (resultsParmsField == null)
                                {
                                    resultsParmsField = resultsType.GetField(
                                        "parms",
                                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                }

                                if (resultsParmsField != null
                                    && resultsParmsField.FieldType == typeof(PawnDrawParms))
                                {
                                    object parmsValue = resultsParmsField.GetValue(resultsObj);
                                    if (parmsValue is PawnDrawParms)
                                    {
                                        parms = (PawnDrawParms)parmsValue;
                                        hasParms = true;
                                        parmsFound = true;
                                    }
                                }
                            }
                        }
                    }

                    if (!hasParms)
                    {
                        parms = new PawnDrawParms();
                        parms.pawn = target;
                        parms.facing = target.Rotation;
                        hasParms = true;
                    }

                    if (drawRequestsField == null)
                    {
                        drawRequestsField = typeof(PawnRenderTree).GetField(
                            "drawRequests",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    }

                    System.Collections.IList drawRequests = null;
                    if (tree != null && drawRequestsField != null)
                    {
                        drawRequests = drawRequestsField.GetValue(tree)
                            as System.Collections.IList;
                    }

                    if (drawRequests != null)
                    {
                        string built = string.Empty;
                        for (int i = 0; i < drawRequests.Count; i++)
                        {
                            object request = drawRequests[i];
                            if (request == null)
                            {
                                continue;
                            }

                            Type requestType = request.GetType();
                            FieldInfo nodeField = requestType.GetField(
                                "node",
                                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            PawnRenderNode node = nodeField != null
                                ? nodeField.GetValue(request) as PawnRenderNode
                                : null;
                            if (node == null)
                            {
                                continue;
                            }

                            string nodeType = node.GetType().Name ?? "(null)";
                            if (!nodeType.StartsWith("Asfr", StringComparison.Ordinal)
                                && !string.Equals(
                                    nodeType,
                                    "PawnRenderNode_Apparel",
                                    StringComparison.Ordinal))
                            {
                                continue;
                            }

                            if (string.Equals(
                                nodeType,
                                "AsfrRenderNode_Pedestal",
                                StringComparison.Ordinal))
                            {
                                hasPedestal = true;
                            }
                            else if (string.Equals(
                                nodeType,
                                "AsfrRenderNode_Body",
                                StringComparison.Ordinal))
                            {
                                hasBody = true;
                            }
                            else if (string.Equals(
                                nodeType,
                                "AsfrRenderNode_Head",
                                StringComparison.Ordinal))
                            {
                                hasHead = true;
                            }
                            else if (string.Equals(
                                nodeType,
                                "AsfrRenderNode_GlassesGlint",
                                StringComparison.Ordinal))
                            {
                                hasGlassesGlint = true;
                            }

                            float layer = node.Props != null ? node.Props.baseLayer : 0f;
                            if (hasParms && node.Worker != null)
                            {
                                try
                                {
                                    layer = node.Worker.LayerFor(node, parms);
                                }
                                catch
                                {
                                    // Keep the configured base layer fallback.
                                }
                            }

                            if (string.Equals(
                                nodeType,
                                "AsfrRenderNode_Body",
                                StringComparison.Ordinal))
                            {
                                bodyLayer = layer;
                                if (Mathf.Abs(layer - 89f) <= 0.01f)
                                {
                                    hasBodyLayer89 = true;
                                }
                            }

                            FieldInfo meshField = requestType.GetField(
                                "mesh",
                                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            Mesh mesh = meshField != null
                                ? meshField.GetValue(request) as Mesh
                                : null;
                            FieldInfo materialField = requestType.GetField(
                                "material",
                                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            Material material = materialField != null
                                ? materialField.GetValue(request) as Material
                                : null;
                            string shaderName = material != null
                                && material.shader != null
                                && !string.IsNullOrEmpty(material.shader.name)
                                ? material.shader.name
                                : "(none)";
                            bool hasMask = false;
                            if (material != null)
                            {
                                try
                                {
                                    hasMask = material.HasProperty("_MaskTex")
                                        && material.GetTexture("_MaskTex") != null;
                                }
                                catch
                                {
                                    hasMask = false;
                                }
                            }

                            string meshName = mesh != null
                                ? (string.IsNullOrEmpty(mesh.name) ? "(unnamed)" : mesh.name)
                                : "(null)";
                            string entry = nodeType
                                + "@" + F(layer)
                                + ":" + shaderName
                                + ":" + (hasMask ? "True" : "False")
                                + ":" + meshName;
                            if (built.Length > 0)
                            {
                                built += ",";
                            }

                            built += entry;
                        }

                        if (built.Length > 0)
                        {
                            nodes = built;
                        }
                    }
                }
            }

            CameraDriver driver = Find.CameraDriver;
            if (driver != null)
            {
                cameraRootSize = F(driver.RootSize);
            }

            snap.Nodes = nodes;
            snap.CameraRootSize = cameraRootSize;
            snap.UseCached = useCached;
            snap.HasPedestal = hasPedestal;
            snap.HasBody = hasBody;
            snap.HasHead = hasHead;
            snap.HasGlassesGlint = hasGlassesGlint;
            snap.HasBodyLayer89 = hasBodyLayer89;
            snap.BodyLayer = bodyLayer;
            snap.ParmsFound = parmsFound;
            snap.ParmsBed = hasParms && parms.bed != null;
            snap.ParmsFacing = hasParms ? parms.facing.ToString() : "(null)";
            return snap;
        }

        private static void AddToken(ref string target, string token)
        {
            if (target.Length > 0)
            {
                target += ",";
            }

            target += token;
        }

        private static bool CreateDirectory()
        {
            try
            {
                if (!SmokeRunner.IsSandboxSavePathForVisual())
                {
                    Fail("path", "save path is not SandboxSave");
                    return false;
                }

                string root = Path.GetFullPath(GenFilePaths.SaveDataFolderPath).TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                if (!string.Equals(
                    Path.GetFileName(root),
                    "SandboxSave",
                    StringComparison.OrdinalIgnoreCase))
                {
                    Fail("path", "SandboxSave leaf check failed: " + root);
                    return false;
                }

                string name = "ASFR-VisualEdge-"
                    + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                    + "-"
                    + Guid.NewGuid().ToString("N").Substring(0, 6);
                string full = Path.GetFullPath(Path.Combine(root, name));
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    Fail("path", "visualEdge directory escaped SandboxSave: " + full);
                    return false;
                }

                if (Directory.Exists(full) || File.Exists(full))
                {
                    Fail("path", "visualEdge directory already exists: " + full);
                    return false;
                }

                Directory.CreateDirectory(full);
                screenshotDir = full;
                Info("directory=" + screenshotDir);
                return true;
            }
            catch (Exception ex)
            {
                Fail("path", ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        private static bool CheckTargetOnMap(string stage)
        {
            if (pawn != null && pawn.Spawned && pawn.Map != null && !pawn.Dead)
            {
                return true;
            }

            Fail("target", stage + ": target left the map or died");
            return false;
        }

        private static string Describe(Pawn p)
        {
            return "map=" + MapId(p)
                + " position=" + Position(p)
                + " facing=" + Facing(p)
                + " bodyType=" + BodyType(p)
                + " posture=" + Posture(p)
                + " downed=" + Downed(p)
                + " apparel=" + ApparelCount(p)
                + " roofed=" + Roofed(p)
                + " awake=" + Awake(p)
                + " inBed=" + InBed(p);
        }

        private static string Facing(Pawn p)
        {
            return p == null ? "(null)" : p.Rotation.ToString();
        }

        private static string BodyType(Pawn p)
        {
            if (p == null || p.story == null || p.story.bodyType == null)
            {
                return "(null)";
            }

            return p.story.bodyType.defName;
        }

        private static string Posture(Pawn p)
        {
            return p == null ? "(null)" : PawnUtility.GetPosture(p).ToString();
        }

        private static bool Downed(Pawn p)
        {
            return p != null && p.Downed;
        }

        private static int MapId(Pawn p)
        {
            return p == null || p.Map == null ? -1 : p.Map.uniqueID;
        }

        private static string Position(Pawn p)
        {
            return p == null ? "(null)" : p.Position.ToString();
        }

        private static int ApparelCount(Pawn p)
        {
            return p == null || p.apparel == null ? -1 : p.apparel.WornApparelCount;
        }

        private static bool Roofed(Pawn p)
        {
            return p != null
                && p.Map != null
                && p.Map.roofGrid != null
                && p.Map.roofGrid.Roofed(p.Position);
        }

        private static bool Awake(Pawn p)
        {
            return p != null && RestUtility.Awake(p);
        }

        private static bool InBed(Pawn p)
        {
            return p != null && RestUtility.InBed(p);
        }

        private static string CurrentBedLabel(Pawn p)
        {
            if (p == null)
            {
                return "(null)";
            }

            Building_Bed bed = p.CurrentBed();
            if (bed == null)
            {
                return "(none)";
            }

            return bed.def.defName
                + "@" + bed.Position
                + ":medical=" + bed.Medical;
        }

        private static void Fail(string step, string reason)
        {
            if (finished)
            {
                return;
            }

            failed = true;
            failureStep = step;
            failureReason = reason;
            Log.Warning(Prefix + "FAIL step=" + step
                + " shot=" + (shotIndex + 1)
                + " file=" + (string.IsNullOrEmpty(currentFile) ? "(none)" : Path.GetFileName(currentFile))
                + " reason=" + reason);
            Finish("FAIL");
        }

        private static void Finish(string result)
        {
            if (finished)
            {
                return;
            }

            finished = true;
            Active = false;
            phase = Phase.Done;
            Info("shots=" + successCount + "/" + Files.Length
                + " dir=" + (screenshotDir ?? "(none)")
                + " failed=" + failed
                + (failureStep == null ? string.Empty : " failedStep=" + failureStep + " reason=" + failureReason));
            if (result == "FAIL")
            {
                Log.Error(Prefix + "RESULT=FAIL");
            }
            else
            {
                Info("RESULT=" + result);
            }

            SmokeRunner.EndVisualEdge();
        }

        private static string F(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string Num(int index)
        {
            return (index + 1).ToString("00", CultureInfo.InvariantCulture);
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }
    }
}
