using System;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Test-only failure injection for isolated QA. All hooks are null in normal play.
    ///
    ///   PreDeathHook(record, statue, victim)
    ///       thrown before release/kill -> record aborts, original stays alive, no output.
    ///   PostDeathPreOutputHook(record)
    ///       thrown after the real death is verified but before output -> record stays
    ///       DeathCommitted; a later tick/reload only finishes the remaining output.
    ///   PostOutputPlacementAttemptHook(record, placedOrNull)
    ///       thrown right after a placement attempt (including a merge into an existing
    ///       stack) -> the next tick proves the delta and never places the same amount twice.
    ///   PostOutputPreConfirmHook(record)
    ///       thrown after output was verified on the map but before Completed -> the next
    ///       tick/reload only confirms and emits the success message once.
    ///
    /// The smoke runner sets these via reflection (BindingFlags.Static | NonPublic), the
    /// same way it already drives AsfrGearRelease.GearDropGateHook.
    /// </summary>
    internal static class AsfrReclamationTestHooks
    {
        internal static Action<AsfrReclamationRecord, Thing_AsfrLivingStatue, Pawn> PreDeathHook { get; set; }
        internal static Action<AsfrReclamationRecord> PostDeathPreOutputHook { get; set; }
        internal static Action<AsfrReclamationRecord, Thing> PostOutputPlacementAttemptHook { get; set; }
        internal static Action<AsfrReclamationRecord> PostOutputPreConfirmHook { get; set; }

        internal static void ResetHooks()
        {
            PreDeathHook = null;
            PostDeathPreOutputHook = null;
            PostOutputPlacementAttemptHook = null;
            PostOutputPreConfirmHook = null;
        }
    }
}
