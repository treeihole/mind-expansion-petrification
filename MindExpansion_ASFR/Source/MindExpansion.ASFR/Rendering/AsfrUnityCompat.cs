using RimWorld;
using UnityEngine;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Cross-version Unity / Waylith compatibility helpers for RimWorld 1.6 and 1.7+.
    /// Avoids APIs missing or stub-warned in RimWorld 1.7's UnityStubs layer while
    /// preserving identical behavior on RimWorld 1.6.
    /// </summary>
    internal static class AsfrUnityCompat
    {
        private static readonly bool IsRimWorld17OrNewer =
            VersionControl.CurrentMajor > 1
            || (VersionControl.CurrentMajor == 1 && VersionControl.CurrentMinor >= 7);

        /// <summary>
        /// Replacement for <c>Matrix4x4.ValidTRS()</c>, which is absent in RimWorld 1.7's
        /// UnityStubs.dll. Validates finite elements, affine bottom row (0, 0, 0, 1),
        /// non-degenerate basis columns, and non-zero upper-3x3 determinant so subsequent
        /// <c>inverse</c> and <c>rotation</c> accesses are safe on both 1.6 and 1.7+.
        /// </summary>
        internal static bool IsValidTrs(Matrix4x4 m)
        {
            if (!IsFinite(m.m00) || !IsFinite(m.m01) || !IsFinite(m.m02) || !IsFinite(m.m03)
                || !IsFinite(m.m10) || !IsFinite(m.m11) || !IsFinite(m.m12) || !IsFinite(m.m13)
                || !IsFinite(m.m20) || !IsFinite(m.m21) || !IsFinite(m.m22) || !IsFinite(m.m23)
                || !IsFinite(m.m30) || !IsFinite(m.m31) || !IsFinite(m.m32) || !IsFinite(m.m33))
            {
                return false;
            }

            if (Mathf.Abs(m.m30) > 1e-5f
                || Mathf.Abs(m.m31) > 1e-5f
                || Mathf.Abs(m.m32) > 1e-5f
                || Mathf.Abs(m.m33 - 1f) > 1e-5f)
            {
                return false;
            }

            float c0Sq = m.m00 * m.m00 + m.m10 * m.m10 + m.m20 * m.m20;
            float c1Sq = m.m01 * m.m01 + m.m11 * m.m11 + m.m21 * m.m21;
            float c2Sq = m.m02 * m.m02 + m.m12 * m.m12 + m.m22 * m.m22;
            if (c0Sq <= 1e-10f || c1Sq <= 1e-10f || c2Sq <= 1e-10f)
            {
                return false;
            }

            float det = m.m00 * (m.m11 * m.m22 - m.m12 * m.m21)
                - m.m01 * (m.m10 * m.m22 - m.m12 * m.m20)
                + m.m02 * (m.m10 * m.m21 - m.m11 * m.m20);
            return IsFinite(det) && Mathf.Abs(det) > 1e-7f;
        }

        /// <summary>
        /// Sets <see cref="HideFlags.HideAndDontSave"/> on RimWorld 1.6, and skips it on
        /// RimWorld 1.7+ where <c>UnityStubs.UnityEngine.Object.set_hideFlags</c> is a
        /// no-op stub that emits a warning log.
        /// </summary>
        internal static void MarkHideAndDontSave(UnityEngine.Object obj)
        {
            if (obj == null || IsRimWorld17OrNewer)
            {
                return;
            }

            obj.hideFlags = HideFlags.HideAndDontSave;
        }

        private static bool IsFinite(float v)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v);
        }
    }
}
