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
                    out materialDefName))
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

        [HarmonyPrefix]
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

            bool isAnimal = parms.pawn.RaceProps != null && !parms.pawn.RaceProps.Humanlike;
            float rawSpan = pawnMaxLocalZ - pawnMinLocalZ;
            float visMinZ;
            float visMaxZ;
            if (!isAnimal)
            {
                // RimWorld humanlike body/head quads are 1.5x1.5 with transparent padding;
                // trim bottom/top padding so 0%..100% maps cleanly from visible feet to crown.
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

                float rMin;
                float rMax;
                if (!TryGetLocalZRange(req.mesh, invRoot * req.preDrawnComputedMatrix, out rMin, out rMax))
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

                Material overlayMaterial = AsfrRenderMaterialPipeline.BuildProgressOverlayMaterial(
                    req.material,
                    materialDefName,
                    isAnimal);
                if (overlayMaterial == null)
                {
                    WorkingRequests.Add(req);
                    continue;
                }

                bool fullCovered = fraction >= 1f;
                Mesh overlayMesh = req.mesh;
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
