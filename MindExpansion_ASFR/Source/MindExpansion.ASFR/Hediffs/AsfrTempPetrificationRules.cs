using System;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Tunable rules for Petrifying Grenade temporary stiffness (MEASFR_TemporaryPetrification).
    /// Pure logic (no Verse/Unity dependency) so offline tests can assert every boundary.
    /// </summary>
    public static class AsfrTempPetrificationRules
    {
        public const string HediffDefName = "MEASFR_TemporaryPetrification";
        public const string VisualMaterialDefName = "MEASFR_Marble";

        // === Tunable Balance Constants (V2 Petrifying Grenade) ===
        /// <summary>Temporary stiffness added per grenade hit (+40%).</summary>
        public const float HitSeverityDelta = 0.40f;

        /// <summary>Hard cap for temporary stiffness (80%); cannot alone seal into a statue.</summary>
        public const float MaxSeverityCap = 0.80f;

        /// <summary>Hold duration in ticks after a hit before decay starts (900 ticks = 15s at 1x). Repeat hits refresh this timer.</summary>
        public const int HoldDurationTicks = 900;

        /// <summary>Decay rate per tick once hold expires (0.0002/tick = 0.012/sec at 1x; 80%->70% in ~8.3s, 80%->0% in ~67s).</summary>
        public const float DecayPerTick = 0.0002f;

        /// <summary>Threshold below which temporary stiffness is removed cleanly.</summary>
        public const float RemovalThreshold = 0.001f;

        public static float ApplyHit(
            float currentSeverity,
            int nowTick,
            ref int holdUntilTick)
        {
            float clampedCurrent = Math.Max(0f, currentSeverity);
            float next = Math.Min(MaxSeverityCap, clampedCurrent + HitSeverityDelta);
            int targetHold = nowTick + HoldDurationTicks;
            if (targetHold > holdUntilTick)
            {
                holdUntilTick = targetHold;
            }

            return next;
        }

        public static float AdvanceDecay(
            float currentSeverity,
            int nowTick,
            int holdUntilTick,
            int deltaTicks)
        {
            float clamped = Math.Min(MaxSeverityCap, Math.Max(0f, currentSeverity));
            if (deltaTicks <= 0 || clamped <= 0f)
            {
                return clamped;
            }

            if (nowTick < holdUntilTick)
            {
                return clamped;
            }

            int effectiveDecayTicks = deltaTicks;
            int prevTick = nowTick - deltaTicks;
            if (prevTick < holdUntilTick)
            {
                effectiveDecayTicks = nowTick - holdUntilTick;
            }

            if (effectiveDecayTicks <= 0)
            {
                return clamped;
            }

            float next = clamped - DecayPerTick * effectiveDecayTicks;
            return next <= RemovalThreshold ? 0f : next;
        }
    }
}
