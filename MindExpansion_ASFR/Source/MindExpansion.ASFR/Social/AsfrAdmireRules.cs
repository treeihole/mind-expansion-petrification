using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Shared spectator gate for ASFR's ViewArt-style jobs and passive dwell sampling.
    /// Sight and actual wakefulness are observer-side only; they never gate touch, wipe,
    /// whisper, carry, or the sealed person's subjective ledger.
    /// </summary>
    public static class AsfrAdmireRules
    {
        /// <summary>
        /// Pure form of the gaze gate. CanBeAwake is only a capacity; actuallyAwake is the
        /// current sleep state (RestUtility.Awake in the game adapter).
        /// </summary>
        public static bool CanObserveVisually(bool canBeAwake, bool actuallyAwake, bool sightCapable)
        {
            return canBeAwake && actuallyAwake && sightCapable;
        }

        /// <summary>Pure form of every condition required to start and continue an Admire job.</summary>
        public static bool CanActivelyAdmire(
            bool adultEligible,
            bool alive,
            bool downed,
            bool inMentalState,
            bool canBeAwake,
            bool actuallyAwake,
            bool sightCapable,
            bool movingCapable)
        {
            return adultEligible
                && alive
                && !downed
                && !inMentalState
                && CanObserveVisually(canBeAwake, actuallyAwake, sightCapable)
                && movingCapable;
        }

        public static bool IsEligibleAdmirer(Pawn pawn)
        {
            if (pawn == null || pawn.health == null || pawn.health.capacities == null)
            {
                return false;
            }

            bool canBeAwake = pawn.health.capacities.CanBeAwake;
            bool actuallyAwake = canBeAwake && pawn.jobs != null && RestUtility.Awake(pawn);
            bool sightCapable = pawn.health.capacities.CapableOf(PawnCapacityDefOf.Sight);
            bool movingCapable = pawn.health.capacities.CapableOf(PawnCapacityDefOf.Moving);
            return CanActivelyAdmire(
                MindExpansionEligibility.IsEligibleAdult(pawn),
                !pawn.Dead,
                pawn.Downed,
                pawn.InMentalState,
                canBeAwake,
                actuallyAwake,
                sightCapable,
                movingCapable);
        }

        /// <summary>
        /// Re-check room and line of sight from the observer's real current cell. Indoor exhibits
        /// require the same room; outdoor manual viewing is intentionally left available when
        /// line of sight holds, as before.
        /// </summary>
        public static bool HasObservationPosition(Pawn visitor, Thing exhibit)
        {
            if (visitor == null
                || exhibit == null
                || !visitor.Spawned
                || !exhibit.Spawned
                || visitor.Map == null
                || exhibit.Map != visitor.Map)
            {
                return false;
            }

            Map map = visitor.Map;
            Room exhibitRoom = exhibit.GetRoom();
            if (exhibitRoom != null && !exhibitRoom.PsychologicallyOutdoors)
            {
                if (visitor.GetRoom() != exhibitRoom)
                {
                    return false;
                }
            }

            return GenSight.LineOfSight(visitor.Position, exhibit.Position, map, true);
        }
    }
}
