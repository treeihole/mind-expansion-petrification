using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Plain value snapshot of the material facts used by the 38-3A player
    /// steelification lance. Keeping the decision in a value-only rule makes every
    /// accept/reject branch checkable without a running game or a live Map.
    /// </summary>
    public struct AsfrSteelificationTargetInput
    {
        public bool CasterValid;
        public bool CasterDowned;
        public bool HasPawnTarget;
        public bool IsSelf;
        public bool IsAlive;
        public bool IsSpawnedOnCasterMap;
        public bool IsEligibleAdultHuman;
        public bool IsDowned;
        public bool IsBoss;
        public bool HasMaterializedStatue;
        public bool HasExistingSolidification;
        public bool IsRecovering;
        public bool PsychicSensitivityIsZero;
    }

    /// <summary>
    /// 38-3A eligibility, constants and user-facing reason keys.
    ///
    /// The preview cursor (OnGUI), target selection (ValidateTarget),
    /// warm-up continuation (CanHitTargetFrom) and the final shot commit all
    /// consult TryEvaluateLiveTarget. Psychic sensitivity is intentionally NOT
    /// part of this gate: the transformation is physical and works at zero
    /// sensitivity. No brain damage or psychic shock component exists for it.
    /// </summary>
    public static class AsfrSteelificationLanceRules
    {
        public const string DefName = "MEASFR_SteelificationLance";
        public const string CategoryDefName = "ApparelUtility";
        public const string VerbClassName = "MindExpansion.ASFR.Verb_AsfrSteelificationLance";
        public const string TargetMaterialDefName = "MEASFR_Uranium";
        public const string SteelMaterialDefName = "MEASFR_Steel";

        // Trial balance for 38-3A. The values are mirrored in the XML and offline tests.
        public const float RangeCells = 41.9f;
        public const float WarmupSeconds = 2.2f;
        public const float MarketValue = 1500f;
        public const int MaxCharges = 1;

        public const string ReasonInvalidCaster = "MEASFR_Lance_Reason_InvalidCaster";
        public const string ReasonInvalidTarget = "MEASFR_Lance_Reason_InvalidTarget";
        public const string ReasonSelf = "MEASFR_Lance_Reason_Self";
        public const string ReasonNotAlive = "MEASFR_Lance_Reason_NotAlive";
        public const string ReasonOffMap = "MEASFR_Lance_Reason_OffMap";
        public const string ReasonNotEligibleAdultHuman = "MEASFR_Lance_Reason_NotEligibleAdultHuman";
        public const string ReasonDowned = "MEASFR_Lance_Reason_Downed";
        public const string ReasonBoss = "MEASFR_Lance_Reason_Boss";
        public const string ReasonAlreadySolidified = "MEASFR_Lance_Reason_AlreadySolidified";
        public const string ReasonRecovering = "MEASFR_Lance_Reason_Recovering";
        public const string ReasonBusy = "MEASFR_Lance_Reason_Busy";
        public const string ReasonNoCharge = "MEASFR_Lance_Reason_NoCharge";
        public const string ReasonNoSafePlacement = "MEASFR_Lance_Reason_NoSafePlacement";
        public const string ReasonInternalFailure = "MEASFR_Lance_Reason_InternalFailure";

        public const string MessageRejected = "MEASFR_Lance_Message_Rejected";
        public const string MessageHit = "MEASFR_Lance_Message_Hit";

        /// <summary>
        /// True only when every ASFR admission rule accepts the target. When false,
        /// reasonKey names the exact user-facing explanation of the first failed rule.
        /// </summary>
        public static bool TryEvaluateTarget(
            AsfrSteelificationTargetInput input,
            out string reasonKey)
        {
            reasonKey = null;
            if (!input.CasterValid)
            {
                reasonKey = ReasonInvalidCaster;
                return false;
            }

            if (input.CasterDowned)
            {
                reasonKey = ReasonInvalidCaster;
                return false;
            }

            if (!input.HasPawnTarget)
            {
                reasonKey = ReasonInvalidTarget;
                return false;
            }

            if (input.IsSelf)
            {
                reasonKey = ReasonSelf;
                return false;
            }

            if (!input.IsAlive)
            {
                reasonKey = ReasonNotAlive;
                return false;
            }

            if (input.IsRecovering)
            {
                reasonKey = ReasonRecovering;
                return false;
            }

            if (input.HasExistingSolidification || input.HasMaterializedStatue)
            {
                reasonKey = ReasonAlreadySolidified;
                return false;
            }

            if (!input.IsSpawnedOnCasterMap)
            {
                reasonKey = ReasonOffMap;
                return false;
            }

            if (!input.IsEligibleAdultHuman)
            {
                reasonKey = ReasonNotEligibleAdultHuman;
                return false;
            }

            if (input.IsDowned)
            {
                reasonKey = ReasonDowned;
                return false;
            }

            if (input.IsBoss)
            {
                reasonKey = ReasonBoss;
                return false;
            }

            // PsychicSensitivityIsZero is deliberately not consulted. A zero
            // sensitivity adult is accepted by the exact same path as any other
            // adult; only the listed physical/admission checks may reject.
            return true;
        }

        /// <summary>
        /// Live-session adapter for the value-only rule. Every call site (preview,
        /// selection, warm-up tick and final shot) uses this single adapter.
        /// </summary>
        public static bool TryEvaluateLiveTarget(
            Pawn caster,
            LocalTargetInfo target,
            out string reasonKey)
        {
            AsfrSteelificationTargetInput input = new AsfrSteelificationTargetInput();
            input.CasterValid = caster != null
                && !caster.Dead
                && !caster.Destroyed
                && caster.Spawned
                && caster.Map != null;
            input.CasterDowned = caster != null && caster.Downed;

            Pawn pawn = target.Pawn;
            input.HasPawnTarget = pawn != null;
            input.IsSelf = pawn != null
                && caster != null
                && (ReferenceEquals(pawn, caster)
                    || pawn.thingIDNumber == caster.thingIDNumber);
            input.IsAlive = pawn != null && !pawn.Dead && !pawn.Destroyed;
            input.IsSpawnedOnCasterMap = pawn != null
                && pawn.Spawned
                && pawn.Map != null
                && caster != null
                && caster.Spawned
                && caster.Map != null
                && ReferenceEquals(pawn.Map, caster.Map);
            // 8.6-R Option B: physical lance eligibility follows living humanlike without age immunity.
            // Public struct field name is retained for binary/source compatibility; adult themes stay gated in Core.
            input.IsEligibleAdultHuman = pawn != null
                && AsfrAnimalRules.IsOrdinaryHumanSolidificationSubject(pawn);
            input.IsDowned = pawn != null && pawn.Downed;
            input.IsBoss = pawn != null
                && pawn.kindDef != null
                && pawn.kindDef.isBoss;
            input.HasMaterializedStatue = pawn != null
                && (Thing_AsfrLivingStatue.IsPawnMaterialized(pawn)
                    || pawn.ParentHolder is Thing_AsfrLivingStatue);

            Hediff_AsfrSolidification existing = null;
            bool hasExisting = pawn != null
                && pawn.health != null
                && pawn.health.hediffSet != null
                && AsfrApi.TryGet(pawn, out existing);
            input.HasExistingSolidification = hasExisting;
            input.IsRecovering = hasExisting && existing != null && existing.IsRecovering;

            return TryEvaluateTarget(input, out reasonKey);
        }
    }
}
