using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Stricter sibling of vanilla Placeworker_AttachedToWall for the 1x1 ring:
    /// the facing adjacent cell must contain a real wall (not a door), another side
    /// having a wall is reported as wrong facing, and the ring's own cell must not
    /// overlap any building, blueprint, frame or display stand. The orientation is
    /// the support side, exactly like WallLamp's CardinalDirections[rot] convention.
    /// </summary>
    public class PlaceWorker_AsfrSolidificationRing : PlaceWorker
    {
        public override AcceptanceReport AllowsPlacing(
            BuildableDef checkingDef,
            IntVec3 loc,
            Rot4 rot,
            Map map,
            Thing thingToIgnore = null,
            Thing thing = null)
        {
            if (map == null)
            {
                return new AcceptanceReport(
                    MindExpansionText.T(AsfrRingRules.ReasonWrongMap));
            }

            AsfrRingPlacementInput input =
                AsfrRingRuntime.ProbePlacement(map, loc, rot, thingToIgnore);
            string reasonKey;
            if (!AsfrRingPlacementRules.TryEvaluate(input, out reasonKey))
            {
                return new AcceptanceReport(MindExpansionText.T(reasonKey));
            }

            return true;
        }
    }
}
