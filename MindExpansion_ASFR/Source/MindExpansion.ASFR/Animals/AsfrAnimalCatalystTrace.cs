using System.Globalization;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Opt-in QA observation channel for the pre-commit counterattack timeline. It is disabled
    /// in normal play. The in-game QA runner may set Enabled directly (or by reflection) before
    /// ordering a real catalyst administration job.
    ///
    /// Events emitted by production code:
    ///   work_start, animal_ready, counterattack_unavailable, attack_target,
    ///   counterattack_impact, foreign_damage_ignored, damage_before_work_ignored,
    ///   impact_after_commit_ignored, non_impact_ignored, apply, apply_failed, work_end.
    ///
    /// A miss is intentionally NOT synthesized here: only an actual incoming impact notification
    /// emits counterattack_impact. QA must read the vanilla melee combat log for out-of-window
    /// misses / attacks after end instead of treating the attack job or its cooldown as a hit.
    /// </summary>
    public static class AsfrAnimalCatalystTrace
    {
        public static bool Enabled { get; set; }

        public static void Event(
            string eventName,
            int jobLoadId,
            int workerId,
            int animalId,
            string details = "")
        {
            if (!Enabled)
            {
                return;
            }

            string suffix = string.IsNullOrEmpty(details) ? string.Empty : " " + details;
            Log.Message(string.Format(
                CultureInfo.InvariantCulture,
                "[ASFR][AnimalCatalystTrace] tick={0} event={1} job={2} worker={3} animal={4}{5}",
                AsfrSolidificationRules.CurrentTick,
                eventName ?? string.Empty,
                jobLoadId,
                workerId,
                animalId,
                suffix));
        }
    }
}
