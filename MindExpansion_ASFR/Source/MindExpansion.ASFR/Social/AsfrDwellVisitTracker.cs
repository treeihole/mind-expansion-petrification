using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Dwell-specific adapter. Dwell keeps its existing stationary/job filters; only sight
    /// and actual wakefulness are added here, independently of the explicit Admire path.
    /// </summary>
    public static class AsfrDwellObserverRules
    {
        public static bool CanObserveWith(bool canBeAwake, bool actuallyAwake, bool sightCapable)
        {
            return canBeAwake && actuallyAwake && sightCapable;
        }

        public static bool CanObserveNow(Pawn observer)
        {
            if (observer == null || observer.health == null || observer.health.capacities == null)
            {
                return false;
            }

            bool canBeAwake = observer.health.capacities.CanBeAwake;
            bool actuallyAwake = canBeAwake && observer.jobs != null && RestUtility.Awake(observer);
            bool sightCapable = observer.health.capacities.CapableOf(PawnCapacityDefOf.Sight);
            return CanObserveWith(canBeAwake, actuallyAwake, sightCapable);
        }
    }

    /// <summary>Bounded in-progress or already-recorded dwell segment for one visitor ThingID.</summary>
    public sealed class AsfrDwellVisitState : IExposable
    {
        public int visitorThingId = -1;
        public int validSamples;
        public bool recordedInCurrentVisit;

        public void ExposeData()
        {
            Scribe_Values.Look(ref visitorThingId, "visitorThingId", -1);
            Scribe_Values.Look(ref validSamples, "validSamples", 0);
            Scribe_Values.Look(ref recordedInCurrentVisit, "recordedInCurrentVisit", false);
        }
    }

    /// <summary>
    /// Persisted, bounded dwell state for one display session and its current exhibit.
    /// Visitor identity is the persistent Pawn ThingID; exhibit identity is the statue's
    /// stable StatueUid. The list only holds nearby visitors while they remain in the
    /// stand's room and dwell radius, so it cannot grow into a permanent passer-by ledger.
    /// </summary>
    public sealed class AsfrDwellVisitTracker : IExposable
    {
        public const int RequiredSamples = 3;
        public const int MaxActiveVisitors = 64;

        private string exhibitUid = string.Empty;
        private List<AsfrDwellVisitState> activeVisits = new List<AsfrDwellVisitState>();

        public string ExhibitUid
        {
            get { return exhibitUid ?? string.Empty; }
        }

        public int ActiveCount
        {
            get { return activeVisits != null ? activeVisits.Count : 0; }
        }

        public IReadOnlyList<AsfrDwellVisitState> ActiveVisits
        {
            get { return activeVisits ?? (IReadOnlyList<AsfrDwellVisitState>)new List<AsfrDwellVisitState>(); }
        }

        public void ResetForExhibit(string statueUid)
        {
            if (activeVisits == null)
            {
                activeVisits = new List<AsfrDwellVisitState>();
            }
            else
            {
                activeVisits.Clear();
            }

            exhibitUid = statueUid ?? string.Empty;
        }

        public void Clear()
        {
            if (activeVisits == null)
            {
                activeVisits = new List<AsfrDwellVisitState>();
            }
            else
            {
                activeVisits.Clear();
            }

            exhibitUid = string.Empty;
        }

        /// <summary>
        /// Check the persisted exhibit key against the exhibit actually displayed now.
        /// Same exhibit keeps its progress/recorded marker; a different or absent exhibit clears it.
        /// </summary>
        public void ReconcileExhibit(string currentStatueUid)
        {
            if (string.IsNullOrEmpty(currentStatueUid))
            {
                Clear();
                return;
            }

            if (!string.Equals(ExhibitUid, currentStatueUid, StringComparison.Ordinal))
            {
                ResetForExhibit(currentStatueUid);
            }
        }

        /// <summary>
        /// Feed one existing 60-tick sample. presentVisitorIds are eligible nearby visitors who
        /// are still in the same room/radius even if currently moving, asleep or losing sight.
        /// readyVisitorIds are the subset currently able to supply this sample. Only a visitor
        /// absent from the physical domain is forgotten after being recorded; before the
        /// threshold any invalid/absent sample restarts accumulation.
        /// </summary>
        public List<int> RecordSample(
            string currentStatueUid,
            IReadOnlyList<int> presentVisitorIds,
            IReadOnlyList<int> readyVisitorIds)
        {
            List<int> newlyRecorded = new List<int>();
            if (string.IsNullOrEmpty(currentStatueUid))
            {
                Clear();
                return newlyRecorded;
            }

            if (activeVisits == null)
            {
                activeVisits = new List<AsfrDwellVisitState>();
            }

            ReconcileExhibit(currentStatueUid);

            HashSet<int> present = new HashSet<int>();
            if (presentVisitorIds != null)
            {
                for (int i = 0; i < presentVisitorIds.Count; i++)
                {
                    if (presentVisitorIds[i] >= 0)
                    {
                        present.Add(presentVisitorIds[i]);
                    }
                }
            }

            HashSet<int> ready = new HashSet<int>();
            if (readyVisitorIds != null)
            {
                for (int i = 0; i < readyVisitorIds.Count; i++)
                {
                    int id = readyVisitorIds[i];
                    if (id >= 0 && present.Contains(id))
                    {
                        ready.Add(id);
                    }
                }
            }

            int index = 0;
            while (index < activeVisits.Count)
            {
                AsfrDwellVisitState state = activeVisits[index];
                if (state == null || state.visitorThingId < 0 || !present.Contains(state.visitorThingId))
                {
                    activeVisits.RemoveAt(index);
                    continue;
                }

                if (state.recordedInCurrentVisit)
                {
                    state.validSamples = RequiredSamples;
                    index++;
                    continue;
                }

                if (!ready.Contains(state.visitorThingId))
                {
                    // An interruption before the threshold must accumulate from zero again.
                    state.validSamples = 0;
                    index++;
                    continue;
                }

                state.validSamples++;
                if (state.validSamples >= RequiredSamples)
                {
                    state.validSamples = RequiredSamples;
                    state.recordedInCurrentVisit = true;
                    newlyRecorded.Add(state.visitorThingId);
                }

                index++;
            }

            if (readyVisitorIds != null)
            {
                HashSet<int> tracked = new HashSet<int>();
                for (int i = 0; i < activeVisits.Count; i++)
                {
                    if (activeVisits[i] != null)
                    {
                        tracked.Add(activeVisits[i].visitorThingId);
                    }
                }

                for (int i = 0; i < readyVisitorIds.Count; i++)
                {
                    int id = readyVisitorIds[i];
                    if (!ready.Contains(id) || !tracked.Add(id))
                    {
                        continue;
                    }

                    if (activeVisits.Count >= MaxActiveVisitors)
                    {
                        // Fail closed for new visitors while preserving already tracked ones.
                        break;
                    }

                    AsfrDwellVisitState state = new AsfrDwellVisitState
                    {
                        visitorThingId = id,
                        validSamples = 1,
                        recordedInCurrentVisit = RequiredSamples <= 1
                    };
                    activeVisits.Add(state);
                    if (state.recordedInCurrentVisit)
                    {
                        newlyRecorded.Add(id);
                    }
                }
            }

            return newlyRecorded;
        }

        /// <summary>
        /// A successfully completed explicit Admire is already one real visit. Occupy the
        /// current visit marker without emitting Observed, so the passive sampler cannot add
        /// a second record for that same visit until the visitor actually leaves and returns.
        /// </summary>
        public bool MarkExplicitVisitRecorded(string currentStatueUid, int visitorThingId)
        {
            if (string.IsNullOrEmpty(currentStatueUid) || visitorThingId < 0)
            {
                return false;
            }

            if (activeVisits == null)
            {
                activeVisits = new List<AsfrDwellVisitState>();
            }

            ReconcileExhibit(currentStatueUid);
            for (int i = 0; i < activeVisits.Count; i++)
            {
                AsfrDwellVisitState existing = activeVisits[i];
                if (existing != null && existing.visitorThingId == visitorThingId)
                {
                    existing.validSamples = RequiredSamples;
                    if (existing.recordedInCurrentVisit)
                    {
                        return false;
                    }

                    existing.recordedInCurrentVisit = true;
                    return true;
                }
            }

            if (activeVisits.Count >= MaxActiveVisitors)
            {
                return false;
            }

            activeVisits.Add(new AsfrDwellVisitState
            {
                visitorThingId = visitorThingId,
                validSamples = RequiredSamples,
                recordedInCurrentVisit = true
            });
            return true;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref exhibitUid, "MEASFR_DwellExhibitUid", string.Empty);
            Scribe_Collections.Look(ref activeVisits, "MEASFR_DwellActiveVisits", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                NormalizeAfterLoad();
            }
        }

        private void NormalizeAfterLoad()
        {
            if (exhibitUid == null)
            {
                exhibitUid = string.Empty;
            }

            if (activeVisits == null)
            {
                activeVisits = new List<AsfrDwellVisitState>();
            }

            if (string.IsNullOrEmpty(exhibitUid))
            {
                activeVisits.Clear();
                return;
            }

            List<AsfrDwellVisitState> normalized = new List<AsfrDwellVisitState>();
            for (int i = 0; i < activeVisits.Count; i++)
            {
                AsfrDwellVisitState state = activeVisits[i];
                if (state == null || state.visitorThingId < 0)
                {
                    continue;
                }

                AsfrDwellVisitState existing = null;
                for (int j = 0; j < normalized.Count; j++)
                {
                    if (normalized[j].visitorThingId == state.visitorThingId)
                    {
                        existing = normalized[j];
                        break;
                    }
                }

                bool recorded = state.recordedInCurrentVisit;
                int validSamples;
                if (recorded)
                {
                    validSamples = RequiredSamples;
                }
                else
                {
                    validSamples = state.validSamples < 0 ? 0 : state.validSamples;
                    // An incomplete saved segment must not turn into a fresh credit on load.
                    if (validSamples >= RequiredSamples)
                    {
                        validSamples = RequiredSamples - 1;
                    }
                }

                if (existing != null)
                {
                    existing.recordedInCurrentVisit |= recorded;
                    if (existing.recordedInCurrentVisit)
                    {
                        existing.validSamples = RequiredSamples;
                    }
                    else if (validSamples > existing.validSamples)
                    {
                        existing.validSamples = validSamples;
                    }

                    continue;
                }

                if (normalized.Count >= MaxActiveVisitors)
                {
                    continue;
                }

                normalized.Add(new AsfrDwellVisitState
                {
                    visitorThingId = state.visitorThingId,
                    validSamples = validSamples,
                    recordedInCurrentVisit = recorded
                });
            }

            activeVisits = normalized;
        }
    }
}
