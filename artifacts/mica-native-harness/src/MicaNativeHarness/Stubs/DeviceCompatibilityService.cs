using System;
using Windows.Foundation.Metadata;
using Windows.System.Profile;

namespace CX_RAI.Services
{
    // QA-only isolated stand-in for the production DeviceCompatibilityService.
    // Real OS values are read for the native run; the override exists only to
    // exercise the service's unsupported-system boundary inside the QA package.
    internal static class DeviceCompatibilityService
    {
        private static readonly int RealWindowsBuildNumber = ReadWindowsBuildNumber();
        private static readonly string RealDeviceFamily = ReadDeviceFamily();

        public static int? QaBuildNumberOverride;

        public static bool UseDesktopWinUi
        {
            get
            {
                return ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.Control", "CornerRadius") &&
                       ApiInformation.IsTypePresent("Windows.UI.Xaml.Media.AcrylicBrush");
            }
        }

        public static int WindowsBuildNumber
        {
            get { return QaBuildNumberOverride.HasValue ? QaBuildNumberOverride.Value : RealWindowsBuildNumber; }
        }

        public static int RealWindowsBuild
        {
            get { return RealWindowsBuildNumber; }
        }

        public static string DeviceFamily
        {
            get { return RealDeviceFamily; }
        }

        public static bool SupportsAcrylicBrush
        {
            get { return ApiInformation.IsTypePresent("Windows.UI.Xaml.Media.AcrylicBrush"); }
        }

        public static bool SupportsControlCornerRadius
        {
            get { return ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.Control", "CornerRadius"); }
        }

        private static int ReadWindowsBuildNumber()
        {
            try
            {
                string version = AnalyticsInfo.VersionInfo.DeviceFamilyVersion;
                ulong packed;
                if (!ulong.TryParse(version, out packed)) return 0;
                return (int)((packed >> 16) & 0xFFFFUL);
            }
            catch
            {
                return 0;
            }
        }

        private static string ReadDeviceFamily()
        {
            try
            {
                return AnalyticsInfo.VersionInfo.DeviceFamily ?? "unknown";
            }
            catch
            {
                return "unknown";
            }
        }
    }
}