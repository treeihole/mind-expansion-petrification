using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Visual polish requested by Mr.G: when a Pawn is undergoing solidification
    /// (either actively scanned in a Solidification Ring or carrying an active
    /// Hediff_AsfrSolidification), color its map name label progressively from
    /// left to right using the solidification material's display color.
    /// Does not mutate Pawn.Name or affect saves.
    /// </summary>
    [HarmonyPatch(
        typeof(GenMapUI),
        nameof(GenMapUI.DrawPawnLabel),
        new[]
        {
            typeof(Pawn),
            typeof(Vector2),
            typeof(float),
            typeof(float),
            typeof(Dictionary<string, string>),
            typeof(GameFont),
            typeof(bool),
            typeof(bool)
        })]
    internal static class Patch_AsfrPawnLabelSolidificationGradient
    {
        private static readonly Color BaseTextColor = Color.white;

        [HarmonyPrefix]
        private static bool Prefix(
            Pawn pawn,
            Vector2 pos,
            float alpha,
            float truncateToWidth,
            Dictionary<string, string> truncatedLabelsCache,
            GameFont font,
            bool alwaysDrawBg,
            bool alignCenter)
        {
            if (pawn == null || alpha <= 0.01f)
            {
                return true;
            }

            float progress01;
            string materialDefName;
            if (!TryGetSolidificationLabelProgress(pawn, out progress01, out materialDefName))
            {
                return true;
            }

            try
            {
                string rawLabel = pawn.LabelShortCap;
                if (string.IsNullOrEmpty(rawLabel))
                {
                    return true;
                }

                GameFont prevFont = Text.Font;
                Color prevColor = GUI.color;
                try
                {
                    Text.Font = font;
                    string plainLabel = rawLabel.Truncate(truncateToWidth, truncatedLabelsCache);
                    if (string.IsNullOrEmpty(plainLabel))
                    {
                        return true;
                    }

                    Vector2 size = Text.CalcSize(plainLabel);
                    float bgWidth = Mathf.Max(size.x + 8f, 20f);
                    float bgHeight = size.y + 2f;
                    Rect bgRect = alignCenter
                        ? new Rect(pos.x - bgWidth * 0.5f, pos.y - 2f, bgWidth, bgHeight)
                        : new Rect(pos.x - 4f, pos.y - 2f, bgWidth, bgHeight);

                    if (alwaysDrawBg || pawn.Spawned)
                    {
                        GUI.color = new Color(1f, 1f, 1f, alpha);
                        GUI.DrawTexture(bgRect, TexUI.GrayTextBG);
                    }

                    Color matColor = ResolveReadableMaterialColor(materialDefName);
                    string richLabel = BuildLeftToRightRichLabel(plainLabel, progress01, BaseTextColor, matColor);

                    GUI.color = new Color(1f, 1f, 1f, alpha);
                    float labelX = alignCenter ? (pos.x - size.x * 0.5f) : pos.x;
                    Rect labelRect = new Rect(labelX, pos.y - 2f, size.x + 12f, bgHeight + 4f);
                    Widgets.Label(labelRect, richLabel);
                }
                finally
                {
                    Text.Font = prevFont;
                    GUI.color = prevColor;
                }

                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool TryGetSolidificationLabelProgress(
            Pawn pawn,
            out float progress01,
            out string materialDefName)
        {
            progress01 = 0f;
            materialDefName = null;

            Building_AsfrSolidificationRing ring;
            AsfrRingRenderState state;
            if (AsfrRingVisualPipeline.TryGetActivePreviewForPawn(pawn, out ring, out state)
                && state.PreviewActive
                && state.WorkProgress01 > 0.001f)
            {
                progress01 = Mathf.Clamp01(state.WorkProgress01);
                materialDefName = state.MaterialDefName;
                return true;
            }

            Hediff_AsfrSolidification solid;
            if (AsfrApi.TryGet(pawn, out solid) && solid != null && solid.Severity > 0.001f)
            {
                progress01 = Mathf.Clamp01(solid.Severity);
                materialDefName = solid.MaterialDefName;
                return true;
            }

            return false;
        }

        private static Color ResolveReadableMaterialColor(string materialDefName)
        {
            Color c = new Color(0.92f, 0.78f, 0.32f, 1f);
            if (!string.IsNullOrEmpty(materialDefName))
            {
                AsfrMaterialDef def = DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(materialDefName);
                if (def != null)
                {
                    Color resolved = def.ResolvedInfo != null ? def.ResolvedInfo.DisplayColor : def.baseColor;
                    if (resolved.a > 0.01f)
                    {
                        c = resolved;
                    }
                }
            }

            // Ensure dark stones/metals remain clearly legible on the dark name plate
            // while preserving their hue.
            float lum = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
            if (lum < 0.48f)
            {
                float lift = Mathf.Clamp01((0.48f - lum) * 1.15f);
                c = Color.Lerp(c, Color.white, lift);
            }

            c.a = 1f;
            return c;
        }

        private static string BuildLeftToRightRichLabel(
            string text,
            float progress01,
            Color baseColor,
            Color targetColor)
        {
            int len = text.Length;
            if (len <= 0)
            {
                return text;
            }

            float scaled = Mathf.Clamp01(progress01) * len;
            StringBuilder sb = new StringBuilder(len * 24);
            for (int i = 0; i < len; i++)
            {
                float t = Mathf.Clamp01(scaled - i);
                Color chColor = Color.Lerp(baseColor, targetColor, t);
                sb.Append("<color=#");
                sb.Append(ColorUtility.ToHtmlStringRGB(chColor));
                sb.Append('>');
                sb.Append(text[i]);
                sb.Append("</color>");
            }

            return sb.ToString();
        }
    }
}
