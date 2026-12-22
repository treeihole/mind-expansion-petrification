using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    public enum AsfrAnimalVisualMode
    {
        BaselineA = 0,
        SilhouetteCropB = 1,
        SculptedMaterialC = 2
    }

    public struct AsfrSpriteSilhouette
    {
        public bool valid;
        public float uMin;
        public float uMax;
        public float vMin;
        public float vMax;
        public int width;
        public int height;
        public int opaquePixels;

        public float HeightSpan => Mathf.Max(0.01f, vMax - vMin);
        public float WidthSpan => Mathf.Max(0.01f, uMax - uMin);

        public static AsfrSpriteSilhouette Full => new AsfrSpriteSilhouette
        {
            valid = false,
            uMin = 0f,
            uMax = 1f,
            vMin = 0f,
            vMax = 1f,
            width = 0,
            height = 0,
            opaquePixels = 0
        };
    }

    /// <summary>
    /// Main-thread-prewarmed visual pipeline for animal solidification overlays.
    /// Computes per-texture opaque silhouette bounds (solving empty-canvas margin
    /// invisibility on horizontal/elongated animals) and optional sculpted grayscale
    /// statue base textures (solving white-fur washout and raw fur-line bleed-through)
    /// once per unique sprite on the main thread, with zero per-frame allocations
    /// and strict off-main-thread fallback guards.
    /// </summary>
    public static class AsfrAnimalVisualPipeline
    {
        private static readonly int[] QuantizedSteps = { 25, 35, 45, 55, 65, 75, 85, 95 };
        private static readonly object Gate = new object();

        private static readonly Dictionary<Texture, AsfrSpriteSilhouette> SilhouetteCache =
            new Dictionary<Texture, AsfrSpriteSilhouette>();

        private static readonly Dictionary<Texture, Texture2D> SculptedTextureCache =
            new Dictionary<Texture, Texture2D>();

        private static readonly Dictionary<Mesh, Dictionary<long, Mesh>> SilhouetteMeshCache =
            new Dictionary<Mesh, Dictionary<long, Mesh>>();

        /// <summary>
        /// Active animal visual mode. Defaults to SculptedMaterialC (full 36-V fix).
        /// Visual A/B/C harness may toggle this on the main thread between frames.
        /// </summary>
        public static AsfrAnimalVisualMode ActiveMode = AsfrAnimalVisualMode.SculptedMaterialC;

        public static void PrewarmGraphic(Graphic graphic)
        {
            if (graphic == null || !UnityData.IsInMainThread)
            {
                return;
            }

            foreach (Rot4 rot in Rot4.AllRotations)
            {
                Material mat = graphic.MatAt(rot);
                if (mat == null || mat.mainTexture == null)
                {
                    continue;
                }

                EnsureTextureAnalyzedOnMainThread(mat.mainTexture);
            }
        }

        internal static void PrewarmMeshes(GraphicMeshSet meshSet, Graphic graphic)
        {
            if (meshSet == null || !UnityData.IsInMainThread)
            {
                return;
            }

            foreach (Rot4 rot in Rot4.AllRotations)
            {
                Mesh baseMesh = meshSet.MeshAt(rot);
                if (baseMesh == null)
                {
                    continue;
                }

                Texture tex = null;
                if (graphic != null)
                {
                    Material mat = graphic.MatAt(rot);
                    if (mat != null)
                    {
                        tex = mat.mainTexture;
                    }
                }

                AsfrSpriteSilhouette bounds = tex != null
                    ? GetSilhouette(tex)
                    : AsfrSpriteSilhouette.Full;

                for (int i = 0; i < QuantizedSteps.Length; i++)
                {
                    GetSilhouetteCroppedMesh(baseMesh, bounds, QuantizedSteps[i]);
                }
            }
        }

        public static AsfrSpriteSilhouette GetSilhouette(Texture texture)
        {
            if (texture == null)
            {
                return AsfrSpriteSilhouette.Full;
            }

            lock (Gate)
            {
                AsfrSpriteSilhouette cached;
                if (SilhouetteCache.TryGetValue(texture, out cached))
                {
                    return cached;
                }
            }

            if (!UnityData.IsInMainThread)
            {
                return AsfrSpriteSilhouette.Full;
            }

            EnsureTextureAnalyzedOnMainThread(texture);
            lock (Gate)
            {
                AsfrSpriteSilhouette cached;
                if (SilhouetteCache.TryGetValue(texture, out cached))
                {
                    return cached;
                }
            }

            return AsfrSpriteSilhouette.Full;
        }

        internal static Texture GetSculptedMainTexture(Texture source)
        {
            if (source == null || ActiveMode != AsfrAnimalVisualMode.SculptedMaterialC)
            {
                return source;
            }

            lock (Gate)
            {
                Texture2D cached;
                if (SculptedTextureCache.TryGetValue(source, out cached) && cached != null)
                {
                    return cached;
                }
            }

            if (!UnityData.IsInMainThread)
            {
                return source;
            }

            EnsureTextureAnalyzedOnMainThread(source);
            lock (Gate)
            {
                Texture2D cached;
                if (SculptedTextureCache.TryGetValue(source, out cached) && cached != null)
                {
                    return cached;
                }
            }

            return source;
        }

        internal static int QuantizedCoveragePercent(Hediff_AsfrSolidification solid)
        {
            if (solid == null)
            {
                return 100;
            }

            if (solid.IsFullySealed || solid.Severity >= 0.999f)
            {
                return 100;
            }

            // Map [0.05..0.99] smoothly onto [25..95] quantized in 10% steps so
            // 15% severity already shows ~35% of the real visible animal silhouette.
            float raw = 22f + Mathf.Clamp01(solid.Severity) * 78f;
            int best = 25;
            float bestDist = float.MaxValue;
            for (int i = 0; i < QuantizedSteps.Length; i++)
            {
                float d = Mathf.Abs(raw - QuantizedSteps[i]);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = QuantizedSteps[i];
                }
            }

            return best;
        }

        internal static Mesh GetAnimalMesh(
            Mesh baseMesh,
            Graphic graphic,
            Rot4 facing,
            Hediff_AsfrSolidification solid)
        {
            if (baseMesh == null || solid == null)
            {
                return baseMesh;
            }

            if (ActiveMode == AsfrAnimalVisualMode.BaselineA)
            {
                int stage = Mathf.Clamp(solid.CurStageIndex, 0, 3);
                int pct = AsfrRenderNode_Body.CoveragePercentForStage(stage);
                return pct >= 100 ? baseMesh : AsfrRenderMeshCache.GetCropped(baseMesh, pct);
            }

            int percent = QuantizedCoveragePercent(solid);
            if (percent >= 100)
            {
                return baseMesh;
            }

            Texture tex = null;
            if (graphic != null)
            {
                Material mat = graphic.MatAt(facing);
                if (mat != null)
                {
                    tex = mat.mainTexture;
                }
            }

            AsfrSpriteSilhouette bounds = tex != null
                ? GetSilhouette(tex)
                : AsfrSpriteSilhouette.Full;

            return GetSilhouetteCroppedMesh(baseMesh, bounds, percent);
        }

        private static Mesh GetSilhouetteCroppedMesh(
            Mesh source,
            AsfrSpriteSilhouette bounds,
            int percent)
        {
            if (source == null || percent >= 100)
            {
                return source;
            }

            float vMin = bounds.valid ? bounds.vMin : 0f;
            float vMax = bounds.valid ? bounds.vMax : 1f;
            int qMin = Mathf.Clamp(Mathf.RoundToInt(vMin * 100f), 0, 99);
            int qMax = Mathf.Clamp(Mathf.RoundToInt(vMax * 100f), qMin + 1, 100);
            long key = ((long)qMin << 16) | ((long)qMax << 8) | (uint)percent;

            lock (Gate)
            {
                Dictionary<long, Mesh> byKey;
                if (!SilhouetteMeshCache.TryGetValue(source, out byKey))
                {
                    byKey = new Dictionary<long, Mesh>();
                    SilhouetteMeshCache[source] = byKey;
                }

                Mesh cached;
                if (byKey.TryGetValue(key, out cached) && cached != null)
                {
                    return cached;
                }

                if (!UnityData.IsInMainThread)
                {
                    return source;
                }

                Mesh created = CreateSilhouetteCroppedMesh(source, qMin / 100f, qMax / 100f, percent);
                byKey[key] = created;
                return created;
            }
        }

        private static Mesh CreateSilhouetteCroppedMesh(
            Mesh source,
            float vMin,
            float vMax,
            int percent)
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
                if (vertices[i].z < minZ) minZ = vertices[i].z;
                if (vertices[i].z > maxZ) maxZ = vertices[i].z;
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
            float frac = Mathf.Clamp01(percent / 100f);

            // Map fraction strictly inside the visible silhouette [vMin, vMax].
            // Keep bottom at minZ/bottomV (transparent padding below vMin is invisible anyway)
            // and place the cut line at cutNorm = vMin + (vMax - vMin) * frac.
            float cutNorm = Mathf.Clamp01(vMin + (vMax - vMin) * frac);
            float newZ = minZ + (maxZ - minZ) * cutNorm;
            float newTopV = bottomV + (topV - bottomV) * cutNorm;

            for (int i = 0; i < vertices.Length; i++)
            {
                if (Mathf.Abs(vertices[i].z - maxZ) < 0.0001f)
                {
                    Vector3 v = vertices[i];
                    v.z = newZ;
                    vertices[i] = v;
                    Vector2 uv = uvs[i];
                    uv.y = newTopV;
                    uvs[i] = uv;
                }
            }

            Mesh cropped = new Mesh
            {
                name = "ASFR_AnimalCrop_" + percent,
                vertices = vertices,
                uv = uvs,
                triangles = triangles
            };
            AsfrUnityCompat.MarkHideAndDontSave(cropped);
            cropped.RecalculateBounds();
            cropped.RecalculateNormals();
            return cropped;
        }

        private static void EnsureTextureAnalyzedOnMainThread(Texture source)
        {
            if (source == null || !UnityData.IsInMainThread)
            {
                return;
            }

            lock (Gate)
            {
                if (SilhouetteCache.ContainsKey(source) && SculptedTextureCache.ContainsKey(source))
                {
                    return;
                }
            }

            int w = Mathf.Clamp(source.width, 16, 256);
            int h = Mathf.Clamp(source.height, 16, 256);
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
                AsfrSpriteSilhouette bounds = ComputeSilhouetteBounds(srcPixels, w, h);
                Texture2D sculpted = BuildSculptedTexture(srcPixels, w, h, source.name);

                lock (Gate)
                {
                    SilhouetteCache[source] = bounds;
                    if (sculpted != null)
                    {
                        SculptedTextureCache[source] = sculpted;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR][36-V] Texture analysis fallback for "
                    + (source.name ?? "unnamed") + ": " + ex.GetType().Name + ": " + ex.Message);
                lock (Gate)
                {
                    if (!SilhouetteCache.ContainsKey(source))
                    {
                        SilhouetteCache[source] = AsfrSpriteSilhouette.Full;
                    }
                }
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

        private static AsfrSpriteSilhouette ComputeSilhouetteBounds(Color[] pixels, int w, int h)
        {
            int minX = w;
            int maxX = -1;
            int minY = h;
            int maxY = -1;
            int opaque = 0;

            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    if (pixels[row + x].a > 0.15f)
                    {
                        opaque++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (opaque < 8 || maxX <= minX || maxY <= minY)
            {
                return AsfrSpriteSilhouette.Full;
            }

            return new AsfrSpriteSilhouette
            {
                valid = true,
                uMin = (float)minX / w,
                uMax = (float)(maxX + 1) / w,
                vMin = (float)minY / h,
                vMax = (float)(maxY + 1) / h,
                width = w,
                height = h,
                opaquePixels = opaque
            };
        }

        private static Texture2D BuildSculptedTexture(Color[] src, int w, int h, string sourceName)
        {
            int n = w * h;
            float[] lum = new float[n];
            for (int i = 0; i < n; i++)
            {
                Color c = src[i];
                lum[i] = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
            }

            Color[] dst = new Color[n];
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int idx = row + x;
                    Color p = src[idx];
                    if (p.a <= 0.05f)
                    {
                        dst[idx] = new Color(0f, 0f, 0f, 0f);
                        continue;
                    }

                    bool isOuterEdge = false;
                    if (x == 0 || x == w - 1 || y == 0 || y == h - 1
                        || src[idx - 1].a < 0.15f
                        || src[idx + 1].a < 0.15f
                        || src[idx - w].a < 0.15f
                        || src[idx + w].a < 0.15f)
                    {
                        isOuterEdge = true;
                    }

                    float l = lum[idx];
                    bool isDarkFeature = l < 0.20f;

                    float outL;
                    if (isDarkFeature || (isOuterEdge && l < 0.38f))
                    {
                        // Softly preserve outer contour, eyes and dark horn/hoof accents
                        // without harsh raw black ink bleed-through.
                        float t = Mathf.Clamp01(l / 0.38f);
                        outL = Mathf.Lerp(0.28f, 0.48f, t);
                    }
                    else
                    {
                        // 5x5 alpha-weighted interior blur to soften fine fur strokes
                        // and compress white/dark fur into a solid carved-statue tonal band.
                        float sum = 0f;
                        float weight = 0f;
                        int y0 = Math.Max(0, y - 2);
                        int y1 = Math.Min(h - 1, y + 2);
                        int x0 = Math.Max(0, x - 2);
                        int x1 = Math.Min(w - 1, x + 2);
                        for (int ny = y0; ny <= y1; ny++)
                        {
                            int nRow = ny * w;
                            for (int nx = x0; nx <= x1; nx++)
                            {
                                int nIdx = nRow + nx;
                                float na = src[nIdx].a;
                                if (na < 0.25f) continue;
                                float nl = lum[nIdx];
                                float kw = nl < 0.20f ? 0.20f : 1f;
                                sum += nl * kw;
                                weight += kw;
                            }
                        }

                        float blurred = weight > 0.001f ? sum / weight : l;
                        float smoothed = Mathf.Lerp(blurred, l, 0.20f);
                        float norm = Mathf.Clamp01((smoothed - 0.12f) / 0.85f);
                        float sCurve = norm * norm * (3f - 2f * norm);
                        // Sculpted stone/metal tonal band [0.54 .. 0.80]:
                        // eliminates pure-white Thrumbo washout while giving solid material body.
                        outL = 0.54f + 0.26f * sCurve;
                    }

                    dst[idx] = new Color(outL, outL, outL, p.a);
                }
            }

            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.name = "ASFR_Sculpted_" + (sourceName ?? "Animal");
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            AsfrUnityCompat.MarkHideAndDontSave(tex);
            tex.SetPixels(dst);
            tex.Apply(false, true);
            return tex;
        }
    }
}
