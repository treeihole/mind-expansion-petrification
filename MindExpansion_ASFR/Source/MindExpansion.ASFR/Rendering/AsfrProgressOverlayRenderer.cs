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
    /// V2 unified bottom-up progress-driven rendering for in-progress solidification
    /// (0 < progress < 1, including recovery and temporary grenade stiffness).
    /// Reuses AsfrRingMeshCache (128 quantized steps, zero per-frame allocations) and
    /// AsfrRenderMaterialPipeline while leaving Ring's independent scan path untouched.
    /// Computes vertical bounds in pawn-local space with RimWorld quad-padding trim
    /// so feet->head works standing, downed, crawling, and across all 4 rotations for
    /// both humanlikes and animals.
    /// </summary>
    [HarmonyPatch(typeof(PawnRenderer), "PawnNeedsHediffMaterial")]
    internal static class Patch_AsfrProgressDisableSpriteCache
    {
        private static readonly FieldInfo RendererPawnField =
            AccessTools.Field(typeof(PawnRenderer), "pawn");

        [HarmonyPrefix]
        private static bool Prefix(
            PawnRenderer __instance,
            ref PawnRenderFlags renderFlags,
            ref bool __result)
        {
            if (__instance == null || RendererPawnField == null)
            {
                return true;
            }

            Pawn pawn = RendererPawnField.GetValue(__instance) as Pawn;
            if (pawn == null)
            {
                return true;
            }

            float progress;
            string materialDefName;
            if (!Hediff_AsfrSolidification.TryGetInProgressVisualOverlay(
                    pawn,
                    out progress,
                    out materialDefName)
                && !Patch_AsfrProgressOverlay.TryGetFullSealedHumanMaterial(pawn, out materialDefName))
            {
                return true;
            }

            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(PawnRenderTree), nameof(PawnRenderTree.Draw))]
    public static class Patch_AsfrProgressOverlay
    {
        public static float HumanBodyBottomTrim = 0.20f;
        public static float HumanHeadTopTrim = 0.80f;

        private static readonly FieldInfo DrawRequestsField =
            AccessTools.Field(typeof(PawnRenderTree), "drawRequests");
        private static readonly List<PawnGraphicDrawRequest> WorkingRequests =
            new List<PawnGraphicDrawRequest>(64);

        internal static bool TryGetFullSealedHumanMaterial(Pawn pawn, out string materialDefName)
        {
            materialDefName = null;
            if (!AsfrHumanReliefPipeline.UnifiedHumanReliefEnabled
                || pawn == null
                || pawn.Dead
                || pawn.Destroyed
                || pawn.RaceProps == null
                || !pawn.RaceProps.Humanlike)
            {
                return false;
            }

            Thing_AsfrLivingStatue statue = pawn.ParentHolder as Thing_AsfrLivingStatue;
            if (statue != null && !statue.Destroyed)
            {
                materialDefName = statue.MaterialDefName;
                return !string.IsNullOrEmpty(materialDefName);
            }

            Hediff_AsfrSolidification solid;
            if (AsfrApi.TryGet(pawn, out solid)
                && solid != null
                && solid.IsEligiblePawn
                && solid.IsFullySealed)
            {
                materialDefName = solid.MaterialDefName;
                return !string.IsNullOrEmpty(materialDefName);
            }

            return false;
        }

        [HarmonyPrefix]
        [HarmonyPriority(Priority.High)]
        private static void Prefix(
            PawnRenderTree __instance,
            PawnDrawParms parms,
            ref List<PawnGraphicDrawRequest> __state)
        {
            __state = null;
            if (__instance == null
                || parms.pawn == null
                || parms.dead
                || parms.rotDrawMode != RotDrawMode.Fresh
                || parms.Statue
                || DrawRequestsField == null)
            {
                return;
            }

            // Ring scan owns its own single-side visual pipeline; yield immediately.
            if (AsfrRingVisualPipeline.HasActiveOccupantRender
                && ReferenceEquals(parms.pawn, AsfrRingVisualPipeline.ActiveRenderState.Occupant))
            {
                return;
            }

            string sealedMaterialDefName;
            if (TryGetFullSealedHumanMaterial(parms.pawn, out sealedMaterialDefName))
            {
                List<PawnGraphicDrawRequest> sealedOriginal =
                    DrawRequestsField.GetValue(__instance) as List<PawnGraphicDrawRequest>;
                if (sealedOriginal == null || sealedOriginal.Count == 0)
                {
                    return;
                }

                WorkingRequests.Clear();
                for (int i = 0; i < sealedOriginal.Count; i++)
                {
                    PawnGraphicDrawRequest req = sealedOriginal[i];
                    // Omit skin-ink tattoos on a fully carved solid statue so CutoutSkinOverlay
                    // ink never bleeds onto or protrudes outside the metal/stone surface.
                    if (req.node is PawnRenderNode_Tattoo)
                    {
                        continue;
                    }

                    AsfrReliefNodeKind kind = req.material != null
                        ? AsfrHumanReliefPipeline.ClassifyHumanAnatomyNode(req.node, req.material.mainTexture)
                        : AsfrReliefNodeKind.None;
                    if (kind == AsfrReliefNodeKind.None)
                    {
                        WorkingRequests.Add(req);
                        continue;
                    }

                    bool flipX = AsfrHumanReliefPipeline.IsMeshFlippedX(req.mesh);
                    Material sculptedMat = AsfrRenderMaterialPipeline.BuildSculptedHumanMaterial(
                        req.material,
                        sealedMaterialDefName,
                        kind,
                        flipX);
                    if (sculptedMat == null)
                    {
                        WorkingRequests.Add(req);
                        continue;
                    }

                    PawnGraphicDrawRequest replaced = new PawnGraphicDrawRequest(
                        req.node,
                        req.mesh,
                        sculptedMat);
                    replaced.preDrawnComputedMatrix = req.preDrawnComputedMatrix;
                    WorkingRequests.Add(replaced);
                }

                __state = sealedOriginal;
                DrawRequestsField.SetValue(__instance, WorkingRequests);
                return;
            }

            float progress;
            string materialDefName;
            if (!Hediff_AsfrSolidification.TryGetInProgressVisualOverlay(
                    parms.pawn,
                    out progress,
                    out materialDefName))
            {
                return;
            }

            List<PawnGraphicDrawRequest> original =
                DrawRequestsField.GetValue(__instance) as List<PawnGraphicDrawRequest>;
            if (original == null || original.Count == 0)
            {
                return;
            }

            Matrix4x4 invRoot = AsfrUnityCompat.IsValidTrs(parms.matrix)
                ? parms.matrix.inverse
                : Matrix4x4.identity;

            bool isAnimal = parms.pawn.RaceProps != null && !parms.pawn.RaceProps.Humanlike;
            AsfrVisualV3Config v3Config = AsfrVisualV3Pipeline.ActiveConfig;

            // P1 sole production path: lossless fine-grid D-R2 continuous frontier erosion.
            // Never uses 2x downsampling, median compression, or silent fallback to R2 blocks.
            if (AsfrVisualV3Pipeline.Enabled)
            {
                if (AsfrPlanDUnity.TryBuildPlanDOverlayRequests(
                        __instance,
                        parms,
                        original,
                        invRoot,
                        isAnimal,
                        progress,
                        materialDefName,
                        v3Config.AlphaMinInclusive8,
                        HumanBodyBottomTrim,
                        HumanHeadTopTrim,
                        WorkingRequests))
                {
                    __state = original;
                    DrawRequestsField.SetValue(__instance, WorkingRequests);
                }

                return;
            }

            AsfrPawnAnchor anchor = default(AsfrPawnAnchor);

            float visMinZ;
            float visMaxZ;
            if (anchor.Valid)
            {
                visMinZ = anchor.MinZ;
                visMaxZ = anchor.MaxZ;
            }
            else if (AsfrVisualV3Pipeline.Enabled)
            {
                // ComputePawnAnchor already executes the U01 fixed-trim fallback whenever any primary
                // subject (Body/Head/AnimalPart) raw mesh exists. Reaching here means no valid primary
                // subject exists at all (e.g., attachments-only or empty), so degrade cleanly without
                // letting attachments hijack the height anchor.
                return;
            }
            else
            {
                float pawnMinLocalZ = float.MaxValue;
                float pawnMaxLocalZ = float.MinValue;
                float bodyMinZ = float.MaxValue;
                float bodyMaxZ = float.MinValue;
                float headMinZ = float.MaxValue;
                float headMaxZ = float.MinValue;
                for (int i = 0; i < original.Count; i++)
                {
                    PawnGraphicDrawRequest req = original[i];
                    if (ShouldSkipNode(req.node))
                    {
                        continue;
                    }

                    float rMin;
                    float rMax;
                    if (TryGetLocalZRange(req.mesh, invRoot * req.preDrawnComputedMatrix, out rMin, out rMax))
                    {
                        if (rMin < pawnMinLocalZ) pawnMinLocalZ = rMin;
                        if (rMax > pawnMaxLocalZ) pawnMaxLocalZ = rMax;
                        if (req.node is PawnRenderNode_Body || req.node is PawnRenderNode_AnimalPart)
                        {
                            if (rMin < bodyMinZ) bodyMinZ = rMin;
                            if (rMax > bodyMaxZ) bodyMaxZ = rMax;
                        }
                        else if (req.node is PawnRenderNode_Head)
                        {
                            if (rMin < headMinZ) headMinZ = rMin;
                            if (rMax > headMaxZ) headMaxZ = rMax;
                        }
                    }
                }

                if (pawnMaxLocalZ <= pawnMinLocalZ + 0.0001f)
                {
                    return;
                }

                float rawSpan = pawnMaxLocalZ - pawnMinLocalZ;
                if (!isAnimal)
                {
                    visMinZ = bodyMaxZ > bodyMinZ
                        ? bodyMinZ + HumanBodyBottomTrim * (bodyMaxZ - bodyMinZ)
                        : pawnMinLocalZ + 0.24f * rawSpan;
                    visMaxZ = headMaxZ > headMinZ
                        ? headMinZ + HumanHeadTopTrim * (headMaxZ - headMinZ)
                        : pawnMaxLocalZ - 0.26f * rawSpan;
                }
                else
                {
                    visMinZ = pawnMinLocalZ + 0.16f * rawSpan;
                    visMaxZ = pawnMaxLocalZ - 0.16f * rawSpan;
                }

                if (visMaxZ <= visMinZ + 0.01f)
                {
                    visMinZ = pawnMinLocalZ;
                    visMaxZ = pawnMaxLocalZ;
                }

                anchor = new AsfrPawnAnchor
                {
                    Valid = true,
                    UsedAlphaBounds = false,
                    MinZ = visMinZ,
                    MaxZ = visMaxZ,
                    CenterX = 0f
                };
            }

            int pawnSeed = AsfrVisualV3Math.ComputeStablePawnSeed(
                parms.pawn.thingIDNumber,
                parms.pawn.def != null ? parms.pawn.def.defName : null);
            float boundaryLocalZ = visMinZ + progress * (visMaxZ - visMinZ);
            WorkingRequests.Clear();

            for (int i = 0; i < original.Count; i++)
            {
                PawnGraphicDrawRequest req = original[i];
                if (req.material == null || ShouldSkipNode(req.node))
                {
                    WorkingRequests.Add(req);
                    continue;
                }

                AsfrReliefNodeKind humanKind = AsfrReliefNodeKind.None;
                if (!isAnimal)
                {
                    humanKind = AsfrHumanReliefPipeline.ClassifyHumanAnatomyNode(
                        req.node,
                        req.material.mainTexture);
                    if (humanKind == AsfrReliefNodeKind.None)
                    {
                        WorkingRequests.Add(req);
                        continue;
                    }
                }

                Matrix4x4 localMatrix = invRoot * req.preDrawnComputedMatrix;
                bool handledByV3 = false;
                bool fullCovered = false;
                Mesh overlayMesh = null;

                if (AsfrVisualV3Pipeline.Enabled && AsfrUnityCompat.IsValidTrs(req.preDrawnComputedMatrix))
                {
                    AsfrNodeCoverageState covState;
                    Mesh v3Mesh;
                    if (AsfrVisualV3Pipeline.TryResolveOverlayMesh(
                            req.mesh,
                            req.material,
                            localMatrix,
                            anchor,
                            progress,
                            pawnSeed,
                            v3Config,
                            out covState,
                            out v3Mesh))
                    {
                        handledByV3 = true;
                        if (covState == AsfrNodeCoverageState.Empty)
                        {
                            WorkingRequests.Add(req);
                            continue;
                        }

                        if (covState == AsfrNodeCoverageState.Full)
                        {
                            fullCovered = true;
                            overlayMesh = req.mesh;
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
                    float rMin;
                    float rMax;
                    if (!TryGetLocalZRange(req.mesh, localMatrix, out rMin, out rMax))
                    {
                        WorkingRequests.Add(req);
                        continue;
                    }

                    float fraction = (boundaryLocalZ - rMin) / Math.Max(0.00001f, rMax - rMin);
                    if (fraction <= 0f)
                    {
                        WorkingRequests.Add(req);
                        continue;
                    }

                    fullCovered = fraction >= 1f;
                    overlayMesh = req.mesh;
                    if (!fullCovered)
                    {
                        int step = Mathf.FloorToInt(Mathf.Clamp01(fraction) * AsfrRingMeshCache.QuantizedSteps);
                        if (step <= 0)
                        {
                            WorkingRequests.Add(req);
                            continue;
                        }

                        if (step >= AsfrRingMeshCache.QuantizedSteps)
                        {
                            fullCovered = true;
                            overlayMesh = req.mesh;
                        }
                        else
                        {
                            overlayMesh = AsfrRingMeshCache.GetCroppedFraction(req.mesh, step);
                            if (overlayMesh == null)
                            {
                                WorkingRequests.Add(req);
                                continue;
                            }
                        }
                    }
                }

                Material overlayMaterial = !isAnimal && AsfrHumanReliefPipeline.UnifiedHumanReliefEnabled
                    ? AsfrRenderMaterialPipeline.BuildSculptedHumanMaterial(
                        req.material,
                        materialDefName,
                        humanKind,
                        AsfrHumanReliefPipeline.IsMeshFlippedX(req.mesh))
                    : AsfrRenderMaterialPipeline.BuildProgressOverlayMaterial(
                        req.material,
                        materialDefName,
                        isAnimal);
                if (overlayMaterial == null)
                {
                    WorkingRequests.Add(req);
                    continue;
                }

                if (fullCovered)
                {
                    PawnGraphicDrawRequest replaced = new PawnGraphicDrawRequest(
                        req.node,
                        overlayMesh,
                        overlayMaterial);
                    replaced.preDrawnComputedMatrix = req.preDrawnComputedMatrix;
                    WorkingRequests.Add(replaced);
                }
                else
                {
                    WorkingRequests.Add(req);
                    PawnGraphicDrawRequest overlay = new PawnGraphicDrawRequest(
                        req.node,
                        overlayMesh,
                        overlayMaterial);
                    Matrix4x4 lifted = req.preDrawnComputedMatrix;
                    lifted.m13 += 0.0008f;
                    overlay.preDrawnComputedMatrix = lifted;
                    WorkingRequests.Add(overlay);
                }
            }

            __state = original;
            DrawRequestsField.SetValue(__instance, WorkingRequests);
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(
            PawnRenderTree __instance,
            List<PawnGraphicDrawRequest> __state)
        {
            Restore(__instance, __state);
        }

        [HarmonyFinalizer]
        [HarmonyPriority(Priority.Low)]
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

        private static bool ShouldSkipNode(PawnRenderNode node)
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

        private static bool TryGetLocalZRange(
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
}
