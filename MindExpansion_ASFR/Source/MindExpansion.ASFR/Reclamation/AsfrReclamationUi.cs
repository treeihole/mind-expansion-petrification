using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    public static class AsfrReclamationMessages
    {
        public static void NotifyRejected(string pawnName, string reasonKey)
        {
            string name = string.IsNullOrEmpty(pawnName) ? "?" : pawnName;
            string reason = MindExpansionText.T(string.IsNullOrEmpty(reasonKey)
                ? AsfrReclamationReasons.WorkInterrupted
                : reasonKey);
            Messages.Message(
                MindExpansionText.T("MEASFR_Reclamation_Rejected", name, reason),
                MessageTypeDefOf.RejectInput,
                false);
        }

        public static void NotifySuccess(AsfrReclamationRecord record)
        {
            if (record == null || record.order == null)
            {
                return;
            }

            AsfrReclamationOrder order = record.order;
            ThingDef stuffDef = DefDatabase<ThingDef>.GetNamedSilentFail(order.stuffDefName);
            string stuffLabel = stuffDef != null && !string.IsNullOrEmpty(stuffDef.label)
                ? stuffDef.label.CapitalizeFirst()
                : order.stuffDefName;
            string materialLabel = MindExpansionText.T(
                AsfrSolidificationRules.MaterialLabelKey(order.materialDefName));
            string text = MindExpansionText.T(
                order.kind == AsfrReclamationKind.Smelt
                    ? "MEASFR_Reclamation_Succeeded_Smelt"
                    : "MEASFR_Reclamation_Succeeded_Decompose",
                string.IsNullOrEmpty(order.originalPawnNameSnapshot) ? "?" : order.originalPawnNameSnapshot,
                materialLabel,
                stuffLabel,
                order.outputCount);
            Messages.Message(text, MessageTypeDefOf.PositiveEvent, false);
        }
    }

    /// <summary>
    /// Right-click float menu + vanilla confirmation window. No designation, no automatic
    /// work giver, no group order and no remembered authorization: every confirmation
    /// creates at most one ordinary ordered Job bound to the exact draft shown to the player.
    /// </summary>
    public static class AsfrReclamationUi
    {
        public static IEnumerable<FloatMenuOption> GetFloatMenuOptions(
            Pawn selPawn,
            Thing_AsfrLivingStatue statue)
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            try
            {
                if (selPawn == null || statue == null)
                {
                    return options;
                }

                AsfrReclamationMaterialSpec spec;
                string reasonKey;
                bool hasSpec = AsfrReclamationRules.TryResolveStatueSpec(statue, out spec, out reasonKey);
                AsfrReclamationKind displayKind = hasSpec ? spec.Kind : GuessKindForDisplay(statue);
                string actionLabel = MindExpansionText.T(
                    displayKind == AsfrReclamationKind.Smelt
                        ? "MEASFR_Float_ReclaimStatue_Smelt"
                        : "MEASFR_Float_ReclaimStatue_Decompose",
                    statue.LabelShort ?? string.Empty);

                if (!hasSpec)
                {
                    options.Add(new FloatMenuOption(
                        MindExpansionText.T(
                            "MEASFR_Float_ReclaimStatue_Blocked",
                            statue.LabelShort ?? string.Empty,
                            MindExpansionText.T(reasonKey ?? AsfrReclamationReasons.InvalidMaterial)),
                        null));
                    return options;
                }

                Building station;
                IntVec3 workCell;
                int craftingSkill;
                if (!AsfrReclamationRules.TryValidateForOrder(
                        selPawn,
                        statue,
                        out spec,
                        out station,
                        out workCell,
                        out craftingSkill,
                        out reasonKey))
                {
                    options.Add(new FloatMenuOption(
                        MindExpansionText.T(
                            "MEASFR_Float_ReclaimStatue_Disabled",
                            actionLabel,
                            MindExpansionText.T(reasonKey ?? AsfrReclamationReasons.WorkInterrupted)),
                        null));
                    return options;
                }

                AsfrReclamationMaterialSpec chosenSpec = spec;
                options.Add(new FloatMenuOption(actionLabel, delegate
                {
                    OpenConfirmation(selPawn, statue, chosenSpec);
                }));
            }
            catch (Exception ex)
            {
                // A read-only menu must never break the existing statue interactions.
                Log.Error("[ASFR] Reclamation float menu failed: " + ex.GetType().Name + ": " + ex.Message);
            }

            return options;
        }

        private static AsfrReclamationKind GuessKindForDisplay(Thing_AsfrLivingStatue statue)
        {
            // Display label only. Never used for station or output resolution.
            AsfrMaterialDef material = statue != null
                ? DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(statue.StoredMaterialDefName)
                : null;
            if (material != null && material.surfaceKind == AsfrMaterialSurfaceKind.Stone)
            {
                return AsfrReclamationKind.Decompose;
            }

            return AsfrReclamationKind.Smelt;
        }

        private static void OpenConfirmation(
            Pawn worker,
            Thing_AsfrLivingStatue statue,
            AsfrReclamationMaterialSpec menuSpec)
        {
            try
            {
                AsfrReclamationOrder draft;
                string reasonKey;
                if (!TryCreateOrder(worker, statue, menuSpec, out draft, out reasonKey))
                {
                    AsfrReclamationMessages.NotifyRejected(
                        statue != null ? statue.OriginalPawnNameSnapshot : "?",
                        reasonKey);
                    return;
                }

                string title = MindExpansionText.T(
                    draft.kind == AsfrReclamationKind.Smelt
                        ? "MEASFR_Reclamation_DialogTitle_Smelt"
                        : "MEASFR_Reclamation_DialogTitle_Decompose");
                string text = BuildDialogText(draft, worker, statue);
                bool accepted = false;

                Dialog_MessageBox dialog = Dialog_MessageBox.CreateConfirmation(
                    text,
                    delegate
                    {
                        if (accepted)
                        {
                            return;
                        }

                        string acceptReason;
                        Building station;
                        if (!TryAcceptOrder(draft, worker, statue, out station, out acceptReason))
                        {
                            AsfrReclamationMessages.NotifyRejected(draft.originalPawnNameSnapshot, acceptReason);
                            return;
                        }

                        Job job = JobDriver_ReclaimStatue.CreateJob(draft, statue, station);
                        if (job == null || !worker.jobs.TryTakeOrderedJob(job, JobTag.Misc))
                        {
                            JobDriver_ReclaimStatue.ClearPendingOrder(job);
                            AsfrReclamationMessages.NotifyRejected(
                                draft.originalPawnNameSnapshot,
                                AsfrReclamationReasons.OrderMismatch);
                            return;
                        }

                        accepted = true;
                    },
                    true,
                    title,
                    WindowLayer.Dialog);
                Find.WindowStack.Add(dialog);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Reclamation confirmation window failed: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        public static bool TryCreateOrder(
            Pawn worker,
            Thing_AsfrLivingStatue statue,
            AsfrReclamationMaterialSpec menuSpec,
            out AsfrReclamationOrder order,
            out string reasonKey)
        {
            order = null;
            reasonKey = null;
            if (worker == null || statue == null)
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            AsfrReclamationMaterialSpec spec;
            Building station;
            IntVec3 workCell;
            int craftingSkill;
            AsfrReclamationTargetKind targetKind;
            float targetBodySize;
            if (!AsfrReclamationRules.TryValidateForOrder(
                    worker,
                    statue,
                    out spec,
                    out station,
                    out workCell,
                    out craftingSkill,
                    out targetKind,
                    out targetBodySize,
                    out reasonKey))
            {
                return false;
            }

            if (menuSpec != null
                && !spec.Matches(menuSpec.Kind, menuSpec.StuffDefName, menuSpec.StationDefName))
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            order = new AsfrReclamationOrder
            {
                orderId = Guid.NewGuid().ToString("N"),
                kind = spec.Kind,
                workerPawnId = worker.thingIDNumber,
                statueThingId = statue.thingIDNumber,
                originalPawnId = statue.OriginalPawnId,
                statueUid = statue.StatueUid ?? string.Empty,
                originalPawnNameSnapshot = statue.InnerPawn != null ? statue.InnerPawn.LabelShort : string.Empty,
                materialDefName = statue.StoredMaterialDefName ?? string.Empty,
                stuffDefName = spec.StuffDefName,
                stationDefName = spec.StationDefName,
                stationThingId = station.thingIDNumber,
                craftingSkill = craftingSkill,
                outputCount = AsfrReclamationRules.ComputeReclamationOutputCount(
                    craftingSkill,
                    targetKind,
                    targetBodySize),
                targetKind = targetKind,
                formulaVersion = targetKind == AsfrReclamationTargetKind.Animal
                    ? AsfrReclamationRules.AnimalFormulaVersion
                    : AsfrReclamationRules.CurrentHumanlikeFormulaVersion,
                targetBodySizeSnapshot = targetKind == AsfrReclamationTargetKind.Animal ? targetBodySize : 0f,
                bodySizeSnapshotVersion = targetKind == AsfrReclamationTargetKind.Animal
                    ? statue.BodySizeSnapshotVersion
                    : 0,
                bodySizeSnapshotSource = targetKind == AsfrReclamationTargetKind.Animal
                    ? statue.BodySizeSnapshotSource
                    : string.Empty,
                targetRaceDefNameSnapshot = targetKind == AsfrReclamationTargetKind.Animal
                    && statue.InnerPawn != null
                    && statue.InnerPawn.def != null
                    ? statue.InnerPawn.def.defName
                    : string.Empty,
                issuedTick = AsfrSolidificationRules.CurrentTick,
                mapUniqueId = statue.Map != null ? statue.Map.uniqueID : -1,
                workCell = workCell
            };
            return true;
        }

        public static bool TryAcceptOrder(
            AsfrReclamationOrder order,
            Pawn worker,
            Thing_AsfrLivingStatue statue,
            out Building station,
            out string reasonKey)
        {
            station = null;
            reasonKey = null;
            if (order == null || worker == null || statue == null)
            {
                reasonKey = AsfrReclamationReasons.OrderMismatch;
                return false;
            }

            if (!order.MatchesWorker(worker) || !order.MatchesStatue(statue))
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            AsfrReclamationMaterialSpec spec;
            IntVec3 workCell;
            int craftingSkill;
            AsfrReclamationTargetKind targetKind;
            float targetBodySize;
            if (!AsfrReclamationRules.TryValidateForOrder(
                    worker,
                    statue,
                    out spec,
                    out station,
                    out workCell,
                    out craftingSkill,
                    out targetKind,
                    out targetBodySize,
                    out reasonKey))
            {
                return false;
            }

            if (!spec.Matches(order.kind, order.stuffDefName, order.stationDefName))
            {
                reasonKey = AsfrReclamationReasons.OrderMismatch;
                return false;
            }

            if (order.targetKind != targetKind
                || !AsfrReclamationRules.IsSupportedFormulaVersion(order.targetKind, order.formulaVersion))
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            if (targetKind == AsfrReclamationTargetKind.Animal)
            {
                if (order.targetBodySizeSnapshot != targetBodySize
                    || order.bodySizeSnapshotVersion != statue.BodySizeSnapshotVersion
                    || !string.Equals(
                        order.bodySizeSnapshotSource,
                        statue.BodySizeSnapshotSource,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        order.targetRaceDefNameSnapshot,
                        statue.BodySizeRaceDefNameSnapshot,
                        StringComparison.Ordinal))
                {
                    reasonKey = AsfrReclamationReasons.AnimalSnapshotMismatch;
                    return false;
                }
            }

            if (station.thingIDNumber != order.stationThingId || workCell != order.workCell)
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            if (craftingSkill != order.craftingSkill
                || !AsfrReclamationRules.IsValidReclamationOutput(
                    craftingSkill,
                    targetKind,
                    order.formulaVersion,
                    targetBodySize,
                    order.outputCount))
            {
                reasonKey = AsfrReclamationReasons.StaleConfirmation;
                return false;
            }

            if (statue.Map == null
                || statue.Map.uniqueID != order.mapUniqueId
                || statue.InnerPawn == null
                || statue.InnerPawn.thingIDNumber != order.originalPawnId)
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            return true;
        }

        public static string BuildDialogText(
            AsfrReclamationOrder order,
            Pawn worker,
            Thing_AsfrLivingStatue statue)
        {
            if (order == null)
            {
                return string.Empty;
            }

            Pawn original = statue != null ? statue.InnerPawn : null;
            string name = string.IsNullOrEmpty(order.originalPawnNameSnapshot)
                ? "?"
                : order.originalPawnNameSnapshot;
            int age = original != null && original.ageTracker != null
                ? original.ageTracker.AgeBiologicalYears
                : 0;
            ThingDef stuffDef = DefDatabase<ThingDef>.GetNamedSilentFail(order.stuffDefName);
            ThingDef stationDef = DefDatabase<ThingDef>.GetNamedSilentFail(order.stationDefName);
            string stuffLabel = stuffDef != null && !string.IsNullOrEmpty(stuffDef.label)
                ? stuffDef.label.CapitalizeFirst()
                : order.stuffDefName;
            string stationLabel = stationDef != null && !string.IsNullOrEmpty(stationDef.label)
                ? stationDef.label.CapitalizeFirst()
                : order.stationDefName;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(MindExpansionText.T(
                order.kind == AsfrReclamationKind.Smelt
                    ? "MEASFR_Reclamation_Confirm_Smelt"
                    : "MEASFR_Reclamation_Confirm_Decompose",
                name));
            if (order.targetKind == AsfrReclamationTargetKind.Animal)
            {
                string species = original != null && original.def != null && !string.IsNullOrEmpty(original.def.label)
                    ? original.def.label.CapitalizeFirst()
                    : order.targetRaceDefNameSnapshot;
                sb.AppendLine(MindExpansionText.T(
                    "MEASFR_Reclamation_DialogIdentity_Animal",
                    name,
                    species,
                    order.originalPawnId,
                    order.targetBodySizeSnapshot.ToString("0.###", CultureInfo.InvariantCulture)));
            }
            else
            {
                sb.AppendLine(MindExpansionText.T(
                    "MEASFR_Reclamation_DialogIdentity",
                    name,
                    order.originalPawnId,
                    age));
            }
            sb.AppendLine(MindExpansionText.T(
                "MEASFR_Reclamation_DialogMaterial",
                MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(order.materialDefName))));
            sb.AppendLine(MindExpansionText.T(
                "MEASFR_Reclamation_DialogWorker",
                worker != null ? worker.LabelShort : "?"));
            sb.AppendLine(MindExpansionText.T(
                "MEASFR_Reclamation_DialogProduct",
                stuffLabel,
                order.outputCount));
            sb.Append(MindExpansionText.T(
                "MEASFR_Reclamation_DialogStation",
                stationLabel));
            return sb.ToString().TrimEnd();
        }
    }
}
