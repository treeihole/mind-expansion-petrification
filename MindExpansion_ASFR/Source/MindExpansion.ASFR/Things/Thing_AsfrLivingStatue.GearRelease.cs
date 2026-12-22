using System;
using System.Collections.Generic;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// One-time "new materialization" gear release for Thing_AsfrLivingStatue.
    /// The release is NEVER driven from TryAcceptPawn, ExposeData or SpawnSetup:
    ///   * TryMaterializePawn calls InitializeGearReleasePlan right after accepting the Pawn,
    ///     which only records the original Thing IDs (no item is touched).
    ///   * After the statue has successfully been placed on a map, the same call site invokes
    ///     NotifyMaterializationPlacedOnMap(), which performs the actual release.
    ///   * RecoveryCustody / off-map custody returns invoke the same notification only after the
    ///     statue is really spawned again; only a still-Pending ledger is retried.
    ///   * Legacy statues deserialize as NotApplicable and stay untouched forever.
    /// </summary>
    public sealed partial class Thing_AsfrLivingStatue
    {
        private AsfrGearReleasePhase gearReleasePhase = AsfrGearReleasePhase.NotApplicable;
        private List<AsfrGearReleaseEntry> gearReleaseLedger = new List<AsfrGearReleaseEntry>();

        public AsfrGearReleasePhase GearReleasePhase
        {
            get { return gearReleasePhase; }
        }

        /// <summary>Read-only view of the persisted per-item audit ledger (Thing IDs, no copies).</summary>
        public IReadOnlyList<AsfrGearReleaseEntry> GearReleaseLedger
        {
            get
            {
                if (gearReleaseLedger == null)
                {
                    gearReleaseLedger = new List<AsfrGearReleaseEntry>();
                }

                return gearReleaseLedger;
            }
        }

        internal void ExposeGearReleaseData()
        {
            Scribe_Values.Look(ref gearReleasePhase, "MEASFR_GearReleasePhase", AsfrGearReleasePhase.NotApplicable);
            Scribe_Collections.Look(ref gearReleaseLedger, "MEASFR_GearReleaseLedger", LookMode.Deep);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                // Old saves never wrote these fields: phase stays NotApplicable, ledger becomes empty.
                // Nothing is dropped here; a Pending ledger is only retried on a later game tick.
                if (gearReleaseLedger == null)
                {
                    gearReleaseLedger = new List<AsfrGearReleaseEntry>();
                }
            }
        }

        /// <summary>
        /// Records the originals that are still worn / equipped / carried by the freshly accepted
        /// Pawn. This does NOT remove anything: it replaces the old "hands full of gear" snapshot
        /// with a small, persisted, retryable audit list.
        /// </summary>
        internal void InitializeGearReleasePlan(Pawn pawn)
        {
            if (gearReleaseLedger == null)
            {
                gearReleaseLedger = new List<AsfrGearReleaseEntry>();
            }

            gearReleaseLedger.Clear();
            gearReleasePhase = AsfrGearReleasePhase.AwaitingPlacement;
            AsfrGearRelease.CaptureTargets(pawn, gearReleaseLedger);
        }

        /// <summary>
        /// Called only when this fresh statue has actually been spawned on a valid map cell
        /// (TryMaterializePawn success, RecoveryCustody return, off-map custody return).
        /// Idempotent: a legacy statue (NotApplicable) or a Completed one does nothing, so reloads,
        /// re-mounting, hauling or repeated notifications can never release again.
        /// </summary>
        public void NotifyMaterializationPlacedOnMap()
        {
            if (gearReleasePhase == AsfrGearReleasePhase.AwaitingPlacement)
            {
                gearReleasePhase = gearReleaseLedger != null && gearReleaseLedger.Count > 0
                    ? AsfrGearReleasePhase.Pending
                    : AsfrGearReleasePhase.Completed;
            }

            if (gearReleasePhase == AsfrGearReleasePhase.Pending)
            {
                TryContinuePendingGearRelease();
            }
        }

        /// <summary>
        /// Attempts to settle whatever remains in the persisted ledger. Only still-held original
        /// Thing IDs are processed; anything already dropped is skipped without re-creation.
        /// Safe to call repeatedly (tick retry, tests, recovery paths).
        /// </summary>
        public bool TryContinuePendingGearRelease()
        {
            if (gearReleasePhase != AsfrGearReleasePhase.Pending
                || !Spawned
                || Map == null
                || Destroyed)
            {
                return false;
            }

            Pawn pawn = InnerPawn;
            if (pawn == null || pawn.Dead || pawn.Destroyed)
            {
                return false;
            }

            if (gearReleaseLedger == null)
            {
                gearReleaseLedger = new List<AsfrGearReleaseEntry>();
            }

            try
            {
                AsfrGearRelease.Run(this, pawn, Map, gearReleaseLedger);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Gear release pass aborted for statue " + StatueUid + ": "
                    + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            bool allSettled = true;
            int dropped = 0;
            int droppedStacks = 0;
            int settled = 0;
            for (int i = 0; i < gearReleaseLedger.Count; i++)
            {
                AsfrGearReleaseEntry entry = gearReleaseLedger[i];
                if (entry == null)
                {
                    continue;
                }

                if (!entry.settled)
                {
                    allSettled = false;
                }
                else
                {
                    settled++;
                    if (entry.droppedCount > 0)
                    {
                        dropped += entry.droppedCount;
                        droppedStacks++;
                    }
                }
            }

            if (!allSettled)
            {
                return false;
            }

            gearReleasePhase = AsfrGearReleasePhase.Completed;
            RecordObjectiveEvent(
                "MEASFR_StatueEvt_GearReleased",
                originalPawnNameSnapshot,
                sealedLocationLabel,
                "stacks=" + droppedStacks + ", units=" + dropped + ", entries=" + settled);
            return true;
        }

        /// <summary>
        /// Periodic, bounded retry for freshly materialized statues whose gear release partially or
        /// completely failed earlier (no free drop cell, injected fault, exception...). Only statues
        /// in the Pending phase do any work; legacy (NotApplicable) and Completed statues are ignored.
        /// </summary>
        internal static void RetryPendingGearReleasesOnAllMaps()
        {
            List<Map> maps = Find.Maps;
            if (maps == null)
            {
                return;
            }

            for (int m = 0; m < maps.Count; m++)
            {
                Map map = maps[m];
                if (map == null)
                {
                    continue;
                }

                // Snapshot: the list is only mutated by SpawnSetup/DeSpawn (never by a drop).
                IReadOnlyList<Thing_AsfrLivingStatue> statues = GetStatuesOnMap(map);
                int count = statues.Count;
                for (int i = 0; i < count; i++)
                {
                    Thing_AsfrLivingStatue statue = statues[i];
                    if (statue == null
                        || statue.Destroyed
                        || !statue.Spawned
                        || statue.gearReleasePhase != AsfrGearReleasePhase.Pending)
                    {
                        continue;
                    }

                    try
                    {
                        statue.TryContinuePendingGearRelease();
                    }
                    catch (Exception ex)
                    {
                        Log.Error("[ASFR] Periodic gear release retry failed for statue " + statue.StatueUid + ": "
                            + ex.GetType().Name + ": " + ex.Message);
                    }
                }
            }
        }
    }
}
