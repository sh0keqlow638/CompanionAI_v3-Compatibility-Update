using System;
using System.Reflection;
using System.Collections;
using Kingmaker.UnitLogic.Parts;

namespace CompanionAI_v3.GameInterface
{
    /// <summary>
    /// Accesses game members that changed between Rogue Trader builds.
    /// </summary>
    internal static class CompatibilityAPI
    {
        private static readonly PropertyInfo IsStoppedProperty =
            typeof(PartOverwatch).GetProperty("IsStopped", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly PropertyInfo LiveZoneProperty =
            typeof(PartOverwatch).GetProperty("LiveZone", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly PropertyInfo OverwatchAreaProperty =
            typeof(PartOverwatch).GetProperty("OverwatchArea", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        public static bool IsOverwatchActive(PartOverwatch part)
        {
            if (part == null) return false;

            if (IsStoppedProperty != null)
            {
                try
                {
                    return !(bool)IsStoppedProperty.GetValue(part, null);
                }
                catch
                {
                    // Fall through to the active-zone checks below.
                }
            }

            if (LiveZoneProperty != null)
            {
                try
                {
                    return LiveZoneProperty.GetValue(part, null) != null;
                }
                catch
                {
                    // Fall through to the area check below.
                }
            }

            if (OverwatchAreaProperty == null) return false;

            try
            {
                var area = OverwatchAreaProperty.GetValue(part, null) as IEnumerable;
                if (area == null) return false;

                var enumerator = area.GetEnumerator();
                try
                {
                    return enumerator.MoveNext();
                }
                finally
                {
                    (enumerator as IDisposable)?.Dispose();
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
