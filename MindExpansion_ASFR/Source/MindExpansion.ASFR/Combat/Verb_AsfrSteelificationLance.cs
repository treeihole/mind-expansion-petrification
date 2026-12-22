using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Single-use, manually aimed 38-3A steelification lance. This verb deliberately
    /// derives from Verb_CastTargetEffect directly and NEVER calls its TryCastShot:
    /// vanilla DoEffectOn has no success result and its UsedOnce runs unconditionally.
    /// Instead every preview/selection/warm-up path uses the shared ASFR admission
    /// rule, the final shot calls the synchronous transaction service, and the
    /// equipment is spent exactly once only after the service confirms that the
    /// original target Pawn is the sole InnerPawn of the unique steel statue.
    /// </summary>
    public class Verb_AsfrSteelificationLance : Verb_CastTargetEffect
    {
        private bool castInProgress;

        public override bool CanHitTarget(LocalTargetInfo targ)
        {
            string reasonKey;
            if (!IsEligibleTarget(targ, out reasonKey))
            {
                return false;
            }

            return base.CanHitTarget(targ);
        }

        public override bool CanHitTargetFrom(IntVec3 root, LocalTargetInfo targ)
        {
            string reasonKey;
            if (!IsEligibleTarget(targ, out reasonKey))
            {
                return false;
            }

            return base.CanHitTargetFrom(root, targ);
        }

        public override bool ValidateTarget(LocalTargetInfo target, bool showMessages)
        {
            string reasonKey;
            if (!IsEligibleTarget(target, out reasonKey))
            {
                return false;
            }

            // Keep all vanilla targeting protections (quest extra-faction checks,
            // ideoligion animal rules, reloadable/queued-job checks, etc.).
            return base.ValidateTarget(target, showMessages);
        }

        public override void OnGUI(LocalTargetInfo target)
        {
            string reasonKey;
            if (!IsEligibleTarget(target, out reasonKey))
            {
                GenUI.DrawMouseAttachment(TexCommand.CannotShoot);
                if (!string.IsNullOrEmpty(reasonKey))
                {
                    Widgets.MouseAttachedLabel(
                        GenText.CapitalizeFirst(MindExpansionText.T(reasonKey)),
                        0f,
                        -20f,
                        (Color?)null);
                }

                return;
            }

            base.OnGUI(target);
        }

        /// <summary>
        /// Preview, selection, warm-up ticking and final shot all call this exact
        /// method. ASFR admission is checked first; vanilla targeting parameters are
        /// then applied so the cursor cannot advertise a target vanilla rejects.
        /// </summary>
        private bool IsEligibleTarget(LocalTargetInfo target, out string reasonKey)
        {
            Pawn caster = CasterPawn;
            if (!AsfrSteelificationLanceRules.TryEvaluateLiveTarget(caster, target, out reasonKey))
            {
                return false;
            }

            if (caster == null || caster.Map == null || verbProps == null)
            {
                reasonKey = AsfrSteelificationLanceRules.ReasonInvalidCaster;
                return false;
            }

            CompApparelReloadable reloadable = ReloadableCompSource;
            if (reloadable == null || reloadable.RemainingCharges <= 0)
            {
                reasonKey = AsfrSteelificationLanceRules.ReasonNoCharge;
                return false;
            }

            // An interrupted/stripped belt leaves the old Verb object alive for
            // Stance_Warmup's tick. It must no longer be able to commit after the
            // original Apparel has left the caster's worn set.
            Apparel wornEquipment = EquipmentSource as Apparel;
            if (wornEquipment == null
                || caster.apparel == null
                || !caster.apparel.Wearing(wornEquipment))
            {
                reasonKey = AsfrSteelificationLanceRules.ReasonInvalidCaster;
                return false;
            }

            if (verbProps.targetParams != null
                && !verbProps.targetParams.CanTarget(target.ToTargetInfo(caster.Map), null))
            {
                reasonKey = AsfrSteelificationLanceRules.ReasonInvalidTarget;
                return false;
            }

            return true;
        }

        protected override bool TryCastShot()
        {
            if (castInProgress)
            {
                return false;
            }

            Pawn caster = CasterPawn;
            ThingWithComps equipment = EquipmentSource;
            LocalTargetInfo targetInfo = currentTarget;
            Pawn target = targetInfo.Pawn;
            string reasonKey = AsfrSteelificationLanceRules.ReasonInvalidTarget;

            if (caster == null || equipment == null || equipment.Destroyed)
            {
                return false;
            }

            if (!IsEligibleTarget(targetInfo, out reasonKey)
                || !ValidateTarget(targetInfo, true)
                || !CanHitTarget(targetInfo))
            {
                NotifyRejected(caster, target, reasonKey);
                return false;
            }

            CompApparelReloadable reloadable = ReloadableCompSource;
            if (reloadable == null || reloadable.RemainingCharges <= 0)
            {
                NotifyRejected(caster, target, AsfrSteelificationLanceRules.ReasonNoCharge);
                return false;
            }

            castInProgress = true;
            try
            {
                Thing_AsfrLivingStatue statue;
                bool committed;
                try
                {
                    committed = AsfrSteelificationLanceService.TryExecute(
                        caster,
                        target,
                        equipment,
                        out statue);
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Steelification lance service threw unexpectedly: "
                        + ex.GetType().Name + ": " + ex.Message);
                    committed = false;
                    statue = null;
                }

                if (!committed)
                {
                    string serviceReason = AsfrSteelificationLanceDiagnostics.LastReasonKey;
                    NotifyRejected(
                        caster,
                        target,
                        string.IsNullOrEmpty(serviceReason) ? reasonKey : serviceReason);
                    return false;
                }

                // The original Pawn is now the sole InnerPawn of this statue.
                // Capture vanilla post-effect components before the equipment is
                // consumed/destroyed, then spend this exact equipment once.
                List<CompTargetEffect> postEffects = new List<CompTargetEffect>();
                if (equipment != null)
                {
                    foreach (CompTargetEffect effect in equipment.GetComps<CompTargetEffect>())
                    {
                        if (effect != null)
                        {
                            postEffects.Add(effect);
                        }
                    }
                }

                ConsumeSpentEquipment(equipment);
                RunPostCommitEffects(postEffects, caster, target);
                NotifyHit(caster, target, statue);
                return true;
            }
            catch (Exception ex)
            {
                // From this point the statue already owns the original Pawn and the
                // equipment has been spent. Never turn a reporting fault into a
                // retryable cast that could create a second statue or consume twice.
                Log.Error("[ASFR] Steelification lance post-commit handling threw: "
                    + ex.GetType().Name + ": " + ex.Message);
                return true;
            }
            finally
            {
                castInProgress = false;
            }
        }

        /// <summary>
        /// The unique consumption point. Called once, only after TryExecute returned
        /// true. Vanilla charge bookkeeping runs first; the original ThingWithComps
        /// is additionally destroyed if any corrupt/legacy state left it alive.
        /// </summary>
        private static void ConsumeSpentEquipment(ThingWithComps equipment)
        {
            if (equipment == null)
            {
                return;
            }

            try
            {
                if (!equipment.Destroyed)
                {
                    CompApparelReloadable reloadable = equipment.TryGetComp<CompApparelReloadable>();
                    if (reloadable != null)
                    {
                        reloadable.UsedOnce();
                    }

                    if (!equipment.Destroyed)
                    {
                        equipment.Destroy(DestroyMode.Vanish);
                    }

                    AsfrSteelificationLanceDiagnostics.LastChargeConsumedCount++;
                }
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Steelification lance equipment consumption threw: "
                    + ex.GetType().Name + ": " + ex.Message);
                try
                {
                    if (!equipment.Destroyed)
                    {
                        equipment.Destroy(DestroyMode.Vanish);
                        AsfrSteelificationLanceDiagnostics.LastChargeConsumedCount++;
                    }
                }
                catch (Exception inner)
                {
                    Log.Error("[ASFR] Steelification lance fallback destruction threw: "
                        + inner.GetType().Name + ": " + inner.Message);
                }
            }
        }

        private static void RunPostCommitEffects(
            List<CompTargetEffect> effects,
            Pawn caster,
            Thing target)
        {
            if (effects == null)
            {
                return;
            }

            for (int i = 0; i < effects.Count; i++)
            {
                try
                {
                    // The only CompTargetEffect on this def is the vanilla
                    // GoodwillImpact(-200). It applies its normal non-hostile
                    // faction message/letter and history event exactly once.
                    effects[i].DoEffectOn(caster, target);
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Steelification lance post-effect threw: "
                        + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        private static void NotifyHit(
            Pawn caster,
            Pawn target,
            Thing_AsfrLivingStatue statue)
        {
            try
            {
                string text = MindExpansionText.T(
                    AsfrSteelificationLanceRules.MessageHit,
                    caster != null ? (caster.LabelShort ?? "?") : "?",
                    target != null ? (target.LabelShort ?? "?") : "?");
                if (statue != null && statue.Spawned)
                {
                    Messages.Message(text, statue, MessageTypeDefOf.PositiveEvent, false);
                }
                else
                {
                    Messages.Message(text, MessageTypeDefOf.NeutralEvent, false);
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR] Steelification lance hit message failed: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void NotifyRejected(Pawn caster, Pawn target, string reasonKey)
        {
            if (string.IsNullOrEmpty(reasonKey))
            {
                return;
            }

            try
            {
                string text = MindExpansionText.T(
                    AsfrSteelificationLanceRules.MessageRejected,
                    caster != null ? (caster.LabelShort ?? "?") : "?",
                    target != null ? (target.LabelShort ?? "?") : "?",
                    MindExpansionText.T(reasonKey));
                Messages.Message(text, MessageTypeDefOf.RejectInput, false);
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR] Steelification lance rejection message failed: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
