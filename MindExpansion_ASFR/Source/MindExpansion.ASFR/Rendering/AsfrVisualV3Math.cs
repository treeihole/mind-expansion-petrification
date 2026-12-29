using System;
using System.Collections.Generic;

namespace MindExpansion.ASFR
{
    public enum AsfrVisualV3Mode
    {
        Straight = 0,
        Block = 1,
        Noise = 2
    }

    public enum AsfrNodeAnchorRole
    {
        None = 0,
        Body = 1,
        Head = 2,
        AttachmentOrHair = 3,
        AnimalBody = 4
    }

    public enum AsfrAlphaQueryStatus
    {
        Valid = 0,
        Empty = 1,
        InvalidUv = 2,
        ReadFailed = 3,
        OffMainThread = 4
    }

    /// <summary>
    /// Reversible aesthetic parameters for Visual V3 erosion.
    /// Defaults match Lab-R2/Prototype/v3-core.js 1:1 and can be tuned or reverted cleanly.
    /// </summary>
    public struct AsfrVisualV3Config
    {
        public AsfrVisualV3Mode Mode;
        public float BandWidth;
        public float CellSize;
        public float LeadChance;
        public float LeadReach;
        public float IslandChance;
        public float IslandLag;
        public byte AlphaMinInclusive8;

        public static AsfrVisualV3Config RecommendedDefault => new AsfrVisualV3Config
        {
            Mode = AsfrVisualV3Mode.Block,
            BandWidth = 0.08f,
            CellSize = 0.042f,
            LeadChance = 0.12f,
            LeadReach = 0.085f,
            IslandChance = 0.10f,
            IslandLag = 0.085f,
            AlphaMinInclusive8 = 128
        };

        /// <summary>
        /// Tighter spread for Solidification Ring rim scanning so irregular erosion hugs
        /// the physical ring arc (ring.DrawPos.z + state.MaterialBoundaryOffsetZ).
        /// </summary>
        public static AsfrVisualV3Config RingScanDefault => new AsfrVisualV3Config
        {
            Mode = AsfrVisualV3Mode.Block,
            BandWidth = 0.045f,
            CellSize = 0.040f,
            LeadChance = 0.07f,
            LeadReach = 0.032f,
            IslandChance = 0.06f,
            IslandLag = 0.036f,
            AlphaMinInclusive8 = 128
        };
    }

    public struct AsfrAlphaBoundsResult
    {
        public bool Valid;
        public int OpaquePixels;
        public int MinPx;
        public int MaxPx;
        public int MinPy;
        public int MaxPy;
        public float LocalUMin;
        public float LocalUMax;
        public float LocalVMin;
        public float LocalVMax;

        public static AsfrAlphaBoundsResult Invalid => new AsfrAlphaBoundsResult
        {
            Valid = false,
            OpaquePixels = 0,
            LocalUMin = 0f,
            LocalUMax = 1f,
            LocalVMin = 0f,
            LocalVMax = 1f
        };
    }

    public struct AsfrUvTransform
    {
        public float ScaleX;
        public float ScaleY;
        public float OffsetX;
        public float OffsetY;

        public static AsfrUvTransform Identity => new AsfrUvTransform
        {
            ScaleX = 1f,
            ScaleY = 1f,
            OffsetX = 0f,
            OffsetY = 0f
        };

        public bool IsIdentity =>
            Math.Abs(ScaleX - 1f) <= 1e-5f
            && Math.Abs(ScaleY - 1f) <= 1e-5f
            && Math.Abs(OffsetX) <= 1e-5f
            && Math.Abs(OffsetY) <= 1e-5f;

        public bool IsFinite =>
            !float.IsNaN(ScaleX) && !float.IsInfinity(ScaleX)
            && !float.IsNaN(ScaleY) && !float.IsInfinity(ScaleY)
            && !float.IsNaN(OffsetX) && !float.IsInfinity(OffsetX)
            && !float.IsNaN(OffsetY) && !float.IsInfinity(OffsetY);

        public void TransformUv(float meshU, float meshV, out float texU, out float texV)
        {
            texU = meshU * ScaleX + OffsetX;
            texV = meshV * ScaleY + OffsetY;
        }
    }

    public struct AsfrAtlasWindow
    {
        public bool Valid;
        public float UMin;
        public float UMax;
        public float VMin;
        public float VMax;
        public bool FlipX;
        public bool FlipY;
    }

    public struct AsfrMeshTopologyResult
    {
        public bool Valid;
        public float MeshMinX;
        public float MeshMaxX;
        public float MeshMinZ;
        public float MeshMaxZ;
        public float MeshY;
        public float UAtMinX;
        public float UAtMaxX;
        public float VAtMinZ;
        public float VAtMaxZ;
        public bool NegativeNormalY;
    }

    public struct AsfrNodeBoundsSample
    {
        public AsfrNodeAnchorRole Role;
        public bool HasVisibleAlpha;
        public float VisibleMinZ;
        public float VisibleMaxZ;
        public float VisibleCenterX;
        public float RawMinZ;
        public float RawMaxZ;
    }

    public struct AsfrPawnAnchor
    {
        public bool Valid;
        public bool UsedAlphaBounds;
        public float MinZ;
        public float MaxZ;
        public float CenterX;

        public float Span => Math.Max(0.01f, MaxZ - MinZ);
    }

    public struct AsfrQuad2D
    {
        public float X0;
        public float Z0;
        public float X1;
        public float Z1;
        public float U0;
        public float V0;
        public float U1;
        public float V1;
    }

    public enum AsfrNodeCoverageState
    {
        Empty = 0,
        Partial = 1,
        Full = 2
    }

    public struct AsfrMeshGridDesc
    {
        public float MeshMinX;
        public float MeshMaxX;
        public float MeshMinZ;
        public float MeshMaxZ;
        public float MeshY;
        public float UAtMinX;
        public float UAtMaxX;
        public float VAtMinZ;
        public float VAtMaxZ;
        // 2D affine mapping from mesh-local (mx, mz) to pawn-local (lx, lz):
        // lx = M00 * mx + M02 * mz + M03
        // lz = M20 * mx + M22 * mz + M23
        public float M00;
        public float M02;
        public float M03;
        public float M20;
        public float M22;
        public float M23;
        // Optional visible sub-region in normalized mesh coordinates [0..1]
        public float VisTxMin;
        public float VisTxMax;
        public float VisTzMin;
        public float VisTzMax;
    }

    /// <summary>
    /// Pure C# V3-A alpha bounds scanner, mesh topology & UV window validator, unified pawn-local
    /// anchor solver, V3-B deterministic threshold field, and row-run merged mesh geometry builder.
    /// Zero UnityEngine dependency so offline tests validate the exact production logic.
    /// </summary>
    public static class AsfrVisualV3Math
    {
        public const byte DefaultAlphaMinInclusive8 = 128;
        public const int QuantizedProgressSteps = 200;

        // Hard active-frontier sampling budgets (never truncates right/top; downsamples full region only above budget)
        public const int MaxExactActiveCells = 8192;
        public const int MaxExactCols = 512;
        public const int MaxDownsampledCols = 128;
        public const int MaxDownsampledRows = 64;

