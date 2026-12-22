using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    public class JobDriver_AdmireSealedPawn : JobDriver
    {
        private const TargetIndex TargetInd = TargetIndex.A;
        private const TargetIndex WatchCellInd = TargetIndex.B;
        private const int AdmireTicks = 180;

        private Thing TargetThing
        {
            get { return job.GetTarget(TargetInd).Thing; }
        }

        private Building_AsfrDisplayStand Stand
        {
            get { return TargetThing as Building_AsfrDisplayStand; }
        }

        /// <summary>
        /// Exact original person captured when this Job was created. Target C is part of the
        /// Job's normal serialized target data (no new Pawn/save field). Capturing the person,
        /// rather than only the display shell, also rejects a statue whose InnerPawn was
        /// swapped/replaced while this Job was in flight. Jobs created before B3-1 have no
        /// captured identity and therefore fail closed rather than guessing.
        /// </summary>
        private Pawn ExpectedOriginalPawn
        {
            get { return job != null ? job.GetTarget(TargetIndex.C).Thing as Pawn : null; }
        }

        private Thing ResolveCurrentExhibit()
        {
            Thing direct = TargetThing as Thing_AsfrLivingStatue;
            if (direct != null)
            {
                return direct;
            }

            return AsfrAdmirePreferenceRules.GetDisplayedExhibit(Stand);
        }

        /// <summary>
        /// The stand path must never silently follow a removed or replaced exhibit.
        /// The direct statue path already targets the exact statue, but is still checked
        /// against Target C for one consistent fail-closed rule on both paths.
        /// </summary>
        private bool IsExpectedExhibitStillPresent()
        {
            Pawn expected = ExpectedOriginalPawn;
            if (expected == null)
            {
                return false;
            }

            Thing current = ResolveCurrentExhibit();
            Thing_AsfrLivingStatue statue = current as Thing_AsfrLivingStatue;
            if (statue != null)
            {
                return !statue.Destroyed
                    && statue.Spawned
                    && statue.HasInnerPawn
                    && ReferenceEquals(statue.InnerPawn, expected);
            }

            Pawn original = current as Pawn;
            Building_AsfrDisplayStand stand = Stand;
            return original != null
                && stand != null
                && stand.HasDisplayedSealedPawn
                && ReferenceEquals(stand.DisplayedPawn, original)
                && ReferenceEquals(original, expected);
        }

        private bool CanKeepWatchingFromCurrentPosition()
        {
            if (!AsfrAdmireRules.IsEligibleAdmirer(pawn) || !IsExpectedExhibitStillPresent())
            {
                return false;
            }

            Thing exhibit = ResolveCurrentExhibit();
            return exhibit != null && exhibit.Map == pawn.Map && AsfrAdmireRules.HasObservationPosition(pawn, exhibit);
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(job.GetTarget(WatchCellInd), job, 1, -1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDestroyedOrNull(TargetInd);
            this.FailOn(() => !IsExpectedExhibitStillPresent());

            yield return Toils_Goto.GotoCell(WatchCellInd, PathEndMode.OnCell);

            Toil watch = Toils_General.Wait(AdmireTicks, TargetInd);
            watch.tickIntervalAction = delegate(int delta)
            {
                // JoyTickCheckEnd itself does not test sight or whether the watcher is actually
                // asleep. Guard the gain before touching Need_Joy so a lost gaze can never earn
                // one more interval; earlier valid intervals are intentionally not refunded.
                if (!CanKeepWatchingFromCurrentPosition())
                {
                    return;
                }

                pawn.rotationTracker.FaceTarget(TargetThing);
                JoyUtility.JoyTickCheckEnd(pawn, delta, JoyTickFullJoyAction.None, 1f, Stand);
            };
            watch.FailOn(() =>
                TargetThing == null
                || !TargetThing.Spawned
                || !CanKeepWatchingFromCurrentPosition());
            yield return watch;

            Toil settle = ToilMaker.MakeToil("AsfrSettleAdmire");
            settle.defaultCompleteMode = ToilCompleteMode.Instant;
            settle.initAction = delegate
            {
                // Re-check at the settlement boundary as well as in FailOn. If the exhibit
                // was withdrawn or replaced during the job, neither the old nor replacement
                // person/statue receives an Admired event or any other credit.
                if (!CanKeepWatchingFromCurrentPosition())
                {
                    return;
                }

                Pawn expectedOriginal = ExpectedOriginalPawn;
                Thing_AsfrLivingStatue st = ResolveCurrentExhibit() as Thing_AsfrLivingStatue;
                if (st != null)
                {
                    Room room = st.GetRoom();
                    string roomLabel = room != null && !room.PsychologicallyOutdoors && room.Role != null
                        ? room.Role.label
                        : MindExpansionText.T("MEASFR_Stand_Outdoors");
                    st.RecordObjectiveEvent("MEASFR_StatueEvt_Admired", pawn.LabelShort, roomLabel);
                    st.RecordPendingInteraction(
                        AsfrStatueInteractionKind.Admire,
                        pawn,
                        !Comp_AsfrSocialExperience.IsQuietPrivateRoom(room),
                        roomLabel);
                    Building_AsfrDisplayStand owningStand = Stand;
                    if (owningStand == null)
                    {
                        Building_AsfrDisplayStand.TryGetStandForStatue(st, out owningStand);
                    }

                    if (owningStand != null)
                    {
                        // This completed explicit Admire is one real visit. Passive sampling
                        // must not add an Observed record for that same visit while the watcher
                        // remains in range; an actual departure clears the marker.
                        owningStand.NotifyExplicitAdmireSettled(st, pawn);
                    }

                    return;
                }

                Building_AsfrDisplayStand s = Stand;
                Pawn original = expectedOriginal;
                if (s != null
                    && original != null
                    && s.HasDisplayedSealedPawn
                    && ReferenceEquals(s.DisplayedPawn, original))
                {
                    Comp_AsfrSocialExperience social = original.GetComp<Comp_AsfrSocialExperience>();
                    if (social != null)
                    {
                        social.RecordExperience(pawn, AsfrVisitKind.Admire, s.GetRoom());
                    }
                }
            };
            yield return settle;
        }

        public static Job TryCreateJob(Pawn visitor, Building_AsfrDisplayStand stand)
        {
            if (visitor == null
                || stand == null
                || !stand.Spawned
                || stand.Map == null
                || visitor.Map != stand.Map
                || !stand.HasDisplayedAny
                || !AsfrAdmireRules.IsEligibleAdmirer(visitor))
            {
                return null;
            }

            if (ReferenceEquals(stand.DisplayedPawn, visitor)
                || (stand.DisplayedStatue != null && ReferenceEquals(stand.DisplayedStatue.InnerPawn, visitor)))
            {
                return null;
            }

            Pawn expectedOriginal = AsfrAdmirePreferenceRules.GetOriginalPawnForWeight(stand);
            if (expectedOriginal == null || !AsfrAnimalRules.IsHumanSubject(expectedOriginal))
            {
                return null;
            }

            IntVec3 watchCell;
            if (!TryFindWatchCell(visitor, stand, out watchCell))
            {
                return null;
            }

            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.AdmireSealedJobDefName);
            return def != null ? JobMaker.MakeJob(def, stand, watchCell, expectedOriginal) : null;
        }

        public static Job TryCreateJobForStatue(Pawn visitor, Thing_AsfrLivingStatue statue)
        {
            if (visitor == null
                || statue == null
                || !statue.Spawned
                || statue.Map == null
                || visitor.Map != statue.Map
                || !statue.HasInnerPawn
                || !AsfrAdmireRules.IsEligibleAdmirer(visitor)
                || !AsfrAnimalRules.IsHumanSubject(statue.InnerPawn)
                || ReferenceEquals(statue.InnerPawn, visitor))
            {
                return null;
            }

            IntVec3 watchCell;
            if (!TryFindWatchCell(visitor, statue, out watchCell))
            {
                return null;
            }

            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.AdmireSealedJobDefName);
            return def != null ? JobMaker.MakeJob(def, statue, watchCell, statue.InnerPawn) : null;
        }

        private static bool TryFindWatchCell(Pawn visitor, Thing target, out IntVec3 result)
        {
            result = IntVec3.Invalid;
            Map map = target.Map;
            Room targetRoom = target.GetRoom();
            int radial = GenRadial.NumCellsInRadius(2.8f);
            for (int i = 1; i < radial; i++)
            {
                IntVec3 c = target.Position + GenRadial.RadialPattern[i];
                if (!c.InBounds(map) || !c.Standable(map) || c.Fogged(map))
                {
                    continue;
                }

                if (targetRoom != null && !targetRoom.PsychologicallyOutdoors && c.GetRoom(map) != targetRoom)
                {
                    continue;
                }

                if (!GenSight.LineOfSight(c, target.Position, map, true))
                {
                    continue;
                }

                if (!visitor.CanReserveAndReach(c, PathEndMode.OnCell, Danger.Some))
                {
                    continue;
                }

                result = c;
                return true;
            }

            return false;
        }
    }

    public class JoyGiver_AdmireAsfrStatue : JoyGiver
    {
        private sealed class AdmireCandidate
        {
            public Building_AsfrDisplayStand stand;
            public float weight;
            public int stableKey;
        }

        public override Job TryGiveJob(Pawn pawn)
        {
            if (pawn == null
                || pawn.Map == null
                || !MindExpansionEligibility.IsEligibleAdult(pawn)
                || !AsfrAdmireRules.IsEligibleAdmirer(pawn))
            {
                return null;
            }

            List<AdmireCandidate> candidates = new List<AdmireCandidate>();
            HashSet<int> seenStandKeys = new HashSet<int>();
            IReadOnlyList<Building_AsfrDisplayStand> stands = Building_AsfrDisplayStand.GetStandsOnMap(pawn.Map);
            for (int i = 0; i < stands.Count; i++)
            {
                Building_AsfrDisplayStand stand = stands[i];
                if (!IsLegalAutonomousCandidate(pawn, stand))
                {
                    continue;
                }

                if (!seenStandKeys.Add(stand.thingIDNumber))
                {
                    continue;
                }

                candidates.Add(new AdmireCandidate
                {
                    stand = stand,
                    weight = AsfrAdmirePreferenceRules.GetAdmireWeightForStand(
                        pawn,
                        stand,
                        AsfrSolidificationRules.CurrentTick),
                    stableKey = stand.thingIDNumber
                });
            }

            if (candidates.Count == 0)
            {
                return null;
            }

            // The registry list follows SpawnSetup/DeSpawn registration order. Sorting by
            // the persistent ThingID makes the weighted cumulative order independent of
            // that registration order without ever always choosing the minimum ID.
            candidates.Sort((a, b) => a.stableKey.CompareTo(b.stableKey));

            while (candidates.Count > 0)
            {
                AdmireCandidate chosen;
                if (!GenCollection.TryRandomElementByWeight(
                        candidates,
                        candidate => candidate.weight,
                        out chosen)
                    || chosen == null)
                {
                    return null;
                }

                // Use the normal game RNG once for this weighted draw. A failed reachability
                // check removes only this candidate and redraws from the remainder; every
                // stand can be checked at most once. The exact returned Job is never redrawn.
                Job job = JobDriver_AdmireSealedPawn.TryCreateJob(pawn, chosen.stand);
                if (job != null)
                {
                    return job;
                }

                candidates.Remove(chosen);
            }

            return null;
        }

        private static bool IsLegalAutonomousCandidate(Pawn pawn, Building_AsfrDisplayStand stand)
        {
            if (pawn == null
                || stand == null
                || !stand.Spawned
                || stand.Map != pawn.Map
                || !stand.HasDisplayedAny
                || ReferenceEquals(stand.DisplayedPawn, pawn))
            {
                return false;
            }

            Thing_AsfrLivingStatue displayedStatue = stand.DisplayedStatue;
            if (displayedStatue != null
                && (!displayedStatue.HasInnerPawn || !AsfrAnimalRules.IsHumanSubject(displayedStatue.InnerPawn)))
            {
                return false;
            }

            if (displayedStatue != null && ReferenceEquals(displayedStatue.InnerPawn, pawn))
            {
                return false;
            }

            if (displayedStatue == null
                && stand.DisplayedPawn != null
                && !AsfrAnimalRules.IsHumanSubject(stand.DisplayedPawn))
            {
                return false;
            }

            if (stand.IsForbidden(pawn))
            {
                return false;
            }

            Room room = stand.GetRoom();
            return room != null && !room.PsychologicallyOutdoors;
        }
    }
}
