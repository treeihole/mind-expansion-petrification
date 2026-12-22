namespace MindExpansion.ASFR
{
    /// <summary>
    /// Narrow re-entrancy scope for the ring-only deferred staging call. Vanilla
    /// CheckForStateChange would otherwise call MakeDowned as soon as the staged
    /// severity reaches 1.0; that drops the primary weapon at the work cell before
    /// the explicit Direct statue placement and can occupy its item slot. Only the
    /// exact pawn currently inside TryStageRingSolidification is guarded, and only
    /// MakeDowned is skipped; every other health/hediff/history rule keeps running.
    /// The previous value is restored in finally so nested tests/flows cannot leak.
    /// </summary>
    internal static class AsfrRingStagingGuard
    {
        internal static int ActivePawnId = -1;

        internal static int Enter(int pawnId)
        {
            int previous = ActivePawnId;
            ActivePawnId = pawnId;
            return previous;
        }

        internal static void Exit(int previous)
        {
            ActivePawnId = previous;
        }

        internal static bool IsActiveFor(Verse.Pawn pawn)
        {
            return pawn != null
                && ActivePawnId >= 0
                && pawn.thingIDNumber == ActivePawnId;
        }
    }
}
