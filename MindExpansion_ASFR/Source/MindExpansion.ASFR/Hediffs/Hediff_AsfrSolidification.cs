using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using MindExpansion;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    public class Hediff_AsfrSolidification : HediffWithComps, IMindExpansionSymptom
    {
        private string materialDefName = AsfrSolidificationRules.DefaultMaterialDefName;
        private string sourceKey = AsfrSolidificationRules.SourceOtherKey;
        private float resistance;
        private bool recoveryMode;
        private int recoveryStartTick;
        private int recoveryEndTick;
        private float recoveryStartSeverity = AsfrSolidificationRules.InitialSeverity;
        private int lastTendTick = -1;
        private float lastTendQuality;
        private bool repeatExposure;
        // Once this instance has emitted its seal notification, never reset it by
        // lowering severity again. The lock itself is always derived from severity
        // and the recovery flag in IsFullySealed.
        private bool sealedNotified;
        private int lastObservedStageIndex = -1;
        private int priorExposureCount;
        private int highestFeedbackStage = -1;
        private List<string> eventLog = new List<string>();
        private bool usesVanillaImmunity;
        private bool migratedFromLegacyCourse;
        private bool immuneNotified;
        private bool pendingLegacyImmunityMigration;
        private bool needsCoreRefreshAfterLoad;
        private bool needsRenderRefreshAfterLoad;
        private int sourceActorPawnId = -1;
        private string sourceActorName = string.Empty;
        private float lastCapacityRefreshProgress = -1f;
        private HediffStage cachedDynamicStage;
        private int cachedDynamicStageIndex = -1;
        private PawnCapacityModifier cachedMovingMod;
        private PawnCapacityModifier cachedManipulationMod;
        private PawnCapacityModifier cachedTalkingMod;

        /// <summary>
        /// Scoped valuation bypass: while computing a sealed Pawn's true MarketValue inside
        /// Thing_AsfrLivingStatue, temporarily suppress solidification's Moving/Manipulation/Talking
        /// capacity penalties so skills, health, implants, and age are priced accurately.
        /// </summary>
        internal static bool SuppressCapModsForValuation;

        public string MaterialDefName
        {
            get
            {
                return string.IsNullOrEmpty(materialDefName)
                    ? AsfrSolidificationRules.DefaultMaterialDefName
                    : materialDefName;
            }
        }

        public AsfrMaterialDef MaterialDef
        {
            get { return DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(MaterialDefName); }
        }

        public HediffComp_TendDuration TendComp
        {
            get { return GetComp<HediffComp_TendDuration>(); }
        }

        public HediffComp_Immunizable ImmunizableComp
        {
            get { return GetComp<HediffComp_Immunizable>(); }
        }

        public bool UsesVanillaImmunity
        {
            get { return usesVanillaImmunity && ImmunizableComp != null && TendComp != null; }
        }

        public bool IsMigratedFromLegacyCourse
        {
            get { return migratedFromLegacyCourse; }
        }

        public float CurrentImmunity
        {
            get
            {
                if (UsesVanillaImmunity)
                {
                    return Mathf.Clamp01(ImmunizableComp.Immunity);
                }

                return Mathf.Clamp01(resistance);
            }
        }

        public bool IsVanillaFullyImmune
        {
            get { return UsesVanillaImmunity && ImmunizableComp.FullyImmune; }
        }

        public float Resistance
        {
            get { return CurrentImmunity; }
        }

        public string SourceKey
        {
            get { return NormalizeSourceKey(sourceKey); }
        }

        public int PriorExposureCount
        {
            get { return Mathf.Max(0, priorExposureCount); }
        }

        public bool IsRecovering
        {
            get { return recoveryMode || IsVanillaFullyImmune; }
        }

        public bool IsAntidoteRecovering
        {
            get { return recoveryMode; }
        }

        public bool IsImmuneNotified
        {
            get { return immuneNotified; }
        }

        public bool IsCourseFrozen
        {
            get { return AsfrCourseFreezeRules.ShouldFreezeHediffProgression(pawn, this); }
        }

        public bool IsRepeatExposure
        {
            get { return repeatExposure; }
        }

        public bool IsFullySealed
        {
            get { return !IsRecovering && Severity >= AsfrSolidificationRules.SealedSeverity; }
        }

        public float EffectiveCombinedProgress
        {
            get { return AsfrV2CurveRules.CombineProgress(Severity, GetTemporaryPetrificationProgress(pawn)); }
        }

        public override HediffStage CurStage
        {
            get
            {
                HediffStage baseStage = base.CurStage;
                if (baseStage == null || SuppressCapModsForValuation)
                {
                    return baseStage;
                }

                int stageIdx = CurStageIndex;
                if (cachedDynamicStage == null || cachedDynamicStageIndex != stageIdx)
                {
                    cachedMovingMod = new PawnCapacityModifier { capacity = PawnCapacityDefOf.Moving, postFactor = 1f };
                    cachedManipulationMod = new PawnCapacityModifier { capacity = PawnCapacityDefOf.Manipulation, postFactor = 1f };
                    cachedTalkingMod = new PawnCapacityModifier { capacity = PawnCapacityDefOf.Talking, postFactor = 1f };
                    cachedDynamicStage = new HediffStage
                    {
                        minSeverity = baseStage.minSeverity,
                        label = baseStage.label,
                        becomeVisible = baseStage.becomeVisible,
                        painFactor = 1f,
                        capMods = new List<PawnCapacityModifier>
                        {
                            cachedMovingMod,
                            cachedManipulationMod,
                            cachedTalkingMod
                        }
                    };
                    cachedDynamicStageIndex = stageIdx;
                }

                AsfrV2CurveSample sample = AsfrV2CurveRules.Evaluate(EffectiveCombinedProgress);
                cachedMovingMod.postFactor = sample.MovingFactor;
                cachedManipulationMod.postFactor = sample.ManipulationFactor;
                cachedTalkingMod.postFactor = sample.TalkingFactor;
                cachedDynamicStage.painFactor = sample.PainFactor;
                return cachedDynamicStage;
            }
        }

        internal static float GetTemporaryPetrificationProgress(Pawn pawn)
        {
            if (pawn == null || pawn.health == null || pawn.health.hediffSet == null)
            {
                return 0f;
            }

            List<Hediff> hediffs = pawn.health.hediffSet.hediffs;
            for (int i = 0; i < hediffs.Count; i++)
            {
                Hediff_AsfrTempPetrification temp = hediffs[i] as Hediff_AsfrTempPetrification;
                if (temp != null && temp.Severity > 0f)
                {
                    return temp.Severity;
                }
            }

            return 0f;
        }

        internal static bool TryGetInProgressVisualOverlay(
            Pawn pawn,
            out float progress,
            out string materialDefName)
        {
            progress = 0f;
            materialDefName = null;
            if (pawn == null || pawn.Dead || pawn.Destroyed || pawn.health == null || pawn.health.hediffSet == null)
            {
                return false;
            }

            if (Thing_AsfrLivingStatue.IsPawnMaterialized(pawn) || pawn.ParentHolder is Thing_AsfrLivingStatue)
            {
                return false;
            }

            Hediff_AsfrSolidification solid;
            bool hasReal = AsfrApi.TryGet(pawn, out solid) && solid != null && solid.IsEligiblePawn;
            if (hasReal && solid.IsFullySealed)
            {
                return false;
            }

            float realProgress = hasReal ? solid.Severity : 0f;
            float tempProgress = GetTemporaryPetrificationProgress(pawn);
            float combined = AsfrV2CurveRules.CombineProgress(realProgress, tempProgress);
            if (combined <= 0.001f || combined >= AsfrSolidificationRules.SealedSeverity)
            {
                return false;
            }

            progress = combined;
            materialDefName = hasReal
                ? solid.MaterialDefName
                : AsfrTempPetrificationRules.VisualMaterialDefName;
            return !string.IsNullOrEmpty(materialDefName);
        }

        public bool IsEligiblePawn
        {
            get { return pawn != null && AsfrAnimalRules.IsSolidificationSubject(pawn); }
        }

        private bool IsHumanMentalSubject
        {
            get { return pawn != null && AsfrAnimalRules.IsHumanSubject(pawn); }
        }

        public int SourceActorPawnId
        {
            get { return sourceActorPawnId; }
        }

        public string SourceActorName
        {
            get { return sourceActorName ?? string.Empty; }
        }

        public IReadOnlyList<string> Events
        {
            get { return eventLog; }
        }

        public int SymptomPriority
        {
            get { return 10; }
        }

        public bool ProvidesLucidObserver
        {
            get { return IsHumanMentalSubject && IsFullySealed; }
        }

        public bool RestrictsAutonomousActions
        {
            get { return IsHumanMentalSubject && IsFullySealed; }
        }

        public bool ProvidesAbnormalActivity
        {
            get { return IsHumanMentalSubject && Severity >= AsfrSolidificationRules.InitialSeverity; }
        }

        public string CurrentSituationMonologueKey
        {
            get
            {
                if (!IsHumanMentalSubject)
                {
                    return null;
                }

                if (IsRecovering)
                {
                    return AsfrSolidificationRules.CurrentMonologueKey(
                        pawn,
                        AsfrSolidificationRules.ScenarioReversing);
                }

                if (IsFullySealed)
                {
                    return AsfrSolidificationRules.CurrentMonologueKey(
                        pawn,
                        AsfrSolidificationRules.ScenarioSealed);
                }

                int now = AsfrSolidificationRules.CurrentTick;
                if (lastTendTick >= 0
                    && now - lastTendTick < AsfrSolidificationRules.TendedMonologueTicks)
                {
                    return AsfrSolidificationRules.CurrentMonologueKey(
                        pawn,
                        AsfrSolidificationRules.ScenarioTended);
                }

                int stage = CurStageIndex;
                if (stage >= 2)
                {
                    return AsfrSolidificationRules.CurrentMonologueKey(
                        pawn,
                        AsfrSolidificationRules.ScenarioRestricted);
                }

                if (stage == 1)
                {
                    return AsfrSolidificationRules.CurrentMonologueKey(
                        pawn,
                        AsfrSolidificationRules.ScenarioSpread);
                }

                return AsfrSolidificationRules.CurrentMonologueKey(
                    pawn,
                    repeatExposure
                        ? AsfrSolidificationRules.ScenarioRepeat
                        : AsfrSolidificationRules.ScenarioFirst);
            }
        }

        public override string LabelBase
        {
            get
            {
                return MindExpansionText.T(
                    "MEASFR_Hediff_Label",
                    MindExpansionText.T(GetMaterialLabelKey()));
            }
        }

        public override string SeverityLabel
        {
            get { return AsfrSolidificationRules.Percent(Severity) + "%"; }
        }

        public override Color LabelColor
        {
            get
            {
                AsfrMaterialDef material = MaterialDef;
                return material != null ? material.ResolvedInfo.DisplayColor : base.LabelColor;
            }
        }

        public override string Description
        {
            get
            {
                return MindExpansionText.T("MEASFR_Hediff_Desc")
                    + "\n\n" + BuildHealthHint();
            }
        }

        public override string TipStringExtra
        {
            get
            {
                StringBuilder builder = new StringBuilder();
                string baseTip = base.TipStringExtra;
                if (!string.IsNullOrEmpty(baseTip))
                {
                    builder.Append(baseTip);
                }

                if (eventLog != null && eventLog.Count > 0)
                {
                    if (builder.Length > 0)
                    {
                        builder.AppendLine();
                    }

                    builder.AppendLine(MindExpansionText.T("MEASFR_Tip_Events"));
                    int start = Mathf.Max(0, eventLog.Count - 8);
                    for (int i = start; i < eventLog.Count; i++)
                    {
                        builder.AppendLine(FormatEventEntry(eventLog[i]));
                    }
                }

                return builder.ToString().TrimEnd();
            }
        }

        public override string GetInspectString()
        {
            return BuildHealthHint();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref materialDefName, "MEASFR_MaterialDef", AsfrSolidificationRules.DefaultMaterialDefName);
            Scribe_Values.Look(ref resistance, "MEASFR_Resistance", 0f);
            Scribe_Values.Look(ref recoveryMode, "MEASFR_RecoveryMode", false);
            Scribe_Values.Look(ref recoveryStartTick, "MEASFR_RecoveryStartTick", 0);
            Scribe_Values.Look(ref recoveryEndTick, "MEASFR_RecoveryEndTick", 0);
            Scribe_Values.Look(ref recoveryStartSeverity, "MEASFR_RecoveryStartSeverity", AsfrSolidificationRules.InitialSeverity);
            Scribe_Values.Look(ref lastTendTick, "MEASFR_LastTendTick", -1);
            Scribe_Values.Look(ref lastTendQuality, "MEASFR_LastTendQuality", 0f);
            Scribe_Values.Look(ref repeatExposure, "MEASFR_RepeatExposure", false);
            Scribe_Values.Look(ref sealedNotified, "MEASFR_SealedNotified", false);
            Scribe_Values.Look(ref sourceKey, "MEASFR_SourceKey", AsfrSolidificationRules.SourceOtherKey);
            Scribe_Values.Look(ref priorExposureCount, "MEASFR_PriorExposureCount", 0);
            Scribe_Values.Look(ref highestFeedbackStage, "MEASFR_HighestFeedbackStage", -1);
            Scribe_Values.Look(ref usesVanillaImmunity, "MEASFR_UsesVanillaImmunity", false);
            Scribe_Values.Look(ref migratedFromLegacyCourse, "MEASFR_MigratedLegacyCourse", false);
            Scribe_Values.Look(ref immuneNotified, "MEASFR_ImmuneNotified", false);
            Scribe_Collections.Look(ref eventLog, "MEASFR_EventLog", LookMode.Value);
            Scribe_Values.Look(ref sourceActorPawnId, "MEASFR_SourceActorPawnId", -1);
            Scribe_Values.Look(ref sourceActorName, "MEASFR_SourceActorName", string.Empty);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                EnsureVanillaCompsInitialized();

                if (eventLog == null)
                {
                    eventLog = new List<string>();
                }

                if (DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(materialDefName) == null)
                {
                    materialDefName = AsfrSolidificationRules.DefaultMaterialDefName;
                }

                resistance = Mathf.Clamp01(resistance);
                lastTendQuality = Mathf.Clamp01(lastTendQuality);
                recoveryStartSeverity = AsfrSolidificationRules.ClampSeverity(recoveryStartSeverity);
                sourceKey = NormalizeSourceKey(sourceKey);
                priorExposureCount = Mathf.Max(0, priorExposureCount);
                if (repeatExposure && priorExposureCount == 0)
                {
                    priorExposureCount = 1;
                }

                int currentStage = Mathf.Clamp(CurStageIndex, 0, 3);
                if (highestFeedbackStage < 0)
                {
                    highestFeedbackStage = currentStage;
                }
                else
                {
                    highestFeedbackStage = Mathf.Clamp(highestFeedbackStage, 0, 3);
                    highestFeedbackStage = Mathf.Max(highestFeedbackStage, currentStage);
                }

                SetVisible();
                lastObservedStageIndex = currentStage;
                if (Severity >= AsfrSolidificationRules.SealedSeverity)
                {
                    sealedNotified = true;
                }

                if (!usesVanillaImmunity)
                {
                    if (!TryMigrateLegacyCourseToVanilla())
                    {
                        pendingLegacyImmunityMigration = true;
                    }
                }

                needsCoreRefreshAfterLoad = IsRecovering
                    || Severity >= AsfrSolidificationRules.SealedSeverity;
                needsRenderRefreshAfterLoad = true;
            }
        }

        public override void PostAdd(DamageInfo? dinfo)
        {
            base.PostAdd(dinfo);
            if (pawn != null && pawn.health != null && !AsfrAnimalRules.IsSolidificationSubject(pawn))
            {
                pawn.health.RemoveHediff(this);
                return;
            }

            if (pawn == null)
            {
                return;
            }

            SetVisible();
            if (Scribe.mode == LoadSaveMode.Inactive)
            {
                if (AsfrAnimalRules.IsHumanSubject(pawn))
                {
                    MindExpansionApi.NotifySymptomStateChanged(pawn);
                }
                RequestRenderRefresh();
            }
        }

        public override void PostRemoved()
        {
            base.PostRemoved();
            if (pawn != null)
            {
                if (AsfrAnimalRules.IsHumanSubject(pawn))
                {
                    MindExpansionApi.NotifySymptomStateChanged(pawn);
                }
                RequestRenderRefresh();
            }
        }

        public override void TickInterval(int delta)
        {
            base.TickInterval(delta);
            Pawn owner = pawn;
            if (owner == null || owner.health == null)
            {
                return;
            }

            if (!AsfrAnimalRules.IsSolidificationTarget(owner))
            {
                owner.health.RemoveHediff(this);
                return;
            }

            if (delta <= 0)
            {
                return;
            }

            if (pendingLegacyImmunityMigration)
            {
                if (TryMigrateLegacyCourseToVanilla())
                {
                    pendingLegacyImmunityMigration = false;
                }
            }

            int now = AsfrSolidificationRules.CurrentTick;
            if (needsCoreRefreshAfterLoad)
            {
                needsCoreRefreshAfterLoad = false;
                if (AsfrAnimalRules.IsHumanSubject(owner))
                {
                    MindExpansionApi.NotifySymptomStateChanged(owner);
                }
            }

            if (needsRenderRefreshAfterLoad)
            {
                needsRenderRefreshAfterLoad = false;
                RequestRenderRefresh();
            }

            // Fix2-B: Freeze severity, stage transitions, tend cooldown, recovery timer,
            // and background notifications while off-map (non-player-caravan) or inside a living statue.
            if (AsfrCourseFreezeRules.ShouldFreezeHediffProgression(owner, this))
            {
                if (recoveryMode)
                {
                    recoveryStartTick += delta;
                    recoveryEndTick += delta;
                }

                if (lastTendTick >= 0)
                {
                    lastTendTick += delta;
                }

                return;
            }

            if (recoveryMode)
            {
                UpdateRecovery(now);
                if (owner.health.hediffSet != null && owner.health.hediffSet.hediffs.Contains(this))
                {
                    UpdateStageObservation();
                }

                return;
            }

            if (UsesVanillaImmunity)
            {
                if (IsVanillaFullyImmune)
                {
                    HandleVanillaImmuneState(owner);
                    if (Severity <= 0.005f)
                    {
                        FinishRecovery();
                        return;
                    }

                    UpdateStageObservation();
                    return;
                }

                if (Severity < AsfrSolidificationRules.InitialSeverity)
                {
                    Severity = AsfrSolidificationRules.InitialSeverity;
                }

                if (Severity >= AsfrSolidificationRules.SealedSeverity)
                {
                    UpdateStageObservation();
                    EnsureSealedState(now);
                    if (!IsRecovering
                        && AsfrCourseFreezeRules.IsOnActiveMap(owner)
                        && !Thing_AsfrLivingStatue.IsPawnMaterialized(owner))
                    {
                        GameComponent_AsfrMigration.RequestMaterialization(owner);
                    }

                    return;
                }

                // Vanilla HediffComp_Immunizable + HediffComp_TendDuration handle severity
                // progression exclusively in PostTickInterval (zero double progression).
                UpdateStageObservation();
                return;
            }

            // Defensive fallback only if comps are unavailable.
            if (Severity < AsfrSolidificationRules.InitialSeverity)
            {
                Severity = AsfrSolidificationRules.InitialSeverity;
            }

            if (Severity >= AsfrSolidificationRules.SealedSeverity)
            {
                UpdateStageObservation();
                EnsureSealedState(now);
                if (!recoveryMode && !Thing_AsfrLivingStatue.IsPawnMaterialized(owner))
                {
                    GameComponent_AsfrMigration.RequestMaterialization(owner);
                }

                return;
            }

            float growth = AsfrSolidificationRules.DailyGrowth
                * delta / AsfrSolidificationRules.TicksPerDay;
            if (lastTendTick >= 0
                && now - lastTendTick >= 0
                && now - lastTendTick < AsfrSolidificationRules.TendIntervalTicks)
            {
                growth *= 1f - Mathf.Clamp01(lastTendQuality);
            }

            if (growth > 0f)
            {
                Severity = Mathf.Min(
                    AsfrSolidificationRules.SealedSeverity,
                    Severity + growth);
            }

            UpdateStageObservation();

            if (resistance >= 1f && Severity < AsfrSolidificationRules.SealedSeverity)
            {
                BeginRecovery(now, false, "MEASFR_Event_ResistanceFull");
                return;
            }

            if (Severity >= AsfrSolidificationRules.SealedSeverity)
            {
                EnsureSealedState(now);
            }
        }

        public override void PostTickInterval(int delta)
        {
            Pawn owner = pawn;
            if (owner == null || owner.health == null)
            {
                return;
            }

            // Fix2-B: Skip vanilla Immunizable & TendDuration comp ticks while frozen
            // (off-map non-caravan or inside a living statue) so severity and tendTicksLeft stay exact.
            if (AsfrCourseFreezeRules.ShouldFreezeHediffProgression(owner, this))
            {
                return;
            }

            // During antidote fade-out or once already 100% sealed (waiting for materialization),
            // suppress vanilla severity-modifier comps so antidote recovery never fights +severityPerDayNotImmune.
            if (recoveryMode || (!IsVanillaFullyImmune && Severity >= AsfrSolidificationRules.SealedSeverity))
            {
                return;
            }

            if (!UsesVanillaImmunity)
            {
                return;
            }

            base.PostTickInterval(delta);

            if (owner.health.hediffSet == null || !owner.health.hediffSet.hediffs.Contains(this))
            {
                return;
            }

            // Explicit deterministic tie-break: if immunity reached 100% on the exact same tick
            // (including lookahead for ImmunityHandlerTickInterval running right after this hediff on the same tick),
            // immunity wins and prevents sealing/materialization with zero premature seal notification.
            bool immunityReachedThisTick = IsVanillaFullyImmune;
            if (!immunityReachedThisTick && Severity >= AsfrSolidificationRules.SealedSeverity && owner.health.immunity != null && def != null)
            {
                ImmunityRecord rec = owner.health.immunity.GetImmunityRecord(def);
                if (rec != null && rec.immunity + rec.ImmunityChangePerTick(owner, true, this) * delta >= 1f)
                {
                    rec.immunity = 1f;
                    immunityReachedThisTick = true;
                }
            }

            if (immunityReachedThisTick)
            {
                if (Severity >= AsfrSolidificationRules.SealedSeverity)
                {
                    Severity = AsfrSolidificationRules.SealedSeverity - 0.01f;
                }

                HandleVanillaImmuneState(owner);
                if (Severity <= 0.005f)
                {
                    FinishRecovery();
                    return;
                }

                UpdateStageObservation();
                return;
            }

            if (Severity >= AsfrSolidificationRules.SealedSeverity)
            {
                Severity = AsfrSolidificationRules.SealedSeverity;
                UpdateStageObservation();
                EnsureSealedState(AsfrSolidificationRules.CurrentTick);
                return;
            }

            UpdateStageObservation();
        }

        public override bool TendableNow(bool ignoreTimer)
        {
            if (!IsEligiblePawn || recoveryMode || IsVanillaFullyImmune || Severity >= AsfrSolidificationRules.SealedSeverity)
            {
                return false;
            }

            if (UsesVanillaImmunity)
            {
                return base.TendableNow(ignoreTimer);
            }

            if (!base.TendableNow(true))
            {
                return false;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            return lastTendTick < 0
                || now - lastTendTick >= AsfrSolidificationRules.TendIntervalTicks;
        }

        public override void Tended(float quality, float maxQuality, int batchPosition)
        {
            if (!IsEligiblePawn
                || recoveryMode
                || IsVanillaFullyImmune
                || Severity >= AsfrSolidificationRules.SealedSeverity)
            {
                return;
            }

            base.Tended(quality, maxQuality, batchPosition);

            int now = AsfrSolidificationRules.CurrentTick;
            HediffComp_TendDuration tendComp = TendComp;
            float effectiveQuality = UsesVanillaImmunity && tendComp != null
                ? Mathf.Clamp01(tendComp.tendQuality)
                : Mathf.Clamp01(quality);
            lastTendTick = now;
            lastTendQuality = effectiveQuality;

            if (UsesVanillaImmunity)
            {
                AddEvent(
                    "MEASFR_Event_Tended",
                    AsfrSolidificationRules.Percent(effectiveQuality),
                    AsfrSolidificationRules.Percent(CurrentImmunity));
                return;
            }

            resistance = Mathf.Clamp01(
                resistance + effectiveQuality * AsfrSolidificationRules.ResistancePerTendQuality);
            AddEvent(
                "MEASFR_Event_Tended",
                AsfrSolidificationRules.Percent(effectiveQuality),
                AsfrSolidificationRules.Percent(resistance));

            if (resistance >= 1f && Severity < AsfrSolidificationRules.SealedSeverity)
            {
                BeginRecovery(now, false, "MEASFR_Event_ResistanceFull");
            }
        }

        public void InitializeNew(
            string material,
            float severity,
            bool repeat,
            string sourceKey,
            int now,
            int priorExposureCount = 0,
            bool deferSealCommit = false)
        {
            materialDefName = ValidateMaterialDefName(material);
            this.sourceKey = NormalizeSourceKey(sourceKey);
            this.priorExposureCount = Mathf.Max(0, priorExposureCount);
            if (repeat && this.priorExposureCount == 0)
            {
                this.priorExposureCount = 1;
            }

            repeatExposure = repeat || this.priorExposureCount > 0;
            resistance = 0f;
            usesVanillaImmunity = true;
            migratedFromLegacyCourse = false;
            immuneNotified = false;
            pendingLegacyImmunityMigration = false;
            recoveryMode = false;
            recoveryStartTick = 0;
            recoveryEndTick = 0;
            recoveryStartSeverity = AsfrSolidificationRules.InitialSeverity;
            lastTendTick = -1;
            lastTendQuality = 0f;
            sealedNotified = false;
            lastObservedStageIndex = -1;
            highestFeedbackStage = -1;
            needsCoreRefreshAfterLoad = false;
            EnsureVanillaCompsInitialized();
            if (pawn != null && pawn.health != null && pawn.health.immunity != null && def != null)
            {
                pawn.health.immunity.TryAddImmunityRecord(def, def);
            }

            if (eventLog == null)
            {
                eventLog = new List<string>();
            }
            else
            {
                eventLog.Clear();
            }

            Severity = AsfrSolidificationRules.ClampSeverity(severity);
            int currentStage = Mathf.Clamp(CurStageIndex, 0, 3);
            lastObservedStageIndex = currentStage;
            highestFeedbackStage = currentStage;
            AddEvent(
                "MEASFR_Event_Applied",
                MindExpansionText.T(AsfrSolidificationRules.ResolveSourceLabelKey(SourceKey, MaterialDefName)),
                AsfrSolidificationRules.Percent(Severity),
                MindExpansionText.T(GetMaterialLabelKey()));

            if (!deferSealCommit)
            {
                ApplyInitialMentalFeedback(currentStage);
            }

            RequestRenderRefresh();

            if (IsVanillaFullyImmune)
            {
                if (Severity >= AsfrSolidificationRules.SealedSeverity)
                {
                    Severity = AsfrSolidificationRules.SealedSeverity - 0.01f;
                }

                HandleVanillaImmuneState(pawn);
            }
            else if (Severity >= AsfrSolidificationRules.SealedSeverity && !deferSealCommit)
            {
                EnsureSealedState(now);
            }
        }

        private void ApplyInitialMentalFeedback(int currentStage)
        {
            ApplyMentalFeedback(
                repeatExposure
                    ? MindExpansionSymptomFeedbackKind.RepeatContact
                    : MindExpansionSymptomFeedbackKind.FirstContact,
                -1,
                currentStage,
                PriorExposureCount,
                SourceKey);
        }

        /// <summary>
        /// Ring path only: InitializeNew(deferSealCommit: true) creates the complete
        /// sealed Hediff state without writing history/feedback or requesting a queued
        /// materialization. This method is called exactly after the exact-origin statue
        /// placement succeeded, so the normal mental feedback and seal notification are
        /// emitted once and EnsureSealedState sees the Pawn already materialized (it
        /// therefore cannot enqueue a second materialization).
        /// </summary>
        public void CommitDeferredRingSeal(int now)
        {
            if (!IsEligiblePawn || !IsFullySealed || sealedNotified)
            {
                return;
            }

            int currentStage = Mathf.Clamp(CurStageIndex, 0, 3);
            ApplyInitialMentalFeedback(currentStage);
            RequestRenderRefresh();
            EnsureSealedState(now);
        }

        /// <summary>
        /// Alpha.3 Phase 2: marks an off-map trader-generated Pawn's sealed hediff as already
        /// notified so it never emits a player letter or queues a map materialization while
        /// inside trader stock, while preserving full reversible unseal compatibility.
        /// </summary>
        internal void MarkTraderStockSealedSilent()
        {
            if (IsFullySealed)
            {
                sealedNotified = true;
            }
        }

        /// <summary>
        /// Direct timed recovery: after the same real Pawn was safely released from the
        /// statue, complete the existing release semantics immediately. No doctor, drug
        /// or 12500-tick antidote course is involved.
        /// </summary>
        public bool CompleteTimedRecovery()
        {
            if (!IsEligiblePawn || recoveryMode || !IsFullySealed)
            {
                return false;
            }

            FinishRecovery();
            return true;
        }

        public void AdjustExisting(
            string material,
            float severity,
            string sourceKey,
            int now)
        {
            string previousMaterial = materialDefName;
            materialDefName = ValidateMaterialDefName(material);
            Severity = AsfrSolidificationRules.ClampSeverity(severity);
            AddEvent(
                "MEASFR_Event_Adjusted",
                MindExpansionText.T(AsfrSolidificationRules.ResolveSourceLabelKey(NormalizeSourceKey(sourceKey), MaterialDefName)),
                MindExpansionText.T(GetMaterialLabelKey()),
                AsfrSolidificationRules.Percent(Severity));
            UpdateStageObservation();
            if (previousMaterial != materialDefName)
            {
                RequestRenderRefresh();
            }

            if (IsVanillaFullyImmune)
            {
                if (Severity >= AsfrSolidificationRules.SealedSeverity)
                {
                    Severity = AsfrSolidificationRules.SealedSeverity - 0.01f;
                }

                HandleVanillaImmuneState(pawn);
            }
            else if (Severity >= AsfrSolidificationRules.SealedSeverity)
            {
                EnsureSealedState(now);
            }
        }

        private void EnsureVanillaCompsInitialized()
        {
            if (def == null || def.comps == null || def.comps.Count == 0)
            {
                return;
            }

            if (comps == null)
            {
                comps = new List<HediffComp>();
            }

            for (int i = 0; i < def.comps.Count; i++)
            {
                HediffCompProperties props = def.comps[i];
                if (props == null || props.compClass == null)
                {
                    continue;
                }

                bool exists = false;
                for (int j = 0; j < comps.Count; j++)
                {
                    if (comps[j] != null && comps[j].GetType() == props.compClass)
                    {
                        exists = true;
                        break;
                    }
                }

                if (!exists)
                {
                    HediffComp comp = (HediffComp)Activator.CreateInstance(props.compClass);
                    comp.parent = this;
                    comp.props = props;
                    comps.Add(comp);
                }
            }
        }

        private bool TryMigrateLegacyCourseToVanilla()
        {
            EnsureVanillaCompsInitialized();
            if (pawn == null || pawn.health == null || pawn.health.immunity == null || def == null)
            {
                return false;
            }

            if (recoveryMode || Severity >= AsfrSolidificationRules.SealedSeverity)
            {
                usesVanillaImmunity = true;
                migratedFromLegacyCourse = false;
                return true;
            }

            pawn.health.immunity.TryAddImmunityRecord(def, def);
            ImmunityRecord rec = pawn.health.immunity.GetImmunityRecord(def);
            float preservedImm = Mathf.Clamp01(resistance);
            if (rec != null && preservedImm > rec.immunity)
            {
                rec.immunity = preservedImm;
            }

            bool migratedTend = false;
            HediffComp_TendDuration tendComp = TendComp;
            if (tendComp != null && lastTendTick >= 0)
            {
                int elapsed = AsfrSolidificationRules.CurrentTick - lastTendTick;
                int remaining = AsfrSolidificationRules.TendIntervalTicks - elapsed;
                if (remaining > 0)
                {
                    tendComp.tendQuality = Mathf.Clamp01(lastTendQuality);
                    int overlap = tendComp.TProps != null ? tendComp.TProps.TendTicksOverlap : 0;
                    tendComp.tendTicksLeft = remaining + overlap;
                    migratedTend = true;
                }
            }

            usesVanillaImmunity = true;
            migratedFromLegacyCourse = true;

            if (preservedImm > 0f || migratedTend)
            {
                AddEvent(
                    "MEASFR_Event_MigratedVanilla",
                    AsfrSolidificationRules.Percent(preservedImm),
                    migratedTend ? AsfrSolidificationRules.Percent(lastTendQuality) : 0);
            }

            return true;
        }

        private void HandleVanillaImmuneState(Pawn owner)
        {
            if (immuneNotified)
            {
                return;
            }

            immuneNotified = true;
            AddEvent("MEASFR_Event_ResistanceFull");
            if (owner != null)
            {
                if (AsfrAnimalRules.IsHumanSubject(owner))
                {
                    MindExpansionApi.NotifySymptomStateChanged(owner);
                }

                if (AsfrCourseFreezeRules.IsInPlayerCaravan(owner)
                    && AsfrCourseFreezeRules.ShouldEmitCourseNotification(owner))
                {
                    Messages.Message(
                        MindExpansionText.T(
                            "MEASFR_Message_CaravanSolidificationImmune",
                            owner.LabelShort),
                        new LookTargets(owner),
                        MessageTypeDefOf.PositiveEvent,
                        false);
                }
            }
        }

        public void RecordSourceActor(Pawn actor)
        {
            if (actor == null)
            {
                return;
            }

            sourceActorPawnId = actor.thingIDNumber;
            sourceActorName = actor.LabelShort ?? string.Empty;
            AddEvent("MEASFR_Event_AdministeredBy", sourceActorName);
        }

        public bool BeginAntidoteRecovery()
        {
            if (!IsEligiblePawn || recoveryMode || !IsFullySealed)
            {
                return false;
            }

            return BeginRecovery(
                AsfrSolidificationRules.CurrentTick,
                true,
                "MEASFR_Event_AntidoteStart");
        }

        private bool BeginRecovery(int now, bool antidote, string eventKey)
        {
            if (recoveryMode)
            {
                return false;
            }

            recoveryMode = true;
            recoveryStartTick = now;
            recoveryStartSeverity = AsfrSolidificationRules.ClampSeverity(Severity);
            recoveryEndTick = now + (antidote
                ? AsfrSolidificationRules.AntidoteRecoveryTicks
                : AsfrSolidificationRules.NaturalRecoveryTicks);
            AddEvent(eventKey);
            if (AsfrAnimalRules.IsHumanSubject(pawn))
            {
                MindExpansionApi.NotifySymptomStateChanged(pawn);
            }
            RequestRenderRefresh();
            return true;
        }

        private void UpdateRecovery(int now)
        {
            if (recoveryEndTick <= recoveryStartTick)
            {
                recoveryEndTick = now + AsfrSolidificationRules.AntidoteRecoveryTicks;
            }

            if (now >= recoveryEndTick)
            {
                FinishRecovery();
                return;
            }

            float duration = Mathf.Max(1f, recoveryEndTick - recoveryStartTick);
            float progress = Mathf.Clamp01((now - recoveryStartTick) / duration);
            Severity = Mathf.Lerp(
                recoveryStartSeverity,
                AsfrSolidificationRules.InitialSeverity,
                progress);
        }

        private void FinishRecovery()
        {
            Pawn owner = pawn;
            if (owner == null)
            {
                return;
            }

            AddEvent("MEASFR_Event_Released");
            if (AsfrCourseFreezeRules.ShouldEmitCourseNotification(owner))
            {
                if (AsfrAnimalRules.IsHumanSubject(owner)
                    && owner.health != null
                    && owner.health.capacities != null
                    && owner.health.capacities.CanBeAwake)
                {
                    string key = AsfrSolidificationRules.CurrentMonologueKey(
                        owner,
                        AsfrSolidificationRules.ScenarioReleased);
                    Messages.Message(
                        MindExpansionText.T(
                            "MEASFR_Message_RecoveryFinishedNamed",
                            owner.LabelShort,
                            MindExpansionText.T(key)),
                        new LookTargets(owner),
                        MessageTypeDefOf.NeutralEvent,
                        false);
                }
                else
                {
                    Messages.Message(
                        MindExpansionText.T(
                            "MEASFR_Message_SolidificationCleared",
                            owner.LabelShort),
                        new LookTargets(owner),
                        MessageTypeDefOf.NeutralEvent,
                        false);
                }
            }

            if (owner.health != null)
            {
                owner.health.RemoveHediff(this);
            }
        }

        private void EnsureSealedState(int now)
        {
            if (recoveryMode || !IsEligiblePawn)
            {
                return;
            }

            if (!sealedNotified)
            {
                sealedNotified = true;
                AddEvent("MEASFR_Event_Sealed");
                if (IsHumanMentalSubject)
                {
                    if (AsfrCourseFreezeRules.ShouldEmitCourseNotification(pawn))
                    {
                        MindExpansionEvents.NotifySurfaceSealed(pawn);
                    }

                    MindExpansionApi.NotifySymptomStateChanged(pawn);
                }

                if (AsfrCourseFreezeRules.IsInPlayerCaravan(pawn)
                    && AsfrCourseFreezeRules.ShouldEmitCourseNotification(pawn))
                {
                    Messages.Message(
                        MindExpansionText.T(
                            "MEASFR_Message_CaravanSolidificationSealed",
                            pawn.LabelShort),
                        new LookTargets(pawn),
                        MessageTypeDefOf.NegativeEvent,
                        false);
                }
            }

            if (Scribe.mode == LoadSaveMode.Inactive
                && AsfrCourseFreezeRules.IsOnActiveMap(pawn)
                && !Thing_AsfrLivingStatue.IsPawnMaterialized(pawn))
            {
                GameComponent_AsfrMigration.RequestMaterialization(pawn);
            }
        }

        private void SyncContinuousCapacityRefresh(bool force)
        {
            Pawn owner = pawn;
            if (owner == null || owner.health == null)
            {
                return;
            }

            float effective = EffectiveCombinedProgress;
            if (!force
                && lastCapacityRefreshProgress >= 0f
                && Mathf.Abs(effective - lastCapacityRefreshProgress) < 0.005f)
            {
                return;
            }

            lastCapacityRefreshProgress = effective;
            if (owner.health.capacities != null)
            {
                owner.health.capacities.Notify_CapacityLevelsDirty();
            }

            owner.health.CheckForStateChange(null, this);
        }

        private void UpdateStageObservation()
        {
            int stage = Mathf.Clamp(CurStageIndex, 0, 3);

            if (lastObservedStageIndex < 0)
            {
                lastObservedStageIndex = stage;
                highestFeedbackStage = Mathf.Max(highestFeedbackStage, stage);
                SyncContinuousCapacityRefresh(true);
                return;
            }

            if (stage == lastObservedStageIndex)
            {
                SyncContinuousCapacityRefresh(false);
                return;
            }

            int previousStage = lastObservedStageIndex;
            lastObservedStageIndex = stage;
            AddEvent(
                "MEASFR_Event_Stage",
                MindExpansionText.T(AsfrSolidificationRules.StageLabelKey(stage)));

            if (!recoveryMode && stage > previousStage)
            {
                TryApplyStageFeedback(previousStage, stage);
            }

            SyncContinuousCapacityRefresh(true);
            if (pawn != null)
            {
                if (IsHumanMentalSubject)
                {
                    MindExpansionApi.NotifySymptomStateChanged(pawn);
                }
                RequestRenderRefresh();
            }
        }

        internal void SyncRenderAfterLoadNow()
        {
            if (pawn == null || Scribe.mode != LoadSaveMode.Inactive)
            {
                return;
            }

            needsRenderRefreshAfterLoad = false;
            RequestRenderRefresh();
        }

        private void RequestRenderRefresh()
        {
            Pawn owner = pawn;
            if (owner == null || Scribe.mode != LoadSaveMode.Inactive)
            {
                return;
            }

            AsfrRenderCacheSync.RefreshPawn(owner);
        }

        private void TryApplyStageFeedback(int previousStage, int currentStage)
        {
            if (!IsHumanMentalSubject
                || recoveryMode
                || currentStage <= previousStage
                || currentStage <= highestFeedbackStage)
            {
                return;
            }

            highestFeedbackStage = currentStage;
            ApplyMentalFeedback(
                MindExpansionSymptomFeedbackKind.StageAdvance,
                previousStage,
                currentStage,
                PriorExposureCount,
                SourceKey);
        }

        private void ApplyMentalFeedback(
            MindExpansionSymptomFeedbackKind kind,
            int previousStage,
            int currentStage,
            int priorExposure,
            string sourceKeyValue)
        {
            if (!IsHumanMentalSubject)
            {
                return;
            }

            string sourceLabel = MindExpansionText.T(
                AsfrSolidificationRules.ResolveSourceLabelKey(NormalizeSourceKey(sourceKeyValue), MaterialDefName));
            MindExpansionSymptomFeedbackResult result = MindExpansionApi.ApplySymptomFeedback(
                pawn,
                sourceLabel,
                kind,
                previousStage,
                currentStage,
                priorExposure);
            if (!result.Applied)
            {
                return;
            }

            string reason = MindExpansionText.T(
                MindExpansionText.SymptomFeedbackKindKey(kind));
            string acceptanceBefore = MindExpansionText.T(
                MindExpansionText.StageKey(result.AcceptanceStageBefore));
            string shameLabel = MindExpansionText.T(
                MindExpansionText.AxisKey(MindExpansionAxis.Shame));
            string corruptionLabel = MindExpansionText.T(
                MindExpansionText.AxisKey(MindExpansionAxis.Corruption));
            AddEvent(
                "MEASFR_Event_Feedback",
                sourceLabel,
                reason,
                acceptanceBefore,
                result.PriorExposureCount,
                shameLabel,
                MindExpansionText.Signed(result.ShameDelta),
                corruptionLabel,
                MindExpansionText.Signed(result.CorruptionDelta));
        }

        public int LastTendTick
        {
            get { return lastTendTick; }
        }

        public float LastTendQuality
        {
            get { return Mathf.Clamp01(lastTendQuality); }
        }

        public AsfrTendPrognosis GetTendPrognosis()
        {
            if (UsesVanillaImmunity)
            {
                float igs = pawn != null ? pawn.GetStatValue(StatDefOf.ImmunityGainSpeed, true) : 1f;
                HediffComp_TendDuration tendComp = TendComp;
                bool hasTend = lastTendTick >= 0 || (tendComp != null && tendComp.IsTended);
                float q = tendComp != null && tendComp.IsTended
                    ? Mathf.Clamp01(tendComp.tendQuality)
                    : Mathf.Clamp01(lastTendQuality);
                return AsfrSolidificationRules.EstimateVanillaTendPrognosis(
                    Severity,
                    CurrentImmunity,
                    igs,
                    hasTend,
                    q);
            }

            return AsfrSolidificationRules.EstimateTendPrognosis(
                Severity,
                resistance,
                lastTendTick,
                lastTendQuality,
                AsfrSolidificationRules.CurrentTick);
        }

        private string BuildHealthHint()
        {
            Pawn owner = pawn;
            if (owner == null || !AsfrAnimalRules.IsSolidificationSubject(owner))
            {
                return MindExpansionText.T("MEASFR_Hint_Ineligible");
            }

            int now = AsfrSolidificationRules.CurrentTick;
            int stage = Mathf.Clamp(CurStageIndex, 0, 3);
            string sourceLine = MindExpansionText.T(
                "MEASFR_Hint_Source",
                MindExpansionText.T(AsfrSolidificationRules.ResolveSourceLabelKey(SourceKey, MaterialDefName)));
            string materialRefLine = BuildMaterialReferenceLine();
            float igs = owner.GetStatValue(StatDefOf.ImmunityGainSpeed, true);
            string stateLine = UsesVanillaImmunity
                ? MindExpansionText.T(
                    "MEASFR_Hint_StateVanilla",
                    MindExpansionText.T(AsfrSolidificationRules.StageLabelKey(stage)),
                    AsfrSolidificationRules.Percent(Severity),
                    AsfrSolidificationRules.Percent(CurrentImmunity),
                    Mathf.RoundToInt(igs * 100f))
                : MindExpansionText.T(
                    "MEASFR_Hint_State",
                    MindExpansionText.T(AsfrSolidificationRules.StageLabelKey(stage)),
                    AsfrSolidificationRules.Percent(Severity),
                    AsfrSolidificationRules.Percent(resistance));

            if (recoveryMode)
            {
                int hours = Mathf.CeilToInt(
                    Mathf.Max(0, recoveryEndTick - now) / (float)AsfrSolidificationRules.TicksPerHour);
                return sourceLine + "\n" + materialRefLine + "\n" + stateLine + "\n" + MindExpansionText.T("MEASFR_Hint_Recovering", hours);
            }

            if (IsVanillaFullyImmune)
            {
                int hours = Mathf.Max(1, Mathf.CeilToInt(Severity / Mathf.Abs(AsfrSolidificationRules.VanillaSeverityPerDayImmune) * 24f));
                return sourceLine + "\n" + materialRefLine + "\n" + stateLine + "\n" + MindExpansionText.T("MEASFR_Hint_ImmuneRecovering", hours);
            }

            if (IsFullySealed)
            {
                if (!IsHumanMentalSubject)
                {
                    return sourceLine + "\n" + materialRefLine + "\n" + stateLine + "\n"
                        + MindExpansionText.T("MEASFR_Hint_AnimalSealed");
                }

                ResearchProjectDef research = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.ResearchDefName);
                string next = research != null && research.IsFinished
                    ? MindExpansionText.T("MEASFR_Hint_SealedAntidote")
                    : MindExpansionText.T("MEASFR_Hint_SealedResearch");
                return sourceLine + "\n" + materialRefLine + "\n" + stateLine + "\n" + next;
            }

            StringBuilder builder = new StringBuilder(sourceLine);
            builder.AppendLine();
            builder.Append(materialRefLine);
            builder.AppendLine();
            builder.Append(stateLine);
            if (migratedFromLegacyCourse)
            {
                builder.AppendLine();
                builder.Append(MindExpansionText.T("MEASFR_Hint_MigratedVanilla"));
            }

            float threshold = AsfrSolidificationRules.NextStageThreshold(stage);
            builder.AppendLine();
            builder.Append(MindExpansionText.T(
                "MEASFR_Hint_NextThreshold",
                AsfrSolidificationRules.Percent(threshold)));
            builder.AppendLine();

            if (UsesVanillaImmunity)
            {
                HediffComp_TendDuration tendComp = TendComp;
                if (tendComp != null && !tendComp.AllowTend && tendComp.tendTicksLeft > 0)
                {
                    int overlap = tendComp.TProps != null ? tendComp.TProps.TendTicksOverlap : 0;
                    int waitTicks = Mathf.Max(0, tendComp.tendTicksLeft - overlap);
                    int hours = Mathf.Max(1, Mathf.CeilToInt(waitTicks / (float)AsfrSolidificationRules.TicksPerHour));
                    builder.Append(MindExpansionText.T("MEASFR_Hint_TendCooldown", hours));
                }
                else
                {
                    builder.Append(MindExpansionText.T("MEASFR_Hint_TendReady"));
                }
            }
            else if (lastTendTick >= 0
                && now - lastTendTick < AsfrSolidificationRules.TendIntervalTicks)
            {
                int hours = Mathf.CeilToInt(
                    (AsfrSolidificationRules.TendIntervalTicks - (now - lastTendTick))
                    / (float)AsfrSolidificationRules.TicksPerHour);
                builder.Append(MindExpansionText.T("MEASFR_Hint_TendCooldown", hours));
            }
            else
            {
                builder.Append(MindExpansionText.T("MEASFR_Hint_TendReady"));
            }

            AsfrTendPrognosis prognosis = GetTendPrognosis();
            builder.AppendLine();
            if (!prognosis.HasTendRecord)
            {
                builder.Append(MindExpansionText.T(
                    "MEASFR_Hint_PrognosisNoTend",
                    prognosis.UntendedHoursToSeal));
            }
            else if (prognosis.ResistanceProjectedFirst)
            {
                builder.Append(MindExpansionText.T(
                    "MEASFR_Hint_PrognosisResistFirst",
                    AsfrSolidificationRules.Percent(prognosis.RecordedQuality),
                    prognosis.EstimatedHoursToOutcome,
                    prognosis.ProjectedSecondaryPercent));
            }
            else
            {
                builder.Append(MindExpansionText.T(
                    "MEASFR_Hint_PrognosisSealRisk",
                    AsfrSolidificationRules.Percent(prognosis.RecordedQuality),
                    prognosis.EstimatedHoursToOutcome,
                    prognosis.ProjectedSecondaryPercent));
            }

            return builder.ToString();
        }

        private string BuildMaterialReferenceLine()
        {
            AsfrMaterialDef mat = MaterialDef;
            if (mat == null)
            {
                return MindExpansionText.T("MEASFR_Hint_MaterialLocal", MindExpansionText.T(GetMaterialLabelKey()));
            }

            AsfrResolvedMaterialInfo info = mat.ResolvedInfo;
            if (info == null || !info.HasVanillaStuff || info.StuffDef == null)
            {
                return MindExpansionText.T("MEASFR_Hint_MaterialLocal", MindExpansionText.T(GetMaterialLabelKey()));
            }

            string catKey = info.EffectiveSurfaceKind == AsfrMaterialSurfaceKind.Metal
                ? "MEASFR_MaterialCat_Metal"
                : "MEASFR_MaterialCat_Stone";
            return MindExpansionText.T(
                "MEASFR_Hint_MaterialStuff",
                MindExpansionText.T(catKey),
                info.StuffDef.label,
                Mathf.RoundToInt(info.BeautyFactor * 100f),
                Mathf.RoundToInt(info.BeautyOffset),
                Mathf.RoundToInt(info.DurabilityFactor * 100f));
        }

        private string GetMaterialLabelKey()
        {
            return AsfrSolidificationRules.MaterialLabelKey(MaterialDefName);
        }

        private static string NormalizeSourceKey(string key)
        {
            return string.IsNullOrEmpty(key)
                ? AsfrSolidificationRules.SourceOtherKey
                : key;
        }

        private static string ValidateMaterialDefName(string material)
        {
            if (!string.IsNullOrEmpty(material)
                && DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(material) != null)
            {
                return material;
            }

            return AsfrSolidificationRules.DefaultMaterialDefName;
        }

        private void AddEvent(string key, params object[] args)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            if (eventLog == null)
            {
                eventLog = new List<string>();
            }

            StringBuilder builder = new StringBuilder(key);
            for (int i = 0; i < args.Length; i++)
            {
                builder.Append('|');
                builder.Append(Convert.ToString(args[i], CultureInfo.InvariantCulture));
            }

            eventLog.Add(builder.ToString());
            if (eventLog.Count > AsfrSolidificationRules.EventLogLimit)
            {
                eventLog.RemoveRange(0, eventLog.Count - AsfrSolidificationRules.EventLogLimit);
            }
        }

        private static string FormatEventEntry(string entry)
        {
            if (string.IsNullOrEmpty(entry))
            {
                return string.Empty;
            }

            string[] parts = entry.Split('|');
            if (parts.Length == 1)
            {
                return MindExpansionText.T(parts[0]);
            }

            object[] args = new object[parts.Length - 1];
            for (int i = 1; i < parts.Length; i++)
            {
                args[i - 1] = parts[i];
            }

            return MindExpansionText.T(parts[0], args);
        }
    }
}
