using System.Collections.Generic;
using System.Text;
using MindExpansion;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Indoor display pedestal for a materialized Thing_AsfrLivingStatue.
    /// Inherits Building_Storage (fixed filter = MEASFR_LivingStatues, default priority = Important)
    /// so mounted living statues stay in valid Important storage instead of being hauled back to
    /// ordinary stockpiles, while still allowing Critical stockpiles or manual haul orders.
    /// Acts purely as a display location (via Scribe_References, NEVER holding a second Pawn).
    /// Retains legacy Scribe_References fields for assignedPawn/displayedPawn purely so
    /// pre-materialization M3 saves migrate cleanly onto the exact same stand without loss.
    /// </summary>
    public class Building_AsfrDisplayStand : Building_Storage, ISlotGroupParent
    {
        private const int DwellSampleIntervalTicks = 60;
        private const int DwellRequiredSamples = 3; // 180 continuous ticks in same room with LOS
        private const float DwellRadius = 4.5f;

        private static readonly Dictionary<Pawn, Building_AsfrDisplayStand> ActiveStandByPawn =
            new Dictionary<Pawn, Building_AsfrDisplayStand>();

        private static readonly Dictionary<Thing_AsfrLivingStatue, Building_AsfrDisplayStand> ActiveStandByStatue =
            new Dictionary<Thing_AsfrLivingStatue, Building_AsfrDisplayStand>();

        private static readonly Dictionary<Map, List<Building_AsfrDisplayStand>> StandsByMap =
            new Dictionary<Map, List<Building_AsfrDisplayStand>>();

        internal static bool SuppressAutoBindOnReceive;

        private static Texture2D cachedAssignIcon;
        private static Texture2D cachedWipeIcon;
        private static Texture2D cachedReleaseIcon;

        // Legacy transition references (preserved for M3 save migration only).
        private Pawn assignedPawn;
        private Pawn displayedPawn;

        // Primary materialized statue references (stand NEVER owns a second Pawn).
        private Thing_AsfrLivingStatue assignedStatue;
        private Thing_AsfrLivingStatue displayedStatue;
        private bool wipeDesignated;

        private readonly Dictionary<int, int> dwellSamples = new Dictionary<int, int>();
        private AsfrDwellVisitTracker dwellVisits = new AsfrDwellVisitTracker();

        public Pawn AssignedPawn
        {
            get { return assignedPawn; }
        }

        public Pawn DisplayedPawn
        {
            get { return displayedPawn; }
        }

        public Thing_AsfrLivingStatue AssignedStatue
        {
            get { return assignedStatue; }
        }

        public Thing_AsfrLivingStatue DisplayedStatue
        {
            get { return displayedStatue; }
        }

        public bool WipeDesignated
        {
            get { return wipeDesignated; }
            set { wipeDesignated = value; }
        }

        public bool HasDisplayedStatue
        {
            get
            {
                return displayedStatue != null
                    && !displayedStatue.Destroyed
                    && displayedStatue.Spawned
                    && displayedStatue.Map == Map
                    && displayedStatue.Position == Position
                    && displayedStatue.HasInnerPawn;
            }
        }

        public bool HasDisplayedSealedPawn
        {
            get
            {
                return displayedPawn != null
                    && !displayedPawn.Dead
                    && displayedPawn.Spawned
                    && displayedPawn.Map == Map
                    && displayedPawn.Position == Position
                    && AsfrApi.IsFullySealed(displayedPawn);
            }
        }

        public bool HasDisplayedAny
        {
            get { return HasDisplayedStatue || HasDisplayedSealedPawn; }
        }

        /// <summary>
        /// Only existing adult-human statues participate in ASFR's subjective display,
        /// admiration, wiping, touch and whisper experiences. Animal statues are physical
        /// exhibits only and never enter the human pending-experience handoff.
        /// </summary>
        public bool IsHumanExhibitDisplayed
        {
            get
            {
                if (HasDisplayedStatue && displayedStatue.InnerPawn != null)
                {
                    return AsfrAnimalRules.IsHumanSubject(displayedStatue.InnerPawn);
                }

                return HasDisplayedSealedPawn && AsfrAnimalRules.IsHumanSubject(displayedPawn);
            }
        }

        public static bool IsPawnDisplayedOnStand(Pawn pawn)
        {
            Building_AsfrDisplayStand _;
            return TryGetStandForPawn(pawn, out _);
        }

        public static bool TryGetStandForPawn(Pawn pawn, out Building_AsfrDisplayStand stand)
        {
            stand = null;
            if (pawn == null)
            {
                return false;
            }

            Building_AsfrDisplayStand found;
            if (!ActiveStandByPawn.TryGetValue(pawn, out found) || found == null)
            {
                return false;
            }

            if (found.Destroyed
                || !found.Spawned
                || found.displayedPawn != pawn
                || !pawn.Spawned
                || pawn.Map != found.Map
                || pawn.Position != found.Position
                || !AsfrApi.IsFullySealed(pawn))
            {
                ActiveStandByPawn.Remove(pawn);
                return false;
            }

            stand = found;
            return true;
        }

        public static bool TryGetStandForStatue(Thing_AsfrLivingStatue statue, out Building_AsfrDisplayStand stand)
        {
            stand = null;
            if (statue == null)
            {
                return false;
            }

            Building_AsfrDisplayStand found;
            if (!ActiveStandByStatue.TryGetValue(statue, out found) || found == null)
            {
                return false;
            }

            if (found.Destroyed
                || !found.Spawned
                || found.displayedStatue != statue
                || !statue.Spawned
                || statue.Map != found.Map
                || statue.Position != found.Position
                || !statue.HasInnerPawn)
            {
                ActiveStandByStatue.Remove(statue);
                return false;
            }

            stand = found;
            return true;
        }

        public static IReadOnlyList<Building_AsfrDisplayStand> GetStandsOnMap(Map map)
        {
            List<Building_AsfrDisplayStand> list;
            if (map != null && StandsByMap.TryGetValue(map, out list) && list != null)
            {
                return list;
            }

            return new List<Building_AsfrDisplayStand>();
        }

        public void EnsureStorageSettingsInitialized()
        {
            if (settings != null)
            {
                return;
            }

            settings = new StorageSettings(this);
            if (def != null && def.building != null && def.building.defaultStorageSettings != null)
            {
                settings.CopyFrom(def.building.defaultStorageSettings);
            }
            else
            {
                settings.Priority = StoragePriority.Important;
                ThingCategoryDef cat = DefDatabase<ThingCategoryDef>.GetNamedSilentFail("MEASFR_LivingStatues");
                if (cat != null)
                {
                    settings.filter.SetDisallowAll();
                    settings.filter.SetAllow(cat, true);
                }
            }
        }

        public new bool Accepts(Thing t)
        {
            EnsureStorageSettingsInitialized();
            Thing_AsfrLivingStatue statue = t as Thing_AsfrLivingStatue;
            if (statue == null || !base.Accepts(t))
            {
                return false;
            }

            return CanAcceptStatue(statue);
        }

        public override void Notify_ReceivedThing(Thing newItem)
        {
            base.Notify_ReceivedThing(newItem);
            Thing_AsfrLivingStatue statue = newItem as Thing_AsfrLivingStatue;
            if (statue == null
                || !Spawned
                || Map == null
                || SuppressAutoBindOnReceive
                || Scribe.mode != LoadSaveMode.Inactive
                || GravshipUtility.generatingGravship)
            {
                return;
            }

            if (ReferenceEquals(displayedStatue, statue))
            {
                ActiveStandByStatue[statue] = this;
                return;
            }

            if (!HasDisplayedAny && CanAcceptStatue(statue))
            {
                BindDisplayedStatue(statue);
            }
        }

        public override void Notify_LostThing(Thing newItem)
        {
            base.Notify_LostThing(newItem);
            if (GravshipUtility.generatingGravship || Scribe.mode != LoadSaveMode.Inactive)
            {
                return;
            }

            Thing_AsfrLivingStatue statue = newItem as Thing_AsfrLivingStatue;
            if (statue != null && ReferenceEquals(displayedStatue, statue))
            {
                ReleaseDisplayedStatue();
            }
        }

        /// <summary>
        /// Safety net (Plan B): returns true only when a strictly higher-priority storage
        /// (above max(stand priority, Important), e.g. Critical) is available to pull the
        /// mounted statue off this stand automatically.
        /// </summary>
        internal static bool HasStrictlyHigherPriorityStorageFor(
            Thing_AsfrLivingStatue statue,
            Building_AsfrDisplayStand stand,
            Pawn hauler)
        {
            if (statue == null
                || stand == null
                || !statue.Spawned
                || statue.Map == null
                || hauler == null)
            {
                return false;
            }

            stand.EnsureStorageSettingsInitialized();
            StorageSettings standSettings = stand.GetStoreSettings();
            StoragePriority standPriority = standSettings != null
                ? standSettings.Priority
                : StoragePriority.Important;
            StoragePriority effectiveFloor = standPriority > StoragePriority.Important
                ? standPriority
                : StoragePriority.Important;
            if (effectiveFloor >= StoragePriority.Critical)
            {
                return false;
            }

            IntVec3 foundCell;
            IHaulDestination foundDest;
            return StoreUtility.TryFindBestBetterStorageFor(
                statue,
                hauler,
                statue.Map,
                effectiveFloor,
                hauler.Faction,
                out foundCell,
                out foundDest,
                false);
        }

        public bool CanAcceptStatue(Thing_AsfrLivingStatue statue)
        {
            if (Destroyed || !Spawned || Map == null || statue == null || !statue.HasInnerPawn)
            {
                return false;
            }

            if (HasDisplayedSealedPawn)
            {
                return false;
            }

            if (displayedStatue != null && displayedStatue != statue)
            {
                if (HasDisplayedStatue)
                {
                    return false;
                }

                ReleaseDisplayedStatue();
            }

            return true;
        }

        public bool CanAccept(Pawn pawn)
        {
            if (Destroyed || !Spawned || Map == null || pawn == null || !AsfrApi.IsFullySealed(pawn) || HasDisplayedStatue)
            {
                return false;
            }

            if (displayedPawn != null && displayedPawn != pawn)
            {
                if (HasDisplayedSealedPawn)
                {
                    return false;
                }

                ReleaseDisplayedPawn();
            }

            return true;
        }

        public void SetAssignedStatue(Thing_AsfrLivingStatue statue)
        {
            if (statue != null && !statue.HasInnerPawn)
            {
                return;
            }

            assignedStatue = statue;
            assignedPawn = null;
        }

        public void SetAssignedPawn(Pawn pawn)
        {
            if (pawn != null && !AsfrApi.IsFullySealed(pawn))
            {
                return;
            }

            assignedPawn = pawn;
            assignedStatue = null;
        }

        public void BindDisplayedStatue(Thing_AsfrLivingStatue statue, string actorLabel = "")
        {
            if (statue == null || !statue.HasInnerPawn)
            {
                return;
            }

            Building_AsfrDisplayStand oldStand;
            if (ActiveStandByStatue.TryGetValue(statue, out oldStand) && oldStand != null && oldStand != this)
            {
                oldStand.ReleaseDisplayedStatue();
            }

            displayedStatue = statue;
            assignedStatue = null;
            ActiveStandByStatue[statue] = this;
            dwellSamples.Clear();
            dwellVisits.ResetForExhibit(statue.StatueUid);
            if (!statue.Rotation.IsValid)
            {
                statue.Rotation = Rot4.South;
            }

            Room room = this.GetRoom();
            string roomLabel = room != null && !room.PsychologicallyOutdoors && room.Role != null
                ? room.Role.label
                : MindExpansionText.T("MEASFR_Stand_Outdoors");
            statue.RecordObjectiveEvent("MEASFR_StatueEvt_MountedOnStand", actorLabel, roomLabel, LabelShort);

            if (room != null)
            {
                room.Notify_ContainedThingSpawnedOrDespawned(this);
            }
        }

        public void ReleaseDisplayedStatue()
        {
            Thing_AsfrLivingStatue prev = displayedStatue;
            displayedStatue = null;
            wipeDesignated = false;
            dwellSamples.Clear();
            dwellVisits.Clear();
            if (prev != null)
            {
                Building_AsfrDisplayStand mapped;
                if (ActiveStandByStatue.TryGetValue(prev, out mapped) && mapped == this)
                {
                    ActiveStandByStatue.Remove(prev);
                }
            }

            if (Spawned && Map != null)
            {
                Room room = this.GetRoom();
                if (room != null)
                {
                    room.Notify_ContainedThingSpawnedOrDespawned(this);
                }
            }
        }

        public void BindDisplayedPawn(Pawn pawn)
        {
            if (pawn == null || !AsfrApi.IsFullySealed(pawn))
            {
                return;
            }

            Building_AsfrDisplayStand oldStand;
            if (ActiveStandByPawn.TryGetValue(pawn, out oldStand) && oldStand != null && oldStand != this)
            {
                oldStand.ReleaseDisplayedPawn();
            }

            displayedPawn = pawn;
            assignedPawn = null;
            ActiveStandByPawn[pawn] = this;
            dwellSamples.Clear();
            dwellVisits.Clear();
            if (!pawn.Rotation.IsValid)
            {
                pawn.Rotation = Rot4.South;
            }
            if (pawn.Drawer != null && pawn.Drawer.renderer != null)
            {
                pawn.Drawer.renderer.SetAllGraphicsDirty();
            }

            if (UnityData.IsInMainThread)
            {
                PortraitsCache.SetDirty(pawn);
            }

            Room room = this.GetRoom();
            if (room != null)
            {
                room.Notify_ContainedThingSpawnedOrDespawned(this);
            }
        }

        public void ReleaseDisplayedPawn()
        {
            Pawn prev = displayedPawn;
            displayedPawn = null;
            wipeDesignated = false;
            dwellSamples.Clear();
            dwellVisits.Clear();
            if (prev != null)
            {
                Building_AsfrDisplayStand mapped;
                if (ActiveStandByPawn.TryGetValue(prev, out mapped) && mapped == this)
                {
                    ActiveStandByPawn.Remove(prev);
                }

                if (prev.Spawned && prev.Drawer != null && prev.Drawer.renderer != null)
                {
                    prev.Drawer.renderer.SetAllGraphicsDirty();
                }

                if (UnityData.IsInMainThread)
                {
                    PortraitsCache.SetDirty(prev);
                }
            }

            if (Spawned && Map != null)
            {
                Room room = this.GetRoom();
                if (room != null)
                {
                    room.Notify_ContainedThingSpawnedOrDespawned(this);
                }
            }
        }

        /// <summary>
        /// Beauty bonus contributed by the stand itself for legacy unmigrated Pawns only.
        /// Materialized Thing_AsfrLivingStatue already provides its own material Beauty stat
        /// on the cell, so we NEVER double-count beauty!
        /// </summary>
        public float GetDisplayedBeautyBonus()
        {
            if (HasDisplayedStatue || !HasDisplayedSealedPawn)
            {
                return 0f;
            }

            Hediff_AsfrSolidification solid;
            if (!AsfrApi.TryGet(displayedPawn, out solid) || solid.MaterialDef == null)
            {
                return 0f;
            }

            AsfrResolvedMaterialInfo info = solid.MaterialDef.ResolvedInfo;
            if (info == null || !info.HasVanillaStuff)
            {
                return 20f;
            }

            return Mathf.Round((35f + info.BeautyOffset) * info.BeautyFactor);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref assignedPawn, "MEASFR_AssignedPawn", true);
            Scribe_References.Look(ref displayedPawn, "MEASFR_DisplayedPawn", true);
            Scribe_References.Look(ref assignedStatue, "MEASFR_AssignedStatue", true);
            Scribe_References.Look(ref displayedStatue, "MEASFR_DisplayedStatue", true);
            Scribe_Values.Look(ref wipeDesignated, "MEASFR_WipeDesignated", false);
            Scribe_Deep.Look(ref dwellVisits, "MEASFR_DwellVisits");

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                EnsureStorageSettingsInitialized();
                if (dwellVisits == null)
                {
                    dwellVisits = new AsfrDwellVisitTracker();
                }

                if (def != null && !def.rotatable && Rotation != Rot4.North)
                {
                    Rotation = Rot4.North;
                }

                if (displayedStatue != null && !displayedStatue.Destroyed && displayedStatue.HasInnerPawn)
                {
                    ActiveStandByStatue[displayedStatue] = this;
                    dwellVisits.ReconcileExhibit(displayedStatue.StatueUid);
                }
                else
                {
                    displayedStatue = null;
                    dwellVisits.Clear();
                }

                if (displayedPawn != null && AsfrApi.IsFullySealed(displayedPawn))
                {
                    ActiveStandByPawn[displayedPawn] = this;
                }
                else
                {
                    displayedPawn = null;
                }
            }
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            EnsureStorageSettingsInitialized();
            if (def != null && !def.rotatable && Rotation != Rot4.North)
            {
                Rotation = Rot4.North;
            }

            base.SpawnSetup(map, respawningAfterLoad);
            if (map != null)
            {
                List<Building_AsfrDisplayStand> list;
                if (!StandsByMap.TryGetValue(map, out list) || list == null)
                {
                    list = new List<Building_AsfrDisplayStand>();
                    StandsByMap[map] = list;
                }

                if (!list.Contains(this))
                {
                    list.Add(this);
                }

                if (respawningAfterLoad && Position.InBounds(map) && map.edificeGrid[Position] == this)
                {
                    // Yield the single EdificeGrid slot until Map.FinalizeLoading finishes spawning
                    // all buildings, so legacy overlapped saves (e.g. stand + wall on the same cell)
                    // never auto-destroy the wall. Patch_AsfrFinalizeDisplayStandEdifice re-registers
                    // every non-overlapped stand right after Map.FinalizeLoading completes.
                    map.edificeGrid.DeRegister(this);
                }
            }

            if (displayedStatue != null && !displayedStatue.Destroyed && displayedStatue.HasInnerPawn)
            {
                ActiveStandByStatue[displayedStatue] = this;
            }

            if (displayedPawn != null && AsfrApi.IsFullySealed(displayedPawn))
            {
                ActiveStandByPawn[displayedPawn] = this;
            }
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            Map oldMap = Map;
            IntVec3 oldPos = Position;
            bool preserveForMapSwap = mode == DestroyMode.WillReplace || GravshipUtility.generatingGravship;
            if (!preserveForMapSwap)
            {
                ReleaseDisplayedStatue();
                ReleaseDisplayedPawn();
                assignedStatue = null;
                assignedPawn = null;
            }
            if (oldMap != null)
            {
                List<Building_AsfrDisplayStand> list;
                if (StandsByMap.TryGetValue(oldMap, out list) && list != null)
                {
                    list.Remove(this);
                }
            }

            base.DeSpawn(mode);

            if (oldMap != null && oldPos.InBounds(oldMap) && oldMap.edificeGrid[oldPos] == null)
            {
                RestoreRemainingEdificeOnCell(oldMap, oldPos);
            }
        }

        private void RestoreOverlappingEdificeIfHigherPriority(Map map, IntVec3 cell)
        {
            List<Thing> things = cell.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Building b = things[i] as Building;
                if (b != null && b != this && !b.Destroyed
                    && b.def != null && b.def.building != null && b.def.building.isEdifice
                    && b.def.passability == Traversability.Impassable)
                {
                    map.edificeGrid.Register(b);
                    return;
                }
            }
        }

        private void RestoreRemainingEdificeOnCell(Map map, IntVec3 cell)
        {
            Building fallback = null;
            List<Thing> things = cell.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Building b = things[i] as Building;
                if (b == null || b == this || b.Destroyed
                    || b.def == null || b.def.building == null || !b.def.building.isEdifice)
                {
                    continue;
                }

                if (b.def.passability == Traversability.Impassable)
                {
                    map.edificeGrid.Register(b);
                    return;
                }

                if (fallback == null)
                {
                    fallback = b;
                }
            }

            if (fallback != null)
            {
                map.edificeGrid.Register(fallback);
            }
        }

        protected override void Tick()
        {
            base.Tick();
            if (!Spawned || Map == null)
            {
                return;
            }

            if (def != null && def.building != null && def.building.isEdifice
                && Position.InBounds(Map) && Map.edificeGrid[Position] == null)
            {
                Map.edificeGrid.Register(this);
            }

            if (assignedStatue != null && (assignedStatue.Destroyed || !assignedStatue.Spawned || !assignedStatue.HasInnerPawn))
            {
                assignedStatue = null;
            }

            if (assignedPawn != null && (assignedPawn.Dead || !assignedPawn.Spawned || !AsfrApi.IsFullySealed(assignedPawn)))
            {
                assignedPawn = null;
            }

            if (displayedStatue != null)
            {
                if (!HasDisplayedStatue)
                {
                    ReleaseDisplayedStatue();
                    return;
                }

                int tick = AsfrSolidificationRules.CurrentTick;
                if (tick > 0 && tick % DwellSampleIntervalTicks == 0)
                {
                    SampleNearbyDwellObserversForStatue();
                }

                return;
            }

            if (displayedPawn != null)
            {
                if (!HasDisplayedSealedPawn)
                {
                    ReleaseDisplayedPawn();
                    return;
                }

                int tick = AsfrSolidificationRules.CurrentTick;
                if (tick > 0 && tick % DwellSampleIntervalTicks == 0)
                {
                    SampleNearbyDwellObserversLegacy();
                }
            }
        }

        /// <summary>
        /// Called only after an explicit Admire job passed its settlement checks. The real
        /// Admired objective event is still emitted by the job once; this just occupies the
        /// current-visit marker so the independent passive sampler does not also emit Observed.
        /// </summary>
        public void NotifyExplicitAdmireSettled(Thing_AsfrLivingStatue statue, Pawn visitor)
        {
            if (statue == null
                || visitor == null
                || !HasDisplayedStatue
                || !ReferenceEquals(displayedStatue, statue)
                || visitor.thingIDNumber < 0)
            {
                return;
            }

            dwellVisits.MarkExplicitVisitRecorded(statue.StatueUid, visitor.thingIDNumber);
        }

        private void SampleNearbyDwellObserversForStatue()
        {
            if (displayedStatue == null || Map == null)
            {
                return;
            }

            if (!AsfrAnimalRules.IsHumanSubject(displayedStatue.InnerPawn))
            {
                dwellSamples.Clear();
                dwellVisits.Clear();
                return;
            }

            Room standRoom = this.GetRoom();
            if (standRoom == null || standRoom.PsychologicallyOutdoors)
            {
                dwellSamples.Clear();
                dwellVisits.Clear();
                return;
            }

            Pawn subject = displayedStatue.InnerPawn;
            List<int> presentIds = new List<int>();
            List<int> readyIds = new List<int>();
            Dictionary<int, Pawn> observersById = new Dictionary<int, Pawn>();
            foreach (Thing thing in GenRadial.RadialDistinctThingsAround(Position, Map, DwellRadius, true))
            {
                Pawn observer = thing as Pawn;
                if (!IsPresentDwellVisitor(observer, subject, standRoom))
                {
                    continue;
                }

                int id = observer.thingIDNumber;
                if (observersById.ContainsKey(id))
                {
                    continue;
                }

                observersById[id] = observer;
                presentIds.Add(id);
                if (IsValidDwellObserver(observer, subject, standRoom))
                {
                    readyIds.Add(id);
                }
            }

            List<int> newlyRecorded = dwellVisits.RecordSample(
                displayedStatue.StatueUid,
                presentIds,
                readyIds);
            for (int i = 0; i < newlyRecorded.Count; i++)
            {
                Pawn observer;
                if (!observersById.TryGetValue(newlyRecorded[i], out observer) || observer == null)
                {
                    continue;
                }

                string roomLabel = standRoom.Role != null ? standRoom.Role.label : MindExpansionText.T("MEASFR_Stand_Outdoors");
                displayedStatue.RecordObjectiveEvent("MEASFR_StatueEvt_Observed", observer.LabelShort, roomLabel);
                displayedStatue.RecordPendingInteraction(
                    AsfrStatueInteractionKind.PublicDisplay,
                    observer,
                    !Comp_AsfrSocialExperience.IsQuietPrivateRoom(standRoom),
                    roomLabel);
            }
        }

        private void SampleNearbyDwellObserversLegacy()
        {
            if (displayedPawn == null || Map == null)
            {
                return;
            }

            if (!AsfrAnimalRules.IsHumanSubject(displayedPawn))
            {
                dwellSamples.Clear();
                return;
            }

            Room standRoom = this.GetRoom();
            if (standRoom == null || standRoom.PsychologicallyOutdoors)
            {
                dwellSamples.Clear();
                return;
            }

            Comp_AsfrSocialExperience social = displayedPawn.GetComp<Comp_AsfrSocialExperience>();
            if (social == null)
            {
                return;
            }

            HashSet<int> presentIds = new HashSet<int>();
            foreach (Thing thing in GenRadial.RadialDistinctThingsAround(Position, Map, DwellRadius, true))
            {
                Pawn observer = thing as Pawn;
                if (!IsValidDwellObserver(observer, displayedPawn, standRoom))
                {
                    continue;
                }

                int id = observer.thingIDNumber;
                presentIds.Add(id);
                int count;
                dwellSamples.TryGetValue(id, out count);
                count++;
                dwellSamples[id] = count;

                if (count >= DwellRequiredSamples)
                {
                    social.RecordExperience(observer, AsfrVisitKind.DwellWitness, standRoom);
                    dwellSamples[id] = 0;
                }
            }

            PruneAbsentDwellSamples(presentIds);
        }

        private bool IsPresentDwellVisitor(Pawn observer, Pawn subject, Room standRoom)
        {
            if (observer == null
                || subject == null
                || observer == subject
                || !observer.Spawned
                || observer.Dead
                || !observer.RaceProps.Humanlike
                || !MindExpansionEligibility.IsEligibleAdult(observer)
                || observer.Map != Map)
            {
                return false;
            }

            // This is only the physical-identity footprint for preserving an already-recorded
            // visit. It deliberately does not require current wakefulness, sight or readiness.
            return observer.GetRoom() == standRoom;
        }

        private bool IsValidDwellObserver(Pawn observer, Pawn subject, Room standRoom)
        {
            if (!IsPresentDwellVisitor(observer, subject, standRoom)
                || observer.Downed
                || !AsfrDwellObserverRules.CanObserveNow(observer))
            {
                return false;
            }

            if (observer.CurJobDef != null
                && (observer.CurJobDef.defName == AsfrSolidificationRules.AdmireSealedJobDefName
                    || observer.CurJobDef.defName == AsfrSolidificationRules.WipeSealedJobDefName
                    || observer.CurJobDef.defName == AsfrSolidificationRules.UnsealStatueJobDefName))
            {
                return false;
            }

            if (observer.pather != null && observer.pather.MovingNow)
            {
                return false;
            }

            return GenSight.LineOfSight(observer.Position, Position, Map, true);
        }

        private void PruneAbsentDwellSamples(HashSet<int> presentIds)
        {
            List<int> toRemove = null;
            foreach (KeyValuePair<int, int> kv in dwellSamples)
            {
                if (!presentIds.Contains(kv.Key))
                {
                    if (toRemove == null) toRemove = new List<int>();
                    toRemove.Add(kv.Key);
                }
            }

            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    dwellSamples.Remove(toRemove[i]);
                }
            }
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos())
            {
                yield return g;
            }

            if (Faction != Faction.OfPlayer || Map == null)
            {
                yield break;
            }

            if (!HasDisplayedAny)
            {
                string assignedName = assignedStatue != null
                    ? assignedStatue.LabelShort
                    : (assignedPawn != null ? assignedPawn.LabelShort : null);
                yield return new Command_Action
                {
                    defaultLabel = string.IsNullOrEmpty(assignedName)
                        ? MindExpansionText.T("MEASFR_Gizmo_AssignSealed_Label")
                        : MindExpansionText.T("MEASFR_Gizmo_CancelAssign_Label", assignedName),
                    defaultDesc = MindExpansionText.T("MEASFR_Gizmo_AssignSealed_Desc"),
                    icon = AssignIcon,
                    action = delegate
                    {
                        if (assignedStatue != null || assignedPawn != null)
                        {
                            assignedStatue = null;
                            assignedPawn = null;
                            return;
                        }

                        OpenAssignFloatMenu();
                    }
                };
            }
            else
            {
                if (IsHumanExhibitDisplayed)
                {
                    yield return new Command_Toggle
                    {
                        defaultLabel = MindExpansionText.T("MEASFR_Gizmo_WipeStatue_Label"),
                        defaultDesc = MindExpansionText.T("MEASFR_Gizmo_WipeStatue_Desc"),
                        icon = WipeIcon,
                        isActive = () => wipeDesignated,
                        toggleAction = delegate { wipeDesignated = !wipeDesignated; }
                    };
                }

                yield return new Command_Action
                {
                    defaultLabel = MindExpansionText.T("MEASFR_Gizmo_ReleaseStand_Label"),
                    defaultDesc = MindExpansionText.T("MEASFR_Gizmo_ReleaseStand_Desc"),
                    icon = ReleaseIcon,
                    action = delegate
                    {
                        ReleaseDisplayedStatue();
                        ReleaseDisplayedPawn();
                    }
                };
            }
        }

        private void OpenAssignFloatMenu()
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            if (Map != null)
            {
                IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(Map);
                for (int i = 0; i < statues.Count; i++)
                {
                    Thing_AsfrLivingStatue s = statues[i];
                    Building_AsfrDisplayStand existingStand;
                    if (s != null && s.Spawned && s.HasInnerPawn && !TryGetStandForStatue(s, out existingStand))
                    {
                        Thing_AsfrLivingStatue target = s;
                        options.Add(new FloatMenuOption(
                            MindExpansionText.T("MEASFR_Float_AssignOption", target.LabelShort),
                            delegate { SetAssignedStatue(target); }));
                    }
                }
            }

            if (options.Count == 0)
            {
                options.Add(new FloatMenuOption(MindExpansionText.T("MEASFR_Float_NoSealedAvailable"), null));
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }

        public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Pawn selPawn)
        {
            foreach (FloatMenuOption opt in base.GetFloatMenuOptions(selPawn))
            {
                yield return opt;
            }

            if (selPawn == null || !selPawn.IsColonistPlayerControlled || Map == null)
            {
                yield break;
            }

            if (HasDisplayedStatue)
            {
                if (!IsHumanExhibitDisplayed)
                {
                    yield break;
                }

                yield return new FloatMenuOption(
                    MindExpansionText.T("MEASFR_Float_AdmireStatue", displayedStatue.LabelShort),
                    delegate
                    {
                        Job job = JobDriver_AdmireSealedPawn.TryCreateJob(selPawn, this);
                        if (job != null)
                        {
                            selPawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                        }
                    });

                yield return new FloatMenuOption(
                    MindExpansionText.T("MEASFR_Float_WipeStatue", displayedStatue.LabelShort),
                    delegate
                    {
                        wipeDesignated = true;
                        JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.WipeSealedJobDefName);
                        if (def != null)
                        {
                            selPawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(def, this, displayedStatue), JobTag.Misc);
                        }
                    });

                yield return JobDriver_TouchLivingStatue.CreateFloatMenuOption(selPawn, displayedStatue);
            }
            else if (assignedStatue != null && assignedStatue.Spawned && assignedStatue.HasInnerPawn)
            {
                yield return new FloatMenuOption(
                    MindExpansionText.T("MEASFR_Float_CarryToStand", assignedStatue.LabelShort),
                    delegate
                    {
                        JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.CarryStatueToStandJobDefName);
                        if (def != null)
                        {
                            Job job = JobMaker.MakeJob(def, assignedStatue, this);
                            job.count = 1;
                            selPawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                        }
                    });
            }
        }

        public override string GetInspectString()
        {
            StringBuilder sb = new StringBuilder(base.GetInspectString());
            Room room = this.GetRoom();
            string roomLabel = room != null && room.Role != null && !room.PsychologicallyOutdoors
                ? room.Role.label
                : MindExpansionText.T("MEASFR_Stand_Outdoors");

            if (HasDisplayedStatue)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(MindExpansionText.T(
                    "MEASFR_Stand_InspectDisplaying",
                    displayedStatue.LabelShort,
                    roomLabel,
                    Mathf.RoundToInt(displayedStatue.GetMaterialBeautyValue())));
                sb.AppendLine();
                sb.Append(MindExpansionText.T(
                    "MEASFR_Stand_InspectRecentRecords",
                    displayedStatue.ObjectiveHistory.Count,
                    Thing_AsfrLivingStatue.MaxHistoryEntries));
                AsfrStatueHistoryInspect.Append(sb, displayedStatue.MilestoneHistory, displayedStatue.ObjectiveHistory);
            }
            else if (HasDisplayedSealedPawn)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(MindExpansionText.T(
                    "MEASFR_Stand_InspectDisplaying",
                    displayedPawn.LabelShort,
                    roomLabel,
                    Mathf.RoundToInt(GetDisplayedBeautyBonus())));
                Comp_AsfrSocialExperience social = displayedPawn.GetComp<Comp_AsfrSocialExperience>();
                if (social != null)
                {
                    sb.AppendLine();
                    sb.Append(MindExpansionText.T("MEASFR_Stand_InspectVisitCount", social.RecentVisits.Count));
                }
            }
            else if (assignedStatue != null)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(MindExpansionText.T("MEASFR_Stand_InspectAssigned", assignedStatue.LabelShort));
            }
            else if (assignedPawn != null)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(MindExpansionText.T("MEASFR_Stand_InspectAssigned", assignedPawn.LabelShort));
            }

            return sb.ToString().TrimEnd();
        }

        private static Texture2D AssignIcon
        {
            get
            {
                if (cachedAssignIcon == null)
                {
                    cachedAssignIcon = ContentFinder<Texture2D>.Get("UI/Commands/Install", false)
                        ?? BaseContent.WhiteTex;
                }

                return cachedAssignIcon;
            }
        }

        private static Texture2D WipeIcon
        {
            get
            {
                if (cachedWipeIcon == null)
                {
                    cachedWipeIcon = ContentFinder<Texture2D>.Get("UI/Designators/SmoothSurface", false)
                        ?? BaseContent.WhiteTex;
                }

                return cachedWipeIcon;
            }
        }

        private static Texture2D ReleaseIcon
        {
            get
            {
                if (cachedReleaseIcon == null)
                {
                    cachedReleaseIcon = ContentFinder<Texture2D>.Get("UI/Designators/Cancel", false)
                        ?? BaseContent.WhiteTex;
                }

                return cachedReleaseIcon;
            }
        }
    }
}
