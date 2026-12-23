using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Persisted lifecycle of the one-time gear release that belongs to a FRESH materialization.
    /// Ordering matters: only a statue that was created by TryMaterializePawn in this save ever
    /// leaves NotApplicable. Statues that already existed in older saves deserialize with the
    /// default NotApplicable and are never stripped on load.
    /// </summary>
    public enum AsfrGearReleasePhase
    {
        /// <summary>Legacy/old statue (or never initialized): never auto-release gear.</summary>
        NotApplicable = 0,

        /// <summary>Fresh statue accepted the Pawn; map placement has not succeeded yet (rollback or RecoveryCustody).</summary>
        AwaitingPlacement = 1,

        /// <summary>Statue is placed on a map; the ledger still holds at least one unsettled item.</summary>
        Pending = 2,

        /// <summary>Every ledger entry is settled. No further release is ever attempted.</summary>
        Completed = 3
    }

    /// <summary>
    /// One original item selected for release at materialization time (stable Thing ID, no copy).
    /// Written with Scribe_Deep; contains no Thing references, only audit metadata.
    /// </summary>
    public sealed class AsfrGearReleaseEntry : IExposable
    {
        public int thingId = -1;
        public string defName = string.Empty;
        public string source = string.Empty;
        public int initialStackCount = 1;
        public bool settled;
        public int droppedCount;
        public int droppedTick = -1;
        public string outcome = string.Empty;

        public void ExposeData()
        {
            Scribe_Values.Look(ref thingId, "thingId", -1);
            Scribe_Values.Look(ref defName, "defName", string.Empty);
            Scribe_Values.Look(ref source, "source", string.Empty);
            Scribe_Values.Look(ref initialStackCount, "initialStackCount", 1);
            Scribe_Values.Look(ref settled, "settled", false);
            Scribe_Values.Look(ref droppedCount, "droppedCount", 0);
            Scribe_Values.Look(ref droppedTick, "droppedTick", -1);
            Scribe_Values.Look(ref outcome, "outcome", string.Empty);
        }
    }

    /// <summary>
    /// Reuses RimWorld's own ThingOwner.TryDrop -> GenDrop.TryDropSpawn -> GenPlace.TryPlaceThing
    /// pipeline for worn apparel, equipment and carried inventory of a Pawn that is being held
    /// inside a spawned Thing_AsfrLivingStatue.
    ///
    /// RESEARCH NOTES (Assembly-CSharp 1.6.4871 IL + isolated run observation):
    ///   Pawn_ApparelTracker.TryDrop / Pawn_EquipmentTracker.TryDropEquipment /
    ///   Pawn_InventoryTracker.DropAllNearPawnHelper read pawn.MapHeld / pawn.PositionHeld.
    ///   For a Pawn inside a SPAWNED statue, Thing.MapHeld resolves through the holder chain
    ///   (ThingOwnerUtility.GetRootMap(ParentHolder)) to the statue's map, and PositionHeld is the
    ///   statue's position (test logs T1 confirm MapHeld == statue.Map, PositionHeld == statue.Position).
    ///   The tracker wrappers are still not used directly here because:
    ///     - TryDrop / TryDropEquipment / DropAllNearPawnHelper expose no near-place validator, and
    ///       the drop must stay OFF display-stand cells or ThingPlaceMode.Direct mounting breaks;
    ///     - DropAllNearPawnHelper ignores every per-item result (no partial-failure accounting).
    ///   This class therefore calls the exact same owning ThingOwner.TryDrop overload those
    ///   wrappers call, passing the statue's map/anchor explicitly and a stand-cell validator.
    ///   All vanilla side effects still fire through ThingOwner.NotifyRemoved:
    ///     Pawn_ApparelTracker.Notify_ApparelRemoved (renderer dirty, abilities, health capacities),
    ///     Pawn_EquipmentTracker.Notify_EquipmentRemoved, Pawn_InventoryTracker.Notify_ItemRemoved.
    /// </summary>
    internal static class AsfrGearRelease
    {
        public const string SourceApparel = "apparel";
        public const string SourceEquipment = "equipment";
        public const string SourceInventory = "inventory";
        public const string SourceCarry = "carry";

        /// <summary>
        /// Scoped guard used while TryAcceptPawn ends a pawn's current job and despawns them
        /// so vanilla CleanupCurrentJob does not drop/destroy Pawn_CarryTracker.CarriedThing
        /// before the persistent gear-release ledger captures it.
        /// </summary>
        internal static int SuppressVanillaCarryDropForPawnId = -1;

        /// <summary>
        /// True when a pawn has reached 100% full solidification and is about to be materialized
        /// into a living statue: deferring vanilla MakeDowned/DropAndForbidEverything's carry drop
        /// lets the persistent AsfrGearRelease ledger handle questTags, destroyOnDrop, display-stand
        /// avoidance, and Pending retry uniformly.
        /// </summary>
        internal static bool ShouldDeferCarryDropToStatueLedger(Pawn pawn)
        {
            if (pawn == null || pawn.Dead || pawn.Destroyed || Scribe.mode != LoadSaveMode.Inactive)
            {
                return false;
            }

            if (pawn.thingIDNumber == SuppressVanillaCarryDropForPawnId)
            {
                return true;
            }

            return pawn.carryTracker != null
                && pawn.carryTracker.CarriedThing != null
                && AsfrApi.IsFullySealed(pawn)
                && !Thing_AsfrLivingStatue.IsPawnMaterialized(pawn);
        }

        internal const string OutcomePending = "Pending";
        internal const string OutcomeDropped = "Dropped";
        internal const string OutcomeNoLongerHeld = "NoLongerHeld";
        internal const string OutcomeInjectedFailure = "InjectedFailure";
        internal const string OutcomeNoCandidateCell = "NoCandidateCell";
        internal const string OutcomeDropFailed = "DropFailed";
        internal const string OutcomeDefMismatch = "DefMismatch";

        /// <summary>
        /// Test-only failure injection (always null in play). Return false to make that single
        /// original item's drop attempt fail, leaving it held by the Pawn and its ledger entry
        /// Pending for a later retry.
        /// </summary>
        internal static Func<Thing, string, bool> GearDropGateHook { get; set; }

        /// <summary>
        /// Test-only fault injection executed right after a successful vanilla drop and BEFORE the
        /// ledger entry is marked settled. Throwing here simulates a failure between the physical
        /// drop and bookkeeping (the retry must notice the item is no longer held and never clone it).
        /// </summary>
        internal static Action<Thing, AsfrGearReleaseEntry> GearPostDropHook { get; set; }

        internal static void ResetHooks()
        {
            GearDropGateHook = null;
            GearPostDropHook = null;
            SuppressVanillaCarryDropForPawnId = -1;
        }

        /// <summary>
        /// Filters items that may be removed safely without force. Implants / body parts / genes are
        /// never in the four trackers and are never inspected here. Alpha.3 Task C adds
        /// Pawn_CarryTracker.CarriedThing as the fourth release source sharing the same ledger,
        /// questTags/destroyOnDrop retention, stand-cell avoidance, and Pending retry.
        /// </summary>
        internal static bool IsEligible(Thing thing, Pawn pawn, string source)
        {
            if (thing == null || pawn == null || thing.Destroyed || thing.def == null)
            {
                return false;
            }

            // Vanilla GenDrop.TryDropSpawn DESTROYS defs flagged destroyOnDrop (it still returns true).
            // Never route such an item through the drop pipeline or we would consume it.
            if (thing.def.destroyOnDrop)
            {
                return false;
            }

            // Task/quest tagged objects are kept with the original Pawn (no forced removal).
            if (thing.questTags != null && thing.questTags.Count > 0)
            {
                return false;
            }

            if (source == SourceApparel)
            {
                Apparel apparel = thing as Apparel;
                if (apparel == null || pawn.apparel == null || !pawn.apparel.Wearing(apparel))
                {
                    return false;
                }

                // Locked apparel: ideoligion/role forced or QuestPart_SetAllApparelLocked.
                // Vanilla DropAll(... dropLocked:false ...) skips exactly this set; do the same.
                if (pawn.apparel.IsLocked(apparel))
                {
                    return false;
                }

                return true;
            }

            if (source == SourceEquipment)
            {
                ThingWithComps eq = thing as ThingWithComps;
                if (eq == null || pawn.equipment == null || !pawn.equipment.Contains(eq))
                {
                    return false;
                }

                return true;
            }

            if (source == SourceInventory)
            {
                if (pawn.inventory == null || pawn.inventory.innerContainer == null)
                {
                    return false;
                }

                return pawn.inventory.innerContainer.Contains(thing);
            }

            if (source == SourceCarry)
            {
                if (pawn.carryTracker == null)
                {
                    return false;
                }

                return ReferenceEquals(pawn.carryTracker.CarriedThing, thing);
            }

            return false;
        }

        /// <summary>
        /// Captures the original Thing IDs that are held now. Called once, at accept time, so a
        /// later retry only ever touches these remaining originals (never newly acquired gear).
        /// </summary>
        internal static void CaptureTargets(Pawn pawn, List<AsfrGearReleaseEntry> ledger)
        {
            if (pawn == null || ledger == null)
            {
                return;
            }

            if (pawn.apparel != null)
            {
                List<Apparel> worn = pawn.apparel.WornApparel;
                for (int i = 0; i < worn.Count; i++)
                {
                    Apparel ap = worn[i];
                    if (IsEligible(ap, pawn, SourceApparel))
                    {
                        ledger.Add(NewEntry(ap, SourceApparel));
                    }
                }
            }

            if (pawn.equipment != null)
            {
                List<ThingWithComps> eqs = pawn.equipment.AllEquipmentListForReading;
                for (int i = 0; i < eqs.Count; i++)
                {
                    ThingWithComps eq = eqs[i];
                    if (IsEligible(eq, pawn, SourceEquipment))
                    {
                        ledger.Add(NewEntry(eq, SourceEquipment));
                    }
                }
            }

            if (pawn.inventory != null && pawn.inventory.innerContainer != null)
            {
                // Snapshot-read only: nothing is removed here.
                List<Thing> items = pawn.inventory.innerContainer.InnerListForReading;
                for (int i = 0; i < items.Count; i++)
                {
                    Thing item = items[i];
                    if (IsEligible(item, pawn, SourceInventory))
                    {
                        ledger.Add(NewEntry(item, SourceInventory));
                    }
                }
            }

            if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null)
            {
                Thing carried = pawn.carryTracker.CarriedThing;
                if (IsEligible(carried, pawn, SourceCarry))
                {
                    ledger.Add(NewEntry(carried, SourceCarry));
                }
            }
        }

        private static AsfrGearReleaseEntry NewEntry(Thing thing, string source)
        {
            return new AsfrGearReleaseEntry
            {
                thingId = thing.thingIDNumber,
                defName = thing.def != null ? thing.def.defName : string.Empty,
                source = source,
                initialStackCount = thing.stackCount,
                settled = false,
                droppedCount = 0,
                droppedTick = -1,
                outcome = OutcomePending
            };
        }

        internal static Thing FindHeld(Pawn pawn, AsfrGearReleaseEntry entry)
        {
            if (pawn == null || entry == null)
            {
                return null;
            }

            if (entry.source == SourceApparel)
            {
                if (pawn.apparel == null)
                {
                    return null;
                }

                List<Apparel> worn = pawn.apparel.WornApparel;
                for (int i = 0; i < worn.Count; i++)
                {
                    if (worn[i] != null && worn[i].thingIDNumber == entry.thingId)
                    {
                        return worn[i];
                    }
                }

                return null;
            }

            if (entry.source == SourceEquipment)
            {
                if (pawn.equipment == null)
                {
                    return null;
                }

                List<ThingWithComps> eqs = pawn.equipment.AllEquipmentListForReading;
                for (int i = 0; i < eqs.Count; i++)
                {
                    if (eqs[i] != null && eqs[i].thingIDNumber == entry.thingId)
                    {
                        return eqs[i];
                    }
                }

                return null;
            }

            if (entry.source == SourceInventory)
            {
                if (pawn.inventory == null || pawn.inventory.innerContainer == null)
                {
                    return null;
                }

                List<Thing> items = pawn.inventory.innerContainer.InnerListForReading;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i] != null && items[i].thingIDNumber == entry.thingId)
                    {
                        return items[i];
                    }
                }

                return null;
            }

            if (entry.source == SourceCarry)
            {
                if (pawn.carryTracker == null)
                {
                    return null;
                }

                Thing carried = pawn.carryTracker.CarriedThing;
                return carried != null && carried.thingIDNumber == entry.thingId ? carried : null;
            }

            return null;
        }

        internal static ThingOwner GetOwner(Pawn pawn, string source)
        {
            if (pawn == null)
            {
                return null;
            }

            if (source == SourceApparel)
            {
                return pawn.apparel != null ? ((IThingHolder)pawn.apparel).GetDirectlyHeldThings() : null;
            }

            if (source == SourceEquipment)
            {
                return pawn.equipment != null ? ((IThingHolder)pawn.equipment).GetDirectlyHeldThings() : null;
            }

            if (source == SourceInventory)
            {
                return pawn.inventory != null ? ((IThingHolder)pawn.inventory).GetDirectlyHeldThings() : null;
            }

            if (source == SourceCarry)
            {
                return pawn.carryTracker != null ? ((IThingHolder)pawn.carryTracker).GetDirectlyHeldThings() : null;
            }

            return null;
        }

        /// <summary>
        /// Drops every still-unsettled ORIGINAL item in ledger order, exactly once per attempt.
        /// Any failure leaves the original held by the Pawn and its entry unsettled for retry.
        /// </summary>
        internal static void Run(Thing_AsfrLivingStatue statue, Pawn pawn, Map map, List<AsfrGearReleaseEntry> ledger)
        {
            if (statue == null || pawn == null || map == null || ledger == null)
            {
                return;
            }

            for (int i = 0; i < ledger.Count; i++)
            {
                AsfrGearReleaseEntry entry = ledger[i];
                if (entry == null || entry.settled)
                {
                    continue;
                }

                try
                {
                    Thing held = FindHeld(pawn, entry);
                    if (held == null)
                    {
                        // Already left the Pawn earlier (dropped by a previous attempt whose ledger
                        // write did not survive, or removed by vanilla/other systems). Never re-create.
                        entry.settled = true;
                        entry.outcome = OutcomeNoLongerHeld;
                        continue;
                    }

                    if (held.def == null || held.def.defName != entry.defName)
                    {
                        entry.settled = true;
                        entry.outcome = OutcomeDefMismatch;
                        continue;
                    }

                    int countBefore = held.stackCount;
                    string outcome;
                    bool ok = TryDropOne(statue, pawn, map, entry, held, out outcome);
                    if (ok)
                    {
                        // Physical drop confirmed: vanilla already removed it from the owner.
                        // Only now is the ledger entry marked settled; a failure before this point
                        // leaves it Pending, and the retry above notices the item is no longer held.
                        entry.settled = true;
                        entry.droppedCount = countBefore;
                        entry.droppedTick = AsfrSolidificationRules.CurrentTick;
                        entry.outcome = OutcomeDropped;
                    }
                    else
                    {
                        entry.outcome = outcome;
                    }
                }
                catch (Exception ex)
                {
                    entry.outcome = "Exception:" + ex.GetType().Name;
                    Log.Error("[ASFR] Gear release attempt failed for thingID=" + entry.thingId
                        + " (" + entry.defName + "): " + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        private static bool TryDropOne(
            Thing_AsfrLivingStatue statue,
            Pawn pawn,
            Map map,
            AsfrGearReleaseEntry entry,
            Thing held,
            out string outcome)
        {
            outcome = OutcomePending;
            ThingOwner owner = GetOwner(pawn, entry.source);
            if (owner == null || !owner.Contains(held))
            {
                outcome = OutcomeDropFailed;
                return false;
            }

            if (GearDropGateHook != null && !GearDropGateHook(held, entry.source))
            {
                outcome = OutcomeInjectedFailure;
                return false;
            }

            // Avoid feeding GenPlace when there is obviously nowhere valid: vanilla Near mode logs
            // a Log.Error for every failed attempt, and a pending retry runs periodically.
            if (!HasCandidateDropCell(held, map, statue.Position))
            {
                outcome = OutcomeNoCandidateCell;
                return false;
            }

            Thing resulting = null;
            bool isPawnTarget = held is Pawn;
            bool ok;
            try
            {
                // Same owner-level call made by the vanilla trackers, with the statue's map and
                // position passed explicitly so the drop can be validated. The near validator keeps
                // every gear piece off display-stand cells so a Direct-placed statue can still be
                // mounted (JobDriver_CarryStatueToStand uses ThingPlaceMode.Direct). For a carried
                // live Pawn, the validator also requires a standable cell.
                ok = owner.TryDrop(
                    held,
                    statue.Position,
                    map,
                    ThingPlaceMode.Near,
                    held.stackCount,
                    out resulting,
                    null,
                    guardCell => IsAllowedGearDropCell(guardCell, map, isPawnTarget));
            }
            catch (Exception ex)
            {
                outcome = "Exception:" + ex.GetType().Name;
                Log.Error("[ASFR] Vanilla ThingOwner.TryDrop threw for thingID=" + entry.thingId
                    + " (" + entry.defName + "): " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            bool leftOwner = !owner.Contains(held);
            if (!ok || !leftOwner)
            {
                outcome = OutcomeDropFailed;
                return false;
            }

            if (entry.source == SourceCarry && map.resourceCounter != null)
            {
                map.resourceCounter.UpdateResourceCounts();
            }

            // Post-drop / pre-bookkeeping fault injection point.
            if (GearPostDropHook != null)
            {
                GearPostDropHook(held, entry);
            }

            return true;
        }

        internal static bool IsAllowedGearDropCell(IntVec3 c, Map map, bool requireStandableForPawn = false)
        {
            if (map == null || !c.InBounds(map))
            {
                return false;
            }

            if (requireStandableForPawn && (!c.Standable(map) || c.Fogged(map)))
            {
                return false;
            }

            List<Thing> things = c.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i] is Building_AsfrDisplayStand)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Mirrors the quality-zero conditions of GenPlace.PlaceSpotQualityAt for our drop items
        /// (Category Item, Corpse, LivingStatue, and carried Pawn) so that an obviously full area
        /// is skipped without log spam. A false result never removes anything; a true result still
        /// goes through the real vanilla placement and may still fail safely.
        /// </summary>
        internal static bool HasCandidateDropCell(Thing thing, Map map, IntVec3 anchor)
        {
            if (thing == null || thing.def == null || map == null || !anchor.InBounds(map))
            {
                return false;
            }

            int radial = GenRadial.NumCellsInRadius(12.9f);
            bool isPawn = thing is Pawn;
            bool isItem = !isPawn && thing.def.category == ThingCategory.Item;
            for (int i = 0; i < radial; i++)
            {
                IntVec3 c = anchor + GenRadial.RadialPattern[i];
                if (!c.InBounds(map))
                {
                    continue;
                }

                if (!IsAllowedGearDropCell(c, map, isPawn))
                {
                    continue;
                }

                if (isPawn)
                {
                    if (c.GetEdifice(map) == null)
                    {
                        return true;
                    }

                    continue;
                }

                if (!GenSpawn.CanSpawnAt(thing.def, c, map, null, true))
                {
                    continue;
                }

                List<Thing> things = c.GetThingList(map);
                bool canStack = false;
                bool compressConflict = false;
                for (int t = 0; t < things.Count; t++)
                {
                    Thing other = things[t];
                    if (other == null || other.def == null)
                    {
                        continue;
                    }

                    if (other.def.saveCompressible && thing.def.saveCompressible)
                    {
                        compressConflict = true;
                        break;
                    }

                    if (isItem
                        && other.def.category == ThingCategory.Item
                        && other.stackCount < other.def.stackLimit
                        && other.CanStackWith(thing))
                    {
                        canStack = true;
                    }
                }

                if (compressConflict)
                {
                    continue;
                }

                if (isItem && !canStack && c.GetItemCount(map) >= c.GetMaxItemsAllowedInCell(map))
                {
                    continue;
                }

                IHaulDestination destination = c.GetEdifice(map) as IHaulDestination;
                if (destination != null && !destination.Accepts(thing))
                {
                    continue;
                }

                return true;
            }

            return false;
        }
    }
}
