using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// M3.4 38-0R: catch an already-confirmed hostile theft at the real Pawn.ExitMap
    /// boundary, immediately before vanilla would call Destroy(Vanish) on the carried
    /// non-Pawn thing. On success the original ExitMap continues untouched.
    /// </summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.ExitMap), new[] { typeof(bool), typeof(Rot4) })]
    internal static class Patch_AsfrM380RExitMapCustody
    {
        private static bool Prefix(Pawn __instance, bool allowedToJoinOrCreateCaravan)
        {
            return AsfrM380RExitCustodyGuard.BeforeExitMap(__instance, allowedToJoinOrCreateCaravan);
        }
    }

    /// <summary>
    /// Only removes the living-statue shell from vanilla tantrum target eligibility.
    /// Ordinary furniture/items keep the original result, and no damage or Destroy call
    /// is intercepted here: fire, explosions, collapse and other accidents stay untouched.
    /// </summary>
    [HarmonyPatch(typeof(TantrumMentalStateUtility), nameof(TantrumMentalStateUtility.CanSmash))]
    internal static class Patch_AsfrM380RTantrumExcludesLivingStatue
    {
        private static void Postfix(Thing thing, ref bool __result)
        {
            if (__result && thing is Thing_AsfrLivingStatue)
            {
                __result = false;
            }
        }
    }
}
