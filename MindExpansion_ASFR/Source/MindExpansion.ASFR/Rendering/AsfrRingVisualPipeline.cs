using System;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// R7 38-2 read-only view of one ring request. R6 deliberately only exposed a
    /// static placeholder; R7 now feeds both the ring height and the pawn material
    /// boundary from WorkProgress01 and describes the real five-layer draw order.
    /// </summary>
    public struct AsfrRingRenderState
    {
        public bool HasActiveRequest;
        public bool PreviewActive;
        public bool StaticArtOnly;
        public float WorkProgress01;
        public float Lift01;
        public float RingCenterHeight01;
        public float SolidificationBoundary01;
        public float TravelZ;
        public float RingCenterOffsetZ;
        public float MaterialBoundaryOffsetZ;
        public float PawnFootOffsetX;
        public float PawnFootOffsetZ;
        public float PawnFootX;
        public float PawnFootZ;
        public string MaterialDefName;
        public Rot4 Rotation;
        public Pawn Occupant;
        public int BackLayerOrder;
        public int OccupantLayerOrder;
        public int FrontLayerOrder;
    }

    public static class AsfrRingVisualPipeline
    {
        public const int FixedBackLayerOrder = 0;
        public const int ArcBackLayerOrder = 1;
        public const int OccupantLayerOrder = 2;
        public const int ArcFrontLayerOrder = 3;
        public const int FixedFrontLayerOrder = 4;

        // R6 compatibility names. Their numerical values now describe the actual
        // five-call order (fixed background -> arc back -> pawn -> arc front -> front).
        public const int BackRailAndRingLayer = FixedBackLayerOrder;
        public const int OccupantLayer = OccupantLayerOrder;
        public const int FrontRailAndRingLayer = FixedFrontLayerOrder;

        internal static Building_AsfrSolidificationRing ActiveRenderRing;
        internal static AsfrRingRequest ActiveRenderRequest;
        internal static AsfrRingRenderState ActiveRenderState;
        internal static bool RenderingOccupantManually;
        internal static bool HasMeasuredTopOffset;
        internal static float ActiveMeasuredTopOffsetZ;

        public static AsfrRingRenderState GetRenderState(Building_AsfrSolidificationRing ring)
        {
            AsfrRingRenderState state = new AsfrRingRenderState
            {
                HasActiveRequest = ring != null && ring.ActiveRequest != null,
                PreviewActive = false,
                StaticArtOnly = true,
                BackLayerOrder = FixedBackLayerOrder,
                OccupantLayerOrder = OccupantLayerOrder,
                FrontLayerOrder = FixedFrontLayerOrder,
                Rotation = ring != null ? ring.Rotation : Rot4.South
            };

            if (!state.HasActiveRequest)
            {
                return state;
            }

            AsfrRingRequest request = ring.ActiveRequest;
            state.WorkProgress01 = Mathf.Clamp01(request.Progress01);
            state.Lift01 = state.WorkProgress01;
            state.RingCenterHeight01 = state.Lift01;
            state.SolidificationBoundary01 = state.Lift01;
            state.MaterialDefName = request.materialDefName;
            state.Occupant = ring.GetRequester();
            if (state.Occupant == null || !ring.IsPreviewRequester(state.Occupant))
            {
                // Accepted request while the requester is still walking / queued is
                // still active gameplay, but not yet a render-preview. Keep idle art.
                return state;
            }

            state.PreviewActive = true;
            state.StaticArtOnly = false;
            float fallbackTravel = AsfrRingArtMetrics.GetDefaultTravelZ(state.Rotation);
            state.TravelZ = ring.GetPreviewTravelZ(request.sequence, fallbackTravel);
            state.RingCenterOffsetZ = AsfrRingArtMetrics.ComputeRingCenterOffsetZ(
                state.Rotation,
                state.Lift01,
                state.TravelZ);
            state.MaterialBoundaryOffsetZ = AsfrRingArtMetrics.ComputeMaterialBoundaryOffsetZ(
                state.Rotation,
                state.Lift01,
                state.TravelZ);
            state.PawnFootOffsetX = AsfrRingArtMetrics.ComputePawnFootOffsetX(
                ring.Position,
                state.Rotation,
                request.workCell);
            state.PawnFootOffsetZ = AsfrRingArtMetrics.ComputePawnFootOffsetZ(
                ring.Position,
                state.Rotation,
                request.workCell);
            state.PawnFootX = ring.DrawPos.x + AsfrRingArtMetrics.GetFootAnchorOffsetX(state.Rotation);
            state.PawnFootZ = ring.DrawPos.z + AsfrRingArtMetrics.GetFootAnchorOffsetZ(state.Rotation);
            return state;
        }

        internal static bool TryGetActivePreviewForPawn(
            Pawn pawn,
            out Building_AsfrSolidificationRing ring,
            out AsfrRingRenderState state)
        {
            ring = null;
            state = new AsfrRingRenderState { StaticArtOnly = true };
            if (pawn == null || !pawn.Spawned || pawn.Map == null)
            {
                return false;
            }

            Job job = pawn.CurJob;
            if (job == null
                || job.def == null
                || !string.Equals(job.def.defName, AsfrRingRules.RingJobDefName, StringComparison.Ordinal))
            {
                return false;
            }

            ring = job.GetTarget(TargetIndex.A).Thing as Building_AsfrSolidificationRing;
            if (ring == null || !ReferenceEquals(ring.Map, pawn.Map))
            {
                ring = null;
                return false;
            }

            state = GetRenderState(ring);
            if (!state.PreviewActive || !ReferenceEquals(state.Occupant, pawn))
            {
                ring = null;
                return false;
            }

            return true;
        }

        internal static void BeginOccupantRender(
            Building_AsfrSolidificationRing ring,
            AsfrRingRequest request,
            AsfrRingRenderState state)
        {
            ActiveRenderRing = ring;
            ActiveRenderRequest = request;
            ActiveRenderState = state;
            RenderingOccupantManually = true;
            HasMeasuredTopOffset = false;
            ActiveMeasuredTopOffsetZ = 0f;
        }

        internal static void EndOccupantRender()
        {
            ActiveRenderRing = null;
            ActiveRenderRequest = null;
            ActiveRenderState = new AsfrRingRenderState { StaticArtOnly = true };
            RenderingOccupantManually = false;
            HasMeasuredTopOffset = false;
            ActiveMeasuredTopOffsetZ = 0f;
        }

        internal static bool HasActiveOccupantRender
        {
            get
            {
                return RenderingOccupantManually
                    && ActiveRenderRing != null
                    && ActiveRenderRequest != null
                    && ActiveRenderState.PreviewActive;
            }
        }

        /// <summary>
        /// Called by the per-frame pawn draw hook from the real base render requests.
        /// The measured top drives the next frame's travel (ring height and material
        /// boundary together); the current frame keeps its already-drawn ring height
        /// so back arc, pawn clip and front arc can never disagree within one frame.
        /// </summary>
        internal static void ObserveMeasuredTopOffset(float visibleTopOffsetZ)
        {
            if (ActiveRenderRing == null || ActiveRenderRequest == null)
            {
                return;
            }

            if (float.IsNaN(visibleTopOffsetZ) || float.IsInfinity(visibleTopOffsetZ))
            {
                return;
            }

            HasMeasuredTopOffset = true;
            ActiveMeasuredTopOffsetZ = visibleTopOffsetZ;
            bool clamped;
            float travel = AsfrRingArtMetrics.ComputeTravelZ(
                ActiveRenderRing.Rotation,
                visibleTopOffsetZ,
                true,
                out clamped);
            ActiveRenderRing.SetPreviewTravelZ(ActiveRenderRequest.sequence, travel);
        }
    }
}
