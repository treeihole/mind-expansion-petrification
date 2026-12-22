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
    public static class AsfrM3Batch2Runner
    {
        public const string Prefix = "[ASFR-M3B2] ";
        private const int RenderFrames = 10;
        private const float TimeoutSeconds = 240f;

        public static bool Active;

        private static bool finished;
        private static int passCount;
        private static int failCount;
        private static float startReal;
        private static Phase phase;
        private static int waitFrames;
        private static float fileWaitStart;
        private static long lastLen;
        private static float stableSince;
        private static string shotDir;
        private static string currentFile;
        private static Map map;
        private static IntVec3 stageOrigin;
        private static readonly List<Pawn> actors = new List<Pawn>();
        private static readonly List<Thing> propsSpawned = new List<Thing>();
        private static Building_Bed testBed;

        private enum Phase
        {
            Select,
            VerifyMaterialsAndAssets,
            SetupShot1SideBySide,
            WaitFrames,
            WaitFile,
            SetupShot2FourFacings,
            SetupShot3ApparelAndCard,
            SetupShot4DownedAndBed,
            SetupShot5UnsealedClean,
            Done
        }

        private static Phase nextSetupPhase;

        public static void Begin()
        {
            Active = true;
            finished = false;
            passCount = 0;
            failCount = 0;
            startReal = Time.realtimeSinceStartup;
            phase = Phase.Select;
            actors.Clear();
            propsSpawned.Clear();
            shotDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "Screenshots_M3B2");
            Directory.CreateDirectory(shotDir);
            Info("begin Batch 2 vanilla sculpture prototype, stuff mapping, and visual verification -> " + shotDir);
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
                    case Phase.Select:
                        StepSelect();
                        break;
                    case Phase.VerifyMaterialsAndAssets:
                        StepVerifyMaterialsAndAssets();
                        break;
                    case Phase.SetupShot1SideBySide:
                        StepSetupShot1();
                        break;
                    case Phase.SetupShot2FourFacings:
                        StepSetupShot2();
                        break;
                    case Phase.SetupShot3ApparelAndCard:
                        StepSetupShot3();
                        break;
                    case Phase.SetupShot4DownedAndBed:
                        StepSetupShot4();
                        break;
                    case Phase.SetupShot5UnsealedClean:
                        StepSetupShot5();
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

            if (Find.TickManager != null)
            {
                if (phase == Phase.WaitFrames || phase == Phase.WaitFile)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                }
                else
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }
            }

            if (phase == Phase.WaitFrames)
            {
                waitFrames--;
                if (waitFrames <= 0)
                {
                    if (File.Exists(currentFile))
                    {
                        File.Delete(currentFile);
                    }

                    ScreenCapture.CaptureScreenshot(currentFile);
                    fileWaitStart = Time.realtimeSinceStartup;
                    lastLen = 0;
                    stableSince = 0f;
                    phase = Phase.WaitFile;
                    Info("captured request " + Path.GetFileName(currentFile));
                }
            }
            else if (phase == Phase.WaitFile)
            {
                float now = Time.realtimeSinceStartup;
                if (now - fileWaitStart > 15f)
                {
                    Fail("screenshot file timeout: " + Path.GetFileName(currentFile));
                    Finish();
                    return;
                }

                if (!File.Exists(currentFile))
                {
                    return;
                }

                long len = new FileInfo(currentFile).Length;
                if (len <= 0)
                {
                    return;
                }

                if (len != lastLen)
                {
                    lastLen = len;
                    stableSince = now;
                    return;
                }

                if (now - stableSince < 0.25f)
                {
                    return;
                }

                Check("screenshot written " + Path.GetFileName(currentFile) + " bytes=" + len, len > 2000);
                if (Find.WindowStack != null && Find.WindowStack.IsOpen(typeof(Dialog_InfoCard)))
                {
                    Find.WindowStack.TryRemove(typeof(Dialog_InfoCard), false);
                }

                if (nextSetupPhase == Phase.Done)
                {
                    Finish();
                }
                else
                {
                    phase = nextSetupPhase;
                }
            }
        }

        private static void StepSelect()
        {
            map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null)
            {
                return;
            }

            // Pick a clean, open outdoor unroofed patch for side-by-side comparison.
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 25,
                c => IsClearStage(c, map),
                out stageOrigin))
            {
                stageOrigin = map.Center;
            }

            // Clear plants/debris on stage so visuals are spotless.
            for (int dz = -4; dz <= 4; dz++)
            {
                for (int dx = -5; dx <= 5; dx++)
                {
                    IntVec3 cell = stageOrigin + new IntVec3(dx, 0, dz);
                    if (!cell.InBounds(map))
                    {
                        continue;
                    }

                    List<Thing> things = cell.GetThingList(map).ToList();
                    for (int i = 0; i < things.Count; i++)
                    {
                        Thing t = things[i];
                        if (t is Plant || t.def.category == ThingCategory.Item)
                        {
                            t.Destroy(DestroyMode.Vanish);
                        }
                    }

                    if (map.terrainGrid != null)
                    {
                        TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("TileSandstone")
                            ?? TerrainDefOf.Soil;
                        map.terrainGrid.SetTerrain(cell, floor);
                    }
                }
            }

            actors.Clear();
            List<Pawn> existing = map.mapPawns.FreeColonistsSpawned
                .Where(p => MindExpansionEligibility.IsEligibleAdult(p) && !p.Dead && !p.Downed)
                .ToList();
            for (int i = 0; i < existing.Count && actors.Count < 4; i++)
            {
                actors.Add(existing[i]);
            }

            while (actors.Count < 4)
            {
                Pawn added = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    PawnKindDefOf.Colonist,
                    Faction.OfPlayer,
                    PawnGenerationContext.NonPlayer,
                    map.Tile,
                    fixedBiologicalAge: 28f));
                GenSpawn.Spawn(added, stageOrigin + new IntVec3(actors.Count - 2, 0, 2), map);
                actors.Add(added);
            }

            // Give actor 0 a visible hairstyle + full beard, and actor 1 a distinct non-bald hairstyle.
            HairDef visibleHair0 = DefDatabase<HairDef>.AllDefsListForReading
                .FirstOrDefault(h => h != null && !h.noGraphic && h.defName != "Bald" && h.defName != "Shaved");
            HairDef visibleHair1 = DefDatabase<HairDef>.AllDefsListForReading
                .LastOrDefault(h => h != null && !h.noGraphic && h.defName != "Bald" && h.defName != "Shaved" && h != visibleHair0)
                ?? visibleHair0;
            BeardDef fullBeard = DefDatabase<BeardDef>.AllDefsListForReading
                .FirstOrDefault(b => b != null && !b.noGraphic && b != BeardDefOf.NoBeard);

            if (visibleHair0 != null && actors[0].story != null) actors[0].story.hairDef = visibleHair0;
            if (fullBeard != null && actors[0].style != null) actors[0].style.beardDef = fullBeard;
            if (visibleHair1 != null && actors[1].story != null) actors[1].story.hairDef = visibleHair1;
            if (visibleHair0 != null && actors[2].story != null) actors[2].story.hairDef = visibleHair0;
            if (visibleHair1 != null && actors[3].story != null) actors[3].story.hairDef = visibleHair1;
            if (fullBeard != null && actors[3].style != null) actors[3].style.beardDef = fullBeard;

            for (int i = 0; i < actors.Count; i++)
            {
                actors[i].Drawer.renderer.SetAllGraphicsDirty();
                PortraitsCache.SetDirty(actors[i]);
            }

            phase = Phase.VerifyMaterialsAndAssets;
        }

        private static void StepVerifyMaterialsAndAssets()
        {
            ThingDef sculptureLarge = DefDatabase<ThingDef>.GetNamed("SculptureLarge");
            ThingDef blocksMarble = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            ThingDef gold = DefDatabase<ThingDef>.GetNamed("Gold");

            AsfrMaterialDef marbleMat = DefDatabase<AsfrMaterialDef>.GetNamed("MEASFR_Marble");
            AsfrMaterialDef goldMat = DefDatabase<AsfrMaterialDef>.GetNamed("MEASFR_Gold");
            AsfrMaterialDef obsidianMat = DefDatabase<AsfrMaterialDef>.GetNamed("MEASFR_Obsidian");
            AsfrMaterialDef iceMat = DefDatabase<AsfrMaterialDef>.GetNamed("MEASFR_Ice");

            Check("MEASFR_Marble resolved BlocksMarble",
                marbleMat.ResolvedInfo.HasVanillaStuff
                && marbleMat.ResolvedInfo.StuffDef == blocksMarble
                && marbleMat.ResolvedInfo.EffectiveSurfaceKind == AsfrMaterialSurfaceKind.Stone
                && !marbleMat.ResolvedInfo.UsedFallback);
            Check("MEASFR_Marble color matches SculptureLarge.GetColorForStuff(BlocksMarble)",
                ColorsClose(marbleMat.ResolvedInfo.DisplayColor, sculptureLarge.GetColorForStuff(blocksMarble)));
            Check("MEASFR_Marble beauty/durability factors match vanilla BlocksMarble",
                Math.Abs(marbleMat.ResolvedInfo.BeautyFactor - 1.35f) < 0.01f
                && Math.Abs(marbleMat.ResolvedInfo.BeautyOffset - 1f) < 0.01f
                && Math.Abs(marbleMat.ResolvedInfo.DurabilityFactor - 1.2f) < 0.01f);

            Check("MEASFR_Gold resolved Gold",
                goldMat.ResolvedInfo.HasVanillaStuff
                && goldMat.ResolvedInfo.StuffDef == gold
                && goldMat.ResolvedInfo.EffectiveSurfaceKind == AsfrMaterialSurfaceKind.Metal
                && goldMat.ResolvedInfo.SmallVolume
                && !goldMat.ResolvedInfo.UsedFallback);
            Check("MEASFR_Gold color matches SculptureLarge.GetColorForStuff(Gold)",
                ColorsClose(goldMat.ResolvedInfo.DisplayColor, sculptureLarge.GetColorForStuff(gold)));
            Check("MEASFR_Gold beauty/durability factors match vanilla Gold",
                Math.Abs(goldMat.ResolvedInfo.BeautyFactor - 4.0f) < 0.01f
                && Math.Abs(goldMat.ResolvedInfo.BeautyOffset - 20f) < 0.01f
                && Math.Abs(goldMat.ResolvedInfo.DurabilityFactor - 0.6f) < 0.01f);

            string[] extended = { "MEASFR_Granite", "MEASFR_Limestone", "MEASFR_Sandstone", "MEASFR_Slate", "MEASFR_Steel", "MEASFR_Plasteel", "MEASFR_Silver", "MEASFR_Jade" };
            for (int i = 0; i < extended.Length; i++)
            {
                AsfrMaterialDef ext = DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(extended[i]);
                Check("extended material resolved " + extended[i],
                    ext != null && ext.ResolvedInfo.HasVanillaStuff && !ext.ResolvedInfo.UsedFallback);
            }

            Check("legacy MEASFR_Obsidian loads without DLC",
                obsidianMat != null && !obsidianMat.ResolvedInfo.HasVanillaStuff && !obsidianMat.ResolvedInfo.UsedFallback);
            Check("legacy MEASFR_Ice loads without DLC",
                iceMat != null && !iceMat.ResolvedInfo.HasVanillaStuff && !iceMat.ResolvedInfo.UsedFallback);

            // Anti-mixup diagnostic fallback verification: rock Marble, ChunkMarble, and missing Obsidian must be rejected.
            AsfrResolvedMaterialInfo rockProbe = AsfrMaterialDef.TestResolveStuffDef("Marble", Color.white);
            AsfrResolvedMaterialInfo chunkProbe = AsfrMaterialDef.TestResolveStuffDef("ChunkMarble", Color.white);
            AsfrResolvedMaterialInfo missingProbe = AsfrMaterialDef.TestResolveStuffDef("Obsidian", Color.black);
            Check("rock Marble rejected as invalid stuff with fallback", !rockProbe.HasVanillaStuff && rockProbe.UsedFallback);
            Check("ChunkMarble rejected as invalid stuff with fallback", !chunkProbe.HasVanillaStuff && chunkProbe.UsedFallback);
            Check("missing Odyssey Obsidian falls back cleanly without crash", !missingProbe.HasVanillaStuff && missingProbe.UsedFallback);

            // Verify all original textures resolved (not BadTex).
            string[] texPaths =
            {
                "Things/Plant/MEASFR_PetrifyingFloraWild/WildFlora_A",
                "Things/Plant/MEASFR_PetrifyingFloraWild_Immature/WildFlora_Immature_A",
                "Things/Plant/MEASFR_PetrifyingFlora/CultFlora_A",
                "Things/Plant/MEASFR_PetrifyingFlora_Immature/CultFlora_Immature_A",
                "Things/Item/Resource/MEASFR_PetrifyingResin/MEASFR_PetrifyingResin_a",
                "Things/Item/Drug/MEASFR_CatalystVial/MEASFR_CatalystVial_a",
                "Things/Item/Resource/MEASFR_ResonanceAntidote/MEASFR_ResonanceAntidote_a"
            };
            for (int i = 0; i < texPaths.Length; i++)
            {
                Texture2D tex = ContentFinder<Texture2D>.Get(texPaths[i], false);
                Check("original texture loaded: " + texPaths[i], tex != null && tex != BaseContent.BadTex);
            }

            // Verify material durability does NOT alter Pawn body part HP.
            float hpBefore = actors[0].health.summaryHealth.SummaryHealthPercent;
            float torsoMaxBefore = actors[0].RaceProps.body.corePart.def.GetMaxHealth(actors[0]);
            AsfrApi.Apply(actors[0], "MEASFR_Gold", 1.0f, AsfrSolidificationRules.SourceDebugKey, true);
            float hpAfterGold = actors[0].health.summaryHealth.SummaryHealthPercent;
            float torsoMaxAfterGold = actors[0].RaceProps.body.corePart.def.GetMaxHealth(actors[0]);
            Check("material durability does not alter pawn HP",
                Math.Abs(hpBefore - hpAfterGold) < 0.001f && Math.Abs(torsoMaxBefore - torsoMaxAfterGold) < 0.001f);

            phase = Phase.SetupShot1SideBySide;
        }

        private static void StepSetupShot1()
        {
            ThingDef sculptureLarge = DefDatabase<ThingDef>.GetNamed("SculptureLarge");
            ThingDef blocksMarble = DefDatabase<ThingDef>.GetNamed("BlocksMarble");
            ThingDef gold = DefDatabase<ThingDef>.GetNamed("Gold");

            // Lineup: [Vanilla Marble Sculpture] [ASFR Marble Statue] [Vanilla Gold Sculpture] [ASFR Gold Statue]
            Thing marbleSculp = ThingMaker.MakeThing(sculptureLarge, blocksMarble);
            GenSpawn.Spawn(marbleSculp, stageOrigin + new IntVec3(-3, 0, 1), map);
            propsSpawned.Add(marbleSculp);

            Thing goldSculp = ThingMaker.MakeThing(sculptureLarge, gold);
            GenSpawn.Spawn(goldSculp, stageOrigin + new IntVec3(1, 0, 1), map);
            propsSpawned.Add(goldSculp);

            PlacePawn(actors[0], stageOrigin + new IntVec3(-1, 0, 1), Rot4.South);
            PlacePawn(actors[1], stageOrigin + new IntVec3(3, 0, 1), Rot4.South);
            AsfrApi.Apply(actors[0], "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            AsfrApi.Apply(actors[1], "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);

            // Equip test eyewear on actor 1 to verify glasses glint on gold statue.
            EquipEyewear(actors[1]);

            // Show original Batch 2 flora & item art right in front of the lineup.
            Plant wild = GenSpawn.Spawn(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.WildFloraDefName), stageOrigin + new IntVec3(-3, 0, -1), map) as Plant;
            if (wild != null) { wild.Growth = 0.92f; propsSpawned.Add(wild); }
            Plant cult = GenSpawn.Spawn(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.FloraDefName), stageOrigin + new IntVec3(-1, 0, -1), map) as Plant;
            if (cult != null) { cult.Growth = 0.92f; propsSpawned.Add(cult); }
            Thing resin = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.ResinItemDefName));
            resin.stackCount = 12;
            GenSpawn.Spawn(resin, stageOrigin + new IntVec3(1, 0, -1), map);
            propsSpawned.Add(resin);
            Thing vial = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.CatalystItemDefName));
            vial.stackCount = 3;
            GenSpawn.Spawn(vial, stageOrigin + new IntVec3(2, 0, -1), map);
            propsSpawned.Add(vial);
            Thing anti = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName));
            anti.stackCount = 2;
            GenSpawn.Spawn(anti, stageOrigin + new IntVec3(3, 0, -1), map);
            propsSpawned.Add(anti);

            // Keep actors 2 and 3 off-stage for Shot 1.
            PlacePawn(actors[2], stageOrigin + new IntVec3(-4, 0, 4), Rot4.South);
            PlacePawn(actors[3], stageOrigin + new IntVec3(4, 0, 4), Rot4.South);

            Check("marble hediff inspect includes BlocksMarble stuff info",
                AsfrApi.TryGet(actors[0], out Hediff_AsfrSolidification hm)
                && hm.GetInspectString().Contains(blocksMarble.label));
            Check("gold hediff inspect includes Gold stuff info",
                AsfrApi.TryGet(actors[1], out Hediff_AsfrSolidification hg)
                && hg.GetInspectString().Contains(gold.label));

            VerifyHairAndBeardNodesPresent(actors[0], "actor0_marble");
            VerifyHairNodePresent(actors[1], "actor1_gold");

            QueueShot("01_marble_gold_sidebyside_south.png", stageOrigin.ToVector3Shifted(), 3.6f, Phase.SetupShot2FourFacings);
        }

        private static void StepSetupShot2()
        {
            // Four standing facings (South, East, West, North) at 65% + two sealed statues above for clear multi-angle inspection.
            PlacePawn(actors[0], stageOrigin + new IntVec3(-2, 0, 0), Rot4.South);
            PlacePawn(actors[1], stageOrigin + new IntVec3(0, 0, 0), Rot4.East);
            PlacePawn(actors[2], stageOrigin + new IntVec3(2, 0, 0), Rot4.West);
            PlacePawn(actors[3], stageOrigin + new IntVec3(4, 0, 0), Rot4.North);

            AsfrApi.Apply(actors[0], "MEASFR_Marble", 0.60f, AsfrSolidificationRules.SourceDebugKey, true);
            AsfrApi.Apply(actors[1], "MEASFR_Gold", 0.60f, AsfrSolidificationRules.SourceDebugKey, true);
            AsfrApi.Apply(actors[2], "MEASFR_Marble", 0.60f, AsfrSolidificationRules.SourceDebugKey, true);
            AsfrApi.Apply(actors[3], "MEASFR_Gold", 0.60f, AsfrSolidificationRules.SourceDebugKey, true);

            QueueShot("02_four_facings_marble_gold.png", (stageOrigin + new IntVec3(1, 0, 0)).ToVector3Shifted(), 3.6f, Phase.SetupShot3ApparelAndCard);
        }

        private static void StepSetupShot3()
        {
            // Seal actors 0 & 1 back to 100%, equip hat on actor 0 (Marble) & open Dialog_InfoCard on actor 0.
            AsfrApi.Apply(actors[0], "MEASFR_Marble", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            AsfrApi.Apply(actors[1], "MEASFR_Gold", 1.00f, AsfrSolidificationRules.SourceDebugKey, true);
            ThingDef hatDef = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_CowboyHat")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_Tuque");
            if (hatDef != null)
            {
                ThingDef stuff = GenStuff.DefaultStuffFor(hatDef);
                Apparel hat = ThingMaker.MakeThing(hatDef, stuff) as Apparel;
                if (hat != null)
                {
                    actors[0].apparel.Wear(hat, false, false);
                }
            }

            PlacePawn(actors[0], stageOrigin + new IntVec3(-1, 0, 0), Rot4.South);
            PlacePawn(actors[1], stageOrigin + new IntVec3(1, 0, 0), Rot4.South);
            Find.Selector.ClearSelection();
            Find.Selector.Select(actors[0], false, false);
            Find.WindowStack.Add(new Dialog_InfoCard(actors[0]));

            QueueShot("03_hat_glasses_portrait_card.png", stageOrigin.ToVector3Shifted(), 3.6f, Phase.SetupShot4DownedAndBed);
        }

        private static void StepSetupShot4()
        {
            // Put actor 0 (Marble 100%) in bed & actor 1 (Gold 100%) downed next to bed.
            ThingDef bedDef = DefDatabase<ThingDef>.GetNamed("Bed");
            testBed = GenSpawn.Spawn(ThingMaker.MakeThing(bedDef, ThingDefOf.WoodLog), stageOrigin + new IntVec3(-1, 0, 0), map) as Building_Bed;
            testBed.SetFaction(Faction.OfPlayer);
            propsSpawned.Add(testBed);

            PlacePawn(actors[0], testBed.Position, Rot4.South);
            Job layJob = JobMaker.MakeJob(JobDefOf.LayDown, testBed);
            actors[0].jobs.StartJob(layJob, JobCondition.InterruptForced);

            PlacePawn(actors[1], stageOrigin + new IntVec3(2, 0, 0), Rot4.South);

            QueueShot("04_downed_and_bed_marble_gold.png", stageOrigin.ToVector3Shifted(), 3.6f, Phase.SetupShot5UnsealedClean);
        }

        private static void StepSetupShot5()
        {
            // Unseal all actors -> confirm full visual & portrait cleanup.
            for (int i = 0; i < actors.Count; i++)
            {
                AsfrApi.Remove(actors[i]);
                Hediff_AsfrSolidification rem;
                Check("unsealed pawn " + i + " has no ASFR hediff", !AsfrApi.TryGet(actors[i], out rem));
            }

            PlacePawn(actors[0], stageOrigin + new IntVec3(-1, 0, 1), Rot4.South);
            PlacePawn(actors[1], stageOrigin + new IntVec3(3, 0, 1), Rot4.South);

            QueueShot("05_unsealed_clean_restore.png", stageOrigin.ToVector3Shifted(), 3.6f, Phase.Done);
        }

        private static void VerifyHairAndBeardNodesPresent(Pawn p, string tag)
        {
            p.Drawer.renderer.renderTree.EnsureInitialized(PawnRenderFlags.None);
            bool hasHair = HasRenderNodeType(p.Drawer.renderer.renderTree.rootNode, typeof(AsfrRenderNode_Hair));
            bool hasBeard = HasRenderNodeType(p.Drawer.renderer.renderTree.rootNode, typeof(AsfrRenderNode_Beard));
            bool hasHead = HasRenderNodeType(p.Drawer.renderer.renderTree.rootNode, typeof(AsfrRenderNode_Head));
            bool hasBody = HasRenderNodeType(p.Drawer.renderer.renderTree.rootNode, typeof(AsfrRenderNode_Body));
            Check(tag + " render tree has Body/Head/Hair/Beard nodes", hasBody && hasHead && hasHair && hasBeard);
        }

        private static void VerifyHairNodePresent(Pawn p, string tag)
        {
            p.Drawer.renderer.renderTree.EnsureInitialized(PawnRenderFlags.None);
            bool hasHair = HasRenderNodeType(p.Drawer.renderer.renderTree.rootNode, typeof(AsfrRenderNode_Hair));
            Check(tag + " render tree has Hair node", hasHair);
        }

        private static bool HasRenderNodeType(PawnRenderNode node, Type targetType)
        {
            if (node == null)
            {
                return false;
            }

            if (targetType.IsInstanceOfType(node))
            {
                return true;
            }

            if (node.children != null)
            {
                for (int i = 0; i < node.children.Length; i++)
                {
                    if (HasRenderNodeType(node.children[i], targetType))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static void EquipEyewear(Pawn p)
        {
            ThingDef glassesDef = DefDatabase<ThingDef>.GetNamedSilentFail("ASFR_SmokeTestGlasses");
            if (glassesDef == null || p.apparel == null)
            {
                return;
            }

            ThingDef stuff = GenStuff.DefaultStuffFor(glassesDef);
            Apparel glasses = ThingMaker.MakeThing(glassesDef, stuff) as Apparel;
            if (glasses != null)
            {
                p.apparel.Wear(glasses, false, false);
            }
        }

        private static void PlacePawn(Pawn p, IntVec3 cell, Rot4 rot)
        {
            p.Position = cell;
            p.Rotation = rot;
            if (p.pather != null)
            {
                p.pather.StopDead();
            }

            if (p.jobs != null)
            {
                p.jobs.EndCurrentJob(JobCondition.InterruptForced, false, true);
            }
        }

        private static void QueueShot(string filename, Vector3 camCenter, float camSize, Phase afterShot)
        {
            currentFile = Path.Combine(shotDir, filename);
            nextSetupPhase = afterShot;
            CameraJumper.TryJump(stageOrigin, map, CameraJumper.MovementMode.Cut);
            Find.CameraDriver.SetRootPosAndSize(camCenter, camSize);
            waitFrames = RenderFrames;
            phase = Phase.WaitFrames;
        }

        private static bool IsClearStage(IntVec3 c, Map m)
        {
            for (int dz = -3; dz <= 3; dz++)
            {
                for (int dx = -4; dx <= 4; dx++)
                {
                    IntVec3 p = c + new IntVec3(dx, 0, dz);
                    if (!p.InBounds(m) || p.Fogged(m) || p.Roofed(m) || !p.Standable(m) || p.GetEdifice(m) != null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool ColorsClose(Color a, Color b)
        {
            return Math.Abs(a.r - b.r) < 0.02f && Math.Abs(a.g - b.g) < 0.02f && Math.Abs(a.b - b.b) < 0.02f;
        }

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

        private static void Fail(string msg)
        {
            failCount++;
            Log.Error(Prefix + "FAIL " + msg);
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
            Info("SUMMARY pass=" + passCount + " fail=" + failCount);
            if (failCount == 0)
            {
                Log.Message(Prefix + "RESULT=PASS");
            }
            else
            {
                Log.Error(Prefix + "RESULT=FAIL");
            }

            SmokeRunner.EndM3Batch2();
        }

        private static void Info(string msg)
        {
            Log.Message(Prefix + msg);
        }
    }
}
