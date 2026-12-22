using System;
using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Shared player-facing risk confirmation for every unseal entry (statue gizmo,
    /// statue float menu and right-click antidote). The dialog binds the exact odds the
    /// player saw. Persisted approval lives on the statue; old designations, a reload,
    /// a second doctor or a forced work order cannot silently create one.
    /// </summary>
    internal static class AsfrUnsealRiskRuntime
    {
        internal static Func<float> UnitRollHook { get; set; }
        internal static int RollsDrawnCount { get; private set; }
        internal static int PausedTickCount { get; private set; }
        internal static string LastOutcome { get; private set; } = string.Empty;

        internal static void ResetTestState()
        {
            UnitRollHook = null;
            RollsDrawnCount = 0;
            PausedTickCount = 0;
            LastOutcome = string.Empty;
        }

        internal static float DrawUnitRollOnce()
        {
            RollsDrawnCount++;
            return UnitRollHook != null ? UnitRollHook() : Rand.Value;
        }

        internal static void NotePaused()
        {
            PausedTickCount++;
        }

        internal static void NoteOutcome(string outcome)
        {
            LastOutcome = outcome ?? string.Empty;
        }

        internal static string CurrentChanceText(Thing_AsfrLivingStatue statue)
        {
            return statue == null
                ? "0%"
                : AsfrStatueDurabilityRules.FormatSuccessChance(
                    statue.HitPoints,
                    statue.EffectiveMaxHitPoints);
        }

        internal static string InlineRiskSummary(Thing_AsfrLivingStatue statue)
        {
            if (statue == null)
            {
                return string.Empty;
            }

            if (statue.HitPoints > 0 && statue.HitPoints >= statue.EffectiveMaxHitPoints)
            {
                return MindExpansionText.T("MEASFR_UnsealRisk_InlineFull");
            }

            return MindExpansionText.T(
                "MEASFR_UnsealRisk_InlineDamaged",
                CurrentChanceText(statue));
        }

        internal static string FloatMenuLabel(Thing_AsfrLivingStatue statue)
        {
            if (statue == null)
            {
                return string.Empty;
            }

            string label = statue.LabelShort;
            if (statue.HitPoints > 0 && statue.HitPoints >= statue.EffectiveMaxHitPoints)
            {
                return MindExpansionText.T("MEASFR_Float_UnsealStatueGuaranteed", label);
            }

            return MindExpansionText.T(
                "MEASFR_Float_UnsealStatueRisk",
                label,
                CurrentChanceText(statue));
        }

        internal static void HandleGizmoToggle(Thing_AsfrLivingStatue statue)
        {
            if (statue == null || statue.Destroyed || !statue.Spawned || !statue.HasInnerPawn)
            {
                return;
            }

            if (statue.UnsealDesignated)
            {
                if (statue.NeedsUnsealRiskConfirmation)
                {
                    // The standing designation is paused because damage increased the
                    // risk. Clicking the toggle is an explicit request to review/approve
                    // the new, currently displayed risk; it is not a silent continuation.
                    RequestOrConfirm(statue, delegate
                    {
                        statue.UnsealDesignated = true;
                    });
                }
                else
                {
                    statue.CancelUnsealOrderAndConsent();
                }

                return;
            }

            if (statue.HitPoints > 0 && statue.HitPoints >= statue.EffectiveMaxHitPoints)
            {
                statue.ClearUnsealRiskConsent();
                statue.UnsealDesignated = true;
                return;
            }

            if (statue.HasUsableUnsealRiskConsent)
            {
                statue.UnsealDesignated = true;
                return;
            }

            RequestOrConfirm(statue, delegate
            {
                statue.UnsealDesignated = true;
            });
        }

        /// <summary>
        /// Full shells and already-approved equal-or-lower risk continue immediately.
        /// Damaged shells without a still-covering approval get a modal confirmation.
        /// </summary>
        internal static void RequestOrConfirm(Thing_AsfrLivingStatue statue, Action afterApproved)
        {
            if (statue == null
                || statue.Destroyed
                || !statue.Spawned
                || statue.Map == null
                || !statue.HasInnerPawn
                || statue.InnerPawn == null
                || statue.InnerPawn.Dead)
            {
                return;
            }

            int shownHp = statue.HitPoints;
            int shownMax = statue.EffectiveMaxHitPoints;
            if (shownHp <= 0 || shownMax <= 0)
            {
                return;
            }

            if (shownHp >= shownMax)
            {
                statue.ClearUnsealRiskConsent();
                if (afterApproved != null)
                {
                    afterApproved();
                }

                return;
            }

            if (statue.HasUsableUnsealRiskConsent)
            {
                if (afterApproved != null)
                {
                    afterApproved();
                }

                return;
            }

            string chanceText = AsfrStatueDurabilityRules.FormatSuccessChance(shownHp, shownMax);
            string text = MindExpansionText.T(
                "MEASFR_UnsealRisk_DialogText",
                statue.LabelShort,
                shownHp,
                shownMax,
                chanceText);
            bool decided = false;
            Dialog_MessageBox dialog = Dialog_MessageBox.CreateConfirmation(
                text,
                delegate
                {
                    if (decided
                        || statue.Destroyed
                        || !statue.Spawned
                        || statue.Map == null
                        || !statue.HasInnerPawn)
                    {
                        return;
                    }

                    // Grant uses the displayed risk, not blindly the current lower HP.
                    // Repair during the dialog is safe; new damage beyond what was shown
                    // is rejected and requires the player to review the new figure.
                    if (!statue.GrantUnsealRiskConsent(shownHp, shownMax))
                    {
                        Messages.Message(
                            MindExpansionText.T(
                                statue.NeedsUnsealRiskConfirmation
                                    ? "MEASFR_UnsealRisk_ChangedMessage"
                                    : "MEASFR_Statue_UnsealUnavailable"),
                            statue,
                            MessageTypeDefOf.RejectInput,
                            false);
                        return;
                    }

                    decided = true;
                    if (afterApproved != null)
                    {
                        afterApproved();
                    }
                },
                true,
                MindExpansionText.T("MEASFR_UnsealRisk_DialogTitle"),
                WindowLayer.Dialog);
            Find.WindowStack.Add(dialog);
        }
    }
}
