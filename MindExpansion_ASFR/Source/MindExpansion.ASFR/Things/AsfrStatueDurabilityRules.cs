using System;
using System.Globalization;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// 38-3B pure durability, legacy-save migration, risk-confirmation and roll rules.
    /// No RimWorld state is read or written here so the edge cases can run in the
    /// offline host checker. The in-game adapter stores every material on the statue
    /// itself; the shared statue ThingDef never carries a per-instance maximum.
    /// </summary>
    public static class AsfrStatueDurabilityRules
    {
        public const int LegacyMaxHitPoints = 180;
        public const int CurrentDurabilityVersion = 1;

        // Trial balance from DSH-38-3B. Unknown/legacy materials get a compatibility
        // value documented in HANDOFF.md; they are not part of the ten-material table.
        public const int DefaultMaxHitPoints = 800;
        public const int ObsidianMaxHitPoints = 900;
        public const int IceMaxHitPoints = 600;
        public const float DefaultMass = 45f;

        public static int GetBaseMaxHitPoints(string materialDefName)
        {
            switch (materialDefName)
            {
                case "MEASFR_Sandstone": return 600;
                case "MEASFR_Marble": return 800;
                case "MEASFR_Limestone": return 900;
                case "MEASFR_Slate": return 900;
                case "MEASFR_Granite": return 1200;
                case "MEASFR_Silver": return 700;
                case "MEASFR_Gold": return 600;
                case "MEASFR_Jade": return 850;
                case "MEASFR_Steel": return 1500;
                case "MEASFR_Uranium": return 2200;
                case "MEASFR_Plasteel": return 2400;
                case "MEASFR_Obsidian": return ObsidianMaxHitPoints;
                case "MEASFR_Ice": return IceMaxHitPoints;
                default: return DefaultMaxHitPoints;
            }
        }

        /// <summary>
        /// Per-instance living statue mass (kg) anchored to R03's 45 kg baseline for stones
        /// and vanilla relative densities (Plasteel 0.25, Steel 0.5, Uranium 1.0).
        /// Shared ThingDef.BaseMass stays at 45 kg so other materials never gain unintended mass.
        /// </summary>
        public static float GetBaseMass(string materialDefName)
        {
            switch (materialDefName)
            {
                case "MEASFR_Plasteel": return 32f;
                case "MEASFR_Steel": return 50f;
                case "MEASFR_Silver": return 52f;
                case "MEASFR_Gold": return 68f;
                case "MEASFR_Uranium": return 85f;
                default: return DefaultMass;
            }
        }

        /// <summary>
        /// One-time old-save conversion. The old shell maximum was 180. Positive old
        /// hit points are scaled by exact ratio and rounded UP, then clamped to the new
        /// material maximum; an intact 180 becomes the exact full new maximum, and a
        /// surviving positive shell can never become zero because of rounding. A
        /// non-positive old shell is never revived by migration.
        /// </summary>
        public static int MigrateLegacyHitPoints(int oldHitPoints, int newMaxHitPoints)
        {
            if (newMaxHitPoints <= 0)
            {
                return 0;
            }

            if (oldHitPoints <= 0)
            {
                return 0;
            }

            if (oldHitPoints >= LegacyMaxHitPoints)
            {
                return newMaxHitPoints;
            }

            long numerator = (long)oldHitPoints * (long)newMaxHitPoints;
            long converted = (numerator + LegacyMaxHitPoints - 1L) / LegacyMaxHitPoints;
            if (converted < 1L)
            {
                converted = 1L;
            }

            if (converted > newMaxHitPoints)
            {
                converted = newMaxHitPoints;
            }

            return (int)converted;
        }

        public static float GetSuccessChance(int currentHitPoints, int maxHitPoints)
        {
            if (currentHitPoints <= 0 || maxHitPoints <= 0)
            {
                return 0f;
            }

            if (currentHitPoints >= maxHitPoints)
            {
                return 1f;
            }

            return (float)currentHitPoints / (float)maxHitPoints;
        }

        /// <summary>
        /// Exact roll contract for a damaged shell: the caller draws one unit float in
        /// [0,1) and compares it once. Failure includes roll == chance. A full shell is
        /// guaranteed without calling the RNG, and a zero/negative shell cannot attempt.
        /// </summary>
        public static bool RollSucceeds(int currentHitPoints, int maxHitPoints, float unitRoll)
        {
            if (currentHitPoints <= 0 || maxHitPoints <= 0)
            {
                return false;
            }

            if (currentHitPoints >= maxHitPoints)
            {
                return true;
            }

            if (float.IsNaN(unitRoll) || float.IsInfinity(unitRoll) || unitRoll < 0f || unitRoll >= 1f)
            {
                return false;
            }

            float chance = GetSuccessChance(currentHitPoints, maxHitPoints);
            return unitRoll < chance;
        }

        /// <summary>
        /// A persisted approval is a lower bound on the odds the player accepted. Using
        /// cross multiplication compares HP/Max ratios without rounding drift. Repair
        /// (ratio increases) remains covered; any damage (ratio decreases) needs a new
        /// decision. A full shell does not need a stored approval.
        /// </summary>
        public static bool ConsentStillCovers(
            int currentHitPoints,
            int currentMaxHitPoints,
            int approvedHitPoints,
            int approvedMaxHitPoints)
        {
            if (currentHitPoints <= 0 || currentMaxHitPoints <= 0)
            {
                return false;
            }

            if (currentHitPoints >= currentMaxHitPoints)
            {
                return true;
            }

            if (approvedHitPoints <= 0
                || approvedMaxHitPoints <= 0
                || approvedHitPoints > approvedMaxHitPoints)
            {
                return false;
            }

            return (long)currentHitPoints * (long)approvedMaxHitPoints
                >= (long)approvedHitPoints * (long)currentMaxHitPoints;
        }

        public static bool CanAttemptUnseal(
            int currentHitPoints,
            int currentMaxHitPoints,
            bool hasBoundConsent,
            int approvedHitPoints,
            int approvedMaxHitPoints)
        {
            if (currentHitPoints <= 0 || currentMaxHitPoints <= 0)
            {
                return false;
            }

            if (currentHitPoints >= currentMaxHitPoints)
            {
                return true;
            }

            return hasBoundConsent
                && ConsentStillCovers(
                    currentHitPoints,
                    currentMaxHitPoints,
                    approvedHitPoints,
                    approvedMaxHitPoints);
        }

        /// <summary>
        /// Never renders a positive chance as 0%, and never renders a damaged chance as
        /// 100%. The caller supplies the explicit guaranteed/wording keys around it.
        /// </summary>
        public static string FormatSuccessChance(int currentHitPoints, int maxHitPoints)
        {
            double percent = GetSuccessChance(currentHitPoints, maxHitPoints) * 100d;
            if (percent <= 0d)
            {
                return "0%";
            }

            if (percent < 0.01d)
            {
                return "<0.01%";
            }

            string formatted = percent.ToString("0.##", CultureInfo.InvariantCulture);
            if (formatted == "0")
            {
                return "<0.01%";
            }

            if (percent < 100d && formatted == "100")
            {
                // Extremely close to full (not reachable with the ten-material table,
                // but keep the invariant explicit if a future maximum is much larger).
                return "99.99%";
            }

            return formatted + "%";
        }
    }
}
