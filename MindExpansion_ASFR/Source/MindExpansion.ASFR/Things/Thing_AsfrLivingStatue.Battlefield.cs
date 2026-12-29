using System;
using Verse;

namespace MindExpansion.ASFR
{
    public sealed partial class Thing_AsfrLivingStatue
    {
        private int statueDurabilityVersion;
        private int unsealConsentHitPoints = -1;
        private int unsealConsentMaxHitPoints = -1;
        private int unsealConsentOriginalPawnId = -1;
        private string unsealConsentStatueUid = string.Empty;

        public int StoredDurabilityVersion
        {
            get { return statueDurabilityVersion; }
        }

        public int EffectiveMaxHitPoints
        {
            get
            {
                return AsfrStatueDurabilityRules.GetBaseMaxHitPoints(StoredMaterialDefName);
            }
        }

        public float EffectiveMass
        {
            get
            {
                return AsfrStatueDurabilityRules.GetBaseMass(StoredMaterialDefName);
            }
        }

        public float UnsealSuccessChance
        {
            get
            {
                return AsfrStatueDurabilityRules.GetSuccessChance(HitPoints, EffectiveMaxHitPoints);
            }
        }

        public bool HasBoundUnsealRiskConsent
        {
            get
            {
                return unsealConsentHitPoints > 0
                    && unsealConsentMaxHitPoints > 0
                    && unsealConsentOriginalPawnId == OriginalPawnId
                    && OriginalPawnId >= 0
                    && InnerPawn != null
                    && InnerPawn.thingIDNumber == OriginalPawnId
                    && !string.IsNullOrEmpty(StatueUid)
                    && string.Equals(unsealConsentStatueUid, StatueUid, StringComparison.Ordinal);
            }
        }

        public bool HasUsableUnsealRiskConsent
        {
            get
            {
                return HasBoundUnsealRiskConsent
                    && AsfrStatueDurabilityRules.ConsentStillCovers(
                        HitPoints,
                        EffectiveMaxHitPoints,
                        unsealConsentHitPoints,
                        unsealConsentMaxHitPoints);
            }
        }

        /// <summary>
        /// True for a full (guaranteed, confirmation-free) shell or for a damaged shell
        /// whose persisted, identity-bound approval still covers at least this much risk.
        /// No caller may use UnsealDesignated alone to bypass this check.
        /// </summary>
        public bool CanAttemptUnsealNow
        {
            get
            {
                return !Destroyed
                    && HasInnerPawn
                    && InnerPawn != null
                    && !InnerPawn.Dead
                    && InnerPawn.thingIDNumber == OriginalPawnId
                    && AsfrStatueDurabilityRules.CanAttemptUnseal(
                        HitPoints,
                        EffectiveMaxHitPoints,
                        HasBoundUnsealRiskConsent,
                        unsealConsentHitPoints,
                        unsealConsentMaxHitPoints);
            }
        }

        public bool NeedsUnsealRiskConfirmation
        {
            get
            {
                int hp = HitPoints;
                int max = EffectiveMaxHitPoints;
                return hp > 0 && hp < max && !HasUsableUnsealRiskConsent;
            }
        }

        public AsfrStatueCoverProfile CoverProfile
        {
            get
            {
                return AsfrStatueCoverRules.Classify(
                    HasValidBodySizeSnapshot,
                    bodySizeSnapshotIsAnimal,
                    BodySizeSnapshot);
            }
        }

        public float GetStatueCoverBaseBlockChance()
        {
            return AsfrStatueCoverRules.GetBaseBlockChance(CoverProfile);
        }

        /// <summary>
        /// A brand-new statue starts at the full material maximum, never at the legacy
        /// 180 baseline. Called only after TryAcceptPawn has stored the real material.
        /// </summary>
        public void InitializeDurabilityForNewStatue()
        {
            int max = EffectiveMaxHitPoints;
            HitPoints = max;
            statueDurabilityVersion = AsfrStatueDurabilityRules.CurrentDurabilityVersion;
            ClearUnsealRiskConsent();
        }

