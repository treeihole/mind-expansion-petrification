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
    /// M3 small-item acceptance suite for the single-material (marble) petrifying
    /// grenade prototype. Three entry points:
    ///   -me-asfr-grenade           live new-game run: recipe/bench visibility, real
    ///                               equip + forced-target throw, disposable stack
    ///                               consumption, deterministic projectile blast matrix,
    ///                               stacking to materialization, save.
    ///   -me-asfr-grenade-reload    cold reload of that save; reloaded equipped stack
    ///                               is thrown until empty; ground stack survives intact.
    ///   -me-asfr-grenade-oldsave   loads a pre-grenade old save (copied into the
    ///                               sandbox by the QA harness) and verifies clean load.
    /// </summary>
    public static class AsfrGrenadeRunner
    {
        public const string Prefix = "[ASFR-Grenade] ";
        public const string ReloadPrefix = "[ASFR-GrenadeReload] ";
        public const string OldPrefix = "[ASFR-GrenadeOld] ";
        public const string SaveName = "ME_ASFR_Grenade";
        public const string MarkerFileName = "ME_ASFR_Grenade.marker";
        public const string OldSaveName = "ME_ASFR_Grenade_Old";

        private const float TimeoutSeconds = 600f;
        private const float Tolerance = 0.001f;
        private const float DelayedTolerance = 0.02f;
        private const float ExpectedDelta = AsfrSolidificationRules.GrenadeSeverityDelta; // 0.35
        private const float ExpectedRadius = AsfrSolidificationRules.GrenadeExplosionRadius; // 2.9

        public static bool Active;

        // -------------------------------------------------------------------------
        // Live run state
        // -------------------------------------------------------------------------
        private enum Phase
        {
            Setup,
            WaitMatrixStatue,
            WaitMatrix,
            VerifyMatrix,
            WaitStackSeal,
            VerifyStackSeal,
            WaitStackMaterialize,
            VerifyStackMaterialized,
            WaitRealThrow1,
            VerifyRealThrow1,
            WaitRealThrow2,
            VerifyRealThrow2,
            WaitRealThrowStable,
            SaveAndFinish,
            Done
        }

        private static bool finished;
        private static int passCount;
        private static int failCount;
        private static float startReal;
        private static Phase phase;
        private static int phaseStartTick;
        private static Map map;
        private static IntVec3 arena;

        private static readonly List<Pin> pins = new List<Pin>();
        private static readonly List<Pawn> testPawns = new List<Pawn>();
        private static bool pinningEnabled;

        private static Pawn worker;
        private static Pawn throwTarget;
        private static Pawn allyCenter;
        private static Pawn allyEast;
        private static Pawn allySouth;
        private static Pawn allyWest;
        private static Pawn sameCellA;
        private static Pawn sameCellB;
        private static Pawn preDamaged;
        private static Pawn minor;
        private static Pawn animal;
        private static Pawn mech;
        private static Pawn recovering;
        private static Pawn behindWall;
        private static Pawn outOfRange;
        private static Pawn statuePawn;
        private static Thing_AsfrLivingStatue statue;
        private static Thing_AsfrLivingStatue stackedStatue;
        private static Thing wallThing;
        private static Thing steelThing;
        private static int wallHpBefore;
        private static int steelHpBefore;
        private static float recoveringSeverityBefore;
        private static readonly List<Pawn> matrixValidTargets = new List<Pawn>();
        private static readonly List<Pawn> matrixSkippedTargets = new List<Pawn>();
        private static int visibleCellsExpected;
        private static int matrixDiagBefore;
        private static int stackDiagBefore;
        private static int realDiagBefore1;
        private static int realDiagBefore2;
        private static int stableDiag;
        private static float stableSeverity;
        private static int stableStartTick;

        private static ThingWithComps realStack;
        private static ThingWithComps groundStack;
        private static ThingWithComps equippedStack;
        private static Pawn reloadHolder;
        private static IntVec3 savedGroundCell;
        private static int savedGroundId;
        private static int savedEquippedId;
        private static int savedHolderId;
        private static int savedThrowTargetId;
        private static int savedPreDamagedId;
        private static int savedStackedStatueId;
        private static int savedStatueInnerId;

        private sealed class Pin
        {
            public Pawn Pawn;
            public IntVec3 Cell;
        }

        public static string SavePath { get { return GenFilePaths.FilePathForSavedGame(SaveName); } }
        public static string MarkerPath { get { return Path.Combine(GenFilePaths.SaveDataFolderPath, MarkerFileName); } }
        public static string OldSavePath { get { return GenFilePaths.FilePathForSavedGame(OldSaveName); } }

        // -------------------------------------------------------------------------
        // Live run
        // -------------------------------------------------------------------------
        public static void Begin()
        {
            Active = true;
            finished = false;
            passCount = 0;
            failCount = 0;
            startReal = Time.realtimeSinceStartup;
            pins.Clear();
            testPawns.Clear();
            pinningEnabled = false;
            map = null;
            ResetPawnReferences();
            matrixValidTargets.Clear();
            matrixSkippedTargets.Clear();
            AsfrGrenadeDiagnostics.Reset();
            phase = Phase.Setup;
            phaseStartTick = 0;
            arenaForceClearNeeded = false;
            Info("begin marble petrifying grenade acceptance (recipe + real throw + blast matrix + save)");
        }

        private static void ResetPawnReferences()
        {
            worker = allyCenter = allyEast = allySouth = allyWest = sameCellA = sameCellB = null;
            preDamaged = minor = animal = mech = recovering = behindWall = outOfRange = statuePawn = throwTarget = null;
            statue = stackedStatue = null;
            wallThing = steelThing = null;
            realStack = groundStack = equippedStack = null;
            reloadHolder = null;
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

            if (pinningEnabled)
            {
                PinTestPawns();
            }

            try
            {
                switch (phase)
                {
                    case Phase.Setup:
                        StepSetup();
                        break;
                    case Phase.WaitMatrixStatue:
                        StepWaitMatrixStatue();
                        break;
                    case Phase.WaitMatrix:
                        StepWaitMatrix();
                        break;
                    case Phase.VerifyMatrix:
                        StepVerifyMatrix();
                        break;
                    case Phase.WaitStackSeal:
                        StepWaitStackSeal();
                        break;
                    case Phase.VerifyStackSeal:
                        StepVerifyStackSeal();
                        break;
                    case Phase.WaitStackMaterialize:
                        StepWaitStackMaterialize();
                        break;
                    case Phase.VerifyStackMaterialized:
                        StepVerifyStackMaterialized();
                        break;
                    case Phase.WaitRealThrow1:
                        StepWaitRealThrow1();
                        break;
                    case Phase.VerifyRealThrow1:
                        StepVerifyRealThrow1();
                        break;
                    case Phase.WaitRealThrow2:
                        StepWaitRealThrow2();
                        break;
                    case Phase.VerifyRealThrow2:
                        StepVerifyRealThrow2();
                        break;
                    case Phase.WaitRealThrowStable:
                        StepWaitRealThrowStable();
                        break;
                    case Phase.SaveAndFinish:
                        StepSaveAndFinish();
                        break;
                }
            }
            catch (Exception ex)
            {
                Fail("exception in " + phase + ": " + ex.GetType().Name + ": " + ex.Message
                    + " | " + ex.StackTrace);
                Finish();
            }
        }

        public static void Update()
        {
            if (Active && !finished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static int Now()
        {
            return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
        }

        private static void SetPhase(Phase next)
        {
            phase = next;
            phaseStartTick = Now();
        }

        // -------------------------------------------------------------------------
        // Setup
        // -------------------------------------------------------------------------
        private static void StepSetup()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null || map.mapPawns == null || map.listerThings == null)
            {
                return;
            }

            VerifyDefinitionsAndRecipe();
            if (failCount > 0)
            {
                Finish();
                return;
            }

            if (!TryFindArenaCenter(out arena))
            {
                Fail("no clear 13x15 arena found near map center");
                Finish();
                return;
            }

            Info("arena center=" + arena + " mapIndex=" + map.Index + " mapUniqueId=" + map.uniqueID
                + " ticks=" + Now());

            PrepareArena();

            worker = SpawnColonist(arena + new IntVec3(0, 0, -8), true);
            allyCenter = SpawnColonist(arena, false);
            allyEast = SpawnColonist(arena + new IntVec3(1, 0, 0), false);
            allySouth = SpawnColonist(arena + new IntVec3(0, 0, -1), false);
            sameCellA = SpawnColonist(arena + new IntVec3(2, 0, 0), false);
            sameCellB = SpawnColonist(arena + new IntVec3(2, 0, 0), false);
            preDamaged = SpawnColonist(arena + new IntVec3(2, 0, -1), false);
            // Seventh valid adult: another same-faction ally standing west of the blast
            // center. (A hostile pawn next to allies would trigger JobDriver_Wait's
            // auto-melee before the burst, which is unrelated real damage.)
            allyWest = SpawnColonist(arena + new IntVec3(-1, 0, 0), false);
            minor = SpawnColonist(arena + new IntVec3(-2, 0, 0), false, 10f);
            recovering = SpawnColonist(arena + new IntVec3(-2, 0, -1), false);
            animal = SpawnAnimal(arena + new IntVec3(-1, 0, -2));
            mech = SpawnMechanoid(arena + new IntVec3(2, 0, 2));
            behindWall = SpawnColonist(arena + new IntVec3(0, 0, 2), false);
            outOfRange = SpawnColonist(arena + new IntVec3(0, 0, -4), false);
            statuePawn = SpawnColonist(arena + new IntVec3(-2, 0, 1), false);

            ThingDef wallDef = DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
            if (wallDef != null)
            {
                wallThing = GenSpawn.Spawn(
                    ThingMaker.MakeThing(wallDef, ThingDefOf.Steel),
                    arena + new IntVec3(0, 0, 1),
                    map);
            }

            Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
            steel.stackCount = 10;
            steelThing = GenSpawn.Spawn(steel, arena + new IntVec3(1, 0, -1), map);

            Check("setup: an eligible adult worker/thrower exists",
                worker != null && worker.Spawned && MindExpansionEligibility.IsEligibleAdult(worker)
                && !worker.Dead && !worker.Downed);
            if (worker == null)
            {
                Finish();
                return;
            }

            Check("setup: all valid matrix adults spawned at their exact cells",
                allyCenter != null && allyCenter.Position == arena
                && allyEast != null && allyEast.Position == arena + new IntVec3(1, 0, 0)
                && allySouth != null && allySouth.Position == arena + new IntVec3(0, 0, -1)
                && sameCellA != null && sameCellA.Position == arena + new IntVec3(2, 0, 0)
                && sameCellB != null && sameCellB.Position == arena + new IntVec3(2, 0, 0)
                && sameCellA != sameCellB
                && preDamaged != null && preDamaged.Position == arena + new IntVec3(2, 0, -1)
                && allyWest != null && allyWest.Position == arena + new IntVec3(-1, 0, 0)
                && behindWall != null && behindWall.Position == arena + new IntVec3(0, 0, 2)
                && outOfRange != null && outOfRange.Position == arena + new IntVec3(0, 0, -4)
                && statuePawn != null && statuePawn.Position == arena + new IntVec3(-2, 0, 1)
                && minor != null && minor.Position == arena + new IntVec3(-2, 0, 0)
                && animal != null && animal.Spawned
                && mech != null && mech.Spawned
                && recovering != null && recovering.Position == arena + new IntVec3(-2, 0, -1));
            Check("setup: solid steel wall spawned on the north cell",
                wallThing != null && wallThing.Spawned && wallThing.def.defName == "Wall"
                && wallThing.Position == arena + new IntVec3(0, 0, 1));
            Check("setup: 10 steel items placed inside the future blast radius",
                steelThing != null && steelThing.Spawned && steelThing.stackCount == 10);

            Check("setup: target classes are what they claim (adult / minor / animal / mechanoid)",
                allyCenter != null && MindExpansionEligibility.IsEligibleAdult(allyCenter)
                && allyEast != null && MindExpansionEligibility.IsEligibleAdult(allyEast)
                && allySouth != null && MindExpansionEligibility.IsEligibleAdult(allySouth)
                && sameCellA != null && MindExpansionEligibility.IsEligibleAdult(sameCellA)
                && sameCellB != null && MindExpansionEligibility.IsEligibleAdult(sameCellB)
                && preDamaged != null && MindExpansionEligibility.IsEligibleAdult(preDamaged)
                && behindWall != null && MindExpansionEligibility.IsEligibleAdult(behindWall)
                && outOfRange != null && MindExpansionEligibility.IsEligibleAdult(outOfRange)
                && minor != null && !MindExpansionEligibility.IsEligibleAdult(minor)
                && animal != null && animal.RaceProps != null && !animal.RaceProps.Humanlike
                && mech != null && mech.RaceProps != null && mech.RaceProps.IsMechanoid);
            Check("setup: west ally is an eligible adult of the thrower's own faction",
                allyWest != null && MindExpansionEligibility.IsEligibleAdult(allyWest)
                && allyWest.Faction == Faction.OfPlayer);
            Check("setup: same-faction allies confirm friendly fire applies consistently",
                allyCenter != null && allyEast != null && allySouth != null
                && allyCenter.Faction == Faction.OfPlayer && allyEast.Faction == Faction.OfPlayer
                && allySouth.Faction == Faction.OfPlayer && worker.Faction == Faction.OfPlayer);

            // Existing partial course: 0.40 -> after one burst 0.75 -> after a second burst 1.00 (materialize).
            bool preOk = preDamaged != null && AsfrApi.Apply(
                preDamaged, "MEASFR_Marble", 0.40f, AsfrSolidificationRules.SourceDebugKey, true);
            Check("setup: pre-damaged ally starts at 40% solidification (debug fixture)",
                preOk && HasSeverity(preDamaged, 0.40f));

            // Recovering target: fully sealed, then antidote recovery begins immediately so the
            // deferred materialization sees IsRecovering and keeps the pawn on the map.
            bool recOk = recovering != null && AsfrApi.Apply(
                recovering, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true)
                && AsfrApi.BeginAntidoteRecovery(recovering);
            Hediff_AsfrSolidification recSolid = null;
            recoveringSeverityBefore = recOk && AsfrApi.TryGet(recovering, out recSolid)
                ? recSolid.Severity
                : -1f;
            Check("setup: recovering target is fully sealed, in antidote recovery and still spawned",
                recOk && AsfrApi.IsRecovering(recovering) && recovering.Spawned
                && recoveringSeverityBefore > 0.5f);

            bool statueOk = statuePawn != null && AsfrApi.Apply(
                statuePawn, "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true)
                && AsfrApi.IsFullySealed(statuePawn);
            Check("setup: statue fixture is fully sealed before deferred materialization", statueOk);

            Check("setup: solid wall blocks GenSight.LineOfSight to the behind-wall ally",
                behindWall != null && wallThing != null
                && !GenSight.LineOfSight(arena, behindWall.Position, map));
            Check("setup: same-cell pair is inside the 2.9 blast radius",
                sameCellA != null && Distance(sameCellA.Position, arena) <= ExpectedRadius
                && sameCellB != null && Distance(sameCellB.Position, arena) <= ExpectedRadius);
            Check("setup: out-of-range ally is outside the 2.9 blast radius",
                outOfRange != null && Distance(outOfRange.Position, arena) > ExpectedRadius);

            matrixValidTargets.Clear();
            matrixValidTargets.Add(allyCenter);
            matrixValidTargets.Add(allyEast);
            matrixValidTargets.Add(allySouth);
            matrixValidTargets.Add(sameCellA);
            matrixValidTargets.Add(sameCellB);
            matrixValidTargets.Add(preDamaged);
            matrixValidTargets.Add(allyWest);

            matrixSkippedTargets.Clear();
            matrixSkippedTargets.Add(minor);
            matrixSkippedTargets.Add(animal);
            matrixSkippedTargets.Add(mech);
            matrixSkippedTargets.Add(recovering);
            matrixSkippedTargets.RemoveAll(p => p == null);

            if (matrixValidTargets.Any(p => p == null) || matrixSkippedTargets.Count != 4)
            {
                Fail("setup: missing matrix target (valid=" + matrixValidTargets.Count + ", skipped="
                    + matrixSkippedTargets.Count + ")");
                Finish();
                return;
            }

            visibleCellsExpected = CountVisibleCells(arena, ExpectedRadius);
            Check("setup: all valid targets are inside the radius and in GenSight line of sight",
                matrixValidTargets.All(p => Distance(p.Position, arena) <= ExpectedRadius
                    && GenSight.LineOfSight(arena, p.Position, map)));
            Check("setup: behind-wall ally is inside radius yet hidden by the wall",
                Distance(behindWall.Position, arena) <= ExpectedRadius
                && !GenSight.LineOfSight(arena, behindWall.Position, map));

            wallHpBefore = wallThing != null ? wallThing.HitPoints : -1;
            steelHpBefore = steelThing != null ? steelThing.HitPoints : -1;
            Info("matrix expectation: validTargets=" + matrixValidTargets.Count
                + " skipped=" + matrixSkippedTargets.Count + " visibleCells=" + visibleCellsExpected
                + " cellsInRadius=" + GenRadial.NumCellsInRadius(ExpectedRadius));

            pinningEnabled = true;
            SetPhase(Phase.WaitMatrixStatue);
        }

        // -------------------------------------------------------------------------
        // XML def + recipe + workbench visibility contract
        // -------------------------------------------------------------------------
        private static void VerifyDefinitionsAndRecipe()
        {
            ThingDef gdef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.GrenadeDefName);
            ThingDef pdef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.GrenadeProjectileDefName);
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(
                AsfrSolidificationRules.GrenadeRecipeDefName);
            Check("defs: weapon, projectile and recipe ThingDefs/RecipeDef exist",
                gdef != null && pdef != null && recipe != null);
            if (gdef == null || pdef == null || recipe == null)
            {
                return;
            }

            Check("defs: single-material scope only: exactly 2 grenade ThingDefs (weapon+projectile) and 1 grenade RecipeDef",
                DefDatabase<ThingDef>.AllDefsListForReading.Count(d => d != null && d.defName != null
                    && d.defName.IndexOf("PetrifyingGrenade", StringComparison.Ordinal) >= 0) == 2
                && DefDatabase<RecipeDef>.AllDefsListForReading.Count(r => r != null && r.products != null
                    && r.products.Any(p => p != null && p.thingDef != null
                        && p.thingDef.defName == AsfrSolidificationRules.GrenadeDefName)) == 1);

            Check("weapon def: ordinary equippable single-shot grenade weapon (category Item, Primary, Ranged, stackLimit 1 / capacity 1, Grenades category)",
                gdef.category == ThingCategory.Item
                && gdef.equipmentType == EquipmentType.Primary
                && gdef.stackLimit == AsfrSolidificationRules.GrenadeStackLimit && gdef.stackLimit == 1
                && AsfrSolidificationRules.GrenadeAmmoCapacity == 1
                && gdef.Verbs != null && gdef.Verbs.Count == 1
                && gdef.thingCategories != null && gdef.thingCategories.Any(c => c != null && c.defName == "Grenades")
                && gdef.weaponClasses != null && gdef.weaponClasses.Any(c => c != null && c.defName == "Ranged"));
            VerbProperties vp = gdef.Verbs != null && gdef.Verbs.Count > 0 ? gdef.Verbs[0] : null;
            Check("weapon verb: custom Verb_AsfrPetrifyingGrenade launches MEASFR_Proj_PetrifyingGrenade at range 12.9 / warmup 1.5 with standard location targeting",
                vp != null && vp.verbClass == typeof(Verb_AsfrPetrifyingGrenade)
                && vp.defaultProjectile == pdef
                && vp.hasStandardCommand
                && vp.targetParams != null && vp.targetParams.canTargetLocations
                && Math.Abs(vp.range - 12.9f) < 0.001f
                && Math.Abs(vp.warmupTime - 1.5f) < 0.001f
                && vp.soundCast != null);
            if (vp != null)
            {
                Info("weapon verb probe: forcedMissRadius=" + vp.ForcedMissRadius.ToString("0.00", CultureInfo.InvariantCulture)
                    + " label=" + vp.label + " soundCast=" + (vp.soundCast != null ? vp.soundCast.defName : "(null)")
                    + " defaultProjectile=" + (vp.defaultProjectile != null ? vp.defaultProjectile.defName : "(null)"));
            }
            Check("weapon def: localized label/description/verb label are resolved (English keyed data present)",
                !string.IsNullOrEmpty(gdef.label) && gdef.label != "MEASFR_Item_Grenade_Label"
                && !string.IsNullOrEmpty(gdef.description) && vp != null
                && !string.IsNullOrEmpty(vp.label) && !vp.label.StartsWith("MEASFR_", StringComparison.Ordinal)
                && !string.IsNullOrEmpty(MindExpansionText.T("MEASFR_Item_Grenade_Label"))
                && !string.IsNullOrEmpty(MindExpansionText.T("MEASFR_Recipe_Grenade_Label"))
                && !string.IsNullOrEmpty(MindExpansionText.T(AsfrSolidificationRules.SourceGrenadeKey)));

            Check("projectile def: custom Projectile_AsfrPetrifyingGrenade with explosionRadius 2.9, 0 physical damage and immediate (0-delay) detonation",
                pdef.thingClass == typeof(Projectile_AsfrPetrifyingGrenade)
                && pdef.projectile != null
                && Math.Abs(pdef.projectile.explosionRadius - ExpectedRadius) < 0.001f
                && pdef.projectile.GetDamageAmount(1f, null) == 0 // 1.6: (damageMultiplier, weapon); weapon only feeds explanation text, null-safe
                && pdef.projectile.explosionDelay == 0
                && pdef.projectile.damageDef != null
                && pdef.projectile.soundExplode != null
                && !string.IsNullOrEmpty(pdef.label) && pdef.label != "MEASFR_Proj_Grenade_Label");

            Check("recipe def: produces exactly 1 MEASFR_PetrifyingGrenade",
                recipe.products != null && recipe.products.Count == 1
                && recipe.products[0] != null && recipe.products[0].thingDef == gdef
                && recipe.products[0].count == 1);
            ThingDef bench = DefDatabase<ThingDef>.GetNamedSilentFail("TableMachining");
            Check("recipe def: recipeUsers is exactly the Machining Table (TableMachining)",
                recipe.recipeUsers != null && recipe.recipeUsers.Count == 1
                && recipe.recipeUsers[0] == bench);
            Check("workbench visibility: TableMachining.AllRecipes exposes the recipe",
                bench != null && bench.AllRecipes != null && bench.AllRecipes.Contains(recipe));
            List<string> benchesListing = DefDatabase<ThingDef>.AllDefsListForReading
                .Where(d => d != null && d.AllRecipes != null && d.AllRecipes.Contains(recipe))
                .Select(d => d.defName).ToList();
            Check("workbench visibility: only TableMachining lists the recipe (actual=" + string.Join(",", benchesListing.ToArray()) + ")",
                benchesListing.Count == 1 && benchesListing[0] == "TableMachining");
            Check("recipe def: no auto-generated duplicate recipe produces the grenade",
                DefDatabase<RecipeDef>.AllDefsListForReading.Count(r => r != null && r.products != null
                    && r.products.Any(p => p != null && p.thingDef == gdef)) == 1);

            Check("recipe ingredients: 6 PetrifyingResin + 1 marble catalyst vial (MEASFR_CatalystVial) + 10 Steel + 8 Chemfuel",
                recipe.ingredients != null && recipe.ingredients.Count == 4
                && RecipeHasIngredient(recipe, AsfrSolidificationRules.ResinItemDefName, 6f)
                && RecipeHasIngredient(recipe, AsfrSolidificationRules.CatalystItemDefName, 1f)
                && RecipeHasIngredient(recipe, "Steel", 10f)
                && RecipeHasIngredient(recipe, "Chemfuel", 8f)
                && !recipe.allowMixingIngredients);
            Check("recipe ingredients: each filter allows exactly the intended single ThingDef",
                IngredientAllowsOnly(recipe, AsfrSolidificationRules.ResinItemDefName)
                && IngredientAllowsOnly(recipe, AsfrSolidificationRules.CatalystItemDefName)
                && IngredientAllowsOnly(recipe, "Steel")
                && IngredientAllowsOnly(recipe, "Chemfuel"));
            Check("recipe ingredient filters: fixed and default filters allow exactly the 4 intended input defs",
                FilterAllowsExactly(recipe.fixedIngredientFilter, AsfrSolidificationRules.ResinItemDefName,
                    AsfrSolidificationRules.CatalystItemDefName, "Steel", "Chemfuel")
                && FilterAllowsExactly(recipe.defaultIngredientFilter, AsfrSolidificationRules.ResinItemDefName,
                    AsfrSolidificationRules.CatalystItemDefName, "Steel", "Chemfuel"));

            ResearchProjectDef machining = DefDatabase<ResearchProjectDef>.GetNamedSilentFail("Machining");
            EnsureResearchUnfinished(machining);
            Check("recipe research gate: prerequisite is vanilla Machining; recipe unavailable before it is finished",
                machining != null && recipe.researchPrerequisite == machining
                && !machining.IsFinished && !recipe.AvailableNow);
            if (machining != null)
            {
                Find.ResearchManager.FinishProject(machining, false, null, false);
            }
            Check("recipe research gate: after finishing Machining the recipe is available",
                machining != null && machining.IsFinished && recipe.AvailableNow);
            Info("recipe probe: label=" + recipe.label + " work=" + recipe.workAmount
                + " research=" + (recipe.researchPrerequisite != null ? recipe.researchPrerequisite.defName : "(none)")
                + " users=" + string.Join(",", recipe.recipeUsers.Select(u => u.defName).ToArray())
                + " ingredientCount=" + (recipe.ingredients != null ? recipe.ingredients.Count : -1));
        }

        private static bool RecipeHasIngredient(RecipeDef recipe, string defName, float count)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null || recipe.ingredients == null)
            {
                return false;
            }

            for (int i = 0; i < recipe.ingredients.Count; i++)
            {
                IngredientCount ic = recipe.ingredients[i];
                if (ic != null && ic.filter != null && ic.filter.Allows(def)
                    && Math.Abs(ic.GetBaseCount() - count) < 0.001f)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IngredientAllowsOnly(RecipeDef recipe, string onlyDefName)
        {
            ThingDef only = DefDatabase<ThingDef>.GetNamedSilentFail(onlyDefName);
            if (only == null || recipe.ingredients == null)
            {
                return false;
            }

            for (int i = 0; i < recipe.ingredients.Count; i++)
            {
                IngredientCount ic = recipe.ingredients[i];
                if (ic != null && ic.filter != null && ic.filter.Allows(only))
                {
                    return CountAllowedDefs(ic.filter) == 1;
                }
            }

            return false;
        }

        private static bool FilterAllowsExactly(ThingFilter filter, params string[] defNames)
        {
            if (filter == null)
            {
                return false;
            }

            for (int i = 0; i < defNames.Length; i++)
            {
                ThingDef d = DefDatabase<ThingDef>.GetNamedSilentFail(defNames[i]);
                if (d == null || !filter.Allows(d))
                {
                    return false;
                }
            }

            return CountAllowedDefs(filter) == defNames.Length;
        }

        private static int CountAllowedDefs(ThingFilter filter)
        {
            int allowed = 0;
            List<ThingDef> all = DefDatabase<ThingDef>.AllDefsListForReading;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] != null && filter.Allows(all[i]))
                {
                    allowed++;
                }
            }

            return allowed;
        }

        private static void EnsureResearchUnfinished(ResearchProjectDef project)
        {
            if (project == null || !project.IsFinished)
            {
                return;
            }

            try
            {
                FieldInfo progressField = typeof(ResearchManager).GetField(
                    "progress", BindingFlags.Instance | BindingFlags.NonPublic);
                Dictionary<ResearchProjectDef, float> progress = progressField != null
                    ? progressField.GetValue(Find.ResearchManager) as Dictionary<ResearchProjectDef, float>
                    : null;
                if (progress != null)
                {
                    progress[project] = 0f;
                }

                FieldInfo currentField = typeof(ResearchManager).GetField(
                    "currentProj", BindingFlags.Instance | BindingFlags.NonPublic);
                if (currentField != null && currentField.GetValue(Find.ResearchManager) == project)
                {
                    currentField.SetValue(Find.ResearchManager, null);
                }

                Info("Machining was prefinished in this sandbox; reset progress for the availability negative check");
            }
            catch (Exception ex)
            {
                Info("could not reset prefinished Machining: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static bool TryFindArenaCenter(out IntVec3 result)
        {
            result = IntVec3.Invalid;
            IntVec3 mc = map.Center;
            int bestValid = -1;
            IntVec3 bestCenter = IntVec3.Invalid;
            int tested = 0;
            for (int r = 0; r <= 48; r++)
            {
                if (r == 0)
                {
                    tested++;
                    if (IsArenaRectClear(mc, map))
                    {
                        result = mc;
                        return true;
                    }

                    continue;
                }

                for (int dz = -r; dz <= r; dz++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dz) != r)
                        {
                            continue;
                        }

                        IntVec3 c = mc + new IntVec3(dx, 0, dz);
                        tested++;
                        if (IsArenaRectClear(c, map))
                        {
                            result = c;
                            return true;
                        }

                        if (tested % 17 == 0)
                        {
                            int valid = CountArenaRectValidCells(c, map);
                            if (valid > bestValid)
                            {
                                bestValid = valid;
                                bestCenter = c;
                            }
                        }
                    }
                }
            }

            if (bestCenter.IsValid)
            {
                Info("arena search failed: tested=" + tested + " bestValidCells=" + bestValid
                    + "/195 at " + bestCenter + " mapCenter=" + mc + " mapSize=" + map.Size
                    + " terrain=" + (mc.InBounds(map) ? mc.GetTerrain(map).defName : "(oob)")
                    + " fogged=" + mc.Fogged(map) + " standable=" + mc.Standable(map)
                    + " edifice=" + (mc.GetEdifice(map) != null ? mc.GetEdifice(map).def.defName : "(none)"));
                Info("arena search: falling back to the best candidate and forcing its " + (195 - bestValid)
                    + " obstructed cell(s) clear");
                arenaForceClearNeeded = true;
                result = bestCenter;
                return true;
            }

            return false;
        }

        private static bool arenaForceClearNeeded;

        private static void ForceClearArenaRect()
        {
            map.fogGrid.ClearAllFog();
            int destroyed = 0;
            int terraformed = 0;
            int roofsRemoved = 0;
            for (int dz = -9; dz <= 5; dz++)
            {
                for (int dx = -6; dx <= 6; dx++)
                {
                    IntVec3 c = arena + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map))
                    {
                        continue;
                    }

                    if (map.roofGrid != null && map.roofGrid.RoofAt(c) != null)
                    {
                        map.roofGrid.SetRoof(c, null);
                        roofsRemoved++;
                    }

                    foreach (Thing t in c.GetThingList(map).ToList())
                    {
                        if (t is Pawn || t.Destroyed)
                        {
                            continue;
                        }

                        try
                        {
                            t.Destroy(DestroyMode.Vanish);
                            destroyed++;
                        }
                        catch (Exception ex)
                        {
                            Info("force clear could not destroy " + t.def.defName + ": " + ex.GetType().Name);
                        }
                    }

                    if (!c.Standable(map))
                    {
                        map.terrainGrid.SetTerrain(c, TerrainDefOf.WoodPlankFloor);
                        terraformed++;
                    }
                }
            }

            Info("arena force clear: destroyed=" + destroyed + " terraformed=" + terraformed
                + " roofsRemoved=" + roofsRemoved + " endValid=" + CountArenaRectValidCells(arena, map) + "/195");
        }

        private static int CountArenaRectValidCells(IntVec3 center, Map m)
        {
            int valid = 0;
            for (int dz = -9; dz <= 5; dz++)
            {
                for (int dx = -6; dx <= 6; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (c.InBounds(m) && !c.Fogged(m) && c.Standable(m) && c.GetEdifice(m) == null)
                    {
                        valid++;
                    }
                }
            }

            return valid;
        }

        private static bool IsArenaRectClear(IntVec3 center, Map m)
        {
            for (int dz = -9; dz <= 5; dz++)
            {
                for (int dx = -6; dx <= 6; dx++)
                {
                    IntVec3 c = center + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(m) || c.Fogged(m) || !c.Standable(m) || c.GetEdifice(m) != null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static void PrepareArena()
        {
            if (arenaForceClearNeeded)
            {
                ForceClearArenaRect();
            }

            // Remove loose items, plants and filth from the whole arena rectangle so the
            // only items / pawns present during each blast are the ones the suite places.
            for (int dz = -10; dz <= 6; dz++)
            {
                for (int dx = -7; dx <= 7; dx++)
                {
                    IntVec3 c = arena + new IntVec3(dx, 0, dz);
                    if (!c.InBounds(map))
                    {
                        continue;
                    }

                    foreach (Thing t in c.GetThingList(map).ToList())
                    {
                        if (t is Pawn)
                        {
                            continue;
                        }

                        if (t.def.category == ThingCategory.Plant
                            || t.def.category == ThingCategory.Item
                            || t.def.category == ThingCategory.Filth)
                        {
                            t.Destroy(DestroyMode.Vanish);
                        }
                    }
                }
            }

            IntVec3 park = FindParkingCell();
            int parked = 0;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (p == null || p.Dead || p.Destroyed)
                {
                    continue;
                }

                ParkPawn(p, park);
                parked++;
            }

            Info("arena prepared: cleared rect and parked " + parked + " pre-existing pawns at "
                + park + " (valid=" + park.IsValid + ")");
        }

        private static IntVec3 FindParkingCell()
        {
            IntVec3 mc = map.Center;
            for (int r = 22; r <= 48; r++)
            {
                for (int dz = -r; dz <= r; dz++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dz) != r)
                        {
                            continue;
                        }

                        IntVec3 c = arena + new IntVec3(dx, 0, dz);
                        if (c.InBounds(map) && c.Standable(map) && !c.Fogged(map)
                            && c.GetEdifice(map) == null)
                        {
                            return c;
                        }
                    }
                }
            }

            return IntVec3.Invalid;
        }

        private static void ParkPawn(Pawn p, IntVec3 park)
        {
            try
            {
                if (p.jobs != null)
                {
                    p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                }

                if (p.pather != null)
                {
                    p.pather.StopDead();
                }

                if (park.IsValid && park.InBounds(map) && park.Standable(map) && p.Spawned)
                {
                    p.Position = park;
                }

                if (p.mindState != null)
                {
                    p.mindState.enemyTarget = null;
                }

                FreezePawn(p);
            }
            catch (Exception ex)
            {
                Info("park pawn " + p.LabelShort + " note: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // -------------------------------------------------------------------------
        // Spawn helpers
        // -------------------------------------------------------------------------
        private static Pawn SpawnColonist(IntVec3 cell, bool requireViolenceCapable, float age = 28f)
        {
            if (map == null || !cell.InBounds(map))
            {
                return null;
            }

            for (int attempt = 0; attempt < 25; attempt++)
            {
                Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist,
                    Faction.OfPlayer,
                    PawnGenerationContext.NonPlayer,
                    map.Tile,
                    fixedBiologicalAge: age,
                    allowAddictions: false,
                    allowDead: false,
                    allowDowned: false));
                if (p == null || p.health == null || p.health.hediffSet == null)
                {
                    continue;
                }

                if (requireViolenceCapable && p.WorkTagIsDisabled(WorkTags.Violent))
                {
                    continue;
                }

                RemoveAllHediffs(p);
                if (p.equipment != null)
                {
                    p.equipment.DestroyAllEquipment(DestroyMode.Vanish);
                }

                GenSpawn.Spawn(p, cell, map);
                p.Position = cell;
                PrepareNeedsForTest(p);
                if (p.pather != null)
                {
                    p.pather.StopDead();
                }

                testPawns.Add(p);
                PinPawn(p, cell);
                return p;
            }

            return null;
        }

        private static Pawn SpawnAnimal(IntVec3 cell)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Muffalo")
                ?? DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(
                    k => k != null && k.RaceProps != null && k.RaceProps.Animal);
            if (kind == null)
            {
                return null;
            }

            Pawn a = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                kind,
                null,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                allowAddictions: false,
                allowDead: false,
                allowDowned: false));
            if (a == null)
            {
                return null;
            }

            RemoveAllHediffs(a);
            GenSpawn.Spawn(a, cell, map);
            a.Position = cell;
            if (a.pather != null)
            {
                a.pather.StopDead();
            }

            testPawns.Add(a);
            PinPawn(a, cell);
            return a;
        }

        private static Pawn SpawnMechanoid(IntVec3 cell)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Scyther")
                ?? DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(
                    k => k != null && k.RaceProps != null && k.RaceProps.IsMechanoid);
            if (kind == null)
            {
                return null;
            }

            Pawn m = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                kind,
                Faction.OfMechanoids,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                allowAddictions: false,
                allowDead: false,
                allowDowned: false));
            if (m == null)
            {
                return null;
            }

            RemoveAllHediffs(m);
            GenSpawn.Spawn(m, cell, map);
            m.Position = cell;
            if (m.pather != null)
            {
                m.pather.StopDead();
            }

            testPawns.Add(m);
            PinPawn(m, cell);
            return m;
        }

        private static void RemoveAllHediffs(Pawn p)
        {
            if (p == null || p.health == null || p.health.hediffSet == null)
            {
                return;
            }

            foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
            {
                p.health.RemoveHediff(h);
            }
        }

        private static void PrepareNeedsForTest(Pawn p)
        {
            if (p == null || p.needs == null)
            {
                return;
            }

            if (p.needs.food != null) p.needs.food.CurLevel = 1f;
            if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
            if (p.needs.joy != null) p.needs.joy.CurLevel = 1f;
            if (p.needs.mood != null) p.needs.mood.CurLevel = 1f;
        }

        private static void FreezePawn(Pawn p)
        {
            if (p == null || p.Dead || p.Destroyed || p.jobs == null)
            {
                return;
            }

            try
            {
                Job wait = JobMaker.MakeJob(JobDefOf.Wait, 99999);
                wait.playerForced = true;
                p.jobs.StartJob(wait, JobCondition.InterruptForced);
            }
            catch (Exception ex)
            {
                Info("freeze " + p.LabelShort + " note: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void PinPawn(Pawn p, IntVec3 cell)
        {
            if (p == null)
            {
                return;
            }

            pins.RemoveAll(x => x == null || x.Pawn == null || x.Pawn == p || x.Pawn.Destroyed);
            pins.Add(new Pin { Pawn = p, Cell = cell });
            FreezePawn(p);
        }

        private static void PinTestPawns()
        {
            for (int i = 0; i < pins.Count; i++)
            {
                Pin pin = pins[i];
                Pawn p = pin.Pawn;
                if (p == null || p.Dead || p.Destroyed || !p.Spawned)
                {
                    continue;
                }

                if (p.Position != pin.Cell)
                {
                    p.Position = pin.Cell;
                }

                if (p.pather != null && p.pather.Moving)
                {
                    p.pather.StopDead();
                }
            }
        }

        private static void ReleasePin(Pawn p)
        {
            pins.RemoveAll(x => x == null || x.Pawn == null || x.Pawn == p || x.Pawn.Destroyed);
        }

        private static void DestroyTestPawn(Pawn p)
        {
            if (p == null)
            {
                return;
            }

            ReleasePin(p);
            if (p.Destroyed)
            {
                return;
            }

            try
            {
                if (p.jobs != null)
                {
                    p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
                }

                p.Destroy(DestroyMode.Vanish);
            }
            catch (Exception ex)
            {
                Info("destroy test pawn note: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // -------------------------------------------------------------------------
        // Matrix blast: wait for statue fixture, launch, wait, verify
        // -------------------------------------------------------------------------
        private static void StepWaitMatrixStatue()
        {
            if (statue == null || !statue.Spawned)
            {
                Thing_AsfrLivingStatue found;
                if (statuePawn != null && Thing_AsfrLivingStatue.TryGetStatueForPawn(statuePawn, out found)
                    && found != null && found.Spawned)
                {
                    statue = found;
                }
            }

            if (statue == null || !statue.Spawned)
            {
                if (Now() - phaseStartTick > 300)
                {
                    Fail("materialized statue fixture did not appear within 300 ticks");
                    Finish();
                }

                return;
            }

            Check("matrix setup: sealed adult materialized into a spawned marble living statue",
                statue.InnerPawn == statuePawn && statue.MaterialDefName == "MEASFR_Marble"
                && statuePawn != null && AsfrApi.IsFullySealed(statuePawn));

            matrixDiagBefore = AsfrGrenadeDiagnostics.DetonationCount;
            SetPhase(Phase.WaitMatrix);
            LaunchProjectile(arena + new IntVec3(3, 0, 3), arena, "matrix blast");
        }

        private static void LaunchProjectile(IntVec3 fromCell, IntVec3 toCell, string label)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.GrenadeProjectileDefName);
            if (def == null)
            {
                Fail(label + ": projectile def missing");
                Finish();
                return;
            }

            Projectile proj = GenSpawn.Spawn(def, fromCell, map, WipeMode.Vanish) as Projectile;
            if (proj == null)
            {
                Fail(label + ": could not spawn Projectile_AsfrPetrifyingGrenade from " + fromCell);
                Finish();
                return;
            }

            proj.Launch(
                worker,
                fromCell.ToVector3Shifted(),
                new LocalTargetInfo(toCell),
                new LocalTargetInfo(toCell),
                ProjectileHitFlags.All,
                false,
                null,
                null);
            Info(label + ": launched " + def.defName + " from " + fromCell + " to " + toCell);
        }

        private static void StepWaitMatrix()
        {
            if (AsfrGrenadeDiagnostics.DetonationCount > matrixDiagBefore)
            {
                phase = Phase.VerifyMatrix;
                return;
            }

            if (Now() - phaseStartTick > 2000)
            {
                Fail("matrix projectile did not detonate within 2000 ticks; projectiles on map="
                    + (map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(
                        AsfrSolidificationRules.GrenadeProjectileDefName)) != null
                        ? map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(
                            AsfrSolidificationRules.GrenadeProjectileDefName)).Count : -1));
                Finish();
            }
        }

        private static void StepVerifyMatrix()
        {
            int cellsInRadius = GenRadial.NumCellsInRadius(ExpectedRadius);
            int expectedCandidates = matrixValidTargets.Count + matrixSkippedTargets.Count;

            Check("matrix: exactly one detonation occurred in this step (" + matrixDiagBefore + " -> "
                + AsfrGrenadeDiagnostics.DetonationCount + ")",
                AsfrGrenadeDiagnostics.DetonationCount == matrixDiagBefore + 1);
            Check("matrix: detonation center equals aimed cell " + arena
                + " (actual=" + AsfrGrenadeDiagnostics.LastCenter + ")",
                AsfrGrenadeDiagnostics.LastCenter == arena);
            Check("matrix: detonation reported on this map",
                AsfrGrenadeDiagnostics.LastMapUniqueId == map.uniqueID);
            Check("matrix: cells-in-radius matches GenRadial.NumCellsInRadius(" + ExpectedRadius + ")="
                + cellsInRadius + " (actual=" + AsfrGrenadeDiagnostics.LastCellsInRadius + ")",
                AsfrGrenadeDiagnostics.LastCellsInRadius == cellsInRadius);
            Check("matrix: visible cells match independent GenSight count " + visibleCellsExpected
                + " (actual=" + AsfrGrenadeDiagnostics.LastVisibleCells + "; wall blocks at least one cell)",
                AsfrGrenadeDiagnostics.LastVisibleCells == visibleCellsExpected
                && AsfrGrenadeDiagnostics.LastVisibleCells < cellsInRadius);
            Info("matrix diagnostics: candidates=" + AsfrGrenadeDiagnostics.LastCandidatePawns
                + " applied=" + AsfrGrenadeDiagnostics.LastApplied
                + " skipped=" + AsfrGrenadeDiagnostics.LastSkipped
                + " duplicates=" + AsfrGrenadeDiagnostics.LastDuplicatePawns
                + " dustFlecks=" + AsfrGrenadeDiagnostics.LastDustFlecks
                + " sound=" + AsfrGrenadeDiagnostics.LastSoundPlayed);
            Check("matrix: every LOS-visible pawn considered exactly once: candidates=" + expectedCandidates
                + " applied=" + matrixValidTargets.Count + " skipped=" + matrixSkippedTargets.Count,
                AsfrGrenadeDiagnostics.LastCandidatePawns == expectedCandidates
                && AsfrGrenadeDiagnostics.LastApplied == matrixValidTargets.Count
                && AsfrGrenadeDiagnostics.LastSkipped == matrixSkippedTargets.Count
                && AsfrGrenadeDiagnostics.LastDuplicatePawns == 0);
            Check("matrix: visible dust flecks were emitted and the explosion sound cue was requested",
                AsfrGrenadeDiagnostics.LastDustFlecks > 0 && AsfrGrenadeDiagnostics.LastSoundPlayed);

            // Valid adults (fresh): exactly +0.35, one progress event, source is the grenade.
            CheckGrenadeHit("matrix: ally at blast center (friendly fire) gains +0.35 once",
                allyCenter, ExpectedDelta, 1, true);
            CheckGrenadeHit("matrix: same-faction ally east gains +0.35 once",
                allyEast, ExpectedDelta, 1, true);
            CheckGrenadeHit("matrix: same-faction ally south gains +0.35 once",
                allySouth, ExpectedDelta, 1, true);
            CheckGrenadeHit("matrix: same-cell ally A gains +0.35 once",
                sameCellA, ExpectedDelta, 1, true);
            CheckGrenadeHit("matrix: same-cell ally B gains +0.35 once",
                sameCellB, ExpectedDelta, 1, true);
            CheckGrenadeHit("matrix: same-faction ally west gains +0.35 once",
                allyWest, ExpectedDelta, 1, true);
            CheckGrenadeHit("matrix: pre-damaged ally stacks to 0.75 (0.40 + 0.35) with exactly one new event",
                preDamaged, 0.75f, 1, false);

            Check("matrix: fresh hit targets are NOT sealed (one burst never seals a clean adult) and stay alive",
                matrixValidTargets.Where(p => p != preDamaged).All(
                    p => p != null && !p.Dead && !p.Downed && !AsfrApi.IsFullySealed(p) && !AsfrApi.IsRecovering(p)));
            Info("matrix health probe: " + string.Join(" | ", matrixValidTargets.Select(
                p => p.LabelShort + ":injuries=" + InjuryCount(p)
                    + ",summary=" + Fs(p.health.summaryHealth.SummaryHealthPercent)
                    + ",downed=" + p.Downed
                    + ",hediffs=" + string.Join(",", p.health.hediffSet.hediffs.Select(h => h.def.defName).ToArray())).ToArray()));
            Check("matrix: all hit adults kept their full summary health, zero injuries, none died",
                matrixValidTargets.All(p => p != null && !p.Dead && !p.Destroyed
                    && InjuryCount(p) == 0
                    && Math.Abs(p.health.summaryHealth.SummaryHealthPercent - 1f) < 0.0001f));

            Check("matrix: behind-wall adult is unaffected (no hediff, no progress event)",
                behindWall != null && !AsfrApi.TryGet(behindWall, out _) && !behindWall.Dead
                && behindWall.Spawned && GenSight.LineOfSight(arena, arena, map));
            Check("matrix: out-of-range adult is unaffected (no hediff)",
                outOfRange != null && !AsfrApi.TryGet(outOfRange, out _) && !outOfRange.Dead);
            Check("matrix: minor is skipped without a hediff and without errors",
                minor != null && !AsfrApi.TryGet(minor, out _) && !minor.Dead
                && !MindExpansionEligibility.IsEligibleAdult(minor));
            Check("matrix: animal is skipped and alive with no hediff",
                animal != null && !AsfrApi.TryGet(animal, out _) && !animal.Dead
                && animal.RaceProps != null && !animal.RaceProps.Humanlike);
            Check("matrix: mechanoid is skipped and alive with no hediff",
                mech != null && !AsfrApi.TryGet(mech, out _) && !mech.Dead
                && mech.RaceProps != null && mech.RaceProps.IsMechanoid);

            Hediff_AsfrSolidification recSolid = null;
            bool recHas = recovering != null && AsfrApi.TryGet(recovering, out recSolid);
            Check("matrix: recovering adult is skipped: still recovering, severity not increased, no grenade event",
                recHas && recSolid.IsRecovering && recSolid.Severity <= recoveringSeverityBefore + 0.0001f
                && GrenadeProgressEvents(recovering) == 0 && !recovering.Dead && recovering.Spawned);

            Hediff_AsfrSolidification statueSolid = null;
            bool statueHas = statuePawn != null && AsfrApi.TryGet(statuePawn, out statueSolid);
            Check("matrix: already materialized statue is skipped: intact, inner pawn stays sealed, no grenade event",
                statue != null && !statue.Destroyed && statue.Spawned
                && statue.InnerPawn == statuePawn && statue.MaterialDefName == "MEASFR_Marble"
                && statueHas && statueSolid.IsFullySealed
                && Math.Abs(statueSolid.Severity - 1f) < 0.0001f
                && GrenadeProgressEvents(statuePawn) == 0 && statuePawn != null && !statuePawn.Dead
                && Thing_AsfrLivingStatue.IsPawnMaterialized(statuePawn));

            Check("matrix: solid wall survived with unchanged hit points (no structure damage)",
                wallThing != null && !wallThing.Destroyed && wallThing.Spawned
                && wallThing.HitPoints == wallHpBefore
                && !GenSight.LineOfSight(arena, arena + new IntVec3(0, 0, 2), map));
            Check("matrix: steel item stack inside the blast survived intact (count and hit points unchanged)",
                steelThing != null && !steelThing.Destroyed && steelThing.Spawned
                && steelThing.stackCount == 10 && steelThing.HitPoints == steelHpBefore
                && steelThing.Position == arena + new IntVec3(1, 0, -1));

            bool anyDead = testPawns.Any(p => p != null && !p.Destroyed && p.Dead);
            Check("matrix: no test pawn died or was destroyed by the non-lethal burst", !anyDead);

            if (failCount > 0)
            {
                Finish();
                return;
            }

            // -------- Stacking phase: only the pre-damaged ally stays near ground zero. --------
            DestroyTestPawn(allyCenter);
            DestroyTestPawn(allyEast);
            DestroyTestPawn(allySouth);
            DestroyTestPawn(allyWest);
            DestroyTestPawn(sameCellA);
            DestroyTestPawn(sameCellB);
            DestroyTestPawn(minor);
            DestroyTestPawn(animal);
            DestroyTestPawn(mech);
            DestroyTestPawn(recovering);
            DestroyTestPawn(behindWall);
            DestroyTestPawn(outOfRange);
            allyCenter = allyEast = allySouth = allyWest = sameCellA = sameCellB = null;
            minor = animal = mech = recovering = behindWall = outOfRange = null;

            // Fixture cleanup (2026-12-18): the matrix wall has served its purpose.
            // Every wall/LOS assertion is already complete above (setup LOS checks,
            // matrix visible-cell count, behind-wall pawn unaffected, wall hit
            // points unchanged), and LOS blocking is covered deterministically by
            // the matrix blast. Destroy the wall now so the later real throws
            // cannot be silently voided by it: forced-miss scatter lands uniformly
            // on the 3x3 around the aim cell without an LOS check, and the
            // north-west landing cell's blast LOS to the aim cell passes through
            // this wall, which excluded the target from candidates entirely
            // (~1/9 per throw; this is what failed real throw #2 on 2026-12-17).
            // No assertion is weakened: applied/candidate counts for the stacking
            // and real-throw blasts are unchanged.
            if (wallThing != null && !wallThing.Destroyed)
            {
                wallThing.Destroy(DestroyMode.Vanish);
            }

            wallThing = null;

            Check("stacking: pre-damaged ally still spawned at ~0.75 before the second burst",
                preDamaged != null && preDamaged.Spawned && HasSeverity(preDamaged, 0.75f, DelayedTolerance));
            if (preDamaged == null)
            {
                Finish();
                return;
            }

            stackDiagBefore = AsfrGrenadeDiagnostics.DetonationCount;
            SetPhase(Phase.WaitStackSeal);
            LaunchProjectile(arena + new IntVec3(5, 0, -1), preDamaged.Position, "stacking blast #2");
        }

        private static void StepWaitStackSeal()
        {
            if (AsfrGrenadeDiagnostics.DetonationCount > stackDiagBefore)
            {
                phase = Phase.VerifyStackSeal;
                return;
            }

            if (Now() - phaseStartTick > 2000)
            {
                Fail("stacking projectile did not detonate within 2000 ticks");
                Finish();
            }
        }

        private static void StepVerifyStackSeal()
        {
            Hediff_AsfrSolidification solid = null;
            bool has = preDamaged != null && AsfrApi.TryGet(preDamaged, out solid);
            Check("stacking: second burst pushes the pre-damaged ally from 0.75 to fully sealed (100%)",
                has && solid.IsFullySealed && Math.Abs(solid.Severity - 1f) < 0.0001f && !solid.IsRecovering);
            Check("stacking: exactly one additional grenade progress event was logged (total 2)",
                GrenadeProgressEvents(preDamaged) == 2);
            Check("stacking: the second blast only touched the pre-damaged ally (applied=1, skipped=0, candidates=1)",
                AsfrGrenadeDiagnostics.LastApplied == 1
                && AsfrGrenadeDiagnostics.LastSkipped == 0
                && AsfrGrenadeDiagnostics.LastCandidatePawns == 1);
            Check("stacking: sealing caused zero injuries and no death",
                preDamaged != null && !preDamaged.Dead && InjuryCount(preDamaged) == 0
                && Math.Abs(preDamaged.health.summaryHealth.SummaryHealthPercent - 1f) < 0.0001f);

            if (failCount > 0)
            {
                Finish();
                return;
            }

            SetPhase(Phase.WaitStackMaterialize);
        }

        private static void StepWaitStackMaterialize()
        {
            Thing_AsfrLivingStatue found;
            if (stackedStatue == null || !stackedStatue.Spawned)
            {
                if (preDamaged != null
                    && Thing_AsfrLivingStatue.TryGetStatueForPawn(preDamaged, out found)
                    && found != null && found.Spawned)
                {
                    stackedStatue = found;
                }
            }

            if (stackedStatue == null || !stackedStatue.Spawned)
            {
                if (Now() - phaseStartTick > 400)
                {
                    Fail("stacked 100% pawn did not materialize into a statue within 400 ticks");
                    Finish();
                }

                return;
            }

            phase = Phase.VerifyStackMaterialized;
        }

        private static void StepVerifyStackMaterialized()
        {
            Hediff_AsfrSolidification solid = null;
            bool has = preDamaged != null && AsfrApi.TryGet(preDamaged, out solid);
            Check("stacking: consecutive hits drive materialization into a spawned marble statue holding the same pawn",
                stackedStatue != null && stackedStatue.Spawned && !stackedStatue.Destroyed
                && stackedStatue.InnerPawn == preDamaged && stackedStatue.MaterialDefName == "MEASFR_Marble"
                && preDamaged != null && !preDamaged.Dead && !preDamaged.Spawned
                && preDamaged.ParentHolder == stackedStatue);
            Check("stacking: inner pawn keeps the accumulated 100% course with exactly two grenade progress events",
                has && solid.IsFullySealed && Math.Abs(solid.Severity - 1f) < 0.0001f
                && GrenadeProgressEvents(preDamaged) == 2);

            if (failCount > 0)
            {
                Finish();
                return;
            }

            // -------- Real equip + forced-target throw phase --------
            throwTarget = SpawnColonist(arena, false);
            if (throwTarget == null)
            {
                Fail("real throw: could not spawn a fresh throw target at the aim cell");
                Finish();
                return;
            }

            ThingDef gdef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.GrenadeDefName);
            worker.equipment.DestroyAllEquipment(DestroyMode.Vanish);
            realStack = ThingMaker.MakeThing(gdef) as ThingWithComps;
            if (realStack == null)
            {
                Fail("real throw: MEASFR_PetrifyingGrenade is not a ThingWithComps");
                Finish();
                return;
            }

            worker.equipment.AddEquipment(realStack);
            Check("real throw: equipped single-shot grenade #1 (stackLimit=1 / capacity=1) through Pawn_EquipmentTracker.AddEquipment",
                worker.equipment.Primary == realStack && realStack.stackCount == 1
                && !realStack.Destroyed && !realStack.Spawned);
            if (worker.equipment.Primary != realStack)
            {
                Finish();
                return;
            }

            Verb verb = worker.equipment.PrimaryEq != null ? worker.equipment.PrimaryEq.PrimaryVerb : null;
            Check("real throw: the equipped item's PrimaryVerb is Verb_AsfrPetrifyingGrenade",
                verb is Verb_AsfrPetrifyingGrenade && verb.EquipmentSource == realStack);
            if (!(verb is Verb_AsfrPetrifyingGrenade))
            {
                Finish();
                return;
            }

            Info("real throw #1: worker=" + worker.LabelShort + "/" + worker.thingIDNumber
                + " pos=" + worker.Position + " aim=" + arena + " grenadeId=" + realStack.thingIDNumber
                + " capacity=1 -> expect expended/destroyed after 1 throw");

            realDiagBefore1 = AsfrGrenadeDiagnostics.DetonationCount;
            verb.OrderForceTarget(new LocalTargetInfo(arena));
            CapForcedJobToOneAttack(worker);
            SetPhase(Phase.WaitRealThrow1);
        }

        /// <summary>
        /// Test control only: vanilla AttackStatic keeps repeating until maxNumStaticAttacks.
        /// Each of our real throws is one distinct player-issued order, so cap the job to one
        /// attack; this does not touch the weapon, the verb or the projectile path.
        /// </summary>
        private static void CapForcedJobToOneAttack(Pawn p)
        {
            if (p == null || p.CurJob == null)
            {
                return;
            }

            if (p.CurJobDef == JobDefOf.AttackStatic)
            {
                p.CurJob.maxNumStaticAttacks = 1;
            }
        }

        private static void ResetCurrentJobForNextOrder(Pawn p)
        {
            if (p == null || p.jobs == null)
            {
                return;
            }

            if (p.CurJob != null)
            {
                p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            }

            if (p.pather != null)
            {
                p.pather.StopDead();
            }

            if (p.stances != null)
            {
                p.stances.CancelBusyStanceSoft();
            }
        }

        private static void StepWaitRealThrow1()
        {
            if (Now() - phaseStartTick == 1)
            {
                Info("real throw #1: ordered job=" + JobName(worker)
                    + " stackCount=" + (realStack != null && !realStack.Destroyed ? realStack.stackCount : -1));
            }

            bool fired = realStack != null && realStack.Destroyed;
            bool exploded = AsfrGrenadeDiagnostics.DetonationCount > realDiagBefore1;
            if (fired && exploded)
            {
                phase = Phase.VerifyRealThrow1;
                return;
            }

            if (Now() - phaseStartTick > 2400)
            {
                Fail("real throw #1 timed out: job=" + JobName(worker)
                    + " stack=" + (realStack != null && !realStack.Destroyed ? realStack.stackCount.ToString() : "destroyed")
                    + " equipment=" + (worker.equipment != null && worker.equipment.Primary != null
                        ? worker.equipment.Primary.def.defName : "(none)")
                    + " detonations=" + AsfrGrenadeDiagnostics.DetonationCount
                    + " stance=" + (worker.stances != null && worker.stances.curStance != null
                        ? worker.stances.curStance.GetType().Name : "(null)"));
                Finish();
            }
        }

        private static void StepVerifyRealThrow1()
        {
            LogThrowDiagnostics("real throw #1", arena, throwTarget, false);
            Check("real throw #1: single-shot grenade #1 (capacity 1) expended and removed from Primary after 1 throw",
                realStack != null && realStack.Destroyed
                && worker.equipment.Primary == null
                && !worker.equipment.AllEquipmentVerbs.Any(v => v is Verb_AsfrPetrifyingGrenade));
            CheckGrenadeHit("real throw #1: aimed target gained +0.35 once, from the grenade source",
                throwTarget, ExpectedDelta, 1, true);
            Check("real throw #1: target took no physical injury and stayed alive",
                throwTarget != null && !throwTarget.Dead && InjuryCount(throwTarget) == 0
                && Math.Abs(throwTarget.health.summaryHealth.SummaryHealthPercent - 1f) < 0.0001f);
            float scatter = Distance(AsfrGrenadeDiagnostics.LastCenter, arena);
            Check("real throw #1: forced-miss scatter landed within 1.9 cells of the aimed tile (actual="
                + Fs(scatter) + "), and the blast center is where the burst was applied",
                scatter <= 1.95f
                && AsfrGrenadeDiagnostics.LastApplied == 1
                && AsfrGrenadeDiagnostics.LastSkipped == 0
                && AsfrGrenadeDiagnostics.LastCandidatePawns == 1);

            if (failCount > 0)
            {
                Finish();
                return;
            }

            ResetCurrentJobForNextOrder(worker);

            ThingDef gdef2 = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.GrenadeDefName);
            realStack = ThingMaker.MakeThing(gdef2) as ThingWithComps;
            if (realStack == null)
            {
                Fail("real throw #2: failed to make second single-shot grenade");
                Finish();
                return;
            }

            worker.equipment.AddEquipment(realStack);
            Verb verb2 = worker.equipment.PrimaryEq != null ? worker.equipment.PrimaryEq.PrimaryVerb : null;
            if (!(verb2 is Verb_AsfrPetrifyingGrenade))
            {
                Fail("real throw #2: second single-shot grenade does not resolve to Verb_AsfrPetrifyingGrenade");
                Finish();
                return;
            }

            realDiagBefore2 = AsfrGrenadeDiagnostics.DetonationCount;
            Info("real throw #2: aimed at " + arena + " with fresh single-shot grenade #2 (capacity=1)");
            verb2.OrderForceTarget(new LocalTargetInfo(arena));
            CapForcedJobToOneAttack(worker);
            SetPhase(Phase.WaitRealThrow2);
        }

        private static void StepWaitRealThrow2()
        {
            bool consumed = realStack != null && realStack.Destroyed;
            bool exploded = AsfrGrenadeDiagnostics.DetonationCount > realDiagBefore2;
            if (consumed && exploded)
            {
                phase = Phase.VerifyRealThrow2;
                return;
            }

            if (Now() - phaseStartTick > 2400)
            {
                Fail("real throw #2 timed out: job=" + JobName(worker)
                    + " stack=" + (realStack != null && !realStack.Destroyed ? realStack.stackCount.ToString() : "destroyed")
                    + " detonations=" + AsfrGrenadeDiagnostics.DetonationCount
                    + " equipment=" + (worker.equipment != null && worker.equipment.Primary != null
                        ? worker.equipment.Primary.def.defName : "(none)"));
                Finish();
            }
        }

        private static void StepVerifyRealThrow2()
        {
            LogThrowDiagnostics("real throw #2", arena, throwTarget, false);
            Check("real throw #2: the last grenade destroyed the equipped stack item (stack 1 -> gone)",
                realStack != null && realStack.Destroyed);
            Check("real throw #2: thrower now has no primary equipment and no grenade verbs left",
                worker.equipment != null && worker.equipment.Primary == null
                && worker.equipment.AllEquipmentListForReading.Count == 0
                && !worker.equipment.AllEquipmentVerbs.Any(v => v is Verb_AsfrPetrifyingGrenade));
            Check("real throw #2: target stacks to 0.70 with exactly two grenade progress events (one per burst)",
                throwTarget != null && AsfrApi.TryGet(throwTarget, out _)
                && HasSeverity(throwTarget, 0.70f, DelayedTolerance)
                && GrenadeProgressEvents(throwTarget) == 2
                && !AsfrApi.IsFullySealed(throwTarget) && !AsfrApi.IsRecovering(throwTarget));
            Check("real throw #2: target still has zero injuries and is alive (one burst still cannot seal a clean adult)",
                throwTarget != null && !throwTarget.Dead && InjuryCount(throwTarget) == 0
                && Math.Abs(throwTarget.health.summaryHealth.SummaryHealthPercent - 1f) < 0.0001f);
            Check("real throw #2: the second blast also applied exactly one hit (applied=1, skipped=0)",
                AsfrGrenadeDiagnostics.LastApplied == 1 && AsfrGrenadeDiagnostics.LastSkipped == 0);

            if (failCount > 0)
            {
                Finish();
                return;
            }

            Hediff_AsfrSolidification solid = null;
            bool has = AsfrApi.TryGet(throwTarget, out solid);
            stableDiag = AsfrGrenadeDiagnostics.DetonationCount;
            stableSeverity = has ? solid.Severity : -1f;
            stableStartTick = Now();
            SetPhase(Phase.WaitRealThrowStable);
        }

        private static void StepWaitRealThrowStable()
        {
            if (Now() - stableStartTick < 150)
            {
                return;
            }

            float nowSeverity = CurrentSeverity(throwTarget);
            Check("real throw: after the equipment is gone no further detonation or progress event happens during 150 ticks",
                AsfrGrenadeDiagnostics.DetonationCount == stableDiag
                && GrenadeProgressEvents(throwTarget) == 2
                && nowSeverity >= stableSeverity - 0.001f && nowSeverity <= stableSeverity + 0.02f
                && worker.equipment.Primary == null);
            Info("real throw stability: severity " + Fs(stableSeverity) + " -> " + Fs(nowSeverity)
                + " detonations=" + AsfrGrenadeDiagnostics.DetonationCount);

            if (failCount > 0)
            {
                Finish();
                return;
            }

            SetPhase(Phase.SaveAndFinish);
        }

        private static void StepSaveAndFinish()
        {
            ThingDef gdef = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.GrenadeDefName);
            int grenadesOnMapBefore = map.listerThings.ThingsOfDef(gdef).Count;
            Check("save prep: no stray grenades remain on the map after both real stacks were consumed",
                grenadesOnMapBefore == 0);

            savedGroundCell = arena + new IntVec3(-3, 0, -3);
            groundStack = ThingMaker.MakeThing(gdef) as ThingWithComps;
            GenSpawn.Spawn(groundStack, savedGroundCell, map);
            groundStack.SetForbidden(true, false);
            savedGroundId = groundStack.thingIDNumber;

            reloadHolder = SpawnColonist(arena + new IntVec3(0, 0, -6), true); // must be violence-capable: a Violent-disabled holder can never fire (2026-12-18)
            if (reloadHolder == null)
            {
                Fail("save prep: could not spawn the reload holder pawn");
                Finish();
                return;
            }
            // Regression guard (2026-12-18): the reload holder must be able to
            // use a weapon at all. A Violent-disabled holder (e.g. WarRefugee
            // childhood) accepts the forced AttackStatic job but never fires,
            // which previously burned the full 2600-tick wait before failing.
            Check("save prep: reload holder is violence-capable (Violent work not disabled) ["
                + HolderDiagnostics(reloadHolder) + "]",
                !reloadHolder.WorkTagIsDisabled(WorkTags.Violent));

            reloadHolder.equipment.DestroyAllEquipment(DestroyMode.Vanish);
            equippedStack = ThingMaker.MakeThing(gdef) as ThingWithComps;
            reloadHolder.equipment.AddEquipment(equippedStack);
            savedEquippedId = equippedStack.thingIDNumber;
            savedHolderId = reloadHolder.thingIDNumber;
            savedThrowTargetId = throwTarget.thingIDNumber;
            savedPreDamagedId = preDamaged.thingIDNumber;
            savedStackedStatueId = stackedStatue.thingIDNumber;
            savedStatueInnerId = statuePawn.thingIDNumber;

            Hediff_AsfrSolidification t1Solid = null;
            bool t1Has = AsfrApi.TryGet(throwTarget, out t1Solid);
            Check("save prep: spare single-shot grenade placed and forbidden on ground; holder carries one equipped single-shot grenade",
                groundStack != null && groundStack.Spawned && groundStack.stackCount == 1
                && groundStack.Position == savedGroundCell && groundStack.IsForbidden(Faction.OfPlayer)
                && equippedStack != null && reloadHolder.equipment.Primary == equippedStack
                && equippedStack.stackCount == 1 && !equippedStack.Spawned);
            Check("save prep: target to be finished after reload still has 0.70 and two grenade progress events",
                t1Has && Math.Abs(t1Solid.Severity - 0.70f) <= 0.02f
                && !t1Solid.IsFullySealed && !t1Solid.IsRecovering
                && GrenadeProgressEvents(throwTarget) == 2);
            Check("save prep: stacked materialized statue and original statue fixtures still spawned",
                stackedStatue != null && stackedStatue.Spawned && stackedStatue.InnerPawn == preDamaged
                && statue != null && statue.Spawned && statue.InnerPawn == statuePawn);

            if (failCount > 0)
            {
                Finish();
                return;
            }

            string marker = string.Join("|", new[]
            {
                savedGroundId.ToString(CultureInfo.InvariantCulture),
                savedGroundCell.x.ToString(CultureInfo.InvariantCulture),
                savedGroundCell.z.ToString(CultureInfo.InvariantCulture),
                savedEquippedId.ToString(CultureInfo.InvariantCulture),
                savedHolderId.ToString(CultureInfo.InvariantCulture),
                savedThrowTargetId.ToString(CultureInfo.InvariantCulture),
                savedPreDamagedId.ToString(CultureInfo.InvariantCulture),
                savedStackedStatueId.ToString(CultureInfo.InvariantCulture),
                savedStatueInnerId.ToString(CultureInfo.InvariantCulture)
            });

            GameDataSaveLoader.SaveGame(SaveName);
            File.WriteAllText(MarkerPath, marker);
            Check("save prep: wrote " + SaveName + ".rws and its marker",
                File.Exists(SavePath) && File.Exists(MarkerPath));
            Info("save marker: " + marker + " | save=" + SavePath);

            Finish();
        }

        private static string JobName(Pawn p)
        {
            if (p == null || p.CurJob == null)
            {
                return "(none)";
            }

            return p.CurJobDef != null ? p.CurJobDef.defName : "(nullDef)";
        }

        private static void Finish()
        {
            if (finished)
            {
                return;
            }

            finished = true;
            Active = false;
            phase = Phase.Done;
            pinningEnabled = false;
            Info("SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0)
            {
                Log.Message(Prefix + "RESULT=PASS");
            }
            else
            {
                Log.Error(Prefix + "RESULT=FAIL");
            }

            SmokeRunner.EndGrenade();
        }

        // -------------------------------------------------------------------------
        // Cold reload run
        // -------------------------------------------------------------------------
        private enum ReloadPhase
        {
            WaitSettle,
            VerifyStateAndThrow1,
            WaitThrow1,
            VerifyThrow1Materialized,
            WaitThrow2,
            VerifyThrow2,
            WaitThrow3,
            VerifyThrow3,
            WaitStable,
            Done
        }

        private static bool reloadLoaded;
        private static bool reloadFinished;
        private static ReloadPhase reloadPhase;
        private static int reloadPhaseStartTick;
        private static int reloadPass;
        private static int reloadFail;
        private static Map reloadMap;
        private static int rGroundId;
        private static int rGroundX;
        private static int rGroundZ;
        private static int rEquippedId;
        private static int rHolderId;
        private static int rTargetId;
        private static int rPreDamagedId;
        private static int rStackedStatueId;
        private static int rStatueInnerId;
        private static Pawn rHolder;
        private static Pawn rT1;
        private static Pawn rTarget2;
        private static ThingWithComps rEquipped;
        private static int rDiagBefore;
        private static int rStableDiag;
        private static float rStableSeverity;
        private static IntVec3 rAimCell2;
        private static int rProgressBeforeReload;

        public static bool CanAutoLoadReloadSave()
        {
            try
            {
                return SmokeRunner.Enabled && SmokeRunner.GrenadeReloadEnabled
                    && SmokeRunner.IsSandboxSavePathForVisual()
                    && File.Exists(SavePath) && File.Exists(MarkerPath);
            }
            catch
            {
                return false;
            }
        }

        public static void OnLoadedGame()
        {
            reloadLoaded = true;
            reloadFinished = false;
            reloadPass = 0;
            reloadFail = 0;
            reloadPhase = ReloadPhase.WaitSettle;
            reloadPhaseStartTick = Now();
            pins.Clear();
            testPawns.Clear();
            pinningEnabled = false;
            AsfrGrenadeDiagnostics.Reset();
            InfoReload("loaded " + SaveName + " tick=" + reloadPhaseStartTick);
        }

        public static void TickReload()
        {
            if (!reloadLoaded || reloadFinished)
            {
                return;
            }

            if (pinningEnabled)
            {
                PinTestPawns();
            }

            try
            {
                switch (reloadPhase)
                {
                    case ReloadPhase.WaitSettle:
                        if (Now() - reloadPhaseStartTick < 35)
                        {
                            return;
                        }

                        reloadMap = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                        map = reloadMap;
                        BeginReloadStateVerification();
                        break;
                    case ReloadPhase.VerifyThrow1Materialized:
                        TickReloadVerifyThrow1Materialized();
                        break;
                    case ReloadPhase.VerifyThrow2:
                        TickReloadVerifyThrow2();
                        break;
                    case ReloadPhase.VerifyThrow3:
                        TickReloadVerifyThrow3();
                        break;
                    case ReloadPhase.WaitThrow1:
                    case ReloadPhase.WaitThrow2:
                    case ReloadPhase.WaitThrow3:
                    case ReloadPhase.WaitStable:
                        TickReloadWait();
                        break;
                }
            }
            catch (Exception ex)
            {
                reloadFail++;
                Log.Error(ReloadPrefix + "FAIL exception in " + reloadPhase + ": "
                    + ex.GetType().Name + ": " + ex.Message + " | " + ex.StackTrace);
                FinishReload();
            }
        }

        public static void UpdateReload()
        {
            if (reloadLoaded && !reloadFinished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void TickReloadWait()
        {
            int elapsed = Now() - reloadPhaseStartTick;
            if (reloadPhase == ReloadPhase.WaitThrow1)
            {
                bool fired = rEquipped != null && rEquipped.Destroyed;
                bool exploded = AsfrGrenadeDiagnostics.DetonationCount > rDiagBefore;
                if (fired && exploded)
                {
                    reloadPhase = ReloadPhase.VerifyThrow1Materialized;
                    return;
                }

                if (elapsed > 2600)
                {
                    LogThrowDiagnostics("reload throw #1 (timeout)", rT1 != null ? rT1.Position : IntVec3.Invalid, rT1, true);
                    FailReload("reload throw #1 timed out: job=" + JobName(rHolder)
                        + " state=" + (rEquipped != null && !rEquipped.Destroyed ? "equipped" : "destroyed")
                        + " detonations=" + AsfrGrenadeDiagnostics.DetonationCount
                        + " " + HolderDiagnostics(rHolder));
                    FinishReload();
                }

                return;
            }

            if (reloadPhase == ReloadPhase.WaitThrow2)
            {
                bool fired = rEquipped != null && rEquipped.Destroyed;
                bool exploded = AsfrGrenadeDiagnostics.DetonationCount > rDiagBefore;
                if (fired && exploded)
                {
                    reloadPhase = ReloadPhase.VerifyThrow2;
                    return;
                }

                if (elapsed > 2600)
                {
                    LogThrowDiagnostics("reload throw #2 (timeout)", rAimCell2, rTarget2, true);
                    FailReload("reload throw #2 timed out: job=" + JobName(rHolder)
                        + " state=" + (rEquipped != null && !rEquipped.Destroyed ? "equipped" : "destroyed")
                        + " detonations=" + AsfrGrenadeDiagnostics.DetonationCount
                        + " " + HolderDiagnostics(rHolder));
                    FinishReload();
                }

                return;
            }

            if (reloadPhase == ReloadPhase.WaitThrow3)
            {
                bool fired = rEquipped != null && rEquipped.Destroyed;
                bool exploded = AsfrGrenadeDiagnostics.DetonationCount > rDiagBefore;
                if (fired && exploded)
                {
                    reloadPhase = ReloadPhase.VerifyThrow3;
                    return;
                }

                if (elapsed > 2600)
                {
                    LogThrowDiagnostics("reload throw #3 (timeout)", rAimCell2, rTarget2, true);
                    FailReload("reload throw #3 timed out: job=" + JobName(rHolder)
                        + " state=" + (rEquipped != null && !rEquipped.Destroyed ? "equipped" : "destroyed")
                        + " detonations=" + AsfrGrenadeDiagnostics.DetonationCount
                        + " " + HolderDiagnostics(rHolder));
                    FinishReload();
                }

                return;
            }

            if (reloadPhase == ReloadPhase.WaitStable)
            {
                if (elapsed < 150)
                {
                    return;
                }

                float severity = rTarget2 != null ? CurrentSeverity(rTarget2) : -1f;
                CheckReload("reload: after the equipped single-shot grenade is gone no further detonation/progress event happens for 150 ticks",
                    AsfrGrenadeDiagnostics.DetonationCount == rStableDiag
                    && GrenadeProgressEvents(rTarget2) == 2
                    && severity >= rStableSeverity - 0.001f && severity <= rStableSeverity + 0.02f
                    && rHolder.equipment.Primary == null);
                CheckReload("reload: spare ground grenade is still untouched after all throws (same id, same cell, still forbidden, count 1)",
                    groundStack != null && !groundStack.Destroyed && groundStack.Spawned
                    && groundStack.thingIDNumber == rGroundId && groundStack.stackCount == 1
                    && groundStack.Position == new IntVec3(rGroundX, 0, rGroundZ)
                    && groundStack.IsForbidden(Faction.OfPlayer));
                FinishReload();
            }
        }

        private static void CheckReload(string label, bool condition)
        {
            if (condition)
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

        private static void FailReload(string message)
        {
            reloadFail++;
            Log.Error(ReloadPrefix + "FAIL " + message);
        }

        private static void FinishReload()
        {
            if (reloadFinished)
            {
                return;
            }

            reloadFinished = true;
            reloadPhase = ReloadPhase.Done;
            pinningEnabled = false;
            InfoReload("SUMMARY pass=" + reloadPass + " fail=" + reloadFail);
            if (reloadFail == 0)
            {
                Log.Message(ReloadPrefix + "RESULT=PASS");
            }
            else
            {
                Log.Error(ReloadPrefix + "RESULT=FAIL");
            }

            SmokeRunner.EndGrenadeReload();
        }

        // -------------------------------------------------------------------------
        // Old save load run
        // -------------------------------------------------------------------------
        private static bool oldLoaded;
        private static bool oldFinished;
        private static int oldStartTick;
        private static int oldPass;
        private static int oldFail;

        public static bool CanAutoLoadOldSave()
        {
            try
            {
                return SmokeRunner.Enabled && SmokeRunner.GrenadeOldSaveEnabled
                    && SmokeRunner.IsSandboxSavePathForVisual()
                    && File.Exists(OldSavePath);
            }
            catch
            {
                return false;
            }
        }

        public static void OnLoadedOldSave()
        {
            oldLoaded = true;
            oldFinished = false;
            oldPass = 0;
            oldFail = 0;
            oldStartTick = Now();
            InfoOld("loaded pre-grenade old save " + OldSaveName + " tick=" + oldStartTick);
        }

        public static void TickOldSave()
        {
            if (!oldLoaded || oldFinished)
            {
                return;
            }

            if (Now() - oldStartTick < 35)
            {
                return;
            }

            try
            {
                Map m = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
                CheckOld("old save: map loaded with colonist/statue data present after 35 ticks",
                    m != null && m.mapPawns != null
                    && (m.mapPawns.FreeColonistsSpawned.Count > 0
                        || Thing_AsfrLivingStatue.GetStatuesOnMap(m).Count > 0));
                CheckOld("old save: new grenade ThingDefs and recipe exist after loading",
                    DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.GrenadeDefName) != null
                    && DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.GrenadeProjectileDefName) != null
                    && DefDatabase<RecipeDef>.GetNamedSilentFail(AsfrSolidificationRules.GrenadeRecipeDefName) != null);
                int statues = m != null ? Thing_AsfrLivingStatue.GetStatuesOnMap(m).Count : -1;
                CheckOld("old save: all 3 pre-grenade materialized living statues survived load (actual=" + statues + ")",
                    statues >= 3);
                ThingDef bench = DefDatabase<ThingDef>.GetNamedSilentFail("TableMachining");
                RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(
                    AsfrSolidificationRules.GrenadeRecipeDefName);
                CheckOld("old save: the machining table still lists the new grenade recipe",
                    bench != null && recipe != null && bench.AllRecipes != null && bench.AllRecipes.Contains(recipe));
                // In this pre-grenade save every remaining solidification course lives on an
                // inner pawn sealed inside a materialized living statue (not on mapPawns).
                IReadOnlyList<Thing_AsfrLivingStatue> oldStatues = m != null
                    ? Thing_AsfrLivingStatue.GetStatuesOnMap(m)
                    : new List<Thing_AsfrLivingStatue>();
                int sealedInner = 0;
                for (int i = 0; i < oldStatues.Count; i++)
                {
                    Thing_AsfrLivingStatue st = oldStatues[i];
                    Hediff_AsfrSolidification hs = null;
                    if (st != null && st.InnerPawn != null && AsfrApi.TryGet(st.InnerPawn, out hs)
                        && hs.IsFullySealed && Math.Abs(hs.Severity - 1f) < 0.0001f)
                    {
                        sealedInner++;
                    }
                }

                CheckOld("old save: pre-existing solidification courses still resolve as sealed 100% on statue inner pawns ("
                    + sealedInner + "/" + oldStatues.Count + ")", oldStatues.Count >= 3 && sealedInner == oldStatues.Count);
                int livingStatues = m != null ? Thing_AsfrLivingStatue.GetStatuesOnMap(m).Count : -1;
                InfoOld("old save state: freeColonists=" + (m != null ? m.mapPawns.FreeColonistsSpawned.Count : -1)
                    + " statues=" + livingStatues + " sealedInner=" + sealedInner
                    + " solidificationPawnsOnMap="
                    + (m != null ? m.mapPawns.AllPawnsSpawned.Count(p => p != null && AsfrApi.TryGet(p, out _)) : -1));
            }
            catch (Exception ex)
            {
                oldFail++;
                Log.Error(OldPrefix + "FAIL exception while verifying old save: "
                    + ex.GetType().Name + ": " + ex.Message + " | " + ex.StackTrace);
            }

            FinishOld();
        }

        public static void UpdateOldSave()
        {
            if (oldLoaded && !oldFinished && Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            }
        }

        private static void CheckOld(string label, bool condition)
        {
            if (condition)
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

        private static void FinishOld()
        {
            if (oldFinished)
            {
                return;
            }

            oldFinished = true;
            InfoOld("SUMMARY pass=" + oldPass + " fail=" + oldFail);
            if (oldFail == 0)
            {
                Log.Message(OldPrefix + "RESULT=PASS");
            }
            else
            {
                Log.Error(OldPrefix + "RESULT=FAIL");
            }

            SmokeRunner.EndGrenadeOldSave();
        }

        // -------------------------------------------------------------------------
        // Reload state verification and throws (called from TickReload phases)
        // -------------------------------------------------------------------------
        private static void BeginReloadStateVerification()
        {
            if (reloadMap == null || reloadMap.mapPawns == null || reloadMap.listerThings == null)
            {
                FailReload("no usable map after cold reload");
                FinishReload();
                return;
            }

            string[] parts = File.ReadAllText(MarkerPath).Trim().Split('|');
            if (parts.Length < 9)
            {
                FailReload("reload marker malformed: " + parts.Length + " fields");
                FinishReload();
                return;
            }

            rGroundId = int.Parse(parts[0], CultureInfo.InvariantCulture);
            rGroundX = int.Parse(parts[1], CultureInfo.InvariantCulture);
            rGroundZ = int.Parse(parts[2], CultureInfo.InvariantCulture);
            rEquippedId = int.Parse(parts[3], CultureInfo.InvariantCulture);
            rHolderId = int.Parse(parts[4], CultureInfo.InvariantCulture);
            rTargetId = int.Parse(parts[5], CultureInfo.InvariantCulture);
            rPreDamagedId = int.Parse(parts[6], CultureInfo.InvariantCulture);
            rStackedStatueId = int.Parse(parts[7], CultureInfo.InvariantCulture);
            rStatueInnerId = int.Parse(parts[8], CultureInfo.InvariantCulture);
            InfoReload("reload marker: " + string.Join("|", parts));

            ThingDef gdef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.GrenadeDefName);
            ThingDef pdef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.GrenadeProjectileDefName);
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(AsfrSolidificationRules.GrenadeRecipeDefName);
            ThingDef bench = DefDatabase<ThingDef>.GetNamedSilentFail("TableMachining");
            CheckReload("reload: grenade weapon/projectile/recipe defs are all present after cold load",
                gdef != null && pdef != null && recipe != null);
            CheckReload("reload: machining table still exposes the recipe, research gate persisted and recipe is available",
                gdef != null && pdef != null && recipe != null && bench != null
                && bench.AllRecipes != null && bench.AllRecipes.Contains(recipe)
                && recipe.researchPrerequisite != null
                && recipe.researchPrerequisite.defName == "Machining"
                && recipe.researchPrerequisite.IsFinished && recipe.AvailableNow);
            if (gdef == null || pdef == null || recipe == null || bench == null)
            {
                FinishReload();
                return;
            }

            groundStack = null;
            foreach (Thing t in reloadMap.listerThings.ThingsOfDef(gdef))
            {
                if (t != null && t.thingIDNumber == rGroundId)
                {
                    groundStack = t as ThingWithComps;
                    break;
                }
            }

            CheckReload("reload: spare ground grenade survived (same thingID, exact cell, still forbidden, count 1)",
                groundStack != null && !groundStack.Destroyed && groundStack.Spawned
                && groundStack.stackCount == 1 && groundStack.Position == new IntVec3(rGroundX, 0, rGroundZ)
                && groundStack.IsForbidden(Faction.OfPlayer));

            rHolder = reloadMap.mapPawns.AllPawnsSpawned.FirstOrDefault(
                p => p != null && p.thingIDNumber == rHolderId);
            rEquipped = rHolder != null && rHolder.equipment != null
                ? rHolder.equipment.Primary as ThingWithComps
                : null;
            CheckReload("reload: holder pawn survived with the same equipped single-shot grenade (same thingID, still Primary, count 1)",
                rHolder != null && !rHolder.Dead && rEquipped != null
                && rEquipped.thingIDNumber == rEquippedId && rEquipped.stackCount == 1
                && rEquipped.def == gdef && !rEquipped.Destroyed);
            CheckReload("reload: holder is violence-capable (Violent work not disabled, so the forced throw can fire) ["
                + HolderDiagnostics(rHolder) + "]",
                rHolder == null || !rHolder.WorkTagIsDisabled(WorkTags.Violent));

            rT1 = reloadMap.mapPawns.AllPawnsSpawned.FirstOrDefault(
                p => p != null && p.thingIDNumber == rTargetId);
            Hediff_AsfrSolidification t1Solid = null;
            bool t1Has = rT1 != null && AsfrApi.TryGet(rT1, out t1Solid);
            CheckReload("reload: partially petrified target survived at ~0.70 with source=grenade and is not recovering",
                rT1 != null && !rT1.Dead && t1Has
                && Math.Abs(t1Solid.Severity - 0.70f) <= 0.02f
                && t1Solid.SourceKey == AsfrSolidificationRules.SourceGrenadeKey
                && !t1Solid.IsRecovering && !t1Solid.IsFullySealed);
            rProgressBeforeReload = GrenadeProgressEvents(rT1);
            CheckReload("reload: target kept both live-run grenade progress events (actual="
                + rProgressBeforeReload + ")", rProgressBeforeReload == 2);

            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(reloadMap);
            Thing_AsfrLivingStatue stStacked = statues.FirstOrDefault(
                s => s != null && s.InnerPawn != null && s.InnerPawn.thingIDNumber == rPreDamagedId);
            Thing_AsfrLivingStatue stOrig = statues.FirstOrDefault(
                s => s != null && s.InnerPawn != null && s.InnerPawn.thingIDNumber == rStatueInnerId);
            CheckReload("reload: stacked materialized statue persisted with its inner pawn and marble material",
                stStacked != null && stStacked.Spawned && stStacked.MaterialDefName == "MEASFR_Marble"
                && stStacked.InnerPawn != null && stStacked.InnerPawn.thingIDNumber == rPreDamagedId
                && !stStacked.InnerPawn.Dead && stStacked.thingIDNumber == rStackedStatueId);
            CheckReload("reload: original matrix statue fixture persisted",
                stOrig != null && stOrig.Spawned && stOrig.MaterialDefName == "MEASFR_Marble"
                && stOrig.InnerPawn != null && stOrig.InnerPawn.thingIDNumber == rStatueInnerId);

            List<Thing> leftoverProjectiles = reloadMap.listerThings.ThingsOfDef(pdef);
            CheckReload("reload: no stale projectile remained in flight across save/load",
                leftoverProjectiles != null && leftoverProjectiles.Count == 0);

            if (rHolder != null)
            {
                PinPawn(rHolder, rHolder.Position);
            }

            if (rT1 != null)
            {
                PinPawn(rT1, rT1.Position);
            }

            pinningEnabled = true;

            if (reloadFail > 0 || rHolder == null || rT1 == null || rEquipped == null)
            {
                FinishReload();
                return;
            }

            Verb verb = rHolder.equipment.PrimaryEq != null
                ? rHolder.equipment.PrimaryEq.PrimaryVerb
                : null;
            CheckReload("reload: the reloaded equipped stack still resolves PrimaryVerb to Verb_AsfrPetrifyingGrenade",
                verb is Verb_AsfrPetrifyingGrenade && verb.EquipmentSource == rEquipped);
            if (!(verb is Verb_AsfrPetrifyingGrenade))
            {
                FinishReload();
                return;
            }

            rDiagBefore = AsfrGrenadeDiagnostics.DetonationCount;
            InfoReload("reload throw #1 ordered at " + rT1.Position
                + " (expected 0.70 -> 100% sealed, equipped single-shot grenade expended 1 -> gone)");
            verb.OrderForceTarget(new LocalTargetInfo(rT1.Position));
            CapForcedJobToOneAttack(rHolder);
            reloadPhase = ReloadPhase.WaitThrow1;
            reloadPhaseStartTick = Now();
        }

        private static void TickReloadVerifyThrow1Materialized()
        {
            Thing_AsfrLivingStatue st = null;
            bool got = rT1 != null
                && Thing_AsfrLivingStatue.TryGetStatueForPawn(rT1, out st)
                && st != null && st.Spawned;
            if (!got)
            {
                if (Now() - reloadPhaseStartTick > 500)
                {
                    LogThrowDiagnostics("reload throw #1 (materialize timeout)",
                        rT1 != null ? rT1.Position : IntVec3.Invalid, rT1, true);
                    FailReload("reload throw #1: target at 0.70 did not materialize after the expected final push");
                    FinishReload();
                }

                return;
            }

            LogThrowDiagnostics("reload throw #1", rT1.Position, rT1, true);
            CheckReload("reload throw #1: reloaded single-shot grenade (capacity 1) expended and removed from Primary",
                rEquipped != null && rEquipped.Destroyed
                && rHolder.equipment.Primary == null);
            CheckReload("reload throw #1: the 0.70 target reached 100% and materialized as a marble statue holding the same pawn",
                st.Spawned && !st.Destroyed && st.InnerPawn == rT1
                && st.MaterialDefName == "MEASFR_Marble"
                && rT1 != null && !rT1.Dead && rT1.ParentHolder == st);
            Hediff_AsfrSolidification solid = null;
            bool has = rT1 != null && AsfrApi.TryGet(rT1, out solid);
            CheckReload("reload throw #1: inner pawn is fully sealed at 100% with exactly one new grenade progress event ("
                + rProgressBeforeReload + " -> " + (rProgressBeforeReload + 1) + ")",
                has && solid.IsFullySealed && Math.Abs(solid.Severity - 1f) < 0.0001f
                && !solid.IsRecovering
                && GrenadeProgressEvents(rT1) == rProgressBeforeReload + 1);
            CheckReload("reload throw #1: applied exactly once to the only eligible pawn (applied=1, skipped=0, candidates=1)",
                AsfrGrenadeDiagnostics.LastApplied == 1
                && AsfrGrenadeDiagnostics.LastSkipped == 0
                && AsfrGrenadeDiagnostics.LastCandidatePawns == 1);

            if (reloadFail > 0)
            {
                FinishReload();
                return;
            }

            ResetCurrentJobForNextOrder(rHolder);

            rAimCell2 = st.Position + new IntVec3(0, 0, -1);
            rTarget2 = SpawnColonist(rAimCell2, false);
            CheckReload("reload: fresh target spawned one cell south of the new statue at " + rAimCell2,
                rTarget2 != null && rTarget2.Spawned && rTarget2.Position == rAimCell2
                && MindExpansionEligibility.IsEligibleAdult(rTarget2));
            if (rTarget2 == null)
            {
                FinishReload();
                return;
            }

            ThingDef gdefR2 = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.GrenadeDefName);
            rEquipped = ThingMaker.MakeThing(gdefR2) as ThingWithComps;
            rHolder.equipment.AddEquipment(rEquipped);
            Verb verb2 = rHolder.equipment.PrimaryEq != null
                ? rHolder.equipment.PrimaryEq.PrimaryVerb
                : null;
            CheckReload("reload: equipped fresh single-shot grenade #2 resolves PrimaryVerb to Verb_AsfrPetrifyingGrenade",
                verb2 is Verb_AsfrPetrifyingGrenade && verb2.EquipmentSource == rEquipped);
            if (!(verb2 is Verb_AsfrPetrifyingGrenade))
            {
                FinishReload();
                return;
            }

            rDiagBefore = AsfrGrenadeDiagnostics.DetonationCount;
            InfoReload("reload throw #2 ordered at " + rAimCell2 + " (fresh single-shot grenade #2, capacity=1)");
            verb2.OrderForceTarget(new LocalTargetInfo(rAimCell2));
            CapForcedJobToOneAttack(rHolder);
            reloadPhase = ReloadPhase.WaitThrow2;
            reloadPhaseStartTick = Now();
        }

        private static void TickReloadVerifyThrow2()
        {
            LogThrowDiagnostics("reload throw #2", rAimCell2, rTarget2, true);
            CheckReload("reload throw #2: single-shot grenade #2 expended and removed from Primary",
                rEquipped != null && rEquipped.Destroyed
                && rHolder.equipment.Primary == null);
            string detail;
            bool hit = GrenadeHitOk(rTarget2, ExpectedDelta, 1, true, out detail);
            CheckReload("reload throw #2: fresh target gained exactly +0.35 once with zero injuries ["
                + detail + "]", hit);
            CheckReload("reload throw #2: applied exactly once to the only eligible pawn (applied=1, skipped=0, candidates=1)",
                AsfrGrenadeDiagnostics.LastApplied == 1
                && AsfrGrenadeDiagnostics.LastSkipped == 0
                && AsfrGrenadeDiagnostics.LastCandidatePawns == 1);

            if (reloadFail > 0)
            {
                FinishReload();
                return;
            }

            ResetCurrentJobForNextOrder(rHolder);

            ThingDef gdefR3 = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.GrenadeDefName);
            rEquipped = ThingMaker.MakeThing(gdefR3) as ThingWithComps;
            rHolder.equipment.AddEquipment(rEquipped);
            Verb verb3 = rHolder.equipment.PrimaryEq != null
                ? rHolder.equipment.PrimaryEq.PrimaryVerb
                : null;
            CheckReload("reload: equipped fresh single-shot grenade #3 resolves PrimaryVerb to Verb_AsfrPetrifyingGrenade",
                verb3 is Verb_AsfrPetrifyingGrenade && verb3.EquipmentSource == rEquipped);
            if (!(verb3 is Verb_AsfrPetrifyingGrenade))
            {
                FinishReload();
                return;
            }

            rDiagBefore = AsfrGrenadeDiagnostics.DetonationCount;
            InfoReload("reload throw #3 ordered at " + rAimCell2 + " (fresh single-shot grenade #3, capacity=1)");
            verb3.OrderForceTarget(new LocalTargetInfo(rAimCell2));
            CapForcedJobToOneAttack(rHolder);
            reloadPhase = ReloadPhase.WaitThrow3;
            reloadPhaseStartTick = Now();
        }

        private static void TickReloadVerifyThrow3()
        {
            LogThrowDiagnostics("reload throw #3", rAimCell2, rTarget2, true);
            CheckReload("reload throw #3: the last grenade destroyed the equipped stack item (1 -> gone)",
                rEquipped != null && rEquipped.Destroyed);
            CheckReload("reload throw #3: holder now has no primary equipment and no petrifying grenade verbs left",
                rHolder.equipment.Primary == null
                && rHolder.equipment.AllEquipmentListForReading.Count == 0
                && !rHolder.equipment.AllEquipmentVerbs.Any(v => v is Verb_AsfrPetrifyingGrenade));
            string detail;
            bool hit = GrenadeHitOk(rTarget2, 0.70f, 2, true, out detail);
            CheckReload("reload throw #3: fresh target stacks to 0.70 with exactly two events, still unsealed and uninjured ["
                + detail + "]", hit && !AsfrApi.IsFullySealed(rTarget2) && !AsfrApi.IsRecovering(rTarget2));
            CheckReload("reload throw #3: applied exactly once to the only eligible pawn (applied=1, skipped=0, candidates=1)",
                AsfrGrenadeDiagnostics.LastApplied == 1
                && AsfrGrenadeDiagnostics.LastSkipped == 0
                && AsfrGrenadeDiagnostics.LastCandidatePawns == 1);

            if (reloadFail > 0)
            {
                FinishReload();
                return;
            }

            rStableDiag = AsfrGrenadeDiagnostics.DetonationCount;
            rStableSeverity = CurrentSeverity(rTarget2);
            reloadPhase = ReloadPhase.WaitStable;
            reloadPhaseStartTick = Now();
        }

        // -------------------------------------------------------------------------
        // Shared live helpers
        // -------------------------------------------------------------------------
        private static void Check(string label, bool condition)
        {
            if (condition)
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

        private static void Fail(string message)
        {
            failCount++;
            Log.Error(Prefix + "FAIL " + message);
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        private static void InfoReload(string message)
        {
            Log.Message(ReloadPrefix + message);
        }

        private static void InfoOld(string message)
        {
            Log.Message(OldPrefix + message);
        }

        private static string Fs(float value)
        {
            return value.ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static bool HasSeverity(Pawn p, float expected, float tolerance = Tolerance)
        {
            if (p == null)
            {
                return false;
            }

            Hediff_AsfrSolidification solid = null;
            return AsfrApi.TryGet(p, out solid) && Math.Abs(solid.Severity - expected) <= tolerance;
        }

        private static float CurrentSeverity(Pawn p)
        {
            Hediff_AsfrSolidification solid = null;
            if (p == null || !AsfrApi.TryGet(p, out solid))
            {
                return -1f;
            }

            return solid.Severity;
        }

        private static int InjuryCount(Pawn p)
        {
            if (p == null || p.health == null || p.health.hediffSet == null)
            {
                return -1;
            }

            int count = 0;
            List<Hediff> list = p.health.hediffSet.hediffs;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is Hediff_Injury || list[i] is Hediff_MissingPart)
                {
                    count++;
                }
            }

            return count;
        }

        private static int GrenadeProgressEvents(Pawn p)
        {
            Hediff_AsfrSolidification solid = null;
            if (p == null || !AsfrApi.TryGet(p, out solid) || solid.Events == null)
            {
                return 0;
            }

            string sourceLabel = MindExpansionText.T(AsfrSolidificationRules.SourceGrenadeKey);
            int count = 0;
            for (int i = 0; i < solid.Events.Count; i++)
            {
                string entry = solid.Events[i];
                if (string.IsNullOrEmpty(entry))
                {
                    continue;
                }

                string[] parts = entry.Split('|');
                if (parts.Length >= 2
                    && (parts[0] == "MEASFR_Event_Applied" || parts[0] == "MEASFR_Event_Adjusted")
                    && parts[1] == sourceLabel)
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// One-line holder state for save-prep/reload assertions and throw
        /// timeouts: identity, cell, Violent-disabled flag (the 2026-12-18
        /// pacifist-holder failure), stance, drafted flag and current job, so
        /// a timeout can be attributed from the log alone.
        /// </summary>
        private static string HolderDiagnostics(Pawn p)
        {
            if (p == null)
            {
                return "holder=(null)";
            }

            return "holder=" + p.LabelShort + "/" + p.thingIDNumber
                + " pos=" + p.Position
                + " violentDisabled=" + p.WorkTagIsDisabled(WorkTags.Violent)
                + " stance=" + (p.stances != null && p.stances.curStance != null
                    ? p.stances.curStance.GetType().Name : "(null)")
                + " drafted=" + p.Drafted
                + " job=" + JobName(p);
        }

        /// <summary>
        /// Unconditional per-throw diagnostics, logged before any assertion of the
        /// verify step runs so a FAIL can always be attributed from the log alone:
        /// where the forced-miss scatter actually landed, how many pawns the blast
        /// considered/applied/skipped, and the target's resulting severity and
        /// grenade progress-event count. (2026-12-18: real throw #2 previously
        /// logged none of this, so its 2026-12-17 failure could not be pinned to
        /// the leftover matrix wall from the log.)
        /// </summary>
        private static void LogThrowDiagnostics(string label, IntVec3 aim, Pawn target, bool reload)
        {
            string message = label + " diagnostics: landing=" + AsfrGrenadeDiagnostics.LastCenter
                + " aim=" + aim
                + " scatter=" + Fs(Distance(AsfrGrenadeDiagnostics.LastCenter, aim))
                + " candidates=" + AsfrGrenadeDiagnostics.LastCandidatePawns
                + " applied=" + AsfrGrenadeDiagnostics.LastApplied
                + " skipped=" + AsfrGrenadeDiagnostics.LastSkipped
                + " targetSeverity=" + Fs(CurrentSeverity(target))
                + " grenadeEvents=" + GrenadeProgressEvents(target)
                + " detonations=" + AsfrGrenadeDiagnostics.DetonationCount;
            if (reload)
            {
                InfoReload(message);
            }
            else
            {
                Info(message);
            }
        }

        private static void CheckGrenadeHit(string label, Pawn pawn, float expectedSeverity, int expectedEvents,
            bool requireGrenadeSource)
        {
            string detail;
            bool ok = GrenadeHitOk(pawn, expectedSeverity, expectedEvents, requireGrenadeSource, out detail);
            Info((ok ? "PASS " : "FAIL ") + label + " [" + detail + "]");
            if (ok)
            {
                passCount++;
            }
            else
            {
                failCount++;
                Log.Error(Prefix + "FAIL " + label + " (" + detail + ")");
            }
        }

        private static bool GrenadeHitOk(Pawn pawn, float expectedSeverity, int expectedEvents,
            bool requireGrenadeSource, out string detail)
        {
            Hediff_AsfrSolidification solid = null;
            bool has = pawn != null && AsfrApi.TryGet(pawn, out solid);
            float severity = has ? solid.Severity : -1f;
            int events = pawn != null ? GrenadeProgressEvents(pawn) : -1;
            bool sourceOk = !requireGrenadeSource || (has && solid.SourceKey == AsfrSolidificationRules.SourceGrenadeKey);
            bool ok = has
                && Math.Abs(severity - expectedSeverity) <= DelayedTolerance
                && events == expectedEvents
                && sourceOk
                && !solid.IsRecovering
                && !solid.IsFullySealed
                && solid.MaterialDefName == AsfrSolidificationRules.GrenadeMaterialDefName
                && pawn.health != null
                && InjuryCount(pawn) == 0
                && Math.Abs(pawn.health.summaryHealth.SummaryHealthPercent - 1f) < 0.0001f
                && !pawn.Dead;
            detail = "severity=" + Fs(severity)
                + " expected=" + Fs(expectedSeverity) + " grenadeEvents=" + events + "/" + expectedEvents
                + " source=" + (has ? solid.SourceKey : "(none)") + " sourceOk=" + sourceOk
                + " material=" + (has ? solid.MaterialDefName : "(none)")
                + " sealed=" + (has && solid.IsFullySealed) + " recovering=" + (has && solid.IsRecovering)
                + " injuries=" + (pawn != null ? InjuryCount(pawn) : -1)
                + " summary=" + (pawn != null && pawn.health != null && pawn.health.summaryHealth != null
                    ? Fs(pawn.health.summaryHealth.SummaryHealthPercent) : "?")
                + " downed=" + (pawn != null && pawn.Downed) + " dead=" + (pawn != null && pawn.Dead)
                + " healthHediffs=" + (pawn != null && pawn.health != null && pawn.health.hediffSet != null
                    ? string.Join(",", pawn.health.hediffSet.hediffs.Select(h => h.def.defName).ToArray())
                    : "?");
            return ok;
        }

        private static float Distance(IntVec3 a, IntVec3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static int CountVisibleCells(IntVec3 center, float radius)
        {
            int n = GenRadial.NumCellsInRadius(radius);
            int count = 0;
            for (int i = 0; i < n; i++)
            {
                IntVec3 c = center + GenRadial.RadialPattern[i];
                if (c.InBounds(map) && GenSight.LineOfSight(center, c, map))
                {
                    count++;
                }
            }

            return count;
        }
    }
}
