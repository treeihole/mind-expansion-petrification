using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    public static class AsfrM3Batch3Runner
    {
        public const string Prefix = "[ASFR-M3B3] ";
        public const string ReloadPrefix = "[ASFR-M3B3Reload] ";
        public const string SaveName = "ME_M3_B3";
        public const string MarkerFileName = "ME_M3_B3.marker";

        private const float TimeoutSeconds = 300f;
        private const int StepTimeoutTicks = 12000;

        public static bool Active;

        private static bool finished;
        private static int passCount;
        private static int failCount;
        private static float startReal;
        private static int stepStartTick;
        private static Phase phase;
        private static Map map;
        private static Pawn pawn0; // Sealed subject
        private static Pawn pawn1; // Quiet caretaker / rescuer
        private static Pawn pawn2; // Public dining room admirer
        private static Pawn pawn3; // Uninvolved control colonist
        private static int originalPawn0Id;
        private static int originalApparelCount;
        private static float frozenFoodBefore;
        private static float frozenRestBefore;
        private static Building_AsfrDisplayStand bedroomStand;
        private static Building_AsfrDisplayStand diningStand;
        private static Building_Bed bedroomBed;
        private static int waitFrames;
        private static string shotPath;
        private static float fileWaitStart;
        private static long lastLen;
        private static float stableSince;

        private static bool reloadArmed;
        private static bool reloadLoaded;
        private static int reloadSealCount;
        private static int reloadStartTick;
        private static int reloadPass;
        private static int reloadFail;

        private enum Phase
        {
            SelectAndBuildRooms,
            VerifyNeedFreezeBoundary,
            TestRescueInterruptStart,
            TestRescueInterruptWait,
            TestRescueCompleteStart,
            TestRescueCompleteWait,
            TestCarryInterruptStart,
            TestCarryInterruptWait,
            PlaceBedroomStart,
            PlaceBedroomWait,
            CaptureUprightShotFrames,
            CaptureUprightShotFile,
            TestNegativeTruthfulnessStart,
            TestNegativeTruthfulnessWait,
            BedroomWipeStart,
            BedroomWipeWait,
            MoveToDiningStart,
            MoveToDiningWait,
            DiningAdmireStart,
            DiningAdmireWait,
            SaveAndFinish,
            Done
        }

        public static string SavePath
        {
            get { return GenFilePaths.FilePathForSavedGame(SaveName); }
        }

        public static void ArmReloadListener()
        {
            if (!reloadArmed)
            {
                MindExpansionEvents.OnSurfaceSealed += OnReloadSeal;
                reloadArmed = true;
            }

            reloadSealCount = 0;
        }

        private static void OnReloadSeal(Pawn _)
        {
            reloadSealCount++;
        }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                if (!SmokeRunner.Enabled
                    || !SmokeRunner.M3Batch3ReloadEnabled
                    || !SmokeRunner.IsSandboxSavePathForVisual())
                {
                    return false;
                }

                string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
                return File.Exists(marker) && File.Exists(SavePath);
            }
            catch
            {
                return false;
            }
        }

        public static void Begin()
        {
            Active = true;
            finished = false;
            passCount = 0;
            failCount = 0;
            startReal = Time.realtimeSinceStartup;
            phase = Phase.SelectAndBuildRooms;
            Info("begin Batch 3 lucid sealed display, need freezing, and visitor social control verification");
        }

        public static void Tick()
        {
            if (!Active || finished)
            {
                return;
            }

            if (Time.realtimeSinceStartup - startReal > TimeoutSeconds)
            {
                Fail("timeout in phase " + phase);
                Finish();
                return;
            }

            try
            {
                switch (phase)
                {
                    case Phase.SelectAndBuildRooms:
                        StepSelectAndBuildRooms();
                        break;
                    case Phase.VerifyNeedFreezeBoundary:
                        StepVerifyNeedFreezeBoundary();
                        break;
                    case Phase.TestRescueInterruptStart:
                        StepRescueInterruptStart();
                        break;
                    case Phase.TestRescueInterruptWait:
                        StepRescueInterruptWait();
                        break;
                    case Phase.TestRescueCompleteStart:
                        StepRescueCompleteStart();
                        break;
                    case Phase.TestRescueCompleteWait:
                        StepRescueCompleteWait();
                        break;
                    case Phase.TestCarryInterruptStart:
                        StepCarryInterruptStart();
                        break;
                    case Phase.TestCarryInterruptWait:
                        StepCarryInterruptWait();
                        break;
                    case Phase.PlaceBedroomStart:
                        StepPlaceBedroomStart();
                        break;
                    case Phase.PlaceBedroomWait:
                        StepPlaceBedroomWait();
                        break;
                    case Phase.TestNegativeTruthfulnessStart:
                        StepNegativeTruthfulnessStart();
                        break;
                    case Phase.TestNegativeTruthfulnessWait:
                        StepNegativeTruthfulnessWait();
                        break;
                    case Phase.BedroomWipeStart:
                        StepBedroomWipeStart();
                        break;
                    case Phase.BedroomWipeWait:
                        StepBedroomWipeWait();
                        break;
                    case Phase.MoveToDiningStart:
                        StepMoveToDiningStart();
                        break;
                    case Phase.MoveToDiningWait:
                        StepMoveToDiningWait();
                        break;
                    case Phase.DiningAdmireStart:
                        StepDiningAdmireStart();
                        break;
                    case Phase.DiningAdmireWait:
                        StepDiningAdmireWait();
                        break;
                    case Phase.SaveAndFinish:
                        StepSaveAndFinish();
                        break;
                }
            }
            catch (Exception ex)
            {
                Fail("exception in " + phase + ": " + ex.GetType().Name + ": " + ex.Message);
                Finish();
            }
        }

        public static void Update()
        {
            if (!Active || finished)
            {
                return;
            }

            if (phase == Phase.CaptureUprightShotFrames)
            {
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                waitFrames--;
                if (waitFrames <= 0)
                {
                    if (File.Exists(shotPath)) File.Delete(shotPath);
                    ScreenCapture.CaptureScreenshot(shotPath);
                    fileWaitStart = Time.realtimeSinceStartup;
                    lastLen = 0;
                    stableSince = 0f;
                    phase = Phase.CaptureUprightShotFile;
                }

                return;
            }

            if (phase == Phase.CaptureUprightShotFile)
            {
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                float now = Time.realtimeSinceStartup;
                if (now - fileWaitStart > 15f)
                {
                    Fail("upright display screenshot timeout");
                    Finish();
                    return;
                }

                if (!File.Exists(shotPath)) return;
                long len = new FileInfo(shotPath).Length;
                if (len <= 0) return;
                if (len != lastLen)
                {
                    lastLen = len;
                    stableSince = now;
                    return;
                }

                if (now - stableSince < 0.25f) return;
                Check("upright indoor display screenshot captured (" + len + " bytes)", len > 2000);
                phase = Phase.TestNegativeTruthfulnessStart;
                return;
            }

            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadStartTick = Now();
            reloadPass = 0;
            reloadFail = 0;
            InfoReload("loaded " + SaveName + " tick=" + reloadStartTick + " sealDuringLoad=" + reloadSealCount);
            CheckReload("no duplicate seal on reload", reloadSealCount == 0);
        }

        public static void TickReload()
        {
            if (!reloadLoaded || finished)
            {
                return;
            }

            if (Now() - reloadStartTick < 30)
            {
                return;
            }

            try
            {
                string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
                string[] parts = File.ReadAllText(marker).Trim().Split('|');
                int id0 = int.Parse(parts[0], CultureInfo.InvariantCulture);
                int id1 = int.Parse(parts[1], CultureInfo.InvariantCulture);
                int id2 = int.Parse(parts[2], CultureInfo.InvariantCulture);
                int id3 = int.Parse(parts[3], CultureInfo.InvariantCulture);
                int savedVisits = parts.Length > 4 ? int.Parse(parts[4], CultureInfo.InvariantCulture) : 3;

                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                Pawn p0 = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id0);
                Pawn p1 = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id1);
                Pawn p2 = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id2);
                Pawn p3 = m.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id3);

                CheckReload("single original pawn0 survived reload with exact ID", p0 != null && p0.thingIDNumber == id0);
                CheckReload("pawn0 still displayed on dining stand after reload", p0 != null && Building_AsfrDisplayStand.IsPawnDisplayedOnStand(p0));
            CheckReload("displayed pawn remains outside rescue alert after reload",
                p0 != null && !Alert_ColonistNeedsRescuing.NeedsRescue(p0));
                CheckReload("pawn0 still downed while visually upright on stand", p0 != null && p0.Downed);
                CheckReload("pawn0 food need remains frozen after reload", p0 != null && IsNeedFrozen(p0.needs.food));

                Comp_AsfrSocialExperience social = p0 != null ? p0.GetComp<Comp_AsfrSocialExperience>() : null;
                CheckReload("visit history survived reload with exact count and zero duplication (" + (social != null ? social.RecentVisits.Count : -1) + "/" + savedVisits + ")",
                    social != null
                    && social.RecentVisits.Count == savedVisits
                    && social.RecentVisits.Any(v => v.visitor == p1 && v.kind == AsfrVisitKind.RescueCompleted)
                    && social.RecentVisits.Any(v => v.visitor == p1 && v.kind == AsfrVisitKind.Wipe)
                    && social.RecentVisits.Any(v => v.visitor == p2 && v.kind == AsfrVisitKind.Admire)
                    && !social.RecentVisits.Any(v => v.visitor == p3));

                // Now unseal pawn0 -> verify single identity remains, stand auto-releases, needs unfreeze,
                // and REAL InteractionWorker_Chitchat.RandomSelectionWeight differs cleanly!
                AsfrApi.Remove(p0);
                Building_AsfrDisplayStand standRef;
                CheckReload("display stand auto-released after unseal", !Building_AsfrDisplayStand.TryGetStandForPawn(p0, out standRef));
                CheckReload("pawn0 food need unfroze after unseal", !IsNeedFrozen(p0.needs.food));
                CheckReload("pawn0 rest need unfroze after unseal", !IsNeedFrozen(p0.needs.rest));
                CheckReload("single original pawn0 alive and intact after unseal", !p0.Dead && p0.Spawned && p0.thingIDNumber == id0);

                // Measure real InteractionWorker_Chitchat.RandomSelectionWeight across all 3 controls!
                InteractionDef chitchatDef = DefDatabase<InteractionDef>.GetNamed("Chitchat");
                InteractionWorker worker = chitchatDef.Worker;
                float wCaretaker = worker.RandomSelectionWeight(p0, p1);
                float wPublicAdmirer = worker.RandomSelectionWeight(p0, p2);
                float wUninvolved = worker.RandomSelectionWeight(p0, p3);

                string r1, r2, r3;
                float f1 = social.GetChitchatWeightFactor(p1, out r1);
                float f2 = social.GetChitchatWeightFactor(p2, out r2);
                float f3 = social.GetChitchatWeightFactor(p3, out r3);

                InfoReload("post-unseal Chitchat weights: caretaker(p1)=" + F(wCaretaker) + " (factor=" + F(f1) + ")"
                    + " publicAdmirer(p2)=" + F(wPublicAdmirer) + " (factor=" + F(f2) + ")"
                    + " uninvolved(p3)=" + F(wUninvolved) + " (factor=" + F(f3) + ")");

                CheckReload("caretaker factor > 1.5x (Reassured)", f1 > 1.5f);
                CheckReload("public DiningRoom admirer factor < 0.5x (Embarrassed)", f2 < 0.5f);
                CheckReload("uninvolved colonist factor == 1.0x", Math.Abs(f3 - 1.0f) < 0.01f);
                CheckReload("real Chitchat weight caretaker > uninvolved > publicAdmirer",
                    wCaretaker > wUninvolved && wUninvolved > wPublicAdmirer);
                CheckReload("no duplicate seal fired during reload settle", reloadSealCount == 0);
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL exception " + ex.GetType().Name + ": " + ex.Message);
            }

            finished = true;
            InfoReload("SUMMARY pass=" + reloadPass + " fail=" + reloadFail);
            if (reloadFail == 0)
            {
                Log.Message(ReloadPrefix + "RESULT=PASS");
            }
            else
            {
                Log.Error(ReloadPrefix + "RESULT=FAIL");
            }

            SmokeRunner.EndM3Batch3Reload();
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }
        }

        private static void StepSelectAndBuildRooms()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null)
            {
                return;
            }

            List<Pawn> pawns = map.mapPawns.FreeColonistsSpawned
                .Where(p => MindExpansionEligibility.IsEligibleAdult(p) && !p.Dead && !p.Downed)
                .ToList();
            if (pawns.Count == 0 && Now() < 60) return;

            while (pawns.Count < 4)
            {
                IntVec3 c = CellFinder.StandableCellNear(map.Center, map, 12f);
                Pawn added = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist,
                    Faction.OfPlayer,
                    PawnGenerationContext.NonPlayer,
                    map.Tile,
                    fixedBiologicalAge: 28f));
                GenSpawn.Spawn(added, c, map);
                pawns.Add(added);
            }

            pawn0 = pawns[0];
            pawn1 = pawns[1];
            pawn2 = pawns[2];
            pawn3 = pawns[3];
            originalPawn0Id = pawn0.thingIDNumber;
            originalApparelCount = pawn0.apparel != null ? pawn0.apparel.WornApparelCount : 0;

            for (int i = 0; i < 4; i++)
            {
                Pawn p = pawns[i];
                if (p.workSettings != null)
                {
                    p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                    p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
                    p.workSettings.SetPriority(WorkTypeDefOf.Cleaning, 1);
                    p.workSettings.SetPriority(WorkTypeDefOf.Doctor, 1);
                }
            }

            // Build two adjacent roofed indoor rooms: Room A (Bedroom) and Room B (DiningRoom).
            IntVec3 origin;
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 25, c => IsClearPlot(c, map), out origin))
            {
                origin = map.Center;
            }

            // Room A (Bedroom): [origin.x .. origin.x+5, origin.z .. origin.z+5]
            BuildEnclosedRoom(origin, 6, 6, map);
            // Room B (DiningRoom): [origin.x+7 .. origin.x+12, origin.z .. origin.z+5]
            IntVec3 diningOrigin = origin + new IntVec3(7, 0, 0);
            BuildEnclosedRoom(diningOrigin, 6, 6, map);

            // Furnish Bedroom with a Bed + TorchLamp + Marble Living Display Stand.
            ThingDef bedDef = DefDatabase<ThingDef>.GetNamed("Bed");
            bedroomBed = GenSpawn.Spawn(ThingMaker.MakeThing(bedDef, ThingDefOf.WoodLog), origin + new IntVec3(1, 0, 3), map) as Building_Bed;
            bedroomBed.SetFaction(Faction.OfPlayer);
            ThingDef torchDef = DefDatabase<ThingDef>.GetNamedSilentFail("TorchLamp");
            if (torchDef != null)
            {
                Thing t1 = GenSpawn.Spawn(ThingMaker.MakeThing(torchDef), origin + new IntVec3(1, 0, 1), map);
                t1.SetFaction(Faction.OfPlayer);
            }

            ThingDef standDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.DisplayStandDefName);
            ThingDef blocksMarble = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            ThingDef gold = DefDatabase<ThingDef>.GetNamed("Gold");

            bedroomStand = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, blocksMarble), origin + new IntVec3(4, 0, 3), map, Rot4.South) as Building_AsfrDisplayStand;
            bedroomStand.SetFaction(Faction.OfPlayer);

            // Furnish DiningRoom with Table2x2c + DiningChairs + TorchLamp + Gold Living Display Stand so RimWorld classifies it as DiningRoom!
            ThingDef tableDef = DefDatabase<ThingDef>.GetNamed("Table2x2c");
            Thing table = GenSpawn.Spawn(ThingMaker.MakeThing(tableDef, ThingDefOf.WoodLog), diningOrigin + new IntVec3(2, 0, 2), map);
            table.SetFaction(Faction.OfPlayer);
            ThingDef chairDef = DefDatabase<ThingDef>.GetNamed("DiningChair");
            Thing chair1 = GenSpawn.Spawn(ThingMaker.MakeThing(chairDef, ThingDefOf.WoodLog), diningOrigin + new IntVec3(1, 0, 2), map, Rot4.East);
            chair1.SetFaction(Faction.OfPlayer);
            Thing chair2 = GenSpawn.Spawn(ThingMaker.MakeThing(chairDef, ThingDefOf.WoodLog), diningOrigin + new IntVec3(1, 0, 3), map, Rot4.East);
            chair2.SetFaction(Faction.OfPlayer);
            if (torchDef != null)
            {
                Thing t2 = GenSpawn.Spawn(ThingMaker.MakeThing(torchDef), diningOrigin + new IntVec3(4, 0, 1), map);
                t2.SetFaction(Faction.OfPlayer);
            }

            diningStand = GenSpawn.Spawn(ThingMaker.MakeThing(standDef, gold), diningOrigin + new IntVec3(4, 0, 3), map, Rot4.South) as Building_AsfrDisplayStand;
            diningStand.SetFaction(Faction.OfPlayer);

            // Establish friendly baseline opinion with pawn1 (+30 via KindWords / Thought_MemorySocial) so Bedroom wipe feels reassuring,
            // while pawn2 starts neutral (~0) so public DiningRoom admiring feels exposing.
            ThoughtDef kindDef = DefDatabase<ThoughtDef>.GetNamedSilentFail("KindWords");
            if (kindDef != null && pawn0.needs != null && pawn0.needs.mood != null && pawn0.needs.mood.thoughts != null)
            {
                pawn0.needs.mood.thoughts.memories.TryGainMemory(kindDef, pawn1);
                pawn0.needs.mood.thoughts.memories.TryGainMemory(kindDef, pawn1);
                pawn0.needs.mood.thoughts.memories.TryGainMemory(kindDef, pawn1);
                pawn0.needs.mood.thoughts.memories.TryGainMemory(kindDef, pawn1);
            }

            // Place pawns cleanly outside the rooms first.
            pawn0.Position = origin + new IntVec3(3, 0, -2);
            pawn0.pather.StopDead();
            pawn1.Position = origin + new IntVec3(1, 0, -2);
            pawn1.pather.StopDead();
            pawn2.Position = diningOrigin + new IntVec3(3, 0, -2);
            pawn2.pather.StopDead();
            pawn3.Position = origin + new IntVec3(-2, 0, 0);
            pawn3.pather.StopDead();

            Room bedRoom = bedroomStand.GetRoom();
            Room dinRoom = diningStand.GetRoom();
            Info("rooms created: bedroomRole=" + (bedRoom?.Role?.defName ?? "null")
                + " diningRole=" + (dinRoom?.Role?.defName ?? "null")
                + " opinion(p0->p1)=" + pawn0.relations.OpinionOf(pawn1)
                + " opinion(p0->p2)=" + pawn0.relations.OpinionOf(pawn2));
            Check("Bedroom room classified as Bedroom", bedRoom != null && bedRoom.Role != null && bedRoom.Role.defName == "Bedroom");
            Check("Dining room classified as DiningRoom", dinRoom != null && dinRoom.Role != null && dinRoom.Role.defName == "DiningRoom");

            phase = Phase.VerifyNeedFreezeBoundary;
        }

        private static void StepVerifyNeedFreezeBoundary()
        {
            // 1. At 99% solidification: ZERO needs may be frozen!
            AsfrApi.Apply(pawn0, "MEASFR_Marble", 0.99f, AsfrSolidificationRules.SourceDebugKey, true);
            Check("99% solidification does NOT freeze Food", !IsNeedFrozen(pawn0.needs.food));
            Check("99% solidification does NOT freeze Rest", !IsNeedFrozen(pawn0.needs.rest));
            Check("99% solidification does NOT freeze Joy", !IsNeedFrozen(pawn0.needs.joy));
            if (pawn0.needs.beauty != null)
            {
                Check("99% solidification does NOT freeze Beauty", !IsNeedFrozen(pawn0.needs.beauty));
            }

            // 2. At 100% fully sealed: Food, Rest, Joy, Beauty frozen; Mood remains UNFROZEN!
            AsfrApi.Apply(pawn0, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            frozenFoodBefore = pawn0.needs.food.CurLevel;
            frozenRestBefore = pawn0.needs.rest.CurLevel;
            Check("100% sealed freezes Food", IsNeedFrozen(pawn0.needs.food));
            Check("100% sealed freezes Rest", IsNeedFrozen(pawn0.needs.rest));
            Check("100% sealed freezes Joy", IsNeedFrozen(pawn0.needs.joy));
            if (pawn0.needs.beauty != null)
            {
                Check("100% sealed freezes Beauty", IsNeedFrozen(pawn0.needs.beauty));
            }

            Check("100% sealed keeps Mood UNFROZEN", !IsNeedFrozen(pawn0.needs.mood));
            Need sexNeed = pawn0.needs.AllNeeds.FirstOrDefault(n => n != null && n.def != null && n.def.defName == "Sex");
            if (sexNeed != null)
            {
                Check("100% sealed keeps RJW Sex need UNFROZEN", !IsNeedFrozen(sexNeed));
            }

            Check("100% sealed keeps pawn0 Downed (no global cancel)", pawn0.Downed);
            Check("100% sealed is NOT a corpse", !pawn0.Dead && pawn0.Corpse == null);
            Check("unmounted sealed pawn still allows automatic rescue", HealthAIUtility.CanRescueNow(pawn1, pawn0, false));
            Check("unmounted sealed pawn still triggers rescue alert", Alert_ColonistNeedsRescuing.NeedsRescue(pawn0));

            // Confirm surgery recipe remains available on the real pawn when research is completed.
            RecipeDef surgery = DefDatabase<RecipeDef>.GetNamed("MEASFR_AdministerResonanceAntidote");
            Check("surgery recipe remains registered on sealed pawn", pawn0.def.AllRecipes.Contains(surgery));

            phase = Phase.TestRescueInterruptStart;
        }

        private static void StepRescueInterruptStart()
        {
            Job rescueJob = JobMaker.MakeJob(JobDefOf.Rescue, pawn0, bedroomBed);
            rescueJob.count = 1;
            pawn1.jobs.TryTakeOrderedJob(rescueJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TestRescueInterruptWait;
        }

        private static void StepRescueInterruptWait()
        {
            if (pawn1.carryTracker != null && pawn1.carryTracker.CarriedThing == pawn0)
            {
                pawn1.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                Comp_AsfrSocialExperience social = pawn0.GetComp<Comp_AsfrSocialExperience>();
                bool anyRescue = social != null && social.RecentVisits.Any(v => v.kind == AsfrVisitKind.RescueCompleted);
                Check("interrupted rescue recorded ZERO RescueCompleted visits", !anyRescue);
                phase = Phase.TestRescueCompleteStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("rescue interrupt wait timed out");
                Finish();
            }
        }

        private static void StepRescueCompleteStart()
        {
            Job rescueJob = JobMaker.MakeJob(JobDefOf.Rescue, pawn0, bedroomBed);
            rescueJob.count = 1;
            pawn1.jobs.TryTakeOrderedJob(rescueJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TestRescueCompleteWait;
        }

        private static void StepRescueCompleteWait()
        {
            Comp_AsfrSocialExperience social = pawn0.GetComp<Comp_AsfrSocialExperience>();
            if (social != null && social.RecentVisits.Any(v => v.visitor == pawn1 && v.kind == AsfrVisitKind.RescueCompleted))
            {
                AsfrVisitRecord rec = social.RecentVisits.Last(v => v.kind == AsfrVisitKind.RescueCompleted);
                Check("completed real rescue recorded RescueCompleted once", rec.perceived && rec.attitude == AsfrSocialAttitude.Reassured);
                bool dup = social.RecordExperience(pawn1, AsfrVisitKind.RescueCompleted, bedroomBed.GetRoom());
                Check("duplicate RescueCompleted within cooldown rejected", !dup);
                phase = Phase.TestCarryInterruptStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("completed real rescue wait timed out");
                Finish();
            }
        }

        private static void StepCarryInterruptStart()
        {
            bedroomStand.SetAssignedPawn(pawn0);
            JobDef carryDef = DefDatabase<JobDef>.GetNamed(AsfrSolidificationRules.CarryToStandJobDefName);
            Job job = JobMaker.MakeJob(carryDef, pawn0, bedroomStand);
            job.count = 1;
            pawn1.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TestCarryInterruptWait;
        }

        private static void StepCarryInterruptWait()
        {
            // Wait until pawn1 is actually carrying pawn0, then interrupt!
            if (pawn1.carryTracker != null && pawn1.carryTracker.CarriedThing == pawn0)
            {
                pawn1.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                Check("interrupted carry preserved exact single pawn0", pawn0.Spawned && !pawn0.Dead && pawn0.thingIDNumber == originalPawn0Id);
                Check("interrupted carry did NOT bind bedroom stand", !bedroomStand.HasDisplayedSealedPawn);
                Check("interrupted carry kept apparel intact", pawn0.apparel.WornApparelCount == originalApparelCount);
                phase = Phase.PlaceBedroomStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("carry interrupt wait timed out");
                Finish();
            }
        }

        private static void StepPlaceBedroomStart()
        {
            bedroomStand.SetAssignedPawn(pawn0);
            WorkGiverDef wgDef = DefDatabase<WorkGiverDef>.GetNamed(AsfrSolidificationRules.CarryToStandWorkGiverDefName);
            WorkGiver_Scanner wg = wgDef.Worker as WorkGiver_Scanner;
            Job job = wg != null ? wg.JobOnThing(pawn1, bedroomStand, true) : null;
            Check("WorkGiver_CarrySealedToStand (Def worker) created carry job", job != null);
            if (job == null)
            {
                Finish();
                return;
            }

            pawn1.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.PlaceBedroomWait;
        }

        private static void StepPlaceBedroomWait()
        {
            if (bedroomStand.HasDisplayedSealedPawn && bedroomStand.DisplayedPawn == pawn0)
            {
                Check("pawn0 mounted on bedroom stand with exact ID", pawn0.thingIDNumber == originalPawn0Id);
                Check("mounted pawn0 visually upright (BodyAngle == 0) while Downed stays true",
                    pawn0.Downed && Math.Abs(pawn0.Drawer.renderer.BodyAngle(PawnRenderFlags.None)) < 0.01f);
                Check("mounted pawn0 suppresses auto-rescue while allowing forced manual rescue",
                    !HealthAIUtility.CanRescueNow(pawn1, pawn0, false) && HealthAIUtility.CanRescueNow(pawn1, pawn0, true));
                Check("displayed pawn no longer triggers rescue alert", !Alert_ColonistNeedsRescuing.NeedsRescue(pawn0));
                Check("mounted stand contributes vanilla-aligned marble beauty bonus",
                    bedroomStand.GetDisplayedBeautyBonus() > 30f);
                Check("frozen food and rest did not decay while sealed",
                    Math.Abs(pawn0.needs.food.CurLevel - frozenFoodBefore) < 0.001f
                    && Math.Abs(pawn0.needs.rest.CurLevel - frozenRestBefore) < 0.001f);

                // Capture real upright indoor living-statue screenshot with bedroomStand selected!
                string dir = Path.Combine(GenFilePaths.SaveDataFolderPath, "Screenshots_M3B3");
                Directory.CreateDirectory(dir);
                shotPath = Path.Combine(dir, "06_batch3_upright_indoor_display.png");
                Find.Selector.ClearSelection();
                Find.Selector.Select(bedroomStand, false, false);
                CameraJumper.TryJump(bedroomStand.Position, map, CameraJumper.MovementMode.Cut);
                Find.CameraDriver.SetRootPosAndSize(bedroomStand.DrawPos, 11.5f);
                waitFrames = 10;
                phase = Phase.CaptureUprightShotFrames;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("bedroom stand placement timed out");
                Finish();
            }
        }

        private static void StepNegativeTruthfulnessStart()
        {
            Comp_AsfrSocialExperience social = pawn0.GetComp<Comp_AsfrSocialExperience>();
            int visitsBefore = social.RecentVisits.Count;

            // 1. Unconscious check: anesthetize pawn0 -> record admire -> must be perceived=false and NO social impression!
            Hediff anes = pawn0.health.AddHediff(HediffDefOf.Anesthetic);
            bool recordedUnconscious = social.RecordExperience(pawn3, AsfrVisitKind.Admire, bedroomStand.GetRoom());
            Check("unconscious admire recorded objectively as unperceived",
                recordedUnconscious && !social.RecentVisits[social.RecentVisits.Count - 1].perceived);
            Check("unconscious admire created NO subjective impression for pawn3",
                social.GetActiveImpressionFor(pawn3) == null);
            pawn0.health.RemoveHediff(anes);
            // Remove ONLY that synthetic unconscious test entry while preserving real RescueCompleted visit.
            List<AsfrVisitRecord> visitsField = typeof(Comp_AsfrSocialExperience)
                .GetField("recentVisits", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(social) as List<AsfrVisitRecord>;
            if (visitsField != null)
            {
                visitsField.RemoveAll(v => v != null && v.visitor == pawn3);
            }

            // 2. Through-wall negative dwell check: place pawn3 right outside the East Bedroom wall (~2 cells away, wall blocking LOS).
            pawn3.Position = bedroomStand.Position + new IntVec3(2, 0, 0);
            pawn3.pather.StopDead();
            pawn3.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Wait, 300), JobTag.Misc);

            // 3. Interrupted admire check: start real Admire job on pawn2 and interrupt before completion!
            pawn2.Position = bedroomStand.Position + IntVec3.South;
            pawn2.pather.StopDead();
            Job admireJob = JobDriver_AdmireSealedPawn.TryCreateJob(pawn2, bedroomStand);
            Check("admire job created for interrupt test", admireJob != null);
            pawn2.jobs.TryTakeOrderedJob(admireJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.TestNegativeTruthfulnessWait;
        }

        private static void StepNegativeTruthfulnessWait()
        {
            // Interrupt pawn2 at tick +50 and walk pawn2 out of the Bedroom (also testing pass-by != dwell),
            // while pawn3 stands right outside the East wall until tick +220 (>3 dwell sample intervals).
            int elapsed = Now() - stepStartTick;
            if (elapsed >= 50 && pawn2.CurJobDef != null && pawn2.CurJobDef.defName == AsfrSolidificationRules.AdmireSealedJobDefName)
            {
                pawn2.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                IntVec3 outside = bedroomStand.Position + new IntVec3(-1, 0, -5);
                if (outside.InBounds(map) && outside.Standable(map))
                {
                    pawn2.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, outside), JobTag.Misc);
                }
            }

            if (elapsed < 220)
            {
                return;
            }

            Comp_AsfrSocialExperience social = pawn0.GetComp<Comp_AsfrSocialExperience>();
            bool anyPawn2Visit = social.RecentVisits.Any(v => v.visitor == pawn2);
            bool anyPawn3WallVisit = social.RecentVisits.Any(v => v.visitor == pawn3);
            Check("interrupted admire + walking out recorded ZERO visits for pawn2", !anyPawn2Visit);
            Check("interrupted admire created ZERO impression for pawn2", social.GetActiveImpressionFor(pawn2) == null);
            Check("through-wall outside standing (>220 ticks) recorded ZERO DwellWitness for pawn3", !anyPawn3WallVisit);

            phase = Phase.BedroomWipeStart;
        }

        private static void StepBedroomWipeStart()
        {
            // Quiet Bedroom control: friendly pawn1 completes a real Wipe job on pawn0 via registered WorkGiverDef.
            bedroomStand.WipeDesignated = true;
            pawn1.Position = bedroomStand.Position + IntVec3.South;
            pawn1.pather.StopDead();
            WorkGiverDef wgDef = DefDatabase<WorkGiverDef>.GetNamed(AsfrSolidificationRules.WipeSealedWorkGiverDefName);
            WorkGiver_Scanner wg = wgDef.Worker as WorkGiver_Scanner;
            Job wipeJob = wg != null ? wg.JobOnThing(pawn1, bedroomStand, true) : null;
            Check("WorkGiver_WipeSealedPawn (Def worker) created wipe job", wipeJob != null);
            pawn1.jobs.TryTakeOrderedJob(wipeJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.BedroomWipeWait;
        }

        private static void StepBedroomWipeWait()
        {
            Comp_AsfrSocialExperience social = pawn0.GetComp<Comp_AsfrSocialExperience>();
            if (social.RecentVisits.Any(v => v.visitor == pawn1 && v.kind == AsfrVisitKind.Wipe))
            {
                AsfrVisitRecord rec = social.RecentVisits.Last(v => v.visitor == pawn1);
                AsfrSocialImpression imp = social.GetActiveImpressionFor(pawn1);
                Info("Bedroom Wipe settled: perceived=" + rec.perceived
                    + " attitude=" + rec.attitude
                    + " room=" + rec.roomRoleDefName
                    + " factor=" + (imp != null ? F(imp.chitchatWeightFactor) : "none"));
                Check("Bedroom friendly wipe produced Reassured attitude", rec.perceived && rec.attitude == AsfrSocialAttitude.Reassured);
                Check("Bedroom friendly wipe impression factor > 1.5x", imp != null && imp.chitchatWeightFactor > 1.5f);
                // Duplicate within cooldown must settle ONCE only.
                bool dup = social.RecordExperience(pawn1, AsfrVisitKind.Wipe, bedroomStand.GetRoom());
                Check("duplicate wipe within cooldown rejected (once per event)", !dup);
                phase = Phase.MoveToDiningStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("bedroom wipe timed out");
                Finish();
            }
        }

        private static void StepMoveToDiningStart()
        {
            // Release from Bedroom stand & carry the EXACT same pawn0 (same material Marble) to the DiningRoom stand!
            bedroomStand.ReleaseDisplayedPawn();
            Check("released pawn triggers rescue alert again", Alert_ColonistNeedsRescuing.NeedsRescue(pawn0));
            diningStand.SetAssignedPawn(pawn0);
            JobDef carryDef = DefDatabase<JobDef>.GetNamed(AsfrSolidificationRules.CarryToStandJobDefName);
            Job moveJob = JobMaker.MakeJob(carryDef, pawn0, diningStand);
            moveJob.count = 1;
            pawn1.jobs.TryTakeOrderedJob(moveJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.MoveToDiningWait;
        }

        private static void StepMoveToDiningWait()
        {
            if (diningStand.HasDisplayedSealedPawn && diningStand.DisplayedPawn == pawn0)
            {
                Check("same pawn0 moved cleanly to DiningRoom stand", pawn0.thingIDNumber == originalPawn0Id);
                phase = Phase.DiningAdmireStart;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("move to dining room stand timed out");
                Finish();
            }
        }

        private static void StepDiningAdmireStart()
        {
            // Public DiningRoom control: neutral pawn2 completes a real Admire job via registered JoyGiverDef!
            pawn2.Position = diningStand.Position + IntVec3.South;
            pawn2.pather.StopDead();
            JoyGiverDef jgDef = DefDatabase<JoyGiverDef>.GetNamed("MEASFR_AdmireDisplayStatue");
            Job admireJob = jgDef != null && jgDef.Worker != null ? jgDef.Worker.TryGiveJob(pawn2) : null;
            Check("JoyGiver_AdmireAsfrStatue (Def worker) created DiningRoom admire job", admireJob != null);
            pawn2.jobs.TryTakeOrderedJob(admireJob, JobTag.Misc);
            stepStartTick = Now();
            phase = Phase.DiningAdmireWait;
        }

        private static void StepDiningAdmireWait()
        {
            Comp_AsfrSocialExperience social = pawn0.GetComp<Comp_AsfrSocialExperience>();
            if (social.RecentVisits.Any(v => v.visitor == pawn2 && v.kind == AsfrVisitKind.Admire))
            {
                AsfrVisitRecord rec = social.RecentVisits.Last(v => v.visitor == pawn2);
                AsfrSocialImpression imp = social.GetActiveImpressionFor(pawn2);
                Info("DiningRoom Admire settled: perceived=" + rec.perceived
                    + " attitude=" + rec.attitude
                    + " room=" + rec.roomRoleDefName
                    + " factor=" + (imp != null ? F(imp.chitchatWeightFactor) : "none"));
                Check("DiningRoom admire recorded roomRole=DiningRoom", rec.roomRoleDefName == "DiningRoom");
                Check("DiningRoom public admire produced Embarrassed attitude", rec.perceived && rec.attitude == AsfrSocialAttitude.Embarrassed);
                Check("DiningRoom public admire impression factor < 0.5x", imp != null && imp.chitchatWeightFactor < 0.5f);
                phase = Phase.SaveAndFinish;
                return;
            }

            if (Now() - stepStartTick > StepTimeoutTicks)
            {
                Fail("dining room admire timed out");
                Finish();
            }
        }

        private static void StepSaveAndFinish()
        {
            Comp_AsfrSocialExperience social = pawn0.GetComp<Comp_AsfrSocialExperience>();
            int visitCount = social != null ? social.RecentVisits.Count : 0;
            GameDataSaveLoader.SaveGame(SaveName);
            string marker = Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName);
            File.WriteAllText(marker,
                pawn0.thingIDNumber + "|" + pawn1.thingIDNumber + "|" + pawn2.thingIDNumber + "|" + pawn3.thingIDNumber + "|" + visitCount);
            Check("saved ME_M3_B3.rws for reload and post-unseal interaction test (visits=" + visitCount + ")", File.Exists(SavePath));
            Finish();
        }

        private static bool IsClearPlot(IntVec3 origin, Map m)
        {
            for (int dz = -3; dz <= 7; dz++)
            {
                for (int dx = -3; dx <= 14; dx++)
                {
                    IntVec3 c = origin + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m) || c.Fogged(m) || !c.Standable(m) || c.GetEdifice(m) != null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static void BuildEnclosedRoom(IntVec3 origin, int width, int height, Map m)
        {
            ThingDef wallDef = ThingDefOf.Wall;
            ThingDef doorDef = ThingDefOf.Door;
            TerrainDef floorDef = DefDatabase<TerrainDef>.GetNamedSilentFail("WoodPlankFloor") ?? TerrainDefOf.Soil;

            for (int dz = 0; dz < height; dz++)
            {
                for (int dx = 0; dx < width; dx++)
                {
                    IntVec3 c = origin + new IntVec3(dx, 0, dz);
                    foreach (Thing t in c.GetThingList(m).ToList())
                    {
                        if (t is Plant || t.def.category == ThingCategory.Item)
                        {
                            t.Destroy(DestroyMode.Vanish);
                        }
                    }

                    m.terrainGrid.SetTerrain(c, floorDef);
                    m.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);

                    bool edge = dx == 0 || dx == width - 1 || dz == 0 || dz == height - 1;
                    if (!edge) continue;

                    bool isDoor = dz == 0 && dx == width / 2;
                    Thing b = ThingMaker.MakeThing(isDoor ? doorDef : wallDef, ThingDefOf.WoodLog);
                    b.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(b, c, m);
                }
            }
        }

        private static void Check(string label, bool cond)
        {
            if (cond) { passCount++; Info("PASS " + label); }
            else { failCount++; Log.Error(Prefix + "FAIL " + label); }
        }

        private static void Fail(string msg)
        {
            failCount++;
            Log.Error(Prefix + "FAIL " + msg);
        }

        private static void CheckReload(string label, bool cond)
        {
            if (cond) { reloadPass++; InfoReload("PASS " + label); }
            else { reloadFail++; Log.Error(ReloadPrefix + "FAIL " + label); }
        }

        private static void Finish()
        {
            if (finished) return;
            finished = true;
            Active = false;
            phase = Phase.Done;
            Info("SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0) Log.Message(Prefix + "RESULT=PASS");
            else Log.Error(Prefix + "RESULT=FAIL");
            SmokeRunner.EndM3Batch3();
        }

        public static void Info(string msg) { Log.Message(Prefix + msg); }
        public static void InfoReload(string msg) { Log.Message(ReloadPrefix + msg); }
        private static int Now() { return Find.TickManager != null ? Find.TickManager.TicksGame : 0; }
        private static string F(float v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }

        private static bool IsNeedFrozen(Need need)
        {
            if (need == null) return false;
            System.Reflection.PropertyInfo prop = need.GetType().GetProperty(
                "IsFrozen",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            return prop != null && (bool)prop.GetValue(need, null);
        }
    }
}
