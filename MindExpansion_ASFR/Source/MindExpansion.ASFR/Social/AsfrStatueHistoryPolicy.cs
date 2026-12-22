using System;
using System.Collections.Generic;
using System.Text;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Small protected history for real provenance and custody events. Ordinary observation
    /// still uses the original 24-entry ObjectiveHistory and its original event producers.
    /// </summary>
    public static class AsfrStatueMilestoneRules
    {
        public const int MaxMilestoneEntries = 8;
        public const int MaxInspectLines = 4;

        public const string EventMaterialized = "MEASFR_StatueEvt_Materialized";
        public const string EventMountedOnStand = "MEASFR_StatueEvt_MountedOnStand";
        public const string EventObserved = "MEASFR_StatueEvt_Observed";
        public const string EventAdmired = "MEASFR_StatueEvt_Admired";
        public const string EventWiped = "MEASFR_StatueEvt_Wiped";
        public const string EventTouched = "MEASFR_StatueEvt_Touched";
        public const string EventHeardTell = "MEASFR_StatueEvt_HeardTell";
        public const string EventCarried = "MEASFR_StatueEvt_Carried";
        public const string EventGearReleased = "MEASFR_StatueEvt_GearReleased";
        public const string EventRecoveryCustody = "MEASFR_StatueEvt_RecoveryCustody";
        public const string EventReturnedFromCustody = "MEASFR_StatueEvt_ReturnedFromCustody";
        public const string EventOffMapDepart = "MEASFR_StatueEvt_OffMapDepart";
        public const string EventOffMapReturn = "MEASFR_StatueEvt_OffMapReturn";

        /// <summary>
        /// Only events already emitted at real success points are mirrored. A rare flow event
        /// or the first materialization cannot be washed out by ordinary room observations.
        /// </summary>
        public static bool IsPreservedMilestone(string eventKey)
        {
            return eventKey == EventMaterialized
                || eventKey == EventRecoveryCustody
                || eventKey == EventReturnedFromCustody
                || eventKey == EventOffMapDepart
                || eventKey == EventOffMapReturn;
        }

        /// <summary>Known game-event keys that have a deliberately authored player-facing line.</summary>
        public static bool IsKnownInspectEvent(string eventKey)
        {
            return IsPreservedMilestone(eventKey)
                || eventKey == EventMountedOnStand
                || eventKey == EventObserved
                || eventKey == EventAdmired
                || eventKey == EventWiped
                || eventKey == EventTouched
                || eventKey == EventHeardTell
                || eventKey == EventCarried
                || eventKey == EventGearReleased;
        }

        public static void AppendPreserved(
            ref List<AsfrStatueHistoryEntry> milestoneHistory,
            AsfrStatueHistoryEntry source,
            int maxEntries)
        {
            if (source == null || maxEntries <= 0 || !IsPreservedMilestone(source.eventKey))
            {
                return;
            }

            if (milestoneHistory == null)
            {
                milestoneHistory = new List<AsfrStatueHistoryEntry>();
            }

            if (source.eventKey == EventMaterialized)
            {
                for (int i = 0; i < milestoneHistory.Count; i++)
                {
                    if (milestoneHistory[i] != null && milestoneHistory[i].eventKey == EventMaterialized)
                    {
                        return;
                    }
                }
            }

            milestoneHistory.Add(Clone(source));
            TrimPreservingOrigin(milestoneHistory, maxEntries);
        }

        /// <summary>
        /// Old saves have no new field, so the list stays empty. Never infer milestones from
        /// ObjectiveHistory, actor labels or timestamps; only sanitize entries actually saved.
        /// </summary>
        public static void NormalizeAfterLoad(ref List<AsfrStatueHistoryEntry> milestoneHistory, int maxEntries)
        {
            if (milestoneHistory == null)
            {
                milestoneHistory = new List<AsfrStatueHistoryEntry>();
                return;
            }

            List<AsfrStatueHistoryEntry> clean = new List<AsfrStatueHistoryEntry>();
            bool hasOrigin = false;
            for (int i = 0; i < milestoneHistory.Count; i++)
            {
                AsfrStatueHistoryEntry entry = milestoneHistory[i];
                if (entry == null || !IsPreservedMilestone(entry.eventKey))
                {
                    continue;
                }

                if (entry.eventKey == EventMaterialized)
                {
                    if (hasOrigin)
                    {
                        continue;
                    }

                    hasOrigin = true;
                }

                clean.Add(entry);
                TrimPreservingOrigin(clean, maxEntries);
            }

            milestoneHistory = clean;
        }

        /// <summary>
        /// Choose a few lines for the existing inspect entries, without writing anything back.
        /// The protected list keeps provenance and real custody flows first. If lines remain,
        /// fill them with the newest distinct ordinary facts from the retained recent list.
        /// An old save without a protected list falls back to that recent list only.
        /// </summary>
        public static List<AsfrStatueHistoryEntry> SelectInspectionEntries(
            IReadOnlyList<AsfrStatueHistoryEntry> milestones,
            IReadOnlyList<AsfrStatueHistoryEntry> recent,
            int maxLines)
        {
            List<AsfrStatueHistoryEntry> selected = new List<AsfrStatueHistoryEntry>();
            if (maxLines <= 0)
            {
                return selected;
            }

            if (milestones == null)
            {
                return SelectFromRecent(recent, maxLines);
            }

            List<AsfrStatueHistoryEntry> protectedEntries = new List<AsfrStatueHistoryEntry>();
            HashSet<string> protectedKinds = new HashSet<string>();
            AsfrStatueHistoryEntry origin = null;
            bool hasOrigin = false;
            for (int i = 0; i < milestones.Count; i++)
            {
                AsfrStatueHistoryEntry entry = milestones[i];
                if (entry == null || !IsPreservedMilestone(entry.eventKey))
                {
                    continue;
                }

                if (entry.eventKey == EventMaterialized)
                {
                    if (hasOrigin)
                    {
                        continue;
                    }

                    hasOrigin = true;
                    origin = entry;
                }

                protectedEntries.Add(entry);
                protectedKinds.Add(entry.eventKey);
            }

            if (protectedEntries.Count == 0)
            {
                return SelectFromRecent(recent, maxLines);
            }

            List<AsfrStatueHistoryEntry> chosen = new List<AsfrStatueHistoryEntry>();
            if (protectedEntries.Count <= maxLines)
            {
                for (int i = 0; i < protectedEntries.Count; i++)
                {
                    chosen.Add(protectedEntries[i]);
                }
            }
            else
            {
                // Capacity is short: keep provenance plus the newest real flows. Repeated
                // round trips remain distinct entries; they are never collapsed by type.
                List<AsfrStatueHistoryEntry> newest = new List<AsfrStatueHistoryEntry>();
                int roomForRecent = maxLines;
                if (origin != null)
                {
                    chosen.Add(origin);
                    roomForRecent--;
                }

                for (int i = protectedEntries.Count - 1; i >= 0 && newest.Count < roomForRecent; i--)
                {
                    AsfrStatueHistoryEntry entry = protectedEntries[i];
                    if (ReferenceEquals(entry, origin))
                    {
                        continue;
                    }

                    newest.Add(entry);
                }

                for (int i = newest.Count - 1; i >= 0; i--)
                {
                    chosen.Add(newest[i]);
                }
            }

            int remaining = maxLines - chosen.Count;
            if (remaining > 0 && recent != null)
            {
                // Fill spare rows newest-first with distinct ordinary facts. A kind that
                // already belongs to the protected table is never taken from recent again,
                // so the same event (or the same protected kind) cannot occupy two rows.
                List<AsfrStatueHistoryEntry> ordinaryNewestFirst = new List<AsfrStatueHistoryEntry>();
                HashSet<string> shownKinds = new HashSet<string>();
                for (int i = recent.Count - 1; i >= 0 && ordinaryNewestFirst.Count < remaining; i--)
                {
                    AsfrStatueHistoryEntry entry = recent[i];
                    if (entry == null
                        || !IsKnownInspectEvent(entry.eventKey)
                        || protectedKinds.Contains(entry.eventKey)
                        || !shownKinds.Add(entry.eventKey))
                    {
                        continue;
                    }

                    ordinaryNewestFirst.Add(entry);
                }

                for (int i = ordinaryNewestFirst.Count - 1; i >= 0; i--)
                {
                    chosen.Add(ordinaryNewestFirst[i]);
                }
            }

            // Oldest to newest for the player. The stable sort keeps same-tick write order
            // inside each source list; on a cross-list tie protected rows come first.
            StableSortByTick(chosen);
            return chosen;
        }

        private static List<AsfrStatueHistoryEntry> SelectFromRecent(
            IReadOnlyList<AsfrStatueHistoryEntry> recent,
            int maxLines)
        {
            List<AsfrStatueHistoryEntry> newestFirst = new List<AsfrStatueHistoryEntry>();
            if (recent != null && maxLines > 0)
            {
                HashSet<string> shownKinds = new HashSet<string>();
                for (int i = recent.Count - 1; i >= 0 && newestFirst.Count < maxLines; i--)
                {
                    AsfrStatueHistoryEntry entry = recent[i];
                    if (entry == null
                        || !IsKnownInspectEvent(entry.eventKey)
                        || !shownKinds.Add(entry.eventKey))
                    {
                        continue;
                    }

                    newestFirst.Add(entry);
                }
            }

            newestFirst.Reverse();
            StableSortByTick(newestFirst);
            return newestFirst;
        }

        private static void StableSortByTick(List<AsfrStatueHistoryEntry> entries)
        {
            for (int i = 1; i < entries.Count; i++)
            {
                AsfrStatueHistoryEntry current = entries[i];
                int j = i - 1;
                while (j >= 0 && entries[j].tick > current.tick)
                {
                    entries[j + 1] = entries[j];
                    j--;
                }

                entries[j + 1] = current;
            }
        }

        private static void TrimPreservingOrigin(List<AsfrStatueHistoryEntry> list, int maxEntries)
        {
            if (maxEntries < 0)
            {
                maxEntries = 0;
            }

            while (list.Count > maxEntries)
            {
                int removeIndex = -1;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] == null || list[i].eventKey != EventMaterialized)
                    {
                        removeIndex = i;
                        break;
                    }
                }

                if (removeIndex < 0)
                {
                    removeIndex = 0;
                }

                list.RemoveAt(removeIndex);
            }
        }

        private static AsfrStatueHistoryEntry Clone(AsfrStatueHistoryEntry source)
        {
            return new AsfrStatueHistoryEntry
            {
                tick = source.tick,
                eventKey = source.eventKey ?? string.Empty,
                actorLabel = source.actorLabel ?? string.Empty,
                locationLabel = source.locationLabel ?? string.Empty,
                detail = source.detail ?? string.Empty
            };
        }
    }

    public static class AsfrStatueHistoryInspect
    {
        public static void Append(
            StringBuilder sb,
            IReadOnlyList<AsfrStatueHistoryEntry> milestones,
            IReadOnlyList<AsfrStatueHistoryEntry> recent)
        {
            if (sb == null)
            {
                return;
            }

            List<AsfrStatueHistoryEntry> selected =
                AsfrStatueMilestoneRules.SelectInspectionEntries(
                    milestones,
                    recent,
                    AsfrStatueMilestoneRules.MaxInspectLines);
            if (selected.Count == 0)
            {
                return;
            }

            if (sb.Length > 0)
            {
                sb.AppendLine();
            }

            sb.Append(MindExpansionText.T("MEASFR_Statue_History_Header"));
            for (int i = 0; i < selected.Count; i++)
            {
                sb.AppendLine();
                sb.Append("  - ");
                sb.Append(MindExpansionText.T(selected[i].eventKey));
            }
        }
    }
}
