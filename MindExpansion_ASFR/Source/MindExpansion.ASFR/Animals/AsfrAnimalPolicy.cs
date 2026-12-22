using System;
using System.Collections.Generic;

namespace MindExpansion.ASFR
{
    public enum AsfrAnimalRejection
    {
        None = 0,
        NullTarget,
        Dead,
        MissingHealth,
        NotSpawned,
        NotAnimal,
        Insect,
        Mutant,
        SpeciesNotOpen,
        AgeUnknown,
        Juvenile,
        OwnedOrFaction,
        QuestProtected,
        SpecialDeath,
        InvalidBodySize,
        Domesticated
    }

    public enum AsfrAnimalCatalystCommitDecision
    {
        PreserveDose = 0,
        ConsumeOne = 1
    }

    /// <summary>
    /// Inputs needed to decide whether a live pawn is an opened adult wild animal.
    /// Kept as plain values so the same policy can be checked offline without RimWorld.
    /// </summary>
    public struct AsfrAnimalCandidate
    {
        public string defName;
        public bool isAnimal;
        public bool isInsect;
        public bool isMutant;
        public bool isHumanlikeOrToolUser;
        public bool hasFactionOrOwner;
        public bool hasQuestProtection;
        public bool isSpawnedOnMap;
        public bool hasHealth;
        public bool isDead;
        public bool ageDataReady;
        public bool adultAge;
        public bool adultLifeStage;
        public bool specialDeath;
        // Defaults false so older offline callers that do not know wildness keep their prior
        // explicit inputs. Runtime BuildCandidate always fills this from the vanilla Wildness
        // stat; any unknown/non-positive value is fail-closed.
        public bool nonWildSpecies;
        public float bodySize;
    }

    /// <summary>
    /// M3.4 #36-1/#36-2 policy: one generic gate for ordinary vanilla
    /// animals, with the opened set limited to the 45 non-insect, non-special-death,
    /// wild-capable adult candidates verified against the supplied 61-row table and
    /// the local vanilla race definitions. No per-animal behavioural branches exist.
    /// </summary>
    public static class AsfrAnimalPolicy
    {
        public const float HighRiskCombatPower = 200f;
        public const float HighRiskManhunterChance = 0.5f;

        public static readonly string[] OpenSpecies =
        {
            "GuineaPig", "Hare", "Rat", "Snowhare", "Squirrel", "Cobra", "Chinchilla",
            "Monkey", "Iguana", "Raccoon", "Alphabeaver", "Tortoise", "Fox_Arctic",
            "Fox_Fennec", "Fox_Red", "Cassowary", "Emu", "Goose", "Lynx", "Turkey",
            "Gazelle", "Capybara", "WildBoar", "Wolf_Arctic", "Wolf_Timber", "Alpaca",
            "Caribou", "Cougar", "Ibex", "Ostrich", "Panther", "Deer", "Warg",
            "Dromedary", "Elk", "Yak", "Bear_Grizzly", "Bear_Polar", "Bison", "Horse",
            "Muffalo", "Rhinoceros", "Elephant", "Megasloth", "Thrumbo",
            "YorkshireTerrier", "Husky", "LabradorRetriever", "Cat", "Chicken",
            "Duck", "Pig", "Cow", "Sheep", "Goat", "Donkey"
        };

