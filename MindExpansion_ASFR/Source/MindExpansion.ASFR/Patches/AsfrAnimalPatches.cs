using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetFloatMenuOptions))]
    internal static class Patch_AsfrAnimalCatalystFloatMenu
    {
        [HarmonyPostfix]
        private static IEnumerable<FloatMenuOption> Postfix(
            IEnumerable<FloatMenuOption> __result,
            Pawn __instance,
            Pawn selPawn)
        {
            if (__result != null)
            {
                foreach (FloatMenuOption option in __result)
                {
                    yield return option;
                }
            }

            if (__instance == null
                || selPawn == null
                || selPawn == __instance
                || !selPawn.IsColonistPlayerControlled)
            {
                yield break;
            }

            IEnumerable<FloatMenuOption> animalOptions =
                AsfrAnimalCatalystUi.GetFloatMenuOptions(selPawn, __instance);
            if (animalOptions == null)
            {
                yield break;
            }

            foreach (FloatMenuOption option in animalOptions)
            {
                yield return option;
            }
        }
    }

    /// <summary>
    /// Vanilla wild animals that lose Moving can be randomly killed by the ordinary
    /// death-on-downed check. A fully sealed ASFR animal must instead enter the
    /// normal Downed state and then be materialized. Setting forceDowned only for
    /// that exact state makes vanilla take its non-lethal MakeDowned branch;
    /// humanlike pawns and all other health changes remain untouched.
    /// </summary>
    [HarmonyPatch(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.CheckForStateChange))]
    internal static class Patch_AsfrAnimalSealedDownedGuard
    {
        private static readonly FieldInfo PawnField = AccessTools.Field(typeof(Pawn_HealthTracker), "pawn");

        [HarmonyPrefix]
        private static void Prefix(Pawn_HealthTracker __instance, ref bool __state)
        {
            __state = false;
            if (__instance == null || __instance.forceDowned || __instance.Downed)
            {
                return;
            }

            Pawn pawn = PawnField != null ? PawnField.GetValue(__instance) as Pawn : null;
            if (pawn == null
                || !AsfrAnimalRules.IsAnimalSubject(pawn)
                || !AsfrAnimalRules.IsEligibleOpenAnimal(pawn))
            {
                return;
            }

            Hediff_AsfrSolidification solid;
            if (!AsfrApi.TryGet(pawn, out solid) || !solid.IsFullySealed)
            {
                return;
            }

            __instance.forceDowned = true;
            __state = true;
        }

        [HarmonyPostfix]
        private static void Postfix(Pawn_HealthTracker __instance, bool __state)
        {
            if (__state && __instance != null && !__instance.Downed)
            {
                __instance.forceDowned = false;
            }
        }
    }
}