        /// <summary>
        /// Validates that a mesh is an axis-aligned planar rectangular quad or rectangular grid
        /// covering 100% of its XZ bounding box with consistent winding and affine non-rotated UVs.
        /// Rejects triangles (3 verts), notches/diamonds/L-shapes, non-planar meshes, and rotated UVs.
        /// </summary>
        public static bool TryAnalyzeRectangularQuadMesh(
            float[] vx,
            float[] vy,
            float[] vz,
            float[] u,
            float[] v,
            int[] tris,
            out AsfrMeshTopologyResult result)
        {
            result = new AsfrMeshTopologyResult { Valid = false };
            if (vx == null || vy == null || vz == null || u == null || v == null || tris == null)
            {
                return false;
            }

            int n = vx.Length;
            if (n < 4 || vy.Length != n || vz.Length != n || u.Length != n || v.Length != n)
            {
                return false;
            }

            if (tris.Length < 6 || (tris.Length % 3) != 0)
            {
                return false;
            }

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;

            for (int i = 0; i < n; i++)
            {
                if (!IsFinite(vx[i]) || !IsFinite(vy[i]) || !IsFinite(vz[i])
                    || !IsFinite(u[i]) || !IsFinite(v[i]))
                {
                    return false;
                }

                if (vx[i] < minX) minX = vx[i];
                if (vx[i] > maxX) maxX = vx[i];
                if (vy[i] < minY) minY = vy[i];
                if (vy[i] > maxY) maxY = vy[i];
                if (vz[i] < minZ) minZ = vz[i];
                if (vz[i] > maxZ) maxZ = vz[i];
            }

            float spanX = maxX - minX;
            float spanZ = maxZ - minZ;
            if (spanX < 1e-4f || spanZ < 1e-4f || (maxY - minY) > 0.02f)
            {
                return false;
            }

            float epsX = spanX * 0.01f;
            float epsZ = spanZ * 0.01f;
            bool hasBL = false, hasTL = false, hasBR = false, hasTR = false;

            float uMinXSum = 0f, uMaxXSum = 0f;
            int uMinXCnt = 0, uMaxXCnt = 0;
            float vMinZSum = 0f, vMaxZSum = 0f;
            int vMinZCnt = 0, vMaxZCnt = 0;

            for (int i = 0; i < n; i++)
            {
                bool atMinX = Math.Abs(vx[i] - minX) <= epsX;
                bool atMaxX = Math.Abs(vx[i] - maxX) <= epsX;
                bool atMinZ = Math.Abs(vz[i] - minZ) <= epsZ;
                bool atMaxZ = Math.Abs(vz[i] - maxZ) <= epsZ;

                if (atMinX) { uMinXSum += u[i]; uMinXCnt++; }
                if (atMaxX) { uMaxXSum += u[i]; uMaxXCnt++; }
                if (atMinZ) { vMinZSum += v[i]; vMinZCnt++; }
                if (atMaxZ) { vMaxZSum += v[i]; vMaxZCnt++; }

                if (atMinX && atMinZ) hasBL = true;
                if (atMinX && atMaxZ) hasTL = true;
                if (atMaxX && atMinZ) hasBR = true;
                if (atMaxX && atMaxZ) hasTR = true;
            }

            // Require all 4 corners of the XZ rectangle to be present
            if (!hasBL || !hasTL || !hasBR || !hasTR
                || uMinXCnt == 0 || uMaxXCnt == 0 || vMinZCnt == 0 || vMaxZCnt == 0)
            {
                return false;
            }

            float uAtMinX = uMinXSum / uMinXCnt;
            float uAtMaxX = uMaxXSum / uMaxXCnt;
            float vAtMinZ = vMinZSum / vMinZCnt;
            float vAtMaxZ = vMaxZSum / vMaxZCnt;

            if (Math.Abs(uAtMaxX - uAtMinX) < 1e-4f || Math.Abs(vAtMaxZ - vAtMinZ) < 1e-4f)
            {
                return false;
            }

            // Every vertex must lie on the axis-aligned affine UV plane (rejects rotated/distorted UVs)
            for (int i = 0; i < n; i++)
            {
                float tx = (vx[i] - minX) / spanX;
                float tz = (vz[i] - minZ) / spanZ;
                float expU = uAtMinX + (uAtMaxX - uAtMinX) * tx;
                float expV = vAtMinZ + (vAtMaxZ - vAtMinZ) * tz;
                if (Math.Abs(u[i] - expU) > 0.02f || Math.Abs(v[i] - expV) > 0.02f)
                {
                    return false;
                }
            }

            // Verify triangle coverage equals full rectangle area with consistent winding
            double rectArea = (double)spanX * (double)spanZ;
            double absAreaSum = 0.0;
            double signedAreaSum = 0.0;
            int windingSign = 0;

            for (int t = 0; t < tris.Length; t += 3)
            {
                int i0 = tris[t];
                int i1 = tris[t + 1];
                int i2 = tris[t + 2];
                if (i0 < 0 || i0 >= n || i1 < 0 || i1 >= n || i2 < 0 || i2 >= n)
                {
                    return false;
                }

                // Cross((b-a), (c-a)).y in Unity XZ plane: (bz-az)*(cx-ax) - (bx-ax)*(cz-az)
                double ax = vx[i0], az = vz[i0];
                double bx = vx[i1], bz = vz[i1];
                double cx = vx[i2], cz = vz[i2];
                double crossY = (bz - az) * (cx - ax) - (bx - ax) * (cz - az);
                double triArea = 0.5 * Math.Abs(crossY);
                if (triArea <= 1e-9)
                {
                    continue;
                }

                int sign = crossY > 0.0 ? 1 : -1;
                if (windingSign == 0)
                {
                    windingSign = sign;
                }
                else if (windingSign != sign)
                {
                    return false;
                }

                absAreaSum += triArea;
                signedAreaSum += 0.5 * crossY;
            }

            if (windingSign == 0)
            {
                return false;
            }

            // Both absolute and signed area must match spanX * spanZ within 1%
            if (Math.Abs(absAreaSum - rectArea) > rectArea * 0.01
                || Math.Abs(Math.Abs(signedAreaSum) - rectArea) > rectArea * 0.01)
            {
                return false;
            }

            result = new AsfrMeshTopologyResult
            {
                Valid = true,
                MeshMinX = minX,
                MeshMaxX = maxX,
                MeshMinZ = minZ,
                MeshMaxZ = maxZ,
                MeshY = 0.5f * (minY + maxY),
                UAtMinX = uAtMinX,
                UAtMaxX = uAtMaxX,
                VAtMinZ = vAtMinZ,
                VAtMaxZ = vAtMaxZ,
                NegativeNormalY = windingSign < 0
            };
            return true;
        }

        /// <summary>
        /// Maps mesh UV endpoints through material scale/offset into a validated [0, 1] atlas window.
        /// Rejects non-finite, degenerate, or tiled/wrapped UVs outside [-0.01, 1.01].
        /// </summary>
        public static AsfrAtlasWindow ResolveAtlasWindow(
            float uAtMinX,
            float uAtMaxX,
            float vAtMinZ,
            float vAtMaxZ,
            AsfrUvTransform matTransform)
        {
            if (!matTransform.IsFinite)
            {
                return new AsfrAtlasWindow { Valid = false };
            }

            float tu0, tv0, tu1, tv1;
            matTransform.TransformUv(uAtMinX, vAtMinZ, out tu0, out tv0);
            matTransform.TransformUv(uAtMaxX, vAtMaxZ, out tu1, out tv1);

            if (!IsFinite(tu0) || !IsFinite(tu1) || !IsFinite(tv0) || !IsFinite(tv1))
            {
                return new AsfrAtlasWindow { Valid = false };
            }

            float uMin = Math.Min(tu0, tu1);
            float uMax = Math.Max(tu0, tu1);
            float vMin = Math.Min(tv0, tv1);
            float vMax = Math.Max(tv0, tv1);

            if (uMin < -0.01f || uMax > 1.01f || vMin < -0.01f || vMax > 1.01f
                || uMax - uMin < 1e-4f || vMax - vMin < 1e-4f)
            {
                return new AsfrAtlasWindow { Valid = false };
            }

            return new AsfrAtlasWindow
            {
                Valid = true,
                UMin = Clamp01(uMin),
                UMax = Clamp01(uMax),
                VMin = Clamp01(vMin),
                VMax = Clamp01(vMax),
                FlipX = tu1 < tu0,
                FlipY = tv1 < tv0
            };
        }

