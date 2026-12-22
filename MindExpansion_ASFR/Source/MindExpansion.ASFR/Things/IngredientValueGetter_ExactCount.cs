using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Counts every ingredient strictly by exact item units (ValuePerUnitOf == 1),
    /// ensuring smallVolume vanilla materials such as Gold and Silver require
    /// exactly 10 units per vial (and 30 per 3-vial refined batch) rather than 20x.
    /// </summary>
    public class IngredientValueGetter_ExactCount : IngredientValueGetter
    {
        public override float ValuePerUnitOf(ThingDef t)
        {
            return 1f;
        }

        public override string BillRequirementsDescription(RecipeDef r, IngredientCount ing)
        {
            return ing.GetBaseCount().ToString("0.##") + "x " + ing.filter.Summary;
        }
    }
}
