using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MindExpansion.ASFR;
using Verse;

internal static class Program
{
    private static int passed;
    private static int failed;
    private static readonly List<string> failures = new List<string>();

    private static void Check(string name, bool condition, string detail = "")
    {
        if (condition)
        {
            passed++;
            Console.WriteLine("[PASS] " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail));
        }
        else
        {
            failed++;
            failures.Add(name);
            Console.WriteLine("[FAIL] " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail));
        }
    }

    private static bool Near(float a, float b)
    {
        return Math.Abs(a - b) <= 0.0001f;
    }

    private static Pawn MakePawn(int id)
    {
        Pawn pawn = (Pawn)RuntimeHelpers.GetUninitializedObject(typeof(Pawn));
        pawn.thingIDNumber = id;
        return pawn;
    }

    private static Comp_AsfrSocialExperience MakeComp(List<AsfrSocialImpression> list)
    {
        Comp_AsfrSocialExperience comp =
            (Comp_AsfrSocialExperience)RuntimeHelpers.GetUninitializedObject(typeof(Comp_AsfrSocialExperience));
        FieldInfo field = typeof(Comp_AsfrSocialExperience).GetField(
            "impressions",
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (field == null)
        {
            throw new MissingFieldException("Comp_AsfrSocialExperience.impressions");
        }

        field.SetValue(comp, list);
        return comp;
    }

    private static float GetWeight(Comp_AsfrSocialExperience comp, Pawn original, int now)
    {
        MethodInfo method = typeof(Comp_AsfrSocialExperience).GetMethod(
            "GetAdmireWeightForOriginal",
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (method == null)
        {
            throw new MissingMethodException("Comp_AsfrSocialExperience.GetAdmireWeightForOriginal");
        }

        return (float)method.Invoke(comp, new object[] { original, now });
    }

    private static AsfrSocialImpression Impression(
        Pawn other,
        string label,
        AsfrSocialAttitude attitude,
        float factor,
        int last,
        int expires,
        AsfrImpressionRole role = AsfrImpressionRole.Speaker)
    {
        return new AsfrSocialImpression
        {
            otherPawn = other,
            otherLabel = label,
            role = role,
            attitude = attitude,
            chitchatWeightFactor = factor,
            lastEventTick = last,
            expiresTick = expires,
            reasonKey = "host-check",
            roomRoleDefName = "DiningRoom"
        };
    }

    private static string Snapshot(List<AsfrSocialImpression> list)
    {
        string s = "count=" + list.Count.ToString(CultureInfo.InvariantCulture);
        for (int i = 0; i < list.Count; i++)
        {
            AsfrSocialImpression imp = list[i];
            s += "|" + (imp == null
                ? "null"
                : (imp.otherPawn != null ? imp.otherPawn.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "null")
                    + "," + (imp.otherLabel ?? string.Empty)
                    + "," + imp.role
                    + "," + imp.attitude
                    + "," + imp.chitchatWeightFactor.ToString("R", CultureInfo.InvariantCulture)
                    + "," + imp.lastEventTick.ToString(CultureInfo.InvariantCulture)
                    + "," + imp.expiresTick.ToString(CultureInfo.InvariantCulture)
                    + "," + (imp.reasonKey ?? string.Empty)
                    + "," + (imp.roomRoleDefName ?? string.Empty));
        }

        return s;
    }

    private static int Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        const int now = 1000;
        Pawn target = MakePawn(101);
        Pawn other = MakePawn(202);

        Type rules = typeof(Comp_AsfrSocialExperience).Assembly.GetType(
            "MindExpansion.ASFR.AsfrAdmirePreferenceRules",
            false);
        Check("rules_type_present", rules != null);
        if (rules == null)
        {
            return 1;
        }

        float neutral = (float)rules.GetField("NeutralWeight", BindingFlags.Static | BindingFlags.NonPublic)
            .GetValue(null);
        float positive = (float)rules.GetField("PositiveWeight", BindingFlags.Static | BindingFlags.NonPublic)
            .GetValue(null);
        float negative = (float)rules.GetField("NegativeWeight", BindingFlags.Static | BindingFlags.NonPublic)
            .GetValue(null);
        Check("central_constants_1_1_25_0_8",
            Near(neutral, 1.00f) && Near(positive, 1.25f) && Near(negative, 0.80f),
            "neutral=" + neutral + " positive=" + positive + " negative=" + negative);

        MethodInfo weightForAttitude = rules.GetMethod(
            "WeightForAttitude",
            BindingFlags.Static | BindingFlags.NonPublic);
        Check("attitude_reassured_positive",
            Near((float)weightForAttitude.Invoke(null, new object[] { AsfrSocialAttitude.Reassured }), 1.25f));
        Check("attitude_embarrassed_negative",
            Near((float)weightForAttitude.Invoke(null, new object[] { AsfrSocialAttitude.Embarrassed }), 0.80f));
        Check("attitude_neutral_one",
            Near((float)weightForAttitude.Invoke(null, new object[] { AsfrSocialAttitude.Neutral }), 1.00f));

        {
            var list = new List<AsfrSocialImpression>();
            Comp_AsfrSocialExperience comp = MakeComp(list);
            Check("no_impressions_neutral", Near(GetWeight(comp, target, now), 1.00f));
            Check("null_original_neutral", Near(GetWeight(comp, null, now), 1.00f));
        }

        {
            var list = new List<AsfrSocialImpression>
            {
                Impression(target, "T", AsfrSocialAttitude.Reassured, 1.60f, now - 5, now + 100)
            };
            Comp_AsfrSocialExperience comp = MakeComp(list);
            string before = Snapshot(list);
            Check("active_positive_target_1_25", Near(GetWeight(comp, target, now), 1.25f));
            for (int i = 0; i < 100; i++)
            {
                GetWeight(comp, target, now);
            }
            Check("active_positive_read_only", before == Snapshot(list), Snapshot(list));
        }

        {
            var list = new List<AsfrSocialImpression>
            {
                Impression(target, "T", AsfrSocialAttitude.Embarrassed, 0.35f, now - 5, now + 100)
            };
            Comp_AsfrSocialExperience comp = MakeComp(list);
            string before = Snapshot(list);
            Check("active_negative_target_0_8", Near(GetWeight(comp, target, now), 0.80f));
            Check("active_negative_read_only", before == Snapshot(list));
        }

        {
            var list = new List<AsfrSocialImpression>
            {
                Impression(target, "T", AsfrSocialAttitude.Neutral, 1.00f, now - 5, now + 100)
            };
            Comp_AsfrSocialExperience comp = MakeComp(list);
            Check("active_neutral_target_1", Near(GetWeight(comp, target, now), 1.00f));
        }

        {
            var list = new List<AsfrSocialImpression>
            {
                Impression(target, "T", AsfrSocialAttitude.Reassured, 1.60f, now - 50, now - 1)
            };
            Comp_AsfrSocialExperience comp = MakeComp(list);
            string before = Snapshot(list);
            Check("expired_positive_1", Near(GetWeight(comp, target, now), 1.00f));
            Check("expired_positive_not_pruned", before == Snapshot(list), Snapshot(list));
        }

        {
            var list = new List<AsfrSocialImpression>
            {
                Impression(target, "T", AsfrSocialAttitude.Reassured, 1.60f, now - 50, now)
            };
            Comp_AsfrSocialExperience comp = MakeComp(list);
            Check("expiry_equal_now_inactive_1", Near(GetWeight(comp, target, now), 1.00f));
        }

        {
            var list = new List<AsfrSocialImpression>
            {
                Impression(other, "T", AsfrSocialAttitude.Reassured, 1.60f, now - 1, now + 100)
            };
            Comp_AsfrSocialExperience comp = MakeComp(list);
            Check("unrelated_positive_third_does_not_leak_1", Near(GetWeight(comp, target, now), 1.00f));
            list[0].attitude = AsfrSocialAttitude.Embarrassed;
            Check("unrelated_negative_third_does_not_leak_1", Near(GetWeight(comp, target, now), 1.00f));
        }

        {
            var list = new List<AsfrSocialImpression>
            {
                Impression(null, "T", AsfrSocialAttitude.Reassured, 1.60f, now - 1, now + 100)
            };
            Comp_AsfrSocialExperience comp = MakeComp(list);
            Check("anonymous_same_label_does_not_attribute_1", Near(GetWeight(comp, target, now), 1.00f));
        }

        {
            var list = new List<AsfrSocialImpression>
            {
                Impression(target, "T", AsfrSocialAttitude.Reassured, 0f, now - 1, now + 100),
                Impression(other, "O", AsfrSocialAttitude.Embarrassed, 0.35f, now - 1, now + 100)
            };
            Comp_AsfrSocialExperience comp = MakeComp(list);
            Check("chitchat_zero_block_positive_still_1_25",
                Near(GetWeight(comp, target, now), 1.25f));
            list[0].attitude = AsfrSocialAttitude.Embarrassed;
            Check("chitchat_zero_block_negative_still_0_8",
                Near(GetWeight(comp, target, now), 0.80f));
        }

        {
            var list = new List<AsfrSocialImpression>
            {
                Impression(target, "T", AsfrSocialAttitude.Reassured, 1.60f, now - 20, now + 100),
                Impression(target, "T", AsfrSocialAttitude.Embarrassed, 0.35f, now - 10, now + 100,
                    AsfrImpressionRole.Contact)
            };
            Comp_AsfrSocialExperience comp = MakeComp(list);
            string before = Snapshot(list);
            AsfrSocialImpression selected = Comp_AsfrSocialExperience.SelectStrongestActiveImpressionFromList(
                list,
                target,
                now,
                false);
            Check("strongest_existing_rule_selects_negative_0_35",
                selected != null && selected.attitude == AsfrSocialAttitude.Embarrassed);
            Check("strongest_existing_rule_drives_weight_0_8",
                Near(GetWeight(comp, target, now), 0.80f) && before == Snapshot(list));
        }

        RunR4Checks();

        Console.WriteLine("=== B3 host logic check summary: passed=" + passed
            + " failed=" + failed + " ===");
        if (failed > 0)
        {
            Console.WriteLine("FAILED: " + string.Join(",", failures));
            return 1;
        }

        return 0;
    }

    private static void RunR4Checks()
    {
        EnsureOfflineTickSource();
        Console.WriteLine("[R4] 37-A observer gate");
        int observationMismatches = 0;
        for (int mask = 0; mask < 8; mask++)
        {
            bool canBeAwake = (mask & 1) != 0;
            bool actuallyAwake = (mask & 2) != 0;
            bool sight = (mask & 4) != 0;
            bool expected = canBeAwake && actuallyAwake && sight;
            if (AsfrAdmireRules.CanObserveVisually(canBeAwake, actuallyAwake, sight) != expected)
            {
                observationMismatches++;
            }
        }
        Check("r4_observation_gate_truth_table_8", observationMismatches == 0,
            "cases=8 mismatches=" + observationMismatches);

        int admireMismatches = 0;
        for (int mask = 0; mask < 256; mask++)
        {
            bool adult = (mask & 1) != 0;
            bool alive = (mask & 2) != 0;
            bool downed = (mask & 4) != 0;
            bool mental = (mask & 8) != 0;
            bool canBeAwake = (mask & 16) != 0;
            bool actuallyAwake = (mask & 32) != 0;
            bool sight = (mask & 64) != 0;
            bool moving = (mask & 128) != 0;
            bool expected = adult && alive && !downed && !mental && canBeAwake
                && actuallyAwake && sight && moving;
            bool actual = AsfrAdmireRules.CanActivelyAdmire(
                adult, alive, downed, mental, canBeAwake, actuallyAwake, sight, moving);
            if (actual != expected)
            {
                admireMismatches++;
            }
        }
        Check("r4_admire_gate_truth_table_256", admireMismatches == 0,
            "cases=256 mismatches=" + admireMismatches);
        Check("r4_blind_awake_rejected_for_admire_only",
            !AsfrAdmireRules.CanActivelyAdmire(true, true, false, false, true, true, false, true)
            && !AsfrAdmireRules.CanObserveVisually(true, true, false));
        Check("r4_can_be_awake_is_not_actually_awake",
            AsfrAdmireRules.CanObserveVisually(true, false, true) == false
            && AsfrAdmireRules.CanObserveVisually(true, true, true));
        Check("r4_downed_or_moving_incapable_admirer_rejected",
            !AsfrAdmireRules.CanActivelyAdmire(true, true, true, false, true, true, true, true)
            && !AsfrAdmireRules.CanActivelyAdmire(true, true, false, false, true, true, true, false)
            && AsfrAdmireRules.CanActivelyAdmire(true, true, false, false, true, true, true, true));

        string dataRoot = Path.Combine(Environment.CurrentDirectory, "MindExpansion_ASFR");
        string joyPath = Path.Combine(dataRoot, "Defs", "Joy", "Asfr_JoyGivers.xml");
        bool joyXmlOk = false;
        string joyDetail = "missing";
        if (File.Exists(joyPath))
        {
            XDocument joyDoc = XDocument.Load(joyPath);
            XElement joyDef = joyDoc.Descendants("JoyGiverDef")
                .FirstOrDefault(e => (string)e.Element("defName") == "MEASFR_AdmireDisplayStatue");
            string[] required = joyDef != null
                ? joyDef.Descendants("requiredCapacities").Elements("li").Select(e => (string)e).ToArray()
                : new string[0];
            joyXmlOk = joyDef != null
                && joyDef.Element("jobDef") != null
                && (string)joyDef.Element("jobDef") == "MEASFR_AdmireSealedPawn"
                && required.Length == 1
                && required[0] == "Sight";
            joyDetail = "required=" + string.Join(",", required);
        }
        Check("r4_joygiver_declares_vanilla_sight_capacity", joyXmlOk, joyDetail);

        Console.WriteLine("[R4] 37-A silent viewing uses real PendingExperience state");
        Thing_AsfrLivingStatue pendingStatue = MakeOfflineStatue();
        AsfrStatuePendingExperienceSummary pending = pendingStatue.PendingExperience;
        string pendingBefore = SnapshotPending(pending);
        bool admireAccepted = pending.Record(
            AsfrStatueInteractionKind.Admire,
            501,
            "Watcher",
            "DiningRoom",
            null,
            1000);
        string pendingAfterAdmire = SnapshotPending(pending);
        bool displayAccepted = pending.Record(
            AsfrStatueInteractionKind.PublicDisplay,
            502,
            "Watcher",
            "DiningRoom",
            null,
            1060);
        string pendingAfterDisplay = SnapshotPending(pending);
        Check("r4_silent_admire_actual_summary_delta_zero",
            !admireAccepted && pendingAfterAdmire == pendingBefore,
            pendingBefore + " -> " + pendingAfterAdmire);
        Check("r4_silent_public_display_actual_summary_delta_zero",
            !displayAccepted && pendingAfterDisplay == pendingBefore,
            pendingBefore + " -> " + pendingAfterDisplay);
        bool touchAccepted = pending.Record(
            AsfrStatueInteractionKind.Touch,
            501,
            "Watcher",
            "DiningRoom",
            null,
            1120);
        string pendingAfterTouch = SnapshotPending(pending);
        Check("r4_real_touch_still_records_positive_delta",
            touchAccepted
            && pending.TotalCount == 1
            && pending.TotalIntensity > 0f
            && pending.PerceivedKindMask == (1 << (int)AsfrStatueInteractionKind.Touch)
            && pendingAfterTouch != pendingBefore,
            pendingAfterTouch);
        Check("r4_subjective_kind_mask_excludes_only_silent_looking",
            !AsfrStatuePendingExperienceSummary.IsSubjectiveKind(AsfrStatueInteractionKind.Admire)
            && !AsfrStatuePendingExperienceSummary.IsSubjectiveKind(AsfrStatueInteractionKind.PublicDisplay)
            && AsfrStatuePendingExperienceSummary.IsSubjectiveKind(AsfrStatueInteractionKind.Touch)
            && AsfrStatuePendingExperienceSummary.IsSubjectiveKind(AsfrStatueInteractionKind.Wipe)
            && AsfrStatuePendingExperienceSummary.IsSubjectiveKind(AsfrStatueInteractionKind.Carry)
            && AsfrStatuePendingExperienceSummary.IsSubjectiveKind(AsfrStatueInteractionKind.Whisper));

        Console.WriteLine("[R4] 37-B dwell tracker");
        const string uid = "MEASFR-ST-test-A";
        {
            int mismatches = 0;
            for (int mask = 0; mask < 8; mask++)
            {
                bool canBeAwake = (mask & 1) != 0;
                bool actuallyAwake = (mask & 2) != 0;
                bool sight = (mask & 4) != 0;
                if (AsfrDwellObserverRules.CanObserveWith(canBeAwake, actuallyAwake, sight)
                    != (canBeAwake && actuallyAwake && sight))
                {
                    mismatches++;
                }
            }
            Check("r4_dwell_observer_requires_sight_and_actual_wakefulness", mismatches == 0,
                "cases=8 mismatches=" + mismatches);
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            var before = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var second = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var third = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            Check("r4_dwell_requires_three_ready_samples",
                before.Count == 0 && second.Count == 0 && third.Count == 1 && third[0] == 10,
                "before=" + before.Count + " second=" + second.Count + " third=" + third.Count);
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            int emitted = 0;
            for (int i = 0; i < 33; i++)
            {
                emitted += tracker.RecordSample(uid, new[] { 10 }, new[] { 10 }).Count;
            }
            AsfrDwellVisitState state = FindVisit(tracker, 10);
            Check("r4_continuous_33_samples_record_only_once",
                emitted == 1 && tracker.ActiveCount == 1 && state != null
                && state.recordedInCurrentVisit && state.validSamples == 3,
                "emitted=" + emitted + " active=" + tracker.ActiveCount);
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            for (int i = 0; i < 3; i++)
            {
                tracker.RecordSample(uid, new[] { 101, 202 }, new[] { 101, 202 });
            }
            Check("r4_two_visitors_each_record_once",
                tracker.ActiveCount == 2
                && FindVisit(tracker, 101).recordedInCurrentVisit
                && FindVisit(tracker, 202).recordedInCurrentVisit);
            var later = tracker.RecordSample(uid, new[] { 101, 202, 303 }, new[] { 101, 202, 303 });
            var second = tracker.RecordSample(uid, new[] { 101, 202, 303 }, new[] { 101, 202, 303 });
            var third = tracker.RecordSample(uid, new[] { 101, 202, 303 }, new[] { 101, 202, 303 });
            Check("r4_distinct_ids_keep_independent_segments_despite_shared_names",
                later.Count == 0 && second.Count == 0 && third.Count == 1 && third[0] == 303
                && tracker.ActiveCount == 3,
                "newRecordIds=" + string.Join(",", third));
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            var s1 = tracker.RecordSample(uid, new[] { 1, 2 }, new[] { 1 });
            var s2 = tracker.RecordSample(uid, new[] { 1, 2 }, new[] { 1, 2 });
            Check("r4_staggered_two_people_keep_independent_streaks",
                s1.Count == 0 && s2.Count == 0
                && FindVisit(tracker, 1).validSamples == 2
                && !FindVisit(tracker, 1).recordedInCurrentVisit
                && FindVisit(tracker, 2).validSamples == 1
                && !FindVisit(tracker, 2).recordedInCurrentVisit,
                "one=" + FindVisit(tracker, 1).validSamples + " two=" + FindVisit(tracker, 2).validSamples);
            var s3 = tracker.RecordSample(uid, new[] { 1, 2 }, new[] { 1, 2 });
            var s4 = tracker.RecordSample(uid, new[] { 1, 2 }, new[] { 1 });
            Check("r4_staggered_people_reach_threshold_on_own_streak_and_unready_only_resets_peer",
                s3.SequenceEqual(new[] { 1 }) && s4.Count == 0
                && FindVisit(tracker, 1).recordedInCurrentVisit
                && FindVisit(tracker, 2).validSamples == 0
                && !FindVisit(tracker, 2).recordedInCurrentVisit);
            var s5 = tracker.RecordSample(uid, new[] { 1, 2 }, new[] { 1, 2 });
            var s6 = tracker.RecordSample(uid, new[] { 1, 2 }, new[] { 1, 2 });
            var s7 = tracker.RecordSample(uid, new[] { 1, 2 }, new[] { 1, 2 });
            Check("r4_peer_restarts_and_records_once_while_input_remaining_unchanged",
                s5.Count == 0 && s6.Count == 0 && s7.SequenceEqual(new[] { 2 })
                && FindVisit(tracker, 1).recordedInCurrentVisit);
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var interrupted = tracker.RecordSample(uid, new[] { 10 }, new int[0]);
            var restarted = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            Check("r4_prethreshold_interruption_resets_progress",
                interrupted.Count == 0 && restarted.Count == 0
                && FindVisit(tracker, 10).validSamples == 1
                && !FindVisit(tracker, 10).recordedInCurrentVisit);
            tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var finishes = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            Check("r4_restarted_streak_records_only_after_three_fresh_samples",
                finishes.SequenceEqual(new[] { 10 }));
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            for (int i = 0; i < 3; i++)
            {
                tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            }
            int emitted = 0;
            for (int i = 0; i < 8; i++)
            {
                emitted += tracker.RecordSample(uid, new[] { 10 }, new int[0]).Count;
                emitted += tracker.RecordSample(uid, new[] { 10 }, new[] { 10 }).Count;
            }
            AsfrDwellVisitState state = FindVisit(tracker, 10);
            Check("r4_postrecord_turn_work_sleep_or_blink_within_domain_do_not_refresh",
                emitted == 0 && tracker.ActiveCount == 1 && state.recordedInCurrentVisit);
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            for (int i = 0; i < 3; i++)
            {
                tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            }
            var left = tracker.RecordSample(uid, new int[0], new int[0]);
            var returned1 = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var returned2 = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var returned3 = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            Check("r4_actual_leave_then_return_records_again_after_three_samples",
                left.Count == 0 && returned1.Count == 0 && returned2.Count == 0
                && returned3.SequenceEqual(new[] { 10 }) && tracker.ActiveCount == 1,
                "returned3=" + string.Join(",", returned3));
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var swapped = tracker.RecordSample("MEASFR-ST-test-B", new[] { 10 }, new[] { 10 });
            Check("r4_exhibit_swap_clears_old_progress_and_identity",
                swapped.Count == 0 && tracker.ExhibitUid == "MEASFR-ST-test-B"
                && FindVisit(tracker, 10).validSamples == 1
                && !FindVisit(tracker, 10).recordedInCurrentVisit);
            var second = tracker.RecordSample("MEASFR-ST-test-B", new[] { 10 }, new[] { 10 });
            var third = tracker.RecordSample("MEASFR-ST-test-B", new[] { 10 }, new[] { 10 });
            Check("r4_new_exhibit_records_its_own_three_sample_visit",
                second.Count == 0 && third.SequenceEqual(new[] { 10 }));
            tracker.RecordSample(null, new int[0], new int[0]);
            Check("r4_missing_exhibit_clears_all_dwell_state",
                tracker.ActiveCount == 0 && tracker.ExhibitUid == string.Empty);
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            bool credited = tracker.MarkExplicitVisitRecorded(uid, 10);
            int emitted = 0;
            for (int i = 0; i < 6; i++)
            {
                emitted += tracker.RecordSample(uid, new[] { 10 }, new[] { 10 }).Count;
            }
            Check("r4_explicit_admire_occupies_same_visit_and_passive_sampler_stays_silent",
                credited && emitted == 0 && FindVisit(tracker, 10).recordedInCurrentVisit);
            Check("r4_second_explicit_credit_in_same_visit_is_not_new",
                tracker.MarkExplicitVisitRecorded(uid, 10) == false);
            tracker.RecordSample(uid, new int[0], new int[0]);
            var r1 = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var r2 = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var r3 = tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            Check("r4_after_explicit_admire_real_leave_revisit_can_earn_dwell_record",
                r1.Count == 0 && r2.Count == 0 && r3.SequenceEqual(new[] { 10 }));
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            int[] ids = Enumerable.Range(1, 80).ToArray();
            tracker.RecordSample(uid, ids, ids);
            Check("r4_active_dwell_state_is_bounded_at_64",
                tracker.ActiveCount == 64, "active=" + tracker.ActiveCount);
            tracker.RecordSample(uid, new[] { 1 }, new[] { 1 });
            Check("r4_absent_passersby_are_forgotten_not_kept_forever",
                tracker.ActiveCount == 1 && FindVisit(tracker, 1) != null);
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            AsfrDwellVisitTracker cold = CloneForColdLoad(tracker);
            AsfrDwellVisitState coldState = FindVisit(cold, 10);
            Check("r4_midway_cold_load_preserves_exhibit_visitor_and_two_samples",
                cold.ExhibitUid == uid && cold.ActiveCount == 1 && coldState != null
                && coldState.visitorThingId == 10 && coldState.validSamples == 2
                && !coldState.recordedInCurrentVisit);
            var beforeThird = cold.RecordSample(uid, new[] { 10 }, new[] { 10 });
            Check("r4_midway_cold_load_third_sample_records_once_not_restart",
                beforeThird.SequenceEqual(new[] { 10 }));
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            for (int i = 0; i < 3; i++)
            {
                tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            }
            AsfrDwellVisitTracker cold = CloneForColdLoad(tracker);
            int emitted = 0;
            for (int i = 0; i < 12; i++)
            {
                emitted += cold.RecordSample(uid, new[] { 10 }, new[] { 10 }).Count;
                emitted += cold.RecordSample(uid, new[] { 10 }, new int[0]).Count;
            }
            AsfrDwellVisitState coldState = FindVisit(cold, 10);
            Check("r4_recorded_cold_load_does_not_reset_or_double_credit",
                emitted == 0 && cold.ActiveCount == 1 && coldState != null
                && coldState.recordedInCurrentVisit && coldState.validSamples == 3);
            Check("r4_recorded_cold_load_explicit_credit_is_still_idempotent",
                cold.MarkExplicitVisitRecorded(uid, 10) == false);
            cold.RecordSample(uid, new int[0], new int[0]);
            var r1 = cold.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var r2 = cold.RecordSample(uid, new[] { 10 }, new[] { 10 });
            var r3 = cold.RecordSample(uid, new[] { 10 }, new[] { 10 });
            Check("r4_recorded_cold_load_leave_return_can_record_new_visit",
                r1.Count == 0 && r2.Count == 0 && r3.SequenceEqual(new[] { 10 }));
        }

        {
            var tracker = new AsfrDwellVisitTracker();
            for (int i = 0; i < 3; i++)
            {
                tracker.RecordSample(uid, new[] { 10 }, new[] { 10 });
            }
            AsfrDwellVisitTracker cold = CloneForColdLoad(tracker);
            SetPrivateField(cold, "exhibitUid", "MEASFR-ST-other");
            cold.ReconcileExhibit(uid);
            var first = cold.RecordSample(uid, new[] { 10 }, new[] { 10 });
            Check("r4_cold_load_wrong_exhibit_identity_cannot_inherit_recorded_marker",
                cold.ActiveCount == 1 && first.Count == 0
                && FindVisit(cold, 10).validSamples == 1
                && !FindVisit(cold, 10).recordedInCurrentVisit);
        }

        {
            var tracker = (AsfrDwellVisitTracker)RuntimeHelpers.GetUninitializedObject(typeof(AsfrDwellVisitTracker));
            var seeded = new List<AsfrDwellVisitState>
            {
                null,
                new AsfrDwellVisitState { visitorThingId = -1, validSamples = 2 },
                new AsfrDwellVisitState { visitorThingId = 44, validSamples = 99 },
                new AsfrDwellVisitState { visitorThingId = 44, validSamples = 1, recordedInCurrentVisit = true },
                new AsfrDwellVisitState { visitorThingId = 55, validSamples = 2 }
            };
            SetPrivateField(tracker, "exhibitUid", uid);
            SetPrivateField(tracker, "activeVisits", seeded);
            InvokeNormalizeAfterLoad(tracker);
            AsfrDwellVisitState state44 = FindVisit(tracker, 44);
            Check("r4_cold_load_deduplicates_and_never_promotes_incomplete_progress",
                tracker.ActiveCount == 2 && state44 != null
                && state44.recordedInCurrentVisit && state44.validSamples == 3
                && FindVisit(tracker, 55).validSamples == 2);
            var oldSave = new AsfrDwellVisitTracker();
            oldSave.ReconcileExhibit(uid);
            Check("r4_old_save_missing_dwell_state_starts_empty",
                oldSave.ActiveCount == 0 && oldSave.ExhibitUid == uid
                && oldSave.RecordSample(uid, new[] { 10 }, new[] { 10 }).Count == 0);
        }

        Console.WriteLine("[R4] 37-B milestones and inspection");
        {
            var milestones = new List<AsfrStatueHistoryEntry>();
            AsfrStatueHistoryEntry origin = HistoryEntry(10, AsfrStatueMilestoneRules.EventMaterialized, "Origin");
            AsfrStatueMilestoneRules.AppendPreserved(ref milestones, HistoryEntry(11, AsfrStatueMilestoneRules.EventObserved, "Watcher"), 8);
            AsfrStatueMilestoneRules.AppendPreserved(ref milestones, HistoryEntry(12, AsfrStatueMilestoneRules.EventMountedOnStand, "Hall"), 8);
            Check("r4_ordinary_observed_and_mount_are_not_protected_milestones", milestones.Count == 0);
            AsfrStatueMilestoneRules.AppendPreserved(ref milestones, origin, 8);
            for (int i = 0; i < 40; i++)
            {
                AsfrStatueMilestoneRules.AppendPreserved(
                    ref milestones,
                    HistoryEntry(20 + i, AsfrStatueMilestoneRules.EventObserved, "Watcher" + i),
                    8);
            }
            AsfrStatueMilestoneRules.AppendPreserved(ref milestones, HistoryEntry(70, AsfrStatueMilestoneRules.EventOffMapDepart, "Custody"), 8);
            AsfrStatueMilestoneRules.AppendPreserved(ref milestones, HistoryEntry(71, AsfrStatueMilestoneRules.EventOffMapReturn, "Custody"), 8);
            Check("r4_protected_history_keeps_origin_and_real_flow_after_40_observations",
                milestones.Count == 3
                && milestones[0].eventKey == AsfrStatueMilestoneRules.EventMaterialized
                && milestones.Any(e => e.eventKey == AsfrStatueMilestoneRules.EventOffMapDepart)
                && milestones.Any(e => e.eventKey == AsfrStatueMilestoneRules.EventOffMapReturn));
            for (int i = 0; i < 12; i++)
            {
                AsfrStatueMilestoneRules.AppendPreserved(
                    ref milestones,
                    HistoryEntry(80 + i * 2, AsfrStatueMilestoneRules.EventOffMapDepart, "Custody"),
                    8);
                AsfrStatueMilestoneRules.AppendPreserved(
                    ref milestones,
                    HistoryEntry(81 + i * 2, AsfrStatueMilestoneRules.EventOffMapReturn, "Custody"),
                    8);
            }
            Check("r4_milestone_history_bounded_at_8_and_pins_origin",
                milestones.Count == 8
                && milestones[0].eventKey == AsfrStatueMilestoneRules.EventMaterialized
                && milestones[milestones.Count - 1].eventKey == AsfrStatueMilestoneRules.EventOffMapReturn
                && milestones.Count(e => e.eventKey == AsfrStatueMilestoneRules.EventMaterialized) == 1);

            Thing_AsfrLivingStatue legacy = MakeOfflineStatue();
            SetPrivateField(legacy, "milestoneHistory", null);
            SetPrivateField(legacy, "objectiveHistory", new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(1, AsfrStatueMilestoneRules.EventMaterialized, "Old"),
                HistoryEntry(2, AsfrStatueMilestoneRules.EventObserved, "Old")
            });
            Check("r4_old_save_missing_milestone_field_never_backfills_from_old_list",
                legacy.MilestoneHistory.Count == 0 && legacy.ObjectiveHistory.Count == 2);
            legacy.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventOffMapDepart, "Custody", "vault");
            Check("r4_old_save_new_real_flow_event_appends_only_itself_not_old_provenance",
                legacy.MilestoneHistory.Count == 1
                && legacy.MilestoneHistory[0].eventKey == AsfrStatueMilestoneRules.EventOffMapDepart
                && legacy.ObjectiveHistory.Count == 3);
        }

        {
            Thing_AsfrLivingStatue statue = MakeOfflineStatue();
            statue.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventMaterialized, "Origin", "Hall");
            for (int i = 0; i < 30; i++)
            {
                statue.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventObserved, "Visitor" + i, "Hall");
            }
            statue.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventOffMapDepart, "Custody", "vault");
            statue.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventOffMapReturn, "Custody", "Map#77");
            Check("r4_real_record_objective_event_keeps_24_cap_and_protects_milestones",
                statue.ObjectiveHistory.Count == Thing_AsfrLivingStatue.MaxHistoryEntries
                && statue.ObjectiveHistory.All(e => e.eventKey != AsfrStatueMilestoneRules.EventMaterialized)
                && statue.MilestoneHistory.Count == 3
                && statue.MilestoneHistory[0].eventKey == AsfrStatueMilestoneRules.EventMaterialized
                && statue.MilestoneHistory[1].eventKey == AsfrStatueMilestoneRules.EventOffMapDepart
                && statue.MilestoneHistory[2].eventKey == AsfrStatueMilestoneRules.EventOffMapReturn);
            Check("r4_objective_milestone_and_pending_ledgers_stay_independent",
                statue.PendingExperience.TotalCount == 0
                && statue.PendingExperience.TotalIntensity == 0f
                && statue.ObjectiveHistory.Count == 24);
        }

        {
            List<AsfrStatueHistoryEntry> clean = new List<AsfrStatueHistoryEntry>
            {
                null,
                HistoryEntry(1, AsfrStatueMilestoneRules.EventObserved, "ordinary"),
                HistoryEntry(2, AsfrStatueMilestoneRules.EventMaterialized, "Origin"),
                HistoryEntry(3, AsfrStatueMilestoneRules.EventMaterialized, "duplicate"),
                HistoryEntry(4, AsfrStatueMilestoneRules.EventRecoveryCustody, "System"),
                HistoryEntry(5, "MEASFR_UnknownInternalKey", "debug")
            };
            AsfrStatueMilestoneRules.NormalizeAfterLoad(ref clean, 8);
            Check("r4_milestone_load_sanitizer_drops_unknown_duplicate_origin_and_ordinary",
                clean.Count == 2
                && clean[0].eventKey == AsfrStatueMilestoneRules.EventMaterialized
                && clean[1].eventKey == AsfrStatueMilestoneRules.EventRecoveryCustody
                && clean.All(e => e.eventKey != "MEASFR_UnknownInternalKey"));
            List<AsfrStatueHistoryEntry> missing = null;
            AsfrStatueMilestoneRules.NormalizeAfterLoad(ref missing, 8);
            Check("r4_milestone_load_missing_list_is_empty_not_reconstructed",
                missing != null && missing.Count == 0);
        }

        {
            var milestones = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(1, AsfrStatueMilestoneRules.EventMaterialized, "Origin"),
                HistoryEntry(2, AsfrStatueMilestoneRules.EventOffMapDepart, "Custody"),
                HistoryEntry(3, AsfrStatueMilestoneRules.EventOffMapReturn, "Custody")
            };
            var recent = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(10, AsfrStatueMilestoneRules.EventMountedOnStand, "Mount"),
                HistoryEntry(11, AsfrStatueMilestoneRules.EventObserved, "Watcher"),
                HistoryEntry(11, AsfrStatueMilestoneRules.EventObserved, "Watcher"),
                HistoryEntry(12, AsfrStatueMilestoneRules.EventAdmired, "Watcher")
            };
            List<AsfrStatueHistoryEntry> selected = AsfrStatueMilestoneRules.SelectInspectionEntries(milestones, recent, 4);
            Check("r4_inspect_prefers_short_protected_history_in_chronological_order",
                selected.Count == 4
                && selected[0].eventKey == AsfrStatueMilestoneRules.EventMaterialized
                && selected[1].eventKey == AsfrStatueMilestoneRules.EventOffMapDepart
                && selected[2].eventKey == AsfrStatueMilestoneRules.EventOffMapReturn
                && selected[3].eventKey == AsfrStatueMilestoneRules.EventAdmired
                && selected[3].tick == 12
                && selected.Count(e => e.eventKey == AsfrStatueMilestoneRules.EventObserved) == 0,
                "R5 semantics: three protected rows keep order, fourth row is the latest distinct ordinary fact");
            var many = new List<AsfrStatueHistoryEntry>(milestones);
            for (int i = 0; i < 10; i++)
            {
                many.Add(HistoryEntry(20 + i, i % 2 == 0
                    ? AsfrStatueMilestoneRules.EventOffMapDepart
                    : AsfrStatueMilestoneRules.EventOffMapReturn, "Custody"));
            }
            List<AsfrStatueHistoryEntry> capped = AsfrStatueMilestoneRules.SelectInspectionEntries(many, recent, 4);
            Check("r4_inspect_caps_lines_and_keeps_origin_plus_latest_flow",
                capped.Count == 4
                && capped[0].eventKey == AsfrStatueMilestoneRules.EventMaterialized
                && capped[3].tick == 29);

            List<AsfrStatueHistoryEntry> oldFallback = AsfrStatueMilestoneRules.SelectInspectionEntries(
                null,
                new List<AsfrStatueHistoryEntry>
                {
                    HistoryEntry(1, AsfrStatueMilestoneRules.EventMaterialized, "Origin"),
                    HistoryEntry(2, AsfrStatueMilestoneRules.EventObserved, "A"),
                    HistoryEntry(3, AsfrStatueMilestoneRules.EventObserved, "B"),
                    HistoryEntry(4, AsfrStatueMilestoneRules.EventAdmired, "A"),
                    HistoryEntry(5, AsfrStatueMilestoneRules.EventTouched, "A"),
                    HistoryEntry(6, AsfrStatueMilestoneRules.EventWiped, "A"),
                    HistoryEntry(7, "MEASFR_UnknownInternalKey", "debug")
                },
                4);
            Check("r4_inspect_old_save_falls_back_to_recent_known_distinct_events",
                oldFallback.Count == 4
                && oldFallback.All(e => AsfrStatueMilestoneRules.IsKnownInspectEvent(e.eventKey))
                && oldFallback.All(e => e.eventKey != "MEASFR_UnknownInternalKey")
                && oldFallback[3].eventKey == AsfrStatueMilestoneRules.EventWiped);
            Check("r4_inspect_empty_or_unknown_only_has_no_lines",
                AsfrStatueMilestoneRules.SelectInspectionEntries(null, null, 4).Count == 0
                && AsfrStatueMilestoneRules.SelectInspectionEntries(
                    new List<AsfrStatueHistoryEntry> { HistoryEntry(1, "MEASFR_UnknownInternalKey", "") },
                    new List<AsfrStatueHistoryEntry> { HistoryEntry(2, "MEASFR_UnknownInternalKey", "") },
                    4).Count == 0);
        }

        {
            string chinesePath = Path.Combine(dataRoot, "Languages", "ChineseSimplified", "Keyed", "Asfr_Keys.xml");
            string englishPath = Path.Combine(dataRoot, "Languages", "English", "Keyed", "Asfr_Keys.xml");
            Dictionary<string, string> zh = LoadLanguage(chinesePath);
            Dictionary<string, string> en = LoadLanguage(englishPath);
            string[] required = new[]
            {
                AsfrStatueMilestoneRules.EventMaterialized,
                AsfrStatueMilestoneRules.EventMountedOnStand,
                AsfrStatueMilestoneRules.EventObserved,
                AsfrStatueMilestoneRules.EventAdmired,
                AsfrStatueMilestoneRules.EventWiped,
                AsfrStatueMilestoneRules.EventTouched,
                AsfrStatueMilestoneRules.EventHeardTell,
                AsfrStatueMilestoneRules.EventCarried,
                AsfrStatueMilestoneRules.EventGearReleased,
                AsfrStatueMilestoneRules.EventRecoveryCustody,
                AsfrStatueMilestoneRules.EventReturnedFromCustody,
                AsfrStatueMilestoneRules.EventOffMapDepart,
                AsfrStatueMilestoneRules.EventOffMapReturn,
                "MEASFR_Statue_History_Header",
                "MEASFR_Statue_InspectOrigin",
                "MEASFR_Stand_InspectRecentRecords",
                "MEASFR_Stand_InspectVisitCount"
            };
            bool allBilingual = required.All(k => zh.ContainsKey(k) && en.ContainsKey(k)
                && !string.IsNullOrWhiteSpace(zh[k]) && !string.IsNullOrWhiteSpace(en[k]));
            Check("r4_bilingual_inspect_and_milestone_keys_present", allBilingual,
                "required=" + required.Length + " zh=" + zh.Count + " en=" + en.Count);
            Check("r4_no_internal_key_or_debug_token_in_player_visible_event_copy",
                required.All(k => !zh[k].Contains("MEASFR_") && !en[k].Contains("MEASFR_")
                    && !zh[k].Contains("Map#") && !en[k].Contains("Map#")
                    && !zh[k].Contains("ThingID") && !en[k].Contains("ThingID")
                    && !zh[k].Contains("Custody") && !en[k].Contains("Custody")
                    && !zh[k].Contains("System") && !en[k].Contains("System")));
            string buildingSource = File.ReadAllText(Path.Combine(
                Environment.CurrentDirectory,
                "MindExpansion_ASFR",
                "Source",
                "MindExpansion.ASFR",
                "Buildings",
                "Building_AsfrDisplayStand.cs"));
            Check("r4_materialized_stand_uses_recent_records_key_legacy_uses_visit_key",
                buildingSource.Contains("MEASFR_Stand_InspectRecentRecords")
                && buildingSource.Contains("MEASFR_Stand_InspectVisitCount"));
        }

        Console.WriteLine("[R5] 37-D inspect reveals real ordinary history and hides the internal UID");
        {
            string chinesePath = Path.Combine(dataRoot, "Languages", "ChineseSimplified", "Keyed", "Asfr_Keys.xml");
            string englishPath = Path.Combine(dataRoot, "Languages", "English", "Keyed", "Asfr_Keys.xml");
            Dictionary<string, string> zh = LoadLanguage(chinesePath);
            Dictionary<string, string> en = LoadLanguage(englishPath);

            Check("r5_mounted_on_stand_is_a_known_ordinary_inspect_event",
                AsfrStatueMilestoneRules.IsKnownInspectEvent(AsfrStatueMilestoneRules.EventMountedOnStand)
                && !AsfrStatueMilestoneRules.IsPreservedMilestone(AsfrStatueMilestoneRules.EventMountedOnStand));

            // Counterexample 1: a new statue always has Materialized. That one protected
            // row must not stop the real ordinary facts from filling the remaining rows.
            var singleMilestones = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(10, AsfrStatueMilestoneRules.EventMaterialized, "Origin")
            };
            var singleRecent = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(10, AsfrStatueMilestoneRules.EventMaterialized, "Origin"),
                HistoryEntry(11, AsfrStatueMilestoneRules.EventMountedOnStand, "Hall"),
                HistoryEntry(12, AsfrStatueMilestoneRules.EventAdmired, "Watcher"),
                HistoryEntry(13, AsfrStatueMilestoneRules.EventObserved, "Watcher")
            };
            List<AsfrStatueHistoryEntry> singleSelected =
                AsfrStatueMilestoneRules.SelectInspectionEntries(singleMilestones, singleRecent, 4);
            Check("r5_single_protected_milestone_is_filled_by_distinct_ordinary_facts",
                string.Join(",", KeysOf(singleSelected)) == string.Join(",",
                    AsfrStatueMilestoneRules.EventMaterialized,
                    AsfrStatueMilestoneRules.EventMountedOnStand,
                    AsfrStatueMilestoneRules.EventAdmired,
                    AsfrStatueMilestoneRules.EventObserved),
                "keys=" + string.Join(",", KeysOf(singleSelected)));
            Check("r5_single_milestone_origin_is_shown_once_and_ordinary_rows_reuse_real_entries",
                singleSelected.Count == 4
                && ReferenceEquals(singleSelected[0], singleMilestones[0])
                && singleSelected.Count(e => e.eventKey == AsfrStatueMilestoneRules.EventMaterialized) == 1
                && ReferenceEquals(singleSelected[1], singleRecent[1])
                && ReferenceEquals(singleSelected[2], singleRecent[2])
                && ReferenceEquals(singleSelected[3], singleRecent[3]));

            // Counterexample 2: protected facts keep their order and real flows; only the
            // remaining line goes to the newest distinct ordinary fact, not to a duplicate.
            var flowMilestones = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(1, AsfrStatueMilestoneRules.EventMaterialized, "Origin"),
                HistoryEntry(2, AsfrStatueMilestoneRules.EventOffMapDepart, "Custody"),
                HistoryEntry(3, AsfrStatueMilestoneRules.EventOffMapReturn, "Custody")
            };
            var flowRecent = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(1, AsfrStatueMilestoneRules.EventMaterialized, "Origin"),
                HistoryEntry(2, AsfrStatueMilestoneRules.EventOffMapDepart, "Custody"),
                HistoryEntry(3, AsfrStatueMilestoneRules.EventOffMapReturn, "Custody"),
                HistoryEntry(10, AsfrStatueMilestoneRules.EventMountedOnStand, "Hall"),
                HistoryEntry(11, AsfrStatueMilestoneRules.EventObserved, "Watcher"),
                HistoryEntry(11, AsfrStatueMilestoneRules.EventObserved, "Watcher"),
                HistoryEntry(12, AsfrStatueMilestoneRules.EventAdmired, "Watcher")
            };
            List<AsfrStatueHistoryEntry> flowSelected =
                AsfrStatueMilestoneRules.SelectInspectionEntries(flowMilestones, flowRecent, 4);
            Check("r5_three_protected_rows_leave_one_line_for_latest_distinct_ordinary_fact",
                flowSelected.Count == 4
                && ReferenceEquals(flowSelected[0], flowMilestones[0])
                && ReferenceEquals(flowSelected[1], flowMilestones[1])
                && ReferenceEquals(flowSelected[2], flowMilestones[2])
                && ReferenceEquals(flowSelected[3], flowRecent[6])
                && flowSelected[3].eventKey == AsfrStatueMilestoneRules.EventAdmired
                && flowSelected[3].tick == 12
                && flowSelected.Count(e => e.eventKey == AsfrStatueMilestoneRules.EventMaterialized) == 1
                && flowSelected.Count(e => e.eventKey == AsfrStatueMilestoneRules.EventObserved) == 0,
                "keys=" + string.Join(",", KeysOf(flowSelected)));

            // Counterexample 3: real RecordObjectiveEvent writes 30 ordinary observations
            // after provenance and custody flow. The mirror still keeps three protected rows
            // while the ordinary 24-entry list is full; the summary shows one Observed line.
            Thing_AsfrLivingStatue crowded = MakeOfflineStatue();
            crowded.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventMaterialized, "Origin", "Hall");
            crowded.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventOffMapDepart, "Custody", "vault");
            crowded.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventOffMapReturn, "Custody", "Map#77");
            string crowdedPendingBefore = SnapshotPending(crowded.PendingExperience);
            for (int i = 0; i < 30; i++)
            {
                crowded.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventObserved, "Visitor" + i, "Hall");
            }

            List<AsfrStatueHistoryEntry> crowdedSelected =
                AsfrStatueMilestoneRules.SelectInspectionEntries(crowded.MilestoneHistory, crowded.ObjectiveHistory, 4);
            Check("r5_real_thirty_observations_keep_three_protected_rows_and_one_observed_summary",
                crowded.ObjectiveHistory.Count == 24
                && crowded.ObjectiveHistory.All(e => e.eventKey == AsfrStatueMilestoneRules.EventObserved)
                && crowded.MilestoneHistory.Count == 3
                && crowded.MilestoneHistory[0].eventKey == AsfrStatueMilestoneRules.EventMaterialized
                && crowded.MilestoneHistory[1].eventKey == AsfrStatueMilestoneRules.EventOffMapDepart
                && crowded.MilestoneHistory[2].eventKey == AsfrStatueMilestoneRules.EventOffMapReturn
                && string.Join(",", KeysOf(crowdedSelected)) == string.Join(",",
                    AsfrStatueMilestoneRules.EventMaterialized,
                    AsfrStatueMilestoneRules.EventOffMapDepart,
                    AsfrStatueMilestoneRules.EventOffMapReturn,
                    AsfrStatueMilestoneRules.EventObserved)
                && crowdedSelected.Count(e => e.eventKey == AsfrStatueMilestoneRules.EventObserved) == 1
                && ReferenceEquals(crowdedSelected[3], crowded.ObjectiveHistory[23])
                && SnapshotPending(crowded.PendingExperience) == crowdedPendingBefore,
                "keys=" + string.Join(",", KeysOf(crowdedSelected)));

            // Counterexample 4: multiple real round trips are kept as separate flows, origin
            // plus latest flows wins when capacity is short, and maxLines stays honoured.
            var manyMilestones = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(1, AsfrStatueMilestoneRules.EventMaterialized, "Origin"),
                HistoryEntry(2, AsfrStatueMilestoneRules.EventOffMapDepart, "Custody"),
                HistoryEntry(3, AsfrStatueMilestoneRules.EventOffMapReturn, "Custody")
            };
            for (int i = 0; i < 10; i++)
            {
                manyMilestones.Add(HistoryEntry(20 + i, i % 2 == 0
                    ? AsfrStatueMilestoneRules.EventOffMapDepart
                    : AsfrStatueMilestoneRules.EventOffMapReturn, "Custody"));
            }
            var manyRecent = new List<AsfrStatueHistoryEntry>();
            for (int i = 0; i < 24; i++)
            {
                manyRecent.Add(HistoryEntry(40 + i, AsfrStatueMilestoneRules.EventObserved, "Visitor" + i));
            }
            List<AsfrStatueHistoryEntry> manySelected =
                AsfrStatueMilestoneRules.SelectInspectionEntries(manyMilestones, manyRecent, 4);
            Check("r5_many_round_trips_keep_origin_and_latest_real_flows_without_type_collapse",
                manySelected.Count == 4
                && manySelected[0].eventKey == AsfrStatueMilestoneRules.EventMaterialized && manySelected[0].tick == 1
                && manySelected[1].eventKey == AsfrStatueMilestoneRules.EventOffMapReturn && manySelected[1].tick == 27
                && manySelected[2].eventKey == AsfrStatueMilestoneRules.EventOffMapDepart && manySelected[2].tick == 28
                && manySelected[3].eventKey == AsfrStatueMilestoneRules.EventOffMapReturn && manySelected[3].tick == 29
                && manySelected.Count(e => e.eventKey == AsfrStatueMilestoneRules.EventOffMapReturn) == 2
                && manySelected.All(e => e.eventKey != AsfrStatueMilestoneRules.EventObserved),
                "ticks=" + string.Join(",", manySelected.Select(e => e.tick)));
            Check("r5_max_lines_zero_returns_no_rows_for_every_input",
                AsfrStatueMilestoneRules.SelectInspectionEntries(flowMilestones, flowRecent, 0).Count == 0
                && AsfrStatueMilestoneRules.SelectInspectionEntries(null, flowRecent, 0).Count == 0
                && AsfrStatueMilestoneRules.SelectInspectionEntries(flowMilestones, flowRecent, -3).Count == 0);
            List<AsfrStatueHistoryEntry> oneLine =
                AsfrStatueMilestoneRules.SelectInspectionEntries(flowMilestones, flowRecent, 1);
            Check("r5_max_lines_one_keeps_only_origin_when_present",
                oneLine.Count == 1 && ReferenceEquals(oneLine[0], flowMilestones[0]));
            var noOriginMilestones = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(2, AsfrStatueMilestoneRules.EventOffMapDepart, "Custody"),
                HistoryEntry(3, AsfrStatueMilestoneRules.EventOffMapReturn, "Custody")
            };
            List<AsfrStatueHistoryEntry> oneLineNoOrigin =
                AsfrStatueMilestoneRules.SelectInspectionEntries(noOriginMilestones, flowRecent, 1);
            Check("r5_max_lines_one_without_origin_keeps_latest_real_flow",
                oneLineNoOrigin.Count == 1 && ReferenceEquals(oneLineNoOrigin[0], noOriginMilestones[1]));
            List<AsfrStatueHistoryEntry> twoLines =
                AsfrStatueMilestoneRules.SelectInspectionEntries(flowMilestones, flowRecent, 2);
            Check("r5_max_lines_two_keeps_origin_plus_latest_flow_only",
                twoLines.Count == 2
                && ReferenceEquals(twoLines[0], flowMilestones[0])
                && ReferenceEquals(twoLines[1], flowMilestones[2]));

            // Same-tick stability: within one list the written order survives; across lists
            // protected entries come first, then recent entries, deterministically.
            var tieMilestones = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(5, AsfrStatueMilestoneRules.EventMaterialized, "Origin"),
                HistoryEntry(10, AsfrStatueMilestoneRules.EventOffMapDepart, "Custody-A"),
                HistoryEntry(10, AsfrStatueMilestoneRules.EventOffMapReturn, "Custody-B"),
                HistoryEntry(10, AsfrStatueMilestoneRules.EventOffMapDepart, "Custody-C")
            };
            List<AsfrStatueHistoryEntry> tieAllProtected =
                AsfrStatueMilestoneRules.SelectInspectionEntries(tieMilestones, null, 4);
            Check("r5_same_tick_protected_entries_keep_write_order",
                tieAllProtected.Count == 4
                && string.Join(",", tieAllProtected.Select(e => e.actorLabel))
                    == "Origin,Custody-A,Custody-B,Custody-C");
            var tieRecent = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(10, AsfrStatueMilestoneRules.EventObserved, "Visitor-A"),
                HistoryEntry(10, AsfrStatueMilestoneRules.EventAdmired, "Visitor-B"),
                HistoryEntry(10, AsfrStatueMilestoneRules.EventMountedOnStand, "Hall")
            };
            var twoProtected = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(5, AsfrStatueMilestoneRules.EventMaterialized, "Origin"),
                HistoryEntry(10, AsfrStatueMilestoneRules.EventOffMapDepart, "Custody-A")
            };
            List<AsfrStatueHistoryEntry> tieMixed =
                AsfrStatueMilestoneRules.SelectInspectionEntries(twoProtected, tieRecent, 4);
            Check("r5_same_tick_cross_list_order_is_protected_then_recent_in_write_order",
                tieMixed.Count == 4
                && string.Join(",", tieMixed.Select(e => e.actorLabel))
                    == "Origin,Custody-A,Visitor-B,Hall");
            var duplicateRecent = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(20, AsfrStatueMilestoneRules.EventObserved, "First"),
                HistoryEntry(20, AsfrStatueMilestoneRules.EventObserved, "Second"),
                HistoryEntry(20, AsfrStatueMilestoneRules.EventAdmired, "Third")
            };
            List<AsfrStatueHistoryEntry> duplicateSelected =
                AsfrStatueMilestoneRules.SelectInspectionEntries(null, duplicateRecent, 4);
            Check("r5_same_tick_recent_duplicates_keep_latest_write_per_kind_in_write_order",
                duplicateSelected.Count == 2
                && duplicateSelected[0].eventKey == AsfrStatueMilestoneRules.EventObserved
                && duplicateSelected[0].actorLabel == "Second"
                && duplicateSelected[1].eventKey == AsfrStatueMilestoneRules.EventAdmired
                && duplicateSelected[1].actorLabel == "Third");

            // Counterexample 5: old saves have no protected list. Only actually stored,
            // recognized facts are shown; inspection never backfills or writes anything.
            var onlyMounted = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(7, AsfrStatueMilestoneRules.EventMountedOnStand, "Hall")
            };
            List<AsfrStatueHistoryEntry> oldMissing =
                AsfrStatueMilestoneRules.SelectInspectionEntries(null, onlyMounted, 4);
            List<AsfrStatueHistoryEntry> oldEmpty =
                AsfrStatueMilestoneRules.SelectInspectionEntries(new List<AsfrStatueHistoryEntry>(), onlyMounted, 4);
            Check("r5_old_save_without_protected_list_shows_only_recognized_existing_facts",
                oldMissing.Count == 1 && ReferenceEquals(oldMissing[0], onlyMounted[0])
                && oldEmpty.Count == 1 && ReferenceEquals(oldEmpty[0], onlyMounted[0]));
            var junkMilestones = new List<AsfrStatueHistoryEntry>
            {
                null,
                HistoryEntry(1, "MEASFR_StatueEvt_NotReal", "x"),
                HistoryEntry(2, string.Empty, "x")
            };
            var junkRecent = new List<AsfrStatueHistoryEntry>
            {
                null,
                HistoryEntry(3, "MEASFR_StatueEvt_NotReal", "x"),
                HistoryEntry(4, string.Empty, "x")
            };
            var notEmptyBuilder = new StringBuilder("keep");
            AsfrStatueHistoryInspect.Append(notEmptyBuilder, junkMilestones, junkRecent);
            Check("r5_empty_unknown_or_missing_facts_never_emit_a_header",
                AsfrStatueMilestoneRules.SelectInspectionEntries(junkMilestones, junkRecent, 4).Count == 0
                && AsfrStatueMilestoneRules.SelectInspectionEntries(null, null, 4).Count == 0
                && notEmptyBuilder.ToString() == "keep");
            var emptyBuilder = new StringBuilder();
            AsfrStatueHistoryInspect.Append(emptyBuilder, null, null);
            Check("r5_empty_inspect_append_leaves_builder_untouched", emptyBuilder.Length == 0);

            Thing_AsfrLivingStatue legacyReadOnly = MakeOfflineStatue();
            SetPrivateField(legacyReadOnly, "milestoneHistory", null);
            var legacyRecentList = new List<AsfrStatueHistoryEntry>
            {
                HistoryEntry(1, AsfrStatueMilestoneRules.EventMaterialized, "Old"),
                HistoryEntry(2, AsfrStatueMilestoneRules.EventObserved, "Old"),
                HistoryEntry(3, AsfrStatueMilestoneRules.EventAdmired, "Old"),
                HistoryEntry(4, AsfrStatueMilestoneRules.EventMountedOnStand, "Old Hall")
            };
            SetPrivateField(legacyReadOnly, "objectiveHistory", legacyRecentList);
            string legacyPendingBefore = SnapshotPending(legacyReadOnly.PendingExperience);
            List<AsfrStatueHistoryEntry> legacySelected =
                AsfrStatueMilestoneRules.SelectInspectionEntries(null, legacyRecentList, 4);
            Check("r5_old_save_inspection_is_read_only_and_never_backfills_milestones_or_pending",
                legacySelected.Count == 4
                && string.Join(",", KeysOf(legacySelected)) == string.Join(",",
                    AsfrStatueMilestoneRules.EventMaterialized,
                    AsfrStatueMilestoneRules.EventObserved,
                    AsfrStatueMilestoneRules.EventAdmired,
                    AsfrStatueMilestoneRules.EventMountedOnStand)
                && GetPrivateField(legacyReadOnly, "milestoneHistory") == null
                && ReferenceEquals(GetPrivateField(legacyReadOnly, "objectiveHistory"), legacyRecentList)
                && legacyRecentList.Count == 4
                && SnapshotPending(legacyReadOnly.PendingExperience) == legacyPendingBefore,
                "keys=" + string.Join(",", KeysOf(legacySelected)));

            // Counterexample 6: repeated inspection is stable; inputs, UID and the
            // independent subjective summary are untouched. No internal identifier leaks.
            int singleMilestoneCount = singleMilestones.Count;
            int singleRecentCount = singleRecent.Count;
            List<AsfrStatueHistoryEntry> singleAgain =
                AsfrStatueMilestoneRules.SelectInspectionEntries(singleMilestones, singleRecent, 4);
            Check("r5_repeated_inspection_is_stable_and_does_not_mutate_inputs",
                singleMilestones.Count == singleMilestoneCount
                && singleRecent.Count == singleRecentCount
                && SameEntrySequence(singleSelected, singleAgain)
                && singleMilestones[0].tick == 10
                && singleMilestones[0].eventKey == AsfrStatueMilestoneRules.EventMaterialized
                && singleRecent[3].tick == 13
                && singleRecent[3].actorLabel == "Watcher");

            Thing_AsfrLivingStatue uidStatue = MakeOfflineStatue();
            SetPrivateField(uidStatue, "statueUid", "MEASFR-ST-19693-40544-9E63");
            uidStatue.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventMaterialized, "Origin", "bedroom");
            uidStatue.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventMountedOnStand, "Hall", "bedroom");
            uidStatue.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventAdmired, "Watcher", "bedroom");
            uidStatue.RecordObjectiveEvent(AsfrStatueMilestoneRules.EventObserved, "Watcher", "bedroom");
            string uidSnapshot = uidStatue.StatueUid;
            string uidPending = SnapshotPending(uidStatue.PendingExperience);
            List<AsfrStatueHistoryEntry> uidFirst =
                AsfrStatueMilestoneRules.SelectInspectionEntries(uidStatue.MilestoneHistory, uidStatue.ObjectiveHistory, 4);
            List<AsfrStatueHistoryEntry> uidSecond =
                AsfrStatueMilestoneRules.SelectInspectionEntries(uidStatue.MilestoneHistory, uidStatue.ObjectiveHistory, 4);
            Check("r5_repeated_inspection_preserves_internal_uid_history_lists_and_subjective_ledger",
                uidSnapshot == "MEASFR-ST-19693-40544-9E63"
                && uidStatue.StatueUid == uidSnapshot
                && SameEntrySequence(uidFirst, uidSecond)
                && uidFirst.Count == 4
                && uidStatue.ObjectiveHistory.Count == 4
                && uidStatue.MilestoneHistory.Count == 1
                && SnapshotPending(uidStatue.PendingExperience) == uidPending,
                "uid=" + uidStatue.StatueUid + " keys=" + string.Join(",", KeysOf(uidFirst)));

            // The player-visible inspect core no longer takes the UID; the persisted UID
            // and history save fields stay exactly as they were.
            string statueSource = File.ReadAllText(Path.Combine(
                dataRoot,
                "Source",
                "MindExpansion.ASFR",
                "Things",
                "Thing_AsfrLivingStatue.cs"));
            int inspectStart = statueSource.IndexOf("public override string GetInspectString()", StringComparison.Ordinal);
            int inspectEnd = inspectStart >= 0
                ? statueSource.IndexOf("public override IEnumerable<Gizmo> GetGizmos()", inspectStart, StringComparison.Ordinal)
                : -1;
            string inspectMethod = inspectStart >= 0 && inspectEnd > inspectStart
                ? statueSource.Substring(inspectStart, inspectEnd - inspectStart)
                : string.Empty;
            Check("r5_statue_inspect_method_drops_uid_and_keeps_material_beauty_and_history",
                inspectMethod.Length > 0
                && inspectMethod.Contains("\"MEASFR_Statue_InspectCore\"")
                && inspectMethod.Contains("matLabel")
                && inspectMethod.Contains("GetMaterialBeautyValue")
                && inspectMethod.Contains("MEASFR_Statue_InspectOrigin")
                && inspectMethod.Contains("AsfrStatueHistoryInspect.Append")
                && !inspectMethod.Contains("statueUid")
                && !inspectMethod.Contains("StatueUid"));
            Check("r5_internal_uid_and_history_save_fields_remain_intact",
                statueSource.Contains("private string statueUid = string.Empty;")
                && statueSource.Contains("Scribe_Values.Look(ref statueUid, \"MEASFR_StatueUid\", string.Empty);")
                && statueSource.Contains("Scribe_Collections.Look(ref objectiveHistory, \"MEASFR_ObjectiveHistory\", LookMode.Deep);")
                && statueSource.Contains("Scribe_Collections.Look(ref milestoneHistory, \"MEASFR_MilestoneHistory\", LookMode.Deep);")
                && statueSource.Contains("public const int MaxHistoryEntries = 24;")
                && statueSource.Contains("AsfrStatueMilestoneRules.AppendPreserved(ref milestoneHistory, entry, MaxMilestoneEntries);"));

            string[] sharedKeys = new[]
            {
                "MEASFR_Statue_InspectCore",
                "MEASFR_Statue_InspectArt",
                "MEASFR_Statue_InspectOrigin",
                "MEASFR_Statue_History_Header",
                "MEASFR_Statue_Label",
                "MEASFR_Statue_ArtTitle",
                "MEASFR_Statue_ArtDesc",
                "MEASFR_AnimalStatue_ArtDesc",
                "MEASFR_Stand_InspectDisplaying",
                "MEASFR_Stand_InspectRecentRecords",
                "MEASFR_Stand_InspectVisitCount",
                "MEASFR_Stand_InspectAssigned"
            };
            bool placeholdersMatch = sharedKeys.All(k => zh.ContainsKey(k) && en.ContainsKey(k)
                && string.Join(",", PlaceholderIndexes(zh[k])) == string.Join(",", PlaceholderIndexes(en[k])));
            Check("r5_shared_inspect_templates_keep_identical_consecutive_placeholders_in_both_languages",
                placeholdersMatch
                && string.Join(",", PlaceholderIndexes(zh["MEASFR_Statue_InspectCore"])) == "0,1"
                && string.Join(",", PlaceholderIndexes(en["MEASFR_Statue_InspectCore"])) == "0,1"
                && string.Join(",", PlaceholderIndexes(zh["MEASFR_Stand_InspectRecentRecords"])) == "0,1"
                && string.Join(",", PlaceholderIndexes(en["MEASFR_Stand_InspectRecentRecords"])) == "0,1"
                && string.Join(",", PlaceholderIndexes(zh["MEASFR_Stand_InspectDisplaying"])) == "0,1,2"
                && string.Join(",", PlaceholderIndexes(zh["MEASFR_Statue_InspectOrigin"])) == "0,1,2,3");
            Check("r5_inspect_core_copy_no_longer_publishes_an_id_line",
                !zh["MEASFR_Statue_InspectCore"].Contains("编号")
                && !en["MEASFR_Statue_InspectCore"].Contains("ID")
                && !zh["MEASFR_Statue_InspectCore"].Contains("MEASFR")
                && !en["MEASFR_Statue_InspectCore"].Contains("MEASFR"));

            string[] eventKeys = new[]
            {
                AsfrStatueMilestoneRules.EventMaterialized,
                AsfrStatueMilestoneRules.EventMountedOnStand,
                AsfrStatueMilestoneRules.EventObserved,
                AsfrStatueMilestoneRules.EventAdmired,
                AsfrStatueMilestoneRules.EventWiped,
                AsfrStatueMilestoneRules.EventTouched,
                AsfrStatueMilestoneRules.EventHeardTell,
                AsfrStatueMilestoneRules.EventCarried,
                AsfrStatueMilestoneRules.EventGearReleased,
                AsfrStatueMilestoneRules.EventRecoveryCustody,
                AsfrStatueMilestoneRules.EventReturnedFromCustody,
                AsfrStatueMilestoneRules.EventOffMapDepart,
                AsfrStatueMilestoneRules.EventOffMapReturn
            };
            Check("r5_all_inspect_event_templates_are_plain_bilingual_copy_without_placeholders",
                eventKeys.All(k => zh.ContainsKey(k) && en.ContainsKey(k)
                    && !string.IsNullOrWhiteSpace(zh[k]) && !string.IsNullOrWhiteSpace(en[k])
                    && zh[k].IndexOf('{') < 0 && en[k].IndexOf('{') < 0));

            // Full-text samples are assembled from the real language templates and the
            // actual selection result. This is an offline text check, not a Unity UI run.
            string marbleZh = zh["MEASFR_Material_Marble_Label"];
            string marbleEn = en["MEASFR_Material_Marble_Label"];
            const string customName = "R4履历测试";
            string artTitleZh = Localized(zh, "MEASFR_Statue_ArtTitle", marbleZh, customName);
            string artTitleEn = Localized(en, "MEASFR_Statue_ArtTitle", marbleEn, customName);
            string statueLabelZh = Localized(zh, "MEASFR_Statue_Label", marbleZh, customName);
            string statueLabelEn = Localized(en, "MEASFR_Statue_Label", marbleEn, customName);
            Check("r5_player_custom_name_stays_visible_in_statue_title_and_label",
                statueLabelZh.Contains(customName) && statueLabelEn.Contains(customName)
                && artTitleZh.Contains(customName) && artTitleEn.Contains(customName));

            string sampleCoreZh = Localized(zh, "MEASFR_Statue_InspectCore", marbleZh, 49);
            string sampleCoreEn = Localized(en, "MEASFR_Statue_InspectCore", marbleEn, 49);
            string sampleOriginZh = Localized(zh, "MEASFR_Statue_InspectOrigin",
                zh[AsfrSolidificationRules.SourceCatalystKey], "卧室", 4, Thing_AsfrLivingStatue.MaxHistoryEntries);
            string sampleOriginEn = Localized(en, "MEASFR_Statue_InspectOrigin",
                en[AsfrSolidificationRules.SourceCatalystKey], "bedroom", 4, Thing_AsfrLivingStatue.MaxHistoryEntries);
            string sampleInspectZh = RenderStatueInspect(zh, sampleCoreZh, artTitleZh, sampleOriginZh, singleSelected);
            string sampleInspectEn = RenderStatueInspect(en, sampleCoreEn, artTitleEn, sampleOriginEn, singleSelected);
            string expectedSampleZh = string.Join(Environment.NewLine, new[]
            {
                "材质：大理石｜美观：49",
                "铭文：《静默的大理石像：R4履历测试》",
                "封存来源：固化催化液（地点：卧室）｜近期记录：4 条（保留最近 24 条）。",
                "履历：",
                "  - 物化封存，成为了一尊活体雕像。",
                "  - 曾被安放在展台上。",
                "  - 曾有人凝神端详。",
                "  - 曾有人驻足观看。"
            });
            string expectedSampleEn = string.Join(Environment.NewLine, new[]
            {
                "Material: marble | Beauty: 49",
                "Inscription: Stillness in marble: R4履历测试",
                "Origin: solidifying catalyst vial (bedroom) | Recent records: 4 (latest 24 kept).",
                "History:",
                "  - Was sealed into a living statue.",
                "  - Was placed on a display stand.",
                "  - Someone studied it at length.",
                "  - Someone paused to look."
            });
            Check("r5_full_chinese_and_english_inspect_samples_are_clean_and_readable",
                sampleInspectZh == expectedSampleZh && sampleInspectEn == expectedSampleEn,
                "zhLength=" + sampleInspectZh.Length + " enLength=" + sampleInspectEn.Length);
            Check("r5_full_inspect_samples_have_no_internal_id_key_actor_or_placeholder_residue",
                !sampleInspectZh.Contains("MEASFR") && !sampleInspectEn.Contains("MEASFR")
                && !sampleInspectZh.Contains("{") && !sampleInspectEn.Contains("{")
                && !sampleInspectZh.Contains("}") && !sampleInspectEn.Contains("}")
                && !sampleInspectZh.Contains("Watcher") && !sampleInspectEn.Contains("Watcher")
                && !sampleInspectZh.Contains("Hall") && !sampleInspectEn.Contains("Hall")
                && !sampleInspectEn.Contains("Map#") && !sampleInspectZh.Contains("Map#"));

            // The display stand uses the same selection and history append. Its own
            // displaying/recent headings stay intact next to the same four rows.
            string goldZh = zh["MEASFR_Material_Gold_Label"];
            string goldEn = en["MEASFR_Material_Gold_Label"];
            const string standName = "R4展台人形";
            string standLabelZh = Localized(zh, "MEASFR_Statue_Label", goldZh, standName);
            string standLabelEn = Localized(en, "MEASFR_Statue_Label", goldEn, standName);
            string standDisplayingZh = Localized(zh, "MEASFR_Stand_InspectDisplaying",
                standLabelZh, "卧室", 220);
            string standDisplayingEn = Localized(en, "MEASFR_Stand_InspectDisplaying",
                standLabelEn, "Bedroom", 220);
            string standRecentZh = Localized(zh, "MEASFR_Stand_InspectRecentRecords",
                singleRecent.Count, Thing_AsfrLivingStatue.MaxHistoryEntries);
            string standRecentEn = Localized(en, "MEASFR_Stand_InspectRecentRecords",
                singleRecent.Count, Thing_AsfrLivingStatue.MaxHistoryEntries);
            string standInspectZh = RenderStandInspect(zh, standDisplayingZh, standRecentZh, singleSelected);
            string standInspectEn = RenderStandInspect(en, standDisplayingEn, standRecentEn, singleSelected);
            string expectedStandZh = string.Join(Environment.NewLine, new[]
            {
                "正在陈列：黄金活体雕像（R4展台人形）（所在场所：卧室；材质美观加成 +220）。",
                "近期记录：4 条（保留最近 24 条）。",
                "履历：",
                "  - 物化封存，成为了一尊活体雕像。",
                "  - 曾被安放在展台上。",
                "  - 曾有人凝神端详。",
                "  - 曾有人驻足观看。"
            });
            string expectedStandEn = string.Join(Environment.NewLine, new[]
            {
                "Displaying: gold living statue (R4展台人形) (room: Bedroom; material beauty bonus +220).",
                "Recent records: 4 (latest 24 kept).",
                "History:",
                "  - Was sealed into a living statue.",
                "  - Was placed on a display stand.",
                "  - Someone studied it at length.",
                "  - Someone paused to look."
            });
            Check("r5_full_chinese_and_english_stand_inspect_keeps_headings_and_same_history_rows",
                standInspectZh == expectedStandZh && standInspectEn == expectedStandEn
                && !standInspectZh.Contains("MEASFR") && !standInspectEn.Contains("MEASFR")
                && !standInspectZh.Contains("{") && !standInspectEn.Contains("{")
                && !standInspectEn.Contains("Watcher"),
                "zhLength=" + standInspectZh.Length + " enLength=" + standInspectEn.Length);

            string crowdedOriginZh = Localized(zh, "MEASFR_Statue_InspectOrigin",
                zh[AsfrSolidificationRules.SourceCatalystKey], "卧室", crowded.ObjectiveHistory.Count,
                Thing_AsfrLivingStatue.MaxHistoryEntries);
            string crowdedOriginEn = Localized(en, "MEASFR_Statue_InspectOrigin",
                en[AsfrSolidificationRules.SourceCatalystKey], "bedroom", crowded.ObjectiveHistory.Count,
                Thing_AsfrLivingStatue.MaxHistoryEntries);
            string crowdedInspectZh = RenderStatueInspect(zh, sampleCoreZh, artTitleZh, crowdedOriginZh, crowdedSelected);
            string crowdedInspectEn = RenderStatueInspect(en, sampleCoreEn, artTitleEn, crowdedOriginEn, crowdedSelected);
            string expectedCrowdedZh = string.Join(Environment.NewLine, new[]
            {
                "材质：大理石｜美观：49",
                "铭文：《静默的大理石像：R4履历测试》",
                "封存来源：固化催化液（地点：卧室）｜近期记录：24 条（保留最近 24 条）。",
                "履历：",
                "  - 物化封存，成为了一尊活体雕像。",
                "  - 离开了这片土地。",
                "  - 后来又回到了地上。",
                "  - 曾有人驻足观看。"
            });
            string expectedCrowdedEn = string.Join(Environment.NewLine, new[]
            {
                "Material: marble | Beauty: 49",
                "Inscription: Stillness in marble: R4履历测试",
                "Origin: solidifying catalyst vial (bedroom) | Recent records: 24 (latest 24 kept).",
                "History:",
                "  - Was sealed into a living statue.",
                "  - Left this land.",
                "  - Later returned to the ground.",
                "  - Someone paused to look."
            });
            Check("r5_full_bilingual_text_after_thirty_observations_shows_protected_rows_and_one_summary",
                crowdedInspectZh == expectedCrowdedZh && crowdedInspectEn == expectedCrowdedEn,
                "zhLength=" + crowdedInspectZh.Length + " enLength=" + crowdedInspectEn.Length);

            string uidOriginZh = Localized(zh, "MEASFR_Statue_InspectOrigin",
                zh[AsfrSolidificationRules.SourceCatalystKey], "卧室", uidStatue.ObjectiveHistory.Count,
                Thing_AsfrLivingStatue.MaxHistoryEntries);
            string uidOriginEn = Localized(en, "MEASFR_Statue_InspectOrigin",
                en[AsfrSolidificationRules.SourceCatalystKey], "bedroom", uidStatue.ObjectiveHistory.Count,
                Thing_AsfrLivingStatue.MaxHistoryEntries);
            string uidInspectZhFirst = RenderStatueInspect(zh, sampleCoreZh, artTitleZh, uidOriginZh, uidFirst);
            string uidInspectZhSecond = RenderStatueInspect(zh, sampleCoreZh, artTitleZh, uidOriginZh, uidSecond);
            string uidInspectEnFirst = RenderStatueInspect(en, sampleCoreEn, artTitleEn, uidOriginEn, uidFirst);
            string uidInspectEnSecond = RenderStatueInspect(en, sampleCoreEn, artTitleEn, uidOriginEn, uidSecond);
            Check("r5_repeated_inspect_full_text_is_stable_and_hides_uid_while_uid_still_matches",
                uidInspectZhFirst == uidInspectZhSecond && uidInspectZhFirst == expectedSampleZh
                && uidInspectEnFirst == uidInspectEnSecond && uidInspectEnFirst == expectedSampleEn
                && !uidInspectZhFirst.Contains(uidSnapshot) && !uidInspectEnFirst.Contains(uidSnapshot)
                && uidStatue.StatueUid == "MEASFR-ST-19693-40544-9E63");
        }

        Console.WriteLine("[R4] 37-C static beauty invariants");
        {
            string statueXml = Path.Combine(dataRoot, "Defs", "Things", "Asfr_Statue.xml");
            string standXml = Path.Combine(dataRoot, "Defs", "Buildings", "Asfr_Buildings.xml");
            XDocument statueDoc = XDocument.Load(statueXml);
            XDocument standDoc = XDocument.Load(standXml);
            XElement statueDef = statueDoc.Descendants("ThingDef")
                .FirstOrDefault(e => (string)e.Element("defName") == "MEASFR_LivingStatue");
            XElement standDef = standDoc.Descendants("ThingDef")
                .FirstOrDefault(e => (string)e.Element("defName") == "MEASFR_LivingDisplayStand");
            Check("r4_beauty_defs_keep_stand_base_and_statue_base_separate_unchanged",
                statueDef != null && standDef != null
                && (string)statueDef.Element("statBases").Element("Beauty") == "35"
                && (string)standDef.Element("statBases").Element("Beauty") == "5"
                && (string)statueDef.Element("thingClass") == "MindExpansion.ASFR.Thing_AsfrLivingStatue");
            string patches = File.ReadAllText(Path.Combine(
                Environment.CurrentDirectory,
                "MindExpansion_ASFR",
                "Source",
                "MindExpansion.ASFR",
                "Patches",
                "AsfrPatches.cs"));
            int standGuard = patches.IndexOf(
                "stand != null && stand.HasDisplayedSealedPawn && !stand.HasDisplayedStatue",
                StringComparison.Ordinal);
            Check("r4_beauty_patch_adds_legacy_bonus_only_when_no_materialized_statue",
                standGuard >= 0
                && patches.Substring(standGuard, Math.Min(500, patches.Length - standGuard))
                    .Contains("__result += stand.GetDisplayedBeautyBonus();"));
        }
    }

    private static AsfrStatueHistoryEntry HistoryEntry(int tick, string key, string actor)
    {
        return new AsfrStatueHistoryEntry
        {
            tick = tick,
            eventKey = key,
            actorLabel = actor ?? string.Empty,
            locationLabel = string.Empty,
            detail = string.Empty
        };
    }

    private static Thing_AsfrLivingStatue MakeOfflineStatue()
    {
        Thing_AsfrLivingStatue statue =
            (Thing_AsfrLivingStatue)RuntimeHelpers.GetUninitializedObject(typeof(Thing_AsfrLivingStatue));
        SetPrivateField(statue, "objectiveHistory", new List<AsfrStatueHistoryEntry>());
        SetPrivateField(statue, "milestoneHistory", new List<AsfrStatueHistoryEntry>());
        SetPrivateField(statue, "pendingExperience", new AsfrStatuePendingExperienceSummary());
        return statue;
    }

    private static void SetPrivateField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field == null)
        {
            throw new MissingFieldException(target.GetType().FullName, name);
        }

        field.SetValue(target, value);
    }

    private static void EnsureOfflineTickSource()
    {
        BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        FieldInfo gameField = typeof(Verse.Current).GetField("gameInt", flags);
        if (gameField == null)
        {
            throw new MissingFieldException("Verse.Current.gameInt");
        }

        if (gameField.GetValue(null) == null)
        {
            gameField.SetValue(null, RuntimeHelpers.GetUninitializedObject(typeof(Verse.Game)));
        }
    }

    private static string SnapshotPending(AsfrStatuePendingExperienceSummary summary)
    {
        return "count=" + summary.TotalCount.ToString(CultureInfo.InvariantCulture)
            + ",intensity=" + summary.TotalIntensity.ToString("R", CultureInfo.InvariantCulture)
            + ",mask=" + summary.PerceivedKindMask.ToString(CultureInfo.InvariantCulture)
            + ",buckets=" + summary.buckets.Count.ToString(CultureInfo.InvariantCulture);
    }

    private static AsfrDwellVisitState FindVisit(AsfrDwellVisitTracker tracker, int visitorId)
    {
        for (int i = 0; i < tracker.ActiveVisits.Count; i++)
        {
            AsfrDwellVisitState state = tracker.ActiveVisits[i];
            if (state != null && state.visitorThingId == visitorId)
            {
                return state;
            }
        }

        return null;
    }

    private static AsfrDwellVisitTracker CloneForColdLoad(AsfrDwellVisitTracker source)
    {
        AsfrDwellVisitTracker copy = new AsfrDwellVisitTracker();
        BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo exhibitField = typeof(AsfrDwellVisitTracker).GetField("exhibitUid", flags);
        FieldInfo visitsField = typeof(AsfrDwellVisitTracker).GetField("activeVisits", flags);
        if (exhibitField == null || visitsField == null)
        {
            throw new MissingMemberException("AsfrDwellVisitTracker persisted fields changed");
        }

        exhibitField.SetValue(copy, source.ExhibitUid);
        var saved = (IEnumerable<AsfrDwellVisitState>)visitsField.GetValue(source);
        var copied = new List<AsfrDwellVisitState>();
        foreach (AsfrDwellVisitState state in saved)
        {
            if (state == null)
            {
                copied.Add(null);
                continue;
            }

            copied.Add(new AsfrDwellVisitState
            {
                visitorThingId = state.visitorThingId,
                validSamples = state.validSamples,
                recordedInCurrentVisit = state.recordedInCurrentVisit
            });
        }
        visitsField.SetValue(copy, copied);
        InvokeNormalizeAfterLoad(copy);
        return copy;
    }

    private static void InvokeNormalizeAfterLoad(AsfrDwellVisitTracker tracker)
    {
        MethodInfo normalize = typeof(AsfrDwellVisitTracker).GetMethod(
            "NormalizeAfterLoad",
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (normalize == null)
        {
            throw new MissingMethodException("AsfrDwellVisitTracker.NormalizeAfterLoad");
        }

        normalize.Invoke(tracker, null);
    }

    private static object GetPrivateField(object target, string name)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field == null)
        {
            throw new MissingFieldException(target.GetType().FullName, name);
        }

        return field.GetValue(target);
    }

    private static string[] KeysOf(IList<AsfrStatueHistoryEntry> entries)
    {
        string[] keys = new string[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            keys[i] = entries[i] == null ? string.Empty : entries[i].eventKey;
        }

        return keys;
    }

    private static bool SameEntrySequence(IList<AsfrStatueHistoryEntry> left, IList<AsfrStatueHistoryEntry> right)
    {
        if (left == null || right == null || left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            AsfrStatueHistoryEntry a = left[i];
            AsfrStatueHistoryEntry b = right[i];
            if (!ReferenceEquals(a, b))
            {
                return false;
            }

            if (a == null)
            {
                continue;
            }

            if (a.tick != b.tick
                || a.eventKey != b.eventKey
                || a.actorLabel != b.actorLabel
                || a.locationLabel != b.locationLabel
                || a.detail != b.detail)
            {
                return false;
            }
        }

        return true;
    }

    private static int[] PlaceholderIndexes(string template)
    {
        MatchCollection matches = Regex.Matches(template ?? string.Empty, @"\{(\d+)\}");
        int[] indexes = new int[matches.Count];
        for (int i = 0; i < matches.Count; i++)
        {
            indexes[i] = int.Parse(matches[i].Groups[1].Value, CultureInfo.InvariantCulture);
        }

        return indexes;
    }

    private static string Localized(Dictionary<string, string> language, string key, params object[] args)
    {
        try
        {
            return string.Format(CultureInfo.InvariantCulture, language[key], args);
        }
        catch (FormatException)
        {
            // Keep the pre-fix red run observable instead of aborting the whole host check.
            return "<format-mismatch:" + key + ">" + language[key];
        }
    }

    private static string RenderStatueInspect(
        Dictionary<string, string> language,
        string coreLine,
        string artTitle,
        string originLine,
        IList<AsfrStatueHistoryEntry> selected)
    {
        StringBuilder sb = new StringBuilder();
        sb.Append(coreLine);
        if (!string.IsNullOrEmpty(artTitle))
        {
            sb.AppendLine();
            sb.Append(Localized(language, "MEASFR_Statue_InspectArt", artTitle));
        }

        sb.AppendLine();
        sb.Append(originLine);
        if (selected.Count > 0)
        {
            sb.AppendLine();
            sb.Append(language["MEASFR_Statue_History_Header"]);
            for (int i = 0; i < selected.Count; i++)
            {
                sb.AppendLine();
                sb.Append("  - ");
                sb.Append(language[selected[i].eventKey]);
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static string RenderStandInspect(
        Dictionary<string, string> language,
        string displayingLine,
        string recentLine,
        IList<AsfrStatueHistoryEntry> selected)
    {
        StringBuilder sb = new StringBuilder();
        sb.Append(displayingLine);
        sb.AppendLine();
        sb.Append(recentLine);
        if (selected.Count > 0)
        {
            sb.AppendLine();
            sb.Append(language["MEASFR_Statue_History_Header"]);
            for (int i = 0; i < selected.Count; i++)
            {
                sb.AppendLine();
                sb.Append("  - ");
                sb.Append(language[selected[i].eventKey]);
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static Dictionary<string, string> LoadLanguage(string path)
    {
        XDocument doc = XDocument.Load(path);
        return doc.Root.Elements()
            .Where(e => !string.IsNullOrEmpty(e.Name.LocalName))
            .GroupBy(e => e.Name.LocalName)
            .ToDictionary(g => g.Key, g => (string)g.First());
    }
}
