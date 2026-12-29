using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Deterministic material-to-catalyst mapping and recipe helpers shared by the
    /// general catalyst recipes, their product postfix and their bill counter.
    /// </summary>
    public static class AsfrCatalystRecipeRules
    {
        // Keep this order aligned with AsfrSolidificationRules.MaterialDefNames.
        public static readonly string[] VanillaIngredientDefNames =
        {
            "BlocksMarble",
            "Gold",
            "BlocksGranite",
            "BlocksLimestone",
            "BlocksSandstone",
            "BlocksSlate",
            "Steel",
            "Plasteel",
            "Silver",
            "Jade",
            "Uranium"
        };

        private static readonly object Gate = new object();
        private static Dictionary<ThingDef, ThingDef> ingredientToCatalyst;

        public static bool IsGeneralCatalystRecipe(RecipeDef recipe)
        {
            if (recipe == null || string.IsNullOrEmpty(recipe.defName))
            {
                return false;
            }

            return recipe.defName == AsfrSolidificationRules.CatalystGeneralRecipeDefName
                || recipe.defName == AsfrSolidificationRules.CatalystRefinedGeneralRecipeDefName;
        }

        public static bool IsGeneralCrudeRecipe(RecipeDef recipe)
        {
            return recipe != null
                && recipe.defName == AsfrSolidificationRules.CatalystGeneralRecipeDefName;
        }

        public static bool TryGetCatalystDefForIngredient(
            ThingDef ingredient,
            out ThingDef catalyst)
        {
            catalyst = null;
            if (ingredient == null)
            {
                return false;
            }

            Dictionary<ThingDef, ThingDef> map = GetOrBuildMapping();
            return map != null && map.TryGetValue(ingredient, out catalyst) && catalyst != null;
        }

        /// <summary>
        /// Resolves the product strictly from the Thing instances actually consumed by
        /// the bill. Returns false for missing, ambiguous or unknown material input so
        /// callers can keep RimWorld's placeholder product as a safe fallback.
        /// </summary>
        public static bool TryResolveProductDef(
            List<Thing> ingredients,
            out ThingDef catalyst)
        {
            catalyst = null;
            if (ingredients == null || ingredients.Count == 0)
            {
                return false;
            }

            ThingDef found = null;
            for (int i = 0; i < ingredients.Count; i++)
            {
                Thing ingredient = ingredients[i];
                if (ingredient == null || ingredient.def == null)
                {
                    continue;
                }

                ThingDef mapped;
                if (!TryGetCatalystDefForIngredient(ingredient.def, out mapped))
                {
                    continue;
                }

                if (found != null && found != mapped)
                {
                    // Never pick one material from a malformed mixed bill.
                    catalyst = null;
                    return false;
                }

                found = mapped;
            }

            catalyst = found;
            return found != null;
        }

        private static Dictionary<ThingDef, ThingDef> GetOrBuildMapping()
        {
            Dictionary<ThingDef, ThingDef> existing = ingredientToCatalyst;
            if (existing != null)
            {
                return existing;
            }

            lock (Gate)
            {
                if (ingredientToCatalyst != null)
                {
                    return ingredientToCatalyst;
                }

                Dictionary<ThingDef, ThingDef> built = new Dictionary<ThingDef, ThingDef>();
                for (int i = 0; i < VanillaIngredientDefNames.Length; i++)
                {
                    string ingredientName = VanillaIngredientDefNames[i];
                    string materialName = AsfrSolidificationRules.MaterialDefNames[i];
                    string catalystName = AsfrSolidificationRules.GetCatalystVialDefName(materialName);
                    ThingDef ingredientDef = DefDatabase<ThingDef>.GetNamedSilentFail(ingredientName);
                    ThingDef catalystDef = DefDatabase<ThingDef>.GetNamedSilentFail(catalystName);
                    if (ingredientDef == null || catalystDef == null)
                    {
                        continue;
                    }

                    built[ingredientDef] = catalystDef;
                }

                ingredientToCatalyst = built;
                return ingredientToCatalyst;
            }
        }
    }

    /// <summary>
    /// RimWorld's vanilla product loop only honours the placeholder product Def in the
    /// recipe XML. This postfix wraps the lazy product iterator and swaps that
    /// placeholder for the deterministic catalyst selected from actual ingredients.
    /// </summary>
    [HarmonyPatch(typeof(GenRecipe), nameof(GenRecipe.MakeRecipeProducts))]
    internal static class Patch_AsfrGeneralCatalystRecipeProducts
    {
        [HarmonyPostfix]
        private static void Postfix(
            RecipeDef recipeDef,
            List<Thing> ingredients,
            ref IEnumerable<Thing> __result)
        {
            IEnumerable<Thing> original = __result;
            if (original == null
                || !AsfrCatalystRecipeRules.IsGeneralCatalystRecipe(recipeDef))
            {
                return;
            }

            try
            {
                ThingDef placeholder = DefDatabase<ThingDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.CatalystItemDefName);
                ThingDef catalyst;
                if (placeholder == null
                    || !AsfrCatalystRecipeRules.TryResolveProductDef(ingredients, out catalyst)
                    || catalyst == null
                    || catalyst == placeholder)
                {
                    // Missing/malformed ingredients: keep the normal placeholder result.
                    return;
                }

                __result = ReplacePlaceholder(original, placeholder, catalyst);
            }
            catch
            {
                // Product substitution must never turn a malformed ingredient list into
                // a recipe exception; leave the vanilla iterator untouched.
                __result = original;
            }
        }

        private static IEnumerable<Thing> ReplacePlaceholder(
            IEnumerable<Thing> original,
            ThingDef placeholder,
            ThingDef catalyst)
        {
            foreach (Thing product in original)
            {
                if (product != null && product.def == placeholder)
                {
                    // Construct a fresh Thing of the target catalyst def so ThingID,
                    // ThingComp properties, and HitPoints belong cleanly to the actual
                    // material-specific vial rather than mutating def on a placeholder.
                    Thing replacement = ThingMaker.MakeThing(catalyst);
                    replacement.stackCount = product.stackCount;
                    yield return replacement;
                    continue;
                }

                yield return product;
            }
        }
    }
}
