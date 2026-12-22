using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// World-lifetime promise ledger for the independent 39-1 rescue quest. A record
    /// outlives its quest, site and map, but never holds a Pawn or statue: those stay
    /// solely owned by the existing ASFR migration/statue/caravan chain.
    /// </summary>
    public class WorldComponent_AsfrSosPromise : WorldComponent
    {
        private List<AsfrSosPromiseRecord> records = new List<AsfrSosPromiseRecord>();
        private Dictionary<int, Pawn> transientPendingPawns = new Dictionary<int, Pawn>();
        private readonly Dictionary<int, int> transientLastRetryTick = new Dictionary<int, int>();

        public WorldComponent_AsfrSosPromise(World world)
            : base(world)
        {
        }

        public static WorldComponent_AsfrSosPromise Current
        {
            get
            {
                return Find.World != null
                    ? Find.World.GetComponent<WorldComponent_AsfrSosPromise>()
                    : null;
            }
        }

        public IReadOnlyList<AsfrSosPromiseRecord> Records
        {
            get
            {
                if (records == null)
                {
                    records = new List<AsfrSosPromiseRecord>();
                }

                return records;
            }
        }

        internal AsfrSosPromiseRecord FindByOriginalPawnId(int originalPawnId)
        {
            if (originalPawnId < 0 || records == null)
            {
                return null;
            }

            for (int i = 0; i < records.Count; i++)
            {
                AsfrSosPromiseRecord rec = records[i];
                if (rec != null && rec.originalPawnId == originalPawnId)
                {
                    return rec;
                }
            }

            return null;
        }

        internal AsfrSosPromiseRecord RegisterForQuest(Pawn pawn, int questId, int originTile)
        {
            if (pawn == null
                || pawn.Destroyed
                || pawn.Dead
                || pawn.thingIDNumber < 0
                || questId < 0)
            {
                return null;
            }

            AsfrSosPromiseRecord existing = FindByOriginalPawnId(pawn.thingIDNumber);
            if (existing != null)
            {
                if (existing.questId == questId)
                {
                    if (existing.originTile < 0 && originTile >= 0)
                    {
                        existing.originTile = originTile;
                    }

                    return existing;
                }

                Log.Warning(AsfrSosRules.LogPrefix + "registration refused: pawn="
                    + pawn.thingIDNumber + " already belongs to quest=" + existing.questId
                    + " state=" + existing.state + "; new quest=" + questId);
                return null;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            AsfrSosPromiseRecord rec = new AsfrSosPromiseRecord
            {
                questId = questId,
                originalPawnId = pawn.thingIDNumber,
                originalPawnNameSnapshot = pawn.LabelShort ?? string.Empty,
                originTile = originTile,
                registeredTick = now,
                state = AsfrSosPromiseState.Registered
            };
            if (records == null)
            {
                records = new List<AsfrSosPromiseRecord>();
            }

            records.Add(rec);
            Log.Message(AsfrSosRules.LogPrefix + "registered quest=" + questId
                + " pawn=" + pawn.thingIDNumber + " tile=" + originTile + " tick=" + now);
            return rec;
        }

        /// <summary>
        /// The registration node normally created this record during quest generation.
        /// If a legacy/partial quest reaches our own GenStep without it, adopt the exact
        /// original from sitePart.things rather than generating a replacement.
        /// </summary>
        internal AsfrSosPromiseRecord GetOrRegisterForMapGeneration(
            Pawn original,
            Map map,
            SitePart sitePart)
        {
            if (original == null || map == null || sitePart == null)
            {
                return null;
            }

            int tile = map.Tile.tileId;
            AsfrSosPromiseRecord rec = FindByOriginalPawnId(original.thingIDNumber);
            if (rec == null)
            {
                Log.Warning(AsfrSosRules.LogPrefix + "missing registration at map generation; adopting exact site pawn="
                    + original.thingIDNumber + " map=" + map.uniqueID + " tile=" + tile);
                rec = new AsfrSosPromiseRecord
                {
                    questId = -1,
                    originalPawnId = original.thingIDNumber,
                    originalPawnNameSnapshot = original.LabelShort ?? string.Empty,
                    originTile = tile,
                    registeredTick = AsfrSolidificationRules.CurrentTick,
                    state = AsfrSosPromiseState.Registered
                };
                if (records == null)
                {
                    records = new List<AsfrSosPromiseRecord>();
                }

                records.Add(rec);
                return rec;
            }

            if (rec.state == AsfrSosPromiseState.Registered
                && rec.originTile >= 0
                && rec.originTile != tile)
            {
                Log.Warning(AsfrSosRules.LogPrefix + "origin tile mismatch at map generation; pawn="
                    + original.thingIDNumber + " registeredTile=" + rec.originTile + " mapTile=" + tile);
                return null;
            }

            if (rec.state == AsfrSosPromiseState.Registered && rec.originTile < 0)
            {
                rec.originTile = tile;
            }

            return rec;
        }

        internal void RememberPendingPawn(int originalPawnId, Pawn original)
        {
            if (originalPawnId < 0 || original == null)
            {
                return;
            }

            if (transientPendingPawns == null)
            {
                transientPendingPawns = new Dictionary<int, Pawn>();
            }

            transientPendingPawns[originalPawnId] = original;
        }

        public override void WorldComponentTick()
        {
            base.WorldComponentTick();
            if (Scribe.mode != LoadSaveMode.Inactive || records == null || records.Count == 0)
            {
                return;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            for (int i = 0; i < records.Count; i++)
            {
                AsfrSosPromiseRecord rec = records[i];
                if (rec != null && rec.state == AsfrSosPromiseState.SealQueued)
                {
                    ReconcileSealQueued(rec, now);
                }
            }
        }

        private void ReconcileSealQueued(AsfrSosPromiseRecord rec, int now)
        {
            Thing_AsfrLivingStatue statue;
            if (Thing_AsfrLivingStatue.TryGetLiveStatueByOriginalPawnIdForSos(rec.originalPawnId, out statue))
            {
                BindMaterializedStatue(rec, statue, now);
                return;
            }

            // The existing migration component normally materializes on its own next
            // tick. Retry through the same public entry only for this rare pending
            // record, at most once per second of game time, and only after reload or
            // a missed migration tick. Never scan all pawns on every frame.
            int last;
            if (transientLastRetryTick.TryGetValue(rec.originalPawnId, out last)
                && now - last < 60)
            {
                return;
            }

            transientLastRetryTick[rec.originalPawnId] = now;
            Pawn original = ResolvePendingPawn(rec.originalPawnId);
            if (original == null || original.Dead || original.Destroyed)
            {
                return;
            }

            if (Thing_AsfrLivingStatue.TryGetStatueForPawn(original, out statue))
            {
                BindMaterializedStatue(rec, statue, now);
                return;
            }

            Hediff_AsfrSolidification solid;
            if (!original.Spawned
                || !AsfrApi.TryGet(original, out solid)
                || !solid.IsFullySealed
                || solid.IsRecovering)
            {
                return;
            }

            Thing_AsfrLivingStatue created;
            if (GameComponent_AsfrMigration.TryMaterializePawn(original, out created)
                && created != null)
            {
                BindMaterializedStatue(rec, created, now);
            }
        }

        private bool BindMaterializedStatue(
            AsfrSosPromiseRecord rec,
            Thing_AsfrLivingStatue statue,
            int now)
        {
            if (rec == null
                || statue == null
                || statue.Destroyed
                || !statue.HasInnerPawn
                || statue.InnerPawn == null
                || statue.OriginalPawnId != rec.originalPawnId
                || statue.InnerPawn.thingIDNumber != rec.originalPawnId)
            {
                return false;
            }

            if (!string.Equals(statue.SourceKey, AsfrSosRules.SourceKey, StringComparison.Ordinal))
            {
                Log.Warning(AsfrSosRules.LogPrefix + "refusing statue binding: source mismatch for pawn="
                    + rec.originalPawnId + " statue=" + statue.StatueUid + " source=" + statue.SourceKey);
                return false;
            }

            if (!rec.TryBindStatue(rec.originalPawnId, statue.StatueUid, now))
            {
                Log.Warning(AsfrSosRules.LogPrefix + "refusing statue binding: identity/state mismatch for pawn="
                    + rec.originalPawnId + " statue=" + statue.StatueUid + " state=" + rec.state);
                return false;
            }

            if (transientPendingPawns != null)
            {
                transientPendingPawns.Remove(rec.originalPawnId);
            }

            Log.Message(AsfrSosRules.LogPrefix + "entrusted quest=" + rec.questId
                + " pawn=" + rec.originalPawnId + " statue=" + rec.statueUid
                + " map=" + rec.originMapUniqueId + " tick=" + now);
            return true;
        }

        private Pawn ResolvePendingPawn(int originalPawnId)
        {
            Pawn remembered;
            if (transientPendingPawns != null
                && transientPendingPawns.TryGetValue(originalPawnId, out remembered)
                && remembered != null
                && !remembered.Destroyed)
            {
                return remembered;
            }

            List<Map> maps = Find.Maps;
            if (maps == null)
            {
                return null;
            }

            for (int m = 0; m < maps.Count; m++)
            {
                Map map = maps[m];
                if (map == null || map.mapPawns == null)
                {
                    continue;
                }

                IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
                for (int i = 0; i < pawns.Count; i++)
                {
                    Pawn pawn = pawns[i];
                    if (pawn != null && pawn.thingIDNumber == originalPawnId)
                    {
                        return pawn;
                    }
                }
            }

            return null;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref records, AsfrSosRules.RecordsSaveKey, LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (records == null)
                {
                    records = new List<AsfrSosPromiseRecord>();
                }

                if (transientPendingPawns == null)
                {
                    transientPendingPawns = new Dictionary<int, Pawn>();
                }
                else
                {
                    transientPendingPawns.Clear();
                }

                transientLastRetryTick.Clear();
            }
        }
    }
}
