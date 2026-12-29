using System;
using System.Collections.Generic;
using LudeonTK;
using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    public static class AsfrDebugActions
    {
        [DebugActionYielder]
        public static IEnumerable<DebugActionNode> GetNodes()
        {
            string category = MindExpansionText.T("MEASFR_DebugCategory");
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Marble"),
                category,
                delegate { SetMaterial("MEASFR_Marble"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Gold"),
                category,
                delegate { SetMaterial("MEASFR_Gold"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Granite"),
                category,
                delegate { SetMaterial("MEASFR_Granite"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Limestone"),
                category,
                delegate { SetMaterial("MEASFR_Limestone"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Sandstone"),
                category,
                delegate { SetMaterial("MEASFR_Sandstone"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Slate"),
                category,
                delegate { SetMaterial("MEASFR_Slate"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Steel"),
                category,
                delegate { SetMaterial("MEASFR_Steel"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Plasteel"),
                category,
                delegate { SetMaterial("MEASFR_Plasteel"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Silver"),
                category,
                delegate { SetMaterial("MEASFR_Silver"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Jade"),
                category,
                delegate { SetMaterial("MEASFR_Jade"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Uranium"),
                category,
                delegate { SetMaterial("MEASFR_Uranium"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Obsidian"),
                category,
                delegate { SetMaterial("MEASFR_Obsidian"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Material_Ice"),
                category,
                delegate { SetMaterial("MEASFR_Ice"); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Set25"),
                category,
                delegate { SetSeverity(0.25f); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Set60"),
                category,
                delegate { SetSeverity(0.60f); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Set100"),
                category,
                delegate { SetSeverity(1.00f); });
            yield return MakeNode(
                MindExpansionText.T("MEASFR_Debug_Remove"),
                category,
                Remove);
        }

        private static DebugActionNode MakeNode(string label, string category, Action action)
        {
            DebugActionNode node = new DebugActionNode(label, DebugActionType.Action, action, null);
            node.category = category;
            node.displayPriority = 0;
            return node;
        }

        private static void SetMaterial(string materialDefName)
        {
            Pawn pawn = SelectedPawn();
            if (pawn == null)
            {
                return;
            }

            float severity = 0.25f;
            Hediff_AsfrSolidification existing;
            if (AsfrApi.TryGet(pawn, out existing))
            {
                severity = existing.Severity;
            }

            AsfrApi.Apply(
                pawn,
                materialDefName,
                severity,
                AsfrSolidificationRules.SourceDebugKey,
                true);
        }

        private static void SetSeverity(float severity)
        {
            Pawn pawn = SelectedPawn();
            if (pawn == null)
            {
                return;
            }

            string material = AsfrSolidificationRules.DefaultMaterialDefName;
            Hediff_AsfrSolidification existing;
            if (AsfrApi.TryGet(pawn, out existing))
            {
                material = existing.MaterialDefName;
            }

            AsfrApi.Apply(
                pawn,
                material,
                severity,
                AsfrSolidificationRules.SourceDebugKey,
                true);
        }

        private static void Remove()
        {
            Pawn pawn = SelectedPawn();
            if (pawn == null)
            {
                return;
            }

            AsfrApi.Remove(pawn);
        }

        private static Pawn SelectedPawn()
        {
            Pawn pawn = Find.Selector != null ? Find.Selector.SingleSelectedThing as Pawn : null;
            if (pawn == null || !MindExpansionEligibility.IsEligibleAdult(pawn))
            {
                Messages.Message(
                    MindExpansionText.T("MEASFR_Debug_Select"),
                    MessageTypeDefOf.RejectInput,
                    false);
                return null;
            }

            return pawn;
        }
    }
}
