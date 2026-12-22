using System;
using HarmonyLib;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// V2 Track E: surgical death vocalization suppression scoped strictly to
    /// GameComponent_AsfrReclamation's victim.Kill(...) call. Suppresses ONLY the
    /// human death groan / animal death cry for the single reclaimed pawn, while
    /// preserving crafting/mechanical/material sounds, normal death settlement,
    /// battle-shatter deaths, and any other pawn dying on the same tick.
    /// </summary>
    public static class AsfrReclamationAudioScope
    {
        [ThreadStatic]
        private static Pawn suppressedPawn;

        [ThreadStatic]
        private static int suppressedCount;

        public static int LastSuppressedCount
        {
            get { return suppressedCount; }
        }

        public static void ResetDiagnostics()
        {
            suppressedCount = 0;
        }

        public static bool ShouldSuppressDeathSound(Pawn pawn)
        {
            return pawn != null && suppressedPawn != null && ReferenceEquals(pawn, suppressedPawn);
        }

        internal static void NoteSuppressed()
        {
            suppressedCount++;
        }

        public static IDisposable Enter(Pawn victim)
        {
            Pawn previous = suppressedPawn;
            suppressedPawn = victim;
            return new ScopeGuard(previous);
        }

        private sealed class ScopeGuard : IDisposable
        {
            private readonly Pawn previous;
            private bool disposed;

            internal ScopeGuard(Pawn previous)
            {
                this.previous = previous;
            }

            public void Dispose()
            {
                if (disposed)
                {
                    return;
                }

                disposed = true;
                suppressedPawn = previous;
            }
        }
    }

    [HarmonyPatch(typeof(LifeStageUtility), nameof(LifeStageUtility.PlayNearestLifestageSound))]
    internal static class Patch_AsfrReclamationSuppressDeathSound
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn pawn)
        {
            if (AsfrReclamationAudioScope.ShouldSuppressDeathSound(pawn))
            {
                AsfrReclamationAudioScope.NoteSuppressed();
                return false;
            }

            return true;
        }
    }
}
