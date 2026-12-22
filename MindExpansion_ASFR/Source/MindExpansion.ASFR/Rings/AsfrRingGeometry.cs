using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// R7 38-2 D-trial geometry. The actual footprint is always 2x2; the 3x3 canvas
    /// is only transparent drawing space around the same geometric centre.
    /// </summary>
    public static class AsfrRingGeometry
    {
        public const int FootprintSize = 2;

        public static CellRect Footprint(IntVec3 root, Rot4 rot)
        {
            return GenAdj.OccupiedRect(root, rot, new IntVec2(FootprintSize, FootprintSize));
        }

        public static bool FootprintContains(IntVec3 root, Rot4 rot, IntVec3 cell)
        {
            return rot.IsValid && Footprint(root, rot).Contains(cell);
        }

        /// <summary>
        /// Two outer cells on the support side selected by Rot4 (same cardinal convention
        /// as the R6 wall-facing ring). Doors and walls on other sides never contribute.
        /// </summary>
        public static bool TryGetSupportCells(
            IntVec3 root,
            Rot4 rot,
            out IntVec3 first,
            out IntVec3 second)
        {
            first = IntVec3.Invalid;
            second = IntVec3.Invalid;
            if (!rot.IsValid)
            {
                return false;
            }

            CellRect rect = Footprint(root, rot);
            return TryGetOuterSideCells(rect, rot.AsInt, root.y, out first, out second);
        }

        /// <summary>
        /// The two outer cells adjacent to one cardinal side of an existing footprint
        /// rectangle. Used both for the selected support side and for diagnostic-only
        /// "wall is on another side" checks, so every orientation uses the real
        /// rotated rectangle rather than re-rotating the root for each direction.
        /// </summary>
        public static bool TryGetOuterSideCells(
            CellRect rect,
            int directionIndex,
            int y,
            out IntVec3 first,
            out IntVec3 second)
        {
            first = IntVec3.Invalid;
            second = IntVec3.Invalid;
            switch (directionIndex)
            {
                case 0: // North: rail side is the north edge, z = maxZ + 1.
                    first = new IntVec3(rect.minX, y, rect.maxZ + 1);
                    second = new IntVec3(rect.minX + 1, y, rect.maxZ + 1);
                    return true;
                case 1: // East: rail side is the east edge, x = maxX + 1.
                    first = new IntVec3(rect.maxX + 1, y, rect.minZ);
                    second = new IntVec3(rect.maxX + 1, y, rect.minZ + 1);
                    return true;
                case 2: // South: rail side is the south edge, z = minZ - 1.
                    first = new IntVec3(rect.minX, y, rect.minZ - 1);
                    second = new IntVec3(rect.minX + 1, y, rect.minZ - 1);
                    return true;
                case 3: // West: rail side is the west edge, x = minX - 1.
                    first = new IntVec3(rect.minX - 1, y, rect.minZ);
                    second = new IntVec3(rect.minX - 1, y, rect.minZ + 1);
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// Pure pixel/world anchors from Art/anchors.json and Art-Guide.md. Pixel origin is
    /// the top-left of the 384px canvas; world +z is screen up. All values are relative
    /// to the geometric centre of the real 2x2 footprint (ring.DrawPos), never the root
    /// cell or the working cell.
    /// </summary>
    public static class AsfrRingArtMetrics
    {
        public const float CanvasSizePx = 384f;
        public const float CanvasCenterPx = 192f;
        public const float PixelsPerCell = 128f;
        public const float ReferenceAdultVisibleHeight = 1.30f;
        // The released arc art extends up to 40px above its centre. Keep the centre
        // at least 42px below the canvas top so extra travel for taller pawns never
        // clips the visible ring; at p=1 the overlay is full even if a very tall
        // sprite hits this art limit.
        public const float SafeTopCanvasY = 42f;
        public const float MinTravelZ = 0.05f;

        private static readonly string[] DirectionSuffixes = { "north", "east", "south", "west" };
        private static readonly float[] PadCenterX = { 192f, 191f, 192f, 191f };
        private static readonly float[] PadCenterY = { 250f, 257f, 250f, 257f };
        private static readonly float[] IdleRingCenterY = { 240f, 247f, 240f, 247f };
        private static readonly float[] TopReferenceY = { 52f, 59f, 52f, 59f };

        private static int Index(Rot4 rot)
        {
            return rot.IsValid ? Mathf.Clamp(rot.AsInt, 0, 3) : 2;
        }

        public static string GetDirectionSuffix(Rot4 rot)
        {
            return DirectionSuffixes[Index(rot)];
        }

        public static float GetPadCenterX(Rot4 rot)
        {
            return PadCenterX[Index(rot)];
        }

        public static float GetPadCenterY(Rot4 rot)
        {
            return PadCenterY[Index(rot)];
        }

        public static float GetIdleRingCenterY(Rot4 rot)
        {
            return IdleRingCenterY[Index(rot)];
        }

        public static float GetTopReferenceY(Rot4 rot)
        {
            return TopReferenceY[Index(rot)];
        }

        public static float GetIdleRingOffsetZ(Rot4 rot)
        {
            return (CanvasCenterPx - GetIdleRingCenterY(rot)) / PixelsPerCell;
        }

        public static float GetFootAnchorOffsetX(Rot4 rot)
        {
            return (GetPadCenterX(rot) - CanvasCenterPx) / PixelsPerCell;
        }

        // RimWorld draws a standing Pawn centred around its torso (~0.32 cells above the
        // feet). Lift the Pawn visual root by this offset so the feet rest squarely inside
        // the ring pad's inner black circle across all four directions.
        public const float PawnRootAbovePadZ = 0.32f;

        public static float GetPadCenterOffsetZ(Rot4 rot)
        {
            return (CanvasCenterPx - GetPadCenterY(rot)) / PixelsPerCell;
        }

        public static float GetFootAnchorOffsetZ(Rot4 rot)
        {
            return GetPadCenterOffsetZ(rot) + PawnRootAbovePadZ;
        }

        public static float GetDefaultTravelZ(Rot4 rot)
        {
            return (GetIdleRingCenterY(rot) - GetTopReferenceY(rot)) / PixelsPerCell;
        }

        /// <summary>
        /// Distance from the ring's centre/reference plane down to the leading front
        /// rim. Art top samples already include this clearance above a 1.30-cell adult.
        /// Material is continuously exposed below this lower rim, so the head/hair is
        /// not reported complete early and the ring is exactly over the top at p=1.
        /// </summary>
        public static float GetRimClearanceZ(Rot4 rot)
        {
            float topCenterOffset = (CanvasCenterPx - GetTopReferenceY(rot)) / PixelsPerCell;
            return topCenterOffset - GetPadCenterOffsetZ(rot) - ReferenceAdultVisibleHeight;
        }

        public static float GetSafeMaxRingCenterOffsetZ()
        {
            return (CanvasCenterPx - SafeTopCanvasY) / PixelsPerCell;
        }

        public static float GetMaxTravelZ(Rot4 rot)
        {
            return GetSafeMaxRingCenterOffsetZ() - GetIdleRingOffsetZ(rot);
        }

        /// <summary>
        /// R7 calibration from the actual rendered pawn's highest mesh vertex above its
        /// foot anchor. Unmeasured/no-visible-mesh falls back to the adult reference.
        /// Taller pawns get additional travel within the art canvas; shorter pawns do
        /// not keep lifting to a fixed adult height.
        /// </summary>
        public static float ComputeTravelZ(
            Rot4 rot,
            float measuredVisibleTopOffsetZ,
            bool measured,
            out bool clamped)
        {
            clamped = false;
            if (!measured || float.IsNaN(measuredVisibleTopOffsetZ) || float.IsInfinity(measuredVisibleTopOffsetZ))
            {
                return GetDefaultTravelZ(rot);
            }

            float desired = GetFootAnchorOffsetZ(rot)
                + Math.Max(0f, measuredVisibleTopOffsetZ)
                + GetRimClearanceZ(rot)
                - GetIdleRingOffsetZ(rot);
            float max = GetMaxTravelZ(rot);
            if (desired < MinTravelZ)
            {
                desired = MinTravelZ;
                clamped = true;
            }
            else if (desired > max)
            {
                desired = max;
                clamped = true;
            }

            if (float.IsNaN(desired) || float.IsInfinity(desired))
            {
                clamped = true;
                return GetDefaultTravelZ(rot);
            }

            return desired;
        }

        public static float ComputeRingCenterOffsetZ(Rot4 rot, float lift01, float travelZ)
        {
            float p = Mathf.Clamp01(lift01);
            return GetIdleRingOffsetZ(rot) + Math.Max(0f, travelZ) * p;
        }

        public static float ComputeMaterialBoundaryOffsetZ(Rot4 rot, float lift01, float travelZ)
        {
            return ComputeRingCenterOffsetZ(rot, lift01, travelZ) - GetRimClearanceZ(rot);
        }

        public static float ComputeRingCenterCanvasY(Rot4 rot, float lift01, float travelZ)
        {
            return CanvasCenterPx - ComputeRingCenterOffsetZ(rot, lift01, travelZ) * PixelsPerCell;
        }

        public static float ComputePawnFootOffsetX(IntVec3 root, Rot4 rot, IntVec3 workCell)
        {
            // GenAdj.OccupiedRect is rotation-dependent around the root (for a 2x2,
            // East/South/West shift one or both minima). ring.DrawPos/GenThing.TrueCenter
            // uses that same rotated rect centre, never a fixed root+(1,1).
            CellRect footprint = AsfrRingGeometry.Footprint(root, rot);
            float footprintCenterX = (footprint.minX + footprint.maxX + 1) * 0.5f;
            float targetX = footprintCenterX + GetFootAnchorOffsetX(rot);
            return targetX - (workCell.x + 0.5f);
        }

        public static float ComputePawnFootOffsetZ(IntVec3 root, Rot4 rot, IntVec3 workCell)
        {
            CellRect footprint = AsfrRingGeometry.Footprint(root, rot);
            float footprintCenterZ = (footprint.minZ + footprint.maxZ + 1) * 0.5f;
            float targetZ = footprintCenterZ + GetFootAnchorOffsetZ(rot);
            return targetZ - (workCell.z + 0.5f);
        }
    }
}
