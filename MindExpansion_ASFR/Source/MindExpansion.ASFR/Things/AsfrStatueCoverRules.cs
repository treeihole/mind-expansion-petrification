using System;
using Verse;

namespace MindExpansion.ASFR
{
    public enum AsfrStatueCoverProfile
    {
        HumanlikeBacked = 1,
        SmallAnimal = 2,
        LargeAnimal = 3
    }

    /// <summary>
    /// Trial cover values for 38-3B. They depend on the statue instance's persisted
    /// BodySize snapshot, never on a material and never on ThingDef.fillPercent.
    /// Small animals are below 0.5 body size, large animals are at least 1.5;
    /// medium animals share the humanoid baseline. A missing legacy snapshot keeps
    /// the baseline rather than inferring a new animal profile from mutable state.
    /// </summary>
    public static class AsfrStatueCoverRules
    {
        public const float HumanlikeBaseBlockChance = 0.40f;
        public const float SmallAnimalBaseBlockChance = 0.20f;
        public const float LargeAnimalBaseBlockChance = 0.65f;
        public const float SmallAnimalUpperExclusive = 0.50f;
        public const float LargeAnimalMinimumInclusive = 1.50f;

        public static AsfrStatueCoverProfile Classify(
            bool hasValidBodySizeSnapshot,
            bool snapshotIsAnimal,
            float bodySizeSnapshot)
        {
            if (!hasValidBodySizeSnapshot
                || !snapshotIsAnimal
                || float.IsNaN(bodySizeSnapshot)
                || float.IsInfinity(bodySizeSnapshot)
                || bodySizeSnapshot <= 0f)
            {
                return AsfrStatueCoverProfile.HumanlikeBacked;
            }

            if (bodySizeSnapshot < SmallAnimalUpperExclusive)
            {
                return AsfrStatueCoverProfile.SmallAnimal;
            }

            if (bodySizeSnapshot >= LargeAnimalMinimumInclusive)
            {
                return AsfrStatueCoverProfile.LargeAnimal;
            }

            return AsfrStatueCoverProfile.HumanlikeBacked;
        }

        public static float GetBaseBlockChance(AsfrStatueCoverProfile profile)
        {
            switch (profile)
            {
                case AsfrStatueCoverProfile.SmallAnimal: return SmallAnimalBaseBlockChance;
                case AsfrStatueCoverProfile.LargeAnimal: return LargeAnimalBaseBlockChance;
                default: return HumanlikeBaseBlockChance;
            }
        }

        public static float GetBaseBlockChance(
            bool hasValidBodySizeSnapshot,
            bool snapshotIsAnimal,
            float bodySizeSnapshot)
        {
            return GetBaseBlockChance(Classify(
                hasValidBodySizeSnapshot,
                snapshotIsAnimal,
                bodySizeSnapshot));
        }

        /// <summary>
        /// Cover exists only for a spawned, non-destroyed shell that still owns the
        /// original. Carried/off-map/unsealed/empty statues contribute zero and are
        /// removed from CoverGrid by the lifecycle hooks.
        /// </summary>
        public static float GetPlacedStatueBaseBlockChance(Thing_AsfrLivingStatue statue)
        {
            if (statue == null
                || statue.Destroyed
                || !statue.Spawned
                || statue.Map == null
                || !statue.HasInnerPawn
                || statue.InnerPawn == null
                || statue.InnerPawn.Dead
                || statue.InnerPawn.Destroyed)
            {
                return 0f;
            }

            return statue.GetStatueCoverBaseBlockChance();
        }
    }
}
