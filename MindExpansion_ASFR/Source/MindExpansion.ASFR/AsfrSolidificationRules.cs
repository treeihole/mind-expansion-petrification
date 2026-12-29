using MindExpansion;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    public struct AsfrTendPrognosis
    {
        public bool HasTendRecord;
        public float RecordedQuality;
        public bool ResistanceProjectedFirst;
        public int EstimatedHoursToOutcome;
        public int ProjectedSecondaryPercent;
        public int UntendedHoursToSeal;
    }

    public static class AsfrSolidificationRules
    {
        public const string HediffDefName = "MEASFR_Solidification";
        public const string ThoughtDefName = "MEASFR_SolidificationThought";
        public const string AntidoteItemDefName = "MEASFR_ResonanceAntidote";
        public const string CatalystItemDefName = "MEASFR_CatalystVial";
        public const string ResinItemDefName = "MEASFR_PetrifyingResin";
        public const string FloraDefName = "MEASFR_PetrifyingFlora";
        public const string WildFloraDefName = "MEASFR_PetrifyingFloraWild";
        public const string ResearchDefName = "MEASFR_ResonanceDeSolidification";
        public const string CultivationResearchDefName = "MEASFR_PetrifyingFloraCultivation";
        public const string WildSproutIncidentDefName = "MEASFR_WildPetrifyingFloraSprout";
        public const string CatalystRecipeDefName = "MEASFR_CatalystVialRecipe";
        public const string CatalystRefinedRecipeDefName = "MEASFR_CatalystVialRefinedRecipe";
        public const string CatalystGeneralRecipeDefName = "MEASFR_CatalystVialRecipe_General";
        public const string CatalystRefinedGeneralRecipeDefName = "MEASFR_CatalystVialRefinedRecipe_General";
        public const string ProvokeFloraJobDefName = "MEASFR_ProvokePetrifyingFlora";
        public const string ProvokeFloraWorkGiverDefName = "MEASFR_ProvokePetrifyingFloraWork";
        public const string DisplayStandDefName = "MEASFR_LivingDisplayStand";
        public const string LivingStatueDefName = "MEASFR_LivingStatue";
        public const string LivingStatueCategoryDefName = "MEASFR_LivingStatues";
        public const string CarryToStandJobDefName = "MEASFR_CarryToDisplayStand";
        public const string CarryStatueToStandJobDefName = "MEASFR_CarryStatueToStand";
        public const string UnsealStatueJobDefName = "MEASFR_UnsealStatue";
        public const string RepairStatueJobDefName = "MEASFR_RepairStatue";
        public const string RepairStatueWorkGiverDefName = "MEASFR_RepairStatueWork";
        public const string AdministerAnimalCatalystJobDefName = "MEASFR_AdministerAnimalCatalyst";
        public const string ReclaimStatueJobDefName = "MEASFR_ReclaimStatue";
        public const string AdmireSealedJobDefName = "MEASFR_AdmireSealedPawn";
        public const string WipeSealedJobDefName = "MEASFR_WipeSealedPawn";
        public const string TouchStatueJobDefName = "MEASFR_TouchLivingStatue";
        public const string WhisperStatueJobDefName = "MEASFR_WhisperToLivingStatue";
        public const string CarryToStandWorkGiverDefName = "MEASFR_CarryToDisplayStandWork";
        public const string CarryStatueToStandWorkGiverDefName = "MEASFR_CarryStatueToStandWork";
        public const string UnsealStatueWorkGiverDefName = "MEASFR_UnsealStatueWork";
        public const string WipeSealedWorkGiverDefName = "MEASFR_WipeSealedPawnWork";
        public const string HistoryRecordDefName = "MEASFR_ExposureHistory";
        public const string DefaultMaterialDefName = "MEASFR_Marble";
        public const string GoldMaterialDefName = "MEASFR_Gold";
        public const string SteelMaterialDefName = "MEASFR_Steel";
        public const string UraniumMaterialDefName = "MEASFR_Uranium";

        public const float InitialSeverity = 0.01f;
        public const float CatalystSeverity = 0.15f;
        public const float FloraMinSeverity = 0.10f;
        public const float FloraMaxSeverity = 0.20f;
        public const float SpreadSeverity = 0.31f;
        public const float RestrictedSeverity = 0.71f;
        public const float SealedSeverity = 1.00f;
        public const float DailyGrowth = 0.55f;
        public const float VanillaSeverityPerDayNotImmune = 0.55f;
        public const float VanillaSeverityPerDayTended = -0.45f;
        public const float VanillaImmunityPerDaySick = 0.38f;
        public const float VanillaSeverityPerDayImmune = -0.65f;
        public const float VanillaImmunityPerDayNotSick = -0.08f;
        public const int TicksPerDay = 60000;
        public const int TicksPerHour = 2500;
        public const int TendIntervalTicks = 30000;
        public const int TendedMonologueTicks = 5000;
        public const int AntidoteRecoveryTicks = 12500;
        public const int NaturalRecoveryTicks = 15000;
        public const float ResistancePerTendQuality = 0.35f;
        public const int EventLogLimit = 16;
        public const float FloraRadius = 3.5f;
        public const int FloraCooldownTicks = 180000;
        public const int FloraProvokeSafeWindowTicks = 30000;
        public const float FloraProvokeMinRange = 4.6f;
        public const float FloraProvokeMaxRange = 6.5f;

        public const string SourceCatalystKey = "MEASFR_Source_Catalyst";
        public const string SourceFloraKey = "MEASFR_Source_Flora";
        public const string SourceDebugKey = "MEASFR_Source_Debug";
        public const string SourceOtherKey = "MEASFR_Source_Other";
        public const string SourceGrenadeKey = "MEASFR_Source_Grenade";
        public const string SourceRingKey = "MEASFR_Source_SolidificationRing";
        public const string SourceSteelificationLanceKey = "MEASFR_Source_SteelificationLance";
        public const string SourceSteelificationLanceLegacyKey = "MEASFR_Source_SteelificationLance_Legacy";

        // M3 small item: single-material (marble) petrifying grenade prototype.
        // All numbers below are trial balance values, kept in one place for later tuning.
        public const string GrenadeDefName = "MEASFR_PetrifyingGrenade";
        public const string GrenadeProjectileDefName = "MEASFR_Proj_PetrifyingGrenade";
        public const string GrenadeRecipeDefName = "MEASFR_PetrifyingGrenadeRecipe";
        public const string GrenadeMaterialDefName = "MEASFR_Marble";
        public const float GrenadeExplosionRadius = 2.9f;
        public const float GrenadeSeverityDelta = 0.35f;
        public const int GrenadeStackLimit = 1;
        public const int GrenadeAmmoCapacity = 1;

        public const string ScenarioFirst = "First";
        public const string ScenarioRepeat = "Repeat";
        public const string ScenarioSpread = "Spread";
        public const string ScenarioRestricted = "Restricted";
        public const string ScenarioSealed = "Sealed";
        public const string ScenarioTended = "Tended";
        public const string ScenarioReversing = "Reversing";
        public const string ScenarioReleased = "Released";

        public static readonly string[] MaterialDefNames =
        {
            "MEASFR_Marble",
            "MEASFR_Gold",
            "MEASFR_Granite",
            "MEASFR_Limestone",
            "MEASFR_Sandstone",
            "MEASFR_Slate",
            "MEASFR_Steel",
            "MEASFR_Plasteel",
            "MEASFR_Silver",
            "MEASFR_Jade",
            "MEASFR_Uranium"
        };

        private static System.Collections.Generic.Dictionary<TerrainDef, string> naturalRockTerrainMap;
        private static System.Collections.Generic.HashSet<TerrainDef> roughHewnTerrainSet;

        public static void PrewarmNaturalRockTerrains()
        {
            naturalRockTerrainMap = new System.Collections.Generic.Dictionary<TerrainDef, string>();
            roughHewnTerrainSet = new System.Collections.Generic.HashSet<TerrainDef>();

            System.Collections.Generic.IReadOnlyList<ThingDef> allThings = DefDatabase<ThingDef>.AllDefsListForReading;
            for (int i = 0; i < allThings.Count; i++)
            {
                ThingDef def = allThings[i];
                if (def == null || def.building == null || !def.building.isNaturalRock || def.building.isResourceRock)
                {
                    continue;
                }

                string mappedMaterial = MapNaturalRockToMaterialDefName(def.defName);
                if (string.IsNullOrEmpty(mappedMaterial)
                    || DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(mappedMaterial) == null)
                {
                    continue;
                }

                if (def.building.naturalTerrain != null)
                {
                    naturalRockTerrainMap[def.building.naturalTerrain] = mappedMaterial;
                }

                if (def.building.leaveTerrain != null)
                {
                    roughHewnTerrainSet.Add(def.building.leaveTerrain);
                }
            }
        }

        private static void EnsureNaturalRockTerrainsReady()
        {
            if (naturalRockTerrainMap == null || roughHewnTerrainSet == null)
            {
                PrewarmNaturalRockTerrains();
            }
        }

        /// <summary>
        /// Returns true ONLY for exposed natural rough stone surfaces (building.naturalTerrain,
        /// e.g. Marble_Rough, Granite_Rough). Explicitly excludes mined rough-hewn stone,
        /// smoothed stone, constructed stone tiles, soil, sand, and non-rock terrain.
        /// </summary>
        public static bool TryGetNaturalRoughRockMaterial(TerrainDef terrain, out string materialDefName)
        {
            materialDefName = null;
            if (terrain == null || !terrain.natural)
            {
                return false;
            }

            EnsureNaturalRockTerrainsReady();
            return naturalRockTerrainMap.TryGetValue(terrain, out materialDefName);
        }

        public static bool IsRoughHewnStoneTerrain(TerrainDef terrain)
        {
            if (terrain == null)
            {
                return false;
            }

            EnsureNaturalRockTerrainsReady();
            return roughHewnTerrainSet.Contains(terrain);
        }

        /// <summary>
        /// Resolves flora solidification material strictly from the plant's own cell terrain.
        /// Never overrides a Granite cell with Marble merely because the map also contains Marble.
        /// </summary>
        public static string ResolveMaterialForFloraCell(Map map, IntVec3 cell)
        {
            if (map != null && cell.InBounds(map))
            {
                TerrainDef terrain = cell.GetTerrain(map);
                string cellMat;
                if (TryGetNaturalRoughRockMaterial(terrain, out cellMat) && !string.IsNullOrEmpty(cellMat))
                {
                    return cellMat;
                }

                // Fallback for legacy planted/pre-existing flora on rough-hewn or smoothed stone: match rock prefix if present.
                if (terrain != null && !string.IsNullOrEmpty(terrain.defName))
                {
                    int idx = terrain.defName.IndexOf('_');
                    if (idx > 0)
                    {
                        string mapped = MapNaturalRockToMaterialDefName(terrain.defName.Substring(0, idx));
                        if (!string.IsNullOrEmpty(mapped) && DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(mapped) != null)
                        {
                            return mapped;
                        }
                    }
                }
            }

            return DefaultMaterialDefName;
        }

        public static string GetMaterialShortSuffix(string materialDefName)
        {
            if (string.IsNullOrEmpty(materialDefName))
            {
                return "Marble";
            }

            const string prefix = "MEASFR_";
            return materialDefName.StartsWith(prefix) ? materialDefName.Substring(prefix.Length) : materialDefName;
        }

        public static string GetCatalystVialDefName(string materialDefName)
        {
            string suffix = GetMaterialShortSuffix(materialDefName);
            return suffix == "Marble" ? CatalystItemDefName : CatalystItemDefName + "_" + suffix;
        }

        public static string GetCatalystRecipeDefName(string materialDefName, bool refined)
        {
            string suffix = GetMaterialShortSuffix(materialDefName);
            if (suffix == "Marble")
            {
                return refined ? CatalystRefinedRecipeDefName : CatalystRecipeDefName;
            }

            return refined
                ? CatalystRefinedRecipeDefName + "_" + suffix
                : CatalystRecipeDefName + "_" + suffix;
        }

        public static readonly string[] LegacyMaterialDefNames =
        {
            "MEASFR_Marble",
            "MEASFR_Obsidian",
            "MEASFR_Ice"
        };

        public static int CurrentTick
        {
            get
            {
                return Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            }
        }

        public static bool IsPetrifyingFloraDef(ThingDef def)
        {
            if (def == null)
            {
                return false;
            }

            return def.defName == FloraDefName || def.defName == WildFloraDefName;
        }

        public static bool IsCatalystVialDef(ThingDef def)
        {
            if (def == null || string.IsNullOrEmpty(def.defName))
            {
                return false;
            }

            return def.defName == CatalystItemDefName
                || def.defName.StartsWith(CatalystItemDefName + "_");
        }

        public static bool IsCultivationResearched()
        {
            ResearchProjectDef research = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(
                CultivationResearchDefName);
            return research != null && research.IsFinished;
        }

        public static float ClampSeverity(float severity)
        {
            if (float.IsNaN(severity) || float.IsInfinity(severity))
            {
                return InitialSeverity;
            }

            return Mathf.Clamp(severity, InitialSeverity, SealedSeverity);
        }

        public static string PickRandomMaterialDefName()
        {
            return MaterialDefNames[Rand.Range(0, MaterialDefNames.Length)];
        }

        /// <summary>
        /// Deterministic, testable source material selection preferring verified vanilla materials.
        /// Flora uses local natural stone (preferring Marble if present on the map, else first mapped stone).
        /// Catalyst defaults deterministically to Marble (verified BlocksMarble).
        /// </summary>
        public static string ResolveMaterialForSource(string sourceKey, Map map)
        {
            if (sourceKey == SourceFloraKey && map != null && Find.World != null && map.Tile.Valid)
            {
                string firstMapped = null;
                foreach (ThingDef rockDef in Find.World.NaturalRockTypesIn(map.Tile))
                {
                    if (rockDef == null)
                    {
                        continue;
                    }

                    string mapped = MapNaturalRockToMaterialDefName(rockDef.defName);
                    if (string.IsNullOrEmpty(mapped))
                    {
                        continue;
                    }

                    if (mapped == DefaultMaterialDefName)
                    {
                        return DefaultMaterialDefName;
                    }

                    if (firstMapped == null)
                    {
                        firstMapped = mapped;
                    }
                }

                if (!string.IsNullOrEmpty(firstMapped)
                    && DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(firstMapped) != null)
                {
                    return firstMapped;
                }
            }

            return DefaultMaterialDefName;
        }

        private static string MapNaturalRockToMaterialDefName(string naturalRockDefName)
        {
            switch (naturalRockDefName)
            {
                case "Marble":
                    return "MEASFR_Marble";
                case "Granite":
                    return "MEASFR_Granite";
                case "Limestone":
                    return "MEASFR_Limestone";
                case "Sandstone":
                    return "MEASFR_Sandstone";
                case "Slate":
                    return "MEASFR_Slate";
                default:
                    return null;
            }
        }

        public static string MaterialLabelKey(string materialDefName)
        {
            AsfrMaterialDef def = DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(materialDefName);
            if (def != null && !string.IsNullOrEmpty(def.labelKey))
            {
                return def.labelKey;
            }

            return "MEASFR_Material_Marble_Label";
        }

        /// <summary>
        /// Resolves display label key for a provenance source key while keeping historical
        /// steel statues/hediffs labeled with the legacy steelification lance text.
        /// </summary>
        public static string ResolveSourceLabelKey(string sourceKey, string materialDefName)
        {
            if (string.IsNullOrEmpty(sourceKey))
            {
                return SourceOtherKey;
            }

            if (sourceKey == SourceSteelificationLanceKey
                && materialDefName == SteelMaterialDefName)
            {
                return SourceSteelificationLanceLegacyKey;
            }

            return sourceKey;
        }

        public static string MonologueKey(string scenario, MindExpansionTemperament temperament)
        {
            return "MEASFR_Mind_" + scenario + "_" + temperament;
        }

        public static string CurrentMonologueKey(Pawn pawn, string scenario)
        {
            if (pawn == null)
            {
                return null;
            }

            return MonologueKey(scenario, MindExpansionTemperamentRules.GetTemperament(pawn));
        }

        public static string StageLabelKey(int stageIndex)
        {
            switch (stageIndex)
            {
                case 0:
                    return "MEASFR_Stage_0";
                case 1:
                    return "MEASFR_Stage_1";
                case 2:
                    return "MEASFR_Stage_2";
                default:
                    return "MEASFR_Stage_3";
            }
        }

        public static float NextStageThreshold(int stageIndex)
        {
            switch (stageIndex)
            {
                case 0:
                    return SpreadSeverity;
                case 1:
                    return RestrictedSeverity;
                default:
                    return SealedSeverity;
            }
        }

        public static int Percent(float value)
        {
            return Mathf.RoundToInt(Mathf.Clamp01(value) * 100f);
        }

        /// <summary>
        /// Computes a conditional trend estimate strictly from real recorded tend quality.
        /// Never invents a tend quality when no tend has occurred (lastTendTick &lt; 0).
        /// </summary>
        public static AsfrTendPrognosis EstimateTendPrognosis(
            float currentSeverity,
            float currentResistance,
            int lastTendTick,
            float lastTendQuality,
            int nowTick)
        {
            float sev = ClampSeverity(currentSeverity);
            float res = Mathf.Clamp01(currentResistance);
            float untendedHourly = DailyGrowth / 24f;
            float untendedHours = untendedHourly > 0f
                ? Mathf.Max(0f, (SealedSeverity - sev) / untendedHourly)
                : 999f;

            AsfrTendPrognosis prognosis = new AsfrTendPrognosis
            {
                HasTendRecord = lastTendTick >= 0,
                RecordedQuality = Mathf.Clamp01(lastTendQuality),
                UntendedHoursToSeal = Mathf.Max(1, Mathf.CeilToInt(untendedHours))
            };

            if (!prognosis.HasTendRecord)
            {
                return prognosis;
            }

            float q = prognosis.RecordedQuality;
            float tendedHourly = untendedHourly * (1f - q);
            float simSev = sev;
            float simRes = res;
            float simHours = 0f;

            // Step 1: Finish any remaining active tend window before the next tend becomes available.
            int elapsedSinceTend = nowTick - lastTendTick;
            if (elapsedSinceTend >= 0 && elapsedSinceTend < TendIntervalTicks)
            {
                float remHours = (TendIntervalTicks - elapsedSinceTend) / (float)TicksPerHour;
                float remGrowth = tendedHourly * remHours;
                if (tendedHourly > 0f && simSev + remGrowth >= SealedSeverity)
                {
                    float hoursToSeal = (SealedSeverity - simSev) / tendedHourly;
                    prognosis.ResistanceProjectedFirst = false;
                    prognosis.EstimatedHoursToOutcome = Mathf.Max(1, Mathf.CeilToInt(hoursToSeal));
                    prognosis.ProjectedSecondaryPercent = Percent(simRes);
                    return prognosis;
                }

                simSev = Mathf.Min(SealedSeverity, simSev + remGrowth);
                simHours += remHours;
            }

            // Step 2: Simulate on-time 12-hour care cycles at the real recorded quality.
            float resistPerCycle = q * ResistancePerTendQuality;
            float cycleHours = TendIntervalTicks / (float)TicksPerHour;
            float cycleGrowth = tendedHourly * cycleHours;

            for (int cycle = 0; cycle < 40; cycle++)
            {
                simRes = Mathf.Clamp01(simRes + resistPerCycle);
                if (simRes >= 1f && simSev < SealedSeverity)
                {
                    prognosis.ResistanceProjectedFirst = true;
                    prognosis.EstimatedHoursToOutcome = Mathf.Max(1, Mathf.CeilToInt(simHours));
                    prognosis.ProjectedSecondaryPercent = Percent(simSev);
                    return prognosis;
                }

                if (tendedHourly > 0f && simSev + cycleGrowth >= SealedSeverity)
                {
                    float extraHours = (SealedSeverity - simSev) / tendedHourly;
                    prognosis.ResistanceProjectedFirst = false;
                    prognosis.EstimatedHoursToOutcome = Mathf.Max(1, Mathf.CeilToInt(simHours + extraHours));
                    prognosis.ProjectedSecondaryPercent = Percent(simRes);
                    return prognosis;
                }

                simSev = Mathf.Min(SealedSeverity, simSev + cycleGrowth);
                simHours += cycleHours;

                if (resistPerCycle <= 0.0001f && tendedHourly <= 0.0001f)
                {
                    break;
                }
            }

            prognosis.ResistanceProjectedFirst = simRes >= 1f;
            prognosis.EstimatedHoursToOutcome = Mathf.Max(1, Mathf.CeilToInt(simHours));
            prognosis.ProjectedSecondaryPercent = prognosis.ResistanceProjectedFirst
                ? Percent(simSev)
                : Percent(simRes);
            return prognosis;
        }

        /// <summary>
        /// Conditional prognosis aligned with RimWorld 1.6 vanilla HediffComp_Immunizable
        /// and HediffComp_TendDuration rates, factoring in the patient's real ImmunityGainSpeed.
        /// Explicitly conditional (depends on bed rest, health, age, hunger, and timely re-tending).
        /// </summary>
        public static AsfrTendPrognosis EstimateVanillaTendPrognosis(
            float currentSeverity,
            float currentImmunity,
            float immunityGainSpeed,
            bool hasTendRecord,
            float recordedTendQuality)
        {
            float sev = ClampSeverity(currentSeverity);
            float imm = Mathf.Clamp01(currentImmunity);
            float igs = Mathf.Max(0.1f, immunityGainSpeed);
            float untendedHourly = VanillaSeverityPerDayNotImmune / 24f;
            float untendedHours = untendedHourly > 0f
                ? Mathf.Max(0f, (SealedSeverity - sev) / untendedHourly)
                : 999f;

            AsfrTendPrognosis prognosis = new AsfrTendPrognosis
            {
                HasTendRecord = hasTendRecord,
                RecordedQuality = Mathf.Clamp01(recordedTendQuality),
                UntendedHoursToSeal = Mathf.Max(1, Mathf.CeilToInt(untendedHours))
            };

            if (!hasTendRecord)
            {
                return prognosis;
            }

            float q = prognosis.RecordedQuality;
            float netSevPerDay = Mathf.Max(0f, VanillaSeverityPerDayNotImmune + VanillaSeverityPerDayTended * q);
            float immPerDay = VanillaImmunityPerDaySick * igs;

            float daysToImm = imm >= 1f ? 0f : (1f - imm) / Mathf.Max(0.0001f, immPerDay);
            float daysToSeal = netSevPerDay <= 0.0001f ? 999f : (SealedSeverity - sev) / netSevPerDay;

            if (daysToImm <= daysToSeal)
            {
                prognosis.ResistanceProjectedFirst = true;
                prognosis.EstimatedHoursToOutcome = Mathf.Max(1, Mathf.CeilToInt(daysToImm * 24f));
                prognosis.ProjectedSecondaryPercent = Percent(Mathf.Clamp01(sev + netSevPerDay * daysToImm));
            }
            else
            {
                prognosis.ResistanceProjectedFirst = false;
                prognosis.EstimatedHoursToOutcome = Mathf.Max(1, Mathf.CeilToInt(daysToSeal * 24f));
                prognosis.ProjectedSecondaryPercent = Percent(Mathf.Clamp01(imm + immPerDay * daysToSeal));
            }

            return prognosis;
        }
    }
}
