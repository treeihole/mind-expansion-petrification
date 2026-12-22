using System;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Humanlike orders keep #35's fixed formula. Animal orders bind the real unspawned
    /// animal's captured BodySize snapshot and the continuous-size formula version.
    /// Missing fields on old saves default to Humanlike/legacy (formulaVersion 0).
    /// </summary>
    public enum AsfrReclamationTargetKind
    {
        Humanlike = 1,
        Animal = 2
    }

    /// <summary>
    /// Everything a single player confirmation binds. This object is written into both the
    /// ordered Job (before any work) and the durable reclamation record (before the kill).
    /// After a reload every field is compared with the live target, crafter and defs.
    /// </summary>
    public sealed class AsfrReclamationOrder : IExposable
    {
        public string orderId = string.Empty;
        public AsfrReclamationKind kind = AsfrReclamationKind.Smelt;
        public int workerPawnId = -1;
        public int statueThingId = -1;
        public int originalPawnId = -1;
        public string statueUid = string.Empty;
        public string originalPawnNameSnapshot = string.Empty;
        public string materialDefName = string.Empty;
        public string stuffDefName = string.Empty;
        public string stationDefName = string.Empty;
        public int stationThingId = -1;
        public int craftingSkill;
        public int outputCount;
        public AsfrReclamationTargetKind targetKind = AsfrReclamationTargetKind.Humanlike;
        public int formulaVersion;
        public float targetBodySizeSnapshot;
        public int bodySizeSnapshotVersion;
        public string bodySizeSnapshotSource = string.Empty;
        public string targetRaceDefNameSnapshot = string.Empty;
        public int issuedTick = -1;
        public int mapUniqueId = -1;
        public IntVec3 workCell = IntVec3.Invalid;

        public bool MatchesWorker(Pawn worker)
        {
            return worker != null && worker.thingIDNumber == workerPawnId;
        }

        public bool MatchesStatue(Thing_AsfrLivingStatue statue)
        {
            if (statue == null
                || statue.thingIDNumber != statueThingId
                || statue.OriginalPawnId != originalPawnId
                || !string.Equals(statue.StatueUid, statueUid, StringComparison.Ordinal)
                || !string.Equals(statue.StoredMaterialDefName, materialDefName, StringComparison.Ordinal))
            {
                return false;
            }

            Pawn inner = statue.InnerPawn;
            if (targetKind == AsfrReclamationTargetKind.Animal)
            {
                return (inner == null || AsfrAnimalRules.IsAnimalSubject(inner))
                    && formulaVersion == AsfrReclamationRules.AnimalFormulaVersion
                    && statue.HasValidBodySizeSnapshot
                    && statue.BodySizeSnapshotIsAnimal
                    && statue.BodySizeSnapshotVersion == bodySizeSnapshotVersion
                    && statue.BodySizeSnapshot == targetBodySizeSnapshot
                    && string.Equals(statue.BodySizeSnapshotSource, bodySizeSnapshotSource, StringComparison.Ordinal)
                    && string.Equals(statue.BodySizeRaceDefNameSnapshot, targetRaceDefNameSnapshot, StringComparison.Ordinal);
            }

            if (targetKind != AsfrReclamationTargetKind.Humanlike)
            {
                return false;
            }

            return inner == null || !AsfrAnimalRules.IsAnimalSubject(inner);
        }

        public bool MatchesStation(Building station)
        {
            return station != null
                && station.thingIDNumber == stationThingId
                && station.def != null
                && string.Equals(station.def.defName, stationDefName, StringComparison.Ordinal);
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref orderId, "MEASFR_ReclamationOrder_OrderId", string.Empty);
            Scribe_Values.Look(ref kind, "MEASFR_ReclamationOrder_Kind", AsfrReclamationKind.Smelt);
            Scribe_Values.Look(ref workerPawnId, "MEASFR_ReclamationOrder_WorkerPawnId", -1);
            Scribe_Values.Look(ref statueThingId, "MEASFR_ReclamationOrder_StatueThingId", -1);
            Scribe_Values.Look(ref originalPawnId, "MEASFR_ReclamationOrder_OriginalPawnId", -1);
            Scribe_Values.Look(ref statueUid, "MEASFR_ReclamationOrder_StatueUid", string.Empty);
            Scribe_Values.Look(ref originalPawnNameSnapshot, "MEASFR_ReclamationOrder_PawnName", string.Empty);
            Scribe_Values.Look(ref materialDefName, "MEASFR_ReclamationOrder_MaterialDef", string.Empty);
            Scribe_Values.Look(ref stuffDefName, "MEASFR_ReclamationOrder_StuffDef", string.Empty);
            Scribe_Values.Look(ref stationDefName, "MEASFR_ReclamationOrder_StationDef", string.Empty);
            Scribe_Values.Look(ref stationThingId, "MEASFR_ReclamationOrder_StationThingId", -1);
            Scribe_Values.Look(ref craftingSkill, "MEASFR_ReclamationOrder_CraftingSkill", 0);
            Scribe_Values.Look(ref outputCount, "MEASFR_ReclamationOrder_OutputCount", 0);
            Scribe_Values.Look(ref targetKind, "MEASFR_ReclamationOrder_TargetKind", AsfrReclamationTargetKind.Humanlike);
            Scribe_Values.Look(ref formulaVersion, "MEASFR_ReclamationOrder_FormulaVersion", 0);
            Scribe_Values.Look(ref targetBodySizeSnapshot, "MEASFR_ReclamationOrder_TargetBodySize", 0f);
            Scribe_Values.Look(ref bodySizeSnapshotVersion, "MEASFR_ReclamationOrder_BodySizeVersion", 0);
            Scribe_Values.Look(ref bodySizeSnapshotSource, "MEASFR_ReclamationOrder_BodySizeSource", string.Empty);
            Scribe_Values.Look(ref targetRaceDefNameSnapshot, "MEASFR_ReclamationOrder_TargetRace", string.Empty);
            Scribe_Values.Look(ref issuedTick, "MEASFR_ReclamationOrder_IssuedTick", -1);
            Scribe_Values.Look(ref mapUniqueId, "MEASFR_ReclamationOrder_MapUniqueId", -1);
            Scribe_Values.Look(ref workCell, "MEASFR_ReclamationOrder_WorkCell", IntVec3.Invalid);
        }
    }

    public enum AsfrReclamationPhase
    {
        None = 0,

        /// <summary>
        /// Persisted before releasing the pawn and calling Pawn.Kill. If this state is
        /// loaded while the original is still alive, it is ALWAYS aborted and never kills.
        /// </summary>
        DeathCommitting = 1,

        /// <summary>The exact original Pawn was verified dead through the vanilla path.</summary>
        DeathCommitted = 2,

        /// <summary>Output quantity was verified on the map; only the final confirm is pending.</summary>
        OutputPlaced = 3,

        /// <summary>Success message emitted and the record kept as a tombstone for this order.</summary>
        Completed = 4,

        /// <summary>Failed before death with the original kept alive and no output.</summary>
        Aborted = 5
    }

    /// <summary>
    /// Durable post-death obligation for one confirmed order. Identity is kept by ids
    /// (plus a Pawn reference only while the death/output cleanup is still pending).
    /// It is never a second copy of the Pawn or the statue.
    /// </summary>
    public sealed class AsfrReclamationRecord : IExposable
    {
        public AsfrReclamationOrder order = new AsfrReclamationOrder();
        public AsfrReclamationPhase phase = AsfrReclamationPhase.None;

        // Live reference used only to inspect the real Dead flag and to locate the corpse
        // produced by this exact death. Cleared after cleanup/completion.
        public Pawn originalPawn;

        public int deathTick = -1;
        public int completedTick = -1;
        public int outputDeliveredCount;
        public int pendingOutputThingId = -1;
        public int pendingOutputCount;
        public int pendingOutputTargetId = -1;
        public int pendingOutputTargetBefore = -1;
        public int blockedOutputTargetId = -1;
        public int outputPlacedTick = -1;
        public int outputThingId = -1;
        public bool shellConsumed;
        public bool corpseConsumed;
        public bool postDeathHookDone;
        public bool postOutputHookDone;
        public string lastOutcome = string.Empty;

        public void ExposeData()
        {
            Scribe_Deep.Look(ref order, "MEASFR_ReclamationRecord_Order");
            Scribe_Values.Look(ref phase, "MEASFR_ReclamationRecord_Phase", AsfrReclamationPhase.None);
            Scribe_References.Look(ref originalPawn, "MEASFR_ReclamationRecord_OriginalPawn", true);
            Scribe_Values.Look(ref deathTick, "MEASFR_ReclamationRecord_DeathTick", -1);
            Scribe_Values.Look(ref completedTick, "MEASFR_ReclamationRecord_CompletedTick", -1);
            Scribe_Values.Look(ref outputDeliveredCount, "MEASFR_ReclamationRecord_OutputDelivered", 0);
            Scribe_Values.Look(ref pendingOutputThingId, "MEASFR_ReclamationRecord_PendingOutputThingId", -1);
            Scribe_Values.Look(ref pendingOutputCount, "MEASFR_ReclamationRecord_PendingOutputCount", 0);
            Scribe_Values.Look(ref pendingOutputTargetId, "MEASFR_ReclamationRecord_PendingOutputTargetId", -1);
            Scribe_Values.Look(ref pendingOutputTargetBefore, "MEASFR_ReclamationRecord_PendingOutputTargetBefore", -1);
            Scribe_Values.Look(ref blockedOutputTargetId, "MEASFR_ReclamationRecord_BlockedOutputTargetId", -1);
            Scribe_Values.Look(ref outputPlacedTick, "MEASFR_ReclamationRecord_OutputPlacedTick", -1);
            Scribe_Values.Look(ref outputThingId, "MEASFR_ReclamationRecord_OutputThingId", -1);
            Scribe_Values.Look(ref shellConsumed, "MEASFR_ReclamationRecord_ShellConsumed", false);
            Scribe_Values.Look(ref corpseConsumed, "MEASFR_ReclamationRecord_CorpseConsumed", false);
            Scribe_Values.Look(ref postDeathHookDone, "MEASFR_ReclamationRecord_PostDeathHookDone", false);
            Scribe_Values.Look(ref postOutputHookDone, "MEASFR_ReclamationRecord_PostOutputHookDone", false);
            Scribe_Values.Look(ref lastOutcome, "MEASFR_ReclamationRecord_LastOutcome", string.Empty);

            if (Scribe.mode == LoadSaveMode.PostLoadInit && order == null)
            {
                order = new AsfrReclamationOrder();
            }
        }
    }
}
