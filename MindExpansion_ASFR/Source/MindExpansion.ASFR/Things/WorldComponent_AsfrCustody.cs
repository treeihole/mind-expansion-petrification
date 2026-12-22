using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace MindExpansion.ASFR
{
    public enum AsfrCustodyState
    {
        OnMap = 0,
        InOffMapCustody = 1,
        Returned = 2
    }

    /// <summary>
    /// Metadata-only custody ledger record referencing a living statue by stable StatueUid
    /// and original Pawn ID. NEVER deep-stores a second Pawn or a second statue copy.
    /// </summary>
    public sealed class AsfrCustodyRecord : IExposable
    {
        public string statueUid = string.Empty;
        public int originalPawnId = -1;
        public string pawnLabelSnapshot = string.Empty;
        public string materialDefName = AsfrSolidificationRules.DefaultMaterialDefName;
        public AsfrCustodyState state = AsfrCustodyState.OnMap;
        public string destinationTag = string.Empty;
        public int originMapUniqueId = -1;
        public IntVec3 originCell = IntVec3.Invalid;
        public int departedTick;
        public int returnedTick;
        public List<string> handoffLog = new List<string>();

        public void ExposeData()
        {
            Scribe_Values.Look(ref statueUid, "statueUid", string.Empty);
            Scribe_Values.Look(ref originalPawnId, "originalPawnId", -1);
            Scribe_Values.Look(ref pawnLabelSnapshot, "pawnLabelSnapshot", string.Empty);
            Scribe_Values.Look(ref materialDefName, "materialDefName", AsfrSolidificationRules.DefaultMaterialDefName);
            Scribe_Values.Look(ref state, "state", AsfrCustodyState.OnMap);
            Scribe_Values.Look(ref destinationTag, "destinationTag", string.Empty);
            Scribe_Values.Look(ref originMapUniqueId, "originMapUniqueId", -1);
            Scribe_Values.Look(ref originCell, "originCell", IntVec3.Invalid);
            Scribe_Values.Look(ref departedTick, "departedTick", 0);
            Scribe_Values.Look(ref returnedTick, "returnedTick", 0);
            Scribe_Collections.Look(ref handoffLog, "handoffLog", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && handoffLog == null)
            {
                handoffLog = new List<string>();
            }
        }
    }

    /// <summary>
    /// Persistent world-level reversible off-map custody container (IThingHolder) and
    /// metadata-only ledger for Thing_AsfrLivingStatue.
    /// Guarantees single ownership across map departure, save/exit/reload, WorldPawnGC,
    /// temporary WorldObject destruction, destination map loss fallback, transport
    /// interruption rollback, and duplicate-return prevention.
    /// Does NOT enable permanent selling, faction transfer, Pawn destruction, or gear stripping.
    /// </summary>
    public class WorldComponent_AsfrCustody : WorldComponent, IThingHolder
    {
        private ThingOwner<Thing> custodyContainer;
        private List<AsfrCustodyRecord> ledger = new List<AsfrCustodyRecord>();

        /// <summary>
        /// Optional failure-injection hook for simulating mid-transit interruption in isolated QA.
        /// Always null during normal play.
        /// </summary>
        internal static Func<Thing_AsfrLivingStatue, string, bool> TransitGateHook { get; set; }

        public WorldComponent_AsfrCustody(World world)
            : base(world)
        {
            custodyContainer = new ThingOwner<Thing>(this, false, LookMode.Deep);
            custodyContainer.dontTickContents = true;
        }

        public static WorldComponent_AsfrCustody Current
        {
            get
            {
                return Find.World != null
                    ? Find.World.GetComponent<WorldComponent_AsfrCustody>()
                    : null;
            }
        }

        public IThingHolder ParentHolder
        {
            get { return null; }
        }

        public ThingOwner GetDirectlyHeldThings()
        {
            return custodyContainer;
        }

        public void GetChildHolders(List<IThingHolder> outChildren)
        {
            ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings());
        }

        public int OffMapStatueCount
        {
            get { return custodyContainer != null ? custodyContainer.Count : 0; }
        }

        public IReadOnlyList<AsfrCustodyRecord> Ledger
        {
            get { return ledger; }
        }

        public bool IsInOffMapCustody(string statueUid)
        {
            return FindHeldStatue(statueUid) != null;
        }

        public bool ContainsPawn(Pawn pawn)
        {
            if (pawn == null || custodyContainer == null)
            {
                return false;
            }

            for (int i = 0; i < custodyContainer.Count; i++)
            {
                Thing_AsfrLivingStatue st = custodyContainer[i] as Thing_AsfrLivingStatue;
                if (st != null && st.InnerPawn == pawn)
                {
                    return true;
                }
            }

            return false;
        }

        public Thing_AsfrLivingStatue FindHeldStatue(string statueUid)
        {
            if (string.IsNullOrEmpty(statueUid) || custodyContainer == null)
            {
                return null;
            }

            for (int i = 0; i < custodyContainer.Count; i++)
            {
                Thing_AsfrLivingStatue st = custodyContainer[i] as Thing_AsfrLivingStatue;
                if (st != null && string.Equals(st.StatueUid, statueUid, StringComparison.Ordinal))
                {
                    return st;
                }
            }

            return null;
        }

        public AsfrCustodyRecord GetRecord(string statueUid)
        {
            if (string.IsNullOrEmpty(statueUid) || ledger == null)
            {
                return null;
            }

            for (int i = 0; i < ledger.Count; i++)
            {
                AsfrCustodyRecord rec = ledger[i];
                if (rec != null && string.Equals(rec.statueUid, statueUid, StringComparison.Ordinal))
                {
                    return rec;
                }
            }

            return null;
        }

        /// <summary>
        /// Atomically moves an existing Thing_AsfrLivingStatue from a map (or carrier) into
        /// persistent off-map custody. Rolls back completely on transit interruption.
        /// </summary>
        public bool TryDepartToOffMapCustody(
            Thing_AsfrLivingStatue statue,
            string destinationTag,
            out string failReason)
        {
            failReason = string.Empty;
            if (statue == null || statue.Destroyed || !statue.HasInnerPawn || string.IsNullOrEmpty(statue.StatueUid))
            {
                failReason = "InvalidStatue";
                return false;
            }

            if (custodyContainer == null)
            {
                failReason = "CustodyUnavailable";
                return false;
            }

            if (custodyContainer.Contains(statue) || FindHeldStatue(statue.StatueUid) != null)
            {
                failReason = "AlreadyInCustody";
                return false;
            }

            string dest = string.IsNullOrEmpty(destinationTag) ? "OffMapCustodyVault" : destinationTag;

            // Transport-interruption check BEFORE mutating map or ledger state!
            if (TransitGateHook != null && !TransitGateHook(statue, dest))
            {
                failReason = "TransitInterrupted";
                return false;
            }

            Map originMap = statue.MapHeld;
            IntVec3 originCell = statue.PositionHeld;
            int originMapId = originMap != null ? originMap.uniqueID : -1;
            bool wasSpawned = statue.Spawned;
            Rot4 prevRot = statue.Rotation;

            bool transferred;
            if (statue.Spawned)
            {
                statue.DeSpawn(DestroyMode.Vanish);
                transferred = custodyContainer.TryAdd(statue, false);
            }
            else if (statue.holdingOwner != null)
            {
                transferred = statue.holdingOwner.TryTransferToContainer(statue, custodyContainer, 1, false) == 1;
            }
            else
            {
                transferred = custodyContainer.TryAdd(statue, false);
            }

            if (!transferred || !custodyContainer.Contains(statue) || statue.ParentHolder != this)
            {
                // Rollback to map if container transfer failed
                if (wasSpawned && originMap != null && originCell.InBounds(originMap) && !statue.Spawned)
                {
                    Thing _;
                    GenPlace.TryPlaceThing(statue, originCell, originMap, ThingPlaceMode.Near, out _);
                    statue.Rotation = prevRot;
                }

                failReason = "TransferFailed";
                return false;
            }

            custodyContainer.dontTickContents = true;

            // Enforce sole ownership: inner Pawn must NOT also sit in WorldPawns.
            Pawn inner = statue.InnerPawn;
            if (inner != null && Find.WorldPawns != null && Find.WorldPawns.Contains(inner))
            {
                Find.WorldPawns.RemovePawn(inner);
            }

            int now = AsfrSolidificationRules.CurrentTick;
            AsfrCustodyRecord rec = GetOrCreateRecord(statue);
            rec.state = AsfrCustodyState.InOffMapCustody;
            rec.destinationTag = dest;
            rec.originMapUniqueId = originMapId;
            rec.originCell = originCell;
            rec.departedTick = now;
            rec.handoffLog.Add("T" + now + ":DEPART->" + dest + " (fromMap=" + originMapId + ")");

            statue.RecordObjectiveEvent("MEASFR_StatueEvt_OffMapDepart", "Custody", dest, "Map#" + originMapId);

            if (originMap != null && originMap.wealthWatcher != null)
            {
                originMap.wealthWatcher.ForceRecount();
            }

            if (Find.ColonistBar != null)
            {
                Find.ColonistBar.MarkColonistsDirty();
            }

            return true;
        }

        /// <summary>
        /// Atomically returns the exact single held statue from off-map custody back to a valid map.
        /// Safely handles destination map loss (automatic fallback to active player home map)
        /// and rejects duplicate returns without cloning.
        /// </summary>
        public bool TryReturnFromOffMapCustody(
            string statueUid,
            Map preferredMap,
            IntVec3 preferredCell,
            out Thing_AsfrLivingStatue returnedStatue,
            out string failReason)
        {
            returnedStatue = null;
            failReason = string.Empty;

            Thing_AsfrLivingStatue statue = FindHeldStatue(statueUid);
            if (statue == null)
            {
                failReason = "AlreadyReturnedOrNotFound";
                return false;
            }

            if (!statue.HasInnerPawn)
            {
                failReason = "MissingInnerPawn";
                return false;
            }

            bool usedFallbackMap = false;
            Map targetMap = preferredMap;
            if (targetMap == null || Find.Maps == null || !Find.Maps.Contains(targetMap))
            {
                targetMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                usedFallbackMap = true;
            }

            if (targetMap == null)
            {
                // Preserve intact inside persistent custody if no destination map exists!
                failReason = "NoValidDestinationMap";
                return false;
            }

            IntVec3 dropCell;
            if (!TryFindReturnCell(targetMap, usedFallbackMap ? targetMap.Center : preferredCell, out dropCell))
            {
                failReason = "NoValidDropCell";
                return false;
            }

            Thing dropped;
            if (!custodyContainer.TryDrop(statue, dropCell, targetMap, ThingPlaceMode.Near, out dropped)
                || dropped != statue
                || !statue.Spawned
                || custodyContainer.Contains(statue))
            {
                failReason = "DropFailed";
                return false;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            AsfrCustodyRecord rec = GetOrCreateRecord(statue);
            rec.state = AsfrCustodyState.Returned;
            rec.returnedTick = now;
            string destNote = usedFallbackMap
                ? ("FallbackMap#" + targetMap.uniqueID)
                : ("Map#" + targetMap.uniqueID);
            rec.handoffLog.Add("T" + now + ":RETURN->" + destNote + "@" + statue.Position);

            statue.RecordObjectiveEvent("MEASFR_StatueEvt_OffMapReturn", "Custody", destNote, statue.Position.ToString());

            // A fresh statue that went off-map while its gear ledger was still Pending gets another
            // chance once it is really spawned on a map again. Legacy (NotApplicable) and already
            // Completed statues are no-ops: returning from custody never releases gear twice.
            try
            {
                statue.NotifyMaterializationPlacedOnMap();
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Gear release after off-map custody return failed for " + statue.StatueUid
                    + " (kept Pending for retry): " + ex.GetType().Name + ": " + ex.Message);
            }

            if (targetMap.wealthWatcher != null)
            {
                targetMap.wealthWatcher.ForceRecount();
            }

            if (Find.ColonistBar != null)
            {
                Find.ColonistBar.MarkColonistsDirty();
            }

            returnedStatue = statue;
            return true;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref custodyContainer, "MEASFR_OffMapCustodyContainer", this);
            Scribe_Collections.Look(ref ledger, "MEASFR_OffMapCustodyLedger", LookMode.Deep);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (custodyContainer == null)
                {
                    custodyContainer = new ThingOwner<Thing>(this, false, LookMode.Deep);
                }

                custodyContainer.dontTickContents = true;

                if (ledger == null)
                {
                    ledger = new List<AsfrCustodyRecord>();
                }
            }
        }

        private AsfrCustodyRecord GetOrCreateRecord(Thing_AsfrLivingStatue statue)
        {
            AsfrCustodyRecord rec = GetRecord(statue.StatueUid);
            if (rec == null)
            {
                rec = new AsfrCustodyRecord
                {
                    statueUid = statue.StatueUid,
                    originalPawnId = statue.OriginalPawnId,
                    pawnLabelSnapshot = statue.OriginalPawnNameSnapshot,
                    materialDefName = statue.MaterialDefName
                };
                ledger.Add(rec);
            }

            return rec;
        }

        private static bool TryFindReturnCell(Map map, IntVec3 preferred, out IntVec3 cell)
        {
            cell = IntVec3.Invalid;
            if (map == null)
            {
                return false;
            }

            IntVec3 origin = preferred.InBounds(map) ? preferred : map.Center;
            if (origin.Walkable(map) && !origin.Fogged(map) && origin.GetEdifice(map) == null)
            {
                cell = origin;
                return true;
            }

            if (CellFinder.TryFindRandomCellNear(
                origin,
                map,
                18,
                c => c.InBounds(map) && c.Walkable(map) && !c.Fogged(map) && c.GetEdifice(map) == null,
                out cell))
            {
                return true;
            }

            return CellFinder.TryFindRandomCellNear(
                map.Center,
                map,
                30,
                c => c.InBounds(map) && c.Walkable(map) && !c.Fogged(map) && c.GetEdifice(map) == null,
                out cell);
        }
    }
}