        /// <summary>
        /// Scans bottom-up 8-bit alpha buffer (y=0 bottom, y=height-1 top, matching Unity GetPixels32)
        /// within the specified atlas UV window [uMin..uMax] x [vMin..vMax], mapping the visible
        /// alpha >= alphaMin8 bounding box back to local [0..1] coordinates with optional X/Y flips.
        /// </summary>
        public static AsfrAlphaBoundsResult ComputeAlphaBoundsBottomUp(
            byte[] alphaBottomUp,
            int width,
            int height,
            float uvMinU,
            float uvMinV,
            float uvMaxU,
            float uvMaxV,
            byte alphaMin8 = DefaultAlphaMinInclusive8,
            bool flipX = false,
            bool flipY = false)
        {
            if (alphaBottomUp == null || width <= 0 || height <= 0 || alphaBottomUp.Length < width * height)
            {
                return AsfrAlphaBoundsResult.Invalid;
            }

            float u0 = Clamp01(Math.Min(uvMinU, uvMaxU));
            float u1 = Clamp01(Math.Max(uvMinU, uvMaxU));
            float v0 = Clamp01(Math.Min(uvMinV, uvMaxV));
            float v1 = Clamp01(Math.Max(uvMinV, uvMaxV));
            if (u1 - u0 < 1e-6f || v1 - v0 < 1e-6f)
            {
                return AsfrAlphaBoundsResult.Invalid;
            }

            int xStart = ClampInt((int)Math.Floor(u0 * width), 0, width - 1);
            int xEnd = ClampInt((int)Math.Ceiling(u1 * width) - 1, 0, width - 1);
            int yStart = ClampInt((int)Math.Floor(v0 * height), 0, height - 1);
            int yEnd = ClampInt((int)Math.Ceiling(v1 * height) - 1, 0, height - 1);
            if (xEnd < xStart || yEnd < yStart)
            {
                return AsfrAlphaBoundsResult.Invalid;
            }

            int minPx = width;
            int maxPx = -1;
            int minPy = height;
            int maxPy = -1;
            int opaque = 0;

            for (int py = yStart; py <= yEnd; py++)
            {
                int rowOffset = py * width;
                for (int px = xStart; px <= xEnd; px++)
                {
                    if (alphaBottomUp[rowOffset + px] >= alphaMin8)
                    {
                        opaque++;
                        if (px < minPx) minPx = px;
                        if (px > maxPx) maxPx = px;
                        if (py < minPy) minPy = py;
                        if (py > maxPy) maxPy = py;
                    }
                }
            }

            if (opaque == 0)
            {
                return AsfrAlphaBoundsResult.Invalid;
            }

            float texUMin = minPx / (float)width;
            float texUMax = (maxPx + 1) / (float)width;
            float texVMin = minPy / (float)height;
            float texVMax = (maxPy + 1) / (float)height;

            float localUMin = Clamp01((texUMin - u0) / (u1 - u0));
            float localUMax = Clamp01((texUMax - u0) / (u1 - u0));
            float localVMin = Clamp01((texVMin - v0) / (v1 - v0));
            float localVMax = Clamp01((texVMax - v0) / (v1 - v0));

            if (flipX)
            {
                float a = 1f - localUMax;
                float b = 1f - localUMin;
                localUMin = a;
                localUMax = b;
            }

            if (flipY)
            {
                float a = 1f - localVMax;
                float b = 1f - localVMin;
                localVMin = a;
                localVMax = b;
            }

            return new AsfrAlphaBoundsResult
            {
                Valid = true,
                OpaquePixels = opaque,
                MinPx = minPx,
                MaxPx = maxPx,
                MinPy = minPy,
                MaxPy = maxPy,
                LocalUMin = localUMin,
                LocalUMax = localUMax,
                LocalVMin = localVMin,
                LocalVMax = localVMax
            };
        }

        /// <summary>
        /// Convenience overload for top-row-first 2D alpha grids (e.g. P0-Samples.json synthetic checks).
        /// </summary>
        public static AsfrAlphaBoundsResult ComputeAlphaBoundsTopFirst(
            byte[][] alphaRowsTopFirst,
            float uvMinU,
            float uvMinV,
            float uvMaxU,
            float uvMaxV,
            byte alphaMin8 = DefaultAlphaMinInclusive8,
            bool flipX = false,
            bool flipY = false)
        {
            if (alphaRowsTopFirst == null || alphaRowsTopFirst.Length == 0 || alphaRowsTopFirst[0] == null)
            {
                return AsfrAlphaBoundsResult.Invalid;
            }

            int h = alphaRowsTopFirst.Length;
            int w = alphaRowsTopFirst[0].Length;
            if (w <= 0)
            {
                return AsfrAlphaBoundsResult.Invalid;
            }

            byte[] flat = new byte[w * h];
            for (int topRow = 0; topRow < h; topRow++)
            {
                byte[] srcRow = alphaRowsTopFirst[topRow];
                if (srcRow == null || srcRow.Length < w)
                {
                    return AsfrAlphaBoundsResult.Invalid;
                }

                int bottomPy = h - 1 - topRow;
                Buffer.BlockCopy(srcRow, 0, flat, bottomPy * w, w);
            }

            return ComputeAlphaBoundsBottomUp(
                flat,
                w,
                h,
                uvMinU,
                uvMinV,
                uvMaxU,
                uvMaxV,
                alphaMin8,
                flipX,
                flipY);
        }

