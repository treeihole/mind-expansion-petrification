using System;
using RimWorld;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Plain snapshot of one FINAL raid participant after vanilla has produced its
    /// actual spawned-pawn list. World relatives and other non-participants never
    /// reach this input: FactionMatchesRaid and IsRaidParticipant are both required.
    /// Every admission and probability decision stays in the pure rules.
    /// </summary>
    public struct AsfrEnemyLanceCandidateInput
    {
        public bool RaidIncidentActive;
        public float RaidPoints;
        public bool FactionMatchesRaid;
        public bool IsRaidParticipant;
        public bool HostileToPlayer;
        public bool PlayerControlled;
        public bool Humanlike;
        public bool ToolUser;
        public bool IsFlesh;
        public bool IsMechanoid;
        public bool IsAnomalyEntity;
        public bool KindIsFighter;
        public TechLevel FactionTechLevel;
        public bool AlreadyWearsSteelificationLance;
        public bool BeltSlotCompatibleWithoutReplacement;
    }

    public enum AsfrEnemyLanceGrantOutcome
    {
        NoQualifiedCandidate = 0,
        AlreadySettled = 1,
        Miss = 2,
        GrantedReserved = 3
    }

    /// <summary>
    /// 38-3C raid-only source policy. The lance stays out of vanilla's shared
    /// apparel pool (generateAllowChance remains zero). Only a hostile, high-tech,
    /// humanlike fighter generated inside the dynamic extent of one enemy raid
    /// incident can be considered.
    /// </summary>
    public static class AsfrEnemySteelificationRules
    {
        public const float MinimumRaidPoints = 2500f;
        public const float PerRaidAppearanceChance = 0.10f;
        public const int MaximumLancesPerRaid = 1;

        public static bool IsRaidPointEligible(float raidPoints)
        {
            return !float.IsNaN(raidPoints)
                && !float.IsInfinity(raidPoints)
                && raidPoints >= MinimumRaidPoints;
        }

        /// <summary>
        /// Industrial outlanders and tribal/medieval factions are deliberately not
        /// "high-tech" for this trial. Unknown/animal bands fail closed.
        /// </summary>
        public static bool IsHighTechFaction(TechLevel techLevel)
        {
            return techLevel == TechLevel.Spacer
                || techLevel == TechLevel.Ultra
                || techLevel == TechLevel.Archotech;
        }

        public static bool IsCandidate(AsfrEnemyLanceCandidateInput input)
        {
            return input.RaidIncidentActive
                && IsRaidPointEligible(input.RaidPoints)
                && input.FactionMatchesRaid
                && input.IsRaidParticipant
                && input.HostileToPlayer
                && !input.PlayerControlled
                && input.Humanlike
                && input.ToolUser
                && input.IsFlesh
                && !input.IsMechanoid
                && !input.IsAnomalyEntity
                && input.KindIsFighter
                && IsHighTechFaction(input.FactionTechLevel)
                && !input.AlreadyWearsSteelificationLance
                && input.BeltSlotCompatibleWithoutReplacement;
        }

        /// <summary>The sole probability boundary: half-open [0, chance).</summary>
        public static bool ShouldGrantRoll(float roll01)
        {
            return !float.IsNaN(roll01)
                && !float.IsInfinity(roll01)
                && roll01 >= 0f
                && roll01 < PerRaidAppearanceChance;
        }
    }

    /// <summary>
    /// One raid's entire chance budget. No qualified candidate means no random
    /// draw; the first qualified candidate consumes the only draw. A win reserves
    /// the one physical item while Wear is attempted. Both success and failure
    /// settle the raid permanently, so a later group/callback cannot re-roll.
    /// </summary>
    public sealed class AsfrEnemyLanceRaidLedger
    {
        private enum State
        {
            Open = 0,
            Reserved = 1,
            Miss = 2,
            Committed = 3
        }

        private State state = State.Open;

        public int QualifiedCandidateCount { get; private set; }
        public int RollAttempts { get; private set; }
        public int GrantedCount { get; private set; }

        public bool IsOpen
        {
            get { return state == State.Open; }
        }

        public bool HasReservation
        {
            get { return state == State.Reserved; }
        }

        public bool HasSettled
        {
            get { return state == State.Miss || state == State.Committed; }
        }

        public AsfrEnemyLanceGrantOutcome ConsiderCandidate(
            AsfrEnemyLanceCandidateInput input,
            Func<float> drawRoll)
        {
            if (!AsfrEnemySteelificationRules.IsCandidate(input))
            {
                return AsfrEnemyLanceGrantOutcome.NoQualifiedCandidate;
            }

            QualifiedCandidateCount++;
            if (state != State.Open)
            {
                return AsfrEnemyLanceGrantOutcome.AlreadySettled;
            }

            RollAttempts++;
            // Fail closed even if the RNG callback throws below: this raid has
            // spent its one draw and must never roll again for another Pawn.
            state = State.Miss;
            float roll = drawRoll != null ? drawRoll() : float.NaN;
            if (AsfrEnemySteelificationRules.ShouldGrantRoll(roll))
            {
                state = State.Reserved;
                return AsfrEnemyLanceGrantOutcome.GrantedReserved;
            }

            return AsfrEnemyLanceGrantOutcome.Miss;
        }

        /// <summary>Called once after the newly-created Apparel is confirmed worn.</summary>
        public bool CommitReservedGrant()
        {
            if (state != State.Reserved || GrantedCount >= AsfrEnemySteelificationRules.MaximumLancesPerRaid)
            {
                return false;
            }

            GrantedCount++;
            state = State.Committed;
            return true;
        }

        /// <summary>Creation/Wear failed after a win: keep the raid settled forever.</summary>
        public void AbandonReservedGrant()
        {
            if (state == State.Reserved)
            {
                state = State.Miss;
            }
        }
    }

    /// <summary>
    /// One dynamic raid-incident extent. Nested Entry calls only deepen this
    /// object; they never replace its ledger or its points provider.
    /// </summary>
    public sealed class AsfrEnemyLanceRaidSession
    {
        private readonly Func<float> raidPointsProvider;

        public AsfrEnemyLanceRaidSession(Func<float> raidPointsProvider, object raidContext = null)
        {
            this.raidPointsProvider = raidPointsProvider;
            RaidContext = raidContext;
            NestDepth = 1;
            Ledger = new AsfrEnemyLanceRaidLedger();
        }

        public AsfrEnemyLanceRaidLedger Ledger { get; private set; }
        public object RaidContext { get; private set; }
        public int NestDepth { get; private set; }

        public float ReadRaidPoints()
        {
            try
            {
                return raidPointsProvider != null ? raidPointsProvider() : float.NaN;
            }
            catch
            {
                return float.NaN;
            }
        }

        public void EnterNested()
        {
            NestDepth++;
        }

        public bool ExitNested()
        {
            if (NestDepth > 0)
            {
                NestDepth--;
            }

            return NestDepth == 0;
        }
    }

    /// <summary>
    /// Thread-local root scope for IncidentWorker_RaidEnemy.TryExecuteWorker.
    /// The provider reads IncidentParms.points at candidate time because vanilla
    /// overwrites it with AdjustedRaidPoints inside the wrapped method.
    /// </summary>
    public static class AsfrEnemyLanceRaidScope
    {
        [ThreadStatic]
        private static AsfrEnemyLanceRaidSession active;

        public static bool IsActive
        {
            get { return active != null && active.NestDepth > 0; }
        }

        public static AsfrEnemyLanceRaidSession Current
        {
            get { return IsActive ? active : null; }
        }

        public static void Enter(float points, object raidContext = null)
        {
            Enter(() => points, raidContext);
        }

        public static void Enter(Func<float> raidPointsProvider, object raidContext = null)
        {
            if (active == null || active.NestDepth <= 0)
            {
                active = new AsfrEnemyLanceRaidSession(raidPointsProvider, raidContext);
                return;
            }

            active.EnterNested();
        }

        /// <summary>Returns true only when the outer enemy-raid scope ended.</summary>
        public static bool Exit()
        {
            if (active == null)
            {
                return false;
            }

            bool ended = active.ExitNested();
            if (ended)
            {
                active = null;
            }

            return ended;
        }

        /// <summary>Offline checks only; production always balances Enter with Exit.</summary>
        public static void ResetForOfflineChecks()
        {
            active = null;
        }
    }

    /// <summary>
    /// Visibility/battlefield facts for choosing which Verb the vanilla AI should
    /// use right now. This is deliberately independent of primary weapon presence.
    /// </summary>
    public struct AsfrEnemyLanceAiInput
    {
        public bool IsHostileToPlayer;
        public bool IsPlayerControlled;
        public bool SpawnedOnMap;
        public bool IsAlive;
        public bool Downed;
        public bool InMentalState;
        public bool HasWornSteelificationLance;
        public bool LanceHasCharge;
        public bool HasUsableLanceVerb;
        public bool HasTarget;
        public bool TargetIsEligibleBySharedRule;
        public bool TargetIsHostileToCaster;
        public bool TargetIsVisible;
        public bool TargetCanStartCastNow;
        public bool AnyVisibleCastableEligibleTargetExists;

        // Recorded for tests/documentation only; primary weapon presence never
        // participates in the decision. The vanilla equipment-first return is
        // bypassed by the Harmony prefix only when all fields above qualify.
        public bool HasPrimaryWeapon;
    }

    public static class AsfrEnemyLanceAiRules
    {
        /// <summary>All caster/equipment gates shared by explicit and null-target calls.</summary>
        public static bool IsCarrierReady(AsfrEnemyLanceAiInput input)
        {
            return input.IsHostileToPlayer
                && !input.IsPlayerControlled
                && input.SpawnedOnMap
                && input.IsAlive
                && !input.Downed
                && !input.InMentalState
                && input.HasWornSteelificationLance
                && input.LanceHasCharge
                && input.HasUsableLanceVerb;
        }

        /// <summary>
        /// Explicit-target call: select the worn single-use lance Verb only for a
        /// currently valid, visible, eligible enemy that this exact Verb can hit
        /// right now. Otherwise fall through to vanilla's primary weapon.
        ///
        /// No hidden information (unique doctor, role, skills, relations, health
        /// details beyond the shared material eligibility rule) is consulted.
        /// </summary>
        public static bool ShouldUseLance(AsfrEnemyLanceAiInput input)
        {
            return IsCarrierReady(input)
                && input.HasTarget
                && input.TargetIsEligibleBySharedRule
                && input.TargetIsHostileToCaster
                && input.TargetIsVisible
                && input.TargetCanStartCastNow;
        }

        /// <summary>
        /// Null-target callers (notably CurrentEffectiveVerb / Wait_Combat's auto
        /// attack scan) must not be locked by a non-eligible mindState.enemyTarget
        /// such as an animal, child, turret or mechanoid. When the bounded vanilla
        /// target probe finds ANY currently visible, castable, eligible enemy, the
        /// lance is offered; target selection itself then runs under the same
        /// eligibility filter. With none, vanilla primary weapon remains in charge.
        /// </summary>
        public static bool ShouldUseLanceForCurrentBattlefield(AsfrEnemyLanceAiInput input)
        {
            return IsCarrierReady(input) && input.AnyVisibleCastableEligibleTargetExists;
        }
    }
}
