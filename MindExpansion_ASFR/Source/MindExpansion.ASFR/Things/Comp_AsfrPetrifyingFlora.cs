using System.Collections.Generic;
using System.Globalization;
using MindExpansion;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace MindExpansion.ASFR
{
    public class Comp_AsfrPetrifyingFlora : ThingComp
    {
        private static readonly Color ArmedRingColor = new Color(0.95f, 0.32f, 0.22f, 0.9f);
        private static readonly Color SafeRingColor = new Color(0.28f, 0.85f, 0.65f, 0.85f);
        private static readonly Color GrowingRingColor = new Color(0.75f, 0.78f, 0.82f, 0.65f);
        private static Texture2D cachedProvokeIcon;

        private int nextTriggerTick;
        private bool provokeDesignated;
        private bool provokedWindow;
        private int harvestCount;
        private string boundMaterialDefName = string.Empty;
        private int lastTriggerTick = -1;
        private int lastTriggeredHumanCount;
        private int lastTriggeredAnimalCount;
        private int lastTriggeredHerdGroupCount;
        private int lastTriggeredNeighborFloraCount;

        private CompProperties_AsfrPetrifyingFlora Props
        {
            get { return props as CompProperties_AsfrPetrifyingFlora; }
        }

        public float EffectiveRadius
        {
            get
            {
                CompProperties_AsfrPetrifyingFlora properties = Props;
                return properties != null ? properties.radius : AsfrSolidificationRules.FloraRadius;
            }
        }

        public int NextTriggerTick
        {
            get { return nextTriggerTick; }
        }

        public int HarvestCount
        {
            get { return harvestCount; }
        }

        public int LastTriggerTick
        {
            get { return lastTriggerTick; }
        }

        public int LastTriggeredHumanCount
        {
            get { return lastTriggeredHumanCount; }
        }

        public int LastTriggeredAnimalCount
        {
            get { return lastTriggeredAnimalCount; }
        }

        public int LastTriggeredHerdGroupCount
        {
            get { return lastTriggeredHerdGroupCount; }
        }

        public int LastTriggeredNeighborFloraCount
        {
            get { return lastTriggeredNeighborFloraCount; }
        }

        public int MaxHarvests
        {
            get
            {
                CompProperties_AsfrPetrifyingFlora properties = Props;
                return properties != null && properties.maxHarvests > 0 ? properties.maxHarvests : 1;
            }
        }

        public string EffectiveMaterialDefName
        {
            get
            {
                if (!string.IsNullOrEmpty(boundMaterialDefName)
                    && DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(boundMaterialDefName) != null)
                {
                    return boundMaterialDefName;
                }

                if (parent != null && parent.Map != null)
                {
                    return AsfrSolidificationRules.ResolveMaterialForFloraCell(parent.Map, parent.Position);
                }

                return AsfrSolidificationRules.DefaultMaterialDefName;
            }
        }

        public bool ProvokeDesignated
        {
            get { return provokeDesignated; }
            set { provokeDesignated = value; }
        }

        public bool IsGrownEnough
        {
            get
            {
                CompProperties_AsfrPetrifyingFlora properties = Props;
                Plant plant = parent as Plant;
                return properties != null && plant != null && plant.Growth >= properties.minGrowth;
            }
        }

        public bool IsInCooldown
        {
            get { return AsfrSolidificationRules.CurrentTick < nextTriggerTick; }
        }

        public bool IsArmed
        {
            get { return IsGrownEnough && !IsInCooldown; }
        }

        public bool IsMatureForHarvest
        {
            get
            {
                Plant plant = parent as Plant;
                return plant != null && plant.HarvestableNow;
            }
        }

        public bool IsCoveredByOtherArmedFlora
        {
            get
            {
                if (parent == null || !parent.Spawned || parent.Map == null)
                {
                    return false;
                }

                MapComponent_AsfrFlora tracker = parent.Map.GetComponent<MapComponent_AsfrFlora>();
                return tracker != null && tracker.IsCellInAnyArmedFloraRadius(parent.Position, parent);
            }
        }

        public bool IsSafeToHarvestSelf
        {
            get { return IsMatureForHarvest && !IsArmed; }
        }

        public bool IsSafeToHarvestNow
        {
            get { return IsSafeToHarvestSelf && !IsCoveredByOtherArmedFlora; }
        }

        private static Texture2D ProvokeIcon
        {
            get
            {
                if (cachedProvokeIcon == null)
                {
                    cachedProvokeIcon = ContentFinder<Texture2D>.Get("UI/Commands/Attack", false)
                        ?? ContentFinder<Texture2D>.Get("UI/Designators/Harvest", false)
                        ?? BaseContent.WhiteTex;
                }

                return cachedProvokeIcon;
            }
        }

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            if (parent != null && parent.Map != null)
            {
                if (string.IsNullOrEmpty(boundMaterialDefName))
                {
                    boundMaterialDefName = AsfrSolidificationRules.ResolveMaterialForFloraCell(
                        parent.Map,
                        parent.Position);
                }

                MapComponent_AsfrFlora tracker = parent.Map.GetComponent<MapComponent_AsfrFlora>();
                if (tracker != null)
                {
                    tracker.Register(this);
                }
            }
        }

        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish)
        {
            if (map != null)
            {
                MapComponent_AsfrFlora tracker = map.GetComponent<MapComponent_AsfrFlora>();
                if (tracker != null)
                {
                    tracker.Unregister(this);
                }
            }

            base.PostDeSpawn(map, mode);
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref nextTriggerTick, "MEASFR_NextTriggerTick", 0);
            Scribe_Values.Look(ref provokeDesignated, "MEASFR_ProvokeDesignated", false);
            Scribe_Values.Look(ref provokedWindow, "MEASFR_ProvokedWindow", false);
            Scribe_Values.Look(ref harvestCount, "MEASFR_HarvestCount", 0);
            Scribe_Values.Look(ref boundMaterialDefName, "MEASFR_BoundMaterialDef", string.Empty);
        }

        public void NotifyHarvestCompleted()
        {
            harvestCount++;
            if (MaxHarvests > 0 && harvestCount >= MaxHarvests && parent != null && !parent.Destroyed)
            {
                parent.Destroy(DestroyMode.Vanish);
            }
        }

        public override void CompTickLong()
        {
            base.CompTickLong();
            if (parent == null
                || !parent.Spawned
                || parent.Map == null)
            {
                return;
            }

            TryTrigger();
        }

        internal void TryTriggerFromProximity()
        {
            if (parent == null || !parent.Spawned || parent.Map == null)
            {
                return;
            }

            TryTrigger();
        }

        public bool TryProvokeSafeDischarge(Pawn actor)
        {
            if (parent == null || !parent.Spawned || parent.Map == null || !IsArmed)
            {
                provokeDesignated = false;
                return false;
            }

            CompProperties_AsfrPetrifyingFlora properties = Props;
            int windowTicks = properties != null && properties.provokeSafeWindowTicks > 0
                ? properties.provokeSafeWindowTicks
                : AsfrSolidificationRules.FloraProvokeSafeWindowTicks;

            int now = AsfrSolidificationRules.CurrentTick;
            nextTriggerTick = now + windowTicks;
            provokedWindow = true;
            provokeDesignated = false;

            Vector3 loc = parent.DrawPos;
            FleckMaker.ThrowDustPuffThick(loc, parent.Map, 1.5f, new Color(0.84f, 0.87f, 0.90f));
            FleckMaker.ThrowAirPuffUp(loc, parent.Map);

            int windowHours = Mathf.CeilToInt(windowTicks / (float)AsfrSolidificationRules.TicksPerHour);
            string actorLabel = actor != null ? actor.LabelShort : parent.LabelShort;
            Messages.Message(
                MindExpansionText.T("MEASFR_Flora_Provoked_Message", actorLabel, windowHours),
                parent,
                MessageTypeDefOf.NeutralEvent,
                false);
            return true;
        }

        public override void PostDraw()
        {
            base.PostDraw();
            if (parent == null || !parent.Spawned || parent.Map == null)
            {
                return;
            }

            Vector3 center = parent.DrawPos;
            center.y = AltitudeLayer.MoteOverhead.AltitudeFor();

            if (IsArmed)
            {
                SimpleColor markerColor = provokeDesignated ? SimpleColor.Yellow : SimpleColor.Red;
                GenDraw.DrawCircleOutline(center, 0.36f, markerColor);
            }
            else if (IsSafeToHarvestNow)
            {
                GenDraw.DrawCircleOutline(center, 0.34f, SimpleColor.Green);
            }
        }

        public override void PostDrawExtraSelectionOverlays()
        {
            base.PostDrawExtraSelectionOverlays();
            if (parent == null || !parent.Spawned || parent.Map == null)
            {
                return;
            }

            Color color = GrowingRingColor;
            if (IsArmed)
            {
                color = ArmedRingColor;
            }
            else if (IsInCooldown)
            {
                color = SafeRingColor;
            }

            GenDraw.DrawRadiusRing(parent.Position, EffectiveRadius, color);
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (Gizmo gizmo in base.CompGetGizmosExtra())
            {
                yield return gizmo;
            }

            if (parent == null || !parent.Spawned || parent.Map == null || !IsArmed)
            {
                yield break;
            }

            yield return new Command_Toggle
            {
                defaultLabel = MindExpansionText.T("MEASFR_Gizmo_Provoke_Label"),
                defaultDesc = MindExpansionText.T("MEASFR_Gizmo_Provoke_Desc"),
                icon = ProvokeIcon,
                isActive = () => provokeDesignated,
                toggleAction = delegate
                {
                    provokeDesignated = !provokeDesignated;
                }
            };
        }

        public override IEnumerable<FloatMenuOption> CompFloatMenuOptions(Pawn selPawn)
        {
            foreach (FloatMenuOption option in base.CompFloatMenuOptions(selPawn))
            {
                yield return option;
            }

            if (selPawn == null
                || !selPawn.IsColonistPlayerControlled
                || parent == null
                || !parent.Spawned
                || parent.Map == null)
            {
                yield break;
            }

            if (IsArmed)
            {
                Job provokeJob = WorkGiver_ProvokePetrifyingFlora.TryCreateJob(selPawn, parent, true);
                if (provokeJob != null)
                {
                    yield return new FloatMenuOption(
                        MindExpansionText.T("MEASFR_Float_ProvokeFlora", parent.LabelShort),
                        delegate
                        {
                            provokeDesignated = true;
                            Job job = WorkGiver_ProvokePetrifyingFlora.TryCreateJob(selPawn, parent, true);
                            if (job != null)
                            {
                                selPawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                            }
                        });
                }
                else
                {
                    yield return new FloatMenuOption(
                        MindExpansionText.T("MEASFR_Float_ProvokeFlora_Blocked", parent.LabelShort),
                        null);
                }

                if (IsMatureForHarvest)
                {
                    yield return new FloatMenuOption(
                        MindExpansionText.T("MEASFR_Float_HarvestArmedBlocked"),
                        null);
                }
            }
            else if (IsMatureForHarvest && IsCoveredByOtherArmedFlora)
            {
                yield return new FloatMenuOption(
                    MindExpansionText.T("MEASFR_Float_HarvestNeighborArmedBlocked"),
                    null);
            }
        }

        public override string CompInspectStringExtra()
        {
            if (parent == null || parent.Map == null)
            {
                return base.CompInspectStringExtra();
            }

            CompProperties_AsfrPetrifyingFlora properties = Props;
            if (properties == null)
            {
                return base.CompInspectStringExtra();
            }

            string matLabel = MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(EffectiveMaterialDefName));
            string matLine = MindExpansionText.T("MEASFR_Flora_Inspect_CellMaterial", matLabel, harvestCount, MaxHarvests);

            Plant plant = parent as Plant;
            if (plant != null && plant.Growth < properties.minGrowth)
            {
                return matLine + "\n" + MindExpansionText.T(
                    "MEASFR_Flora_Inspect_Growing",
                    AsfrSolidificationRules.Percent(properties.minGrowth));
            }

            int now = AsfrSolidificationRules.CurrentTick;
            if (now < nextTriggerTick)
            {
                int hours = Mathf.CeilToInt(
                    (nextTriggerTick - now) / (float)AsfrSolidificationRules.TicksPerHour);
                string baseLine = provokedWindow
                    ? MindExpansionText.T("MEASFR_Flora_Inspect_SafeWindow", hours)
                    : MindExpansionText.T("MEASFR_Flora_Inspect_Cooldown", hours);

                if (IsMatureForHarvest)
                {
                    string harvestNote = IsCoveredByOtherArmedFlora
                        ? MindExpansionText.T("MEASFR_Flora_Inspect_NeighborDanger")
                        : MindExpansionText.T("MEASFR_Flora_Inspect_SafeHarvestReady");
                    return matLine + "\n" + baseLine + "\n" + harvestNote;
                }

                return matLine + "\n" + baseLine;
            }

            string armedLine = matLine + "\n" + MindExpansionText.T("MEASFR_Flora_Inspect_Armed");
            if (provokeDesignated)
            {
                armedLine += "\n" + MindExpansionText.T("MEASFR_Flora_Inspect_ProvokePending");
            }
            else if (IsMatureForHarvest)
            {
                armedLine += "\n" + MindExpansionText.T("MEASFR_Flora_Inspect_ArmedMature");
            }

            return armedLine;
        }

        private void TryTrigger()
        {
            CompProperties_AsfrPetrifyingFlora properties = Props;
            if (properties == null || Find.TickManager == null)
            {
                return;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            if (now < nextTriggerTick)
            {
                return;
            }

            Plant plant = parent as Plant;
            if (plant == null || plant.Growth < properties.minGrowth)
            {
                return;
            }

            List<Pawn> targets = new List<Pawn>();
            foreach (Thing thing in GenRadial.RadialDistinctThingsAround(
                parent.Position,
                parent.Map,
                properties.radius,
                true))
            {
                Pawn pawn = thing as Pawn;
                if (pawn == null || !AsfrAnimalRules.IsSolidificationTarget(pawn))
                {
                    continue;
                }

                Hediff_AsfrSolidification existing;
                if (AsfrApi.TryGet(pawn, out existing))
                {
                    continue;
                }

                targets.Add(pawn);
            }

            if (targets.Count == 0)
            {
                return;
            }

            nextTriggerTick = now + Mathf.Max(1, properties.cooldownTicks);
            provokedWindow = false;
            provokeDesignated = false;
            float min = Mathf.Clamp(properties.minSeverity, AsfrSolidificationRules.InitialSeverity, AsfrSolidificationRules.SealedSeverity);
            float max = Mathf.Clamp(properties.maxSeverity, min, AsfrSolidificationRules.SealedSeverity);

            int affectedCount = 0;
            Pawn firstAffected = null;
            string floraMaterial = EffectiveMaterialDefName;
            int affectedHumans = 0;
            int affectedAnimals = 0;
            HashSet<int> affectedHerdGroups = new HashSet<int>();
            for (int i = 0; i < targets.Count; i++)
            {
                Pawn target = targets[i];
                float severity = Rand.Range(min, max);
                if (AsfrApi.Apply(
                    target,
                    floraMaterial,
                    severity,
                    AsfrSolidificationRules.SourceFloraKey,
                    false))
                {
                    affectedCount++;
                    if (firstAffected == null)
                    {
                        firstAffected = target;
                    }

                    if (AsfrAnimalRules.IsHumanSubject(target))
                    {
                        affectedHumans++;
                    }
                    else if (AsfrAnimalRules.IsAnimalSubject(target))
                    {
                        affectedAnimals++;
                        Lord lord = target.GetLord();
                        if (lord != null && lord.loadID > 0)
                        {
                            affectedHerdGroups.Add(lord.loadID);
                        }
                    }
                }
            }

            if (affectedCount > 0 && parent.Map != null)
            {
                MapComponent_AsfrFlora tracker = parent.Map.GetComponent<MapComponent_AsfrFlora>();
                int neighborFlora = tracker != null
                    ? tracker.CountArmedFloraNear(parent.Position, EffectiveRadius * 2f, parent)
                    : 0;
                lastTriggerTick = now;
                lastTriggeredHumanCount = affectedHumans;
                lastTriggeredAnimalCount = affectedAnimals;
                lastTriggeredHerdGroupCount = affectedHerdGroups.Count;
                lastTriggeredNeighborFloraCount = neighborFlora;
                Log.Message(string.Format(
                    CultureInfo.InvariantCulture,
                    "[ASFR][AnimalFlora] tick={0} map={1} plant={2}:{3} material={4} affectedHumans={5} affectedAnimals={6} herdGroups={7} nearbyArmedFlora={8}",
                    now,
                    parent.Map.uniqueID,
                    parent.LabelShort,
                    parent.thingIDNumber,
                    floraMaterial,
                    affectedHumans,
                    affectedAnimals,
                    affectedHerdGroups.Count,
                    neighborFlora));
                FleckMaker.ThrowDustPuffThick(parent.DrawPos, parent.Map, 1.8f, new Color(0.84f, 0.87f, 0.90f));
                if (firstAffected != null)
                {
                    string message = affectedCount == 1
                        ? MindExpansionText.T("MEASFR_Flora_Triggered_Single", firstAffected.LabelShort)
                        : (affectedAnimals > 0
                            ? MindExpansionText.T("MEASFR_Flora_Triggered_MultiTargets", firstAffected.LabelShort, affectedCount)
                            : MindExpansionText.T("MEASFR_Flora_Triggered_Multi", firstAffected.LabelShort, affectedCount));
                    Messages.Message(message, firstAffected, MessageTypeDefOf.NegativeEvent, false);
                }
            }
        }
    }
}
