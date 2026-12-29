using System;
using System.Collections.Generic;
using System.Text;
using MindExpansion;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    public sealed class AsfrStatueHistoryEntry : IExposable
    {
        public int tick;
        public string eventKey = string.Empty;
        public string actorLabel = string.Empty;
        public string locationLabel = string.Empty;
        public string detail = string.Empty;

        public void ExposeData()
        {
            Scribe_Values.Look(ref tick, "tick", 0);
            Scribe_Values.Look(ref eventKey, "eventKey", string.Empty);
            Scribe_Values.Look(ref actorLabel, "actorLabel", string.Empty);
            Scribe_Values.Look(ref locationLabel, "locationLabel", string.Empty);
            Scribe_Values.Look(ref detail, "detail", string.Empty);
        }
    }

    /// <summary>
    /// Non-stackable materialized living statue Thing that is the SOLE deep owner
    /// (via ThingOwner&lt;Pawn&gt; + ISuspendableThingHolder) of one real fully sealed Pawn.
    /// Never clones, never kills, never double-stores in WorldPawns, and never ticks the
    /// suspended inner Pawn while materialized. Preserves exact identity, gear, relations,
    /// injuries, psychology, and history for clean reversible unsealing.
    /// </summary>
    public sealed partial class Thing_AsfrLivingStatue : ThingWithComps, ISuspendableThingHolder
    {
        public const int MaxHistoryEntries = 24;
        public const int MaxMilestoneEntries = AsfrStatueMilestoneRules.MaxMilestoneEntries;

        private static readonly Dictionary<int, Thing_AsfrLivingStatue> ActiveByPawnId =
            new Dictionary<int, Thing_AsfrLivingStatue>();

        private static readonly Dictionary<Map, List<Thing_AsfrLivingStatue>> StatuesByMap =
            new Dictionary<Map, List<Thing_AsfrLivingStatue>>();

        private static Texture2D cachedUnsealIcon;
        private static Texture2D cachedRotateIcon;
        private static Texture2D cachedInfoIcon;
        private static readonly System.Reflection.FieldInfo LastDamageTickField =
            HarmonyLib.AccessTools.Field(typeof(DamageFlasher), "lastDamageTick");

        private ThingOwner<Pawn> innerContainer;
        private string statueUid = string.Empty;
        private int originalPawnId = -1;
        private string originalPawnNameSnapshot = string.Empty;
        private string materialDefName = AsfrSolidificationRules.DefaultMaterialDefName;
        private string sourceKey = AsfrSolidificationRules.SourceOtherKey;
        private int sealedTick;
        private string sealedLocationLabel = string.Empty;
        private string artTitle = string.Empty;
        private string artDescription = string.Empty;
        private bool unsealDesignated;
        private List<AsfrStatueHistoryEntry> objectiveHistory = new List<AsfrStatueHistoryEntry>();
        private List<AsfrStatueHistoryEntry> milestoneHistory = new List<AsfrStatueHistoryEntry>();
        private AsfrStatuePendingExperienceSummary pendingExperience = new AsfrStatuePendingExperienceSummary();
        private AsfrStatueCarryLedger carryLedger = new AsfrStatueCarryLedger();
        private float bodySizeSnapshot;
        private float bodySizeRaceBaseSnapshot;
        private float bodySizeLifeStageFactorSnapshot;
        private string bodySizeRaceDefNameSnapshot = string.Empty;
        private string bodySizeKindDefNameSnapshot = string.Empty;
        private string bodySizeLifeStageDefNameSnapshot = string.Empty;
        private string bodySizeSnapshotSource = string.Empty;
        private int bodySizeSnapshotVersion;
        private bool bodySizeSnapshotIsAnimal;

        public Thing_AsfrLivingStatue()
        {
            innerContainer = new ThingOwner<Pawn>(this, true, LookMode.Deep);
            innerContainer.dontTickContents = true;
        }

        public bool IsContentsSuspended
        {
            get { return true; }
        }

        public Pawn InnerPawn
        {
            get { return innerContainer != null && innerContainer.Count > 0 ? innerContainer[0] : null; }
        }

        public bool HasInnerPawn
        {
            get { return InnerPawn != null; }
        }

        public string StatueUid
        {
            get { return statueUid; }
        }

        public int OriginalPawnId
        {
            get { return originalPawnId; }
        }

        public string OriginalPawnNameSnapshot
        {
            get { return originalPawnNameSnapshot; }
        }

        public string MaterialDefName
        {
            get
            {
                return string.IsNullOrEmpty(materialDefName)
                    ? AsfrSolidificationRules.DefaultMaterialDefName
                    : materialDefName;
            }
        }

        public AsfrMaterialDef MaterialDef
        {
            get { return DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(MaterialDefName); }
        }

        public string SourceKey
        {
            get { return sourceKey; }
        }

        public int SealedTick
        {
            get { return sealedTick; }
        }

        public string SealedLocationLabel
        {
            get { return sealedLocationLabel; }
        }

        public string ArtTitle
        {
            get { return artTitle; }
        }

        public string ArtDescription
        {
            get { return artDescription; }
        }

        public bool UnsealDesignated
        {
            get { return unsealDesignated; }
            set { unsealDesignated = value; }
        }

        public IReadOnlyList<AsfrStatueHistoryEntry> ObjectiveHistory
        {
            get { return objectiveHistory; }
        }

        /// <summary>
        /// Small protected copy of real provenance/custody events. Missing on old saves means
        /// an empty list; it is never reconstructed from ObjectiveHistory or display labels.
        /// </summary>
        public IReadOnlyList<AsfrStatueHistoryEntry> MilestoneHistory
        {
            get
            {
                if (milestoneHistory == null)
                {
                    milestoneHistory = new List<AsfrStatueHistoryEntry>();
                }

                return milestoneHistory;
            }
        }

        /// <summary>
        /// Independent, bounded pending-settlement summary. Never derived from ObjectiveHistory
        /// and never contains a Pawn reference or deep copy.
        /// </summary>
        public AsfrStatuePendingExperienceSummary PendingExperience
        {
            get
            {
                if (pendingExperience == null)
                {
                    pendingExperience = new AsfrStatuePendingExperienceSummary();
                }

                return pendingExperience;
            }
        }

        /// <summary>B2: bounded carry/voice state (open episode + recent notices).</summary>
        public AsfrStatueCarryLedger CarryLedger
        {
            get
            {
                if (carryLedger == null)
                {
                    carryLedger = new AsfrStatueCarryLedger();
                }

                return carryLedger;
            }
        }

        /// <summary>
        /// Persisted, validated real Pawn.BodySize captured only when materialization succeeded.
        /// Missing values on legacy saves stay missing; they are never backfilled as humanlike.
        /// </summary>
        public bool HasValidBodySizeSnapshot
        {
            get
            {
                return AsfrAnimalRules.IsValidStoredSnapshot(
                    bodySizeSnapshotVersion,
                    bodySizeSnapshot,
                    bodySizeRaceBaseSnapshot,
                    bodySizeLifeStageFactorSnapshot,
                    bodySizeRaceDefNameSnapshot,
                    bodySizeLifeStageDefNameSnapshot,
                    bodySizeSnapshotSource);
            }
        }

        public float BodySizeSnapshot
        {
            get { return HasValidBodySizeSnapshot ? bodySizeSnapshot : 0f; }
        }

        public float BodySizeRaceBaseSnapshot
        {
            get { return HasValidBodySizeSnapshot ? bodySizeRaceBaseSnapshot : 0f; }
        }

        public float BodySizeLifeStageFactorSnapshot
        {
            get { return HasValidBodySizeSnapshot ? bodySizeLifeStageFactorSnapshot : 0f; }
        }

        public string BodySizeRaceDefNameSnapshot
        {
            get { return HasValidBodySizeSnapshot ? bodySizeRaceDefNameSnapshot : string.Empty; }
        }

        public string BodySizeKindDefNameSnapshot
        {
            get { return HasValidBodySizeSnapshot ? bodySizeKindDefNameSnapshot : string.Empty; }
        }

        public string BodySizeLifeStageDefNameSnapshot
        {
            get { return HasValidBodySizeSnapshot ? bodySizeLifeStageDefNameSnapshot : string.Empty; }
        }

        public string BodySizeSnapshotSource
        {
            get { return HasValidBodySizeSnapshot ? bodySizeSnapshotSource : string.Empty; }
        }

        public int BodySizeSnapshotVersion
        {
            get { return HasValidBodySizeSnapshot ? bodySizeSnapshotVersion : 0; }
        }

        public bool BodySizeSnapshotIsAnimal
        {
            get { return HasValidBodySizeSnapshot && bodySizeSnapshotIsAnimal; }
        }

        public ThingOwner GetDirectlyHeldThings()
        {
            return innerContainer;
        }

        public void GetChildHolders(List<IThingHolder> outChildren)
        {
            ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings());
        }

        public static void ClearStaticCaches()
        {
            ActiveByPawnId.Clear();
            StatuesByMap.Clear();
        }

        public static bool IsPawnMaterialized(Pawn pawn)
        {
            Thing_AsfrLivingStatue _;
            return TryGetStatueForPawn(pawn, out _);
        }

        /// <summary>
        /// O(1) lookup used only for the small persisted timed-recovery list. The value
        /// is still identity-checked by AsfrTimedRecoveryRules before any action.
        /// </summary>
        internal static bool TryGetLiveStatueForTimedRecovery(
            int originalPawnId,
            out Thing_AsfrLivingStatue statue)
        {
            statue = null;
            if (originalPawnId < 0)
            {
                return false;
            }

            Thing_AsfrLivingStatue candidate;
            if (ActiveByPawnId.TryGetValue(originalPawnId, out candidate)
                && candidate != null
                && !candidate.Destroyed
                && candidate.HasInnerPawn
                && candidate.InnerPawn != null
                && candidate.InnerPawn.thingIDNumber == originalPawnId)
            {
                statue = candidate;
                return true;
            }

            return false;
        }

        public static bool TryGetStatueForPawn(Pawn pawn, out Thing_AsfrLivingStatue statue)
        {
            statue = null;
            if (pawn == null)
            {
                return false;
            }

            Thing_AsfrLivingStatue parentStatue = pawn.ParentHolder as Thing_AsfrLivingStatue;
            if (parentStatue != null && !parentStatue.Destroyed && parentStatue.InnerPawn == pawn)
            {
                statue = parentStatue;
                return true;
            }

            Thing_AsfrLivingStatue cached;
            if (ActiveByPawnId.TryGetValue(pawn.thingIDNumber, out cached)
                && cached != null
                && !cached.Destroyed
                && cached.InnerPawn == pawn)
            {
                statue = cached;
                return true;
            }

            return false;
        }

        public static bool IsPawnOnDisplayStand(Pawn pawn)
        {
            Thing_AsfrLivingStatue statue;
            if (!TryGetStatueForPawn(pawn, out statue) || !statue.Spawned || statue.Map == null)
            {
                return false;
            }

            Building_AsfrDisplayStand stand;
            return Building_AsfrDisplayStand.TryGetStandForStatue(statue, out stand);
        }

        public static IReadOnlyList<Thing_AsfrLivingStatue> GetStatuesOnMap(Map map)
        {
            List<Thing_AsfrLivingStatue> list;
            if (map != null && StatuesByMap.TryGetValue(map, out list) && list != null)
            {
                return list;
            }

            return new List<Thing_AsfrLivingStatue>();
        }

        /// <summary>
        /// Initializes metadata ONCE when a Pawn is first materialized into this statue.
        /// Never regenerated on reload or pawn rename.
        /// </summary>
        public bool TryAcceptPawn(Pawn pawn, string materialDef, string srcKey, string locationLabel)
        {
            if (pawn == null || pawn.Dead || pawn.Destroyed || innerContainer == null || innerContainer.Count > 0)
            {
                return false;
            }

            AsfrBodySizeSnapshot snapshot;
            bool hasValidSnapshot = AsfrAnimalRules.TryCaptureBodySizeSnapshot(pawn, out snapshot);
            if (AsfrAnimalRules.IsAnimalSubject(pawn) && !hasValidSnapshot)
            {
                return false;
            }

            // Ensure pawn is NOT also held in WorldPawns.
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(pawn))
            {
                Find.WorldPawns.RemovePawn(pawn);
            }

            bool added;
            if (pawn.Spawned)
            {
                int prevSuppressCarry = AsfrGearRelease.SuppressVanillaCarryDropForPawnId;
                AsfrGearRelease.SuppressVanillaCarryDropForPawnId = pawn.thingIDNumber;
                try
                {
                    if (pawn.jobs != null)
                    {
                        pawn.jobs.ClearQueuedJobs(false);
                        if (pawn.jobs.curJob != null)
                        {
                            pawn.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced, startNewJob: false, canReturnToPool: true);
                        }
                    }
                    pawn.DeSpawn(DestroyMode.Vanish);
                }
                finally
                {
                    AsfrGearRelease.SuppressVanillaCarryDropForPawnId = prevSuppressCarry;
                }

                added = innerContainer.TryAdd(pawn, false);
            }
            else if (pawn.holdingOwner != null)
            {
                int moved = pawn.holdingOwner.TryTransferToContainer(pawn, innerContainer, 1, false);
                added = moved == 1 && InnerPawn == pawn && pawn.holdingOwner == innerContainer;
            }
            else
            {
                added = innerContainer.TryAdd(pawn, false);
            }

            if (!added || InnerPawn != pawn || pawn.holdingOwner != innerContainer)
            {
                return false;
            }

            innerContainer.dontTickContents = true;
            originalPawnId = pawn.thingIDNumber;
            originalPawnNameSnapshot = pawn.Name != null ? pawn.Name.ToStringShort : (pawn.LabelShort ?? "?");
            if (hasValidSnapshot)
            {
                bodySizeSnapshot = snapshot.bodySize;
                bodySizeRaceBaseSnapshot = snapshot.raceBaseBodySize;
                bodySizeLifeStageFactorSnapshot = snapshot.lifeStageBodySizeFactor;
                bodySizeRaceDefNameSnapshot = snapshot.raceDefName ?? string.Empty;
                bodySizeKindDefNameSnapshot = snapshot.kindDefName ?? string.Empty;
                bodySizeLifeStageDefNameSnapshot = snapshot.lifeStageDefName ?? string.Empty;
                bodySizeSnapshotSource = snapshot.source ?? string.Empty;
                bodySizeSnapshotVersion = snapshot.version;
                bodySizeSnapshotIsAnimal = snapshot.isAnimal;
            }
            else
            {
                bodySizeSnapshot = 0f;
                bodySizeRaceBaseSnapshot = 0f;
                bodySizeLifeStageFactorSnapshot = 0f;
                bodySizeRaceDefNameSnapshot = string.Empty;
                bodySizeKindDefNameSnapshot = string.Empty;
                bodySizeLifeStageDefNameSnapshot = string.Empty;
                bodySizeSnapshotSource = string.Empty;
                bodySizeSnapshotVersion = 0;
                bodySizeSnapshotIsAnimal = false;
            }
            materialDefName = !string.IsNullOrEmpty(materialDef) && DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(materialDef) != null
                ? materialDef
                : AsfrSolidificationRules.DefaultMaterialDefName;
            sourceKey = string.IsNullOrEmpty(srcKey) ? AsfrSolidificationRules.SourceOtherKey : srcKey;
            sealedTick = AsfrSolidificationRules.CurrentTick;
            sealedLocationLabel = string.IsNullOrEmpty(locationLabel)
                ? MindExpansionText.T("MEASFR_Stand_Outdoors")
                : locationLabel;

            if (string.IsNullOrEmpty(statueUid))
            {
                statueUid = "MEASFR-ST-" + sealedTick + "-" + originalPawnId + "-" + (thingIDNumber & 0xFFFF).ToString("X4");
            }

            if (string.IsNullOrEmpty(artTitle))
            {
                string matLabel = MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(MaterialDefName));
                artTitle = MindExpansionText.T("MEASFR_Statue_ArtTitle", matLabel, originalPawnNameSnapshot);
            }

            if (string.IsNullOrEmpty(artDescription))
            {
                string matLabel = MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(MaterialDefName));
                string srcLabel = MindExpansionText.T(AsfrSolidificationRules.ResolveSourceLabelKey(sourceKey, MaterialDefName));
                artDescription = AsfrAnimalRules.IsAnimalSubject(pawn)
                    ? MindExpansionText.T(
                        "MEASFR_AnimalStatue_ArtDesc",
                        originalPawnNameSnapshot,
                        matLabel,
                        srcLabel,
                        sealedLocationLabel,
                        statueUid)
                    : MindExpansionText.T(
                        "MEASFR_Statue_ArtDesc",
                        originalPawnNameSnapshot,
                        matLabel,
                        srcLabel,
                        sealedLocationLabel,
                        statueUid);
            }

            ActiveByPawnId[originalPawnId] = this;
            RecordObjectiveEvent(
                "MEASFR_StatueEvt_Materialized",
                originalPawnNameSnapshot,
                sealedLocationLabel,
                MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(MaterialDefName)));

            if (pawn.Drawer != null && pawn.Drawer.renderer != null)
            {
                if (pawn.Drawer.renderer.flasher != null && LastDamageTickField != null)
                {
                    LastDamageTickField.SetValue(pawn.Drawer.renderer.flasher, -9999);
                }

                pawn.Drawer.renderer.SetAllGraphicsDirty();
            }

            InitializeDurabilityForNewStatue();
            return true;
        }

        /// <summary>
        /// Safely releases the exact single real Pawn back onto targetMap at dropCell.
        /// P0 Safety: Does NOT unbind any display stand until TryDrop succeeds!
        /// Returns previousStand so caller can rollback cleanly if BeginAntidoteRecovery fails.
        /// </summary>
        public bool TryReleasePawn(
            IntVec3 dropCell,
            Map targetMap,
            out Pawn releasedPawn,
            out Building_AsfrDisplayStand previousStand,
            ThingPlaceMode placeMode = ThingPlaceMode.Near)
        {
            releasedPawn = null;
            previousStand = null;
            Pawn p = InnerPawn;
            if (p == null || targetMap == null || !dropCell.InBounds(targetMap))
            {
                return false;
            }

            Building_AsfrDisplayStand stand;
            Building_AsfrDisplayStand.TryGetStandForStatue(this, out stand);

            Pawn dropped;
            if (!innerContainer.TryDrop(p, dropCell, targetMap, placeMode, out dropped))
            {
                return false;
            }

            if (dropped == null || !dropped.Spawned)
            {
                return false;
            }

            // Only release stand link AFTER TryDrop verified Pawn is spawned on map!
            previousStand = stand;
            if (stand != null)
            {
                stand.ReleaseDisplayedStatue();
            }

            ActiveByPawnId.Remove(originalPawnId);
            unsealDesignated = false;
            dropped.Rotation = Rotation;
            if (dropped.Drawer != null && dropped.Drawer.renderer != null)
            {
                dropped.Drawer.renderer.SetAllGraphicsDirty();
            }

            if (UnityData.IsInMainThread)
            {
                PortraitsCache.SetDirty(dropped);
            }

            if (Find.ColonistBar != null)
            {
                Find.ColonistBar.MarkColonistsDirty();
            }

            releasedPawn = dropped;
            return true;
        }

        /// <summary>
        /// Atomic rollback helper used by JobDriver_UnsealStatue when BeginAntidoteRecovery fails:
        /// returns the exact same Pawn cleanly back into this statue's sole ThingOwner and restores
        /// any previous display stand binding without losing identity or regenerating metadata.
        /// </summary>
        public bool TryReabsorbAfterFailedUnseal(Pawn pawn, Building_AsfrDisplayStand previousStand)
        {
            if (pawn == null || pawn.Dead || pawn.Destroyed || innerContainer == null || innerContainer.Count > 0)
            {
                return false;
            }

            if (pawn.Spawned)
            {
                pawn.DeSpawn(DestroyMode.Vanish);
            }

            bool added = innerContainer.TryAdd(pawn, false);
            if (!added || InnerPawn != pawn)
            {
                return false;
            }

            innerContainer.dontTickContents = true;
            ActiveByPawnId[originalPawnId] = this;
            if (previousStand != null && previousStand.Spawned && Spawned && Position == previousStand.Position)
            {
                previousStand.BindDisplayedStatue(this, "Rollback");
            }

            if (Find.ColonistBar != null)
            {
                Find.ColonistBar.MarkColonistsDirty();
            }

            return true;
        }

        public void RecordObjectiveEvent(string eventKey, string actorLabel, string locationLabel, string detail = "")
        {
            if (objectiveHistory == null)
            {
                objectiveHistory = new List<AsfrStatueHistoryEntry>();
            }

            AsfrStatueHistoryEntry entry = new AsfrStatueHistoryEntry
            {
                tick = AsfrSolidificationRules.CurrentTick,
                eventKey = eventKey ?? string.Empty,
                actorLabel = actorLabel ?? string.Empty,
                locationLabel = locationLabel ?? string.Empty,
                detail = detail ?? string.Empty
            };
            objectiveHistory.Add(entry);

            if (objectiveHistory.Count > MaxHistoryEntries)
            {
                objectiveHistory.RemoveRange(0, objectiveHistory.Count - MaxHistoryEntries);
            }

            // Reuse the actual success events already emitted by each subsystem. This mirrors
            // only a few protected facts; it neither emits a second event nor changes the
            // ordinary 24-entry list or the independent PendingExperience ledger.
            AsfrStatueMilestoneRules.AppendPreserved(ref milestoneHistory, entry, MaxMilestoneEntries);
        }

        /// <summary>
        /// Records one real interaction into the independent pending summary. The caller decides
        /// when an interaction actually completed; this only stores ThingID + name snapshot.
        /// </summary>
        public bool RecordPendingInteraction(
            AsfrStatueInteractionKind kind,
            Pawn actor,
            bool isPublicLocation,
            string locationLabel)
        {
            return RecordPendingInteraction(
                kind,
                actor,
                locationLabel,
                AsfrPendingContactEvidence.ForLegacyBoolean(isPublicLocation, locationLabel));
        }

        /// <summary>
        /// Records one completed real contact with explicit perception evidence. Only
        /// Touch/Wipe can enter the bounded subjective ledger. Silent display events remain
        /// in ObjectiveHistory only and never consume a subjective slot.
        /// </summary>
        public bool RecordPendingInteraction(
            AsfrStatueInteractionKind kind,
            Pawn actor,
            string locationLabel,
            AsfrPendingContactEvidence evidence)
        {
            if (actor == null || string.IsNullOrEmpty(statueUid))
            {
                return false;
            }

            // Only a humanlike actor recording an interaction with a humanlike sealed
            // original may enter the subjective pending ledger. Animal statues (including
            // the ordinary Touch path) and non-humanlike actors fail closed. Legacy saved
            // ledgers are left exactly as loaded; this gate applies only to new writes.
            if (!AsfrAnimalRules.IsHumanlikeSubjectiveParticipant(actor)
                || InnerPawn == null
                || !AsfrAnimalRules.IsHumanSubject(InnerPawn))
            {
                return false;
            }

            return PendingExperience.Record(
                kind,
                actor.thingIDNumber,
                actor.LabelShort ?? string.Empty,
                locationLabel,
                evidence != null ? evidence.ForParticipants(actor.thingIDNumber, originalPawnId) : null,
                AsfrSolidificationRules.CurrentTick);
        }

        /// <summary>
        /// Value snapshot used by JobDriver_UnsealStatue on its success-only handoff before this
        /// empty shell is destroyed. The original ledger stays intact on rollback paths.
        /// </summary>
        public AsfrStatuePendingExperienceSummary SnapshotPendingExperience()
        {
            return PendingExperience.Clone();
        }

        public float GetMaterialBeautyValue()
        {
            AsfrMaterialDef mat = MaterialDef;
            AsfrResolvedMaterialInfo info = mat != null ? mat.ResolvedInfo : null;
            if (info == null || !info.HasVanillaStuff)
            {
                return MaterialDefName == "MEASFR_Ice" ? 65f : 55f;
            }

            return Mathf.Round((35f + info.BeautyOffset) * info.BeautyFactor);
        }

        public float GetMaterialMarketValue()
        {
            AsfrMaterialDef mat = MaterialDef;
            AsfrResolvedMaterialInfo info = mat != null ? mat.ResolvedInfo : null;
            if (info == null || !info.HasVanillaStuff)
            {
                return 320f;
            }

            // Reference market value only; never used to infer material!
            return Mathf.Max(120f, Mathf.Round(220f + info.UnitMarketValue * (info.SmallVolume ? 35f : 25f)));
        }

        public override string LabelNoCount
        {
            get
            {
                string matLabel = MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(MaterialDefName));
                string name = !string.IsNullOrEmpty(originalPawnNameSnapshot)
                    ? originalPawnNameSnapshot
                    : (InnerPawn != null ? InnerPawn.LabelShort : "?");
                return MindExpansionText.T("MEASFR_Statue_Label", matLabel, name);
            }
        }

        public override string DescriptionFlavor
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                if (!string.IsNullOrEmpty(artTitle))
                {
                    sb.AppendLine(artTitle);
                }

                if (!string.IsNullOrEmpty(artDescription))
                {
                    sb.AppendLine(artDescription);
                }

                if (sb.Length == 0)
                {
                    return base.DescriptionFlavor;
                }

                return sb.ToString().TrimEnd();
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            // Alpha.1/Alpha.2 saves had tradeability=None so vanilla Thing.ExposeData omitted
            // <stackCount>; with tradeability=All vanilla reads a missing <stackCount> as 0.
            // Restore stackCount=1 for any legacy statue before Map.FinalizeLoading spawns it.
            if ((Scribe.mode == LoadSaveMode.LoadingVars || Scribe.mode == LoadSaveMode.PostLoadInit)
                && stackCount <= 0)
            {
                stackCount = 1;
            }
            Scribe_Deep.Look(ref innerContainer, "MEASFR_InnerContainer", this);
            Scribe_Values.Look(ref statueUid, "MEASFR_StatueUid", string.Empty);
            Scribe_Values.Look(ref originalPawnId, "MEASFR_OriginalPawnId", -1);
            Scribe_Values.Look(ref originalPawnNameSnapshot, "MEASFR_OriginalPawnName", string.Empty);
            Scribe_Values.Look(ref materialDefName, "MEASFR_MaterialDef", AsfrSolidificationRules.DefaultMaterialDefName);
            Scribe_Values.Look(ref sourceKey, "MEASFR_SourceKey", AsfrSolidificationRules.SourceOtherKey);
            Scribe_Values.Look(ref sealedTick, "MEASFR_SealedTick", 0);
            Scribe_Values.Look(ref sealedLocationLabel, "MEASFR_SealedLocation", string.Empty);
            Scribe_Values.Look(ref artTitle, "MEASFR_ArtTitle", string.Empty);
            Scribe_Values.Look(ref artDescription, "MEASFR_ArtDescription", string.Empty);
            Scribe_Values.Look(ref unsealDesignated, "MEASFR_UnsealDesignated", false);
            Scribe_Collections.Look(ref objectiveHistory, "MEASFR_ObjectiveHistory", LookMode.Deep);
            Scribe_Collections.Look(ref milestoneHistory, "MEASFR_MilestoneHistory", LookMode.Deep);
            Scribe_Deep.Look(ref pendingExperience, "MEASFR_PendingExperience");
            Scribe_Deep.Look(ref carryLedger, "MEASFR_CarryLedger");
            Scribe_Values.Look(ref bodySizeSnapshot, "MEASFR_BodySizeSnapshot", 0f);
            Scribe_Values.Look(ref bodySizeRaceBaseSnapshot, "MEASFR_BodySizeRaceBase", 0f);
            Scribe_Values.Look(ref bodySizeLifeStageFactorSnapshot, "MEASFR_BodySizeLifeStageFactor", 0f);
            Scribe_Values.Look(ref bodySizeRaceDefNameSnapshot, "MEASFR_BodySizeRaceDef", string.Empty);
            Scribe_Values.Look(ref bodySizeKindDefNameSnapshot, "MEASFR_BodySizeKindDef", string.Empty);
            Scribe_Values.Look(ref bodySizeLifeStageDefNameSnapshot, "MEASFR_BodySizeLifeStageDef", string.Empty);
            Scribe_Values.Look(ref bodySizeSnapshotSource, "MEASFR_BodySizeSource", string.Empty);
            Scribe_Values.Look(ref bodySizeSnapshotVersion, "MEASFR_BodySizeVersion", 0);
            Scribe_Values.Look(ref bodySizeSnapshotIsAnimal, "MEASFR_BodySizeIsAnimal", false);
            ExposeBattlefieldData();
            // One-time gear release state (partial class file). Old saves default to
            // NotApplicable + empty ledger and are never stripped on load.
            ExposeGearReleaseData();
            // Alpha.3 trade metadata (partial class file). Old saves default cleanly to
            // PlayerCreated / Player / None without mutating inner Pawn or forbidden state.
            ExposeTradeData();

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (innerContainer == null)
                {
                    innerContainer = new ThingOwner<Pawn>(this, true, LookMode.Deep);
                }

                innerContainer.dontTickContents = true;

                if (objectiveHistory == null)
                {
                    objectiveHistory = new List<AsfrStatueHistoryEntry>();
                }

                // Missing on old saves: initialize empty and never backfill from the old list.
                if (milestoneHistory == null)
                {
                    milestoneHistory = new List<AsfrStatueHistoryEntry>();
                }
                else
                {
                    AsfrStatueMilestoneRules.NormalizeAfterLoad(ref milestoneHistory, MaxMilestoneEntries);
                }

                // Old saves that never wrote this field start from an empty ledger; nothing is
                // reconstructed from ObjectiveHistory or localized text.
                if (pendingExperience == null)
                {
                    pendingExperience = new AsfrStatuePendingExperienceSummary();
                }

                if (carryLedger == null)
                {
                    carryLedger = new AsfrStatueCarryLedger();
                }

                if (InnerPawn != null)
                {
                    originalPawnId = InnerPawn.thingIDNumber;
                    ActiveByPawnId[originalPawnId] = this;
                }

                EnsureDurabilityMigratedAfterLoad();
            }
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            if (map != null)
            {
                List<Thing_AsfrLivingStatue> list;
                if (!StatuesByMap.TryGetValue(map, out list) || list == null)
                {
                    list = new List<Thing_AsfrLivingStatue>();
                    StatuesByMap[map] = list;
                }

                if (!list.Contains(this))
                {
                    list.Add(this);
                }
            }

            if (InnerPawn != null)
            {
                ActiveByPawnId[InnerPawn.thingIDNumber] = this;
                if (InnerPawn.Drawer != null && InnerPawn.Drawer.renderer != null)
                {
                    InnerPawn.Drawer.renderer.SetAllGraphicsDirty();
                }
            }

            // CoverGrid reads the shared ThingDef.fillPercent. The statue definition
            // deliberately keeps that shared value untouched; this instance registers
            // through the narrow 38-3B lifecycle/instance patches instead.
            if (map != null && map.coverGrid != null)
            {
                map.coverGrid.Register(this);
            }

            // Only real runtime spawns reconcile ownership; a cold reload never replays a pickup.
            if (!respawningAfterLoad && Scribe.mode == LoadSaveMode.Inactive)
            {
                // If a trader-owned statue lands on a map without going through PreTraded(PlayerBuys)
                // (e.g., trader/pack animal was attacked, downed, or killed), clear trader ownership so
                // it is protected as a world-dropped statue rather than trader stock.
                if (IsCurrentlyOwnedByTrader)
                {
                    MarkWorldDroppedFromTrader();
                }

                try
                {
                    int tick = AsfrSolidificationRules.CurrentTick;
                    if (tick > 0)
                    {
                        AsfrStatueCarryPerception.ReconcileCarryOwnership(this, tick);
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            Map oldMap = Map;
            bool preserveForMapSwap = mode == DestroyMode.WillReplace || GravshipUtility.generatingGravship;
            Building_AsfrDisplayStand stand;
            if (!preserveForMapSwap && Building_AsfrDisplayStand.TryGetStandForStatue(this, out stand))
            {
                stand.ReleaseDisplayedStatue();
            }

            if (oldMap != null)
            {
                List<Thing_AsfrLivingStatue> list;
                if (StatuesByMap.TryGetValue(oldMap, out list) && list != null)
                {
                    list.Remove(this);
                }

                if (oldMap.coverGrid != null)
                {
                    oldMap.coverGrid.DeRegister(this);
                }
            }

            base.DeSpawn(mode);
            // Leaving the map (or vanishing into off-map storage) is the last evidence we
            // have of an open carry; anything after it stays blank and never accrues.
            try
            {
                AsfrStatueCarryPerception.OnStatueLeftMap(this, AsfrSolidificationRules.CurrentTick);
            }
            catch (Exception)
            {
                // Evidence bookkeeping must never block the underlying spawn removal.
            }
        }

        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            // P0 Safety invariant: NEVER silently destroy a player/world statue that still contains a real Pawn!
            // Exception: legitimate trader stock disposal (TradeShip.Depart, Settlement restock, or
            // trader caravan discard) cleanly discards the trader-owned inner Pawn without leaking WorldPawns.
            if (InnerPawn != null)
            {
                Pawn trapped = InnerPawn;
                if (mode == DestroyMode.Vanish && (AsfrTradeLifecycle.InTraderStockDisposal || IsCurrentlyOwnedByTrader))
                {
                    DiscardInnerPawnForTraderStockDisposal(trapped);
                }
                else
                {
                    bool rescuedToMap = false;
                    if (mode != DestroyMode.Vanish)
                    {
                        Map dropMap = MapHeld;
                        IntVec3 dropPos = PositionHeld;
                        if (dropMap != null && dropPos.IsValid)
                        {
                            Pawn rescued;
                            Building_AsfrDisplayStand _;
                            rescuedToMap = TryReleasePawn(dropPos, dropMap, out rescued, out _) && rescued != null && rescued.Spawned;
                        }
                    }

                    // If release to map failed (or unexpected Vanish with a trapped Pawn), hand off sole
                    // ownership cleanly to WorldPawns (KeepForever) so the real Pawn is NEVER lost!
                    if (!rescuedToMap && InnerPawn != null)
                    {
                        innerContainer.Remove(trapped);
                        if (Find.WorldPawns != null && !Find.WorldPawns.Contains(trapped))
                        {
                            Find.WorldPawns.PassToWorld(trapped, RimWorld.Planet.PawnDiscardDecideMode.KeepForever);
                        }

                        Log.Warning("[ASFR] Protected trapped pawn " + trapped.LabelShort
                            + " via KeepForever handoff during statue Destroy(" + mode + ").");
                    }
                }
            }

            if (originalPawnId >= 0)
            {
                Thing_AsfrLivingStatue mapped;
                if (ActiveByPawnId.TryGetValue(originalPawnId, out mapped) && mapped == this)
                {
                    ActiveByPawnId.Remove(originalPawnId);
                }
            }

            base.Destroy(mode);
        }

        /// <summary>
        /// Real external damage reduces only this shell through DamageWorker.Apply.
        /// Once that worker has put HitPoints at zero it calls this virtual Kill with
        /// the original DamageInfo. Only then may the still-owned original die through
        /// the same vanilla Pawn.Kill settlement used by #35. Destroy alone, an empty
        /// shell, a non-damage Kill caller or an internal rollback never reaches death.
        /// </summary>
        public override void Kill(DamageInfo? dinfo, Hediff exactCulprit)
        {
            if (HasInnerPawn && AsfrStatueShatterRuntime.IsLethalRealDamage(this, dinfo))
            {
                AsfrStatueShatterRuntime.TryShatterFromLethalDamage(this, dinfo.Value, exactCulprit);
                return;
            }

            base.Kill(dinfo, exactCulprit);
        }

        public override void DynamicDrawPhaseAt(DrawPhase phase, Vector3 drawLoc, bool flip = false)
        {
            Pawn inner = InnerPawn;
            if (inner != null && inner.Drawer != null && inner.Drawer.renderer != null)
            {
                Vector3 pos = drawLoc;
                pos.y = AltitudeLayer.Pawn.AltitudeFor() + 0.01f;
                inner.Drawer.renderer.DynamicDrawPhaseAt(phase, pos, Rotation, true);
                return;
            }

            base.DynamicDrawPhaseAt(phase, drawLoc, flip);
        }

        public override string GetInspectString()
        {
            StringBuilder sb = new StringBuilder(base.GetInspectString());
            if (sb.Length > 0) sb.AppendLine();

            string matLabel = MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(MaterialDefName));
            sb.AppendLine(MindExpansionText.T(
                "MEASFR_Statue_InspectCore",
                matLabel,
                Mathf.RoundToInt(GetMaterialBeautyValue())));

            int effectiveMaxHitPoints = EffectiveMaxHitPoints;
            sb.AppendLine(MindExpansionText.T(
                "MEASFR_Statue_InspectDurability",
                HitPoints,
                effectiveMaxHitPoints));
            if (HitPoints > 0)
            {
                if (HitPoints >= effectiveMaxHitPoints)
                {
                    sb.AppendLine(MindExpansionText.T("MEASFR_Statue_InspectUnsealRiskFull"));
                }
                else
                {
                    sb.AppendLine(MindExpansionText.T(
                        "MEASFR_Statue_InspectUnsealRisk",
                        AsfrUnsealRiskRuntime.CurrentChanceText(this)));
                    sb.AppendLine(MindExpansionText.T(
                        HasUsableUnsealRiskConsent
                            ? "MEASFR_Statue_InspectUnsealRiskConfirmed"
                            : "MEASFR_Statue_InspectUnsealRiskAwaiting"));
                }
            }

            if (!string.IsNullOrEmpty(artTitle))
            {
                sb.AppendLine(MindExpansionText.T("MEASFR_Statue_InspectArt", artTitle));
            }

            sb.Append(MindExpansionText.T(
                "MEASFR_Statue_InspectOrigin",
                MindExpansionText.T(AsfrSolidificationRules.ResolveSourceLabelKey(sourceKey, MaterialDefName)),
                sealedLocationLabel,
                objectiveHistory != null ? objectiveHistory.Count : 0,
                MaxHistoryEntries));

            AsfrStatueHistoryInspect.Append(sb, milestoneHistory, objectiveHistory);

            AsfrTimedRecoveryRecord timedRecord =
                GameComponent_AsfrTimedRecovery.FindRecordStatic(this);
            if (timedRecord != null)
            {
                int now = AsfrSolidificationRules.CurrentTick;
                string remaining = AsfrRingRules.FormatRemaining(now, timedRecord.dueTick);
                sb.AppendLine();
                sb.Append(remaining != null
                    ? remaining
                    : MindExpansionText.T(AsfrRingRules.StatueInspectWaiting));
            }

            if (unsealDesignated)
            {
                sb.AppendLine();
                sb.Append(MindExpansionText.T("MEASFR_Statue_InspectUnsealQueued"));
            }

            return sb.ToString().TrimEnd();
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos())
            {
                yield return g;
            }

            if (!HasInnerPawn || !Spawned || Map == null)
            {
                yield break;
            }

            Command_Toggle unsealToggle = new Command_Toggle
            {
                defaultLabel = MindExpansionText.T(
                    unsealDesignated && NeedsUnsealRiskConfirmation
                        ? "MEASFR_Gizmo_ReconfirmRisk_Label"
                        : "MEASFR_Gizmo_UnsealStatue_Label"),
                defaultDesc = MindExpansionText.T(
                    "MEASFR_Gizmo_UnsealStatue_DescWithRisk",
                    AsfrUnsealRiskRuntime.InlineRiskSummary(this)),
                icon = UnsealIcon,
                isActive = () => unsealDesignated,
                toggleAction = delegate { AsfrUnsealRiskRuntime.HandleGizmoToggle(this); }
            };
            yield return unsealToggle;

            yield return new Command_Action
            {
                defaultLabel = MindExpansionText.T("MEASFR_Gizmo_RotateStatue_Label"),
                defaultDesc = MindExpansionText.T("MEASFR_Gizmo_RotateStatue_Desc"),
                icon = RotateIcon,
                action = delegate
                {
                    Rotation = Rotation.Rotated(RotationDirection.Clockwise);
                }
            };

            // Read-only pawn profile inspector (no generic eject bypass!)
            yield return new Command_Action
            {
                defaultLabel = MindExpansionText.T("MEASFR_Gizmo_InspectInnerPawn_Label"),
                defaultDesc = MindExpansionText.T("MEASFR_Gizmo_InspectInnerPawn_Desc"),
                icon = InfoIcon,
                action = delegate
                {
                    if (InnerPawn != null)
                    {
                        Find.WindowStack.Add(new Dialog_InfoCard(InnerPawn));
                    }
                }
            };
        }

        public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Pawn selPawn)
        {
            foreach (FloatMenuOption opt in base.GetFloatMenuOptions(selPawn))
            {
                yield return opt;
            }

            if (selPawn == null || !selPawn.IsColonistPlayerControlled || !Spawned || Map == null || !HasInnerPawn)
            {
                yield break;
            }

            string failReason;
            Thing antidote = JobDriver_UnsealStatue.FindBestAntidote(selPawn, this, out failReason);
            if (!string.IsNullOrEmpty(failReason))
            {
                yield return new FloatMenuOption(
                    MindExpansionText.T("MEASFR_Float_UnsealStatue_Disabled", LabelShort, failReason),
                    null);
            }
            else if (antidote != null)
            {
                Thing chosenAntidote = antidote;
                yield return new FloatMenuOption(
                    AsfrUnsealRiskRuntime.FloatMenuLabel(this),
                    delegate
                    {
                        AsfrUnsealRiskRuntime.RequestOrConfirm(this, delegate
                        {
                            if (selPawn == null
                                || selPawn.Destroyed
                                || selPawn.Dead
                                || selPawn.jobs == null
                                || Destroyed
                                || !Spawned
                                || !HasInnerPawn
                                || !CanAttemptUnsealNow
                                || chosenAntidote == null
                                || chosenAntidote.Destroyed
                                || !chosenAntidote.Spawned)
                            {
                                return;
                            }

                            Job job = JobDriver_UnsealStatue.CreateJob(this, chosenAntidote);
                            if (job != null)
                            {
                                unsealDesignated = true;
                                selPawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                            }
                        });
                });
            }

            if (AsfrStatueRepairRules.CanStartRepairNow(selPawn, this, true))
            {
                yield return new FloatMenuOption(
                    MindExpansionText.T("MEASFR_Float_PrioritizeRepairStatue", LabelShort),
                    delegate
                    {
                        if (!AsfrStatueRepairRules.CanStartRepairNow(selPawn, this, true))
                        {
                            return;
                        }

                        JobDef repairDef = DefDatabase<JobDef>.GetNamedSilentFail(
                            AsfrSolidificationRules.RepairStatueJobDefName);
                        if (repairDef == null)
                        {
                            return;
                        }

                        Job repairJob = JobMaker.MakeJob(repairDef, this);
                        repairJob.playerForced = true;
                        selPawn.jobs.TryTakeOrderedJob(
                            repairJob,
                            JobTag.Misc);
                    });
            }

            // Alpha.3 Task A: Reclamation menu runs BEFORE the adult-humanlike interaction gate
            // so eligible animal statues show "Decompose statue" (or explicit disabled reason),
            // while children, mechanoids, insects, and mutants remain strictly excluded.
            if (AsfrReclamationRules.IsReclamationSubjectKindEligible(InnerPawn))
            {
                foreach (FloatMenuOption reclaimOption in AsfrReclamationUi.GetFloatMenuOptions(selPawn, this))
                {
                    yield return reclaimOption;
                }
            }

            if (!AsfrAnimalRules.IsHumanSubject(InnerPawn))
            {
                yield break;
            }

            yield return new FloatMenuOption(
                MindExpansionText.T("MEASFR_Float_AdmireStatue", LabelShort),
                delegate
                {
                    Job job = JobDriver_AdmireSealedPawn.TryCreateJobForStatue(selPawn, this);
                    if (job != null)
                    {
                        selPawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                    }
                });

            yield return JobDriver_TouchLivingStatue.CreateFloatMenuOption(selPawn, this);
            yield return JobDriver_WhisperToLivingStatue.CreateFloatMenuOption(selPawn, this);
        }

        public static bool IsUnsealResearched()
        {
            ResearchProjectDef research = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ResearchDefName);
            return research != null && research.IsFinished;
        }

        private static Texture2D UnsealIcon
        {
            get
            {
                if (cachedUnsealIcon == null)
                {
                    cachedUnsealIcon = ContentFinder<Texture2D>.Get(
                        "Things/Item/Resource/MEASFR_ResonanceAntidote/MEASFR_ResonanceAntidote_a",
                        false) ?? BaseContent.WhiteTex;
                }

                return cachedUnsealIcon;
            }
        }

        private static Texture2D RotateIcon
        {
            get
            {
                if (cachedRotateIcon == null)
                {
                    cachedRotateIcon = ContentFinder<Texture2D>.Get("UI/Widgets/RotRight", false)
                        ?? BaseContent.WhiteTex;
                }

                return cachedRotateIcon;
            }
        }

        private static Texture2D InfoIcon
        {
            get
            {
                if (cachedInfoIcon == null)
                {
                    cachedInfoIcon = ContentFinder<Texture2D>.Get("UI/Buttons/InfoButton", false)
                        ?? BaseContent.WhiteTex;
                }

                return cachedInfoIcon;
            }
        }
    }
}
