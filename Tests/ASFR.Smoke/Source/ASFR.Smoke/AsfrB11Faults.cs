using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MindExpansion;
using Verse;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>Marker exception only thrown by the B1-1 (B11) live test switches.</summary>
    public sealed class B11InjectedFaultException : Exception
    {
        public readonly string CaseId;
        public readonly string InjectionPoint;

        public B11InjectedFaultException(string caseId, string injectionPoint, string detail)
            : base("B11_INJECTED case=" + caseId + " point=" + injectionPoint + " " + detail)
        {
            CaseId = caseId;
            InjectionPoint = injectionPoint;
        }
    }

    /// <summary>
    /// Test-assembly-only Harmony bridge for the B1-1 acceptance cases. Installed only by
    /// AsfrB11Runner.Begin (live -me-asfr-b11); never armed in cold-read, M33 or old Smoke
    /// runs. Every prefix is inert unless its one-shot arm flag matches the exact target.
    /// These are test patches only: no test hook is added to production code.
    /// </summary>
    internal static class AsfrB11Faults
    {
        private const string HarmonyId = "xp.mindexpansion.asfr.b11.live";

        private static Harmony harmony;
        private static readonly List<MethodBase> patchedTargets = new List<MethodBase>();

        public static bool F5aAvailable;
        public static string F5aUnavailable = "not-installed";
        public static bool F5bAvailable;
        public static string F5bUnavailable = "not-installed";
        public static bool F6aAvailable;
        public static string F6aUnavailable = "not-installed";
        public static string F6aInjectionPoint = "SelectMemoryDefName";
        public static bool F6bAvailable;
        public static string F6bUnavailable = "not-installed";
        public static string F6bInjectionPoint = "Comp_MindExpansion.ProcessExperienceFollowUpEntry";
        public static bool F7aAvailable;
        public static string F7aUnavailable = "not-installed";
        public static bool F7bAvailable;
        public static string F7bUnavailable = "not-installed";
        public static bool F8Available;
        public static string F8Unavailable = "not-installed";
        public static bool F5cAvailable;
        public static string F5cUnavailable = "not-installed";
        public static bool F6cAvailable;
        public static string F6cUnavailable = "not-installed";
        public static bool F8xAvailable;
        public static string F8xUnavailable = "not-installed";

        public static int F5aHits;
        public static int F5bHits;
        public static int F6aHits;
        public static int F6bHits;
        public static int F7aHits;
        public static int F7bHits;
        public static int F8Hits;
        public static int F5cHits;
        public static int F6cHits;
        public static int F8xHits;

        private static bool f5aArmed;
        private static int f5aTargetId = -1;
        private static string f5aTargetUid = string.Empty;

        private static bool f5bArmed;
        private static Comp_AsfrSocialExperience f5bTargetSocial;
        private static int f5bTargetPawnId = -1;

        private static bool f6aArmed;
        private static Comp_MindExpansion f6aTargetCore;
        private static string f6aExpectedSource = string.Empty;
        private static string f6aExpectedDedupe = string.Empty;
        private static int f6aGuardDepth;
        private static Comp_MindExpansion f6aGuardCore;
        private static MindExpansionExperienceRequest f6aGuardRequest;

        private static bool f6bArmed;
        private static Comp_MindExpansion f6bTargetCore;
        private static string f6bExpectedDedupe = string.Empty;

        private static bool f7aArmed;
        private static int f7aOwnerId = -1;
        private static int f7aVisitorId = -1;

        private static bool f7bArmed;
        private static Comp_AsfrSocialExperience f7bTargetSocial;
        private static int f7bRescuerId = -1;

        private static bool f8Armed;
        private static bool f8Hold;
        private static Comp_AsfrSocialExperience f8TargetSocial;
        private static int f8TargetId = -1;

        private static bool f5cArmed;
        private static Comp_AsfrSocialExperience f5cTargetSocial;
        private static int f5cTargetPawnId = -1;

        private static bool f6cArmed;
        private static string f6cKeyPrefix = string.Empty;
        private static bool f8xArmed;
        private static Comp_AsfrSocialExperience f8xTarget;
        private static int f8xOwnerId = -1;

        public static void Install()
        {
            if (harmony != null)
            {
                Uninstall();
            }

            patchedTargets.Clear();
            harmony = new Harmony(HarmonyId);
            F5aHits = 0;
            F5bHits = 0;
            F6aHits = 0;
            F6bHits = 0;
            F7aHits = 0;
            F7bHits = 0;
            F8Hits = 0;
            F5cHits = 0;
            F6cHits = 0;
            F8xHits = 0;
            DisarmAll();
            InstallF5a();
            InstallF5b();
            InstallF6a();
            InstallF6b();
            InstallF7a();
            InstallF7b();
            InstallF8();
            InstallF5c();
            InstallF6c();
            InstallF8x();
        }

        public static void Uninstall()
        {
            DisarmAll();
            if (harmony != null)
            {
                for (int i = 0; i < patchedTargets.Count; i++)
                {
                    try
                    {
                        harmony.Unpatch(patchedTargets[i], HarmonyPatchType.All, harmony.Id);
                    }
                    catch
                    {
                    }
                }
            }

            patchedTargets.Clear();
            harmony = null;
        }

        private static void InstallF5a()
        {
            F5aAvailable = false;
            F5aUnavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Thing_AsfrLivingStatue),
                nameof(Thing_AsfrLivingStatue.SnapshotPendingExperience));
            string error;
            if (target == null)
            {
                F5aUnavailable = "targetMissing:SnapshotPendingExperience";
                return;
            }

            if (!TryPatch(target, "F5aSnapshotPrefix", null, out error))
            {
                F5aUnavailable = error;
                return;
            }

            F5aAvailable = true;
        }

        private static void InstallF5b()
        {
            F5bAvailable = false;
            F5bUnavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Comp_AsfrSocialExperience),
                "AdvanceStatuePendingHandoffInternal");
            string error;
            if (target == null)
            {
                F5bUnavailable = "targetMissing:AdvanceStatuePendingHandoffInternal";
                return;
            }

            if (!TryPatch(target, "F5bAdvancePrefix", null, out error))
            {
                F5bUnavailable = error;
                return;
            }

            F5bAvailable = true;
        }

        private static void InstallF6a()
        {
            F6aAvailable = false;
            F6aUnavailable = "none";
            MethodInfo record = AccessTools.Method(
                typeof(Comp_MindExpansion),
                "RecordExperience",
                new[] { typeof(MindExpansionExperienceRequest) });
            if (record == null)
            {
                F6aUnavailable = "targetMissing:RecordExperience";
                return;
            }

            string guardError;
            if (!TryPatch(record, "F6aRecordGuardPrefix", "F6aRecordGuardFinalizer", out guardError))
            {
                F6aUnavailable = "recordGuardPatchFailed:" + guardError;
                return;
            }

            MethodInfo select = AccessTools.Method(
                typeof(MindExpansionExperienceRules),
                nameof(MindExpansionExperienceRules.SelectMemoryDefName));
            string selectError = "targetMissing";
            if (select == null || !TryPatch(select, "F6aSelectPrefix", null, out selectError))
            {
                F6aUnavailable = "selectPatchFailed:" + selectError;
                return;
            }

            F6aAvailable = true;
        }

        private static void InstallF6b()
        {
            F6bAvailable = false;
            F6bUnavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Comp_MindExpansion),
                "ProcessExperienceFollowUpEntry");
            string error;
            if (target == null)
            {
                F6bUnavailable = "targetMissing:ProcessExperienceFollowUpEntry";
                return;
            }

            if (!TryPatch(target, "F6bFollowUpPrefix", null, out error))
            {
                F6bUnavailable = error;
                return;
            }

            F6bAvailable = true;
        }

        private static void InstallF7a()
        {
            F7aAvailable = false;
            F7aUnavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Comp_AsfrSocialExperience),
            "EvaluateHandoffImpressionReaction");
            string error;
            if (target == null)
            {
            F7aUnavailable = "targetMissing:EvaluateHandoffImpressionReaction";
                return;
            }

            if (!TryPatch(target, "F7aEvaluatePrefix", null, out error))
            {
                F7aUnavailable = error;
                return;
            }

            F7aAvailable = true;
        }

        private static void InstallF7b()
        {
            F7bAvailable = false;
            F7bUnavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Comp_AsfrSocialExperience),
                "UpsertImpression");
            string error;
            if (target == null)
            {
                F7bUnavailable = "targetMissing:UpsertImpression";
                return;
            }

            if (!TryPatch(target, "F7bUpsertPrefix", null, out error))
            {
                F7bUnavailable = error;
                return;
            }

            F7bAvailable = true;
        }

        private static void InstallF8()
        {
            F8Available = false;
            F8Unavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Comp_AsfrSocialExperience),
                "ShowPendingStatueFeedback");
            string error;
            if (target == null)
            {
                F8Unavailable = "targetMissing:ShowPendingStatueFeedback";
                return;
            }

            if (!TryPatch(target, "F8ShowPrefix", null, out error))
            {
                F8Unavailable = error;
                return;
            }

            F8Available = true;
        }

        private static void InstallF5c()
        {
            F5cAvailable = false;
            F5cUnavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Comp_AsfrSocialExperience),
                "ConfirmStatuePendingHandoff");
            string error;
            if (target == null)
            {
                F5cUnavailable = "targetMissing:ConfirmStatuePendingHandoff";
                return;
            }

            if (!TryPatch(target, "F5cConfirmPrefix", null, out error))
            {
                F5cUnavailable = error;
                return;
            }

            F5cAvailable = true;
        }

        private static void InstallF6c()
        {
            F6cAvailable = false;
            F6cUnavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Comp_MindExpansion),
                "ProcessExperienceFollowUpEntry");
            string error;
            if (target == null)
            {
                F6cUnavailable = "targetMissing:ProcessExperienceFollowUpEntry";
                return;
            }

            if (!TryPatch(target, "F6cFollowUpPrefix", null, out error))
            {
                F6cUnavailable = error;
                return;
            }

            F6cAvailable = true;
        }

        private static void InstallF8x()
        {
            F8xAvailable = false;
            F8xUnavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Comp_AsfrSocialExperience),
                "ShowPendingStatueFeedback");
            string error;
            if (target == null)
            {
                F8xUnavailable = "targetMissing:ShowPendingStatueFeedback";
                return;
            }

            if (!TryPatch(target, "F8xShowPrefix", null, out error))
            {
                F8xUnavailable = error;
                return;
            }

            F8xAvailable = true;
        }

        private static bool TryPatch(
            MethodBase target,
            string prefixName,
            string finalizerName,
            out string error)
        {
            error = "none";
            try
            {
                MethodInfo prefix = AccessTools.Method(typeof(AsfrB11Faults), prefixName);
                if (prefix == null)
                {
                    error = "prefixMissing:" + prefixName;
                    return false;
                }

                HarmonyMethod prefixMethod = new HarmonyMethod(prefix);
                prefixMethod.priority = Priority.First;
                HarmonyMethod finalizerMethod = null;
                if (!string.IsNullOrEmpty(finalizerName))
                {
                    MethodInfo finalizer = AccessTools.Method(typeof(AsfrB11Faults), finalizerName);
                    if (finalizer == null)
                    {
                        error = "finalizerMissing:" + finalizerName;
                        return false;
                    }

                    finalizerMethod = new HarmonyMethod(finalizer);
                }

                harmony.Patch(target, prefix: prefixMethod, finalizer: finalizerMethod);
                patchedTargets.Add(target);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ":" + ex.Message;
                return false;
            }
        }

        public static void DisarmAll()
        {
            f5aArmed = false;
            f5aTargetId = -1;
            f5aTargetUid = string.Empty;
            f5bArmed = false;
            f5bTargetSocial = null;
            f5bTargetPawnId = -1;
            f6aArmed = false;
            f6aTargetCore = null;
            f6aExpectedSource = string.Empty;
            f6aExpectedDedupe = string.Empty;
            f6aGuardDepth = 0;
            f6aGuardCore = null;
            f6aGuardRequest = null;
            f6bArmed = false;
            f6bTargetCore = null;
            f6bExpectedDedupe = string.Empty;
            f7aArmed = false;
            f7aOwnerId = -1;
            f7aVisitorId = -1;
            f7bArmed = false;
            f7bTargetSocial = null;
            f7bRescuerId = -1;
            f8Armed = false;
            f8Hold = false;
            f8TargetSocial = null;
            f8TargetId = -1;
            f5cArmed = false;
            f5cTargetSocial = null;
            f5cTargetPawnId = -1;
            f6cArmed = false;
            f6cKeyPrefix = string.Empty;
            f8xArmed = false;
            f8xTarget = null;
            f8xOwnerId = -1;
        }

        public static void ArmF5c(Comp_AsfrSocialExperience social, int pawnId)
        {
            F5cHits = 0;
            f5cTargetSocial = social;
            f5cTargetPawnId = pawnId;
            f5cArmed = social != null && pawnId >= 0;
        }

        public static void ArmF6c(string keyPrefix)
        {
            F6cHits = 0;
            f6cKeyPrefix = keyPrefix ?? string.Empty;
            f6cArmed = !string.IsNullOrEmpty(f6cKeyPrefix);
        }

        public static void DisarmF6c()
        {
            f6cArmed = false;
            f6cKeyPrefix = string.Empty;
        }

        public static void ArmF8x(Comp_AsfrSocialExperience social, int ownerId)
        {
            F8xHits = 0;
            f8xTarget = social;
            f8xOwnerId = ownerId;
            f8xArmed = social != null && ownerId >= 0;
        }

        public static void ArmF5a(int targetId, string statueUid)
        {
            F5aHits = 0;
            f5aTargetId = targetId;
            f5aTargetUid = statueUid ?? string.Empty;
            f5aArmed = !string.IsNullOrEmpty(f5aTargetUid);
        }

        public static void ArmF5b(Comp_AsfrSocialExperience social, int pawnId)
        {
            F5bHits = 0;
            f5bTargetSocial = social;
            f5bTargetPawnId = pawnId;
            f5bArmed = social != null && pawnId >= 0;
        }

        public static void ArmF6a(
            Comp_MindExpansion targetCore,
            string expectedSource,
            string expectedDedupe)
        {
            F6aHits = 0;
            f6aTargetCore = targetCore;
            f6aExpectedSource = expectedSource ?? string.Empty;
            f6aExpectedDedupe = expectedDedupe ?? string.Empty;
            f6aGuardDepth = 0;
            f6aGuardCore = null;
            f6aGuardRequest = null;
            f6aArmed = targetCore != null
                && !string.IsNullOrEmpty(f6aExpectedDedupe);
        }

        public static void ArmF6b(Comp_MindExpansion targetCore, string expectedDedupe)
        {
            F6bHits = 0;
            f6bTargetCore = targetCore;
            f6bExpectedDedupe = expectedDedupe ?? string.Empty;
            f6bArmed = targetCore != null && !string.IsNullOrEmpty(f6bExpectedDedupe);
        }

        public static void ArmF7a(int ownerId, int visitorId)
        {
            F7aHits = 0;
            f7aOwnerId = ownerId;
            f7aVisitorId = visitorId;
            f7aArmed = ownerId >= 0 && visitorId >= 0;
        }

        public static void ArmF7b(Comp_AsfrSocialExperience social, int rescuerId)
        {
            F7bHits = 0;
            f7bTargetSocial = social;
            f7bRescuerId = rescuerId;
            f7bArmed = social != null && rescuerId >= 0;
        }

        public static void ArmF8(Comp_AsfrSocialExperience targetSocial, int ownerId)
        {
            F8Hits = 0;
            f8TargetSocial = targetSocial;
            f8TargetId = ownerId;
            f8Armed = targetSocial != null && ownerId >= 0;
            f8Hold = f8Armed;
        }

        public static void ReleaseF8Hold()
        {
            f8Armed = false;
            f8Hold = false;
            f8TargetSocial = null;
            f8TargetId = -1;
        }

        private static void ReportAndThrow(string caseId, string point, string detail)
        {
            B11InjectedFaultException fault = new B11InjectedFaultException(caseId, point, detail);
            try
            {
                AsfrB11Runner.OnFaultHit(caseId, point, fault.GetType().Name);
            }
            catch (Exception snapshotError)
            {
                try
                {
                    AsfrB11Runner.OnFaultSnapshotFailure(caseId, snapshotError);
                }
                catch
                {
                }
            }

            throw fault;
        }

        private static void F5aSnapshotPrefix(Thing_AsfrLivingStatue __instance)
        {
            if (!f5aArmed
                || __instance == null
                || __instance.OriginalPawnId != f5aTargetId
                || !string.Equals(__instance.StatueUid, f5aTargetUid, StringComparison.Ordinal))
            {
                return;
            }

            f5aArmed = false;
            F5aHits++;
            ReportAndThrow("F5A", "SnapshotPendingExperience", "pre-release-snapshot-prefix");
        }

        private static void F5bAdvancePrefix(
            Comp_AsfrSocialExperience __instance,
            string __0,
            int __1)
        {
            if (!f5bArmed
                || __instance == null
                || !ReferenceEquals(__instance, f5bTargetSocial)
                || __1 != f5bTargetPawnId)
            {
                return;
            }

            f5bArmed = false;
            F5bHits++;
            ReportAndThrow("F5B", "AdvanceStatuePendingHandoff", "physical-recovery-started-before-first-psychological-stage");
        }

        private static bool F6aRequestMatches(MindExpansionExperienceRequest request)
        {
            return request != null
                && string.Equals(request.SourceId, f6aExpectedSource, StringComparison.Ordinal)
                && string.Equals(request.DedupeKey, f6aExpectedDedupe, StringComparison.Ordinal);
        }

        private static void F6aRecordGuardPrefix(
            Comp_MindExpansion __instance,
            MindExpansionExperienceRequest __0)
        {
            if (!f6aArmed
                || __instance == null
                || !ReferenceEquals(__instance, f6aTargetCore)
                || !F6aRequestMatches(__0))
            {
                return;
            }

            if (f6aGuardDepth == 0)
            {
                f6aGuardCore = __instance;
                f6aGuardRequest = __0;
            }

            f6aGuardDepth++;
        }

        private static void F6aRecordGuardFinalizer(
            Comp_MindExpansion __instance,
            MindExpansionExperienceRequest __0,
            Exception __exception)
        {
            if (f6aGuardDepth <= 0)
            {
                return;
            }

            if (ReferenceEquals(f6aGuardCore, __instance)
                && ReferenceEquals(f6aGuardRequest, __0))
            {
                f6aGuardDepth--;
                if (f6aGuardDepth == 0)
                {
                    f6aGuardCore = null;
                    f6aGuardRequest = null;
                    f6aArmed = false;
                }
            }
        }

        private static void F6aSelectPrefix(MindExpansionExperienceRequest __0)
        {
            if (!f6aArmed
                || f6aGuardDepth <= 0
                || !ReferenceEquals(f6aGuardCore, f6aTargetCore)
                || !ReferenceEquals(f6aGuardRequest, __0)
                || !F6aRequestMatches(__0))
            {
                return;
            }

            f6aArmed = false;
            F6aHits++;
            ReportAndThrow("F6A", "SelectMemoryDefName", "pre-commit-memory-selection");
        }

        private static void F6bFollowUpPrefix(
            Comp_MindExpansion __instance,
            MindExpansionExperienceFollowUp __0)
        {
            if (!f6bArmed
                || __instance == null
                || !ReferenceEquals(__instance, f6bTargetCore)
                || __0 == null
                || !string.Equals(__0.Key, f6bExpectedDedupe, StringComparison.Ordinal))
            {
                return;
            }

            f6bArmed = false;
            F6bHits++;
            ReportAndThrow("F6B", "ProcessExperienceFollowUpEntry", "numeric-commit-done-before-mood-and-social-effects");
        }

        private static void F7aEvaluatePrefix(
            Pawn __0,
            Pawn __1,
            AsfrStatuePendingHandoff __2,
            AsfrStatueHandoffImpression __3)
        {
            if (!f7aArmed
                || F7aHits != 0
                || __0 == null
                || __1 == null
                || __0.thingIDNumber != f7aOwnerId
                || __1.thingIDNumber != f7aVisitorId
                || __3 == null
                || __3.role != (int)AsfrImpressionRole.Contact
                || __2 == null)
            {
                return;
            }

            f7aArmed = false;
            F7aHits++;
            ReportAndThrow("F7A", "EvaluateHandoffImpressionReaction", "core-applied-feedback-queued-before-first-impression");
        }

        private static void F7bUpsertPrefix(
            Comp_AsfrSocialExperience __instance,
            Pawn __0)
        {
            if (!f7bArmed
                || __instance == null
                || !ReferenceEquals(__instance, f7bTargetSocial)
                || __0 == null
                || __0.thingIDNumber != f7bRescuerId)
            {
                return;
            }

            f7bArmed = false;
            F7bHits++;
            ReportAndThrow("F7B", "UpsertImpression", "after-primary-impression-before-second-rescuer-impression");
        }

        private static bool F8ShowPrefix(
            Comp_AsfrSocialExperience __instance,
            Pawn owner)
        {
            if (!f8Armed
                || !f8Hold
                || __instance == null
                || !ReferenceEquals(__instance, f8TargetSocial)
                || owner == null
                || owner.thingIDNumber != f8TargetId)
            {
                return true;
            }

            F8Hits++;
            try
            {
                AsfrB11Runner.OnF8SuppressionHit(owner);
            }
            catch
            {
            }

            return false;
        }

        /// <summary>F5C: make ConfirmStatuePendingHandoff return false for the target while
        /// armed (both the job's first call and its immediate re-prepare fallback call), so
        /// the job must not ignore the result and the tick self-heal must finish the record.</summary>
        private static bool F5cConfirmPrefix(
            Comp_AsfrSocialExperience __instance,
            string __0,
            int __1,
            ref bool __result)
        {
            if (!f5cArmed
                || __instance == null
                || !ReferenceEquals(__instance, f5cTargetSocial)
                || __1 != f5cTargetPawnId)
            {
                return true;
            }

            F5cHits++;
            try
            {
                AsfrB11Runner.OnFaultHit("F5C", "ConfirmStatuePendingHandoff", "forced-false");
            }
            catch
            {
            }

            __result = false;
            return false;
        }

        /// <summary>F6C: batch capacity probe. Throws at the separated follow-up entry for any
        /// key starting with the armed prefix (used only by the component edge checks).</summary>
        private static void F6cFollowUpPrefix(
            Comp_MindExpansion __instance,
            MindExpansionExperienceFollowUp __0)
        {
            if (!f6cArmed || __0 == null || __0.Key == null
                || !__0.Key.StartsWith(f6cKeyPrefix, StringComparison.Ordinal))
            {
                return;
            }

            F6cHits++;
            throw new B11InjectedFaultException("EDGE-F6C", "ProcessExperienceFollowUpEntry", "batch-capacity-probe");
        }

        /// <summary>F8X edge probe: throw once from inside ShowPendingStatueFeedback (before it
        /// pops the queue / counts a shown message) to verify the pending entry is retained.</summary>
        private static void F8xShowPrefix(
            Comp_AsfrSocialExperience __instance,
            Pawn __0)
        {
            if (!f8xArmed
                || __instance == null
                || !ReferenceEquals(__instance, f8xTarget)
                || __0 == null
                || __0.thingIDNumber != f8xOwnerId)
            {
                return;
            }

            f8xArmed = false;
            F8xHits++;
            throw new B11InjectedFaultException("EDGE-F8X", "ShowPendingStatueFeedback", "message-display-throw");
        }
    }
}
