using System;
using System.Collections.Generic;
using System.Globalization;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Player-ordered close administration of one catalyst vial to an opened eligible
    /// wild animal. The target and exactly one vial are reserved up front. During the
    /// 120-tick work window an awake high-risk animal gets ONE real targeted vanilla
    /// AttackMelee attempt. A real external impact from that exact animal interrupts
    /// the attempt before Apply; misses and a job merely entering cooldown do not.
    /// Work or interruption before the final synchronous check consumes nothing.
    /// </summary>
    public class JobDriver_AdministerAnimalCatalyst : JobDriver
    {
        private const TargetIndex AnimalInd = TargetIndex.A;
        private const TargetIndex VialInd = TargetIndex.B;
        public const int WorkTicks = 120;

        private readonly AsfrAnimalCatalystAttemptState attemptState = new AsfrAnimalCatalystAttemptState();
        private string expectedMaterialDefName = string.Empty;
        private bool interruptionMessageSent;
        private string lastCounterattackUnavailableReason;

        private Pawn Animal
        {
            get { return job != null ? job.GetTarget(AnimalInd).Thing as Pawn : null; }
        }

        private Thing Vial
        {
            get { return job != null ? job.GetTarget(VialInd).Thing : null; }
        }

        private int JobLoadId
        {
            get { return job != null ? job.loadID : -1; }
        }

        private int WorkerId
        {
            get { return pawn != null ? pawn.thingIDNumber : -1; }
        }

        private static bool HasExistingSolidification(Pawn animal)
        {
            Hediff_AsfrSolidification existing;
            return animal != null && AsfrApi.TryGet(animal, out existing);
        }

        public override void ExposeData()
        {
            base.ExposeData();

            // Old in-flight jobs have none of these keys. Scribe's defaults reconstruct an
            // unbound/not-started state safely; they never backfill an attempted attack or
            // an interruption as if it had happened.
            Scribe_Values.Look(ref attemptState.jobLoadId, "MEASFR_AnimalCatalystAttempt_JobLoadId", -1);
            Scribe_Values.Look(ref attemptState.animalId, "MEASFR_AnimalCatalystAttempt_AnimalId", -1);
            Scribe_Values.Look(ref attemptState.workerId, "MEASFR_AnimalCatalystAttempt_WorkerId", -1);
            Scribe_Values.Look(ref attemptState.workStartedTick, "MEASFR_AnimalCatalystAttempt_WorkStartedTick", -1);
            Scribe_Values.Look(ref attemptState.lastWorkTick, "MEASFR_AnimalCatalystAttempt_LastWorkTick", -1);
            Scribe_Values.Look(ref attemptState.counterattackObserved, "MEASFR_AnimalCatalystAttempt_CounterattackObserved", false);
            Scribe_Values.Look(ref attemptState.counterattackStartedNew, "MEASFR_AnimalCatalystAttempt_CounterattackStartedNew", false);
            Scribe_Values.Look(ref attemptState.counterattackStartedTick, "MEASFR_AnimalCatalystAttempt_CounterattackStartedTick", -1);
            Scribe_Values.Look(ref attemptState.interrupted, "MEASFR_AnimalCatalystAttempt_Interrupted", false);
            Scribe_Values.Look(ref attemptState.interruptedTick, "MEASFR_AnimalCatalystAttempt_InterruptedTick", -1);
            Scribe_Values.Look(ref attemptState.commitStarted, "MEASFR_AnimalCatalystAttempt_CommitStarted", false);
            Scribe_Values.Look(ref attemptState.applied, "MEASFR_AnimalCatalystAttempt_Applied", false);
            Scribe_Values.Look(ref attemptState.appliedTick, "MEASFR_AnimalCatalystAttempt_AppliedTick", -1);
            Scribe_Values.Look(ref attemptState.doseBefore, "MEASFR_AnimalCatalystAttempt_DoseBefore", -1);
            Scribe_Values.Look(ref attemptState.doseAfter, "MEASFR_AnimalCatalystAttempt_DoseAfter", -1);
            Scribe_Values.Look(ref attemptState.doseConserved, "MEASFR_AnimalCatalystAttempt_DoseConserved", false);
            Scribe_Values.Look(ref expectedMaterialDefName, "MEASFR_AnimalCatalystAttempt_ExpectedMaterial", string.Empty);
            Scribe_Values.Look(ref interruptionMessageSent, "MEASFR_AnimalCatalystAttempt_MessageSent", false);
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            if (!BindAttempt())
            {
                return false;
            }

            return pawn.Reserve(Animal, job, 1, -1, null, errorOnFailed)
                && pawn.Reserve(Vial, job, 1, 1, null, errorOnFailed);
        }

        public static bool CanCreateJob(Pawn actor, Pawn animal, Thing vial, out string failureKey)
        {
            failureKey = null;
            string material;
            if (!AsfrAnimalRules.TryValidateCatalystApplication(
                    actor,
                    animal,
                    vial,
                    false,
                    out failureKey,
                    out material))
            {
                return false;
            }

            if (animal == actor
                || !actor.CanReserveAndReach(animal, PathEndMode.Touch, Danger.Some, 1, -1, null, false))
            {
                failureKey = "MEASFR_Animal_Apply_NoTargetPath";
                return false;
            }

            if (!actor.CanReserveAndReach(vial, PathEndMode.ClosestTouch, Danger.Some, 1, 1, null, false))
            {
                failureKey = "MEASFR_Animal_Apply_NoVialPath";
                return false;
            }

            return true;
        }

        public static Job CreateJob(Pawn actor, Pawn animal, Thing vial, out string failureKey)
        {
            if (!CanCreateJob(actor, animal, vial, out failureKey))
            {
                return null;
            }

            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(
                AsfrSolidificationRules.AdministerAnimalCatalystJobDefName);
            if (def == null)
            {
                failureKey = "MEASFR_Animal_Apply_Failed";
                return null;
            }

            Job job = JobMaker.MakeJob(def, animal, vial);
            job.count = 1;
            return job;
        }

        private bool BindAttempt()
        {
            Pawn target = Animal;
            if (job == null || pawn == null || target == null)
            {
                return false;
            }

            return attemptState.Bind(job.loadID, target.thingIDNumber, pawn.thingIDNumber);
        }

        /// <summary>
        /// Revalidates the exact vial reserved by the job, not merely "some usable vial" in
        /// the worker's hands. Once the selected material is bound, a swap to another material
        /// (or to another stack object) is rejected before any counterattack/Apply.
        /// </summary>
        private bool TryGetSelectedVial(out Thing carried, out string material)
        {
            carried = pawn != null && pawn.carryTracker != null
                ? pawn.carryTracker.CarriedThing
                : null;
            material = null;
            if (carried == null
                || carried.Destroyed
                || carried.stackCount < 1
                || !ReferenceEquals(carried, Vial)
                || !AsfrAnimalRules.TryResolveCatalystMaterial(carried, out material))
            {
                material = null;
                return false;
            }

            if (!string.IsNullOrEmpty(expectedMaterialDefName)
                && !string.Equals(expectedMaterialDefName, material, StringComparison.Ordinal))
            {
                material = null;
                return false;
            }

            return true;
        }

        private bool EnsureExpectedMaterial(string material)
        {
            if (string.IsNullOrEmpty(material))
            {
                return false;
            }

            if (string.IsNullOrEmpty(expectedMaterialDefName))
            {
                expectedMaterialDefName = material;
                return true;
            }

            return string.Equals(expectedMaterialDefName, material, StringComparison.Ordinal);
        }

        private AsfrAnimalCatalystCommitAbort CurrentCommitAbort()
        {
            // A live job/target mismatch is fail-closed before the state's ordinary checks.
            if (!BindAttempt())
            {
                return AsfrAnimalCatalystCommitAbort.WorkNotStarted;
            }

            return attemptState.GetPreCommitAbort();
        }

        private void TryEnsureCounterattack(Pawn target, int tick)
        {
            if (target == null || pawn == null || !attemptState.CanAttemptCounterattack)
            {
                return;
            }

            if (!AsfrAnimalRules.IsHighRisk(target))
            {
                return;
            }

            AsfrAnimalCounterattackOutcome outcome = AsfrAnimalCounterattackOutcome.Unavailable;
            string reason;
            try
            {
                AsfrAnimalCounterattack.TryStart(target, pawn, out outcome, out reason);
            }
            catch (Exception ex)
            {
                reason = "exception:" + ex.GetType().Name;
                Log.Error("[ASFR][AnimalCounterattack] Targeted retaliation threw: "
                    + ex.GetType().Name + ": " + ex.Message);
                if (AsfrAnimalCatalystTrace.Enabled)
                {
                    AsfrAnimalCatalystTrace.Event(
                        "counterattack_exception",
                        JobLoadId,
                        WorkerId,
                        target.thingIDNumber,
                        "exception=" + ex.GetType().Name);
                }

                return;
            }

            if (outcome == AsfrAnimalCounterattackOutcome.Unavailable)
            {
                if (AsfrAnimalCatalystTrace.Enabled
                    && !string.Equals(lastCounterattackUnavailableReason, reason, StringComparison.Ordinal))
                {
                    lastCounterattackUnavailableReason = reason;
                    AsfrAnimalCatalystTrace.Event(
                        "counterattack_unavailable",
                        JobLoadId,
                        WorkerId,
                        target.thingIDNumber,
                        "reason=" + (reason ?? string.Empty));
                }

                return;
            }

            if (attemptState.RecordCounterattackOutcome(outcome, tick))
            {
                if (AsfrAnimalCatalystTrace.Enabled)
                {
                    AsfrAnimalCatalystTrace.Event(
                        "animal_ready",
                        JobLoadId,
                        WorkerId,
                        target.thingIDNumber,
                        string.IsNullOrEmpty(lastCounterattackUnavailableReason)
                            ? "firstEffectiveWindow=true"
                            : "after=" + lastCounterattackUnavailableReason);
                    Job attackJob = target.CurJob;
                    int attackJobId = attackJob != null ? attackJob.loadID : -1;
                    string attackDef = attackJob != null && attackJob.def != null
                        ? attackJob.def.defName
                        : "none";
                    AsfrAnimalCatalystTrace.Event(
                        "attack_target",
                        JobLoadId,
                        WorkerId,
                        target.thingIDNumber,
                        "outcome=" + outcome
                        + " reason=" + (reason ?? string.Empty)
                        + " attackJob=" + attackJobId.ToString(CultureInfo.InvariantCulture)
                        + " attackDef=" + attackDef);
                }

                lastCounterattackUnavailableReason = null;
            }
        }

        private void StopForInterruption()
        {
            if (pawn != null && job != null && ReferenceEquals(pawn.CurJob, job))
            {
                EndJobWith(JobCondition.InterruptForced);
            }
        }

        /// <summary>
        /// Uses only the virtual JobDriver damage notification. Vanilla melee construction sets
        /// CheckForJobOverride=true and instigator=the attacking animal; the hit path reaches
        /// this override from both PreApplyDamage (apparel absorption) and PostApplyDamage.
        /// We only lock the attempt here; the work/commit checkpoints perform the safe end.
        /// </summary>
        public override void Notify_DamageTaken(DamageInfo dinfo)
        {
            base.Notify_DamageTaken(dinfo);

            Pawn target = Animal;
            if (job == null || pawn == null || target == null)
            {
                return;
            }

            int tick = AsfrSolidificationRules.CurrentTick;
            int animalId = target.thingIDNumber;
            Thing instigator = dinfo.Instigator;
            int instigatorId = instigator != null ? instigator.thingIDNumber : -1;
            string damageDefName = dinfo.Def != null ? dinfo.Def.defName : "null";

            if (!BindAttempt())
            {
                AsfrAnimalCatalystTrace.Event(
                    "damage_identity_mismatch_ignored",
                    JobLoadId,
                    WorkerId,
                    animalId,
                    "instigator=" + instigatorId.ToString(CultureInfo.InvariantCulture));
                return;
            }

            if (!ReferenceEquals(instigator, target))
            {
                AsfrAnimalCatalystTrace.Event(
                    "foreign_damage_ignored",
                    JobLoadId,
                    WorkerId,
                    animalId,
                    "instigator=" + instigatorId.ToString(CultureInfo.InvariantCulture)
                    + " def=" + damageDefName
                    + " rawAmount=" + dinfo.Amount.ToString("0.###", CultureInfo.InvariantCulture));
                return;
            }

            if (dinfo.Def == null
                || !dinfo.Def.ExternalViolenceFor(pawn)
                || float.IsNaN(dinfo.Amount)
                || float.IsInfinity(dinfo.Amount)
                || dinfo.Amount <= 0f)
            {
                AsfrAnimalCatalystTrace.Event(
                    "non_impact_ignored",
                    JobLoadId,
                    WorkerId,
                    animalId,
                    "def=" + damageDefName
                    + " rawAmount=" + dinfo.Amount.ToString("0.###", CultureInfo.InvariantCulture));
                return;
            }

            if (attemptState.workStartedTick < 0)
            {
                AsfrAnimalCatalystTrace.Event(
                    "damage_before_work_ignored",
                    JobLoadId,
                    WorkerId,
                    animalId,
                    "def=" + damageDefName
                    + " rawAmount=" + dinfo.Amount.ToString("0.###", CultureInfo.InvariantCulture));
                return;
            }

            if (attemptState.commitStarted || attemptState.applied)
            {
                AsfrAnimalCatalystTrace.Event(
                    "impact_after_commit_ignored",
                    JobLoadId,
                    WorkerId,
                    animalId,
                    "def=" + damageDefName);
                return;
            }

            if (attemptState.RecordValidImpact(animalId, WorkerId, tick))
            {
                // rawAmount is the incoming impact before armor. Actual wound/armor absorption
                // must be read from pawn health by QA; this notification alone is not a wound.
                AsfrAnimalCatalystTrace.Event(
                    "counterattack_impact",
                    JobLoadId,
                    WorkerId,
                    animalId,
                    "def=" + damageDefName
                    + " rawAmount=" + dinfo.Amount.ToString("0.###", CultureInfo.InvariantCulture)
                    + " interruptedTick=" + tick.ToString(CultureInfo.InvariantCulture));
            }
        }

        private void DropCarriedVialIfStillHeld()
        {
            try
            {
                if (pawn == null
                    || pawn.Destroyed
                    || pawn.Dead
                    || pawn.carryTracker == null
                    || pawn.Map == null)
                {
                    return;
                }

                Thing carried = pawn.carryTracker.CarriedThing;
                Thing expected = Vial;
                if (carried == null
                    || carried.Destroyed
                    || expected == null
                    || !ReferenceEquals(carried, expected))
                {
                    return;
                }

                IntVec3 dropCell = pawn.PositionHeld;
                if (!dropCell.InBounds(pawn.Map))
                {
                    dropCell = pawn.Position;
                }

                if (!dropCell.InBounds(pawn.Map))
                {
                    return;
                }

                Thing _;
                pawn.carryTracker.TryDropCarriedThing(dropCell, ThingPlaceMode.Near, out _);
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR][AnimalCatalyst] Safe vial drop on job finish failed: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDestroyedOrNull(AnimalInd);
            this.FailOnDestroyedOrNull(VialInd);
            this.FailOn(delegate
            {
                if (attemptState.interrupted)
                {
                    return true;
                }

                Pawn target = Animal;
                return target == null
                    || target == pawn
                    || target.Map != pawn.Map
                    || !AsfrAnimalRules.IsEligibleOpenAnimal(target)
                    || HasExistingSolidification(target);
            });
            this.FailOn(() => !AsfrAnimalRules.IsActorReady(pawn));

            AddFinishAction(delegate(JobCondition condition)
            {
                if (attemptState.interrupted && !interruptionMessageSent)
                {
                    interruptionMessageSent = true;
                    Messages.Message(
                        MindExpansionText.T("MEASFR_Animal_Apply_Interrupted"),
                        MessageTypeDefOf.RejectInput,
                        false);
                }

                DropCarriedVialIfStillHeld();
                Pawn target = Animal;
                AsfrAnimalCatalystTrace.Event(
                    "work_end",
                    JobLoadId,
                    WorkerId,
                    target != null ? target.thingIDNumber : attemptState.animalId,
                    "condition=" + condition
                    + " interrupted=" + attemptState.interrupted
                    + " interruptedTick=" + attemptState.interruptedTick.ToString(CultureInfo.InvariantCulture)
                    + " counterattackObserved=" + attemptState.counterattackObserved
                    + " counterattackStartedNew=" + attemptState.counterattackStartedNew
                    + " counterattackStartedTick=" + attemptState.counterattackStartedTick.ToString(CultureInfo.InvariantCulture)
                    + " commitStarted=" + attemptState.commitStarted
                    + " applied=" + attemptState.applied
                    + " appliedTick=" + attemptState.appliedTick.ToString(CultureInfo.InvariantCulture)
                    + " doseBefore=" + attemptState.doseBefore.ToString(CultureInfo.InvariantCulture)
                    + " doseAfter=" + attemptState.doseAfter.ToString(CultureInfo.InvariantCulture)
                    + " doseConserved=" + attemptState.doseConserved);
            });

            yield return Toils_Goto.GotoThing(VialInd, PathEndMode.ClosestTouch)
                .FailOnDestroyedNullOrForbidden(VialInd)
                .FailOnSomeonePhysicallyInteracting(VialInd);

            yield return Toils_Haul.StartCarryThing(VialInd, false, false, false)
                .FailOnDestroyedNullOrForbidden(VialInd);

            Toil approach = Toils_Goto.GotoThing(AnimalInd, PathEndMode.Touch);
            approach.FailOn((Func<bool>)delegate
            {
                Thing carried;
                string material;
                return !TryGetSelectedVial(out carried, out material);
            });
            yield return approach;

            Toil applyWork = Toils_General.Wait(WorkTicks, AnimalInd)
                .WithProgressBarToilDelay(AnimalInd);
            applyWork.AddFailCondition(delegate
            {
                if (!BindAttempt() || attemptState.interrupted)
                {
                    return true;
                }

                if (attemptState.commitStarted || attemptState.applied)
                {
                    return true;
                }

                Thing carried;
                string material;
                if (!TryGetSelectedVial(out carried, out material))
                {
                    return true;
                }

                string failureKey;
                return !AsfrAnimalRules.TryValidateCatalystApplication(
                    pawn,
                    Animal,
                    carried,
                    false,
                    out failureKey,
                    out material);
            });
            applyWork.tickAction = delegate
            {
                Pawn target = Animal;
                if (pawn == null
                    || job == null
                    || target == null
                    || !BindAttempt()
                    || attemptState.commitStarted
                    || attemptState.applied)
                {
                    return;
                }

                int tick = AsfrSolidificationRules.CurrentTick;
                if (attemptState.interrupted)
                {
                    StopForInterruption();
                    return;
                }

                if (!pawn.Position.InBounds(pawn.Map) || !target.Position.InBounds(pawn.Map))
                {
                    return;
                }

                if (pawn.Position.DistanceTo(target.Position) > AsfrAnimalRules.ApplicationContactRange)
                {
                    // Ordinary target movement is followed; an already locked retaliation is
                    // never silently resumed by a fresh approach.
                    if (attemptState.interrupted)
                    {
                        StopForInterruption();
                    }
                    else
                    {
                        JumpToToil(approach);
                    }

                    return;
                }

                Thing carried;
                string material;
                if (!TryGetSelectedVial(out carried, out material)
                    || !EnsureExpectedMaterial(material))
                {
                    return;
                }

                bool wasStarted = attemptState.workStartedTick >= 0;
                if (!attemptState.RecordWorkTick(tick))
                {
                    if (attemptState.interrupted)
                    {
                        StopForInterruption();
                    }

                    return;
                }

                if (!wasStarted)
                {
                    AsfrAnimalCatalystTrace.Event(
                        "work_start",
                        JobLoadId,
                        WorkerId,
                        target.thingIDNumber,
                        "jobDef=" + (job.def != null ? job.def.defName : "null")
                        + " material=" + material
                        + " vialStack=" + carried.stackCount.ToString(CultureInfo.InvariantCulture)
                        + " distance=" + pawn.Position.DistanceTo(target.Position).ToString("0.###", CultureInfo.InvariantCulture));
                }

                if (attemptState.interrupted)
                {
                    StopForInterruption();
                    return;
                }

                TryEnsureCounterattack(target, tick);

                // The notification could arrive synchronously inside job setup in a future
                // game build. Never let this tick continue into a later settle/Apply.
                if (attemptState.interrupted)
                {
                    StopForInterruption();
                }
            };
            yield return applyWork;

            Toil settle = ToilMaker.MakeToil("AsfrSettleAnimalCatalyst");
            settle.defaultCompleteMode = ToilCompleteMode.Instant;
            settle.initAction = delegate
            {
                Pawn target = Animal;
                if (pawn == null || job == null || target == null || !BindAttempt())
                {
                    return;
                }

                int tick = AsfrSolidificationRules.CurrentTick;
                if (attemptState.applied)
                {
                    AsfrAnimalCatalystTrace.Event(
                        "apply_replay_blocked",
                        JobLoadId,
                        WorkerId,
                        target.thingIDNumber);
                    return;
                }

                if (attemptState.commitStarted)
                {
                    AsfrAnimalCatalystTrace.Event(
                        "commit_replay_blocked",
                        JobLoadId,
                        WorkerId,
                        target.thingIDNumber);
                    return;
                }

                Thing carried;
                string material;
                string failureKey;
                string validatedMaterial = null;
                bool finalContextValid = IsContactAndVialContextValid(out carried, out validatedMaterial);

                // Final check before Apply: if the animal only became actionable after the
                // last work tick, record the attempted opportunity here; the window gate
                // then aborts this dose instead of applying in the same tick.
                if (finalContextValid
                    && attemptState.CanAttemptCounterattack
                    && AsfrAnimalRules.IsHighRisk(target))
                {
                    TryEnsureCounterattack(target, tick);
                }

                AsfrAnimalCatalystCommitAbort abort;
                if (!attemptState.TryBeginCommit(tick, out abort))
                {
                    AsfrAnimalCatalystTrace.Event(
                        "commit_aborted",
                        JobLoadId,
                        WorkerId,
                        target.thingIDNumber,
                        "reason=" + abort);
                    if (abort == AsfrAnimalCatalystCommitAbort.NoCounterattackWindow
                        && !interruptionMessageSent)
                    {
                        interruptionMessageSent = true;
                        Messages.Message(
                            MindExpansionText.T("MEASFR_Animal_Apply_Interrupted"),
                            MessageTypeDefOf.RejectInput,
                            false);
                    }

                    return;
                }

                carried = pawn.carryTracker != null ? pawn.carryTracker.CarriedThing : null;
                int countBefore = carried != null && !carried.Destroyed ? carried.stackCount : 0;
                bool appliedNow = AsfrAnimalRules.TryAdministerCatalyst(
                    pawn,
                    target,
                    carried,
                    out failureKey,
                    out material);
                if (!appliedNow)
                {
                    AsfrAnimalCatalystTrace.Event(
                        "apply_failed",
                        JobLoadId,
                        WorkerId,
                        target.thingIDNumber,
                        "reason=" + (failureKey ?? string.Empty)
                        + " doseBefore=" + countBefore.ToString(CultureInfo.InvariantCulture));
                    if (!string.IsNullOrEmpty(failureKey))
                    {
                        Messages.Message(
                            MindExpansionText.T(failureKey),
                            MessageTypeDefOf.RejectInput,
                            false);
                    }

                    return;
                }

                int countAfter = carried != null && !carried.Destroyed ? carried.stackCount : 0;
                bool conserved = attemptState.RecordApplied(tick, countBefore, countAfter);
                AsfrAnimalCatalystTrace.Event(
                    "apply",
                    JobLoadId,
                    WorkerId,
                    target.thingIDNumber,
                    "material=" + (material ?? string.Empty)
                    + " doseBefore=" + countBefore.ToString(CultureInfo.InvariantCulture)
                    + " doseAfter=" + countAfter.ToString(CultureInfo.InvariantCulture)
                    + " doseConserved=" + conserved);
            };
            yield return settle;
        }

        private bool IsContactAndVialContextValid(out Thing carried, out string material)
        {
            carried = null;
            material = null;
            Pawn target = Animal;
            if (pawn == null || target == null || job == null || !BindAttempt())
            {
                return false;
            }

            if (!TryGetSelectedVial(out carried, out material)
                || !EnsureExpectedMaterial(material)
                || !pawn.Position.InBounds(pawn.Map)
                || !target.Position.InBounds(pawn.Map)
                || pawn.Position.DistanceTo(target.Position) > AsfrAnimalRules.ApplicationContactRange)
            {
                return false;
            }

            string failureKey;
            return AsfrAnimalRules.TryValidateCatalystApplication(
                pawn,
                target,
                carried,
                true,
                out failureKey,
                out material);
        }
    }
}
