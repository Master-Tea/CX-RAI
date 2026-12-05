using System;
using Windows.Storage;

namespace CX_RAI.Models
{
    // QA-only isolated stand-in for the production ServerConfig.
    // State lives in this QA package's own ApplicationData container only.
    internal static class ServerConfig
    {
        private const string EffectsKey = "QA_Windows11VisualEffectsEnabled";
        private const string MicaKey = "QA_Windows11MicaEffectEnabled";
        private const string OpacityKey = "QA_Windows11MicaOpacityMode";

        public static bool GetWindows11VisualEffectsEnabled()
        {
            object value = ApplicationData.Current.LocalSettings.Values[EffectsKey];
            if (value is bool) return (bool)value;
            ApplicationData.Current.LocalSettings.Values[EffectsKey] = true;
            return true;
        }

        public static bool GetWindows11MicaEffectEnabled()
        {
            object value = ApplicationData.Current.LocalSettings.Values[MicaKey];
            if (value is bool) return (bool)value;
            ApplicationData.Current.LocalSettings.Values[MicaKey] = true;
            return true;
        }

        public static string GetWindows11MicaOpacityMode()
        {
            string value = ApplicationData.Current.LocalSettings.Values[OpacityKey] as string;
            if (string.Equals(value, "low", StringComparison.Ordinal) ||
                string.Equals(value, "high", StringComparison.Ordinal) ||
                string.Equals(value, "medium", StringComparison.Ordinal))
                return value;
            ApplicationData.Current.LocalSettings.Values[OpacityKey] = "medium";
            return "medium";
        }

        public static void QaSetVisualEffectsEnabled(bool enabled)
        {
            ApplicationData.Current.LocalSettings.Values[EffectsKey] = enabled;
        }

        public static void QaSetMicaEffectEnabled(bool enabled)
        {
            ApplicationData.Current.LocalSettings.Values[MicaKey] = enabled;
        }

        public static void QaSetMicaOpacityMode(string mode)
        {
            ApplicationData.Current.LocalSettings.Values[OpacityKey] =
                (string.Equals(mode, "low", StringComparison.Ordinal) || string.Equals(mode, "high", StringComparison.Ordinal)) ? mode : "medium";
        }
    }
}