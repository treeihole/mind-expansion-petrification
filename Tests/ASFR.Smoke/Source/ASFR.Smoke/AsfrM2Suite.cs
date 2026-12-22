using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    public static class AsfrM2SuiteRunner
    {
        public const string Prefix = "[ASFR-M2Suite] ";
        public const string ReloadPrefix = "[ASFR-M2Reload] ";
        public const string SaveName = "ME_M2_Suite";
        public const string MarkerFileName = "ME_M2_Suite.marker";

        private const float OverallTimeoutSeconds = 420f;
        private const int SelectionTimeoutTicks = 600;
        private const int PawnCountNeeded = 3;
        private const int Sub4RecoveryTimeoutTicks = 22000;
        private const int Sub4SettleTimeoutTicks = 120;
        private const int PrepareWaitTicks = 2500;
        private const int PrepareTimeoutTicks = 6000;
        private const int ReloadWaitTicks = 30;
        private const int ReloadTickTimeoutTicks = 600;
        private const int ClearanceRadius = 6;
        private const float PreferredMovingFloor = 0.99f;
        private const float CapacityFloor = 0.85f;
        private const float HelperCapacityFloor = 0.90f;

        private static readonly IntVec3[] NearbyOffsets =
        {
            new IntVec3(1, 0, 0),
            new IntVec3(-1, 0, 0),
            new IntVec3(0, 0, 1),
            new IntVec3(0, 0, -1),
            new IntVec3(1, 0, 1),
            new IntVec3(-1, 0, 1),
            new IntVec3(1, 0, -1),
            new IntVec3(-1, 0, -1),
            new IntVec3(2, 0, 0),
            new IntVec3(-2, 0, 0),
            new IntVec3(0, 0, 2),
            new IntVec3(0, 0, -2)
        };

        private static readonly string[] ExpectedRenderNodes =
        {
            "AsfrRenderNode_Pedestal",
            "AsfrRenderNode_Body",
            "AsfrRenderNode_Head",
            "AsfrRenderNode_GlassesGlint"
        };

        private static readonly string[] MonologueScenarios =
        {
            AsfrSolidificationRules.ScenarioFirst,
            AsfrSolidificationRules.ScenarioRepeat,
            AsfrSolidificationRules.ScenarioSpread,
            AsfrSolidificationRules.ScenarioRestricted,
            AsfrSolidificationRules.ScenarioSealed,
            AsfrSolidificationRules.ScenarioTended,
            AsfrSolidificationRules.ScenarioReversing,
            AsfrSolidificationRules.ScenarioReleased
        };

        private static readonly MindExpansionTemperament[] Temperaments =
        {
            MindExpansionTemperament.StoicNeat,
            MindExpansionTemperament.IronWill,
            MindExpansionTemperament.Exhausted,
            MindExpansionTemperament.Default
        };

        public static bool Active;

        private static bool finished;
        private static Phase phase;
        private static float flowStartReal;
        private static int selectionDeadline;
        private static int selectionNextTick;
        private static bool selectionFirstDiagLogged;
        private static Map map;
        private static Pawn pawn0;
        private static Pawn pawn1;
        private static Pawn pawn2;
        private static Comp_MindExpansion comp0;
        private static float baseMoving;
        private static float baseManipulation;
        private static float baseTalking;
        private static float baseConsciousness;
        private static IntVec3 savedPawn0Pos;
        private static IntVec3 savedPawn1Pos;
        private static bool hasSavedPawnPositions;

        private static bool sealListenerArmed;
        private static Pawn sealTrackPawn;
        private static int sealTrackCount;
        private static int reloadSealCount;

        private static string currentSubCode = "(none)";
        private static string currentSubName = "(none)";
        private static bool currentSubOpen;
        private static bool currentSubFailed;
        private static bool currentSubSkipped;
        private static string currentSubReason = "(none)";
        private static int subPassCount;
        private static int subFailCount;
        private static int subSkipCount;

        private static FieldInfo lastTendTickField;
        private static FieldInfo recoveryEndTickField;
        private static FieldInfo floraNextTriggerField;

        private static Dictionary<ResearchProjectDef, float> sub1Progress;
        private static ResearchProjectDef[] sub1Watched;
        private static float[] sub1Old;
        private static bool[] sub1Had;

        private static Thing sub2Vial;
        private static Plant floraPlant;
        private static int floraId = -1;
        private static Pawn sub3Animal;

        private static int sub4WaitStartTick;
        private static int sub4SettleStartTick;
        private static int sub4ElapsedAtRemoval;
        private static bool sub4RemovedNaturally;

        private static int prepareStartTick;

        private static Pawn sub6Target;
        private static Comp_MindExpansion sub6Comp;

        private static ResearchProjectDef sub5Research;
        private static Dictionary<ResearchProjectDef, float> sub5ResearchDict;
        private static bool sub5ResearchHadValue;
        private static float sub5ResearchOldValue;

        private static bool sub10ToggleSubscribed;
        private static int sub10ToggleCount;
        private static bool sub10ToggleLastValue;

        private static bool reloadStarted;
        private static bool reloadCompleted;
        private static float reloadStartReal;
        private static int reloadStartTick;
        private static ReloadPhase reloadPhase;
        private static int reloadCheckFailures;

        private enum Phase
        {
            Select,
            RunSub1,
            RunSub2,
            RunSub3,
            Sub4Apply,
            Sub4WaitRecovery,
            Sub4Settle,
            RunSub5,
            RunSub6,
            RunSub7,
            RunSub9,
            RunSub10,
            PrepareSetup,
            PrepareWait,
            SaveAndFinish,
            Done
        }

        private enum ReloadPhase
        {
            Idle,
            WaitingTicks,
            Done
        }

        public static string SavePath
        {
            get { return GenFilePaths.FilePathForSavedGame(SaveName); }
        }

        public static void ArmReloadListener()
        {
            if (!sealListenerArmed)
            {
                MindExpansionEvents.OnSurfaceSealed += OnSurfaceSealed;
                sealListenerArmed = true;
            }

            reloadSealCount = 0;
        }

        private static void EnsureSealListener()
        {
            if (!sealListenerArmed)
            {
                MindExpansionEvents.OnSurfaceSealed += OnSurfaceSealed;
                sealListenerArmed = true;
            }
        }

        private static void OnSurfaceSealed(Pawn sealedPawn)
        {
            reloadSealCount++;
            if (sealedPawn != null && sealedPawn == sealTrackPawn)
            {
                sealTrackCount++;
            }
        }

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                if (!SmokeRunner.Enabled
                    || !SmokeRunner.M2ReloadEnabled
                    || !SmokeRunner.IsSandboxSavePathForVisual())
                {
                    return false;
                }

                string markerPath;
                if (!TryGetMarkerPath(out markerPath) || !File.Exists(markerPath))
                {
                    return false;
                }

                string savePath = SavePath;
                return !string.IsNullOrEmpty(savePath) && File.Exists(savePath);
            }
            catch
            {
                return false;
            }
        }

        public static void Begin()
        {
            if (Active)
            {
                return;
            }

            Active = true;
            finished = false;
            phase = Phase.Select;
            flowStartReal = Time.realtimeSinceStartup;
            selectionDeadline = 0;
            selectionNextTick = 0;
            selectionFirstDiagLogged = false;
            map = null;
            pawn0 = null;
            pawn1 = null;
            pawn2 = null;
            comp0 = null;
            baseMoving = 0f;
            baseManipulation = 0f;
            baseTalking = 0f;
            baseConsciousness = 0f;
            hasSavedPawnPositions = false;
            sealTrackPawn = null;
            sealTrackCount = 0;
            reloadSealCount = 0;
            currentSubCode = "(none)";
            currentSubName = "(none)";
            currentSubOpen = false;
            currentSubFailed = false;
            currentSubSkipped = false;
            currentSubReason = "(none)";
            subPassCount = 0;
            subFailCount = 0;
            subSkipCount = 0;
            sub1Progress = null;
            sub1Watched = null;
            sub1Old = null;
            sub1Had = null;
            sub2Vial = null;
            floraPlant = null;
            floraId = -1;
            sub3Animal = null;
            sub4WaitStartTick = 0;
            sub4SettleStartTick = 0;
            sub4ElapsedAtRemoval = -1;
            sub4RemovedNaturally = false;
            prepareStartTick = 0;
            sub6Target = null;
            sub6Comp = null;
            sub5Research = null;
            sub5ResearchDict = null;
            sub5ResearchHadValue = false;
            sub5ResearchOldValue = 0f;
            sub10ToggleSubscribed = false;
            sub10ToggleCount = 0;
            sub10ToggleLastValue = false;
            EnsureSealListener();
            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }

            Info("begin quicktest m2suite");
        }

        public static void Tick()
        {
            if (!Active || finished)
            {
                return;
            }

            try
            {
                TickManager tickManager = Find.TickManager;
                if (tickManager == null)
                {
                    return;
                }

                int now = tickManager.TicksGame;
                switch (phase)
                {
                    case Phase.Select:
                        TickSelect(now);
                        break;
                    case Phase.RunSub1:
                        RunSub1();
                        phase = Phase.RunSub2;
                        break;
                    case Phase.RunSub2:
                        RunSub2();
                        phase = Phase.RunSub3;
                        break;
                    case Phase.RunSub3:
                        RunSub3();
                        phase = Phase.Sub4Apply;
                        break;
                    case Phase.Sub4Apply:
                        if (RunSub4Apply(now))
                        {
                            phase = Phase.Sub4WaitRecovery;
                        }
                        else
                        {
                            phase = Phase.RunSub5;
                        }

                        break;
                    case Phase.Sub4WaitRecovery:
                        TickSub4WaitRecovery(now);
                        break;
                    case Phase.Sub4Settle:
                        TickSub4Settle(now);
                        break;
                    case Phase.RunSub5:
                        RunSub5();
                        phase = Phase.RunSub6;
                        break;
                    case Phase.RunSub6:
                        RunSub6();
                        phase = Phase.RunSub7;
                        break;
                    case Phase.RunSub7:
                        RunSub7();
                        phase = Phase.RunSub9;
                        break;
                    case Phase.RunSub9:
                        RunSub9();
                        phase = Phase.RunSub10;
                        break;
                    case Phase.RunSub10:
                        RunSub10();
                        phase = Phase.PrepareSetup;
                        break;
                    case Phase.PrepareSetup:
                        RunPrepareSetup(now);
                        break;
                    case Phase.PrepareWait:
                        TickPrepareWait(now);
                        break;
                    case Phase.SaveAndFinish:
                        RunSaveAndFinish();
                        phase = Phase.Done;
                        break;
                    case Phase.Done:
                        break;
                }
            }
            catch (Exception ex)
            {
                HandleException(ex);
            }
        }

        public static void Update()
        {
            if (!Active || finished)
            {
                return;
            }

            try
            {
                float nowReal = Time.realtimeSinceStartup;
                if (nowReal - flowStartReal > OverallTimeoutSeconds)
                {
                    FinishSuite(
                        "FAIL",
                        "overallTimeout exceeded " + F(OverallTimeoutSeconds) + "s phase=" + phase);
                    return;
                }

                TickManager tickManager = Find.TickManager;
                if (tickManager != null && tickManager.CurTimeSpeed != TimeSpeed.Ultrafast)
                {
                    tickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
                }
            }
            catch (Exception ex)
            {
                HandleException(ex);
            }
        }

        public static void OnLoadedGame()
        {
            if (reloadStarted)
            {
                return;
            }

            reloadStarted = true;
            reloadCompleted = false;
            reloadCheckFailures = 0;
            reloadPhase = ReloadPhase.WaitingTicks;
            reloadStartReal = Time.realtimeSinceStartup;
            reloadStartTick = Now();
            EnsureSealListener();
            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }

            InfoReload("loadedGame tick=" + reloadStartTick + " sealEventsBeforeVerify=" + reloadSealCount);
        }

        public static void TickReload()
        {
            if (!reloadStarted || reloadCompleted || reloadPhase != ReloadPhase.WaitingTicks)
            {
                return;
            }

            try
            {
                TickManager tickManager = Find.TickManager;
                if (tickManager == null)
                {
                    return;
                }

                if (tickManager.CurTimeSpeed != TimeSpeed.Normal)
                {
                    tickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                int elapsed = tickManager.TicksGame - reloadStartTick;
                if (elapsed < ReloadWaitTicks)
                {
                    return;
                }

                reloadPhase = ReloadPhase.Done;
                RunReloadVerify();
            }
            catch (Exception ex)
            {
                FailReload("exception " + ExText(ex));
            }
        }

        public static void UpdateReload()
        {
            if (!reloadStarted || reloadCompleted || reloadPhase != ReloadPhase.WaitingTicks)
            {
                return;
            }

            try
            {
                if (Time.realtimeSinceStartup - reloadStartReal > OverallTimeoutSeconds)
                {
                    FailReload("overallTimeout exceeded " + F(OverallTimeoutSeconds) + "s");
                    return;
                }

                TickManager tickManager = Find.TickManager;
                if (tickManager == null)
                {
                    return;
                }

                if (tickManager.CurTimeSpeed != TimeSpeed.Normal)
                {
                    tickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                int elapsed = tickManager.TicksGame - reloadStartTick;
                if (elapsed > ReloadTickTimeoutTicks)
                {
                    FailReload("tick timeout elapsed=" + elapsed);
                }
            }
            catch (Exception ex)
            {
                FailReload("update exception " + ExText(ex));
            }
        }

        private static void TickSelect(int now)
        {
            Map currentMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (currentMap == null)
            {
                return;
            }

            if (selectionDeadline <= 0)
            {
                selectionDeadline = now + SelectionTimeoutTicks;
            }

            if (now < selectionNextTick)
            {
                return;
            }

            selectionNextTick = now + 10;
            List<Pawn> found = FindEligibleColonists(currentMap);
            if (!selectionFirstDiagLogged)
            {
                selectionFirstDiagLogged = true;
                if (found.Count == 0)
                {
                    LogColonistDiagnostics(currentMap, "firstCheckZero");
                }
            }

            if (found.Count >= PawnCountNeeded && GetAsfrHistory(found[2]) == 0)
            {
                Info("helperSpawn spawned=0 existingEligible=" + found.Count
                    + " selected=" + found.Count);
                StartTests(currentMap, found);
                return;
            }

            if (now >= selectionDeadline)
            {
                int spawnedHelpers = 0;
                List<Pawn> selected = EnsureThreeEligibleAdults(
                    currentMap,
                    found,
                    out spawnedHelpers);
                if (selected != null && selected.Count >= PawnCountNeeded)
                {
                    Info("helperSpawn spawned=" + spawnedHelpers
                        + " existingEligible=" + found.Count
                        + " selected=" + selected.Count);
                    StartTests(currentMap, selected);
                    return;
                }

                LogColonistDiagnostics(currentMap, "ensureFailedFound=" + found.Count);
                FinishSuite("FAIL", "unable to obtain 3 healthy eligible adult colonists");
            }
        }

        private static List<Pawn> EnsureThreeEligibleAdults(
            Map currentMap,
            List<Pawn> found,
            out int spawnedHelpers)
        {
            spawnedHelpers = 0;
            List<Pawn> usable = new List<Pawn>();
            if (found != null)
            {
                for (int i = 0; i < found.Count; i++)
                {
                    Pawn candidate = found[i];
                    if (candidate != null && IsEligibleTestPawn(candidate))
                    {
                        usable.Add(candidate);
                    }
                }
            }

            List<Pawn> chosen = new List<Pawn>();
            if (usable.Count >= PawnCountNeeded)
            {
                chosen.Add(usable[0]);
                chosen.Add(usable[1]);
                Pawn freshThird = null;
                for (int i = 2; i < usable.Count; i++)
                {
                    Pawn candidate = usable[i];
                    if (GetAsfrHistory(candidate) == 0)
                    {
                        freshThird = candidate;
                        break;
                    }
                }

                if (freshThird != null)
                {
                    chosen.Add(freshThird);
                }
                else
                {
                    Pawn helper = GenerateCleanHelperPawn(currentMap, chosen[0].Position);
                    if (helper == null)
                    {
                        return null;
                    }

                    chosen.Add(helper);
                    spawnedHelpers++;
                }
            }
            else
            {
                for (int i = 0; i < usable.Count; i++)
                {
                    chosen.Add(usable[i]);
                }

                IntVec3 anchor = chosen.Count > 0
                    ? chosen[0].Position
                    : FindFallbackHelperAnchor(currentMap);
                if (chosen.Count == 0)
                {
                    Pawn firstHelper = GenerateCleanHelperPawn(currentMap, anchor);
                    if (firstHelper == null)
                    {
                        return null;
                    }

                    chosen.Add(firstHelper);
                    spawnedHelpers++;
                    anchor = firstHelper.Position;
                }

                while (chosen.Count < PawnCountNeeded)
                {
                    Pawn helper = GenerateCleanHelperPawn(currentMap, anchor);
                    if (helper == null)
                    {
                        return null;
                    }

                    chosen.Add(helper);
                    spawnedHelpers++;
                }
            }

            if (chosen.Count < PawnCountNeeded)
            {
                return null;
            }

            for (int i = 0; i < PawnCountNeeded; i++)
            {
                if (chosen[i] == null || !IsEligibleTestPawn(chosen[i]))
                {
                    return null;
                }
            }

            if (GetAsfrHistory(chosen[2]) != 0)
            {
                Info("helperSpawn invalid third pawn history=" + GetAsfrHistory(chosen[2]));
                return null;
            }

            return chosen;
        }

        private static IntVec3 FindFallbackHelperAnchor(Map currentMap)
        {
            if (currentMap == null)
            {
                return IntVec3.Invalid;
            }

            if (currentMap.mapPawns != null && currentMap.mapPawns.FreeColonistsSpawned != null)
            {
                IReadOnlyList<Pawn> colonists = currentMap.mapPawns.FreeColonistsSpawned;
                for (int i = 0; i < colonists.Count; i++)
                {
                    Pawn colonist = colonists[i];
                    if (colonist != null && colonist.Spawned)
                    {
                        return colonist.Position;
                    }
                }
            }

            return currentMap.Center;
        }

        private static Pawn GenerateCleanHelperPawn(Map currentMap, IntVec3 anchor)
        {
            if (currentMap == null)
            {
                return null;
            }

            for (int attempt = 0; attempt < 16; attempt++)
            {
                Pawn helper = null;
                try
                {
                    helper = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                        PawnKindDefOf.Colonist,
                        Faction.OfPlayer,
                        PawnGenerationContext.NonPlayer,
                        allowDowned: false,
                        canGeneratePawnRelations: false,
                        fixedBiologicalAge: 28f,
                        fixedChronologicalAge: 28f,
                        developmentalStages: DevelopmentalStage.Adult));
                }
                catch (Exception ex)
                {
                    Info("helperSpawn generate exception attempt=" + attempt + " " + ExText(ex));
                    helper = null;
                }

                if (helper == null)
                {
                    continue;
                }

                if (helper.Faction != Faction.OfPlayer)
                {
                    helper.SetFaction(Faction.OfPlayer);
                }

                IntVec3 cell = FindSpawnCellNear(anchor, currentMap);
                if (!cell.IsValid)
                {
                    if (!helper.Destroyed)
                    {
                        helper.Destroy(DestroyMode.Vanish);
                    }

                    Info("helperSpawn noSpawnCell attempt=" + attempt + " anchor=" + anchor);
                    return null;
                }

                GenSpawn.Spawn(helper, cell, currentMap);
                int cleaned = SanitizeHelperPawn(helper);
                if (IsHealthyHelperPawn(helper) && GetAsfrHistory(helper) == 0)
                {
                    Info("helperSpawn ok attempt=" + attempt
                        + " pawn=" + DescribePawn(helper)
                        + " cleaned=" + cleaned
                        + " moving=" + F(Level(helper, PawnCapacityDefOf.Moving))
                        + " manipulation=" + F(Level(helper, PawnCapacityDefOf.Manipulation))
                        + " talking=" + F(Level(helper, PawnCapacityDefOf.Talking))
                        + " consciousness=" + F(Level(helper, PawnCapacityDefOf.Consciousness)));
                    return helper;
                }

                Info("helperSpawn reject attempt=" + attempt
                    + " pawn=" + DescribePawn(helper)
                    + " cleaned=" + cleaned
                    + " eligible=" + IsEligibleTestPawn(helper)
                    + " moving=" + F(Level(helper, PawnCapacityDefOf.Moving))
                    + " manipulation=" + F(Level(helper, PawnCapacityDefOf.Manipulation))
                    + " talking=" + F(Level(helper, PawnCapacityDefOf.Talking))
                    + " consciousness=" + F(Level(helper, PawnCapacityDefOf.Consciousness)));
                if (!helper.Destroyed)
                {
                    helper.Destroy(DestroyMode.Vanish);
                }
            }

            return null;
        }

        private static bool IsHealthyHelperPawn(Pawn helper)
        {
            if (!IsEligibleTestPawn(helper))
            {
                return false;
            }

            return Level(helper, PawnCapacityDefOf.Moving) >= HelperCapacityFloor
                && Level(helper, PawnCapacityDefOf.Manipulation) >= HelperCapacityFloor
                && Level(helper, PawnCapacityDefOf.Talking) >= HelperCapacityFloor
                && Level(helper, PawnCapacityDefOf.Consciousness) >= HelperCapacityFloor;
        }

        private static int SanitizeHelperPawn(Pawn helper)
        {
            if (helper == null
                || helper.health == null
                || helper.health.hediffSet == null
                || !NeedsHelperSanitize(helper))
            {
                return 0;
            }

            List<Hediff> snapshot = new List<Hediff>(helper.health.hediffSet.hediffs);
            int removed = 0;
            for (int i = 0; i < snapshot.Count; i++)
            {
                Hediff hediff = snapshot[i];
                if (hediff == null || hediff.def == null || !hediff.def.isBad)
                {
                    continue;
                }

                if (hediff is Hediff_AsfrSolidification || hediff is IMindExpansionSymptom)
                {
                    continue;
                }

                helper.health.RemoveHediff(hediff);
                removed++;
            }

            if (removed > 0)
            {
                Info("helperSpawn cleanedBadHediffs pawn=" + DescribePawn(helper) + " removed=" + removed);
            }

            return removed;
        }

        private static bool NeedsHelperSanitize(Pawn helper)
        {
            if (helper == null
                || helper.health == null
                || helper.health.hediffSet == null
                || helper.health.capacities == null)
            {
                return true;
            }

            if (helper.Dead
                || helper.Downed
                || helper.InMentalState
                || !MindExpansionEligibility.IsEligibleAdult(helper)
                || !helper.health.capacities.CanBeAwake
                || helper.health.InPainShock)
            {
                return true;
            }

            if (Level(helper, PawnCapacityDefOf.Moving) < HelperCapacityFloor
                || Level(helper, PawnCapacityDefOf.Manipulation) < HelperCapacityFloor
                || Level(helper, PawnCapacityDefOf.Talking) < HelperCapacityFloor
                || Level(helper, PawnCapacityDefOf.Consciousness) < HelperCapacityFloor)
            {
                return true;
            }

            Comp_MindExpansion mind = helper.GetComp<Comp_MindExpansion>();
            return mind == null || mind.IsActionRestricted || mind.IsLucidObserver;
        }

        private static IntVec3 FindSpawnCellNear(IntVec3 anchor, Map mapArg)
        {
            if (mapArg == null)
            {
                return IntVec3.Invalid;
            }

            if (!anchor.IsValid)
            {
                anchor = mapArg.Center;
            }

            for (int radius = 1; radius <= 12; radius++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) != radius)
                        {
                            continue;
                        }

                        IntVec3 cell = new IntVec3(anchor.x + dx, 0, anchor.z + dz);
                        if (IsFreeSpawnCell(cell, mapArg))
                        {
                            return cell;
                        }
                    }
                }
            }

            return IntVec3.Invalid;
        }

        private static bool IsFreeSpawnCell(IntVec3 cell, Map mapArg)
        {
            if (!IsUsableCell(cell, mapArg))
            {
                return false;
            }

            IReadOnlyList<Pawn> pawns = mapArg.mapPawns != null
                ? mapArg.mapPawns.AllPawnsSpawned
                : null;
            if (pawns != null)
            {
                for (int i = 0; i < pawns.Count; i++)
                {
                    Pawn pawn = pawns[i];
                    if (pawn != null && pawn.Position == cell)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static int GetAsfrHistory(Pawn target)
        {
            if (target == null || target.records == null)
            {
                return 0;
            }

            RecordDef history = DefDatabase<RecordDef>.GetNamedSilentFail(
                AsfrSolidificationRules.HistoryRecordDefName);
            if (history == null)
            {
                return 0;
            }

            int value = target.records.GetAsInt(history);
            return value < 0 ? 0 : value;
        }

        private static void StartTests(Map currentMap, List<Pawn> found)
        {
            map = currentMap;
            pawn0 = found.Count > 0 ? found[0] : null;
            pawn1 = found.Count > 1 ? found[1] : null;
            pawn2 = found.Count > 2 ? found[2] : null;
            comp0 = pawn0 != null ? pawn0.GetComp<Comp_MindExpansion>() : null;
            if (pawn0 != null)
            {
                baseMoving = Level(pawn0, PawnCapacityDefOf.Moving);
                baseManipulation = Level(pawn0, PawnCapacityDefOf.Manipulation);
                baseTalking = Level(pawn0, PawnCapacityDefOf.Talking);
                baseConsciousness = Level(pawn0, PawnCapacityDefOf.Consciousness);
            }

            Info("selected pawn0=" + DescribePawn(pawn0)
                + " pawn1=" + DescribePawn(pawn1)
                + " pawn2=" + DescribePawn(pawn2)
                + " base moving=" + F(baseMoving)
                + " manipulation=" + F(baseManipulation)
                + " talking=" + F(baseTalking)
                + " consciousness=" + F(baseConsciousness));
            phase = Phase.RunSub1;
        }

        private static List<Pawn> FindEligibleColonists(Map currentMap)
        {
            List<Pawn> preferred = new List<Pawn>();
            List<Pawn> fallback = new List<Pawn>();
            if (currentMap == null || currentMap.mapPawns == null)
            {
                return preferred;
            }

            foreach (Pawn candidate in currentMap.mapPawns.FreeColonistsSpawned)
            {
                if (!IsEligibleTestPawn(candidate))
                {
                    continue;
                }

                if (Level(candidate, PawnCapacityDefOf.Moving) >= PreferredMovingFloor)
                {
                    preferred.Add(candidate);
                }
                else
                {
                    fallback.Add(candidate);
                }
            }

            preferred.AddRange(fallback);
            return preferred;
        }

        private static void LogColonistDiagnostics(Map currentMap, string context)
        {
            try
            {
                if (currentMap == null || currentMap.mapPawns == null)
                {
                    Info("diag " + context + " colonists=0");
                    return;
                }

                IReadOnlyList<Pawn> colonists = currentMap.mapPawns.FreeColonistsSpawned;
                if (colonists == null)
                {
                    Info("diag " + context + " colonists=0");
                    return;
                }

                Info("diag " + context + " colonists=" + colonists.Count);
                for (int i = 0; i < colonists.Count; i++)
                {
                    Pawn p = colonists[i];
                    if (p == null)
                    {
                        Info("diag " + context + " name=(null)");
                        continue;
                    }

                    bool adult = MindExpansionEligibility.IsEligibleAdult(p);
                    bool eligible = IsEligibleTestPawn(p);
                    int hediffCount = p.health != null
                        && p.health.hediffSet != null
                        && p.health.hediffSet.hediffs != null
                        ? p.health.hediffSet.hediffs.Count
                        : -1;
                    Info("diag " + context
                        + " name=" + p.LabelShort + "#" + p.thingIDNumber
                        + " adult=" + adult
                        + " eligible=" + eligible
                        + " downed=" + p.Downed
                        + " moving=" + F(Level(p, PawnCapacityDefOf.Moving))
                        + " manipulation=" + F(Level(p, PawnCapacityDefOf.Manipulation))
                        + " talking=" + F(Level(p, PawnCapacityDefOf.Talking))
                        + " consciousness=" + F(Level(p, PawnCapacityDefOf.Consciousness))
                        + " hediffCount=" + hediffCount);
                }
            }
            catch (Exception ex)
            {
                Info("diag " + context + " error=" + ExText(ex));
            }
        }

        private static bool IsEligibleTestPawn(Pawn candidate)
        {
            if (candidate == null || !candidate.IsColonist)
            {
                return false;
            }

            if (!MindExpansionEligibility.IsEligibleAdult(candidate))
            {
                return false;
            }

            if (candidate.Dead || candidate.Downed || candidate.InMentalState)
            {
                return false;
            }

            if (candidate.health == null
                || candidate.health.hediffSet == null
                || candidate.health.capacities == null
                || !candidate.health.capacities.CanBeAwake)
            {
                return false;
            }

            if (candidate.health.InPainShock
                || candidate.health.capacities.GetLevel(PawnCapacityDefOf.Moving) < CapacityFloor
                || candidate.health.capacities.GetLevel(PawnCapacityDefOf.Manipulation) < CapacityFloor
                || candidate.health.capacities.GetLevel(PawnCapacityDefOf.Talking) < CapacityFloor
                || candidate.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness) < CapacityFloor)
            {
                return false;
            }

            List<Hediff> hediffs = candidate.health.hediffSet.hediffs;
            if (hediffs != null)
            {
                for (int i = 0; i < hediffs.Count; i++)
                {
                    if (hediffs[i] is IMindExpansionSymptom)
                    {
                        return false;
                    }
                }
            }

            Comp_MindExpansion mind = candidate.GetComp<Comp_MindExpansion>();
            return mind != null && !mind.IsActionRestricted && !mind.IsLucidObserver;
        }

        private static void RunSub1()
        {
            BeginSub("SUB1", "Sub1_ResearchOrPrereq");
            try
            {
                Sub1Core();
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
            }
            finally
            {
                Sub1Restore();
            }

            EndSub();
        }

        private static void Sub1Core()
        {
            ResearchManager manager = Find.ResearchManager;
            if (!SubCheck("researchManager exists", manager != null))
            {
                return;
            }

            FieldInfo progressField = typeof(ResearchManager).GetField(
                "progress",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (!SubCheck("progress dictionary field exists", progressField != null))
            {
                return;
            }

            Dictionary<ResearchProjectDef, float> dict = progressField.GetValue(manager)
                as Dictionary<ResearchProjectDef, float>;
            if (dict == null)
            {
                dict = new Dictionary<ResearchProjectDef, float>();
                progressField.SetValue(manager, dict);
                Info("sub1 progress dictionary was null; created empty dictionary");
            }

            ResearchProjectDef asfr = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ResearchDefName);
            ResearchProjectDef fab = DefDatabase<ResearchProjectDef>.GetNamedSilentFail("Fabrication");
            ResearchProjectDef drug = DefDatabase<ResearchProjectDef>.GetNamedSilentFail("DrugProduction");
            if (!SubCheck("asfr research def exists", asfr != null)
                || !SubCheck("Fabrication def exists", fab != null)
                || !SubCheck("DrugProduction def exists", drug != null))
            {
                return;
            }

            sub1Progress = dict;
            sub1Watched = new[] { asfr, fab, drug };
            sub1Old = new float[sub1Watched.Length];
            sub1Had = new bool[sub1Watched.Length];
            for (int i = 0; i < sub1Watched.Length; i++)
            {
                float value;
                bool had = dict.TryGetValue(sub1Watched[i], out value);
                sub1Had[i] = had;
                sub1Old[i] = had ? value : 0f;
            }

            SubCheck(
                "requiredResearchBuilding HiTechResearchBench",
                asfr.requiredResearchBuilding != null
                    && asfr.requiredResearchBuilding.defName == "HiTechResearchBench");
            dict[fab] = 0f;
            dict[drug] = 0f;
            SubCheck("both prerequisites cleared", !asfr.PrerequisitesCompleted);
            dict[drug] = drug.Cost;
            SubCheck("DrugProduction finished", drug.IsFinished);
            SubCheck("Fabrication still unfinished", !fab.IsFinished);
            SubCheck("prerequisites OR DrugProduction only", asfr.PrerequisitesCompleted);
            dict[drug] = 0f;
            dict[fab] = fab.Cost;
            SubCheck("Fabrication finished", fab.IsFinished);
            SubCheck("DrugProduction still unfinished", !drug.IsFinished);
            SubCheck("prerequisites OR Fabrication only", asfr.PrerequisitesCompleted);
            Info("sub1 costs asfr=" + F(asfr.Cost)
                + " fabrication=" + F(fab.Cost)
                + " drugProduction=" + F(drug.Cost));
        }

        private static void Sub1Restore()
        {
            if (sub1Progress != null
                && sub1Watched != null
                && sub1Old != null
                && sub1Had != null)
            {
                for (int i = 0; i < sub1Watched.Length; i++)
                {
                    ResearchProjectDef def = sub1Watched[i];
                    if (def == null)
                    {
                        continue;
                    }

                    if (sub1Had[i])
                    {
                        sub1Progress[def] = sub1Old[i];
                    }
                    else
                    {
                        sub1Progress.Remove(def);
                    }
                }

                Info("sub1 researchProgressRestored");
            }

            sub1Progress = null;
            sub1Watched = null;
            sub1Old = null;
            sub1Had = null;
        }

        private static void RunSub2()
        {
            BeginSub("SUB2", "Sub2_CatalystEntry");
            try
            {
                if (pawn0 == null)
                {
                    SubSkip("pawn0 missing");
                }
                else
                {
                    Sub2Core();
                }
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
            }
            finally
            {
                Sub2Cleanup();
            }

            EndSub();
        }

        private static void Sub2Core()
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.CatalystItemDefName);
            if (!SubCheck("catalyst def exists", def != null && def.ingestible != null))
            {
                return;
            }

            string command = def.ingestible.ingestCommandString ?? string.Empty;
            string report = def.ingestible.ingestReportString ?? string.Empty;
            string lang = ActiveLanguageFolder();
            Info("sub2 lang=" + lang
                + " ingestCommand=\"" + command + "\""
                + " ingestReport=\"" + report + "\"");
            SubCheck("ingestCommandString non-empty", !string.IsNullOrEmpty(command));
            SubCheck("ingestCommandString has {0}", command.IndexOf("{0}", StringComparison.Ordinal) >= 0);
            SubCheck("ingestReportString non-empty", !string.IsNullOrEmpty(report));
            SubCheck("ingestReportString has {0}", report.IndexOf("{0}", StringComparison.Ordinal) >= 0);
            if (IsChineseLanguage())
            {
                SubCheck(
                    "Chinese ingestCommand not Use prefix",
                    !command.StartsWith("Use ", StringComparison.OrdinalIgnoreCase)
                        && !command.StartsWith("Using ", StringComparison.OrdinalIgnoreCase));
                SubCheck(
                    "Chinese ingestReport not Use prefix",
                    !report.StartsWith("Use ", StringComparison.OrdinalIgnoreCase)
                        && !report.StartsWith("Using ", StringComparison.OrdinalIgnoreCase));
            }

            SubCheck(
                "WillEat false",
                !FoodUtility.WillEat(pawn0, def, pawn0, true, false));
            Map pawnMap = pawn0.Map;
            if (!SubCheck("pawn map available", pawnMap != null && pawn0.Spawned))
            {
                return;
            }

            IntVec3 cell = FindNearbyStandableCell(pawn0.Position, pawnMap);
            if (!SubCheck("vial spawn cell", cell.IsValid))
            {
                return;
            }

            sub2Vial = ThingMaker.MakeThing(def, null);
            GenSpawn.Spawn(sub2Vial, cell, pawnMap);
            Info("sub2 vial spawned id=" + sub2Vial.thingIDNumber + " cell=" + cell);
            if (pawn0.jobs == null)
            {
                SubFail("pawn jobs unavailable");
                return;
            }

            if (pawn0.CurJobDef == JobDefOf.Ingest)
            {
                pawn0.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            }

            Job nonForced = JobMaker.MakeJob(JobDefOf.Ingest, sub2Vial);
            nonForced.playerForced = false;
            pawn0.jobs.StartJob(nonForced, JobCondition.InterruptForced);
            SubCheck("non-playerForced ingest rejected", pawn0.CurJobDef != JobDefOf.Ingest);
            if (!SubCheck(
                "outcomeDoers present",
                def.ingestible.outcomeDoers != null && def.ingestible.outcomeDoers.Count > 0))
            {
                return;
            }

            InvokeCatalystOutcome(def, pawn0, sub2Vial);
            Hediff_AsfrSolidification h;
            bool got = AsfrApi.TryGet(pawn0, out h) && h != null;
            if (!SubCheck("catalyst outcome created hediff", got))
            {
                return;
            }

            SubCheck(
                "catalyst severity near 0.15",
                Near(h.Severity, AsfrSolidificationRules.CatalystSeverity, 0.02f));
            SubCheck(
                "catalyst source key",
                string.Equals(h.SourceKey, AsfrSolidificationRules.SourceCatalystKey, StringComparison.Ordinal));
            Job forced = JobMaker.MakeJob(JobDefOf.Ingest, sub2Vial);
            forced.playerForced = true;
            pawn0.jobs.StartJob(forced, JobCondition.InterruptForced);
            SubCheck("playerForced ingest rejected when affected", pawn0.CurJobDef != JobDefOf.Ingest);
            InvokeCatalystOutcome(def, pawn0, sub2Vial);
            Hediff_AsfrSolidification h2;
            bool still = AsfrApi.TryGet(pawn0, out h2) && h2 != null;
            if (!SubCheck("second catalyst keeps hediff", still))
            {
                return;
            }

            SubCheck(
                "second catalyst does not stack",
                Near(h2.Severity, AsfrSolidificationRules.CatalystSeverity, 0.02f));
            SubCheck(
                "second catalyst keeps source",
                string.Equals(h2.SourceKey, AsfrSolidificationRules.SourceCatalystKey, StringComparison.Ordinal));
            Info("sub2 severity=" + F(h2.Severity) + " source=" + h2.SourceKey);
        }

        private static void InvokeCatalystOutcome(ThingDef def, Pawn target, Thing ingested)
        {
            if (def == null
                || target == null
                || def.ingestible == null
                || def.ingestible.outcomeDoers == null)
            {
                return;
            }

            for (int i = 0; i < def.ingestible.outcomeDoers.Count; i++)
            {
                IngestionOutcomeDoer doer = def.ingestible.outcomeDoers[i];
                if (doer != null)
                {
                    doer.DoIngestionOutcome(target, ingested, 1);
                }
            }
        }

        private static void Sub2Cleanup()
        {
            RemoveHediffIfPresent(pawn0, "sub2");
            if (sub2Vial != null)
            {
                if (!sub2Vial.Destroyed)
                {
                    sub2Vial.Destroy(DestroyMode.Vanish);
                }

                sub2Vial = null;
            }
        }

        private static void RunSub3()
        {
            BeginSub("SUB3", "Sub3_PetrifyingFlora");
            try
            {
                if (pawn0 == null)
                {
                    SubSkip("pawn0 missing");
                }
                else
                {
                    Sub3Core();
                }
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
            }
            finally
            {
                Sub3Cleanup();
            }

            EndSub();
        }

        private static void Sub3Core()
        {
            if (!SubCheck("pawn0 spawned on map", pawn0 != null && pawn0.Spawned && map != null))
            {
                return;
            }

            if (!SubCheck("flora reflection field", EnsureFloraField()))
            {
                return;
            }

            IntVec3 center;
            if (!SubCheck("clear 6-cell center", TryFindFloraCenter(map, pawn0, pawn1, out center)))
            {
                return;
            }

            ThingDef floraDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.FloraDefName);
            if (!SubCheck("flora def exists", floraDef != null))
            {
                return;
            }

            savedPawn0Pos = pawn0.Position;
            if (pawn1 != null)
            {
                savedPawn1Pos = pawn1.Position;
            }

            hasSavedPawnPositions = true;
            IntVec3 nearCell = center + IntVec3.South;
            IntVec3 farCellA = new IntVec3(center.x + 5, 0, center.z);
            IntVec3 farCellB = new IntVec3(center.x, 0, center.z + 5);
            IntVec3 nearCellB = center + IntVec3.West;
            if (!SubCheck(
                "required cells standable",
                IsUsableCell(nearCell, map)
                    && IsUsableCell(farCellA, map)
                    && IsUsableCell(farCellB, map)
                    && IsUsableCell(nearCellB, map)))
            {
                return;
            }

            if (!SubCheck("teleport pawn0 near", TeleportPawn(pawn0, nearCell, map)))
            {
                return;
            }

            if (pawn1 != null)
            {
                TeleportPawn(pawn1, farCellB, map);
            }

            Thing madePlant = ThingMaker.MakeThing(floraDef, null);
            floraPlant = madePlant as Plant;
            if (!SubCheck("flora is Plant", floraPlant != null))
            {
                if (madePlant != null && !madePlant.Destroyed)
                {
                    madePlant.Destroy(DestroyMode.Vanish);
                }

                return;
            }

            GenSpawn.Spawn(floraPlant, center, map);
            floraId = floraPlant.thingIDNumber;
            Comp_AsfrPetrifyingFlora floraComp = floraPlant.GetComp<Comp_AsfrPetrifyingFlora>();
            if (!SubCheck("flora comp present", floraComp != null))
            {
                return;
            }

            Info("sub3 flora spawned id=" + floraId
                + " center=" + center
                + " growth=" + F(floraPlant.Growth));

            floraPlant.Growth = 0.30f;
            TeleportPawn(pawn0, nearCell, map);
            floraComp.CompTickLong();
            Hediff_AsfrSolidification tmp;
            bool aHas = AsfrApi.TryGet(pawn0, out tmp);
            string inspectGrowing = floraComp.CompInspectStringExtra() ?? string.Empty;
            SubCheck("3a growth<50% no solidification", !aHas);
            SubCheck("3a inspect contains 50%", inspectGrowing.IndexOf("50%", StringComparison.Ordinal) >= 0);
            Info("sub3 3a growth=0.30 hediff=" + aHas
                + " nextTriggerTick=" + GetFloraNextTriggerTick(floraComp)
                + " inspect=" + inspectGrowing);

            floraPlant.Growth = 0.65f;
            TeleportPawn(pawn0, farCellA, map);
            floraComp.CompTickLong();
            bool bHas = AsfrApi.TryGet(pawn0, out tmp);
            SubCheck("3b out of 3.5 radius no solidification", !bHas);
            Info("sub3 3b growth=0.65 dist=" + pawn0.Position.DistanceTo(center)
                + " hediff=" + bHas
                + " nextTriggerTick=" + GetFloraNextTriggerTick(floraComp));

            sub3Animal = SpawnTemporaryAnimal(map, center + IntVec3.North);
            if (sub3Animal == null)
            {
                SubGap("3c animal spawn unavailable");
            }
            else
            {
                floraComp.CompTickLong();
                HediffDef solidDef = DefDatabase<HediffDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.HediffDefName);
                bool animalHas = solidDef != null
                    && sub3Animal.health != null
                    && sub3Animal.health.hediffSet != null
                    && sub3Animal.health.hediffSet.HasHediff(solidDef, false);
                int ntt3c = GetFloraNextTriggerTick(floraComp);
                SubCheck("3c animal no MEASFR_Solidification", !animalHas);
                SubCheck("3c flora not cooled down", ntt3c == 0);
                Info("sub3 3c animal=" + sub3Animal.LabelShort
                    + " hediff=" + animalHas
                    + " nextTriggerTick=" + ntt3c);
                if (!sub3Animal.Destroyed)
                {
                    sub3Animal.Destroy(DestroyMode.Vanish);
                }

                sub3Animal = null;
            }

            bool applied3d = AsfrApi.Apply(
                pawn0,
                AsfrSolidificationRules.DefaultMaterialDefName,
                0.25f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            if (!SubCheck("3d apply 0.25 Marble", applied3d))
            {
                return;
            }

            TeleportPawn(pawn0, nearCell, map);
            floraComp.CompTickLong();
            Hediff_AsfrSolidification h25;
            bool has25 = AsfrApi.TryGet(pawn0, out h25) && h25 != null;
            SubCheck("3d already-solidified hediff present", has25);
            if (has25)
            {
                SubCheck("3d already-solidified severity stays 0.25", Near(h25.Severity, 0.25f, 0.02f));
            }

            int ntt3d = GetFloraNextTriggerTick(floraComp);
            int now3d = Now();
            SubCheck("3d flora still armed (not cooled)", ntt3d <= now3d);
            bool removed3d = AsfrApi.Remove(pawn0);
            SubCheck("3d remove solidification", removed3d);
            Hediff_AsfrSolidification absent3d;
            SubCheck("3d solidification removed", !AsfrApi.TryGet(pawn0, out absent3d));
            Info("sub3 3d severity=" + (has25 ? F(h25.Severity) : "(none)")
                + " nextTriggerTick=" + ntt3d
                + " now=" + now3d);

            TeleportPawn(pawn0, nearCell, map);
            string armedInspect = floraComp.CompInspectStringExtra() ?? string.Empty;
            int nowBeforeTrigger = Now();
            floraComp.CompTickLong();
            Hediff_AsfrSolidification hFlora;
            bool triggered = AsfrApi.TryGet(pawn0, out hFlora) && hFlora != null;
            SubCheck("3e valid trigger creates hediff", triggered);
            if (triggered)
            {
                SubCheck(
                    "3e severity in [0.095,0.205]",
                    hFlora.Severity >= 0.095f && hFlora.Severity <= 0.205f);
                SubCheck(
                    "3e source key flora",
                    string.Equals(hFlora.SourceKey, AsfrSolidificationRules.SourceFloraKey, StringComparison.Ordinal));
                Info("sub3 3e severity=" + F(hFlora.Severity)
                    + " source=" + hFlora.SourceKey
                    + " material=" + hFlora.MaterialDefName);
            }

            int nttAfterTrigger = GetFloraNextTriggerTick(floraComp);
            SubCheck(
                "3e cooldown >= now+180000",
                nttAfterTrigger >= nowBeforeTrigger + AsfrSolidificationRules.FloraCooldownTicks);
            string cooldownInspect = floraComp.CompInspectStringExtra() ?? string.Empty;
            SubCheck(
                "3e inspect string changed from armed",
                !string.Equals(cooldownInspect, armedInspect, StringComparison.Ordinal));
            SubCheck("3e inspect string non-empty", !string.IsNullOrEmpty(cooldownInspect));
            Info("sub3 3e armedInspect=" + armedInspect
                + " cooldownInspect=" + cooldownInspect
                + " nextTriggerTick=" + nttAfterTrigger
                + " now=" + nowBeforeTrigger);

            if (pawn1 == null)
            {
                SubGap("3f pawn1 missing");
            }
            else
            {
                TeleportPawn(pawn1, nearCellB, map);
                floraComp.CompTickLong();
                Hediff_AsfrSolidification h1;
                bool fHas = AsfrApi.TryGet(pawn1, out h1);
                SubCheck("3f cooldown blocks pawn1", !fHas);
                Info("sub3 3f pawn1=" + pawn1.LabelShort + " hediff=" + fHas);
            }

            Info("sub3 kept flora id=" + floraId
                + " nextTriggerTick=" + GetFloraNextTriggerTick(floraComp));
        }

        private static bool TryFindFloraCenter(Map mapArg, Pawn a, Pawn b, out IntVec3 center)
        {
            center = IntVec3.Invalid;
            if (mapArg == null)
            {
                return false;
            }

            for (int pass = 0; pass < 2; pass++)
            {
                bool requireFertile = pass == 0;
                IntVec3 mapCenter = mapArg.Center;
                int maxRadius = Mathf.Max(mapArg.Size.x, mapArg.Size.z);
                for (int r = 0; r <= maxRadius; r++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        for (int dz = -r; dz <= r; dz++)
                        {
                            if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) != r)
                            {
                                continue;
                            }

                            IntVec3 c = new IntVec3(mapCenter.x + dx, 0, mapCenter.z + dz);
                            if (!c.InBounds(mapArg))
                            {
                                continue;
                            }

                            if (!IsClearFloraCenter(c, mapArg, a, b, requireFertile))
                            {
                                continue;
                            }

                            center = c;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool IsClearFloraCenter(
            IntVec3 c,
            Map mapArg,
            Pawn a,
            Pawn b,
            bool requireFertile)
        {
            if (!c.InBounds(mapArg) || !c.Standable(mapArg))
            {
                return false;
            }

            if (c.GetEdifice(mapArg) != null)
            {
                return false;
            }

            if (requireFertile)
            {
                TerrainDef terrain = mapArg.terrainGrid != null
                    ? mapArg.terrainGrid.TerrainAt(c)
                    : null;
                if (terrain == null || terrain.fertility <= 0f)
                {
                    return false;
                }
            }

            for (int dx = -ClearanceRadius; dx <= ClearanceRadius; dx++)
            {
                for (int dz = -ClearanceRadius; dz <= ClearanceRadius; dz++)
                {
                    IntVec3 n = new IntVec3(c.x + dx, 0, c.z + dz);
                    if (!n.InBounds(mapArg) || !n.Standable(mapArg) || n.GetEdifice(mapArg) != null)
                    {
                        return false;
                    }
                }
            }

            IReadOnlyList<Pawn> pawns = mapArg.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p == null || p == a || p == b || p.Dead)
                {
                    continue;
                }

                if (p.IsColonist && p.Position.DistanceTo(c) <= 4.5f)
                {
                    return false;
                }

                if (MindExpansionEligibility.IsEligibleAdult(p) && p.Position.DistanceTo(c) <= 4.5f)
                {
                    return false;
                }
            }

            return true;
        }

        private static Pawn SpawnTemporaryAnimal(Map mapArg, IntVec3 cell)
        {
            if (mapArg == null || !IsUsableCell(cell, mapArg))
            {
                return null;
            }

            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Rat");
            if (!IsAnimalKind(kind))
            {
                kind = null;
                List<PawnKindDef> kinds = DefDatabase<PawnKindDef>.AllDefsListForReading;
                if (kinds != null)
                {
                    for (int i = 0; i < kinds.Count; i++)
                    {
                        if (IsAnimalKind(kinds[i]))
                        {
                            kind = kinds[i];
                            break;
                        }
                    }
                }
            }

            if (kind == null)
            {
                return null;
            }

            try
            {
                Pawn animal = PawnGenerator.GeneratePawn(kind, null);
                if (animal == null)
                {
                    return null;
                }

                GenSpawn.Spawn(animal, cell, mapArg);
                return animal;
            }
            catch (Exception ex)
            {
                Info("sub3 animal spawn failed " + ExText(ex));
                return null;
            }
        }

        private static bool IsAnimalKind(PawnKindDef kind)
        {
            return kind != null
                && kind.race != null
                && kind.race.race != null
                && kind.race.race.Animal
                && !kind.race.race.Humanlike;
        }

        private static void Sub3Cleanup()
        {
            if (sub3Animal != null)
            {
                if (!sub3Animal.Destroyed)
                {
                    sub3Animal.Destroy(DestroyMode.Vanish);
                }

                sub3Animal = null;
            }

            RemoveHediffIfPresent(pawn0, "sub3");
            RemoveHediffIfPresent(pawn1, "sub3");
            RestoreSavedPositions();
        }

        private static void RestoreSavedPositions()
        {
            if (!hasSavedPawnPositions)
            {
                return;
            }

            hasSavedPawnPositions = false;
            if (map == null)
            {
                return;
            }

            if (pawn0 != null
                && pawn0.Spawned
                && pawn0.Map == map
                && savedPawn0Pos.InBounds(map)
                && savedPawn0Pos.Standable(map))
            {
                TeleportPawn(pawn0, savedPawn0Pos, map);
            }

            if (pawn1 != null
                && pawn1.Spawned
                && pawn1.Map == map
                && savedPawn1Pos.InBounds(map)
                && savedPawn1Pos.Standable(map))
            {
                TeleportPawn(pawn1, savedPawn1Pos, map);
            }
        }

        private static bool RunSub4Apply(int now)
        {
            BeginSub("SUB4", "Sub4_NaturalResistanceReversal");
            if (pawn0 == null)
            {
                SubSkip("pawn0 missing");
                EndSub();
                return false;
            }

            try
            {
                if (!SubCheck("reflection fields", EnsureSolidificationFields()))
                {
                    Sub4Abort();
                    return false;
                }

                RemoveHediffIfPresent(pawn0, "sub4pre");
                sealTrackPawn = pawn0;
                sealTrackCount = 0;
                bool applied = AsfrApi.Apply(
                    pawn0,
                    AsfrSolidificationRules.DefaultMaterialDefName,
                    0.20f,
                    AsfrSolidificationRules.SourceOtherKey,
                    true);
                if (!SubCheck("apply 0.20 Marble", applied))
                {
                    Sub4Abort();
                    return false;
                }

                Hediff_AsfrSolidification h;
                if (!SubCheck(
                    "hediff present",
                    AsfrApi.TryGet(pawn0, out h) && h != null))
                {
                    Sub4Abort();
                    return false;
                }

                SubCheck(
                    "material Marble",
                    string.Equals(
                        h.MaterialDefName,
                        AsfrSolidificationRules.DefaultMaterialDefName,
                        StringComparison.Ordinal));
                SubCheck("TendableNow(false) before tend", h.TendableNow(false));
                h.Tended(1.0f, 1.0f, 0);
                SubCheck("resistance after tend1 near 0.35", Near(h.Resistance, 0.35f, 0.02f));
                SubCheck("12h cooldown after tend1", !h.TendableNow(false));
                int lastTend = GetIntField(lastTendTickField, h);
                if (!SubCheck("lastTendTick readable", lastTend >= 0))
                {
                    Sub4Abort();
                    return false;
                }

                lastTendTickField.SetValue(h, lastTend - AsfrSolidificationRules.TendIntervalTicks);
                SubCheck("TendableNow true after advancing lastTendTick", h.TendableNow(false));
                h.Tended(1.0f, 1.0f, 0);
                SubCheck("resistance after tend2 near 0.70", Near(h.Resistance, 0.70f, 0.02f));
                SubCheck("not recovering after tend2", !h.IsRecovering);
                lastTend = GetIntField(lastTendTickField, h);
                lastTendTickField.SetValue(h, lastTend - AsfrSolidificationRules.TendIntervalTicks);
                h.Tended(1.0f, 1.0f, 0);
                SubCheck("resistance after tend3 >= 0.999", h.Resistance >= 0.999f);
                SubCheck("recovering after tend3", h.IsRecovering);
                Info("sub4 recoveryStart severity=" + F(h.Severity)
                    + " resistance=" + F(h.Resistance)
                    + " endTick=" + GetIntField(recoveryEndTickField, h)
                    + " now=" + now);
                sub4WaitStartTick = now;
                sub4ElapsedAtRemoval = -1;
                sub4RemovedNaturally = false;
                return true;
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
                Sub4Abort();
                return false;
            }
        }

        private static void Sub4Abort()
        {
            sealTrackPawn = null;
            RemoveHediffIfPresent(pawn0, "sub4abort");
            EndSub();
        }

        private static void TickSub4WaitRecovery(int now)
        {
            try
            {
                int elapsed = now - sub4WaitStartTick;
                if (elapsed > Sub4RecoveryTimeoutTicks)
                {
                    SubFail("natural recovery timeout elapsed=" + elapsed);
                    Sub4Abort();
                    phase = Phase.RunSub5;
                    return;
                }

                Hediff_AsfrSolidification h;
                if (!AsfrApi.TryGet(pawn0, out h) || h == null)
                {
                    sub4RemovedNaturally = true;
                    sub4ElapsedAtRemoval = elapsed;
                    sub4SettleStartTick = now;
                    Info("sub4 natural removal elapsed=" + elapsed + " tick=" + now);
                    phase = Phase.Sub4Settle;
                }
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
                Sub4Abort();
                phase = Phase.RunSub5;
            }
        }

        private static void TickSub4Settle(int now)
        {
            bool settled = CapacitiesNearBaseline()
                && pawn0 != null
                && !pawn0.Downed
                && comp0 != null
                && !comp0.IsActionRestricted;
            if (!settled && now - sub4SettleStartTick < Sub4SettleTimeoutTicks)
            {
                return;
            }

            try
            {
                Hediff_AsfrSolidification h;
                bool present = AsfrApi.TryGet(pawn0, out h);
                SubCheck("removed naturally", sub4RemovedNaturally && !present);
                SubCheck(
                    "natural recovery duration >= 15000",
                    sub4ElapsedAtRemoval >= AsfrSolidificationRules.NaturalRecoveryTicks);
                SubCheck(
                    "natural recovery within timeout",
                    sub4ElapsedAtRemoval <= Sub4RecoveryTimeoutTicks);
                SubCheck("OnSurfaceSealed delta 0", sealTrackCount == 0);
                float moving = Level(pawn0, PawnCapacityDefOf.Moving);
                float manipulation = Level(pawn0, PawnCapacityDefOf.Manipulation);
                float talking = Level(pawn0, PawnCapacityDefOf.Talking);
                float consciousness = Level(pawn0, PawnCapacityDefOf.Consciousness);
                SubCheck(
                    "Moving restored near baseline",
                    Near(moving, baseMoving, 0.03f));
                SubCheck(
                    "Manipulation restored near baseline",
                    Near(manipulation, baseManipulation, 0.03f));
                SubCheck(
                    "Talking restored near baseline",
                    Near(talking, baseTalking, 0.03f));
                SubCheck(
                    "Consciousness restored near baseline",
                    Near(consciousness, baseConsciousness, 0.03f));
                SubCheck("not downed", pawn0 != null && !pawn0.Downed);
                SubCheck("action restriction cleared", comp0 != null && !comp0.IsActionRestricted);
                Info("sub4 settled elapsed=" + sub4ElapsedAtRemoval
                    + " present=" + present
                    + " sealDelta=" + sealTrackCount
                    + " moving=" + F(moving)
                    + " manipulation=" + F(manipulation)
                    + " talking=" + F(talking)
                    + " consciousness=" + F(consciousness)
                    + " downed=" + (pawn0 != null && pawn0.Downed)
                    + " restricted=" + (comp0 != null && comp0.IsActionRestricted));
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
            }

            Hediff_AsfrSolidification leftover;
            if (pawn0 != null && AsfrApi.TryGet(pawn0, out leftover))
            {
                RemoveHediffIfPresent(pawn0, "sub4settle");
            }

            sealTrackPawn = null;
            EndSub();
            phase = Phase.RunSub5;
        }

        private static void RunSub5()
        {
            BeginSub("SUB5", "Sub5_AntidoteSurgery");
            Thing antidote = null;
            Bill_Medical bill = null;
            sub5Research = null;
            sub5ResearchDict = null;
            sub5ResearchHadValue = false;
            sub5ResearchOldValue = 0f;
            try
            {
                if (pawn1 == null)
                {
                    SubSkip("pawn1 missing");
                }
                else
                {
                    Sub5Core(ref antidote, ref bill);
                }
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
            }
            finally
            {
                RemoveBillCleanly(pawn1, bill);
                RemoveHediffIfPresent(pawn1, "sub5");
                if (antidote != null && !antidote.Destroyed)
                {
                    antidote.Destroy(DestroyMode.Vanish);
                }

                Sub5RestoreResearch();
            }

            EndSub();
        }

        private static void Sub5Core(ref Thing antidote, ref Bill_Medical bill)
        {
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(
                "MEASFR_AdministerResonanceAntidote");
            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.AntidoteItemDefName);
            if (!SubCheck("surgery recipe exists", recipe != null && recipe.Worker != null))
            {
                return;
            }

            if (!SubCheck("antidote def exists", antidoteDef != null))
            {
                return;
            }

            SubCheck("surgery anesthetize false", !recipe.anesthetize);
            RecipeDef catalystRecipe = DefDatabase<RecipeDef>.GetNamedSilentFail(
                AsfrSolidificationRules.CatalystGeneralRecipeDefName);
            RecipeDef antidoteRecipe = DefDatabase<RecipeDef>.GetNamedSilentFail(
                "MEASFR_ResonanceAntidoteRecipe");
            if (SubCheck("catalyst recipe exists", catalystRecipe != null))
            {
                SubCheck(
                    "catalyst recipe user CraftingSpot",
                    RecipeUsersContain(catalystRecipe, "CraftingSpot"));
                SubCheck(
                    "catalyst recipe product MEASFR_CatalystVial",
                    RecipeProductsContain(catalystRecipe, AsfrSolidificationRules.CatalystItemDefName));
            }

            if (SubCheck("antidote recipe exists", antidoteRecipe != null))
            {
                SubCheck(
                    "antidote recipe user DrugLab",
                    RecipeUsersContain(antidoteRecipe, "DrugLab"));
                SubCheck(
                    "antidote recipe research prerequisite",
                    antidoteRecipe.researchPrerequisite != null
                        && string.Equals(
                            antidoteRecipe.researchPrerequisite.defName,
                            AsfrSolidificationRules.ResearchDefName,
                            StringComparison.Ordinal));
                SubCheck(
                    "antidote recipe ingredient MedicineUltratech x1",
                    RecipeHasIngredient(antidoteRecipe, "MedicineUltratech", 1f));
                SubCheck(
                    "antidote recipe ingredient ComponentSpacer x1",
                    RecipeHasIngredient(antidoteRecipe, "ComponentSpacer", 1f));
                SubCheck(
                    "antidote recipe ingredient Neutroamine x4",
                    RecipeHasIngredient(antidoteRecipe, "Neutroamine", 4f));
                SubCheck(
                    "antidote recipe ingredient Plasteel x20",
                    RecipeHasIngredient(antidoteRecipe, "Plasteel", 20f));
            }

            ResearchProjectDef research = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ResearchDefName);
            if (!SubCheck("research def exists", research != null))
            {
                return;
            }

            if (!SubCheck("research temporarily finished", Sub5FinishResearch(research)))
            {
                return;
            }

            bool ingredientOk = false;
            int ingredientCount = 0;
            if (recipe.ingredients != null)
            {
                ingredientCount = recipe.ingredients.Count;
                for (int i = 0; i < recipe.ingredients.Count; i++)
                {
                    IngredientCount ingredient = recipe.ingredients[i];
                    if (ingredient == null || ingredient.filter == null)
                    {
                        continue;
                    }

                    if (Mathf.Abs(ingredient.GetBaseCount() - 1f) <= 0.001f
                        && ingredient.filter.Allows(antidoteDef))
                    {
                        ingredientOk = true;
                    }
                }
            }

            SubCheck(
                "recipe ingredients require 1 MEASFR_ResonanceAntidote",
                ingredientOk && ingredientCount == 1);
            RemoveHediffIfPresent(pawn1, "sub5pre");
            bool applied60 = AsfrApi.Apply(
                pawn1,
                AsfrSolidificationRules.DefaultMaterialDefName,
                0.60f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            if (!SubCheck("apply 0.60", applied60))
            {
                return;
            }

            Hediff_AsfrSolidification h;
            if (!SubCheck("hediff present at 0.60", AsfrApi.TryGet(pawn1, out h) && h != null))
            {
                return;
            }

            SubCheck("AvailableOnNow false at 0.60", !recipe.Worker.AvailableOnNow(pawn1, null));
            bool applied80 = AsfrApi.Apply(
                pawn1,
                AsfrSolidificationRules.DefaultMaterialDefName,
                0.80f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            if (!SubCheck("raise to 0.80", applied80))
            {
                return;
            }

            SubCheck("AvailableOnNow false at 0.80", !recipe.Worker.AvailableOnNow(pawn1, null));
            bool applied100 = AsfrApi.Apply(
                pawn1,
                AsfrSolidificationRules.DefaultMaterialDefName,
                1.00f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            if (!SubCheck("raise to 1.00 sealed", applied100))
            {
                return;
            }

            SubCheck("fully sealed before surgery", AsfrApi.IsFullySealed(pawn1));
            SubCheck("AvailableOnNow true at 1.00", recipe.Worker.AvailableOnNow(pawn1, null));
            IntVec3 cell = FindNearbyStandableCell(pawn1.Position, pawn1.Map);
            if (!SubCheck("antidote spawn cell", cell.IsValid))
            {
                return;
            }

            antidote = ThingMaker.MakeThing(antidoteDef, null);
            GenSpawn.Spawn(antidote, cell, pawn1.Map);
            Info("sub5 antidote spawned id=" + antidote.thingIDNumber + " cell=" + cell);
            BillStack stack = pawn1.BillStack;
            if (!SubCheck("pawn1 BillStack exists", stack != null))
            {
                return;
            }

            bill = new Bill_Medical(recipe, null);
            stack.AddBill(bill);
            SubCheck("medical bill queued on pawn1", stack.IndexOf(bill) >= 0);
            bill.Notify_BillWorkStarted(pawn0);
            bool hasAnesthetic = pawn1.health != null
                && pawn1.health.hediffSet != null
                && pawn1.health.hediffSet.HasHediff(HediffDefOf.Anesthetic, false);
            SubCheck("BillWorkStarted did not anesthetize pawn1", !hasAnesthetic);
            Comp_MindExpansion comp1 = pawn1.GetComp<Comp_MindExpansion>();
            if (!SubCheck("pawn1 mind comp exists", comp1 != null))
            {
                return;
            }

            SubCheck("pawn1 IsActuallyAwake after BillWorkStarted", comp1.IsActuallyAwake);
            SurgeryOutcomeEffectDef savedOutcome = recipe.surgeryOutcomeEffect;
            recipe.surgeryOutcomeEffect = null;
            try
            {
                bill.Notify_IterationCompleted(pawn0, new List<Thing> { antidote });
            }
            finally
            {
                recipe.surgeryOutcomeEffect = savedOutcome;
            }

            if (antidote != null && !antidote.Destroyed)
            {
                recipe.Worker.ConsumeIngredient(antidote, recipe, map);
            }

            SubCheck("antidote destroyed", antidote != null && antidote.Destroyed);
            SubCheck("IsRecovering true after surgery", AsfrApi.IsRecovering(pawn1));
            SubCheck("not fully sealed after surgery", !AsfrApi.IsFullySealed(pawn1));
            string reversingKey = MindExpansionText.CurrentMonologueKey(comp1) ?? string.Empty;
            SubCheck(
                "reversing monologue after surgery",
                reversingKey.StartsWith("MEASFR_Mind_Reversing_", StringComparison.Ordinal));
            SubCheck(
                "AvailableOnNow false after surgery (no second dose)",
                !recipe.Worker.AvailableOnNow(pawn1, null));
            Hediff_AsfrSolidification after;
            if (SubCheck(
                "hediff still present recovering",
                AsfrApi.TryGet(pawn1, out after) && after != null))
            {
                SubCheck("recovery flag set", after.IsRecovering);
                SubCheck("not sealed flag after surgery", !after.IsFullySealed);
                Info("sub5 after surgery severity=" + F(after.Severity)
                    + " recovering=" + after.IsRecovering
                    + " sealed=" + after.IsFullySealed
                    + " monologue=" + reversingKey);
            }
        }

        private static Dictionary<ResearchProjectDef, float> GetResearchProgressDictionary()
        {
            ResearchManager manager = Find.ResearchManager;
            if (manager == null)
            {
                return null;
            }

            FieldInfo progressField = typeof(ResearchManager).GetField(
                "progress",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (progressField == null)
            {
                return null;
            }

            Dictionary<ResearchProjectDef, float> dict = progressField.GetValue(manager)
                as Dictionary<ResearchProjectDef, float>;
            if (dict == null)
            {
                dict = new Dictionary<ResearchProjectDef, float>();
                progressField.SetValue(manager, dict);
            }

            return dict;
        }

        private static bool Sub5FinishResearch(ResearchProjectDef research)
        {
            if (research == null)
            {
                return false;
            }

            Dictionary<ResearchProjectDef, float> dict = GetResearchProgressDictionary();
            if (dict == null)
            {
                return false;
            }

            float oldValue;
            bool hadValue = dict.TryGetValue(research, out oldValue);
            sub5Research = research;
            sub5ResearchDict = dict;
            sub5ResearchHadValue = hadValue;
            sub5ResearchOldValue = hadValue ? oldValue : 0f;
            dict[research] = research.Cost;
            Info("sub5 research temporarily finished " + research.defName + " cost=" + F(research.Cost));
            return research.IsFinished;
        }

        private static void Sub5RestoreResearch()
        {
            if (sub5Research == null || sub5ResearchDict == null)
            {
                sub5Research = null;
                sub5ResearchDict = null;
                return;
            }

            if (sub5ResearchHadValue)
            {
                sub5ResearchDict[sub5Research] = sub5ResearchOldValue;
            }
            else
            {
                sub5ResearchDict.Remove(sub5Research);
            }

            Info("sub5 researchProgressRestored " + sub5Research.defName);
            sub5Research = null;
            sub5ResearchDict = null;
            sub5ResearchHadValue = false;
            sub5ResearchOldValue = 0f;
        }

        private static bool RecipeUsersContain(RecipeDef recipe, string defName)
        {
            if (recipe == null || recipe.recipeUsers == null)
            {
                return false;
            }

            for (int i = 0; i < recipe.recipeUsers.Count; i++)
            {
                ThingDef user = recipe.recipeUsers[i];
                if (user != null && string.Equals(user.defName, defName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool RecipeProductsContain(RecipeDef recipe, string defName)
        {
            if (recipe == null || recipe.products == null)
            {
                return false;
            }

            for (int i = 0; i < recipe.products.Count; i++)
            {
                ThingDefCountClass product = recipe.products[i];
                if (product != null
                    && product.thingDef != null
                    && string.Equals(product.thingDef.defName, defName, StringComparison.Ordinal)
                    && product.count > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool RecipeHasIngredient(RecipeDef recipe, string thingDefName, float count)
        {
            if (recipe == null || recipe.ingredients == null)
            {
                return false;
            }

            ThingDef thingDef = DefDatabase<ThingDef>.GetNamedSilentFail(thingDefName);
            if (thingDef == null)
            {
                return false;
            }

            for (int i = 0; i < recipe.ingredients.Count; i++)
            {
                IngredientCount ingredient = recipe.ingredients[i];
                if (ingredient == null || ingredient.filter == null)
                {
                    continue;
                }

                if (ingredient.filter.Allows(thingDef)
                    && Near(ingredient.GetBaseCount(), count, 0.001f))
                {
                    return true;
                }
            }

            return false;
        }

        private static void RemoveBillCleanly(Pawn target, Bill_Medical bill)
        {
            if (target == null || bill == null)
            {
                return;
            }

            BillStack stack = target.BillStack;
            if (stack == null)
            {
                return;
            }

            if (stack.IndexOf(bill) >= 0)
            {
                stack.Delete(bill);
                Info("sub5 bill cleanup deleted loadId=" + bill.GetUniqueLoadID());
            }
        }

        private static void RunSub6()
        {
            BeginSub("SUB6", "Sub6_TemperamentAndRepeatContrast");
            try
            {
                CheckGrowthMultipliers();
                CheckMonologueKeys();
                if (pawn2 == null)
                {
                    SubFail("pawn2 missing for repeat contrast");
                }
                else
                {
                    Sub6Contrast(pawn2, true);
                }
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
            }
            finally
            {
                Sub6Cleanup();
            }

            EndSub();
        }

        private static void CheckGrowthMultipliers()
        {
            MindExpansionAxis[] axes =
            {
                MindExpansionAxis.Shame,
                MindExpansionAxis.Corruption,
                MindExpansionAxis.Brainwashing
            };
            for (int t = 0; t < Temperaments.Length; t++)
            {
                for (int a = 0; a < axes.Length; a++)
                {
                    MindExpansionTemperament temperament = Temperaments[t];
                    MindExpansionAxis axis = axes[a];
                    float actual = MindExpansionTemperamentRules.GrowthMultiplier(temperament, axis);
                    float expected = ExpectedGrowthMultiplier(temperament, axis);
                    SubCheck(
                        "growthMultiplier " + temperament + "_" + axis
                            + " expected=" + F3(expected) + " actual=" + F3(actual),
                        Near(actual, expected, 0.0001f));
                }
            }

            for (int a = 0; a < axes.Length; a++)
            {
                MindExpansionAxis axis = axes[a];
                for (int i = 0; i < Temperaments.Length; i++)
                {
                    float first = MindExpansionTemperamentRules.GrowthMultiplier(
                        Temperaments[i],
                        axis);
                    for (int j = i + 1; j < Temperaments.Length; j++)
                    {
                        float second = MindExpansionTemperamentRules.GrowthMultiplier(
                            Temperaments[j],
                            axis);
                        SubCheck(
                            "growthMultiplier distinct " + axis + " "
                                + Temperaments[i] + "=" + F3(first) + " vs "
                                + Temperaments[j] + "=" + F3(second),
                            Mathf.Abs(first - second) > 0.0001f);
                    }
                }
            }
        }

        private static float ExpectedGrowthMultiplier(
            MindExpansionTemperament temperament,
            MindExpansionAxis axis)
        {
            switch (temperament)
            {
                case MindExpansionTemperament.StoicNeat:
                    return axis == MindExpansionAxis.Shame ? 0.90f : 0.95f;
                case MindExpansionTemperament.IronWill:
                    return axis == MindExpansionAxis.Brainwashing ? 0.90f : 0.85f;
                case MindExpansionTemperament.Exhausted:
                    return axis == MindExpansionAxis.Brainwashing ? 1.15f : 1.10f;
                default:
                    return 1f;
            }
        }

        private static void CheckMonologueKeys()
        {
            int resolved = 0;
            string lang = ActiveLanguageFolder();
            for (int s = 0; s < MonologueScenarios.Length; s++)
            {
                string scenario = MonologueScenarios[s];
                for (int t = 0; t < Temperaments.Length; t++)
                {
                    MindExpansionTemperament temperament = Temperaments[t];
                    string key = AsfrSolidificationRules.MonologueKey(scenario, temperament);
                    string expectedKey = "MEASFR_Mind_" + scenario + "_" + temperament;
                    SubCheck(
                        "monologue key format " + key,
                        string.Equals(key, expectedKey, StringComparison.Ordinal));
                    string text = MindExpansionText.T(key) ?? string.Empty;
                    string trimmed = text.Trim();
                    bool ok = !string.IsNullOrEmpty(trimmed)
                        && !string.Equals(trimmed, key, StringComparison.Ordinal);
                    SubCheck("monologue text resolves " + key, ok);
                    if (ok)
                    {
                        resolved++;
                    }
                }
            }

            Info("sub6 monologue resolved=" + resolved + "/32 language=" + lang);
        }

        private static void Sub6Contrast(Pawn target, bool freshPawn)
        {
            Comp_MindExpansion comp = target.GetComp<Comp_MindExpansion>();
            if (!SubCheck("contrast target comp present", comp != null))
            {
                return;
            }

            sub6Target = target;
            sub6Comp = comp;
            Hediff_AsfrSolidification existing;
            if (AsfrApi.TryGet(target, out existing))
            {
                SubCheck("pre-cleanup remove", AsfrApi.Remove(target));
            }

            RecordDef history = DefDatabase<RecordDef>.GetNamedSilentFail(
                AsfrSolidificationRules.HistoryRecordDefName);
            int initialHistory = -1;
            SubCheck("history record def exists", history != null);
            SubCheck("target records tracker exists", target.records != null);
            if (history != null && target.records != null)
            {
                initialHistory = target.records.GetAsInt(history);
            }

            Info("sub6 contrast target=" + DescribePawn(target)
                + " history=" + initialHistory
                + " freshPawn=" + freshPawn);
            SubCheck("fresh pawn history 0", initialHistory == 0);

            SubCheck("reset axes before first", comp.ResetAxes());
            float shameBefore1 = comp.Shame;
            float corruptionBefore1 = comp.Corruption;
            SubCheck(
                "axes zero before first",
                shameBefore1 <= 0.0001f && corruptionBefore1 <= 0.0001f);
            bool apply1 = AsfrApi.Apply(
                target,
                AsfrSolidificationRules.DefaultMaterialDefName,
                0.15f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            SubCheck("first apply ok", apply1);
            Hediff_AsfrSolidification h1;
            if (!SubCheck("first hediff present", AsfrApi.TryGet(target, out h1) && h1 != null))
            {
                return;
            }

            int prior1 = h1.PriorExposureCount;
            bool repeat1 = h1.IsRepeatExposure;
            float shameDelta1 = comp.Shame - shameBefore1;
            float corruptionDelta1 = comp.Corruption - corruptionBefore1;
            Info("sub6 first prior=" + prior1
                + " repeat=" + repeat1
                + " shameDelta=" + F3(shameDelta1)
                + " corruptionDelta=" + F3(corruptionDelta1));
            int historyAfterFirst = history != null && target.records != null
                ? target.records.GetAsInt(history)
                : -1;
            SubCheck("first prior matches initial history", prior1 == initialHistory);
            SubCheck("first prior is 0", prior1 == 0);
            SubCheck("first not repeat", !repeat1);
            SubCheck("history increments to 1 after first apply", historyAfterFirst == 1);

            SubCheck("first shame delta positive", shameDelta1 > 0f);
            SubCheck("first corruption delta positive", corruptionDelta1 > 0f);
            SubCheck("remove first hediff", AsfrApi.Remove(target));
            Hediff_AsfrSolidification absent1;
            SubCheck("first hediff gone", !AsfrApi.TryGet(target, out absent1));
            int historyAfterRemove = history != null && target.records != null
                ? target.records.GetAsInt(history)
                : -1;
            SubCheck("history stays 1 after first remove", historyAfterRemove == 1);

            SubCheck("reset axes before repeat", comp.ResetAxes());
            float shameBefore2 = comp.Shame;
            float corruptionBefore2 = comp.Corruption;
            SubCheck(
                "axes zero before repeat",
                shameBefore2 <= 0.0001f && corruptionBefore2 <= 0.0001f);
            bool apply2 = AsfrApi.Apply(
                target,
                AsfrSolidificationRules.DefaultMaterialDefName,
                0.15f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            SubCheck("repeat apply ok", apply2);
            Hediff_AsfrSolidification h2;
            if (!SubCheck("repeat hediff present", AsfrApi.TryGet(target, out h2) && h2 != null))
            {
                return;
            }

            int prior2 = h2.PriorExposureCount;
            bool repeat2 = h2.IsRepeatExposure;
            float shameDelta2 = comp.Shame - shameBefore2;
            float corruptionDelta2 = comp.Corruption - corruptionBefore2;
            Info("sub6 repeat prior=" + prior2
                + " repeat=" + repeat2
                + " shameDelta=" + F3(shameDelta2)
                + " corruptionDelta=" + F3(corruptionDelta2));
            int historyAfterRepeat = history != null && target.records != null
                ? target.records.GetAsInt(history)
                : -1;
            SubCheck("prior is 1 on repeat", prior2 == 1);
            SubCheck("prior increments by 1", prior2 == prior1 + 1);
            SubCheck("history increments to 2 after repeat apply", historyAfterRepeat == 2);
            SubCheck("repeat flag true", repeat2);
            SubCheck("first shame delta greater than repeat", shameDelta1 > shameDelta2);
            SubCheck(
                "repeat corruption delta greater than first",
                corruptionDelta2 > corruptionDelta1);
        }

        private static void Sub6Cleanup()
        {
            if (sub6Target != null)
            {
                RemoveHediffIfPresent(sub6Target, "sub6");
                if (sub6Comp != null)
                {
                    sub6Comp.ResetAxes();
                }
            }

            sub6Target = null;
            sub6Comp = null;
        }

        private static void RunSub7()
        {
            BeginSub("SUB7", "Sub7_RenderNodeDiagnostics");
            try
            {
                HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.HediffDefName);
                if (!SubCheck("hediff def exists", def != null))
                {
                    return;
                }

                List<PawnRenderNodeProperties> nodes = def.RenderNodeProperties;
                SubCheck("renderNodeProperties count 4", nodes != null && nodes.Count == 4);
                string foundNames = string.Empty;
                if (nodes != null)
                {
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        PawnRenderNodeProperties node = nodes[i];
                        string nodeName = node != null && node.nodeClass != null
                            ? node.nodeClass.Name
                            : "(null)";
                        if (foundNames.Length > 0)
                        {
                            foundNames += ",";
                        }

                        foundNames += nodeName;
                    }
                }

                Info("sub7 renderNodes=" + foundNames);
                for (int e = 0; e < ExpectedRenderNodes.Length; e++)
                {
                    string expectedName = ExpectedRenderNodes[e];
                    bool found = false;
                    if (nodes != null)
                    {
                        for (int i = 0; i < nodes.Count; i++)
                        {
                            PawnRenderNodeProperties node = nodes[i];
                            if (node != null
                                && node.nodeClass != null
                                && string.Equals(node.nodeClass.Name, expectedName, StringComparison.Ordinal))
                            {
                                found = true;
                                break;
                            }
                        }
                    }

                    SubCheck("renderNode " + expectedName, found);
                }

                if (pawn0 == null)
                {
                    SubSkip("pawn0 missing");
                    return;
                }

                RemoveHediffIfPresent(pawn0, "sub7pre");
                bool applied60 = AsfrApi.Apply(
                    pawn0,
                    AsfrSolidificationRules.DefaultMaterialDefName,
                    0.60f,
                    AsfrSolidificationRules.SourceOtherKey,
                    true);
                if (!SubCheck("apply Marble 0.60", applied60))
                {
                    return;
                }

                SubCheck("0.60 not fully sealed", !AsfrApi.IsFullySealed(pawn0));
                bool applied100 = AsfrApi.Apply(
                    pawn0,
                    AsfrSolidificationRules.DefaultMaterialDefName,
                    1.00f,
                    AsfrSolidificationRules.SourceOtherKey,
                    true);
                if (!SubCheck("raise Marble 1.00", applied100))
                {
                    return;
                }

                SubCheck("1.00 fully sealed", AsfrApi.IsFullySealed(pawn0));
                bool removed = AsfrApi.Remove(pawn0);
                SubCheck("clean removal", removed);
                Hediff_AsfrSolidification absent;
                SubCheck("removal absent hediff", !AsfrApi.TryGet(pawn0, out absent));
                SubCheck("removal not fully sealed", !AsfrApi.IsFullySealed(pawn0));
                SubCheck(
                    "removal action restriction cleared",
                    comp0 != null && !comp0.IsActionRestricted);
                Info("sub7 sealedCheck removed=" + removed
                    + " restricted=" + (comp0 != null && comp0.IsActionRestricted));
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
            }
            finally
            {
                RemoveHediffIfPresent(pawn0, "sub7");
            }

            EndSub();
        }

        private static void RunSub9()
        {
            BeginSub("SUB9", "SUB9_AxesIndependenceAndStage3Capacities");
            try
            {
                if (pawn0 == null || comp0 == null)
                {
                    SubSkip("pawn0 or comp0 missing");
                }
                else
                {
                    Sub9Core();
                }
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
            }
            finally
            {
                RemoveHediffIfPresent(pawn0, "sub9");
                if (comp0 != null)
                {
                    comp0.ResetAxes();
                }
            }

            EndSub();
        }

        private static void Sub9Core()
        {
            RemoveHediffIfPresent(pawn0, "sub9pre");
            SubCheck("ResetAxes before SUB9", comp0.ResetAxes());
            if (!SubCheck(
                "pawn0 healthy before axes",
                pawn0.health != null
                    && pawn0.health.hediffSet != null
                    && pawn0.health.capacities != null
                    && comp0.IsActuallyAwake
                    && !pawn0.Downed))
            {
                return;
            }

            Hediff_AsfrSolidification preHediff;
            SubCheck("no solidification before axes check", !AsfrApi.TryGet(pawn0, out preHediff));
            float beforeMoving = Level(pawn0, PawnCapacityDefOf.Moving);
            float beforeManipulation = Level(pawn0, PawnCapacityDefOf.Manipulation);
            float beforeTalking = Level(pawn0, PawnCapacityDefOf.Talking);
            float beforeConsciousness = Level(pawn0, PawnCapacityDefOf.Consciousness);
            bool beforeDowned = pawn0.Downed;
            bool beforeRestricted = comp0.IsActionRestricted;

            bool shameSet = MindExpansionApi.SetAxis(pawn0, MindExpansionAxis.Shame, 100f);
            bool corruptionSet = MindExpansionApi.SetAxis(pawn0, MindExpansionAxis.Corruption, 100f);
            bool brainwashingSet = MindExpansionApi.SetAxis(
                pawn0,
                MindExpansionAxis.Brainwashing,
                100f);
            if (!SubCheck(
                "axes max before reset",
                shameSet && corruptionSet && brainwashingSet
                    && Near(comp0.Shame, 100f, 0.001f)
                    && Near(comp0.Corruption, 100f, 0.001f)
                    && Near(comp0.Brainwashing, 100f, 0.001f)))
            {
                return;
            }

            SubCheck("ResetAxes after max", comp0.ResetAxes());
            SubCheck(
                "axes zero after reset",
                comp0.Shame <= 0.0001f
                    && comp0.Corruption <= 0.0001f
                    && comp0.Brainwashing <= 0.0001f);
            float afterMoving = Level(pawn0, PawnCapacityDefOf.Moving);
            float afterManipulation = Level(pawn0, PawnCapacityDefOf.Manipulation);
            float afterTalking = Level(pawn0, PawnCapacityDefOf.Talking);
            float afterConsciousness = Level(pawn0, PawnCapacityDefOf.Consciousness);
            SubCheck("axes reset leaves Moving unchanged", Near(afterMoving, beforeMoving, 0.001f));
            SubCheck(
                "axes reset leaves Manipulation unchanged",
                Near(afterManipulation, beforeManipulation, 0.001f));
            SubCheck("axes reset leaves Talking unchanged", Near(afterTalking, beforeTalking, 0.001f));
            SubCheck(
                "axes reset leaves Consciousness unchanged",
                Near(afterConsciousness, beforeConsciousness, 0.001f));
            SubCheck("axes reset leaves Downed unchanged", pawn0.Downed == beforeDowned);
            SubCheck(
                "axes reset leaves IsActionRestricted unchanged",
                comp0.IsActionRestricted == beforeRestricted);
            Info("sub9 axesReset moving=" + F(afterMoving)
                + " manipulation=" + F(afterManipulation)
                + " talking=" + F(afterTalking)
                + " consciousness=" + F(afterConsciousness)
                + " downed=" + pawn0.Downed
                + " restricted=" + comp0.IsActionRestricted);

            bool appliedStage3 = AsfrApi.Apply(
                pawn0,
                AsfrSolidificationRules.DefaultMaterialDefName,
                0.75f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            if (!SubCheck("apply Marble 0.75", appliedStage3))
            {
                return;
            }

            float moving3 = Level(pawn0, PawnCapacityDefOf.Moving);
            float manipulation3 = Level(pawn0, PawnCapacityDefOf.Manipulation);
            float talking3 = Level(pawn0, PawnCapacityDefOf.Talking);
            float consciousness3 = Level(pawn0, PawnCapacityDefOf.Consciousness);
            SubCheck(
                "stage3 Moving <= baseMoving*0.15 actual=" + F(moving3)
                    + " threshold=" + F(baseMoving * 0.15f),
                moving3 <= baseMoving * 0.15f);
            SubCheck("stage3 Downed true", pawn0.Downed);
            SubCheck(
                "stage3 Manipulation within 0.05 of base*0.15 actual=" + F(manipulation3)
                    + " expected=" + F(baseManipulation * 0.15f),
                Near(manipulation3, baseManipulation * 0.15f, 0.05f));
            SubCheck(
                "stage3 Talking within 0.05 of base*0.30 actual=" + F(talking3)
                    + " expected=" + F(baseTalking * 0.30f),
                Near(talking3, baseTalking * 0.30f, 0.05f));
            SubCheck("stage3 Talking > 0.1 actual=" + F(talking3), talking3 > 0.1f);
            SubCheck(
                "stage3 Consciousness within 0.03 of base actual=" + F(consciousness3)
                    + " expected=" + F(baseConsciousness),
                Near(consciousness3, baseConsciousness, 0.03f));
            SubCheck("stage3 IsFullySealed false", !AsfrApi.IsFullySealed(pawn0));
            SubCheck("stage3 IsActionRestricted false", !comp0.IsActionRestricted);
            SubCheck("stage3 IsLucidObserver false", !comp0.IsLucidObserver);
            Info("sub9 stage3 moving=" + F(moving3)
                + " manipulation=" + F(manipulation3)
                + " talking=" + F(talking3)
                + " consciousness=" + F(consciousness3)
                + " downed=" + pawn0.Downed
                + " sealed=" + AsfrApi.IsFullySealed(pawn0)
                + " restricted=" + comp0.IsActionRestricted
                + " lucid=" + comp0.IsLucidObserver);

            bool appliedStage4 = AsfrApi.Apply(
                pawn0,
                AsfrSolidificationRules.DefaultMaterialDefName,
                1.00f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            if (!SubCheck("apply Marble 1.00", appliedStage4))
            {
                return;
            }

            bool shameSet4 = MindExpansionApi.SetAxis(pawn0, MindExpansionAxis.Shame, 100f);
            bool corruptionSet4 = MindExpansionApi.SetAxis(pawn0, MindExpansionAxis.Corruption, 100f);
            bool brainwashingSet4 = MindExpansionApi.SetAxis(
                pawn0,
                MindExpansionAxis.Brainwashing,
                100f);
            SubCheck(
                "stage4 axes max",
                shameSet4 && corruptionSet4 && brainwashingSet4);
            SubCheck("stage4 ResetAxes", comp0.ResetAxes());
            SubCheck(
                "stage4 axes zero after reset",
                comp0.Shame <= 0.0001f
                    && comp0.Corruption <= 0.0001f
                    && comp0.Brainwashing <= 0.0001f);
            float moving4 = Level(pawn0, PawnCapacityDefOf.Moving);
            SubCheck("stage4 IsFullySealed true", AsfrApi.IsFullySealed(pawn0));
            SubCheck("stage4 IsActionRestricted true", comp0.IsActionRestricted);
            SubCheck("stage4 IsLucidObserver true", comp0.IsLucidObserver);
            SubCheck("stage4 Moving <= 0.01 actual=" + F(moving4), moving4 <= 0.01f);
            Info("sub9 stage4 moving=" + F(moving4)
                + " downed=" + pawn0.Downed
                + " sealed=" + AsfrApi.IsFullySealed(pawn0)
                + " restricted=" + comp0.IsActionRestricted
                + " lucid=" + comp0.IsLucidObserver);
        }

        private static void RunSub10()
        {
            BeginSub("SUB10", "SUB10_SymptomMatrixAndAnesthetic");
            try
            {
                if (pawn0 == null
                    || comp0 == null
                    || pawn0.health == null
                    || pawn0.health.hediffSet == null)
                {
                    SubSkip("pawn0 or comp0 missing");
                }
                else
                {
                    Sub10Core();
                }
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
            }
            finally
            {
                Sub10Cleanup();
            }

            EndSub();
        }

        private static void Sub10Core()
        {
            RemoveHediffIfPresent(pawn0, "sub10pre");
            RemoveHediffByDef(pawn0, HediffDefOf.Anesthetic, "sub10pre");
            HediffDef lucidDef = DefDatabase<HediffDef>.GetNamedSilentFail("ASFR_SmokeLucidOnly");
            HediffDef restrictDef = DefDatabase<HediffDef>.GetNamedSilentFail("ASFR_SmokeRestrictOnly");
            if (!SubCheck("lucid symptom def exists", lucidDef != null))
            {
                return;
            }

            if (!SubCheck("restrict symptom def exists", restrictDef != null))
            {
                return;
            }

            SubCheck("lucid symptom def isBad false", !lucidDef.isBad);
            SubCheck("lucid symptom initialSeverity 1", Near(lucidDef.initialSeverity, 1f, 0.0001f));
            SubCheck("lucid symptom maxSeverity 1", Near(lucidDef.maxSeverity, 1f, 0.0001f));
            SubCheck(
                "lucid symptom hediffClass",
                lucidDef.hediffClass == typeof(Hediff_SmokeLucidOnly));
            SubCheck("restrict symptom def isBad false", !restrictDef.isBad);
            SubCheck(
                "restrict symptom initialSeverity 1",
                Near(restrictDef.initialSeverity, 1f, 0.0001f));
            SubCheck(
                "restrict symptom maxSeverity 1",
                Near(restrictDef.maxSeverity, 1f, 0.0001f));
            SubCheck(
                "restrict symptom hediffClass",
                restrictDef.hediffClass == typeof(Hediff_SmokeRestrictOnly));

            RemoveHediffByDef(pawn0, lucidDef, "sub10pre");
            RemoveHediffByDef(pawn0, restrictDef, "sub10pre");
            MindExpansionApi.SetLucidObserver(pawn0, false);
            comp0.ResetAxes();
            if (!SubCheck("pawn0 awake before symptom matrix", comp0.IsActuallyAwake))
            {
                return;
            }

            CheckSub10SymptomState("none", false, false);

            Hediff lucidA = pawn0.health.AddHediff(lucidDef);
            SubCheck("lucidOnly hediff added", lucidA != null);
            CheckSub10SymptomState("lucidOnly", true, false);
            Hediff restrictB = pawn0.health.AddHediff(restrictDef);
            SubCheck("restrictOnly hediff added", restrictB != null);
            CheckSub10SymptomState("lucid+restrict", true, true);
            if (lucidA != null)
            {
                pawn0.health.RemoveHediff(lucidA);
            }

            SubCheck(
                "A then B remove A restrict stays",
                pawn0.health.hediffSet.HasHediff(restrictDef, false));
            CheckSub10SymptomState("A then B remove A", false, true);
            if (restrictB != null)
            {
                pawn0.health.RemoveHediff(restrictB);
            }

            SubCheck(
                "A then B remove B restrict gone",
                !pawn0.health.hediffSet.HasHediff(restrictDef, false));
            CheckSub10SymptomState("A then B remove B clean", false, false);

            Hediff restrictB2 = pawn0.health.AddHediff(restrictDef);
            SubCheck("restrictOnly second hediff added", restrictB2 != null);
            CheckSub10SymptomState("restrictOnly swapped", false, true);
            Hediff lucidA2 = pawn0.health.AddHediff(lucidDef);
            SubCheck("lucidOnly second hediff added", lucidA2 != null);
            CheckSub10SymptomState("restrict+lucid swapped", true, true);
            if (restrictB2 != null)
            {
                pawn0.health.RemoveHediff(restrictB2);
            }

            SubCheck(
                "B then A remove B lucid stays",
                pawn0.health.hediffSet.HasHediff(lucidDef, false));
            CheckSub10SymptomState("B then A remove B", true, false);
            if (lucidA2 != null)
            {
                pawn0.health.RemoveHediff(lucidA2);
            }

            SubCheck(
                "B then A remove A lucid gone",
                !pawn0.health.hediffSet.HasHediff(lucidDef, false));
            CheckSub10SymptomState("B then A remove A clean", false, false);

            bool appliedSealed = AsfrApi.Apply(
                pawn0,
                AsfrSolidificationRules.DefaultMaterialDefName,
                1.00f,
                AsfrSolidificationRules.SourceOtherKey,
                true);
            if (!SubCheck("apply Marble 1.00 sealed", appliedSealed))
            {
                return;
            }

            SubCheck("fully sealed before anesthetic", AsfrApi.IsFullySealed(pawn0));
            SubCheck("sealed IsActionRestricted before anesthetic", comp0.IsActionRestricted);
            SubCheck("sealed IsLucidObserver before anesthetic", comp0.IsLucidObserver);
            sub10ToggleCount = 0;
            sub10ToggleLastValue = false;
            MindExpansionEvents.OnLucidObserverToggled += OnSub10LucidObserverToggled;
            sub10ToggleSubscribed = true;
            Info("sub10 subscribed lucidToggle");

            Hediff anesthetic = pawn0.health.AddHediff(HediffDefOf.Anesthetic);
            if (anesthetic != null)
            {
                anesthetic.Severity = 1.0f;
            }

            SubCheck("anesthetic added", anesthetic != null);
            float consciousnessAn = Level(pawn0, PawnCapacityDefOf.Consciousness);
            SubCheck(
                "anesthetic Consciousness < 0.30 actual=" + F(consciousnessAn),
                consciousnessAn < 0.30f);
            SubCheck("anesthetic IsActuallyAwake false", !comp0.IsActuallyAwake);
            SubCheck("anesthetic IsLucidObserver false", !comp0.IsLucidObserver);
            string monologueAn = MindExpansionText.CurrentMonologueKey(comp0);
            SubCheck("anesthetic CurrentMonologueKey null", monologueAn == null);
            SubCheck("anesthetic IsActionRestricted true", comp0.IsActionRestricted);
            SubCheck(
                "anesthetic toggle observed false count=" + sub10ToggleCount
                    + " last=" + sub10ToggleLastValue,
                sub10ToggleCount > 0 && !sub10ToggleLastValue);
            Info("sub10 anesthetic consciousness=" + F(consciousnessAn)
                + " awake=" + comp0.IsActuallyAwake
                + " lucid=" + comp0.IsLucidObserver
                + " restricted=" + comp0.IsActionRestricted
                + " monologue=" + (monologueAn ?? "(null)")
                + " toggleCount=" + sub10ToggleCount
                + " toggleLast=" + sub10ToggleLastValue);

            sub10ToggleCount = 0;
            sub10ToggleLastValue = false;
            Hediff anestheticToRemove = pawn0.health.hediffSet.GetFirstHediffOfDef(
                HediffDefOf.Anesthetic,
                false);
            if (anestheticToRemove != null)
            {
                pawn0.health.RemoveHediff(anestheticToRemove);
            }

            SubCheck(
                "anesthetic removed",
                !pawn0.health.hediffSet.HasHediff(HediffDefOf.Anesthetic, false));
            SubCheck("awake after anesthetic removed", comp0.IsActuallyAwake);
            SubCheck("lucid after anesthetic removed", comp0.IsLucidObserver);
            string monologueAfter = MindExpansionText.CurrentMonologueKey(comp0) ?? string.Empty;
            SubCheck(
                "sealed monologue after anesthetic removed key=" + monologueAfter,
                monologueAfter.StartsWith("MEASFR_Mind_Sealed_", StringComparison.Ordinal));
            SubCheck(
                "toggle observed true after anesthetic removed count=" + sub10ToggleCount
                    + " last=" + sub10ToggleLastValue,
                sub10ToggleCount > 0 && sub10ToggleLastValue);
            Info("sub10 recovered awake=" + comp0.IsActuallyAwake
                + " lucid=" + comp0.IsLucidObserver
                + " restricted=" + comp0.IsActionRestricted
                + " monologue=" + monologueAfter
                + " toggleCount=" + sub10ToggleCount
                + " toggleLast=" + sub10ToggleLastValue);
        }

        private static void CheckSub10SymptomState(
            string tag,
            bool expectedLucid,
            bool expectedRestricted)
        {
            bool lucid = comp0 != null && comp0.IsLucidObserver;
            bool restricted = comp0 != null && comp0.IsActionRestricted;
            SubCheck(
                "matrix " + tag + " IsLucidObserver expected=" + expectedLucid,
                lucid == expectedLucid);
            SubCheck(
                "matrix " + tag + " IsActionRestricted expected=" + expectedRestricted,
                restricted == expectedRestricted);
            Info("sub10 matrix " + tag + " lucid=" + lucid + " restricted=" + restricted);
        }

        private static void OnSub10LucidObserverToggled(Pawn target, bool enabled)
        {
            if (target != pawn0)
            {
                return;
            }

            sub10ToggleCount++;
            sub10ToggleLastValue = enabled;
        }

        private static void Sub10Cleanup()
        {
            UnsubscribeSub10Toggle();
            if (pawn0 != null && pawn0.health != null && pawn0.health.hediffSet != null)
            {
                RemoveHediffByDef(pawn0, HediffDefOf.Anesthetic, "sub10");
                HediffDef lucidDef = DefDatabase<HediffDef>.GetNamedSilentFail("ASFR_SmokeLucidOnly");
                HediffDef restrictDef = DefDatabase<HediffDef>.GetNamedSilentFail("ASFR_SmokeRestrictOnly");
                if (lucidDef != null)
                {
                    RemoveHediffByDef(pawn0, lucidDef, "sub10");
                }

                if (restrictDef != null)
                {
                    RemoveHediffByDef(pawn0, restrictDef, "sub10");
                }
            }

            RemoveHediffIfPresent(pawn0, "sub10");
            if (comp0 != null)
            {
                comp0.ResetAxes();
            }
        }

        private static void UnsubscribeSub10Toggle()
        {
            if (!sub10ToggleSubscribed)
            {
                return;
            }

            MindExpansionEvents.OnLucidObserverToggled -= OnSub10LucidObserverToggled;
            sub10ToggleSubscribed = false;
            Info("sub10 unsubscribed lucidToggle");
        }

        private static int RemoveHediffByDef(Pawn target, HediffDef def, string tag)
        {
            if (target == null
                || def == null
                || target.health == null
                || target.health.hediffSet == null)
            {
                return 0;
            }

            int removed = 0;
            for (int guard = 0; guard < 8; guard++)
            {
                Hediff found = target.health.hediffSet.GetFirstHediffOfDef(def, false);
                if (found == null)
                {
                    break;
                }

                target.health.RemoveHediff(found);
                removed++;
            }

            if (removed > 0)
            {
                Info(tag + " cleanupRemoveDef pawn=" + target.LabelShort
                    + " def=" + def.defName
                    + " count=" + removed);
            }

            return removed;
        }

        private static void RunPrepareSetup(int now)
        {
            BeginSub("SUB8_PREPARE", "PrepareColdReloadSave");
            try
            {
                if (!SubCheck("reflection fields", EnsureSolidificationFields() && EnsureFloraField()))
                {
                    phase = Phase.SaveAndFinish;
                    return;
                }

                RemoveHediffIfPresent(pawn0, "sub8pre");
                RemoveHediffIfPresent(pawn1, "sub8pre");
                RemoveHediffIfPresent(pawn2, "sub8pre");
                if (pawn0 == null)
                {
                    SubFail("pawn0 missing");
                }
                else
                {
                    bool applied0 = AsfrApi.Apply(
                        pawn0,
                        "MEASFR_Obsidian",
                        0.55f,
                        AsfrSolidificationRules.SourceOtherKey,
                        true);
                    SubCheck("pawn0 apply Obsidian 0.55", applied0);
                    Hediff_AsfrSolidification h0;
                    if (AsfrApi.TryGet(pawn0, out h0) && h0 != null)
                    {
                        h0.Tended(0.80f, 1.0f, 0);
                        SubCheck("pawn0 resistance near 0.28", Near(h0.Resistance, 0.28f, 0.02f));
                        SubCheck("pawn0 tend cooldown active", !h0.TendableNow(false));
                        Info("sub8 pawn0 applied id=" + pawn0.thingIDNumber
                            + " material=" + h0.MaterialDefName
                            + " severity=" + F(h0.Severity)
                            + " resistance=" + F(h0.Resistance));
                    }
                    else
                    {
                        SubFail("pawn0 hediff missing after apply");
                    }
                }

                if (pawn1 == null)
                {
                    SubFail("pawn1 missing");
                }
                else
                {
                    bool applied1 = AsfrApi.Apply(
                        pawn1,
                        "MEASFR_Ice",
                        1.00f,
                        AsfrSolidificationRules.SourceOtherKey,
                        true);
                    SubCheck("pawn1 apply Ice 1.00", applied1);
                    SubCheck("pawn1 fully sealed", AsfrApi.IsFullySealed(pawn1));
                    Hediff_AsfrSolidification h1;
                    if (AsfrApi.TryGet(pawn1, out h1) && h1 != null)
                    {
                        Info("sub8 pawn1 applied id=" + pawn1.thingIDNumber
                            + " material=" + h1.MaterialDefName
                            + " severity=" + F(h1.Severity)
                            + " events=" + h1.Events.Count);
                    }
                    else
                    {
                        SubFail("pawn1 hediff missing after apply");
                    }
                }

                if (pawn2 == null)
                {
                    SubFail("pawn2 missing");
                }
                else
                {
                    bool applied2 = AsfrApi.Apply(
                        pawn2,
                        AsfrSolidificationRules.DefaultMaterialDefName,
                        1.00f,
                        AsfrSolidificationRules.SourceOtherKey,
                        true);
                    SubCheck("pawn2 apply Marble 1.00", applied2);
                    SubCheck("pawn2 fully sealed before antidote", AsfrApi.IsFullySealed(pawn2));
                    bool startedRecovery = AsfrApi.BeginAntidoteRecovery(pawn2);
                    SubCheck("pawn2 BeginAntidoteRecovery", startedRecovery);
                    SubCheck("pawn2 recovering", AsfrApi.IsRecovering(pawn2));
                    Hediff_AsfrSolidification h2;
                    if (AsfrApi.TryGet(pawn2, out h2) && h2 != null)
                    {
                        Info("sub8 pawn2 applied id=" + pawn2.thingIDNumber
                            + " severity=" + F(h2.Severity)
                            + " recoveryEndTick=" + GetIntField(recoveryEndTickField, h2));
                    }
                    else
                    {
                        SubFail("pawn2 hediff missing after apply");
                    }
                }

                if (floraPlant == null || floraPlant.Destroyed || !floraPlant.Spawned)
                {
                    SubFail("flora missing before reload setup");
                }

                prepareStartTick = now;
                phase = Phase.PrepareWait;
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
                phase = Phase.SaveAndFinish;
            }
        }

        private static void TickPrepareWait(int now)
        {
            int elapsed = now - prepareStartTick;
            if (elapsed > PrepareTimeoutTicks)
            {
                SubFail("prepare wait timeout elapsed=" + elapsed);
                phase = Phase.SaveAndFinish;
                return;
            }

            if (elapsed >= PrepareWaitTicks)
            {
                phase = Phase.SaveAndFinish;
            }
        }

        private static void RunSaveAndFinish()
        {
            try
            {
                SaveCore();
            }
            catch (Exception ex)
            {
                SubFail("exception " + ExText(ex));
            }

            EndSub();
            string result = subFailCount > 0 ? "FAIL" : "PASS";
            phase = Phase.Done;
            FinishSuite(result, "fail=" + subFailCount + " skip=" + subSkipCount);
        }

        private static void SaveCore()
        {
            int now = Now();
            int pawn0Id = pawn0 != null ? pawn0.thingIDNumber : -1;
            int pawn1Id = pawn1 != null ? pawn1.thingIDNumber : -1;
            int pawn2Id = pawn2 != null ? pawn2.thingIDNumber : -1;
            float pawn0Severity = 0f;
            float pawn0Resistance = 0f;
            int pawn0Events = 0;
            int pawn1Events = 0;
            float pawn2Severity = 0f;
            int pawn2RecoveryEndTick = -1;
            if (pawn0 != null)
            {
                Hediff_AsfrSolidification h0;
                if (AsfrApi.TryGet(pawn0, out h0) && h0 != null)
                {
                    pawn0Severity = h0.Severity;
                    pawn0Resistance = h0.Resistance;
                    pawn0Events = h0.Events.Count;
                    SubCheck(
                        "pawn0 state Obsidian",
                        string.Equals(h0.MaterialDefName, "MEASFR_Obsidian", StringComparison.Ordinal));
                    SubCheck("pawn0 still tend-cooldown", !h0.TendableNow(false));
                }
                else
                {
                    SubFail("pawn0 hediff missing at save");
                }
            }

            if (pawn1 != null)
            {
                Hediff_AsfrSolidification h1;
                if (AsfrApi.TryGet(pawn1, out h1) && h1 != null)
                {
                    pawn1Events = h1.Events.Count;
                    SubCheck(
                        "pawn1 state Ice sealed",
                        string.Equals(h1.MaterialDefName, "MEASFR_Ice", StringComparison.Ordinal)
                            && h1.IsFullySealed);
                }
                else
                {
                    SubFail("pawn1 hediff missing at save");
                }
            }

            if (pawn2 != null)
            {
                Hediff_AsfrSolidification h2;
                if (AsfrApi.TryGet(pawn2, out h2) && h2 != null)
                {
                    pawn2Severity = h2.Severity;
                    pawn2RecoveryEndTick = GetIntField(recoveryEndTickField, h2);
                    SubCheck(
                        "pawn2 state Marble recovering",
                        string.Equals(
                            h2.MaterialDefName,
                            AsfrSolidificationRules.DefaultMaterialDefName,
                            StringComparison.Ordinal)
                            && h2.IsRecovering
                            && !h2.IsFullySealed);
                }
                else
                {
                    SubFail("pawn2 hediff missing at save");
                }
            }

            int floraNext = -1;
            if (floraPlant != null
                && !floraPlant.Destroyed
                && floraPlant.Spawned
                && floraPlant.Map != null)
            {
                Comp_AsfrPetrifyingFlora floraComp = floraPlant.GetComp<Comp_AsfrPetrifyingFlora>();
                floraNext = GetFloraNextTriggerTick(floraComp);
                if (floraNext <= now)
                {
                    SubFail("flora cooldown expired at save next=" + floraNext + " now=" + now);
                }
            }
            else
            {
                SubFail("flora missing at save");
            }

            int savedTick = now;
            string markerPath;
            bool markerWritten = false;
            if (!TryGetMarkerPath(out markerPath))
            {
                SubFail("marker path is not under SandboxSave");
            }
            else
            {
                List<string> lines = new List<string>();
                lines.Add("savedTick=" + savedTick.ToString(CultureInfo.InvariantCulture));
                lines.Add("pawn0Id=" + pawn0Id.ToString(CultureInfo.InvariantCulture));
                lines.Add("pawn0Severity=" + pawn0Severity.ToString("R", CultureInfo.InvariantCulture));
                lines.Add("pawn0Resistance=" + pawn0Resistance.ToString("R", CultureInfo.InvariantCulture));
                lines.Add("pawn0Events=" + pawn0Events.ToString(CultureInfo.InvariantCulture));
                lines.Add("pawn1Id=" + pawn1Id.ToString(CultureInfo.InvariantCulture));
                lines.Add("pawn1Events=" + pawn1Events.ToString(CultureInfo.InvariantCulture));
                lines.Add("pawn2Id=" + pawn2Id.ToString(CultureInfo.InvariantCulture));
                lines.Add("pawn2Severity=" + pawn2Severity.ToString("R", CultureInfo.InvariantCulture));
                lines.Add("pawn2RecoveryEndTick=" + pawn2RecoveryEndTick.ToString(CultureInfo.InvariantCulture));
                lines.Add("floraId=" + floraId.ToString(CultureInfo.InvariantCulture));
                lines.Add("floraNextTriggerTick=" + floraNext.ToString(CultureInfo.InvariantCulture));
                File.WriteAllLines(markerPath, lines.ToArray());
                markerWritten = true;
                Info("sub8 markerWritten=" + markerPath
                    + " savedTick=" + savedTick
                    + " pawn0=" + pawn0Id + "/sev=" + F(pawn0Severity) + "/res=" + F(pawn0Resistance) + "/events=" + pawn0Events
                    + " pawn1=" + pawn1Id + "/events=" + pawn1Events
                    + " pawn2=" + pawn2Id + "/sev=" + F(pawn2Severity) + "/end=" + pawn2RecoveryEndTick
                    + " flora=" + floraId + "/next=" + floraNext);
            }

            bool saveWritten = false;
            try
            {
                GameDataSaveLoader.SaveGame(SaveName);
                string savePath = SavePath;
                saveWritten = !string.IsNullOrEmpty(savePath)
                    && File.Exists(savePath)
                    && new FileInfo(savePath).Length > 0;
                SubCheck("save file written " + savePath, saveWritten);
                Info("sub8 saveAttempt path=" + savePath + " exists=" + saveWritten);
            }
            catch (Exception ex)
            {
                SubFail("SaveGame threw " + ExText(ex));
            }

            Info("sub8 markerWritten=" + markerWritten + " saveWritten=" + saveWritten);
        }

        private static void RunReloadVerify()
        {
            try
            {
                string markerPath;
                if (!TryGetMarkerPath(out markerPath))
                {
                    FailReload("marker path is not under SandboxSave");
                    return;
                }

                if (!File.Exists(markerPath))
                {
                    FailReload("marker missing " + markerPath);
                    return;
                }

                Dictionary<string, string> values = ReadMarker(markerPath);
                if (values == null)
                {
                    FailReload("marker unreadable");
                    return;
                }

                int savedTick;
                int pawn0Id;
                int pawn1Id;
                int pawn2Id;
                int floraIdMarker;
                int pawn0Events;
                int pawn1Events;
                int pawn2EndTick;
                int floraNext;
                float pawn0Sev;
                float pawn0Res;
                float pawn2Sev;
                if (!TryGetInt(values, "savedTick", out savedTick)
                    || !TryGetInt(values, "pawn0Id", out pawn0Id)
                    || !TryGetFloat(values, "pawn0Severity", out pawn0Sev)
                    || !TryGetFloat(values, "pawn0Resistance", out pawn0Res)
                    || !TryGetInt(values, "pawn0Events", out pawn0Events)
                    || !TryGetInt(values, "pawn1Id", out pawn1Id)
                    || !TryGetInt(values, "pawn1Events", out pawn1Events)
                    || !TryGetInt(values, "pawn2Id", out pawn2Id)
                    || !TryGetFloat(values, "pawn2Severity", out pawn2Sev)
                    || !TryGetInt(values, "pawn2RecoveryEndTick", out pawn2EndTick)
                    || !TryGetInt(values, "floraId", out floraIdMarker)
                    || !TryGetInt(values, "floraNextTriggerTick", out floraNext))
                {
                    FailReload("marker missing or invalid keys");
                    return;
                }

                if (!EnsureSolidificationFields() || !EnsureFloraField())
                {
                    FailReload("reflection fields missing");
                    return;
                }

                Map mapArg = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                if (mapArg == null)
                {
                    FailReload("map missing after load");
                    return;
                }

                int now = Now();
                InfoReload("verify begin savedTick=" + savedTick
                    + " now=" + now
                    + " elapsed=" + (now - savedTick)
                    + " marker pawn0=" + pawn0Id + "/" + F(pawn0Sev) + "/" + F(pawn0Res) + "/" + pawn0Events
                    + " pawn1=" + pawn1Id + "/" + pawn1Events
                    + " pawn2=" + pawn2Id + "/" + F(pawn2Sev) + "/" + pawn2EndTick
                    + " flora=" + floraIdMarker + "/" + floraNext
                    + " sealEvents=" + reloadSealCount);

                if (pawn0Id <= 0)
                {
                    ReloadFailCheck("pawn0 marker missing id=" + pawn0Id);
                }
                else
                {
                    Pawn p0 = FindPawnById(mapArg, pawn0Id);
                    if (p0 == null)
                    {
                        ReloadFailCheck("pawn0 found id=" + pawn0Id);
                    }
                    else
                    {
                        Hediff_AsfrSolidification h0;
                        bool has0 = AsfrApi.TryGet(p0, out h0) && h0 != null;
                        ReloadCheck("pawn0 hediff present", has0);
                        if (has0)
                        {
                            ReloadCheck(
                                "pawn0 material Obsidian",
                                string.Equals(h0.MaterialDefName, "MEASFR_Obsidian", StringComparison.Ordinal));
                            float severityDelta = h0.Severity - pawn0Sev;
                            ReloadCheck(
                                "pawn0 severity near saved delta=" + F(severityDelta)
                                    + " saved=" + F(pawn0Sev) + " now=" + F(h0.Severity),
                                severityDelta >= -0.005f && severityDelta <= 0.02f);
                            ReloadCheck(
                                "pawn0 resistance within 0.01 saved=" + F(pawn0Res) + " now=" + F(h0.Resistance),
                                Mathf.Abs(h0.Resistance - pawn0Res) <= 0.01f);
                            ReloadCheck("pawn0 tend cooldown preserved", !h0.TendableNow(false));
                            ReloadCheck(
                                "pawn0 events count saved=" + pawn0Events + " now=" + h0.Events.Count,
                                h0.Events.Count == pawn0Events);
                            InfoReload("pawn0 material=" + h0.MaterialDefName
                                + " severity=" + F(h0.Severity)
                                + " resistance=" + F(h0.Resistance)
                                + " tendable=" + h0.TendableNow(false)
                                + " events=" + h0.Events.Count
                                + " recovering=" + h0.IsRecovering);
                        }
                    }
                }

                if (pawn1Id <= 0)
                {
                    ReloadFailCheck("pawn1 marker missing id=" + pawn1Id);
                }
                else
                {
                    Pawn p1 = FindPawnById(mapArg, pawn1Id);
                    if (p1 == null)
                    {
                        ReloadFailCheck("pawn1 found id=" + pawn1Id);
                    }
                    else
                    {
                        Hediff_AsfrSolidification h1;
                        bool has1 = AsfrApi.TryGet(p1, out h1) && h1 != null;
                        ReloadCheck("pawn1 hediff present", has1);
                        Comp_MindExpansion comp1 = p1.GetComp<Comp_MindExpansion>();
                        if (has1)
                        {
                            ReloadCheck(
                                "pawn1 material Ice",
                                string.Equals(h1.MaterialDefName, "MEASFR_Ice", StringComparison.Ordinal));
                            ReloadCheck(
                                "pawn1 fully sealed",
                                h1.IsFullySealed && AsfrApi.IsFullySealed(p1));
                            ReloadCheck("pawn1 comp present", comp1 != null);
                            if (comp1 != null)
                            {
                                ReloadCheck("pawn1 IsActionRestricted true", comp1.IsActionRestricted);
                                ReloadCheck("pawn1 IsLucidObserver true", comp1.IsLucidObserver);
                            }

                            ReloadCheck(
                                "pawn1 events count saved=" + pawn1Events + " now=" + h1.Events.Count,
                                h1.Events.Count == pawn1Events);
                            InfoReload("pawn1 material=" + h1.MaterialDefName
                                + " sealed=" + h1.IsFullySealed
                                + " restricted=" + (comp1 != null && comp1.IsActionRestricted)
                                + " lucid=" + (comp1 != null && comp1.IsLucidObserver)
                                + " events=" + h1.Events.Count
                                + " downed=" + p1.Downed);
                        }
                    }
                }

                ReloadCheck(
                    "reloadSealCount == 0 (no duplicate OnSurfaceSealed)",
                    reloadSealCount == 0);

                if (pawn2Id <= 0)
                {
                    ReloadFailCheck("pawn2 marker missing id=" + pawn2Id);
                }
                else
                {
                    Pawn p2 = FindPawnById(mapArg, pawn2Id);
                    if (p2 == null)
                    {
                        ReloadFailCheck("pawn2 found id=" + pawn2Id);
                    }
                    else
                    {
                        Hediff_AsfrSolidification h2;
                        bool has2 = AsfrApi.TryGet(p2, out h2) && h2 != null;
                        ReloadCheck("pawn2 hediff present", has2);
                        if (has2)
                        {
                            ReloadCheck(
                                "pawn2 material Marble",
                                string.Equals(
                                    h2.MaterialDefName,
                                    AsfrSolidificationRules.DefaultMaterialDefName,
                                    StringComparison.Ordinal));
                            ReloadCheck(
                                "pawn2 recovering",
                                h2.IsRecovering && AsfrApi.IsRecovering(p2));
                            ReloadCheck(
                                "pawn2 not fully sealed",
                                !h2.IsFullySealed && !AsfrApi.IsFullySealed(p2));
                            ReloadCheck(
                                "pawn2 severity <= saved+0.01 saved=" + F(pawn2Sev) + " now=" + F(h2.Severity),
                                h2.Severity <= pawn2Sev + 0.01f);
                            int endTick = GetIntField(recoveryEndTickField, h2);
                            ReloadCheck(
                                "pawn2 recoveryEndTick matches saved=" + pawn2EndTick + " now=" + endTick,
                                endTick == pawn2EndTick);
                            InfoReload("pawn2 material=" + h2.MaterialDefName
                                + " severity=" + F(h2.Severity)
                                + " recovering=" + h2.IsRecovering
                                + " sealed=" + h2.IsFullySealed
                                + " endTick=" + endTick);
                        }
                    }
                }

                if (floraIdMarker <= 0)
                {
                    ReloadFailCheck("flora marker missing id=" + floraIdMarker);
                }
                else
                {
                    Thing foundThing = FindThingOnMap(mapArg, floraIdMarker);
                    Plant plant = foundThing as Plant;
                    bool plantOk = plant != null
                        && !plant.Destroyed
                        && plant.Spawned
                        && plant.Map == mapArg;
                    ReloadCheck("flora spawned on map", plantOk);
                    if (plantOk)
                    {
                        Comp_AsfrPetrifyingFlora floraComp = plant.GetComp<Comp_AsfrPetrifyingFlora>();
                        ReloadCheck("flora comp present", floraComp != null);
                        if (floraComp != null)
                        {
                            int next = GetFloraNextTriggerTick(floraComp);
                            ReloadCheck(
                                "flora nextTriggerTick matches saved=" + floraNext + " nowTick=" + next,
                                next == floraNext);
                            ReloadCheck("flora nextTriggerTick > now", next > now);
                            string inspect = floraComp.CompInspectStringExtra() ?? string.Empty;
                            string armed = MindExpansionText.T("MEASFR_Flora_Inspect_Armed") ?? string.Empty;
                            int hours = Mathf.CeilToInt(
                                Mathf.Max(0, next - now) / (float)AsfrSolidificationRules.TicksPerHour);
                            string expectedCooldown = MindExpansionText.T(
                                "MEASFR_Flora_Inspect_Cooldown",
                                hours) ?? string.Empty;
                            ReloadCheck(
                                "flora inspect shows cooldown",
                                !string.IsNullOrEmpty(inspect)
                                    && !string.Equals(inspect, armed, StringComparison.Ordinal)
                                    && string.Equals(inspect, expectedCooldown, StringComparison.Ordinal));
                            InfoReload("flora nextTriggerTick=" + next
                                + " now=" + now
                                + " inspect=" + inspect
                                + " expectedCooldown=" + expectedCooldown);
                        }
                    }
                }

                if (reloadCheckFailures > 0)
                {
                    FailReload("checksFailed=" + reloadCheckFailures);
                }
                else
                {
                    reloadCompleted = true;
                    reloadPhase = ReloadPhase.Done;
                    InfoReload("summary checksFailed=0");
                    InfoReload("RESULT=PASS");
                    SmokeRunner.EndM2Reload();
                }
            }
            catch (Exception ex)
            {
                FailReload("exception " + ExText(ex));
            }
        }

        private static void ReloadCheck(string label, bool condition)
        {
            if (condition)
            {
                InfoReload("check=PASS " + label);
            }
            else
            {
                ReloadFailCheck(label);
            }
        }

        private static void ReloadFailCheck(string label)
        {
            reloadCheckFailures++;
            Log.Error(ReloadPrefix + "FAIL " + label);
        }

        private static void FailReload(string reason)
        {
            if (reloadCompleted)
            {
                return;
            }

            reloadCompleted = true;
            reloadPhase = ReloadPhase.Done;
            Log.Error(ReloadPrefix + "FAIL " + reason);
            Log.Error(ReloadPrefix + "RESULT=FAIL");
            SmokeRunner.EndM2Reload();
        }

        private static void BeginSub(string code, string name)
        {
            currentSubCode = code;
            currentSubName = name;
            currentSubOpen = true;
            currentSubFailed = false;
            currentSubSkipped = false;
            currentSubReason = "(none)";
            Info("BEGIN " + code + " " + name);
        }

        private static bool SubCheck(string label, bool condition)
        {
            if (!condition)
            {
                SubFail(label);
            }

            return condition;
        }

        private static void SubFail(string reason)
        {
            if (currentSubOpen && !currentSubFailed)
            {
                currentSubFailed = true;
                currentSubReason = reason;
            }

            Log.Error(Prefix + "FAIL " + currentSubCode + " " + currentSubName + " " + reason);
        }

        private static void SubGap(string reason)
        {
            Info("GAP " + currentSubCode + " " + currentSubName + " " + reason);
        }

        private static void SubSkip(string reason)
        {
            if (!currentSubFailed)
            {
                currentSubSkipped = true;
                currentSubReason = reason;
            }

            SubGap(reason);
        }

        private static void EndSub()
        {
            if (!currentSubOpen)
            {
                return;
            }

            currentSubOpen = false;
            bool failedNow = currentSubFailed;
            if (failedNow)
            {
                subFailCount++;
            }
            else if (currentSubSkipped)
            {
                subSkipCount++;
            }
            else
            {
                subPassCount++;
            }

            string state = failedNow ? "FAIL" : (currentSubSkipped ? "SKIP" : "PASS");
            string line = Prefix + currentSubCode + "=" + state + " (" + currentSubName + ")"
                + (failedNow || currentSubSkipped ? " reason=" + currentSubReason : string.Empty);
            if (failedNow)
            {
                Log.Error(line);
            }
            else
            {
                Log.Message(line);
            }
        }

        private static void HandleException(Exception ex)
        {
            if (finished)
            {
                return;
            }

            string detail = ExText(ex);
            if (currentSubOpen)
            {
                SubFail("exception " + detail);
                EndSub();
            }

            Log.Error(Prefix + "FATAL exception phase=" + phase + " " + detail);
            FinishSuite("FAIL", "exception: " + detail);
        }

        private static void FinishSuite(string result, string reason)
        {
            if (finished)
            {
                return;
            }

            if (currentSubOpen)
            {
                SubFail("aborted: " + reason);
                EndSub();
            }

            if (subFailCount > 0)
            {
                result = "FAIL";
            }

            finished = true;
            Active = false;
            phase = Phase.Done;
            if (sealListenerArmed)
            {
                MindExpansionEvents.OnSurfaceSealed -= OnSurfaceSealed;
                sealListenerArmed = false;
            }

            Info("summary pass=" + subPassCount
                + " fail=" + subFailCount
                + " skip=" + subSkipCount
                + " reason=" + (reason ?? "(none)"));
            if (result == "FAIL")
            {
                Log.Error(Prefix + "RESULT=FAIL");
            }
            else
            {
                Info("RESULT=" + result);
            }

            SmokeRunner.EndM2Suite();
        }

        private static bool EnsureFloraField()
        {
            if (floraNextTriggerField == null)
            {
                floraNextTriggerField = typeof(Comp_AsfrPetrifyingFlora).GetField(
                    "nextTriggerTick",
                    BindingFlags.Instance | BindingFlags.NonPublic);
            }

            return floraNextTriggerField != null;
        }

        private static bool EnsureSolidificationFields()
        {
            if (lastTendTickField == null)
            {
                lastTendTickField = typeof(Hediff_AsfrSolidification).GetField(
                    "lastTendTick",
                    BindingFlags.Instance | BindingFlags.NonPublic);
            }

            if (recoveryEndTickField == null)
            {
                recoveryEndTickField = typeof(Hediff_AsfrSolidification).GetField(
                    "recoveryEndTick",
                    BindingFlags.Instance | BindingFlags.NonPublic);
            }

            return lastTendTickField != null && recoveryEndTickField != null;
        }

        private static int GetIntField(FieldInfo field, object target)
        {
            if (field == null || target == null)
            {
                return -1;
            }

            object value = field.GetValue(target);
            return value is int ? (int)value : -1;
        }

        private static int GetFloraNextTriggerTick(Comp_AsfrPetrifyingFlora comp)
        {
            if (comp == null || !EnsureFloraField())
            {
                return -1;
            }

            return GetIntField(floraNextTriggerField, comp);
        }

        private static void RemoveHediffIfPresent(Pawn target, string tag)
        {
            if (target == null)
            {
                return;
            }

            Hediff_AsfrSolidification h;
            if (!AsfrApi.TryGet(target, out h))
            {
                return;
            }

            bool removed = AsfrApi.Remove(target);
            Info(tag + " cleanupRemove pawn=" + target.LabelShort + " ok=" + removed);
        }

        private static bool TeleportPawn(Pawn target, IntVec3 cell, Map mapArg)
        {
            if (target == null
                || mapArg == null
                || !cell.InBounds(mapArg)
                || !cell.Standable(mapArg))
            {
                return false;
            }

            target.Position = cell;
            target.Notify_Teleported(true, true);
            return true;
        }

        private static bool IsUsableCell(IntVec3 cell, Map mapArg)
        {
            return cell.InBounds(mapArg)
                && cell.Standable(mapArg)
                && cell.GetEdifice(mapArg) == null;
        }

        private static IntVec3 FindNearbyStandableCell(IntVec3 origin, Map mapArg)
        {
            if (mapArg == null)
            {
                return IntVec3.Invalid;
            }

            for (int i = 0; i < NearbyOffsets.Length; i++)
            {
                IntVec3 c = new IntVec3(
                    origin.x + NearbyOffsets[i].x,
                    0,
                    origin.z + NearbyOffsets[i].z);
                if (IsUsableCell(c, mapArg))
                {
                    return c;
                }
            }

            if (IsUsableCell(origin, mapArg))
            {
                return origin;
            }

            return IntVec3.Invalid;
        }

        private static Pawn FindPawnById(Map mapArg, int thingId)
        {
            if (mapArg == null || mapArg.mapPawns == null || thingId <= 0)
            {
                return null;
            }

            IReadOnlyList<Pawn> pawns = mapArg.mapPawns.AllPawnsSpawned;
            if (pawns == null)
            {
                return null;
            }

            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p != null && p.thingIDNumber == thingId)
                {
                    return p;
                }
            }

            return null;
        }

        private static Thing FindThingOnMap(Map mapArg, int thingId)
        {
            if (mapArg == null
                || mapArg.listerThings == null
                || mapArg.listerThings.AllThings == null
                || thingId <= 0)
            {
                return null;
            }

            List<Thing> all = mapArg.listerThings.AllThings;
            for (int i = 0; i < all.Count; i++)
            {
                Thing t = all[i];
                if (t != null && t.thingIDNumber == thingId)
                {
                    return t;
                }
            }

            return null;
        }

        private static Dictionary<string, string> ReadMarker(string path)
        {
            try
            {
                Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line))
                    {
                        continue;
                    }

                    int index = line.IndexOf('=');
                    if (index <= 0)
                    {
                        continue;
                    }

                    string key = line.Substring(0, index).Trim();
                    string value = line.Substring(index + 1).Trim();
                    if (key.Length > 0)
                    {
                        values[key] = value;
                    }
                }

                return values;
            }
            catch
            {
                return null;
            }
        }

        private static bool TryGetInt(Dictionary<string, string> values, string key, out int value)
        {
            value = 0;
            string raw;
            if (values == null || !values.TryGetValue(key, out raw) || string.IsNullOrEmpty(raw))
            {
                return false;
            }

            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryGetFloat(Dictionary<string, string> values, string key, out float value)
        {
            value = 0f;
            string raw;
            if (values == null || !values.TryGetValue(key, out raw) || string.IsNullOrEmpty(raw))
            {
                return false;
            }

            return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryGetMarkerPath(out string path)
        {
            path = null;
            try
            {
                if (!SmokeRunner.IsSandboxSavePathForVisual())
                {
                    return false;
                }

                string root = Path.GetFullPath(GenFilePaths.SaveDataFolderPath).TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                if (!string.Equals(
                    Path.GetFileName(root),
                    "SandboxSave",
                    StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                string full = Path.GetFullPath(Path.Combine(root, MarkerFileName));
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (!string.Equals(Path.GetFileName(full), MarkerFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                path = full;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ActiveLanguageFolder()
        {
            try
            {
                if (LanguageDatabase.activeLanguage != null
                    && !string.IsNullOrEmpty(LanguageDatabase.activeLanguage.folderName))
                {
                    return LanguageDatabase.activeLanguage.folderName;
                }
            }
            catch
            {
                // ignored
            }

            return "(none)";
        }

        private static bool IsChineseLanguage()
        {
            return ActiveLanguageFolder().IndexOf("Chinese", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool CapacitiesNearBaseline()
        {
            if (pawn0 == null)
            {
                return false;
            }

            float moving = Level(pawn0, PawnCapacityDefOf.Moving);
            float manipulation = Level(pawn0, PawnCapacityDefOf.Manipulation);
            float talking = Level(pawn0, PawnCapacityDefOf.Talking);
            float consciousness = Level(pawn0, PawnCapacityDefOf.Consciousness);
            return Near(moving, baseMoving, 0.03f)
                && Near(manipulation, baseManipulation, 0.03f)
                && Near(talking, baseTalking, 0.03f)
                && Near(consciousness, baseConsciousness, 0.03f);
        }

        private static float Level(Pawn target, PawnCapacityDef capacity)
        {
            if (target == null || target.health == null || target.health.capacities == null)
            {
                return 0f;
            }

            return target.health.capacities.GetLevel(capacity);
        }

        private static string DescribePawn(Pawn p)
        {
            if (p == null)
            {
                return "(null)";
            }

            return p.LabelShort + "#" + p.thingIDNumber + "@" + p.Position;
        }

        private static string ExText(Exception ex)
        {
            return ex == null ? "(null)" : ex.GetType().Name + ": " + ex.Message;
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : -1;
        }

        private static string F(float value)
        {
            return value.ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static string F3(float value)
        {
            return value.ToString("0.0000", CultureInfo.InvariantCulture);
        }

        private static bool Near(float actual, float expected, float tolerance)
        {
            return Mathf.Abs(actual - expected) <= tolerance;
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        public static void InfoReload(string message)
        {
            Log.Message(ReloadPrefix + message);
        }
    }

    public class Hediff_SmokeLucidOnly : HediffWithComps, IMindExpansionSymptom
    {
        public bool ProvidesLucidObserver
        {
            get { return true; }
        }

        public bool RestrictsAutonomousActions
        {
            get { return false; }
        }

        public bool ProvidesAbnormalActivity
        {
            get { return false; }
        }

        public int SymptomPriority
        {
            get { return 5; }
        }

        public string CurrentSituationMonologueKey
        {
            get { return null; }
        }

        public override void PostAdd(DamageInfo? dinfo)
        {
            base.PostAdd(dinfo);
            if (Scribe.mode == LoadSaveMode.Inactive)
            {
                MindExpansionApi.NotifySymptomStateChanged(pawn);
            }
        }

        public override void PostRemoved()
        {
            base.PostRemoved();
            if (Scribe.mode == LoadSaveMode.Inactive)
            {
                MindExpansionApi.NotifySymptomStateChanged(pawn);
            }
        }
    }

    public class Hediff_SmokeRestrictOnly : HediffWithComps, IMindExpansionSymptom
    {
        public bool ProvidesLucidObserver
        {
            get { return false; }
        }

        public bool RestrictsAutonomousActions
        {
            get { return true; }
        }

        public bool ProvidesAbnormalActivity
        {
            get { return false; }
        }

        public int SymptomPriority
        {
            get { return 5; }
        }

        public string CurrentSituationMonologueKey
        {
            get { return null; }
        }

        public override void PostAdd(DamageInfo? dinfo)
        {
            base.PostAdd(dinfo);
            if (Scribe.mode == LoadSaveMode.Inactive)
            {
                MindExpansionApi.NotifySymptomStateChanged(pawn);
            }
        }

        public override void PostRemoved()
        {
            base.PostRemoved();
            if (Scribe.mode == LoadSaveMode.Inactive)
            {
                MindExpansionApi.NotifySymptomStateChanged(pawn);
            }
        }
    }
}
