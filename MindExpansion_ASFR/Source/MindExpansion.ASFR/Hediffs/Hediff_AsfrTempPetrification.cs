using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Temporary, self-decaying stiffness applied by the Petrifying Grenade.
    /// Never writes to MEASFR_Solidification, never seals into a statue, and
    /// coexists with real solidification using max(real, temp) without double-deduction.
    /// </summary>
    public class Hediff_AsfrTempPetrification : HediffWithComps
    {
        private int holdUntilTick;
        private float lastCapacityRefreshSeverity = -1f;
        private HediffStage cachedDynamicStage;
        private PawnCapacityModifier cachedMovingMod;
        private PawnCapacityModifier cachedManipulationMod;
        private PawnCapacityModifier cachedTalkingMod;
        private bool cachedStageNeutral;

        public int HoldUntilTick
        {
            get { return holdUntilTick; }
        }

        public override bool ShouldRemove
        {
            get { return Severity <= AsfrTempPetrificationRules.RemovalThreshold; }
        }

        public override string LabelInBrackets
        {
            get { return AsfrSolidificationRules.Percent(Severity) + "%"; }
        }

        public override HediffStage CurStage
        {
            get
            {
                HediffStage baseStage = base.CurStage;
                if (baseStage == null)
                {
                    return null;
                }

                // When real solidification is also present, Hediff_AsfrSolidification evaluates
                // max(real, temp) directly so capacities and pain are never double-multiplied.
                bool deferToReal = HasActiveRealSolidification();
                EnsureDynamicStage(baseStage);
                if (deferToReal)
                {
                    if (!cachedStageNeutral)
                    {
                        cachedMovingMod.postFactor = 1f;
                        cachedManipulationMod.postFactor = 1f;
                        cachedTalkingMod.postFactor = 1f;
                        cachedDynamicStage.painFactor = 1f;
                        cachedStageNeutral = true;
                    }

                    return cachedDynamicStage;
                }

                cachedStageNeutral = false;
                AsfrV2CurveSample sample = AsfrV2CurveRules.Evaluate(Severity);
                cachedMovingMod.postFactor = sample.MovingFactor;
                cachedManipulationMod.postFactor = sample.ManipulationFactor;
                cachedTalkingMod.postFactor = sample.TalkingFactor;
                cachedDynamicStage.painFactor = sample.PainFactor;
                return cachedDynamicStage;
            }
        }

        public void ApplyGrenadeHit(int nowTick)
        {
            float next = AsfrTempPetrificationRules.ApplyHit(Severity, nowTick, ref holdUntilTick);
            Severity = next;
            NotifyCapacitiesAndRealHediff(true);
        }

        public override void TickInterval(int delta)
        {
            base.TickInterval(delta);
            Pawn owner = pawn;
            if (owner == null || owner.Dead || owner.Destroyed || owner.health == null)
            {
                return;
            }

            if (Thing_AsfrLivingStatue.IsPawnMaterialized(owner)
                || owner.ParentHolder is Thing_AsfrLivingStatue)
            {
                return;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            float next = AsfrTempPetrificationRules.AdvanceDecay(Severity, now, holdUntilTick, delta);
            if (Mathf.Abs(next - Severity) > 0.00001f)
            {
                Severity = next;
            }

            if (Severity <= AsfrTempPetrificationRules.RemovalThreshold)
            {
                Severity = 0f;
                NotifyCapacitiesAndRealHediff(true);
                return;
            }

            if (lastCapacityRefreshSeverity < 0f
                || Mathf.Abs(Severity - lastCapacityRefreshSeverity) >= 0.005f)
            {
                NotifyCapacitiesAndRealHediff(false);
            }
        }

        public override void PostRemoved()
        {
            base.PostRemoved();
            NotifyCapacitiesAndRealHediff(true);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref holdUntilTick, "MEASFR_TempPetrification_HoldUntilTick", 0);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                Severity = Mathf.Clamp(Severity, 0f, AsfrTempPetrificationRules.MaxSeverityCap);
                lastCapacityRefreshSeverity = -1f;
            }
        }

        private bool HasActiveRealSolidification()
        {
            Pawn owner = pawn;
            if (owner == null || owner.health == null || owner.health.hediffSet == null)
            {
                return false;
            }

            Hediff_AsfrSolidification real;
            return AsfrApi.TryGet(owner, out real) && real != null && real.Severity > 0f;
        }

        private void EnsureDynamicStage(HediffStage baseStage)
        {
            if (cachedDynamicStage != null)
            {
                return;
            }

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
        }

        private void NotifyCapacitiesAndRealHediff(bool force)
        {
            lastCapacityRefreshSeverity = Severity;
            Pawn owner = pawn;
            if (owner == null || owner.health == null)
            {
                return;
            }

            if (owner.health.capacities != null)
            {
                owner.health.capacities.Notify_CapacityLevelsDirty();
            }

            owner.health.CheckForStateChange(null, this);

            if (force && owner.Drawer != null && owner.Drawer.renderer != null)
            {
                owner.Drawer.renderer.SetAllGraphicsDirty();
            }
        }
    }
}
