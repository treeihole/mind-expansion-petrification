using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 R6 Probe Runner (-me-asfr-r6-zh-diag):
    ///   1) Isolated ChineseSimplified translation diagnostic attribution (reads LoadedLanguage.loadErrors
    ///      and DefInjectionPackage.loadErrors, attributes by mod/package, writes R6_ZH_Translation_Diag.txt).
    ///   2) Reusable minimal 38-1 test room (walled 11x11 concrete gallery, 4 cardinal walls, door, power).
    ///   3) Real 4-fact live statue + stand inspect screenshots scrolled to the very bottom of the
    ///      inspect pane (InspectPaneFiller.inspectStringScrollPos.y = 9999f) to show all 4 history lines.
    /// </summary>
    public static class AsfrR6ProbeRunner
    {
        private const string Prefix = "[ASFR-R6-PROBE] ";

        private enum Phase
        {
            WaitReady,
            RunDiagAndSetup,
            WaitRealAdmire,
            WaitFirstObserved,
            ShotStatueBottom,
            ShotStandBottom,
            Finish,
            Done
        }

        private static bool started;
        private static bool finished;
        private static int pass;
        private static int fail;
        private static Phase phase;
        private static int phaseTick;
        private static int shotFrames;
        private static string shotsDir;
        private static Map map;
        private static IntVec3 roomCenter;
        private static Building_AsfrDisplayStand mainStand;
        private static Thing_AsfrLivingStatue mainStatue;
        private static Pawn admireViewer;
        private static Pawn dwellObserver;
        private static FieldInfo scrollPosField;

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

        public static void Begin()
        {
            started = true; finished = false;
            pass = 0; fail = 0;
            phase = Phase.WaitReady;
            phaseTick = Now();
            shotsDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "R6ProbeShots");
            Directory.CreateDirectory(shotsDir);
            scrollPosField = typeof(InspectPaneFiller).GetField("inspectStringScrollPos", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Log.Message(Prefix + "START mode=R6-ZH-Diag-And-Scroll lang=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
        }

        public static void Update()
        {
            if (!started || finished || Find.TickManager == null) return;
            if (phase == Phase.ShotStatueBottom || phase == Phase.ShotStandBottom)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                // Keep inspect pane scrolled to bottom every frame before capture
                if (scrollPosField != null)
                {
                    scrollPosField.SetValue(null, new Vector2(0f, 9999f));
                }
                shotFrames++;
                string fileName = phase == Phase.ShotStatueBottom
                    ? "R6_ZH_Statue_Inspect_ScrolledBottom.png"
                    : "R6_ZH_Stand_Inspect_ScrolledBottom.png";
                string fullPath = Path.Combine(shotsDir, fileName);
                if (shotFrames == 12)
                {
                    ScreenCapture.CaptureScreenshot(fullPath);
                }
                else if (shotFrames >= 24)
                {
                    bool ready = File.Exists(fullPath) && new FileInfo(fullPath).Length > 2000;
                    if (ready || shotFrames >= 90)
                    {
                        Check("R6_ZH_SHOT_" + phase.ToString().ToUpperInvariant(), ready,
                            "file=" + fileName + " bytes=" + (ready ? new FileInfo(fullPath).Length : 0)
                            + " scrollField=" + (scrollPosField != null));
                        shotFrames = 0;
                        if (phase == Phase.ShotStatueBottom)
                        {
                            FocusAndSelect(mainStand);
                            phase = Phase.ShotStandBottom;
                        }
                        else
                        {
                            if (Find.Selector != null) Find.Selector.ClearSelection();
                            phase = Phase.Finish;
                            phaseTick = Now();
                        }
                    }
                }
                return;
            }

            Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
        }

        public static void Tick()
        {
            if (!started || finished) return;
            try
            {
                switch (phase)
                {
                    case Phase.WaitReady:
                        if (Now() - phaseTick < 15) return;
                        phase = Phase.RunDiagAndSetup;
                        break;
                    case Phase.RunDiagAndSetup: StepRunDiagAndSetup(); break;
                    case Phase.WaitRealAdmire: StepWaitRealAdmire(); break;
                    case Phase.WaitFirstObserved: StepWaitFirstObserved(); break;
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

        private static string ClassifyErrorSource(string err)
        {
            if (string.IsNullOrEmpty(err)) return "Unknown";
            string u = err.ToUpperInvariant();
            if (u.Contains("MEASFR") || u.Contains("MINDEXPANSION_ASFR") || u.Contains("MINDEXPANSION.ASFR") || u.Contains("ASFR"))
                return "xp.mindexpansion.asfr";
            if (u.Contains("MINDEXPANSION") || u.Contains("ME_"))
                return "xp.mindexpansion.core";
            if (u.Contains("RJW") || u.Contains("RIMJOBWORLD") || u.Contains("GENITAL") || u.Contains("ANUS") || u.Contains("BREAST") || u.Contains("WHORING") || u.Contains("SEXNEED") || u.Contains("BONDAGE") || u.Contains("NYMPHO") || u.Contains("NECRO") || u.Contains("ZOOPHIL") || u.Contains("RAPIST") || u.Contains("CUM") || u.Contains("HUMP"))
                return "rim.job.world";
            return "Ludeon.RimWorld_or_Other";
        }

        private static void AuditTranslationDiagnostics()
        {
            LoadedLanguage lang = LanguageDatabase.activeLanguage;
            bool isZh = lang != null && lang.folderName.IndexOf("Chinese", StringComparison.OrdinalIgnoreCase) >= 0;
            Check("R6_ZH_ISOLATED_LANGUAGE_ACTIVE", isZh, "lang=" + (lang != null ? lang.folderName : "null"));

            List<string> allErrors = new List<string>();
            if (lang != null)
            {
                FieldInfo fLoadErrors = typeof(LoadedLanguage).GetField("loadErrors", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (fLoadErrors != null && fLoadErrors.GetValue(lang) is List<string> langErrs)
                {
                    foreach (string e in langErrs)
                    {
                        allErrors.Add("[LoadedLanguage] " + e);
                    }
                }

                FieldInfo fDefInj = typeof(LoadedLanguage).GetField("defInjections", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (fDefInj != null && fDefInj.GetValue(lang) is IEnumerable pkgs)
                {
                    foreach (object pkg in pkgs)
                    {
                        if (pkg == null) continue;
                        Type pt = pkg.GetType();
                        FieldInfo fType = pt.GetField("defType", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        FieldInfo fPkgErrs = pt.GetField("loadErrors", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        string dtName = fType != null && fType.GetValue(pkg) is Type dt ? dt.Name : "UnknownDef";
                        if (fPkgErrs != null && fPkgErrs.GetValue(pkg) is List<string> pErrs)
                        {
                            foreach (string e in pErrs)
                            {
                                allErrors.Add("[DefInjection:" + dtName + "] " + e);
                            }
                        }
                    }
                }
            }

            Dictionary<string, int> byMod = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string e in allErrors)
            {
                string src = ClassifyErrorSource(e);
                byMod[src] = byMod.ContainsKey(src) ? byMod[src] + 1 : 1;
            }

            int coreErrs = byMod.ContainsKey("xp.mindexpansion.core") ? byMod["xp.mindexpansion.core"] : 0;
            int asfrErrs = byMod.ContainsKey("xp.mindexpansion.asfr") ? byMod["xp.mindexpansion.asfr"] : 0;
            int rjwErrs = byMod.ContainsKey("rim.job.world") ? byMod["rim.job.world"] : 0;
            int otherErrs = byMod.ContainsKey("Ludeon.RimWorld_or_Other") ? byMod["Ludeon.RimWorld_or_Other"] : 0;

            string diagFile = Path.Combine(GenFilePaths.SaveDataFolderPath, "R6_ZH_Translation_Diag.txt");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# R6 Isolated ChineseSimplified Translation Diagnostic Attribution");
            sb.AppendLine("ActiveLanguage: " + (lang != null ? lang.folderName : "null"));
            sb.AppendLine("TotalCapturedLoadErrors: " + allErrors.Count);
            sb.AppendLine("AttributionSummary:");
            sb.AppendLine("  xp.mindexpansion.core = " + coreErrs);
            sb.AppendLine("  xp.mindexpansion.asfr = " + asfrErrs);
            sb.AppendLine("  rim.job.world         = " + rjwErrs);
            sb.AppendLine("  Ludeon.RimWorld_or_Other = " + otherErrs);
            sb.AppendLine();
            sb.AppendLine("=== Itemized Entries ===");
            for (int i = 0; i < allErrors.Count; i++)
            {
                sb.AppendLine((i + 1) + ". [" + ClassifyErrorSource(allErrors[i]) + "] " + allErrors[i]);
            }
            File.WriteAllText(diagFile, sb.ToString(), new UTF8Encoding(false));

            Info("R6_ZH_TRANSLATION_DIAG_SUMMARY",
                "total=" + allErrors.Count + " core=" + coreErrs + " asfr=" + asfrErrs
                + " rjw=" + rjwErrs + " other=" + otherErrs + " file=" + diagFile);
            Check("R6_ZH_TRANSLATION_ZERO_PROJECT_ERRORS",
                coreErrs == 0 && asfrErrs == 0,
                "total=" + allErrors.Count + " core=" + coreErrs + " asfr=" + asfrErrs + " rjw=" + rjwErrs + " other=" + otherErrs);
        }

        private static void BuildMinimalTestGallery(IntVec3 center, int halfSize)
        {
            ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            for (int dz = -halfSize - 3; dz <= halfSize + 3; dz++)
            {
                for (int dx = -halfSize - 3; dx <= halfSize + 3; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map)) continue;
                    foreach (Thing t in c.GetThingList(map).ToList())
                    {
                        if (t is Pawn) continue;
                        if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                    }
                    map.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                    if (Math.Abs(dx) <= halfSize && Math.Abs(dz) <= halfSize)
                        map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                    else if (map.roofGrid != null && map.roofGrid.Roofed(c))
                        map.roofGrid.SetRoof(c, null);
                }
            }

            for (int dz = -halfSize; dz <= halfSize; dz++)
            {
                for (int dx = -halfSize; dx <= halfSize; dx++)
                {
                    if (Math.Abs(dx) != halfSize && Math.Abs(dz) != halfSize) continue;
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    bool isDoor = dx == halfSize && dz == 0;
                    Thing b = ThingMaker.MakeThing(isDoor ? ThingDefOf.Door : ThingDefOf.Wall, marbleBlocks);
                    b.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(b, c, map);
                }
            }
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
        }

        private static Pawn SpawnCleanAdult(IntVec3 cell, string nick)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                map.Tile, fixedBiologicalAge: 28f));
            p.Name = new NameTriple(nick, nick, nick);
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                p.workSettings.DisableAll();
            }
            if (p.health != null && p.health.hediffSet != null)
            {
                foreach (Hediff h in p.health.hediffSet.hediffs.ToList()) p.health.RemoveHediff(h);
            }
            GenSpawn.Spawn(p, cell, map);
            if (p.needs != null)
            {
                if (p.needs.food != null) p.needs.food.CurLevel = 1f;
                if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
                if (p.needs.joy != null) p.needs.joy.CurLevel = 0.25f;
            }
            return p;
        }

        private static void StepRunDiagAndSetup()
        {
            AuditTranslationDiagnostics();

            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            roomCenter = map.Center;
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                p.health.AddHediff(HediffDefOf.Anesthetic);
            }

            BuildMinimalTestGallery(roomCenter, 5);
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand");
            ThingDef marbleBlocks = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            Thing standThing = ThingMaker.MakeThing(standDef, marbleBlocks);
            standThing.SetFaction(Faction.OfPlayer);
            mainStand = GenSpawn.Spawn(standThing, roomCenter, map) as Building_AsfrDisplayStand;

            Pawn orig = SpawnCleanAdult(roomCenter + new IntVec3(1, 0, 0), "R6履历甲");
            if (orig.apparel != null) orig.apparel.DestroyAll(DestroyMode.Vanish);
            if (orig.equipment != null) orig.equipment.DestroyAllEquipment();
            if (orig.inventory != null) orig.inventory.DestroyAll();
            AsfrApi.Apply(orig, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            GameComponent_AsfrMigration.TryMaterializePawn(orig, out mainStatue, map, roomCenter + new IntVec3(1, 0, 0));
            if (mainStand != null && mainStatue != null)
            {
                mainStatue.Position = mainStand.Position;
                mainStand.BindDisplayedStatue(mainStatue, "R6展厅");
            }

            admireViewer = SpawnCleanAdult(roomCenter + new IntVec3(0, 0, -2), "R6端详者");
            Job j = JobDriver_AdmireSealedPawn.TryCreateJob(admireViewer, mainStand);
            if (j != null)
            {
                j.ignoreJoyTimeAssignment = true;
                admireViewer.jobs.StartJob(j, JobCondition.InterruptForced);
            }
            phase = Phase.WaitRealAdmire;
            phaseTick = Now();
        }

        private static void StepWaitRealAdmire()
        {
            if (Now() - phaseTick < 20) return;
            if (Now() - phaseTick < 600 && admireViewer.jobs != null && admireViewer.jobs.curDriver is JobDriver_AdmireSealedPawn) return;
            admireViewer.Destroy(DestroyMode.Vanish);

            dwellObserver = SpawnCleanAdult(roomCenter + new IntVec3(0, 0, -2), "R6驻足者");
            if (dwellObserver.drafter != null) dwellObserver.drafter.Drafted = true;
            phase = Phase.WaitFirstObserved;
            phaseTick = Now();
        }

        private static void StepWaitFirstObserved()
        {
            if (Now() - phaseTick < 260) return;
            string stTxt = mainStatue.GetInspectString() ?? string.Empty;
            bool has4 = stTxt.Contains("物化封存") && stTxt.Contains("曾被安放在展台上")
                && stTxt.Contains("曾有人凝神端详") && stTxt.Contains("曾有人驻足观看");
            Check("R6_ZH_SCROLL_SCENE_FOUR_REAL_FACTS_READY", has4, "len=" + stTxt.Length);
            FocusAndSelect(mainStatue);
            shotFrames = 0;
            phase = Phase.ShotStatueBottom;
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

        private static void Finish()
        {
            finished = true;
            phase = Phase.Done;
            Log.Message(Prefix + "SUMMARY mode=R6-ZH-Diag total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            Application.Quit();
        }
    }
}