        /// <summary>
        /// Solves the unified pawn-local vertical anchor [MinZ, MaxZ] and horizontal center X.
        /// Primary subjects ONLY:
        /// - Humanlike: Body and Head (hair, ears, horns, tails, apparel NEVER set or pollute anchor or raw fallback).
        /// - Animal: AnimalBody only.
        /// When subject alpha fails/is empty, falls back to U01 fixed trim computed strictly from subject raw meshes.
        /// When no primary subject exists at all (only attachments or empty), degrades explicitly with Valid = false.
        /// </summary>
        public static AsfrPawnAnchor ResolvePawnAnchor(
            IReadOnlyList<AsfrNodeBoundsSample> samples,
            bool isAnimal,
            float legacyHumanBodyBottomTrim = 0.20f,
            float legacyHumanHeadTopTrim = 0.80f)
        {
            if (samples == null || samples.Count == 0)
            {
                return new AsfrPawnAnchor { Valid = false };
            }

            float alphaBodyMin = float.MaxValue;
            float alphaBodyMax = float.MinValue;
            float alphaBodyCenterXSum = 0f;
            int alphaBodyCount = 0;

            float alphaHeadMin = float.MaxValue;
            float alphaHeadMax = float.MinValue;
            float alphaHeadCenterXSum = 0f;
            int alphaHeadCount = 0;

            float alphaAnimalMin = float.MaxValue;
            float alphaAnimalMax = float.MinValue;
            float alphaAnimalCenterXSum = 0f;
            int alphaAnimalCount = 0;

            // Raw bounds collected strictly from primary subject roles (never polluted by attachments/hair/apparel)
            float rawSubjectMin = float.MaxValue;
            float rawSubjectMax = float.MinValue;
            float rawBodyMin = float.MaxValue;
            float rawBodyMax = float.MinValue;
            float rawHeadMin = float.MaxValue;
            float rawHeadMax = float.MinValue;
            float rawAnimalMin = float.MaxValue;
            float rawAnimalMax = float.MinValue;

            for (int i = 0; i < samples.Count; i++)
            {
                AsfrNodeBoundsSample s = samples[i];
                bool isPrimarySubject = isAnimal
                    ? (s.Role == AsfrNodeAnchorRole.AnimalBody)
                    : (s.Role == AsfrNodeAnchorRole.Body || s.Role == AsfrNodeAnchorRole.Head);

                if (!isPrimarySubject)
                {
                    continue;
                }

                if (IsFinite(s.RawMinZ) && IsFinite(s.RawMaxZ) && s.RawMaxZ > s.RawMinZ)
                {
                    if (s.RawMinZ < rawSubjectMin) rawSubjectMin = s.RawMinZ;
                    if (s.RawMaxZ > rawSubjectMax) rawSubjectMax = s.RawMaxZ;

                    if (s.Role == AsfrNodeAnchorRole.Body)
                    {
                        if (s.RawMinZ < rawBodyMin) rawBodyMin = s.RawMinZ;
                        if (s.RawMaxZ > rawBodyMax) rawBodyMax = s.RawMaxZ;
                    }
                    else if (s.Role == AsfrNodeAnchorRole.Head)
                    {
                        if (s.RawMinZ < rawHeadMin) rawHeadMin = s.RawMinZ;
                        if (s.RawMaxZ > rawHeadMax) rawHeadMax = s.RawMaxZ;
                    }
                    else if (s.Role == AsfrNodeAnchorRole.AnimalBody)
                    {
                        if (s.RawMinZ < rawAnimalMin) rawAnimalMin = s.RawMinZ;
                        if (s.RawMaxZ > rawAnimalMax) rawAnimalMax = s.RawMaxZ;
                    }
                }

                if (!s.HasVisibleAlpha || !IsFinite(s.VisibleMinZ) || !IsFinite(s.VisibleMaxZ)
                    || s.VisibleMaxZ <= s.VisibleMinZ)
                {
                    continue;
                }

                if (s.Role == AsfrNodeAnchorRole.Body)
                {
                    if (s.VisibleMinZ < alphaBodyMin) alphaBodyMin = s.VisibleMinZ;
                    if (s.VisibleMaxZ > alphaBodyMax) alphaBodyMax = s.VisibleMaxZ;
                    if (IsFinite(s.VisibleCenterX))
                    {
                        alphaBodyCenterXSum += s.VisibleCenterX;
                        alphaBodyCount++;
                    }
                }
                else if (s.Role == AsfrNodeAnchorRole.Head)
                {
                    if (s.VisibleMinZ < alphaHeadMin) alphaHeadMin = s.VisibleMinZ;
                    if (s.VisibleMaxZ > alphaHeadMax) alphaHeadMax = s.VisibleMaxZ;
                    if (IsFinite(s.VisibleCenterX))
                    {
                        alphaHeadCenterXSum += s.VisibleCenterX;
                        alphaHeadCount++;
                    }
                }
                else if (s.Role == AsfrNodeAnchorRole.AnimalBody)
                {
                    if (s.VisibleMinZ < alphaAnimalMin) alphaAnimalMin = s.VisibleMinZ;
                    if (s.VisibleMaxZ > alphaAnimalMax) alphaAnimalMax = s.VisibleMaxZ;
                    if (IsFinite(s.VisibleCenterX))
                    {
                        alphaAnimalCenterXSum += s.VisibleCenterX;
                        alphaAnimalCount++;
                    }
                }
            }

            if (!isAnimal)
            {
                bool hasBody = alphaBodyMax > alphaBodyMin;
                bool hasHead = alphaHeadMax > alphaHeadMin;
                float bodyCenterX = alphaBodyCount > 0 ? alphaBodyCenterXSum / alphaBodyCount : 0f;
                float headCenterX = alphaHeadCount > 0 ? alphaHeadCenterXSum / alphaHeadCount : 0f;

                if (hasBody && hasHead)
                {
                    float minZ = Math.Min(alphaBodyMin, alphaHeadMin);
                    float maxZ = Math.Max(alphaBodyMax, alphaHeadMax);
                    if (maxZ > minZ + 0.01f)
                    {
                        return new AsfrPawnAnchor
                        {
                            Valid = true,
                            UsedAlphaBounds = true,
                            MinZ = minZ,
                            MaxZ = maxZ,
                            CenterX = bodyCenterX
                        };
                    }
                }
                else if (hasBody && alphaBodyMax > alphaBodyMin + 0.01f)
                {
                    return new AsfrPawnAnchor
                    {
                        Valid = true,
                        UsedAlphaBounds = true,
                        MinZ = alphaBodyMin,
                        MaxZ = alphaBodyMax,
                        CenterX = bodyCenterX
                    };
                }
                else if (hasHead && alphaHeadMax > alphaHeadMin + 0.01f)
                {
                    return new AsfrPawnAnchor
                    {
                        Valid = true,
                        UsedAlphaBounds = true,
                        MinZ = alphaHeadMin,
                        MaxZ = alphaHeadMax,
                        CenterX = headCenterX
                    };
                }
            }
            else
            {
                if (alphaAnimalMax > alphaAnimalMin + 0.01f)
                {
                    return new AsfrPawnAnchor
                    {
                        Valid = true,
                        UsedAlphaBounds = true,
                        MinZ = alphaAnimalMin,
                        MaxZ = alphaAnimalMax,
                        CenterX = alphaAnimalCount > 0 ? alphaAnimalCenterXSum / alphaAnimalCount : 0f
                    };
                }
            }

            // Explicit U01 fixed-trim compatibility fallback using strictly primary subject raw bounds
            if (rawSubjectMax <= rawSubjectMin + 0.0001f)
            {
                return new AsfrPawnAnchor { Valid = false, UsedAlphaBounds = false };
            }

            float rawSpan = rawSubjectMax - rawSubjectMin;
            float visMinZ;
            float visMaxZ;
            if (!isAnimal)
            {
                visMinZ = rawBodyMax > rawBodyMin
                    ? rawBodyMin + legacyHumanBodyBottomTrim * (rawBodyMax - rawBodyMin)
                    : rawSubjectMin + 0.24f * rawSpan;
                visMaxZ = rawHeadMax > rawHeadMin
                    ? rawHeadMin + legacyHumanHeadTopTrim * (rawHeadMax - rawHeadMin)
                    : rawSubjectMax - 0.26f * rawSpan;
            }
            else
            {
                float aMin = rawAnimalMax > rawAnimalMin ? rawAnimalMin : rawSubjectMin;
                float aMax = rawAnimalMax > rawAnimalMin ? rawAnimalMax : rawSubjectMax;
                float aSpan = aMax - aMin;
                visMinZ = aMin + 0.16f * aSpan;
                visMaxZ = aMax - 0.16f * aSpan;
            }

            if (visMaxZ <= visMinZ + 0.01f)
            {
                visMinZ = rawSubjectMin;
                visMaxZ = rawSubjectMax;
            }

            return new AsfrPawnAnchor
            {
                Valid = true,
                UsedAlphaBounds = false,
                MinZ = visMinZ,
                MaxZ = visMaxZ,
                CenterX = 0f
            };
        }

        // --- Deterministic V3-B Threshold Field (1:1 parity with Lab-R2/Prototype/v3-core.js) ---

        /// <summary>
        /// Deterministic per-pawn seed derived strictly from persistent identity (thingIDNumber + defName).
        /// Never uses frame count, wall-clock time, object address, string.GetHashCode, or Verse.Rand.
        /// </summary>
        public static int ComputeStablePawnSeed(int thingIdNumber, string defName)
        {
            unchecked
            {
                uint h = 2166136261u;
                if (!string.IsNullOrEmpty(defName))
                {
                    for (int i = 0; i < defName.Length; i++)
                    {
                        h ^= defName[i];
                        h *= 16777619u;
                    }
                }

                uint id = (uint)thingIdNumber;
                h ^= id & 0xFFu;
                h *= 16777619u;
                h ^= (id >> 8) & 0xFFu;
                h *= 16777619u;
                h ^= (id >> 16) & 0xFFu;
                h *= 16777619u;
                h ^= (id >> 24) & 0xFFu;
                h *= 16777619u;
                h ^= h >> 16;
                return (int)(h & 0x7FFFFFFFu);
            }
        }

        public static uint HashU32(int ix, int iy, int seed)
        {
            unchecked
            {
                uint h = (uint)(ix * 374761393 + iy * 668265263 + seed * 2147483647);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return h;
            }
        }

        public static float Hash01(int ix, int iy, int seed)
        {
            return (HashU32(ix, iy, seed) & 0x00FFFFFFu) / 16777215.0f;
        }

        public static float ValueNoise2D(float x, float y, int seed)
        {
            int xi = (int)Math.Floor(x);
            int yi = (int)Math.Floor(y);
            float tx = x - xi;
            float ty = y - yi;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            float a = Hash01(xi, yi, seed);
            float b = Hash01(xi + 1, yi, seed);
            float c = Hash01(xi, yi + 1, seed);
            float d = Hash01(xi + 1, yi + 1, seed);
            float top = a + (b - a) * tx;
            float bot = c + (d - c) * tx;
            return top + (bot - top) * ty;
        }

