using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MindExpansion;
using Verse;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// Marker exception thrown only by the B1-0 live test switches. The normal unseal job
    /// already owns the catch/log boundary, so this exception is deliberately not swallowed
    /// by the test prefix.
    /// </summary>
    public sealed class B10InjectedFaultException : Exception
    {
        public readonly string CaseId;
        public readonly string InjectionPoint;

        public B10InjectedFaultException(string caseId, string injectionPoint, string detail)
            : base("B10_INJECTED case=" + caseId + " point=" + injectionPoint + " " + detail)
        {
            CaseId = caseId;
            InjectionPoint = injectionPoint;
        }
    }

    /// <summary>
    /// Test-assembly-only Harmony bridge for the B1-0 fault cases. It is installed only by
    /// AsfrB10Runner.Begin (live -me-asfr-b10) and is never armed by M33, old Smoke or the
    /// B10 cold-read switch. Every prefix is inert unless its one-shot arm flag matches.
    /// </summary>
    internal static class AsfrB10Faults
    {
        private const string HarmonyId = "xp.mindexpansion.asfr.b10.live";

        private static Harmony harmony;
        private static readonly List<MethodBase> patchedTargets = new List<MethodBase>();

        public static bool F5Available;
        public static string F5Unavailable = "not-installed";
        public static bool F6Available;
        public static string F6Unavailable = "not-installed";
        public static string F6InjectionPoint = "UNKNOWN";
        public static bool F7Available;
        public static string F7Unavailable = "not-installed";
        public static bool F8Available;
        public static string F8Unavailable = "not-installed";

        public static int F5HitCount;
        public static int F6HitCount;
        public static int F7HitCount;
        public static int F8HitCount;

        private static bool f5Armed;
        private static int f5TargetId = -1;
        private static string f5TargetUid = string.Empty;

        private static bool f6Armed;
        private static Comp_MindExpansion f6TargetCore;
        private static int f6TargetId = -1;
        private static string f6TargetUid = string.Empty;
        private static string f6ExpectedSource = string.Empty;
        private static string f6ExpectedDedupe = string.Empty;
        private static int f6GuardDepth;
        private static Comp_MindExpansion f6GuardCore;
        private static MindExpansionExperienceRequest f6GuardRequest;

        private static bool f7Armed;
        private static int f7OwnerId = -1;
        private static int f7VisitorId = -1;

        private static bool f8Armed;
        private static bool f8Hold;
        private static Comp_AsfrSocialExperience f8TargetSocial;
        private static int f8TargetId = -1;

        public static void Install()
        {
            if (harmony != null)
            {
                Uninstall();
            }

            patchedTargets.Clear();
            harmony = new Harmony(HarmonyId);
            F5HitCount = 0;
            F6HitCount = 0;
            F7HitCount = 0;
            F8HitCount = 0;
            DisarmAll();
            InstallF5();
            InstallF6();
            InstallF7();
            InstallF8();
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
                        // Best-effort cleanup in a test-only runner. Continue removing our own
                        // other points; no other Harmony owner is touched.
                    }
                }
            }

            patchedTargets.Clear();
            harmony = null;
        }

        private static void InstallF5()
        {
            F5Available = false;
            F5Unavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Thing_AsfrLivingStatue),
                nameof(Thing_AsfrLivingStatue.SnapshotPendingExperience));
            string error;
            if (target == null)
            {
                F5Unavailable = "targetMissing:SnapshotPendingExperience";
                return;
            }

            if (!TryPatch(target, "F5SnapshotPrefix", null, out error))
            {
                F5Unavailable = error;
                return;
            }

            F5Available = true;
        }

        private static void InstallF6()
        {
            F6Available = false;
            F6InjectionPoint = "UNKNOWN";
            F6Unavailable = "none";

            MethodInfo record = AccessTools.Method(
                typeof(Comp_MindExpansion),
                "RecordExperience",
                new[] { typeof(MindExpansionExperienceRequest) });
            if (record == null)
            {
                F6Unavailable = "targetMissing:RecordExperience";
                return;
            }

            string guardError;
            if (!TryPatch(record, "F6RecordGuardPrefix", "F6RecordGuardFinalizer", out guardError))
            {
                F6Unavailable = "recordGuardPatchFailed:" + guardError;
                return;
            }

            string selectError = "targetMissing";
            MethodInfo select = AccessTools.Method(
                typeof(MindExpansionExperienceRules),
                nameof(MindExpansionExperienceRules.SelectMemoryDefName));
            if (select != null
                && TryPatch(select, "F6SelectPrefix", null, out selectError))
            {
                F6Available = true;
                F6InjectionPoint = "SelectMemoryDefName";
                return;
            }

            string grantError = "targetMissing";
            MethodInfo grant = AccessTools.Method(typeof(Comp_MindExpansion), "GrantExperienceMemory");
            if (grant != null
                && TryPatch(grant, "F6GrantPrefix", null, out grantError))
            {
                F6Available = true;
                F6InjectionPoint = "GrantExperienceMemory";
                return;
            }

            F6Unavailable = "bothUnavailable:select=" + selectError + ":grant=" + grantError;
        }

        private static void InstallF7()
        {
            F7Available = false;
            F7Unavailable = "none";
            MethodInfo target = AccessTools.Method(
                typeof(Comp_AsfrSocialExperience),
                "EvaluateSubjectiveReaction");
            string error;
            if (target == null)
            {
                F7Unavailable = "targetMissing:EvaluateSubjectiveReaction";
                return;
            }

            if (!TryPatch(target, "F7EvaluatePrefix", null, out error))
            {
                F7Unavailable = error;
                return;
            }

            F7Available = true;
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

        private static bool TryPatch(
            MethodBase target,
            string prefixName,
            string finalizerName,
            out string error)
        {
            error = "none";
            try
            {
                MethodInfo prefix = AccessTools.Method(typeof(AsfrB10Faults), prefixName);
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
                    MethodInfo finalizer = AccessTools.Method(typeof(AsfrB10Faults), finalizerName);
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
            f5Armed = false;
            f5TargetId = -1;
            f5TargetUid = string.Empty;
            f6Armed = false;
            f6TargetCore = null;
            f6TargetId = -1;
            f6TargetUid = string.Empty;
            f6ExpectedSource = string.Empty;
            f6ExpectedDedupe = string.Empty;
            f6GuardDepth = 0;
            f6GuardCore = null;
            f6GuardRequest = null;
            f7Armed = false;
            f7OwnerId = -1;
            f7VisitorId = -1;
            f8Armed = false;
            f8Hold = false;
            f8TargetSocial = null;
            f8TargetId = -1;
        }

        public static void ArmF5(int targetId, string statueUid)
        {
            F5HitCount = 0;
            f5TargetId = targetId;
            f5TargetUid = statueUid ?? string.Empty;
            f5Armed = !string.IsNullOrEmpty(f5TargetUid);
        }

        public static void ArmF6(
            Comp_MindExpansion targetCore,
            int targetId,
            string statueUid,
            string expectedSource,
            string expectedDedupe)
        {
            F6HitCount = 0;
            f6TargetCore = targetCore;
            f6TargetId = targetId;
            f6TargetUid = statueUid ?? string.Empty;
            f6ExpectedSource = expectedSource ?? string.Empty;
            f6ExpectedDedupe = expectedDedupe ?? string.Empty;
            f6GuardDepth = 0;
            f6GuardCore = null;
            f6GuardRequest = null;
            f6Armed = targetCore != null
                && !string.IsNullOrEmpty(f6ExpectedSource)
                && !string.IsNullOrEmpty(f6ExpectedDedupe);
        }

        public static void ArmF7(int ownerId, int visitorId)
        {
            F7HitCount = 0;
            f7OwnerId = ownerId;
            f7VisitorId = visitorId;
            f7Armed = ownerId >= 0 && visitorId >= 0;
        }

        public static void ArmF8(Comp_AsfrSocialExperience targetSocial, int ownerId)
        {
            F8HitCount = 0;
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

        private static void F5SnapshotPrefix(Thing_AsfrLivingStatue __instance)
        {
            if (!f5Armed
                || __instance == null
                || __instance.OriginalPawnId != f5TargetId
                || !string.Equals(__instance.StatueUid, f5TargetUid, StringComparison.Ordinal))
            {
                return;
            }

            f5Armed = false;
            F5HitCount++;
            B10InjectedFaultException fault = new B10InjectedFaultException(
                "F5",
                "SnapshotPendingExperience",
                "after-recovery-started-before-Receive");
            try
            {
                AsfrB10Runner.OnFaultHit(
                    "F5",
                    "SnapshotPendingExperience",
                    fault.GetType().Name,
                    __instance,
                    null,
                    null);
            }
            catch (Exception snapshotError)
            {
                try
                {
                    AsfrB10Runner.OnFaultSnapshotFailure("F5", snapshotError);
                }
                catch
                {
                }
            }

            throw fault;
        }

        private static bool F6RequestMatches(MindExpansionExperienceRequest request)
        {
            return request != null
                && string.Equals(request.SourceId, f6ExpectedSource, StringComparison.Ordinal)
                && string.Equals(request.DedupeKey, f6ExpectedDedupe, StringComparison.Ordinal);
        }

        private static void F6RecordGuardPrefix(
            Comp_MindExpansion __instance,
            MindExpansionExperienceRequest __0)
        {
            if (!f6Armed
                || __instance == null
                || !ReferenceEquals(__instance, f6TargetCore)
                || !F6RequestMatches(__0))
            {
                return;
            }

            if (f6GuardDepth == 0)
            {
                f6GuardCore = __instance;
                f6GuardRequest = __0;
            }

            f6GuardDepth++;
        }

        private static void F6RecordGuardFinalizer(
            Comp_MindExpansion __instance,
            MindExpansionExperienceRequest __0,
            Exception __exception)
        {
            if (f6GuardDepth <= 0)
            {
                return;
            }

            if (ReferenceEquals(f6GuardCore, __instance)
                && ReferenceEquals(f6GuardRequest, __0))
            {
                f6GuardDepth--;
                if (f6GuardDepth == 0)
                {
                    f6GuardCore = null;
                    f6GuardRequest = null;
                    // The arm window is this one RecordExperience call only: if it exits
                    // (rejected, duplicate, or the injected throw) without a later hit,
                    // never stay armed for a subsequent call in the same case. The
                    // exception itself is untouched (void finalizer cannot swallow it).
                    f6Armed = false;
                }
            }
        }

        private static void F6SelectPrefix(MindExpansionExperienceRequest __0)
        {
            if (!f6Armed
                || !string.Equals(F6InjectionPoint, "SelectMemoryDefName", StringComparison.Ordinal)
                || f6GuardDepth <= 0
                || !ReferenceEquals(f6GuardCore, f6TargetCore)
                || !ReferenceEquals(f6GuardRequest, __0)
                || !F6RequestMatches(__0))
            {
                return;
            }

            f6Armed = false;
            F6HitCount++;
            B10InjectedFaultException fault = new B10InjectedFaultException(
                "F6",
                "SelectMemoryDefName",
                "after-axes-established-before-memory-and-dedupe");
            try
            {
                AsfrB10Runner.OnFaultHit(
                    "F6",
                    "SelectMemoryDefName",
                    fault.GetType().Name,
                    null,
                    f6TargetCore,
                    __0);
            }
            catch (Exception snapshotError)
            {
                try
                {
                    AsfrB10Runner.OnFaultSnapshotFailure("F6", snapshotError);
                }
                catch
                {
                }
            }

            throw fault;
        }

        private static void F6GrantPrefix(Comp_MindExpansion __instance)
        {
            if (!f6Armed
                || !string.Equals(F6InjectionPoint, "GrantExperienceMemory", StringComparison.Ordinal)
                || f6GuardDepth <= 0
                || __instance == null
                || !ReferenceEquals(__instance, f6TargetCore)
                || !ReferenceEquals(f6GuardCore, f6TargetCore)
                || f6GuardRequest == null
                || !F6RequestMatches(f6GuardRequest))
            {
                return;
            }

            f6Armed = false;
            F6HitCount++;
            B10InjectedFaultException fault = new B10InjectedFaultException(
                "F6",
                "GrantExperienceMemory",
                "after-axes-established-before-memory-and-dedupe");
            try
            {
                AsfrB10Runner.OnFaultHit(
                    "F6",
                    "GrantExperienceMemory",
                    fault.GetType().Name,
                    null,
                    __instance,
                    f6GuardRequest);
            }
            catch (Exception snapshotError)
            {
                try
                {
                    AsfrB10Runner.OnFaultSnapshotFailure("F6", snapshotError);
                }
                catch
                {
                }
            }

            throw fault;
        }

        private static void F7EvaluatePrefix(
            Pawn __0,
            Pawn __1,
            AsfrVisitKind __2)
        {
            if (!f7Armed
                || F7HitCount != 0
                || __0 == null
                || __1 == null
                || __0.thingIDNumber != f7OwnerId
                || __1.thingIDNumber != f7VisitorId
                || __2 != AsfrVisitKind.Admire)
            {
                return;
            }

            f7Armed = false;
            F7HitCount++;
            B10InjectedFaultException fault = new B10InjectedFaultException(
                "F7",
                "EvaluateSubjectiveReaction",
                "after-core-success-and-asfr-settled-before-first-asfr-impression");
            try
            {
                AsfrB10Runner.OnFaultHit(
                    "F7",
                    "EvaluateSubjectiveReaction",
                    fault.GetType().Name,
                    null,
                    null,
                    null);
            }
            catch (Exception snapshotError)
            {
                try
                {
                    AsfrB10Runner.OnFaultSnapshotFailure("F7", snapshotError);
                }
                catch
                {
                }
            }

            throw fault;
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

            F8HitCount++;
            try
            {
                AsfrB10Runner.OnF8SuppressionHit(owner);
            }
            catch
            {
                // This is only test observation, never a product exception boundary. Returning
                // false still suppresses only this target's first-lucid feedback while armed.
            }

            return false;
        }
    }
}
