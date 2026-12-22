using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR.Smoke
{
    public static class AsfrVisualRunner
    {
        public const string Prefix = "[ASFR-Visual] ";
        private const string Marble = "MEASFR_Marble";
        private const string Obsidian = "MEASFR_Obsidian";
        private const string Ice = "MEASFR_Ice";
        private const int SelectionTimeoutTicks = 600;
        private const int RenderFrames = 8;
        private const float CameraRootSize = 4f;
        private const float CameraPlusTargetOrthoSize = 4.5f;
        private const float OverallTimeoutSeconds = 180f;
        private const float ScreenshotTimeoutSeconds = 15f;
        private const float FileStableSeconds = 0.20f;
        private const float SeverityTolerance = 0.005f;
        private const int Shot11Index = 10;
        private const int Shot12Index = 11;

        private static readonly string[] EyewearKeywords =
        {
            "Glass",
            "Goggle",
            "Spectacle",
            "Monocle",
            "Visor",
            "Eyewear",
            "Sunglass",
            "Shades"
        };

        private static readonly string[] Files =
        {
            "01_initial.png",
            "02_marble_15.png",
            "03_marble_60.png",
            "04_obsidian_60.png",
            "05_ice_60.png",
            "06_marble_80.png",
            "07_marble_100.png",
            "08_removed.png",
            "09_obsidian_100.png",
            "10_ice_100.png",
            "11_marble_glasses_80.png",
            "12_final_removed.png"
        };

        private static readonly string[] Materials =
        {
            null,
            Marble,
            Marble,
            Obsidian,
            Ice,
            Marble,
            Marble,
            null,
            Obsidian,
            Ice,
            Marble,
            null
        };

        private static readonly float[] Severities =
        {
            0f,
            0.15f,
            0.60f,
            0.60f,
            0.60f,
            0.80f,
            1.00f,
            0f,
            1.00f,
            1.00f,
            0.80f,
            0f
        };

        private static readonly bool[] NeedTicks =
        {
            false,
            true,
            true,
            false,
            false,
            true,
            true,
            true,
            true,
            true,
            true,
            true
        };

        private static readonly int[] TickWaits =
        {
            0,
            12,
            12,
            0,
            0,
            20,
            20,
            20,
            20,
            8,
            12,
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
        private static string selectionGap;
        private static int baseApparelCount;
        private static Apparel temporaryEyewear;
        private static string eyewearEquippedDefName;
        private static bool eyewearWearAttempted;
        private static FieldInfo renderTreeField;
        private static FieldInfo drawRequestsField;
        private static FieldInfo resultsField;
        private static FieldInfo useCachedField;
        private static FieldInfo resultsParmsField;
        private static FieldInfo oldParmsField;
        private static FieldInfo resultsValidField;
        private static MethodInfo hasEyewearMethod;
        private static bool hasEyewearMethodResolved;
        private static Rot4 savedRotation;
        private static bool rotationSaved;

        private static bool cameraReflectResolved;
        private static FieldInfo camRootPosField;
        private static FieldInfo camRootSizeField;
        private static FieldInfo camDesiredSizeField;
        private static FieldInfo camVelocityField;
        private static FieldInfo camDesiredDollyField;
        private static FieldInfo camDesiredDollyRawField;
        private static MethodInfo camApplyPosMethod;
        private static bool cameraPlusDetected;
        private static FieldInfo camPlusSettingsField;
        private static FieldInfo camPlusZoomToMouseField;
        private static MethodInfo camPlusLerpRootSizeMethod;
        private static bool camPlusZoomToMouseOverridden;
        private static bool camPlusOriginalZoomToMouse;

        private enum Phase
        {
            Select,
            WaitingTicks,
            WaitingFrames,
            WaitingFile,
            Done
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
            selectionGap = null;
            baseApparelCount = -1;
            temporaryEyewear = null;
            eyewearEquippedDefName = null;
            eyewearWearAttempted = false;
            rotationSaved = false;
            flowStartReal = Time.realtimeSinceStartup;
            Active = true;
            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }

            Info("begin; looking for a standing, unroofed, normally dressed healthy adult colonist");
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
                    if (pawn != null && pawn.Spawned && pawn.Map != null)
                    {
                        LockCameraOnPawn(Find.CameraDriver, pawn);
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
            Pawn found = SmokeRunner.FindPawnForVisual() ?? FindFallbackVisualPawn();
            if (found == null)
            {
                if (now >= selectionDeadline)
                {
                    Info("no eligible target before selection timeout");
                    Finish("SKIP");
                }

                return;
            }

            if (!found.Spawned || found.Map == null)
            {
                Info("target candidate left the map before selection");
                Finish("SKIP");
                return;
            }

            pawn = found;
            baseApparelCount = ApparelCount(pawn);
            selectionGap = SelectionGap(pawn);
            if (!string.IsNullOrEmpty(selectionGap))
            {
                Info("GAP selection " + selectionGap);
            }

            if (!CreateDirectory())
            {
                return;
            }

            Info("selected " + pawn.LabelShort + " " + Describe(pawn));
            Find.Selector.ClearSelection();
            shotIndex = -1;
            successCount = 0;
            BeginNextShot();
        }

        private static Pawn FindFallbackVisualPawn()
        {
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

            Pawn best = null;
            int bestScore = -1;
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn c = colonists[i];
                Hediff_AsfrSolidification existing;
                if (c == null
                    || c.Dead
                    || c.Downed
                    || !c.Spawned
                    || !MindExpansionEligibility.IsEligibleAdult(c)
                    || AsfrApi.TryGet(c, out existing))
                {
                    continue;
                }

                int score = 0;
                if (PawnUtility.GetPosture(c) == PawnPosture.Standing)
                {
                    score += 100;
                }

                if (RestUtility.Awake(c) && !RestUtility.InBed(c))
                {
                    score += 40;
                }

                if (c.apparel != null && c.apparel.WornApparelCount > 0)
                {
                    score += 20;
                }

                if (!c.Position.Roofed(map))
                {
                    score += 20;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }

            return best;
        }

        private static void TickWait()
        {
            if (ticksRemaining > 0)
            {
                ticksRemaining--;
            }

            if (ticksRemaining <= 0)
            {
                BeginFrameWait();
            }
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
                Finish("PASS");
                return;
            }

            if (shotIndex == Shot12Index && rotationSaved)
            {
                if (pawn != null)
                {
                    pawn.Rotation = savedRotation;
                }

                rotationSaved = false;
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
                if (shotIndex == Shot11Index)
                {
                    savedRotation = pawn.Rotation;
                    rotationSaved = true;
                    pawn.Rotation = Rot4.South;
                }

                if (shotIndex == 0)
                {
                    Hediff_AsfrSolidification existing;
                    if (AsfrApi.TryGet(pawn, out existing))
                    {
                        Fail("initial", "target already has ASFR solidification");
                        return;
                    }
                }
                else if (IsRemoveShot(shotIndex))
                {
                    if (shotIndex == Shot12Index)
                    {
                        if (!RemoveTemporaryEyewear())
                        {
                            return;
                        }
                    }

                    bool removed = AsfrApi.Remove(pawn);
                    Info("shot=" + Num(shotIndex) + " action=remove ok=" + removed);
                    if (!removed)
                    {
                        Fail("remove", "AsfrApi.Remove returned false");
                        return;
                    }
                }
                else
                {
                    bool applied = AsfrApi.Apply(
                        pawn,
                        Materials[shotIndex],
                        Severities[shotIndex],
                        AsfrSolidificationRules.SourceOtherKey,
                        true);
                    Info("shot=" + Num(shotIndex)
                        + " action=apply material=" + Materials[shotIndex]
                        + " targetSeverity=" + F(Severities[shotIndex])
                        + " ok=" + applied);
                    if (!applied)
                    {
                        Fail("apply", "AsfrApi.Apply returned false");
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Fail("apply", ex.GetType().Name + ": " + ex.Message);
                return;
            }

            if (!VerifyShotState())
            {
                return;
            }

            if (shotIndex == Shot11Index)
            {
                TryEquipTemporaryEyewear();
            }

            Info("shot=" + Num(shotIndex)
                + " file=" + Files[shotIndex]
                + " targetMaterial=" + (Materials[shotIndex] ?? "(none)")
                + " targetSeverity=" + F(Severities[shotIndex]));

            if (NeedTicks[shotIndex] && TickWaits[shotIndex] > 0)
            {
                ticksRemaining = TickWaits[shotIndex];
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                phase = Phase.WaitingTicks;
                return;
            }

            BeginFrameWait();
        }

        private static bool VerifyShotState()
        {
            if (IsAbsentShot(shotIndex))
            {
                Hediff_AsfrSolidification existing;
                if (AsfrApi.TryGet(pawn, out existing))
                {
                    Fail("state", "hediff present after " + (shotIndex == 0 ? "initial" : "remove"));
                    return false;
                }

                if (shotIndex == Shot12Index)
                {
                    int apparelNow = ApparelCount(pawn);
                    if (baseApparelCount >= 0 && apparelNow != baseApparelCount)
                    {
                        Fail("state", "apparel count residue=" + apparelNow + " expected=" + baseApparelCount);
                        return false;
                    }

                    Info("state shot=" + Num(shotIndex)
                        + " hediff=false apparel=" + apparelNow
                        + " baselineApparel=" + baseApparelCount
                        + " eyewearResidue=" + HasEyewearInCore(pawn));
                }

                Info("state shot=" + Num(shotIndex) + " hediff=false");
                return true;
            }

            Hediff_AsfrSolidification present;
            if (!AsfrApi.TryGet(pawn, out present) || present == null)
            {
                Fail("state", "hediff missing after apply");
                return false;
            }

            if (!string.Equals(present.MaterialDefName, Materials[shotIndex], StringComparison.Ordinal))
            {
                Fail("state", "material=" + present.MaterialDefName + " expected=" + Materials[shotIndex]);
                return false;
            }

            if (Mathf.Abs(present.Severity - Severities[shotIndex]) > SeverityTolerance)
            {
                Fail("state", "severity=" + F(present.Severity) + " expected=" + F(Severities[shotIndex]));
                return false;
            }

            if (Severities[shotIndex] >= 1.00f && !present.IsFullySealed)
            {
                Fail("state", "100% hediff is not fully sealed");
                return false;
            }

            Info("state shot=" + Num(shotIndex)
                + " material=" + present.MaterialDefName
                + " severity=" + F(present.Severity)
                + " fullySealed=" + present.IsFullySealed);
            return true;
        }

        private static bool IsRemoveShot(int index)
        {
            return index == 7 || index == Files.Length - 1;
        }

        private static bool IsAbsentShot(int index)
        {
            return index == 0 || IsRemoveShot(index);
        }

        private static void TryEquipTemporaryEyewear()
        {
            if (eyewearWearAttempted)
            {
                return;
            }

            eyewearWearAttempted = true;
            try
            {
                if (pawn == null || pawn.apparel == null)
                {
                    Info("GAP eyewearDef=none reason=noApparelTracker");
                    return;
                }

                ThingDef def = FindEyewearDef(pawn);
                if (def == null)
                {
                    Info("GAP eyewearDef=none");
                    return;
                }

                Thing made = ThingMaker.MakeThing(def, null);
                Apparel apparel = made as Apparel;
                if (apparel == null)
                {
                    if (made != null)
                    {
                        made.Destroy(DestroyMode.Vanish);
                    }

                    Info("GAP eyewearDef=none reason=notApparel def=" + def.defName);
                    return;
                }

                if (!apparel.PawnCanWear(pawn, true))
                {
                    apparel.Destroy(DestroyMode.Vanish);
                    Info("GAP eyewearDef=none reason=cannotWear def=" + def.defName);
                    return;
                }

                pawn.apparel.Wear(apparel, false);
                List<Apparel> worn = pawn.apparel.WornApparel;
                bool wornNow = worn != null && worn.Contains(apparel);
                if (wornNow)
                {
                    temporaryEyewear = apparel;
                    eyewearEquippedDefName = def.defName;
                }
                else
                {
                    if (!apparel.Destroyed)
                    {
                        apparel.Destroy(DestroyMode.Vanish);
                    }
                }

                Info("eyewearEquipped=" + (def.defName ?? "(null)")
                    + " hasEyewear=" + HasEyewearInCore(pawn));
            }
            catch (Exception ex)
            {
                Info("GAP eyewearDef=none reason=exception "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static bool RemoveTemporaryEyewear()
        {
            try
            {
                if (temporaryEyewear == null)
                {
                    return true;
                }

                string defName = eyewearEquippedDefName
                    ?? (temporaryEyewear.def != null ? temporaryEyewear.def.defName : "(null)");
                if (pawn != null && pawn.apparel != null)
                {
                    List<Apparel> worn = pawn.apparel.WornApparel;
                    if (worn != null && worn.Contains(temporaryEyewear))
                    {
                        pawn.apparel.Remove(temporaryEyewear);
                    }
                }

                if (!temporaryEyewear.Destroyed)
                {
                    temporaryEyewear.Destroy(DestroyMode.Vanish);
                }

                temporaryEyewear = null;
                Info("eyewearRemoved=" + defName
                    + " hasEyewear=" + HasEyewearInCore(pawn));
                return true;
            }
            catch (Exception ex)
            {
                Fail("eyewearRemove", ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        private static ThingDef FindEyewearDef(Pawn p)
        {
            if (p == null || p.apparel == null)
            {
                return null;
            }

            ThingDef testDef = DefDatabase<ThingDef>.GetNamedSilentFail("ASFR_SmokeTestGlasses");
            if (IsEyewearCandidate(testDef, p))
            {
                return testDef;
            }

            List<ThingDef> defs = DefDatabase<ThingDef>.AllDefsListForReading;
            if (defs == null)
            {
                return null;
            }

            for (int i = 0; i < defs.Count; i++)
            {
                ThingDef def = defs[i];
                if (!IsEyewearCandidate(def, p))
                {
                    continue;
                }

                return def;
            }

            return null;
        }

        private static bool IsEyewearCandidate(ThingDef def, Pawn p)
        {
            if (def == null || def.apparel == null)
            {
                return false;
            }

            string defName = def.defName ?? string.Empty;
            if (defName.IndexOf("Blindfold", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }

            bool eyeCover = def.apparel.layers != null
                && ApparelLayerDefOf.EyeCover != null
                && def.apparel.layers.Contains(ApparelLayerDefOf.EyeCover);
            bool eyeGroup = def.apparel.bodyPartGroups != null
                && BodyPartGroupDefOf.Eyes != null
                && def.apparel.bodyPartGroups.Contains(BodyPartGroupDefOf.Eyes);
            if (!eyeCover && !eyeGroup)
            {
                return false;
            }

            if (!eyeCover && !ContainsEyewearKeyword(defName, def.label))
            {
                return false;
            }

            return ApparelUtility.HasPartsToWear(p, def);
        }

        private static bool HasEyewearInCore(Pawn p)
        {
            if (!hasEyewearMethodResolved)
            {
                hasEyewearMethodResolved = true;
                hasEyewearMethod = typeof(AsfrRenderNodeWorker_GlassesGlint).GetMethod(
                    "HasEyewear",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            }

            if (hasEyewearMethod != null)
            {
                try
                {
                    object result = hasEyewearMethod.Invoke(null, new object[] { p });
                    if (result is bool)
                    {
                        return (bool)result;
                    }
                }
                catch
                {
                    // Fall back to the mirrored local check below.
                }
            }

            return HasEyewearWorn(p);
        }

        private static bool HasEyewearWorn(Pawn p)
        {
            if (p == null || p.apparel == null)
            {
                return false;
            }

            List<Apparel> worn = p.apparel.WornApparel;
            if (worn == null)
            {
                return false;
            }

            for (int i = 0; i < worn.Count; i++)
            {
                Apparel apparel = worn[i];
                if (apparel == null || apparel.def == null || apparel.def.apparel == null)
                {
                    continue;
                }

                string defName = apparel.def.defName ?? string.Empty;
                if (apparel.def.apparel.layers != null
                    && ApparelLayerDefOf.EyeCover != null
                    && apparel.def.apparel.layers.Contains(ApparelLayerDefOf.EyeCover)
                    && defName.IndexOf("Blindfold", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return true;
                }

                if (apparel.def.apparel.bodyPartGroups != null
                    && BodyPartGroupDefOf.Eyes != null
                    && apparel.def.apparel.bodyPartGroups.Contains(BodyPartGroupDefOf.Eyes)
                    && ContainsEyewearKeyword(defName, apparel.def.label))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsEyewearKeyword(string defName, string label)
        {
            for (int i = 0; i < EyewearKeywords.Length; i++)
            {
                string keyword = EyewearKeywords[i];
                if ((!string.IsNullOrEmpty(defName)
                        && defName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    || (!string.IsNullOrEmpty(label)
                        && label.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return true;
                }
            }

            return false;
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

            // Do not call SetAllGraphicsDirty here. The test must observe the
            // official material/stage refresh, not repair it.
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

            float lockedRootSize = LockCameraOnPawn(driver, pawn);
            framesRemaining = RenderFrames;
            phase = Phase.WaitingFrames;
            Info("shot=" + Num(shotIndex)
                + " camera=ready frames=" + RenderFrames
                + " cameraPlus=" + cameraPlusDetected
                + " rootSize=" + F(lockedRootSize));
        }

        private static void EnsureCameraReflection()
        {
            if (cameraReflectResolved)
            {
                return;
            }

            cameraReflectResolved = true;
            const BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type cdType = typeof(CameraDriver);
            camRootPosField = cdType.GetField("rootPos", instFlags);
            camRootSizeField = cdType.GetField("rootSize", instFlags);
            camDesiredSizeField = cdType.GetField("desiredSize", instFlags);
            camVelocityField = cdType.GetField("velocity", instFlags);
            camDesiredDollyField = cdType.GetField("desiredDolly", instFlags);
            camDesiredDollyRawField = cdType.GetField("desiredDollyRaw", instFlags);
            camApplyPosMethod = cdType.GetMethod("ApplyPositionToGameObject", instFlags);

            Type camPlusMain = GenTypes.GetTypeInAnyAssembly("CameraPlus.CameraPlusMain");
            Type camPlusTools = GenTypes.GetTypeInAnyAssembly("CameraPlus.Tools");
            if (camPlusMain != null && camPlusTools != null)
            {
                camPlusSettingsField = camPlusMain.GetField(
                    "Settings",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                camPlusLerpRootSizeMethod = camPlusTools.GetMethod(
                    "LerpRootSize",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { typeof(float) },
                    null);
                if (camPlusSettingsField != null)
                {
                    object settingsObj = camPlusSettingsField.GetValue(null);
                    if (settingsObj != null)
                    {
                        camPlusZoomToMouseField = settingsObj.GetType().GetField(
                            "zoomToMouse",
                            instFlags);
                    }
                }

                cameraPlusDetected = camPlusLerpRootSizeMethod != null;
            }
        }

        private static void SuppressCameraPlusZoomToMouse()
        {
            if (!cameraPlusDetected || camPlusZoomToMouseOverridden
                || camPlusSettingsField == null || camPlusZoomToMouseField == null)
            {
                return;
            }

            try
            {
                object settingsObj = camPlusSettingsField.GetValue(null);
                if (settingsObj != null)
                {
                    camPlusOriginalZoomToMouse = (bool)camPlusZoomToMouseField.GetValue(settingsObj);
                    camPlusZoomToMouseField.SetValue(settingsObj, false);
                    camPlusZoomToMouseOverridden = true;
                }
            }
            catch
            {
            }
        }

        private static void RestoreCameraPlusSettings()
        {
            if (!camPlusZoomToMouseOverridden
                || camPlusSettingsField == null || camPlusZoomToMouseField == null)
            {
                return;
            }

            try
            {
                object settingsObj = camPlusSettingsField.GetValue(null);
                if (settingsObj != null)
                {
                    camPlusZoomToMouseField.SetValue(settingsObj, camPlusOriginalZoomToMouse);
                }
            }
            catch
            {
            }
            finally
            {
                camPlusZoomToMouseOverridden = false;
            }
        }

        private static float ResolveTargetRootSize(CameraDriver driver)
        {
            float minSize = 11f;
            float maxSize = 60f;
            if (driver != null && driver.config != null)
            {
                minSize = driver.config.sizeRange.min;
                maxSize = driver.config.sizeRange.max;
            }

            if (!cameraPlusDetected || camPlusLerpRootSizeMethod == null)
            {
                return Mathf.Clamp(CameraRootSize, minSize, maxSize);
            }

            // Binary-search rootSize inside vanilla sizeRange so CameraPlus.Tools.LerpRootSize(rootSize)
            // lands on CameraPlusTargetOrthoSize without triggering vanilla clamping or zoomToMouse drift.
            try
            {
                float lo = minSize;
                float hi = maxSize;
                for (int i = 0; i < 20; i++)
                {
                    float mid = (lo + hi) * 0.5f;
                    float ortho = (float)camPlusLerpRootSizeMethod.Invoke(null, new object[] { mid });
                    if (ortho < CameraPlusTargetOrthoSize)
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                return (lo + hi) * 0.5f;
            }
            catch
            {
                return Mathf.Clamp(16f, minSize, maxSize);
            }
        }

        private static float LockCameraOnPawn(CameraDriver driver, Pawn target)
        {
            EnsureCameraReflection();
            SuppressCameraPlusZoomToMouse();
            float targetRootSize = ResolveTargetRootSize(driver);
            if (driver == null || target == null)
            {
                return targetRootSize;
            }

            Vector3 drawPos = target.DrawPos;
            driver.SetRootPosAndSize(drawPos, targetRootSize);

            // Force rootPos/rootSize/desiredSize synchronously and clear velocity/dolly so
            // CameraDriver.Update and Camera+ never pan or zoom-to-mouse away from the pawn.
            if (camRootPosField != null)
            {
                Vector3 cur = (Vector3)camRootPosField.GetValue(driver);
                camRootPosField.SetValue(driver, new Vector3(drawPos.x, cur.y, drawPos.z));
            }

            if (camRootSizeField != null)
            {
                camRootSizeField.SetValue(driver, targetRootSize);
            }

            if (camDesiredSizeField != null)
            {
                camDesiredSizeField.SetValue(driver, targetRootSize);
            }

            if (camVelocityField != null)
            {
                camVelocityField.SetValue(driver, Vector3.zero);
            }

            if (camDesiredDollyField != null)
            {
                camDesiredDollyField.SetValue(driver, Vector2.zero);
            }

            if (camDesiredDollyRawField != null)
            {
                camDesiredDollyRawField.SetValue(driver, Vector2.zero);
            }

            if (camApplyPosMethod != null)
            {
                try
                {
                    camApplyPosMethod.Invoke(driver, null);
                }
                catch
                {
                }
            }

            return targetRootSize;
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

            float lockedRootSize = LockCameraOnPawn(Find.CameraDriver, pawn);
            Camera cam = Find.Camera;
            if (cam != null)
            {
                Vector3 sp = cam.WorldToScreenPoint(pawn.DrawPos);
                float cx = Screen.width * 0.5f;
                float cy = Screen.height * 0.5f;
                float dx = sp.x - cx;
                float dy = sp.y - cy;
                Info("shot=" + Num(shotIndex)
                    + " cameraLock cameraPlus=" + cameraPlusDetected
                    + " rootSize=" + F(lockedRootSize)
                    + " orthoSize=" + F(cam.orthographicSize)
                    + " pawnDrawPos=(" + F(pawn.DrawPos.x) + "," + F(pawn.DrawPos.z) + ")"
                    + " camPos=(" + F(cam.transform.position.x) + "," + F(cam.transform.position.z) + ")"
                    + " screenPos=(" + F(sp.x) + "," + F(sp.y) + ")"
                    + " center=(" + F(cx) + "," + F(cy) + ")"
                    + " offsetPx=(" + F(dx) + "," + F(dy) + ")");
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
            BeginNextShot();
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
                string nodes = "(none)";
                string cameraRootSize = "(none)";
                string useCached = "(none)";
                Pawn target = pawn;
                bool pedestalExpected = false;
                bool pedestalForbidden = false;
                bool glintExpected = false;
                if (target != null)
                {
                    if (index == 6 || index == 8 || index == 9)
                    {
                        // M3.1: materialized ground statues never draw the old
                        // procedural pedestal; only the display-stand building does.
                        pedestalForbidden = true;
                    }

                    if (index == Shot11Index)
                    {
                        glintExpected = HasEyewearInCore(target);
                    }
                }

                bool hasPedestalNode = false;
                bool hasGlassesGlintNode = false;
                if (target != null && target.Drawer != null)
                {
                    PawnRenderer renderer = target.Drawer.renderer;
                    if (renderer != null)
                    {
                        PawnDrawParms parms = default(PawnDrawParms);
                        bool hasParms = false;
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
                                    hasPedestalNode = true;
                                }
                                else if (string.Equals(
                                    nodeType,
                                    "AsfrRenderNode_GlassesGlint",
                                    StringComparison.Ordinal))
                                {
                                    hasGlassesGlintNode = true;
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

                bool expectedNodesOk = (!pedestalExpected || hasPedestalNode)
                    && (!pedestalForbidden || !hasPedestalNode)
                    && (!glintExpected || hasGlassesGlintNode);
                Info("renderDiag shot=" + Num(index)
                    + " nodes=" + nodes
                    + " cameraRootSize=" + cameraRootSize
                    + " useCached=" + useCached
                    + " expectedNodesOk=" + expectedNodesOk);
                if (!expectedNodesOk)
                {
                    string missing = string.Empty;
                    if (pedestalExpected && !hasPedestalNode)
                    {
                        missing = "AsfrRenderNode_Pedestal";
                    }

                    if (pedestalForbidden && hasPedestalNode)
                    {
                        if (missing.Length > 0)
                        {
                            missing += ",";
                        }

                        missing += "unexpected:AsfrRenderNode_Pedestal";
                    }

                    if (glintExpected && !hasGlassesGlintNode)
                    {
                        if (missing.Length > 0)
                        {
                            missing += ",";
                        }

                        missing += "AsfrRenderNode_GlassesGlint";
                    }

                    Fail("renderNodeMissing", "shot=" + Num(index) + " missing=" + missing);
                }
            }
            catch (Exception ex)
            {
                try
                {
                    Info("renderDiag shot=" + Num(index)
                        + " error=" + ex.GetType().Name + ": " + ex.Message);
                }
                catch
                {
                    // Diagnostics must never fail a shot.
                }
            }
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

                string name = "ASFR-Visual-"
                    + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                    + "-"
                    + Guid.NewGuid().ToString("N").Substring(0, 6);
                string full = Path.GetFullPath(Path.Combine(root, name));
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    Fail("path", "visual directory escaped SandboxSave: " + full);
                    return false;
                }

                if (Directory.Exists(full) || File.Exists(full))
                {
                    Fail("path", "visual directory already exists: " + full);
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

        private static string SelectionGap(Pawn p)
        {
            if (p == null)
            {
                return "target=null";
            }

            bool standing = PawnUtility.GetPosture(p) == PawnPosture.Standing;
            bool dressed = p.apparel != null && p.apparel.AnyClothing;
            bool unroofed = p.Map != null
                && p.Map.roofGrid != null
                && !p.Map.roofGrid.Roofed(p.Position);
            bool awake = RestUtility.Awake(p);
            bool inBed = RestUtility.InBed(p);
            if (standing && dressed && unroofed && awake && !inBed)
            {
                return null;
            }

            return "standing=" + standing
                + " dressed=" + dressed
                + " unroofed=" + unroofed
                + " awake=" + awake
                + " inBed=" + inBed;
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
            RestoreCameraPlusSettings();
            Info("shots=" + successCount + "/" + Files.Length
                + " dir=" + (screenshotDir ?? "(none)")
                + " failed=" + failed
                + (selectionGap == null ? string.Empty : " selectionGap=" + selectionGap)
                + (failureStep == null ? string.Empty : " failedStep=" + failureStep + " reason=" + failureReason));
            if (result == "FAIL")
            {
                Log.Error(Prefix + "RESULT=FAIL");
            }
            else
            {
                Info("RESULT=" + result);
            }

            SmokeRunner.EndVisual();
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