        public static float RemapHeight(float h)
        {
            if (h < 0f)
            {
                return -0.02f * (1f - 1f / (1f - h));
            }

            if (h > 1f)
            {
                return 1f + 0.02f * (1f - 1f / (1f + (h - 1f)));
            }

            return h;
        }

        public static float EdgeScale(float h)
        {
            float hc = Clamp01(h);
            float bot = Math.Min(1f, hc / 0.06f);
            float top = Math.Min(1f, (1f - hc) / 0.06f);
            return 0.30f + 0.70f * bot * top;
        }

        public static float EvaluateStraightThreshold(float yNorm)
        {
            return Clamp(RemapHeight(yNorm), 0.001f, 0.999f);
        }

        public static float EvaluateBlockThreshold(float xNorm, float yNorm, int seed, AsfrVisualV3Config config)
        {
            float cs = Math.Max(0.01f, config.CellSize);
            int ix = (int)Math.Floor(xNorm / cs);
            int iy = (int)Math.Floor(yNorm / cs);
            return EvaluateBlockCellThreshold(ix, iy, seed, config);
        }

        public static float EvaluateBlockCellThreshold(int ix, int iy, int seed, AsfrVisualV3Config config)
        {
            float cs = Math.Max(0.01f, config.CellSize);
            float cellH = (iy + 0.5f) * cs;
            float hEff = RemapHeight(cellH);
            float scale = EdgeScale(cellH);

            float fineR = Hash01(ix, iy, seed);
            int coarseIx = FloorDiv2(ix);
            int coarseIy = FloorDiv2(iy);
            float coarseR = Hash01(coarseIx, coarseIy, seed ^ 0x517CC1B7);
            float rank = 0.65f * fineR + 0.35f * coarseR;

            float offset = (rank - 0.5f) * config.BandWidth;
            float role = Hash01(ix, iy, seed ^ 0x27D4EB2D);
            float mag = 0.40f + 0.60f * Hash01(ix, iy, seed ^ 0x165667B1);

            if (role < config.LeadChance)
            {
                offset = -0.5f * config.BandWidth - config.LeadReach * mag;
            }
            else if (role < config.LeadChance + config.IslandChance)
            {
                offset = 0.5f * config.BandWidth + config.IslandLag * mag;
            }

            return Clamp(hEff + offset * scale, 0.001f, 0.999f);
        }

        public static float EvaluateNoiseThreshold(float xNorm, float yNorm, int seed, AsfrVisualV3Config config)
        {
            float cs = Math.Max(0.01f, config.CellSize);
            float hEff = RemapHeight(yNorm);
            float scale = EdgeScale(yNorm);

            float f1 = 1f / (cs * 2.4f);
            float f2 = 1f / (cs * 0.95f);
            float n1 = ValueNoise2D(xNorm * f1 + 3.7f, yNorm * f1 - 2.1f, seed);
            float n2 = ValueNoise2D(xNorm * f2 - 5.3f, yNorm * f2 + 4.9f, seed ^ 0x6C8E9CF5);
            float combined = 0.62f * n1 + 0.38f * n2;
            float offset = (combined - 0.5f) * (config.BandWidth * 1.25f);

            float fSpot = 1f / (cs * 1.35f);
            float spot = ValueNoise2D(xNorm * fSpot + 11.1f, yNorm * fSpot + 7.3f, seed ^ 0x3B9ACA07);
            if (config.LeadChance > 0f && spot > 1f - config.LeadChance * 1.45f)
            {
                float k = Clamp01((spot - (1f - config.LeadChance * 1.45f)) / Math.Max(0.05f, config.LeadChance * 1.45f));
                offset -= config.LeadReach * (0.35f + 0.65f * k);
            }
            else if (config.IslandChance > 0f && spot < config.IslandChance * 1.45f)
            {
                float k = Clamp01((config.IslandChance * 1.45f - spot) / Math.Max(0.05f, config.IslandChance * 1.45f));
                offset += config.IslandLag * (0.35f + 0.65f * k);
            }

            return Clamp(hEff + offset * scale, 0.001f, 0.999f);
        }

        public static float EvaluateThreshold(float xNorm, float yNorm, int seed, AsfrVisualV3Config config)
        {
            if (config.Mode == AsfrVisualV3Mode.Straight)
            {
                return EvaluateStraightThreshold(yNorm);
            }

            if (config.Mode == AsfrVisualV3Mode.Noise)
            {
                return EvaluateNoiseThreshold(xNorm, yNorm, seed, config);
            }

            return EvaluateBlockThreshold(xNorm, yNorm, seed, config);
        }

        /// <summary>
        /// Monotonic f(P) = P with explicit endpoint guarantees (0 -> always empty, 1 -> always full).
        /// </summary>
        public static bool IsCovered(float threshold, float progress01)
        {
            if (progress01 <= 0f)
            {
                return false;
            }

            if (progress01 >= 1f)
            {
                return true;
            }

            return threshold <= progress01;
        }

        /// <summary>
        /// Computes a conservative lower/upper bound on possible thresholds for a node's vertical span
        /// so empty/full nodes never truncate leading flecks or trailing islands.
        /// </summary>
        public static float MaxNegativePerturbation(AsfrVisualV3Config config)
        {
            if (config.Mode == AsfrVisualV3Mode.Straight) return 0f;
            float bandHalf = config.Mode == AsfrVisualV3Mode.Noise
                ? config.BandWidth * 0.625f
                : config.BandWidth * 0.5f;
            return bandHalf + (config.LeadChance > 0f ? config.LeadReach : 0f) + config.CellSize;
        }

        public static float MaxPositivePerturbation(AsfrVisualV3Config config)
        {
            if (config.Mode == AsfrVisualV3Mode.Straight) return 0f;
            float bandHalf = config.Mode == AsfrVisualV3Mode.Noise
                ? config.BandWidth * 0.625f
                : config.BandWidth * 0.5f;
            return bandHalf + (config.IslandChance > 0f ? config.IslandLag : 0f) + config.CellSize;
        }

