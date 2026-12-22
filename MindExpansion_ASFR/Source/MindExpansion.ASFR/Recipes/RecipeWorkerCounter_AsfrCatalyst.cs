using System.Collections.Generic;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Counts every material-specific catalyst vial whose source vanilla material is
    /// currently allowed by the bill's ingredient filter. This makes "do until you
    /// have X" work for the two general catalyst recipes without relying on the
    /// placeholder Marble product in recipe.products.
    /// </summary>
    public class RecipeWorkerCounter_AsfrCatalyst : RecipeWorkerCounter
    {
        public override bool CanCountProducts(Bill_Production bill)
        {
            return base.CanCountProducts(bill)
                && bill != null
                && bill.Map != null
                && bill.ingredientFilter != null
                && AsfrCatalystRecipeRules.IsGeneralCatalystRecipe(bill.recipe);
        }

        public override string ProductsDescription(Bill_Production bill)
        {
            if (bill == null
                || bill.ingredientFilter == null
                || !AsfrCatalystRecipeRules.IsGeneralCatalystRecipe(bill.recipe))
            {
                return base.ProductsDescription(bill);
            }

            ThingDef singleCatalyst = null;
            int allowedCount = 0;
            for (int i = 0; i < AsfrCatalystRecipeRules.VanillaIngredientDefNames.Length; i++)
            {
                string ingredientName = AsfrCatalystRecipeRules.VanillaIngredientDefNames[i];
                ThingDef ingredientDef = DefDatabase<ThingDef>.GetNamedSilentFail(ingredientName);
                ThingDef catalystDef;
                if (ingredientDef == null
                    || !bill.ingredientFilter.Allows(ingredientDef)
                    || !AsfrCatalystRecipeRules.TryGetCatalystDefForIngredient(
                        ingredientDef,
                        out catalystDef)
                    || catalystDef == null)
                {
                    continue;
                }

                singleCatalyst = catalystDef;
                allowedCount++;
                if (allowedCount > 1)
                {
                    return null;
                }
            }

            return allowedCount == 1 && singleCatalyst != null
                ? singleCatalyst.label
                : null;
        }

        public override int CountProducts(Bill_Production bill)
        {
            if (bill == null
                || bill.Map == null
                || bill.ingredientFilter == null
                || !AsfrCatalystRecipeRules.IsGeneralCatalystRecipe(bill.recipe))
            {
                return 0;
            }

            int total = 0;
            for (int i = 0; i < AsfrCatalystRecipeRules.VanillaIngredientDefNames.Length; i++)
            {
                string ingredientName = AsfrCatalystRecipeRules.VanillaIngredientDefNames[i];
                ThingDef ingredientDef = DefDatabase<ThingDef>.GetNamedSilentFail(ingredientName);
                ThingDef catalystDef;
                if (ingredientDef == null
                    || !bill.ingredientFilter.Allows(ingredientDef)
                    || !AsfrCatalystRecipeRules.TryGetCatalystDefForIngredient(
                        ingredientDef,
                        out catalystDef)
                    || catalystDef == null)
                {
                    continue;
                }

                total += CountProductsOnMap(bill, catalystDef);
            }

            return total;
        }

        private int CountProductsOnMap(Bill_Production bill, ThingDef def)
        {
            Map map = bill.Map;
            if (map == null || def == null)
            {
                return 0;
            }

            ISlotGroup includeGroup = bill.GetIncludeSlotGroup();
            if (def.CountAsResource
                && !bill.includeEquipped
                && (bill.includeTainted
                    || !def.IsApparel
                    || !def.apparel.careIfWornByCorpse)
                && includeGroup == null
                && bill.hpRange.min == 0f
                && bill.hpRange.max == 1f
                && bill.qualityRange.min == QualityCategory.Awful
                && bill.qualityRange.max == QualityCategory.Legendary
                && !bill.limitToAllowedStuff)
            {
                return map.resourceCounter.GetCount(def) + CountCarried(map, bill, def);
            }

            int count = 0;
            if (includeGroup == null)
            {
                List<Thing> spawned = map.listerThings.ThingsOfDef(def);
                for (int i = 0; i < spawned.Count; i++)
                {
                    Thing thing = spawned[i];
                    if (thing != null && CountValidThing(thing, bill, def))
                    {
                        count += thing.stackCount;
                    }
                }

                if (def.Minifiable)
                {
                    List<Thing> minifiedThings = map.listerThings.ThingsInGroup(
                        ThingRequestGroup.MinifiedThing);
                    for (int i = 0; i < minifiedThings.Count; i++)
                    {
                        MinifiedThing minified = minifiedThings[i] as MinifiedThing;
                        if (minified == null)
                        {
                            continue;
                        }

                        Thing inner = minified.InnerThing;
                        if (inner != null
                            && CountValidThing(inner, bill, def))
                        {
                            count += minified.stackCount * inner.stackCount;
                        }
                    }
                }

                count += CountCarried(map, bill, def);
                List<IHaulSource> haulSources =
                    map.haulDestinationManager.AllHaulSourcesListForReading;
                for (int i = 0; i < haulSources.Count; i++)
                {
                    IHaulSource source = haulSources[i];
                    if (source == null)
                    {
                        continue;
                    }

                    ThingOwner held = source.GetDirectlyHeldThings();
                    if (held != null)
                    {
                        count += CountValidInOwner(held, bill, def);
                    }
                }
            }
            else
            {
                foreach (Thing held in includeGroup.HeldThings)
                {
                    Thing inner = MinifyUtility.GetInnerIfMinified(held);
                    if (inner != null && CountValidThing(inner, bill, def))
                    {
                        count += inner.stackCount;
                    }
                }
            }

            if (!bill.includeEquipped)
            {
                return count;
            }

            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn pawn = colonists[i];
                if (pawn == null)
                {
                    continue;
                }

                if (pawn.equipment != null)
                {
                    List<ThingWithComps> equipment =
                        pawn.equipment.AllEquipmentListForReading;
                    for (int e = 0; e < equipment.Count; e++)
                    {
                        ThingWithComps thing = equipment[e];
                        if (thing != null && CountValidThing(thing, bill, def))
                        {
                            count += thing.stackCount;
                        }
                    }
                }

                if (pawn.apparel != null)
                {
                    List<Apparel> worn = pawn.apparel.WornApparel;
                    for (int a = 0; a < worn.Count; a++)
                    {
                        Apparel thing = worn[a];
                        if (thing != null && CountValidThing(thing, bill, def))
                        {
                            count += thing.stackCount;
                        }
                    }
                }

                if (pawn.inventory != null)
                {
                    ThingOwner inventory = pawn.inventory.GetDirectlyHeldThings();
                    if (inventory != null)
                    {
                        count += CountValidInOwner(inventory, bill, def);
                    }
                }
            }

            return count;
        }

        private int CountValidInOwner(
            ThingOwner owner,
            Bill_Production bill,
            ThingDef def)
        {
            if (owner == null)
            {
                return 0;
            }

            int count = 0;
            for (int i = 0; i < owner.Count; i++)
            {
                Thing thing = owner[i];
                if (thing != null && CountValidThing(thing, bill, def))
                {
                    count += thing.stackCount;
                }
            }

            return count;
        }

        private int CountCarried(Map map, Bill_Production bill, ThingDef def)
        {
            int count = 0;
            List<Pawn> pawns = map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer);
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn pawn = pawns[i];
                if (pawn == null
                    || pawn.carryTracker == null
                    || pawn.carryTracker.CarriedThing == null)
                {
                    continue;
                }

                Thing carried = pawn.carryTracker.CarriedThing;
                int stackCount = carried.stackCount;
                Thing inner = MinifyUtility.GetInnerIfMinified(carried);
                if (inner != null && CountValidThing(inner, bill, def))
                {
                    count += stackCount;
                }
            }

            return count;
        }
    }
}
