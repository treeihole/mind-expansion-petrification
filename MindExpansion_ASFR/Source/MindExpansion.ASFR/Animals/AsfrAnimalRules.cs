using System;
using System.Globalization;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace MindExpansion.ASFR
{
    internal struct AsfrBodySizeSnapshot
    {
        public float bodySize;
        public float raceBaseBodySize;
        public float lifeStageBodySizeFactor;
        public string raceDefName;
        public string kindDefName;
        public string lifeStageDefName;
        public string source;
        public int version;
        public bool isAnimal;

        public bool IsValid
        {
            get
            {
                return version == AsfrAnimalRules.BodySizeSnapshotVersion
                    && AsfrAnimalPolicy.IsValidBodySize(bodySize)
                    && AsfrAnimalPolicy.IsValidBodySize(raceBaseBodySize)
                    && AsfrAnimalPolicy.IsValidBodySize(lifeStageBodySizeFactor)
                    && !string.IsNullOrEmpty(raceDefName)
                    && !string.IsNullOrEmpty(lifeStageDefName)
                    && !string.IsNullOrEmpty(source);
            }
        }
    }

    /// <summary>
    /// RimWorld-side adapter for the pure animal policy. Physical solidification
    /// eligibility is deliberately independent from the Core humanlike mental gate.
    /// </summary>
    internal static class AsfrAnimalRules
    {
        public const int BodySizeSnapshotVersion = 1;
        public const string BodySizeSnapshotSource = "Pawn.BodySize@MEASFR_Materialized/v1";
        public const float ApplicationContactRange = 1.9f;

        public static bool IsHumanSubject(Pawn pawn)
        {
            return MindExpansionEligibility.IsEligibleAdult(pawn);
        }

        public static bool IsAnimalSubject(Pawn pawn)
        {
            return pawn != null
                && pawn.RaceProps != null
                && pawn.RaceProps.Animal
                && !pawn.RaceProps.Humanlike;
        }

        /// <summary>
        /// Actor-side gate for NEW subjective ledger entries. This checks the Pawn's own
        /// humanlike/non-animal nature only; existing stored history is intentionally not
        /// validated, cleaned or rewritten here.
        /// </summary>
        public static bool IsHumanlikeSubjectiveParticipant(Pawn pawn)
        {
            return pawn != null
                && pawn.RaceProps != null
                && AsfrAnimalPolicy.IsSubjectiveParticipant(
                    pawn.RaceProps.Humanlike,
                    pawn.RaceProps.Animal);
        }

        public static bool IsOpenedAnimalDef(ThingDef def)
        {
            return def != null
                && def.race != null
                && def.race.Animal
                && !def.race.Humanlike
                && AsfrAnimalPolicy.IsOpenSpecies(def.defName);
        }

        public static bool IsOpenedAnimal(Pawn pawn)
        {
            return pawn != null
                && IsAnimalSubject(pawn)
                && AsfrAnimalPolicy.IsOpenSpecies(pawn.def != null ? pawn.def.defName : null);
        }

        public static bool IsEligibleOpenAnimal(Pawn pawn)
        {
            if (pawn == null)
            {
                return false;
            }

            return AsfrAnimalPolicy.Evaluate(BuildCandidate(pawn)) == AsfrAnimalRejection.None;
        }

        public static bool IsSealedAnimalWaitingForMaterialization(Pawn pawn)
        {
            if (!IsAnimalSubject(pawn) || Thing_AsfrLivingStatue.IsPawnMaterialized(pawn))
            {
                return false;
            }

            Hediff_AsfrSolidification solid;
            return AsfrApi.TryGet(pawn, out solid) && solid.IsFullySealed;
        }

        /// <summary>
        /// V2 Track F 8.6 (Trial Fix - Isolated): enables ordinary physical solidification
        /// (plant contact, existing course maintenance, rendering, unseal/treatment) for any
        /// living humanlike regardless of adult/RJW gate. All adult themes, Core 3-axis mental
        /// feedback, RJW bridge, combat weapons, and adult statue interactions remain strictly
        /// gated by MindExpansionEligibility.IsEligibleAdult via IsHumanSubject.
        /// </summary>
        public static bool EnableOrdinaryHumanSolidificationTrial = true;

        public static bool IsOrdinaryHumanSolidificationSubject(Pawn pawn)
        {
            if (pawn == null
                || pawn.Dead
                || pawn.Destroyed
                || pawn.health == null
                || pawn.RaceProps == null
                || !pawn.RaceProps.Humanlike
                || pawn.RaceProps.IsMechanoid)
            {
                return false;
            }

            return EnableOrdinaryHumanSolidificationTrial
                ? true
                : IsHumanSubject(pawn);
        }

        /// <summary>
        /// True for an eligible human ordinary solidification target OR an opened eligible animal.
        /// Core mental/adult eligibility remains strictly gated by IsHumanSubject (IsEligibleAdult).
        /// </summary>
        public static bool IsSolidificationTarget(Pawn pawn)
        {
            if (IsOrdinaryHumanSolidificationSubject(pawn))
            {
                return true;
            }

            return IsEligibleOpenAnimal(pawn);
        }

        /// <summary>
        /// State/render lookup gate: same live targets plus an animal or humanlike already
        /// sole-owned inside a materialized statue.
        /// </summary>
        public static bool IsSolidificationSubject(Pawn pawn)
        {
            if (IsOrdinaryHumanSolidificationSubject(pawn))
            {
                return true;
            }

            if (pawn == null)
            {
                return false;
            }

            return AsfrAnimalPolicy.Evaluate(BuildCandidate(pawn, true)) == AsfrAnimalRejection.None;
        }

        public static AsfrAnimalCandidate BuildCandidate(Pawn pawn, bool allowMaterializedInStatue = false)
        {
            AsfrAnimalCandidate candidate = new AsfrAnimalCandidate();
            if (pawn == null)
            {
                return candidate;
            }

            RaceProperties race = pawn.RaceProps;
            candidate.defName = pawn.def != null ? pawn.def.defName : null;
            candidate.isAnimal = race != null && race.Animal;
            candidate.isInsect = race != null && race.Insect;
            candidate.isHumanlikeOrToolUser = race != null && (race.Humanlike || race.ToolUser);
            candidate.isMutant = pawn.IsMutant;
            float wildness = pawn.def != null
                ? pawn.def.GetStatValueAbstract(StatDefOf.Wildness)
                : float.NaN;
            candidate.nonWildSpecies = !AsfrAnimalPolicy.IsWildnessEligible(wildness);
            candidate.hasHealth = pawn.health != null && pawn.health.hediffSet != null;
            candidate.isDead = pawn.Dead || pawn.Destroyed;
            candidate.isSpawnedOnMap = (pawn.Spawned && pawn.Map != null)
                || (allowMaterializedInStatue && pawn.ParentHolder is Thing_AsfrLivingStatue);
            candidate.hasFactionOrOwner = pawn.Faction != null
                || pawn.HostFaction != null;
            Lord lord = pawn.GetLord();
            candidate.hasQuestProtection = (pawn.questTags != null && pawn.questTags.Count > 0)
                || (lord != null && lord.questTags != null && lord.questTags.Count > 0)
                || QuestUtility.IsQuestLodger(pawn);

            Pawn_AgeTracker age = pawn.ageTracker;
            if (age != null && age.CurLifeStage != null)
            {
                candidate.ageDataReady = true;
                candidate.adultAge = age.Adult;
                candidate.adultLifeStage = (age.CurLifeStage.developmentalStage & DevelopmentalStage.Adult) != 0;
                candidate.bodySize = pawn.BodySize;
            }
            else
            {
                candidate.ageDataReady = false;
                candidate.bodySize = float.NaN;
            }

            if (race != null && race.deathAction != null && race.deathAction.workerClass != null)
            {
                candidate.specialDeath = race.deathAction.workerClass != typeof(DeathActionWorker_Simple);
            }

            return candidate;
        }

        public static bool IsHighRisk(Pawn pawn)
        {
            if (pawn == null || pawn.RaceProps == null)
            {
                return false;
            }

            float combatPower = pawn.kindDef != null ? pawn.kindDef.combatPower : 0f;
            return AsfrAnimalPolicy.IsHighRisk(combatPower, pawn.RaceProps.manhunterOnDamageChance);
        }

        public static string RiskLabelKey(Pawn pawn)
        {
            return IsHighRisk(pawn)
                ? "MEASFR_Animal_Risk_High"
                : "MEASFR_Animal_Risk_Low";
        }

        public static bool TryCaptureBodySizeSnapshot(Pawn pawn, out AsfrBodySizeSnapshot snapshot)
        {
            snapshot = new AsfrBodySizeSnapshot();
            if (pawn == null
                || pawn.RaceProps == null
                || pawn.ageTracker == null
                || pawn.ageTracker.CurLifeStage == null)
            {
                return false;
            }

            LifeStageDef lifeStage = pawn.ageTracker.CurLifeStage;
            snapshot.bodySize = pawn.BodySize;
            snapshot.raceBaseBodySize = pawn.RaceProps.baseBodySize;
            snapshot.lifeStageBodySizeFactor = lifeStage.bodySizeFactor;
            snapshot.raceDefName = pawn.def != null ? pawn.def.defName : string.Empty;
            snapshot.kindDefName = pawn.kindDef != null ? pawn.kindDef.defName : string.Empty;
            snapshot.lifeStageDefName = lifeStage.defName ?? string.Empty;
            snapshot.source = BodySizeSnapshotSource;
            snapshot.version = BodySizeSnapshotVersion;
            snapshot.isAnimal = pawn.RaceProps.Animal;
            return snapshot.IsValid;
        }

        public static bool IsValidStoredSnapshot(
            int version,
            float bodySize,
            float raceBaseBodySize,
            float lifeStageBodySizeFactor,
            string raceDefName,
            string lifeStageDefName,
            string source)
        {
            return version == BodySizeSnapshotVersion
                && AsfrAnimalPolicy.IsValidBodySize(bodySize)
                && AsfrAnimalPolicy.IsValidBodySize(raceBaseBodySize)
                && AsfrAnimalPolicy.IsValidBodySize(lifeStageBodySizeFactor)
                && !string.IsNullOrEmpty(raceDefName)
                && !string.IsNullOrEmpty(lifeStageDefName)
                && !string.IsNullOrEmpty(source);
        }

        public static bool IsActorReady(Pawn actor)
        {
            return actor != null
                && actor.Spawned
                && actor.Map != null
                && !actor.Dead
                && !actor.Downed
                && actor.IsColonistPlayerControlled
                && !actor.InMentalState
                && RestUtility.Awake(actor)
                && actor.health != null
                && actor.health.capacities != null
                && actor.health.capacities.CanBeAwake
                && actor.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation);
        }

        public static bool TryResolveCatalystMaterial(Thing vial, out string materialDefName)
        {
            materialDefName = null;
            if (vial == null
                || vial.Destroyed
                || vial.def == null
                || !AsfrSolidificationRules.IsCatalystVialDef(vial.def)
                || vial.def.ingestible == null
                || vial.def.ingestible.outcomeDoers == null)
            {
                return false;
            }

            for (int i = 0; i < vial.def.ingestible.outcomeDoers.Count; i++)
            {
                IngestionOutcomeDoer_AsfrCatalyst doer =
                    vial.def.ingestible.outcomeDoers[i] as IngestionOutcomeDoer_AsfrCatalyst;
                if (doer == null)
                {
                    continue;
                }

                string declared = doer.materialDefName;
                bool declaredKnown = string.IsNullOrEmpty(declared)
                    || DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(declared) != null;
                string resolved;
                if (!AsfrAnimalPolicy.TryResolveCatalystMaterial(
                        vial.def.defName,
                        declaredKnown,
                        declared,
                        out resolved))
                {
                    continue;
                }

                if (DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(resolved) == null)
                {
                    continue;
                }

                materialDefName = resolved;
                return true;
            }

            return false;
        }

        public static bool IsCatalystVialFor(Thing vial, out string materialDefName)
        {
            return TryResolveCatalystMaterial(vial, out materialDefName)
                && vial.stackCount > 0;
        }

        /// <summary>
        /// Revalidated by the job before work starts and again synchronously at contact.
        /// No state is changed here; a failed check never spans a dose deduction.
        /// </summary>
        public static bool TryValidateCatalystApplication(
            Pawn actor,
            Pawn target,
            Thing vial,
            bool requireContact,
            out string failureKey,
            out string materialDefName)
        {
            failureKey = null;
            materialDefName = null;
            if (!IsActorReady(actor))
            {
                failureKey = "MEASFR_Animal_Apply_ActorIncapable";
                return false;
            }

            if (target == null || !IsEligibleOpenAnimal(target))
            {
                failureKey = "MEASFR_Animal_Apply_TargetIneligible";
                return false;
            }

            if (target.Map == null || target.Map != actor.Map)
            {
                failureKey = "MEASFR_Animal_Apply_TargetIneligible";
                return false;
            }

            Hediff_AsfrSolidification existing;
            if (AsfrApi.TryGet(target, out existing))
            {
                failureKey = "MEASFR_Animal_Apply_AlreadyAffected";
                return false;
            }

            if (vial == null
                || vial.Destroyed
                || vial.stackCount < 1
                || !TryResolveCatalystMaterial(vial, out materialDefName))
            {
                failureKey = "MEASFR_Animal_Apply_NeedVial";
                materialDefName = null;
                return false;
            }

            if (requireContact)
            {
                if (actor.carryTracker == null || actor.carryTracker.CarriedThing != vial)
                {
                    failureKey = "MEASFR_Animal_Apply_Interrupted";
                    return false;
                }

                if (!actor.Position.InBounds(actor.Map)
                    || !target.Position.InBounds(actor.Map)
                    || actor.Position.DistanceTo(target.Position) > ApplicationContactRange)
                {
                    failureKey = "MEASFR_Animal_Apply_OutOfContact";
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Single transactional settlement for a completed administration job:
        /// validate at contact, run the same catalyst outcome as ingestion, and
        /// consume exactly one unit only after Apply returned true. Counterattack
        /// starts during the work toil (JobDriver_AdministerAnimalCatalyst), never
        /// after settlement; this method deliberately has no retaliation branch.
        /// </summary>
        public static bool TryAdministerCatalyst(
            Pawn actor,
            Pawn target,
            Thing carriedVial,
            out string failureKey,
            out string materialDefName)
        {
            failureKey = null;
            materialDefName = null;
            if (!TryValidateCatalystApplication(
                    actor,
                    target,
                    carriedVial,
                    true,
                    out failureKey,
                    out materialDefName))
            {
                Log.Message(string.Format(
                    CultureInfo.InvariantCulture,
                    "[ASFR][AnimalCatalyst] outcome=preserved reason={0} actor={1}:{2} target={3}:{4} vial={5}",
                    failureKey,
                    actor != null ? actor.LabelShort : "null",
                    actor != null ? actor.thingIDNumber : -1,
                    target != null ? target.LabelShort : "null",
                    target != null ? target.thingIDNumber : -1,
                    carriedVial != null && carriedVial.def != null ? carriedVial.def.defName : "null"));
                return false;
            }

            AsfrAnimalCatalystCommitDecision decision = AsfrAnimalPolicy.DecideCatalystCommit(
                true,
                true,
                true,
                true,
                true,
                carriedVial.stackCount);
            if (decision != AsfrAnimalCatalystCommitDecision.ConsumeOne)
            {
                failureKey = "MEASFR_Animal_Apply_Interrupted";
                return false;
            }

            if (!AsfrApi.Apply(
                    target,
                    materialDefName,
                    AsfrSolidificationRules.CatalystSeverity,
                    AsfrSolidificationRules.SourceCatalystKey,
                    false,
                    actor))
            {
                failureKey = "MEASFR_Animal_Apply_Failed";
                Log.Message(string.Format(
                    CultureInfo.InvariantCulture,
                    "[ASFR][AnimalCatalyst] outcome=preserved reason={0} actor={1}:{2} target={3}:{4} material={5}",
                    failureKey,
                    actor.LabelShort,
                    actor.thingIDNumber,
                    target.LabelShort,
                    target.thingIDNumber,
                    materialDefName));
                return false;
            }

            int countBefore = carriedVial.stackCount;
            Thing consumed = carriedVial.SplitOff(1);
            if (consumed != null)
            {
                consumed.Destroy(DestroyMode.Vanish);
            }
            else
            {
                Log.Error("[ASFR][AnimalCatalyst] Catalyst applied but SplitOff(1) returned null for "
                    + target.LabelShort + "; inspect dose conservation.");
            }

            int expectedRemaining = AsfrAnimalPolicy.VialCountAfterCommit(
                countBefore,
                AsfrAnimalCatalystCommitDecision.ConsumeOne);
            int actualRemaining = carriedVial.Destroyed ? 0 : carriedVial.stackCount;
            if (actualRemaining != expectedRemaining)
            {
                Log.Warning("[ASFR][AnimalCatalyst] Dose count mismatch expected="
                    + expectedRemaining + " actual=" + actualRemaining);
            }

            Log.Message(string.Format(
                CultureInfo.InvariantCulture,
                "[ASFR][AnimalCatalyst] outcome=applied tick={0} map={1} actor={2}:{3} target={4}:{5} material={6} severity={7} doseBefore={8} doseAfter={9}",
                AsfrSolidificationRules.CurrentTick,
                target.Map != null ? target.Map.uniqueID : -1,
                actor.LabelShort,
                actor.thingIDNumber,
                target.LabelShort,
                target.thingIDNumber,
                materialDefName,
                AsfrSolidificationRules.CatalystSeverity.ToString("0.###", CultureInfo.InvariantCulture),
                countBefore,
                expectedRemaining));

            Messages.Message(
                MindExpansionText.T(
                    "MEASFR_Message_AnimalCatalystApplied",
                    target.LabelShort,
                    MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(materialDefName)),
                    AsfrSolidificationRules.Percent(AsfrSolidificationRules.CatalystSeverity)),
                target,
                MessageTypeDefOf.NeutralEvent,
                false);
            return true;
        }
    }

    /// <summary>
    /// Target-specific, single-episode response for an awake high-risk animal.
    /// It uses the animal's real vanilla melee job against the real applier only:
    /// no synthetic DamageInfo, no permanent manhunter state and no pack callout.
    /// Sleep, anesthesia and downed states simply fail this optional response without
    /// consuming its one-attempt budget. If the animal is already attacking this
    /// applier, that vanilla job is kept rather than overwritten.
    /// </summary>
    internal static class AsfrAnimalCounterattack
    {
        public static bool TryStart(Pawn animal, Pawn applier, out string reason)
        {
            AsfrAnimalCounterattackOutcome _;
            return TryStart(animal, applier, out _, out reason);
        }

        public static bool TryStart(
            Pawn animal,
            Pawn applier,
            out AsfrAnimalCounterattackOutcome outcome,
            out string reason)
        {
            outcome = AsfrAnimalCounterattackOutcome.Unavailable;
            reason = null;
            if (animal == null || applier == null)
            {
                reason = "missingPawn";
                return false;
            }

            if (!AsfrAnimalRules.IsHighRisk(animal))
            {
                reason = "lowRisk";
                return false;
            }

            if (animal.Dead
                || animal.Destroyed
                || animal.Downed
                || !animal.Spawned
                || animal.Map == null
                || animal.InMentalState
                || !RestUtility.Awake(animal)
                || animal.health == null
                || animal.health.capacities == null
                || !animal.health.capacities.CanBeAwake
                || !animal.health.capacities.CapableOf(PawnCapacityDefOf.Moving))
            {
                reason = "asleepAnesthetizedDownedOrIncapable";
                return false;
            }

            if (applier.Dead
                || applier.Destroyed
                || !applier.Spawned
                || applier.Map != animal.Map)
            {
                reason = "applierNotAttackable";
                return false;
            }

            if (animal.jobs == null
                || animal.meleeVerbs == null
                || animal.meleeVerbs.TryGetMeleeVerb(applier) == null)
            {
                reason = "noMeleeVerb";
                return false;
            }

            if (IsAlreadyAttackingApplier(animal, applier))
            {
                outcome = AsfrAnimalCounterattackOutcome.AlreadyAttacking;
                reason = "alreadyAttackingApplier";
                return true;
            }

            if (!animal.CanReach(applier, PathEndMode.Touch, Danger.Deadly))
            {
                reason = "applierUnreachable";
                return false;
            }

            Job job = JobMaker.MakeJob(JobDefOf.AttackMelee, applier);
            job.maxNumMeleeAttacks = 1;
            job.expiryInterval = Rand.Range(420, 900);
            job.attackDoorIfTargetLost = false;
            job.canBashFences = animal.FenceBlocked;
            animal.jobs.StartJob(job, JobCondition.InterruptForced);

            bool started = ReferenceEquals(animal.CurJob, job);
            if (started)
            {
                outcome = AsfrAnimalCounterattackOutcome.StartedNew;
                reason = "targetedAttackMelee";
                return true;
            }

            if (IsAlreadyAttackingApplier(animal, applier))
            {
                outcome = AsfrAnimalCounterattackOutcome.AlreadyAttacking;
                reason = "alreadyAttackingApplier";
                return true;
            }

            reason = "jobNotStarted";
            return false;
        }

        private static bool IsAlreadyAttackingApplier(Pawn animal, Pawn applier)
        {
            Job current = animal != null ? animal.CurJob : null;
            return current != null
                && current.def == JobDefOf.AttackMelee
                && current.targetA.Thing == applier;
        }
    }
}
