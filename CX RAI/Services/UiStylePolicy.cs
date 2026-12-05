using System;

namespace CX_RAI.Services
{
    public static class UiStylePolicy
    {
        public static bool IsValidPreference(string preference)
        {
            return preference == "system" || preference == "mdl2" || preference == "current";
        }

        public static string NormalizePreference(string preference, bool isWindows11)
        {
            if (!IsValidPreference(preference)) return "mdl2";
            return preference == "current" && !isWindows11 ? "mdl2" : preference;
        }

        public static string MigratePreference(string preference, bool isWindows11, bool? legacyVisualEffects)
        {
            if (IsValidPreference(preference)) return NormalizePreference(preference, isWindows11);
            return "mdl2";
        }

        public static bool UsesMdl2(string preference, bool isWindows11)
        {
            return !isWindows11 || NormalizePreference(preference, isWindows11) == "mdl2";
        }
    }
}
