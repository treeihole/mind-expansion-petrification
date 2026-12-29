using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// M3.4 #35: the only two authorized ways to consume a living statue.
    /// Smelt = ElectricSmelter metals; Decompose = TableStonecutter stone/jade.
    /// </summary>
    public enum AsfrReclamationKind
    {
        Smelt = 1,
        Decompose = 2
    }

    /// <summary>
    /// One explicit vanilla material pair. The table is the single source of truth used
    /// by the menu, the confirmation dialog, the job and the offline logic check. It is
    /// intentionally independent from display colors, labels, or the M2 legacy fallback.
    /// </summary>
    public sealed class AsfrReclamationMaterialSpec
    {
        public readonly string MaterialDefName;
        public readonly string StuffDefName;
        public readonly string StationDefName;
        public readonly AsfrReclamationKind Kind;
        public readonly bool RequiresPower;

        public AsfrReclamationMaterialSpec(
            string materialDefName,
            string stuffDefName,
            string stationDefName,
            AsfrReclamationKind kind,
            bool requiresPower)
        {
            MaterialDefName = materialDefName;
            StuffDefName = stuffDefName;
            StationDefName = stationDefName;
            Kind = kind;
            RequiresPower = requiresPower;
        }

        public bool Matches(AsfrReclamationKind kind, string stuffDefName, string stationDefName)
        {
            return Kind == kind
                && string.Equals(StuffDefName, stuffDefName, StringComparison.Ordinal)
                && string.Equals(StationDefName, stationDefName, StringComparison.Ordinal);
        }
    }

    public static class AsfrReclamationReasons
    {
        public const string InvalidMaterial = "MEASFR_Reclamation_Reason_InvalidMaterial";
        public const string NoRecoverableMaterial = "MEASFR_Reclamation_Reason_NoRecoverableMaterial";
        public const string NotOnMap = "MEASFR_Reclamation_Reason_NotOnMap";
        public const string Carried = "MEASFR_Reclamation_Reason_Carried";
        public const string Custody = "MEASFR_Reclamation_Reason_Custody";
        public const string OnStand = "MEASFR_Reclamation_Reason_OnStand";
        public const string UnsealQueued = "MEASFR_Reclamation_Reason_UnsealQueued";
        public const string MissingInner = "MEASFR_Reclamation_Reason_MissingInner";
        public const string InnerDead = "MEASFR_Reclamation_Reason_InnerDead";
        public const string NotAdult = "MEASFR_Reclamation_Reason_NotAdult";
        public const string StaleIdentity = "MEASFR_Reclamation_Reason_StaleIdentity";
        public const string StaleConfirmation = "MEASFR_Reclamation_Reason_StaleConfirmation";
        public const string HasGear = "MEASFR_Reclamation_Reason_HasGear";
        public const string QuestGear = "MEASFR_Reclamation_Reason_QuestGear";
        public const string GearPending = "MEASFR_Reclamation_Reason_GearPending";
        public const string GearUnloadPending = "MEASFR_Reclamation_Reason_GearUnloadPending";
        public const string WorkerUnavailable = "MEASFR_Reclamation_Reason_WorkerUnavailable";
        public const string WorkerNotColonist = "MEASFR_Reclamation_Reason_WorkerNotColonist";
        public const string CraftingDisabled = "MEASFR_Reclamation_Reason_CraftingDisabled";
        public const string NoCraftingSkill = "MEASFR_Reclamation_Reason_NoCraftingSkill";
        public const string WorkerCarrying = "MEASFR_Reclamation_Reason_WorkerCarrying";
        public const string StatueUnreachable = "MEASFR_Reclamation_Reason_StatueUnreachable";
        public const string StatueBusy = "MEASFR_Reclamation_Reason_StatueBusy";
        public const string StatueForbidden = "MEASFR_Reclamation_Reason_StatueForbidden";
        public const string NoStation = "MEASFR_Reclamation_Reason_NoStation";
        public const string NoPower = "MEASFR_Reclamation_Reason_NoPower";
        public const string StationUnreachable = "MEASFR_Reclamation_Reason_StationUnreachable";
        public const string StationBusy = "MEASFR_Reclamation_Reason_StationBusy";
        public const string StationNoSpace = "MEASFR_Reclamation_Reason_StationNoSpace";
        public const string StationInvalid = "MEASFR_Reclamation_Reason_StationInvalid";
        public const string NoOutputSpace = "MEASFR_Reclamation_Reason_NoOutputSpace";
        public const string NoDropCell = "MEASFR_Reclamation_Reason_NoDropCell";
        public const string TooFar = "MEASFR_Reclamation_Reason_TooFar";
        public const string WorkInterrupted = "MEASFR_Reclamation_Reason_WorkInterrupted";
        public const string ReleaseFailed = "MEASFR_Reclamation_Reason_ReleaseFailed";
        public const string DeathNotCommitted = "MEASFR_Reclamation_Reason_DeathNotCommitted";
        public const string OutputInvalid = "MEASFR_Reclamation_Reason_OutputInvalid";
        public const string OrderMismatch = "MEASFR_Reclamation_Reason_OrderMismatch";
        public const string NotEligibleAnimal = "MEASFR_Reclamation_Reason_NotEligibleAnimal";
        public const string AnimalSnapshotInvalid = "MEASFR_Reclamation_Reason_AnimalSnapshotInvalid";
        public const string AnimalSnapshotMismatch = "MEASFR_Reclamation_Reason_AnimalSnapshotMismatch";
        public const string NoYield = "MEASFR_Reclamation_Reason_NoYield";
        public const string TimedRecoveryDue = "MEASFR_Reclamation_Reason_TimedRecoveryDue";
    }

    public static class AsfrReclamationRules
    {
        public const string ElectricSmelterDefName = "ElectricSmelter";
        public const string TableStonecutterDefName = "TableStonecutter";
        public const int BaseWorkTicks = 1600;
        public const int MinOutputAmount = 10;
        public const int MaxOutputAmount = 40;
        public const int MaxOutputSkill = 15;
        public const int MinAnimalOutputAmount = 1;
        public const int LegacyHumanlikeFormulaVersion = 0;
        public const int CurrentHumanlikeFormulaVersion = 1;
        public const int AnimalFormulaVersion = 1;

        /// <summary>
        /// The ten vanilla materials of #35, keyed by the AsfrMaterialDef defName and
        /// the actual ThingDef defName that must be resolved from that def's stuffDefName.
        /// Order matches 35-Material-Cases.csv: Marble, Gold, Granite, Limestone,
        /// Sandstone, Slate, Steel, Plasteel, Silver, Jade.
        /// </summary>
        public static readonly AsfrReclamationMaterialSpec[] AllSpecs =
        {
            new AsfrReclamationMaterialSpec("MEASFR_Marble", "BlocksMarble", TableStonecutterDefName, AsfrReclamationKind.Decompose, false),
            new AsfrReclamationMaterialSpec("MEASFR_Gold", "Gold", ElectricSmelterDefName, AsfrReclamationKind.Smelt, true),
            new AsfrReclamationMaterialSpec("MEASFR_Granite", "BlocksGranite", TableStonecutterDefName, AsfrReclamationKind.Decompose, false),
            new AsfrReclamationMaterialSpec("MEASFR_Limestone", "BlocksLimestone", TableStonecutterDefName, AsfrReclamationKind.Decompose, false),
            new AsfrReclamationMaterialSpec("MEASFR_Sandstone", "BlocksSandstone", TableStonecutterDefName, AsfrReclamationKind.Decompose, false),
            new AsfrReclamationMaterialSpec("MEASFR_Slate", "BlocksSlate", TableStonecutterDefName, AsfrReclamationKind.Decompose, false),
            new AsfrReclamationMaterialSpec("MEASFR_Steel", "Steel", ElectricSmelterDefName, AsfrReclamationKind.Smelt, true),
            new AsfrReclamationMaterialSpec("MEASFR_Plasteel", "Plasteel", ElectricSmelterDefName, AsfrReclamationKind.Smelt, true),
            new AsfrReclamationMaterialSpec("MEASFR_Silver", "Silver", ElectricSmelterDefName, AsfrReclamationKind.Smelt, true),
            new AsfrReclamationMaterialSpec("MEASFR_Jade", "Jade", TableStonecutterDefName, AsfrReclamationKind.Decompose, false),
            new AsfrReclamationMaterialSpec("MEASFR_Uranium", "Uranium", ElectricSmelterDefName, AsfrReclamationKind.Smelt, true)
        };

        public static bool TryGetSpecForMaterial(string materialDefName, out AsfrReclamationMaterialSpec spec)
        {
            spec = null;
            if (string.IsNullOrEmpty(materialDefName))
            {
                return false;
            }

            for (int i = 0; i < AllSpecs.Length; i++)
            {
                if (string.Equals(AllSpecs[i].MaterialDefName, materialDefName, StringComparison.Ordinal))
                {
                    spec = AllSpecs[i];
                    return true;
                }
            }

            return false;
        }

        public static bool TryGetSpecForStuff(string stuffDefName, out AsfrReclamationMaterialSpec spec)
        {
            spec = null;
            if (string.IsNullOrEmpty(stuffDefName))
            {
                return false;
            }

            for (int i = 0; i < AllSpecs.Length; i++)
            {
                if (string.Equals(AllSpecs[i].StuffDefName, stuffDefName, StringComparison.Ordinal))
                {
                    spec = AllSpecs[i];
                    return true;
                }
            }

            return false;
        }

        public static bool TryGetSpecForPair(string materialDefName, string stuffDefName, out AsfrReclamationMaterialSpec spec)
        {
            spec = null;
            if (!TryGetSpecForMaterial(materialDefName, out AsfrReclamationMaterialSpec byMaterial))
            {
                return false;
            }

            if (!string.Equals(byMaterial.StuffDefName, stuffDefName, StringComparison.Ordinal))
            {
                return false;
            }

            spec = byMaterial;
            return true;
        }

        /// <summary>
        /// Pure mapping gate used by TryResolveStatueSpec and by the offline Def check.
        /// A broken/unknown mapping is rejected; it never falls back to MEASFR_Marble.
        /// </summary>
        public static bool IsMaterialMappingAllowed(string materialDefName, string actualStuffDefName)
        {
            AsfrReclamationMaterialSpec _;
            return TryGetSpecForPair(materialDefName, actualStuffDefName, out _);
        }

        public static int ComputeOutputCount(int craftingLevel)
        {
            int clamped = craftingLevel;
            if (clamped < 0)
            {
                clamped = 0;
            }
            else if (clamped > MaxOutputSkill)
            {
                clamped = MaxOutputSkill;
            }

            return MinOutputAmount + 2 * clamped;
        }

        /// <summary>
        /// #36-2 trial continuous-size yield. H is the unchanged humanlike baseline
        /// (10 + 2 * clamp(skill,0,15)); S is the real Pawn.BodySize captured when that
        /// animal was materialized. Float -> decimal uses the runtime's 7-significant-digit
        /// conversion, which makes vanilla decimal body sizes (0.35, 0.45, 0.7, 1.4, ...)
        /// stable at integer boundaries instead of flooring 6.9999999 to 6.
        /// Invalid/non-finite sizes and a zero floor are rejected by returning 0.
        /// </summary>
        public static int ComputeAnimalOutputCount(int craftingLevel, float bodySize)
        {
            if (!AsfrAnimalPolicy.IsValidBodySize(bodySize))
            {
                return 0;
            }

            int clamped = craftingLevel < 0 ? 0 : (craftingLevel > MaxOutputSkill ? MaxOutputSkill : craftingLevel);
            int h = MinOutputAmount + 2 * clamped;

            // S >= 7 reaches the 40 cap for every possible H. Branching before the decimal
            // conversion also keeps finite extreme floats (including float.MaxValue) safe.
            if (bodySize >= 7f)
            {
                return MaxOutputAmount;
            }

            decimal s = (decimal)bodySize;
            decimal value;
            if (s <= 1m)
            {
                value = h * s;
            }
            else
            {
                // Multiply before the single division so an exact boundary such as
                // S=1.2 (30 * 0.2 / 6 = 1) does not become 0.999999... from stepwise
                // repeating-decimal rounding. S < 7 here, so the taper is already <= 1.
                value = h + ((MaxOutputAmount - h) * (s - 1m)) / 6m;
            }

            if (value <= 0m)
            {
                return 0;
            }

            if (value >= MaxOutputAmount)
            {
                return MaxOutputAmount;
            }

            return (int)decimal.Floor(value);
        }

        public static int ComputeReclamationOutputCount(
            int craftingLevel,
            AsfrReclamationTargetKind targetKind,
            float bodySize)
        {
            if (targetKind == AsfrReclamationTargetKind.Humanlike)
            {
                // Humanlike keeps the exact #35 method and ignores any animal size field.
                return ComputeOutputCount(craftingLevel);
            }

            if (targetKind == AsfrReclamationTargetKind.Animal)
            {
                return ComputeAnimalOutputCount(craftingLevel, bodySize);
            }

            return 0;
        }

        public static bool IsSupportedFormulaVersion(
            AsfrReclamationTargetKind targetKind,
            int formulaVersion)
        {
            if (targetKind == AsfrReclamationTargetKind.Humanlike)
            {
                // 0 is the pre-#36-2 humanlike order that lacks the new fields.
                return formulaVersion == LegacyHumanlikeFormulaVersion
                    || formulaVersion == CurrentHumanlikeFormulaVersion;
            }

            return targetKind == AsfrReclamationTargetKind.Animal
                && formulaVersion == AnimalFormulaVersion;
        }

        public static bool IsOutputCountAllowed(AsfrReclamationTargetKind targetKind, int outputCount)
        {
            if (targetKind == AsfrReclamationTargetKind.Humanlike)
            {
                return outputCount >= MinOutputAmount && outputCount <= MaxOutputAmount;
            }

            if (targetKind == AsfrReclamationTargetKind.Animal)
            {
                return outputCount >= MinAnimalOutputAmount && outputCount <= MaxOutputAmount;
            }

            return false;
        }

        public static bool IsValidReclamationOutput(
            int craftingLevel,
            AsfrReclamationTargetKind targetKind,
            int formulaVersion,
            float bodySize,
            int outputCount)
        {
            return IsSupportedFormulaVersion(targetKind, formulaVersion)
                && IsOutputCountAllowed(targetKind, outputCount)
                && ComputeReclamationOutputCount(craftingLevel, targetKind, bodySize) == outputCount;
        }

        public static bool IsCertainAdultHumanlike(Pawn pawn)
        {
            return pawn != null
                && pawn.RaceProps != null
                && pawn.RaceProps.Humanlike
                && MindExpansionEligibility.IsEligibilityDataReady(pawn)
                && MindExpansionEligibility.IsEligibleAdult(pawn);
        }

        /// <summary>
        /// Alpha.3 Task A: gate deciding whether a statue's inner Pawn belongs to an eligible
        /// reclamation subject kind (adult humanlike OR opened eligible animal). Children,
        /// mechanoids, insects, mutants, and closed/special-death animal species return false
        /// so they never show any reclamation float-menu entry.
        /// </summary>
        public static bool IsReclamationSubjectKindEligible(Pawn pawn)
        {
            if (pawn == null || pawn.Dead || pawn.Destroyed)
            {
                return false;
            }

            if (AsfrAnimalRules.IsHumanSubject(pawn))
            {
                return true;
            }

            if (AsfrAnimalRules.IsAnimalSubject(pawn))
            {
                return AsfrAnimalPolicy.Evaluate(AsfrAnimalRules.BuildCandidate(pawn, true))
                    == AsfrAnimalRejection.None;
            }

            return false;
        }

        /// <summary>
        /// Reclamation eligibility for an animal already held inside an on-map statue. It
        /// deliberately does not reuse the live-administration "must be spawned on map"
        /// predicate: instead the exact parent statue, non-spawned-but-materialized policy
        /// state, current identity/ownership/adult flags AND the captured adult body-size
        /// snapshot must all agree. A missing or legacy-unverifiable snapshot fails closed.
        /// </summary>
        public static bool TryValidateAnimalReclamationTarget(
            Pawn original,
            Thing_AsfrLivingStatue statue,
            out float bodySize,
            out string reasonKey)
        {
            bodySize = 0f;
            reasonKey = null;
            if (original == null || statue == null)
            {
                reasonKey = AsfrReclamationReasons.MissingInner;
                return false;
            }

            if (!AsfrAnimalRules.IsAnimalSubject(original)
                || !ReferenceEquals(original.ParentHolder, statue)
                || !ReferenceEquals(statue.InnerPawn, original)
                || original.Dead
                || original.Destroyed)
            {
                reasonKey = AsfrReclamationReasons.NotEligibleAnimal;
                return false;
            }

            AsfrAnimalRejection rejection = AsfrAnimalPolicy.Evaluate(
                AsfrAnimalRules.BuildCandidate(original, true));
            if (rejection != AsfrAnimalRejection.None)
            {
                reasonKey = rejection == AsfrAnimalRejection.AgeUnknown
                    || rejection == AsfrAnimalRejection.Juvenile
                    ? AsfrReclamationReasons.NotAdult
                    : AsfrReclamationReasons.NotEligibleAnimal;
                return false;
            }

            if (!statue.HasValidBodySizeSnapshot || !statue.BodySizeSnapshotIsAnimal)
            {
                reasonKey = AsfrReclamationReasons.AnimalSnapshotInvalid;
                return false;
            }

            if (statue.BodySizeSnapshotVersion != AsfrAnimalRules.BodySizeSnapshotVersion
                || !string.Equals(
                    statue.BodySizeSnapshotSource,
                    AsfrAnimalRules.BodySizeSnapshotSource,
                    StringComparison.Ordinal))
            {
                reasonKey = AsfrReclamationReasons.AnimalSnapshotInvalid;
                return false;
            }

            string raceDefName = original.def != null ? original.def.defName : null;
            string kindDefName = original.kindDef != null ? original.kindDef.defName : string.Empty;
            Pawn_AgeTracker age = original.ageTracker;
            LifeStageDef currentStage = age != null ? age.CurLifeStage : null;
            if (string.IsNullOrEmpty(raceDefName)
                || currentStage == null
                || !string.Equals(statue.BodySizeRaceDefNameSnapshot, raceDefName, StringComparison.Ordinal)
                || !string.Equals(statue.BodySizeKindDefNameSnapshot, kindDefName, StringComparison.Ordinal)
                || !string.Equals(
                    statue.BodySizeLifeStageDefNameSnapshot,
                    currentStage.defName,
                    StringComparison.Ordinal))
            {
                reasonKey = AsfrReclamationReasons.AnimalSnapshotMismatch;
                return false;
            }

            LifeStageDef capturedStage = DefDatabase<LifeStageDef>.GetNamedSilentFail(
                statue.BodySizeLifeStageDefNameSnapshot);
            if (capturedStage == null)
            {
                reasonKey = AsfrReclamationReasons.AnimalSnapshotInvalid;
                return false;
            }

            // V2 Track D: juvenile animal statues are valid for reclamation and compute
            // output from their captured juvenile Pawn.BodySize rather than adult size.
            bodySize = statue.BodySizeSnapshot;
            if (!AsfrAnimalPolicy.IsValidBodySize(bodySize))
            {
                reasonKey = AsfrReclamationReasons.AnimalSnapshotInvalid;
                bodySize = 0f;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Single target classifier shared by menu/order validation, live job checks and
        /// final pre-death validation. Humanlike uses #35's adult gate unchanged; animals
        /// use the sealed-statue snapshot path above.
        /// </summary>
        public static bool TryValidateReclamationTarget(
            Pawn original,
            Thing_AsfrLivingStatue statue,
            out AsfrReclamationTargetKind targetKind,
            out float animalBodySize,
            out string reasonKey)
        {
            targetKind = AsfrReclamationTargetKind.Humanlike;
            animalBodySize = 0f;
            reasonKey = null;
            if (original == null)
            {
                reasonKey = AsfrReclamationReasons.MissingInner;
                return false;
            }

            if (statue == null)
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            if (original.Dead || original.Destroyed)
            {
                reasonKey = AsfrReclamationReasons.InnerDead;
                return false;
            }

            if (AsfrAnimalRules.IsAnimalSubject(original))
            {
                targetKind = AsfrReclamationTargetKind.Animal;
                return TryValidateAnimalReclamationTarget(original, statue, out animalBodySize, out reasonKey);
            }

            if (!IsCertainAdultHumanlike(original))
            {
                reasonKey = AsfrReclamationReasons.NotAdult;
                return false;
            }

            return true;
        }

        public static bool IsWorkerAvailable(Pawn worker, out string reasonKey)
        {
            reasonKey = null;
            if (worker == null)
            {
                reasonKey = AsfrReclamationReasons.WorkerUnavailable;
                return false;
            }

            if (worker.Dead || worker.Destroyed)
            {
                reasonKey = AsfrReclamationReasons.WorkerUnavailable;
                return false;
            }

            if (!worker.IsColonistPlayerControlled)
            {
                reasonKey = AsfrReclamationReasons.WorkerNotColonist;
                return false;
            }

            if (!worker.Spawned || worker.Map == null)
            {
                reasonKey = AsfrReclamationReasons.WorkerUnavailable;
                return false;
            }

            if (worker.Downed
                || worker.InMentalState
                || worker.health == null
                || worker.health.capacities == null
                || !worker.health.capacities.CanBeAwake
                || !worker.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
            {
                reasonKey = AsfrReclamationReasons.WorkerUnavailable;
                return false;
            }

            return true;
        }

        public static bool TryGetCraftingSkill(Pawn worker, out int craftingLevel, out string reasonKey)
        {
            craftingLevel = 0;
            reasonKey = null;
            if (worker == null || worker.skills == null)
            {
                reasonKey = AsfrReclamationReasons.NoCraftingSkill;
                return false;
            }

            SkillRecord record = worker.skills.GetSkill(SkillDefOf.Crafting);
            if (record == null || record.TotallyDisabled)
            {
                reasonKey = AsfrReclamationReasons.NoCraftingSkill;
                return false;
            }

            if (worker.workSettings == null
                || !worker.workSettings.WorkIsActive(WorkTypeDefOf.Crafting))
            {
                reasonKey = AsfrReclamationReasons.CraftingDisabled;
                return false;
            }

            craftingLevel = record.Level < 0 ? 0 : record.Level;
            return true;
        }

        /// <summary>
        /// True when a stat was already serialized by hardware but cannot be remapped
        /// anymore (legacy M2 Ice/Obsidian have no stuffDefName). These two are refused
        /// with the short "no recoverable materials" hint.
        /// </summary>
        public static bool IsNoRecoverableMaterial(AsfrMaterialDef material)
        {
            return material != null && string.IsNullOrEmpty(material.stuffDefName);
        }

        /// <summary>
        /// Resolves the real AsfrMaterialDef.ResolvedInfo.StuffDef and validates the exact
        /// material/stuff pair. Anything missing, invalid, or using the marble-like visual
        /// fallback is rejected. Never infer output from color, label or a default material.
        /// </summary>
        public static bool TryResolveStatueSpec(
            Thing_AsfrLivingStatue statue,
            out AsfrReclamationMaterialSpec spec,
            out string reasonKey)
        {
            spec = null;
            reasonKey = null;
            string materialDefName = statue != null ? statue.StoredMaterialDefName : null;
            if (string.IsNullOrEmpty(materialDefName))
            {
                reasonKey = AsfrReclamationReasons.InvalidMaterial;
                return false;
            }

            AsfrMaterialDef material = DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(materialDefName);
            if (material == null)
            {
                reasonKey = AsfrReclamationReasons.InvalidMaterial;
                return false;
            }

            if (IsNoRecoverableMaterial(material))
            {
                reasonKey = AsfrReclamationReasons.NoRecoverableMaterial;
                return false;
            }

            AsfrResolvedMaterialInfo info = material.ResolvedInfo;
            if (info == null
                || info.UsedFallback
                || !info.HasVanillaStuff
                || info.StuffDef == null
                || !info.StuffDef.IsStuff
                || info.StuffDef.stuffProps == null)
            {
                reasonKey = AsfrReclamationReasons.InvalidMaterial;
                return false;
            }

            if (!TryGetSpecForPair(materialDefName, info.StuffDef.defName, out spec))
            {
                reasonKey = AsfrReclamationReasons.InvalidMaterial;
                return false;
            }

            return true;
        }

        private static bool MarkQuestGear(Thing thing)
        {
            return thing != null && thing.questTags != null && thing.questTags.Count > 0;
        }

        /// <summary>
        /// Gear safety gate. Any remaining worn apparel, equipment, carried or inventory
        /// item blocks the order because consuming the shell would swallow or destroy it.
        /// Implants/hediffs are intentionally not loot and are never considered here.
        /// </summary>
        public static bool HasUnresolvedGear(Pawn pawn, Thing_AsfrLivingStatue statue, out string reasonKey)
        {
            reasonKey = null;
            if (pawn == null)
            {
                reasonKey = AsfrReclamationReasons.MissingInner;
                return true;
            }

            if (statue != null
                && (statue.GearReleasePhase == AsfrGearReleasePhase.Pending
                    || statue.GearReleasePhase == AsfrGearReleasePhase.AwaitingPlacement))
            {
                reasonKey = AsfrReclamationReasons.GearPending;
                return true;
            }

            if (pawn.inventory != null
                && (pawn.inventory.UnloadEverything || pawn.inventory.HasAnyUnpackedCaravanItems))
            {
                reasonKey = AsfrReclamationReasons.GearUnloadPending;
                return true;
            }

            bool hasAny = false;
            bool hasQuest = false;

            if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null)
            {
                hasAny = true;
                hasQuest = hasQuest || MarkQuestGear(pawn.carryTracker.CarriedThing);
            }

            if (pawn.apparel != null && pawn.apparel.WornApparel != null)
            {
                List<Apparel> worn = pawn.apparel.WornApparel;
                for (int i = 0; i < worn.Count; i++)
                {
                    Apparel apparel = worn[i];
                    if (apparel != null)
                    {
                        hasAny = true;
                        hasQuest = hasQuest || MarkQuestGear(apparel);
                    }
                }
            }

            if (pawn.equipment != null && pawn.equipment.AllEquipmentListForReading != null)
            {
                List<ThingWithComps> equipment = pawn.equipment.AllEquipmentListForReading;
                for (int i = 0; i < equipment.Count; i++)
                {
                    ThingWithComps item = equipment[i];
                    if (item != null)
                    {
                        hasAny = true;
                        hasQuest = hasQuest || MarkQuestGear(item);
                    }
                }
            }

            if (pawn.inventory != null
                && pawn.inventory.innerContainer != null
                && pawn.inventory.innerContainer.InnerListForReading != null)
            {
                List<Thing> items = pawn.inventory.innerContainer.InnerListForReading;
                for (int i = 0; i < items.Count; i++)
                {
                    Thing item = items[i];
                    if (item != null)
                    {
                        hasAny = true;
                        hasQuest = hasQuest || MarkQuestGear(item);
                    }
                }
            }

            if (hasAny)
            {
                reasonKey = hasQuest ? AsfrReclamationReasons.QuestGear : AsfrReclamationReasons.HasGear;
                return true;
            }

            return false;
        }

        public static bool IsStationPowered(Building station, AsfrReclamationMaterialSpec spec)
        {
            if (station == null)
            {
                return false;
            }

            CompPowerTrader power = station.GetComp<CompPowerTrader>();
            if (spec != null && spec.RequiresPower)
            {
                return power != null && power.PowerOn;
            }

            return power == null || power.PowerOn;
        }

        public static bool IsStationUsable(
            Building station,
            Pawn worker,
            AsfrReclamationMaterialSpec spec,
            out string reasonKey)
        {
            reasonKey = null;
            if (station == null
                || station.Destroyed
                || !station.Spawned
                || station.Map == null
                || spec == null
                || station.def == null
                || !string.Equals(station.def.defName, spec.StationDefName, StringComparison.Ordinal))
            {
                reasonKey = AsfrReclamationReasons.StationInvalid;
                return false;
            }

            if (station.Faction != Faction.OfPlayer)
            {
                reasonKey = AsfrReclamationReasons.StationInvalid;
                return false;
            }

            if (!IsStationPowered(station, spec))
            {
                reasonKey = AsfrReclamationReasons.NoPower;
                return false;
            }

            if (worker != null && station.IsForbidden(worker))
            {
                reasonKey = AsfrReclamationReasons.StationInvalid;
                return false;
            }

            return true;
        }

        private static bool HasBlockingItemAt(Map map, IntVec3 cell, Thing_AsfrLivingStatue allowedStatue)
        {
            if (map == null || !cell.InBounds(map))
            {
                return true;
            }

            List<Thing> things = cell.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t == null || t.Destroyed || !t.Spawned || t == allowedStatue)
                {
                    continue;
                }

                if (t.def != null && t.def.category == ThingCategory.Item)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsTabletopIngredientCell(Building station, Map map, IntVec3 cell)
        {
            if (station == null || map == null || station.Map != map || !cell.InBounds(map))
            {
                return false;
            }

            if (cell == station.InteractionCell || cell.Fogged(map))
            {
                return false;
            }

            IBillGiver billGiver = station as IBillGiver;
            if (billGiver == null || billGiver.IngredientStackCells == null)
            {
                return false;
            }

            bool listed = false;
            foreach (IntVec3 stackCell in billGiver.IngredientStackCells)
            {
                if (stackCell == cell)
                {
                    listed = true;
                    break;
                }
            }

            if (!listed)
            {
                return false;
            }

            Building edifice = cell.GetEdifice(map);
            return edifice == null || edifice == station;
        }

        public static bool IsValidWorkCell(Building station, Map map, IntVec3 cell, out string reasonKey)
        {
            return IsValidWorkCell(station, map, cell, null, out reasonKey);
        }

        public static bool IsValidWorkCell(
            Building station,
            Map map,
            IntVec3 cell,
            Thing_AsfrLivingStatue expectedStatue,
            out string reasonKey)
        {
            reasonKey = null;
            if (station == null || map == null || station.Map != map || !cell.InBounds(map))
            {
                reasonKey = AsfrReclamationReasons.StationNoSpace;
                return false;
            }

            if (cell == station.InteractionCell || cell.Fogged(map))
            {
                reasonKey = AsfrReclamationReasons.StationNoSpace;
                return false;
            }

            bool validLocation = IsTabletopIngredientCell(station, map, cell);
            if (!validLocation)
            {
                if (cell.Walkable(map) && cell.GetEdifice(map) == null)
                {
                    foreach (IntVec3 adjacentCell in GenAdj.CellsAdjacent8Way(station))
                    {
                        if (adjacentCell == cell)
                        {
                            validLocation = true;
                            break;
                        }
                    }
                }
            }

            if (!validLocation || HasBlockingItemAt(map, cell, expectedStatue))
            {
                reasonKey = AsfrReclamationReasons.StationNoSpace;
                return false;
            }

            return true;
        }

        public static bool TryFindWorkCell(
            Pawn worker,
            Building station,
            Map map,
            IntVec3 preferNear,
            out IntVec3 cell)
        {
            cell = IntVec3.Invalid;
            if (station == null || map == null || station.Map != map)
            {
                return false;
            }

            // Pass 1 (36-2D): Prefer an unoccupied vanilla tabletop cell from IBillGiver.IngredientStackCells,
            // ordered closest to the station's interaction cell (center of tabletop) to match vanilla DoBill.
            IBillGiver billGiver = station as IBillGiver;
            if (billGiver != null && billGiver.IngredientStackCells != null)
            {
                float bestInter = float.MaxValue;
                float bestCenter = float.MaxValue;
                float bestNear = float.MaxValue;
                foreach (IntVec3 candidate in billGiver.IngredientStackCells)
                {
                    if (!IsTabletopIngredientCell(station, map, candidate)
                        || HasBlockingItemAt(map, candidate, null))
                    {
                        continue;
                    }

                    if (worker != null
                        && !worker.CanReach(candidate, PathEndMode.Touch, Danger.Some))
                    {
                        continue;
                    }

                    float interDist = (candidate - station.InteractionCell).LengthHorizontalSquared;
                    float centerDist = (candidate - station.Position).LengthHorizontalSquared;
                    float nearDist = (candidate - preferNear).LengthHorizontalSquared;
                    if (interDist < bestInter
                        || (interDist == bestInter && centerDist < bestCenter)
                        || (interDist == bestInter && centerDist == bestCenter && nearDist < bestNear))
                    {
                        bestInter = interDist;
                        bestCenter = centerDist;
                        bestNear = nearDist;
                        cell = candidate;
                    }
                }

                if (cell.IsValid)
                {
                    return true;
                }
            }

            // Pass 2: When all tabletop cells are occupied, fall back to a safe reachable non-conflicting
            // adjacent cell without moving or disturbing other items.
            float bestAdjInter = float.MaxValue;
            float bestAdjNear = float.MaxValue;
            foreach (IntVec3 candidate in GenAdj.CellsAdjacent8Way(station))
            {
                if (!candidate.InBounds(map)
                    || candidate == station.InteractionCell
                    || !candidate.Walkable(map)
                    || candidate.Fogged(map)
                    || candidate.GetEdifice(map) != null
                    || HasBlockingItemAt(map, candidate, null))
                {
                    continue;
                }

                if (worker != null
                    && !worker.CanReach(candidate, PathEndMode.Touch, Danger.Some))
                {
                    continue;
                }

                float interDist = (candidate - station.InteractionCell).LengthHorizontalSquared;
                float nearDist = (candidate - preferNear).LengthHorizontalSquared;
                if (interDist < bestAdjInter || (interDist == bestAdjInter && nearDist < bestAdjNear))
                {
                    bestAdjInter = interDist;
                    bestAdjNear = nearDist;
                    cell = candidate;
                }
            }

            return cell.IsValid;
        }

        public static bool TryFindStationFor(
            Pawn worker,
            Map map,
            IntVec3 near,
            AsfrReclamationMaterialSpec spec,
            out Building station,
            out IntVec3 workCell,
            out string reasonKey)
        {
            station = null;
            workCell = IntVec3.Invalid;
            reasonKey = null;
            if (worker == null || map == null || spec == null)
            {
                reasonKey = AsfrReclamationReasons.NoStation;
                return false;
            }

            ThingDef stationDef = DefDatabase<ThingDef>.GetNamedSilentFail(spec.StationDefName);
            if (stationDef == null)
            {
                reasonKey = AsfrReclamationReasons.NoStation;
                return false;
            }

            List<Building> candidates = map.listerBuildings != null
                ? map.listerBuildings.AllBuildingsColonistOfDef(stationDef)
                : null;
            if (candidates == null || candidates.Count == 0)
            {
                reasonKey = AsfrReclamationReasons.NoStation;
                return false;
            }

            bool sawAny = false;
            bool sawPowered = false;
            bool sawReservable = false;
            bool sawReachable = false;
            bool sawSpace = false;
            float bestScore = float.MaxValue;
            for (int i = 0; i < candidates.Count; i++)
            {
                Building candidate = candidates[i];
                if (candidate == null
                    || candidate.Destroyed
                    || !candidate.Spawned
                    || candidate.Map != map
                    || candidate.def != stationDef
                    || candidate.Faction != Faction.OfPlayer)
                {
                    continue;
                }

                sawAny = true;
                if (!IsStationPowered(candidate, spec))
                {
                    continue;
                }

                sawPowered = true;
                if (candidate.IsForbidden(worker)
                    || !worker.CanReserve(candidate, 1, -1, null, false))
                {
                    continue;
                }

                sawReservable = true;
                if (!worker.CanReach(candidate, PathEndMode.InteractionCell, Danger.Some))
                {
                    continue;
                }

                sawReachable = true;
                IntVec3 candidateCell;
                if (!TryFindWorkCell(worker, candidate, map, near, out candidateCell))
                {
                    continue;
                }

                sawSpace = true;
                float score = (candidate.Position - near).LengthHorizontalSquared;
                if (score < bestScore)
                {
                    bestScore = score;
                    station = candidate;
                    workCell = candidateCell;
                }
            }

            if (station != null)
            {
                return true;
            }

            if (!sawAny)
            {
                reasonKey = AsfrReclamationReasons.NoStation;
            }
            else if (!sawPowered)
            {
                reasonKey = AsfrReclamationReasons.NoPower;
            }
            else if (!sawReservable)
            {
                reasonKey = AsfrReclamationReasons.StationBusy;
            }
            else if (!sawReachable)
            {
                reasonKey = AsfrReclamationReasons.StationUnreachable;
            }
            else if (!sawSpace)
            {
                reasonKey = AsfrReclamationReasons.StationNoSpace;
            }
            else
            {
                reasonKey = AsfrReclamationReasons.NoStation;
            }

            return false;
        }

        public static bool IsWorkerAtStation(Pawn worker, Building station)
        {
            if (worker == null
                || station == null
                || worker.Map == null
                || station.Map != worker.Map
                || !worker.Spawned)
            {
                return false;
            }

            return worker.Position.DistanceTo(station.InteractionCell) <= 1.9f;
        }

        /// <summary>
        /// Full pre-order menu gate. Also used to build the confirmation draft. Returns
        /// short, player-facing reason keys rather than silently searching for substitutes.
        /// </summary>
        public static bool TryValidateForOrder(
            Pawn worker,
            Thing_AsfrLivingStatue statue,
            out AsfrReclamationMaterialSpec spec,
            out Building station,
            out IntVec3 workCell,
            out int craftingSkill,
            out string reasonKey)
        {
            AsfrReclamationTargetKind _;
            float __;
            return TryValidateForOrder(
                worker,
                statue,
                out spec,
                out station,
                out workCell,
                out craftingSkill,
                out _,
                out __,
                out reasonKey);
        }

        public static bool TryValidateForOrder(
            Pawn worker,
            Thing_AsfrLivingStatue statue,
            out AsfrReclamationMaterialSpec spec,
            out Building station,
            out IntVec3 workCell,
            out int craftingSkill,
            out AsfrReclamationTargetKind targetKind,
            out float targetBodySize,
            out string reasonKey)
        {
            spec = null;
            station = null;
            workCell = IntVec3.Invalid;
            craftingSkill = 0;
            targetKind = AsfrReclamationTargetKind.Humanlike;
            targetBodySize = 0f;
            reasonKey = null;

            if (statue == null || statue.Destroyed)
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            Pawn original = statue.InnerPawn;
            if (original == null)
            {
                reasonKey = AsfrReclamationReasons.MissingInner;
                return false;
            }

            if (original.Dead || original.Destroyed)
            {
                reasonKey = AsfrReclamationReasons.InnerDead;
                return false;
            }

            if (GameComponent_AsfrTimedRecovery.IsRecoveryDueForStatue(
                    statue,
                    AsfrSolidificationRules.CurrentTick))
            {
                reasonKey = AsfrReclamationReasons.TimedRecoveryDue;
                return false;
            }

            if (statue.OriginalPawnId != original.thingIDNumber
                || original.thingIDNumber < 0
                || string.IsNullOrEmpty(statue.StatueUid))
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            if (!TryValidateReclamationTarget(
                    original,
                    statue,
                    out targetKind,
                    out targetBodySize,
                    out reasonKey))
            {
                return false;
            }

            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            if (!statue.Spawned || statue.Map == null)
            {
                if (statue.ParentHolder is Pawn_CarryTracker)
                {
                    reasonKey = AsfrReclamationReasons.Carried;
                }
                else if (custody != null
                    && (custody.IsInOffMapCustody(statue.StatueUid) || custody.ContainsPawn(original)))
                {
                    reasonKey = AsfrReclamationReasons.Custody;
                }
                else
                {
                    reasonKey = AsfrReclamationReasons.NotOnMap;
                }

                return false;
            }

            if (custody != null
                && (custody.IsInOffMapCustody(statue.StatueUid) || custody.ContainsPawn(original)))
            {
                reasonKey = AsfrReclamationReasons.Custody;
                return false;
            }

            Building_AsfrDisplayStand stand;
            if (Building_AsfrDisplayStand.TryGetStandForStatue(statue, out stand))
            {
                reasonKey = AsfrReclamationReasons.OnStand;
                return false;
            }

            if (statue.UnsealDesignated)
            {
                reasonKey = AsfrReclamationReasons.UnsealQueued;
                return false;
            }

            if (!TryResolveStatueSpec(statue, out spec, out reasonKey))
            {
                return false;
            }

            if (!IsWorkerAvailable(worker, out reasonKey))
            {
                return false;
            }

            if (worker.Map != statue.Map)
            {
                reasonKey = AsfrReclamationReasons.WorkerUnavailable;
                return false;
            }

            if (!TryGetCraftingSkill(worker, out craftingSkill, out reasonKey))
            {
                return false;
            }

            if (HasUnresolvedGear(original, statue, out reasonKey))
            {
                return false;
            }

            if (statue.IsForbidden(worker))
            {
                reasonKey = AsfrReclamationReasons.StatueForbidden;
                return false;
            }

            if (!worker.CanReach(statue, PathEndMode.ClosestTouch, Danger.Some))
            {
                reasonKey = AsfrReclamationReasons.StatueUnreachable;
                return false;
            }

            if (!worker.CanReserve(statue, 1, -1, null, false))
            {
                reasonKey = AsfrReclamationReasons.StatueBusy;
                return false;
            }

            if (worker.carryTracker != null && worker.carryTracker.CarriedThing != null)
            {
                reasonKey = AsfrReclamationReasons.WorkerCarrying;
                return false;
            }

            if (!TryFindStationFor(worker, statue.Map, statue.Position, spec, out station, out workCell, out reasonKey))
            {
                return false;
            }

            int outputCount = ComputeReclamationOutputCount(craftingSkill, targetKind, targetBodySize);
            if (outputCount <= 0)
            {
                reasonKey = AsfrReclamationReasons.NoYield;
                return false;
            }

            if (!HasCandidateOutputCell(spec, outputCount, statue.Map, statue.Position))
            {
                reasonKey = AsfrReclamationReasons.NoOutputSpace;
                return false;
            }

            ThingDef corpseDef = original.RaceProps != null ? original.RaceProps.corpseDef : null;
            IntVec3 _;
            if (!TryFindDeathDropCell(statue.Map, statue.Position, worker, corpseDef, out _))
            {
                reasonKey = AsfrReclamationReasons.NoDropCell;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Final pre-death verification. Order fields, live defs, identities, gear, station,
        /// power, distance, reservations and output space must all still match.
        /// </summary>
        public static bool ValidateFinalOrder(
            AsfrReclamationOrder order,
            Pawn worker,
            Thing_AsfrLivingStatue statue,
            Building station,
            out string reasonKey)
        {
            reasonKey = null;
            if (order == null
                || string.IsNullOrEmpty(order.orderId)
                || worker == null
                || statue == null
                || station == null)
            {
                reasonKey = AsfrReclamationReasons.OrderMismatch;
                return false;
            }

            if (!order.MatchesWorker(worker) || !order.MatchesStatue(statue))
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            if (!order.MatchesStation(station))
            {
                reasonKey = AsfrReclamationReasons.StationInvalid;
                return false;
            }

            if (statue.Destroyed
                || !statue.Spawned
                || statue.Map == null
                || statue.Map.uniqueID != order.mapUniqueId)
            {
                reasonKey = AsfrReclamationReasons.NotOnMap;
                return false;
            }

            Pawn original = statue.InnerPawn;
            if (original == null)
            {
                reasonKey = AsfrReclamationReasons.MissingInner;
                return false;
            }

            if (original.Dead || original.Destroyed)
            {
                reasonKey = AsfrReclamationReasons.InnerDead;
                return false;
            }

            if (GameComponent_AsfrTimedRecovery.IsRecoveryDueForStatue(
                    statue,
                    AsfrSolidificationRules.CurrentTick))
            {
                reasonKey = AsfrReclamationReasons.TimedRecoveryDue;
                return false;
            }

            if (original.thingIDNumber != order.originalPawnId
                || statue.OriginalPawnId != order.originalPawnId)
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            AsfrReclamationTargetKind actualTargetKind;
            float actualAnimalBodySize;
            if (!TryValidateReclamationTarget(
                    original,
                    statue,
                    out actualTargetKind,
                    out actualAnimalBodySize,
                    out reasonKey))
            {
                return false;
            }

            if (order.targetKind != actualTargetKind
                || !order.MatchesStatue(statue))
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            if (order.targetKind == AsfrReclamationTargetKind.Animal)
            {
                if (!AsfrAnimalPolicy.IsValidBodySize(actualAnimalBodySize)
                    || order.targetBodySizeSnapshot != actualAnimalBodySize
                    || order.bodySizeSnapshotVersion != statue.BodySizeSnapshotVersion
                    || !string.Equals(
                        order.bodySizeSnapshotSource,
                        statue.BodySizeSnapshotSource,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        order.targetRaceDefNameSnapshot,
                        statue.BodySizeRaceDefNameSnapshot,
                        StringComparison.Ordinal))
                {
                    reasonKey = AsfrReclamationReasons.AnimalSnapshotMismatch;
                    return false;
                }
            }

            if (statue.UnsealDesignated)
            {
                reasonKey = AsfrReclamationReasons.UnsealQueued;
                return false;
            }

            Building_AsfrDisplayStand stand;
            if (Building_AsfrDisplayStand.TryGetStandForStatue(statue, out stand))
            {
                reasonKey = AsfrReclamationReasons.OnStand;
                return false;
            }

            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            if (custody != null
                && (custody.IsInOffMapCustody(statue.StatueUid) || custody.ContainsPawn(original)))
            {
                reasonKey = AsfrReclamationReasons.Custody;
                return false;
            }

            AsfrReclamationMaterialSpec spec;
            if (!TryResolveStatueSpec(statue, out spec, out reasonKey))
            {
                return false;
            }

            if (spec.Kind != order.kind
                || !string.Equals(spec.StuffDefName, order.stuffDefName, StringComparison.Ordinal)
                || !string.Equals(spec.StationDefName, order.stationDefName, StringComparison.Ordinal))
            {
                reasonKey = AsfrReclamationReasons.OrderMismatch;
                return false;
            }

            if (!IsValidReclamationOutput(
                    order.craftingSkill,
                    order.targetKind,
                    order.formulaVersion,
                    order.targetBodySizeSnapshot,
                    order.outputCount))
            {
                reasonKey = AsfrReclamationReasons.OutputInvalid;
                return false;
            }

            if (!IsWorkerAvailable(worker, out reasonKey))
            {
                return false;
            }

            if (worker.Map != statue.Map
                || station.Map != statue.Map
                || !IsStationUsable(station, worker, spec, out reasonKey))
            {
                if (string.IsNullOrEmpty(reasonKey))
                {
                    reasonKey = AsfrReclamationReasons.StationInvalid;
                }

                return false;
            }

            if (statue.IsForbidden(worker) || station.IsForbidden(worker))
            {
                reasonKey = AsfrReclamationReasons.StatueForbidden;
                return false;
            }

            if (!statue.Spawned || statue.Position != order.workCell)
            {
                reasonKey = AsfrReclamationReasons.StationNoSpace;
                return false;
            }

            if (!IsValidWorkCell(station, statue.Map, order.workCell, statue, out reasonKey))
            {
                return false;
            }

            if (!IsWorkerAtStation(worker, station))
            {
                reasonKey = AsfrReclamationReasons.TooFar;
                return false;
            }

            if (!worker.CanReach(station, PathEndMode.InteractionCell, Danger.Some))
            {
                reasonKey = AsfrReclamationReasons.StationUnreachable;
                return false;
            }

            if (!worker.CanReserve(statue, 1, -1, null, false)
                || !worker.CanReserve(station, 1, -1, null, false))
            {
                reasonKey = AsfrReclamationReasons.StatueBusy;
                return false;
            }

            if (HasUnresolvedGear(original, statue, out reasonKey))
            {
                return false;
            }

            if (!HasCandidateOutputCell(spec, order.outputCount, statue.Map, statue.Position))
            {
                reasonKey = AsfrReclamationReasons.NoOutputSpace;
                return false;
            }

            ThingDef corpseDef = original.RaceProps != null ? original.RaceProps.corpseDef : null;
            IntVec3 _;
            if (!TryFindDeathDropCell(statue.Map, statue.Position, worker, corpseDef, out _))
            {
                reasonKey = AsfrReclamationReasons.NoDropCell;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Pre-death capacity proof for the controlled placement below: at each cell in
        /// vanilla near-search order, existing same-def stacks can absorb up to their
        /// remaining stackLimit, and a cell with no things at all can host a fresh stack.
        /// </summary>
        public static bool HasCandidateOutputCell(
            AsfrReclamationMaterialSpec spec,
            int count,
            Map map,
            IntVec3 anchor)
        {
            if (spec == null || count <= 0 || map == null || !anchor.InBounds(map))
            {
                return false;
            }

            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(spec.StuffDefName);
            if (def == null || !def.IsStuff)
            {
                return false;
            }

            int stackLimit = Math.Max(1, def.stackLimit);
            int remaining = count;
            int radial = GenRadial.NumCellsInRadius(12.9f);
            for (int i = 0; i < radial && remaining > 0; i++)
            {
                IntVec3 candidate = anchor + GenRadial.RadialPattern[i];
                if (!candidate.InBounds(map) || candidate.Fogged(map))
                {
                    continue;
                }

                List<Thing> things = candidate.GetThingList(map);
                int room = 0;
                for (int t = 0; t < things.Count; t++)
                {
                    Thing other = things[t];
                    if (other != null
                        && !other.Destroyed
                        && other.Spawned
                        && other.def == def
                        && other.stackCount > 0
                        && other.stackCount < stackLimit)
                    {
                        room += stackLimit - other.stackCount;
                    }
                }

                if (room > 0)
                {
                    remaining -= Math.Min(remaining, room);
                    continue;
                }

                if (things.Count == 0
                    && candidate.GetEdifice(map) == null
                    && GenSpawn.CanSpawnAt(def, candidate, map, null, true))
                {
                    remaining -= Math.Min(remaining, stackLimit);
                }
            }

            return remaining <= 0;
        }

        /// <summary>
        /// Picks one controlled delivery step in vanilla near-search order:
        ///   1) merge into the first existing same-def stack with free stack space;
        ///   2) otherwise spawn a fresh stack into the nearest completely empty cell.
        /// The caller persists the exact target/new Thing IDs before mutating anything, so
        /// a crash/exception can be resolved by identity instead of a map-wide def count.
        /// excludedTargetId (test/continuation safety) skips a target another open record
        /// already has an in-flight merge receipt for.
        /// </summary>
        public static bool TryChooseOutputPlacement(
            AsfrReclamationMaterialSpec spec,
            int remainingCount,
            Map map,
            IntVec3 anchor,
            Predicate<int> excludedTargetId,
            out Thing mergeTarget,
            out IntVec3 spawnCell,
            out int chunk)
        {
            mergeTarget = null;
            spawnCell = IntVec3.Invalid;
            chunk = 0;
            if (spec == null || remainingCount <= 0 || map == null || !anchor.InBounds(map))
            {
                return false;
            }

            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(spec.StuffDefName);
            if (def == null || !def.IsStuff)
            {
                return false;
            }

            int stackLimit = Math.Max(1, def.stackLimit);
            int radial = GenRadial.NumCellsInRadius(12.9f);
            for (int i = 0; i < radial; i++)
            {
                IntVec3 candidate = anchor + GenRadial.RadialPattern[i];
                if (!candidate.InBounds(map) || candidate.Fogged(map))
                {
                    continue;
                }

                List<Thing> things = candidate.GetThingList(map);
                for (int t = 0; t < things.Count; t++)
                {
                    Thing other = things[t];
                    if (other == null
                        || other.Destroyed
                        || !other.Spawned
                        || other.def != def
                        || other.stackCount <= 0
                        || other.stackCount >= stackLimit)
                    {
                        continue;
                    }

                    if (excludedTargetId != null && excludedTargetId(other.thingIDNumber))
                    {
                        continue;
                    }

                    mergeTarget = other;
                    chunk = Math.Min(remainingCount, stackLimit - other.stackCount);
                    return chunk > 0;
                }

                if (things.Count == 0
                    && candidate.GetEdifice(map) == null
                    && GenSpawn.CanSpawnAt(def, candidate, map, null, true))
                {
                    spawnCell = candidate;
                    chunk = Math.Min(remainingCount, stackLimit);
                    return chunk > 0;
                }
            }

            return false;
        }

        public static bool TryFindDeathDropCell(
            Map map,
            IntVec3 origin,
            Pawn worker,
            ThingDef corpseDef,
            out IntVec3 cell)
        {
            cell = IntVec3.Invalid;
            if (map == null || !origin.InBounds(map))
            {
                return false;
            }

            int radial = GenRadial.NumCellsInRadius(2.9f);
            for (int i = 0; i < radial; i++)
            {
                IntVec3 candidate = origin + GenRadial.RadialPattern[i];
                if (!candidate.InBounds(map)
                    || candidate == origin
                    || (worker != null && candidate == worker.Position)
                    || !candidate.Standable(map)
                    || candidate.Fogged(map)
                    || candidate.GetEdifice(map) != null)
                {
                    continue;
                }

                if (corpseDef != null
                    && !GenSpawn.CanSpawnAt(corpseDef, candidate, map, null, true))
                {
                    continue;
                }

                cell = candidate;
                return true;
            }

            return false;
        }

        /// <summary>
        /// The kill uses the vanilla Pawn.Kill pipeline with the crafter as instigator, so
        /// TaleUtility, BattleLog, relation notifications and PawnDiedOrDownedThoughtsUtility
        /// run exactly as for any other death. It never sets Dead manually.
        /// </summary>
        public static DamageInfo CreateDeathDamageInfo(Pawn victim, Pawn worker, AsfrReclamationKind kind)
        {
            return new DamageInfo(
                DamageDefOf.ExecutionCut,
                9999f,
                999f,
                -1f,
                worker,
                null,
                null,
                DamageInfo.SourceCategory.ThingOrUnknown,
                victim,
                false,
                false,
                QualityCategory.Normal,
                false,
                false);
        }
    }
}
