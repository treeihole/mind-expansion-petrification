using System;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Outcome of the one targeted vanilla melee attempt allowed for a single administration
    /// job. Unavailable does not consume the attempt: sleep, anesthesia or downed may end
    /// during the 120-tick work window and a later effective work tick retries.
    /// </summary>
    public enum AsfrAnimalCounterattackOutcome
    {
        Unavailable = 0,
        StartedNew = 1,
        AlreadyAttacking = 2
    }

    public enum AsfrAnimalCatalystCommitAbort
    {
        None = 0,
        RetaliationImpact = 1,
        NoCounterattackWindow = 2,
        WorkNotStarted = 3,
        AlreadyFinalized = 4
    }

    /// <summary>
    /// Pure, save-friendly state for ONE animal catalyst JobDriver. The driver persists every
    /// field with its own Job and binds them to the job load id, worker Pawn id and target
    /// animal Pawn id. Reload and movement re-approach therefore cannot reset the one-attempt
    /// budget or lift a locked interruption. Runtime-only code decides whether a vanilla hit
    /// notification belongs to this exact animal; this class makes the consequential rules
    /// executable offline without RimWorld.
    /// </summary>
    public sealed class AsfrAnimalCatalystAttemptState
    {
        public int jobLoadId = -1;
        public int animalId = -1;
        public int workerId = -1;
        public int workStartedTick = -1;
        public int lastWorkTick = -1;
        public bool counterattackObserved;
        public bool counterattackStartedNew;
        public int counterattackStartedTick = -1;
        public bool interrupted;
        public int interruptedTick = -1;
        public bool commitStarted;
        public bool applied;
        public int appliedTick = -1;
        public int doseBefore = -1;
        public int doseAfter = -1;
        public bool doseConserved;

        public bool IsBound
        {
            get { return jobLoadId >= 0 && animalId >= 0 && workerId >= 0; }
        }

        public bool Matches(int expectedJobLoadId, int expectedAnimalId, int expectedWorkerId)
        {
            return IsBound
                && jobLoadId == expectedJobLoadId
                && animalId == expectedAnimalId
                && workerId == expectedWorkerId;
        }

        /// <summary>
        /// First bind adopts the current job and both identities. A later bind is accepted only
        /// for the same three identities; a missing/legacy state starts unbound and fails closed
        /// until the live job supplies all three values.
        /// </summary>
        public bool Bind(int expectedJobLoadId, int expectedAnimalId, int expectedWorkerId)
        {
            if (expectedJobLoadId < 0 || expectedAnimalId < 0 || expectedWorkerId < 0)
            {
                return false;
            }

            if (!IsBound)
            {
                jobLoadId = expectedJobLoadId;
                animalId = expectedAnimalId;
                workerId = expectedWorkerId;
                return true;
            }

            return Matches(expectedJobLoadId, expectedAnimalId, expectedWorkerId);
        }

        public bool CanAttemptCounterattack
        {
            get
            {
                return IsBound
                    && workStartedTick >= 0
                    && !counterattackObserved
                    && !interrupted
                    && !commitStarted
                    && !applied;
            }
        }

        /// <summary>
        /// Called at each effective tick of the 120-tick work toil. The first tick opens the
        /// counterattack window; later retreat/re-approach ticks only extend the last work tick.
        /// </summary>
        public bool RecordWorkTick(int tick)
        {
            if (!IsBound || tick < 0 || interrupted || commitStarted || applied)
            {
                return false;
            }

            if (workStartedTick < 0)
            {
                workStartedTick = tick;
            }

            if (tick > lastWorkTick)
            {
                lastWorkTick = tick;
            }

            return true;
        }

        public bool RecordCounterattackOutcome(AsfrAnimalCounterattackOutcome outcome, int tick)
        {
            if (!CanAttemptCounterattack || tick < 0)
            {
                return false;
            }

            if (outcome == AsfrAnimalCounterattackOutcome.Unavailable)
            {
                return false;
            }

            counterattackObserved = true;
            counterattackStartedNew = outcome == AsfrAnimalCounterattackOutcome.StartedNew;
            counterattackStartedTick = tick;
            return true;
        }

        /// <summary>
        /// A valid notification is an actual external impact from THIS animal on THIS worker
        /// after work began and before finalization. The id check is deliberately part of the
        /// pure state so third-party damage can never consume the animal's interrupt.
        /// </summary>
        public bool RecordValidImpact(int instigatorAnimalId, int receiverWorkerId, int tick)
        {
            if (!IsBound
                || workStartedTick < 0
                || tick < 0
                || instigatorAnimalId != animalId
                || receiverWorkerId != workerId
                || interrupted
                || commitStarted
                || applied)
            {
                return false;
            }

            interrupted = true;
            interruptedTick = tick;
            return true;
        }

        public AsfrAnimalCatalystCommitAbort GetPreCommitAbort()
        {
            if (applied || commitStarted)
            {
                return AsfrAnimalCatalystCommitAbort.AlreadyFinalized;
            }

            if (interrupted)
            {
                return AsfrAnimalCatalystCommitAbort.RetaliationImpact;
            }

            if (workStartedTick < 0 || lastWorkTick < 0)
            {
                return AsfrAnimalCatalystCommitAbort.WorkNotStarted;
            }

            // The final effective work tick is not a real counterattack window. Abort this
            // dose instead of starting a new vanilla melee job and settling in the same turn.
            if (counterattackStartedNew
                && counterattackStartedTick >= 0
                && counterattackStartedTick >= lastWorkTick)
            {
                return AsfrAnimalCatalystCommitAbort.NoCounterattackWindow;
            }

            return AsfrAnimalCatalystCommitAbort.None;
        }

        /// <summary>
        /// Single finalization gate. Setting commitStarted before the synchronous Apply makes
        /// a reload/re-entered settle toil preserve the dose instead of applying twice.
        /// </summary>
        public bool TryBeginCommit(int tick, out AsfrAnimalCatalystCommitAbort abort)
        {
            abort = GetPreCommitAbort();
            if (abort != AsfrAnimalCatalystCommitAbort.None)
            {
                return false;
            }

            commitStarted = true;
            return true;
        }

        /// <summary>
        /// Records the one successful Apply and verifies exact one-vial conservation. A second
        /// call is always rejected; a mismatched count is still marked applied so no replay can
        /// deduct again, while doseConserved records that the caller must investigate.
        /// </summary>
        public bool RecordApplied(int tick, int before, int after)
        {
            if (!commitStarted || applied || interrupted || tick < 0 || before < 1 || after < 0)
            {
                return false;
            }

            applied = true;
            appliedTick = tick;
            doseBefore = before;
            doseAfter = after;
            doseConserved = after == AsfrAnimalPolicy.VialCountAfterCommit(
                before,
                AsfrAnimalCatalystCommitDecision.ConsumeOne);
            return doseConserved;
        }
    }
}
