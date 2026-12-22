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
    /// <summary>
    /// R6 38-1 wall-backed solidification ring. It is a non-edifice attachment (the same
    /// footprint convention as WallLamp): the building occupies one passable cell in
    /// front of its facing wall, the panel is part of that cell's art, and a Pawn can
    /// stand at the centre. Static directional art is supplied for R6. Rendering is
    /// intentionally not animated here; AsfrRingVisualPipeline exposes the progress/layer
    /// entry that 38-2 can consume without changing this gameplay state model.
    /// </summary>
    public class Building_AsfrSolidificationRing : Building
    {
        private string selectedMaterialDefName = AsfrSolidificationRules.DefaultMaterialDefName;
        private int requestSequence;
        private AsfrRingRequest activeRequest;
        private Pawn cachedRequester;
        private static Texture2D cachedIcon;
        private bool requestCommitInProgress;
        private int previewTravelSequence = -1;
        private float previewTravelZ = 1.46875f;

        public string SelectedMaterialDefName
        {
            get
            {
                if (!AsfrRingRules.IsSupportedMaterial(selectedMaterialDefName))
                {
                    selectedMaterialDefName = AsfrSolidificationRules.DefaultMaterialDefName;
                }

                return selectedMaterialDefName;
            }
        }

        public AsfrRingRequest ActiveRequest
        {
            get { return activeRequest; }
        }

        public bool HasActiveRequest
        {
            get { return activeRequest != null; }
        }

        public int RequestSequence
        {
            get { return requestSequence; }
        }

        public float RingLiftProgress01
        {
            get { return activeRequest != null ? activeRequest.Progress01 : 0f; }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(
                ref selectedMaterialDefName,
                "MEASFR_Ring_SelectedMaterial",
                AsfrSolidificationRules.DefaultMaterialDefName);
            Scribe_Values.Look(ref requestSequence, "MEASFR_Ring_RequestSequence", 0);
            Scribe_Deep.Look(ref activeRequest, "MEASFR_Ring_ActiveRequest");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (!AsfrRingRules.IsSupportedMaterial(selectedMaterialDefName))
                {
                    selectedMaterialDefName = AsfrSolidificationRules.DefaultMaterialDefName;
                }

                if (requestSequence < 0)
                {
                    requestSequence = 0;
                }

                if (activeRequest == null
                    || activeRequest.sequence != requestSequence
                    || activeRequest.ringThingId != thingIDNumber
                    || !AsfrRingRules.IsSupportedMaterial(activeRequest.materialDefName)
                    || activeRequest.requesterPawnId < 0
                    || string.IsNullOrEmpty(activeRequest.requestId)
                    || !AsfrRingGeometry.FootprintContains(
                        Position,
                        Rotation,
                        activeRequest.workCell))
                {
                    activeRequest = null;
                    cachedRequester = null;
                    previewTravelSequence = -1;
                    return;
                }

                activeRequest.workTicksDone = Math.Max(
                    0,
                    Math.Min(AsfrRingRules.OperationTicks, activeRequest.workTicksDone));
            }
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            cachedRequester = null;
            previewTravelSequence = -1;
            requestCommitInProgress = false;
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            // Wall removal / deconstruction / minification cancels an unfinished trial
            // without touching the Pawn, gear or any existing ledger. The Job's next
            // fail check sees no matching request and ends with no materialization.
            if (!requestCommitInProgress)
            {
                activeRequest = null;
                cachedRequester = null;
            }
            previewTravelSequence = -1;
            base.DeSpawn(mode);
        }

        protected override void Tick()
        {
            base.Tick();
            if (requestCommitInProgress
                || activeRequest == null
                || !Spawned
                || Map == null
                || Destroyed)
            {
                return;
            }

            Pawn requester = GetRequester();
            if (requester == null)
            {
                CancelActiveRequest(AsfrRingRules.ReasonStaleRequest, false, true);
                return;
            }

            if (!HasCurrentOrQueuedRequestJob(requester, activeRequest))
            {
                CancelActiveRequest(AsfrRingRules.ReasonInterrupted, false, true);
                return;
            }

            string reason;
            if (!ValidateForApproach(requester, activeRequest.sequence, out reason))
            {
                CancelActiveRequest(reason, true, true);
            }
        }

        /// <summary>
        /// R7 38-2 realtime ownership. When (and only when) the original Pawn is at the
        /// locked work cell of this active job, the building owns the whole five-layer
        /// draw in one call sequence: fixed back, moving arc back, the original Pawn's
        /// one render with a below-rim material overlay, moving arc front, fixed front.
        /// Otherwise the ordinary static Graphic_Multi idle drawing is used.
        /// </summary>
        public override void DynamicDrawPhaseAt(DrawPhase phase, Vector3 drawLoc, bool flip = false)
        {
            if (phase == DrawPhase.Draw && activeRequest != null && Spawned && !Destroyed)
            {
                AsfrRingRenderState state = AsfrRingVisualPipeline.GetRenderState(this);
                if (state.PreviewActive)
                {
                    AsfrRingScanRenderer.DrawPreview(this, drawLoc, state);
                    return;
                }
            }

            base.DynamicDrawPhaseAt(phase, drawLoc, flip);
        }

        internal void SetPreviewTravelZ(int sequence, float travelZ)
        {
            if (travelZ <= 0f || float.IsNaN(travelZ) || float.IsInfinity(travelZ))
            {
                return;
            }

            previewTravelSequence = sequence;
            previewTravelZ = travelZ;
        }

        internal float GetPreviewTravelZ(int sequence, float fallback)
        {
            return previewTravelSequence == sequence && previewTravelZ > 0f
                ? previewTravelZ
                : fallback;
        }

        internal bool TryGetActiveRequest(
            Pawn requester,
            int carriedSequence,
            out AsfrRingRequest request,
            out string reasonKey)
        {
            request = null;
            reasonKey = null;
            if (activeRequest == null)
            {
                reasonKey = AsfrRingRules.ReasonWithdrawn;
                return false;
            }

            if (!AsfrRingRules.IsUsableRequest(
                    activeRequest,
                    carriedSequence,
                    thingIDNumber,
                    requester))
            {
                reasonKey = AsfrRingRules.ReasonStaleRequest;
                return false;
            }

            if (Destroyed || !Spawned || Map == null)
            {
                reasonKey = AsfrRingRules.ReasonNoRing;
                return false;
            }

            if (Map.uniqueID != activeRequest.mapUniqueId
                || requester.Map != Map
                || requester.thingIDNumber != activeRequest.requesterPawnId)
            {
                reasonKey = AsfrRingRules.ReasonWrongMap;
                return false;
            }

            request = activeRequest;
            return true;
        }

        private bool IsRequestJob(Job job, AsfrRingRequest request)
        {
            return job != null
                && job.def != null
                && string.Equals(job.def.defName, AsfrRingRules.RingJobDefName, StringComparison.Ordinal)
                && job.count == request.sequence
                && ReferenceEquals(job.targetA.Thing, this);
        }

        /// <summary>
        /// TryTakeOrderedJob may queue behind a non-interruptible current job. A request
        /// is still ours while its exact sequence is either the current Job or present in
        /// the public vanilla jobQueue; any other state is an interruption and cancels.
        /// </summary>
        private bool HasCurrentOrQueuedRequestJob(Pawn requester, AsfrRingRequest request)
        {
            if (requester == null
                || requester.jobs == null
                || request == null)
            {
                return false;
            }

            if (IsRequestJob(requester.CurJob, request))
            {
                return true;
            }

            JobQueue queue = requester.jobs.jobQueue;
            if (queue == null)
            {
                return false;
            }

            for (int i = 0; i < queue.Count; i++)
            {
                QueuedJob queued = queue[i];
                if (queued != null && IsRequestJob(queued.job, request))
                {
                    return true;
                }
            }

            return false;
        }

        internal bool ValidateForApproach(Pawn requester, int sequence, out string reasonKey)
        {
            AsfrRingRequest request;
            if (!TryGetActiveRequest(requester, sequence, out request, out reasonKey))
            {
                return false;
            }

            if (!AsfrRingRuntime.TryGetHardEligibilityReason(requester, out reasonKey))
            {
                return false;
            }

            if (!requester.Spawned || requester.Map != Map)
            {
                reasonKey = AsfrRingRules.ReasonWrongMap;
                return false;
            }

            if (!AsfrRingRuntime.ValidateSite(this, out reasonKey, requester))
            {
                return false;
            }

            if (!AsfrRingRuntime.IsFootprintOpen(this, requester, out reasonKey))
            {
                return false;
            }

            // R8: the pre-scan strip must be possible before the Pawn can enter
            // work. A sealed-off ring, locked gear or destroy-on-drop gear cancels
            // with an explicit reason instead of silently falling back inside.
            if (!AsfrRingStripService.TryPreflight(requester, this, out reasonKey))
            {
                return false;
            }

            return true;
        }

        internal bool ValidateForWork(Pawn requester, int sequence, out string reasonKey)
        {
            if (!ValidateForApproach(requester, sequence, out reasonKey))
            {
                return false;
            }

            AsfrRingRequest request = activeRequest;
            if (request == null
                || requester.Map != Map
                || requester.Position != request.workCell
                || !AsfrRingGeometry.FootprintContains(Position, Rotation, request.workCell))
            {
                reasonKey = AsfrRingRules.ReasonCenterOccupied;
                return false;
            }

            return true;
        }

        internal bool AdvanceWork(Pawn requester, int sequence, int delta)
        {
            AsfrRingRequest request;
            string reason;
            if (!TryGetActiveRequest(requester, sequence, out request, out reason)
                || request.sequence != requestSequence
                || delta <= 0
                || !ValidateForWork(requester, sequence, out reason))
            {
                return false;
            }

            request.workTicksDone = AsfrRingRules.AdvanceEffectiveWork(
                request.workTicksDone,
                delta);
            return request.workTicksDone >= AsfrRingRules.OperationTicks;
        }

        internal bool ValidateForCommit(Pawn requester, int sequence, out string reasonKey)
        {
            if (!ValidateForWork(requester, sequence, out reasonKey))
            {
                return false;
            }

            AsfrRingRequest request = activeRequest;
            if (request == null || request.workTicksDone < AsfrRingRules.OperationTicks)
            {
                reasonKey = AsfrRingRules.ReasonNotEnoughWork;
                return false;
            }

            if (!AsfrRingRules.IsSupportedMaterial(request.materialDefName))
            {
                reasonKey = AsfrRingRules.ReasonMaterialInvalid;
                return false;
            }

            IntVec3 _;
            if (!AsfrRingGeometry.FootprintContains(Position, Rotation, request.workCell)
                || !GameComponent_AsfrMigration.TryValidateRingMaterializationCell(
                    this,
                    request.workCell,
                    out _,
                    requester))
            {
                reasonKey = AsfrRingRules.ReasonNoStatueCell;
                return false;
            }

            if (!AsfrRingRuntime.TryPreflightGear(requester, Map, request.workCell, out reasonKey))
            {
                return false;
            }

            return true;
        }

        internal bool TryCompleteRequest(Pawn requester, int sequence)
        {
            if (requestCommitInProgress)
            {
                return false;
            }

            string reasonKey;
            if (!ValidateForCommit(requester, sequence, out reasonKey))
            {
                CancelActiveRequest(reasonKey ?? AsfrRingRules.ReasonStaleRequest, true, true);
                return false;
            }

            AsfrRingRequest request = activeRequest;
            if (request == null)
            {
                return false;
            }

            requestCommitInProgress = true;
            string material = request.materialDefName;
            IntVec3 workCell = request.workCell;
            int pawnId = requester.thingIDNumber;
            int priorSuppress = GameComponent_AsfrMigration.SuppressMaterializationForPawnId;
            GameComponent_AsfrMigration.SuppressMaterializationForPawnId = pawnId;

            try
            {
                Hediff_AsfrSolidification solid;
                if (!AsfrApi.TryStageRingSolidification(requester, material, out solid, out reasonKey))
                {
                    requestCommitInProgress = false;
                    CancelActiveRequest(reasonKey ?? AsfrRingRules.ReasonInternalFailure, false, true);
                    return false;
                }

                // R7 P0 defect fix: suppression covers ONLY the deferred staging call
                // (to keep automatic migration from reacting to the temporary sealed
                // Hediff). The explicit exact-origin materialization below must pass
                // TryMaterializePawn's own SuppressMaterializationForPawnId guard.
                // Restore immediately before that call; the outer finally still
                // restores it on every exception/early-return path.
                GameComponent_AsfrMigration.SuppressMaterializationForPawnId = priorSuppress;

                // P1: align requester and materialized statue with the ring's open front
                // (Rotation.Opposite: North-wall ring faces South toward the player).
                requester.Rotation = Rotation.Opposite;

                Thing_AsfrLivingStatue created = null;
                bool materialized = false;
                try
                {
                    materialized = GameComponent_AsfrMigration.TryMaterializePawn(
                        requester,
                        out created,
                        Map,
                        workCell,
                        this);
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Solidification ring materialization threw for "
                        + requester.LabelShort + ": " + ex.GetType().Name + ": " + ex.Message);
                }

                bool exactOriginal = materialized
                    && created != null
                    && !created.Destroyed
                    && created.Spawned
                    && created.Map == Map
                    && created.Position == workCell
                    && created.HasInnerPawn
                    && ReferenceEquals(created.InnerPawn, requester)
                    && created.OriginalPawnId == pawnId;
                bool recoveryCustodyFallback = false;
                if (!exactOriginal && !materialized)
                {
                    // Existing migration safety net: if both map placement and immediate
                    // rollback failed, the complete sealed statue is persisted in
                    // RecoveryCustody instead of losing the original. In that one case
                    // the original is already irrevocably materialized; finish the normal
                    // commit/timer so it cannot strand as a half-initialized sealed statue.
                    Thing_AsfrLivingStatue held;
                    if (Thing_AsfrLivingStatue.TryGetStatueForPawn(requester, out held)
                        && held != null
                        && !held.Destroyed
                        && held.HasInnerPawn
                        && ReferenceEquals(held.InnerPawn, requester))
                    {
                        created = held;
                        recoveryCustodyFallback = true;
                    }
                }

                if (!exactOriginal && !recoveryCustodyFallback)
                {
                    // With ThingPlaceMode.Direct the ring path never accepts an adjacent
                    // fallback as success. If the Pawn was not moved into a statue, the
                    // staged hediff is removed before any history/feedback is committed.
                    // Only remove the staged Hediff when the original person is still
                    // unowned by any statue. In the existing double-failure fallback the
                    // migration component may already hold the intact sealed statue in
                    // RecoveryCustody; stripping its Hediff there would corrupt that
                    // safety net even though createdStatue is not returned on failure.
                    if (!Thing_AsfrLivingStatue.IsPawnMaterialized(requester))
                    {
                        AsfrApi.RollbackStagedRingSolidification(requester, solid);
                    }

                    requestCommitInProgress = false;
                    CancelActiveRequest(
                        created != null && !created.Destroyed
                            ? AsfrRingRules.ReasonNoStatueCell
                            : AsfrRingRules.ReasonInternalFailure,
                        false,
                        true);
                    return false;
                }

                if (recoveryCustodyFallback)
                {
                    Log.Warning("[ASFR] Ring materialization used the existing persistent RecoveryCustody fallback for uid="
                        + created.StatueUid + "; timer/wait-for-landing remains active.");
                }

                // The exact original is now exclusively held by exactly one statue at the
                // ring centre. Commit the history/mental/seal notifications only now.
                bool committed;
                string commitError;
                AsfrApi.CommitRingSolidification(requester, solid, out committed, out commitError);
                if (!committed)
                {
                    Log.Error("[ASFR] Solidification ring materialized but deferred seal commit reported: "
                        + commitError + " for uid=" + created.StatueUid);
                }

                int now = AsfrSolidificationRules.CurrentTick;
                string timerError;
                if (!GameComponent_AsfrTimedRecovery.ScheduleFor(created, request, now, out timerError))
                {
                    Log.Error("[ASFR] Solidification ring materialized but timed recovery could not be scheduled for uid="
                        + created.StatueUid + ": " + timerError);
                }

                activeRequest = null;
                cachedRequester = null;
                previewTravelSequence = -1;
                requestCommitInProgress = false;
                string completedText = MindExpansionText.T(
                    AsfrRingRules.MessageCompleted,
                    created.InnerPawn != null ? created.LabelShort : (requester.LabelShort ?? "?"),
                    MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(material)));
                if (created.Spawned)
                {
                    Messages.Message(completedText, created, MessageTypeDefOf.PositiveEvent, false);
                }
                else
                {
                    Messages.Message(completedText, MessageTypeDefOf.NeutralEvent, false);
                }
                return true;
            }
            finally
            {
                requestCommitInProgress = false;
                GameComponent_AsfrMigration.SuppressMaterializationForPawnId = priorSuppress;
            }
        }

        internal bool TryRequestFrom(Pawn requester, out string reasonKey)
        {
            reasonKey = null;
            if (requester == null)
            {
                reasonKey = AsfrRingRules.ReasonNotPlayerColonist;
                return false;
            }

            if (Destroyed || !Spawned || Map == null || Faction != Faction.OfPlayer)
            {
                reasonKey = AsfrRingRules.ReasonNoRing;
                NotifyRejected(requester, reasonKey);
                return false;
            }

            if (activeRequest != null)
            {
                reasonKey = AsfrRingRules.ReasonBusy;
                NotifyRejected(requester, reasonKey);
                return false;
            }

            string material = SelectedMaterialDefName;
            if (!AsfrRingRules.IsSupportedMaterial(material))
            {
                reasonKey = AsfrRingRules.ReasonMaterialInvalid;
                NotifyRejected(requester, reasonKey);
                return false;
            }

            if (!AsfrRingRuntime.TryGetHardEligibilityReason(requester, out reasonKey)
                || !AsfrRingRuntime.ValidateSite(this, out reasonKey, requester)
                || !AsfrRingRuntime.IsFootprintOpen(this, requester, out reasonKey))
            {
                NotifyRejected(requester, reasonKey);
                return false;
            }

            IntVec3 workCell;
            if (!AsfrRingRuntime.TrySelectWorkCell(this, requester, out workCell, out reasonKey)
                || !AsfrRingRuntime.TryPreflightGear(requester, Map, workCell, out reasonKey)
                || !AsfrRingStripService.TryPreflight(requester, this, out reasonKey))
            {
                NotifyRejected(requester, reasonKey);
                return false;
            }

            float joyLevel;
            string consentReason;
            bool accepted = AsfrRingRuntime.TryEvaluateWillingness(
                requester,
                this,
                material,
                out consentReason,
                out joyLevel);
            if (!accepted)
            {
                reasonKey = consentReason;
                NotifyRejected(requester, reasonKey);
                return false;
            }

            int nextSequence = requestSequence + 1;
            if (nextSequence <= 0)
            {
                nextSequence = 1;
            }

            AsfrRingRequest draft = new AsfrRingRequest
            {
                requestId = thingIDNumber + ":" + nextSequence,
                sequence = nextSequence,
                requesterPawnId = requester.thingIDNumber,
                requesterNameSnapshot = requester.LabelShort ?? string.Empty,
                ringThingId = thingIDNumber,
                mapUniqueId = Map.uniqueID,
                materialDefName = material,
                createdTick = AsfrSolidificationRules.CurrentTick,
                workTicksDone = 0,
                workCell = workCell,
                consentJoyLevel = joyLevel,
                consentReasonKey = consentReason
            };
            requestSequence = nextSequence;
            activeRequest = draft;
            cachedRequester = requester;
            previewTravelSequence = -1;

            Job job = JobDriver_UseSolidificationRing.CreateJob(this, requester, nextSequence);
            if (job == null
                || requester.jobs == null
                || !requester.jobs.TryTakeOrderedJob(job, JobTag.Misc))
            {
                activeRequest = null;
                cachedRequester = null;
                previewTravelSequence = -1;
                reasonKey = AsfrRingRules.ReasonJobRejected;
                NotifyRejected(requester, reasonKey);
                return false;
            }

            Messages.Message(
                MindExpansionText.T(
                    AsfrRingRules.MessageAccepted,
                    requester.LabelShort ?? "?",
                    MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(material))),
                requester,
                MessageTypeDefOf.NeutralEvent,
                false);
            return true;
        }

        internal bool CancelActiveRequest(string reasonKey, bool stopJob, bool notify)
        {
            if (requestCommitInProgress)
            {
                return false;
            }

            AsfrRingRequest request = activeRequest;
            if (request == null)
            {
                return false;
            }

            Pawn requester = GetRequester();
            activeRequest = null;
            cachedRequester = null;
            previewTravelSequence = -1;
            if (stopJob && requester != null && requester.jobs != null)
            {
                try
                {
                    Job current = requester.CurJob;
                    if (IsRequestJob(current, request))
                    {
                        requester.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                    }

                    JobQueue queue = requester.jobs.jobQueue;
                    if (queue != null && queue.Count > 0)
                    {
                        // Remove only this exact still-queued request and let vanilla
                        // clean its reservations; unrelated queued player orders stay.
                        queue.RemoveAll(
                            requester,
                            delegate(Job queuedJob)
                            {
                                return IsRequestJob(queuedJob, request);
                            });
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning("[ASFR] Solidification ring job cancel warning: "
                        + ex.GetType().Name + ": " + ex.Message);
                }
            }

            if (notify)
            {
                string pawnName = request.requesterNameSnapshot;
                if (string.IsNullOrEmpty(pawnName) && requester != null)
                {
                    pawnName = requester.LabelShort;
                }

                if (string.IsNullOrEmpty(pawnName)) pawnName = "?";
                string reason = string.IsNullOrEmpty(reasonKey)
                    ? AsfrRingRules.ReasonWithdrawn
                    : reasonKey;
                Messages.Message(
                    MindExpansionText.T(
                        AsfrRingRules.MessageWithdrawn,
                        pawnName,
                        MindExpansionText.T(reason)),
                    MessageTypeDefOf.NeutralEvent,
                    false);
            }

            return true;
        }

        /// <summary>
        /// True only when this exact requester's CURRENT job is this ring's active
        /// sequence and the original Pawn is physically standing on the locked work
        /// cell. Walking/queued/withdrawn/other-job pawns never get the visual offset
        /// or layered scan preview; the Pawn is never moved for rendering.
        /// </summary>
        internal bool IsPreviewRequester(Pawn requester)
        {
            AsfrRingRequest request = activeRequest;
            return request != null
                && requester != null
                && requester.thingIDNumber == request.requesterPawnId
                && requester.Spawned
                && requester.Map == Map
                && requester.Position == request.workCell
                && AsfrRingGeometry.FootprintContains(Position, Rotation, request.workCell)
                && IsRequestJob(requester.CurJob, request);
        }

        internal Pawn GetRequester()
        {
            AsfrRingRequest request = activeRequest;
            if (request == null || Map == null)
            {
                return null;
            }

            if (cachedRequester != null
                && cachedRequester.thingIDNumber == request.requesterPawnId
                && cachedRequester.Spawned
                && cachedRequester.Map == Map)
            {
                return cachedRequester;
            }

            cachedRequester = null;
            if (Map.mapPawns == null)
            {
                return null;
            }

            IReadOnlyList<Pawn> pawns = Map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p != null && p.thingIDNumber == request.requesterPawnId)
                {
                    cachedRequester = p;
                    return p;
                }
            }

            return null;
        }

        private static void NotifyRejected(Pawn requester, string reasonKey)
        {
            string pawnName = requester != null ? (requester.LabelShort ?? "?") : "?";
            string reason = string.IsNullOrEmpty(reasonKey)
                ? AsfrRingRules.ReasonInternalFailure
                : reasonKey;
            Messages.Message(
                MindExpansionText.T(
                    AsfrRingRules.MessageRejected,
                    pawnName,
                    MindExpansionText.T(reason)),
                requester,
                MessageTypeDefOf.RejectInput,
                false);
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos())
            {
                yield return g;
            }

            if (Faction != Faction.OfPlayer || Map == null || Destroyed)
            {
                yield break;
            }

            yield return new Command_Action
            {
                defaultLabel = MindExpansionText.T(
                    AsfrRingRules.GizmoSelectMaterialLabel,
                    MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(SelectedMaterialDefName))),
                defaultDesc = MindExpansionText.T(AsfrRingRules.GizmoSelectMaterialDesc),
                icon = RingIcon,
                action = OpenMaterialMenu
            };

            if (activeRequest != null)
            {
                string name = activeRequest.requesterNameSnapshot;
                if (string.IsNullOrEmpty(name))
                {
                    Pawn requester = GetRequester();
                    name = requester != null ? requester.LabelShort : "?";
                }

                yield return new Command_Action
                {
                    defaultLabel = MindExpansionText.T(AsfrRingRules.GizmoCancelLabel, name),
                    defaultDesc = MindExpansionText.T(AsfrRingRules.GizmoCancelDesc),
                    icon = RingIcon,
                    action = delegate
                    {
                        CancelActiveRequest(AsfrRingRules.ReasonWithdrawn, true, true);
                    }
                };
            }
            else
            {
                yield return new Command_Action
                {
                    defaultLabel = MindExpansionText.T(AsfrRingRules.GizmoRequestLabel),
                    defaultDesc = MindExpansionText.T(AsfrRingRules.GizmoRequestDesc),
                    icon = RingIcon,
                    action = OpenColonistRequestMenu
                };
            }
        }

        private static Texture2D RingIcon
        {
            get
            {
                if (cachedIcon == null)
                {
                    cachedIcon = ContentFinder<Texture2D>.Get(
                        AsfrRingRules.RingArtTexturePath + "_north",
                        true);
                }

                return cachedIcon;
            }
        }

        private void OpenMaterialMenu()
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            string[] materials = AsfrRingRules.SupportedMaterialDefNames;
            for (int i = 0; i < materials.Length; i++)
            {
                string material = materials[i];
                string label = MindExpansionText.T(
                    AsfrSolidificationRules.MaterialLabelKey(material));
                if (string.Equals(material, SelectedMaterialDefName, StringComparison.Ordinal))
                {
                    label = "✓ " + label;
                }

                options.Add(new FloatMenuOption(label, delegate
                {
                    if (AsfrRingRules.IsSupportedMaterial(material))
                    {
                        selectedMaterialDefName = material;
                    }
                }));
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void OpenColonistRequestMenu()
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            if (Map != null && Map.mapPawns != null)
            {
                IReadOnlyList<Pawn> colonists = Map.mapPawns.FreeColonistsSpawned;
                string materialLabel = MindExpansionText.T(
                    AsfrSolidificationRules.MaterialLabelKey(SelectedMaterialDefName));
                for (int i = 0; i < colonists.Count; i++)
                {
                    Pawn colonist = colonists[i];
                    if (colonist == null)
                    {
                        continue;
                    }

                    Pawn target = colonist;
                    options.Add(new FloatMenuOption(
                        MindExpansionText.T(
                            AsfrRingRules.FloatRequest,
                            target.LabelShort ?? "?",
                            materialLabel),
                        delegate { OpenRequestConfirmation(target); }));
                }
            }

            if (options.Count == 0)
            {
                options.Add(new FloatMenuOption(
                    MindExpansionText.T(AsfrRingRules.FloatNoColonists),
                    null));
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }

        public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Pawn selPawn)
        {
            foreach (FloatMenuOption opt in base.GetFloatMenuOptions(selPawn))
            {
                yield return opt;
            }

            if (selPawn == null
                || Map == null
                || Destroyed
                || Faction != Faction.OfPlayer)
            {
                yield break;
            }

            if (activeRequest != null)
            {
                string activeName = activeRequest.requesterNameSnapshot;
                if (string.IsNullOrEmpty(activeName))
                {
                    Pawn active = GetRequester();
                    activeName = active != null ? active.LabelShort : "?";
                }

                if (activeRequest.requesterPawnId == selPawn.thingIDNumber)
                {
                    yield return new FloatMenuOption(
                        MindExpansionText.T(AsfrRingRules.FloatCancel, activeName),
                        delegate
                        {
                            CancelActiveRequest(AsfrRingRules.ReasonWithdrawn, true, true);
                        });
                }
                else
                {
                    yield return new FloatMenuOption(
                        MindExpansionText.T(AsfrRingRules.FloatBusyBy, activeName),
                        null);
                }

                yield break;
            }

            string materialLabel = MindExpansionText.T(
                AsfrSolidificationRules.MaterialLabelKey(SelectedMaterialDefName));
            yield return new FloatMenuOption(
                MindExpansionText.T(
                    AsfrRingRules.FloatRequest,
                    selPawn.LabelShort ?? "?",
                    materialLabel),
                delegate { OpenRequestConfirmation(selPawn); });
        }

        private void OpenRequestConfirmation(Pawn requester)
        {
            if (requester == null)
            {
                return;
            }

            if (activeRequest != null)
            {
                NotifyRejected(requester, AsfrRingRules.ReasonBusy);
                return;
            }

            string materialLabel = MindExpansionText.T(
                AsfrSolidificationRules.MaterialLabelKey(SelectedMaterialDefName));
            string text = MindExpansionText.T(
                AsfrRingRules.DialogText,
                requester.LabelShort ?? "?",
                materialLabel);
            bool accepted = false;
            Dialog_MessageBox dialog = Dialog_MessageBox.CreateConfirmation(
                text,
                delegate
                {
                    if (accepted)
                    {
                        return;
                    }

                    accepted = true;
                    string _;
                    TryRequestFrom(requester, out _);
                },
                true,
                MindExpansionText.T(AsfrRingRules.DialogTitle),
                WindowLayer.Dialog);
            Find.WindowStack.Add(dialog);
        }

        public override string GetInspectString()
        {
            StringBuilder sb = new StringBuilder(base.GetInspectString());
            if (sb.Length > 0)
            {
                sb.AppendLine();
            }

            int now = AsfrSolidificationRules.CurrentTick;
            if (activeRequest == null)
            {
                sb.Append(MindExpansionText.T(
                    AsfrRingRules.InspectIdle,
                    MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(SelectedMaterialDefName))));
            }
            else
            {
                string name = activeRequest.requesterNameSnapshot;
                if (string.IsNullOrEmpty(name))
                {
                    Pawn requester = GetRequester();
                    name = requester != null ? requester.LabelShort : "?";
                }

                sb.Append(MindExpansionText.T(
                    AsfrRingRules.InspectActive,
                    name,
                    MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(activeRequest.materialDefName)),
                    Mathf.RoundToInt(activeRequest.Progress01 * 100f)));
                sb.AppendLine();
                sb.Append(MindExpansionText.T(AsfrRingRules.InspectWithdrawnHint));
            }

            sb.AppendLine();
            sb.Append(MindExpansionText.T(
                AsfrRingRuntime.IsPowered(this)
                    ? AsfrRingRules.InspectPowered
                    : AsfrRingRules.InspectUnpowered));

            string siteReason;
            if (Spawned && Map != null)
            {
                AsfrRingPlacementInput site = AsfrRingRuntime.ProbePlacement(
                    Map,
                    Position,
                    Rotation,
                    this,
                    activeRequest != null ? GetRequester() : null);
                if (!AsfrRingPlacementRules.TryEvaluate(site, out siteReason))
                {
                    sb.AppendLine();
                    sb.Append(MindExpansionText.T(
                        AsfrRingRules.InspectNoSupport,
                        MindExpansionText.T(siteReason)));
                }
            }

            return sb.ToString().TrimEnd();
        }
    }
}
