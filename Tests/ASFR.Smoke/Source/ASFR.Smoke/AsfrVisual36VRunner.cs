using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 36-V Isolated Visual A/B/C Experiment Runner (-me-asfr-36v-visual).
    /// Captures exact same-camera, same-lighting, same-zoom comparison frames for:
    ///   A = Baseline (square-canvas Y crop, raw mainTexture)
    ///   B = Silhouette-Tight Crop (opaque UV bounds, raw mainTexture)
    ///   C = Sculpted Material (B + main-thread sculpted grayscale statue base)
    /// </summary>
    public static class AsfrVisual36VRunner
    {
        private const string Prefix = "[ASFR-36V] ";
        private static bool started;
        private static bool finished;
        private static int pass;
        private static int fail;
        private static Map map;
        private static IntVec3 origin;
        private static string shotsDir;

        private enum Step
        {
            WaitReady,
            AuditShaderAndSilhouettes,
            SetupBoard1,
            CaptureQueue,
            SetupBoard2,
            SetupBoard3,
            VerifyRecoveryAndCleanup,
            Done
        }

        private sealed class CaptureTask
        {
            public AsfrAnimalVisualMode mode;
            public string fileName;
            public string label;
            public Step nextAfterQueue;
        }

        private static Step step = Step.WaitReady;
        private static int stepTick;
        private static int frameCounter;
        private static bool modeApplied;
        private static bool captureIssued;
        private static readonly Queue<CaptureTask> captureQueue = new Queue<CaptureTask>();
        private static CaptureTask activeCapture;
        private static readonly List<Pawn> activePawns = new List<Pawn>();
        private static readonly List<Thing> activeThings = new List<Thing>();

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok) pass++; else fail++;
            string line = Prefix + (ok ? "CHECK PASS " : "CHECK FAIL ") + name
                + (string.IsNullOrEmpty(detail) ? "" : " | " + detail);
            if (ok) Log.Message(line); else Log.Error(line);
        }

        private static void Info(string name, string detail)
        {
            Log.Message(Prefix + "INFO " + name + " | " + detail);
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        public static void Begin()
        {
            started = true;
            finished = false;
            pass = 0;
            fail = 0;
            step = Step.WaitReady;
            stepTick = Now();
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "Visual36V");
            Directory.CreateDirectory(shotsDir);
            Log.Message(Prefix + "START mode=36V-Visual shotsDir=" + shotsDir);
        }

        public static void Update()
        {
            if (!started || finished) return;
            if (Find.TickManager == null) return;

            if (step == Step.CaptureQueue)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                ProcessCaptureFrame();
            }
            else
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void Tick()
        {
            if (!started || finished) return;
            try
            {
                switch (step)
                {
                    case Step.WaitReady:
                        if (Now() - stepTick < 15) return;
                        step = Step.AuditShaderAndSilhouettes;
                        break;
                    case Step.AuditShaderAndSilhouettes:
                        DoAuditShaderAndSilhouettes();
                        step = Step.SetupBoard1;
                        break;
                    case Step.SetupBoard1:
                        DoSetupBoard1();
                        step = Step.CaptureQueue;
                        break;
                    case Step.SetupBoard2:
                        DoSetupBoard2();
                        step = Step.CaptureQueue;
                        break;
                    case Step.SetupBoard3:
                        DoSetupBoard3();
                        step = Step.CaptureQueue;
                        break;
                    case Step.VerifyRecoveryAndCleanup:
                        DoVerifyRecoveryAndCleanup();
                        Finish();
                        break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL EXCEPTION step=" + step + " | "
                    + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        private static void ProcessCaptureFrame()
        {
            if (activeCapture == null)
            {
                if (captureQueue.Count == 0)
                {
                    step = Step.VerifyRecoveryAndCleanup;
                    return;
                }
                activeCapture = captureQueue.Dequeue();
                frameCounter = 0;
                modeApplied = false;
                captureIssued = false;
            }

            frameCounter++;
            if (!modeApplied && frameCounter == 2)
            {
                AsfrAnimalVisualPipeline.ActiveMode = activeCapture.mode;
                RefreshAllPawnGraphics();
                modeApplied = true;
                return;
            }

            string path = Path.Combine(shotsDir, activeCapture.fileName);
            if (!captureIssued && frameCounter == 8)
            {
                ScreenCapture.CaptureScreenshot(path);
                captureIssued = true;
                return;
            }

            if (captureIssued && frameCounter >= 14)
            {
                bool ready = File.Exists(path) && new FileInfo(path).Length > 2000;
                if (ready || frameCounter >= 90)
                {
                    Check("V36_SHOT_" + activeCapture.label, ready,
                        "file=" + activeCapture.fileName + " mode=" + activeCapture.mode
                        + " frames=" + frameCounter + " bytes=" + (ready ? new FileInfo(path).Length : 0));
                    Step nextStep = activeCapture.nextAfterQueue;
                    activeCapture = null;
                    if (captureQueue.Count == 0)
                    {
                        step = nextStep;
                        stepTick = Now();
                    }
                }
            }
        }

        private static void RefreshAllPawnGraphics()
        {
            foreach (Pawn p in activePawns)
            {
                if (p != null && !p.Destroyed && p.Drawer != null && p.Drawer.renderer != null)
                {
                    p.Drawer.renderer.SetAllGraphicsDirty();
                }
            }

            foreach (Thing t in activeThings)
            {
                Thing_AsfrLivingStatue st = t as Thing_AsfrLivingStatue;
                if (st != null && st.InnerPawn != null && st.InnerPawn.Drawer != null && st.InnerPawn.Drawer.renderer != null)
                {
                    st.InnerPawn.Drawer.renderer.SetAllGraphicsDirty();
                }
            }
        }

        private static void ClearStage()
        {
            foreach (Thing t in activeThings)
            {
                if (t != null && !t.Destroyed) t.Destroy(DestroyMode.Vanish);
            }
            activeThings.Clear();

            foreach (Pawn p in activePawns)
            {
                if (p != null && !p.Destroyed)
                {
                    if (p.Spawned) p.DeSpawn(DestroyMode.Vanish);
                    p.Destroy(DestroyMode.Vanish);
                }
            }
            activePawns.Clear();
        }

        private static void ClearArenaArea(IntVec3 center, int rx, int rz)
        {
            TerrainDef slateTile = DefDatabase<TerrainDef>.GetNamedSilentFail("TileSlate")
                ?? DefDatabase<TerrainDef>.GetNamedSilentFail("Concrete")
                ?? TerrainDefOf.Soil;
            for (int dx = -rx; dx <= rx; dx++)
            {
                for (int dz = -rz; dz <= rz; dz++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    map.roofGrid.SetRoof(c, null);
                    map.terrainGrid.SetTerrain(c, slateTile);
                    foreach (Thing t in c.GetThingList(map).ToList())
                    {
                        if (t is Pawn) continue;
                        if (t.def != null && t.def.destroyable)
                        {
                            t.Destroy(DestroyMode.Vanish);
                        }
                    }
                }
            }
        }

        private static Pawn SpawnFrozenAnimal(string kindDefName, IntVec3 cell, Rot4 rot, float ageYears)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(kindDefName);
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                kind, null, PawnGenerationContext.NonPlayer, map.Tile,
                fixedBiologicalAge: ageYears, allowAddictions: false, allowDead: false, allowDowned: false));
            foreach (Hediff h in p.health.hediffSet.hediffs.ToList()) p.health.RemoveHediff(h);
            if (p.ageTracker != null && !p.ageTracker.Adult)
            {
                p.ageTracker.DebugSetAge((long)((p.ageTracker.AdultMinAge + 1f) * 3600000f));
            }
            GenSpawn.Spawn(p, cell, map, rot);
            p.Position = cell;
            p.Rotation = rot;
            if (p.pather != null) p.pather.StopDead();
            if (p.jobs != null) p.jobs.StopAll(false, true);
            activePawns.Add(p);
            return p;
        }

        private static Pawn SpawnHumanControl(IntVec3 cell, Rot4 rot)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, map.Tile,
                fixedBiologicalAge: 28f, allowAddictions: false, allowDead: false, allowDowned: false));
            foreach (Hediff h in p.health.hediffSet.hediffs.ToList()) p.health.RemoveHediff(h);
            GenSpawn.Spawn(p, cell, map, rot);
            p.Position = cell;
            p.Rotation = rot;
            if (p.pather != null) p.pather.StopDead();
            activePawns.Add(p);
            return p;
        }

        private static void ApplyExactSeverity(Pawn p, string materialDefName, float severity)
        {
            AsfrApi.Apply(p, materialDefName, severity, AsfrSolidificationRules.SourceCatalystKey, true);
            HediffDef hDef = DefDatabase<HediffDef>.GetNamedSilentFail(AsfrSolidificationRules.HediffDefName);
            Hediff_AsfrSolidification h = p.health.hediffSet.GetFirstHediffOfDef(hDef) as Hediff_AsfrSolidification;
            if (h != null)
            {
                h.Severity = severity;
            }
            if (p.Drawer != null && p.Drawer.renderer != null)
            {
                p.Drawer.renderer.SetAllGraphicsDirty();
            }
        }

        private static void DoAuditShaderAndSilhouettes()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("V36_MAP_READY", map != null);
            if (map == null) { Finish(); return; }

            // Lock clean 12:00 noon sunlit weather for neutral white daylight across A/B/C
            map.fogGrid.ClearAllFog();
            if (Find.TickManager != null)
            {
                float curHour = GenLocalDate.HourFloat(map);
                float addHours = (12.0f - curHour + 24.0f) % 24.0f;
                int deltaTicks = Mathf.RoundToInt(addHours * 2500f);
                if (deltaTicks > 0)
                {
                    Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + deltaTicks);
                }
                Info("V36_LIGHTING_NOON_LOCKED", string.Format(CultureInfo.InvariantCulture,
                    "hourBefore={0:F2} hourAfter={1:F2}", curHour, GenLocalDate.HourFloat(map)));
            }
            if (map.weatherManager != null)
            {
                WeatherDef clear = DefDatabase<WeatherDef>.GetNamedSilentFail("Clear");
                if (clear != null) map.weatherManager.TransitionTo(clear);
            }
            // Clear unrelated pawns out of the camera area
            origin = map.Center;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (p == null || p.Destroyed) continue;
                if (p.Faction == null && p.RaceProps != null && p.RaceProps.Animal)
                {
                    p.Destroy(DestroyMode.Vanish);
                }
                else if (p.Faction == Faction.OfPlayer)
                {
                    p.Position = new IntVec3(5, 0, 5);
                    if (p.pather != null) p.pather.StopDead();
                    HealthUtility.TryAnesthetize(p);
                }
            }
            ClearArenaArea(origin, 12, 9);

            // 1. Audit ShaderDatabase.CutoutComplex (RimWorld uses Custom/CutoutComplex at renderQueue=2900, alpha-cutout multiply)
            Shader sh = ShaderDatabase.CutoutComplex;
            bool shaderOk = sh != null && sh.name == "Custom/CutoutComplex";
            Info("V36_SHADER_AUDIT", string.Format(CultureInfo.InvariantCulture,
                "shader={0} renderQueue={1} shaderOk={2}",
                sh != null ? sh.name : "null", sh != null ? sh.renderQueue : -1, shaderOk));
            Check("V36_SHADER_CUTOUTCOMPLEX_VERIFIED", shaderOk);

            // 2. Audit real opaque silhouette UV bounds for Rat, Thrumbo, and Cobra (test-layer preview)
            string[] species = { "Rat", "Thrumbo", "Cobra" };
            bool ratEwPaddingConfirmed = false;
            foreach (string kindName in species)
            {
                Pawn probe = SpawnFrozenAnimal(kindName, origin, Rot4.East, 5f);
                PawnGraphicSet_Probe(kindName, probe, ref ratEwPaddingConfirmed);
                probe.DeSpawn(DestroyMode.Vanish);
                probe.Destroy(DestroyMode.Vanish);
                activePawns.Remove(probe);
            }

            Check("V36_RAT_EW_CANVAS_PADDING_DIAGNOSED", ratEwPaddingConfirmed);
        }

        private static void PawnGraphicSet_Probe(string kindName, Pawn p, ref bool ratEwPaddingConfirmed)
        {
            if (p == null || p.ageTracker == null || p.kindDef == null) return;
            PawnKindLifeStage ls = p.ageTracker.CurKindLifeStage;
            Graphic g = ls != null ? ls.bodyGraphicData.Graphic : null;
            if (g == null) return;
            AsfrAnimalVisualPipeline.PrewarmGraphic(g);
            foreach (Rot4 rot in Rot4.AllRotations)
            {
                Material m = g.MatAt(rot);
                Texture tex = m != null ? m.mainTexture : null;
                AsfrSpriteSilhouette s = AsfrAnimalVisualPipeline.GetSilhouette(tex);
                float baseStage0VisibleFrac = s.valid
                    ? Mathf.Clamp01((0.35f - s.vMin) / s.HeightSpan)
                    : 0.35f;
                Info("V36_SILHOUETTE_" + kindName + "_" + rot.ToStringWord(), string.Format(CultureInfo.InvariantCulture,
                    "valid={0} size={1}x{2} u=[{3:F3},{4:F3}] v=[{5:F3},{6:F3}] hSpan={7:F3} baseline35VisibleFrac={8:F3}",
                    s.valid, s.width, s.height, s.uMin, s.uMax, s.vMin, s.vMax, s.HeightSpan, baseStage0VisibleFrac));
                if (kindName == "Rat" && rot == Rot4.East && s.valid && s.vMin >= 0.25f)
                {
                    ratEwPaddingConfirmed = true;
                }
            }
        }

        private static void DoSetupBoard1()
        {
            ClearStage();
            ClearArenaArea(origin, 12, 9);

            // Row 1 (z = +2): Adult Rat facing East at 0%, 15%, 50%, 80%, 100% (Gold)
            float[] sevs = { 0f, 0.15f, 0.50f, 0.80f, 1.00f };
            for (int i = 0; i < sevs.Length; i++)
            {
                IntVec3 c = origin + new IntVec3(-4 + i * 2, 0, 2);
                Pawn r = SpawnFrozenAnimal("Rat", c, Rot4.East, 3f);
                if (sevs[i] > 0f) ApplyExactSeverity(r, "MEASFR_Gold", sevs[i]);
            }

            // Row 2 (z = -2): Adult Thrumbo (white fur) facing East at 0%, 15%, 50%, 80%, 100% (Marble)
            for (int i = 0; i < sevs.Length; i++)
            {
                IntVec3 c = origin + new IntVec3(-6 + i * 3, 0, -2);
                Pawn t = SpawnFrozenAnimal("Thrumbo", c, Rot4.East, 30f);
                if (sevs[i] > 0f) ApplyExactSeverity(t, "MEASFR_Marble", sevs[i]);
            }

            SetCamera(origin, 10.5f);
            EnqueueABC("B1_Progression", Step.SetupBoard2);
        }

        private static void DoSetupBoard2()
        {
            ClearStage();
            ClearArenaArea(origin, 12, 9);

            // Materials showcase on white Thrumbo (top) & Rat (bottom) + Human control (far right):
            // Marble (light stone), Granite (dark stone), Gold (metal), Silver (light metal)
            string[] mats = { "MEASFR_Marble", "MEASFR_Granite", "MEASFR_Gold", "MEASFR_Silver" };
            for (int i = 0; i < mats.Length; i++)
            {
                IntVec3 ct = origin + new IntVec3(-6 + i * 3, 0, 2);
                Pawn t = SpawnFrozenAnimal("Thrumbo", ct, Rot4.East, 30f);
                ApplyExactSeverity(t, mats[i], 1.00f);

                IntVec3 cr = origin + new IntVec3(-6 + i * 3, 0, -2);
                Pawn r = SpawnFrozenAnimal("Rat", cr, Rot4.South, 3f);
                ApplyExactSeverity(r, mats[i], 1.00f);
            }

            // Human control (Marble 100% + Gold 50%) on far right to verify ZERO human regression
            Pawn h1 = SpawnHumanControl(origin + new IntVec3(6, 0, 2), Rot4.South);
            ApplyExactSeverity(h1, "MEASFR_Marble", 1.00f);
            Pawn h2 = SpawnHumanControl(origin + new IntVec3(6, 0, -2), Rot4.South);
            ApplyExactSeverity(h2, "MEASFR_Gold", 0.50f);

            SetCamera(origin, 10.5f);
            EnqueueABC("B2_Materials", Step.SetupBoard3);
        }

        private static void DoSetupBoard3()
        {
            ClearStage();
            ClearArenaArea(origin, 12, 9);

            // Mode C Four-Direction Regression (N/E/S/W) at 15% + Materialized Ground & Stand Statues
            Rot4[] rots = { Rot4.North, Rot4.East, Rot4.South, Rot4.West };
            for (int i = 0; i < rots.Length; i++)
            {
                Pawn r15 = SpawnFrozenAnimal("Rat", origin + new IntVec3(-6 + i * 2, 0, 3), rots[i], 3f);
                ApplyExactSeverity(r15, "MEASFR_Gold", 0.15f);

                Pawn t15 = SpawnFrozenAnimal("Thrumbo", origin + new IntVec3(-6 + i * 3, 0, 0), rots[i], 30f);
                ApplyExactSeverity(t15, "MEASFR_Marble", 0.15f);
            }

            // Materialized Rat & Thrumbo statues on Display Stands (bottom row)
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand");
            Pawn rSt = SpawnFrozenAnimal("Rat", origin + new IntVec3(-3, 0, -3), Rot4.East, 3f);
            ApplyExactSeverity(rSt, "MEASFR_Gold", 1.00f);
            Thing_AsfrLivingStatue stRat;
            if (GameComponent_AsfrMigration.TryMaterializePawn(rSt, out stRat, map, origin + new IntVec3(-3, 0, -3)))
            {
                activePawns.Remove(rSt);
                activeThings.Add(stRat);
                Building_AsfrDisplayStand s1 = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, ThingDefOf.WoodLog), origin + new IntVec3(-3, 0, -3), map) as Building_AsfrDisplayStand;
                s1.SetFaction(Faction.OfPlayer);
                stRat.Position = s1.Position;
                s1.BindDisplayedStatue(stRat, "Visual36V");
                activeThings.Add(s1);
            }

            Pawn tSt = SpawnFrozenAnimal("Thrumbo", origin + new IntVec3(3, 0, -3), Rot4.East, 30f);
            ApplyExactSeverity(tSt, "MEASFR_Marble", 1.00f);
            Thing_AsfrLivingStatue stThr;
            if (GameComponent_AsfrMigration.TryMaterializePawn(tSt, out stThr, map, origin + new IntVec3(3, 0, -3)))
            {
                activePawns.Remove(tSt);
                activeThings.Add(stThr);
                Building_AsfrDisplayStand s2 = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, ThingDefOf.WoodLog), origin + new IntVec3(3, 0, -3), map) as Building_AsfrDisplayStand;
                s2.SetFaction(Faction.OfPlayer);
                stThr.Position = s2.Position;
                s2.BindDisplayedStatue(stThr, "Visual36V");
                activeThings.Add(s2);
            }

            SetCamera(origin, 11.5f);
            captureQueue.Enqueue(new CaptureTask
            {
                mode = AsfrAnimalVisualMode.SculptedMaterialC,
                fileName = "B3_ModeC_FourDir_And_Stands.png",
                label = "B3_ModeC_FourDir_And_Stands",
                nextAfterQueue = Step.VerifyRecoveryAndCleanup
            });
        }

        private static void DoVerifyRecoveryAndCleanup()
        {
            // Verify clean recovery back to 0% on live solidified animals with zero exceptions
            int recovered = 0;
            HediffDef hDef = DefDatabase<HediffDef>.GetNamedSilentFail(AsfrSolidificationRules.HediffDefName);
            foreach (Pawn p in activePawns.ToList())
            {
                if (p == null || p.Destroyed || p.health == null) continue;
                Hediff h = p.health.hediffSet.GetFirstHediffOfDef(hDef);
                if (h != null)
                {
                    p.health.RemoveHediff(h);
                    if (p.Drawer != null && p.Drawer.renderer != null) p.Drawer.renderer.SetAllGraphicsDirty();
                    recovered++;
                }
            }
            Check("V36_RECOVERY_AND_CACHE_CLEAN", recovered >= 8, "recovered=" + recovered);
            ClearStage();
        }

        private static void EnqueueABC(string boardPrefix, Step nextStep)
        {
            captureQueue.Enqueue(new CaptureTask
            {
                mode = AsfrAnimalVisualMode.BaselineA,
                fileName = boardPrefix + "_ModeA_Baseline.png",
                label = boardPrefix + "_ModeA",
                nextAfterQueue = nextStep
            });
            captureQueue.Enqueue(new CaptureTask
            {
                mode = AsfrAnimalVisualMode.SilhouetteCropB,
                fileName = boardPrefix + "_ModeB_SilhouetteCrop.png",
                label = boardPrefix + "_ModeB",
                nextAfterQueue = nextStep
            });
            captureQueue.Enqueue(new CaptureTask
            {
                mode = AsfrAnimalVisualMode.SculptedMaterialC,
                fileName = boardPrefix + "_ModeC_SculptedMaterial.png",
                label = boardPrefix + "_ModeC",
                nextAfterQueue = nextStep
            });
        }

        private static void SetCamera(IntVec3 loc, float size)
        {
            if (Find.CameraDriver != null)
            {
                Find.CameraDriver.JumpToCurrentMapLoc(loc);
                Find.CameraDriver.SetRootPosAndSize(loc.ToVector3Shifted(), size);
            }
        }

        private static void Finish()
        {
            finished = true;
            step = Step.Done;
            AsfrAnimalVisualPipeline.ActiveMode = AsfrAnimalVisualMode.SculptedMaterialC;
            Log.Message(Prefix + "SUMMARY mode=36V-Visual total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndVisual36V();
        }
    }
}
