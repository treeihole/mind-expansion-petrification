using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    internal struct AsfrMeshUvLayout
    {
        internal bool Valid;
        internal float MeshMinX;
        internal float MeshMaxX;
        internal float MeshMinZ;
        internal float MeshMaxZ;
        internal float MeshY;
        internal float UAtMinX;
        internal float UAtMaxX;
        internal float VAtMinZ;
        internal float VAtMaxZ;
        internal bool NegativeNormalY;
    }

    internal struct AsfrVisualV3CacheStats
    {
        internal int TextureAlphaEntries;
        internal int TextureFailureEntries;
        internal int AlphaBoundsEntries;
        internal int MeshLayoutEntries;
        internal int ErosionMeshEntries;
        internal long EstimatedTextureAlphaBytes;
        internal long EstimatedErosionMeshBytes;
    }

    /// <summary>
    /// Unity/RimWorld runtime bridge for Visual V3-A (alpha bounds & unified pawn-local coordinates)
    /// and Visual V3-B (deterministic threshold field & row-run merged overlay mesh rendering).
    ///
    /// - Strictly main-thread GPU readback (never calls ReadPixels on worker threads).
    /// - Bounded caches with eviction and explicit ClearCaches() cleanup.
    /// - Clearly distinguishes Empty transparent textures, InvalidUv (tiled/out-of-range),
    ///   ReadFailed, and OffMainThread; failed resources log once and suppress per-frame retries.
    /// - Non-rectangular, rotated-UV, or tiled-UV meshes explicitly return false to fall back to U01.
    /// </summary>
    public static class AsfrVisualV3Pipeline
    {
        public static bool Enabled = true;
        public static AsfrVisualV3Config ActiveConfig = AsfrVisualV3Config.RecommendedDefault;
        public static AsfrVisualV3Config RingConfig = AsfrVisualV3Config.RingScanDefault;

        public const int MaxTextureEntries = 512;
        public const int MaxBoundsEntries = 1024;
        public const int MaxMeshLayoutEntries = 512;
        public const int MaxErosionMeshEntries = 768;
        private const int MaxReadbackDimension = 1024;

        internal sealed class TextureAlphaEntry
        {
            internal Texture Source;
            internal bool Failed;
            internal int Width;
            internal int Height;
            internal byte[] AlphaBottomUp;
        }

        private struct AlphaBoundsKey : IEquatable<AlphaBoundsKey>
        {
            internal readonly int TextureInstanceId;
            internal readonly int QU0;
            internal readonly int QV0;
            internal readonly int QU1;
            internal readonly int QV1;
            internal readonly byte AlphaMin8;
            internal readonly byte FlipBits;

            internal AlphaBoundsKey(
                int textureInstanceId,
                float u0,
                float v0,
                float u1,
                float v1,
                byte alphaMin8,
                bool flipX,
                bool flipY)
            {
                TextureInstanceId = textureInstanceId;
                QU0 = Mathf.RoundToInt(u0 * 4096f);
                QV0 = Mathf.RoundToInt(v0 * 4096f);
                QU1 = Mathf.RoundToInt(u1 * 4096f);
                QV1 = Mathf.RoundToInt(v1 * 4096f);
                AlphaMin8 = alphaMin8;
                FlipBits = (byte)((flipX ? 1 : 0) | (flipY ? 2 : 0));
            }

            public bool Equals(AlphaBoundsKey other)
            {
                return TextureInstanceId == other.TextureInstanceId
                    && QU0 == other.QU0
                    && QV0 == other.QV0
                    && QU1 == other.QU1
                    && QV1 == other.QV1
                    && AlphaMin8 == other.AlphaMin8
                    && FlipBits == other.FlipBits;
            }

            public override bool Equals(object obj)
            {
                return obj is AlphaBoundsKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = TextureInstanceId;
                    h = (h * 397) ^ QU0;
                    h = (h * 397) ^ QV0;
                    h = (h * 397) ^ QU1;
                    h = (h * 397) ^ QV1;
                    h = (h * 397) ^ AlphaMin8;
                    h = (h * 397) ^ FlipBits;
                    return h;
                }
            }
        }

        private struct ErosionMeshKey : IEquatable<ErosionMeshKey>
        {
            internal readonly int MeshInstanceId;
            internal readonly int Seed;
            internal readonly int ProgressStep;
            internal readonly int ConfigHash;
            internal readonly int QCenterX;
            internal readonly int QAnchorMinZ;
            internal readonly int QAnchorSpan;
            internal readonly int QM00;
            internal readonly int QM02;
            internal readonly int QM03;
            internal readonly int QM20;
            internal readonly int QM22;
            internal readonly int QM23;
            internal readonly int QVisRect;

            internal ErosionMeshKey(
                int meshInstanceId,
                int seed,
                int progressStep,
                int configHash,
                AsfrPawnAnchor anchor,
                AsfrMeshGridDesc desc)
            {
                MeshInstanceId = meshInstanceId;
                Seed = seed;
                ProgressStep = progressStep;
                ConfigHash = configHash;
                QCenterX = Mathf.RoundToInt(anchor.CenterX * 256f);
                QAnchorMinZ = Mathf.RoundToInt(anchor.MinZ * 256f);
                QAnchorSpan = Mathf.RoundToInt(anchor.Span * 256f);
                QM00 = Mathf.RoundToInt(desc.M00 * 256f);
                QM02 = Mathf.RoundToInt(desc.M02 * 256f);
                QM03 = Mathf.RoundToInt(desc.M03 * 256f);
                QM20 = Mathf.RoundToInt(desc.M20 * 256f);
                QM22 = Mathf.RoundToInt(desc.M22 * 256f);
                QM23 = Mathf.RoundToInt(desc.M23 * 256f);
                int vx0 = Mathf.Clamp(Mathf.RoundToInt(desc.VisTxMin * 255f), 0, 255);
                int vx1 = Mathf.Clamp(Mathf.RoundToInt(desc.VisTxMax * 255f), 0, 255);
                int vz0 = Mathf.Clamp(Mathf.RoundToInt(desc.VisTzMin * 255f), 0, 255);
                int vz1 = Mathf.Clamp(Mathf.RoundToInt(desc.VisTzMax * 255f), 0, 255);
                QVisRect = vx0 | (vx1 << 8) | (vz0 << 16) | (vz1 << 24);
            }

            public bool Equals(ErosionMeshKey other)
            {
                return MeshInstanceId == other.MeshInstanceId
                    && Seed == other.Seed
                    && ProgressStep == other.ProgressStep
                    && ConfigHash == other.ConfigHash
                    && QCenterX == other.QCenterX
                    && QAnchorMinZ == other.QAnchorMinZ
                    && QAnchorSpan == other.QAnchorSpan
                    && QM00 == other.QM00
                    && QM02 == other.QM02
                    && QM03 == other.QM03
                    && QM20 == other.QM20
                    && QM22 == other.QM22
                    && QM23 == other.QM23
                    && QVisRect == other.QVisRect;
            }

            public override bool Equals(object obj)
            {
                return obj is ErosionMeshKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = MeshInstanceId;
                    h = (h * 397) ^ Seed;
                    h = (h * 397) ^ ProgressStep;
                    h = (h * 397) ^ ConfigHash;
                    h = (h * 397) ^ QCenterX;
                    h = (h * 397) ^ QAnchorMinZ;
                    h = (h * 397) ^ QAnchorSpan;
                    h = (h * 397) ^ QM00;
                    h = (h * 397) ^ QM02;
                    h = (h * 397) ^ QM03;
                    h = (h * 397) ^ QM20;
                    h = (h * 397) ^ QM22;
                    h = (h * 397) ^ QM23;
                    h = (h * 397) ^ QVisRect;
                    return h;
                }
            }
        }

        private struct CachedMeshEntry
        {
            internal AsfrNodeCoverageState State;
            internal Mesh Mesh;
            internal int EstimatedBytes;
        }

        private static readonly object Gate = new object();

        private static readonly Dictionary<int, TextureAlphaEntry> TextureAlphaCache =
            new Dictionary<int, TextureAlphaEntry>(128);
        private static readonly Queue<int> TextureAlphaOrder = new Queue<int>(128);

        private static readonly Dictionary<AlphaBoundsKey, AsfrAlphaBoundsResult> BoundsCache =
            new Dictionary<AlphaBoundsKey, AsfrAlphaBoundsResult>(256);
        private static readonly Queue<AlphaBoundsKey> BoundsOrder = new Queue<AlphaBoundsKey>(256);

        private static readonly Dictionary<int, AsfrMeshUvLayout> MeshLayoutCache =
            new Dictionary<int, AsfrMeshUvLayout>(128);
        private static readonly Queue<int> MeshLayoutOrder = new Queue<int>(128);

        private static readonly Dictionary<ErosionMeshKey, CachedMeshEntry> ErosionMeshCache =
            new Dictionary<ErosionMeshKey, CachedMeshEntry>(256);
        private static readonly Queue<ErosionMeshKey> ErosionMeshOrder = new Queue<ErosionMeshKey>(256);

        // Main-thread reusable scratch buffers (zero per-frame heap allocations)
        private static readonly List<AsfrNodeBoundsSample> ScratchSamples = new List<AsfrNodeBoundsSample>(32);
        private static readonly List<AsfrQuad2D> ScratchQuads = new List<AsfrQuad2D>(64);

        public static void ClearCaches()
        {
            lock (Gate)
            {
                if (UnityData.IsInMainThread)
                {
                    foreach (KeyValuePair<ErosionMeshKey, CachedMeshEntry> kv in ErosionMeshCache)
                    {
                        if (kv.Value.Mesh != null)
                        {
                            UnityEngine.Object.Destroy(kv.Value.Mesh);
                        }
                    }
                }

                TextureAlphaCache.Clear();
                TextureAlphaOrder.Clear();
                BoundsCache.Clear();
                BoundsOrder.Clear();
                MeshLayoutCache.Clear();
                MeshLayoutOrder.Clear();
                ErosionMeshCache.Clear();
                ErosionMeshOrder.Clear();
            }

            AsfrPlanDUnity.ClearCaches();
        }

        internal static AsfrVisualV3CacheStats GetCacheStats()
        {
            lock (Gate)
            {
                int failures = 0;
                long texBytes = 0;
                foreach (KeyValuePair<int, TextureAlphaEntry> kv in TextureAlphaCache)
                {
                    if (kv.Value.Failed)
                    {
                        failures++;
                    }
                    else if (kv.Value.AlphaBottomUp != null)
                    {
                        texBytes += kv.Value.AlphaBottomUp.Length;
                    }
                }

                long meshBytes = 0;
                foreach (KeyValuePair<ErosionMeshKey, CachedMeshEntry> kv in ErosionMeshCache)
                {
                    meshBytes += kv.Value.EstimatedBytes;
                }

                return new AsfrVisualV3CacheStats
                {
                    TextureAlphaEntries = TextureAlphaCache.Count,
                    TextureFailureEntries = failures,
                    AlphaBoundsEntries = BoundsCache.Count,
                    MeshLayoutEntries = MeshLayoutCache.Count,
                    ErosionMeshEntries = ErosionMeshCache.Count,
                    EstimatedTextureAlphaBytes = texBytes,
                    EstimatedErosionMeshBytes = meshBytes
                };
            }
        }

        /// <summary>
        /// Computes unified pawn-local visible bounds strictly from primary subject nodes
        /// (Body/Head for humanlikes; AnimalPart for animals). Attachments/hair/apparel never
        /// set or pollute the anchor or its raw fallback bounds.
        /// </summary>
        internal static AsfrPawnAnchor ComputePawnAnchor(
            List<PawnGraphicDrawRequest> requests,
            Matrix4x4 invRoot,
            bool isAnimal,
            float legacyBodyBottomTrim,
            float legacyHeadTopTrim,
            byte alphaMin8)
        {
            ScratchSamples.Clear();
            if (requests == null || requests.Count == 0)
            {
                return new AsfrPawnAnchor { Valid = false };
            }

            for (int i = 0; i < requests.Count; i++)
            {
                PawnGraphicDrawRequest req = requests[i];
                if (req.mesh == null || req.material == null || ShouldSkipAnchorNode(req.node))
                {
                    continue;
                }

                AsfrNodeAnchorRole role = ClassifyAnchorRole(req.node, req.material.mainTexture, isAnimal);
                bool isPrimarySubject = isAnimal
                    ? (role == AsfrNodeAnchorRole.AnimalBody)
                    : (role == AsfrNodeAnchorRole.Body || role == AsfrNodeAnchorRole.Head);
                if (!isPrimarySubject)
                {
                    continue;
                }

                if (!AsfrUnityCompat.IsValidTrs(req.preDrawnComputedMatrix))
                {
                    continue;
                }

                Matrix4x4 localMatrix = invRoot * req.preDrawnComputedMatrix;
                float rawMinZ;
                float rawMaxZ;
                if (!TryGetBoundsLocalZRange(req.mesh, localMatrix, out rawMinZ, out rawMaxZ))
                {
                    continue;
                }

                AsfrNodeBoundsSample sample = new AsfrNodeBoundsSample
                {
                    Role = role,
                    HasVisibleAlpha = false,
                    RawMinZ = rawMinZ,
                    RawMaxZ = rawMaxZ
                };

                AsfrMeshUvLayout layout;
                AsfrAlphaBoundsResult alphaBounds;
                AsfrAlphaQueryStatus status = QueryMeshAndAlphaBounds(
                    req.mesh,
                    req.material,
                    alphaMin8,
                    out layout,
                    out alphaBounds);
                if (status == AsfrAlphaQueryStatus.Valid && alphaBounds.Valid)
                {
                    float visMinZ;
                    float visMaxZ;
                    float visCenterX;
                    if (TryProjectVisibleRectToLocal(
                            layout,
                            alphaBounds,
                            localMatrix,
                            out visMinZ,
                            out visMaxZ,
                            out visCenterX))
                    {
                        sample.HasVisibleAlpha = true;
                        sample.VisibleMinZ = visMinZ;
                        sample.VisibleMaxZ = visMaxZ;
                        sample.VisibleCenterX = visCenterX;
                    }
                }

                ScratchSamples.Add(sample);
            }

            return AsfrVisualV3Math.ResolvePawnAnchor(
                ScratchSamples,
                isAnimal,
                legacyBodyBottomTrim,
                legacyHeadTopTrim);
        }

        /// <summary>
        /// Resolves the V3-B irregular erosion overlay mesh for one eligible draw request.
        /// Explicitly returns false (triggering U01 straight-crop fallback) whenever mesh topology
        /// is non-rectangular/rotated-UV, material UV transform is invalid/tiled, texture read failed,
        /// or execution is off the main thread. Returns Empty (true) ONLY for confirmed empty textures.
        /// </summary>
        internal static bool TryResolveOverlayMesh(
            Mesh sourceMesh,
            Material baseMaterial,
            Matrix4x4 localMatrix,
            AsfrPawnAnchor anchor,
            float progress01,
            int pawnSeed,
            AsfrVisualV3Config config,
            out AsfrNodeCoverageState state,
            out Mesh overlayMesh)
        {
            state = AsfrNodeCoverageState.Empty;
            overlayMesh = null;

            if (!Enabled || sourceMesh == null || baseMaterial == null || !anchor.Valid)
            {
                return false;
            }

            if (progress01 <= 0f)
            {
                state = AsfrNodeCoverageState.Empty;
                return true;
            }

            if (progress01 >= 1f)
            {
                state = AsfrNodeCoverageState.Full;
                overlayMesh = sourceMesh;
                return true;
            }

            AsfrMeshUvLayout layout;
            if (!TryGetMeshUvLayout(sourceMesh, out layout) || !layout.Valid)
            {
                return false;
            }

            AsfrAlphaBoundsResult alphaBounds;
            AsfrAlphaQueryStatus alphaStatus = QueryAlphaBoundsForMaterial(
                layout,
                baseMaterial,
                config.AlphaMinInclusive8,
                out alphaBounds);

            if (alphaStatus == AsfrAlphaQueryStatus.Empty)
            {
                // Texture was read cleanly on valid UV window and confirmed 0 pixels >= alphaMin8
                state = AsfrNodeCoverageState.Empty;
                return true;
            }

            if (alphaStatus == AsfrAlphaQueryStatus.InvalidUv
                || alphaStatus == AsfrAlphaQueryStatus.ReadFailed
                || alphaStatus == AsfrAlphaQueryStatus.OffMainThread)
            {
                // Explicit true fallback to U01 straight crop (never silently run V3 on tiled/failed UVs)
                return false;
            }

            AsfrMeshGridDesc desc = new AsfrMeshGridDesc
            {
                MeshMinX = layout.MeshMinX,
                MeshMaxX = layout.MeshMaxX,
                MeshMinZ = layout.MeshMinZ,
                MeshMaxZ = layout.MeshMaxZ,
                MeshY = layout.MeshY,
                UAtMinX = layout.UAtMinX,
                UAtMaxX = layout.UAtMaxX,
                VAtMinZ = layout.VAtMinZ,
                VAtMaxZ = layout.VAtMaxZ,
                M00 = localMatrix.m00,
                M02 = localMatrix.m02,
                M03 = localMatrix.m03,
                M20 = localMatrix.m20,
                M22 = localMatrix.m22,
                M23 = localMatrix.m23,
                VisTxMin = alphaBounds.LocalUMin,
                VisTxMax = alphaBounds.LocalUMax,
                VisTzMin = alphaBounds.LocalVMin,
                VisTzMax = alphaBounds.LocalVMax
            };

            if (!IsFinite(desc.M00) || !IsFinite(desc.M02) || !IsFinite(desc.M03)
                || !IsFinite(desc.M20) || !IsFinite(desc.M22) || !IsFinite(desc.M23))
            {
                return false;
            }

            int step = Mathf.Clamp(
                Mathf.RoundToInt(progress01 * AsfrVisualV3Math.QuantizedProgressSteps),
                0,
                AsfrVisualV3Math.QuantizedProgressSteps);
            if (step <= 0)
            {
                state = AsfrNodeCoverageState.Empty;
                return true;
            }

            if (step >= AsfrVisualV3Math.QuantizedProgressSteps)
            {
                state = AsfrNodeCoverageState.Full;
                overlayMesh = sourceMesh;
                return true;
            }

            float qProgress = step / (float)AsfrVisualV3Math.QuantizedProgressSteps;
            return GetOrBuildCachedErosionMesh(
                sourceMesh,
                layout.NegativeNormalY,
                desc,
                anchor,
                qProgress,
                step,
                pawnSeed,
                config,
                out state,
                out overlayMesh);
        }

        /// <summary>
        /// Ring scan variant: driven strictly by ringWorldBoundaryZ mapped into pawn-local space
        /// (ring.DrawPos.z + state.MaterialBoundaryOffsetZ), NOT ordinary P * height.
        /// Guarantees 100% full coverage when workProgress01 >= 0.99999f.
        /// </summary>
        internal static bool TryResolveRingOverlayMesh(
            Mesh sourceMesh,
            Material baseMaterial,
            Matrix4x4 localMatrix,
            AsfrPawnAnchor anchor,
            float ringBoundaryLocalZ,
            float workProgress01,
            int pawnSeed,
            out AsfrNodeCoverageState state,
            out Mesh overlayMesh)
        {
            state = AsfrNodeCoverageState.Empty;
            overlayMesh = null;

            if (!Enabled || sourceMesh == null || baseMaterial == null || !anchor.Valid)
            {
                return false;
            }

            if (workProgress01 >= 0.99999f)
            {
                state = AsfrNodeCoverageState.Full;
                overlayMesh = sourceMesh;
                return true;
            }

            float ringFrontNorm = (ringBoundaryLocalZ - anchor.MinZ) / anchor.Span;
            if (float.IsNaN(ringFrontNorm) || float.IsInfinity(ringFrontNorm))
            {
                return false;
            }

            AsfrVisualV3Config cfg = RingConfig;
            float maxAhead = AsfrVisualV3Math.MaxNegativePerturbation(cfg);
            float maxBehind = AsfrVisualV3Math.MaxPositivePerturbation(cfg);

            if (ringFrontNorm <= -maxAhead - 0.02f)
            {
                state = AsfrNodeCoverageState.Empty;
                return true;
            }

            if (ringFrontNorm >= 1f + maxBehind + 0.02f)
            {
                state = AsfrNodeCoverageState.Full;
                overlayMesh = sourceMesh;
                return true;
            }

            float clampedProgress = Mathf.Clamp(ringFrontNorm, 0.001f, 0.999f);
            return TryResolveOverlayMesh(
                sourceMesh,
                baseMaterial,
                localMatrix,
                anchor,
                clampedProgress,
                pawnSeed,
                cfg,
                out state,
                out overlayMesh);
        }

        private static bool GetOrBuildCachedErosionMesh(
            Mesh sourceMesh,
            bool negativeNormalY,
            AsfrMeshGridDesc desc,
            AsfrPawnAnchor anchor,
            float qProgress,
            int step,
            int pawnSeed,
            AsfrVisualV3Config config,
            out AsfrNodeCoverageState state,
            out Mesh overlayMesh)
        {
            state = AsfrNodeCoverageState.Empty;
            overlayMesh = null;

            int configHash = ComputeConfigHash(config);
            ErosionMeshKey key = new ErosionMeshKey(
                sourceMesh.GetInstanceID(),
                pawnSeed,
                step,
                configHash,
                anchor,
                desc);

            lock (Gate)
            {
                CachedMeshEntry cached;
                if (ErosionMeshCache.TryGetValue(key, out cached))
                {
                    if (cached.State == AsfrNodeCoverageState.Empty)
                    {
                        state = AsfrNodeCoverageState.Empty;
                        return true;
                    }

                    if (cached.State == AsfrNodeCoverageState.Full)
                    {
                        state = AsfrNodeCoverageState.Full;
                        overlayMesh = sourceMesh;
                        return true;
                    }

                    if (cached.Mesh != null)
                    {
                        state = AsfrNodeCoverageState.Partial;
                        overlayMesh = cached.Mesh;
                        return true;
                    }

                    ErosionMeshCache.Remove(key);
                }
            }

            if (!UnityData.IsInMainThread)
            {
                return false;
            }

            AsfrNodeCoverageState builtState = AsfrVisualV3Math.BuildMergedQuads(
                desc,
                anchor,
                qProgress,
                pawnSeed,
                config,
                ScratchQuads);

            CachedMeshEntry entry;
            if (builtState == AsfrNodeCoverageState.Empty)
            {
                entry = new CachedMeshEntry { State = AsfrNodeCoverageState.Empty, Mesh = null, EstimatedBytes = 0 };
            }
            else if (builtState == AsfrNodeCoverageState.Full || ScratchQuads.Count == 0)
            {
                builtState = ScratchQuads.Count == 0 && builtState == AsfrNodeCoverageState.Partial
                    ? AsfrNodeCoverageState.Empty
                    : AsfrNodeCoverageState.Full;
                entry = new CachedMeshEntry { State = builtState, Mesh = null, EstimatedBytes = 0 };
            }
            else
            {
                Mesh builtMesh = CreateUnityMeshFromQuads(ScratchQuads, desc.MeshY, negativeNormalY, step);
                if (builtMesh == null)
                {
                    return false;
                }

                int estBytes = ScratchQuads.Count * 152 + 256;
                entry = new CachedMeshEntry
                {
                    State = AsfrNodeCoverageState.Partial,
                    Mesh = builtMesh,
                    EstimatedBytes = estBytes
                };
            }

            lock (Gate)
            {
                if (!ErosionMeshCache.ContainsKey(key))
                {
                    while (ErosionMeshCache.Count >= MaxErosionMeshEntries && ErosionMeshOrder.Count > 0)
                    {
                        ErosionMeshKey oldest = ErosionMeshOrder.Dequeue();
                        CachedMeshEntry evicted;
                        if (ErosionMeshCache.TryGetValue(oldest, out evicted))
                        {
                            ErosionMeshCache.Remove(oldest);
                            if (evicted.Mesh != null)
                            {
                                UnityEngine.Object.Destroy(evicted.Mesh);
                            }
                        }
                    }

                    ErosionMeshCache[key] = entry;
                    ErosionMeshOrder.Enqueue(key);
                }
                else if (entry.Mesh != null)
                {
                    UnityEngine.Object.Destroy(entry.Mesh);
                    entry = ErosionMeshCache[key];
                }
            }

            state = entry.State;
            overlayMesh = entry.State == AsfrNodeCoverageState.Full ? sourceMesh : entry.Mesh;
            return true;
        }

        private static Mesh CreateUnityMeshFromQuads(
            List<AsfrQuad2D> quads,
            float meshY,
            bool negativeNormalY,
            int step)
        {
            int qCount = quads.Count;
            if (qCount <= 0)
            {
                return null;
            }

            int vCount = qCount * 4;
            int tCount = qCount * 6;
            Vector3[] verts = new Vector3[vCount];
            Vector3[] normals = new Vector3[vCount];
            Vector2[] uvs = new Vector2[vCount];
            int[] tris = new int[tCount];

            Vector3 normal = negativeNormalY ? Vector3.down : Vector3.up;
            for (int i = 0; i < qCount; i++)
            {
                AsfrQuad2D q = quads[i];
                int vi = i * 4;
                int ti = i * 6;

                verts[vi] = new Vector3(q.X0, meshY, q.Z0);
                verts[vi + 1] = new Vector3(q.X0, meshY, q.Z1);
                verts[vi + 2] = new Vector3(q.X1, meshY, q.Z1);
                verts[vi + 3] = new Vector3(q.X1, meshY, q.Z0);

                normals[vi] = normal;
                normals[vi + 1] = normal;
                normals[vi + 2] = normal;
                normals[vi + 3] = normal;

                uvs[vi] = new Vector2(q.U0, q.V0);
                uvs[vi + 1] = new Vector2(q.U0, q.V1);
                uvs[vi + 2] = new Vector2(q.U1, q.V1);
                uvs[vi + 3] = new Vector2(q.U1, q.V0);

                if (!negativeNormalY)
                {
                    tris[ti] = vi;
                    tris[ti + 1] = vi + 1;
                    tris[ti + 2] = vi + 2;
                    tris[ti + 3] = vi;
                    tris[ti + 4] = vi + 2;
                    tris[ti + 5] = vi + 3;
                }
                else
                {
                    tris[ti] = vi;
                    tris[ti + 1] = vi + 2;
                    tris[ti + 2] = vi + 1;
                    tris[ti + 3] = vi;
                    tris[ti + 4] = vi + 3;
                    tris[ti + 5] = vi + 2;
                }
            }

            Mesh mesh = new Mesh
            {
                name = "ASFR_V3_Erosion_" + step,
                vertices = verts,
                normals = normals,
                uv = uvs,
                triangles = tris
            };
            AsfrUnityCompat.MarkHideAndDontSave(mesh);
            mesh.RecalculateBounds();
            return mesh;
        }

        internal static AsfrAlphaQueryStatus QueryMeshAndAlphaBounds(
            Mesh mesh,
            Material material,
            byte alphaMin8,
            out AsfrMeshUvLayout layout,
            out AsfrAlphaBoundsResult alphaBounds)
        {
            alphaBounds = AsfrAlphaBoundsResult.Invalid;
            if (!TryGetMeshUvLayout(mesh, out layout) || !layout.Valid)
            {
                return AsfrAlphaQueryStatus.InvalidUv;
            }

            return QueryAlphaBoundsForMaterial(layout, material, alphaMin8, out alphaBounds);
        }

        internal static AsfrAlphaQueryStatus QueryAlphaBoundsForMaterial(
            AsfrMeshUvLayout layout,
            Material material,
            byte alphaMin8,
            out AsfrAlphaBoundsResult result)
        {
            result = AsfrAlphaBoundsResult.Invalid;
            if (material == null)
            {
                return AsfrAlphaQueryStatus.ReadFailed;
            }

            Texture tex = material.mainTexture;
            if (tex == null || tex == BaseContent.BadTex)
            {
                return AsfrAlphaQueryStatus.ReadFailed;
            }

            Vector2 scale = material.mainTextureScale;
            Vector2 offset = material.mainTextureOffset;
            AsfrUvTransform matTransform = new AsfrUvTransform
            {
                ScaleX = scale.x,
                ScaleY = scale.y,
                OffsetX = offset.x,
                OffsetY = offset.y
            };

            AsfrAtlasWindow window = AsfrVisualV3Math.ResolveAtlasWindow(
                layout.UAtMinX,
                layout.UAtMaxX,
                layout.VAtMinZ,
                layout.VAtMaxZ,
                matTransform);
            if (!window.Valid)
            {
                return AsfrAlphaQueryStatus.InvalidUv;
            }

            TextureAlphaEntry alphaEntry;
            AsfrAlphaQueryStatus readStatus = TryGetTextureAlphaEntry(tex, out alphaEntry);
            if (readStatus != AsfrAlphaQueryStatus.Valid)
            {
                return readStatus;
            }

            AlphaBoundsKey key = new AlphaBoundsKey(
                tex.GetInstanceID(),
                window.UMin,
                window.VMin,
                window.UMax,
                window.VMax,
                alphaMin8,
                window.FlipX,
                window.FlipY);

            lock (Gate)
            {
                if (BoundsCache.TryGetValue(key, out result))
                {
                    return result.Valid ? AsfrAlphaQueryStatus.Valid : AsfrAlphaQueryStatus.Empty;
                }
            }

            result = AsfrVisualV3Math.ComputeAlphaBoundsBottomUp(
                alphaEntry.AlphaBottomUp,
                alphaEntry.Width,
                alphaEntry.Height,
                window.UMin,
                window.VMin,
                window.UMax,
                window.VMax,
                alphaMin8,
                window.FlipX,
                window.FlipY);

            lock (Gate)
            {
                if (!BoundsCache.ContainsKey(key))
                {
                    while (BoundsCache.Count >= MaxBoundsEntries && BoundsOrder.Count > 0)
                    {
                        BoundsCache.Remove(BoundsOrder.Dequeue());
                    }

                    BoundsCache[key] = result;
                    BoundsOrder.Enqueue(key);
                }
            }

            return result.Valid ? AsfrAlphaQueryStatus.Valid : AsfrAlphaQueryStatus.Empty;
        }

        internal static AsfrAlphaQueryStatus TryGetTextureAlphaEntry(Texture tex, out TextureAlphaEntry entry)
        {
            entry = null;
            if (tex == null || tex == BaseContent.BadTex)
            {
                return AsfrAlphaQueryStatus.ReadFailed;
            }

            int id = tex.GetInstanceID();
            lock (Gate)
            {
                if (TextureAlphaCache.TryGetValue(id, out entry))
                {
                    if (entry.Source != null && ReferenceEquals(entry.Source, tex))
                    {
                        return entry.Failed ? AsfrAlphaQueryStatus.ReadFailed : AsfrAlphaQueryStatus.Valid;
                    }

                    TextureAlphaCache.Remove(id);
                }
            }

            if (!UnityData.IsInMainThread)
            {
                return AsfrAlphaQueryStatus.OffMainThread;
            }

            entry = ReadTextureAlphaOnMainThread(tex);
            entry.Source = tex;
            lock (Gate)
            {
                if (!TextureAlphaCache.ContainsKey(id))
                {
                    while (TextureAlphaCache.Count >= MaxTextureEntries && TextureAlphaOrder.Count > 0)
                    {
                        TextureAlphaCache.Remove(TextureAlphaOrder.Dequeue());
                    }

                    TextureAlphaCache[id] = entry;
                    TextureAlphaOrder.Enqueue(id);
                }
                else
                {
                    entry = TextureAlphaCache[id];
                }
            }

            return entry.Failed ? AsfrAlphaQueryStatus.ReadFailed : AsfrAlphaQueryStatus.Valid;
        }

        private static TextureAlphaEntry ReadTextureAlphaOnMainThread(Texture source)
        {
            if (source == null || source.width <= 0 || source.height <= 0)
            {
                return new TextureAlphaEntry { Failed = true };
            }

            // Fast path: readable CPU Texture2D needs zero GPU RenderTexture blit
            Texture2D tex2d = source as Texture2D;
            if (tex2d != null && tex2d.isReadable && tex2d.width <= MaxReadbackDimension && tex2d.height <= MaxReadbackDimension)
            {
                try
                {
                    Color32[] pixels = tex2d.GetPixels32();
                    if (pixels != null && pixels.Length == tex2d.width * tex2d.height)
                    {
                        byte[] alpha = new byte[pixels.Length];
                        for (int i = 0; i < pixels.Length; i++)
                        {
                            alpha[i] = pixels[i].a;
                        }

                        return new TextureAlphaEntry
                        {
                            Failed = false,
                            Width = tex2d.width,
                            Height = tex2d.height,
                            AlphaBottomUp = alpha
                        };
                    }
                }
                catch (Exception ex)
                {
                    string name = !string.IsNullOrEmpty(source.name) ? source.name : ("tex#" + source.GetInstanceID());
                    Log.WarningOnce(
                        "[ASFR][V3-A] Direct Texture2D.GetPixels32 failed for '" + name
                        + "', falling back to RenderTexture readback: " + ex.GetType().Name + ": " + ex.Message,
                        ("ASFR_V3A_DirectRead_" + name).GetHashCode());
                }
            }

            int w = Mathf.Clamp(source.width, 1, MaxReadbackDimension);
            int h = Mathf.Clamp(source.height, 1, MaxReadbackDimension);
            RenderTexture rt = null;
            RenderTexture prev = RenderTexture.active;
            Texture2D readable = null;

            try
            {
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;

                readable = new Texture2D(w, h, TextureFormat.RGBA32, false);
                readable.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                readable.Apply(false, false);

                Color32[] pixels = readable.GetPixels32();
                if (pixels == null || pixels.Length < w * h)
                {
                    LogReadbackFailureOnce(source, "empty pixel buffer");
                    return new TextureAlphaEntry { Failed = true };
                }

                byte[] alpha = new byte[w * h];
                for (int i = 0; i < alpha.Length; i++)
                {
                    alpha[i] = pixels[i].a;
                }

                return new TextureAlphaEntry
                {
                    Failed = false,
                    Width = w,
                    Height = h,
                    AlphaBottomUp = alpha
                };
            }
            catch (Exception ex)
            {
                LogReadbackFailureOnce(source, ex.GetType().Name + ": " + ex.Message);
                return new TextureAlphaEntry { Failed = true };
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null)
                {
                    RenderTexture.ReleaseTemporary(rt);
                }

                if (readable != null)
                {
                    UnityEngine.Object.Destroy(readable);
                }
            }
        }

        private static void LogReadbackFailureOnce(Texture source, string reason)
        {
            string name = source != null && !string.IsNullOrEmpty(source.name)
                ? source.name
                : (source != null ? "tex#" + source.GetInstanceID() : "unnamed");
            Log.WarningOnce(
                "[ASFR][V3-A] Alpha bounds fallback for '" + name + "': " + reason,
                ("ASFR_V3A_ReadFail_" + name).GetHashCode());
        }

        internal static bool TryGetMeshUvLayout(Mesh mesh, out AsfrMeshUvLayout layout)
        {
            layout = default(AsfrMeshUvLayout);
            if (mesh == null)
            {
                return false;
            }

            int id = mesh.GetInstanceID();
            lock (Gate)
            {
                if (MeshLayoutCache.TryGetValue(id, out layout))
                {
                    return layout.Valid;
                }
            }

            if (!UnityData.IsInMainThread)
            {
                return false;
            }

            layout = AnalyzeMeshUvLayout(mesh);
            lock (Gate)
            {
                if (!MeshLayoutCache.ContainsKey(id))
                {
                    while (MeshLayoutCache.Count >= MaxMeshLayoutEntries && MeshLayoutOrder.Count > 0)
                    {
                        MeshLayoutCache.Remove(MeshLayoutOrder.Dequeue());
                    }

                    MeshLayoutCache[id] = layout;
                    MeshLayoutOrder.Enqueue(id);
                }
            }

            return layout.Valid;
        }

        private static AsfrMeshUvLayout AnalyzeMeshUvLayout(Mesh mesh)
        {
            AsfrMeshUvLayout invalid = new AsfrMeshUvLayout { Valid = false };
            try
            {
                Vector3[] verts = mesh.vertices;
                Vector2[] uvs = mesh.uv;
                int[] tris = mesh.triangles;
                if (verts == null || uvs == null || tris == null || verts.Length < 4 || uvs.Length != verts.Length)
                {
                    return invalid;
                }

                int n = verts.Length;
                float[] vx = new float[n];
                float[] vy = new float[n];
                float[] vz = new float[n];
                float[] u = new float[n];
                float[] v = new float[n];
                for (int i = 0; i < n; i++)
                {
                    vx[i] = verts[i].x;
                    vy[i] = verts[i].y;
                    vz[i] = verts[i].z;
                    u[i] = uvs[i].x;
                    v[i] = uvs[i].y;
                }

                AsfrMeshTopologyResult topo;
                if (!AsfrVisualV3Math.TryAnalyzeRectangularQuadMesh(vx, vy, vz, u, v, tris, out topo) || !topo.Valid)
                {
                    return invalid;
                }

                return new AsfrMeshUvLayout
                {
                    Valid = true,
                    MeshMinX = topo.MeshMinX,
                    MeshMaxX = topo.MeshMaxX,
                    MeshMinZ = topo.MeshMinZ,
                    MeshMaxZ = topo.MeshMaxZ,
                    MeshY = topo.MeshY,
                    UAtMinX = topo.UAtMinX,
                    UAtMaxX = topo.UAtMaxX,
                    VAtMinZ = topo.VAtMinZ,
                    VAtMaxZ = topo.VAtMaxZ,
                    NegativeNormalY = topo.NegativeNormalY
                };
            }
            catch (Exception ex)
            {
                string meshName = mesh != null && !string.IsNullOrEmpty(mesh.name)
                    ? mesh.name
                    : (mesh != null ? "mesh#" + mesh.GetInstanceID() : "unnamed");
                Log.WarningOnce(
                    "[ASFR][V3-A] Mesh topology analysis fallback for '" + meshName + "': "
                    + ex.GetType().Name + ": " + ex.Message,
                    ("ASFR_V3A_MeshFail_" + meshName).GetHashCode());
                return invalid;
            }
        }

        internal static bool TryProjectVisibleRectToLocal(
            AsfrMeshUvLayout layout,
            AsfrAlphaBoundsResult alpha,
            Matrix4x4 localMatrix,
            out float minZ,
            out float maxZ,
            out float centerX)
        {
            minZ = float.MaxValue;
            maxZ = float.MinValue;
            centerX = 0f;

            float spanX = layout.MeshMaxX - layout.MeshMinX;
            float spanZ = layout.MeshMaxZ - layout.MeshMinZ;
            float x0 = layout.MeshMinX + alpha.LocalUMin * spanX;
            float x1 = layout.MeshMinX + alpha.LocalUMax * spanX;
            float z0 = layout.MeshMinZ + alpha.LocalVMin * spanZ;
            float z1 = layout.MeshMinZ + alpha.LocalVMax * spanZ;
            float y = layout.MeshY;

            float minX = float.MaxValue;
            float maxX = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector3 pt = new Vector3((i & 1) == 0 ? x0 : x1, y, (i & 2) == 0 ? z0 : z1);
                Vector3 lp = localMatrix.MultiplyPoint3x4(pt);
                if (!IsFinite(lp.x) || !IsFinite(lp.z))
                {
                    return false;
                }

                if (lp.z < minZ) minZ = lp.z;
                if (lp.z > maxZ) maxZ = lp.z;
                if (lp.x < minX) minX = lp.x;
                if (lp.x > maxX) maxX = lp.x;
            }

            centerX = 0.5f * (minX + maxX);
            return maxZ > minZ;
        }

        internal static bool TryGetBoundsLocalZRange(
            Mesh mesh,
            Matrix4x4 localMatrix,
            out float minZ,
            out float maxZ)
        {
            minZ = float.MaxValue;
            maxZ = float.MinValue;
            if (mesh == null)
            {
                return false;
            }

            Bounds bounds = mesh.bounds;
            Vector3 center = bounds.center;
            Vector3 extents = bounds.extents;
            for (int i = 0; i < 8; i++)
            {
                Vector3 local = new Vector3(
                    center.x + ((i & 1) != 0 ? extents.x : -extents.x),
                    center.y + ((i & 2) != 0 ? extents.y : -extents.y),
                    center.z + ((i & 4) != 0 ? extents.z : -extents.z));
                float z = localMatrix.MultiplyPoint3x4(local).z;
                if (!IsFinite(z))
                {
                    return false;
                }

                if (z < minZ) minZ = z;
                if (z > maxZ) maxZ = z;
            }

            return maxZ >= minZ;
        }

        private static bool ShouldSkipAnchorNode(PawnRenderNode node)
        {
            if (node == null)
            {
                return true;
            }

            return node is AsfrRenderNode_Pedestal
                || node is AsfrRenderNode_GlassesGlint
                || node is AsfrRenderNode_Body
                || node is AsfrRenderNode_Head
                || node is AsfrRenderNode_Beard
                || node is AsfrRenderNode_Hair
                || node is AsfrRenderNode_AnimalPart;
        }

        internal static AsfrNodeAnchorRole ClassifyAnchorRole(
            PawnRenderNode node,
            Texture mainTex,
            bool isAnimal)
        {
            if (node == null)
            {
                return AsfrNodeAnchorRole.None;
            }

            if (isAnimal)
            {
                return node is PawnRenderNode_AnimalPart
                    ? AsfrNodeAnchorRole.AnimalBody
                    : AsfrNodeAnchorRole.None;
            }

            AsfrReliefNodeKind kind = AsfrHumanReliefPipeline.ClassifyHumanAnatomyNode(node, mainTex);
            switch (kind)
            {
                case AsfrReliefNodeKind.Body:
                    return AsfrNodeAnchorRole.Body;
                case AsfrReliefNodeKind.Head:
                    return AsfrNodeAnchorRole.Head;
                case AsfrReliefNodeKind.Hair:
                case AsfrReliefNodeKind.Attachment:
                case AsfrReliefNodeKind.FacialDetail:
                    return AsfrNodeAnchorRole.AttachmentOrHair;
                default:
                    return AsfrNodeAnchorRole.None;
            }
        }

        private static int ComputeConfigHash(AsfrVisualV3Config c)
        {
            unchecked
            {
                int h = (int)c.Mode;
                h = (h * 397) ^ Mathf.RoundToInt(c.BandWidth * 1000f);
                h = (h * 397) ^ Mathf.RoundToInt(c.CellSize * 1000f);
                h = (h * 397) ^ Mathf.RoundToInt(c.LeadChance * 1000f);
                h = (h * 397) ^ Mathf.RoundToInt(c.LeadReach * 1000f);
                h = (h * 397) ^ Mathf.RoundToInt(c.IslandChance * 1000f);
                h = (h * 397) ^ Mathf.RoundToInt(c.IslandLag * 1000f);
                h = (h * 397) ^ c.AlphaMinInclusive8;
                return h;
            }
        }

        private static bool IsFinite(float v)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v);
        }
    }
}
