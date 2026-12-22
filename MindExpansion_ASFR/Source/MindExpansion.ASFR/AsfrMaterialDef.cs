using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    public enum AsfrMaterialSurfaceKind
    {
        Auto = 0,
        Stone = 1,
        Metal = 2,
        Crystal = 3
    }

    public sealed class AsfrResolvedMaterialInfo
    {
        public bool HasVanillaStuff;
        public bool UsedFallback;
        public ThingDef StuffDef;
        public string StuffDefName;
        public AsfrMaterialSurfaceKind EffectiveSurfaceKind;
        public Color DisplayColor;
        public float UnitMarketValue;
        public float MarketValueFactor;
        public float BeautyOffset;
        public float BeautyFactor;
        public float DurabilityFactor;
        public bool SmallVolume;
        public float ReferenceLargeSculptureBeauty;
    }

    public class AsfrMaterialDef : Def
    {
        public Color baseColor = Color.white;
        public Color veinColor = new Color(0.72f, 0.74f, 0.78f, 1f);
        public Color highlightColor = Color.white;
        public Color frostColor = new Color(0.72f, 0.92f, 0.96f, 1f);
        public float veinStrength = 0.45f;
        public float frostStrength = 0.0f;
        public float metallicSheen = 0.0f;
        public float patternScale = 3.0f;
        public float pedestalHeight = 0.18f;
        public string labelKey;
        public string descriptionKey;

        // Optional vanilla RimWorld stuff ThingDef defName (e.g. BlocksMarble, Gold).
        // Must resolve to a valid IsStuff ThingDef with stuffProps; rock/chunk/terrain defs are rejected.
        public string stuffDefName;
        public AsfrMaterialSurfaceKind surfaceKind = AsfrMaterialSurfaceKind.Auto;
        public bool naturalStandardPool;

        [Unsaved(false)]
        private AsfrResolvedMaterialInfo cachedInfo;

        public AsfrResolvedMaterialInfo ResolvedInfo
        {
            get
            {
                if (cachedInfo == null)
                {
                    cachedInfo = ResolveStuffInfoInternal();
                }

                return cachedInfo;
            }
        }

        public static void PrewarmAllStuffInfo()
        {
            IReadOnlyList<AsfrMaterialDef> defs = DefDatabase<AsfrMaterialDef>.AllDefsListForReading;
            if (defs == null)
            {
                return;
            }

            for (int i = 0; i < defs.Count; i++)
            {
                AsfrMaterialDef def = defs[i];
                if (def != null)
                {
                    def.cachedInfo = def.ResolveStuffInfoInternal();
                }
            }
        }

        public static AsfrResolvedMaterialInfo TestResolveStuffDef(string candidateStuffDefName, Color fallbackColor)
        {
            AsfrMaterialDef probe = new AsfrMaterialDef
            {
                defName = "MEASFR_Probe_" + (candidateStuffDefName ?? "null"),
                stuffDefName = candidateStuffDefName,
                baseColor = fallbackColor
            };
            return probe.ResolveStuffInfoInternal();
        }

        private AsfrResolvedMaterialInfo ResolveStuffInfoInternal()
        {
            AsfrResolvedMaterialInfo info = new AsfrResolvedMaterialInfo
            {
                HasVanillaStuff = false,
                UsedFallback = false,
                StuffDef = null,
                StuffDefName = stuffDefName,
                EffectiveSurfaceKind = InferFallbackSurfaceKind(),
                DisplayColor = baseColor,
                UnitMarketValue = 0f,
                MarketValueFactor = 1f,
                BeautyOffset = 0f,
                BeautyFactor = 1f,
                DurabilityFactor = 1f,
                SmallVolume = false,
                ReferenceLargeSculptureBeauty = 100f
            };
            info.DisplayColor.a = 1f;

            if (string.IsNullOrEmpty(stuffDefName))
            {
                return info;
            }

            ThingDef stuff = DefDatabase<ThingDef>.GetNamedSilentFail(stuffDefName);
            if (stuff == null || !stuff.IsStuff || stuff.stuffProps == null)
            {
                info.UsedFallback = true;
                int keyHash = ("MEASFR_StuffFallback_" + (defName ?? "") + "_" + stuffDefName).GetHashCode();
                Log.WarningOnce(
                    "[ASFR] Material '" + defName + "' failed to resolve vanilla stuffDefName '"
                    + stuffDefName + "' (missing or not a valid stuff with stuffProps; rock/chunk/terrain defs are invalid). Falling back to local definition.",
                    keyHash);
                return info;
            }

            // Use vanilla SculptureLarge's BuildableDef.GetColorForStuff(stuff) so living statues
            // anchor directly to the exact same vanilla sculpture color path.
            ThingDef sculptureRef = DefDatabase<ThingDef>.GetNamedSilentFail("SculptureLarge");
            Color stuffColor = sculptureRef != null
                ? sculptureRef.GetColorForStuff(stuff)
                : stuff.stuffProps.color;
            stuffColor.a = 1f;

            StuffProperties sp = stuff.stuffProps;
            float beautyOffset = sp.statOffsets != null
                ? sp.statOffsets.GetStatOffsetFromList(StatDefOf.Beauty)
                : 0f;
            float beautyFactor = sp.statFactors != null
                ? sp.statFactors.GetStatFactorFromList(StatDefOf.Beauty)
                : 1f;
            float durabilityFactor = sp.statFactors != null
                ? sp.statFactors.GetStatFactorFromList(StatDefOf.MaxHitPoints)
                : 1f;
            float mvFactor = sp.statFactors != null
                ? sp.statFactors.GetStatFactorFromList(StatDefOf.MarketValue)
                : 1f;

            // Follow vanilla Building_Art (SculptureLarge base Beauty = 100) single calculation:
            // (base + stuffOffset) * stuffFactor, avoiding any double multiplication.
            float baseLargeBeauty = sculptureRef != null
                ? sculptureRef.GetStatValueAbstract(StatDefOf.Beauty, null)
                : 100f;
            float refBeauty = (baseLargeBeauty + beautyOffset) * beautyFactor;

            info.HasVanillaStuff = true;
            info.StuffDef = stuff;
            info.DisplayColor = stuffColor;
            info.UnitMarketValue = stuff.BaseMarketValue;
            info.MarketValueFactor = mvFactor;
            info.BeautyOffset = beautyOffset;
            info.BeautyFactor = beautyFactor;
            info.DurabilityFactor = durabilityFactor;
            info.SmallVolume = stuff.smallVolume;
            info.ReferenceLargeSculptureBeauty = refBeauty;
            info.EffectiveSurfaceKind = InferSurfaceKindFromStuff(stuff);
            return info;
        }

        private AsfrMaterialSurfaceKind InferFallbackSurfaceKind()
        {
            if (surfaceKind != AsfrMaterialSurfaceKind.Auto)
            {
                return surfaceKind;
            }

            if (frostStrength > 0.05f)
            {
                return AsfrMaterialSurfaceKind.Crystal;
            }

            if (metallicSheen >= 0.45f)
            {
                return AsfrMaterialSurfaceKind.Metal;
            }

            return AsfrMaterialSurfaceKind.Stone;
        }

        private AsfrMaterialSurfaceKind InferSurfaceKindFromStuff(ThingDef stuff)
        {
            if (surfaceKind != AsfrMaterialSurfaceKind.Auto)
            {
                return surfaceKind;
            }

            if (stuff != null
                && stuff.stuffProps != null
                && stuff.stuffProps.categories != null
                && StuffCategoryDefOf.Metallic != null
                && stuff.stuffProps.categories.Contains(StuffCategoryDefOf.Metallic))
            {
                return AsfrMaterialSurfaceKind.Metal;
            }

            return AsfrMaterialSurfaceKind.Stone;
        }
    }
}
