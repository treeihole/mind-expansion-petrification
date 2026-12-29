using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// R7 38-2 runtime drawing. Fixed art layers come from the 20 released PNGs only.
    /// The original Pawn is drawn exactly once, inside the ring's realtime call, with
    /// its foot root visually aligned to the art pad. Nothing here writes Pawn health,
    /// inventory, job progress, reservations or map position.
    /// </summary>
    internal static class AsfrRingScanRenderer
    {
        private const float ArtDrawSize = 3f;
        private static readonly Dictionary<string, Material> LayerMaterials =
            new Dictionary<string, Material>(StringComparer.Ordinal);

        internal static void DrawPreview(
            Building_AsfrSolidificationRing ring,
            Vector3 drawLoc,
            AsfrRingRenderState state)
        {
            if (ring == null || state.Occupant == null)
            {
                return;
            }

            string direction = AsfrRingArtMetrics.GetDirectionSuffix(state.Rotation);
            float pawnY = AltitudeLayer.Pawn.AltitudeFor() + 0.01f;
            Vector3 backLoc = new Vector3(drawLoc.x, pawnY - 0.06f, drawLoc.z);
            Vector3 arcBackLoc = new Vector3(drawLoc.x, pawnY - 0.03f, drawLoc.z + state.RingCenterOffsetZ);
            Vector3 arcFrontLoc = new Vector3(drawLoc.x, pawnY + 0.06f, drawLoc.z + state.RingCenterOffsetZ);
            Vector3 frontLoc = new Vector3(drawLoc.x, pawnY + 0.09f, drawLoc.z);

            DrawLayer(ring, "_Back_" + direction, backLoc, state.Rotation);

            // Both ring halves use the exact same calibrated Z offset for this frame,
            // with strictly monotonic Y altitudes: Back < ArcBack < Pawn < ArcFront < Front.
            DrawLayer(ring, "_ArcBack_" + direction, arcBackLoc, state.Rotation);

            AsfrRingRequest request = ring.ActiveRequest;
            Vector3 pawnLoc = new Vector3(
                state.PawnFootX,
                pawnY,
                state.PawnFootZ);
            AsfrRingVisualPipeline.BeginOccupantRender(ring, request, state);
            try
            {
                // PawnRenderer caches its parallel pre-render at the old work-cell
                // root. Prepare the SAME original Pawn at the shifted visual root
                // first, then draw that prepared frame once. Without this pair the
                // cached matrix would silently keep the Pawn at its original cell.
                state.Occupant.DynamicDrawPhaseAt(DrawPhase.ParallelPreDraw, pawnLoc, false);
                state.Occupant.DynamicDrawPhaseAt(DrawPhase.Draw, pawnLoc, false);
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(
                    "[ASFR] Ring occupant scan draw failed; ring/front layers continue: "
                        + ex.GetType().Name + ": " + ex.Message,
                    18474021);
            }
            finally
            {
                AsfrRingVisualPipeline.EndOccupantRender();
            }

            DrawLayer(ring, "_ArcFront_" + direction, arcFrontLoc, state.Rotation);
            DrawLayer(ring, "_Front_" + direction, frontLoc, state.Rotation);
        }

        private static void DrawLayer(
            Building_AsfrSolidificationRing ring,
            string suffix,
            Vector3 loc,
            Rot4 rotation)
        {
            Material material;
            if (!LayerMaterials.TryGetValue(suffix, out material) || material == null)
            {
                string path = AsfrRingRules.RingArtTexturePath + suffix;
                material = MaterialPool.MatFrom(
                    path,
                    ShaderDatabase.Cutout,
                    Color.white);
                if (material == null)
                {
                    return;
                }

                LayerMaterials[suffix] = material;
            }

            // Names are already authored for Rot4: the PNG has the correct side/panel
            // for this rotation. Draw its cached 3x3 material mesh at identity rotation
            // (not Graphic_Single, whose default angle would rotate East/West art again).
            UnityEngine.Graphics.DrawMesh(
                MeshPool.GridPlane(new Vector2(ArtDrawSize, ArtDrawSize)),
                loc,
                Quaternion.identity,
                material,
                0);
        }
    }

    /// <summary>
    /// Vanilla normally draws a plain pawn from a cached atlas frame. That path
    /// bypasses PawnRenderTree.Draw entirely, so the scan overlay would never appear
    /// for an unmodified occupant (no Hediff render nodes). For this one guarded
    /// manual render only, answer the renderer's "needs non-cached material" query
    /// true so it takes the real render-tree path. The original Pawn, graphics,
    /// flags, apparel and equipment are otherwise untouched.
    /// </summary>
    [HarmonyPatch(typeof(PawnRenderer), "PawnNeedsHediffMaterial")]
    internal static class Patch_AsfrRingOccupantDisableSpriteCache
    {
        private static readonly FieldInfo RendererPawnField =
            AccessTools.Field(typeof(PawnRenderer), "pawn");

        [HarmonyPrefix]
        private static bool Prefix(
            PawnRenderer __instance,
            ref PawnRenderFlags renderFlags,
            ref bool __result)
        {
            if (!AsfrRingVisualPipeline.RenderingOccupantManually
                || __instance == null
                || RendererPawnField == null)
            {
                return true;
            }

            Pawn pawn = RendererPawnField.GetValue(__instance) as Pawn;
            if (pawn == null
                || !ReferenceEquals(pawn, AsfrRingVisualPipeline.ActiveRenderState.Occupant))
            {
                return true;
            }

            __result = true;
            return false;
        }
    }

    /// <summary>
    /// Normal dynamic drawing would draw the original Pawn a second time at its map
    /// cell. While the ring is the owner of the preview call it suppresses that one
    /// normal dynamic draw only; our explicit nested call (guarded) still renders the
    /// same Pawn instance once. Any interruption/invalid state makes the guard false,
    /// restoring the ordinary pawn draw immediately.
    /// </summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.DynamicDrawPhaseAt))]
    internal static class Patch_AsfrRingOccupantDrawGate
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn __instance, DrawPhase phase)
        {
            if (AsfrRingVisualPipeline.RenderingOccupantManually)
            {
                return true;
            }

            // PawnRenderer's ParallelPreDraw caches matrices at the normal map root.
            // Suppress both pre-draw and draw for the active occupant; the building's
            // guarded manual pair below prepares/draws the one Pawn at the visual pad.
            if (phase != DrawPhase.Draw && phase != DrawPhase.ParallelPreDraw)
            {
                return true;
            }

            Building_AsfrSolidificationRing ring;
            AsfrRingRenderState state;
            return !AsfrRingVisualPipeline.TryGetActivePreviewForPawn(__instance, out ring, out state);
        }
    }

    /// <summary>
    /// Visual-only root shift so the Pawn's labels, selection brackets and overlays use
    /// the same foot position as the ring render. Pawn.Position and all map queries are
    /// deliberately untouched; the postfix disappears when the preview state ends.
    /// </summary>
    [HarmonyPatch(typeof(Pawn), "get_DrawPos")]
    internal static class Patch_AsfrRingOccupantDrawPos
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn __instance, ref Vector3 __result)
        {
            Building_AsfrSolidificationRing ring;
            AsfrRingRenderState state;
            if (!AsfrRingVisualPipeline.TryGetActivePreviewForPawn(__instance, out ring, out state))
            {
                return;
            }

            __result.x += state.PawnFootOffsetX;
            __result.z += state.PawnFootOffsetZ;
        }
    }

    /// <summary>
    /// Injects one extra draw request per actual pawn graphic while the ring-owned
    /// render is active. Each extra request uses the original node's world matrix and
    /// original full mesh/material remain untouched, so the portion above the lower
    /// rim stays the ordinary Pawn while below it is continuously overlaid with the
    /// frozen request material. Requests are rebuilt from live base requests every
    /// frame; materials and quantized meshes come from caches, never from per-frame
    /// allocations of new UnityEngine assets.
    /// </summary>
    [HarmonyPatch(typeof(PawnRenderTree), nameof(PawnRenderTree.Draw))]
    internal static class Patch_AsfrRingOccupantScanOverlay
    {
        private static readonly FieldInfo DrawRequestsField =
            AccessTools.Field(typeof(PawnRenderTree), "drawRequests");
        private static readonly List<PawnGraphicDrawRequest> WorkingRequests =
            new List<PawnGraphicDrawRequest>(64);

        [HarmonyPrefix]
        private static void Prefix(
            PawnRenderTree __instance,
            PawnDrawParms parms,
            ref List<PawnGraphicDrawRequest> __state)
        {
            __state = null;
            if (!AsfrRingVisualPipeline.HasActiveOccupantRender
                || __instance == null
                || parms.pawn == null
                || DrawRequestsField == null
                || !ReferenceEquals(parms.pawn, AsfrRingVisualPipeline.ActiveRenderState.Occupant)
                || parms.Portrait
                || parms.Statue)
            {
                return;
            }

            List<PawnGraphicDrawRequest> original =
                DrawRequestsField.GetValue(__instance) as List<PawnGraphicDrawRequest>;
            if (original == null || original.Count == 0)
            {
                return;
            }

            Building_AsfrSolidificationRing ring = AsfrRingVisualPipeline.ActiveRenderRing;
            AsfrRingRenderState state = AsfrRingVisualPipeline.ActiveRenderState;
            if (ring == null || !state.PreviewActive || string.IsNullOrEmpty(state.MaterialDefName))
            {
                return;
            }

            float boundaryWorldZ = ring.DrawPos.z + state.MaterialBoundaryOffsetZ;
            bool validRoot = AsfrUnityCompat.IsValidTrs(parms.matrix);
            Matrix4x4 invRoot = validRoot ? parms.matrix.inverse : Matrix4x4.identity;
            Vector3 rootWorld = validRoot ? parms.matrix.MultiplyPoint3x4(Vector3.zero) : Vector3.zero;
            float ringBoundaryLocalZ = validRoot
                ? invRoot.MultiplyPoint3x4(new Vector3(rootWorld.x, rootWorld.y, boundaryWorldZ)).z
                : boundaryWorldZ;

            AsfrPawnAnchor ringAnchor = AsfrVisualV3Pipeline.Enabled && validRoot
                ? AsfrVisualV3Pipeline.ComputePawnAnchor(
                    original,
                    invRoot,
                    false,
                    Patch_AsfrProgressOverlay.HumanBodyBottomTrim,
                    Patch_AsfrProgressOverlay.HumanHeadTopTrim,
                    AsfrVisualV3Pipeline.RingConfig.AlphaMinInclusive8)
                : default(AsfrPawnAnchor);

            int pawnSeed = AsfrVisualV3Math.ComputeStablePawnSeed(
                parms.pawn.thingIDNumber,
                parms.pawn.def != null ? parms.pawn.def.defName : null);

            float minWorldZ = float.MaxValue;
            float maxWorldZ = float.MinValue;
            WorkingRequests.Clear();
            for (int i = 0; i < original.Count; i++)
            {
                PawnGraphicDrawRequest request = original[i];
                float requestMinZ;
                float requestMaxZ;
                if (!TryGetWorldZRange(request.mesh, request.preDrawnComputedMatrix, out requestMinZ, out requestMaxZ))
                {
                    WorkingRequests.Add(request);
                    continue;
                }

                if (requestMinZ < minWorldZ) minWorldZ = requestMinZ;
                if (requestMaxZ > maxWorldZ) maxWorldZ = requestMaxZ;

                if (request.material == null)
                {
                    WorkingRequests.Add(request);
                    continue;
                }

                AsfrReliefNodeKind ringKind = AsfrHumanReliefPipeline.ClassifyHumanAnatomyNode(
                    request.node,
                    request.material.mainTexture);
                if (ringKind == AsfrReliefNodeKind.None)
                {
                    WorkingRequests.Add(request);
                    continue;
                }

                bool handledByV3 = false;
                bool fullCovered = false;
                Mesh overlayMesh = null;

                if (AsfrVisualV3Pipeline.Enabled
                    && ringAnchor.Valid
                    && AsfrUnityCompat.IsValidTrs(request.preDrawnComputedMatrix))
                {
                    AsfrNodeCoverageState covState;
                    Mesh v3Mesh;
                    if (AsfrVisualV3Pipeline.TryResolveRingOverlayMesh(
                            request.mesh,
                            request.material,
                            invRoot * request.preDrawnComputedMatrix,
                            ringAnchor,
                            ringBoundaryLocalZ,
                            state.WorkProgress01,
                            pawnSeed,
                            out covState,
                            out v3Mesh))
                    {
                        handledByV3 = true;
                        if (covState == AsfrNodeCoverageState.Empty)
                        {
                            WorkingRequests.Add(request);
                            continue;
                        }

                        if (covState == AsfrNodeCoverageState.Full)
                        {
                            fullCovered = true;
                            overlayMesh = request.mesh;
                        }
                        else if (v3Mesh != null)
                        {
                            fullCovered = false;
                            overlayMesh = v3Mesh;
                        }
                        else
                        {
                            handledByV3 = false;
                        }
                    }
                }

                if (!handledByV3)
                {
                    float fraction = state.WorkProgress01 >= 0.99999f
                        ? 1f
                        : (boundaryWorldZ - requestMinZ) / Math.Max(0.00001f, requestMaxZ - requestMinZ);
                    if (fraction <= 0f)
                    {
                        WorkingRequests.Add(request);
                        continue;
                    }

                    fullCovered = fraction >= 1f;
                    overlayMesh = request.mesh;
                    if (!fullCovered)
                    {
                        int step = Mathf.FloorToInt(Mathf.Clamp01(fraction) * AsfrRingMeshCache.QuantizedSteps);
                        if (step <= 0)
                        {
                            WorkingRequests.Add(request);
                            continue;
                        }

                        if (step >= AsfrRingMeshCache.QuantizedSteps)
                        {
                            fullCovered = true;
                            overlayMesh = request.mesh;
                        }
                        else
                        {
                            overlayMesh = AsfrRingMeshCache.GetCroppedFraction(request.mesh, step);
                            if (overlayMesh == null)
                            {
                                WorkingRequests.Add(request);
                                continue;
                            }
                        }
                    }
                }

                Material overlayMaterial = AsfrHumanReliefPipeline.UnifiedHumanReliefEnabled
                    ? AsfrRenderMaterialPipeline.BuildSculptedHumanMaterial(
                        request.material,
                        state.MaterialDefName,
                        ringKind,
                        AsfrHumanReliefPipeline.IsMeshFlippedX(request.mesh))
                    : AsfrRingRenderMaterialPipeline.BuildRingOverlayMaterial(
                        request.material,
                        state.MaterialDefName);
                if (overlayMaterial == null)
                {
                    WorkingRequests.Add(request);
                    continue;
                }

                if (fullCovered)
                {
                    // Replace the original base request directly once this mesh is 100%
                    // below the scan rim so the original flesh mesh can never Z-fight or
                    // overwrite the solidified body when the ring moves onto the head.
                    PawnGraphicDrawRequest replaced = new PawnGraphicDrawRequest(
                        request.node,
                        overlayMesh,
                        overlayMaterial);
                    replaced.preDrawnComputedMatrix = request.preDrawnComputedMatrix;
                    WorkingRequests.Add(replaced);
                }
                else
                {
                    WorkingRequests.Add(request);
                    PawnGraphicDrawRequest overlay = new PawnGraphicDrawRequest(
                        request.node,
                        overlayMesh,
                        overlayMaterial);
                    Matrix4x4 liftedMatrix = request.preDrawnComputedMatrix;
                    liftedMatrix.m13 += 0.0008f;
                    overlay.preDrawnComputedMatrix = liftedMatrix;
                    WorkingRequests.Add(overlay);
                }
            }

            if (maxWorldZ > float.MinValue && minWorldZ < float.MaxValue)
            {
                // parms.matrix is the pawn root used for these base requests; the
                // difference is the actual rendered top above the foot anchor.
                Vector3 root = parms.matrix.MultiplyPoint3x4(Vector3.zero);
                AsfrRingVisualPipeline.ObserveMeasuredTopOffset(maxWorldZ - root.z);
            }

            __state = original;
            DrawRequestsField.SetValue(__instance, WorkingRequests);
        }

        [HarmonyPostfix]
        private static void Postfix(
            PawnRenderTree __instance,
            List<PawnGraphicDrawRequest> __state)
        {
            Restore(__instance, __state);
        }

        [HarmonyFinalizer]
        private static Exception Finalizer(
            PawnRenderTree __instance,
            List<PawnGraphicDrawRequest> __state,
            Exception __exception)
        {
            Restore(__instance, __state);
            return __exception;
        }

        private static void Restore(
            PawnRenderTree tree,
            List<PawnGraphicDrawRequest> original)
        {
            if (tree != null && original != null && DrawRequestsField != null)
            {
                DrawRequestsField.SetValue(tree, original);
            }
        }

        private static bool TryGetWorldZRange(
            Mesh mesh,
            Matrix4x4 matrix,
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
                float z = matrix.MultiplyPoint3x4(local).z;
                if (float.IsNaN(z) || float.IsInfinity(z))
                {
                    return false;
                }

                if (z < minZ) minZ = z;
                if (z > maxZ) maxZ = z;
            }

            return maxZ >= minZ;
        }
    }

    internal static class AsfrRingRenderMaterialPipeline
    {
        internal static Material BuildRingOverlayMaterial(Material baseMaterial, string materialDefName)
        {
            return AsfrRenderMaterialPipeline.BuildRingOverlayMaterial(baseMaterial, materialDefName);
        }
    }

    /// <summary>
    /// Cached lower-mesh crops for the world-height scan. 128 quantized fractions per
    /// unique source Mesh; created lazily on the main thread and reused across frames,
    /// so normal progress never creates an independent material or mesh per frame.
    /// </summary>
    internal static class AsfrRingMeshCache
    {
        internal const int QuantizedSteps = 128;
        private static readonly object Gate = new object();
        private static readonly Dictionary<Mesh, Dictionary<int, Mesh>> Cache =
            new Dictionary<Mesh, Dictionary<int, Mesh>>();

        internal static Mesh GetCroppedFraction(Mesh source, int step)
        {
            if (source == null)
            {
                return null;
            }

            int q = Mathf.Clamp(step, 1, QuantizedSteps);
            if (q >= QuantizedSteps)
            {
                return source;
            }

            lock (Gate)
            {
                Dictionary<int, Mesh> byStep;
                if (!Cache.TryGetValue(source, out byStep))
                {
                    byStep = new Dictionary<int, Mesh>();
                    Cache[source] = byStep;
                }

                Mesh cached;
                if (byStep.TryGetValue(q, out cached) && cached != null)
                {
                    return cached;
                }

                if (!UnityData.IsInMainThread)
                {
                    return null;
                }

                Mesh created = CreateCroppedFraction(source, q);
                if (created == null)
                {
                    return null;
                }

                byStep[q] = created;
                return created;
            }
        }

        private static Mesh CreateCroppedFraction(Mesh source, int step)
        {
            Vector3[] vertices = source.vertices;
            Vector2[] uvs = source.uv;
            int[] triangles = source.triangles;
            if (vertices.Length == 0 || uvs.Length != vertices.Length)
            {
                return null;
            }

            float minZ = float.MaxValue;
            float maxZ = float.MinValue;
            for (int i = 0; i < vertices.Length; i++)
            {
                if (vertices[i].z < minZ) minZ = vertices[i].z;
                if (vertices[i].z > maxZ) maxZ = vertices[i].z;
            }

            if (maxZ - minZ < 0.00001f)
            {
                return null;
            }

            float bottomV = 0f;
            float topV = 0f;
            int bottomCount = 0;
            int topCount = 0;
            for (int i = 0; i < vertices.Length; i++)
            {
                if (Mathf.Abs(vertices[i].z - minZ) < 0.0001f)
                {
                    bottomV += uvs[i].y;
                    bottomCount++;
                }

                if (Mathf.Abs(vertices[i].z - maxZ) < 0.0001f)
                {
                    topV += uvs[i].y;
                    topCount++;
                }
            }

            if (bottomCount == 0 || topCount == 0)
            {
                return null;
            }

            bottomV /= bottomCount;
            topV /= topCount;
            float fraction = step / (float)QuantizedSteps;
            float newZ = minZ + (maxZ - minZ) * fraction;
            float newTopV = bottomV + (topV - bottomV) * fraction;
            for (int i = 0; i < vertices.Length; i++)
            {
                if (Mathf.Abs(vertices[i].z - maxZ) < 0.0001f)
                {
                    Vector3 vertex = vertices[i];
                    vertex.z = newZ;
                    vertices[i] = vertex;
                    Vector2 uv = uvs[i];
                    uv.y = newTopV;
                    uvs[i] = uv;
                }
            }

            Mesh cropped = new Mesh
            {
                name = "ASFR_RingScanCrop_" + step + "_of_" + QuantizedSteps,
                vertices = vertices,
                uv = uvs,
                triangles = triangles
            };
            AsfrUnityCompat.MarkHideAndDontSave(cropped);
            cropped.RecalculateBounds();
            cropped.RecalculateNormals();
            return cropped;
        }
    }
}
