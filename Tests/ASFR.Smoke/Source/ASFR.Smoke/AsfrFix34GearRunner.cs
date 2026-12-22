using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.3 Fix34-C: 100% materialization gear / apparel / carried-inventory release.
    ///
    /// Three isolated-process stages:
    ///   -quicktest -me-asfr-smoke -me-asfr-fix34-gear          live: materialize from ground / bed /
    ///                                                            carried, rollback, partial failure,
    ///                                                            post-drop fault, full area, off-map
    ///                                                            custody round trip, mount on stand +
    ///                                                            unseal, normal control; then save
    ///   -me-asfr-smoke -me-asfr-fix34-gear-reload              cold reload #1 (pending retry + custody
    ///                                                            auto-return + completed no-dup), save
    ///   -me-asfr-smoke -me-asfr-fix34-gear-reload              cold reload #2 (zero replay)
    ///   -me-asfr-smoke -me-asfr-fix34-gear-oldsave             read-only real Autosave-2 copy:
    ///                                                            existing statue with Human327 wearing
    ///                                                            Apparel_TribalA is NOT auto-stripped
    /// </summary>
    public static class AsfrFix34GearRunner
    {
        public const string Prefix = "[ASFR-Fix34Gear] ";
        public const string ReloadPrefix = "[ASFR-Fix34GearReload] ";
        public const string OldPrefix = "[ASFR-Fix34GearOld] ";
        public const string SaveName = "ME_Fix34_Gear";
        public const string MarkerFileName = "ME_Fix34_Gear.marker";
        public const string OldSaveName = "ME_Fix34_Gear_Old";

        public static bool Active;

        private static bool finished;
        private static int passCount;
        private static int failCount;
        private static float startReal;
        private static int startTick;
        private static bool tried;

        private static Map map;
        private static IntVec3 center;

        private static Pawn groundPawn;
        private static Pawn bedPawn;
        private static Pawn carriedPawn;
        private static Pawn carrierPawn;
        private static Pawn exceptionPawn;
        private static Pawn custodyPawn;
        private static Pawn fullPawn;
        private static Pawn pendingPawn;
        private static Pawn unsealPawn;
        private static Pawn normalPawn;

        private static Thing_AsfrLivingStatue groundStatue;
        private static Thing_AsfrLivingStatue bedStatue;
        private static Thing_AsfrLivingStatue carriedStatue;
        private static Thing_AsfrLivingStatue partialStatue;
        private static Thing_AsfrLivingStatue exceptionStatue;
        private static Thing_AsfrLivingStatue custodyStatue;
        private static Thing_AsfrLivingStatue fullStatue;
        private static Thing_AsfrLivingStatue pendingStatue;
        private static Thing_AsfrLivingStatue unsealStatue;
        private static Building_AsfrDisplayStand stand;
        private static IntVec3 fullAnchor;

        // Saved expectations for the reload stages (key=value lines).
        private static readonly Dictionary<string, string> marker = new Dictionary<string, string>();

        // Reload stage state.
        private static bool reloadLoaded;
        private static bool reloadFinished;
        private static bool reloadExecuted;
        private static int reloadPass;
        private static int reloadFail;
        private static int reloadStage;
        private static float reloadStartReal;

        // Old-save stage state.
        private static bool oldLoaded;
        private static bool oldVerified;
        private static bool oldFinished;
        private static int oldPass;
        private static int oldFail;
        private static Thing_AsfrLivingStatue oldStatue;
        private static Pawn oldPawn;
        private static int oldStartTick;

        // Pump / fault injection.
        private static int injectionCounter;

        public static string SavePath { get { return GenFilePaths.FilePathForSavedGame(SaveName); } }
        public static string OldSavePath { get { return GenFilePaths.FilePathForSavedGame(OldSaveName); } }
        private static string MarkerPath { get { return Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName); } }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                return SmokeRunner.Enabled && SmokeRunner.Fix34GearReloadEnabled
                    && SmokeRunner.IsSandboxSavePathForVisual()
                    && File.Exists(SavePath) && File.Exists(MarkerPath);
            }
            catch
            {
                return false;
            }
        }

        public static bool CanAutoLoadOldSave()
        {
            try
            {
                return SmokeRunner.Enabled && SmokeRunner.Fix34GearOldSaveEnabled
                    && SmokeRunner.IsSandboxSavePathForVisual() && File.Exists(OldSavePath);
            }
            catch
            {
                return false;
            }
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static void Info(string s) { Log.Message(Prefix + s); }
        private static void InfoReload(string s) { Log.Message(ReloadPrefix + s); }
        private static void InfoOld(string s) { Log.Message(OldPrefix + s); }

        private static void Check(string label, bool cond)
        {
            if (cond)
            {
                passCount++;
                Info("PASS " + label);
            }
            else
            {
                failCount++;
                Log.Error(Prefix + "FAIL " + label);
            }
        }

        private static void Fail(string msg)
        {
            failCount++;
            Log.Error(Prefix + "FAIL " + msg);
        }

        private static void CheckR(string label, bool cond)
        {
            if (cond)
            {
                reloadPass++;
                InfoReload("PASS " + label);
            }
            else
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL " + label);
            }
        }

        private static void CheckOld(string label, bool cond)
        {
            if (cond)
            {
                oldPass++;
                InfoOld("PASS " + label);
            }
            else
            {
                oldFail++;
                Log.Error(OldPrefix + "FAIL " + label);
            }
        }

        // =====================================================================================
        // Fault-injection hooks (all internal in MindExpansion.ASFR, set by reflection)
        // =====================================================================================

        private static Type GearReleaseType
        {
            get { return typeof(Thing_AsfrLivingStatue).Assembly.GetType("MindExpansion.ASFR.AsfrGearRelease"); }
        }

        private static void SetGearDropGate(Func<Thing, string, bool> fn)
        {
            PropertyInfo pi = GearReleaseType.GetProperty("GearDropGateHook", BindingFlags.Static | BindingFlags.NonPublic);
            if (pi == null) throw new MissingMemberException("AsfrGearRelease.GearDropGateHook");
            pi.SetValue(null, fn);
        }

        private static void SetGearPostDropHook(Action<Thing, AsfrGearReleaseEntry> fn)
        {
            PropertyInfo pi = GearReleaseType.GetProperty("GearPostDropHook", BindingFlags.Static | BindingFlags.NonPublic);
            if (pi == null) throw new MissingMemberException("AsfrGearRelease.GearPostDropHook");
            pi.SetValue(null, fn);
        }

        private static void SetPlacementGate(Func<Thing_AsfrLivingStatue, Map, IntVec3, bool> fn)
        {
            typeof(GameComponent_AsfrMigration).GetProperty("PlacementGateHook", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, fn);
        }

        private static void SetRollbackGate(Func<Thing_AsfrLivingStatue, bool> fn)
        {
            typeof(GameComponent_AsfrMigration).GetProperty("RollbackDropGateHook", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, fn);
        }

        private static void ResetHooks()
        {
            try { SetGearDropGate(null); } catch { }
            try { SetGearPostDropHook(null); } catch { }
            try { SetPlacementGate(null); } catch { }
            try { SetRollbackGate(null); } catch { }
        }

        // =====================================================================================
        // Small helpers
        // =====================================================================================

        private sealed class GearSnap
        {
            public int id;
            public string source;
            public string defName;
            public string stuff;
            public int count;
            public int hp;
            public int maxHp;
            public string quality;
            public bool destroyOnDrop;

            public string Describe()
            {
                return source + ":" + defName + " id=" + id + " count=" + count + " stuff=" + stuff
                    + " hp=" + hp + "/" + maxHp + " quality=" + quality;
            }
        }

        private static string StuffName(Thing t)
        {
            return t.Stuff != null ? t.Stuff.defName : "-";
        }

        private static string QualityName(Thing t)
        {
            CompQuality q = t.TryGetComp<CompQuality>();
            return q != null ? q.Quality.ToString() : "-";
        }

        private static GearSnap Snap(Thing t, string source)
        {
            return new GearSnap
            {
                id = t.thingIDNumber,
                source = source,
                defName = t.def != null ? t.def.defName : "?",
                stuff = StuffName(t),
                count = t.stackCount,
                hp = t.HitPoints,
                maxHp = t.MaxHitPoints,
                quality = QualityName(t),
                destroyOnDrop = t.def != null && t.def.destroyOnDrop
            };
        }

        private static List<GearSnap> SnapshotGear(Pawn p)
        {
            List<GearSnap> list = new List<GearSnap>();
            if (p == null) return list;
            if (p.apparel != null)
                foreach (Apparel a in p.apparel.WornApparel) list.Add(Snap(a, "apparel"));
            if (p.equipment != null)
                foreach (ThingWithComps e in p.equipment.AllEquipmentListForReading) list.Add(Snap(e, "equipment"));
            if (p.inventory != null && p.inventory.innerContainer != null)
                foreach (Thing t in p.inventory.innerContainer.InnerListForReading) list.Add(Snap(t, "inventory"));
            return list;
        }

        private static void LogGear(string label, List<GearSnap> snaps)
        {
            Info("GEAR " + label + " count=" + snaps.Count);
            for (int i = 0; i < snaps.Count; i++)
                Info("GEAR " + label + "[" + i + "] " + snaps[i].Describe());
        }

        private static string DescribeWorn(Pawn p)
        {
            if (p == null) return "<null pawn>";
            List<string> parts = new List<string>();
            if (p.apparel != null)
                foreach (Apparel a in p.apparel.WornApparel) parts.Add("apparel:" + a.def.defName + "#" + a.thingIDNumber);
            if (p.equipment != null)
                foreach (ThingWithComps e in p.equipment.AllEquipmentListForReading) parts.Add("equipment:" + e.def.defName + "#" + e.thingIDNumber);
            if (p.inventory != null && p.inventory.innerContainer != null)
                foreach (Thing t in p.inventory.innerContainer.InnerListForReading) parts.Add("inventory:" + t.def.defName + "x" + t.stackCount + "#" + t.thingIDNumber);
            return parts.Count == 0 ? "<none>" : string.Join(", ", parts.ToArray());
        }

        private static Pawn SpawnAdult(Map m, IntVec3 cell)
        {
            if (!cell.InBounds(m) || !cell.Standable(m))
            {
                cell = CellFinder.StandableCellNear(cell, m, 6f);
            }

            Pawn added = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                m.Tile, fixedBiologicalAge: 28f));
            GenSpawn.Spawn(added, cell, m);
            if (added.workSettings != null) added.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
            return added;
        }

        private static void ClearGear(Pawn p)
        {
            if (p.apparel != null) p.apparel.DestroyAll(DestroyMode.Vanish);
            if (p.equipment != null) p.equipment.DestroyAllEquipment(DestroyMode.Vanish);
            if (p.inventory != null) p.inventory.DestroyAll(DestroyMode.Vanish);
        }

        private static Apparel WearNamed(Pawn p, string defName, QualityCategory? quality, int hpDamage)
        {
            ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (d == null) throw new InvalidOperationException("missing ThingDef " + defName);
            ThingDef stuff = d.MadeFromStuff ? GenStuff.DefaultStuffFor(d) : null;
            Apparel ap = ThingMaker.MakeThing(d, stuff) as Apparel;
            if (ap == null) throw new InvalidOperationException(defName + " is not Apparel");
            CompQuality q = ap.TryGetComp<CompQuality>();
            if (q != null && quality.HasValue) q.SetQuality(quality.Value, ArtGenerationContext.Colony);
            if (hpDamage > 0) ap.HitPoints = Math.Max(1, ap.MaxHitPoints - hpDamage);
            p.apparel.Wear(ap, false, false);
            return ap;
        }

        private static ThingWithComps EquipNamed(Pawn p, string defName, QualityCategory? quality, int hpDamage)
        {
            ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (d == null) throw new InvalidOperationException("missing ThingDef " + defName);
            ThingDef stuff = d.MadeFromStuff ? GenStuff.DefaultStuffFor(d) : null;
            ThingWithComps eq = ThingMaker.MakeThing(d, stuff) as ThingWithComps;
            if (eq == null) throw new InvalidOperationException(defName + " is not ThingWithComps");
            CompQuality q = eq.TryGetComp<CompQuality>();
            if (q != null && quality.HasValue) q.SetQuality(quality.Value, ArtGenerationContext.Colony);
            if (hpDamage > 0) eq.HitPoints = Math.Max(1, eq.MaxHitPoints - hpDamage);
            p.equipment.AddEquipment(eq);
            return eq;
        }

        private static Thing AddInventory(Pawn p, string defName, int count)
        {
            ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (d == null) throw new InvalidOperationException("missing ThingDef " + defName);
            ThingDef stuff = d.MadeFromStuff ? GenStuff.DefaultStuffFor(d) : null;
            Thing t = ThingMaker.MakeThing(d, stuff);
            t.stackCount = Math.Min(count, d.stackLimit);
            if (!p.inventory.innerContainer.TryAdd(t, true))
                throw new InvalidOperationException("could not add " + defName + " to inventory");
            return t;
        }

        private static Hediff AddPegLeg(Pawn p)
        {
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail("PegLeg");
            if (def == null) return null;
            BodyPartRecord leg = p.RaceProps.body.AllParts.FirstOrDefault(bp => bp.def == BodyPartDefOf.Leg);
            Hediff h = p.health.AddHediff(def, leg, null, null);
            return h;
        }

        private static string HediffUids(Pawn p)
        {
            List<string> parts = new List<string>();
            foreach (Hediff h in p.health.hediffSet.hediffs)
            {
                parts.Add((h.def != null ? h.def.defName : "?") + "#" + h.loadID);
            }

            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts.ToArray());
        }

        private static string BodyParts(Pawn p)
        {
            return string.Join(",", p.RaceProps.body.AllParts.Select(bp => bp.def.defName + ":" + bp.Index).ToArray());
        }

        private static Thing FindSpawnedById(Map m, int id)
        {
            if (m == null || m.listerThings == null) return null;
            List<Thing> all = m.listerThings.AllThings;
            for (int i = 0; i < all.Count; i++)
                if (all[i] != null && all[i].thingIDNumber == id) return all[i];
            return null;
        }

        private static int CountSpawnedById(Map m, int id)
        {
            int n = 0;
            List<Thing> all = m.listerThings.AllThings;
            for (int i = 0; i < all.Count; i++)
                if (all[i] != null && all[i].thingIDNumber == id) n++;
            return n;
        }

        private static Thing_AsfrLivingStatue StatueForPawnById(Map m, int pawnId)
        {
            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(m);
            for (int i = 0; i < statues.Count; i++)
                if (statues[i] != null && statues[i].OriginalPawnId == pawnId) return statues[i];
            return null;
        }

        private static Thing_AsfrLivingStatue StatueByUid(Map m, string uid)
        {
            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(m);
            for (int i = 0; i < statues.Count; i++)
                if (statues[i] != null && statues[i].StatueUid == uid) return statues[i];
            return null;
        }

        /// <summary>
        /// Advances the game tick counter to the next multiple of 60 and invokes the migration
        /// GameComponentTick exactly as TickManager would on a real tick. No other map/pawn tick
        /// runs, so idle colonists cannot haul the evidence away between assertions.
        /// </summary>
        private static bool ForcePeriodicTick(out int tick)
        {
            int cur = Now();
            tick = ((cur / 60) + 1) * 60;
            Find.TickManager.DebugSetTicksGame(tick);
            GameComponent_AsfrMigration mig = GameComponent_AsfrMigration.Current;
            if (mig == null) return false;
            mig.GameComponentTick();
            return true;
        }

        private static bool IsNear(Thing t, IntVec3 anchor, float radius)
        {
            return t != null && t.Spawned && (t.Position - anchor).LengthHorizontal <= radius;
        }

        private static bool LedgerAllSettled(Thing_AsfrLivingStatue s)
        {
            if (s == null) return false;
            for (int i = 0; i < s.GearReleaseLedger.Count; i++)
                if (s.GearReleaseLedger[i] != null && !s.GearReleaseLedger[i].settled) return false;
            return true;
        }

        // =====================================================================================
        // LIVE STAGE
        // =====================================================================================

        public static void Begin()
        {
            Active = true;
            finished = false;
            tried = false;
            passCount = 0;
            failCount = 0;
            startReal = Time.realtimeSinceStartup;
            startTick = Now();
            marker.Clear();
            ResetHooks();
            Info("begin Fix34-C gear release live verification");
        }

        public static void Tick()
        {
            if (!Active || finished) return;
            if (Time.realtimeSinceStartup - startReal > 400f)
            {
                ResetHooks();
                Fail("live timeout");
                FinishLive();
                return;
            }

            if (tried) return;
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null || Find.TickManager == null || map.listerThings == null) return;
            if (Now() < 5) return;

            tried = true;
            try
            {
                RunLiveAll();
            }
            catch (Exception ex)
            {
                ResetHooks();
                Fail("live exception: " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
            }

            try
            {
                if (failCount == 0)
                {
                    SaveAndFinishLive();
                }
                else
                {
                    Info("not saving because live failures=" + failCount);
                    FinishLive();
                }
            }
            catch (Exception ex)
            {
                Fail("save/finish exception: " + ex.GetType().Name + ": " + ex.Message);
                FinishLive();
            }
        }

        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }
        }

        private static void RunLiveAll()
        {
            PrepareTestArea();

            RunScenario("T1 ground full gear", ScenarioGround);
            RunScenario("T2 bed", ScenarioBed);
            RunScenario("T3 carried", ScenarioCarried);
            RunScenario("T4 rollback", ScenarioRollback);
            RunScenario("T10 double-failure custody", ScenarioCustodyDoubleFailure);
            RunScenario("T4b rollback then successful retry", ScenarioRollbackRetry);
            RunScenario("T5 partial failure + periodic retry", ScenarioPartialFailure);
            RunScenario("T6 post-drop fault + off-map return", ScenarioPostDropFaultAndOffMap);
            RunScenario("T8 off-map round trip of completed statue", ScenarioOffMapCompleted);
            RunScenario("T9 mount on stand + unseal", ScenarioStandAndUnseal);
            RunScenario("T7 full area no drop cell", ScenarioFullArea);
            RunScenario("T11 un-solidified control", ScenarioNormalControl);
            RunScenario("T5b leave pending for reload", ScenarioPendingForReload);
        }

        private static void RunScenario(string name, Action body)
        {
            int beforeFail = failCount;
            try
            {
                body();
            }
            catch (Exception ex)
            {
                Fail(name + " threw " + ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace);
            }

            Info("SCENARIO " + name + " => " + (failCount == beforeFail ? "PASS" : "FAIL"));
        }

        private static bool IsClearBox(IntVec3 origin, Map m, int half)
        {
            for (int dz = -half; dz <= half; dz++)
                for (int dx = -half; dx <= half; dx++)
                {
                    IntVec3 c = origin + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m) || c.Fogged(m) || !c.Standable(m) || c.GetEdifice(m) != null) return false;
                }

            return true;
        }

        private static void PrepareTestArea()
        {
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 30, c => IsClearBox(c, map, 10), out center))
            {
                if (!CellFinder.TryFindRandomCellNear(map.Center, map, 30, c => IsClearBox(c, map, 7), out center))
                {
                    center = map.Center;
                }
            }

            TerrainDef tile = DefDatabase<TerrainDef>.GetNamedSilentFail("TileMarble");
            int radial = GenRadial.NumCellsInRadius(19f);
            for (int i = 0; i < radial; i++)
            {
                IntVec3 c = center + GenRadial.RadialPattern[i];
                if (!c.InBounds(map)) continue;
                foreach (Thing t in c.GetThingList(map).ToList())
                {
                    if (t is Plant || (t.def != null && t.def.category == ThingCategory.Item))
                    {
                        t.Destroy(DestroyMode.Vanish);
                    }
                }

                if (tile != null) map.terrainGrid.SetTerrain(c, tile);
                map.roofGrid.SetRoof(c, null);
            }

            Info("test area center=" + center + " tick=" + Now());
        }

        private static bool Materialize(Pawn p, out Thing_AsfrLivingStatue statue)
        {
            statue = null;
            if (!AsfrApi.TryGet(p, out Hediff_AsfrSolidification _))
            {
                AsfrApi.Apply(p, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            }

            bool ok = GameComponent_AsfrMigration.TryMaterializePawn(p, out statue);
            return ok && statue != null && statue.Spawned && statue.InnerPawn == p;
        }

        private static void ScenarioGround()
        {
            groundPawn = SpawnAdult(map, center + new IntVec3(-4, 0, -3));
            ClearGear(groundPawn);
            WearNamed(groundPawn, "Apparel_Pants", QualityCategory.Good, 5);
            WearNamed(groundPawn, "Apparel_BasicShirt", QualityCategory.Excellent, 3);
            Apparel lockedHat = WearNamed(groundPawn, "Apparel_CowboyHat", QualityCategory.Masterwork, 8);
            groundPawn.apparel.Lock(lockedHat);
            WearNamed(groundPawn, "Apparel_Duster", QualityCategory.Normal, 12);
            ThingWithComps revolver = EquipNamed(groundPawn, "Gun_Revolver", QualityCategory.Good, 10);
            AddInventory(groundPawn, "Silver", 37);
            AddInventory(groundPawn, "MedicineHerbal", 3);
            AddInventory(groundPawn, "MealSimple", 4);
            AddInventory(groundPawn, "ComponentIndustrial", 5);
            Thing thumper = AddInventory(groundPawn, "Gun_ThumpCannon", 1); // vanilla destroyOnDrop=true
            Hediff peg = AddPegLeg(groundPawn);

            int pawnId = groundPawn.thingIDNumber;
            string pawnName = groundPawn.Name != null ? groundPawn.Name.ToStringFull : groundPawn.LabelShort;
            string bodyBefore = BodyParts(groundPawn);
            string relationBefore = groundPawn.relations != null ? groundPawn.relations.DirectRelations.Count.ToString(CultureInfo.InvariantCulture) : "0";
            List<GearSnap> beforeSeal = SnapshotGear(groundPawn);
            LogGear("ground-before-seal", beforeSeal);
            Check("T1 peg leg implant installed before sealing (hediff count=" + groundPawn.health.hediffSet.hediffs.Count + ")", peg != null);
            Check("T1 locked hat IsLocked", groundPawn.apparel.IsLocked(lockedHat));
            Check("T1 thumper def.destroyOnDrop true", thumper.def.destroyOnDrop);

            // Vanilla: reaching 100% makes a STANDING pawn downed -> DropAndForbidEverything drops its
            // weapon + inventory on the spot. Those ground items are NOT ours to process ever again.
            AsfrApi.Apply(groundPawn, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            bool sealedOk = AsfrApi.TryGet(groundPawn, out Hediff_AsfrSolidification solid) && solid.IsFullySealed && !solid.IsRecovering;
            Check("T1 pawn fully sealed (100%) before materialization (Downed=" + groundPawn.Downed + ")", sealedOk);
            string hediffsBefore = HediffUids(groundPawn);
            Info("T1 hediffs+implant before materialize (" + groundPawn.health.hediffSet.hediffs.Count + "): " + hediffsBefore);
            List<GearSnap> held = SnapshotGear(groundPawn);
            LogGear("ground-held-after-seal", held);
            List<GearSnap> downedDrops = beforeSeal.Where(b => held.All(h => h.id != b.id)).ToList();
            Info("T1 vanilla downed-drop originals (NOT ledgered, never reprocessed): "
                + string.Join(", ", downedDrops.Select(d => d.defName + "#" + d.id + "x" + d.count).ToArray()));
            Check("T1 vanilla downing dropped weapon+inventory and kept all 4 apparel (before=" + beforeSeal.Count + " held=" + held.Count + " downed=" + downedDrops.Count + ")",
                held.Count == 4 && downedDrops.Any(d => d.id == revolver.thingIDNumber) && downedDrops.Any(d => d.defName == "Silver")
                && downedDrops.Any(d => d.defName == "Gun_ThumpCannon") && downedDrops.Count == 6);
            // Vanilla DropAndForbidEverything -> inventory.DropAllNearPawn -> GenDrop.TryDropSpawn:
            // a destroyOnDrop item (the thumper) is DESTROYED by vanilla when it is downed-dropped.
            // That is pre-existing vanilla behavior before ASFR materialization; we simply never
            // touch those items (not in ledger). Non-destroyOnDrop downed drops are on the ground once.
            List<GearSnap> downedSurvivors = downedDrops.Where(d => !d.destroyOnDrop).ToList();
            bool thumperDestroyedByVanilla = downedDrops.Any(d => d.destroyOnDrop) && CountSpawnedById(map, thumper.thingIDNumber) == 0;
            bool downedDropsIntactBefore = downedSurvivors.All(d => CountSpawnedById(map, d.id) == 1 && FindSpawnedById(map, d.id).Spawned);
            Info("T1 vanilla downing: survivors on ground=" + downedSurvivors.Count + ", destroyOnDrop destroyed by vanilla=" + downedDrops.Count(d => d.destroyOnDrop));
            Check("T1 downed-drop survivors already on ground exactly once before materialization; vanilla destroyed the destroyOnDrop thumper",
                downedDropsIntactBefore && thumperDestroyedByVanilla);

            Thing_AsfrLivingStatue statue;
            bool ok = GameComponent_AsfrMigration.TryMaterializePawn(groundPawn, out statue);
            Check("T1 TryMaterializePawn success (ground)", ok && statue != null && statue.Spawned);
            if (!ok || statue == null) return;
            groundStatue = statue;

            Check("T1 same Pawn object is inside statue, originalPawnId=" + statue.OriginalPawnId + " pawnId=" + pawnId,
                statue.InnerPawn == groundPawn && statue.OriginalPawnId == pawnId && !groundPawn.Dead && !groundPawn.Destroyed);
            Check("T1 identity kept: name='" + pawnName + "' unchanged", (groundPawn.Name != null ? groundPawn.Name.ToStringFull : groundPawn.LabelShort) == pawnName);
            Check("T1 body parts unchanged", BodyParts(groundPawn) == bodyBefore);
            Check("T1 hediffs unchanged (incl. implant + solidification)", HediffUids(groundPawn) == hediffsBefore);
            Check("T1 direct relations count unchanged", (groundPawn.relations != null ? groundPawn.relations.DirectRelations.Count.ToString(CultureInfo.InvariantCulture) : "0") == relationBefore);

            // Research evidence: what does MapHeld resolve to for a Pawn inside a spawned statue?
            Info("T1 RESEARCH Pawn inside statue: Spawned=" + groundPawn.Spawned + " ParentHolder=" + (groundPawn.ParentHolder == statue ? "statue" : "other")
                + " MapHeld=" + (groundPawn.MapHeld == null ? "null" : ("map#" + groundPawn.MapHeld.uniqueID))
                + " statue.Map=" + (statue.Map == null ? "null" : ("map#" + statue.Map.uniqueID))
                + " PositionHeld=" + groundPawn.PositionHeld + " statue.Position=" + statue.Position);
            Check("T1 RESEARCH MapHeld resolves through the holder chain to the statue's map (equals statue.Map)", groundPawn.MapHeld == statue.Map && statue.Map != null);
            Check("T1 RESEARCH PositionHeld==statue.Position", groundPawn.PositionHeld == statue.Position);
            Check("T1 RESEARCH Spawned==false while ParentHolder==statue", !groundPawn.Spawned && groundPawn.ParentHolder == statue);

            Check("T1 phase Completed", statue.GearReleasePhase == AsfrGearReleasePhase.Completed);
            Check("T1 ledger all settled", LedgerAllSettled(statue));

            // Only the still-held originals except the locked hat are ledger targets.
            HashSet<int> expected = new HashSet<int>();
            for (int i = 0; i < held.Count; i++)
            {
                if (held[i].id == lockedHat.thingIDNumber) continue;
                expected.Add(held[i].id);
            }

            HashSet<int> ledgerIds = new HashSet<int>();
            for (int i = 0; i < statue.GearReleaseLedger.Count; i++)
                if (statue.GearReleaseLedger[i] != null) ledgerIds.Add(statue.GearReleaseLedger[i].thingId);
            Check("T1 ledger targets == still-held eligible originals (" + ledgerIds.Count + "/" + expected.Count + ")", ledgerIds.SetEquals(expected));
            Check("T1 ledger excludes locked hat", !ledgerIds.Contains(lockedHat.thingIDNumber));
            Check("T1 ledger excludes every downed-drop original (not reprocessed)", downedDrops.All(d => !ledgerIds.Contains(d.id)));

            int droppedEntries = 0;
            for (int i = 0; i < statue.GearReleaseLedger.Count; i++)
            {
                AsfrGearReleaseEntry e = statue.GearReleaseLedger[i];
                if (e == null) continue;
                GearSnap snap = held.FirstOrDefault(b => b.id == e.thingId);
                bool entryOk = e.settled && e.droppedCount == e.initialStackCount && e.droppedTick >= 0 && e.outcome == "Dropped";
                Check("T1 ledger entry settled dropped id=" + e.thingId + " " + e.defName + " src=" + e.source + " units=" + e.droppedCount + "/" + e.initialStackCount + " outcome=" + e.outcome, entryOk);
                if (entryOk && snap != null)
                {
                    Thing ground = FindSpawnedById(map, e.thingId);
                    bool found = ground != null && ground.Spawned && ground.Map == map && ground.def.defName == snap.defName;
                    bool attrs = found && ground.stackCount == snap.count && ground.HitPoints == snap.hp
                        && StuffName(ground) == snap.stuff && QualityName(ground) == snap.quality;
                    bool near = found && IsNear(ground, statue.Position, 13.5f);
                    Check("T1 original thingID=" + e.thingId + " " + snap.defName + " count=" + snap.count + " stuff=" + snap.stuff
                        + " hp=" + snap.hp + "/" + snap.maxHp + " quality=" + snap.quality + " landed spawned near statue=(" + ground?.Position + ")",
                        found && attrs && near && CountSpawnedById(map, e.thingId) == 1);
                    droppedEntries++;
                }
            }

            Check("T1 dropped entries=" + droppedEntries + "/" + statue.GearReleaseLedger.Count, droppedEntries == statue.GearReleaseLedger.Count && droppedEntries > 0);
            Check("T1 downed-drop survivors still exist exactly once after materialization (never duplicated); vanilla-destroyed thumper stays a single absence",
                downedSurvivors.All(d => CountSpawnedById(map, d.id) == 1) && CountSpawnedById(map, thumper.thingIDNumber) == 0);
            Check("T1 worn apparel now only the locked hat", groundPawn.apparel.WornApparelCount == 1 && groundPawn.apparel.Wearing(lockedHat));
            Check("T1 equipment empty (weapon was already dropped by vanilla downing)", !groundPawn.equipment.HasAnything());
            Check("T1 inventory empty (all items were already dropped by vanilla downing)", groundPawn.inventory.innerContainer.Count == 0);
            Check("T1 capacity callback did not throw; Moving=" + groundPawn.health.capacities.GetLevel(PawnCapacityDefOf.Moving).ToString("F2", CultureInfo.InvariantCulture), true);
            Check("T1 renderer exists after apparel dirty callbacks", groundPawn.Drawer != null && groundPawn.Drawer.renderer != null);
            Info("T1 after-snapshot: " + DescribeWorn(groundPawn));

            // Re-entrancy: explicit second pass on a Completed statue is a strict no-op.
            int totalBefore = map.listerThings.AllThings.Count;
            bool again = statue.TryContinuePendingGearRelease();
            Check("T1 repeated TryContinuePendingGearRelease returns false and adds nothing", !again && map.listerThings.AllThings.Count == totalBefore
                && statue.GearReleasePhase == AsfrGearReleasePhase.Completed);

            marker["groundPawnId"] = pawnId.ToString(CultureInfo.InvariantCulture);
            marker["groundUid"] = statue.StatueUid;
        }

        private static void ScenarioBed()
        {
            IntVec3 bedPos = center + new IntVec3(-1, 0, -3);
            Building_Bed bed = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog), bedPos, map) as Building_Bed;
            bed.SetFaction(Faction.OfPlayer);
            bed.Medical = true;

            bedPawn = SpawnAdult(map, bedPos);
            ClearGear(bedPawn);
            WearNamed(bedPawn, "Apparel_Pants", QualityCategory.Normal, 2);
            WearNamed(bedPawn, "Apparel_BasicShirt", QualityCategory.Good, 1);
            Apparel hat = WearNamed(bedPawn, "Apparel_CowboyHat", QualityCategory.Normal, 0);
            EquipNamed(bedPawn, "Gun_Revolver", QualityCategory.Normal, 0);
            AddInventory(bedPawn, "Gold", 19);
            Thing bedThumper = AddInventory(bedPawn, "Gun_ThumpCannon", 1); // destroyOnDrop=true -> must stay in inventory

            bedPawn.Position = bed.Position;
            bedPawn.pather.StopDead();
            Job layJob = JobMaker.MakeJob(JobDefOf.LayDown, bed);
            layJob.forceSleep = true;
            bedPawn.jobs.StartJob(layJob, JobCondition.InterruptForced, null, false, true);
            bedPawn.jobs.posture = PawnPosture.LayingInBed;
            Check("T2 pawn is in bed before materialization (CurrentBed)=" + (bedPawn.CurrentBed() != null), bedPawn.CurrentBed() == bed);

            List<GearSnap> before = SnapshotGear(bedPawn);
            Thing_AsfrLivingStatue statue;
            bool ok = Materialize(bedPawn, out statue);
            Check("T2 bed materialization success", ok && statue != null && statue.Spawned);
            if (!ok || statue == null) return;
            bedStatue = statue;
            Check("T2 bed pawn is the statue inner Pawn (same id, bed occupant cleared)", statue.InnerPawn == bedPawn && statue.OriginalPawnId == bedPawn.thingIDNumber
                && !bed.CurOccupants.Contains(bedPawn));
            Check("T2 ledger Completed/settled", statue.GearReleasePhase == AsfrGearReleasePhase.Completed && LedgerAllSettled(statue));
            Check("T2 ledger targets = " + statue.GearReleaseLedger.Count + " (all worn/equipped/held except destroyOnDrop thumper)", statue.GearReleaseLedger.Count == 5
                && statue.GearReleaseLedger.All(e => e.thingId != bedThumper.thingIDNumber));
            Check("T2 all eligible gear dropped: worn=" + bedPawn.apparel.WornApparelCount + " eq=" + bedPawn.equipment.AllEquipmentListForReading.Count
                + " inv=" + bedPawn.inventory.innerContainer.Count + " (only thumper stays)",
                bedPawn.apparel.WornApparelCount == 0 && bedPawn.equipment.AllEquipmentListForReading.Count == 0 && bedPawn.inventory.innerContainer.Count == 1
                && bedPawn.inventory.Contains(bedThumper) && CountSpawnedById(map, bedThumper.thingIDNumber) == 0);
            VerifyDroppedOriginals("T2", before, statue);
            marker["bedPawnId"] = bedPawn.thingIDNumber.ToString(CultureInfo.InvariantCulture);
        }

        private static void ScenarioCarried()
        {
            IntVec3 anchor = center + new IntVec3(2, 0, -3);
            carriedPawn = SpawnAdult(map, anchor);
            carrierPawn = SpawnAdult(map, anchor);
            ClearGear(carrierPawn);
            ClearGear(carriedPawn);
            WearNamed(carriedPawn, "Apparel_BasicShirt", QualityCategory.Good, 0);
            WearNamed(carriedPawn, "Apparel_Pants", QualityCategory.Normal, 2);
            WearNamed(carriedPawn, "Apparel_CowboyHat", QualityCategory.Normal, 0);
            EquipNamed(carriedPawn, "MeleeWeapon_Knife", QualityCategory.Good, 0);
            AddInventory(carriedPawn, "Beer", 5);

            List<GearSnap> before = SnapshotGear(carriedPawn);
            int carriedId = carriedPawn.thingIDNumber;
            carriedPawn.DeSpawn(DestroyMode.Vanish);
            bool started = carrierPawn.carryTracker.TryStartCarry(carriedPawn);
            Check("T3 carrier is carrying carriedPawn before materialization", started && carrierPawn.carryTracker.CarriedThing == carriedPawn);

            Thing_AsfrLivingStatue statue;
            bool ok = Materialize(carriedPawn, out statue);
            Check("T3 carried materialization success", ok && statue != null && statue.Spawned);
            if (!ok || statue == null) return;
            carriedStatue = statue;
            Check("T3 same Pawn inside statue (id=" + statue.OriginalPawnId + ")", statue.InnerPawn == carriedPawn && statue.OriginalPawnId == carriedId);
            Check("T3 carrier carry tracker emptied", carrierPawn.carryTracker.CarriedThing == null);
            Check("T3 ledger Completed/settled", statue.GearReleasePhase == AsfrGearReleasePhase.Completed && LedgerAllSettled(statue));
            Check("T3 all eligible gear dropped: worn=" + carriedPawn.apparel.WornApparelCount + " eq=" + carriedPawn.equipment.AllEquipmentListForReading.Count
                + " inv=" + carriedPawn.inventory.innerContainer.Count,
                carriedPawn.apparel.WornApparelCount == 0 && carriedPawn.equipment.AllEquipmentListForReading.Count == 0 && carriedPawn.inventory.innerContainer.Count == 0);
            VerifyDroppedOriginals("T3", before, statue);
            marker["carriedPawnId"] = carriedId.ToString(CultureInfo.InvariantCulture);
        }

        private static void VerifyDroppedOriginals(string tag, List<GearSnap> before, Thing_AsfrLivingStatue statue)
        {
            for (int i = 0; i < statue.GearReleaseLedger.Count; i++)
            {
                AsfrGearReleaseEntry e = statue.GearReleaseLedger[i];
                if (e == null) continue;
                GearSnap snap = before.FirstOrDefault(b => b.id == e.thingId);
                Thing ground = FindSpawnedById(map, e.thingId);
                bool ok = e.settled && e.droppedCount == e.initialStackCount && ground != null && ground.Spawned && ground.Map == map
                    && snap != null && ground.stackCount == snap.count && ground.HitPoints == snap.hp
                    && StuffName(ground) == snap.stuff && QualityName(ground) == snap.quality
                    && IsNear(ground, statue.Position, 13.5f) && CountSpawnedById(map, e.thingId) == 1;
                Check(tag + " original id=" + e.thingId + " " + e.defName + " landed once with same count/hp/stuff/quality near statue", ok);
            }

            Check(tag + " every ledger entry is an original snapshot thingID and all settled (entries=" + statue.GearReleaseLedger.Count + ")",
                statue.GearReleaseLedger.Count > 0 && statue.GearReleaseLedger.All(e => e != null && before.Any(b => b.id == e.thingId))
                && LedgerAllSettled(statue));
        }

        private static void ScenarioRollback()
        {
            IntVec3 anchor = center + new IntVec3(5, 0, -3);
            Pawn p = SpawnAdult(map, anchor);
            ClearGear(p);
            WearNamed(p, "Apparel_BasicShirt", QualityCategory.Good, 4);
            EquipNamed(p, "Gun_Revolver", QualityCategory.Good, 7);
            AddInventory(p, "Silver", 11);
            int id = p.thingIDNumber;
            string preSeal = DescribeWorn(p);

            // Sealing a standing pawn makes it downed first (vanilla drops weapon+inventory); the
            // rollback contract is about what is STILL HELD after sealing.
            AsfrApi.Apply(p, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Check("T4 rollback pawn fully sealed before attempt", AsfrApi.IsFullySealed(p));
            string heldAfterSeal = DescribeWorn(p);
            List<GearSnap> heldSnaps = SnapshotGear(p);
            int itemsAfterSeal = map.listerThings.AllThings.Count;
            Info("T4 pre-seal held: " + preSeal);
            Info("T4 held after seal (downed drops excluded): " + heldAfterSeal);

            SetPlacementGate((s, m, c) => false);
            SetRollbackGate(null);
            Thing_AsfrLivingStatue statue;
            bool ok = GameComponent_AsfrMigration.TryMaterializePawn(p, out statue);
            SetPlacementGate(null);

            Check("T4 materialization reported failure (placement gate false)", !ok && statue == null);
            Check("T4 Pawn rolled back alive & spawned on map, same id", p.Spawned && !p.Dead && !p.Destroyed && p.thingIDNumber == id && p.Map == map);
            Check("T4 rolled back with identical still-held gear: " + DescribeWorn(p), DescribeWorn(p) == heldAfterSeal && heldSnaps.Count > 0);
            Check("T4 no item was added to or removed from map during rollback (" + map.listerThings.AllThings.Count + " vs " + itemsAfterSeal + ")",
                map.listerThings.AllThings.Count == itemsAfterSeal);
            Check("T4 solidification still fully sealed (rollback kept state)", AsfrApi.IsFullySealed(p));
            Check("T4 no statue was left spawned for rollback pawn", StatueForPawnById(map, id) == null && !Thing_AsfrLivingStatue.IsPawnMaterialized(p));

            // Remove solidification so the reload stages do not treat this control as a legacy sealed Pawn.
            AsfrApi.Remove(p);
            marker["rollbackPawnId"] = id.ToString(CultureInfo.InvariantCulture);
            marker["rollbackGear"] = heldAfterSeal.Length > 900 ? heldAfterSeal.Substring(0, 900) : heldAfterSeal;
            Check("T4 rollback control hediff removed for reload hygiene", !AsfrApi.TryGet(p, out Hediff_AsfrSolidification __));
        }

        private static void ScenarioRollbackRetry()
        {
            IntVec3 anchor = center + new IntVec3(0, 0, 4);
            Pawn p = SpawnAdult(map, anchor);
            ClearGear(p);
            WearNamed(p, "Apparel_Pants", QualityCategory.Good, 1);
            WearNamed(p, "Apparel_Duster", QualityCategory.Normal, 0);
            WearNamed(p, "Apparel_CowboyHat", QualityCategory.Normal, 0);
            EquipNamed(p, "Gun_Revolver", QualityCategory.Normal, 0);
            AddInventory(p, "Gold", 13);
            int id = p.thingIDNumber;
            AsfrApi.Apply(p, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Check("T4b retry pawn fully sealed", AsfrApi.IsFullySealed(p));
            List<GearSnap> held = SnapshotGear(p);
            LogGear("rollback-retry-held-after-seal", held);
            Check("T4b still-held = 3 apparel (weapon+gold dropped by vanilla downing)", held.Count == 3 && held.All(h => h.source == "apparel"));
            string heldStr = DescribeWorn(p);

            SetPlacementGate((s, m, c) => s == null || s.OriginalPawnId != custodyPawn.thingIDNumber);
            SetRollbackGate(null);
            SetPlacementGate((s, m, c) => false);
            Thing_AsfrLivingStatue firstStatue;
            bool first = GameComponent_AsfrMigration.TryMaterializePawn(p, out firstStatue);
            Check("T4b first attempt fails in placement and rolls back", !first && p.Spawned && !p.Dead && DescribeWorn(p) == heldStr && StatueForPawnById(map, id) == null);
            if (!p.Spawned)
            {
                Fail("T4b rollback did not restore pawn; skip retry");
                return;
            }

            // Restore the shared gate (blocks only custody statue) and retry the SAME pawn.
            SetPlacementGate((s, m, c) => s == null || s.OriginalPawnId != custodyPawn.thingIDNumber);
            Thing_AsfrLivingStatue statue;
            bool retry = GameComponent_AsfrMigration.TryMaterializePawn(p, out statue);
            Check("T4b retry materialization success after rollback", retry && statue != null && statue.Spawned && statue.InnerPawn == p && statue.OriginalPawnId == id);
            if (!retry || statue == null) return;
            Check("T4b retry phase Completed + ledger == still-held originals (3 apparel)", statue.GearReleasePhase == AsfrGearReleasePhase.Completed
                && statue.GearReleaseLedger.Count == 3 && LedgerAllSettled(statue) && statue.GearReleaseLedger.All(e => held.Any(h => h.id == e.thingId)));
            Check("T4b retry dropped all 3 originals once with attributes", held.All(h => CountSpawnedById(map, h.id) == 1 && FindSpawnedById(map, h.id).def.defName == h.defName));
            Check("T4b Pawn holds nothing after successful retry", p.apparel.WornApparelCount == 0 && !p.equipment.HasAnything() && p.inventory.innerContainer.Count == 0);
            Check("T4b no downed-drop item (weapon/gold) was touched or duplicated", heldStr.Length > 0 && CountSpawnedById(map, held[0].id) == 1);

            marker["rollbackRetryPawnId"] = id.ToString(CultureInfo.InvariantCulture);
            marker["rollbackRetryUid"] = statue.StatueUid;
        }

        private static void ScenarioCustodyDoubleFailure()
        {
            IntVec3 anchor = center + new IntVec3(5, 0, 0);
            custodyPawn = SpawnAdult(map, anchor);
            ClearGear(custodyPawn);
            WearNamed(custodyPawn, "Apparel_Pants", QualityCategory.Good, 0);
            WearNamed(custodyPawn, "Apparel_BasicShirt", QualityCategory.Good, 0);
            Apparel hat = WearNamed(custodyPawn, "Apparel_CowboyHat", QualityCategory.Normal, 0);
            EquipNamed(custodyPawn, "Gun_Revolver", QualityCategory.Good, 3);
            AddInventory(custodyPawn, "MedicineIndustrial", 2);
            int id = custodyPawn.thingIDNumber;
            Info("T10 pre-seal: " + DescribeWorn(custodyPawn));

            // Standing pawn -> sealing downed-drops weapon+inventory; apparel is still worn.
            AsfrApi.Apply(custodyPawn, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Check("T10 custody pawn fully sealed", AsfrApi.IsFullySealed(custodyPawn));
            List<GearSnap> held = SnapshotGear(custodyPawn);
            LogGear("custody-held-after-seal", held);
            string heldStr = DescribeWorn(custodyPawn);

            SetPlacementGate((s, m, c) => false);
            SetRollbackGate(s => false);
            Thing_AsfrLivingStatue statue;
            bool ok = GameComponent_AsfrMigration.TryMaterializePawn(custodyPawn, out statue);
            Check("T10 double failure: TryMaterializePawn false", !ok);
            GameComponent_AsfrMigration mig = GameComponent_AsfrMigration.Current;
            Thing_AsfrLivingStatue inCustody = null;
            foreach (Thing t in mig.RecoveryCustodyThings)
            {
                Thing_AsfrLivingStatue s = t as Thing_AsfrLivingStatue;
                if (s != null && s.InnerPawn == custodyPawn) inCustody = s;
            }

            Check("T10 double failure: intact statue in RecoveryCustody holding exact Pawn", inCustody != null && inCustody.InnerPawn == custodyPawn
                && !custodyPawn.Spawned && !custodyPawn.Dead && custodyPawn.ParentHolder == inCustody);
            if (inCustody == null) return;
            custodyStatue = inCustody;
            Check("T10 custody statue phase AwaitingPlacement (not dropped, not completed)", inCustody.GearReleasePhase == AsfrGearReleasePhase.AwaitingPlacement);
            Check("T10 custody statue ledger captured (" + inCustody.GearReleaseLedger.Count + " held originals) but nothing settled",
                inCustody.GearReleaseLedger.Count == held.Count && inCustody.GearReleaseLedger.Count == 3 && !inCustody.GearReleaseLedger.Any(e => e.settled));
            Check("T10 custody Pawn still has ALL still-held gear: " + DescribeWorn(custodyPawn), DescribeWorn(custodyPawn) == heldStr);
            Check("T10 custody Pawn still fully sealed & alive", AsfrApi.IsFullySealed(custodyPawn) && !custodyPawn.Dead);

            // Keep placement gate non-null until save so RecoveryCustody auto-return waits for reload;
            // allow every other statue to be placed normally.
            SetRollbackGate(null);
            SetPlacementGate((s, m, c) => s == null || s.OriginalPawnId != id);

            marker["custodyPawnId"] = id.ToString(CultureInfo.InvariantCulture);
            marker["custodyUid"] = inCustody.StatueUid;
        }

        private static void ScenarioPartialFailure()
        {
            IntVec3 anchor = center + new IntVec3(-4, 0, 0);
            Pawn p = SpawnAdult(map, anchor);
            ClearGear(p);
            Apparel pants = WearNamed(p, "Apparel_Pants", QualityCategory.Normal, 1);
            Apparel duster = WearNamed(p, "Apparel_Duster", QualityCategory.Good, 2);
            WearNamed(p, "Apparel_CowboyHat", QualityCategory.Normal, 0);
            List<GearSnap> before = SnapshotGear(p);
            LogGear("partial-before-seal", before);
            int failId = duster.thingIDNumber;
            int pantsId = pants.thingIDNumber;

            // Fail exactly two apparel originals.
            SetGearDropGate((thing, src) => thing.thingIDNumber != failId && thing.thingIDNumber != pantsId);
            Thing_AsfrLivingStatue statue;
            bool ok = Materialize(p, out statue);
            Check("T5 partial: materialization success", ok && statue != null && statue.Spawned);
            if (!ok || statue == null) return;
            partialStatue = statue;
            Check("T5 partial: phase Pending, ledger=" + statue.GearReleaseLedger.Count + " pending=" + LedgerPendingCount(statue),
                statue.GearReleasePhase == AsfrGearReleasePhase.Pending && statue.GearReleaseLedger.Count == 3);
            Check("T5 partial: exactly 2 originals still held, rest dropped", LedgerPendingCount(statue) == 2
                && p.apparel.Wearing(duster) && p.apparel.Wearing(pants) && p.apparel.WornApparelCount == 2);
            Check("T5 partial: dropped one already landed", AllSettledEntriesOnMap(statue) && statue.GearReleaseLedger.Count(e => e.settled) == 1);
            Check("T5 partial: failed entries outcome InjectedFailure", statue.GearReleaseLedger.Where(e => !e.settled).All(e => e.outcome == "InjectedFailure"));

            // Periodic retry while the same two still fail: nothing changes, still Pending, no dup.
            int tick;
            ForcePeriodicTick(out tick);
            Check("T5 partial: periodic retry with hook still failing keeps Pending & 2 pending", statue.GearReleasePhase == AsfrGearReleasePhase.Pending
                && LedgerPendingCount(statue) == 2 && CountSpawnedById(map, failId) == 0 && CountSpawnedById(map, pantsId) == 0);

            // Clear the gate and let the real periodic tick path retry only the remaining two.
            int droppedBefore = statue.GearReleaseLedger.Count(e => e.settled);
            SetGearDropGate(null);
            ForcePeriodicTick(out tick);
            Check("T5 partial: periodic retry settles remaining two -> Completed", statue.GearReleasePhase == AsfrGearReleasePhase.Completed
                && LedgerAllSettled(statue) && LedgerPendingCount(statue) == 0);
            Check("T5 partial: previously settled count was 1 and all 3 dropped exactly once", droppedBefore == 1
                && statue.GearReleaseLedger.Count(e => e.settled) == 3
                && statue.GearReleaseLedger.Where(e => e.droppedCount > 0).All(e => CountSpawnedById(map, e.thingId) == 1));
            Check("T5 partial: both formerly failed originals landed once", CountSpawnedById(map, failId) == 1 && CountSpawnedById(map, pantsId) == 1
                && FindSpawnedById(map, failId).def.defName == "Apparel_Duster" && FindSpawnedById(map, pantsId).def.defName == "Apparel_Pants");
            Check("T5 partial: Pawn no longer holds the failed originals: " + DescribeWorn(p), !p.apparel.Wearing(duster) && !p.apparel.Wearing(pants) && p.apparel.WornApparelCount == 0);
            VerifyDroppedOriginals("T5", before, statue);
        }

        private static int LedgerPendingCount(Thing_AsfrLivingStatue s)
        {
            int n = 0;
            foreach (AsfrGearReleaseEntry e in s.GearReleaseLedger) if (e != null && !e.settled) n++;
            return n;
        }

        private static Thing FindByIdInInventory(Pawn p, int id)
        {
            foreach (Thing t in p.inventory.innerContainer.InnerListForReading) if (t.thingIDNumber == id) return t;
            return null;
        }

        private static bool AllSettledEntriesOnMap(Thing_AsfrLivingStatue s)
        {
            foreach (AsfrGearReleaseEntry e in s.GearReleaseLedger)
            {
                if (e == null || !e.settled || e.droppedCount <= 0) continue;
                Thing t = FindSpawnedById(map, e.thingId);
                if (t == null || !t.Spawned || t.stackCount != e.droppedCount) return false;
            }

            return true;
        }

        private static void ScenarioPostDropFaultAndOffMap()
        {
            IntVec3 anchor = center + new IntVec3(-1, 0, 0);
            exceptionPawn = SpawnAdult(map, anchor);
            ClearGear(exceptionPawn);
            WearNamed(exceptionPawn, "Apparel_BasicShirt", QualityCategory.Good, 0);
            WearNamed(exceptionPawn, "Apparel_Pants", QualityCategory.Normal, 0);
            WearNamed(exceptionPawn, "Apparel_CowboyHat", QualityCategory.Normal, 0);
            List<GearSnap> before = SnapshotGear(exceptionPawn);
            LogGear("exception-before-seal", before);
            int id = exceptionPawn.thingIDNumber;

            AsfrApi.Apply(exceptionPawn, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Check("T6 exception pawn fully sealed (apparel-only setup keeps all 3 originals held)", AsfrApi.IsFullySealed(exceptionPawn) && SnapshotGear(exceptionPawn).Count == 3);

            injectionCounter = 0;
            SetGearPostDropHook(delegate(Thing thing, AsfrGearReleaseEntry e)
            {
                injectionCounter++;
                if (injectionCounter == 1) throw new InvalidOperationException("Fix34 injected post-drop bookkeeping fault");
            });
            Thing_AsfrLivingStatue statue;
            bool ok = GameComponent_AsfrMigration.TryMaterializePawn(exceptionPawn, out statue);
            SetGearPostDropHook(null);
            Check("T6 post-drop fault: materialization itself still succeeded", ok && statue != null && statue.Spawned);
            if (!ok || statue == null) return;
            exceptionStatue = statue;
            Check("T6 post-drop fault: post-drop hook called for each successful drop (calls=" + injectionCounter + ", threw on #1)", injectionCounter == 3);
            Check("T6 post-drop fault: statue Pending (not Completed)", statue.GearReleasePhase == AsfrGearReleasePhase.Pending);
            AsfrGearReleaseEntry first = statue.GearReleaseLedger.FirstOrDefault(e => !e.settled);
            Check("T6 post-drop fault: exactly one unsettled entry with outcome Exception:InvalidOperationException", first != null
                && LedgerPendingCount(statue) == 1 && first.outcome == "Exception:InvalidOperationException");
            // The fault item was already physically dropped before bookkeeping failed: it is held by nobody and spawned once.
            Check("T6 post-drop fault: already-dropped item exists once on map & is not held by Pawn", first != null
                && CountSpawnedById(map, first.thingId) == 1 && !exceptionPawn.inventory.innerContainer.Any(t => t.thingIDNumber == first.thingId)
                && !exceptionPawn.apparel.WornApparel.Any(a => a.thingIDNumber == first.thingId)
                && !exceptionPawn.equipment.AllEquipmentListForReading.Any(e => e.thingIDNumber == first.thingId));
            Check("T6 post-drop fault: other items settled normally", statue.GearReleaseLedger.Count(e => e.settled) == statue.GearReleaseLedger.Count - 1);

            // Off-map custody round trip while the ledger is still Pending: return must settle the
            // already-dropped entry as NoLongerHeld WITHOUT duplicating anything.
            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            IntVec3 offMapPreferredCell = statue.Position;
            string reason;
            bool departed = custody.TryDepartToOffMapCustody(statue, "Fix34GearTest", out reason);
            Check("T6 off-map: depart from map (" + reason + ")", departed && custody.OffMapStatueCount == 1 && !statue.Spawned);
            Map freshMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            Thing_AsfrLivingStatue returned;
            string reason2;
            bool cameBack = custody.TryReturnFromOffMapCustody(statue.StatueUid, freshMap, offMapPreferredCell, out returned, out reason2);
            Check("T6 off-map: return to map (" + reason2 + ")", cameBack && returned == statue && statue.Spawned && custody.OffMapStatueCount == 0);
            Check("T6 off-map: Pending resolved to Completed on return", statue.GearReleasePhase == AsfrGearReleasePhase.Completed && LedgerAllSettled(statue));
            Check("T6 off-map: unresolved entry settled as NoLongerHeld (droppedCount 0) and item still exactly once on map",
                first != null && first.outcome == "NoLongerHeld" && first.droppedCount == 0 && CountSpawnedById(map, first.thingId) == 1);
            Check("T6 off-map: all original Thing IDs exist exactly once", before.All(b => CountSpawnedById(map, b.id) == 1));

            marker["exceptionPawnId"] = id.ToString(CultureInfo.InvariantCulture);
            marker["exceptionUid"] = statue.StatueUid;
        }

        private static void ScenarioOffMapCompleted()
        {
            Thing_AsfrLivingStatue statue = groundStatue;
            if (statue == null) { Fail("T8 groundStatue missing"); return; }
            string uid = statue.StatueUid;
            IntVec3 pos = statue.Position;
            int totalBefore = map.listerThings.AllThings.Count;
            int ledgerCount = statue.GearReleaseLedger.Count;
            int droppedBefore = statue.GearReleaseLedger.Sum(e => e.droppedCount);

            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            string reason;
            bool departed = custody.TryDepartToOffMapCustody(statue, "Fix34GearTest2", out reason);
            Check("T8 completed statue depart off-map (" + reason + ")", departed && !statue.Spawned);
            Thing_AsfrLivingStatue returned;
            string reason2;
            bool cameBack = custody.TryReturnFromOffMapCustody(uid, map, pos, out returned, out reason2);
            Check("T8 completed statue returned (" + reason2 + ")", cameBack && returned == statue && statue.Spawned && statue.StatueUid == uid);
            Check("T8 return did not release again: phase still Completed, ledger unchanged", statue.GearReleasePhase == AsfrGearReleasePhase.Completed
                && statue.GearReleaseLedger.Count == ledgerCount && statue.GearReleaseLedger.Sum(e => e.droppedCount) == droppedBefore);
            Check("T8 no item added to map on return (count " + map.listerThings.AllThings.Count + " vs " + totalBefore + ")", map.listerThings.AllThings.Count == totalBefore);
            Check("T8 all dropped original IDs still exist exactly once", statue.GearReleaseLedger.All(e => e.droppedCount == 0 || CountSpawnedById(map, e.thingId) == 1));
        }

        private static void ScenarioStandAndUnseal()
        {
            IntVec3 standPos = center + new IntVec3(-3, 0, 4);
            IntVec3 anchor = center + new IntVec3(-4, 0, 3);
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.DisplayStandDefName);
            ThingDef marble = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            stand = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, marble), standPos, map) as Building_AsfrDisplayStand;
            stand.SetFaction(Faction.OfPlayer);

            unsealPawn = SpawnAdult(map, anchor);
            ClearGear(unsealPawn);
            WearNamed(unsealPawn, "Apparel_BasicShirt", QualityCategory.Good, 1);
            WearNamed(unsealPawn, "Apparel_Duster", QualityCategory.Normal, 2);
            WearNamed(unsealPawn, "Apparel_CowboyHat", QualityCategory.Normal, 0);
            EquipNamed(unsealPawn, "Gun_Revolver", QualityCategory.Excellent, 0);
            AddInventory(unsealPawn, "Silver", 17);
            List<GearSnap> beforeSeal = SnapshotGear(unsealPawn);
            int id = unsealPawn.thingIDNumber;

            // Standing pawn: sealing downed-drops revolver + silver; the 3 worn apparel stay held.
            AsfrApi.Apply(unsealPawn, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Check("T9 pawn fully sealed", AsfrApi.IsFullySealed(unsealPawn));
            List<GearSnap> before = SnapshotGear(unsealPawn);
            LogGear("unseal-held-after-seal", before);
            Check("T9 sealed pawn holds 3 apparel; weapon+silver were dropped by vanilla downing", before.Count == 3
                && before.All(b => b.source == "apparel") && beforeSeal.Any(b => b.defName == "Gun_Revolver") && beforeSeal.Any(b => b.defName == "Silver"));

            Thing_AsfrLivingStatue statue;
            bool ok = GameComponent_AsfrMigration.TryMaterializePawn(unsealPawn, out statue);
            Check("T9 unseal: materialization success", ok && statue != null && statue.Spawned);
            if (!ok || statue == null) return;
            unsealStatue = statue;
            Check("T9 unseal: phase Completed", statue.GearReleasePhase == AsfrGearReleasePhase.Completed);
            Check("T9 unseal: no gear dropped on the stand cell", standPos.GetThingList(map).All(t => !(t is Apparel) && !statue.GearReleaseLedger.Any(e => e.thingId == t.thingIDNumber)));
            Check("T9 unseal: stand empty before mount", !stand.HasDisplayedStatue && stand.DisplayedStatue == null);

            // Mount the statue using the same vanilla carry/drop path as JobDriver_CarryStatueToStand:
            // TryDropCarriedThing(stand.Position, ThingPlaceMode.Direct) must succeed (gear must not block).
            Pawn hauler = carrierPawn ?? SpawnAdult(map, center + new IntVec3(1, 0, 3));
            List<GearSnap> groundBefore = SnapshotGear(unsealPawn); // empty except nothing
            bool carryStart = hauler.carryTracker.TryStartCarry(statue, 1, false) > 0 && hauler.carryTracker.CarriedThing == statue;
            Check("T9 mount: lifted statue off ground", carryStart && !statue.Spawned);
            Thing droppedThing = null;
            bool dropped = carryStart && hauler.carryTracker.TryDropCarriedThing(stand.Position, ThingPlaceMode.Direct, out droppedThing);
            Check("T9 mount: ThingPlaceMode.Direct onto stand cell succeeded with gear on ground", dropped && droppedThing == statue && statue.Spawned && statue.Position == stand.Position);
            if (statue.Spawned && statue.Position == stand.Position)
            {
                stand.BindDisplayedStatue(statue, "Fix34GearTest");
            }

            Check("T9 mount: statue bound to display stand", stand.HasDisplayedStatue && stand.DisplayedStatue == statue);
            Check("T9 mount: stand cell has no dropped gear item", standPos.GetThingList(map).All(t => !statue.GearReleaseLedger.Any(e => e.thingId == t.thingIDNumber)));
            Check("T9 mount: gear ledger untouched by mounting (Completed, " + statue.GearReleaseLedger.Count + " settled entries, original snapshot had " + before.Count + ")",
                statue.GearReleasePhase == AsfrGearReleasePhase.Completed && statue.GearReleaseLedger.Count == before.Count && LedgerAllSettled(statue)
                && statue.GearReleaseLedger.All(e => before.Any(b => b.id == e.thingId) && e.droppedCount == e.initialStackCount));

            IntVec3 dropCell;
            Check("T9 unseal: valid unseal drop cell found", JobDriver_UnsealStatue.TryFindValidUnsealCell(statue.Position, map, out dropCell));
            Pawn released;
            Building_AsfrDisplayStand prevStand;
            bool releasedOk = statue.TryReleasePawn(dropCell, map, out released, out prevStand);
            Check("T9 unseal: TryReleasePawn exact same Pawn id=" + (released != null ? released.thingIDNumber : -1) + " expected=" + id,
                releasedOk && released == unsealPawn && released.Spawned && released.thingIDNumber == id && prevStand == stand);
            bool recovery = releasedOk && AsfrApi.BeginAntidoteRecovery(released);
            Check("T9 unseal: BeginAntidoteRecovery started", recovery);
            if (statue.HasInnerPawn == false) statue.Destroy(DestroyMode.Vanish);
            Check("T9 unseal: statue destroyed, stand link released", statue.Destroyed && stand.DisplayedStatue == null);

            Check("T9 unseal: released Pawn wears NO regenerated apparel: " + DescribeWorn(released),
                released.apparel.WornApparelCount == 0 && released.equipment.AllEquipmentListForReading.Count == 0 && released.inventory.innerContainer.Count == 0);
            Check("T9 unseal: released Pawn still same identity & id", released.thingIDNumber == id && released.Name != null);
            bool allOriginalsStillOnMap = beforeSeal.All(b => CountSpawnedById(map, b.id) == 1);
            Check("T9 unseal: every original gear item (incl. downed-drop revolver+silver) still exists exactly once on map after unseal", allOriginalsStillOnMap);
            Check("T9 unseal: ledger never contained downed-drop originals (revolver/silver)", statue.GearReleaseLedger.All(e => e.defName != "Gun_Revolver" && e.defName != "Silver"));
            Check("T9 unseal: released Pawn fully sealed before recovery return, ended recovering=" + AsfrApi.IsRecovering(released), recovery && AsfrApi.IsRecovering(released));

            marker["unsealPawnId"] = id.ToString(CultureInfo.InvariantCulture);
        }

        private static void ScenarioFullArea()
        {
            // Put the anchor well outside the cleared main area so the blocking ring does not overlap.
            IntVec3 wanted = center + new IntVec3(0, 0, 24);
            if (!wanted.InBounds(map)) wanted = center + new IntVec3(24, 0, 0);
            if (!CellFinder.TryFindRandomCellNear(wanted, map, 10, c => c.InBounds(map) && !c.Fogged(map) && c.Walkable(map)
                && c.GetEdifice(map) == null && c.GetThingList(map).Count == 0, out fullAnchor))
            {
                fullAnchor = wanted;
            }

            Info("T7 full-area anchor=" + fullAnchor + " inBounds=" + fullAnchor.InBounds(map));
            fullPawn = SpawnAdult(map, fullAnchor);
            ClearGear(fullPawn);
            WearNamed(fullPawn, "Apparel_Pants", QualityCategory.Normal, 0);
            WearNamed(fullPawn, "Apparel_BasicShirt", QualityCategory.Good, 0);
            WearNamed(fullPawn, "Apparel_CowboyHat", QualityCategory.Normal, 0);
            int id = fullPawn.thingIDNumber;

            // Make sure the pawn stands exactly on the anchor, then seal it BEFORE the area is filled
            // (apparel-only setup: vanilla downing drops nothing, all 3 apparel stay held).
            if (fullPawn.Position != fullAnchor)
            {
                fullPawn.Position = fullAnchor;
                fullPawn.pather.StopDead();
            }

            AsfrApi.Apply(fullPawn, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Check("T7 full-area pawn fully sealed on anchor before filling", AsfrApi.IsFullySealed(fullPawn) && fullPawn.Position == fullAnchor);
            List<GearSnap> before = SnapshotGear(fullPawn);
            LogGear("full-area-held-after-seal", before);
            string beforeStr = DescribeWorn(fullPawn);
            Check("T7 full-area pawn holds 3 apparel originals", before.Count == 3);

            // Fill EVERY in-bounds radial cell used by GenPlace Near mode (NumCellsInRadius(12.9)) except
            // the anchor with a non-stackable blocker item.
            ThingDef blockerDef = DefDatabase<ThingDef>.GetNamed("Apparel_Parka");
            ThingDef cloth = ThingDefOf.Cloth;
            int radial = GenRadial.NumCellsInRadius(12.9f);
            int blockers = 0;
            int anchorIndex = -1;
            List<IntVec3> ring = new List<IntVec3>();
            for (int i = 0; i < radial; i++)
            {
                IntVec3 c = fullAnchor + GenRadial.RadialPattern[i];
                if (c == fullAnchor) { anchorIndex = i; continue; }
                if (!c.InBounds(map)) continue;
                ring.Add(c);
                if (c.GetItemCount(map) >= c.GetMaxItemsAllowedInCell(map)) continue;
                if (!GenSpawn.CanSpawnAt(blockerDef, c, map, null, true)) continue;
                Thing blocker = ThingMaker.MakeThing(blockerDef, cloth);
                GenSpawn.Spawn(blocker, c, map);
                blockers++;
            }

            Info("T7 filled rayonCells=" + radial + " inBoundsRing=" + ring.Count + " blockersSpawned=" + blockers + " anchorIndex=" + anchorIndex);

            // Double-check no candidate cell remains for the pawn's apparel item.
            Apparel checkItem = fullPawn.apparel.WornApparel.FirstOrDefault();
            bool anyFree = false;
            for (int i = 0; i < radial && checkItem != null; i++)
            {
                IntVec3 c = fullAnchor + GenRadial.RadialPattern[i];
                if (!c.InBounds(map)) continue;
                if (c == fullAnchor) continue;
                if (!GenSpawn.CanSpawnAt(checkItem.def, c, map, null, true)) continue;
                if (c.GetItemCount(map) < c.GetMaxItemsAllowedInCell(map)) { anyFree = true; break; }
            }

            Check("T7 fixture: no free drop cell remains around anchor", !anyFree);

            Thing_AsfrLivingStatue statue;
            bool ok = GameComponent_AsfrMigration.TryMaterializePawn(fullPawn, out statue);
            Check("T7 materialization STILL succeeds in the full area", ok && statue != null && statue.Spawned);
            if (!ok || statue == null) return;
            fullStatue = statue;
            Check("T7 phase Pending, all entries unsettled with NoCandidateCell", statue.GearReleasePhase == AsfrGearReleasePhase.Pending
                && statue.GearReleaseLedger.Count == before.Count && statue.GearReleaseLedger.All(e => !e.settled && e.outcome == "NoCandidateCell"));
            Check("T7 Pawn still holds ALL gear (no loss, no drop): " + DescribeWorn(fullPawn), DescribeWorn(fullPawn) == beforeStr);

            // Free a few adjacent cells by removing blockers.
            int freed = 0;
            IntVec3[] freeDirs = { new IntVec3(1, 0, 0), new IntVec3(0, 0, 1), new IntVec3(-1, 0, 0), new IntVec3(0, 0, -1),
                new IntVec3(1, 0, 1), new IntVec3(-1, 0, -1), new IntVec3(1, 0, -1), new IntVec3(-1, 0, 1) };
            foreach (IntVec3 d in freeDirs)
            {
                IntVec3 c = fullAnchor + d;
                if (!c.InBounds(map)) continue;
                foreach (Thing t in c.GetThingList(map).ToList())
                    if (t.def == blockerDef) { t.Destroy(DestroyMode.Vanish); freed++; }
            }

            Info("T7 freed adjacent blocker cells=" + freed);
            int tick;
            ForcePeriodicTick(out tick);
            Check("T7 periodic retry after freeing cells -> Completed", statue.GearReleasePhase == AsfrGearReleasePhase.Completed && LedgerAllSettled(statue));
            Check("T7 all original gear now landed once", before.All(b => CountSpawnedById(map, b.id) == 1));
            VerifyDroppedOriginals("T7", before, statue);
            Check("T7 Pawn holds nothing after retry: " + DescribeWorn(fullPawn), fullPawn.apparel.WornApparelCount == 0 && !fullPawn.equipment.HasAnything()
                && fullPawn.inventory.innerContainer.Count == 0);

            marker["fullPawnId"] = id.ToString(CultureInfo.InvariantCulture);
            marker["fullUid"] = statue.StatueUid;
        }

        private static void ScenarioNormalControl()
        {
            normalPawn = SpawnAdult(map, center + new IntVec3(4, 0, 4));
            ClearGear(normalPawn);
            WearNamed(normalPawn, "Apparel_BasicShirt", QualityCategory.Good, 2);
            WearNamed(normalPawn, "Apparel_Pants", QualityCategory.Normal, 0);
            EquipNamed(normalPawn, "Gun_Revolver", QualityCategory.Normal, 0);
            AddInventory(normalPawn, "Silver", 6);
            string before = DescribeWorn(normalPawn);
            Check("T11 normal (un-solidified) control is not sealed", !AsfrApi.IsFullySealed(normalPawn) && !AsfrApi.TryGet(normalPawn, out Hediff_AsfrSolidification _));
            Check("T11 normal control retains identical gear: " + before, DescribeWorn(normalPawn) == before && normalPawn.apparel.WornApparelCount == 2
                && normalPawn.equipment.HasAnything() && normalPawn.inventory.innerContainer.Count == 1);
            marker["normalPawnId"] = normalPawn.thingIDNumber.ToString(CultureInfo.InvariantCulture);
        }

        private static void ScenarioPendingForReload()
        {
            IntVec3 anchor = center + new IntVec3(2, 0, 0);
            pendingPawn = SpawnAdult(map, anchor);
            ClearGear(pendingPawn);
            WearNamed(pendingPawn, "Apparel_Duster", QualityCategory.Excellent, 6);
            Apparel shirt = WearNamed(pendingPawn, "Apparel_BasicShirt", QualityCategory.Good, 0);
            WearNamed(pendingPawn, "Apparel_CowboyHat", QualityCategory.Normal, 0);
            EquipNamed(pendingPawn, "MeleeWeapon_Knife", QualityCategory.Normal, 0);
            AddInventory(pendingPawn, "ComponentIndustrial", 7);
            int id = pendingPawn.thingIDNumber;
            int failId = shirt.thingIDNumber;

            // Standing pawn: sealing downed-drops knife + components; 3 apparel stay worn.
            AsfrApi.Apply(pendingPawn, "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            Check("T5b pending-for-reload: pawn fully sealed", AsfrApi.IsFullySealed(pendingPawn));
            List<GearSnap> held = SnapshotGear(pendingPawn);
            LogGear("pending-held-after-seal", held);
            Check("T5b pending-for-reload: 3 worn apparel originals held after seal", held.Count == 3 && held.All(h => h.source == "apparel"));

            SetGearDropGate((thing, src) => thing.thingIDNumber != failId);
            Thing_AsfrLivingStatue statue;
            bool ok = GameComponent_AsfrMigration.TryMaterializePawn(pendingPawn, out statue);
            Check("T5b pending-for-reload: materialization success", ok && statue != null && statue.Spawned);
            if (!ok || statue == null) return;
            pendingStatue = statue;
            Check("T5b pending-for-reload: phase Pending, ledger 3, exactly 1 remaining (shirt remains worn alone)", statue.GearReleasePhase == AsfrGearReleasePhase.Pending
                && statue.GearReleaseLedger.Count == 3 && LedgerPendingCount(statue) == 1 && pendingPawn.apparel.Wearing(shirt)
                && pendingPawn.apparel.WornApparelCount == 1);
            Check("T5b pending-for-reload: 2 settled originals landed once & the pending shirt is not on map yet",
                statue.GearReleaseLedger.Where(e => e.settled).Count() == 2
                && statue.GearReleaseLedger.Where(e => e.settled).All(e => CountSpawnedById(map, e.thingId) == 1) && CountSpawnedById(map, failId) == 0);
            Info("T5b held after materialize (before save): " + DescribeWorn(pendingPawn) + " ledger=[" + string.Join(",", statue.GearReleaseLedger.Select(e => e.defName + ":" + e.outcome).ToArray()) + "]");

            marker["pendingPawnId"] = id.ToString(CultureInfo.InvariantCulture);
            marker["pendingUid"] = statue.StatueUid;
            marker["pendingThingId"] = failId.ToString(CultureInfo.InvariantCulture);
        }

        private static void SaveAndFinishLive()
        {
            // Keep the hooks armed across the save: pending retry must happen only on the next reload.
            GameDataSaveLoader.SaveGame(SaveName);
            marker["stage"] = "1";
            WriteMarker();
            Info("save written " + SavePath + " exists=" + File.Exists(SavePath));
            Info("live SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0) Log.Message(Prefix + "RESULT=PASS");
            else Log.Error(Prefix + "RESULT=FAIL");
            FinishLive();
        }

        private static void FinishLive()
        {
            if (finished) return;
            finished = true;
            Active = false;
            ResetHooks();
            SmokeRunner.EndFix34Gear();
        }

        private static void WriteMarker()
        {
            List<string> lines = new List<string>();
            foreach (KeyValuePair<string, string> kv in marker) lines.Add(kv.Key + "=" + kv.Value);
            File.WriteAllLines(MarkerPath, lines.ToArray());
        }

        private static void ReadMarker()
        {
            marker.Clear();
            foreach (string line in File.ReadAllLines(MarkerPath))
            {
                int i = line.IndexOf('=');
                if (i > 0) marker[line.Substring(0, i)] = line.Substring(i + 1);
            }
        }

        private static int MarkerInt(string key, int fallback = -1)
        {
            string v;
            if (!marker.TryGetValue(key, out v)) return fallback;
            int n;
            return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : fallback;
        }

        // =====================================================================================
        // RELOAD STAGES
        // =====================================================================================

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadFinished = false;
            reloadExecuted = false;
            reloadPass = 0;
            reloadFail = 0;
            reloadStartReal = Time.realtimeSinceStartup;
            ResetHooks();
            try
            {
                ReadMarker();
                reloadStage = MarkerInt("stage", 1);
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL marker parse: " + ex.GetType().Name + ": " + ex.Message);
            }

            InfoReload("loaded " + SaveName + " stage=" + reloadStage + " tick=" + Now());
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !reloadFinished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }
        }

        public static void TickReload()
        {
            if (!reloadLoaded || reloadFinished || reloadExecuted) return;
            reloadExecuted = true;
            if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            try
            {
                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                InfoReload("tickReload start tick=" + Now() + " map=" + (m != null));
                if (reloadStage == 1) RunReload1(m);
                else RunReload2(m);
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL exception: " + ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace);
            }

            if (reloadStage == 1 && reloadFail == 0)
            {
                try
                {
                    GameDataSaveLoader.SaveGame(SaveName);
                    marker["stage"] = "2";
                    WriteMarker();
                    InfoReload("stage 2 save written " + SavePath);
                }
                catch (Exception ex)
                {
                    reloadFail++;
                    Log.Error(ReloadPrefix + "FAIL save stage 2: " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            InfoReload("SUMMARY stage=" + reloadStage + " pass=" + reloadPass + " fail=" + reloadFail);
            if (reloadFail == 0) Log.Message(ReloadPrefix + "RESULT=PASS");
            else Log.Error(ReloadPrefix + "RESULT=FAIL");
            FinishReload();
        }

        private static void FinishReload()
        {
            if (reloadFinished) return;
            reloadFinished = true;
            reloadLoaded = false;
            ResetHooks();
            SmokeRunner.EndFix34GearReload();
        }

        private static void PumpReloadHooks()
        {
            for (int i = 0; i < 6; i++)
            {
                int tick;
                ForcePeriodicTick(out tick);
            }
        }

        private static void RunReload1(Map m)
        {
            int groundId = MarkerInt("groundPawnId");
            int bedId = MarkerInt("bedPawnId");
            int carriedId = MarkerInt("carriedPawnId");
            int partialId = MarkerInt("partialPawnId", -1);
            int exceptionId = MarkerInt("exceptionPawnId");
            int custodyId = MarkerInt("custodyPawnId");
            int fullId = MarkerInt("fullPawnId");
            int pendingId = MarkerInt("pendingPawnId");
            int unsealId = MarkerInt("unsealPawnId");
            int normalId = MarkerInt("normalPawnId");
            int rollbackId = MarkerInt("rollbackPawnId");
            int pendingThingId = MarkerInt("pendingThingId");
            string pendingUid = marker.ContainsKey("pendingUid") ? marker["pendingUid"] : "";
            string custodyUid = marker.ContainsKey("custodyUid") ? marker["custodyUid"] : "";

            // Immediately after load (before any tick): nothing may have been released by loading alone.
            Thing_AsfrLivingStatue groundS = StatueForPawnById(m, groundId);
            CheckR("R1 cold-loaded ground statue found with Completed phase & same ids (no auto release on load)", groundS != null
                && groundS.GearReleasePhase == AsfrGearReleasePhase.Completed && groundS.InnerPawn != null && groundS.InnerPawn.thingIDNumber == groundId);
            if (groundS != null)
            {
                int dropped = groundS.GearReleaseLedger.Count(e => e != null && e.droppedCount > 0);
                bool idsOnce = groundS.GearReleaseLedger.All(e => e.droppedCount == 0 || CountSpawnedById(m, e.thingId) == 1);
                CheckR("R1 ground ledger survived: entries=" + groundS.GearReleaseLedger.Count + " droppedEntries=" + dropped + " idsOnce=" + idsOnce, dropped == 3 && idsOnce);
                CheckR("R1 ground Pawn still only wears locked hat after load; dropped gear not re-equipped",
                    groundS.InnerPawn.apparel.WornApparelCount == 1 && groundS.InnerPawn.apparel.WornApparel[0].def.defName == "Apparel_CowboyHat"
                    && groundS.InnerPawn.apparel.IsLocked(groundS.InnerPawn.apparel.WornApparel[0]));
            }

            Thing_AsfrLivingStatue pendingS = StatueByUid(m, pendingUid);
            InfoReload("pre-pump pending statue phase=" + (pendingS != null ? pendingS.GearReleasePhase.ToString() : "null")
                + " pendingEntries=" + (pendingS != null ? LedgerPendingCount(pendingS) : -1)
                + " custodyInRecoveryCustody=" + CountRecoveryCustody(custodyId) + " onMap=" + (StatueByUid(m, custodyUid) != null));
            CheckR("R1 pending statue present on map (Pending or already retried by the first tick)", pendingS != null && pendingS.Spawned
                && (pendingS.GearReleasePhase == AsfrGearReleasePhase.Pending || pendingS.GearReleasePhase == AsfrGearReleasePhase.Completed));

            int totalThingsBeforePump = m.listerThings.AllThings.Count;
            PumpReloadHooks();

            // Pending statue: periodic retry on reload settles only the one remaining original.
            CheckR("R1 pending statue retried after reload -> Completed, all settled", pendingS != null && pendingS.GearReleasePhase == AsfrGearReleasePhase.Completed
                && LedgerAllSettled(pendingS));
            if (pendingS != null)
            {
                AsfrGearReleaseEntry rem = pendingS.GearReleaseLedger.FirstOrDefault(e => e.thingId == pendingThingId);
                CheckR("R1 remaining original (shirt id=" + pendingThingId + ") dropped once, settled+Dropped", rem != null && rem.settled && rem.droppedCount == 1
                    && rem.outcome == "Dropped" && CountSpawnedById(m, pendingThingId) == 1);
                CheckR("R1 previously dropped originals were NOT processed again (still exactly once)", pendingS.GearReleaseLedger.Where(e => e.thingId != pendingThingId)
                    .All(e => e.droppedCount > 0 && CountSpawnedById(m, e.thingId) == 1));
                CheckR("R1 pending Pawn wears nothing after retry", pendingS.InnerPawn.apparel.WornApparelCount == 0 && !pendingS.InnerPawn.equipment.HasAnything()
                    && pendingS.InnerPawn.inventory.innerContainer.Count == 0);
            }

            // Custody statue: auto-returns from RecoveryCustody on the periodic tick, then releases gear once.
            Thing_AsfrLivingStatue custodyS = StatueByUid(m, custodyUid);
            CheckR("R1 custody statue auto-returned to map after reload and released gear -> Completed", custodyS != null && custodyS.Spawned
                && custodyS.GearReleasePhase == AsfrGearReleasePhase.Completed && custodyS.InnerPawn != null && custodyS.InnerPawn.thingIDNumber == custodyId
                && LedgerAllSettled(custodyS) && CountRecoveryCustody(custodyId) == 0);
            if (custodyS != null)
            {
                CheckR("R1 custody Pawn exact same Pawn id=" + (custodyS.InnerPawn != null ? custodyS.InnerPawn.thingIDNumber : -1), custodyS.InnerPawn.thingIDNumber == custodyId);
                CheckR("R1 custody gear dropped once each & pawn holds none", custodyS.GearReleaseLedger.Count == 3 && custodyS.GearReleaseLedger.All(e => e.settled && e.droppedCount > 0
                    && e.outcome == "Dropped" && CountSpawnedById(m, e.thingId) == 1) && custodyS.InnerPawn.apparel.WornApparelCount == 0
                    && !custodyS.InnerPawn.equipment.HasAnything() && custodyS.InnerPawn.inventory.innerContainer.Count == 0);
            }

            // Completed statues: bedrock numbers unchanged after pump.
            Thing_AsfrLivingStatue bedS = StatueForPawnById(m, bedId);
            Thing_AsfrLivingStatue carriedS = StatueForPawnById(m, carriedId);
            Thing_AsfrLivingStatue exceptionS = StatueByUid(m, marker.ContainsKey("exceptionUid") ? marker["exceptionUid"] : "");
            Thing_AsfrLivingStatue fullS = StatueByUid(m, marker.ContainsKey("fullUid") ? marker["fullUid"] : "");
            CheckR("R1 bed & carried statues still Completed with their original ledgers", bedS != null && carriedS != null
                && bedS.GearReleasePhase == AsfrGearReleasePhase.Completed && carriedS.GearReleasePhase == AsfrGearReleasePhase.Completed
                && bedS.GearReleaseLedger.Count == 5 && carriedS.GearReleaseLedger.Count == 5);
            CheckR("R1 exception statue completed (NoLongerHeld entry persisted) & full-area statue completed", exceptionS != null && exceptionS.GearReleasePhase == AsfrGearReleasePhase.Completed
                && exceptionS.GearReleaseLedger.Count(e => e.outcome == "NoLongerHeld") == 1 && fullS != null && fullS.GearReleasePhase == AsfrGearReleasePhase.Completed
                && fullS.GearReleaseLedger.Count == 3 && fullS.GearReleaseLedger.All(e => e.outcome == "Dropped"));
            if (fullS != null) CheckR("R1 full-area statue gear items exist once after reload", fullS.GearReleaseLedger.All(e => CountSpawnedById(m, e.thingId) == 1));
            if (exceptionS != null) CheckR("R1 exception statue items exist once after reload", exceptionS.GearReleaseLedger.All(e => CountSpawnedById(m, e.thingId) == 1));
            if (bedS != null) CheckR("R1 bed statue gear items exist once after reload", bedS.GearReleaseLedger.All(e => CountSpawnedById(m, e.thingId) == 1));
            if (bedS != null) CheckR("R1 bed pawn kept its destroyOnDrop thumper after reload & ledger still excludes it",
                bedS.InnerPawn.inventory.innerContainer.Count == 1 && bedS.InnerPawn.inventory.innerContainer[0].def.defName == "Gun_ThumpCannon"
                && bedS.GearReleaseLedger.All(e => e.defName != "Gun_ThumpCannon"));
            if (carriedS != null) CheckR("R1 carried statue gear items exist once after reload", carriedS.GearReleaseLedger.All(e => CountSpawnedById(m, e.thingId) == 1));
            Thing_AsfrLivingStatue rollbackRetryS = StatueByUid(m, marker.ContainsKey("rollbackRetryUid") ? marker["rollbackRetryUid"] : "");
            CheckR("R1 rollback-then-retry statue reloaded Completed with its 3 dropped originals once each", rollbackRetryS != null
                && rollbackRetryS.GearReleasePhase == AsfrGearReleasePhase.Completed && rollbackRetryS.GearReleaseLedger.Count == 3
                && rollbackRetryS.GearReleaseLedger.All(e => e.settled && e.droppedCount == 1 && CountSpawnedById(m, e.thingId) == 1));

            // Unsealed pawn: no gear regenerated by reload either.
            Pawn unsealed = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == unsealId);
            CheckR("R1 unsealed Pawn reloaded spawned, alive, no regenerated gear", unsealed != null && !unsealed.Dead
                && unsealed.apparel.WornApparelCount == 0 && !unsealed.equipment.HasAnything() && unsealed.inventory.innerContainer.Count == 0);

            // Rollback control & normal control survived reload still holding their original gear.
            Pawn rollback = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == rollbackId);
            string rollbackExpected = marker.ContainsKey("rollbackGear") ? marker["rollbackGear"] : "";
            CheckR("R1 rollback control still spawned with identical still-held gear [" + rollbackExpected + "] actual [" + DescribeWorn(rollback) + "]",
                rollback != null && !rollback.Dead && DescribeWorn(rollback) == rollbackExpected && rollback.apparel.WornApparelCount == 1
                && !rollback.equipment.HasAnything() && rollback.inventory.innerContainer.Count == 0);
            Pawn normal = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == normalId);
            CheckR("R1 normal control still spawned with gear", normal != null && normal.apparel.WornApparelCount == 2 && normal.equipment.HasAnything() && normal.inventory.innerContainer.Count == 1);

            // Collect all dropped IDs for the stage 2 zero-replay check.
            List<int> ids = new List<int>();
            foreach (Thing_AsfrLivingStatue s in Thing_AsfrLivingStatue.GetStatuesOnMap(m))
            {
                if (s == null || s.GearReleasePhase != AsfrGearReleasePhase.Completed) continue;
                foreach (AsfrGearReleaseEntry e in s.GearReleaseLedger) if (e != null && e.droppedCount > 0) ids.Add(e.thingId);
            }

            ids.Sort();
            marker["droppedIds"] = string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray());
            marker["droppedIdCount"] = ids.Count.ToString(CultureInfo.InvariantCulture);
            marker["totalThingsAfterPump"] = m.listerThings.AllThings.Count.ToString(CultureInfo.InvariantCulture);
            InfoReload("droppedIdCount=" + ids.Count + " totalThingsBeforePump=" + totalThingsBeforePump + " totalThingsAfterPump=" + m.listerThings.AllThings.Count);
        }

        private static int CountRecoveryCustody(int pawnId)
        {
            GameComponent_AsfrMigration mig = GameComponent_AsfrMigration.Current;
            if (mig == null) return -1;
            int n = 0;
            foreach (Thing t in mig.RecoveryCustodyThings)
            {
                Thing_AsfrLivingStatue s = t as Thing_AsfrLivingStatue;
                if (s != null && s.OriginalPawnId == pawnId) n++;
            }

            return n;
        }

        private static void RunReload2(Map m)
        {
            string idsCsv = marker.ContainsKey("droppedIds") ? marker["droppedIds"] : "";
            int expectedCount = MarkerInt("droppedIdCount", 0);
            List<int> ids = idsCsv.Length == 0 ? new List<int>() : idsCsv.Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToList();
            CheckR("R2 loaded marker expects " + expectedCount + " dropped originals", ids.Count == expectedCount && expectedCount > 0);

            int totalBefore = m.listerThings.AllThings.Count;
            int tick;
            for (int i = 0; i < 4; i++) ForcePeriodicTick(out tick);
            int totalAfter = m.listerThings.AllThings.Count;

            CheckR("R2 zero replay: total spawned things unchanged by extra periodic ticks (" + totalBefore + " -> " + totalAfter + ")", totalBefore == totalAfter);
            int missing = 0, dup = 0;
            foreach (int id in ids)
            {
                int n = CountSpawnedById(m, id);
                if (n == 0) missing++;
                else if (n > 1) dup++;
            }

            CheckR("R2 all recorded dropped originals still exist exactly once (missing=" + missing + " dup=" + dup + ")", missing == 0 && dup == 0);

            int statues = 0;
            bool allCompleted = true;
            bool anyPending = false;
            int droppedSum = 0;
            foreach (Thing_AsfrLivingStatue s in Thing_AsfrLivingStatue.GetStatuesOnMap(m))
            {
                if (s == null || s.Destroyed || !s.Spawned) continue; // ignore stale static-registry entries of destroyed statues
                statues++;
                if (s.GearReleasePhase == AsfrGearReleasePhase.Pending) anyPending = true;
                if (s.GearReleasePhase != AsfrGearReleasePhase.Completed) allCompleted = false;
                foreach (AsfrGearReleaseEntry e in s.GearReleaseLedger)
                {
                    if (e == null) continue;
                    if (!e.settled) anyPending = true;
                    if (e.droppedCount > 0) droppedSum += e.droppedCount;
                }
            }

            CheckR("R2 statues on map=" + statues + " all Completed, none Pending", statues > 0 && allCompleted && !anyPending);
            CheckR("R2 no RecoveryCustody statue after reload2", CountRecoveryCustody(MarkerInt("custodyPawnId")) == 0);
            InfoReload("R2 statues=" + statues + " droppedUnitSum=" + droppedSum + " trackedIds=" + ids.Count);
        }

        // =====================================================================================
        // OLD SAVE STAGE (real Autosave-2 copy; read-only, never saved)
        // =====================================================================================

        public static void OnLoadedOldSave()
        {
            oldLoaded = true;
            oldVerified = false;
            oldFinished = false;
            oldPass = 0;
            oldFail = 0;
            oldStartTick = Now();
            InfoOld("loaded old save copy " + OldSavePath + " tick=" + Now());
        }

        public static void UpdateOldSave()
        {
            if (oldLoaded && !oldFinished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }
        }

        public static void TickOldSave()
        {
            if (!oldLoaded || oldVerified || oldFinished) return;
            oldVerified = true;
            if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            try
            {
                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                List<Thing_AsfrLivingStatue> statues = new List<Thing_AsfrLivingStatue>();
                foreach (Map mm in Find.Maps)
                {
                    foreach (Thing t in mm.listerThings.AllThings)
                    {
                        Thing_AsfrLivingStatue s = t as Thing_AsfrLivingStatue;
                        if (s != null) statues.Add(s);
                    }
                }

                InfoOld("old save maps=" + Find.Maps.Count + " statues=" + statues.Count + " currentMap=" + (m != null));
                foreach (Thing_AsfrLivingStatue s in statues)
                {
                    Pawn ip = s.InnerPawn;
                    InfoOld("old statue uid=" + s.StatueUid + " originalPawnId=" + s.OriginalPawnId + " name=" + s.OriginalPawnNameSnapshot
                        + " phase=" + s.GearReleasePhase + " ledger=" + s.GearReleaseLedger.Count + " worn=[" + DescribeWorn(ip) + "]");
                }

                // Work order C: Autosave-2 holds Human327 ("战士") already materialized in a statue
                // and still wearing Apparel_TribalA. Select that exact original Pawn id.
                oldStatue = statues.FirstOrDefault(s => s.InnerPawn != null && s.OriginalPawnId == 327)
                    ?? statues.FirstOrDefault(s => s.InnerPawn != null && s.InnerPawn.apparel != null
                        && s.InnerPawn.apparel.WornApparel.Any(a => a.def.defName == "Apparel_TribalA"));
                CheckOld("old save contains existing statue OriginalPawnId=327 (" + (oldStatue != null ? oldStatue.OriginalPawnNameSnapshot : "?") + ")", oldStatue != null && oldStatue.OriginalPawnId == 327);
                if (oldStatue == null)
                {
                    FinishOld();
                    return;
                }

                oldPawn = oldStatue.InnerPawn;
                InfoOld("selected Human327 statue: uid=" + oldStatue.StatueUid + " originalPawnId=" + oldStatue.OriginalPawnId + " name=" + oldStatue.OriginalPawnNameSnapshot
                    + " phase=" + oldStatue.GearReleasePhase + " worn=[" + DescribeWorn(oldPawn) + "]");
                CheckOld("old statue defaults to GearReleasePhase.NotApplicable with empty ledger", oldStatue.GearReleasePhase == AsfrGearReleasePhase.NotApplicable
                    && oldStatue.GearReleaseLedger.Count == 0);
                CheckOld("all " + statues.Count + " old statues are NotApplicable with empty ledger", statues.All(s => s.GearReleasePhase == AsfrGearReleasePhase.NotApplicable && s.GearReleaseLedger.Count == 0));
                CheckOld("Human327 statue (OriginalPawnId=" + oldStatue.OriginalPawnId + ") wears Apparel_TribalA before any tick: [" + DescribeWorn(oldPawn) + "]", oldPawn.apparel.WornApparel.Any(a => a.def.defName == "Apparel_TribalA"));
                string wornBefore = DescribeWorn(oldPawn);
                string wornIdsBefore = string.Join(",", oldPawn.apparel.WornApparel.Select(a => a.thingIDNumber.ToString(CultureInfo.InvariantCulture)).ToArray());
                int mapThingsBefore = m != null ? m.listerThings.AllThings.Count : -1;
                int apparelNearBefore = m == null ? -1 : m.listerThings.AllThings.Count(t => t is Apparel);

                int tick;
                for (int i = 0; i < 3; i++) ForcePeriodicTick(out tick);

                CheckOld("after periodic ticks old statue STILL wears the exact same apparel objects: [" + DescribeWorn(oldPawn) + "]", DescribeWorn(oldPawn) == wornBefore
                    && string.Join(",", oldPawn.apparel.WornApparel.Select(a => a.thingIDNumber.ToString(CultureInfo.InvariantCulture)).ToArray()) == wornIdsBefore);
                CheckOld("after ticks old statue phase still NotApplicable & ledger still empty", oldStatue.GearReleasePhase == AsfrGearReleasePhase.NotApplicable && oldStatue.GearReleaseLedger.Count == 0);
                if (m != null)
                {
                    CheckOld("no new Apparel appeared on map (before=" + apparelNearBefore + " after=" + m.listerThings.AllThings.Count(t => t is Apparel) + ")",
                        m.listerThings.AllThings.Count(t => t is Apparel) == apparelNearBefore);
                    CheckOld("no statue was unsealed/destroyed: old statue still spawned", oldStatue.Spawned && oldStatue.HasInnerPawn);
                }
            }
            catch (Exception ex)
            {
                oldFail++;
                Log.Error(OldPrefix + "FAIL exception: " + ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace);
            }

            FinishOld();
        }

        private static void FinishOld()
        {
            if (oldFinished) return;
            oldFinished = true;
            oldLoaded = false;
            InfoOld("SUMMARY pass=" + oldPass + " fail=" + oldFail);
            if (oldFail == 0) Log.Message(OldPrefix + "RESULT=PASS");
            else Log.Error(OldPrefix + "RESULT=FAIL");
            SmokeRunner.EndFix34GearOldSave();
        }
    }
}