        /// <summary>
        /// Classifies node coverage (Empty / Partial / Full) and, when Partial, emits row-run-merged
        /// mesh-local quads with exact interpolated UVs.
        /// - Axis-aligned Block path: exact cell-grid evaluation over the FULL visible region using O(1)
        ///   vertical frontier-band culling (never truncates right/top).
        /// - General path (Straight, Noise, rotated nodes): mesh-aligned cell-center approximation
        ///   (preserves monotonicity, exact reverse playback, endpoints, non-overlap, and exact UVs).
        /// </summary>
        public static AsfrNodeCoverageState BuildMergedQuads(
            AsfrMeshGridDesc desc,
            AsfrPawnAnchor anchor,
            float progress01,
            int seed,
            AsfrVisualV3Config config,
            List<AsfrQuad2D> outQuads)
        {
            outQuads.Clear();
            if (progress01 <= 0f)
            {
                return AsfrNodeCoverageState.Empty;
            }

            if (progress01 >= 1f)
            {
                return AsfrNodeCoverageState.Full;
            }

            float visTxMin = Clamp01(desc.VisTxMin);
            float visTxMax = Clamp01(desc.VisTxMax);
            float visTzMin = Clamp01(desc.VisTzMin);
            float visTzMax = Clamp01(desc.VisTzMax);
            if (visTxMax <= visTxMin + 1e-5f || visTzMax <= visTzMin + 1e-5f)
            {
                visTxMin = 0f;
                visTxMax = 1f;
                visTzMin = 0f;
                visTzMax = 1f;
            }

            float meshSpanX = desc.MeshMaxX - desc.MeshMinX;
            float meshSpanZ = desc.MeshMaxZ - desc.MeshMinZ;
            if (meshSpanX <= 1e-5f || meshSpanZ <= 1e-5f)
            {
                return AsfrNodeCoverageState.Empty;
            }

            float subMinX = desc.MeshMinX + visTxMin * meshSpanX;
            float subMaxX = desc.MeshMinX + visTxMax * meshSpanX;
            float subMinZ = desc.MeshMinZ + visTzMin * meshSpanZ;
            float subMaxZ = desc.MeshMinZ + visTzMax * meshSpanZ;

            // Compute pawn-local Z span of this node's visible sub-rect
            float z00 = desc.M20 * subMinX + desc.M22 * subMinZ + desc.M23;
            float z10 = desc.M20 * subMaxX + desc.M22 * subMinZ + desc.M23;
            float z01 = desc.M20 * subMinX + desc.M22 * subMaxZ + desc.M23;
            float z11 = desc.M20 * subMaxX + desc.M22 * subMaxZ + desc.M23;
            float nodeMinLocalZ = Math.Min(Math.Min(z00, z10), Math.Min(z01, z11));
            float nodeMaxLocalZ = Math.Max(Math.Max(z00, z10), Math.Max(z01, z11));

            float span = anchor.Span;
            float minYNorm = (nodeMinLocalZ - anchor.MinZ) / span;
            float maxYNorm = (nodeMaxLocalZ - anchor.MinZ) / span;

            // Safe conservative short-circuit that NEVER clips leading flecks or trailing islands
            float maxAhead = MaxNegativePerturbation(config);
            float maxBehind = MaxPositivePerturbation(config);
            if (progress01 < RemapHeight(minYNorm) - maxAhead - 0.002f)
            {
                return AsfrNodeCoverageState.Empty;
            }

            if (progress01 > RemapHeight(maxYNorm) + maxBehind + 0.002f)
            {
                return AsfrNodeCoverageState.Full;
            }

            bool axisAligned = Math.Abs(desc.M02) < 1e-4f
                && Math.Abs(desc.M20) < 1e-4f
                && Math.Abs(desc.M00) > 1e-5f
                && Math.Abs(desc.M22) > 1e-5f;

            if (axisAligned && config.Mode == AsfrVisualV3Mode.Block)
            {
                return BuildAxisAlignedBlockQuads(
                    desc,
                    subMinX,
                    subMaxX,
                    subMinZ,
                    subMaxZ,
                    anchor,
                    progress01,
                    seed,
                    config,
                    outQuads);
            }

            return BuildGeneralGridQuads(
                desc,
                subMinX,
                subMaxX,
                subMinZ,
                subMaxZ,
                anchor,
                progress01,
                seed,
                config,
                outQuads);
        }

        private static AsfrNodeCoverageState BuildGeneralGridQuads(
            AsfrMeshGridDesc desc,
            float subMinX,
            float subMaxX,
            float subMinZ,
            float subMaxZ,
            AsfrPawnAnchor anchor,
            float progress01,
            int seed,
            AsfrVisualV3Config config,
            List<AsfrQuad2D> outQuads)
        {
            float span = anchor.Span;
            float cs = Math.Max(0.01f, config.CellSize);
            float localW = (float)Math.Sqrt(desc.M00 * desc.M00 + desc.M20 * desc.M20) * (subMaxX - subMinX);
            float localH = (float)Math.Sqrt(desc.M02 * desc.M02 + desc.M22 * desc.M22) * (subMaxZ - subMinZ);
            float stepWorld = cs * span * (config.Mode == AsfrVisualV3Mode.Noise ? 0.55f : 0.75f);
            int cols = ClampInt((int)Math.Ceiling(localW / Math.Max(1e-4f, stepWorld)), 1, 64);
            int rows = ClampInt((int)Math.Ceiling(localH / Math.Max(1e-4f, stepWorld)), 1, 64);

            float dx = (subMaxX - subMinX) / cols;
            float dz = (subMaxZ - subMinZ) / rows;
            int totalCells = cols * rows;
            int coveredCells = 0;

            bool hasFullRunStrip = false;
            float fullStripZ0 = 0f;
            float fullStripZ1 = 0f;

            for (int r = 0; r < rows; r++)
            {
                float mz0 = subMinZ + r * dz;
                float mz1 = r == rows - 1 ? subMaxZ : subMinZ + (r + 1) * dz;
                float mzMid = 0.5f * (mz0 + mz1);

                int runStart = -1;
                int rowCoveredCount = 0;
                int rowRunCount = 0;
                int singleRunStart = 0;
                int singleRunEnd = 0;

                for (int c = 0; c <= cols; c++)
                {
                    bool cov = false;
                    if (c < cols)
                    {
                        float mxMid = subMinX + (c + 0.5f) * dx;
                        float lx = desc.M00 * mxMid + desc.M02 * mzMid + desc.M03;
                        float lz = desc.M20 * mxMid + desc.M22 * mzMid + desc.M23;
                        float xNorm = (lx - anchor.CenterX) / span;
                        float yNorm = (lz - anchor.MinZ) / span;
                        float thr = EvaluateThreshold(xNorm, yNorm, seed, config);
                        cov = IsCovered(thr, progress01);
                    }

                    if (cov)
                    {
                        coveredCells++;
                        rowCoveredCount++;
                        if (runStart < 0) runStart = c;
                    }
                    else if (runStart >= 0)
                    {
                        rowRunCount++;
                        singleRunStart = runStart;
                        singleRunEnd = c;
                        if (!(runStart == 0 && c == cols))
                        {
                            if (hasFullRunStrip)
                            {
                                EmitQuad(desc, subMinX, fullStripZ0, subMaxX, fullStripZ1, outQuads);
                                hasFullRunStrip = false;
                            }

                            float rx0 = subMinX + runStart * dx;
                            float rx1 = c == cols ? subMaxX : subMinX + c * dx;
                            EmitQuad(desc, rx0, mz0, rx1, mz1, outQuads);
                        }

                        runStart = -1;
                    }
                }

                if (rowCoveredCount == cols && rowRunCount == 1 && singleRunStart == 0 && singleRunEnd == cols)
                {
                    if (!hasFullRunStrip)
                    {
                        hasFullRunStrip = true;
                        fullStripZ0 = mz0;
                        fullStripZ1 = mz1;
                    }
                    else
                    {
                        fullStripZ1 = mz1;
                    }
                }
                else if (hasFullRunStrip)
                {
                    EmitQuad(desc, subMinX, fullStripZ0, subMaxX, fullStripZ1, outQuads);
                    hasFullRunStrip = false;
                }
            }

            if (hasFullRunStrip)
            {
                EmitQuad(desc, subMinX, fullStripZ0, subMaxX, fullStripZ1, outQuads);
            }

            if (coveredCells == 0)
            {
                outQuads.Clear();
                return AsfrNodeCoverageState.Empty;
            }

            if (coveredCells == totalCells)
            {
                outQuads.Clear();
                return AsfrNodeCoverageState.Full;
            }

            return AsfrNodeCoverageState.Partial;
        }