        /// <summary>
        /// Runs after Scribe has loaded the old hit-point field and the new explicit
        /// version field. Missing version means legacy and converts exactly once;
        /// a new save with version 1 and low HP is never repaired by this method.
        /// </summary>
        public void EnsureDurabilityMigratedAfterLoad()
        {
            if (statueDurabilityVersion > 0)
            {
                return;
            }

            int max = EffectiveMaxHitPoints;
            HitPoints = AsfrStatueDurabilityRules.MigrateLegacyHitPoints(HitPoints, max);
            statueDurabilityVersion = AsfrStatueDurabilityRules.CurrentDurabilityVersion;
            ClearUnsealRiskConsent();
        }

        private void ExposeBattlefieldData()
        {
            Scribe_Values.Look(
                ref statueDurabilityVersion,
                "MEASFR_StatueDurabilityVersion",
                0);
            Scribe_Values.Look(
                ref unsealConsentHitPoints,
                "MEASFR_UnsealConsentHitPoints",
                -1);
            Scribe_Values.Look(
                ref unsealConsentMaxHitPoints,
                "MEASFR_UnsealConsentMaxHitPoints",
                -1);
            Scribe_Values.Look(
                ref unsealConsentOriginalPawnId,
                "MEASFR_UnsealConsentOriginalPawnId",
                -1);
            Scribe_Values.Look(
                ref unsealConsentStatueUid,
                "MEASFR_UnsealConsentStatueUid",
                string.Empty);
        }

        /// <summary>
        /// Stores the risk the player actually saw. If repair reduced the risk while the
        /// dialog was open, the lower approved ratio still covers the improved current
        /// state. If damage made the current risk worse than shown, granting is refused.
        /// </summary>
        public bool GrantUnsealRiskConsent(int shownHitPoints, int shownMaxHitPoints)
        {
            if (Destroyed
                || !HasInnerPawn
                || InnerPawn == null
                || InnerPawn.Dead
                || InnerPawn.Destroyed
                || InnerPawn.thingIDNumber != OriginalPawnId
                || OriginalPawnId < 0
                || string.IsNullOrEmpty(StatueUid))
            {
                return false;
            }

            int currentHp = HitPoints;
            int currentMax = EffectiveMaxHitPoints;
            if (currentHp <= 0 || currentMax <= 0)
            {
                return false;
            }

            if (currentHp >= currentMax)
            {
                ClearUnsealRiskConsent();
                return true;
            }

            if (shownHitPoints <= 0
                || shownMaxHitPoints <= 0
                || shownHitPoints > shownMaxHitPoints
                || !AsfrStatueDurabilityRules.ConsentStillCovers(
                    currentHp,
                    currentMax,
                    shownHitPoints,
                    shownMaxHitPoints))
            {
                return false;
            }

            unsealConsentHitPoints = shownHitPoints;
            unsealConsentMaxHitPoints = shownMaxHitPoints;
            unsealConsentOriginalPawnId = OriginalPawnId;
            unsealConsentStatueUid = StatueUid;
            return true;
        }

        public bool GrantCurrentUnsealRiskConsent()
        {
            return GrantUnsealRiskConsent(HitPoints, EffectiveMaxHitPoints);
        }

        public void ClearUnsealRiskConsent()
        {
            unsealConsentHitPoints = -1;
            unsealConsentMaxHitPoints = -1;
            unsealConsentOriginalPawnId = -1;
            unsealConsentStatueUid = string.Empty;
        }

        /// <summary>Player cancellation or an explicit failure clears both the standing
        /// designation and the old approval; another doctor cannot resume either.</summary>
        public void CancelUnsealOrderAndConsent()
        {
            unsealDesignated = false;
            ClearUnsealRiskConsent();
        }
    }
}
