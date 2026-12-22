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
    /// M3.4 38-0R isolated, opt-in runner. This file is intentionally separate from
    /// AsfrM380And36ERunner.cs (the old 38-0 probe / Neon's 36-E area).
    ///
    /// LIVE: verifies the formal default has no living-statue steal/smash candidate, then
    ///       temporarily restores only the in-process selection bit for two natural old jobs,
    ///       uses an actual old in-flight Steal job for an animal statue, and verifies real
    ///       carried exits, custody preservation, failure fallbacks, duplicate no-ops and
    ///       ordinary/friendly item controls.
    /// COLD1: auto-loads the custody save, verifies exact persisted identities/history/body,
    ///       the old shell-less pawn gets no fabricated replacement and no warning loop, then
    ///       returns every held statue and verifies one-time return/idempotence.
    /// COLD2: auto-loads the returned save and verifies exactly one survivor per original and
    ///       duplicate-return no-op without creating a second shell or Pawn.
    ///
    /// No production behavior depends on this runner. No live result exists until Neon runs
    /// the separate QA entry; DSH only compiled it in the ordered offline checks.
    /// </summary>
    internal static class AsfrM380RRunner
    {
        private const string Prefix = "[ASFR-M380R] ";
        public const string SaveStolen = "ME_M380R_Stolen";
        public const string SaveReturned = "ME_M380R_Returned";
        private const string StolenMarker = "ME_M380R_Stolen.marker";
        private const string ReturnedMarker = "ME_M380R_Returned.marker";

        private sealed class ArtifactTrack
        {
            public string role = string.Empty;
            public string uid = string.Empty;
            public string thingID = string.Empty;
            public int statueThingNumber = -1;
            public int pawnId = -1;
            public string material = string.Empty;
            public float bodySize;
            public float raceBase;
            public float lifeFactor;
            public string raceDef = string.Empty;
            public string kindDef = string.Empty;
            public string lifeStageDef = string.Empty;
            public string source = string.Empty;
            public int version;
            public bool isAnimal;
            public int expectedHistCount;
            public int expectedPendCount;
            public IntVec3 originCell = IntVec3.Invalid;

            // Live-only evidence (not written to the cross-process marker).
            public Pawn victim;
            public Pawn carrier;
            public Thing_AsfrLivingStatue statue;
            public Building_AsfrDisplayStand stand;
            public AsfrStatuePendingExperienceSummary pendingBefore;
            public int histBefore;
            public int pendBefore;
            public int carriedEventBefore;
            public int departEventBefore;
            public int returnEventBefore;
            public bool sawCarry;
            public bool exited;
        }

        private static readonly List<ArtifactTrack> mainTracks = new List<ArtifactTrack>();
        private static readonly List<ArtifactTrack> reloadTracks = new List<ArtifactTrack>();
        private static ArtifactTrack trackFailTransfer;
        private static ArtifactTrack trackNoLanding;
        private static ArtifactTrack trackKnockdown;
        private static Pawn ordinaryRaider;
        private static Thing ordinarySilver;
        private static Pawn raiderKnockdown;
        private static Pawn pCaravan;
        private static Thing_AsfrLivingStatue stCaravan;
        private static string uidCaravan = string.Empty;

        private static Map map;
        private static Pawn colonist;
        private static Pawn colonistCaravan;
        private static Thing_AsfrLivingStatue stLowGround;
        private static string uidLowGround = string.Empty;
        private static Pawn pOrphan;
        private static int orphanPawnId = -1;
        private static string orphanUid = string.Empty;
        private static string orphanThingID = string.Empty;
        private static bool orphanSetupDone;
        private static int fallbackRestoredBaseline;
        private static int exitCanceledBaseline;
        private static int deferredWarningCount;
        private static bool logHookInstalled;

        private static bool started;
        private static bool finished;
        private static bool reloadLoaded;
        private static int pass;
        private static int fail;
        private static int phaseTick;
        private static int stageStartTick;
        private static bool knockdownSawCarry;

        private enum LivePhase
        {
            WaitReady,
            WaitMainExits,
            WaitKnockdownCarry,
            WaitKnockdownDrop,
            RemainingControlsAndSave,
            Done
        }

        private static LivePhase livePhase;

        public static bool CanAutoLoadStolen()
        {
            return File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveStolen + ".rws"))
                && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, StolenMarker));
        }

        public static bool CanAutoLoadReturned()
        {
            return File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveReturned + ".rws"))
                && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, ReturnedMarker));
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                pass++;
                Log.Message(Prefix + "CHECK PASS " + name
                    + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail));
            }
            else
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL " + name
                    + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail));
            }
        }

        private static void Info(string tag, string detail)
        {
            Log.Message(Prefix + "INFO " + tag + " | " + detail);
        }

        private static void HookLogs()
        {
            if (logHookInstalled)
            {
                return;
            }

            logHookInstalled = true;
            Application.logMessageReceived += OnUnityLog;
        }

        private static void OnUnityLog(string condition, string stackTrace, LogType type)
        {
            if (!string.IsNullOrEmpty(condition)
                && condition.IndexOf("Deferred materialization skipped", StringComparison.Ordinal) >= 0)
            {
                deferredWarningCount++;
            }
        }

        private static int GuardInt(string propertyName)
        {
            Type guard = typeof(Thing_AsfrLivingStatue).Assembly.GetType("MindExpansion.ASFR.AsfrM380RExitCustodyGuard");
            if (guard == null)
            {
                return -1;
            }

            PropertyInfo pi = guard.GetProperty(propertyName, BindingFlags.Static | BindingFlags.NonPublic);
            if (pi == null)
            {
                return -1;
            }

            object value = pi.GetValue(null, null);
            return value is int ? (int)value : -1;
        }

        private static void SetStaticProperty(Type type, string name, object value)
        {
            PropertyInfo pi = type.GetProperty(name, BindingFlags.Static | BindingFlags.NonPublic);
            if (pi == null)
            {
                throw new MissingMemberException(type.FullName, name);
            }

            pi.SetValue(null, value, null);
        }

        private static void SetTransitGate(Func<Thing_AsfrLivingStatue, string, bool> hook)
        {
            SetStaticProperty(typeof(WorldComponent_AsfrCustody), "TransitGateHook", hook);
        }

        private static void SetFallbackDropGate(Func<Thing_AsfrLivingStatue, Pawn, bool> hook)
        {
            Type guard = typeof(Thing_AsfrLivingStatue).Assembly.GetType("MindExpansion.ASFR.AsfrM380RExitCustodyGuard");
            if (guard == null)
            {
                throw new TypeLoadException("AsfrM380RExitCustodyGuard");
            }

            SetStaticProperty(guard, "FallbackDropGateHook", hook);
        }

        private static int PendingMaterializationCount()
        {
            GameComponent_AsfrMigration comp = GameComponent_AsfrMigration.Current;
            if (comp == null)
            {
                return -1;
            }

            FieldInfo fi = typeof(GameComponent_AsfrMigration).GetField(
                "pendingMaterializations", BindingFlags.Instance | BindingFlags.NonPublic);
            ICollection collection = fi != null ? fi.GetValue(comp) as ICollection : null;
            return collection != null ? collection.Count : -1;
        }

        private static IntVec3 eastZoneOrigin = IntVec3.Invalid;

        private static void ClearArea(Map m, IntVec3 center, int rx, int rz)
        {
            for (int dz = -rz; dz <= rz; dz++)
            {
                for (int dx = -rx; dx <= rx; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m)) continue;
                    foreach (Thing t in c.GetThingList(m).ToList())
                    {
                        if (t is Pawn) continue;
                        if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                    }

                    if (m.roofGrid != null && m.roofGrid.Roofed(c))
                    {
                        m.roofGrid.SetRoof(c, null);
                    }

                    if (!c.Walkable(m)
                        || !c.Standable(m)
                        || !c.GetTerrain(m).affordances.Contains(TerrainAffordanceDefOf.Heavy))
                    {
                        m.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
                    }
                }
            }
        }

        private static bool IsCellPreparedAndReachable(Map m, IntVec3 c, bool requireEdgeExit = false)
        {
            if (m == null || !c.InBounds(m) || !c.Walkable(m) || !c.Standable(m) || c.GetEdifice(m) != null)
            {
                return false;
            }

            if (c.GetRegion(m, RegionType.Set_Passable) == null)
            {
                return false;
            }

            if (requireEdgeExit
                && !m.reachability.CanReachMapEdge(c, TraverseParms.For(TraverseMode.PassDoors)))
            {
                return false;
            }

            return true;
        }

        private static int EnsureCleanStealRadius(Map m, IntVec3 center, float radius, params Thing[] keep)
        {
            if (m == null || m.listerThings == null) return 0;
            HashSet<Thing> keepSet = new HashSet<Thing>();
            if (keep != null)
            {
                for (int i = 0; i < keep.Length; i++)
                {
                    if (keep[i] != null) keepSet.Add(keep[i]);
                }
            }

            int removed = 0;
            List<Thing> haulables = m.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).ToList();
            for (int i = 0; i < haulables.Count; i++)
            {
                Thing t = haulables[i];
                if (t == null || t.Destroyed || !t.Spawned || t is Pawn || t is Thing_AsfrLivingStatue) continue;
                if (keepSet.Contains(t)) continue;
                if (!t.def.stealable) continue;
                if (!t.Position.InHorDistOf(center, radius)) continue;
                t.Destroy(DestroyMode.Vanish);
                removed++;
            }

            return removed;
        }

        private static Pawn SpawnAdultColonist(Map m, IntVec3 cell, string nick)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                m.Tile,
                fixedBiologicalAge: 28f));
            p.Name = new NameTriple(nick, nick, nick);
            if (p.workSettings != null)
            {
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                p.workSettings.DisableAll();
            }

            GenSpawn.Spawn(p, cell, m);
            return p;
        }

        private static Pawn SpawnHostileRaider(Map m, IntVec3 cell, string nick)
        {
            Faction hostile = Find.FactionManager.AllFactions
                .FirstOrDefault(f => f != null && !f.IsPlayer && f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction)
                ?? Faction.OfPirates;
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Pirate") ?? PawnKindDefOf.Villager;
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                kind,
                hostile,
                PawnGenerationContext.NonPlayer,
                m.Tile,
                fixedBiologicalAge: 28f));
            p.Name = new NameTriple(nick, nick, nick);
            if (p.equipment != null)
            {
                p.equipment.DestroyAllEquipment();
            }

            if (p.inventory != null)
            {
                p.inventory.DestroyAll();
            }

            GenSpawn.Spawn(p, cell, m);
            return p;
        }

        private static Pawn SpawnAnimal(Map m, IntVec3 cell)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Thrumbo");
            if (kind == null) kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Rat");
            if (kind == null) return null;
            Pawn a = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                kind, null, PawnGenerationContext.NonPlayer, m.Tile));
            GenSpawn.Spawn(a, cell, m);
            return a;
        }

        private static Thing_AsfrLivingStatue MaterializeCleanStatue(Pawn p, string matDefName, IntVec3 cell)
        {
            if (p == null || p.Map == null) return null;
            Map m = p.Map;
            if (!cell.InBounds(m) || !cell.Walkable(m) || !cell.Standable(m))
            {
                TerrainDef terr = cell.InBounds(m) ? cell.GetTerrain(m) : null;
                Building ed = cell.InBounds(m) ? cell.GetEdifice(m) : null;
                Info("M380R_MATERIALIZE_PRECOND_BLOCKED",
                    "pawn=" + p.LabelShort + " cell=" + cell
                    + " inBounds=" + cell.InBounds(m)
                    + " walkable=" + (cell.InBounds(m) && cell.Walkable(m))
                    + " standable=" + (cell.InBounds(m) && cell.Standable(m))
                    + " terrain=" + (terr != null ? terr.defName : "null")
                    + " edifice=" + (ed != null ? ed.def.defName : "null"));
                return null;
            }

            if (p.apparel != null)
            {
                foreach (Apparel ap in p.apparel.WornApparel.ToList())
                {
                    if (p.apparel.IsLocked(ap)) p.apparel.Unlock(ap);
                    ap.questTags = null;
                }
                p.apparel.DestroyAll(DestroyMode.Vanish);
            }

            if (p.equipment != null) p.equipment.DestroyAllEquipment();
            if (p.inventory != null) p.inventory.DestroyAll();
            p.Position = cell;
            if (p.pather != null) p.pather.StopDead();
            AsfrApi.Apply(p, matDefName, 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Thing_AsfrLivingStatue st;
            GameComponent_AsfrMigration.TryMaterializePawn(p, out st, m, cell);
            return st;
        }

        private static Job InvokeRealJobGiverSteal(Pawn raider)
        {
            JobGiver_Steal jg = new JobGiver_Steal();
            MethodInfo mi = typeof(JobGiver_Steal).GetMethod(
                "TryGiveJob", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            return mi != null ? mi.Invoke(jg, new object[] { raider }) as Job : null;
        }

        private static void StartOldStealJob(Pawn raider, Thing target, int count)
        {
            IntVec3 exitCell;
            RCellFinder.TryFindBestExitSpot(raider, out exitCell);
            Job job = JobMaker.MakeJob(JobDefOf.Steal, target, exitCell);
            job.count = count;
            raider.jobs.StartJob(job, JobCondition.InterruptForced);
        }

        private static ArtifactTrack SpawnAndTrackStatue(
            string role,
            Pawn victim,
            Thing_AsfrLivingStatue statue,
            string historyKey,
            string actor,
            string location,
            bool touch)
        {
            ArtifactTrack t = new ArtifactTrack
            {
                role = role,
                victim = victim,
                statue = statue
            };
            if (statue == null)
            {
                Check("M380R_SETUP_" + role.ToUpperInvariant() + "_STATUE", false, "materialization returned null");
                return t;
            }

            statue.RecordObjectiveEvent(historyKey, actor, location, "M380R_PreExisting");
            if (touch && colonist != null)
            {
                statue.RecordPendingInteraction(AsfrStatueInteractionKind.Touch, colonist, true, location);
            }

            CaptureSnapshot(t);
            SnapshotLiveBefore(t);
            return t;
        }

        private static void CaptureSnapshot(ArtifactTrack t)
        {
            Thing_AsfrLivingStatue st = t.statue;
            t.uid = st.StatueUid;
            t.thingID = st.ThingID;
            t.statueThingNumber = st.thingIDNumber;
            t.pawnId = st.OriginalPawnId;
            t.material = st.MaterialDefName;
            t.bodySize = st.BodySizeSnapshot;
            t.raceBase = st.BodySizeRaceBaseSnapshot;
            t.lifeFactor = st.BodySizeLifeStageFactorSnapshot;
            t.raceDef = st.BodySizeRaceDefNameSnapshot;
            t.kindDef = st.BodySizeKindDefNameSnapshot;
            t.lifeStageDef = st.BodySizeLifeStageDefNameSnapshot;
            t.source = st.BodySizeSnapshotSource;
            t.version = st.BodySizeSnapshotVersion;
            t.isAnimal = st.BodySizeSnapshotIsAnimal;
            t.originCell = st.Position;
        }

        private static void SnapshotLiveBefore(ArtifactTrack t)
        {
            t.histBefore = t.statue.ObjectiveHistory.Count;
            t.pendBefore = t.statue.PendingExperience.TotalCount;
            t.carriedEventBefore = CountEvent(t.statue, "MEASFR_StatueEvt_Carried");
            t.departEventBefore = CountEvent(t.statue, "MEASFR_StatueEvt_OffMapDepart");
            t.returnEventBefore = CountEvent(t.statue, "MEASFR_StatueEvt_OffMapReturn");
            t.pendingBefore = t.statue.PendingExperience.Clone();
        }

        private static int CountEvent(Thing_AsfrLivingStatue st, string eventKey)
        {
            return st.ObjectiveHistory.Count(e => e != null && e.eventKey == eventKey);
        }

        private static bool SameFloat(float a, float b)
        {
            return Math.Abs(a - b) <= 0.0001f;
        }

        private static bool MetadataMatches(ArtifactTrack t, Thing_AsfrLivingStatue st)
        {
            return st != null
                && !st.Destroyed
                && st.StatueUid == t.uid
                && st.ThingID == t.thingID
                && st.thingIDNumber == t.statueThingNumber
                && st.OriginalPawnId == t.pawnId
                && st.MaterialDefName == t.material
                && SameFloat(st.BodySizeSnapshot, t.bodySize)
                && SameFloat(st.BodySizeRaceBaseSnapshot, t.raceBase)
                && SameFloat(st.BodySizeLifeStageFactorSnapshot, t.lifeFactor)
                && st.BodySizeRaceDefNameSnapshot == t.raceDef
                && st.BodySizeKindDefNameSnapshot == t.kindDef
                && st.BodySizeLifeStageDefNameSnapshot == t.lifeStageDef
                && st.BodySizeSnapshotSource == t.source
                && st.BodySizeSnapshotVersion == t.version
                && st.BodySizeSnapshotIsAnimal == t.isAnimal;
        }

        private static bool InnerPawnMatches(ArtifactTrack t, Thing_AsfrLivingStatue st, out string detail)
        {
            Pawn inner = st != null ? st.InnerPawn : null;
            bool extraRef = t.victim == null || ReferenceEquals(inner, t.victim);
            bool ok = inner != null
                && extraRef
                && !inner.Dead
                && !inner.Destroyed
                && inner.thingIDNumber == t.pawnId
                && ReferenceEquals(inner.ParentHolder, st);
            detail = "innerNull=" + (inner == null)
                + " innerId=" + (inner != null ? inner.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                + " expectedPawnId=" + t.pawnId.ToString(CultureInfo.InvariantCulture)
                + " dead=" + (inner != null && inner.Dead)
                + " destroyed=" + (inner != null && inner.Destroyed)
                + " parentIsStatue=" + (inner != null && ReferenceEquals(inner.ParentHolder, st));
            return ok;
        }

        private static bool PendingStillContains(
            AsfrStatuePendingExperienceSummary before,
            AsfrStatuePendingExperienceSummary after)
        {
            if (before == null || after == null) return false;
            if (before.buckets == null) return true;
            for (int i = 0; i < before.buckets.Count; i++)
            {
                AsfrStatuePendingActorBucket b = before.buckets[i];
                if (b == null) continue;
                bool found = false;
                for (int j = 0; j < after.buckets.Count; j++)
                {
                    AsfrStatuePendingActorBucket a = after.buckets[j];
                    if (a == null
                        || a.kind != b.kind
                        || a.actorThingId != b.actorThingId
                        || a.count != b.count
                        || a.firstTick != b.firstTick
                        || a.lastTick != b.lastTick
                        || !SameFloat(a.intensity, b.intensity)
                        || a.actorNameSnapshot != b.actorNameSnapshot
                        || a.locationLabel != b.locationLabel)
                    {
                        continue;
                    }

                    found = true;
                    break;
                }

                if (!found) return false;
            }

            return true;
        }

        private static int MapCopyCount(string uid)
        {
            int count = 0;
            if (Find.Maps != null)
            {
                for (int i = 0; i < Find.Maps.Count; i++)
                {
                    Map m = Find.Maps[i];
                    if (m == null || m.listerThings == null) continue;
                    count += m.listerThings.AllThings
                        .OfType<Thing_AsfrLivingStatue>()
                        .Count(s => s != null && s.StatueUid == uid);
                }
            }

            return count;
        }

        private static Thing_AsfrLivingStatue FindMapStatue(string uid)
        {
            if (Find.Maps == null) return null;
            for (int i = 0; i < Find.Maps.Count; i++)
            {
                Map m = Find.Maps[i];
                if (m == null || m.listerThings == null) continue;
                Thing_AsfrLivingStatue hit = m.listerThings.AllThings
                    .OfType<Thing_AsfrLivingStatue>()
                    .FirstOrDefault(s => s != null && s.StatueUid == uid);
                if (hit != null) return hit;
            }

            return null;
        }

        private static int CountShellsForPawnId(int pawnId)
        {
            int count = 0;
            if (Find.Maps != null)
            {
                for (int i = 0; i < Find.Maps.Count; i++)
                {
                    Map m = Find.Maps[i];
                    if (m == null || m.listerThings == null) continue;
                    count += m.listerThings.AllThings
                        .OfType<Thing_AsfrLivingStatue>()
                        .Count(s => s != null && s.OriginalPawnId == pawnId);
                }
            }

            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            if (custody != null && custody.GetDirectlyHeldThings() != null)
            {
                for (int i = 0; i < custody.OffMapStatueCount; i++)
                {
                    Thing_AsfrLivingStatue s = custody.GetDirectlyHeldThings()[i] as Thing_AsfrLivingStatue;
                    if (s != null && s.OriginalPawnId == pawnId) count++;
                }
            }

            return count;
        }

        // ==================== LIVE ENTRY ====================

        public static void BeginLive()
        {
            started = true;
            finished = false;
            pass = 0;
            fail = 0;
            phaseTick = Now();
            livePhase = LivePhase.WaitReady;
            mainTracks.Clear();
            reloadTracks.Clear();
            trackFailTransfer = null;
            trackNoLanding = null;
            trackKnockdown = null;
            ordinaryRaider = null;
            ordinarySilver = null;
            raiderKnockdown = null;
            pCaravan = null;
            stCaravan = null;
            uidCaravan = string.Empty;
            orphanSetupDone = false;
            deferredWarningCount = 0;
            logHookInstalled = false;
            HookLogs();
            Log.Message(Prefix + "START mode=M380R-Live");
        }

        public static void UpdateLive()
        {
            if (!started || finished) return;
            if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
        }

        public static void TickLive()
        {
            if (!started || finished) return;
            try
            {
                switch (livePhase)
                {
                    case LivePhase.WaitReady:
                        if (Now() - phaseTick < 15) return;
                        StartLiveChecksAndJobs();
                        break;
                    case LivePhase.WaitMainExits:
                        StepWaitMainExits();
                        break;
                    case LivePhase.WaitKnockdownCarry:
                        StepWaitKnockdownCarry();
                        break;
                    case LivePhase.WaitKnockdownDrop:
                        StepWaitKnockdownDrop();
                        break;
                    case LivePhase.RemainingControlsAndSave:
                        StepRemainingControlsAndSave();
                        break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL LIVE_EXCEPTION phase=" + livePhase
                    + " | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                FinishLive();
            }
        }

        private static void StartLiveChecksAndJobs()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Check("M380R_MAP_READY", map != null);
            if (map == null)
            {
                FinishLive();
                return;
            }

            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                p.health.AddHediff(HediffDefOf.Anesthetic);
            }

            int cz = map.Size.z / 2;
            IntVec3 westOrigin = new IntVec3(14, 0, cz);
            eastZoneOrigin = new IntVec3(Math.Min(map.Size.x - 16, map.Center.x + 24), 0, cz);

            // Prepare both West (steal/exit) and East (friendly/caravan/tantrum/orphan) zones BEFORE spawning actors.
            ClearArea(map, westOrigin, 14, 24);
            ClearArea(map, eastZoneOrigin, 12, 12);
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();

            IntVec3 colonistCell = eastZoneOrigin;
            IntVec3 caravanColonistCell = eastZoneOrigin + new IntVec3(4, 0, 2);
            colonist = SpawnAdultColonist(map, colonistCell, "检查员38R");
            colonistCaravan = SpawnAdultColonist(map, caravanColonistCell, "远行38R");
            if (colonist.workSettings != null) colonist.workSettings.DisableAll();
            if (colonistCaravan.workSettings != null) colonistCaravan.workSettings.DisableAll();
            if (colonist.drafter != null) colonist.drafter.Drafted = true;
            if (colonistCaravan.drafter != null) colonistCaravan.drafter.Drafted = true;
            Info("M380R_ZONES_PREPARED",
                "westOrigin=" + westOrigin + " eastOrigin=" + eastZoneOrigin
                + " colonistPos=" + colonist.Position + " colonistExact=" + (colonist.Position == colonistCell)
                + " colonistCellOk=" + IsCellPreparedAndReachable(map, colonist.Position)
                + " caravanPos=" + colonistCaravan.Position + " caravanExact=" + (colonistCaravan.Position == caravanColonistCell)
                + " westExitOk=" + IsCellPreparedAndReachable(map, new IntVec3(13, 0, cz - 8), true));

            // ---- Formal default: the high-value living statue is not a candidate. ----
            ThingDef statueDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.LivingStatueDefName);
            Check("M380R_FORMAL_STATUE_DEF_STEALABLE_FALSE",
                statueDef != null && !statueDef.stealable,
                statueDef != null ? "stealable=" + statueDef.stealable : "statueDef=null");
            if (statueDef == null)
            {
                FinishLive();
                return;
            }

            Pawn pLow = SpawnAdultColonist(map, new IntVec3(15, 0, cz - 4), "低价石38R");
            stLowGround = MaterializeCleanStatue(pLow, "MEASFR_Marble", new IntVec3(15, 0, cz - 4));
            uidLowGround = stLowGround != null ? stLowGround.StatueUid : string.Empty;

            Pawn pGold = SpawnAdultColonist(map, new IntVec3(15, 0, cz - 8), "金地38R");
            Thing_AsfrLivingStatue stGold = MaterializeCleanStatue(pGold, "MEASFR_Gold", new IntVec3(15, 0, cz - 8));
            Pawn probe = SpawnHostileRaider(map, new IntVec3(13, 0, cz - 8), "禁偷探针38R");
            int strayRemoved = EnsureCleanStealRadius(map, probe.Position, 16f, stLowGround, stGold);
            Info("M380R_STEAL_AUDIT",
                "probePos=" + probe.Position + " strayStealableRemoved=" + strayRemoved
                + " probeExitOk=" + IsCellPreparedAndReachable(map, probe.Position, true)
                + " stGoldPos=" + (stGold != null ? stGold.Position.ToString() : "null"));
            Thing foundDefault;
            bool defaultHit = StealAIUtility.TryFindBestItemToSteal(
                probe.Position, map, 12f, out foundDefault, probe);
            Job defaultJob = InvokeRealJobGiverSteal(probe);
            Check("M380R_FORMAL_NO_LIVING_STATUE_SELECTED",
                stGold != null && !defaultHit && foundDefault == null && defaultJob == null,
                "hit=" + defaultHit + " found=" + (foundDefault != null ? foundDefault.ThingID : "null")
                + " job=" + (defaultJob != null ? defaultJob.def.defName : "null")
                + " stealable=" + statueDef.stealable);

            // Positive ordinary-item controls keep the probe honest.
            Thing silver320 = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver320.stackCount = 320;
            GenSpawn.Spawn(silver320, new IntVec3(15, 0, cz - 5), map);
            Thing foundSilver;
            bool hitSilver = StealAIUtility.TryFindBestItemToSteal(
                probe.Position, map, 12f, out foundSilver, probe);
            Job jobSilver = InvokeRealJobGiverSteal(probe);
            Check("M380R_FORMAL_ORDINARY_320_STILL_NATURALLY_SELECTED",
                hitSilver && foundSilver == silver320
                && jobSilver != null && jobSilver.def == JobDefOf.Steal
                && jobSilver.targetA.Thing == silver320,
                "findHit=" + hitSilver
                + " job=" + (jobSilver != null ? jobSilver.def.defName : "null")
                + " jobTarget=" + (jobSilver != null && jobSilver.targetA.Thing != null
                    ? jobSilver.targetA.Thing.ThingID : "null")
                + " expectedTarget=" + silver320.ThingID);
            if (!silver320.Destroyed) silver320.Destroy(DestroyMode.Vanish);
            probe.Destroy(DestroyMode.Vanish);

            // Keep low marble for the later Tantrum/damage controls, inside cleared East zone.
            if (stLowGround != null) stLowGround.Position = eastZoneOrigin + new IntVec3(-2, 0, 0);

            // ---- Test layer temporarily restores old selection eligibility in-process only. ----
            bool defWasStealable = statueDef.stealable;
            try
            {
                statueDef.stealable = true;
                Pawn raiderGroundProbe = SpawnHostileRaider(map, new IntVec3(13, 0, cz - 8), "掠金地38R");
                Job jGround = InvokeRealJobGiverSteal(raiderGroundProbe);
                bool naturalGround = jGround != null
                    && jGround.def == JobDefOf.Steal
                    && jGround.targetA.Thing == stGold;
                ArtifactTrack real = SpawnAndTrackStatue(
                    "ground", pGold, stGold,
                    "M380R_PreTheft_GroundMilestone", "观察员G", "SouthHall", true);
                real.carrier = raiderGroundProbe;
                mainTracks.Add(real);
                if (!naturalGround)
                {
                    StartOldStealJob(raiderGroundProbe, stGold, 1);
                }
                else
                {
                    raiderGroundProbe.jobs.StartJob(jGround, JobCondition.InterruptForced);
                }

                Check("M380R_TESTLAYER_RESTORED_SELECTION_NATURAL_GROUND",
                    naturalGround && jGround != null && jGround.targetA.Thing == stGold,
                    "natural=" + naturalGround
                    + " job=" + (jGround != null ? jGround.def.defName : "null"));
            }
            finally
            {
                statueDef.stealable = defWasStealable;
                Check("M380R_FORMAL_DEF_RESTORED_FALSE_AFTER_GROUND_LOGIC",
                    !statueDef.stealable, "stealable=" + statueDef.stealable);
            }

            // Move ground target outside the stand thief's 12-cell search; the old job keeps
            // its exact target reference and will walk to it, then pick it up and exit.
            stGold.Position = new IntVec3(22, 0, cz + 15);

            // Real display stand + Gold, natural old selection for the stand carrier.
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand");
            Thing standThing = ThingMaker.MakeThing(standDef, ThingDefOf.WoodLog);
            standThing.SetFaction(Faction.OfPlayer);
            Building_AsfrDisplayStand stand = GenSpawn.Spawn(
                standThing, new IntVec3(15, 0, cz - 3), map) as Building_AsfrDisplayStand;
            IntVec3 standMatCell = new IntVec3(16, 0, cz - 3);
            Pawn pStand = SpawnAdultColonist(map, standMatCell, "金台38R");
            Thing_AsfrLivingStatue stStand = MaterializeCleanStatue(pStand, "MEASFR_Gold", standMatCell);
            if (stand != null && stStand != null)
            {
                if (stStand.Spawned && stStand.Position != stand.Position)
                {
                    stStand.Position = stand.Position;
                }
                stand.BindDisplayedStatue(stStand, "SouthHall");
            }
            Pawn raiderStand = SpawnHostileRaider(map, new IntVec3(13, 0, cz - 3), "掠金台38R");
            bool naturalStand = false;
            defWasStealable = statueDef.stealable;
            try
            {
                statueDef.stealable = true;
                Job jStand = InvokeRealJobGiverSteal(raiderStand);
                naturalStand = jStand != null
                    && jStand.def == JobDefOf.Steal
                    && jStand.targetA.Thing == stStand;
                if (naturalStand)
                {
                    raiderStand.jobs.StartJob(jStand, JobCondition.InterruptForced);
                }
            }
            finally
            {
                statueDef.stealable = defWasStealable;
            }

            if (stStand == null)
            {
                Check("M380R_SETUP_STAND_STATUE", false);
            }
            else
            {
                ArtifactTrack tStand = SpawnAndTrackStatue(
                    "stand", pStand, stStand,
                    "M380R_PreTheft_StandMilestone", "观察员S", "SouthHall", true);
                tStand.stand = stand;
                tStand.carrier = raiderStand;
                mainTracks.Add(tStand);
                Check("M380R_TESTLAYER_RESTORED_SELECTION_NATURAL_STAND",
                    naturalStand && stand != null && stand.HasDisplayedStatue,
                    "natural=" + naturalStand + " bound=" + (stand != null && stand.HasDisplayedStatue)
                    + " jobTarget=" + (raiderStand.CurJob != null && raiderStand.CurJob.targetA.Thing != null
                        ? raiderStand.CurJob.targetA.Thing.ThingID : "null"));
                if (!naturalStand)
                {
                    StartOldStealJob(raiderStand, stStand, 1);
                }
            }

            // ---- Animal handoff: actual old in-flight Steal job while formal def stays false. ----
            Pawn animal = SpawnAnimal(map, new IntVec3(15, 0, cz + 7));
            Thing_AsfrLivingStatue stAnimal = animal != null
                ? MaterializeCleanStatue(animal, "MEASFR_Gold", new IntVec3(15, 0, cz + 7))
                : null;
            Check("M380R_SETUP_ANIMAL_STATUE_MATERIALIZED",
                animal != null && stAnimal != null && stAnimal.BodySizeSnapshotIsAnimal
                && !statueDef.stealable,
                animal != null
                    ? "animalDef=" + animal.def.defName + " bodyAnimal="
                        + (stAnimal != null && stAnimal.BodySizeSnapshotIsAnimal)
                        + " stealable=" + statueDef.stealable
                    : "animal=null");
            if (stAnimal != null)
            {
                Pawn raiderAnimal = SpawnHostileRaider(map, new IntVec3(13, 0, cz + 7), "掠兽金38R");
                ArtifactTrack tAnimal = SpawnAndTrackStatue(
                    "animal", animal, stAnimal,
                    "M380R_PreTheft_AnimalMilestone", "观察员A", "AnimalYard", false);
                Check("M380R_ANIMAL_FRESH_STARTS_EMPTY_PENDING_0",
                    tAnimal.pendBefore == 0 && !stAnimal.PendingExperience.HasAny,
                    "pendBefore=" + tAnimal.pendBefore);
                tAnimal.carrier = raiderAnimal;
                mainTracks.Add(tAnimal);
                StartOldStealJob(raiderAnimal, stAnimal, 1);
                Check("M380R_ANIMAL_OLD_INFLIGHT_JOB_STARTED_WITHOUT_RESTORING_DEF",
                    raiderAnimal.CurJob != null && raiderAnimal.CurJob.def == JobDefOf.Steal
                    && raiderAnimal.CurJob.targetA.Thing == stAnimal && !statueDef.stealable,
                    "job=" + (raiderAnimal.CurJob != null ? raiderAnimal.CurJob.def.defName : "null")
                    + " stealable=" + statueDef.stealable);
            }

            // ---- Ordinary 320 silver: actual old Steal job, still gets vanilla Vanish. ----
            ordinarySilver = ThingMaker.MakeThing(ThingDefOf.Silver);
            ordinarySilver.stackCount = 320;
            GenSpawn.Spawn(ordinarySilver, new IntVec3(15, 0, cz - 16), map);
            ordinaryRaider = SpawnHostileRaider(map, new IntVec3(13, 0, cz - 16), "掠银38R");
            StartOldStealJob(ordinaryRaider, ordinarySilver, 320);

            // ---- Failure injection A: custody transfer fails -> exact statue dropped to origin map. ----
            Pawn pFail = SpawnAdultColonist(map, new IntVec3(20, 0, cz + 17), "转交失败金38R");
            Thing_AsfrLivingStatue stFail = MaterializeCleanStatue(
                pFail, "MEASFR_Gold", new IntVec3(20, 0, cz + 17));
            trackFailTransfer = SpawnAndTrackStatue(
                "failTransfer", pFail, stFail,
                "M380R_FailTransferMilestone", "观察员F", "NorthHall", true);
            Pawn raiderFail = SpawnHostileRaider(map, new IntVec3(17, 0, cz + 17), "失转匪38R");
            trackFailTransfer.carrier = raiderFail;
            mainTracks.Add(trackFailTransfer);

            // ---- Failure injection B: transfer AND safe drop fail -> cancel ExitMap, retain carrier+original. ----
            Pawn pNoLanding = SpawnAdultColonist(map, new IntVec3(20, 0, cz - 17), "无落点金38R");
            Thing_AsfrLivingStatue stNoLanding = MaterializeCleanStatue(
                pNoLanding, "MEASFR_Gold", new IntVec3(20, 0, cz - 17));
            trackNoLanding = SpawnAndTrackStatue(
                "noLanding", pNoLanding, stNoLanding,
                "M380R_NoLandingMilestone", "观察员N", "SouthHall", true);
            Pawn raiderNoLanding = SpawnHostileRaider(map, new IntVec3(17, 0, cz - 17), "失土匪38R");
            trackNoLanding.carrier = raiderNoLanding;
            mainTracks.Add(trackNoLanding);

            string failUid = trackFailTransfer.statue != null ? trackFailTransfer.uid : string.Empty;
            string noLandingUid = trackNoLanding.statue != null ? trackNoLanding.uid : string.Empty;
            fallbackRestoredBaseline = GuardInt("FallbackRestoredCount");
            exitCanceledBaseline = GuardInt("ExitCanceledCount");
            SetTransitGate((st, dest) =>
                st == null
                || (st.StatueUid != failUid && st.StatueUid != noLandingUid));
            SetFallbackDropGate((st, p) =>
                st == null || st.StatueUid != noLandingUid);

            if (stFail != null) StartOldStealJob(raiderFail, stFail, 1);
            if (stNoLanding != null) StartOldStealJob(raiderNoLanding, stNoLanding, 1);

            Info("M380R_JOBS_DISPATCHED",
                "main=" + mainTracks.Count
                + " groundNatural=" + (mainTracks.Count > 0)
                + " defStealableNow=" + statueDef.stealable
                + " failUid=" + failUid + " noLandingUid=" + noLandingUid);

            phaseTick = Now();
            livePhase = LivePhase.WaitMainExits;
        }

        private static void StepWaitMainExits()
        {
            bool allMainExited = true;
            for (int i = 0; i < mainTracks.Count; i++)
            {
                ArtifactTrack t = mainTracks[i];
                if (t.carrier == null || t.statue == null)
                {
                    allMainExited = false;
                    continue;
                }

                if (t.carrier.Spawned
                    && t.carrier.carryTracker != null
                    && ReferenceEquals(t.carrier.carryTracker.CarriedThing, t.statue))
                {
                    t.sawCarry = true;
                }

                if (!t.carrier.Spawned)
                {
                    t.exited = true;
                }

                if (t.role == "ground" || t.role == "stand" || t.role == "animal")
                {
                    if (!t.exited) allMainExited = false;
                }
            }

            bool failExited = trackFailTransfer != null && trackFailTransfer.carrier != null
                && !trackFailTransfer.carrier.Spawned;
            bool ordinaryExited = ordinaryRaider != null && !ordinaryRaider.Spawned;
            bool noLandingCanceled = GuardInt("ExitCanceledCount") > exitCanceledBaseline;
            bool timedOut = Now() - phaseTick >= 4500;

            if ((!allMainExited || !failExited || !ordinaryExited || !noLandingCanceled) && !timedOut)
            {
                return;
            }

            Check("M380R_MAIN_EXITS_COMPLETED_WITHOUT_TIMEOUT", !timedOut,
                "ticks=" + (Now() - phaseTick));
            Check("M380R_TRANSFER_FAILURE_FALLBACK_OBSERVED",
                GuardInt("FallbackRestoredCount") > fallbackRestoredBaseline,
                "fallbackRestored=" + (GuardInt("FallbackRestoredCount") - fallbackRestoredBaseline));
            Check("M380R_NO_LANDING_GUARD_CANCEL_OBSERVED",
                noLandingCanceled,
                "exitCanceled=" + (GuardInt("ExitCanceledCount") - exitCanceledBaseline));
            Check("M380R_ORDINARY_SILVER_STILL_VANISHED",
                ordinaryExited && ordinarySilver != null && ordinarySilver.Destroyed,
                "exited=" + ordinaryExited + " destroyed=" + (ordinarySilver != null && ordinarySilver.Destroyed));

            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            int expectedHeld = mainTracks.Count(t => t.role == "ground" || t.role == "stand" || t.role == "animal");
            Check("M380R_CUSTODY_COUNT_AFTER_MAIN_EXITS",
                custody != null && custody.OffMapStatueCount == expectedHeld,
                "held=" + (custody != null ? custody.OffMapStatueCount : -1) + " expected=" + expectedHeld);

            for (int i = 0; i < mainTracks.Count; i++)
            {
                ArtifactTrack t = mainTracks[i];
                if (t.role == "ground" || t.role == "stand" || t.role == "animal")
                {
                    AuditLiveCustody(t, custody);
                }
            }

            AuditFailureFallbacks(custody);
            CleanupNoLandingCarrier();

            // Move to the real mid-carry knockdown control.
            int cz = map.Size.z / 2;
            Pawn pKd = SpawnAdultColonist(map, new IntVec3(15, 0, cz - 12), "击倒金38R");
            Thing_AsfrLivingStatue stKd = MaterializeCleanStatue(
                pKd, "MEASFR_Gold", new IntVec3(15, 0, cz - 12));
            trackKnockdown = SpawnAndTrackStatue(
                "knockdown", pKd, stKd,
                "M380R_KnockdownMilestone", "观察员K", "WestHall", true);
            raiderKnockdown = SpawnHostileRaider(map, new IntVec3(12, 0, cz - 12), "击倒匪38R");
            if (trackKnockdown != null) trackKnockdown.carrier = raiderKnockdown;
            if (stKd != null)
            {
                StartOldStealJob(raiderKnockdown, stKd, 1);
            }

            phaseTick = Now();
            knockdownSawCarry = false;
            livePhase = LivePhase.WaitKnockdownCarry;
        }

        private static void AuditLiveCustody(ArtifactTrack t, WorldComponent_AsfrCustody custody)
        {
            string tag = t.role.ToUpperInvariant();
            Thing_AsfrLivingStatue st = t.statue;
            bool core = MetadataMatches(t, st);
            string innerDetail;
            bool inner = InnerPawnMatches(t, st, out innerDetail);
            bool held = custody != null && custody.IsInOffMapCustody(t.uid)
                && ReferenceEquals(custody.FindHeldStatue(t.uid), st)
                && ReferenceEquals(st.ParentHolder, custody)
                && !st.Spawned;
            Check("M380R_LIVE_" + tag + "_EXACT_SHELL_IN_CUSTODY", core && inner && held,
                "metadata=" + core + " " + innerDetail + " inCustody=" + held
                + " thingId=" + (st != null ? st.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                + " uid=" + t.uid);
            Check("M380R_LIVE_" + tag + "_CARRIED_AND_EXITED",
                t.sawCarry && t.exited && t.carrier != null && !t.carrier.Spawned,
                "sawCarry=" + t.sawCarry + " exited=" + t.exited);
            Check("M380R_LIVE_" + tag + "_INNER_NOT_ALSO_IN_WORLDPAWNS",
                st != null && st.InnerPawn != null
                && Find.WorldPawns != null && !Find.WorldPawns.Contains(st.InnerPawn),
                "worldPawns=" + (st != null && st.InnerPawn != null
                    && Find.WorldPawns != null && Find.WorldPawns.Contains(st.InnerPawn)));

            int histAfter = st.ObjectiveHistory.Count;
            int carriedDelta = CountEvent(st, "MEASFR_StatueEvt_Carried") - t.carriedEventBefore;
            int departDelta = CountEvent(st, "MEASFR_StatueEvt_OffMapDepart") - t.departEventBefore;
            int returnDelta = CountEvent(st, "MEASFR_StatueEvt_OffMapReturn") - t.returnEventBefore;
            Check("M380R_LIVE_" + tag + "_ONE_CARRY_CLOSE_ONE_DEPARTURE_NO_INVENTED_EVENT",
                histAfter == t.histBefore + 2
                && carriedDelta == 1 && departDelta == 1 && returnDelta == 0,
                "hist=" + t.histBefore + "->" + histAfter
                + " carriedDelta=" + carriedDelta + " departDelta=" + departDelta
                + " returnDelta=" + returnDelta);

            int pendAfter = st.PendingExperience.TotalCount;
            int expectedPendAfter = t.role == "animal" ? t.pendBefore : t.pendBefore + 1;
            Check("M380R_LIVE_" + tag + "_PENDING_EXPERIENCE_PRESERVED_PLUS_REAL_CARRY",
                pendAfter == expectedPendAfter
                && PendingStillContains(t.pendingBefore, st.PendingExperience),
                "pending=" + t.pendBefore + "->" + pendAfter + " expected=" + expectedPendAfter);

            if (t.role == "stand")
            {
                Check("M380R_LIVE_STAND_UNBOUND_EXACTLY_NOT_REBOUND",
                    t.stand != null && !t.stand.HasDisplayedStatue
                    && !Building_AsfrDisplayStand.TryGetStandForStatue(st, out _),
                    "bound=" + (t.stand != null && t.stand.HasDisplayedStatue));
            }

            Check("M380R_LIVE_" + tag + "_ONE_LEDGER_RECORD",
                custody != null && custody.Ledger != null
                && custody.Ledger.Count(r => r != null && r.statueUid == t.uid) == 1
                && custody.GetRecord(t.uid) != null
                && custody.GetRecord(t.uid).state == AsfrCustodyState.InOffMapCustody
                && custody.GetRecord(t.uid).originalPawnId == t.pawnId,
                "record=" + (custody != null && custody.GetRecord(t.uid) != null));

            // A repeated callback/transfer must be a strict no-op.
            string duplicateReason = string.Empty;
            bool duplicateDepart = custody != null
                && custody.TryDepartToOffMapCustody(st, "DuplicateCallback", out duplicateReason);
            Check("M380R_LIVE_" + tag + "_DUPLICATE_DEPARTURE_NOOP",
                !duplicateDepart && duplicateReason == "AlreadyInCustody"
                && st.ObjectiveHistory.Count == histAfter
                && custody != null && custody.OffMapStatueCount == expectedHeldCount(),
                "duplicateDepart=" + duplicateDepart + " reason=" + duplicateReason
                + " hist=" + st.ObjectiveHistory.Count);

            t.expectedHistCount = histAfter;
            t.expectedPendCount = pendAfter;
        }

        private static int expectedHeldCount()
        {
            return mainTracks.Count(t => t.role == "ground" || t.role == "stand" || t.role == "animal");
        }

        private static void AuditFailureFallbacks(WorldComponent_AsfrCustody custody)
        {
            if (trackFailTransfer != null && trackFailTransfer.statue != null)
            {
                Thing_AsfrLivingStatue st = trackFailTransfer.statue;
                string innerDetail;
                bool inner = InnerPawnMatches(trackFailTransfer, st, out innerDetail);
                Check("M380R_TRANSFER_FAILURE_RESTORES_ORIGINAL_TO_ORIGIN_MAP",
                    trackFailTransfer.carrier != null && !trackFailTransfer.carrier.Spawned
                    && st.Spawned && st.Map == map && !st.Destroyed
                    && inner
                    && (custody == null || !custody.IsInOffMapCustody(trackFailTransfer.uid)),
                    "spawned=" + st.Spawned + " mapSame=" + (st.Map == map)
                    + " " + innerDetail
                    + " inCustody=" + (custody != null && custody.IsInOffMapCustody(trackFailTransfer.uid)));
            }
            else
            {
                Check("M380R_TRANSFER_FAILURE_RESTORES_ORIGINAL_TO_ORIGIN_MAP", false, "setup missing");
            }

            if (trackNoLanding != null && trackNoLanding.statue != null)
            {
                Thing_AsfrLivingStatue st = trackNoLanding.statue;
                string innerDetail;
                bool inner = InnerPawnMatches(trackNoLanding, st, out innerDetail);
                bool stillCarried = trackNoLanding.carrier != null
                    && trackNoLanding.carrier.carryTracker != null
                    && ReferenceEquals(trackNoLanding.carrier.carryTracker.CarriedThing, st);
                Check("M380R_NO_LANDING_CANCELS_EXIT_AND_NEVER_DESTROYS_ORIGINAL",
                    trackNoLanding.carrier != null
                    && !st.Destroyed && st.HasInnerPawn && inner
                    && ((stillCarried && trackNoLanding.carrier.Spawned) || (st.Spawned && st.Map == map))
                    && (custody == null || !custody.IsInOffMapCustody(trackNoLanding.uid)),
                    "carrierSpawned=" + (trackNoLanding.carrier != null && trackNoLanding.carrier.Spawned)
                    + " stillCarried=" + stillCarried + " statueSpawned=" + st.Spawned
                    + " " + innerDetail);
            }
            else
            {
                Check("M380R_NO_LANDING_CANCELS_EXIT_AND_NEVER_DESTROYS_ORIGINAL", false, "setup missing");
            }
        }

        private static void CleanupNoLandingCarrier()
        {
            SetTransitGate(null);
            SetFallbackDropGate(null);
            if (trackNoLanding == null) return;
            Pawn carrier = trackNoLanding.carrier;
            Thing_AsfrLivingStatue st = trackNoLanding.statue;
            if (carrier != null && st != null && carrier.Spawned
                && ReferenceEquals(carrier.carryTracker.CarriedThing, st))
            {
                if (carrier.jobs != null && carrier.CurJob != null)
                {
                    carrier.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                }

                if (ReferenceEquals(carrier.carryTracker.CarriedThing, st))
                {
                    Thing dropped;
                    carrier.carryTracker.TryDropCarriedThing(
                        carrier.Position, ThingPlaceMode.Near, out dropped);
                }
            }

            if (carrier != null && carrier.Spawned && st != null
                && !ReferenceEquals(carrier.carryTracker.CarriedThing, st))
            {
                carrier.Destroy(DestroyMode.Vanish);
            }

            Check("M380R_NO_LANDING_CLEANUP_KEEPS_ORIGINAL_ON_MAP",
                st != null && !st.Destroyed && st.Spawned && st.Map == map && st.HasInnerPawn
                && ReferenceEquals(st.InnerPawn, trackNoLanding.victim),
                "spawned=" + (st != null && st.Spawned) + " destroyed=" + (st != null && st.Destroyed));
        }

        private static void StepWaitKnockdownCarry()
        {
            if (trackKnockdown == null || trackKnockdown.statue == null || raiderKnockdown == null)
            {
                Check("M380R_CTRL_MID_THEFT_KNOCKDOWN_CARRIED", false, "setup missing");
                livePhase = LivePhase.RemainingControlsAndSave;
                phaseTick = Now();
                return;
            }

            if (raiderKnockdown.Spawned
                && raiderKnockdown.carryTracker != null
                && ReferenceEquals(raiderKnockdown.carryTracker.CarriedThing, trackKnockdown.statue))
            {
                knockdownSawCarry = true;
                raiderKnockdown.health.AddHediff(HediffDefOf.Anesthetic);
                phaseTick = Now();
                livePhase = LivePhase.WaitKnockdownDrop;
                return;
            }

            if (Now() - phaseTick > 2000)
            {
                Check("M380R_CTRL_MID_THEFT_KNOCKDOWN_CARRIED", false, "timeout");
                phaseTick = Now();
                livePhase = LivePhase.RemainingControlsAndSave;
            }
        }

        private static void StepWaitKnockdownDrop()
        {
            bool dropped = trackKnockdown != null && trackKnockdown.statue != null
                && trackKnockdown.statue.Spawned
                && !ReferenceEquals(raiderKnockdown.carryTracker.CarriedThing, trackKnockdown.statue);
            if (!dropped && Now() - phaseTick < 600) return;
            if (!dropped && Now() - phaseTick >= 600)
            {
                Check("M380R_CTRL_MID_THEFT_KNOCKDOWN_DROPPED", false, "timeout");
            }

            phaseTick = Now();
            livePhase = LivePhase.RemainingControlsAndSave;
        }

        private static void StepRemainingControlsAndSave()
        {
            if (Now() - phaseTick < 8) return;
            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;

            // ---- Mid-theft knockdown preserved the same thing on the ground, not custody. ----
            if (trackKnockdown != null && trackKnockdown.statue != null)
            {
                Thing_AsfrLivingStatue st = trackKnockdown.statue;
                string innerDetail;
                bool inner = InnerPawnMatches(trackKnockdown, st, out innerDetail);
                Check("M380R_CTRL_MID_THEFT_KNOCKDOWN_INTACT_ON_MAP",
                    knockdownSawCarry && st.Spawned && st.Map == map
                    && MetadataMatches(trackKnockdown, st) && inner
                    && custody != null && !custody.IsInOffMapCustody(trackKnockdown.uid)
                    && st.ObjectiveHistory.Count >= trackKnockdown.histBefore
                    && st.PendingExperience.TotalCount >= trackKnockdown.pendBefore,
                    "sawCarry=" + knockdownSawCarry + " spawned=" + st.Spawned + " " + innerDetail
                    + " hist=" + st.ObjectiveHistory.Count + " pend=" + st.PendingExperience.TotalCount);
            }
            else
            {
                Check("M380R_CTRL_MID_THEFT_KNOCKDOWN_INTACT_ON_MAP", false, "setup missing");
            }

            // ---- Friendly pickup/drop is never custody and stays intact. ----
            IntVec3 friendlyCell = eastZoneOrigin + new IntVec3(4, 0, 0);
            Pawn pFriendly = SpawnAdultColonist(map, friendlyCell, "友搬38R");
            Thing_AsfrLivingStatue stFriendly = MaterializeCleanStatue(
                pFriendly, "MEASFR_Gold", friendlyCell);
            bool friendlySetupOk = stFriendly != null && stFriendly.Spawned
                && stFriendly.OriginalPawnId == pFriendly.thingIDNumber
                && !string.IsNullOrEmpty(stFriendly.StatueUid);
            bool friendlyPicked = friendlySetupOk
                && colonist.carryTracker.TryStartCarry(stFriendly, 1, false) == 1;
            bool friendlyInCustodyWhileCarried = stFriendly != null
                && custody != null && custody.IsInOffMapCustody(stFriendly.StatueUid);
            Thing friendlyDropped = null;
            bool friendlyDroppedOk = friendlyPicked
                && colonist.carryTracker.TryDropCarriedThing(
                    colonist.Position, ThingPlaceMode.Near, out friendlyDropped);
            Check("M380R_CTRL_FRIENDLY_CARRY_AND_DROP_INTACT_NOT_CUSTODY",
                friendlySetupOk && friendlyPicked && friendlyDroppedOk && ReferenceEquals(friendlyDropped, stFriendly)
                && stFriendly.Spawned && !stFriendly.Destroyed
                && ReferenceEquals(stFriendly.InnerPawn, pFriendly)
                && !friendlyInCustodyWhileCarried
                && (custody == null || !custody.IsInOffMapCustody(stFriendly.StatueUid)),
                (friendlySetupOk ? "" : "BLOCKED setupFailed cell=" + friendlyCell + " ")
                + "picked=" + friendlyPicked + " dropped=" + friendlyDroppedOk
                + " custodyWhileCarried=" + friendlyInCustodyWhileCarried);

            // ---- Friendly real caravan keeps the statue in caravan inventory, not custody. ----
            Pawn pCarrierPawn = colonistCaravan;
            IntVec3 caravanStatueCell = eastZoneOrigin + new IntVec3(4, 0, -2);
            pCaravan = SpawnAdultColonist(map, caravanStatueCell, "远行金38R");
            stCaravan = MaterializeCleanStatue(
                pCaravan, "MEASFR_Gold", caravanStatueCell);
            uidCaravan = stCaravan != null ? stCaravan.StatueUid : string.Empty;
            bool caravanSetupOk = stCaravan != null && stCaravan.Spawned
                && stCaravan.OriginalPawnId == pCaravan.thingIDNumber
                && !string.IsNullOrEmpty(uidCaravan);
            if (caravanSetupOk) stCaravan.RecordObjectiveEvent("M380R_CaravanMilestone", "观察员C", "East");
            bool addedInv = false;
            Caravan caravan = null;
            if (caravanSetupOk)
            {
                stCaravan.DeSpawn(DestroyMode.Vanish);
                addedInv = pCarrierPawn.inventory.innerContainer.TryAdd(stCaravan, false);
                caravan = CaravanMaker.MakeCaravan(
                    new List<Pawn> { pCarrierPawn }, Faction.OfPlayer, map.Tile, true);
            }
            bool caravanHas = caravan != null
                && CaravanInventoryUtility.AllInventoryItems(caravan).Contains(stCaravan);
            Check("M380R_CTRL_FRIENDLY_CARAVAN_PRESERVES_STATUE_NOT_CUSTODY",
                caravanSetupOk && addedInv && caravanHas && stCaravan != null && !stCaravan.Destroyed
                && ReferenceEquals(stCaravan.InnerPawn, pCaravan) && !pCaravan.Dead
                && (custody == null || !custody.IsInOffMapCustody(uidCaravan)),
                (caravanSetupOk ? "" : "BLOCKED setupFailed cell=" + caravanStatueCell + " ")
                + "addedInv=" + addedInv + " inCaravan=" + caravanHas
                + " destroyed=" + (stCaravan != null && stCaravan.Destroyed));

            // ---- Formal Tantrum exclusion, ordinary table positive control. ----
            ThingDef tableDef = DefDatabase<ThingDef>.GetNamedSilentFail("Table1x2c");
            Thing ctrlTable = null;
            IntVec3 tableCell = colonist.Position + new IntVec3(2, 0, 0);
            if (tableDef != null && IsCellPreparedAndReachable(map, tableCell))
            {
                ctrlTable = ThingMaker.MakeThing(tableDef, ThingDefOf.WoodLog);
                ctrlTable.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(ctrlTable, tableCell, map);
            }

            if (stLowGround != null) stLowGround.Position = colonist.Position + new IntVec3(-2, 0, 0);
            if (trackKnockdown != null && trackKnockdown.statue != null)
            {
                trackKnockdown.statue.Position = colonist.Position + new IntVec3(0, 0, 2);
            }

            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
            bool colonistRegionOk = colonist.Position.GetRegion(map, RegionType.Set_Passable) != null;
            bool canSmashLow = stLowGround != null
                && TantrumMentalStateUtility.CanSmash(colonist, stLowGround, true);
            bool canSmashGold = trackKnockdown != null && trackKnockdown.statue != null
                && TantrumMentalStateUtility.CanSmash(colonist, trackKnockdown.statue, true);
            bool canSmashTable = ctrlTable != null
                && TantrumMentalStateUtility.CanSmash(colonist, ctrlTable, false);
            List<Thing> smashables = new List<Thing>();
            TantrumMentalStateUtility.GetSmashableThingsNear(
                colonist, colonist.Position, smashables);
            bool lowInList = stLowGround != null && smashables.Contains(stLowGround);
            bool goldInList = trackKnockdown != null && trackKnockdown.statue != null
                && smashables.Contains(trackKnockdown.statue);
            bool tableInList = ctrlTable != null && smashables.Contains(ctrlTable);
            Info("M380R_TANTRUM_AUDIT",
                "colonistPos=" + colonist.Position + " colonistRegionOk=" + colonistRegionOk
                + " tablePos=" + (ctrlTable != null ? ctrlTable.Position.ToString() : "null")
                + " canSmashLow=" + canSmashLow + " canSmashGold=" + canSmashGold
                + " canSmashTable=" + canSmashTable
                + " lowInList=" + lowInList + " goldInList=" + goldInList
                + " tableInList=" + tableInList + " candidates=" + smashables.Count);
            Check("M380R_FORMAL_TANTRUM_EXCLUDES_LIVING_STATUES_KEEPS_TABLE",
                colonistRegionOk && !canSmashLow && !canSmashGold && !lowInList && !goldInList
                && canSmashTable && tableInList && smashables.Count > 0,
                "low=" + canSmashLow + " gold=" + canSmashGold
                + " table=" + canSmashTable + " tableListed=" + tableInList
                + " candidates=" + smashables.Count);

            // ---- Not globally damage-immune: ordinary non-Vanish damage still lands. ----
            if (trackKnockdown != null && trackKnockdown.statue != null)
            {
                Thing_AsfrLivingStatue st = trackKnockdown.statue;
                int hpBefore = st.HitPoints;
                st.TakeDamage(new DamageInfo(DamageDefOf.Cut, 5f, 0f, -1f, null, null));
                Check("M380R_ACCIDENT_PATH_DAMAGE_NOT_GLOBALLY_BLOCKED",
                    st.HitPoints < hpBefore && !st.Destroyed && st.HasInnerPawn
                    && ReferenceEquals(st.InnerPawn, trackKnockdown.victim),
                    "hp=" + hpBefore + "->" + st.HitPoints + " destroyed=" + st.Destroyed);
            }

            // ---- Old lost-shell negative control: no fabricated shell, no deferred warning loop. ----
            SetupOldLostShellControl();

            if (orphanSetupDone)
            {
                Check("M380R_OLD_LOST_SHELL_NO_FAKE_SHELL_OR_WARNING_LOOP",
                    deferredWarningCount == 0
                    && Find.WorldPawns != null && Find.WorldPawns.Contains(pOrphan)
                    && pOrphan != null && !pOrphan.Dead
                    && CountShellsForPawnId(orphanPawnId) == 0
                    && (custody == null || !custody.IsInOffMapCustody(orphanUid)),
                    "deferredWarnings=" + deferredWarningCount
                    + " worldPawn=" + (pOrphan != null && Find.WorldPawns.Contains(pOrphan))
                    + " shells=" + CountShellsForPawnId(orphanPawnId));
            }

            // ---- Marker + save for COLD1. ----
            try
            {
                GameDataSaveLoader.SaveGame(SaveStolen);
                WriteTracks(
                    Path.Combine(GenFilePaths.SaveDataFolderPath, StolenMarker),
                    mainTracks.Where(t => t.role == "ground" || t.role == "stand" || t.role == "animal").ToList());
                File.AppendAllText(
                    Path.Combine(GenFilePaths.SaveDataFolderPath, StolenMarker),
                    "ORPHAN|" + orphanPawnId.ToString(CultureInfo.InvariantCulture)
                    + "|" + orphanUid + "|" + orphanThingID + Environment.NewLine,
                    new UTF8Encoding(false));
                Check("M380R_STOLEN_SAVE_WRITTEN",
                    File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveStolen + ".rws"))
                    && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, StolenMarker)));
            }
            catch (Exception ex)
            {
                Check("M380R_STOLEN_SAVE_WRITTEN", false, ex.GetType().Name + ": " + ex.Message);
            }

            FinishLive();
        }

        private static void SetupOldLostShellControl()
        {
            if (orphanSetupDone) return;
            IntVec3 orphanCell = eastZoneOrigin + new IntVec3(-2, 0, 7);
            Pawn p = SpawnAdultColonist(map, orphanCell, "旧壳孤儿38R");
            Thing_AsfrLivingStatue st = MaterializeCleanStatue(
                p, "MEASFR_Gold", orphanCell);
            if (st == null || p == null || p.thingIDNumber < 0 || string.IsNullOrEmpty(st.StatueUid))
            {
                TerrainDef terr = orphanCell.InBounds(map) ? orphanCell.GetTerrain(map) : null;
                Check("M380R_OLD_LOST_SHELL_SETUP", false,
                    "BLOCKED cell=" + orphanCell
                    + " terrain=" + (terr != null ? terr.defName : "null")
                    + " standable=" + (orphanCell.InBounds(map) && orphanCell.Standable(map))
                    + " stNull=" + (st == null)
                    + " pawnId=" + (p != null ? p.thingIDNumber : -1));
                return;
            }

            orphanPawnId = p.thingIDNumber;
            orphanUid = st.StatueUid;
            orphanThingID = st.ThingID;
            pOrphan = p;
            st.Destroy(DestroyMode.Vanish); // exactly reproduces the old defect state in this isolated save
            orphanSetupDone = true;
            long before = deferredWarningCount;
            int pendingBefore = PendingMaterializationCount();
            GameComponent_AsfrMigration.RequestMaterialization(p);
            Thing_AsfrLivingStatue fabricated;
            bool direct = GameComponent_AsfrMigration.TryMaterializePawn(p, out fabricated);
            Check("M380R_OLD_LOST_SHELL_REQUEST_IS_NOOP",
                Find.WorldPawns != null && Find.WorldPawns.Contains(p)
                && !p.Dead && direct == false && fabricated == null
                && PendingMaterializationCount() == pendingBefore
                && deferredWarningCount == before,
                "orphanPawnId=" + orphanPawnId + " direct=" + direct
                + " pending=" + pendingBefore + "->" + PendingMaterializationCount()
                + " warnings=" + (deferredWarningCount - before));
        }

        private static void FinishLive()
        {
            if (finished) return;
            finished = true;
            livePhase = LivePhase.Done;
            Log.Message(Prefix + "SUMMARY mode=M380R-Live total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndM380RLive();
        }

        // ==================== CROSS-PROCESS MARKER HELPERS ====================

        private static void WriteTracks(string markerPath, List<ArtifactTrack> tracks)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("M380R_TRACKS_V1");
            CultureInfo inv = CultureInfo.InvariantCulture;
            for (int i = 0; i < tracks.Count; i++)
            {
                ArtifactTrack t = tracks[i];
                sb.AppendLine(string.Join("|", new[]
                {
                    t.role,
                    t.uid,
                    t.thingID,
                    t.statueThingNumber.ToString(inv),
                    t.pawnId.ToString(inv),
                    t.material,
                    t.bodySize.ToString("R", inv),
                    t.raceBase.ToString("R", inv),
                    t.lifeFactor.ToString("R", inv),
                    t.raceDef ?? string.Empty,
                    t.kindDef ?? string.Empty,
                    t.lifeStageDef ?? string.Empty,
                    t.source ?? string.Empty,
                    t.version.ToString(inv),
                    t.isAnimal ? "1" : "0",
                    t.expectedHistCount.ToString(inv),
                    t.expectedPendCount.ToString(inv),
                    t.originCell.x.ToString(inv),
                    t.originCell.y.ToString(inv),
                    t.originCell.z.ToString(inv)
                }));
            }

            File.WriteAllText(markerPath, sb.ToString(), new UTF8Encoding(false));
        }

        private static List<ArtifactTrack> ReadTracks(string markerPath, out int orphanId, out string orphanUidOut, out string orphanThingIdOut)
        {
            orphanId = -1;
            orphanUidOut = string.Empty;
            orphanThingIdOut = string.Empty;
            List<ArtifactTrack> tracks = new List<ArtifactTrack>();
            CultureInfo inv = CultureInfo.InvariantCulture;
            string[] lines = File.ReadAllLines(markerPath, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line) || line == "M380R_TRACKS_V1") continue;
                if (line.StartsWith("ORPHAN|", StringComparison.Ordinal))
                {
                    string[] o = line.Split('|');
                    if (o.Length >= 4) orphanId = int.Parse(o[1], inv);
                    if (o.Length >= 4) orphanUidOut = o[2];
                    if (o.Length >= 4) orphanThingIdOut = o[3];
                    continue;
                }

                string[] p = line.Split('|');
                if (p.Length < 20) continue;
                tracks.Add(new ArtifactTrack
                {
                    role = p[0],
                    uid = p[1],
                    thingID = p[2],
                    statueThingNumber = int.Parse(p[3], inv),
                    pawnId = int.Parse(p[4], inv),
                    material = p[5],
                    bodySize = float.Parse(p[6], NumberStyles.Float, inv),
                    raceBase = float.Parse(p[7], NumberStyles.Float, inv),
                    lifeFactor = float.Parse(p[8], NumberStyles.Float, inv),
                    raceDef = p[9],
                    kindDef = p[10],
                    lifeStageDef = p[11],
                    source = p[12],
                    version = int.Parse(p[13], inv),
                    isAnimal = p[14] == "1",
                    expectedHistCount = int.Parse(p[15], inv),
                    expectedPendCount = int.Parse(p[16], inv),
                    originCell = new IntVec3(
                        int.Parse(p[17], inv),
                        int.Parse(p[18], inv),
                        int.Parse(p[19], inv))
                });
            }

            return tracks;
        }

        // ==================== COLD1: CUSTODY RELOAD + RETURN ====================

        public static void OnLoadedReload1()
        {
            started = true;
            finished = false;
            pass = 0;
            fail = 0;
            reloadLoaded = true;
            stageStartTick = Now();
            deferredWarningCount = 0;
            HookLogs();
            try
            {
                reloadTracks.Clear();
                reloadTracks.AddRange(ReadTracks(
                    Path.Combine(GenFilePaths.SaveDataFolderPath, StolenMarker),
                    out orphanPawnId, out orphanUid, out orphanThingID));
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL COLD1_MARKER_EXCEPTION | " + ex.GetType().Name + ": " + ex.Message);
            }

            Log.Message(Prefix + "START mode=M380R-Cold1 tracks=" + reloadTracks.Count
                + " orphanPawnId=" + orphanPawnId);
        }

        public static void UpdateReload1()
        {
            if (started && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void TickReload1()
        {
            if (!started || finished || !reloadLoaded) return;
            if (Now() - stageStartTick < 20) return;
            try
            {
                WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
                Check("M380R_COLD1_CUSTODY_COUNT",
                    custody != null && custody.OffMapStatueCount == reloadTracks.Count
                    && reloadTracks.Count == 3,
                    "held=" + (custody != null ? custody.OffMapStatueCount : -1)
                    + " expected=" + reloadTracks.Count);

                for (int i = 0; i < reloadTracks.Count; i++)
                {
                    ArtifactTrack t = reloadTracks[i];
                    string tag = t.role.ToUpperInvariant();
                    Thing_AsfrLivingStatue st = custody != null ? custody.FindHeldStatue(t.uid) : null;
                    string innerDetail;
                    bool inner = InnerPawnMatches(t, st, out innerDetail);
                    bool held = st != null && ReferenceEquals(st.ParentHolder, custody)
                        && !st.Spawned && MapCopyCount(t.uid) == 0;
                    Check("M380R_COLD1_" + tag + "_EXACT_ORIGINAL_HELD",
                        MetadataMatches(t, st) && inner && held
                        && st.ObjectiveHistory.Count == t.expectedHistCount
                        && st.PendingExperience.TotalCount == t.expectedPendCount
                        && st.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_OffMapDepart") == 1
                        && st.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_Carried") == 1
                        && st.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_OffMapReturn") == 0
                        && Find.WorldPawns != null && !Find.WorldPawns.Contains(st.InnerPawn),
                        "metadata=" + MetadataMatches(t, st) + " " + innerDetail
                        + " hist=" + (st != null ? st.ObjectiveHistory.Count : -1) + "/" + t.expectedHistCount
                        + " pend=" + (st != null ? st.PendingExperience.TotalCount : -1) + "/" + t.expectedPendCount);
                }

                Check("M380R_COLD1_OLD_LOST_SHELL_STILL_NO_FAKE_HISTORY",
                    orphanPawnId >= 0
                    && Find.WorldPawns != null
                    && Find.WorldPawns.AllPawnsAliveOrDead.Any(p => p != null && p.thingIDNumber == orphanPawnId && !p.Dead)
                    && CountShellsForPawnId(orphanPawnId) == 0
                    && (custody == null || !custody.IsInOffMapCustody(orphanUid)),
                    "orphanPawnId=" + orphanPawnId + " shells=" + CountShellsForPawnId(orphanPawnId));
                Check("M380R_COLD1_NO_DEFERRED_MATERIALIZATION_WARNING", deferredWarningCount == 0,
                    "warnings=" + deferredWarningCount);

                // Return the exact held shells. Each must be one-time and leave no duplicate.
                Map home = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                Check("M380R_COLD1_RETURN_MAP_AVAILABLE", home != null);
                if (home != null && custody != null)
                {
                    for (int i = 0; i < reloadTracks.Count; i++)
                    {
                        ArtifactTrack t = reloadTracks[i];
                        string tag = t.role.ToUpperInvariant();
                        Thing_AsfrLivingStatue heldBefore = custody.FindHeldStatue(t.uid);
                        int histBefore = heldBefore != null ? heldBefore.ObjectiveHistory.Count : -1;
                        int pendBefore = heldBefore != null ? heldBefore.PendingExperience.TotalCount : -1;
                        Thing_AsfrLivingStatue returned;
                        string reason;
                        bool ret = custody.TryReturnFromOffMapCustody(
                            t.uid, home, t.originCell, out returned, out reason);
                        string innerDetail;
                        bool inner = InnerPawnMatches(t, returned, out innerDetail);
                        Check("M380R_COLD1_" + tag + "_RETURNED_ONCE_EXACT_ORIGINAL",
                            ret && ReferenceEquals(returned, heldBefore)
                            && returned != null && returned.Spawned && returned.Map == home
                            && MetadataMatches(t, returned) && inner
                            && !custody.IsInOffMapCustody(t.uid)
                            && custody.GetRecord(t.uid) != null
                            && custody.GetRecord(t.uid).state == AsfrCustodyState.Returned
                            && returned.ObjectiveHistory.Count == histBefore + 1
                            && returned.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_OffMapReturn") == 1
                            && returned.PendingExperience.TotalCount == pendBefore
                            && Find.WorldPawns != null && !Find.WorldPawns.Contains(returned.InnerPawn),
                            "ret=" + ret + " reason=" + reason + " spawned=" + (returned != null && returned.Spawned)
                            + " " + innerDetail
                            + " hist=" + (returned != null ? returned.ObjectiveHistory.Count : -1)
                            + " pend=" + (returned != null ? returned.PendingExperience.TotalCount : -1));

                        t.expectedHistCount = returned != null ? returned.ObjectiveHistory.Count : t.expectedHistCount;
                        t.expectedPendCount = returned != null ? returned.PendingExperience.TotalCount : t.expectedPendCount;
                        if (returned != null)
                        {
                            string retInspect = returned.GetInspectString() ?? string.Empty;
                            string departPhrase = MindExpansionText.T("MEASFR_StatueEvt_OffMapDepart");
                            string returnPhrase = MindExpansionText.T("MEASFR_StatueEvt_OffMapReturn");
                            string auditDetail;
                            bool auditOk = AuditReturnedInspectText(retInspect, returned.StatueUid, departPhrase, returnPhrase, out auditDetail);
                            Info("M380R_RETURNED_INSPECT_AUDIT",
                                "role=" + tag + " " + auditDetail
                                + " text=[" + retInspect.Replace("\n", " | ") + "]");
                            Check("M380R_R6_RETURNED_INSPECT_AUDIT_" + tag, auditOk, auditDetail);
                            if (i == 0)
                            {
                                string strippedText = !string.IsNullOrEmpty(returnPhrase)
                                    ? retInspect.Replace(returnPhrase, string.Empty)
                                    : string.Empty;
                                string negDetail;
                                bool negOk = !AuditReturnedInspectText(strippedText, returned.StatueUid, departPhrase, returnPhrase, out negDetail);
                                Check("M380R_R6_RETURNED_INSPECT_AUDIT_NEGATIVE_MISSING_RETURN",
                                    negOk, "strippedRole=" + tag + " " + negDetail);
                            }
                        }

                        Thing_AsfrLivingStatue dupOut = null;
                        string dupReason = string.Empty;
                        int histAfterReturn = returned != null ? returned.ObjectiveHistory.Count : -1;
                        bool duplicate = custody.TryReturnFromOffMapCustody(
                            t.uid, home, t.originCell, out dupOut, out dupReason);
                        Check("M380R_COLD1_" + tag + "_DUPLICATE_RETURN_NOOP",
                            !duplicate && dupOut == null
                            && dupReason == "AlreadyReturnedOrNotFound"
                            && returned != null && returned.ObjectiveHistory.Count == histAfterReturn
                            && MapCopyCount(t.uid) == 1
                            && custody.Ledger.Count(r => r != null && r.statueUid == t.uid) == 1,
                            "duplicate=" + duplicate + " reason=" + dupReason
                            + " copies=" + MapCopyCount(t.uid));
                    }
                }

                Check("M380R_COLD1_ALL_RETURNED_EMPTY_CUSTODY",
                    custody != null && custody.OffMapStatueCount == 0,
                    "held=" + (custody != null ? custody.OffMapStatueCount : -1));

                try
                {
                    GameDataSaveLoader.SaveGame(SaveReturned);
                    string returnedMarkerPath = Path.Combine(GenFilePaths.SaveDataFolderPath, ReturnedMarker);
                    WriteTracks(returnedMarkerPath, reloadTracks);
                    File.AppendAllText(
                        returnedMarkerPath,
                        "ORPHAN|" + orphanPawnId.ToString(CultureInfo.InvariantCulture)
                        + "|" + orphanUid + "|" + orphanThingID + Environment.NewLine,
                        new UTF8Encoding(false));
                    Check("M380R_RETURNED_SAVE_WRITTEN",
                        File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", SaveReturned + ".rws"))
                        && File.Exists(Path.Combine(GenFilePaths.SaveDataFolderPath, ReturnedMarker)));
                }
                catch (Exception ex)
                {
                    Check("M380R_RETURNED_SAVE_WRITTEN", false, ex.GetType().Name + ": " + ex.Message);
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL COLD1_EXCEPTION | " + ex.GetType().Name + ": " + ex.Message
                    + "\n" + ex.StackTrace);
            }
            finally
            {
                FinishReload1();
            }
        }

        private static void FinishReload1()
        {
            if (finished) return;
            finished = true;
            Log.Message(Prefix + "SUMMARY mode=M380R-Cold1 total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndM380RReload1();
        }

        private static int CountSubstringOccurrences(string text, string sub)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(sub)) return 0;
            int count = 0;
            int idx = 0;
            while ((idx = text.IndexOf(sub, idx, StringComparison.Ordinal)) >= 0)
            {
                count++;
                idx += sub.Length;
            }
            return count;
        }

        private static bool AuditReturnedInspectText(
            string fullText,
            string statueUid,
            string departPhrase,
            string returnPhrase,
            out string detail)
        {
            bool uidInField = !string.IsNullOrEmpty(statueUid) && statueUid.StartsWith("MEASFR-ST-", StringComparison.Ordinal);
            bool uidLeaked = !string.IsNullOrEmpty(fullText) && fullText.Contains("MEASFR-ST-");
            bool phrasesValid = !string.IsNullOrEmpty(departPhrase)
                && !string.IsNullOrEmpty(returnPhrase)
                && !string.Equals(departPhrase, returnPhrase, StringComparison.Ordinal);
            int departCount = phrasesValid ? CountSubstringOccurrences(fullText, departPhrase) : 0;
            int returnCount = phrasesValid ? CountSubstringOccurrences(fullText, returnPhrase) : 0;
            int departIdx = phrasesValid && !string.IsNullOrEmpty(fullText) ? fullText.IndexOf(departPhrase, StringComparison.Ordinal) : -1;
            int returnIdx = phrasesValid && !string.IsNullOrEmpty(fullText) ? fullText.IndexOf(returnPhrase, StringComparison.Ordinal) : -1;
            bool orderOk = departIdx >= 0 && returnIdx > departIdx;
            bool ok = uidInField && !uidLeaked && phrasesValid && departCount == 1 && returnCount == 1 && orderOk;
            detail = "uidPresentInField=" + uidInField
                + " uidLeakedInInspect=" + uidLeaked
                + " phrasesDistinct=" + phrasesValid
                + " departCount=" + departCount
                + " returnCount=" + returnCount
                + " orderOk=" + orderOk;
            return ok;
        }

        // ==================== COLD2: RETURNED RELOAD + ANTI-DUPLICATION ====================

        public static void OnLoadedReload2()
        {
            started = true;
            finished = false;
            pass = 0;
            fail = 0;
            reloadLoaded = true;
            stageStartTick = Now();
            deferredWarningCount = 0;
            HookLogs();
            try
            {
                reloadTracks.Clear();
                reloadTracks.AddRange(ReadTracks(
                    Path.Combine(GenFilePaths.SaveDataFolderPath, ReturnedMarker),
                    out orphanPawnId, out orphanUid, out orphanThingID));
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL COLD2_MARKER_EXCEPTION | " + ex.GetType().Name + ": " + ex.Message);
            }

            Log.Message(Prefix + "START mode=M380R-Cold2 tracks=" + reloadTracks.Count);
        }

        public static void UpdateReload2()
        {
            if (started && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void TickReload2()
        {
            if (!started || finished || !reloadLoaded) return;
            if (Now() - stageStartTick < 20) return;
            try
            {
                WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
                Map home = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                Check("M380R_COLD2_RETURNED_COUNT_AND_EMPTY_CUSTODY",
                    custody != null && home != null
                    && custody.OffMapStatueCount == 0
                    && reloadTracks.Count == 3, "held=" + (custody != null ? custody.OffMapStatueCount : -1));

                for (int i = 0; i < reloadTracks.Count; i++)
                {
                    ArtifactTrack t = reloadTracks[i];
                    string tag = t.role.ToUpperInvariant();
                    Thing_AsfrLivingStatue st = FindMapStatue(t.uid);
                    string innerDetail;
                    bool inner = InnerPawnMatches(t, st, out innerDetail);
                    Check("M380R_COLD2_" + tag + "_ONE_EXACT_RETURNED_ORIGINAL",
                        st != null && st.Spawned && st.Map == home
                        && MetadataMatches(t, st) && inner
                        && MapCopyCount(t.uid) == 1
                        && CountShellsForPawnId(t.pawnId) == 1
                        && st.ObjectiveHistory.Count == t.expectedHistCount
                        && st.PendingExperience.TotalCount == t.expectedPendCount
                        && st.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_Carried") == 1
                        && st.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_OffMapDepart") == 1
                        && st.ObjectiveHistory.Count(e => e.eventKey == "MEASFR_StatueEvt_OffMapReturn") == 1
                        && Find.WorldPawns != null && !Find.WorldPawns.Contains(st.InnerPawn),
                        "spawned=" + (st != null && st.Spawned) + " " + innerDetail
                        + " copies=" + MapCopyCount(t.uid) + " shells=" + CountShellsForPawnId(t.pawnId)
                        + " hist=" + (st != null ? st.ObjectiveHistory.Count : -1) + "/" + t.expectedHistCount
                        + " pend=" + (st != null ? st.PendingExperience.TotalCount : -1) + "/" + t.expectedPendCount);

                    Thing_AsfrLivingStatue dupOut = null;
                    string dupReason = string.Empty;
                    int histBefore = st != null ? st.ObjectiveHistory.Count : -1;
                    bool dup = custody != null
                        && custody.TryReturnFromOffMapCustody(t.uid, home, t.originCell, out dupOut, out dupReason);
                    Check("M380R_COLD2_" + tag + "_RETURN_REENTRY_NO_DUPLICATE",
                        !dup && dupOut == null && dupReason == "AlreadyReturnedOrNotFound"
                        && st != null && st.ObjectiveHistory.Count == histBefore
                        && MapCopyCount(t.uid) == 1 && CountShellsForPawnId(t.pawnId) == 1
                        && custody != null
                        && custody.GetRecord(t.uid) != null
                        && custody.GetRecord(t.uid).state == AsfrCustodyState.Returned,
                        "dup=" + dup + " reason=" + dupReason + " copies=" + MapCopyCount(t.uid));
                }

                Check("M380R_COLD2_NO_DEFERRED_MATERIALIZATION_WARNING", deferredWarningCount == 0,
                    "warnings=" + deferredWarningCount);
                Check("M380R_COLD2_OLD_LOST_SHELL_STILL_ABSENT",
                    orphanPawnId >= 0 && CountShellsForPawnId(orphanPawnId) == 0
                    && (custody == null || !custody.IsInOffMapCustody(orphanUid)),
                    "orphanPawnId=" + orphanPawnId + " shells=" + CountShellsForPawnId(orphanPawnId));
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Prefix + "CHECK FAIL COLD2_EXCEPTION | " + ex.GetType().Name + ": " + ex.Message
                    + "\n" + ex.StackTrace);
            }
            finally
            {
                FinishReload2();
            }
        }

        private static void FinishReload2()
        {
            if (finished) return;
            finished = true;
            Log.Message(Prefix + "SUMMARY mode=M380R-Cold2 total=" + (pass + fail) + " ok=" + pass + " fail=" + fail);
            Log.Message(Prefix + (fail == 0 ? "RESULT=PASS" : "RESULT=FAIL"));
            SmokeRunner.EndM380RReload2();
        }
    }
}