        public static bool IsOpenSpecies(string defName)
        {
            if (string.IsNullOrEmpty(defName))
            {
                return false;
            }

            for (int i = 0; i < OpenSpecies.Length; i++)
            {
                if (string.Equals(OpenSpecies[i], defName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsValidBodySize(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value) && value > 0f;
        }

        /// <summary>
        /// Vanilla Wildness &lt;= 0 identifies a domestic-only species that cannot supply a
        /// wild, unowned target. Unknown/non-finite values fail closed as well. This is
        /// separate from OwnedOrFaction, which rejects an actual domesticated individual
        /// even for a wild-capable species such as Muffalo or Horse.
        /// </summary>
        public static bool IsWildnessEligible(float wildness)
        {
            return !float.IsNaN(wildness) && !float.IsInfinity(wildness) && wildness > 0f;
        }

        /// <summary>
        /// Only a humanlike (non-animal) Pawn may originate a new subjective experience
        /// record. Runtime methods call this before touching a pending ledger; old stored
        /// entries are never inspected or cleaned by this rule.
        /// </summary>
        public static bool IsSubjectiveParticipant(bool isHumanlike, bool isAnimal)
        {
            return isHumanlike && !isAnimal;
        }

        public static bool IsSupportedMaterial(string materialDefName)
        {
            if (string.IsNullOrEmpty(materialDefName))
            {
                return false;
            }

            string[] supported = AsfrSolidificationRules.MaterialDefNames;
            for (int i = 0; i < supported.Length; i++)
            {
                if (string.Equals(supported[i], materialDefName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Resolves one catalyst vial to exactly the material its ingestion outcome
        /// declares. A missing declaration falls back exactly like the existing
        /// IngestionOutcomeDoer; a known declaration that disagrees with the vial
        /// defName is rejected rather than silently remapped.
        /// </summary>
        public static bool TryResolveCatalystMaterial(
            string vialDefName,
            bool declaredMaterialIsKnown,
            string declaredMaterialDefName,
            out string materialDefName)
        {
            materialDefName = null;
            string declared = string.IsNullOrEmpty(declaredMaterialDefName)
                ? AsfrSolidificationRules.DefaultMaterialDefName
                : declaredMaterialDefName;
            if (!string.IsNullOrEmpty(declaredMaterialDefName) && !declaredMaterialIsKnown)
            {
                return false;
            }

            if (!IsSupportedMaterial(declared))
            {
                return false;
            }

            if (!string.Equals(
                    AsfrSolidificationRules.GetCatalystVialDefName(declared),
                    vialDefName,
                    StringComparison.Ordinal))
            {
                return false;
            }

            materialDefName = declared;
            return true;
        }

        public static AsfrAnimalRejection Evaluate(AsfrAnimalCandidate candidate)
        {
            if (string.IsNullOrEmpty(candidate.defName) && !candidate.isAnimal)
            {
                return AsfrAnimalRejection.NullTarget;
            }

            if (candidate.isDead)
            {
                return AsfrAnimalRejection.Dead;
            }

            if (!candidate.hasHealth)
            {
                return AsfrAnimalRejection.MissingHealth;
            }

            if (!candidate.isSpawnedOnMap)
            {
                return AsfrAnimalRejection.NotSpawned;
            }

            if (candidate.isHumanlikeOrToolUser || !candidate.isAnimal)
            {
                return AsfrAnimalRejection.NotAnimal;
            }

            if (candidate.isInsect)
            {
                return AsfrAnimalRejection.Insect;
            }

            if (candidate.isMutant)
            {
                return AsfrAnimalRejection.Mutant;
            }

            if (!IsOpenSpecies(candidate.defName))
            {
                return AsfrAnimalRejection.SpeciesNotOpen;
            }

            // V2 Track D: lift blanket rejections for domestic/non-wild species, player-tamed
            // or other-faction animals, juveniles, and quest-tagged animals while keeping
            // data validity (ageDataReady), liveness, insect/mutant, special-death, and bodySize.
            if (!candidate.ageDataReady)
            {
                return AsfrAnimalRejection.AgeUnknown;
            }

            if (candidate.specialDeath)
            {
                return AsfrAnimalRejection.SpecialDeath;
            }

            if (!IsValidBodySize(candidate.bodySize))
            {
                return AsfrAnimalRejection.InvalidBodySize;
            }

            return AsfrAnimalRejection.None;
        }

        public static bool IsHighRisk(float combatPower, float manhunterOnDamageChance)
        {
            if (float.IsNaN(combatPower) || float.IsNaN(manhunterOnDamageChance))
            {
                return false;
            }

            return combatPower >= HighRiskCombatPower
                || manhunterOnDamageChance >= HighRiskManhunterChance;
        }

        public static AsfrAnimalCatalystCommitDecision DecideCatalystCommit(
            bool operatorValid,
            bool targetValid,
            bool targetEligibleAndUnsealed,
            bool carryingVial,
            bool vialMaterialMatches,
            int carriedStackCount)
        {
            bool commit = operatorValid
                && targetValid
                && targetEligibleAndUnsealed
                && carryingVial
                && vialMaterialMatches
                && carriedStackCount >= 1;
            return commit
                ? AsfrAnimalCatalystCommitDecision.ConsumeOne
                : AsfrAnimalCatalystCommitDecision.PreserveDose;
        }

        public static int VialCountAfterCommit(
            int countBefore,
            AsfrAnimalCatalystCommitDecision decision)
        {
            int clamped = Math.Max(0, countBefore);
            return decision == AsfrAnimalCatalystCommitDecision.ConsumeOne
                ? Math.Max(0, clamped - 1)
                : clamped;
        }
    }
}
