using System;
using Windows.Foundation.Metadata;
using Windows.System.Profile;

namespace CX_RAI.Services
{
    /// <summary>
    /// Centralizes device-family and Windows-build decisions that affect UI and packaged
    /// capabilities. Unknown families deliberately use the compatibility profile.
    /// </summary>
    public static class DeviceCompatibilityService
    {
        private const int Windows10Build = 10240;
        private const int Windows11Build = 22000;

        public static string DeviceFamily
        {
            get
            {
                try { return AnalyticsInfo.VersionInfo.DeviceFamily ?? string.Empty; }
                catch { return string.Empty; }
            }
        }

        public static ulong DeviceFamilyVersion
        {
            get
            {
                ulong version;
                return ulong.TryParse(AnalyticsInfo.VersionInfo.DeviceFamilyVersion, out version) ? version : 0;
            }
        }

        public static int WindowsBuildNumber => (int)((DeviceFamilyVersion >> 16) & 0xFFFF);

        public static bool IsWindowsMobile => string.Equals(DeviceFamily, "Windows.Mobile", StringComparison.OrdinalIgnoreCase);

        public static bool IsWindowsDesktop => string.Equals(DeviceFamily, "Windows.Desktop", StringComparison.OrdinalIgnoreCase);

        public static bool IsWindows10OrLaterDesktop => IsWindowsDesktop && WindowsBuildNumber >= Windows10Build;

        public static bool IsWindows11 => IsWindowsDesktop && WindowsBuildNumber >= Windows11Build;

        /// <summary>WP10 and unknown families use the old XAML-compatible UI.</summary>
        public static bool UseCompatibilityUi => !IsWindows10OrLaterDesktop;

        /// <summary>Windows 10/11 desktop uses the modern WinUI-style controls.</summary>
        public static bool UseDesktopWinUi => IsWindows10OrLaterDesktop;

        public static bool SupportsFullTrustProcess => UseDesktopWinUi &&
            ApiInformation.IsTypePresent("Windows.ApplicationModel.FullTrustProcessLauncher");

        public static string UiProfileName
        {
            get
            {
                if (IsWindowsMobile) return "wp10-compat";
                if (IsWindows11) return "desktop-winui11";
                if (IsWindows10OrLaterDesktop) return "desktop-winui10";
                return "compatibility";
            }
        }
    }
}
