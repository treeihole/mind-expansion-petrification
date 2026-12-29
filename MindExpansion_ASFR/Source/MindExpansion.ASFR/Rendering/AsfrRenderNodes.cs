using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Material overlay for the pawn body. It reuses the pawn's own body
    /// sprites, recolours them from the active AsfrMaterialDef, applies a
    /// cached procedural CutoutComplex pattern mask, and crops the body mesh
    /// upward with severity. No texture, mesh or material is created per frame;
    /// the cropped body meshes are cached by base mesh.
    /// </summary>
    public class AsfrRenderNode_Body : PawnRenderNode_Body
    {
        public AsfrRenderNode_Body(
            Pawn pawn,
            PawnRenderNodeProperties props,
            PawnRenderTree tree)
            : base(pawn, props, tree)
        {
        }

        public override Graphic GraphicFor(Pawn pawn)
        {
            Graphic graphic = base.GraphicFor(pawn);
            AsfrRenderMaterialPipeline.PrewarmGraphic(this, graphic);
            return graphic;
        }

        public override Color ColorFor(Pawn pawn)
        {
            Hediff_AsfrSolidification solid = hediff as Hediff_AsfrSolidification;
            AsfrMaterialDef material = solid != null ? solid.MaterialDef : null;
            if (material != null)
            {
                return AsfrRenderColor.Resolve(material);
            }

            return base.ColorFor(pawn);
        }

        public override Mesh GetMesh(PawnDrawParms parms)
        {
            Mesh baseMesh = base.GetMesh(parms);
            if (baseMesh == null)
            {
                return null;
            }

            Hediff_AsfrSolidification solid = hediff as Hediff_AsfrSolidification;
            if (solid == null)
            {
                return baseMesh;
            }

            int stage = Mathf.Clamp(solid.CurStageIndex, 0, 3);
            int percent = CoveragePercentForStage(stage);
            return percent >= 100
                ? baseMesh
                : AsfrRenderMeshCache.GetCropped(baseMesh, percent);
        }

        protected override void EnsureMeshesInitialized()
        {
            base.EnsureMeshesInitialized();
            if (meshSet != null)
            {
                AsfrRenderMeshCache.Prewarm(meshSet);
            }
        }

        internal static int CoveragePercentForStage(int stage)
        {
            if (stage <= 0)
            {
                return 35;
            }

            if (stage == 1)
            {
                return 65;
            }

            return 100;
        }
    }

    public class AsfrRenderNodeWorker_Body : PawnRenderNodeWorker_Body
    {
        public override bool CanDrawNow(PawnRenderNode node, PawnDrawParms parms)
        {
            if (node == null
                || parms.pawn == null
                || parms.dead
                || parms.rotDrawMode != RotDrawMode.Fresh
                || !base.CanDrawNow(node, parms))
            {
                return false;
            }

            if (AsfrHumanReliefPipeline.UnifiedHumanReliefEnabled)
            {
                return false;
            }

            Hediff_AsfrSolidification solid = node.hediff as Hediff_AsfrSolidification;
            return solid != null && solid.IsEligiblePawn && solid.IsFullySealed;
        }

        protected override Material GetMaterial(PawnRenderNode node, PawnDrawParms parms)
        {
            Material baseMaterial = base.GetMaterial(node, parms);
            return AsfrRenderMaterialPipeline.BuildOverlayMaterial(node, baseMaterial);
        }

        public override float LayerFor(PawnRenderNode node, PawnDrawParms parms)
        {
            if (parms.facing == Rot4.North)
            {
                return 89f;
            }

            return base.LayerFor(node, parms);
        }

        public override MaterialPropertyBlock GetMaterialPropertyBlock(
            PawnRenderNode node,
            Material material,
            PawnDrawParms parms)
        {
            MaterialPropertyBlock block = base.GetMaterialPropertyBlock(node, material, parms);
            return AsfrRenderMaterialPipeline.ApplyOverlayColors(node, block, parms);
        }
    }

    /// <summary>
    /// Animal counterpart to the humanlike body overlay. PawnRenderNode_AnimalPart
    /// keeps the original race's current life-stage, gender and alternate/variant
    /// GraphicFor result; ASFR only supplies the cached material pattern mask and
    /// the same progressive mesh crop used by the humanlike overlay.
    /// </summary>
    public class AsfrRenderNode_AnimalPart : PawnRenderNode_AnimalPart
    {
        private Graphic cachedAnimalGraphic;

        public AsfrRenderNode_AnimalPart(
            Pawn pawn,
            PawnRenderNodeProperties props,
            PawnRenderTree tree)
            : base(pawn, props, tree)
        {
        }

        public override Graphic GraphicFor(Pawn pawn)
        {
            Graphic g = base.GraphicFor(pawn);
            cachedAnimalGraphic = g;
            AsfrAnimalVisualPipeline.PrewarmGraphic(g);
            AsfrRenderMaterialPipeline.PrewarmGraphic(this, g);
            return g;
        }

        public override Mesh GetMesh(PawnDrawParms parms)
        {
            Mesh baseMesh = base.GetMesh(parms);
            if (baseMesh == null)
            {
                return null;
            }

            Hediff_AsfrSolidification solid = hediff as Hediff_AsfrSolidification;
            if (solid == null)
            {
                return baseMesh;
            }

            return AsfrAnimalVisualPipeline.GetAnimalMesh(baseMesh, cachedAnimalGraphic ?? PrimaryGraphic, parms.facing, solid);
        }

        protected override void EnsureMeshesInitialized()
        {
            base.EnsureMeshesInitialized();
            if (meshSet != null)
            {
                AsfrRenderMeshCache.Prewarm(meshSet);
                AsfrAnimalVisualPipeline.PrewarmMeshes(meshSet, cachedAnimalGraphic ?? PrimaryGraphic);
            }
        }
    }

    public class AsfrRenderNodeWorker_AnimalPart : PawnRenderNodeWorker
    {
        public override bool CanDrawNow(PawnRenderNode node, PawnDrawParms parms)
        {
            if (node == null
                || parms.pawn == null
                || parms.dead
                || parms.rotDrawMode != RotDrawMode.Fresh
                || parms.pawn.RaceProps == null
                || parms.pawn.RaceProps.Humanlike
                || !base.CanDrawNow(node, parms))
            {
                return false;
            }

            Hediff_AsfrSolidification solid = node.hediff as Hediff_AsfrSolidification;
            return solid != null && solid.IsEligiblePawn && solid.IsFullySealed;
        }

        protected override Material GetMaterial(PawnRenderNode node, PawnDrawParms parms)
        {
            Material baseMaterial = base.GetMaterial(node, parms);
            return AsfrRenderMaterialPipeline.BuildOverlayMaterial(node, baseMaterial);
        }

        public override MaterialPropertyBlock GetMaterialPropertyBlock(
            PawnRenderNode node,
            Material material,
            PawnDrawParms parms)
        {
            MaterialPropertyBlock block = base.GetMaterialPropertyBlock(node, material, parms);
            return AsfrRenderMaterialPipeline.ApplyOverlayColors(node, block, parms);
        }
    }

    public class AsfrRenderNode_Head : PawnRenderNode_Head
    {
        public AsfrRenderNode_Head(
            Pawn pawn,
            PawnRenderNodeProperties props,
            PawnRenderTree tree)
            : base(pawn, props, tree)
        {
        }

        public override Graphic GraphicFor(Pawn pawn)
        {
            Graphic graphic = base.GraphicFor(pawn);
            AsfrRenderMaterialPipeline.PrewarmGraphic(this, graphic);
            return graphic;
        }

        public override Color ColorFor(Pawn pawn)
        {
            Hediff_AsfrSolidification solid = hediff as Hediff_AsfrSolidification;
            AsfrMaterialDef material = solid != null ? solid.MaterialDef : null;
            if (material != null)
            {
                return AsfrRenderColor.Resolve(material);
            }

            return base.ColorFor(pawn);
        }
    }

    public class AsfrRenderNodeWorker_Head : PawnRenderNodeWorker_Head
    {
        public override bool CanDrawNow(PawnRenderNode node, PawnDrawParms parms)
        {
            if (AsfrHumanReliefPipeline.UnifiedHumanReliefEnabled)
            {
                return false;
            }

            if (node == null
                || parms.pawn == null
                || parms.dead
                || parms.rotDrawMode != RotDrawMode.Fresh
                || !base.CanDrawNow(node, parms))
            {
                return false;
            }

            Hediff_AsfrSolidification solid = node.hediff as Hediff_AsfrSolidification;
            return solid != null && solid.IsEligiblePawn && solid.IsFullySealed;
        }

        protected override Material GetMaterial(PawnRenderNode node, PawnDrawParms parms)
        {
            Material baseMaterial = base.GetMaterial(node, parms);
            return AsfrRenderMaterialPipeline.BuildOverlayMaterial(node, baseMaterial);
        }

        public override MaterialPropertyBlock GetMaterialPropertyBlock(
            PawnRenderNode node,
            Material material,
            PawnDrawParms parms)
        {
            MaterialPropertyBlock block = base.GetMaterialPropertyBlock(node, material, parms);
            return AsfrRenderMaterialPipeline.ApplyOverlayColors(node, block, parms, 1f);
        }
    }

    public class AsfrRenderNode_Beard : PawnRenderNode_Beard
    {
        public AsfrRenderNode_Beard(
            Pawn pawn,
            PawnRenderNodeProperties props,
            PawnRenderTree tree)
            : base(pawn, props, tree)
        {
        }

        public override Graphic GraphicFor(Pawn pawn)
        {
            Graphic graphic = base.GraphicFor(pawn);
            AsfrRenderMaterialPipeline.PrewarmGraphic(this, graphic);
            return graphic;
        }

        public override Color ColorFor(Pawn pawn)
        {
            Hediff_AsfrSolidification solid = hediff as Hediff_AsfrSolidification;
            AsfrMaterialDef material = solid != null ? solid.MaterialDef : null;
            if (material != null)
            {
                return AsfrRenderColor.Resolve(material);
            }

            return base.ColorFor(pawn);
        }
    }

    public class AsfrRenderNodeWorker_Beard : PawnRenderNodeWorker_Beard
    {
        public override bool CanDrawNow(PawnRenderNode node, PawnDrawParms parms)
        {
            if (AsfrHumanReliefPipeline.UnifiedHumanReliefEnabled)
            {
                return false;
            }

            if (node == null
                || parms.pawn == null
                || parms.dead
                || parms.rotDrawMode != RotDrawMode.Fresh
                || !base.CanDrawNow(node, parms))
            {
                return false;
            }

            Hediff_AsfrSolidification solid = node.hediff as Hediff_AsfrSolidification;
            return solid != null && solid.IsEligiblePawn && solid.IsFullySealed;
        }

        protected override Material GetMaterial(PawnRenderNode node, PawnDrawParms parms)
        {
            Material baseMaterial = base.GetMaterial(node, parms);
            return AsfrRenderMaterialPipeline.BuildOverlayMaterial(node, baseMaterial);
        }

        public override MaterialPropertyBlock GetMaterialPropertyBlock(
            PawnRenderNode node,
            Material material,
            PawnDrawParms parms)
        {
            MaterialPropertyBlock block = base.GetMaterialPropertyBlock(node, material, parms);
            return AsfrRenderMaterialPipeline.ApplyOverlayColors(node, block, parms, 0.90f);
        }
    }

    public class AsfrRenderNode_Hair : PawnRenderNode_Hair
    {
        public AsfrRenderNode_Hair(
            Pawn pawn,
            PawnRenderNodeProperties props,
            PawnRenderTree tree)
            : base(pawn, props, tree)
        {
        }

        public override Graphic GraphicFor(Pawn pawn)
        {
            Graphic graphic = base.GraphicFor(pawn);
            AsfrRenderMaterialPipeline.PrewarmGraphic(this, graphic);
            return graphic;
        }

        public override Color ColorFor(Pawn pawn)
        {
            Hediff_AsfrSolidification solid = hediff as Hediff_AsfrSolidification;
            AsfrMaterialDef material = solid != null ? solid.MaterialDef : null;
            if (material != null)
            {
                return AsfrRenderColor.Resolve(material);
            }

            return base.ColorFor(pawn);
        }
    }

    public class AsfrRenderNodeWorker_Hair : PawnRenderNodeWorker_FlipWhenCrawling
    {
        public override bool CanDrawNow(PawnRenderNode node, PawnDrawParms parms)
        {
            if (AsfrHumanReliefPipeline.UnifiedHumanReliefEnabled)
            {
                return false;
            }

            if (node == null
                || parms.pawn == null
                || parms.dead
                || parms.rotDrawMode != RotDrawMode.Fresh
                || !base.CanDrawNow(node, parms))
            {
                return false;
            }

            Hediff_AsfrSolidification solid = node.hediff as Hediff_AsfrSolidification;
            return solid != null && solid.IsEligiblePawn && solid.IsFullySealed;
        }

        public override float LayerFor(PawnRenderNode node, PawnDrawParms parms)
        {
            if (parms.facing == Rot4.North)
            {
                return 90f;
            }

            return base.LayerFor(node, parms);
        }

        protected override Material GetMaterial(PawnRenderNode node, PawnDrawParms parms)
        {
            Material baseMaterial = base.GetMaterial(node, parms);
            return AsfrRenderMaterialPipeline.BuildOverlayMaterial(node, baseMaterial);
        }

        public override MaterialPropertyBlock GetMaterialPropertyBlock(
            PawnRenderNode node,
            Material material,
            PawnDrawParms parms)
        {
            MaterialPropertyBlock block = base.GetMaterialPropertyBlock(node, material, parms);
            return AsfrRenderMaterialPipeline.ApplyOverlayColors(node, block, parms, 0.92f);
        }
    }

    public class AsfrRenderNode_Pedestal : PawnRenderNode
    {
        public AsfrRenderNode_Pedestal(
            Pawn pawn,
            PawnRenderNodeProperties props,
            PawnRenderTree tree)
            : base(pawn, props, tree)
        {
        }

        public override GraphicMeshSet MeshSetFor(Pawn pawn)
        {
            return MeshPool.GetMeshSetForSize(1.75f, 0.96f);
        }

        public override Color ColorFor(Pawn pawn)
        {
            return Color.white;
        }

        public override Graphic GraphicFor(Pawn pawn)
        {
            Hediff_AsfrSolidification solid = hediff as Hediff_AsfrSolidification;
            AsfrMaterialDef material = solid != null ? solid.MaterialDef : null;
            return material != null
                ? AsfrProceduralTextures.GetPedestalGraphic(material)
                : null;
        }
    }

    public class AsfrRenderNodeWorker_Pedestal : PawnRenderNodeWorker
    {
        public override bool CanDrawNow(PawnRenderNode node, PawnDrawParms parms)
        {
            if (node == null
                || parms.pawn == null
                || parms.dead
                || parms.rotDrawMode != RotDrawMode.Fresh
                || parms.flags.FlagSet(PawnRenderFlags.Portrait)
                || parms.bed != null
                || Thing_AsfrLivingStatue.IsPawnMaterialized(parms.pawn)
                || parms.pawn.ParentHolder is Thing_AsfrLivingStatue
                || Building_AsfrDisplayStand.IsPawnDisplayedOnStand(parms.pawn)
                || Thing_AsfrLivingStatue.IsPawnOnDisplayStand(parms.pawn)
                || !base.CanDrawNow(node, parms))
            {
                return false;
            }

            Hediff_AsfrSolidification solid = node.hediff as Hediff_AsfrSolidification;
            return solid != null && solid.IsEligiblePawn && solid.IsFullySealed;
        }

        protected override Material GetMaterial(PawnRenderNode node, PawnDrawParms parms)
        {
            AsfrMaterialDef material = ResolveMaterial(node);
            return material != null
                ? AsfrProceduralTextures.GetPedestalMaterial(material)
                : null;
        }

        public override Quaternion RotationFor(PawnRenderNode node, PawnDrawParms parms)
        {
            Quaternion rotation = base.RotationFor(node, parms);
            if (parms.posture != PawnPosture.Standing && AsfrUnityCompat.IsValidTrs(parms.matrix))
            {
                return Quaternion.Inverse(parms.matrix.rotation) * rotation;
            }

            return rotation;
        }

        public override Vector3 OffsetFor(PawnRenderNode node, PawnDrawParms parms, out Vector3 pivot)
        {
            Vector3 offset = base.OffsetFor(node, parms, out pivot);
            if (parms.posture == PawnPosture.Standing)
            {
                offset.z -= 0.36f;
            }
            else if (AsfrUnityCompat.IsValidTrs(parms.matrix))
            {
                offset += Quaternion.Inverse(parms.matrix.rotation)
                    * new Vector3(0f, 0f, -0.06f);
            }
            else
            {
                offset.z -= 0.06f;
            }

            return offset;
        }

        public override Vector3 ScaleFor(PawnRenderNode node, PawnDrawParms parms)
        {
            Vector3 scale = base.ScaleFor(node, parms);
            if (parms.posture == PawnPosture.Standing)
            {
                float height = ResolvePedestalHeight(node);
                scale.x *= 1.00f;
                scale.z *= Mathf.Clamp(height / 0.18f, 0.8f, 1.5f);
            }
            else
            {
                scale.x *= 1.18f;
                scale.z *= 1.05f;
            }

            return scale;
        }

        private static AsfrMaterialDef ResolveMaterial(PawnRenderNode node)
        {
            Hediff_AsfrSolidification solid = AsfrRenderMaterialPipeline.GetSolid(node);
            return solid != null ? solid.MaterialDef : null;
        }

        private static float ResolvePedestalHeight(PawnRenderNode node)
        {
            AsfrMaterialDef material = ResolveMaterial(node);
            float height = material != null ? material.pedestalHeight : 0.18f;
            return Mathf.Clamp(height, 0.10f, 0.35f);
        }
    }

    public class AsfrRenderNode_GlassesGlint : PawnRenderNode
    {
        public AsfrRenderNode_GlassesGlint(
            Pawn pawn,
            PawnRenderNodeProperties props,
            PawnRenderTree tree)
            : base(pawn, props, tree)
        {
        }

        public override GraphicMeshSet MeshSetFor(Pawn pawn)
        {
            return MeshPool.GetMeshSetForSize(0.60f, 0.60f);
        }

        public override Color ColorFor(Pawn pawn)
        {
            Hediff_AsfrSolidification solid = hediff as Hediff_AsfrSolidification;
            AsfrMaterialDef material = solid != null ? solid.MaterialDef : null;
            return AsfrProceduralTextures.ResolveGlassesTint(material);
        }

        public override Graphic GraphicFor(Pawn pawn)
        {
            Hediff_AsfrSolidification solid = hediff as Hediff_AsfrSolidification;
            AsfrMaterialDef material = solid != null ? solid.MaterialDef : null;
            return material != null
                ? AsfrProceduralTextures.GetGlassesGraphic(material, true)
                : null;
        }

        public override bool FlipGraphic(PawnDrawParms parms)
        {
            return parms.facing == Rot4.West;
        }
    }

    public class AsfrRenderNodeWorker_GlassesGlint : PawnRenderNodeWorker
    {
        private static readonly string[] EyewearKeywords =
        {
            "Glass",
            "Goggle",
            "Spectacle",
            "Monocle",
            "Visor",
            "Eyewear",
            "Sunglass",
            "Shades"
        };

        public override bool CanDrawNow(PawnRenderNode node, PawnDrawParms parms)
        {
            if (node == null
                || parms.pawn == null
                || parms.dead
                || parms.rotDrawMode != RotDrawMode.Fresh
                || parms.facing == Rot4.North
                || !base.CanDrawNow(node, parms))
            {
                return false;
            }

            Pawn pawn = parms.pawn;
            if (pawn.health == null
                || pawn.health.hediffSet == null
                || !pawn.health.hediffSet.HasHead)
            {
                return false;
            }

            Hediff_AsfrSolidification solid = node.hediff as Hediff_AsfrSolidification;
            if (solid == null || !solid.IsEligiblePawn || solid.CurStageIndex < 2)
            {
                return false;
            }

            return HasEyewear(pawn);
        }

        protected override Material GetMaterial(PawnRenderNode node, PawnDrawParms parms)
        {
            Hediff_AsfrSolidification solid = AsfrRenderMaterialPipeline.GetSolid(node);
            AsfrMaterialDef material = solid != null ? solid.MaterialDef : null;
            return material != null
                ? AsfrProceduralTextures.GetGlassesMaterial(
                    material,
                    parms.facing == Rot4.South)
                : null;
        }

        public override Vector3 OffsetFor(PawnRenderNode node, PawnDrawParms parms, out Vector3 pivot)
        {
            Vector3 offset = base.OffsetFor(node, parms, out pivot);
            if (parms.facing == Rot4.South)
            {
                offset.z -= 0.02f;
            }
            else if (parms.facing == Rot4.East)
            {
                offset.x += 0.11f;
                offset.z -= 0.02f;
            }
            else if (parms.facing == Rot4.West)
            {
                offset.x -= 0.11f;
                offset.z -= 0.02f;
            }

            return offset;
        }

        internal static bool HasEyewear(Pawn pawn)
        {
            if (pawn == null || pawn.apparel == null)
            {
                return false;
            }

            List<Apparel> wornApparel = pawn.apparel.WornApparel;
            if (wornApparel == null)
            {
                return false;
            }

            for (int i = 0; i < wornApparel.Count; i++)
            {
                Apparel apparel = wornApparel[i];
                if (apparel == null || apparel.def == null || apparel.def.apparel == null)
                {
                    continue;
                }

                string defName = apparel.def.defName ?? string.Empty;
                if (apparel.def.apparel.layers != null
                    && ApparelLayerDefOf.EyeCover != null
                    && apparel.def.apparel.layers.Contains(ApparelLayerDefOf.EyeCover)
                    && defName.IndexOf("Blindfold", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return true;
                }

                if (apparel.def.apparel.bodyPartGroups != null
                    && BodyPartGroupDefOf.Eyes != null
                    && apparel.def.apparel.bodyPartGroups.Contains(BodyPartGroupDefOf.Eyes)
                    && ContainsEyewearKeyword(defName, apparel.def.label))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsEyewearKeyword(string defName, string label)
        {
            for (int i = 0; i < EyewearKeywords.Length; i++)
            {
                string keyword = EyewearKeywords[i];
                if ((!string.IsNullOrEmpty(defName)
                        && defName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    || (!string.IsNullOrEmpty(label)
                        && label.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal static class AsfrRenderMaterialPipeline
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<Material, Dictionary<string, Material>> OverlayMaterials =
            new Dictionary<Material, Dictionary<string, Material>>();

        internal static Hediff_AsfrSolidification GetSolid(PawnRenderNode node)
        {
            return node != null ? node.hediff as Hediff_AsfrSolidification : null;
        }

        internal static void PrewarmGraphic(PawnRenderNode node, Graphic graphic)
        {
            if (graphic == null)
            {
                return;
            }

            IReadOnlyList<AsfrMaterialDef> defs = DefDatabase<AsfrMaterialDef>.AllDefsListForReading;
            if (defs == null || defs.Count == 0)
            {
                return;
            }

            foreach (Rot4 rot in Rot4.AllRotations)
            {
                Material baseMat = graphic.MatAt(rot);
                if (baseMat == null)
                {
                    continue;
                }

                for (int i = 0; i < defs.Count; i++)
                {
                    AsfrMaterialDef def = defs[i];
                    if (def == null)
                    {
                        continue;
                    }

                    bool animalNode = node is AsfrRenderNode_AnimalPart;
                    PrewarmSingleOverlay(baseMat, def, false);
                    if (animalNode)
                    {
                        PrewarmSingleOverlay(baseMat, def, true);
                    }
                }
            }
        }

        private static void PrewarmSingleOverlay(Material baseMat, AsfrMaterialDef def, bool useSculptedAnimalTex)
        {
            string key = OverlayCacheKey(def, useSculptedAnimalTex) + FormatTextureTransformKeySuffix(baseMat);
            Material existing;
            lock (Gate)
            {
                if (TryGetOverlayLocked(baseMat, key, out existing) && existing != null)
                {
                    return;
                }
            }

            Material created = CreateOverlayMaterial(baseMat, def, useSculptedAnimalTex);
            if (created == null)
            {
                return;
            }

            lock (Gate)
            {
                Dictionary<string, Material> byKey;
                if (!OverlayMaterials.TryGetValue(baseMat, out byKey) || byKey == null)
                {
                    byKey = new Dictionary<string, Material>();
                    OverlayMaterials[baseMat] = byKey;
                }

                byKey[key] = created;
            }
        }

        private static string OverlayCacheKey(AsfrMaterialDef def, bool useSculptedAnimalTex)
        {
            string baseKey = AsfrProceduralTextures.MaterialKey(def);
            return useSculptedAnimalTex ? baseKey + "#sculpt" : baseKey;
        }

        internal static Material BuildOverlayMaterial(PawnRenderNode node, Material baseMaterial)
        {
            if (baseMaterial == null)
            {
                return baseMaterial;
            }

            Hediff_AsfrSolidification solid = GetSolid(node);
            AsfrMaterialDef material = solid != null ? solid.MaterialDef : null;
            if (material == null)
            {
                return baseMaterial;
            }

            bool useSculpted = node is AsfrRenderNode_AnimalPart
                && AsfrAnimalVisualPipeline.ActiveMode == AsfrAnimalVisualMode.SculptedMaterialC;
            string key = OverlayCacheKey(material, useSculpted) + FormatTextureTransformKeySuffix(baseMaterial);
            Material cached;
            lock (Gate)
            {
                if (TryGetOverlayLocked(baseMaterial, key, out cached) && cached != null)
                {
                    return cached;
                }
            }

            if (!UnityData.IsInMainThread)
            {
                return baseMaterial;
            }

            if (baseMaterial.mainTexture == null || ShaderDatabase.CutoutComplex == null)
            {
                return baseMaterial;
            }

            Material created = CreateOverlayMaterial(baseMaterial, material, useSculpted);
            if (created == null)
            {
                return baseMaterial;
            }

            lock (Gate)
            {
                Dictionary<string, Material> byKey;
                if (!OverlayMaterials.TryGetValue(baseMaterial, out byKey) || byKey == null)
                {
                    byKey = new Dictionary<string, Material>();
                    OverlayMaterials[baseMaterial] = byKey;
                }

                Material existing;
                if (byKey.TryGetValue(key, out existing) && existing != null)
                {
                    return existing;
                }

                byKey[key] = created;
                return created;
            }
        }

        private static bool TryGetOverlayLocked(
            Material baseMaterial,
            string key,
            out Material material)
        {
            material = null;
            Dictionary<string, Material> byKey;
            if (!OverlayMaterials.TryGetValue(baseMaterial, out byKey) || byKey == null)
            {
                return false;
            }

            return byKey.TryGetValue(key, out material) && material != null;
        }

        private static Material CreateOverlayMaterial(Material baseMaterial, AsfrMaterialDef material, bool useSculptedAnimalTex)
        {
            if (baseMaterial == null
                || material == null
                || ShaderDatabase.CutoutComplex == null)
            {
                return null;
            }

            Texture mainTexture = useSculptedAnimalTex
                ? AsfrAnimalVisualPipeline.GetSculptedMainTexture(baseMaterial.mainTexture)
                : baseMaterial.mainTexture;
            if (mainTexture == null)
            {
                return null;
            }

            Texture2D mask = AsfrProceduralTextures.GetPatternMask(material);
            if (mask == null)
            {
                return null;
            }

            Color primary;
            Color secondary;
            AsfrProceduralTextures.ResolvePalette(material, out primary, out secondary);
            Material pooled = MaterialPool.MatFrom(new MaterialRequest
            {
                mainTex = mainTexture,
                shader = ShaderDatabase.CutoutComplex,
                maskTex = mask,
                color = primary,
                colorTwo = secondary
            });
            return ApplyBaseTextureTransformIsolated(baseMaterial, pooled);
        }

        private static string FormatTextureTransformKeySuffix(Material baseMaterial)
        {
            if (baseMaterial == null)
            {
                return string.Empty;
            }

            Vector2 scale = baseMaterial.mainTextureScale;
            Vector2 offset = baseMaterial.mainTextureOffset;
            if (Mathf.Abs(scale.x - 1f) <= 1e-5f
                && Mathf.Abs(scale.y - 1f) <= 1e-5f
                && Mathf.Abs(offset.x) <= 1e-5f
                && Mathf.Abs(offset.y) <= 1e-5f)
            {
                return string.Empty;
            }

            return "#st:" + Mathf.RoundToInt(scale.x * 4096f)
                + "," + Mathf.RoundToInt(scale.y * 4096f)
                + "," + Mathf.RoundToInt(offset.x * 4096f)
                + "," + Mathf.RoundToInt(offset.y * 4096f);
        }

        /// <summary>
        /// Preserves baseMaterial mainTextureScale/Offset across partial, full-replacement, and
        /// full-sealed overlays without mutating shared MaterialPool instances. Identity transforms
        /// return the MaterialPool entry directly (zero extra allocation, full U01 pool isolation).
        /// </summary>
        private static Material ApplyBaseTextureTransformIsolated(Material baseMaterial, Material pooled)
        {
            if (baseMaterial == null || pooled == null)
            {
                return pooled;
            }

            Vector2 scale = baseMaterial.mainTextureScale;
            Vector2 offset = baseMaterial.mainTextureOffset;
            if (Mathf.Abs(scale.x - 1f) <= 1e-5f
                && Mathf.Abs(scale.y - 1f) <= 1e-5f
                && Mathf.Abs(offset.x) <= 1e-5f
                && Mathf.Abs(offset.y) <= 1e-5f)
            {
                return pooled;
            }

            if (float.IsNaN(scale.x) || float.IsInfinity(scale.x)
                || float.IsNaN(scale.y) || float.IsInfinity(scale.y)
                || float.IsNaN(offset.x) || float.IsInfinity(offset.x)
                || float.IsNaN(offset.y) || float.IsInfinity(offset.y))
            {
                return pooled;
            }

            Material isolated = new Material(pooled)
            {
                name = pooled.name + "_ASFR_ST",
                mainTextureScale = scale,
                mainTextureOffset = offset
            };
            AsfrUnityCompat.MarkHideAndDontSave(isolated);
            return isolated;
        }

        /// <summary>
        /// R7 38-2 ring scan preview: same cached CutoutComplex material recipe as a
        /// fully solidified pawn, selected from the frozen request material string.
        /// This is a render-only overlay for an original, unmodified Pawn; it never
        /// creates or edits a Hediff and never allocates per frame (cache miss only,
        /// main thread only). Returns null so callers can skip an unavailable overlay
        /// safely instead of painting with an unrelated base material.
        /// </summary>
        internal static Material BuildRingOverlayMaterial(Material baseMaterial, string materialDefName)
        {
            return BuildProgressOverlayMaterial(baseMaterial, materialDefName, false);
        }

        internal static Material BuildSculptedHumanMaterial(
            Material baseMaterial,
            string materialDefName,
            AsfrReliefNodeKind kind,
            bool flipX)
        {
            if (baseMaterial == null
                || string.IsNullOrEmpty(materialDefName)
                || kind == AsfrReliefNodeKind.None)
            {
                return null;
            }

            AsfrMaterialDef material = DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(materialDefName);
            if (material == null)
            {
                return null;
            }

            string key = AsfrProceduralTextures.MaterialKey(material)
                + "#relief:" + (int)kind
                + (flipX ? ":F" : ":N")
                + FormatTextureTransformKeySuffix(baseMaterial);
            Material cached;
            lock (Gate)
            {
                if (TryGetOverlayLocked(baseMaterial, key, out cached) && cached != null)
                {
                    return cached;
                }
            }

            if (!UnityData.IsInMainThread
                || baseMaterial.mainTexture == null
                || ShaderDatabase.CutoutComplex == null)
            {
                return null;
            }

            Texture mainTexture = AsfrHumanReliefPipeline.GetReliefTexture(
                baseMaterial.mainTexture,
                kind,
                flipX);
            if (mainTexture == null)
            {
                return null;
            }

            Texture2D mask = AsfrProceduralTextures.GetPatternMask(material);
            if (mask == null)
            {
                return null;
            }

            Color primary;
            Color secondary;
            AsfrProceduralTextures.ResolvePalette(material, out primary, out secondary);
            if (kind == AsfrReliefNodeKind.Hair)
            {
                primary = new Color(
                    Mathf.Clamp01(primary.r * 0.93f),
                    Mathf.Clamp01(primary.g * 0.93f),
                    Mathf.Clamp01(primary.b * 0.93f),
                    primary.a);
                secondary = new Color(
                    Mathf.Clamp01(secondary.r * 0.93f),
                    Mathf.Clamp01(secondary.g * 0.93f),
                    Mathf.Clamp01(secondary.b * 0.93f),
                    secondary.a);
            }

            Material pooled = MaterialPool.MatFrom(new MaterialRequest
            {
                mainTex = mainTexture,
                shader = ShaderDatabase.CutoutComplex,
                maskTex = mask,
                color = primary,
                colorTwo = secondary
            });
            Material created = ApplyBaseTextureTransformIsolated(baseMaterial, pooled);
            if (created == null)
            {
                return null;
            }

            AsfrHumanReliefPipeline.RegisterSculptedMaterial(created, primary, secondary);
            lock (Gate)
            {
                Dictionary<string, Material> byKey;
                if (!OverlayMaterials.TryGetValue(baseMaterial, out byKey) || byKey == null)
                {
                    byKey = new Dictionary<string, Material>();
                    OverlayMaterials[baseMaterial] = byKey;
                }

                Material existing;
                if (byKey.TryGetValue(key, out existing) && existing != null)
                {
                    return existing;
                }

                byKey[key] = created;
                return created;
            }
        }

        internal static Material BuildProgressOverlayMaterial(
            Material baseMaterial,
            string materialDefName,
            bool isAnimal)
        {
            if (baseMaterial == null || string.IsNullOrEmpty(materialDefName))
            {
                return null;
            }

            AsfrMaterialDef material = DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(materialDefName);
            if (material == null)
            {
                return null;
            }

            bool useSculpted = isAnimal
                && AsfrAnimalVisualPipeline.ActiveMode == AsfrAnimalVisualMode.SculptedMaterialC;
            string key = OverlayCacheKey(material, useSculpted)
                + FormatTextureTransformKeySuffix(baseMaterial);
            Material cached;
            lock (Gate)
            {
                if (TryGetOverlayLocked(baseMaterial, key, out cached) && cached != null)
                {
                    return cached;
                }
            }

            if (!UnityData.IsInMainThread
                || baseMaterial.mainTexture == null
                || ShaderDatabase.CutoutComplex == null)
            {
                return null;
            }

            Material created = CreateOverlayMaterial(baseMaterial, material, useSculpted);
            if (created == null)
            {
                return null;
            }

            lock (Gate)
            {
                Dictionary<string, Material> byKey;
                if (!OverlayMaterials.TryGetValue(baseMaterial, out byKey) || byKey == null)
                {
                    byKey = new Dictionary<string, Material>();
                    OverlayMaterials[baseMaterial] = byKey;
                }

                Material existing;
                if (byKey.TryGetValue(key, out existing) && existing != null)
                {
                    return existing;
                }

                byKey[key] = created;
                return created;
            }
        }

        internal static MaterialPropertyBlock ApplyOverlayColors(
            PawnRenderNode node,
            MaterialPropertyBlock block,
            PawnDrawParms parms,
            float shadeFactor = 1f)
        {
            if (block == null)
            {
                return null;
            }

            Hediff_AsfrSolidification solid = GetSolid(node);
            AsfrMaterialDef material = solid != null ? solid.MaterialDef : null;
            if (material == null)
            {
                return block;
            }

            Color primary;
            Color secondary;
            AsfrProceduralTextures.ResolvePalette(material, out primary, out secondary);
            if (shadeFactor < 0.999f)
            {
                primary = new Color(
                    Mathf.Clamp01(primary.r * shadeFactor),
                    Mathf.Clamp01(primary.g * shadeFactor),
                    Mathf.Clamp01(primary.b * shadeFactor),
                    primary.a);
                secondary = new Color(
                    Mathf.Clamp01(secondary.r * shadeFactor),
                    Mathf.Clamp01(secondary.g * shadeFactor),
                    Mathf.Clamp01(secondary.b * shadeFactor),
                    secondary.a);
            }

            Color tint = parms.tint;
            block.SetColor(ShaderPropertyIDs.Color, primary * tint);
            block.SetColor(ShaderPropertyIDs.ColorTwo, secondary * tint);
            return block;
        }
    }

    internal sealed class AsfrProceduralGraphic : Graphic
    {
        private readonly Material material;

        internal AsfrProceduralGraphic(Material material)
        {
            this.material = material;
            color = Color.white;
            colorTwo = Color.white;
            drawSize = Vector2.one;
        }

        public override Material MatSingle
        {
            get { return material; }
        }

        public override Material MatNorth
        {
            get { return material; }
        }

        public override Material MatEast
        {
            get { return material; }
        }

        public override Material MatSouth
        {
            get { return material; }
        }

        public override Material MatWest
        {
            get { return material; }
        }

        public override Material MatAt(Rot4 rot, Thing thing = null)
        {
            return material;
        }

        public override Material MatSingleFor(Thing thing)
        {
            return material;
        }

        public override Material NodeGetMat(PawnDrawParms parms)
        {
            return material;
        }

        public override string ToString()
        {
            return "ASFR_ProceduralGraphic";
        }
    }

    internal static class AsfrRenderColor
    {
        internal static Color Resolve(AsfrMaterialDef material)
        {
            if (material == null)
            {
                return Color.white;
            }

            Color primary;
            AsfrProceduralTextures.ResolvePalette(material, out primary, out _);
            return primary;
        }
    }

    internal static class AsfrProceduralTextures
    {
        private const int PatternSize = 128;
        private const int PedestalWidth = 128;
        private const int PedestalHeightPx = 64;
        private const int GlintSize = 64;

        private const float InvSqrt2 = 0.70710678f;

        private static readonly object Gate = new object();

        private static readonly Dictionary<string, Texture2D> PatternMasks =
            new Dictionary<string, Texture2D>();

        private static readonly Dictionary<string, Texture2D> PedestalTextures =
            new Dictionary<string, Texture2D>();

        private static readonly Dictionary<string, AsfrProceduralGraphic> PedestalGraphics =
            new Dictionary<string, AsfrProceduralGraphic>();

        private static readonly Dictionary<string, AsfrProceduralGraphic> GlassesGraphics =
            new Dictionary<string, AsfrProceduralGraphic>();

        private static Texture2D glassesGlintFront;
        private static Texture2D glassesGlintSide;

        private static readonly Vector2[] TopFacePolygon =
        {
            new Vector2(0.26f, 0.93f),
            new Vector2(0.74f, 0.93f),
            new Vector2(0.93f, 0.80f),
            new Vector2(0.93f, 0.61f),
            new Vector2(0.74f, 0.46f),
            new Vector2(0.26f, 0.46f),
            new Vector2(0.07f, 0.61f),
            new Vector2(0.07f, 0.80f)
        };

        private static readonly Vector2[] RimFacePolygon =
        {
            new Vector2(0.93f, 0.61f),
            new Vector2(0.74f, 0.46f),
            new Vector2(0.26f, 0.46f),
            new Vector2(0.07f, 0.61f),
            new Vector2(0.07f, 0.43f),
            new Vector2(0.26f, 0.16f),
            new Vector2(0.74f, 0.16f),
            new Vector2(0.93f, 0.43f)
        };

        internal static void PrewarmAll()
        {
            GetGlassesGlintTexture(true);
            GetGlassesGlintTexture(false);
            IReadOnlyList<AsfrMaterialDef> defs = DefDatabase<AsfrMaterialDef>.AllDefsListForReading;
            if (defs == null)
            {
                return;
            }

            for (int i = 0; i < defs.Count; i++)
            {
                AsfrMaterialDef def = defs[i];
                if (def == null)
                {
                    continue;
                }

                GetPatternMask(def);
                GetPedestalGraphic(def);
                GetGlassesGraphic(def, true);
                GetGlassesGraphic(def, false);
            }
        }

        internal static void ResolvePalette(
            AsfrMaterialDef material,
            out Color primary,
            out Color secondary)
        {
            if (material == null)
            {
                primary = Color.white;
                secondary = Color.white;
                return;
            }

            AsfrResolvedMaterialInfo info = material.ResolvedInfo;
            Color anchor = info != null ? info.DisplayColor : material.baseColor;
            anchor.a = 1f;
            AsfrMaterialSurfaceKind surface = info != null
                ? info.EffectiveSurfaceKind
                : AsfrMaterialSurfaceKind.Stone;

            if (surface == AsfrMaterialSurfaceKind.Crystal || material.frostStrength > 0.05f)
            {
                primary = Color.Lerp(anchor, new Color(0.26f, 0.64f, 0.86f, 1f), 0.50f);
                primary.a = 1f;
                secondary = Color.Lerp(material.frostColor, Color.white, 0.78f);
                secondary.a = 1f;
                return;
            }

            if (surface == AsfrMaterialSurfaceKind.Metal)
            {
                // Uranium: vanilla Uranium (100,100,100) sits only 5 RGB steps from Steel (105,105,105).
                // Differentiate with a noticeably denser, darker charcoal-gunmetal body and cooler
                // tightened specular without adding any radioactive green glow.
                if (material.defName == AsfrSolidificationRules.UraniumMaterialDefName)
                {
                    primary = new Color(
                        Mathf.Clamp01(anchor.r * 0.72f),
                        Mathf.Clamp01(anchor.g * 0.75f),
                        Mathf.Clamp01(anchor.b * 0.77f),
                        1f);
                    Color heavyShadow = new Color(
                        Mathf.Clamp01(anchor.r * 0.38f),
                        Mathf.Clamp01(anchor.g * 0.40f),
                        Mathf.Clamp01(anchor.b * 0.42f),
                        1f);
                    Color tightSpec = Color.Lerp(primary, material.highlightColor, 0.78f);
                    secondary = Color.Lerp(heavyShadow, tightSpec, 0.64f);
                    secondary.a = 1f;
                    return;
                }

                // Anchor directly to vanilla stuffProps.color (e.g. Gold (255,235,122)),
                // pairing luminous metallic base with crisp burnished specular highlight/shadow contrast.
                float sheen = Mathf.Clamp01(material.metallicSheen > 0f ? material.metallicSheen : 0.65f);
                primary = Color.Lerp(anchor, material.highlightColor, 0.10f * sheen);
                primary.a = 1f;
                Color shadowTone = new Color(
                    Mathf.Clamp01(anchor.r * 0.62f),
                    Mathf.Clamp01(anchor.g * 0.56f),
                    Mathf.Clamp01(anchor.b * 0.44f),
                    1f);
                Color specTone = Color.Lerp(anchor, material.highlightColor, 0.55f + 0.30f * sheen);
                secondary = Color.Lerp(shadowTone, specTone, 0.68f);
                secondary.a = 1f;
                return;
            }

            // Stone materials: harmonize directly with vanilla SculptureLarge.GetColorForStuff(stuff)
            // while adding subtle mineral veining & directional sculpted value separation.
            float average = (anchor.r + anchor.g + anchor.b) / 3f;
            if (average < 0.22f)
            {
                // Dark volcanic stone (e.g. legacy MEASFR_Obsidian)
                primary = anchor;
                secondary = Color.Lerp(material.highlightColor, material.veinColor, 0.25f);
            }
            else if (info != null && info.HasVanillaStuff)
            {
                // Harmonize brightness directly with vanilla SculptureLarge grayscale shading
                // while keeping crisp carved stone veining.
                primary = Color.Lerp(anchor, Color.white, 0.22f);
                Color darkVein = new Color(
                    Mathf.Clamp01(anchor.r * 0.78f),
                    Mathf.Clamp01(anchor.g * 0.78f),
                    Mathf.Clamp01(anchor.b * 0.80f),
                    1f);
                secondary = Color.Lerp(darkVein, material.veinColor, 0.32f);
            }
            else
            {
                primary = anchor;
                secondary = Color.Lerp(material.veinColor, material.highlightColor, 0.15f);
            }

            primary.a = 1f;
            secondary.a = 1f;
        }

        internal static Color ResolveGlassesTint(AsfrMaterialDef material)
        {
            Color highlight = material != null ? material.highlightColor : Color.white;
            Color tint = Color.Lerp(Color.white, highlight, 0.25f);
            tint.a = 1f;
            return tint;
        }

        internal static Texture2D GetPatternMask(AsfrMaterialDef material)
        {
            if (material == null)
            {
                return null;
            }

            string key = MaterialKey(material);
            lock (Gate)
            {
                Texture2D existing;
                if (PatternMasks.TryGetValue(key, out existing) && existing != null)
                {
                    return existing;
                }

                if (!UnityData.IsInMainThread)
                {
                    return null;
                }

                Texture2D created = BuildPatternMask(material, key);
                PatternMasks[key] = created;
                return created;
            }
        }

        internal static Texture2D GetPedestalTexture(AsfrMaterialDef material)
        {
            if (material == null)
            {
                return null;
            }

            string key = MaterialKey(material);
            lock (Gate)
            {
                Texture2D existing;
                if (PedestalTextures.TryGetValue(key, out existing) && existing != null)
                {
                    return existing;
                }

                if (!UnityData.IsInMainThread)
                {
                    return null;
                }

                Texture2D created = BuildPedestalTexture(material, key);
                PedestalTextures[key] = created;
                return created;
            }
        }

        internal static Texture2D GetGlassesGlintTexture(bool frontView)
        {
            lock (Gate)
            {
                Texture2D existing = frontView ? glassesGlintFront : glassesGlintSide;
                if (existing != null)
                {
                    return existing;
                }

                if (!UnityData.IsInMainThread)
                {
                    return null;
                }

                Texture2D created = BuildGlassesGlintTexture(frontView);
                if (frontView)
                {
                    glassesGlintFront = created;
                }
                else
                {
                    glassesGlintSide = created;
                }

                return created;
            }
        }

        internal static Material GetPedestalMaterial(AsfrMaterialDef material)
        {
            if (material == null)
            {
                return null;
            }

            string key = MaterialKey(material);
            lock (Gate)
            {
                AsfrProceduralGraphic existing;
                if (PedestalGraphics.TryGetValue(key, out existing) && existing != null)
                {
                    Material cached = existing.MatSingle;
                    if (cached != null)
                    {
                        return cached;
                    }
                }

                if (!UnityData.IsInMainThread)
                {
                    return null;
                }

                Graphic graphic = GetPedestalGraphic(material);
                return graphic != null ? graphic.MatSingle : null;
            }
        }

        internal static Material GetGlassesMaterial(AsfrMaterialDef material, bool frontView)
        {
            if (material == null)
            {
                return null;
            }

            string key = MaterialKey(material) + (frontView ? "_front" : "_side");
            lock (Gate)
            {
                AsfrProceduralGraphic existing;
                if (GlassesGraphics.TryGetValue(key, out existing) && existing != null)
                {
                    Material cached = existing.MatSingle;
                    if (cached != null)
                    {
                        return cached;
                    }
                }

                if (!UnityData.IsInMainThread)
                {
                    return null;
                }

                Graphic graphic = GetGlassesGraphic(material, frontView);
                return graphic != null ? graphic.MatSingle : null;
            }
        }

        internal static Graphic GetPedestalGraphic(AsfrMaterialDef material)
        {
            if (material == null)
            {
                return null;
            }

            string key = MaterialKey(material);
            lock (Gate)
            {
                AsfrProceduralGraphic existing;
                if (PedestalGraphics.TryGetValue(key, out existing) && existing != null)
                {
                    return existing;
                }

                if (!UnityData.IsInMainThread)
                {
                    return null;
                }

                if (ShaderDatabase.Transparent == null)
                {
                    return null;
                }

                Texture2D texture = GetPedestalTexture(material);
                if (texture == null)
                {
                    return null;
                }

                Material mat = MaterialPool.MatFrom(new MaterialRequest
                {
                    mainTex = texture,
                    shader = ShaderDatabase.Transparent,
                    color = Color.white
                });
                if (mat == null)
                {
                    return null;
                }

                AsfrProceduralGraphic created = new AsfrProceduralGraphic(mat);
                PedestalGraphics[key] = created;
                return created;
            }
        }

        internal static Graphic GetGlassesGraphic(AsfrMaterialDef material, bool frontView)
        {
            if (material == null)
            {
                return null;
            }

            string key = MaterialKey(material) + (frontView ? "_front" : "_side");
            lock (Gate)
            {
                AsfrProceduralGraphic existing;
                if (GlassesGraphics.TryGetValue(key, out existing) && existing != null)
                {
                    return existing;
                }

                if (!UnityData.IsInMainThread)
                {
                    return null;
                }

                if (ShaderDatabase.Transparent == null)
                {
                    return null;
                }

                Texture2D texture = GetGlassesGlintTexture(frontView);
                if (texture == null)
                {
                    return null;
                }

                Color tint = ResolveGlassesTint(material);
                Material mat = MaterialPool.MatFrom(new MaterialRequest
                {
                    mainTex = texture,
                    shader = ShaderDatabase.Transparent,
                    color = tint
                });
                if (mat == null)
                {
                    return null;
                }

                AsfrProceduralGraphic created = new AsfrProceduralGraphic(mat);
                GlassesGraphics[key] = created;
                return created;
            }
        }

        internal static string MaterialKey(AsfrMaterialDef material)
        {
            return material == null || string.IsNullOrEmpty(material.defName)
                ? "MEASFR_Default"
                : material.defName;
        }

        private static Texture2D BuildPatternMask(AsfrMaterialDef material, string key)
        {
            Color[] pixels = new Color[PatternSize * PatternSize];
            for (int y = 0; y < PatternSize; y++)
            {
                float v = (y + 0.5f) / PatternSize;
                for (int x = 0; x < PatternSize; x++)
                {
                    float u = (x + 0.5f) / PatternSize;
                    float t = Mathf.Clamp01(SamplePattern(material, u, v));
                    pixels[y * PatternSize + x] = new Color(1f - t, t, 0f, 1f);
                }
            }

            Texture2D texture = new Texture2D(
                PatternSize,
                PatternSize,
                TextureFormat.RGBA32,
                false);
            texture.name = "ASFR_Pattern_" + key;
            texture.wrapMode = TextureWrapMode.Repeat;
            texture.filterMode = FilterMode.Bilinear;
            AsfrUnityCompat.MarkHideAndDontSave(texture);
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            return texture;
        }

        private static Texture2D BuildPedestalTexture(AsfrMaterialDef material, string key)
        {
            Color[] pixels = new Color[PedestalWidth * PedestalHeightPx];
            Color primary;
            Color secondary;
            ResolvePalette(material, out primary, out secondary);

            for (int y = 0; y < PedestalHeightPx; y++)
            {
                for (int x = 0; x < PedestalWidth; x++)
                {
                    float sumR = 0f;
                    float sumG = 0f;
                    float sumB = 0f;
                    float sumA = 0f;
                    for (int sy = 0; sy < 2; sy++)
                    {
                        for (int sx = 0; sx < 2; sx++)
                        {
                            float u = (x + 0.25f + sx * 0.5f) / PedestalWidth;
                            float v = (y + 0.25f + sy * 0.5f) / PedestalHeightPx;
                            Color sample = EvaluatePedestalSample(material, primary, secondary, u, v);
                            float alpha = sample.a;
                            sumR += sample.r * alpha;
                            sumG += sample.g * alpha;
                            sumB += sample.b * alpha;
                            sumA += alpha;
                        }
                    }

                    Color result = new Color(0f, 0f, 0f, 0f);
                    result.a = Mathf.Clamp01(sumA * 0.25f);
                    if (sumA > 0.0001f)
                    {
                        result.r = Mathf.Clamp01(sumR / sumA);
                        result.g = Mathf.Clamp01(sumG / sumA);
                        result.b = Mathf.Clamp01(sumB / sumA);
                    }

                    pixels[y * PedestalWidth + x] = result;
                }
            }

            Texture2D texture = new Texture2D(
                PedestalWidth,
                PedestalHeightPx,
                TextureFormat.RGBA32,
                false);
            texture.name = "ASFR_Pedestal_" + key;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            AsfrUnityCompat.MarkHideAndDontSave(texture);
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            return texture;
        }

        private static Color EvaluatePedestalSample(
            AsfrMaterialDef material,
            Color primary,
            Color secondary,
            float u,
            float v)
        {
            bool inTop = PointInPolygon(TopFacePolygon, u, v);
            bool inRim = !inTop && PointInPolygon(RimFacePolygon, u, v);
            if (inTop || inRim)
            {
                float patternT = SamplePattern(material, u, v);
                Color pattern = Color.Lerp(primary, secondary, Mathf.Clamp01(patternT * 0.65f));
                if (inTop)
                {
                    float frontToBack = Mathf.Clamp01((v - 0.46f) / 0.47f);
                    float light = 0.92f + 0.15f * frontToBack;
                    light *= 1f - Mathf.Abs(u - 0.5f) * 0.12f;
                    if (u < 0.24f || u > 0.76f)
                    {
                        light *= 0.93f;
                    }

                    if (v > 0.90f)
                    {
                        light *= 1.05f;
                    }

                    Color topColor = ScaleColor(pattern, light);
                    float edgeDistance = DistanceToPolygonEdge(TopFacePolygon, u, v);
                    float bevel = 1f - Mathf.Clamp01(edgeDistance / 0.030f);
                    if (bevel > 0f)
                    {
                        float strength = bevel * (v < 0.62f ? 0.98f : 0.72f);
                        Color edgeColor = Color.Lerp(topColor, material.highlightColor, 0.88f);
                        topColor = Color.Lerp(topColor, edgeColor, Mathf.Clamp01(strength));
                    }

                    topColor.a = 1f;
                    return topColor;
                }

                float rimVertical = Mathf.Clamp01((v - 0.16f) / 0.30f);
                float rimLight = 0.30f + 0.25f * rimVertical;
                rimLight *= 1f - Mathf.Abs(u - 0.5f) * 0.20f;
                if (v > 0.40f)
                {
                    rimLight *= 0.80f;
                }

                Color rimColor = ScaleColor(pattern, rimLight);
                rimColor.a = 1f;
                return rimColor;
            }

            float dx = (u - 0.50f) / 0.49f;
            float dy = (v - 0.33f) / 0.29f;
            float distSq = dx * dx + dy * dy;
            if (distSq < 1f)
            {
                float falloff = 1f - Mathf.Sqrt(distSq);
                float alpha = falloff * falloff * 0.60f;
                return new Color(0.015f, 0.018f, 0.024f, Mathf.Clamp01(alpha));
            }

            return new Color(0f, 0f, 0f, 0f);
        }

        private static Texture2D BuildGlassesGlintTexture(bool frontView)
        {
            Color[] pixels = new Color[GlintSize * GlintSize];
            for (int y = 0; y < GlintSize; y++)
            {
                float v = (y + 0.5f) / GlintSize;
                for (int x = 0; x < GlintSize; x++)
                {
                    float u = (x + 0.5f) / GlintSize;
                    Color color;
                    if (frontView)
                    {
                        color = BlendGlintOver(
                            new Color(0f, 0f, 0f, 0f),
                            SampleLensGlint(u, v, 0.31f, 0.52f, 0.19f, 0.17f));
                        color = BlendGlintOver(
                            color,
                            SampleLensGlint(u, v, 0.69f, 0.52f, 0.19f, 0.17f));
                    }
                    else
                    {
                        color = SampleLensGlint(u, v, 0.50f, 0.52f, 0.20f, 0.18f);
                    }

                    pixels[y * GlintSize + x] = color;
                }
            }

            Texture2D texture = new Texture2D(
                GlintSize,
                GlintSize,
                TextureFormat.RGBA32,
                false);
            texture.name = frontView ? "ASFR_GlassesGlint_Front" : "ASFR_GlassesGlint_Side";
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            AsfrUnityCompat.MarkHideAndDontSave(texture);
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            return texture;
        }

        private static Color SampleLensGlint(
            float u,
            float v,
            float cx,
            float cy,
            float rx,
            float ry)
        {
            float dx = (u - cx) / rx;
            float dy = (v - cy) / ry;
            float r2 = dx * dx + dy * dy;
            if (r2 >= 1f)
            {
                return new Color(0f, 0f, 0f, 0f);
            }

            float lensEdge = Mathf.Clamp01((1f - r2) * 5f);
            Color lensColor = new Color(0.10f, 0.22f, 0.34f, 0.44f * lensEdge);
            if (r2 >= 0.78f)
            {
                float rim = Mathf.Clamp01((r2 - 0.78f) / 0.22f);
                Color lensRim = new Color(0.05f, 0.12f, 0.20f, 0.58f * lensEdge);
                lensColor = Color.Lerp(lensColor, lensRim, rim);
            }

            float normalDistance = (-dx + dy) * InvSqrt2;
            float alongDistance = (dx + dy) * InvSqrt2;
            float lengthMask = 1f - Mathf.Clamp01((Mathf.Abs(alongDistance) - 0.55f) / 0.35f);
            if (lengthMask <= 0f)
            {
                return lensColor;
            }

            float core1 = 1f - Mathf.Clamp01((Mathf.Abs(normalDistance) - 0.035f) / 0.055f);
            float glow1 = 1f - Mathf.Clamp01((Mathf.Abs(normalDistance) - 0.025f) / 0.22f);
            float secondDistance = normalDistance - 0.20f;
            float core2 = 1f - Mathf.Clamp01((Mathf.Abs(secondDistance) - 0.012f) / 0.032f);
            float glow2 = 1f - Mathf.Clamp01((Mathf.Abs(secondDistance) - 0.008f) / 0.12f);
            float core = Mathf.Clamp01(core1 + core2 * 0.65f);
            float glow = Mathf.Clamp01(glow1 * 0.55f + glow2 * 0.38f);
            float alpha = lensEdge * lengthMask * (core * 0.82f + glow * 0.32f);
            if (alpha <= 0.001f)
            {
                return lensColor;
            }

            Color rimColor = new Color(0.62f, 0.90f, 1f, 1f);
            Color streak = Color.Lerp(rimColor, Color.white, Mathf.Clamp01(core * 1.25f));
            streak.a = Mathf.Min(0.94f, alpha);
            return BlendGlintOver(lensColor, streak);
        }

        private static Color BlendGlintOver(Color below, Color above)
        {
            if (above.a <= 0f)
            {
                return below;
            }

            if (below.a <= 0f)
            {
                return above;
            }

            float outA = above.a + below.a * (1f - above.a);
            if (outA <= 0.0001f)
            {
                return new Color(0f, 0f, 0f, 0f);
            }

            float r = (above.r * above.a + below.r * below.a * (1f - above.a)) / outA;
            float g = (above.g * above.a + below.g * below.a * (1f - above.a)) / outA;
            float b = (above.b * above.a + below.b * below.a * (1f - above.a)) / outA;
            return new Color(
                Mathf.Clamp01(r),
                Mathf.Clamp01(g),
                Mathf.Clamp01(b),
                Mathf.Min(0.94f, outA));
        }

        private static float SamplePattern(AsfrMaterialDef material, float u, float v)
        {
            float scale = Mathf.Max(0.05f, material.patternScale);
            float veinStrength = Mathf.Clamp01(material.veinStrength);
            AsfrResolvedMaterialInfo info = material.ResolvedInfo;
            AsfrMaterialSurfaceKind surface = info != null
                ? info.EffectiveSurfaceKind
                : AsfrMaterialSurfaceKind.Stone;

            if (surface == AsfrMaterialSurfaceKind.Crystal || material.frostStrength > 0.05f)
            {
                return SampleIce(material, u, v, scale, veinStrength);
            }

            if (surface == AsfrMaterialSurfaceKind.Metal)
            {
                return SampleMetallic(material, u, v, scale);
            }

            Color anchor = info != null ? info.DisplayColor : material.baseColor;
            float average = (anchor.r + anchor.g + anchor.b) / 3f;
            if (average < 0.22f)
            {
                return SampleObsidian(material, u, v, scale, veinStrength);
            }

            return SampleMarble(material, u, v, scale, veinStrength);
        }

        private static float SampleMetallic(
            AsfrMaterialDef material,
            float u,
            float v,
            float scale)
        {
            if (material != null && material.defName == AsfrSolidificationRules.UraniumMaterialDefName)
            {
                // Narrowed high-density specular ridge + fine isotropic machined metal grain
                // so Uranium reads visually denser and darker than Steel's broader cold-grey sheen.
                float uDiag = (u * 0.85f + (1f - v) * 1.15f) * 1.80f;
                float uPrimary = Mathf.Pow(Mathf.Clamp01(0.5f + 0.5f * Mathf.Sin((uDiag - 0.16f) * Mathf.PI * 2f)), 8.5f);
                float uRim = Mathf.Pow(Mathf.Clamp01(0.5f + 0.5f * Mathf.Sin((uDiag * 2.2f + 0.42f) * Mathf.PI * 2f)), 16f);
                float grainA = ValueNoise(u * scale * 6.8f + 3.1f, v * scale * 6.8f - 1.7f, 193);
                float grainB = ValueNoise(u * scale * 13.5f - 2.4f, v * scale * 4.2f + 5.3f, 227);
                float fineGrain = ((grainA * 0.65f + grainB * 0.35f) - 0.5f) * 0.24f;
                return Mathf.Clamp01(uPrimary * 0.66f + uRim * 0.34f + fineGrain);
            }

            // Sculpted directional top-left specular gleam bands + fine brushed metal luster,
            // creating clear visual separation between metallic statues (Gold/Silver/Steel/Plasteel)
            // and matte stone statues (Marble/Granite/Slate).
            float sheen = Mathf.Clamp01(material.metallicSheen > 0f ? material.metallicSheen : 0.65f);
            float diag = (u * 0.85f + (1f - v) * 1.15f) * 1.65f;
            float bandPrimary = Mathf.Pow(Mathf.Clamp01(0.5f + 0.5f * Mathf.Sin((diag - 0.18f) * Mathf.PI * 2f)), 4.5f);
            float bandRim = Mathf.Pow(Mathf.Clamp01(0.5f + 0.5f * Mathf.Sin((diag * 2.1f + 0.45f) * Mathf.PI * 2f)), 10f);
            float brushed = ValueNoise(u * scale * 4.5f + 1.9f, v * scale * 1.4f - 2.3f, 181);
            float micro = (brushed - 0.5f) * 0.18f;
            float t = bandPrimary * (0.62f + 0.28f * sheen) + bandRim * 0.35f + micro;
            return Mathf.Clamp01(t);
        }

        private static float SampleMarble(
            AsfrMaterialDef material,
            float u,
            float v,
            float scale,
            float veinStrength)
        {
            float x = u * scale;
            float y = v * scale;
            float warpX = ValueNoise(x * 1.15f + 4.3f, y * 1.15f + 1.7f, 17) - 0.5f;
            float warpY = ValueNoise(x * 1.15f - 3.1f, y * 1.15f + 6.2f, 31) - 0.5f;
            float wx = x + warpX * 2.2f;
            float wy = y + warpY * 2.2f;
            float phase = (wx * 1.9f
                + wy * 1.25f
                + (ValueNoise(wx * 0.9f, wy * 0.9f, 53) - 0.5f) * 1.4f) * Mathf.PI;
            float band = 0.5f + 0.5f * Mathf.Sin(phase * 2f);
            float vein = Mathf.Pow(Mathf.Clamp01(band), 2.6f);
            float finePhase = (wx * 3.7f - wy * 1.4f + warpY * 1.8f) * Mathf.PI;
            float fine = Mathf.Pow(
                Mathf.Clamp01(0.5f + 0.5f * Mathf.Sin(finePhase)),
                6f);
            float broad = ValueNoise(wx * 0.75f + 9.1f, wy * 0.75f - 2.4f, 71);
            float t = vein * (0.55f + 0.45f * broad) + fine * 0.35f * veinStrength;
            return Mathf.Clamp01(t * (0.35f + veinStrength * 0.9f));
        }

        private static float SampleObsidian(
            AsfrMaterialDef material,
            float u,
            float v,
            float scale,
            float veinStrength)
        {
            float x = u * scale;
            float y = v * scale;
            float sheenPhase = (x * 1.05f + y * 1.55f) * 2.6f
                + (ValueNoise(x * 0.7f, y * 0.7f, 101) - 0.5f) * 1.3f;
            float sheenWave = Mathf.Sin(sheenPhase * Mathf.PI);
            float band1 = Mathf.Pow(Mathf.Max(0f, sheenWave), 10f);
            float band2 = Mathf.Pow(Mathf.Max(0f, -sheenWave), 16f) * 0.45f;
            float crack1 = 1f - Mathf.Abs(
                ValueNoise(x * 2.3f + 1.3f, y * 2.3f - 4.1f, 131) * 2f - 1f);
            float crack2 = 1f - Mathf.Abs(
                ValueNoise(x * 4.1f - 2.7f, y * 4.1f + 5.9f, 149) * 2f - 1f);
            float fracture = Mathf.Pow(Mathf.Clamp01(crack1), 15f)
                + Mathf.Pow(Mathf.Clamp01(crack2), 22f) * 0.55f;
            float t = band1 * 0.72f
                + band2 * 0.30f
                + fracture * (0.30f + veinStrength * 0.8f);
            return Mathf.Clamp01(t * (0.55f + veinStrength * 0.75f));
        }

        private static float SampleIce(
            AsfrMaterialDef material,
            float u,
            float v,
            float scale,
            float veinStrength)
        {
            float frost = Mathf.Clamp01(material.frostStrength);
            float cellScale = Mathf.Max(1.2f, scale * 2.1f);
            float x = u * cellScale;
            float y = v * cellScale;
            int cx = Mathf.FloorToInt(x);
            int cy = Mathf.FloorToInt(y);
            float nearest = 99f;
            float second = 99f;
            float cellId = 0f;
            for (int oy = -1; oy <= 1; oy++)
            {
                for (int ox = -1; ox <= 1; ox++)
                {
                    int gx = cx + ox;
                    int gy = cy + oy;
                    float px = gx + 0.15f + Hash01(gx, gy, 211) * 0.7f;
                    float py = gy + 0.15f + Hash01(gx, gy, 223) * 0.7f;
                    float ddx = px - x;
                    float ddy = py - y;
                    float dist = ddx * ddx + ddy * ddy;
                    if (dist < nearest)
                    {
                        second = nearest;
                        nearest = dist;
                        cellId = Hash01(gx, gy, 239);
                    }
                    else if (dist < second)
                    {
                        second = dist;
                    }
                }
            }

            float edge = Mathf.Clamp01(
                (Mathf.Sqrt(second) - Mathf.Sqrt(nearest)) * 4.8f);
            float sharpEdge = 1f - edge;
            sharpEdge *= sharpEdge;
            float n1 = ValueNoise(x * 2.4f + 3.1f, y * 2.4f - 1.7f, 251);
            float ridge = 1f - Mathf.Abs(n1 * 2f - 1f);
            float feather = Mathf.Pow(Mathf.Clamp01(ridge), 12f);
            float streakPhase = (x * 1.7f + y * 1.1f + n1 * 1.2f) * Mathf.PI * 2f;
            float streak = Mathf.Pow(
                Mathf.Clamp01(0.5f + 0.5f * Mathf.Sin(streakPhase)),
                8f);
            float facet = 0.10f + 0.22f * cellId;
            float t = facet
                + sharpEdge * (0.42f + frost * 0.38f)
                + feather * (0.30f + frost * 0.45f)
                + streak * frost * 0.35f;
            return Mathf.Clamp01(t * (0.55f + frost * 0.75f + veinStrength * 0.15f));
        }

        private static bool PointInPolygon(Vector2[] polygon, float x, float y)
        {
            bool inside = false;
            int j = polygon.Length - 1;
            for (int i = 0; i < polygon.Length; j = i++)
            {
                Vector2 pi = polygon[i];
                Vector2 pj = polygon[j];
                if (((pi.y > y) != (pj.y > y))
                    && (x < (pj.x - pi.x) * (y - pi.y) / (pj.y - pi.y) + pi.x))
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        private static float DistanceToPolygonEdge(Vector2[] polygon, float x, float y)
        {
            float best = float.MaxValue;
            for (int i = 0; i < polygon.Length; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % polygon.Length];
                float dx = b.x - a.x;
                float dy = b.y - a.y;
                float lengthSq = dx * dx + dy * dy;
                float t = lengthSq > 0.000001f
                    ? Mathf.Clamp01(((x - a.x) * dx + (y - a.y) * dy) / lengthSq)
                    : 0f;
                float px = a.x + dx * t - x;
                float py = a.y + dy * t - y;
                float distSq = px * px + py * py;
                if (distSq < best)
                {
                    best = distSq;
                }
            }

            return Mathf.Sqrt(best);
        }

        private static Color ScaleColor(Color color, float factor)
        {
            return new Color(
                Mathf.Clamp01(color.r * factor),
                Mathf.Clamp01(color.g * factor),
                Mathf.Clamp01(color.b * factor),
                color.a);
        }

        private static float Hash01(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)x * 374761393u
                    + (uint)y * 668265263u
                    + (uint)seed * 2147483647u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0x00FFFFFFu) / 16777215f;
            }
        }

        private static float ValueNoise(float x, float y, int seed)
        {
            int xi = Mathf.FloorToInt(x);
            int yi = Mathf.FloorToInt(y);
            float tx = x - xi;
            float ty = y - yi;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            float a = Hash01(xi, yi, seed);
            float b = Hash01(xi + 1, yi, seed);
            float c = Hash01(xi, yi + 1, seed);
            float d = Hash01(xi + 1, yi + 1, seed);
            float top = a + (b - a) * tx;
            float bottom = c + (d - c) * tx;
            return top + (bottom - top) * ty;
        }
    }

    internal static class AsfrRenderMeshCache
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<Mesh, Dictionary<int, Mesh>> Cache =
            new Dictionary<Mesh, Dictionary<int, Mesh>>();

        internal static void Prewarm(GraphicMeshSet meshSet)
        {
            if (meshSet == null)
            {
                return;
            }

            foreach (Rot4 rotation in Rot4.AllRotations)
            {
                Mesh baseMesh = meshSet.MeshAt(rotation);
                if (baseMesh != null)
                {
                    GetCropped(baseMesh, 35);
                    GetCropped(baseMesh, 65);
                }
            }
        }

        internal static Mesh GetCropped(Mesh source, int percent)
        {
            if (source == null || percent >= 100)
            {
                return source;
            }

            lock (Gate)
            {
                Dictionary<int, Mesh> byPercent;
                if (!Cache.TryGetValue(source, out byPercent))
                {
                    byPercent = new Dictionary<int, Mesh>();
                    Cache.Add(source, byPercent);
                }

                Mesh cropped;
                if (!byPercent.TryGetValue(percent, out cropped) || cropped == null)
                {
                    if (!UnityData.IsInMainThread)
                    {
                        return source;
                    }

                    cropped = CreateCropped(source, percent);
                    byPercent[percent] = cropped;
                }

                return cropped;
            }
        }

        private static Mesh CreateCropped(Mesh source, int percent)
        {
            Vector3[] vertices = source.vertices;
            Vector2[] uvs = source.uv;
            int[] triangles = source.triangles;
            if (vertices.Length == 0 || uvs.Length != vertices.Length)
            {
                return source;
            }

            float minZ = float.MaxValue;
            float maxZ = float.MinValue;
            for (int i = 0; i < vertices.Length; i++)
            {
                if (vertices[i].z < minZ)
                {
                    minZ = vertices[i].z;
                }

                if (vertices[i].z > maxZ)
                {
                    maxZ = vertices[i].z;
                }
            }

            if (maxZ - minZ < 0.00001f)
            {
                return source;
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
                return source;
            }

            bottomV /= bottomCount;
            topV /= topCount;
            float fraction = Mathf.Clamp01(percent / 100f);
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
                name = "ASFR_BodyCrop_" + percent,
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
