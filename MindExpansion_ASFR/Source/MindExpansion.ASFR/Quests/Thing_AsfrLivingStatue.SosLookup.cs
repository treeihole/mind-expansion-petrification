namespace MindExpansion.ASFR
{
    /// <summary>
    /// Additive read-only lookup for the 39-1 pending materialization reconciliation.
    /// It reads the existing identity cache populated by statue SpawnSetup/ExposeData;
    /// it has no timer, reward, schedule or gameplay state and never changes the statue.
    /// </summary>
    public sealed partial class Thing_AsfrLivingStatue
    {
        internal static bool TryGetLiveStatueByOriginalPawnIdForSos(
            int originalPawnId,
            out Thing_AsfrLivingStatue statue)
        {
            statue = null;
            if (originalPawnId < 0)
            {
                return false;
            }

            Thing_AsfrLivingStatue candidate;
            if (ActiveByPawnId.TryGetValue(originalPawnId, out candidate)
                && candidate != null
                && !candidate.Destroyed
                && candidate.HasInnerPawn
                && candidate.InnerPawn != null
                && candidate.InnerPawn.thingIDNumber == originalPawnId
                && candidate.OriginalPawnId == originalPawnId)
            {
                statue = candidate;
                return true;
            }

            return false;
        }
    }
}
