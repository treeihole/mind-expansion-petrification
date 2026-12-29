using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    public struct AsfrPlanDCacheStats
    {
        public int PawnSimEntries;
        public int MeshEntries;
        public int NodeMaskEntries;
        /// <summary>
        /// Total managed bytes estimated for SimCache (FirstStep + SimMeta + cached NodeFineMasks).
        /// </summary>
        public long EstimatedSimBytes;
        /// <summary>Exact byte size of ushort[] FirstStep buffers across SimCache.</summary>
        public long EstimatedSimFirstStepBytes;
        /// <summary>Estimated bytes of StepTimes, Steps metadata structs, Components, and entry overhead.</summary>
        public long EstimatedSimMetaBytes;
        /// <summary>Exact byte size of cached compact ulong[] per-node fine visibility bitsets + headers.</summary>
        public long EstimatedNodeMaskBytes;
        /// <summary>Estimated native/managed vertex+normal+uv+triangle bytes across MeshCache (excludes driver overhead).</summary>
        public long EstimatedMeshBytes;

        public int ColdSimCount;
        public int WarmSimHits;
        public int MeshBuildCount;
        public int MeshCacheHits;
        public int NodeMaskBuildCount;
        public int NodeMaskCacheHits;
        public int FastEmptySkips;
        public int FastFullSkips;
        public int BedHiddenBodyReconstructions;

        /// <summary>Count of empty-alpha nodes cleanly skipped (distinct from explicit fallback and pending async sim).</summary>
        public int EmptyNodeSkips;
        /// <summary>Count of explicit fallback draws (unreadable texture, invalid UV, or non-rectangular mesh).</summary>
        public int ExplicitFallbackCount;
        /// <summary>Count of pawn draw passes that passed base requests through while background Plan D sim was computing.</summary>
        public int PendingSimDraws;

        public int PendingQueueDepth;
        public int ActiveWorkerCount;
        public int InFlightSimCount;
        public int DedupSkipCount;
        public int StaleDiscardedCount;
        public int WorkerExceptionCount;

        public double LastColdSimMs;
        public double LastColdCatchUpMs;
        public double MaxColdCatchUpMs;
        public double TotalColdCatchUpMs;
    }

    public struct AsfrPlanDPawnDebugSnapshot
    {
        public bool Valid;
        public bool IsPending;
        public int PawnId;
        public int Seed;
        public int FacingInt;
        public int ActiveStep;
        public int TotalSteps;
        public int Ss;
        public int Sw;
        public int Sh;
        public int SpanPx;
        public float Progress01;
        public float AnchorMinZ;
        public float AnchorMaxZ;
        public bool UsedHiddenBedBody;
        public int ComponentCount;
        public int ExtraOriginCount;
        public double LastGenMs;
        public double PendingWaitMs;
        public double LastCatchUpMs;
    }

    [HarmonyPatch(typeof(Game), nameof(Game.LoadGame))]
    internal static class Patch_AsfrPlanDClearOnLoadGame
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            AsfrPlanDUnity.ClearCaches();
        }
    }

    [HarmonyPatch(typeof(Game), nameof(Game.InitNewGame))]
    internal static class Patch_AsfrPlanDClearOnInitNewGame
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            AsfrPlanDUnity.ClearCaches();
        }
    }

    [HarmonyPatch]
    internal static class Patch_AsfrPlanDClearOnGoToMainMenu
    {
        private static System.Reflection.MethodBase cachedTarget;

        private static bool Prepare()
        {
            cachedTarget = AccessTools.GetDeclaredMethods(typeof(GenScene))
                .Find(m => m.Name == nameof(GenScene.GoToMainMenu));
            return cachedTarget != null;
        }

        private static System.Reflection.MethodBase TargetMethod() => cachedTarget;

        [HarmonyPrefix]
        private static void Prefix()
        {
            AsfrPlanDUnity.ClearCaches();
        }
    }

    /// <summary>
    /// Unity/RimWorld 1.6 runtime bridge for P1-R1 lossless Plan D-R2 continuous erosion.
    ///
    /// - Sole production erosion path for in-progress solidification (0 < P < 1, recovery,
    ///   temporary grenade stiffness). Never uses 2x downsampling, median compression, or
    ///   silent fallback to R2 blocks.
    /// - Builds one unified pawn-local composite silhouette across Body + Head + Hair + Beard
    ///   + HAR Ears/Tails (excluding apparel/hats), and reconstructs the hidden standing Body
    ///   when a humanlike pawn lies in bed under blankets so Standing <-> Bed <-> Bed Cold-Load
    ///   <-> Out-of-Bed keep the exact same anchor and D-R2 crystal history with zero jump.
    /// - P1-R1 performance architecture (100% lossless, bit-exact with P1):
    ///   1. Pure-C# AsfrPlanDCore.Simulate runs off the Unity main thread on a bounded worker
    ///      queue (immutable byte[] masks only, zero Unity APIs, deduplicated in-flight keys,
    ///      monotonic epoch guard on ClearCaches / LoadGame / InitNewGame / GoToMainMenu).
    ///   2. Compact bit-packed per-node fine visibility masks (NodeFineMask) are cached once per
    ///      (PawnSimEntry, node) with precomputed MinStep/MaxStep for O(1) Empty/Full short-circuits,
    ///      and frontier nodes build merged rectangles via zero-GC two-pointer BuildLosslessMergedRectsFromBits.
    /// </summary>
    public static class AsfrPlanDUnity
    {
        public const int MaxPawnSimEntries = 128;
        public const int MaxPlanDMeshEntries = 1024;
        private const int MaxBaseCanvasDim = 256;

        private struct PreparedNode
        {
            internal int OriginalIndex; // -1 for virtual hidden bed body
            internal bool IsVirtualHidden;
            internal bool IsPrimary;
            internal bool ValidForPlanD;
            internal bool IsConfirmedEmpty;
            internal PawnGraphicDrawRequest Request;
            internal AsfrReliefNodeKind HumanKind;
            internal Matrix4x4 LocalMatrix;
            internal Matrix4x4 InvLocalMatrix;
            internal AsfrMeshUvLayout Layout;
            internal AsfrAtlasWindow Window;
            internal AsfrAlphaBoundsResult AlphaBounds;
            internal AsfrVisualV3Pipeline.TextureAlphaEntry AlphaEntry;
            internal float VisLocalMinX;
            internal float VisLocalMaxX;
            internal float VisLocalMinZ;
            internal float VisLocalMaxZ;
            internal int NodeHash;
        }

        private struct PawnSimKey : IEquatable<PawnSimKey>
        {
            internal readonly int PawnSeed;
            internal readonly int FacingInt;
            internal readonly bool IsAnimal;
            internal readonly int CanvasW;
            internal readonly int CanvasH;
            internal readonly int VisMinBottomUp;
            internal readonly int AnchorSpanPx;
            internal readonly int Ss;
            internal readonly int LayoutSigHash;

            internal PawnSimKey(
                int pawnSeed,
                int facingInt,
                bool isAnimal,
                int canvasW,
                int canvasH,
                int visMinBottomUp,
                int anchorSpanPx,
                int ss,
                int layoutSigHash)
            {
                PawnSeed = pawnSeed;
                FacingInt = facingInt;
                IsAnimal = isAnimal;
                CanvasW = canvasW;
                CanvasH = canvasH;
                VisMinBottomUp = visMinBottomUp;
                AnchorSpanPx = anchorSpanPx;
                Ss = ss;
                LayoutSigHash = layoutSigHash;
            }

            public bool Equals(PawnSimKey other)
            {
                return PawnSeed == other.PawnSeed
                    && FacingInt == other.FacingInt
                    && IsAnimal == other.IsAnimal
                    && CanvasW == other.CanvasW
                    && CanvasH == other.CanvasH
                    && VisMinBottomUp == other.VisMinBottomUp
                    && AnchorSpanPx == other.AnchorSpanPx
                    && Ss == other.Ss
                    && LayoutSigHash == other.LayoutSigHash;
            }

            public override bool Equals(object obj) => obj is PawnSimKey o && Equals(o);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = PawnSeed;
                    h = (h * 397) ^ FacingInt;
                    h = (h * 397) ^ (IsAnimal ? 1 : 0);
                    h = (h * 397) ^ CanvasW;
                    h = (h * 397) ^ CanvasH;
                    h = (h * 397) ^ VisMinBottomUp;
                    h = (h * 397) ^ AnchorSpanPx;
                    h = (h * 397) ^ Ss;
                    h = (h * 397) ^ LayoutSigHash;
                    return h;
                }
            }
        }

        private struct NodeMaskKey : IEquatable<NodeMaskKey>
        {
            internal readonly int MeshInstanceId;
            internal readonly int TexInstanceId;
            internal readonly int NodeHash;
            internal readonly byte AlphaMin8;

            internal NodeMaskKey(int meshId, int texId, int nodeHash, byte alphaMin8)
            {
                MeshInstanceId = meshId;
                TexInstanceId = texId;
                NodeHash = nodeHash;
                AlphaMin8 = alphaMin8;
            }

            public bool Equals(NodeMaskKey other)
            {
                return MeshInstanceId == other.MeshInstanceId
                    && TexInstanceId == other.TexInstanceId
                    && NodeHash == other.NodeHash
                    && AlphaMin8 == other.AlphaMin8;
            }

            public override bool Equals(object obj) => obj is NodeMaskKey o && Equals(o);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = MeshInstanceId;
                    h = (h * 397) ^ TexInstanceId;
                    h = (h * 397) ^ NodeHash;
                    h = (h * 397) ^ AlphaMin8;
                    return h;
                }
            }
        }

        private sealed class NodeFineMask
        {
            internal int Fx0;
            internal int Fy0;
            internal int Fx1;
            internal int Fy1;
            internal ulong[] Bits;
            internal ushort MinStep;
            internal ushort MaxStep;
            internal int EligCells;
            internal bool HasUnreachableCells;
            internal long EstimatedBytes;
        }

        private sealed class PawnSimEntry
        {
            internal int CacheId;
            internal AsfrPlanDResult Sim;
            internal float CanvasMinX;
            internal float CanvasMaxZ;
            internal float PxPerUnit;
            internal long FirstStepBytes;
            internal long MetaBytes;
            internal long NodeMaskBytes;
            internal double CatchUpMs;
            internal Dictionary<NodeMaskKey, NodeFineMask> NodeMasks;
        }

        private sealed class SimJobPayload
        {
            internal int ExpectedEpoch;
            internal byte[] SrcEligible;
            internal byte[] SrcPrimary;
            internal int CanvasW;
            internal int CanvasH;
            internal int VisMinBottomUp;
            internal int AnchorSpanPx;
            internal int Ss;
            internal float CanvasMinX;
            internal float CanvasMaxZ;
            internal float PxPerUnit;
            internal int PawnSeed;
        }

        private struct NodeMeshKey : IEquatable<NodeMeshKey>
        {
            internal readonly int SimCacheId;
            internal readonly int MeshInstanceId;
            internal readonly int TexInstanceId;
            internal readonly int NodeHash;
            internal readonly int ActiveStep;

            internal NodeMeshKey(int simCacheId, int meshId, int texId, int nodeHash, int activeStep)
            {
                SimCacheId = simCacheId;
                MeshInstanceId = meshId;
                TexInstanceId = texId;
                NodeHash = nodeHash;
                ActiveStep = activeStep;
            }

            public bool Equals(NodeMeshKey other)
            {
                return SimCacheId == other.SimCacheId
                    && MeshInstanceId == other.MeshInstanceId
                    && TexInstanceId == other.TexInstanceId
                    && NodeHash == other.NodeHash
                    && ActiveStep == other.ActiveStep;
            }

            public override bool Equals(object obj) => obj is NodeMeshKey o && Equals(o);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = SimCacheId;
                    h = (h * 397) ^ MeshInstanceId;
                    h = (h * 397) ^ TexInstanceId;
                    h = (h * 397) ^ NodeHash;
                    h = (h * 397) ^ ActiveStep;
                    return h;
                }
            }
        }

        private struct CachedNodeMesh
        {
            internal AsfrNodeCoverageState State;
            internal Mesh Mesh;
            internal int EstimatedBytes;
        }

        private static readonly object Gate = new object();
        private static int nextSimCacheId = 1;
        private static int cacheEpoch = 1;

        private static readonly int WorkerConcurrency = Math.Min(4, Math.Max(2, Environment.ProcessorCount / 2));

        private static readonly AsfrPlanDWorkerQueue<PawnSimKey, SimJobPayload, AsfrPlanDResult> SimWorkerQueue =
            new AsfrPlanDWorkerQueue<PawnSimKey, SimJobPayload, AsfrPlanDResult>(
                WorkerConcurrency,
                ExecuteSimJobOffThread,
                PublishCompletedSim);

        private static readonly Dictionary<PawnSimKey, PawnSimEntry> SimCache =
            new Dictionary<PawnSimKey, PawnSimEntry>(64);
        private static readonly LinkedList<PawnSimKey> SimLru = new LinkedList<PawnSimKey>();
        private static readonly Dictionary<PawnSimKey, LinkedListNode<PawnSimKey>> SimLruNodes =
            new Dictionary<PawnSimKey, LinkedListNode<PawnSimKey>>(64);

        private static readonly Dictionary<NodeMeshKey, CachedNodeMesh> MeshCache =
            new Dictionary<NodeMeshKey, CachedNodeMesh>(256);
        private static readonly LinkedList<NodeMeshKey> MeshLru = new LinkedList<NodeMeshKey>();
        private static readonly Dictionary<NodeMeshKey, LinkedListNode<NodeMeshKey>> MeshLruNodes =
            new Dictionary<NodeMeshKey, LinkedListNode<NodeMeshKey>>(256);

        private static readonly Dictionary<int, AsfrPlanDPawnDebugSnapshot> LastSnapshots =
            new Dictionary<int, AsfrPlanDPawnDebugSnapshot>(32);

        private static int coldSimCount;
        private static int warmSimHits;
        private static int meshBuildCount;
        private static int meshCacheHits;
        private static int nodeMaskBuildCount;
        private static int nodeMaskCacheHits;
        private static int fastEmptySkips;
        private static int fastFullSkips;
        private static int bedHiddenBodyReconstructions;
        private static int emptyNodeSkips;
        private static int explicitFallbackCount;
        private static int pendingSimDraws;
        private static double lastColdSimMs;
        private static double lastColdCatchUpMs;
        private static double maxColdCatchUpMs;
        private static double totalColdCatchUpMs;

        // Reusable main-thread-only scratch buffers (NEVER touched by worker threads!)
        private static readonly List<PreparedNode> ScratchNodes = new List<PreparedNode>(24);
        private static readonly List<AsfrNodeBoundsSample> ScratchAnchorSamples = new List<AsfrNodeBoundsSample>(16);
        private static readonly List<AsfrFineRect> ScratchRects = new List<AsfrFineRect>(256);
        private static readonly AsfrPlanDCore.RectMergeScratch ScratchRectMerge = new AsfrPlanDCore.RectMergeScratch();

        public static void ClearCaches()
        {
            SimWorkerQueue.ClearAndAdvanceEpoch();
            lock (Gate)
            {
                cacheEpoch++;
                if (UnityData.IsInMainThread)
                {
                    foreach (KeyValuePair<NodeMeshKey, CachedNodeMesh> kv in MeshCache)
                    {
                        if (kv.Value.Mesh != null)
                        {
                            UnityEngine.Object.Destroy(kv.Value.Mesh);
                        }
                    }
                }

                SimCache.Clear();
                SimLru.Clear();
                SimLruNodes.Clear();
                MeshCache.Clear();
                MeshLru.Clear();
                MeshLruNodes.Clear();
                LastSnapshots.Clear();
            }
        }

        public static void ResetTelemetryCounters()
        {
            SimWorkerQueue.ResetCounters();
            lock (Gate)
            {
                coldSimCount = 0;
                warmSimHits = 0;
                meshBuildCount = 0;
                meshCacheHits = 0;
                nodeMaskBuildCount = 0;
                nodeMaskCacheHits = 0;
                fastEmptySkips = 0;
                fastFullSkips = 0;
                bedHiddenBodyReconstructions = 0;
                emptyNodeSkips = 0;
                explicitFallbackCount = 0;
                pendingSimDraws = 0;
                lastColdSimMs = 0.0;
                lastColdCatchUpMs = 0.0;
                maxColdCatchUpMs = 0.0;
                totalColdCatchUpMs = 0.0;
            }
        }

        public static AsfrPlanDCacheStats GetCacheStats()
        {
            int qDepth, actWorkers, inFlight, enq, dedup, comp, stale, wExc;
            SimWorkerQueue.GetMetrics(out qDepth, out actWorkers, out inFlight, out enq, out dedup, out comp, out stale, out wExc);

            lock (Gate)
            {
                long firstStepBytes = 0;
                long metaBytes = 0;
                long nodeMaskBytes = 0;
                int nodeMaskCount = 0;
                foreach (KeyValuePair<PawnSimKey, PawnSimEntry> kv in SimCache)
                {
                    PawnSimEntry e = kv.Value;
                    firstStepBytes += e.FirstStepBytes;
                    metaBytes += e.MetaBytes;
                    nodeMaskBytes += e.NodeMaskBytes;
                    if (e.NodeMasks != null) nodeMaskCount += e.NodeMasks.Count;
                }

                long meshBytes = 0;
                foreach (KeyValuePair<NodeMeshKey, CachedNodeMesh> kv in MeshCache)
                {
                    meshBytes += kv.Value.EstimatedBytes;
                }

                return new AsfrPlanDCacheStats
                {
                    PawnSimEntries = SimCache.Count,
                    MeshEntries = MeshCache.Count,
                    NodeMaskEntries = nodeMaskCount,
                    EstimatedSimBytes = firstStepBytes + metaBytes + nodeMaskBytes,
                    EstimatedSimFirstStepBytes = firstStepBytes,
                    EstimatedSimMetaBytes = metaBytes,
                    EstimatedNodeMaskBytes = nodeMaskBytes,
                    EstimatedMeshBytes = meshBytes,
                    ColdSimCount = coldSimCount,
                    WarmSimHits = warmSimHits,
                    MeshBuildCount = meshBuildCount,
                    MeshCacheHits = meshCacheHits,
                    NodeMaskBuildCount = nodeMaskBuildCount,
                    NodeMaskCacheHits = nodeMaskCacheHits,
                    FastEmptySkips = fastEmptySkips,
                    FastFullSkips = fastFullSkips,
                    BedHiddenBodyReconstructions = bedHiddenBodyReconstructions,
                    EmptyNodeSkips = emptyNodeSkips,
                    ExplicitFallbackCount = explicitFallbackCount,
                    PendingSimDraws = pendingSimDraws,
                    PendingQueueDepth = qDepth,
                    ActiveWorkerCount = actWorkers,
                    InFlightSimCount = inFlight,
                    DedupSkipCount = dedup,
                    StaleDiscardedCount = stale,
                    WorkerExceptionCount = wExc,
                    LastColdSimMs = lastColdSimMs,
                    LastColdCatchUpMs = lastColdCatchUpMs,
                    MaxColdCatchUpMs = maxColdCatchUpMs,
                    TotalColdCatchUpMs = totalColdCatchUpMs
                };
            }
        }

        public static bool TryGetLastPawnSnapshot(int pawnThingId, out AsfrPlanDPawnDebugSnapshot snap)
        {
            lock (Gate)
            {
                return LastSnapshots.TryGetValue(pawnThingId, out snap);
            }
        }

        /// <summary>
        /// Pure-C# worker entry point. Never touches any Unity / RimWorld object or main-thread scratch.
        /// </summary>
        private static AsfrPlanDResult ExecuteSimJobOffThread(SimJobPayload job)
        {
            AsfrPlanDParams simParams = AsfrPlanDParams.DefaultProduction(job.PawnSeed);
            simParams.OverrideSs = job.Ss;
            simParams.OmitStepVerts = true;
            return AsfrPlanDCore.Simulate(
                job.SrcEligible,
                job.SrcPrimary,
                job.CanvasW,
                job.CanvasH,
                job.VisMinBottomUp,
                job.AnchorSpanPx,
                simParams);
        }

        private static void PublishCompletedSim(PawnSimKey key, SimJobPayload job, AsfrPlanDResult sim, double catchUpMs)
        {
            if (sim == null) return;

            long firstStepBytes = sim.FirstStep != null ? (long)sim.FirstStep.Length * 2L : 0L;
            long stepTimesBytes = sim.StepTimes != null ? (long)sim.StepTimes.Length * 4L : 0L;
            // AsfrPlanDStep struct ~112B (VertsSrc omitted in runtime); ComponentInfo ~96B + object/dict headers
            long stepsMetaBytes = sim.Steps != null ? (long)sim.Steps.Length * 112L : 0L;
            long compsMetaBytes = sim.Components != null ? (long)sim.Components.Length * 96L : 0L;
            long metaBytes = stepTimesBytes + stepsMetaBytes + compsMetaBytes + 512L;

            lock (Gate)
            {
                if (job.ExpectedEpoch != cacheEpoch)
                {
                    return;
                }

                PawnSimEntry race;
                if (SimCache.TryGetValue(key, out race))
                {
                    TouchSimLruLocked(key);
                    return;
                }

                while (SimCache.Count >= MaxPawnSimEntries && SimLru.Last != null)
                {
                    PawnSimKey evictKey = SimLru.Last.Value;
                    SimLru.RemoveLast();
                    SimLruNodes.Remove(evictKey);
                    SimCache.Remove(evictKey);
                }

                PawnSimEntry created = new PawnSimEntry
                {
                    CacheId = nextSimCacheId++,
                    Sim = sim,
                    CanvasMinX = job.CanvasMinX,
                    CanvasMaxZ = job.CanvasMaxZ,
                    PxPerUnit = job.PxPerUnit,
                    FirstStepBytes = firstStepBytes,
                    MetaBytes = metaBytes,
                    NodeMaskBytes = 0L,
                    CatchUpMs = catchUpMs,
                    NodeMasks = new Dictionary<NodeMaskKey, NodeFineMask>(8)
                };

                SimCache[key] = created;
                LinkedListNode<PawnSimKey> node = SimLru.AddFirst(key);
                SimLruNodes[key] = node;
                coldSimCount++;
                lastColdSimMs = sim.GenMs;
                lastColdCatchUpMs = catchUpMs;
                if (catchUpMs > maxColdCatchUpMs) maxColdCatchUpMs = catchUpMs;
                totalColdCatchUpMs += catchUpMs;
            }
        }

        /// <summary>
        /// Main P1-R1 entry point called from Patch_AsfrProgressOverlay.Prefix.
        /// Populates `workingRequests` cleanly using lossless D-R2 fine-grid merged meshes
        /// and returns true when handled. Returns false ONLY if no valid primary subject exists
        /// or off-main-thread / invalid root matrix.
        /// </summary>
        internal static bool TryBuildPlanDOverlayRequests(
            PawnRenderTree tree,
            PawnDrawParms parms,
            List<PawnGraphicDrawRequest> original,
            Matrix4x4 invRoot,
            bool isAnimal,
            float progress01,
            string materialDefName,
            byte alphaMin8,
            float legacyBodyBottomTrim,
            float legacyHeadTopTrim,
            List<PawnGraphicDrawRequest> workingRequests)
        {
            if (original == null || original.Count == 0 || parms.pawn == null || !UnityData.IsInMainThread)
            {
                return false;
            }

            ScratchNodes.Clear();
            ScratchAnchorSamples.Clear();

            bool hasBody = false;
            bool hasHead = false;
            Matrix4x4 headLocalMatrix = Matrix4x4.identity;

            // 1. Collect all eligible draw requests (hats/apparel excluded via ClassifyHumanAnatomyNode)
            for (int i = 0; i < original.Count; i++)
            {
                PawnGraphicDrawRequest req = original[i];
                if (req.material == null || req.mesh == null || ShouldSkipNode(req.node))
                {
                    continue;
                }

                AsfrReliefNodeKind humanKind = AsfrReliefNodeKind.None;
                if (!isAnimal)
                {
                    humanKind = AsfrHumanReliefPipeline.ClassifyHumanAnatomyNode(req.node, req.material.mainTexture);
                    if (humanKind == AsfrReliefNodeKind.None)
                    {
                        continue;
                    }
                }

                if (!AsfrUnityCompat.IsValidTrs(req.preDrawnComputedMatrix))
                {
                    continue;
                }

                Matrix4x4 localMatrix = invRoot * req.preDrawnComputedMatrix;
                AsfrNodeAnchorRole role = AsfrVisualV3Pipeline.ClassifyAnchorRole(req.node, req.material.mainTexture, isAnimal);
                bool isPrimary = isAnimal
                    ? (role == AsfrNodeAnchorRole.AnimalBody)
                    : (role == AsfrNodeAnchorRole.Body || role == AsfrNodeAnchorRole.Head);

                if (role == AsfrNodeAnchorRole.Body) hasBody = true;
                if (role == AsfrNodeAnchorRole.Head)
                {
                    hasHead = true;
                    headLocalMatrix = localMatrix;
                }

                PreparedNode pn = PrepareNode(i, false, isPrimary, role, req, humanKind, localMatrix, alphaMin8);
                ScratchNodes.Add(pn);
                if (isPrimary)
                {
                    AddAnchorSample(pn, role);
                }
            }

            // 2. Bed / Under-Blankets Hidden-Body Reconstruction:
            bool usedHiddenBedBody = false;
            if (!isAnimal && !hasBody && hasHead)
            {
                PreparedNode virtualBody;
                if (TryBuildVirtualHiddenBedBody(tree, parms, headLocalMatrix, alphaMin8, out virtualBody))
                {
                    ScratchNodes.Add(virtualBody);
                    AddAnchorSample(virtualBody, AsfrNodeAnchorRole.Body);
                    usedHiddenBedBody = true;
                    bedHiddenBodyReconstructions++;
                }
            }

            AsfrPawnAnchor anchor = AsfrVisualV3Math.ResolvePawnAnchor(
                ScratchAnchorSamples,
                isAnimal,
                legacyBodyBottomTrim,
                legacyHeadTopTrim);

            if (!anchor.Valid)
            {
                return false;
            }

            // Fast endpoints: P <= 0 leaves original untouched
            if (progress01 <= 0f)
            {
                workingRequests.Clear();
                workingRequests.AddRange(original);
                return true;
            }

            // 3. Determine unified pawn-local composite bounds & primary pixel scale
            float unionMinX = float.MaxValue, unionMaxX = float.MinValue;
            float unionMinZ = float.MaxValue, unionMaxZ = float.MinValue;
            float primaryPxPerUnit = 0f;
            float anyPxPerUnit = 0f;
            int validPlanDCount = 0;

            for (int i = 0; i < ScratchNodes.Count; i++)
            {
                PreparedNode pn = ScratchNodes[i];
                if (!pn.ValidForPlanD) continue;
                validPlanDCount++;
                if (pn.VisLocalMinX < unionMinX) unionMinX = pn.VisLocalMinX;
                if (pn.VisLocalMaxX > unionMaxX) unionMaxX = pn.VisLocalMaxX;
                if (pn.VisLocalMinZ < unionMinZ) unionMinZ = pn.VisLocalMinZ;
                if (pn.VisLocalMaxZ > unionMaxZ) unionMaxZ = pn.VisLocalMaxZ;

                float meshSpanZ = Math.Max(0.01f, (pn.Layout.MeshMaxZ - pn.Layout.MeshMinZ) * Math.Max(0.05f, Math.Abs(pn.LocalMatrix.m22)));
                float texWinH = Math.Max(1f, (pn.Window.VMax - pn.Window.VMin) * pn.AlphaEntry.Height);
                float ppu = texWinH / meshSpanZ;
                if (ppu > anyPxPerUnit) anyPxPerUnit = ppu;
                if (pn.IsPrimary && ppu > primaryPxPerUnit) primaryPxPerUnit = ppu;
            }

            if (validPlanDCount == 0 || unionMaxX <= unionMinX + 0.0001f || unionMaxZ <= unionMinZ + 0.0001f)
            {
                explicitFallbackCount++;
                return false;
            }

            float pxPerUnit = primaryPxPerUnit > 1f ? primaryPxPerUnit : Math.Max(16f, anyPxPerUnit);
            float padWorld = 1f / pxPerUnit;
            float cMinX = unionMinX - padWorld;
            float cMaxX = unionMaxX + padWorld;
            float cMinZ = Math.Min(unionMinZ, anchor.MinZ) - padWorld;
            float cMaxZ = Math.Max(unionMaxZ, anchor.MaxZ) + padWorld;

            float spanW = cMaxX - cMinX;
            float spanH = cMaxZ - cMinZ;
            int rawW = Math.Max(8, Mathf.CeilToInt(spanW * pxPerUnit));
            int rawH = Math.Max(8, Mathf.CeilToInt(spanH * pxPerUnit));
            if (rawW > MaxBaseCanvasDim || rawH > MaxBaseCanvasDim)
            {
                float shrink = MaxBaseCanvasDim / (float)Math.Max(rawW, rawH);
                pxPerUnit *= shrink;
                rawW = Math.Max(8, Mathf.CeilToInt(spanW * pxPerUnit));
                rawH = Math.Max(8, Mathf.CeilToInt(spanH * pxPerUnit));
            }

            float canvasWorldW = rawW / pxPerUnit;
            float canvasWorldH = rawH / pxPerUnit;
            float canvasMinX = 0.5f * (cMinX + cMaxX) - 0.5f * canvasWorldW;
            float canvasMinZ = 0.5f * (cMinZ + cMaxZ) - 0.5f * canvasWorldH;
            float canvasMaxZ = canvasMinZ + canvasWorldH;

            int anchorSpanPx = Mathf.Clamp(Mathf.RoundToInt(anchor.Span * pxPerUnit), 8, rawH);
            int visMinBottomUp = Mathf.Clamp(Mathf.RoundToInt((anchor.MinZ - canvasMinZ) * pxPerUnit), 0, rawH - 1);
            int ss = AsfrPlanDCore.ChooseSupersample(anchorSpanPx);

            int layoutSigHash = 17;
            for (int i = 0; i < ScratchNodes.Count; i++)
            {
                PreparedNode pn = ScratchNodes[i];
                if (!pn.ValidForPlanD) continue;
                int nh = ComputeRelativeNodeHash(pn, anchor.CenterX, anchor.MinZ);
                pn.NodeHash = nh;
                ScratchNodes[i] = pn;
                unchecked { layoutSigHash = (layoutSigHash * 397) ^ nh; }
            }

            int pawnSeed = AsfrVisualV3Math.ComputeStablePawnSeed(
                parms.pawn.thingIDNumber,
                parms.pawn.def != null ? parms.pawn.def.defName : null);

            PawnSimKey simKey = new PawnSimKey(
                pawnSeed,
                parms.facing.AsInt,
                isAnimal,
                rawW,
                rawH,
                visMinBottomUp,
                anchorSpanPx,
                ss,
                layoutSigHash);

            bool isPending;
            double pendingWaitMs;
            PawnSimEntry simEntry = TryGetOrEnqueuePawnSim(
                simKey, rawW, rawH, visMinBottomUp, anchorSpanPx, ss,
                canvasMinX, canvasMaxZ, pxPerUnit, alphaMin8,
                out isPending, out pendingWaitMs);

            if (simEntry == null || simEntry.Sim == null)
            {
                if (isPending)
                {
                    // Pass base pawn draw requests through cleanly while off-thread lossless Plan D computes.
                    // Never skip drawing the pawn, never flash white, never silently fall back to R2 blocks!
                    workingRequests.Clear();
                    workingRequests.AddRange(original);
                    lock (Gate)
                    {
                        pendingSimDraws++;
                        LastSnapshots[parms.pawn.thingIDNumber] = new AsfrPlanDPawnDebugSnapshot
                        {
                            Valid = false,
                            IsPending = true,
                            PawnId = parms.pawn.thingIDNumber,
                            Seed = pawnSeed,
                            FacingInt = parms.facing.AsInt,
                            ActiveStep = 0,
                            TotalSteps = 0,
                            Ss = ss,
                            Sw = rawW * ss,
                            Sh = rawH * ss,
                            SpanPx = anchorSpanPx,
                            Progress01 = progress01,
                            AnchorMinZ = anchor.MinZ,
                            AnchorMaxZ = anchor.MaxZ,
                            UsedHiddenBedBody = usedHiddenBedBody,
                            PendingWaitMs = pendingWaitMs
                        };
                    }

                    return true;
                }

                explicitFallbackCount++;
                return false;
            }

            AsfrPlanDResult sim = simEntry.Sim;
            int activeStep = AsfrPlanDCore.ProgressToStep(sim.StepTimes, progress01);

            lock (Gate)
            {
                LastSnapshots[parms.pawn.thingIDNumber] = new AsfrPlanDPawnDebugSnapshot
                {
                    Valid = true,
                    IsPending = false,
                    PawnId = parms.pawn.thingIDNumber,
                    Seed = pawnSeed,
                    FacingInt = parms.facing.AsInt,
                    ActiveStep = activeStep,
                    TotalSteps = sim.Steps.Length,
                    Ss = sim.Ss,
                    Sw = sim.Sw,
                    Sh = sim.Sh,
                    SpanPx = sim.SpanPx,
                    Progress01 = progress01,
                    AnchorMinZ = anchor.MinZ,
                    AnchorMaxZ = anchor.MaxZ,
                    UsedHiddenBedBody = usedHiddenBedBody,
                    ComponentCount = sim.Components.Length,
                    ExtraOriginCount = sim.ExtraOriginCount,
                    LastGenMs = sim.GenMs,
                    PendingWaitMs = 0.0,
                    LastCatchUpMs = simEntry.CatchUpMs
                };
            }

            // 4. Emit overlay requests for each visible original node
            workingRequests.Clear();
            int nextPrepared = 0;
            float boundaryLocalZ = anchor.MinZ + progress01 * anchor.Span;

            for (int origIdx = 0; origIdx < original.Count; origIdx++)
            {
                PawnGraphicDrawRequest req = original[origIdx];

                int matchIdx = -1;
                while (nextPrepared < ScratchNodes.Count && !ScratchNodes[nextPrepared].IsVirtualHidden && ScratchNodes[nextPrepared].OriginalIndex < origIdx)
                {
                    nextPrepared++;
                }

                if (nextPrepared < ScratchNodes.Count && !ScratchNodes[nextPrepared].IsVirtualHidden && ScratchNodes[nextPrepared].OriginalIndex == origIdx)
                {
                    matchIdx = nextPrepared;
                    nextPrepared++;
                }

                if (matchIdx < 0)
                {
                    workingRequests.Add(req);
                    continue;
                }

                PreparedNode pn = ScratchNodes[matchIdx];
                Material overlayMaterial = !isAnimal && AsfrHumanReliefPipeline.UnifiedHumanReliefEnabled
                    ? AsfrRenderMaterialPipeline.BuildSculptedHumanMaterial(
                        req.material,
                        materialDefName,
                        pn.HumanKind,
                        AsfrHumanReliefPipeline.IsMeshFlippedX(req.mesh))
                    : AsfrRenderMaterialPipeline.BuildProgressOverlayMaterial(
                        req.material,
                        materialDefName,
                        isAnimal);
                if (overlayMaterial == null)
                {
                    workingRequests.Add(req);
                    continue;
                }

                bool fullCovered = false;
                Mesh overlayMesh = null;

                if (progress01 >= 1f)
                {
                    fullCovered = true;
                    overlayMesh = req.mesh;
                }
                else if (pn.ValidForPlanD)
                {
                    AsfrNodeCoverageState covState;
                    if (TryGetOrBuildLosslessNodeMesh(simEntry, pn, activeStep, alphaMin8, out covState, out overlayMesh))
                    {
                        if (covState == AsfrNodeCoverageState.Empty)
                        {
                            workingRequests.Add(req);
                            continue;
                        }

                        if (covState == AsfrNodeCoverageState.Full)
                        {
                            fullCovered = true;
                            overlayMesh = req.mesh;
                        }
                        else if (overlayMesh == null)
                        {
                            workingRequests.Add(req);
                            continue;
                        }
                    }
                    else
                    {
                        explicitFallbackCount++;
                        if (!TryResolveStraightCropFallback(req.mesh, pn.LocalMatrix, boundaryLocalZ, out fullCovered, out overlayMesh))
                        {
                            workingRequests.Add(req);
                            continue;
                        }
                    }
                }
                else
                {
                    if (pn.IsConfirmedEmpty)
                    {
                        emptyNodeSkips++;
                        workingRequests.Add(req);
                        continue;
                    }

                    explicitFallbackCount++;
                    if (!TryResolveStraightCropFallback(req.mesh, pn.LocalMatrix, boundaryLocalZ, out fullCovered, out overlayMesh))
                    {
                        workingRequests.Add(req);
                        continue;
                    }
                }

                if (fullCovered)
                {
                    PawnGraphicDrawRequest replaced = new PawnGraphicDrawRequest(req.node, overlayMesh, overlayMaterial);
                    replaced.preDrawnComputedMatrix = req.preDrawnComputedMatrix;
                    workingRequests.Add(replaced);
                }
                else
                {
                    workingRequests.Add(req);
                    PawnGraphicDrawRequest overlay = new PawnGraphicDrawRequest(req.node, overlayMesh, overlayMaterial);
                    Matrix4x4 lifted = req.preDrawnComputedMatrix;
                    lifted.m13 += 0.0008f;
                    overlay.preDrawnComputedMatrix = lifted;
                    workingRequests.Add(overlay);
                }
            }

            return true;
        }

        private static PreparedNode PrepareNode(
            int origIndex,
            bool isVirtualHidden,
            bool isPrimary,
            AsfrNodeAnchorRole role,
            PawnGraphicDrawRequest req,
            AsfrReliefNodeKind humanKind,
            Matrix4x4 localMatrix,
            byte alphaMin8)
        {
            PreparedNode pn = new PreparedNode
            {
                OriginalIndex = origIndex,
                IsVirtualHidden = isVirtualHidden,
                IsPrimary = isPrimary,
                ValidForPlanD = false,
                Request = req,
                HumanKind = humanKind,
                LocalMatrix = localMatrix,
                InvLocalMatrix = AsfrUnityCompat.IsValidTrs(localMatrix) ? localMatrix.inverse : Matrix4x4.identity
            };

            AsfrMeshUvLayout layout;
            AsfrAlphaBoundsResult alphaBounds;
            AsfrAlphaQueryStatus status = AsfrVisualV3Pipeline.QueryMeshAndAlphaBounds(
                req.mesh, req.material, alphaMin8, out layout, out alphaBounds);

            pn.Layout = layout;
            pn.AlphaBounds = alphaBounds;
            pn.IsConfirmedEmpty = status == AsfrAlphaQueryStatus.Empty;

            if (status != AsfrAlphaQueryStatus.Valid || !alphaBounds.Valid || !layout.Valid)
            {
                return pn;
            }

            Vector2 scale = req.material.mainTextureScale;
            Vector2 offset = req.material.mainTextureOffset;
            AsfrAtlasWindow window = AsfrVisualV3Math.ResolveAtlasWindow(
                layout.UAtMinX, layout.UAtMaxX, layout.VAtMinZ, layout.VAtMaxZ,
                new AsfrUvTransform { ScaleX = scale.x, ScaleY = scale.y, OffsetX = offset.x, OffsetY = offset.y });
            if (!window.Valid)
            {
                return pn;
            }

            AsfrVisualV3Pipeline.TextureAlphaEntry alphaEntry;
            if (AsfrVisualV3Pipeline.TryGetTextureAlphaEntry(req.material.mainTexture, out alphaEntry) != AsfrAlphaQueryStatus.Valid
                || alphaEntry == null || alphaEntry.Failed || alphaEntry.AlphaBottomUp == null)
            {
                return pn;
            }

            float spanX = layout.MeshMaxX - layout.MeshMinX;
            float spanZ = layout.MeshMaxZ - layout.MeshMinZ;
            float x0 = layout.MeshMinX + alphaBounds.LocalUMin * spanX;
            float x1 = layout.MeshMinX + alphaBounds.LocalUMax * spanX;
            float z0 = layout.MeshMinZ + alphaBounds.LocalVMin * spanZ;
            float z1 = layout.MeshMinZ + alphaBounds.LocalVMax * spanZ;
            float minX = float.MaxValue, maxX = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            for (int c = 0; c < 4; c++)
            {
                Vector3 lp = localMatrix.MultiplyPoint3x4(new Vector3((c & 1) == 0 ? x0 : x1, layout.MeshY, (c & 2) == 0 ? z0 : z1));
                if (float.IsNaN(lp.x) || float.IsInfinity(lp.x) || float.IsNaN(lp.z) || float.IsInfinity(lp.z)) return pn;
                if (lp.x < minX) minX = lp.x;
                if (lp.x > maxX) maxX = lp.x;
                if (lp.z < minZ) minZ = lp.z;
                if (lp.z > maxZ) maxZ = lp.z;
            }

            if (maxX <= minX || maxZ <= minZ) return pn;

            pn.Window = window;
            pn.AlphaEntry = alphaEntry;
            pn.VisLocalMinX = minX;
            pn.VisLocalMaxX = maxX;
            pn.VisLocalMinZ = minZ;
            pn.VisLocalMaxZ = maxZ;
            pn.ValidForPlanD = true;
            return pn;
        }

        private static void AddAnchorSample(in PreparedNode pn, AsfrNodeAnchorRole role)
        {
            float rawMinZ, rawMaxZ;
            if (!AsfrVisualV3Pipeline.TryGetBoundsLocalZRange(pn.Request.mesh, pn.LocalMatrix, out rawMinZ, out rawMaxZ))
            {
                return;
            }

            AsfrNodeBoundsSample s = new AsfrNodeBoundsSample
            {
                Role = role,
                HasVisibleAlpha = pn.ValidForPlanD,
                RawMinZ = rawMinZ,
                RawMaxZ = rawMaxZ,
                VisibleMinZ = pn.VisLocalMinZ,
                VisibleMaxZ = pn.VisLocalMaxZ,
                VisibleCenterX = 0.5f * (pn.VisLocalMinX + pn.VisLocalMaxX)
            };
            ScratchAnchorSamples.Add(s);
        }

        private static bool TryBuildVirtualHiddenBedBody(
            PawnRenderTree tree,
            PawnDrawParms parms,
            Matrix4x4 headLocalMatrix,
            byte alphaMin8,
            out PreparedNode virtualBody)
        {
            virtualBody = default;
            Pawn pawn = parms.pawn;
            if (pawn == null || pawn.Drawer == null || pawn.Drawer.renderer == null) return false;

            Material bodyMat = null;
            Mesh bodyMesh = null;

            if (tree != null && tree.rootNode != null)
            {
                PawnRenderNode bodyNode = FindBodyRenderNode(tree.rootNode);
                if (bodyNode != null)
                {
                    Graphic g = bodyNode.PrimaryGraphic;
                    if (g != null)
                    {
                        bodyMat = g.MatAt(parms.facing);
                    }

                    bodyMesh = bodyNode.GetMesh(parms);
                }
            }

            if (bodyMat == null)
            {
                Graphic bg = pawn.Drawer.renderer.BodyGraphic;
                if (bg != null) bodyMat = bg.MatAt(parms.facing);
            }

            if (bodyMesh == null)
            {
                GraphicMeshSet bodySet = HumanlikeMeshPoolUtility.GetHumanlikeBodySetForPawn(pawn);
                if (bodySet != null) bodyMesh = bodySet.MeshAt(parms.facing);
            }

            if (bodyMat == null || bodyMesh == null) return false;

            Vector3 headOffset = pawn.Drawer.renderer.BaseHeadOffsetAt(parms.facing);
            Vector3 headPos = headLocalMatrix.GetColumn(3);
            Vector3 bodyPos = new Vector3(headPos.x - headOffset.x, 0f, headPos.z - headOffset.z);
            Matrix4x4 bodyLocal = Matrix4x4.TRS(bodyPos, Quaternion.identity, Vector3.one);

            PawnGraphicDrawRequest dummyReq = new PawnGraphicDrawRequest(null, bodyMesh, bodyMat);
            PreparedNode pn = PrepareNode(-1, true, true, AsfrNodeAnchorRole.Body, dummyReq, AsfrReliefNodeKind.Body, bodyLocal, alphaMin8);
            if (!pn.ValidForPlanD) return false;

            virtualBody = pn;
            return true;
        }

        private static int ComputeRelativeNodeHash(in PreparedNode pn, float anchorCenterX, float anchorMinZ)
        {
            unchecked
            {
                int h = pn.Request.material.mainTexture.GetInstanceID();
                h = (h * 397) ^ Mathf.RoundToInt(pn.Window.UMin * 4096f);
                h = (h * 397) ^ Mathf.RoundToInt(pn.Window.VMin * 4096f);
                h = (h * 397) ^ Mathf.RoundToInt(pn.Window.UMax * 4096f);
                h = (h * 397) ^ Mathf.RoundToInt(pn.Window.VMax * 4096f);
                h = (h * 397) ^ ((pn.Window.FlipX ? 1 : 0) | (pn.Window.FlipY ? 2 : 0));
                h = (h * 397) ^ (pn.IsPrimary ? 1 : 0);
                h = (h * 397) ^ Mathf.RoundToInt((pn.LocalMatrix.m03 - anchorCenterX) * 64f);
                h = (h * 397) ^ Mathf.RoundToInt((pn.LocalMatrix.m23 - anchorMinZ) * 64f);
                h = (h * 397) ^ Mathf.RoundToInt(pn.LocalMatrix.m00 * 64f);
                h = (h * 397) ^ Mathf.RoundToInt(pn.LocalMatrix.m02 * 64f);
                h = (h * 397) ^ Mathf.RoundToInt(pn.LocalMatrix.m20 * 64f);
                h = (h * 397) ^ Mathf.RoundToInt(pn.LocalMatrix.m22 * 64f);
                return h;
            }
        }

        private static PawnSimEntry TryGetOrEnqueuePawnSim(
            PawnSimKey key,
            int canvasW,
            int canvasH,
            int visMinBottomUp,
            int anchorSpanPx,
            int ss,
            float canvasMinX,
            float canvasMaxZ,
            float pxPerUnit,
            byte alphaMin8,
            out bool isPending,
            out double pendingWaitMs)
        {
            int epochSnapshot;
            lock (Gate)
            {
                PawnSimEntry existing;
                if (SimCache.TryGetValue(key, out existing))
                {
                    TouchSimLruLocked(key);
                    warmSimHits++;
                    isPending = false;
                    pendingWaitMs = 0.0;
                    return existing;
                }

                epochSnapshot = cacheEpoch;
            }

            // Fast deduplication check before rasterizing composite masks on main thread!
            if (SimWorkerQueue.IsInFlight(key, out pendingWaitMs))
            {
                isPending = true;
                return null;
            }

            // Rasterize unified pawn-local composite mask M (top-down canvasW x canvasH) on main thread (~0.2-0.4 ms)
            byte[] srcEligible = new byte[canvasW * canvasH];
            byte[] srcPrimary = new byte[canvasW * canvasH];
            float invPpu = 1f / pxPerUnit;

            for (int ni = 0; ni < ScratchNodes.Count; ni++)
            {
                PreparedNode pn = ScratchNodes[ni];
                if (!pn.ValidForPlanD) continue;
                RasterizePreparedNodeToComposite(pn, srcEligible, srcPrimary, canvasW, canvasH, canvasMinX, canvasMaxZ, pxPerUnit, invPpu, alphaMin8);
            }

            SimJobPayload payload = new SimJobPayload
            {
                ExpectedEpoch = epochSnapshot,
                SrcEligible = srcEligible,
                SrcPrimary = srcPrimary,
                CanvasW = canvasW,
                CanvasH = canvasH,
                VisMinBottomUp = visMinBottomUp,
                AnchorSpanPx = anchorSpanPx,
                Ss = ss,
                CanvasMinX = canvasMinX,
                CanvasMaxZ = canvasMaxZ,
                PxPerUnit = pxPerUnit,
                PawnSeed = key.PawnSeed
            };

            SimWorkerQueue.TryEnqueue(key, payload);
            isPending = true;
            pendingWaitMs = 0.0;
            return null;
        }

        private static void RasterizePreparedNodeToComposite(
            in PreparedNode pn,
            byte[] srcEligible,
            byte[] srcPrimary,
            int canvasW,
            int canvasH,
            float canvasMinX,
            float canvasMaxZ,
            float pxPerUnit,
            float invPpu,
            byte alphaMin8)
        {
            float spanX = pn.Layout.MeshMaxX - pn.Layout.MeshMinX;
            float spanZ = pn.Layout.MeshMaxZ - pn.Layout.MeshMinZ;
            if (spanX <= 1e-6f || spanZ <= 1e-6f) return;

            int x0 = Mathf.Clamp(Mathf.FloorToInt((pn.VisLocalMinX - canvasMinX) * pxPerUnit) - 1, 0, canvasW - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt((pn.VisLocalMaxX - canvasMinX) * pxPerUnit) + 1, 0, canvasW - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt((canvasMaxZ - pn.VisLocalMaxZ) * pxPerUnit) - 1, 0, canvasH - 1);
            int y1 = Mathf.Clamp(Mathf.CeilToInt((canvasMaxZ - pn.VisLocalMinZ) * pxPerUnit) + 1, 0, canvasH - 1);

            Matrix4x4 invL = pn.InvLocalMatrix;
            float m00 = invL.m00, m01 = invL.m01, m02 = invL.m02, m03 = invL.m03;
            float m20 = invL.m20, m21 = invL.m21, m22 = invL.m22, m23 = invL.m23;
            float meshY = pn.Layout.MeshY;
            float meshMinX = pn.Layout.MeshMinX;
            float meshMinZ = pn.Layout.MeshMinZ;
            float invSpanX = 1f / spanX;
            float invSpanZ = 1f / spanZ;
            float uMin = pn.Window.UMin, uMax = pn.Window.UMax, uSpan = uMax - uMin;
            float vMin = pn.Window.VMin, vMax = pn.Window.VMax, vSpan = vMax - vMin;
            bool flipX = pn.Window.FlipX, flipY = pn.Window.FlipY;
            int tw = pn.AlphaEntry.Width, th = pn.AlphaEntry.Height;
            int twM1 = tw - 1, thM1 = th - 1;
            byte[] alphaBuf = pn.AlphaEntry.AlphaBottomUp;
            bool isPrim = pn.IsPrimary;

            for (int cy = y0; cy <= y1; cy++)
            {
                float lz = canvasMaxZ - (cy + 0.5f) * invPpu;
                float rowBaseX = m01 * meshY + m02 * lz + m03;
                float rowBaseZ = m21 * meshY + m22 * lz + m23;
                int row = cy * canvasW;
                for (int cx = x0; cx <= x1; cx++)
                {
                    float lx = canvasMinX + (cx + 0.5f) * invPpu;
                    float mpX = m00 * lx + rowBaseX;
                    float mpZ = m20 * lx + rowBaseZ;
                    float tx = (mpX - meshMinX) * invSpanX;
                    float tz = (mpZ - meshMinZ) * invSpanZ;
                    if (tx < 0f || tx > 1f || tz < 0f || tz > 1f) continue;

                    float u = flipX ? uMax - tx * uSpan : uMin + tx * uSpan;
                    float v = flipY ? vMax - tz * vSpan : vMin + tz * vSpan;
                    int px = (int)Math.Floor(u * tw);
                    if (px < 0) px = 0; else if (px > twM1) px = twM1;
                    int py = (int)Math.Floor(v * th);
                    if (py < 0) py = 0; else if (py > thM1) py = thM1;

                    if (alphaBuf[py * tw + px] >= alphaMin8)
                    {
                        int idx = row + cx;
                        srcEligible[idx] = 1;
                        if (isPrim) srcPrimary[idx] = 1;
                    }
                }
            }
        }

        private static NodeFineMask GetOrBuildNodeFineMask(PawnSimEntry simEntry, in PreparedNode pn, byte alphaMin8)
        {
            NodeMaskKey maskKey = new NodeMaskKey(
                pn.Request.mesh.GetInstanceID(),
                pn.Request.material.mainTexture.GetInstanceID(),
                pn.NodeHash,
                alphaMin8);

            NodeFineMask cached;
            if (simEntry.NodeMasks != null && simEntry.NodeMasks.TryGetValue(maskKey, out cached))
            {
                nodeMaskCacheHits++;
                return cached;
            }

            AsfrPlanDResult sim = simEntry.Sim;
            float finePpu = simEntry.PxPerUnit * sim.Ss;
            float invFinePpu = 1f / finePpu;

            int fx0 = Mathf.Clamp(Mathf.FloorToInt((pn.VisLocalMinX - simEntry.CanvasMinX) * finePpu) - 1, 0, sim.Sw - 1);
            int fx1 = Mathf.Clamp(Mathf.CeilToInt((pn.VisLocalMaxX - simEntry.CanvasMinX) * finePpu) + 1, 0, sim.Sw - 1);
            int fy0 = Mathf.Clamp(Mathf.FloorToInt((simEntry.CanvasMaxZ - pn.VisLocalMaxZ) * finePpu) - 1, 0, sim.Sh - 1);
            int fy1 = Mathf.Clamp(Mathf.CeilToInt((simEntry.CanvasMaxZ - pn.VisLocalMinZ) * finePpu) + 1, 0, sim.Sh - 1);

            NodeFineMask mask;
            if (fx1 < fx0 || fy1 < fy0)
            {
                mask = new NodeFineMask
                {
                    Fx0 = 0, Fy0 = 0, Fx1 = -1, Fy1 = -1,
                    Bits = Array.Empty<ulong>(),
                    MinStep = ushort.MaxValue,
                    MaxStep = 0,
                    EligCells = 0,
                    HasUnreachableCells = false,
                    EstimatedBytes = 64L
                };
            }
            else
            {
                int bw = fx1 - fx0 + 1;
                int bh = fy1 - fy0 + 1;
                int totalBits = bw * bh;
                ulong[] bits = new ulong[(totalBits + 63) >> 6];

                float spanX = pn.Layout.MeshMaxX - pn.Layout.MeshMinX;
                float spanZ = pn.Layout.MeshMaxZ - pn.Layout.MeshMinZ;
                ushort minStep = ushort.MaxValue;
                ushort maxStep = 0;
                int eligCells = 0;
                bool hasUnreach = false;

                if (spanX > 1e-6f && spanZ > 1e-6f)
                {
                    Matrix4x4 invL = pn.InvLocalMatrix;
                    float m00 = invL.m00, m01 = invL.m01, m02 = invL.m02, m03 = invL.m03;
                    float m20 = invL.m20, m21 = invL.m21, m22 = invL.m22, m23 = invL.m23;
                    float meshY = pn.Layout.MeshY;
                    float meshMinX = pn.Layout.MeshMinX;
                    float meshMinZ = pn.Layout.MeshMinZ;
                    float invSpanX = 1f / spanX;
                    float invSpanZ = 1f / spanZ;
                    float uMin = pn.Window.UMin, uMax = pn.Window.UMax, uSpan = uMax - uMin;
                    float vMin = pn.Window.VMin, vMax = pn.Window.VMax, vSpan = vMax - vMin;
                    bool flipX = pn.Window.FlipX, flipY = pn.Window.FlipY;
                    int tw = pn.AlphaEntry.Width, th = pn.AlphaEntry.Height;
                    int twM1 = tw - 1, thM1 = th - 1;
                    byte[] alphaBuf = pn.AlphaEntry.AlphaBottomUp;
                    ushort[] firstStep = sim.FirstStep;
                    int sw = sim.Sw;
                    float cMinX = simEntry.CanvasMinX;
                    float cMaxZ = simEntry.CanvasMaxZ;

                    for (int fy = fy0; fy <= fy1; fy++)
                    {
                        float lz = cMaxZ - (fy + 0.5f) * invFinePpu;
                        float rowBaseX = m01 * meshY + m02 * lz + m03;
                        float rowBaseZ = m21 * meshY + m22 * lz + m23;
                        int simRow = fy * sw;
                        int bitRowBase = (fy - fy0) * bw;

                        for (int fx = fx0; fx <= fx1; fx++)
                        {
                            float lx = cMinX + (fx + 0.5f) * invFinePpu;
                            float mpX = m00 * lx + rowBaseX;
                            float mpZ = m20 * lx + rowBaseZ;
                            float tx = (mpX - meshMinX) * invSpanX;
                            float tz = (mpZ - meshMinZ) * invSpanZ;
                            if (tx < 0f || tx > 1f || tz < 0f || tz > 1f) continue;

                            float u = flipX ? uMax - tx * uSpan : uMin + tx * uSpan;
                            float v = flipY ? vMax - tz * vSpan : vMin + tz * vSpan;
                            int px = (int)Math.Floor(u * tw);
                            if (px < 0) px = 0; else if (px > twM1) px = twM1;
                            int py = (int)Math.Floor(v * th);
                            if (py < 0) py = 0; else if (py > thM1) py = thM1;

                            if (alphaBuf[py * tw + px] >= alphaMin8)
                            {
                                int bitIdx = bitRowBase + (fx - fx0);
                                bits[bitIdx >> 6] |= 1UL << (bitIdx & 63);
                                eligCells++;
                                ushort fs = firstStep[simRow + fx];
                                if (fs > 0)
                                {
                                    if (fs < minStep) minStep = fs;
                                    if (fs > maxStep) maxStep = fs;
                                }
                                else
                                {
                                    hasUnreach = true;
                                }
                            }
                        }
                    }
                }

                mask = new NodeFineMask
                {
                    Fx0 = fx0,
                    Fy0 = fy0,
                    Fx1 = fx1,
                    Fy1 = fy1,
                    Bits = bits,
                    MinStep = minStep,
                    MaxStep = maxStep,
                    EligCells = eligCells,
                    HasUnreachableCells = hasUnreach,
                    EstimatedBytes = (long)bits.Length * 8L + 80L
                };
            }

            if (simEntry.NodeMasks == null)
            {
                simEntry.NodeMasks = new Dictionary<NodeMaskKey, NodeFineMask>(8);
            }

            simEntry.NodeMasks[maskKey] = mask;
            simEntry.NodeMaskBytes += mask.EstimatedBytes;
            nodeMaskBuildCount++;
            return mask;
        }

        private static bool TryGetOrBuildLosslessNodeMesh(
            PawnSimEntry simEntry,
            in PreparedNode pn,
            int activeStep,
            byte alphaMin8,
            out AsfrNodeCoverageState state,
            out Mesh mesh)
        {
            state = AsfrNodeCoverageState.Empty;
            mesh = null;

            NodeMeshKey mKey = new NodeMeshKey(
                simEntry.CacheId,
                pn.Request.mesh.GetInstanceID(),
                pn.Request.material.mainTexture.GetInstanceID(),
                pn.NodeHash,
                activeStep);

            lock (Gate)
            {
                CachedNodeMesh cached;
                if (MeshCache.TryGetValue(mKey, out cached))
                {
                    TouchMeshLruLocked(mKey);
                    meshCacheHits++;
                    state = cached.State;
                    mesh = cached.State == AsfrNodeCoverageState.Full ? pn.Request.mesh : cached.Mesh;
                    if (cached.State != AsfrNodeCoverageState.Partial || cached.Mesh != null)
                    {
                        return true;
                    }

                    MeshCache.Remove(mKey);
                }
            }

            AsfrPlanDResult sim = simEntry.Sim;
            NodeFineMask nodeMask = GetOrBuildNodeFineMask(simEntry, pn, alphaMin8);

            // O(1) lossless short-circuits using precomputed node step bounds!
            if (nodeMask.EligCells <= 0 || activeStep <= 0 || nodeMask.MinStep == ushort.MaxValue || activeStep < nodeMask.MinStep)
            {
                fastEmptySkips++;
                state = AsfrNodeCoverageState.Empty;
                return true;
            }

            if (!nodeMask.HasUnreachableCells && nodeMask.MaxStep > 0 && (activeStep >= nodeMask.MaxStep || activeStep >= sim.Steps.Length))
            {
                fastFullSkips++;
                state = AsfrNodeCoverageState.Full;
                mesh = pn.Request.mesh;
                return true;
            }

            int covCells, eligCells;
            AsfrNodeCoverageState builtState = AsfrPlanDCore.BuildLosslessMergedRectsFromBits(
                sim.FirstStep,
                nodeMask.Bits,
                sim.Sw,
                sim.Sh,
                nodeMask.Fx0,
                nodeMask.Fy0,
                nodeMask.Fx1,
                nodeMask.Fy1,
                activeStep,
                sim.Steps.Length,
                ScratchRects,
                ScratchRectMerge,
                out covCells,
                out eligCells);

            CachedNodeMesh entry;
            if (builtState == AsfrNodeCoverageState.Empty)
            {
                entry = new CachedNodeMesh { State = AsfrNodeCoverageState.Empty };
            }
            else if (builtState == AsfrNodeCoverageState.Full || ScratchRects.Count == 0)
            {
                entry = new CachedNodeMesh
                {
                    State = builtState == AsfrNodeCoverageState.Full ? AsfrNodeCoverageState.Full : AsfrNodeCoverageState.Empty
                };
            }
            else
            {
                Mesh built = BuildUnityMeshFromFineRects(simEntry, pn, ScratchRects, activeStep);
                if (built == null)
                {
                    return false;
                }

                entry = new CachedNodeMesh
                {
                    State = AsfrNodeCoverageState.Partial,
                    Mesh = built,
                    EstimatedBytes = ScratchRects.Count * 152 + 256
                };
                meshBuildCount++;
            }

            CacheNodeMesh(mKey, entry);
            state = entry.State;
            mesh = entry.State == AsfrNodeCoverageState.Full ? pn.Request.mesh : entry.Mesh;
            return true;
        }

        private static Mesh BuildUnityMeshFromFineRects(
            PawnSimEntry simEntry,
            in PreparedNode pn,
            List<AsfrFineRect> rects,
            int activeStep)
        {
            int rCount = rects.Count;
            if (rCount <= 0) return null;

            if (rCount > 16380) rCount = 16380;

            int vCount = rCount * 4;
            int tCount = rCount * 6;
            Vector3[] verts = new Vector3[vCount];
            Vector3[] normals = new Vector3[vCount];
            Vector2[] uvs = new Vector2[vCount];
            int[] tris = new int[tCount];

            float cellSize = 1f / (simEntry.PxPerUnit * simEntry.Sim.Ss);
            float cMinX = simEntry.CanvasMinX;
            float cMaxZ = simEntry.CanvasMaxZ;
            Matrix4x4 invL = pn.InvLocalMatrix;
            AsfrMeshUvLayout lay = pn.Layout;
            float spanX = Math.Max(1e-6f, lay.MeshMaxX - lay.MeshMinX);
            float spanZ = Math.Max(1e-6f, lay.MeshMaxZ - lay.MeshMinZ);
            float invSpanX = 1f / spanX;
            float invSpanZ = 1f / spanZ;
            float spanU = lay.UAtMaxX - lay.UAtMinX;
            float spanV = lay.VAtMaxZ - lay.VAtMinZ;
            Vector3 normal = lay.NegativeNormalY ? Vector3.down : Vector3.up;
            bool wantNegY = lay.NegativeNormalY;

            for (int i = 0; i < rCount; i++)
            {
                AsfrFineRect r = rects[i];
                float lx0 = cMinX + r.Fx0 * cellSize;
                float lx1 = cMinX + (r.Fx1 + 1) * cellSize;
                float lz1 = cMaxZ - r.Fy0 * cellSize;
                float lz0 = cMaxZ - (r.Fy1 + 1) * cellSize;

                Vector3 p0 = invL.MultiplyPoint3x4(new Vector3(lx0, lay.MeshY, lz0));
                Vector3 p1 = invL.MultiplyPoint3x4(new Vector3(lx0, lay.MeshY, lz1));
                Vector3 p2 = invL.MultiplyPoint3x4(new Vector3(lx1, lay.MeshY, lz1));
                Vector3 p3 = invL.MultiplyPoint3x4(new Vector3(lx1, lay.MeshY, lz0));

                p0.x = Mathf.Clamp(p0.x, lay.MeshMinX, lay.MeshMaxX); p0.z = Mathf.Clamp(p0.z, lay.MeshMinZ, lay.MeshMaxZ); p0.y = lay.MeshY;
                p1.x = Mathf.Clamp(p1.x, lay.MeshMinX, lay.MeshMaxX); p1.z = Mathf.Clamp(p1.z, lay.MeshMinZ, lay.MeshMaxZ); p1.y = lay.MeshY;
                p2.x = Mathf.Clamp(p2.x, lay.MeshMinX, lay.MeshMaxX); p2.z = Mathf.Clamp(p2.z, lay.MeshMinZ, lay.MeshMaxZ); p2.y = lay.MeshY;
                p3.x = Mathf.Clamp(p3.x, lay.MeshMinX, lay.MeshMaxX); p3.z = Mathf.Clamp(p3.z, lay.MeshMinZ, lay.MeshMaxZ); p3.y = lay.MeshY;

                int vi = i * 4;
                int ti = i * 6;
                verts[vi] = p0;
                verts[vi + 1] = p1;
                verts[vi + 2] = p2;
                verts[vi + 3] = p3;

                normals[vi] = normal;
                normals[vi + 1] = normal;
                normals[vi + 2] = normal;
                normals[vi + 3] = normal;

                uvs[vi] = new Vector2(lay.UAtMinX + ((p0.x - lay.MeshMinX) * invSpanX) * spanU, lay.VAtMinZ + ((p0.z - lay.MeshMinZ) * invSpanZ) * spanV);
                uvs[vi + 1] = new Vector2(lay.UAtMinX + ((p1.x - lay.MeshMinX) * invSpanX) * spanU, lay.VAtMinZ + ((p1.z - lay.MeshMinZ) * invSpanZ) * spanV);
                uvs[vi + 2] = new Vector2(lay.UAtMinX + ((p2.x - lay.MeshMinX) * invSpanX) * spanU, lay.VAtMinZ + ((p2.z - lay.MeshMinZ) * invSpanZ) * spanV);
                uvs[vi + 3] = new Vector2(lay.UAtMinX + ((p3.x - lay.MeshMinX) * invSpanX) * spanU, lay.VAtMinZ + ((p3.z - lay.MeshMinZ) * invSpanZ) * spanV);

                float crossY = (p1.z - p0.z) * (p2.x - p0.x) - (p1.x - p0.x) * (p2.z - p0.z);
                bool flipTri = (wantNegY && crossY > 0f) || (!wantNegY && crossY < 0f);

                if (!flipTri)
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

            Mesh built = new Mesh
            {
                name = "ASFR_P1R1_PlanD_" + activeStep,
                vertices = verts,
                normals = normals,
                uv = uvs,
                triangles = tris
            };
            AsfrUnityCompat.MarkHideAndDontSave(built);
            built.RecalculateBounds();
            return built;
        }

        private static bool TryResolveStraightCropFallback(
            Mesh mesh,
            Matrix4x4 localMatrix,
            float boundaryLocalZ,
            out bool fullCovered,
            out Mesh overlayMesh)
        {
            fullCovered = false;
            overlayMesh = null;
            float rMin, rMax;
            if (!AsfrVisualV3Pipeline.TryGetBoundsLocalZRange(mesh, localMatrix, out rMin, out rMax))
            {
                return false;
            }

            float fraction = (boundaryLocalZ - rMin) / Math.Max(0.00001f, rMax - rMin);
            if (fraction <= 0f) return false;
            if (fraction >= 1f)
            {
                fullCovered = true;
                overlayMesh = mesh;
                return true;
            }

            int step = Mathf.FloorToInt(Mathf.Clamp01(fraction) * AsfrRingMeshCache.QuantizedSteps);
            if (step <= 0) return false;
            if (step >= AsfrRingMeshCache.QuantizedSteps)
            {
                fullCovered = true;
                overlayMesh = mesh;
                return true;
            }

            overlayMesh = AsfrRingMeshCache.GetCroppedFraction(mesh, step);
            return overlayMesh != null;
        }

        private static void TouchSimLruLocked(PawnSimKey key)
        {
            LinkedListNode<PawnSimKey> node;
            if (SimLruNodes.TryGetValue(key, out node))
            {
                SimLru.Remove(node);
                SimLru.AddFirst(node);
            }
        }

        private static void TouchMeshLruLocked(NodeMeshKey key)
        {
            LinkedListNode<NodeMeshKey> node;
            if (MeshLruNodes.TryGetValue(key, out node))
            {
                MeshLru.Remove(node);
                MeshLru.AddFirst(node);
            }
        }

        private static void CacheNodeMesh(NodeMeshKey key, CachedNodeMesh entry)
        {
            lock (Gate)
            {
                if (MeshCache.ContainsKey(key))
                {
                    if (entry.Mesh != null) UnityEngine.Object.Destroy(entry.Mesh);
                    TouchMeshLruLocked(key);
                    return;
                }

                while (MeshCache.Count >= MaxPlanDMeshEntries && MeshLru.Last != null)
                {
                    NodeMeshKey evictKey = MeshLru.Last.Value;
                    MeshLru.RemoveLast();
                    MeshLruNodes.Remove(evictKey);
                    CachedNodeMesh evicted;
                    if (MeshCache.TryGetValue(evictKey, out evicted))
                    {
                        MeshCache.Remove(evictKey);
                        if (evicted.Mesh != null) UnityEngine.Object.Destroy(evicted.Mesh);
                    }
                }

                MeshCache[key] = entry;
                LinkedListNode<NodeMeshKey> node = MeshLru.AddFirst(key);
                MeshLruNodes[key] = node;
            }
        }

        private static PawnRenderNode FindBodyRenderNode(PawnRenderNode node)
        {
            if (node == null) return null;
            if (node is PawnRenderNode_Body && !(node is AsfrRenderNode_Body)) return node;
            if (node.children == null) return null;
            for (int i = 0; i < node.children.Length; i++)
            {
                PawnRenderNode found = FindBodyRenderNode(node.children[i]);
                if (found != null) return found;
            }

            return null;
        }

        private static bool ShouldSkipNode(PawnRenderNode node)
        {
            if (node == null) return true;
            return node is AsfrRenderNode_Pedestal
                || node is AsfrRenderNode_GlassesGlint
                || node is AsfrRenderNode_Body
                || node is AsfrRenderNode_Head
                || node is AsfrRenderNode_Beard
                || node is AsfrRenderNode_Hair
                || node is AsfrRenderNode_AnimalPart;
        }
    }
}
