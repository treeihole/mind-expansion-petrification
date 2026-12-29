using System;
using System.Collections.Generic;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Fixed R6 trial values and pure decision rules for the solidification ring.
    /// No RimWorld RNG, global state or Core axis value participates in a consent decision.
    /// </summary>
    public static class AsfrRingRules
    {
        public const string RingDefName = "MEASFR_SolidificationRing";
        public const string RingJobDefName = "MEASFR_UseSolidificationRing";
        public const string RingArtTexturePath = "Things/Building/MEASFR_SolidificationRing";
        public const string PowerCompClassName = "CompPowerTrader";
        public const string RequiredResearchDefName = "AdvancedFabrication";
        public const string RecoveryJoyKindDefName = "Meditative";

        public const int WorkToBuild = 24000;
        public const float BasePowerConsumption = 400f;
        public const int OperationTicks = 600;
        public const int RecoveryDurationTicks = 60000;
        public const float RecoveryJoyAmount = 0.5f;

        // Vanilla Need_Joy.CurCategory: Empty < .01 <= VeryLow < .15 <= Low < .30.
        // A trial is considered only while the person is below Satisfied (.70); the
        // deliberately conservative trial gate below accepts only Low/VeryLow/Empty.
        public const float TrialNeedCeiling = 0.30f;

        public const string WhyAccepts = "MEASFR_Ring_Why_Accepts";
        public const string WhyAlreadySatisfied = "MEASFR_Ring_Why_AlreadySatisfied";
        public const string WhyPrefersOrdinaryJoy = "MEASFR_Ring_Why_PrefersOrdinaryJoy";
        public const string WhyRingNotAcceptable = "MEASFR_Ring_Why_RingNotAcceptable";
        public const string WhyWillingnessProbeFailed = "MEASFR_Ring_Why_WillingnessProbeFailed";

        public const string ReasonNotPlayerColonist = "MEASFR_Ring_Reason_NotPlayerColonist";
        public const string ReasonNotAdult = "MEASFR_Ring_Reason_NotAdult";
        public const string ReasonNotAlive = "MEASFR_Ring_Reason_NotAlive";
        public const string ReasonNotAwake = "MEASFR_Ring_Reason_NotAwake";
        public const string ReasonCannotAct = "MEASFR_Ring_Reason_CannotAct";
        public const string ReasonHostile = "MEASFR_Ring_Reason_Hostile";
        public const string ReasonAlreadySolidifying = "MEASFR_Ring_Reason_AlreadySolidifying";
        public const string ReasonRecovering = "MEASFR_Ring_Reason_Recovering";
        public const string ReasonInMentalState = "MEASFR_Ring_Reason_InMentalState";
        public const string ReasonDrafted = "MEASFR_Ring_Reason_Drafted";
        public const string ReasonCarried = "MEASFR_Ring_Reason_Carried";
        public const string ReasonOffMap = "MEASFR_Ring_Reason_OffMap";
        public const string ReasonNoRing = "MEASFR_Ring_Reason_NoRing";
        public const string ReasonWrongMap = "MEASFR_Ring_Reason_WrongMap";
        public const string ReasonBusy = "MEASFR_Ring_Reason_Busy";
        public const string ReasonCenterOccupied = "MEASFR_Ring_Reason_CenterOccupied";
        public const string ReasonNoWallSupport = "MEASFR_Ring_Reason_NoWallSupport";
        public const string ReasonWrongFacing = "MEASFR_Ring_Reason_WrongFacing";
        public const string ReasonDoorSupport = "MEASFR_Ring_Reason_DoorSupport";
        public const string ReasonOverlapBuilding = "MEASFR_Ring_Reason_OverlapBuilding";
        public const string ReasonNoPower = "MEASFR_Ring_Reason_NoPower";
        public const string ReasonNoGearDropCell = "MEASFR_Ring_Reason_NoGearDropCell";
        public const string ReasonStripForbiddenGear = "MEASFR_Ring_Reason_StripForbiddenGear";
        public const string ReasonStripFailed = "MEASFR_Ring_Reason_StripFailed";
        public const string ReasonNoStatueCell = "MEASFR_Ring_Reason_NoStatueCell";
        public const string ReasonNoWorkCell = "MEASFR_Ring_Reason_NoWorkCell";
        public const string ReasonJobRejected = "MEASFR_Ring_Reason_JobRejected";
        public const string ReasonStaleRequest = "MEASFR_Ring_Reason_StaleRequest";
        public const string ReasonSourceMismatch = "MEASFR_Ring_Reason_SourceMismatch";
        public const string ReasonMaterialInvalid = "MEASFR_Ring_Reason_MaterialInvalid";
        public const string ReasonWithdrawn = "MEASFR_Ring_Reason_Withdrawn";
        public const string ReasonInterrupted = "MEASFR_Ring_Reason_Interrupted";
        public const string ReasonBuildingRemoved = "MEASFR_Ring_Reason_BuildingRemoved";
        public const string ReasonNotEnoughWork = "MEASFR_Ring_Reason_NotEnoughWork";
        public const string ReasonInternalFailure = "MEASFR_Ring_Reason_InternalFailure";

        public const string MessageAccepted = "MEASFR_Ring_Message_Accepted";
        public const string MessageWithdrawn = "MEASFR_Ring_Message_Withdrawn";
        public const string MessageCompleted = "MEASFR_Ring_Message_Completed";
        public const string MessageRecovered = "MEASFR_Ring_Message_Recovered";
        public const string MessageRejected = "MEASFR_Ring_Message_Rejected";
        public const string MessageStillWaitingLanding = "MEASFR_Ring_Message_StillWaitingLanding";
        public const string MessageRecoveryDeferred = "MEASFR_Ring_Message_RecoveryDeferred";

        public const string InspectIdle = "MEASFR_Ring_Inspect_Idle";
        public const string InspectActive = "MEASFR_Ring_Inspect_Active";
        public const string InspectSelected = "MEASFR_Ring_Inspect_Selected";
        public const string InspectPowered = "MEASFR_Ring_Inspect_Powered";
        public const string InspectUnpowered = "MEASFR_Ring_Inspect_Unpowered";
        public const string InspectNoSupport = "MEASFR_Ring_Inspect_NoSupport";
        public const string InspectWithdrawnHint = "MEASFR_Ring_Inspect_WithdrawHint";
        public const string TimeRemainingHours = "MEASFR_Ring_Time_RemainingHours";
        public const string RingLabelKey = "MEASFR_Ring_Label";
        public const string RingDescriptionKey = "MEASFR_Ring_Desc";

        public const string GizmoSelectMaterialLabel = "MEASFR_Ring_Gizmo_SelectMaterial_Label";
        public const string GizmoSelectMaterialDesc = "MEASFR_Ring_Gizmo_SelectMaterial_Desc";
        public const string GizmoRequestLabel = "MEASFR_Ring_Gizmo_Request_Label";
        public const string GizmoRequestDesc = "MEASFR_Ring_Gizmo_Request_Desc";
        public const string GizmoCancelLabel = "MEASFR_Ring_Gizmo_Cancel_Label";
        public const string GizmoCancelDesc = "MEASFR_Ring_Gizmo_Cancel_Desc";
        public const string FloatRequest = "MEASFR_Ring_Float_Request";
        public const string FloatRequestBlocked = "MEASFR_Ring_Float_RequestBlocked";
        public const string FloatCancel = "MEASFR_Ring_Float_Cancel";
        public const string FloatBusyBy = "MEASFR_Ring_Float_BusyBy";
        public const string FloatNoColonists = "MEASFR_Ring_Float_NoColonists";
        public const string MaterialOption = "MEASFR_Ring_Float_MaterialOption";

        public const string DialogTitle = "MEASFR_Ring_Dialog_Title";
        public const string DialogText = "MEASFR_Ring_Dialog_Text";

        public const string RingInspectActive = "MEASFR_Ring_Inspect_ActiveRequest";
        public const string StatueInspectRemaining = "MEASFR_Statue_InspectTimedRemaining";
        public const string StatueInspectWaiting = "MEASFR_Statue_InspectTimedWaitingLanding";

        public const string JobReport = "MEASFR_Job_UseSolidificationRing";

        public static readonly string[] SupportedMaterialDefNames =
        {
            "MEASFR_Marble",
            "MEASFR_Gold",
            "MEASFR_Granite",
            "MEASFR_Limestone",
            "MEASFR_Sandstone",
            "MEASFR_Slate",
            "MEASFR_Steel",
            "MEASFR_Plasteel",
            "MEASFR_Silver",
            "MEASFR_Jade",
            "MEASFR_Uranium"
        };

        /// <summary>
        /// The sixteen build-list entries in display order. Five structural/tech materials are
        /// fixed costs; each catalyst vial is a separate one-count entry and never
        /// substitutes for another material's vial.
        /// </summary>
        public static readonly string[] BuildCostDefNames =
        {
            "Steel",
            "Plasteel",
            "AIPersonaCore",
            "MEASFR_PetrifyingResin",
            "ComponentSpacer",
            "MEASFR_CatalystVial",
            "MEASFR_CatalystVial_Gold",
            "MEASFR_CatalystVial_Granite",
            "MEASFR_CatalystVial_Limestone",
            "MEASFR_CatalystVial_Sandstone",
            "MEASFR_CatalystVial_Slate",
            "MEASFR_CatalystVial_Steel",
            "MEASFR_CatalystVial_Plasteel",
            "MEASFR_CatalystVial_Silver",
            "MEASFR_CatalystVial_Jade",
            "MEASFR_CatalystVial_Uranium"
        };

        public static readonly int[] BuildCostCounts =
        {
            80,
            30,
            1,
            100,
            4,
            1,
            1,
            1,
            1,
            1,
            1,
            1,
            1,
            1,
            1,
            1
        };

        public static bool IsSupportedMaterial(string materialDefName)
        {
            if (string.IsNullOrEmpty(materialDefName))
            {
                return false;
            }

            for (int i = 0; i < SupportedMaterialDefNames.Length; i++)
            {
                if (string.Equals(SupportedMaterialDefNames[i], materialDefName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// R7 38-1R single work accumulator used by production AdvanceWork. It keeps
        /// an already clamped 0..600 value, ignores non-positive deltas, adds a valid
        /// effective delta without integer overflow, and clamps exactly at 600.
        /// Reaching this value is the only work-toil completion signal.
        /// </summary>
        public static int AdvanceEffectiveWork(int workTicksDone, int delta)
        {
            int current = Math.Max(0, Math.Min(OperationTicks, workTicksDone));
            if (delta <= 0 || current >= OperationTicks)
            {
                return current;
            }

            long updated = (long)current + delta;
            return updated >= OperationTicks ? OperationTicks : (int)updated;
        }

        /// <summary>
        /// Pure authorization check for one frozen request. It deliberately has no
        /// "current selected material" parameter: only the material stored in the
        /// request can authorize its work. A withdrawn request is represented by null.
        /// </summary>
        public static bool IsUsableRequest(
            AsfrRingRequest request,
            int carriedSequence,
            int ringThingId,
            Verse.Pawn requester)
        {
            return request != null
                && request.MatchesJob(carriedSequence, ringThingId, requester);
        }

        public static string GetExpectedCatalystDefName(string materialDefName)
        {
            return IsSupportedMaterial(materialDefName)
                ? AsfrSolidificationRules.GetCatalystVialDefName(materialDefName)
                : null;
        }

        public static Dictionary<string, int> ExpectedBuildCostMap()
        {
            Dictionary<string, int> result = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < BuildCostDefNames.Length; i++)
            {
                result[BuildCostDefNames[i]] = BuildCostCounts[i];
            }

            return result;
        }

        /// <summary>
        /// Pure build-list validator used by offline tests and diagnostics. It never
        /// replaces RimWorld's own costList hauling; it proves the exact required map.
        /// Missing or short entries are refused. Extra stock in the warehouse is not a cost.
        /// </summary>
        public static bool TryValidateBuildCosts(
            IReadOnlyDictionary<string, int> delivered,
            out string missingDefName,
            out int shortfall)
        {
            missingDefName = null;
            shortfall = 0;
            if (delivered == null)
            {
                missingDefName = BuildCostDefNames[0];
                shortfall = BuildCostCounts[0];
                return false;
            }

            for (int i = 0; i < BuildCostDefNames.Length; i++)
            {
                string defName = BuildCostDefNames[i];
                int have;
                if (!delivered.TryGetValue(defName, out have) || have < BuildCostCounts[i])
                {
                    missingDefName = defName;
                    shortfall = BuildCostCounts[i] - Math.Max(0, have);
                    return false;
                }
            }

            return true;
        }

        public static AsfrRingConsentDecision EvaluateConsent(AsfrRingConsentInput input)
        {
            AsfrRingConsentDecision result = new AsfrRingConsentDecision();
            if (input.WillingnessProbeFailed)
            {
                // R7 v2: an exception while asking whether an ordinary official
                // joy option exists is NOT evidence that no such option exists.
                // Fail this request closed instead of manufacturing consent.
                result.Accepted = false;
                result.ReasonKey = WhyWillingnessProbeFailed;
                return result;
            }

            if (!input.RingOfferAcceptable)
            {
                result.Accepted = false;
                result.ReasonKey = WhyRingNotAcceptable;
                return result;
            }

            if (float.IsNaN(input.JoyLevel)
                || float.IsInfinity(input.JoyLevel)
                || input.JoyLevel >= TrialNeedCeiling)
            {
                result.Accepted = false;
                result.ReasonKey = WhyAlreadySatisfied;
                return result;
            }

            if (input.HasAcceptableOrdinaryJoy)
            {
                result.Accepted = false;
                result.ReasonKey = WhyPrefersOrdinaryJoy;
                return result;
            }

            result.Accepted = true;
            result.ReasonKey = WhyAccepts;
            return result;
        }

        public static bool TryEvaluateHardEligibility(
            AsfrRingEligibilityInput input,
            out string reasonKey)
        {
            reasonKey = null;
            if (!input.IsPlayerColonist)
            {
                reasonKey = ReasonNotPlayerColonist;
                return false;
            }

            if (!input.IsAlive)
            {
                reasonKey = ReasonNotAlive;
                return false;
            }

            if (!input.IsAdult)
            {
                reasonKey = ReasonNotAdult;
                return false;
            }

            if (!input.IsAwake)
            {
                reasonKey = ReasonNotAwake;
                return false;
            }

            if (input.IsRecovering)
            {
                reasonKey = ReasonRecovering;
                return false;
            }

            if (input.HasSolidification)
            {
                reasonKey = ReasonAlreadySolidifying;
                return false;
            }

            if (input.IsHostile)
            {
                reasonKey = ReasonHostile;
                return false;
            }

            if (input.InMentalState)
            {
                reasonKey = ReasonInMentalState;
                return false;
            }

            if (input.IsDrafted)
            {
                reasonKey = ReasonDrafted;
                return false;
            }

            if (input.IsCarried)
            {
                reasonKey = ReasonCarried;
                return false;
            }

            if (!input.IsOnMap)
            {
                reasonKey = ReasonOffMap;
                return false;
            }

            if (input.IsDowned || !input.CanMove || !input.CanManipulate)
            {
                reasonKey = ReasonCannotAct;
                return false;
            }

            return true;
        }

        public static string FormatRemaining(int nowTick, int dueTick)
        {
            long remaining = (long)dueTick - nowTick;
            if (remaining <= 0)
            {
                return null;
            }

            int hours = (int)Math.Ceiling(remaining / (double)AsfrSolidificationRules.TicksPerHour);
            return MindExpansionText.T(TimeRemainingHours, hours);
        }
    }

    public struct AsfrRingConsentInput
    {
        public float JoyLevel;
        public bool HasAcceptableOrdinaryJoy;
        public bool RingOfferAcceptable;
        public bool WillingnessProbeFailed;
    }

    public struct AsfrRingConsentDecision
    {
        public bool Accepted;
        public string ReasonKey;
    }

    public struct AsfrRingEligibilityInput
    {
        public bool IsPlayerColonist;
        public bool IsAlive;
        public bool IsAdult;
        public bool IsAwake;
        public bool IsRecovering;
        public bool HasSolidification;
        public bool IsHostile;
        public bool InMentalState;
        public bool IsDrafted;
        public bool IsCarried;
        public bool IsOnMap;
        public bool IsDowned;
        public bool CanMove;
        public bool CanManipulate;
    }

    public struct AsfrRingPlacementInput
    {
        // R7 v2 aggregates every cell of the real 2x2 footprint. All predicates are
        // evaluated by the runtime probe over GenAdj.OccupiedRect (four rotations).
        public bool AllFootprintCellsInBounds;
        public bool AllFootprintCellsWalkable;
        public bool AllFootprintCellsUnfogged;
        public bool AnyFootprintCellOccupied;
        // Number (0..2) of valid supporting walls in the two outer cells on the
        // Rot4-selected support side. Doors are reported separately and never count.
        public int SupportValidWallCount;
        public bool SupportSideHasDoor;
        public bool AnyOtherSideHasValidWall;
    }

    public static class AsfrRingPlacementRules
    {
        public static bool TryEvaluate(AsfrRingPlacementInput input, out string reasonKey)
        {
            reasonKey = null;
            if (!input.AllFootprintCellsInBounds)
            {
                reasonKey = AsfrRingRules.ReasonWrongMap;
                return false;
            }

            if (input.AnyFootprintCellOccupied)
            {
                reasonKey = AsfrRingRules.ReasonOverlapBuilding;
                return false;
            }

            if (!input.AllFootprintCellsWalkable || !input.AllFootprintCellsUnfogged)
            {
                reasonKey = AsfrRingRules.ReasonNoStatueCell;
                return false;
            }

            // R7 v2: either (or both) of the two support-side outer cells may hold
            // a valid wall. Removing one of two walls still leaves a usable ring.
            if (input.SupportValidWallCount > 0)
            {
                return true;
            }

            if (input.SupportSideHasDoor)
            {
                reasonKey = AsfrRingRules.ReasonDoorSupport;
                return false;
            }

            reasonKey = input.AnyOtherSideHasValidWall
                ? AsfrRingRules.ReasonWrongFacing
                : AsfrRingRules.ReasonNoWallSupport;
            return false;
        }
    }
}
