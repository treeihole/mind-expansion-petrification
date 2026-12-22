using System;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    public struct AsfrRingWillingnessProbeResult
    {
        public bool HasAcceptableOrdinaryJoy;
        public bool Failed;
        public string FailureDetail;
    }

    /// <summary>
    /// Read-only "would vanilla give this person an ordinary recreation job right now?"
    /// probe. It follows JobGiver_GetJoy's JoyGiver filters, but never assigns the Job.
    /// Random draws are isolated in a saved/restored Rand state seeded by the pawn ID, so
    /// repeating the same request cannot reroll either the probe or the final consent.
    /// Only official Ludeon content is probed; third-party JoyGivers are not executed.
    /// R7 v2: a throwing official giver is reported with its DefName and stage and makes
    /// the whole probe fail. It is never swallowed as "no ordinary joy", which could
    /// accidentally grant consent.
    /// </summary>
    public static class AsfrRingWillingnessProbe
    {
        public static AsfrRingWillingnessProbeResult Probe(Pawn pawn)
        {
            AsfrRingWillingnessProbeResult result = new AsfrRingWillingnessProbeResult();
            if (pawn == null
                || pawn.needs == null
                || pawn.needs.joy == null
                || pawn.needs.joy.tolerances == null)
            {
                return result;
            }

            int seed = pawn.thingIDNumber ^ 63216713;
            Rand.PushState(seed);
            try
            {
                var defs = DefDatabase<JoyGiverDef>.AllDefsListForReading;
                for (int i = 0; i < defs.Count; i++)
                {
                    JoyGiverDef def = defs[i];
                    if (def == null
                        || def.baseChance <= 0f
                        || def.joyKind == null
                        || def.giverClass == null
                        || !IsOfficialLudeonDef(def)
                        || pawn.needs.joy.tolerances.BoredOf(def.joyKind))
                    {
                        continue;
                    }

                    if (def.pctPawnsEverDo < 1f && Rand.Value >= def.pctPawnsEverDo)
                    {
                        continue;
                    }

                    JoyGiver worker;
                    try
                    {
                        worker = def.Worker;
                    }
                    catch (Exception ex)
                    {
                        return Fail(def, "Worker", ex);
                    }

                    bool canBeGiven;
                    try
                    {
                        canBeGiven = worker != null && worker.CanBeGivenTo(pawn);
                    }
                    catch (Exception ex)
                    {
                        return Fail(def, "CanBeGivenTo", ex);
                    }

                    if (!canBeGiven)
                    {
                        continue;
                    }

                    try
                    {
                        Job job = worker.TryGiveJob(pawn);
                        if (job != null)
                        {
                            result.HasAcceptableOrdinaryJoy = true;
                            return result;
                        }
                    }
                    catch (Exception ex)
                    {
                        return Fail(def, "TryGiveJob", ex);
                    }
                }
            }
            finally
            {
                Rand.PopState();
            }

            return result;
        }

        private static AsfrRingWillingnessProbeResult Fail(
            JoyGiverDef def,
            string stage,
            Exception exception)
        {
            string defName = def != null && !string.IsNullOrEmpty(def.defName)
                ? def.defName
                : "<null-def>";
            string type = exception != null ? exception.GetType().Name : "NullException";
            string message = exception != null ? exception.Message : "null";
            return new AsfrRingWillingnessProbeResult
            {
                HasAcceptableOrdinaryJoy = false,
                Failed = true,
                FailureDetail = "JoyGiver=" + defName
                    + "; stage=" + stage
                    + "; exception=" + type
                    + ": " + message
            };
        }

        private static bool IsOfficialLudeonDef(JoyGiverDef def)
        {
            return def.modContentPack != null
                && !string.IsNullOrEmpty(def.modContentPack.PackageId)
                && def.modContentPack.PackageId.StartsWith("ludeon.rimworld", StringComparison.OrdinalIgnoreCase);
        }
    }
}