        private static AsfrNodeCoverageState BuildAxisAlignedBlockQuads(
            AsfrMeshGridDesc desc,
            float subMinX,
            float subMaxX,
            float subMinZ,
            float subMaxZ,
            AsfrPawnAnchor anchor,
            float progress01,
            int seed,
            AsfrVisualV3Config config,
            List<AsfrQuad2D> outQuads)
        {
            float span = anchor.Span;
            float cs = Math.Max(0.01f, config.CellSize);
            float cellWorld = cs * span;

            float lxA = desc.M00 * subMinX + desc.M03;
            float lxB = desc.M00 * subMaxX + desc.M03;
            float lxMin = Math.Min(lxA, lxB);
            float lxMax = Math.Max(lxA, lxB);

            float lzA = desc.M22 * subMinZ + desc.M23;
            float lzB = desc.M22 * subMaxZ + desc.M23;
            float lzMin = Math.Min(lzA, lzB);
            float lzMax = Math.Max(lzA, lzB);

            int ixMin = (int)Math.Floor((lxMin - anchor.CenterX) / cellWorld);
            int ixMax = (int)Math.Floor((lxMax - anchor.CenterX - 1e-6f) / cellWorld);
            int iyMin = (int)Math.Floor((lzMin - anchor.MinZ) / cellWorld);
            int iyMax = (int)Math.Floor((lzMax - anchor.MinZ - 1e-6f) / cellWorld);
            if (ixMax < ixMin) ixMax = ixMin;
            if (iyMax < iyMin) iyMax = iyMin;

            long colsLong = (long)ixMax - ixMin + 1;
            float baseMaxPos = 0.5f * config.BandWidth + (config.IslandChance > 0f ? config.IslandLag : 0f);
            float baseMaxNeg = 0.5f * config.BandWidth + (config.LeadChance > 0f ? config.LeadReach : 0f);

            // Analytical O(1) vertical frontier bounds:
            // Any row strictly below solidCutoffIy is 100% covered across all ix;
            // any row strictly above emptyCutoffIy is 0% covered across all ix.
            // Only rows in [activeIyMin..activeIyMax] can contain partial runs.
            int activeIyMin = iyMin;
            int activeIyMax = iyMax;

            // Advance activeIyMin past guaranteed-solid rows (O(1) math jump + exact refinement)
            float approxSolidH = progress01 - baseMaxPos - 0.025f;
            if (approxSolidH > 0f)
            {
                int guessStart = (int)Math.Floor(approxSolidH / cs) - 2;
                if (guessStart > activeIyMin)
                {
                    activeIyMin = Math.Min(guessStart, iyMax + 1);
                }
            }

            while (activeIyMin <= iyMax && IsRowGuaranteedSolid(activeIyMin, cs, baseMaxPos, progress01))
            {
                activeIyMin++;
            }

            // Retreat activeIyMax past guaranteed-empty rows (O(1) math jump + exact refinement)
            float approxEmptyH = progress01 + baseMaxNeg + 0.025f;
            if (approxEmptyH < 1f)
            {
                int guessEnd = (int)Math.Ceiling(approxEmptyH / cs) + 2;
                if (guessEnd < activeIyMax)
                {
                    activeIyMax = Math.Max(guessEnd, activeIyMin - 1);
                }
            }

            while (activeIyMax >= activeIyMin && IsRowGuaranteedEmpty(activeIyMax, cs, baseMaxNeg, progress01))
            {
                activeIyMax--;
            }

            bool hasGuaranteedSolidBelow = activeIyMin > iyMin;
            bool hasGuaranteedEmptyAbove = activeIyMax < iyMax;
            int activeRowCount = activeIyMax >= activeIyMin ? (activeIyMax - activeIyMin + 1) : 0;

            // Pure O(1) full/empty resolution when active frontier does not intersect this node
            if (activeRowCount == 0)
            {
                if (hasGuaranteedSolidBelow && !hasGuaranteedEmptyAbove)
                {
                    return AsfrNodeCoverageState.Full;
                }

                if (!hasGuaranteedSolidBelow && hasGuaranteedEmptyAbove)
                {
                    return AsfrNodeCoverageState.Empty;
                }

                // Split cleanly at boundary between guaranteed solid below and guaranteed empty above
                if (hasGuaranteedSolidBelow)
                {
                    float splitLz = Clamp(anchor.MinZ + activeIyMin * cellWorld, lzMin, lzMax);
                    float invM22Split = 1f / desc.M22;
                    float mz0 = (lzMin - desc.M23) * invM22Split;
                    float mz1 = (splitLz - desc.M23) * invM22Split;
                    EmitQuad(desc, subMinX, Math.Min(mz0, mz1), subMaxX, Math.Max(mz0, mz1), outQuads);
                    return outQuads.Count > 0 ? AsfrNodeCoverageState.Partial : AsfrNodeCoverageState.Empty;
                }

                return AsfrNodeCoverageState.Empty;
            }

            // Extreme pathological stress budget: never truncate right/top; uniformly downsample full active band
            long activeCellsLong = colsLong * activeRowCount;
            if (colsLong > MaxExactCols || activeCellsLong > MaxExactActiveCells)
            {
                return BuildBudgetedFullRegionActiveBand(
                    desc,
                    subMinX,
                    subMaxX,
                    lzMin,
                    lzMax,
                    anchor,
                    cellWorld,
                    activeIyMin,
                    activeIyMax,
                    hasGuaranteedSolidBelow,
                    hasGuaranteedEmptyAbove,
                    progress01,
                    seed,
                    config,
                    outQuads);
            }

            int cols = (int)colsLong;
            float invM00 = 1f / desc.M00;
            float invM22 = 1f / desc.M22;

            bool hasFullStrip = false;
            float stripMinZ = 0f;
            float stripMaxZ = 0f;

            // Seed solid strip with all guaranteed-solid rows below activeIyMin in O(1)
            if (hasGuaranteedSolidBelow)
            {
                float solidTopLz = Math.Min(lzMax, anchor.MinZ + activeIyMin * cellWorld);
                if (solidTopLz > lzMin + 1e-6f)
                {
                    float mzA = (lzMin - desc.M23) * invM22;
                    float mzB = (solidTopLz - desc.M23) * invM22;
                    hasFullStrip = true;
                    stripMinZ = Math.Min(mzA, mzB);
                    stripMaxZ = Math.Max(mzA, mzB);
                }
            }

            int activeValidCells = 0;
            int activeCoveredCells = 0;

            for (int iy = activeIyMin; iy <= activeIyMax; iy++)
            {
                float rowLz0 = Math.Max(lzMin, anchor.MinZ + iy * cellWorld);
                float rowLz1 = Math.Min(lzMax, anchor.MinZ + (iy + 1) * cellWorld);
                if (rowLz1 <= rowLz0 + 1e-6f)
                {
                    continue;
                }

                activeValidCells += cols;

                float mzA = (rowLz0 - desc.M23) * invM22;
                float mzB = (rowLz1 - desc.M23) * invM22;
                float rowMz0 = Math.Min(mzA, mzB);
                float rowMz1 = Math.Max(mzA, mzB);

                int runStartIx = int.MinValue;
                int rowCovered = 0;

                for (int ix = ixMin; ix <= ixMax + 1; ix++)
                {
                    bool cov = false;
                    if (ix <= ixMax)
                    {
                        float thr = EvaluateBlockCellThreshold(ix, iy, seed, config);
                        cov = IsCovered(thr, progress01);
                    }

                    if (cov)
                    {
                        activeCoveredCells++;
                        rowCovered++;
                        if (runStartIx == int.MinValue) runStartIx = ix;
                    }
                    else if (runStartIx != int.MinValue)
                    {
                        bool isEntireRow = runStartIx == ixMin && ix == ixMax + 1;
                        if (isEntireRow)
                        {
                            if (!hasFullStrip)
                            {
                                hasFullStrip = true;
                                stripMinZ = rowMz0;
                                stripMaxZ = rowMz1;
                            }
                            else
                            {
                                if (rowMz0 < stripMinZ) stripMinZ = rowMz0;
                                if (rowMz1 > stripMaxZ) stripMaxZ = rowMz1;
                            }
                        }
                        else
                        {
                            if (hasFullStrip)
                            {
                                EmitQuad(desc, subMinX, stripMinZ, subMaxX, stripMaxZ, outQuads);
                                hasFullStrip = false;
                            }

                            float runLx0 = Math.Max(lxMin, anchor.CenterX + runStartIx * cellWorld);
                            float runLx1 = Math.Min(lxMax, anchor.CenterX + ix * cellWorld);
                            if (runLx1 > runLx0 + 1e-6f)
                            {
                                float mxA = (runLx0 - desc.M03) * invM00;
                                float mxB = (runLx1 - desc.M03) * invM00;
                                EmitQuad(desc, Math.Min(mxA, mxB), rowMz0, Math.Max(mxA, mxB), rowMz1, outQuads);
                            }
                        }

                        runStartIx = int.MinValue;
                    }
                }

                if (rowCovered < cols && hasFullStrip)
                {
                    EmitQuad(desc, subMinX, stripMinZ, subMaxX, stripMaxZ, outQuads);
                    hasFullStrip = false;
                }
            }

            if (hasFullStrip)
            {
                EmitQuad(desc, subMinX, stripMinZ, subMaxX, stripMaxZ, outQuads);
            }

            if (!hasGuaranteedSolidBelow && activeCoveredCells == 0)
            {
                outQuads.Clear();
                return AsfrNodeCoverageState.Empty;
            }

            if (!hasGuaranteedEmptyAbove && activeCoveredCells == activeValidCells)
            {
                outQuads.Clear();
                return AsfrNodeCoverageState.Full;
            }

            return AsfrNodeCoverageState.Partial;
        }

