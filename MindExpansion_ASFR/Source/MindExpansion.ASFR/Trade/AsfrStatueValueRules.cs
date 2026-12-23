using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    public struct AsfrStatueValueBreakdown
    {
        public float materialValue;
        public float innerPawnRawValue;
        public float subjectFactor;
        public float innerPawnContribution;
        public float residualGearRawValue;
        public float residualGearContribution;
        public float baseSubtotal;
        public float vanillaDurabilityFactor;
        public float durabilityFactor;
        public float finalEstimatedValue;
        public bool isAnimal;
        public int residualGearItemCount;
    }

    /// <summary>
    /// Alpha.3 Task D: Living statue MarketValue formula and breakdown.
    ///
    ///   MarketValue = (MaterialValue
    ///                 + InnerPawnMarketValue * SubjectFactor
    ///                 + ResidualGearMarketValue * 0.75)
    ///                 * DurabilityFactor
    ///
    ///   SubjectFactor    = 0.60 (humanlike), 0.75 (animal)
    ///   DurabilityFactor = max(0.35, vanilla StatPart_Health curve factor)
    ///
    /// Implants/bionics/body parts are NOT in the four external gear trackers; they are already
    /// included in InnerPawnMarketValue and are never double-counted.
    /// </summary>
    public static class AsfrStatueValueRules
    {
        public const float HumanSubjectFactor = 0.60f;
        public const float AnimalSubjectFactor = 0.75f;
        public const float ResidualGearFactor = 0.75f;
        public const float MinDurabilityFactor = 0.35f;

        private static SimpleCurve cachedVanillaHealthCurve;

        public static float GetSubjectFactor(bool isAnimal)
        {
            return isAnimal ? AnimalSubjectFactor : HumanSubjectFactor;
        }

        public static float ClampDurabilityFactor(float vanillaHealthFactor)
        {
            if (float.IsNaN(vanillaHealthFactor) || float.IsInfinity(vanillaHealthFactor))
            {
                return 1f;
            }

            return Mathf.Max(MinDurabilityFactor, Mathf.Clamp01(vanillaHealthFactor));
        }

        /// <summary>
        /// Pure fallback evaluation of RimWorld's vanilla MarketValue StatPart_Health curve:
        /// (0.0 -> 0.0), (0.5 -> 0.1), (0.6 -> 0.5), (0.9 -> 1.0).
        /// Used by offline logic checks and as fallback if StatDefOf.MarketValue is not loaded.
        /// </summary>
        public static float EvaluateDefaultVanillaHealthCurve(float hitPointsRatio)
        {
            float r = Mathf.Clamp01(hitPointsRatio);
            if (r <= 0.5f)
            {
                return (r / 0.5f) * 0.1f;
            }

            if (r <= 0.6f)
            {
                return 0.1f + ((r - 0.5f) / 0.1f) * 0.4f;
            }

            if (r <= 0.9f)
            {
                return 0.5f + ((r - 0.6f) / 0.3f) * 0.5f;
            }

            return 1f;
        }

        public static float EvaluateVanillaHealthFactor(int hitPoints, int maxHitPoints)
        {
            if (maxHitPoints <= 0)
            {
                return 1f;
            }

            float ratio = Mathf.Clamp01((float)hitPoints / maxHitPoints);
            SimpleCurve curve = GetVanillaMarketValueHealthCurve();
            if (curve != null)
            {
                return Mathf.Clamp01(curve.Evaluate(ratio));
            }

            return EvaluateDefaultVanillaHealthCurve(ratio);
        }

        public static float ComputeDurabilityFactor(int hitPoints, int maxHitPoints)
        {
            return ClampDurabilityFactor(EvaluateVanillaHealthFactor(hitPoints, maxHitPoints));
        }

        /// <summary>Pure arithmetic formula for unit/offline logic verification.</summary>
        public static AsfrStatueValueBreakdown ComputePure(
            float materialValue,
            float innerPawnRawValue,
            bool isAnimal,
            float residualGearRawValue,
            int hitPoints,
            int maxHitPoints,
            int residualGearItemCount = 0)
        {
            float mat = Mathf.Max(0f, materialValue);
            float pawnRaw = Mathf.Max(0f, innerPawnRawValue);
            float factor = GetSubjectFactor(isAnimal);
            float pawnContrib = pawnRaw * factor;
            float gearRaw = Mathf.Max(0f, residualGearRawValue);
            float gearContrib = gearRaw * ResidualGearFactor;
            float subtotal = mat + pawnContrib + gearContrib;
            float vanillaDur = EvaluateDefaultVanillaHealthCurve(
                maxHitPoints > 0 ? Mathf.Clamp01((float)hitPoints / maxHitPoints) : 1f);
            float dur = ClampDurabilityFactor(vanillaDur);
            return new AsfrStatueValueBreakdown
            {
                materialValue = mat,
                innerPawnRawValue = pawnRaw,
                subjectFactor = factor,
                innerPawnContribution = pawnContrib,
                residualGearRawValue = gearRaw,
                residualGearContribution = gearContrib,
                baseSubtotal = subtotal,
                vanillaDurabilityFactor = vanillaDur,
                durabilityFactor = dur,
                finalEstimatedValue = subtotal * dur,
                isAnimal = isAnimal,
                residualGearItemCount = residualGearItemCount
            };
        }

        public static AsfrStatueValueBreakdown ComputeBreakdown(Thing_AsfrLivingStatue statue)
        {
            if (statue == null)
            {
                return default(AsfrStatueValueBreakdown);
            }

            float matValue = statue.GetMaterialMarketValue();
            Pawn inner = statue.InnerPawn;
            if (inner == null)
            {
                int maxHpEmpty = statue.EffectiveMaxHitPoints;
                float vanillaEmpty = EvaluateVanillaHealthFactor(statue.HitPoints, maxHpEmpty);
                float durEmpty = ClampDurabilityFactor(vanillaEmpty);
                return new AsfrStatueValueBreakdown
                {
                    materialValue = matValue,
                    subjectFactor = HumanSubjectFactor,
                    baseSubtotal = matValue,
                    vanillaDurabilityFactor = vanillaEmpty,
                    durabilityFactor = durEmpty,
                    finalEstimatedValue = matValue * durEmpty
                };
            }

            bool isAnimal = AsfrAnimalRules.IsAnimalSubject(inner);
            float subjectFactor = GetSubjectFactor(isAnimal);
            float pawnRaw = ComputeInnerPawnMarketValueWithoutSealPenalty(inner);
            float pawnContrib = pawnRaw * subjectFactor;

            int gearCount;
            float gearRaw = ComputeResidualGearMarketValue(inner, out gearCount);
            float gearContrib = gearRaw * ResidualGearFactor;

            float subtotal = matValue + pawnContrib + gearContrib;
            int maxHp = statue.EffectiveMaxHitPoints;
            float vanillaDur = EvaluateVanillaHealthFactor(statue.HitPoints, maxHp);
            float dur = ClampDurabilityFactor(vanillaDur);

            return new AsfrStatueValueBreakdown
            {
                materialValue = matValue,
                innerPawnRawValue = pawnRaw,
                subjectFactor = subjectFactor,
                innerPawnContribution = pawnContrib,
                residualGearRawValue = gearRaw,
                residualGearContribution = gearContrib,
                baseSubtotal = subtotal,
                vanillaDurabilityFactor = vanillaDur,
                durabilityFactor = dur,
                finalEstimatedValue = subtotal * dur,
                isAnimal = isAnimal,
                residualGearItemCount = gearCount
            };
        }

        /// <summary>
        /// Unfinalized subtotal fed to StatWorker.GetValueUnfinalized for both MarketValue and
        /// MarketValueIgnoreHp. StatPart_Health then applies the clamped durability factor once
        /// for MarketValue (and leaves MarketValueIgnoreHp at full subtotal).
        /// </summary>
        public static float GetUnfinalizedMarketValue(Thing_AsfrLivingStatue statue)
        {
            return ComputeBreakdown(statue).baseSubtotal;
        }

        public static float GetDurabilityMarketValueFactor(Thing_AsfrLivingStatue statue)
        {
            if (statue == null)
            {
                return 1f;
            }

            return ComputeDurabilityFactor(statue.HitPoints, statue.EffectiveMaxHitPoints);
        }

        /// <summary>
        /// Evaluates the inner Pawn's true vanilla MarketValue without the temporary Moving/
        /// Manipulation/Talking=0 penalty from Hediff_AsfrSolidification. All real injuries,
        /// scars, missing body parts, implants, traits, skills, age and genes remain active.
        /// </summary>
        public static float ComputeInnerPawnMarketValueWithoutSealPenalty(Pawn inner)
        {
            if (inner == null || inner.Destroyed)
            {
                return 0f;
            }

            bool prev = Hediff_AsfrSolidification.SuppressCapModsForValuation;
            Hediff_AsfrSolidification.SuppressCapModsForValuation = true;
            try
            {
                if (inner.health != null && inner.health.capacities != null)
                {
                    inner.health.capacities.Notify_CapacityLevelsDirty();
                }

                float val = inner.GetStatValue(StatDefOf.MarketValue, true);
                if (float.IsNaN(val) || float.IsInfinity(val) || val < 0f)
                {
                    return 0f;
                }

                return val;
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR] Inner pawn market value evaluation failed: "
                    + ex.GetType().Name + ": " + ex.Message);
                return 0f;
            }
            finally
            {
                Hediff_AsfrSolidification.SuppressCapModsForValuation = prev;
                if (inner.health != null && inner.health.capacities != null)
                {
                    inner.health.capacities.Notify_CapacityLevelsDirty();
                }
            }
        }

        /// <summary>
        /// Sums MarketValue * stackCount for external items still held inside the Pawn's four
        /// trackers (worn apparel, equipment, inventory, carried thing). Implants/bionics/body
        /// parts live in health.hediffSet and are intentionally NOT counted here.
        /// </summary>
        public static float ComputeResidualGearMarketValue(Pawn inner, out int itemCount)
        {
            itemCount = 0;
            if (inner == null || inner.Destroyed)
            {
                return 0f;
            }

            float total = 0f;
            if (inner.apparel != null && inner.apparel.WornApparel != null)
            {
                List<Apparel> worn = inner.apparel.WornApparel;
                for (int i = 0; i < worn.Count; i++)
                {
                    total += SafeItemValue(worn[i], ref itemCount);
                }
            }

            if (inner.equipment != null && inner.equipment.AllEquipmentListForReading != null)
            {
                List<ThingWithComps> eqs = inner.equipment.AllEquipmentListForReading;
                for (int i = 0; i < eqs.Count; i++)
                {
                    total += SafeItemValue(eqs[i], ref itemCount);
                }
            }

            if (inner.inventory != null
                && inner.inventory.innerContainer != null
                && inner.inventory.innerContainer.InnerListForReading != null)
            {
                List<Thing> inv = inner.inventory.innerContainer.InnerListForReading;
                for (int i = 0; i < inv.Count; i++)
                {
                    total += SafeItemValue(inv[i], ref itemCount);
                }
            }

            if (inner.carryTracker != null && inner.carryTracker.CarriedThing != null)
            {
                total += SafeItemValue(inner.carryTracker.CarriedThing, ref itemCount);
            }

            return total;
        }

        private static float SafeItemValue(Thing thing, ref int itemCount)
        {
            if (thing == null || thing.Destroyed || thing.stackCount <= 0)
            {
                return 0f;
            }

            itemCount++;
            float unit = thing.MarketValue;
            if (float.IsNaN(unit) || float.IsInfinity(unit) || unit < 0f)
            {
                return 0f;
            }

            return unit * thing.stackCount;
        }

        private static SimpleCurve GetVanillaMarketValueHealthCurve()
        {
            if (cachedVanillaHealthCurve != null)
            {
                return cachedVanillaHealthCurve;
            }

            StatDef mv = StatDefOf.MarketValue;
            if (mv != null && mv.parts != null)
            {
                for (int i = 0; i < mv.parts.Count; i++)
                {
                    StatPart_Health healthPart = mv.parts[i] as StatPart_Health;
                    if (healthPart != null && healthPart.Curve != null)
                    {
                        cachedVanillaHealthCurve = healthPart.Curve;
                        return cachedVanillaHealthCurve;
                    }
                }
            }

            return null;
        }
    }
}
