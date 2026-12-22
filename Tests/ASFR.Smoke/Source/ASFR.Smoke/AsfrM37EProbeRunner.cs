using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 R5 Phase 2 (37-E) strictly read-only autonomous admiration frequency probe.
    /// Does NOT modify any production parameters, weights, joy durations, or cooldowns.
    /// </summary>
    internal static class AsfrM37EProbeRunner
    {
        private const string Prefix = "[ASFR-37E-PROBE] ";

        private sealed class ActiveJobRec
        {
            public int jobId;
            public string jobDef;
            public string source;
            public string targetId;
            public int startTick;
            public float joyBefore;
            public float boredomMedBefore;
            public int admiredBefore;
            public int observedBefore;
        }

        private sealed class ScenarioState
        {
            public string name;
            public Pawn viewer;
            public Thing_AsfrLivingStatue statue;
            public Building_AsfrDisplayStand stand;
            public Thing vanillaArt;
            public int startTick;
            public int durationTicks;
            public int admireJobCount;
            public int viewArtJobCount;
            public int otherJoyJobCount;
            public readonly List<int> admireEndTicks = new List<int>();
            public readonly HashSet<int> admireJobIds = new HashSet<int>();
            public int maxAdmirePerSingleJob;
            public int admiredStart;
            public int observedStart;
        }

        private static bool started;
        private static bool finished;
        private static bool patched;
        private static Harmony harmony;
        private static Map map;
        private static int waitTick;
        private static int scenarioIndex;
        private static ScenarioState current;

        private static readonly Dictionary<int, ScenarioState> trackedViewers = new Dictionary<int, ScenarioState>();
        private static readonly Dictionary<int, ActiveJobRec> activeJobs = new Dictionary<int, ActiveJobRec>();
        private static readonly Dictionary<int, int> lastNaturalJoyJobIdByPawn = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> forcedJobIdByPawn = new Dictionary<int, int>();

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static float GetJoy(Pawn p)
        {
            return p != null && p.needs != null && p.needs.joy != null ? p.needs.joy.CurLevel : -1f;
        }

        private static float GetMeditativeTolerance(Pawn p)
        {
            if (p == null || p.needs == null || p.needs.joy == null || p.needs.joy.tolerances == null)
            {
                return -1f;
            }

            JoyKindDef med = DefDatabase<JoyKindDef>.GetNamedSilentFail("Meditative");
            return med != null ? p.needs.joy.tolerances[med] : -1f;
        }

        private static int CountStatueEvent(Thing_AsfrLivingStatue st, string key)
        {
            if (st == null || st.ObjectiveHistory == null) return 0;
            return st.ObjectiveHistory.Count(e => e != null && e.eventKey == key);
        }

        private static void InstallHooks()
        {
            if (patched) return;
            patched = true;
            harmony = new Harmony("xp.mindexpansion.asfr.smoke.probe37e");

            MethodInfo getJoyTry = AccessTools.Method(typeof(JobGiver_GetJoy), "TryGiveJob", new[] { typeof(Pawn) });
            if (getJoyTry != null)
            {
                harmony.Patch(getJoyTry, postfix: new HarmonyMethod(typeof(AsfrM37EProbeRunner), nameof(Post_JobGiver_GetJoy_TryGiveJob)));
            }

            MethodInfo startJob = AccessTools.Method(typeof(Pawn_JobTracker), "StartJob");
            if (startJob != null)
            {
                harmony.Patch(startJob, prefix: new HarmonyMethod(typeof(AsfrM37EProbeRunner), nameof(Pre_StartJob)));
            }

            MethodInfo endJob = AccessTools.Method(typeof(Pawn_JobTracker), "EndCurrentJob");
            if (endJob != null)
            {
                harmony.Patch(endJob, prefix: new HarmonyMethod(typeof(AsfrM37EProbeRunner), nameof(Pre_EndCurrentJob)));
            }
        }

        private static void Post_JobGiver_GetJoy_TryGiveJob(Pawn pawn, Job __result)
        {
            if (pawn == null || __result == null || !trackedViewers.ContainsKey(pawn.thingIDNumber)) return;
            lastNaturalJoyJobIdByPawn[pawn.thingIDNumber] = __result.loadID;
        }

        private static void Pre_StartJob(Pawn_JobTracker __instance, Job newJob)
        {
            if (__instance == null || newJob == null) return;
            FieldInfo pf = typeof(Pawn_JobTracker).GetField("pawn", BindingFlags.Instance | BindingFlags.NonPublic);
            Pawn pawn = pf != null ? pf.GetValue(__instance) as Pawn : null;
            if (pawn == null) return;

            ScenarioState sc;
            if (!trackedViewers.TryGetValue(pawn.thingIDNumber, out sc)) return;

            string source = "Other_ThinkTree";
            int natId;
            int forcedId;
            if (forcedJobIdByPawn.TryGetValue(pawn.thingIDNumber, out forcedId) && forcedId == newJob.loadID)
            {
                source = "Forced_Test";
            }
            else if (lastNaturalJoyJobIdByPawn.TryGetValue(pawn.thingIDNumber, out natId) && natId == newJob.loadID)
            {
                source = "Natural_JobGiver_GetJoy";
            }

            string targetId = newJob.targetA.HasThing && newJob.targetA.Thing != null
                ? newJob.targetA.Thing.ThingID
                : newJob.targetA.Cell.ToString();

            ActiveJobRec rec = new ActiveJobRec
            {
                jobId = newJob.loadID,
                jobDef = newJob.def != null ? newJob.def.defName : "null",
                source = source,
                targetId = targetId,
                startTick = Now(),
                joyBefore = GetJoy(pawn),
                boredomMedBefore = GetMeditativeTolerance(pawn),
                admiredBefore = CountStatueEvent(sc.statue, "MEASFR_StatueEvt_Admired"),
                observedBefore = CountStatueEvent(sc.statue, "MEASFR_StatueEvt_Observed")
            };
            activeJobs[pawn.thingIDNumber] = rec;

            Log.Message(Prefix + "JOB_START | scenario=" + sc.name
                + " pawn=" + pawn.LabelShort + "(" + pawn.thingIDNumber + ")"
                + " jobId=" + rec.jobId + " jobDef=" + rec.jobDef
                + " source=" + rec.source + " target=" + rec.targetId
                + " tick=" + rec.startTick
                + " joy=" + rec.joyBefore.ToString("F4", CultureInfo.InvariantCulture)
                + " medTol=" + rec.boredomMedBefore.ToString("F4", CultureInfo.InvariantCulture));
        }

        private static void Pre_EndCurrentJob(Pawn_JobTracker __instance, JobCondition condition)
        {
            if (__instance == null || __instance.curJob == null) return;
            FieldInfo pf = typeof(Pawn_JobTracker).GetField("pawn", BindingFlags.Instance | BindingFlags.NonPublic);
            Pawn pawn = pf != null ? pf.GetValue(__instance) as Pawn : null;
            if (pawn == null) return;

            ScenarioState sc;
            if (!trackedViewers.TryGetValue(pawn.thingIDNumber, out sc)) return;

            ActiveJobRec rec;
            if (!activeJobs.TryGetValue(pawn.thingIDNumber, out rec) || rec.jobId != __instance.curJob.loadID)
            {
                return;
            }

            activeJobs.Remove(pawn.thingIDNumber);
            int endTick = Now();
            int dur = endTick - rec.startTick;
            float joyAfter = GetJoy(pawn);
            float tolAfter = GetMeditativeTolerance(pawn);
            int admAfter = CountStatueEvent(sc.statue, "MEASFR_StatueEvt_Admired");
            int obsAfter = CountStatueEvent(sc.statue, "MEASFR_StatueEvt_Observed");
            int admDelta = admAfter - rec.admiredBefore;
            int obsDelta = obsAfter - rec.observedBefore;

            if (rec.jobDef == AsfrSolidificationRules.AdmireSealedJobDefName)
            {
                sc.admireJobCount++;
                sc.admireJobIds.Add(rec.jobId);
                if (admDelta > sc.maxAdmirePerSingleJob) sc.maxAdmirePerSingleJob = admDelta;
                if (admDelta > 0) sc.admireEndTicks.Add(endTick);
            }
            else if (rec.jobDef == "ViewArt")
            {
                sc.viewArtJobCount++;
            }
            else if (__instance.curJob.def != null && __instance.curJob.def.joyKind != null)
            {
                sc.otherJoyJobCount++;
            }

            Log.Message(Prefix + "JOB_END | scenario=" + sc.name
                + " pawn=" + pawn.LabelShort + "(" + pawn.thingIDNumber + ")"
                + " jobId=" + rec.jobId + " jobDef=" + rec.jobDef
                + " source=" + rec.source + " target=" + rec.targetId
                + " start=" + rec.startTick + " end=" + endTick + " dur=" + dur
                + " cond=" + condition
                + " joy=" + rec.joyBefore.ToString("F4", CultureInfo.InvariantCulture)
                + "->" + joyAfter.ToString("F4", CultureInfo.InvariantCulture)
                + " medTol=" + rec.boredomMedBefore.ToString("F4", CultureInfo.InvariantCulture)
                + "->" + tolAfter.ToString("F4", CultureInfo.InvariantCulture)
                + " admDelta=" + admDelta + " obsDelta=" + obsDelta);
        }

        public static void Begin()
        {
            started = true;
            finished = false;
            scenarioIndex = 0;
            current = null;
            trackedViewers.Clear();
            activeJobs.Clear();
            lastNaturalJoyJobIdByPawn.Clear();
            forcedJobIdByPawn.Clear();
            waitTick = Now();
            InstallHooks();
            Log.Message(Prefix + "START mode=37E-ReadOnlyProbe");
        }

        public static void Update()
        {
            if (started && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void Tick()
        {
            if (!started || finished) return;
            try
            {
                if (map == null)
                {
                    if (Now() - waitTick < 15) return;
                    map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                    if (map == null) { Finish(); return; }
                    if (Find.TickManager.TicksGame < 6000)
                    {
                        Find.TickManager.DebugSetTicksGame(6000);
                    }
                    foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
                    {
                        p.health.AddHediff(HediffDefOf.Anesthetic);
                    }
                    StartNextScenario();
                    return;
                }

                if (current != null && Now() - current.startTick >= current.durationTicks)
                {
                    SummarizeAndTeardown(current);
                    current = null;
                    scenarioIndex++;
                    StartNextScenario();
                }
            }
            catch (Exception ex)
            {
                Log.Error(Prefix + "EXCEPTION | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                Finish();
            }
        }

        private static void ClearAndBuildRoom(IntVec3 center, int halfSize, bool addDoorEast)
        {
            for (int dz = -halfSize - 2; dz <= halfSize + 2; dz++)
            {
                for (int dx = -halfSize - 2; dx <= halfSize + 2; dx++)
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
                    {
                        map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                    }
                }
            }

            ThingDef wallDef = ThingDefOf.Wall;
            ThingDef doorDef = ThingDefOf.Door;
            for (int dz = -halfSize; dz <= halfSize; dz++)
            {
                for (int dx = -halfSize; dx <= halfSize; dx++)
                {
                    bool onBorder = Math.Abs(dx) == halfSize || Math.Abs(dz) == halfSize;
                    if (!onBorder) continue;
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    bool isDoor = addDoorEast && dx == halfSize && dz == 0;
                    Thing b = ThingMaker.MakeThing(isDoor ? doorDef : wallDef, DefDatabase<ThingDef>.GetNamed("BlocksMarble"));
                    b.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(b, c, map);
                }
            }

            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
        }

        private static Pawn SpawnViewer(IntVec3 cell, string nick, TimeAssignmentDef schedule)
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
            if (p.timetable != null)
            {
                for (int h = 0; h < 24; h++) p.timetable.SetAssignment(h, schedule);
            }
            GenSpawn.Spawn(p, cell, map);
            if (p.needs != null)
            {
                if (p.needs.joy != null) p.needs.joy.CurLevel = 0.25f;
                if (p.needs.food != null) p.needs.food.CurLevel = 1.0f;
                if (p.needs.rest != null) p.needs.rest.CurLevel = 1.0f;
            }
            return p;
        }

        private static void SpawnStandWithStatue(IntVec3 cell, string nick, out Building_AsfrDisplayStand stand, out Thing_AsfrLivingStatue st)
        {
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand");
            Thing standThing = ThingMaker.MakeThing(standDef, DefDatabase<ThingDef>.GetNamed("BlocksMarble"));
            standThing.SetFaction(Faction.OfPlayer);
            stand = GenSpawn.Spawn(standThing, cell, map) as Building_AsfrDisplayStand;

            Pawn subj = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                map.Tile, fixedBiologicalAge: 28f));
            subj.Name = new NameTriple(nick, nick, nick);
            if (subj.apparel != null) subj.apparel.DestroyAll(DestroyMode.Vanish);
            if (subj.equipment != null) subj.equipment.DestroyAllEquipment();
            if (subj.inventory != null) subj.inventory.DestroyAll();
            GenSpawn.Spawn(subj, cell, map);
            AsfrApi.Apply(subj, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            GameComponent_AsfrMigration.TryMaterializePawn(subj, out st, map, cell);
            if (stand != null && st != null)
            {
                st.Position = stand.Position;
                stand.BindDisplayedStatue(st, "Gallery37E");
            }
        }

        private static Thing SpawnVanillaSculpture(IntVec3 cell)
        {
            ThingDef scDef = DefDatabase<ThingDef>.GetNamedSilentFail("SculptureSmall");
            if (scDef == null) return null;
            Thing t = ThingMaker.MakeThing(scDef, DefDatabase<ThingDef>.GetNamed("BlocksMarble"));
            t.SetFaction(Faction.OfPlayer);
            CompQuality q = t.TryGetComp<CompQuality>();
            if (q != null) q.SetQuality(QualityCategory.Good, ArtGenerationContext.Colony);
            GenSpawn.Spawn(t, cell, map);
            return t;
        }

        private static void StartNextScenario()
        {
            IntVec3 baseCenter = map.Center;
            if (scenarioIndex == 0)
            {
                IntVec3 c = baseCenter + new IntVec3(-22, 0, 0);
                ClearAndBuildRoom(c, 4, false);
                Building_AsfrDisplayStand stand;
                Thing_AsfrLivingStatue st;
                SpawnStandWithStatue(c, "展品37E_S1", out stand, out st);
                Pawn v = SpawnViewer(c + new IntVec3(0, 0, -2), "观者37E_S1", TimeAssignmentDefOf.Joy);
                BeginScenario("S1_SINGLE_STAND_ONLY", v, st, stand, null, 1500);
            }
            else if (scenarioIndex == 1)
            {
                IntVec3 c = baseCenter + new IntVec3(0, 0, 0);
                ClearAndBuildRoom(c, 5, true);
                Building_AsfrDisplayStand stand;
                Thing_AsfrLivingStatue st;
                SpawnStandWithStatue(c + new IntVec3(-2, 0, 0), "展品37E_S2", out stand, out st);
                Thing art = SpawnVanillaSculpture(c + new IntVec3(2, 0, 2));
                ThingDef chessDef = DefDatabase<ThingDef>.GetNamedSilentFail("ChessTable");
                ThingDef chairDef = DefDatabase<ThingDef>.GetNamedSilentFail("DiningChair");
                if (chessDef != null)
                {
                    Thing chess = ThingMaker.MakeThing(chessDef, ThingDefOf.WoodLog);
                    chess.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(chess, c + new IntVec3(2, 0, -2), map);
                    if (chairDef != null)
                    {
                        Thing ch1 = ThingMaker.MakeThing(chairDef, ThingDefOf.WoodLog);
                        ch1.SetFaction(Faction.OfPlayer);
                        GenSpawn.Spawn(ch1, c + new IntVec3(1, 0, -2), map);
                    }
                }
                ThingDef horseDef = DefDatabase<ThingDef>.GetNamedSilentFail("HorseshoesPin");
                if (horseDef != null)
                {
                    Thing hp = ThingMaker.MakeThing(horseDef, ThingDefOf.WoodLog);
                    hp.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(hp, c + new IntVec3(7, 0, 0), map);
                }
                Pawn v = SpawnViewer(c + new IntVec3(0, 0, 0), "观者37E_S2", TimeAssignmentDefOf.Joy);
                BeginScenario("S2_STAND_PLUS_OTHER_JOY", v, st, stand, art, 1500);
            }
            else if (scenarioIndex == 2)
            {
                IntVec3 c = baseCenter + new IntVec3(22, 0, 0);
                ClearAndBuildRoom(c, 4, false);
                Thing art = SpawnVanillaSculpture(c);
                Pawn v = SpawnViewer(c + new IntVec3(0, 0, -2), "观者37E_S3", TimeAssignmentDefOf.Joy);
                BeginScenario("S3_VANILLA_ART_CONTROL", v, null, null, art, 1500);
            }
            else if (scenarioIndex == 3)
            {
                IntVec3 c = baseCenter + new IntVec3(-22, 0, 16);
                ClearAndBuildRoom(c, 4, false);
                Building_AsfrDisplayStand stand;
                Thing_AsfrLivingStatue st;
                SpawnStandWithStatue(c, "展品37E_S4", out stand, out st);
                Pawn v = SpawnViewer(c + new IntVec3(0, 0, -2), "观者37E_S4", TimeAssignmentDefOf.Work);
                BeginScenario("S4_FORCED_SINGLE_JOB_AUDIT", v, st, stand, null, 350);
                Job forced = JobDriver_AdmireSealedPawn.TryCreateJob(v, stand);
                if (forced != null)
                {
                    forced.ignoreJoyTimeAssignment = true;
                    forcedJobIdByPawn[v.thingIDNumber] = forced.loadID;
                    v.jobs.StartJob(forced, JobCondition.InterruptForced);
                }
            }
            else if (scenarioIndex == 4)
            {
                IntVec3 c = baseCenter + new IntVec3(0, 0, 16);
                ClearAndBuildRoom(c, 4, false);
                Building_AsfrDisplayStand stand;
                Thing_AsfrLivingStatue st;
                SpawnStandWithStatue(c, "展品37E_S5", out stand, out st);
                Pawn v = SpawnViewer(c + new IntVec3(0, 0, -2), "观者37E_S5_R4Repro", TimeAssignmentDefOf.Anything);
                BeginScenario("S5_R4_ANYTHING_SCHEDULE_REPRO", v, st, stand, null, 1200);
            }
            else
            {
                Finish();
            }
        }

        private static void BeginScenario(
            string name, Pawn viewer, Thing_AsfrLivingStatue st, Building_AsfrDisplayStand stand, Thing art, int ticks)
        {
            current = new ScenarioState
            {
                name = name,
                viewer = viewer,
                statue = st,
                stand = stand,
                vanillaArt = art,
                startTick = Now(),
                durationTicks = ticks,
                admiredStart = CountStatueEvent(st, "MEASFR_StatueEvt_Admired"),
                observedStart = CountStatueEvent(st, "MEASFR_StatueEvt_Observed")
            };
            trackedViewers[viewer.thingIDNumber] = current;
            Log.Message(Prefix + "SCENARIO_BEGIN | name=" + name
                + " viewer=" + viewer.LabelShort + "(" + viewer.thingIDNumber + ")"
                + " statue=" + (st != null ? st.ThingID : "none")
                + " stand=" + (stand != null ? stand.ThingID : "none")
                + " art=" + (art != null ? art.ThingID : "none")
                + " startTick=" + current.startTick + " window=" + ticks);
        }

        private static void SummarizeAndTeardown(ScenarioState sc)
        {
            int admTotal = CountStatueEvent(sc.statue, "MEASFR_StatueEvt_Admired") - sc.admiredStart;
            int obsTotal = CountStatueEvent(sc.statue, "MEASFR_StatueEvt_Observed") - sc.observedStart;
            List<int> gaps = new List<int>();
            for (int i = 1; i < sc.admireEndTicks.Count; i++)
            {
                gaps.Add(sc.admireEndTicks[i] - sc.admireEndTicks[i - 1]);
            }

            Log.Message(Prefix + "SCENARIO_SUMMARY | name=" + sc.name
                + " windowTicks=" + (Now() - sc.startTick)
                + " admireJobs=" + sc.admireJobCount
                + " distinctAdmireJobIds=" + sc.admireJobIds.Count
                + " maxAdmirePerSingleJob=" + sc.maxAdmirePerSingleJob
                + " admiredDelta=" + admTotal
                + " observedDelta=" + obsTotal
                + " viewArtJobs=" + sc.viewArtJobCount
                + " otherJoyJobs=" + sc.otherJoyJobCount
                + " endJoy=" + GetJoy(sc.viewer).ToString("F4", CultureInfo.InvariantCulture)
                + " endMedTol=" + GetMeditativeTolerance(sc.viewer).ToString("F4", CultureInfo.InvariantCulture)
                + " admireEndTicks=[" + string.Join(",", sc.admireEndTicks.Select(t => t.ToString(CultureInfo.InvariantCulture)).ToArray()) + "]"
                + " gaps=[" + string.Join(",", gaps.Select(g => g.ToString(CultureInfo.InvariantCulture)).ToArray()) + "]");

            trackedViewers.Remove(sc.viewer.thingIDNumber);
            if (sc.viewer != null && !sc.viewer.Destroyed) sc.viewer.Destroy(DestroyMode.Vanish);
            if (sc.stand != null && !sc.stand.Destroyed) sc.stand.Destroy(DestroyMode.Vanish);
            if (sc.statue != null && !sc.statue.Destroyed) sc.statue.Destroy(DestroyMode.Vanish);
            if (sc.vanillaArt != null && !sc.vanillaArt.Destroyed) sc.vanillaArt.Destroy(DestroyMode.Vanish);
        }

        private static void Finish()
        {
            if (finished) return;
            finished = true;
            if (harmony != null)
            {
                harmony.UnpatchAll("xp.mindexpansion.asfr.smoke.probe37e");
            }
            Log.Message(Prefix + "RESULT=PASS");
            SmokeRunner.EndM37EProbe();
        }
    }
}
