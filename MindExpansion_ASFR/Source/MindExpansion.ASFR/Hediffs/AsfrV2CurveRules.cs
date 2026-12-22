using System;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// V2 continuous piecewise-linear body curve for solidification progress (0..1).
    /// Applies ONLY to Moving, Manipulation, Talking, and Pain. Never applies a direct
    /// debuff to Consciousness, Sight, or Hearing. Reversible on recovery/decay.
    /// </summary>
    public readonly struct AsfrV2CurveSample
    {
        public readonly float Progress;
        public readonly float MovingFactor;
        public readonly float ManipulationFactor;
        public readonly float TalkingFactor;
        public readonly float PainFactor;

        public AsfrV2CurveSample(
            float progress,
            float movingFactor,
            float manipulationFactor,
            float talkingFactor,
            float painFactor)
        {
            Progress = progress;
            MovingFactor = movingFactor;
            ManipulationFactor = manipulationFactor;
            TalkingFactor = talkingFactor;
            PainFactor = painFactor;
        }
    }

    public static class AsfrV2CurveRules
    {
        public const float DefaultVanillaDownedMovingThreshold = 0.15f;

        /// <summary>
        /// Exact 9-node V2 curve table:
        ///   0%  : Moving 100%, Manipulation 100%, Talking 100%, Pain 100%
        ///  20%  : Moving  75%, Manipulation 100%, Talking 100%, Pain  80%
        ///  40%  : Moving  45%, Manipulation  85%, Talking 100%, Pain  60%
        ///  60%  : Moving  26%, Manipulation  55%, Talking 100%, Pain  40%
        ///  70%  : Moving  16%, Manipulation  35%, Talking  95%, Pain  30%
        ///  71%  : Moving  15%, Manipulation  33%, Talking  93%, Pain  29%
        ///  80%  : Moving  10%, Manipulation  15%, Talking  75%, Pain  20%
        ///  90%  : Moving   5%, Manipulation   6%, Talking  40%, Pain  20%
        /// 100%  : Moving   0%, Manipulation   0%, Talking   0%, Pain  20%
        /// </summary>
        public static readonly AsfrV2CurveSample[] Nodes = new[]
        {
            new AsfrV2CurveSample(0.00f, 1.00f, 1.00f, 1.00f, 1.00f),
            new AsfrV2CurveSample(0.20f, 0.75f, 1.00f, 1.00f, 0.80f),
            new AsfrV2CurveSample(0.40f, 0.45f, 0.85f, 1.00f, 0.60f),
            new AsfrV2CurveSample(0.60f, 0.26f, 0.55f, 1.00f, 0.40f),
            new AsfrV2CurveSample(0.70f, 0.16f, 0.35f, 0.95f, 0.30f),
            new AsfrV2CurveSample(0.71f, 0.15f, 0.33f, 0.93f, 0.29f),
            new AsfrV2CurveSample(0.80f, 0.10f, 0.15f, 0.75f, 0.20f),
            new AsfrV2CurveSample(0.90f, 0.05f, 0.06f, 0.40f, 0.20f),
            new AsfrV2CurveSample(1.00f, 0.00f, 0.00f, 0.00f, 0.20f)
        };

        public static float Clamp01(float value)
        {
            if (float.IsNaN(value) || value <= 0f)
            {
                return 0f;
            }

            if (float.IsInfinity(value) || value >= 1f)
            {
                return 1f;
            }

            return value;
        }

        /// <summary>
        /// Coexistence rule: when both real solidification and temporary grenade stiffness
        /// exist on the same pawn, effective body impact takes the maximum progress without
        /// double-multiplying capacities or overwriting the real course.
        /// </summary>
        public static float CombineProgress(float realProgress, float temporaryProgress)
        {
            float r = Clamp01(realProgress);
            float t = Clamp01(temporaryProgress);
            return r >= t ? r : t;
        }

        public static AsfrV2CurveSample Evaluate(float progress)
        {
            float p = Clamp01(progress);
            if (p <= Nodes[0].Progress)
            {
                return Nodes[0];
            }

            int last = Nodes.Length - 1;
            if (p >= Nodes[last].Progress)
            {
                return Nodes[last];
            }

            for (int i = 0; i < last; i++)
            {
                AsfrV2CurveSample a = Nodes[i];
                AsfrV2CurveSample b = Nodes[i + 1];
                if (p <= b.Progress)
                {
                    float span = b.Progress - a.Progress;
                    float t = span > 0.000001f ? (p - a.Progress) / span : 0f;
                    return new AsfrV2CurveSample(
                        p,
                        Lerp(a.MovingFactor, b.MovingFactor, t),
                        Lerp(a.ManipulationFactor, b.ManipulationFactor, t),
                        Lerp(a.TalkingFactor, b.TalkingFactor, t),
                        Lerp(a.PainFactor, b.PainFactor, t));
                }
            }

            return Nodes[last];
        }

        private static float Lerp(float a, float b, float t)
        {
            return a + (b - a) * t;
        }
    }
}
