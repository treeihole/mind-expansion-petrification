using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// B3-1 isolated experiment values for choosing which lawful display stand to visit.
    /// These are deliberately kept in one place so the next balance pass can change one
    /// table. Only the direction of an already attributed ASFR impression is borrowed;
    /// the existing chitchat factor is never copied or multiplied into this weight.
    /// </summary>
    internal static class AsfrAdmirePreferenceRules
    {
        internal const float NeutralWeight = 1.00f;
        internal const float PositiveWeight = 1.25f;
        internal const float NegativeWeight = 0.80f;

        internal static float WeightForAttitude(AsfrSocialAttitude attitude)
        {
            switch (attitude)
            {
                case AsfrSocialAttitude.Reassured:
                    return PositiveWeight;
                case AsfrSocialAttitude.Embarrassed:
                    return NegativeWeight;
                default:
                    return NeutralWeight;
            }
        }

        /// <summary>
        /// Returns the exact exhibit currently presented by a stand, or null when its
        /// identity is not reliable. New materialized statues take priority; the legacy
        /// sealed-pawn path is only consulted when no materialized statue is displayed.
        /// </summary>
        internal static Thing GetDisplayedExhibit(Building_AsfrDisplayStand stand)
        {
            if (stand == null)
            {
                return null;
            }

            if (stand.HasDisplayedStatue)
            {
                return stand.DisplayedStatue;
            }

            if (stand.HasDisplayedSealedPawn)
            {
                return stand.DisplayedPawn;
            }

            return null;
        }

        /// <summary>
        /// The person whose attributed impressions may affect this visit. A materialized
        /// statue is always resolved through DisplayedStatue.InnerPawn; an unattributed or
        /// missing identity returns null so the caller stays at the neutral weight.
        /// </summary>
        internal static Pawn GetOriginalPawnForWeight(Building_AsfrDisplayStand stand)
        {
            if (stand == null)
            {
                return null;
            }

            if (stand.HasDisplayedStatue)
            {
                Thing_AsfrLivingStatue statue = stand.DisplayedStatue;
                return statue != null ? statue.InnerPawn : null;
            }

            if (stand.HasDisplayedSealedPawn)
            {
                return stand.DisplayedPawn;
            }

            return null;
        }

        internal static float GetAdmireWeightForStand(
            Pawn visitor,
            Building_AsfrDisplayStand stand,
            int now)
        {
            if (visitor == null || stand == null)
            {
                return NeutralWeight;
            }

            Pawn originalPawn = GetOriginalPawnForWeight(stand);
            if (originalPawn == null || ReferenceEquals(originalPawn, visitor))
            {
                return NeutralWeight;
            }

            Comp_AsfrSocialExperience social = visitor.GetComp<Comp_AsfrSocialExperience>();
            if (social == null)
            {
                return NeutralWeight;
            }

            return social.GetAdmireWeightForOriginal(originalPawn, now);
        }
    }
}
