using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.3 B3-1 opt-in weighted admission regression. Default OFF. This runner is separate
    /// from the historical read-only AsfrB3ProbeRunner on purpose: the old probe asserts the
    /// pre-fix registration-order flip, while this runner asserts the post-fix contract.
    ///
    /// Live: -quicktest -me-asfr-smoke -me-asfr-b3 (inside SandboxSave only).
    /// It exercises the real JoyGiver, real JobDriver, real B2 handoff API, and real statue
    /// settlement. It never launches RimWorld by itself and is never shipped as a mod.
    /// </summary>
    public static class AsfrB3Runner
    {
        public const string Prefix = "[ASFR-B3] ";
        private const float LiveTimeoutSeconds = 420f;
        private const int ScenarioTickTimeout = 1800;
        private const int ScenarioCooldownTicks = 3;
        private const int SettleGraceTicks = 10;
        private const float OracleNeutral = 1.00f;
        private const float OraclePositive = 1.25f;
        private const float OracleNegative = 0.80f;
        private const string StatueEventAdmired = "MEASFR_StatueEvt_Admired";

        public static bool Active;
        private static bool finished;
        private static float startReal;
        private static int phase;
        private static Map map;
        private static IntVec3 origin;

        private static readonly List<string> failures = new List<string>();
        private static int checkTotal;
        private static int checkOk;
        private static int checkFailed;

        private static JoyGiver_AdmireAsfrStatue giver;
        private static Building_AsfrDisplayStand standA;
        private static Building_AsfrDisplayStand standB;
        private static Building_AsfrDisplayStand standFirst;
        private static Building_AsfrDisplayStand standSecond;
        private static Building_AsfrDisplayStand unreachableStand;
        private static Building_AsfrDisplayStand outdoorStand;
        private static Building_AsfrDisplayStand emptyStand;
        private static Building_AsfrDisplayStand legacyStand;

        private static Thing_AsfrLivingStatue statueX;
        private static Thing_AsfrLivingStatue statueY;
        private static Thing_AsfrLivingStatue statueZ;
        private static Thing_AsfrLivingStatue statueU;
        private static Thing_AsfrLivingStatue statueO;

        private static Pawn pawnX;
        private static Pawn pawnY;
        private static Pawn pawnZ;
        private static Pawn pawnU;
        private static Pawn pawnO;
        private static Pawn visitorMain;
        private static Pawn visitorB2;
        private static Pawn minorPawn;
        private static Pawn legacyPawn;
        private static IntVec3 visitorHome;
        private static IntVec3 visitorB2Home;
        private static IntVec3 stagingCell;

        private static FieldInfo standsByMapField;
        private static Dictionary<Map, List<Building_AsfrDisplayStand>> standsByMap;
        private static List<Building_AsfrDisplayStand> testRegistry;
        private static List<Building_AsfrDisplayStand> originalRegistry;
        private static bool dictionaryHadOriginal;
        private static bool legacySuppressionOwned;

        private static int b2OpinionBefore;
        private static string b2ImpressionSummary = string.Empty;

        private static int[] fixedSeeds;
        private static float[] fixedValues;
        private static ulong[] fixedAfterOneValue;
        private static int criticalPositiveSeed = -1;
        private static int criticalNegativeSeed = -1;
        private static int fallbackSeed = -1;

        private enum Scenario
        {
            B2PositiveNormal = 0,
            Cancel = 1,
            Withdraw = 2,
            SwapNew = 3,
            DirectNormal = 4,
            DirectWithdraw = 5,
            LegacySwap = 6
        }

        private const int ScenarioCount = 7;
        private static int nextScenarioIndex;
        private static int nextScenarioTick;
        private static bool scenarioActive;
        private static Scenario activeScenario;

        private static Pawn activePawn;
        private static Job activeJob;
        private static int activeJobId;
        private static IntVec3 expectedWatchCell;
        private static Thing_AsfrLivingStatue selectedStatue;
        private static Thing_AsfrLivingStatue otherStatue;
        private static Thing_AsfrLivingStatue replacementStatue;

        private static int assignedTick;
        private static int startedTick;
        private static int actionTick;
        private static int completedTick;
        private static bool sawJobStarted;
        private static bool sawArrival;
        private static bool actionDone;
        private static bool completedObserved;
        private static bool unexpectedEnd;

        private static int beforeSelectedAdmired;
        private static int beforeSelectedPending;
        private static int beforeOtherAdmired;
        private static int beforeOtherPending;
        private static int beforeReplacementAdmired;
        private static int beforeReplacementPending;
        private static string beforeVisitorSocial = string.Empty;
        private static string beforeVisitorCore = string.Empty;
        private static string beforeLegacySocial = string.Empty;
        private static string beforeSelectionSocial = string.Empty;
        private static string beforeSelectionCore = string.Empty;

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static readonly PropertyInfo RandStateProperty = typeof(Rand).GetProperty(
            "StateCompressed",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static ulong RandState()
        {
            if (RandStateProperty == null)
            {
                throw new MissingMemberException("Verse.Rand.StateCompressed");
            }

            return Convert.ToUInt64(RandStateProperty.GetValue(null, null), CultureInfo.InvariantCulture);
        }

        private static string B(bool value)
        {
            return value ? "true" : "false";
        }

        private static string F(float value)
        {
            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        private static void Check(string name, bool ok, string detail = "")
        {
            checkTotal++;
            if (ok)
            {
                checkOk++;
                Log.Message(Prefix + "B3_CHECK name=" + name + " status=PASS"
                    + (string.IsNullOrEmpty(detail) ? string.Empty : " detail=" + detail));
            }
            else
            {
                checkFailed++;
                string entry = name + (string.IsNullOrEmpty(detail) ? string.Empty : "(" + detail + ")");
                failures.Add(entry);
                Log.Error(Prefix + "B3_CHECK name=" + name + " status=FAIL detail=" + detail);
            }
        }

        public static void Begin()
        {
            Active = true;
            finished = false;
            phase = 0;
            startReal = Time.realtimeSinceStartup;
            nextScenarioIndex = 0;
            nextScenarioTick = 0;
            scenarioActive = false;
            checkTotal = checkOk = checkFailed = 0;
            failures.Clear();
            Info("begin mode=default-off-b3-regression");
        }

        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        public static void Tick()
        {
            if (!Active || finished)
            {
                return;
            }

            if (Time.realtimeSinceStartup - startReal > LiveTimeoutSeconds)
            {
                Check("live_timeout", false, "phase=" + phase + ",scenario="
                    + (scenarioActive ? activeScenario.ToString() : "setup"));
                Finish();
                return;
            }

            try
            {
                if (phase == 0)
                {
                    map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                    if (map == null || map.mapPawns == null)
                    {
                        return;
                    }

                    if (!SetupFixtures())
                    {
                        Finish();
                        return;
                    }

                    phase = 1;
                    nextScenarioIndex = 0;
                    nextScenarioTick = Now() + 5;
                    Info("setup complete plantedCount=" + testRegistry.Count);
                    return;
                }

                if (phase != 1)
                {
                    return;
                }

                if (scenarioActive)
                {
                    MonitorScenario();
                    return;
                }

                if (nextScenarioIndex >= ScenarioCount)
                {
                    Finish();
                    return;
                }

                if (Now() < nextScenarioTick)
                {
                    return;
                }

                BeginScenario((Scenario)nextScenarioIndex);
            }
            catch (Exception ex)
            {
                Log.Error(Prefix + "runner exception " + ex.GetType().Name + ": " + ex.Message);
                Check("runner_exception", false, ex.GetType().Name + ":" + ex.Message);
                Finish();
            }
        }

        private static void Finish()
        {
            if (finished)
            {
                return;
            }

            finished = true;
            Active = false;
            CleanupStaticState();
            bool ok = checkFailed == 0 && checkTotal > 0;
            Info("B3_SUMMARY checksTotal=" + checkTotal + " checksOk=" + checkOk
                + " checksFailed=" + checkFailed
                + " failures=" + (failures.Count == 0 ? "none" : string.Join(";", failures.ToArray())));
            string line = Prefix + "RESULT=" + (ok ? "PASS" : "FAIL");
            if (ok) Log.Message(line); else Log.Error(line);
            SmokeRunner.EndB3();
        }

        private static void CleanupStaticState()
        {
            try
            {
                if (legacySuppressionOwned)
                {
                    SetSuppression(-1);
                    legacySuppressionOwned = false;
                }

                if (standsByMap != null && map != null)
                {
                    if (dictionaryHadOriginal && originalRegistry != null)
                    {
                        standsByMap[map] = originalRegistry;
                    }
                    else
                    {
                        standsByMap.Remove(map);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning(Prefix + "cleanup warning: " + ex.GetType().Name + ":" + ex.Message);
            }
        }

        // ==================== FIXTURES ====================

        private static bool SetupFixtures()
        {
            ThingDef standDef = DefDatabase<ThingDef>.GetNamed("MEASFR_LivingDisplayStand", true);
            ThingDef statueDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.LivingStatueDefName, true);
            if (standDef == null || statueDef == null)
            {
                Check("fixture_defs_present", false, "standOrStatueDefMissing");
                return false;
            }

            if (!TryFindClearOrigin(7, 7, IntVec3.Invalid, 0, out origin))
            {
                Check("fixture_gallery_origin", false, "no_clear_7x7");
                return false;
            }

            IntVec3 unreachableOrigin;
            if (!TryFindClearOrigin(3, 3, origin, 12, out unreachableOrigin))
            {
                Check("fixture_unreachable_origin", false, "no_clear_3x3");
                return false;
            }

            BuildIndoorGallery(origin, 7, 7);
            BuildIndoorGallery(unreachableOrigin, 3, 3);
            map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();

            if (!InstallIsolatedStandRegistry())
            {
                return false;
            }

            unreachableStand = SpawnStand(standDef, new IntVec3(unreachableOrigin.x + 1, 0, unreachableOrigin.z + 1));
            standA = SpawnStand(standDef, new IntVec3(origin.x + 2, 0, origin.z + 3));
            standB = SpawnStand(standDef, new IntVec3(origin.x + 4, 0, origin.z + 3));
            if (standA == null || standB == null || unreachableStand == null)
            {
                Check("fixture_stand_spawn", false, "coreStandNull");
                return false;
            }

            if (standA.thingIDNumber < standB.thingIDNumber)
            {
                standFirst = standA;
                standSecond = standB;
            }
            else
            {
                standFirst = standB;
                standSecond = standA;
            }

            IntVec3 outdoorCell;
            if (!TryFindOutdoorCell(out outdoorCell))
            {
                Check("fixture_outdoor_origin", false, "no_outdoor_cell");
                return false;
            }

            outdoorStand = SpawnStand(standDef, outdoorCell);
            if (!TryFindOutdoorCell(out stagingCell))
            {
                Check("fixture_staging_cell", false, "no_staging_cell");
                return false;
            }
            emptyStand = SpawnStand(standDef, new IntVec3(origin.x + 1, 0, origin.z + 1));
            legacyStand = SpawnStand(standDef, new IntVec3(origin.x + 4, 0, origin.z + 5));
            if (outdoorStand == null || emptyStand == null || legacyStand == null)
            {
                Check("fixture_guard_stand_spawn", false, "guardStandNull");
                return false;
            }

            Check("fixture_unreachable_key_before_main_stands",
                unreachableStand.thingIDNumber < standFirst.thingIDNumber
                && unreachableStand.thingIDNumber < standSecond.thingIDNumber,
                "unreachable=" + unreachableStand.thingIDNumber
                + ",first=" + standFirst.thingIDNumber + ",second=" + standSecond.thingIDNumber);
            Check("fixture_legacy_key_after_main_stands",
                legacyStand.thingIDNumber > standFirst.thingIDNumber
                && legacyStand.thingIDNumber > standSecond.thingIDNumber,
                "legacy=" + legacyStand.thingIDNumber + ",first=" + standFirst.thingIDNumber
                + ",second=" + standSecond.thingIDNumber);

            pawnX = SpawnAdultAt(new IntVec3(origin.x + 1, 0, origin.z + 2), "B3X");
            pawnY = SpawnAdultAt(new IntVec3(origin.x + 5, 0, origin.z + 2), "B3Y");
            pawnZ = SpawnAdultAt(new IntVec3(origin.x + 3, 0, origin.z + 1), "B3Z");
            pawnU = SpawnAdultAt(new IntVec3(origin.x + 1, 0, origin.z + 4), "B3U");
            pawnO = SpawnAdultAt(new IntVec3(origin.x + 5, 0, origin.z + 4), "B3O");
            visitorMain = SpawnAdultAt(new IntVec3(origin.x + 3, 0, origin.z + 2), "B3Main");
            visitorB2 = SpawnAdultAt(new IntVec3(origin.x + 3, 0, origin.z + 4), "B3B2");
            legacyPawn = SpawnAdultAt(new IntVec3(origin.x + 3, 0, origin.z + 5), "B3Legacy");
            if (pawnX == null || pawnY == null || pawnZ == null || pawnU == null || pawnO == null
                || visitorMain == null || visitorB2 == null || legacyPawn == null)
            {
                Check("fixture_pawns_spawned", false, "activePawnSpawnFailed");
                return false;
            }

            visitorHome = visitorMain.Position;

            if (!PrepareRealB2Handoff())
            {
                return false;
            }

            statueX = MakeStatueWithoutSpawning(statueDef, pawnX);
            statueY = MakeStatueWithoutSpawning(statueDef, pawnY);
            statueZ = MakeStatueWithoutSpawning(statueDef, pawnZ);
            statueU = MakeStatueWithoutSpawning(statueDef, pawnU);
            statueO = MakeStatueWithoutSpawning(statueDef, pawnO);
            if (statueX == null || statueY == null || statueZ == null || statueU == null || statueO == null)
            {
                Check("fixture_statues_made", false, "statueMakeFailed");
                return false;
            }

            if (!PlaceStatueOnStand(statueX, standFirst, "b3-fixture-x")
                || !PlaceStatueOnStand(statueY, standSecond, "b3-fixture-y")
                || !PlaceStatueOnStand(statueU, unreachableStand, "b3-fixture-u")
                || !PlaceStatueOnStand(statueO, outdoorStand, "b3-fixture-o"))
            {
                return false;
            }

            if (!PrepareLegacyBoundPawn())
            {
                return false;
            }

            JoyGiverDef joyDef = DefDatabase<JoyGiverDef>.GetNamed("MEASFR_AdmireDisplayStatue", true);
            giver = joyDef != null ? joyDef.Worker as JoyGiver_AdmireAsfrStatue : null;
            if (giver == null)
            {
                Check("fixture_joy_giver_resolved", false, joyDef != null ? joyDef.defName : "defMissing");
                return false;
            }

            Room roomFirst = standFirst.GetRoom();
            Room roomSecond = standSecond.GetRoom();
            Room roomLegacy = legacyStand.GetRoom();
            Room roomUnreachable = unreachableStand.GetRoom();
            Room roomOutdoor = outdoorStand.GetRoom();
            Check("fixture_gallery_indoor_same_room",
                roomFirst != null && !roomFirst.PsychologicallyOutdoors
                && roomFirst == roomSecond && roomFirst == roomLegacy,
                "first=" + RoomTag(roomFirst) + ",second=" + RoomTag(roomSecond));
            Check("fixture_unreachable_chamber_indoor",
                roomUnreachable != null && !roomUnreachable.PsychologicallyOutdoors,
                "room=" + RoomTag(roomUnreachable));
            Check("fixture_outdoor_stand_is_outdoors",
                roomOutdoor == null || roomOutdoor.PsychologicallyOutdoors,
                "room=" + RoomTag(roomOutdoor));
            Check("fixture_displays_ready",
                standFirst.HasDisplayedStatue && ReferenceEquals(standFirst.DisplayedStatue, statueX)
                && standSecond.HasDisplayedStatue && ReferenceEquals(standSecond.DisplayedStatue, statueY)
                && unreachableStand.HasDisplayedStatue && ReferenceEquals(unreachableStand.DisplayedStatue, statueU)
                && outdoorStand.HasDisplayedStatue && ReferenceEquals(outdoorStand.DisplayedStatue, statueO)
                && emptyStand != null && !emptyStand.HasDisplayedAny
                && legacyStand.HasDisplayedSealedPawn && ReferenceEquals(legacyStand.DisplayedPawn, legacyPawn),
                "x=" + B(standFirst.HasDisplayedStatue) + ",y=" + B(standSecond.HasDisplayedStatue)
                + ",legacy=" + B(legacyStand.HasDisplayedSealedPawn));

            minorPawn = SpawnMinorAt(new IntVec3(origin.x + 1, 0, origin.z + 5), "B3Minor");
            if (minorPawn == null)
            {
                Check("fixture_minor_spawned", false, "minorSpawnFailed");
                return false;
            }

            ClearImpressions(visitorMain);
            PrepareFixedRandomInputs();
            TestOrderIndependence();
            TestWeights();
            TestLegacyWeight();
            TestGuardsAndUnreachableFallback();
            ClearImpressions(visitorMain);
            ResetVisitor(visitorMain, visitorHome);
            SetRegistry(standFirst, standSecond);
            return true;
        }

        private static bool InstallIsolatedStandRegistry()
        {
            standsByMapField = typeof(Building_AsfrDisplayStand).GetField(
                "StandsByMap",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (standsByMapField == null)
            {
                Check("fixture_registry_field", false, "missing");
                return false;
            }

            standsByMap = standsByMapField.GetValue(null)
                as Dictionary<Map, List<Building_AsfrDisplayStand>>;
            if (standsByMap == null)
            {
                Check("fixture_registry_dictionary", false, "missing");
                return false;
            }

            dictionaryHadOriginal = standsByMap.TryGetValue(map, out originalRegistry);
            testRegistry = new List<Building_AsfrDisplayStand>();
            standsByMap[map] = testRegistry;
            return true;
        }

        private static bool PrepareRealB2Handoff()
        {
            NeutralizeOpinionFixturePair(visitorB2, pawnX);
            bool memory = AddVerifiedSocialMemory(visitorB2, pawnX, "Chitchat");
            if (!memory)
            {
                Check("fixture_b2_verified_memory", false, "memoryNotAdded");
                return false;
            }

            visitorB2.relations.AddDirectRelation(PawnRelationDefOf.Lover, pawnX);
            b2OpinionBefore = visitorB2.relations.OpinionOf(pawnX);
            Check("fixture_b2_positive_opinion_basis", b2OpinionBefore >= 25,
                "visitorB2=" + visitorB2.thingIDNumber + ",target=" + pawnX.thingIDNumber
                + ",opinion=" + b2OpinionBefore);

            ThingDef statueDef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.LivingStatueDefName, true);
            Thing_AsfrLivingStatue sealedVisitor = ThingMaker.MakeThing(statueDef) as Thing_AsfrLivingStatue;
            if (sealedVisitor == null
                || !sealedVisitor.TryAcceptPawn(visitorB2, "MEASFR_Marble", AsfrSolidificationRules.SourceDebugKey, "B3-B2"))
            {
                Check("fixture_b2_sealed_visitor", false, "makeSealedVisitorFailed");
                return false;
            }

            IntVec3 tempCell = new IntVec3(origin.x + 3, 0, origin.z + 4);
            GenSpawn.Spawn(sealedVisitor, tempCell, map, Rot4.South);
            int now = Now();
            AsfrVoiceNotice notice;
            bool whisperOk = AsfrStatueCarryPerception.RecordWhisperCompleted(sealedVisitor, pawnX, now, out notice);
            Check("fixture_b2_real_whisper_recorded",
                whisperOk && notice != null
                && notice.voiceEvidence == (int)AsfrVoiceEvidence.RecognizedVoice,
                "notice=" + (notice != null ? notice.voiceEvidence.ToString(CultureInfo.InvariantCulture) : "null"));
            if (!whisperOk)
            {
                return false;
            }

            AsfrStatuePendingExperienceSummary snapshot = sealedVisitor.PendingExperience.Clone();
            Pawn released;
            Building_AsfrDisplayStand previousStand;
            IntVec3 dropCell = new IntVec3(origin.x + 3, 0, origin.z + 3);
            bool releasedOk = sealedVisitor.TryReleasePawn(dropCell, map, out released, out previousStand);
            Check("fixture_b2_real_release", releasedOk && ReferenceEquals(released, visitorB2) && released.Spawned,
                "released=" + (released != null ? released.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null"));
            if (!releasedOk)
            {
                return false;
            }

            visitorB2 = released;
            visitorB2Home = visitorB2.Position;
            Comp_AsfrSocialExperience social = visitorB2.GetComp<Comp_AsfrSocialExperience>();
            bool applied = social != null
                && social.ReceiveStatuePendingExperience(
                    sealedVisitor.StatueUid,
                    visitorB2.thingIDNumber,
                    snapshot,
                    null);
            Check("fixture_b2_real_handoff_applied", applied, "visitorB2=" + visitorB2.thingIDNumber);

            AsfrSocialImpression attributed = null;
            if (social != null)
            {
                for (int i = 0; i < social.Impressions.Count; i++)
                {
                    AsfrSocialImpression imp = social.Impressions[i];
                    if (imp != null
                        && ReferenceEquals(imp.otherPawn, pawnX)
                        && imp.role == AsfrImpressionRole.Speaker)
                    {
                        attributed = imp;
                        break;
                    }
                }
            }

            b2ImpressionSummary = attributed == null
                ? "missing"
                : "otherId=" + attributed.otherPawn.thingIDNumber
                    + ",role=" + attributed.role
                    + ",attitude=" + attributed.attitude
                    + ",chitchatFactor=" + F(attributed.chitchatWeightFactor)
                    + ",expiresTick=" + attributed.expiresTick;
            Check("fixture_b2_speaker_reassured_attributed",
                attributed != null
                && attributed.attitude == AsfrSocialAttitude.Reassured
                && attributed.expiresTick > now,
                b2ImpressionSummary);
            Info("B3_B2_HANDOFF visitorId=" + visitorB2.thingIDNumber
                + ",targetId=" + pawnX.thingIDNumber
                + ",opinion=" + b2OpinionBefore
                + "," + b2ImpressionSummary);

            if (sealedVisitor.Spawned)
            {
                sealedVisitor.Destroy(DestroyMode.Vanish);
            }

            return applied && attributed != null && attributed.attitude == AsfrSocialAttitude.Reassured;
        }

        private static bool PrepareLegacyBoundPawn()
        {
            if (legacyPawn == null || legacyStand == null || !legacyPawn.Spawned)
            {
                Check("fixture_legacy_pawn_ready", false, "missing");
                return false;
            }

            if (!SetSuppression(legacyPawn.thingIDNumber))
            {
                Check("fixture_legacy_suppression", false, "fieldMissing");
                return false;
            }

            legacySuppressionOwned = true;
            AsfrApi.Apply(
                legacyPawn,
                "MEASFR_Marble",
                1.00f,
                AsfrSolidificationRules.SourceDebugKey,
                true);
            bool sealedOk = AsfrApi.IsFullySealed(legacyPawn);
            if (sealedOk)
            {
                legacyPawn.Position = legacyStand.Position;
                legacyPawn.pather.StopDead();
                legacyStand.BindDisplayedPawn(legacyPawn);
            }

            Check("fixture_legacy_display_bound",
                sealedOk && legacyStand.HasDisplayedSealedPawn
                && ReferenceEquals(legacyStand.DisplayedPawn, legacyPawn)
                && legacyPawn.Position == legacyStand.Position,
                "sealed=" + B(sealedOk) + ",bound=" + B(legacyStand.HasDisplayedSealedPawn));
            return sealedOk && legacyStand.HasDisplayedSealedPawn;
        }

        private static bool SetSuppression(int pawnId)
        {
            FieldInfo field = typeof(GameComponent_AsfrMigration).GetField(
                "SuppressMaterializationForPawnId",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(int))
            {
                return false;
            }

            field.SetValue(null, pawnId);
            return true;
        }

        private static Building_AsfrDisplayStand SpawnStand(ThingDef standDef, IntVec3 cell)
        {
            Building_AsfrDisplayStand stand = GenSpawn.Spawn(
                ThingMaker.MakeThing(standDef, ThingDefOf.WoodLog),
                cell,
                map,
                Rot4.South) as Building_AsfrDisplayStand;
            if (stand != null)
            {
                stand.SetFaction(Faction.OfPlayer);
            }

            return stand;
        }

        private static Thing_AsfrLivingStatue MakeStatueWithoutSpawning(ThingDef statueDef, Pawn subject)
        {
            Thing_AsfrLivingStatue statue = ThingMaker.MakeThing(statueDef) as Thing_AsfrLivingStatue;
            if (statue == null
                || !statue.TryAcceptPawn(subject, "MEASFR_Marble", AsfrSolidificationRules.SourceDebugKey, "b3-runner"))
            {
                return null;
            }

            return statue;
        }

        private static bool PlaceStatueOnStand(
            Thing_AsfrLivingStatue statue,
            Building_AsfrDisplayStand stand,
            string actor)
        {
            if (statue == null || stand == null || !stand.Spawned || statue.Spawned)
            {
                return false;
            }

            Thing placed;
            if (!GenPlace.TryPlaceThing(statue, stand.Position, map, ThingPlaceMode.Direct, out placed)
                || !ReferenceEquals(placed, statue))
            {
                return false;
            }

            stand.BindDisplayedStatue(statue, actor);
            return stand.HasDisplayedStatue && ReferenceEquals(stand.DisplayedStatue, statue);
        }

        private static bool ReplaceStandExhibit(
            Building_AsfrDisplayStand stand,
            Thing_AsfrLivingStatue original,
            Thing_AsfrLivingStatue replacement,
            string actor)
        {
            if (stand == null || original == null || replacement == null)
            {
                return false;
            }

            stand.ReleaseDisplayedStatue();
            if (original.Spawned)
            {
                original.DeSpawn(DestroyMode.Vanish);
            }

            return PlaceStatueOnStand(replacement, stand, actor);
        }

        private static Pawn SpawnAdultAt(IntVec3 cell, string nick)
        {
            return SpawnAgeAt(cell, nick, 28f);
        }

        private static Pawn SpawnMinorAt(IntVec3 cell, string nick)
        {
            return SpawnAgeAt(cell, nick, 12f);
        }

        private static Pawn SpawnAgeAt(IntVec3 cell, string nick, float age)
        {
            if (map == null || !cell.IsValid || !cell.InBounds(map) || !cell.Standable(map))
            {
                return null;
            }

            PawnGenerationRequest req = new PawnGenerationRequest(
                PawnKindDefOf.Colonist,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false,
                canGeneratePawnRelations: false,
                mustBeCapableOfViolence: false,
                colonistRelationChanceFactor: 0f,
                forceAddFreeWarmLayerIfNeeded: false,
                allowGay: true,
                allowPregnant: false,
                allowFood: true,
                allowAddictions: false,
                inhabitant: false,
                certainlyBeenInCryptosleep: false,
                forceRedressWorldPawnIfFormerColonist: false,
                worldPawnFactionDoesntMatter: false,
                biocodeWeaponChance: 0f,
                biocodeApparelChance: 0f,
                extraPawnForExtraRelationChance: null,
                relationWithExtraPawnChanceFactor: 0f,
                validatorPreGear: null,
                validatorPostGear: null,
                forcedTraits: null,
                prohibitedTraits: null,
                minChanceToRedressWorldPawn: null,
                fixedBiologicalAge: age,
                fixedChronologicalAge: age);
            Pawn pawn = PawnGenerator.GeneratePawn(req);
            if (pawn == null)
            {
                return null;
            }

            GenSpawn.Spawn(pawn, cell, map);
            pawn.Name = new NameTriple(nick, nick, "B3");
            if (pawn.jobs != null && pawn.CurJob != null)
            {
                pawn.jobs.StopAll();
            }

            if (pawn.pather != null)
            {
                pawn.pather.StopDead();
            }

            return pawn;
        }

        private static void NeutralizeOpinionFixturePair(Pawn a, Pawn b)
        {
            Pawn[] pair = new Pawn[] { a, b };
            for (int i = 0; i < pair.Length; i++)
            {
                Pawn p = pair[i];
                if (p == null)
                {
                    continue;
                }

                if (p.story != null && p.story.traits != null && p.story.traits.allTraits != null)
                {
                    List<Trait> traits = new List<Trait>(p.story.traits.allTraits);
                    for (int j = 0; j < traits.Count; j++)
                    {
                        p.story.traits.RemoveTrait(traits[j]);
                    }
                }

                if (p.health != null)
                {
                    p.health.RemoveAllHediffs();
                }

                if (p.relations != null)
                {
                    p.relations.ClearAllRelations();
                }

                if (p.needs != null && p.needs.mood != null
                    && p.needs.mood.thoughts != null && p.needs.mood.thoughts.memories != null)
                {
                    p.needs.mood.thoughts.memories.Memories.Clear();
                }
            }
        }

        private static bool AddVerifiedSocialMemory(Pawn subject, Pawn other, string thoughtDefName)
        {
            if (subject == null || other == null || subject.needs == null || subject.needs.mood == null
                || subject.needs.mood.thoughts == null || subject.needs.mood.thoughts.memories == null)
            {
                return false;
            }

            ThoughtDef def = DefDatabase<ThoughtDef>.GetNamedSilentFail(thoughtDefName);
            if (def == null)
            {
                return false;
            }

            Thought_MemorySocial memory = ThoughtMaker.MakeThought(def) as Thought_MemorySocial;
            if (memory == null)
            {
                return false;
            }

            memory.otherPawn = other;
            subject.needs.mood.thoughts.memories.TryGainMemory(memory, other);
            return true;
        }

        private static void ResetVisitor(Pawn pawn, IntVec3 home)
        {
            if (pawn == null)
            {
                return;
            }

            if (pawn.jobs != null)
            {
                pawn.jobs.StopAll();
            }

            if (pawn.pather != null)
            {
                pawn.pather.StopDead();
            }

            if (home.IsValid && home.InBounds(map) && home.Standable(map))
            {
                pawn.Position = home;
            }
        }

        /// <summary>
        /// Dwell sampling on a displayed statue is a separate B2 witness path. Keep idle
        /// visitors out of the small gallery while a runtime Admire job is being observed,
        /// otherwise their independent PublicDisplay samples could legitimately add a
        /// pending entry and mask the silent-Admire pendingDelta==0 assertion.
        /// </summary>
        private static void StageBystanders(Pawn active)
        {
            MoveAwayFromGallery(visitorMain, active);
            MoveAwayFromGallery(visitorB2, active);
            MoveAwayFromGallery(minorPawn, active);
        }

        private static void MoveAwayFromGallery(Pawn pawn, Pawn active)
        {
            if (pawn == null || ReferenceEquals(pawn, active) || !pawn.Spawned)
            {
                return;
            }

            if (pawn.jobs != null)
            {
                pawn.jobs.StopAll();
            }

            if (pawn.pather != null)
            {
                pawn.pather.StopDead();
            }

            IntVec3 cell;
            if (!TryFindOutdoorCell(out cell))
            {
                cell = stagingCell;
            }

            if (cell.IsValid && cell.InBounds(map) && cell.Standable(map))
            {
                pawn.Position = cell;
            }
        }

        private static string RoomTag(Room room)
        {
            if (room == null)
            {
                return "null";
            }

            return (room.PsychologicallyOutdoors ? "outdoor" : "indoor")
                + (room.Role != null ? ":" + room.Role.defName : ":none");
        }

        private static bool TryFindClearOrigin(
            int width,
            int height,
            IntVec3 avoid,
            int avoidRadius,
            out IntVec3 found)
        {
            found = IntVec3.Invalid;
            IntVec3 center = map.Center;
            int limit = Mathf.Max(map.Size.x, map.Size.z);
            for (int r = 0; r <= limit; r += 3)
            {
                for (int dx = -r; dx <= r; dx += 3)
                {
                    for (int dz = -r; dz <= r; dz += 3)
                    {
                        if (r > 0 && dx != -r && dx != r && dz != -r && dz != r)
                        {
                            continue;
                        }

                        IntVec3 candidate = new IntVec3(center.x + dx, 0, center.z + dz);
                        if (avoid.IsValid)
                        {
                            int ax = candidate.x - avoid.x;
                            int az = candidate.z - avoid.z;
                            if (ax * ax + az * az < avoidRadius * avoidRadius)
                            {
                                continue;
                            }
                        }

                        if (IsAreaUsable(candidate, width, height))
                        {
                            found = candidate;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool IsAreaUsable(IntVec3 areaOrigin, int width, int height)
        {
            for (int x = 0; x < width; x++)
            {
                for (int z = 0; z < height; z++)
                {
                    IntVec3 c = new IntVec3(areaOrigin.x + x, 0, areaOrigin.z + z);
                    if (!c.InBounds(map) || c.Fogged(map))
                    {
                        return false;
                    }

                    TerrainDef terrain = c.GetTerrain(map);
                    if (terrain == null || !terrain.affordances.Contains(TerrainAffordanceDefOf.Medium))
                    {
                        return false;
                    }

                    if (c.GetFirstBuilding(map) != null || c.GetFirstPawn(map) != null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static void BuildIndoorGallery(IntVec3 areaOrigin, int width, int height)
        {
            ThingDef wallDef = ThingDefOf.Wall;
            ThingDef stuff = ThingDefOf.WoodLog;
            for (int x = 0; x < width; x++)
            {
                for (int z = 0; z < height; z++)
                {
                    IntVec3 c = new IntVec3(areaOrigin.x + x, 0, areaOrigin.z + z);
                    List<Thing> things = new List<Thing>(c.GetThingList(map));
                    for (int i = 0; i < things.Count; i++)
                    {
                        if (things[i] != null && !(things[i] is Pawn) && things[i].def.destroyable)
                        {
                            things[i].Destroy(DestroyMode.Vanish);
                        }
                    }

                    bool border = x == 0 || z == 0 || x == width - 1 || z == height - 1;
                    if (border)
                    {
                        Thing wall = ThingMaker.MakeThing(wallDef, stuff);
                        wall.SetFaction(Faction.OfPlayer);
                        GenSpawn.Spawn(wall, c, map);
                    }

                    map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                }
            }
        }

        private static bool TryFindOutdoorCell(out IntVec3 cell)
        {
            cell = IntVec3.Invalid;
            IntVec3 center = map.Center;
            int limit = Mathf.Max(map.Size.x, map.Size.z);
            for (int r = 4; r <= limit; r += 3)
            {
                for (int dx = -r; dx <= r; dx += 3)
                {
                    for (int dz = -r; dz <= r; dz += 3)
                    {
                        if (r > 0 && dx != -r && dx != r && dz != -r && dz != r)
                        {
                            continue;
                        }

                        IntVec3 c = new IntVec3(center.x + dx, 0, center.z + dz);
                        if (!c.InBounds(map) || !c.Standable(map) || c.Fogged(map) || c.Roofed(map))
                        {
                            continue;
                        }

                        int ax = c.x - origin.x;
                        int az = c.z - origin.z;
                        if (ax * ax + az * az < 144
                            || c.GetFirstBuilding(map) != null
                            || c.GetFirstPawn(map) != null)
                        {
                            continue;
                        }

                        cell = c;
                        return true;
                    }
                }
            }

            return false;
        }

        // ==================== RANDOM-INPUT FIXTURES ====================

        private static float FirstRandValue(int seed)
        {
            Rand.PushState(seed);
            try
            {
                return Rand.Value;
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static ulong StateAfterValues(int seed, int count)
        {
            Rand.PushState(seed);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    float unused = Rand.Value;
                }

                return RandState();
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static void PrepareFixedRandomInputs()
        {
            // Stratified, deterministic rejection sampling of a fixed set of game RNG seeds:
            // 128 below -15% threshold, 128 in the neutral->negative critical band, 128 in the
            // neutral->positive critical band, 128 above +15% threshold. This guarantees the
            // regression exercises both critical flips instead of relying on one lucky draw.
            const int perBand = 128;
            List<int> seeds = new List<int>(perBand * 4);
            int[] counts = new int[4];
            for (int seed = 1; seed <= 200000 && seeds.Count < perBand * 4; seed++)
            {
                float u = FirstRandValue(seed);
                int band = -1;
                if (u < 0.444f) band = 0;
                else if (u >= 0.445f && u < 0.499f) band = 1;
                else if (u > 0.501f && u < 0.555f) band = 2;
                else if (u > 0.556f) band = 3;
                if (band < 0 || counts[band] >= perBand)
                {
                    continue;
                }

                counts[band]++;
                seeds.Add(seed);
                if (band == 1 && criticalNegativeSeed < 0) criticalNegativeSeed = seed;
                if (band == 2 && criticalPositiveSeed < 0) criticalPositiveSeed = seed;
            }

            fixedSeeds = seeds.ToArray();
            fixedValues = new float[fixedSeeds.Length];
            fixedAfterOneValue = new ulong[fixedSeeds.Length];
            for (int i = 0; i < fixedSeeds.Length; i++)
            {
                fixedValues[i] = FirstRandValue(fixedSeeds[i]);
                fixedAfterOneValue[i] = StateAfterValues(fixedSeeds[i], 1);
            }

            Check("fixed_inputs_stratified_ready",
                fixedSeeds.Length == perBand * 4
                && criticalNegativeSeed >= 0 && criticalPositiveSeed >= 0,
                "count=" + fixedSeeds.Length + ",bands=" + counts[0] + "/" + counts[1]
                + "/" + counts[2] + "/" + counts[3]
                + ",criticalNegSeed=" + criticalNegativeSeed
                + ",criticalPosSeed=" + criticalPositiveSeed);

            fallbackSeed = -1;
            for (int seed = 1; seed <= 100000 && fallbackSeed < 0; seed++)
            {
                Rand.PushState(seed);
                try
                {
                    float u1 = Rand.Value;
                    float u2 = Rand.Value;
                    if (u1 < 0.32f && u2 > 0.52f)
                    {
                        fallbackSeed = seed;
                    }
                }
                finally
                {
                    Rand.PopState();
                }
            }

            Check("fixed_inputs_fallback_seed_ready", fallbackSeed >= 0, "seed=" + fallbackSeed);
        }

        private static Job GiveWithSeed(Pawn pawn, int seed, out ulong finalState)
        {
            Rand.PushState(seed);
            try
            {
                Job job = giver.TryGiveJob(pawn);
                finalState = RandState();
                return job;
            }
            finally
            {
                Rand.PopState();
            }
        }

        // ==================== SYNCHRONOUS SELECTION TESTS ====================

        private static void SetRegistry(params Building_AsfrDisplayStand[] stands)
        {
            testRegistry.Clear();
            if (stands != null)
            {
                for (int i = 0; i < stands.Length; i++)
                {
                    if (stands[i] != null)
                    {
                        testRegistry.Add(stands[i]);
                    }
                }
            }
        }

        private static Building_AsfrDisplayStand SelectedStand(Job job)
        {
            return job != null && job.targetA.Thing != null
                ? job.targetA.Thing as Building_AsfrDisplayStand
                : null;
        }

        private static Thing TargetC(Job job)
        {
            return job != null ? job.targetC.Thing : null;
        }

        private static List<AsfrSocialImpression> GetMutableImpressions(Pawn pawn)
        {
            if (pawn == null)
            {
                return null;
            }

            Comp_AsfrSocialExperience social = pawn.GetComp<Comp_AsfrSocialExperience>();
            if (social == null)
            {
                return null;
            }

            List<AsfrSocialImpression> list = social.Impressions as List<AsfrSocialImpression>;
            if (list != null)
            {
                return list;
            }

            FieldInfo field = typeof(Comp_AsfrSocialExperience).GetField(
                "impressions",
                BindingFlags.Instance | BindingFlags.NonPublic);
            return field != null ? field.GetValue(social) as List<AsfrSocialImpression> : null;
        }

        private static void ClearImpressions(Pawn pawn)
        {
            List<AsfrSocialImpression> list = GetMutableImpressions(pawn);
            if (list != null)
            {
                list.Clear();
            }
        }

        private static void AddImpression(Pawn visitor, AsfrSocialImpression impression)
        {
            List<AsfrSocialImpression> list = GetMutableImpressions(visitor);
            if (list != null && impression != null)
            {
                list.Add(impression);
            }
        }

        private static AsfrSocialImpression MakeImpression(
            Pawn other,
            string otherLabel,
            AsfrSocialAttitude attitude,
            float chitchatFactor,
            int lastEventTick,
            int expiresTick,
            AsfrImpressionRole role,
            string reasonKey)
        {
            return new AsfrSocialImpression
            {
                otherPawn = other,
                otherLabel = otherLabel ?? string.Empty,
                role = role,
                attitude = attitude,
                chitchatWeightFactor = chitchatFactor,
                lastEventTick = lastEventTick,
                expiresTick = expiresTick,
                reasonKey = reasonKey ?? string.Empty,
                roomRoleDefName = "DiningRoom"
            };
        }

        private static string SocialFingerprint(Pawn pawn)
        {
            if (pawn == null)
            {
                return "null";
            }

            Comp_AsfrSocialExperience social = pawn.GetComp<Comp_AsfrSocialExperience>();
            if (social == null)
            {
                return "noSocial";
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("visits=").Append(social.RecentVisits.Count.ToString(CultureInfo.InvariantCulture));
            sb.Append("|imps=").Append(social.Impressions.Count.ToString(CultureInfo.InvariantCulture));
            sb.Append("|settled=").Append(social.SettledStatueKeyCount.ToString(CultureInfo.InvariantCulture));
            sb.Append("|feedback=").Append(social.StatueFeedbackShownCount.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < social.Impressions.Count; i++)
            {
                AsfrSocialImpression imp = social.Impressions[i];
                sb.Append("|");
                if (imp == null)
                {
                    sb.Append("null");
                    continue;
                }

                sb.Append(imp.otherPawn != null ? imp.otherPawn.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null");
                sb.Append(",").Append(imp.otherLabel ?? string.Empty);
                sb.Append(",").Append(imp.role.ToString());
                sb.Append(",").Append(imp.attitude.ToString());
                sb.Append(",").Append(imp.chitchatWeightFactor.ToString("R", CultureInfo.InvariantCulture));
                sb.Append(",").Append(imp.lastEventTick.ToString(CultureInfo.InvariantCulture));
                sb.Append(",").Append(imp.expiresTick.ToString(CultureInfo.InvariantCulture));
                sb.Append(",").Append(imp.reasonKey ?? string.Empty);
                sb.Append(",").Append(imp.roomRoleDefName ?? string.Empty);
            }

            return sb.ToString();
        }

        private static string CoreFingerprint(Pawn pawn)
        {
            if (pawn == null)
            {
                return "null";
            }

            Comp_MindExpansion core = pawn.GetComp<Comp_MindExpansion>();
            if (core == null)
            {
                return "noCore";
            }

            return core.Shame.ToString("R", CultureInfo.InvariantCulture) + "/"
                + core.Corruption.ToString("R", CultureInfo.InvariantCulture) + "/"
                + core.Brainwashing.ToString("R", CultureInfo.InvariantCulture);
        }

        private static int CountAdmired(Thing_AsfrLivingStatue statue)
        {
            if (statue == null || statue.ObjectiveHistory == null)
            {
                return 0;
            }

            int count = 0;
            IReadOnlyList<AsfrStatueHistoryEntry> history = statue.ObjectiveHistory;
            for (int i = 0; i < history.Count; i++)
            {
                if (history[i] != null
                    && string.Equals(history[i].eventKey, StatueEventAdmired, StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }

        private static int PendingCount(Thing_AsfrLivingStatue statue)
        {
            return statue != null && statue.PendingExperience != null
                ? statue.PendingExperience.totalCount
                : 0;
        }

        private static string StatueFingerprint(Thing_AsfrLivingStatue statue)
        {
            if (statue == null)
            {
                return "null";
            }

            return "admired=" + CountAdmired(statue).ToString(CultureInfo.InvariantCulture)
                + ",objective=" + (statue.ObjectiveHistory != null ? statue.ObjectiveHistory.Count : -1)
                + ",pending=" + PendingCount(statue).ToString(CultureInfo.InvariantCulture);
        }

        private static float OracleWeight(AsfrSocialAttitude attitude)
        {
            if (attitude == AsfrSocialAttitude.Reassured) return OraclePositive;
            if (attitude == AsfrSocialAttitude.Embarrassed) return OracleNegative;
            return OracleNeutral;
        }

        private static AsfrSocialImpression StrongestForDiagnostics(Pawn visitor, Pawn original, int now)
        {
            if (original == null)
            {
                return null;
            }

            List<AsfrSocialImpression> list = GetMutableImpressions(visitor);
            return list != null
                ? Comp_AsfrSocialExperience.SelectStrongestActiveImpressionFromList(list, original, now, false)
                : null;
        }

        private static void LogCandidateDetails(string tag, Pawn visitor)
        {
            if (visitor == null || testRegistry == null)
            {
                return;
            }

            List<Building_AsfrDisplayStand> sorted = new List<Building_AsfrDisplayStand>(testRegistry);
            sorted.Sort((a, b) => a.thingIDNumber.CompareTo(b.thingIDNumber));
            int now = AsfrSolidificationRules.CurrentTick;
            Info("B3_CANDIDATE_POOL scenario=" + tag + " visitorId=" + visitor.thingIDNumber
                + " count=" + sorted.Count + " sortedBy=thingIDNumber");
            for (int i = 0; i < sorted.Count; i++)
            {
                Building_AsfrDisplayStand stand = sorted[i];
                Thing exhibit = stand.HasDisplayedStatue
                    ? (Thing)stand.DisplayedStatue
                    : (stand.HasDisplayedSealedPawn ? stand.DisplayedPawn : null);
                Pawn original = stand.HasDisplayedStatue && stand.DisplayedStatue != null
                    ? stand.DisplayedStatue.InnerPawn
                    : (stand.HasDisplayedSealedPawn ? stand.DisplayedPawn : null);
                AsfrSocialImpression imp = StrongestForDiagnostics(visitor, original, now);
                float weight = imp != null ? OracleWeight(imp.attitude) : OracleNeutral;
                Info("B3_CANDIDATE scenario=" + tag + " rank=" + i
                    + " standId=" + stand.thingIDNumber
                    + " exhibitId=" + (exhibit != null ? exhibit.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                    + " originalId=" + (original != null ? original.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                    + " weight=" + F(weight)
                    + " basis=" + (imp == null
                        ? "none->neutral(1.00)"
                        : imp.attitude + "(" + weight.ToString("0.00", CultureInfo.InvariantCulture) + ")"
                            + ";role=" + imp.role
                            + ";factor=" + F(imp.chitchatWeightFactor)
                            + ";last=" + imp.lastEventTick
                            + ";expires=" + imp.expiresTick));
            }
        }

        private static void TestOrderIndependence()
        {
            ClearImpressions(visitorMain);
            SetRegistry(standFirst, standSecond);
            Info("B3_ORDER_BEGIN seeds=" + fixedSeeds.Length + " order=id-ascending");
            LogCandidateDetails("order_neutral", visitorMain);

            // Registry mutation alone must never consume the normal game RNG.
            Rand.PushState(424242);
            try
            {
                ulong before = RandState();
                SetRegistry(standSecond, standFirst);
                ulong afterSwap = RandState();
                SetRegistry(standFirst, standSecond);
                ulong afterRestore = RandState();
                Check("order_registry_only_swap_uses_no_rng",
                    before == afterSwap && before == afterRestore,
                    "changed=" + B(before != afterSwap || before != afterRestore));
            }
            finally
            {
                Rand.PopState();
            }

            int mismatches = 0;
            int targetBMismatches = 0;
            int targetCMismatches = 0;
            int rngMismatches = 0;
            int normalFirst = 0;
            int normalSecond = 0;
            int swappedFirst = 0;
            int swappedSecond = 0;
            int sampleCount = fixedSeeds.Length;
            for (int i = 0; i < sampleCount; i++)
            {
                int seed = fixedSeeds[i];
                SetRegistry(standFirst, standSecond);
                ulong finalNormal;
                Job normalJob = GiveWithSeed(visitorMain, seed, out finalNormal);
                Building_AsfrDisplayStand normalStand = SelectedStand(normalJob);

                SetRegistry(standSecond, standFirst);
                ulong finalSwapped;
                Job swappedJob = GiveWithSeed(visitorMain, seed, out finalSwapped);
                Building_AsfrDisplayStand swappedStand = SelectedStand(swappedJob);
                SetRegistry(standFirst, standSecond);

                if (!ReferenceEquals(normalStand, swappedStand))
                {
                    mismatches++;
                }

                if (normalJob == null || swappedJob == null
                    || normalJob.targetB.Cell != swappedJob.targetB.Cell)
                {
                    targetBMismatches++;
                }

                if (normalJob == null || swappedJob == null
                    || !ReferenceEquals(TargetC(normalJob), TargetC(swappedJob)))
                {
                    targetCMismatches++;
                }

                ulong expected = fixedAfterOneValue[i];
                if (finalNormal != expected || finalSwapped != expected)
                {
                    rngMismatches++;
                }

                if (ReferenceEquals(normalStand, standFirst)) normalFirst++;
                else if (ReferenceEquals(normalStand, standSecond)) normalSecond++;
                if (ReferenceEquals(swappedStand, standFirst)) swappedFirst++;
                else if (ReferenceEquals(swappedStand, standSecond)) swappedSecond++;
            }

            Check("order_target_stable_under_registry_swap", mismatches == 0,
                "mismatches=" + mismatches + " of " + sampleCount);
            Check("order_watch_cell_stable_under_registry_swap", targetBMismatches == 0,
                "mismatches=" + targetBMismatches);
            Check("order_identity_target_stable_under_registry_swap", targetCMismatches == 0,
                "mismatches=" + targetCMismatches);
            Check("order_success_consumes_exactly_one_rand_value", rngMismatches == 0,
                "mismatches=" + rngMismatches);
            Check("order_both_stands_selectable_not_min_id",
                normalFirst > 0 && normalSecond > 0
                && swappedFirst == normalFirst && swappedSecond == normalSecond,
                "normal=" + normalFirst + "/" + normalSecond
                + ",swapped=" + swappedFirst + "/" + swappedSecond);
            Info("B3_ORDER_SUMMARY samples=" + sampleCount
                + ",mismatches=" + mismatches
                + ",normalFirst=" + normalFirst + ",normalSecond=" + normalSecond
                + ",swappedFirst=" + swappedFirst + ",swappedSecond=" + swappedSecond
                + ",rngMismatches=" + rngMismatches);
        }

        private static float WeightThresholdForFirst(float targetWeight)
        {
            return targetWeight / (targetWeight + OracleNeutral);
        }

        private static int OracleFirstCount(float targetWeight)
        {
            float threshold = WeightThresholdForFirst(targetWeight);
            int count = 0;
            for (int i = 0; i < fixedValues.Length; i++)
            {
                if (fixedValues[i] < threshold)
                {
                    count++;
                }
            }

            return count;
        }

        private static void RunWeightCase(
            string name,
            float declaredTargetWeight,
            Action configure)
        {
            ClearImpressions(visitorMain);
            SetRegistry(standFirst, standSecond);
            int now = AsfrSolidificationRules.CurrentTick;
            if (configure != null)
            {
                configure();
            }

            string socialBefore = SocialFingerprint(visitorMain);
            string coreBefore = CoreFingerprint(visitorMain);
            string statueXBefore = StatueFingerprint(statueX);
            string statueYBefore = StatueFingerprint(statueY);
            float threshold = WeightThresholdForFirst(declaredTargetWeight);
            int oracleFirst = OracleFirstCount(declaredTargetWeight);
            int picksFirst = 0;
            int mismatches = 0;
            int targetCMismatches = 0;
            int rngMismatches = 0;

            for (int i = 0; i < fixedSeeds.Length; i++)
            {
                ulong finalState;
                Job job = GiveWithSeed(visitorMain, fixedSeeds[i], out finalState);
                Building_AsfrDisplayStand selected = SelectedStand(job);
                bool expectFirst = fixedValues[i] < threshold;
                Building_AsfrDisplayStand expectedStand = expectFirst ? standFirst : standSecond;
                Thing expectedOriginal = expectFirst ? (Thing)pawnX : pawnY;
                if (!ReferenceEquals(selected, expectedStand))
                {
                    mismatches++;
                }

                if (job == null || !ReferenceEquals(TargetC(job), expectedOriginal))
                {
                    targetCMismatches++;
                }

                if (ReferenceEquals(selected, standFirst))
                {
                    picksFirst++;
                }

                if (finalState != fixedAfterOneValue[i])
                {
                    rngMismatches++;
                }
            }

            Check("weight_" + name + "_matches_oracle_per_input",
                mismatches == 0 && picksFirst == oracleFirst && targetCMismatches == 0,
                "picks=" + picksFirst + ",oracle=" + oracleFirst + ",mismatches=" + mismatches
                + ",targetCMismatches=" + targetCMismatches);
            Check("weight_" + name + "_exactly_one_rand_per_success", rngMismatches == 0,
                "mismatches=" + rngMismatches);
            Check("weight_" + name + "_read_only",
                socialBefore == SocialFingerprint(visitorMain)
                && coreBefore == CoreFingerprint(visitorMain)
                && statueXBefore == StatueFingerprint(statueX)
                && statueYBefore == StatueFingerprint(statueY),
                "socialSame=" + B(socialBefore == SocialFingerprint(visitorMain))
                + ",coreSame=" + B(coreBefore == CoreFingerprint(visitorMain)));
            Info("B3_WEIGHT_RESULT case=" + name
                + " targetId=" + pawnX.thingIDNumber
                + " targetStandId=" + standFirst.thingIDNumber
                + " declaredWeight=" + F(declaredTargetWeight)
                + " firstPicks=" + picksFirst + "/" + fixedSeeds.Length
                + " oracleFirst=" + oracleFirst
                + " mismatches=" + mismatches
                + " rngMismatches=" + rngMismatches
                + " scoreReadOnly=" + B(socialBefore == SocialFingerprint(visitorMain)
                    && coreBefore == CoreFingerprint(visitorMain)
                    && statueXBefore == StatueFingerprint(statueX)
                    && statueYBefore == StatueFingerprint(statueY))
                + " basis=" + (configure == null ? "no-impression->neutral" : "configured-above"));
            ClearImpressions(visitorMain);
        }

        private static void TestWeights()
        {
            if (fixedSeeds == null || fixedSeeds.Length == 0)
            {
                return;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            int positiveTick = now;
            int negativeTick = now;
            ClearImpressions(visitorMain);

            RunWeightCase("none_neutral", OracleNeutral, null);
            RunWeightCase("positive_reassured", OraclePositive, delegate
            {
                AddImpression(visitorMain, MakeImpression(
                    pawnX, pawnX.LabelShort, AsfrSocialAttitude.Reassured, 1.60f,
                    positiveTick, positiveTick + 300000, AsfrImpressionRole.Speaker,
                    "MEASFR_Social_React_RecognizedVoiceReassured"));
            });
            RunWeightCase("negative_embarrassed", OracleNegative, delegate
            {
                AddImpression(visitorMain, MakeImpression(
                    pawnX, pawnX.LabelShort, AsfrSocialAttitude.Embarrassed, 0.35f,
                    negativeTick, negativeTick + 300000, AsfrImpressionRole.Contact,
                    "MEASFR_Social_React_TouchPublicExposed"));
            });
            RunWeightCase("expired_positive", OracleNeutral, delegate
            {
                AddImpression(visitorMain, MakeImpression(
                    pawnX, pawnX.LabelShort, AsfrSocialAttitude.Reassured, 1.60f,
                    now - 10000, now - 1, AsfrImpressionRole.Speaker,
                    "MEASFR_Social_React_RecognizedVoiceReassured"));
            });
            RunWeightCase("unrelated_third_positive", OracleNeutral, delegate
            {
                AddImpression(visitorMain, MakeImpression(
                    pawnZ, pawnZ.LabelShort, AsfrSocialAttitude.Reassured, 1.60f,
                    now, now + 300000, AsfrImpressionRole.Speaker,
                    "MEASFR_Social_React_RecognizedVoiceReassured"));
            });
            RunWeightCase("unrelated_third_negative", OracleNeutral, delegate
            {
                AddImpression(visitorMain, MakeImpression(
                    pawnZ, pawnZ.LabelShort, AsfrSocialAttitude.Embarrassed, 0.35f,
                    now, now + 300000, AsfrImpressionRole.Contact,
                    "MEASFR_Social_React_TouchPublicExposed"));
            });
            RunWeightCase("anonymous_same_label_positive", OracleNeutral, delegate
            {
                AddImpression(visitorMain, MakeImpression(
                    null, pawnX.LabelShort, AsfrSocialAttitude.Reassured, 1.60f,
                    now, now + 300000, AsfrImpressionRole.Speaker,
                    "MEASFR_Social_React_RecognizedVoiceReassured"));
            });
            RunWeightCase("target_neutral_record", OracleNeutral, delegate
            {
                AddImpression(visitorMain, MakeImpression(
                    pawnX, pawnX.LabelShort, AsfrSocialAttitude.Neutral, 1.00f,
                    now, now + 300000, AsfrImpressionRole.Speaker,
                    "MEASFR_Social_React_RecognizedVoice"));
            });
            RunWeightCase("blocked_chitchat_positive", OraclePositive, delegate
            {
                AddImpression(visitorMain, MakeImpression(
                    pawnX, pawnX.LabelShort, AsfrSocialAttitude.Reassured, 0f,
                    now, now + 300000, AsfrImpressionRole.Speaker,
                    "MEASFR_Social_React_RecognizedVoiceReassured"));
                Comp_AsfrSocialExperience social = visitorMain.GetComp<Comp_AsfrSocialExperience>();
                string reason;
                float chit = social != null ? social.GetChitchatWeightFactor(pawnX, out reason) : -1f;
                Check("chitchat_zero_block_precondition", chit <= 0f, "factor=" + F(chit));
            });
            RunWeightCase("blocked_chitchat_negative", OracleNegative, delegate
            {
                AddImpression(visitorMain, MakeImpression(
                    pawnX, pawnX.LabelShort, AsfrSocialAttitude.Embarrassed, 0f,
                    now, now + 300000, AsfrImpressionRole.Contact,
                    "MEASFR_Social_React_TouchPublicExposed"));
                Comp_AsfrSocialExperience social = visitorMain.GetComp<Comp_AsfrSocialExperience>();
                string reason;
                float chit = social != null ? social.GetChitchatWeightFactor(pawnX, out reason) : -1f;
                Check("chitchat_zero_block_precondition_negative", chit <= 0f, "factor=" + F(chit));
            });
            RunWeightCase("conflict_negative_wins_existing_rule", OracleNegative, delegate
            {
                AddImpression(visitorMain, MakeImpression(
                    pawnX, pawnX.LabelShort, AsfrSocialAttitude.Reassured, 1.60f,
                    now - 10, now + 300000, AsfrImpressionRole.Speaker,
                    "MEASFR_Social_React_RecognizedVoiceReassured"));
                AddImpression(visitorMain, MakeImpression(
                    pawnX, pawnX.LabelShort, AsfrSocialAttitude.Embarrassed, 0.35f,
                    now - 20, now + 300000, AsfrImpressionRole.Contact,
                    "MEASFR_Social_React_TouchPublicExposed"));
            });

            int posFlips = 0;
            int negFlips = 0;
            int neutralOracle = OracleFirstCount(OracleNeutral);
            int positiveOracle = OracleFirstCount(OraclePositive);
            int negativeOracle = OracleFirstCount(OracleNegative);
            float positiveThreshold = WeightThresholdForFirst(OraclePositive);
            float negativeThreshold = WeightThresholdForFirst(OracleNegative);
            for (int i = 0; i < fixedValues.Length; i++)
            {
                float u = fixedValues[i];
                bool neutralFirst = u < 0.5f;
                bool positiveFirst = u < positiveThreshold;
                bool negativeFirst = u < negativeThreshold;
                if (!neutralFirst && positiveFirst) posFlips++;
                if (neutralFirst && !negativeFirst) negFlips++;
            }

            Check("weight_positive_raises_picks_and_flips_critical_inputs",
                posFlips > 0 && positiveOracle > neutralOracle,
                "oracleNeutral=" + neutralOracle + ",oraclePositive=" + positiveOracle
                + ",criticalFlips=" + posFlips);
            Check("weight_negative_lowers_picks_and_flips_critical_inputs",
                negFlips > 0 && negativeOracle < neutralOracle,
                "oracleNeutral=" + neutralOracle + ",oracleNegative=" + negativeOracle
                + ",criticalFlips=" + negFlips);
            Info("B3_WEIGHT_CRITICAL sameInputs=" + fixedValues.Length
                + ",neutralFirst=" + neutralOracle
                + ",positiveFirst=" + positiveOracle
                + ",negativeFirst=" + negativeOracle
                + ",positiveFlips=" + posFlips
                + ",negativeFlips=" + negFlips);
            ClearImpressions(visitorMain);
        }

        private static void TestLegacyWeight()
        {
            if (legacyPawn == null || legacyStand == null || !legacyStand.HasDisplayedSealedPawn)
            {
                Check("legacy_weight_fixture_ready", false, "missing");
                return;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            SetRegistry(standFirst, legacyStand);
            ClearImpressions(visitorMain);

            float[] weights = new float[] { OracleNeutral, OraclePositive };
            int[] picksSecond = new int[weights.Length];
            for (int c = 0; c < weights.Length; c++)
            {
                if (c == 1)
                {
                    AddImpression(visitorMain, MakeImpression(
                        legacyPawn, legacyPawn.LabelShort, AsfrSocialAttitude.Reassured, 1.60f,
                        now, now + 300000, AsfrImpressionRole.Speaker,
                        "MEASFR_Social_React_RecognizedVoiceReassured"));
                }

                string socialBefore = SocialFingerprint(visitorMain);
                string coreBefore = CoreFingerprint(visitorMain);
                float weight = weights[c];
                float thresholdFirst = OracleNeutral / (OracleNeutral + weight);
                int oracleSecond = 0;
                int mismatches = 0;
                int targetCMismatches = 0;
                int rngMismatches = 0;
                for (int i = 0; i < fixedSeeds.Length; i++)
                {
                    ulong finalState;
                    Job job = GiveWithSeed(visitorMain, fixedSeeds[i], out finalState);
                    Building_AsfrDisplayStand selected = SelectedStand(job);
                    bool expectFirst = fixedValues[i] < thresholdFirst;
                    Building_AsfrDisplayStand expectedStand = expectFirst ? standFirst : legacyStand;
                    Thing expectedOriginal = expectFirst ? (Thing)pawnX : legacyPawn;
                    if (!ReferenceEquals(selected, expectedStand))
                    {
                        mismatches++;
                    }

                    if (job == null || !ReferenceEquals(TargetC(job), expectedOriginal))
                    {
                        targetCMismatches++;
                    }

                    if (!expectFirst)
                    {
                        oracleSecond++;
                    }

                    if (ReferenceEquals(selected, legacyStand))
                    {
                        picksSecond[c]++;
                    }

                    if (finalState != fixedAfterOneValue[i])
                    {
                        rngMismatches++;
                    }
                }

                string tag = c == 0 ? "legacy_neutral" : "legacy_positive_displayedpawn";
                Check("weight_" + tag + "_matches_oracle_per_input",
                    mismatches == 0 && targetCMismatches == 0 && picksSecond[c] == oracleSecond,
                    "secondPicks=" + picksSecond[c] + ",oracleSecond=" + oracleSecond
                    + ",mismatches=" + mismatches + ",targetCMismatches=" + targetCMismatches);
                Check("weight_" + tag + "_exactly_one_rand_per_success", rngMismatches == 0,
                    "mismatches=" + rngMismatches);
                Check("weight_" + tag + "_read_only",
                    socialBefore == SocialFingerprint(visitorMain)
                    && coreBefore == CoreFingerprint(visitorMain),
                    "socialSame=" + B(socialBefore == SocialFingerprint(visitorMain))
                    + ",coreSame=" + B(coreBefore == CoreFingerprint(visitorMain)));
                Info("B3_WEIGHT_RESULT case=" + tag
                    + " targetStandId=" + legacyStand.thingIDNumber
                    + " targetOriginalId=" + legacyPawn.thingIDNumber
                    + " targetPositionInSortedPool=second"
                    + " declaredWeight=" + F(weight)
                    + " secondPicks=" + picksSecond[c] + "/" + fixedSeeds.Length
                    + " oracleSecond=" + oracleSecond
                    + " mismatches=" + mismatches);
            }

            Check("legacy_positive_displayedpawn_raises_visits",
                picksSecond[1] > picksSecond[0],
                "neutralSecond=" + picksSecond[0] + ",positiveSecond=" + picksSecond[1]);
            ClearImpressions(visitorMain);
            SetRegistry(standFirst, standSecond);
        }

        private static void RunNullNoRngCase(string name, Pawn pawn, int seed)
        {
            ulong finalState;
            Job job = GiveWithSeed(pawn, seed, out finalState);
            Check(name + "_returns_null", job == null,
                "job=" + (job != null ? job.GetType().Name : "null"));
            Check(name + "_draws_no_rand", finalState == StateAfterValues(seed, 0),
                "seed=" + seed);
        }

        private static void TestGuardsAndUnreachableFallback()
        {
            ClearImpressions(visitorMain);
            int seed = fixedSeeds.Length > 0 ? fixedSeeds[0] : 12345;

            SetRegistry();
            RunNullNoRngCase("guard_no_stands", visitorMain, seed);

            SetRegistry(emptyStand);
            RunNullNoRngCase("guard_only_empty_stand", visitorMain, seed);

            // MEASFR_LivingDisplayStand has no CompForbiddable; in RimWorld 1.6, Thing.IsForbidden(Pawn)
            // evaluates AllowedArea restriction for buildings without CompForbiddable. Restrict visitorMain
            // to its own home cell so standFirst.IsForbidden(visitorMain) is genuinely true.
            SetRegistry(standFirst);
            Area prevArea = visitorMain.playerSettings != null ? visitorMain.playerSettings.AreaRestrictionInPawnCurrentMap : null;
            Area_Allowed testArea = null;
            try
            {
                if (map.areaManager != null && map.areaManager.TryMakeNewAllowed(out testArea) && testArea != null)
                {
                    testArea[visitorMain.Position] = true;
                    if (visitorMain.playerSettings != null)
                    {
                        visitorMain.playerSettings.AreaRestrictionInPawnCurrentMap = testArea;
                    }
                }

                bool actuallyForbidden = standFirst.IsForbidden(visitorMain);
                Check("guard_forbidden_fixture_really_forbidden", actuallyForbidden,
                    "stand=" + standFirst.thingIDNumber + ",isForbidden=" + B(actuallyForbidden));
                RunNullNoRngCase("guard_only_forbidden_stand", visitorMain, seed);
            }
            finally
            {
                if (visitorMain.playerSettings != null)
                {
                    visitorMain.playerSettings.AreaRestrictionInPawnCurrentMap = prevArea;
                }
                if (testArea != null)
                {
                    testArea.Delete();
                }
            }

            SetRegistry(outdoorStand);
            Room outdoorRoom = outdoorStand.GetRoom();
            Check("guard_outdoor_fixture_really_outdoors",
                outdoorRoom == null || outdoorRoom.PsychologicallyOutdoors,
                "room=" + RoomTag(outdoorRoom));
            RunNullNoRngCase("guard_only_outdoor_stand", visitorMain, seed);

            SetRegistry(standFirst, standSecond);
            RunNullNoRngCase("guard_minor_visitor", minorPawn, seed);
            RunNullNoRngCase("guard_null_visitor", null, seed);

            Check("guard_unreachable_stand_otherwise_legal_candidate",
                unreachableStand.HasDisplayedStatue
                && unreachableStand.GetRoom() != null
                && !unreachableStand.GetRoom().PsychologicallyOutdoors
                && !unreachableStand.IsForbidden(visitorMain),
                "stand=" + unreachableStand.thingIDNumber);
            Job directUnreachable = JobDriver_AdmireSealedPawn.TryCreateJob(visitorMain, unreachableStand);
            Check("guard_unreachable_has_no_watch_cell", directUnreachable == null,
                "job=" + (directUnreachable != null ? "unexpected" : "null"));

            // RimWorld 1.6 GenCollection.TryRandomElementByWeight short-circuits when Count == 1
            // without consuming Rand.Value (0 draws). Count >= 2 consumes 1 Rand.Value per draw.
            SetRegistry(unreachableStand);
            if (fallbackSeed >= 0)
            {
                ulong finalAllUnreachable;
                Job allUnreachable = GiveWithSeed(visitorMain, fallbackSeed, out finalAllUnreachable);
                Check("fallback_all_unreachable_returns_null_after_one_check",
                    allUnreachable == null
                    && finalAllUnreachable == StateAfterValues(fallbackSeed, 0),
                    "job=" + (allUnreachable != null ? "unexpected" : "null")
                    + ",drawsExpected=0(single_element_fastpath)");
            }

            if (fallbackSeed >= 0)
            {
                SetRegistry(unreachableStand, standFirst, standSecond);
                ulong finalTriple;
                Job triple = GiveWithSeed(visitorMain, fallbackSeed, out finalTriple);
                Building_AsfrDisplayStand tripleStand = SelectedStand(triple);
                Check("fallback_removes_unreachable_then_reselects_weighted_second",
                    ReferenceEquals(tripleStand, standSecond)
                    && triple != null && ReferenceEquals(TargetC(triple), pawnY)
                    && triple.targetB.Cell == JobDriver_AdmireSealedPawn.TryCreateJob(visitorMain, standSecond).targetB.Cell,
                    "seed=" + fallbackSeed
                    + ",selected=" + (tripleStand != null ? tripleStand.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                    + ",expected=" + standSecond.thingIDNumber);
                Check("fallback_triple_check_consumes_two_rand_values_only",
                    finalTriple == StateAfterValues(fallbackSeed, 2),
                    "seed=" + fallbackSeed);
                Info("B3_FALLBACK scenario=unreachable_first_of_three seed=" + fallbackSeed
                    + ",selectedStandId=" + (tripleStand != null ? tripleStand.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                    + ",selectedOriginalId=" + (triple != null && TargetC(triple) != null
                        ? TargetC(triple).thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                    + ",draws=2,unreachableId=" + unreachableStand.thingIDNumber
                    + ",expectedStandSecondId=" + standSecond.thingIDNumber);
            }

            if (fallbackSeed >= 0)
            {
                // Count=2 consumes 1 Rand.Value (picks unreachableStand, removes it); remaining Count=1
                // hits TryRandomElementByWeight single-element fast-path (0 Rand.Value) -> total 1 draw.
                SetRegistry(unreachableStand, standFirst);
                ulong finalPair;
                Job pair = GiveWithSeed(visitorMain, fallbackSeed, out finalPair);
                Check("fallback_one_reachable_remaining_is_selected",
                    pair != null && ReferenceEquals(SelectedStand(pair), standFirst)
                    && ReferenceEquals(TargetC(pair), pawnX)
                    && finalPair == StateAfterValues(fallbackSeed, 1),
                    "seed=" + fallbackSeed + ",drawsExpected=1(2_to_1_fastpath)");
            }

            SetRegistry(standFirst, standSecond);
        }

        // ==================== RUNTIME JOB TESTS ====================

        private static void BeginScenario(Scenario scenario)
        {
            activeScenario = scenario;
            scenarioActive = true;
            activePawn = null;
            activeJob = null;
            activeJobId = -1;
            selectedStatue = null;
            otherStatue = null;
            replacementStatue = null;
            expectedWatchCell = IntVec3.Invalid;
            assignedTick = Now();
            startedTick = 0;
            actionTick = 0;
            completedTick = 0;
            sawJobStarted = false;
            sawArrival = false;
            actionDone = false;
            completedObserved = false;
            unexpectedEnd = false;
            beforeSelectedAdmired = 0;
            beforeSelectedPending = 0;
            beforeOtherAdmired = 0;
            beforeOtherPending = 0;
            beforeReplacementAdmired = 0;
            beforeReplacementPending = 0;
            beforeVisitorSocial = string.Empty;
            beforeVisitorCore = string.Empty;
            beforeLegacySocial = string.Empty;
            beforeSelectionSocial = string.Empty;
            beforeSelectionCore = string.Empty;

            SetRegistry(standFirst, standSecond);
            ClearImpressions(visitorMain);
            ResetVisitor(visitorMain, visitorHome);

            if (scenario == Scenario.B2PositiveNormal)
            {
                if (visitorB2 == null || !visitorB2.Spawned || criticalPositiveSeed < 0)
                {
                    Check("b2_normal_fixture_ready", false, "visitorOrSeedMissing");
                    FinalizeScenario();
                    return;
                }

                ResetVisitor(visitorB2, visitorB2Home);
                beforeVisitorSocial = SocialFingerprint(visitorB2);
                beforeSelectionSocial = beforeVisitorSocial;
                beforeSelectionCore = CoreFingerprint(visitorB2);
                LogCandidateDetails("b2_real_handoff", visitorB2);

                ulong neutralFinal;
                Job neutralJob = GiveWithSeed(visitorMain, criticalPositiveSeed, out neutralFinal);
                Check("b2_neutral_same_input_selects_other_stand",
                    ReferenceEquals(SelectedStand(neutralJob), standSecond),
                    "seed=" + criticalPositiveSeed + ",u=" + F(FirstRandValue(criticalPositiveSeed)));

                ulong finalState;
                Job job = GiveWithSeed(visitorB2, criticalPositiveSeed, out finalState);
                Building_AsfrDisplayStand selected = SelectedStand(job);
                Check("b2_real_handoff_selects_positive_target",
                    ReferenceEquals(selected, standFirst)
                    && job != null && ReferenceEquals(TargetC(job), pawnX),
                    "selected=" + (selected != null ? selected.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                    + ",expected=" + standFirst.thingIDNumber);
                Check("b2_selection_consumes_one_rand_without_second_draw",
                    finalState == StateAfterValues(criticalPositiveSeed, 1),
                    "seed=" + criticalPositiveSeed);
                Check("b2_selection_does_not_mutate_visitor_memory_or_axes",
                    beforeSelectionSocial == SocialFingerprint(visitorB2)
                    && beforeSelectionCore == CoreFingerprint(visitorB2),
                    "socialSame=" + B(beforeSelectionSocial == SocialFingerprint(visitorB2))
                    + ",coreSame=" + B(beforeSelectionCore == CoreFingerprint(visitorB2)));
                if (job == null)
                {
                    FinalizeScenario();
                    return;
                }

                activePawn = visitorB2;
                selectedStatue = statueX;
                otherStatue = statueY;
                replacementStatue = null;
                expectedWatchCell = job.targetB.Cell;
                TakeSnapshots(visitorB2);
                StageBystanders(visitorB2);
                LogSelect("b2_real_positive", criticalPositiveSeed, job, selected, statueX, pawnX, 1);
                DispatchJob(visitorB2, job);
                return;
            }

            if (scenario == Scenario.DirectNormal || scenario == Scenario.DirectWithdraw)
            {
                Job job = JobDriver_AdmireSealedPawn.TryCreateJobForStatue(visitorMain, statueY);
                Check(scenario.ToString().ToLowerInvariant() + "_direct_job_created", job != null,
                    "statueId=" + statueY.thingIDNumber);
                if (job == null)
                {
                    FinalizeScenario();
                    return;
                }

                Check(scenario.ToString().ToLowerInvariant() + "_direct_target_and_identity_captured",
                    ReferenceEquals(job.targetA.Thing, statueY)
                    && ReferenceEquals(TargetC(job), pawnY),
                    "targetA=" + (job.targetA.Thing != null ? job.targetA.Thing.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null"));
                activePawn = visitorMain;
                selectedStatue = statueY;
                otherStatue = statueX;
                replacementStatue = null;
                expectedWatchCell = job.targetB.Cell;
                TakeSnapshots(visitorMain);
                StageBystanders(visitorMain);
                LogSelect(scenario.ToString().ToLowerInvariant(), -1, job, standSecond, statueY, pawnY, 0);
                DispatchJob(visitorMain, job);
                return;
            }

            if (scenario == Scenario.LegacySwap)
            {
                if (legacyStand == null || legacyPawn == null || !legacyStand.HasDisplayedSealedPawn)
                {
                    Check("legacyswap_fixture_ready", false, "missingLegacyDisplay");
                    FinalizeScenario();
                    return;
                }

                Job job = JobDriver_AdmireSealedPawn.TryCreateJob(visitorMain, legacyStand);
                Check("legacyswap_legacy_job_created", job != null,
                    "standId=" + legacyStand.thingIDNumber);
                if (job == null)
                {
                    FinalizeScenario();
                    return;
                }

                Check("legacyswap_legacy_identity_targetC_is_displayedpawn",
                    ReferenceEquals(TargetC(job), legacyPawn),
                    "targetCId=" + (TargetC(job) != null ? TargetC(job).thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null"));
                activePawn = visitorMain;
                selectedStatue = null;
                otherStatue = statueX;
                replacementStatue = statueZ;
                expectedWatchCell = job.targetB.Cell;
                TakeSnapshots(visitorMain);
                beforeLegacySocial = SocialFingerprint(legacyPawn);
                StageBystanders(visitorMain);
                LogSelect("legacy_displayedpawn", -1, job, legacyStand, null, legacyPawn, 0);
                DispatchJob(visitorMain, job);
                return;
            }

            // Cancel / Withdraw / SwapNew: force the first sorted stand via the same
            // recorded game RNG input (a neutral->negative critical seed has u < 0.5).
            int forceSeed = criticalNegativeSeed;
            ulong unusedFinal;
            Job selectedJob = GiveWithSeed(visitorMain, forceSeed, out unusedFinal);
            Building_AsfrDisplayStand chosenStand = SelectedStand(selectedJob);
            Check(scenario.ToString().ToLowerInvariant() + "_forced_selection_ready",
                selectedJob != null && ReferenceEquals(chosenStand, standFirst)
                && ReferenceEquals(TargetC(selectedJob), pawnX),
                "seed=" + forceSeed + ",stand=" + (chosenStand != null ? chosenStand.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null"));
            if (selectedJob == null)
            {
                FinalizeScenario();
                return;
            }

            activePawn = visitorMain;
            selectedStatue = statueX;
            otherStatue = statueY;
            replacementStatue = scenario == Scenario.SwapNew ? statueZ : null;
            expectedWatchCell = selectedJob.targetB.Cell;
            TakeSnapshots(visitorMain);
            StageBystanders(visitorMain);
            LogSelect(scenario.ToString().ToLowerInvariant(), forceSeed, selectedJob, chosenStand, statueX, pawnX, 1);
            DispatchJob(visitorMain, selectedJob);
        }

        private static void TakeSnapshots(Pawn visitor)
        {
            beforeVisitorSocial = SocialFingerprint(visitor);
            beforeVisitorCore = CoreFingerprint(visitor);
            beforeSelectedAdmired = CountAdmired(selectedStatue);
            beforeSelectedPending = PendingCount(selectedStatue);
            beforeOtherAdmired = CountAdmired(otherStatue);
            beforeOtherPending = PendingCount(otherStatue);
            beforeReplacementAdmired = CountAdmired(replacementStatue);
            beforeReplacementPending = PendingCount(replacementStatue);
        }

        private static void LogSelect(
            string scenario,
            int seed,
            Job job,
            Building_AsfrDisplayStand stand,
            Thing_AsfrLivingStatue statue,
            Pawn original,
            int draws)
        {
            Info("B3_SELECT scenario=" + scenario
                + " seed=" + seed
                + (seed >= 0 ? " u=" + F(FirstRandValue(seed)) : string.Empty)
                + " standId=" + (stand != null ? stand.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                + " exhibitId=" + (statue != null ? statue.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                + " originalId=" + (original != null ? original.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                + " jobId=" + (job != null ? job.loadID.ToString(CultureInfo.InvariantCulture) : "null")
                + " draws=" + draws
                + " watchCell=" + (job != null ? job.targetB.Cell.ToString() : "none"));
        }

        private static void DispatchJob(Pawn pawn, Job job)
        {
            activeJob = job;
            activeJobId = job != null ? job.loadID : -1;
            assignedTick = Now();
            bool took = job != null && pawn != null && pawn.jobs != null
                && pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            Check(activeScenario.ToString().ToLowerInvariant() + "_job_dispatched", took,
                "jobId=" + activeJobId + ",pawn=" + (pawn != null ? pawn.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null"));
            Info("B3_DISPATCH scenario=" + activeScenario
                + " pawnId=" + (pawn != null ? pawn.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                + " jobId=" + activeJobId + " tick=" + assignedTick + " took=" + B(took));
        }

        private static bool IsTrackedJobCurrent()
        {
            return activePawn != null
                && activeJob != null
                && activePawn.CurJob != null
                && activePawn.CurJob.loadID == activeJobId;
        }

        private static bool IsNormalScenario()
        {
            return activeScenario == Scenario.B2PositiveNormal
                || activeScenario == Scenario.DirectNormal;
        }

        private static void MonitorScenario()
        {
            int now = Now();
            bool current = IsTrackedJobCurrent();
            if (!sawJobStarted)
            {
                if (current)
                {
                    sawJobStarted = true;
                    startedTick = now;
                    actionTick = now + 5;
                    Info("B3_STARTED scenario=" + activeScenario
                        + " jobId=" + activeJobId + " tick=" + now
                        + " watchCell=" + (expectedWatchCell.IsValid ? expectedWatchCell.ToString() : "none"));
                }
                else if (now - assignedTick > 120)
                {
                    Check(activeScenario.ToString().ToLowerInvariant() + "_job_started", false,
                        "notStartedWithin120Ticks");
                    FinalizeScenario();
                    return;
                }
                else
                {
                    return;
                }
            }

            if (!sawArrival && current && activePawn.Position == expectedWatchCell)
            {
                sawArrival = true;
                Info("B3_VISIT scenario=" + activeScenario
                    + " jobId=" + activeJobId
                    + " visitorId=" + activePawn.thingIDNumber
                    + " cell=" + activePawn.Position
                    + " elapsedTicks=" + (now - startedTick));
            }

            if (!actionDone && actionTick > 0 && now >= actionTick)
            {
                actionDone = true;
                PerformMidJobAction();
            }

            if (IsNormalScenario())
            {
                int nowAdmired = CountAdmired(selectedStatue);
                if (!completedObserved && nowAdmired > beforeSelectedAdmired)
                {
                    completedObserved = true;
                    completedTick = now;
                    Info("B3_TERMINAL_FIRST_OBSERVED scenario=" + activeScenario
                        + " jobId=" + activeJobId + " tick=" + now
                        + " selectedAdmired=" + nowAdmired
                        + " pending=" + PendingCount(selectedStatue));
                }
                else if (!completedObserved && !current && now - startedTick > 5)
                {
                    unexpectedEnd = true;
                    completedObserved = true;
                    completedTick = now;
                    Info("B3_TERMINAL_FIRST_OBSERVED scenario=" + activeScenario
                        + " jobId=" + activeJobId + " tick=" + now
                        + " terminal=ended_without_admired_settlement");
                }

                if (completedObserved && now - completedTick >= SettleGraceTicks)
                {
                    FinalizeScenario();
                    return;
                }
            }
            else
            {
                if (actionDone && !current && !completedObserved)
                {
                    completedObserved = true;
                    completedTick = now;
                    Info("B3_TERMINAL_FIRST_OBSERVED scenario=" + activeScenario
                        + " jobId=" + activeJobId + " tick=" + now
                        + " terminal=ended_without_completion");
                }

                if (completedObserved && now - completedTick >= 5)
                {
                    FinalizeScenario();
                    return;
                }
            }

            if (now - startedTick > ScenarioTickTimeout)
            {
                Check(activeScenario.ToString().ToLowerInvariant() + "_tick_timeout", false,
                    "jobId=" + activeJobId + ",elapsed=" + (now - startedTick));
                FinalizeScenario();
            }
        }

        private static void PerformMidJobAction()
        {
            switch (activeScenario)
            {
                case Scenario.Cancel:
                    if (activePawn.jobs != null && activePawn.CurJob != null)
                    {
                        activePawn.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                    }
                    Info("B3_ACTION scenario=Cancel condition=InterruptForced jobId=" + activeJobId);
                    break;
                case Scenario.Withdraw:
                    standFirst.ReleaseDisplayedStatue();
                    Info("B3_ACTION scenario=Withdraw action=releaseDisplayedStatue jobId=" + activeJobId
                        + " originalStatueId=" + statueX.thingIDNumber);
                    break;
                case Scenario.SwapNew:
                    bool swapped = ReplaceStandExhibit(standFirst, statueX, statueZ, "b3-midjob-swap");
                    Info("B3_ACTION scenario=SwapNew action=replaceSameMaterial jobId=" + activeJobId
                        + " originalStatueId=" + statueX.thingIDNumber
                        + " replacementStatueId=" + statueZ.thingIDNumber
                        + " replaced=" + B(swapped));
                    Check("swapnew_midjob_replacement_placed", swapped, "stand=" + standFirst.thingIDNumber);
                    break;
                case Scenario.DirectWithdraw:
                    if (statueY != null && statueY.Spawned)
                    {
                        statueY.DeSpawn(DestroyMode.Vanish);
                    }
                    Info("B3_ACTION scenario=DirectWithdraw action=despawnTargetStatue jobId=" + activeJobId
                        + " statueId=" + statueY.thingIDNumber);
                    break;
                case Scenario.LegacySwap:
                    legacyStand.ReleaseDisplayedPawn();
                    if (legacyPawn != null && legacyPawn.Spawned)
                    {
                        legacyPawn.DeSpawn(DestroyMode.Vanish);
                    }
                    bool legacySwapped = PlaceStatueOnStand(statueZ, legacyStand, "b3-legacy-midjob-swap");
                    Info("B3_ACTION scenario=LegacySwap action=replaceDisplayedPawnWithStatue jobId=" + activeJobId
                        + " originalPawnId=" + legacyPawn.thingIDNumber
                        + " replacementStatueId=" + statueZ.thingIDNumber
                        + " replaced=" + B(legacySwapped));
                    Check("legacyswap_midjob_replacement_placed", legacySwapped,
                        "stand=" + legacyStand.thingIDNumber);
                    break;
                default:
                    break;
            }
        }

        private static void FinalizeScenario()
        {
            string tag = activeScenario.ToString().ToLowerInvariant();
            int selectedAdmiredDelta = CountAdmired(selectedStatue) - beforeSelectedAdmired;
            int selectedPendingDelta = PendingCount(selectedStatue) - beforeSelectedPending;
            int otherAdmiredDelta = CountAdmired(otherStatue) - beforeOtherAdmired;
            int otherPendingDelta = PendingCount(otherStatue) - beforeOtherPending;
            int replacementAdmiredDelta = CountAdmired(replacementStatue) - beforeReplacementAdmired;
            int replacementPendingDelta = PendingCount(replacementStatue) - beforeReplacementPending;
            bool visitorSocialSame = activePawn != null
                && beforeVisitorSocial == SocialFingerprint(activePawn);
            bool legacySocialSame = legacyPawn == null
                || string.IsNullOrEmpty(beforeLegacySocial)
                || beforeLegacySocial == SocialFingerprint(legacyPawn);

            Check(tag + "_job_started", sawJobStarted, "jobId=" + activeJobId);
            if (IsNormalScenario())
            {
                Check(tag + "_actual_visit_observed", sawArrival,
                    "watchCell=" + (expectedWatchCell.IsValid ? expectedWatchCell.ToString() : "none"));
                Check(tag + "_first_terminal_admired_delta_one",
                    completedObserved && !unexpectedEnd && selectedAdmiredDelta == 1,
                    "admiredDelta=" + selectedAdmiredDelta);
                Check(tag + "_silent_admire_pending_delta_zero",
                    selectedPendingDelta == 0,
                    "pendingDelta=" + selectedPendingDelta);
                Check(tag + "_other_or_replacement_statue_not_credited",
                    otherAdmiredDelta == 0 && otherPendingDelta == 0
                    && replacementAdmiredDelta == 0 && replacementPendingDelta == 0,
                    "otherAdmired=" + otherAdmiredDelta + ",otherPending=" + otherPendingDelta
                    + ",replacementAdmired=" + replacementAdmiredDelta
                    + ",replacementPending=" + replacementPendingDelta);
                Check(tag + "_visitor_records_unchanged", visitorSocialSame,
                    "socialSame=" + B(visitorSocialSame));
                Info("B3_TERMINAL scenario=" + activeScenario
                    + " jobId=" + activeJobId
                    + " status=completed"
                    + " selectedAdmiredDelta=" + selectedAdmiredDelta
                    + " selectedPendingDelta=" + selectedPendingDelta
                    + " otherAdmiredDelta=" + otherAdmiredDelta
                    + " otherPendingDelta=" + otherPendingDelta
                    + " replacementAdmiredDelta=" + replacementAdmiredDelta
                    + " replacementPendingDelta=" + replacementPendingDelta
                    + " visitorSocialSame=" + B(visitorSocialSame));
            }
            else
            {
                Check(tag + "_mid_job_action_done", actionDone, "jobId=" + activeJobId);
                Check(tag + "_job_ended_without_admired_settlement",
                    completedObserved && selectedAdmiredDelta == 0,
                    "admiredDelta=" + selectedAdmiredDelta
                    + ",current=" + B(IsTrackedJobCurrent()));
                Check(tag + "_original_and_replacement_not_credited",
                    otherAdmiredDelta == 0 && otherPendingDelta == 0
                    && replacementAdmiredDelta == 0 && replacementPendingDelta == 0
                    && selectedPendingDelta == 0,
                    "selectedAdmired=" + selectedAdmiredDelta + ",selectedPending=" + selectedPendingDelta
                    + ",otherAdmired=" + otherAdmiredDelta + ",otherPending=" + otherPendingDelta
                    + ",replacementAdmired=" + replacementAdmiredDelta
                    + ",replacementPending=" + replacementPendingDelta);
                Check(tag + "_visitor_records_unchanged", visitorSocialSame,
                    "socialSame=" + B(visitorSocialSame));
                if (activeScenario == Scenario.LegacySwap)
                {
                    Check(tag + "_legacy_owner_records_unchanged", legacySocialSame,
                        "socialSame=" + B(legacySocialSame));
                }
                Info("B3_TERMINAL scenario=" + activeScenario
                    + " jobId=" + activeJobId
                    + " status=safely_invalidated"
                    + " selectedAdmiredDelta=" + selectedAdmiredDelta
                    + " selectedPendingDelta=" + selectedPendingDelta
                    + " otherAdmiredDelta=" + otherAdmiredDelta
                    + " otherPendingDelta=" + otherPendingDelta
                    + " replacementAdmiredDelta=" + replacementAdmiredDelta
                    + " replacementPendingDelta=" + replacementPendingDelta
                    + " visitorSocialSame=" + B(visitorSocialSame)
                    + " legacySocialSame=" + B(legacySocialSame));
            }

            RestoreAfterScenario();
            scenarioActive = false;
            activeJob = null;
            activePawn = null;
            nextScenarioIndex++;
            nextScenarioTick = Now() + ScenarioCooldownTicks;
        }

        private static void RestoreAfterScenario()
        {
            string tag = activeScenario.ToString().ToLowerInvariant();
            try
            {
                if (activeScenario == Scenario.Withdraw)
                {
                    if (statueX != null && !statueX.Spawned)
                    {
                        PlaceStatueOnStand(statueX, standFirst, "b3-restore");
                    }
                    else
                    {
                        standFirst.BindDisplayedStatue(statueX, "b3-restore");
                    }
                    Check(tag + "_fixture_restored",
                        standFirst.HasDisplayedStatue && ReferenceEquals(standFirst.DisplayedStatue, statueX),
                        "stand=" + standFirst.thingIDNumber);
                }
                else if (activeScenario == Scenario.SwapNew)
                {
                    if (statueZ != null && statueZ.Spawned)
                    {
                        standFirst.ReleaseDisplayedStatue();
                        statueZ.DeSpawn(DestroyMode.Vanish);
                    }
                    bool restored;
                    if (statueX != null && statueX.Spawned)
                    {
                        standFirst.BindDisplayedStatue(statueX, "b3-restore");
                        restored = standFirst.HasDisplayedStatue
                            && ReferenceEquals(standFirst.DisplayedStatue, statueX);
                    }
                    else
                    {
                        restored = PlaceStatueOnStand(statueX, standFirst, "b3-restore");
                    }
                    Check(tag + "_fixture_restored", restored,
                        "stand=" + standFirst.thingIDNumber);
                }
                else if (activeScenario == Scenario.DirectWithdraw)
                {
                    bool restored;
                    if (statueY != null && statueY.Spawned)
                    {
                        standSecond.BindDisplayedStatue(statueY, "b3-restore");
                        restored = standSecond.HasDisplayedStatue
                            && ReferenceEquals(standSecond.DisplayedStatue, statueY);
                    }
                    else
                    {
                        restored = PlaceStatueOnStand(statueY, standSecond, "b3-restore");
                    }
                    Check(tag + "_fixture_restored", restored,
                        "stand=" + standSecond.thingIDNumber);
                }

                ClearImpressions(visitorMain);
                ResetVisitor(visitorMain, visitorHome);
                SetRegistry(standFirst, standSecond);
            }
            catch (Exception ex)
            {
                Check(tag + "_fixture_restore_exception", false,
                    ex.GetType().Name + ":" + ex.Message);
            }
        }
    }
}
