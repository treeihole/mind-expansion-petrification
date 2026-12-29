using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    public enum AsfrReliefNodeKind
    {
        None = 0,
        Body = 1,
        Head = 2,
        FacialDetail = 3,
        Attachment = 4,
        Hair = 5
    }

    internal struct AsfrReliefCacheKey : IEquatable<AsfrReliefCacheKey>
    {
        internal readonly Texture Source;
        internal readonly AsfrReliefNodeKind Kind;
        internal readonly bool FlipX;

        internal AsfrReliefCacheKey(Texture source, AsfrReliefNodeKind kind, bool flipX)
        {
            Source = source;
            Kind = kind;
            FlipX = flipX;
        }

        public bool Equals(AsfrReliefCacheKey other)
        {
            return ReferenceEquals(Source, other.Source)
                && Kind == other.Kind
                && FlipX == other.FlipX;
        }

        public override bool Equals(object obj)
        {
            return obj is AsfrReliefCacheKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int h = Source != null ? Source.GetHashCode() : 0;
                h = (h * 397) ^ (int)Kind;
                h = (h * 397) ^ (FlipX ? 1 : 0);
                return h;
            }
        }
    }

    internal struct AsfrSculptedMaterialPalette
    {
        internal readonly Color Primary;
        internal readonly Color Secondary;

        internal AsfrSculptedMaterialPalette(Color primary, Color secondary)
        {
            Primary = primary;
            Secondary = secondary;
        }
    }

    /// <summary>
    /// Main-thread-cached 2.5D bas-relief sculpting pipeline for humanlike faces,
    /// eyes/brows/mouths, hair/beards, Biotech xenotype genes (ears, horns, tails,
    /// noses, brows, eyes, furskin), and HAR / third-party alien & face nodes.
    ///
    /// Preserves transparent silhouettes, never modifies shared vanilla/mod textures,
    /// never touches apparel/glasses/carried items/status overlays, and produces strictly
    /// neutral same-material relief maps so zero skin/iris/ear-interior hue leaks through.
    /// </summary>
    public static class AsfrHumanReliefPipeline
    {
        public static bool UnifiedHumanReliefEnabled = true;

        private static readonly object Gate = new object();

        private static readonly Dictionary<AsfrReliefCacheKey, Texture2D> ReliefTextureCache =
            new Dictionary<AsfrReliefCacheKey, Texture2D>();

        private static readonly Dictionary<Mesh, bool> MeshFlipCache =
            new Dictionary<Mesh, bool>();

        private static readonly Dictionary<Material, AsfrSculptedMaterialPalette> SculptedMaterialRegistry =
            new Dictionary<Material, AsfrSculptedMaterialPalette>();

        internal static void RegisterSculptedMaterial(Material mat, Color primary, Color secondary)
        {
            if (mat == null)
            {
                return;
            }

            lock (Gate)
            {
                SculptedMaterialRegistry[mat] = new AsfrSculptedMaterialPalette(primary, secondary);
            }
        }

        internal static bool TryGetSculptedPalette(Material mat, out AsfrSculptedMaterialPalette palette)
        {
            palette = default(AsfrSculptedMaterialPalette);
            if (mat == null)
            {
                return false;
            }

            lock (Gate)
            {
                return SculptedMaterialRegistry.TryGetValue(mat, out palette);
            }
        }

        /// <summary>
        /// Classifies whether a PawnRenderNode belongs to humanlike anatomy/features
        /// (skin, head, facial details, hair/beard, Biotech genes, HAR body addons,
        /// third-party face/race parts) versus non-anatomy items that must never be
        /// sculpted (apparel, eyewear, weapons, carried items, wounds, firefoam, status,
        /// ASFR pedestal/glint, Dirty/Erosion overlays).
        /// </summary>
        public static AsfrReliefNodeKind ClassifyHumanAnatomyNode(PawnRenderNode node, Texture tex)
        {
            if (node == null || tex == null || tex == BaseContent.BadTex)
            {
                return AsfrReliefNodeKind.None;
            }

            // Never solidify apparel (clothes, hats, helmets, eyewear/glasses), baby swaddles,
            // skin-masked tattoos (CutoutSkinOverlay), or animals.
            if (node is PawnRenderNode_Apparel
                || node is PawnRenderNode_Swaddle
                || node is PawnRenderNode_Tattoo
                || node is PawnRenderNode_AnimalPart)
            {
                return AsfrReliefNodeKind.None;
            }

            Type nodeType = node.GetType();
            string nodeName = nodeType.Name;
            string nodeNs = nodeType.Namespace ?? string.Empty;
            string workerName = node.Props != null && node.Props.workerClass != null
                ? node.Props.workerClass.Name
                : string.Empty;
            string debugLabel = node.Props != null && !string.IsNullOrEmpty(node.Props.debugLabel)
                ? node.Props.debugLabel
                : string.Empty;

            // Skip ASFR's own nodes (pedestal, glasses glint, legacy overlays), Dirty/Erosion nodes,
            // carried weapons/items, and status/wound/firefoam overlays.
            if (nodeName.StartsWith("Asfr", StringComparison.Ordinal)
                || nodeNs.StartsWith("MindExpansion.Dirty", StringComparison.Ordinal)
                || nodeNs.StartsWith("MindExpansion.Erosion", StringComparison.Ordinal)
                || workerName.IndexOf("Overlay", StringComparison.OrdinalIgnoreCase) >= 0
                || workerName.IndexOf("Carried", StringComparison.OrdinalIgnoreCase) >= 0
                || nodeName.IndexOf("Carried", StringComparison.OrdinalIgnoreCase) >= 0
                || nodeName.IndexOf("Apparel", StringComparison.OrdinalIgnoreCase) >= 0
                || nodeName.IndexOf("Weapon", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return AsfrReliefNodeKind.None;
            }

            if (node is PawnRenderNode_Head)
            {
                return AsfrReliefNodeKind.Head;
            }

            if (node is PawnRenderNode_Hair || node is PawnRenderNode_Beard)
            {
                return AsfrReliefNodeKind.Hair;
            }

            if (node is PawnRenderNode_Body
                || node is PawnRenderNode_Fur
                || node is PawnRenderNode_Stump)
            {
                return AsfrReliefNodeKind.Body;
            }

            // Biotech head attachments: ears, horns, noses, brows, eyes, jaws, headbones.
            if (node is PawnRenderNode_AttachmentHead)
            {
                return IsEyeOrFaceDetail(node, tex, nodeName, debugLabel)
                    ? AsfrReliefNodeKind.FacialDetail
                    : AsfrReliefNodeKind.Attachment;
            }

            // Biotech body attachments (tails, wings, etc.) and HAR body addons (e.g. Ratkin ears/tails).
            if (workerName == "PawnRenderNodeWorker_AttachmentBody"
                || nodeName == "AlienPawnRenderNode_BodyAddon"
                || workerName == "AlienPawnRenderNodeWorker_BodyAddon"
                || nodeName.IndexOf("BodyAddon", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return IsEyeOrFaceDetail(node, tex, nodeName, debugLabel)
                    ? AsfrReliefNodeKind.FacialDetail
                    : AsfrReliefNodeKind.Attachment;
            }

            // Any other Biotech gene render node (cosmetic or custom modded gene anatomy).
            if (node.gene != null)
            {
                return IsEyeOrFaceDetail(node, tex, nodeName, debugLabel)
                    ? AsfrReliefNodeKind.FacialDetail
                    : AsfrReliefNodeKind.Attachment;
            }

            // Third-party face / facial-animation / race nodes (e.g., NL Facial Animation eyes,
            // lids, brows, mouths, cheeks, custom head/ear/horn/tail nodes).
            if (IsThirdPartyFaceOrRaceNode(nodeName, workerName, debugLabel))
            {
                return IsEyeOrFaceDetail(node, tex, nodeName, debugLabel)
                    ? AsfrReliefNodeKind.FacialDetail
                    : AsfrReliefNodeKind.Attachment;
            }

            return AsfrReliefNodeKind.None;
        }

        private static bool IsEyeOrFaceDetail(PawnRenderNode node, Texture tex, string nodeName, string debugLabel)
        {
            string geneDef = node.gene != null && node.gene.def != null
                ? node.gene.def.defName
                : string.Empty;
            string texName = tex != null ? (tex.name ?? string.Empty) : string.Empty;
            return ContainsAny(geneDef, "Eye", "Brow", "Mouth", "Lid", "Lash", "Face", "Pupil", "Iris")
                || ContainsAny(texName, "Eye", "Brow", "Mouth", "Lid", "Lash", "Pupil", "Iris")
                || ContainsAny(nodeName, "Eye", "Brow", "Mouth", "Lid", "Lash", "Face")
                || ContainsAny(debugLabel, "Eye", "Brow", "Mouth", "Lid", "Face");
        }

        private static bool IsThirdPartyFaceOrRaceNode(string nodeName, string workerName, string debugLabel)
        {
            return ContainsAny(nodeName, "Eye", "Eyeball", "Lid", "Brow", "Mouth", "Face", "Skin", "Ear", "Horn", "Tail", "Wing", "HeadAddon")
                || ContainsAny(workerName, "Facial", "Face", "Eye", "Brow", "Mouth", "Ear", "Horn", "Tail", "BodyAddon")
                || ContainsAny(debugLabel, "Eyeball", "Eyelid", "Eyebrow", "Mouth", "Facial", "Ear", "Horn", "Tail");
        }

        private static bool ContainsAny(string haystack, params string[] needles)
        {
            if (string.IsNullOrEmpty(haystack))
            {
                return false;
            }

            for (int i = 0; i < needles.Length; i++)
            {
                if (haystack.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Detects horizontally flipped RimWorld quads (e.g. MeshPool.plane10Flip for West facing)
        /// so top-left relief lighting stays consistent in world space across all 4 rotations.
        /// Cached once per unique Mesh.
        /// </summary>
        internal static bool IsMeshFlippedX(Mesh mesh)
        {
            if (mesh == null)
            {
                return false;
            }

            lock (Gate)
            {
                bool cached;
                if (MeshFlipCache.TryGetValue(mesh, out cached))
                {
                    return cached;
                }
            }

            if (!UnityData.IsInMainThread)
            {
                return false;
            }

            bool flipped = false;
            try
            {
                Vector3[] verts = mesh.vertices;
                Vector2[] uvs = mesh.uv;
                if (verts != null && uvs != null && verts.Length >= 2 && verts.Length == uvs.Length)
                {
                    int minIdx = 0;
                    int maxIdx = 0;
                    for (int i = 1; i < verts.Length; i++)
                    {
                        if (verts[i].x < verts[minIdx].x) minIdx = i;
                        if (verts[i].x > verts[maxIdx].x) maxIdx = i;
                    }

                    if (verts[maxIdx].x - verts[minIdx].x > 0.0001f)
                    {
                        flipped = uvs[maxIdx].x < uvs[minIdx].x;
                    }
                }
            }
            catch
            {
                flipped = false;
            }

            lock (Gate)
            {
                MeshFlipCache[mesh] = flipped;
            }

            return flipped;
        }

        internal static Texture GetReliefTexture(Texture source, AsfrReliefNodeKind kind, bool flipX)
        {
            if (source == null || kind == AsfrReliefNodeKind.None)
            {
                return source;
            }

            AsfrReliefCacheKey key = new AsfrReliefCacheKey(source, kind, flipX);
            lock (Gate)
            {
                Texture2D cached;
                if (ReliefTextureCache.TryGetValue(key, out cached) && cached != null)
                {
                    return cached;
                }
            }

            if (!UnityData.IsInMainThread)
            {
                return source;
            }

            Texture2D built = AnalyzeAndBuildReliefOnMainThread(source, kind, flipX);
            if (built == null)
            {
                return source;
            }

            lock (Gate)
            {
                Texture2D existing;
                if (ReliefTextureCache.TryGetValue(key, out existing) && existing != null)
                {
                    UnityEngine.Object.Destroy(built);
                    return existing;
                }

                ReliefTextureCache[key] = built;
                return built;
            }
        }

        private static Texture2D AnalyzeAndBuildReliefOnMainThread(
            Texture source,
            AsfrReliefNodeKind kind,
            bool flipX)
        {
            int w = Mathf.Clamp(source.width, 16, 512);
            int h = Mathf.Clamp(source.height, 16, 512);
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

                Color[] srcPixels = readable.GetPixels();
                return BuildReliefTexture(srcPixels, w, h, kind, flipX, source.name);
            }
            catch (Exception ex)
            {
                Log.WarningOnce(
                    "[ASFR][U01-Relief] Relief build fallback for "
                    + (source.name ?? "unnamed") + ": " + ex.GetType().Name + ": " + ex.Message,
                    ("ASFR_ReliefFallback_" + (source.name ?? "unnamed")).GetHashCode());
                return null;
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

        private static Texture2D BuildReliefTexture(
            Color[] src,
            int w,
            int h,
            AsfrReliefNodeKind kind,
            bool flipX,
            string sourceName)
        {
            int n = w * h;
            float[] alpha = new float[n];
            float[] feat = new float[n];
            float[] dist = new float[n];

            // Node-role sculpting parameters:
            // - Head / FacialDetail: crisp engraved eyelids, brows, pupils, mouth lines; zero black ink.
            // - Attachment (ears/horns/tails): pronounced 3D bevel dome + engraved inner-ear folds/horn ridges.
            // - Hair: sculpted strands with gentle volume separation from face.
            // - Body: smooth anatomical bas-relief.
            float chromaWeight;
            float domeWeight;
            float reliefStrength;
            float baseMin;
            float baseMax;
            float bevelRadius;
            float outerRimDarken;

            switch (kind)
            {
                case AsfrReliefNodeKind.Head:
                    chromaWeight = 0.18f;
                    domeWeight = 0.24f;
                    reliefStrength = 0.44f;
                    baseMin = 0.37f;
                    baseMax = 0.86f;
                    bevelRadius = Mathf.Max(3f, w / 28f);
                    outerRimDarken = 0.05f;
                    break;
                case AsfrReliefNodeKind.FacialDetail:
                    chromaWeight = 0.22f;
                    domeWeight = 0.18f;
                    reliefStrength = 0.44f;
                    baseMin = 0.35f;
                    baseMax = 0.85f;
                    bevelRadius = Mathf.Max(2f, w / 42f);
                    outerRimDarken = 0.04f;
                    break;
                case AsfrReliefNodeKind.Attachment:
                    chromaWeight = 0.20f;
                    domeWeight = 0.44f;
                    reliefStrength = 0.56f;
                    baseMin = 0.40f;
                    baseMax = 0.84f;
                    bevelRadius = Mathf.Max(3f, w / 22f);
                    outerRimDarken = 0.06f;
                    break;
                case AsfrReliefNodeKind.Hair:
                    chromaWeight = 0.08f;
                    domeWeight = 0.32f;
                    reliefStrength = 0.36f;
                    baseMin = 0.40f;
                    baseMax = 0.79f;
                    bevelRadius = Mathf.Max(2.5f, w / 32f);
                    outerRimDarken = 0.05f;
                    break;
                default: // Body
                    chromaWeight = 0.06f;
                    domeWeight = 0.36f;
                    reliefStrength = 0.30f;
                    baseMin = 0.46f;
                    baseMax = 0.85f;
                    bevelRadius = Mathf.Max(3f, w / 26f);
                    outerRimDarken = 0.05f;
                    break;
            }

            const float inf = 1e5f;
            for (int i = 0; i < n; i++)
            {
                Color c = src[i];
                float a = c.a;
                alpha[i] = a;
                if (a <= 0.08f)
                {
                    dist[i] = 0f;
                    feat[i] = 0.5f;
                    continue;
                }

                float lum = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
                float cMax = c.r > c.g ? (c.r > c.b ? c.r : c.b) : (c.g > c.b ? c.g : c.b);
                float cMin = c.r < c.g ? (c.r < c.b ? c.r : c.b) : (c.g < c.b ? c.g : c.b);
                float sat = cMax - cMin;
                feat[i] = Mathf.Clamp01(lum - sat * chromaWeight);
                dist[i] = inf;
            }

            // Two-pass Chamfer distance transform from silhouette boundary for smooth 3D bevel dome.
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int idx = row + x;
                    float d = dist[idx];
                    if (d <= 0f)
                    {
                        continue;
                    }

                    if (x == 0 || y == 0)
                    {
                        d = 1f;
                    }
                    else
                    {
                        float dLeft = dist[idx - 1] + 1f;
                        float dDown = dist[idx - w] + 1f;
                        float dDiag = dist[idx - w - 1] + 1.414f;
                        if (dLeft < d) d = dLeft;
                        if (dDown < d) d = dDown;
                        if (dDiag < d) d = dDiag;
                        if (x + 1 < w)
                        {
                            float dDiagR = dist[idx - w + 1] + 1.414f;
                            if (dDiagR < d) d = dDiagR;
                        }
                    }

                    dist[idx] = d;
                }
            }

            for (int y = h - 1; y >= 0; y--)
            {
                int row = y * w;
                for (int x = w - 1; x >= 0; x--)
                {
                    int idx = row + x;
                    float d = dist[idx];
                    if (d <= 0f)
                    {
                        continue;
                    }

                    if (x == w - 1 || y == h - 1)
                    {
                        if (1f < d) d = 1f;
                    }
                    else
                    {
                        float dRight = dist[idx + 1] + 1f;
                        float dUp = dist[idx + w] + 1f;
                        float dDiag = dist[idx + w + 1] + 1.414f;
                        if (dRight < d) d = dRight;
                        if (dUp < d) d = dUp;
                        if (dDiag < d) d = dDiag;
                        if (x > 0)
                        {
                            float dDiagL = dist[idx + w - 1] + 1.414f;
                            if (dDiagL < d) d = dDiagL;
                        }
                    }

                    dist[idx] = d;
                }
            }

            // Build height field H(x, y) combining engraved feature luminance and 3D bevel dome.
            float[] height = new float[n];
            float invBevel = 1f / Mathf.Max(1f, bevelRadius);
            float featWeight = 1f - domeWeight;
            for (int i = 0; i < n; i++)
            {
                if (alpha[i] <= 0.08f)
                {
                    height[i] = 0f;
                    continue;
                }

                float dn = Mathf.Clamp01(dist[i] * invBevel);
                // Smooth rounded bevel curve: steeper near rim, plateau toward center.
                float dome = Mathf.Sqrt(dn * (2f - dn));
                height[i] = featWeight * feat[i] + domeWeight * dome;
            }

            // Consistent top-left illumination in screen space (+y is up in Unity UV).
            // Flip horizontal light direction on horizontally flipped meshes (West facing).
            float lx = flipX ? 0.56f : -0.56f;
            float ly = 0.828f;

            Color[] dst = new Color[n];
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                int yDown = y > 0 ? y - 1 : 0;
                int yUp = y + 1 < h ? y + 1 : h - 1;
                for (int x = 0; x < w; x++)
                {
                    int idx = row + x;
                    float a = alpha[idx];
                    if (a <= 0.04f)
                    {
                        dst[idx] = new Color(0f, 0f, 0f, 0f);
                        continue;
                    }

                    int xLeft = x > 0 ? x - 1 : 0;
                    int xRight = x + 1 < w ? x + 1 : w - 1;

                    float hc = height[idx];
                    float hTL = SampleOpaqueHeight(height, alpha, yUp * w + xLeft, hc);
                    float hTC = SampleOpaqueHeight(height, alpha, yUp * w + x, hc);
                    float hTR = SampleOpaqueHeight(height, alpha, yUp * w + xRight, hc);
                    float hML = SampleOpaqueHeight(height, alpha, row + xLeft, hc);
                    float hMR = SampleOpaqueHeight(height, alpha, row + xRight, hc);
                    float hBL = SampleOpaqueHeight(height, alpha, yDown * w + xLeft, hc);
                    float hBC = SampleOpaqueHeight(height, alpha, yDown * w + x, hc);
                    float hBR = SampleOpaqueHeight(height, alpha, yDown * w + xRight, hc);

                    // 3x3 Sobel gradient normalized to [-1..1] scale.
                    float gx = ((hTR + 2f * hMR + hBR) - (hTL + 2f * hML + hBL)) * 0.25f;
                    float gy = ((hTL + 2f * hTC + hTR) - (hBL + 2f * hBC + hBR)) * 0.25f;

                    // Raised ridge slope facing top-left light -> positive (lit);
                    // recessed eyelid groove upper wall / back-lit slope -> negative (shadowed).
                    float slope = (-gx * lx) + (-gy * ly);
                    float relief = (slope / (1f + Mathf.Abs(slope) * 1.5f)) * reliefStrength;

                    // Compress feature tone onto carved same-material band (no black ink, no white washout).
                    float f = feat[idx];
                    float shaped = f * f * (3f - 2f * f);
                    float tone = Mathf.Lerp(baseMin, baseMax, shaped);

                    // Gentle sculpted rim definition right at outer contour.
                    if (dist[idx] <= 1.5f)
                    {
                        tone -= outerRimDarken;
                    }

                    float outL = Mathf.Clamp(tone + relief, 0.28f, 0.99f);
                    dst[idx] = new Color(outL, outL, outL, a);
                }
            }

            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.name = "ASFR_Relief_" + kind + (flipX ? "_F_" : "_") + (sourceName ?? "Human");
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            AsfrUnityCompat.MarkHideAndDontSave(tex);
            tex.SetPixels(dst);
            tex.Apply(false, true);
            return tex;
        }

        private static float SampleOpaqueHeight(float[] height, float[] alpha, int idx, float fallback)
        {
            return alpha[idx] > 0.12f ? height[idx] : fallback * 0.55f;
        }
    }

    /// <summary>
    /// Guarantees that any PawnRenderNodeWorker (vanilla, Biotech, HAR, or third-party face mod)
    /// drawing one of ASFR's sculpted overlay materials stamps the statue material's exact
    /// primary/secondary CutoutComplex colors into the MaterialPropertyBlock instead of leaking
    /// skin/hair/iris/gene colors onto the carved relief.
    /// </summary>
    [HarmonyPatch(typeof(PawnRenderNodeWorker), nameof(PawnRenderNodeWorker.GetMaterialPropertyBlock))]
    internal static class Patch_AsfrSculptedMaterialPropertyBlock
    {
        [HarmonyPostfix]
        private static void Postfix(
            Material material,
            PawnDrawParms parms,
            ref MaterialPropertyBlock __result)
        {
            if (__result == null || material == null)
            {
                return;
            }

            AsfrSculptedMaterialPalette palette;
            if (!AsfrHumanReliefPipeline.TryGetSculptedPalette(material, out palette))
            {
                return;
            }

            Color tint = parms.tint;
            __result.SetColor(ShaderPropertyIDs.Color, palette.Primary * tint);
            __result.SetColor(ShaderPropertyIDs.ColorTwo, palette.Secondary * tint);
        }
    }
}
