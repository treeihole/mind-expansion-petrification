using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    // CutoutHair exposes the underlying skin in the stubble area. Tint the
    // original head at graphic initialization, leaving the hair silhouette,
    // headgear visibility and ASFR's patterned head overlay intact.
    [HarmonyPatch(typeof(PawnRenderNode), nameof(PawnRenderNode.ColorFor))]
    internal static class AsfrScalpTint
    {
        internal static bool ScalpTintEnabled = true;

        [HarmonyPostfix]
        private static void Postfix(PawnRenderNode __instance, Pawn pawn, ref Color __result)
        {
            if (!ScalpTintEnabled
                || __instance == null
                || __instance.GetType() != typeof(PawnRenderNode_Head)
                || pawn == null
                || pawn.Dead
                || pawn.story == null
                || pawn.story.hairDef == null
                || pawn.story.hairDef.noGraphic)
            {
                return;
            }

            Hediff_AsfrSolidification solid;
            if (AsfrApi.TryGet(pawn, out solid)
                && solid.CurStageIndex >= 2
                && solid.MaterialDef != null
                && solid.IsEligiblePawn)
            {
                __result = AsfrRenderColor.Resolve(solid.MaterialDef);
            }
        }
    }

    /// <summary>
    /// Event-driven render-tree, atlas, and portrait cache invalidation for a single
    /// solidified pawn. Never performs global cache clears or per-frame refreshes, and
    /// never mutates the pawn's underlying skin or hair color.
    /// </summary>
    internal static class AsfrRenderCacheSync
    {
        internal static bool EnhancedSyncEnabled = true;

        internal static void RefreshPawn(Pawn pawn)
        {
            if (pawn == null || Scribe.mode != LoadSaveMode.Inactive)
            {
                return;
            }

            PawnRenderer renderer = pawn.Drawer != null ? pawn.Drawer.renderer : null;
            if (renderer != null)
            {
                if (EnhancedSyncEnabled && renderer.renderTree != null)
                {
                    renderer.renderTree.SetDirty();
                }

                if (pawn.Spawned || EnhancedSyncEnabled)
                {
                    renderer.SetAllGraphicsDirty();
                }
            }

            if (UnityData.IsInMainThread)
            {
                if (EnhancedSyncEnabled)
                {
                    GlobalTextureAtlasManager.TryMarkPawnFrameSetDirty(pawn);
                }

                PortraitsCache.SetDirty(pawn);
            }
        }
    }

    /// <summary>
    /// Triggers one-shot event-driven render/portrait sync for already-solidified pawns
    /// on the Unity main thread immediately after cold-loading a save, so even the first
    /// paused frame renders with synchronized scalp tint and colonist-bar portraits.
    /// </summary>
    [HarmonyPatch(typeof(Game), nameof(Game.LoadGame))]
    internal static class Patch_AsfrLoadedGameRenderSync
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            if (!AsfrRenderCacheSync.EnhancedSyncEnabled)
            {
                return;
            }

            LongEventHandler.ExecuteWhenFinished(delegate
            {
                if (!AsfrRenderCacheSync.EnhancedSyncEnabled || Find.Maps == null)
                {
                    return;
                }

                List<Map> maps = Find.Maps;
                for (int m = 0; m < maps.Count; m++)
                {
                    Map map = maps[m];
                    if (map == null || map.mapPawns == null)
                    {
                        continue;
                    }

                    IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawns;
                    for (int i = 0; i < pawns.Count; i++)
                    {
                        Pawn pawn = pawns[i];
                        if (pawn == null || pawn.Dead)
                        {
                            continue;
                        }

                        Hediff_AsfrSolidification solid;
                        if (AsfrApi.TryGet(pawn, out solid) && solid != null)
                        {
                            solid.SyncRenderAfterLoadNow();
                        }
                    }
                }
            });
        }
    }
}
