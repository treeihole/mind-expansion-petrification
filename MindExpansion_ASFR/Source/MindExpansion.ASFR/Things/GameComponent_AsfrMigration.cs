using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Coordinates safe deferred materialization of 100% fully sealed Pawns into
    /// reversible Thing_AsfrLivingStatue entities (never mutating Pawns inside HediffSet
    /// iteration), hosts a persistent IThingHolder recovery/custody container so double
    /// failures (placement fail + drop-back fail) NEVER destroy a Pawn and survive
    /// save/reload for safe retry, and handles one-time legacy save migration.
    /// </summary>
    public class GameComponent_AsfrMigration : GameComponent, IThingHolder
    {
        private readonly List<Pawn> pendingMaterializations = new List<Pawn>();
        private ThingOwner<Thing> recoveryCustody;
        private bool pendingLegacySealedScan;

        /// <summary>
        /// Guards a Pawn ID against immediate re-materialization during the atomic
        /// TryReleasePawn -> BeginAntidoteRecovery transition.
        /// </summary>
        internal static int SuppressMaterializationForPawnId = -1;

        /// <summary>
        /// Optional failure-injection hooks for isolated QA verification (always null in play).
        /// </summary>
        internal static Func<Thing_AsfrLivingStatue, Map, IntVec3, bool> PlacementGateHook { get; set; }
        internal static Func<Thing_AsfrLivingStatue, bool> RollbackDropGateHook { get; set; }

        public GameComponent_AsfrMigration(Game game)
            : base()
        {
            recoveryCustody = new ThingOwner<Thing>(this, false, LookMode.Deep);
            recoveryCustody.dontTickContents = true;
        }

        public IThingHolder ParentHolder
        {
            get { return null; }
        }

        public ThingOwner GetDirectlyHeldThings()
        {
            return recoveryCustody;
        }

        public void GetChildHolders(List<IThingHolder> outChildren)
        {
            ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings());
        }

        public IReadOnlyList<Thing> RecoveryCustodyThings
        {
            get { return recoveryCustody != null ? (IReadOnlyList<Thing>)recoveryCustody.InnerListForReading : new List<Thing>(); }
        }

        public static GameComponent_AsfrMigration Current
        {
            get
            {
                return Verse.Current.Game != null
                    ? Verse.Current.Game.GetComponent<GameComponent_AsfrMigration>()
                    : null;
            }
        }

        public static void RequestMaterialization(Pawn pawn)
        {
            if (pawn == null
                || pawn.Dead
                || pawn.Destroyed
                || pawn.thingIDNumber == SuppressMaterializationForPawnId)
            {
                return;
            }

            // Root cause of the old stolen-shell warning loop: a bare fully sealed Pawn in
            // WorldPawns (or any other owner chain with no map destination) was re-queued every
            // tick. It has no place to materialize yet; wait for a real site instead of spamming.
            if (!HasImmediateMaterializationSite(pawn))
            {
                return;
            }

            GameComponent_AsfrMigration comp = Current;
            if (comp != null && !comp.pendingMaterializations.Contains(pawn))
            {
                comp.pendingMaterializations.Add(pawn);
            }
        }

        private static bool HasImmediateMaterializationSite(Pawn pawn)
        {
            if (pawn == null)
            {
                return false;
            }

            bool spawnedOnMap = pawn.Spawned && pawn.Map != null;
            Pawn_CarryTracker tracker = pawn.ParentHolder as Pawn_CarryTracker;
            bool carriedBySpawnedPawn = tracker != null
                && tracker.pawn != null
                && tracker.pawn.Spawned
                && tracker.pawn.Map != null;
            if (spawnedOnMap || carriedBySpawnedPawn)
            {
                return AsfrM380RPolicy.HasViableMaterializationSite(
                    spawnedOnMap, carriedBySpawnedPawn, false);
            }

            // Off-map world pawns have no map cell. Do not even inspect display stands for them.
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(pawn))
            {
                return false;
            }

            Building_AsfrDisplayStand stand;
            bool onSpawnedDisplayStand = Building_AsfrDisplayStand.TryGetStandForPawn(pawn, out stand)
                && stand != null
                && stand.Spawned
                && stand.Map != null;
            return AsfrM380RPolicy.HasViableMaterializationSite(
                false, false, onSpawnedDisplayStand);
        }

        public bool TryStoreInRecoveryCustody(Thing_AsfrLivingStatue statue)
        {
            if (statue == null || statue.Destroyed || !statue.HasInnerPawn || recoveryCustody == null)
            {
                return false;
            }

            if (recoveryCustody.Contains(statue))
            {
                return true;
            }

            bool added;
            if (statue.Spawned)
            {
                statue.DeSpawn(DestroyMode.Vanish);
                added = recoveryCustody.TryAdd(statue, false);
            }
            else if (statue.holdingOwner != null)
            {
                added = statue.holdingOwner.TryTransferToContainer(statue, recoveryCustody, 1, false) > 0;
            }
            else
            {
                added = recoveryCustody.TryAdd(statue, false);
            }

            if (added)
            {
                recoveryCustody.dontTickContents = true;
                statue.RecordObjectiveEvent("MEASFR_StatueEvt_RecoveryCustody", "System", "RecoveryCustody");
            }

            return added;
        }

        public bool TryReturnFromRecoveryCustody(Thing_AsfrLivingStatue statue, Map targetMap, IntVec3 targetCell)
        {
            if (statue == null
                || recoveryCustody == null
                || !recoveryCustody.Contains(statue)
                || targetMap == null
                || !targetCell.InBounds(targetMap))
            {
                return false;
            }

            IntVec3 validCell;
            if (!TryFindValidStatueDropCell(targetCell, targetMap, false, out validCell))
            {
                return false;
            }

            Thing dropped;
            if (!recoveryCustody.TryDrop(statue, validCell, targetMap, ThingPlaceMode.Near, out dropped)
                || dropped == null
                || !dropped.Spawned)
            {
                return false;
            }

            statue.RecordObjectiveEvent("MEASFR_StatueEvt_ReturnedFromCustody", "System", DescribeLocation(targetMap, statue.Position));

            // The deferred materialization is only now complete on a real map cell: run (or retry)
            // the one-time gear release. A legacy statue is NotApplicable and stays untouched.
            try
            {
                statue.NotifyMaterializationPlacedOnMap();
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Gear release after RecoveryCustody return failed for " + statue.StatueUid
                    + " (kept Pending for retry): " + ex.GetType().Name + ": " + ex.Message);
            }

            if (Find.ColonistBar != null)
            {
                Find.ColonistBar.MarkColonistsDirty();
            }

            return true;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref recoveryCustody, "MEASFR_RecoveryCustody", this);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (recoveryCustody == null)
                {
                    recoveryCustody = new ThingOwner<Thing>(this, false, LookMode.Deep);
                }

                recoveryCustody.dontTickContents = true;
            }
        }

        public override void StartedNewGame()
        {
            base.StartedNewGame();
            pendingMaterializations.Clear();
            pendingLegacySealedScan = false;
            SuppressMaterializationForPawnId = -1;
            Thing_AsfrLivingStatue.ClearStaticCaches();
            AsfrM380RExitCustodyGuard.ResetTransientState();
        }

        public override void LoadedGame()
        {
            base.LoadedGame();
            pendingMaterializations.Clear();
            SuppressMaterializationForPawnId = -1;
            AsfrM380RExitCustodyGuard.ResetTransientState();
            MigrateLegacyCatalystBills();
            pendingLegacySealedScan = true;
        }

        public override void GameComponentTick()
        {
            base.GameComponentTick();
            if (Scribe.mode != LoadSaveMode.Inactive)
            {
                return;
            }

            if (pendingLegacySealedScan)
            {
                pendingLegacySealedScan = false;
                EnqueueLegacySealedPawnsForMigration();
            }

            if (pendingMaterializations.Count > 0)
            {
                List<Pawn> batch = new List<Pawn>(pendingMaterializations);
                pendingMaterializations.Clear();

                for (int i = 0; i < batch.Count; i++)
                {
                    Pawn pawn = batch[i];
                    Thing_AsfrLivingStatue _;
                    TryMaterializePawn(pawn, out _);
                }
            }

            // Periodically retry safely placing any statue held in emergency recovery custody.
            if (recoveryCustody != null
                && recoveryCustody.Count > 0
                && PlacementGateHook == null
                && AsfrSolidificationRules.CurrentTick % 60 == 0)
            {
                Map home = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                if (home != null)
                {
                    List<Thing> snapshot = new List<Thing>(recoveryCustody.InnerListForReading);
                    for (int i = 0; i < snapshot.Count; i++)
                    {
                        Thing_AsfrLivingStatue st = snapshot[i] as Thing_AsfrLivingStatue;
                        if (st != null && st.HasInnerPawn)
                        {
                            IntVec3 cell;
                            if (CellFinder.TryFindRandomCellNear(home.Center, home, 20,
                                c => c.InBounds(home) && c.Walkable(home) && !c.Fogged(home) && c.GetEdifice(home) == null,
                                out cell))
                            {
                                TryReturnFromRecoveryCustody(st, home, cell);
                            }
                        }
                    }
                }
            }

            // Safe retry for freshly materialized statues whose gear release was only partially
            // completed (no free drop cell earlier, injected fault, exception...). Only Pending
            // entries are touched; already-dropped originals are never processed again.
            if (AsfrSolidificationRules.CurrentTick % 60 == 0)
            {
                Thing_AsfrLivingStatue.RetryPendingGearReleasesOnAllMaps();
            }
        }

        /// <summary>
        /// Atomically materializes a 100% sealed Pawn into a sole-owner Thing_AsfrLivingStatue.
        /// Supports all 4 source locations: ground, bed, mid-carry (Pawn_CarryTracker), and
        /// legacy Building_AsfrDisplayStand.
        /// P0 Safety: If placement fails, attempts atomic rollback to map; ONLY destroys the
        /// empty statue if drop-back succeeded. If BOTH placement and drop-back fail, moves the
        /// statue into persistent RecoveryCustody (IThingHolder, Scribe_Deep) so the Pawn is
        /// NEVER destroyed or orphaned and survives Save/Exit/Reload for clean retry!
        /// </summary>
        public static bool TryMaterializePawn(
            Pawn pawn,
            out Thing_AsfrLivingStatue createdStatue,
            Map overrideMap = null,
            IntVec3? overrideCell = null,
            Building_AsfrSolidificationRing solidifyOnRing = null)
        {
            createdStatue = null;
            if (pawn == null
                || pawn.Dead
                || pawn.Destroyed
                || pawn.thingIDNumber == SuppressMaterializationForPawnId
                || Scribe.mode != LoadSaveMode.Inactive
                || !AsfrAnimalRules.IsSolidificationTarget(pawn))
            {
                return false;
            }

            if (Thing_AsfrLivingStatue.IsPawnMaterialized(pawn))
            {
                Thing_AsfrLivingStatue.TryGetStatueForPawn(pawn, out createdStatue);
                return createdStatue != null;
            }

            // A queued or directly requested materialization with no map destination cannot
            // produce a shell. Returning quietly preserves the exact legacy Pawn as-is; it
            // must never fabricate a replacement StatueUid/history for an already lost shell.
            if (overrideMap == null
                && !overrideCell.HasValue
                && !HasImmediateMaterializationSite(pawn))
            {
                return false;
            }

            Hediff_AsfrSolidification solid;
            if (!AsfrApi.TryGet(pawn, out solid) || !solid.IsFullySealed || solid.IsRecovering)
            {
                return false;
            }

            ThingDef statueDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.LivingStatueDefName);
            if (statueDef == null)
            {
                return false;
            }

            Map targetMap = overrideMap;
            IntVec3 sourceCell = IntVec3.Invalid;
            Pawn carrier = null;
            Building_AsfrDisplayStand legacyStand = null;
            Rot4 desiredRotation = solidifyOnRing != null
                ? solidifyOnRing.Rotation.Opposite
                : (pawn.Rotation.IsValid && pawn.Rotation != Rot4.North ? pawn.Rotation : Rot4.South);
            bool wasSpawned = pawn.Spawned;

            if (Building_AsfrDisplayStand.TryGetStandForPawn(pawn, out legacyStand) && legacyStand != null && legacyStand.Spawned)
            {
                if (targetMap == null) targetMap = legacyStand.Map;
                sourceCell = legacyStand.Position;
            }
            else if (pawn.Spawned && pawn.Map != null)
            {
                if (targetMap == null) targetMap = pawn.Map;
                sourceCell = pawn.Position;
            }
            else if (pawn.ParentHolder is Pawn_CarryTracker carryTracker && carryTracker.pawn != null && carryTracker.pawn.Spawned)
            {
                carrier = carryTracker.pawn;
                if (targetMap == null) targetMap = carrier.Map;
                sourceCell = carrier.Position;
            }

            IntVec3 placementCell = overrideCell ?? sourceCell;
            if (targetMap == null || !placementCell.InBounds(targetMap))
            {
                Log.Warning("[ASFR] Deferred materialization skipped (invalid map/cell) for " + pawn.LabelShort + "; keeping recoverable state.");
                return false;
            }

            bool allowOriginRing = solidifyOnRing != null
                && overrideCell.HasValue
                && AsfrRingGeometry.FootprintContains(
                    solidifyOnRing.Position,
                    solidifyOnRing.Rotation,
                    placementCell)
                && solidifyOnRing.Spawned
                && solidifyOnRing.Map == targetMap;
            if (solidifyOnRing != null && !allowOriginRing)
            {
                Log.Warning("[ASFR] Ring materialization refused: origin/ring/map mismatch for " + pawn.LabelShort + ".");
                return false;
            }

            bool allowOriginStand = (legacyStand != null && placementCell == legacyStand.Position)
                || (overrideCell.HasValue && placementCell.GetEdifice(targetMap) is Building_AsfrDisplayStand);
            IntVec3 validCell;
            if (!TryFindValidStatueDropCell(
                    placementCell,
                    targetMap,
                    overrideCell.HasValue,
                    out validCell,
                    allowOriginStand,
                    allowOriginRing ? solidifyOnRing : null)
                || (allowOriginRing && validCell != placementCell))
            {
                Log.Warning("[ASFR] Materialization blocked (no valid drop cell near " + placementCell + ") for " + pawn.LabelShort + "; rolling back cleanly.");
                return false;
            }

            string locationLabel = DescribeLocation(targetMap, validCell);
            Thing_AsfrLivingStatue statue = ThingMaker.MakeThing(statueDef) as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                return false;
            }

            statue.Rotation = desiredRotation;

            if (legacyStand != null)
            {
                legacyStand.ReleaseDisplayedPawn();
            }

            // Step 1: Move Pawn cleanly into statue's ThingOwner<Pawn> (sole deep owner).
            bool accepted = statue.TryAcceptPawn(pawn, solid.MaterialDefName, solid.SourceKey, locationLabel);
            if (!accepted || statue.InnerPawn != pawn)
            {
                Log.Warning("[ASFR] Statue container rejected pawn " + pawn.LabelShort + "; preserving original Pawn state.");
                if (!pawn.Spawned && wasSpawned && targetMap != null && sourceCell.InBounds(targetMap))
                {
                    GenSpawn.Spawn(pawn, sourceCell, targetMap, desiredRotation);
                }

                if (legacyStand != null && legacyStand.Spawned && pawn.Spawned)
                {
                    legacyStand.BindDisplayedPawn(pawn);
                }

                if (!statue.HasInnerPawn)
                {
                    statue.Destroy(DestroyMode.Vanish);
                }

                return false;
            }

            // Record the still-held originals (worn apparel / equipment / inventory) WITHOUT
            // touching them. Nothing is dropped here: only a successful map placement below may
            // start the release. Rollback leaves these items on the restored Pawn untouched.
            statue.InitializeGearReleasePlan(pawn);

            if (carrier != null && carrier.jobs != null && carrier.CurJob != null)
            {
                carrier.jobs.EndCurrentJob(JobCondition.Incompletable, false, true);
            }

            // Step 2: Place statue onto targetMap at validCell.
            bool placementAllowed = PlacementGateHook == null || PlacementGateHook(statue, targetMap, validCell);
            ThingPlaceMode placeMode = legacyStand != null || allowOriginRing
                ? ThingPlaceMode.Direct
                : ThingPlaceMode.Near;
            Thing placedThing = null;
            bool placed = placementAllowed && GenPlace.TryPlaceThing(statue, validCell, targetMap, placeMode, out placedThing);
            if (allowOriginRing
                && placed
                && (statue.Position != validCell
                    || statue.Map != targetMap))
            {
                placed = false;
            }
            if (!placed || !statue.Spawned)
            {
                // P0 Atomic Rollback: attempt to return exact Pawn alive to map.
                Log.Warning("[ASFR] Failed to place living statue for " + pawn.LabelShort + " at " + validCell + "; attempting atomic rollback.");
                bool rollbackAllowed = RollbackDropGateHook == null || RollbackDropGateHook(statue);
                Pawn restored = null;
                Building_AsfrDisplayStand _;
                bool rolledBack = rollbackAllowed
                    && statue.TryReleasePawn(sourceCell.InBounds(targetMap) ? sourceCell : validCell, targetMap, out restored, out _)
                    && restored != null
                    && restored.Spawned;

                if (rolledBack)
                {
                    if (legacyStand != null && legacyStand.Spawned)
                    {
                        legacyStand.BindDisplayedPawn(restored);
                    }

                    // Safe to vanish ONLY because InnerPawn was verified empty and restored!
                    if (!statue.HasInnerPawn)
                    {
                        statue.Destroy(DestroyMode.Vanish);
                    }

                    return false;
                }

                // Double-failure P0 protection: BOTH placement and drop-back failed!
                // NEVER call statue.Destroy(Vanish)! Transfer statue into persistent RecoveryCustody
                // (IThingHolder + Scribe_Deep) so the Pawn remains uniquely held and survives Save/Reload!
                GameComponent_AsfrMigration comp = Current;
                if (comp != null && comp.TryStoreInRecoveryCustody(statue))
                {
                    Log.Warning("[ASFR] Double-failure fallback: stored intact statue " + statue.StatueUid
                        + " in persistent RecoveryCustody for safe retry/reload.");
                }
                else
                {
                    Log.Error("[ASFR] Critical: RecoveryCustody unavailable after double-failure for " + statue.StatueUid + ".");
                }

                return false;
            }

            statue.Rotation = desiredRotation;

            if (legacyStand != null && legacyStand.Spawned && statue.Position == legacyStand.Position)
            {
                legacyStand.BindDisplayedStatue(statue, "Migration");
            }

            // Alpha.3 Task B: After placement succeeds and the final landing cell is fixed,
            // forbid wild/environmental non-player statues by default. Never runs on load,
            // caravan unload, trader purchases, SOS statues, or player-related Pawns.
            try
            {
                AsfrStatueForbidRules.ApplyInitialForbidOnMaterialization(statue, pawn, targetMap);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Initial forbid check failed for " + statue.StatueUid + ": "
                    + ex.GetType().Name + ": " + ex.Message);
            }

            // Step 3: The statue is spawned on a valid map cell. Release the ledgered originals
            // through vanilla ThingOwner.TryDrop, anchored on the spawned statue's map/cell.
            // Failures stay Pending for safe retry; an exception here must never undo or falsify
            // the already successful materialization.
            try
            {
                statue.NotifyMaterializationPlacedOnMap();
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Gear release after materialization failed for " + statue.StatueUid
                    + " (kept Pending for retry): " + ex.GetType().Name + ": " + ex.Message);
            }

            if (Find.ColonistBar != null)
            {
                Find.ColonistBar.MarkColonistsDirty();
            }

            if (targetMap.wealthWatcher != null)
            {
                targetMap.wealthWatcher.ForceRecount();
            }

            createdStatue = statue;
            return true;
        }

        internal static bool TryValidateRingMaterializationCell(
            Building_AsfrSolidificationRing ring,
            IntVec3 workCell,
            out IntVec3 cell,
            Pawn allowedRequester = null)
        {
            cell = IntVec3.Invalid;
            if (ring == null || ring.Destroyed || !ring.Spawned || ring.Map == null)
            {
                return false;
            }

            if (!AsfrRingGeometry.FootprintContains(ring.Position, ring.Rotation, workCell))
            {
                return false;
            }

            IntVec3 valid;
            if (!TryFindValidStatueDropCell(
                    workCell,
                    ring.Map,
                    true,
                    out valid,
                    false,
                    ring)
                || valid != workCell)
            {
                return false;
            }

            // Every occupied cell of the real 2x2 footprint is checked with the same
            // blocker/cable rules as placement and runtime validation. Legal finished
            // power conduits are allowed; any other building, door, display stand,
            // blueprint, frame, statue or non-requester Pawn is not.
            CellRect footprint = AsfrRingGeometry.Footprint(ring.Position, ring.Rotation);
            foreach (IntVec3 footprintCell in footprint)
            {
                List<Thing> things = footprintCell.GetThingList(ring.Map);
                for (int i = 0; i < things.Count; i++)
                {
                    Thing t = things[i];
                    if (t == null
                        || t.Destroyed
                        || ReferenceEquals(t, ring)
                        || AsfrRingRuntime.IsLegalCoexistingCable(t))
                    {
                        continue;
                    }

                    if (t is Thing_AsfrLivingStatue || t is Blueprint_Build || t is Frame)
                    {
                        return false;
                    }

                    if (t is Pawn)
                    {
                        if (!ReferenceEquals(t, allowedRequester)
                            || footprintCell != workCell)
                        {
                            return false;
                        }

                        continue;
                    }

                    if (t is Building)
                    {
                        return false;
                    }
                }
            }

            cell = valid;
            return true;
        }

        private static bool TryFindValidStatueDropCell(
            IntVec3 origin,
            Map map,
            bool strictOriginOnly,
            out IntVec3 cell,
            bool allowDisplayStandOrigin = false,
            Building_AsfrSolidificationRing allowedRingOrigin = null)
        {
            cell = IntVec3.Invalid;
            if (map == null || !origin.InBounds(map))
            {
                return false;
            }

            Building originEdifice = origin.GetEdifice(map);
            bool originEdificeOk = originEdifice == null
                || (allowDisplayStandOrigin && originEdifice is Building_AsfrDisplayStand)
                || (allowedRingOrigin != null
                    && ReferenceEquals(originEdifice, allowedRingOrigin)
                    && originEdifice is Building_AsfrSolidificationRing);
            if (origin.Walkable(map) && !origin.Fogged(map) && originEdificeOk)
            {
                cell = origin;
                return true;
            }

            if (strictOriginOnly)
            {
                return false;
            }

            int radial = GenRadial.NumCellsInRadius(3.5f);
            for (int i = 0; i < radial; i++)
            {
                IntVec3 c = origin + GenRadial.RadialPattern[i];
                if (c.InBounds(map) && c.Walkable(map) && !c.Fogged(map) && c.GetEdifice(map) == null)
                {
                    cell = c;
                    return true;
                }
            }

            return false;
        }

        private static string DescribeLocation(Map map, IntVec3 cell)
        {
            if (map == null || !cell.InBounds(map))
            {
                return MindExpansionText.T("MEASFR_Stand_Outdoors");
            }

            Room room = cell.GetRoom(map);
            if (room != null && !room.PsychologicallyOutdoors && room.Role != null && !string.IsNullOrEmpty(room.Role.label))
            {
                return room.Role.label;
            }

            return MindExpansionText.T("MEASFR_Stand_Outdoors");
        }

        private void EnqueueLegacySealedPawnsForMigration()
        {
            if (Find.Maps == null)
            {
                return;
            }

            List<Map> maps = Find.Maps;
            for (int m = 0; m < maps.Count; m++)
            {
                Map map = maps[m];
                if (map == null || map.mapPawns == null)
                {
                    continue;
                }

                List<Pawn> snapshot = new List<Pawn>(map.mapPawns.AllPawnsSpawned);
                for (int i = 0; i < snapshot.Count; i++)
                {
                    Pawn p = snapshot[i];
                    if (p == null || p.Dead || Thing_AsfrLivingStatue.IsPawnMaterialized(p))
                    {
                        continue;
                    }

                    Hediff_AsfrSolidification solid;
                    if (AsfrApi.TryGet(p, out solid) && solid.IsFullySealed && !solid.IsRecovering)
                    {
                        if (!pendingMaterializations.Contains(p))
                        {
                            pendingMaterializations.Add(p);
                        }
                    }
                }
            }
        }

        private static void MigrateLegacyCatalystBills()
        {
            ThingDef resinDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ResinItemDefName);
            ThingDef marbleBlocksDef = DefDatabase<ThingDef>.GetNamedSilentFail("BlocksMarble");
            ThingDef neutroDef = DefDatabase<ThingDef>.GetNamedSilentFail("Neutroamine");
            if (resinDef == null || marbleBlocksDef == null || Find.Maps == null)
            {
                return;
            }

            int migratedCount = 0;
            List<Map> maps = Find.Maps;
            for (int m = 0; m < maps.Count; m++)
            {
                Map map = maps[m];
                if (map == null || map.listerBuildings == null)
                {
                    continue;
                }

                List<Building> buildings = map.listerBuildings.allBuildingsColonist;
                for (int b = 0; b < buildings.Count; b++)
                {
                    IBillGiver giver = buildings[b] as IBillGiver;
                    if (giver == null || giver.BillStack == null)
                    {
                        continue;
                    }

                    List<Bill> bills = giver.BillStack.Bills;
                    for (int i = 0; i < bills.Count; i++)
                    {
                        Bill bill = bills[i];
                        if (bill == null || bill.recipe == null || bill.ingredientFilter == null)
                        {
                            continue;
                        }

                        if (bill.recipe.defName == AsfrSolidificationRules.CatalystRecipeDefName)
                        {
                            bool changed = false;
                            if (!bill.ingredientFilter.Allows(resinDef))
                            {
                                bill.ingredientFilter.SetAllow(resinDef, true);
                                changed = true;
                            }

                            if (!bill.ingredientFilter.Allows(marbleBlocksDef))
                            {
                                bill.ingredientFilter.SetAllow(marbleBlocksDef, true);
                                changed = true;
                            }

                            if (bill.ingredientFilter.Allows(ThingDefOf.Steel))
                            {
                                bill.ingredientFilter.SetAllow(ThingDefOf.Steel, false);
                                changed = true;
                            }

                            if (neutroDef != null && bill.ingredientFilter.Allows(neutroDef))
                            {
                                bill.ingredientFilter.SetAllow(neutroDef, false);
                                changed = true;
                            }

                            if (changed) migratedCount++;
                        }
                        else if (bill.recipe.defName == AsfrSolidificationRules.CatalystRefinedRecipeDefName)
                        {
                            if (!bill.ingredientFilter.Allows(marbleBlocksDef))
                            {
                                bill.ingredientFilter.SetAllow(marbleBlocksDef, true);
                                migratedCount++;
                            }
                        }
                    }
                }
            }

            if (migratedCount > 0)
            {
                Log.Message("[ASFR] Migrated " + migratedCount + " legacy catalyst bill(s) to enforce Resin + 10x material cost.");
            }
        }
    }
}