        private static AsfrNodeCoverageState BuildBudgetedFullRegionActiveBand(
            AsfrMeshGridDesc desc,
            float subMinX,
            float subMaxX,
            float lzMin,
            float lzMax,
            AsfrPawnAnchor anchor,
            float cellWorld,
            int activeIyMin,
            int activeIyMax,
            bool hasGuaranteedSolidBelow,
            bool hasGuaranteedEmptyAbove,
            float progress01,
            int seed,
            AsfrVisualV3Config config,
            List<AsfrQuad2D> outQuads)
        {
            float span = anchor.Span;
            float invM22 = 1f / desc.M22;
            float activeLz0 = Math.Max(lzMin, anchor.MinZ + activeIyMin * cellWorld);
            float activeLz1 = Math.Min(lzMax, anchor.MinZ + (activeIyMax + 1) * cellWorld);

            bool hasFullStrip = false;
            float stripMinZ = 0f;
            float stripMaxZ = 0f;

            if (hasGuaranteedSolidBelow && activeLz0 > lzMin + 1e-6f)
            {
                float mzA = (lzMin - desc.M23) * invM22;
                float mzB = (activeLz0 - desc.M23) * invM22;
                hasFullStrip = true;
                stripMinZ = Math.Min(mzA, mzB);
                stripMaxZ = Math.Max(mzA, mzB);
            }

            int rows = ClampInt(activeIyMax - activeIyMin + 1, 1, MaxDownsampledRows);
            int cols = ClampInt(MaxExactActiveCells / rows, 1, MaxDownsampledCols);
            float dx = (subMaxX - subMinX) / cols;
            float dlz = (activeLz1 - activeLz0) / rows;

            int activeValid = 0;
            int activeCovered = 0;

            for (int r = 0; r < rows; r++)
            {
                float rLz0 = activeLz0 + r * dlz;
                float rLz1 = r == rows - 1 ? activeLz1 : activeLz0 + (r + 1) * dlz;
                if (rLz1 <= rLz0 + 1e-6f)
                {
                    continue;
                }

                activeValid += cols;
                float mzA = (rLz0 - desc.M23) * invM22;
                float mzB = (rLz1 - desc.M23) * invM22;
                float rowMz0 = Math.Min(mzA, mzB);
                float rowMz1 = Math.Max(mzA, mzB);
                float yNorm = (0.5f * (rLz0 + rLz1) - anchor.MinZ) / span;

                int runStart = -1;
                int rowCov = 0;
                for (int c = 0; c <= cols; c++)
                {
                    bool cov = false;
                    if (c < cols)
                    {
                        float mxMid = subMinX + (c + 0.5f) * dx;
                        float lx = desc.M00 * mxMid + desc.M03;
                        float xNorm = (lx - anchor.CenterX) / span;
                        cov = IsCovered(EvaluateBlockThreshold(xNorm, yNorm, seed, config), progress01);
                    }

                    if (cov)
                    {
                        activeCovered++;
                        rowCov++;
                        if (runStart < 0) runStart = c;
                    }
                    else if (runStart >= 0)
                    {
                        if (runStart == 0 && c == cols)
                        {
                            if (!hasFullStrip)
                            {
                                hasFullStrip = true;
                                stripMinZ = rowMz0;
                                stripMaxZ = rowMz1;
                            }
                            else
                            {
                                if (rowMz0 < stripMinZ) stripMinZ = rowMz0;
                                if (rowMz1 > stripMaxZ) stripMaxZ = rowMz1;
                            }
                        }
                        else
                        {
                            if (hasFullStrip)
                            {
                                EmitQuad(desc, subMinX, stripMinZ, subMaxX, stripMaxZ, outQuads);
                                hasFullStrip = false;
                            }

                            float rx0 = subMinX + runStart * dx;
                            float rx1 = c == cols ? subMaxX : subMinX + c * dx;
                            EmitQuad(desc, rx0, rowMz0, rx1, rowMz1, outQuads);
                        }

                        runStart = -1;
                    }
                }

                if (rowCov < cols && hasFullStrip)
                {
                    EmitQuad(desc, subMinX, stripMinZ, subMaxX, stripMaxZ, outQuads);
                    hasFullStrip = false;
                }
            }

            if (hasFullStrip)
            {
                EmitQuad(desc, subMinX, stripMinZ, subMaxX, stripMaxZ, outQuads);
            }

            if (!hasGuaranteedSolidBelow && activeCovered == 0)
            {
                outQuads.Clear();
                return AsfrNodeCoverageState.Empty;
            }

            if (!hasGuaranteedEmptyAbove && activeCovered == activeValid)
            {
                outQuads.Clear();
                return AsfrNodeCoverageState.Full;
            }

            return AsfrNodeCoverageState.Partial;
        }

        private static bool IsRowGuaranteedSolid(int iy, float cs, float baseMaxPos, float progress01)
        {
            float cellH = (iy + 0.5f) * cs;
            float rowMaxT = Clamp(RemapHeight(cellH) + baseMaxPos * EdgeScale(cellH), 0.001f, 0.999f);
            return progress01 >= rowMaxT + 1e-6f;
        }

        private static bool IsRowGuaranteedEmpty(int iy, float cs, float baseMaxNeg, float progress01)
        {
            float cellH = (iy + 0.5f) * cs;
            float rowMinT = Clamp(RemapHeight(cellH) - baseMaxNeg * EdgeScale(cellH), 0.001f, 0.999f);
            return progress01 < rowMinT - 1e-6f;
        }

        private static void EmitQuad(
            AsfrMeshGridDesc desc,
            float mx0,
            float mz0,
            float mx1,
            float mz1,
            List<AsfrQuad2D> outQuads)
        {
            if (mx1 <= mx0 + 1e-6f || mz1 <= mz0 + 1e-6f)
            {
                return;
            }

            float invSpanX = 1f / Math.Max(1e-6f, desc.MeshMaxX - desc.MeshMinX);
            float invSpanZ = 1f / Math.Max(1e-6f, desc.MeshMaxZ - desc.MeshMinZ);

            float tx0 = Clamp01((mx0 - desc.MeshMinX) * invSpanX);
            float tx1 = Clamp01((mx1 - desc.MeshMinX) * invSpanX);
            float tz0 = Clamp01((mz0 - desc.MeshMinZ) * invSpanZ);
            float tz1 = Clamp01((mz1 - desc.MeshMinZ) * invSpanZ);

            outQuads.Add(new AsfrQuad2D
            {
                X0 = mx0,
                Z0 = mz0,
                X1 = mx1,
                Z1 = mz1,
                U0 = desc.UAtMinX + (desc.UAtMaxX - desc.UAtMinX) * tx0,
                U1 = desc.UAtMinX + (desc.UAtMaxX - desc.UAtMinX) * tx1,
                V0 = desc.VAtMinZ + (desc.VAtMaxZ - desc.VAtMinZ) * tz0,
                V1 = desc.VAtMinZ + (desc.VAtMaxZ - desc.VAtMinZ) * tz1
            });
        }

        private static int FloorDiv2(int v)
        {
            return v >= 0 ? (v >> 1) : ((v - 1) / 2);
        }

        private static bool IsFinite(float v)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v);
        }

        public static float Clamp(float v, float lo, float hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }

        public static float Clamp01(float v)
        {
            return v < 0f ? 0f : (v > 1f ? 1f : v);
        }

        public static int ClampInt(int v, int lo, int hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }
    }
}
